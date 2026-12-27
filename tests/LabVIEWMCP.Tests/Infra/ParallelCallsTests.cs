using System.Text.Json;
using LabVIEWMcp.Infra;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The lock around a project change: it runs alone, for exactly as long as it takes. The deferral of
/// work nobody waits for, which still looks at the last minute, is tested below it.
/// </summary>
[Collection("DeferredSourceOnly")]
public sealed class ParallelCallsTests
{
    private const string Graft = "lvai_graft_diagram", Close = "lvai_close_active_project";
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(20), Short = TimeSpan.FromMilliseconds(80);

    private static ParallelCalls Real() => new(() => DateTime.UtcNow);

    private static async Task<IDisposable> TakeAsync(ParallelCalls calls, string tool, bool change = false)
    {
        var (place, refusal) = await calls.EnterAsync(tool, change, Long, default);
        Assert.Null(refusal);
        return place!;
    }

    /// <summary>Still waiting after a while in which a free lock is taken several times over.</summary>
    private static async Task AssertWaitsAsync(Task waiting)
    {
        await Task.Delay(120);
        Assert.False(waiting.IsCompleted);
    }

    /// <summary>
    /// ATM runs 25 and 26 (2026-12-21/22): two calls of the last builders overlapped, every agent
    /// reported, and the graft was refused for the rest of a 60 s window. Nothing runs any more, so it
    /// goes at once, and so does the project close after it.
    /// </summary>
    [Fact]
    public async Task A_graft_after_the_last_agent_goes_at_once()
    {
        var calls = Real();
        var run = await TakeAsync(calls, "lvai_run_vi_and_read_values");
        var suite = await TakeAsync(calls, "lvai_run_caraya_tests");
        run.Dispose(); suite.Dispose();

        foreach (var tool in new[] { Graft, Close })
        {
            var (place, refusal) = await calls.EnterAsync(tool, true, TimeSpan.Zero, default);
            Assert.Null(refusal);
            place!.Dispose();
        }
    }

    [Fact]
    public async Task A_project_change_waits_for_the_running_calls_and_goes_when_the_last_ends()
    {
        var calls = Real();
        var generate = await TakeAsync(calls, "lvai_generate_vi");
        var suite = await TakeAsync(calls, "lvai_run_caraya_tests");
        var graft = TakeAsync(calls, Graft, change: true);

        generate.Dispose();
        await AssertWaitsAsync(graft);
        // while it only WAITS it holds nobody up: a call another one depends on still gets through
        (await TakeAsync(calls, "lvai_running_vi")).Dispose();
        suite.Dispose();
        (await graft).Dispose();
    }

    /// <summary>The old guard looked once, at the start: a call arriving during a graft ran beside it.</summary>
    [Fact]
    public async Task A_call_that_arrives_during_a_project_change_waits_for_its_end()
    {
        var calls = Real();
        var graft = await TakeAsync(calls, Graft, change: true);
        var generate = TakeAsync(calls, "lvai_generate_vi");
        var close = TakeAsync(calls, Close, change: true);
        await AssertWaitsAsync(Task.WhenAny(generate, close));

        // status reads and the way out of a hanging LabVIEW never wait
        foreach (var tool in new[] { "pylv_status", "lvai_labview_state", "lvai_job_status", "lvai_ensure_labview" })
        {
            var (place, refusal) = await calls.EnterAsync(tool, false, TimeSpan.Zero, default);
            Assert.Null(refusal);
            place!.Dispose();
        }

        graft.Dispose();
        await (await Task.WhenAny(generate, close));
        if (generate.IsCompleted) { (await generate).Dispose(); (await close).Dispose(); }
        else { (await close).Dispose(); (await generate).Dispose(); }
    }

    [Fact]
    public async Task Many_calls_at_once_never_run_beside_a_project_change()
    {
        var calls = Real();
        int reading = 0, changing = 0, wrong = 0, done = 0;
        await Task.WhenAll(Enumerable.Range(0, 40).Select(n => Task.Run(async () =>
        {
            var change = n % 5 == 0;
            using var place = await TakeAsync(calls, change ? Close : "lvai_exec_state", change);
            if (change) Interlocked.Increment(ref changing); else Interlocked.Increment(ref reading);
            if (Volatile.Read(ref changing) > 1 || (Volatile.Read(ref changing) == 1 && Volatile.Read(ref reading) > 0))
                Interlocked.Increment(ref wrong);
            await Task.Delay(5);
            if (change) Interlocked.Decrement(ref changing); else Interlocked.Decrement(ref reading);
            Interlocked.Increment(ref done);
        })));
        Assert.Equal(0, wrong);
        Assert.Equal(40, done);
    }

