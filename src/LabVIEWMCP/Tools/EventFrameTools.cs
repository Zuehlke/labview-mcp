using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Lvai;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// lvai_add_event_frame - a frame for user events ALREADY REGISTERED, added to an EXISTING Event
/// Structure: the most common DQMH change (handle another module's broadcast), and the gap report
/// of 2026-12-14's item 3.2. An AIXML edit is a full regeneration that loses a supplied panel; this
/// keeps everything.
///
/// THE ROUTE IS DQMH'S OWN, measured 2026-12-15. Delacor's `Script Main VI.vi` adds a request's frame
/// with `{LV.EventStructure}` Add Frame and then SetHandledEvents, whose DynamicEvents rows carry
/// `Event Type` User Event (66) and an `Event Registration Index`. That index is the EventSpec's
/// dynIndex - the PREORDER position of the event in the registration (a cluster of user events
/// counts, then each element): GetHandledEvents answered 3 for DQMH Main.vi's Show Panel frame,
/// whose heap dynIndex is 3, and SetHandledEvents with 2 and 4 on Caraya's Test Properties Report
/// (Events).vi registered the first and third element of its five-event cluster. So the index is
/// read from the FILE (pylv-event-frame.py plan, the composer's own preorder), never guessed.
///
/// THREE STEPS. (1) plan, no LabVIEW: which structure, which indexes, which tunnels. (2) the
/// composed helper (lvai_add_event_frame.xml) over ActiveX: Add Frame, SetHandledEvents, a
/// pass-through wire for each output an existing frame feeds straight from an input, Save.
/// (3) only when needed, the file: Use Default if Unwired on an output with no such input - a frame
/// leaving it unwired is "Missing assignment to tunnel" (measured on Caraya's VI before the
/// pass-throughs) and the flag is not a VI Server property (issue #237). Then lvai_exec_state.
///
/// SCRIPTED WIRES ARE FOLLOWED BY A LAYOUT (CLAUDE.md, the user's rule of 2026-11-12): when a
/// pass-through was wired, DiagramCleanup runs - and leaves a DQMH Main.vi alone, whose layout is
/// Delacor's (`notLaidOut.reason: dqmhMain`). A frame with no scripted wire is not laid out.
/// </summary>
[McpServerToolType]
internal sealed class EventFrameTools(LvaiConnection connection)
{
    internal const string HelperAixmlFileName = "lvai_add_event_frame.xml";
    internal const string PlanScript = "pylv-event-frame.py";

