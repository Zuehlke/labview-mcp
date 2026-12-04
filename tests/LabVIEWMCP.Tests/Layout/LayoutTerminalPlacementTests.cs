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
    /// loop; at the left edge their wires crossed the producer's, 13 data-wire crossings.</summary>
    [Fact]
    public void A_control_stands_before_the_node_that_reads_it()
    {
        var model = Load("layoutcheck-main-raw.txt");
        var plan = DiagramLayout.Plan(model);
        Box P(int index) => plan.Predicted[model.Top.Objects.Single(o => o.Index == index).Key];
        var (path, loop, errorIn) = (P(17), P(18), P(14));
        var crossings = DiagramLayout.DataCrossings(model, plan);
        output.WriteLine($"TDMS File Path {path}, consumer loop {loop}, error in {errorIn}, {crossings} crossings");
        // until 7af: at the left edge, 407 px before the loop, 13 crossings
        Assert.InRange(loop.L - path.R, 0, DiagramLayout.ColumnGap + 8);
        Assert.True(crossings <= 7, $"{crossings} data wires cross");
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
}
