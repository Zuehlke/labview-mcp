using System.ComponentModel;
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Layout;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// lvai_layout_diagram: our own block-diagram layout, replacing LabVIEW's Clean Up Diagram.
///
/// THE SPLIT. LabVIEW reads and moves, the server decides. lvbd_layout_dump.xml walks every
/// diagram of the VI breadth first and hands back one text line per diagram, object and wire;
/// <see cref="DiagramLayout"/> computes where everything goes; lvbd_layout_apply.xml moves the
/// objects outer first, writes each structure's Frame Size, moves the tunnels, cleans up every
/// wire and saves. LabVIEW keeps wires and tunnels consistent through every Move, which is why
/// this is VI Server scripting and not a heap edit.
///
/// MEASURED 2026-10-16 before the engine existed, with an ORACLE: the original positions of a DQMH
/// Main.vi written back onto the copy NI's Clean Up had spread out. 219 objects moved, 217 landed to
/// the pixel (a loop's i and a subdiagram label are placed by LabVIEW), Frame Size set every structure
/// exactly - Bounds is read-only on a structure (error 1029), and Auto Size and ShrinkWrapStructs
/// grow but never shrink - and the render matched the original.
/// docs/diagram-layout.md has the measurements.
/// </summary>
[McpServerToolType]
internal sealed class DiagramLayoutTools
{
    internal const string DumpHelper = "lvbd_layout_dump.xml";
    internal const string ApplyHelper = "lvbd_layout_apply.xml";

    [McpServerTool(Name = "lvai_layout_diagram", Destructive = true, OpenWorld = true,
                   Title = "Lay out a VI's block diagram (our replacement for Clean Up Diagram)")]
    [Description("""
        Layout: rearranges a VI's whole block diagram and SAVES IT IN PLACE - our replacement for
        LabVIEW's Clean Up Diagram, for an existing VI as much as a generated one; a backup is kept
        under `backupPath`. Columns follow data flow, the error chain is one straight rail along the
        bottom, parallel structures stack, controls go left and indicators right (in a diagram with
        a structure or wide code, by their node where that crosses fewer wires), comments move with
        their anchor, loops and Case/Event structures are sized to their contents. Structure kinds
        not yet handled (sequences, timed loops, in-place, disable) move whole and are named in the
        answer. A DQMH Main.vi IS laid out when named here (only the automatic post-generation
        clean-up skips it). Our layout is always kept: a plan too dense for our engine is reported as
        `tooDense`, a saved result whose wires come out tangled as `tangled`. LabVIEW's Clean Up Diagram
        is no longer tried for them (switched off, LABVIEWMCP_NI_FALLBACK=1 on the server turns it back on).
        The saved file is opened again: one LabVIEW cannot load gets LabVIEW's own save of the
        layout back (`postLayoutUndone`), or the backup (`errorKind: loadFailed`).
        Needs no project open; for many VIs use lvai_layout_diagrams.
        BY DEFAULT THE LAYOUT IS WRITTEN IN THE FILE - diagram read, positions and wire tables
        written by pylabview, LabVIEW neither loads nor saves the VI, so a pinned save version is
        kept and no LabVIEW is needed; about 0.1 s a VI in a batch against 4 s. A VI LabVIEW holds
        in memory goes to LabVIEW's route instead (`fileRouteSkipped`). `verify` is then the load
        check alone (the file is opened in a RUNNING LabVIEW; `loadCheck` says whether).
        """)]
    public async Task<string> LayoutDiagramAsync(
        [Description("Absolute path of the VI to lay out. Saved in place")] string viPath,
        [Description("Compute and report the plan, change nothing")] bool dryRun = false,
        [Description("Dump the diagram again afterwards and compare it with the plan")] bool verify = true,
        [Description("Render the laid-out diagram to PNG, into renderDirectory")] bool render = false,
        [Description("Where the PNGs go when render is true; a temp folder otherwise")] string? renderDirectory = null,
        [Description("Local budget in seconds, per step")] int timeoutSeconds = 240,
        [Description("After the save, give each fan of two or more constants into one node staggered wires of our own. Skipped on a VI with compiled code")] bool routeFans = true,
        [Description(RouteDescription)] string? route = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(() => LayoutCoreAsync(viPath, dryRun, verify, render, renderDirectory, timeoutSeconds, ct, routeFans, route: route)));

    internal const string RouteDescription =
        "Who writes the layout. Omitted (or \"auto\"): the FILE route, unless LabVIEW holds the VI in memory or " +
        "does not say - then LabVIEW's (`fileRouteSkipped` says why). \"file\": positions and wires written into " +
        "the file with pylabview, LabVIEW takes no part; a VI LabVIEW holds is refused there (viInMemory, nothing " +
        "written). \"labview\": the objects moved by VI Server and the VI saved by LabVIEW, in the running version";

    /// <summary>The route an omitted `route` takes: the file route, stepping aside when LabVIEW
    /// holds the VI (2026-12-05; LabVIEW's until then). LABVIEWMCP_LAYOUT_READ=labview restores that.</summary>
    internal const string AutoRoute = "auto";

    /// <summary>Whether this `route` is the default that picks the file route unless the VI is held.</summary>
    internal static bool IsAuto(string? route) =>
        (route ?? "").Trim().ToLowerInvariant() is "" or AutoRoute
        && Environment.GetEnvironmentVariable("LABVIEWMCP_LAYOUT_READ") != "labview";

    /// <summary>How long the file route waits for LabVIEW to say which VIs it holds.</summary>
    internal const int MemoryCheckSeconds = 20;

    /// <summary>Whether a call with this <paramref name="route"/> ends on the file route.</summary>
    private static bool WantsFile(string? route) =>
        FileRoute(route, out _) == true || IsAuto(route)
        || Environment.GetEnvironmentVariable("LABVIEWMCP_LAYOUT_READ") == "file";

    /// <summary>The `route` argument read: true for the file route, false for LabVIEW's, or a refusal.</summary>
    internal static bool? FileRoute(string? route, out string? refusal)
    {
        refusal = null;
        switch ((route ?? "").Trim().ToLowerInvariant())
        {
            case "" or AutoRoute or "labview": return false;
            case "file": return true;
            default:
                refusal = Json.Error("badArguments", $"route is \"auto\", \"file\" or \"labview\", not '{route}'.", new { route });
                return null;
        }
    }

