// ============================================================================================
// ClassFieldEditTools.cs - REMOVING and RENAMING private data fields of a class that exists:
// lvai_remove_class_field and lvai_rename_class_field (docs/lvclass-creation.md §10j, §10k).
// lvai_add_class_field only adds (`fieldAlreadyPresent`) and lvai_create_class `overwrite` drops
// every member, so until 2026-12-15 a field once added stayed (gap report 2026-12-14, item 6).
// ============================================================================================
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Lvai;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// WHAT LabVIEW DOES, measured 2026-12-15 on LabVIEW 2026 (26.3) with the private data control's
/// element deleted or relabelled through VI Server and the class saved (Fixtures/remove-class-field):
///
/// - A DELETE counts <c>NI.Lib.Version</c> up and appends a history entry whose index map points
///   each kept field at its OLD index. The deleted field's accessors stay, broken. The file route
///   writes the same (<see cref="ClassGeneology.AppendRemoved"/>) and takes the accessors with it.
/// - A RENAME changes no version and appends no entry. Every member's Bundle/Unbundle By Name is
///   changed IN MEMORY only: a member left on disk with the old name loads BROKEN ("Unbundle By
///   Name: Contains unwired or bad terminal"). So the rename is LabVIEW's route, with the members
///   that use the field loaded first and saved after; no file route rewrites a member's names.
/// </summary>
[McpServerToolType]
internal sealed class ClassFieldEditTools(LvaiConnection connection)
{
    internal const string DeleteHelper = "lvai_delete_class_field";
    internal const string RenameHelper = "lvai_rename_class_field";
    internal const string RenameAccessorHelper = "lvai_rename_accessor";
    internal const string SaveClassHelper = "lvai_save_class";

    // ================================================================== lvai_remove_class_field

