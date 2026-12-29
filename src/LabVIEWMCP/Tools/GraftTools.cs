using System.ComponentModel;
using System.Security;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Putting a GENERATED block diagram into a VI whose FRONT PANEL must survive - a CLD exam
/// template, a customer's supplied panel.
///
/// WHY THIS IS A TOOL. Every other route here rebuilds a VI whole: ConvertAIXMLToVI writes a new
/// file, AIXML carries no panel geometry, decorations, styling or typedef identity, the surgical
/// ApplyAIXMLToVI is shut to a third-party client, and pylabview cannot compose nodes. So a supplied
/// panel was either lost or merged by hand in the IDE - copy the scaffold's diagram, paste, rewire
/// every terminal - which cost the Car Wash and ATM exam builds a manual step each. That merge is
/// scriptable: {LV.TopLevelDiagram} Select All / Copy Selection / Paste, then per supplied control
/// {LV.Terminal} Move, {LV.Control} Delete of the pasted duplicate, {LV.Wire} Terminals[] and
/// {LV.Terminal} Connect Wire, then {LV.VI} BD.Remove Bad Wires. Measured 2026-09-30 on the Car
/// Wash template: executable, wiring identical to the scaffold, typedef bindings kept, the front
/// panel render byte-identical to the template. docs/keep-supplied-front-panel.md.
///
/// THE VERDICT IS THE FILE. Every helper answers error 0 in states that are wrong - the first probe
/// saved an eBad VI with every cluster clean - so ok is decided afterwards from an export, the
/// execution state, the saved bytes and a render, never from the helpers' own counts.
/// </summary>
[McpServerToolType]
internal sealed class GraftTools
{
    internal const string PasteHelperFileName = "lvbd_graft_paste.xml";
    internal const string RewireHelperFileName = "lvbd_graft_rewire.xml";
    internal const string ClearHelperFileName = "lvbd_graft_clear.xml";

