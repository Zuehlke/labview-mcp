// Actor Framework lifecycle overrides as tools: create one through NI's provider, hook a member VI
// into it beside, before or after Call Parent, and take a hook out again.
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// OVERRIDES COME FROM NI'S PROVIDER AND THEIR BODIES ARE SCRIPTED, never generated. AIXML cannot
/// author Call Parent Class Method, and a generated override is eBad whatever its diagram
/// (docs/labview-actor-framework.md §4) - so an agent that builds Actor Core with
/// lvai_add_class_method gets either a broken VI or one with no message loop. Hence three tools:
///
/// - <c>lvai_create_override</c> wraps <c>scripts/lvai_create_override.xml</c>, which drives
///   <c>CLSUIP_CreateOverride</c> - the IDE's own "New > VI for Override" - measured 2026-09-17.
/// - <c>lvai_af_add_hook</c> places ONE hook VI on the override and wires it in one of four shapes
///   the kit measured by hand. The diagram is read first (a dry run that changes nothing), the
///   wiring is planned BY NAME in C#, and the plan is refused before anything changes when it
///   would leave the override broken. It is saved in a SEPARATE step, the way the kit does it.
/// - <c>lvai_af_remove_hook</c> deletes one hook node, runs Remove Bad Wires, and re-saves the
///   sibling overrides an edit marked modified (the 1000088 loose-end trap).
///
/// The caller helpers follow lvai_dqmh_place_handler's pattern: generated under a throwaway name
/// with lvbd_connect_by_names loaded first, run through the typed run helper, every VI reached
/// through the ACTIVE PROJECT's application instance - an edit made in any other instance
/// "reports success and changes nothing".
/// </summary>
[McpServerToolType]
internal sealed class AfOverrideTools
{
    internal const string CreateHelper = "lvai_create_override";
    internal const string ReadHelper = "lvai_af_hook_read";
    internal const string AddHelper = "lvai_af_add_hook";
    internal const string RemoveHelper = "lvai_af_remove_hook";
    internal const string SaveHelper = "lvai_af_save_members";
    private const string ConnectHelper = "lvbd_connect_by_names";

    // ================================================================== A1 lvai_create_override

    [McpServerTool(Name = "lvai_create_override", Destructive = true, OpenWorld = true,
        Title = "Create an override of a parent method (AF lifecycle or plain class)")]
    [Description("""
        AF: creates the override of ONE parent method in a class, as the IDE's "New > VI for
        Override" does: the parent's pane, terminals and execution settings, and Call Parent wired
        terminal by terminal. Written IN THE FILE with no LabVIEW and no project; NI's provider
        where that does not fit (`fileRouteSkipped`, e.g. LabVIEW holds the class). parentMethod is an AF lifecycle name (Pre Launch
        Init, Actor Core, Stop Core, Handle Error, Handle Last Ack Core), or the parent method's
        .vi path, or its NAME ("Do.vi", "Message.lvclass:Do.vi") - looked up in the class's parent
        classes AND interfaces, so a Message child's Do.vi and an interface method work too.
        Refused from the files before LabVIEW: class missing, ancestry not reaching the parent,
        method already a member or a file at the new path, static parent method.
        NI's provider needs a project open and active - pass projectPath and it is opened; a failure
        there names its stage (`failedAtStep`). Verified from the saved .lvclass: membership, scope (protected for
        an AF override; a plain one keeps its parent's) and dynamic dispatch. Then read it cold
        with lvai_exec_state after closing the project, and add bodies with lvai_af_add_hook.
        docs/af-override-tools.md.
        """)]
    public async Task<string> CreateOverrideAsync(
        [Description(@"Absolute path to the child class's .lvclass")] string classPath,
        [Description("""
            An AF lifecycle method name ("Actor Core", "Stop Core.vi", ...) for an actor; else the
            absolute path of the parent (or interface) method's .vi, or its name as an ancestor
            lists it ("Do.vi", "Message.lvclass:Do.vi").
            """)]
        string parentMethod,
        [Description("""
            The .lvproj: the file route looks for classes and typedefs in its folder and opens
            nothing; NI's provider opens it.
            """)]
        string? projectPath = null,
        [Description("""
            Where to save the override; omit for the class's folder with the parent's file name.
            """)]
        string? newViPath = null,
        [Description("Local budget in seconds")] int timeoutSeconds = 300,
        [Description(ClassFileRoute.EditRouteDescription)] string? route = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(async () =>
        {
            var (plan, refusal) = PlanCreate(classPath, parentMethod, newViPath);
            if (refusal is not null) return refusal;
            if (projectPath is { Length: > 0 } && !File.Exists(projectPath))
                return Json.Error("badArguments", $"No .lvproj at projectPath '{projectPath}'.");
            if (route is { Length: > 0 } && !ClassTools.IsRoute(route))
                return Json.Error("badArguments", $"route '{route}' is neither \"file\" nor \"labview\".");

            var stopwatch = Stopwatch.StartNew();
            var steps = new JsonArray();
            JsonObject? skipped = null;
            if (!string.Equals(route, OwnerDescriptionTools.LabViewRoute, StringComparison.OrdinalIgnoreCase))
            {
                var (step, kind, detail) = await OverrideFileRoute.CreateAsync(plan!, projectPath, timeoutSeconds, ct);
                if (step is not null)
                {
                    steps.Add((JsonNode)step);
                    return Json.Document(CreatedInFile(plan!, await VerifyOverrideAsync(plan!, timeoutSeconds, ct), steps, stopwatch));
                }
                if (string.Equals(route, OwnerDescriptionTools.FileRoute, StringComparison.OrdinalIgnoreCase))
                    return Json.Error("fileRouteRefused", $"{kind}: {detail?.TrimEnd('.')}. Nothing was written.");
                skipped = new JsonObject { ["reason"] = kind, ["detail"] = detail };
            }
            if (StatusTools.ScriptsDirectory() is not { } scripts)
                return Json.Error("scriptsMissing", "No scripts folder next to the exe.");
            var (project, projectError) = await EnsureProjectAsync(projectPath, steps, timeoutSeconds, ct);
            if (projectError is not null) return projectError;

            var headless = new DqmhHeadless();
            if (await headless.EnsureWrapperAsync(scripts, CreateHelper, [], project, steps, timeoutSeconds, ct)
                is { } wrapperError)
                return wrapperError;

            var (values, helperError) = await new DqmhTools().RunDetailedAsync(scripts, CreateHelper, new()
            {
                ["class path"] = plan!.ClassPath,
                ["parent method path"] = plan.ParentVi,
                ["new vi path"] = plan.NewViPath,
                ["vi name in memory"] = plan.ViNameInMemory,
            }, timeoutSeconds, ct);
            if (values is null || helperError is not null)
                return Json.Error("helperFailed", "The override helper could not run.",
                    new { helperError, steps });

            foreach (var (stage, label) in CreateStages)
                if (StageCode(values, stage) is { } code && code != 0)
                    return Json.Document(new JsonObject
                    {
                        ["ok"] = false,
                        ["failedAtStep"] = label,
                        ["errorCode"] = code,
                        ["errorSource"] = StageSource(values, stage),
                        ["hint"] = CreateHint(label),
                        ["classPath"] = plan.ClassPath,
                        ["parentMethodPath"] = plan.ParentVi,
                        ["viNameInMemory"] = plan.ViNameInMemory,
                        ["fileRouteSkipped"] = skipped,
                        ["steps"] = steps,
                    });

            var verify = await VerifyOverrideAsync(plan, timeoutSeconds, ct);
            var pane = plan.Lifecycle is { } m ? AfOverrides.PaneFor(m, plan.ClassName) : null;
            var ok = verify["listed"]?.GetValue<bool>() == true
                     && verify["fileOnDisk"]?.GetValue<bool>() == true
                     && verify["dynamicDispatch"]?.GetValue<bool?>() is not false;

            // NO COMPILED CODE IN A WRITTEN VI. NI's override provider saves the new VI from the
            // project's instance with its compiled code - reported 2026-11-27 (server 3.2.6) for a
            // Message Do.vi and an Actor Core override, audit `compiled-code`; the hook tools have
            // stripped the same provider's output since 2026-11-12. Same route as theirs: close,
            // strip, reopen - or deferred to the next close while agents share LabVIEW.
            var sourceOnly = ok ? await SourceOnlyAsync(plan.NewViPath, project, null, steps, timeoutSeconds, ct) : null;
            ok = ok && sourceOnly?["ok"]?.GetValue<bool>() != false;
            return Json.Document(new JsonObject
            {
                ["ok"] = ok,
                ["route"] = OwnerDescriptionTools.LabViewRoute,
                ["fileRouteSkipped"] = skipped,
                ["sourceOnly"] = sourceOnly,
                ["overridePath"] = plan.NewViPath,
                ["classPath"] = plan.ClassPath,
                ["parentMethodPath"] = plan.ParentVi,
                ["lifecycleMethod"] = plan.Lifecycle,
                ["interfaceMethod"] = plan.ParentIsInterface ? true : null,
                ["body"] = plan.ParentIsInterface ? InterfaceOverrideNote : null,
                ["viNameInMemory"] = plan.ViNameInMemory,
                ["newItemId"] = DqmhTools.Scalar(values, "NewItemID"),
                ["verify"] = verify,
                ["pane"] = pane?.ToJson() ?? ParentPaneNote(),
                ["projectPath"] = project,
                ["steps"] = steps,
                ["elapsedMs"] = stopwatch.ElapsedMilliseconds,
                ["note"] = ok
                    ? "Created and listed in the class file. Close the project and read it cold with " +
                      "lvai_exec_state (state 1 expected); put it in the class's override folder " +
                      "if the project keeps one - lvai_move_to_folder does that, with the project active."
                    : "The helper reported no error but the class file does not show a dynamic member at " +
                      "the new path. Treat this as a failure and read `verify`.",
            });
        }));