    [McpServerTool(Name = "lvai_add_event_frame", Destructive = true, OpenWorld = true,
                   Title = "Add an event frame to an existing Event Structure")]
    [Description("""
        Edit IN PLACE: add a frame to an EXISTING VI's Event Structure - for a FRONT-PANEL event
        (`"Send": Value Change`, `"List": Double Click`), one of the VI (`<This VI>: Panel Close?`),
        or user events its registration ALREADY carries, DQMH's commonest change (another module's
        broadcast) - and save the VI. Panel, layout, icon and every other frame are kept; nothing is
        regenerated. A front-panel event needs no registration; its control must be on the panel,
        not inside a cluster, and its terminal stays where it is (read the new value from the Event
        Data Node's NewVal). Name each event as the frame selector does; a user event is `Cluster.Event` (`Account Manager Request
        Events.Stop Module`; a cluster of user events numbers its elements after itself), or by its
        last segment when unique. Several events go into ONE frame, a filter event (`Panel Close?`)
        never beside a notify event (`filterWithNotify`). Refused by name, nothing
        edited: an event not registered (`eventNotRegistered`, with what each structure carries), one
        handled already (`alreadyHandled`), several structures carrying them (`ambiguousStructure`:
        pass `structure`). Registering a NEW source is not this tool's.
        The frame gets the Event Data Node (every field) and a pass-through wire for each output
        tunnel that existing frames feed straight from an input; an output with neither that nor
        Use Default if Unwired gets the flag in the file (`useDefaultSet`) - that step needs the VI
        out of memory and is refused up front (`viInMemory`) when LabVIEW holds it. Laid out
        when a pass-through was wired (`cleanUpDiagram`), never a DQMH Main.vi (`laidOut`).
        Verified by lvai_exec_state (`execState`). Saved through LabVIEW: in a project pinned to an
        older LabVIEW follow `saveVersionCheck`.
        """)]
    public async Task<string> AddEventFrameAsync(
        [Description("Absolute path of the .vi. It is SAVED in place on success.")]
        string viPath,
        [Description("""
            The events the new frame handles: a JSON array of names, `["Module Broadcast
            Events.Status Updated"]` or `["\"Send\": Value Change"]`, or one name. `<...>` and
            `: User Event` are accepted.
            """)]
        string events,
        [Description("The frame the new one goes after (0-based, as the structure lists them); default the last.")]
        int? afterFrame = null,
        [Description("The Event Structure's uid, from `structures` of a refusal - only when several carry the events.")]
        string? structure = null,
        [Description("Edit a VI that is already NOT EXECUTABLE (refused as `brokenBefore` otherwise)")]
        bool allowBroken = false,
        [Description("Local budget in seconds")]
        int timeoutSeconds = 300,
        CancellationToken ct = default) =>
        await BackendRoute.WithBackendAsync(null, "lvai_add_event_frame", () => Rpc.GuardAsync(async () =>
        {
            var full = Path.GetFullPath(viPath);
            if (!File.Exists(full))
                return Json.Error("viNotFound", $"No file at '{full}'.", new { viPath = full });
            if (!Path.GetExtension(full).Equals(".vi", StringComparison.OrdinalIgnoreCase))
                return Json.Error("targetIsNotAVi", $"'{Path.GetFileName(full)}' is not a .vi.", new { viPath = full });
            if (!BackendRoute.OnPyLabview)
                return Json.Error("pylabviewOnly",
                    "lvai_add_event_frame runs on the pylabview backend only: its plan reads the file and its " +
                    "helper is composed.", new { viPath = full });
            if (EventNames(events) is not { Count: > 0 } names)
                return Json.Error("noEvents",
                    "Name at least one event: a JSON array of names, or one name.", new { events });
            if (PyLabview.Locate() is not { } bundle)
                return Json.Error("pylabviewNotAvailable", "The bundled pylabview interpreter was not found.");
            if (StatusTools.ScriptsDirectory() is not { } scripts)
                return Json.Error("noScriptsDirectory", "No scripts folder next to the exe (pylv_status: scriptsDirectory).");

            var total = Stopwatch.StartNew();
            var steps = new JsonArray();

            // 1. THE PLAN, from the file
            string[] planArgs = ["plan", full, JsonSerializer.Serialize(names)];
            if (afterFrame is { } a) planArgs = [.. planArgs, "--after", a.ToString(System.Globalization.CultureInfo.InvariantCulture)];
            if (structure is { Length: > 0 }) planArgs = [.. planArgs, "--structure", structure];
            var planStep = await EventStructureTools.RunScriptAsync(bundle, scripts, PlanScript, planArgs, "plan",
                                                                   timeoutSeconds, ct);
            steps.Add(planStep);
            if (ParsePlan(planStep["stdout"]?.GetValue<string>()) is not { } plan)
                return Json.Error("planFailed", "The VI could not be read - see the plan step's stderr.",
                                  new { viPath = full, steps });
            if (plan["ok"]?.GetValue<bool>() is not true)
            {
                plan["viPath"] = full;
                plan["errorKind"] = plan["error"]?.DeepClone();
                plan.Remove("error");
                plan["edited"] = false;
                return plan.ToJsonString(Json.Answer);
            }

            var useDefault = Strings(plan["useDefault"]);
            if (useDefault.Count > 0
                && await new StaleInMemoryGuard(connection).ReadingAsync(10, ct) is { Read: true } reading
                && reading.Held.ContainsKey(full))
                return Json.Error("viInMemory",
                    "LabVIEW holds this VI, and its new frame needs Use Default if Unwired on an output tunnel - " +
                    "a flag written in the FILE, which LabVIEW's copy would overwrite. Close the VI (or its " +
                    "project: lvai_close_active_project) and call again. Nothing was edited.",
                    new { viPath = full, useDefault = plan["useDefault"]?.DeepClone(), plan });

            // broken before: the frame's own effect could not be told from the break that was there
            // first (2026-12-16: copies with unresolved subVIs were edited and saved)
            if (!allowBroken
                && InPlaceEditTools.BrokenBeforeRefusal(
                    [new InPlaceEditTools.SavedFileState(full, await new ExecStateTools(connection).ReadAsync(full, helperAixmlPath: null, helperViPath: null, regenerateHelper: false, timeoutSeconds, ct: ct))], allowBroken) is { } brokenRefusal)
                return brokenRefusal;

            // 2. THE LabVIEW STEP
            var aixml = Path.Combine(scripts, HelperAixmlFileName);
            if (!File.Exists(aixml))
                return Json.Error("helperNotFound", $"No helper AIXML at '{aixml}'.");
            var helperVi = await BackendRoute.ComposedHelperAsync(aixml, timeoutSeconds, ct);
            var pairs = plan["passThrough"]?.AsArray().Select(p => p!.AsArray()).ToList() ?? [];
            var inputs = new JsonObject
            {
                ["VI Path"] = full,
                ["Selectors"] = ArrayXml("Selectors", "String", Strings(plan["selectorsBefore"])),
                ["After Frame"] = plan["after"]!.GetValue<int>().ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Registration Indexes"] = ArrayXml("Registration Indexes", "I32",
                    plan["events"]!.AsArray().Select(e => e!["registrationIndex"]!.GetValue<int>().ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList()),
                ["Control Names"] = ArrayXml("Control Names", "String", Field(plan["controlEvents"], "control")),
                ["Control Events"] = ArrayXml("Control Events", "String", Field(plan["controlEvents"], "event")),
                ["VI Events"] = ArrayXml("VI Events", "String", Field(plan["viEvents"], "event")),
                ["Pass From"] = ArrayXml("Pass From", "I32", pairs.Select(p => p[0]!.ToString()).ToList()),
                ["Pass To"] = ArrayXml("Pass To", "I32", pairs.Select(p => p[1]!.ToString()).ToList()),
            };
            var runJson = await new RunTools(connection).RunViAndReadValuesAsync(helperVi, inputs.ToJsonString(),
                timeoutSeconds: timeoutSeconds, backend: AixmlBackend.PyLabview, ct: ct, nativeValues: true,
                includeXml: false);
            if (BackendRoute.RunRefusal(runJson) is { } refusal)
                return Json.Error(refusal, "The composed helper did not run over ActiveX. Nothing was edited.",
                                  new { viPath = full, helperViPath = helperVi, answer = JsonNode.Parse(runJson) });
            var values = JsonNode.Parse(runJson)?["values"] as JsonObject;
            var outcome = HelperOutcome(values);
            steps.Add(new JsonObject { ["step"] = "labview", ["helperViPath"] = helperVi, ["outcome"] = outcome.ToJson() });
            if (outcome.Kind is { } kind)
                return Json.Error(kind, outcome.Note, new { viPath = full, edited = outcome.Saved, plan, steps });

            // 3. THE FILE STEP, only for an output tunnel with neither a pass-through nor the flag
            JsonArray useDefaultSet = [];
            if (useDefault.Count > 0)
            {
                var fileStep = await UseDefaultAsync(bundle, scripts, full, useDefault, timeoutSeconds, ct);
                steps.Add(fileStep);
                if (fileStep["ok"]?.GetValue<bool>() is not true)
                    return Json.Error(fileStep["errorKind"]?.GetValue<string>() ?? "useDefaultNotSet",
                        "The frame is in and saved, and Use Default if Unwired could not be set on " +
                        string.Join(", ", useDefault) + " - the VI stays broken until it is set in the IDE.",
                        new { viPath = full, edited = true, plan, steps });
                useDefaultSet = fileStep["useDefaultSet"]!.AsArray();
            }

            // SCRIPTED WIRES ARE ALWAYS FOLLOWED BY A LAYOUT (the user's rule of 2026-11-12): the
            // pass-through wires came from Connect Wire. DiagramCleanup leaves a DQMH Main.vi alone
            // (its layout is Delacor's); a frame with no scripted wire is not laid out at all.
            JsonObject? cleaned = null;
            if ((plan["passThrough"] as JsonArray)?.Count > 0)
            {
                cleaned = await new DiagramCleanup(connection).RunAsync(
                    full, AixmlBackend.InEffect, timeoutSeconds, ct);
                steps.Add(cleaned.DeepClone());
            }
            var laidOut = cleaned?["ok"]?.GetValue<bool>() == true && cleaned["skipped"]?.GetValue<bool>() != true;
            var notLaidOut = laidOut ? null
                : cleaned is null
                    ? new JsonObject { ["reason"] = "skipped", ["note"] = "No wire was scripted (no pass-through tunnel), so nothing was laid out; lvai_layout_diagram on request." }
                    : cleaned["skipped"]?.GetValue<bool>() == true
                        ? new JsonObject { ["reason"] = "dqmhMain", ["note"] = cleaned["note"]?.DeepClone() }
                        : new JsonObject { ["reason"] = "layoutFailed", ["note"] = cleaned["note"]?.DeepClone() };

            var stateJson = await new ExecStateTools(connection).ExecStateAsync(full, timeoutSeconds: timeoutSeconds, ct: ct);
            var state = JsonNode.Parse(stateJson)?.AsObject();
            var executable = state?["execState"]?.GetValue<int>() == 1;
            var answer = new JsonObject
            {
                ["ok"] = executable,
                ["errorKind"] = executable ? null : "notExecutable",
                ["viPath"] = full,
                ["edited"] = true,
                ["structure"] = plan["structure"]?.DeepClone(),
                ["newFrame"] = outcome.NewFrame,
                ["events"] = plan["events"]?.DeepClone(),
                ["controlEvents"] = plan["controlEvents"]?.DeepClone(),
                ["viEvents"] = plan["viEvents"]?.DeepClone(),
                ["selectorsAfter"] = outcome.SelectorsAfter,
                ["passThrough"] = plan["passThrough"]?.DeepClone(),
                ["useDefaultSet"] = useDefaultSet.DeepClone(),
                ["execState"] = state?["execState"]?.DeepClone(),
                ["errors"] = executable ? null : state?["errors"]?.DeepClone(),
                ["laidOut"] = laidOut,
                ["notLaidOut"] = notLaidOut,
                ["cleanUpDiagram"] = cleaned?.DeepClone(),
                ["elapsedMs"] = total.ElapsedMilliseconds,
                ["note"] = executable
                    ? "The frame is in, handles the events named, and LabVIEW can run the VI. Its Event Data Node offers every field; wire what the frame needs (labview-vi-editor), or lvai_dqmh_place_handler for a DQMH message."
                    : "The frame is in and saved, and LabVIEW says the VI is NOT executable: read `errors`.",
                ["steps"] = steps,
            };
            return answer.ToJsonString(Json.Answer);
        }));

