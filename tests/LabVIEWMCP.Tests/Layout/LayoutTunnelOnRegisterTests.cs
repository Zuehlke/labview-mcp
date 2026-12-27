using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// No two ports of one structure border lie on each other. The fixture is the file dump of an ATM
/// main VI after its graft (2026-12-24): its loop takes the error through a shift register AND through
/// a tunnel, and each side was stacked by itself - the left one put its tunnel on the error rail, the
/// right one the register, whose left half follows it. LabVIEW 2026 dropped the wire into both from a
/// 17.0 file: 13 loose ends, eBad (docs/diagram-layout.md).
/// </summary>
public sealed class LayoutTunnelOnRegisterTests
{
    [Fact]
    public void An_error_tunnel_does_not_land_on_the_error_register()
    {
        var model = DiagramModel.Parse(File.ReadAllLines(RepoTree.Path(
            "tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "atm-graft-error-tunnel-and-register.txt")));
        var plan = DiagramLayout.Plan(model);
        Assert.Contains(plan.Tunnels, t => t.ShiftRegister);
        foreach (var structure in plan.Tunnels.GroupBy(t => (t.ApplyPath, t.Index)))
        {
            // the register's plan is its RIGHT half; the left one stands level with it
            var registers = structure.Where(t => t.ShiftRegister).Select(t => t.Y).ToList();
            foreach (var tunnel in structure.Where(t => !t.ShiftRegister))
                Assert.DoesNotContain(registers, y => Math.Abs(y - tunnel.Y) < 6);
        }
    }
}