    [McpServerTool(Name = "lvai_layout_diagrams", Destructive = true, OpenWorld = true,
                   Title = "Lay out many VIs' block diagrams, in parallel workers")]
    [Description("""
        Layout: lvai_layout_diagram over MANY VIs in one call, each saved in place with a backup.
        viPaths: one absolute path per line; a FOLDER takes every .vi under it, so a whole project
        is one call. `parallel` workers run side by side. Answers one compact row per VI plus totals; a
        failed VI is named with its errorKind and the others go on. Past answerWithinSeconds it
        answers `stillRunning` with `progress` (VIs done, failed, in work): the layout goes on in the
        server, and the SAME call again collects the whole answer. By default every VI is laid out
        in its file with LabVIEW taking no part (see lvai_layout_diagram): a project of 82 VIs in
        9 s; with `verify` each file is then opened in a running LabVIEW (`loadCheck`).
        """)]
    public async Task<string> LayoutDiagramsAsync(
        [Description("The VIs, one absolute path per line; a folder takes every .vi under it")] string viPaths,
        [Description("Workers, 1-8")] int parallel = 4,
        [Description("Dump each diagram again afterwards and compare it with the plan")] bool verify = true,
        [Description("Local budget in seconds, per step and VI")] int timeoutSeconds = 240,
        [Description("Give each constant fan wire geometry of our own, as lvai_layout_diagram does")] bool routeFans = true,
        [Description("Answer within this many seconds; past it the layout goes on in the server and the " +
                     "SAME call again collects the answer (the client gives up at 60 s). Default 45, " +
                     "at most 47: a larger value is capped below the server's own 50 s answer")]
        int answerWithinSeconds = 45,
        [Description(RouteDescription)] string? route = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(() =>
        {
            // every path is checked before anything is detached: a typo answers at once
            var targets = ResolveTargets(viPaths, out var refusal);
            if (refusal is not null) return Task.FromResult(refusal);
            if (FileRoute(route, out var badRoute) is not { } fileRoute) return Task.FromResult(badRoute!);
            var key = LayoutManyKey(targets!, parallel, verify, routeFans,
                                    fileRoute ? "file" : IsAuto(route) ? AutoRoute : "labview");
            var progress = new LayoutProgress(targets!.Count);
            return ResumableCall.RunAsync("lvai_layout_diagrams", key, TimeSpan.FromSeconds(answerWithinSeconds),
                // the CLIENT's cancellation must not stop the run: a VI cut off between apply and
                // save is left half laid out
                () => LayoutManyAsync(targets, parallel, verify, timeoutSeconds, routeFans, CancellationToken.None, progress, route),
                "Call lvai_layout_diagrams again with the SAME arguments: it waits for this run and returns " +
                "its whole answer. Do not start other LabVIEW work meanwhile; every VI is saved as it is done.",
                ct, progress.ToJson, LayoutManyLabel(viPaths, targets.Count));
        }));

    /// <summary>How another call's refusal names a running batch: the lines it was given and the
    /// VI count, never the resolved paths (the key holds those).</summary>
    internal static string LayoutManyLabel(string? viPaths, int vis)
    {
        var lines = (viPaths ?? "").Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var first = lines.FirstOrDefault() ?? "";
        var more = lines.Length > 1 ? $" and {lines.Length - 1} more line{(lines.Length > 2 ? "s" : "")}" : "";
        return $"lvai_layout_diagrams over {vis} VI{(vis == 1 ? "" : "s")}: {first}{more}";
    }

