using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Lvai;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Creating a typedef <c>.ctl</c> - nested typedefs included - in the file or through VI Server.
///
/// WHY THIS IS A TOOL. The route this repository used for weeks was: generate a VI to a `.ctl`
/// path, patch <c>TypeDefVI</c> and the instrument type in a pylabview bundle, rebuild, and then
/// have LabVIEW re-save it (<c>lvai_resave_ctl</c>) because the file still carried the generator's
/// connector pane - and that re-save only converted if the project had been CLOSED during the
/// generation. Three tools and two traps for one control. Measured 2026-09-25 on the
/// TypedefAfterGDevCon build, an agent found the VI Server route and it needs none of that:
///
///   New VI (Control VI) -> {LV.Control} Move a carrier VI's control onto its panel ->
///   {LV.VI} Control VI Type -> Save.Instrument
///
/// and a nested typedef is one {LV.Control} Replace per cluster element, in the IDE's application
/// instance, followed by a save in place. The agent needed two failed attempts and 6 minutes to get
/// there; this is that route with the attempts removed.
///
/// THE ENUM IS THE TRAP. `Control VI Type` in VI Server is ONE HIGHER than the file flag
/// <c>lvai_describe_ctl</c> reports: writing 1 saves a plain control, 2 a typedef, 3 a strict
/// typedef. Writing 1 answered `error 0` and `kind after save = 1`, and only the saved file said
/// "not a typedef" - and a later Replace against that file then bound nothing, also in silence.
///
/// THE FILE ROUTE (2026-12-06) is the default for a plain typedef: the carrier composed, turned
/// into a typedef .ctl by `pylv-compose-ctl.py` and rebuilt by pylabview, with no LabVIEW and in
/// the project's pinned save version (docs/typedef-disconnect.md §14). What follows describes
/// LabVIEW's route, which takes everything the file route does not.
///
/// ON LabVIEW's ROUTE NO pylabview WRITES ANYTHING. The verification reads the saved file through
/// <see cref="CtlTools.Describe"/>, which does use the bundled pylabview - read only - because the
/// in-memory `Control VI Type` is exactly the reading that lied above. Without the bundle the file
/// is checked for the element typedefs' names only, and the answer says so.
/// </summary>
[McpServerToolType]
internal sealed class TypedefCreateTools(LvaiConnection connection)
{
    internal const string MakerAixmlFileName = "lvtd_make_typedef.xml";
    internal const string BindAixmlFileName = "lvtd_bind_elements.xml";

    /// <summary>VI Server's `Control VI Type` values, measured. Not the file flag.</summary>
    internal const int ViServerTypedef = 2;
    internal const int ViServerStrictTypedef = 3;