    private static JsonObject ParentPaneNote() => new()
    {
        ["note"] = "A plain override keeps its PARENT's pane. Read the terminal names with " +
                   "lvai_vi_terminals on the new VI, positions with lvai_connector_pane.",
    };

    /// <summary>The answer of the file route: the same facts, and nothing to close or strip.</summary>
    private static JsonObject CreatedInFile(CreatePlan plan, JsonObject verify, JsonArray steps, Stopwatch stopwatch)
    {
        var ok = verify["listed"]?.GetValue<bool>() == true && verify["dynamicDispatch"]?.GetValue<bool?>() is not false;
        return new JsonObject
        {
            ["ok"] = ok,
            ["route"] = OwnerDescriptionTools.FileRoute,
            ["overridePath"] = plan.NewViPath,
            ["classPath"] = plan.ClassPath,
            ["parentMethodPath"] = plan.ParentVi,
            ["lifecycleMethod"] = plan.Lifecycle,
            ["interfaceMethod"] = plan.ParentIsInterface ? true : null,
            ["body"] = plan.ParentIsInterface
                ? "This overrides an INTERFACE method: there is no parent to call. The class and the error are wired " +
                  "through, every other output is unwired. Put the work in with lvai_af_add_hook on the class or error " +
                  "wire, or compose the member in ONE pass with lvai_generate_vi (docs/class-method-tooling.md §3f)."
                : null,
            ["verify"] = verify,
            ["pane"] = (plan.Lifecycle is { } m ? AfOverrides.PaneFor(m, plan.ClassName) : null)?.ToJson() ?? ParentPaneNote(),
            ["steps"] = steps,
            ["elapsedMs"] = stopwatch.ElapsedMilliseconds,
            ["note"] = ok
                ? "Written in the files with no LabVIEW and no project, every terminal read back. Executability was " +
                  "not read: lvai_exec_state once the class is complete - while it owes an interface another " +
                  "override, every member reads broken."
                : "The class file does not show a dynamic member at the new path. Treat this as a failure and read `verify`.",
        };
    }

    /// <summary>The helper's stages in diagram order, each with the name a failure reports.</summary>
    internal static readonly (string Indicator, string Label)[] CreateStages =
    [
        ("open vi error", "openParentMethod"),
        ("class open error", "openClass"),
        ("create override error", "createOverride"),
        ("open new vi error", "openNewVi"),
        ("save new vi error", "saveNewVi"),
        ("save class error", "saveClass"),
        ("error out", "closeReferences"),
    ];

    internal static string CreateHint(string label) => label switch
    {
        "openParentMethod" => "The parent method could not be opened in the project's instance. Error " +
                              "1055 means no project is active; Error 7 a wrong path.",
        "openClass" => "LVClass.Open failed. Error 1055 points at no active project.",
        "createOverride" => "NI's CLSUIP_CreateOverride refused. The commonest causes are a class that " +
                            "does not descend from the parent, a parent method that is static, or an " +
                            "override that already exists in memory.",
        "openNewVi" => "The provider's new VI could not be opened by its in-memory name. The name must " +
                       "be library-qualified; read viNameInMemory. A previous failed run may also have " +
                       "left an untitled override in memory - close the project without saving.",
        "saveNewVi" => "Save.Instrument to the new path failed - the folder must exist and be writable, " +
                       "and the file must not exist yet.",
        "saveClass" => "The class could not be saved, so the new member is not listed on disk.",
        _ => "A reference could not be closed; the override may still be fine - read `verify`.",
    };

    /// <summary>Everything lvai_create_override decides from the files.</summary>
    internal sealed record CreatePlan(string ClassPath, string ClassName, string ParentVi,
        string ParentClassPath, string? Lifecycle, string NewViPath, string ViNameInMemory,
        string? ExpectedScope, bool ParentIsInterface = false);

    /// <summary>
    /// What an override of an INTERFACE method is, and how it gets a body. Measured 2026-11-30 (the
    /// week test, Counter.lvclass overriding Resettable.lvclass:Reset.vi): NI's provider wrote the
    /// class wire through and nothing else - no Call Parent, `error in` and `error out` unwired, the
    /// interface's description copied - so lvai_af_add_hook had no wire to cut
    /// (panelTerminalNotWired; with wireError false, hookInputUnfed). Composing the member in one
    /// pass on pylabview gave a working Reset.vi at once.
    /// </summary>
    internal const string InterfaceOverrideNote =
        "This overrides an INTERFACE method: NI's provider writes the class wire through and nothing " +
        "else - no Call Parent, error in and error out UNWIRED, the interface's description copied. " +
        "lvai_af_add_hook cannot hook into it (it cuts an existing wire). Write the body by composing " +
        "the member in ONE pass instead: lvai_generate_vi of `<Class>.lvclass\\3A<Method>.vi` into the " +
        "class's folder, panePattern 4815, `ref{UDClassInst}` terminals with class= and " +
        "connection=\"dynamic\", error in wired to error out (docs/class-method-tooling.md §3f) - it " +
        "replaces this file, so close the project first.";

    /// <summary>
    /// The file-level checks of A1, in the order a failure is cheapest to explain. Returns the
    /// plan, or the refusal to answer with - never both.
    /// </summary>
    internal static (CreatePlan? Plan, string? Refusal) PlanCreate(string classPath, string parentMethod,
                                                                   string? newViPath)
    {
        if (string.IsNullOrWhiteSpace(classPath) || !File.Exists(classPath))
            return (null, Json.Error("classNotFound", $"No .lvclass at '{classPath}'."));
        if (string.IsNullOrWhiteSpace(parentMethod))
            return (null, Json.Error("badArguments",
                "parentMethod is empty: pass an AF lifecycle name or the parent .vi's path."));

        var full = Path.GetFullPath(classPath);
        LvClass.ClassInfo info;
        try { info = LvClass.Read(full); }
        catch (Exception e) when (e is InvalidDataException or System.Xml.XmlException or IOException)
        {
            return (null, Json.Error("classUnreadable", $"'{full}' could not be read: {e.Message}"));
        }

        string parentVi, parentClass;
        string? expectedScope;
        var parentIsInterface = false;
        var lifecycle = AfOverrides.Lifecycle(parentMethod);
        if (lifecycle is not null && !parentMethod.Contains('\\') && !parentMethod.Contains('/'))
        {
            // THE ACTOR'S OWN INSTALL, not "the first LabVIEW found": the walk up the parent links
            // proves the class is an actor and names the vi.lib the parent really is in.
            if (ActorFrameworkTools.ActorInstallationRoot(full) is not { } root)
                return (null, Json.Error("notAnActor",
                    $"'{info.ClassName}' does not descend from Actor Framework's Actor.lvclass, so it " +
                    $"has no '{lifecycle}' to override. For a plain class pass the parent .vi's path.",
                    new { classPath = full, ancestors = info.Ancestors }));
            parentClass = Path.Combine(root, AfOverrides.ActorFolderRelative, "Actor.lvclass");
            parentVi = Path.Combine(root, AfOverrides.ActorFolderRelative, lifecycle + ".vi");
            if (!File.Exists(parentVi))
                return (null, Json.Error("parentMethodMissing", $"No '{lifecycle}.vi' at '{parentVi}'.",
                    new { parentVi }));
            expectedScope = "protected";
        }
        else
        {
            // THREE SPELLINGS: the parent .vi's path; the member's NAME ("Do.vi",
            // "Message.lvclass:Do.vi"), looked for in the class's own ancestry - parent classes AND
            // interfaces; or the symbolic URL the parent's class file writes
            // ("/<vilib>/ActorFramework/Message/Do.vi"). Only the path existed before 2026-11-27.
            LvClass.ClassInfo owner;
            var looksLikePath = Path.IsPathFullyQualified(parentMethod) ||
                                (parentMethod.Contains('\\') && !parentMethod.StartsWith("/<", StringComparison.Ordinal));
            if (looksLikePath)
            {
                parentVi = Path.GetFullPath(parentMethod);
                if (!parentVi.EndsWith(".vi", StringComparison.OrdinalIgnoreCase) || !File.Exists(parentVi))
                    return (null, Json.Error("parentMethodMissing", $"No parent method .vi at '{parentVi}'."));
                if (OwningClass(parentVi) is not { } listed)
                    return (null, Json.Error("parentMethodNotAMember",
                        $"No .lvclass beside '{parentVi}' lists it as a member, so it is not a class " +
                        "method that can be overridden."));
                owner = listed;
            }
            else if (InheritedMethod(full, parentMethod) is { } inherited)
            {
                (owner, parentVi) = inherited;
            }
            else
            {
                return (null, Json.Error("parentMethodMissing",
                    $"'{parentMethod}' is neither an AF lifecycle method (" +
                    string.Join(", ", AfOverrides.LifecycleMethods) + "), nor an existing .vi, nor a " +
                    $"method an ancestor class or interface of '{info.ClassName}' lists under that name.",
                    new { classPath = full, ancestors = info.Ancestors }));
            }
            parentClass = owner.Path;
            var member = owner.Members.First(m => string.Equals(m.Name, Path.GetFileName(parentVi),
                StringComparison.OrdinalIgnoreCase));
            if (member.DynamicDispatch is false)
                return (null, Json.Error("parentMethodIsStatic",
                    $"'{member.Name}' is a STATIC member of '{owner.ClassName}', and only a dynamic " +
                    "dispatch method can be overridden.", new { parentVi }));
            if (!Descends(full, parentClass))
                return (null, Json.Error("notADescendant",
                    $"'{info.ClassName}' does not descend from '{owner.ClassName}', so it cannot " +
                    "override its methods.",
                    new { classPath = full, parentClassPath = parentClass, ancestors = info.Ancestors }));
            expectedScope = ScopeWord(member.Scope);
            parentIsInterface = owner.IsInterface;
        }

        var fileName = Path.GetFileName(parentVi);
        if (info.Members.Any(m => string.Equals(m.Name, fileName, StringComparison.OrdinalIgnoreCase)))
            return (null, Json.Error("overrideAlreadyExists",
                $"'{info.ClassName}' already lists '{fileName}'. Hook a body into it with " +
                "lvai_af_add_hook instead of creating it again.", new { classPath = full }));

        var target = Path.GetFullPath(newViPath is { Length: > 0 }
            ? newViPath : Path.Combine(Path.GetDirectoryName(full)!, fileName));
        if (!string.Equals(Path.GetFileName(target), fileName, StringComparison.OrdinalIgnoreCase))
            return (null, Json.Error("badArguments",
                $"An override keeps its parent's file name: '{fileName}', not '{Path.GetFileName(target)}'."));
        if (File.Exists(target))
            return (null, Json.Error("fileExists",
                $"A file is already at '{target}' and the class does not list it. Move it away with " +
                "the project CLOSED, or pass another newViPath folder.", new { newViPath = target }));
        if (!Directory.Exists(Path.GetDirectoryName(target)))
            return (null, Json.Error("folderMissing",
                $"The folder of '{target}' does not exist; Save.Instrument does not create it."));

        return (new CreatePlan(full, info.ClassName, parentVi, parentClass, lifecycle, target,
            AfOverrides.ViNameInMemory(info, fileName), expectedScope, parentIsInterface), null);
    }