    /// <summary>
    /// The VIs a viPaths argument names - a folder expands to every .vi under it - or a refusal
    /// naming the first line that is neither a file nor a folder.
    /// </summary>
    internal static List<string>? ResolveTargets(string? viPaths, out string? refusal)
    {
        refusal = null;
        var targets = new List<string>();
        foreach (var line in (viPaths ?? "").Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Directory.Exists(line))
                targets.AddRange(Directory.EnumerateFiles(line, "*.vi", SearchOption.AllDirectories)
                    .Select(Path.GetFullPath).Order(StringComparer.OrdinalIgnoreCase));
            else if (File.Exists(line)) targets.Add(Path.GetFullPath(line));
            else
            {
                refusal = Json.Error("viNotFound", $"No file or folder at '{line}'. Every line is checked before LabVIEW is asked anything.",
                                     new { line });
                return null;
            }
        }
        targets = targets.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (targets.Count == 0)
        {
            refusal = Json.Error("badArguments", "viPaths named no VI. Pass one absolute .vi path or folder per line.", new { viPaths });
            return null;
        }
        return targets;
    }

    /// <summary>
    /// What makes two lvai_layout_diagrams calls the SAME call: the resolved VIs in order and every
    /// argument that changes the work. The budgets are left out - a repeat with a longer
    /// answerWithinSeconds still collects the run it repeats.
    /// </summary>
    internal static string LayoutManyKey(IEnumerable<string> targets, int parallel, bool verify, bool routeFans,
                                         string route = "labview") =>
        string.Join("|", string.Join(";", targets.Select(t => t.ToUpperInvariant())), parallel, verify, routeFans,
                    route);

    /// <summary>How far a running lvai_layout_diagrams got - read into its `stillRunning` answer.</summary>
    internal sealed class LayoutProgress(int total)
    {
        private int done;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> inWork = new(StringComparer.OrdinalIgnoreCase);
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> failed = new();

        public void Started(string vi) => inWork[vi] = 0;

        public void Finished(string vi, bool ok)
        {
            inWork.TryRemove(vi, out _);
            if (!ok) failed.Enqueue(vi);
            Interlocked.Increment(ref done);
        }

        public JsonObject ToJson() => new()
        {
            ["vis"] = total,
            ["done"] = Volatile.Read(ref done),
            ["failedSoFar"] = new JsonArray(failed.Select(f => (JsonNode)Path.GetFileName(f)).ToArray()),
            ["inWork"] = new JsonArray(inWork.Keys.Order(StringComparer.OrdinalIgnoreCase)
                .Select(f => (JsonNode)Path.GetFileName(f)).ToArray()),
        };
    }

    internal async Task<string> LayoutManyAsync(List<string> targets, int parallel, bool verify, int timeoutSeconds,
                                                bool routeFans, CancellationToken ct, LayoutProgress? progress = null,
                                                string? route = null)
    {
        var workers = Math.Clamp(parallel, 1, 8);
        workers = Math.Min(workers, targets.Count);
        // ONE reading of LabVIEW's memory for the whole batch, before the first file is written
        var memory = WantsFile(route) ? await new StaleInMemoryGuard().ReadingAsync(MemoryCheckSeconds, ct) : null;
        var queue = new System.Collections.Concurrent.ConcurrentQueue<(int Index, string Vi)>(targets.Select((v, i) => (i, v)));
        var rows = new JsonObject?[targets.Count];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        async Task Worker(int w)
        {
            // a lane and helper VIs of its own; one worker alone keeps the default lane, so a
            // sequential run is exactly lvai_layout_diagram's
            if (workers > 1) LabViewCom.Lane.Value = $"lane{w}";
            while (queue.TryDequeue(out var job))
            {
                var t = System.Diagnostics.Stopwatch.StartNew();
                progress?.Started(job.Vi);
                JsonObject row;
                try
                {
                    var answer = JsonNode.Parse(await LayoutCoreAsync(job.Vi, dryRun: false, verify, render: false,
                        renderDirectory: null, timeoutSeconds, ct, routeFans, route: route, memory: memory)) as JsonObject ?? new JsonObject();
                    row = new JsonObject
                    {
                        ["viPath"] = job.Vi,
                        ["ok"] = answer["ok"]?.DeepClone() ?? false,
                        ["errorKind"] = answer["errorKind"]?.DeepClone(),
                        ["before"] = answer["before"]?.DeepClone(),
                        ["after"] = (answer["after"] ?? answer["planned"])?.DeepClone(),
                        ["landedOff"] = answer["landedOff"]?.DeepClone(), ["route"] = answer["route"]?.DeepClone(), ["layoutEngine"] = answer["layoutEngine"]?.DeepClone(), ["tangledFallback"] = answer["tangledFallback"]?.DeepClone(),
                        ["backupPath"] = answer["backupPath"]?.DeepClone(),
                        ["postLayoutUndone"] = answer["postLayoutUndone"]?.DeepClone(),
                        ["loadCheck"] = answer["loadCheck"]?.DeepClone(),
                        ["ms"] = t.ElapsedMilliseconds,
                        ["timingsMs"] = answer["timingsMs"]?.DeepClone(),
                    };
                    if (answer["ok"]?.GetValue<bool>() != true)
                        row["message"] = (answer["message"] ?? answer["error"] ?? answer["note"])?.DeepClone();
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    row = new JsonObject { ["viPath"] = job.Vi, ["ok"] = false, ["errorKind"] = "exception",
                                           ["message"] = e.Message, ["ms"] = t.ElapsedMilliseconds };
                }
                rows[job.Index] = row;
                progress?.Finished(job.Vi, row["ok"]?.GetValue<bool>() == true);
            }
        }
        await Task.WhenAll(Enumerable.Range(0, workers).Select(w => Task.Run(() => Worker(w), ct)));

        var failed = rows.Where(r => r?["ok"]?.GetValue<bool>() != true).ToList();
        var off = rows.Sum(r => r?["landedOff"]?.GetValue<int>() ?? 0);
        return Json.Document(new JsonObject
        {
            ["ok"] = failed.Count == 0 && off == 0,
            ["vis"] = targets.Count,
            ["laidOut"] = targets.Count - failed.Count,
            ["failed"] = failed.Count,
            ["landedOff"] = off,
            ["route"] = rows.Select(r => r?["route"]?.GetValue<string>()).FirstOrDefault(r => r is not null),
            ["parallel"] = workers,
            ["wallMs"] = clock.ElapsedMilliseconds,
            ["results"] = new JsonArray(rows.Select(r => (JsonNode?)r).ToArray()),
        });
    }

    /// <summary>
    /// The whole layout of one VI - hold, dump, plan, apply, strip, verify, render. The tool's body, and the `cleanUpDiagram` step every VI we write
    /// goes through (<see cref="DiagramCleanup"/>).
    /// </summary>
    internal async Task<string> LayoutCoreAsync(string viPath, bool dryRun, bool verify, bool render,
                                                string? renderDirectory, int timeoutSeconds, CancellationToken ct,
                                                bool routeFans = true, bool? fileApply = null, string? route = null,
                                                StaleInMemoryGuard.Reading? memory = null)
    {
        // THE FILE ROUTE (docs/diagram-layout.md 8), asked for with route "file" or, as before the
        // parameter, LABVIEWMCP_LAYOUT_READ=file:
        // the diagram is read from the file, positions AND wire tables are written into it, and
        // LabVIEW takes no part. `verify` is there the LOAD CHECK alone - the dump compared with the
        // plan is LabVIEW's, 150 s over 82 VIs against 9 and 289 objects "off" that LabVIEW itself
        // moved on load (8g); LABVIEWMCP_LAYOUT_CHECK=none drops the load check too.
        // LABVIEWMCP_LAYOUT_APPLY=file is the hybrid before it: positions written into the file, checked by the
        // verify step; a wire lost or an object far off -> the VI as it was, and the scripted apply
        if (FileRoute(route, out var badRoute) is not { } asked) return badRoute!;
        // an omitted route is the file route that steps aside (IsAuto, 2026-12-05), as the environment's is
        var readFile = asked || IsAuto(route) || Environment.GetEnvironmentVariable("LABVIEWMCP_LAYOUT_READ") == "file";
        // A VI LABVIEW HOLDS IN MEMORY IS NOT WRITTEN BEHIND ITS BACK (docs/diagram-layout.md 8j/8k):
        // LabVIEW goes on with its copy, answers the load check from it, and its next save writes
        // the old diagram over the layout. Asked for by name, the file route REFUSES such a VI;
        // chosen by the environment - the generating tools' own step - it steps aside for the
        // scripted route, and so does a reading that did not answer: a generate is never held up.
        string? fileRouteSkipped = null, memoryCheck = null;
        var verifyAsked = verify;
        if (readFile && !dryRun && !string.IsNullOrWhiteSpace(viPath) && File.Exists(viPath))
        {
            memory ??= await new StaleInMemoryGuard().ReadingAsync(MemoryCheckSeconds, ct, about: viPath);
            var path = Path.GetFullPath(viPath);
            if (memory.Held.TryGetValue(path, out var where))
            {
                if (asked)
                    return Json.Error("viInMemory",
                        $"LabVIEW holds '{path}' in memory ({where.Context} instance" +
                        (where.Modified ? ", with UNSAVED changes" : "") + "). Nothing was written. A layout " +
                        "written into the file is not seen by LabVIEW, and its next save of the VI writes the " +
                        "old diagram back. Release the VI first (lvai_close_active_project when it was opened " +
                        "through a project, lvai_close_vi for a VI opened on its own), or lay it out with " +
                        "route \"labview\", which moves the objects of the loaded VI.",
                        new { viPath = path, context = where.Context, unsavedChanges = where.Modified, nothingWritten = true });
                readFile = false;
                fileRouteSkipped = "viInMemory";
            }
            else if (!memory.Read)
            {
                if (asked) memoryCheck = "notRead";
                else { readFile = false; fileRouteSkipped = "memoryNotRead"; }
            }
        }
        // and asked again where the layout is written into the file, seconds later; LabVIEW's route
        // writes the VI it holds itself
        StaleInMemoryGuard.Rebuilding.Value = readFile && memory is not null
            ? StaleInMemoryGuard.Watch.Of(memory, viPath) : null;
        var noCheck = Environment.GetEnvironmentVariable("LABVIEWMCP_LAYOUT_CHECK") == "none" || (readFile && !verify);
        if (readFile) fileApply ??= true;
        if (noCheck || readFile) verify = false;
        if (fileApply is null && !dryRun && verify && Environment.GetEnvironmentVariable("LABVIEWMCP_LAYOUT_APPLY") == "file")
        {
            var first = await LayoutCoreAsync(viPath, dryRun, verify, render, renderDirectory, timeoutSeconds, ct, routeFans, true, route);
            if (JsonNode.Parse(first) is not JsonObject node || node["fileApply"]?["ok"]?.GetValue<bool>() != true) return first;
            var lost = node["errorKind"]?.GetValue<string>() == "wiresLost";
            var worst = node["worstOffsetPx"]?.GetValue<int>() ?? 0;
            if (!lost && worst <= 20 && node["ok"]?.GetValue<bool>() == true)
            {
                node["applyRoute"] = "file";
                return Json.Document(node);
            }
            var full = Path.GetFullPath(viPath);
            if (node["backupPath"]?.GetValue<string>() is { } was && File.Exists(was)) File.Copy(was, full, overwrite: true);
            var second = await LayoutCoreAsync(viPath, dryRun, verify, render, renderDirectory, timeoutSeconds, ct, routeFans, false, route);
            if (JsonNode.Parse(second) is not JsonObject again) return second;
            again["applyRoute"] = "scripted";
            again["fileApplyFellBack"] = lost ? "wiresLost" : node["ok"]?.GetValue<bool>() != true ? "failed" : $"off {worst} px";
            again["fileApplyMs"] = node["timingsMs"]?.DeepClone();
            return Json.Document(again);
        }
        if (string.IsNullOrWhiteSpace(viPath))
            return Json.Error("badArguments", "viPath is required.");
        var vi = Path.GetFullPath(viPath);
        if (!File.Exists(vi))
            return Json.Error("fileNotFound", $"No VI at '{vi}'.", new { viPath = vi });
        if (StatusTools.ScriptsDirectory() is not { } scripts)
            return Json.Error("noScriptsDirectory", "The scripts folder next to the exe is missing.");

        // ---- 0. the VI stays loaded from the dump to the apply: each helper opens it by path, and
        // a Caraya test VI took 1.6-2.5 s to load every time, twice per call (measured 2026-10-16)
        // where the time goes, per step, in the answer: a whole project is laid out VI by VI
        var timings = new JsonObject();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        void Lap(string step) { timings[step] = clock.ElapsedMilliseconds; clock.Restart(); }
        var hold = readFile ? null : await LabViewCom.HoldAsync(vi, timeoutSeconds, ct);
        Lap("hold");
        // LOADED BY ANOTHER CALL SINCE THE CHECK ABOVE, and nothing was written: what that check would
        // have answered - a refusal of the route asked for by name, LabVIEW's route otherwise
        async Task<string> LoadedMeanwhileAsync()
        {
            if (asked)
                return Json.Error("viInMemory", $"LabVIEW loaded '{vi}' while its layout was planned. Nothing was " +
                    "written. Release the VI first, or lay it out with route \"labview\".", new { viPath = vi, nothingWritten = true });
            DiagramCleanup.Unshare(vi);     // the plan in it never reached the file
            var again = await LayoutCoreAsync(viPath, dryRun, verifyAsked, render, renderDirectory, timeoutSeconds, ct,
                                              routeFans, null, "labview");
            if (JsonNode.Parse(again) is not JsonObject other) return again;
            other["fileRouteSkipped"] = "viInMemory";
            return Json.Document(other);
        }
        try
        {
            // ---- 1. read. On the file route the VI is extracted ONCE for every step that follows
            (int Clusters, int Names)? looks = null;
            if (readFile && Environment.GetEnvironmentVariable("LABVIEWMCP_LAYOUT_SHARE") != "0"
                && await new DiagramCleanup().ShareAsync(vi, timeoutSeconds, ct) is not null && !dryRun)
                // a cluster constant composed before 2026-12-08 becomes an icon, as the composer
                // writes one now - before the dump, so the plan lays out the icon (docs/diagram-layout.md 8s)
                looks = await new DiagramCleanup().ClusterIconsAsync(vi, timeoutSeconds, ct);
            var dump = readFile ? await new DiagramCleanup().FileDumpAsync(vi, timeoutSeconds, ct)
                : await DumpAsync(Path.Combine(scripts, DumpHelper), vi, timeoutSeconds, ct);
            if (dump.Failure is not null) return dump.Failure;
            var model = DiagramModel.Parse(dump.Lines!);
            if (Environment.GetEnvironmentVariable("LABVIEWMCP_LAYOUT_DUMPFILE") is { Length: > 0 } dumpTo)
                File.WriteAllLines(dumpTo, dump.Lines!);
            var before = TopOutline(model);
            Lap("dump");
            var arrows = await ArrowsAsync(vi, timeoutSeconds, ct);
            model.Arrows = arrows.Arrows;
            Lap("arrows");

            // ---- 2. decide
            var plan = DiagramLayout.Plan(model);
            Lap("plan");
            var answer = new JsonObject
            {
                ["viPath"] = vi,
                ["diagrams"] = model.Diagrams.Count,
                ["objects"] = model.AllObjects.Count(),
                ["wires"] = model.Diagrams.Values.Sum(d => d.Wires.Count),
                ["before"] = Outline(before),
                ["planned"] = Outline(plan.PredictedTop),
                ["moves"] = plan.Moves.Count,
                ["structuresSized"] = plan.Sizes.Count,
                ["tunnelsMoved"] = plan.Tunnels.Count,
                ["structuresKeptAsTheyAre"] = new JsonArray(plan.StructuresKeptAsTheyAre.Select(s => (JsonNode)s).ToArray()),
                ["route"] = readFile ? "file" : "labview",
                ["fileRouteSkipped"] = fileRouteSkipped,
                ["memoryCheck"] = memoryCheck is null ? null
                    : "notRead: LabVIEW did not say which VIs it holds. If it holds this one, its next save " +
                      "writes the old diagram back.",
                ["heldInMemory"] = hold is not null,
                ["commentArrows"] = arrows.Note is null ? arrows.Arrows.Count : arrows.Note,
                ["clustersAsIcons"] = looks?.Clusters,
                ["terminalNamesBeside"] = looks?.Names,
                ["timingsMs"] = timings,
            };
            // a diagram too dense for our engine is ALSO given to LabVIEW's Clean Up Diagram, and
            // the layout that crosses fewer data wires is kept (docs/diagram-layout.md, 6p)
            var dense = DiagramLayout.TooDense(model, plan, out var plannedCrossings, out var dataWires);
            answer["layoutEngine"] = LayoutEngineOurs;
            answer["plannedCrossings"] = plannedCrossings;
            answer["dataWires"] = dataWires;
            if (dense) answer["tooDense"] = true;
            if (dryRun)
            {
                answer["ok"] = true;
                answer["dryRun"] = true;
                answer["note"] = "Nothing was changed. Run again without dryRun to apply the plan." +
                                 (dense && NiFallbackEnabled ? " The plan crosses " + plannedCrossings + " data wires on " + dataWires +
                                          ": a real run also tries LabVIEW's Clean Up Diagram and keeps the one " +
                                          "that crosses fewer." : "");
                return Json.Document(answer);
            }

            // ---- 3. apply, on a backed-up VI
            var work = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "layout", Guid.NewGuid().ToString("N")[..12]);
            Directory.CreateDirectory(work);
            var backup = Path.Combine(work, Path.GetFileName(vi));
            File.Copy(vi, backup, overwrite: true);
            answer["backupPath"] = backup;
            var compiledBefore = BulkTools.ContainsCompiledCode(vi);

            // ---- 3a. too dense for us: LabVIEW's own clean-up, measured with the same count. NI
            // ahead -> keep it and stop here; otherwise our plan is applied over it - every move,
            // size and tunnel in the plan is an absolute position, so where NI left things does
            // not matter (verify says so if it did)
            if (dense && NiFallbackEnabled)
            {
                var kept = await TryNiCleanupAsync(vi, scripts, plannedCrossings, answer, timeoutSeconds, ct);
                Lap("niCleanup");
                if (kept)
                {
                    if (hold is not null) { await hold.DisposeAsync(); hold = null; }
                    answer["windowView"] = await new DiagramCleanup().FitViewAsync(vi, timeoutSeconds, ct);
                    Lap("fitView");
                    if (render)
                    {
                        var dir = renderDirectory ?? Path.Combine(work, "render");
                        answer["render"] = JsonNode.Parse(await new RenderTools().RenderDiagramsAsync(
                            vi, dir, timeoutSeconds: timeoutSeconds, ct: ct));
                        Lap("render");
                    }
                    answer["ok"] = true;
                    answer["note"] = "Our plan was too dense, and LabVIEW's Clean Up Diagram crossed fewer data " +
                                     "wires, so its layout was kept and ours not applied. Read niCleanup.";
                    return Json.Document(answer);
                }
            }

            // the file route and the hybrid: the positions go straight into the file,
            // and LabVIEW is left the wires and the save
            var applyPlan = plan;
            if (fileApply == true)
            {
                if (hold is not null) { await hold.DisposeAsync(); hold = null; }
                Lap("release");
                // the rebuild waits for the post pass where nothing reads the file in between
                var defer = readFile && !verify && !NiFallbackEnabled && !compiledBefore;
                var written = await new DiagramCleanup().WritePlanAsync(vi, FilePlan(model, plan), work, timeoutSeconds, ct, defer);
                answer["fileApply"] = written;
                Lap("fileApply");
                if (written["ok"]?.GetValue<bool>() == true)
                {
                    applyPlan = new LayoutPlan();
                    applyPlan.WireDiagrams.AddRange(plan.WireDiagrams);
                    applyPlan.SizeToText.AddRange(plan.SizeToText);
                }
            }
            // the wires as the file write left them: no helper run at all
            var ownWires = !ReferenceEquals(applyPlan, plan) && (readFile || Environment.GetEnvironmentVariable("LABVIEWMCP_LAYOUT_WIRES") == "file");
            if (IsLoaded(answer["fileApply"]?["rebuild"])) return await LoadedMeanwhileAsync();
            if (readFile && ReferenceEquals(applyPlan, plan))
            {
                answer["ok"] = false;
                answer["note"] = "The plan could not be written into the file (fileApply); nothing was changed.";
                return Json.Document(answer);
            }
            answer["wiresBy"] = ownWires ? "file" : "labview";
            JsonObject? run = new JsonObject();
            if (!ownWires)
            {
            var helper = await GraftTools.HelperAsync(Path.Combine(scripts, ApplyHelper), timeoutSeconds, ct);
            if (helper.Failure is not null) return helper.Failure;
            run = JsonNode.Parse(await new RunTools().RunViAndReadValuesAsync(helper.Vi!,
                ApplyInputs(vi, applyPlan).ToJsonString(), timeoutSeconds: timeoutSeconds, ct: ct)) as JsonObject;
            }
            var values = run?["values"] as JsonObject;
            var error = GraftTools.ReadHelperError(run);
            var moveResults = Records(values, "move results");
            var sizeResults = Records(values, "size results");
            var fitResults = Records(values, "size to text results");
            answer["commentsFitted"] = fitResults.Count(r => r.StartsWith("0;", StringComparison.Ordinal));
            var tunnelResults = Records(values, "tunnel results").Concat(Records(values, "shift register results"))
                .Concat(Records(values, "selector results")).Concat(Records(values, "dynamic left results"))
                .Concat(Records(values, "dynamic right results")).ToList();
            answer["helperErrorCode"] = error.Code;
            answer["moveErrors"] = moveResults.Count(r => !r.StartsWith("0;", StringComparison.Ordinal));
            answer["sizeErrors"] = sizeResults.Count(r => !r.StartsWith("0;", StringComparison.Ordinal))
                                   + fitResults.Count(r => !r.StartsWith("0;", StringComparison.Ordinal));
            answer["tunnelErrors"] = tunnelResults.Count(r => !r.StartsWith("0;", StringComparison.Ordinal));
            Lap("apply");
            if (error.Code is not null && error.Code != 0)
            {
                answer["ok"] = false;
                answer["note"] = $"LabVIEW answered error {error.Code} ({error.Source}). The VI may be partly " +
                                 "rearranged; the copy from before is under backupPath.";
                return Json.Document(answer);
            }

            // ---- 4. what LabVIEW made of it - while the VI is still held. The steps after it change
            // wire geometry and compiled code, never where an object is; run after them, the dump
            // had to load the VI cold again, and that was the largest step of a whole project:
            // 37 of 102 s over ATM_DQMH_Cold's 76 VIs, a Caraya test 1.8-2.1 s each (2026-10-18)
            if (verify)
            {
                var again = await DumpAsync(Path.Combine(scripts, DumpHelper), vi, timeoutSeconds, ct);
                if (again.Lines is not null)
                {
                    var after = DiagramModel.Parse(again.Lines);
                    if (Environment.GetEnvironmentVariable("LABVIEWMCP_LAYOUT_APPLY") == "file")
                    {
                        File.WriteAllLines(Path.Combine(work, "after.txt"), again.Lines);
                        File.WriteAllLines(Path.Combine(work, "before.txt"), dump.Lines!);
                        File.Copy(vi, Path.Combine(work, "after-apply.vi"), overwrite: true);
                    }
                    answer["after"] = Outline(TopOutline(after));
                    var (exact, off, worst) = Compare(plan, after);
                    answer["landedExactly"] = exact;
                    answer["landedOff"] = off;
                    answer["worstOffsetPx"] = worst;

                    // A LAYOUT MOVES THINGS, IT NEVER REMOVES A WIRE: a field build lost wires in
                    // one clean-up pass and regenerated the VI with clean-up off (report
                    // 2026-11-28). Counted with the same dump as before; fewer -> the VI as it was.
                    var wiresBefore = model.Diagrams.Values.Sum(d => d.Wires.Count);
                    var wiresAfter = after.Diagrams.Values.Sum(d => d.Wires.Count);
                    answer["wiresAfter"] = wiresAfter;
                    if (WiresLost(wiresBefore, wiresAfter))
                    {
                        if (hold is not null) { await hold.DisposeAsync(); hold = null; }
                        answer["ok"] = false;
                        answer["errorKind"] = "wiresLost";
                        try
                        {
                            File.Copy(backup, vi, overwrite: true);
                            answer["restored"] = true;
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                        {
                            answer["restored"] = false;
                            answer["restoreFailed"] = e.Message;
                        }
                        answer["note"] = $"The layout left {wiresAfter} wires of {wiresBefore}, so the VI was " +
                                         "put back as it was before (backupPath). Its diagram is unchanged; " +
                                         "report the VI - a layout must never drop a wire.";
                        return Json.Document(answer);
                    }
                }
                Lap("verify");
            }
            // LabVIEW's own save of the layout: what is put back when a later pylabview rewrite of
            // the file (strip, router, view) leaves one LabVIEW cannot load (step 6)
            var savedByLabview = Path.Combine(work, "saved-by-labview" + Path.GetExtension(vi));
            File.Copy(vi, savedByLabview, overwrite: true);
            var savedStamp = File.GetLastWriteTimeUtc(vi);

            // ---- 5. no compiled code may stay in a VI we wrote - and a pylabview edit must not run
            // under a VI LabVIEW holds, or LabVIEW keeps serving the copy it holds
            if (!compiledBefore && BulkTools.ContainsCompiledCode(vi))
            {
                if (hold is not null) { await hold.DisposeAsync(); hold = null; }
                answer["compiledCodeStripped"] = await new DiagramCleanup().StripCompiledAsync(vi, timeoutSeconds, ct);
                Lap("stripCompiled");
            }

            // ---- 5b-5d in one extraction, one process and one rebuild (docs/diagram-layout.md 7aa):
            // router, window view and wire metrics. NI's Clean Up, when switched on, needs the
            // steps apart - it measures, runs NI's clean-up and measures again
            if (hold is not null) { await hold.DisposeAsync(); hold = null; }
            if (!NiFallbackEnabled
                && await new DiagramCleanup().PostLayoutAsync(vi, routeFans, plan.CommentSizes, timeoutSeconds, ct) is { } post)
            {
                if (routeFans) answer["fanRouting"] = post.Routing;
                answer["windowView"] = post.View;
                if (post.Metrics is { } m)
                {
                    answer["wireMetrics"] = m.ToJson();
                    if (Tangled(m)) answer["tangled"] = true;
                }
                else answer["wireMetrics"] = "not read";
                Lap("postLayout");
                if (post.Routing["ok"]?.GetValue<bool>() != true)
                    return IsLoaded(post.Routing["rebuild"]) ? await LoadedMeanwhileAsync()
                        : NotWritten(vi, backup, answer, post.Routing["rebuild"]);
                goto measured;
            }

            // the post pass did not run: the plan as written still has to reach the file
            if (!await new DiagramCleanup().FlushAsync(vi, timeoutSeconds, ct)) return NotWritten(vi, backup, answer, null);

            // ---- 5b. constant fans: wire geometry of our own, after the save whose Clean Up Wire
            // would replace it (measured on Find Account, docs/diagram-layout.md section 6g)
            if (routeFans)
            {
                if (hold is not null) { await hold.DisposeAsync(); hold = null; }
                answer["fanRouting"] = await new DiagramCleanup().FanRouteAsync(vi, timeoutSeconds, ct, plan.CommentSizes);
                Lap("fanRouting");
            }

            // ---- 5c. the window's view over the code the layout moved: LabVIEW's save keeps the
            // old view, and a VI opened on an empty diagram (the user's screenshot, 2026-10-31)
            if (hold is not null) { await hold.DisposeAsync(); hold = null; }
            answer["windowView"] = await new DiagramCleanup().FitViewAsync(vi, timeoutSeconds, ct);
            Lap("fitView");

            // ---- 5d. our result as SAVED, measured: a tangled one is given to LabVIEW's Clean Up
            // as well, and NI's layout kept where its wires are drawn better (docs/diagram-layout.md 6q)
            if (!readFile) await TangledFallbackAsync(vi, scripts, work, answer, timeoutSeconds, ct);
            Lap("tangledCheck");

            measured:

            // ---- 6. the file as left on disk must still LOAD: a pylabview rewrite of it is
            // checked by opening it (docs/diagram-layout.md 7ag)
            // On the file route LabVIEW is not STARTED for it: without one running the file goes
            // unchecked, and the answer says so
            var checkable = !readFile || LabViewRuns();
            if (readFile)
                answer["loadCheck"] = noCheck ? "notAsked" : checkable ? "loaded" : "notRun: LabVIEW is not running";
            if (!noCheck && checkable && File.GetLastWriteTimeUtc(vi) != savedStamp
                && !await LoadsAfterRewriteAsync(vi, readFile ? null : savedByLabview, backup, answer, timeoutSeconds, ct))
            {
                if (readFile) answer["loadCheck"] = "refused";
                return Json.Document(answer);
            }
            Lap("loadCheck");

            if (render)
            {
                var dir = renderDirectory ?? Path.Combine(work, "render");
                answer["render"] = JsonNode.Parse(await new RenderTools().RenderDiagramsAsync(
                    vi, dir, timeoutSeconds: timeoutSeconds, ct: ct));
                Lap("render");
            }
            answer["ok"] = true;
            return Json.Document(answer);
        }
        finally
        {
            DiagramCleanup.Unshare(vi);
            if (hold is not null) await hold.DisposeAsync();
        }
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>A rebuild that was refused because LabVIEW had loaded the VI by then.</summary>
    private static bool IsLoaded(JsonNode? rebuild) => rebuild?["errorKind"]?.GetValue<string>() == "viInMemory";

    /// <summary>THE LAYOUT DID NOT REACH THE FILE: `ok` false, the VI as it was. Until 2026-12-22 only
    /// `fanRouting.ok` said so, and lvai_generate_vi answered `laidOut: true` over the composer's
    /// arrangement (docs/diagram-layout.md 8z).</summary>
    internal static string NotWritten(string vi, string backup, JsonObject answer, JsonNode? rebuild)
    {
        answer["ok"] = false;
        answer["errorKind"] = "layoutNotWritten";
        if (rebuild is not null) answer["rebuild"] = rebuild.DeepClone();
        try
        {
            if (!File.ReadAllBytes(vi).AsSpan().SequenceEqual(File.ReadAllBytes(backup))) File.Copy(backup, vi, overwrite: true);
            answer["restored"] = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            answer["restored"] = false;
            answer["restoreFailed"] = e.Message;
        }
        var busy = rebuild?["errorKind"]?.GetValue<string>() == "fileBusy";
        answer["note"] = "The layout was planned but could not be written into the file" +
                         (busy ? ": another program holds it open, or it is read-only" : "") +
                         ". The VI has its diagram from before. Lay it out again with lvai_layout_diagram.";
        return Json.Document(answer);
    }

    /// <summary>A layout that leaves fewer wires than it found lost some; more is not a loss
    /// (LabVIEW may split a wire at a moved tunnel).</summary>
    internal static bool WiresLost(int before, int after) => after < before;

    /// <summary>LabVIEW refused to OPEN the file - load error code 1 (a VCTP pylabview wrote
    /// wrong), 6 (a block diagram it could not read) - as against a VI that opens broken.</summary>
    internal static bool LoadRefused(ExecStateReading? r) =>
        r is { CouldNotOpen: true } && r.Source.Contains("load error", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A LAYOUT NEVER LEAVES A FILE LabVIEW CANNOT LOAD (2026-12-03, docs/diagram-layout.md 7ag).
    /// After the pylabview steps rewrote the saved VI, it is opened; refused, LabVIEW's own save of
    /// the layout is put back (`postLayoutUndone`) and opened in turn, and refused again, the VI as
    /// it was before the layout (`restored`, ok false). False when the call must end here.
    /// </summary>
    private async Task<bool> LoadsAfterRewriteAsync(string vi, string? savedByLabview, string backup,
                                                    JsonObject answer, int timeoutSeconds, CancellationToken ct)
    {
        var states = new ExecStateTools();
        var first = await states.ReadAsync(vi, timeoutSeconds, ct);
        if (!LoadRefused(first)) return true;

        // the file route has no save of LabVIEW's to fall back on: the VI as it was
        if (savedByLabview is null)
        {
            answer["ok"] = false;
            answer["errorKind"] = "loadFailed";
            answer["loadErrorAfterRewrite"] = first!.Source;
            try
            {
                File.Copy(backup, vi, overwrite: true);
                answer["restored"] = true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                answer["restored"] = false;
                answer["restoreFailed"] = e.Message;
            }
            answer["note"] = "LabVIEW could not load the VI the file route wrote, so it was put back as it " +
                             "was before (backupPath). Report the VI; route \"labview\" lays it out through LabVIEW.";
            return false;
        }

        answer["postLayoutUndone"] = new JsonObject
        {
            ["loadErrorAfterRewrite"] = first!.Source,
            ["note"] = "The file the router, window view or compiled-code strip rewrote did not load in " +
                       "LabVIEW, so LabVIEW's own save of the layout was put back: the layout is kept, " +
                       "without what those steps wrote (fanRouting, windowView, compiledCodeStripped). " +
                       "Report the VI.",
        };
        File.Copy(savedByLabview, vi, overwrite: true);
        if (!LoadRefused(await states.ReadAsync(vi, timeoutSeconds, ct))) return true;

        answer["ok"] = false;
        answer["errorKind"] = "loadFailed";
        try
        {
            File.Copy(backup, vi, overwrite: true);
            answer["restored"] = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            answer["restored"] = false;
            answer["restoreFailed"] = e.Message;
        }
        answer["note"] = "Neither the laid-out VI nor LabVIEW's own save of it loaded, so the VI was put " +
                         "back as it was before (backupPath). Report the VI.";
        return false;
    }

    private static bool LabViewRuns()
    {
        var found = LabVIEWMcp.Infra.LabViewPresence.Processes();
        foreach (var p in found) p.Dispose();
        return found.Length > 0;
    }

    /// <summary>`layoutEngine` in the answer: whose layout the VI was saved with.</summary>
    internal const string LayoutEngineOurs = "lvai_layout_diagram";
    internal const string LayoutEngineNi = "LabVIEW Clean Up Diagram";

    /// <summary>
    /// Whether LabVIEW's Clean Up Diagram is tried at all - for a plan too dense for us (`tooDense`)
    /// and for a saved result that came out tangled (`tangledFallback`). OFF since 2026-12-02, the
    /// user's decision: our layout is kept everywhere, its tangles shown as `tangled` rather than
    /// handed to NI (docs/diagram-layout.md 7y). The code is kept; LABVIEWMCP_NI_FALLBACK=1 turns
    /// it back on.
    /// </summary>
    internal static bool NiFallbackEnabled => Environment.GetEnvironmentVariable("LABVIEWMCP_NI_FALLBACK") == "1";

    /// <summary>At least this many bends per wire in OUR saved result, or this many backward
    /// wires, and the result counts as tangled.</summary>
    internal const double TangledBendsPerWire = 3.0;
    internal const int TangledBackward = 3;

    /// <summary>
    /// WHEN OUR SAVED RESULT IS TANGLED - set by the user's verdicts on the MP3 VIs (2026-11-04),
    /// both layouts measured from the saved files. NI's Clean Up was preferred for Parse Frames
    /// (ours: 3.5 bends a wire, 8 backward) and Granule Info (3.3, 3 backward); ours was kept for
    /// Huffman Decode (2.8, 2 backward) and for eight more, all at 2.5 bends a wire or less with at
    /// most one backward wire. Crossings counted on the plan had said the opposite for both.
    /// </summary>
    internal static bool Tangled(DiagramCleanup.WireMetrics ours) =>
        ours.BendsPerWire >= TangledBendsPerWire || ours.Backward >= TangledBackward;

    /// <summary>NI's layout replaces a tangled one of ours only when its wires are drawn better:
    /// fewer bends and no more backward wires.</summary>
    internal static bool KeepNiMeasured(DiagramCleanup.WireMetrics ours, DiagramCleanup.WireMetrics? ni) =>
        ni is not null && ni.Bends < ours.Bends && ni.Backward <= ours.Backward;

    /// <summary>
    /// Measures our saved result; when it is tangled, runs LabVIEW's Clean Up Diagram on the VI,
    /// measures that, and keeps whichever <see cref="KeepNiMeasured"/> picks - ours is put back
    /// from a copy otherwise. Writes `wireMetrics` and, when it ran NI, `tangledFallback` into the
    /// answer. The VI must not be held: both measurements read the file.
    /// </summary>
    private async Task TangledFallbackAsync(string vi, string scripts, string work, JsonObject answer,
                                            int timeoutSeconds, CancellationToken ct)
    {
        var cleanup = new DiagramCleanup();
        var ours = await cleanup.WireMetricsAsync(vi, timeoutSeconds, ct);
        if (ours is null) { answer["wireMetrics"] = "not read"; return; }
        answer["wireMetrics"] = ours.ToJson();
        if (!Tangled(ours)) return;
        if (!NiFallbackEnabled)
        {
            answer["tangled"] = true;           // reported, not acted on (NiFallbackEnabled)
            return;
        }

        var report = new JsonObject { ["ours"] = ours.ToJson() };
        answer["tangledFallback"] = report;
        var oursCopy = Path.Combine(work, "ours-" + Path.GetFileName(vi));
        File.Copy(vi, oursCopy, overwrite: true);
        var step = await cleanup.RunNiDiagramAsync(vi, timeoutSeconds, ct);
        var ran = step["ok"]?.GetValue<bool>() == true && step["skipped"] is null;
        var ni = ran ? await cleanup.WireMetricsAsync(vi, timeoutSeconds, ct) : null;
        report["niRan"] = ran;
        // why the clean-up did not run is the first thing to read when NI was not kept
        if (!ran) report["niStep"] = step.DeepClone();
        if (ni is not null) report["ni"] = ni.ToJson();
        if (ran && KeepNiMeasured(ours, ni))
        {
            report["kept"] = "ni";
            answer["layoutEngine"] = LayoutEngineNi;
            answer["windowView"] = await cleanup.FitViewAsync(vi, timeoutSeconds, ct);
            var dump = await DumpAsync(Path.Combine(scripts, DumpHelper), vi, timeoutSeconds, ct);
            if (dump.Lines is not null) answer["after"] = Outline(TopOutline(DiagramModel.Parse(dump.Lines)));
            answer["note"] = "Our layout came out tangled (bends per wire or backward wires), and LabVIEW's " +
                             "Clean Up Diagram drew the wires better, so its layout was kept. Read tangledFallback.";
            return;
        }
        // ours back - the clean-up saved over it, and LabVIEW holds nothing once its helper closed
        report["kept"] = "ours";
        if (ran)
        {
            try { File.Copy(oursCopy, vi, overwrite: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                report["restoreFailed"] = e.Message;
            }
        }
    }

    /// <summary>NI's layout is kept only when it crosses FEWER data wires than our plan; a tie
    /// keeps ours, and a clean-up that did not run or could not be read again keeps ours.</summary>
    internal static bool KeepNi(int? niCrossings, int ourCrossings) => niCrossings is { } n && n < ourCrossings;

    /// <summary>
    /// LabVIEW's Clean Up Diagram on the held VI, then a dump of what it made, counted as our plan
    /// is counted (<see cref="DiagramLayout.DataCrossings"/> on the positions as they are). Writes
    /// `niCleanup` into the answer and answers whether NI's layout is to be kept; when it is,
    /// `layoutEngine` and `after` say so.
    /// </summary>
    private async Task<bool> TryNiCleanupAsync(string vi, string scripts, int ourCrossings, JsonObject answer,
                                               int timeoutSeconds, CancellationToken ct)
    {
        var report = new JsonObject { ["oursPlanned"] = ourCrossings };
        answer["niCleanup"] = report;
        var step = await new DiagramCleanup().RunNiDiagramAsync(vi, timeoutSeconds, ct);
        var ran = step["ok"]?.GetValue<bool>() == true && step["skipped"] is null;
        report["ran"] = ran;
        if (!ran)
        {
            report["note"] = step["note"]?.DeepClone();
            report["kept"] = false;
            return false;
        }
        if (step["compiledCodeStripped"] is { } stripped) report["compiledCodeStripped"] = stripped.DeepClone();
        var dump = await DumpAsync(Path.Combine(scripts, DumpHelper), vi, timeoutSeconds, ct);
        int? niCrossings = null;
        if (dump.Lines is not null)
        {
            var niModel = DiagramModel.Parse(dump.Lines);
            niCrossings = DiagramLayout.DataCrossings(niModel, new LayoutPlan());
            report["crossings"] = niCrossings;
            report["size"] = Outline(TopOutline(niModel));
            if (KeepNi(niCrossings, ourCrossings))
            {
                answer["after"] = Outline(TopOutline(niModel));
                answer["layoutEngine"] = LayoutEngineNi;
            }
        }
        else report["note"] = "LabVIEW's layout could not be read back, so ours is applied.";
        report["kept"] = KeepNi(niCrossings, ourCrossings);
        return KeepNi(niCrossings, ourCrossings);
    }

    /// <summary>
    /// Where the diagram's arrowed comments point, read from the SAVED file through pylabview -
    /// no LabVIEW. A failure costs only the arrows: the layout then anchors by nearness as before,
    /// and the answer says why.
    /// </summary>
    internal async Task<(IReadOnlyList<CommentArrow> Arrows, string? Note)> ArrowsAsync(string vi, int timeoutSeconds,
                                                                                    CancellationToken ct)
    {
        var directory = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "arrows", Path.GetRandomFileName());
        try
        {
            if (DiagramCleanup.Shared.TryGetValue(vi, out var shared))
                return File.Exists(shared.Heap) ? (CommentArrows.Read(shared.Heap), null) : ([], null);
            var extract = JsonNode.Parse(await new PyLabviewTools().ExtractAsync(vi, directory,
                annotate: false, timeoutSeconds, ct: ct));
            if (extract?["mainXml"]?.GetValue<string>() is not { } mainXml)
                return ([], "not read: the pylabview extract failed");
            var heap = Path.Combine(directory, Path.GetFileNameWithoutExtension(mainXml) + "_BDHb.xml");
            return File.Exists(heap) ? (CommentArrows.Read(heap), null) : ([], null);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return ([], "not read: " + e.Message);
        }
        finally
        {
            try { Directory.Delete(directory, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    internal async Task<(List<string>? Lines, string? Failure)> DumpAsync(string aixml, string vi, int timeoutSeconds,
                                                                         CancellationToken ct)
    {
        var helper = await GraftTools.HelperAsync(aixml, timeoutSeconds, ct);
        if (helper.Failure is not null) return (null, helper.Failure);
        var run = JsonNode.Parse(await new RunTools().RunViAndReadValuesAsync(helper.Vi!,
            new JsonObject { ["vi path"] = vi }.ToJsonString(), timeoutSeconds: timeoutSeconds, ct: ct)) as JsonObject;
        var error = GraftTools.ReadHelperError(run);
        var lines = GraftTools.StringArray(run?["values"] as JsonObject, "lines");
        if ((error.Code is not null && error.Code != 0) || lines.Count == 0)
            return (null, Json.Error("dumpFailed",
                $"The diagram could not be read (error {error.Code}: {error.Source}).", new { viPath = vi }));
        // LABVIEWMCP_LAYOUT_DUMP names a folder that receives each dump as a fixture for the
        // layout tests (tests/.../Fixtures/layout), "<VI name>.txt", the last dump winning
        if (Environment.GetEnvironmentVariable("LABVIEWMCP_LAYOUT_DUMP") is { Length: > 0 } dumpDir)
        {
            try
            {
                Directory.CreateDirectory(dumpDir);
                File.WriteAllLines(Path.Combine(dumpDir, Path.GetFileNameWithoutExtension(vi) + ".txt"), lines);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return (lines, null);
    }

    /// <summary>The plan as lvbd_layout_write.py reads it: every object of the dump with the box it
    /// had and the box it gets, and each structure's border terminals the plan places.</summary>
    internal static JsonObject FilePlan(DiagramModel model, LayoutPlan plan)
    {
        static JsonArray Arr(params int[] v) => new(v.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        var ports = new Dictionary<string, JsonArray>(StringComparer.Ordinal);
        var byPath = model.Diagrams.Values.GroupBy(d => d.ApplyPath).ToDictionary(g => g.Key, g => g.First());
        foreach (var t in plan.Tunnels)
        {
            if (!byPath.TryGetValue(t.ApplyPath, out var d) || d.Objects.FirstOrDefault(o => o.Index == t.Index) is not { } o)
                continue;
            Box? was = t.Selector ? o.Selector?.Box
                : t.Dynamic ? o.DynamicTerms.Where(x => (x.Box.L <= o.Box.L + 4) == (t.Tunnel == 0)).Select(x => (Box?)x.Box).FirstOrDefault()
                : t.ShiftRegister ? (t.Tunnel < o.ShiftRegs.Count ? o.ShiftRegs[t.Tunnel] : null)
                : (t.Tunnel < o.Tunnels.Count ? o.Tunnels[t.Tunnel] : null);
            if (was is not { } b) continue;
            if (!ports.TryGetValue(o.Key, out var list)) ports[o.Key] = list = [];
            list.Add(new JsonObject
            {
                ["k"] = t.Selector ? "sel" : t.Dynamic ? "dyn" : t.ShiftRegister ? "sr" : "t",
                ["o"] = Arr(b.L, b.T, b.W, b.H),
                ["n"] = Arr(t.X, t.Y),
            });
        }
        var objects = new JsonArray();
        foreach (var d in model.Diagrams.Values)
            foreach (var o in d.Objects)
            {
                var row = new JsonObject
                {
                    ["d"] = d.Id, ["i"] = o.Index, ["c"] = o.Class,
                    ["o"] = Arr(o.Box.L, o.Box.T, o.Box.W, o.Box.H),
                };
                if (plan.Predicted.TryGetValue(o.Key, out var n)) row["n"] = Arr(n.L, n.T, n.W, n.H);
                if (o.IsSubdiagramLabel) row["sub"] = true;
                if (o.FitToText) row["fit"] = true;
                if (ports.TryGetValue(o.Key, out var mine)) row["ports"] = mine;
                objects.Add(row);
            }
        return new JsonObject { ["objects"] = objects };
    }

    /// <summary>The apply helper's inputs: one op string per move, size, tunnel, shift register,
    /// case selector and dynamic event terminal, and every diagram's path for the wire clean-up.</summary>
    internal static JsonObject ApplyInputs(string vi, LayoutPlan plan) => new()
    {
        ["vi path"] = vi,
        // comments whose text did not fit their box, fitted before anything moves
        ["size to text"] = GraftTools.ArrayXml("size to text", plan.SizeToText),
        ["moves"] = GraftTools.ArrayXml("moves", plan.Moves.Where(m => !m.Late).Select(m => $"{m.ApplyPath};{m.Index};{m.X};{m.Y}")),
        // a While Loop's stop and iteration terminals: after the sizes, since LabVIEW repositions
        // them itself when Frame Size shrinks the loop
        ["late moves"] = GraftTools.ArrayXml("late moves", plan.Moves.Where(m => m.Late).Select(m => $"{m.ApplyPath};{m.Index};{m.X};{m.Y}")),
        ["sizes"] = GraftTools.ArrayXml("sizes", plan.Sizes.Select(s => $"{s.ApplyPath};{s.Index};{s.FrameW};{s.FrameH}")),
        ["tunnels"] = GraftTools.ArrayXml("tunnels", plan.Tunnels.Where(t => !t.ShiftRegister && !t.Selector && !t.Dynamic)
            .Select(t => $"{t.ApplyPath};{t.Index};{t.Tunnel};{t.X};{t.Y}")),
        ["shift registers"] = GraftTools.ArrayXml("shift registers", plan.Tunnels.Where(t => t.ShiftRegister)
            .Select(t => $"{t.ApplyPath};{t.Index};{t.Tunnel};{t.X};{t.Y}")),
        // a case structure's selector, read through {LV.CaseStructure} Selector: the third field unused
        ["selectors"] = GraftTools.ArrayXml("selectors", plan.Tunnels.Where(t => t.Selector)
            .Select(t => $"{t.ApplyPath};{t.Index};0;{t.X};{t.Y}")),
        // an event structure's dynamic event terminals, one pass per side
        ["dynamic left"] = GraftTools.ArrayXml("dynamic left", plan.Tunnels.Where(t => t.Dynamic && t.Tunnel == 0)
            .Select(t => $"{t.ApplyPath};{t.Index};0;{t.X};{t.Y}")),
        ["dynamic right"] = GraftTools.ArrayXml("dynamic right", plan.Tunnels.Where(t => t.Dynamic && t.Tunnel == 1)
            .Select(t => $"{t.ApplyPath};{t.Index};0;{t.X};{t.Y}")),
        ["wires"] = GraftTools.ArrayXml("wires", plan.WireDiagrams),
    };

    /// <summary>One apply pass's answer: a string of records, each ending in '|', fields split by
    /// ';' with the error code first. One string rather than an array keeps the answer small - an
    /// array of 190 records came back as 25 000 characters of XML.</summary>
    internal static List<string> Records(JsonObject? values, string name) =>
        ((values?[name] as JsonObject)?["value"]?.GetValue<string>() ?? "")
            .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    internal static Box TopOutline(DiagramModel model) =>
        Box.Union(model.Top.Objects.Where(o => !o.IsDecoration).Select(o => o.Box));

    private static JsonObject Outline(Box b) => new() { ["width"] = b.W, ["height"] = b.H, ["left"] = b.L, ["top"] = b.T };

    /// <summary>How many planned objects sit where the plan put them, after LabVIEW applied it.</summary>
    internal static (int Exact, int Off, int Worst) Compare(LayoutPlan plan, DiagramModel after)
    {
        int exact = 0, off = 0, worst = 0;
        foreach (var o in after.AllObjects)
        {
            if (!plan.Predicted.TryGetValue(o.Key, out var p)) continue;
            var d = Math.Abs(p.L - o.Box.L) + Math.Abs(p.T - o.Box.T);
            if (d == 0) exact++;
            else { off++; worst = Math.Max(worst, d); }
        }
        return (exact, off, worst);
    }
}
