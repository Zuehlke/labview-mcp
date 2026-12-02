using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// The detour pass of lvbd_fan_route.py keeps a wire off the bottom border of its frame
/// (docs/diagram-layout.md section 7u). The Python side runs against a REAL
/// laid-out VI (Fixtures/layout/border); SKIPS where the bundled interpreter is missing.
/// </summary>
public sealed class BorderTests
{
    [Fact]
    public async Task Wires_from_a_left_port_keep_off_the_frame_bottom()
    {
        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_border.py");

        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 300, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
        Assert.Contains("OK", run.StdErr);
    }
}
