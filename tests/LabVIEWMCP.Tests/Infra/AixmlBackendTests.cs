using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The pylabview AIXML backend - our own composer and reader - added 2026-10-10 beside NI's gRPC
/// service, and the only backend since that service was removed (2026-12-21); the tests of the
/// backend CHOICE went with it.
///
/// THESE TESTS RUN THE REAL COMPOSER AND READER through the real bundled interpreter, on a
/// document from the composer's own suite (experiments/aixml-without-grpc/tests/t01_add.xml,
/// verbatim). It needs no LabVIEW, so it is a real end-to-end check rather than a fixture; with no
/// bundle or no composer in the checkout it is a SKIP, the same contract as the other pylabview
/// tests.
/// </summary>
public sealed class AixmlBackendTests
{
    private const string Add = """
        <VI _name="T01 Add.vi" description="Composed without LabVIEW: sum = a + b.">
          <Control _name="a" type="double" uid="4200" uid_parent="root" value="0" conIdx="0" connection="recommended" outputs="value:4200.value"/>
          <Control _name="b" type="double" uid="4210" uid_parent="root" value="0" conIdx="1" connection="recommended" outputs="value:4210.value"/>
          <Node _name="Add" inputs="x:4200.value,y:4210.value" outputs="x+y:4220.x+y" uid="4220" uid_parent="root"/>
          <Indicator _name="sum" type="double" uid="4230" uid_parent="root" value="0" conIdx="4" connection="recommended" inputs="value:4220.x+y"/>
        </VI>
        """;

    /// <summary>Measured: the composer answers `UNSUPPORTED: Node '...' is not a primitive this prototype knows`, exit 2.</summary>
    private const string Unbuildable = """
        <VI _name="Refuse.vi" description="A node no part exists for.">
          <Control _name="a" type="double" uid="4200" uid_parent="root" value="0" outputs="value:4200.value"/>
          <Node _name="Definitely Not A LabVIEW Primitive" inputs="x:4200.value" outputs="y:4220.y" uid="4220" uid_parent="root"/>
          <Indicator _name="r" type="double" uid="4230" uid_parent="root" value="0" inputs="value:4220.y"/>
        </VI>
        """;


    /// <summary>
    /// A composed VI carries the skeleton's version stamp, and LabVIEW opens no file of a later
    /// version - whether an older LabVIEW really refuses one is unmeasured, so the composer WARNS
    /// and still writes (the user's correction of 2026-10-12; it refused until then).
    /// </summary>
    [Fact]
    public void The_composer_warns_for_a_LabVIEW_older_than_its_skeleton_and_says_it_is_unmeasured()
    {
        var why = AixmlComposer.WarningForOlderLabView(2025, 2026);
        Assert.NotNull(why);
        Assert.Contains("LabVIEW 2025", why);
        Assert.Contains("LabVIEW 2026", why);
        Assert.Contains("written as a LabVIEW 2025 file", why);
        Assert.Null(AixmlComposer.WarningForOlderLabView(2026, 2026));
        Assert.Null(AixmlComposer.WarningForOlderLabView(null, 2026));
        Assert.Null(AixmlComposer.WarningForOlderLabView(2025, null));
    }

    /// <summary>
    /// LabVIEW 2025 refused every composed VI with Error 1125 until the composer wrote files AS the
    /// release in use; from 2019 on - measured on a LabVIEW 2019 station 2026-11-23 for VIs that
    /// call no class - and from 2015 on since 2026-12-07, checked against LabVIEW's own 2015 save.
    /// </summary>
    [Theory]
    [InlineData(2025, 2026, 2025)]
    [InlineData(2020, 2026, 2020)]
    [InlineData(2019, 2026, 2019)]
    [InlineData(2018, 2026, 2018)]
    [InlineData(2015, 2026, 2015)]
    [InlineData(2014, 2026, null)]
    [InlineData(2026, 2026, null)]
    [InlineData(null, 2026, null)]
    [InlineData(2025, null, null)]
    public void The_composer_writes_for_an_older_LabVIEW_from_2015_on(int? inUse, int? parts, int? expected) =>
        Assert.Equal(expected, AixmlComposer.TargetRelease(inUse, parts));

