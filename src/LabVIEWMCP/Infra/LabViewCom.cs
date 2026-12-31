using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace LabVIEWMcp.Infra;

/// <summary>
/// LabVIEW's ActiveX VI Server - the road to a RUNNING LabVIEW that needs no NI service. The
/// pylabview backend writes and reads VIs with no LabVIEW at all; whether a VI is executable, and
/// what it computes, still needs LabVIEW, and this is how it is asked without Nigel.
///
/// THREE RULES, each from a hang or a broken run in the experiment
/// (experiments/aixml-without-grpc/FINDINGS.md section 5):
///   1. NEVER LET COM START LabVIEW. A LabVIEW started by COM (`LabVIEW.exe /Automation`) posts a
///      quit when its last client lets go, and with a VI loaded it then raises an "Abort Running
///      VIs" dialog nobody can see, behind which every later Run waits. So this attaches only to a
///      LabVIEW that is already running and has a window - otherwise it refuses and says how to
///      start one.
///   2. NEVER RUN A BROKEN VI. Its error window is a modal. ExecState is read first.
///   3. RUN ASYNCHRONOUSLY, with a deadline and an Abort - a synchronous Run was measured hanging
///      behind that same dialog.
/// Every operation also runs on its own thread under a deadline: a COM call waiting behind a modal
/// does not return, so the answer then names LabVIEW's visible windows, which is where the dialog
/// is.
/// </summary>
internal static class LabViewCom
{
    public const string ProgId = "LabVIEW.Application";

    /// <summary>A refusal or failure with a kind a tool can put under errorKind.</summary>
    internal sealed class ComException(string kind, string message) : Exception(message)
    {
        public string Kind { get; } = kind;
    }

    /// <summary>The kind for a VI LabVIEW was reached and refused to open - a verdict on the file.</summary>
    public const string ViNotOpened = "viNotOpened";

    /// <summary>
    /// LabVIEW's error code out of a refusal's text - `LabVIEW: (Hex 0x4A) Memory or data
    /// structure corrupt.` is 74 - or 0 when the text carries none.
    /// </summary>
    public static int ErrorCodeOf(string message) =>
        System.Text.RegularExpressions.Regex.Match(message, @"\(Hex 0x([0-9A-Fa-f]+)\)") is { Success: true } m
            ? Convert.ToInt32(m.Groups[1].Value, 16) : 0;


    /// <summary>
    /// TEST HOOK: LabVIEW as a unit test answers it, for its own async flow only - the ActiveX half
    /// of <see cref="AixmlComposer.StandIn"/>. With it set, <see cref="NotReady"/> answers ready,
    /// <see cref="RunAsync"/> and <see cref="ExecStateAsync"/> call its delegates, and every other
    /// call that would attach to LabVIEW throws instead of reaching a real one.
    /// </summary>
    internal sealed class Stand
    {
        /// <summary>(viPath, inputs, names) -> the run.</summary>
        public Func<string, IReadOnlyList<Input>, IReadOnlyList<string>, RunResult>? Run { get; init; }
        /// <summary>viPath -> LabVIEW's Execution State (0 broken, 1 idle).</summary>
        public Func<string, int>? ExecState { get; init; }
    }

    internal static readonly AsyncLocal<Stand?> StandIn = new();

    /// <summary>
    /// TEST HOOK: the object <see cref="WithLabViewAsync{T}"/> hands its body instead of attaching
    /// to LabVIEW, for its own async flow only - so a test can hold a worker inside "COM" and
    /// measure what the gates do around it (issue #275). Never set outside tests.
    /// </summary>
    internal static readonly AsyncLocal<object?> FakeApplication = new();

    /// <summary>TEST HOOK: what <see cref="Gone"/> answers while <see cref="FakeApplication"/> stands in for LabVIEW.</summary>
    internal static readonly AsyncLocal<Func<string?>?> FakeGone = new();

    private static string? Gone() => FakeApplication.Value is null ? NotReady() : FakeGone.Value?.Invoke();

    /// <summary>Why COM must not be used now, or null when a running LabVIEW can be attached.</summary>
    public static string? NotReady()
    {
        if (StandIn.Value is not null) return null;
        var processes = LabVIEWMcp.Infra.LabViewPresence.Processes();
        try
        {
            if (processes.Length == 0)
                return "LabVIEW is not running. This route never starts it over COM - a LabVIEW " +
                       "started that way quits when the call ends and leaves a dialog behind. " +
                       "Start LabVIEW (lvai_ensure_labview, or by hand) and call again.";
            if (processes.All(p => p.MainWindowHandle == IntPtr.Zero))
                return "LabVIEW is running but shows no window yet - it is still starting, and a " +
                       "COM call now could launch a second instance. Call again in a few seconds.";
            return null;
        }
        finally
        {
            foreach (var p in processes) p.Dispose();
        }
    }

