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
/// Adding private data FIELDS to a class that already exists.
///
/// WHY THIS IS A SEPARATE TOOL. `lvai_create_class` is the only other thing here that touches
/// private data and it CREATES: its `overwrite` is refused by default because it would drop the
/// class's members. So "add one field to a finished class" read as unreachable, and the measured
/// cost of believing that was a method written to take a value and NOT store it - a gap in this
/// toolset reported as a property of LabVIEW.
///
/// IT IS THE SAME PROVIDER, on the same route. `Message Maker.lvlib:Add Member Data to Private
/// Data Control.vi` takes a `Target Path`, an `AppInst` and an array of front-panel CONTROL
/// REFERENCES, and does not care how old the class is. `lvai_create_class` hands it a class it
/// made a second earlier; this hands it one with eleven members.
///
/// IT APPENDS - measured 2026-09-17, and that is the fact the whole tool rests on. On a fixture
/// built to the real shape (two fields AND their four wizard accessors) one carrier control took
/// the class from `Alpha, Beta` to `Alpha, Beta, Rechtslauf` with all four members unchanged and
/// `Read Alpha.vi` still `execState 1`. Then on a real 3-field, 9-member actor class: 4 fields,
/// 9 members, everything still executable after a project close. The verify below re-reads the
/// file and gates `ok` on the OLD fields surviving, because "appends" is exactly the property a
/// future LabVIEW could change without telling anyone.
/// </summary>
[McpServerToolType]
internal sealed class ClassFieldTools(LvaiConnection connection)
{
    private const string HelperAixmlFileName = "lvai_add_class_field.xml";

