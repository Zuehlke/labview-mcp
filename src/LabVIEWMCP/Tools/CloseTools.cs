using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Lvai;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Releasing a VI from LabVIEW's memory, so its path can be generated over again.
///
/// WHY THIS IS A TOOL. `ConvertAIXMLToVI` refuses to overwrite a path LabVIEW has loaded -
/// `Error 1357`, "a LabVIEW file from that path already exists in memory" - and `lvai_open_file`
/// alone is enough to cause it. Every iteration on a generated VI therefore ends in a VI that
/// cannot be regenerated, which made "look at it, then change it" impossible without restarting
/// LabVIEW. There is no RPC for this: the whole lvai surface has nothing named close, quit,
/// release or unload, and the VI Server catalogue has no unload method in its 3 078 entries
/// either. So this composes the VI Server route, exactly as <see cref="IconTools"/> does.
///
/// THE RECIPE, and it is not the obvious one. `FP.Close` and `FP.Set Close If Lonely` sit in the
/// catalogue and read like the answer; measured, they report `errorCode 0` and do nothing,
/// because a generated helper runs in the ADDON's application instance, where the VI's windows do
/// not exist. The way out of that instance is the active project:
///
///   {LV.Application} -> Project:Active Project -> {LV.Project} -> Application
///
/// and then, inside THAT instance, writing `Front Panel Window:State` = `Closed`. A discriminating
/// A/B settled which half does the work: the same chain WITHOUT the State write leaves the
/// regeneration failing with 1357, so reaching the right instance is not what releases the VI -
/// closing the panel while inside it is.
///
/// TWO PRECONDITIONS, both measured, and both reported as hints rather than left to be discovered.
/// A project must be ACTIVE in the IDE, or `Project:Active Project` answers `Error 1055`. And the
/// VI must be a MEMBER of that project, opened through it: a VI opened loose is loaded where the
/// project's application cannot see its panel, and the write fails naming
/// `Front Panel Window:State`. That is why the repository's rule is to generate every VI into a
/// project in the first place - retrofitting one afterwards is too late.
///
/// Verified end to end before this tool existed: open the VI -> regenerate -> `1357`; run this ->
/// regenerate -> `errorCode 0`. The measurements are in docs/vi-server-reference.md, "Unloading a
/// VI so its path can be regenerated".
/// </summary>
[McpServerToolType]
internal sealed class CloseTools(LvaiConnection connection)
{
    /// <summary>Name of the helper's AIXML source inside the scripts folder.</summary>
    internal const string HelperAixmlFileName = "lvai_close_vi.xml";

    [McpServerTool(Name = "lvai_close_vi", Destructive = true, OpenWorld = true,
                   Title = "Close a VI in the IDE so its path can be regenerated")]
    [Description("""
        Project: release a VI from LabVIEW's memory by closing its front panel in the IDE's
        application instance. MUTATING (IDE state). Use it when lvai_convert_aixml_to_vi answers
        Error 1357 ("already exists in memory") - lvai_open_file alone causes that.
        Preconditions: a project must be ACTIVE (Error 1055 otherwise) and the VI a MEMBER of it,
        opened through it - a loose VI fails at Front Panel Window:State. Do not hand-build
        FP.Close / FP.Set Close If Lonely instead: from a helper they do nothing.
        `closed` only says the chain raised no error; the regeneration is the real proof. To
        release everything, lvai_close_active_project.
        """)]
    public async Task<string> CloseViAsync(
        [Description(@"Absolute path to the .vi to release from memory")] string viPath,
        [Description("Where to keep the generated helper VI; defaults to a per-user temp directory.")]
        string? helperViPath = null,
        [Description("The helper's AIXML source; defaults to lvai_close_vi.xml in lvai_status's scriptsDirectory.")]
        string? helperAixmlPath = null,
        [Description("Regenerate the helper VI even when it already exists")]
        bool regenerateHelper = false,
        [Description("Local budget in seconds")] int timeoutSeconds = 300,
        [Description(AixmlBackend.RouteParameterDescription)] string? backend = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(backend, "lvai_close_vi", async () =>
        {
            if (!File.Exists(viPath))
                throw new FileNotFoundException($"No VI at '{viPath}'.", viPath);

            var aixml = helperAixmlPath ?? DefaultHelperAixmlPath()
                ?? throw new FileNotFoundException(
                    "The helper's AIXML source could not be located: no scripts folder next to " +
                    "the exe (lvai_status reports it as scriptsDirectory). Pass helperAixmlPath " +
                    $"explicitly, pointing at {HelperAixmlFileName}.");
            if (!File.Exists(aixml))
                throw new FileNotFoundException($"No helper AIXML at '{aixml}'.", aixml);

            var helperVi = Path.GetFullPath(helperViPath ?? DefaultHelperViPath());
            if (Path.GetDirectoryName(helperVi) is { Length: > 0 } directory)
                Directory.CreateDirectory(directory);

            var helperGenerated = false;
            if (regenerateHelper || HelperCache.NeedsRebuild(aixml, helperVi))
            {
                if (await GenerateHelperAsync(aixml, helperVi, timeoutSeconds, ct: ct)
                    is { } failure) return failure;
                helperGenerated = true;
            }

            // Through lvai_run_vi_and_read_values rather than RunVIAsTopLevel: the helper reports
            // an error CLUSTER, and the plain call returns non-string outputs empty with
            // errorCode 91 after the VI has run. IconTools works around that with a read-back
            // file; here the values themselves are the answer, so the reading runner is the
            // honest route and needs no second artifact on disk.
            var inputs = new JsonObject { ["VI Path"] = Path.GetFullPath(viPath) }.ToJsonString();
            var answer = await new RunTools(connection).RunViAndReadValuesAsync(
                helperVi, inputs, includeRawXml: false, helperViPath: null, helperAixmlPath: null,
                regenerateHelper: false, timeoutSeconds, ct: ct);

            return Describe(answer, viPath, helperVi, aixml, helperGenerated);
        }));