    /// <summary>
    /// LabVIEW 2019 gets the file written as 19, a note that a class-calling VI was not yet loaded in
    /// LabVIEW 2019 itself.
    /// </summary>
    [Fact]
    public void The_composer_warns_LabVIEW_2019_about_classes()
    {
        var why = AixmlComposer.WarningForOlderLabView(2019, 2026);
        Assert.NotNull(why);
        Assert.Contains("written as a LabVIEW 2019 file", why);
        Assert.Contains("LabVIEW class was verified", why);
        Assert.DoesNotContain("grpc", why);

        var newer = AixmlComposer.WarningForOlderLabView(2020, 2026);
        Assert.NotNull(newer);
        Assert.DoesNotContain("LabVIEW class", newer);
        // no advice to switch to NI's service: it is used only when the user asks for it (2026-11-27)
        Assert.DoesNotContain("backend grpc", newer);
    }

    /// <summary>
    /// 2015 to 2018 get the file written in their version and a note that no such LabVIEW has
    /// loaded one yet, with the features refused for them; 2019 gets no such note.
    /// </summary>
    [Fact]
    public void The_composer_warns_LabVIEW_2015_that_no_such_LabVIEW_loaded_a_composed_file()
    {
        var why = AixmlComposer.WarningForOlderLabView(2015, 2026);
        Assert.NotNull(why);
        Assert.Contains("written as a LabVIEW 2015 file", why);
        Assert.Contains("No LabVIEW 2015 has loaded", why);
        Assert.Contains("channel wires before 2016", why);
        Assert.DoesNotContain("grpc", why);
        Assert.DoesNotContain("No LabVIEW 2019", AixmlComposer.WarningForOlderLabView(2019, 2026));
    }

    /// <summary>Below the oldest target the warning says the file keeps the parts' stamp.</summary>
    [Fact]
    public void The_composer_warns_a_LabVIEW_older_than_2015_that_the_file_is_refused()
    {
        var why = AixmlComposer.WarningForOlderLabView(2014, 2026);
        Assert.NotNull(why);
        Assert.Contains("LabVIEW 2015 and later only", why);
        Assert.Contains("Error 1125", why);
    }

    [Fact]
    public void A_composer_warning_reaches_the_answer_and_the_VI_still_counts_as_written()
    {
        var choice = new AixmlBackend.Choice(AixmlBackend.PyLabview, "test");
        var warned = AixmlTools.ComposerAnswer(
            new AixmlComposer.Result(true, false, "No Error", [], 5, 0, Warning: "older LabVIEW"), choice, []);
        var plain = AixmlTools.ComposerAnswer(
            new AixmlComposer.Result(true, false, "No Error", [], 5, 0), choice, []);

        Assert.Equal(0, Res.Int(warned, "errorCode"));
        Assert.Equal("older LabVIEW", Res.Str(warned, "versionWarning"));
        Assert.DoesNotContain("versionWarning", plain);
    }

    /// <summary>The shipped parts are LabVIEW 2026 parts - read off the skeleton, not assumed.</summary>
    [Fact]
    public void The_shipped_parts_say_which_release_they_were_cut_from()
    {
        var parts = RepoTree.Path("scripts", AixmlComposer.ComposerFolder, "parts");
        Assert.Equal(2026, AixmlComposer.PartsRelease(parts));
        Assert.Null(AixmlComposer.PartsRelease(RepoTree.Path("scripts")));
    }


    [Fact]
    public void The_flag_is_known_to_the_command_line()
    {
        Assert.Empty(LabVIEWMcp.Cli.CommandLine.UnknownFlags(["--aixml-backend", "pylabview"]));
        Assert.Contains("--aixml-backend", LabVIEWMcp.Cli.CommandLine.Usage);
    }

