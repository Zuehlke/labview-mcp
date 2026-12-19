using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// The top-level rail is one error path. In the ATM's main VI the rail comes from Release Queue
/// into Merge Errors' SECOND input. With Merge's first input on the rail and Stop Module standing
/// on the rail in the column between, the rail stepped down 18 px into Merge and ran under Stop
/// Module (the user's review of 2026-12-01, docs/diagram-layout.md 7p). Since the producer stands
/// on top (2026-12-19) the rail is the consumer's error, into Merge's first input; the test pinned
/// Release Queue's before. With one structure on the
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
        var obtain = top.Objects.Single(o => o.Index == 21);
        var merge = top.Objects.Single(o => o.Index == 8);
        // with the producer on top the rail comes from the consumer, the lower loop (2026-12-19), into
        // Merge's FIRST input: the one whose wire starts at no node's terminal
        var input = merge.Terms.Single(t => !t.Source && top.Wires.Any(w => w.Ends.Any(e => e.X == t.Box.L && e.Y == t.Box.T)
            && !w.Ends.Any(e => top.Objects.Any(o => o != merge && !o.IsStructure && o.Terms.Any(q => q.Box.L == e.X && q.Box.T == e.Y)))));
        var (a, b) = (TermY(plan, obtain, obtain.Terms.Single(t => t.Name == "error out")), TermY(plan, merge, input));
        output.WriteLine($"Obtain Queue error out {a}, the Merge Errors input the consumer feeds {b}");
        Assert.InRange(b - a, -1, 1);
        // and Stop Module and Release Queue are off the rail, above it
        foreach (var index in new[] { 9, 10 })
        {
            var o = top.Objects.Single(x => x.Index == index);
            Assert.True(plan.Predicted[o.Key].B <= a - 4, $"{index} reaches {plan.Predicted[o.Key].B}, the rail is at {a}");
        }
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
