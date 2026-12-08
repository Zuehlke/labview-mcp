using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// Indicators wired to nothing stand in one column, one under the other with even gaps (the
/// user's review of 2026-12-08). Fixture: the main VI of C:\Temp\ATM_AF_Cold_2 as our layout left
/// it that day - ATM Messages, Left Menu and Right Menu, written only through references, stood
/// right of the event loop at two lefts and uneven heights. The switch is set per measurement;
/// the test collections do not run in parallel (xunit.runner.json).
/// </summary>
public sealed class IndicatorsInColumnTests
{
    private static readonly string[] Names = ["0#22", "0#21", "0#20"]; // ATM Messages, Left Menu, Right Menu

    private static List<Box> Boxes(int on)
    {
        var old = DiagramLayout.LooseIndicatorsColumn;
        DiagramLayout.LooseIndicatorsColumn = on;
        try
        {
            var m = DiagramModel.Parse(File.ReadAllLines(
                RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "atm-af-main-laid-out.txt")));
            var plan = DiagramLayout.Plan(m);
            return Names.Select(k => plan.Predicted[k]).OrderBy(b => b.T).ToList();
        }
        finally { DiagramLayout.LooseIndicatorsColumn = old; }
    }

    [Fact]
    public void The_loose_indicators_share_a_left_edge_and_even_gaps()
    {
        var b = Boxes(1);
        Assert.Single(b.Select(x => x.L).Distinct());
        Assert.Equal(b[1].T - b[0].B, b[2].T - b[1].B);
    }

    /// <summary>The user's review: on the line of `error out`, at the diagram's right edge.</summary>
    [Fact]
    public void The_column_stands_on_the_line_of_error_out()
    {
        var m = DiagramModel.Parse(File.ReadAllLines(
            RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "atm-af-main-laid-out.txt")));
        var plan = DiagramLayout.Plan(m);
        var errorOut = plan.Predicted["0#18"];
        Assert.All(Names, k => Assert.Equal(errorOut.L, plan.Predicted[k].L));
        Assert.All(Names, k => Assert.True(plan.Predicted[k].B < errorOut.T, $"{k} not above error out"));
    }

    [Fact]
    public void Without_the_rule_they_did_not()
    {
        var b = Boxes(0);
        Assert.True(b.Select(x => x.L).Distinct().Count() > 1 || b[1].T - b[0].B != b[2].T - b[1].B);
    }
}