    // ------------------------------------------------------------ the tools, pylabview side

    private static bool ComposerHere() => AixmlComposer.Locate(out _) is not null;

    /// <summary>
    /// Every test below SKIPS when the composer is not found, so a locator that lost it would
    /// leave this whole half green. Code and parts moved from experiments\aixml-without-grpc to
    /// scripts\aixml-pylabview on 2026-10-12 so that they ship: in a checkout with the bundle
    /// both must be found there, in the CHECKOUT (live) rather than in the build's copy - unless
    /// the environment names a parts folder of its own, which wins by design.
    /// </summary>
    [Fact]
    public void A_checkout_with_the_bundle_finds_the_composer_and_its_parts_in_scripts()
    {
        if (PyLabview.Locate() is null) return;   // no interpreter bundle in this checkout
        var setup = AixmlComposer.Locate(out var missing);
        Assert.True(setup is not null, missing);
        var composer = Path.GetFullPath(RepoTree.Path("scripts", AixmlComposer.ComposerFolder));
        Assert.Equal(composer, Path.GetFullPath(setup!.ComposerDirectory));
        if (Environment.GetEnvironmentVariable(AixmlComposer.PartsVariable) is { Length: > 0 }) return;
        Assert.Equal(Path.Combine(composer, "parts"), Path.GetFullPath(setup.PartsDirectory));
    }

