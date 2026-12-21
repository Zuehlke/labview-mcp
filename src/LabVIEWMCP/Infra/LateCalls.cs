using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace LabVIEWMcp.Infra;

/// <summary>
/// EVERY tool call answers before the client's 60 s ceiling, so that no call can make the client
/// drop the connection.
///
/// Measured 2026-11-22 (docs/dqmh-scripting.md §9g): a parallel agent's `lvai_generate_vi` waited
/// behind a DQMH scripting run for the one LabVIEW and passed 60 s; the client answered `Request
/// timed out`, closed the stdio connection five to seven seconds later - every call still in flight
/// on it failed with `Connection closed` - and started a new server process. Twice in one day, and
/// each time a running `lvai_dqmh_new_module` lost its answer with it.
///
/// So a call that has not finished after <see cref="AnswerWithin"/> answers `stillRunning` and goes
/// on in the server; the SAME call again (same tool, same arguments) waits on it and collects its
/// answer. It is <see cref="ResumableCall"/> for every tool, without the one-job-per-tool rule: two
/// agents' different `lvai_generate_vi` calls may still run side by side. A late call's answer is
/// also written to <see cref="JobStore"/>, so a replacement process can hand it out.
///
/// A call that finishes in time is untouched: its result, its exceptions and its cancellation are
/// exactly what they were. The client's cancellation reaches the work only while the client still
/// waits; once the call has answered `stillRunning` nothing is waiting to cancel it.
/// </summary>
internal static class LateCalls
{
    /// <summary>
    /// Below the client's 60 s with room for the transport; tests shorten it, and so does
    /// <c>LABVIEWMCP_ANSWER_WITHIN_SECONDS</c> (1-55) for a live check over raw stdio.
    /// </summary>
    internal static TimeSpan AnswerWithin { get; set; } = FromEnvironment();

    /// <summary>The <see cref="AnswerWithin"/> of <c>--call</c>, which has no client to lose: the
    /// longest a timer takes, about 24 days.</summary>
    internal static readonly TimeSpan Never = TimeSpan.FromMilliseconds(int.MaxValue - 1);

    private static TimeSpan FromEnvironment() =>
        int.TryParse(Environment.GetEnvironmentVariable("LABVIEWMCP_ANSWER_WITHIN_SECONDS"), out var s) && s is >= 1 and <= 55
            ? TimeSpan.FromSeconds(s)
            : TimeSpan.FromSeconds(50);

    private const string Family = "late-call";

    private sealed record Late(Task<CallToolResult> Work, Stopwatch Clock, DateTimeOffset Started,
                               string Tool, CallProgress Progress);

    private static readonly ConcurrentDictionary<string, Late> Pending = new(StringComparer.Ordinal);
    private static readonly object Gate = new();

    /// <summary>The call's identity: tool name and its arguments, with keys in a fixed order.</summary>
    internal static string Key(string tool, IDictionary<string, JsonElement>? arguments)
    {
        var sorted = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        if (arguments is not null)
            foreach (var (k, v) in arguments) sorted[k] = v;
        return Family + "|" + tool + "|" + JsonSerializer.Serialize(sorted);
    }

