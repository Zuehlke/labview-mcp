using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// In a frame the lowest node of a column over the rail leaves the wires that pass the column a
/// lane each, PassLane apart. In DQMH's Error Reported (ATM) the inner case, Broadcast Error
/// Reported and the Bundle By Name all stood RowGap (18 px) over the rail, and the five wires
/// between them ran 4 and 6 px apart across the Error frame - Broadcast's error out over the error
/// rail as one doubled wire (the user's review of 2026-12-01, docs/diagram-layout.md 7r).
/// Fixture: the REAL dump as our layout left it.
/// </summary>
public sealed class LayoutRailLaneTests(ITestOutputHelper output)
{
    [Fact]
    public void Nodes_over_the_rail_leave_the_passing_wires_their_lanes()
    {
        var model = DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "dqmh-error-reported-ours.txt")));
        var plan = DiagramLayout.Plan(model);
        var frame = model.Diagrams["0.0.1"];                       // the Error frame
        var merge = frame.Objects.Single(o => o.Index == 8);
        var outT = merge.Terms.Single(t => t.Source && t.Name == "error out");
        var rail = plan.Predicted[merge.Key].T + outT.Box.T - merge.Box.T + outT.Box.H / 2;
        foreach (var (index, what) in new[] { (0, "inner case"), (6, "Broadcast Error Reported"), (7, "Bundle By Name") })
        {
            var bottom = plan.Predicted[frame.Objects.Single(o => o.Index == index).Key].B;
            output.WriteLine($"{what}: bottom {bottom}, rail {rail}, {rail - bottom} px over it");
            // two wires pass each column at least: 3 lanes; 18 px (RowGap) until 7r
            Assert.True(rail - bottom >= 3 * DiagramLayout.PassLane, $"{what} stands {rail - bottom} px over the rail");
        }
    }
}