    /// <summary>
    /// What ships must not name this workstation: a part's provenance is `&lt;labview&gt;\…` or a bare
    /// file name since 2026-10-12, and the harvester writes it that way. An absolute path in a
    /// part or a table is either a provenance the normaliser missed or a new harvest that did
    /// not go through it.
    /// </summary>
    [Fact]
    public void The_shipped_parts_carry_no_absolute_path()
    {
        var parts = RepoTree.Path("scripts", AixmlComposer.ComposerFolder, "parts");
        Assert.True(Directory.Exists(parts), parts);
        var absolute = new System.Text.RegularExpressions.Regex(@"[A-Za-z]:(\\\\|\\|/)[A-Za-z]");
        var files = Directory.EnumerateFiles(parts, "*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".xml") || f.EndsWith(".json") || f.EndsWith(".tsv"))
            .ToList();
        var offenders = ManyFiles.Read(files)
            .Where(f => absolute.IsMatch(f.Text))
            .Select(f => Path.GetFileName(f.Path))
            .ToList();
        Assert.True(offenders.Count == 0, "absolute paths in: " + string.Join(", ", offenders.Take(10)));
    }

    /// <summary>
    /// Every shipped part PARSES. Measured 2026-10-12: the provenance rewrite first wrote a raw
    /// `&lt;labview&gt;` into 856 `source` attributes, which no XML parser accepts - the absolute-path
    /// test above stayed green, and the composer died on the first such part it opened.
    /// </summary>
    [Fact]
    public void Every_shipped_part_is_well_formed()
    {
        var parts = RepoTree.Path("scripts", AixmlComposer.ComposerFolder, "parts");
        var broken = new List<string>();
        Parallel.ForEach(Directory.EnumerateFiles(parts, "*", SearchOption.AllDirectories),
                         new ParallelOptions { MaxDegreeOfParallelism = 16 }, file =>
        {
            try
            {
                // from a STREAM: XDocument.Load(string) takes a URI and decodes the %2E that
                // part names use for a dot, so `…__%2ENET%2ELoad Assembly.xml` is "not found"
                if (file.EndsWith(".xml")) { using var s = File.OpenRead(file); System.Xml.Linq.XDocument.Load(s); }
                else if (file.EndsWith(".json")) System.Text.Json.JsonDocument.Parse(File.ReadAllText(file)).Dispose();
            }
            catch (Exception e) when (e is System.Xml.XmlException or System.Text.Json.JsonException)
            {
                lock (broken) broken.Add(Path.GetFileName(file) + ": " + e.Message);
            }
        });
        Assert.True(broken.Count == 0, string.Join("\n", broken.Take(10)));
    }

    [Fact]
    public async Task Pylabview_converts_with_no_RPC_and_writes_a_source_only_VI()
    {
        if (!ComposerHere()) return;   // no bundle or no composer in this checkout
        using var dir = new TempTree("lvai-backend");
        var xml = dir.PathOf("add.xml");
        var vi = dir.PathOf("add.vi");
        await File.WriteAllTextAsync(xml, Add);

        var result = await new AixmlTools().ConvertAixmlToViAsync(
            xml, vi, checkExecutable: false);

        Assert.Equal(0, Res.Int(result, "errorCode"));
        Assert.Equal("pylabview", Res.Str(result, "backend"));
        Assert.True(Res.Bool(result, "sourceOnly"));
        Assert.True(new FileInfo(vi).Length > 1000);
        Assert.False(AixmlTools.ContainsCompiledCode(vi));
    }

    [Fact]
    public async Task Pylabview_reads_the_VI_back_with_its_wiring()
    {
        if (!ComposerHere()) return;
        using var dir = new TempTree("lvai-backend");
        var xml = dir.PathOf("add.xml");
        var vi = dir.PathOf("add.vi");
        var back = dir.PathOf("add-read.xml");
        await File.WriteAllTextAsync(xml, Add);
        var tools = new AixmlTools();
        await tools.ConvertAixmlToViAsync(xml, vi, checkExecutable: false);

        var result = await tools.ConvertViToAixmlAsync(vi, back);

        Assert.Equal(0, Res.Int(result, "errorCode"));
        Assert.False(Res.Bool(result, "fromCache"));
        var text = Res.Str(result, "xml");
        Assert.Contains("_name=\"Add\"", text);
        Assert.Contains("x+y:4220.x+y", text);
        Assert.Contains("value:4220.x+y", text);
    }

    [Fact]
    public async Task Pylabview_validates_by_composing_into_scratch_and_leaves_nothing_behind()
    {
        if (!ComposerHere()) return;
        using var dir = new TempTree("lvai-backend");
        var xml = dir.PathOf("add.xml");
        await File.WriteAllTextAsync(xml, Add);
        var before = Directory.GetFiles(Path.GetDirectoryName(xml)!);

        var result = await new AixmlTools().ValidateAixmlAsync(xml);

        Assert.Equal(0, Res.Int(result, "errorCode"));
        Assert.Equal("composer", Res.Str(result, "validatedBy"));
        Assert.Equal(before, Directory.GetFiles(Path.GetDirectoryName(xml)!));
    }

    /// <summary>
    /// Issue #272: a Call leaving a REQUIRED input unwired validated with errorCode 0, the fault
    /// only a WARNING line in composerReport, and LabVIEW loaded the caller broken. Now the fault
    /// is named in `wiringFaults`, and `strict` refuses the document as composerRefused.
    /// </summary>
    [Fact]
    public async Task An_unwired_required_subvi_input_is_named_and_refused_when_strict()
    {
        if (!ComposerHere()) return;
        using var dir = new TempTree("lvai-required");
        var calleeXml = dir.PathOf("Evaluate Operands.xml");
        await File.WriteAllTextAsync(calleeXml, """
            <VI _name="Evaluate Operands.vi" description="Left minus Right.">
              <Control _name="Left Operand" type="double" uid="4200" value="0" conIdx="0" connection="required" outputs="value:4200.value"/>
              <Control _name="Right Operand" type="double" uid="4210" value="0" conIdx="1" connection="recommended" outputs="value:4210.value"/>
              <Node _name="Subtract" inputs="x:4200.value,y:4210.value" outputs="x-y:4220.x-y" uid="4220"/>
              <Indicator _name="Result" type="double" uid="4230" value="0" conIdx="4" connection="recommended" inputs="value:4220.x-y"/>
            </VI>
            """);
        var callee = await new AixmlTools().ConvertAixmlToViAsync(calleeXml, dir.PathOf("Evaluate Operands.vi"), checkExecutable: false);
        Assert.True(Res.Int(callee, "errorCode") == 0, callee);

        var caller = dir.PathOf("Caller.xml");
        await File.WriteAllTextAsync(caller, """
            <VI _name="Caller.vi" description="Leaves a required input open.">
              <Control _name="Right" type="double" uid="4300" value="3" outputs="value:4300.value"/>
              <Call target="Evaluate Operands.vi" inputs="Right Operand:4300.value" outputs="Result:4310.Result" uid="4310"/>
              <Indicator _name="Out" type="double" uid="4320" value="0" inputs="value:4310.Result"/>
            </VI>
            """);

        var lenient = await new AixmlTools().ValidateAixmlAsync(caller);
        Assert.True(Res.Int(lenient, "errorCode") == 0, lenient);
        Assert.Contains("Left Operand", System.Text.Json.Nodes.JsonNode.Parse(lenient)!["wiringFaults"]!.ToJsonString());

        var strict = await new AixmlTools().ValidateAixmlAsync(caller, strict: true);
        Assert.NotEqual(0, Res.Int(strict, "errorCode"));
        Assert.Equal("composerRefused", Res.Str(strict, "errorKind"));
        Assert.Contains("Left Operand", Res.Str(strict, "errorMessage"));

        // lvai_generate_vi / lvai_generate_vis `strict` (AixmlComposer.Strict): the convert step
        // refuses it the same way and writes NOTHING; without it the VI is written
        var vi = dir.PathOf("Caller.vi");
        var written = await new AixmlTools().ConvertAixmlToViAsync(caller, vi, checkExecutable: false);
        Assert.True(Res.Int(written, "errorCode") == 0 && File.Exists(vi), written);
        File.Delete(vi);
        AixmlComposer.Strict.Value = true;
        try
        {
            var refused = await new AixmlTools().ConvertAixmlToViAsync(caller, vi, checkExecutable: false);
            Assert.Equal("composerRefused", Res.Str(refused, "errorKind"));
            Assert.Contains("Left Operand", Res.Str(refused, "errorMessage"));
            Assert.False(File.Exists(vi));
        }
        finally { AixmlComposer.Strict.Value = false; }
        Assert.Contains(typeof(BulkTools).GetMethod(nameof(BulkTools.GenerateViToolAsync))!.GetParameters(), p => p.Name == "strict");
        Assert.Contains(typeof(BulkTools).GetMethod(nameof(BulkTools.GenerateVisToolAsync))!.GetParameters(), p => p.Name == "strict");
    }

    [Fact]
    public async Task A_composer_refusal_is_an_error_naming_the_node_and_writes_nothing()
    {
        if (!ComposerHere()) return;
        using var dir = new TempTree("lvai-backend");
        var xml = dir.PathOf("refuse.xml");
        var vi = dir.PathOf("refuse.vi");
        await File.WriteAllTextAsync(xml, Unbuildable);

        var result = await new AixmlTools().ConvertAixmlToViAsync(
            xml, vi, checkExecutable: false);

        Assert.NotEqual(0, Res.Int(result, "errorCode"));
        Assert.Equal("composerRefused", Res.Str(result, "errorKind"));
        Assert.Contains("Definitely Not A LabVIEW Primitive", Res.Str(result, "errorMessage"));
        Assert.False(File.Exists(vi));
    }

    /// <summary>
    /// The pane step of the pylabview backend reads the FILE. Measured live the same day against
    /// NI's own probe on this VI: pattern 4833, 0 violations, 1 warning (b in a middle column) on
    /// both, the same corrected assignment.
    /// </summary>
    [Fact]
    public async Task The_pane_is_read_from_the_file_with_the_probe_verdict()
    {
        if (!ComposerHere()) return;
        using var dir = new TempTree("lvai-backend");
        var xml = dir.PathOf("add.xml");
        var vi = dir.PathOf("add.vi");
        await File.WriteAllTextAsync(xml, Add);
        await new AixmlTools().ConvertAixmlToViAsync(
            xml, vi, checkExecutable: false);

        var verdict = await PaneTools.MeasureWithPylabviewAsync(vi, 60, default);

        Assert.Equal(4833, verdict.Pattern);
        Assert.Equal(0, verdict.Violations);
        Assert.Equal(1, verdict.Warnings);
        Assert.Contains("move it to conIdx 5", verdict.Text);
    }

    /// <summary>The composer writes no pane when no terminal has a conIdx - a reading, not a failure.</summary>
    [Fact]
    public async Task A_VI_with_no_pane_is_measured_as_having_none()
    {
        if (!ComposerHere()) return;
        using var dir = new TempTree("lvai-backend");
        var xml = dir.PathOf("nopane.xml");
        var vi = dir.PathOf("nopane.vi");
        await File.WriteAllTextAsync(xml, Add.Replace(" conIdx=\"0\"", "").Replace(" conIdx=\"1\"", "")
                                             .Replace(" conIdx=\"4\"", ""));
        await new AixmlTools().ConvertAixmlToViAsync(
            xml, vi, checkExecutable: false);

        var verdict = await PaneTools.MeasureWithPylabviewAsync(vi, 60, default);

        Assert.True(verdict.Measured);
        Assert.Equal(0, verdict.Pattern);
        Assert.Contains("NO connector pane", verdict.Text);
    }

    /// <summary>ActiveX can set and get a control by name but not list them, so the reader does.</summary>
    [Fact]
    public async Task The_panel_is_listed_from_the_file_with_its_types()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var dir = new TempTree("lvai-backend");
        var xml = dir.PathOf("add.xml");
        var vi = dir.PathOf("add.vi");
        await File.WriteAllTextAsync(xml, Add);
        await new AixmlTools().ConvertAixmlToViAsync(
            xml, vi, checkExecutable: false);

        var (panel, problem) = await AixmlComposer.ReadPanelAsync(setup, vi, 60, default);

        Assert.Null(problem);
        Assert.Equal(["a:double:False", "b:double:False", "sum:double:True"],
                     panel!.Select(i => $"{i.Name}:{i.Type}:{i.Indicator}").OrderBy(s => s));
    }

