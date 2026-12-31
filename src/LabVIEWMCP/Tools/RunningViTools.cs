// =============================================================================
// RunningViTools.cs - lvai_running_vi: start a VI and return, then read, set, press
// or signal its controls and stop it, over several calls - in LabVIEW's main instance.
// =============================================================================
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// A VI that keeps running between calls. Both field projects built a helper family for exactly
/// this (one: launch, signal and snapshot helpers driven over ActiveX; the other: a helper VI
/// per run to press, set and read a DQMH tester), because lvai_run_vi_and_read_values runs a VI and
/// ends it within ONE call: an application, a tester or a Run VI that is started once and then
/// operated could not be driven. And a helper run through NI's service runs in the add-on's
/// application instance, where a VI running in LabVIEW's main instance is not found (error 1004,
/// measured in one of them). So everything here goes over ActiveX, into the main instance.
/// </summary>
[McpServerToolType]
internal sealed class RunningViTools
{
    internal const string SignalHelperFileName = "lvai_signal_running.xml";
    /// <summary>
    /// Gives one control the key focus, for a LATCHED boolean: VI Server writes neither its Value nor
    /// Value (Signaling) (Error 1193), so it is pressed the way a person presses it - key focus, then
    /// a space bar posted to the panel window (<see cref="PanelKeys"/>), as
    /// lvai_run_vi_and_read_values does since 2026-11-21. NOTHING of the VI is changed. Until
    /// 2026-11-27 this tool switched the latches to switch actions in memory instead
    /// (`latchedAsSwitch`, taken from the JorgenSteen fork) and reverted the VI at stop: run with
    /// the VI's project open, LabVIEW went on serving the switched actions for that path, in
    /// silence (docs/running-vi.md).
    /// </summary>
    internal const string FocusHelperFileName = "lvai_focus_control.xml";

    internal static readonly string[] Actions = ["start", "read", "set", "press", "signal", "closebox", "stop", "steps"];

