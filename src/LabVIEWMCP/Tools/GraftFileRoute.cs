// ============================================================================================
// GraftFileRoute.cs - lvai_graft_diagram written into the FILE: the scaffold's diagram takes the
// place of the supplied VI's, its terminals, references, events and local variables pointed at the
// supplied controls, with no LabVIEW, no project and no clipboard - so grafts run side by side.
// scripts/aixml-pylabview/heap_graft.py does the edit; what it refuses goes to LabVIEW's clipboard.
// Measured on 52 panel/scaffold pairs, 2026-12-24: docs/keep-supplied-front-panel.md §6m.
// ============================================================================================
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Infra;

namespace LabVIEWMcp.Tools;

internal static class GraftFileRoute
{
    internal const string Script = "pylv-graft-diagram.py";

    internal sealed record Request(string Panel, string Scaffold, string Output, bool Overwrite, bool CopyDescriptions,
                                   bool AllowNewControls, bool ReplaceDiagram, IReadOnlyList<string> Switches,
                                   string? ProjectPath, bool KeepAutomaticErrorHandling);

    /// <summary>The tool's answer, or the reason nothing was written here.</summary>
    internal sealed record Outcome(string? Answer, string? Kind, string? Detail);

    /// <summary>For tests: answers in place of the script run (output path, spec).</summary>
    internal static Func<string, JsonObject, Task<string>>? StandIn { get; set; }

    internal static JsonObject Spec(Request r) => new()
    {
        ["scaffoldViPath"] = r.Scaffold,
        ["panelViPath"] = r.Panel,
        ["allowNewControls"] = r.AllowNewControls,
        ["copyDescriptions"] = r.CopyDescriptions,
        ["switchControls"] = new JsonArray([.. r.Switches.Select(s => (JsonNode)s!)]),
        ["keepAutomaticErrorHandling"] = r.KeepAutomaticErrorHandling,
    };

