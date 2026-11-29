using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Lvai;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Actor Framework message classes.
///
/// WHY THIS IS NOT AIXML. A message class must override <c>Message.lvclass:Do.vi</c>, and a
/// GENERATED override is not executable whatever is on its diagram - measured down to a
/// pass-through with zero nodes, with NI's own child as a control at execState 1. Four explanations
/// were tested and refuted, including <c>NI.ClassItem.Flags</c>. So nothing here authors a diagram.
///
/// WHAT IT DOES INSTEAD is drive NI's own Message Maker, the code behind the IDE's
/// "Actor Framework -> Create Messages for Actor" menu item. <c>Copy Class.vi</c> clones
/// <c>Message Template.lvclass</c> - whose <c>Do.vi</c> is already a real override - and the rest of
/// <c>Build Do.vi</c>'s and <c>Build Send.vi</c>'s chains rewire it onto the actor method and build
/// the Send VI. docs/labview-actor-framework.md has every pane and every trap.
///
/// TWO STEPS OF NI'S OWN CHAINS ARE DELIBERATELY OMITTED, and both for the same reason.
/// <c>FP.Open</c> is skipped because the helper has no window to show; and
/// <c>Replace Actor if Using PPL.vi</c> / <c>Replace Enqueue if Using PPL.vi</c> are skipped because
/// they take a <c>ref{LV.TargetItem}</c>, whose only public source is <c>mxLvGetItem.vi</c> and a
/// <c>NIIM</c> typedef that AIXML cannot build. Omitting them is sound outside packed libraries;
/// A MESSAGE FOR AN ACTOR INSIDE A .lvlibp IS THEREFORE OUT OF SCOPE and says so rather than
/// producing something subtly unwired.
/// </summary>
[McpServerToolType]
internal sealed class ActorFrameworkTools(LvaiConnection connection)
{
    private const string HelperAixmlFileName = "lvai_create_message_class.xml";

    /// <summary>The Actor Framework's own base class, relative to a LabVIEW installation root.</summary>
    private const string ActorRelative = @"vi.lib\ActorFramework\Actor\Actor.lvclass";

    private const string MessageRelative = @"vi.lib\ActorFramework\Message\Message.lvclass";

    private const string TemplateRelative =
        @"resource\Framework\Providers\MessageMakerProvider\_Message Maker\_templates\" +
        @"Message Template\Message Template.lvclass";

    /// <summary>How far up an inheritance chain to look for Actor.lvclass before giving up.</summary>
    private const int MaxAncestorWalk = 16;

