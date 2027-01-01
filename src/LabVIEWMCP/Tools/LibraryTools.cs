using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Library MEMBERSHIP - putting a class or a VI that already exists into a `.lvlib`.
///
/// WHY THIS IS NOT A FILE EDIT. A `.lvlib` is plain XML and a `.lvclass` carries its owning library
/// as two ordinary properties, so writing both by hand looks like the whole job. It is not, and the
/// failure is silent up to the point where everything is broken: measured 2026-09-17, hand-writing
/// `NI.Lib.ContainingLib` + `ContainingLibPath` into `Hund.lvclass` and listing it in a hand-written
/// `.lvlib` took all three of that class's VIs from `execState 1` to `eBad`, while
/// `lvai_describe_class` reported `qualifiedName Hund.lvlib:Hund.lvclass`, both files parsed, and
/// the encodings were intact. The property changes the class's QUALIFIED NAME; nothing relinks the
/// members that call each other by it.
///
/// WHAT DOES THE JOB is NI's own `{LV.Library}` `AddItem` followed by
/// `Edit LVLibs.lvlib:Save All This Library.vi` - the pair `Create Child Actor.vi` ends with. Since
/// 2026-11-03 the library FILE is saved on its own between the two, and Save All saves only the
/// MODIFIED members: Save All stopped at a member that was broken at that moment, left the .lvlib
/// unsaved and re-saved 21 unchanged members (session-7 report M3). Driven
/// against an existing file it writes BOTH halves and relinks the callers. Verified on the same kind
/// of change the hand edit broke: `Append To Log.vi`, called by three class methods, moved into
/// `Aquarium.lvlib` and every caller still `execState 1` after a project close.
///
/// IT DOES NOT TOUCH THE `.lvproj`, ON PURPOSE. `AddItem` needs the project OPEN and ACTIVE, and a
/// surviving `.lvproj` edit needs it CLOSED - the mutual exclusion this repository already records
/// for `lvai_generate_mock_class`'s `addToProject`. A member that was listed in the project on its
/// own should lose that entry, because it now belongs through its library; the answer NAMES it
/// rather than editing it behind a call that cannot safely do both.
/// </summary>
[McpServerToolType]
internal sealed class LibraryTools
{
    private const string HelperAixmlFileName = "lvai_add_one_to_library.xml";

    /// <summary>The helper's indicator for the save of the LIBRARY FILE alone, before Save All.</summary>
    internal const string LibrarySaveError = "library save error";

    /// <summary>Item keys accepted in <c>itemsJson</c>, read out of the parser below in full.</summary>
    private static readonly string[] ItemKeys = ["path", "name", "type"];

