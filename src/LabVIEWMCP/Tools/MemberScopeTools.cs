// ============================================================================================
// MemberScopeTools.cs - lvai_set_member_scope: public, private, protected or community for
// members of a .lvclass or .lvlib - in the owner file, or through VI Server for a held class.
// ============================================================================================
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// ACCESS SCOPE of members that are listed already. Until 2026-12-24 only lvai_add_to_library wrote
/// one, at the add; a class member's scope needed a hand-made VI Server helper (cold ATM build).
///
/// MEASURED 2026-12-24 on LabVIEW 2026, a class with four private static methods and a caller
/// outside it: <c>NI.LibItem.Scope</c> 2 written into the item is ENFORCED on load - the outside
/// caller is eBad, "cannot access the referenced item in private scope", as after LabVIEW's own
/// <c>Set Source Scope</c> + <c>Save</c>, and the class's members stay executable.
/// <c>NI.ClassItem.MethodScope</c> alone enforces nothing. Both are written, as LabVIEW does.
/// docs/lvclass-creation.md §10l.
/// </summary>
[McpServerToolType]
internal sealed class MemberScopeTools
{
    internal const string ClassHelper = "lvai_set_member_scope";

    private static readonly string[] ScopeWords = ["public", "private", "protected", "community"];

    [McpServerTool(Name = "lvai_set_member_scope", Destructive = true, OpenWorld = true,
        Title = "Set the access scope of class or library members")]
    [Description("""
        Class: sets the ACCESS SCOPE - public, private, protected, community - of members ONE
        .lvclass or .lvlib lists already. Only the owner file changes; no VI is rewritten.
        DEFAULT the FILE route, no LabVIEW and no project (a pinned save version kept). LabVIEW's
        route where LabVIEW holds a CLASS (`fileRouteSkipped`; the project open and active,
        projectPath opens it); a held .lvlib is refused (`ownerInMemory`) - close the project.
        REFUSED with nothing written: a non-member, the private data control, a folder, an accessor
        inside a property definition; protected in a .lvlib; a PRIVATE DYNAMIC-DISPATCH method
        (`dynamicCannotBePrivate` - LabVIEW breaks it; make it static first or use protected); and
        private while a VI outside the owner under the project's folder calls the member
        (`hasCallers` names them - they would load broken).
        For protected and community such callers are only reported (`outsideCallers`): a child
        class's or a friend's stay legal. An override must keep the scope of the method it
        overrides. `callersTimeMoved`: callers whose WRITE TIME alone was moved on, because LabVIEW
        otherwise serves the copy it checked under the old scope. Verified from the saved file.
        """)]
    public async Task<string> SetMemberScopeAsync(
        [Description("Absolute path to the .lvclass or .lvlib")] string ownerPath,
        [Description("""JSON array of member names, e.g. ["End Session.vi","Run Transaction.vi"]""")]
        string itemNames,
        [Description("public, private, protected (classes only) or community")] string scope,
        [Description("""
            The .lvproj whose folder is searched for callers outside the owner, and which LabVIEW's
            route opens. Omitted: the project in the owner's folder or up to three above it.
            """)]
        string? projectPath = null,
        [Description(HousekeepingHelpers.CheckUnsavedDescription)] bool checkUnsaved = true,
        [Description("Local budget in seconds")] int timeoutSeconds = 120,
        [Description("""
            Omit for the default: the file, or VI Server when LabVIEW holds the class. "file" refuses a
            held owner; "labview" always goes through VI Server (a .lvclass only).
            """)]
        string? route = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(async () =>
        {
            if (route is { Length: > 0 } && route != OwnerDescriptionTools.FileRoute && route != OwnerDescriptionTools.LabViewRoute)
                return Json.Error("badArguments", $"route '{route}' is not known: \"file\" or \"labview\" (omit for the default).");
            var plan = Plan(ownerPath, itemNames, scope);
            if (plan.Refusal is not null) return plan.Refusal;
            var owner = plan.Owner!;
            if (route == OwnerDescriptionTools.LabViewRoute && !owner.IsClass)
                return Json.Error("badArguments", "route \"labview\" covers a .lvclass; a .lvlib is written in the file.");
            var project = projectPath is { Length: > 0 } ? Path.GetFullPath(projectPath) : NearestProject(owner.Path);
            if (projectPath is { Length: > 0 } && !File.Exists(project))
                return Json.Error("projectMissing", $"No .lvproj at '{project}'.", new { projectPath = project });

            if (plan.ToSet.Count == 0)
                return Json.Document(new JsonObject
                {
                    ["ok"] = true, ["ownerPath"] = owner.Path, ["scope"] = plan.Scope,
                    ["changed"] = new JsonArray(), ["alreadySet"] = Names(plan.AlreadySet),
                    ["note"] = "Every member carries that scope already, so nothing was written.",
                });

            // A PRIVATE DYNAMIC-DISPATCH METHOD IS BROKEN BY LabVIEW ("Dynamic dispatch VIs cannot
            // be in private scope"), and every caller with it: asked from the members' own panes
            var unread = new List<string>();
            if (owner.IsClass && plan.Code == 2)
            {
                var dynamic = new List<string>();
                var bundle = PyLabview.Locate();
                foreach (var item in plan.ToSet.Select(n => owner.Item(n)!).Where(i => IsVi(i.Name)))
                {
                    var facts = bundle is null || item.ResolvedPath is not { } vi ? null
                        : await PaneDispatch.ReadAsync(bundle, vi, Rpc.ClampToolWait(timeoutSeconds), ct);
                    if (facts?.DynamicDispatch is true) dynamic.Add(item.Name);
                    else if (facts?.DynamicDispatch is null) unread.Add(item.Name);
                }
                if (dynamic.Count > 0)
                    return Json.Error("dynamicCannotBePrivate",
                        string.Join(", ", dynamic) + " has a dynamic dispatch terminal, and LabVIEW does not allow " +
                        "a private one: the method and every caller would be broken. Nothing was written. Make it " +
                        "static first (the class terminals' connection= in its AIXML), or use protected.",
                        new { ownerPath = owner.Path, members = dynamic });
            }

            var callers = project is null ? new JsonObject() : OutsideCallers(project, owner, plan.ToSet);
            if (plan.Code == 2 && callers.Count > 0)
                return Json.Error("hasCallers",
                    "VIs outside the owner call a member that would become private - `callers` names them per " +
                    "member. LabVIEW would load them broken. Nothing was written. Leave those members public, or " +
                    "take the calls out first.", new JsonObject { ["ownerPath"] = owner.Path, ["callers"] = callers });

            JsonObject? skipped = null;
            List<string> refreshed = [];
            string answer;
            if (route != OwnerDescriptionTools.LabViewRoute)
            {
                var guard = await new OwnerMemoryGuard().CheckAsync(owner, timeoutSeconds, ct);
                if (!guard.Held)
                {
                    answer = WriteFile(owner, plan, guard.Check);
                    // LabVIEW serves a caller it checked before with the OLD scope while the caller's file
                    // is unchanged, in memory or not: its write time is moved on, never its content
                    refreshed = JsonNode.Parse(answer)?["ok"]?.GetValue<bool>() is true
                        ? [.. callers.SelectMany(c => c.Value!.AsArray()).Select(c => c!.GetValue<string>())
                              .Distinct(StringComparer.OrdinalIgnoreCase).Where(StaleLoads.Refresh)] : [];
                    return Finish(answer);
                }
                if (route == OwnerDescriptionTools.FileRoute || !owner.IsClass)
                    return Json.Error("ownerInMemory",
                        guard.Reason + " Its next save would write the old scope back, so nothing was written. " +
                        "Close the project and call again.", new { ownerPath = owner.Path });
                skipped = new JsonObject { ["reason"] = "ownerInMemory", ["detail"] = guard.Reason };
            }
            answer = await ThroughLabViewAsync(owner, plan, projectPath, checkUnsaved, timeoutSeconds, ct);
            answer = await new OwnerMemoryGuard().WithoutProjectAsync(answer, owner, route, projectPath, check =>
            {
                skipped = null;
                return WriteFile(owner, plan, check);
            }, timeoutSeconds, ct);
            return Finish(answer);

            string Finish(string text)
            {
                if (JsonNode.Parse(text) is not JsonObject o || o["ok"]?.GetValue<bool>() is not true && o["errorKind"] is not null)
                    return text;
                if (skipped is not null) o["fileRouteSkipped"] = skipped;
                if (callers.Count > 0 && plan.Code != 1) o["outsideCallers"] = callers;
                if (refreshed.Count > 0) o["callersTimeMoved"] = Names(refreshed);
                if (project is null)
                    o["callersNotChecked"] = "No project was given and none lies in the owner's folder or up to three " +
                        "above it, so callers outside the owner were not looked for. Check them with lvai_exec_state - one this " +
                        "LabVIEW session loaded before keeps showing the old scope until LabVIEW restarts.";
                if (unread.Count > 0) o["dispatchNotRead"] = Names(unread);
                return Json.Document(o);
            }
        }));

