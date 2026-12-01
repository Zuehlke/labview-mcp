using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// Inside a loop the error chain is one straight rail too. The fixture is the REAL dump of
/// `Process Samples.vi` (LVMCP_Wochentest_2026-11-30) as our layout left it: its For Loop carries
/// the error through a shift register into Scale Sample and on into Classify Value, whose error
/// terminal sat 22 px above Scale Sample's - the error wire climbed to it and dropped back to the
/// right register (the user's review of 2026-12-01, docs/diagram-layout.md 7h).
/// </summary>
public sealed class LayoutLoopRailTests(ITestOutputHelper output)
{
    private static DiagramModel Load(string name) =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", name)));

    [Fact]
    public void The_error_chain_in_a_for_loop_is_one_line()
    {
        var model = Load("process-samples-ours.txt");
        var plan = DiagramLayout.Plan(model);
        var frame = model.Diagrams["0.8.0"];
        int ErrorY(int index)
        {
            var node = frame.Objects.Single(o => o.Index == index);
            var t = node.Terms.Single(x => x.Name == "error in");
            return plan.Predicted[node.Key].T + t.Box.T - node.Box.T + t.Box.H / 2;
        }
        var scale = ErrorY(2);
        var classify = ErrorY(0);
        output.WriteLine($"error in: Scale Sample {scale}, Classify Value {classify}");
        Assert.InRange(classify - scale, -1, 1);
    }
}
