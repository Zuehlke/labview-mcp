// DiagramEditToolsTests.cs - lvai_delete_node and lvai_insert_node (2026-12-15): one node deleted
// from, or one subVI or primitive put into a wire of, an EXISTING VI, in the file with no LabVIEW.
// The fixtures are VIs LabVIEW 2026 saved itself (Fixtures/diagram-edit): Chain.vi (A -> B),
// ChainC.vi (A -> C -> B), Num.vi and a DQMH Main.vi of the ATM cold build. The heap edits are
// checked edit by edit in Python\test_diagram_edit.py, against the OTHER file LabVIEW saved; here
// the tools' own sequence: refusals, dry runs, the read-back gate, the backup and the pin.
// SKIPS where the bundled interpreter is missing.
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

[Collection("StaleInMemoryGuard")]
public sealed class DiagramEditToolsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "diagedit-" + Guid.NewGuid().ToString("n")[..8]);
    private Dictionary<string, (string, bool)> _held = new(StringComparer.OrdinalIgnoreCase);

    public DiagramEditToolsTests()
    {
        Directory.CreateDirectory(_dir);
        StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(_held);
        DiagramEditTools.ReadExecState = _ => Task.FromResult<ExecStateReading?>(null);
        DiagramEditTools.LabViewPids = () => [];
    }

    public void Dispose()
    {
        StaleInMemoryGuard.Override = null;
        DiagramEditTools.ReadExecState = null;
        DiagramEditTools.LabViewPids = null;
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static string Fixtures => Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "diagram-edit");

    private static bool Ready() => PyLabview.Locate() is not null && StatusTools.ScriptsDirectory() is not null;

    /// <summary>The fixture folder copied whole - a subVI links relative to its caller.</summary>
    private string Copy(string name)
    {
        foreach (var f in Directory.GetFiles(Fixtures, "*.vi"))
            File.Copy(f, Path.Combine(_dir, Path.GetFileName(f)), overwrite: true);
        return Path.Combine(_dir, name);
    }

    /// <summary>The heap edits themselves, against LabVIEW's own saves (Python\test_diagram_edit.py).</summary>
    [Fact]
    public async Task The_heap_edits_wire_what_LabVIEW_wires()
    {
        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_diagram_edit.py");
        // each class in a process of its own: one after another they took 33 to 84 s (2026-12-23)
        var classes = System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(script), @"(?m)^class (\w+)\(Base\)")
            .Select(m => m.Groups[1].Value).ToList();
        Assert.True(classes.Count >= 9, string.Join(", ", classes));
        using var four = new SemaphoreSlim(4);
        await Task.WhenAll(classes.Select(async name =>
        {
            await four.WaitAsync();
            try
            {
                var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root, name], 600, CancellationToken.None);
                Assert.True(run.ExitCode == 0, name + ": " + run.StdErr + run.StdOut);
                Assert.DoesNotContain("Ran 0 tests", run.StdErr);
            }
            finally { four.Release(); }
        }));
    }

    [Fact]
    public async Task A_bypassed_delete_is_written_verified_and_backed_up_in_the_pinned_version()
    {
        if (!Ready()) return;
        var vi = Copy("ChainC.vi");
        var version = SaveVersions.Of(vi);
        var answer = JsonNode.Parse(await new DiagramEditTools().DeleteNodeAsync(vi, nodeName: "C.vi", bypass: "auto"))!;
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.True(answer["verified"]!.GetValue<bool>());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        Assert.Equal("error in", answer["bypassed"]![0]!["input"]!.GetValue<string>());
        Assert.True(File.Exists(answer["backupPath"]!.GetValue<string>()));
        Assert.Equal(version, SaveVersions.Of(vi));
        Assert.False(BulkTools.ContainsCompiledCode(vi));
    }

    [Fact]
    public async Task An_insert_is_written_and_verified()
    {
        if (!Ready()) return;
        var vi = Copy("Chain.vi");
        var tools = new DiagramEditTools();
        var plan = JsonNode.Parse(await tools.DeleteNodeAsync(vi, nodeName: "B.vi", dryRun: true))!;
        var bUid = plan["node"]!["uid"]!.GetValue<string>();
        var aUid = JsonNode.Parse(await tools.DeleteNodeAsync(vi, nodeName: "A.vi", dryRun: true))!["node"]!["uid"]!.GetValue<string>();
        var answer = JsonNode.Parse(await tools.InsertNodeAsync(vi, aUid, "error out", bUid, "error in", call: "C.vi"))!;
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.True(answer["verified"]!.GetValue<bool>());
        Assert.Contains(answer["linksAdded"]!.AsArray(), l => l!["record"]!.GetValue<string>() == "IUVI");
    }

    [Fact]
    public async Task A_dry_run_and_a_refusal_write_nothing()
    {
        if (!Ready()) return;
        var vi = Copy("ChainC.vi");
        var before = await File.ReadAllBytesAsync(vi);
        var tools = new DiagramEditTools();

        var plan = JsonNode.Parse(await tools.DeleteNodeAsync(vi, nodeName: "C.vi", bypass: "auto", dryRun: true))!;
        Assert.True(plan["dryRun"]!.GetValue<bool>(), plan.ToJsonString());
        var refused = JsonNode.Parse(await tools.DeleteNodeAsync(vi, nodeName: "Nope.vi"))!;
        Assert.Equal("nodeNotFound", refused["errorKind"]!.GetValue<string>());
        var wrong = JsonNode.Parse(await tools.DeleteNodeAsync(vi, nodeName: "C.vi", bypass: "[[\"error out\",\"error in\"]]"))!;
        Assert.Equal("terminalDirection", wrong["errorKind"]!.GetValue<string>());

        Assert.Equal(before, await File.ReadAllBytesAsync(vi));
    }

    [Fact]
    public async Task A_VI_LabVIEW_holds_is_refused()
    {
        if (!Ready()) return;
        var vi = Copy("ChainC.vi");
        _held[vi] = ("main", false);
        var answer = JsonNode.Parse(await new DiagramEditTools().DeleteNodeAsync(vi, nodeName: "C.vi"))!;
        Assert.Equal("viInMemory", answer["errorKind"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_broken_result_is_ok_false_with_the_file_kept_and_its_backup_named()
    {
        if (!Ready()) return;
        var vi = Copy("ChainC.vi");
        DiagramEditTools.ReadExecState = _ => Task.FromResult<ExecStateReading?>(new ExecStateReading(0, "", 0, ""));
        var answer = JsonNode.Parse(await new DiagramEditTools().DeleteNodeAsync(vi, nodeName: "C.vi"))!;
        Assert.False(answer["ok"]!.GetValue<bool>());
        Assert.True(answer["saved"]!.GetValue<bool>());
        Assert.Equal(0, answer["execState"]!.GetValue<int>());
        Assert.True(File.Exists(answer["backupPath"]!.GetValue<string>()));
    }

    [Fact]
    public async Task A_VI_LabVIEW_cannot_open_afterwards_is_not_ok_and_the_file_goes_back()
    {
        // issue #254, 2026-12-17: execState -1 ("Could not load block diagram") was answered as
        // ok true, executable true, with the unloadable file left in place
        if (!Ready()) return;
        var vi = Copy("ChainC.vi");
        var before = await File.ReadAllBytesAsync(vi);
        byte[] loaded = [];
        DiagramEditTools.ReadExecState = p =>
        {
            loaded = File.ReadAllBytes(p);
            return Task.FromResult<ExecStateReading?>(new ExecStateReading(-1, "", 42, "LabVIEW load error code 6"));
        };
        var answer = JsonNode.Parse(await new DiagramEditTools().DeleteNodeAsync(vi, nodeName: "C.vi", bypass: "auto"))!;
        Assert.False(answer["ok"]!.GetValue<bool>());
        Assert.Equal("viDoesNotLoad", answer["errorKind"]!.GetValue<string>());
        Assert.Null(answer["executable"]);
        Assert.Equal(-1, answer["execState"]!.GetValue<int>());
        Assert.Contains("load error code 6", answer["openError"]!.GetValue<string>());
        Assert.False(answer["saved"]!.GetValue<bool>());
        Assert.True(answer["restored"]!.GetValue<bool>());
        Assert.NotEqual(before, loaded);                          // LabVIEW was asked about the EDITED file
        Assert.Equal(before, await File.ReadAllBytesAsync(vi));   // and the one before it is back
    }

    [Fact]
    public async Task LabVIEW_ending_during_the_check_is_ok_false_never_a_silent_null()
    {
        // PCTests, 2026-12-15: LabVIEW vanished while loading the edited VI, and the answer was
        // ok true with execState null
        if (!Ready()) return;
        var vi = Copy("ChainC.vi");
        var pids = new[] { 4711 };
        DiagramEditTools.LabViewPids = () => pids;
        DiagramEditTools.ReadExecState = _ => { pids = []; return Task.FromResult<ExecStateReading?>(null); };
        try
        {
            var answer = JsonNode.Parse(await new DiagramEditTools().DeleteNodeAsync(vi, nodeName: "C.vi"))!;
            Assert.False(answer["ok"]!.GetValue<bool>());
            Assert.Equal("labviewVanished", answer["errorKind"]!.GetValue<string>());
            Assert.Equal(4711, answer["labviewPidsGone"]![0]!.GetValue<int>());
            Assert.True(File.Exists(answer["backupPath"]!.GetValue<string>()));
        }
        finally { DiagramEditTools.LabViewPids = () => []; }
    }

    [Fact]
    public async Task No_LabVIEW_before_the_check_stays_ok_with_execState_unread()
    {
        if (!Ready()) return;
        var vi = Copy("ChainC.vi");
        DiagramEditTools.LabViewPids = () => [];
        try
        {
            var answer = JsonNode.Parse(await new DiagramEditTools().DeleteNodeAsync(vi, nodeName: "C.vi"))!;
            Assert.True(answer["ok"]!.GetValue<bool>());
            Assert.Null(answer["errorKind"]);
            Assert.NotNull(answer["execStateNote"]);
        }
        finally { DiagramEditTools.LabViewPids = () => []; }
    }

    // ---- lvai_set_wire_labels (2026-12-22)

    [Fact]
    public async Task Wire_labels_have_LabVIEWs_form_and_stay_on_their_wires()
    {
        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_wire_labels.py");
        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 300, CancellationToken.None);
        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
    }

    [Fact]
    public async Task A_wire_label_is_listed_written_and_verified_in_the_pinned_version()
    {
        if (!Ready()) return;
        var vi = Copy("Num.vi");
        var version = SaveVersions.Of(vi);
        var tools = new DiagramEditTools();
        var before = File.ReadAllBytes(vi);
        var list = JsonNode.Parse(await tools.SetWireLabelsAsync(vi))!;
        var x = list["wires"]!.AsArray().Single(w => w!["to"]!.AsArray().Count == 2)!;
        Assert.Null(x["label"]);
        Assert.Equal(before, File.ReadAllBytes(vi));                    // listing writes nothing

        var labels = new JsonArray(new JsonObject
        {
            ["fromUid"] = x["fromUid"]!.GetValue<string>(), ["fromTerminal"] = x["fromTerminal"]!.GetValue<string>(), ["text"] = "Speed",
        }).ToJsonString();
        var answer = JsonNode.Parse(await tools.SetWireLabelsAsync(vi, labels, overlap: true))!;
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.True(answer["verified"]!.GetValue<bool>());
        Assert.True(File.Exists(answer["backupPath"]!.GetValue<string>()));
        Assert.Equal(version, SaveVersions.Of(vi));
        Assert.False(BulkTools.ContainsCompiledCode(vi));
        var after = JsonNode.Parse(await tools.SetWireLabelsAsync(vi))!["wires"]!.AsArray();
        Assert.Equal("Speed", after.Single(w => w!["label"] is not null)!["label"]!.GetValue<string>());
        Assert.Equal(list["wires"]!.AsArray().Count, after.Count);
    }

    [Theory]
    [InlineData(null, 0, false)]
    [InlineData("[{\"fromUid\":\"7\",\"fromTerminal\":\"y\",\"text\":\"Speed\"}]", 1, false)]
    [InlineData("[{\"fromUid\":7,\"text\":\"\"}]", 1, false)]
    [InlineData("[]", 0, true)]
    [InlineData("nonsense", 0, true)]
    [InlineData("[{\"fromUid\":\"7\"}]", 0, true)]
    [InlineData("[{\"text\":\"Speed\"}]", 0, true)]
    [InlineData("[{\"fromUid\":\"7\",\"label\":\"Speed\",\"text\":\"x\"}]", 0, true)]
    public void Wire_labels_are_a_list_of_source_and_text(string? json, int count, bool refused)
    {
        var labels = DiagramEditTools.ParseWireLabels(json, out var problem);
        Assert.Equal(refused, problem is not null);
        Assert.Equal(count, labels?.Count ?? 0);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("auto", true)]
    [InlineData("AUTO", true)]
    [InlineData("[[\"error in\",\"error out\"]]", true)]
    [InlineData("[[\"error in\"]]", false)]
    [InlineData("[]", false)]
    [InlineData("nonsense", false)]
    public void Bypass_is_auto_or_a_list_of_pairs(string? bypass, bool accepted)
    {
        var parsed = DiagramEditTools.ParseBypass(bypass, out var problem);
        Assert.Equal(accepted, parsed is not null);
        Assert.Equal(bypass is not null && !accepted, problem is not null);
    }

    [Fact]
    public async Task Arguments_that_ask_for_nothing_are_refused()
    {
        var tools = new DiagramEditTools();
        var vi = Copy("Chain.vi");
        Assert.Equal("badArguments", JsonNode.Parse(await tools.DeleteNodeAsync(vi))!["errorKind"]!.GetValue<string>());
        Assert.Equal("badArguments", JsonNode.Parse(await tools.InsertNodeAsync(vi, "1"))!["errorKind"]!.GetValue<string>());
        Assert.Equal("badArguments", JsonNode.Parse(await tools.InsertNodeAsync(vi, "1", call: "C.vi", node: "Add"))!["errorKind"]!.GetValue<string>());
        Assert.Equal("badArguments", JsonNode.Parse(await tools.DeleteNodeAsync(Path.ChangeExtension(vi, ".ctl"), nodeUid: "1"))!["errorKind"]!.GetValue<string>());
    }

    // ---- lvai_set_control_fonts (2026-12-26)

    [Fact]
    public async Task Control_fonts_are_what_LabVIEW_writes()
    {
        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_control_fonts.py");
        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 120, CancellationToken.None);
        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
    }

    [Fact]
    public async Task A_control_font_is_listed_planned_written_and_verified_in_the_pinned_version()
    {
        if (!Ready()) return;
        var vi = Copy("Num.vi");
        var version = SaveVersions.Of(vi);
        var before = File.ReadAllBytes(vi);
        var tools = new DiagramEditTools();
        var list = JsonNode.Parse(await tools.SetControlFontsAsync(vi))!;
        var name = list["controls"]!.AsArray().First(c => c!["text"] is not null)!["control"]!.GetValue<string>();
        var fonts = new JsonArray(new JsonObject { ["control"] = name, ["size"] = 24, ["bold"] = true, ["align"] = "center" }).ToJsonString();
        var plan = JsonNode.Parse(await tools.SetControlFontsAsync(vi, fonts, dryRun: true))!;
        Assert.Equal(24, plan["fonts"]![0]!["after"]!["size"]!.GetValue<int>());
        Assert.Equal(before, File.ReadAllBytes(vi));

        var answer = JsonNode.Parse(await tools.SetControlFontsAsync(vi, fonts))!;
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.True(answer["verified"]!.GetValue<bool>());
        Assert.True(answer["fonts"]![0]!["grewBy"]!.GetValue<int>() > 0);
        Assert.Equal(version, SaveVersions.Of(vi));
        Assert.False(BulkTools.ContainsCompiledCode(vi));
        var after = JsonNode.Parse(await tools.SetControlFontsAsync(vi))!["controls"]!.AsArray()
            .Single(c => c!["control"]!.GetValue<string>() == name)!["text"]!;
        Assert.Equal((24, true, "center"), (after["size"]!.GetValue<int>(), after["bold"]!.GetValue<bool>(), after["align"]!.GetValue<string>()));

        var written = File.ReadAllBytes(vi);
        var refused = JsonNode.Parse(await tools.SetControlFontsAsync(vi, """[{"control":"No Such","size":9}]"""))!;
        Assert.Equal("controlNotFound", refused["errorKind"]!.GetValue<string>());
        Assert.Contains(name, refused["error"]!.GetValue<string>());
        Assert.Equal(written, File.ReadAllBytes(vi));
    }

    [Theory]
    [InlineData("""[{"control":"A","size":14,"bold":true}]""", null)]
    [InlineData("""[{"control":"A","part":"label","color":"#FF0000"}]""", null)]
    [InlineData("""[{"control":"A"}]""", "sets nothing")]
    [InlineData("""[{"size":14}]""", "control")]
    [InlineData("""[{"control":"A","size":"14"}]""", "whole number")]
    [InlineData("""[{"control":"A","size":0}]""", "whole number")]
    [InlineData("""[{"control":"A","fontSize":14}]""", "the keys are")]
    [InlineData("""[{"control":"A","align":"middle"}]""", "center")]
    [InlineData("""[{"control":"A","color":"red"}]""", "RRGGBB")]
    [InlineData("nonsense", "JSON array")]
    public void Fonts_are_checked_key_by_key(string json, string? says)
    {
        DiagramEditTools.ParseFonts(json, out var problem);
        if (says is null) Assert.Null(problem); else Assert.Contains(says, problem);
    }
}
