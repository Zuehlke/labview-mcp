using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// The detour pass of lvbd_fan_route.py routes a diagram's wires a second time, the wires that
/// found no lane first (docs/diagram-layout.md section 7t). The Python side runs against a REAL
/// laid-out VI (Fixtures/layout/detour); SKIPS where the bundled interpreter is missing.
/// </summary>
public sealed class DetourRetryTests
{
    [Fact]
    public async Task A_wire_without_a_lane_is_routed_first_once_more()
    {
        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_detour_retry.py");

        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 300, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
        Assert.Contains("OK", run.StdErr);
    }
}
