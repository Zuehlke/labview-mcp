// =============================================================================
// LabViewStateTools.cs - lvai_labview_state and lvai_vis_in_memory: looking at a
// running LabVIEW from outside, and asking it which VIs carry unsaved changes.
// =============================================================================
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// The two READ-ONLY tools of a colleague's restart route (fork, ported 2026-10-17), without the
/// restart: what a running LabVIEW looks like from outside - processes, windows sorted into kinds,
/// possible dialogs with a picture, LVAutoSave, CPU - and which VIs in memory carry unsaved
/// changes. The fork's lvai_restart_labview and lvai_answer_dialog are NOT ported: the machine
/// interface here has no call that closes a process or posts input.
/// </summary>
[McpServerToolType]
internal sealed class LabViewStateTools(LvaiConnection connection)
{
    private static readonly JsonSerializerOptions Indented = Json.Answer;

    internal const string MemoryHelperAixmlFileName = "lvai_vis_modified.xml";

    [McpServerTool(Name = "lvai_labview_state", ReadOnly = true,
                   Title = "LabVIEW from outside: processes, windows, dialogs, CPU")]
    [Description("""
        Status: LabVIEW from OUTSIDE - makes NO LabVIEW call, so it answers while the service is
        blocked, on any backend. Lists LabVIEW processes (pid, start, path, whether this server
        started one), the Nigel processes, the LVAutoSave folder and its file count, every LabVIEW
        window by kind, and one CPU sample.
        `unsaved` = window titles with `*` (labview-mcp scratch VIs marked `labviewMcpScratch`).
        `possibleDialogs` = visible windows that are not a VI, project or frame, plus untitled
        windows a frame owns or that sit beside a disabled frame, each with `reason`, class,
        buttons and text, and `screenshot` - a PNG path to READ, the only way to see which dialog it
        is. `hiddenUnrecognised` = hidden titled windows nothing explains (LabVIEW dialogs can report
        themselves invisible while on screen). A VI panel with a custom title is flagged too.
        CPU below 1 CPU s per 30 s is quiet - but idle is not safe: a modal dialog leaves LabVIEW
        idle. NOTHING is pressed, fronted or closed. A modified VI with no open window does not show
        here - use lvai_vis_in_memory. docs/labview-state.md.
        """)]
    public static async Task<string> LabViewStateAsync(
        [Description("Seconds of CPU sampling, 0 to skip (capped at 30)")] int cpuSampleSeconds = 5,
        [Description("Also list hidden system windows (normally left out)")] bool includeHiddenWindows = false,
        [Description(@"A PNG of each VISIBLE possible dialog, taken without fronting it, path under `screenshot`; only when a dialog is up.")]
        bool screenshots = true,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(async () =>
            (await StateAsync(Win32LabViewMachine.Instance, null, cpuSampleSeconds, includeHiddenWindows, ct,
                              screenshots)).ToJsonString(Indented));

    internal static async Task<JsonObject> StateAsync(ILabViewMachine machine, string? autoSaveDirectory,
        int cpuSampleSeconds, bool includeHiddenWindows, CancellationToken ct, bool screenshots = true)
    {
        var s = LabViewState.Take(machine, autoSaveDirectory);
        var now = machine.Now;

        var labview = new JsonArray();
        foreach (var p in s.LabView)
        {
            var row = LabViewState.ProcessJson(p, now);
            row["startedByThisServer"] = LabViewOwnership.IsServerStarted(p);
            labview.Add(row);
        }

        var counts = new JsonObject();
        foreach (var group in s.Windows.GroupBy(w => w.Kind).OrderBy(g => g.Key, StringComparer.Ordinal))
            counts[group.Key] = group.Count();

        JsonObject? cpu = null;
        var seconds = Math.Clamp(cpuSampleSeconds, 0, 30);
        if (seconds > 0 && s.Single is { } one)
            cpu = (await LabViewState.SampleCpuAsync(machine, one.Id, TimeSpan.FromSeconds(seconds), ct)).ToJson();

        var visibleOrFlagged = s.Windows.Where(w => includeHiddenWindows || w.Kind != WindowKinds.HiddenSystem);
        var processes = s.LabView.Count switch
        {
            0 => "notRunning",
            1 => "one",
            _ => "several: which one is meant is the user's call",
        };

        return new JsonObject
        {
            ["ok"] = true,
            ["at"] = s.At.ToString("yyyy-MM-dd HH:mm:ss"),
            ["labviewProcesses"] = processes,
            ["labview"] = labview,
            ["recordedAsThisServers"] = LabViewOwnership.ToJson(),
            ["nigelLocalService"] = LabViewState.ProcessesJson(s.NigelService, now),
            ["nigelChat"] = LabViewState.ProcessesJson(s.NigelChat, now),
            ["autoSave"] = s.AutoSave.ToJson(),
            ["windowCounts"] = counts,
            ["unsaved"] = new JsonArray([.. s.Unsaved.Select(w => (JsonNode)LabViewState.WindowJson(w))]),
            ["possibleDialogs"] = new JsonArray([.. s.Dialogs.Select(d => (JsonNode)LabViewState.DescribeDialog(machine, d, screenshots))]),
            ["hiddenUnrecognised"] = new JsonArray([.. s.HiddenUnrecognised.Select(d => (JsonNode)LabViewState.DescribeDialog(machine, d, false))]),
            ["windows"] = new JsonArray([.. visibleOrFlagged.Select(w => (JsonNode)LabViewState.WindowJson(w))]),
            ["cpu"] = cpu,
            ["note"] = "No LabVIEW call was made, on either backend. A modified VI with no open window " +
                       "does not show here, and nothing measured detects a running VI from outside: " +
                       "lvai_vis_in_memory reads the modification bits.",
        };
    }

    [McpServerTool(Name = "lvai_vis_in_memory", ReadOnly = true, OpenWorld = true,
                   Title = "VIs in memory, and which carry unsaved changes")]
    [Description("""
        Status: every VI in memory of the APPLICATION INSTANCES you name, with front-panel and
        block-diagram modification bits (nonzero = unsaved), each sorted as service, labview
        (start window), helper (labview-mcp's own and LVMCP scratch VIs) or other. Only modified,
        unreadable and `other` lines come back; only VIs and controls, never classes or libraries.
        `context` - a VI lives in exactly one instance:
          main    - LabVIEW's main instance, where a loose VI lives (both backends).
          project - the ACTIVE project's instance. With projectPath, another active project is
                    refused by name; none answers noActiveProject. Nothing is opened.
          addon   - NI's AI add-on's instance, where grpc helpers run; grpc only (pylabview refuses).
          all     - main, the active project if any, and addon on grpc.
        Each instance answers under `instances` with `onlyServiceAndHelpers`; top-level `modified`
        joins them, tagged by context. A probe run while a project is open may be adopted into it on
        its next save. On grpc the first call generates a helper, leaving an `LVMCP Validate` VI in
        memory - call it early in a session. A typedef .ctl or polymorphic VI has no diagram: its
        line reads diagram bits 0, its panel bits and path as any VI's. docs/labview-state.md.
        """)]
    public async Task<string> VisInMemoryAsync(
        [Description("main, project, addon or all (default all). See the description.")] string? context = null,
        [Description("With context project or all: the .lvproj that must be the ACTIVE one. Another active project is refused, nothing is opened.")] string? projectPath = null,
        [Description("Regenerate the helper VIs even when they already exist")] bool regenerateHelper = false,
        [Description("Local budget in seconds, per instance")] int timeoutSeconds = 60,
        [Description(AixmlBackend.RouteParameterDescription)] string? backend = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(backend, "lvai_vis_in_memory", async () =>
            {
                var asked = (context ?? Contexts.All).Trim().ToLowerInvariant();
                if (!Contexts.Known.Contains(asked))
                    return Json.Error("badArguments", $"context '{context}' is not one of {string.Join(", ", Contexts.Known)}.",
                        new { context });
                if (asked == Contexts.Addon && BackendRoute.OnPyLabview)
                    return Json.Error("contextNotReachable",
                        "The add-on's instance is where NI's service runs a helper; on pylabview helpers run " +
                        "over ActiveX, which reaches LabVIEW's main instance only. Use backend grpc for it.",
                        new { context = asked });

                var targets = asked == Contexts.All
                    ? BackendRoute.OnPyLabview ? [Contexts.Main, Contexts.Project] : new[] { Contexts.Main, Contexts.Project, Contexts.Addon }
                    : [asked];

                var instances = new JsonArray();
                var modified = new JsonArray();
                var generatedAny = false;
                var allRead = true;
                var allClean = true;
                foreach (var target in targets)
                {
                    var one = await ReadInstanceAsync(target, projectPath, explicitly: asked != Contexts.All,
                                                      regenerateHelper, timeoutSeconds, ct);
                    generatedAny |= one["helperGenerated"]?.GetValue<bool>() is true;
                    var state = one["state"]!.GetValue<string>();
                    if (state == "read")
                    {
                        allClean &= one["onlyServiceAndHelpers"]?.GetValue<bool>() is true;
                        foreach (var line in one["modified"]?.AsArray() ?? [])
                        {
                            var tagged = line!.DeepClone().AsObject();
                            tagged["context"] = target;
                            modified.Add(tagged);
                        }
                    }
                    else if (state != "noActiveProject" || asked != Contexts.All)
                    {
                        allRead = false;
                    }
                    instances.Add(one);
                }

                var answer = new JsonObject
                {
                    ["ok"] = allRead,
                    ["context"] = asked,
                    ["modified"] = modified,
                    ["onlyServiceAndHelpers"] = allRead && allClean,
                    ["instances"] = instances,
                };
                if (generatedAny)
                    answer["note"] = "A helper was generated by this call; on grpc the validation that comes " +
                                     "with it leaves an `LVMCP Validate` VI in memory. Generate at the start of " +
                                     "a session, not right before a close.";
                return answer.ToJsonString(Indented);
            }));

    /// <summary>
    /// Every VI LabVIEW holds in its main instance and in the active project's, by path - for a
    /// tool that is about to overwrite files (<see cref="StaleInMemoryGuard"/>). Null when neither
    /// instance could be read; nothing is opened, the helpers only list.
    /// </summary>
    internal async Task<Dictionary<string, (string Context, bool Modified)>?> PathsInMemoryAsync(
        int timeoutSeconds, CancellationToken ct)
    {
        var found = new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase);
        var readAny = false;
        foreach (var target in new[] { Contexts.Main, Contexts.Project })
        {
            var one = await ReadInstanceAsync(target, null, explicitly: false, regenerateHelper: false,
                timeoutSeconds, ct, reading =>
                {
                    foreach (var e in reading.Entries)
                        if (e.Path is { Length: > 0 } path)
                        {
                            try { found[Path.GetFullPath(path)] = (target, e.Modified); }
                            catch (Exception x) when (x is ArgumentException or NotSupportedException or PathTooLongException) { }
                        }
                });
            readAny |= one["state"]?.GetValue<string>() is "read" or "noActiveProject";
        }
        return readAny ? found : null;
    }

