using System.Text.Json;

namespace LabVIEWMcp.Infra;

/// <summary>
/// The guard against opening or closing a project while several agents work on one LabVIEW.
///
/// WHY. CLAUDE.md has the rule ("NO AGENT MAY OPEN OR CLOSE A PROJECT" while agents share one
/// LabVIEW), and on 2026-11-11 an agent broke it: four agents were building against one LabVIEW, one
/// of them called lvai_open_file on the project, and LabVIEW died inside that call - a Windows
/// fail-fast in the shell's file dialog, read from the WER dump (docs/labview-crash-signatures.md).
/// A rule an agent can ignore is now also a refusal.
///
/// HOW PARALLEL AGENTS ARE SEEN. Every subagent of a session talks to this one server process, so
/// every TOP-LEVEL tool call passes <see cref="DiagnosingTool"/>, which reports it here; calls a tool
/// makes from C# do not. One agent's calls run one after another, and calls of several agents
/// overlap. So an OVERLAP - a call starting while another is in flight - is the evidence. A plain
/// "was there a call recently" window would refuse a single agent opening its own project right after
/// its own generate; this one does not.
///
/// THE WINDOW: an overlap seen in the last <see cref="Window"/> still counts, because an agent spends
/// most of its time BETWEEN calls, thinking, where no in-flight count can see it. The remaining gap:
/// agents that started but have not overlapped yet.
///
/// On the command line every call is a process, and <see cref="Shared"/> sees the calls of the others
/// through <see cref="AcrossProcesses"/>: the same evidence, the same refusals.
/// </summary>
internal sealed class ParallelCalls(Func<DateTime> clock)
{
    /// <summary>The server's instance; tests build their own with a fake clock.</summary>
    internal static readonly ParallelCalls Shared = new(() => DateTime.UtcNow);

    internal static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

    private readonly object _gate = new();
    private readonly Dictionary<long, string> _inFlight = [];
    private long _next;
    private DateTime? _lastOverlap;
    private string[] _lastOverlapTools = [];

    /// <summary>
    /// Calls that change nothing in LabVIEW and run no VI in it - status reads and the knowledge
    /// tools. They neither count as an overlap nor see one: on 2026-11-12 (Branch_Retest) an agent's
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
    /// The answer of <see cref="Enter"/> for a call that is not counted - a repeat that only
    /// COLLECTS a late call of the same key (<see cref="LateCalls.IsPending"/>).
    /// </summary>
    internal static IDisposable NotEntered => Uncounted.Instance;