    [McpServerTool(Name = "lvai_running_vi", Destructive = true, OpenWorld = true,
                   Title = "Start a VI, drive it while it runs, stop it")]
    [Description("""
        Run: a VI that KEEPS RUNNING between calls, in LabVIEW's main instance over ActiveX (no NI
        service). MUTATING: the VI's side effects happen. One action per call - or a whole
        scenario with `steps` (prefer it: each call is a model turn):
        start - set valuesJson's controls, open the front panel (it keeps the VI in memory), run
        WITHOUT waiting, return. A broken VI is not run; one already running is left as it is; one that
        ended within 300 ms answers `endedAlready` and can still be read.
        read - the execution state and values (an enum as its item name); `controls` names them, one per line, else every
        control and indicator of the panel (read from the file).
        set - valuesJson's controls with SetControlValue: NO Value Change event fires.
        press - each boolean in `controls` written TRUE with Value (Signaling): its Value Change
        event fires. A LATCHED boolean, which VI Server cannot write (error 1193), is pressed as a
        person presses it: it gets the key focus and a space bar is posted to the panel window
        (`pressedByKey`) - the VI is not changed. That needs the panel OPEN (start opens it) and
        brings it to the front; when Windows does not let it there (a locked session, a dialog) no key is
        sent and the press FAILS. A button that is disabled does not react, as for a person. Only
        a TOP-LEVEL latched boolean: one inside a cluster is driven by signalling the whole cluster.
        signal - signalsJson, a JSON array of {"control":..,"value":..} in order, each written with
        Value (Signaling) (a boolean TRUE/1, a numeric its number, a ring an item name (its VALUE is written) or a whole number, an enum an item name or its number, a tab control a page label - other text is refused, a string its text, a cluster or
        array WHOLE as a bracket literal [false,true,false] or LabVIEW XML), signalGapMs between.
        closeBox - click the X of the running VI's panel, as a person does: a `Panel Close?` frame runs.
        `panelStayedOpen` says whether the window is still there. Never post WM_CLOSE yourself: it skips the event.
        stop - press `stopControl` if given, wait up to waitMs for the VI to end, then ABORT it if
        it still runs (abort: false to leave it) - Abort runs no cleanup - and close its panel.
        steps - stepsJson, a JSON array run in order in ONE call, each step one of
        {"start":{..values..}|{}}, {"set":{"control":"value"}}, {"press":"Start"|["A","B"]},
        {"signal":[{"control":..,"value":..}]}, {"closeBox":{}}, {"wait":ms}, {"read":["Status"],"expect":{"Status":"Running"}}
        (expect alone reads what it checks; a value is equality, numbers as numbers, text
        case-insensitive, or prefixed >= <= > < != ~contains), {"stop":"stop"|{}|{"stopControl":..,"waitMs":..,"abort":..}}.
        A failing step ends the run; a later stop step still runs when the VI is running.
        A read/expect name - and a steps `set` name - may be `Cluster.Element` (a field of a
        cluster; a set reads the cluster and writes it whole), or
        `Control@Disabled` / `@Blinking` / `@Visible` / `@Key Focus` (a panel control's - on a tab
        page too - or a `Cluster.Element`'s state: Disabled reads Enabled, Disabled or Disabled and Grayed Out; the
        others TRUE/FALSE).
        `expectations` counts passed/failed; ok is false on any failure. `atMs` is when a step was done in LabVIEW, from the
        scenario's start. No other call gets between the steps for 30 s, only brief ones into a `wait` they are sure to fit in (`letIn`);
        then waiting calls go first, and `queuedMs` says what a step waited for them (a failed read then says READ LATE: repeat it). A long scenario answers
        stillRunning: call again with the SAME arguments to collect it.
        For a VI that runs to its end, use lvai_run_vi_and_read_values.
        """)]
    public static async Task<string> RunningViAsync(
        [Description("Absolute path of the VI")] string viPath,
        [Description("start, read, set, press, signal, closeBox, stop or steps")] string action,
        [Description("start and set: {\"control\":\"value\",...}, values as text, converted to each control's type")]
        string? valuesJson = null,
        [Description("signal: a JSON array of {\"control\":..,\"value\":..}, fired in order")] string? signalsJson = null,
        [Description("press: the booleans to press; read: the controls/indicators to read - one per line")]
        string? controls = null,
        [Description("stop: a boolean to press first, so the VI ends through its own code")] string? stopControl = null,
        [Description("stop: how long to wait for the VI to end before aborting, in ms (default 5000)")]
        int waitMs = 5000,
        [Description("stop: abort the VI if it has not ended after waitMs (default true)")] bool abort = true,
        [Description("start: open the front panel (default true); stop: close it once the VI ended (default true)")]
        bool panel = true,
        [Description("press, signal and closeBox: wait after each one, in ms (default 200)")] int signalGapMs = 200,
        [Description("Local budget in seconds")] int timeoutSeconds = 60,
        [Description("steps: the scenario, a JSON array of steps (see the description)")] string? stepsJson = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(async () =>
        {
            var act = action?.Trim().ToLowerInvariant() ?? "";
            if (!Actions.Contains(act))
                return Json.Error("badArguments", $"action '{action}' is not one of start, read, set, press, signal, " +
                                                  "closeBox, stop, steps.");
            var full = Path.GetFullPath(viPath);
            if (!LlbPath.Exists(full))
                return Json.Error("viNotFound", $"No file at '{full}'.", new { viPath = full });
            if (LabViewCom.NotReady() is { } notReady)
                return Json.Error("labviewNotRunning", notReady, new { viPath = full });

            try
            {
                return act switch
                {
                    "start" => await StartAsync(full, valuesJson, panel, timeoutSeconds, ct),
                    "read" => await ReadAsync(full, controls, timeoutSeconds, ct),
                    "set" => await SetAsync(full, valuesJson, timeoutSeconds, ct),
                    "press" => await SignalAsync(full, act, [.. Lines(controls)
                        .Select(c => KeyValuePair.Create(c, "TRUE"))], signalGapMs, timeoutSeconds, ct),
                    "signal" => await SignalAsync(full, act, RunTools.ParseSignals(signalsJson),
                                                  signalGapMs, timeoutSeconds, ct),
                    "closebox" => await CloseBoxAsync(full, signalGapMs, timeoutSeconds, ct),
                    "steps" => await StepsAsync(full, RunningViSteps.Parse(stepsJson), stepsJson!, panel,
                                                signalGapMs, timeoutSeconds, ct),
                    _ => await StopAsync(full, stopControl, waitMs, abort, panel, signalGapMs, timeoutSeconds, ct),
                };
            }
            catch (ArgumentException bad)
            {
                return Json.Error("badArguments", bad.Message, new { viPath = full, action = act });
            }
            catch (LabViewCom.ComException e)
            {
                return Json.Error(e.Kind, e.Message, new { viPath = full, action = act });
            }
        });

    // ------------------------------------------------------------------ the actions

    private static async Task<string> StartAsync(string vi, string? valuesJson, bool openPanel,
                                                 int timeoutSeconds, CancellationToken ct)
    {
        var inputs = await TypedInputsAsync(vi, valuesJson, timeoutSeconds, ct);
        var start = await LabViewCom.StartAsync(vi, inputs, openPanel, timeoutSeconds, ct);
        var running = start.StateAfter is 2 or 3;
        var ended = EndedAtOnce(start);
        return Answer(vi, "start", start.StateAfter, (running || ended) && start.SetProblems.Count == 0, new JsonObject
        {
            [EndedAlready] = ended ? true : null,
            ["alreadyRunning"] = start.AlreadyRunning,
            ["panelOpen"] = start.PanelOpen,
            ["setProblems"] = Strings(start.SetProblems),
            ["note"] = start.StateBefore == 0 ? "The VI is broken (execState 0), so it was not run."
                : start.SetProblems.Count > 0 ? "An input did not take, so the VI was not started."
                : start.AlreadyRunning ? "The VI was already running; it was left as it is and its inputs were not set."
                : running ? "Running. Drive it with read, set, press or signal; end it with stop."
                : "THE VI RAN AND HAS ALREADY ENDED, within 300 ms: read answers what it ended with, and nothing can " +
                  "be pressed any more. If it should have kept running, its loop stopped at once.",
        });
    }

    internal const string EndedAlready = "endedAlready";

    /// <summary>
    /// The VI was run and was idle again at the look after 300 ms: started, not failed. Until 2026-12-26 that
    /// was `ok: false`, and a scenario of start and read stopped at its first step.
    /// </summary>
    internal static bool EndedAtOnce(LabViewCom.StartResult start) =>
        !start.AlreadyRunning && start.SetProblems.Count == 0 && start.StateBefore == 1 && start.StateAfter == 1;

    private static async Task<string> ReadAsync(string vi, string? controls, int timeoutSeconds, CancellationToken ct)
    {
        var all = Lines(controls).ToList();
        // `Control@Property`: a state property of a panel control (top-level or on a tab page),
        // read by a composed helper
        var props = all.Where(n => n.IndexOf('@') is > 0 and var at && at < n.Length - 1).ToList();
        var names = all.Except(props).ToList();
        if (props.Count > 0 && names.Count == 0)
            return await ReadPropertiesAsync(vi, props, timeoutSeconds, ct, null, null);
        if (names.Count == 0)
        {
            if (AixmlComposer.Locate(out var missing) is not { } setup)
                return Json.Error("backendNotAvailable", missing + " Name the controls to read in `controls`.");
            var (panel, problem) = await AixmlComposer.ReadPanelAsync(setup, vi, timeoutSeconds, ct);
            if (panel is null)
                return Json.Error("panelNotRead", "The panel could not be listed from the file (" + problem +
                                                  "); name the controls to read in `controls`.", new { viPath = vi });
            names = [.. panel.Select(p => p.Name).Distinct()];
        }
        var (state, values) = await LabViewCom.ReadRunningAsync(vi, names, timeoutSeconds, ct);
        // an ENUM crosses ActiveX as its index: answered by item name since 2026-12-08, as
        // lvai_run_vi_and_read_values does (the issue #186 demo's `Direction shown` read "1")
        var enumTypes = await EnumTypesAsync(vi, timeoutSeconds, ct);
        var read = new JsonObject();
        var problems = new JsonObject();
        foreach (var value in values)
        {
            if (value.Problem is { } p)
                // LabVIEW's own text for a name that is no top-level control, with %p unfilled
                problems[value.Name] = p.Contains("%p", StringComparison.Ordinal)
                    ? "not a control or indicator on the panel - a cluster's element is read as " +
                      "Cluster.Element in a steps read (LabVIEW: " + p.Trim() + ")"
                    : p;
            else read[value.Name] = enumTypes.TryGetValue(value.Name, out var enumType)
                                    && ComValues.EnumItemName(enumType, value.Value) is { } item
                ? item : value.Value;
        }
        if (props.Count > 0)
            return await ReadPropertiesAsync(vi, props, timeoutSeconds, ct, read, problems, state);
        return Answer(vi, "read", state, problems.Count == 0, new JsonObject
        {
            ["values"] = read,
            ["problems"] = problems.Count == 0 ? null : problems,
            ["note"] = state is 2 or 3 ? "Read while the VI runs: a snapshot."
                : "The VI is not running; these are its panel's values - or, when it had left memory (a stop that " +
                  "closed its panel), the values saved in the file.",
        });
    }

    /// <summary>
    /// The panel's ENUM types by label, read from the file (PanelCache makes a repeat free); empty
    /// when the reader is not there - a read then answers indices, as before.
    /// </summary>
    private static async Task<Dictionary<string, string>> EnumTypesAsync(string vi, int timeoutSeconds, CancellationToken ct)
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return [];
        var (panel, _) = await AixmlComposer.ReadPanelAsync(setup, vi, timeoutSeconds, ct);
        return panel is null ? []
            : panel.Where(p => ComValues.EnumItemName(p.Type, "0") is not null)
                   .GroupBy(p => p.Name).ToDictionary(g => g.Key, g => g.First().Type, StringComparer.Ordinal);
    }

