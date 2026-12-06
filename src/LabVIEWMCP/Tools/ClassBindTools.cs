using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Binding typedefs onto the fields of a class's private data control, in one call.
///
/// WHY THIS IS A TOOL. Measured 2026-09-02: the export -> bind -> bind -> verify -> import
/// sequence cost <b>116 s of wall clock for 0.8 s inside LabVIEW</b> - a ratio of 145 : 1, the
/// worst step of that whole run. Five round trips whose shape never varies, and a round trip is a
/// model turn at a measured median of 7.1 s. The saving is turns, not milliseconds.
///
/// IT ALSO CLOSES THE HOLE THAT MADE THAT RUN REPORT A SUCCESS IT HAD NOT EARNED. Both
/// <c>Replace</c> calls answered <c>error out = 0</c> and installed the right types, and NEITHER
/// bound - because <c>DAQmx Task Name NI_Silver.ctl</c> and <c>errclust.llb\Error Cluster.ctl</c>
/// are not typedefs. So this call VETS EVERY SOURCE FIRST, with <see cref="CtlTools"/>, and refuses
/// a non-typedef by name before it touches the class. The check costs no LabVIEW time at all.
///
/// THE THREE STEPS ARE NOT COLLAPSIBLE, and <c>scripts/lvpdc_README.md</c> is the evidence:
/// <c>{LV.Control}</c> <c>Replace</c> is refused on a class private data control with
/// <c>Error 1073</c> and allowed on an ordinary <c>.ctl</c>, so the edit happens on an exported
/// copy and is moved back. What this tool removes is the round trips between them, not the steps.
///
/// A PROJECT MUST BE OPEN AND ACTIVE, and it must STAY open. Both helpers wire the IDE's
/// application instance into <c>LVClass.Open</c> so they reach the class the project holds rather
/// than a second copy beside it. Unwired plus project open answers <c>Error 1073</c> on
/// <c>Move</c>; wired plus project closed answers <c>Error 1055</c>; and a close/reopen cycle
/// around a class rewritten through an unwired open killed LabVIEW outright.
///
/// BIND BEFORE GENERATING THE ACCESSORS. An accessor made after the binding carries the typedef;
/// one made before keeps the bare type and nothing refreshes it - not a save, not a project
/// open/close. This tool reports how many accessors already exist so that ordering mistake is
/// visible rather than discovered weeks later.
/// </summary>
[McpServerToolType]
internal sealed class ClassBindTools(LvaiConnection connection)
{
    internal const string ExportHelperFileName = "lvpdc_export.xml";
    internal const string BindHelperFileName = "lvpdc_bind_typedef.xml";
    internal const string ImportHelperFileName = "lvpdc_import.xml";

