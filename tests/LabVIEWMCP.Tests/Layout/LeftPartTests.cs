using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// The left part of a main VI (the user's review of 2026-12-17). Fixtures: the main VI of
/// C:\Temp\ATM_17_12_2026_PC3 dumped from the file, as our layout left it (`-before`) and as the
/// user arranged it by hand (`-user`).
/// </summary>
public sealed class LeftPartTests
{
    private static DiagramModel Load(string name) => DiagramModel.Parse(File.ReadAllLines(
        RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", name)));

    private static List<DObject> References(DiagramModel m) =>
        m.Top.Objects.Where(o => o.Class == "ControlReferenceConstant").ToList();

    private static Wire WireAt(DiagramModel m, Term t) => m.Top.Wires.Single(w => w.Ends.Contains((t.Box.L, t.Box.T)));

    /// <summary>The source object of the wire into <paramref name="t"/>.</summary>
    private static DObject Source(DiagramModel m, Term t) => m.Top.Objects.Single(o => o.Terms.Any(s =>
        s.Source && WireAt(m, t).Ends.Contains((s.Box.L, s.Box.T))));

    /// <summary>Whether a wire leads from <paramref name="from"/> into <paramref name="to"/>.</summary>
    private static bool Feeds(DiagramModel m, DObject from, DObject to) => m.Top.Wires.Any(w =>
        from.Terms.Any(t => t.Source && w.Ends.Contains((t.Box.L, t.Box.T)))
        && to.Terms.Any(t => !t.Source && w.Ends.Contains((t.Box.L, t.Box.T))));

    [Theory]
    [InlineData("atm9-main-before.txt")]
    [InlineData("atm9-main-user.txt")]
    public void The_references_stand_in_one_column_in_the_order_of_the_bundle_inputs(string fixture)
    {
        var m = Load(fixture);
        var plan = DiagramLayout.Plan(m);
        var refs = References(m);
        Assert.Equal(7, refs.Count);
        Assert.Single(refs.Select(r => plan.Predicted[r.Key].L).Distinct());

        var bundle = m.Top.Objects.Single(o => o.Class == "NamedBundler");
        var wanted = bundle.Terms.Where(t => !t.Source && t.Name != "input cluster").OrderBy(t => t.Box.T)
            .Select(t => Source(m, t)).Distinct().Select(o => o.Key).ToList();
        Assert.Equal(wanted, refs.OrderBy(r => plan.Predicted[r.Key].T).Select(r => r.Key).ToList());
        var tops = refs.Select(r => plan.Predicted[r.Key].T).Order().ToList();
        Assert.Single(tops.Zip(tops.Skip(1), (a, b) => b - a).Distinct());
    }

    [Theory]
    [InlineData("atm9-main-before.txt")]
    [InlineData("atm9-main-user.txt")]
    public void The_start_subVI_stands_beside_the_registration_it_feeds(string fixture)
    {
        var m = Load(fixture);
        var plan = DiagramLayout.Plan(m);
        var first = References(m).OrderBy(r => plan.Predicted[r.Key].T).First();
        var bundle = m.Top.Objects.Single(o => o.Class == "NamedBundler");
        var start = m.Top.Objects.Single(o => o != bundle && o != first && !o.IsStructure && Feeds(m, first, o));
        var reg = m.Top.Objects.First(o => !o.IsStructure && o != start && o.Box.L < bundle.Box.R + 100 && Feeds(m, start, o));
        var (s, r) = (plan.Predicted[start.Key], plan.Predicted[reg.Key]);
        Assert.True(s.R < r.L && s.T < r.B && r.T < s.B, $"start {s}, registration {r}");
        Assert.True(s.B < plan.Predicted[bundle.Key].T, $"start {s}, bundle {plan.Predicted[bundle.Key]}");
    }

    [Fact]
    public void It_crosses_fewer_data_wires_than_the_layout_before_it()
    {
        var m = Load("atm9-main-before.txt");
        var before = DiagramLayout.DataCrossings(m, new LayoutPlan());
        var now = DiagramLayout.DataCrossings(m, DiagramLayout.Plan(m));
        Assert.True(now < before, $"{now} crossings now, {before} before");
    }
}