    /// <summary>
    /// Runs <paramref name="body"/> against the Application object on a thread of its own, under a
    /// deadline. Throws <see cref="ComException"/> for every failure, with a kind.
    /// </summary>
    public static async Task<T> WithLabViewAsync<T>(Func<object, T> body, int timeoutSeconds,
                                                    CancellationToken ct, Brief<T>? brief = null)
    {
        if (StandIn.Value is not null)
            throw new ComException("labviewNotRunning", "The test's LabVIEW stand-in does not answer this call.");
        if (FakeApplication.Value is null && NotReady() is { } why) throw new ComException("labviewNotRunning", why);

        // ONE ActiveX OPERATION AT A TIME, process-wide - and across the processes of the command
        // line (AcrossProcesses), where the gate below reaches only the one call. Measured 2026-10-14: lvai_exec_state's
        // helper and lvai_run_vi_and_read_values called together on the same VI made the helper's
        // Get Errors answer 1026 (VI Reference is invalid) on a reference it had just read the state
        // through; alone, the same call read the Error List cleanly. LabVIEW serialises the work
        // anyway, so waiting here costs nothing but the race.
        var budget = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 3600));
        var clock = Stopwatch.StartNew();
        if (brief is not null) body = Measured(brief.Kind, body);
        if (Timed.Value is { } timing) body = timing.Around(body, clock);
        // NOT STARTED is its own kind: nothing reached LabVIEW, so calling again is safe. A call
        // that reached it and did not answer is comCallTimedOut (issue #275).
        var timedOut = new ComException(NotStarted,
            $"Another ActiveX call to LabVIEW was still running after {timeoutSeconds} s, so this " +
            "one never started and changed nothing. Call again when it has finished.");
        TimeSpan Left() => budget - clock.Elapsed > TimeSpan.Zero ? budget - clock.Elapsed : TimeSpan.Zero;
        // INSIDE a Turn (AloneAsync, a scenario) the flow has the gates already
        if (Claimed.Value is { Ended: false } claim)
        {
            if (claim.Running is { IsCompleted: false }) throw timedOut;
            var inside = new System.Runtime.CompilerServices.StrongBox<Task?>();
            try { return await RunOnLabViewAsync(body, budget, timeoutSeconds, ct, inside); }
            finally { if (inside.Value is { } left) claim.Running = left; }
        }
        var (mine, guest) = await GateOrGapAsync(Lane.Value is null ? brief?.Kind : null, budget, ct);
        if (guest is not null)
        {
            // in a scenario's wait, under the scenario's own gates; it goes on when this one has left
            var inWait = new System.Runtime.CompilerServices.StrongBox<Task?>();
            try
            {
                var early = await RunOnLabViewAsync(body, Left(), timeoutSeconds, ct, inWait);
                if (brief!.Stands(early)) return early;
            }
            // a brief call changes nothing, so what failed beside a running VI may be asked again
            catch (ComException e) when (e.Kind is not "comCallTimedOut" and not "labviewNotRunning") { }
            finally { ReleaseWhenSettled(inWait.Value, guest.Leave); }
            mine = await ComGate.WaitAsync(Left(), ct);
        }
        if (!mine) throw timedOut;
        // A WORKER LEFT RUNNING INSIDE LabVIEW - a timeout or a cancellation after dispatch - keeps
        // every lock of this operation until it ends. They were released at once until 2026-12-21:
        // a second worker entered while the first was still blocked in COM, and a project close
        // passed the overlap guard in that window (issue #275).
        var running = new System.Runtime.CompilerServices.StrongBox<Task?>();
        if (Lane.Value is not { } lane)
        {
            // the default: alone - after every lane operation still running has finished
            IDisposable? turn = null;
            try
            {
                Task idle;
                lock (LaneCount) idle = LanesIdle.Task;
                if (!await idle.WaitAsync(Left(), ct).ContinueWith(t => t.IsCompletedSuccessfully,
                        TaskScheduler.Default))
                    throw timedOut;
                turn = await AcrossProcesses.LabViewTurnAsync(Left(), ct) ?? throw timedOut;
                return await RunOnLabViewAsync(body, Left(), timeoutSeconds, ct, running);
            }
            finally
            {
                var held = turn;
                ReleaseWhenSettled(running.Value, () => { held?.Dispose(); ComGate.Release(); });
            }
        }
        // a LANE: alone within its lane, beside the other lanes. Only lvai_layout_diagrams opens
        // lanes, one per worker, each on VIs of its own and with helper VIs of its own
        // (ComposedHelpers): what the race above needs - two operations on ONE VI, or one helper
        // VI's controls written by two callers - cannot happen between two lanes. Measured
        // 2026-10-18 with four server processes over ATM_DQMH_Cold's 76 VIs: 76 of 76 laid out where
        // planned and executable, 46 s against 73 s for one, while the same four sharing one set of
        // helper VIs read each other's dumps (49 of 76 failed or landed off)
        var gate = LaneGates.GetOrAdd(lane, _ => new SemaphoreSlim(1, 1));
        var first = false;
        lock (LaneCount)
        {
            if (LaneCount.Value++ == 0)
            {
                LanesIdle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                first = true;
            }
        }
        try
        {
            // the lanes share one turn: the first takes it, still alone behind ComGate, and the
            // last gives it back
            try { if (first) LanesTurn = await AcrossProcesses.LabViewTurnAsync(Left(), ct) ?? throw timedOut; }
            finally { ComGate.Release(); }
            if (!await gate.WaitAsync(Left(), ct)) throw timedOut;
            try { return await RunOnLabViewAsync(body, Left(), timeoutSeconds, ct, running); }
            finally { if (running.Value is null) gate.Release(); }
        }
        finally
        {
            // the lane, its gate and the shared turn too stay taken while a worker of it runs
            ReleaseWhenSettled(running.Value, () =>
            {
                if (running.Value is not null) gate.Release();
                lock (LaneCount)
                {
                    if (--LaneCount.Value == 0)
                    {
                        LanesTurn?.Dispose();
                        LanesTurn = null;
                        LanesIdle.TrySetResult();
                    }
                }
            });
        }
    }

    /// <summary><paramref name="body"/>, its time inside LabVIEW noted under <paramref name="kind"/>.</summary>
    private static Func<object, T> Measured<T>(string kind, Func<object, T> body) => app =>
    {
        var took = Stopwatch.StartNew();
        try { return body(app); }
        finally { LabViewGuests.Note(kind, took.ElapsedMilliseconds); }
    };

    /// <summary>
    /// The gate to LabVIEW, or - for a brief call, where a scenario waits first - a place in that wait. Exactly one of
    /// the two; neither when <paramref name="budget"/> ran out.
    /// </summary>
    private static async Task<(bool Gate, LabViewGuests.Guest? Guest)> GateOrGapAsync(string? kind, TimeSpan budget, CancellationToken ct)
    {
        if (kind is null) return (await ComGate.WaitAsync(budget, ct), null);
        if (ComGate.Wait(0, CancellationToken.None)) return (true, null);
        var guest = LabViewGuests.Arrive(kind);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var gate = ComGate.WaitAsync(budget, stop.Token);
        await Task.WhenAny(gate, guest.LetIn);
        if (guest.Withdraw()) return (await gate, null);
        // let in: a gate that came at the same moment goes back
        await stop.CancelAsync();
        try { if (await gate) ComGate.Release(); }
        catch (OperationCanceledException) { }
        if (!ct.IsCancellationRequested) return (false, guest);
        guest.Leave();
        throw new OperationCanceledException(ct);
    }

    /// <summary>
    /// Runs <paramref name="body"/> while NO OTHER call of this server reaches LabVIEW: what the body's own
    /// ActiveX operations read of LabVIEW still holds when it acts on it. For "is this VI loaded? no -
    /// then write its file" (StaleInMemoryGuard.WriteUnlessHeldAsync), which must be one step. The same
    /// gates as a default operation's, taken once for the whole body, so keep it short. Throws
    /// <see cref="NotStarted"/>, with the body not run, when LabVIEW was not free in time.
    /// </summary>
    internal static async Task<T> AloneAsync<T>(Func<Task<T>> body, int timeoutSeconds, CancellationToken ct,
                                               Brief<T>? brief = null)
    {
        if (Claimed.Value is { Ended: false }) return await body();
        var clock = Stopwatch.StartNew();
        async Task<T> MeasuredBody()
        {
            var took = Stopwatch.StartNew();
            try { return await body(); }
            finally { if (brief is not null) LabViewGuests.Note(brief.Kind, took.ElapsedMilliseconds); }
        }
        var hasGate = false;
        if (brief is not null)
        {
            var (mine, guest) = await GateOrGapAsync(brief.Kind, TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 3600)), ct);
            hasGate = mine;
            if (!mine && guest is null) throw new ComException(NotStarted, $"LabVIEW was not free within {timeoutSeconds} s.");
            if (guest is not null)
            {
                var claim = new Claim();
                try
                {
                    Claimed.Value = claim;
                    var early = await MeasuredBody();
                    if (brief.Stands(early)) return early;
                }
                finally
                {
                    claim.Ended = true;
                    Claimed.Value = null;
                    ReleaseWhenSettled(claim.Running, guest.Leave);
                }
            }
        }
        using var turn = await TakeTurnAsync(Math.Max(1, timeoutSeconds - (int)clock.Elapsed.TotalSeconds), ct, hasGate);
        turn.Enter();
        return await MeasuredBody();
    }

    /// <summary>
    /// LabVIEW for this flow alone until the answer is disposed, for a holder that lets others in between
    /// two parts of its work (a scenario of lvai_running_vi); <see cref="AloneAsync{T}"/> is the same for one
    /// body. The others wait from here on; the holder calls <see cref="Turn.Enter"/> before its own operations,
    /// or they wait too. Throws <see cref="NotStarted"/> when LabVIEW was not free in time.
    /// </summary>
    internal static async Task<Turn> TakeTurnAsync(int timeoutSeconds, CancellationToken ct, bool hasGate = false)
    {
        var budget = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 3600));
        var clock = Stopwatch.StartNew();
        TimeSpan Left() => budget - clock.Elapsed > TimeSpan.Zero ? budget - clock.Elapsed : TimeSpan.Zero;
        var timedOut = new ComException(NotStarted, $"LabVIEW was not free within {timeoutSeconds} s.");
        if (!hasGate && !await ComGate.WaitAsync(budget, ct)) throw timedOut;
        try
        {
            Task idle;
            lock (LaneCount) idle = LanesIdle.Task;
            if (!await idle.WaitAsync(Left(), ct).ContinueWith(t => t.IsCompletedSuccessfully, TaskScheduler.Default))
                throw timedOut;
            return new Turn(await AcrossProcesses.LabViewTurnAsync(Left(), ct) ?? throw timedOut);
        }
        catch
        {
            ComGate.Release();
            throw;
        }
    }

    /// <summary>What <see cref="TakeTurnAsync"/> took. Disposed, it goes to the next in the queue - or, when an
    /// operation of it is still inside LabVIEW after its timeout, once that has ended.</summary>
    internal sealed class Turn(IDisposable acrossProcesses) : IDisposable
    {
        private readonly Claim _claim = new();
        private readonly Stopwatch _since = Stopwatch.StartNew();
        private int _given;

        internal long HeldMs => _since.ElapsedMilliseconds;

        /// <summary>The CALLING flow's ActiveX operations run inside this turn from here on. To be called in
        /// the method that does the work: what an async method sets does not reach its caller.</summary>
        internal void Enter() => Claimed.Value = _claim;

        /// <summary>
        /// The holder waits and does nothing in LabVIEW meanwhile: brief calls go in one after the other
        /// (<see cref="LabViewGuests"/>). Answers how many did and by how much the last one outstayed the wait. One
        /// that does not leave within <paramref name="patienceMs"/> hangs: the holder's next operation says so.
        /// </summary>
        internal async Task<(int LetIn, long OverMs)> LendAsync(int waitMs, int patienceMs, CancellationToken ct)
        {
            var (letIn, stillIn) = await LabViewGuests.WaitAsync(waitMs, ct);
            if (stillIn is null) return (letIn, 0);
            var over = Stopwatch.StartNew();
            await Task.WhenAny(stillIn, Task.Delay(patienceMs, ct));
            if (!stillIn.IsCompleted) _claim.Running = stillIn;
            return (letIn, over.ElapsedMilliseconds);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _given, 1) != 0) return;
            _claim.Ended = true;     // for whatever the work left running in this flow
            ReleaseWhenSettled(_claim.Running, () => { acrossProcesses.Dispose(); ComGate.Release(); });
        }
    }

    /// <summary>One <see cref="Turn"/>: Running is an operation that outlived its timeout.</summary>
    private sealed class Claim
    {
        public volatile bool Ended;
        public volatile Task? Running;
    }
    private static readonly AsyncLocal<Claim?> Claimed = new();

    /// <summary>
    /// Counts what this server had LabVIEW do that may LOAD a VI, at its start and at its end. Unchanged
    /// since a reading of LabVIEW's memory means that reading still holds, and nobody needs another. Calls
    /// of other processes and the user's own clicks are not in it.
    /// </summary>
    internal static long Activity => Interlocked.Read(ref _activity);
    private static long _activity;
    internal static void NoteActivity() => Interlocked.Increment(ref _activity);

    /// <summary>Set in the flow of a reading of LabVIEW's memory: it loads nothing but its own helper.</summary>
    internal static readonly AsyncLocal<bool> OnlyLists = new();

    /// <summary>
    /// What a flow's ActiveX operations waited for other calls, and when the last one was done in LabVIEW.
    /// Set by a scenario (lvai_running_vi steps): a read that queued 6 s behind another agent's call showed the VI
    /// after its inactivity timeout, and the answer gave the agent no way to see that (ATM run cold-9).
    /// </summary>
    internal sealed class Timing
    {
        public long QueuedMs { get; private set; }
        /// <summary><see cref="Stopwatch.GetTimestamp"/> when the last operation had its answer; 0 for none.</summary>
        public long DoneAt { get; private set; }
        /// <summary>Another try after <paramref name="ms"/> of waiting for a VI another run held: all of that was
        /// waiting, the queueing of the tries before included.</summary>
        internal void WaitedFor(long ms) => QueuedMs = ms;
        internal Func<object, T> Around<T>(Func<object, T> body, Stopwatch since) => app =>
        {
            QueuedMs += since.ElapsedMilliseconds;
            var result = body(app);
            DoneAt = Stopwatch.GetTimestamp();
            return result;
        };
    }
    internal static readonly AsyncLocal<Timing?> Timed = new();

    /// <summary>The kind of a call that never reached LabVIEW because another one held it: safe to repeat.</summary>
    public const string NotStarted = "comCallNotStarted";

    /// <summary>
    /// <paramref name="release"/> now when <paramref name="running"/> is null; otherwise once that
    /// worker - still inside a COM call - has ended. Until then the worker counts as a call in
    /// flight for the project-change guard (ParallelCalls), in this process and across processes,
    /// so no project is opened or closed under it.
    /// </summary>
    private static void ReleaseWhenSettled(Task? running, Action release)
    {
        if (running is null || running.IsCompleted)
        {
            release();
            return;
        }
        var inFlight = ParallelCalls.Shared.Enter(StillRunningCall);
        _ = running.ContinueWith(_ =>
        {
            // the worker has ended: out of the calls in flight first, then the gates open
            try { inFlight.Dispose(); }
            finally { release(); }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>How a worker left running after its caller gave up is named among the calls in flight.</summary>
    internal const string StillRunningCall = "an ActiveX call to LabVIEW still running after its caller's timeout";

    /// <summary>The gate <see cref="WithLabViewAsync{T}"/> holds for the length of one operation.</summary>
    private static readonly SemaphoreSlim ComGate = new(1, 1);

    /// <summary>
    /// The ActiveX lane of the current async flow: null for everything but the workers of
    /// lvai_layout_diagrams. An operation in a lane runs beside the other lanes, never beside a
    /// default one; ComposedHelpers names the helper VIs after it.
    /// </summary>
    internal static readonly AsyncLocal<string?> Lane = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> LaneGates = new();
    private sealed class Counter { public int Value; }
    private static readonly Counter LaneCount = new();
    private static IDisposable? LanesTurn;
    private static TaskCompletionSource LanesIdle = Completed();
    private static TaskCompletionSource Completed()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        done.SetResult();
        return done;
    }

    private static async Task<T> RunOnLabViewAsync<T>(Func<object, T> body, TimeSpan remaining,
                                                      int timeoutSeconds, CancellationToken ct,
                                                      System.Runtime.CompilerServices.StrongBox<Task?> running)
    {
        // ASKED AGAIN NOW THAT THE CALL HAS ITS TURN: the LabVIEW it saw before it queued may have ended meanwhile, and
        // activating COM would start one. Reported 2026-12 (issue #329): 17 answers in 6.5 minutes after an abort said a
        // second LabVIEW had been started and ended, and other calls took it for one "still starting".
        if (Gone() is { } gone) throw new ComException("labviewNotRunning", gone);
        var work = Task.Factory.StartNew(() =>
        {
            // ActiveX is a Windows facility - the guard sits here, in the lambda, because that is
            // where the platform analyzer looks (CA1416), and NotReady above cannot vouch for it
            if (!OperatingSystem.IsWindows())
                throw new ComException("notWindows", "LabVIEW's ActiveX server is reachable on Windows only.");
            if (!OnlyLists.Value) NoteActivity();
            try
            {
                if (FakeApplication.Value is { } fake) return body(fake);
                var app = Attach();
                try { return body(app); }
                finally { Release(app); }
            }
            finally { if (!OnlyLists.Value) NoteActivity(); }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        try
        {
            return await work.WaitAsync(remaining > TimeSpan.FromSeconds(1) ? remaining : TimeSpan.FromSeconds(1), ct);
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException && !work.IsCompleted)
        {
            // The worker cannot be stopped - it is blocked inside a COM call - so its eventual
            // outcome is observed and dropped rather than left to crash the finaliser, and the
            // caller keeps its locks until it ends (issue #275)
            running.Value = work.ContinueWith(t => _ = t.Exception, CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            if (e is OperationCanceledException) throw;
            var windows = VisibleWindowTitles();
            throw new ComException("comCallTimedOut",
                $"LabVIEW did not answer over COM within {timeoutSeconds} s. A COM call that does " +
                "not return is almost always waiting behind a dialog; LabVIEW's visible windows: " +
                (windows.Count == 0 ? "none" : string.Join(" | ", windows)) +
                ". Close the dialog and call again. The call was DISPATCHED and may still take " +
                "effect: this server holds further ActiveX calls and project changes until it " +
                "ends, and an operation that changes files should be checked before it is repeated.");
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            throw new ComException("comCallFailed", Inner(e));
        }
        catch (COMException e)
        {
            throw new ComException("comCallFailed", e.Message);
        }
    }

    /// <summary>
    /// Keep a VI LOADED until the answer is disposed: a reference held on a thread of its own, so
    /// helpers that open the VI by path one after the other reach the copy in memory instead of
    /// loading it again. Measured 2026-10-16: a Caraya test VI takes 1.6-2.5 s to load cold, and
    /// lvai_layout_diagram loaded each one twice, once for its dump and once for its apply.
    /// Null when nothing could be held - an optimisation, never a precondition: the caller goes on
    /// without it. A pylabview edit of the file must not run while a hold stands, or LabVIEW keeps
    /// serving the copy it holds.
    /// </summary>
    public static Task<IAsyncDisposable?> HoldAsync(string viPath, int timeoutSeconds, CancellationToken ct) =>
        HoldAsync([viPath], timeoutSeconds, ct);

    /// <summary>The same for several VIs on ONE thread; a path LabVIEW refuses is left out.</summary>
    public static async Task<IAsyncDisposable?> HoldAsync(IReadOnlyList<string> viPaths, int timeoutSeconds,
                                                          CancellationToken ct)
    {
        if (NotReady() is not null || !OperatingSystem.IsWindows()) return null;
        var opened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            object? app = null;
            var held = new List<object>();
            try
            {
                if (!OperatingSystem.IsWindows() || NotReady() is not null) { opened.TrySetResult(false); return; }
                NoteActivity();
                app = Attach();
                foreach (var path in viPaths)
                {
                    try
                    {
                        if (Call(app, "GetVIReference", Path.GetFullPath(path)) is { } vi) held.Add(vi);
                    }
                    catch (Exception e) when (e is TargetInvocationException or COMException or ArgumentException) { }
                }
                NoteActivity();
                opened.TrySetResult(held.Count > 0);
                if (held.Count > 0) release.Wait();
            }
            catch (Exception e) when (e is TargetInvocationException or COMException or ArgumentException
                                          or ComException)
            {
                opened.TrySetResult(false);
            }
            finally
            {
                foreach (var vi in held) Release(vi);
                if (app is not null) Release(app);
            }
        }) { IsBackground = true, Name = "LabVIEW VI hold" };
        thread.Start();
        bool any;
        try { any = await opened.Task.WaitAsync(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 3600)), ct); }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException) { any = false; }
        if (any) return new Hold(release, thread);
        release.Set();
        return null;
    }

    private sealed class Hold(ManualResetEventSlim release, Thread thread) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            release.Set();
            // the reference is released on its own thread; a COM call that hangs there must not
            // hang the caller, so it gets a few seconds and is left behind after that
            thread.Join(TimeSpan.FromSeconds(5));
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>
    /// Open a VI's front panel in LabVIEW's editor - the ActiveX counterpart of opening it with
    /// lvai_open_file, for a route that needs the VI open THERE (a scripting call that ends the
    /// session on a VI the editor does not hold). The open panel keeps the VI in memory after the
    /// reference is released. Answers whether the panel reads open afterwards.
    /// </summary>
    public static Task<bool> OpenFrontPanelAsync(string viPath, int timeoutSeconds, CancellationToken ct) =>
        WithLabViewAsync(app => WithVi(app, viPath, vi =>
        {
            vi.GetType().InvokeMember("FPWinOpen", BindingFlags.SetProperty, null, vi, [true],
                                      CultureInfo.InvariantCulture);
            return Get(vi, "FPWinOpen") is true;
        }), timeoutSeconds, ct);

    /// <summary>A VI's Execution State: 0 eBad, 1 eIdle, 2 eRunTopLevel, 3 eRunning.</summary>
    public static Task<int> ExecStateAsync(string viPath, int timeoutSeconds, CancellationToken ct) =>
        StandIn.Value is { ExecState: { } stand } ? Task.FromResult(stand(viPath)) :
        WithLabViewAsync(app => WithVi(app, viPath, vi => Convert.ToInt32(Get(vi, "ExecState"),
                                                                          CultureInfo.InvariantCulture)),
                         timeoutSeconds, ct, new Brief<int>("state", s => !HeldByARun(s)));

    /// <summary>2 or 3: the VI runs or a running caller reserves it. In a scenario's wait that is the scenario's doing.</summary>
    internal static bool HeldByARun(int execState) => execState is 2 or 3;

    /// <summary>
    /// A VI's reentrancy as LabVIEW reads it: `IsReentrant`, and `ReentrancyType` (0 shared
    /// clones, 1 preallocated - meaningful only when reentrant). Measured 2026-11-11 with VIs whose
    /// file bits were set on purpose (docs/aixml-reference.md section 9). Two agents could not get
    /// this from their own PowerShell COM (`New-Object` handed back an object nothing bound to), so
    /// lvai_exec_state answers it.
    /// </summary>
    public static Task<(bool Reentrant, int Type)> ReentrancyAsync(string viPath, int timeoutSeconds,
                                                                   CancellationToken ct) =>
        WithLabViewAsync(app => WithVi(app, viPath, vi => (
            Get(vi, "IsReentrant") is true,
            Convert.ToInt32(Get(vi, "ReentrancyType"), CultureInfo.InvariantCulture))),
                         timeoutSeconds, ct, new Brief<(bool, int)>("reentrancy", _ => true));

    /// <summary>What LabVIEW reads of a VI's Execution page over COM - the seven it answers there.</summary>
    internal sealed record ExecutionReading(bool AllowDebugging, bool Reentrant, int ReentrancyType,
                                            int Priority, int ExecutionSystem, bool RunOnOpen,
                                            bool SuspendOnCall);

    /// <summary>
    /// The Execution page as LabVIEW reads it. COM names, measured 2026-11-11: ExecPriority 1..6
    /// (background .. subroutine), PreferredExecSystem 1..6 plus 7 for same as caller. Automatic
    /// error handling, inline, clear indicators and auto handle menus have no COM property.
    /// </summary>
    public static Task<ExecutionReading> ExecutionAsync(string viPath, int timeoutSeconds, CancellationToken ct) =>
        WithLabViewAsync(app => WithVi(app, viPath, vi => new ExecutionReading(
            Get(vi, "AllowDebugging") is true,
            Get(vi, "IsReentrant") is true,
            Convert.ToInt32(Get(vi, "ReentrancyType"), CultureInfo.InvariantCulture),
            Convert.ToInt32(Get(vi, "ExecPriority"), CultureInfo.InvariantCulture),
            Convert.ToInt32(Get(vi, "PreferredExecSystem"), CultureInfo.InvariantCulture),
            Get(vi, "RunOnOpen") is true,
            Get(vi, "SuspendOnCall") is true)), timeoutSeconds, ct);

    /// <summary>
    /// Print.VI To HTML over ActiveX, so the top-level diagram lands as `&lt;base&gt;d.png` in
    /// <paramref name="imageDirectory"/>. Format 1 is STANDARD - connector pane, front panel, block
    /// diagram and nothing else; image format 0 PNG, depth 24. Measured 2026-10-10: 44 ms on a
    /// small VI.
    ///
    /// It printed format 4, COMPLETE, until 2026-10-12, which also draws the VI's position in the
    /// hierarchy and every subVI's icon - the class and its methods' icons for a VI that calls a
    /// class. LabVIEW 2025 aborted that print of composed class callers (`bad image in
    /// ValidateImage`, the user's bug reports) while its IDE printed the same files; only the
    /// diagram is ever read here, so the rest is not printed.
    /// </summary>
    public static Task<bool> PrintToHtmlAsync(string viPath, string htmlPath, string imageDirectory,
                                              int timeoutSeconds, CancellationToken ct) =>
        WithLabViewAsync(app => WithVi(app, viPath, vi =>
        {
            Call(vi, "PrintVIToHTML", htmlPath, false, PrintFormatStandard, 0, 24, imageDirectory);
            return true;
        }), timeoutSeconds, ct, new Brief<bool>("print", printed => printed));

    /// <summary>Print.VI To HTML's Format: {Custom, Standard, Using Panel, Using SubVI, Complete}.</summary>
    internal const int PrintFormatStandard = 1;

    /// <summary>
    /// LabVIEW's Application object - of the LabVIEW that RUNS, never a new one. LabVIEW does not
    /// register in the running-object table (GetActiveObject answers MK_E_UNAVAILABLE on an IDE
    /// started by hand), so the object is CREATED, which reaches the running instance - unless that
    /// instance does not answer, hung after a crash: COM then STARTS a second LabVIEW with
    /// /Automation -Embedding. Such a LabVIEW quits as soon as the call releases it, and with JKI's
    /// SDP running it asks first, "Quitting aborts all running VIs" - a modal on the user's screen;
    /// the next call started the next one, four in fifteen minutes (2026-10-16). So the processes
    /// are compared around the creation, and a LabVIEW this call started is ended at once.
    ///
    /// AND THE BITNESS IS THE RUNNING LABVIEW'S, not this server's. This server is 64-bit, and a
    /// plain creation activates the registration of the CLIENT's bitness - on a station with
    /// LabVIEW 2026 32-bit running and LabVIEW 2024 64-bit installed every call started LabVIEW 2024
    /// (measured in a colleague's fork, 2026-10-12). So the server context names the bitness of the
    /// newest running LabVIEW (CLSCTX_ACTIVATE_32/64_BIT_SERVER), and the started-LabVIEW guard above
    /// stays as the backstop.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static object Attach()
    {
        var type = Type.GetTypeFromProgID(ProgId)
            ?? throw new ComException("activeXNotRegistered",
                $"{ProgId} is not registered, so LabVIEW's ActiveX server cannot be reached. " +
                "It is registered by LabVIEW's installer; a repair install restores it.");
        var before = RunningPids();
        var app = Create(type.GUID, ServerBitness(RunningLabViews()))
            ?? throw new ComException("activeXNotRegistered", $"{ProgId} gave no object.");
        var started = RunningPids().Except(before).ToList();
        if (started.Count == 0) return app;
        Release(app);
        foreach (var id in started)
        {
            try { using var p = System.Diagnostics.Process.GetProcessById(id); p.Kill(); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException
                                          or System.ComponentModel.Win32Exception) { }
        }
        throw new ComException("labviewNotAnswering",
            "The running LabVIEW did not answer over ActiveX, so COM started a second LabVIEW for " +
            "this call; it was ended again. The running one is probably hung - after a crash, or " +
            "behind a dialog. Close the dialog, or restart LabVIEW (lvai_ensure_labview starts it).");
    }

    /// <summary>The ids of every running LabVIEW - taken before a call that may kill one.</summary>
    public static IReadOnlySet<int> RunningPids()
    {
        var ids = new HashSet<int>();
        foreach (var p in global::LabVIEWMcp.Infra.LabViewLocator.RunningInstances())
        {
            try { ids.Add(p.Id); }
            catch (InvalidOperationException) { }
        }
        return ids;
    }

    /// <summary>Whether a LabVIEW running before (<paramref name="before"/>) is gone now.</summary>
    public static bool AnyGone(IReadOnlySet<int> before) =>
        before.Count > 0 && !before.IsSubsetOf(RunningPids());

    /// <summary>One control to set: its name, the value already converted, and the text it came from.</summary>
    internal sealed record Input(string Name, object Value, string Text);

    /// <summary>One control read back - its literal and the raw .NET value - or the reason it could not be.</summary>
    internal sealed record Reading(string Name, string? Value, string? Problem, object? Raw = null);

    /// <param name="ReadBackXml">
    /// The target's values as LabVIEW's own Flatten To XML wrote them, read by the composed
    /// `lvai_read_values` helper - only when a value came back as an opaque COM object and a
    /// helper was given. Null otherwise.
    /// </param>
    /// <param name="BlockedBy">Set when the run did not finish because a modal dialog blocks
    /// LabVIEW: the VI was then LEFT RUNNING, not aborted (see <see cref="LabViewState.BlockingDialog"/>).</param>
    internal sealed record RunResult(int ExecState, bool Ran, bool Finished, bool Aborted,
                                     long RunMs, IReadOnlyList<string> SetProblems,
                                     IReadOnlyList<Reading> Values, string? ReadBackXml = null,
                                     string? BlockedBy = null);

    /// <summary>
    /// A value LabVIEW's ActiveX server could not marshal. A WAVEFORM - one, or an array of them -
    /// comes back from GetControlValue as a COM object with no type information (GetTypeInfo is
    /// E_NOTIMPL, measured 2026-10-27), which printed as `System.__ComObject` with no problem named.
    /// </summary>
    internal static bool IsOpaque(object? raw) =>
        raw is not null && (Marshal.IsComObject(raw) || raw is Array a && a.Cast<object?>().Any(IsOpaque));

    /// <summary>
    /// Set <paramref name="inputs"/>, run the VI, read <paramref name="names"/> back. A broken VI
    /// is not run; a set that fails stops the run, because running on a default the caller did not
    /// ask for answers a different question. With <paramref name="runForMs"/> the values are a
    /// SNAPSHOT taken that long after the start, and the VI is then aborted.
    /// </summary>
    /// <remarks>
    /// With <paramref name="readBackHelper"/> - the composed `lvai_read_values` helper - a value
    /// LabVIEW cannot marshal (<see cref="IsOpaque"/>) is read a second way while the target's
    /// reference is still HELD: the helper opens the same VI in memory by path and flattens every
    /// value to XML in LabVIEW, so the waveform arrives as LabVIEW writes it.
    /// </remarks>
    public static Task<RunResult> RunAsync(string viPath, IReadOnlyList<Input> inputs,
                                           IReadOnlyList<string> names, int runForMs,
                                           int timeoutSeconds, CancellationToken ct,
                                           string? readBackHelper = null,
                                           string? namedSetHelper = null)
    {
        if (StandIn.Value is { Run: { } stand }) return Task.FromResult(stand(viPath, inputs, names));
        var brief = HelperOnly.Value;
        var foreground = Foreground.Value;      // read here: the body runs on a thread of its own
        return WithLabViewAsync(app => WithVi(app, viPath, vi =>
        {
            var state = Convert.ToInt32(Get(vi, "ExecState"), CultureInfo.InvariantCulture);
            if (state == 0)
                return new RunResult(0, false, false, false, 0, [], []);
            ThrowIfBusy(state, viPath);

            var setProblems = SetInputs(app, vi, viPath, inputs, namedSetHelper);
            if (setProblems.Count > 0)
                return new RunResult(state, false, false, false, 0, setProblems, []);

            // A deadline inside the overall budget, so the abort below gets to run.
            var deadline = runForMs > 0 ? runForMs : Math.Max(1000, timeoutSeconds * 1000 - 2000);
            var clock = Stopwatch.StartNew();
            var finished = false;
            foreground?.Take();
            try
            {
                Call(vi, "Run", true);
                while (clock.ElapsedMilliseconds < deadline)
                {
                    var now = Convert.ToInt32(Get(vi, "ExecState"), CultureInfo.InvariantCulture);
                    if (now is not (2 or 3)) { finished = true; break; }
                    Thread.Sleep(20);
                }
            }
            finally { foreground?.GiveBack(); }
            var runMs = clock.ElapsedMilliseconds;

            // A snapshot is read BEFORE the abort, so it shows the VI as it stood; a timed-out
            // run is read after, and its values are whatever the abort left.
            var values = finished || runForMs > 0 ? ReadAll(vi, names) : null;
            var aborted = false;

            // NO ABORT BEHIND A MODAL: aborting a VI that a modal dialog blocks left LabVIEW in
            // "Resetting VI" for good, even after the dialog was answered (measured twice,
            // 2026-11-14). Left running, it finishes once somebody answers the dialog.
            if (!finished && runForMs <= 0 && LabViewState.BlockingDialog() is { } dialog)
                return new RunResult(state, true, false, false, runMs, [], [], null, dialog);
            if (!finished)
            {
                try { Call(vi, "Abort"); aborted = true; }
                catch (Exception e) when (e is TargetInvocationException or COMException) { }
            }
            values ??= ReadAll(vi, names);
            string? readBack = null;
            // a value GetControlValue REFUSED goes the same way: a LabVIEW class object answers
            // E_INVALIDARG over ActiveX (measured 2026-11-30, Counter out of the week test)
            if (readBackHelper is not null && values.Any(v => IsOpaque(v.Raw) || v.Problem is not null))
                readBack = WithVi(app, readBackHelper, helper =>
                {
                    Call(helper, "SetControlValue", "VI Path", Path.GetFullPath(viPath));
                    Call(helper, "Run", false);
                    return Call(helper, "GetControlValue", "values xml") as string;
                });
            return new RunResult(state, true, finished, aborted, runMs, [], values, readBack);
        }), timeoutSeconds, ct, brief);
    }

    /// <summary>Set in the flow of a run of a HELPER of ours that only reads: it may go in during a scenario's wait.
    /// Never set for a VI of the user's - nobody knows how long that runs or what it does.</summary>
    internal static readonly AsyncLocal<Brief<RunResult>?> HelperOnly = new();

    /// <summary>Set in the flow of a run that needs LabVIEW in front of the other programs (a Caraya suite).</summary>
    internal static readonly AsyncLocal<LabViewForeground?> Foreground = new();

    /// <summary>LabVIEW runs the VI, or a running caller reserves it: it cannot be run now.</summary>
    public const string ViBusy = "viBusy";

    /// <summary>
    /// Refuses a VI that runs or is reserved BEFORE an input is set. LabVIEW refuses the Run itself (0x3E8), but
    /// by then the inputs stood in the controls of a VI another agent's run was using (until 2026-12-30).
    /// </summary>
    private static void ThrowIfBusy(int state, string viPath)
    {
        if (state is 2 or 3)
            throw new ComException(ViBusy, $"'{Path.GetFileName(viPath)}' is in execution state {state}.");
    }

    // ------------------------------------------------------------ a VI that keeps running

    internal sealed record StartResult(int StateBefore, int StateAfter, bool PanelOpen, bool AlreadyRunning,
                                       IReadOnlyList<string> SetProblems);

    /// <summary>
    /// Start a VI and RETURN while it runs: inputs set, its front panel opened - a VI run without
    /// waiting whose last reference closes is left to LabVIEW, and an open panel is what keeps a
    /// top-level VI in memory (a field project's launch helper: open, show the panel, run without
    /// waiting) - then Run without waiting. A broken VI is not run; one already running is left as
    /// it is. In LabVIEW's MAIN instance, where an application the user starts by hand runs too.
    /// </summary>
    public static Task<StartResult> StartAsync(string viPath, IReadOnlyList<Input> inputs, bool openPanel,
                                               int timeoutSeconds, CancellationToken ct,
                                               string? namedSetHelper = null) =>
        WithLabViewAsync(app => WithVi(app, viPath, vi =>
        {
            var before = Convert.ToInt32(Get(vi, "ExecState"), CultureInfo.InvariantCulture);
            if (before == 0) return new StartResult(0, 0, false, false, []);
            if (before is 2 or 3)
                return new StartResult(before, before, Get(vi, "FPWinOpen") is true, true, []);
            var problems = SetInputs(app, vi, viPath, inputs, namedSetHelper);
            if (problems.Count > 0) return new StartResult(before, before, false, false, problems);
            if (openPanel)
                vi.GetType().InvokeMember("FPWinOpen", BindingFlags.SetProperty, null, vi, [true],
                                          CultureInfo.InvariantCulture);
            Call(vi, "Run", true);
            Thread.Sleep(300);
            var after = Convert.ToInt32(Get(vi, "ExecState"), CultureInfo.InvariantCulture);
            return new StartResult(before, after, Get(vi, "FPWinOpen") is true, false, []);
        }), timeoutSeconds, ct);

    /// <summary>The VI's execution state and the named controls' and indicators' values, read as it runs.</summary>
    public static Task<(int State, IReadOnlyList<Reading> Values)> ReadRunningAsync(
        string viPath, IReadOnlyList<string> names, int timeoutSeconds, CancellationToken ct) =>
        WithLabViewAsync(app => WithVi(app, viPath, vi =>
            (Convert.ToInt32(Get(vi, "ExecState"), CultureInfo.InvariantCulture), (IReadOnlyList<Reading>)ReadAll(vi, names))),
            timeoutSeconds, ct);

    /// <summary>
    /// Every panel control's - top-level or on a tab control's page - Disabled, Blinking, Visible
    /// and Key Focus, by label, read by the
    /// composed `lvai_control_props` helper while the target is HELD (its Open VI Reference then
    /// reaches the running VI in memory). ActiveX reads a control's VALUE only; CLD benchmark builds
    /// could not verify enabled/disabled buttons or a blinking LED without this (2026-11-17).
    /// </summary>
    public static Task<(Dictionary<string, Dictionary<string, string>> Properties, string? ErrorXml)> ReadPropertiesAsync(
        string viPath, string propsHelper, int timeoutSeconds, CancellationToken ct) =>
        WithLabViewAsync(app => WithVi(app, viPath, _ => WithVi(app, propsHelper, helper =>
        {
            Call(helper, "SetControlValue", "VI Path", Path.GetFullPath(viPath));
            Call(helper, "Run", false);
            var text = Call(helper, "GetControlValue", "Properties") as string ?? "";
            return (ParseProperties(text), Call(helper, "GetControlValue", "error xml") as string);
        })), timeoutSeconds, ct);

    /// <summary>The names <see cref="ParseProperties"/> gives each column, in the helper's order.</summary>
    internal static readonly string[] PropertyColumns = ["Disabled", "Blinking", "Visible", "Key Focus"];

    /// <summary>
    /// The helper's lines, `Label TAB Disabled TAB Blinking TAB Visible TAB Key Focus`, as
    /// label -> property -> text: Disabled as LabVIEW names its values (Enabled, Disabled,
    /// Disabled and Grayed Out), the booleans TRUE/FALSE as a read of a boolean answers. The first
    /// control of a label wins when two share one.
    /// </summary>
    internal static Dictionary<string, Dictionary<string, string>> ParseProperties(string text)
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var line in text.Replace("\r", "", StringComparison.Ordinal).Split('\n'))
        {
            var cells = line.Split('\t');
            if (cells.Length != PropertyColumns.Length + 1 || cells[0].Length == 0 || result.ContainsKey(cells[0])) continue;
            var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Disabled"] = cells[1] switch { "0" => "Enabled", "1" => "Disabled", "2" => "Disabled and Grayed Out", var n => n },
            };
            for (var i = 1; i < PropertyColumns.Length; i++)
                row[PropertyColumns[i]] = cells[i + 1] == "1" ? "TRUE" : "FALSE";
            result[cells[0]] = row;
        }
        return result;
    }

    /// <summary>
    /// Set control values of a VI as it runs - SetControlValue, which fires NO Value Change event
    /// (an event-driven VI is driven with Value (Signaling), the press/signal route). The problems,
    /// empty when all took.
    /// </summary>
    public static Task<(int State, IReadOnlyList<string> Problems)> SetRunningAsync(
        string viPath, IReadOnlyList<Input> inputs, int timeoutSeconds, CancellationToken ct,
        string? namedSetHelper = null) =>
        WithLabViewAsync(app => WithVi(app, viPath, vi =>
            (Convert.ToInt32(Get(vi, "ExecState"), CultureInfo.InvariantCulture),
             (IReadOnlyList<string>)SetInputs(app, vi, viPath, inputs, namedSetHelper))),
            timeoutSeconds, ct);

    internal sealed record StopResult(int StateBefore, int StateAfter, bool Aborted, long WaitedMs, bool PanelClosed);

    /// <summary>
    /// Wait up to <paramref name="waitMs"/> for the VI to end on its own (after a stop control was
    /// pressed), then ABORT it if it still runs - Abort runs no cleanup the diagram may hold, which
    /// the answer says - and close its panel when asked.
    /// </summary>
    public static Task<StopResult> StopAsync(string viPath, int waitMs, bool abort, bool closePanel,
                                             int timeoutSeconds, CancellationToken ct) =>
        WithLabViewAsync(app => WithVi(app, viPath, vi =>
        {
            var before = Convert.ToInt32(Get(vi, "ExecState"), CultureInfo.InvariantCulture);
            var clock = Stopwatch.StartNew();
            var state = before;
            while (state is 2 or 3 && clock.ElapsedMilliseconds < waitMs)
            {
                Thread.Sleep(50);
                state = Convert.ToInt32(Get(vi, "ExecState"), CultureInfo.InvariantCulture);
            }
            var aborted = false;
            if (state is 2 or 3 && abort)
            {
                try { Call(vi, "Abort"); aborted = true; }
                catch (Exception e) when (e is TargetInvocationException or COMException) { }
                state = Convert.ToInt32(Get(vi, "ExecState"), CultureInfo.InvariantCulture);
            }
            var closed = false;
            if (closePanel && state is not (2 or 3) && Get(vi, "FPWinOpen") is true)
            {
                vi.GetType().InvokeMember("FPWinOpen", BindingFlags.SetProperty, null, vi, [false],
                                          CultureInfo.InvariantCulture);
                closed = Get(vi, "FPWinOpen") is not true;
            }
            return new StopResult(before, state, aborted, clock.ElapsedMilliseconds, closed);
        }), timeoutSeconds, ct);

    /// <summary>
    /// Run a composed HELPER VI to the end with string inputs and read its string and numeric outputs
    /// as text (a number read null in silence until 2026-12-17) - for what
    /// ActiveX cannot do itself (Value (Signaling) on a VI that is already running).
    /// </summary>
    public static Task<IReadOnlyDictionary<string, string?>> RunHelperAsync(
        string helperPath, IReadOnlyDictionary<string, string> inputs, IReadOnlyList<string> outputs,
        int timeoutSeconds, CancellationToken ct) =>
        WithLabViewAsync(app => WithVi(app, helperPath, helper =>
        {
            foreach (var (name, value) in inputs) Call(helper, "SetControlValue", name, value);
            Call(helper, "Run", false);
            var read = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var name in outputs)
            {
                try { read[name] = OutputText(Call(helper, "GetControlValue", name)); }
                catch (Exception e) when (e is TargetInvocationException or COMException) { read[name] = null; }
            }
            return (IReadOnlyDictionary<string, string?>)read;
        }), timeoutSeconds, ct);

    /// <summary>A helper's output as text: a string as it is, a number invariant, anything else null.</summary>
    internal static string? OutputText(object? value) =>
        value as string ?? (value is int or uint or short or ushort or byte or sbyte or long or ulong or double or float
            ? Convert.ToString(value, CultureInfo.InvariantCulture) : null);

    internal sealed record HelperRun(int TargetExecState, bool Finished, long RunMs,
                                     IReadOnlyList<string> SetProblems,
                                     IReadOnlyDictionary<string, string?> Outputs,
                                     int KeyPresses = 0, int KeyPressesWithoutPanel = 0,
                                     bool? PanelInFront = null);

    /// <summary>
    /// Set <paramref name="targetInputs"/> on the target, then run a HELPER VI that drives it -
    /// `lvai_run_for_ms`, which runs the target, fires Value (Signaling) through VI Server and
    /// snapshots its panel, the one thing ActiveX itself cannot do. The target's reference is HELD
    /// while the helper runs, so the helper's Open VI Reference by path reaches the same VI in
    /// memory, values set, and the inputs keep their real types (the helper sets strings only).
    /// The helper's outputs are read back as text.
    /// </summary>
    public static Task<HelperRun> RunHelperOnTargetAsync(string targetPath, IReadOnlyList<Input> targetInputs,
                                                         string helperPath,
                                                         IReadOnlyDictionary<string, string> helperInputs,
                                                         IReadOnlyList<string> helperOutputs,
                                                         int timeoutSeconds, CancellationToken ct,
                                                         string? namedSetHelper = null,
                                                         string? keyPressCounter = null) =>
        WithLabViewAsync(app => WithVi(app, targetPath, target =>
        {
            var state = Convert.ToInt32(Get(target, "ExecState"), CultureInfo.InvariantCulture);
            if (state == 0)
                return new HelperRun(0, false, 0, [], new Dictionary<string, string?>());
            ThrowIfBusy(state, targetPath);
            var problems = SetInputs(app, target, targetPath, targetInputs, namedSetHelper);
            if (problems.Count > 0)
                return new HelperRun(state, false, 0, problems, new Dictionary<string, string?>());

            return WithVi(app, helperPath, helper =>
            {
                foreach (var (name, value) in helperInputs)
                    Call(helper, "SetControlValue", name, value);
                var deadline = Math.Max(1000, timeoutSeconds * 1000 - 2000);
                // a key press needs the target's panel window open (PanelKeys); one this run
                // opened is closed again below, or the VI stays in memory and a later generate onto
                // its path answers Error 1357
                var openedPanel = false;
                if (keyPressCounter is not null && Get(target, "FPWinOpen") is not true)
                {
                    Set(target, "FPWinOpen", true);
                    openedPanel = true;
                }
                // taken NOW, while the title still says which panel is a project's (PanelKeys.Targets)
                IReadOnlyList<nint> panels = keyPressCounter is not null && OperatingSystem.IsWindows()
                    ? PanelKeys.PanelWindows(Path.GetFileName(targetPath)) : [];
                bool? panelInFront = keyPressCounter is null ? null : PanelKeys.BringToFront(panels);
                var clock = Stopwatch.StartNew();
                Call(helper, "Run", true);
                var finished = false;
                int presses = 0, withoutPanel = 0;
                while (clock.ElapsedMilliseconds < deadline)
                {
                    var now = Convert.ToInt32(Get(helper, "ExecState"), CultureInfo.InvariantCulture);
                    if (now is not (2 or 3)) { finished = true; break; }
                    if (keyPressCounter is not null)
                    {
                        // the helper counts each latched Boolean it has given the key focus; every
                        // increase is one press of the space bar on the target's panel, inside the
                        // helper's signal gap that follows
                        var asked = 0;
                        try { asked = Convert.ToInt32(Call(helper, "GetControlValue", keyPressCounter), CultureInfo.InvariantCulture); }
                        catch (Exception e) when (e is TargetInvocationException or COMException or InvalidCastException or FormatException) { }
                        while (presses + withoutPanel < asked)
                        {
                            Thread.Sleep(30);
                            if (PanelKeys.Press(panels) > 0) presses++; else withoutPanel++;
                        }
                    }
                    Thread.Sleep(20);
                }
                var runMs = clock.ElapsedMilliseconds;
                if (!finished)
                {
                    try { Call(helper, "Abort"); } catch (Exception e) when (e is TargetInvocationException or COMException) { }
                    try { Call(target, "Abort"); } catch (Exception e) when (e is TargetInvocationException or COMException) { }
                }
                var outputs = new Dictionary<string, string?>(StringComparer.Ordinal);
                foreach (var name in helperOutputs)
                {
                    try { outputs[name] = Call(helper, "GetControlValue", name) as string; }
                    catch (Exception e) when (e is TargetInvocationException or COMException) { outputs[name] = null; }
                }
                if (openedPanel)
                {
                    try { Set(target, "FPWinOpen", false); }
                    catch (Exception e) when (e is TargetInvocationException or COMException) { }
                }
                return new HelperRun(state, finished, runMs, [], outputs, presses, withoutPanel, panelInFront);
            });
        }), timeoutSeconds, ct);

    private static List<Reading> ReadAll(object vi, IReadOnlyList<string> names)
    {
        var values = new List<Reading>();
        foreach (var name in names)
        {
            try
            {
                var raw = Call(vi, "GetControlValue", name);
                values.Add(new Reading(name, ComValues.Format(raw), null, raw));
            }
            catch (Exception e) when (e is TargetInvocationException or COMException)
            {
                values.Add(new Reading(name, null, Inner(e)));
            }
        }
        return values;
    }

    /// <summary>
    /// Set each input on the HELD target <paramref name="vi"/>; the problems, empty when all took.
    /// A <see cref="ComValues.NamedSession"/> - an IVI or VISA session, a DAQmx task - goes
    /// through <paramref name="namedSetHelper"/>, the composed `lvai_set_named_refnum`, which opens
    /// the same VI in memory by path and sets it through VI Server: SetControlValue takes no value
    /// for one and says nothing (measured 2026-10-30), so it is never tried.
    /// </summary>
    private static List<string> SetInputs(object app, object vi, string viPath, IReadOnlyList<Input> inputs,
                                          string? namedSetHelper)
    {
        var problems = new List<string>();
        foreach (var input in inputs)
        {
            try
            {
                if (input.Value is ComValues.NamedSession named)
                {
                    if (namedSetHelper is null)
                    {
                        problems.Add($"{input.Name} = '{input.Text}': a named session is set by the " +
                                     "lvai_set_named_refnum helper, and none was given");
                        continue;
                    }
                    var error = WithVi(app, namedSetHelper, helper =>
                    {
                        Call(helper, "SetControlValue", "VI Path", Path.GetFullPath(viPath));
                        Call(helper, "SetControlValue", "control name", input.Name);
                        Call(helper, "SetControlValue", "name", named.Name);
                        Call(helper, "Run", false);
                        return Call(helper, "GetControlValue", "error out") as object[];
                    });
                    if (error is { Length: >= 2 } && error[0] is true)
                        problems.Add($"{input.Name} = '{input.Text}': the set helper answered error " +
                                     $"{error[1]}{(error.Length > 2 ? " " + error[2] : "")}");
                    continue;
                }
                Call(vi, "SetControlValue", input.Name, input.Value);
            }
            catch (Exception e) when (e is TargetInvocationException or COMException or ComException)
            {
                problems.Add($"{input.Name} = '{input.Text}': {Inner(e)}");
            }
        }
        return problems;
    }

    // ------------------------------------------------------------ late binding

    private static T WithVi<T>(object app, string viPath, Func<object, T> body)
    {
        object? vi;
        try { vi = Call(app, "GetVIReference", Path.GetFullPath(viPath)); }
        catch (Exception e) when (e is TargetInvocationException or COMException)
        {
            throw new ComException(ViNotOpened, $"LabVIEW could not open '{viPath}': {Inner(e)}");
        }
        if (vi is null) throw new ComException(ViNotOpened, $"LabVIEW returned no VI for '{viPath}'.");
        try { return body(vi); }
        finally { Release(vi); }
    }

    private static object? Get(object target, string name) =>
        target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, null,
                                      CultureInfo.InvariantCulture);

    private static void Set(object target, string name, object? value) =>
        target.GetType().InvokeMember(name, BindingFlags.SetProperty, null, target, [value],
                                      CultureInfo.InvariantCulture);

    private static object? Call(object target, string name, params object?[] args)
    {
        // every VI LabVIEW opens for us passes here: by reference, or as a path a helper VI opens
        if (name is "GetVIReference" or "SetControlValue")
            foreach (var arg in args)
                if (arg is string text)
                    foreach (var line in text.Split('\n')) StaleLoads.Note(line.Trim());
        return target.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, target, args,
                                             CultureInfo.InvariantCulture);
    }

    // ------------------------------------------------------------ which LabVIEW COM reaches

    // CLSCTX_LOCAL_SERVER, and the two flags that pick a 32- or 64-bit registration
    private const uint LocalServer = 0x4;
    private const uint Activate32BitServer = 0x40000;
    private const uint Activate64BitServer = 0x80000;

    /// <summary>
    /// The bitness to ask COM for: the NEWEST running LabVIEW's - the one LabViewInUse names -
    /// or null when nothing running could be read, which leaves COM's own default.
    ///
    /// WHY. Every LabVIEW registers the same CLSID, once per bitness, and COM activates the
    /// registration of the CLIENT's bitness. This server is 64-bit. Measured 2026-10-14 on a station
    /// with LabVIEW 2026 32-bit running and LabVIEW 2024 64-bit installed: a 32-bit client attached
    /// to the running 2026, a 64-bit one STARTED LabVIEW 2024 with /Automation - and the composed
    /// 2026 VI was then refused as "File version is later than the current LabVIEW version".
    /// </summary>
    internal static int? ServerBitness(IReadOnlyList<(int Release, int Bits)> running) =>
        running.Where(r => r.Bits is 32 or 64)
               .OrderByDescending(r => r.Release)
               .Select(r => (int?)r.Bits)
               .FirstOrDefault();

    /// <summary>The CLSCTX for an activation that must reach a server of <paramref name="bits"/>.</summary>
    internal static uint ActivationContext(int? bits) => bits switch
    {
        32 => LocalServer | Activate32BitServer,
        64 => LocalServer | Activate64BitServer,
        _ => LocalServer,
    };

    /// <summary>Release year and bitness of every running LabVIEW whose path names a release.</summary>
    private static List<(int Release, int Bits)> RunningLabViews()
    {
        var found = new List<(int, int)>();
        foreach (var process in LabVIEWMcp.Infra.LabViewPresence.Processes())
        {
            using (process)
            {
                try
                {
                    if (!OperatingSystem.IsWindows()) continue;
                    var exe = process.MainModule?.FileName;
                    var folder = Path.GetFileName(Path.GetDirectoryName(exe ?? "") ?? "");
                    if (!global::LabVIEWMcp.Infra.LabViewLocator.TryParseRelease(folder, out var release)) continue;
                    var bits = !Environment.Is64BitOperatingSystem
                        ? 32
                        : IsWow64Process(process.Handle, out var wow64) ? (wow64 ? 32 : 64) : 0;
                    if (bits != 0) found.Add((release, bits));
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception
                                              or InvalidOperationException) { }
            }
        }
        return found;
    }

    /// <summary>CoCreateInstance for IDispatch with an explicit server context.</summary>
    private static object? Create(Guid clsid, int? bits)
    {
        // the CLR initialises a thread's apartment lazily; a raw CoCreateInstance needs it now
        _ = CoInitializeEx(IntPtr.Zero, 0 /* COINIT_MULTITHREADED */);
        var iid = new Guid("00020400-0000-0000-C000-000000000046");   // IDispatch
        var hr = CoCreateInstance(ref clsid, IntPtr.Zero, ActivationContext(bits), ref iid, out var app);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        return app;
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr reserved, uint coInit);

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint context, ref Guid iid,
                                               [MarshalAs(UnmanagedType.IUnknown)] out object app);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWow64Process(IntPtr process, [MarshalAs(UnmanagedType.Bool)] out bool wow64);

    private static void Release(object comObject)
    {
        if (!OperatingSystem.IsWindows()) return;   // no COM object exists anywhere else
        try { Marshal.FinalReleaseComObject(comObject); }
        catch (ArgumentException) { }
    }

    private static string Inner(Exception e)
    {
        while (e.InnerException is not null) e = e.InnerException;
        return e.Message;
    }

    // ------------------------------------------------------------ what a hang is waiting behind

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int capacity);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

    /// <summary>Titles of LabVIEW's visible top-level windows - LabVIEW draws its own dialogs.</summary>
    internal static List<string> VisibleWindowTitles()
    {
        var pids = LabVIEWMcp.Infra.LabViewPresence.Processes().Select(p =>
        {
            using (p) return (uint)p.Id;
        }).ToHashSet();
        var titles = new List<string>();
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var pid);
            if (pids.Contains(pid) && IsWindowVisible(window))
            {
                var text = new StringBuilder(256);
                if (GetWindowText(window, text, text.Capacity) > 0) titles.Add(text.ToString());
            }
            return true;
        }, IntPtr.Zero);
        return titles;
    }
}
