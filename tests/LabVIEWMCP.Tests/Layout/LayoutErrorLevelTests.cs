using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// The user's review of Cold_10's Start Module and Stop Module, 2026-12-02
/// (docs/diagram-layout.md 7ae). Fixtures: the REAL dumps of both VIs before any layout.
/// </summary>
public sealed class LayoutErrorLevelTests(ITestOutputHelper output)
{
    private static DiagramModel Load(string name) =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", name)));

    /// <summary>Banded as independent chains, Start Module kept only error in and error out on
    /// the rail, at the bottom, and the error wire climbed to Module Main VI Info at the top and
    /// dropped again after Broadcast Events. Its error wire runs straight from one band into the
    /// next: one sequence, laid out on one level.</summary>
    [Fact]
    public void An_error_wire_through_several_chains_in_series_stays_on_one_level()
    {
        var model = Load("cold10-start-module-original.txt");
        var plan = DiagramLayout.Plan(model);
        int Error(DObject o, string term) =>
            plan.Predicted[o.Key].T + (o.IsControlTerminal ? plan.Predicted[o.Key].H / 2
                : o.Terms.First(t => t.Name == term).Box.T + 4 - o.Box.T);
        var errorIn = model.Top.Objects.Single(o => o.OwnName == "error in");
        var errorOut = model.Top.Objects.Single(o => o.OwnName == "error out");
        var subVis = model.Top.Objects.Where(o => o.Class == "SubVI" && o.Terms.Any(t => t.Name == "error out")).ToList();
        var levels = subVis.Select(n => Error(n, "error out")).Append(Error(errorIn, "")).Append(Error(errorOut, "")).ToList();
        output.WriteLine(string.Join(", ", levels));
        Assert.True(levels.Max() - levels.Min() <= 8, $"error levels {string.Join(", ", levels)}");
    }

    /// <summary>The empty False frame of Stop Module's Elapsed Time case carries a six-line
    /// label. Its band over the code made the case 235 px high for 115 px of code, and the loop
    /// and every structure round it as much; the outer case was 581 px high. 526 px since
    /// 2026-12-04 (510 before): the inner case keeps a 16 px lane under it for the wire that has
    /// to pass it (BypassLane, docs/diagram-layout.md 8c).</summary>
    [Fact]
    public void A_label_over_an_empty_frame_takes_no_band_over_the_code()
    {
        var model = Load("cold10-stop-module-original.txt");
        var plan = DiagramLayout.Plan(model);
        var outer = plan.Sizes.Single(s => s.ApplyPath == "T");
        output.WriteLine($"outer case {outer.FrameW} x {outer.FrameH}");
        Assert.True(outer.FrameH <= 536, $"outer case {outer.FrameH} px high");
    }
}