    /// <summary>The class file that lists <paramref name="vi"/>, looked for beside it and two folders up.</summary>
    internal static LvClass.ClassInfo? OwningClass(string vi)
    {
        var folder = Path.GetDirectoryName(vi);
        for (var up = 0; up < 3 && folder is { Length: > 0 }; up++, folder = Path.GetDirectoryName(folder))
            foreach (var candidate in Directory.EnumerateFiles(folder, "*.lvclass"))
            {
                LvClass.ClassInfo info;
                try { info = LvClass.Read(candidate); }
                catch (Exception e) when (e is InvalidDataException or System.Xml.XmlException or IOException) { continue; }
                // through LvClass.MemberPath: a vi.lib class names its members symbolically
                // (/<vilib>/ActorFramework/Message/Do.vi), which is no relative path
                if (info.Members.Any(m => string.Equals(LvClass.MemberPath(info.Path, m.Url), vi,
                        StringComparison.OrdinalIgnoreCase)))
                    return info;
            }
        return null;
    }

    /// <summary>
    /// True when the parent links of <paramref name="child"/> reach <paramref name="ancestor"/> -
    /// through its parent CLASSES and through the INTERFACES it (or an ancestor) implements: an
    /// interface method is overridden like any other (measured 2026-11-27, NI's provider on an
    /// interface's dynamic method), and the class chain alone refused it as `notADescendant`.
    /// </summary>
    internal static bool Descends(string child, string ancestor) =>
        Ancestry(child).Any(a => string.Equals(a.Path, Path.GetFullPath(ancestor), StringComparison.OrdinalIgnoreCase));

