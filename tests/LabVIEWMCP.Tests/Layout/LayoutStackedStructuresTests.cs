using LabVIEWMcp.Infra;
using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// Two For Loops with no wire between them stand one above the other WHERE THE DIAGRAM IS TOO WIDE
/// otherwise (docs/diagram-layout.md 8zd). Fixture: the real dump of `Test Commands.vi` of ATM run cold-9
/// as its agent first generated it, 2725 px wide with the loops side by side; the agent split the VI in a second pass.
/// </summary>
public sealed class LayoutStackedStructuresTests
{
    private static DiagramModel Load(string name) =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", name)));

    [Fact]
    public void Two_parallel_for_loops_of_a_too_wide_diagram_are_stacked()
    {
        var model = Load("atm-test-commands-two-for-loops-2026-12-30.txt");
        var plan = DiagramLayout.Plan(model);
        var loops = model.Top.Objects.Where(o => o.Class == "ForLoop").Select(o => plan.Predicted[o.Key]).OrderBy(b => b.T).ToList();
        Assert.Equal(2, loops.Count);
        Assert.True(loops[0].B <= loops[1].T, $"{loops[0]} / {loops[1]}");
        Assert.True(loops[0].L < loops[1].R && loops[1].L < loops[0].R, $"side by side: {loops[0]} / {loops[1]}");
        Assert.True(plan.PredictedTop.W <= DiagramSize.MaxWidth * (1 + DiagramSize.TestViTolerance), $"{plan.PredictedTop}");
        Assert.True(plan.PredictedTop.H <= DiagramSize.MaxHeight, $"{plan.PredictedTop}");
    }
}
