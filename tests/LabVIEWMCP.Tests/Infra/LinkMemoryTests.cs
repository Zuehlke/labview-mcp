using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The reader's memory of linked files taken by date (issue #269). Until 2026-12-31 it was read, merged and replaced as a
/// whole after every read: side by side, readers emptied it, and copies of it stayed in the cache folder.
/// </summary>
public sealed class LinkMemoryTests
{
    /// <summary>linkcache.py itself (Python\test_linkcache.py).</summary>
    [Fact]
    public async Task Readers_side_by_side_lose_no_record_and_leave_nothing_behind()
    {
        if (PyLabview.Locate() is not { } bundle) return;
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_linkcache.py");
        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 120, CancellationToken.None);
        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
        Assert.Contains("OK", run.StdErr);
    }

    [Fact]
    public void The_old_memory_and_its_copies_go_and_nothing_else()
    {
        using var tree = new TempTree("lvmcp-links-");
        string[] old = ["reader-link-skips.json", "reader-link-skips.json.1156.tmp"];
        string[] kept = ["reader-link-skips.jsonl", "reader-prewarm.json", "other.json.1156.tmp"];
        foreach (var name in old.Concat(kept)) File.SetLastWriteTimeUtc(tree.Write(name, "x"), DateTime.UtcNow.AddHours(-2));
        tree.Write("reader-link-skips.json.77.tmp", "of a server at work");

        Assert.Equal(2, AixmlExportStore.ReapOldLinkMemory(tree.Root));
        Assert.Equal(kept.Append("reader-link-skips.json.77.tmp").Order(StringComparer.Ordinal),
                     Directory.EnumerateFiles(tree.Root).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
    }
}
