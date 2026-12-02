using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// On the top level the rail is the error path through the LOWEST structure. The ATM's main VI has
/// five error chains that meet only in Merge Errors. The rail went to whichever node of each column
/// had the most error wires (the font property nodes): a rail at the very bottom, both loops
/// floating above it, Release Queue at the top right. The user chose "the rail at the lower loop"
/// (review of 2026-12-01, docs/diagram-layout.md 7l). Fixture: the REAL dump of
/// `Automatic Teller Machine (ATM).vi` as our layout left it.
/// </summary>
public sealed class LayoutTopRailTests(ITestOutputHelper output)
{
    private static DiagramModel Load(string name) =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", name)));

    [Fact]
    public void The_rail_runs_through_the_lower_loop()
    {
        var model = Load("atm-main-ours.txt");
        var plan = DiagramLayout.Plan(model);
        var top = model.Top;
        int ErrorY(int index, string term)
        {
            var o = top.Objects.Single(x => x.Index == index);
            var t = o.Terms.First(x => x.Name == term);
            return plan.Predicted[o.Key].T + t.Box.T - o.Box.T + t.Box.H / 2;
        }
        int MergeInputFedBy(int source)
        {
            var src = top.Objects.Single(o => o.Index == source);
            var merge = top.Objects.Single(o => o.Index == 8);
            var wire = top.Wires.Single(w => w.Ends.Any(e => src.Terms.Any(t => t.Name == "error out" && t.Box.L == e.X && t.Box.T == e.Y)));
            var t = merge.Terms.Single(t => !t.Source && wire.Ends.Any(e => e.X == t.Box.L && e.Y == t.Box.T));
            return plan.Predicted[merge.Key].T + t.Box.T - merge.Box.T + t.Box.H / 2;
        }
        var producer = top.Objects.Single(o => o.Index == 36);
        var register = plan.Tunnels.Single(t => t.ApplyPath == "T" && t.Index == 36 && t.ShiftRegister);
        var ys = new Dictionary<string, int>
        {
            ["Obtain Queue"] = ErrorY(21, "error out"),
            ["producer loop"] = register.Y + producer.ShiftRegs[register.Tunnel].H / 2,
            ["Release Queue"] = ErrorY(9, "error out"),
            // the input Release Queue feeds - Merge Errors' second (7p)
            ["Merge Errors"] = MergeInputFedBy(9),
        };
        foreach (var (k, v) in ys) output.WriteLine($"{k}: {v}");
        Assert.True(ys.Values.Max() - ys.Values.Min() <= 2, string.Join(", ", ys.Select(kv => $"{kv.Key} {kv.Value}")));
        // and the loops keep their order: the consumer over the producer
        Assert.True(plan.Predicted[top.Objects.Single(o => o.Index == 35).Key].B <= plan.Predicted[producer.Key].T);
    }
}