    /// <summary>What a call will do, settled from the owner file alone - or why it will not.</summary>
    internal sealed record ScopePlan(string? Refusal, OwnerFile? Owner, string Scope, int Code,
                                     IReadOnlyList<string> ToSet, IReadOnlyList<string> AlreadySet);

    internal static ScopePlan Plan(string ownerPath, string itemNames, string scope)
    {
        static ScopePlan Refuse(string answer) => new(answer, null, "", 0, [], []);
        if (string.IsNullOrWhiteSpace(ownerPath)) return Refuse(Json.Error("badArguments", "ownerPath is empty."));
        var path = Path.GetFullPath(ownerPath);
        if (!path.EndsWith(".lvclass", StringComparison.OrdinalIgnoreCase)
            && !path.EndsWith(".lvlib", StringComparison.OrdinalIgnoreCase))
            return Refuse(Json.Error("notAClassOrLibrary", $"'{path}' is neither a .lvclass nor a .lvlib.", new { ownerPath = path }));
        if (!File.Exists(path)) return Refuse(Json.Error("ownerMissing", $"No file at '{path}'.", new { ownerPath = path }));
        var word = (scope ?? "").Trim().ToLowerInvariant();
        var code = Array.IndexOf(ScopeWords, word) + 1;
        if (code == 0)
            return Refuse(Json.Error("badArguments", $"scope '{scope}' is not known: {string.Join(", ", ScopeWords)}."));

        List<string> wanted;
        OwnerFile owner;
        IReadOnlyDictionary<string, int> now;
        try
        {
            wanted = FolderTools.ParseNames(itemNames);
            owner = OwnerFile.Read(path);
            now = OwnerXmlEdit.Scopes(OwnerXmlEdit.Load(path).Content);
        }
        catch (Exception e) when (e is ArgumentException or JsonException)
        {
            return Refuse(Json.Error("badArguments", e.Message, new { itemNames }));
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException or FormatException)
        {
            return Refuse(Json.Error("ownerUnreadable", $"'{path}' could not be read: {e.Message}", new { ownerPath = path }));
        }
        if (code == 3 && !owner.IsClass)
            return Refuse(Json.Error("badArguments", "protected is a scope of class members only; a .lvlib has public, private and community."));

        var toSet = new List<string>();
        var already = new List<string>();
        foreach (var name in wanted)
        {
            if (owner.Item(name) is not { } item)
                return Refuse(Json.Error("itemNotInOwner", $"'{Path.GetFileName(path)}' has no member called '{name}'.",
                    new { ownerPath = path, item = name, members = owner.Items.Where(i => IsMember(i.Type)).Select(i => i.Name).ToArray() }));
            if (!IsMember(item.Type))
                return Refuse(Json.Error("itemTypeNotSupported", $"'{item.Name}' is a {item.Type} item; its scope is not set by this call.",
                    new { item = item.Name, type = item.Type }));
            if (item.ParentType == "Property Definition")
                return Refuse(Json.Error("itemInPropertyDefinition",
                    $"'{item.Name}' is an accessor inside the property definition '{item.ParentName}'; a scope of its own there is not measured.",
                    new { item = item.Name, propertyDefinition = item.ParentName }));
            if (toSet.Contains(item.Name) || already.Contains(item.Name))
                return Refuse(Json.Error("badArguments", $"itemNames names '{item.Name}' twice."));
            (now.GetValueOrDefault(item.Name, 1) == code ? already : toSet).Add(item.Name);
        }
        return new ScopePlan(null, owner, word, code, toSet, already);
    }

