using LabVIEWMcp.Infra;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// What one call leaves for a later one reaches ANOTHER process (issue #246): each test forgets the
/// memory in between, which is all that a new process differs in.
/// </summary>
[Collection("DeferredSourceOnly")]
public sealed class SharedStateTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("shared_").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    /// <summary>Measured 2026-12-16 before this existed: two processes left the second edit's time alone.</summary>
    [Fact]
    public void A_state_LabVIEW_loaded_through_another_process_still_moves_a_same_size_rewrite()
    {
        var vi = Path.Combine(folder, "A.vi");
        File.WriteAllText(vi, "AAAA");
        var loaded = File.GetLastWriteTimeUtc(vi);
        StaleLoads.Note(vi);

        StaleLoads.ForgetMemory();
        var part = Path.Combine(folder, "A.part");
        File.WriteAllText(part, "BBBB");
        File.SetLastWriteTimeUtc(part, loaded.AddSeconds(2));
        ViSwap.Into(part, vi);

        Assert.True(File.GetLastWriteTimeUtc(vi) - loaded > StaleLoads.Window);
    }

    /// <summary>The network path was an earlier call's; this call named nothing of it (2026-12-16).</summary>
    [Fact]
    public void A_file_on_a_share_of_an_earlier_call_is_not_reported_by_the_next_one()
    {
        var earlier = new StaleLoads.Loaded(@"\\server.invalid\share\A.vi", 4, DateTime.UtcNow);
        SharedState.Update<List<StaleLoads.Loaded>>("stale-loads", was => [.. was ?? [], earlier]);
        try
        {
            StaleLoads.ForgetMemory();
            NetworkPaths.Enter(null);
            StaleLoads.Note(Path.Combine(folder, "B.vi"));
            Assert.Empty(NetworkPaths.Refused());
        }
        finally
        {
            SharedState.Update<List<StaleLoads.Loaded>>("stale-loads", was => [.. (was ?? []).Where(l => l.Path != earlier.Path)]);
            StaleLoads.ForgetMemory();
        }
    }

    [Fact]
    public void A_deferred_strip_is_taken_once_by_another_process()
    {
        var vi = Path.Combine(folder, "Main.vi");
        var project = Path.Combine(folder, "P.lvproj");
        DeferredSourceOnly.Add(vi, project);
        DeferredSourceOnly.ForgetMemory();

        Assert.True(DeferredSourceOnly.IsPending(vi));
        Assert.Empty(DeferredSourceOnly.Take(Path.Combine(folder, "Other.lvproj")));
        Assert.Equal([vi], DeferredSourceOnly.Take(project));
        Assert.False(DeferredSourceOnly.IsPending(vi));
        Assert.Empty(DeferredSourceOnly.Take(project));
    }

    [Fact]
    public void Changes_made_at_the_same_time_are_all_kept()
    {
        var name = "test-" + Guid.NewGuid().ToString("N");
        Parallel.For(0, 20, i => Assert.True(
            SharedState.Update<List<int>>(name, was => [.. was ?? [], i])));
        Assert.Equal(Enumerable.Range(0, 20), SharedState.Read<List<int>>(name)!.Order());
        File.Delete(SharedState.FileOf(name));
    }

    [Fact]
    public void An_unreadable_file_is_no_state()
    {
        var name = "test-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(SharedState.Folder);
        File.WriteAllText(SharedState.FileOf(name), "{ broken");
        Assert.Null(SharedState.Read<List<int>>(name));
        Assert.True(SharedState.Update<List<int>>(name, _ => [1]));
        Assert.Equal([1], SharedState.Read<List<int>>(name));
        File.Delete(SharedState.FileOf(name));
    }

    /// <summary>A handle opened a second time is refused in one process as in two.</summary>
    [Fact]
    public async Task One_turn_at_a_time_and_the_next_when_it_is_given_back()
    {
        var name = "test-" + Guid.NewGuid().ToString("N");
        var first = await AcrossProcesses.TurnAsync(name, TimeSpan.Zero, default);
        Assert.NotNull(first);
        Assert.Null(await AcrossProcesses.TurnAsync(name, TimeSpan.FromMilliseconds(60), default));
        var waiting = AcrossProcesses.TurnAsync(name, TimeSpan.FromSeconds(20), default);
        first.Dispose();
        using var second = await waiting;
        Assert.NotNull(second);
    }

    [Fact]
    public void A_resumable_call_is_waited_for_to_its_end_when_no_client_gives_up() =>
        Assert.Equal(LateCalls.Never, ResumableCall.Budget(TimeSpan.FromSeconds(45), LateCalls.Never));
}
