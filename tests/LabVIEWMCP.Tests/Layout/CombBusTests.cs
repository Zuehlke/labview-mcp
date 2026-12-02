using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// The comb-with-bus tree of lvbd_tree_route.py: one spine for sinks alone on their rows, a bus
/// for sinks sharing one (docs/diagram-layout.md section 7w). The Python side runs against a REAL
/// laid-out VI (Fixtures/layout/comb-bus); SKIPS where the bundled interpreter is missing.
/// </summary>
public sealed class CombBusTests
{
    [Fact]
    public async Task Amount_rises_once_for_round_and_equal()
    {
        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_comb_bus.py");

        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 300, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
        Assert.Contains("OK", run.StdErr);
    }
}