    [McpServerTool(Name = "lvai_add_class_field", Destructive = true, OpenWorld = true,
        Title = "Add private data fields to a LabVIEW class that already exists")]
    [Description("""
        Class: adds private data FIELDS to a `.lvclass` that ALREADY EXISTS, appending them and
        leaving every member alone - use it instead of lvai_create_class's `overwrite`, which drops
        every member. ADDS ONLY - lvai_remove_class_field and lvai_rename_class_field take one out
        or rename it; a field name the class already has is refused
        before LabVIEW is touched. OBJECT fields (a class, or an array of it) go in
        classFieldsJson. SCALAR fields on a class of scalar fields are written INTO THE FILE with no
        LabVIEW and no project (pinned save version kept; `route`); the rest goes to LabVIEW's
        provider, which NEEDS A PROJECT OPEN AND ACTIVE (Error 1055 otherwise) - pass projectPath
        and this call opens it.
        NO ACCESSORS are created: follow with lvai_create_accessors with `fromField` = the answer's
        `nextFromField` (the old field count) - fromField -1 resumes from the MEMBER count, which is
        wrong on a class that also has methods. Verified from the saved file; `ok` requires the old
        fields to survive as well as the new ones to arrive.
        """)]
    public async Task<string> AddClassFieldAsync(
        [Description("Absolute path to the .lvclass to extend. It must already exist")]
        string lvclassPath,
        [Description("""
            Fields to add as `<type>.<name>`, comma separated, as lvai_create_class takes them, e.g.
            `string.Hersteller,int32.Baujahr`. Existing names are refused; no cluster, array or enum.
            """)]
        string? fields = null,
        [Description("""
            OBJECT fields - a class, or an array of it - as a JSON array:
            [{"name":"Enqueuer","class":"C:\...\Message Enqueuer.lvclass","array":false}].
            `class` is the ABSOLUTE .lvclass path (vi.lib classes too); the default is the class's
            default object. Added after the scalar `fields`. pylabview backend only.
            """)]
        string? classFieldsJson = null,
        [Description("""
            The .lvproj to open first; omit only when one is already active. The file is never edited.
            """)]
        string? projectPath = null,
        [Description("""
            Where to keep the generated carrier VI (per-user temp by default). It is KEPT: deleting it
            leaves LabVIEW holding a project with a missing item.
            """)]
        string? carrierViPath = null,
        [Description("Where to keep the generated helper VI")] string? helperViPath = null,
        [Description("The helper's AIXML source; defaults to the scripts folder's copy")]
        string? helperAixmlPath = null,
        [Description("Regenerate the helper VI even when it exists")] bool regenerateHelper = false,
        [Description("Local budget in seconds, per step")] int timeoutSeconds = 300,
        [Description(AixmlBackend.RouteParameterDescription)] string? backend = null,
        [Description(RouteDescription)] string? route = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(backend, "lvai_add_class_field", async () =>
        {
            // EVERY CHECK BELOW RUNS BEFORE LABVIEW. This changes a class's private data under
            // however many members it already has, and there is no undo for a half-applied one.
            if (!File.Exists(lvclassPath))
                return Json.Error("classMissing",
                    $"No .lvclass at '{lvclassPath}'. This tool extends a class that already " +
                    "exists; lvai_create_class makes one.",
                    new { lvclassPath });

            var classPath = Path.GetFullPath(lvclassPath);
            if (!classPath.EndsWith(".lvclass", StringComparison.OrdinalIgnoreCase))
                return Json.Error("notAClass",
                    $"'{classPath}' is not a .lvclass.", new { lvclassPath = classPath });

            List<LvClass.Field> parsed;
            List<LvClass.ClassField> objects;
            try
            {
                parsed = LvClass.ParseFields(fields);
                objects = LvClass.ParseClassFields(classFieldsJson, classPath);
            }
            catch (ArgumentException e)
            {
                return Json.Error("badArguments", e.Message, new { fields, classFieldsJson });
            }

            if (parsed.Count == 0 && objects.Count == 0)
                return Json.Error("badArguments",
                    "Neither `fields` nor `classFieldsJson` names a field, so this call asks for nothing.",
                    new { fields, classFieldsJson });

            // AN OBJECT FIELD IS COMPOSED: the carrier control is class-typed, which only our
            // composer writes - NI's converter refuses `Control with type=UDClassInst`
            if (objects.Count > 0 && !BackendRoute.OnPyLabview)
                return Json.Error("classFieldNeedsPyLabview",
                    "An object field is authored as a class-typed carrier control, which NI's " +
                    "converter refuses (`Control with type=UDClassInst is not supported`). It needs " +
                    "the pylabview backend, the server's default.",
                    new { lvclassPath = classPath });

            var requested = parsed.Select(f => (f.Name, f.Type))
                .Concat(objects.Select(o => (o.Name, Type: o.AixmlType + " " + o.QualifiedName)))
                .ToList();

            var duplicateInRequest = requested.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(g => g.Count() > 1);
            if (duplicateInRequest is not null)
                return Json.Error("badArguments",
                    $"`fields` names '{duplicateInRequest.Key}' more than once.", new { fields });

            // ASK THE FILE WHAT IS ALREADY THERE. NI's provider does not check, so a repeated name
            // would give the class two fields called the same thing - which nothing downstream
            // reports and the wizard then turns into two accessors of one name.
            var before = await ClassBindTools.PrivateDataFields.ReadAsync(classPath, timeoutSeconds, ct: ct);
            if (before.Unavailable is { Length: > 0 } && before.Labels.Count == 0)
                return Json.Error("privateDataUnreadable",
                    "The class's private data could not be read, so this call cannot tell whether " +
                    $"a field name is already taken: {before.Unavailable}",
                    new { lvclassPath = classPath });

            var taken = requested.Where(f => before.Labels.Any(
                    l => string.Equals(l, f.Name, StringComparison.OrdinalIgnoreCase)))
                .Select(f => f.Name).ToArray();
            if (taken.Length > 0)
                return Json.Error("fieldAlreadyPresent",
                    $"'{Path.GetFileName(classPath)}' already has a field called " +
                    $"{string.Join(", ", taken.Select(t => $"'{t}'"))}. NI's provider would add a " +
                    "second one of that name; this refuses instead, because nothing downstream " +
                    "reports the duplicate and the accessor wizard turns it into two VIs.",
                    new JsonObject
                    {
                        ["lvclassPath"] = classPath,
                        ["taken"] = new JsonArray([.. taken.Select(t => (JsonNode)t)]),
                        ["fieldsAlreadyThere"] =
                            new JsonArray([.. before.Labels.Select(l => (JsonNode)l)]),
                    });

            // ---- THE FILE ROUTE (2026-12-06): the private data control, the class version and its
            // mutation history written as LabVIEW's add writes them, no LabVIEW, no project
            // (docs/lvclass-creation.md §10i)
            if (InPlaceEditTools.RepresentationRoute(route, out var badRoute) is not { } fileOnly) return badRoute!;
            JsonObject? fileRouteSkipped = null;
            if (!InPlaceEditTools.LabViewOnly(route))
            {
                var (fileAnswer, kind, detail) = await AddInFileAsync(classPath, parsed, objects, before, timeoutSeconds, ct);
                if (fileAnswer is not null) return fileAnswer;
                if (fileOnly)
                    return Json.Error("fileRouteRefused",
                        $"The file route does not take this add ({kind}): {detail}. Nothing was written. Omit " +
                        "route to let LabVIEW's provider do it.", new { lvclassPath = classPath, reason = kind });
                fileRouteSkipped = new JsonObject { ["reason"] = kind, ["detail"] = detail };
            }

            var aixml = helperAixmlPath ?? (StatusTools.ScriptsDirectory() is { } scripts
                ? Path.Combine(scripts, HelperAixmlFileName) : null)
                ?? throw new FileNotFoundException(
                    "The helper's AIXML source could not be located: no scripts folder next to " +
                    "the exe (lvai_status reports it as scriptsDirectory). Pass helperAixmlPath " +
                    $"explicitly, pointing at {HelperAixmlFileName}.");
            if (!File.Exists(aixml))
                throw new FileNotFoundException($"No helper AIXML at '{aixml}'.", aixml);

            var helperVi = Path.GetFullPath(helperViPath ?? Path.Combine(
                AixmlBackend.HelperFolder(), "lvai_add_class_field.vi"));
            if (Path.GetDirectoryName(helperVi) is { Length: > 0 } helperFolder)
                Directory.CreateDirectory(helperFolder);

            var steps = new JsonArray();
            var helperGenerated = false;
            if (regenerateHelper || HelperCache.NeedsRebuild(aixml, helperVi))
            {
                if (await GenerateHelperAsync(aixml, helperVi, timeoutSeconds, ct) is { } failure)
                    return failure;
                helperGenerated = true;
            }

            // THE CARRIER IS THE ARGUMENT. NI's provider takes control REFERENCES, so the fields
            // are expressed as a VI whose front panel carries one control each - the one part of
            // this AIXML is genuinely good at.
            var className = Path.GetFileNameWithoutExtension(classPath);
            var carrierVi = Path.GetFullPath(carrierViPath ?? Path.Combine(
                Path.GetTempPath(), "LabVIEWMCP", "carriers",
                $"{className}-add-{DateTime.UtcNow:yyyyMMddHHmmss}.vi"));
            if (Path.GetDirectoryName(carrierVi) is { Length: > 0 } carrierFolder)
                Directory.CreateDirectory(carrierFolder);
            var carrierAixml = Path.ChangeExtension(carrierVi, ".xml");
            await File.WriteAllTextAsync(
                carrierAixml, LvClass.CarrierAixml(className, parsed, objects), ct);

            // the field classes are found by FILE: each one's folder is searched, a vi.lib class
            // as much as a project's (the carrier sits in temp, near none of them)
            string carrier;
            using (ComposerSearch.Use([.. objects.Select(o => Path.GetDirectoryName(o.ClassPath)!)
                                             .Distinct(StringComparer.OrdinalIgnoreCase)]))
                carrier = await new BulkTools(connection).GenerateViAsync(
                    carrierAixml, carrierVi, openVI: false, measurePane: false,
                    timeoutSeconds: timeoutSeconds, ct: ct, measureDiagram: false);
            steps.Add(new JsonObject { ["step"] = "carrier", ["answer"] = Read(carrier) });
            if (!File.Exists(carrierVi))
                return Json.Error("carrierNotGenerated",
                    "The carrier VI could not be generated, so there are no control references to " +
                    "hand the provider and nothing would be added.",
                    new JsonObject { ["carrierViPath"] = carrierVi, ["steps"] = steps });

            if (projectPath is { Length: > 0 })
            {
                var opened = await new ActionTools(connection).OpenFileAsync(
                    viPath: null, viName: null, projectPath: Path.GetFullPath(projectPath),
                    projectName: Path.GetFileName(projectPath),
                    checkActive: true, timeoutSeconds, ct: ct);
                steps.Add(new JsonObject { ["step"] = "openProject", ["answer"] = Read(opened) });
                if ((Read(opened) as JsonObject)?["projectBecameActive"]?.GetValue<bool>() is false)
                    return Json.Error("projectDidNotBecomeActive",
                        "The project did not become active, and the provider reaches LabVIEW " +
                        "through Project:Active Project - it would answer Error 1055. The measured " +
                        "cause is LabVIEW not having the foreground.",
                        new JsonObject { ["steps"] = steps });
            }

            var membersBefore = MemberCount(classPath);

            var inputs = new JsonObject
            {
                ["class path"] = classPath,
                ["carrier path"] = carrierVi,
            };
            var answer = await new RunTools(connection).RunViAndReadValuesAsync(
                helperVi, inputs.ToJsonString(), includeRawXml: false, helperViPath: null,
                helperAixmlPath: null, regenerateHelper: false, timeoutSeconds, ct: ct);
            steps.Add(new JsonObject { ["step"] = "addMemberData", ["answer"] = Read(answer) });

            if (ErrorCode(Values(answer)) is { } code && code != 0)
                return Json.Document(new JsonObject
                {
                    ["ok"] = false,
                    ["route"] = "labview",
                    ["fileRouteSkipped"] = fileRouteSkipped,
                    ["errorKind"] = "providerFailed",
                    ["errorCode"] = code,
                    ["errorSource"] = ErrorSource(Values(answer)),
                    ["lvclassPath"] = classPath,
                    ["carrierViPath"] = carrierVi,
                    ["steps"] = steps,
                    ["note"] = code == 1
                        ? "Error 1 from LabVIEW Class:Open means the provider could not open the " +
                          "class. Measured cause: another class with the SAME QUALIFIED NAME is " +
                          "already in LabVIEW's memory - a copy of this class under a different " +
                          "path, typically. It is not a path-spelling problem."
                        : "The provider reported an error, so assume nothing was added and read " +
                          "the class's fields before trying again.",
                });

            // ASK THE FILE. The run reporting 0 is also what a provider that reached a different
            // copy of the class would produce - and "it appends" is a measured property, so the
            // OLD fields are checked as carefully as the new ones.
            var verify = new JsonObject();
            var verified = false;
            try
            {
                var after = await ClassBindTools.PrivateDataFields.ReadAsync(
                    classPath, timeoutSeconds, ct: ct);
                var missingNew = requested.Where(f => !after.Labels.Any(
                        l => string.Equals(l, f.Name, StringComparison.OrdinalIgnoreCase)))
                    .Select(f => f.Name).ToArray();
                var lostOld = before.Labels.Where(l => !after.Labels.Any(
                        a => string.Equals(a, l, StringComparison.OrdinalIgnoreCase))).ToArray();
                var membersAfter = MemberCount(classPath);

                verified = missingNew.Length == 0 && lostOld.Length == 0
                    && membersBefore is not null && membersAfter == membersBefore;

                verify["fieldsBefore"] =
                    new JsonArray([.. before.Labels.Select(l => (JsonNode)l)]);
                verify["fieldsAfter"] = new JsonArray([.. after.Labels.Select(l => (JsonNode)l)]);
                verify["fieldsNotAdded"] =
                    new JsonArray([.. missingNew.Select(n => (JsonNode)n)]);
                verify["fieldsLost"] = new JsonArray([.. lostOld.Select(n => (JsonNode)n)]);
                verify["membersBefore"] = membersBefore;
                verify["membersAfter"] = membersAfter;
                verify["source"] =
                    "the saved .lvclass, read with pylabview and as XML - no LabVIEW involved";
            }
            catch (Exception e) when (e is IOException or System.Xml.XmlException)
            {
                verify["note"] = $"The class could not be re-read: {e.Message}";
            }

            return Json.Document(new JsonObject
            {
                ["ok"] = verified,
                ["route"] = "labview",
                ["fileRouteSkipped"] = fileRouteSkipped,
                ["lvclassPath"] = classPath,
                ["fieldsAdded"] = new JsonArray([
                    .. parsed.Select(f => (JsonNode)new JsonObject { ["name"] = f.Name, ["type"] = f.Type }),
                    .. objects.Select(o => (JsonNode)new JsonObject
                    {
                        ["name"] = o.Name,
                        ["type"] = o.AixmlType,
                        ["class"] = o.QualifiedName,
                        ["classPath"] = o.ClassPath,
                    })]),
                ["nextFromField"] = before.Labels.Count,
                ["carrierViPath"] = carrierVi,
                ["helperViPath"] = helperVi,
                ["helperAixmlPath"] = Path.GetFullPath(aixml),
                ["helperGenerated"] = helperGenerated,
                ["verify"] = verify,
                ["steps"] = steps,
                ["note"] = verified
                    ? "Added and verified from the saved class file: the new field(s) are there, " +
                      "every old one survived, and the member count did not move. The new field " +
                      "has NO accessors - call lvai_create_accessors with fromField set to " +
                      "`nextFromField` above, because -1 resumes from the MEMBER count and that is " +
                      "wrong on a class that also has methods. Then check the class with " +
                      "lvai_exec_state after a project close."
                    : "The provider reported 0, but the saved class does not look right - read " +
                      "verify.fieldsNotAdded, verify.fieldsLost and the member counts. A lost " +
                      "field means the provider REPLACED rather than appended, which would be a " +
                      "change in measured behaviour and is worth reporting.",
            });
        }));