    /// <summary>Name of the project helper's AIXML source inside the scripts folder.</summary>
    internal const string ProjectHelperAixmlFileName = "lvai_close_active_project.xml";

    [McpServerTool(Name = "lvai_close_active_project", Destructive = true, OpenWorld = true,
                   Title = "Save and close the project active in the IDE")]
    [Description("""
        Project: SAVE and then CLOSE the project active in the LabVIEW IDE, releasing it and its
        members from memory. MUTATING. It always saves first (an unsaved close would raise a modal
        prompt that stops the gRPC service); to close without saving, do it by hand in the IDE.
        The save writes LabVIEW's in-memory copy over the .lvproj, so a file edit made while the
        project was open is lost - read the .lvproj afterwards. `projectRewrite` says what the save
        changed (entries, Dependencies, build-specification properties - a newer LabVIEW rewrites
        an older project) and where the file as it was before is kept; `restoreProjectFile` puts
        it back (opt-in, for a session that changed nothing in the project). The saved file is
        then swept of adopted strays, each named in `projectSweep`.
        Error 1055 means no project was active - also what a second call answers, which verifies
        the close. With projectPath, ONLY that project is closed: when another one is active it is
        closed by its path if its Project Explorer is open (`closedBy: path`), else refused
        (`activeProjectMismatch`, both paths named); a library or class window in front is
        `activeWindowNotAProject`.
        Refused (`projectChangeWhileParallel`) while tool calls overlap - several agents on one
        LabVIEW - or overlapped in the last 60 s: projects are the orchestrator's job then.
        With projectPath it also strips the compiled code other tools DEFERRED while agents shared
        LabVIEW (`deferredSourceOnly`: DQMH Main.vi after place_handler, AF overrides).
        """)]
    public async Task<string> CloseActiveProjectAsync(
        [Description("Where to keep the generated helper VI; defaults to a per-user temp directory.")]
        string? helperViPath = null,
        [Description("""
            The helper's AIXML source; defaults to lvai_close_active_project.xml in lvai_status's
            scriptsDirectory.
            """)]
        string? helperAixmlPath = null,
        [Description("Regenerate the helper VI even when it already exists")]
        bool regenerateHelper = false,
        [Description("""
            The .lvproj being closed; optional - otherwise the active project's path is read first
            (`projectPathFrom`). Never another project: one that is not active is closed by path
            or the call refuses. The saved file is swept of helper VIs, LV_MCP sockets and entries
            whose file is missing, each named.
            """)]
        string? projectPath = null,
        [Description("Local budget in seconds")] int timeoutSeconds = 300,
        CancellationToken ct = default,
        [Description(AixmlBackend.ParameterDescription + """
             helperViPath and regenerateHelper apply to the grpc helper only.
            """)]
        string? backend = null,
        [Description("""
            Put the .lvproj back as it was before LabVIEW's save when the save changed it
            (`projectRewrite.restored`). OPT-IN, and only for a session that changed nothing in the
            project on purpose: it also undoes project edits LabVIEW held in memory.
            """)]
        bool restoreProjectFile = false)
    {
        if (!AixmlBackend.TryResolve(backend, "lvai_close_active_project", out var choice, out var badBackend))
            return AixmlBackend.Refusal(badBackend);
        var overCom = choice.Name == AixmlBackend.PyLabview;
        return AixmlTools.WithBackend(await Rpc.GuardAsync(async () =>
        {
            var aixml = helperAixmlPath ?? DefaultProjectHelperAixmlPath()
                ?? throw new FileNotFoundException(
                    "The helper's AIXML source could not be located: no scripts folder next to " +
                    "the exe (lvai_status reports it as scriptsDirectory). Pass helperAixmlPath " +
                    $"explicitly, pointing at {ProjectHelperAixmlFileName}.");
            if (!File.Exists(aixml))
                throw new FileNotFoundException($"No helper AIXML at '{aixml}'.", aixml);

            var helperVi = Path.GetFullPath(helperViPath ?? DefaultProjectHelperViPath());
            if (Path.GetDirectoryName(helperVi) is { Length: > 0 } directory)
                Directory.CreateDirectory(directory);

            var helperGenerated = false;
            if (overCom)
            {
                // The COMPOSED helper, in its own folder - NI's helper above is not touched.
                var (composed, problem) = await ComposedHelpers.EnsureAsync(
                    ProjectHelperAixmlFileName, timeoutSeconds, ct);
                if (composed is null) return Json.Error("helperNotComposable", problem!);
                helperVi = composed;
            }
            else if (regenerateHelper || HelperCache.NeedsRebuild(aixml, helperVi))
            {
                if (await GenerateHelperAsync(aixml, helperVi, timeoutSeconds, ct: ct)
                    is { } failure) return failure;
                helperGenerated = true;
            }

            var wall = System.Diagnostics.Stopwatch.StartNew();

            // NO PATH GIVEN: ASK LabVIEW WHICH PROJECT IS ACTIVE, so the sweep runs anyway. Every
            // tool that closes a project internally used to call this without a path - the test
            // generators, lvai_wire_dynamic_events - and each of those saves adopted its strays
            // unswept. Measured 2026-09-25: lvai_wire_dynamic_events' save put its own helper
            // `lvai_wire_dyn_events.vi` into the user's .lvproj, where it stayed until a later
            // close with a path removed it. Reading the active project is one helper run, and it
            // is read BEFORE the close because afterwards there is nothing active to read.
            var pathFrom = projectPath is { Length: > 0 } ? "argument" : null;
            if (pathFrom is "argument") projectPath = Path.GetFullPath(projectPath!);
            if (pathFrom is null)
            {
                var (active, _, activePath) = await new ActionTools(connection)
                    .ProjectIsActiveAsync(timeoutSeconds, ct, choice.Name);
                if (active is true && activePath is { Length: > 0 } && File.Exists(activePath))
                {
                    projectPath = activePath;
                    pathFrom = "active project";
                }
                // A LIBRARY OR CLASS WINDOW IN FRONT (issue #198): Active Project then answers a
                // project with no path, and the helper's Save fails with a bare error 1. Said here,
                // before anything runs, because no path means nothing to fall back on either.
                else if (active is true && activePath == VisInMemory.NotAPath)
                    return NotAProjectRefusal(helperVi, aixml, helperGenerated, wall.ElapsedMilliseconds);
            }

            // THE FILE AS IT IS BEFORE LabVIEW's SAVE, so the answer can say what the save changed
            // and the caller can put it back (ProjectRewrite: a 21.0 project closed in LabVIEW 2026
            // lost its Dependencies and an installer's 64-bit run-time component, 2026-11-13).
            var before = ProjectRewrite.Take(projectPath);

            // THE HELPER COMPARES the active project with the one meant, in the SAME run as Save and
            // Close (issue #198): until 2026-12-11 a projectPath was taken on trust, so with another
            // project active THAT one was saved and closed and this answer described the named file -
            // rewrite check and sweep included, on a project LabVIEW still held. A path read from the
            // active project is passed too, so the front window cannot change between read and close.
            var expected = projectPath ?? "";
            var answer = await new RunTools(connection).RunViAndReadValuesAsync(
                helperVi, inputsJson: new JsonObject { [ExpectedPathInput] = expected }.ToJsonString(),
                includeRawXml: false, helperViPath: null,
                helperAixmlPath: null, regenerateHelper: false, timeoutSeconds,
                backend: choice.Name, ct: ct);
            var activeFound = ActivePathOf(answer);
            NetworkPaths.Trust(activeFound);

            // WAY 3 AS THE FALLBACK: the project meant is LOADED but not the active one (another
            // project's window or one of its library windows is in front, or none is). Closed BY
            // PATH - lvai_close_project, measured 2026-10-11 and again 2026-12-11 on issue #198's
            // scratch projects. Only when its Project Explorer window is open: Project.Open on a
            // project LabVIEW does NOT hold would load it, save it (a rewrite in a newer LabVIEW)
            // and close it again, which nobody asked for.
            JsonObject? byPath = null;
            if (projectPath is { Length: > 0 } && NeedsPathFallback(answer)
                && ProjectWindowOpen(ProjectWindowTitles(), projectPath))
            {
                byPath = await new ActionTools(connection).CloseProjectByPathAsync(projectPath, timeoutSeconds, ct);
                if ((bool?)byPath["ran"] == true && (int?)byPath["errorCode"] == 0)
                    answer = SucceededRunner;
            }

            var described = DescribeProjectClose(answer, helperVi, aixml, helperGenerated,
                                                 wall.ElapsedMilliseconds, projectPath, before,
                                                 activeFound, byPath);
            if (restoreProjectFile) described = RestoreProjectFile(described, before);
            if (pathFrom is null) return described;
            try
            {
                var node = System.Text.Json.Nodes.JsonNode.Parse(described);
                if (node is System.Text.Json.Nodes.JsonObject o && o["projectSweep"] is { } sweep)
                {
                    sweep["projectPathFrom"] = pathFrom;
                    // The source-only strips other tools DEFERRED while agents shared this LabVIEW
                    // (DeferredSourceOnly): the project is closed now, so the pylabview edit is safe.
                    if (o["closed"]?.GetValue<bool>() == true && projectPath is { Length: > 0 }
                        && DeferredSourceOnly.Take(projectPath) is { Count: > 0 } deferred)
                    {
                        var strips = new System.Text.Json.Nodes.JsonArray();
                        foreach (var vi in deferred)
                            strips.Add(File.Exists(vi)
                                ? await new DiagramCleanup(connection).StripCompiledAsync(vi, timeoutSeconds, ct)
                                : new System.Text.Json.Nodes.JsonObject { ["vi"] = vi, ["skipped"] = "The file is gone." });
                        o["deferredSourceOnly"] = strips;
                    }
                    return Json.Document(o);
                }
            }
            catch (System.Text.Json.JsonException) { }
            return described;
        }), choice);
    }

