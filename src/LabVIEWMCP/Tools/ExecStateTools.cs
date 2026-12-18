using System.ComponentModel;
using System.Text.Json.Nodes;
using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Lvai;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>One reading of a VI's executability.</summary>
/// <param name="State">
/// <c>Execution:State</c>: 0 eBad, 1 eIdle, 2 eRunTopLevel, 3 eRunning - and -1 for "the reference
/// never opened", which is NOT the same thing and must never be reported as broken.
/// </param>
/// <param name="LinkerErrorsRead">
/// False when <paramref name="LinkerErrors"/> is empty because nothing READ them - the pylabview
/// route's direct ActiveX fallback, which has no such property - rather than because the VI has
/// none. Kept apart so "not looked at" is never reported as "clean".
/// </param>
/// <param name="Errors">
/// What LabVIEW's Error List says about this VI - {LV.VI} Get Errors, each line with its explanation.
/// Null when they were NOT read (a helper built before 2026-10-14, the direct ActiveX fallback, or
/// Get Errors itself refused), which is not the same as an empty list.
/// </param>
/// <param name="Instance">
/// Which copy was read: "project" - the active project's application instance, the one the IDE
/// edits; "own" - the helper's own instance, no project being active; "main" - the direct ActiveX
/// fallback, LabVIEW's main instance. Null from a helper built before 2026-11-03 (session-7 report
/// M5: the helper always read its own instance, and on the ActiveX route that was a stale second
/// copy in the main instance after typedef edits in the project).
/// </param>
internal sealed record ExecStateReading(int State, string LinkerErrors, int Code, string Source,
                                        bool LinkerErrorsRead = true,
                                        IReadOnlyList<ErrorListTools.ErrorLine>? Errors = null,
                                        int? GetErrorsCode = null,
                                        string? Instance = null,
                                        string? ErrorsInstance = null,
                                        bool ErrorsDerived = false)
{
    /// <summary>The VI is not executable. Only 0 means this.</summary>
    internal bool Broken => State == 0;

    /// <summary>The reference could not be opened, so nothing was learned about the VI.</summary>
    internal bool CouldNotOpen => State < 0;

    /// <summary>LabVIEW's reason for a reference that did not open, for an answer's `openError`.</summary>
    internal string OpenError => $"{Code}: {Source}";

    /// <summary>
    /// An edit left a VI LabVIEW cannot OPEN any more: -1 after the write and not before it. Every
    /// edit tool compared <see cref="Broken"/> only, which -1 is not, so a file that no longer
    /// loads was answered as ok (issue #254, 2026-12-17). A VI that did not open before either is
    /// not the edit's doing; an unread <paramref name="before"/> does not excuse it. Pure.
    /// </summary>
    internal static bool StoppedLoading(ExecStateReading? before, ExecStateReading? after) =>
        after is { CouldNotOpen: true } && before is not { CouldNotOpen: true };
}

/// <summary>
/// Is a VI EXECUTABLE? Nothing else in the generate-or-retarget chain answers that.
///
/// WHY THIS EXISTS. Measured 2026-09-09 over a ten-VI build: after a <c>pylv_apply</c> retarget the
/// caller was Error 1003, not executable - and <c>pylv_apply</c> answered <c>ok: true</c>, its
/// verify step listed all eight expected callTargets, the AIXML export showed every terminal wired,
/// <c>lvai_check_aixml</c> found nothing and <c>lvai_validate_aixml</c> answered errorCode 0 on the
/// source. The only way to notice was to RUN the VI, and a top-level UI loop never ends on its own,
/// so noticing cost 2400 s and nine bisection probes. <c>pylv_rebuild</c> has always NAMED the gap
/// in its own <c>gatesNotChecked</c> list - "ExecState was not read - do it through VI Server; 0
/// means eBad" - so the hint was there and the reading was not.
///
/// THE -1 CASE IS THE PART WORTH KEEPING. Pointing the helper at a .xml by mistake gave error 1059
/// and left <c>Execution:State</c> unread at 0 - which this contract calls eBad. A sensor whose only
/// job is broken-or-not must not answer "broken" when it means "could not look", so a failed open
/// answers -1 and callers are expected to branch on it.
/// </summary>
[McpServerToolType]
internal sealed class ExecStateTools(LvaiConnection connection)
{
    /// <summary>Name of the helper's AIXML source inside the scripts folder.</summary>
    internal const string HelperAixmlFileName = "lvai_exec_state.xml";

    /// <summary>
    /// The ActiveX route a pylabview route's <see cref="ReadAsync"/> takes in place of the live one -
    /// set by a test only, which then needs neither LabVIEW nor the composer.
    /// </summary>
    internal ComRoute? ComRouteOverride { get; init; }

