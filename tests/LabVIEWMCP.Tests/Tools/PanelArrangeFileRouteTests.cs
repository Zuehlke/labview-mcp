// PanelArrangeFileRouteTests.cs - the `cleanUpPanel` step's FILE route (2026-12-06): a front panel
// arranged as LabVIEW's Clean Up Panel (NI's Arrange FP) arranges it, written into the VI with no
// LabVIEW. The reference is LabVIEW's own run of that algorithm on the same composed VI
// (Fixtures/panel-layout: "Composed X.vi" as the composer wrote it, "LabVIEW X.vi" after
// lvai_generate_vi's LabVIEW step that day): every rectangle of the panel heap must be LabVIEW's.
// SKIPS where the bundled interpreter is missing.
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

[Collection("StaleInMemoryGuard")]
public sealed class PanelArrangeFileRouteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "panelarr-" + Guid.NewGuid().ToString("n")[..8]);

    public PanelArrangeFileRouteTests()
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

    private static string Fixture(string name) =>
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "panel-layout", name);

    private static bool Ready() => PyLabview.Locate() is not null && StatusTools.ScriptsDirectory() is not null;

    /// <summary>Every rectangle of the front panel heap, in file order - positions, sizes, the
    /// clusters' own frames, the window.</summary>
    private async Task<List<string>> Rectangles(string vi)
    {
        var dir = Path.Combine(_dir, "x-" + Guid.NewGuid().ToString("n")[..6]);
        var answer = JsonNode.Parse(await new PyLabviewTools(null!).ExtractAsync(vi, dir, annotate: false, 120, default))!;
        var main = answer["mainXml"]!.GetValue<string>();
        var fp = Path.Combine(dir, Path.GetFileNameWithoutExtension(main) + "_FPHb.xml");
        return [.. File.ReadAllLines(fp).Select(l => l.Trim())
                       .Where(l => l.StartsWith("<bounds>") || l.StartsWith("<pBounds>") ||
                                   l.StartsWith("<origin>") || l.StartsWith("<docBounds>"))];
    }

    /// <summary>
    /// Four of the ten probes measured that day: a control off the pane (moved as a block below the
    /// arranged ones), terminals in the middle columns of 4833 (a lower-middle terminal reaches the
    /// pane's bottom, so it shares the error clusters' row), no terminal at the pane's top, and a
    /// class member's 4815 pane.
    /// </summary>
    [Theory]
    [InlineData("P3 Off Pane")]
    [InlineData("P5 Middle Slots")]
    [InlineData("P7 No Top Row")]
    [InlineData("P9 Class Pattern")]
    public async Task The_file_route_arranges_the_panel_as_LabVIEWs_Clean_Up_Panel_does(string probe)
    {
        if (!Ready()) return;
        var vi = Path.Combine(_dir, probe + ".vi");
        File.Copy(Fixture("Composed " + probe + ".vi"), vi);
        var version = SaveVersions.Of(vi);
        var step = await new DiagramCleanup(null!).RunPanelAsync(vi, AixmlBackend.PyLabview, 120, default);
        Assert.True(step["ok"]!.GetValue<bool>(), step.ToJsonString());
        Assert.Equal("file", step["route"]!.GetValue<string>());
        Assert.Equal(version, SaveVersions.Of(vi));
        Assert.False(BulkTools.ContainsCompiledCode(vi));
        Assert.Equal(await Rectangles(Fixture("LabVIEW " + probe + ".vi")), await Rectangles(vi));
    }

    [Fact]
    public async Task Arranging_a_panel_LabVIEW_arranged_moves_nothing()
    {
        if (!Ready()) return;
        var vi = Path.Combine(_dir, "again.vi");
        File.Copy(Fixture("LabVIEW P5 Middle Slots.vi"), vi);
        var step = await new DiagramCleanup(null!).RunPanelAsync(vi, AixmlBackend.PyLabview, 120, default);
        Assert.True(step["ok"]!.GetValue<bool>(), step.ToJsonString());
        Assert.Equal(0, step["moved"]!.GetValue<int>());
        Assert.Equal(await Rectangles(Fixture("LabVIEW P5 Middle Slots.vi")), await Rectangles(vi));
    }

    /// <summary>An error cluster on the panel is NI's palette object since 2026-12-07
    /// (Error In 3D.ctl / Error Out 3D.ctl, composed whole), so its frame is the palette's own,
    /// (18, 0, 139, 155) for both. Until that day the composer built it field by field and sized the
    /// pane around the fields as LabVIEW does on load - (19, 4, 144, 104) for error in, after a
    /// 194 px control earlier still.</summary>
    /// <summary>
    /// The type table survives the arrangement. lvheap.Bundle rewrites raw types for READING - a
    /// TLS configuration refnum (RefType 36, which pylabview keeps raw) inline - and the script
    /// saved that view back: pylabview lost the refnum's bytes and LabVIEW refused the VI with
    /// load error 1 (t243 of the branch acceptance project, 2026-12-10). The fixture is that VI as
    /// the composer wrote it.
    /// </summary>
    [Fact]
    public async Task Arranging_keeps_a_raw_refnum_type_as_pylabview_wrote_it()
    {
        if (!Ready()) return;
        var vi = Path.Combine(_dir, "tls.vi");
        File.Copy(Fixture("Composed TLS Refnum.vi"), vi);
        var before = await TypeTable(vi);
        var step = await new DiagramCleanup(null!).RunPanelAsync(vi, AixmlBackend.PyLabview, 120, default);
        Assert.True(step["ok"]!.GetValue<bool>(), step.ToJsonString());
        Assert.Equal("file", step["route"]!.GetValue<string>());
        var after = await TypeTable(vi);
        Assert.Contains(before, l => l.Contains("Type=\"Refnum\" Format=\"bin\""));
        Assert.Equal(before, after);
    }

    /// <summary>The VCTP section's TypeDesc lines as pylabview extracts them (file names dropped).</summary>
    private async Task<List<string>> TypeTable(string vi)
    {
        var dir = Path.Combine(_dir, "t-" + Guid.NewGuid().ToString("n")[..6]);
        var answer = JsonNode.Parse(await new PyLabviewTools(null!).ExtractAsync(vi, dir, annotate: false, 120, default))!;
        var text = File.ReadAllText(answer["mainXml"]!.GetValue<string>());
        var vctp = text[text.IndexOf("<VCTP>", StringComparison.Ordinal)..text.IndexOf("</VCTP>", StringComparison.Ordinal)];
        return [.. vctp.Split('\n').Select(l => System.Text.RegularExpressions.Regex.Replace(l.Trim(), "File=\"[^\"]*\"", ""))
                       .Where(l => l.StartsWith("<TypeDesc"))];
    }

    [Fact]
    public async Task A_composed_error_cluster_has_the_palette_controls_size()
    {
        if (!Ready() || AixmlComposer.Locate(out _) is not { } setup) return;
        var vi = Path.Combine(_dir, "P4.vi");
        var composed = await AixmlComposer.ComposeAsync(setup, Fixture("P4 Single.xml"), vi, [], 120, default);
        Assert.True(composed.Written, composed.Message);
        var mine = await Rectangles(vi);
        Assert.Equal(2, mine.Count(l => l == "<bounds>(18, 0, 139, 155)</bounds>"));
        Assert.DoesNotContain(mine, l => l.Contains("(19, 4, 148, 190)"));
        Assert.DoesNotContain(mine, l => l.Contains("(19, 4, 144, 104)"));
    }

    [Fact]
    public void The_scripts_refusal_line_becomes_a_kind_and_a_detail()
    {
        Assert.Equal(("paneTurned", "the pane is turned"),
                     DiagramCleanup.PanelScriptRefusal("noise\nCANNOT ARRANGE (paneTurned): the pane is turned\n"));
        Assert.Equal("scriptFailed", DiagramCleanup.PanelScriptRefusal("Traceback ...").Kind);
    }
}
