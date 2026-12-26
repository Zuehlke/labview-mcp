// ============================================================================================
// FolderTools.cs - lvai_move_to_folder: move members of a .lvclass or .lvlib into one of its
// virtual folders (creating it when asked), through VI Server, verified from the saved owner file.
// ============================================================================================
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// VIRTUAL FOLDERS OF A CLASS OR LIBRARY. A virtual folder exists only in the owner's XML: moving
/// a member into one moves no file, changes no qualified name and relinks nothing, which is why
/// the user called it routine on 2026-10-12 ("can be done at will").
///
/// MEASURED BY A FIELD RUN (2026-10-11/12, every member of 15 classes, project open and active):
/// <c>{LV.Library}</c> <c>AddItem</c> with Type <c>Folder</c> creates the folder,
/// <c>Get All Descendents</c> finds the members, <c>{LV.ProjectItem}</c> <c>Move</c> with the
/// folder as <c>New Parent</c> moves one, and <c>{LV.LVClassLibrary}</c> <c>Save</c> writes the
/// class. The port adds two guards that are NOT yet measured: nothing is moved unless LabVIEW
/// found every requested item, and an owner with unsaved changes is left alone. The .lvlib twin
/// is unmeasured as a whole.
///
/// WHAT IS REFUSED BEFORE LABVIEW, from the file: a name that is not a member (the members are
/// listed), the private data control, a property definition, an accessor INSIDE a property
/// definition (moving it out would take it out of the property definition - not measured, so not
/// offered), a folder, and a bare folder name two folders share. A folder PATH such as
/// <c>Public API/Requests</c> is resolved from the owner's root (<see cref="OwnerFolderSpec"/>,
/// since 2026-12-15; refused until then): the file route walks and creates it, the helper - which
/// finds a folder by NAME with Get All Descendents - takes it only when its name is unique.
/// </summary>
[McpServerToolType]
internal sealed class FolderTools
{
    internal const string ClassHelper = "lvai_move_to_folder_class";
    internal const string LibraryHelper = "lvai_move_to_folder_library";

    /// <summary>Item types the helper can find by Get All Descendents - one per call.</summary>
    private static readonly string[] MovableTypes = ["VI", "LVClass"];

