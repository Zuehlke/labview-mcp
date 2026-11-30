using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// How the composer's <c>lvheap.py</c> starts pylabview: the bundle's own <c>python.exe</c> on
/// Windows, and off Windows - where there is neither that nor <c>cmd</c> - the interpreter running
/// the composer, with the bundle's <c>app</c> folder on its module path. The cases live in
/// <c>Python\test_lvheap_launch.py</c>; this runs them through the bundled interpreter and skips
/// without it.
/// </summary>
public sealed class PylabviewLaunchTests
{
    [Fact]
    public async Task Pylabview_launch_cases_pass()
    {
        var bundle = PyLabview.Locate();
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_lvheap_launch.py");
        if (bundle is null || !File.Exists(script)) return;

        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 60, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
        Assert.Contains("OK", run.StdErr);
    }
}