    /// <summary>
    /// Signals on the ActiveX route go through the COMPOSED timed helper since 2026-10-15 - they
    /// were refused (`notAvailableOnBackend`) until then. The argument rules are the gRPC route's
    /// and are checked before LabVIEW is asked anything: signals need runForMs, and a malformed
    /// list is refused by name. NI's service is never asked either way.
    /// </summary>
    [Fact]
    public async Task Signals_on_the_ActiveX_route_follow_the_grpc_rules_and_never_reach_NI()
    {
        using var dir = new TempTree("lvai-backend");
        var vi = dir.PathOf("any.vi");
        await File.WriteAllBytesAsync(vi, [0]);
        var run = new RunTools();

        var untimed = await run.RunViAndReadValuesAsync(
            vi, signalsJson: """[{"control":"Stop","value":"true"}]""");
        Assert.Equal("badArguments", Res.Str(untimed, "errorKind"));
        Assert.Contains("needs runForMs", Res.Str(untimed, "error"));

        var malformed = await run.RunViAndReadValuesAsync(
            vi, runForMs: 300, signalsJson: """{"Stop":"true"}""");
        Assert.Equal("badArguments", Res.Str(malformed, "errorKind"));

        Assert.NotEqual("notAvailableOnBackend", Res.Str(untimed, "errorKind"));
        Assert.Equal("pylabview", Res.Str(untimed, "backend"));
    }