    internal const string RouteDescription = """
        Omit it: the FILE route for scalar fields on a class whose fields are all scalars, written
        with no LabVIEW and no project (pinned save version kept) - the private data control, the
        class version and its mutation history as LabVIEW's add writes them; anything else goes to
        LabVIEW's provider and `fileRouteSkipped` says why. "file": that route only, refused where it
        does not fit. "labview": the provider only.
        """;

    /// <summary>
    /// THE FILE ROUTE (2026-12-06, docs/lvclass-creation.md §10i). The private data control is read
    /// out of the class, exported by the reader (as a VI, so its panel cluster comes out), the new
    /// fields appended to the cluster literal, composed and turned into a typedef
    /// (`pylv-compose-ctl.py`), and grafted onto the OLD control (`pylv-class-add-fields.py`), which
    /// keeps its class link and head. Then what LabVIEW's add changes besides: <c>NI.Lib.Version</c>
    /// counted up and an entry appended to <c>NI.LVClass.Geneology</c> (<see cref="ClassGeneology"/>,
    /// byte for byte LabVIEW's on two measured adds). Only plain scalar fields on both sides: an
    /// object field, a typedef field already in the class, a timestamp or a default this cannot
    /// flatten go to LabVIEW's provider.
    /// </summary>
    private async Task<(string? Answer, string? Kind, string? Detail)> AddInFileAsync(
        string classPath, List<LvClass.Field> fields, List<LvClass.ClassField> objects,
        ClassBindTools.PrivateDataFields before, int timeoutSeconds, CancellationToken ct)
    {
        if (objects.Count > 0) return (null, "objectField", "an object field is added through LabVIEW's provider");

        // the new defaults, flattened as the history stores them, and as cluster literal values
        byte[] defaults;
        try { defaults = [.. fields.SelectMany(f => ClassGeneology.FlattenDefault(f.Type, f.Default))]; }
        catch (ClassGeneology.Refused r) { return (null, r.Kind, r.Message); }
        var literals = fields.Select(f => f.Default ?? LvClass.LiteralFor(f.Type) ?? "").ToList();
        if (literals.FirstOrDefault(l => l.IndexOfAny([',', '[', ']', '{', '}', '"', '\\', '<', '>', '&']) >= 0) is { } odd)
            return (null, "fieldDefault", $"the default '{odd}' is not written into a cluster literal by the file route");

        var change = new PrivateDataChange(
            Kept: [.. Enumerable.Range(0, before.Labels.Count)],
            Added: [.. fields.Select((f, i) => (Element: $"{f.Type}.{f.Name}", Literal: literals[i]))],
            AddedNames: [.. fields.Select(f => f.Name)],
            AddedDefaults: defaults);
        var (edit, kind, detail) = await ComposePrivateDataAsync(classPath, before, change, timeoutSeconds, ct);
        if (edit is null) return (null, kind, detail);

        try
        {
            var backupFolder = InPlaceEditTools.BackupFolder();
            if (InPlaceEditTools.Backup(classPath, backupFolder) is not { } backup)
                return (null, "backupFailed", "the class file could not be backed up, so it was not written");
            var membersBefore = MemberCount(classPath);
            await LvTextFile.WriteAsync(classPath, edit.Text, edit.Style, ct);

            // ---- 5. verify from the FILE
            var after = await ClassBindTools.PrivateDataFields.ReadAsync(classPath, timeoutSeconds, ct: ct);
            var verified = after.Unavailable is null && after.Labels.SequenceEqual(edit.Labels) && MemberCount(classPath) == membersBefore;
            if (!verified)
            {
                // put back as it was, and let LabVIEW's provider do the add (or refuse under route "file")
                var membersWritten = MemberCount(classPath);
                File.Copy(backup, classPath, overwrite: true);
                return (null, "verifyFailed",
                    $"the written class read back with fields [{string.Join(", ", after.Labels)}] and " +
                    $"{membersWritten} members, not as asked, so it was put back from {backup}");
            }
            return (Json.Document(new JsonObject
            {
                ["ok"] = verified,
                ["route"] = "file",
                ["lvclassPath"] = classPath,
                ["fieldsAdded"] = new JsonArray([.. fields.Select(f => (JsonNode)new JsonObject { ["name"] = f.Name, ["type"] = f.Type })]),
                ["nextFromField"] = before.Labels.Count,
                ["classVersion"] = new JsonObject { ["before"] = edit.OldVersion, ["after"] = edit.NewVersion },
                ["historyEntryAppended"] = edit.HistoryAppended,
                ["dataSpaceDropped"] = edit.DataSpaceDropped?.DeepClone(),
                ["verify"] = new JsonObject
                {
                    ["fieldsBefore"] = new JsonArray([.. before.Labels.Select(l => (JsonNode)l)]),
                    ["fieldsAfter"] = new JsonArray([.. after.Labels.Select(l => (JsonNode)l)]),
                    ["membersBefore"] = membersBefore,
                    ["source"] = "the saved .lvclass, read with pylabview - no LabVIEW involved",
                },
                ["backupPath"] = backup,
                ["savedAs"] = SaveVersions.Of(classPath),
                ["note"] = "Added in the file with no LabVIEW and no project, as LabVIEW's provider writes it: the private " +
                      "data control, NI.Lib.Version counted up and an entry in the class's mutation history " +
                      "(NI.LVClass.Geneology). The new field has NO accessors - call lvai_create_accessors with " +
                      "fromField set to `nextFromField`. Executability was not read: lvai_exec_state.",
            }), null, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or System.Xml.XmlException)
        {
            return (null, "fileRouteFailed", e.Message);
        }
    }

    /// <summary>
    /// What a file-route edit does to the private data cluster: the OLD fields it keeps (their old
    /// indices, in the new order) and the fields it appends after them - as AIXML cluster elements
    /// (`type.name`) with their literals, their names and their defaults flattened as the history
    /// stores them. An add keeps every field; a removal appends none.
    /// </summary>
    internal sealed record PrivateDataChange(
        IReadOnlyList<int> Kept, IReadOnlyList<(string Element, string Literal)> Added,
        IReadOnlyList<string> AddedNames, byte[] AddedDefaults);

    /// <summary>The class text with the private data control, the version and the history replaced.</summary>
    internal sealed record PrivateDataEdit(
        string Text, LvTextFile.Style Style, IReadOnlyList<string> Labels, string OldVersion, string NewVersion,
        bool HistoryAppended, JsonNode? DataSpaceDropped);

    /// <summary>
    /// THE FILE ROUTE'S CORE, shared by an add (§10i) and a removal (§10j): the private data control
    /// is read out of the class, exported by the reader (as a VI, so its panel cluster comes out), the
    /// cluster rebuilt from the kept elements and the added ones, composed and turned into a typedef
    /// (`pylv-compose-ctl.py`), and grafted onto the OLD control (`pylv-class-add-fields.py`), which
    /// keeps its class link and head. Then what LabVIEW's edit changes besides: <c>NI.Lib.Version</c>
    /// counted up and an entry appended to <c>NI.LVClass.Geneology</c> (<see cref="ClassGeneology"/>).
    /// Only plain scalar fields: a class with any other field goes to LabVIEW. Nothing is written
    /// here - the caller writes <see cref="PrivateDataEdit.Text"/> after its own edits.
    /// </summary>
    internal async Task<(PrivateDataEdit? Edit, string? Kind, string? Detail)> ComposePrivateDataAsync(
        string classPath, ClassBindTools.PrivateDataFields before, PrivateDataChange change,
        int timeoutSeconds, CancellationToken ct)
    {
        if (!BackendRoute.OnPyLabview) return (null, "backend", "the file route is the pylabview backend's");
        if (PyLabview.Locate() is not { } bundle) return (null, "notProvisioned", PyLabview.NotProvisionedMessage());
        if (StatusTools.ScriptsDirectory() is not { } scripts) return (null, "noScriptsDirectory", "the scripts folder is missing");

        var guard = await new OwnerMemoryGuard(connection).CheckAsync(OwnerFile.Read(classPath), timeoutSeconds, ct);
        if (guard.Held) return (null, "ownerInMemory", guard.Reason);

        var (text, style) = LvTextFile.Read(classPath);
        var privateData = ClassGeneology.PrivateData.Matches(text);
        var version = ClassGeneology.LibVersion.Matches(text);
        var history = ClassGeneology.Property.Matches(text);
        if (privateData.Count != 1) return (null, "noPrivateData", $"the class file carries {privateData.Count} private data properties");
        if (version.Count != 1) return (null, "noVersion", $"the class file carries {version.Count} NI.Lib.Version properties");
        if (history.Count > 1) return (null, "geneologyUnread", "the class file carries more than one history");
        var classFile = Path.GetFileName(classPath);
        var ctlName = Path.GetFileNameWithoutExtension(classPath) + ".ctl";
        byte[] control;
        try
        {
            control = LvClass.Unwrap(privateData[0].Groups[2].Value);
            ClassGeneology.EntryTypes(control, classFile);          // every existing field a plain scalar
        }
        catch (ClassGeneology.Refused r) { return (null, r.Kind, r.Message); }
        catch (Exception e) when (e is InvalidDataException or FormatException) { return (null, "privateDataUnreadable", e.Message); }

        var work = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "class-field-file", Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(work);
        try
        {
            var py = new PyLabviewTools(connection);
            // ---- 1. the cluster as AIXML: the reader writes a .ctl's panel control only for a VI
            var asVi = Path.Combine(work, "private data.vi");
            await File.WriteAllBytesAsync(asVi, control, ct);
            var read = await BulkTools.RunScriptAsync(bundle, scripts, Path.Combine("aixml-pylabview", "vi2aixml.py"),
                [asVi], "readPrivateData", timeoutSeconds, ct);
            if (read["exitCode"]?.GetValue<int>() is not 0)
                return (null, "readerFailed", read["stderr"]?.GetValue<string>() ?? "the reader failed");
            var exported = read["stdout"]?.GetValue<string>() ?? "";
            var end = exported.IndexOf("</VI>", StringComparison.Ordinal);
            if (end < 0) return (null, "readerFailed", "the reader wrote no VI");
            var doc = XDocument.Parse(exported[..(end + 5)]);
            var clusters = doc.Root!.Elements().ToList();
            if (clusters.Count != 1 || clusters[0].Name != "Control" ||
                (string?)clusters[0].Attribute("type") is not { } type || !type.StartsWith("cluster{", StringComparison.Ordinal) ||
                !type.EndsWith('}') || (string?)clusters[0].Attribute("value") is not { } value ||
                !value.StartsWith('[') || !value.EndsWith(']'))
                return (null, "privateDataUnread", "the reader did not export the private data as one cluster control");
            var cluster = clusters[0];
            var types = SplitTopLevel(type["cluster{".Length..^1]);
            var values = SplitTopLevel(value[1..^1]);
            if (types.Count != before.Labels.Count || values.Count != before.Labels.Count)
                return (null, "privateDataUnread",
                    $"the reader's cluster has {types.Count} types and {values.Count} values for {before.Labels.Count} fields");
            var newTypes = change.Kept.Select(k => types[k]).Concat(change.Added.Select(a => a.Element)).ToList();
            var newValues = change.Kept.Select(k => values[k]).Concat(change.Added.Select(a => a.Literal)).ToList();
            if (newTypes.Count == 0)
                return (null, "noFieldLeft", "removing every field leaves an empty cluster, which the file route does not write");
            cluster.SetAttributeValue("type", "cluster{" + string.Join(",", newTypes) + "}");
            cluster.SetAttributeValue("value", "[" + string.Join(",", newValues) + "]");
            doc.Root.SetAttributeValue("_name", "private data.vi");
            // the reader's notes: a control has no diagram terminal, which it notes as a loss
            doc.DescendantNodes().OfType<XComment>().ToList().ForEach(c => c.Remove());
            var carrierXml = Path.Combine(work, "carrier.xml");
            await File.WriteAllTextAsync(carrierXml, doc.Root.ToString(), ct);

            // ---- 2. composed in the version the private data control is ALREADY saved in, made a
            // typedef. Not the project's pin: NI's provider writes the control in the running
            // LabVIEW's version in a pinned project too, and composing at the pin refused every
            // class created there (`versionMismatch`, acceptance F4, 2026-12-07). The class keeps
            // the version it has; lvai_save_for_previous does not cover .lvclass files.
            var carrierVi = Path.Combine(work, "carrier.vi");
            var pinBefore = AixmlComposer.PinPath.Value;
            var releaseBefore = AixmlComposer.WriteRelease.Value;
            AixmlComposer.PinPath.Value = classPath;
            AixmlComposer.WriteRelease.Value = SaveVersions.Of(asVi) is { } own ? SaveVersions.Release(own) : null;
            string? refused;
            try { refused = await BackendRoute.ConvertAsync(connection, carrierXml, carrierVi, timeoutSeconds, ct); }
            finally
            {
                AixmlComposer.PinPath.Value = pinBefore;
                AixmlComposer.WriteRelease.Value = releaseBefore;
            }
            if (refused is not null || !File.Exists(carrierVi)) return (null, "composerRefused", refused ?? "no carrier written");
            if (SaveVersions.Of(carrierVi) is { } composedVersion && SaveVersions.Of(asVi) is { } oldVersion && composedVersion != oldVersion)
                return (null, "versionMismatch", $"the private data control is saved as {oldVersion}, the composer wrote {composedVersion}");
            var composed = JsonNode.Parse(await py.ExtractAsync(carrierVi, Path.Combine(work, "new"), annotate: false, timeoutSeconds, ct))?["mainXml"]?.GetValue<string>();
            if (composed is null || !File.Exists(composed)) return (null, "extractFailed", "pylabview could not read the composed control");
            var made = await BulkTools.RunScriptAsync(bundle, scripts, "pylv-compose-ctl.py", [composed, ctlName], "composeCtl", timeoutSeconds, ct);
            if (made["exitCode"]?.GetValue<int>() is not 0)
            {
                var (_, k, d) = InPlaceEditTools.ScriptRefusal(made["stderr"]?.GetValue<string>());
                return (null, k, d);
            }

            // ---- 3. grafted onto the old control
            var oldCtl = Path.Combine(work, ctlName);
            await File.WriteAllBytesAsync(oldCtl, control, ct);
            var oldMain = JsonNode.Parse(await py.ExtractAsync(oldCtl, Path.Combine(work, "old"), annotate: false, timeoutSeconds, ct))?["mainXml"]?.GetValue<string>();
            if (oldMain is null || !File.Exists(oldMain)) return (null, "extractFailed", "pylabview could not read the private data control");
            var merged = await BulkTools.RunScriptAsync(bundle, scripts, "pylv-class-add-fields.py", [oldMain, composed, classFile], "addFields", timeoutSeconds, ct);
            if (merged["exitCode"]?.GetValue<int>() is not 0)
            {
                var (_, k, d) = InPlaceEditTools.ScriptRefusal(merged["stderr"]?.GetValue<string>());
                return (null, k, d);
            }
            var rebuilt = Path.Combine(work, "rebuilt.ctl");
            var rebuild = JsonNode.Parse(await py.RebuildAsync(oldMain, rebuilt, timeoutSeconds, ct));
            if (rebuild?["ok"]?.GetValue<bool>() != true || !File.Exists(rebuilt))
                return (null, "rebuildFailed", "pylabview could not rebuild the private data control");
            var newControl = await File.ReadAllBytesAsync(rebuilt, ct);

            // ---- 4. the class: control, version, history
            var wanted = change.Kept.Select(k => before.Labels[k]).Concat(change.AddedNames).ToList();
            var oldVersionText = version[0].Groups[2].Value;
            string newVersionText;
            byte[]? newHistory = null;
            try
            {
                newVersionText = ClassGeneology.NextVersion(oldVersionText);
                var (_, labels) = ClassGeneology.EntryTypes(newControl, classFile);
                if (!labels.SequenceEqual(wanted))
                    return (null, "composedFieldsDiffer", $"the composed control's fields are {string.Join(", ", labels)}");
                if (history.Count == 1)
                {
                    var oldHistory = LvClass.DecodeProperty(history[0].Groups[2].Value);
                    newHistory = change.Added.Count > 0
                        ? ClassGeneology.Append(oldHistory, control, newControl, classFile, oldVersionText, newVersionText, change.AddedDefaults)
                        : ClassGeneology.AppendRemoved(oldHistory, control, newControl, classFile, oldVersionText, newVersionText, change.Kept);
                }
            }
            catch (ClassGeneology.Refused r) { return (null, r.Kind, r.Message); }

            var edits = new List<(Group At, string With)>
            {
                (privateData[0].Groups[2], LvClass.Rewrap(privateData[0].Groups[2].Value, newControl)),
                (version[0].Groups[2], newVersionText),
            };
            if (newHistory is not null) edits.Add((history[0].Groups[2], LvClass.EncodeProperty(newHistory)));
            var edited = text;
            foreach (var (at, with) in edits.OrderByDescending(e => e.At.Index))
                edited = edited[..at.Index] + with + edited[(at.Index + at.Length)..];
            try { XDocument.Parse(edited); }
            catch (System.Xml.XmlException e) { return (null, "classEditFailed", e.Message); }

            return (new PrivateDataEdit(edited, style, wanted, oldVersionText, newVersionText, newHistory is not null,
                JsonNode.Parse(merged["stdout"]?.GetValue<string>() ?? "{}")?["dataSpaceDropped"]?.DeepClone()), null, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or System.Xml.XmlException)
        {
            return (null, "fileRouteFailed", e.Message);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// An AIXML cluster's type or value list split at its TOP-LEVEL commas: an enum type
    /// (`uint16{A,B}.Mode`) keeps its items. Text values carry a comma as `\2C`, never raw.
    /// </summary>
    internal static List<string> SplitTopLevel(string list)
    {
        var parts = new List<string>();
        if (list.Length == 0) return parts;
        var depth = 0;
        var start = 0;
        for (var i = 0; i < list.Length; i++)
        {
            switch (list[i])
            {
                case '{' or '[': depth++; break;
                case '}' or ']': depth--; break;
                case ',' when depth == 0:
                    parts.Add(list[start..i]);
                    start = i + 1;
                    break;
            }
        }
        parts.Add(list[start..]);
        return parts;
    }

    /// <summary>
    /// How many members the class lists, read straight out of the `.lvclass` XML. It is here as a
    /// SECOND witness beside the field list: the failure this tool exists to avoid is losing
    /// members, and a field reader cannot see one go. Null when the file will not parse, which is
    /// reported rather than counted as unchanged.
    ///
    /// FILTERED ON <c>Type="VI"</c> rather than on having a URL, because a class's PARENT LINK is
    /// an <c>&lt;Item Type="Parent"&gt;</c> that carries one too - counting it would still detect a
    /// lost member, but the number printed beside it would not be the member count it claims to be.
    /// </summary>
    internal static int? MemberCount(string classPath)
    {
        try
        {
            return XDocument.Load(classPath).Descendants("Item")
                .Count(i => i.Attribute("Type")?.Value == "VI");
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException)
        {
            return null;
        }
    }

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

        return generation.ErrorCode != 0
            ? Json.Error("helperNotGenerated",
                $"The helper VI could not be generated: {generation.ErrorMessage}",
                new { helperViPath = helperVi, errorCode = generation.ErrorCode })
            : null;
    }

    private static JsonNode? Read(string answer)
    {
        try { return JsonNode.Parse(answer); }
        catch (JsonException) { return JsonValue.Create(answer); }
    }

    private static JsonObject? Values(string answer) =>
        (Read(answer) as JsonObject)?["values"] as JsonObject;

    private static int? ErrorCode(JsonObject? values)
    {
        if ((values?["error out"] as JsonObject)?["xml"]?.GetValue<string>() is not { } xml)
            return null;
        var match = Regex.Match(xml, "<Name>code</Name>\\s*<Val>(-?\\d+)</Val>");
        return match.Success && int.TryParse(match.Groups[1].Value, out var code) ? code : null;
    }

    private static string? ErrorSource(JsonObject? values)
    {
        if ((values?["error out"] as JsonObject)?["xml"]?.GetValue<string>() is not { } xml)
            return null;
        var match = Regex.Match(xml, "<Name>source</Name>\\s*<Val>(.*?)</Val>", RegexOptions.Singleline);
        return match.Success && match.Groups[1].Value.Length > 0 ? match.Groups[1].Value : null;
    }
}
