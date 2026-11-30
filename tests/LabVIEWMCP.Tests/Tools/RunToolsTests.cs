using LabVIEWMcp.Infra;
using LabVIEWMcp.Lvai;
using LabVIEWMcp.Tests.Fakes;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// lvai_run_vi_and_read_values is COMPOSED: generate the helper, run it, parse what comes back.
/// What needs pinning is the wire format between the tool and the helper - names and values are
/// paired BY LINE, and nothing downstream would notice if they drifted apart - plus the promise
/// that a caller never ends up with an empty answer.
/// </summary>
public sealed class RunToolsTests : IDisposable
{
    public RunToolsTests() => FakeGrpcBackend.Use();

    private readonly string _dir = Directory.CreateTempSubdirectory("lvai-run-tests").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string At(string name) => Path.Combine(_dir, name);

    private string WriteVi(string name = "Target.vi")
    {
        var path = At(name);
        File.WriteAllText(path, "not really a VI, but a real file");
        return path;
    }

    private static string ShippedHelperAixml() =>
        Res.FindRepoFile($"scripts/{RunTools.HelperAixmlFileName}")
        ?? throw new InvalidOperationException(
            $"scripts/{RunTools.HelperAixmlFileName} is missing from the repository.");

    private const string OneBoolean = """
        <Array>
        <Name>Get All Control Values Variant</Name>
        <Dimsize>1</Dimsize>
        <Cluster>
        <Name></Name>
        <NumElts>2</NumElts>
        <String><Name>Name</Name><Val>loaded?</Val></String>
        <LvVariant>
        <Name>Variant Data</Name>
        <Boolean><Name>loaded?</Name><Val>1</Val></Boolean>
        </LvVariant>
        </Cluster>
        </Array>
        """;

    private static async Task<LvaiTestServer> ServerWith(string? valuesXml = OneBoolean)
    {
        var server = await LvaiTestServer.StartAsync();
        // as large as a real VI: a cached helper smaller than one is rebuilt (HelperCache.SmallestVi)
        server.Service.ViFileContent = "generated helper".PadRight((int)HelperCache.SmallestVi);
        if (valuesXml is not null) server.Service.Outputs["values xml"] = valuesXml;
        return server;
    }

    [Fact]
    public async Task Pairs_names_and_values_line_by_line()
    {
        await using var server = await ServerWith();
        var vi = WriteVi();

        await new RunTools(server.Connection).RunViAndReadValuesAsync(
            vi, """{"file name":"C:\\in.csv","mode":"fast"}""",
            helperViPath: At("helper.vi"), helperAixmlPath: ShippedHelperAixml(),
            closePanelAfterRun: false);

        var request = server.Service.Last<RunVIAsTopLevelRequest>("RunVIAsTopLevel");
        Assert.Equal(vi, request.Inputs["VI Path"]);
        Assert.Equal("file name\nmode", request.Inputs["Input Names"]);
        Assert.Equal("C:\\in.csv\nfast", request.Inputs["Input Values"]);
    }

    /// <summary>
    /// By default a SECOND run follows the target's: the close-panel helper, handed the target's
    /// path - so a program that opened its own panel does not stay in memory (Error 1357).
    /// </summary>
    [Fact]
    public async Task A_run_is_followed_by_the_close_panel_helper_unless_switched_off()
    {
        await using var server = await ServerWith();
        var vi = WriteVi();

        await new RunTools(server.Connection).RunViAndReadValuesAsync(
            vi, helperViPath: At("helper.vi"), helperAixmlPath: ShippedHelperAixml());
        Assert.Equal(2, server.Service.CountOf("RunVIAsTopLevel"));
        var close = server.Service.Last<RunVIAsTopLevelRequest>("RunVIAsTopLevel");
        // beside the run helper, never in the real cache - a fixed path let this very test plant a
        // 16-byte stand-in there that broke the next live run
        Assert.Equal(At("lvai_close_own_panel.vi"), close.ViPath);
        Assert.Equal(Path.GetFullPath(vi), close.Inputs["vi path"]);

        await new RunTools(server.Connection).RunViAndReadValuesAsync(
            vi, helperViPath: At("helper.vi"), helperAixmlPath: ShippedHelperAixml(),
            closePanelAfterRun: false);
        Assert.Equal(3, server.Service.CountOf("RunVIAsTopLevel"));
    }

