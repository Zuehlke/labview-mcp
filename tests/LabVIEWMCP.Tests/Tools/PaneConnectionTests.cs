using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Fakes;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// pylv_apply's <c>connection</c> operation (<c>pylv-conpane.py --connection</c>): a pane
/// terminal's required / recommended / optional, changed in place.
///
/// Measured 2026-12-01 on LabVIEW 2026 (experiments/pane-measure/): the flag sits in THREE places -
/// the control's fPDCO wrapper objFlags (0x80 / 0x200), and the slot Flags (0x1000 / 0x0800) of the
/// two Function types CONP and CPC2 name. LabVIEW READS only the wrapper and its SAVE makes the
/// slot words follow it. The fixtures are LabVIEW's own files: <c>base</c> (A required, B
/// recommended, X an output, recommended), <c>v2-saved</c> (B required in the wrapper only, then
/// saved by LabVIEW - the oracle for "B required") and <c>v3-saved</c> (B required in the slot
/// words only, saved - back to recommended). The <c>.vi.bak</c> beside each is the patched file
/// before that save, so the three places DISAGREE in it.
///
/// Everything runs the real script through the bundled interpreter and skips without it.
/// </summary>
public sealed class PaneConnectionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pane-connection-" + Guid.NewGuid().ToString("n")[..8]);

    public PaneConnectionTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static string Fixture(string folder, string name) =>
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "pane", "connection", folder, name);

    private static string Script => Path.Combine(RepoTree.Root, "scripts", "pylv-conpane.py");

    /// <summary>A pylabview extract of <paramref name="vi"/> into a folder of its own.</summary>
    private async Task<string?> ExtractAsync(string vi, string tag)
    {
        if (PyLabview.Locate() is not { } bundle) return null;
        var dir = Path.Combine(_dir, tag);
        Directory.CreateDirectory(dir);
        var main = Path.Combine(dir, "Pane Subject.xml");
        var run = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy, ["-x", "-i", vi, "-m", main], 120, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        return dir;
    }

    private static async Task<PyLabview.Run> ConpaneAsync(string bundleDir, params string[] args) =>
        await PyLabview.RunAsync(PyLabview.Locate()!, Script, [bundleDir, .. args], 60, default);

    /// <summary>
    /// The three places, as text: every fPDCO wrapper's objFlags, and every TypeDesc Flags word of
    /// the main resource (both pane Function types are in there, slot by slot).
    /// </summary>
    private static (string Wrappers, string Slots) Words(string bundleDir)
    {
        var fp = File.ReadAllText(Directory.GetFiles(bundleDir, "*_FPHb.xml").Single());
        var main = File.ReadAllText(Path.Combine(bundleDir, "Pane Subject.xml"));
        var wrappers = string.Join(",", Regex.Matches(fp,
                @"<SL__arrayElement class=""fPDCO"" uid=""(\d+)"">\s*<objFlags>(\d+)</objFlags>")
            .Select(m => $"{m.Groups[1].Value}:{int.Parse(m.Groups[2].Value):X}"));
        var slots = string.Join(",", Regex.Matches(main, @"Flags=""(0x[0-9A-Fa-f]+)""")
            .Select(m => m.Groups[1].Value.ToUpperInvariant()));
        return (wrappers, slots);
    }

    private static string MainAndPanel(string bundleDir) =>
        File.ReadAllText(Path.Combine(bundleDir, "Pane Subject.xml")) +
        File.ReadAllText(Directory.GetFiles(bundleDir, "*_FPHb.xml").Single());

    /// <summary>
    /// THE KEY TEST: B made required on the base VI gives the three flag words LabVIEW's own save
    /// wrote in v2 - wrapper 0x10080, both slots 0x1000, every other bit and terminal as it was.
    /// </summary>
    [Fact]
    public async Task B_required_on_the_base_equals_LabVIEWs_own_save()
    {
        var ours = await ExtractAsync(Fixture("base", "Pane Subject.vi"), "ours");
        if (ours is null) return;
        var labview = (await ExtractAsync(Fixture("v2-saved", "Pane Subject.vi"), "labview"))!;
        Assert.NotEqual(Words(labview), Words(ours));   // the control arm: the fixtures differ

        var run = await ConpaneAsync(ours, "--connection=required=B");
        Assert.True(run.ExitCode == 0, run.StdErr);
        Assert.Contains("B (conIdx 5, input): recommended -> required", run.StdOut);
        Assert.Contains("wrapper objFlags 0x10200 -> 0x10080", run.StdOut);
        Assert.Contains("CONP slot (flat 9) 0x0800 -> 0x1000", run.StdOut);
        Assert.Contains("CPC2 slot (flat 10) 0x0800 -> 0x1000", run.StdOut);
        Assert.Contains("WARNING", run.StdOut);

        Assert.Equal(Words(labview), Words(ours));
    }

    /// <summary>
    /// A file whose three places DISAGREE (the pre-save patches) is written as LabVIEW's save
    /// writes it: v2's wrapper-only patch with B required, v3's slot-only patch with B recommended.
    /// </summary>
    [Theory]
    [InlineData("v2-saved", "required")]
    [InlineData("v3-saved", "recommended")]
    public async Task A_disagreeing_file_comes_out_as_LabVIEW_saves_it(string folder, string connection)
    {
        var ours = await ExtractAsync(Fixture(folder, "Pane Subject (before save).vi.bak"), "ours");
        if (ours is null) return;
        var labview = (await ExtractAsync(Fixture(folder, "Pane Subject.vi"), "labview"))!;
        Assert.NotEqual(Words(labview), Words(ours));

        var run = await ConpaneAsync(ours, $"--connection={connection}=B");
        Assert.True(run.ExitCode == 0, run.StdErr);
        Assert.Contains("in the wrapper)", run.StdOut);    // the disagreement is named

        Assert.Equal(Words(labview), Words(ours));
    }

    /// <summary>
    /// B optional and the OUTPUT X required, then both back to recommended: byte-identical main
    /// resource and panel heap - nothing but the three words was touched.
    /// </summary>
    [Fact]
    public async Task B_optional_and_X_required_round_trip_byte_identical()
    {
        var dir = await ExtractAsync(Fixture("base", "Pane Subject.vi"), "rt");
        if (dir is null) return;
        var original = MainAndPanel(dir);

        var there = await ConpaneAsync(dir, "--connection=optional=B", "--connection=required=X");
        Assert.True(there.ExitCode == 0, there.StdErr);
        Assert.Contains("B (conIdx 5, input): recommended -> optional", there.StdOut);
        Assert.Contains("X (conIdx 4, output): recommended -> required", there.StdOut);
        Assert.Contains("wrapper objFlags 0x10200 -> 0x10000", there.StdOut);
        // X keeps its indicator bit 0x1 and its output bits (0x0D00 in CONP, 0x0900 in CPC2)
        Assert.Contains("wrapper objFlags 0x10201 -> 0x10081", there.StdOut);
        Assert.Contains("CONP slot (flat 9) 0x0D00 -> 0x1500", there.StdOut);
        Assert.Contains("CPC2 slot (flat 10) 0x0900 -> 0x1100", there.StdOut);
        Assert.NotEqual(original, MainAndPanel(dir));

        var back = await ConpaneAsync(dir, "--connection=recommended=B", "--connection=recommended=X");
        Assert.True(back.ExitCode == 0, back.StdErr);
        Assert.Equal(original, MainAndPanel(dir));
    }

    [Theory]
    [InlineData("--connection=required=Q", "no terminal labelled 'Q'", "'A', 'B', 'X', 'error in', 'error out'")]
    [InlineData("--connection=mandatory=B", "'mandatory' is not a connection", "required, recommended or optional")]
    [InlineData("--connection=B", "takes CONNECTION=LABEL", "--connection=required=B")]
    public async Task A_bad_request_is_refused_and_nothing_written(string arg, string expected, string alsoNamed)
    {
        var dir = await ExtractAsync(Fixture("base", "Pane Subject.vi"), "bad");
        if (dir is null) return;
        var before = MainAndPanel(dir);

        var run = await ConpaneAsync(dir, arg);
        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(expected, run.StdErr);
        Assert.Contains(alsoNamed, run.StdErr);
        Assert.Equal(before, MainAndPanel(dir));
    }

    /// <summary>
    /// A dynamic dispatch terminal (wrapper 0x1000) is refused, on a real class member: Worker's
    /// Run Job.vi, whose `Worker in` wrapper is 0x11080.
    /// </summary>
    [Fact]
    public async Task A_dynamic_dispatch_terminal_is_refused()
    {
        if (PyLabview.Locate() is not { } bundle) return;
        var vi = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "dispatch-child",
                              "Worker", "Run Job.vi");
        var dir = Path.Combine(_dir, "dd");
        Directory.CreateDirectory(dir);
        var x = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy,
            ["-x", "-i", vi, "-m", Path.Combine(dir, "Run Job.xml")], 120, default);
        Assert.True(x.ExitCode == 0, x.StdErr);

        var run = await ConpaneAsync(dir, "--connection=optional=Worker in");
        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("DYNAMIC DISPATCH", run.StdErr);

        // a static terminal on the same pane is not refused
        var ok = await ConpaneAsync(dir, "--connection=recommended=Job");
        Assert.True(ok.ExitCode == 0, ok.StdErr);
        Assert.Contains("Job (conIdx 10, input): required -> recommended", ok.StdOut);
    }

    /// <summary>
    /// A password-protected VI is refused. The fixture is the base extract with its BDPW written
    /// the way pylabview writes an unrecognised password (`Hash=`), since no protected fixture
    /// with this pane exists.
    /// </summary>
    [Fact]
    public async Task A_password_protected_VI_is_refused()
    {
        var dir = await ExtractAsync(Fixture("base", "Pane Subject.vi"), "pw");
        if (dir is null) return;
        var main = Path.Combine(dir, "Pane Subject.xml");
        var text = await File.ReadAllTextAsync(main);
        Assert.Contains("<Password Text=\"\" ", text);
        await File.WriteAllTextAsync(main, text.Replace("<Password Text=\"\" ",
            "<Password Hash=\"0123456789abcdef0123456789abcdef\" HashType=\"MD5\" "));

        var run = await ConpaneAsync(dir, "--connection=required=B");
        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("password-protected", run.StdErr);
    }

    /// <summary>
    /// The whole pylv_apply cycle with no LabVIEW (no close, no verify): the rebuilt file reads
    /// back with v2's words, and the caller beside it is named with the warning.
    /// </summary>
    [Fact]
    public async Task Pylv_apply_writes_the_file_and_names_the_caller()
    {
        if (PyLabview.Locate() is null) return;
        var work = Path.Combine(_dir, "apply");
        Directory.CreateDirectory(work);
        var vi = Path.Combine(work, "Pane Subject.vi");
        File.Copy(Fixture("base", "Pane Subject.vi"), vi);
        File.Copy(Fixture("base", "Pane Caller.vi"), Path.Combine(work, "Pane Caller.vi"));

        await using var server = await LvaiTestServer.StartAsync();
        var answer = JsonNode.Parse(await new BulkTools(server.Connection).PyApplyAsync(
            vi, """[{"op":"connection","terminal":"B","connection":"required"}]""",
            closeProject: false, verify: false))!;
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.False(BulkTools.ContainsCompiledCode(vi));

        var check = answer["steps"]!.AsArray().Single(s => s?["step"]?.GetValue<string>() == "callerCheck")!;
        Assert.Equal([Path.Combine(work, "Pane Caller.vi")],
            check["possibleCallers"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(["B"], check["madeRequired"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Contains("now REQUIRED", check["warning"]!.GetValue<string>());

        var ours = (await ExtractAsync(vi, "applied"))!;
        var labview = (await ExtractAsync(Fixture("v2-saved", "Pane Subject.vi"), "labview"))!;
        Assert.Equal(Words(labview).Wrappers, Words(ours).Wrappers);
        Assert.Equal(Words(labview).Slots, Words(ours).Slots);
    }

    /// <summary>
    /// A pattern change moves no terminal, yet a caller keeps its own copy of the pane and is "Bad
    /// linkage to subVI" until relinked (Scale.vi 4833 -> 4835 under Use Scale.vi, 2026-12-02). The
    /// caller beside the VI is named with that warning, as for a move.
    /// </summary>
    [Fact]
    public async Task Pylv_apply_names_the_callers_of_a_pattern_change()
    {
        if (PyLabview.Locate() is null) return;
        var work = Path.Combine(_dir, "pattern");
        Directory.CreateDirectory(work);
        var vi = Path.Combine(work, "Pane Subject.vi");
        File.Copy(Fixture("base", "Pane Subject.vi"), vi);
        File.Copy(Fixture("base", "Pane Caller.vi"), Path.Combine(work, "Pane Caller.vi"));

        await using var server = await LvaiTestServer.StartAsync();
        var answer = JsonNode.Parse(await new BulkTools(server.Connection).PyApplyAsync(
            vi, """[{"op":"conpane","pattern":4835}]""", closeProject: false, verify: false))!;
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());

        var check = answer["steps"]!.AsArray().Single(s => s?["step"]?.GetValue<string>() == "callerCheck")!;
        Assert.True(check["patternChanged"]!.GetValue<bool>());
        Assert.Equal([Path.Combine(work, "Pane Caller.vi")],
            check["possibleCallers"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Contains("Bad linkage to subVI", check["warning"]!.GetValue<string>());
    }

    [Fact]
    public void The_operation_drives_the_bundle_with_one_equals_argument() =>
        Assert.Equal([@"C:\b", "--connection=required=-odd label"],
            BulkTools.Operation.ParseAll(
                """[{"op":"connection","terminal":"-odd label","connection":"required"}]""")[0]
                .Arguments(@"C:\b\Main.xml", @"C:\b\Main_BDHb.xml", @"C:\b"));

    [Fact]
    public void The_operation_needs_no_diagram_heap() =>
        Assert.False(BulkTools.Operation.ParseAll(
            """[{"op":"connection","terminal":"B","connection":"optional"}]""")[0].NeedsSingleHeap);

    [Theory]
    [InlineData("""[{"op":"connection","connection":"required"}]""", "needs \"terminal\"")]
    [InlineData("""[{"op":"connection","terminal":"B"}]""", "needs \"connection\"")]
    [InlineData("""[{"op":"connection","terminal":"B","connection":"Required!"}]""", "required, recommended or optional")]
    public void A_bad_connection_operation_is_named(string json, string expected) =>
        Assert.Contains(expected,
            Assert.Throws<ArgumentException>(() => BulkTools.Operation.ParseAll(json)).Message);

    [Fact]
    public void Possible_callers_are_found_by_the_link_name_bytes()
    {
        var work = Path.Combine(_dir, "callers");
        Directory.CreateDirectory(Path.Combine(work, "sub"));
        var vi = Path.Combine(work, "Pane Subject.vi");
        File.Copy(Fixture("base", "Pane Subject.vi"), vi);
        File.Copy(Fixture("base", "Pane Caller.vi"), Path.Combine(work, "sub", "Pane Caller.vi"));
        // a VI that does not call it
        File.Copy(Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "dispatch-child",
                               "Worker", "Run Job.vi"), Path.Combine(work, "sub", "Run Job.vi"));

        var (callers, scanned, truncated) = BulkTools.PossibleCallers(vi);
        Assert.Equal([Path.Combine(work, "sub", "Pane Caller.vi")], callers);
        Assert.Equal(2, scanned);
        Assert.False(truncated);
    }
}
