using System.Text.Json.Nodes;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// Measured 2026-12-04 (docs/diagram-layout.md 8j): a layout written into the file of a VI LabVIEW
/// holds in memory answered ok and `loadCheck: loaded`, and LabVIEW's next save wrote the old
/// diagram back. The file route asked for by name now refuses such a VI before anything is
/// written. What LabVIEW holds is posed through <see cref="StaleInMemoryGuard.Override"/>.
/// </summary>
[Collection("StaleInMemoryGuard")]
public sealed class FileRouteMemoryGuardTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("fileroute-").FullName;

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

    [Fact]
    public async Task The_file_route_refuses_a_VI_LabVIEW_holds_and_writes_nothing()
    {
        var vi = Existing("Deposit To File.vi");
        var stamp = File.GetLastWriteTimeUtc(vi);
        Holds((vi.ToUpperInvariant(), "project", true));

        var answer = await new DiagramLayoutTools(null!).LayoutCoreAsync(vi, dryRun: false, verify: true,
            render: false, renderDirectory: null, 60, default, route: "file");

        var o = (JsonObject)JsonNode.Parse(answer)!;
        Assert.Equal("viInMemory", (string?)o["errorKind"]);
        Assert.True((bool)o["detail"]!["nothingWritten"]!);
        Assert.Equal("project", (string?)o["detail"]!["context"]);
        Assert.Contains("UNSAVED", (string)o["error"]!);
        Assert.Contains("route \"labview\"", (string)o["error"]!);
        Assert.Equal("RSRC", File.ReadAllText(vi));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(vi));
    }

    [Fact]
    public async Task A_reading_is_what_LabVIEW_holds()
    {
        var vi = Existing("A.vi");
        Holds((vi, "main", false));
        var reading = await new StaleInMemoryGuard(null!).ReadingAsync(5, default);
        Assert.True(reading.Read);
        Assert.True(reading.Held.ContainsKey(vi.ToLowerInvariant()));
    }

    [Fact]
    public async Task A_reading_that_fails_is_unknown_not_an_error()
    {
        StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(null);
        Assert.False((await new StaleInMemoryGuard(null!).ReadingAsync(5, default)).Read);

        StaleInMemoryGuard.Override = () => throw new InvalidOperationException("helper broke");
        Assert.False((await new StaleInMemoryGuard(null!).ReadingAsync(5, default)).Read);
    }

    [Fact]
    public async Task A_reading_that_does_not_answer_gives_up_in_time()
    {
        StaleInMemoryGuard.Override = () => new TaskCompletionSource<Dictionary<string, (string, bool)>?>().Task;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var reading = await new StaleInMemoryGuard(null!).ReadingAsync(1, default);
        Assert.False(reading.Read);
        Assert.Empty(reading.Held);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10));
    }
}
