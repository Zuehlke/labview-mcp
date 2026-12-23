using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The pylabview patches quad-frexp-large and quad-frexp-small (2026-12-23): a VI with an extended value
/// took about 10 s to read or write. Same bytes as unpatched, in a fraction of the time. Skips without
/// the bundled interpreter.
/// </summary>
public sealed class PylabviewQuadFloatTests
{
    [Fact]
    public async Task An_extended_value_keeps_its_bytes_and_takes_no_seconds()
    {
        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        var script = RepoTree.Path("tests", "LabVIEWMCP.Tests", "Python", "test_quad_float.py");

        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 180, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
        Assert.Contains("OK", run.StdOut);
    }
}