    /// <summary>The event names of the `events` argument: a JSON array, or one plain name.</summary>
    internal static List<string>? EventNames(string? events)
    {
        if (string.IsNullOrWhiteSpace(events)) return null;
        var text = events.Trim();
        if (text.StartsWith('['))
        {
            try
            {
                return JsonNode.Parse(text) is JsonArray a
                    ? a.Select(n => n?.GetValue<string>()?.Trim() ?? "").Where(s => s.Length > 0).ToList()
                    : null;
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; }
        }
        return [text];
    }

    internal static JsonObject? ParsePlan(string? stdout)
    {
        var line = stdout?.Split('\n').LastOrDefault(l => l.TrimStart().StartsWith('{'));
        if (line is null) return null;
        try { return JsonNode.Parse(line) as JsonObject; }
        catch (JsonException) { return null; }
    }

    /// <summary>One field of every object of a plan array.</summary>
    internal static List<string> Field(JsonNode? rows, string key) =>
        rows is JsonArray a ? a.Select(r => r?[key]?.ToString() ?? "").ToList() : [];

    internal static List<string> Strings(JsonNode? node) =>
        node is JsonArray a ? a.Select(n => n?.ToString() ?? "").ToList() : [];

    /// <summary>
    /// LabVIEW's own XML for a 1D array input: the pylabview run takes it for any array
    /// (ComValues.FromLabviewXml), where the bracket literal splits a selector at its commas. An
    /// empty array keeps one element as its type template.
    /// </summary>
    internal static string ArrayXml(string name, string tag, IReadOnlyList<string> items)
    {
        var sb = new StringBuilder();
        sb.Append("<Array><Name>").Append(SecurityElement.Escape(name)).Append("</Name><Dimsize>")
          .Append(items.Count).Append("</Dimsize>");
        foreach (var item in items.Count > 0 ? items : [tag == "String" ? "" : "0"])
            sb.Append('<').Append(tag).Append("><Name></Name><Val>").Append(SecurityElement.Escape(item))
              .Append("</Val></").Append(tag).Append('>');
        return sb.Append("</Array>").ToString();
    }