    /// <summary>Every class and interface above <paramref name="classPath"/>, nearest first.</summary>
    internal static IEnumerable<LvClass.ClassInfo> Ancestry(string classPath)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(classPath) };
        var queue = new Queue<string>();
        queue.Enqueue(classPath);
        for (var visited = 0; queue.Count > 0 && visited < 64; visited++)
        {
            LvClass.ClassInfo info;
            try { info = LvClass.Read(queue.Dequeue()); }
            catch (Exception e) when (e is InvalidDataException or System.Xml.XmlException or IOException) { continue; }
            if (visited > 0) yield return info;
            // the base class first, so the nearest implementation of a method is found first
            foreach (var link in info.ParentLinks.OrderBy(l => l.Kind == LvClass.ParentLink.Interface ? 1 : 0))
                if (link.ResolvedPath is { Length: > 0 } parent && File.Exists(parent) && seen.Add(Path.GetFullPath(parent)))
                    queue.Enqueue(parent);
        }
    }

    /// <summary>
    /// The ancestor method <paramref name="spec"/> names: a member name ("Do.vi", "Do",
    /// "Message.lvclass:Do.vi") or the symbolic URL its class file writes. The nearest ancestor
    /// that lists it and whose file exists; null when none does.
    /// </summary>
    internal static (LvClass.ClassInfo Owner, string Vi)? InheritedMethod(string classPath, string spec)
    {
        spec = spec.Trim();
        var symbolic = spec.StartsWith("/<", StringComparison.Ordinal);
        var parts = spec.Split(':', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        var file = parts[^1].EndsWith(".vi", StringComparison.OrdinalIgnoreCase) ? parts[^1] : parts[^1] + ".vi";
        var ownerName = !symbolic && parts.Length > 1 ? parts[^2] : null;
        foreach (var ancestor in Ancestry(classPath))
        {
            if (ownerName is not null &&
                !string.Equals(ancestor.ClassName + ".lvclass", ownerName, StringComparison.OrdinalIgnoreCase))
                continue;
            var member = ancestor.Members.FirstOrDefault(m => symbolic
                ? string.Equals(m.Url, spec, StringComparison.OrdinalIgnoreCase)
                : string.Equals(m.Name, file, StringComparison.OrdinalIgnoreCase));
            if (member is not null && LvClass.MemberPath(ancestor.Path, member.Url) is { } vi && File.Exists(vi))
                return (ancestor, vi);
        }
        return null;
    }

    /// <summary>The bare scope word of <see cref="LvClass.Member.Scope"/>.</summary>
    internal static string ScopeWord(string scope) =>
        scope.StartsWith("public", StringComparison.Ordinal) ? "public"
        : scope.StartsWith("not public", StringComparison.Ordinal) ? "community" : scope;

    private async Task<JsonObject> VerifyOverrideAsync(CreatePlan plan, int timeoutSeconds, CancellationToken ct)
    {
        var verify = new JsonObject { ["fileOnDisk"] = File.Exists(plan.NewViPath) };
        LvClass.ClassInfo info;
        try { info = LvClass.Read(plan.ClassPath); }
        catch (Exception e) when (e is InvalidDataException or System.Xml.XmlException or IOException)
        {
            verify["listed"] = false;
            verify["why"] = e.Message;
            return verify;
        }
        var member = info.Members.FirstOrDefault(m =>
            string.Equals(m.Name, Path.GetFileName(plan.NewViPath), StringComparison.OrdinalIgnoreCase));
        verify["listed"] = member is not null;
        if (member is null) return verify;

        verify["scope"] = ScopeWord(member.Scope);
        verify["expectedScope"] = plan.ExpectedScope;
        verify["scopeAsExpected"] = plan.ExpectedScope is null ? null
            : string.Equals(ScopeWord(member.Scope), plan.ExpectedScope, StringComparison.Ordinal);

        bool? dynamic = member.DynamicDispatch;
        var from = dynamic is null ? null : "lvclass";
        if (dynamic is null && PyLabview.Locate() is { } bundle
            && await PaneDispatch.ReadAsync(bundle, plan.NewViPath, Rpc.ClampToolWait(timeoutSeconds), ct)
                is { DynamicDispatch: { } fromPane })
            (dynamic, from) = (fromPane, "connectorPane");
        verify["dynamicDispatch"] = dynamic;
        verify["dynamicDispatchFrom"] = from ?? "not read - pylabview is not provisioned; lvai_describe_class reports it";
        verify["source"] = "the saved .lvclass (and the VI's pane with pylabview) - no LabVIEW involved";
        return verify;
    }

    // ================================================================== A2 lvai_af_add_hook

    [McpServerTool(Name = "lvai_af_add_hook", Destructive = true, OpenWorld = true,
        Title = "Hook a member VI into an override, beside, before or after Call Parent")]
    [Description("""
        AF: places ONE hook VI (normally a member of the same class) on an override's diagram,
        wires it BY TERMINAL (a name stem: `error in` finds `error in (no error)` on either side,
        `resolvedByTerminal`) and saves override and class. Handle Last Ack Core's `Last Ack` and
        Handle Error's `stop actor?` are wired to hook terminals of that name; others through
        extraTerminalsJson. Create the override first with
        lvai_create_override. Shapes: `branch` - tapped off the class input beside Call Parent
        (runs in parallel, e.g. Actor Core's helper loop); `series` - between the inputs and Call
        Parent; `seriesAfter` - between Call Parent and the outputs (Pre Launch Init body, Handle
        Error handler, Stop Core release); `branchFromNode` - off a placed series hook's output
        (sourceHookName). Place series hooks before branches.
        AF panes are built in: Pre Launch Init has no error in, Stop Core no error terminals,
        Handle Error takes `error in (no error)` and returns `stop actor?`; Actor Core's output is
        `Actor out`, so seriesAfter is refused there.
        REFUSED BEFORE ANYTHING CHANGES: a hook REQUIRED input left unfed; a Handle Error hook
        before Call Parent (unless allowHandleErrorBeforeCallParent); a series insert into a
        branching wire; a name matching no terminal; the same hook already placed; an override with
        unsaved IDE edits (`overrideHasUnsavedEdits`; scripted unsaved edits are not seen).
        dryRun returns the planned wires and changes nothing. NEEDS THE PROJECT OPEN AND ACTIVE.
        The answer lists every wire and the execution state before and after - read it again COLD
        (lvai_exec_state, project closed) before trusting it. lvai_af_remove_hook undoes one.
        A saved override is then laid out with lvai_layout_diagram (`cleanUpDiagram`) and made source
        only (`sourceOnly`; the project is closed for it and opened again). A hook carries the CLASS
        wire: an error-only VI is refused (`hookTerminalMissing`) - make it a class member.
        """)]
    public async Task<string> AddHookAsync(
        [Description(@"Absolute path to the override .vi (a member of classPath)")] string overridePath,
        [Description(@"Absolute path to the class's .lvclass")] string classPath,
        [Description(@"Absolute path to the hook .vi to place")] string hookViPath,
        [Description("branch, branchFromNode, series or seriesAfter")] string shape,
        [Description("""
            Also wire the error chain; omitted, series/seriesAfter wire it where the pane has the
            terminal, branch/branchFromNode do not.
            """)]
        bool? wireError = null,
        [Description("For branchFromNode: the series hook to tap, by file name or VI name")]
        string? sourceHookName = null,
        [Description("The override's class terminal prefix; defaults to the class name")]
        string? classTerminalPrefix = null,
        [Description("The hook's class input; defaults to '<class> in'")] string? hookClassIn = null,
        [Description("The hook's class output; defaults to '<class> out'")] string? hookClassOut = null,
        [Description("The hook's error input; defaults to 'error in'")] string? hookErrorIn = null,
        [Description("The hook's error output; defaults to 'error out'")] string? hookErrorOut = null,
        [Description("Keep an existing shape: allow a Handle Error hook before Call Parent")]
        bool allowHandleErrorBeforeCallParent = false,
        [Description("""
            More pane terminals to wire, beside class and error: a JSON array of
            {"panel":"Last Ack","hookIn":"Last Ack"} (an input of the override, branched into the
            hook) or {"panel":"stop actor?","hookIn":"stop actor? in","hookOut":"stop actor?"} (an
            output, cut through a seriesAfter hook). Omitted: Handle Last Ack Core's `Last Ack` and
            Handle Error's `stop actor?` are wired when the hook has terminals of that name.
            """)]
        string? extraTerminalsJson = null,
        [Description("Place the hook even when the same VI is already on the diagram")]
        bool allowSecondInstance = false,
        [Description("Read the diagram and return the planned wires; change nothing")] bool dryRun = false,
        [Description("The .lvproj to open first; omit when it is already open and active")]
        string? projectPath = null,
        [Description("Local budget in seconds")] int timeoutSeconds = 300,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(async () =>
        {
            if (AfOverrides.ParseShape(shape) is not { } parsed)
                return Json.Error("badArguments",
                    $"shape '{shape}' is not one of branch, branchFromNode, series, seriesAfter.");
            var (target, targetError) = Target(overridePath, classPath);
            if (targetError is not null) return targetError;
            var hook = Path.GetFullPath((hookViPath ?? "").Trim());
            if (!File.Exists(hook)) return Json.Error("fileNotFound", $"No hook VI at '{hook}'.");
            if (projectPath is { Length: > 0 } && !File.Exists(projectPath))
                return Json.Error("badArguments", $"No .lvproj at projectPath '{projectPath}'.");

            var (explicitExtras, extrasError) = ParseExtras(extraTerminalsJson);
            if (extrasError is not null) return Json.Error("badArguments", extrasError);
            var request = Request(parsed, target!, wireError, sourceHookName, classTerminalPrefix,
                hookClassIn, hookClassOut, hookErrorIn, hookErrorOut, allowHandleErrorBeforeCallParent);
            var plan = AfOverrides.Plan(request);
            if (explicitExtras is not null) AfOverrides.AddExtras(plan, request, explicitExtras);
            if (plan.Problems.Count > 0) return Refuse(plan, request, null);
            if (StatusTools.ScriptsDirectory() is not { } scripts)
                return Json.Error("scriptsMissing", "No scripts folder next to the exe.");

            var stopwatch = Stopwatch.StartNew();
            var steps = new JsonArray();
            var (project, projectError) = await EnsureProjectAsync(projectPath, steps, timeoutSeconds, ct);
            if (projectError is not null) return projectError;

            // ---- 1. the hook's own terminals, with their required/recommended connection
            var (hookTerms, exportError) = await TerminalsAsync(hook, timeoutSeconds, ct);
            if (hookTerms is null)
                return Json.Error("hookUnreadable", $"The hook could not be exported: {exportError}");

            // ---- 2. the override's diagram, read without changing anything
            var headless = new DqmhHeadless();
            var dqmh = new DqmhTools();
            if (await headless.EnsureWrapperAsync(scripts, ReadHelper, [], project, steps, timeoutSeconds, ct)
                is { } readWrapperError)
                return readWrapperError;
            var (read, readError) = await dqmh.RunDetailedAsync(scripts, ReadHelper,
                new() { ["Override VI Path"] = target!.OverridePath }, timeoutSeconds, ct);
            if (read is null || readError is not null || DqmhTools.Failed(read) is { Length: > 0 })
                return Json.Error("helperFailed", "The override could not be read.",
                    new { helperError = readError, error = read is null ? null : DqmhTools.Failed(read), steps });
            var diagram = Diagram.From(read);

            // ---- 3. the checks that need both - every name resolved BY TERMINAL first (point 10
            // of the 2026-11-28 request: `error in` against an override's `error in (no error)`)
            var hookInNames = hookTerms.Inputs.Select(t => t.Name).ToList();
            var hookOutNames = hookTerms.Outputs.Select(t => t.Name).ToList();
            var autoExtras = explicitExtras is null
                ? AfOverrides.AutoExtras(request.Pane, parsed, hookInNames, hookOutNames) : [];
            AfOverrides.AddExtras(plan, request, autoExtras);
            var resolvedNames = AfOverrides.ResolveNames(plan, parsed, hookInNames, hookOutNames, diagram.PanelNames);
            AfOverrides.Check(plan, request, hookTerms.Inputs, hookTerms.Outputs,
                diagram.PanelNames, diagram.WireEnds);
            string? source = null;
            var hookNodes = HookCandidates(diagram.SubVis, target.OverridePath);
            if (parsed == AfOverrides.Shape.BranchFromNode && sourceHookName is { Length: > 0 })
            {
                var matches = AfOverrides.MatchSubVi(hookNodes, sourceHookName);
                if (matches.Distinct(StringComparer.Ordinal).Count() != 1 || matches.Count != 1)
                    plan.Problems.Add(new(matches.Count == 0 ? "sourceHookNotFound" : "sourceHookAmbiguous",
                        $"{matches.Count} subVI node(s) on the override match '{sourceHookName}'; " +
                        "branchFromNode needs exactly one. SubVIs on the diagram: " +
                        string.Join(", ", diagram.SubVis)));
                else source = matches[0];
            }
            if (!allowSecondInstance && AfOverrides.MatchSubVi(hookNodes, Path.GetFileName(hook)).Count > 0)
                plan.Problems.Add(new("hookAlreadyPlaced",
                    $"'{Path.GetFileName(hook)}' is already on the override - a re-run would place it " +
                    "twice. Remove it with lvai_af_remove_hook first, or pass allowSecondInstance."));
            var detail = Detail(plan, request, hookTerms, diagram, target, hook);
            if (source is not null) detail["sourceHookMatched"] = source;
            if (resolvedNames.Count > 0) detail["resolvedByTerminal"] = DqmhHeadless.Array(resolvedNames);
            if (autoExtras.Count > 0)
                detail["extraTerminalsFound"] = DqmhHeadless.Array(autoExtras.Select(x =>
                    x.HookOut is null ? $"{x.Panel} -> hook {x.HookIn}" : $"{x.Panel} through hook {x.HookIn} / {x.HookOut}"));
            if (plan.Problems.Count > 0) return Refuse(plan, request, detail);

            // The save after placing writes the whole override, so edits already pending on it
            // would be saved too - the same rule lvai_af_remove_hook applies to its siblings.
            var (modifiedBefore, modifiedError) = await ModifiedAsync(headless, dqmh, scripts, project, steps,
                [target.OverridePath], timeoutSeconds, ct);
            if (modifiedBefore is null)
                return Json.Error("helperFailed", "The override's unsaved state could not be read, so " +
                    "nothing was changed.", DqmhHeadless.Merge(detail, new JsonObject { ["helperError"] = modifiedError }));
            if (UnsavedEditsRefusal(modifiedBefore, target.OverridePath) is { } unsaved)
                return Json.Error(unsaved.Kind, unsaved.Message, detail);
            if (dryRun)
                return Json.Document(DqmhHeadless.Merge(new JsonObject
                {
                    ["ok"] = true,
                    ["dryRun"] = true,
                    ["elapsedMs"] = stopwatch.ElapsedMilliseconds,
                }, detail));

            // ---- 4. place and wire - not saved yet
            var before = await headless.ExecStateAsync(target.OverridePath, timeoutSeconds, ct);
            if (await headless.EnsureWrapperAsync(scripts, AddHelper, [], project, steps, timeoutSeconds, ct,
                    [ConnectHelper]) is { } addWrapperError)
                return addWrapperError;
            var run = new Dictionary<string, string>
            {
                ["Override VI Path"] = target.OverridePath,
                ["Hook VI Path"] = hook,
            };
            AddArray(run, "Series Panel Names", plan.Series.Select(s => s.Panel));
            AddArray(run, "Series Hook Near", plan.Series.Select(s => s.Near));
            AddArray(run, "Series Hook Far", plan.Series.Select(s => s.Far));
            AddArray(run, "Branch Panel Names", plan.Branch.Select(b => b.From));
            AddArray(run, "Branch Hook Names", plan.Branch.Select(b => b.To));
            if (source is not null)
            {
                run["Source SubVI Name"] = source;
                AddArray(run, "Source Names", plan.Node.Select(n => n.From));
                AddArray(run, "Hook Names", plan.Node.Select(n => n.To));
            }
            var (placed, placeError) = await dqmh.RunDetailedAsync(scripts, AddHelper, run, timeoutSeconds, ct);
            if (placed is null || placeError is not null)
                return Json.Error("helperFailed", "The hook could not be placed.",
                    DqmhHeadless.Merge(detail, new JsonObject { ["helperError"] = placeError, ["steps"] = steps }));
            var connected = DqmhHeadless.Listed(placed, "Connected");
            var missing = DqmhHeadless.Listed(placed, "Missing");
            var failed = FirstFailedStage(placed, AddStages);
            var placedOk = failed is null && missing.Count == 0 && connected.Count == plan.WireCount;

            // ---- 5. save in its own run, and only a clean placement
            JsonObject? save = null;
            if (placedOk)
                save = await SaveAsync(headless, dqmh, scripts, project, steps,
                    [target.OverridePath], target.ClassPath, onlyIfModified: false, timeoutSeconds, ct);
            var saved = save?["ok"]?.GetValue<bool>() == true;
            // SCRIPTED WIRES ARE ALWAYS FOLLOWED BY A LAYOUT (the user's rule of 2026-11-12), on the
            // saved override only - a half-wired one stays in memory, untouched
            var cleanUp = placedOk && saved ? await LayOutAsync(target.OverridePath, steps, timeoutSeconds, ct) : null;
            var sourceOnly = cleanUp is null ? null : await SourceOnlyAsync(target.OverridePath, project, cleanUp, steps, timeoutSeconds, ct);
            var after = await headless.ExecStateAsync(target.OverridePath, timeoutSeconds, ct);

            var answer = new JsonObject
            {
                ["ok"] = placedOk && saved && sourceOnly?["ok"]?.GetValue<bool>() != false,
                ["failedAtStep"] = !placedOk ? failed?.Label ?? "wire" : !saved ? "save" : null,
                ["errorCode"] = failed is null ? null : StageCode(placed, failed.Value.Indicator),
                ["shape"] = AfOverrides.Name(parsed),
                ["connected"] = DqmhHeadless.Array(connected),
                ["missing"] = DqmhHeadless.Array(missing),
                ["hookTerminalsSeen"] = DqmhHeadless.Array(DqmhHeadless.Listed(placed, "Hook Terminal Names")),
                ["save"] = save,
                ["cleanUpDiagram"] = cleanUp,
                ["sourceOnly"] = sourceOnly,
                ["execStateBefore"] = before,
                ["execStateAfter"] = after,
                ["projectPath"] = project,
                ["steps"] = steps,
                ["elapsedMs"] = stopwatch.ElapsedMilliseconds,
                ["note"] = placedOk && saved
                    ? "Placed, wired and saved. The exec state here is read in the project's instance: " +
                      "close the project and read the override and every sibling override COLD with " +
                      "lvai_exec_state, then run the actor and check the order of the hooks."
                    : placedOk
                        ? "Placed and wired, but the SAVE failed - the edit is in memory only. Read `save`."
                        : "NOT SAVED. The edit is in memory only and may be half-wired: discard it by " +
                          "closing the project WITHOUT saving (or restore the override from version " +
                          "control with the project closed) before trying again.",
            };
            return Json.Document(DqmhHeadless.Merge(answer, detail));
        }));

    internal static readonly (string Indicator, string Label)[] AddStages =
    [
        ("open vi error", "openOverride"),
        ("new object error", "placeHook"),
        ("series error", "seriesWires"),
        ("branch error", "branchWires"),
        ("node error", "nodeWires"),
        ("error out", "closeReferences"),
    ];

    // ================================================================== A2 lvai_af_remove_hook

    [McpServerTool(Name = "lvai_af_remove_hook", Destructive = true, OpenWorld = true,
        Title = "Remove one hook VI from an override")]
    [Description("""
        AF: deletes ONE hook subVI node from an override, runs Remove Bad Wires, and saves the
        override, any SIBLING override the edit left modified (a loose end breaks siblings too),
        then the class. Refused before anything changes when the override or a sibling already has
        unsaved IDE edits (`overrideHasUnsavedEdits` / `siblingHasUnsavedEdits`; scripted unsaved
        edits are not seen). The node is chosen by VI name; with several pass `occurrence`
        (`hookNodeAmbiguous` otherwise). dryRun lists the diagram's subVIs.
        A SERIES HOOK IS BYPASSED first: each read output is paired with the input of the same
        stem (`<C> out` -> `<C> in`, `error out` -> `error in`) and its source is wired to every
        sink (`bypassed`, `sinksReconnected`); an output with no matching input is refused
        (`seriesHookNotRemovable`). A remove that leaves the override broken is NOT saved
        (`removeBrokeOverride`). A saved override is then laid out (`cleanUpDiagram`) and made
        source only (`sourceOnly`).
        NEEDS THE PROJECT OPEN AND ACTIVE.
        """)]
    public async Task<string> RemoveHookAsync(
        [Description(@"Absolute path to the override .vi")] string overridePath,
        [Description(@"Absolute path to the class's .lvclass")] string classPath,
        [Description("The hook to remove: its path, file name or VI name")] string hookName,
        [Description("Which of several nodes with that name, from 0 in diagram order")] int? occurrence = null,
        [Description("Save the sibling overrides the remove made modified")]
        bool resaveSiblings = true,
        [Description("List what would be removed; change nothing")] bool dryRun = false,
        [Description("The .lvproj to open first; omit when it is already open and active")]
        string? projectPath = null,
        [Description("Local budget in seconds")] int timeoutSeconds = 300,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(async () =>
        {
            var (target, targetError) = Target(overridePath, classPath);
            if (targetError is not null) return targetError;
            if (string.IsNullOrWhiteSpace(hookName))
                return Json.Error("badArguments", "hookName is empty.");
            if (occurrence is < 0) return Json.Error("badArguments", "occurrence counts from 0.");
            if (projectPath is { Length: > 0 } && !File.Exists(projectPath))
                return Json.Error("badArguments", $"No .lvproj at projectPath '{projectPath}'.");
            if (StatusTools.ScriptsDirectory() is not { } scripts)
                return Json.Error("scriptsMissing", "No scripts folder next to the exe.");

            var stopwatch = Stopwatch.StartNew();
            var steps = new JsonArray();
            var (project, projectError) = await EnsureProjectAsync(projectPath, steps, timeoutSeconds, ct);
            if (projectError is not null) return projectError;

            var headless = new DqmhHeadless();
            var dqmh = new DqmhTools();
            if (await headless.EnsureWrapperAsync(scripts, ReadHelper, [], project, steps, timeoutSeconds, ct)
                is { } readWrapperError)
                return readWrapperError;
            var (read, readError) = await dqmh.RunDetailedAsync(scripts, ReadHelper,
                new() { ["Override VI Path"] = target!.OverridePath }, timeoutSeconds, ct);
            if (read is null || readError is not null || DqmhTools.Failed(read) is { Length: > 0 })
                return Json.Error("helperFailed", "The override could not be read.",
                    new { helperError = readError, steps });
            var diagram = Diagram.From(read);

            var (exact, count, choice) = RemovalTarget(HookCandidates(diagram.SubVis, target.OverridePath),
                hookName, occurrence);
            var detail = new JsonObject
            {
                ["overridePath"] = target.OverridePath,
                ["subVisOnDiagram"] = DqmhHeadless.Array(diagram.SubVis),
                ["hookVIName"] = exact,
                ["matches"] = count,
                ["occurrence"] = choice,
            };
            if (exact is null)
                return Json.Error("hookNotOnDiagram",
                    $"No subVI node on the override matches '{hookName}'.", detail);
            if (choice is null)
                return Json.Error(count > 1 && occurrence is null ? "hookNodeAmbiguous" : "badArguments",
                    count > 1 && occurrence is null
                        ? $"{count} nodes on the override are '{exact}'. Pass occurrence (0 to {count - 1})."
                        : $"occurrence {occurrence} is out of range: there are {count}.", detail);
            var siblings = SiblingOverrides(target);
            detail["siblingOverrides"] = DqmhHeadless.Array(siblings);

            // A SERIES HOOK IS REFUSED BEFORE ANYTHING CHANGES. Its output feeds the rest of the
            // override, so a delete leaves that sink unwired - measured 2026-10-17 on Pre Launch Init
            // on both backends: state 1 before, 0 after ("Run-time type not propagated from dynamic
            // input to dynamic output"), and the call then SAVED that over the working override.
            // The override's own export says which shape it is.
            var (aixml, exportCode, exportMessage) = await BackendRoute.ExportAsync(
                target.OverridePath, "af-remove", timeoutSeconds, ct);
            var shape = exportCode == 0 && aixml is not null ? HookShape(aixml, exact) : null;
            detail["hookShape"] = shape is null
                ? new JsonObject { ["read"] = false, ["reason"] = exportMessage ?? "the export did not parse" }
                : new JsonObject
                {
                    ["read"] = true,
                    ["nodes"] = shape.Nodes,
                    ["seriesNodes"] = shape.SeriesNodes,
                    ["consumedOutputs"] = DqmhHeadless.Array(shape.ConsumedOutputs),
                    ["bypassPairs"] = DqmhHeadless.Array(shape.Pairs.Select(p => $"{p.Near} -> {p.Far}")),
                };
            if (shape is { SeriesNodes: > 0, Unpaired.Count: > 0 })
                return Json.Error("seriesHookNotRemovable",
                    $"'{exact}' sits IN SERIES, and its output(s) {string.Join(", ", shape.Unpaired)} have no " +
                    "input of the same stem to take their source from, so the wire through it cannot " +
                    "be bypassed and a delete would leave the override not executable. Nothing was " +
                    "changed. Restore the bare override from version control (or recreate it with " +
                    "lvai_create_override) and hook again.", detail);
            // Series nodes are bypassed; when NI's export could not be read the backstop below
            // still keeps a broken override off the disk.
            var pairs = shape is { SeriesNodes: > 0 } ? shape.Pairs : [];

            // UNSAVED EDITS THIS CALL DID NOT MAKE ARE NOT ITS TO SAVE. The sibling re-save below
            // exists for the 1000088 loose end the delete leaves, so a sibling that is ALREADY
            // modified before anything changes carries someone else's work - refused, named, and
            // asked about rather than written to disk with the cleanup. The override itself too.
            var (modifiedBefore, modifiedError) = await ModifiedAsync(headless, dqmh, scripts, project, steps,
                [target.OverridePath, .. siblings], timeoutSeconds, ct);
            if (modifiedBefore is null)
                return Json.Error("helperFailed", "The unsaved state of the override and its siblings " +
                    "could not be read, so nothing was changed.",
                    DqmhHeadless.Merge(detail, new JsonObject { ["helperError"] = modifiedError, ["steps"] = steps }));
            if (UnsavedEditsRefusal(modifiedBefore, target.OverridePath) is { } unsaved)
                return Json.Error(unsaved.Kind, unsaved.Message,
                    DqmhHeadless.Merge(detail, new JsonObject { ["modifiedBefore"] = DqmhHeadless.Array(modifiedBefore) }));
            if (dryRun)
                return Json.Document(DqmhHeadless.Merge(new JsonObject { ["ok"] = true, ["dryRun"] = true }, detail));

            if (await headless.EnsureWrapperAsync(scripts, RemoveHelper, [], project, steps, timeoutSeconds, ct)
                is { } removeWrapperError)
                return removeWrapperError;
            var removeInputs = new Dictionary<string, string>
            {
                ["Override VI Path"] = target.OverridePath,
                ["Hook VI Name"] = exact,
                ["Occurrence"] = choice.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
            };
            AddArray(removeInputs, "Bypass Near", pairs.Select(p => p.Near));
            AddArray(removeInputs, "Bypass Far", pairs.Select(p => p.Far));
            var (removed, removeError) = await dqmh.RunDetailedAsync(scripts, RemoveHelper, removeInputs,
                timeoutSeconds, ct);
            if (removed is null || removeError is not null)
                return Json.Error("helperFailed", "The hook could not be removed.",
                    DqmhHeadless.Merge(detail, new JsonObject { ["helperError"] = removeError, ["steps"] = steps }));
            var failed = FirstFailedStage(removed, RemoveStages);
            var stateBefore = Int(DqmhTools.Scalar(removed, "state before"));
            var stateAfter = Int(DqmhTools.Scalar(removed, "state after"));
            // A REMOVE THAT BROKE THE OVERRIDE IS NOT SAVED: saving would write the broken VI over
            // the working one. The pre-check above refuses the series shape; this catches the rest.
            var bypassMissing = DqmhHeadless.Listed(removed, "Bypass Missing");
            var bypassIncomplete = failed is null && pairs.Count > 0 && bypassMissing.Count > 0;
            var brokeIt = failed is null && !bypassIncomplete && BrokeOverride(stateBefore, stateAfter);
            var removedOk = failed is null && !brokeIt && !bypassIncomplete;

            JsonObject? save = null, siblingSave = null;
            if (removedOk)
            {
                save = await SaveAsync(headless, dqmh, scripts, project, steps,
                    [target.OverridePath], target.ClassPath, onlyIfModified: false, timeoutSeconds, ct);
                // Every sibling was clean before the remove, so a modified one now is one this
                // call made modified - exactly the set the save may touch.
                if (resaveSiblings && siblings.Count > 0)
                    siblingSave = await SaveAsync(headless, dqmh, scripts, project, steps,
                        siblings, target.ClassPath, onlyIfModified: true, timeoutSeconds, ct);
            }
            var saved = save?["ok"]?.GetValue<bool>() == true
                        && (siblingSave is null || siblingSave["ok"]?.GetValue<bool>() == true);
            // the bypass wires are scripted too: a layout follows (the user's rule of 2026-11-12)
            var cleanUp = removedOk && saved ? await LayOutAsync(target.OverridePath, steps, timeoutSeconds, ct) : null;
            var sourceOnly = cleanUp is null ? null : await SourceOnlyAsync(target.OverridePath, project, cleanUp, steps, timeoutSeconds, ct);

            return Json.Document(DqmhHeadless.Merge(new JsonObject
            {
                ["ok"] = removedOk && saved && sourceOnly?["ok"]?.GetValue<bool>() != false,
                ["failedAtStep"] = bypassIncomplete ? "bypassSeries"
                    : brokeIt ? "overrideBroken" : !removedOk ? failed?.Label : !saved ? "save" : null,
                ["errorKind"] = bypassIncomplete ? "bypassTerminalMissing" : brokeIt ? "removeBrokeOverride" : null,
                ["bypassed"] = DqmhHeadless.Array(DqmhHeadless.Listed(removed, "Bypassed")),
                ["bypassMissing"] = DqmhHeadless.Array(bypassMissing),
                ["sinksReconnected"] = DqmhHeadless.Array(DqmhHeadless.Listed(removed, "Sinks Reconnected")),
                ["errorCode"] = failed is null ? null : StageCode(removed, failed.Value.Indicator),
                ["execStateBefore"] = stateBefore,
                ["execStateAfter"] = stateAfter,
                ["save"] = save,
                ["siblingSave"] = siblingSave,
                ["cleanUpDiagram"] = cleanUp,
                ["sourceOnly"] = sourceOnly,
                ["projectPath"] = project,
                ["steps"] = steps,
                ["elapsedMs"] = stopwatch.ElapsedMilliseconds,
                ["note"] = removedOk && saved
                    ? "Removed, bad wires cleared, saved. Close the project and read the override and " +
                      "every sibling override COLD with lvai_exec_state."
                    : bypassIncomplete
                        ? "A bypass pair named a terminal the hook node does not have (bypassMissing), so " +
                          "NOTHING WAS SAVED. The edit is in LabVIEW's memory only: close the project in the " +
                          "IDE with Don't Save, or restart LabVIEW."
                    : brokeIt
                        ? "The delete left the override NOT executable, so NOTHING WAS SAVED - the file on " +
                          "disk is still the working override. The broken copy is in LabVIEW's memory only: " +
                          "close the project in the IDE with Don't Save (lvai_close_active_project SAVES " +
                          "first and would write it), or restart LabVIEW."
                        : "Not fully done - read failedAtStep. Anything unsaved is in memory only: close " +
                          "the project WITHOUT saving to discard it.",
            }, detail));
        }));

    internal const string ModifiedHelper = "lvai_af_modified_members";

    /// <summary>
    /// The refusal for VIs that carry unsaved edits before this call has changed anything: the
    /// override first, then siblings by name. Null when everything is clean.
    /// </summary>
    internal static (string Kind, string Message)? UnsavedEditsRefusal(
        IReadOnlyCollection<string> modified, string overridePath)
    {
        if (modified.Count == 0) return null;
        const string tail = " They are not this call's edits, so they are not its to save. Save or " +
                            "discard them in the IDE, then call again. Nothing was changed.";
        if (modified.Contains(overridePath, StringComparer.OrdinalIgnoreCase))
            return ("overrideHasUnsavedEdits",
                $"'{Path.GetFileName(overridePath)}' already has unsaved edits." + tail);
        return ("siblingHasUnsavedEdits",
            "Sibling override(s) already have unsaved edits: " +
            string.Join(", ", modified.Select(Path.GetFileName)) + "." + tail);
    }

    /// <summary>Which of <paramref name="vis"/> carry unsaved edits now, or null when it could not be read.</summary>
    private static async Task<(List<string>? Modified, string? Error)> ModifiedAsync(DqmhHeadless headless,
        DqmhTools dqmh, string scripts, string? project, JsonArray steps, IReadOnlyCollection<string> vis,
        int timeoutSeconds, CancellationToken ct)
    {
        if (await headless.EnsureWrapperAsync(scripts, ModifiedHelper, [], project, steps, timeoutSeconds, ct)
            is { } wrapperError)
            return (null, wrapperError);
        var inputs = new Dictionary<string, string>();
        AddArray(inputs, "VI Paths", vis);
        var (values, helperError) = await dqmh.RunDetailedAsync(scripts, ModifiedHelper, inputs, timeoutSeconds, ct);
        if (values is null || helperError is not null || DqmhTools.Failed(values) is { Length: > 0 } )
            return (null, helperError ?? (values is null ? "the helper did not run" : DqmhTools.Failed(values)));
        return (DqmhHeadless.Listed(values, "Modified"), null);
    }

    internal static readonly (string Indicator, string Label)[] RemoveStages =
    [
        ("open vi error", "openOverride"),
        ("bypass error", "bypassSeries"),
        ("delete error", "deleteHook"),
        ("remove bad wires error", "removeBadWires"),
        ("error out", "closeReferences"),
    ];

    /// <summary>
    /// Which listed subVI to delete: the exact spelling LabVIEW reports, how many share it, and the
    /// occurrence to pass - null when it is ambiguous or out of range.
    /// </summary>
    internal static (string? Exact, int Count, int? Occurrence) RemovalTarget(
        IReadOnlyList<string> subVis, string hookName, int? occurrence)
    {
        var matches = AfOverrides.MatchSubVi(subVis, hookName);
        var spellings = matches.Distinct(StringComparer.Ordinal).ToList();
        if (spellings.Count != 1) return (null, matches.Count, null);
        var count = matches.Count;
        var choice = occurrence ?? (count == 1 ? 0 : null);
        return (spellings[0], count, choice is { } c && c < count ? c : null);
    }

    /// <summary>True when the remove turned an executable override into a broken one.</summary>
    internal static bool BrokeOverride(int? stateBefore, int? stateAfter) =>
        stateBefore is not 0 && stateAfter is 0;

    /// <summary>How the hook's nodes sit on the override, read off its AIXML export.</summary>
    internal sealed record HookShapeResult(int Nodes, int SeriesNodes, List<string> ConsumedOutputs,
        List<(string Near, string Far)> Pairs, List<string> Unpaired);

    /// <summary>
    /// The nodes calling <paramref name="hookViName"/> and how many of them are IN SERIES: an output
    /// net that any other element reads. The two exporters spell the target differently - NI's
    /// `C.lvclass\3AHook.vi`, the reader's `C.lvclass:Hook.vi` - so the file name after the last
    /// `:` or `\` is compared. Each consumed output is PAIRED with the input whose wire it bypasses:
    /// `<stem> out` takes `<stem> in`, or NI's `<stem> in (no error)`, matched by name only. An
    /// output with no such input is Unpaired.
    /// Null when the export does not parse.
    /// </summary>
    internal static HookShapeResult? HookShape(string aixml, string hookViName)
    {
        XDocument doc;
        try { doc = XDocument.Parse(aixml); }
        catch (System.Xml.XmlException) { return null; }
        var wanted = LeafName(hookViName);
        var elements = doc.Descendants().ToList();
        var read = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in elements)
        {
            foreach (var net in Pairs(e.Attribute("inputs")?.Value).Select(p => p.Net))
                if (net.Length > 0) read.Add(net);
            foreach (var name in new[] { "cond", "selectin", "timeoutin", "workersin" })
                if (e.Attribute(name)?.Value is { Length: > 0 } v) read.Add(v);
        }
        int nodes = 0, series = 0;
        var consumed = new List<string>();
        var pairs = new List<(string Near, string Far)>();
        var unpaired = new List<string>();
        foreach (var call in elements.Where(e => e.Name.LocalName == "Call"
                     && string.Equals(LeafName(Decode(e.Attribute("target")?.Value ?? "")), wanted,
                         StringComparison.OrdinalIgnoreCase)))
        {
            nodes++;
            var outs = Pairs(call.Attribute("outputs")?.Value)
                .Where(p => p.Net.Length > 0 && read.Contains(p.Net)).Select(p => p.Terminal).ToList();
            if (outs.Count == 0) continue;
            series++;
            // By NAME, wired or not: the pylabview reader leaves the Call Parent node out of its
            // export, so a hook input fed by Call Parent reads unwired there. The helper reads the
            // real source off the diagram, and an input with none fails its bypass stage.
            var hookInputs = Pairs(call.Attribute("inputs")?.Value).Select(p => p.Terminal).ToList();
            foreach (var far in outs.Where(o => !consumed.Contains(o)))
            {
                consumed.Add(far);
                if (BypassInput(far, hookInputs) is { } near) pairs.Add((near, far));
                else unpaired.Add(far);
            }
        }
        return new HookShapeResult(nodes, series, consumed, pairs, unpaired);

        static string Decode(string s) => s.Replace(@"\3A", ":").Replace(@"\5C", @"\");
        static string? BypassInput(string output, List<string> inputs)
        {
            if (!output.EndsWith(" out", StringComparison.Ordinal)) return null;
            var stem = output[..^4];
            return inputs.FirstOrDefault(i => i == stem + " in")
                   ?? inputs.FirstOrDefault(i => i == stem + " in (no error)");
        }
        static string LeafName(string s) => s[(s.LastIndexOfAny([':', '\\']) + 1)..];
        static IEnumerable<(string Terminal, string Net)> Pairs(string? list) =>
            (list ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Split(':', 2))
                .Where(p => p.Length == 2)
                .Select(p => (p[0], p[1]));
    }

    /// <summary>
    /// The subVI nodes a hook name may match: every top-level subVI except the Call Parent node.
    /// CALL PARENT IS IN SubVIs[] TOO, measured 2026-10-10 (LabVIEW 2026 Q3): besides its own node
    /// class CallParentNode it is listed with the PARENT's VI Name, e.g.
    /// `Actor Framework.lvlib:Actor.lvclass:Actor Core.vi` on an Actor Core override. A hook name
    /// such as "Actor Core" would otherwise select it, and the remove would delete Call Parent.
    /// An override keeps its parent's file name, so that name is what is left out.
    /// </summary>
    internal static List<string> HookCandidates(IEnumerable<string> subVis, string overridePath)
    {
        var parentFile = Path.GetFileName(overridePath);
        return [.. subVis.Where(n =>
            !string.Equals(n, parentFile, StringComparison.OrdinalIgnoreCase)
            && !n.EndsWith(":" + parentFile, StringComparison.OrdinalIgnoreCase))];
    }

    /// <summary>The class's other AF lifecycle overrides, as absolute paths that exist.</summary>
    internal static List<string> SiblingOverrides(OverrideTarget target)
    {
        LvClass.ClassInfo info;
        try { info = LvClass.Read(target.ClassPath); }
        catch (Exception e) when (e is InvalidDataException or System.Xml.XmlException or IOException) { return []; }
        return [.. info.Members
            .Where(m => AfOverrides.Lifecycle(m.Name) is not null && m.Url.Length > 0)
            .Select(m => Path.GetFullPath(Path.Combine(info.Path, m.Url.Replace('/', '\\'))))
            .Where(p => File.Exists(p) && !string.Equals(p, target.OverridePath, StringComparison.OrdinalIgnoreCase))];
    }

    // ================================================================== shared

    internal sealed record OverrideTarget(string OverridePath, string ClassPath, LvClass.ClassInfo Info,
                                          string? Lifecycle);

    /// <summary>The override and its class, checked from the files: both exist and the class lists it.</summary>
    internal static (OverrideTarget? Target, string? Refusal) Target(string overridePath, string classPath)
    {
        var vi = Path.GetFullPath((overridePath ?? "").Trim());
        var cls = Path.GetFullPath((classPath ?? "").Trim());
        if (!File.Exists(cls)) return (null, Json.Error("classNotFound", $"No .lvclass at '{cls}'."));
        if (!File.Exists(vi)) return (null, Json.Error("fileNotFound", $"No override VI at '{vi}'."));
        LvClass.ClassInfo info;
        try { info = LvClass.Read(cls); }
        catch (Exception e) when (e is InvalidDataException or System.Xml.XmlException or IOException)
        {
            return (null, Json.Error("classUnreadable", $"'{cls}' could not be read: {e.Message}"));
        }
        if (!info.Members.Any(m => string.Equals(m.Name, Path.GetFileName(vi), StringComparison.OrdinalIgnoreCase)))
            return (null, Json.Error("overrideNotAMember",
                $"'{info.ClassName}' does not list '{Path.GetFileName(vi)}'. Create the override with " +
                "lvai_create_override first.", new { classPath = cls }));
        return (new OverrideTarget(vi, cls, info, AfOverrides.Lifecycle(Path.GetFileName(vi))), null);
    }

    internal static AfOverrides.HookRequest Request(AfOverrides.Shape shape, OverrideTarget target,
        bool? wireError, string? sourceHook, string? prefix, string? hookClassIn, string? hookClassOut,
        string? hookErrorIn, string? hookErrorOut, bool allowHandleErrorBeforeCallParent)
    {
        var cls = prefix is { Length: > 0 } ? prefix : target.Info.ClassName;
        var pane = target.Lifecycle is { } m ? AfOverrides.PaneFor(m, cls)! : AfOverrides.PlainPane(cls);
        var hin = hookClassIn is { Length: > 0 } ? hookClassIn : $"{target.Info.ClassName} in";
        var hout = hookClassOut is { Length: > 0 } ? hookClassOut : $"{target.Info.ClassName} out";
        var ein = hookErrorIn is { Length: > 0 } ? hookErrorIn : "error in";
        var eout = hookErrorOut is { Length: > 0 } ? hookErrorOut : "error out";
        return new AfOverrides.HookRequest(shape, pane, wireError, hin, hout, ein, eout,
            sourceHook, hout, eout, allowHandleErrorBeforeCallParent);
    }

    /// <summary>`extraTerminalsJson`: null when not given; keys panel, hookIn, hookOut, nothing else.</summary>
    internal static (List<AfOverrides.ExtraWire>? Extras, string? Error) ParseExtras(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return (null, null);
        JsonNode? root;
        try { root = JsonNode.Parse(json); }
        catch (System.Text.Json.JsonException e) { return (null, $"extraTerminalsJson is not JSON: {e.Message}"); }
        if (root is not JsonArray items)
            return (null, "extraTerminalsJson must be a JSON array of {\"panel\",\"hookIn\",\"hookOut\"} objects.");
        var extras = new List<AfOverrides.ExtraWire>();
        foreach (var item in items)
        {
            if (item is not JsonObject o)
                return (null, "Each entry of extraTerminalsJson is an object {\"panel\",\"hookIn\",\"hookOut\"}.");
            var unknown = o.Select(kv => kv.Key).Where(k => k is not ("panel" or "hookIn" or "hookOut")).ToList();
            if (unknown.Count > 0)
                return (null, $"extraTerminalsJson: unknown key(s) {string.Join(", ", unknown)} - only panel, hookIn, hookOut.");
            string? S(string k) => o[k] is JsonValue v && v.TryGetValue<string>(out var s) && s.Trim().Length > 0 ? s.Trim() : null;
            if (S("panel") is not { } panel)
                return (null, "Each entry of extraTerminalsJson names the override's terminal as \"panel\".");
            if (S("hookIn") is null && S("hookOut") is null)
                return (null, $"extraTerminalsJson entry '{panel}' names no hook terminal (hookIn, hookOut).");
            extras.Add(new(panel, S("hookIn"), S("hookOut")));
        }
        return (extras, null);
    }

    /// <summary>What the dry-run read reported about the override's diagram.</summary>
    internal sealed record Diagram(List<string> PanelNames, Dictionary<string, int> WireEnds,
                                   List<string> SubVis, List<string> NodeClasses)
    {
        internal static Diagram From(IReadOnlyList<LvValuesXml.Value> read)
        {
            var names = DqmhTools.Strings(read, "Panel Terminal Names");
            var ends = DqmhTools.Strings(read, "Panel Wire Ends");
            var map = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < names.Count && i < ends.Count; i++)
                if (int.TryParse(ends[i], out var n)) map[names[i]] = Math.Max(n, map.GetValueOrDefault(names[i]));
            return new Diagram([.. names.Where(n => n.Length > 0)], map,
                DqmhHeadless.Listed(read, "SubVI Names"), DqmhHeadless.Listed(read, "Node Classes"));
        }
    }

    private static JsonObject Detail(AfOverrides.HookPlan plan, AfOverrides.HookRequest request,
        ViTerminals.Result hook, Diagram diagram, OverrideTarget target, string hookPath)
    {
        var detail = new JsonObject
        {
            ["overridePath"] = target.OverridePath,
            ["method"] = request.Pane.Method,
            ["pane"] = request.Pane.ToJson(),
            ["hook"] = hookPath,
            ["hookInputs"] = new JsonArray([.. hook.Inputs.Select(t => (JsonNode)$"{t.Name} ({t.Connection ?? "?"})")]),
            ["hookOutputs"] = DqmhHeadless.Array(hook.Outputs.Select(t => t.Name)),
            ["panelTerminals"] = DqmhHeadless.Array(diagram.PanelNames),
            // The wire ends the series checks decide on (2 = one plain wire, more = branched),
            // reported so a refusal or a dry run can be checked against the diagram.
            ["panelWireEnds"] = new JsonObject([.. diagram.WireEnds.Select(e =>
                new KeyValuePair<string, JsonNode?>(e.Key, e.Value))]),
            ["subVisOnDiagram"] = DqmhHeadless.Array(diagram.SubVis),
            ["callParentSeen"] = diagram.NodeClasses.Contains("CallParentNode"),
            ["plan"] = plan.ToJson(),
        };
        if (plan.Warnings.Count > 0) detail["warnings"] = DqmhHeadless.Array(plan.Warnings);
        return detail;
    }

    private static string Refuse(AfOverrides.HookPlan plan, AfOverrides.HookRequest request, JsonObject? detail)
    {
        var first = plan.Problems[0];
        var body = detail ?? new JsonObject { ["method"] = request.Pane.Method, ["plan"] = plan.ToJson() };
        body["problems"] = new JsonArray([.. plan.Problems.Select(p => (JsonNode)new JsonObject
        {
            ["kind"] = p.Kind, ["message"] = p.Message,
        })]);
        if (detail is null && plan.Warnings.Count > 0) body["warnings"] = DqmhHeadless.Array(plan.Warnings);
        return Json.Error(first.Kind, first.Message + " Nothing was changed.", body);
    }

    internal async Task<(string? Project, string? Error)> EnsureProjectAsync(
        string? projectPath, JsonArray steps, int timeoutSeconds, CancellationToken ct)
    {
        var actions = new ActionTools();
        if (projectPath is { Length: > 0 })
        {
            var full = Path.GetFullPath(projectPath);
            var opened = JsonNode.Parse(await actions.OpenFileAsync(viPath: null,
                projectPath: full, checkActive: true,
                timeoutSeconds, ct: ct));
            steps.Add(new JsonObject { ["step"] = "openProject", ["answer"] = opened?.DeepClone() });
            if (opened?["projectBecameActive"]?.GetValue<bool>() is false)
                return (null, Json.Error("projectDidNotBecomeActive",
                    "The project did not become active, and every helper here reaches LabVIEW through " +
                    "Project:Active Project.", new JsonObject { ["steps"] = steps.DeepClone() }));
            return (full, null);
        }
        var (active, note, path) = await actions.ProjectIsActiveAsync(timeoutSeconds, ct);
        if (active is not true || string.IsNullOrEmpty(path))
            return (null, Json.Error("noActiveProject",
                "No project is active. Pass projectPath, or open the class's project with lvai_open_file.",
                new { activeProjectCheck = note }));
        return (path, null);
    }

    private async Task<JsonObject> SaveAsync(DqmhHeadless headless, DqmhTools dqmh, string scripts,
        string? project, JsonArray steps, IReadOnlyCollection<string> vis, string classPath,
        bool onlyIfModified, int timeoutSeconds, CancellationToken ct)
    {
        if (await headless.EnsureWrapperAsync(scripts, SaveHelper, [], project, steps, timeoutSeconds, ct)
            is { } wrapperError)
            return new JsonObject { ["ok"] = false, ["error"] = JsonNode.Parse(wrapperError) };
        var inputs = new Dictionary<string, string>
        {
            ["Class Path"] = classPath,
            ["Only If Modified"] = onlyIfModified ? "true" : "false",
        };
        AddArray(inputs, "VI Paths", vis);
        var (values, helperError) = await dqmh.RunDetailedAsync(scripts, SaveHelper, inputs, timeoutSeconds, ct);
        if (values is null || helperError is not null)
            return new JsonObject { ["ok"] = false, ["helperError"] = helperError };
        var failed = FirstFailedStage(values, SaveStages);
        return new JsonObject
        {
            ["ok"] = failed is null,
            ["failedAtStep"] = failed?.Label,
            ["errorCode"] = failed is null ? null : StageCode(values, failed.Value.Indicator),
            ["saved"] = DqmhHeadless.Array(DqmhHeadless.Listed(values, "Saved")),
            ["skippedUnmodified"] = DqmhHeadless.Array(DqmhHeadless.Listed(values, "Skipped")),
        };
    }

    internal static readonly (string Indicator, string Label)[] SaveStages =
    [
        ("class open error", "openClass"),
        ("save vi error", "saveVi"),
        ("save class error", "saveClass"),
        ("error out", "closeReferences"),
    ];

    /// <summary>A VI's controls and indicators with their pane connection, off its AIXML export.</summary>
    private async Task<(ViTerminals.Result? Terms, string? Error)> TerminalsAsync(
        string vi, int timeoutSeconds, CancellationToken ct)
    {
        // Read by our reader, so a hook's terminals are read without NI's service.
        var (aixml, code, message) = await BackendRoute.ExportAsync(vi, "af-hook", timeoutSeconds, ct);
        if (code != 0 || aixml is null) return (null, message);
        return ViTerminals.Parse(aixml) is { } parsed ? (parsed, null) : (null, "the export did not parse");
    }

    /// <summary>Our layout over an override whose wires this call scripted, saved in place; a layout
    /// that does not finish puts the saved override back (DiagramCleanup).</summary>
    private async Task<JsonObject> LayOutAsync(string vi, JsonArray steps, int timeoutSeconds, CancellationToken ct)
    {
        var cleaned = await new DiagramCleanup().RunAsync(vi, timeoutSeconds, ct);
        steps.Add(cleaned.DeepClone());
        return cleaned;
    }

    /// <summary>The saved override made source only - NI's override provider writes compiled code
    /// into it (Branch_Retest, 2026-11-12); the project is closed for the strip and opened again.</summary>
    private async Task<JsonObject?> SourceOnlyAsync(string vi, string? project, JsonObject? cleanUp, JsonArray steps,
                                                    int timeoutSeconds, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(project)) return null;
        var step = await new DiagramCleanup().SourceOnlyInProjectAsync(vi, project, timeoutSeconds, ct);
        steps.Add(step.DeepClone());
        DiagramCleanup.NoteStripped(cleanUp, step);
        return step;
    }

    // ------------------------------------------------------------------ reading helper output

    internal static ( string Indicator, string Label)? FirstFailedStage(
        IReadOnlyList<LvValuesXml.Value> values, (string Indicator, string Label)[] stages)
    {
        foreach (var stage in stages)
            if (StageCode(values, stage.Indicator) is { } code && code != 0) return stage;
        return null;
    }

    internal static int? StageCode(IReadOnlyList<LvValuesXml.Value> values, string name)
    {
        var xml = values.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)).Xml;
        if (string.IsNullOrEmpty(xml)) return null;
        var match = Regex.Match(xml, "<Name>code</Name>\\s*<Val>(-?\\d+)</Val>");
        return match.Success && int.TryParse(match.Groups[1].Value, out var code) ? code : null;
    }

    internal static string? StageSource(IReadOnlyList<LvValuesXml.Value> values, string name)
    {
        var xml = values.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)).Xml;
        if (string.IsNullOrEmpty(xml)) return null;
        var match = Regex.Match(xml, "<Name>source</Name>\\s*<Val>(.*?)</Val>", RegexOptions.Singleline);
        return match.Success && match.Groups[1].Value.Length > 0 ? match.Groups[1].Value : null;
    }

    private static int? Int(string? text) => int.TryParse(text, out var n) ? n : null;

    private static void AddArray(Dictionary<string, string> inputs, string name, IEnumerable<string> values)
    {
        // An EMPTY array is left out: without a template element the run helper answers 1103.
        var list = values.ToList();
        if (list.Count > 0) inputs[name] = DqmhFrameTools.StringArrayXml(name, list);
    }
}
