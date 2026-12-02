using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// The user's review of 2026-12-02 on ATM_DQMH_Cold_10's main VI (docs/diagram-layout.md 7y): the
/// Current VI's Path, fed by nothing, slid to the diagram's left edge, 390 px before the Strip
/// Path it feeds, and the comment "Producer sends commands; consumer runs them" stood 80 px left
/// of all code.
/// Fixture: the REAL dump of the VI as the project holds it, before any layout.
/// </summary>
public sealed class LayoutSourceNodeTests(ITestOutputHelper output)
{
    private static DiagramModel Load() =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "cold10-atm-main-original.txt")));

    [Fact]
    public void A_node_fed_by_nothing_stands_before_what_it_feeds()
    {
        var model = Load();
        var plan = DiagramLayout.Plan(model);
        Box P(int index) => plan.Predicted[model.Top.Objects.Single(o => o.Index == index).Key];
        var (path, strip) = (P(17), P(14));
        output.WriteLine($"Current VI's Path {path.L}..{path.R}, Strip Path from {strip.L}");
        // until 7y: at x 0, 390 px before it
        Assert.InRange(strip.L - path.R, 0, DiagramLayout.ColumnGap + 8);
    }

    /// <summary>A comment hung on a node that alone makes the diagram larger goes inside it: DQMH's
    /// Status Updated had "Send the Status Updated event ..." under Broadcast, 72 px below all code.
    /// Fixture: the REAL dump of the VI as ATM_20261118_kalt2 holds it, before any layout.</summary>
    [Fact]
    public void A_comment_does_not_make_the_diagram_larger()
    {
        var model = DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "dqmh-status-updated-original.txt")));
        var plan = DiagramLayout.Plan(model);
        var note = plan.Predicted[model.Top.Objects.Single(o => o.Index == 10).Key];
        // everything else, the DQMH note banner at the top too
        var code = Box.Union(model.Top.Objects.Where(o => o.Index != 10 && plan.Predicted.ContainsKey(o.Key))
                                 .Select(o => LayoutDensityTests.Whole(model, plan, o)));
        output.WriteLine($"comment {note}, the rest {code}");
        // until 7y at 272..344, under all of it
        Assert.True(note.T >= code.T && note.B <= code.B && note.L >= code.L && note.R <= code.R,
            $"the comment {note} reaches out of the rest's {code}");
    }

    [Fact]
    public void Nis_clean_up_is_off_unless_switched_on()
    {
        if (Environment.GetEnvironmentVariable("LABVIEWMCP_NI_FALLBACK") is not null) return;
        Assert.False(DiagramLayoutTools.NiFallbackEnabled);
    }
}