    internal const string PropsHelperFileName = "lvai_control_props.xml";

    /// <summary>
    /// The `Control@Property` reads (Disabled, Blinking, Visible, Key Focus of a panel control,
    /// top-level or on a tab control's page at any depth since 2026-12-11, issue #208),
    /// added to the values already read. One helper run lists every control's four properties.
    /// </summary>
    private static async Task<string> ReadPropertiesAsync(string vi, List<string> props, int timeoutSeconds,
        CancellationToken ct, JsonObject? read, JsonObject? problems, int? state = null)
    {
        read ??= new JsonObject();
        problems ??= new JsonObject();
        var (helper, problem) = await ComposedHelpers.EnsureAsync(PropsHelperFileName, timeoutSeconds, ct);
        if (helper is null)
            return Json.Error("helperNotComposed", $"The {PropsHelperFileName} helper could not be composed: {problem}",
                              new { viPath = vi });
        var (table, errorXml) = await LabViewCom.ReadPropertiesAsync(vi, helper, timeoutSeconds, ct);
        foreach (var name in props)
        {
            var at = name.LastIndexOf('@');
            var (control, property) = (name[..at], name[(at + 1)..]);
            if (!LabViewCom.PropertyColumns.Contains(property, StringComparer.OrdinalIgnoreCase))
                problems[name] = $"'{property}' is not readable here - one of {string.Join(", ", LabViewCom.PropertyColumns)}.";
            else if (!table.TryGetValue(control, out var row))
                problems[name] = table.Count == 0
                    ? "the helper listed no control (error: " + (ErrorCode(errorXml)?.ToString() ?? "none") + ")"
                    : $"no control labelled '{control}' - a control on the panel or on a tab control's page, " +
                      "or Cluster.Element one level down";
            else read[name] = row[property];
        }
        state ??= (await LabViewCom.ReadRunningAsync(vi, [], timeoutSeconds, ct)).State;
        return Answer(vi, "read", state.Value, problems.Count == 0, new JsonObject
        {
            ["values"] = read,
            ["problems"] = problems.Count == 0 ? null : problems,
            ["note"] = "Control@Property reads Disabled (Enabled, Disabled, Disabled and Grayed Out), Blinking, " +
                       "Visible or Key Focus (TRUE/FALSE) of a panel control (on a tab page too) or a Cluster.Element, " +
                       "as the VI is now.",
        });
    }

    private static async Task<string> SetAsync(string vi, string? valuesJson, int timeoutSeconds, CancellationToken ct)
    {
        var inputs = await TypedInputsAsync(vi, valuesJson, timeoutSeconds, ct);
        if (inputs.Count == 0) throw new ArgumentException("set needs valuesJson: {\"control\":\"value\",...}.");
        var (state, problems) = await LabViewCom.SetRunningAsync(vi, inputs, timeoutSeconds, ct);
        return Answer(vi, "set", state, problems.Count == 0, new JsonObject
        {
            ["set"] = Strings([.. inputs.Select(i => i.Name)]),
            ["setProblems"] = Strings(problems),
            ["note"] = "Set with SetControlValue, which fires no Value Change event: an event structure does not " +
                       "see it. Use press or signal to fire the event.",
        });
    }

