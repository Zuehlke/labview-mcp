using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Running a VI and actually READING ITS RESULT, over ActiveX: set the controls, run, read every
/// value back typed - in ONE call, because a separate read of the same VI after a run returned
/// the target's DEFAULTS, not that run's values (docs/vi-server-reference.md). A run with
/// `runForMs` or `signalsJson` goes through the timed helper, `scripts\lvai_run_for_ms.xml`.
/// Until 2026-12-21 the default route was NI's RunVIAsTopLevel, which marshals only strings, behind
/// a composed harness (`scripts\lvai_run_and_read.xml`, removed with NI's gRPC service).
/// </summary>
[McpServerToolType]
internal sealed class RunTools
{
    [McpServerTool(Name = "lvai_run_vi_and_read_values", Destructive = true, OpenWorld = true,
                   Title = "Run a VI and read every control and indicator value back")]
    [Description("""
        Run: EXECUTES a VI (with its side effects) and reads every control and indicator back as
        native JSON under `value` (cluster -> object, array -> list, enum -> item name; timestamp,
        waveform, variant and refnum keep `xml`).
        INPUTS are text and converted to each control's type: path, numeric, boolean, string, a
        timestamp as ISO 8601 (2026-11-29T12:34:56.5Z) or LabVIEW seconds - read back as ISO UTC; an
        enum takes an exact item NAME or an index, a text ring an item NAME (written as that item's
        VALUE) or any number of its type (anything else is refused before the run); an array or cluster takes a JSON array or LabVIEW XML - the `xml` this tool returns with includeXml.
        A control name not on the panel, a value that does not convert to its control's type and a
        broken VI are refused BEFORE the run, by name, and nothing runs. A VI that does not end is
        run with runForMs: without it the run is waited on until timeoutSeconds and then aborted.
        An event-driven VI is verified by DRIVING events (signalsJson), not by a start-up snapshot.
        A VI inside an `.llb` file runs by its path through the `.llb`. The VI reference is
        released, so the path stays free for a later convert. Inputs and values are AIXML literals
        ("3.5", "[1,2,3]"); LabVIEW must already be running - this never starts it.
        """)]
    public async Task<string> RunViAndReadValuesToolAsync(
        [Description(@"Absolute path to the .vi to run")] string viPath,
        [Description("""
            Control values as a JSON object of label -> TEXT, e.g.
            {"file name":"C:\data\in.csv","count":"42"}; an array as a JSON array (["a","b"],
            [[1,2],[3,4]]), a cluster as one in element order, or either as LabVIEW XML (<Array>,
            <Cluster> or <LvVariant>). A JSON object as a value is refused.
            """)]
        string? inputsJson = null,
        [Description("Local budget in seconds - raise it for long-running VIs")]
        int timeoutSeconds = 300,
        [Description("""
            Run for this many ms, snapshot the panel, then ABORT - the only way to look at a VI that
            never ends. The values are a SNAPSHOT, and Abort runs no cleanup. Also answers `disabled`
            per control (0 enabled, 1 disabled, 2 greyed).
            """)]
        int runForMs = 0,
        [Description("""
            Events to fire, with runForMs only: a JSON array in order, e.g.
            [{"control":"Card Simulator","value":"true"},{"control":"User Input","value":"23456"}].
            Each is written with Value (Signaling) after runForMs, signalGapMs apart; the snapshot
            follows the last. A LATCHED boolean is PRESSED (key focus + space bar on its panel). A path takes its text; a ring an item name (its VALUE is written) or a whole number, an enum an item name or its number, a tab control a page label or its number - other text is refused. A failed signal makes
            `ok` false (`signals.errorCode`).
            """)]
        string? signalsJson = null,
        [Description("Wait after each signal, so the target handles it before the next")]
        int signalGapMs = 500,
        [Description("""
            Also return each value's flattened LabVIEW XML under `xml` - needed to paste a value back
            in as an array or cluster input.
            """)]
        bool includeXml = false,
        [Description("""
            SEVERAL RUNS IN ONE CALL: a JSON array of input objects, each shaped like inputsJson, e.g.
            [{"x":"1","y":"2"},{"x":"-1","y":"0"}]. The VI runs once per set, in order; the answer
            is `runs`, one compact entry per set (`values` as label -> value). Use it instead of
            calling this tool back to back. Not together with inputsJson. Stops before the client's
            time limit and names the rest in `nextSet`.
            """)]
        string? inputSetsJson = null,
        [Description("""
            The values the run must produce, checked here: for one run an object of label ->
            expected value, e.g. {"Gap":4.75,"Valid":true,"Status":"~ready","Point":{"x":1}}; with
            inputSetsJson an array with one such object (or null) per set, in order. A number
            matches within 1e-9 relative, a boolean exactly, a string as a running_vi expectation
            (prefixes >=, <=, >, <, !=, ~), an array element by element, an object a cluster by the
            elements it names; a name may be `Cluster.Element`. Each run answers `expectations`;
            ok is false on any failure and `firstFailure` names it (`set 0: Gap expected 4.75,
            read -4.75`). Write the expected values from the SPEC, never from an earlier run.
            """)]
        string? expectJson = null,
        CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(inputSetsJson))
        {
            if (!string.IsNullOrWhiteSpace(inputsJson))
                return Json.Error("badArguments",
                    "Pass inputsJson (one run) or inputSetsJson (several runs), not both.");
            List<JsonObject> sets;
            try { sets = RunBatch.ParseInputSets(inputSetsJson); }
            catch (ArgumentException bad) { return Json.Error("badArguments", bad.Message, new { inputSetsJson }); }
            List<JsonObject?>? expectations = null;
            if (!string.IsNullOrWhiteSpace(expectJson))
            {
                try { expectations = RunExpectations.Parse(expectJson, sets.Count); }
                catch (ArgumentException bad) { return Json.Error("badArguments", bad.Message, new { expectJson, nothingRan = true }); }
            }

            var wall = System.Diagnostics.Stopwatch.StartNew();
            var runs = new JsonArray();
            int? nextSet = null;
            long waitedMs = 0;
            for (var i = 0; i < sets.Count; i++)
            {
                var before = wall.ElapsedMilliseconds;
                var timing = new LabViewCom.Timing();
                LabViewCom.Timed.Value = timing;
                var one = await RunViAndReadValuesAsync(viPath, sets[i].ToJsonString(), timeoutSeconds, runForMs,
                    signalsJson, signalGapMs, ct, nativeValues: true, includeXml: includeXml, alsoRead: expectations?[i]?.Select(e => e.Key).ToList());
                LabViewCom.Timed.Value = null;
                waitedMs += timing.QueuedMs;
                var answered = JsonNode.Parse(one) as JsonObject;
                runs.Add(RunBatch.CompactRun(i, sets[i], answered));
                // still held after the wait: the other sets would wait and fail the same way
                if (answered?["errorKind"]?.GetValue<string>() == LabViewCom.ViBusy && i + 1 < sets.Count)
                {
                    nextSet = i;
                    break;
                }
                // An overrun costs the whole answer while LabVIEW keeps running, so the next run
                // starts only if it fits - estimated by the one just measured, WITHOUT what it waited for
                // other runs: a set that waited 24 s for the main VI's drive ended two calls of ATM run
                // cold-10 after one and three sets of 40 ms each.
                if (i + 1 < sets.Count &&
                    RunBatch.NextRunWouldOverrun(wall.ElapsedMilliseconds, wall.ElapsedMilliseconds - before - timing.QueuedMs))
                {
                    nextSet = i + 1;
                    break;
                }
            }
            var batch = RunBatch.Answer(viPath, sets.Count, runs, nextSet, wall.ElapsedMilliseconds);
            if (waitedMs >= RunningViTools.LateReadMs) batch["waitedMs"] = waitedMs;   // for other calls, of elapsedMs
            if (expectations is not null)
            {
                int passed = 0, failed = 0, notRun = 0;
                string? firstFailure = null;
                for (var i = 0; i < expectations.Count; i++)
                {
                    if (expectations[i] is not { } expect) continue;
                    if (i >= runs.Count || runs[i] is not JsonObject run) { notRun++; continue; }
                    var ran = run["ok"]?.GetValue<bool>() == true;
                    var failure = RunExpectations.Apply(run, expect, ran ? RunExpectations.BatchValues(run) : null, ran, $"set {i}");
                    if (failure is null) passed++; else { failed++; firstFailure ??= failure; }
                }
                batch["expectations"] = new JsonObject { ["setsPassed"] = passed, ["setsFailed"] = failed, ["setsNotRun"] = notRun };
                if (firstFailure is not null)
                {
                    batch["ok"] = false;
                    batch["firstFailure"] = firstFailure;
                }
                batch["expectationsNote"] = RunExpectations.Note;
            }
            return Json.Document(batch);
        }

