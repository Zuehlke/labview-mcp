using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// How tightly a planned diagram is packed, measured on the objects WITH their labels. The user's
/// review of 2026-12-01: "the block diagram is sometimes packed too tightly and looks overloaded".
/// Fixture: the REAL dump of DosingLine's `Dosing Main.vi` as our layout left it, whose Timeout
/// frame crowds three subVIs, a Select, a property node, four indicators and four labelled
/// constants into about 300 px (docs/diagram-layout.md 7i).
/// </summary>
public sealed class LayoutDensityTests(ITestOutputHelper output)
{
    private static DiagramModel Load(string name) =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", name)));

    /// <summary>An object's planned box with its label (the dump's total box, moved with it). One
    /// the plan does not move - an Event Data Node, which LabVIEW keeps on its border - moves with
    /// the structure it sits in.</summary>
    internal static Box Whole(DiagramModel model, LayoutPlan plan, DObject o)
    {
        var b = plan.Predicted.TryGetValue(o.Key, out var p) ? p : o.Box.Offset(Shift(model, plan, o.DiagramId).X, Shift(model, plan, o.DiagramId).Y);
        var (l, t, r, bb) = o.Overhang;
        return new Box(b.L - l, b.T - t, b.W + l + r, b.H + t + bb);
    }

    /// <summary>How far the plan moves a diagram: its owner's move, owners up the tree included.</summary>
    private static (int X, int Y) Shift(DiagramModel model, LayoutPlan plan, string id)
    {
        var owner = model.Diagrams[id].Owner;
        if (owner is null) return (0, 0);
        if (plan.Predicted.TryGetValue(owner.Key, out var p)) return (p.L - owner.Box.L, p.T - owner.Box.T);
        return Shift(model, plan, owner.DiagramId);
    }

    /// <summary>Pairs of objects (with their labels) of one diagram that sit closer than
    /// <paramref name="min"/> px: side by side in height with too small a horizontal gap, or one
    /// over the other in width with too small a vertical gap. Overlapping boxes count too.</summary>
    internal static List<(DObject A, DObject B, int Gap)> TightPairs(DiagramModel model, LayoutPlan plan, int min)
    {
        var tight = new List<(DObject, DObject, int)>();
        foreach (var d in model.Diagrams.Values)
        {
            // an Event Data Node or a filter node is LabVIEW's to place, on its border: not planned
            var objs = d.Objects.Where(o => !o.IsText && !o.IsDecoration && !o.IsLoopTerminal && !o.IsStructure
                                            && !DiagramLayout.IsBorderNode(d, o)).ToList();
            for (var i = 0; i < objs.Count; i++)
                for (var j = i + 1; j < objs.Count; j++)
                {
                    var a = Whole(model, plan, objs[i]);
                    var b = Whole(model, plan, objs[j]);
                    var dx = Math.Max(a.L, b.L) - Math.Min(a.R, b.R);    // < 0: overlap in x
                    var dy = Math.Max(a.T, b.T) - Math.Min(a.B, b.B);    // < 0: overlap in y
                    var gap = dx < 0 && dy < 0 ? -1 : dx < 0 ? dy : dy < 0 ? dx : int.MaxValue;
                    if (gap < min) tight.Add((objs[i], objs[j], gap));
                }
        }
        return tight;
    }

    /// <summary>No two objects of a planned diagram, labels included, closer than StackGap - the
    /// gap stacked constants keep. Before 2026-12-01 a constant hung beside another column's node
    /// kept only 2 px: the Start reference's label of Dosing Main sat 2 px under the Select,
    /// LayoutCheck Main 3 px, MP3 Synthesize 4 px.</summary>
    [Fact]
    public void No_two_objects_sit_closer_than_stacked_constants()
    {
        var bad = new List<string>();
        foreach (var f in Directory.GetFiles(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout"), "*.txt").OrderBy(x => x))
        {
            var model = DiagramModel.Parse(File.ReadAllLines(f));
            var plan = DiagramLayout.Plan(model);
            foreach (var (a, b, g) in TightPairs(model, plan, DiagramLayout.StackGap))
                bad.Add($"{Path.GetFileName(f)} {a.DiagramId} {a.Class}#{a.Index} / {b.Class}#{b.Index}: {g} px");
        }
        foreach (var line in bad) output.WriteLine(line);
        Assert.Empty(bad);
    }
}
