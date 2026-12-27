using System.Text.Json;

namespace LabVIEWMcp.Infra;

/// <summary>
/// The lock around a PROJECT CHANGE while several agents work on one LabVIEW: opening a project,
/// closing one, a graft (clipboard, and it closes and reopens the project).
///
/// HOW IT WORKS. Every TOP-LEVEL tool call passes <see cref="DiagnosingTool"/>, which takes a place
/// here (<see cref="EnterAsync"/>). A project change runs ALONE: it waits until the calls running
/// have ended, and calls that arrive while it runs wait for it. When it ends the next call goes at
/// once - nothing is timed. Neither side waits longer than <see cref="MaxWait"/>; then it is refused,
/// having done nothing, and names what it waited for.
///
/// WHAT IT REPLACED (2026-12-22). Until then a project change was refused while calls ran AND for 60 s
/// after two calls had overlapped, as evidence of agents that are thinking between two calls. In the
/// stored transcripts 61 of 68 refusals came from that window and 7 from a call really running. The
/// crash of 2026-11-11 the window was built on turned out to need no parallel agent
/// (docs/labview-crash-signatures.md), and the modal dialog of 2026-11-18 came while calls ran side by side.
/// The old check was too weak as well: it looked once, at the start, so a call arriving during a graft
/// ran beside it. docs/build-contract.md section 8.
///
/// WHAT IT DOES NOT DECIDE: whether an agent SHOULD open a project in the middle of a build. That is the
/// orchestrator's rule, in the agents' instructions; the server cannot tell two callers apart.
///
/// On the command line every call is a process, and <see cref="Shared"/> reaches the others through
/// <see cref="AcrossProcesses"/>.
/// </summary>
internal sealed class ParallelCalls(Func<DateTime> clock)
{
    /// <summary>The server's instance; tests build their own with a fake clock.</summary>
    internal static readonly ParallelCalls Shared = new(() => DateTime.UtcNow);

    /// <summary>
    /// How long an overlap counts as "agents are at work" for <see cref="ReasonToDefer"/> - the one
    /// decision nobody waits for.
    /// </summary>
    internal static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The longest wait for the lock; below the 50 s after which LateCalls answers for a call. Tests
    /// shorten it, and so does <c>LABVIEWMCP_PROJECT_WAIT_SECONDS</c> (1-45) for a process they start.
    /// </summary>
    internal static TimeSpan MaxWait { get; set; } =
        int.TryParse(Environment.GetEnvironmentVariable(MaxWaitVariable), out var s) && s is >= 1 and <= 45
            ? TimeSpan.FromSeconds(s)
            : TimeSpan.FromSeconds(45);

    internal const string MaxWaitVariable = "LABVIEWMCP_PROJECT_WAIT_SECONDS";

    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(20);

    /// <summary>One top-level call: its tool, its file for the other processes, whether it stands still.</summary>
    private sealed class Call(string tool)
    {
        internal readonly string Tool = tool;
        internal IDisposable? Held;
        /// <summary>Waiting inside its own call for the lock: it touches nothing until it has it.</summary>
        internal bool Parked;
    }

    /// <summary>The top-level call this async flow belongs to; set by <see cref="Adopt(IDisposable)"/>.</summary>
    private static readonly AsyncLocal<Call?> Current = new();

    private readonly object _gate = new();
    private readonly Dictionary<long, Call> _inFlight = [];
    /// <summary>The project change running now, by its tool; null when none is.</summary>
    private string? _exclusive;
    private long _next;
    private DateTime? _lastOverlap;
    private string[] _lastOverlapTools = [];

