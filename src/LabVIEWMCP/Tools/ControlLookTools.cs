using System.ComponentModel;
using System.Text.Json.Nodes;
using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// lvai_replace_controls: front-panel controls of an EXISTING VI replaced from a custom .ctl - one
/// by one, or a whole palette (Fuse Design System) by type. Issue #139: the binding tools look for
/// a typedef link, and the NXG controls are plain custom controls, so they answered `verified:
/// false` for a Replace that has no link to leave. This tool checks what such a Replace CAN be
/// checked by: the data type of each control before and after, and the .ctl's colours in the saved
/// panel. The mechanism and its measurement are in <see cref="ControlLook"/>.
/// </summary>
[McpServerToolType]
internal sealed class ControlLookTools(LvaiConnection connection)
{
    [McpServerTool(Name = "lvai_replace_controls", Destructive = true, OpenWorld = true,
                   Title = "Replace front-panel controls of a VI with custom .ctl files")]
    [Description("""
        Edit: replaces front-panel controls of an EXISTING VI with a CUSTOM CONTROL (.ctl) - also
        one that is NOT a typedef, such as the Fuse Design System's vi.lib\NXG_controls - and saves
        the VI in place, no regeneration. Each control is found by its LABEL and replaced through
        {LV.Control} Replace, which keeps label, data type, connector-pane slot, wiring and default
        value (measured on numerics, Booleans, strings, enums and error clusters). Name them in
        replacementsJson, or pass a controlStyle ("fuse", "silver", or a folder of .ctl files)
        for every control the palette has a type for. Verified from the FILE: `typeKept` per control (pylabview reader before and after) and
        `lookColoursArrived` (the .ctl's own colours found in the saved panel). A label the panel
        lacks is reported per control. A PALETTE LOOK of the control's own class - a Push Button
        made a Vertical Slide Switch, a Round LED a Square LED - is a `look` entry instead: for a
        Boolean written into the FILE with no LabVIEW (save version kept, diagram and types
        byte-identical, as LabVIEW's Replace saves it); a ring, or a VI LabVIEW holds, through
        LabVIEW (`fileRouteSkipped`). For a VI you are generating, pass controlStyle, ctl= or look=
        to lvai_generate_vi instead. Close any project holding the VI first.
        """)]
    public async Task<string> ReplaceControlsAsync(
        [Description(@"Absolute path to the .vi - it is saved in place")] string viPath,
        [Description("""
            JSON array of {"control": "<label>", "ctl": "<path to .ctl>"} - the path absolute or
            relative to the LabVIEW folder (vi.lib\NXG_controls\String\String Control NI_NXG.ctl) -
            or {"control": "<label>", "look": "<palette look>"}: Push Button, Rocker, Vert Rocker,
            Round LED, Square LED, Horizontal/Vertical Toggle Switch, Slide Switch, Vertical Slide
            Switch, OK Button, Cancel Button, Stop Button, Text Ring, Menu Ring. Entries here win
            over controlStyle for the same control.
            """)]
        string? replacementsJson = null,
        [Description(ControlLook.StyleParameterDescription)] string? controlStyle = null,
        [Description(PaletteLookReplace.RouteParameterDescription)] string? route = null,
        [Description("Local budget in seconds, per step")] int timeoutSeconds = 180,
        [Description(AixmlBackend.RouteParameterDescription)] string? backend = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(backend, "lvai_replace_controls", async () =>
        {
            var vi = Path.GetFullPath(viPath);
            if (!File.Exists(vi))
                return Json.Error("fileNotFound", $"No VI at '{vi}'.", new { viPath });
            if (string.IsNullOrWhiteSpace(replacementsJson) && string.IsNullOrWhiteSpace(controlStyle))
                return Json.Error("badArguments", "Name the controls in replacementsJson, or pass a controlStyle (\"fuse\", \"silver\" or a folder of .ctl files).");
            var root = LabViewContext.Resolve(vi).Root;
            var routeKey = route?.Trim().ToLowerInvariant();
            if (routeKey is not (null or "" or "file" or "labview"))
                return Json.Error("badArguments", $"route '{route}' is not one of file, labview (omit it for the default).");
            if (routeKey == "") routeKey = null;

            var wanted = new List<ControlLook.Replacement>();
            var looks = new List<PaletteLookReplace.Look>();
            if (!string.IsNullOrWhiteSpace(replacementsJson))
            {
                var (parsed, parsedLooks, bad) = Parse(replacementsJson, root);
                if (bad is not null) return Json.Error("badArguments", bad);
                wanted.AddRange(parsed);
                looks.AddRange(parsedLooks);
            }
            if (routeKey is not null && looks.Count == 0)
                return Json.Error("badArguments", "route applies to `look` entries only; a .ctl replacement always runs through LabVIEW.");

            var skipped = new List<JsonObject>();
            if (!string.IsNullOrWhiteSpace(controlStyle))
            {
                // THE STYLE IS MAPPED OVER THE VI's OWN EXPORT: the reader's AIXML carries every
                // control's type and direction, which is exactly what ControlLook.Rewrite reads
                if (AixmlComposer.Locate(out var missing) is not { } setup)
                    return Json.Error("backendNotAvailable", "The pylabview reader is needed to read the VI's controls: " + missing);
                var export = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "controllook", Guid.NewGuid().ToString("n") + ".xml");
                string text;
                try
                {
                    var read = await AixmlComposer.ReadAsync(setup, vi, export, timeoutSeconds, ct);
                    if (!read.Written)
                        return Json.Error("readFailed", $"'{Path.GetFileName(vi)}' could not be read: {read.Message}");
                    text = await File.ReadAllTextAsync(export, ct);
                }
                finally
                {
                    try { File.Delete(export); } catch (IOException) { }
                }
                IReadOnlyList<ControlLook.CtlEntry>? catalogue = null;
                if (ControlLook.ResolveStyle(controlStyle, root) is ({ Suffix: null } folderStyle, null))
                {
                    var (entries, problem) = await ControlLook.CatalogueAsync(folderStyle.Folder, timeoutSeconds, ct);
                    if (entries is null) return Json.Error("controlLookRefused", problem!);
                    catalogue = entries;
                }
                var plan = ControlLook.Rewrite(text, controlStyle, root, catalogue: catalogue);
                if (plan.Refusal is not null) return Json.Error("controlLookRefused", plan.Refusal);
                bool Named(string? l) => wanted.Any(w => w.Label == l) || looks.Any(k => k.Label == l);
                wanted.AddRange(plan.Replacements.Where(r => !Named(r.Label)));
                // a control the caller named explicitly is not "skipped" by the style
                skipped.AddRange(plan.Skipped.Where(s => !Named(s["control"]?.GetValue<string>())));
            }

            // THE LOOKS FIRST: the file route edits the file before LabVIEW opens it for a .ctl
            JsonObject? lookStep = looks.Count == 0 ? null
                : await PaletteLookReplace.RunAsync(connection, vi, looks, routeKey, BackendRoute.Current, timeoutSeconds, ct);
            if (wanted.Count == 0 && lookStep is not null)
            {
                lookStep.Remove("step");
                lookStep["viPath"] = vi;
                lookStep["savedAs"] = SaveVersions.Of(vi);
                lookStep["note"] = LookNote(lookStep);
                return Json.Document(lookStep);
            }
            var step = await ControlLook.RunAsync(connection, vi, BackendRoute.Current, wanted, timeoutSeconds, ct);
            if (skipped.Count > 0) step["skipped"] = new JsonArray([.. skipped.Select(s => (JsonNode)s)]);
            step.Remove("step");
            step["viPath"] = vi;
            if (lookStep is not null)
            {
                lookStep.Remove("step");
                step["paletteLooks"] = lookStep;
                if (lookStep["ok"]?.GetValue<bool>() != true) step["ok"] = false;
            }
            return Json.Document(step);
        }));

    /// <summary>replacementsJson -> .ctl replacements (every .ctl resolved) and palette looks; or why not.</summary>
    internal static (List<ControlLook.Replacement> Replacements, List<PaletteLookReplace.Look> Looks, string? Problem) Parse(
        string json, string? labviewRoot)
    {
        JsonNode? node;
        try { node = JsonNode.Parse(json); }
        catch (System.Text.Json.JsonException e) { return ([], [], "replacementsJson is not JSON: " + e.Message); }
        if (node is not JsonArray array || array.Count == 0)
            return ([], [], "replacementsJson must be a non-empty JSON array of {\"control\": \"<label>\", \"ctl\": \"<path>\"} " +
                            "or {\"control\": \"<label>\", \"look\": \"<palette look>\"}.");
        var list = new List<ControlLook.Replacement>();
        var looks = new List<PaletteLookReplace.Look>();
        for (var i = 0; i < array.Count; i++)
        {
            if (array[i] is not JsonObject o) return ([], [], $"replacementsJson[{i}] is not an object.");
            var unknown = o.Select(p => p.Key).Where(k => k is not ("control" or "ctl" or "look")).ToList();
            if (unknown.Count > 0)
                return ([], [], $"replacementsJson[{i}] has unknown key(s) {string.Join(", ", unknown)}; it takes control and ctl, or control and look.");
            var label = o["control"]?.GetValue<string>();
            var ctl = o["ctl"]?.GetValue<string>();
            var look = o["look"]?.GetValue<string>();
            if (string.IsNullOrEmpty(label) || (string.IsNullOrWhiteSpace(ctl) == string.IsNullOrWhiteSpace(look)))
                return ([], [], $"replacementsJson[{i}] needs control and EITHER ctl OR look.");
            if (list.Any(r => r.Label == label) || looks.Any(r => r.Label == label))
                return ([], [], $"replacementsJson names control '{label}' twice.");
            if (look is not null && !string.IsNullOrWhiteSpace(look))
            {
                if (PaletteLookReplace.Resolve(label, look) is not { } resolvedLook)
                    return ([], [], $"replacementsJson[{i}]: look '{look}' is not a palette look - known: {ControlLooks.Known}.");
                looks.Add(resolvedLook);
                continue;
            }
            if (ControlLook.ResolveCtl(ctl!, labviewRoot) is not { } resolved)
                return ([], [], $"replacementsJson[{i}]: '{ctl}' names no .ctl file (absolute, or relative to the LabVIEW folder" +
                                (labviewRoot is null ? ", and no LabVIEW installation was found)." : $" '{labviewRoot}')."));
            list.Add(new ControlLook.Replacement(label, resolved, "replacementsJson", false));
        }
        return (list, looks, null);
    }

    /// <summary>The answer's note for a call that only replaced palette looks.</summary>
    internal static string LookNote(JsonObject step)
    {
        var entries = (step["looks"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        if (!entries.Any(e => e["replaced"]?.GetValue<bool>() == true))
            return entries.Count > 0 && entries.All(e => e["unchanged"]?.GetValue<bool>() == true)
                ? "Nothing was written: every control named has that look already."
                : "NOTHING was replaced and nothing was written - read `looks`.";
        return (step["ok"]?.GetValue<bool>() == true ? "Replaced. " : "NOT every look was replaced - read `looks`. ") +
        (step["route"]?.GetValue<string>() switch
        {
            "file" => "Written into the file with no LabVIEW, as LabVIEW's Replace saves it: the control keeps its label, " +
                      "type, pane slot, wires and default, the body its top-left corner, same-part colours carry over; the " +
                      "block diagram and the type table are byte-identical and the save version is kept. Executability was " +
                      "not read (no LabVIEW) - nothing it depends on changed; lvai_exec_state confirms it.",
            "labview" => "Replaced through LabVIEW ({LV.Control} Replace with the style id) and saved by LabVIEW, which writes " +
                         "its own version - a project pinned to an older one needs lvai_save_for_previous.",
            _ => "Some looks were written into the file, others through LabVIEW (`fileRouteSkipped` says why).",
        });
    }
}
