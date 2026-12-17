using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// The reference fan of lvbd_fan_route.py: the wires of a column of control references into one
/// node cross neither each other nor the node (docs/diagram-layout.md section 8x). The Python side
/// runs against the ATM's main VI; SKIPS where the bundled interpreter is missing.
/// </summary>
public sealed class ReferenceFanTests
{
    [Fact]
    public async Task Every_reference_wire_gets_a_lane_and_none_crosses_another()
    {
        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_reference_fan.py");

        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 300, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
        Assert.Contains("OK", run.StdErr);
    }
}
