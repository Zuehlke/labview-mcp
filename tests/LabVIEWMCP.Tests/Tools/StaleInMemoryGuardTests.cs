using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// Issue #163 (2026-11-28): the generate pipeline twice saved LabVIEW's OLD in-memory copy over a
/// VI it had just regenerated on disk. A path LabVIEW holds is now refused before anything is
/// written. What LabVIEW holds is posed through <see cref="StaleInMemoryGuard.Override"/>; the
/// reading itself is lvai_vis_in_memory's helper, measured live.
/// </summary>
[Collection("StaleInMemoryGuard")]
public sealed class StaleInMemoryGuardTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("stale-").FullName;

    public void Dispose()
    {
        StaleInMemoryGuard.Override = null;
        StaleInMemoryGuard.ReleaseWait = TimeSpan.FromSeconds(10);
        Directory.Delete(_dir, recursive: true);
    }

    private string Existing(string name)
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllText(p, "RSRC");
        return p;
    }

    private static void Holds(params (string Path, string Context, bool Modified)[] held) =>
        StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(
            held.ToDictionary(h => h.Path, h => (h.Context, h.Modified), StringComparer.OrdinalIgnoreCase));

    private static StaleInMemoryGuard Guard() => new();

    [Fact]
    public async Task A_held_path_is_refused_with_nothing_written()
    {
        var vi = Existing("Initialize.vi");
        Holds((vi.ToUpperInvariant(), "project", false));

        var refusal = await Guard().RefusalAsync([vi], 60, default);

        var o = (JsonObject)JsonNode.Parse(refusal!)!;
        Assert.Equal("staleInMemory", (string?)o["errorKind"]);
        Assert.True((bool)o["detail"]!["nothingWritten"]!);
        Assert.Equal("project", (string?)o["detail"]!["staleInMemory"]![0]!["context"]);
        Assert.Contains("lvai_close_active_project", (string)o["error"]!);
        Assert.DoesNotContain("UNSAVED", (string)o["error"]!);
    }

    /// <summary>The closing step's new runner: LabVIEW is not asked about a file it cannot hold, and is
    /// asked about every other (2026-12-31).</summary>
    [Fact]
    public async Task A_VI_that_was_never_opened_is_written_without_asking_LabVIEW()
    {
        var asked = 0;
        StaleInMemoryGuard.Override = () => { asked++; return Task.FromResult<Dictionary<string, (string, bool)>?>([]); };
        var fresh = Path.Combine(_dir, "Run Tests.vi");
        StaleInMemoryGuard.NeverOpened.Value = fresh;
        try
        {
            Assert.True((await Guard().ReadingAsync(10, default, about: fresh)).Read);
            var written = false;
            Assert.Null(await StaleInMemoryGuard.WriteUnlessHeldAsync(
                fresh, StaleInMemoryGuard.Reading.Nothing with { Activity = -1 }, () => written = true, 10, default));
            Assert.True(written);
            Assert.Equal(0, asked);

            await Guard().ReadingAsync(10, default, about: Existing("Other.vi"));
            Assert.Equal(1, asked);
        }
        finally { StaleInMemoryGuard.NeverOpened.Value = null; }
    }

    [Fact]
    public async Task A_held_copy_with_unsaved_changes_says_so()
    {
        var vi = Existing("Close.vi");
        Holds((vi, "main", true));
        var o = (JsonObject)JsonNode.Parse((await Guard().RefusalAsync([vi], 60, default))!)!;
        Assert.True((bool)o["detail"]!["staleInMemory"]![0]!["unsavedChanges"]!);
        Assert.Contains("UNSAVED", (string)o["error"]!);
    }

    [Fact]
    public async Task A_path_nobody_holds_and_a_new_file_pass()
    {
        var vi = Existing("Read.vi");
        Holds((Path.Combine(_dir, "Other.vi"), "main", false), (Path.Combine(_dir, "New.vi"), "main", false));
        Assert.Null(await Guard().RefusalAsync([vi, Path.Combine(_dir, "New.vi")], 60, default));
    }

    [Fact]
    public async Task A_reading_that_failed_does_not_block()
    {
        var vi = Existing("Write.vi");
        StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(null);
        Assert.Null(await Guard().RefusalAsync([vi], 60, default));
    }

    [Fact]
    public async Task A_batch_names_every_held_entry()
    {
        var a = Existing("A.vi");
        var b = Existing("B.vi");
        var c = Existing("C.vi");
        Holds((a, "main", false), (c, "project", false));
        var o = (JsonObject)JsonNode.Parse((await Guard().RefusalAsync([a, b, c], 60, default))!)!;
        Assert.Equal(2, o["detail"]!["staleInMemory"]!.AsArray().Count);
        Assert.Contains("2 of these VIs", (string)o["error"]!);
    }

    // ---- loaded between the check and the write (2026-12-26, docs/labview-state.md 9)

    /// <summary>LabVIEW as a race leaves it: free at the first reading, and each later one as given (the
    /// last for good). Another call reaches LabVIEW during the first.</summary>
    private static Func<int> LoadedAfterTheCheck(string vi, params bool[] later)
    {
        var readings = 0;
        StaleInMemoryGuard.Override = () =>
        {
            var held = readings > 0 && later[Math.Min(readings, later.Length) - 1];
            readings++;
            LabViewCom.NoteActivity();
            var map = new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase);
            if (held) map[vi] = ("main", false);
            return Task.FromResult<Dictionary<string, (string, bool)>?>(map);
        };
        return () => readings;
    }

    [Fact]
    public async Task A_file_loaded_since_the_check_is_not_written()
    {
        var vi = Existing("Update Panel.vi");
        LoadedAfterTheCheck(vi, true);
        var since = await Guard().ReadingAsync(5, default);

        var held = await StaleInMemoryGuard.WriteUnlessHeldAsync(vi, since, () => File.WriteAllText(vi, "NEW"), 5, default);

        Assert.Equal("main", held!.Value.Context);
        Assert.Equal("RSRC", File.ReadAllText(vi));
    }

    [Fact]
    public async Task A_file_let_go_within_the_wait_is_written()
    {
        var vi = Existing("Update Panel.vi");
        LoadedAfterTheCheck(vi, true, false);
        var since = await Guard().ReadingAsync(5, default);

        Assert.Null(await StaleInMemoryGuard.WriteUnlessHeldAsync(vi, since, () => File.WriteAllText(vi, "NEW"), 5, default,
                                                                  TimeSpan.FromSeconds(20)));
        Assert.Equal("NEW", File.ReadAllText(vi));
    }

    [Fact]
    public async Task The_second_reading_that_fails_does_not_block()
    {
        var vi = Existing("Update Panel.vi");
        StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(null);
        var since = StaleInMemoryGuard.Reading.Nothing;
        LabViewCom.NoteActivity();

        Assert.Null(await StaleInMemoryGuard.WriteUnlessHeldAsync(vi, since, () => File.WriteAllText(vi, "NEW"), 5, default));
        Assert.Equal("NEW", File.ReadAllText(vi));
    }

    /// <summary>
    /// The whole tool, with the composer that writes the file: the application's main VI, started by another
    /// call while its subVI was composed, had the file replaced under it, and LabVIEW stopped every
    /// call with "has changed on disk since last saved or loaded by LabVIEW".
    /// </summary>
    [Fact]
    public async Task Generate_refuses_a_VI_loaded_while_it_was_composed()
    {
        if (AixmlComposer.Locate(out _) is null) return;    // no pylabview on this station
        var vi = Existing("Update Panel.vi");
        var xml = Path.Combine(_dir, "Update Panel.xml");
        File.WriteAllText(xml, "<VI _name=\"Update Panel\" description=\"Probe\"></VI>");
        StaleInMemoryGuard.ReleaseWait = TimeSpan.Zero;
        var readings = LoadedAfterTheCheck(vi, true);

        var answer = (JsonObject)JsonNode.Parse(await new BulkTools().GenerateViToolAsync(xml, vi, ct: default))!;

        Assert.True((string?)answer["errorKind"] == "staleInMemory", answer.ToJsonString());
        Assert.False((bool)answer["ok"]!);
        Assert.True((bool)answer["detail"]!["nothingWritten"]!);
        Assert.Equal("RSRC", File.ReadAllText(vi));
        Assert.Empty(Directory.GetFiles(_dir, "*.part~"));
        Assert.True(readings() >= 2);
    }
}