    [McpServerTool(Name = "lvai_create_message_class", Destructive = true, OpenWorld = true,
        Title = "Create an Actor Framework message class for one actor or interface method")]
    [Description("""
        AF: create an Actor Framework MESSAGE class for one public method of an actor OR OF AN
        INTERFACE - the class, one private data field per method parameter, the `Do.vi` override
        calling the method and `Send <Method>.vi`. MUTATING. Drives NI's Message Maker; never
        author Do.vi yourself (a generated override is always eBad).
        INTERFACE MESSAGE (how a nested actor reports to its caller without knowing its class):
        pass the interface's .lvclass as actorClassPath; Do.vi casts the receiving actor to the
        interface and calls the method (`targetIsInterface`).
        Needs a project OPEN and ACTIVE (Error 1055 otherwise; pass projectPath to open it). A
        class must descend from Actor.lvclass. Put the actor in its LIBRARY FIRST - order: class,
        methods, library, messages; an actor added to a .lvlib afterwards leaves every Do.vi eBad
        and the repair is rebuilding the messages.
        The class is saved at the end; `verify` (`fields`, `members`) is read from the saved file.
        It is then LISTED in the project (`projectEntry`): the project is saved, closed for the
        file edit and opened again ONLY if it was active before the call - a project this call
        opened is left closed (`projectLeftClosed`). Not while agents share LabVIEW (`notListed`).
        """)]
    public async Task<string> CreateMessageClassAsync(
        [Description("""
            Absolute path to the actor's .lvclass (it must descend from Actor.lvclass), or to an
            INTERFACE's .lvclass for an interface message.
            """)]
        string actorClassPath,
        [Description("""
            The actor (or interface) method to call, e.g. "Increment". Must be a PUBLIC member beside the class on
            disk (`methodNotPublic` otherwise); its non-class, non-error inputs become the payload.
            """)]
        string actorMethodName,
        [Description("Name of the new message class; defaults to \"<method> Msg\".")]
        string? className = null,
        [Description("""
            Folder for the message class; defaults to `<method> Msg` beside the actor's folder.
            EVERY message needs its own folder (two in one answer Error 1055), e.g.
            `<actor folder>\..\<Actor> Messages\<Method> Msg`.
            """)]
        string? directory = null,
        [Description("The .lvproj to open first; omit only when one is already active.")]
        string? projectPath = null,
        [Description("""
            Template to clone; defaults to NI's `Message Template.lvclass`. Never pass
            `Concrete Message Template.lvclass` (no Send Template.vi, Error 7).
            """)]
        string? templatePath = null,
        [Description("Parent of the new class. Defaults to Actor Framework's Message.lvclass")]
        string? parentClassPath = null,
        [Description("Where to keep the generated helper VI")] string? helperViPath = null,
        [Description("The helper's AIXML source; defaults to the scripts folder's copy")]
        string? helperAixmlPath = null,
        [Description("Regenerate the helper VI even when it exists")] bool regenerateHelper = false,
        [Description("Local budget in seconds")] int timeoutSeconds = 300,
        [Description(AixmlBackend.RouteParameterDescription)] string? backend = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(backend, "lvai_create_message_class", async () =>
        {
            if (!File.Exists(actorClassPath))
                throw new FileNotFoundException($"No .lvclass at '{actorClassPath}'.",
                    actorClassPath);

            var actorFull = Path.GetFullPath(actorClassPath);
            var actorFolder = Path.GetDirectoryName(actorFull)
                ?? throw new InvalidOperationException($"'{actorFull}' has no directory.");

            // The method is named, not pathed, because it must be a MEMBER - and a member's file
            // sits beside the class. Accepting either spelling costs one line and removes a whole
            // class of "did you mean Increment or Increment.vi" round trips.
            var methodBase = actorMethodName.EndsWith(".vi", StringComparison.OrdinalIgnoreCase)
                ? actorMethodName[..^3] : actorMethodName;
            if (methodBase.Length == 0)
                return Json.Error("badArguments",
                    "actorMethodName is empty; pass the method's name, e.g. \"Increment\".");

            var methodFile = methodBase + ".vi";
            var methodPath = Path.Combine(actorFolder, methodFile);

            var actorInfo = LvClass.Read(actorFull);
            var member = actorInfo.Members.FirstOrDefault(m =>
                string.Equals(m.Name, methodFile, StringComparison.OrdinalIgnoreCase));
            if (member is null)
                return Json.Error("notAClassMember",
                    $"'{methodFile}' is not a member of '{actorInfo.ClassName}'. A message is " +
                    "built from the actor's own public method, so the method has to be one.",
                    new JsonObject
                    {
                        ["classPath"] = actorFull,
                        ["members"] = new JsonArray(
                            [.. actorInfo.Members.Select(m => (JsonNode)m.Name!)]),
                    });

            // THE MESSAGE IS NOT IN THE ACTOR'S SCOPE. Its Do.vi is a member of the MESSAGE class,
            // which neither descends from the actor nor exists yet to be named a friend, so a
            // protected, private or community method is one Do.vi cannot call - and Copy Class.vi
            // has already written the half-built class by the time that shows. The description
            // always said "a PUBLIC member"; this is the check it promised. Reasoned from the
            // scope rules, not measured on a run.
            if (!IsPublicScope(member.Scope))
                return Json.Error("methodNotPublic",
                    $"'{methodFile}' is {member.Scope} in '{actorInfo.ClassName}'. A message's " +
                    "Do.vi lives in the message class, outside the actor's scope, so it can only " +
                    "call a PUBLIC method. Make the method public, or give the actor a public " +
                    "method that calls it, and build the message for that one.",
                    new { methodPath, scope = member.Scope });

            if (!File.Exists(methodPath))
                return Json.Error("methodFileMissing",
                    $"'{actorInfo.ClassName}' lists '{methodFile}' but there is no file at " +
                    $"'{methodPath}'. The Message Maker reads the method's front panel, so the " +
                    "file has to be there.",
                    new { methodPath });

            // WALKING THE PARENT LINKS DOES TWO JOBS AT ONCE: it proves the class really is an
            // actor, and the Actor.lvclass it lands on names the installation - so the template and
            // the message parent come from the SAME LabVIEW as the actor rather than from a guess.
            //
            // AN INTERFACE IS A TARGET TOO, and has no Actor above it to walk to. Measured
            // 2026-11-27 on LabVIEW 2026: the same Message Maker chain run on an interface and its
            // dynamic method ends in a Do.vi that casts `Actor in` to the interface (the class
            // constant on both To More Specific Class nodes) and calls the interface method, with
            // Do.vi and the Send VI at execState 1 read cold. This check refused it as
            // `notAnActor` until then, and a message for an interface method cost a donor actor
            // class, a swap and a clean-up. Its installation is the LabVIEW in use.
            var installRoot = ActorInstallationRoot(actorFull);
            if (installRoot is null && actorInfo.IsInterface)
                installRoot = LabViewRoots.InUse().FirstOrDefault(root =>
                    File.Exists(Path.Combine(root, MessageRelative)));
            if (installRoot is null && !actorInfo.IsInterface)
                return Json.Error("notAnActor",
                    $"'{actorInfo.ClassName}' is neither an interface nor a descendant of " +
                    "Actor Framework.lvlib:Actor.lvclass, so a message for it would have nothing " +
                    "to deliver to. Create it with lvai_create_class and parentClassPath pointing " +
                    "at vi.lib\\ActorFramework\\Actor\\Actor.lvclass first - or build the message " +
                    "for an interface the receiving actor implements.",
                    new JsonObject
                    {
                        ["classPath"] = actorFull,
                        ["ancestors"] = new JsonArray(
                            [.. actorInfo.Ancestors.Select(a => (JsonNode)a!)]),
                    });
            if (installRoot is null && !(templatePath is { Length: > 0 } && parentClassPath is { Length: > 0 }))
                return Json.Error("actorFrameworkNotFound",
                    "No LabVIEW installation with vi.lib\\ActorFramework\\Message\\Message.lvclass was " +
                    "found for this interface message (an interface has no Actor ancestor that names " +
                    "one). Start LabVIEW, or pass templatePath and parentClassPath.",
                    new { classPath = actorFull });

            var name = className is { Length: > 0 } ? className : $"{methodBase} Msg";
            var destination = Path.GetFullPath(directory is { Length: > 0 }
                ? directory
                : Path.Combine(Path.GetDirectoryName(actorFolder) ?? actorFolder, name));

            var newClassPath = Path.Combine(destination, name + ".lvclass");
            if (File.Exists(newClassPath))
                return Json.Error("messageClassExists",
                    $"'{newClassPath}' already exists. Copy Class.vi does not overwrite, and " +
                    "LabVIEW answers Error 1357 for a path it already holds in memory. Delete the " +
                    "folder with the project CLOSED, or pass a different className or directory.",
                    new { newClassPath });

            var template = templatePath is { Length: > 0 }
                ? Path.GetFullPath(templatePath) : Path.Combine(installRoot!, TemplateRelative);
            if (!File.Exists(template))
                return Json.Error("templateMissing",
                    $"No message template at '{template}'.", new { templatePath = template });

            var parent = parentClassPath is { Length: > 0 }
                ? Path.GetFullPath(parentClassPath) : Path.Combine(installRoot!, MessageRelative);
            if (!File.Exists(parent))
                return Json.Error("messageParentMissing",
                    $"No Message.lvclass at '{parent}'.", new { parentClassPath = parent });

            var aixml = helperAixmlPath ?? (StatusTools.ScriptsDirectory() is { } scripts
                ? Path.Combine(scripts, HelperAixmlFileName) : null)
                ?? throw new FileNotFoundException(
                    "The helper's AIXML source could not be located: no scripts folder next to " +
                    "the exe (lvai_status reports it as scriptsDirectory). Pass helperAixmlPath " +
                    $"explicitly, pointing at {HelperAixmlFileName}.");
            if (!File.Exists(aixml))
                throw new FileNotFoundException($"No helper AIXML at '{aixml}'.", aixml);

            var helperVi = Path.GetFullPath(helperViPath ?? Path.Combine(
                AixmlBackend.HelperFolder(), "lvai_create_message_class.vi"));
            if (Path.GetDirectoryName(helperVi) is { Length: > 0 } folder)
                Directory.CreateDirectory(folder);

            var steps = new JsonArray();
            var (builtVi, failure, helperGenerated) = await BackendRoute.HelperAsync(aixml, helperVi,
                regenerateHelper, () => GenerateHelperAsync(aixml, helperVi, timeoutSeconds, ct),
                timeoutSeconds, ct);
            if (failure is not null) return failure;
            helperVi = builtVi;

            // WAS THE PROJECT ALREADY ACTIVE? Only then is it opened again after the entry is
            // written. An AF build (request of 2026-11-28, point 1) found the project left open
            // after a call that had opened it itself - and the next class tool, which needs it
            // closed, had to close it first.
            var wasActive = false;
            if (projectPath is { Length: > 0 })
            {
                var (activeBefore, _, activePathBefore) = await new ActionTools(connection)
                    .ProjectIsActiveAsync(timeoutSeconds, ct, BackendRoute.Current);
                wasActive = activeBefore == true && activePathBefore is { Length: > 0 }
                            && string.Equals(Path.GetFullPath(activePathBefore), Path.GetFullPath(projectPath),
                                             StringComparison.OrdinalIgnoreCase);
            }
            else wasActive = true;   // no projectPath: the caller's active project is used and kept

            if (projectPath is { Length: > 0 })
            {
                var opened = await new ActionTools(connection).OpenFileAsync(
                    viPath: null, viName: null, projectPath: Path.GetFullPath(projectPath),
                    projectName: Path.GetFileName(projectPath),
                    checkActive: true, timeoutSeconds, ct: ct);
                steps.Add(new JsonObject { ["step"] = "openProject", ["answer"] = Read(opened) });
                if ((Read(opened) as JsonObject)?["projectBecameActive"]?.GetValue<bool>() is false)
                    return Json.Error("projectDidNotBecomeActive",
                        "The project did not become active, and every Message Maker step reaches " +
                        "LabVIEW through Project:Active Project - they would all answer Error " +
                        "1055. The measured cause is LabVIEW not having the foreground.",
                        new JsonObject { ["steps"] = steps });
            }

            Directory.CreateDirectory(destination);

            // Every value crosses as a STRING - that is the runner's contract on the way in.
            var inputs = new JsonObject
            {
                ["destination directory"] = destination,
                ["class name"] = name,
                ["template path"] = template,
                ["parent class path"] = parent,
                ["actor class path"] = actorFull,
                ["actor method path"] = methodPath,
                ["actor method name"] = methodBase,
            };

            var answer = await new RunTools(connection).RunViAndReadValuesAsync(
                helperVi, inputs.ToJsonString(), includeRawXml: false, helperViPath: null,
                helperAixmlPath: null, regenerateHelper: false, timeoutSeconds, ct: ct);

            steps.Add(new JsonObject { ["step"] = "messageMaker", ["answer"] = Read(answer) });
            if (BackendRoute.RunRefusal(answer) is { } refusal)
                return Json.Error(refusal, "The Message Maker helper did not run - `steps` holds why.",
                    new JsonObject { ["steps"] = steps });

            var values = Values(answer);

            // ONE STAGE PER NI VI, IN ORDER, so a failure names the step that produced it rather
            // than the run as a whole. Reading them all and reporting the FIRST non-zero is what
            // turns "it failed" into "Copy Class refused because the class exists".
            foreach (var (stage, label) in Stages)
                if (StageCode(values, stage) is { } code && code != 0)
                    return Json.Document(new JsonObject
                    {
                        ["ok"] = false,
                        ["failedAtStep"] = label,
                        ["errorCode"] = code,
                        ["errorSource"] = StageSource(values, stage),
                        ["classPath"] = newClassPath,
                        ["helperViPath"] = helperVi,
                        ["helperAixmlPath"] = Path.GetFullPath(aixml),
                        ["helperGenerated"] = helperGenerated,
                        ["steps"] = steps,
                        ["note"] = "The Message Maker stopped at this step. Nothing later ran, so " +
                            "the class on disk is half-built - delete its folder with the project " +
                            "CLOSED before calling again, because Copy Class.vi does not overwrite.",
                    });

            // ASK THE FILE, NOT THE RUN. Every stage reporting 0 is exactly what the unsaved-class
            // defect also produced, so the payload field and the member list are read back off disk.
            var verify = new JsonObject();
            var verified = File.Exists(newClassPath);
            if (verified)
            {
                var info = LvClass.Read(newClassPath);
                verify["members"] = new JsonArray(
                    [.. info.Members.Select(m => (JsonNode)m.Name!)]);
                verify["inheritsFrom"] = info.BaseClass?.Name;

                // BOTH MEMBERS MUST BE LISTED. Measured 2026-11-27: one run answered 0 at every
                // stage and saved a class that still listed the template's `Send Template.vi`
                // beside a `Send <Method>.vi` on disk - Do.vi and the Send VI eBad, and this
                // answer would have said ok (the next run in the same session was sound; the
                // cause is open). So membership gates `ok`.
                var sendName = Scalar(values, "new send method") is { Length: > 0 } send
                    ? Path.GetFileName(send) : $"Send {methodBase}.vi";
                var expected = new[] { "Do.vi", sendName };
                var unlisted = expected.Where(e => !info.Members.Any(m =>
                    string.Equals(m.Name, e, StringComparison.OrdinalIgnoreCase))).ToList();
                verify["membersMissing"] = new JsonArray([.. unlisted.Select(u => (JsonNode)u)]);
                if (unlisted.Count > 0) verified = false;

                // THE PARENT MUST BE A LINK, NOT THE GENEOLOGY. Reported 2026-11-27 (server 3.2.9,
                // LabVIEW 2026 64-bit): an interface message saved with no `Parent Libraries` item,
                // `inheritsFrom` still read `Message.lvclass` off the decoded Geneology, and the Send
                // VI was eBad ("Wire: Class conflict") - the class derived from LabVIEW Object.
                // `inheritsFrom` falls back to the Geneology by design, so the gate reads the
                // links themselves.
                var linked = LinksParent(info, parent);
                verify["parentLinked"] = linked;
                verify["parentLinks"] = new JsonArray([.. info.ParentLinks.Select(p => (JsonNode)p.Name)]);
                if (!linked) verified = false;
                verify["privateDataBytes"] = info.PrivateDataBytes;

                // THE PAYLOAD FIELD IS THE CHECK THAT MATTERS. Its absence is exactly what the
                // unsaved-class defect produced while every stage still reported 0, so it is read
                // back off the file rather than inferred from `payload control count`.
                var read = await ClassBindTools.PrivateDataFields.ReadAsync(
                    info.Path, timeoutSeconds, ct: ct);
                if (read.Unavailable is { } why) verify["fieldsNote"] = why;
                else
                    verify["fields"] = new JsonArray(
                        [.. (read.Types ?? []).Select(f => (JsonNode)new JsonObject
                        {
                            ["label"] = f.Label, ["type"] = f.Type, ["detail"] = f.Detail,
                        })]);

                verify["source"] = "the saved .lvclass, read with pylabview - no LabVIEW involved";
            }

            // NO COMPILED CODE IN A WRITTEN VI. Message Maker's Build Do.vi saves Do.vi from the
            // project's instance, where it was just compiled - measured 2026-10-17 in the AFDemo2
            // build: Do.vi carried a VICD block, Send <Method>.vi from the same call did not. Both
            // are checked off their own resource map; one that carries VICD is stripped through
            // pylabview with the project CLOSED (an edit under a loaded VI is served stale), and
            // the file is checked again.
            var sendPath = Scalar(values, "new send method");
            var doPath = Path.Combine(destination, "Do.vi");
            JsonObject? compiled = null;
            string? closedForStrip = null;
            if (verified)
            {
                var carrying = new[] { doPath, sendPath }
                    .Where(p => p is { Length: > 0 } && BulkTools.ContainsCompiledCode(p!))
                    .Select(p => p!).ToList();
                compiled = new JsonObject { ["found"] = new JsonArray([.. carrying.Select(p => (JsonNode)p)]) };
                if (carrying.Count > 0)
                {
                    var closed = await new CloseTools(connection).CloseActiveProjectAsync(
                        projectPath: projectPath is { Length: > 0 } ? Path.GetFullPath(projectPath) : null,
                        timeoutSeconds: timeoutSeconds, ct: ct, backend: BackendRoute.Current);
                    steps.Add(new JsonObject { ["step"] = "closeProjectForStrip", ["answer"] = Read(closed) });
                    closedForStrip = (Read(closed) as JsonObject)?["projectSweep"]?["projectPath"]?.GetValue<string>();
                    var stripped = new JsonArray();
                    var left = new JsonArray();
                    foreach (var vi in carrying)
                    {
                        var strip = await new DiagramCleanup(connection).StripCompiledAsync(vi, timeoutSeconds, ct);
                        steps.Add(new JsonObject { ["step"] = "stripCompiled", ["vi"] = vi, ["answer"] = strip });
                        (BulkTools.ContainsCompiledCode(vi) ? left : stripped).Add(vi);
                    }
                    compiled["stripped"] = stripped;
                    compiled["stillCompiled"] = left;
                    compiled["projectLeftOpen"] = false;
                    verified = left.Count == 0;
                }
            }

            var projectEntry = verified
                ? await ListInProjectAsync(projectPath is { Length: > 0 } ? projectPath : closedForStrip,
                                           newClassPath, name, steps, timeoutSeconds, ct, reopen: wasActive)
                : null;

            // EVERY FILE-LEVEL CHECK WAS GREEN for the 3.2.9 report's class whose Send VI was eBad,
            // so `ok` also asks LabVIEW whether both members compile.
            JsonObject? execState = null;
            if (verified)
            {
                var headless = new DqmhHeadless(connection);
                var doState = await headless.ExecStateAsync(doPath, timeoutSeconds, ct);
                int? sendState = sendPath is { Length: > 0 }
                    ? await headless.ExecStateAsync(sendPath, timeoutSeconds, ct) : null;
                execState = new JsonObject { ["Do.vi"] = doState, [Path.GetFileName(sendPath ?? "Send")] = sendState };
                if (doState != 1 || sendState != 1) verified = false;
            }

            return Json.Document(new JsonObject
            {
                ["ok"] = verified,
                ["projectEntry"] = projectEntry,
                ["execState"] = execState,
                ["compiledCode"] = compiled,
                ["classPath"] = newClassPath,
                ["sendMethodPath"] = sendPath,
                ["doMethodPath"] = doPath,
                ["payloadControlCount"] = Scalar(values, "payload control count"),
                ["actorClassPath"] = actorFull,
                ["targetIsInterface"] = actorInfo.IsInterface,
                ["actorMethodPath"] = methodPath,
                ["templatePath"] = template,
                ["parentClassPath"] = parent,
                ["helperViPath"] = helperVi,
                ["helperAixmlPath"] = Path.GetFullPath(aixml),
                ["helperGenerated"] = helperGenerated,
                ["verify"] = File.Exists(newClassPath) ? verify : null,
                ["steps"] = steps,
                ["note"] = verified
                    ? "Created and verified from the class file. The class is SAVED, so it survives " +
                      "the next project close - a run that saved only the VIs was measured leaving " +
                      "both eBad afterwards. Its parent link, its members and `execState` 1 of " +
                      "Do.vi and the Send VI (read with the project open) gate `ok`."
                    : File.Exists(newClassPath)
                        ? "Every stage reported 0 but the class is not usable: the saved class does not " +
                          "list both Do.vi and the Send VI (`verify.membersMissing`), has no parent link " +
                          "to Message.lvclass (`verify.parentLinked`), a VI kept compiled code, or a " +
                          "member does not compile (`execState`). Delete its folder with the project " +
                          "CLOSED and call again."
                        : "Every stage reported 0 but no .lvclass is at the expected path, so nothing " +
                          "can be verified. Treat this as a failure.",
            });
        }));

