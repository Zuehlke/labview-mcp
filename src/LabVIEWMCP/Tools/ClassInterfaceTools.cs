// Add or remove the interfaces of a class that already exists: in the file, or through VI Server.
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// THE INTERFACE LIST OF AN EXISTING CLASS IS WRITABLE: <c>{LV.LVClassLibrary}</c>
/// <c>Write Parent Interfaces</c> (inputs <c>Interfaces</c>, <c>Prompt To Save?</c>) is what NI's
/// own <c>Add Class to Project (path).vi</c> calls. docs/lvclass-interfaces.md said from
/// 2026-08-31 that the link was settable at creation only, because the one route looked at was
/// <c>CLSUIP_ChangeInterfaceInheritance.vi</c>, a modal dialog; a class that needed an interface
/// later was deleted and rebuilt. Measured 2026-11-27 on LabVIEW 2026: an interface written onto a
/// class WITH members and private data (a Message child with its Do.vi), the link in the saved
/// file, the members kept, the override created afterwards and both VIs at execState 1 read cold;
/// an empty list takes the link out again.
///
/// THE FILE ROUTE is the default since 2026-12-24: LabVIEW's save after that method changes the
/// <c>Parent Libraries</c> item alone - not the class's version, not its history
/// (docs/lvclass-interfaces.md) - so the item is written as it writes it, with no LabVIEW.
///
/// The VI Server method REPLACES the list, so the helper (scripts/lvai_set_class_interfaces.xml) is handed
/// the complete new one: what the file lists, minus what is removed, plus what is added. That is
/// why an interface link that cannot be opened refuses the call - it could not be kept.
/// </summary>
[McpServerToolType]
internal sealed class ClassInterfaceTools
{
    internal const string Helper = "lvai_set_class_interfaces";

