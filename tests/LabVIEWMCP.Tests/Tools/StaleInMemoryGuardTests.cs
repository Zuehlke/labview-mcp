using System.Text.Json.Nodes;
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

    private static StaleInMemoryGuard Guard() => new(null!);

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
}