    [Fact]
    public async Task Whoever_waits_too_long_is_refused_and_told_for_what()
    {
        var calls = Real();
        var run = await TakeAsync(calls, "lvai_run_vi_and_read_values");
        var (none, why) = await calls.EnterAsync(Close, true, Short, default);
        Assert.Null(none);
        Assert.Contains("lvai_run_vi_and_read_values still runs", why);
        run.Dispose();

        using var graft = await TakeAsync(calls, Graft, change: true);
        (none, why) = await calls.EnterAsync("lvai_generate_vi", false, Short, default);
        Assert.Null(none);
        Assert.Contains(Graft, why);
    }

    [Fact]
    public async Task A_cancelled_wait_leaves_nothing_behind()
    {
        var calls = Real();
        var run = await TakeAsync(calls, "lvai_generate_vi");
        using var cts = new CancellationTokenSource(Short);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => calls.EnterAsync(Close, true, Long, cts.Token));
        run.Dispose();
        (await TakeAsync(calls, Close, change: true)).Dispose();
    }

    // ---------------------------------------------------------------- from inside a call

    [Fact]
    public async Task A_change_from_inside_a_call_holds_up_the_calls_that_arrive_until_it_is_over()
    {
        var calls = Real();
        using var place = await TakeAsync(calls, "lvai_dqmh_place_handler");
        ParallelCalls.Adopt(place);
        var (alone, refusal) = await calls.AloneFromInsideAsync(TimeSpan.Zero, default);
        Assert.Null(refusal);

        var generate = TakeAsync(calls, "lvai_generate_vi");
        await AssertWaitsAsync(generate);
        // its own close and reopen take the lock again and must not wait for themselves
        var (again, none) = await calls.AloneFromInsideAsync(TimeSpan.Zero, default);
        Assert.Null(none);
        again!.Dispose();
        await AssertWaitsAsync(generate);
        alone!.Dispose();
        (await generate).Dispose();
    }

    [Fact]
    public async Task A_graft_has_the_lock_already_when_it_closes_the_project_itself()
    {
        var calls = Real();
        using var graft = await TakeAsync(calls, Graft, change: true);
        ParallelCalls.Adopt(graft);
        var (alone, refusal) = await calls.AloneFromInsideAsync(TimeSpan.Zero, default);
        Assert.Null(refusal);
        Assert.NotNull(alone);
        Assert.Null(calls.ReasonToDefer());
    }

    /// <summary>
    /// DosingLine, 2026-11-27: three lvai_set_representation calls side by side, each about to open the
    /// project from inside its own call. Each waits for the others, so they must not wait for ever.
    /// </summary>
    [Fact]
    public async Task Calls_that_all_want_the_lock_from_inside_get_it_one_after_the_other()
    {
        var calls = Real();
        int inside = 0, most = 0;
        var all = new List<IDisposable>();
        for (var i = 0; i < 3; i++) all.Add(await TakeAsync(calls, "lvai_set_representation"));
        await Task.WhenAll(all.Select(place => Task.Run(async () =>
        {
            ParallelCalls.Adopt(place);
            var (alone, refusal) = await calls.AloneFromInsideAsync(Long, default);
            Assert.Null(refusal);
            most = Math.Max(most, Interlocked.Increment(ref inside));
            await Task.Delay(30);
            Interlocked.Decrement(ref inside);
            alone!.Dispose();
            place.Dispose();
        }))).WaitAsync(Long);
        Assert.Equal(1, most);
    }

    // ---------------------------------------------------------------- what counts as a change

    private static Dictionary<string, JsonElement> Args(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    [Fact]
    public void Only_a_project_open_a_close_and_a_graft_through_LabVIEW_run_alone()
    {
        Assert.True(ParallelCalls.ChangesProject(Close, null));
        Assert.False(ParallelCalls.ChangesProject(Graft, null));        // the file route takes no clipboard (2026-12-24)
        Assert.True(ParallelCalls.ChangesProject(Graft, Args("""{"route":"labview"}""")));
        Assert.True(ParallelCalls.ChangesProject("lvai_open_file", Args("""{"projectPath":"C:\\p\\a.lvproj"}""")));
        Assert.False(ParallelCalls.ChangesProject("lvai_open_file", Args("""{"viPath":"C:\\p\\a.vi"}""")));
        Assert.False(ParallelCalls.ChangesProject("lvai_open_file", Args("""{"projectPath":""}""")));
        Assert.False(ParallelCalls.ChangesProject("lvai_generate_vi", Args("""{"projectPath":"C:\\p\\a.lvproj"}""")));
    }

    [Fact]
    public void The_refusal_tells_the_agent_to_hand_the_project_to_the_orchestrator()
    {
        var json = JsonDocument.Parse(ParallelCalls.RefusalJson("lvai_open_file", "why.")).RootElement;
        Assert.False(json.GetProperty("ok").GetBoolean());
        Assert.Equal("projectChangeWhileParallel", json.GetProperty("errorKind").GetString());
        Assert.Contains("ORCHESTRATOR", json.GetProperty("error").GetString());
    }

    // ---------------------------------------------------------------- work that can wait for later

    private sealed class Clock
    {
        public DateTime Now = new(2026, 11, 18, 18, 39, 0, DateTimeKind.Utc);
        public void At(int minute, int second) => Now = new(2026, 11, 18, 18, minute, second, DateTimeKind.Utc);
    }

    /// <summary>
    /// The cold ATM build of 2026-11-18, replayed from the subagents' transcripts (UTC): the dqmh
    /// agent's lvai_dqmh_place_handler started 18:39:14 and closed the project INSIDE its call for the
    /// source-only strip, while the account agent ran lvai_run_vi_and_read_values (18:39:15-18:39:20)
    /// and lvai_generate_vi (from 18:39:32). LabVIEW raised a modal dialog and every agent stalled. The
    /// strip is put off while agents are at work - also at an instant at which none of them calls.
    /// </summary>
    [Fact]
    public void The_strip_of_place_handler_in_the_cold_ATM_build_is_put_off()
    {
        var clock = new Clock();
        var calls = new ParallelCalls(() => clock.Now);
        clock.At(39, 13);
        var account = calls.Enter("lvai_run_vi_and_read_values");
        clock.At(39, 14);
        using var place = calls.Enter("lvai_dqmh_place_handler");
        clock.At(39, 18);
        account.Dispose();

        clock.At(39, 38);
        var why = calls.ReasonToDefer();
        Assert.Contains("overlapped 24 s ago", why);
        Assert.Contains("lvai_run_vi_and_read_values", why);

        using (calls.Enter("lvai_generate_vi"))
            Assert.Contains("1 other tool call(s) are running", calls.ReasonToDefer());

        clock.Now += ParallelCalls.Window;
        Assert.Null(calls.ReasonToDefer());
    }

    /// <summary>One agent alone, reads side by side, and status calls are no sign of agents at work.</summary>
    [Fact]
    public void Without_agents_at_work_nothing_is_put_off()
    {
        var clock = new Clock();
        var calls = new ParallelCalls(() => clock.Now);
        calls.Enter("lvai_generate_vi").Dispose();
        using (calls.Enter("lvai_exec_state"))
        using (calls.Enter("lvai_coercion_dots")) { }
        using (calls.Enter("lvai_add_to_library"))
        using (calls.Enter("lvai_job_status"))
        using (calls.Enter("lvai_audit_files")) { }
        using var place = calls.Enter("lvai_dqmh_place_handler");
        Assert.Null(calls.ReasonToDefer());
    }

    [Fact]
    public void A_deferred_strip_is_handed_to_that_project_s_close_once()
    {
        DeferredSourceOnly.Clear();
        DeferredSourceOnly.Add(@"C:\build\Libraries\M\Main.vi", @"C:\build\App.lvproj");
        DeferredSourceOnly.Add(@"C:\other\Main.vi", @"C:\other\Other.lvproj");

        // the project path compared as Windows does, ignoring case
        Assert.Equal([@"C:\build\Libraries\M\Main.vi"], DeferredSourceOnly.Take(@"c:\BUILD\app.lvproj"));
        Assert.Empty(DeferredSourceOnly.Take(@"C:\build\App.lvproj"));
        Assert.Equal([@"C:\other\Main.vi"], DeferredSourceOnly.Take(@"C:\other\Other.lvproj"));
    }

    /// <summary>The second fix test of 2026-11-30: a convert beside coercion_dots armed the window.</summary>
    [Theory]
    [InlineData("lvai_convert_vi_to_aixml")]
    [InlineData("lvai_convert_vis_to_aixml")]
    [InlineData("lvai_check_aixml")]
    public void An_export_or_a_check_is_a_read(string tool) =>
        Assert.Contains(tool, ParallelCalls.ReadOnly);
}