    /// <summary>
    /// Calls that change nothing in LabVIEW and run no VI in it - status reads and the knowledge
    /// tools. They never wait, nothing waits for them, and they are no overlap: on 2026-11-12 (Branch_Retest) an agent's
    /// two status calls at the start of its work, run side by side, cost it the 60 s window before
    /// its own project close, with no other agent anywhere. lvai_audit_files reads saved files and
    /// never reaches LabVIEW: run beside lvai_exec_state at the end of the ATM build of 2026-11-22,
    /// it cost the orchestrator the same 60 s before the project close.
    /// </summary>
    internal static readonly HashSet<string> NotCounted = new(StringComparer.Ordinal)
    {
        "pylv_status", "lvai_labview_state", "lvai_list_labview_installations",
        "lvai_aixml_reference", "lvai_vi_server_reference", "lvai_lvproj_reference",
        "lvai_lvlib_reference", "lvai_dqmh_reference", "lvai_check_aixml", "lvai_check_build_contract",
        "lvai_audit_files",
        // collects a late call by its id; the call itself still counts until its work ends. Counted,
        // it overlapped its own job and refused the project close right after (issue #163 live
        // test, 2026-11-28: projectChangeWhileParallel naming lvai_add_to_library, lvai_job_status)
        "lvai_job_status",
    };

    /// <summary>
    /// Calls that READ LabVIEW (a helper VI may run) and write no file of the user's. A project change
    /// waits for them like for any call, but an overlap made ONLY of them is no sign of agents at work
    /// (<see cref="ReasonToDefer"/>): the orchestrator runs its closing checks side by side too.
    /// </summary>
    internal static readonly HashSet<string> ReadOnly = new(StringComparer.Ordinal)
    {
        "lvai_exec_state", "lvai_coercion_dots", "lvai_error_list", "lvai_describe_vi",
        "lvai_describe_project", "lvai_describe_class", "lvai_describe_ctl", "lvai_vi_terminals",
        "lvai_connector_pane", "lvai_vis_in_memory", "lvai_palette_index", "lvai_example_index",
        "lvai_check_links", "lvai_read_icons", "pylv_extract", "pylv_route",
        // the exports write only the AIXML file they were asked for, and the check needs no
        // LabVIEW at all: a convert beside coercion_dots refused the orchestrator's own project
        // open for 60 s (second fix test, 2026-11-30)
        "lvai_convert_vi_to_aixml", "lvai_convert_vis_to_aixml", "lvai_check_aixml",
        // reads the VI with our reader and writes at most the repaired AIXML it was asked for
        "lvai_check_wiring",
    };

    /// <summary>A later overlap seen by another process. Called under the gate.</summary>
    private void Adopt()
    {
        if (!ReferenceEquals(this, Shared) || AcrossProcesses.LastOverlap() is not { } seen
            || seen.AtUtc <= (_lastOverlap ?? DateTime.MinValue)) return;
        _lastOverlap = seen.AtUtc;
        _lastOverlapTools = seen.Tools;
    }

    private IReadOnlyList<string> Elsewhere() => ReferenceEquals(this, Shared) ? AcrossProcesses.InFlight() : [];

    private sealed class Uncounted : IDisposable
    {
        internal static readonly Uncounted Instance = new();
        public void Dispose() { }
    }

    /// <summary>A top-level call starts; dispose the answer when it ends.</summary>
    internal IDisposable Enter(string tool)
    {
        if (NotCounted.Contains(tool)) return Uncounted.Instance;
        lock (_gate)
        {
            var id = ++_next;
            // first into the list, then look: of two that start together at least one sees the other
            var held = ReferenceEquals(this, Shared) ? AcrossProcesses.Enter(tool) : null;
            var elsewhere = Elsewhere();
            List<string> others = [.. _inFlight.Values.Select(c => c.Tool), .. elsewhere];
            if (others.Count > 0 && !(ReadOnly.Contains(tool) && others.All(ReadOnly.Contains)))
            {
                _lastOverlap = clock();
                _lastOverlapTools = [.. others.Append(tool).Distinct().Order()];
                if (elsewhere.Count > 0) AcrossProcesses.Record(_lastOverlap.Value, _lastOverlapTools);
            }
            var call = new Call(tool) { Held = held };
            _inFlight[id] = call;
            return new Leave(this, id, call);
        }
    }

    private sealed class Leave(ParallelCalls owner, long id, Call call) : IDisposable
    {
        internal Call Call => call;
        public void Dispose()
        {
            lock (owner._gate)
            {
                call.Held?.Dispose();
                call.Held = null;
                owner._inFlight.Remove(id);
            }
        }
    }

