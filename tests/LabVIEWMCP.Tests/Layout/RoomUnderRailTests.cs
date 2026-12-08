using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// The error wire inside a structure keeps room under it (the user's review of 2026-12-08). The
/// ATM producer's Left and Right Button cases had their error tunnels ON the bottom border, 2 px
/// above the structure's bottom: a frame moved up under its label left the rail below its code,
/// and the room the border needed for its ports then pushed the rail down to the edge. Fixture:
/// the ATM main VI of C:\Temp\ATM_PC_Cold_3 as our layout left it that day. The switch is set per
/// measurement; the test collections do not run in parallel (xunit.runner.json).
/// </summary>
public sealed class RoomUnderRailTests
{
    private static List<string> TunnelsOnTheBottom(int roomUnderRail)
    {
        var old = DiagramLayout.RoomUnderRail;
        DiagramLayout.RoomUnderRail = roomUnderRail;
        try
        {
            var m = DiagramModel.Parse(File.ReadAllLines(
                RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "atm3-main-laid-out.txt")));
            var plan = DiagramLayout.Plan(m);
            var result = new List<string>();
            foreach (var t in plan.Tunnels.Where(t => !t.Selector && !t.Dynamic && !t.ShiftRegister))
            {
                var s = m.Diagrams.Values.Single(d => d.ApplyPath == t.ApplyPath).Objects.Single(o => o.Index == t.Index);
                var box = plan.Predicted[s.Key];
                if (t.Y + 9 > box.B - 16) result.Add($"{s.Class} {s.Key} tunnel {t.Tunnel} at {t.Y}, bottom {box.B}");
            }
            return result;
        }
        finally { DiagramLayout.RoomUnderRail = old; }
    }

    [Fact]
    public void No_tunnel_sits_on_a_structure_bottom()
    {
        var on = TunnelsOnTheBottom(1);
        Assert.True(on.Count == 0, string.Join("\n", on));
    }

    [Fact]
    public void Without_the_rule_the_button_cases_had_theirs_there()
    {
        var on = TunnelsOnTheBottom(0);
        Assert.Contains(on, s => s.StartsWith("CaseStructure 0.42.0.0.3#10", StringComparison.Ordinal));
        Assert.Contains(on, s => s.StartsWith("CaseStructure 0.42.0.0.4#10", StringComparison.Ordinal));
    }
}
