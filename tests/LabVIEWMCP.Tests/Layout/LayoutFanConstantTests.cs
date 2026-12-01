using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// A constant that feeds several terminals of one node stands a column gap off it. In
/// `Terminate Session.vi` (ATM) the empty string feeding five elements of a Bundle By Name stood
/// ConstantGap (10 px) from the node, its five wires hardly visible (the user's review of
/// 2026-12-01, docs/diagram-layout.md 7m). Fixture: the REAL dump as our layout left it.
/// </summary>
public sealed class LayoutFanConstantTests(ITestOutputHelper output)
{
    private static DiagramModel Load(string name) =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", name)));

    [Fact]
    public void A_constant_feeding_several_terminals_stands_a_column_gap_off()
    {
        var model = Load("atm-terminate-session-ours.txt");
        var plan = DiagramLayout.Plan(model);
        Box P(int index) => plan.Predicted[model.Top.Objects.Single(o => o.Index == index).Key];
        var gap = P(1).L - P(4).R;                  // Bundle By Name, the empty string
        output.WriteLine($"empty string to Bundle By Name: {gap} px");
        Assert.True(gap >= DiagramLayout.ColumnGap, $"{gap} px");
        // a constant into ONE terminal keeps the plain gap: the False into Card Inserted
        Assert.Equal(DiagramLayout.ConstantGap, P(1).L - P(5).R);
    }
}