    [McpServerTool(Name = "lvai_set_class_interfaces", Destructive = true, OpenWorld = true,
        Title = "Add or remove interfaces on an existing class")]
    [Description("""
        Class: ADDS interfaces to, or REMOVES them from, a class (or interface) that ALREADY
        EXISTS - members, private data and parent class stay. MUTATING. Written INTO THE FILE with
        no LabVIEW and no project, the pinned save version kept; VI Server's `Write Parent
        Interfaces` where that does not fit (`fileRouteSkipped`, e.g. LabVIEW holds the class) -
        that route needs a project open and active: pass projectPath and it is opened. Use it
        instead of deleting and recreating a class that should implement one more interface.
        Refused from the files on either route: a path that is not an interface, an interface to
        remove that the class does not list, an existing interface link that cannot be opened.
        Verified from the saved .lvclass (`interfaces`). AFTER AN ADD the class owes an override
        per dynamic interface method: `missingInterfaceOverrides` names them - until each exists
        EVERY member of the class is broken. Create each with lvai_create_override
        (parentMethod "<Interface>.lvclass:<Method>.vi"), then read the class cold with
        lvai_exec_state. docs/lvclass-interfaces.md.
        """)]
    public async Task<string> SetClassInterfacesAsync(
        [Description(@"Absolute path to the .lvclass to change")] string classPath,
        [Description("Interfaces to ADD, one absolute .lvclass path per line; each must be an interface.")]
        string? addInterfaces = null,
        [Description("""
            Interfaces to REMOVE, one per line: the .lvclass path or the name the class lists
            ("Lever.lvclass"). The class's overrides of its methods stay, as ordinary methods.
            """)]
        string? removeInterfaces = null,
        [Description("""
            The .lvproj, for LabVIEW's route, which opens it; the file route opens nothing. Pass it when
            LabVIEW may hold the class.
            """)]
        string? projectPath = null,
        [Description("Local budget in seconds")] int timeoutSeconds = 300,
        [Description(ClassFileRoute.EditRouteDescription)] string? route = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(async () =>
        {
            var (plan, refusal) = Plan(classPath, addInterfaces, removeInterfaces);
            if (refusal is not null) return refusal;
            if (!plan!.Changes)
                return Json.Document(new JsonObject
                {
                    ["ok"] = true,
                    ["changed"] = false,
                    ["classPath"] = plan.ClassPath,
                    ["interfaces"] = Names(plan.After),
                    ["alreadyLinked"] = Names(plan.AlreadyLinked),
                    ["note"] = "The class already lists exactly these interfaces; nothing was written.",
                });
            if (projectPath is { Length: > 0 } && !File.Exists(projectPath))
                return Json.Error("badArguments", $"No .lvproj at projectPath '{projectPath}'.");
            if (route is { Length: > 0 } && !ClassTools.IsRoute(route))
                return Json.Error("badArguments", $"route '{route}' is neither \"file\" nor \"labview\".");
            route = route?.Trim().ToLowerInvariant();
            var stopwatch = Stopwatch.StartNew();
            var steps = new JsonArray();
            JsonObject? skipped = null;
            if (route != "labview")
            {
                var (written, kind, detail) = await WriteInFileAsync(plan, timeoutSeconds, ct);
                if (written is not null)
                {
                    steps.Add((JsonNode)written);
                    return await AnswerAsync(plan, OwnerDescriptionTools.FileRoute, null, null, null, steps, stopwatch, timeoutSeconds, ct);
                }
                if (route == OwnerDescriptionTools.FileRoute) return Json.Error("fileRouteRefused", $"{kind}: {detail}");
                skipped = new JsonObject { ["reason"] = kind, ["detail"] = detail };
            }
            if (StatusTools.ScriptsDirectory() is not { } scripts)
                return Json.Error("scriptsMissing", "No scripts folder next to the exe.");

            var (project, projectError) = await new AfOverrideTools()
                .EnsureProjectAsync(projectPath, steps, timeoutSeconds, ct);
            if (projectError is not null) return projectError;

            if (await new DqmhHeadless().EnsureWrapperAsync(scripts, Helper, [], project, steps,
                    timeoutSeconds, ct) is { } wrapperError)
                return wrapperError;

            var (values, helperError) = await new DqmhTools().RunDetailedAsync(scripts, Helper, new()
            {
                ["class path"] = plan.ClassPath,
                // pipe-separated with a count, as lvai_create_class.xml takes them: the run helper
                // refuses a line break in a value, and a pipe cannot occur in a Windows path
                ["interface paths"] = string.Join('|', plan.After),
                ["interface count"] = plan.After.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            }, timeoutSeconds, ct);
            if (values is null || helperError is not null)
                return Json.Error("helperFailed", "The interface helper could not run.", new { helperError, steps });

            if (AfOverrideTools.FirstFailedStage(values, Stages) is { } failed)
                return Json.Document(new JsonObject
                {
                    ["ok"] = false,
                    ["failedAtStep"] = failed.Label,
                    ["errorCode"] = AfOverrideTools.StageCode(values, failed.Indicator),
                    ["errorSource"] = AfOverrideTools.StageSource(values, failed.Indicator),
                    ["hint"] = failed.Label == "openClass"
                        ? "LVClass.Open failed. Error 1055 points at no active project."
                        : "Read `errorSource`; the class file is as it was unless `saveClass` is the stage.",
                    ["classPath"] = plan.ClassPath,
                    ["fileRouteSkipped"] = skipped,
                    ["steps"] = steps,
                });
            var opened = int.TryParse(DqmhTools.Scalar(values, "interfaces opened"), out var n) ? n : (int?)null;
            return await AnswerAsync(plan, "labview", skipped, project, opened, steps, stopwatch, timeoutSeconds, ct);
        }));