    private static async Task<string> SignalAsync(string vi, string act, IReadOnlyList<KeyValuePair<string, string>> signals,
                                                  int gapMs, int timeoutSeconds, CancellationToken ct)
    {
        if (signals.Count == 0)
            throw new ArgumentException(act == "press"
                ? "press needs `controls`: the booleans to press, one per line."
                : "signal needs signalsJson: [{\"control\":..,\"value\":..}].");
        // a bracket literal for a cluster or array control becomes LabVIEW's XML, as `set` takes it -
        // the panel is read from the file only when a value is one (RunTools.SignalLiterals)
        var asWritten = signals.Select(s => s.Value).ToList();
        if (signals.Any(s => RunTools.IsBracketLiteral(s.Value)))
        {
            if (AixmlComposer.Locate(out var missing) is not { } setup)
                return Json.Error("backendNotAvailable", missing, new { viPath = vi });
            var (panel, readProblem) = await AixmlComposer.ReadPanelAsync(setup, vi, timeoutSeconds, ct);
            if (panel is null)
                return Json.Error("panelNotRead", "A bracket-literal value needs the control's type, and the " +
                                  "panel could not be read from the file: " + readProblem, new { viPath = vi });
            if (RunTools.SignalLiterals(signals, panel, out var literalProblem) is not { } typed)
                return Json.Error("signalNotConvertible", literalProblem!, new { viPath = vi });
            signals = typed;
        }
        var (stateBefore, _) = await LabViewCom.ReadRunningAsync(vi, [], timeoutSeconds, ct);
        var (helper, problem) = await ComposedHelpers.EnsureAsync(SignalHelperFileName, timeoutSeconds, ct);
        if (helper is null)
            return Json.Error("helperNotComposed", $"The {SignalHelperFileName} helper could not be composed: {problem}",
                              new { viPath = vi });
        // ONE HELPER RUN PER SIGNAL, so the answer can say which write took. The helper chains its
        // error, so after a refused write nothing more is written - but its error names no control,
        // and `signalled` used to list every REQUESTED write: measured 2026-11-13, a press on a
        // latched OK answered 1193 with `signalled: ["OK = TRUE"]`. The gap is still waited after
        // each write, inside the helper, as before.
        var gap = Math.Clamp(gapMs, 0, 60_000).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var written = new List<string>();
        var byKey = new List<string>();
        bool? panelInFront = null;
        int? code = 0;
        string? failed = null, errorXml = null, keyProblem = null;
        foreach (var ((name, value), shown) in signals.Zip(asWritten))
        {
            var outputs = await LabViewCom.RunHelperAsync(helper, new Dictionary<string, string>
            {
                ["VI Path"] = vi,
                ["Signal Names"] = name,
                ["Signal Values"] = value,
                ["signal gap ms"] = gap,
            }, ["error xml"], timeoutSeconds, ct);
            code = ErrorCode(outputs.GetValueOrDefault("error xml"));
            // A LATCH, asked to become TRUE: pressed by key (see FocusHelperFileName)
            if (code == 1193 && IsTrue(value))
            {
                var (keyCode, inFront, problemHere) = await PressByKeyAsync(vi, name, gapMs, timeoutSeconds, ct);
                panelInFront = (panelInFront ?? true) && inFront;
                if (keyCode == 0 && problemHere is null)
                {
                    code = 0;
                    written.Add($"{name} = {shown}");
                    byKey.Add(name);
                    continue;
                }
                keyProblem = problemHere ?? $"giving '{name}' the key focus answered error {keyCode}";
            }
            if (code != 0)
            {
                failed = $"{name} = {shown}";
                errorXml = outputs.GetValueOrDefault("error xml");
                break;
            }
            written.Add($"{name} = {shown}");
        }
        var notSent = signals.Zip(asWritten).Skip(written.Count + 1).Select(p => $"{p.First.Key} = {p.Second}").ToList();
        var (state, _) = await LabViewCom.ReadRunningAsync(vi, [], timeoutSeconds, ct);
        var wasRunning = stateBefore is 2 or 3;
        var reason = RunTools.HelperErrorReason(errorXml);
        return Answer(vi, act, state, code == 0, new JsonObject
        {
            ["signalled"] = Strings(written),
            ["pressedByKey"] = byKey.Count == 0 ? null : Strings(byKey),
            ["panelInFront"] = byKey.Count == 0 && keyProblem is null ? null : panelInFront,
            ["failed"] = failed,
            ["notSent"] = failed is null ? null : Strings(notSent),
            ["errorCode"] = code,
            ["wasRunning"] = wasRunning,
            ["note"] = code switch
            {
                0 => (byKey.Count == 0 ? "Written with Value (Signaling): each control's Value Change event fired."
                        : "`pressedByKey` are LATCHED booleans: each got the key focus and a space bar on the " +
                          "panel window, as a person presses it - the VI is not changed. A press is not " +
                          "confirmed by the tool: check what it should have caused with an expectation. A " +
                          "disabled button does not react.") +
                     (!wasRunning ? " The VI was not running, so nothing handled them."
                      : state is 2 or 3 ? "" : " The VI ENDED after it - it handled the write."),
                1193 => "Error 1193: `failed` is a LATCHED boolean, which VI Server cannot write. " +
                        (keyProblem is null
                            ? "Only TRUE can be pressed (by key); another value has no route."
                            : "It was to be pressed by key, and that did not work: " + keyProblem + ".") +
                        " `signalled` took; `notSent` was not written.",
                null => "The helper's error could not be read; see its answer. `signalled` took.",
                // a ring, enum or tab control given text that is no item and no whole number (issue #263)
                1 when reason is not null && reason.Contains("neither an item", StringComparison.Ordinal) =>
                    $"`failed` was REFUSED: {reason}. Nothing was written to it. `signalled` took; `notSent` was not written.",
                _ => $"The helper answered error {code} on `failed`: a name that is not a control on the panel " +
                     "(top-level or on a tab control's page; a cluster's element is signalled through its whole " +
                     "cluster), or a value that does not convert to its type. `signalled` took; `notSent` was not written." +
                     (code == 1103
                         ? " A CLUSTER or ARRAY is written WHOLE - a bracket literal ([false,true,false]) or LabVIEW's " +
                           "XML; one button of a cluster is pressed by signalling the whole cluster."
                         : ""),
            },
            ["helperError"] = errorXml,
        });
    }

    /// <summary>Whether a signal value asks for TRUE, as the signal helper reads a boolean's.</summary>
    internal static bool IsTrue(string value) =>
        value.Trim() is var v && (v.Equals("TRUE", StringComparison.OrdinalIgnoreCase) || v == "1");

    /// <summary>
    /// Press one latched boolean of the running VI. The helper gives the control the key focus and
    /// answers the panel's WINDOW HANDLE: a VI whose panel is open in its project as well has two
    /// windows of one title while it runs (2026-12-17). When that window is not in front it is
    /// brought there and the helper runs again, because activating a panel resets its key focus
    /// (measured 2026-11-21, PanelKeys). Then a space bar is
    /// posted to the panel window, and the gap is waited so the VI handles it. Answers the
    /// helper's error code, whether the panel was in front, and what went wrong outside the
    /// helper (no panel window to post to, or it did not come to the front), if anything.
    /// </summary>
    private static async Task<(int? Code, bool InFront, string? Problem)> PressByKeyAsync(
        string vi, string name, int gapMs, int timeoutSeconds, CancellationToken ct)
    {
        var (helper, problem) = await ComposedHelpers.EnsureAsync(FocusHelperFileName, timeoutSeconds, ct);
        if (helper is null)
            return (null, false, $"the {FocusHelperFileName} helper could not be composed: {problem}");
        var (code, window) = await FocusAsync();
        var inFront = window is { } known && PanelKeys.IsInFront(known);
        if (code != 0) return (code, inFront, null);
        // without the handle two windows of one title cannot be told apart: say so, press neither
        if (window is null && OperatingSystem.IsWindows()
            && PanelKeys.PanelWindows(Path.GetFileName(vi), mainInstanceOnly: true).Count > 1)
            return (0, false, $"'{name}' has the key focus, but the VI has more than one panel window open and the " +
                              "running one's handle could not be read, so no key was posted - close the panel " +
                              "that is open through the project");
        if (!inFront)
        {
            _ = window is { } mine ? PanelKeys.BringToFront([mine])
                                   : PanelKeys.BringToFront(vi, mainInstanceOnly: true);
            (code, _) = await FocusAsync();
            if (code != 0) return (code, false, null);
        }
        async Task<(int? Code, nint? Window)> FocusAsync()
        {
            var outputs = await LabViewCom.RunHelperAsync(helper, new Dictionary<string, string>
            {
                ["VI Path"] = vi,
                ["Control Name"] = name,
            }, ["error xml", "os window"], timeoutSeconds, ct);
            return (ErrorCode(outputs.GetValueOrDefault("error xml")), PanelKeys.Known(outputs.GetValueOrDefault("os window")));
        }
        IReadOnlyList<nint> targets = window is { } panel ? [panel]
            : OperatingSystem.IsWindows() ? PanelKeys.PanelWindows(Path.GetFileName(vi), mainInstanceOnly: true) : [];
        if (targets.Count == 0)
            return (0, false, $"'{name}' has the key focus, but the VI's front panel window was not found " +
                              "to post the key to - start the VI with its panel open (panel: true). A panel titled " +
                              "'... on <project>.lvproj' is the project's own copy of the VI, not the running one");
        // asked again at the press itself: the helper ran in between
        if (!PanelKeys.PressInFront(targets))
            return (0, false, NotInFrontProblem(name, PanelKeys.FrontProcessName()));
        await Task.Delay(Math.Clamp(gapMs, 0, 60_000), ct);
        return (0, true, null);
    }

