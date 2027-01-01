using LabVIEWMcp.Infra;
using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// The table of cases of a TOO WIDE test VI stands over the code before its loop, not in a column of its own
/// (docs/diagram-layout.md 8ze). Fixtures: two test VIs of the builds of 2026-12-31 as their agents generated
/// them first, 2187 and 2148 px wide; each agent generated its VI a second time for that.
/// </summary>
public sealed class LayoutTablesAsideTests
{
    private static DiagramModel Load(string name) =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", name)));

    [Theory]
    [InlineData("sprinkler-test-load-zones-2026-12-31.txt")]
    [InlineData("atm-test-update-panel-table-2026-12-31.txt")]
    public void The_table_of_a_too_wide_test_stands_over_the_code_before_its_loop(string fixture)
    {
        var model = Load(fixture);
        var plan = DiagramLayout.Plan(model);
        Assert.True(plan.PredictedTop.W <= DiagramSize.MaxWidth, $"{plan.PredictedTop}");
        Assert.True(plan.PredictedTop.H <= DiagramSize.MaxHeight, $"{plan.PredictedTop}");

        var table = Assert.Single(model.Top.Objects, o => o.IsConstant && o.Box.W >= DiagramLayout.TableWidth);
        var loop = Assert.Single(model.Top.Objects, o => o.IsStructure);
        var (t, l) = (plan.Predicted[table.Key], plan.Predicted[loop.Key]);
        Assert.True(t.R < l.L, $"the table {t} runs into the loop {l}");
        foreach (var o in model.Top.Objects.Where(o => o != table && !o.IsText && plan.Predicted[o.Key].L < l.L))
            Assert.True(plan.Predicted[o.Key].T >= t.B, $"{o} at {plan.Predicted[o.Key]} beside the table {t}");

        var boxes = model.Top.Objects.Where(o => plan.Predicted.ContainsKey(o.Key)).Select(o => (o, B: plan.Predicted[o.Key])).ToList();
        for (var i = 0; i < boxes.Count; i++)
            for (var j = i + 1; j < boxes.Count; j++)
                Assert.False(boxes[i].B.Overlaps(boxes[j].B), $"{boxes[i]} on {boxes[j]}");
    }
}