    internal static async Task<Outcome> GraftAsync(Request r, int timeoutSeconds, CancellationToken ct)
    {
        // ---- what neither route grafts is refused here, before anything is written
        if (GraftTools.PathRefusal(r.Panel, r.Scaffold, r.Output, r.Overwrite) is { } paths) return new(paths, null, null);
        var (folders, problem) = ComposerSearch.Resolve(r.ProjectPath, null);
        if (problem is not null) return new(Json.Error("fileNotFound", problem, new { projectPath = r.ProjectPath }), null, null);
        var started = System.Diagnostics.Stopwatch.StartNew();
        var work = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "graft", Guid.NewGuid().ToString("N")[..12]);
        try
        {
            var panel = await GraftTools.ExportAsync(r.Panel, Path.Combine(work, "panel.xml"), timeoutSeconds, ct);
            var scaffold = await GraftTools.ExportAsync(r.Scaffold, Path.Combine(work, "scaffold.xml"), timeoutSeconds, ct);
            if (panel is null || scaffold is null)
                return new(null, "exportFailed", $"{(panel is null ? r.Panel : r.Scaffold)} could not be read.");
            var plan = GraftTools.Plan(panel, scaffold, r.AllowNewControls, inFile: true, replaceDiagram: r.ReplaceDiagram);
            if ((plan.Refusal ?? GraftTools.SwitchRefusal(panel, scaffold, r.Switches)) is { } refusal)
                return new(refusal, null, null);

            var existed = File.Exists(r.Output);
            string edited;
            if (StandIn is { } stand) edited = await stand(r.Output, Spec(r));
            else if (AixmlComposer.Locate(out var missing) is not { } setup) return new(null, "notProvisioned", missing);
            else
                edited = await new DiagramEditTools().EditAsync(r.Output, Script, Spec(r),
                    AixmlComposer.DonorArgs(setup, r.Output, folders), dryRun: false, verify: false, timeoutSeconds, ct,
                    from: r.Panel);
            var done = JsonNode.Parse(edited)!.AsObject();
            if (done["saved"]?.GetValue<bool>() != true)
                return new(null, done["errorKind"]?.GetValue<string>() ?? "fileRouteFailed",
                           ((done["error"] ?? done["errorMessage"])?.GetValue<string>() ?? "The edit script gave no answer.")
                           .Replace(" Nothing was written.", "").Trim() + Missing(done));

            // ---- the layout, then the verdict from the laid-out file
            var cleanUp = await new DiagramCleanup().RunAsync(r.Output, timeoutSeconds, ct, route: "auto");
            var reading = DiagramEditTools.ReadExecState is { } read
                ? await read(r.Output)
                : await new ExecStateTools().ReadAsync(r.Output, timeoutSeconds, ct);
            if (reading is { CouldNotOpen: true })
            {
                if (done["backupPath"]?.GetValue<string>() is { } backup) File.Copy(backup, r.Output, overwrite: true);
                else if (!existed) File.Delete(r.Output);
                return new(null, "viDoesNotLoad", "LabVIEW could not open the grafted VI, and the file as it was is back: " +
                                                  reading.OpenError);
            }
            var grafted = await GraftTools.ExportAsync(r.Output, Path.Combine(work, "grafted.xml"), timeoutSeconds, ct);
            var answer = Read(r, done, panel, scaffold, grafted, plan, reading);
            answer["cleanUpDiagram"] = cleanUp;
            answer["totalElapsedMs"] = started.ElapsedMilliseconds;
            return new(Json.Document(answer), null, null);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static string Missing(JsonObject done) =>
        (done["missing"] ?? done["detail"]?["missing"]) is JsonArray { Count: > 0 } m
            ? " " + string.Join("; ", m.Select(x => x?.ToString())) : "";

    /// <summary>The edit's answer in the fields lvai_graft_diagram has always had.</summary>
    internal static JsonObject Read(Request r, JsonObject done, XElement panel, XElement scaffold, XElement? grafted,
                                    GraftTools.GraftPlan plan, ExecStateReading? reading)
    {
        static JsonArray Names(IEnumerable<string> names) => new([.. names.Select(n => (JsonNode)n!)]);
        var check = grafted is null ? null : GraftTools.Verify(panel, scaffold, grafted, plan.New);
        var switched = grafted is null ? null : GraftTools.SwitchVerdict(grafted, r.Switches);
        // the discarded code took its own typedefs along
        var typedefs = r.ReplaceDiagram ? null
            : GraftTools.TypedefReferences(File.ReadAllBytes(r.Panel), File.ReadAllBytes(r.Output));
        var before = GraftTools.AutomaticErrorHandling(r.Panel);
        var after = GraftTools.AutomaticErrorHandling(r.Output);
        var ok = check is { Clean: true } && reading is not { Broken: true } && typedefs?.Kept != false
                 && (r.KeepAutomaticErrorHandling || after != true)
                 && (r.Switches.Count == 0 || switched?.All(kv => kv.Value) == true);
        var answer = new JsonObject
        {
            ["ok"] = ok,
            ["outputViPath"] = r.Output,
            ["route"] = OwnerDescriptionTools.FileRoute,
            ["panelViPath"] = r.Panel,
            ["scaffoldViPath"] = r.Scaffold,
            ["execState"] = reading?.State,
            ["executable"] = reading is null ? null : !reading.Broken,
            ["controlsGrafted"] = plan.Labels.Count,
            ["panelControlsUnused"] = Names(plan.Unused),
            ["newControls"] = Names(plan.New),
            ["wiringMatchesScaffold"] = check?.WiringMatches,
            ["wiringMismatches"] = check is null ? null : Names(check.Mismatches),
            ["nodeCountsMatch"] = check?.CountsMatch,
            ["inputsLeftUnwired"] = check is null ? null : Names(check.LostInputs),
            ["typedefReferences"] = typedefs?.Json,
            ["typedefsKept"] = typedefs?.Kept,
            // compared object by object in the rebuilt file, before it was written
            ["panelIdentical"] = plan.New.Count == 0,
            ["suppliedControlsUnchanged"] = true,
            ["descriptionsCopied"] = done["described"]?.DeepClone(),
            ["automaticErrorHandling"] = new JsonObject
            {
                ["supplied"] = before, ["output"] = after, ["kept"] = r.KeepAutomaticErrorHandling,
            },
            ["diagramReplaced"] = r.ReplaceDiagram && GraftTools.DiagramElements(panel) is > 0 and var n
                ? new JsonObject { ["elementsBefore"] = n } : null,
            ["savedAs"] = SaveVersions.Of(r.Output),
            ["scaffoldRecomposedFor"] = done["recomposedForVersion"]?.DeepClone(),
            ["backupPath"] = done["backupPath"]?.DeepClone(),
        };
        if (r.Switches.Count > 0)
        {
            answer["switchActions"] = switched is null ? null
                : new JsonObject(switched.Select(kv => new KeyValuePair<string, JsonNode?>(kv.Key, kv.Value)));
            answer["switchActionsWereLatched"] = new JsonObject(GraftTools.WereLatched(panel, r.Switches)
                .Select(kv => new KeyValuePair<string, JsonNode?>(kv.Key, kv.Value)));
        }
        if (reading is { Broken: true })
        {
            answer["errorKind"] = "notExecutableAfterGraft";
            answer["linkerErrors"] = reading.LinkerErrors;
            answer["errors"] = ExecStateTools.ErrorsNode(reading);
        }
        if (reading is null) answer["execStateNote"] = "Executability could not be read (is LabVIEW running?).";
        answer["note"] = ok
            ? "Grafted into the file with no LabVIEW, no project and no clipboard: the supplied panel is unchanged, the " +
              "program is the scaffold's, and the supplied VI's save version is kept. " +
              (plan.New.Count > 0 ? $"{plan.New.Count} NEW control(s) stand below the supplied ones - tidy them by hand. " : "") +
              "Run it (lvai_running_vi) to see it behave. A refnum stand-in still needs lvai_bind_control_references, " +
              "with the project active (lvai_open_file); a scaffold's `VI Server Reference` bound to a supplied " +
              "control's label needs nothing."
            : reading is { Broken: true }
                ? "The diagram is in the file, and LabVIEW reads the VI as NOT executable - `errors` says why. Read the " +
                  "SCAFFOLD's lvai_exec_state: broken there too, repair it there and graft again (overwrite). Where the " +
                  "scaffold is executable, call with route \"labview\"."
                : "The grafted VI failed a check above - read wiringMismatches, inputsLeftUnwired, typedefsKept, " +
                  "automaticErrorHandling and switchActions. outputViPath holds the attempt; the supplied VI is untouched.";
        return answer;
    }
}
