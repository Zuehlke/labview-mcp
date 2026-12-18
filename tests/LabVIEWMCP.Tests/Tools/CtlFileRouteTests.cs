// CtlFileRouteTests.cs - lvai_replace_controls' FILE route for .ctl replacements (issue #259,
// 2026-12-18): each control of an EXISTING VI built anew from its .ctl's front-panel object with no
// LabVIEW, as a palette drop builds it. The fixture is the issue's probe composed with classic
// controls (Fixtures/restyle-ctl/Classic Probe.vi): error in/out, numerics, Booleans, strings,
// paths and enums, each a control and an indicator. Checked from the files: block diagram and save
// version unchanged, every control replaced on the file route, drawn only in its .ctl's colours
// (LabVIEW's Replace left classic D2D2D2/FAFAFA there and renamed "Boolean" and "Path" - measured
// with route "labview" on LabVIEW 2026), and Silver's embedded images carried into the VI.
// SKIPS without the bundled interpreter or an installed LabVIEW 2026 palette.
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

[Collection("StaleInMemoryGuard")]
public sealed class CtlFileRouteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ctlfile-" + Guid.NewGuid().ToString("n")[..8]);

    private static readonly string[] Labels =
        ["error in", "error out", "Numeric", "Numeric Out", "Boolean", "LED", "String", "String Out", "Path", "Path Out", "Enum", "Enum Out"];

    public CtlFileRouteTests()
    {
        Directory.CreateDirectory(_dir);
        StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(
            new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase));
    }

    public void Dispose()
    {
        StaleInMemoryGuard.Override = null;
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static bool Ready(string palette) =>
        PyLabview.Locate() is not null && StatusTools.ScriptsDirectory() is not null
        && Directory.Exists(Path.Combine(InstalledLabView.Ni, "LabVIEW 2026", "vi.lib", palette));

    private string Probe()
    {
        var vi = Path.Combine(_dir, "Classic Probe.vi");
        File.Copy(Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "restyle-ctl", "Classic Probe.vi"), vi);
        return vi;
    }

    private async Task<(string Main, string Bd)> Extract(string vi)
    {
        var dir = Path.Combine(_dir, "x-" + Guid.NewGuid().ToString("n")[..6]);
        var main = JsonNode.Parse(await new PyLabviewTools(null!).ExtractAsync(vi, dir, annotate: false, 120, default))!["mainXml"]!.GetValue<string>();
        return (await File.ReadAllTextAsync(main), await File.ReadAllTextAsync(PaletteLookReplace.Heap(main, "BDHb")));
    }

    [Theory]
    [InlineData("fuse", "NXG_controls", false)]
    [InlineData("silver", "silver_ctls", true)]     // Silver draws from embedded PNGs: they must come along
    public async Task A_palette_is_built_into_an_existing_VI_from_each_ctl(string style, string palette, bool images)
    {
        if (!Ready(palette)) return;
        var vi = Probe();
        var version = SaveVersions.Of(vi);
        var (_, bdBefore) = await Extract(vi);

        var answer = JsonNode.Parse(await new ControlLookTools(null!).ReplaceControlsAsync(vi, controlStyle: style, route: "file"))!;

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        var entries = answer["replacements"]!.AsArray().OfType<JsonObject>().ToList();
        Assert.Equal(Labels.Order(StringComparer.Ordinal), entries.Select(e => e["control"]!.GetValue<string>()).Order(StringComparer.Ordinal));
        foreach (var e in entries)
        {
            Assert.True(e["replaced"]!.GetValue<bool>(), e.ToJsonString());
            Assert.Equal("file", e["route"]!.GetValue<string>());
            Assert.Empty(e["foreignColours"]!.AsArray());
        }
        Assert.NotNull(answer["backupPath"]);
        Assert.Equal(version, SaveVersions.Of(vi));
        Assert.False(BulkTools.ContainsCompiledCode(vi));
        var (main, bd) = await Extract(vi);
        Assert.Equal(bdBefore, bd);
        Assert.Equal(images, main.Contains("<MNGI>", StringComparison.Ordinal) || main.Contains("<DSIM>", StringComparison.Ordinal));
    }

    [Fact]
    public void The_file_routes_results_and_what_went_to_LabVIEW_make_one_answer()
    {
        var file = new JsonObject { ["control"] = "a", ["replaced"] = true, ["route"] = "file", ["typeKept"] = true, ["foreignColours"] = new JsonArray() };
        var skippedOne = new ControlLook.Replacement("b", "B.ctl", "controlStyle", false);
        var outcome = new CtlFileReplace.Outcome([file], [(skippedOne, "typedefInstance", "a typedef")], "backup.vi");
        var step = new JsonObject
        {
            ["ok"] = true,
            ["replacements"] = new JsonArray(new JsonObject
            {
                ["control"] = "b", ["replaced"] = true, ["typeKept"] = true, ["foreignColours"] = new JsonArray("00D2D2D2"),
            }),
        };

        ControlLookTools.MergeFileRoute(step, outcome, fileOnly: false);

        Assert.Equal("mixed", step["route"]!.GetValue<string>());
        Assert.Equal(["file", "labview"], step["replacements"]!.AsArray().Select(r => r!["route"]!.GetValue<string>()));
        Assert.Equal("typedefInstance", step["fileRouteSkipped"]![0]!["kind"]!.GetValue<string>());
        Assert.Equal("backup.vi", step["backupPath"]!.GetValue<string>());
        Assert.True(step["ok"]!.GetValue<bool>());
        Assert.Contains("colours not from their .ctl", step["note"]!.GetValue<string>());

        // with route "file" the refusal is the answer, and nothing went to LabVIEW
        var fileOnly = new JsonObject { ["ok"] = true, ["replacements"] = new JsonArray() };
        ControlLookTools.MergeFileRoute(fileOnly, outcome, fileOnly: true);
        Assert.False(fileOnly["ok"]!.GetValue<bool>());
        Assert.Equal("typedefInstance", fileOnly["replacements"]![1]!["refused"]!.GetValue<string>());
        Assert.Null(fileOnly["fileRouteSkipped"]);
    }
}