    /// <summary>
    /// Runs <paramref name="work"/>, or collects the late call already running under
    /// <paramref name="key"/>. <paramref name="hold"/> is disposed when the work ends, not when this
    /// call answers - the parallel-call counter must see a late call as still running.
    /// </summary>
    internal static async Task<CallToolResult> RunAsync(string tool, string key,
        Func<CancellationToken, Task<CallToolResult>> work, IDisposable hold, CancellationToken ct)
    {
        // 1. the same call, late in this process
        if (Pending.TryGetValue(key, out var late))
        {
            if (late.Work.IsCompleted
                && ResumableCall.IsStale(late.Started, true, late.Clock.Elapsed, DateTimeOffset.Now, null))
                Pending.TryRemove(new KeyValuePair<string, Late>(key, late));
            else
            {
                hold.Dispose();
                return await WaitAsync(key, late, attached: true, AnswerWithin, ct);
            }
        }

        // 2. the same call, late in the process this one replaced
        var (entry, collected, lost) = await JobStore.FromOtherProcessAsync(key, AnswerWithin, ct, null);
        if (lost)
        {
            hold.Dispose();
            return Text(JobStore.Lost(entry!, tool));
        }
        if (collected is not null)
        {
            hold.Dispose();
            return FromDisk(collected, entry!) ?? Running(tool, key, DateTimeOffset.Now - entry!.Started, entry.Started, true,
                                                         entry.Pid, CallProgress.FromDisk(entry.Progress));
        }
        if (entry is not null)
        {
            hold.Dispose();
            return Running(tool, key, DateTimeOffset.Now - entry.Started, entry.Started, true, entry.Pid,
                           CallProgress.FromDisk(entry.Progress));
        }

        // 3. run it
        var cts = new CancellationTokenSource();
        var forward = ct.Register(() => { try { cts.Cancel(); } catch (ObjectDisposedException) { } });
        var clock = Stopwatch.StartNew();
        var started = DateTimeOffset.Now;
        // the work reports into this as it goes (CallProgress); it flows into the work's async
        // context from here and is put back right after the work has started
        var progress = new CallProgress();
        var progressBefore = CallProgress.Current.Value;
        CallProgress.Current.Value = progress;
        Task<CallToolResult> task;
        try
        {
            // ON THE THREAD POOL, not on this one: a tool that BLOCKS before its first await - the
            // ActiveX run of lvai_run_vi_and_read_values, a COM call that waits for the VI - did
            // not hand a Task back until it was done, so the 50 s answer below never came. A 58 s
            // run answered after 58 s (integration test of 2026-11-30, F9; exec_state, async,
            // answered stillRunning at 50 s in the same session). Task.Run carries the execution
            // context - CallProgress and the backend choice flow in as before.
            task = Task.Run(() => work(cts.Token));
        }
        catch
        {
            forward.Dispose(); cts.Dispose(); hold.Dispose();
            throw;
        }
        finally
        {
            CallProgress.Current.Value = progressBefore;
        }
        _ = task.ContinueWith(_ =>
        {
            clock.Stop();
            forward.Dispose();
            cts.Dispose();
            hold.Dispose();
        }, TaskScheduler.Default);

        try
        {
            await Task.WhenAny(task, Task.Delay(AnswerWithin, ct));
        }
        catch (OperationCanceledException) { }

        // in time, or the client cancelled while it still waited: exactly the result as it was
        if (task.IsCompleted || ct.IsCancellationRequested)
            return await task;

        // late: the client stops waiting here, so it no longer cancels the work
        forward.Dispose();
        var entryLate = new Late(task, clock, started, tool, progress);
        lock (Gate)
        {
            Pending[key] = entryLate;
            JobStore.Running(key, Family, started, tool, progress.ToDisk());
        }
        // from now on the job file follows the progress, at most once a second, so that a server
        // process that replaces this one can show it too
        var lastWrite = DateTimeOffset.MinValue;
        progress.Changed = () =>
        {
            if (DateTimeOffset.Now - lastWrite < TimeSpan.FromSeconds(1)) return;
            lastWrite = DateTimeOffset.Now;
            lock (Gate)
                if (!task.IsCompleted && Pending.TryGetValue(key, out var mine) && ReferenceEquals(mine, entryLate))
                    JobStore.Running(key, Family, started, tool, progress.ToDisk());
        };
        // the write and the collection share one gate: a write landing after the collection removed
        // the entry left a collected answer on disk for the next same call (measured live, 2026-11-22)
        _ = task.ContinueWith(t =>
        {
            lock (Gate)
                if (Pending.TryGetValue(key, out var mine) && ReferenceEquals(mine, entryLate))
                    JobStore.Finished(key, Family, started, tool, Serialize(ResultOf(t)), clock.Elapsed);
        }, TaskScheduler.Default);
        return Running(tool, key, clock.Elapsed, started, false, null, progress.ToJson());
    }

    private static async Task<CallToolResult> WaitAsync(string key, Late late, bool attached, TimeSpan budget,
                                                        CancellationToken ct)
    {
        try
        {
            await Task.WhenAny(late.Work, Task.Delay(budget, ct));
        }
        catch (OperationCanceledException) { }
        if (!late.Work.IsCompleted)
            return Running(late.Tool, key, late.Clock.Elapsed, late.Started, attached, null, late.Progress.ToJson());
        lock (Gate)
        {
            Pending.TryRemove(new KeyValuePair<string, Late>(key, late));
            JobStore.Remove(key);
        }
        return Annotated(ResultOf(late.Work), late.Started, null);
    }

    private static CallToolResult ResultOf(Task<CallToolResult> t) =>
        t.IsCompletedSuccessfully
            ? t.Result
            : new CallToolResult
            {
                IsError = true,
                Content = [new TextContentBlock
                {
                    Text = Json.Error("exception", t.Exception?.GetBaseException().Message ?? "The call failed."),
                }],
            };

    private static string Serialize(CallToolResult r) => JsonSerializer.Serialize(r, McpJsonUtilities.DefaultOptions);