    [McpServerTool(Name = "lvai_add_to_library", Destructive = true, OpenWorld = true,
        Title = "Add existing classes or VIs to a LabVIEW library")]
    [Description("""
        Library: add EXISTING classes or VIs to a `.lvlib`. MUTATING. DEFAULT for .vi/.ctl items with
        projectPath: the FILE route - library, items and every file under the project's folder that
        links to an item rewritten with no LabVIEW, the items' own .lvproj entries dropped, a pinned
        save version kept (`route: "file"`, `callersRewritten`, `membersRelabelled`,
        `projectEntriesDropped`; docs/library-creation.md §8). LabVIEW's route for a class item, no
        projectPath, or where LabVIEW holds the library or one of those files (`fileRouteSkipped`):
        NI's `{LV.Library}` `AddItem`, a save of the library file, then `Save All This Library.vi`,
        which RELINKS; a member that cannot be saved is reported under `memberSaveErrors` with the
        membership already on disk - do not re-run then. It needs the project OPEN and ACTIVE there
        (Error 1055 otherwise; projectPath opens it) and does NOT edit the .lvproj: entries that
        now belong through the library are named under `projectEntriesToRemove` - remove them with
        the project CLOSED. Never write `NI.Lib.ContainingLib` by hand - that leaves every member
        eBad with all file checks green.
        `folder` adds into a virtual folder; a folder not in the library is REFUSED (NI would
        silently fall back to the root); `verify.placedIn` says where each item landed.
        `verify.items` is re-read from the saved .lvlib; `verify.lostItems` names items it had
        before the call and lost to LabVIEW's save (ok false: add them again).
        `scope` "private" makes the items library-private (only the library's own VIs may call
        them) through NI's {LV.Library} Set Source Scope; `verify.scopeWrong` names any whose saved
        NI.LibItem.Scope disagrees. One scope per call - add the API FIRST, the internals second: a
        private item that a VI outside the library calls is refused (`hasCallers`, nothing written).
        ORDER for an actor: class, methods, library, messages - an actor added after its message
        classes exist leaves every Do.vi eBad while this answers ok; only lvai_exec_state sees it.
        """)]
    public async Task<string> AddToLibraryAsync(
        [Description("Absolute path to the .lvlib the items should belong to. It must already exist")]
        string libraryPath,
        [Description("""
            JSON array of items to add, e.g.
            [{"path":"C:\\p\\Pump\\Pump.lvclass"},{"path":"C:\\p\\Log.vi","type":"VI"}]
            `path` required, file must exist; `name` defaults to the file name; `type` defaults to
            LVClass/VI by extension (.ctl is VI too) - any other extension must give its type.
            """)]
        string itemsJson,
        [Description("""
            Existing virtual folder in the library to add into, e.g. "Messages for this Actor";
            omit for the root. One folder per call.
            """)]
        string? folder = null,
        [Description("The .lvproj to open first; omit only when one is already active. Never edited.")]
        string? projectPath = null,
        [Description("Internal: where the helper VI is kept. Omit it.")] string? helperViPath = null,
        [Description("Internal: the helper's AIXML source. Omit it.")]
        string? helperAixmlPath = null,
        [Description("Local budget in seconds, per item")] int timeoutSeconds = 300,
        CancellationToken ct = default,
        [Description("""
            "public" or "private" for every item of this call; omit to leave LabVIEW's default
            (public). Private: a subVI only the library's own VIs call.
            """)]
        string? scope = null,
        [Description("""
            Find the VIs that call an item (or a member of an item class) BY PATH - a same-named
            file elsewhere is no caller - open those the PROJECT lists through it before the add and
            save them after it, so they relink (`callers.found`; an item that calls a class of the
            same call: `callers.amongItems`). A caller the project does not list
            (`callers.notInProject`) or one in vi.lib, instr.lib, user.lib or LVAddons
            (`callers.protected`) is reported and never opened or saved. The file route REWRITES
            found and notInProject callers in place (protected ones never). On LabVIEW's route a
            notInProject caller of a CLASS item stays BROKEN and is named at the top under
            `callersLeftBroken`: list such VIs (tests) in the project first. Default true; false
            leaves a caller on the old link.
            """)]
        bool relinkCallers = true,
        [Description("""
            true: answer the callers relinkCallers would open and save, and stop - nothing added,
            LabVIEW not touched. Needs projectPath.
            """)]
        bool listCallersOnly = false,
        [Description(AddRouteDescription)] string? route = null) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(async () =>
        {
            if (InPlaceEditTools.RepresentationRoute(route, out var badRoute) is not { } fileOnly) return badRoute!;
            if (!File.Exists(libraryPath))
                return Json.Error("libraryMissing",
                    $"No .lvlib at '{libraryPath}'. This tool adds to a library that already " +
                    "exists; lvai_create_library creates one.",
                    new { libraryPath });

            var library = Path.GetFullPath(libraryPath);
            if (!library.EndsWith(".lvlib", StringComparison.OrdinalIgnoreCase))
                return Json.Error("notALibrary",
                    $"'{library}' is not a .lvlib.", new { libraryPath = library });
            if (ScopeCode(scope) is not { } scopeCode)
                return Json.Error("badArguments",
                    $"scope '{scope}' is neither \"public\" nor \"private\"; omit it to leave the default.",
                    new { scope });

            List<Item> items;
            try { items = ParseItems(itemsJson); }
            catch (Exception e) when (e is ArgumentException or JsonException)
            {
                return Json.Error("badArguments", e.Message, new { itemsJson });
            }

            if (items.Count == 0)
                return Json.Error("badArguments",
                    "itemsJson is an empty array, so this call asks for nothing.", new { itemsJson });

            // EVERY CHECK BELOW RUNS BEFORE LABVIEW. AddItem on a library LabVIEW holds open is not
            // a step that undoes cleanly, so the answerable questions - does the file exist, is the
            // type knowable, is it in there already - are settled from the files first.
            foreach (var item in items)
                if (!File.Exists(item.Path))
                    return Json.Error("itemFileMissing",
                        $"No file at '{item.Path}'. A library item is a file that already exists.",
                        new { path = item.Path });

            if (items.Select(i => i.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()
                != items.Count)
                return Json.Error("badArguments",
                    "itemsJson names the same path more than once. Adding a file twice is not a " +
                    "thing a library can hold, and which entry won would not be decidable here.",
                    new { paths = new JsonArray([.. items.Select(i => (JsonNode)i.Path)]) });

            foreach (var item in items)
                if (item.Type is null)
                    return Json.Error("typeNotDerivable",
                        $"'{Path.GetFileName(item.Path)}' has extension " +
                        $"'{Path.GetExtension(item.Path)}', for which no library item type is " +
                        "known here - only .lvclass (LVClass), .vi and .ctl (VI) are measured. Pass " +
                        "`type` for this item. Guessing is how a library gets an entry LabVIEW " +
                        "cannot bind.",
                        new { path = item.Path });

            Existing existing;
            try { existing = ReadLibrary(library); }
            catch (Exception e) when (e is IOException or System.Xml.XmlException)
            {
                return Json.Error("libraryUnreadable",
                    $"'{library}' could not be read as XML: {e.Message}", new { libraryPath = library });
            }

            // THE FOLDER, by name or by path (OwnerFolderSpec). A bare name two folders share is
            // refused as lvai_move_to_folder refuses it: a DQMH library has `Requests` at its root
            // and under `Public API`, and NI's helper put the item into one of them in silence
            // (gap report 2026-12-14). `libraryFolderForHelper` is the name the LabVIEW route can use.
            string? libraryFolderForHelper = null;
            if (folder is { Length: > 0 })
            {
                if (OwnerFolderSpec.Segments(folder) is null)
                    return Json.Error("badArguments",
                        "folder carries a line break, leading/trailing blanks or an empty path segment.",
                        new { folder });
                var owner = OwnerFile.Read(library);
                var named = OwnerFolderSpec.Matches(owner, folder);
                var folderPaths = new JsonArray([.. OwnerFolderSpec.Paths(owner).Select(f => (JsonNode)f)]);
                if (named.Count > 1)
                    return FolderTools.FolderAmbiguous(library, folder, named, folderPaths);
                if (named.Count == 0)
                    return Json.Error("folderNotInLibrary",
                        $"'{library}' has no virtual folder '{folder}'. NI's AddItem would silently put " +
                        "the item at the library ROOT instead, which is the one outcome nobody would " +
                        "notice, so this is refused here. Create it with lvai_move_to_folder, or name an " +
                        "existing one - a nested folder by its path from the root.",
                        new JsonObject
                        {
                            ["libraryPath"] = library,
                            ["folder"] = folder,
                            ["foldersInLibrary"] = folderPaths,
                        });
                folder = OwnerFolderSpec.IsPath(folder) ? OwnerFolderSpec.Canonical(named[0]) : named[0].Name;
                libraryFolderForHelper = OwnerFolderSpec.IsPath(folder) ? OwnerFolderSpec.HelperName(owner, folder) : folder;
            }

            foreach (var item in items)
                if (existing.Holds(item))
                    return Json.Error("itemAlreadyInLibrary",
                        $"'{library}' already lists '{item.Name}'. AddItem on an item the library " +
                        "already holds is not a repair, and this call would not tell you which of " +
                        "the two entries you ended up with.",
                        new JsonObject
                        {
                            ["libraryPath"] = library,
                            ["name"] = item.Name,
                            ["path"] = item.Path,
                            ["itemsAlreadyThere"] =
                                new JsonArray([.. existing.Names.Select(n => (JsonNode)n)]),
                        });

            if (scopeCode == 2 && (projectPath is { Length: > 0 } && File.Exists(projectPath)
                    ? Path.GetFullPath(projectPath) : MemberScopeTools.NearestProject(library)) is { } searched
                && CallersLosingAccess(searched, library, [.. items.Select(i => i.Path)]) is { Count: > 0 } losing)
                return Json.Error("hasCallers",
                    "VIs outside the library call an item that would become private - `callers` names them per item. " +
                    "LabVIEW would load them broken. Nothing was written. Add those items public, or add the callers " +
                    "that belong into the library first (or in the same call).",
                    new JsonObject { ["libraryPath"] = library, ["callers"] = losing });

            // A DRY RUN, from the files: which VIs would be opened and saved. Issue #163's add was
            // about to save a vendor driver's copy; this shows that before LabVIEW is touched.
            if (listCallersOnly)
            {
                if (projectPath is not { Length: > 0 } || !File.Exists(projectPath))
                    return Json.Error("badArguments",
                        "listCallersOnly reads the callers from the project's files and needs projectPath " +
                        "naming an existing .lvproj.", new { projectPath });
                var dry = OutsideCallers(Path.GetFullPath(projectPath), items.Select(i => i.Path));
                return Json.Document(new JsonObject
                {
                    ["ok"] = true,
                    ["listCallersOnly"] = true,
                    ["libraryPath"] = library,
                    ["callers"] = CallerReport(dry, ItemCallersOfClasses(items.Select(i => i.Path))),
                    ["note"] = "Nothing was added and LabVIEW was not touched. callers.found and " +
                               "callers.amongItems would be opened through the project and saved; notInProject and protected never are.",
                });
            }

            JsonObject? skipped = null;
            // ONLY THE CLASSES GO THROUGH LabVIEW. Its helper adds one item a run and saves library and
            // callers each time, so one class among them cost every other item that route: 43 s of a
            // closing step for 21 items, 32 s for 11 (2026-12-31, docs/cold-build-three-apps-1.md).
            JsonObject? filed = null;
            if (!InPlaceEditTools.LabViewOnly(route) && !fileOnly
                && items.Where(TakesFileRoute).ToList() is { Count: > 0 } plain && plain.Count < items.Count)
            {
                var (first, _, _) = await AddInFileAsync(library, plain, folder, scopeCode,
                    projectPath, relinkCallers, timeoutSeconds, ct);
                if (first is not null)
                {
                    filed = Read(first) as JsonObject;
                    if (filed?["ok"]?.GetValue<bool>() is not true) return first;
                    items = [.. items.Where(i => !TakesFileRoute(i))];
                    existing = ReadLibrary(library);
                }
            }
            if (!InPlaceEditTools.LabViewOnly(route))
            {
                var (answer, why, detail) = await AddInFileAsync(library, items, folder, scopeCode,
                    projectPath, relinkCallers, timeoutSeconds, ct);
                if (answer is not null) return answer;
                if (fileOnly)
                    return Json.Error("fileRouteRefused",
                        $"The file route does not take this add ({why}): {detail}. Nothing was written. " +
                        "Omit route to let LabVIEW do it.", new { libraryPath = library, reason = why });
                skipped = new JsonObject { ["reason"] = why, ["detail"] = detail };
            }
            var labview = await AddThroughLabViewAsync();
            if (JsonNode.Parse(labview) is not JsonObject routed) return labview;
            routed["route"] = OwnerDescriptionTools.LabViewRoute;
            if (skipped is not null) routed["fileRouteSkipped"] = skipped;
            if (filed is not null) AddFiledItems(routed, filed);
            return Json.Document(routed);

            async Task<string> AddThroughLabViewAsync()
            {
            // NI's helper finds a folder by NAME: a path whose leaf another folder shares is the
            // file route's alone
            if (folder is { Length: > 0 } && libraryFolderForHelper is null)
                return Json.Error("folderPathNeedsFileRoute",
                    $"'{folder}' ends in a folder name another folder of the library shares, and LabVIEW's " +
                    "route finds a folder by NAME - so it cannot put the item there. Nothing was added." +
                    (skipped is not null ? $" The file route did not take this add: {skipped["detail"]}." : "") +
                    // a class never takes the file route, so closing the project cannot help it (2026-12-15)
                    ((string?)skipped?["reason"] == "itemType"
                        ? " Add it without `folder`, close the project, then move it there with lvai_move_to_folder."
                        : " Close the project (LabVIEW must not hold the library) and call again without route=\"labview\"."),
                    new JsonObject { ["libraryPath"] = library, ["folder"] = folder, ["fileRouteSkipped"] = skipped?.DeepClone() });
            // Another open project holding a library of this name makes AddItem answer 56003
            // (measured 2026-12-11): refused before LabVIEW is touched.
            if (projectPath is { Length: > 0 } && OpenProjects.Refusal(projectPath, library) is { } clash)
                return clash;

            var aixml = helperAixmlPath ?? (StatusTools.ScriptsDirectory() is { } scripts
                ? Path.Combine(scripts, HelperAixmlFileName) : null)
                ?? throw new FileNotFoundException(
                    "The helper's AIXML source could not be located: no scripts folder next to " +
                    "the exe (pylv_status reports it as scriptsDirectory). Pass helperAixmlPath " +
                    $"explicitly, pointing at {HelperAixmlFileName}.");
            if (!File.Exists(aixml))
                throw new FileNotFoundException($"No helper AIXML at '{aixml}'.", aixml);

            var steps = new JsonArray();
            var helperVi = await BackendRoute.HelperAsync(aixml,
                helperViPath ?? "lvai_add_one_to_library.vi", timeoutSeconds, ct);

            if (projectPath is { Length: > 0 })
            {
                var opened = await new ActionTools().OpenFileAsync(
                    viPath: null, projectPath: Path.GetFullPath(projectPath),
                    checkActive: true, timeoutSeconds, ct: ct);
                steps.Add(new JsonObject { ["step"] = "openProject", ["answer"] = Read(opened) });
                if ((Read(opened) as JsonObject)?["projectBecameActive"]?.GetValue<bool>() is false)
                    return Json.Error("projectDidNotBecomeActive",
                        "The project did not become active, and AddItem reaches LabVIEW through " +
                        "Project:Active Project - every item would answer Error 1055. The measured " +
                        "cause is LabVIEW not having the foreground.",
                        new JsonObject { ["steps"] = steps });
            }

            // A folder whose every entry this call takes over is left EMPTY at the project's next
            // save; it is recorded so the close sweep removes it (ProjectFolderLedger).
            var ledgerProject = projectPath is { Length: > 0 } ? projectPath
                : (await new ActionTools().ProjectIsActiveAsync(timeoutSeconds, ct: ct)).Item3;
            var foldersToEmpty = ledgerProject is { Length: > 0 } && File.Exists(ledgerProject)
                ? ProjectFolderLedger.Record(ledgerProject, items.Select(i => i.Path)) : [];

            // CALLERS OUTSIDE THE ITEMS RELINK ONLY WHILE LOADED. Save All This Library relinks the
            // callers LabVIEW holds in memory and nothing else: measured 2026-11-23, a VI outside the
            // library that called a class method stayed eBad ("Missing subVI Cls.lvclass:Touch.vi",
            // its class constant "Refers to a missing LabVIEW class") when it was not loaded, and
            // came back execState 1 cold when it was opened through the project first and saved
            // after. Four Caraya test VIs of a real build broke the same way. So they are found from
            // the files, opened before the add and saved after it - ONLY those the project lists and
            // that link to an item by path (CallerScan; issue #163).
            var callerReport = new JsonObject();
            List<string> callers = [];
            List<string> leftBroken = [];
            string? saveHelperVi = null;
            var helpers = new HousekeepingHelpers();
            if (relinkCallers && ledgerProject is { Length: > 0 } && File.Exists(ledgerProject))
            {
                CallProgress.Stage("find callers in the project's files");
                var scan = OutsideCallers(Path.GetFullPath(ledgerProject), items.Select(i => i.Path));
                // AN ITEM CAN BE A CALLER TOO: a VI added beside a class it calls is relinked no more
                // than one outside (ItemCallersOfClasses, measured 2026-12-17).
                var amongItems = ItemCallersOfClasses(items.Select(i => i.Path));
                callers = [.. scan.InProject, .. amongItems];
                callerReport = CallerReport(scan, amongItems);
                leftBroken = ClassCallersLeftBroken(Path.GetFullPath(ledgerProject), items.Select(i => i.Path));
                if (callers.Count > 0)
                {
                    var (saveVi, _, saveFailure) = await helpers.EnsureAsync(
                        ClassMembershipTools.SaveHelper, timeoutSeconds, ct);
                    if (saveFailure is not null) return saveFailure;
                    saveHelperVi = saveVi;

                    var opened = await helpers.OpenThroughProjectAsync(
                        callers, Path.GetFullPath(ledgerProject), timeoutSeconds, ct);
                    steps.Add(new JsonObject { ["step"] = "openCallers", ["opened"] = opened });
                    var failed = opened.Where(o => o?["errorCode"]?.GetValue<int>() is not 0)
                        .Select(o => o!["viPath"]!.GetValue<string>()).ToList();
                    if (failed.Count > 0)
                        return Json.Error("callerOpenFailed",
                            "These VIs call an item and could not be opened through the project, so they " +
                            "would keep the old link: " + string.Join(", ", failed) + ". Nothing was " +
                            "added. relinkCallers false adds anyway.",
                            new JsonObject
                            {
                                ["callers"] = new JsonArray([.. failed.Select(f => (JsonNode)f)]),
                                ["steps"] = steps,
                            });
                }
            }
            else
                callerReport["skipped"] = relinkCallers
                    ? "No active project to find callers under."
                    : "relinkCallers is false.";

            // ONE RUN PER ITEM. The helper adds one item and saves the library, which keeps it
            // simple enough to read; the loop lives here so the CALLER still spends one turn.
            var added = new JsonArray();
            var memberSaveErrors = new JsonArray();
            foreach (var item in items)
            {
                CallProgress.Item("add item", added.Count, items.Count, item.Name);
                var inputs = HelperInputs(library, item.Name, item.Path, item.Type, libraryFolderForHelper, scopeCode);

                var answer = await new RunTools().RunViAndReadValuesAsync(
                    helperVi, inputs.ToJsonString(), timeoutSeconds, ct: ct);

                steps.Add(new JsonObject
                {
                    ["step"] = "addItem",
                    ["name"] = item.Name,
                    ["answer"] = Read(answer),
                });

                if (BackendRoute.RunRefusal(answer) is { } refusal)
                {
                    var stopped = new JsonObject { ["itemsAdded"] = added.DeepClone(), ["steps"] = steps };
                    await SaveCallersAfterStopAsync(stopped);
                    return Json.Error(refusal, $"The helper did not run for '{item.Name}' - `steps` " +
                        "holds the refusal. Items before it are in the library and saved.", stopped);
                }

                // TWO ERRORS SINCE 2026-11-03 (session-7 report M3). The library file is saved on
                // its own first, so when Save All then stops at a MEMBER - one still broken at that
                // moment, or read-only - the membership is on disk anyway and the item counts as
                // added; the member's error is reported, not mistaken for the add failing. Before,
                // Save All stopped first and the .lvlib stayed unsaved while AddItem had happened
                // in memory, and the answer said error 1.
                var values = Values(answer);
                var libraryCode = ErrorCode(values, LibrarySaveError);
                if (ErrorCode(values) is { } code && code != 0)
                {
                    if (libraryCode is 0)
                        memberSaveErrors.Add(new JsonObject
                        {
                            ["item"] = item.Name,
                            ["errorCode"] = code,
                            ["errorSource"] = ErrorSource(values),
                        });
                    else
                    {
                        // 56003 on AddItem: measured 2026-12-11 with another open project holding a
                        // library of the same name (OpenProjects); name what is open beside it.
                        var others = code == 56003 && projectPath is { Length: > 0 }
                            ? OpenProjects.OthersNow(projectPath) : [];
                        var stopped = new JsonObject
                        {
                            ["ok"] = false,
                            ["failedAtItem"] = item.Name,
                            ["errorCode"] = code,
                            ["errorSource"] = ErrorSource(values),
                            ["libraryPath"] = library,
                            ["itemsAdded"] = added.DeepClone(),
                            ["memberSaveErrors"] = memberSaveErrors.DeepClone(),
                            ["steps"] = steps,
                            ["otherOpenProjects"] = others.Count > 0 ? OpenProjects.Describe(others) : null,
                            ["note"] = "AddItem or the save of the library file stopped at this item. " +
                                "The items before it are already in the library and saved - re-run " +
                                "with only the ones that are left, because re-adding one is refused." +
                                (code == 56003
                                    ? " Error 56003 was measured with ANOTHER project open in LabVIEW that holds a " +
                                      "library of the same name (otherOpenProjects): close it in LabVIEW or restart " +
                                      "LabVIEW - it is not the active project, so lvai_close_active_project does not reach it."
                                    : ""),
                        };
                        await SaveCallersAfterStopAsync(stopped);
                        return Json.Document(stopped);
                    }
                }

                added.Add(new JsonObject
                {
                    ["name"] = item.Name, ["path"] = item.Path, ["type"] = item.Type,
                });
            }

            var callersNotSaved = await SaveCallersAsync();

            // SAVE THE RELINKED CALLERS. A relink sets no Mods bit, so the helper saves every listed
            // path whether or not LabVIEW calls it modified.
            async Task<List<string>> SaveCallersAsync()
            {
                if (callers.Count == 0 || saveHelperVi is null) return [];
                CallProgress.Item("save relinked callers", 0, callers.Count);
                var (saved, saveError) = await helpers.RunAsync(saveHelperVi, new()
                {
                    ["save listed"] = "true",
                    ["save paths"] = DqmhFrameTools.StringArrayXml("save paths", callers),
                }, timeoutSeconds, ct);
                var lines = saved is null ? []
                    : ClassMembershipTools.ParseLines(HousekeepingHelpers.Strings(saved, "lines"));
                var savedPaths = lines.Where(l => l.Saved && l.Code == 0).Select(l => l.Path)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var notSaved = callers.Where(c => !savedPaths.Contains(c)).ToList();
                callerReport["saved"] = new JsonArray([.. callers.Where(savedPaths.Contains).Select(c => (JsonNode)c)]);
                callerReport["notSaved"] = new JsonArray([.. notSaved.Select(c => (JsonNode)c)]);
                if (saveError is not null) callerReport["saveError"] = saveError;
                return notSaved;
            }

            // A STOP INSIDE THE LOOP STILL SAVES THE CALLERS. Measured 2026-12-11 (ATM run 4,
            // docs/cold-build-atm-pc-oo-4.md §3.1): lvai_create_library added the two classes, then
            // AddItem answered 56003 on the fifth item and the call returned - the 12 test VIs it had
            // opened were never saved, and the 7 that call class methods kept the unqualified name
            // and read eBad, with nothing in the answer to say so. Now the callers are saved for the
            // items that did go in, and any caller of an ADDED item that stays unsaved is named at
            // the top (`callersLeftUnrelinked`).
            async Task SaveCallersAfterStopAsync(JsonObject stopped)
            {
                if (added.Count > 0)
                {
                    var notSaved = await SaveCallersAsync();
                    AddCallersLeftUnrelinked(stopped, notSaved);
                }
                AddCallersLeftBroken(stopped, leftBroken);
                stopped["callers"] = callerReport.DeepClone();
            }

            // ASK THE FILE. Every run reporting 0 is also what an AddItem that reached a different
            // copy of the library would produce, so the member list is read back off disk.
            var verify = new JsonObject();
            var verified = false;
            try
            {
                var after = ReadLibrary(library);
                var missing = items.Where(i => !after.Holds(i)).Select(i => i.Name).ToArray();

                // WHERE IT LANDED, not just that it is in there. NI's AddItem falls back to the
                // root without saying so, and the up-front guard cannot see a folder that exists
                // but does not take the item.
                var placedOwner = folder is { Length: > 0 } ? OwnerFile.Read(library) : null;
                var elsewhere = placedOwner is not null
                    ? items.Where(i => placedOwner.ItemAt(i.Path) is not { } listed
                                       || !OwnerFolderSpec.Holds(listed, folder!))
                        .Select(i => i.Name).ToArray()
                    : [];

                // THE SCOPE, from the file too: NI writes NI.LibItem.Scope 2 for a private item and
                // nothing for a public one
                var scopeWrong = scopeCode == 0 ? [] : items
                    .Where(i => (ReadItemScope(library, i.Name) ?? 1) != scopeCode).Select(i => i.Name).ToArray();
                verify["scopeWrong"] = new JsonArray([.. scopeWrong.Select(n => (JsonNode)n)]);

                // WHAT LabVIEW'S SAVE TOOK AWAY: it writes ITS copy of the library, so an item the
                // file had and LabVIEW's copy lacked is gone (issue #199, 2026-12-11: B.vi, added on
                // the file route while the project held the library through an auto-populating
                // folder, vanished with the next add on this route and its VI went broken).
                var lost = existing.Names
                    .Where(n => !after.Names.Contains(n, StringComparer.OrdinalIgnoreCase)).ToArray();
                verify["lostItems"] = new JsonArray([.. lost.Select(n => (JsonNode)n)]);

                verified = missing.Length == 0 && elsewhere.Length == 0 && scopeWrong.Length == 0
                           && callersNotSaved.Count == 0 && lost.Length == 0;
                verify["items"] = new JsonArray([.. after.Names.Select(n => (JsonNode)n)]);
                verify["missing"] = new JsonArray([.. missing.Select(n => (JsonNode)n)]);
                verify["placedIn"] = new JsonObject([.. items.Select(i =>
                    new KeyValuePair<string, JsonNode?>(i.Name, after.PlacedIn(i.Name)))]);
                verify["notInRequestedFolder"] =
                    new JsonArray([.. elsewhere.Select(n => (JsonNode)n)]);
                verify["source"] = "the saved .lvlib, re-read as XML - no LabVIEW involved";
            }
            catch (Exception e) when (e is IOException or System.Xml.XmlException)
            {
                verify["note"] = $"The library could not be re-read: {e.Message}";
            }

            if (memberSaveErrors.Count > 0)
                return Json.Document(new JsonObject
                {
                    ["ok"] = false,
                    ["membershipSaved"] = verified,
                    ["libraryPath"] = library,
                    ["itemsAdded"] = added,
                    ["memberSaveErrors"] = memberSaveErrors,
                    ["verify"] = verify,
                    ["projectEntriesToRemove"] =
                        new JsonArray([.. items.Select(i => (JsonNode)i.Name)]),
                    ["steps"] = steps,
                    ["note"] = (verified
                        ? "The items ARE in the library and the .lvlib on disk lists them - do NOT " +
                          "re-run this call, re-adding is refused. "
                        : "The .lvlib does not list every item asked for - read verify.missing. ") +
                        "Saving the library's MODIFIED members stopped with the error under " +
                        "memberSaveErrors, so a member AddItem relinked may be unsaved: a member that " +
                        "is broken at this moment or read-only is the measured cause. Fix it, then " +
                        "save it through the project, and check the callers with lvai_exec_state.",
                });

            var routedAnswer = new JsonObject
            {
                ["ok"] = verified,
                ["libraryPath"] = library,
            };
            AddCallersLeftBroken(routedAnswer, leftBroken);
            foreach (var (key, value) in new JsonObject
            {
                ["itemsAdded"] = added,
                ["helperViPath"] = helperVi,
                ["helperAixmlPath"] = Path.GetFullPath(aixml),
                ["helperGenerated"] = false,
                ["verify"] = verify,
                ["projectEntriesToRemove"] =
                    new JsonArray([.. items.Select(i => (JsonNode)i.Name)]),
                ["foldersLeftEmpty"] = new JsonArray([.. foldersToEmpty.Select(f => (JsonNode)f)]),
                ["callers"] = callerReport,
                ["steps"] = Json.SlimSteps(steps, keep: !verified),
                ["note"] = verified
                    ? "Added and verified from the .lvlib. Each item now belongs to the project " +
                      "THROUGH this library, so remove any entry it had in the .lvproj on its own - " +
                      "with the project CLOSED, or LabVIEW's own save undoes the edit. Check the " +
                      "members with lvai_exec_state afterwards: library membership changes an " +
                      "item's qualified name, and that is exactly what a bad route breaks."
                    : verify["lostItems"] is JsonArray { Count: > 0 }
                        ? "LabVIEW saved its own copy of the library, and verify.lostItems were in the " +
                          ".lvlib before this call and are not any more - an earlier change LabVIEW had " +
                          "not loaded. Each such VI still claims the library and is broken; add it again " +
                          "with this tool, then check the members with lvai_exec_state."
                    : callersNotSaved.Count > 0
                        ? "The items were added, but callers.notSaved names VIs calling them that were " +
                          "relinked in memory and not saved - they keep the old link on disk. Save them, " +
                          "then check them with lvai_exec_state."
                        : "Every run reported 0, but the .lvlib does not list every item asked for, or " +
                          "an item did not land in the folder that was asked for. Treat this as a " +
                          "failure and read verify.missing and verify.notInRequestedFolder.",
            })
                routedAnswer[key] = value?.DeepClone();
            return Json.Document(routedAnswer);
            }
        }));