    private static bool IsMember(string type) => type is "VI" or "LVClass" or "Library";

    private static bool IsVi(string name) =>
        name.EndsWith(".vi", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".vim", StringComparison.OrdinalIgnoreCase);

    internal static string? NearestProject(string path)
    {
        if (AixmlTools.NearestProjectFolder(path) is not { } folder) return null;
        var projects = Directory.GetFiles(folder, "*.lvproj");
        return projects.Length > 0 ? projects[0] : null;
    }

    /// <summary>
    /// Per member, the VIs OUTSIDE the owner that link to it by path. The owner's own members, and
    /// those of a class or library it lists, may use a private member and are left out. For a class
    /// or library member the callers of ITS members count.
    /// </summary>
    internal static JsonObject OutsideCallers(string projectPath, OwnerFile owner, IReadOnlyList<string> items)
    {
        var inside = Contents(owner.Path);
        var found = new JsonObject();
        foreach (var name in items)
        {
            if (owner.Item(name)?.ResolvedPath is not { } target) continue;
            var targets = target.EndsWith(".lvclass", StringComparison.OrdinalIgnoreCase)
                          || target.EndsWith(".lvlib", StringComparison.OrdinalIgnoreCase)
                ? [target, .. Contents(target)] : new List<string> { target };
            var scan = CallerScan.Find(projectPath, targets, inside, [], [".vi", ".vim", ".ctl"]);
            var callers = scan.InProject.Concat(scan.NotInProject).Concat(scan.Protected).ToList();
            if (callers.Count > 0) found[name] = Names(callers);
        }
        return found;
    }