    /// <summary>
    /// The opt-in restore (N2 of the field-report proposals): a newer or other-bitness LabVIEW
    /// rewrites an older project on every close - LabVIEW 2026 32-bit emptied a 21.0 64-bit
    /// project's Dependencies and genericised its installers' run-time component, measured
    /// 2026-11-13 - and an UNSAVED close would raise a modal that stops every call. So the close
    /// still saves, and on request the bytes taken before that save go back. Only after a close
    /// that happened and a save that changed the file; anything else is said, not guessed.
    /// </summary>
    internal static string RestoreProjectFile(string described, ProjectRewrite.Snapshot? before)
    {
        if (System.Text.Json.Nodes.JsonNode.Parse(described) is not System.Text.Json.Nodes.JsonObject o) return described;
        var rewrite = o["projectRewrite"] as System.Text.Json.Nodes.JsonObject;
        if (before is null || rewrite is null)
        {
            o["restore"] = "not done: " + (before is null ? "no copy of the file was taken before the close"
                                                          : "the close did not happen, so nothing was saved");
            return Json.Document(o);
        }
        if (rewrite["changed"]?.GetValue<bool>() is not true)
        {
            rewrite["restored"] = false;
            rewrite["restoreNote"] = "Nothing to restore: the save left the file as it was.";
            return Json.Document(o);
        }
        try
        {
            File.WriteAllBytes(before.Path, before.Bytes);
            rewrite["restored"] = true;
            rewrite["restoreNote"] = "The .lvproj is back byte for byte as it was before LabVIEW's save " +
                                     "(the sweep's edits, made to the saved file, are superseded).";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            rewrite["restored"] = false;
            rewrite["restoreNote"] = "The restore failed: " + e.Message + " - the copy is at backupPath.";
        }
        return Json.Document(o);
    }

