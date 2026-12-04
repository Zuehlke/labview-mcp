using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// lvbd_layout_write.py writes a layout plan into the block-diagram heap of a VI - positions,
/// sizes and wire tables, with no LabVIEW (docs/diagram-layout.md section 8). The Python side
/// runs it against REAL heaps of the ATM test project (Fixtures/layout/file-route) and checks
/// what the user's reviews of 2026-12-04 found: a cluster constant keeps its elements, the
/// vertical of a wire round a node stands in the middle of the gap, no wire lies on another.
/// SKIPS where the bundled interpreter is missing.
/// </summary>
public sealed class LayoutWriteTests
{
    [Fact]
    public async Task The_writer_moves_objects_and_draws_the_wires()
    {
        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_layout_write.py");

        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 300, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
        Assert.Contains("OK", run.StdErr);
    }
}
