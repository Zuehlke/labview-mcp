using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A CLUSTER of user events as a Register For Events source - DQMH's
/// <c>&lt;Module&gt; Request Events</c>, an AF actor's <c>Customer Events</c> (gap report
/// 2026-12-14, item 3). LabVIEW numbers an EventSpec's dynIndex in PREORDER: each source takes the
/// next index, a cluster's elements follow it. Measured 2026-12-15 on DQMH's Main.vi
/// (Fixtures\dqmh-main, the cold build's Account Manager: cluster 1, its nine events 2..10), NI's
/// AF Customer Actor Core.vi (two clusters: 2, 4, 5, 6) and Caraya's Test Properties Report
/// (Events).vi (a cluster of five, then <c>report</c> at 7). The composer refused the source with
/// "neither a user event nor a VI Server reference" until then - the four cases fail on that
/// commit. Skips without the bundled interpreter.
/// </summary>
public sealed class EventClusterSourceTests
{
    [Fact]
    public async Task The_composer_registers_a_cluster_of_user_events_in_preorder()
    {
        var bundle = PyLabview.Locate();
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_event_cluster_sources.py");
        if (bundle is null) return;

        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 180, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
        Assert.Contains("OK", run.StdErr);
    }
}