    /// <summary>
    /// A top-level call takes its place, waiting as long as the lock asks for it: a project change
    /// until it is alone, any other call until no project change runs. The answer's Refusal is set
    /// when that took longer than <paramref name="atMost"/>; then the call has no place and must not run.
    /// </summary>
    internal async Task<(IDisposable? Place, string? Refusal)> EnterAsync(string tool, bool changesProject,
                                                                         TimeSpan atMost, CancellationToken ct)
    {
        // a restart is the way OUT of a project change that hangs behind a dialog: it never waits
        if (NotCounted.Contains(tool) || (!changesProject && tool == "lvai_ensure_labview"))
            return (Enter(tool), null);
        var until = clock() + atMost;
        while (true)
        {
            string waitingFor;
            lock (_gate)
            {
                if (changesProject)
                {
                    if (TakeAlone(tool, null, out waitingFor) is { } alone)
                        return (new Both(Enter(tool), alone), null);
                }
                else if (_exclusive is { } change) waitingFor = change;
                else
                {
                    // the place first, then the look at the other processes: of a call and a
                    // project change that start together, at least one sees the other
                    var place = Enter(tool);
                    if (!ReferenceEquals(this, Shared) || !AcrossProcesses.ProjectChanging()) return (place, null);
                    place.Dispose();
                    waitingFor = "a project change in another process";
                }
            }
            if (clock() >= until)
                return (null, changesProject
                    ? $"it waited {atMost.TotalSeconds:0} s for the calls running on this LabVIEW to end, and " +
                      $"{waitingFor} still runs. Nothing is timed: call it again once that has finished."
                    : $"it waited {atMost.TotalSeconds:0} s for a project change to end, and {waitingFor} still " +
                      "runs. Call it again; if that change does not end, lvai_labview_state shows whether a " +
                      "dialog holds LabVIEW.");
            await Task.Delay(Poll, ct);
        }
    }

    /// <summary>The place taken by <see cref="EnterAsync"/> as the call this async flow belongs to.</summary>
    internal static void Adopt(IDisposable? place) =>
        Current.Value = place switch { Leave l => l.Call, Both { First: Leave l } => l.Call, _ => null };

    /// <summary>
    /// The lock for a project change a tool makes INSIDE its own call, held until the answer is
    /// disposed; null when the calls beside it did not end within <paramref name="atMost"/>
    /// (Refusal says which). A call that is a project change itself has the lock already.
    ///
    /// Two calls that both wait here do not wait for each other: a waiting call stands still
    /// (<see cref="Call.Parked"/>), so the other may change the project meanwhile.
    /// </summary>
    internal async Task<(IDisposable? Lock, string? Refusal)> AloneFromInsideAsync(TimeSpan atMost, CancellationToken ct)
    {
        var self = Current.Value;
        var until = clock() + atMost;
        try
        {
            while (true)
            {
                string waitingFor;
                lock (_gate)
                {
                    // whoever runs while a project change runs, IS that change: all others wait
                    if (_exclusive is not null && self?.Parked != true) return (Uncounted.Instance, null);
                    if (TakeAlone(self?.Tool ?? "a tool", self, out waitingFor) is { } alone) return (alone, null);
                    if (self is { Parked: false } && atMost > TimeSpan.Zero)
                    {
                        self.Parked = true;
                        self.Held?.Dispose();       // the other processes need not wait for it either
                        self.Held = null;
                    }
                }
                if (clock() >= until) return (null, $"{waitingFor} still runs on this LabVIEW.");
                await Task.Delay(Poll, ct);
            }
        }
        finally
        {
            lock (_gate)
                if (self is { Parked: true })
                {
                    self.Parked = false;
                    if (ReferenceEquals(this, Shared)) self.Held = AcrossProcesses.Enter(self.Tool);
                }
        }
    }