    /// <summary>
    /// The VIs that call a member of a CLASS item, or carry its class constant, and that the
    /// project does not list: LabVIEW's route relinks only what it loads, so these keep the class's
    /// OLD qualified name on disk and read eBad from then on ("Missing subVI X.lvclass:M.vi",
    /// "Refers to a missing LabVIEW class"). Measured 2026-12-11 in the ATM build
    /// (docs/cold-build-atm-pc-oo-1.md): eight Caraya test VIs, generated before the project
    /// listed them, broke this way while two that call plain VIs of the same add loaded fine -
    /// LabVIEW finds a plain VI by its path and relinks it on load, a class member it does not.
    /// </summary>
    internal static List<string> ClassCallersLeftBroken(string projectPath, IEnumerable<string> itemPaths)
    {
        var items = itemPaths.ToList();
        var classes = items.Where(p => p.EndsWith(".lvclass", StringComparison.OrdinalIgnoreCase)).ToList();
        if (classes.Count == 0) return [];
        // A VI ITEM of the same call that calls the class is no left-over: the route opens and saves it
        // (ItemCallersOfClasses). It was named as broken in five ATM builds (runs 31-36, 2026-12) with
        // execState 1. Only those are taken off - an item the route does not open stays named.
        var relinked = ItemCallersOfClasses(items).Select(Path.GetFullPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. OutsideCallers(projectPath, classes).NotInProject
            .Where(p => !relinked.Contains(Path.GetFullPath(p)))];
    }

