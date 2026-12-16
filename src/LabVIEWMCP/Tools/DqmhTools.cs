using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Lvai;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Creating a DQMH event with NO dialog and NO keystroke: DqmhHeadless.NewEventAsync calls
/// Delacor's Parse Project for DQMH Modules.vi and Script New Event.vi as loaded subVIs of ONE
/// generated wrapper, which keeps Module Info's refnums alive (docs/dqmh-scripting.md section 9c).
///
/// THE DIALOG ROUTE IS GONE since 2026-10-06. Until then `useDialog: true` drove Delacor's Create
/// New DQMH Event dialog and pressed its latched OK button with a synthesised SPACE; the headless
/// route covers all four event types, so the dialog route was a second way to do the same thing
/// with a keystroke in it, and was removed on the user's instruction ("keine Doppelspurigkeit").
/// docs/dqmh-scripting.md section 6 keeps the measurements as history.
///
/// This class also holds what the other DQMH tools share: the arguments carrier, running a helper
/// through the typed run helper, reading its output, and the window layer DqmhDialogWatch uses.
/// </summary>
[McpServerToolType]
internal sealed class DqmhTools(LvaiConnection connection)
{
    private static readonly string[] EventTypes =
        ["Request", "Broadcast", "Request and Wait for Reply", "Round Trip"];

    /// <summary>DQMH 7.x's `Request Scoping` enum, in its order (Event Info (New)--cluster.ctl).</summary>
    internal static readonly string[] RequestScopings = ["Public Request", "Private Request", "Local Instance"];

    /// <summary>The loop a public request is consumed by, and the default for the others.</summary>
    internal const string DefaultConsumingLoop = "Event Handling Loop";

    /// <summary>
    /// A private or local-instance request exists for the two request types only - a Broadcast has
    /// no consumer, and Delacor's own dialog offers the scoping for requests - and a consuming loop
    /// other than the event handling loop means nothing for a public one.
    /// </summary>
    internal static string? ScopingProblem(int typeIndex, int scoping, string consumingLoop)
    {
        if (scoping != 0 && typeIndex is 1 or 3)
            return "requestScoping applies to a Request or a Request and Wait for Reply only.";
        if (scoping == 0 && !string.Equals(consumingLoop, DefaultConsumingLoop, StringComparison.Ordinal))
            return "consumingLoop names the loop of a PRIVATE or LOCAL INSTANCE request; a public " +
                   $"request is always consumed by the {DefaultConsumingLoop}.";
        return null;
    }

    /// <summary>An event type's index, by name ignoring case; null for no such type.</summary>
    internal static int? ParseEventType(string name)
    {
        var index = Array.FindIndex(EventTypes,
            t => string.Equals(t, name.Trim(), StringComparison.OrdinalIgnoreCase));
        return index < 0 ? null : index;
    }