    internal sealed record Outcome(string? Kind, string Note, bool Saved, int? NewFrame, JsonNode? SelectorsAfter,
                                   JsonObject Raw)
    {
        public JsonObject ToJson() => Raw;
    }

    /// <summary>What the helper's indicators say - which step stopped it, and whether it saved.</summary>
    internal static Outcome HelperOutcome(JsonObject? values)
    {
        int? Int(string k) => values?[k]?["value"] is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;
        (bool Status, int Code, string Source) Err(string k)
        {
            var o = values?[k]?["value"] as JsonObject;
            return (o?["status"]?.GetValue<bool>() is true,
                    o?["code"] is JsonValue c && c.TryGetValue<int>(out var code) ? code : 0,
                    o?["source"]?.ToString() ?? "");
        }
        var raw = new JsonObject
        {
            ["matches"] = Int("matches"),
            ["structures"] = Int("structures"),
            ["newFrame"] = Int("new frame"),
            ["setError"] = values?["set error"]?["value"]?.DeepClone(),
            ["wireError"] = values?["wire error"]?["value"]?.DeepClone(),
            ["saveError"] = values?["save error"]?["value"]?.DeepClone(),
            ["errorOut"] = values?["error out"]?["value"]?.DeepClone(),
        };
        var selectors = values?["selectors after"]?["value"]?.DeepClone();
        if (values is null)
            return new("helperDidNotAnswer", "The helper answered no values; whether the VI was edited is unknown - read it with lvai_convert_vi_to_aixml.", false, null, null, raw);
        if (Int("matches") is not 1)
            return new("structureNotFound",
                $"{Int("matches") ?? 0} of the VI's {Int("structures") ?? 0} Event Structures carried the selectors the file " +
                "gave; anything but one edits nothing. The VI in memory may differ from the file (unsaved changes?). Nothing was edited.",
                false, null, selectors, raw);
        if (values["events found"]?["value"] is JsonValue found && found.TryGetValue<bool>(out var every) && !every)
            return new("eventNotFound",
                "LabVIEW's panel has no control of one of the names the file gave, or its Event Type list no such " +
                "event (a newer event in an older LabVIEW). Nothing was edited.", false, null, selectors, raw);
        var set = Err("set error");
        if (set.Status)
            return new("setHandledEventsFailed",
                $"Add Frame / SetHandledEvents answered {set.Code} ({set.Source}): LabVIEW refused the events for one frame " +
                "(events whose data differ may not share a frame - add them one call each). Nothing was saved.",
                false, null, selectors, raw);
        var wire = Err("wire error");
        if (wire.Status)
            return new("passThroughFailed",
                $"A pass-through wire failed with {wire.Code} ({wire.Source}). Nothing was saved.", false, null, selectors, raw);
        var save = Err("save error");
        if (save.Status)
            return new("notSaved", $"Save answered {save.Code} ({save.Source}). The VI was NOT saved.", false, null, selectors, raw);
        return new(null, "", true, Int("new frame"), selectors, raw);
    }