    [McpServerTool(Name = "lvai_bind_class_fields", Destructive = true, OpenWorld = true,
                   Title = "Bind typedefs onto a class's private data fields")]
    [Description("""
        Typedef: bind `.ctl` TYPEDEFS onto fields of a `.lvclass`'s private data control in one
        call. MUTATING. DEFAULT: the FILE route - the control is rewritten inside the .lvclass with
        no LabVIEW and no project, so the class must NOT be held by LabVIEW (an active project
        listing it sends the call to LabVIEW's route, `fileRouteSkipped`). LabVIEW's route exports
        the cluster, Replaces each field and imports it back; there the project must be OPEN and
        ACTIVE and stays open (pass projectPath to open it).
        Every source is vetted first and a non-typedef is REFUSED by name - it would "bind" with
        error 0 and produce no link (lvai_describe_ctl tells beforehand); `force` installs the type
        anyway. Fields by `field` label (a misspelling answers the real names) or `fieldIndex`.
        BIND BEFORE GENERATING ACCESSORS - an earlier accessor
        keeps the bare type; `accessorsAlreadyPresent` warns. Each field reports `typedefBefore`,
        `typedefAfter` and `boundInFile`; `ok` is false unless the saved file agrees.
        """)]
    public async Task<string> BindClassFieldsAsync(
        [Description(@"Absolute path to the .lvclass whose private data is to be bound")]
        string lvclassPath,
        [Description("""
            JSON array, field or fieldIndex plus ctlPath:
            [{"field":"Task Reference","ctlPath":"C:\\ctl\\Task.ctl"},{"fieldIndex":1,"ctlPath":"..."}]
            """)]
        string bindingsJson,
        [Description("The .lvproj to open and leave open; omit only when one is already active (Error 1055).")]
        string? projectPath = null,
        [Description("Bind even when the source .ctl is not a typedef. It will not bind.")]
        bool force = false,
        [Description("Read the saved class back and confirm each field really is a TypeDef now")]
        bool verify = true,
        [Description("Keep the exported scratch .ctl instead of deleting it")]
        bool keepExportedCtl = false,
        [Description("Where to keep the generated helper VIs")] string? helperDirectory = null,
        [Description("Regenerate the helper VIs even when they exist")] bool regenerateHelpers = false,
        [Description("Local budget in seconds, per step")] int timeoutSeconds = 300,
        [Description(AixmlBackend.RouteParameterDescription)] string? backend = null,
        [Description(BindRouteDescription)] string? route = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(backend, "lvai_bind_class_fields", async () =>
        {
            if (InPlaceEditTools.RepresentationRoute(route, out var badRoute) is not { } fileOnly) return badRoute!;
            if (!File.Exists(lvclassPath))
                return Json.Error("badArguments", $"No .lvclass at '{lvclassPath}'.");
            if (projectPath is { Length: > 0 } && !File.Exists(projectPath))
                return Json.Error("badArguments", $"No .lvproj at projectPath '{projectPath}'.");

            List<BindingRequest> requested;
            try { requested = BindingRequest.ParseAll(bindingsJson); }
            catch (ArgumentException bad) { return Json.Error("badArguments", bad.Message); }

            var total = Stopwatch.StartNew();
            var classPath = Path.GetFullPath(lvclassPath);
            var steps = new JsonArray();

            // ---- 1. The class's own field list, read off the file. No LabVIEW, and it is what
            //         turns a field NAME into the index the helper wants.
            PrivateDataFields fields;
            try { fields = await PrivateDataFields.ReadAsync(classPath, timeoutSeconds, ct: ct); }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                return Json.Error("privateDataUnreadable",
                    $"The private data control of '{Path.GetFileName(classPath)}' could not be " +
                    $"read: {ex.Message}", new { lvclassPath = classPath });
            }

            if (fields.Unavailable is { } why)
                return Json.Error("privateDataUnreadable", why, new { lvclassPath = classPath });

            // ---- 2. Resolve every binding and vet every source, BEFORE anything is touched.
            //         pylv_apply refuses a malformed operation before the extract for the same
            //         reason: a typo should cost a message, not a half-edited class.
            var bindings = new List<Binding>();
            foreach (var request in requested)
            {
                int index;
                if (request.FieldIndex is { } given)
                {
                    if (given < 0 || given >= fields.Labels.Count)
                        return Json.Error("badArguments",
                            $"fieldIndex {given} is outside the private data control, which has " +
                            $"{fields.Labels.Count} field(s).",
                            new { fields = fields.Labels });
                    index = given;
                }
                else
                {
                    index = fields.Labels.FindIndex(l =>
                        string.Equals(l, request.Field, StringComparison.OrdinalIgnoreCase));
                    if (index < 0)
                        return Json.Error("fieldNotFound",
                            $"'{request.Field}' is not a field of this class's private data.",
                            new { asked = request.Field, fields = fields.Labels });
                }

                if (!File.Exists(request.CtlPath))
                    return Json.Error("badArguments",
                        $"No .ctl at '{request.CtlPath}' for field '{fields.Labels[index]}'.");

                var verdict = await CtlVerdictAsync(request.CtlPath, timeoutSeconds, ct: ct);
                if (!force && verdict.Bindable is false)
                    return Json.Error("sourceIsNotATypedef",
                        $"'{Path.GetFileName(request.CtlPath)}' cannot be bound to: " +
                        verdict.WhyNot + " Nothing was changed. Pass force:true to install the " +
                        "type anyway, knowing no typedef link will result.",
                        new
                        {
                            field = fields.Labels[index],
                            ctlPath = request.CtlPath,
                            controlVIType = verdict.Kind,
                            controlVITypeName = verdict.KindName,
                            wrappedType = verdict.WrappedType,
                        });

                bindings.Add(new Binding(index, fields.Labels[index],
                                         Path.GetFullPath(request.CtlPath), verdict));
            }

            if (bindings.Count == 0)
                return Json.Error("badArguments", "bindingsJson named no bindings.");

            steps.Add(new JsonObject
            {
                ["step"] = "vetSources",
                ["fields"] = new JsonArray([.. fields.Labels.Select(l => (JsonNode)l!)]),
                ["bindings"] = new JsonArray([.. bindings.Select(b => (JsonNode)new JsonObject
                {
                    ["field"] = b.Field,
                    ["fieldIndex"] = b.Index,
                    ["ctlPath"] = b.CtlPath,
                    ["controlVITypeName"] = b.Verdict.KindName,
                    ["alreadyBound"] = fields.BoundTypedefs.Contains(b.Index),
                })]),
                ["note"] = "No LabVIEW was involved in this step.",
            });

            // ---- 2b. The FILE route (2026-12-06): the private data control edited with no LabVIEW.
            JsonObject? skipped = null;
            if (!InPlaceEditTools.LabViewOnly(route))
            {
                var (answer, refusedWhy, detail) = await BindInFileAsync(classPath, bindings, fields, timeoutSeconds, ct);
                if (answer is not null)
                {
                    answer["steps"] = steps;
                    answer["elapsedMs"] = total.ElapsedMilliseconds;
                    return Json.Document(answer);
                }
                if (fileOnly)
                    return Json.Error("fileRouteRefused",
                        $"The file route does not take this bind ({refusedWhy}): {detail}. Nothing was written. " +
                        "Omit route to let LabVIEW do it.", new { lvclassPath = classPath, reason = refusedWhy });
                skipped = new JsonObject { ["reason"] = refusedWhy, ["detail"] = detail };
            }

            // ---- 3. The three helpers.
            var scripts = StatusTools.ScriptsDirectory();
            var helperFolder = helperDirectory ??
                               Path.Combine(AixmlBackend.HelperFolder());
            Directory.CreateDirectory(helperFolder);

            var helpers = new Dictionary<string, string>();
            foreach (var name in new[] { ExportHelperFileName, BindHelperFileName, ImportHelperFileName })
            {
                var source = scripts is null ? null : Path.Combine(scripts, name);
                if (source is null || !File.Exists(source))
                    return Json.Error("helperMissing",
                        $"The helper's AIXML source could not be located ({name} in the folder " +
                        "lvai_status reports as scriptsDirectory).");

                var vi = Path.Combine(helperFolder, Path.ChangeExtension(name, ".vi"));
                if (regenerateHelpers || HelperCache.NeedsRebuild(source, vi))
                {
                    var built = await new BulkTools(connection).GenerateViAsync(
                        source, vi, openVI: false, measurePane: false, panePattern: null,
                        timeoutSeconds, ct: ct, measureDiagram: false);
                    if (!File.Exists(vi))
                        return Json.Document(new JsonObject
                        {
                            ["ok"] = false,
                            ["failedAtStep"] = "helper",
                            ["helper"] = name,
                            ["answer"] = Read(built),
                            ["note"] = "The helper could not be generated, so nothing was changed.",
                        });
                }
                helpers[name] = vi;
            }

            // ---- 4. The project, open and ACTIVE - and left that way.
            if (projectPath is { Length: > 0 })
            {
                var opened = await new ActionTools(connection).OpenFileAsync(
                    viPath: null, viName: null, projectPath: Path.GetFullPath(projectPath),
                    projectName: Path.GetFileName(projectPath),
                    checkActive: true, timeoutSeconds, ct: ct);
                steps.Add(new JsonObject
                {
                    ["step"] = "openProject",
                    ["answer"] = Read(opened),
                    ["note"] = "Left OPEN on purpose. Cycling the project around a rewritten " +
                               "private data control has killed LabVIEW (bad mlabel length).",
                });
            }

            // ---- 5. Export -> bind each -> import.
            var scratchCtl = Path.Combine(Path.GetDirectoryName(classPath)!,
                Path.GetFileNameWithoutExtension(classPath) + "_PDC.ctl");

            var export = await RunHelperAsync(helpers[ExportHelperFileName], new JsonObject
            {
                ["class path"] = classPath,
                ["out name"] = Path.GetFileName(scratchCtl),
            }, timeoutSeconds, ct: ct);
            steps.Add(Step("export", export));
            if (StageFailed(export, "error out") is { } exportCode)
                return Stop(steps, "export", exportCode, total,
                    "The private data control was not exported, so the class is untouched. " +
                    "Error 1055 means no project is active. ERROR 1073 ON `Move` IS AMBIGUOUS and " +
                    "this note used to name only one cause: it can mean the class is held by a " +
                    "project the helper did not reach, OR that this LabVIEW instance is degraded. " +
                    "Measured 2026-09-03 - 1073 reproduced with a DECOY project open that did not " +
                    "list the class at all, and the identical call succeeded after a LabVIEW " +
                    "restart. That instance's log carried 200 DWarn LINES predating the session " +
                    "- a saturated counter, so 100 events and a floor rather than a magnitude " +
                    "(RTSetCleanupProc, leaf and root VIs in different contexts) and the accessor " +
                    "wizard was also answering Error 1562. So check the project first, and if it " +
                    "is right, read LabVIEW_32_*_cur.txt in %TEMP% and restart LabVIEW.");

            var perField = new JsonArray();
            foreach (var binding in bindings)
            {
                var bind = await RunHelperAsync(helpers[BindHelperFileName], new JsonObject
                {
                    ["ctl path"] = scratchCtl,
                    ["typedef path"] = binding.CtlPath,
                    ["field index"] = binding.Index.ToString(),
                }, timeoutSeconds, ct: ct);

                var values = Values(bind);
                perField.Add(new JsonObject
                {
                    ["field"] = binding.Field,
                    ["fieldIndex"] = binding.Index,
                    ["ctlPath"] = binding.CtlPath,
                    ["typedefBefore"] = Scalar(values, "typedef before"),
                    ["typedefAfter"] = Scalar(values, "typedef after"),
                    ["errorCode"] = StageCode(values, "error out"),
                });

                if (StageFailed(bind, "error out") is { } bindCode)
                {
                    steps.Add(Step($"bind:{binding.Field}", bind));
                    return Stop(steps, $"bind:{binding.Field}", bindCode, total,
                        "The scratch .ctl was left in place at " + scratchCtl + " so the partial " +
                        "edit can be inspected; the CLASS is unchanged, because nothing was " +
                        "imported.", perField);
                }
            }
            steps.Add(new JsonObject { ["step"] = "bind", ["fields"] = perField.DeepClone() });

            var import = await RunHelperAsync(helpers[ImportHelperFileName], new JsonObject
            {
                ["class path"] = classPath,
                ["ctl path"] = scratchCtl,
            }, timeoutSeconds, ct: ct);
            steps.Add(Step("import", import));
            if (StageFailed(import, "error out") is { } importCode)
                return Stop(steps, "import", importCode, total,
                    "The edited .ctl is at " + scratchCtl + " and still carries the bindings.",
                    perField);

            // ---- 6. Verify from the FILE. The helper's `typedef after` is read in memory; only
            //         the saved class settles whether it took.
            var verified = true;
            if (verify)
            {
                var after = await PrivateDataFields.ReadAsync(classPath, timeoutSeconds, ct: ct);
                foreach (var entry in perField.OfType<JsonObject>())
                {
                    var index = entry["fieldIndex"]!.GetValue<int>();
                    var bound = after.BoundTypedefs.Contains(index);
                    entry["boundInFile"] = bound;
                    entry["typedefNameInFile"] = after.TypedefName(index);
                    if (!bound) verified = false;
                }
            }

            if (!keepExportedCtl)
                try { File.Delete(scratchCtl); } catch { /* a by-product, not a deliverable */ }

            var accessors = AccessorCount(classPath);
            return Json.Document(new JsonObject
            {
                ["ok"] = verified,
                ["route"] = OwnerDescriptionTools.LabViewRoute,
                ["fileRouteSkipped"] = skipped,
                ["lvclassPath"] = classPath,
                ["boundFields"] = perField,
                ["accessorsAlreadyPresent"] = accessors,
                ["accessorWarning"] = accessors > 0
                    ? "This class already has accessors, and they were generated BEFORE the " +
                      "binding, so they still carry the bare type. Nothing refreshes them - not a " +
                      "save, not a project open/close. Regenerate them with lvai_create_accessors."
                    : null,
                ["exportedCtl"] = keepExportedCtl ? scratchCtl : null,
                ["steps"] = steps,
                ["elapsedMs"] = total.ElapsedMilliseconds,
                ["note"] = verified
                    ? "Every field was confirmed as a TypeDef in the SAVED class file, not just " +
                      "in the helper's answer."
                    : "At least one field is not a TypeDef in the saved file even though the " +
                      "helper reported no error. That is the measured signature of a source .ctl " +
                      "that is not a typedef - check lvai_describe_ctl on each source.",
            });
        }));

    internal const string BindRouteDescription = """
        Omit it: the FILE route - the private data control rewritten inside the .lvclass with no
        LabVIEW and no project (its data space is left for LabVIEW to derive on load); LabVIEW's
        route where LabVIEW holds the class, a field is styled or not of the typedef's type, or
        `force` binds a non-typedef, and the answer says why (`fileRouteSkipped`). "file": that
        route only, refused where it does not fit. "labview": export, Replace, import, as before
        2026-12-06
        """;

    /// <summary>
    /// <c>NI.LVClass.FlattenedPrivateDataCTL</c> in the class file's text: group 2 is the encoded,
    /// escaped control.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex PrivateDataProperty = new(
        """(<Property Name="NI\.LVClass\.FlattenedPrivateDataCTL" Type="Bin">)([^<]*)(</Property>)""");

    /// <summary>
    /// The FILE route (2026-12-06, docs/lvclass-creation.md §10h): the control unwrapped, each
    /// field bound by <c>pylv-bind-typedef.py</c> as LabVIEW's Replace saves it (holder, TDCC, VICC,
    /// the cluster's and the pane's types), its data space and compiled code dropped - LabVIEW
    /// derives them on load and its next save of the class writes them back - and wrapped again
    /// under the class's own header. NI.Lib.Version stays and the last Geneology entry is rewritten
    /// with the bound types and the new Flag1, as LabVIEW's bind wrote it; where that entry cannot be
    /// read, history and Flag1 are kept (the route before). The class file is the only file written;
    /// it is backed up first, and put back - LabVIEW's route then binds - when the saved fields do not
    /// read bound.
    /// </summary>
    private async Task<(JsonObject? Answer, string? Kind, string? Detail)> BindInFileAsync(
        string classPath, List<Binding> bindings, PrivateDataFields before, int timeoutSeconds, CancellationToken ct)
    {
        if (!BackendRoute.OnPyLabview) return (null, "backend", "the file route is the pylabview backend's");
        if (PyLabview.Locate() is not { } bundle) return (null, "notProvisioned", PyLabview.NotProvisionedMessage());
        if (StatusTools.ScriptsDirectory() is not { } scripts) return (null, "noScriptsDirectory", "the scripts folder is missing");
        if (bindings.FirstOrDefault(b => b.Verdict.Bindable is false) is { } plain)
            return (null, "notTypedef",
                $"'{Path.GetFileName(plain.CtlPath)}' is no typedef; force installs its type with no link, which is LabVIEW's to do");
        var guard = await new OwnerMemoryGuard(connection).CheckAsync(OwnerFile.Read(classPath), timeoutSeconds, ct);
        if (guard.Held) return (null, "ownerInMemory", guard.Reason);

        var (text, style) = LvTextFile.Read(classPath);
        var property = PrivateDataProperty.Matches(text);
        if (property.Count != 1)
            return (null, "noPrivateData", $"the class file carries {property.Count} private data properties");
        var encoded = property[0].Groups[2];
        byte[] control;
        try { control = LvClass.Unwrap(encoded.Value); }
        catch (Exception e) when (e is InvalidDataException or FormatException) { return (null, "privateDataUnreadable", e.Message); }

        var ctlName = Path.GetFileNameWithoutExtension(classPath) + ".ctl";
        var classFile = Path.GetFileName(classPath);

        // LabVIEW's bind REWRITES the class's last Geneology entry (each bound field a TypeDef of its
        // .ctl) and moves the private data TypeDef's Flag1, the type's modification time, in both
        // (§10h, measured 2026-12-06). Where that entry cannot be found or read, the bind falls back
        // to the earlier file route - Flag1 and history kept, verified by loading and accessors -
        // rather than leave a control whose Flag1 the history does not carry.
        var historyMatch = ClassGeneology.Property.Matches(text);
        var versionMatch = ClassGeneology.LibVersion.Matches(text);
        byte[]? history = null;
        string? historyKeptBecause = null;
        if (historyMatch.Count != 1 || versionMatch.Count != 1)
            historyKeptBecause = $"the class file carries {historyMatch.Count} histories and {versionMatch.Count} versions";
        else
        {
            try
            {
                history = LvClass.DecodeProperty(historyMatch[0].Groups[2].Value);
                ClassGeneology.ReplaceLast(history, control, control, classFile, versionMatch[0].Groups[2].Value);
            }
            catch (Exception e) when (e is ClassGeneology.Refused or InvalidDataException or FormatException)
            {
                history = null;
                historyKeptBecause = e is ClassGeneology.Refused r ? $"{r.Kind}: {r.Message}" : e.Message;
            }
        }

        var work = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "bind-class-fields", Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(work);
        try
        {
            var source = Path.Combine(work, ctlName);
            await File.WriteAllBytesAsync(source, control, ct);
            var py = new PyLabviewTools(connection);
            var extract = JsonNode.Parse(await py.ExtractAsync(source, Path.Combine(work, "x"), annotate: false, timeoutSeconds, ct));
            var mainXml = extract?["mainXml"]?.GetValue<string>();
            if (mainXml is null || !File.Exists(mainXml))
                return (null, "extractFailed", "pylabview could not read the private data control");
            var spec = new JsonObject
            {
                // LabVIEW's links count from the class as a folder: Pump.lvclass\Pump.ctl -> ..\..\Gain.ctl
                ["viPath"] = Path.Combine(classPath, ctlName),
                ["mode"] = "classFields",
                ["restamp"] = history is not null,
                ["pairs"] = new JsonArray([.. bindings.Select(b => (JsonNode)new JsonObject
                {
                    ["field"] = b.Field,
                    ["ctlPath"] = b.CtlPath,
                })]),
            };
            var specFile = Path.Combine(work, "spec.json");
            await File.WriteAllTextAsync(specFile, spec.ToJsonString(), ct);
            var run = await BulkTools.RunScriptAsync(bundle, scripts, "pylv-bind-typedef.py",
                [mainXml, specFile], "bindClassFields", timeoutSeconds, ct);
            if (run["exitCode"]?.GetValue<int>() is not 0)
            {
                var (_, kind, detail) = TypedefTools.BindRefusal(run["stderr"]?.GetValue<string>());
                return (null, kind, detail);
            }
            var rebuilt = Path.Combine(work, "rebuilt.ctl");
            var rebuild = JsonNode.Parse(await py.RebuildAsync(mainXml, rebuilt, timeoutSeconds, ct));
            if (rebuild?["ok"]?.GetValue<bool>() != true || !File.Exists(rebuilt))
                return (null, "rebuildFailed", "pylabview could not rebuild the private data control");
            JsonNode? script = null;
            try { script = JsonNode.Parse(run["stdout"]?.GetValue<string>()?.Trim() ?? ""); }
            catch (JsonException) { }

            var rebuiltBytes = await File.ReadAllBytesAsync(rebuilt, ct);
            var wrapped = LvClass.Rewrap(encoded.Value, rebuiltBytes);
            string? historyText = null;
            if (history is not null)
            {
                try
                {
                    historyText = LvClass.EncodeProperty(ClassGeneology.ReplaceLast(
                        history, control, rebuiltBytes, classFile, versionMatch[0].Groups[2].Value));
                }
                catch (ClassGeneology.Refused r) { return (null, "geneology", $"{r.Kind}: {r.Message}"); }
            }
            // both edits by position, the later one first
            var edits = new List<(int At, int Length, string With)> { (encoded.Index, encoded.Length, wrapped) };
            if (historyText is not null)
                edits.Add((historyMatch[0].Groups[2].Index, historyMatch[0].Groups[2].Length, historyText));
            var edited = text;
            foreach (var (at, length, with) in edits.OrderByDescending(e => e.At))
                edited = edited[..at] + with + edited[(at + length)..];
            try { XDocument.Parse(edited); }
            catch (System.Xml.XmlException e) { return (null, "classEditFailed", e.Message); }

            var backupFolder = InPlaceEditTools.BackupFolder();
            if (InPlaceEditTools.Backup(classPath, backupFolder) is not { } backup)
                return (null, "backupFailed", "the class file could not be backed up, so it was not written");
            await LvTextFile.WriteAsync(classPath, edited, style, ct);

            // ---- verify from the FILE: every asked field a TypeDef of its .ctl, the rest as before
            var after = await PrivateDataFields.ReadAsync(classPath, timeoutSeconds, ct: ct);
            var verified = after.Unavailable is null && after.Labels.SequenceEqual(before.Labels);
            var perField = new JsonArray();
            foreach (var b in bindings)
            {
                var bound = after.BoundTypedefs.Contains(b.Index) &&
                            string.Equals(after.TypedefName(b.Index), Path.GetFileName(b.CtlPath),
                                          StringComparison.OrdinalIgnoreCase);
                verified &= bound;
                perField.Add(new JsonObject
                {
                    ["field"] = b.Field,
                    ["fieldIndex"] = b.Index,
                    ["ctlPath"] = b.CtlPath,
                    ["typedefBefore"] = before.TypedefName(b.Index),
                    ["typedefAfter"] = after.TypedefName(b.Index),
                    ["boundInFile"] = bound,
                });
            }
            for (var i = 0; i < before.Labels.Count && verified; i++)
                if (bindings.All(b => b.Index != i) && before.TypedefName(i) != after.TypedefName(i))
                    verified = false;
            if (!verified)
            {
                // put back as it was, and let LabVIEW's route do the bind (or refuse under route "file")
                File.Copy(backup, classPath, overwrite: true);
                return (null, "verifyFailed",
                    "the written class did not read back with every asked field bound and the rest as " +
                    $"before, so it was put back from {backup}");
            }

            var accessors = AccessorCount(classPath);
            return (new JsonObject
            {
                ["ok"] = verified,
                ["route"] = "file",
                ["lvclassPath"] = classPath,
                ["boundFields"] = perField,
                ["dataSpaceDropped"] = script?["dataSpaceDropped"]?.DeepClone(),
                ["flag1"] = script?["flag1"]?.DeepClone(),
                ["historyEntryRewritten"] = historyText is not null,
                ["historyKeptBecause"] = historyKeptBecause,
                ["accessorsAlreadyPresent"] = accessors,
                ["accessorWarning"] = accessors > 0
                    ? "This class already has accessors, and they were generated BEFORE the " +
                      "binding, so they still carry the bare type. Nothing refreshes them - not a " +
                      "save, not a project open/close. Regenerate them with lvai_create_accessors."
                    : null,
                ["backupFolder"] = backupFolder,
                ["note"] = verified
                    ? "Written into the .lvclass with no LabVIEW and no project: each field is a TypeDef " +
                      "of its .ctl in the SAVED file. The private data control's data space was left out " +
                      "for LabVIEW to derive on load; its next save of the class writes it back."
                    : "The saved class did not read back as asked, so the class file was put back as it " +
                      "was (backupFolder).",
            }, null, null);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch { /* scratch */ }
        }
    }

    // ------------------------------------------------------------------ running the helpers

    private async Task<string> RunHelperAsync(string helperVi, JsonObject inputs,
                                              int timeoutSeconds, CancellationToken ct) =>
        await new RunTools(connection).RunViAndReadValuesAsync(
            helperVi, inputs.ToJsonString(), includeRawXml: false, helperViPath: null,
            helperAixmlPath: null, regenerateHelper: false, timeoutSeconds, ct: ct);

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
        var match = System.Text.RegularExpressions.Regex.Match(
            xml, "<Name>code</Name>\\s*<Val>(-?\\d+)</Val>");
        return match.Success && int.TryParse(match.Groups[1].Value, out var code) ? code : null;
    }

    /// <summary>The error code of a helper stage, or null when the stage reported none.</summary>
    private static int? StageFailed(string answer, string stage)
    {
        var code = StageCode(Values(answer), stage);
        return code is 0 or null ? null : code;
    }

    private static JsonObject Step(string name, string answer) =>
        new() { ["step"] = name, ["answer"] = Read(answer) };

    private static string Stop(JsonArray steps, string step, int code, Stopwatch total,
                               string note, JsonArray? perField = null) =>
        Json.Document(new JsonObject
        {
            ["ok"] = false,
            ["failedAtStep"] = step,
            ["errorCode"] = code,
            ["boundFields"] = perField,
            ["steps"] = steps,
            ["elapsedMs"] = total.ElapsedMilliseconds,
            ["note"] = note,
        });

    /// <summary>How many `Read <field>.vi` / `Write <field>.vi` pairs sit beside the class.</summary>
    private static int AccessorCount(string classPath)
    {
        var folder = Path.GetDirectoryName(classPath);
        if (folder is null || !Directory.Exists(folder)) return 0;
        return Directory.GetFiles(folder, "Read *.vi").Length;
    }

    // ------------------------------------------------------------------ vetting a source

    private sealed record Verdict(bool? Bindable, string? WhyNot, int Kind, string? KindName,
                                  string? WrappedType);

    /// <summary>
    /// <see cref="CtlTools"/>'s verdict for one source, reused rather than re-derived - the whole
    /// point of the check is that it is the same rule the describe tool applies.
    /// </summary>
    private static async Task<Verdict> CtlVerdictAsync(string ctlPath, int timeoutSeconds,
                                                       CancellationToken ct)
    {
        var answer = await new CtlTools().DescribeCtlAsync(ctlPath, keepBundle: false,
                                                           timeoutSeconds, ct: ct);
        if (Read(answer) is not JsonObject obj || obj["ok"]?.GetValue<bool>() is not true)
            // A source that cannot be read is not a source that is known to be wrong. Say so by
            // leaving the verdict open rather than refusing on a failure of the check itself.
            return new Verdict(null, null, -1, null, null);

        return new Verdict(
            obj["bindable"]?.GetValue<bool>(),
            obj["whyNotBindable"]?.GetValue<string>(),
            obj["controlVIType"]?.GetValue<int>() ?? -1,
            obj["controlVITypeName"]?.GetValue<string>(),
            obj["wrappedType"]?.GetValue<string>());
    }

    // ------------------------------------------------------------------ the class's own fields

    /// <summary>
    /// The private data control's field labels and which of them already carry a typedef, read off
    /// the `.lvclass` with pylabview and no LabVIEW at all.
    ///
    /// A CLASS PRIVATE DATA CONTROL IS NOT A FILE. It lives inside the `.lvclass` as the escaped,
    /// encoded property <c>NI.LVClass.FlattenedPrivateDataCTL</c>, so it has to be unwrapped to a
    /// scratch `.ctl` before anything can read it.
    /// </summary>
    /// <summary>One private data field as the saved class file describes it.</summary>
    internal sealed record FieldType(string Label, string? Type, string? Detail);

    internal sealed record PrivateDataFields(List<string> Labels, HashSet<int> BoundTypedefs,
                                             List<string?> TypedefNames, string? Unavailable,
                                             List<FieldType>? Types = null,
                                             List<JsonNode?>? Defaults = null,
                                             string? DefaultsNote = null)
    {
        public string? TypedefName(int index) =>
            index >= 0 && index < TypedefNames.Count ? TypedefNames[index] : null;

        public static async Task<PrivateDataFields> ReadAsync(string classPath, int timeoutSeconds,
                                                             CancellationToken ct)
        {
            var bundle = PyLabview.Locate();
            if (bundle is null)
                return new PrivateDataFields([], [], [], PyLabview.NotProvisionedMessage());

            var root = XDocument.Load(classPath).Root;
            var blob = root?.Elements("Property")
                .FirstOrDefault(p => (string?)p.Attribute("Name") == "NI.LVClass.FlattenedPrivateDataCTL")
                ?.Value;
            if (blob is null)
                return new PrivateDataFields([], [], [],
                    "This file has no NI.LVClass.FlattenedPrivateDataCTL property. An INTERFACE " +
                    "has no private data control at all, and has nothing to bind.");

            var scratch = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "pdc",
                                       Path.GetRandomFileName());
            Directory.CreateDirectory(scratch);
            try
            {
                var ctl = Path.Combine(scratch, "pdc.ctl");
                await File.WriteAllBytesAsync(ctl, LvClass.Unwrap(blob), ct);

                var xml = Path.Combine(scratch, "pdc.xml");
                var run = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy,
                    ["-x", "-i", ctl, "-m", xml], Rpc.ClampToolWait(timeoutSeconds), ct);
                if (run.ExitCode != 0 || !File.Exists(xml))
                    return new PrivateDataFields([], [], [],
                        $"pylabview exited {run.ExitCode} reading the unwrapped private data " +
                        "control.");

                // THE DEFAULTS: the one front-panel object's DefaultData is the whole private
                // data cluster, flattened - see FlatDefaults for the measurement.
                byte[]? defaults = null;
                var heap = Path.Combine(scratch, "pdc_FPHb.xml");
                if (File.Exists(heap) &&
                    XDocument.Load(heap).Descendants("DefaultData").FirstOrDefault()?.Value is { } text)
                    defaults = FlatDefaults.Bytes(text);

                return Parse(XDocument.Load(xml).Root!,
                             Path.GetFileNameWithoutExtension(classPath) + ".ctl", defaults);
            }
            finally
            {
                try { Directory.Delete(scratch, recursive: true); } catch { /* best effort */ }
            }
        }

        /// <summary>The label LabVIEW gives the cluster holding a class's fields.</summary>
        internal const string FieldClusterLabel = "Cluster of class private data";

        /// <summary>
        /// The class's fields, in field order. A bound field resolves to a
        /// <c>&lt;TypeDesc Type="TypeDef"&gt;</c> whose <c>Label</c> children name the owning
        /// library and the `.ctl`.
        ///
        /// THIS USED TO START AT <c>VCTP/TopLevel</c> INDEX 1 AND STOP THERE, WHICH IS ONE LEVEL
        /// TOO HIGH. Measured 2026-09-03 on the first real use of this tool, against a class made
        /// by <c>lvai_create_class</c>: index 1 resolves to a <c>Type="TypeDef"</c> WRAPPER whose
        /// single inline child is the cluster labelled <c>Cluster of class private data</c>, and
        /// the five fields sit inside THAT. So every binding was refused with <c>'Task Reference'
        /// is not a field of this class's private data</c> and a field list of exactly one entry -
        /// the wrapper's own label - which reads like a name-matching problem and is not one. It
        /// cost that run 153 s for 3.3 s of LabVIEW, hand-driving the very helpers this tool wraps.
        ///
        /// THE DESCENT IS THROUGH <c>TypeDef</c> ONLY, and that is the whole subtlety. Descending
        /// "while there is a single child that is a Cluster" would look equivalent and would break
        /// a class whose ONE field happens to be a cluster - an error cluster, say - by reporting
        /// that cluster's three members as the class's fields. A <c>TypeDef</c> wrapper is what
        /// makes this a class private data control (<c>Control VI Type</c> = 3), it is
        /// language-independent, and an ordinary exported `.ctl` does not have one: there index 1
        /// IS the field cluster, which is why <see cref="CtlTools"/> read the same bytes correctly
        /// and this did not.
        /// </summary>
        internal static PrivateDataFields Parse(XElement rsrc, string? ownCtlName = null,
                                                byte[]? defaultData = null)
        {
            var vctp = rsrc.Element("VCTP")?.Element("Section");
            if (vctp is null) return new PrivateDataFields([], [], [], "No VCTP in the control.");

            var flat = vctp.Elements("TypeDesc").ToList();
            var cluster = LocateFieldCluster(flat, vctp, ownCtlName);
            if (cluster is null)
                return new PrivateDataFields([], [], [], "The private data cluster was not found.");

            var labels = new List<string>();
            var bound = new HashSet<int>();
            var names = new List<string?>();
            var types = new List<FieldType>();
            var position = 0;
            foreach (var child in cluster.Elements("TypeDesc"))
            {
                var resolved = Resolve(flat, child);
                labels.Add(FieldLabel(resolved, child) ?? $"field {position}");

                if ((string?)resolved.Attribute("Type") == "TypeDef")
                {
                    bound.Add(position);
                    names.Add(TypedefName(resolved));
                }
                else names.Add(null);

                types.Add(new FieldType(labels[position], (string?)resolved.Attribute("Type"),
                                        Distinguishing(resolved, flat)));
                position++;
            }

            var (defaults, defaultsNote) = ReadDefaults(cluster, flat, defaultData);
            return new PrivateDataFields(labels, bound, names, null, types, defaults, defaultsNote);
        }

        /// <summary>
        /// Each field's default, in field order, decoded from the flattened private data. The walk
        /// stops at the first type whose flat length is not settled; the fields after it are null,
        /// and the note names where and why.
        /// </summary>
        internal static (List<JsonNode?>? Defaults, string? Note) ReadDefaults(
            XElement cluster, List<XElement> flat, byte[]? data)
        {
            if (data is null) return (null, "No DefaultData was found in the private data control.");
            var values = new List<JsonNode?>();
            var pos = 0;
            string? note = null;
            foreach (var child in cluster.Elements("TypeDesc"))
            {
                if (note is not null) { values.Add(null); continue; }
                var resolved = Resolve(flat, child);
                try
                {
                    values.Add(FlatDefaults.Read(resolved, flat, data, ref pos, Resolve, FieldLabel));
                }
                catch (FlatDefaults.NotDecodable stop)
                {
                    values.Add(null);
                    note = $"Defaults decoded up to field {values.Count}: its {stop.Type} is not " +
                           "decoded, so it and every field after it are reported as null rather " +
                           "than guessed.";
                }
            }
            return (values, note ?? (pos == data.Length ? null
                : $"Decoded {pos} of {data.Length} default bytes - the layout was not fully " +
                  "accounted for, so read the defaults with care."));
        }

        /// <summary>
        /// The attributes that say WHICH refnum or tag a descriptor is - <c>Type="Refnum"</c> alone
        /// does not distinguish a DAQmx task handle from a queue, and that distinction is the whole
        /// answer when someone asks what a field carries.
        /// </summary>
        internal static string? Distinguishing(XElement descriptor, List<XElement>? flat = null, int depth = 0)
        {
            var parts = new[] { "RefType", "Ident", "TypeName", "TagType" }
                .Select(a => (Name: a, Value: (string?)descriptor.Attribute(a)))
                .Where(p => p.Value is { Length: > 0 })
                .Select(p => $"{p.Name}={p.Value}")
                .ToList();
            // A CLASS OBJECT names its class in <Item Text="..."/> (library first, class last), and
            // an ARRAY names nothing itself: its ELEMENT is described. An array of Counter objects
            // read `type: Array, detail: null` until 2026-11-30 (the week test's Counter Bank).
            if ((string?)descriptor.Attribute("RefType") == "UDClassInst"
                && descriptor.Elements("Item").Select(i => (string?)i.Attribute("Text"))
                       .Where(t => t is { Length: > 0 }).ToList() is { Count: > 0 } names)
                parts.Add("class=" + string.Join(":", names));
            if ((string?)descriptor.Attribute("Type") == "Array" && depth < 4
                && descriptor.Element("TypeDesc") is { } child)
            {
                var element = flat is null ? child : Resolve(flat, child);
                var inner = Distinguishing(element, flat, depth + 1);
                parts.Add("element=" + (string?)element.Attribute("Type") + (inner is null ? "" : " " + inner));
            }
            return parts.Count == 0 ? null : string.Join(" ", parts);
        }

        /// <summary>
        /// The `.ctl` a bound field points at - the LAST <c>Label</c>, because the first names the
        /// owning library and the last the control.
        ///
        /// READ THE <c>Text</c> ATTRIBUTE, NOT THE ELEMENT TEXT. pylabview writes
        /// <c>&lt;Label Text="XNodeErrorCluster.ctl" /&gt;</c> - an empty element - so <c>.Value</c>
        /// is the empty string, always. Measured 2026-09-03: <c>lvai_describe_class</c> reported
        /// `isTypedef: true` with `typedef: ""` for a bind that was complete in the file, and
        /// `lvai_bind_class_fields`' own verify emptied `typedefNameInFile` the same way - so a
        /// SUCCESSFUL bind reported a name of nothing.
        ///
        /// TWO READERS IN THIS FILE DISAGREED, and the wrong one was the shipped path:
        /// <see cref="LocateFieldCluster"/> had always read the attribute correctly. The unit tests
        /// missed it because they asserted the FLAG (`BoundTypedefs` contains the index) and never
        /// the NAME - the fixture was right and the assertion was incomplete, which is a different
        /// failure from the fixture problems that broke this parser three times before.
        /// </summary>
        private static string? TypedefName(XElement resolved)
        {
            var last = resolved.Elements("Label").LastOrDefault();
            if (last is null) return (string?)resolved.Attribute("Label");

            return (string?)last.Attribute("Text")
                   ?? (last.Value is { Length: > 0 } text ? text : null)
                   ?? (string?)resolved.Attribute("Label");
        }

        /// <summary>
        /// A field's own name, which for a BOUND field is not where it is for a plain one.
        ///
        /// Measured 2026-09-03 on a class whose `Error Cluster` field had just been bound to
        /// `XNodeErrorCluster.ctl`: the field resolves to a <c>TypeDef</c> carrying NO <c>Label</c>
        /// attribute at all, and the name sits on that typedef's INNER descriptor.
        ///
        /// <code>
        /// [0] -> Refnum      Label="Task Reference"                        &lt;- plain field
        /// [1] -> TypeDef     Label=null,  inner Cluster Label="Error Cluster"  &lt;- bound field
        /// </code>
        ///
        /// Without the third lookup the field came back as `field 1`, which is worse than it
        /// sounds: the name is what `lvai_bind_class_fields` matches a caller's request against, so
        /// a bound field would become unaddressable by name the moment it was bound.
        /// </summary>
        private static string? FieldLabel(XElement resolved, XElement child) =>
            (string?)resolved.Attribute("Label")
            ?? (string?)child.Attribute("Label")
            ?? (string?)resolved.Elements("TypeDesc").FirstOrDefault()?.Attribute("Label");

        /// <summary>The label LabVIEW puts on the cluster holding a class's fields.</summary>
        private const string PrivateDataClusterLabel = "Cluster of class private data";

        /// <summary>
        /// Find the cluster whose children are the class's fields.
        ///
        /// THIS USED TO BE <c>VCTP/TopLevel</c> INDEX 1, AND THAT WAS CORRECT ONLY UNTIL THE TOOL
        /// WORKED. Measured 2026-09-03 on the first class where a typedef bind actually SUCCEEDED:
        /// binding re-emits the type pool, and index 1 then resolves to the newly bound typedef -
        /// here `XNodeErrorCluster.ctl` - while the class's own cluster has moved to index 2.
        ///
        /// <code>
        /// TopLevel[1] -> flat 3  = TypeDef ['NI_XNodeSupport.lvlib','XNodeErrorCluster.ctl'], 3 children
        /// TopLevel[2] -> flat 9  = TypeDef ['AnalogInput.lvclass','AnalogInput.ctl'],          5 children
        /// </code>
        ///
        /// So `lvai_bind_class_fields` reported `boundInFile: false` for a field that HAD bound, and
        /// `lvai_describe_class` reported the class as having three fields called `status`, `code`
        /// and `source`. Both were reading the bound typedef instead of the class. A positional
        /// index was never the right anchor; it merely agreed with the right answer while every
        /// bind was failing.
        ///
        /// THE ANCHORS, in order, and the first is language-independent:
        /// <list type="number">
        /// <item>the flat <c>TypeDef</c> whose <c>Label</c> children name the class's OWN
        /// <c>.ctl</c> - `AnalogInput.ctl` for `AnalogInput.lvclass`. Exact, and unaffected by how
        /// many other typedefs the pool carries.</item>
        /// <item>a cluster labelled <c>Cluster of class private data</c>, which both the bound and
        /// the unbound shape carry. English-only, hence second.</item>
        /// <item><c>TopLevel</c> index 1 with the TypeDef descent - the old behaviour, still right
        /// for an EXPORTED `.ctl`, which has no wrapper and no class labels at all.</item>
        /// </list>
        /// </summary>
        private static XElement? LocateFieldCluster(List<XElement> flat, XElement vctp,
                                                    string? ownCtlName)
        {
            if (ownCtlName is { Length: > 0 })
                foreach (var descriptor in flat)
                {
                    if ((string?)descriptor.Attribute("Type") != "TypeDef") continue;
                    var names = descriptor.Elements("Label").Select(l => (string?)l.Attribute("Text"));
                    if (names.Any(n => string.Equals(n, ownCtlName, StringComparison.OrdinalIgnoreCase)))
                        return FieldCluster(flat, descriptor);
                }

            foreach (var descriptor in flat)
            {
                var located = FieldCluster(flat, descriptor);
                if (string.Equals((string?)located.Attribute("Label"), PrivateDataClusterLabel,
                                  StringComparison.Ordinal))
                    return located;
            }

            var top = vctp.Element("TopLevel")?.Elements("TypeDesc")
                .FirstOrDefault(e => (string?)e.Attribute("Index") == "1");
            if (top is null || !int.TryParse((string?)top.Attribute("FlatTypeID"), out var id)
                || id < 0 || id >= flat.Count)
                return null;

            return FieldCluster(flat, flat[id]);
        }

        /// <summary>
        /// Step through <c>TypeDef</c> wrappers to the cluster whose children are the fields.
        /// See <see cref="Parse"/> for why the descent is through that type and nothing else.
        /// </summary>
        internal static XElement FieldCluster(List<XElement> flat, XElement descriptor)
        {
            // A depth bound rather than an open loop: a malformed VCTP that referred to itself
            // would otherwise spin, and no real control nests more than a level or two.
            for (var depth = 0; depth < 4; depth++)
            {
                if ((string?)descriptor.Attribute("Type") != "TypeDef") return descriptor;

                var children = descriptor.Elements("TypeDesc").ToList();
                if (children.Count != 1) return descriptor;
                descriptor = Resolve(flat, children[0]);
            }
            return descriptor;
        }

        /// <summary>
        /// A child descriptor as its real type: an entry carrying <c>TypeID</c> is a REFERENCE into
        /// the flat list, and one without it is inline and already the type.
        /// </summary>
        internal static XElement Resolve(List<XElement> flat, XElement child) =>
            int.TryParse((string?)child.Attribute("TypeID"), out var id)
            && id >= 0 && id < flat.Count ? flat[id] : child;
    }

    // ------------------------------------------------------------------ the request

    internal sealed record BindingRequest(string? Field, int? FieldIndex, string CtlPath)
    {
        public static List<BindingRequest> ParseAll(string json)
        {
            JsonNode? parsed;
            try { parsed = JsonNode.Parse(json); }
            catch (JsonException ex)
            {
                throw new ArgumentException(
                    $"bindingsJson is not JSON: {ex.Message}. It is a JSON ARRAY, e.g. " +
                    "[{\"field\":\"Task Reference\",\"ctlPath\":\"C:\\\\ctl\\\\Task.ctl\"}].");
            }

            if (parsed is not JsonArray array)
                throw new ArgumentException("bindingsJson must be a JSON array of objects.");

            var all = new List<BindingRequest>();
            foreach (var element in array)
            {
                if (element is not JsonObject o)
                    throw new ArgumentException("Every entry in bindingsJson must be an object.");

                var ctl = o["ctlPath"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(ctl))
                    throw new ArgumentException("Every binding needs a \"ctlPath\".");

                var field = o["field"]?.GetValue<string>();
                int? index = o["fieldIndex"] is { } n && n.GetValueKind() is JsonValueKind.Number
                    ? n.GetValue<int>() : null;
                if (string.IsNullOrWhiteSpace(field) && index is null)
                    throw new ArgumentException(
                        "Every binding needs either \"field\" (the field's name) or " +
                        "\"fieldIndex\" (its position in the private data cluster).");

                all.Add(new BindingRequest(field, index, ctl));
            }

            if (all.Select(b => b.Field ?? b.FieldIndex?.ToString()).Distinct().Count() != all.Count)
                throw new ArgumentException(
                    "Two bindings name the same field. Each field is bound at most once per call.");

            return all;
        }
    }

    private sealed record Binding(int Index, string Field, string CtlPath, Verdict Verdict);
}