    /// <summary>Why a press sent no key: the panel is not the window in front, and what is.</summary>
    internal static string NotInFrontProblem(string name, string? frontProcess) =>
        $"the VI's front panel did not come to the front, so NO KEY was sent to '{name}'" +
        (frontProcess is null ? "" : $" (in front is a window of {frontProcess})") +
        (frontProcess is null or "LockApp" or "LogonUI"
            ? " - the Windows session is probably LOCKED: unlock it and press again"
            : " - a dialog or another program holds the front: clear it and press again");

    /// <summary>
    /// Click the close box of the running VI's panel. The window comes from VI Server (the focus helper
    /// answers it; its empty control name focuses nothing), because a VI open in its project as well has
    /// two windows of one title. Without that handle a single matching window is taken, never two.
    /// </summary>
    private static async Task<string> CloseBoxAsync(string vi, int gapMs, int timeoutSeconds, CancellationToken ct)
    {
        var (before, _) = await LabViewCom.ReadRunningAsync(vi, [], timeoutSeconds, ct);
        if (before is not (2 or 3))
            return Answer(vi, "closeBox", before, false, new JsonObject
            {
                ["note"] = "The VI is not running, so no event structure would see the close box; nothing was sent.",
            });
        var (helper, problem) = await ComposedHelpers.EnsureAsync(FocusHelperFileName, timeoutSeconds, ct);
        if (helper is null)
            return Json.Error("helperNotComposed", $"The {FocusHelperFileName} helper could not be composed: {problem}",
                              new { viPath = vi });
        var outputs = await LabViewCom.RunHelperAsync(helper, new Dictionary<string, string>
        {
            ["VI Path"] = vi,
            ["Control Name"] = "",
        }, ["os window"], timeoutSeconds, ct);
        var window = PanelKeys.Known(outputs.GetValueOrDefault("os window"));
        if (window is null && OperatingSystem.IsWindows()
            && PanelKeys.PanelWindows(Path.GetFileName(vi), mainInstanceOnly: true) is [var only])
            window = only;
        if (window is not { } panel || !PanelKeys.ClickCloseBox(panel))
            return Answer(vi, "closeBox", before, false, new JsonObject
            {
                ["note"] = "The running VI's front panel window was not found, so nothing was sent - start the VI " +
                           "with its panel open (panel: true).",
            });
        await Task.Delay(Math.Clamp(gapMs, 0, 60_000), ct);
        var (open, enabled) = PanelKeys.WindowState(panel);
        if (open && !enabled)
            // a modal dialog holds LabVIEW: a further scripted call would only wait for it
            return Answer(vi, "closeBox", before, false, new JsonObject
            {
                ["panelStayedOpen"] = true,
                ["modalDialog"] = true,
                ["note"] = "The close box was clicked and a MODAL DIALOG is open over the panel - the VI's own, or " +
                           "LabVIEW asking to save changes. It stops every scripted call until it is answered. " +
                           "`execState` is the one before the click.",
            });
        var (state, _) = await LabViewCom.ReadRunningAsync(vi, [], timeoutSeconds, ct);
        var runs = state is 2 or 3;
        return Answer(vi, "closeBox", state, true, new JsonObject
        {
            ["panelStayedOpen"] = open,
            ["note"] = (open ? "The panel is still open: the VI discarded the close (`Panel Close?` with Discard? TRUE)"
                             : "The panel closed: no frame discarded it") +
                       (runs ? ", and the VI still runs." : ", and the VI has ended."),
        });
    }

    private static async Task<string> StopAsync(string vi, string? stopControl, int waitMs, bool abort, bool closePanel,
                                                int gapMs, int timeoutSeconds, CancellationToken ct)
    {
        var (stateBefore, _) = await LabViewCom.ReadRunningAsync(vi, [], timeoutSeconds, ct);
        JsonNode? pressed = null;
        if (stopControl is { Length: > 0 } && stateBefore is 2 or 3)
            pressed = JsonNode.Parse(await SignalAsync(vi, "press", [KeyValuePair.Create(stopControl, "TRUE")],
                                                       gapMs, timeoutSeconds, ct));
        var stop = await LabViewCom.StopAsync(vi, Math.Clamp(waitMs, 0, Math.Max(0, timeoutSeconds * 1000 - 5000)),
                                              abort, closePanel, timeoutSeconds, ct);
        var ended = stop.StateAfter is not (2 or 3);
        var wasRunning = stateBefore is 2 or 3;
        return Answer(vi, "stop", stop.StateAfter, ended, new JsonObject
        {
            ["wasRunning"] = wasRunning,
            ["pressedStop"] = pressed,
            ["aborted"] = stop.Aborted,
            ["waitedMs"] = stop.WaitedMs,
            ["panelClosed"] = stop.PanelClosed,
            ["note"] = (!wasRunning ? "The VI was not running."
                : stop.Aborted ? "The VI did not end within waitMs and was ABORTED: no cleanup it may hold ran."
                : ended ? (pressed is null ? "The VI ended on its own."
                           : pressed["ok"]?.GetValue<bool>() == true ? $"The VI ended after '{stopControl}' was pressed."
                           : $"The VI ended, but the press of '{stopControl}' FAILED - see `pressedStop`.")
                : "The VI still runs (abort was false).") +
                (stop.Aborted && pressed is not null && pressed["ok"]?.GetValue<bool>() != true
                    ? $" The press of '{stopControl}' FAILED - see `pressedStop`." : "") +
                (stop.PanelClosed ? " Its panel was closed, which lets an idle VI leave memory: a later read shows " +
                                    "the values saved in the file, not the ones it ended with." : ""),
        });
    }