    /// <summary>
    /// Puts `callersLeftBroken` at the top of an answer when the add left such callers
    /// (<see cref="ClassCallersLeftBroken"/>). Report-only: `ok` stays what the add itself answered.
    /// </summary>
    internal static void AddCallersLeftBroken(JsonObject answer, IReadOnlyCollection<string> leftBroken)
    {
        if (leftBroken.Count == 0) return;
        answer["callersLeftBroken"] = new JsonArray([.. leftBroken.Select(p => (JsonNode)p)]);
        answer["callersLeftBrokenNote"] =
            "These VIs call a member of a class this call put into the library (or hold its class " +
            "constant), and the project does not list them, so they were not relinked: they keep the " +
            "class's old qualified name and are BROKEN from now on. List every VI that should keep " +
            "working in the project BEFORE adding a class to a library (lvai_add_vis_to_project). " +
            "Now: regenerate them with the library-qualified name (Lib.lvlib:Class.lvclass:Method.vi), " +
            "or delete them if they were scratch files.";
    }

    /// <summary>
    /// Puts `callersLeftUnrelinked` at the top of an answer that STOPPED inside the add loop
    /// when callers it had opened could not be saved: they keep the old link on disk. Report-only.
    /// </summary>
    internal static void AddCallersLeftUnrelinked(JsonObject answer, IReadOnlyCollection<string> notSaved)
    {
        if (notSaved.Count == 0) return;
        answer["callersLeftUnrelinked"] = new JsonArray([.. notSaved.Select(p => (JsonNode)p)]);
        answer["callersLeftUnrelinkedNote"] =
            "The add stopped part-way, and these VIs, opened to be relinked, could not be saved: those " +
            "that call an item already added keep its OLD name on disk and read eBad (a class member: " +
            "\"Missing subVI X.lvclass:M.vi\"). Check them with lvai_exec_state; regenerate a broken one " +
            "with the library-qualified name, or open it through the project and save it.";
    }

    internal const string AddRouteDescription = """
        Omit it: the FILE route where every item is a .vi or .ctl - the library, the added files and
        every file under the project's folder that links to them written with no LabVIEW (a pinned
        save version kept, the items' own project entries dropped); LabVIEW's route for a class item,
        with no projectPath, or where LabVIEW holds the library or one of those files, and the answer
        says why (`fileRouteSkipped`). "file": that route only, refused where it does not fit.
        "labview": NI's AddItem and saves
        """;

    /// <summary>
    /// THE FILE ROUTE (2026-12-06, docs/library-creation.md §8): .vi and .ctl items only - a class
    /// joining a library renames every member, which is not measured in the files. The callers come
    /// from the same scan LabVIEW's route opens (<see cref="OutsideCallers"/>), the project's and
    /// the unlisted ones alike: in the files both can be rewritten, where LabVIEW's route can relink
    /// only what the project loads. Protected ones (vi.lib and kin) are never written.
    /// </summary>
    private async Task<(string? Answer, string? Kind, string? Detail)> AddInFileAsync(
        string library, List<Item> items, string? folder, int scopeCode, string? projectPath,
        bool relinkCallers, int timeoutSeconds, CancellationToken ct)
    {
        if (items.FirstOrDefault(i => !TakesFileRoute(i)) is { } other)
            return (null, "itemType", $"'{other.Name}' is not a .vi or .ctl; a class joining a library goes through LabVIEW");
        if (projectPath is not { Length: > 0 } || !File.Exists(projectPath))
            return (null, "noProjectPath", "the callers are found under the project's folder, and no projectPath names one");
        var project = Path.GetFullPath(projectPath);
        var scan = OutsideCallers(project, items.Select(i => i.Path));
        List<string> callers = relinkCallers ? [.. scan.InProject, .. scan.NotInProject] : [];
        var (answer, why, detail) = await OwnerMembershipFileRoute.AddAsync(
            new OwnerMembershipFileRoute.Request(library, [.. items.Select(i => Path.GetFullPath(i.Path))], folder,
                PrivateScope: scopeCode == 2, callers, project), timeoutSeconds, ct);
        if (answer is null) return (null, why, detail);

        var verified = answer["verified"]!.GetValue<bool>();
        var dropped = (answer["projectEntriesDropped"] as JsonArray)!.Select(n => n!.GetValue<string>())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        answer["libraryPath"] = library;
        answer["scope"] = scopeCode switch { 2 => "private", 1 => "public", _ => null };
        answer["projectEntriesToRemove"] = new JsonArray([.. items
            .Where(i => verified && !dropped.Contains(Path.GetFullPath(i.Path)) && ListsFile(project, i.Path))
            .Select(i => (JsonNode)i.Name)]);
        var report = CallerReport(scan);
        if (!relinkCallers) report["skipped"] = "relinkCallers is false: no caller was rewritten.";
        answer["callers"] = report;
        answer["note"] = verified
            ? "Written into the files with no LabVIEW: the library lists every item, each item's LIBN names " +
              "the library, and every file under the project's folder that links to an item now names it " +
              "qualified (callersRewritten, notInProject ones included). The items' own project entries " +
              "were dropped where the project lists the library. A pinned save version stays as it was. " +
              "Check the members with lvai_exec_state."
            : "The written files did not read back as asked (problems); every file was put back.";
        return (Json.Document(answer), null, null);
    }

    /// <summary>
    /// Per item, the VIs that would lose access to it as a PRIVATE member of <paramref name="library"/>: those
    /// that link to it (to a class item's members too) and are neither in the library nor joining it in this
    /// call. lvai_set_member_scope refused such a call; this tool answered `ok` and left three test VIs broken,
    /// "cannot access the referenced item in private scope" (2026-12-25, docs/cold-build-oo-station.md).
    /// </summary>
    internal static JsonObject CallersLosingAccess(string projectPath, string library, IReadOnlyList<string> itemPaths)
    {
        var items = itemPaths.Select(Path.GetFullPath).ToList();
        var inside = MemberScopeTools.Contents(library).Concat(items).Concat(items
            .Where(i => i.EndsWith(".lvclass", StringComparison.OrdinalIgnoreCase)).SelectMany(ClassMembers))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = new JsonObject();
        foreach (var item in items)
        {
            var scan = OutsideCallers(projectPath, [item]);
            var losing = scan.InProject.Concat(scan.NotInProject).Concat(scan.Protected)
                .Where(c => !inside.Contains(Path.GetFullPath(c))).ToList();
            if (losing.Count > 0) found[Path.GetFileName(item)] = new JsonArray([.. losing.Select(c => (JsonNode)c)]);
        }
        return found;
    }

    private static readonly string[] ItemFileExtensions = [".vi", ".ctl"];

    private static bool TakesFileRoute(Item item) =>
        item.Type == "VI" && ItemFileExtensions.Contains(Path.GetExtension(item.Path).ToLowerInvariant());

    /// <summary>
    /// What the file route added before the classes went through LabVIEW, put into the answer of the
    /// LabVIEW run: a caller that reads `itemsAdded` or `projectEntriesToRemove` must find all items.
    /// </summary>
    internal static void AddFiledItems(JsonObject routed, JsonObject filed)
    {
        foreach (var key in new[] { "itemsAdded", "projectEntriesToRemove" })
        {
            // the LabVIEW run answers an object per item it added, the file route a name
            var both = new JsonArray([.. (filed[key] as JsonArray ?? []).Select(n =>
                key == "itemsAdded" ? new JsonObject { ["name"] = n?.DeepClone() } : n?.DeepClone())]);
            foreach (var n in routed[key] as JsonArray ?? []) both.Add(n?.DeepClone());
            routed[key] = both;
        }
        routed["addedInFile"] = (filed["itemsAdded"] as JsonArray)?.Count ?? 0;
    }

    /// <summary>Whether the project lists <paramref name="file"/> on its own, by URL.</summary>
    private static bool ListsFile(string project, string file)
    {
        try
        {
            var directory = Path.GetFullPath(project);
            return XmlFile.Load(project).Descendants("Item").Any(i =>
                (string?)i.Attribute("URL") is { Length: > 0 } url && !url.Contains('<') && string.Equals(
                    Path.GetFullPath(Path.Combine(directory, url.Replace('/', '\\'))), Path.GetFullPath(file),
                    StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException or ArgumentException) { return false; }
    }

    private sealed record Item(string Path, string Name, string? Type);

    /// <summary>
    /// The VIs that link to an item BY PATH - the item itself, and for a class each member VI -
    /// excluding the items and the members of an item class, which relink with it
    /// (<see cref="CallerScan"/>). Only <c>InProject</c> is ever opened and saved. Until 2026-11-28
    /// this matched FILE NAMES over the whole folder tree and claimed a false match cost "one load
    /// and one save, never a miss": issue #163 showed what that save does to a vendor driver.
    /// </summary>
    internal static CallerScan.Result OutsideCallers(string projectPath, IEnumerable<string> itemPaths)
    {
        var items = itemPaths.Select(Path.GetFullPath).ToList();
        var ownerNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var members = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (!item.EndsWith(".lvclass", StringComparison.OrdinalIgnoreCase)) continue;
            ownerNames.Add(Path.GetFileName(item));
            members.UnionWith(ClassMembers(item));
        }
        return CallerScan.Find(projectPath, [.. items, .. members], [.. items, .. members], ownerNames,
                               [".vi", ".vim"]);
    }

    /// <summary>
    /// The VI ITEMS that call a class item of the SAME call, or hold its class constant. They need
    /// the open-before, save-after of an outside caller: AddItem loads the class first and the VI
    /// later by its old link, so nothing relinks it. Measured 2026-12-17 on the library-relink
    /// fixture - Cls.lvclass and C.vi in one call answered `ok: true` and left C.vi eBad ("Missing
    /// subVI Cls.lvclass:Touch.vi") - after the main VI of a build broke that way
    /// (docs/cold-build-sprinkler-pc-oo-1.md §2.2). Until then every item was taken to relink
    /// itself. A class item calling another class item does: its members load with it, in either
    /// order (measured the same day).
    /// </summary>
    internal static List<string> ItemCallersOfClasses(IEnumerable<string> itemPaths)
    {
        var items = itemPaths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items.Where(i => i.EndsWith(".lvclass", StringComparison.OrdinalIgnoreCase)))
        {
            targets.Add(item);
            targets.UnionWith(ClassMembers(item));
        }
        return targets.Count == 0 ? [] : [.. items.Where(i =>
            (i.EndsWith(".vi", StringComparison.OrdinalIgnoreCase) || i.EndsWith(".vim", StringComparison.OrdinalIgnoreCase))
            && !targets.Contains(i) && CallerScan.LinksTo(i, targets))];
    }

    private static IEnumerable<string> ClassMembers(string classPath)
    {
        try { return [.. (LvFileAudit.ReadXml(classPath).Members ?? []).Select(Path.GetFullPath)]; }
        catch (Exception e) when (e is IOException or System.Xml.XmlException or InvalidDataException) { return []; }
    }

