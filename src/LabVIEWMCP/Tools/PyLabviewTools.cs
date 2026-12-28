using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// The pylabview route: reading and rewriting LabVIEW's binary VI format directly, with no
/// LabVIEW running and no Python installed.
///
/// These tools do NOT replace the lvai_* surface, and the dependency runs one way. AIXML creates
/// and names - every primitive name and terminal role these tools annotate with was harvested by
/// joining against AIXML exports - while pylabview edits and reads. pylabview cannot author a VI
/// from nothing: it has no empty starting point, so every VI it produces descends from one
/// LabVIEW or NI made first. Full argument in experiments/pylabview/FINDINGS.md section 5.
/// </summary>
[McpServerToolType]
internal sealed class PyLabviewTools
{
    private static readonly JsonSerializerOptions Indented = Json.Answer;

    // NOT a const: the right advice differs between a checkout and a binary-only install, and
    // only the running exe can tell them apart - see PyLabview.NotProvisionedMessage. Naming
    // provision.ps1 unconditionally is what sent one binary install's owner looking for a folder
    // that install does not have.
    private static string NotProvisioned => PyLabview.NotProvisionedMessage();

    // ---------------------------------------------------------------- status

    [McpServerTool(Name = "pylv_status", ReadOnly = true, Title = "pylabview bundle status")]
    [Description("""
        Status, START HERE - the first call of every LabVIEW task. Needs NO running LabVIEW, no NI service and no Python installation. Reports the
        bundled pylabview (directory, Python, pinned commit, name tables), the AIXML composer
        and reader (`aixmlBackend`: always pylabview), `scriptsDirectory` (absolute path of the shipped helper scripts),
        `serverVersion`, the running LabVIEWs and whether ActiveX may attach (`labview`),
        `labviewHealth` (DWarn events in NI's crash log of the LabVIEW ActiveX reaches - read it
        AFTER a failure, never as a gate; `lastCrash`: the newest Windows crash dump of LabVIEW,
        exception, faulting module and a known signature - NI's log holds no such crash; `lastAbort`:
        the newest end LabVIEW chose itself, from its own reports - no Windows dump exists of one).
        `readerPrewarm`: the background read of the examples into the export cache;
        `exportCache`: how many of those examples the cache covers NOW (`state` warm, partial, cold,
        or unknown while the example index is still being built).
        Readiness to work is lvai_ensure_labview. A source checkout has no bundle until
        tools\pylabview\provision.ps1 has run; a binary install carries it.
        """)]
    public Task<string> StatusAsync(CancellationToken ct = default) =>
        Rpc.GuardAsync(() => Task.FromResult(Status()));

    private string Status()
    {
        {
            var bundle = PyLabview.Locate();
            if (bundle is null)
            {
                var refused = JsonNode.Parse(Json.Error("notProvisioned", NotProvisioned, new
                {
                    searched = new[]
                    {
                        PyLabview.DirectoryVariable + " (environment)",
                        Path.Combine(AppContext.BaseDirectory, "pylabview"),
                        "tools\\pylabview\\runtime, walking up from the exe",
                    },
                }))!.AsObject();
                // On the failure path especially: "the bundle is missing" is usually "this
                // install is older than v0.9.2", and the version is what settles that without
                // a second install to compare against.
                foreach (var (key, value) in StatusTools.ServiceIndependent()) refused[key] = value?.DeepClone();
                return refused.ToJsonString(Indented);
            }

            var answer = new JsonObject
            {
                ["ok"] = true,
            };
            // Which build of the SERVER is answering, the scripts folder, the add-on fingerprint -
            // the same block pylv_status carries, because this is the start-up check now.
            foreach (var (key, value) in StatusTools.ServiceIndependent()) answer[key] = value?.DeepClone();
            answer["directory"] = bundle.Directory;
            answer["pythonVersion"] = bundle.PythonVersion;
            answer["pythonArch"] = bundle.PythonArch;
            answer["pylabviewCommit"] = bundle.PylabviewCommit;
            answer["provisionedUtc"] = bundle.ProvisionedUtc;
            // Without these two the annotation is a no-op and the XML stays numeric, which is
            // the difference between a readable diagram and a heap of integers.
            answer["primitiveNamesTable"] = bundle.PrimitiveNamesTsv;
            answer["terminalNamesTable"] = bundle.TerminalNamesTsv;
            answer["canAnnotate"] = bundle.AnnotatePy is not null && bundle.PrimitiveNamesTsv is not null;
            // Which converter the AIXML tools use when a call names none, and whether the
            // pylabview one can run here. docs/aixml-backends.md.
            answer["aixmlBackend"] = AixmlComposer.Describe();
            // The background read of the examples into the export cache (ReaderPrewarm).
            var camel = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
            answer["readerPrewarm"] = ReaderPrewarm.Current is { } p
                ? JsonSerializer.SerializeToNode(p, camel)
                : new JsonObject { ["state"] = "not started" };
            // How much of what it reads is covered right now, from the files - warm or not is
            // visible at once after a start, not only when a run has finished.
            var coverage = JsonSerializer.SerializeToNode(ReaderPrewarm.MeasureInstalled(), camel)!.AsObject();
            coverage["directory"] = AixmlExportStore.Directory;
            answer["exportCache"] = coverage;
            answer["labview"] = LabViewPicture();
            // The crash log of the LabVIEW ActiveX attaches to.
            answer["labviewHealth"] = StatusTools.Health(target: StatusTools.NewestRunning());
            return answer.ToJsonString(Indented);
        }
    }

