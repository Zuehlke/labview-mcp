using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// In a frame the rail is the error wire from the left port. In DQMH's Error Reported (ATM), the
/// Error frame put Broadcast Error Reported and the node after it on the rail, both with their
/// error in unwired. The wire from the port ran under both and climbed 16 px into Merge Errors at
/// the end, and Merge's output dropped 17 px to the right port (the user's review of 2026-12-01,
/// docs/diagram-layout.md 7q). Fixture: the REAL dump as our layout left it.
/// </summary>
public sealed class LayoutFrameRailTests(ITestOutputHelper output)
{
    private static DiagramModel Load(string name) =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", name)));

    [Fact]
    public void The_port_wire_runs_straight_into_merge_errors()
    {
        var model = Load("dqmh-error-reported-ours.txt");
        var plan = DiagramLayout.Plan(model);
        var frame = model.Diagrams["0.0.1"];                       // the Error frame
        var merge = frame.Objects.Single(o => o.Index == 8);
        var case_ = model.Top.Objects.Single(o => o.Index == 0);
        int Y(DObject o, Term t) => plan.Predicted[o.Key].T + t.Box.T - o.Box.T + t.Box.H / 2;
        // the Merge input the left port's wire ends on, and Merge's output
        var portBox = case_.Tunnels[1];
        var wire = frame.Wires.Single(w => w.Ends.Any(e => e.X == portBox.L && e.Y == portBox.T));
        var input = merge.Terms.Single(t => !t.Source && wire.Ends.Any(e => e.X == t.Box.L && e.Y == t.Box.T));
        var outT = merge.Terms.Single(t => t.Source && t.Name == "error out");
        var port = plan.Tunnels.Single(t => t.ApplyPath == "T" && t.Index == case_.Index && t.Tunnel == 1 && !t.ShiftRegister && !t.Selector);
        var portY = port.Y + case_.Tunnels[1].H / 2;
        output.WriteLine($"left error port {portY}, its Merge input {Y(merge, input)}, Merge's output {Y(merge, outT)}");
        // Merge's OUTPUT is on the rail, its error leaving by the right port; the output sits at
        // the node's middle, so the port's wire steps 8 px into the top input - where it climbed
        // 16 px and the output dropped 17
        Assert.InRange(Y(merge, outT) - portY, -1, 1);
        Assert.InRange(Y(merge, input) - portY, -8, 8);
    }
}
