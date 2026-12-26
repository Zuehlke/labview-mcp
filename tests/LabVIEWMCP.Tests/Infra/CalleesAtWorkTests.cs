using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// ATM run 47 (2026-12-26): a caller generated while another agent wrote its callee read as broken, and four
/// agents searched a sound diagram. Chain.vi calls A.vi and B.vi, in files LabVIEW 2026 saved.
/// </summary>
public sealed class CalleesAtWorkTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "callees-" + Guid.NewGuid().ToString("n")[..8]);
    private readonly TimeSpan _wait = CalleesAtWork.LongestWait;
    private string Chain => Path.Combine(_dir, "Chain.vi");
    private string A => Path.Combine(_dir, "A.vi");

    public CalleesAtWorkTests()
    {
        Directory.CreateDirectory(_dir);
        foreach (var f in Directory.GetFiles(Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "diagram-edit"), "*.vi"))
        {
            var copy = Path.Combine(_dir, Path.GetFileName(f));
            File.Copy(f, copy);
            File.SetLastWriteTimeUtc(copy, DateTime.UtcNow.AddMinutes(-5));
        }
    }

    public void Dispose()
    {
        CalleesAtWork.LongestWait = _wait;
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    /// <summary>Another call's mark: begun in a flow of its own, as another tool call is.</summary>
    private static Task<IDisposable> ByAnother(string vi) => Task.Run(() => ViVerdicts.Generating([vi]));

    [Fact]
    public void The_callees_are_read_from_the_files() =>
        Assert.Contains(CalleesAtWork.Reached(Chain), p => Path.GetFileName(p) == "A.vi");

    [Fact]
    public async Task A_sound_VI_is_read_once()
    {
        using var other = await ByAnother(A);
        var reads = 0;
        var (state, atWork, waited) = await CalleesAtWork.ReadSettledAsync(Chain, () => { reads++; return Task.FromResult(1); }, s => s == 0, default);
        Assert.Equal((1, 1, 0L), (state, reads, waited));
        Assert.Empty(atWork);
    }

    [Fact]
    public async Task A_broken_one_is_read_again_when_its_callee_is_done()
    {
        var other = await ByAnother(A);
        var done = false;
        _ = Task.Run(async () => { await Task.Delay(700); done = true; other.Dispose(); });
        var (state, atWork, waited) = await CalleesAtWork.ReadSettledAsync(Chain, () => Task.FromResult(done ? 1 : 0), s => s == 0, default);
        Assert.Equal(1, state);
        Assert.Empty(atWork);
        Assert.True(waited > 0);
    }

    [Fact]
    public async Task A_callee_still_at_work_after_the_wait_is_named()
    {
        CalleesAtWork.LongestWait = TimeSpan.FromMilliseconds(600);
        using var other = await ByAnother(A);
        var (state, atWork, _) = await CalleesAtWork.ReadSettledAsync(Chain, () => Task.FromResult(0), s => s == 0, default);
        Assert.Equal(0, state);
        Assert.Equal("A.vi", Path.GetFileName(Assert.Single(atWork)));
    }

    /// <summary>A batch marks every VI it writes until its end; waiting for its own would cost each broken entry the full wait.</summary>
    [Fact]
    public async Task The_calls_own_batch_is_not_waited_for()
    {
        using var mine = ViVerdicts.Generating([A, Chain]);
        var reads = 0;
        var (_, atWork, _) = await CalleesAtWork.ReadSettledAsync(Chain, () => { reads++; return Task.FromResult(0); }, s => s == 0, default);
        Assert.Equal(1, reads);
        Assert.Empty(atWork);
    }

    /// <summary>StaleLoads dates a file rewritten quickly ahead of the clock; that is no call at work (18 s of waiting, 2026-12-26).</summary>
    [Fact]
    public async Task A_callee_dated_ahead_of_the_clock_costs_one_more_read()
    {
        File.SetLastWriteTimeUtc(A, DateTime.UtcNow.AddSeconds(20));
        var reads = 0;
        var (_, atWork, waited) = await CalleesAtWork.ReadSettledAsync(Chain, () => { reads++; return Task.FromResult(0); }, s => s == 0, default);
        Assert.Equal(2, reads);
        Assert.Empty(atWork);
        Assert.True(waited < 5000);
        Assert.Empty(CalleesAtWork.Unsettled(Chain, DateTime.UtcNow));
    }

    // the two lines LabVIEW 2026 gives a caller of a broken callee, captured 2026-12-26
    private const string Blamed = """
        [{"error":"ROOT CAUSE: Dependency is broken","detail":"One or more dependencies ...\n\nBroken dependency: callee.vi"},
         {"error":"SubVI 'callee.vi': SubVI is not executable","detail":"x"}]
        """;

    [Fact]
    public void An_error_list_that_blames_only_a_callee_names_it()
    {
        Assert.Equal(["callee.vi"], CalleesAtWork.OnlyDependencies(JsonNode.Parse(Blamed)));
        var own = JsonNode.Parse(Blamed)!.AsArray();
        own.Add(new JsonObject { ["error"] = "You have connected two terminals of different types" });
        Assert.Null(CalleesAtWork.OnlyDependencies(own));
        Assert.Null(CalleesAtWork.OnlyDependencies(new JsonArray()));
        Assert.Null(CalleesAtWork.OnlyDependencies(null));
    }

    [Fact]
    public void The_note_says_whose_fault_it_is()
    {
        Assert.Contains("blames only callee.vi", BulkTools.BrokenNote(new JsonObject { ["onlyCalleesBroken"] = new JsonArray("callee.vi") }));
        var note = BulkTools.BrokenNote(new JsonObject { ["calleesBeingWritten"] = new JsonArray(@"C:\b\callee.vi"), ["errors"] = new JsonArray() });
        Assert.Contains("ANOTHER CALL IS WRITING callee.vi", note);
        Assert.Contains("EMPTY", BulkTools.BrokenNote(new JsonObject { ["errors"] = new JsonArray() }));
        Assert.DoesNotContain("callee", BulkTools.BrokenNote(new JsonObject { ["errors"] = new JsonArray(new JsonObject()) }));
    }
}
