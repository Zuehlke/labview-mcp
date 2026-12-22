using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// A control terminal stands just before the node that reads it, an indicator just after the node
/// that writes it - the user's reference layouts of 2026-12-03 (a customer project's GUI and login libraries, 167
/// VIs drawn by hand), where a control stood a median 69 px before its reader and ours 110, every
/// control in one column at the left edge with its wire across the code (docs/diagram-layout.md 7af).
/// Fixtures: REAL dumps, before any layout.
/// </summary>
public sealed class LayoutTerminalPlacementTests(ITestOutputHelper output)
{
    private static DiagramModel Load(string name) =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", name)));

    /// <summary>LayoutCheck's Main: TDMS File Path, Channels and Samples Per Block feed the consumer
    /// loop; at the left edge their wires crossed the producer's, 13 data-wire crossings. Since the
    /// event loop (here the consumer) stands on top (2026-12-19, docs/diagram-layout.md 8y) the test
    /// runs on the VI as it is today: the dump `layoutcheck-main-raw` is an older version, with four
    /// indicators fewer, in which Register For Events and TDMS File Path want the same height by the
    /// loop and 12 wires cross.</summary>
    [Fact]
    public void A_control_stands_before_the_node_that_reads_it()
    {
        var model = Load("layoutcheck-main-2026-12-19.txt");
        var plan = DiagramLayout.Plan(model);
        Box P(int index) => plan.Predicted[model.Top.Objects.Single(o => o.Index == index).Key];
        var (path, loop, errorIn) = (P(20), P(21), P(16));
        // with the tunnels where the plan puts them: the terminals move along with them (8z)
        var crossings = DiagramLayout.DataCrossings(model, plan, plannedPorts: true);
        output.WriteLine($"TDMS File Path {path}, consumer loop {loop}, error in {errorIn}, {crossings} crossings");
        // until 7af: at the left edge, 407 px before the loop, 13 crossings; with the event loop on
        // top and Register For Events beside it, 3 (11 while a comment held it at the bottom)
        Assert.InRange(loop.L - path.R, 0, DiagramLayout.ColumnGap + 8);
        Assert.True(crossings <= 3, $"{crossings} data wires cross");
        // error in stays where the rail starts
        Assert.True(model.Top.Objects.Where(o => !o.IsText && plan.Predicted.ContainsKey(o.Key))
                         .All(o => plan.Predicted[o.Key].L >= errorIn.L), "error in is not the leftmost object");
    }

    /// <summary>ATM's Deposit to File: New Balance, written by the Select, stood at the right edge
    /// past the case structure, 455 px after it.</summary>
    [Fact]
    public void An_indicator_stands_after_the_node_that_writes_it()
    {
        var model = Load("atm-deposit-to-file-ours.txt");
        var plan = DiagramLayout.Plan(model);
        Box P(int index) => plan.Predicted[model.Top.Objects.Single(o => o.Index == index).Key];
        var (balance, select, errorOut) = (P(9), P(3), P(8));
        output.WriteLine($"New Balance {balance}, Select {select}, error out {errorOut}");
        Assert.InRange(balance.L - select.R, 0, DiagramLayout.ColumnGap);
        // error out stays where the rail ends
        Assert.True(errorOut.L > P(14).R, "error out left the end of the rail");
    }

    /// <summary>
    /// A SIMPLE diagram keeps its controls left and its indicators right (the user's review of
    /// 2026-12-10: "typically left and right; by its node only where that makes the VI simpler, not
    /// black and white"). UDP Session Loopback.vi, generated for issue #197: one error chain of six
    /// nodes. Until then a terminal moved whenever the crossings did not RISE, and `message`,
    /// `session out` and `received` stood in the middle of a diagram 880 px wide, their wires
    /// over the UDP Open nodes. Fixture: the composer's output before any layout.
    /// </summary>
    [Fact]
    public void A_simple_diagram_keeps_controls_left_and_indicators_right()
    {
        var model = Load("udp-session-loopback-raw.txt");
        var plan = DiagramLayout.Plan(model);
        var terminals = model.Top.Objects.Where(o => o.Class == "ControlTerminal" && plan.Predicted.ContainsKey(o.Key))
            .ToDictionary(o => o.OwnName, o => plan.Predicted[o.Key]);
        var code = model.Top.Objects.Where(o => o.Class != "ControlTerminal" && !o.IsText && plan.Predicted.ContainsKey(o.Key))
            .Select(o => plan.Predicted[o.Key]).ToList();
        var (left, right) = (code.Min(b => b.L), code.Max(b => b.R));
        foreach (var (name, box) in terminals)
            output.WriteLine($"{name}: {box}");
        output.WriteLine($"code {left}..{right}, {DiagramLayout.DataCrossings(model, plan)} crossings");
        foreach (var name in new[] { "session in", "TCP connection in", "message", "error in" })
            Assert.True(terminals[name].R <= left, $"control '{name}' stands inside the code: {terminals[name]}, code from {left}");
        foreach (var name in new[] { "session out", "received", "TCP connection out", "error out" })
            Assert.True(terminals[name].L >= right, $"indicator '{name}' stands inside the code: {terminals[name]}, code to {right}");
    }
}