    /// <summary>
    /// List the new class in its project - a FILE edit, so LabVIEW must not hold the project: the
    /// active one (projectPath, else whichever the Message Maker ran in) is saved and closed, the
    /// entry written, and the project opened again, so the next call finds it active as before.
    /// Until 2026-11-27 the class was never listed (docs/labview-actor-framework.md section 7), and a
    /// later tool's close then also saved LabVIEW's copy over entries other tools had written.
    /// While agents share LabVIEW nothing is closed and the answer says the entry is missing.
    /// </summary>
    private async Task<JsonObject> ListInProjectAsync(string? projectPath, string classPath, string className,
                                                      JsonArray steps, int timeoutSeconds, CancellationToken ct,
                                                      bool reopen = true)
    {
        var actions = new ActionTools(connection);
        var (active, _, activePath) = await actions.ProjectIsActiveAsync(timeoutSeconds, ct, BackendRoute.Current);
        var target = projectPath is { Length: > 0 } ? Path.GetFullPath(projectPath)
            : active == true ? activePath : null;
        if (target is not { Length: > 0 } || !File.Exists(target))
            return new JsonObject
            {
                ["action"] = "noProject",
                ["note"] = "No project to list the class in: none was passed and none is active.",
            };

        var held = active == true && activePath is { Length: > 0 }
                   && string.Equals(Path.GetFullPath(activePath), target, StringComparison.OrdinalIgnoreCase);
        if (held)
        {
            if (ParallelCalls.Shared.ProjectChangeRefusalFromInside() is { } parallel)
                return new JsonObject
                {
                    ["action"] = "notListed",
                    ["projectPath"] = target,
                    ["note"] = "NOT LISTED: the project was not closed for the entry, because " + parallel +
                               " List the class with lvai_add_vis_to_project once the agents are done.",
                };
            var closed = await new CloseTools(connection).CloseActiveProjectAsync(
                projectPath: target, timeoutSeconds: timeoutSeconds, ct: ct, backend: BackendRoute.Current);
            steps.Add(new JsonObject { ["step"] = "closeProjectForEntry", ["answer"] = Read(closed) });
            if (!ClassTools.ScratchCloseSucceeded(closed))
                return new JsonObject
                {
                    ["action"] = "notListed",
                    ["projectPath"] = target,
                    ["note"] = "NOT LISTED: the project could not be closed, and an entry written under " +
                               "a project LabVIEW holds is undone by its next save. Read `steps`.",
                };
        }

        var entry = ClassTools.AddClassToProject(target, classPath, className, []);
        if (held && !reopen)
            entry["projectLeftClosed"] = "the project was not active before this call, so it is left closed - " +
                                         "as it was; open it with lvai_open_file when you need it";
        if (held && reopen)
        {
            var reopened = await actions.OpenFileAsync(viPath: null, viName: null, projectPath: target,
                projectName: Path.GetFileName(target), checkActive: true, timeoutSeconds, ct: ct);
            steps.Add(new JsonObject { ["step"] = "reopenProject", ["answer"] = Read(reopened) });
            entry["projectReopened"] = (Read(reopened) as JsonObject)?["projectBecameActive"]?.DeepClone();
        }
        return entry;
    }

