using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// The top-level rail is one error path. In the ATM's main VI the rail comes from Release Queue
/// into Merge Errors' SECOND input. With Merge's first input on the rail and Stop Module standing
/// on the rail in the column between, the rail stepped down 18 px into Merge and ran under Stop
/// Module (the user's review of 2026-12-01, docs/diagram-layout.md 7p). With one structure on the
/// chain, the column choice stands: DQMH's Close Module keeps Module Did Stop on its rail.
/// Fixtures: the REAL dumps of both VIs as our layout left them.
/// </summary>
public sealed class LayoutMergeRailTests(ITestOutputHelper output)
{
    private static DiagramModel Load(string name) =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", name)));

    private static int TermY(LayoutPlan plan, DObject o, Term t) => plan.Predicted[o.Key].T + t.Box.T - o.Box.T + t.Box.H / 2;

    [Fact]
    public void Merge_errors_meets_the_rail_on_the_input_the_rail_feeds()
    {
        var model = Load("atm-main-ours.txt");
        var plan = DiagramLayout.Plan(model);
        var top = model.Top;
        var release = top.Objects.Single(o => o.Index == 9);
        var merge = top.Objects.Single(o => o.Index == 8);
        var outTerm = release.Terms.Single(t => t.Name == "error out");
        var wire = top.Wires.Single(w => w.Ends.Any(e => e.X == outTerm.Box.L && e.Y == outTerm.Box.T));
        var input = merge.Terms.Single(t => !t.Source && wire.Ends.Any(e => e.X == t.Box.L && e.Y == t.Box.T));
        var (a, b) = (TermY(plan, release, outTerm), TermY(plan, merge, input));
        output.WriteLine($"Release Queue error out {a}, its Merge Errors input {b}");
        Assert.InRange(b - a, -1, 1);
        // and Stop Module is off the rail, above it
        var stop = top.Objects.Single(o => o.Index == 10);
        Assert.True(plan.Predicted[stop.Key].B <= a - 4, $"Stop Module reaches {plan.Predicted[stop.Key].B}, the rail is at {a}");
    }

    [Fact]
    public void One_structure_keeps_the_column_rail()
    {
        var model = Load("dqmh-close-module-ours.txt");
        var plan = DiagramLayout.Plan(model);
        var top = model.Top;
        var errorIn = top.Objects.Single(o => o.OwnName == "error in");
        var didStop = top.Objects.Single(o => o.Index == 6);
        var a = plan.Predicted[errorIn.Key].T + errorIn.Box.H / 2;
        var b = TermY(plan, didStop, didStop.Terms.First(t => t.Name == "error in"));
        output.WriteLine($"error in {a}, Module Did Stop's error in {b}");
        Assert.InRange(b - a, -12, 12);
    }
}