    /// <summary>
    /// Sweep the project LabVIEW has just saved and closed.
    ///
    /// WHY HERE. The two tools that WRITE the project - <c>lvai_create_class</c>'s projectEntry
    /// step and the Caraya runner's - already tidy, and a build that only SWAPS and closes had no
    /// sweep anywhere. Measured 2026-09-15 on the WeighBridge build: after two override swaps,
    /// two <c>&lt;userlib&gt;/LV_MCP</c> sockets were listed in the user's .lvproj, with
    /// <c>lvai_swap_subvis</c> answering <c>ok: true</c> and <c>socketsLeft: 0</c> throughout.
    /// The swap is not where they came from - it never touches the file. LabVIEW adopts every VI
    /// it has open when it SAVES the project, and the save is this tool's first step, so this is
    /// the step that writes them and the right place to take them back out.
    ///
    /// ONLY AFTER A CLOSE THAT HAPPENED. On 1055 - nothing was active - and on a raised error the
    /// file is not ours to rewrite: nothing was saved, so nothing was adopted, and editing it
    /// would be acting on a run that did not occur.
    /// </summary>
    internal static JsonObject SweepClosedProject(string projectPath)
    {
        var full = Path.GetFullPath(projectPath);
        if (!File.Exists(full))
            return new JsonObject
            {
                ["swept"] = false,
                ["reason"] = "noSuchProject",
                ["projectPath"] = full,
            };

        try
        {
            var (projectText, projectStyle) = LvTextFile.Read(full);
            var (tidied, removed, names) = ClassTools.StripHelperItems(projectText, full);
            if (removed > 0) LvTextFile.Write(full, tidied, projectStyle);

            // A FILE LISTED TWICE MAKES THE NEXT OPEN FAIL with `Error 74` and load nothing, so a
            // close must not leave one behind. Measured 2026-09-25 on the ATM cold build: this
            // save adopted three helper VIs at target level, a later edit listed them in a folder
            // as well, and the open after it refused the project. The folder entry is kept.
            var duplicates = LvClass.RemoveDuplicateViEntries(full);

            // A folder a library call of this session emptied - LabVIEW's save drops the loose
            // entries and leaves the folder (measured 2026-11-18). Only those are removed.
            var emptied = ProjectFolderLedger.RemoveEmptyRecorded(full);

            return new JsonObject
            {
                ["swept"] = true,
                ["projectPath"] = full,
                ["strayVisRemoved"] = removed,
                ["strayVisRemovedNames"] = new JsonArray([.. names.Select(n => (JsonNode)n!)]),
                ["duplicateEntriesRemoved"] = new JsonArray([.. duplicates.Select(n => (JsonNode)n!)]),
                ["emptyFoldersRemoved"] = new JsonArray([.. emptied.Select(n => (JsonNode)n!)]),
                // WHAT IT DOES NOT REACH, said plainly rather than left to be discovered. The same
                // WeighBridge close also adopted a VI from a directory OUTSIDE the project tree
                // (`../../wb-negctl/Neg Control.vi`), and that one stays: the file exists and sits
                // in none of our trees, so nothing here can tell it from a VI the user deliberately
                // shares from a sibling folder - which real projects do constantly. A rule wide
                // enough to catch it would delete those, and deleting a user's own entry is a worse
                // failure than leaving a stray. Read the .lvproj after the close; that rule stands.
                ["note"] = (duplicates.Count > 0
                    ? $"{duplicates.Count} entry/entries listed a file a second time and were " +
                      "removed (duplicateEntriesRemoved) - a project listing one file twice " +
                      "answers Error 74 on the next open. The copy inside a folder was kept. "
                    : "") + (removed > 0
                    ? "Items LabVIEW adopted into the project during this session were removed - "
                    + "see strayVisRemovedNames. This sweep reaches our own temp trees, "
                    + "<userlib>/LV_MCP sockets, entries whose file is not there, and any VI under "
                    + "%TEMP% when the project itself does not live there. A VI adopted "
                    + "from any OTHER directory is left alone and is not reported, because nothing "
                    + "here can distinguish it from one the user listed on purpose."
                    : duplicates.Count > 0 || emptied.Count > 0 ? "" : "Nothing to remove.")
                    + (emptied.Count > 0
                        ? " Folders a library call emptied were removed (emptyFoldersRemoved); an empty folder of your own is never touched."
                        : ""),
            };
        }
        catch (Exception failure)
            when (failure is IOException or UnauthorizedAccessException)
        {
            // A project we cannot read back is reported, never guessed at. The close itself
            // already succeeded, so this must not turn into a failed close.
            return new JsonObject
            {
                ["swept"] = false,
                ["reason"] = "projectNotReadable",
                ["projectPath"] = full,
                ["detail"] = failure.Message,
            };
        }
    }

