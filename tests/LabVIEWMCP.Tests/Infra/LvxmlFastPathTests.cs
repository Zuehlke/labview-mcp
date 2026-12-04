using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The `xml-fast-path-*` patches of tools/pylabview/patches/patches.json make pylabview's XML
/// escaping return a text with nothing to escape as it is (docs/diagram-layout.md section 8e:
/// a rebuild 2.0 -> 0.7 s). A speed-up must answer what the code before it answered: the Python
/// side puts every text through the patched functions and through upstream's loop written out
/// again. SKIPS where the bundled interpreter is missing.
/// </summary>
public sealed class LvxmlFastPathTests
{
    [Fact]
    public async Task The_fast_paths_answer_what_upstream_answers()
    {
        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_lvxml_fast_path.py");

        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 120, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
        Assert.Contains("OK", run.StdErr);
    }

    /// <summary>A batch of eight layouts ran on four interpreters until 2026-12-04, the other four
    /// VIs waiting: the ATM project took 13.4 s with four workers and 9.9 s with eight.</summary>
    [Fact]
    public void A_batch_of_eight_gets_eight_interpreters()
    {
        var limit = typeof(PythonWorkers).GetField("MaxWorkers",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetRawConstantValue();
        Assert.Equal(8, limit);
    }
}