    [McpServerTool(Name = "lvai_move_to_folder", Destructive = true, OpenWorld = true,
        Title = "Move class or library members into a virtual folder")]
    [Description("""
        Class: move members of ONE .lvclass or plain .lvlib into a virtual folder of that owner,
        creating the folder if missing (createFolder). `folder` is a bare NAME, unique in the owner,
        or a PATH from its root ("Public API/Requests"; missing levels created). Only the owner file
        changes - no file moves, no rename, no relink.
        PRECONDITION: a project OPEN and ACTIVE (pass projectPath; else `noActiveProject`).
        REFUSED from the owner file before LabVIEW: a non-member (`members` lists them), the private
        data control, a Property Definition or an accessor inside one, a folder, mixed item types
        in one call (VI, or LVClass in a library), a bare name two folders share (`folderAmbiguous`
        lists the paths), and a missing folder with createFolder=false. An item already there is
        skipped (`alreadyThere`).
        ALL OR NOTHING: an item LabVIEW does not list, or unsaved changes in the owner, moves
        nothing (`itemsNotFoundByLabview` / `ownerHasUnsavedChanges`). Verified from the saved file:
        each item under the folder, no member lost, `otherFilesChanged` empty.
        ROUTE: by default the FILE is written with no LabVIEW (no project needed, a pinned save
        version kept; members and a new folder placed in name order as LabVIEW's save does) - unless
        LabVIEW holds the owner (a member VI in memory, or the active project lists it), then VI
        Server as above, which takes a path only when it names an existing folder whose name is
        unique (`folderPathNeedsFileRoute`). `route` answers which; "file" or "labview" forces one.
        """)]
    public async Task<string> MoveToFolderAsync(
        [Description("Absolute path to the .lvclass or .lvlib")] string ownerPath,
        [Description("Virtual folder: a name unique in the owner (\"Accessors\") or a path from its root (\"Public API/Requests\")")]
        string folder,
        [Description("""
            JSON array of member names, e.g. ["Read Name.vi","Set Name.vi"]; exact match first,
            then ignoring case.
            """)]
        string itemNames,
        [Description("Create the folder at the owner's root when it is not there")]
        bool createFolder = true,
        [Description("The .lvproj to open (and make active) first; it is not edited")]
        string? projectPath = null,
        [Description(HousekeepingHelpers.CheckUnsavedDescription)] bool checkUnsaved = true,
        [Description("Local budget in seconds")] int timeoutSeconds = 120,
        CancellationToken ct = default,
        [Description("""
            Omit for the default: the file, or VI Server when LabVIEW holds the owner. "file" writes
            the file and refuses a held owner (ownerInMemory); "labview" always goes through VI Server.
            """)]
        string? route = null) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(async () =>
        {
            if (route is { Length: > 0 } && route != OwnerDescriptionTools.FileRoute && route != OwnerDescriptionTools.LabViewRoute)
                return Json.Error("badArguments", $"route '{route}' is not known: \"file\" or \"labview\" (omit for the default).");
            var plan = Plan(ownerPath, folder, itemNames, createFolder);
            if (plan.Refusal is not null) return plan.Refusal;
            var owner = plan.Owner!;

            if (plan.ToMove.Count == 0)
                return Json.Document(new JsonObject
                {
                    ["ok"] = true,
                    ["ownerPath"] = owner.Path,
                    ["folder"] = plan.Folder,
                    ["moved"] = new JsonArray(),
                    ["alreadyThere"] = Names(plan.AlreadyThere),
                    ["note"] = "Every item is already in that folder, so nothing was sent to LabVIEW.",
                });

            if (route != OwnerDescriptionTools.LabViewRoute)
            {
                var guard = await new OwnerMemoryGuard().CheckAsync(owner, timeoutSeconds, ct);
                if (!guard.Held) return WriteFile(owner, plan, guard.Check);
                if (route == OwnerDescriptionTools.FileRoute)
                    return Json.Error("ownerInMemory",
                        guard.Reason + " Its next save would write the old folders back, so nothing was " +
                        "moved. Close the project, or omit route to go through VI Server.",
                        new { ownerPath = owner.Path });
            }

            // NI's helper finds a folder by NAME and creates a missing one in the root: a path goes
            // through it only when it names an existing folder whose name is unique in the owner
            var helperFolder = OwnerFolderSpec.IsPath(plan.Folder!)
                ? OwnerFolderSpec.HelperName(owner, plan.Folder!) : plan.Folder!;
            if (helperFolder is null)
                return Json.Error("folderPathNeedsFileRoute",
                    $"'{plan.Folder}' is a folder path that LabVIEW's route cannot honour: its helper finds a " +
                    "folder by NAME and creates a missing one in the owner's root, and this path " +
                    (plan.FolderExists ? "ends in a name another folder shares" : "does not exist yet") +
                    ". Nothing was moved. The file route takes it: close the project (LabVIEW must not " +
                    "hold the owner) and call again without route=\"labview\".",
                    new { ownerPath = owner.Path, folder = plan.Folder });

            var helpers = new HousekeepingHelpers();
            var steps = new JsonArray();
            var (helperVi, generated, failure) = await helpers.EnsureAsync(
                owner.IsClass ? ClassHelper : LibraryHelper, timeoutSeconds, ct);
            if (failure is not null) return failure;

            if (projectPath is { Length: > 0 })
            {
                var (opened, openFailure) = await helpers.OpenProjectAsync(projectPath, timeoutSeconds, ct);
                steps.Add(new JsonObject { ["step"] = "openProject", ["answer"] = opened?.DeepClone() });
                if (openFailure is not null) return openFailure;
            }

            var directory = Path.GetDirectoryName(owner.Path)!;
            var before = FileStamps.Take([directory]);
            var (values, helperError) = await helpers.RunAsync(helperVi!, new()
            {
                ["owner path"] = owner.Path,
                ["folder"] = helperFolder,
                ["item names"] = DqmhFrameTools.StringArrayXml("item names", plan.ToMove),
                ["item type"] = plan.ItemType!,
                ["check unsaved"] = checkUnsaved ? "true" : "false",
            }, timeoutSeconds, ct);
            var after = FileStamps.Take([directory]);

            var answer = Classify(owner, plan, values, helperError, before, after, helperVi!, generated, steps,
                                  OwnerMemoryGuard.AgentsAtWork);
            answer = await new OwnerMemoryGuard().WithoutProjectAsync(answer, owner, route, projectPath,
                check => WriteFile(owner, plan, check), timeoutSeconds, ct);
            if (JsonNode.Parse(answer)?["route"] is not null) return answer;   // written into the file after all
            return OwnerDescriptionTools.WithRoute(answer, OwnerDescriptionTools.LabViewRoute, route is null ? "ownerInMemory" : null);
        }));

    /// <summary>
    /// THE FILE ROUTE (2026-12-05): the moves written into the owner file as LabVIEW's save lays
    /// them out (<see cref="OwnerXmlEdit"/>: name order, a new folder in the root, an emptied
    /// folder self-closed), verified from the file re-read; on a mismatch the old bytes go back.
    /// </summary>
    internal static string WriteFile(OwnerFile owner, MovePlan plan, string memoryCheck)
    {
        var path = owner.Path;
        byte[] original;
        try
        {
            original = File.ReadAllBytes(path);
            var text = OwnerXmlEdit.Load(path);
            var edited = text with { Content = OwnerXmlEdit.MoveToFolder(text.Content, plan.Folder!, plan.ToMove) };
            System.Xml.Linq.XDocument.Parse(edited.Content);
            File.WriteAllBytes(path, OwnerXmlEdit.Bytes(edited));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException
                                     or System.Xml.XmlException)
        {
            return Json.Error("writeFailed", $"The folders could not be written into the file: {e.Message}",
                              new { ownerPath = path, route = OwnerDescriptionTools.FileRoute });
        }

        var saved = OwnerFile.Read(path);
        var placed = new JsonObject();
        var notPlaced = new List<string>();
        foreach (var name in plan.ToMove)
        {
            var item = saved.Item(name);
            placed[name] = item is null ? null : item.Folders.Count == 0 ? "(root)" : string.Join("/", item.Folders);
            if (item is null || !OwnerFolderSpec.Holds(item, plan.Folder!))
                notPlaced.Add(name);
        }
        var lost = owner.Items.Select(i => i.Name).Where(n => saved.Item(n) is null).ToList();
        var verified = notPlaced.Count == 0 && lost.Count == 0 && OwnerFolderSpec.Matches(saved, plan.Folder!).Count == 1;
        if (!verified) File.WriteAllBytes(path, original);
        return Json.Document(new JsonObject
        {
            ["ok"] = verified,
            ["verified"] = verified,
            ["route"] = OwnerDescriptionTools.FileRoute,
            ["ownerPath"] = path,
            ["folder"] = plan.Folder,
            ["folderCreated"] = !plan.FolderExists,
            ["moved"] = Names(plan.ToMove),
            ["alreadyThere"] = Names(plan.AlreadyThere),
            ["placedIn"] = placed,
            ["notInFolder"] = Names(notPlaced),
            ["membersLost"] = Names(lost),
            ["filesChanged"] = Names(verified ? [path] : []),
            ["memoryCheck"] = memoryCheck,
            ["note"] = verified
                ? "Written into the file with no LabVIEW and verified from it: every item sits in the " +
                  "folder and no member was lost; a pinned save version stays as it was."
                : "The written file did not show every item in the folder, or lost a member; the old " +
                  "file was put back.",
        });
    }

    /// <summary>What a call will do, settled from the owner file alone - or why it will not.</summary>
    internal sealed record MovePlan(string? Refusal, OwnerFile? Owner, string? Folder, bool FolderExists,
                                    string? ItemType, IReadOnlyList<string> ToMove,
                                    IReadOnlyList<string> AlreadyThere);

    private static MovePlan Refuse(string answer) => new(answer, null, null, false, null, [], []);

    /// <summary>
    /// Every refusal that needs no LabVIEW, and the names exactly as the owner spells them. Its own
    /// function so the tests can drive it against real NI class files with no connection.
    /// </summary>
    internal static MovePlan Plan(string ownerPath, string folder, string itemNames, bool createFolder)
    {
        if (string.IsNullOrWhiteSpace(ownerPath))
            return Refuse(Json.Error("badArguments", "ownerPath is empty."));
        var path = Path.GetFullPath(ownerPath);
        if (!path.EndsWith(".lvclass", StringComparison.OrdinalIgnoreCase)
            && !path.EndsWith(".lvlib", StringComparison.OrdinalIgnoreCase))
            return Refuse(Json.Error("notAClassOrLibrary", $"'{path}' is neither a .lvclass nor a .lvlib.",
                new { ownerPath = path }));
        if (!File.Exists(path))
            return Refuse(Json.Error("ownerMissing", $"No file at '{path}'.", new { ownerPath = path }));

        if (string.IsNullOrWhiteSpace(folder))
            return Refuse(Json.Error("badArguments",
                "folder is empty. Moving a member back to the owner's ROOT is not supported by this " +
                "call - name a folder."));
        if (OwnerFolderSpec.Segments(folder) is null)
            return Refuse(Json.Error("badArguments",
                "folder carries a line break, leading/trailing blanks or an empty path segment.", new { folder }));

        List<string> wanted;
        try { wanted = ParseNames(itemNames); }
        catch (Exception e) when (e is ArgumentException or JsonException)
        {
            return Refuse(Json.Error("badArguments", e.Message, new { itemNames }));
        }

        OwnerFile owner;
        try { owner = OwnerFile.Read(path); }
        catch (Exception e) when (e is IOException or System.Xml.XmlException)
        {
            return Refuse(Json.Error("ownerUnreadable", $"'{path}' could not be read as XML: {e.Message}",
                new { ownerPath = path }));
        }

        var named = OwnerFolderSpec.Matches(owner, folder);
        if (named.Count > 1)
            return Refuse(FolderAmbiguous(path, folder, named, Paths(owner)));
        if (named.Count == 0 && !createFolder)
            return Refuse(Json.Error("folderNotInOwner",
                $"'{Path.GetFileName(path)}' has no folder '{folder}', and createFolder is false.",
                new { ownerPath = path, folder, folders = Paths(owner) }));
        // the spelling the owner uses for an existing folder; a new one as asked, a path normalised
        var folderName = named.Count == 1
            ? (OwnerFolderSpec.IsPath(folder) ? OwnerFolderSpec.Canonical(named[0]) : named[0].Name)
            : OwnerFolderSpec.IsPath(folder) ? OwnerFolderSpec.Canonical(folder) : folder;

        var toMove = new List<string>();
        var already = new List<string>();
        var types = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in wanted)
        {
            var item = owner.Item(name);
            if (item is null)
                return Refuse(Json.Error("itemNotInOwner",
                    $"'{Path.GetFileName(path)}' has no member called '{name}'.",
                    new { ownerPath = path, item = name, members = Members(owner) }));

            if (item.Type is "Class Private Data" or "Property Definition" or "Parent Libraries"
                || !MovableTypes.Contains(item.Type))
                return Refuse(Json.Error("itemTypeNotMovable",
                    $"'{item.Name}' is a {item.Type} item. Only VI members (and classes in a library) " +
                    "are moved by this call - that is what was measured.",
                    new { item = item.Name, type = item.Type }));

            if (item.ParentType == "Property Definition")
                return Refuse(Json.Error("itemInPropertyDefinition",
                    $"'{item.Name}' is an accessor inside the property definition '{item.ParentName}'. " +
                    "Moving it out would take it out of that property definition, which property " +
                    "nodes depend on; that is not measured, so it is not offered.",
                    new { item = item.Name, propertyDefinition = item.ParentName }));

            if (OwnerFolderSpec.Holds(item, folderName))
            {
                if (!already.Contains(item.Name)) already.Add(item.Name);
                continue;
            }

            if (toMove.Contains(item.Name))
                return Refuse(Json.Error("badArguments", $"itemNames names '{item.Name}' twice.",
                    new { item = item.Name }));
            toMove.Add(item.Name);
            types.Add(item.Type);
        }

        if (types.Count > 1)
            return Refuse(Json.Error("mixedItemTypes",
                "The items are of different types (" + string.Join(", ", types) + "). The helper " +
                "finds them with Get All Descendents for ONE type, so move each type in its own call.",
                new { types = types.ToArray() }));

        return new MovePlan(null, owner, folderName, named.Count == 1,
                            types.FirstOrDefault() ?? "VI", toMove, already);
    }

    internal static List<string> ParseNames(string json, string argument = "itemNames")
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new ArgumentException($"{argument} is empty, so this call asks for nothing.");
        if (JsonNode.Parse(json) is not JsonArray array)
            throw new ArgumentException($"{argument} must be a JSON array of {(argument == "itemNames" ? "member names" : "strings")}.");
        var names = new List<string>();
        for (var i = 0; i < array.Count; i++)
        {
            if (array[i] is not JsonValue v || !v.TryGetValue<string>(out var name)
                || string.IsNullOrWhiteSpace(name))
                throw new ArgumentException($"{argument}[{i}] is not a non-empty string.");
            names.Add(name);
        }
        if (names.Count == 0) throw new ArgumentException($"{argument} is an empty array.");
        return names;
    }

    /// <summary>The verdict: the helper's stages first, then the SAVED owner file.</summary>
    internal static string Classify(
        OwnerFile ownerBefore, MovePlan plan, IReadOnlyList<LvValuesXml.Value>? values, string? helperError,
        FileStamps before, FileStamps after, string helperVi, bool generated, JsonArray steps,
        bool agentsAtWork = false)
    {
        var path = ownerBefore.Path;
        if (values is null || values.Count == 0)
            return Json.Error("helperDidNotAnswer",
                "The helper returned no values" + (helperError is null ? "." : $": {helperError}"),
                new { helperViPath = helperVi, steps });

        if (HousekeepingHelpers.FirstFailure(values, "project error") is { } hop)
            return HousekeepingHelpers.ProjectHopFailure(hop.Code, hop.Source, steps);
        if (HousekeepingHelpers.FirstFailure(values, "open error") is { } open)
            return Json.Error("ownerOpenFailed", $"Opening the owner failed with Error {open.Code}. Nothing was moved.",
                new { ownerPath = path, errorCode = open.Code, errorSource = open.Source, steps });

        if (HousekeepingHelpers.IsTrue(values, "unsaved"))
            return Json.Error("ownerHasUnsavedChanges",
                $"'{Path.GetFileName(path)}' already carries unsaved changes in LabVIEW, and its Save would " +
                "write those too - so nothing was moved. Save or revert it in the IDE, then call again.",
                new { ownerPath = path, steps });

        var indices = HousekeepingHelpers.Strings(values, "item indices");
        var notFound = plan.ToMove.Where((_, i) => i >= indices.Count || indices[i] == "-1").ToList();
        if (notFound.Count > 0)
            return Json.Error("itemsNotFoundByLabview",
                "LabVIEW's Get All Descendents (Type " + plan.ItemType + ") did not list " +
                string.Join(", ", notFound) + ", although the owner file does - so NOTHING was moved. " +
                "membersSeenByLabview is what it did list.",
                new JsonObject
                {
                    ["ownerPath"] = path,
                    ["notFound"] = Names(notFound),
                    ["membersSeenByLabview"] = Names(HousekeepingHelpers.Strings(values, "member names")),
                    ["steps"] = steps,
                });

        var codes = HousekeepingHelpers.Strings(values, "move codes");
        if (HousekeepingHelpers.FirstFailure(values, "save error", "error out") is { } stage)
            return Json.Error(stage.Stage == "save error" ? "moveOrSaveFailed" : "helperFailed",
                $"The helper stopped at '{stage.Stage}' with Error {stage.Code}. moveCodes has one code " +
                "per item in request order; the class was not saved if a move failed.",
                new JsonObject
                {
                    ["ownerPath"] = path,
                    ["errorCode"] = stage.Code,
                    ["errorSource"] = stage.Source,
                    ["moveCodes"] = Names(codes),
                    ["steps"] = steps,
                });

        OwnerFile? saved = null;
        string? readNote = null;
        try { saved = OwnerFile.Read(path); }
        catch (Exception e) when (e is IOException or System.Xml.XmlException)
        {
            readNote = $"The saved owner could not be re-read: {e.Message}";
        }

        var placed = new JsonObject();
        var notPlaced = new List<string>();
        var lost = new List<string>();
        if (saved is not null)
        {
            foreach (var name in plan.ToMove)
            {
                var item = saved.Item(name);
                var where = item is null ? null
                    : item.Folders.Count == 0 ? "(root)" : string.Join("/", item.Folders);
                placed[name] = where;
                if (item is null || !OwnerFolderSpec.Holds(item, plan.Folder!))
                    notPlaced.Add(name);
            }
            lost = [.. ownerBefore.Items.Select(i => i.Name)
                .Where(n => saved.Item(n) is null)];
        }

        var changed = after.ChangedSince(before);
        var others = changed.Where(p => !string.Equals(p, path, StringComparison.OrdinalIgnoreCase)).ToList();
        var verified = saved is not null && notPlaced.Count == 0 && lost.Count == 0
                       && OwnerFolderSpec.Matches(saved, plan.Folder!).Count == 1;

        return Json.Document(new JsonObject
        {
            ["ok"] = verified && (others.Count == 0 || agentsAtWork),
            ["verified"] = verified,
            ["ownerPath"] = path,
            ["folder"] = plan.Folder,
            ["folderCreated"] = HousekeepingHelpers.IsTrue(values, "folder created"),
            ["moved"] = Names(plan.ToMove),
            ["alreadyThere"] = Names(plan.AlreadyThere),
            ["placedIn"] = placed,
            ["notInFolder"] = Names(notPlaced),
            ["membersLost"] = Names(lost),
            ["filesChanged"] = Names(changed),
            ["otherFilesChanged"] = Names(others),
            ["filesChangedComplete"] = before.Complete && after.Complete,
            ["helperViPath"] = helperVi,
            ["helperGenerated"] = generated,
            ["routeMeasured"] = ownerBefore.IsClass,
            ["steps"] = steps,
            ["note"] = readNote ?? (verified
                ? others.Count == 0
                    ? "Verified from the saved owner: every item sits in the folder, no member was lost, " +
                      "and no other file under the owner's folder changed."
                    : agentsAtWork ? OwnerDescriptionTools.OthersByAgents
                    : "The items are in the folder, but other files under the owner's folder changed " +
                      "during the call - read otherFilesChanged."
                : "The helper reported no error, but the saved owner does not show every item in the " +
                  "folder (notInFolder), or a member is missing (membersLost). Treat this as a failure."),
        });
    }

    private static JsonArray Names(IEnumerable<string> names) =>
        new([.. names.Select(n => (JsonNode)n)]);

    private static JsonArray Members(OwnerFile owner) =>
        Names(owner.Items.Where(i => i.Type is not ("Class Private Data" or "Property Definition"))
                         .Select(i => i.Name));

    private static JsonArray Paths(OwnerFile owner) => Names(owner.Folders.Select(f => f.Path));

    /// <summary>
    /// The refusal of a bare folder name the owner holds more than once - the same answer from
    /// lvai_move_to_folder and lvai_add_to_library, naming each path to choose from.
    /// </summary>
    internal static string FolderAmbiguous(string ownerPath, string folder, IReadOnlyList<OwnerFolder> named,
                                           JsonArray folders) =>
        Json.Error("folderAmbiguous",
            $"'{Path.GetFileName(ownerPath)}' has {named.Count} folders named '{folder}' " +
            $"({string.Join(", ", named.Select(f => f.Path))}). Name the one you mean by its PATH " +
            $"from the owner's root, e.g. \"{named[^1].Path}\".",
            new JsonObject { ["ownerPath"] = ownerPath, ["folder"] = folder, ["folders"] = folders });
}