    /// <summary>The instances lvai_vis_in_memory can read.</summary>
    internal static class Contexts
    {
        public const string Main = "main";
        public const string Project = "project";
        public const string Addon = "addon";
        public const string All = "all";
        public static readonly string[] Known = [Main, Project, Addon, All];
    }

    internal const string ProjectHelperAixmlFileName = "lvai_vis_modified_project.xml";

    /// <summary>
    /// One instance read: the right helper, run where that instance is reachable, its lines parsed.
    /// `state` is read, noActiveProject, otherProjectActive or notRead.
    /// </summary>
    private async Task<JsonObject> ReadInstanceAsync(string target, string? projectPath, bool explicitly,
                                                     bool regenerateHelper, int timeoutSeconds, CancellationToken ct,
                                                     Action<VisInMemoryReading>? onReading = null)
    {
        var file = target == Contexts.Project ? ProjectHelperAixmlFileName : MemoryHelperAixmlFileName;
        var result = new JsonObject { ["context"] = target, ["instance"] = InstanceText(target) };

        var scripts = StatusTools.ScriptsDirectory();
        var aixml = scripts is null ? null : Path.Combine(scripts, file);
        var helperVi = Path.Combine(AixmlBackend.HelperFolder(), Path.ChangeExtension(file, ".vi"));
        if (aixml is null || !File.Exists(aixml))
            return NotRead(result, $"{file} was not found beside the exe (scriptsDirectory).");

        var (builtVi, failure, generated) = await BackendRoute.HelperAsync(aixml, helperVi, regenerateHelper,
            () => BackendRoute.ConvertAsync(connection, aixml, helperVi, timeoutSeconds, ct),
            timeoutSeconds, ct);
        result["helperViPath"] = builtVi;
        result["helperGenerated"] = generated;
        if (failure is not null) return NotRead(result, failure);

        // MAIN ON GRPC: the NI-built helper, run over ActiveX - a helper run through NI's service
        // runs in the add-on's instance, and ActiveX is the way into the main one.
        var overCom = target == Contexts.Main && !BackendRoute.OnPyLabview;
        var run = overCom
            ? await RunTools.RunOverComAsync(builtVi, null, 0, null, 0, timeoutSeconds, ct)
            : await new RunTools(connection).RunViAndReadValuesAsync(
                builtVi, inputsJson: null, includeRawXml: false, helperViPath: null, helperAixmlPath: null,
                regenerateHelper: false, timeoutSeconds, ct: ct);
        result["via"] = overCom || BackendRoute.OnPyLabview ? "ActiveX" : "NI's service";

        JsonObject? values = null;
        try { values = (JsonNode.Parse(run) as JsonObject)?["values"] as JsonObject; }
        catch (JsonException) { }
        if (values?["lines"] is null)
            return NotRead(result, "the helper answered no `lines` - " + Shorten(run));

        if (target == Contexts.Project)
        {
            var code = ErrorCodeOf(values);
            var activePath = values["project path"]?["value"]?.GetValue<string>();
            result["activeProject"] = string.IsNullOrEmpty(activePath) ? null : activePath;
            if (code == 1055 || string.IsNullOrEmpty(activePath))
            {
                result["state"] = "noActiveProject";
                result["problem"] = "No project is active, so there is no project instance to read" +
                                    (explicitly ? "." : " - skipped.");
                return result;
            }
            if (projectPath is { Length: > 0 } &&
                !string.Equals(Path.GetFullPath(projectPath), Path.GetFullPath(activePath),
                               StringComparison.OrdinalIgnoreCase))
            {
                result["state"] = "otherProjectActive";
                result["problem"] = $"The active project is '{activePath}', not '{projectPath}'. Its instance " +
                                    "was not read; nothing is activated here.";
                return result;
            }
            if (code is { } c && c != 0)
                return NotRead(result, $"the helper answered error {c} reading the project's instance.");
        }

        var lines = GraftTools.StringArray(values, "lines");
        // Both helper folders: a VI from either cache is ours, whichever backend left it in memory.
        string[] helperFolders = [Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "helpers"), ComposedHelpers.Root];
        var helperNames = VisInMemory.HelperNames(
            Directory.EnumerateFiles(scripts!, "*.xml"),
            helperFolders.Where(Directory.Exists).SelectMany(d => Directory.EnumerateFiles(d, "*.vi", SearchOption.AllDirectories)));
        // The running LabVIEW's own folder: what lies under it is the installation, not the user's.
        var installationRoot = LabViewState.Take(Win32LabViewMachine.Instance).Single?.Path is { } exe
            ? Path.GetDirectoryName(exe) : null;
        var reading = VisInMemory.Parse(lines, helperNames, installationRoot);
        onReading?.Invoke(reading);
        result["state"] = "read";
        foreach (var (key, value) in reading.ToJson())
            result[key] = value?.DeepClone();
        return result;
    }

    private static JsonObject NotRead(JsonObject result, string problem)
    {
        result["state"] = "notRead";
        result["problem"] = problem;
        return result;
    }

    private static string InstanceText(string target) => target switch
    {
        Contexts.Main => "LabVIEW's main application instance - VIs opened loose",
        Contexts.Project => "the active project's application instance - the project's VIs",
        _ => "NI's AI add-on's application instance - where NI's service runs a helper",
    };

    /// <summary>The code of the helper's `error out`, or null when it was not read.</summary>
    private static int? ErrorCodeOf(JsonObject values)
    {
        var xml = (values["error out"] as JsonObject)?["xml"]?.GetValue<string>();
        if (xml is null) return null;
        try
        {
            var code = System.Xml.Linq.XElement.Parse(xml).Elements()
                .FirstOrDefault(e => e.Name.LocalName == "I32" && (string?)e.Element("Name") == "code");
            return int.TryParse((string?)code?.Element("Val"), out var v) ? v : null;
        }
        catch (System.Xml.XmlException) { return null; }
    }

    private static string Shorten(string text) => text.Length <= 600 ? text : text[..600] + " …";
}
