using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// No wire from a left port runs behind an Event Data Node. In the ATM's main VI the data nodes of
/// the producer's event structure sit on the bottom of their frames (LabVIEW leaves them where
/// they were and only lifts them with a bottom that shrinks past them), and the error and queue
/// tunnels stood level with them: both wires ran behind the node into the Right Buttons frame (the
/// user's review of 2026-12-01, docs/diagram-layout.md 7k). Fixture: the REAL dump of
/// `Automatic Teller Machine (ATM).vi` as our layout left it.
/// </summary>
public sealed class LayoutEventDataNodeTests(ITestOutputHelper output)
{
    private static DiagramModel Load(string name) =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", name)));

    [Fact]
    public void Left_ports_stay_above_an_event_data_node_at_the_bottom()
    {
        var model = Load("atm-main-ours.txt");
        var plan = DiagramLayout.Plan(model);
        var es = model.Diagrams["0.36.0"].Objects.Single(o => o.Class == "EventStructure");
        var box = plan.Predicted[es.Key];
        var data = es.Frames.SelectMany(f => f.Objects.Where(o => DiagramLayout.IsBorderNode(f, o) && o.Class == "NamedUnbundler")).ToList();
        // where LabVIEW leaves each one: where it was, or lifted by the planned bottom (inset 6)
        var top = data.Min(o => box.T + Math.Min(o.Box.T - es.Box.T, box.H - 6 - o.Box.H));
        var left = plan.Tunnels.Where(t => t.ApplyPath == "36 0" && t.Index == es.Index && t.X <= box.L + 4).ToList();
        foreach (var t in left)
        {
            var h = t.Selector ? es.Selector!.Box.H : t.ShiftRegister ? es.ShiftRegs[t.Tunnel].H : es.Tunnels[t.Tunnel].H;
            output.WriteLine($"left port {t.Tunnel}: {t.Y}..{t.Y + h}, data node from {top}");
        }
        Assert.NotEmpty(left);
        Assert.All(left, t => Assert.True(t.Y + es.Tunnels[t.Tunnel].H <= top,
            $"left port {t.Tunnel} reaches {t.Y + es.Tunnels[t.Tunnel].H}, the data node starts at {top}"));
    }
}
