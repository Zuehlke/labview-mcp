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
/// (review of 2026-12-01, docs/diagram-layout.md 7l). Since the producer stands on top (the user's
/// review of 2026-12-19, docs/diagram-layout.md 8y) the lower loop is the consumer, and the rail runs Obtain Queue ->
/// consumer -> Merge Errors; this test pinned the producer as the rail before. Fixture: the REAL dump of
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
        // the producer with its event structure stands on top (the user's review of 2026-12-19), so
        // the lower loop - the rail's - is the consumer
        var producer = top.Objects.Single(o => o.Index == 36);
        var consumer = top.Objects.Single(o => o.Index == 35);
        var merge = top.Objects.Single(o => o.Index == 8);
        // the input the consumer feeds: the one whose wire starts at no node's terminal
        var fromLoop = merge.Terms.Single(t => !t.Source && top.Wires.Any(w => w.Ends.Any(e => e.X == t.Box.L && e.Y == t.Box.T)
            && !w.Ends.Any(e => top.Objects.Any(o => o != merge && !o.IsStructure && o.Terms.Any(q => q.Box.L == e.X && q.Box.T == e.Y)))));
        var ys = new Dictionary<string, int>
        {
            ["Obtain Queue"] = ErrorY(21, "error out"),
            ["Merge Errors"] = plan.Predicted[merge.Key].T + fromLoop.Box.T - merge.Box.T + fromLoop.Box.H / 2,
        };
        foreach (var (k, v) in ys) output.WriteLine($"{k}: {v}");
        Assert.True(ys.Values.Max() - ys.Values.Min() <= 2, string.Join(", ", ys.Select(kv => $"{kv.Key} {kv.Value}")));
        // the consumer's error register on the same line
        var rail = ys["Obtain Queue"];
        var registers = plan.Tunnels.Where(t => t.ApplyPath == "T" && t.Index == 35 && t.ShiftRegister)
            .Select(t => t.Y + consumer.ShiftRegs[t.Tunnel].H / 2).ToList();
        output.WriteLine("consumer registers: " + string.Join(", ", registers));
        Assert.Contains(registers, y => Math.Abs(y - rail) <= 2);
        // and the producer stands over the consumer
        Assert.True(plan.Predicted[producer.Key].B <= plan.Predicted[consumer.Key].T);
    }
}
