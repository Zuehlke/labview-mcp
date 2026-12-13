using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

public sealed class SwapVerificationTests : IDisposable
{
    private const string BeforeXml = """<VI _name="Caller.vi" description=""><Call uid="4200" target="Socket.vi"/></VI>""";
    private const string AfterXml = """<VI _name="Caller.vi" description=""><Call uid="4200" target="Target.vi"/></VI>""";
    private const string NodeSwaps = """[{"socket":"Socket.vi","target":"Target.vi"}]""";
    private const string ConstantSwaps = """[{"label":"seed","class":"Target.lvclass"}]""";
    private const string SavedSwap = """
        {"values":{
            "code":{"value":"0"},
            "node names found":{"xml":"<Array><String><Val>Socket.vi</Val></String></Array>"},
            "constant matches":{"xml":"<Array><I32><Val>1</Val></I32></Array>"}
        }}
        """;

    private readonly string _directory = Directory.CreateTempSubdirectory("swap-verify-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData(null, false, 0)]
    [InlineData("", false, 0)]
    [InlineData("""<VI><Call target="Target.vi"/>""", false, 0)]
    [InlineData("<Other/>", false, 0)]
    [InlineData(AfterXml, true, 0)]
    [InlineData(AfterXml, false, 42)]
    public async Task Saved_swap_fails_verification_when_the_export_is_unusable(
        string? xml, bool truncated, int exportCode)
    {
        var reply = ExportReply(xml, truncated, exportCode);
        var answer = await SwapAsync(_ => Task.FromResult(reply.ToJsonString()));

        Assert.False(answer["ok"]!.GetValue<bool>());
        Assert.Equal("swapExportUnavailable", answer["errorKind"]!.GetValue<string>());
        AssertSavedCounts(answer);
        Assert.Null(answer["socketsLeft"]);
        Assert.Null(answer["callTargets"]);
        Assert.False(answer["wiringChecked"]!.GetValue<bool>());
        var verify = Assert.IsType<JsonObject>(answer["steps"]!.AsArray()[1]);
        Assert.Equal("verify", verify["step"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(reply, verify["answer"]));
    }

    [Fact]
    public async Task Saved_swap_accepts_a_successful_export_and_reports_targets()
    {
        var answer = await SwapAsync(_ => Task.FromResult(ExportReply(AfterXml).ToJsonString()));

        Assert.True(answer["ok"]!.GetValue<bool>());
        AssertSavedCounts(answer);
        Assert.Equal(0, answer["socketsLeft"]!.GetValue<int>());
        Assert.Equal("Target.vi", answer["callTargets"]!.AsArray().Single()!.GetValue<string>());
        Assert.True(answer["wiringChecked"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Saved_swap_still_reports_a_repeated_socket_in_a_complete_export()
    {
        const string repeated = """
            <VI _name="Caller.vi" description="">
              <Call uid="4200" target="Target.vi"/>
              <Call uid="4201" target="Socket.vi"/>
            </VI>
            """;
        var answer = await SwapAsync(_ => Task.FromResult(ExportReply(repeated).ToJsonString()));

        Assert.False(answer["ok"]!.GetValue<bool>());
        Assert.Null(answer["errorKind"]);
        AssertSavedCounts(answer);
        Assert.Equal(1, answer["socketsLeft"]!.GetValue<int>());
        Assert.Equal(2, answer["diagramSubVis"]!.AsArray().Count);
    }

    [Fact]
    public async Task Saved_swap_can_skip_verification()
    {
        var answer = await SwapAsync(_ => throw new InvalidOperationException("Export was not requested."),
                                     verify: false);

        Assert.True(answer["ok"]!.GetValue<bool>());
        AssertSavedCounts(answer);
        Assert.Null(answer["socketsLeft"]);
        Assert.Single(answer["steps"]!.AsArray());
    }

    [Fact]
    public async Task Post_save_export_exception_retains_the_saved_counts_and_diagnostic()
    {
        var answer = await SwapAsync(_ => throw new IOException("Unable to read the verification export."));

        Assert.False(answer["ok"]!.GetValue<bool>());
        Assert.Equal("swapExportUnavailable", answer["errorKind"]!.GetValue<string>());
        AssertSavedCounts(answer);
        Assert.Equal("IOException", answer["steps"]!.AsArray()[1]!["answer"]!["errorKind"]!.GetValue<string>());
    }

    [Fact]
    public async Task Post_save_cancellation_retains_the_saved_counts_and_cancellation_status()
    {
        using var cancellation = new CancellationTokenSource();
        var answer = await SwapAsync(ct =>
        {
            cancellation.Cancel();
            return Task.FromCanceled<string>(ct);
        }, ct: cancellation.Token);

        Assert.True(cancellation.IsCancellationRequested);
        Assert.False(answer["ok"]!.GetValue<bool>());
        Assert.Equal("cancelled", answer["errorKind"]!.GetValue<string>());
        AssertSavedCounts(answer);
        Assert.Null(answer["socketsLeft"]);
    }

    [Fact]
    public async Task Batch_stops_at_the_saved_swap_whose_verification_export_failed()
    {
        var (helperVi, helperXml) = WriteHelperFiles();
        var paths = Enumerable.Range(1, 3).Select(_ => WriteCaller()).ToArray();
        var edits = new JsonArray([.. paths.Select(path => new JsonObject
        {
            ["vi"] = path,
            ["swaps"] = JsonNode.Parse(NodeSwaps),
            ["constants"] = JsonNode.Parse(ConstantSwaps),
        })]);
        var exports = 0;
        var tools = new SwapTools(null!,
            (_, _, _, _) => Task.FromResult(ExportReply(++exports switch
            {
                1 or 3 => BeforeXml,
                2 => AfterXml,
                _ => null,
            }).ToJsonString()),
            (_, _, _, _) => Task.FromResult(SavedSwap));
        var answer = JsonNode.Parse(await tools.SwapSubVisAsync(editsJson: edits.ToJsonString(),
            helperViPath: helperVi, helperAixmlPath: helperXml, backend: AixmlBackend.PyLabview,
            cleanUpDiagram: false, removeBadWires: false))!.AsObject();

        Assert.False(answer["ok"]!.GetValue<bool>());
        Assert.Equal(1, answer["swapped"]!.GetValue<int>());
        Assert.Equal(paths[1], answer["stoppedAt"]!.GetValue<string>());
        Assert.Equal(4, exports);
        var stopped = answer["edits"]!.AsArray()[1]!["answer"]!.AsObject();
        Assert.Equal("swapExportUnavailable", stopped["errorKind"]!.GetValue<string>());
        AssertSavedCounts(stopped);
    }

    private static void AssertSavedCounts(JsonObject answer)
    {
        Assert.Equal(1, answer["nodesSwapped"]?.GetValue<int>());
        Assert.Equal(1, answer["constantsSwapped"]?.GetValue<int>());
        Assert.Contains("saved", answer["note"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase);
    }

    private static JsonObject ExportReply(string? xml, bool truncated = false, int errorCode = 0)
    {
        var reply = new JsonObject
        {
            ["errorCode"] = errorCode,
            ["errorMessage"] = errorCode == 0 ? "No Error" : "Injected export error",
            ["xmlWritten"] = xml is not null,
        };
        if (xml is not null)
        {
            reply["xmlTruncated"] = truncated;
            reply["xml"] = xml;
        }
        return reply;
    }

    private async Task<JsonObject> SwapAsync(Func<CancellationToken, Task<string>> exportAfter,
                                             bool verify = true, CancellationToken ct = default)
    {
        var vi = WriteCaller();
        var (helperVi, helperXml) = WriteHelperFiles();

        var exports = 0;
        var tools = new SwapTools(null!,
            (_, _, _, token) => ++exports == 1
                ? Task.FromResult(ExportReply(BeforeXml).ToJsonString())
                : exportAfter(token),
            (_, _, _, _) => Task.FromResult(SavedSwap));
        var answer = await tools.SwapSubVisAsync(vi, NodeSwaps, ConstantSwaps, verify: verify,
            helperViPath: helperVi, helperAixmlPath: helperXml, ct: ct,
            backend: AixmlBackend.PyLabview, cleanUpDiagram: false, removeBadWires: false);
        Assert.Equal(verify ? 2 : 0, exports);
        return JsonNode.Parse(answer)!.AsObject();
    }

    private string WriteCaller()
    {
        var path = Path.Combine(_directory, $"{Guid.NewGuid():N}.vi");
        File.WriteAllText(path, "caller");
        return path;
    }

    private (string Vi, string Xml) WriteHelperFiles()
    {
        var helperVi = Path.Combine(_directory, "swap-helper.vi");
        var helperXml = Path.Combine(_directory, "swap-helper.xml");
        // The helper is simulated, so its scratch file only needs to pass the cache check.
        File.WriteAllText(helperXml, "<VI/>");
        File.WriteAllText(helperVi, new string(' ', (int)HelperCache.SmallestVi));
        File.SetLastWriteTimeUtc(helperVi, File.GetLastWriteTimeUtc(helperXml));
        return (helperVi, helperXml);
    }
}