    [McpServerTool(Name = "lvai_exec_state", ReadOnly = true, OpenWorld = true,
                   Title = "Is this VI executable?")]
    [Description("""
        Inspect: is a VI executable? Reads {LV.VI} Execution:State and its linker errors WITHOUT
        running it - the check for a UI loop that never ends. State: 0 eBad (BROKEN), 1 eIdle (fine),
        2 eRunTopLevel, 3 eRunning; -1 means the reference never opened - not a verdict, read `code`
        and `source`. Linker errors name a missing link (`Missing subVI X.vi in VI Y.vi.`) as
        flattened XML; an empty `<Val>` means none; `linkerErrorsAvailable` says whether they were
        read. Use it after a pylv_apply retarget, after generating a VI that calls project-local
        code, and whenever green answers still leave doubt - it often sees what nothing else does.
        It does not burn the path for a later regeneration and needs no project; with a project
        active it reads the PROJECT's copy, the one the IDE edits (`instance`: project, own, main).
        A broken CLASS MEMBER also gets `missingInterfaceOverrides` (from the files): interface
        methods the class does not override - a missing override breaks EVERY member of the class.
        `dispatchUnknown` lists members it could not classify; null plus
        `missingInterfaceOverridesReason` when not applicable.
        `reentrant` and `reentrancyType` ("shared clones", "preallocated", null) are LabVIEW's own
        reading over ActiveX - the proof that a reentrancy setting reached the VI.
        SEVERAL VIs: viPaths, one per line - answers `brokenVis`, `executableVis`,
        `couldNotOpenVis`, `failed` and each VI's answer under `results` - an executable VI's reduced
        to its path and state, with the notes they share said once under `common`.
        """)]
    public async Task<string> ExecStateAsync(
        [Description("Absolute path to the .vi to interrogate. Optional when viPaths is given.")]
        string? viPath = null,
        [Description("The helper's AIXML source. Defaults to lvai_exec_state.xml in scriptsDirectory.")]
        string? helperAixmlPath = null,
        [Description("Where to keep the generated helper VI. Defaults to a per-user temp directory.")]
        string? helperViPath = null,
        [Description("Regenerate the helper VI even when it already exists")]
        bool regenerateHelper = false,
        [Description("Local budget in seconds")] int timeoutSeconds = 300,
        [Description(AixmlBackend.ParameterDescription + """
             On pylabview LabVIEW must already be running - this never starts it; if its helper
            cannot run, the state is read without linker errors (`linkerErrorsAvailable: false`).
            """)]
        string? backend = null,
        [Description("Absolute .vi paths, ONE PER LINE, for several VIs in one answer. May be combined with viPath.")]
        string? viPaths = null,
        CancellationToken ct = default,
        [Description("Return every VI's full answer even when it is executable (several VIs only)")]
        bool verbose = false)
    {
        var paths = BatchAnswer.Paths(viPath, viPaths);
        if (paths.Count == 0)
            return BatchAnswer.NothingAsked("lvai_exec_state", "viPath", "viPaths");
        if (paths.Count == 1 && viPaths is null)
            return await ExecStateOneAsync(paths[0], helperAixmlPath, helperViPath, regenerateHelper,
                                           timeoutSeconds, backend, ct);

        var items = new List<(string, string)>(paths.Count);
        // the toolkit the VIs share stays loaded from one to the next: four Caraya test VIs took
        // 15.5 s, each loading Caraya again (ToolkitHold)
        await using var toolkits = new ToolkitHold();
        foreach (var p in paths)
        {
            string answer;
            try
            {
                if (SingleOverride is null) await toolkits.AddAsync(p, timeoutSeconds, ct);
                answer = SingleOverride is { } single
                    ? await single(p)
                    : await ExecStateOneAsync(p, helperAixmlPath, helperViPath, regenerateHelper,
                                              timeoutSeconds, backend, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                answer = BatchAnswer.Threw(p, e);
            }
            items.Add((p, answer));
        }
        var batch = Summarise(BatchAnswer.Aggregate(items,
            n => n["ok"]?.GetValue<bool>() == true && n["couldNotOpen"]?.GetValue<bool>() != true));
        return Json.Document(verbose ? batch : Compact(batch));
    }

    /// <summary>The per-VI fields that are the same text for every executable VI of a batch.</summary>
    private static readonly string[] SharedKeys =
        ["note", "meaning", "backend", "backendSource", "via", "route", "helperViPath",
         "missingInterfaceOverridesReason"];

    /// <summary>
    /// A batch answer as the MCP client gets it by default. Measured in an application build
    /// (docs/ideen-schneller-und-weniger-tokens.md §4): 5-10 k characters per call, almost all of it
    /// the same notes repeated per EXECUTABLE VI. Such a VI is reduced to `viPath` and `execState`,
    /// plus anything that is not the clean default - linker errors or Error List lines, a caveat
    /// that they were not read, a non-zero `code` - and the shared notes go once under `common`.
    /// A broken VI, one whose reference never opened and one the tool could not read keep their
    /// whole answer. The verdict lists are untouched. Pure, so it is tested without LabVIEW.
    /// </summary>
    internal static JsonObject Compact(JsonObject batch)
    {
        if (batch["results"] is not JsonArray results) return batch;
        var reduced = new List<JsonObject>();
        for (var i = 0; i < results.Count; i++)
        {
            if (results[i] is not JsonObject r || !Executable(r)) continue;
            var c = new JsonObject
            {
                ["viPath"] = r["viPath"]?.DeepClone(),
                ["execState"] = r["execState"]?.DeepClone(),
            };
            foreach (var key in new[] { "reentrant", "reentrancyType" })
                if (r.ContainsKey(key)) c[key] = r[key]?.DeepClone();
            if (r["linkerErrorsAvailable"] is JsonValue available
                && available.TryGetValue<bool>(out var read) && !read)
            {
                c["linkerErrorsAvailable"] = false;
                c["linkerErrorsUnavailableBecause"] = r["linkerErrorsUnavailableBecause"]?.DeepClone();
            }
            if (r["linkerErrors"] is JsonValue linker && linker.TryGetValue<string>(out var xml)
                && !LinkerErrorsEmpty(xml))
                c["linkerErrors"] = xml;
            if (r["errors"] is JsonArray { Count: > 0 } errors) c["errors"] = errors.DeepClone();
            if (r["code"] is JsonValue code && code.TryGetValue<int>(out var n) && n != 0)
            {
                c["code"] = n;
                c["source"] = r["source"]?.DeepClone();
            }
            foreach (var key in SharedKeys)
                if (r.ContainsKey(key)) c[key] = r[key]?.DeepClone();
            results[i] = c;
            reduced.Add(c);
        }
        if (reduced.Count == 0) return batch;

        var common = Json.Hoist(reduced, SharedKeys);
        // what is null on every executable VI (no helper path on grpc) says nothing
        foreach (var key in common.Where(p => p.Value is null).Select(p => p.Key).ToList())
            common.Remove(key);
        foreach (var c in reduced)
            foreach (var key in SharedKeys)
                if (c.ContainsKey(key) && c[key] is null) c.Remove(key);
        if (common.Count > 0) batch["common"] = common;
        batch["slimmed"] = reduced.Count;
        batch["note"] = "One answer for several VIs, read one after another. `allExecutable` is the " +
                        "verdict; `brokenVis` names the VIs LabVIEW cannot run, `failed` the ones this " +
                        "tool could not read at all. A broken VI's full answer is under `results`; an " +
                        "executable one's is reduced, `common` holding what they all said - verbose: " +
                        "true returns every full answer.";
        return batch;
    }

    /// <summary>Read, opened and not broken: the one case whose answer is reduced.</summary>
    private static bool Executable(JsonObject r) =>
        r["ok"] is JsonValue ok && ok.TryGetValue<bool>(out var isOk) && isOk
        && !(r["couldNotOpen"] is JsonValue cno && cno.TryGetValue<bool>(out var notOpened) && notOpened)
        && r["broken"] is JsonValue broken && broken.TryGetValue<bool>(out var isBroken) && !isBroken;

    /// <summary>
    /// Whether flattened linker-error XML names nothing: blank, or no `&lt;Val&gt;` with content -
    /// "an empty `&lt;Val&gt;` means none", as the tool's description says.
    /// </summary>
    internal static bool LinkerErrorsEmpty(string? xml) =>
        string.IsNullOrWhiteSpace(xml)
        || !System.Text.RegularExpressions.Regex.IsMatch(xml, @"<Val>\s*[^<\s]");

    /// <summary>
    /// The per-VI answer a batch loop calls in place of the live one - set by a test only, which
    /// then needs neither LabVIEW nor the helper.
    /// </summary>
    internal Func<string, Task<string>>? SingleOverride { get; init; }

    /// <summary>
    /// The three verdict lists a reader wants first. `failed` (from the aggregate) is where the
    /// TOOL could not answer - a missing file, a reference that never opened - and is kept apart
    /// from `brokenVis`, which is a verdict about the VI, for the same reason the single answer
    /// reports -1 rather than 0.
    /// </summary>
    internal static JsonObject Summarise(JsonObject batch)
    {
        var broken = new JsonArray();
        var executable = new JsonArray();
        var couldNotOpen = new JsonArray();
        foreach (var r in batch["results"]!.AsArray())
        {
            var vi = r!["viPath"]?.GetValue<string>();
            if (r["ok"]?.GetValue<bool>() != true) continue;
            if (r["couldNotOpen"]?.GetValue<bool>() == true) couldNotOpen.Add(vi);
            else if (r["broken"]?.GetValue<bool>() == true) broken.Add(vi);
            else executable.Add(vi);
        }
        // A VI WHOSE REFERENCE NEVER OPENED is in `failed`, but its single answer is `ok` (the tool
        // did answer), so the aggregate wrote errorKind and error null there - and the load error,
        // the one fact that says what is wrong with the file, stood only deep in `results`
        // (acceptance F6, 2026-12-07: Error 74, "LabVIEW load error code 6: Could not load block
        // diagram", on a file a bind route had written).
        if (batch["failed"] is JsonArray failedList)
            foreach (var f in failedList.OfType<JsonObject>())
            {
                if (f["errorKind"] is not null) continue;
                var vi = (string?)f["viPath"];
                var r = batch["results"]!.AsArray().OfType<JsonObject>()
                    .FirstOrDefault(x => string.Equals((string?)x["viPath"], vi, StringComparison.OrdinalIgnoreCase));
                if (r?["couldNotOpen"]?.GetValue<bool>() != true) continue;
                f["errorKind"] = "couldNotOpen";
                f["error"] = OpenFailure(r);
                if (r["code"] is JsonValue code && code.TryGetValue<int>(out var n) && n != 0) f["code"] = n;
            }
        batch["brokenVis"] = broken;
        batch["executableVis"] = executable;
        batch["couldNotOpenVis"] = couldNotOpen;
        batch["allExecutable"] = batch["ok"]!.GetValue<bool>() && broken.Count == 0;
        batch["note"] = "One answer for several VIs, read one after another. `allExecutable` is the " +
                        "verdict; `brokenVis` names the VIs LabVIEW cannot run, `failed` the ones this " +
                        "tool could not read at all. Each VI's full single answer is under `results`.";
        return batch;
    }

    /// <summary>
    /// Why a reference never opened, in one line: LabVIEW's load-error line from `source` when it
    /// has one ("LabVIEW load error code 6: Could not load block diagram."), else the error code.
    /// </summary>
    internal static string OpenFailure(JsonObject result)
    {
        var source = (string?)result["source"] ?? "";
        var load = source.Split('\n').Select(l => l.Trim())
            .FirstOrDefault(l => l.StartsWith("LabVIEW load error", StringComparison.OrdinalIgnoreCase));
        var code = result["code"] is JsonValue c && c.TryGetValue<int>(out var n) ? n : 0;
        return (code != 0 ? $"Error {code} opening the VI" : "The VI reference never opened") +
               (load is not null ? $": {load}" : source.Length > 0 ? $": {source.Split('\n')[0].Trim()}" : "") +
               " - LabVIEW did not open the file, so this is no verdict about whether it runs.";
    }

    private async Task<string> ExecStateOneAsync(string viPath, string? helperAixmlPath, string? helperViPath,
                                                 bool regenerateHelper, int timeoutSeconds, string? backend,
                                                 CancellationToken ct)
    {
        var full = Path.GetFullPath(viPath);
        if (!File.Exists(full))
            return Json.Error("viNotFound", $"No file at '{full}'.", new { viPath = full });

        if (!AixmlBackend.TryResolve(backend, "lvai_exec_state", out var choice, out var badBackend))
            return AixmlBackend.Refusal(badBackend);
        if (choice.Name == AixmlBackend.PyLabview)
        {
            // THE SAME CLASS CHECK ON BOTH BACKENDS: it reads files and, at most, a pane through
            // pylabview - nothing on it belongs to NI's service, so the ActiveX answer carries it too.
            var com = await ExecStateOverComAsync(full, timeoutSeconds, ct);
            if (JsonNode.Parse(com) is JsonObject comAnswer && comAnswer["ok"]?.GetValue<bool>() == true)
            {
                await AttachInterfaceOverridesAsync(comAnswer, full,
                    comAnswer["broken"]?.GetValue<bool>() == true,
                    comAnswer["couldNotOpen"]?.GetValue<bool>() == true, timeoutSeconds, ct);
                await AttachReentrancyAsync(comAnswer, full, comAnswer["couldNotOpen"]?.GetValue<bool>() == true,
                                            timeoutSeconds, ct);
                com = Json.Document(comAnswer);
            }
            return AixmlTools.WithBackend(com, choice);
        }

        var reading = await ReadAsync(full, helperAixmlPath, helperViPath, regenerateHelper,
            timeoutSeconds, ct: ct);

        if (reading is null)
            return Json.Error("helperUnavailable",
                "The executability helper could not be generated or run, so nothing is known " +
                "about this VI. That is not a clean bill of health.",
                new { viPath = full });

        var answer = JsonNode.Parse(Json.Object(new
        {
            ok = true,
            viPath = full,
            execState = reading.State,
            broken = reading.Broken,
            couldNotOpen = reading.CouldNotOpen,
            meaning = Meaning(reading.State),
            instance = reading.Instance,
            linkerErrors = reading.LinkerErrors,
            linkerErrorsAvailable = true,
            errors = ErrorsJson(reading),
            errorsRead = reading.Errors is not null && !reading.ErrorsDerived,
            errorsNotReadBecause = ErrorsNotReadBecause(reading),
            errorsDerivedBecause = ErrorsDerivedBecause(reading),
            errorsFromInstance = reading.ErrorsInstance,
            errorsInstanceNote = ErrorsInstanceNote(reading),
            code = reading.Code,
            source = reading.Source,
            note = reading.CouldNotOpen
                ? "The reference never opened, so this says NOTHING about the VI - read code and " +
                  "source. It is reported as -1 rather than 0 precisely so it cannot be mistaken " +
                  "for eBad."
                : reading.Broken
                    ? BrokenNote(reading, "A retarget that breaks the connector pane contract " +
                      "shows up exactly here and nowhere else - callTargets and a clean AIXML " +
                      "export are both green in that state.")
                    : "Executable. This says nothing about whether it does the right thing; it " +
                      "says LabVIEW can run it.",
        }))!.AsObject();

        await AttachInterfaceOverridesAsync(answer, full, reading.Broken, reading.CouldNotOpen,
                                            timeoutSeconds, ct);
        await AttachReentrancyAsync(answer, full, reading.CouldNotOpen, timeoutSeconds, ct);
        return Json.Document(answer);
    }

    /// <summary>
    /// `reentrant` and `reentrancyType` ("shared clones" / "preallocated" / null) as LabVIEW reads
    /// them over ActiveX, on both backends - the check two agents of the 2026-11-11 practice build
    /// could not make (their PowerShell COM bound to nothing) and settled from the file instead. A
    /// read that fails is named in `reentrancyNotReadBecause` and changes nothing else.
    /// </summary>
    private static async Task AttachReentrancyAsync(JsonObject answer, string full, bool couldNotOpen,
                                                    int timeoutSeconds, CancellationToken ct)
    {
        if (couldNotOpen) return;
        try
        {
            var (reentrant, type) = await LabViewCom.ReentrancyAsync(full, timeoutSeconds, ct);
            answer["reentrant"] = reentrant;
            answer["reentrancyType"] = ReentrancyName(reentrant, type);
        }
        catch (LabViewCom.ComException e)
        {
            answer["reentrancyNotReadBecause"] = $"{e.Kind}: {e.Message}";
        }
    }

    /// <summary>NI's `Execution:Reentrancy Type`: 0 shared clones, 1 preallocated; null when not reentrant.</summary>
    internal static string? ReentrancyName(bool reentrant, int type) =>
        !reentrant ? null : type switch { 0 => "shared clones", 1 => "preallocated", _ => $"type {type}" };

    /// <summary>
    /// ONLY A BROKEN VI PAYS FOR THE CLASS CHECK. It is file reads plus, for an interface member
    /// that records no IsStaticMethod, one pylabview read of its pane - no LabVIEW, but not free,
    /// and an executable VI has nothing for it to explain. Shared by both backends' answers.
    /// </summary>
    private static async Task AttachInterfaceOverridesAsync(JsonObject answer, string full, bool broken,
                                                            bool couldNotOpen, int timeoutSeconds,
                                                            CancellationToken ct)
    {
        if (broken)
        {
            var bundle = PyLabview.Locate();
            var report = await InterfaceOverridesAsync(full, async vi => bundle is null
                ? null
                : (await PaneDispatch.ReadAsync(bundle, vi, Rpc.ClampToolWait(timeoutSeconds), ct))
                    ?.DynamicDispatch);
            foreach (var (key, value) in DescribeInterfaceOverrides(report).ToList())
                answer[key] = value?.DeepClone();
            if (bundle is null && report.DispatchUnknown.Count > 0)
                answer["dispatchUnknownWhy"] = PyLabview.NotProvisionedMessage();
        }
        else
        {
            answer["missingInterfaceOverrides"] = null;
            answer["missingInterfaceOverridesReason"] = couldNotOpen
                ? "notChecked: the reference never opened, so nothing is known to explain."
                : "notChecked: the VI is executable.";
        }
    }

    /// <summary>
    /// The pylabview backend's answer: the SAME helper as the grpc route - lvai_exec_state.xml,
    /// composed by our composer and run over LabVIEW's ActiveX server - so linker errors are named
    /// here too. Until 2026-10-12 this read <c>ExecState</c> directly over ActiveX and answered
    /// <c>linkerErrors: null</c> for every VI, broken or not, because ActiveX has no linker-error
    /// property; the direct read is now only the fallback, and the answer then says so.
    /// </summary>
    internal static async Task<string> ExecStateOverComAsync(string viPath, int timeoutSeconds,
                                                             CancellationToken ct)
    {
        ComReading read;
        try { read = await ReadOverComAsync(viPath, timeoutSeconds, ct); }
        catch (LabViewCom.ComException e)
        {
            return Json.Error(e.Kind, e.Message, new { viPath, via = "ActiveX" });
        }
        return ComAnswer(viPath, read);
    }

    /// <summary>The tool's answer for one ActiveX reading - the grpc answer's fields, plus how it was read.</summary>
    internal static string ComAnswer(string viPath, ComReading read)
    {
        var r = read.Reading;
        return Json.Object(new
        {
            ok = true,
            viPath,
            execState = r.State,
            broken = r.Broken,
            couldNotOpen = r.CouldNotOpen,
            meaning = Meaning(r.State),
            instance = r.Instance,
            via = "ActiveX",
            route = read.Route,
            helperViPath = read.HelperViPath,
            linkerErrors = r.LinkerErrorsRead ? r.LinkerErrors : null,
            linkerErrorsAvailable = r.LinkerErrorsRead,
            errors = ErrorsJson(r),
            errorsRead = r.Errors is not null && !r.ErrorsDerived,
            errorsNotReadBecause = r.LinkerErrorsRead ? ErrorsNotReadBecause(r) : read.WhyNoHelper,
            errorsDerivedBecause = ErrorsDerivedBecause(r),
            errorsFromInstance = r.ErrorsInstance,
            errorsInstanceNote = ErrorsInstanceNote(r),
            linkerErrorsUnavailableBecause = read.WhyNoHelper,
            code = r.Code,
            source = r.Source,
            note = r.CouldNotOpen
                ? "The reference never opened, so this says NOTHING about the VI - read code and " +
                  "source. It is reported as -1 rather than 0 precisely so it cannot be mistaken " +
                  "for eBad."
                : r.Broken
                    ? r.LinkerErrorsRead
                        ? BrokenNote(r, "linkerErrors names a missing link (`Missing subVI ...`).")
                        : "eBad: the VI is NOT executable. Its linker errors were NOT read (see " +
                          "linkerErrorsUnavailableBecause): the state came from ActiveX directly, " +
                          "which has no linker-error property."
                    : "Executable, read over ActiveX. This says LabVIEW can run it, not that it " +
                      "does the right thing.",
        });
    }

    /// <summary>How an ActiveX reading was taken.</summary>
    /// <param name="Route">"helper" - the composed helper ran; "direct" - ExecState read over ActiveX.</param>
    /// <param name="WhyNoHelper">Why the direct read was taken, or null when the helper answered.</param>
    internal sealed record ComReading(ExecStateReading Reading, string Route, string? HelperViPath,
                                      string? WhyNoHelper);

    /// <summary>The seams of the ActiveX route - LabVIEW and the composer in production, fakes in a test.</summary>
    internal sealed record ComRoute(
        Func<int, CancellationToken, Task<(string? Vi, string? Problem)>> ComposeHelper,
        Func<string, IReadOnlyList<LabViewCom.Input>, IReadOnlyList<string>, int, CancellationToken,
             Task<LabViewCom.RunResult>> RunHelper,
        Func<string, int, CancellationToken, Task<int>> ReadDirect)
    {
        public static readonly ComRoute Live = new(
            (timeout, ct) => ComposedHelpers.EnsureAsync(HelperAixmlFileName, timeout, ct),
            (vi, inputs, names, timeout, ct) => LabViewCom.RunAsync(vi, inputs, names, 0, timeout, ct),
            LabViewCom.ExecStateAsync);
    }

    /// <summary>The helper's input - the target's path as a string.</summary>
    internal const string HelperInput = "vi path";

    /// <summary>
    /// What is read back after the run: the four indicators, and the INPUT again - the composed
    /// helper is one VI shared by every server process on this LabVIEW, so a second caller can
    /// set its control between our set and our run. A path that came back changed means the
    /// answer may be about another VI, and the reading is then not trusted.
    /// </summary>
    internal static readonly string[] HelperReadBack =
        ["exec state", "linker errors xml", "code", "source", HelperInput];

    /// <summary>
    /// Read back when the helper has them - {LV.VI} Get Errors, added 2026-10-14. Optional, so a
    /// helper that lacks them still gives a trusted state: their absence means "not read".
    /// </summary>
    internal static readonly string[] ErrorsReadBack = ["errors xml", "details xml", "get errors code"];

    /// <summary>
    /// Which copy the helper read - added 2026-11-03 (session-7 report M5). Optional like the
    /// errors: a helper without it still gives a trusted state, with `instance` null.
    /// </summary>
    internal const string InstanceReadBack = "instance";

    /// <summary>Everything asked of the composed helper over ActiveX.</summary>
    internal static readonly string[] ComReadBack = [.. HelperReadBack, .. ErrorsReadBack, InstanceReadBack];

    /// <summary>
    /// The Error List's lines for this VI from the helper's three Get Errors indicators, or null when
    /// they were not read: an indicator missing, Get Errors answering an error of its own, or XML
    /// this cannot parse. Pure.
    /// </summary>
    internal static IReadOnlyList<ErrorListTools.ErrorLine>? ErrorLines(Func<string, string?> read)
    {
        if (read("errors xml") is not { } errors || read("details xml") is not { } details
            || read("get errors code") is not { } code || code.Trim() != "0")
            return null;
        try
        {
            var lines = ErrorListTools.StringArray(errors);
            var explanations = ErrorListTools.StringArray(details);
            return lines.Select((line, i) =>
                new ErrorListTools.ErrorLine(line, i < explanations.Count ? explanations[i] : null)).ToList();
        }
        catch (Exception e) when (e is System.Xml.XmlException or FormatException)
        {
            return null;
        }
    }

    /// <summary>The same for a step a route tool builds as a JsonObject; null when not read.</summary>
    internal static System.Text.Json.Nodes.JsonArray? ErrorsNode(ExecStateReading? r) =>
        r?.Errors is not { } lines
            ? null
            : new System.Text.Json.Nodes.JsonArray(lines.Select(e => (System.Text.Json.Nodes.JsonNode)
                new System.Text.Json.Nodes.JsonObject { ["error"] = e.Error, ["detail"] = e.Detail }).ToArray());

    /// <summary>
    /// A reading whose Error List lines Get Errors refused - worth running the helper a second time
    /// for: a BROKEN VI on any code, and any VI on 1026 (VI Reference is invalid), the parallel miss
    /// of docs/error-list.md §6. The 2026-11-14 end-to-end run answered 1026 repeatedly on
    /// EXECUTABLE VIs, where the retry did not fire. 1073 (the VI is running) is not retried on an
    /// executable VI: a second read answers the same. Pure.
    /// </summary>
    internal static bool NeedsErrorsRetry(ExecStateReading? r) =>
        r is { Errors: null, GetErrorsCode: 1026 } and { CouldNotOpen: false }
        || r is { Broken: true, Errors: null, GetErrorsCode: not null and not 0 };

    /// <summary>
    /// An EXECUTABLE VI whose lines Get Errors refused also after the retries: its Error List is
    /// empty, since LabVIEW runs no VI with an error line (warnings are not read), so `errors` is
    /// [] - marked `ErrorsDerived` - instead of null. Issue #261: a field run on LabVIEW 2026
    /// 64-bit got 1026 for an executable library member with its project active (the project
    /// instance refuses the lines persistently, docs/error-list.md §6), and its acceptance gate
    /// took the null for a failure. A broken VI or one that never opened keeps null. Pure.
    /// </summary>
    internal static ExecStateReading? WithDerivedErrors(ExecStateReading? r) =>
        r is { State: > 0, Errors: null, GetErrorsCode: not null and not 0 }
            ? r with { Errors = [], ErrorsDerived = true }
            : r;

    /// <summary>Said beside `errors` when they were derived from the VI being executable, or null.</summary>
    internal static string? ErrorsDerivedBecause(ExecStateReading r) =>
        r.ErrorsDerived
            ? $"Get Errors answered error {r.GetErrorsCode} instead of the lines; the VI is executable, and " +
              "LabVIEW runs no VI with an Error List error, so `errors` is empty without being read"
            : null;

    /// <summary>The helper's boolean input that forces its own application instance.</summary>
    internal const string OwnInstanceInput = "own instance";

    /// <summary>
    /// A BROKEN VI read in the PROJECT's instance whose lines Get Errors refused with 1026 - also
    /// after the retry. Measured 2026-11-19: with a project active the lines of a broken VI were
    /// refused, and from then on those of a second broken VI in the same project too, while both
    /// read at once with the project closed. Such a reading is worth one more helper run in the
    /// helper's OWN instance. Pure.
    /// </summary>
    internal static bool NeedsOwnInstanceRead(ExecStateReading? r) =>
        r is { Broken: true, Errors: null, GetErrorsCode: 1026, Instance: "project" };

    /// <summary>
    /// The project reading with the error lines of the own-instance reading, marked as such - or
    /// the project reading unchanged when the other copy gave no lines or is not broken (then
    /// its lines would explain nothing about this one). State, linker errors and instance stay
    /// the PROJECT's: that is the copy the IDE edits. Pure.
    /// </summary>
    internal static ExecStateReading WithOwnInstanceErrors(ExecStateReading project, ExecStateReading? own) =>
        own is { Broken: true, Errors: { Count: > 0 } lines }
            ? project with { Errors = lines, ErrorsInstance = own.Instance ?? "own" }
            : project;

    /// <summary>Said beside `errors` when they were read from another copy than the state.</summary>
    internal static string? ErrorsInstanceNote(ExecStateReading r) =>
        r.ErrorsInstance is not { } from || from == r.Instance ? null
        : $"The error lines were read from the helper's {from} instance: the {r.Instance} instance refused " +
          "them (Get Errors error 1026). It is a second copy of the VI loaded WITHOUT the project, so a line " +
          "about something only the project resolves (a library, a project-local callee) can be an " +
          "artefact of that copy - the state above is the project's.";

    /// <summary>Get Errors' own error code, or null when the helper has no such indicator.</summary>
    internal static int? GetErrorsCodeOf(Func<string, string?> read) =>
        int.TryParse(read("get errors code"), System.Globalization.NumberStyles.Integer,
                     System.Globalization.CultureInfo.InvariantCulture, out var code) ? code : null;

    /// <summary>Why `errors` is null for a reading, or null when it is not.</summary>
    internal static string? ErrorsNotReadBecause(ExecStateReading r) =>
        r.Errors is not null ? null
        : r.GetErrorsCode is { } code and not 0
            ? $"Get Errors answered error {code} instead of the Error List's lines"
              + (r.State > 0 ? " - harmless here: the VI is executable, so no error line is missing" : "")
            : r.GetErrorsCode is null
                ? "the helper that ran has no Get Errors step (built before 2026-10-14, or the direct ActiveX fallback)"
                : "the lines could not be parsed";

    /// <summary>The answer's `errors` value: each line with its explanation, or null when not read.</summary>
    internal static object? ErrorsJson(ExecStateReading r) =>
        r.Errors?.Select(e => new { error = e.Error, detail = e.Detail }).ToList();

    /// <summary>One helper run at a time in this process - its control is the only input it has.</summary>
    private static readonly SemaphoreSlim HelperGate = new(1, 1);

    /// <summary>
    /// Failures that end the call rather than falling back to the direct read: LabVIEW is not
    /// there to read anything from, or a COM call hung behind a dialog - a direct read would
    /// wait behind the same dialog.
    /// </summary>
    private static bool Fatal(LabViewCom.ComException e) =>
        e.Kind is "labviewNotRunning" or "comCallTimedOut" or "activeXNotRegistered" or "notWindows";

    /// <summary>One VI's executability over ActiveX, through the composed helper where it runs.</summary>
    internal static Task<ComReading> ReadOverComAsync(string viPath, int timeoutSeconds, CancellationToken ct) =>
        LabViewCom.NotReady() is { } why
            ? throw new LabViewCom.ComException("labviewNotRunning", why)
            : ReadOverComAsync(viPath, timeoutSeconds, ComRoute.Live, ct);

    /// <summary>
    /// The helper first; the direct ActiveX read only when the helper could not be composed, did
    /// not run, or answered something this cannot trust. Throws <see cref="LabViewCom.ComException"/>
    /// only when nothing could be read at all - a VI LabVIEW refused to open is a reading (-1).
    /// </summary>
    internal static async Task<ComReading> ReadOverComAsync(string viPath, int timeoutSeconds,
                                                            ComRoute route, CancellationToken ct)
    {
        var full = Path.GetFullPath(viPath);
        var (helper, problem) = await route.ComposeHelper(timeoutSeconds, ct);
        string why;
        if (helper is null)
            why = "the lvai_exec_state helper could not be composed: " + problem;
        else
        {
            await HelperGate.WaitAsync(ct);
            try
            {
                var run = await route.RunHelper(helper, [new LabViewCom.Input(HelperInput, full, full)],
                                                ComReadBack, timeoutSeconds, ct);
                var (reading, notTrusted) = FromHelperRun(run, full);
                // A BROKEN VI WHOSE LINES GET ERRORS REFUSED IS ASKED ONCE MORE. Measured 2026-10-14:
                // with several composer-route calls in parallel, Get Errors answered 1026 (VI
                // Reference is invalid) on a reference the same helper run had just read the state
                // through - 3 of about 17 such calls, never one alone. The state stands either way;
                // the retry is for the lines.
                if (NeedsErrorsRetry(reading))
                {
                    var again = await route.RunHelper(helper, [new LabViewCom.Input(HelperInput, full, full)],
                                                      ComReadBack, timeoutSeconds, ct);
                    if (FromHelperRun(again, full).Reading is { Errors: not null } retried)
                        reading = retried;
                }
                // ...AND IN THE HELPER'S OWN INSTANCE when the project's still refuses them
                if (NeedsOwnInstanceRead(reading))
                {
                    var own = await route.RunHelper(helper,
                        [new LabViewCom.Input(HelperInput, full, full), new LabViewCom.Input(OwnInstanceInput, true, "true")],
                        ComReadBack, timeoutSeconds, ct);
                    reading = WithOwnInstanceErrors(reading!, FromHelperRun(own, full).Reading);
                }
                reading = WithDerivedErrors(reading);
                if (reading is not null) return new ComReading(reading, "helper", helper, null);
                why = notTrusted!;
            }
            catch (LabViewCom.ComException e) when (!Fatal(e))
            {
                why = $"the composed helper did not run ({e.Kind}): {e.Message}";
            }
            finally { HelperGate.Release(); }
        }

        try
        {
            var state = await route.ReadDirect(full, timeoutSeconds, ct);
            return new ComReading(new ExecStateReading(state, "", 0, "", LinkerErrorsRead: false,
                                                       Instance: "main"),
                                  "direct", helper, why);
        }
        // the -1 contract holds on this route too: a VI LabVIEW refused to open is "could not
        // look", with LabVIEW's code and text, never eBad
        catch (LabViewCom.ComException e) when (e.Kind == LabViewCom.ViNotOpened)
        {
            return new ComReading(new ExecStateReading(-1, "", LabViewCom.ErrorCodeOf(e.Message),
                                                       e.Message.TrimEnd('.'), LinkerErrorsRead: false),
                                  "direct", helper, why);
        }
    }

    /// <summary>
    /// The helper's answer as a reading, or null with the reason it is not trusted. Pure, so the
    /// rules are tested without LabVIEW: a helper that is itself broken, did not finish, could
    /// not be set, could not be read, or came back holding another caller's path is no answer.
    /// </summary>
    internal static (ExecStateReading? Reading, string? NotTrusted) FromHelperRun(
        LabViewCom.RunResult run, string viPath)
    {
        if (run.ExecState == 0)
            return (null, "the composed lvai_exec_state helper is itself not executable (execState 0)");
        if (run.SetProblems.Count > 0)
            return (null, "LabVIEW refused the helper's input: " + string.Join("; ", run.SetProblems));
        if (!run.Finished)
            return (null, "the composed helper did not finish within the budget and was aborted");

        var values = run.Values.GroupBy(v => v.Name, StringComparer.Ordinal)
                               .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        string? Read(string name) =>
            values.TryGetValue(name, out var v) && v.Problem is null ? v.Value : null;

        var unread = HelperReadBack.Where(n => Read(n) is null).ToList();
        if (unread.Count > 0)
            return (null, "the helper's answer could not be read back: " + string.Join(", ", unread));
        if (!string.Equals(Read(HelperInput), viPath, StringComparison.Ordinal))
            return (null, "the helper's input changed during the run - another caller was using " +
                          "the same helper VI - so its answer may be about a different VI");
        if (!int.TryParse(Read("exec state"), System.Globalization.NumberStyles.Integer,
                          System.Globalization.CultureInfo.InvariantCulture, out var state))
            return (null, $"the helper answered an exec state that is not a number: '{Read("exec state")}'");

        // LF, as the grpc route answers: over ActiveX the same flattened XML arrives with CRLF line
        // ends (measured 2026-10-12 on one VI, both backends), and a parser written for one
        // backend must read the other
        return (new ExecStateReading(
            state,
            Read("linker errors xml")!.ReplaceLineEndings("\n"),
            int.TryParse(Read("code"), System.Globalization.NumberStyles.Integer,
                         System.Globalization.CultureInfo.InvariantCulture, out var code) ? code : 0,
            Read("source")!.ReplaceLineEndings("\n"),
            Errors: ErrorLines(Read),
            GetErrorsCode: GetErrorsCodeOf(Read),
            Instance: InstanceOf(Read(InstanceReadBack))), null);
    }

    /// <summary>
    /// The note for an eBad reading. With the Error List's lines read, they ARE the diagnosis - a
    /// loose wire, an unwired required input, a type conflict - which `linkerErrors` never names: for
    /// a VI broken in its own diagram LabVIEW's linker text is only "The VI is not executable",
    /// measured 2026-10-14 on an Add with one input unwired.
    /// </summary>
    internal static string BrokenNote(ExecStateReading r, string otherwise) =>
        r.Errors is { Count: > 0 } lines
            ? $"eBad: the VI is NOT executable. LabVIEW's Error List says: {lines[0].Error}" +
              (lines.Count > 1 ? $" (and {lines.Count - 1} more under `errors`)" : "") +
              ". Each `errors` entry is a line of the Error List with its explanation - fix THAT " +
              "rather than regenerating blind."
            : r.Errors is not null
                ? "eBad: the VI is NOT executable, and the Error List has no line for the VI ITSELF - " +
                  "the cause is in a subVI or a missing link. " + otherwise
                : "eBad: the VI is NOT executable. The Error List's lines were NOT read (errorsRead " +
                  "false); lvai_error_list reads them for a VI open in LabVIEW. " + otherwise;

    // ------------------------------------------------------------------ missing interface overrides

    /// <summary>One interface method the owning class does not override.</summary>
    internal sealed record MissingOverride(string Interface, string Member, bool? MustOverride);

    /// <summary>One interface member whose dispatch could not be read, so it was not judged.</summary>
    internal sealed record DispatchUnknownMember(string Interface, string Member, string Why);

    /// <summary>What the file-only check of a broken VI's owning class found.</summary>
    /// <param name="Missing">Null when nothing could be checked - <see cref="Reason"/> says why.</param>
    internal sealed record InterfaceOverrideReport(
        string? OwningClass, IReadOnlyList<string> InterfacesChecked,
        IReadOnlyList<MissingOverride>? Missing, IReadOnlyList<DispatchUnknownMember> DispatchUnknown,
        IReadOnlyList<string> UnresolvedLinks, string? Reason);

    /// <summary>
    /// WHICH INTERFACE METHODS A BROKEN VI'S CLASS DOES NOT OVERRIDE, read from the FILES.
    ///
    /// WHY. Measured 2026-09-15 on a cold build (docs/cold-build-filterbench.md section 2): a class
    /// implementing an interface whose override had not been written yet had a method answer
    /// execState 0 while every file-level check was green - and the broken VI does not name the
    /// cause, because the fault belongs to the CLASS, not to the VI. The same VI went 0 to 1 the
    /// moment the override landed. So a broken class member is the moment to look.
    ///
    /// HOW. The owning class is the .lvclass beside the VI (or up to two folders up) that lists
    /// it. Its parent links are classified by opening each linked file (LvClass.Read - the URL is
    /// relative to the .lvclass treated as a directory). For every INTERFACE, and every interface
    /// that one inherits, each VI member's dispatch comes from the interface file's
    /// `NI.ClassItem.IsStaticMethod` where recorded, else from the member's own connector pane
    /// (<paramref name="paneDispatch"/>, the pylabview read lvai_describe_class uses).
    /// `NI.ClassItem.Flags` is NOT read: it is not a dispatch field (CLAUDE.md). A dynamic member
    /// that neither the class nor an ancestor CLASS implementing the same interface lists by name
    /// is missing; a member whose dispatch cannot be read goes to DispatchUnknown and is never
    /// called missing.
    ///
    /// A CANDIDATE, NOT A VERDICT, and the reason is NI's own example: `Prying Tool.lvclass` in
    /// examples\Object-Oriented Programming\Basic Interfaces implements `Lever` and does not
    /// override its dynamic `Multiply Force.vi` (read 2026-10-12 from the files; whether LabVIEW
    /// calls Prying Tool broken was not measured). `mustOverride` reports the interface's own
    /// `NI.ClassItem.MustOverride` for the member - null where it is not recorded.
    /// </summary>
    internal static async Task<InterfaceOverrideReport> InterfaceOverridesAsync(
        string viPath, Func<string, Task<bool?>> paneDispatch)
    {
        var owner = AfOverrideTools.OwningClass(Path.GetFullPath(viPath));
        if (owner is null)
            return new(null, [], null, [], [],
                "notAClassMember: no .lvclass beside the VI or up to two folders up lists it.");
        return await InterfaceOverridesOfClassAsync(owner, paneDispatch);
    }

    /// <summary>
    /// The same check for a CLASS rather than for one of its VIs - what lvai_set_class_interfaces
    /// answers after it linked an interface, when the overrides are exactly what is still owed.
    /// </summary>
    internal static async Task<InterfaceOverrideReport> InterfaceOverridesOfClassAsync(
        LvClass.ClassInfo owner, Func<string, Task<bool?>> paneDispatch)
    {
        if (owner.IsInterface)
            return new(owner.Path, [], null, [], [],
                "ownerIsAnInterface: an interface implements nothing, so it overrides nothing.");

        // The owning class and every ancestor CLASS - an override inherited from an ancestor that
        // implements the same interface satisfies it.
        var chain = new List<LvClass.ClassInfo> { owner };
        var seenClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { owner.Path };
        var current = owner;
        while (current.BaseClass?.ResolvedPath is { Length: > 0 } parent
               && File.Exists(parent) && seenClasses.Add(Path.GetFullPath(parent)))
        {
            try { current = LvClass.Read(parent); }
            catch (Exception e) when (e is InvalidDataException or System.Xml.XmlException or IOException)
            { break; }
            chain.Add(current);
        }

        var unresolved = owner.ParentLinks.Where(l => l.Kind == LvClass.ParentLink.Unresolved)
            .Select(l => $"{l.Name}: {l.ResolvedPath}").ToList();

        // Every interface reachable from the class's own interface links.
        var queue = new Queue<LvClass.ParentLink>(owner.Interfaces);
        var interfaces = new List<LvClass.ClassInfo>();
        var seenInterfaces = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (queue.Count > 0)
        {
            var link = queue.Dequeue();
            if (link.ResolvedPath is not { Length: > 0 } path || !seenInterfaces.Add(path)) continue;
            LvClass.ClassInfo info;
            try { info = LvClass.Read(path); }
            catch (Exception e) when (e is InvalidDataException or System.Xml.XmlException or IOException)
            {
                unresolved.Add($"{link.Name}: {path} could not be read ({e.Message})");
                continue;
            }
            interfaces.Add(info);
            foreach (var inherited in info.Interfaces) queue.Enqueue(inherited);
        }

        if (interfaces.Count == 0)
            return new(owner.Path, [], null, [], unresolved,
                unresolved.Count == 0
                    ? "noInterfaces: the class implements no interface."
                    : "noReadableInterfaces: every interface link is unresolved - see unresolvedInterfaceLinks.");

        var missing = new List<MissingOverride>();
        var unknown = new List<DispatchUnknownMember>();
        foreach (var iface in interfaces)
        {
            var overridden = chain
                .Where(c => ReferenceEquals(c, owner) || c.Interfaces.Any(i => string.Equals(
                    i.ResolvedPath, iface.Path, StringComparison.OrdinalIgnoreCase)))
                .SelectMany(c => c.Members).Select(m => m.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var member in iface.Members.Where(m => m.Type == "VI"))
            {
                var memberPath = LvClass.MemberPath(iface.Path, member.Url)
                                 ?? Path.GetFullPath(Path.Combine(iface.Path, member.Url));
                var dynamic = member.DynamicDispatch
                              ?? (File.Exists(memberPath) ? await paneDispatch(memberPath) : null);
                if (dynamic is null)
                {
                    unknown.Add(new(iface.ClassName + ".lvclass", member.Name,
                        File.Exists(memberPath)
                            ? "the interface records no IsStaticMethod and the member's connector " +
                              "pane could not be read"
                            : $"the member's file is not there: {memberPath}"));
                    continue;
                }
                if (dynamic == false || overridden.Contains(member.Name)) continue;
                missing.Add(new(iface.ClassName + ".lvclass", member.Name,
                                MustOverride(iface.Path, member.Name)));
            }
        }

        return new(owner.Path, [.. interfaces.Select(i => i.Path)], missing, unknown, unresolved,
                   null);
    }

    /// <summary>The interface's own `NI.ClassItem.MustOverride` for a member, or null.</summary>
    private static bool? MustOverride(string interfacePath, string memberName)
    {
        try
        {
            var item = XmlFile.Load(interfacePath).Descendants("Item")
                .FirstOrDefault(i => string.Equals((string?)i.Attribute("Name"), memberName,
                                                   StringComparison.OrdinalIgnoreCase));
            var value = item?.Elements("Property")
                .FirstOrDefault(p => (string?)p.Attribute("Name") == "NI.ClassItem.MustOverride")
                ?.Value;
            return value is null
                ? null
                : string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is System.Xml.XmlException or IOException) { return null; }
    }

    /// <summary>The report as the answer's fields.</summary>
    internal static JsonObject DescribeInterfaceOverrides(InterfaceOverrideReport report) => new()
    {
        ["owningClass"] = report.OwningClass,
        ["interfacesChecked"] =
            new JsonArray([.. report.InterfacesChecked.Select(i => (JsonNode)i)]),
        ["missingInterfaceOverrides"] = report.Missing is null
            ? null
            : new JsonArray([.. report.Missing.Select(m => (JsonNode)new JsonObject
            {
                ["interface"] = m.Interface,
                ["member"] = m.Member,
                ["mustOverride"] = m.MustOverride,
            })]),
        ["dispatchUnknown"] = new JsonArray([.. report.DispatchUnknown.Select(u =>
            (JsonNode)new JsonObject
            {
                ["interface"] = u.Interface,
                ["member"] = u.Member,
                ["why"] = u.Why,
            })]),
        ["unresolvedInterfaceLinks"] =
            new JsonArray([.. report.UnresolvedLinks.Select(l => (JsonNode)l)]),
        ["missingInterfaceOverridesReason"] = report.Reason,
        ["missingInterfaceOverridesNote"] = report.Missing is { Count: > 0 }
            ? "A MISSING OVERRIDE ALONE BROKE EVERY MEMBER OF ITS CLASS in this repository's " +
              "measurements (docs/cold-build-filterbench.md section 2), and the broken VI does " +
              "not name it, because the fault is the class's. Create the override with " +
              "lvai_create_override (parentMethod \"<Interface>.lvclass:<Method>.vi\"; " +
              "lvai_add_class_method when its body is authored in AIXML) and read execState " +
              "again. A candidate, not a verdict: " +
              "NI's own Basic Interfaces example has Prying Tool implement Lever without " +
              "overriding Multiply Force.vi; `mustOverride` is the interface's own flag."
            : null,
    };

    /// <summary>Human-readable name for an Execution:State value.</summary>
    internal static string Meaning(int state) => state switch
    {
        < 0 => "the reference never opened - not a verdict about the VI",
        0 => "eBad - not executable",
        1 => "eIdle - executable, not running",
        2 => "eRunTopLevel - running as a top-level VI",
        3 => "eRunning - running as a subVI",
        _ => $"unknown state {state}",
    };

    /// <summary>
    /// Reads one VI's executability, or null when the helper itself could not be made to run.
    /// Null is deliberately distinct from a reading of 0: "no measurement" is not "broken".
    /// </summary>
    internal async Task<ExecStateReading?> ReadAsync(
        string viPath, string? helperAixmlPath, string? helperViPath, bool regenerateHelper,
        int timeoutSeconds, CancellationToken ct)
    {
        // a route on pylabview reads it as lvai_exec_state does there: the composed helper over
        // ActiveX, linker errors included, and the direct ActiveX read only as its fallback.
        // A VI LabVIEW REFUSED TO OPEN is a reading - CouldNotOpen, with LabVIEW's code and text -
        // not a missing one: as null it reached the caller as "could not be read", and a composed
        // test LabVIEW refused as Error 74 came back with no reason (bug report of 2026-10-12).
        // Measured 2026-10-12, interleaved on one LabVIEW: a median 67 ms per call through the
        // helper against 20 ms direct on an intact caller (grpc: 68 ms), and 178 ms against 119 ms
        // on one whose subVI was missing (grpc: 171 ms) - where the cause is what a route needs.
        // Composing the helper costs about 1.1 s, once per parts change.
        if (AixmlBackend.InEffect == AixmlBackend.PyLabview)
        {
            try
            {
                return (await (ComRouteOverride is { } route
                    ? ReadOverComAsync(viPath, timeoutSeconds, route, ct)
                    : ReadOverComAsync(viPath, timeoutSeconds, ct))).Reading;
            }
            catch (LabViewCom.ComException) { return null; }
        }

        try
        {
            var aixml = helperAixmlPath ?? (StatusTools.ScriptsDirectory() is { } scripts
                ? Path.Combine(scripts, HelperAixmlFileName)
                : null);
            if (aixml is null || !File.Exists(aixml)) return null;

            var helperVi = helperViPath ?? Path.Combine(
                AixmlBackend.HelperFolder(), "lvai_exec_state.vi");
            if (Path.GetDirectoryName(helperVi) is { Length: > 0 } directory)
                Directory.CreateDirectory(directory);

            if ((regenerateHelper || HelperCache.NeedsRebuild(aixml, helperVi)) &&
                await GenerateHelperAsync(aixml, helperVi, timeoutSeconds, ct: ct) is not null)
                return null;

            async Task<ExecStateReading?> RunOnce()
            {
                var answer = await new RunTools(connection).RunViAndReadValuesAsync(
                    helperVi,
                    new JsonObject { ["vi path"] = Path.GetFullPath(viPath) }.ToJsonString(),
                    includeRawXml: false, helperViPath: null, helperAixmlPath: null,
                    regenerateHelper: false, timeoutSeconds, ct: ct);

                if (JsonNode.Parse(answer) is not JsonObject payload ||
                    payload["values"] is not JsonObject values)
                    return null;

                var state = Value(values, "exec state");
                if (state is null || !int.TryParse(state, out var parsed)) return null;

                return new ExecStateReading(
                    parsed,
                    Value(values, "linker errors xml") ?? "",
                    int.TryParse(Value(values, "code"), out var code) ? code : 0,
                    Value(values, "source") ?? "",
                    Errors: ErrorLines(name => Value(values, name)),
                    GetErrorsCode: GetErrorsCodeOf(name => Value(values, name)),
                    Instance: InstanceOf(Value(values, InstanceReadBack)));
            }

            // the same retry as the ActiveX route: measured 2026-10-14 on this route too - a grpc
            // convert issued beside six composer-route calls came back eBad with its lines unread
            var reading = await RunOnce();
            if (NeedsErrorsRetry(reading) && await RunOnce() is { Errors: not null } retried)
                reading = retried;
            return WithDerivedErrors(reading);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return null;
        }
    }

    private static string? Value(JsonObject values, string name) =>
        values[name] is JsonObject entry ? entry["value"]?.GetValue<string>() : null;

    /// <summary>The helper's `instance` answer, or null for a helper that has none (or answers nonsense).</summary>
    internal static string? InstanceOf(string? text) =>
        text?.Trim() is "project" or "own" ? text.Trim() : null;

    private async Task<string?> GenerateHelperAsync(
        string aixml, string helperVi, int timeoutSeconds, CancellationToken ct)
    {
        var validation = await connection.InvokeAsync((c, t) =>
            c.ValidateAIXMLAsync(new ValidateAIXMLRequest { AiXMLFilePath = aixml },
                deadline: Rpc.Deadline(timeoutSeconds), cancellationToken: t).ResponseAsync, ct);

        if (validation.ErrorCode != 0)
            return Json.Error("helperAixmlInvalid",
                $"The helper AIXML at '{aixml}' does not validate: {validation.ErrorMessage}",
                new { aiXmlPath = Path.GetFullPath(aixml), errorCode = validation.ErrorCode });

        var generation = await connection.InvokeAsync((c, t) =>
            c.ConvertAIXMLToVIAsync(new ConvertAIXMLToVIRequest
            {
                AiXMLFilePath = aixml,
                ViPath = helperVi,
                OpenVI = false,
            }, deadline: Rpc.Deadline(timeoutSeconds), cancellationToken: t).ResponseAsync, ct);

        if (generation.ErrorCode == 0 && File.Exists(helperVi)) return null;

        return Json.Error("helperGenerationFailed",
            $"Could not generate the helper VI at '{helperVi}': {generation.ErrorMessage}",
            new { helperViPath = helperVi, errorCode = generation.ErrorCode });
    }
}