    /// <summary>Every member file of an owner, those of the classes and libraries it lists included.</summary>
    internal static List<string> Contents(string ownerPath)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var open = new Queue<string>([ownerPath]);
        while (open.Count > 0)
        {
            OwnerFile file;
            try { file = OwnerFile.Read(open.Dequeue()); }
            catch (Exception e) when (e is IOException or System.Xml.XmlException or UnauthorizedAccessException) { continue; }
            foreach (var item in file.Items)
                if (item.ResolvedPath is { } p && files.Add(p) && File.Exists(p) && item.Type is "LVClass" or "Library")
                    open.Enqueue(p);
        }
        return [.. files];
    }

    /// <summary>The scopes written into the owner file, verified from it; on a mismatch the old bytes go back.</summary>
    internal static string WriteFile(OwnerFile owner, ScopePlan plan, string memoryCheck)
    {
        var path = owner.Path;
        byte[] original;
        try
        {
            original = File.ReadAllBytes(path);
            var text = OwnerXmlEdit.Load(path);
            var edited = text with { Content = OwnerXmlEdit.SetScope(text.Content, plan.ToSet, plan.Code, owner.IsClass) };
            System.Xml.Linq.XDocument.Parse(edited.Content);
            File.WriteAllBytes(path, OwnerXmlEdit.Bytes(edited));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or System.Xml.XmlException)
        {
            return Json.Error("writeFailed", $"The scope could not be written into the file: {e.Message}",
                              new { ownerPath = path, route = OwnerDescriptionTools.FileRoute });
        }
        var answer = Verified(owner, plan);
        if (answer["ok"]!.GetValue<bool>() is false) File.WriteAllBytes(path, original);
        answer["route"] = OwnerDescriptionTools.FileRoute;
        answer["memoryCheck"] = memoryCheck;
        answer["note"] = answer["ok"]!.GetValue<bool>()
            ? "Written into the owner file with no LabVIEW and verified from it. LabVIEW enforces it when it next loads the class."
            : "The written file did not read back as asked; the old file was put back.";
        return Json.Document(answer);
    }

    /// <summary>The answer read from the saved owner: each member's scope, and no member lost.</summary>
    private static JsonObject Verified(OwnerFile before, ScopePlan plan)
    {
        var saved = OwnerFile.Read(before.Path);
        var scopes = OwnerXmlEdit.Scopes(OwnerXmlEdit.Load(before.Path).Content);
        var wrong = plan.ToSet.Where(n => scopes.GetValueOrDefault(n, 1) != plan.Code).ToList();
        var lost = before.Items.Select(i => i.Name).Where(n => saved.Item(n) is null).ToList();
        return new JsonObject
        {
            ["ok"] = wrong.Count == 0 && lost.Count == 0,
            ["ownerPath"] = before.Path,
            ["scope"] = plan.Scope,
            ["changed"] = Names(plan.ToSet),
            ["alreadySet"] = Names(plan.AlreadySet),
            ["notSet"] = wrong.Count > 0 ? Names(wrong) : null,
            ["membersLost"] = lost.Count > 0 ? Names(lost) : null,
        };
    }

    /// <summary>LabVIEW's route: Set Source Scope per member and one class save, all or nothing.</summary>
    private static async Task<string> ThroughLabViewAsync(OwnerFile owner, ScopePlan plan, string? projectPath,
        bool checkUnsaved, int timeoutSeconds, CancellationToken ct)
    {
        var helpers = new HousekeepingHelpers();
        var steps = new JsonArray();
        var (helperVi, _, failure) = await helpers.EnsureAsync(ClassHelper, timeoutSeconds, ct);
        if (failure is not null) return failure;
        if (projectPath is { Length: > 0 })
        {
            var (opened, openFailure) = await helpers.OpenProjectAsync(projectPath, timeoutSeconds, ct);
            steps.Add(new JsonObject { ["step"] = "openProject", ["answer"] = opened?.DeepClone() });
            if (openFailure is not null) return openFailure;
        }
        var (values, helperError) = await helpers.RunAsync(helperVi!, new()
        {
            ["owner path"] = owner.Path,
            ["item names"] = DqmhFrameTools.StringArrayXml("item names", plan.ToSet),
            ["item type"] = "VI",
            ["scope"] = plan.Code.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["check unsaved"] = checkUnsaved ? "true" : "false",
        }, timeoutSeconds, ct);
        if (values is null || values.Count == 0)
            return Json.Error("helperDidNotAnswer", "The helper returned no values" + (helperError is null ? "." : $": {helperError}"),
                new { helperViPath = helperVi, steps });
        if (HousekeepingHelpers.FirstFailure(values, "project error") is { } hop)
            return HousekeepingHelpers.ProjectHopFailure(hop.Code, hop.Source, steps);
        if (HousekeepingHelpers.FirstFailure(values, "open error") is { } open)
            return Json.Error("ownerOpenFailed", $"Opening the class failed with Error {open.Code}. Nothing was changed.",
                new { ownerPath = owner.Path, errorCode = open.Code, errorSource = open.Source, steps });
        if (HousekeepingHelpers.IsTrue(values, "unsaved"))
            return Json.Error("ownerHasUnsavedChanges",
                $"'{Path.GetFileName(owner.Path)}' carries unsaved changes in LabVIEW, and its Save would write those " +
                "too - so nothing was changed. Save or revert it in the IDE, then call again.", new { ownerPath = owner.Path, steps });
        var indices = HousekeepingHelpers.Strings(values, "item indices");
        var notFound = plan.ToSet.Where((_, i) => i >= indices.Count || indices[i] == "-1").ToList();
        if (notFound.Count > 0)
            return Json.Error("itemsNotFoundByLabview",
                "LabVIEW does not list " + string.Join(", ", notFound) + " in the class, although the file does - so " +
                "NOTHING was changed.", new { ownerPath = owner.Path, notFound, steps });
        if (HousekeepingHelpers.FirstFailure(values, "save error", "error out") is { } stage)
            return Json.Error("scopeOrSaveFailed",
                $"The helper stopped at '{stage.Stage}' with Error {stage.Code}; the class was not saved if a scope failed.",
                new { ownerPath = owner.Path, errorCode = stage.Code, errorSource = stage.Source,
                      scopeCodes = HousekeepingHelpers.Strings(values, "scope codes"), steps });
        var answer = Verified(owner, plan);
        answer["route"] = OwnerDescriptionTools.LabViewRoute;
        answer["steps"] = steps;
        answer["note"] = answer["ok"]!.GetValue<bool>()
            ? "Set and saved through LabVIEW, verified from the saved class."
            : "The helper reported no error, but the saved class does not read back as asked. Treat this as a failure.";
        return Json.Document(answer);
    }

    private static JsonArray Names(IEnumerable<string> names) => new([.. names.Select(n => (JsonNode)n)]);
}
