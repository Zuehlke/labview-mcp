using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// wire_route's hotpoint model against the wire tables LabVIEW itself saved
/// (docs/diagram-layout.md section 8h). The Python side runs against REAL VIs LabVIEW loaded and
/// saved (Fixtures/layout/hotpoints); SKIPS where the bundled interpreter is missing.
/// </summary>
public sealed class HotpointsSavedTests
{
    [Fact]
    public async Task The_model_puts_every_end_where_LabVIEW_saved_it()
    {
        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_hotpoints_saved.py");

        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 300, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
        Assert.Contains("OK", run.StdErr);
    }
}