    /// <summary>The helper the signal route runs composes, source-only, with the parts as committed.</summary>
    [Fact]
    public async Task The_timed_run_helper_composes_for_the_signal_route()
    {
        if (!ComposerHere()) return;

        var (vi, problem) = await ComposedHelpers.EnsureAsync(RunTools.TimedHelperAixmlFileName, 180, default);

        Assert.True(vi is not null, problem);
        Assert.False(AixmlTools.ContainsCompiledCode(vi!));
    }

    /// <summary>
    /// The server's own helpers on the pylabview backend: composed once into their own folder,
    /// reused while neither their AIXML nor the parts change, and a helper that does not exist is
    /// a named problem, not a throw. lvai_active_project composes with the parts as committed.
    /// </summary>
    [Fact]
    public async Task A_helper_is_composed_once_and_reused()
    {
        if (!ComposerHere()) return;

        var (first, problem) = await ComposedHelpers.EnsureAsync("lvai_active_project.xml", 120, default);
        Assert.True(first is not null, problem);
        var written = File.GetLastWriteTimeUtc(first!);

        var (second, _) = await ComposedHelpers.EnsureAsync("lvai_active_project.xml", 120, default);
        Assert.Equal(first, second);
        Assert.Equal(written, File.GetLastWriteTimeUtc(second!));
        Assert.False(AixmlTools.ContainsCompiledCode(first!));

        var (none, why) = await ComposedHelpers.EnsureAsync("lvai_no_such_helper.xml", 120, default);
        Assert.Null(none);
        Assert.Contains("lvai_no_such_helper.xml", why);
    }

