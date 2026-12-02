using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// A wire from a frame's LEFT border into a node must have a plain step that no constant stands
/// in: out of the port, one vertical, into the terminal. The fixture is the REAL dump of
/// ATM_20261118_kalt2's `Handle Menu Button.vi` as our layout left it: in its Deposit and
/// Withdraw frames the two message constants hung in front of the subVI on the rows the Session
/// and Controls wires come in, and both wires ran behind them (docs/diagram-layout.md 7g).
/// </summary>
public sealed class LayoutLeftBorderTests(ITestOutputHelper output)
{
    private static DiagramModel Load(string name) =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", name)));

    [Theory]
    [InlineData("0.16.2")]   // Deposit
    [InlineData("0.16.3")]   // Withdraw
    [InlineData("0.16.4")]   // Fast Cash 50
    public void A_wire_from_the_left_border_has_a_plain_step_past_the_constants(string frame)
    {
        var model = Load("atm-handle-menu-button-ours.txt");
        var plan = DiagramLayout.Plan(model);
        var structure = model.Top.Objects.Single(o => o.Class == "CaseStructure");
        var node = model.Diagrams[frame].Objects.Single(o => o.Class == "SubVI");
        var nodeBox = plan.Predicted[node.Key];
        var constants = model.Diagrams[frame].Objects.Where(o => o.IsConstant)
                             .Select(o => plan.Predicted.TryGetValue(o.Key, out var b) ? b : o.Box).ToList();
        // the structure's left-border tunnels as planned: (tunnel index, centre y)
        var ports = plan.Tunnels.Where(t => t.Index == structure.Index && t.ApplyPath == "T" && !t.Selector)
                                .ToDictionary(t => t.Tunnel, t => (X: t.X + 9, Y: t.Y + 4));
        output.WriteLine($"{frame}: node {nodeBox}, constants {string.Join(", ", constants)}, " +
                         $"ports {string.Join(", ", ports.Select(p => $"{p.Key}@{p.Value.Y}"))}");
        // tunnel 0 is Session in, 1 Controls (the dump's tunnel order)
        foreach (var (tunnel, term) in new[] { (0, "Session in"), (1, "Controls") })
        {
            if (!ports.TryGetValue(tunnel, out var port)) continue;
            var t = node.Terms.FirstOrDefault(x => x.Name == term);
            if (t is null) continue;                     // Fast Cash 50 takes no Controls
            var termY = nodeBox.T + t.Box.T - node.Box.T + t.Box.H / 2;
            Assert.True(PlainStep(port.X, port.Y, nodeBox.L, termY, constants),
                        $"{frame}: no plain step from the {term} port at {port.Y} to its terminal at {termY} past {string.Join(", ", constants)}");
        }
    }

    /// <summary>A route out of (x0, y0), one vertical at some x, into (x1, y1) touching no box.</summary>
    private static bool PlainStep(int x0, int y0, int x1, int y1, List<Box> boxes)
    {
        bool Hits(int ax, int ay, int bx, int by) => boxes.Any(b =>
            b.L - 1 < Math.Max(ax, bx) && Math.Min(ax, bx) < b.R + 1 && b.T - 1 < Math.Max(ay, by) && Math.Min(ay, by) < b.B + 1);
        for (var x = x0 + 3; x <= x1 - 3; x++)
            if (!Hits(x0, y0, x, y0) && !Hits(x, y0, x, y1) && !Hits(x, y1, x1, y1)) return true;
        return false;
    }
}