    private static CallToolResult? FromDisk(string text, JobStore.Entry entry)
    {
        try
        {
            return JsonSerializer.Deserialize<CallToolResult>(text, McpJsonUtilities.DefaultOptions) is { } r
                ? Annotated(r, entry.Started, entry.Pid)
                : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>A collected answer says that it comes from an earlier call - and process.</summary>
    private static CallToolResult Annotated(CallToolResult r, DateTimeOffset started, int? process)
    {
        for (var i = 0; i < r.Content.Count; i++)
        {
            if (r.Content[i] is not TextContentBlock text) continue;
            try
            {
                if (JsonNode.Parse(text.Text) is not JsonObject o) continue;
                o["answeredFromEarlierCall"] = true;
                o["jobStartedAt"] = started.ToString("HH:mm:ss");
                o[ResumableCall.JobStartedUtcKey] = started.UtcDateTime.ToString("o");
                if (process is { } pid) o["answeredFromEarlierServerProcess"] = pid;
                r.Content[i] = new TextContentBlock { Text = o.ToJsonString(Json.Answer) };
                break;
            }
            catch (JsonException) { }
        }
        return r;
    }

    private static CallToolResult Text(string json) =>
        new() { Content = [new TextContentBlock { Text = json }] };

    private static CallToolResult Running(string tool, string key, TimeSpan ranFor, DateTimeOffset started,
                                          bool attached, int? process, JsonObject? progress)
    {
        var id = JobStore.IdOf(key);
        var o = new JsonObject
        {
            ["ok"] = false,
            ["errorKind"] = "stillRunning",
            ["error"] = $"The call is still running in the server; nothing has failed. It answers now " +
                        "because the client gives up at 60 s and then drops the connection. Collect " +
                        $"its answer with lvai_job_status jobId \"{id}\" (nothing else to send). Calling " +
                        $"{tool} again with EXACTLY the same arguments waits for this run too. Neither " +
                        "runs the work a second time: if the server process running it ends before it " +
                        "answers, both answer outcomeUnknown. Do not start the same work another way meanwhile.",
            ["jobId"] = id,
            ["tool"] = tool,
            ["runningForSeconds"] = Math.Round(ranFor.TotalSeconds, 1),
            ["startedAt"] = started.ToString("HH:mm:ss"),
            ["attachedToEarlierCall"] = attached,
        };
        // what the tool reported last: a count that stops moving is the sign of a stuck call
        o["progress"] = progress ?? new JsonObject { ["reported"] = false };
        if (process is { } pid) o["runningInEarlierServerProcess"] = pid;
        return new CallToolResult { Content = [new TextContentBlock { Text = o.ToJsonString(Json.Answer) }] };
    }

    /// <summary>
    /// lvai_job_status: the job named by <paramref name="jobId"/> (<see cref="JobStore.IdOf"/>) -
    /// its answer once it has one, waited for up to <paramref name="budget"/>, or `stillRunning`
    /// with its progress. Null when no job of that id is known, in this process or on disk.
    /// </summary>
    internal static async Task<CallToolResult?> CollectAsync(string jobId, TimeSpan budget, CancellationToken ct)
    {
        var id = jobId.Trim().ToUpperInvariant();
        // 1. a late call of this process
        foreach (var (key, late) in Pending)
            if (JobStore.IdOf(key) == id)
                return await WaitAsync(key, late, attached: true, budget, ct);

        // 2. one another server process left on disk - or this one's, finished and not collected
        if (JobStore.ReadById(id) is not { } entry) return null;
        if (JobStore.IsOwn(entry))
        {
            if (entry.Answer is null) return null;   // ours and no longer pending: nothing to hand out
            JobStore.Remove(entry.Key);
            return FromDisk(entry.Answer, entry);
        }
        var (stillThere, answer, lost) = await JobStore.FromOtherProcessAsync(entry.Key, budget, ct, null);
        if (lost) return Text(JobStore.Lost(stillThere!, stillThere!.Label ?? "the tool"));
        if (answer is not null) return FromDisk(answer, stillThere!);
        if (stillThere is null) return null;
        var latest = JobStore.Read(entry.Key) ?? stillThere;
        return Running(latest.Label ?? "the tool", latest.Key, DateTimeOffset.Now - latest.Started, latest.Started,
                       true, latest.Pid, CallProgress.FromDisk(latest.Progress));
    }

    /// <summary>Whether a late call of this key is still running here (its work not finished).</summary>
    internal static bool IsPending(string key) => Pending.TryGetValue(key, out var late) && !late.Work.IsCompleted;

    /// <summary>The work of every late call still running, for the shutdown drain (JobStore.DrainAsync).</summary>
    internal static Task[] Unfinished() =>
        Pending.Values.Where(l => !l.Work.IsCompleted).Select(Task (l) => l.Work).ToArray();

    /// <summary>For tests: forget every late call.</summary>
    internal static void Reset()
    {
        foreach (var key in Pending.Keys) JobStore.Remove(key);
        Pending.Clear();
    }
}