    [McpServerTool(Name = "lvai_graft_diagram", Destructive = true, OpenWorld = true,
                   Title = "Put a generated block diagram into a VI whose front panel must survive")]
    [Description("""
        Edit: puts a generated SCAFFOLD VI's block diagram into a COPY of a SUPPLIED VI
        (panelViPath -> outputViPath), wired to the supplied controls, so the supplied front panel
        survives untouched (layout, styles, typedef bindings, properties, icon). For a CLD exam
        template or customer panel - the MAIN GUI only; regenerate subVIs. The supplied VI is
        never changed. Written into the FILE by default: no LabVIEW, NO PROJECT, no clipboard,
        beside other calls. What that does not fit goes to LabVIEW's clipboard (`fileRouteSkipped`).
        The scaffold's controls carry EXACTLY the supplied labels and types (read them from the
        supplied VI's AIXML export) and its diagram is the finished program. A control an event, a
        reference or a local variable reads names the panel's typedef in the scaffold too
        (AIXML `ctl=`; `typePropagates` otherwise). `VI Server Reference` nodes bound to a control
        and local variables come along. Refused: a label whose kind or type differs; a scaffold
        control not on the panel (unless allowNewControls); a supplied diagram holding code
        (unless replaceDiagram, which DISCARDS the old code, keeping every control). The
        scaffold's file name must differ from the output's.
        New controls (allowNewControls) are listed under `newControls`. The connector pane is the
        SUPPLIED VI's: no new control - error in/out included - gets a slot.
        `ok` is decided from the file: execState 1, every terminal feeding the same sinks as in the
        scaffold, typedefs and supplied controls kept. A failed step puts the plain copy back.
        LABVIEW'S ROUTE needs an active project (projectPath opens it; `noActiveProject`) and the
        system clipboard, and runs ALONE; it refuses an unwired scaffold terminal
        (`scaffoldTerminalUnwired`) and a bound reference (`scaffoldBoundReferences` - use a
        ref{LV.<Class>} stand-in and lvai_bind_control_references there).
        To graft IN PLACE, copy the supplied VI aside, pass the
        copy as panelViPath and the original as outputViPath with overwrite; do not open the
        supplied VI first. `switchActions` true means the saved control is NOT latched. Enable
        automatic error handling, which exam templates carry ON, is cleared in the output
        (`automaticErrorHandling`; keepAutomaticErrorHandling keeps it). The
        rewired diagram is laid out with lvai_layout_diagram (`cleanUpDiagram`); the panel is not touched.
        docs/keep-supplied-front-panel.md.
        """)]
    public async Task<string> GraftDiagramAsync(
        [Description("Absolute path of the SUPPLIED VI whose front panel must survive. Never changed")]
        string panelViPath,
        [Description("Absolute path of the generated scaffold VI: same control labels and types, finished diagram")]
        string scaffoldViPath,
        [Description("Absolute path the grafted VI is written to - a copy of panelViPath. Must differ from both inputs")]
        string outputViPath,
        [Description("Overwrite outputViPath when it exists")] bool overwrite = false,
        [Description("Copy each scaffold control's non-empty description onto the supplied control")]
        bool copyDescriptions = true,
        [Description("Render the panel before and after and compare the images byte for byte")]
        bool comparePanel = true,
        [Description("Allow scaffold controls the supplied panel does not have: they are added as new controls, placed by LabVIEW")]
        bool allowNewControls = false,
        [Description("Empty the supplied diagram first when it already holds code - the old code is DISCARDED in the output, every control is kept")]
        bool replaceDiagram = false,
        [Description("Boolean controls to set to Switch When Pressed, ONE LABEL PER LINE")]
        string? switchActionControls = null,
        [Description("Absolute path of the .lvproj to make active before the graft when it is not; empty requires an active project")]
        string? projectPath = null,
        [Description("Keep the supplied VI's Enable automatic error handling as it is. Default false: the graft clears it")]
        bool keepAutomaticErrorHandling = false,
        [Description("Local budget in seconds, per step")] int timeoutSeconds = 180,
        [Description("Empty: written into the file with no LabVIEW, and LabVIEW's clipboard where the file route refuses " +
                     "(`fileRouteSkipped`). \"file\" refuses instead, \"labview\" skips the file route")]
        string? route = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(async () =>
        {
            Task<string> ThroughLabView() => GraftInLabViewAsync(panelViPath, scaffoldViPath, outputViPath, overwrite,
                copyDescriptions, comparePanel, allowNewControls, replaceDiagram, switchActionControls, projectPath,
                keepAutomaticErrorHandling, timeoutSeconds, ct);
            if (string.Equals(route, OwnerDescriptionTools.LabViewRoute, StringComparison.OrdinalIgnoreCase))
                return await ThroughLabView();
            var fileOnly = string.Equals(route, OwnerDescriptionTools.FileRoute, StringComparison.OrdinalIgnoreCase);
            if (!fileOnly && !string.IsNullOrWhiteSpace(route))
                return Json.Error("badArguments", $"route is \"file\" or \"labview\", not '{route}'.", new { route });
            if (string.IsNullOrWhiteSpace(panelViPath) || string.IsNullOrWhiteSpace(scaffoldViPath)
                || string.IsNullOrWhiteSpace(outputViPath))
                return await ThroughLabView();              // its own refusal

            var file = await GraftFileRoute.GraftAsync(new(Path.GetFullPath(panelViPath), Path.GetFullPath(scaffoldViPath),
                Path.GetFullPath(outputViPath), overwrite, copyDescriptions, allowNewControls, replaceDiagram,
                Lines(switchActionControls), projectPath, keepAutomaticErrorHandling), timeoutSeconds, ct);
            if (file.Answer is not null) return file.Answer;
            if (fileOnly)
                return Json.Error("fileRouteRefused", $"{file.Kind}: {file.Detail}",
                                  new { outputViPath, reason = file.Kind, detail = file.Detail });
            // LabVIEW's route is a project change (clipboard, project closed and reopened) and runs alone
            var (alone, busy) = await ParallelCalls.Shared.AloneFromInsideAsync(ParallelCalls.MaxWait, ct);
            if (alone is null) return ParallelCalls.RefusalJson("lvai_graft_diagram", busy!);
            string answer;
            using (alone) answer = await ThroughLabView();
            if (JsonNode.Parse(answer) is not JsonObject node) return answer;
            node["route"] = OwnerDescriptionTools.LabViewRoute;
            node["fileRouteSkipped"] = new JsonObject { ["reason"] = file.Kind, ["detail"] = file.Detail };
            return Json.Document(node);
        });

    /// <summary>The graft through LabVIEW's clipboard: what the file route refuses.</summary>
    private async Task<string> GraftInLabViewAsync(string panelViPath, string scaffoldViPath, string outputViPath,
        bool overwrite, bool copyDescriptions, bool comparePanel, bool allowNewControls, bool replaceDiagram,
        string? switchActionControls, string? projectPath, bool keepAutomaticErrorHandling, int timeoutSeconds,
        CancellationToken ct) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(async () =>
        {
            // ---- 0. arguments
            if (string.IsNullOrWhiteSpace(panelViPath) || string.IsNullOrWhiteSpace(scaffoldViPath)
                || string.IsNullOrWhiteSpace(outputViPath))
                return Json.Error("badArguments",
                    "panelViPath, scaffoldViPath and outputViPath are all required.",
                    new { panelViPath, scaffoldViPath, outputViPath });
            var panel = Path.GetFullPath(panelViPath);
            var scaffold = Path.GetFullPath(scaffoldViPath);
            var output = Path.GetFullPath(outputViPath);
            if (PathRefusal(panel, scaffold, output, overwrite) is { } refused) return refused;

            string? project = null;
            if (!string.IsNullOrWhiteSpace(projectPath))
            {
                project = Path.GetFullPath(projectPath);
                // A missing .lvproj answers 1025 from LabVIEW, naming nothing - refuse it here.
                if (!project.EndsWith(".lvproj", StringComparison.OrdinalIgnoreCase) || !File.Exists(project))
                    return Json.Error("fileNotFound", $"No .lvproj at '{project}' (projectPath).",
                                      new { projectPath = project });
            }

            // ---- 0b. the project. The helpers reach the IDE through the ACTIVE project; opening it
            // here, before anything is exported, is the order the agents used by hand after a
            // noActiveProject answer - one call where that took three.
            JsonObject? projectStep = null;
            if (project is not null)
            {
                var (active, step) = await TypedefCreateTools.EnsureProjectActiveAsync(
                    project, timeoutSeconds, ct);
                projectStep = step;
                if (!active)
                    return Json.Error("projectDidNotBecomeActive",
                        "projectPath was opened but did not become the active project, so nothing was " +
                        "grafted - read openProject. The supplied VI is untouched.",
                        new { projectPath = project, openProject = step });
            }

            // ---- 1. the copy, and what it and the scaffold carry
            // The checks read the COPY, never the supplied original: an export loads the VI, and the
            // original and the output usually share a file name - two same-named VIs from different
            // paths in one application instance is the Error 1051 shape.
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            var outputExisted = File.Exists(output);
            File.Copy(panel, output, overwrite: true);
            var work = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "graft",
                                    Guid.NewGuid().ToString("N")[..12]);
            var panelExport = await ExportAsync(output, Path.Combine(work, "panel.xml"), timeoutSeconds, ct);
            var scaffoldExport = await ExportAsync(scaffold, Path.Combine(work, "scaffold.xml"), timeoutSeconds, ct);
            if (panelExport is null || scaffoldExport is null)
                return Json.Error("exportFailed",
                    $"'{Path.GetFileName(panelExport is null ? output : scaffold)}' could not be exported.");
            var switches = Lines(switchActionControls);

            // ---- 1a. what the swap would silently delete, decided before the copy is touched
            if (BoundReferenceRefusal(panelExport, scaffoldExport) is { } bound)
            {
                if (!outputExisted) File.Delete(output);
                return bound;
            }

            // ---- 1b. replaceDiagram: empty the COPY's diagram, then plan against what is left.
            JsonObject? replaced = null;
            // The typedef baseline is the file the graft starts from: with replaceDiagram that is
            // the EMPTIED copy, since a typedef constant in the discarded code is gone on purpose.
            var typedefBaseline = File.ReadAllBytes(panel);
            if (replaceDiagram && DiagramElements(panelExport) > 0)
            {
                if (StatusTools.ScriptsDirectory() is not { } clearScripts)
                    return Json.Error("noScriptsDirectory", "The scripts folder next to the exe is missing.");
                var clearHelper = await HelperAsync(Path.Combine(clearScripts, ClearHelperFileName),
                                                    timeoutSeconds, ct);
                if (clearHelper.Failure is not null) return clearHelper.Failure;
                var cleared = JsonNode.Parse(await new RunTools().RunViAndReadValuesAsync(
                    clearHelper.Vi!, new JsonObject { ["Target Path"] = output }.ToJsonString(),
                    timeoutSeconds: timeoutSeconds, ct: ct)) as JsonObject;
                var clearError = ReadHelperError(cleared);
                if (clearError.Code is not null && clearError.Code != 0)
                {
                    try { File.Copy(panel, output, overwrite: true); } catch (IOException) { }
                    return HelperFailed("clear", clearError, output);
                }
                var clearValues = cleared?["values"] as JsonObject;
                replaced = new JsonObject
                {
                    ["elementsBefore"] = DiagramElements(panelExport),
                    // the helper writes "" for each control terminal it skipped
                    ["topLevelNodesDeleted"] = new JsonArray(StringArray(clearValues, "Deleted Classes")
                                                              .Where(c => c.Length > 0)
                                                              .Select(c => (JsonNode)c).ToArray()),
                    ["wiresDeleted"] = (clearValues?["Wires Deleted"] as JsonObject)?["value"]?.GetValue<string>(),
                    ["decorationsDeleted"] = (clearValues?["Decorations Deleted"] as JsonObject)?["value"]?.GetValue<string>(),
                    ["controlsKept"] = (clearValues?["Terminals Kept"] as JsonObject)?["value"]?.GetValue<string>(),
                };
                panelExport = await ExportAsync(output, Path.Combine(work, "panel-cleared.xml"), timeoutSeconds, ct);
                if (panelExport is null)
                    return Json.Error("exportFailed", $"'{Path.GetFileName(output)}' could not be exported after clearing.");
                replaced["elementsAfter"] = DiagramElements(panelExport);
                // A clear that leaves code behind used to fall through to Plan, whose refusal told
                // the caller to pass the replaceDiagram they had just passed and dropped these counts.
                if (LeftAfterClear(panelExport) is { Length: > 0 } left)
                {
                    if (!outputExisted) File.Delete(output);
                    else try { File.Copy(panel, output, overwrite: true); } catch (IOException) { }
                    return Json.Error("diagramNotEmptied",
                        $"replaceDiagram ran, but {left.Length} element(s) are still on the diagram, so " +
                        "nothing was grafted. The clear helper deletes what the top-level diagram's " +
                        "All Objects[] lists; these were not in it. The supplied VI is untouched.",
                        new { left, diagramReplaced = replaced });
                }
                typedefBaseline = File.ReadAllBytes(output);
            }

            var plan = Plan(panelExport, scaffoldExport, allowNewControls);
            var refusal = plan.Refusal ?? SwitchRefusal(panelExport, scaffoldExport, switches);
            if (refusal is not null)
            {
                if (!outputExisted) File.Delete(output);
                return refusal;
            }

            // A failed step past this point leaves outputViPath HALF-GRAFTED - measured when an
            // unwired scaffold terminal stopped the rewire. Every failure below puts the plain
            // supplied copy back, so the file on disk is never a partial result.
            string Failed(string answer)
            {
                try { File.Copy(panel, output, overwrite: true); } catch (IOException) { }
                return answer;
            }

            string? panelBefore = null, diagramBefore = null;
            if (comparePanel)
                (panelBefore, diagramBefore) = await RenderAsync(output, Path.Combine(work, "before"), timeoutSeconds, ct);

            // ---- 2. the helpers
            if (StatusTools.ScriptsDirectory() is not { } scripts)
                return Json.Error("noScriptsDirectory", "The scripts folder next to the exe is missing.");
            var pasteHelper = await HelperAsync(Path.Combine(scripts, PasteHelperFileName), timeoutSeconds, ct);
            if (pasteHelper.Failure is not null) return pasteHelper.Failure;
            var rewireHelper = await HelperAsync(Path.Combine(scripts, RewireHelperFileName), timeoutSeconds, ct);
            if (rewireHelper.Failure is not null) return rewireHelper.Failure;
            var run = new RunTools();

            // ---- 3. paste
            var pasted = JsonNode.Parse(await run.RunViAndReadValuesAsync(pasteHelper.Vi!,
                new JsonObject { ["Source Path"] = scaffold, ["Target Path"] = output }.ToJsonString(),
                timeoutSeconds: timeoutSeconds, ct: ct)) as JsonObject;
            var pasteValues = pasted?["values"] as JsonObject;
            var pasteError = ReadHelperError(pasted);
            if (pasteError.Code != 0)
                return Failed(HelperFailed("paste", pasteError, output));
            var before = StringArray(pasteValues, "Labels Before");
            var after = StringArray(pasteValues, "Labels After");

            // ---- 4. pair the duplicates with the supplied controls
            var pairing = Pair(before, after, plan.Labels, plan.New);
            if (pairing.Unpaired.Count > 0 || pairing.Leftover.Count > 0)
                return Failed(Json.Error("pairingFailed",
                    "The paste did not produce exactly one duplicate per scaffold control, so the " +
                    "duplicates cannot be swapped safely. outputViPath was put back to the plain " +
                    "supplied copy; LabVIEW may still hold the pasted one in memory, so close the " +
                    "project before a retry.",
                    new { unpaired = pairing.Unpaired, leftoverNewControls = pairing.Leftover,
                          labelsBefore = before, labelsAfter = after, outputViPath = output }));

            // ---- 5. swap and clean up
            //      Deleting a duplicate drops the event registered on it, and with it the TYPE of the
            //      frame's NewVal: the wire it feeds reads as broken until 5b, and Remove Bad Wires
            //      deleted it (Car Wash, 2026-12-22). So with such a wire the clean-up waits for 5b.
            var readsEventData = EventDataWired(scaffoldExport);
            var rewired = JsonNode.Parse(await run.RunViAndReadValuesAsync(rewireHelper.Vi!,
                new JsonObject
                {
                    ["Target Path"] = output,
                    ["Originals"] = ArrayXml("Originals", pairing.Pairs.Select(p => p.Original)),
                    ["Duplicates"] = ArrayXml("Duplicates", pairing.Pairs.Select(p => p.Duplicate)),
                    ["Copy Descriptions"] = copyDescriptions ? "true" : "false",
                    ["Switch Labels"] = ArrayXml("Switch Labels", switches),
                    ["Keep Broken Wires"] = readsEventData ? "true" : "false",
                }.ToJsonString(), timeoutSeconds: timeoutSeconds, ct: ct)) as JsonObject;
            var rewireValues = rewired?["values"] as JsonObject;
            var rewireError = ReadHelperError(rewired);
            var pairCodes = IntArray(rewireValues, "Pair Error Codes");
            var sinks = IntArray(rewireValues, "Sinks Reconnected");
            var sources = IntArray(rewireValues, "Sources Reconnected");
            var targetLeft = IntArray(rewireValues, "Target Left");
            var targetTop = IntArray(rewireValues, "Target Top");
            var finalLeft = IntArray(rewireValues, "Final Left");
            var finalTop = IntArray(rewireValues, "Final Top");
            var swaps = new JsonArray(pairing.Pairs.Select((p, i) => (JsonNode)new JsonObject
            {
                ["control"] = p.Original,
                ["duplicate"] = p.Duplicate,
                ["errorCode"] = At(pairCodes, i),
                ["sinksReconnected"] = At(sinks, i),
                ["sourcesReconnected"] = At(sources, i),
                ["placed"] = At(targetLeft, i) is { } tl && At(targetTop, i) is { } tt
                             && At(finalLeft, i) == tl && At(finalTop, i) == tt,
            }).ToArray());
            // The paste helper reached the IDE through the active project a moment ago, so a 1055
            // from the rewire is NOT "no project": it is an invalid reference inside the swap.
            if (rewireError.Code != 0)
                return Failed(HelperFailed("rewire", rewireError, output, swaps,
                                           projectProvedActive: true));

            // ---- 5b. put the EVENT registrations back. A static front-panel event is bound to the
            //      control it was registered on, and the swap deleted the duplicates it was bound
            //      to - measured 2026-09-30 on a producer loop: every frame came back with an EMPTY
            //      selector and the VI was eBad. The spec writer resolves a control by LABEL, so
            //      writing the scaffold's specs again lands them on the SUPPLIED controls.
            //      The same pass clears Enable automatic error handling, which a supplied template
            //      carries on and the copy kept (lvai_audit_files, 2026-11-21).
            var autoErrorBefore = AutomaticErrorHandling(output);
            var events = await ReregisterEventsAsync(Path.Combine(work, "scaffold.xml"), output, work,
                                                     clearAutomaticErrorHandling: autoErrorBefore == true
                                                                                  && !keepAutomaticErrorHandling,
                                                     timeoutSeconds, ct);
            if (events?["ok"]?.GetValue<bool>() == false)
                return Failed(Json.Document(new JsonObject
                {
                    ["ok"] = false,
                    ["errorKind"] = "eventReregistrationFailed",
                    ["error"] = "The diagram was grafted but the pylabview pass after it failed - " +
                                "writing the Event Structure's registrations back onto the supplied " +
                                "controls, or clearing automatic error handling (read events.steps). " +
                                "outputViPath was put back to the plain supplied copy.",
                    ["outputViPath"] = output,
                    ["swaps"] = swaps,
                    ["events"] = events,
                }));

            // ---- 5b2. the clean-up the rewire left out, now that every NewVal has its type again
            var badWires = readsEventData
                ? await new BadWireCleanup().RunAsync(output, timeoutSeconds, ct) : null;

            // ---- 5c. SCRIPTED WIRES ARE ALWAYS FOLLOWED BY A LAYOUT (the user's rule of
            //      2026-11-12): the rewire leaves every wire where Connect Wire drew it. The panel
            //      is not touched; the verdict below reads the laid-out file.
            var cleanUp = await new DiagramCleanup().RunAsync(output, timeoutSeconds, ct);

            // ---- 6. the verdict, from the file
            var exec = JsonNode.Parse(await new ExecStateTools().ExecStateAsync(
                output, timeoutSeconds: timeoutSeconds, ct: ct));
            var execState = (int?)exec?["execState"];
            var grafted = await ExportAsync(output, Path.Combine(work, "grafted.xml"), timeoutSeconds, ct);
            var check = grafted is null ? null : Verify(panelExport, scaffoldExport, grafted, plan.New);
            var typedefs = TypedefReferences(typedefBaseline, File.ReadAllBytes(output));

            bool? panelIdentical = null, diagramChanged = null;
            if (comparePanel)
            {
                var (panelAfter, diagramAfter) = await RenderAsync(output, Path.Combine(work, "after"), timeoutSeconds, ct);
                panelIdentical = SameBytes(panelBefore, panelAfter);
                diagramChanged = SameBytes(diagramBefore, diagramAfter) is { } same ? !same : null;
            }

            // With new controls the panel is SUPPOSED to change, so the image comparison can only
            // be reported; everything else still decides.
            var switchVerdict = grafted is null ? null : SwitchVerdict(grafted, switches);
            var autoErrorAfter = AutomaticErrorHandling(output);
            var ok = (keepAutomaticErrorHandling || autoErrorAfter == false) && execState == 1 && check is { Clean: true } && typedefs.Kept
                     && (plan.New.Count > 0 || panelIdentical != false) && diagramChanged != false
                     && (switches.Count == 0 || switchVerdict?.All(kv => kv.Value) == true);
            return Json.Document(new JsonObject
            {
                ["ok"] = ok,
                ["outputViPath"] = output,
                ["cleanUpDiagram"] = cleanUp,
                ["panelViPath"] = panel,
                ["scaffoldViPath"] = scaffold,
                ["execState"] = execState,
                ["controlsGrafted"] = pairing.Pairs.Count,
                ["panelControlsUnused"] = new JsonArray(plan.Unused.Select(u => (JsonNode)u).ToArray()),
                ["newControls"] = new JsonArray(plan.New.Select(u => (JsonNode)u).ToArray()),
                ["swaps"] = swaps,
                ["leftoverDuplicates"] = check is null ? null
                    : new JsonArray(check.Leftover.Select(l => (JsonNode)l).ToArray()),
                ["wiringMatchesScaffold"] = check?.WiringMatches,
                ["wiringMismatches"] = check is null ? null
                    : new JsonArray(check.Mismatches.Select(m => (JsonNode)m).ToArray()),
                // scaffold name -> name in the graft: LabVIEW names a dynamic event anew on the paste
                ["eventSourcesRenamed"] = check is null || check.EventSourcesRenamed.Count == 0 ? null
                    : new JsonObject(check.EventSourcesRenamed.Select(kv =>
                        new KeyValuePair<string, JsonNode?>(kv.Key, kv.Value))),
                ["nodeCountsMatch"] = check?.CountsMatch,
                ["inputsLeftUnwired"] = check is null ? null
                    : new JsonArray(check.LostInputs.Select(l => (JsonNode)l).ToArray()),
                ["typedefReferences"] = typedefs.Json,
                ["typedefsKept"] = typedefs.Kept,
                ["panelIdentical"] = panelIdentical,
                ["diagramChanged"] = diagramChanged,
                ["events"] = events,
                ["badWireCleanup"] = badWires,
                // read from the file before the pylabview pass and after the verdict's export
                ["automaticErrorHandling"] = new JsonObject
                {
                    ["supplied"] = autoErrorBefore,
                    ["output"] = autoErrorAfter,
                    ["kept"] = keepAutomaticErrorHandling,
                },
                ["diagramReplaced"] = replaced,
                ["openProject"] = projectStep,
                // label -> true when the saved file no longer carries style="latched" for it
                ["switchActions"] = switchVerdict is null || switches.Count == 0 ? null
                    : new JsonObject(switchVerdict.Select(kv =>
                        new KeyValuePair<string, JsonNode?>(kv.Key, kv.Value))),
                // label -> true when the SUPPLIED panel had it latched, i.e. this call switched it
                ["switchActionsWereLatched"] = switches.Count == 0 ? null
                    : new JsonObject(WereLatched(panelExport, switches).Select(kv =>
                        new KeyValuePair<string, JsonNode?>(kv.Key, kv.Value))),
                ["note"] = ok
                    ? (plan.New.Count > 0
                        ? $"Grafted, with {plan.New.Count} NEW control(s) added where LabVIEW put them " +
                          "and in the default style - tidy the panel layout by hand. The supplied " +
                          "controls are unchanged. "
                        : "Grafted. The supplied panel is unchanged and the program is the scaffold's. ") +
                      "Run it (lvai_run_vi_and_read_values runForMs) to see it behave, and render it " +
                      "to look at the diagram. The clipboard now holds the scaffold's diagram."
                    : "The grafted VI failed a check above - read automaticErrorHandling, execState, inputsLeftUnwired, leftoverDuplicates, " +
                      "wiringMismatches, typedefsKept and panelIdentical. outputViPath holds the " +
                      "attempt; the supplied VI is untouched.",
            });
        }));

    // ------------------------------------------------------------------ pure parts

    /// <summary>The saved Enable automatic error handling flag, read from the file with no
    /// LabVIEW (LvFileAudit), or null when the file cannot be read.</summary>
    internal static bool? AutomaticErrorHandling(string vi)
    {
        try { return LvFileAudit.Read(vi).AutomaticErrorHandling; }
        catch (Exception e) when (e is InvalidDataException or IOException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>The refusal for a path set that cannot be grafted safely, or null.</summary>
    internal static string? PathRefusal(string panel, string scaffold, string output, bool overwrite)
    {
        foreach (var (name, path) in new[] { ("panelViPath", panel), ("scaffoldViPath", scaffold) })
            if (!File.Exists(path))
                return Json.Error("fileNotFound", $"No VI at '{path}' ({name}).", new { path });
        if (!output.EndsWith(".vi", StringComparison.OrdinalIgnoreCase))
            return Json.Error("badArguments", "outputViPath must name a .vi.", new { outputViPath = output });
        if (string.Equals(output, panel, StringComparison.OrdinalIgnoreCase))
            return Json.Error("outputIsTheSuppliedVi",
                "outputViPath is the supplied VI itself. This tool never grafts into the original - " +
                "name a copy.", new { panelViPath = panel });
        if (string.Equals(output, scaffold, StringComparison.OrdinalIgnoreCase)
            || string.Equals(Path.GetFileName(output), Path.GetFileName(scaffold), StringComparison.OrdinalIgnoreCase))
            return Json.Error("outputNameClashesWithScaffold",
                "outputViPath has the scaffold's file name. LabVIEW holds one VI per name in an " +
                "application instance and both are opened in the same one - rename the scaffold.",
                new { scaffoldViPath = scaffold, outputViPath = output });
        if (File.Exists(output) && !overwrite)
            return Json.Error("outputExists",
                $"'{output}' exists. Pass overwrite true to replace it - and make sure LabVIEW does " +
                "not hold it in memory, or the helpers edit the stale copy.", new { outputViPath = output });
        return null;
    }

    internal sealed record Terminal(string Label, string Kind, string Type, XElement Element);

    /// <summary>Every front panel terminal of an export, by label, at any depth.</summary>
    internal static List<Terminal> Terminals(XElement vi) =>
        vi.Descendants().Where(e => e.Name.LocalName is "Control" or "Indicator")
          .Select(e => new Terminal((string?)e.Attribute("_name") ?? "", e.Name.LocalName,
                                    (string?)e.Attribute("type") ?? "", e))
          .ToList();

    internal sealed record GraftPlan(string? Refusal, IReadOnlyList<string> Labels, IReadOnlyList<string> Unused,
                                     IReadOnlyList<string> New);

    /// <summary>
    /// Whether the scaffold can be grafted onto the supplied panel, from the two exports alone. The
    /// refusals are the cases that would DAMAGE the panel the tool exists to protect: a scaffold
    /// control the panel lacks lands on it as a new control, and a diagram that already holds code
    /// would be merged with the scaffold's rather than replaced.
    /// <paramref name="inFile"/>: the file route, which replaces the diagram as a whole and moves no
    /// wire ends - supplied code only needs <paramref name="replaceDiagram"/>, and an unwired terminal is fine.
    /// </summary>
    internal static GraftPlan Plan(XElement panel, XElement scaffold, bool allowNewControls = false,
                                   bool inFile = false, bool replaceDiagram = false)
    {
        var p = Terminals(panel);
        var s = Terminals(scaffold);
        var dupPanel = p.GroupBy(t => t.Label).Where(g => g.Count() > 1).Select(g => g.Key).ToArray();
        var dupScaffold = s.GroupBy(t => t.Label).Where(g => g.Count() > 1).Select(g => g.Key).ToArray();
        if (dupPanel.Length > 0 || dupScaffold.Length > 0)
            return new(Json.Error("labelsNotUnique",
                "Controls are paired by label, so every label must be unique on both panels.",
                new { panel = dupPanel, scaffold = dupScaffold }), [], [], []);

        var code = DiagramElements(panel);
        if (code > 0 && !(inFile && replaceDiagram))
            return new(Json.Error("panelDiagramNotEmpty",
                $"The supplied VI's diagram already holds {code} node(s), structure(s) or constant(s). " +
                "The graft replaces an EMPTY diagram; merging two programs is not what it does. Pass " +
                "replaceDiagram true to DISCARD that code in the output and graft into the emptied " +
                "diagram - every control is kept, and the supplied VI itself is never changed.",
                new { elements = code }), [], [], []);

        var byLabel = p.ToDictionary(t => t.Label);
        var missing = s.Where(t => !byLabel.ContainsKey(t.Label)).Select(t => t.Label).ToArray();
        if (missing.Length > 0 && !allowNewControls)
            return new(Json.Error("scaffoldControlsNotOnPanel",
                "These scaffold controls are not on the supplied panel. Pasted, each would become a " +
                "new, unplaced control on it - rename them to a supplied label, remove them, or pass " +
                "allowNewControls true to add them on purpose.",
                new { missing, panelLabels = p.Select(t => t.Label).ToArray() }), [], [], []);

        var mismatched = s.Where(t => byLabel.TryGetValue(t.Label, out var q) && (q.Kind != t.Kind || q.Type != t.Type))
                          .Select(t => new { label = t.Label, scaffold = $"{t.Kind} {t.Type}",
                                             panel = $"{byLabel[t.Label].Kind} {byLabel[t.Label].Type}" })
                          .ToArray();
        if (mismatched.Length > 0)
            return new(Json.Error("controlTypeMismatch",
                "A scaffold control differs from the supplied one of the same label in kind or type. " +
                "A typedef is compared by the type it wraps - both exports write it bare.",
                new { mismatched }), [], [], []);

        // AN UNWIRED SCAFFOLD TERMINAL BREAKS THE SWAP: its duplicate has no wire, the rewire reads
        // an invalid reference and answers 1055 - measured 2026-09-30 on a `stop` whose loop was
        // stopped by a constant. There are no wire ends to move, so wire it or leave it out.
        var unwired = s.Where(t => !IsWired(scaffold, t)).Select(t => t.Label).ToArray();
        if (unwired.Length > 0 && !inFile)
            return new(Json.Error("scaffoldTerminalUnwired",
                "These scaffold terminals are wired to nothing. The graft moves each supplied " +
                "control onto its duplicate's wire ends, and an unwired duplicate has none - the swap " +
                "fails on it. Wire each one, or remove it from the scaffold (a supplied control the " +
                "scaffold leaves out simply stays on the panel, listed under panelControlsUnused).",
                new { unwired }), [], [], []);

        var used = s.Select(t => t.Label).ToHashSet();
        return new(null, s.Select(t => t.Label).Where(byLabel.ContainsKey).ToArray(),
                   p.Select(t => t.Label).Where(l => !used.Contains(l)).ToArray(), missing);
    }

    /// <summary>
    /// Refuses a scaffold whose `VI Server Reference` nodes are bound to a control the graft SWAPS,
    /// or null. Such a node is bound to the scaffold's control; pasted, it is bound to the duplicate,
    /// and deleting the duplicate deletes the reference with it - in silence, measured on the ATM
    /// build of 2026-10-31. Re-binding needs scripting nobody has measured, so the documented route
    /// is named instead: a refnum stand-in, then lvai_bind_control_references.
    /// A reference to a NEW control (allowNewControls) is not refused: that control is not deleted.
    /// </summary>
    internal static string? BoundReferenceRefusal(XElement panel, XElement scaffold)
    {
        var swapped = Terminals(scaffold).Select(t => t.Label)
            .Intersect(Terminals(panel).Select(t => t.Label), StringComparer.Ordinal)
            .ToHashSet(StringComparer.Ordinal);
        var bound = scaffold.Descendants()
            .Where(e => (string?)e.Attribute("_name") == "VI Server Reference"
                        && (string?)e.Attribute("element") is { } label && swapped.Contains(label))
            .Select(e => new
            {
                element = (string)e.Attribute("element")!,
                uid = (string?)e.Attribute("uid"),
                outputs = (string?)e.Attribute("outputs"),
            })
            .ToArray();
        if (bound.Length == 0) return null;
        var labels = bound.Select(b => b.element).Distinct(StringComparer.Ordinal).ToArray();
        return Json.Error("scaffoldBoundReferences",
            $"The scaffold has {bound.Length} VI Server Reference node(s) bound to supplied control(s) " +
            $"({string.Join(", ", labels.Select(l => $"'{l}'"))}). The graft swaps each such control's " +
            "duplicate for the supplied one and that deletes the reference with it, so nothing was " +
            "grafted. Author a refnum STAND-IN control in its place (e.g. 'Start Ref' of type " +
            "ref{LV.Boolean}, the class of the control), wire it where the reference was, graft with " +
            "allowNewControls true, then call lvai_bind_control_references with " +
            "{\"<stand-in>\":\"<control>\"} (docs/keep-supplied-front-panel.md 6g).",
            new { boundReferences = bound });
    }

    /// <summary>
    /// How much code a diagram holds, from its export: nodes, subVI calls, structures and
    /// constants. A subVI is a `Call` element, not a `Node` - a diagram of nothing but subVI
    /// calls used to count as empty.
    /// </summary>
    internal static int DiagramElements(XElement vi) =>
        vi.Descendants().Count(e => e.Name.LocalName is "Node" or "Structure" or "Constant" or "Call");

    /// <summary>
    /// What a clear left on the TOP-LEVEL diagram, by export element and name - a structure's
    /// contents go with it, so only root-level elements are named.
    /// </summary>
    internal static string[] LeftAfterClear(XElement vi) =>
        vi.Elements()
          .Where(e => e.Name.LocalName is "Node" or "Structure" or "Constant" or "Call")
          .Select(e => $"{e.Name.LocalName} {(string?)e.Attribute("_name") ?? (string?)e.Attribute("target")}".TrimEnd())
          .ToArray();

    internal sealed record Pairing(IReadOnlyList<(string Original, string Duplicate)> Pairs,
                                   IReadOnlyList<string> Unpaired, IReadOnlyList<string> Leftover);

    /// <summary>
    /// Which new control is which supplied control's duplicate. The duplicates are the labels AFTER
    /// the paste that were not there BEFORE it - LabVIEW makes every pasted label unique by
    /// appending a number, measured as `Start 2` - and each must be its original's label plus
    /// " " plus digits, exactly one per scaffold label.
    /// </summary>
    internal static Pairing Pair(IReadOnlyList<string> before, IReadOnlyList<string> after,
                                 IReadOnlyList<string> scaffoldLabels, IReadOnlyList<string>? newLabels = null)
    {
        var fresh = after.ToList();
        foreach (var b in before) fresh.Remove(b);
        // A NEW control clashes with nothing on the panel, so it keeps its own label - it is not a
        // duplicate to swap, and it must not be mistaken for a leftover either.
        var unpairedNew = new List<string>();
        foreach (var n in newLabels ?? [])
            if (!fresh.Remove(n)) unpairedNew.Add(n);
        var pairs = new List<(string, string)>();
        var unpaired = new List<string>();
        foreach (var label in scaffoldLabels)
        {
            var pattern = new Regex("^" + Regex.Escape(label) + @" \d+$");
            var hits = fresh.Where(f => pattern.IsMatch(f)).ToList();
            if (hits.Count == 1)
            {
                pairs.Add((label, hits[0]));
                fresh.Remove(hits[0]);
            }
            else unpaired.Add(label);
        }
        return new(pairs, [.. unpaired, .. unpairedNew], fresh);
    }

    internal sealed record Check(bool Clean, IReadOnlyList<string> Leftover, bool WiringMatches,
                                 IReadOnlyList<string> Mismatches, bool CountsMatch,
                                 IReadOnlyList<string> LostInputs)
    {
        public IReadOnlyDictionary<string, string> EventSourcesRenamed { get; init; } =
            new Dictionary<string, string>();
    }

    /// <summary>
    /// Whether an Event Data Node of the scaffold feeds anything: its fields take their type from the
    /// event's registration, which the swap removes and the re-registration brings back.
    /// </summary>
    internal static bool EventDataWired(XElement vi) =>
        vi.Descendants("Node").Where(n => (string?)n.Attribute("_name") == "Event Data Node")
          .Any(n => Pins((string?)n.Attribute("outputs")).Any());

    private static string? Unowned(string? target) => target is null ? null : target[(target.LastIndexOf(':') + 1)..];

    /// <summary>
    /// The inputs the scaffold wires and the graft does not, as <c>Node:Increment.x</c>. The terminal
    /// signatures above see only wires that end on a panel terminal: a NewVal wire into a subVI was
    /// lost beside <c>wiringMatchesScaffold: true</c> (2026-12-22). A subVI goes by its own name without
    /// the library: one that joined a library after the scaffold was generated is called by its name of
    /// then in the scaffold and by the library's in the graft (39 of 52 pairs, 2026-12-24).
    /// </summary>
    internal static IReadOnlyList<string> LostInputs(XElement scaffold, XElement grafted)
    {
        static List<string> Wired(XElement vi) =>
            [.. vi.Descendants().Where(e => e.Name.LocalName is "Node" or "Call")
                  .SelectMany(e => Pins((string?)e.Attribute("inputs"))
                      .Select(p => $"{e.Name.LocalName}:{(string?)e.Attribute("_name") ?? Unowned((string?)e.Attribute("target"))}.{p.Term}"))];
        var left = Wired(grafted);
        return [.. Wired(scaffold).Where(pin => !left.Remove(pin))];
    }

    /// <summary>
    /// The grafted export against the scaffold's: the panel's labels and nothing else, every scaffold
    /// terminal feeding - or fed by - the same element and terminal inside the same structure chain,
    /// the same number of nodes, structures, frames, tunnels and constants, and no input unwired
    /// that the scaffold wires.
    /// </summary>
    internal static Check Verify(XElement panel, XElement scaffold, XElement grafted,
                                 IReadOnlyList<string>? newLabels = null)
    {
        var panelLabels = Terminals(panel).Select(t => t.Label).ToHashSet();
        panelLabels.UnionWith(newLabels ?? []);
        var graftedTerminals = Terminals(grafted);
        var leftover = graftedTerminals.Select(t => t.Label).Where(l => !panelLabels.Contains(l)).ToList();

        var renamed = RenamedEventSources(scaffold, grafted);
        var scaffoldNamed = renamed.Count == 0 ? scaffold : WithEventSources(scaffold, renamed);
        var mismatches = new List<string>();
        var graftedByLabel = graftedTerminals.GroupBy(t => t.Label).ToDictionary(g => g.Key, g => g.First());
        foreach (var t in Terminals(scaffoldNamed))
        {
            if (!graftedByLabel.TryGetValue(t.Label, out var g))
            {
                mismatches.Add($"{t.Label}: missing from the grafted VI");
                continue;
            }
            var want = WiringSignature(scaffoldNamed, t);
            var got = WiringSignature(grafted, g);
            if (want != got) mismatches.Add($"{t.Label}: scaffold [{want}] grafted [{got}]");
        }

        string[] kinds = ["Node", "Structure", "CaseFrame", "Tunnel", "Constant", "ShiftReg"];
        var countsMatch = kinds.All(k => scaffold.Descendants(k).Count() == grafted.Descendants(k).Count());
        var lost = LostInputs(scaffold, grafted);
        return new(leftover.Count == 0 && mismatches.Count == 0 && countsMatch && lost.Count == 0,
                   leftover, mismatches.Count == 0, mismatches, countsMatch, lost)
               { EventSourcesRenamed = renamed };
    }

    /// <summary>
    /// The DYNAMIC event sources the graft names differently, scaffold name to grafted name.
    /// `&lt;Display&gt;: User Event` names its source by the LABEL in the registration refnum's type,
    /// and LabVIEW derives that label anew when it types the pasted diagram: the ATM graft of
    /// 2026-12-23 went in as `&lt;Display&gt;` and came back as `&lt;Display Event&gt;`, the same event in the
    /// same frame, and every terminal in it was reported as a wiring mismatch.
    /// A name counts as renamed only where it is GONE from the graft and the one in its place is
    /// NEW: two events that changed places keep both names, and that stays a mismatch.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> RenamedEventSources(XElement scaffold, XElement grafted)
    {
        var none = new Dictionary<string, string>();
        var before = EventSources(scaffold);
        var after = EventSources(grafted);
        if (before.Count != after.Count) return none;
        var map = new Dictionary<string, string>();
        for (var i = 0; i < before.Count; i++)
        {
            if (before[i] == after[i]) continue;
            if (after.Contains(before[i]) || before.Contains(after[i])) return none;
            if (map.TryGetValue(before[i], out var known) ? known != after[i] : map.ContainsValue(after[i]))
                return none;
            map[before[i]] = after[i];
        }
        return map;
    }

    /// <summary>A dynamic event source in a frame's selector; a control's name stands in quotes.</summary>
    private static readonly Regex EventSource = new("<([^<>]+)>", RegexOptions.CultureInvariant);

    private static IEnumerable<XElement> EventFramesOf(XElement vi) =>
        vi.Descendants("Structure").Where(s => (string?)s.Attribute("_name") == "Event Structure")
          .SelectMany(s => s.Elements("CaseFrame"));

    private static List<string> EventSources(XElement vi) =>
        [.. EventFramesOf(vi).SelectMany(f => EventSource.Matches((string?)f.Attribute("selector") ?? "")
                                                         .Select(m => m.Groups[1].Value))];

    private static XElement WithEventSources(XElement vi, IReadOnlyDictionary<string, string> renamed)
    {
        var copy = new XElement(vi);
        foreach (var frame in EventFramesOf(copy))
            if ((string?)frame.Attribute("selector") is { } selector)
                frame.SetAttributeValue("selector", EventSource.Replace(selector, m =>
                    renamed.TryGetValue(m.Groups[1].Value, out var name) ? $"<{name}>" : m.Value));
        return copy;
    }

    /// <summary>
    /// A terminal's wiring, independent of uids: the structures it sits in (by name), and each
    /// element reading its net - or, for an indicator, the element writing it - as tag, name and
    /// terminal. Uids differ between the scaffold and the graft because a paste renumbers.
    /// </summary>
    internal static string WiringSignature(XElement vi, Terminal t)
    {
        var byUid = vi.Descendants().Where(e => e.Attribute("uid") is not null)
                      .GroupBy(e => (string)e.Attribute("uid")!).ToDictionary(g => g.Key, g => g.First());
        var chain = new List<string>();
        for (var parent = (string?)t.Element.Attribute("uid_parent");
             parent is not null && parent != "root" && byUid.TryGetValue(parent, out var p);
             parent = (string?)p.Attribute("uid_parent"))
            chain.Add(Describe(p));
        chain.Reverse();

        var ends = new List<string>();
        if (t.Kind == "Control")
        {
            var net = Net((string?)t.Element.Attribute("outputs"));
            if (net is not null)
                foreach (var e in vi.Descendants())
                    foreach (var (term, n) in Pins((string?)e.Attribute("inputs")))
                        if (n == net) ends.Add($"{Describe(e)}.{term}");
        }
        else if (Net((string?)t.Element.Attribute("inputs")) is { } net
                 && byUid.TryGetValue(net.Split('.')[0], out var source))
            ends.Add($"{Describe(source)}.{net[(net.IndexOf('.') + 1)..]}");
        ends.Sort(StringComparer.Ordinal);
        return string.Join("/", chain) + " -> " + string.Join(",", ends);
    }

    /// <summary>
    /// Whether a terminal carries a wire in its export: a control whose net something reads, an
    /// indicator whose net something writes. A control is read through `inputs` AND through a
    /// structure's `selectin` (case selector), `timeoutin` (event timeout) or `maxin` (loop count) - a Start button feeding only
    /// a Case selector was refused as unwired on 2026-09-30.
    /// </summary>
    internal static bool IsWired(XElement vi, Terminal t)
    {
        if (t.Kind != "Control")
            return Net((string?)t.Element.Attribute("inputs")) is not null;
        var net = Net((string?)t.Element.Attribute("outputs"));
        return net is not null && vi.Descendants().Any(e => e != t.Element
            && (Pins((string?)e.Attribute("inputs")).Any(p => p.Net == net)
                || SinkNet(e, "selectin") == net || SinkNet(e, "maxin") == net
                || SinkNet(e, "timeoutin") == net || SinkNet(e, "workersin") == net));
    }

    private static string? SinkNet(XElement e, string attribute) =>
        (string?)e.Attribute(attribute) is { Length: > 0 } net ? net : null;

    private static string Describe(XElement e) =>
        $"{e.Name.LocalName}:{(string?)e.Attribute("_name") ?? (string?)e.Attribute("_id") ?? (string?)e.Attribute("selector") ?? ""}";

    private static string? Net(string? attribute) =>
        Pins(attribute).Select(p => p.Net).FirstOrDefault(n => n.Length > 0);

    private static IEnumerable<(string Term, string Net)> Pins(string? attribute)
    {
        if (string.IsNullOrEmpty(attribute)) yield break;
        foreach (var part in attribute.Split(','))
        {
            var colon = part.LastIndexOf(':');
            if (colon < 0) continue;
            var net = part[(colon + 1)..];
            if (net.Length > 0) yield return (part[..colon], net);
        }
    }

    internal sealed record Typedefs(bool Kept, JsonObject Json);

    /// <summary>
    /// How often each `.ctl` is named in the supplied VI and in the graft. A typedef the panel binds
    /// is referenced by name in its type descriptors; fewer references afterwards means a binding was
    /// lost. Measured 2026-09-30: 2 and 2 for each of the Car Wash template's typedefs.
    /// </summary>
    internal static Typedefs TypedefReferences(byte[] panel, byte[] grafted)
    {
        // Names are taken from the SUPPLIED file only and then counted as exact substrings in both,
        // so a byte that happens to precede a name in one file cannot make it a different name.
        // A name starts on a letter, digit, `_` or `-`: a dot or space before it is not part of it.
        var suppliedText = Encoding.Latin1.GetString(panel);
        var graftedText = Encoding.Latin1.GetString(grafted);
        var names = Regex.Matches(suppliedText, @"(?<![A-Za-z0-9 _\-])[A-Za-z0-9_\-][A-Za-z0-9 _\-\.]*?\.ctl")
                         .Select(m => m.Value).Distinct(StringComparer.Ordinal);
        static int Occurrences(string text, string name) =>
            Regex.Matches(text, Regex.Escape(name)).Count;
        var json = new JsonObject();
        var kept = true;
        foreach (var name in names)
        {
            var n = Occurrences(suppliedText, name);
            var m = Occurrences(graftedText, name);
            json[name] = new JsonObject { ["supplied"] = n, ["grafted"] = m };
            kept &= m >= n;
        }
        return new(kept, json);
    }

    /// <summary>
    /// A string array control's LabVIEW XML, as lvai_run_vi_and_read_values takes it.
    ///
    /// AN EMPTY ARRAY STILL CARRIES ONE ELEMENT, as a type template - which is how LabVIEW itself
    /// writes one (Dimsize 0 plus an empty String). Without it Unflatten From XML into a variant has
    /// no element to take the type from and refuses the value with Error 1103, so the run helper
    /// stops before the graft helper starts. Measured 2026-10-01: every graft with no
    /// switchActionControls - and every one whose pairs were all new controls - failed that way,
    /// 4 of 4 on a Web Browser panel, while the same call with the template ran clean.
    /// </summary>
    internal static string ArrayXml(string name, IEnumerable<string> items)
    {
        var list = items.ToList();
        var sb = new StringBuilder($"<Array><Name>{SecurityElement.Escape(name)}</Name><Dimsize>{list.Count}</Dimsize>");
        foreach (var item in list.Count == 0 ? [""] : list)
            sb.Append("<String><Name></Name><Val>").Append(SecurityElement.Escape(item)).Append("</Val></String>");
        return sb.Append("</Array>").ToString();
    }

    /// <summary>The elements of a flattened array value, honouring Dimsize.</summary>
    internal static List<string> StringArray(JsonObject? values, string name) =>
        Elements(values, name).Select(e => e.Element("Val")?.Value ?? "").ToList();

    internal static List<int?> IntArray(JsonObject? values, string name) =>
        Elements(values, name).Select(e => int.TryParse(e.Element("Val")?.Value, out var v) ? v : (int?)null).ToList();

    private static IEnumerable<XElement> Elements(JsonObject? values, string name)
    {
        var xml = (values?[name] as JsonObject)?["xml"]?.GetValue<string>();
        if (xml is null) return [];
        try
        {
            var root = XElement.Parse(xml);
            var items = root.Elements().Where(e => e.Name.LocalName is not ("Name" or "Dimsize")).ToList();
            return int.TryParse((string?)root.Element("Dimsize"), out var n) && n < items.Count
                ? items.Take(n) : items;
        }
        catch (System.Xml.XmlException) { return []; }
    }

    /// <summary>The code in a helper's `error out` cluster, or null when it cannot be read.</summary>
    internal static int? ErrorCode(JsonObject? values) =>
        ErrorCluster((values?["error out"] as JsonObject)?["xml"]?.GetValue<string>()).Code;

    /// <summary>The code and source of a flattened LabVIEW error cluster, or nulls.</summary>
    internal static (int? Code, string? Source) ErrorCluster(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return (null, null);
        try
        {
            var root = XElement.Parse(xml);
            string? Val(string element, string name) => root.Elements(element)
                .FirstOrDefault(e => (string?)e.Element("Name") == name)?.Element("Val")?.Value;
            return (int.TryParse(Val("I32", "code"), out var c) ? c : null, Val("String", "source"));
        }
        catch (System.Xml.XmlException) { return (null, null); }
    }

    /// <summary>Who stopped a graft helper's run, and with what.</summary>
    /// <param name="InRunHelper">True when lvai_run_vi_and_read_values' OWN helper failed - it
    /// refused an input before the graft helper started, so that helper has no `error out`.</param>
    internal sealed record HelperError(int? Code, string? Source, bool InRunHelper);

    /// <summary>
    /// The error of one lvai_run_vi_and_read_values answer for a graft helper. The graft helper's
    /// own `error out` decides when it ran; when it did NOT, the run helper's `helperErrorCode` and
    /// `helperErrorXml` hold the reason. Until 2026-10-01 only the first was read, so a refused
    /// input came back as "error (unreadable)" with `errorCode: null` - four times in a row on one
    /// graft, while the reason (1103, Unflatten From XML) sat one field over in the same answer.
    /// </summary>
    internal static HelperError ReadHelperError(JsonObject? answer)
    {
        var values = answer?["values"] as JsonObject;
        var (code, source) = ErrorCluster((values?["error out"] as JsonObject)?["xml"]?.GetValue<string>());
        if (code is not null) return new(code, source, false);
        if (answer?["helperErrorCode"] is JsonValue h && h.TryGetValue<int>(out var hc) && hc != 0)
            return new(hc, ErrorCluster(answer["helperErrorXml"]?.GetValue<string>()).Source, true);
        if (answer?["errorCode"] is JsonValue r && r.TryGetValue<int>(out var rc) && rc != 0)
            return new(rc, answer["errorMessage"]?.GetValue<string>(), true);
        // A Guard refusal from the run tool itself: {ok:false, errorKind, error}.
        if (answer?["errorKind"]?.GetValue<string>() is { } kind)
            return new(null, $"{kind}: {answer["error"]?.GetValue<string>()}", true);
        return new(null, null, false);
    }

    private static int? At(IReadOnlyList<int?> list, int i) => i < list.Count ? list[i] : null;

    private static bool? SameBytes(string? a, string? b) =>
        a is null || b is null || !File.Exists(a) || !File.Exists(b)
            ? null : File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));

    /// <summary>
    /// A helper's failure as an answer. `Error 1055` means "no active project" ONLY when nothing
    /// has yet proved one active: measured 2026-09-30, the rewire answered 1055 with the project
    /// plainly active, because an unwired scaffold terminal handed it an invalid wire reference -
    /// and calling that noActiveProject sent the reader after the wrong cause.
    /// </summary>
    internal static string HelperFailed(string step, HelperError error, string output,
                                        JsonArray? swaps = null, bool projectProvedActive = false)
    {
        var code = error.Code;
        var at = error.Source is { Length: > 0 } s ? $" at '{s}'" : "";
        string kind, message;
        if (error.InRunHelper)
        {
            // The graft helper never started, so none of its own diagnoses apply - a 1055 here is
            // a control NAME the run helper could not find, not a missing project.
            kind = $"{step}InputRefused";
            message = $"The {step} helper never ran: lvai_run_vi_and_read_values' own helper stopped " +
                      $"on error {code?.ToString() ?? "(none reported)"}{at} while setting its inputs." +
                      (code == 1103
                          ? " Error 1103 from Unflatten From XML means an array or cluster input was not " +
                            "a LabVIEW value; an EMPTY array written without a type template is the " +
                            "measured cause, and this tool writes one now - report it if it recurs."
                          : "");
        }
        else if (code == 1055 && !projectProvedActive)
        {
            kind = "noActiveProject";
            message = "No project is active in the IDE. Pass projectPath (the tool then opens it) or open " +
                      "one with lvai_open_file - the graft edits the VI in the IDE's own application " +
                      "instance, reached through the active project.";
        }
        else if (code == 1055)
        {
            kind = $"{step}ReferenceInvalid";
            message = $"The {step} helper met an invalid reference (Error 1055){at} although the project " +
                      "is active - the paste reached it. The usual cause is a scaffold terminal with no " +
                      "wire, which the plan now refuses.";
        }
        else
        {
            kind = $"{step}Failed";
            message = code is null
                ? $"The {step} helper returned no error cluster and no reason - neither the helper nor " +
                  "the run helper reported a code."
                : $"The {step} helper answered error {code}{at}.";
        }
        return Json.Error(kind,
            message + " outputViPath was put back to the plain supplied copy; the supplied VI is untouched.",
            new { step, errorCode = code, errorSource = error.Source,
                  failedIn = error.InRunHelper ? "runHelper" : $"{step}Helper",
                  outputViPath = output, swaps });
    }

    /// <summary>The labels of a one-per-line argument, trimmed, blanks dropped.</summary>
    internal static List<string> Lines(string? text) =>
        (text ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Distinct(StringComparer.Ordinal).ToList();

    /// <summary>
    /// Refuses a switch-action label that is not a boolean CONTROL of the grafted panel - supplied
    /// or scaffold (a new one) - before anything is pasted. An indicator has no mechanical action.
    /// </summary>
    internal static string? SwitchRefusal(XElement panel, XElement scaffold, IReadOnlyList<string> labels)
    {
        if (labels.Count == 0) return null;
        var booleans = Terminals(panel).Concat(Terminals(scaffold))
            .Where(t => t.Kind == "Control" && t.Type == "bool").Select(t => t.Label).ToHashSet();
        var bad = labels.Where(l => !booleans.Contains(l)).ToArray();
        return bad.Length == 0 ? null
            : Json.Error("switchActionNotABooleanControl",
                "switchActionControls names labels that are not boolean controls of the panel or the " +
                "scaffold. Only a boolean CONTROL has a mechanical action.",
                new { notBooleanControls = bad, booleanControls = booleans.Order().ToArray() });
    }

    /// <summary>
    /// For each requested label, whether the SAVED file no longer marks it latched. The export
    /// writes a latch `style` (`latched`, `latchWhenReleased`, ... - MechanicalAction) on a latched boolean, so this is read from
    /// the file rather than from the helper's own write - a helper that saved before its writes
    /// answered error 0 and changed nothing, measured on the previous build.
    /// </summary>
    internal static Dictionary<string, bool> SwitchVerdict(XElement grafted, IReadOnlyList<string> labels)
    {
        var byLabel = Terminals(grafted).GroupBy(t => t.Label).ToDictionary(g => g.Key, g => g.First());
        return labels.ToDictionary(l => l, l =>
            byLabel.TryGetValue(l, out var t) && !MechanicalAction.IsLatch((string?)t.Element.Attribute("style")));
    }

    /// <summary>
    /// For each requested label, whether the SUPPLIED panel marks it latched - the other half of
    /// switchActions, which reads only the saved file and so cannot tell "switched by this call"
    /// from "was a switch already". Asked for by the fourth Web Browser acceptance, 2026-10-02.
    /// </summary>
    internal static Dictionary<string, bool> WereLatched(XElement panel, IReadOnlyList<string> labels)
    {
        var byLabel = Terminals(panel).GroupBy(t => t.Label).ToDictionary(g => g.Key, g => g.First());
        return labels.ToDictionary(l => l, l =>
            byLabel.TryGetValue(l, out var t) && MechanicalAction.IsLatch((string?)t.Element.Attribute("style")));
    }

    // ------------------------------------------------------------------ plumbing

    /// <summary>
    /// Writes the scaffold's front-panel event specs again onto the grafted VI, or null when the
    /// scaffold has no Event Structure. The same chain lvai_generate_vi_with_events runs after its
    /// convert - strip the compiled code, one spec per frame, rebuild - preceded by a project
    /// CLOSE, because pylabview writes the file while LabVIEW would keep serving the copy the
    /// helpers just edited. The project that was active is OPENED AGAIN afterwards (`projectReopened`):
    /// lvai_bind_control_references needs it active, and leaving it closed cost one lvai_open_file per
    /// graft in the fifth Web Browser acceptance, 2026-10-02.
    /// User-event frames and the VI's own events (Panel Close?) are not touched: they are not bound
    /// to a panel control, so the swap leaves their registration alone.
    /// The same pylabview pass clears Enable automatic error handling when
    /// <paramref name="clearAutomaticErrorHandling"/> is set - and then runs even with no frame: a
    /// supplied exam template carries the setting on, the graft kept it, and every grafted main VI
    /// of the ATM and Car Wash builds (2026-11-05 to -18) was delivered with it (lvai_audit_files,
    /// docs/offline-audit-evaluation.md). Our VIs carry error in/out; the dialog it raises on an
    /// unwired error is not what they mean.
    /// </summary>
    private async Task<JsonObject?> ReregisterEventsAsync(string scaffoldXml, string output, string work,
                                                          bool clearAutomaticErrorHandling,
                                                          int timeoutSeconds, CancellationToken ct)
    {
        var reading = File.Exists(scaffoldXml) ? EventFrames.Read(scaffoldXml) : null;
        if (reading is null && !clearAutomaticErrorHandling) return null;
        reading ??= new EventFrames.Reading([], null, null);
        // A selector the reader REFUSES is not "no Event Structure": until 2026-10-15 both came
        // back as null here, so a scaffold whose frames could not be read was grafted with every
        // registration lost and answered `events: null` beside an eBad VI.
        if (reading.Refusal is not null && reading.RefusalKind != "noEventStructure")
            return new JsonObject
            {
                ["ok"] = false,
                ["framesRegistered"] = 0,
                ["refusalKind"] = reading.RefusalKind,
                ["note"] = "The scaffold's Event Structure could not be read, so no registration " +
                           "could be written back: " + reading.Refusal,
            };
        var frames = reading.Frames.Where(f => f.Control is not null).ToList();
        if (frames.Count == 0 && !clearAutomaticErrorHandling) return null;

        var steps = new JsonArray();
        bool? reopened = null;
        JsonObject Result(bool ok, string note) => new()
        {
            ["ok"] = ok,
            ["framesRegistered"] = ok ? frames.Count : 0,
            ["frames"] = new JsonArray(frames.Select(f => (JsonNode)$"[{f.Index}] {f.Control}: {f.Trigger}").ToArray()),
            ["userEventFramesLeftAlone"] = reading.Frames.Count(f => f.UserEvent is not null),
            ["viEventFramesLeftAlone"] = new JsonArray(reading.Frames.Where(f => f.OfVi)
                .Select(f => (JsonNode)$"[{f.Index}] {f.Trigger}").ToArray()),
            ["automaticErrorHandlingCleared"] = clearAutomaticErrorHandling ? ok : null,
            ["projectClosed"] = true,
            ["projectReopened"] = reopened,
            ["steps"] = steps,
            ["note"] = note,
        };
        if (PyLabview.Locate() is not { } bundle)
            return Result(false, PyLabview.NotProvisionedMessage());
        if (StatusTools.ScriptsDirectory() is not { } scripts)
            return Result(false, "The scripts folder next to the exe is missing.");

        // Read BEFORE the close - afterwards nothing is active to read.
        var (wasActive, _, activePath) = await new ActionTools().ProjectIsActiveAsync(timeoutSeconds, ct: ct);
        var closed = await new CloseTools().CloseActiveProjectAsync(
            
            timeoutSeconds: timeoutSeconds, ct: ct);
        steps.Add(new JsonObject { ["step"] = "closeProject", ["answer"] = JsonNode.Parse(closed) });

        var directory = Path.Combine(work, "events");
        var extract = JsonNode.Parse(await new PyLabviewTools().ExtractAsync(
            output, directory, annotate: false, timeoutSeconds, ct: ct));
        steps.Add(new JsonObject { ["step"] = "extract", ["answer"] = extract?.DeepClone() });
        if (extract?["mainXml"]?.GetValue<string>() is not { } mainXml)
            return Result(false, "pylabview could not read the grafted VI back.");
        var baseName = Path.GetFileNameWithoutExtension(mainXml);

        var strip = await EventStructureTools.RunScriptAsync(bundle, scripts, "pylv-strip-compiled.py",
            [directory, baseName], "strip", timeoutSeconds, ct);
        steps.Add(strip);
        if (strip["exitCode"]?.GetValue<int>() != 0)
            return Result(false, "Stripping the compiled code failed; nothing was registered.");

        if (clearAutomaticErrorHandling)
        {
            var (set, notFound) = ViExecutionSettings.Patch(mainXml,
                [new ViExecutionSettings.Field("Execution2", "DefaultErrorHandling", "0")]);
            steps.Add(new JsonObject
            {
                ["step"] = "clearAutomaticErrorHandling",
                ["fieldsSet"] = new JsonArray([.. set.Select(x => (JsonNode)x)]),
                ["fieldsNotFound"] = new JsonArray([.. notFound.Select(x => (JsonNode)x)]),
            });
            if (notFound.Length > 0)
                return Result(false, "The grafted VI's LVSR record lacks Execution2.DefaultErrorHandling, " +
                                     "so automatic error handling was not cleared and nothing was rebuilt.");
        }

        foreach (var frame in frames)
        {
            var step = await EventStructureTools.RunScriptAsync(bundle, scripts, "pylv-set-event-spec.py",
                [directory, baseName, frame.Index.ToString(), .. frame.SpecArguments],
                $"register[{frame.Index}] {frame.Control}", timeoutSeconds, ct);
            steps.Add(step);
            if (step["exitCode"]?.GetValue<int>() != 0)
                return Result(false, $"Registering frame {frame.Index} ('{frame.Control}') failed - " +
                                     "read that step's stdout and stderr: it names whether the label " +
                                     "was not found or the heap had a shape the writer did not expect.");
        }

        var rebuild = JsonNode.Parse(await new PyLabviewTools().RebuildAsync(
            mainXml, output, timeoutSeconds, ct: ct));
        steps.Add(new JsonObject { ["step"] = "rebuild", ["answer"] = rebuild?.DeepClone() });
        var rebuilt = rebuild?["ok"]?.GetValue<bool>() == true;

        // Only after the file is final: opening the project earlier would let LabVIEW serve the
        // copy pylabview is replacing.
        if (wasActive is true && activePath is { Length: > 0 } && File.Exists(activePath))
        {
            var open = JsonNode.Parse(await new ActionTools().OpenFileAsync(
                projectPath: activePath,
                timeoutSeconds: timeoutSeconds, ct: ct));
            steps.Add(new JsonObject { ["step"] = "reopenProject", ["answer"] = open?.DeepClone() });
            reopened = open?["projectBecameActive"]?.GetValue<bool>() == true;
        }
        var projectNote = reopened switch
        {
            true => " The active project was closed for the pylabview edit and OPENED AGAIN.",
            false => " The active project was closed for the pylabview edit and did NOT become active " +
                     "again - open it before lvai_bind_control_references (read the reopenProject step).",
            null => " No project was active before, so none was reopened.",
        };
        return rebuilt
            ? Result(true, $"{frames.Count} front-panel event frame(s) registered again on the supplied " +
                           "controls." + (clearAutomaticErrorHandling ? " Automatic error handling cleared." : "") +
                           projectNote)
            : Result(false, "Every spec was written but the rebuild failed." + projectNote);
    }

    internal static async Task<XElement?> ExportAsync(string vi, string target, int timeoutSeconds, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var answer = await new AixmlTools().ConvertViToAixmlAsync(
            vi, target, returnContent: true, maxContentChars: 0, timeoutSeconds, refresh: true, ct: ct);
        try
        {
            var xml = (JsonNode.Parse(answer) as JsonObject)?["xml"]?.GetValue<string>();
            return xml is null ? null : XElement.Parse(xml);
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or System.Xml.XmlException) { return null; }
    }

    /// <summary>The panel PNG and the top-level diagram PNG of one render, or nulls.</summary>
    private async Task<(string? Panel, string? Diagram)> RenderAsync(string vi, string folder,
                                                                     int timeoutSeconds, CancellationToken ct)
    {
        try
        {
            var answer = JsonNode.Parse(await new RenderTools().RenderDiagramsAsync(
                vi, outputDirectory: folder, timeoutSeconds: timeoutSeconds, ct: ct));
            var result = answer?["results"]?[0];
            var html = result?["htmlPath"]?.GetValue<string>();
            var diagram = result?["diagrams"]?[0]?.GetValue<string>();
            var panel = html is null ? null
                : Path.Combine(Path.GetDirectoryName(html)!, Path.GetFileNameWithoutExtension(html) + "p.png");
            return (panel, diagram);
        }
        catch (Exception e) when (e is not OperationCanceledException) { return (null, null); }
    }

    /// <summary>The helper for <paramref name="aixml"/>, COMPOSED into helpers-pylabview and run over ActiveX.</summary>
    internal static async Task<(string? Vi, string? Failure)> HelperAsync(
        string aixml, int timeoutSeconds, CancellationToken ct)
    {
        if (!File.Exists(aixml))
            return (null, Json.Error("helperMissing", $"No helper AIXML at '{aixml}'."));
        return (await BackendRoute.ComposedHelperAsync(aixml, timeoutSeconds, ct), null);
    }
}