    /// <summary>What the saved class says after either route, and the overrides it owes now.</summary>
    private static async Task<string> AnswerAsync(InterfacePlan plan, string route, JsonObject? skipped, string? project,
        int? opened, JsonArray steps, Stopwatch stopwatch, int timeoutSeconds, CancellationToken ct)
    {
            // ASK THE FILE: the list LabVIEW saved, each link's kind settled by opening it.
            var saved = LvClass.Read(plan.ClassPath);
            var linked = saved.Interfaces.Select(i => i.ResolvedPath ?? "").ToList();
            var same = linked.Count == plan.After.Count &&
                       plan.After.All(a => linked.Contains(a, StringComparer.OrdinalIgnoreCase));
            var answer = new JsonObject
            {
                ["ok"] = same,
                ["changed"] = true,
                ["route"] = route,
                ["fileRouteSkipped"] = skipped,
                ["classPath"] = plan.ClassPath,
                ["interfaces"] = new JsonArray([.. saved.Interfaces.Select(i => (JsonNode)i.Name)]),
                ["added"] = Names(plan.Added),
                ["removed"] = Names(plan.Removed),
                ["alreadyLinked"] = Names(plan.AlreadyLinked),
                ["interfacesOpened"] = opened,
                ["inheritsFrom"] = saved.BaseClass?.Name,
                ["members"] = saved.Members.Count,
                ["projectPath"] = project,
                ["verifySource"] = "the saved .lvclass - no LabVIEW involved",
            };

            if (same && !saved.IsInterface && plan.Added.Count > 0)
            {
                var bundle = PyLabview.Locate();
                var report = await ExecStateTools.InterfaceOverridesOfClassAsync(saved, async vi => bundle is null
                    ? null
                    : (await PaneDispatch.ReadAsync(bundle, vi, Rpc.ClampToolWait(timeoutSeconds), ct))?.DynamicDispatch);
                foreach (var (key, value) in ExecStateTools.DescribeInterfaceOverrides(report).ToList())
                    if (key != "owningClass") answer[key] = value?.DeepClone();
            }

            var owed = (answer["missingInterfaceOverrides"] as JsonArray)?.Count ?? 0;
            answer["steps"] = steps;
            answer["elapsedMs"] = stopwatch.ElapsedMilliseconds;
            answer["note"] = !same
                ? "The write reported no error but the saved class does not list the interfaces asked " +
                  "for. Treat this as a failure and read `interfaces`."
                : owed > 0
                    ? $"Written and saved. THE CLASS NOW OWES {owed} OVERRIDE(S) (`missingInterfaceOverrides`) " +
                      "and every member is broken until they exist: lvai_create_override with parentMethod " +
                      "\"<Interface>.lvclass:<Method>.vi\" for each, then lvai_exec_state with the project closed."
                    : "Written and saved. Read a member cold with lvai_exec_state (project closed) before " +
                      "trusting it.";
            return Json.Document(answer);
    }