    /// <summary>Use Default if Unwired on <paramref name="tunnels"/>, in the file: extract, flag, strip, rebuild.</summary>
    private async Task<JsonObject> UseDefaultAsync(PyLabview.Bundle bundle, string scripts, string viPath,
                                                   IReadOnlyList<string> tunnels, int timeoutSeconds, CancellationToken ct)
    {
        var step = new JsonObject { ["step"] = "useDefault", ["tunnels"] = new JsonArray(tunnels.Select(t => (JsonNode?)t).ToArray()) };
        var directory = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "eventframe",
            Path.GetFileNameWithoutExtension(viPath) + "-" + Guid.NewGuid().ToString("N")[..7]);
        Directory.CreateDirectory(directory);
        var extract = JsonNode.Parse(await new PyLabviewTools(connection)
            .ExtractAsync(viPath, directory, annotate: false, timeoutSeconds, ct))?.AsObject();
        if (extract?["mainXml"]?.GetValue<string>() is not { Length: > 0 } mainXml)
        {
            step["ok"] = false;
            step["errorKind"] = "extractFailed";
            step["extract"] = extract?.DeepClone();
            return step;
        }
        var baseName = Path.GetFileNameWithoutExtension(mainXml);
        var flag = await EventStructureTools.RunScriptAsync(bundle, scripts, PlanScript,
            ["usedefault", directory, baseName, string.Join(",", tunnels)], "flag", timeoutSeconds, ct);
        step["flag"] = flag;
        if (flag["exitCode"]?.GetValue<int>() != 0)
        {
            step["ok"] = false;
            step["errorKind"] = "useDefaultNotSet";
            return step;
        }
        var set = new JsonArray();
        foreach (var line in (flag["stdout"]?.GetValue<string>() ?? "").Split('\n'))
            if (line.StartsWith("USE_DEFAULT_SET:", StringComparison.Ordinal))
                foreach (var uid in line["USE_DEFAULT_SET:".Length..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    set.Add(JsonValue.Create(uid));
        step["useDefaultSet"] = set;
        // LabVIEW's save may have written compiled code, which a rebuild copies through unparsed
        var strip = await EventStructureTools.RunScriptAsync(bundle, scripts, "pylv-strip-compiled.py",
            [directory, baseName], "strip", timeoutSeconds, ct);
        step["strip"] = strip;
        if (strip["exitCode"]?.GetValue<int>() != 0)
        {
            step["ok"] = false;
            step["errorKind"] = "stripFailed";
            return step;
        }
        var rebuild = JsonNode.Parse(await new PyLabviewTools(connection)
            .RebuildAsync(mainXml, viPath, timeoutSeconds, ct))?.AsObject();
        step["rebuild"] = rebuild?.DeepClone();
        step["ok"] = rebuild?["ok"]?.GetValue<bool>() is true;
        if (step["ok"]!.GetValue<bool>())
        {
            try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
        }
        else step["errorKind"] = "rebuildFailed";
        return step;
    }
}