    [McpServerTool(Name = "lvai_remove_class_field", Destructive = true, OpenWorld = true,
        Title = "Remove private data fields from a LabVIEW class")]
    [Description("""
        Class: REMOVES private data fields from a `.lvclass` that exists, with their accessors
        (Read/Write VIs, their class items and their Property Definition) - the opposite of
        lvai_add_class_field. Refused before anything is written: a field the class lacks
        (`fieldNotFound`), a member OTHER than the field's own accessors that bundles or unbundles
        it (`fieldInUse`, members named - it would load broken), and an accessor that another VI
        under the project's folder calls (`hasCallers`). DEFAULT the FILE route on a class of
        plain scalar fields, no LabVIEW and no project: the private data control, NI.Lib.Version
        counted up and the mutation-history entry LabVIEW's own delete writes (measured), the
        accessors' items taken out and their files deleted after a backup. Otherwise LabVIEW's
        route: the project opened, each field deleted from the private data control and the class
        saved, the project CLOSED, then the accessors as above (`fileRouteSkipped` says why).
        Verified from the files. docs/lvclass-creation.md §10j.
        """)]
    public async Task<string> RemoveClassFieldAsync(
        [Description("Absolute path to the .lvclass")] string lvclassPath,
        [Description("The fields to remove, by label, comma separated: `Gain,Mode`")] string fields,
        [Description("The .lvproj the class belongs to: its folder is searched for callers of the accessors, and LabVIEW's route opens it")]
        string projectPath,
        [Description("Remove each field's accessors with it (default true). False keeps them - and is refused while they use the field (`fieldInUse`), since they would load broken")]
        bool removeAccessors = true,
        [Description(RemoveRouteDescription)] string? route = null,
        [Description("Local budget in seconds, per step")] int timeoutSeconds = 300,
        [Description(AixmlBackend.RouteParameterDescription)] string? backend = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(backend, "lvai_remove_class_field", async () =>
        {
            if (InPlaceEditTools.RepresentationRoute(route, out var badRoute) is not { } fileOnly) return badRoute!;
            if (Precheck(lvclassPath, projectPath) is { } refusal) return refusal;
            var classPath = Path.GetFullPath(lvclassPath);
            var project = Path.GetFullPath(projectPath);
            var names = SplitNames(fields);
            if (names.Count == 0)
                return Json.Error("badArguments", "`fields` names no field, so this call asks for nothing.", new { fields });
            if (names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
                return Json.Error("badArguments", $"`fields` names '{twice.Key}' more than once.", new { fields });

            var before = await ClassBindTools.PrivateDataFields.ReadAsync(classPath, timeoutSeconds, ct: ct);
            if (before.Unavailable is { Length: > 0 } && before.Labels.Count == 0)
                return Json.Error("privateDataUnreadable", $"The class's private data could not be read: {before.Unavailable}",
                    new { lvclassPath = classPath });
            var indices = new List<int>();
            foreach (var name in names)
            {
                var at = before.Labels.FindIndex(l => string.Equals(l, name, StringComparison.Ordinal));
                if (at < 0)
                    return Json.Error("fieldNotFound", $"'{Path.GetFileName(classPath)}' has no field '{name}' (labels match exactly).",
                        new JsonObject { ["lvclassPath"] = classPath, ["fields"] = Strings(before.Labels) });
                indices.Add(at);
            }

            var owner = OwnerFile.Read(classPath);
            var members = Members(owner);
            var accessors = removeAccessors
                ? names.SelectMany(n => AccessorsOf(owner, n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                : [];
            var staying = members.Where(m => !accessors.Contains(m, StringComparer.OrdinalIgnoreCase)).ToList();

            // A MEMBER THAT USES A REMOVED FIELD AND STAYS would load broken - asked from the files
            var usage = await FieldUsageAsync(staying, timeoutSeconds, ct);
            var inUse = usage.Where(u => UsesAny(u.Value, names)).ToDictionary(u => u.Key, u => u.Value);
            if (inUse.Count > 0)
                return Json.Error("fieldInUse",
                    "Members of the class other than the removed fields' own accessors bundle or unbundle a field to " +
                    "remove - `members` names them with the fields each uses. They would load BROKEN (measured: an Unbundle " +
                    "By Name naming a field the class no longer has is a bad terminal). Nothing was changed. Take the field " +
                    "out of those members first.",
                    new JsonObject
                    {
                        ["members"] = new JsonObject([.. inUse.Select(u => new KeyValuePair<string, JsonNode?>(u.Key,
                            Strings(u.Value.Intersect(names, StringComparer.OrdinalIgnoreCase))))]),
                    });

            if (AccessorCallers(project, accessors, classPath) is { Count: > 0 } blocking)
                return Json.Error("hasCallers",
                    "VIs call an accessor this call would delete - `callers` names them per accessor (class members " +
                    "included). They would load broken. Nothing was changed. Remove the calls first, or pass " +
                    "removeAccessors false where no accessor uses the field any more.",
                    new JsonObject { ["callers"] = blocking });

            var kept = Enumerable.Range(0, before.Labels.Count).Where(i => !indices.Contains(i)).ToList();
            JsonObject? skipped = null;
            if (!InPlaceEditTools.LabViewOnly(route))
            {
                var fieldTools = new ClassFieldTools(connection);
                var (edit, kind, detail) = await fieldTools.ComposePrivateDataAsync(classPath, before,
                    new ClassFieldTools.PrivateDataChange(kept, [], [], []), timeoutSeconds, ct);
                if (edit is not null)
                    return await FinishRemovalAsync(classPath, before, names, accessors, edit, null, null, timeoutSeconds, ct);
                if (fileOnly)
                    return Json.Error("fileRouteRefused",
                        $"The file route does not take this removal ({kind}): {detail}. Nothing was written. Omit route " +
                        "to let LabVIEW do it.", new { lvclassPath = classPath, reason = kind });
                skipped = new JsonObject { ["reason"] = kind, ["detail"] = detail };
            }

            // ---- LabVIEW's route: each field deleted from the private data control, highest index first
            var steps = new JsonArray();
            var helpers = new HousekeepingHelpers(connection);
            var (deleteVi, _, failure) = await helpers.EnsureAsync(DeleteHelper, timeoutSeconds, ct);
            if (failure is not null) return failure;
            var (opened, openFailure) = await helpers.OpenProjectAsync(project, timeoutSeconds, ct);
            steps.Add(new JsonObject { ["step"] = "openProject", ["answer"] = opened?.DeepClone() });
            if (openFailure is not null) return openFailure;
            JsonObject? failed = null;
            foreach (var index in indices.OrderByDescending(i => i))
            {
                var (values, helperError) = await helpers.RunAsync(deleteVi!, new()
                {
                    ["class path"] = classPath,
                    ["field index"] = index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                }, timeoutSeconds, ct);
                steps.Add(new JsonObject { ["step"] = "deleteField", ["field"] = before.Labels[index], ["helperError"] = helperError });
                if (values is null || HousekeepingHelpers.FirstFailure(values, "change error", "save error", "error out") is { } stage)
                {
                    failed = new JsonObject
                    {
                        ["field"] = before.Labels[index],
                        ["problem"] = values is null ? "the helper did not answer"
                            : HousekeepingHelpers.FirstFailure(values, "change error", "save error", "error out") is { } f
                                ? $"{f.Stage} {f.Code} {f.Source}" : "",
                    };
                    break;
                }
            }
            // THE PROJECT CLOSED BEFORE THE FILE EDIT: the accessors' items leave the .lvclass by a
            // text edit, which LabVIEW's next save of its copy would undo
            var closed = await new CloseTools(connection).CloseActiveProjectAsync(projectPath: project, ct: ct,
                backend: BackendRoute.Current);
            steps.Add(new JsonObject { ["step"] = "closeProject", ["answer"] = HousekeepingHelpers.Parse(closed) });
            if (failed is not null)
                return Json.Document(new JsonObject
                {
                    ["ok"] = false, ["route"] = OwnerDescriptionTools.LabViewRoute, ["fileRouteSkipped"] = skipped,
                    ["errorKind"] = "helperFailed", ["failed"] = failed, ["steps"] = steps,
                    ["note"] = "LabVIEW's delete failed; fields deleted before it stay deleted. Read the class with lvai_describe_class.",
                });
            return await FinishRemovalAsync(classPath, before, names, accessors, null, skipped, steps, timeoutSeconds, ct);
        }));

    internal const string RemoveRouteDescription = """
        Omit it: the FILE route on a class of plain scalar fields, no LabVIEW and no project;
        LabVIEW's route otherwise, and the answer says why (`fileRouteSkipped`). "file": that route
        only, refused where it does not fit. "labview": the private data control edited in LabVIEW
        """;

    /// <summary>
    /// Writes a composed class (file route) or takes LabVIEW's saved class (LabVIEW's route), then
    /// does what both share: the accessors' items out of the .lvclass, an emptied Property
    /// Definition with them, their files deleted - every file backed up first, and put back when
    /// the class does not read back as asked.
    /// </summary>
    private async Task<string> FinishRemovalAsync(string classPath, ClassBindTools.PrivateDataFields before,
        List<string> names, List<string> accessors, ClassFieldTools.PrivateDataEdit? edit, JsonObject? skipped,
        JsonArray? steps, int timeoutSeconds, CancellationToken ct)
    {
        var backupFolder = InPlaceEditTools.BackupFolder();
        var originals = new List<(string Path, byte[] Bytes)> { (classPath, await File.ReadAllBytesAsync(classPath, ct)) };
        foreach (var a in accessors.Where(File.Exists)) originals.Add((a, await File.ReadAllBytesAsync(a, ct)));
        for (var i = 0; i < originals.Count; i++)
            InPlaceEditTools.Backup(originals[i].Path, backupFolder, $"{i}-{Path.GetFileName(originals[i].Path)}");
        var membersBefore = ClassFieldTools.MemberCount(classPath);

        var (text, style) = edit is null ? LvTextFile.Read(classPath) : (edit.Text, edit.Style);
        var (withoutItems, removedItems, emptiedDefinitions) = RemoveMemberItems(text, classPath, accessors);
        await LvTextFile.WriteAsync(classPath, withoutItems, style, ct);
        foreach (var a in accessors.Where(File.Exists)) File.Delete(a);

        var after = await ClassBindTools.PrivateDataFields.ReadAsync(classPath, timeoutSeconds, ct: ct);
        var wanted = before.Labels.Where(l => !names.Contains(l)).ToList();
        var membersAfter = ClassFieldTools.MemberCount(classPath);
        var listedStill = Members(OwnerFile.Read(classPath)).Intersect(accessors, StringComparer.OrdinalIgnoreCase).ToList();
        var verified = after.Unavailable is null && after.Labels.SequenceEqual(wanted)
                       && membersAfter == membersBefore - removedItems.Count && listedStill.Count == 0;
        if (!verified && edit is not null)
            foreach (var (path, bytes) in originals) await File.WriteAllBytesAsync(path, bytes, ct);

        return Json.Document(new JsonObject
        {
            ["ok"] = verified,
            ["route"] = edit is null ? OwnerDescriptionTools.LabViewRoute : OwnerDescriptionTools.FileRoute,
            ["fileRouteSkipped"] = skipped,
            ["lvclassPath"] = classPath,
            ["fieldsRemoved"] = Strings(names),
            ["accessorsRemoved"] = Strings(verified || edit is null ? accessors : []),
            ["itemsRemovedFromClassFile"] = Strings(removedItems),
            ["propertyDefinitionsRemoved"] = Strings(emptiedDefinitions),
            ["classVersion"] = edit is null ? null : new JsonObject { ["before"] = edit.OldVersion, ["after"] = edit.NewVersion },
            ["historyEntryAppended"] = edit?.HistoryAppended,
            ["verify"] = new JsonObject
            {
                ["fieldsBefore"] = Strings(before.Labels),
                ["fieldsAfter"] = Strings(after.Labels),
                ["membersBefore"] = membersBefore,
                ["membersAfter"] = membersAfter,
                ["accessorsStillListed"] = Strings(listedStill),
                ["source"] = "the saved .lvclass and the accessor files, read from disk",
            },
            ["backupFolder"] = backupFolder,
            ["steps"] = steps,
            ["note"] = verified
                ? "Removed and verified from the files. Read the members' executability with lvai_exec_state; callers " +
                  "elsewhere were refused before anything was written."
                : edit is not null
                    ? "The written class did not read back as asked (verify); every file was put back."
                    : "LabVIEW saved the class but it does not read back as asked (verify); the backups are in backupFolder.",
        });
    }

    // ================================================================== lvai_rename_class_field

    [McpServerTool(Name = "lvai_rename_class_field", Destructive = true, OpenWorld = true,
        Title = "Rename a private data field of a LabVIEW class")]
    [Description("""
        Class: RENAMES one private data field of a `.lvclass` that exists, through LabVIEW: the
        project opened, every member that bundles or unbundles the field LOADED, the label
        changed on the private data control and the class saved, those members SAVED (LabVIEW
        changes their Bundle/Unbundle By Name in memory only - measured: a member left with the
        old name loads broken), then the project CLOSED. With renameAccessors (default) each
        accessor named after the field (`Read Mode.vi`) is saved as `Read Speed.vi`, its control
        relabelled, the old file deleted, and the Property Definition renamed. Refused before
        LabVIEW: an unknown field, a taken name (`fieldAlreadyPresent`), a new accessor file that
        exists, and an accessor another VI calls (`hasCallers`; renameAccessors false keeps the
        accessors' names). Verified from the files. docs/lvclass-creation.md §10k.
        """)]
    public async Task<string> RenameClassFieldAsync(
        [Description("Absolute path to the .lvclass")] string lvclassPath,
        [Description("The field's label now")] string field,
        [Description("The new label")] string newName,
        [Description("The .lvproj the class belongs to - opened, then closed")] string projectPath,
        [Description("Rename the accessors named after the field and their Property Definition too (default true)")]
        bool renameAccessors = true,
        [Description("Local budget in seconds, per step")] int timeoutSeconds = 300,
        [Description(AixmlBackend.RouteParameterDescription)] string? backend = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(backend, "lvai_rename_class_field", async () =>
        {
            if (Precheck(lvclassPath, projectPath) is { } refusal) return refusal;
            var classPath = Path.GetFullPath(lvclassPath);
            var project = Path.GetFullPath(projectPath);
            field = (field ?? "").Trim();
            newName = (newName ?? "").Trim();
            if (field.Length == 0 || newName.Length == 0)
                return Json.Error("badArguments", "Both `field` and `newName` are needed.", new { field, newName });
            if (newName.IndexOfAny([':', '\\', '/', '<', '>', '"', '|', '?', '*', '.']) >= 0 || newName != newName.Trim())
                return Json.Error("badArguments", $"'{newName}' is not written as a field label here: no : \\ / < > \" | ? * or dot.",
                    new { newName });

            var before = await ClassBindTools.PrivateDataFields.ReadAsync(classPath, timeoutSeconds, ct: ct);
            if (before.Unavailable is { Length: > 0 } && before.Labels.Count == 0)
                return Json.Error("privateDataUnreadable", $"The class's private data could not be read: {before.Unavailable}",
                    new { lvclassPath = classPath });
            var index = before.Labels.FindIndex(l => string.Equals(l, field, StringComparison.Ordinal));
            if (index < 0)
                return Json.Error("fieldNotFound", $"'{Path.GetFileName(classPath)}' has no field '{field}' (labels match exactly).",
                    new JsonObject { ["lvclassPath"] = classPath, ["fields"] = Strings(before.Labels) });
            if (before.Labels.Any(l => string.Equals(l, newName, StringComparison.OrdinalIgnoreCase)))
                return Json.Error("fieldAlreadyPresent", $"'{Path.GetFileName(classPath)}' already has a field called '{newName}'.",
                    new JsonObject { ["lvclassPath"] = classPath, ["fields"] = Strings(before.Labels) });

            var owner = OwnerFile.Read(classPath);
            var members = Members(owner);
            var renames = renameAccessors ? AccessorRenames(owner, field, newName) : [];
            if (renames.FirstOrDefault(r => File.Exists(r.To)) is { To.Length: > 0 } taken)
                return Json.Error("accessorNameTaken", $"'{taken.To}' exists already, so '{Path.GetFileName(taken.From)}' cannot take its name.",
                    new { taken.From, taken.To });
            if (AccessorCallers(project, [.. renames.Select(r => r.From)], classPath) is { Count: > 0 } blocking)
                return Json.Error("hasCallers",
                    "VIs call an accessor this call would rename - `callers` names them, by path or by dynamic dispatch " +
                    "through the class. They would lose it. Nothing was changed. Pass renameAccessors false to rename only the field.",
                    new JsonObject { ["callers"] = blocking });

            var usage = await FieldUsageAsync(members, timeoutSeconds, ct);
            // a member the reader cannot read (`*`) counts as a user: loaded and saved it is right either way
            var users = usage.Where(u => UsesAny(u.Value, [field])).Select(u => u.Key)
                .Where(m => !renames.Any(r => string.Equals(r.From, m, StringComparison.OrdinalIgnoreCase))).ToList();

            var steps = new JsonArray();
            var helpers = new HousekeepingHelpers(connection);
            var built = new Dictionary<string, string>();
            foreach (var name in new[] { RenameHelper, RenameAccessorHelper, ClassMembershipTools.SaveHelper, SaveClassHelper })
            {
                var (vi, _, failure) = await helpers.EnsureAsync(name, timeoutSeconds, ct);
                if (failure is not null) return failure;
                built[name] = vi!;
            }
            var (opened, openFailure) = await helpers.OpenProjectAsync(project, timeoutSeconds, ct);
            steps.Add(new JsonObject { ["step"] = "openProject", ["answer"] = opened?.DeepClone() });
            if (openFailure is not null) return openFailure;

            // every member that uses the field LOADED before the rename: LabVIEW changes only what it holds
            var loaded = await helpers.OpenThroughProjectAsync([.. users, .. renames.Select(r => r.From)], project, timeoutSeconds, ct);
            steps.Add(new JsonObject { ["step"] = "loadMembers", ["opened"] = loaded });

            string? problem = null;
            var (values, helperError) = await helpers.RunAsync(built[RenameHelper], new()
            {
                ["class path"] = classPath,
                ["field index"] = index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["new name"] = newName,
            }, timeoutSeconds, ct);
            steps.Add(new JsonObject { ["step"] = "renameField", ["helperError"] = helperError });
            problem = Problem(values, "change error", "save error", "error out");

            var renamed = new List<(string From, string To)>();
            foreach (var r in problem is null ? renames : [])
            {
                var (rv, re) = await helpers.RunAsync(built[RenameAccessorHelper], new()
                {
                    ["vi path"] = r.From, ["old label"] = field, ["new label"] = newName, ["new path"] = r.To,
                }, timeoutSeconds, ct);
                steps.Add(new JsonObject { ["step"] = "renameAccessor", ["from"] = r.From, ["to"] = r.To, ["helperError"] = re });
                if (Problem(rv, "open error", "relabel error", "save error", "error out") is { } p) { problem = $"{Path.GetFileName(r.From)}: {p}"; break; }
                renamed.Add(r);
            }
            if (problem is null && users.Count > 0)
            {
                var (sv, se) = await helpers.RunAsync(built[ClassMembershipTools.SaveHelper], new()
                {
                    ["save listed"] = "true",
                    ["save paths"] = DqmhFrameTools.StringArrayXml("save paths", users),
                }, timeoutSeconds, ct);
                var lines = sv is null ? [] : ClassMembershipTools.ParseLines(HousekeepingHelpers.Strings(sv, "lines"));
                var savedPaths = lines.Where(l => l.Saved && l.Code == 0).Select(l => l.Path)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var notSaved = users.Where(u => !savedPaths.Contains(u)).ToList();
                steps.Add(new JsonObject { ["step"] = "saveMembers", ["notSaved"] = Strings(notSaved), ["helperError"] = se });
                if (notSaved.Count > 0) problem = "members not saved: " + string.Join(", ", notSaved.Select(Path.GetFileName));
            }
            if (problem is null)
            {
                var (cv, ce) = await helpers.RunAsync(built[SaveClassHelper], new() { ["class path"] = classPath }, timeoutSeconds, ct);
                steps.Add(new JsonObject { ["step"] = "saveClass", ["helperError"] = ce });
                problem = Problem(cv, "error out");
            }
            var closed = await new CloseTools(connection).CloseActiveProjectAsync(projectPath: project, ct: ct,
                backend: BackendRoute.Current);
            steps.Add(new JsonObject { ["step"] = "closeProject", ["answer"] = HousekeepingHelpers.Parse(closed) });

            // ---- after the close, in the file: the Property Definition, and the old accessor files
            var definitionRenamed = false;
            var oldFilesDeleted = new List<string>();
            if (problem is null && renamed.Count > 0)
            {
                var (text, style) = LvTextFile.Read(classPath);
                var edited = RenamePropertyDefinition(text, field, newName);
                if (edited != text) { await LvTextFile.WriteAsync(classPath, edited, style, ct); definitionRenamed = true; }
                var listedNow = Members(OwnerFile.Read(classPath));
                foreach (var r in renamed.Where(r => listedNow.Contains(r.To, StringComparer.OrdinalIgnoreCase)
                                                     && !listedNow.Contains(r.From, StringComparer.OrdinalIgnoreCase) && File.Exists(r.To)))
                {
                    InPlaceEditTools.Backup(r.From, InPlaceEditTools.BackupFolder());
                    File.Delete(r.From);
                    oldFilesDeleted.Add(r.From);
                }
            }

            var after = await ClassBindTools.PrivateDataFields.ReadAsync(classPath, timeoutSeconds, ct: ct);
            var wanted = before.Labels.Select(l => l == field ? newName : l).ToList();
            var listed = Members(OwnerFile.Read(classPath));
            var accessorsOk = renamed.All(r => listed.Contains(r.To, StringComparer.OrdinalIgnoreCase) && File.Exists(r.To)
                                               && !File.Exists(r.From));
            var verified = problem is null && after.Labels.SequenceEqual(wanted) && accessorsOk && renamed.Count == renames.Count;
            return Json.Document(new JsonObject
            {
                ["ok"] = verified,
                ["route"] = OwnerDescriptionTools.LabViewRoute,
                ["lvclassPath"] = classPath,
                ["field"] = field,
                ["newName"] = newName,
                ["problem"] = problem,
                ["membersSaved"] = Strings(problem is null ? users : []),
                ["accessorsRenamed"] = new JsonArray([.. renamed.Select(r => (JsonNode)new JsonObject { ["from"] = r.From, ["to"] = r.To })]),
                ["propertyDefinitionRenamed"] = definitionRenamed,
                ["oldAccessorFilesDeleted"] = Strings(oldFilesDeleted),
                ["verify"] = new JsonObject
                {
                    ["fieldsBefore"] = Strings(before.Labels),
                    ["fieldsAfter"] = Strings(after.Labels),
                    ["accessorsListedUnderNewNames"] = accessorsOk,
                    ["source"] = "the saved .lvclass and the accessor files, read from disk",
                },
                ["steps"] = steps,
                ["note"] = verified
                    ? "Renamed and verified from the files. The class version does not change on a rename (LabVIEW's own " +
                      "rename does not count it up). Read the members with lvai_exec_state."
                    : "The rename did not complete - `problem` and steps say where. What LabVIEW saved before the stop is on disk.",
            });
        }));

    // ================================================================== shared

    private static string? Precheck(string lvclassPath, string projectPath)
    {
        if (string.IsNullOrWhiteSpace(lvclassPath) || !File.Exists(lvclassPath)
            || !lvclassPath.EndsWith(".lvclass", StringComparison.OrdinalIgnoreCase))
            return Json.Error("classMissing", $"No .lvclass at '{lvclassPath}'.", new { lvclassPath });
        if (string.IsNullOrWhiteSpace(projectPath) || !File.Exists(projectPath))
            return Json.Error("badArguments", $"No .lvproj at '{projectPath}'.", new { projectPath });
        return null;
    }

    private static string? Problem(IReadOnlyList<LvValuesXml.Value>? values, params string[] stages) =>
        values is null ? "the helper did not answer"
            : HousekeepingHelpers.FirstFailure(values, stages) is { } f ? $"{f.Stage} {f.Code} {f.Source}" : null;

    internal static List<string> SplitNames(string? list) =>
        [.. (list ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private static JsonArray Strings(IEnumerable<string> values) => new([.. values.Select(v => (JsonNode)v)]);

    /// <summary>The class's member VIs as full paths, at any folder or Property Definition depth.</summary>
    internal static List<string> Members(OwnerFile owner) =>
        [.. owner.Items.Where(i => i.Type == "VI" && i.ResolvedPath is not null).Select(i => i.ResolvedPath!)];

    /// <summary>
    /// A field's accessors: the VIs of its Property Definition, and a member named exactly
    /// <c>Read &lt;field&gt;.vi</c> or <c>Write &lt;field&gt;.vi</c> - the wizard's names.
    /// </summary>
    internal static List<string> AccessorsOf(OwnerFile owner, string field) =>
        [.. owner.Items.Where(i => i.Type == "VI" && i.ResolvedPath is not null
                && (i.ParentType == "Property Definition" && string.Equals(i.ParentName, field, StringComparison.Ordinal)
                    || i.Name == $"Read {field}.vi" || i.Name == $"Write {field}.vi"))
            .Select(i => i.ResolvedPath!)];

    /// <summary>The accessors a rename renames: the wizard's names, `Read Mode.vi` to `Read Speed.vi`.</summary>
    internal static List<(string From, string To)> AccessorRenames(OwnerFile owner, string field, string newName) =>
        [.. owner.Items.Where(i => i.Type == "VI" && i.ResolvedPath is not null
                && (i.Name == $"Read {field}.vi" || i.Name == $"Write {field}.vi"))
            .Select(i => (i.ResolvedPath!, Path.Combine(Path.GetDirectoryName(i.ResolvedPath!)!,
                i.Name[..^(field.Length + 3)] + newName + ".vi")))];

    /// <summary>
    /// VIs under the project's folder (and listed by it) that call one of the accessors, the
    /// accessors themselves left out - class members included, since one calling an accessor
    /// loses it as well (<see cref="CallerScan"/>). A STATIC call links the accessor BY PATH. A
    /// DYNAMIC DISPATCH call - our accessors' default - does not: its link record (DyOM) points at
    /// the CLASS and names the method only in its qualified name (measured 2026-12-15 on
    /// GapTests ModeCaller.vi: PTH0 to Motor.lvclass, qualified name Motor.lvclass + Read Mode.vi).
    /// A path-only scan passed such a caller, and the removal left it broken. So a VI that links
    /// the class AND names the accessor's file name in its link records counts too.
    /// </summary>
    internal static JsonObject AccessorCallers(string projectPath, IReadOnlyCollection<string> accessors,
                                               string? classPath = null)
    {
        var blocking = new JsonObject();
        var throughClass = classPath is null
            ? null
            : CallerScan.Find(projectPath, [classPath], accessors, [], [".vi", ".vim"]);
        foreach (var accessor in accessors)
        {
            var scan = CallerScan.Find(projectPath, [accessor], accessors, [], [".vi", ".vim"]);
            var callers = scan.InProject.Concat(scan.NotInProject).Concat(scan.Protected).ToList();
            if (throughClass is not null && Path.GetFileName(accessor) is { Length: > 0 } name)
                callers.AddRange(throughClass.InProject.Concat(throughClass.NotInProject).Concat(throughClass.Protected)
                    .Where(f => ViFile.Links(f, name)));
            callers = [.. callers.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.OrdinalIgnoreCase)];
            if (callers.Count > 0) blocking[accessor] = Strings(callers);
        }
        return blocking;
    }

    /// <summary>
    /// For each member, the private data field names its Bundle By Name and Unbundle By Name nodes
    /// name - read by the pylabview reader, no LabVIEW. A nested element (`Config.Gain`) counts as
    /// its top-level field. A member the reader cannot read is reported as using every field
    /// (`*`), so it blocks a removal rather than being passed over.
    /// </summary>
    internal static async Task<Dictionary<string, HashSet<string>>> FieldUsageAsync(
        IReadOnlyCollection<string> members, int timeoutSeconds, CancellationToken ct)
    {
        var usage = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        if (members.Count == 0) return usage;
        if (PyLabview.Locate() is not { } bundle || StatusTools.ScriptsDirectory() is not { } scripts)
        {
            foreach (var m in members) usage[m] = new HashSet<string>(StringComparer.Ordinal) { "*" };
            return usage;
        }
        foreach (var member in members.Where(File.Exists))
        {
            var read = await BulkTools.RunScriptAsync(bundle, scripts, Path.Combine("aixml-pylabview", "vi2aixml.py"),
                [member], "readMember", timeoutSeconds, ct);
            var exported = read["stdout"]?.GetValue<string>() ?? "";
            var end = exported.IndexOf("</VI>", StringComparison.Ordinal);
            try
            {
                if (read["exitCode"]?.GetValue<int>() is not 0 || end < 0) throw new System.Xml.XmlException("no export");
                usage[member] = FieldsNamed(XDocument.Parse(exported[..(end + 5)]));
            }
            catch (System.Xml.XmlException)
            {
                usage[member] = new HashSet<string>(StringComparer.Ordinal) { "*" };
            }
        }
        return usage;
    }

    /// <summary>Whether a member uses one of the fields - or could not be read (`*`), which counts as
    /// using each of them: a removal is then refused and a rename loads and saves the member.</summary>
    internal static bool UsesAny(HashSet<string> used, IReadOnlyCollection<string> fields) =>
        used.Contains("*") || used.Overlaps(fields);

    /// <summary>The fields an export's Bundle By Name and Unbundle By Name nodes name.</summary>
    internal static HashSet<string> FieldsNamed(XDocument export)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in export.Descendants("Node")
                     .Where(n => (string?)n.Attribute("_name") is "Bundle By Name" or "Unbundle By Name"))
            foreach (var f in ((string?)node.Attribute("fields") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                names.Add(Regex.Replace(f.Split('.')[0], @"\\([0-9A-Fa-f]{2})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString()).Trim());
        return names;
    }

    /// <summary>
    /// The class text with the VI items at <paramref name="paths"/> taken out (any depth), and a
    /// Property Definition left holding no item taken out with them. Text edits, so the rest of the
    /// file stays byte for byte as LabVIEW wrote it.
    /// </summary>
    internal static (string Text, List<string> Removed, List<string> DefinitionsRemoved) RemoveMemberItems(
        string text, string classPath, IReadOnlyCollection<string> paths)
    {
        var removed = new List<string>();
        var definitions = new List<string>();
        if (paths.Count == 0) return (text, removed, definitions);
        var root = XDocument.Parse(text).Root!;
        var touched = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in root.Descendants("Item").Where(i => (string?)i.Attribute("Type") == "VI").ToList())
        {
            var url = (string?)item.Attribute("URL");
            var name = (string?)item.Attribute("Name");
            if (url is null || name is null || url.Contains('<')) continue;
            string resolved;
            try { resolved = Path.GetFullPath(Path.Combine(classPath, url.Replace('/', '\\'))); }
            catch (ArgumentException) { continue; }
            if (!paths.Contains(resolved, StringComparer.OrdinalIgnoreCase)) continue;
            var head = $"<Item Name=\"{System.Security.SecurityElement.Escape(name)}\" Type=\"VI\" URL=\"{System.Security.SecurityElement.Escape(url)}\"";
            var pattern = "\\r?\\n[ \\t]*" + Regex.Escape(head) + "(?:\\s*/>|>.*?</Item>)";
            var before = text;
            text = Regex.Replace(text, pattern, "", RegexOptions.Singleline);
            if (text == before) continue;
            removed.Add(name);
            if (item.Parent is { } parent && (string?)parent.Attribute("Type") == "Property Definition"
                && (string?)parent.Attribute("Name") is { } definition)
                touched.Add(definition);
        }
        foreach (var definition in touched)
        {
            // only when nothing but its properties is left in it
            var head = $"<Item Name=\"{System.Security.SecurityElement.Escape(definition)}\" Type=\"Property Definition\">";
            var pattern = "\\r?\\n[ \\t]*" + Regex.Escape(head) + "(?:(?!<Item[ >]).)*?</Item>";
            var before = text;
            text = Regex.Replace(text, pattern, "", RegexOptions.Singleline);
            if (text != before) definitions.Add(definition);
        }
        return (text, removed, definitions);
    }

    /// <summary>A Property Definition's name, long name and short name, as LabVIEW writes them, renamed.</summary>
    internal static string RenamePropertyDefinition(string text, string field, string newName)
    {
        var escaped = System.Security.SecurityElement.Escape(field);
        var escapedNew = System.Security.SecurityElement.Escape(newName);
        var head = $"<Item Name=\"{escaped}\" Type=\"Property Definition\">";
        var at = text.IndexOf(head, StringComparison.Ordinal);
        if (at < 0) return text;
        var close = text.IndexOf("<Item ", at + head.Length, StringComparison.Ordinal);
        if (close < 0) close = text.IndexOf("</Item>", at + head.Length, StringComparison.Ordinal);
        if (close < 0) return text;
        var block = text[at..close]
            .Replace(head, $"<Item Name=\"{escapedNew}\" Type=\"Property Definition\">", StringComparison.Ordinal)
            .Replace($"LongName\" Type=\"Str\">{escaped}<", $"LongName\" Type=\"Str\">{escapedNew}<", StringComparison.Ordinal)
            .Replace($"ShortName\" Type=\"Str\">{escaped}<", $"ShortName\" Type=\"Str\">{escapedNew}<", StringComparison.Ordinal);
        return text[..at] + block + text[close..];
    }
}