    private static JsonObject CallerReport(CallerScan.Result scan, IReadOnlyCollection<string>? amongItems = null)
    {
        static JsonArray Array(IEnumerable<string> paths) => new([.. paths.Select(p => (JsonNode)p)]);
        var report = new JsonObject { ["found"] = Array(scan.InProject) };
        if (amongItems is { Count: > 0 }) report["amongItems"] = Array(amongItems);
        if (scan.NotInProject.Count > 0)
        {
            report["notInProject"] = Array(scan.NotInProject);
            report["notInProjectNote"] =
                "These call an item but the project does not list them, so they were not opened or " +
                "saved and keep the OLD link on disk. List them in the project and run again, or " +
                "relink them yourself.";
        }
        if (scan.Protected.Count > 0)
        {
            report["protected"] = Array(scan.Protected);
            report["protectedNote"] =
                "These call an item and lie in vi.lib, instr.lib, user.lib or LVAddons - code of NI " +
                "or a vendor, which this tool never opens or saves.";
        }
        return report;
    }

    /// <summary>
    /// What the library holds now: its item names, their resolved paths, its virtual FOLDERS, and
    /// which folder each item sits in (null for the root).
    /// </summary>
    internal const string RemoveHelperAixmlFileName = "lvai_remove_one_from_library.xml";

    /// <summary>
    /// For each VI to remove, the files under the project's folder whose link records name it - ALSO
    /// those that leave in the same call; VIs nothing else calls are left out. The search is by FILE
    /// NAME (<see cref="InPlaceEditTools.Callers"/>), so a same-named VI elsewhere counts too.
    ///
    /// A CALLER LEAVING WITH ITS CALLEE COUNTED AS NO CALLER until 2026-11-27; measured that day on
    /// a copy of DosingLine (LabVIEW 2026 26.3.1), `Dosing Main.vi` taken out with its three helpers
    /// in one call: in the given order (caller first) every call answered ok and the caller read
    /// eBad afterwards, "Missing subVI Dosing Line.lvlib:Scale Flow.vi" - it kept the qualified
    /// names; with the callees first, the caller was modified in memory and LabVIEW raised the modal
    /// "Save changes before closing?". Neither order is safe, so such a group is refused.
    /// </summary>
    internal static JsonObject CallersBlockingRemoval(IReadOnlyList<string> vis, string projectPath)
    {
        var blocking = new JsonObject();
        foreach (var vi in vis)
        {
            var callers = InPlaceEditTools.Callers(vi, projectPath)
                .Where(c => !string.Equals(c, vi, StringComparison.OrdinalIgnoreCase)).ToList();
            if (callers.Count > 0)
                blocking[vi] = new JsonArray([.. callers.Select(c => (JsonNode)c)]);
        }
        return blocking;
    }

    /// <summary>
    /// The library's PRIVATE items (NI.LibItem.Scope 2) as full paths, at any folder depth.
    /// </summary>
    internal static List<string> PrivateMembers(string library)
    {
        var root = XmlFile.Load(library).Root;
        if (root is null) return [];
        var found = new List<string>();
        foreach (var item in root.Descendants("Item").Where(i => (string?)i.Attribute("Type") != "Folder"))
        {
            var scope = item.Elements("Property")
                .FirstOrDefault(p => (string?)p.Attribute("Name") == "NI.LibItem.Scope")?.Value.Trim();
            if (scope != "2" || (string?)item.Attribute("URL") is not { Length: > 0 } url || url.Contains('<')) continue;
            try { found.Add(Path.GetFullPath(Path.Combine(library, url.Replace('/', '\\')))); }
            catch (ArgumentException) { }
        }
        return found;
    }

    /// <summary>
    /// For each VI to remove, the PRIVATE members of the library it calls that stay behind: outside
    /// the library it may not call them, and it is saved broken. Measured 2026-11-27 (DosingLine copy,
    /// LabVIEW 2026): `Dosing Main.vi` left `Dosing Line.lvlib` with `ok` true and read eBad after,
    /// "This VI cannot access the referenced item in private scope" for its three private subVIs.
    /// </summary>
    internal static JsonObject PrivateCalleesBlockingRemoval(string library, IReadOnlyList<string> vis, string projectPath)
    {
        var leaving = new HashSet<string>(vis, StringComparer.OrdinalIgnoreCase);
        var blocking = new JsonObject();
        foreach (var member in PrivateMembers(library).Where(m => !leaving.Contains(m)))
            foreach (var caller in InPlaceEditTools.Callers(member, projectPath).Where(leaving.Contains))
            {
                if (blocking[caller] is not JsonArray list) blocking[caller] = list = new JsonArray();
                list.Add(member);
            }
        return blocking;
    }

