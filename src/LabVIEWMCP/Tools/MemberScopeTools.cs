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
        Title = "Set the access scope of class or library members, and the friends list")]
    [Description("""
        Class: sets the ACCESS SCOPE - public, private, protected, community - of members ONE
        .lvclass or .lvlib lists already. Only the owner file changes; no VI is rewritten.
        `friends` adds to the owner's FRIENDS LIST, `removeFriends` takes out: only friends may use a
        COMMUNITY member, so community with no friend locks out every caller outside (`friendsMissing`).
        The friends list is written in the FILE only (`ownerInMemory` where LabVIEW holds the owner).
        DEFAULT the FILE route, no LabVIEW and no project (a pinned save version kept). LabVIEW's
        route where LabVIEW holds a CLASS (`fileRouteSkipped`; the project open and active,
        projectPath opens it); a held .lvlib is refused (`ownerInMemory`) - close the project.
        REFUSED with nothing written: a non-member, the private data control, a folder, an accessor
        inside a property definition; protected in a .lvlib; a private or community DYNAMIC-DISPATCH
        method (`dynamicCannotBePrivate`, `dynamicCannotBeCommunity` - LabVIEW breaks it; make it
        static first or use protected); and
        private while a VI outside the owner under the project's folder calls the member
        (`hasCallers` names them - they would load broken).
        For protected and community such callers are only reported (`outsideCallers`): a child
        class's or a friend's stay legal. An override must keep the scope of the method it
        overrides. `callersTimeMoved`: callers whose WRITE TIME alone was moved on, because LabVIEW
        otherwise serves the copy it checked under the old scope. Verified from the saved file.
        """)]
    public async Task<string> SetMemberScopeAsync(
        [Description("Absolute path to the .lvclass or .lvlib")] string ownerPath,
        [Description("""JSON array of member names, e.g. ["End Session.vi","Run Transaction.vi"]; [] to change friends only""")]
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
        [Description("""
            JSON array of absolute paths that become friends of the owner: a .lvlib or .lvclass (all its
            members may then use community ones) or a single .vi, e.g. ["C:\\p\\Tests\\Unit Tests.lvlib"].
            Add a class or VI AFTER it joined its library: the entry carries the qualified name.
            """)]
        string? friends = null,
        [Description("JSON array of listed friends to take out, each its name as listed or its absolute path")]
        string? removeFriends = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(async () =>
        {
            if (route is { Length: > 0 } && route != OwnerDescriptionTools.FileRoute && route != OwnerDescriptionTools.LabViewRoute)
                return Json.Error("badArguments", $"route '{route}' is not known: \"file\" or \"labview\" (omit for the default).");
            var plan = Plan(ownerPath, itemNames, scope, friends, removeFriends);
            if (plan.Refusal is not null) return plan.Refusal;
            var owner = plan.Owner!;
            if (route == OwnerDescriptionTools.LabViewRoute && !owner.IsClass)
                return Json.Error("badArguments", "route \"labview\" covers a .lvclass; a .lvlib is written in the file.");
            var project = projectPath is { Length: > 0 } ? Path.GetFullPath(projectPath) : NearestProject(owner.Path);
            if (projectPath is { Length: > 0 } && !File.Exists(project))
                return Json.Error("projectMissing", $"No .lvproj at '{project}'.", new { projectPath = project });

            if (route == OwnerDescriptionTools.LabViewRoute && plan.ChangesFriends)
                return Json.Error("badArguments", "The friends list is written in the file only; leave route out.");
            if (plan.ToSet.Count == 0 && !plan.ChangesFriends)
                return Json.Document(new JsonObject
                {
                    ["ok"] = true, ["ownerPath"] = owner.Path, ["scope"] = plan.Scope,
                    ["changed"] = new JsonArray(), ["alreadySet"] = Names(plan.AlreadySet),
                    ["friends"] = FriendNames(plan.FriendsNow),
                    ["friendsMissing"] = plan.Code == 4 && plan.FriendsNow.Count == 0 ? FriendsMissing : null,
                    ["note"] = "Every member carries that scope already" +
                        (plan.FriendsAsked ? " and the friends list is as asked" : "") + ", so nothing was written.",
                });

            // A PRIVATE OR COMMUNITY DYNAMIC-DISPATCH METHOD IS BROKEN BY LabVIEW ("Dynamic dispatch VIs
            // cannot be in private scope", "... in community scope", the second measured 2026-12-26),
            // and every caller with it, friends too: asked from the members' own panes
            var unread = new List<string>();
            if (owner.IsClass && (plan.Code is 2 or 4))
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
                    return Json.Error(plan.Code == 2 ? "dynamicCannotBePrivate" : "dynamicCannotBeCommunity",
                        string.Join(", ", dynamic) + " has a dynamic dispatch terminal, and LabVIEW does not allow " +
                        $"a {plan.Scope} one: the method and every caller would be broken. Nothing was written. Make it " +
                        "static first (the class terminals' connection= in its AIXML), or use protected.",
                        new { ownerPath = owner.Path, members = dynamic });
            }

            // a changed friends list changes what the callers of every community member may do
            var affected = plan.ChangesFriends ? [.. plan.ToSet.Union(plan.Community)] : plan.ToSet;
            var callers = project is null ? new JsonObject() : OutsideCallers(project, owner, affected);
            var toSetCallers = new JsonObject([.. callers.Where(c => plan.ToSet.Contains(c.Key))
                .Select(c => KeyValuePair.Create(c.Key, c.Value?.DeepClone()))]);
            if (plan.Code == 2 && toSetCallers.Count > 0)
                return Json.Error("hasCallers",
                    "VIs outside the owner call a member that would become private - `callers` names them per " +
                    "member. LabVIEW would load them broken. Nothing was written. Leave those members public, or " +
                    "take the calls out first.", new JsonObject { ["ownerPath"] = owner.Path, ["callers"] = toSetCallers });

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
                if (route == OwnerDescriptionTools.FileRoute || !owner.IsClass || plan.ChangesFriends)
                    return Json.Error("ownerInMemory",
                        guard.Reason + " Its next save would write the old " + (plan.ChangesFriends ? "friends list" : "scope") +
                        " back, so nothing was written. " +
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
                if (toSetCallers.Count > 0 && plan.Code != 1) o["outsideCallers"] = toSetCallers;
                if (plan.Code == 4 && plan.ToSet.Count > 0 && OwnerXmlEdit.Friends(OwnerXmlEdit.Load(owner.Path).Content).Count == 0)
                    o["friendsMissing"] = FriendsMissing;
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
                                     IReadOnlyList<string> ToSet, IReadOnlyList<string> AlreadySet)
    {
        internal IReadOnlyList<OwnerXmlEdit.Friend> FriendsNow { get; init; } = [];
        internal IReadOnlyList<OwnerXmlEdit.Friend> AddFriends { get; init; } = [];
        internal IReadOnlyList<string> RemoveFriends { get; init; } = [];
        internal IReadOnlyList<string> Community { get; init; } = [];
        internal bool FriendsAsked { get; init; }
        internal bool ChangesFriends => AddFriends.Count > 0 || RemoveFriends.Count > 0;
    }

    private const string FriendsMissing =
        "The owner lists no friends, so LabVIEW lets NO caller outside it use a community member. Name them with `friends`.";

    private static JsonArray FriendNames(IEnumerable<OwnerXmlEdit.Friend> friends) => Names(friends.Select(f => f.Name));

    internal static ScopePlan Plan(string ownerPath, string itemNames, string scope, string? friends = null, string? removeFriends = null)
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
        IReadOnlyList<OwnerXmlEdit.Friend> listed;
        List<string> befriend, unfriend;
        var friendsAsked = !string.IsNullOrWhiteSpace(friends) || !string.IsNullOrWhiteSpace(removeFriends);
        try
        {
            befriend = string.IsNullOrWhiteSpace(friends) ? [] : FolderTools.ParseNames(friends, "friends");
            unfriend = string.IsNullOrWhiteSpace(removeFriends) ? [] : FolderTools.ParseNames(removeFriends, "removeFriends");
            wanted = friendsAsked && (itemNames ?? "").Replace(" ", "") is "" or "[]" ? [] : FolderTools.ParseNames(itemNames);
            owner = OwnerFile.Read(path);
            var text = OwnerXmlEdit.Load(path).Content;
            now = OwnerXmlEdit.Scopes(text);
            listed = OwnerXmlEdit.Friends(text);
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

        // ---- the friends list
        var add = new List<OwnerXmlEdit.Friend>();
        foreach (var file in befriend)
        {
            if (!Path.IsPathFullyQualified(file))
                return Refuse(Json.Error("badArguments", $"friends names '{file}', which is no absolute path."));
            var full = Path.GetFullPath(file);
            var type = Path.GetExtension(full).ToLowerInvariant() switch
            {
                ".lvlib" or ".lvclass" => "Friended Library",
                ".vi" => "Friended VI",
                _ => null,
            };
            if (type is null)
                return Refuse(Json.Error("badArguments", $"friends names '{full}': a friend is a .lvlib, a .lvclass or a .vi."));
            if (!File.Exists(full))
                return Refuse(Json.Error("friendMissing", $"No file at '{full}'.", new { friend = full }));
            if (string.Equals(full, path, StringComparison.OrdinalIgnoreCase) || owner.ItemAt(full) is { } item && !IsFriend(item.Type))
                return Refuse(Json.Error("badArguments", $"'{full}' is the owner or one of its members, which may use a community member already."));
            if (FriendUrl(path, full) is not { } url)
                return Refuse(Json.Error("friendSpelling", $"How LabVIEW names a friend at '{full}' was not measured.", new { friend = full }));
            string name;
            try { name = FriendName(full); }
            catch (Exception e) when (e is IOException or System.Xml.XmlException or InvalidDataException)
            {
                return Refuse(Json.Error("friendUnreadable", $"'{full}' could not be read: {e.Message}", new { friend = full }));
            }
            var friend = new OwnerXmlEdit.Friend(name, type, url);
            if (listed.Contains(friend) || add.Contains(friend)) continue;
            add.Add(friend);
        }
        var remove = new List<string>();
        foreach (var name in unfriend)
        {
            var asUrl = Path.IsPathFullyQualified(name) ? FriendUrl(path, Path.GetFullPath(name)) : null;
            var hit = listed.FirstOrDefault(f => asUrl is null ? string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)
                                                              : string.Equals(f.Url, asUrl, StringComparison.OrdinalIgnoreCase));
            if (hit is null)
                return Refuse(Json.Error("notAFriend", $"'{Path.GetFileName(path)}' lists no friend '{name}'.",
                    new { ownerPath = path, friends = listed.Select(f => f.Name).ToArray() }));
            if (add.Any(f => string.Equals(f.Url, hit.Url, StringComparison.OrdinalIgnoreCase)))
                return Refuse(Json.Error("badArguments", $"'{name}' is in friends and in removeFriends."));
            if (!remove.Contains(hit.Name)) remove.Add(hit.Name);
        }
        return new ScopePlan(null, owner, word, code, toSet, already)
        {
            FriendsNow = listed, AddFriends = add, RemoveFriends = remove, FriendsAsked = friendsAsked,
            Community = [.. owner.Items.Where(i => IsMember(i.Type) && now.GetValueOrDefault(i.Name, 1) == 4).Select(i => i.Name)],
        };
    }

    /// <summary>
    /// A friend's qualified name: a library by its file name, a class or VI with the libraries that
    /// own it (`Actor Framework.lvlib:Stop Msg.lvclass:Do.vi`), read from the file itself.
    /// </summary>
    private static string FriendName(string path) =>
        path.EndsWith(".lvclass", StringComparison.OrdinalIgnoreCase) ? LvClass.QualifiedName(path)
        : path.EndsWith(".vi", StringComparison.OrdinalIgnoreCase)
            ? string.Join(':', [.. ViFile.Owners(path), Path.GetFileName(path)])
            : Path.GetFileName(path);

    private static bool IsFriend(string type) => type is "Friends List" or "Friended Library" or "Friended VI";

    private static string? FriendUrl(string ownerPath, string friendPath) => NewClassFile.ParentUrl(ownerPath, friendPath);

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
        // a dynamic dispatch call links the class's file and names the method, never the method's file
        var users = owner.IsClass
            ? CallerScan.Find(projectPath, [owner.Path], inside, [], [".vi", ".vim", ".ctl"]) : new CallerScan.Result([], [], []);
        foreach (var name in items)
        {
            if (owner.Item(name)?.ResolvedPath is not { } target) continue;
            var targets = target.EndsWith(".lvclass", StringComparison.OrdinalIgnoreCase)
                          || target.EndsWith(".lvlib", StringComparison.OrdinalIgnoreCase)
                ? [target, .. Contents(target)] : new List<string> { target };
            var scan = CallerScan.Find(projectPath, targets, inside, [], [".vi", ".vim", ".ctl"]);
            var callers = scan.InProject.Concat(scan.NotInProject).Concat(scan.Protected)
                .Union(users.InProject.Concat(users.NotInProject).Concat(users.Protected)
                            .Where(f => ViFile.LinksMember(f, Path.GetFileName(owner.Path), name)), StringComparer.OrdinalIgnoreCase)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
            if (callers.Count > 0) found[name] = Names(callers);
        }
        return found;
    }

    /// <summary>Every member file of an owner, those of the classes and libraries it lists included; its friends are none.</summary>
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
                if (!IsFriend(item.Type) && item.ResolvedPath is { } p && files.Add(p) && File.Exists(p) && item.Type is "LVClass" or "Library")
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
            var content = OwnerXmlEdit.SetScope(text.Content, plan.ToSet, plan.Code, owner.IsClass);
            if (plan.ChangesFriends) content = OwnerXmlEdit.ChangeFriends(content, plan.AddFriends, plan.RemoveFriends);
            var edited = text with { Content = content };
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
        var text = OwnerXmlEdit.Load(before.Path).Content;
        var scopes = OwnerXmlEdit.Scopes(text);
        var friends = OwnerXmlEdit.Friends(text);
        var friendsWrong = !plan.AddFriends.All(friends.Contains) ||
                           plan.RemoveFriends.Any(r => friends.Any(f => string.Equals(f.Name, r, StringComparison.OrdinalIgnoreCase)));
        var wrong = plan.ToSet.Where(n => scopes.GetValueOrDefault(n, 1) != plan.Code).ToList();
        var lost = before.Items.Where(i => !IsFriend(i.Type))
            .Select(i => i.Name).Where(n => saved.Item(n) is null).ToList();
        return new JsonObject
        {
            ["ok"] = wrong.Count == 0 && lost.Count == 0 && !friendsWrong,
            ["ownerPath"] = before.Path,
            ["scope"] = plan.Scope,
            ["changed"] = Names(plan.ToSet),
            ["alreadySet"] = Names(plan.AlreadySet),
            ["friends"] = plan.FriendsAsked || plan.Code == 4 ? FriendNames(friends) : null,
            ["friendsAdded"] = plan.AddFriends.Count > 0 ? FriendNames(plan.AddFriends) : null,
            ["friendsRemoved"] = plan.RemoveFriends.Count > 0 ? Names(plan.RemoveFriends) : null,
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
