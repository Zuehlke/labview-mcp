using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// The spread step of lvbd_fan_route.py: two crossing wires closer than 12 px side by side are
/// rerouted together (docs/diagram-layout.md section 7r). The Python side runs against two REAL
/// laid-out VIs (Fixtures/layout/spread); SKIPS where the bundled interpreter is missing.
/// </summary>
public sealed class SpreadTests
{
    [Fact]
    public async Task Crossing_wires_side_by_side_part_and_a_staircase_stays()
    {
        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_spread.py");

        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 300, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
        Assert.Contains("OK", run.StdErr);
    }
}