    /// <summary>
    /// The <c>Parent Libraries</c> item written, or (null, kind, detail) when the call is LabVIEW's:
    /// it holds the class, the class is of a form older than that item, or a link's spelling was
    /// not measured. The file is backed up first and put back when it does not read back as asked.
    /// </summary>
    internal static async Task<(JsonObject? Step, string? Kind, string? Detail)> WriteInFileAsync(
        InterfacePlan plan, int timeoutSeconds, CancellationToken ct)
    {
        var path = plan.ClassPath;
        var guard = await new OwnerMemoryGuard().CheckAsync(OwnerFile.Read(path), timeoutSeconds, ct);
        if (guard.Held) return (null, "ownerInMemory", guard.Reason);
        string? backup = null;
        try
        {
            var loaded = OwnerXmlEdit.Load(path);
            // an older file names its one parent in an encoded property, which this edit does not write
            if (loaded.Content.Contains("Name=\"NI.LVClass.ParentClassLinkInfo\"", StringComparison.Ordinal))
                return (null, "parentForm", "the class names its parent in NI.LVClass.ParentClassLinkInfo, the form before LabVIEW 2020's");
            if (System.Text.RegularExpressions.Regex.Match(loaded.Content, "<LVClass\\b[^>]*\\bLVVersion=\"(\\w+)\"") is { Success: true } m &&
                m.Groups[1].Value is var version && string.CompareOrdinal(version, LabViewVersionStamp.Stamp(2020)) < 0)
                return (null, "interfaceTooOld", $"interfaces came with LabVIEW 2020, and the class is saved as {version}");
            var before = LvClass.Read(path);
            var add = new List<(string, string)>();
            foreach (var added in plan.Added)
            {
                if (NewClassFile.ParentUrl(path, added) is not { } url)
                    return (null, "parentSpelling", $"how LabVIEW names a parent at '{added}' was not measured");
                add.Add((LvClass.QualifiedName(added), url));
            }
            var remove = before.Interfaces.Where(i => plan.Removed.Contains(Path.GetFullPath(i.ResolvedPath!), StringComparer.OrdinalIgnoreCase))
                .Select(i => i.Name).ToList();
            var text = OwnerXmlEdit.ChangeParents(loaded.Content, add, remove);
            System.Xml.Linq.XDocument.Parse(text);
            if ((backup = InPlaceEditTools.Backup(path, InPlaceEditTools.BackupFolder())) is null)
                return (null, "backupFailed", "the class file could not be backed up, so it was not written");
            await File.WriteAllBytesAsync(path, OwnerXmlEdit.Bytes(loaded with { Content = text }), ct);

            var after = LvClass.Read(path);
            var linked = after.Interfaces.Select(i => Path.GetFullPath(i.ResolvedPath ?? ".")).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var wrong = !linked.SetEquals(plan.After) ? $"it lists {string.Join(", ", after.Interfaces.Select(i => i.Name))}"
                : after.Members.Count != before.Members.Count ? "a member was lost"
                : after.BaseClass?.Name != before.BaseClass?.Name ? "its parent class changed" : null;
            if (wrong is not null)
            {
                File.Copy(backup, path, overwrite: true);
                return (null, "verifyFailed", wrong + " - the class was put back");
            }
            return (new JsonObject
            {
                ["step"] = "writeInterfaces", ["route"] = OwnerDescriptionTools.FileRoute,
                ["links"] = new JsonArray([.. add.Select(a => (JsonNode)new JsonObject { ["name"] = a.Item1, ["url"] = a.Item2 })]),
                ["savedAs"] = SaveVersions.Of(path), ["backupPath"] = backup, ["memoryCheck"] = guard.Check,
            }, null, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException
                                      or System.Xml.XmlException or InvalidDataException)
        {
            if (backup is not null) try { File.Copy(backup, path, overwrite: true); } catch (IOException) { }
            return (null, "fileRouteFailed", e.Message);
        }
    }

    /// <summary>The helper's stages in diagram order, each with the name a failure reports.</summary>
    internal static readonly (string Indicator, string Label)[] Stages =
    [
        ("class open error", "openClass"),
        ("write interfaces error", "writeInterfaces"),
        ("save class error", "saveClass"),
        ("error out", "closeReferences"),
    ];

    /// <summary>What the call decides from the files: the complete list to write and what changes.</summary>
    internal sealed record InterfacePlan(string ClassPath, IReadOnlyList<string> Before,
        IReadOnlyList<string> After, IReadOnlyList<string> Added, IReadOnlyList<string> Removed,
        IReadOnlyList<string> AlreadyLinked)
    {
        public bool Changes => Added.Count > 0 || Removed.Count > 0;
    }

    /// <summary>The file-level checks. Returns the plan, or the refusal to answer with - never both.</summary>
    internal static (InterfacePlan? Plan, string? Refusal) Plan(string classPath, string? add, string? remove)
    {
        if (string.IsNullOrWhiteSpace(classPath) || !File.Exists(classPath))
            return (null, Json.Error("classNotFound", $"No .lvclass at '{classPath}'."));
        if (string.IsNullOrWhiteSpace(add) && string.IsNullOrWhiteSpace(remove))
            return (null, Json.Error("badArguments",
                "Nothing was asked for: pass addInterfaces and/or removeInterfaces, one .lvclass per line."));

        var full = Path.GetFullPath(classPath);
        LvClass.ClassInfo info;
        try { info = LvClass.Read(full); }
        catch (Exception e) when (e is InvalidDataException or System.Xml.XmlException or IOException)
        {
            return (null, Json.Error("classUnreadable", $"'{full}' could not be read: {e.Message}"));
        }

        // Write Parent Interfaces REPLACES the list, so every link the class has must be one we can
        // hand back. One that does not open may be an interface we would silently drop.
        if (info.ParentLinks.Where(l => l.Kind == LvClass.ParentLink.Unresolved).ToList() is { Count: > 0 } blind)
            return (null, Json.Error("parentLinkUnresolved",
                $"'{info.ClassName}' lists {blind.Count} parent link(s) that cannot be opened, and the " +
                "interface list is written as a whole - an interface among them would be dropped. " +
                "Repair the link first.",
                new JsonObject
                {
                    ["classPath"] = full,
                    ["unresolved"] = new JsonArray([.. blind.Select(l => (JsonNode)$"{l.Name}: {l.ResolvedPath}")]),
                }));

        List<string> toAdd;
        try { toAdd = ClassTools.ParseInterfaceList(add); }
        catch (ArgumentException e) { return (null, Json.Error("badArguments", e.Message)); }

        var before = info.Interfaces.Select(i => Path.GetFullPath(i.ResolvedPath!)).ToList();
        var after = new List<string>(before);
        var removed = new List<string>();
        foreach (var raw in (remove ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var wanted = raw.Trim().Trim('"');
            if (wanted.Length == 0) continue;
            var hit = info.Interfaces.FirstOrDefault(i => Matches(i, wanted));
            if (hit is null)
                return (null, Json.Error("interfaceNotLinked",
                    $"'{info.ClassName}' does not list an interface '{wanted}', so there is nothing to remove.",
                    new JsonObject
                    {
                        ["classPath"] = full,
                        ["interfaces"] = new JsonArray([.. info.Interfaces.Select(i => (JsonNode)i.Name)]),
                    }));
            var path = Path.GetFullPath(hit.ResolvedPath!);
            if (after.RemoveAll(a => string.Equals(a, path, StringComparison.OrdinalIgnoreCase)) > 0)
                removed.Add(path);
        }

        var added = new List<string>();
        var already = new List<string>();
        foreach (var path in toAdd)
        {
            if (string.Equals(path, full, StringComparison.OrdinalIgnoreCase))
                return (null, Json.Error("badArguments", $"'{info.ClassName}' cannot inherit from itself."));
            if (AfOverrideTools.Descends(path, full))
                return (null, Json.Error("inheritanceCycle",
                    $"'{Path.GetFileName(path)}' already inherits from '{info.ClassName}', so the link would be a cycle."));
            if (removed.Contains(path, StringComparer.OrdinalIgnoreCase))
                return (null, Json.Error("badArguments",
                    $"'{Path.GetFileName(path)}' is in both addInterfaces and removeInterfaces."));
            if (after.Contains(path, StringComparer.OrdinalIgnoreCase)) { already.Add(path); continue; }
            after.Add(path);
            added.Add(path);
        }

        return (new InterfacePlan(full, before, after, added, removed, already), null);
    }

    private static bool Matches(LvClass.ParentLink link, string wanted)
    {
        if (wanted.Contains('\\') || wanted.Contains('/'))
            return link.ResolvedPath is { } path && string.Equals(Path.GetFullPath(path),
                Path.GetFullPath(wanted), StringComparison.OrdinalIgnoreCase);
        var name = wanted.EndsWith(".lvclass", StringComparison.OrdinalIgnoreCase) ? wanted : wanted + ".lvclass";
        return string.Equals(link.Name, name, StringComparison.OrdinalIgnoreCase)
               || link.Name.EndsWith(":" + name, StringComparison.OrdinalIgnoreCase);
    }

    private static JsonArray Names(IEnumerable<string> paths) =>
        new([.. paths.Select(p => (JsonNode)Path.GetFileName(p))]);
}