    [McpServerTool(Name = "lvai_create_typedef", Destructive = true, OpenWorld = true,
                   Title = "Create a typedef .ctl, nested typedefs included")]
    [Description("""
        Typedef: creates a typedef (or strict) `.ctl` from an AIXML type literal -
        `uint16{Off,Voltage,Current}`, `cluster{double.Min,double.Max}`, anything `<Control type=...>`
        accepts. A plain typedef is COMPOSED IN THE FILE with no LabVIEW, in the save version of
        its project (`route: "file"`); a strict one, element typedefs, a refnum's element or a class
        object go through VI Server (`fileRouteSkipped` says why).
        NESTED TYPEDEFS: `elementTypedefsJson` makes top-level cluster elements instances of EXISTING
        typedef files, all bound in one run; it NEEDS projectPath. Create the inner typedefs FIRST,
        then the cluster. Element labels are kept (`labelAfter` gates `ok`).
        A REFNUM'S ELEMENT: `ref{Queue}{cluster{...}.Job}` (or Notifier, UserEvent) with
        {"Job": "<Job.ctl>"} saves a typedef of the refnum whose element is that typedef - place it
        on a pane with ctl= and a field change of Job.ctl reaches it. No projectPath needed.
        With projectPath the .ctl, and every element typedef inside the project's folder tree, is
        listed under folderName, and the project is left CLOSED.
        The verdict is read from the SAVED FILE (`verifiedFromFile`: isTypedef, isStrictTypedef,
        needsLabviewSave), never from the in-memory `Control VI Type`.
        A NEW VI names its instances with ctl="<this .ctl>" on a Control, Indicator or Constant
        (lvai_generate_vi binds them, step controlLook); for an existing VI's constant use
        lvai_bind_typedef_constants.
        """)]
    public async Task<string> CreateTypedefAsync(
        [Description(@"Absolute path of the .ctl to create")] string ctlPath,
        [Description("""
            The AIXML type literal the typedef wraps, exactly as a <Control type=...> takes it:
            `uint16{Off,Voltage,Current}`, `cluster{string.Name,int32.Samples}`, `double`.
            """)]
        string type,
        [Description("The control's label. Defaults to the file name without .ctl")]
        string? label = null,
        [Description("Save a STRICT typedef instead of a plain one")] bool strict = false,
        [Description("""
            JSON object: cluster element label (exact, as in `type`) -> absolute path of an EXISTING
            typedef .ctl, e.g. {"Channel Mode":"C:\\T\\Channel Mode.ctl"}. Needs a cluster `type`
            and projectPath.
            """)]
        string? elementTypedefsJson = null,
        [Description("""
            JSON array of absolute .lvclass paths, one per ref{UDClassInst} in `type`, in order:
            the class each OBJECT in the typedef holds, e.g. ["C:\\p\\Engine.lvclass"].
            pylabview backend only.
            """)]
        string? classesJson = null,
        [Description("""
            The typedef's .lvproj; required with elementTypedefsJson. The .ctl is listed under
            folderName and the project is left CLOSED.
            """)]
        string? projectPath = null,
        [Description("Project folder to list the .ctl under")] string folderName = "Typedefs",
        [Description("Replace an existing .ctl at ctlPath. Off by default. Callers keep the old type on disk (the reader reports drift) until lvai_resave_callers saves them")] bool overwrite = false,
        [Description("Local budget in seconds, per step")] int timeoutSeconds = 300,
        [Description(AixmlBackend.RouteParameterDescription)] string? backend = null,
        [Description(TypedefRouteDescription)] string? route = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(backend, "lvai_create_typedef", async () =>
        {
            var total = Stopwatch.StartNew();
            var steps = new JsonArray();
            if (InPlaceEditTools.RepresentationRoute(route, out var badRoute) is null) return badRoute!;
            FileRouteSkipped.Value = null;

            // ---- arguments, all refused before LabVIEW is touched
            var (request, refusal) = Request.Parse(ctlPath, type, label, strict,
                                                   elementTypedefsJson, projectPath, overwrite);
            if (refusal is not null) return refusal;
            var req = request!;
            if (req.Refnum is not null && !BackendRoute.OnPyLabview)
                return Json.Error("refnumElementNeedsPyLabview",
                    "A refnum's element is bound through a typedef constant (ctl=), which the pylabview " +
                    "route places.", new { type });

            // OBJECTS IN THE TYPEDEF (2026-11-29): a cluster holding a class object was refused
            // as "ref{UDClassInst} is not composable" - the carrier had no way to name the class.
            // An Actor Framework build kept a forked state typedef without its two class fields.
            List<string> classNames;
            List<string> classFolders;
            try { (classNames, classFolders) = ParseClasses(classesJson, req.Type); }
            catch (ArgumentException e) { return Json.Error("badArguments", e.Message, new { classesJson, type }); }
            if (classNames.Count > 0 && !BackendRoute.OnPyLabview)
                return Json.Error("classesNeedPyLabview",
                    "A typedef holding a class object is composed with its class named, which only the " +
                    "pylabview composer does - NI's converter refuses ref{UDClassInst}.", new { type });

            if (StatusTools.ScriptsDirectory() is not { } scripts)
                return Json.Error("noScriptsDirectory",
                    "The scripts folder next to the exe is missing, so the helper VIs cannot be built.");
            var work = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "typedefs",
                                    Guid.NewGuid().ToString("N")[..12]);
            Directory.CreateDirectory(work);
            Directory.CreateDirectory(Path.GetDirectoryName(req.CtlPath)!);

            try
            {
                // ---- 0. THE FILE ROUTE (2026-12-06): the .ctl composed with no LabVIEW
                if (!InPlaceEditTools.LabViewOnly(route))
                {
                    var fileOnly = InPlaceEditTools.RepresentationRoute(route, out _) == true;
                    var (answer, why, detail) = TypedefFileUnfit(req, classNames.Count) is { } unfit
                        ? (null, unfit.Kind, unfit.Detail)
                        : await CreateInFileAsync(req, folderName, work, steps, total, timeoutSeconds, ct);
                    if (answer is not null) return answer;
                    if (fileOnly)
                        return Json.Error("fileRouteRefused",
                            $"The file route does not take this typedef ({why}): {detail}. Nothing was written. " +
                            "Omit route to let LabVIEW do it.", new { ctlPath = req.CtlPath, reason = why });
                    FileRouteSkipped.Value = new JsonObject { ["reason"] = why, ["detail"] = detail };
                    steps.Clear();
                }

                // ---- 1. the carrier: one control of the requested type and label
                var carrierVi = Path.Combine(work, "carrier.vi");
                var carrierXml = Path.Combine(work, "carrier.xml");
                if (req.Refnum is { } maker0)
                {
                    // A REFNUM WHOSE ELEMENT IS A TYPEDEF (request 2026-11-28, point 5c): a typedef
                    // constant into the node that makes the refnum, then Create Indicator on its
                    // output - LabVIEW types the indicator from the wire, element typedef included
                    var refnumFailure = await RefnumCarrierAsync(req, maker0, carrierXml, carrierVi, scripts,
                                                                 steps, timeoutSeconds, ct);
                    if (refnumFailure is not null) return Outcome(false, refnumFailure, steps, total, req,
                        "The refnum control was not built - read the " + refnumFailure + " step.");
                }
                else
                {
                    await File.WriteAllTextAsync(carrierXml,
                        CarrierAixml($"LVMCP TD Carrier {Path.GetFileName(work)}.vi", req.Label, req.Type, classNames), ct);
                    object? bad;
                    using (ComposerSearch.Use(classFolders))
                        bad = await GenerateAsync(carrierXml, carrierVi, "carrier", timeoutSeconds, ct);
                    if (bad is not null)
                        return Json.Error("carrierRefused",
                            "LabVIEW would not generate a VI holding that type, so the `type` literal is " +
                            "the likely fault - the message below names what it objected to.",
                            new { type = req.Type, detail = bad });
                    steps.Add(new JsonObject { ["step"] = "carrier", ["carrierVi"] = carrierVi });
                }

                // ---- 2. the typedef itself
                var maker = await HelperAsync(scripts, MakerAixmlFileName, timeoutSeconds, ct);
                if (maker.Failure is not null) return maker.Failure;
                var kind = strict ? ViServerStrictTypedef : ViServerTypedef;
                var made = Values(await new RunTools(connection).RunViAndReadValuesAsync(
                    maker.Vi!, new JsonObject
                    {
                        ["carrier path"] = carrierVi,
                        ["ctl path"] = req.CtlPath,
                        ["kind"] = kind.ToString(),
                    }.ToJsonString(), timeoutSeconds: timeoutSeconds, ct: ct));
                var makeCode = Int(made, "code");
                steps.Add(new JsonObject
                {
                    ["step"] = "makeTypedef",
                    ["controlViTypeWritten"] = kind,
                    ["controlViTypeAfterSave"] = Int(made, "kind after save"),
                    ["errorCode"] = makeCode,
                    ["errorSource"] = Str(made, "source"),
                });
                if (made is null || makeCode is not 0 || !File.Exists(req.CtlPath))
                    return Outcome(false, "makeTypedef", steps, total, req,
                        "The .ctl was not saved - read the makeTypedef step. Error 1357 or 1051 " +
                        "means a file of that path or name is already loaded in LabVIEW.");

                // ---- 3. the element typedefs, in the IDE's application instance (a refnum's
                //      element is bound already, in the carrier)
                if (req.Elements.Count > 0 && req.Refnum is null)
                {
                    var opened = await EnsureProjectActiveAsync(connection, req.ProjectPath!, timeoutSeconds, ct);
                    steps.Add(opened.Step);
                    if (!opened.Active)
                        return Outcome(false, "openProject", steps, total, req,
                            "The typedef was saved, but its elements could not be bound: the " +
                            "project did not become active, and Replace is a silent no-op " +
                            "outside the IDE's application instance.");

                    // ONE RUN FOR ALL ELEMENTS. Two elements bound in two open-replace-save runs
                    // left an extra copy of the first typedef's descriptor at the head of the
                    // .ctl's type list - measured 2026-09-25 as an A/B, the single run clean.
                    var binder = await HelperAsync(scripts, BindAixmlFileName, timeoutSeconds, ct);
                    if (binder.Failure is not null) return binder.Failure;
                    var bound = await new RunTools(connection).RunViAndReadValuesAsync(
                        binder.Vi!, new JsonObject
                        {
                            ["ctl path"] = req.CtlPath,
                            ["typedef paths"] = string.Join("|", req.Elements.Select(e => e.TypedefPath)),
                            ["element indices"] = string.Join("|", req.Elements.Select(e => e.Index)),
                        }.ToJsonString(), timeoutSeconds: timeoutSeconds, ct: ct);
                    var values = Values(bound);
                    var flags = TypedefTools.StringArray(values, "is typedef after");
                    var labels = TypedefTools.StringArray(values, "labels after");
                    var code = Int(values, "code");
                    var rows = new JsonArray();
                    var allBound = values is not null && code is 0;
                    for (var i = 0; i < req.Elements.Count; i++)
                    {
                        var element = req.Elements[i];
                        var isTypedef = i < flags.Count && int.TryParse(flags[i], out var f) ? f : (int?)null;
                        var labelAfter = i < labels.Count ? labels[i] : null;
                        // A typedef instance reads 1, a strict one 2; the label must still be the
                        // field name, because a caller's Unbundle By Name depends on it.
                        var ok = allBound && isTypedef > 0 && labelAfter == element.Label;
                        allBound &= ok;
                        rows.Add(new JsonObject
                        {
                            ["element"] = element.Label,
                            ["index"] = element.Index,
                            ["typedef"] = element.TypedefPath,
                            ["isTypedefAfter"] = isTypedef,
                            ["labelAfter"] = labelAfter,
                            ["ok"] = ok,
                        });
                    }
                    steps.Add(new JsonObject
                    {
                        ["step"] = "bindElements",
                        ["errorCode"] = code,
                        ["errorSource"] = Str(values, "source"),
                        ["elements"] = rows,
                    });
                    if (!allBound)
                    {
                        await new CloseTools(connection).CloseActiveProjectAsync(
                            projectPath: req.ProjectPath, timeoutSeconds: timeoutSeconds, ct: ct);
                        return Outcome(false, "bindElements", steps, total, req,
                            "At least one element did not become a typedef instance with its label " +
                            "intact - read bindElements. `isTypedefAfter: 0` means the file given " +
                            "is not itself a typedef (lvai_describe_ctl answers that without LabVIEW).");
                    }
                }

                // ---- 4. list it AND the element typedefs it uses, which also closes the project.
                //      The inner ones used to be left out: created without a projectPath, they
                //      showed only under Dependencies - measured 2026-09-25 on the second cold
                //      build, where the agent had no tool left to list them with.
                if (req.ProjectPath is { } project)
                    steps.Add(await new TestTools(connection).ListInProjectAsync(
                        project, folderName, [req.CtlPath, .. ElementsToList(req)], timeoutSeconds, ct,
                        reopen: false, moveTargetLevel: true));

                // ---- 5. the verdict, from the saved file
                var verified = await VerifyAsync(req, work, timeoutSeconds, ct);
                steps.Add(verified.Step);
                return Outcome(verified.Ok, verified.Ok ? null : "verify", steps, total, req,
                    verified.Ok
                        ? $"Created{(strict ? " a STRICT" : "")} typedef '{Path.GetFileName(req.CtlPath)}'" +
                          (req.Elements.Count > 0
                              ? $" with {req.Elements.Count} element(s) bound to their own typedefs."
                              : ".") +
                          " Verified from the saved file. No pylabview wrote anything."
                        : "The file does not say what was asked for - read the verify step.");
            }
            finally
            {
                try { Directory.Delete(work, recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }));

    internal const string TypedefRouteDescription = """
        Omit it: the FILE route - the .ctl composed with no LabVIEW (a project's pinned save version
        kept) for a plain typedef with no element typedefs and no class object; a strict typedef,
        elementTypedefsJson, a refnum's element or classesJson run through LabVIEW and
        `fileRouteSkipped` says why. "file": that route only, refused where it does not fit.
        "labview": VI Server, as before 2026-12-06
        """;

    /// <summary>Why this call's typedef went to LabVIEW, read into the LabVIEW route's answer.</summary>
    private static readonly AsyncLocal<JsonObject?> FileRouteSkipped = new();

    /// <summary>Why the file route cannot compose this typedef before anything is written, or null.</summary>
    internal static (string Kind, string Detail)? TypedefFileUnfit(Request req, int classObjects)
    {
        if (!BackendRoute.OnPyLabview)
            return ("backend", "the file route is the pylabview composer's");
        if (req.Strict)
            return ("strict", "a strict typedef carries a TypeDef flag LabVIEW derives in a way not measured");
        if (req.Refnum is not null)
            return ("refnumElement", "a refnum whose element is a typedef is typed by LabVIEW from a wire");
        if (req.Elements.Count > 0)
            return ("elementTypedefs", "element typedefs are bound by LabVIEW's Replace");
        if (classObjects > 0)
            return ("classObjects", "a class object inside a typedef was measured on LabVIEW's route only");
        return null;
    }

    /// <summary>
    /// THE FILE ROUTE of lvai_create_typedef: the carrier composed as usual (in the .ctl's pinned
    /// save version), extracted, turned into a typedef by `pylv-compose-ctl.py` - what LabVIEW's
    /// save of the same control holds, measured 2026-12-06 (docs/typedef-disconnect.md §14) - rebuilt
    /// to the .ctl path, verified from the saved file and listed in the project. Answers the tool's
    /// answer, or (null, kind, detail) when the typedef is not the file route's to write.
    /// </summary>
    private async Task<(string? Answer, string? Kind, string? Detail)> CreateInFileAsync(
        Request req, string folderName, string work, JsonArray steps, Stopwatch total,
        int timeoutSeconds, CancellationToken ct)
    {
        if (PyLabview.Locate() is not { } bundle) return (null, "notProvisioned", PyLabview.NotProvisionedMessage());
        if (StatusTools.ScriptsDirectory() is not { } scripts) return (null, "noScriptsDirectory", "the scripts folder is missing");
        if (File.Exists(req.CtlPath))
        {
            var memory = await new StaleInMemoryGuard(connection).ReadingAsync(Math.Min(timeoutSeconds, 60), ct);
            if (memory.Held.ContainsKey(req.CtlPath))
                return (null, "ctlInMemory", "LabVIEW holds a .ctl of that path in memory");
        }

        var carrierVi = Path.Combine(work, "file-carrier.vi");
        var carrierXml = Path.Combine(work, "file-carrier.xml");
        await File.WriteAllTextAsync(carrierXml,
            CarrierAixml(Path.GetFileNameWithoutExtension(req.CtlPath) + ".vi", req.Label, req.Type), ct);
        object? bad;
        var pinBefore = AixmlComposer.PinPath.Value;
        AixmlComposer.PinPath.Value = req.CtlPath;
        try
        {
            using (ComposerSearch.Use([], req.ProjectPath))
                bad = await GenerateAsync(carrierXml, carrierVi, "carrier", timeoutSeconds, ct);
        }
        finally { AixmlComposer.PinPath.Value = pinBefore; }
        if (bad is not null)
            return (Json.Error("carrierRefused",
                "The composer would not build a control of that type, so the `type` literal is the likely " +
                "fault - the message below names what it objected to.", new { type = req.Type, detail = bad }), null, null);
        steps.Add(new JsonObject { ["step"] = "carrier", ["carrierVi"] = carrierVi });

        var py = new PyLabviewTools(connection);
        var extract = JsonNode.Parse(await py.ExtractAsync(carrierVi, Path.Combine(work, "ctl"), annotate: false, timeoutSeconds, ct));
        var mainXml = extract?["mainXml"]?.GetValue<string>();
        if (mainXml is null || !File.Exists(mainXml)) return (null, "extractFailed", "pylabview could not read the carrier");
        var made = await BulkTools.RunScriptAsync(bundle, scripts, "pylv-compose-ctl.py",
            [mainXml, Path.GetFileName(req.CtlPath)], "composeCtl", timeoutSeconds, ct);
        if (made["exitCode"]?.GetValue<int>() is not 0)
            return InPlaceEditTools.ScriptRefusal(made["stderr"]?.GetValue<string>());
        var rebuilt = Path.Combine(work, Path.GetFileName(req.CtlPath));
        var rebuild = JsonNode.Parse(await py.RebuildAsync(mainXml, rebuilt, timeoutSeconds, ct));
        if (rebuild?["ok"]?.GetValue<bool>() != true || !File.Exists(rebuilt))
            return (Json.Error("writeFailed", "The rebuild failed; nothing was written.",
                               new { ctlPath = req.CtlPath, rebuild = rebuild?.DeepClone() }), null, null);
        steps.Add(new JsonObject { ["step"] = "composeCtl", ["answer"] = made["stdout"]?.GetValue<string>()?.Trim() });

        var previous = File.Exists(req.CtlPath) ? await File.ReadAllBytesAsync(req.CtlPath, ct) : null;
        File.Copy(rebuilt, req.CtlPath, overwrite: true);
        var verified = await VerifyAsync(req, work, timeoutSeconds, ct);
        steps.Add(verified.Step);
        if (!verified.Ok)
        {
            if (previous is null) File.Delete(req.CtlPath);
            else await File.WriteAllBytesAsync(req.CtlPath, previous, ct);
            return (Outcome(false, "verify", steps, total, req,
                "The composed .ctl does not read back as the typedef asked for, so it was NOT kept - read the " +
                "verify step.", route: "file"), null, null);
        }

        if (req.ProjectPath is { } project)
            steps.Add(await new TestTools(connection).ListInProjectAsync(
                project, folderName, [req.CtlPath], timeoutSeconds, ct, reopen: false, moveTargetLevel: true));
        return (Outcome(true, null, steps, total, req,
            $"Created typedef '{Path.GetFileName(req.CtlPath)}' in the file with no LabVIEW, as LabVIEW saves " +
            "one: the control's type wrapped in the TypeDef, an empty diagram. Verified from the saved file; " +
            "written in the save version of its project (savedAs).", route: "file"), null, null);
    }

    // ------------------------------------------------------------------ arguments

    internal sealed record Element(string Label, int Index, string TypedefPath);

    /// <summary>
    /// A refnum that holds a data type, its element bound to a typedef: the node that makes one,
    /// the node's input for the element type and its output terminal. Request of 2026-11-28, point
    /// 5c ("the element type of a queue refnum cannot be bound that way at all"). Measured
    /// 2026-11-29: a typedef constant (ctl=) into Obtain Queue's element data type, then VI
    /// Server's Terminal Create Indicator on `queue out` - LabVIEW saved a Queue refnum whose
    /// element is a TypeDef with its TDCC link on the panel.
    /// </summary>
    internal sealed record RefnumMaker(string Kind, string Node, string ElementInput, string Output,
                                       string ExtraInputs);

    internal static readonly IReadOnlyDictionary<string, RefnumMaker> RefnumMakers =
        new Dictionary<string, RefnumMaker>(StringComparer.Ordinal)
        {
            ["Queue"] = new("Queue", "Obtain Queue", "element data type", "queue out",
                "max queue size (-1\\2C unlimited):,name (unnamed):,create if not found? (T):,error in (no error):"),
            ["Notifier"] = new("Notifier", "Obtain Notifier", "notification data type", "notifier out",
                "name (unnamed):,create if not found? (T):,error in (no error):"),
            ["UserEvent"] = new("UserEvent", "Create User Event", "user event datatype", "user event",
                "error in:"),
            // a DATA VALUE REFERENCE: New Data Value Reference, its part and terminal names in
            // parts/ and the name tables (2408); refused here until 2026-11-29 on a wrong belief
            // that the composer lacked the node
            ["DataValue"] = new("DataValue", "New Data Value Reference", "data value", "data value reference",
                "error in:"),
        };

    /// <summary>`ref{Queue}{ELEM}` and kin: the kind, the element's type and its label ("" when none).</summary>
    internal static (string Kind, string ElementType, string ElementLabel)? ContainerRefnum(string type)
    {
        var m = System.Text.RegularExpressions.Regex.Match(type.Trim(), @"^ref\{(\w+)\}\{(.*)\}$");
        if (!m.Success) return null;
        var inner = m.Groups[2].Value.Trim();
        // a label follows the element's own closing brace or its scalar name: `cluster{...}.Job`, `double.Gain`
        var depth = 0;
        var dot = -1;
        for (var i = 0; i < inner.Length; i++)
        {
            if (inner[i] == '{') depth++;
            else if (inner[i] == '}') depth--;
            else if (inner[i] == '.' && depth == 0) dot = i;
        }
        return dot < 0 ? (m.Groups[1].Value, inner, "")
                       : (m.Groups[1].Value, inner[..dot], inner[(dot + 1)..]);
    }

    internal sealed record Request(string CtlPath, string Type, string Label, bool Strict,
                                   IReadOnlyList<Element> Elements, string? ProjectPath,
                                   RefnumMaker? Refnum = null)
    {
        /// <summary>Everything that can be refused without LabVIEW, refused here.</summary>
        internal static (Request?, string?) Parse(string ctlPath, string type, string? label,
                                                  bool strict, string? elementsJson,
                                                  string? projectPath, bool overwrite)
        {
            if (string.IsNullOrWhiteSpace(ctlPath) ||
                !ctlPath.EndsWith(".ctl", StringComparison.OrdinalIgnoreCase))
                return (null, Json.Error("badArguments",
                    $"ctlPath must be an absolute path ending in .ctl, got '{ctlPath}'."));
            var full = Path.GetFullPath(ctlPath);
            if (File.Exists(full) && !overwrite)
                return (null, Json.Error("ctlExists",
                    $"'{full}' already exists. Pass overwrite: true to replace it - and close any " +
                    "project holding it first, because LabVIEW refuses to save over a loaded file."));
            if (string.IsNullOrWhiteSpace(type))
                return (null, Json.Error("badArguments", "type is empty. Pass an AIXML type literal."));

            var name = string.IsNullOrWhiteSpace(label)
                ? Path.GetFileNameWithoutExtension(full)
                : label.Trim();

            var elements = new List<Element>();
            if (!string.IsNullOrWhiteSpace(elementsJson))
            {
                JsonObject? map;
                try { map = JsonNode.Parse(elementsJson) as JsonObject; }
                catch (JsonException e)
                {
                    return (null, Json.Error("badArguments",
                        $"elementTypedefsJson is not a JSON object: {e.Message}"));
                }
                if (map is null)
                    return (null, Json.Error("badArguments",
                        "elementTypedefsJson must be a JSON OBJECT of element label -> .ctl path."));

                if (ContainerRefnum(type) is { } container)
                {
                    // A REFNUM'S ELEMENT: one entry, keyed by the element's label
                    if (!RefnumMakers.TryGetValue(container.Kind, out var maker))
                        return (null, Json.Error("refnumElementNotBuilt",
                            $"The element of a ref{{{container.Kind}}} cannot be bound: built for Queue, " +
                            "Notifier, UserEvent and DataValue (a DVR).",
                            new { type }));
                    var key = map.Select(kv => kv.Key).ToList();
                    if (key.Count != 1 || key[0] != container.ElementLabel || container.ElementLabel.Length == 0)
                        return (null, Json.Error("elementNotInType",
                            "A refnum has ONE element: label it in `type` (ref{Queue}{cluster{...}.Job}) and " +
                            "key elementTypedefsJson by that label.",
                            new { type, elementLabel = container.ElementLabel, keys = key }));
                    if (map[key[0]] is not JsonValue rv || rv.GetValueKind() != JsonValueKind.String)
                        return (null, Json.Error("badArguments", $"The value for '{key[0]}' must be a .ctl path string."));
                    var typedef = Path.GetFullPath(rv.GetValue<string>());
                    if (!File.Exists(typedef) || !typedef.EndsWith(".ctl", StringComparison.OrdinalIgnoreCase))
                        return (null, Json.Error("fileNotFound",
                            $"The typedef for '{key[0]}' is not an existing .ctl: '{typedef}'."));
                    string? refProject = null;
                    if (!string.IsNullOrWhiteSpace(projectPath))
                    {
                        refProject = Path.GetFullPath(projectPath);
                        if (!File.Exists(refProject))
                            return (null, Json.Error("fileNotFound", $"No .lvproj at '{refProject}'."));
                    }
                    return (new Request(full, type.Trim(), name, strict,
                        [new Element(key[0], 0, typedef)], refProject, maker), null);
                }

                var members = TestTools.ClusterMembers(type.Trim());
                if (members is null)
                    return (null, Json.Error("badArguments",
                        "elementTypedefsJson binds cluster ELEMENTS (or the element of a ref{Queue}, " +
                        "ref{Notifier}, ref{UserEvent} or ref{DataValue}), and `type` is not a cluster or such a refnum.",
                        new { type }));
                foreach (var (key, value) in map)
                {
                    if (value is not JsonValue v || v.GetValueKind() != JsonValueKind.String)
                        return (null, Json.Error("badArguments",
                            $"The value for '{key}' must be a .ctl path string."));
                    var index = members.ToList().FindIndex(m => m.Name == key);
                    if (index < 0)
                        return (null, Json.Error("elementNotInType",
                            $"'{key}' is not a top-level element of `type`. Labels are matched " +
                            "exactly; an element nested inside an inner cluster is reached by " +
                            "making that inner cluster a typedef first.",
                            new { elements = members.Select(m => m.Name).ToArray() }));
                    var path = Path.GetFullPath(v.GetValue<string>());
                    if (!File.Exists(path) || !path.EndsWith(".ctl", StringComparison.OrdinalIgnoreCase))
                        return (null, Json.Error("fileNotFound",
                            $"The typedef for '{key}' is not an existing .ctl: '{path}'. Create the " +
                            "inner typedefs first."));
                    elements.Add(new Element(key, index, path));
                }
                if (string.IsNullOrWhiteSpace(projectPath))
                    return (null, Json.Error("projectNeeded",
                        "Binding elements to typedefs needs projectPath: {LV.Control} Replace is a " +
                        "silent no-op outside the IDE's application instance, which is reached " +
                        "through the active project."));
            }

            string? project = null;
            if (!string.IsNullOrWhiteSpace(projectPath))
            {
                project = Path.GetFullPath(projectPath);
                if (!File.Exists(project))
                    return (null, Json.Error("fileNotFound", $"No .lvproj at '{project}'."));
            }

            return (new Request(full, type.Trim(), name, strict, elements, project), null);
        }
    }

    /// <summary>
    /// The element typedefs to list beside the new one: those inside the project's own folder
    /// tree. A typedef from vi.lib, user.lib or a sibling project is USED by the cluster and is not
    /// this project's to list.
    /// </summary>
    internal static IReadOnlyList<string> ElementsToList(Request req)
    {
        if (req.ProjectPath is not { } project || Path.GetDirectoryName(project) is not { } root)
            return [];
        var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        return [.. req.Elements
            .Select(e => Path.GetFullPath(e.TypedefPath))
            .Where(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    internal const string RefnumIndicatorAixmlFileName = "lvtd_refnum_indicator.xml";

    /// <summary>
    /// The carrier for a refnum whose element is a typedef: the element as a CONSTANT, bound by
    /// ctl=, wired into the node that makes the refnum. No front panel object yet - Create
    /// Indicator adds the one the typedef is saved from.
    /// </summary>
    internal static string RefnumCarrierAixml(string viName, RefnumMaker maker, string elementType,
                                              string elementLabel, string elementCtl) =>
        new StringBuilder()
            .AppendLine($"<VI _name=\"{TestTools.Escape(viName)}\" description=\"Carrier for a refnum whose " +
                        "element is a typedef, which lvai_create_typedef saves as a typedef. Deleted afterwards.\">")
            .AppendLine("  <FreeLabel comment=\"Typedef element into the refnum\" uid=\"4200\" uid_parent=\"root\"/>")
            .AppendLine($"  <Constant _name=\"{TestTools.Escape(elementLabel)}\" " +
                        $"ctl=\"{elementCtl.Replace("\\", "\\5C")}\" type=\"{TestTools.Escape(elementType)}\" " +
                        $"value=\"{TestTools.EscapeValue(TestTools.DefaultFor(elementType))}\" " +
                        "outputs=\"value:4201.value\" uid=\"4201\" uid_parent=\"root\"/>")
            .AppendLine($"  <Node _name=\"{maker.Node}\" inputs=\"{maker.ElementInput}:4201.value,{maker.ExtraInputs}\" " +
                        $"outputs=\"{maker.Output}:\" uid=\"4210\" uid_parent=\"root\"/>")
            .AppendLine("</VI>")
            .ToString();

    private async Task<string?> RefnumCarrierAsync(Request req, RefnumMaker maker, string carrierXml,
        string carrierVi, string scripts, JsonArray steps, int timeoutSeconds, CancellationToken ct)
    {
        var container = ContainerRefnum(req.Type)!.Value;
        var element = req.Elements[0];
        var text = RefnumCarrierAixml($"LVMCP TD Refnum Carrier {Guid.NewGuid():N}.vi", maker,
                                      container.ElementType, element.Label, element.TypedefPath);
        var plan = ControlLook.Rewrite(text, null, LabViewContext.Resolve(element.TypedefPath).Root);
        if (plan.Refusal is not null)
        {
            steps.Add(new JsonObject { ["step"] = "carrier", ["refusal"] = plan.Refusal });
            return "carrier";
        }
        await File.WriteAllTextAsync(carrierXml, plan.Aixml, ct);
        if (await GenerateAsync(carrierXml, carrierVi, "carrier", timeoutSeconds, ct) is { } bad)
        {
            steps.Add(new JsonObject { ["step"] = "carrier", ["refused"] = JsonSerializer.SerializeToNode(bad) });
            return "carrier";
        }
        steps.Add(new JsonObject { ["step"] = "carrier", ["carrierVi"] = carrierVi, ["node"] = maker.Node });

        var looked = await ControlLook.RunAsync(connection, carrierVi, "pylabview", plan.Replacements, timeoutSeconds, ct);
        looked["step"] = "bindElement";
        steps.Add(looked);
        if (looked["ok"]?.GetValue<bool>() != true) return "bindElement";

        var helper = await HelperAsync(scripts, RefnumIndicatorAixmlFileName, timeoutSeconds, ct);
        if (helper.Failure is not null)
        {
            steps.Add(new JsonObject { ["step"] = "createIndicator", ["helper"] = JsonNode.Parse(helper.Failure) });
            return "createIndicator";
        }
        var made = Values(await new RunTools(connection).RunViAndReadValuesAsync(
            helper.Vi!, new JsonObject
            {
                ["vi path"] = carrierVi,
                ["terminal name"] = maker.Output,
                ["label"] = req.Label,
            }.ToJsonString(), timeoutSeconds: timeoutSeconds, ct: ct));
        var found = made?["found"] is JsonObject f && f["value"]?.ToString() is "true" or "True" or "1";
        var code = CarayaRunTools.ErrorOut(made)?["code"]?.GetValue<int?>();
        steps.Add(new JsonObject
        {
            ["step"] = "createIndicator",
            ["terminal"] = maker.Output,
            ["found"] = found,
            ["errorCode"] = code,
        });
        return found && code is 0 ? null : "createIndicator";
    }

    /// <summary>The carrier VI: nothing but the one control that becomes the typedef.</summary>
    internal static string CarrierAixml(string viName, string label, string type) =>
        CarrierAixml(viName, label, type, []);

    /// <summary>
    /// The class of each ref{UDClassInst} in <paramref name="type"/>, in order, as qualified names
    /// read from the files, and their folders for the composer's search.
    /// </summary>
    internal static (List<string> Names, List<string> Folders) ParseClasses(string? json, string type)
    {
        var wanted = System.Text.RegularExpressions.Regex.Matches(type, "UDClassInst").Count;
        if (string.IsNullOrWhiteSpace(json))
            return wanted == 0 ? ([], [])
                : throw new ArgumentException(
                    $"`type` holds {wanted} class object(s) (ref{{UDClassInst}}); name each one's .lvclass " +
                    "in classesJson, in order - a class object has no type without its class.");
        JsonNode? node;
        try { node = JsonNode.Parse(json); }
        catch (JsonException e) { throw new ArgumentException($"classesJson is not valid JSON: {e.Message}"); }
        if (node is not JsonArray array)
            throw new ArgumentException("classesJson must be a JSON array of absolute .lvclass paths.");
        var names = new List<string>();
        var folders = new List<string>();
        foreach (var item in array)
        {
            var path = (item as JsonValue)?.TryGetValue<string>(out var s) == true ? s : "";
            if (!Path.IsPathRooted(path) || !path.EndsWith(".lvclass", StringComparison.OrdinalIgnoreCase)
                || !File.Exists(path))
                throw new ArgumentException($"classesJson: '{path}' is not the absolute path of an existing .lvclass.");
            names.Add(LvClass.Read(path).QualifiedName);
            folders.Add(Path.GetDirectoryName(Path.GetFullPath(path))!);
        }
        if (names.Count != wanted)
            throw new ArgumentException(
                $"classesJson names {names.Count} class(es), and `type` holds {wanted} ref{{UDClassInst}} - one per object, in order.");
        return (names, [.. folders.Distinct(StringComparer.OrdinalIgnoreCase)]);
    }

    /// <summary>As above; each class object's class named after `&lt;/VI&gt;` (pylabview's trailer).</summary>
    internal static string CarrierAixml(string viName, string label, string type, IReadOnlyList<string> classNames) =>
        new StringBuilder()
            .AppendLine($"<VI _name=\"{TestTools.Escape(viName)}\" description=\"Carrier for one " +
                        "control that lvai_create_typedef saves as a typedef. Deleted afterwards.\">")
            .AppendLine("  <FreeLabel comment=\"Carrier for a typedef control\" uid=\"4200\" " +
                        "uid_parent=\"root\"/>")
            .AppendLine($"  <Control _name=\"{TestTools.Escape(label)}\" outputs=\"value:\" " +
                        $"type=\"{TestTools.Escape(type)}\" uid=\"4201\" uid_parent=\"root\" " +
                        $"value=\"{TestTools.EscapeValue(TestTools.DefaultFor(type))}\"/>")
            .AppendLine("</VI>")
            .Append(classNames.Count == 0 ? "" :
                $"<?lvmcp classes uid=\"4201\" names=\"{TestTools.Escape(string.Join("|", classNames))}\"?>\n")
            .ToString();

    // ------------------------------------------------------------------ steps

    /// <summary>
    /// Makes <paramref name="project"/> (a full path) the active project unless it already is,
    /// through lvai_open_file with its read-back. Shared with lvai_graft_diagram.
    /// </summary>
    internal static async Task<(bool Active, JsonObject Step)> EnsureProjectActiveAsync(
        LvaiConnection lvai, string project, int timeoutSeconds, CancellationToken ct)
    {
        var actions = new ActionTools(lvai);
        var (active, _, path) = await actions.ProjectIsActiveAsync(timeoutSeconds, ct: ct);
        if (active == true && path is not null &&
            string.Equals(Path.GetFullPath(path), project, StringComparison.OrdinalIgnoreCase))
            return (true, new JsonObject { ["step"] = "openProject", ["alreadyActive"] = true });

        var opened = JsonNode.Parse(await actions.OpenFileAsync(
            null, null, project, Path.GetFileName(project), checkActive: true,
            timeoutSeconds, ct)) as JsonObject;
        var became = opened?["projectBecameActive"]?.GetValue<bool>() == true;
        return (became, new JsonObject { ["step"] = "openProject", ["answer"] = opened });
    }

    private async Task<(bool Ok, JsonObject Step)> VerifyAsync(
        Request req, string work, int timeoutSeconds, CancellationToken ct)
    {
        var bytes = await File.ReadAllBytesAsync(req.CtlPath, ct);
        var missing = req.Elements
            .Where(e => Count(bytes, Path.GetFileName(e.TypedefPath)) == 0)
            .Select(e => (JsonNode)Path.GetFileName(e.TypedefPath))
            .ToList();
        var step = new JsonObject
        {
            ["step"] = "verify",
            ["elementTypedefsMissingFromFile"] = new JsonArray([.. missing]),
        };

        var (mainXml, failure) = await CtlTools.ExtractAsync(
            req.CtlPath, Path.Combine(work, "verify"), timeoutSeconds, ct);
        if (failure is not null || mainXml is null)
        {
            // Without the bundle the element names are the only file evidence there is, and they
            // say nothing about the typedef flag itself. Say so rather than pass on half a check.
            step["verifiedFromFile"] = null;
            step["note"] = "The typedef flag could not be read from the file (pylabview unavailable); " +
                           "only the element typedef names were checked.";
            return (false, step);
        }

        var rsrc = XDocument.Load(mainXml).Root!;
        var described = CtlTools.Describe(rsrc, req.CtlPath);
        var head = TopLevelTypedefName(rsrc);
        step["verifiedFromFile"] = new JsonObject
        {
            ["isTypedef"] = described["isTypedef"]?.DeepClone(),
            ["isStrictTypedef"] = described["isStrictTypedef"]?.DeepClone(),
            ["controlVIType"] = described["controlVIType"]?.DeepClone(),
            ["wrappedType"] = described["wrappedType"]?.DeepClone(),
            ["needsLabviewSave"] = described["needsLabviewSave"]?.DeepClone(),
            ["topLevelTypedef"] = head,
        };
        var isTypedef = described["isTypedef"]?.GetValue<bool>() == true;
        var strictOk = described["isStrictTypedef"]?.GetValue<bool>() == req.Strict;
        var needsSave = described["needsLabviewSave"]?.GetValue<bool>() == true;
        // THE FILE'S FIRST TOP-LEVEL TYPE MUST BE THIS TYPEDEF ITSELF. Binding elements in two
        // separate runs put a copy of the first element's typedef there instead - isTypedef, the
        // element names and a later use all still looked right, and lvai_describe_ctl - until it
        // learned on 2026-10-23 to find the control's own typedef by its file name - described
        // the INNER enum as the control. This is the check that saw it, and it stays: a stray
        // descriptor at the head is a defect in a file this tool wrote, even though LabVIEW's own
        // saves can legitimately list nested typedefs first.
        // A REFNUM's typedef is LabVIEW's own save of a control it typed from a wire, and that save
        // lists the ELEMENT's typedef first (measured 2026-11-29 on Job Queue.ctl: head Job.ctl,
        // describe_ctl reads the file as the typedef `Job Queue`, a Queue refnum, bindable).
        var headOk = string.Equals(head, Path.GetFileName(req.CtlPath), StringComparison.OrdinalIgnoreCase)
                     || (req.Refnum is not null &&
                         string.Equals(head, Path.GetFileName(req.Elements[0].TypedefPath), StringComparison.OrdinalIgnoreCase));
        return (isTypedef && strictOk && !needsSave && headOk && missing.Count == 0, step);
    }

    /// <summary>
    /// The `.ctl` named by the typedef descriptor that VCTP/TopLevel index 1 points at - the
    /// control's own type - or null when that entry is not a typedef.
    /// </summary>
    internal static string? TopLevelTypedefName(XElement rsrc)
    {
        var vctp = rsrc.Element("VCTP")?.Element("Section");
        var flat = vctp?.Elements("TypeDesc").ToList();
        var first = vctp?.Element("TopLevel")?.Elements("TypeDesc")
            .FirstOrDefault(e => (string?)e.Attribute("Index") == "1");
        if (flat is null || first is null ||
            !int.TryParse((string?)first.Attribute("FlatTypeID"), out var id) || id < 0 || id >= flat.Count)
            return null;
        var descriptor = flat[id];
        return (string?)descriptor.Attribute("Type") == "TypeDef"
            ? (string?)descriptor.Element("Label")?.Attribute("Text")
            : null;
    }

    // ------------------------------------------------------------------ plumbing

    private async Task<(string? Vi, string? Failure)> HelperAsync(
        string scripts, string fileName, int timeoutSeconds, CancellationToken ct)
    {
        var aixml = Path.Combine(scripts, fileName);
        if (!File.Exists(aixml))
            return (null, Json.Error("helperMissing", $"No helper AIXML at '{aixml}'."));
        if (BackendRoute.OnPyLabview)
            return (await BackendRoute.ComposedHelperAsync(aixml, timeoutSeconds, ct), null);
        var vi = Path.Combine(AixmlBackend.HelperFolder(),
                              Path.ChangeExtension(fileName, ".vi"));
        Directory.CreateDirectory(Path.GetDirectoryName(vi)!);
        // Rebuilt whenever the AIXML is newer, so a changed helper cannot be shadowed by a stale VI.
        if (!File.Exists(vi) || File.GetLastWriteTimeUtc(aixml) > File.GetLastWriteTimeUtc(vi))
            if (await GenerateAsync(aixml, vi, "helper", timeoutSeconds, ct) is { } bad)
                return (null, Json.Error("helperGenerationFailed",
                    $"The helper '{fileName}' could not be generated.", bad));
        return (vi, null);
    }

    /// <summary>Validate, then convert. Null on success, the refusal otherwise.</summary>
    private async Task<object?> GenerateAsync(string aixml, string vi, string what,
                                              int timeoutSeconds, CancellationToken ct)
    {
        if (BackendRoute.OnPyLabview)
            return await BackendRoute.ConvertAsync(connection, aixml, vi, timeoutSeconds, ct) is { } refused
                ? new { what, step = "compose", ErrorCode = 1, ErrorMessage = refused }
                : null;

        var validation = await connection.InvokeAsync((c, t) =>
            c.ValidateAIXMLAsync(new ValidateAIXMLRequest { AiXMLFilePath = aixml },
                deadline: Rpc.Deadline(timeoutSeconds), cancellationToken: t).ResponseAsync, ct);
        if (validation.ErrorCode != 0)
            return new { what, step = "validate", validation.ErrorCode, validation.ErrorMessage };

        var generation = await connection.InvokeAsync((c, t) =>
            c.ConvertAIXMLToVIAsync(new ConvertAIXMLToVIRequest
            {
                AiXMLFilePath = aixml,
                ViPath = vi,
                OpenVI = false,
            }, deadline: Rpc.Deadline(timeoutSeconds), cancellationToken: t).ResponseAsync, ct);
        return generation.ErrorCode == 0 && File.Exists(vi)
            ? null
            : new { what, step = "convert", generation.ErrorCode, generation.ErrorMessage };
    }

    private static string Outcome(bool ok, string? failedAtStep, JsonArray steps, Stopwatch total,
                                  Request req, string note, string route = "labview") =>
        Json.Document(new JsonObject
        {
            ["route"] = route,
            ["fileRouteSkipped"] = route == "labview" ? FileRouteSkipped.Value?.DeepClone() : null,
            ["savedAs"] = File.Exists(req.CtlPath) ? SaveVersions.Of(req.CtlPath) : null,
            ["ok"] = ok,
            ["failedAtStep"] = failedAtStep,
            ["ctlPath"] = req.CtlPath,
            ["ctlExistsNow"] = File.Exists(req.CtlPath),
            ["type"] = req.Type,
            ["elementsBound"] = req.Elements.Count,
            ["projectLeftOpen"] = false,
            ["elapsedMs"] = total.ElapsedMilliseconds,
            ["note"] = note,
            ["steps"] = steps,
        });

    private static JsonObject? Values(string runnerAnswer)
    {
        try { return (JsonNode.Parse(runnerAnswer) as JsonObject)?["values"] as JsonObject; }
        catch (JsonException) { return null; }
    }

    private static string? Str(JsonObject? values, string name) =>
        values?[name] is JsonObject entry ? entry["value"]?.GetValue<string>() : null;

    private static int? Int(JsonObject? values, string name) =>
        int.TryParse(Str(values, name), out var n) ? n : null;

    internal static int Count(byte[] haystack, string needle)
    {
        var pattern = Encoding.ASCII.GetBytes(needle);
        var count = 0;
        for (var i = 0; i + pattern.Length <= haystack.Length; i++)
            if (haystack.AsSpan(i, pattern.Length).SequenceEqual(pattern)) count++;
        return count;
    }
}