    [McpServerTool(Name = "lvai_remove_from_library", Destructive = true, OpenWorld = true,
        Title = "Take VIs out of a LabVIEW library")]
    [Description("""
        Library: take EXISTING VIs out of a `.lvlib` - the opposite of lvai_add_to_library. DEFAULT:
        the FILE route - each VI (its LIBN dropped, its calls into the library qualified) and the
        .lvlib written with no LabVIEW, a pinned save version kept (`route: "file"`,
        docs/library-creation.md §9). LabVIEW's route where LabVIEW holds the library or a VI
        (`fileRouteSkipped`): each VI disconnected through NI's {LV.VI} DisconnectFromLibrary and
        saved (project OPEN and ACTIVE), then the project CLOSED and the VI's <Item> removed from
        the .lvlib FILE - LabVIEW's own library save keeps listing a disconnected VI. Verified from the
        files: `verify.stillClaimsLibrary` (the VI's own LIBN) and `verify.stillListed` (the
        .lvlib) must be empty. `keepInProject` (default true) lists the VIs at the project's
        target level, or in `projectFolder`; a library folder the call empties is removed
        (`emptyFoldersRemoved`). A VI that another file under the project's folder CALLS is refused
        (`hasCallers`, each caller named with its library under `callerOwners`;
        `callersInThisLibrary` are the user's decision), ALSO when the caller leaves in the same call:
        the disconnect would leave the caller modified and raise a modal save dialog. A VI that
        CALLS a private member staying behind is refused too (`callsPrivateMembers`): it would
        leave broken. A library-private VI becomes public. A CLASS (`.lvclass`, in a call of its own)
        leaves through LabVIEW: dropped from the library, listed at the project's target level, its
        members and every caller the project lists saved with the new name; a caller the project
        does not list is refused (`hasCallers`). docs/library-creation.md §12.
        """)]
    public async Task<string> RemoveFromLibraryAsync(
        [Description("Absolute path to the .lvlib the VIs leave")] string libraryPath,
        [Description("The VIs to take out, ONE ABSOLUTE PATH PER LINE; each must be listed by the library")]
        string viPaths,
        [Description("The .lvproj the library belongs to - opened and made active, then closed")]
        string projectPath,
        [Description("List the removed VIs in the project afterwards (default: true) - at target level, or in projectFolder")]
        bool keepInProject = true,
        [Description("With keepInProject: the project's virtual folder to list them in, created if missing; omit for target level")]
        string? projectFolder = null,
        [Description("Remove a library folder this call left EMPTY (default: true); a folder empty before is kept")]
        bool removeEmptyFolders = true,
        [Description("Internal: where the helper VI is kept. Omit it.")] string? helperViPath = null,
        [Description("Local budget in seconds, per step")] int timeoutSeconds = 300,
        CancellationToken ct = default,
        [Description(RemoveRouteDescription)] string? route = null) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(async () =>
        {
            if (InPlaceEditTools.RepresentationRoute(route, out var badRoute) is not { } fileOnly) return badRoute!;
            var library = Path.GetFullPath(libraryPath);
            if (!File.Exists(library) || !library.EndsWith(".lvlib", StringComparison.OrdinalIgnoreCase))
                return Json.Error("notALibrary", $"No .lvlib at '{library}'. A class's members are not handled here.",
                    new { libraryPath = library });
            if (!File.Exists(projectPath))
                return Json.Error("badArguments", $"No .lvproj at '{projectPath}'.", new { projectPath });
            var vis = (viPaths ?? "").Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (vis.Count == 0)
                return Json.Error("badArguments", "viPaths was empty. Pass one absolute .vi path per line.");
            if (vis.FirstOrDefault(v => !File.Exists(v)) is { } absent)
                return Json.Error("badArguments", $"No file at '{absent}'.", new { absent });
            if (vis.FirstOrDefault(v => Path.GetExtension(v).ToLowerInvariant() is not (".vi" or ".ctl" or ".vim" or ".lvclass")) is { } other)
                return Json.Error("badArguments", $"'{other}' is no VI and no class; only .vi, .ctl, .vim and .lvclass leave a library here.",
                    new { other });
            var classes = vis.Where(v => v.EndsWith(".lvclass", StringComparison.OrdinalIgnoreCase)).ToList();
            if (classes.Count > 0 && classes.Count != vis.Count)
                return Json.Error("badArguments",
                    "Classes leave a library in a call of their own: pass the .lvclass files without VIs, or the VIs without classes.",
                    new { classes });

            Existing existing;
            try { existing = ReadLibrary(library); }
            catch (Exception e) when (e is IOException or System.Xml.XmlException)
            {
                return Json.Error("libraryUnreadable", $"'{library}' could not be read as XML: {e.Message}");
            }
            if (vis.FirstOrDefault(v => !existing.Paths.Contains(v)) is { } notListed)
                return Json.Error("notInLibrary", $"'{library}' does not list '{notListed}'.",
                    new JsonObject
                    {
                        ["notListed"] = notListed,
                        ["itemsInLibrary"] = new JsonArray([.. existing.Names.Select(n => (JsonNode)n)]),
                    });

            if (classes.Count > 0)
                return await RemoveClassesAsync(library, classes, Path.GetFullPath(projectPath), removeEmptyFolders,
                    existing, timeoutSeconds, ct);

            // A VI THAT OTHER FILES OF THE PROJECT CALL IS REFUSED, from the files, before LabVIEW.
            // Measured 2026-11-27 on LabVIEW 2026 (26.3.1): disconnecting `Level Alarm.vi`, which
            // `Tank Fill.lvlib:Tank Main.vi` calls, left that caller modified in memory, and the
            // helper's close raised the modal "Save changes before closing?" - every call waited
            // behind it (601 s) and nothing was removed. A member nothing calls left in 3.6 s. A
            // caller that leaves in the same call counts too (CallersBlockingRemoval).
            if (CallersBlockingRemoval(vis, Path.GetFullPath(projectPath)) is { Count: > 0 } blocking)
            {
                // WHICH LIBRARY EACH CALLER BELONGS TO decides whether "take the caller out too" is
                // acceptable: a caller in the SAME library would leave it as well, which the user did
                // not ask for (2026-11-27, Dosing Main.vi calling Format Flow.vi - the agent read the
                // membership from the .lvlib itself).
                var owners = new JsonObject();
                foreach (var caller in blocking.SelectMany(kv => kv.Value!.AsArray()).Select(c => c!.GetValue<string>())
                             .Distinct(StringComparer.OrdinalIgnoreCase))
                    owners[caller] = new JsonArray([.. ViFile.Owners(caller).Select(o => (JsonNode)o)]);
                var sameLibrary = owners.Where(kv => kv.Value!.AsArray().Any(o =>
                    string.Equals(o!.GetValue<string>(), Path.GetFileName(library), StringComparison.OrdinalIgnoreCase)))
                    .Select(kv => kv.Key).ToList();
                return Json.Error("hasCallers",
                    "Other files under the project's folder call the VI(s) to remove - `callers` names them per VI, " +
                    "`callerOwners` the library or class each caller belongs to. Disconnecting a called VI modifies its " +
                    "callers in memory, and LabVIEW then asks to save them in a modal dialog that stops every call. " +
                    "Nothing was changed - and a caller taken out in the SAME call is refused too (measured: it left broken, or raised the dialog). Remove the calls first" +
                    (sameLibrary.Count > 0
                        ? $" - but {string.Join(", ", sameLibrary.Select(Path.GetFileName))} belong(s) to this same library, " +
                          "so taking them out too changes the library's own API: that is the user's decision, not a fix."
                        : "."),
                    new JsonObject { ["callers"] = blocking, ["callerOwners"] = owners,
                                     ["callersInThisLibrary"] = new JsonArray([.. sameLibrary.Select(c => (JsonNode)c)]) });
            }

            if (PrivateCalleesBlockingRemoval(library, vis, Path.GetFullPath(projectPath)) is { Count: > 0 } privateCallees)
                return Json.Error("callsPrivateMembers",
                    "The VI(s) to remove call PRIVATE members of this library that stay in it - `privateCallees` names " +
                    "them per VI. Outside the library a VI may not call them, so it would leave BROKEN (measured: " +
                    "\"cannot access the referenced item in private scope\"). Nothing was changed. Take those members " +
                    "public first - that changes the library, so it is the user's decision.",
                    new JsonObject { ["privateCallees"] = privateCallees });

            JsonObject? skipped = null;
            if (!InPlaceEditTools.LabViewOnly(route))
            {
                var (answer, why, detail) = await RemoveInFileAsync(library, vis, existing, Path.GetFullPath(projectPath),
                    keepInProject, projectFolder, removeEmptyFolders, timeoutSeconds, ct);
                if (answer is not null) return answer;
                if (fileOnly)
                    return Json.Error("fileRouteRefused",
                        $"The file route does not take this removal ({why}): {detail}. Nothing was written. " +
                        "Omit route to let LabVIEW do it.", new { libraryPath = library, reason = why });
                skipped = new JsonObject { ["reason"] = why, ["detail"] = detail };
            }
            var labview = await RemoveThroughLabViewAsync();
            if (JsonNode.Parse(labview) is not JsonObject routed) return labview;
            routed["route"] = OwnerDescriptionTools.LabViewRoute;
            if (skipped is not null) routed["fileRouteSkipped"] = skipped;
            return Json.Document(routed);

            async Task<string> RemoveThroughLabViewAsync()
            {
            var aixml = StatusTools.ScriptsDirectory() is { } scripts ? Path.Combine(scripts, RemoveHelperAixmlFileName) : null;
            if (aixml is null || !File.Exists(aixml))
                throw new FileNotFoundException($"{RemoveHelperAixmlFileName} was not found beside the exe (scriptsDirectory).");
            var builtVi = await BackendRoute.HelperAsync(aixml,
                helperViPath ?? "lvai_remove_one_from_library.vi", timeoutSeconds, ct);

            var steps = new JsonArray();
            var opened = await new ActionTools().OpenFileAsync(
                viPath: null, projectPath: Path.GetFullPath(projectPath), checkActive: true, timeoutSeconds, ct: ct);
            steps.Add(new JsonObject { ["step"] = "openProject", ["answer"] = Read(opened) });
            if ((Read(opened) as JsonObject)?["projectBecameActive"]?.GetValue<bool>() is false)
                return Json.Error("projectDidNotBecomeActive",
                    "The project did not become active; the helper reaches the VI through Project:Active Project.",
                    new JsonObject { ["steps"] = steps });

            var disconnected = new List<string>();
            var failed = new JsonArray();
            foreach (var vi in vis)
            {
                var answer = await new RunTools().RunViAndReadValuesAsync(
                    builtVi, new JsonObject { ["vi path"] = vi }.ToJsonString(), timeoutSeconds, ct: ct);
                steps.Add(new JsonObject { ["step"] = "disconnect", ["vi"] = vi, ["answer"] = Read(answer) });
                var values = Values(answer);
                var codes = new[] { "open error", "disconnect error", "save error", "error out" }
                    .Select(k => (k, ErrorCode(values, k))).Where(c => c.Item2 is not 0).ToList();
                if (BackendRoute.RunRefusal(answer) is { } refusal || codes.Count > 0)
                    failed.Add(new JsonObject
                    {
                        ["vi"] = vi,
                        ["problem"] = codes.Count > 0
                            ? string.Join(", ", codes.Select(c => $"{c.Item1} {c.Item2?.ToString() ?? "unread"}"))
                            : "the helper did not run - see steps",
                    });
                else
                    disconnected.Add(vi);
            }

            // THE PROJECT CLOSED BEFORE THE FILE EDIT: a .lvlib this tool writes must not be open,
            // or LabVIEW's next save of its copy puts the Item back.
            var closed = await new CloseTools().CloseActiveProjectAsync(
                projectPath: Path.GetFullPath(projectPath), ct: ct);
            steps.Add(new JsonObject { ["step"] = "closeProject", ["answer"] = Read(closed) });

            var removedItems = RemoveLibraryItems(library, disconnected);
            // A FOLDER THIS CALL EMPTIED goes too (removeEmptyFolders); a folder that was empty
            // before is not this call's. No tool removed one until 2026-11-27, and the DosingLine
            // library kept an empty `API` folder after its only VI left.
            var emptiedCandidates = disconnected.Select(v => existing.PlacedIn(Path.GetFileName(v)))
                .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var foldersRemoved = removeEmptyFolders ? RemoveEmptyLibraryFolders(library, emptiedCandidates) : [];

            JsonNode? listed = null;
            if (keepInProject && disconnected.Count > 0)
            {
                var toFolder = projectFolder is { Length: > 0 };
                var added = await new TestTools().AddVisToProjectAsync(
                    Path.GetFullPath(projectPath), string.Join("\n", disconnected), folderName: toFolder ? projectFolder! : "SubVIs",
                    targetLevel: !toFolder, timeoutSeconds: timeoutSeconds, ct: ct);
                listed = Read(added);
                steps.Add(new JsonObject { ["step"] = "listInProject", ["answer"] = listed?.DeepClone() });
            }

            // ASK THE FILES: the VI's own LIBN, and the library's items.
            var libraryName = Path.GetFileName(library);
            var stillClaims = disconnected.Where(v => ViFile.Owners(v).Any(o =>
                string.Equals(o, libraryName, StringComparison.OrdinalIgnoreCase))).ToList();
            var after = ReadLibrary(library);
            var stillListed = disconnected.Where(v => after.Paths.Contains(v)).ToList();
            var ok = failed.Count == 0 && stillClaims.Count == 0 && stillListed.Count == 0;
            return Json.Document(new JsonObject
            {
                ["ok"] = ok,
                ["libraryPath"] = library,
                ["removed"] = new JsonArray([.. disconnected.Except(stillClaims).Except(stillListed).Select(v => (JsonNode)v)]),
                ["failed"] = failed,
                ["itemsRemovedFromLibraryFile"] = new JsonArray([.. removedItems.Select(n => (JsonNode)n)]),
                ["emptyFoldersRemoved"] = new JsonArray([.. foldersRemoved.Select(n => (JsonNode)n)]),
                ["verify"] = new JsonObject
                {
                    ["stillClaimsLibrary"] = new JsonArray([.. stillClaims.Select(v => (JsonNode)v)]),
                    ["stillListed"] = new JsonArray([.. stillListed.Select(v => (JsonNode)v)]),
                    ["source"] = "the VIs' own LIBN and the saved .lvlib, read from disk",
                },
                ["listedInProject"] = keepInProject ? (listed?["ok"]?.DeepClone() ?? JsonValue.Create(false)) : null,
                ["helperGenerated"] = false,
                ["steps"] = steps,
                ["note"] = ok
                    ? "Each VI is loose now. Run lvai_exec_state over its callers: one that named it by its " +
                      "qualified name relinks on load."
                    : "Read failed and verify: a VI the helper could not disconnect was left in the library.",
            });
            }
        }));

    internal const string ClassLeavesHelper = "lvai_class_leaves_library";

    /// <summary>
    /// CLASSES LEAVE A LIBRARY THROUGH LabVIEW (2026-12-15, docs/library-creation.md §12). Measured on
    /// LabVIEW 2026 (26.3): <c>{LV.ProjectItem}</c> Move to My Computer answered error 1, AddItem of
    /// the class while the library still held it 56002, and NI's DisconnectFromLibrary is not on
    /// LVClassLibrary. What works: the class's LVClassLibrary Delete (the library drops it, the
    /// file stays), My Computer AddItem, class and library saved - then every member and every
    /// caller SAVED, because a relink sets no modification bit and a caller left unsaved keeps the
    /// qualified name `Lib.lvlib:Class.lvclass` on disk. The class's ContainingLib properties go,
    /// its qualified name becomes `Class.lvclass`, and its members and callers load executable.
    /// A class's members are many files that change with it, so no file route was written.
    /// </summary>
    private async Task<string> RemoveClassesAsync(string library, List<string> classes, string project,
        bool removeEmptyFolders, Existing existing, int timeoutSeconds, CancellationToken ct)
    {
        static JsonArray Array(IEnumerable<string> paths) => new([.. paths.Select(p => (JsonNode)p)]);
        var members = new List<string>();
        foreach (var c in classes)
        {
            try { members.AddRange((LvFileAudit.ReadXml(c).Members ?? []).Select(Path.GetFullPath).Where(File.Exists)); }
            catch (Exception e) when (e is IOException or System.Xml.XmlException or InvalidDataException)
            {
                return Json.Error("classUnreadable", $"'{c}' could not be read: {e.Message}", new { lvclassPath = c });
            }
        }

        // A MEMBER THAT CALLS A PRIVATE MEMBER STAYING BEHIND would leave broken, as a VI does.
        if (PrivateCalleesBlockingRemoval(library, members, project) is { Count: > 0 } privateCallees)
            return Json.Error("callsPrivateMembers",
                "Members of the class(es) call PRIVATE members of this library that stay in it - `privateCallees` " +
                "names them per member. Outside the library they may not, so the class would leave BROKEN. Nothing " +
                "was changed. Take those members public first - the user's decision.",
                new JsonObject { ["privateCallees"] = privateCallees });

        // CALLERS ARE RELINKED BY LOADING AND SAVING THEM - only those the project lists. One the
        // project does not list would keep the qualified name and load broken (callersLeftBroken
        // on the add route, measured 2026-12-11): refused here before anything changes.
        var scan = OutsideCallers(project, classes);
        if (scan.NotInProject.Count > 0)
            return Json.Error("hasCallers",
                "VIs the project does not list call the class(es) or their members - `callers` names them. They " +
                "would not be opened and saved, and keep the library-qualified name on disk, which loads broken. " +
                "Nothing was changed. List them in the project first (lvai_add_vis_to_project) and call again.",
                new JsonObject { ["callers"] = Array(scan.NotInProject) });

        var helpers = new HousekeepingHelpers();
        var (leaveVi, _, failure) = await helpers.EnsureAsync(ClassLeavesHelper, timeoutSeconds, ct);
        if (failure is not null) return failure;
        var (saveVi, _, saveFailure) = await helpers.EnsureAsync(ClassMembershipTools.SaveHelper, timeoutSeconds, ct);
        if (saveFailure is not null) return saveFailure;

        var steps = new JsonArray();
        var (opened, openFailure) = await helpers.OpenProjectAsync(project, timeoutSeconds, ct);
        steps.Add(new JsonObject { ["step"] = "openProject", ["answer"] = opened?.DeepClone() });
        if (openFailure is not null) return openFailure;
        var toSave = scan.InProject.Concat(members).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (scan.InProject.Count > 0)
            steps.Add(new JsonObject
            {
                ["step"] = "openCallers",
                ["opened"] = await helpers.OpenThroughProjectAsync(scan.InProject, project, timeoutSeconds, ct),
            });

        var left = new List<string>();
        var failed = new JsonArray();
        foreach (var c in classes)
        {
            var (values, helperError) = await helpers.RunAsync(leaveVi!, new()
            {
                ["class path"] = c,
                ["library path"] = library,
                ["class name"] = Path.GetFileName(c),
            }, timeoutSeconds, ct);
            var stages = new[] { "open error", "remove error", "add error", "class save error", "library save error", "error out" };
            var problem = values is null ? "the helper did not answer"
                : HousekeepingHelpers.FirstFailure(values, stages) is { } f ? $"{f.Stage} {f.Code} {f.Source}" : null;
            steps.Add(new JsonObject
            {
                ["step"] = "leaveLibrary", ["class"] = c, ["helperError"] = helperError,
                ["qualifiedName"] = values is null ? null : HousekeepingHelpers.Scalar(values, "qualified name"),
            });
            if (problem is null) left.Add(c);
            else failed.Add(new JsonObject { ["class"] = c, ["problem"] = problem });
        }

        var notSaved = new List<string>();
        if (left.Count > 0 && toSave.Count > 0)
        {
            var (saved, saveError) = await helpers.RunAsync(saveVi!, new()
            {
                ["save listed"] = "true",
                ["save paths"] = DqmhFrameTools.StringArrayXml("save paths", toSave),
            }, timeoutSeconds, ct);
            var lines = saved is null ? [] : ClassMembershipTools.ParseLines(HousekeepingHelpers.Strings(saved, "lines"));
            var savedPaths = lines.Where(l => l.Saved && l.Code == 0).Select(l => l.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            notSaved = [.. toSave.Where(p => !savedPaths.Contains(p))];
            steps.Add(new JsonObject { ["step"] = "saveMembersAndCallers", ["notSaved"] = Array(notSaved), ["helperError"] = saveError });
        }
        var closed = await new CloseTools().CloseActiveProjectAsync(projectPath: project, ct: ct);
        steps.Add(new JsonObject { ["step"] = "closeProject", ["answer"] = Read(closed) });

        // ONLY AFTER THE CLOSE: an emptied library folder goes by a text edit of the .lvlib.
        var emptied = left.Select(c => existing.PlacedIn(Path.GetFileName(c))).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var foldersRemoved = removeEmptyFolders ? RemoveEmptyLibraryFolders(library, emptied) : [];

        var after = ReadLibrary(library);
        var stillListed = left.Where(after.Paths.Contains).ToList();
        var stillClaims = left.Where(c => File.ReadAllText(c).Contains("Name=\"NI.Lib.ContainingLib\"", StringComparison.Ordinal)).ToList();
        var projectLists = left.Where(c => ProjectLists(project, c)).ToList();
        var ok = failed.Count == 0 && stillListed.Count == 0 && stillClaims.Count == 0 && notSaved.Count == 0
                 && projectLists.Count == left.Count;
        return Json.Document(new JsonObject
        {
            ["ok"] = ok,
            ["route"] = OwnerDescriptionTools.LabViewRoute,
            ["libraryPath"] = library,
            ["removed"] = Array(left.Except(stillListed).Except(stillClaims)),
            ["failed"] = failed,
            ["membersAndCallersSaved"] = Array(toSave.Except(notSaved)),
            ["notSaved"] = Array(notSaved),
            ["callersRelinked"] = Array(scan.InProject.Except(notSaved)),
            ["protectedCallers"] = scan.Protected.Count > 0 ? Array(scan.Protected) : null,
            ["emptyFoldersRemoved"] = Array(foldersRemoved),
            ["verify"] = new JsonObject
            {
                ["stillListed"] = Array(stillListed),
                ["stillClaimsLibrary"] = Array(stillClaims),
                ["listedByProject"] = Array(projectLists),
                ["source"] = "the saved .lvlib, the .lvclass files and the .lvproj, read from disk",
            },
            ["steps"] = steps,
            ["note"] = ok
                ? "Each class is loose now and listed at the project's target level; its members and callers were " +
                  "saved with the new name. Read them with lvai_exec_state."
                : "Read failed, notSaved and verify. A caller or member left unsaved keeps the library-qualified name on disk.",
        });
    }

    /// <summary>Whether the project lists the file anywhere.</summary>
    private static bool ProjectLists(string project, string file)
    {
        try
        {
            // A project URL is relative to the .lvproj FILE treated as a folder (`../Valve/V.lvclass`).
            return XmlFile.Load(project).Descendants("Item").Any(i => (string?)i.Attribute("URL") is { Length: > 0 } url
                && !url.Contains('<')
                && string.Equals(Path.GetFullPath(Path.Combine(project, url.Replace('/', '\\'))), Path.GetFullPath(file),
                    StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException or ArgumentException) { return false; }
    }

    internal const string RemoveRouteDescription = """
        Omit it: the FILE route - each VI and the library written with no LabVIEW (a pinned save
        version kept); LabVIEW's route where LabVIEW holds the library or a VI, and the answer says
        why (`fileRouteSkipped`). "file": that route only, refused where it does not fit. "labview":
        NI's DisconnectFromLibrary and a save
        """;

    /// <summary>
    /// THE FILE ROUTE (2026-12-06, docs/library-creation.md §9): what LabVIEW's DisconnectFromLibrary
    /// and save write into a leaving VI - its LIBN and VILB gone, its links to the members that STAY
    /// qualified with the library (their library path left ZeroFill, as LabVIEW left it), a leaving
    /// .ctl's own typedef label without the library - then the .lvlib text edit both routes share.
    /// Callers are refused before this (hasCallers), so no other file changes.
    /// </summary>
    private async Task<(string? Answer, string? Kind, string? Detail)> RemoveInFileAsync(
        string library, List<string> vis, Existing existing, string project, bool keepInProject,
        string? projectFolder, bool removeEmptyFolders, int timeoutSeconds, CancellationToken ct)
    {
        if (PyLabview.Locate() is not { } bundle) return (null, "notProvisioned", PyLabview.NotProvisionedMessage());
        if (StatusTools.ScriptsDirectory() is not { } scripts) return (null, "noScriptsDirectory", "the scripts folder is missing");
        var owner = OwnerFile.Read(library);
        var guard = await new OwnerMemoryGuard().CheckAsync(owner, timeoutSeconds, ct);
        if (guard.Held) return (null, "ownerInMemory", guard.Reason);
        var memory = await new StaleInMemoryGuard().ReadingAsync(Math.Min(timeoutSeconds, 60), ct);
        if (vis.FirstOrDefault(memory.Held.ContainsKey) is { } held)
            return (null, "viInMemory", $"LabVIEW holds '{held}' in memory ({memory.Held[held].Context} instance)");

        var leaving = vis.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var staying = existing.Paths.Where(p => !leaving.Contains(p)).ToList();
        var libraryName = Path.GetFileName(library);
        var work = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "remove-from-library", Guid.NewGuid().ToString("N")[..12]);
        var py = new PyLabviewTools();
        var composed = new List<(string Path, string Rebuilt, JsonNode? Answer)>();
        try
        {
            for (var i = 0; i < vis.Count; i++)
            {
                var (rebuilt, answer, kind, detail) = await OwnerMembershipFileRoute.ComposeAsync(py, bundle, scripts, vis[i],
                    new JsonObject
                    {
                        ["owner"] = libraryName,
                        ["ownerChain"] = OwnerMembershipFileRoute.Names(OwnerMembershipFileRoute.OwnerChain(library)),
                        ["ownerPath"] = library,
                        ["items"] = OwnerMembershipFileRoute.Names(staying),
                        ["insideOwner"] = false,
                        ["addLibn"] = false,
                        ["removeLibn"] = true,
                        ["libraryPath"] = false,
                    }, Path.Combine(work, i.ToString(System.Globalization.CultureInfo.InvariantCulture)), timeoutSeconds, ct);
                if (rebuilt is null) return (null, kind, detail);
                composed.Add((vis[i], rebuilt, answer));
            }

            var backupFolder = InPlaceEditTools.BackupFolder();
            var originals = new List<(string Path, byte[] Bytes)>
            {
                (library, await File.ReadAllBytesAsync(library, ct)),
                (project, await File.ReadAllBytesAsync(project, ct)),
            };
            foreach (var vi in vis) originals.Add((vi, await File.ReadAllBytesAsync(vi, ct)));
            for (var i = 0; i < originals.Count; i++)
                InPlaceEditTools.Backup(originals[i].Path, backupFolder, $"{i}-{Path.GetFileName(originals[i].Path)}");

            foreach (var (vi, rebuilt, _) in composed) File.Copy(rebuilt, vi, overwrite: true);
            var removedItems = RemoveLibraryItems(library, vis);
            var emptiedCandidates = vis.Select(v => existing.PlacedIn(Path.GetFileName(v)))
                .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var foldersRemoved = removeEmptyFolders ? RemoveEmptyLibraryFolders(library, emptiedCandidates) : [];

            var stillClaims = vis.Where(v => ViFile.Owners(v).Any(o =>
                string.Equals(o, libraryName, StringComparison.OrdinalIgnoreCase))).ToList();
            var after = ReadLibrary(library);
            var stillListed = vis.Where(v => after.Paths.Contains(v)).ToList();
            var lost = staying.Where(p => !after.Paths.Contains(p)).ToList();
            var verified = stillClaims.Count == 0 && stillListed.Count == 0 && lost.Count == 0;
            if (!verified)
                foreach (var (path, bytes) in originals) await File.WriteAllBytesAsync(path, bytes, ct);

            JsonNode? listed = null;
            if (verified && keepInProject)
            {
                var toFolder = projectFolder is { Length: > 0 };
                listed = Read(await new TestTools().AddVisToProjectAsync(
                    project, string.Join("\n", vis), folderName: toFolder ? projectFolder! : "SubVIs",
                    targetLevel: !toFolder, timeoutSeconds: timeoutSeconds, ct: ct));
            }

            static JsonArray Paths(IEnumerable<string> paths) => new([.. paths.Select(p => (JsonNode)p)]);
            return (Json.Document(new JsonObject
            {
                ["ok"] = verified && (!keepInProject || listed?["ok"]?.GetValue<bool>() is true),
                ["route"] = OwnerDescriptionTools.FileRoute,
                ["libraryPath"] = library,
                ["removed"] = Paths(verified ? vis : []),
                ["failed"] = new JsonArray(),
                ["itemsRemovedFromLibraryFile"] = Paths(verified ? removedItems : []),
                ["emptyFoldersRemoved"] = Paths(verified ? foldersRemoved : []),
                ["linksQualified"] = new JsonObject([.. composed.Select(c =>
                    new KeyValuePair<string, JsonNode?>(Path.GetFileName(c.Path), c.Answer?["links"]?.DeepClone()))]),
                ["verify"] = new JsonObject
                {
                    ["stillClaimsLibrary"] = Paths(stillClaims),
                    ["stillListed"] = Paths(stillListed),
                    ["membersLost"] = Paths(lost),
                    ["source"] = "the VIs' own LIBN and the written .lvlib, read from disk",
                },
                ["listedInProject"] = keepInProject ? (listed?["ok"]?.DeepClone() ?? JsonValue.Create(false)) : null,
                ["backupFolder"] = backupFolder,
                ["memoryCheck"] = guard.Check,
                ["note"] = verified
                    ? "Written into the files with no LabVIEW: each VI's LIBN is gone, its calls into the library " +
                      "now name the members qualified, and the .lvlib no longer lists it. A pinned save version " +
                      "stays as it was. A library-private VI is public now, being in no library."
                    : "The written files did not read back as asked (verify); every file was put back.",
            }), null, null);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Removes the <c>&lt;Item Type="VI"&gt;</c> entries whose URL resolves to one of
    /// <paramref name="vis"/> from the .lvlib, at any folder depth, self-closing or carrying
    /// properties (a private item's NI.LibItem.Scope), keeping LabVIEW's own formatting. Returns the
    /// item names removed. A URL resolves against the .lvlib treated as a directory.
    /// </summary>
    internal static List<string> RemoveLibraryItems(string library, IReadOnlyCollection<string> vis)
    {
        var removed = new List<string>();
        if (vis.Count == 0) return removed;
        var (text, style) = LvTextFile.Read(library);
        var root = XDocument.Parse(text).Root!;
        foreach (var item in root.Descendants("Item").Where(i => (string?)i.Attribute("Type") == "VI").ToList())
        {
            var url = (string?)item.Attribute("URL");
            var name = (string?)item.Attribute("Name");
            if (url is null || name is null || url.Contains('<')) continue;
            string resolved;
            try { resolved = Path.GetFullPath(Path.Combine(library, url.Replace('/', '\\'))); }
            catch (ArgumentException) { continue; }
            if (!vis.Contains(resolved, StringComparer.OrdinalIgnoreCase)) continue;
            var head = $"<Item Name=\"{System.Security.SecurityElement.Escape(name)}\" Type=\"VI\" URL=\"{System.Security.SecurityElement.Escape(url)}\"";
            var pattern = "\\r?\\n[ \\t]*" + Regex.Escape(head) + "(?:\\s*/>|>.*?</Item>)";
            var before = text;
            text = Regex.Replace(text, pattern, "", RegexOptions.Singleline);
            if (text != before) removed.Add(name);
        }
        if (removed.Count > 0) LvTextFile.Write(library, text, style);
        return removed;
    }

    /// <summary>
    /// Removes the library's virtual folders among <paramref name="candidates"/> that hold no item
    /// any more - written empty (<c>&lt;Item Name="X" Type="Folder"/&gt;</c>) or open and closed with
    /// only white space between - keeping LabVIEW's formatting. Only top-level-of-file text is
    /// touched; the project must be closed (we write the .lvlib). Returns the folder names removed.
    /// </summary>
    internal static List<string> RemoveEmptyLibraryFolders(string library, IReadOnlyCollection<string> candidates)
    {
        var removed = new List<string>();
        if (candidates.Count == 0) return removed;
        var (text, style) = LvTextFile.Read(library);
        foreach (var name in candidates)
        {
            var head = $"<Item Name=\"{System.Security.SecurityElement.Escape(name)}\" Type=\"Folder\"";
            var pattern = "\\r?\\n[ \\t]*" + Regex.Escape(head) + "(?:\\s*/>|>\\s*</Item>)";
            var before = text;
            text = Regex.Replace(text, pattern, "");
            if (text != before) removed.Add(name);
        }
        if (removed.Count > 0) LvTextFile.Write(library, text, style);
        return removed;
    }

    private sealed record Existing(
        IReadOnlyList<string> Names,
        IReadOnlySet<string> Paths,
        IReadOnlyList<string> Folders,
        IReadOnlyDictionary<string, string?> ParentOf)
    {
        public bool Holds(Item item) =>
            Names.Any(n => string.Equals(n, item.Name, StringComparison.OrdinalIgnoreCase))
            || Paths.Contains(System.IO.Path.GetFullPath(item.Path));

        public bool HasFolder(string name) =>
            Folders.Any(f => string.Equals(f, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>The folder an item is in, or null for the library root.</summary>
        public string? PlacedIn(string name) => ParentOf.GetValueOrDefault(name);
    }

    /// <summary>
    /// The controls one helper run is given. A `folder` is OMITTED rather than sent empty, and
    /// that distinction is the whole library-ROOT path.
    ///
    /// The runner pairs control names with values BY POSITION and refuses an empty value outright
    /// (`Input 'folder' has an empty value`), so sending `""` for "no folder" made the DEFAULT
    /// case fail before LabVIEW ran. Measured 2026-09-17 on the call that would have put
    /// `Append To Log.vi` into `Lampe.lvlib`: nothing was written, three green `AddItem` steps had
    /// gone through the folder path in the same session, and only `verify.missing` disagreed.
    /// The helper's own control defaults to `""`, whose `Search 1D Array` answers -1 - which is
    /// the root fallback the helper was written around.
    ///
    /// It is its own function so THAT can be tested without LabVIEW: every other guard here runs
    /// before the connection, and this one does not.
    /// </summary>
    /// <summary>NI's LibraryItemScopeEnum for `scope`: 0 leaves it, 1 public, 2 private; null for
    /// anything else.</summary>
    internal static int? ScopeCode(string? scope) => scope?.Trim().ToLowerInvariant() switch
    {
        null or "" => 0,
        "public" => 1,
        "private" => 2,
        _ => null,
    };

    /// <summary>The NI.LibItem.Scope an item carries in the saved .lvlib; null when it has none.</summary>
    internal static int? ReadItemScope(string library, string itemName)
    {
        var item = XmlFile.Load(library).Descendants("Item")
            .FirstOrDefault(e => string.Equals((string?)e.Attribute("Name"), itemName, StringComparison.OrdinalIgnoreCase));
        var value = item?.Elements("Property")
            .FirstOrDefault(p => (string?)p.Attribute("Name") == "NI.LibItem.Scope")?.Value;
        return int.TryParse(value, out var n) ? n : null;
    }

    internal static JsonObject HelperInputs(
        string library, string itemName, string itemPath, string? itemType, string? folder, int scopeCode = 0)
    {
        var inputs = new JsonObject
        {
            ["library path"] = library,
            ["item name"] = itemName,
            ["item path"] = itemPath,
            ["item type"] = itemType,
        };
        if (folder is { Length: > 0 }) inputs["folder"] = folder;
        if (scopeCode != 0) inputs["item scope"] = scopeCode.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return inputs;
    }

    private static List<Item> ParseItems(string json)
    {
        if (JsonNode.Parse(json) is not JsonArray array)
            throw new ArgumentException("itemsJson must be a JSON array of items.");

        var items = new List<Item>();
        for (var i = 0; i < array.Count; i++)
        {
            if (array[i] is not JsonObject o)
                throw new ArgumentException($"itemsJson[{i}] is not a JSON object.");

            TestTools.RejectUnknownCaseKeys(o, i, ItemKeys, arrayName: "itemsJson");

            if (o["path"]?.GetValue<string>() is not { Length: > 0 } path)
                throw new ArgumentException($"itemsJson[{i}] has no \"path\".");

            var full = Path.GetFullPath(path);
            var name = o["name"]?.GetValue<string>() is { Length: > 0 } n
                ? n : Path.GetFileName(full);
            var type = o["type"]?.GetValue<string>() is { Length: > 0 } t ? t : TypeFor(full);
            items.Add(new Item(full, name, type));
        }

        return items;
    }

    /// <summary>
    /// The library item type for a file, for the extensions that were MEASURED. Anything else
    /// answers null and is refused by name, rather than guessed at. A .ctl (a typedef) is Type="VI"
    /// in a .lvlib, as LabVIEW writes it: measured 2026-11-30, Mode.ctl and Sample.ctl added to
    /// Shared.lvlib of the week test through AddItem with type VI, the library saved and the
    /// typedef bound as Shared.lvlib:Mode.ctl inside Sample.ctl. lvai_create_library refused a .ctl
    /// in itemsJson as typeNotDerivable until that day.
    /// </summary>
    internal static string? TypeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".lvclass" => "LVClass",
        ".vi" or ".ctl" => "VI",
        _ => null,
    };

    /// <summary>
    /// Reads a <c>.lvlib</c>'s items, descending into its virtual folders. A URL is relative to the
    /// <c>.lvlib</c> ITSELF TREATED AS A DIRECTORY - the same convention a <c>.lvclass</c> parent
    /// link uses - so a sibling folder reads <c>../Thing/Thing.lvclass</c>. A LabVIEW SYMBOLIC url
    /// (<c>/&lt;vilib&gt;/…</c>) is kept out of the path set rather than resolved wrongly.
    /// </summary>
    private static Existing ReadLibrary(string libraryPath)
    {
        var root = XmlFile.Load(libraryPath).Root
            ?? throw new System.Xml.XmlException($"'{libraryPath}' has no root element.");

        var names = new List<string>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = new List<string>();
        var parentOf = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        // DESCENDED RATHER THAN FLATTENED, because which folder an item sits in is the whole
        // question this tool grew a `folder` parameter for - and NI's own AddItem falls back to
        // the root in silence, so the answer has to be able to say where the item really landed.
        void Walk(XElement element, string? folder)
        {
            foreach (var item in element.Elements("Item"))
            {
                var name = item.Attribute("Name")?.Value;

                if (item.Attribute("Type")?.Value is "Folder")
                {
                    if (name is { Length: > 0 }) folders.Add(name);
                    Walk(item, name);
                    continue;
                }

                if (name is { Length: > 0 }) { names.Add(name); parentOf[name] = folder; }
                if (item.Attribute("URL")?.Value is not { Length: > 0 } url) continue;
                if (url.Contains('<')) continue;

                try { paths.Add(Path.GetFullPath(Path.Combine(libraryPath, url.Replace('/', '\\')))); }
                catch (ArgumentException) { }
            }
        }

        Walk(root, null);
        return new Existing(names, paths, folders, parentOf);
    }

    private static JsonNode? Read(string answer)
    {
        try { return JsonNode.Parse(answer); }
        catch (JsonException) { return JsonValue.Create(answer); }
    }

    private static JsonObject? Values(string answer) =>
        (Read(answer) as JsonObject)?["values"] as JsonObject;

    /// <summary>
    /// An error cluster's code, in either shape a run answers: LabVIEW's flattened `xml` (what the
    /// internal runs here get, nativeValues false) or `value: {status, code, source}` with no XML
    /// (a nativeValues answer, as lvai_run_vi_and_read_values gives a caller).
    /// </summary>
    internal static int? ErrorCode(JsonObject? values, string indicator = "error out")
    {
        var cluster = values?[indicator] as JsonObject;
        if (cluster?["value"] is JsonObject parsed && parsed["code"] is JsonValue c && c.TryGetValue<int>(out var direct))
            return direct;
        if (cluster?["xml"]?.GetValue<string>() is not { } xml)
            return null;
        var match = Regex.Match(xml, "<Name>code</Name>\\s*<Val>(-?\\d+)</Val>");
        return match.Success && int.TryParse(match.Groups[1].Value, out var code) ? code : null;
    }

    private static string? ErrorSource(JsonObject? values, string indicator = "error out")
    {
        var cluster = values?[indicator] as JsonObject;
        if (cluster?["value"] is JsonObject parsed && parsed["source"]?.GetValue<string>() is { } direct)
            return direct.Length > 0 ? direct : null;
        if (cluster?["xml"]?.GetValue<string>() is not { } xml)
            return null;
        var match = Regex.Match(xml, "<Name>source</Name>\\s*<Val>(.*?)</Val>", RegexOptions.Singleline);
        return match.Success && match.Groups[1].Value.Length > 0 ? match.Groups[1].Value : null;
    }
}