    /// <summary>
    /// The running LabVIEWs from the process table, and whether the ActiveX route may attach now -
    /// read WITHOUT a COM call, so this tool keeps its promise of needing no LabVIEW.
    /// </summary>
    private static JsonObject LabViewPicture()
    {
        var running = new JsonArray();
        foreach (var (release, pid) in LabViewVersionStamp.RunningReleases())
            running.Add(new JsonObject { ["release"] = release, ["pid"] = pid });
        var notReady = LabViewCom.NotReady();
        return new JsonObject
        {
            ["running"] = running,
            ["activeXCanAttach"] = notReady is null,
            ["activeXNote"] = notReady ?? "A LabVIEW with a window is running; the ActiveX route " +
                              "attaches to the newest. lvai_ensure_labview confirms it answers.",
        };
    }

    // ---------------------------------------------------------------- extract

    [McpServerTool(Name = "pylv_extract", ReadOnly = true, Title = "VI to XML with pylabview")]
    [Description("""
        pylabview: extracts a .vi, .ctl or .llb into a directory of XML plus binary sidecars
        (lossless round trip with pylv_rebuild). Read-only, needs NO running LabVIEW. Reads what
        AIXML cannot: icons, panel images, layout, decorations, typedef bindings. A .lvclass,
        .lvlib or .lvproj is plain XML already and is refused - read it directly. `annotate` writes
        primitive and terminal names in as inert XML comments (a trailing `?` marks a weakly
        attested name). `rawFallbackWarnings` lists blocks copied through unparsed - not damage.
        For a whole edit cycle use pylv_apply instead.
        """)]
    public Task<string> ExtractAsync(
        [Description("Absolute path to the .vi/.ctl/.llb to read")] string viPath,
        [Description("Directory to write the XML bundle into; created if absent")]
        string outDirectory,
        [Description("Write primitive and terminal names in as XML comments")] bool annotate = true,
        [Description("Local budget in seconds; clamped to what an MCP client will await")]
        int timeoutSeconds = 45,
        CancellationToken ct = default) =>
        Rpc.GuardAsync(async () =>
        {
            var bundle = PyLabview.Locate();
            if (bundle is null) return Json.Error("notProvisioned", NotProvisioned);
            if (!File.Exists(viPath))
                return Json.Error("badArguments", $"No file at viPath '{viPath}'.");

            var extension = Path.GetExtension(viPath);
            if (extension is ".lvclass" or ".lvlib" or ".lvproj")
                return Json.Error("notAnRsrcFile",
                    $"'{extension}' files are already plain XML in LabVIEW 2026 - pylabview " +
                    "correctly refuses them because they are not RSRC containers. Read the file " +
                    "with an XML parser, or use lvai_describe_project for a .lvproj.");

            Directory.CreateDirectory(outDirectory);
            var mainXml = Path.Combine(outDirectory,
                Path.GetFileNameWithoutExtension(viPath).Replace(" ", "") + ".xml");

            var budget = Rpc.ClampToolWait(timeoutSeconds);
            var extract = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy,
                ["-x", "-i", viPath, "-m", mainXml], budget, ct);
            if (extract.ExitCode != 0)
                return Json.Error("extractFailed",
                    $"pylabview exited {extract.ExitCode}.", new { stderr = extract.StdErr });

            JsonNode? annotation = null;
            if (annotate && bundle.AnnotatePy is not null)
            {
                var run = await PyLabview.RunAsync(bundle, bundle.AnnotatePy,
                    [outDirectory], budget, ct);
                annotation = new JsonObject
                {
                    ["ran"] = true,
                    ["exitCode"] = run.ExitCode,
                    ["output"] = run.StdOut.Trim(),
                };
            }
            else if (annotate)
            {
                annotation = new JsonObject
                {
                    ["ran"] = false,
                    ["why"] = "annotate_names.py did not travel with this bundle; re-provision.",
                };
            }

            var files = new JsonArray();
            foreach (var f in Directory.GetFiles(outDirectory).OrderBy(f => f))
                files.Add(Path.GetFileName(f));

            var warnings = new JsonArray();
            foreach (var w in extract.Warnings) warnings.Add(w);

            return new JsonObject
            {
                ["ok"] = true,
                ["viPath"] = viPath,
                ["bundleDirectory"] = Path.GetFullPath(outDirectory),
                ["mainXml"] = Path.GetFullPath(mainXml),
                ["fileCount"] = files.Count,
                ["files"] = files,
                ["annotation"] = annotation,
                ["rawFallbackWarnings"] = warnings,
                ["elapsedMs"] = extract.ElapsedMs,
                ["note"] = "Blocks named in rawFallbackWarnings were copied through unparsed. " +
                           "That is why the round trip is lossless, not a sign of damage.",
            }.ToJsonString(Indented);
        });

    // ---------------------------------------------------------------- rebuild

    [McpServerTool(Name = "pylv_rebuild", Destructive = true, OpenWorld = true,
                   Title = "XML back to a VI with pylabview (writes a .vi)")]
    [Description("""
        pylabview: rebuilds a .vi from a pylv_extract bundle, OVERWRITING viPath. Needs NO running
        LabVIEW. Prefer pylv_apply, which runs the whole cycle with its gates.
        THE PATH MUST NOT BE LOADED IN LABVIEW: the write succeeds anyway and LabVIEW keeps serving
        its stale copy, so a later check confirms the VI you REPLACED. Close the project first
        (lvai_close_active_project), or rebuild to a fresh path. Byte equality with the original is
        the wrong test (different zlib level). Verify afterwards - this tool cannot: lvai_exec_state
        (0 is broken), then AIXML-export and look; `gatesNotChecked` lists what is left.
        """)]
    public Task<string> RebuildAsync(
        [Description("Absolute path to the bundle's MAIN .xml (the one pylv_extract reports as mainXml)")]
        string mainXmlPath,
        [Description("Absolute path of the .vi to write - WILL BE OVERWRITTEN")] string viPath,
        [Description("Local budget in seconds; clamped to what an MCP client will await")]
        int timeoutSeconds = 45,
        CancellationToken ct = default) =>
        Rpc.GuardAsync(async () =>
        {
            var bundle = PyLabview.Locate();
            if (bundle is null) return Json.Error("notProvisioned", NotProvisioned);
            if (!File.Exists(mainXmlPath))
                return Json.Error("badArguments", $"No file at mainXmlPath '{mainXmlPath}'.");

            var existed = File.Exists(viPath);
            var wait = Rpc.ClampToolWait(timeoutSeconds);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            // BUILT BESIDE THE TARGET AND RENAMED OVER IT (ViSwap): pylabview writes a file for a good
            // tenth of a second, and an agent composing a caller read it half-written (2026-12-25)
            var target = NetworkPaths.Guard(Path.GetFullPath(viPath));
            var part = ViSwap.PartOf(target);
            PyLabview.Run run;
            try
            {
                run = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy, ["-c", "-m", mainXmlPath, "-i", part], wait, ct);
                if (run.ExitCode != 0)
                    return Json.Error(FileBusy(run.StdErr) ? "fileBusy" : "rebuildFailed",
                        $"pylabview exited {run.ExitCode}.", new { stderr = run.StdErr });
                // SOMEBODY READS THE FILE JUST NOW - LabVIEW loading a caller of it, a virus scanner: it
                // cannot be replaced and nothing was touched. Held for a moment only, so tried again
                // (2026-12-22, ATM run 33: the layout of Find Account.vi was lost that way)
                while (true)
                {
                    try
                    {
                        if (StaleInMemoryGuard.Rebuilding.Value is { } watch && watch.Paths.Contains(target))
                        {
                            if (await StaleInMemoryGuard.WriteUnlessHeldAsync(target, watch.Since, () => ViSwap.Into(part, target),
                                                                              wait, ct) is { } loaded)
                                return Json.Error("viInMemory", StaleInMemoryGuard.LoadedMeanwhile(loaded) + ".",
                                    new { viPath = target, context = loaded.Context, unsavedChanges = loaded.Modified, nothingWritten = true });
                        }
                        else ViSwap.Into(part, target);
                        break;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        if (clock.Elapsed >= BusyWait || clock.Elapsed.TotalSeconds >= wait / 2.0)
                            return Json.Error("fileBusy", "The rebuilt VI could not take the place of " + target +
                                ": " + e.Message, new { stderr = run.StdErr });
                        await Task.Delay(250, ct);
                    }
                }
            }
            finally { ViSwap.TryDelete(part); }

            var warnings = new JsonArray();
            foreach (var w in run.Warnings) warnings.Add(w);

            return new JsonObject
            {
                ["ok"] = true,
                ["viPath"] = Path.GetFullPath(viPath),
                ["viExisted"] = existed,
                ["viBytes"] = File.Exists(viPath) ? File.Info(viPath).Length : 0,
                ["rawFallbackWarnings"] = warnings,
                ["elapsedMs"] = run.ElapsedMs,
                ["gatesNotChecked"] = new JsonArray
                {
                    "the path was not released from LabVIEW's memory - call lvai_close_vi first",
                    "ExecState was not read - do it through VI Server; 0 means eBad",
                    "the intended change was not confirmed - AIXML-export the result and look",
                },
            }.ToJsonString(Indented);
        });

    /// <summary>How long a rebuild waits for a file another program holds open.</summary>
    internal static TimeSpan BusyWait = TimeSpan.FromSeconds(10);

    /// <summary>pylabview could not open the VI for writing: another program holds it, or it is read-only.</summary>
    internal static bool FileBusy(string? stderr) => stderr?.Contains("[Errno 13]", StringComparison.Ordinal) == true;

    // ---------------------------------------------------------------- route

    [McpServerTool(Name = "pylv_route", ReadOnly = true,
                   Title = "Which route can edit this VI, AIXML or pylabview")]
    [Description("""
        pylabview: decides whether an EXISTING VI can be edited through AIXML or must go through
        pylabview, and says why (`route`, `routeReason`). Call it BEFORE planning an edit. Check A
        composes the untouched export (a failure means AIXML cannot rebuild it); check B scans for
        node families that validate but come back GUTTED (`silentlyUnsupported`). Neither sees a
        TYPEDEF - an AIXML edit replaces every typedef with a de-linked copy; check with
        pylv_extract separately. It decides, it does not edit. Needs no running LabVIEW.
        """)]
    public Task<string> RouteAsync(
        [Description("Absolute path to the .vi to assess")] string viPath,
        [Description("Local budget in seconds")] int timeoutSeconds = 180,
        CancellationToken ct = default) =>
        Rpc.GuardAsync(async () =>
        {
            if (!File.Exists(viPath))
                return Json.Error("badArguments", $"No file at viPath '{viPath}'.");

            var scratch = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "route",
                Guid.NewGuid().ToString("n")[..8]);
            Directory.CreateDirectory(scratch);
            var exportPath = Path.Combine(scratch, "export.xml");

            try
            {
                var (exported, exportCode, exportMessage) = await BackendRoute.ExportAsync(
                    viPath, "route", timeoutSeconds, ct);
                if (exported is null)
                    return new JsonObject
                    {
                        ["ok"] = true,
                        ["route"] = "pylabview",
                        ["routeReason"] = "The VI could not be exported to AIXML at all " +
                            $"(errorCode {exportCode}): {exportMessage}",
                        ["aixmlExported"] = false,
                        ["aixmlRoundTrip"] = false,
                    }.ToJsonString(Indented);

                await File.WriteAllTextAsync(exportPath, exported, ct);
                var aixml = exported;
                var silent = PyLabview.ScanSilentlyUnsupported(aixml);

                // check A: the composer builds the untouched export into a scratch VI. The export
                // lies in OUR scratch folder, which the composer's near-the-caller search skips, so
                // the VI's own folder and its project's folders are named - as lvai_generate_vi
                // resolves a Call next to the VI it writes, a sibling or project subVI resolves here too
                var search = new List<string> { Path.GetDirectoryName(Path.GetFullPath(viPath))! };
                if (AixmlTools.NearestProjectFolder(viPath) is { } projectFolder)
                {
                    search.Add(projectFolder);
                    foreach (var project in Directory.EnumerateFiles(projectFolder, "*.lvproj"))
                        search.AddRange(ComposerSearch.ProjectFolders(project));
                }
                JsonNode? validate;
                using (ComposerSearch.Use([.. search.Distinct(StringComparer.OrdinalIgnoreCase)]))
                    validate = JsonNode.Parse(await new AixmlTools().ValidateAixmlAsync(
                        exportPath, timeoutSeconds, ct: ct));
                var validateCode = validate?["errorCode"]?.GetValue<int>() ?? -1;
                var message = validate?["errorMessage"]?.GetValue<string>() ?? "";

                var roundTrips = validateCode == 0;
                var reasons = new List<string>();
                if (!roundTrips)
                    reasons.Add("check A failed: the composer refused the untouched export with " +
                                $"errorCode {validateCode}: {Summarise(message)}");
                foreach (var family in silent)
                    reasons.Add($"check B: the diagram contains a {family}, which validates and " +
                                "then loses its configuration on regeneration");

                var route = reasons.Count == 0 ? "aixml" : "pylabview";
                var reasonText = reasons.Count == 0
                    ? "AIXML round-tripped its own export of this VI cleanly and the diagram " +
                      "contains no silently-unsupported node family."
                    : string.Join("; ", reasons);

                var silentJson = new JsonArray();
                foreach (var family in silent) silentJson.Add(family);

                return new JsonObject
                {
                    ["ok"] = true,
                    ["route"] = route,
                    ["routeReason"] = reasonText,
                    ["aixmlExported"] = true,
                    ["aixmlRoundTrip"] = roundTrips,
                    ["silentlyUnsupported"] = silentJson,
                    ["validateErrorCode"] = validateCode,
                    ["validateErrorMessage"] = message,
                    ["exportBytes"] = aixml.Length,
                    ["note"] = route == "pylabview"
                        ? "pylv_extract can read and rewrite this VI, but it cannot invent the " +
                          "edit: author the heap change yourself, and release the path with " +
                          "lvai_close_vi before rebuilding."
                        : "Editing through AIXML is available. It is also 37x smaller than the " +
                          "pylabview bundle and needs no name tables.",
                }.ToJsonString(Indented);
            }
            finally
            {
                try { Directory.Delete(scratch, recursive: true); } catch (IOException) { }
            }
        });

    /// <summary>First meaningful line of a LabVIEW error blob, which is where the cause is.</summary>
    private static string Summarise(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return "(no message)";
        var interesting = message
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(l => l.StartsWith("Unsupported SubVI", StringComparison.Ordinal) ||
                                 l.Contains("Event", StringComparison.Ordinal) ||
                                 l.Contains("not found", StringComparison.Ordinal));
        return interesting ?? message.Split('\n')[0].Trim();
    }
}