    /// <summary>
    /// True when the class file links <paramref name="parentPath"/> as its parent CLASS through a
    /// `Parent Libraries` item that opens to that file. The decoded Geneology does not count: it
    /// named Message.lvclass in the 3.2.9 report's class that derived from LabVIEW Object.
    /// </summary>
    internal static bool LinksParent(LvClass.ClassInfo info, string parentPath) =>
        info.ParentLinks.Any(p => p.Kind == LvClass.ParentLink.Class && p.ResolvedPath is { } resolved
            && string.Equals(Path.GetFullPath(resolved), Path.GetFullPath(parentPath),
                             StringComparison.OrdinalIgnoreCase));

    /// <summary>The helper's stages, in the order its diagram runs them.</summary>
    private static readonly (string Indicator, string Label)[] Stages =
    [
        ("copy class error", "copyClass"),
        ("read member data error", "copyMemberDataFromTarget"),
        ("add member data error", "addMemberDataToPrivateDataControl"),
        ("replace class constant error", "replaceClassConstant"),
        ("replace method error", "replaceActorMethod"),
        ("build do error", "buildDo"),
        ("create send error", "createSendMethod"),
        ("build send error", "buildSend"),
        ("save class error", "saveClass"),
    ];

    /// <summary>
    /// True for a member <see cref="LvClass"/> reads as public - with or without a recorded
    /// scope, because LabVIEW writes no scope property at all for many public members.
    /// </summary>
    internal static bool IsPublicScope(string scope) =>
        scope.StartsWith("public", StringComparison.Ordinal);

