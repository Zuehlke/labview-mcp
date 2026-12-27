// ============================================================================================
// ResaveCallersTools.cs - lvai_resave_callers: load every caller of a changed file through the
// project and SAVE it, so what LabVIEW adapted on load reaches the disk (docs/typedef-disconnect.md §16).
// ============================================================================================
using System.ComponentModel;
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// WHY (gap report 2026-12-14, item 6): after a typedef's element or an enum's item is removed,
/// its callers adapt when LabVIEW LOADS them, in memory only - on disk they keep the old type and
/// read DRIFT until something saves them. No tool saved a caller it had not changed itself.
/// </summary>
[McpServerToolType]
internal sealed class ResaveCallersTools
{
    /// <summary>The helper that saves ONE .ctl of the active project (lvai_resave_ctl's own).</summary>
    internal const string SaveCtlHelper = "lvai_resave_ctl";

    internal static bool IsCtl(string path) =>
        Path.GetExtension(path).Equals(".ctl", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Which callers were saved and, for each that was not, why. <paramref name="lines"/> are the
    /// VI helper's; it opens each file by its NAME IN MEMORY, which LabVIEW refuses for a .ctl with
    /// 1035 - so a typedef holding the changed one stayed old on disk, with no reason in the answer
    /// (2026-12-25). A .ctl counts by <paramref name="ctlCodes"/>, its own helper's error code.
    /// </summary>
    internal static (List<string> Saved, JsonArray NotSaved) Verdict(
        IReadOnlyList<string> callers, IReadOnlyList<ClassMembershipTools.VisLine> lines,
        IReadOnlyDictionary<string, int> ctlCodes, string? saveError)
    {
        var saved = new List<string>();
        var notSaved = new JsonArray();
        foreach (var caller in callers)
        {
            int? code = IsCtl(caller)
                ? ctlCodes.TryGetValue(caller, out var c) ? c : null
                : lines.Where(l => string.Equals(l.Path, caller, StringComparison.OrdinalIgnoreCase))
                       .Select(l => l.Saved || l.Code != 0 ? l.Code : (int?)null).FirstOrDefault();
            if (code == 0) { saved.Add(caller); continue; }
            notSaved.Add(new JsonObject
            {
                ["path"] = caller,
                ["errorCode"] = code,
                ["reason"] = code is not null ? $"LabVIEW answered Error {code} when it was saved."
                    : saveError ?? "LabVIEW did not hold it in the project's instance when the callers were saved.",
            });
        }
        return (saved, notSaved);
    }

    [McpServerTool(Name = "lvai_resave_callers", Destructive = true, OpenWorld = true,
        Title = "Load and save every caller of a changed file")]
    [Description("""
        Callers: after a `.ctl` (a typedef's element or an enum item removed or renamed) or a
        subVI changed, LOADS every VI and every `.ctl` holding it that the project lists and that links the file by path, through the
        project, and SAVES it - LabVIEW adapts a caller to the changed type on load, in memory only,
        so on disk it keeps the old type until saved. The project is opened and CLOSED again. A
        caller the project does not list is named, not touched (`notInProject`), and so is one in
        vi.lib, user.lib, instr.lib or LVAddons (`protected`). Read each caller afterwards with
        lvai_exec_state: a wire that no longer fits stays broken and is the user's to repair.
        A save through LabVIEW writes the running version (`saveVersionCheck`).
        """)]
    public async Task<string> ResaveCallersAsync(
        [Description("Absolute path to the changed .ctl, .vi or .vim")] string filePath,
        [Description("The .lvproj whose listed VIs are searched - opened, then closed")] string projectPath,
        [Description("Local budget in seconds, per step")] int timeoutSeconds = 300,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(async () =>
        {
            static JsonArray Array(IEnumerable<string> paths) => new([.. paths.Select(p => (JsonNode)p)]);
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)
                || Path.GetExtension(filePath).ToLowerInvariant() is not (".ctl" or ".vi" or ".vim"))
                return Json.Error("badArguments", $"No .ctl, .vi or .vim at '{filePath}'.", new { filePath });
            if (string.IsNullOrWhiteSpace(projectPath) || !File.Exists(projectPath))
                return Json.Error("badArguments", $"No .lvproj at '{projectPath}'.", new { projectPath });
            var file = Path.GetFullPath(filePath);
            var project = Path.GetFullPath(projectPath);

            var scan = CallerScan.Find(project, [file], [file], [], [".vi", ".vim", ".ctl"]);
            if (scan.InProject.Count == 0)
                return Json.Document(new JsonObject
                {
                    ["ok"] = true,
                    ["filePath"] = file,
                    ["callersSaved"] = new JsonArray(),
                    ["notInProject"] = Array(scan.NotInProject),
                    ["protected"] = Array(scan.Protected),
                    ["note"] = "No VI the project lists links the file, so nothing was opened or saved.",
                });

            var helpers = new HousekeepingHelpers();
            var (saveVi, _, failure) = await helpers.EnsureAsync(ClassMembershipTools.SaveHelper, timeoutSeconds, ct);
            if (failure is not null) return failure;
            var controls = scan.InProject.Where(IsCtl).ToList();
            string? saveCtl = null;
            if (controls.Count > 0)
            {
                (saveCtl, _, failure) = await helpers.EnsureAsync(SaveCtlHelper, timeoutSeconds, ct);
                if (failure is not null) return failure;
            }
            var steps = new JsonArray();
            var (opened, openFailure) = await helpers.OpenProjectAsync(project, timeoutSeconds, ct);
            steps.Add(new JsonObject { ["step"] = "openProject", ["answer"] = opened?.DeepClone() });
            if (openFailure is not null) return openFailure;
            var openedCallers = await helpers.OpenThroughProjectAsync(scan.InProject, project, timeoutSeconds, ct);
            steps.Add(new JsonObject { ["step"] = "openCallers", ["opened"] = openedCallers });
            var notOpened = openedCallers.Where(o => o?["errorCode"]?.GetValue<int>() is not 0)
                .Select(o => o!["viPath"]!.GetValue<string>()).ToList();

            // THE TYPEDEFS FIRST: a VI saved after them embeds the outer typedef as it is on disk
            var ctlCodes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var control in controls)
            {
                var (values, _) = await helpers.RunAsync(saveCtl!, new() { ["ctl path"] = control }, timeoutSeconds, ct);
                ctlCodes[control] = values is null ? -1 : HousekeepingHelpers.Code(values, "error out") ?? -1;
            }

            var (saved, saveError) = await helpers.RunAsync(saveVi!, new()
            {
                ["save listed"] = "true",
                ["save paths"] = DqmhFrameTools.StringArrayXml("save paths", [.. scan.InProject.Except(controls)]),
            }, timeoutSeconds, ct);
            var lines = saved is null ? [] : ClassMembershipTools.ParseLines(HousekeepingHelpers.Strings(saved, "lines"));
            var (savedPaths, notSaved) = Verdict(scan.InProject, lines, ctlCodes, saveError);
            steps.Add(new JsonObject { ["step"] = "saveCallers", ["helperError"] = saveError });

            var closed = await new CloseTools().CloseActiveProjectAsync(projectPath: project, ct: ct);
            steps.Add(new JsonObject { ["step"] = "closeProject", ["answer"] = HousekeepingHelpers.Parse(closed) });

            var ok = notSaved.Count == 0;
            return Json.Document(new JsonObject
            {
                ["ok"] = ok,
                ["filePath"] = file,
                ["callersSaved"] = Array(savedPaths),
                ["notSaved"] = notSaved,
                ["notOpened"] = Array(notOpened),
                ["notInProject"] = Array(scan.NotInProject),
                ["protected"] = Array(scan.Protected),
                ["steps"] = steps,
                ["note"] = ok
                    ? "Every caller the project lists was loaded and saved. Read them with lvai_exec_state: a caller " +
                      "whose wiring no longer fits the changed type is saved broken, as LabVIEW loads it."
                    : "Some callers were not saved (notSaved says why); they keep the old type on disk.",
            });
        }));
}