    private static readonly TimeSpan StepsAnswerWithin = TimeSpan.FromSeconds(Rpc.MaxToolWaitSeconds - 5);

    /// <summary>
    /// Run a parsed scenario through the single actions' own code, as a resumable job: a scenario
    /// with waits outlives one answer window, and the caller collects it by calling again.
    /// </summary>
    private static Task<string> StepsAsync(string vi, List<RunningViSteps.Step> steps, string stepsJson, bool panel,
                                           int gapMs, int timeoutSeconds, CancellationToken ct) =>
        ResumableCall.RunAsync("lvai_running_vi", $"{vi}|{stepsJson.Trim()}", StepsAnswerWithin,
            () => RunStepsAsync(vi, steps, panel, gapMs, timeoutSeconds),
            "Call lvai_running_vi again with the SAME arguments to collect the scenario's answer; it attaches " +
            "to this run and never starts a second one.", ct,
            label: $"lvai_running_vi steps on {Path.GetFileName(vi)}");

    /// <summary>
    /// How long a scenario keeps LabVIEW to itself at a stretch. Between two steps another agent's call used to
    /// take its turn: in ATM run cold-12 a press waited 13 s and 22 s, the ATM's 10 s inactivity time ended the
    /// session, and two drives of a right VI failed. Every scenario of the four builds before lasted 4 to 30 s by
    /// itself. The others wait as long, so it stays below the shortest budget a tool has (45 s). A longer scenario
    /// lets the waiting ones in and takes a new turn; what that cost stands in the step's `queuedMs`.
    /// </summary>
    internal const int MaxTurnMs = 30_000;

    /// <summary>A test's <see cref="MaxTurnMs"/>.</summary>
    internal static readonly AsyncLocal<int?> TurnMs = new();

    /// <summary>Whether a step can begin in a turn held for <paramref name="heldMs"/>: a wait only when it ends in it.</summary>
    internal static bool FitsTurn(long heldMs, RunningViSteps.Step step, int turnMs) =>
        heldMs + (step.Kind == "wait" ? step.WaitMs : 0) < turnMs;

    /// <summary>What the steps read or compose from FILES, done before LabVIEW is held: nobody waits for that. A
    /// failure is the step's own to report.</summary>
    private static async Task PrepareAsync(List<RunningViSteps.Step> steps, Func<Task> readPanel, int timeoutSeconds, CancellationToken ct)
    {
        if (steps.Any(s => s.Kind is "read" or "signal" || s.Values is { Count: > 0 })) await readPanel();
        var writes = steps.Any(s => s.Kind is "press" or "signal" || s.StopControl is { Length: > 0 });
        if (writes) await ComposedHelpers.EnsureAsync(SignalHelperFileName, timeoutSeconds, ct);
        if (writes || steps.Any(s => s.Kind == "closeBox")) await ComposedHelpers.EnsureAsync(FocusHelperFileName, timeoutSeconds, ct);
        if (steps.Any(s => s.Kind == "read" && s.Controls!.Any(c => c.Contains('@'))))
            await ComposedHelpers.EnsureAsync(PropsHelperFileName, timeoutSeconds, ct);
    }

    internal static async Task<string> RunStepsAsync(string vi, List<RunningViSteps.Step> steps, bool panel,
                                                     int gapMs, int timeoutSeconds)
    {
        var ct = CancellationToken.None;   // the job outlives the call that started it
        long begun = 0;
        var results = new JsonArray();
        int passed = 0, failed = 0, state = -1;
        string? firstFailure = null;
        List<AixmlComposer.PanelItem>? panelItems = null;
        async Task<List<AixmlComposer.PanelItem>?> Panel()
        {
            if (panelItems is null && AixmlComposer.Locate(out _) is { } setup)
                panelItems = (await AixmlComposer.ReadPanelAsync(setup, vi, timeoutSeconds, ct)).Items;
            return panelItems;
        }
        async Task<JsonObject> Run(RunningViSteps.Step step, long queuedMs = 0)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var timing = new LabViewCom.Timing();
            LabViewCom.Timed.Value = timing;
            var r = await RunStepAsync(vi, step, panel, gapMs, timeoutSeconds, Panel, ct);
            LabViewCom.Timed.Value = null;
            r["ms"] = clock.ElapsedMilliseconds;
            // when it was done IN LabVIEW, on the scenario's clock: a value belongs to that moment
            if (timing.DoneAt != 0) r["atMs"] = (long)System.Diagnostics.Stopwatch.GetElapsedTime(begun, timing.DoneAt).TotalMilliseconds;
            if (queuedMs + timing.QueuedMs is var queued and >= LateReadMs) r["queuedMs"] = queued;
            return r;
        }
        await PrepareAsync(steps, Panel, timeoutSeconds, ct);
        var turnMs = TurnMs.Value ?? MaxTurnMs;
        LabViewCom.Turn? turn = null;
        long owed = 0;
        try
        {
            for (var i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                if (turn is not null && !FitsTurn(turn.HeldMs, step, turnMs))
                {
                    turn.Dispose();
                    turn = null;
                }
                JsonObject? notFree = null;
                var queued = owed;
                owed = 0;
                if (turn is null && step.Kind != "wait")
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        turn = await LabViewCom.TakeTurnAsync(timeoutSeconds, ct);
                        turn.Enter();
                    }
                    catch (LabViewCom.ComException e)
                    {
                        notFree = new JsonObject
                        {
                            ["step"] = step.Index, ["action"] = step.Kind, ["ok"] = false, ["errorKind"] = e.Kind,
                            ["error"] = e.Message + " The step was not done.",
                        };
                    }
                    queued += clock.ElapsedMilliseconds;
                }
                if (begun == 0) begun = System.Diagnostics.Stopwatch.GetTimestamp();     // the scenario's clock: from its first step
                JsonObject result;
                if (turn is not null && step.Kind == "wait")
                {
                    // LabVIEW stays this scenario's, and what is sure to be done before the wait is over goes in
                    var (letIn, over) = await turn.LendAsync(step.WaitMs, timeoutSeconds * 1000, ct);
                    result = new JsonObject { ["step"] = step.Index, ["action"] = "wait", ["ok"] = true, ["waitedMs"] = step.WaitMs + over };
                    if (letIn > 0) result["letIn"] = letIn;
                    owed = queued + over;       // the next step begins that much later
                }
                else result = notFree ?? await Run(step, queued);
                state = result["execState"]?.GetValue<int>() ?? state;
                var ok = result["ok"]?.GetValue<bool>() ?? false;
                if (ok && result[EndedAlready] is not null && RunningViSteps.NeedsItRunning(steps.Skip(i + 1)) is { } driven)
                {
                    ok = false;
                    result["ok"] = false;
                    result["note"] = $"The VI ran and had already ended within 300 ms, so step {driven.Index} ({driven.Kind}) " +
                                     "has nothing to drive: its loop stopped at once, or it is no VI that keeps running.";
                }
                if (step.Kind == "read" && step.Expect is { Count: > 0 } expect)
                {
                    var values = result["values"] as JsonObject;
                    var checks = new JsonObject();
                    foreach (var (name, wanted) in expect)
                    {
                        var actual = values?[name]?.GetValue<string>();
                        var meets = actual is not null && RunningViSteps.Meets(actual, wanted);
                        if (meets) passed++; else failed++;
                        checks[name] = meets ? "pass" : $"FAIL: expected {wanted}, read {actual ?? "(no value)"}";
                        if (!meets) firstFailure ??= $"step {step.Index}: {name} expected {wanted}, read {actual ?? "(no value)"}" + Late(result);
                    }
                    result["expect"] = checks;
                }
                results.Add(result);
                if (ok) continue;