    /// <summary>Our own helpers never open their panel, so their runs get no close step.</summary>
    [Fact]
    public void Only_a_target_outside_the_servers_temp_tree_is_closed_after_its_run()
    {
        Assert.True(RunTools.IsOwnHelper(Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "helpers", "x.vi")));
        Assert.False(RunTools.IsOwnHelper(Path.Combine(Path.GetTempPath(), "LabVIEWMCPX", "x.vi")));
        Assert.False(RunTools.IsOwnHelper(@"C:\Temp\App\Main.vi"));
    }

    /// <summary>
    /// A member of an .llb CONTAINER file has no file of its own, and the tool answered
    /// FileNotFoundException for it - found in the live check of 2026-10-15 on a JKI EasyXML VI,
    /// after lvai_vi_terminals and lvai_convert_vi_to_aixml had learned the same path. LabVIEW opens
    /// it by the path through the .llb, so the path goes to the helper unchanged.
    /// </summary>
    [Fact]
    public async Task A_member_of_an_llb_file_is_run_by_its_path_through_the_llb()
    {
        await using var server = await ServerWith();
        File.WriteAllText(At("Tools.llb"), "a container file, not a folder");
        var member = Path.Combine(At("Tools.llb"), "Member.vi");

        await new RunTools(server.Connection).RunViAndReadValuesAsync(
            member, helperViPath: At("helper.vi"), helperAixmlPath: ShippedHelperAixml(),
            closePanelAfterRun: false);

        Assert.Equal(member, server.Service.Last<RunVIAsTopLevelRequest>("RunVIAsTopLevel")
                                           .Inputs["VI Path"]);
    }

    /// <summary>The control arm: a path through a FOLDER that is not there is still refused.</summary>
    [Fact]
    public async Task A_path_through_a_missing_llb_is_still_refused()
    {
        await using var server = await ServerWith();

        var answer = await new RunTools(server.Connection).RunViAndReadValuesAsync(
            Path.Combine(At("Missing.llb"), "Member.vi"), helperViPath: At("helper.vi"),
            helperAixmlPath: ShippedHelperAixml(), closePanelAfterRun: false);

        Assert.Contains("No VI at", answer);
        Assert.Equal(0, server.Service.CountOf("RunVIAsTopLevel"));
    }

    [Fact]
    public async Task Sends_empty_lists_when_the_vi_needs_no_inputs()
    {
        await using var server = await ServerWith();

        await new RunTools(server.Connection).RunViAndReadValuesAsync(
            WriteVi(), helperViPath: At("helper.vi"), helperAixmlPath: ShippedHelperAixml(),
            closePanelAfterRun: false);

        var request = server.Service.Last<RunVIAsTopLevelRequest>("RunVIAsTopLevel");
        Assert.Equal("", request.Inputs["Input Names"]);
        Assert.Equal("", request.Inputs["Input Values"]);
    }

    /// <summary>
    /// A newline inside a value would shift every LATER pair onto the wrong control - so it
    /// travels ENCODED to a helper that decodes it (the typed one, since 2026-09-25), and is still
    /// refused for a helper that does not. The refusal is the control arm: an encoding that
    /// reached a helper unable to reverse it would set the control to the wrong text in silence.
    /// </summary>
    [Fact]
    public async Task A_value_line_break_travels_encoded_to_the_typed_helper()
    {
        await using var server = await ServerWith();

        var result = await new RunTools(server.Connection).RunViAndReadValuesAsync(
            WriteVi(), "{\"message\":\"line one\\nline two\\r\\nthree\",\"other\":\"x\"}",
            helperViPath: At("helper.vi"), helperAixmlPath: ShippedHelperAixml(),
            closePanelAfterRun: false);

        var request = server.Service.Last<RunVIAsTopLevelRequest>("RunVIAsTopLevel");
        Assert.Equal("line one\u001Eline two\u001D\u001Ethree\nx", request.Inputs["Input Values"]);
        Assert.Equal("message\nother", request.Inputs["Input Names"]);
        Assert.Equal("message", Res.Arr(result, "lineBreaksEncoded")[0]!.GetValue<string>());
    }

    [Fact]
    public async Task A_value_line_break_is_refused_for_a_helper_that_does_not_decode()
    {
        await using var server = await ServerWith();
        var legacy = Res.FindRepoFile($"scripts/{RunTools.LegacyHelperAixmlFileName}")!;

        var result = await new RunTools(server.Connection).RunViAndReadValuesAsync(
            WriteVi(), "{\"file name\":\"line one\\nline two\"}",
            helperViPath: At("helper.vi"), helperAixmlPath: legacy);

        Assert.False(Res.Bool(result, "ok"));
        Assert.Equal("inputContainsNewline", Res.Str(result, "errorKind"));
        Assert.DoesNotContain(server.Service.Received, r => r.Method == "RunVIAsTopLevel");
    }

    [Fact]
    public async Task A_line_break_in_a_control_NAME_is_still_refused()
    {
        await using var server = await ServerWith();

        var result = await new RunTools(server.Connection).RunViAndReadValuesAsync(
            WriteVi(), "{\"file\\nname\":\"x\"}",
            helperViPath: At("helper.vi"), helperAixmlPath: ShippedHelperAixml());

        Assert.Equal("inputContainsNewline", Res.Str(result, "errorKind"));
        Assert.DoesNotContain(server.Service.Received, r => r.Method == "RunVIAsTopLevel");
    }

    [Fact]
    public void Only_the_typed_helper_decodes_line_breaks()
    {
        Assert.True(RunTools.DecodesLineBreaks(ShippedHelperAixml()));
        Assert.False(RunTools.DecodesLineBreaks(Res.FindRepoFile($"scripts/{RunTools.LegacyHelperAixmlFileName}")!));
        Assert.False(RunTools.DecodesLineBreaks(Res.FindRepoFile($"scripts/{RunTools.TimedHelperAixmlFileName}")!));
        Assert.False(RunTools.DecodesLineBreaks(@"C:\nowhere\none.xml"));
    }

    [Fact]
    public async Task Parses_the_values_so_a_non_string_output_is_actually_readable()
    {
        await using var server = await ServerWith();

        var result = await new RunTools(server.Connection).RunViAndReadValuesAsync(
            WriteVi(), helperViPath: At("helper.vi"), helperAixmlPath: ShippedHelperAixml());

        Assert.Equal(1, Res.Int(result, "valueCount"));
        var loaded = Res.Obj(result)["values"]!["loaded?"]!;
        Assert.Equal("Boolean", loaded["type"]!.GetValue<string>());
        Assert.Equal("1", loaded["value"]!.GetValue<string>());
    }

    [Fact]
    public async Task Withholds_the_raw_xml_by_default_and_returns_it_on_request()
    {
        await using var server = await ServerWith();
        var vi = WriteVi();
        var tools = new RunTools(server.Connection);

        var quiet = await tools.RunViAndReadValuesAsync(
            vi, helperViPath: At("helper.vi"), helperAixmlPath: ShippedHelperAixml());
        Assert.True(Res.IsNull(quiet, "valuesXml"));

        var loud = await tools.RunViAndReadValuesAsync(
            vi, includeRawXml: true,
            helperViPath: At("helper.vi"), helperAixmlPath: ShippedHelperAixml());
        Assert.Contains("Get All Control Values Variant", Res.Str(loud, "valuesXml"));
    }

    /// <summary>
    /// The raw helper indicators must not ride along in the protobuf `outputs` map as well -
    /// that would ship the whole flattened XML twice, doubling the payload on exactly the big
    /// waveforms this tool exists to return, and making includeRawXml's promise a lie.
    /// </summary>
    [Fact]
    public async Task Does_not_also_return_the_helpers_raw_output_map()
    {
        await using var server = await ServerWith();

        var result = await new RunTools(server.Connection).RunViAndReadValuesAsync(
            WriteVi(), helperViPath: At("helper.vi"), helperAixmlPath: ShippedHelperAixml());

        Assert.False(Res.Has(result, "outputs"));
        // and the payload carries the values exactly once
        Assert.Equal(1, Res.Int(result, "valueCount"));
        Assert.True(Res.IsNull(result, "valuesXml"));
    }

    /// <summary>
    /// The repository rule this tool exists to serve: never report success from an empty answer.
    /// If the XML cannot be parsed, the raw text is all there is - so it must come back even
    /// though includeRawXml was not asked for.
    /// </summary>
    [Fact]
    public async Task Returns_the_raw_xml_anyway_when_nothing_could_be_parsed()
    {
        await using var server = await ServerWith("<Unexpected>shape</Unexpected>");

        var result = await new RunTools(server.Connection).RunViAndReadValuesAsync(
            WriteVi(), helperViPath: At("helper.vi"), helperAixmlPath: ShippedHelperAixml());

        Assert.Equal(0, Res.Int(result, "valueCount"));
        Assert.Equal("<Unexpected>shape</Unexpected>", Res.Str(result, "valuesXml"));
    }

    [Fact]
    public async Task Generates_the_helper_once_and_reuses_it()
    {
        await using var server = await ServerWith();
        var vi = WriteVi();
        var helper = At("helper.vi");
        var tools = new RunTools(server.Connection);

        var first = await tools.RunViAndReadValuesAsync(
            vi, helperViPath: helper, helperAixmlPath: ShippedHelperAixml(), closePanelAfterRun: false);
        var second = await tools.RunViAndReadValuesAsync(
            vi, helperViPath: helper, helperAixmlPath: ShippedHelperAixml(), closePanelAfterRun: false);

        Assert.True(Res.Bool(first, "helperGenerated"));
        Assert.False(Res.Bool(second, "helperGenerated"));
        Assert.Single(server.Service.Received, r => r.Method == "ConvertAIXMLToVI");
    }

    [Fact]
    public async Task Validates_the_helper_source_before_generating_from_it()
    {
        await using var server = await ServerWith();
        server.Service.ErrorCodeByMethod["ValidateAIXML"] = 1;

        var result = await new RunTools(server.Connection).RunViAndReadValuesAsync(
            WriteVi(), helperViPath: At("helper.vi"), helperAixmlPath: ShippedHelperAixml());

        Assert.Equal("helperAixmlInvalid", Res.Str(result, "errorKind"));
        Assert.DoesNotContain(server.Service.Received, r => r.Method == "ConvertAIXMLToVI");
    }

    [Fact]
    public async Task Reports_a_missing_target_rather_than_running_a_path_that_is_not_there()
    {
        await using var server = await ServerWith();

        var result = await new RunTools(server.Connection).RunViAndReadValuesAsync(
            At("absent.vi"), helperViPath: At("helper.vi"),
            helperAixmlPath: ShippedHelperAixml());

        Assert.False(Res.Bool(result, "ok"));
        Assert.DoesNotContain(server.Service.Received, r => r.Method == "RunVIAsTopLevel");
    }

    /// <summary>The shipped AIXML must stay in the repository - the tool defaults to it.</summary>
    [Fact]
    public void Ships_its_helper_source()
    {
        var path = Res.FindRepoFile($"scripts/{RunTools.HelperAixmlFileName}");
        Assert.NotNull(path);
        var xml = File.ReadAllText(path!);
        Assert.Contains("Ctrl Val.Get All", xml);
        Assert.Contains("Ctrl Val.Set", xml);
        Assert.Contains("Flatten To XML", xml);
    }

    /// <summary>The week test of 2026-11-30: a library-private VI answered comCallFailed and nothing else.</summary>
    [Theory]
    [InlineData("LabVIEW: (Hex 0x56E) You attempted to open a VI Server reference to an out-of-scope VI.", true)]
    [InlineData("LabVIEW: (Hex 0x7) File not found.", false)]
    public void A_private_library_member_is_named_as_such(string message, bool outOfScope) =>
        Assert.Equal(outOfScope, RunTools.OutOfScope(message));
}