    /// <summary>
    /// The project helper's verdict. Kept apart from <see cref="Describe"/> because the same code
    /// means something different here: <c>1055</c> on a VI close is a broken precondition, while on
    /// a project close it means there was nothing to close - which is also how a successful close
    /// is verified, by calling again.
    /// </summary>
    internal static string DescribeProjectClose(
        string runnerAnswer, string helperVi, string aixml, bool helperGenerated,
        long? elapsedMs = null, string? projectPath = null, ProjectRewrite.Snapshot? before = null,
        string? activePath = null, JsonObject? byPath = null)
    {
        if (Verdict(runnerAnswer) is not { } verdict) return runnerAnswer;
        var (status, code, source) = verdict;

        var raised = status is not null && status != "0";
        var closed = status is not null && !raised;
        var mismatch = code == MismatchCode;
        var windowNotAProject = activePath == VisInMemory.NotAPath;
        var nothingToClose = code == "1055";

        var result = new JsonObject
        {
            ["closed"] = closed,
            ["nothingToClose"] = nothingToClose,
            ["helperViPath"] = helperVi,
            ["helperAixmlPath"] = Path.GetFullPath(aixml),
            ["helperGenerated"] = helperGenerated,
            ["errorCode"] = int.TryParse(code, out var parsed) ? parsed : 0,
            ["errorSource"] = source,
            // MEASURED BECAUSE IT WAS THE ONE UNATTRIBUTABLE STEP. This tool reported no duration
            // at all, and two separate runs named it as the largest gap between a phase's wall
            // clock and the tool time anyone could account for - one of them could only say "the
            // ~17 s gap is model latency across five turns PLUS the whole unmeasured close". A step
            // with no duration cannot be chosen against when picking what to optimise next, which
            // is the method this repository uses, so an untimed step is a blind spot rather than a
            // free one.
            ["elapsedMs"] = elapsedMs,
            ["note"] = closed
                ? "The active project was SAVED and closed. Calling again now answers Error 1055, " +
                  "which is how you can confirm it."
                : nothingToClose
                    ? "No project was active, so nothing was closed. This is not a failure - it is " +
                      "also what a second call returns after a successful close."
                    : status is null
                        ? "The helper returned no status, so nothing can be concluded. Check that " +
                          "the helper VI generated correctly."
                        : "The chain raised an error, so the project was probably not closed.",
        };

        // WHICH project was active, and whether the named one was reached another way (#198).
        if (activePath is not null) result["activeProjectPath"] = activePath;
        if (byPath is not null)
        {
            result["closedBy"] = closed ? "path" : null;
            result["closeByPath"] = byPath.DeepClone();
            if (closed)
                result["note"] = $"'{projectPath}' was LOADED but not the active project " +
                    (activePath is { Length: > 0 } a ? $"('{a}' was) " : "(none was) ") +
                    "- so it was SAVED and closed by its path instead. The active project, if any, is untouched.";
        }
        if (!closed && windowNotAProject)
        {
            result["refused"] = "activeWindowNotAProject";
            result["note"] = NotAProjectNote;
        }
        else if (!closed && mismatch)
        {
            result["refused"] = "activeProjectMismatch";
            result["note"] = $"Refused: the active project is '{activePath}', not '{projectPath}'. " +
                "Nothing was saved or closed. " + (byPath is null
                    ? "The project named has no Project Explorer window, so it was not closed by its " +
                      "path either: if LabVIEW does not hold it, there is nothing to close."
                    : "Closing it by its path failed as well - see closeByPath.");
        }
        else if (!closed && nothingToClose && projectPath is { Length: > 0 } && byPath is not null)
            result["note"] = "No project was active, and closing the named one by its path failed - see closeByPath.";

        // WHAT LabVIEW's SAVE CHANGED, compared BEFORE the sweep below edits the file, so the two
        // reports do not mix: this one is LabVIEW's rewrite, the sweep names its own removals.
        if (closed && before is not null)
        {
            var rewrite = ProjectRewrite.Report(before);
            result["projectRewrite"] = rewrite;
            if (rewrite["warning"] is JsonValue warning)
                result["note"] = (string?)result["note"] + " " + (string?)warning;
        }

        // The sweep is reported ALWAYS, including when it did not run and why. A step that is
        // silent when it is skipped is one the reader assumes happened - the shape
        // `lvai_generate_mock_class`'s addToProject was caught by, where a warning that lived only
        // in a parameter description was read after the entry had already gone.
        result["projectSweep"] = closed
            ? projectPath is { Length: > 0 }
                ? SweepClosedProject(projectPath)
                : new JsonObject
                {
                    ["swept"] = false,
                    ["reason"] = "noProjectPathGiven",
                    ["note"] = "This tool closes whatever project is ACTIVE and is never told "
                             + "which file that was, so it cannot read one back. LabVIEW adopts "
                             + "every VI it has open into the project it SAVES, and the save is "
                             + "this tool's first step - so pass projectPath to have those entries "
                             + "removed and named. Without it, read the .lvproj yourself. "
                             // SAID HERE BECAUSE IT IS READ WHEN SOMEONE IS ALREADY CONFUSED.
                             // Measured 2026-09-15: an agent passed projectPath on seven closes and
                             // got this reason every time, because its session had begun before the
                             // parameter existed - a client fetches the tool list ONCE at session
                             // start and strips a key that list does not declare, so the server saw
                             // a call that never had one. It then spent the diagnosis on the server
                             // process, which the timestamps refuted. A reason that names a missing
                             // argument and stops there invites exactly that hunt.
                             + "IF YOU DID PASS IT: a client validates against the tool list it "
                             + "fetched at session start and drops a key that list does not "
                             + "declare, so a session older than this parameter cannot send one - "
                             + "the server genuinely received no path. Restarting the SERVER does "
                             + "not help; a new session does.",
                }
            : new JsonObject
            {
                ["swept"] = false,
                ["reason"] = nothingToClose ? "nothingWasClosed"
                           : mismatch || windowNotAProject ? "closeRefused" : "closeDidNotSucceed",
                ["note"] = "Nothing was saved, so nothing was adopted and there is nothing to "
                         + "tidy. The file is not rewritten on a close that did not happen.",
            };

        return Json.Document(result);
    }

