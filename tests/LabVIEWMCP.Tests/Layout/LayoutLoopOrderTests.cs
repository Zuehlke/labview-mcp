using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// Parallel loops stack by CONVENTION: the loop holding the Event Structure - the producer - stands
/// above the others, as in a DQMH Main, wherever the author drew it. Run 12 of the ATM build of
/// 2026-12-19 came out with its consumer on top, because the author had drawn it there (the user's
/// review of 2026-12-19, docs/diagram-layout.md 8y). With the producer on top the User Input
/// reference came up between the cluster references and three of them stood 67 px right of the
/// edge; the references stand in one column again (<c>ReferencesColumn</c>). Fixture: the REAL dump
/// of run 12's `Automatic Teller Machine (ATM).vi` before our layout.
/// </summary>
public sealed class LayoutLoopOrderTests(ITestOutputHelper output)
{
    private static DiagramModel Load(string name) =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", name)));

    private static bool HoldsEventStructure(DObject s) =>
        s.Frames.SelectMany(f => f.Objects).Any(o => o.Class == "EventStructure" || HoldsEventStructure(o));

    [Theory]
    [InlineData("atm-run12-main-original.txt")]
    [InlineData("atm-main-ours.txt")]
    [InlineData("cold10-atm-main-original.txt")]
    public void The_loop_with_the_event_structure_stands_on_top(string fixture)
    {
        var model = Load(fixture);
        var plan = DiagramLayout.Plan(model);
        var loops = model.Top.Objects.Where(o => o.Class == "WhileLoop").ToList();
        var producer = loops.Single(HoldsEventStructure);
        foreach (var other in loops.Where(l => l != producer))
        {
            output.WriteLine($"producer {plan.Predicted[producer.Key]}, other {plan.Predicted[other.Key]}");
            Assert.True(plan.Predicted[producer.Key].B <= plan.Predicted[other.Key].T);
        }
    }

    [Fact]
    public void The_cluster_references_stand_in_one_column_at_the_left_edge()
    {
        var model = Load("atm-run12-main-original.txt");
        var plan = DiagramLayout.Plan(model);
        var left = model.Top.Objects.Where(o => !o.IsText && plan.Predicted.ContainsKey(o.Key)).Min(o => plan.Predicted[o.Key].L);
        string Name(DObject o) => o.Terms.FirstOrDefault()?.Name ?? "";
        var refs = model.Top.Objects.Where(o => o.Class == "ControlReferenceConstant").ToList();
        foreach (var r in refs) output.WriteLine($"{Name(r)} {plan.Predicted[r.Key]}");
        var column = new[] { "Enter", "Left Menu", "Right Menu", "Left Buttons", "Right Buttons", "User Input" }
            .Select(n => plan.Predicted[refs.Single(r => Name(r) == n).Key]).ToList();
        Assert.All(column, b => Assert.Equal(left, b.L));
        // one under the other, in that order, and nothing between two of them
        for (var i = 1; i < column.Count; i++) Assert.True(column[i - 1].B <= column[i].T, $"{column[i - 1]} / {column[i]}");
        // Card Simulator feeds the producer only: it stays by the loop
        Assert.NotEqual(left, plan.Predicted[refs.Single(r => Name(r) == "Card Simulator").Key].L);
    }

    /// <summary>Cold_10's main VI with the producer on top: Enter stood 67 px in from the column, and
    /// the Build Array of four references slid to 494 px, beside the loops, once nothing stood in its
    /// row. The references stand in one column and the Build Array beside it. Fixture: the real dump of
    /// 2026-12-19, its two cluster constants at the icon size the tool gives them before planning.</summary>
    [Fact]
    public void The_collector_of_the_references_stands_beside_their_column()
    {
        var model = Load("cold10-atm-main-2026-12-19.txt");
        var plan = DiagramLayout.Plan(model);
        var left = model.Top.Objects.Where(o => !o.IsText && plan.Predicted.ContainsKey(o.Key)).Min(o => plan.Predicted[o.Key].L);
        string Name(DObject o) => o.Terms.FirstOrDefault()?.Name ?? "";
        var refs = model.Top.Objects.Where(o => o.Class == "ControlReferenceConstant" && Name(o) != "Card Simulator").ToList();
        foreach (var r in refs) output.WriteLine($"{Name(r)} {plan.Predicted[r.Key]}");
        Assert.All(refs, r => Assert.Equal(left, plan.Predicted[r.Key].L));
        var collector = plan.Predicted[model.Top.Objects.Single(o => o.Class == "BuildArray").Key];
        var column = refs.Max(r => plan.Predicted[r.Key].R);
        output.WriteLine($"Build Array {collector}, column ends at {column}");
        Assert.InRange(collector.L - column, DiagramLayout.ColumnGap, DiagramLayout.ColumnGap + 8 * refs.Count);
    }
}