    /// <summary>
    /// On pylabview lvai_open_file opens a VI over ActiveX since 2026-10-16 - refused until then,
    /// which sent every caller needing a VI loaded to NI's service. A VI that is not there is still
    /// refused by name before LabVIEW is asked, and NI's OpenFile is never called.
    /// </summary>
    [Fact]
    public async Task Opening_a_missing_VI_is_refused_on_the_ActiveX_route_without_NI()
    {
        using var dir = new TempTree("lvai-backend");
        var vi = dir.PathOf("not-there.vi");

        var result = await new ActionTools().OpenFileAsync(viPath: vi);

        Assert.Equal("fileNotFound", Res.Str(result, "errorKind"));
        Assert.Equal("pylabview", Res.Str(result, "backend"));
    }

    [Fact]
    public async Task Generate_vi_on_pylabview_skips_NI_validation_and_names_the_backend()
    {
        if (!ComposerHere()) return;
        using var dir = new TempTree("lvai-backend");
        var xml = dir.PathOf("add.xml");
        var vi = dir.PathOf("add.vi");
        await File.WriteAllTextAsync(xml, Add);

        var result = await new BulkTools().GenerateViAsync(
            xml, vi, measurePane: false, measureDiagram: false);

        Assert.Equal("pylabview", Res.Str(result, "backend"));
        var steps = Res.Arr(result, "steps");
        var validate = Assert.Single(steps, s => s?["step"]?.GetValue<string>() == "validate");
        Assert.True(validate!["skipped"]!.GetValue<bool>());
        Assert.True(File.Exists(vi));
    }

    /// <summary>
    /// A flag or variable that still names a backend starts the server all the same: one naming
    /// pylabview, auto or nothing says nothing, any other value is reported once as ignored.
    /// </summary>
    [Theory]
    [InlineData(null, null, false)]
    [InlineData("pylabview", null, false)]
    [InlineData(null, " AUTO ", false)]
    [InlineData("grpc", null, true)]
    [InlineData(null, "grpc", true)]
    public void A_retired_backend_setting_is_reported_not_obeyed(string? flag, string? variable, bool reported)
    {
        var note = AixmlBackend.RetiredSettingNote(flag, variable);
        Assert.Equal(reported, note is not null);
        if (reported)
        {
            Assert.Contains("is ignored", note);
            Assert.Contains(flag is not null ? AixmlBackend.Flag : AixmlBackend.Variable, note);
        }
    }
}
