using LabVIEWMcp.Infra;
using LabVIEWMcp.Tools;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// lvbd_tree_route.py: fan-out wires get a tree of our own after the layout's save instead of
/// Clean Up Wire's (docs/diagram-layout.md section 7d). The Python side runs against two REAL
/// laid-out VIs (Fixtures/layout/tree-route); SKIPS where the bundled interpreter is missing.
/// </summary>
public sealed class TreeRouteTests
{
    [Fact]
    public async Task Fan_out_wires_lose_their_stubs_and_keep_their_ends()
    {
        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_tree_route.py");

        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 300, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
        Assert.Contains("OK", run.StdErr);
    }

    [Theory]
    [InlineData("fans 2, wires rewritten 8\ndetours 0\ntrees 4 (LabVIEW's 1, rewritten 4)\n", 4)]
    [InlineData("fans 0, wires rewritten 0\ndetours 0\ntrees 0 ()\n", 0)]
    [InlineData("fans 0, wires rewritten 0", 0)]
    public void The_tree_count_is_read(string stdout, int trees) =>
        Assert.Equal(trees, DiagramCleanup.ParseTrees(stdout));
}
