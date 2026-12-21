using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tools;
using ModelContextProtocol.Protocol;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Issue #163 (2026-11-28): long calls answered `stillRunning` six and eight times in a row with
/// nothing but their age - a slow call and a stuck one looked the same, and every repeat re-sent
/// the call's whole arguments (6 KB of itemsJson). A late call now carries the tool's own
/// `progress` and a `jobId`, and lvai_job_status collects by that id alone.
/// </summary>
[Collection("ResumableCall")]
public sealed class CallProgressTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("lvprogress-").FullName;
    private readonly string _oldFolder = JobStore.Folder;
    private readonly (int, DateTimeOffset) _self = JobStore.Self;
    private readonly Func<JobStore.Entry, bool> _alive = JobStore.IsAlive;
    private readonly TimeSpan _within = LateCalls.AnswerWithin;

    public CallProgressTests()
    {
        JobStore.Folder = _folder;
        LateCalls.Reset();
    }

    public void Dispose()
    {
        LateCalls.Reset();
        JobStore.Folder = _oldFolder;
        JobStore.Self = _self;
        JobStore.IsAlive = _alive;
        LateCalls.AnswerWithin = _within;
        // A job a test left running may still be writing its `.json.<pid>.tmp` here when the class
        // is disposed (seen 2026-12-21 in a full-suite run, never alone): the folder is scratch, so
        // its removal is retried briefly instead of failing a test that already passed.
        for (var attempt = 0; ; attempt++)
        {
            try { Directory.Delete(_folder, recursive: true); return; }
            catch (IOException) when (attempt < 20) { Thread.Sleep(50); }
            catch (IOException) { return; }
        }
    }

    private sealed class Hold : IDisposable { public void Dispose() { } }

    private static CallToolResult Ok(string text) => new() { Content = [new TextContentBlock { Text = text }] };
    private static JsonObject Parse(CallToolResult r) => (JsonObject)JsonNode.Parse(((TextContentBlock)r.Content[0]).Text)!;

    /// <summary>A tool body that reports two items, then waits to be released.</summary>
    private static Func<CancellationToken, Task<CallToolResult>> Reporting(TaskCompletionSource reported,
                                                                           Task<CallToolResult> release) =>
        async _ =>
        {
            CallProgress.Item("add item", 0, 41, "Initialize.vi");
            await Task.Yield();
            CallProgress.Item("add item", 1, 41, "Close.vi");
            CallProgress.Stage("save the library");
            reported.SetResult();
            return await release;
        };

    [Fact]
    public async Task A_late_call_answers_its_progress_and_a_job_id()
    {
        LateCalls.AnswerWithin = TimeSpan.FromMilliseconds(200);
        var reported = new TaskCompletionSource();
        var release = new TaskCompletionSource<CallToolResult>();
        var key = "late-call|lvai_add_to_library|{items}";

        var task = LateCalls.RunAsync("lvai_add_to_library", key, Reporting(reported, release.Task), new Hold(),
                                      CancellationToken.None);
        await reported.Task;
        var first = Parse(await task);

        Assert.Equal("stillRunning", (string?)first["errorKind"]);
        Assert.Equal(JobStore.IdOf(key), (string?)first["jobId"]);
        Assert.Equal("lvai_add_to_library", (string?)first["tool"]);
        Assert.Contains("lvai_job_status", (string)first["error"]!);
        var progress = (JsonObject)first["progress"]!;
        Assert.Equal("add item", (string?)progress["step"]);
        Assert.Equal(1, (int)progress["done"]!);
        Assert.Equal(41, (int)progress["total"]!);
        Assert.Equal("Close.vi", (string?)progress["current"]);
        Assert.Equal("save the library", (string?)progress["stage"]);
        release.SetResult(Ok("{}"));
    }

    [Fact]
    public async Task A_call_that_reports_nothing_says_so()
    {
        LateCalls.AnswerWithin = TimeSpan.FromMilliseconds(100);
        var release = new TaskCompletionSource<CallToolResult>();
        var first = Parse(await LateCalls.RunAsync("lvai_x", "k-none", _ => release.Task, new Hold(), CancellationToken.None));
        Assert.False((bool)first["progress"]!["reported"]!);
        release.SetResult(Ok("{}"));
    }

    /// <summary>
    /// A tool that BLOCKS before its first await - the ActiveX run, a COM call waiting for the VI -
    /// returned no Task until it was done, so a 58 s run answered after 58 s instead of
    /// stillRunning at 50 s (integration test of 2026-11-30, F9).
    /// </summary>
    [Fact]
    public async Task A_call_that_blocks_its_thread_still_answers_in_time()
    {
        LateCalls.AnswerWithin = TimeSpan.FromMilliseconds(100);
        using var gate = new ManualResetEventSlim(false);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var first = Parse(await LateCalls.RunAsync("lvai_run_vi_and_read_values", "k-blocking", _ =>
        {
            gate.Wait(TimeSpan.FromSeconds(10));       // synchronous, no await before it
            return Task.FromResult(Ok("{\"ok\":true}"));
        }, new Hold(), CancellationToken.None));
        clock.Stop();
        gate.Set();

        Assert.Equal("stillRunning", (string?)first["errorKind"]);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"answered after {clock.Elapsed}");
    }

    [Fact]
    public async Task Job_status_collects_the_answer_by_id_alone_and_only_once()
    {
        LateCalls.AnswerWithin = TimeSpan.FromMilliseconds(100);
        var release = new TaskCompletionSource<CallToolResult>();
        var runs = 0;
        var first = Parse(await LateCalls.RunAsync("lvai_run_lunit_tests", "k-collect",
            _ => { runs++; return release.Task; }, new Hold(), CancellationToken.None));
        var id = (string)first["jobId"]!;

        // still running: the status call answers stillRunning with the same id
        var waiting = Parse((await LateCalls.CollectAsync(id, TimeSpan.FromMilliseconds(50), CancellationToken.None))!);
        Assert.Equal("stillRunning", (string?)waiting["errorKind"]);
        Assert.Equal(id, (string?)waiting["jobId"]);

        release.SetResult(Ok("{\"ok\":true,\"tests\":39}"));
        var done = Parse((await LateCalls.CollectAsync(id.ToLowerInvariant(), TimeSpan.FromSeconds(5), CancellationToken.None))!);
        Assert.True((bool)done["ok"]!);
        Assert.Equal(39, (int)done["tests"]!);
        Assert.True((bool)done["answeredFromEarlierCall"]!);
        Assert.Equal(1, runs);

        await Task.Delay(100);
        Assert.Null(await LateCalls.CollectAsync(id, TimeSpan.FromMilliseconds(50), CancellationToken.None));
        Assert.Null(JobStore.Read("k-collect"));
    }

    [Fact]
    public async Task Job_status_answers_unknown_job_for_an_id_nobody_has()
    {
        var answer = Parse(await JobTools.JobStatusAsync(new string('A', 32)));
        Assert.Equal("unknownJob", (string?)answer["errorKind"]);
        answer = Parse(await JobTools.JobStatusAsync("not an id"));
        Assert.Equal("unknownJob", (string?)answer["errorKind"]);
    }

    [Fact]
    public async Task A_job_of_the_replaced_process_shows_its_progress_and_is_collected_by_id()
    {
        var other = (999_998, new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.Zero));
        var key = "late-call|lvai_set_vi_icon|{51 VIs}";
        var progress = new CallProgress();
        CallProgress.Current.Value = progress;
        try { CallProgress.Item("set icon", 17, 51, "C:\\drv\\Read.vi"); }
        finally { CallProgress.Current.Value = null; }

        JobStore.Self = other;
        JobStore.Running(key, "late-call", DateTimeOffset.Now.AddSeconds(-80), "lvai_set_vi_icon", progress.ToDisk());
        JobStore.Self = _self;
        JobStore.IsAlive = _ => true;

        var running = Parse((await LateCalls.CollectAsync(JobStore.IdOf(key), TimeSpan.FromMilliseconds(300), CancellationToken.None))!);
        Assert.Equal("stillRunning", (string?)running["errorKind"]);
        Assert.Equal("lvai_set_vi_icon", (string?)running["tool"]);
        Assert.Equal(other.Item1, (int)running["runningInEarlierServerProcess"]!);
        Assert.Equal(17, (int)running["progress"]!["done"]!);
        Assert.True((double)running["progress"]!["updatedSecondsAgo"]! >= 0);

        JobStore.Self = other;
        JobStore.Finished(key, "late-call", DateTimeOffset.Now.AddSeconds(-90), "lvai_set_vi_icon",
            System.Text.Json.JsonSerializer.Serialize(Ok("{\"ok\":true,\"count\":51}"),
                ModelContextProtocol.McpJsonUtilities.DefaultOptions), TimeSpan.FromSeconds(85));
        JobStore.Self = _self;

        var done = Parse((await LateCalls.CollectAsync(JobStore.IdOf(key), TimeSpan.FromSeconds(2), CancellationToken.None))!);
        Assert.Equal(51, (int)done["count"]!);
        Assert.Equal(other.Item1, (int)done["answeredFromEarlierServerProcess"]!);
    }

    [Fact]
    public async Task The_job_file_follows_the_progress_once_the_call_is_late()
    {
        LateCalls.AnswerWithin = TimeSpan.FromMilliseconds(100);
        var step = new TaskCompletionSource();
        var reported = new TaskCompletionSource();
        var release = new TaskCompletionSource<CallToolResult>();
        await LateCalls.RunAsync("lvai_generate_vis", "k-disk", async _ =>
        {
            CallProgress.Item("generate", 0, 28, "a.vi");
            await step.Task;
            CallProgress.Item("generate", 5, 28, "f.vi");
            reported.SetResult();
            return await release.Task;
        }, new Hold(), CancellationToken.None);

        await Task.Delay(1100);   // the file is written at most once a second
        step.SetResult();
        await reported.Task;
        var onDisk = CallProgress.FromDisk(JobStore.Read("k-disk")!.Progress)!;
        Assert.Equal(5, (int)onDisk["done"]!);
        Assert.Equal("f.vi", (string?)onDisk["current"]);
        release.SetResult(Ok("{}"));
    }

    [Fact]
    public async Task A_late_call_is_pending_until_its_work_ends()
    {
        LateCalls.AnswerWithin = TimeSpan.FromMilliseconds(100);
        var release = new TaskCompletionSource<CallToolResult>();
        Assert.False(LateCalls.IsPending("k-pending"));
        await LateCalls.RunAsync("lvai_x", "k-pending", _ => release.Task, new Hold(), CancellationToken.None);
        Assert.True(LateCalls.IsPending("k-pending"));
        release.SetResult(Ok("{}"));
        await Task.Delay(50);
        Assert.False(LateCalls.IsPending("k-pending"));
    }

    [Fact]
    public void Reporting_outside_a_call_does_nothing()
    {
        CallProgress.Current.Value = null;
        CallProgress.Item("x", 1, 2);
        CallProgress.Stage("y");
    }

    [Fact]
    public void A_stage_without_an_item_is_the_step()
    {
        var p = new CallProgress();
        CallProgress.Current.Value = p;
        try
        {
            CallProgress.Stage("LUnit runs the suite");
            Assert.Equal("LUnit runs the suite", (string?)p.ToJson()!["step"]);
            Assert.Null(p.ToJson()!["stage"]);
        }
        finally { CallProgress.Current.Value = null; }
    }
}