    /// <summary>The helper's input naming the project meant; empty closes whatever is active.</summary>
    internal const string ExpectedPathInput = "expected path";

    /// <summary>The helper's own error when the active project is not the expected one (issue #198).</summary>
    internal const string MismatchCode = "5198";

    internal const string NotAProjectNote =
        "Refused: the window in front is a LIBRARY or CLASS window of a project, and LabVIEW's " +
        "Active Project then names a project with no path, on which Save fails with a bare error 1 " +
        "(issue #198). Nothing was saved or closed. Bring the project's Project Explorer window to " +
        "the front, or close the library or class window, and call again - or pass projectPath, " +
        "which closes that project by its path while its Project Explorer window is open.";

    /// <summary>A runner answer that says the close succeeded - what a successful close by path stands for.</summary>
    internal static readonly string SucceededRunner = new JsonObject
    {
        ["values"] = new JsonObject
        {
            ["status"] = new JsonObject { ["value"] = "0" },
            ["code"] = new JsonObject { ["value"] = "0" },
            ["source"] = new JsonObject { ["value"] = "" },
        },
    }.ToJsonString();

    /// <summary>The path of the project the helper found active; null when the answer carries none.</summary>
    internal static string? ActivePathOf(string runnerAnswer)
    {
        try
        {
            return JsonNode.Parse(runnerAnswer) is JsonObject o && o["values"] is JsonObject v
                ? Value(v, "project path") : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Whether the helper refused because the project meant was not the active one (5198 - another
    /// project or a library window of one in front) or because none was active (1055) - the two
    /// states in which a LOADED project can still be closed by its path.
    /// </summary>
    internal static bool NeedsPathFallback(string runnerAnswer) =>
        Verdict(runnerAnswer) is { } v && (v.Code == MismatchCode || v.Code == "1055");

    /// <summary>
    /// Whether LabVIEW shows a Project Explorer for this project's FILE NAME - read from the
    /// window titles (`Repro.lvproj - Project Explorer`), with no LabVIEW call. A name, not a path:
    /// a same-named project from another folder also matches, and then the close by path loads,
    /// saves and closes the one named, whose rewrite projectRewrite reports.
    /// </summary>
    internal static bool ProjectWindowOpen(IEnumerable<string> titles, string projectPath)
    {
        var name = Path.GetFileName(projectPath);
        return titles.Any(t => t.StartsWith(name, StringComparison.OrdinalIgnoreCase)
                               && t.EndsWith("Project Explorer", StringComparison.Ordinal));
    }

    private static IEnumerable<string> ProjectWindowTitles() =>
        LabViewState.Take(Win32LabViewMachine.Instance).Windows.Select(w => w.Window.Title);

    /// <summary>The refusal when a library or class window is in front and no path was given.</summary>
    internal static string NotAProjectRefusal(string helperVi, string aixml, bool helperGenerated, long elapsedMs) =>
        Json.Document(new JsonObject
        {
            ["closed"] = false,
            ["nothingToClose"] = false,
            ["refused"] = "activeWindowNotAProject",
            ["activeProjectPath"] = VisInMemory.NotAPath,
            ["helperViPath"] = helperVi,
            ["helperAixmlPath"] = Path.GetFullPath(aixml),
            ["helperGenerated"] = helperGenerated,
            ["elapsedMs"] = elapsedMs,
            ["note"] = NotAProjectNote,
            ["projectSweep"] = new JsonObject
            {
                ["swept"] = false,
                ["reason"] = "closeRefused",
                ["note"] = "Nothing was saved, so nothing was adopted and there is nothing to tidy.",
            },
        });

    /// <summary>
    /// The helper's own error cluster, out of the runner's payload. Null when the payload is not a
    /// runner answer at all - a guard failure, or something unparsable - which the callers pass
    /// through untouched rather than dressing up as a close that did not happen.
    /// </summary>
    private static (string? Status, string? Code, string Source)? Verdict(string runnerAnswer)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(runnerAnswer); }
        catch (JsonException) { return null; }

        if (root is not JsonObject payload ||
            (payload.TryGetPropertyValue("ok", out var ok) && ok?.GetValue<bool>() == false))
            return null;

        var values = payload["values"] as JsonObject;
        return (Value(values, "status"), Value(values, "code"), Value(values, "source") ?? "");
    }

    /// <summary>
    /// Turn the runner's payload into this tool's answer: did the chain raise an error, and if so
    /// what does it most likely mean. Separated from the RPC work so the two failures that have
    /// their own advice are unit-testable without LabVIEW.
    /// </summary>
    internal static string Describe(
        string runnerAnswer, string viPath, string helperVi, string aixml, bool helperGenerated)
    {
        if (Verdict(runnerAnswer) is not { } verdict) return runnerAnswer;
        var (status, code, source) = verdict;

        // The helper's own error cluster decides, not the runner's errorCode - that one belongs to
        // the runner and is 0 whenever the target merely ran.
        var raised = status is not null && status != "0";
        var closed = status is not null && !raised;

        var result = new JsonObject
        {
            ["closed"] = closed,
            ["viPath"] = Path.GetFullPath(viPath),
            ["helperViPath"] = helperVi,
            ["helperAixmlPath"] = Path.GetFullPath(aixml),
            ["helperGenerated"] = helperGenerated,
            ["errorCode"] = int.TryParse(code, out var parsed) ? parsed : 0,
            ["errorSource"] = source,
        };

        if (Hint(code, source) is { } hint) result["hint"] = hint;

        result["note"] = closed
            ? "The chain raised no error, so the panel was closed inside the IDE's instance and " +
              "the VI should now be regenerable. The decisive proof is the regeneration itself, " +
              "which this tool does not perform."
            : status is null
                ? "The helper returned no status, so nothing can be concluded about the VI. " +
                  "Check that the helper VI generated correctly."
                : "The chain raised an error, so the VI was almost certainly NOT released and " +
                  "lvai_convert_aixml_to_vi will still answer Error 1357.";

        return Json.Document(result);
    }

    /// <summary>
    /// What a failing chain most likely means. Both cases are preconditions rather than faults,
    /// and both were measured - see the class remarks.
    /// </summary>
    internal static string? Hint(string? code, string source) =>
        code == "1055"
            ? "Error 1055 is 'Project:Active Project' finding no ACTIVE project in the IDE. Open " +
              "the VI's .lvproj and make it the active project, then try again. Note that " +
              "lvai_open_file was measured to make a project active on one occasion and not on " +
              "another, so treat 'active' as the user's IDE state."
        // 1149 IS NOT THE MEMBERSHIP FAILURE, and it used to be reported as one. Measured
        // 2026-08-26 against lvai_create_accessors.vi, which a project HAD adopted: a helper run
        // headlessly through a VI reference never gets a front-panel WINDOW, so there is no window
        // whose State can be written. Nothing about membership would fix it, and nothing in the
        // catalogue's 3 078 methods unloads a VI, so a window-less VI in memory cannot be evicted
        // through this interface at all.
        : code == "1149"
            ? "Error 1149 means the VI has no front-panel WINDOW to close. That is what a VI run " +
              "headlessly through a VI reference looks like - it is in memory but was never " +
              "opened, so this route does not apply to it and no other route in this interface " +
              "does either. Restarting LabVIEW is the only eviction for such a VI."
        : source.Contains("Front Panel Window", StringComparison.OrdinalIgnoreCase)
            ? "The write to 'Front Panel Window:State' failed, which is what happens when the VI " +
              "is not a MEMBER of the active project. A VI opened loose is loaded where the " +
              "project's application cannot see its panel. Add it to the project and open it " +
              "through the project - a VI already loaded in the wrong place cannot be rescued, so " +
              "this is a rule about generation rather than repair."
        : null;

    /// <summary>One indicator's plain value out of the runner's `values` map, or null.</summary>
    private static string? Value(JsonObject? values, string name) =>
        values?[name] is JsonObject entry ? entry["value"]?.GetValue<string>() : null;

    /// <summary>
    /// Validate then generate the helper VI. Returns null on success, or a ready-made error
    /// payload - the same two failures IconTools documents, and Error 1051 in particular is
    /// unrecoverable without changing the target name.
    /// </summary>
    private async Task<string?> GenerateHelperAsync(
        string aixml, string helperVi, int timeoutSeconds, CancellationToken ct)
    {
        // ON PYLABVIEW the helper is COMPOSED, into the path the caller chose - which
        // AixmlBackend.HelperFolder() already puts in helpers-pylabview on that route
        if (BackendRoute.OnPyLabview)
            return await BackendRoute.ConvertAsync(connection, aixml, helperVi, timeoutSeconds, ct)
                is { } refused
                ? Json.Error("helperNotComposable", refused, new { aiXmlPath = Path.GetFullPath(aixml) })
                : null;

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
            new
            {
                helperViPath = helperVi,
                errorCode = generation.ErrorCode,
                viExistsNow = File.Exists(helperVi),
                hint = generation.ErrorCode switch
                {
                    1051 => "Error 1051 means a VI of that name is already in LabVIEW's memory - " +
                            "and a failed generation leaves the name occupied for the rest of the " +
                            "session. Pass a different helperViPath, or restart LabVIEW.",
                    7 => "Error 7 is LabVIEW refusing to save into " +
                         $"'{Path.GetDirectoryName(helperVi)}'. The directory does exist - this " +
                         "tool creates it - so the location itself is being refused; that has been " +
                         "measured under %LOCALAPPDATA%. Pass helperViPath somewhere else, " +
                         "somewhere under %TEMP% for instance.",
                    _ => null,
                },
            });
    }

    private static string? DefaultHelperAixmlPath() =>
        StatusTools.ScriptsDirectory() is { } scripts
            ? Path.Combine(scripts, HelperAixmlFileName)
            : null;

    /// <summary>
    /// Under TEMP for the reason IconTools measured: LabVIEW's Save:Instrument fails with Error 7
    /// when saving a generated VI under %LOCALAPPDATA%, with the directory present and writable,
    /// while %TEMP% accepts it.
    /// </summary>
    private static string DefaultHelperViPath() =>
        Path.Combine(AixmlBackend.HelperFolder(), "lvai_close_vi.vi");

    private static string? DefaultProjectHelperAixmlPath() =>
        StatusTools.ScriptsDirectory() is { } scripts
            ? Path.Combine(scripts, ProjectHelperAixmlFileName)
            : null;

    private static string DefaultProjectHelperViPath() =>
        Path.Combine(AixmlBackend.HelperFolder(), "lvai_close_active_project.vi");
}
