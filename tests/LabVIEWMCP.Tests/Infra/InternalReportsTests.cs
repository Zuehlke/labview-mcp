using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// LabVIEW's own report of an end it chose (issue #329). The abort block is the one a real report ends with
/// (2026-12-17, MemoryManager.cpp); the entries beside it are the two kinds that outnumber it by hundreds to one.
/// </summary>
public sealed class InternalReportsTests : IDisposable
{
    private readonly TempTree _tree = new("lvinternal");

    public void Dispose() => _tree.Dispose();

    private const string Warned = """
        <DEBUG_OUTPUT>
        28.12.2026 00:01:03.120
        DWarn 0xD1EED773: Nonfatal insanity (0x00000080) detected in'Main.vi'
        </DEBUG_OUTPUT>
        """;

    private const string Aborted = Warned + """

        Fatal insanities in BDHP of C:\Temp\Main.vi
        <DEBUG_OUTPUT>
        17.12.2026 13:52:56.710
        DAbort 0xF50EFD7B: 
        source\MemoryManager.cpp(1403) : DAbort 0xF50EFD7B: 
        [ExecSys:0; NOT InExec]
        minidump id: 050c7ea6-6f9b-4815-c7f8-09671f769a50
        </DEBUG_OUTPUT>

        0x5E372464 - nierclient <unknown> + 0
        """;

    private void Entry(string id, string? log, int minutesAgo)
    {
        var dir = _tree.PathOf(Path.Combine("reports", "26.3.3f3 (32-bit)", id));
        Directory.CreateDirectory(dir);
        if (log is not null) File.WriteAllText(Path.Combine(dir, "lvlog.txt"), log);
        Directory.SetLastWriteTimeUtc(dir, DateTime.UtcNow.AddMinutes(-minutesAgo));
    }

    [Fact]
    public void The_newest_abort_is_answered_past_newer_warnings_and_empty_entries()
    {
        Entry("older", Aborted.Replace("MemoryManager", "Older"), 90);
        Entry("abort", Aborted, 60);
        Entry("warning", Warned, 5);
        Entry("empty", null, 2);

        var answer = InternalReports.LastAbort(_tree.PathOf("reports"))!;

        Assert.EndsWith("abort", answer["reportDirectory"]!.GetValue<string>());
        Assert.Equal("26.3.3f3 (32-bit)", answer["labview"]!.GetValue<string>());
        var lines = answer["lines"]!.AsArray().Select(l => l!.GetValue<string>()).ToList();
        Assert.StartsWith("Fatal insanities in BDHP", lines[0]);
        Assert.Contains(lines, l => l.StartsWith(@"source\MemoryManager.cpp(1403)", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("nierclient") || l.Contains("DWarn"));
    }

    [Fact]
    public void Warnings_alone_or_no_reports_answer_nothing()
    {
        Assert.Null(InternalReports.LastAbort(_tree.PathOf("reports")));
        Entry("warning", Warned, 5);
        Assert.Null(InternalReports.LastAbort(_tree.PathOf("reports")));
    }
}