                firstFailure ??= $"step {step.Index} ({step.Kind}): " + (result["error"] ?? result["problems"] ?? result["note"])?.ToString();
                // a failed action ends the scenario; the last stop step still runs, so a VI is not left running
                var cleanup = steps.Skip(i + 1).LastOrDefault(s => s.Kind == "stop");
                for (var j = i + 1; j < steps.Count; j++)
                    if (steps[j] != cleanup || state is not (2 or 3))
                        results.Add(new JsonObject { ["step"] = steps[j].Index, ["action"] = steps[j].Kind, ["skipped"] = true });
                if (cleanup is not null && state is 2 or 3)
                {
                    // the step's call still hangs in LabVIEW, behind a dialog: inside the turn the stop would give up
                    // at once, outside it waits for that call to end
                    if (result["errorKind"]?.GetValue<string>() == "comCallTimedOut") turn?.Dispose();
                    var stop = await Run(cleanup);
                    stop["cleanup"] = true;
                    results.Add(stop);
                    state = stop["execState"]?.GetValue<int>() ?? state;
                }
                break;
            }
        }
        finally { turn?.Dispose(); }
        var allOk = firstFailure is null;
        return Answer(vi, "steps", state, allOk, new JsonObject
        {
            ["expectations"] = new JsonObject { ["passed"] = passed, ["failed"] = failed },
            ["firstFailure"] = firstFailure,
            ["steps"] = results,
            ["note"] = allOk ? "Every step ran and every expectation held."
                : "See firstFailure. A failed action ends the scenario (a later stop step still runs); a failed " +
                  "expectation is recorded and the scenario goes on.",
        });
    }

    /// <summary>What a step waited for other calls' LabVIEW work before it is worth a word.</summary>
    internal const int LateReadMs = 500;

    /// <summary>Said behind a failed expectation whose read had to queue: the VI may simply have moved on.</summary>
    internal static string Late(JsonObject step) => step["queuedMs"] is { } queued
        ? $" - READ LATE: it waited {queued} ms for other calls and read the VI at {step["atMs"]} ms of the scenario, " +
          "so with a timeout in the VI this proves nothing. A scenario has LabVIEW to itself for 30 s at a time: repeat " +
          "it, split where nothing in the VI runs out."
        : "";

    /// <summary>
    /// A steps `set` of `Cluster.Element`: the cluster is read as it is now, the field replaced, and
    /// the whole cluster set (fields of one cluster in one write). Other names pass through.
    /// </summary>
    private static async Task<IReadOnlyDictionary<string, string>?> ClusterElementsAsWholeAsync(
        string vi, IReadOnlyDictionary<string, string>? values,
        Func<Task<List<AixmlComposer.PanelItem>?>> panelItems, int timeoutSeconds, CancellationToken ct)
    {
        if (values is null || !values.Keys.Any(k => k.Contains('.'))) return values;
        var items = await panelItems();
        if (items is null) return values;
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var fields = new Dictionary<string, List<(int Index, string Value)>>(StringComparer.Ordinal);
        foreach (var (name, value) in values)
        {
            var cut = name.IndexOf('.');
            if (cut > 0 && items.All(p => p.Name != name)
                && items.FirstOrDefault(p => p.Name == name[..cut]) is { } cluster
                && RunningViSteps.ClusterFields(cluster.Type) is { } names
                && names.IndexOf(name[(cut + 1)..]) is var index and >= 0)
            {
                if (!fields.TryGetValue(cluster.Name, out var list)) fields[cluster.Name] = list = [];
                list.Add((index, value));
            }
            else result[name] = value;
        }
        if (fields.Count == 0) return values;
        var (_, now) = await LabViewCom.ReadRunningAsync(vi, [.. fields.Keys], timeoutSeconds, ct);
        foreach (var (cluster, list) in fields)
        {
            var whole = now.FirstOrDefault(r => r.Name == cluster)?.Value
                ?? throw new ArgumentException($"'{cluster}' could not be read, so its elements cannot be set one by one.");
            foreach (var (index, value) in list)
                whole = RunningViSteps.ReplaceClusterElement(whole, index, value)
                    ?? throw new ArgumentException($"'{cluster}' read as '{whole}', which is no cluster literal - set it whole.");
            result[cluster] = whole;
        }
        return result;
    }

    /// <summary>One step, through the single action's code; the answer cut down to what a scenario needs.</summary>
    private static async Task<JsonObject> RunStepAsync(string vi, RunningViSteps.Step step, bool panel,
                                                       int gapMs, int timeoutSeconds,
                                                       Func<Task<List<AixmlComposer.PanelItem>?>> panelItems,
                                                       CancellationToken ct)
    {
        string answer;
        var elements = new Dictionary<string, (string Cluster, int Index)>(StringComparer.Ordinal);
        try
        {
            switch (step.Kind)
            {
                case "wait":
                    await Task.Delay(step.WaitMs, ct);
                    return new JsonObject { ["step"] = step.Index, ["action"] = "wait", ["ok"] = true, ["waitedMs"] = step.WaitMs };
                case "start":
                    answer = await StartAsync(vi, ValuesJson(step.Values), panel, timeoutSeconds, ct); break;
                case "set":
                    answer = await SetAsync(vi, ValuesJson(await ClusterElementsAsWholeAsync(vi, step.Values, panelItems,
                                                                                            timeoutSeconds, ct)),
                                            timeoutSeconds, ct); break;
                case "press":
                    answer = await SignalAsync(vi, "press", [.. step.Controls!.Select(c => KeyValuePair.Create(c, "TRUE"))],
                                               gapMs, timeoutSeconds, ct); break;
                case "signal":
                    answer = await SignalAsync(vi, "signal", RunTools.ParseSignals(step.SignalsJson), gapMs, timeoutSeconds, ct); break;
                case "closeBox":
                    answer = await CloseBoxAsync(vi, gapMs, timeoutSeconds, ct); break;
                case "read":
                    // `Cluster.Element`: read the cluster, pick the field (measured 2026-11-17: a
                    // CLD Boiler's status text and Time Count live in one indicator cluster)
                    var names = new List<string>();
                    var dotted = step.Controls!.Where(n => n.Contains('.')).ToList();
                    var items = dotted.Count > 0 ? await panelItems() : null;
                    foreach (var name in step.Controls!)
                    {
                        var cut = name.IndexOf('.');
                        if (items is not null && cut > 0 && items.All(p => p.Name != name)
                            && items.FirstOrDefault(p => p.Name == name[..cut]) is { } cluster
                            && RunningViSteps.ClusterFields(cluster.Type) is { } fields
                            && fields.IndexOf(name[(cut + 1)..]) is var index and >= 0)
                        {
                            elements[name] = (cluster.Name, index);
                            if (!names.Contains(cluster.Name)) names.Add(cluster.Name);
                        }
                        else if (!names.Contains(name)) names.Add(name);
                    }
                    answer = await ReadAsync(vi, string.Join("\n", names), timeoutSeconds, ct); break;
                default:
                    answer = await StopAsync(vi, step.StopControl, step.StopWaitMs, step.Abort, panel, gapMs, timeoutSeconds, ct); break;
            }
        }
        catch (ArgumentException bad) { answer = Json.Error("badArguments", bad.Message); }
        catch (LabViewCom.ComException e) { answer = Json.Error(e.Kind, e.Message); }

        var full = JsonNode.Parse(answer) as JsonObject ?? new JsonObject { ["ok"] = false, ["error"] = answer };
        if (elements.Count > 0 && full["values"] is JsonObject read)
            foreach (var (name, (cluster, index)) in elements)
                if (read[cluster]?.GetValue<string>() is { } value)
                    read[name] = RunningViSteps.ClusterElement(value, index);
        var ok = full["ok"]?.GetValue<bool>() ?? false;
        var slim = new JsonObject { ["step"] = step.Index, ["action"] = step.Kind, ["ok"] = ok };
        // what a scenario reads back; the per-action note only when the step failed
        foreach (var key in new[] { "execState", "values", "problems", "setProblems", "signalled", "failed",
                                    EndedAlready, "errorCode", "aborted", "pressedStop", "pressedByKey", "panelInFront", "panelStayedOpen", "modalDialog",
                                    "errorKind", "error" })
            if (full[key] is { } v) slim[key] = v.DeepClone();
        if (!ok && full["note"] is { } note) slim["note"] = note.DeepClone();
        return slim;
    }

    private static string? ValuesJson(IReadOnlyDictionary<string, string>? values) =>
        values is null || values.Count == 0 ? null
            : new JsonObject(values.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)JsonValue.Create(kv.Value)))).ToJsonString();

    // ------------------------------------------------------------------ helpers

    /// <summary>valuesJson converted to each control's type, read from the file's panel.</summary>
    private static async Task<List<LabViewCom.Input>> TypedInputsAsync(string vi, string? valuesJson,
                                                                       int timeoutSeconds, CancellationToken ct)
    {
        var pairs = Rpc.InputMap(valuesJson, nameof(valuesJson));
        if (pairs.Count == 0) return [];
        if (AixmlComposer.Locate(out var missing) is not { } setup)
            throw new ArgumentException(missing);
        var (panel, problem) = await AixmlComposer.ReadPanelAsync(setup, vi, timeoutSeconds, ct);
        if (panel is null) throw new ArgumentException("The panel could not be read from the file: " + problem);
        var inputs = new List<LabViewCom.Input>();
        foreach (var (name, text, fromArray) in pairs)
        {
            var control = panel.FirstOrDefault(i => !i.Indicator && i.Name == name)
                ?? throw new ArgumentException($"'{name}' is not a control on this VI's panel. Controls: " +
                                               string.Join(", ", panel.Where(i => !i.Indicator).Select(i => i.Name)));
            var why = RunTools.ArrayForScalar(fromArray, control.SetType);
            var value = (why is null ? ComValues.FromText(text, control.SetType, out why) : null)
                ?? throw new ArgumentException($"'{name}' ({control.SetType}): {why}");
            inputs.Add(new LabViewCom.Input(name, value, text));
        }
        return inputs;
    }

    /// <summary>The code of a flattened error cluster: its `code` element's value; null when unreadable.</summary>
    internal static int? ErrorCode(string? errorXml)
    {
        if (string.IsNullOrEmpty(errorXml)) return null;
        var m = Regex.Match(errorXml, @"<Name>code</Name>\s*<Val>(-?\d+)</Val>");
        return m.Success ? int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
    }

    /// <summary>One name per line - a control label may hold a comma, so commas do not split.</summary>
    internal static IEnumerable<string> Lines(string? text) =>
        (text ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);

    private static JsonArray Strings(IEnumerable<string> items) =>
        new([.. items.Select(s => (JsonNode)JsonValue.Create(s)!)]);

    private static string Answer(string vi, string action, int state, bool ok, JsonObject extra)
    {
        var answer = new JsonObject
        {
            ["ok"] = ok,
            ["action"] = action,
            ["viPath"] = vi,
            ["execState"] = state,
            ["running"] = state is 2 or 3,
            ["meaning"] = ExecStateTools.Meaning(state),
            ["via"] = "ActiveX, LabVIEW's main instance",
        };
        foreach (var (key, value) in extra)
            if (value is not null) answer[key] = value.DeepClone();
        return Json.Document(answer);
    }
}