    /// <summary>
    /// The LabVIEW installation the actor's own ancestry lands in, by walking parent links up to
    /// <c>Actor.lvclass</c>. Null when the chain never reaches it - which is the same thing as
    /// "this is not an actor", so the caller gets one answer for two questions.
    /// </summary>
    internal static string? ActorInstallationRoot(string lvclassPath)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var current = lvclassPath;

        for (var depth = 0; depth < MaxAncestorWalk; depth++)
        {
            if (!seen.Add(Path.GetFullPath(current))) return null;

            ClassInfoOrNull(current, out var info);
            if (info?.BaseClass?.ResolvedPath is not { Length: > 0 } parent) return null;

            var full = Path.GetFullPath(parent);
            if (full.EndsWith(ActorRelative, StringComparison.OrdinalIgnoreCase))
                return full[..^(ActorRelative.Length + 1)];

            if (!File.Exists(full)) return null;
            current = full;
        }

        return null;
    }

    private static void ClassInfoOrNull(string path, out LvClass.ClassInfo? info)
    {
        try { info = LvClass.Read(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
                                      or InvalidOperationException) { info = null; }
    }

    private async Task<string?> GenerateHelperAsync(
        string aixml, string helperVi, int timeoutSeconds, CancellationToken ct)
    {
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
            new { helperViPath = helperVi, errorCode = generation.ErrorCode });
    }

    private static JsonNode? Read(string answer)
    {
        try { return JsonNode.Parse(answer); }
        catch (JsonException) { return JsonValue.Create(answer); }
    }

    private static JsonObject? Values(string answer) =>
        (Read(answer) as JsonObject)?["values"] as JsonObject;

    private static string? Scalar(JsonObject? values, string name) =>
        (values?[name] as JsonObject)?["value"]?.GetValue<string>();

    private static int? StageCode(JsonObject? values, string name)
    {
        if ((values?[name] as JsonObject)?["xml"]?.GetValue<string>() is not { } xml) return null;
        var match = Regex.Match(xml, "<Name>code</Name>\\s*<Val>(-?\\d+)</Val>");
        return match.Success && int.TryParse(match.Groups[1].Value, out var code) ? code : null;
    }

    private static string? StageSource(JsonObject? values, string name)
    {
        if ((values?[name] as JsonObject)?["xml"]?.GetValue<string>() is not { } xml) return null;
        var match = Regex.Match(xml, "<Name>source</Name>\\s*<Val>(.*?)</Val>", RegexOptions.Singleline);
        return match.Success && match.Groups[1].Value.Length > 0 ? match.Groups[1].Value : null;
    }
}