    [McpServerTool(Name = "lvai_dqmh_new_event", Destructive = true, OpenWorld = true,
        Title = "Create a DQMH event")]
    [Description("""
        DQMH: create a DQMH event - Request, Broadcast, Request and Wait for Reply or Round Trip -
        with typed arguments on a module of the ACTIVE project, through Delacor's own scripting
        with NO dialog (safe unattended). PRECONDITION: a project OPEN and ACTIVE.
        What Delacor's dialog would answer with a modal - blank or invalid names, reserved or
        duplicate argument labels, an event name already used - is refused here by name first. The
        answer lists the files written with each VI's exec state and whether Main.vi is still
        executable. Works with DQMH 5/6 and 7.x (`dqmhGeneration`). What Delacor leaves for a person
        is in `completionNeeded` - a frame's #CodeNeeded code (lvai_dqmh_place_handler). On 7.x a
        Broadcast's tester frame is finished here (`testerBroadcastFrame`). docs/dqmh-scripting.md section 9c.
        """)]
    public async Task<string> NewEvent(
        [Description("Module, e.g. 'Heater' or 'Heater.lvlib', matched case-insensitively")]
        string moduleName,
        [Description("Name of the new event, e.g. 'Do Something Else'. Empty with eventsJson")]
        string eventName = "",
        [Description("""
            Arguments, the event's public contract: [{"name":"Channel","type":"string"},
            {"name":"Gain","type":"double"}]; AIXML type names; [] for none. Any other key is refused.
            """)]
        string argumentsJson = "",
        [Description("Event type: Request, Broadcast, Request and Wait for Reply, or Round Trip")]
        string eventType = "Request",
        [Description("""
            The REPLY cluster, same JSON shape, for Request and Wait for Reply and Round Trip only
            (refused otherwise); empty for an error-only reply.
            """)]
        string replyArgumentsJson = "",
        [Description("""
            Round Trip only, and required there: the name of its BROADCAST half (eventName is the
            request). Refused on other types.
            """)]
        string roundTripBroadcastName = "",
        [Description("Event description, written into the message-handling frame's label")]
        string description = "",
        [Description("Add a tester button firing the event. FALSE still adds an empty tester event " +
                     "case, leaving the tester NOT executable until it is assigned or deleted")]
        bool addTesterButton = true,
        [Description("DQMH 7.x, Request types only: 'Public Request', 'Private Request' or " +
                     "'Local Instance' (the latter two consumed by consumingLoop)")]
        string requestScoping = "Public Request",
        [Description("DQMH 7.x: the Main.vi loop consuming a private or local-instance request - " +
                     "'Event Handling Loop' or a loop from lvai_dqmh_add_helper_loop")]
        string consumingLoop = "Event Handling Loop",
        [Description("Local budget in seconds; the scripting itself takes tens of seconds")]
        int timeoutSeconds = 600,
        [Description("Answer within this many seconds; past it the work continues and the SAME " +
                     "call again collects the answer (the client gives up at 60 s) (at most 47: a larger value is capped below the server's own 50 s answer)")]
        int answerWithinSeconds = 45,
        [Description(BackendDescription)] string? backend = null,
        [Description("""
            SEVERAL EVENTS IN ONE CALL, instead of eventName and the per-event arguments:
            [{"eventName":"Set Gain","arguments":[{"name":"Gain","type":"double"}]},
             {"eventName":"Get State","eventType":"Request and Wait for Reply",
              "replyArguments":[{"name":"State","type":"string"}]}].
            Keys: eventName, arguments, eventType, replyArguments, roundTripBroadcastName,
            description, addTesterButton, requestScoping, consumingLoop - arguments and
            replyArguments as ARRAYS. Every event is checked before the first is created; they are
            created in order and the run stops at the first that fails. Collect the answer with the
            SAME call, like a single event.
            """)]
        string? eventsJson = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => WithBackendAsync(backend, "lvai_dqmh_new_event", async () =>
        {
            if (string.IsNullOrWhiteSpace(moduleName))
                return Json.Error("badArguments", "moduleName is required.");

            if (!string.IsNullOrWhiteSpace(eventsJson))
            {
                if (!string.IsNullOrWhiteSpace(eventName) || !string.IsNullOrWhiteSpace(argumentsJson))
                    return Json.Error("badArguments",
                        "Pass eventName and argumentsJson (one event) or eventsJson (several), not both.");
                List<DqmhBatch.Event> batch;
                try { batch = DqmhBatch.ParseEvents(eventsJson); }
                catch (ArgumentException bad) { return Json.Error("badArguments", bad.Message, new { eventsJson }); }
                // every event is checked by the single call's own rules BEFORE anything is scripted
                foreach (var e in batch)
                    if (EventArgumentProblem(e.EventName, e.ArgumentsJson, e.EventType ?? "Request",
                            e.ReplyArgumentsJson, e.RoundTripBroadcastName, e.RequestScoping ?? RequestScopings[0],
                            e.ConsumingLoop ?? DefaultConsumingLoop) is { } refused)
                        return refused;
                if (StatusTools.ScriptsDirectory() is not { } batchScripts)
                    return Json.Error("scriptsMissing",
                        "No scripts folder next to the exe - lvai_status reports it as " +
                        "scriptsDirectory. The DQMH helpers live there.");

                var onBackend = OnPyLabview ? AixmlBackend.PyLabview : AixmlBackend.Grpc;
                var progress = new JsonObject { ["eventsDone"] = 0, ["eventsRequested"] = batch.Count };
                return await ResumableCall.RunAsync("lvai_dqmh_new_event",
                    string.Join("|", moduleName.Trim(), "batch", eventsJson, onBackend),
                    TimeSpan.FromSeconds(answerWithinSeconds),
                    async () =>
                    {
                        var events = new JsonArray();
                        foreach (var e in batch)
                        {
                            var typeOf = Array.FindIndex(EventTypes,
                                t => string.Equals(t, e.EventType ?? "Request", StringComparison.OrdinalIgnoreCase));
                            var scopeOf = Array.FindIndex(RequestScopings, sc => string.Equals(sc,
                                e.RequestScoping ?? RequestScopings[0], StringComparison.OrdinalIgnoreCase));
                            var one = JsonNode.Parse(await new DqmhHeadless(connection).NewEventAsync(
                                this, batchScripts, moduleName, e.EventName, typeOf, EventTypes[typeOf],
                                ParseArguments(e.ArgumentsJson)!, ParseArguments(e.ReplyArgumentsJson)!,
                                e.RoundTripBroadcastName, e.Description, e.AddTesterButton, timeoutSeconds,
                                CancellationToken.None, scopeOf, e.ConsumingLoop ?? DefaultConsumingLoop)) as JsonObject;
                            var entry = DqmhBatch.CompactEvent(e.EventName, one);
                            events.Add(entry);
                            lock (progress) progress["eventsDone"] = events.Count;
                            if (entry["ok"]?.GetValue<bool>() != true) break;
                        }
                        return Json.Document(DqmhBatch.EventsAnswer(moduleName, batch.Count, events));
                    },
                    "Call lvai_dqmh_new_event again with the SAME arguments: it waits for this run and " +
                    "returns its answer. Do not start other LabVIEW work meanwhile.",
                    ct,
                    () => { lock (progress) return (JsonObject)progress.DeepClone(); });
            }

            if (string.IsNullOrWhiteSpace(eventName))
                return Json.Error("badArguments", "eventName is required.");
            if (EventArgumentProblem(eventName, argumentsJson, eventType, replyArgumentsJson,
                    roundTripBroadcastName ?? "", requestScoping, consumingLoop) is { } problem)
                return problem;

            var typeIndex = Array.FindIndex(EventTypes,
                t => string.Equals(t, eventType, StringComparison.OrdinalIgnoreCase));
            var arguments = ParseArguments(argumentsJson)!;
            var replyArguments = ParseArguments(replyArgumentsJson)!;
            var scoping = Array.FindIndex(RequestScopings,
                sc => string.Equals(sc, (requestScoping ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
            var loop = string.IsNullOrWhiteSpace(consumingLoop) ? DefaultConsumingLoop : consumingLoop.Trim();

            if (StatusTools.ScriptsDirectory() is not { } scripts)
                return Json.Error("scriptsMissing",
                    "No scripts folder next to the exe - lvai_status reports it as " +
                    "scriptsDirectory. The DQMH helpers live there.");

            // The first event on a freshly started LabVIEW outlived the client's 60 s on grpc
            // (2026-10-30): the event was written, its answer - completionNeeded with it - lost, and
            // the same call again refused it as eventNameInUse. So it runs detached, like
            // lvai_dqmh_new_module, and the SAME call collects the answer.
            var key = string.Join("|", moduleName.Trim(), eventName.Trim(), EventTypes[typeIndex],
                argumentsJson, replyArgumentsJson, (roundTripBroadcastName ?? "").Trim(), description,
                addTesterButton, RequestScopings[scoping], loop,
                OnPyLabview ? AixmlBackend.PyLabview : AixmlBackend.Grpc);
            return await ResumableCall.RunAsync("lvai_dqmh_new_event", key,
                TimeSpan.FromSeconds(answerWithinSeconds),
                () => new DqmhHeadless(connection).NewEventAsync(
                    this, scripts, moduleName, eventName, typeIndex, EventTypes[typeIndex],
                    arguments, replyArguments, roundTripBroadcastName ?? "", description,
                    addTesterButton, timeoutSeconds, CancellationToken.None, scoping, loop),
                "Call lvai_dqmh_new_event again with the SAME arguments: it waits for this run and " +
                "returns its answer. Do not start other LabVIEW work meanwhile, and do not take an " +
                "eventNameInUse refusal on a new call as a failure - the event may be the one this run wrote.",
                ct);
        }));

    /// <summary>
    /// What is wrong with one event's arguments, as the refusal to answer, or null. The single
    /// call and every entry of a batch go through it, so a batch refuses exactly what a single
    /// call would - before the first event is scripted.
    /// </summary>
    internal static string? EventArgumentProblem(string eventName, string argumentsJson, string eventType,
        string replyArgumentsJson, string roundTripBroadcastName, string requestScoping, string consumingLoop)
    {
        var typeIndex = Array.FindIndex(EventTypes,
            t => string.Equals(t, eventType, StringComparison.OrdinalIgnoreCase));
        if (typeIndex < 0)
            return Json.Error("badArguments", $"'{eventType}' is not a DQMH event type.",
                new { eventName, eventType, accepted = EventTypes });
        if ((UnknownArgumentKey(argumentsJson, "argumentsJson") ?? UnknownArgumentKey(replyArgumentsJson, "replyArgumentsJson"))
            is { } unknown)
            return Json.Error("badArguments", unknown, new { eventName, argumentsJson, replyArgumentsJson });
        if (ParseArguments(argumentsJson) is not { } arguments)
            return Json.Error("badArguments",
                "argumentsJson must be a JSON array of {\"name\":…,\"type\":…} objects.",
                new { eventName, argumentsJson });
        if (arguments.FirstOrDefault(a => a.Name.Contains('\n') || a.Name.Contains('\r'))
            is { Name.Length: > 0 } broken)
            return Json.Error("badArguments", $"Argument name '{broken.Name}' contains a line break.");
        if (ParseArguments(replyArgumentsJson) is not { } replyArguments)
            return Json.Error("badArguments",
                "replyArgumentsJson must be a JSON array of {\"name\":…,\"type\":…} objects.",
                new { eventName, replyArgumentsJson });
        if (replyArguments.FirstOrDefault(a => a.Name.Contains('\n') || a.Name.Contains('\r'))
            is { Name.Length: > 0 } brokenReply)
            return Json.Error("badArguments", $"Reply argument name '{brokenReply.Name}' contains a line break.");
        if (TypeRuleViolation(typeIndex, replyArguments.Count, roundTripBroadcastName) is { } violation)
            return Json.Error("badArguments", violation,
                new { eventName, eventType = EventTypes[typeIndex], replyArgumentsJson, roundTripBroadcastName });
        var scoping = Array.FindIndex(RequestScopings,
            s => string.Equals(s, (requestScoping ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
        if (scoping < 0)
            return Json.Error("badArguments", $"'{requestScoping}' is not a request scoping.",
                new { eventName, accepted = RequestScopings });
        var loop = string.IsNullOrWhiteSpace(consumingLoop) ? DefaultConsumingLoop : consumingLoop.Trim();
        return ScopingProblem(typeIndex, scoping, loop) is { } scopingProblem
            ? Json.Error("badArguments", scopingProblem, new { eventName })
            : null;
    }

    /// <summary>The `backend` parameter text every DQMH tool shares.</summary>
    internal const string BackendDescription = AixmlBackend.RouteParameterDescription + """
         Either way the project must be open and active.
        """;

    // ------------------------------------------------------------------ the arguments carrier

    internal readonly record struct Argument(string Name, string Type);

    /// <summary>The keys an argument object takes.</summary>
    internal static readonly string[] ArgumentKeys = ["name", "type"];

    /// <summary>
    /// The refusal of an argument key this tool does not read, or null. Until the gap report of
    /// 2026-12-14 an unknown key was DROPPED in silence: `"ctl"` naming a typedef gave a plain
    /// cluster field and a call that looked fine. A typedef argument is not bound by this tool.
    /// </summary>
    internal static string? UnknownArgumentKey(string? json, string arrayName)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            if (JsonNode.Parse(json) is not JsonArray array) return null;
            for (var i = 0; i < array.Count; i++)
            {
                if (array[i] is not JsonObject o) continue;
                var key = o.Select(p => p.Key).FirstOrDefault(k => !ArgumentKeys.Contains(k, StringComparer.Ordinal));
                if (key is null) continue;
                return $"{arrayName}[{i}] carries \"{key}\", which this tool does not read: an argument is " +
                       "{\"name\",\"type\"} and nothing else." + (key == "ctl"
                           ? " A TYPEDEF argument is not supported: the field would be a plain copy of the type, " +
                             "not bound to the .ctl. Give the plain AIXML type. Do not overwrite the argument " +
                             "cluster with lvai_create_typedef: that drops it from the module's library."
                           : "");
            }
        }
        catch (JsonException) { }
        return null;
    }

    internal static List<Argument>? ParseArguments(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            if (JsonNode.Parse(json) is not JsonArray array) return null;
            var result = new List<Argument>();
            foreach (var item in array)
            {
                if (item is not JsonObject o) return null;
                var name = o["name"]?.GetValue<string>();
                var type = o["type"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(type)) return null;
                result.Add(new Argument(name, type));
            }
            return result;
        }
        catch (JsonException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>
    /// Generate a VI whose front panel holds one control per argument. Delacor's
    /// Script Arguments Cluster.vi reads that panel, so the control names and types become the
    /// event's cluster fields. This is the carrier-VI pattern lvai_create_class uses for private
    /// data, and the one part of event creation AIXML is genuinely good at.
    /// </summary>
    internal async Task<string?> BuildCarrierAsync(
        List<Argument> arguments, string carrierVi, int timeoutSeconds, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(carrierVi)!);
        var aixml = Path.ChangeExtension(carrierVi, ".xml");
        await File.WriteAllTextAsync(aixml, CarrierAixml(arguments, carrierVi), new UTF8Encoding(false), ct);

        if (OnPyLabview)
        {
            // COMPOSED, and the composer's refusal is the validation: it names the element it
            // cannot build, which for a carrier is an argument type it does not know.
            var setup = Setup();
            var composed = await AixmlComposer.ComposeAsync(setup, aixml, carrierVi, [],
                                                            timeoutSeconds, ct);
            if (composed.Refused)
                return Json.Error("carrierAixmlInvalid",
                    "The pylabview composer refuses the arguments carrier. The most likely cause is " +
                    "an argument type it does not know - it takes AIXML type names such as string, " +
                    "double, int32, bool, path.",
                    new { errorMessage = composed.Message, aiXmlPath = aixml });
            if (!composed.Written || !File.Exists(carrierVi))
                return Json.Error("carrierGenerationFailed",
                    $"Could not compose the arguments carrier: {composed.Message}",
                    new { carrierViPath = carrierVi });
            return null;
        }

        var validation = await connection.InvokeAsync((c, t) =>
            c.ValidateAIXMLAsync(new ValidateAIXMLRequest { AiXMLFilePath = aixml },
                deadline: Rpc.Deadline(timeoutSeconds), cancellationToken: t).ResponseAsync, ct);
        if (validation.ErrorCode != 0)
            return Json.Error("carrierAixmlInvalid",
                "The generated arguments carrier does not validate. The most likely cause is an " +
                "argument type AIXML does not know - it takes AIXML type names such as string, " +
                "double, int32, bool, path.",
                new { errorMessage = validation.ErrorMessage, aiXmlPath = aixml });

        var generation = await connection.InvokeAsync((c, t) =>
            c.ConvertAIXMLToVIAsync(new ConvertAIXMLToVIRequest
            {
                AiXMLFilePath = aixml,
                ViPath = carrierVi,
                OpenVI = false,
            }, deadline: Rpc.Deadline(timeoutSeconds), cancellationToken: t).ResponseAsync, ct);
        if (generation.ErrorCode != 0 || !File.Exists(carrierVi))
            return Json.Error("carrierGenerationFailed",
                $"Could not generate the arguments carrier: {generation.ErrorMessage}",
                new { carrierViPath = carrierVi, errorCode = generation.ErrorCode });

        return null;
    }

    /// <summary>The carrier's AIXML: one control per argument, nothing else.</summary>
    internal static string CarrierAixml(List<Argument> arguments, string carrierVi)
    {

        var sb = new StringBuilder();
        sb.Append("<VI _name=\"").Append(Path.GetFileName(carrierVi)).Append('"');
        sb.Append(" description=\"Arguments carrier generated by lvai_dqmh_new_event. Its ")
          .Append("front panel holds one control per event argument and nothing else\\3B the ")
          .Append("controls are copied into Delacor's arguments window\\2C where the names and ")
          .Append("types become the event's Argument--cluster.ctl fields.\">\n");
        // 4200 and up: a uid inside LabVIEW's reserved range costs a DWarn per element
        // (CLAUDE.md, "THE UID BASE IS 4200").
        var uid = 4200;
        foreach (var a in arguments)
        {
            sb.Append("  <Control _name=\"").Append(Escape(a.Name))
              .Append("\" type=\"").Append(Escape(a.Type))
              .Append("\" uid=\"").Append(uid)
              .Append("\" uid_parent=\"root\" value=\"").Append(DefaultFor(a.Type))
              .Append("\" outputs=\"value:")
              .Append(uid).Append(".value\"/>\n");
            uid++;
        }
        sb.Append("</VI>\n");
        return sb.ToString();
    }

    // ------------------------------------------------------------------ running the helpers

    /// <summary>
    /// Run one shipped helper through lvai_run_and_read, which is what makes its cluster and
    /// array indicators readable - RunVIAsTopLevel returns those empty with Error 91.
    /// Returns null when the helper's AIXML is missing.
    /// </summary>
    internal async Task<IReadOnlyList<LvValuesXml.Value>?> RunAsync(
        string scripts, string helperName, Dictionary<string, string> inputs,
        int timeoutSeconds, CancellationToken ct) =>
        (await RunDetailedAsync(scripts, helperName, inputs, timeoutSeconds, ct)).Values;

    /// <summary>
    /// <see cref="RunAsync"/> plus the RUN HELPER's own error, which is the only sign that an
    /// input could not be set - the target then never ran and every indicator reads its default.
    ///
    /// THE TYPED HELPER since 2026-10-06. This used the string-only `lvai_run_and_read.vi`, whose
    /// `Ctrl Val.Set` accepts a string variant on a STRING control only. Every dialog-route helper
    /// takes strings, so nothing showed it - until the headless event wrapper, with an enum, two
    /// booleans and two paths, answered with every value missing, which read as "the project holds
    /// no DQMH module". `lvai_run_and_read_typed.vi` converts each value to the control's type,
    /// and is what lvai_run_vi_and_read_values has used since 2026-09-16.
    /// </summary>
    internal async Task<(IReadOnlyList<LvValuesXml.Value>? Values, string? HelperError)> RunDetailedAsync(
        string scripts, string helperName, Dictionary<string, string> inputs,
        int timeoutSeconds, CancellationToken ct)
    {
        var aixml = Path.Combine(scripts, helperName + ".xml");
        if (!File.Exists(aixml)) return (null, null);

        if (OnPyLabview)
            return await RunOverComAsync(await ComposedHelperAsync(helperName, timeoutSeconds, ct),
                                         inputs, timeoutSeconds, ct);

        var helperVi = Path.Combine(HelperDirectory(), helperName + ".vi");
        if (!File.Exists(helperVi) && await EnsureAsync(aixml, helperVi, timeoutSeconds, ct: ct) is false)
            return (null, null);
        return await RunViDetailedAsync(scripts, helperVi, inputs, timeoutSeconds, ct);
    }

    /// <summary>
    /// Run ANY VI on disk through the typed run helper - Delacor's own headless VIs need no
    /// wrapper of ours, only this.
    /// </summary>
    internal async Task<(IReadOnlyList<LvValuesXml.Value>? Values, string? HelperError)> RunViDetailedAsync(
        string scripts, string targetVi, Dictionary<string, string> inputs,
        int timeoutSeconds, CancellationToken ct)
    {
        if (OnPyLabview) return await RunOverComAsync(targetVi, inputs, timeoutSeconds, ct);

        var helperVi = targetVi;
        var wrapperAixml = Path.Combine(scripts, RunTools.HelperAixmlFileName);
        var wrapperVi = Path.Combine(HelperDirectory(),
            Path.ChangeExtension(RunTools.HelperAixmlFileName, ".vi"));
        if (HelperCache.NeedsRebuild(wrapperAixml, wrapperVi)
            && await EnsureAsync(wrapperAixml, wrapperVi, timeoutSeconds, ct: ct) is false)
            return (null, null);

        var request = new RunVIAsTopLevelRequest { ViPath = wrapperVi };
        request.Inputs["VI Path"] = helperVi;
        request.Inputs["Input Names"] = string.Join("\n", inputs.Keys);
        request.Inputs["Input Values"] = string.Join("\n", inputs.Values.Select(RunTools.Encode));

        var response = await connection.InvokeAsync((c, t) =>
            c.RunVIAsTopLevelAsync(request,
                deadline: Rpc.Deadline(timeoutSeconds), cancellationToken: t).ResponseAsync, ct);
        response.Outputs.TryGetValue("values xml", out var valuesXml);
        response.Outputs.TryGetValue("error xml", out var errorXml);
        var helperFailed = !string.IsNullOrEmpty(errorXml)
                           && ValueAfter(errorXml, "status") is "1";
        return (LvValuesXml.Parse(valuesXml), helperFailed ? errorXml : null);
    }

    internal async Task<bool> EnsureAsync(
        string aixml, string vi, int timeoutSeconds, CancellationToken ct)
    {
        if (!File.Exists(aixml)) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(vi)!);
        if (OnPyLabview)
            return (await AixmlComposer.ComposeAsync(Setup(), aixml, vi,
                        [ComposedHelpers.Folder], timeoutSeconds, ct)).Written && File.Exists(vi);
        var generation = await connection.InvokeAsync((c, t) =>
            c.ConvertAIXMLToVIAsync(new ConvertAIXMLToVIRequest
            {
                AiXMLFilePath = aixml,
                ViPath = vi,
                OpenVI = false,
            }, deadline: Rpc.Deadline(timeoutSeconds), cancellationToken: t).ResponseAsync, ct);
        return generation.ErrorCode == 0 && File.Exists(vi);
    }

    // ------------------------------------------------------------------ the backend

    /// <summary>
    /// Whether this DQMH call runs WITHOUT NI's service: every helper and wrapper composed by our
    /// pylabview composer into %TEMP%\LabVIEWMCP\helpers-pylabview, every run over LabVIEW's
    /// ActiveX server, every export read by our own reader. The choice and its plumbing are
    /// <see cref="BackendRoute"/>'s, shared with every other route tool.
    /// </summary>
    internal static bool OnPyLabview => BackendRoute.OnPyLabview;

    internal static Task<string> WithBackendAsync(string? backend, string tool, Func<Task<string>> body) =>
        BackendRoute.WithBackendAsync(backend, tool, body);

    internal static Task<string> Routed(Func<Task<string>> body) => BackendRoute.Routed(body);

    /// <summary>A helper run that did not end within its budget, on the ActiveX route.</summary>
    internal sealed class RunTimedOutException(string message) : Exception(message);

    /// <summary>
    /// Whether a run failed by NOT RETURNING - NI's DeadlineExceeded, or the ActiveX route's own
    /// deadline. The scripted runs answer both as `scriptingTimedOut`: a Delacor scripter that
    /// raises a modal stops either route the same way.
    /// </summary>
    internal static bool IsTimeout(Exception e) => e switch
    {
        global::Grpc.Core.RpcException rpc => rpc.StatusCode is global::Grpc.Core.StatusCode.DeadlineExceeded,
        RunTimedOutException => true,
        LabViewCom.ComException com => com.Kind == "comCallTimedOut",
        _ => false,
    };

    internal static AixmlComposer.Setup Setup() => BackendRoute.Setup();

    /// <summary>The composed helper VI for <paramref name="helperName"/>, or a refusal naming why not.</summary>
    internal static async Task<string> ComposedHelperAsync(
        string helperName, int timeoutSeconds, CancellationToken ct)
    {
        var (vi, problem) = await ComposedHelpers.EnsureAsync(helperName + ".xml", timeoutSeconds, ct);
        return vi ?? throw new BackendRoute.RouteException("helperNotComposable", problem!);
    }

    /// <summary>
    /// Run a VI over ActiveX and read its indicators back in the SHAPE the gRPC run helper
    /// answers - so every parser below (Scalar, Strings, Failed) reads both routes alike.
    ///
    /// The panel's names and types come from the FILE (ActiveX can set and get a control by name
    /// but cannot list them), read once per file version. That includes Delacor's own VIs, whose
    /// source is locked: pylabview reads their panels all the same, measured 2026-10-13 on
    /// Template Folders--constant.vi, Validate DQMH Module (Headless).vi and Create Template
    /// Core.vi. An input the panel lacks, or one that does not convert, is the HELPER error - the
    /// same place the gRPC run helper reports it, and nothing runs.
    /// </summary>
    private static async Task<(IReadOnlyList<LvValuesXml.Value>? Values, string? HelperError)> RunOverComAsync(
        string vi, Dictionary<string, string> inputs, int timeoutSeconds, CancellationToken ct)
    {
        if (LabViewCom.NotReady() is { } notReady) throw new BackendRoute.RouteException("labviewNotRunning", notReady);
        var panel = await PanelAsync(vi, timeoutSeconds, ct);

        var comInputs = new List<LabViewCom.Input>();
        foreach (var (name, text) in inputs)
        {
            var control = panel.FirstOrDefault(i => !i.Indicator && i.Name == name);
            if (control is null)
                return ([], $"'{name}' is not a control on {Path.GetFileName(vi)}'s panel, so nothing ran.");
            var value = text.TrimStart().StartsWith('<')
                ? FromLabviewXml(text, control.Type, out var problem)
                : ComValues.FromText(text, control.Type, out problem);
            if (value is null)
                return ([], $"'{name}' ({control.Type}) = '{text}': {problem}. Nothing ran.");
            comInputs.Add(new LabViewCom.Input(name, value, text));
        }

        var names = panel.Where(i => i.Indicator).Select(i => i.Name).Distinct().ToList();
        LabViewCom.RunResult run;
        try { run = await LabViewCom.RunAsync(vi, comInputs, names, 0, timeoutSeconds, ct); }
        catch (LabViewCom.ComException e) when (e.Kind != "comCallTimedOut")
        {
            throw new BackendRoute.RouteException(e.Kind, e.Message);
        }

        if (run.ExecState == 0)
            throw new BackendRoute.RouteException("helperNotExecutable",
                $"{Path.GetFileName(vi)} is not executable (execState 0), so it was not run - over " +
                "ActiveX a broken VI opens its error window, a modal nobody can see. lvai_exec_state " +
                "names the cause.");
        if (run.SetProblems.Count > 0)
            return ([], "LabVIEW refused to set: " + string.Join("; ", run.SetProblems) + ". Nothing ran.");
        if (!run.Finished)
            throw new RunTimedOutException(
                $"{Path.GetFileName(vi)} did not finish within {timeoutSeconds} s and was aborted.");

        var types = panel.GroupBy(i => i.Name).ToDictionary(g => g.Key, g => g.First().Type);
        return ([.. run.Values.Where(r => r.Problem is null)
                     .Select(r => ToValue(r.Name, types.GetValueOrDefault(r.Name) ?? "", r.Raw))], null);
    }

    /// <summary>
    /// An input written as LabVIEW's flattened XML - the shape the gRPC run helper takes, and the
    /// one lvai_dqmh_place_handler writes its name lists in - as the value ActiveX sets.
    /// <see cref="ComValues.FromLabviewXml"/> does it for every route tool; anything it cannot
    /// read is refused by name rather than guessed at.
    /// </summary>
    internal static object? FromLabviewXml(string xml, string type, out string? problem) =>
        ComValues.FromLabviewXml(xml, type, out problem);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, List<AixmlComposer.PanelItem>>
        Panels = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A VI's controls and indicators, read from the file once per write time and size.</summary>
    private static async Task<List<AixmlComposer.PanelItem>> PanelAsync(
        string vi, int timeoutSeconds, CancellationToken ct)
    {
        var info = new FileInfo(Path.GetFullPath(vi));
        if (!info.Exists) throw new BackendRoute.RouteException("viNotFound", $"No VI at '{info.FullName}'.");
        var key = $"{info.FullName}|{info.LastWriteTimeUtc.Ticks}|{info.Length}";
        if (Panels.TryGetValue(key, out var cached)) return cached;
        var (items, problem) = await AixmlComposer.ReadPanelAsync(Setup(), info.FullName, timeoutSeconds, ct);
        if (items is null)
            throw new BackendRoute.RouteException("panelNotRead",
                $"pylabview's reader could not list the controls of {info.Name}, and ActiveX cannot: {problem}");
        Panels[key] = items;
        return items;
    }

    /// <summary>
    /// One indicator read over ActiveX, as the gRPC helper would have flattened it. A VARIANT
    /// indicator - lvdqmh_module_types answers its lists in two - has no type on the panel, so its
    /// type is taken from the value itself.
    /// </summary>
    internal static LvValuesXml.Value ToValue(string name, string aixmlType, object? raw)
    {
        var type = aixmlType is "" or "variant" ? TypeOfValue(raw) : aixmlType;
        var xml = type is null ? null : ComValues.ToLabviewXml(name, type, raw);
        // the element itself goes along: XElement.ToString() writes a LF inside a text as CRLF, so
        // the string alone does not give a label's text back exactly (found 2026-11-03)
        return xml is null
            ? new LvValuesXml.Value(name, aixmlType, ComValues.Format(raw), "")
            : new LvValuesXml.Value(name, xml.Name.LocalName, xml.Element("Val")?.Value, xml.ToString(), xml);
    }

    /// <summary>The AIXML type a .NET value read over ActiveX carries, or null when it is not plain.</summary>
    internal static string? TypeOfValue(object? raw) => raw switch
    {
        string => "string",
        bool => "bool",
        double or float => "double",
        int or short or sbyte or byte or ushort => "int32",
        uint => "uint32",
        Array { Rank: 1 } items when items.Cast<object?>().All(i => i is string) => "array{string}",
        // an error cluster crosses as object[] {bool, int, string}
        object[] { Length: 3 } c when c[0] is bool && c[1] is int && c[2] is string =>
            "cluster{bool.status,int32.code,string.source}",
        _ => null,
    };

    // ------------------------------------------------------------------ reading helper output

    internal static string? Scalar(IReadOnlyList<LvValuesXml.Value> values, string name) =>
        values.FirstOrDefault(v =>
            string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)).Scalar;

    /// <summary>
    /// Every element's &lt;Val&gt; of an array indicator, in order, read as XML. This read one LINE
    /// at a time until 2026-11-03, so an element whose text holds a line break - Delacor's
    /// `#DQMH_CodeNeeded` label is "#DQMH_CodeNeeded\n1. Configure this Message Case ..." - had its
    /// `&lt;Val&gt;` and `&lt;/Val&gt;` on different lines and was dropped in silence: the dry run
    /// "listed no such text" and lvai_dqmh_place_handler answered codeNeededTextsBefore 0 although its
    /// helper had matched and deleted the label (session-7 report M8). Dimsize is honoured, because
    /// an EMPTY LabVIEW array still serialises one template element (see LvValuesXml).
    /// </summary>
    internal static List<string> Strings(IReadOnlyList<LvValuesXml.Value> values, string name)
    {
        var value = values.FirstOrDefault(v =>
            string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));
        var result = new List<string>();
        var array = value.Element;
        if (array is null)
        {
            if (string.IsNullOrEmpty(value.Xml)) return result;
            try { array = LvNativeValue.ParseExact(value.Xml); }
            catch (System.Xml.XmlException) { return result; }
        }

        // a scalar rather than an array: its own Val is the one string
        if (array.Element("Val") is { } own)
        {
            result.Add(own.Value);
            return result;
        }

        var elements = array.Elements()
            .Where(e => e.Name.LocalName is not ("Name" or "Dimsize")).ToList();
        if (int.TryParse((string?)array.Element("Dimsize"), out var declared)
            && declared >= 0 && declared < elements.Count)
            elements = elements.Take(declared).ToList();
        foreach (var element in elements)
            if (element.Element("Val") is { } val) result.Add(val.Value);
        return result;
    }

    /// <summary>The error cluster of a helper run, or null when it reported none.</summary>
    internal static string? Failed(IReadOnlyList<LvValuesXml.Value> values)
    {
        var error = values.FirstOrDefault(v =>
            string.Equals(v.Name, "error out", StringComparison.OrdinalIgnoreCase)).Xml;
        if (string.IsNullOrEmpty(error)) return null;
        return error.Contains("<Name>status</Name>") && ValueAfter(error, "status") is "1"
            ? error
            : null;
    }

    private static string? ValueAfter(string xml, string name)
    {
        var at = xml.IndexOf($"<Name>{name}</Name>", StringComparison.Ordinal);
        if (at < 0) return null;
        var open = xml.IndexOf("<Val>", at, StringComparison.Ordinal);
        if (open < 0) return null;
        var close = xml.IndexOf("</Val>", open, StringComparison.Ordinal);
        return close < 0 ? null : xml[(open + 5)..close];
    }

    // ------------------------------------------------------------------ small helpers

    internal static string BareName(string name) =>
        name.EndsWith(".lvlib", StringComparison.OrdinalIgnoreCase) ? name[..^6] : name;

    /// <summary>
    /// The `value` a control of this type will accept as its default.
    ///
    /// AN EMPTY VALUE IS NOT UNIVERSAL, which is what the first run of this tool discovered:
    /// a double control emitted with value="" is refused - `Error 53, Unrecognized or unsupported
    /// attribute set in Control with UID 11`, which names the control rather than the attribute
    /// and reads like a bad type. Only strings and paths take an empty default; a numeric needs a
    /// number and a boolean needs a boolean. The hand-written carriers this tool replaces already
    /// had value="0" on their numeric controls, so the rule was in the working examples - it just
    /// did not survive the move into C#.
    /// </summary>
    /// <summary>
    /// Which of the four types carries a reply, and which needs a second NAME.
    ///
    /// Measured off Script New Event.vi's connector pane on 2026-09-01 rather than inferred from
    /// DQMH's documentation: besides `Arguments VI` it takes `Reply Payload VI` and a separate
    /// `Round Trip (Broadcast)` string, both `required`. Accepting either where it does not belong
    /// - or ignoring it where it does - scripts without any error and produces an event whose
    /// reply cluster is empty, or a Round Trip whose broadcast half is unnamed. Neither shows up
    /// until someone reads the module weeks later, which is why these are refusals rather than
    /// warnings.
    /// </summary>
    internal static bool CarriesReply(int typeIndex) => typeIndex is 2 or 3;

    internal static bool IsRoundTrip(int typeIndex) => typeIndex is 3;

    /// <summary>
    /// Null when the combination is legal, otherwise the sentence to report. Pure, so the rules
    /// are testable without a dialog, a project or LabVIEW.
    /// </summary>
    internal static string? TypeRuleViolation(
        int typeIndex, int replyArgumentCount, string roundTripBroadcastName)
    {
        var type = typeIndex >= 0 && typeIndex < EventTypes.Length
            ? EventTypes[typeIndex] : "?";
        var named = !string.IsNullOrWhiteSpace(roundTripBroadcastName);

        if (!CarriesReply(typeIndex) && replyArgumentCount > 0)
            return $"'{type}' has no reply, so replyArgumentsJson does not apply. Only " +
                   "'Request and Wait for Reply' and 'Round Trip' carry one.";

        if (!IsRoundTrip(typeIndex) && named)
            return $"roundTripBroadcastName applies to 'Round Trip' only, not '{type}'.";

        if (IsRoundTrip(typeIndex) && !named)
            return "A Round Trip is a request plus the broadcast that answers it, so it needs " +
                   "two names: eventName is the request, roundTripBroadcastName the broadcast. " +
                   "Delacor's Script New Event.vi takes them as separate required terminals.";

        if (named && (roundTripBroadcastName.Contains('\n')
                      || roundTripBroadcastName.Contains('\r')))
            return "roundTripBroadcastName contains a line break.";

        return null;
    }

    internal static string DefaultFor(string type) => type.ToLowerInvariant() switch
    {
        "string" or "path" => "",
        "bool" or "boolean" => "false",
        _ => "0",
    };

    /// <summary>AIXML attribute escaping - a colon and a backslash carry meaning in this dialect.</summary>
    internal static string Escape(string value) => value
        .Replace("\\", "\\5C").Replace(":", "\\3A")
        .Replace("&", "&amp;").Replace("\"", "&quot;")
        .Replace("<", "&lt;").Replace(">", "&gt;");

    internal static string HelperDirectory() =>
        Path.Combine(AixmlBackend.HelperFolder());

    // ------------------------------------------------------------------ the window layer

    /// <summary>
    /// The only part of the DQMH tools that is not VI Server, used by DqmhDialogWatch to answer
    /// LabVIEW's "Save changes before closing?" modal: find a window by exact title, raise it, and
    /// send one SPACE.
    /// </summary>
    internal static class Win32
    {
        private delegate bool EnumProc(IntPtr window, IntPtr param);

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr p);
        [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr w);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr w, StringBuilder s, int n);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr w);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr w);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr w);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr w, int cmd);
        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint from, uint to, bool attach);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr w, out uint pid);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

        private const int SwShow = 5;
        [DllImport("user32.dll")]
        private static extern void keybd_event(byte vk, byte scan, uint flags, IntPtr extra);

        private const byte VkSpace = 0x20;
        private const uint KeyUp = 0x0002;

        public static IEnumerable<string> VisibleTitles() => Titles(visibleOnly: true);

        private static List<string> Titles(bool visibleOnly)
        {
            var titles = new List<string>();
            EnumWindows((window, _) =>
            {
                if ((!visibleOnly || IsWindowVisible(window))
                    && Title(window) is { Length: > 0 } title)
                    titles.Add(title);
                return true;
            }, IntPtr.Zero);
            return titles;
        }

        /// <summary>
        /// Whether ANY window holds the foreground.
        ///
        /// GetForegroundWindow returns NULL when no window can - a locked desktop, a running
        /// screensaver, a disconnected session. Measured 2026-09-01: with the workstation locked
        /// every one of the five Key Focus attempts read back false and SetForegroundWindow
        /// returned false, which the tool reported as "focus never settled" - true, useless, and
        /// it sent the caller looking at LabVIEW. The keystroke route cannot work on a locked
        /// desktop at all, so this is worth saying in one sentence up front.
        /// </summary>
        public static bool DesktopIsInteractive() => GetForegroundWindow() != IntPtr.Zero;

        public static IntPtr FindWindow(string exactTitle)
        {
            var found = IntPtr.Zero;
            EnumWindows((window, _) =>
            {
                if (IsWindowVisible(window)
                    && string.Equals(Title(window), exactTitle, StringComparison.Ordinal))
                {
                    found = window;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        /// <summary>
        /// Raise a window from a process that is not itself frontmost.
        ///
        /// A BARE SetForegroundWindow IS NOT ENOUGH. Windows only grants the foreground to a
        /// process that already has it, and an MCP server never does - measured 2026-09-01, the
        /// call returned and the dialog stayed behind. Attaching this thread's input queue to the
        /// current foreground thread for the duration of the call is the documented way around
        /// it: for that moment the two threads share input state, so the request comes from a
        /// thread that is allowed to make it. ShowWindow(SW_SHOW) first, in case the window is
        /// minimised, since a minimised window cannot take focus at all.
        /// </summary>
        public static void Foreground(IntPtr window)
        {
            if (window == IntPtr.Zero) return;

            ShowWindow(window, SwShow);

            var foreground = GetForegroundWindow();
            if (foreground == window) return;

            var us = GetCurrentThreadId();
            var them = GetWindowThreadProcessId(foreground, out _);
            var attached = them != 0 && them != us && AttachThreadInput(us, them, true);
            try
            {
                BringWindowToTop(window);
                SetForegroundWindow(window);
            }
            finally
            {
                if (attached) AttachThreadInput(us, them, false);
            }
        }

        public static bool IsForeground(IntPtr window) => GetForegroundWindow() == window;

        public static void PressSpace()
        {
            keybd_event(VkSpace, 0, 0, IntPtr.Zero);
            Thread.Sleep(60);
            keybd_event(VkSpace, 0, KeyUp, IntPtr.Zero);
        }

        private static string Title(IntPtr window)
        {
            var length = GetWindowTextLength(window);
            if (length <= 0) return "";
            var buffer = new StringBuilder(length + 1);
            GetWindowText(window, buffer, buffer.Capacity);
            return buffer.ToString();
        }
    }
}