    /// <summary>
    /// Calls that READ LabVIEW (a helper VI may run) and write no file of the user's. They take part
    /// in the in-flight count, but an overlap made ONLY of such calls does not arm the window: on
    /// 2026-11-27 (DosingLine) the orchestrator ran lvai_exec_state beside lvai_coercion_dots after
    /// the last agent had finished, and its own project close was refused for 60 s. An overlap
    /// that includes any other call - a generate, a save - still arms it, and a read still running
    /// when a project change is asked for still refuses it.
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
            List<string> others = [.. _inFlight.Values, .. elsewhere];
            if (others.Count > 0 && !(ReadOnly.Contains(tool) && others.All(ReadOnly.Contains)))
            {
                _lastOverlap = clock();
                _lastOverlapTools = [.. others.Append(tool).Distinct().Order()];
                if (elsewhere.Count > 0) AcrossProcesses.Record(_lastOverlap.Value, _lastOverlapTools);
            }
            _inFlight[id] = tool;
            return new Leave(this, id, held);
        }
    }

    private sealed class Leave(ParallelCalls owner, long id, IDisposable? held) : IDisposable
    {
        public void Dispose()
        {
            held?.Dispose();
            lock (owner._gate) owner._inFlight.Remove(id);
        }
    }

    /// <summary>
    /// Null when a project may be opened or closed now; otherwise why not. Called by the guarded
    /// call AFTER its own <see cref="Enter"/>, so it does not count itself.
    /// </summary>
    internal string? ProjectChangeRefusal(string tool)
    {
        lock (_gate)
        {
            var others = _inFlight.Values.ToList();
            others.Remove(tool);
            others.AddRange(Elsewhere());
            Adopt();
            if (others.Count > 0)
                return $"{others.Count} other tool call(s) are running on this server right now " +
                       $"({string.Join(", ", others.Distinct().Order())}), so several agents share this " +
                       "LabVIEW.";
            if (_lastOverlap is { } seen && clock() - seen < Window)
            {
                var wait = (int)Math.Ceiling((Window - (clock() - seen)).TotalSeconds);
                return $"tool calls overlapped {(int)(clock() - seen).TotalSeconds} s ago " +
                       $"({string.Join(", ", _lastOverlapTools)}), so several agents share this LabVIEW. " +
                       $"With no further overlap the guard lifts in {wait} s.";
            }
            return null;
        }
    }

    /// <summary>
    /// <see cref="ProjectChangeRefusal"/> for a project change a tool makes INTERNALLY, from inside its
    /// own top-level call: that call is in flight itself and is not counted, whatever its name.
    ///
    /// WHY. The guard covered only lvai_open_file and lvai_close_active_project called directly, and
    /// tools that close the project for a pylabview edit went past it. On 2026-11-18, in the cold ATM
    /// build of five parallel agents, lvai_dqmh_place_handler closed the project for its source-only
    /// strip while the account agent regenerated one of the handler VIs: LabVIEW raised a modal
    /// dialog, every lvai call of every agent stalled for a minute (two client timeouts) until the
    /// user pressed Discard, and lvai_graft_diagram closed the project twice more in the same build.
    /// </summary>
    internal string? ProjectChangeRefusalFromInside()
    {
        lock (_gate)
        {
            var elsewhere = Elsewhere();
            Adopt();
            var others = _inFlight.Count - 1 + elsewhere.Count;
            if (others > 0)
                return $"{others} other tool call(s) are running on this server right now " +
                       $"({string.Join(", ", _inFlight.Values.Concat(elsewhere).Distinct().Order())}), so several agents " +
                       "share this LabVIEW.";
            if (_lastOverlap is { } seen && clock() - seen < Window)
            {
                var wait = (int)Math.Ceiling((Window - (clock() - seen)).TotalSeconds);
                return $"tool calls overlapped {(int)(clock() - seen).TotalSeconds} s ago " +
                       $"({string.Join(", ", _lastOverlapTools)}), so several agents share this LabVIEW. " +
                       $"With no further overlap the guard lifts in {wait} s.";
            }
            return null;
        }
    }

    /// <summary>Whether this call opens or closes a PROJECT - the two state changes the rule forbids.</summary>
    internal static bool ChangesProject(string tool, IDictionary<string, JsonElement>? arguments) =>
        tool switch
        {
            "lvai_close_active_project" => true,
            "lvai_open_file" => arguments is not null
                                && arguments.TryGetValue("projectPath", out var p)
                                && p.ValueKind == JsonValueKind.String
                                && !string.IsNullOrWhiteSpace(p.GetString()),
            _ => false,
        };

    internal static string RefusalJson(string tool, string why) => Json.Error("projectChangeWhileParallel",
        $"{tool} was REFUSED and did nothing: {why} Opening or closing a project changes state every " +
        "other agent depends on (a close SAVES LabVIEW's copy over the .lvproj), and on 2026-11-11 an " +
        "agent's project open during a parallel build crashed LabVIEW. Projects are the ORCHESTRATOR's " +
        "job, after the agents of a wave have finished: report what you need opened and stop.",
        new { tool, rule = "CLAUDE.md: NO AGENT MAY OPEN OR CLOSE A PROJECT while agents share one LabVIEW",
              docs = "docs/labview-crash-signatures.md" });
}