    /// <summary>The lock when nothing else runs, or null with what does. Under the gate.</summary>
    private IDisposable? TakeAlone(string tool, Call? self, out string waitingFor)
    {
        waitingFor = "";
        if (_exclusive is { } change) { waitingFor = change; return null; }
        // a caller that is no top-level call of ours (a test) has no place of its own to leave out
        var others = _inFlight.Values.Where(c => !c.Parked && !ReferenceEquals(c, self)).Select(c => c.Tool).ToList();
        IDisposable? turn = null;
        if (others.Count == 0 && ReferenceEquals(this, Shared) && AcrossProcesses.Enabled)
        {
            turn = AcrossProcesses.TryProjectTurn();
            if (turn is null) { waitingFor = "a project change in another process"; return null; }
            others.AddRange(Elsewhere());
        }
        if (others.Count > 0)
        {
            turn?.Dispose();
            waitingFor = string.Join(", ", others.Distinct().Order());
            return null;
        }
        _exclusive = tool;
        return new Alone(this, turn);
    }

    private sealed class Alone(ParallelCalls owner, IDisposable? turn) : IDisposable
    {
        private bool _done;
        public void Dispose()
        {
            lock (owner._gate)
            {
                if (_done) return;
                _done = true;
                owner._exclusive = null;
                turn?.Dispose();
            }
        }
    }

    private sealed class Both(IDisposable first, IDisposable second) : IDisposable
    {
        internal IDisposable First => first;
        public void Dispose() { first.Dispose(); second.Dispose(); }
    }

    /// <summary>
    /// Why a project change that CAN WAIT FOR LATER should: other calls run beside this one, or did
    /// within the last <see cref="Window"/>, so agents are at work. Null when none are. Only for work a
    /// later call does anyway (<see cref="DeferredSourceOnly"/>) - nobody waits for this answer, so a
    /// wrong guess costs nothing. Whatever must happen now takes <see cref="AloneFromInsideAsync"/>.
    ///
    /// WHY. On 2026-11-18, in the cold ATM build of five parallel agents, lvai_dqmh_place_handler closed
    /// the project for its source-only strip while the account agent regenerated one of the handler
    /// VIs: LabVIEW raised a modal dialog, and every lvai call of every agent stalled for a minute
    /// until the user pressed Discard.
    /// </summary>
    internal string? ReasonToDefer()
    {
        lock (_gate)
        {
            if (_exclusive is not null) return null;        // the caller is alone already
            var elsewhere = Elsewhere();
            Adopt();
            var others = _inFlight.Count - 1 + elsewhere.Count;
            if (others > 0)
                return $"{others} other tool call(s) are running on this server right now " +
                       $"({string.Join(", ", _inFlight.Values.Select(c => c.Tool).Concat(elsewhere).Distinct().Order())}), so several agents " +
                       "share this LabVIEW.";
            if (_lastOverlap is { } seen && clock() - seen < Window)
                return $"tool calls overlapped {(int)(clock() - seen).TotalSeconds} s ago " +
                       $"({string.Join(", ", _lastOverlapTools)}), so several agents share this LabVIEW.";
            return null;
        }
    }

    /// <summary>
    /// Whether this call runs ALONE: it opens or closes a PROJECT, or grafts THROUGH LabVIEW (the
    /// system clipboard, and the project closed and reopened for the event registration).
    /// </summary>
    internal static bool ChangesProject(string tool, IDictionary<string, JsonElement>? arguments) =>
        tool switch
        {
            "lvai_close_active_project" => true,
            // the file route touches no project; one it refuses takes the lock from inside
            "lvai_graft_diagram" => arguments is not null && arguments.TryGetValue("route", out var r)
                                    && r.ValueKind == JsonValueKind.String
                                    && string.Equals(r.GetString(), "labview", StringComparison.OrdinalIgnoreCase),
            "lvai_open_file" => arguments is not null
                                && arguments.TryGetValue("projectPath", out var p)
                                && p.ValueKind == JsonValueKind.String
                                && !string.IsNullOrWhiteSpace(p.GetString()),
            _ => false,
        };

    internal static string RefusalJson(string tool, string why) => Json.Error("projectChangeWhileParallel",
        $"{tool} was REFUSED and did nothing: {why} A project change runs alone, because every other call " +
        "depends on the project's state (a close SAVES LabVIEW's copy over the .lvproj). During a parallel " +
        "build projects are the ORCHESTRATOR's job: an agent reports what it needs opened and stops.",
        new { tool, docs = "docs/build-contract.md section 8" });
}