        List<JsonObject?>? single = null;
        if (!string.IsNullOrWhiteSpace(expectJson))
        {
            try { single = RunExpectations.Parse(expectJson, null); }
            catch (ArgumentException bad) { return Json.Error("badArguments", bad.Message, new { expectJson, nothingRan = true }); }
        }

        // THE CLIENT GETS NATIVE VALUES, THE SERVER'S OWN CALLERS KEEP THE XML. About thirty tools
        // drive their helper VIs through RunViAndReadValuesAsync and read `error out` and their
        // counts out of `xml`, so the slimming happens here, at the MCP boundary, and nowhere else.
        var answer = await RunViAndReadValuesAsync(viPath, inputsJson, timeoutSeconds, runForMs,
            signalsJson, signalGapMs, ct, nativeValues: true, includeXml: includeXml, alsoRead: single?[0]?.Select(e => e.Key).ToList());
        if (JsonNode.Parse(answer) is not JsonObject node) return answer;
        var dropped = (node["values"] as JsonObject)?.Count(kv => kv.Value is JsonObject e && e["xml"] is null) ?? 0;
        if (!includeXml && dropped > 0)
            node["xmlOmitted"] = "Values are native JSON under `value`; their flattened XML is left out. " +
                                 "Pass includeXml: true to get it, e.g. to paste a value back in as an input.";
        if (single?[0] is { } wanted)
        {
            var failed = node["ok"] is JsonValue okValue && okValue.TryGetValue<bool>(out var ok) && !ok
                         || node["errorCode"] is JsonValue code && code.TryGetValue<long>(out var c) && c != 0
                         || node["values"] is not JsonObject;
            var failure = RunExpectations.Apply(node, wanted, failed ? null : RunExpectations.NativeValues(node), !failed, "run");
            if (failure is not null)
            {
                node["ok"] = false;
                node["firstFailure"] = failure;
            }
            node["expectationsNote"] = RunExpectations.Note;
        }
        return Json.Document(node);
    }

    /// <summary>
    /// The run itself, with every value's flattened XML kept - the contract the server's own tools
    /// rely on. lvai_run_vi_and_read_values is <see cref="RunViAndReadValuesToolAsync"/>.
    /// </summary>
    internal async Task<string> RunViAndReadValuesAsync(
        string viPath,
        string? inputsJson = null,
        int timeoutSeconds = 300,
        int runForMs = 0,
        string? signalsJson = null,
        int signalGapMs = 500,
        CancellationToken ct = default,
        bool nativeValues = false,
        bool includeXml = true,
        IReadOnlyCollection<string>? alsoRead = null)
    {
        try { Rpc.InputMap(inputsJson, nameof(inputsJson)); }
        catch (ArgumentException bad) { return Json.Error("badArguments", bad.Message, new { viPath, nothingRan = true }); }
        return AixmlTools.WithBackend(await Rpc.GuardAsync(() =>
            RunOverComAsync(viPath, inputsJson, runForMs, signalsJson, signalGapMs, timeoutSeconds, ct,
                            nativeValues, includeXml, alsoRead)), AixmlBackend.Current);
    }

    /// <summary>
    /// signalsJson. ActiveX has no Value (Signaling), so the timed helper - `lvai_run_for_ms.xml`,
    /// which runs the target, fires each signal through VI Server and snapshots the panel - is
    /// COMPOSED by our composer and run over ActiveX in LabVIEW's main instance. The target's typed inputs are set over COM first and
    /// its reference held while the helper runs, so they keep their types; the helper itself is
    /// given no inputs to set. Until 2026-10-15 this was refused, and every event-driven
    /// verification of a pylabview build went back to NI's service - the DQMH ATM build's GUI among
    /// them.
    /// </summary>
    private static async Task<string> RunSignalledOverComAsync(
        string target, IReadOnlyList<LabViewCom.Input> inputs, int runForMs,
        IReadOnlyList<KeyValuePair<string, string>> signals, int signalGapMs,
        int timeoutSeconds, CancellationToken ct, string? namedSetHelper = null,
        bool nativeValues = false, bool includeXml = true,
        IReadOnlyList<KeyValuePair<string, string>>? shownSignals = null)
    {
        if (DefaultHelperAixmlPath() is not { } aixml || !File.Exists(aixml))
            return Json.Error("helperMissing",
                $"{TimedHelperAixmlFileName} is not in the scripts folder next to the exe.", new { viPath = target });
        string helper;
        try { helper = await BackendRoute.ComposedHelperAsync(aixml, timeoutSeconds, ct); }
        catch (BackendRoute.RouteException e)
        {
            return Json.Error(e.Kind, e.Message, new { viPath = target, helperAixmlPath = aixml });
        }

        var helperInputs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["VI Path"] = target,
            ["Input Names"] = "",
            ["Input Values"] = "",
            [RunForMsControlName] = runForMs.ToString(System.Globalization.CultureInfo.InvariantCulture),
            [SignalNamesControlName] = string.Join("\n", signals.Select(s => s.Key)),
            ["Signal Values"] = string.Join("\n", signals.Select(s => s.Value)),
            ["signal gap ms"] = Math.Max(0, signalGapMs).ToString(System.Globalization.CultureInfo.InvariantCulture),
            [PressLatchedControlName] = "TRUE",
        };
        string[] outputs = ["values xml", "error xml", "disabled labels xml", "disabled xml", "signal error xml"];

        var stopwatch = Stopwatch.StartNew();
        LabViewCom.HelperRun run;
        try
        {
            run = await WhenFreeAsync(() => LabViewCom.RunHelperOnTargetAsync(target, inputs, helper, helperInputs,
                    outputs, timeoutSeconds, ct, namedSetHelper, KeyPressesIndicatorName), timeoutSeconds, ct);
        }
        catch (LabViewCom.ComException e) when (Busy(e))
        {
            return BusyError(e, target);
        }
        catch (LabViewCom.ComException e)
        {
            return Json.Error(e.Kind, e.Message, new { viPath = target, via = "ActiveX" });
        }
        stopwatch.Stop();

        if (run.TargetExecState == 0)
            return Json.Error("viNotExecutable",
                "The VI is broken (execState 0), so it was not run - over ActiveX a broken VI opens " +
                "its error window, a modal nobody can see. lvai_exec_state names the cause.",
                new { viPath = target, via = "ActiveX" });
        if (run.SetProblems.Count > 0)
            return Json.Error("inputNotSet",
                "LabVIEW refused to set: " + string.Join("; ", run.SetProblems) + ". Nothing ran.",
                new { viPath = target, via = "ActiveX" });

        var valuesXml = run.Outputs.GetValueOrDefault("values xml");
        var errorXml = run.Outputs.GetValueOrDefault("error xml");
        var values = LvValuesXml.Parse(valuesXml);
        var rawHelperCode = HelperErrorCode(errorXml);
        var endedOnItsOwn = TargetEndedBeforeAbort(rawHelperCode, errorXml);
        var helperCode = endedOnItsOwn ? 0 : rawHelperCode;
        var signalErrorXml = run.Outputs.GetValueOrDefault("signal error xml");
        var signalsAnswer = SignalsAnswer(shownSignals ?? signals, signalGapMs, signalErrorXml);
        signalsAnswer["latchedPressed"] = run.KeyPresses;
        // whether the panel was in front before the helper focused anything - a press on a panel
        // that comes to the front later can be lost, as activation resets the key focus
        signalsAnswer["panelInFront"] = run.PanelInFront;
        if (run.KeyPressesWithoutPanel > 0)
        {
            signalsAnswer["latchedNotPressed"] = run.KeyPressesWithoutPanel;
            signalsAnswer["note"] = $"{run.KeyPressesWithoutPanel} latched Boolean(s) were NOT pressed: " +
                                    "no front-panel window of the VI was found to press the space bar on. " +
                                    signalsAnswer["note"]!.GetValue<string>();
        }
        return new JsonObject
        {
            ["ok"] = run.Finished && helperCode is null or 0
                     && HelperErrorCode(signalErrorXml) is null or 0 && run.KeyPressesWithoutPanel == 0,
            ["viPath"] = target,
            ["via"] = "ActiveX, composed helper",
            ["values"] = LvValuesXml.ToJson(values, nativeValues, includeXml),
            ["valueCount"] = values.Count,
            ["valuesXml"] = values.Count == 0 ? valuesXml : null,
            ["helperErrorXml"] = errorXml,
            ["helperErrorCode"] = rawHelperCode is { } hc ? JsonValue.Create(hc) : null,
            ["helperFailed"] = helperCode is not null and not 0,
            ["helperFinished"] = run.Finished,
            ["targetEndedBeforeAbort"] = endedOnItsOwn,
            ["helperViPath"] = helper,
            ["helperAixmlPath"] = aixml,
            ["inputsSent"] = inputs.Count,
            ["elapsedMs"] = stopwatch.ElapsedMilliseconds,
            ["runForMs"] = runForMs,
            ["disabled"] = DisabledStates(run.Outputs.GetValueOrDefault("disabled labels xml"),
                                          run.Outputs.GetValueOrDefault("disabled xml")),
            ["signals"] = signalsAnswer,
            ["note"] = (run.Finished ? "" : "THE HELPER DID NOT FINISH within the budget and was aborted, " +
                                            "the target with it - raise timeoutSeconds. ") +
                       (endedOnItsOwn
                           ? "The target ENDED ON ITS OWN before the time was up, so these values are its " +
                             "FINAL values and its `error out` is a real result."
                           : $"These values are a SNAPSHOT taken after {runForMs} ms and the signals, and the " +
                             "target was then ABORTED - no cleanup on its diagram ran, so `error out` shows " +
                             "its default.") +
                       " Inputs were set over ActiveX with their real types before the helper ran.",
        }.ToJsonString(Json.Answer);
    }

    /// <summary>The `signals` block of an answer.</summary>
    internal static JsonObject SignalsAnswer(IReadOnlyList<KeyValuePair<string, string>> signals,
                                             int signalGapMs, string? signalErrorXml)
    {
        var signalCode = HelperErrorCode(signalErrorXml);
        return new JsonObject
        {
            ["sent"] = new JsonArray(signals.Select(s => (JsonNode?)new JsonObject
            {
                ["control"] = s.Key, ["value"] = s.Value,
            }).ToArray()),
            ["gapMs"] = Math.Max(0, signalGapMs),
            ["errorCode"] = signalCode is { } sc ? JsonValue.Create(sc) : null,
            ["errorXml"] = signalErrorXml,
            ["note"] = signalCode switch
            {
                null or 0 => "Every signal was written; the snapshot was taken after the last gap.",
                1193 => "Error 1193: a LATCHED boolean cannot be written with Value (Signaling). " +
                        "The signals after it were NOT sent; the snapshot was still taken.",
                1073 => "Error 1073: a property LabVIEW does not write while the VI runs. The " +
                        "signals from there on were NOT sent; the snapshot was still taken.",
                1055 or 1026 => $"Error {signalCode}: a signal names no control on the target's panel " +
                                "(top-level or on a tab control's page; a cluster's element is signalled " +
                                "through its whole cluster). " +
                                "The signals from there on were NOT sent; the snapshot was still taken.",
                1 when HelperErrorReason(signalErrorXml) is { } reason
                        && reason.Contains("neither an item", StringComparison.Ordinal) =>
                    $"A signal was REFUSED: {reason}. Nothing was written to it, the signals after it " +
                    "were NOT sent; the snapshot was still taken.",
                _ => $"Error {signalCode} stopped the signals at that point; the snapshot was " +
                     "still taken. errorXml names the source.",
            },
        };
    }

    /// <summary>Whether an expectation names <paramref name="panelName"/>, whole or as `Cluster.Element`.</summary>
    internal static bool Expected(string panelName, IReadOnlyCollection<string>? names) =>
        names is not null && names.Any(n => n == panelName || n.StartsWith(panelName + ".", StringComparison.Ordinal));

    /// <summary>
    /// lvai_run_vi_and_read_values: the panel's names and types come from
    /// the FILE (pylabview's reader - ActiveX cannot list controls), the run goes over ActiveX
    /// (<see cref="LabViewCom"/>). Everything that is refused here
    /// is refused BEFORE the run, by name: a control the panel does not have, a value that does not
    /// convert to its type, and a broken VI. Signals go through the composed timed helper
    /// (<see cref="RunSignalledOverComAsync"/>), because ActiveX has no Value (Signaling).
    /// </summary>
    internal static async Task<string> RunOverComAsync(string viPath, string? inputsJson, int runForMs,
                                                      string? signalsJson, int signalGapMs,
                                                      int timeoutSeconds, CancellationToken ct,
                                                      bool nativeValues = false, bool includeXml = true,
                                                      IReadOnlyCollection<string>? alsoRead = null)
    {
        var full = Path.GetFullPath(viPath);
        // a member of an .llb CONTAINER file too: ActiveX opens it by the path through the .llb,
        // and the reader lists its panel from the member it extracts (resolve.py)
        if (!LlbPath.Exists(full))
            return Json.Error("viNotFound", $"No file at '{full}'.", new { viPath = full });
        List<KeyValuePair<string, string>> signals;
        try { signals = ParseSignals(signalsJson); }
        catch (ArgumentException bad)
        {
            return Json.Error("badArguments", bad.Message, new { signalsJson });
        }
        if (signals.Count > 0 && runForMs <= 0)
            return Json.Error("badArguments",
                "signalsJson needs runForMs: signals are fired while the VI RUNS, after runForMs " +
                "has elapsed, and a VI run without runForMs is waited on until it ends.",
                new { signalCount = signals.Count, runForMs });
        if (AixmlComposer.Locate(out var missing) is not { } setup)
            return Json.Error("backendNotAvailable", missing, new { viPath = full });
        if (LabViewCom.NotReady() is { } notReady)
            return Json.Error("labviewNotRunning", notReady, new { viPath = full });

        var (panel, readProblem) = await AixmlComposer.ReadPanelAsync(setup, full, timeoutSeconds, ct);
        if (panel is null)
            return Json.Error("panelNotRead",
                "pylabview's reader could not list the VI's controls, and ActiveX cannot: " +
                readProblem, new { viPath = full });

        var inputs = new List<LabViewCom.Input>();
        foreach (var (name, text, fromArray) in Rpc.InputMap(inputsJson, nameof(inputsJson)))
        {
            var control = panel.FirstOrDefault(i => !i.Indicator && i.Name == name);
            if (control is null)
                return Json.Error("unknownControl",
                    $"'{name}' is not a control on this VI's panel, so nothing ran.",
                    new { viPath = full, controls = panel.Where(i => !i.Indicator).Select(i => i.Name) });
            var problem = ArrayForScalar(fromArray, control.SetType);
            var value = problem is null ? ComValues.FromText(text, control.SetType, out problem) : null;
            if (value is null)
                return Json.Error("inputNotConvertible",
                    $"'{name}' ({control.SetType}): {problem}. Nothing ran.", new { viPath = full });
            inputs.Add(new LabViewCom.Input(name, value, text));
        }

        // A NAMED session (IVI, VISA, a DAQmx task) is set by a composed helper through VI
        // Server - ActiveX takes no value for one and says nothing (ComValues.NamedSession)
        string? namedSetHelper = null;
        if (inputs.Any(i => i.Value is ComValues.NamedSession))
        {
            var (helperVi, helperProblem) = await ComposedHelpers.EnsureAsync(NamedSetHelperFileName, timeoutSeconds, ct);
            if (helperVi is null)
                return Json.Error("helperNotComposed",
                    $"A named session input needs the {NamedSetHelperFileName} helper, and it could not be " +
                    $"composed: {helperProblem}. Nothing ran.", new { viPath = full });
            namedSetHelper = helperVi;
        }

        if (SignalLiterals(signals, panel, out var literalProblem) is not { } typedSignals)
            return Json.Error("signalNotConvertible", literalProblem!, new { viPath = full });
        if (signals.Count > 0)
            return await RunSignalledOverComAsync(full, inputs, runForMs, typedSignals, signalGapMs,
                                                  timeoutSeconds, ct, namedSetHelper, nativeValues, includeXml,
                                                  shownSignals: signals);

        // INDICATORS ONLY, as NI's helper reads them: Ctrl Val.Get All with its default answered
        // the indicators and none of the controls, measured 2026-10-10 on the same VIs. The answer
        // has to look the same whichever backend ran, or a parser written for one breaks on the other.
        // A CONTROL AN EXPECTATION NAMES is read as well: "(not on the panel)" for one that is there misled (issue #330).
        var names = panel.Where(i => i.Indicator || Expected(i.Name, alsoRead)).Select(i => i.Name).Distinct().ToList();
        // A WAVEFORM does not cross LabVIEW's ActiveX server (an opaque COM object, measured
        // 2026-10-27), so a panel carrying one gets the composed read-back helper, which flattens
        // the values in LabVIEW. Composed once and cached; a refusal leaves the old answer, flagged.
        string? readBack = null, readBackProblem = null;
        // A CLASS OBJECT likewise: GetControlValue answers E_INVALIDARG for one (the week test of
        // 2026-11-30 - every class output read `problem` and nothing else)
        if (panel.Any(i => i.Indicator && (i.Type.Contains("waveform", StringComparison.OrdinalIgnoreCase)
                                           || i.Type.Contains("UDClassInst", StringComparison.OrdinalIgnoreCase))))
            (readBack, readBackProblem) = await ComposedHelpers.EnsureAsync(ReadValuesHelperFileName, timeoutSeconds, ct);
        LabViewCom.RunResult run;
        try
        {
            run = await WhenFreeAsync(() => LabViewCom.RunAsync(full, inputs, names, runForMs, timeoutSeconds, ct,
                                                                readBack, namedSetHelper), timeoutSeconds, ct);
        }
        catch (LabViewCom.ComException e) when (OutOfScope(e.Message))
        {
            var scope = RestrictedScope(full);
            return Json.Error("privateLibraryMember", OutOfScopeNote(scope) + " LabVIEW: " + e.Message,
                new { viPath = full, scope = scope?.Word, owner = scope?.Owner, via = "ActiveX" });
        }
        catch (LabViewCom.ComException e) when (Busy(e))
        {
            return BusyError(e, full);
        }
        catch (LabViewCom.ComException e)
        {
            return Json.Error(e.Kind, e.Message, new { viPath = full, via = "ActiveX" });
        }

        if (run.ExecState == 0)
            return Json.Error("viNotExecutable",
                "The VI is broken (execState 0), so it was not run - over ActiveX a broken VI opens " +
                "its error window, a modal nobody can see. lvai_exec_state names the cause.",
                new { viPath = full, via = "ActiveX" });
        if (run.SetProblems.Count > 0)
            return Json.Error("inputNotSet",
                "LabVIEW refused to set: " + string.Join("; ", run.SetProblems) + ". Nothing ran.",
                new { viPath = full, via = "ActiveX" });
        if (run.BlockedBy is { } blocked)
            return Json.Error("blockedByDialog",
                "The VI did not finish: a modal LabVIEW dialog blocks it (" + blocked + "). It was LEFT " +
                "RUNNING, not aborted - an abort behind a modal left LabVIEW in 'Resetting VI' for good " +
                "(measured). lvai_labview_state shows the dialog with a screenshot; once it is answered the " +
                "VI finishes on its own. Do not call it again before.",
                new { viPath = full, via = "ActiveX", runMs = run.RunMs });

        // THE SAME SHAPE AS THE gRPC HELPER'S: LabVIEW's type tag, the Val text of a scalar, and the
        // value as LabVIEW's flattened XML - generated from the value and its AIXML type, then read
        // back exactly as LvValuesXml reads NI's. `literal` is the AIXML spelling beside it.
        var types = panel.GroupBy(i => i.Name).ToDictionary(g => g.Key, g => g.First().Type);
        var flattened = LvValuesXml.Parse(run.ReadBackXml).GroupBy(v => v.Name)
                                   .ToDictionary(g => g.Key, g => g.First());
        var values = new JsonObject();
        foreach (var reading in run.Values)
        {
            var aixmlType = types.GetValueOrDefault(reading.Name) ?? "";
            if (LabViewCom.IsOpaque(reading.Raw)
                || (reading.Problem is not null && flattened.ContainsKey(reading.Name)))
            {
                // read through the helper in LabVIEW's own XML, or say plainly why it is missing
                var hit = flattened.TryGetValue(reading.Name, out var v);
                var opaque = new JsonObject
                {
                    ["type"] = hit ? v.Type : aixmlType,
                    ["value"] = hit ? v.Scalar : null,
                    ["xml"] = hit ? v.Xml : null,
                    ["literal"] = null,
                    ["problem"] = hit ? null
                        : "LabVIEW's ActiveX server cannot marshal this value (a waveform arrives as an " +
                          "opaque COM object, a class object as E_INVALIDARG), and the read-back helper " +
                          (readBackProblem is null ? "did not return it." : "is unavailable: " + readBackProblem),
                };
                if (nativeValues) LvNativeValue.Fill(opaque, hit ? v.Element : null, includeXml);
                values[reading.Name] = opaque;
                continue;
            }
            var xml = reading.Problem is null
                ? ComValues.ToLabviewXml(reading.Name, aixmlType, reading.Raw) : null;
            var entry = new JsonObject
            {
                ["type"] = xml?.Name.LocalName ?? aixmlType,
                ["value"] = xml is null ? reading.Value : xml.Element("Val")?.Value,
                ["xml"] = xml is null ? null : LvNativeValue.ToXmlText(xml),
                ["literal"] = reading.Value,
                ["problem"] = reading.Problem,
            };
            // the IN-MEMORY element, whose text is LabVIEW's - its ToString above already wrote CRLF
            if (nativeValues) LvNativeValue.Fill(entry, xml, includeXml);
            // the value is in base units; the unit itself is the control's, said beside it
            if (ComValues.Braces(aixmlType) is { Head: "double" or "single" or "extended" } unit)
                entry["unit"] = unit.Body;
            if (panel.FirstOrDefault(i => i.Name == reading.Name) is { EmbeddedType: not null } drifted)
                entry["typedefDrift"] = TypedefDriftEntry(drifted, reading.Value);
            values[reading.Name] = entry;
        }

        var result = new JsonObject
        {
            ["ok"] = run.Finished || runForMs > 0,
            ["viPath"] = full,
            ["via"] = "ActiveX",
            ["ran"] = run.Ran,
            ["finished"] = run.Finished,
            ["aborted"] = run.Aborted,
            ["runMs"] = run.RunMs,
            ["values"] = values,
            ["note"] = runForMs > 0
                ? "A SNAPSHOT taken runForMs after the start, then the VI was " +
                  (run.Finished ? "already finished." : "aborted - no cleanup on its diagram ran.")
                : run.Finished
                    ? "Ran to the end over ActiveX. Each value is native JSON under `value` and " +
                      "the AIXML spelling under `literal` - a cluster or array is written " +
                      "[a,b,...] there. LabVIEW's flattened XML is under `xml` with includeXml: " +
                      "true, and is null where the read " +
                      "failed (`problem` says why) or the value's shape did not match its type."
                    : $"DID NOT FINISH within the budget and was aborted; the values are what the " +
                      "abort left. Raise timeoutSeconds, or use runForMs for a VI that never ends.",
        };
        if (TypedefDriftSummary(panel) is { } drift) result["typedefDrift"] = drift;
        return result.ToJsonString(Json.Answer);
    }

    /// <summary>
    /// What a value of a DRIFTED typedef instance reads as when the VI keeps its saved copy.
    ///
    /// WHY (2026-12-15). The reader names an enum's items from the linked .ctl wherever the .ctl
    /// was written after the VI, and LabVIEW does the same on load - for a VI that still FOLLOWS
    /// the .ctl. A VI run while its .ctl was a plain Control does not (docs/typedef-disconnect.md
    /// §15): LabVIEW keeps the copy the VI saved, and an index the .ctl added passes through it as
    /// a bare number. The branch test read "Max" and "Three" from such disconnected users and took
    /// them for followers. The NUMBER (`literal`) is certain; which name LabVIEW has for it the
    /// file does not say, so both are given.
    /// </summary>
    internal static JsonObject TypedefDriftEntry(AixmlComposer.PanelItem item, string? literal)
    {
        var saved = item.EmbeddedType!;
        var entry = new JsonObject
        {
            ["ctl"] = item.Ctl,
            ["typeNow"] = item.Type,
            ["typeSaved"] = saved,
        };
        if (ComValues.EnumItemName(saved, "0") is not null && literal is not null)
            entry["valueIfDisconnected"] = ComValues.EnumItemName(saved, literal) is { } old
                ? old
                : $"{literal} - no item of the saved copy";
        return entry;
    }

    /// <summary>
    /// The answer's `typedefDrift`: every control and indicator whose linked typedef defines a type
    /// other than the copy the VI saved, or null when there is none (<see cref="TypedefDriftEntry"/>).
    /// </summary>
    internal static JsonObject? TypedefDriftSummary(IReadOnlyList<AixmlComposer.PanelItem> panel)
    {
        var drifted = panel.Where(i => i.EmbeddedType is not null).ToList();
        if (drifted.Count == 0) return null;
        return new JsonObject
        {
            ["terminals"] = new JsonArray(drifted.Select(i => (JsonNode)new JsonObject
            {
                ["name"] = i.Name,
                ["indicator"] = i.Indicator,
                ["ctl"] = i.Ctl,
                ["typeNow"] = i.Type,
                ["typeSaved"] = i.EmbeddedType,
            }).ToArray()),
            ["note"] = "These terminals' typedefs were changed after the VI was saved. Inputs were " +
                       "converted and values named by the .ctl as it is NOW (`typeNow`), which is " +
                       "what LabVIEW uses for a VI that still follows its .ctl. A VI DISCONNECTED " +
                       "from it - run while the .ctl was a plain Control - keeps `typeSaved`, and an " +
                       "enum then reads `valueIfDisconnected`; a run cannot tell the two apart. " +
                       "To know: open the VI alone (lvai_open_file) and see whether lvai_vis_in_memory " +
                       "lists the .ctl. Saving the VI in LabVIEW ends the drift either way. " +
                       "docs/typedef-disconnect.md §15.",
        };
    }

    /// <summary>
    /// Every front-panel control's <c>Disabled</c> at the snapshot, as <c>[{label, disabled}]</c> -
    /// or null when the helper did not read it (an older helper, or a read that failed on its own
    /// error chain).
    ///
    /// ADDED 2026-09-26, because a snapshot of VALUES could not answer "which controls can the
    /// user operate right now", and nothing can look afterwards: the helper closes its reference
    /// and the VI leaves memory. The sixth ATM build had to generate a scratch probe that ran the
    /// main VI itself to see that six controls read 2. A list rather than a map, because two
    /// controls may carry one label.
    /// </summary>
    internal static JsonArray? DisabledStates(string? labelsXml, string? statesXml)
    {
        static List<string>? Vals(string? xml)
        {
            if (string.IsNullOrWhiteSpace(xml)) return null;
            try
            {
                var root = System.Xml.Linq.XElement.Parse(xml);
                return [.. root.Elements()
                               .Where(e => e.Name.LocalName is not ("Name" or "Dimsize"))
                               .Select(e => (string?)e.Element("Val") ?? "")];
            }
            catch (System.Xml.XmlException) { return null; }
        }

        var labels = Vals(labelsXml);
        var states = Vals(statesXml);
        if (labels is null || states is null || labels.Count != states.Count || labels.Count == 0)
            return null;

        var list = new JsonArray();
        for (var i = 0; i < labels.Count; i++)
            list.Add(new JsonObject
            {
                ["label"] = labels[i],
                ["disabled"] = int.TryParse(states[i], out var d) ? d : null,
            });
        return list;
    }

    private static bool Breaks(string? s) =>
        s is not null && (s.Contains('\n') || s.Contains('\r'));

    /// <summary>The timed runner's control that takes the signal list; its presence is the test.</summary>
    internal const string SignalNamesControlName = "Signal Names";

    /// <summary>
    /// The signals to fire, in order. A JSON ARRAY rather than an object, because order is the
    /// point - a card goes in before its account number is typed. Refused rather than guessed:
    /// an unknown key, a missing control, and a line break or an empty value anywhere, because
    /// names and values are paired BY LINE inside the helper, as the inputs are.
    /// </summary>
    internal static List<KeyValuePair<string, string>> ParseSignals(string? signalsJson)
    {
        var list = new List<KeyValuePair<string, string>>();
        if (string.IsNullOrWhiteSpace(signalsJson)) return list;

        JsonNode? root;
        try { root = JsonNode.Parse(signalsJson); }
        catch (JsonException bad)
        {
            throw new ArgumentException($"signalsJson is not JSON: {bad.Message}");
        }
        if (root is not JsonArray array)
            throw new ArgumentException(
                "signalsJson must be a JSON ARRAY of {\"control\":…,\"value\":…}, in order - an object " +
                "cannot say which signal comes first.");

        foreach (var item in array)
        {
            if (item is not JsonObject entry)
                throw new ArgumentException("Every signal must be an object {\"control\":…,\"value\":…}.");
            if (entry.Select(p => p.Key).FirstOrDefault(k => k is not ("control" or "value")) is { } unknown)
                throw new ArgumentException(
                    $"Unknown key '{unknown}' in a signal; the only keys are control and value.");
            var control = entry["control"]?.ToString();
            var value = entry["value"] is JsonValue v ? v.ToString() : entry["value"]?.ToJsonString();
            if (string.IsNullOrEmpty(control))
                throw new ArgumentException("A signal has no 'control'.");
            // numbers and booleans read the same in JSON and in a literal; a text element would keep
            // its JSON quotes and arrive as `"alpha"` (issue #250's fault on this route)
            if (entry["value"] is JsonObject || (entry["value"] is JsonArray elements && HoldsMoreThanNumbers(elements)))
                throw new ArgumentException(
                    $"The signal for '{control}' is a JSON {(entry["value"] is JsonObject ? "object" : "array holding text")}. " +
                    "A signal takes text: write the array or cluster as LabVIEW XML (<Array>, <Cluster>).");
            if (string.IsNullOrEmpty(value))
                throw new ArgumentException(
                    $"The signal for '{control}' has no value. Names and values are paired by line, " +
                    "so an empty value would shift every later signal onto the wrong control.");
            if (Breaks(control) || Breaks(value))
                throw new ArgumentException(
                    $"The signal for '{control}' contains a line break; names and values are paired by line.");
            list.Add(new(control, value));
        }
        return list;
    }

    private static bool HoldsMoreThanNumbers(JsonArray array) => array.Any(e =>
        e is JsonArray nested ? HoldsMoreThanNumbers(nested)
        : e?.GetValueKind() is not (JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False));

    /// <summary>
    /// A signal written as an AIXML bracket literal (<c>[false,true,false]</c>) for a CLUSTER or
    /// ARRAY control, turned into the LvVariant XML the signal helpers unflatten - the form `set`
    /// and inputsJson already take (<see cref="ComValues.FromText"/>). Until 2026-11-26 the literal
    /// went through as text and the helper answered Error 1103: three CLD benchmark rounds tried it
    /// once each, having learnt it from the sibling inputs. Every other value is left as it is, so
    /// a string control given text that starts with a bracket is untouched. Null, and the reason,
    /// when a literal does not fit its control's type.
    /// </summary>
    internal static List<KeyValuePair<string, string>>? SignalLiterals(
        IReadOnlyList<KeyValuePair<string, string>> signals, IReadOnlyList<AixmlComposer.PanelItem> panel,
        out string? problem)
    {
        problem = null;
        var converted = new List<KeyValuePair<string, string>>(signals.Count);
        foreach (var (name, value) in signals)
        {
            var type = IsBracketLiteral(value)
                ? panel.FirstOrDefault(i => !i.Indicator && i.Name == name)?.Type : null;
            if (type is null || !LvXmlLiteral.IsCompound(type))
            {
                converted.Add(new(name, value));
                continue;
            }
            var (xml, why) = LvXmlLiteral.Build(type, value);
            if (xml is null)
            {
                problem = $"The signal for '{name}' ({type}) is not a value of that type: {(why ?? "").TrimEnd('.')}. Nothing was signalled.";
                return null;
            }
            converted.Add(new(name, xml));
        }
        return converted;
    }

    /// <summary>
    /// Why a native JSON array cannot go to a control of this type, or null: a string control would
    /// take the array's literal as its text, in silence.
    /// </summary>
    internal static string? ArrayForScalar(bool fromArray, string type) =>
        fromArray && !LvXmlLiteral.IsCompound(type)
            ? "a JSON array was given, and the control is neither an array nor a cluster" : null;

    /// <summary>Whether a signal value is an AIXML bracket literal, the only kind <see cref="SignalLiterals"/> converts.</summary>
    internal static bool IsBracketLiteral(string value) => value.TrimStart().StartsWith('[');

    /// <summary>Name of the timed runner's AIXML source inside the scripts folder.</summary>
    internal const string TimedHelperAixmlFileName = "lvai_run_for_ms.xml";
    internal const string ReadValuesHelperFileName = "lvai_read_values.xml";

    /// <summary>
    /// LabVIEW's 0x56E (1390) for a VI its library keeps PRIVATE: no VI outside the library may
    /// open a reference to it, and ActiveX is outside (measured 2026-11-30, Signal.lvlib:Accumulate.vi
    /// of the week test answered comCallFailed with that text and nothing else).
    /// </summary>
    internal static bool OutOfScope(string message) =>
        message.Contains("out-of-scope VI", StringComparison.OrdinalIgnoreCase)
        || message.Contains("0x56E", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// LabVIEW's 0x3E8 (1000) for a VI that is running or RESERVED - a subVI of a caller that runs -
    /// when it is asked to run. Two agents met it on Parse Sample.vi while a suite that calls it ran
    /// (2026-12-15); the text named neither the cause nor that a retry helps.
    /// </summary>
    internal static bool Busy(string message) =>
        message.Contains("0x3E8)", StringComparison.OrdinalIgnoreCase);

    internal static bool Busy(LabViewCom.ComException e) => e.Kind == LabViewCom.ViBusy || Busy(e.Message);

    /// <summary>
    /// How long a run waits for a VI another run holds. In ATM run cold-9 one drive of the main VI held its subVIs
    /// for 34 s; five calls of the agent testing those subVIs were refused, 36 input sets one by one, and it came
    /// back to them 40 s after the VIs were free.
    /// </summary>
    internal const int BusyWaitSeconds = 35;

    /// <summary>TEST HOOK: the wait in milliseconds, for a test's own async flow.</summary>
    internal static readonly AsyncLocal<int?> BusyWaitMs = new();

    /// <summary>
    /// <paramref name="run"/>, tried again while its VI is running or reserved, for <see cref="BusyWaitSeconds"/>
    /// at most. LabVIEW is free for the other calls between two tries: the wait holds no gate.
    /// </summary>
    internal static async Task<T> WhenFreeAsync<T>(Func<Task<T>> run, int timeoutSeconds, CancellationToken ct)
    {
        var limit = BusyWaitMs.Value ?? 1000L * Math.Min(BusyWaitSeconds, Math.Max(1, timeoutSeconds));
        var clock = Stopwatch.StartNew();
        var before = LabViewCom.Timed.Value?.QueuedMs ?? 0;
        while (true)
        {
            LabViewCom.Timed.Value?.WaitedFor(before + clock.ElapsedMilliseconds);
            try { return await run(); }
            catch (LabViewCom.ComException e) when (Busy(e))
            {
                if (clock.ElapsedMilliseconds >= limit)
                    throw new LabViewCom.ComException(LabViewCom.ViBusy,
                        $"{e.Message.TrimEnd()} It stayed so for the {clock.Elapsed.TotalSeconds:0} s this call waited.");
            }
            await Task.Delay(300, ct);
        }
    }

    private static string BusyError(LabViewCom.ComException e, string viPath) =>
        Json.Error(LabViewCom.ViBusy, e.Message + " " + BusyNote, new { viPath, via = "ActiveX" });

    internal const string BusyNote =
        "The VI is running, or RESERVED by a running caller (a test suite, an application, another " +
        "agent's run): LabVIEW runs a VI once at a time. This run did not happen, and no input was set. Do something " +
        "else first; an application left running is ended with lvai_running_vi action stop.";

    /// <summary>
    /// What keeps a member from outside callers, from the owners' files: the innermost owner that lists it
    /// (or a class around it) as anything but public. A protected method was called PRIVATE until 2026-12-25.
    /// </summary>
    internal static (string Word, string Owner)? RestrictedScope(string viPath)
    {
        try
        {
            var item = Path.GetFileName(viPath);
            foreach (var owner in ViFile.Owners(viPath).Reverse())
            {
                if (ClassMemberListing.FindClass(viPath, owner) is { } file
                    && OwnerXmlEdit.Scopes(LvTextFile.ReadText(file)).TryGetValue(item, out var scope)
                    && scope is 2 or 3 or 4)
                    return (scope switch { 2 => "private", 3 => "protected", _ => "community" }, owner);
                item = owner;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or InvalidDataException) { }
        return null;
    }

    internal static string OutOfScopeNote((string Word, string Owner)? scope) =>
        (scope is { } s ? $"The VI is out of reach from here: {s.Owner} lists it (or its class) as {s.Word.ToUpperInvariant()}"
                        : "The VI is no PUBLIC member of its library or class") +
        ", and LabVIEW opens no reference to such a VI from outside - ActiveX included - so it cannot be run or read " +
        "from here. Run a PUBLIC member that calls it, or test it from a VI that has access" +
        (scope?.Word == "protected" ? " - a member of the class or of a child class" : " - itself a member") + ". Nothing ran.";

    /// <summary>The composed helper that sets a named session (IVI, VISA, a DAQmx task) on a held VI.</summary>
    internal const string NamedSetHelperFileName = "lvai_set_named_refnum.xml";

    /// <summary>The control the timed runner takes its budget on; its presence is the test.</summary>
    internal const string RunForMsControlName = "run for ms";

    /// <summary>
    /// The timed helper's switch for latched Booleans: "TRUE" makes it give such a control the key
    /// focus and count it in <see cref="KeyPressesIndicatorName"/> instead of writing it with
    /// Value (Signaling), and the space bar is then pressed on the target's panel for every count
    /// (<see cref="PanelKeys"/>).
    /// </summary>
    internal const string PressLatchedControlName = "press latched by key";

    /// <summary>The timed helper's count of latched Booleans it has focused for a key press.</summary>
    internal const string KeyPressesIndicatorName = "key presses";

    private static string? DefaultHelperAixmlPath() =>
        StatusTools.ScriptsDirectory() is { } scripts
            ? Path.Combine(scripts, TimedHelperAixmlFileName)
            : null;

    /// <summary>
    /// The helper's OWN error code, read out of the error cluster it flattens to XML.
    /// Worth surfacing separately because `errorCode` on the answer is RunVIAsTopLevel's, and
    /// that is 0 for a run the helper refused: measured 2026-09-16, a control name that matches
    /// nothing on the target's panel gives the typed helper Error 1055 from its Class Name
    /// property node, the target never runs, and the only tells were an empty `values` and a
    /// number buried in `helperErrorXml`. A caller reading errorCode alone would call that a
    /// success.
    /// </summary>
    /// <summary>
    /// Whether a timed run's helper error is only its Abort VI finding the target already stopped:
    /// Error 1000 ("not in a state compatible with this operation") at Abort. Measured 2026-10-02.
    /// </summary>
    internal static bool TargetEndedBeforeAbort(int? helperCode, string? errorXml) =>
        helperCode == 1000 && (errorXml ?? "").Contains("Abort", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The text a helper put after `&lt;ERR&gt;` in its error's source - what Error Cluster From
    /// Error Code writes as the message - or null.
    /// </summary>
    internal static string? HelperErrorReason(string? errorXml)
    {
        if (errorXml is not { Length: > 0 }) return null;
        var match = Regex.Match(errorXml, @"<Name>source</Name>\s*<Val>(.*?)</Val>", RegexOptions.Singleline);
        if (!match.Success) return null;
        var source = System.Net.WebUtility.HtmlDecode(match.Groups[1].Value);
        var at = source.IndexOf("<ERR>", StringComparison.Ordinal);
        var text = (at < 0 ? source : source[(at + 5)..]).Trim();
        return text.Length == 0 ? null : text;
    }

    internal static int? HelperErrorCode(string? errorXml)
    {
        if (errorXml is not { Length: > 0 }) return null;
        var match = Regex.Match(errorXml,
            @"<I32>\s*<Name>code</Name>\s*<Val>(-?\d+)</Val>", RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups[1].Value, out var code) ? code : null;
    }
}
