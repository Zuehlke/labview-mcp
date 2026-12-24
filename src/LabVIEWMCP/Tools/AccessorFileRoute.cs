using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;

namespace LabVIEWMcp.Tools;

/// <summary>
/// A class's accessors written with no LabVIEW and no project: each VI composed as the class member
/// NI's "VI for Data Member Access" wizard writes, and listed in the <c>.lvclass</c> with the item
/// properties the wizard's save gives it (docs/lvclass-creation.md §11).
///
/// THE TEMPLATE IS THE WIZARD'S OWN, read back from accessors LabVIEW 2026 made on 2026-12-24:
/// pane 4815 with the class in 11 and 3, the value in 10 (Write, required) or 2 (Read), the error
/// clusters in 8 and 0; a case on the error whose No Error frame holds the Bundle or Unbundle By
/// Name and whose Error frame passes class and error through; a static one reentrant, a dynamic
/// one not; without error terminals the node alone.
///
/// ALL OR NOTHING: every VI is a new file, and if one cannot be composed the ones already written
/// are removed again and LabVIEW's wizard gets the whole call - it would name-mangle around ours.
/// </summary>
internal static class AccessorFileRoute
{
    /// <summary>One private data field as scripts/pylv-class-fields.py reads it.</summary>
    internal sealed record Field(string Name, string NameAttribute, string Escaped, string Type, string? Value,
                                 string? Ctl, string? TypedefMissing, IReadOnlyList<string> Classes, bool NestedTypedef);

    internal sealed record Request(
        string ClassPath, bool Dynamic, bool Read, bool Write, bool ErrorTerminals, bool AsProperties,
        string Folder, int FromField, string? ProjectPath, bool SetIcons);

    internal const string FieldsScript = "pylv-class-fields.py";

    /// <summary>The connector pane pattern of every class member (docs/connector-pane-repair.md).</summary>
    private const int MemberPane = 4815;

    /// <summary>How many accessors are composed at once.</summary>
    private const int Parallelism = 4;

    /// <summary>The flags LabVIEW gives a static class member, and the two state words its save wrote.</summary>
    private const int StaticFlags = 0x1000000, DynamicState = 1116209664, StaticState = 1116209152;

    /// <summary>`NI.ClassItem.InvokeUsage` as the wizard writes it - what a Property Node reads the
    /// accessor's kind from: without error terminals 0 static and 1 dynamic, else 2/3 static and 4/5 dynamic.</summary>
    internal static int InvokeUsage(bool dynamic, bool read, bool errorTerminals) =>
        !errorTerminals ? (dynamic ? 1 : 0) : (dynamic ? 4 : 2) + (read ? 0 : 1);

    /// <summary>
    /// The accessors written, or (null, kind, detail) when the call is LabVIEW's. A
    /// <see cref="Json.Error"/> document in Answer is a refusal both routes share.
    /// </summary>
    internal static async Task<(string? Answer, string? Kind, string? Detail)> CreateAsync(
        Request request, int timeoutSeconds, CancellationToken ct)
    {
        var classPath = request.ClassPath;
        if (PyLabview.Locate() is not { } bundle) return (null, "notProvisioned", PyLabview.NotProvisionedMessage());
        if (StatusTools.ScriptsDirectory() is not { } scripts) return (null, "noScriptsDirectory", "the scripts folder is missing");
        var guard = await new OwnerMemoryGuard().CheckAsync(OwnerFile.Read(classPath), timeoutSeconds, ct);
        if (guard.Held) return (null, "ownerInMemory", guard.Reason);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var (fields, unread) = await FieldsAsync(bundle, scripts, classPath, timeoutSeconds, ct);
        if (fields is null) return (null, "privateDataUnread", unread);

        var info = LvClass.Read(classPath);
        var membersBefore = info.Members.Count;
        var listed = info.Members.Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folder = Path.GetDirectoryName(Path.GetFullPath(classPath))!;
        var wanted = new List<(int Index, Field Field, bool Read, string Vi)>();
        var already = new List<string>();
        for (var i = Math.Max(0, request.FromField); i < fields.Count; i++)
            foreach (var read in new[] { true, false })
            {
                if (read ? !request.Read : !request.Write) continue;
                var name = $"{(read ? "Read" : "Write")} {fields[i].Name}.vi";
                if (listed.Contains(name)) { already.Add(name); continue; }
                if (Unfit(fields[i]) is { } unfit) return (null, unfit.Kind, unfit.Detail);
                wanted.Add((i, fields[i], read, Path.Combine(folder, name)));
            }
        if (wanted.GroupBy(w => w.Vi, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
            return (null, "fieldName", $"two fields would both get '{Path.GetFileName(twice.Key)}'");
        // NOT the wizard's either: it writes "Read X 2.vi" beside the file, and the class then lists that
        var inTheWay = wanted.Where(w => File.Exists(w.Vi)).Select(w => w.Vi).ToList();
        if (inTheWay.Count > 0)
            return (Json.Error("accessorFileExists",
                $"{inTheWay.Count} accessor file(s) are on disk already but not listed in " +
                $"{Path.GetFileName(classPath)}. Nothing was written. They may be left over from a run that " +
                "stopped, or be VIs of your own: list them with lvai_add_to_class, or move them away, and call again.",
                new { files = inTheWay }), null, null);

        var chain = OwnerMembershipFileRoute.OwnerChain(classPath);
        var work = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "accessors", Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(work);
        var written = false;
        try
        {
            var memory = await new StaleInMemoryGuard().ReadingAsync(Math.Min(timeoutSeconds, 60), ct);
            if (wanted.FirstOrDefault(w => memory.Held.ContainsKey(w.Vi)) is { Vi: { } held })
                return (null, "viInMemory", $"LabVIEW still holds a VI '{held}' in memory");

            // ---- 1. every VI composed, laid out and given its icon, at its own place
            var problems = new System.Collections.Concurrent.ConcurrentQueue<(string Kind, string Detail)>();
            var polish = new JsonObject[wanted.Count];
            await Parallel.ForEachAsync(Enumerable.Range(0, wanted.Count),
                new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = ct },
                async (n, token) =>
                {
                    if (!problems.IsEmpty) return;
                    var (index, field, read, vi) = wanted[n];
                    var own = Path.Combine(work, n.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    Directory.CreateDirectory(own);
                    var (step, kind, detail) = await ComposeOneAsync(request, chain, field, read, vi, own, memory, timeoutSeconds, token);
                    if (step is null) problems.Enqueue((kind!, detail!));
                    else polish[n] = step;
                });
            if (problems.TryPeek(out var first)) return (null, first.Kind, first.Detail);

            // ---- 2. the class file, in one write
            OwnerXmlEdit.Text loaded;
            string text;
            try
            {
                loaded = OwnerXmlEdit.Load(classPath);
                text = OwnerXmlEdit.AddAccessors(loaded.Content, [.. wanted.Select(w => new OwnerXmlEdit.Accessor(
                        Path.GetFileName(w.Vi), ClassMemberListing.Url(classPath, w.Vi), w.Field.Name,
                        request.Dynamic ? 0 : StaticFlags,
                        InvokeUsage(request.Dynamic, w.Read, request.ErrorTerminals),
                        request.Dynamic ? DynamicState : StaticState))],
                    request.Folder, request.AsProperties);
                System.Xml.Linq.XDocument.Parse(text);
            }
            catch (Exception e) when (e is IOException or FormatException or System.Xml.XmlException)
            {
                return (null, "ownerEditFailed", e.Message);
            }
            string? backup = null;
            if (wanted.Count > 0)
            {
                if ((backup = InPlaceEditTools.Backup(classPath, InPlaceEditTools.BackupFolder())) is null)
                    return (null, "backupFailed", "the class file could not be backed up, so it was not written");
                await OwnerXmlEdit.WriteAsync(classPath, loaded with { Content = text }, ct);
            }

            // ---- 3. read back: listed, claimed by the VI, source-only, nothing lost
            var wrong = Verify(classPath, info, chain, [.. wanted.Select(w => w.Vi)]);
            if (wrong.Count > 0)
            {
                if (backup is not null) File.Copy(backup, classPath, overwrite: true);
                return (null, "verifyFailed", string.Join("; ", wrong) + " - everything was put back");
            }
            written = true;

            var created = new JsonArray([.. wanted.GroupBy(w => w.Index).Select(g =>
            {
                var row = new JsonObject { ["fieldIndex"] = g.Key, ["field"] = g.First().Field.Name };
                foreach (var w in g)
                {
                    row[w.Read ? "readVi" : "writeVi"] = Path.GetFileName(w.Vi);
                    row[w.Read ? "readPath" : "writePath"] = w.Vi;
                }
                return (JsonNode)row;
            })]);
            var notLaidOut = polish.Where(p => p["laidOut"]?.GetValue<bool>() != true).ToList();
            return (Json.Document(new JsonObject
            {
                ["ok"] = true,
                ["route"] = OwnerDescriptionTools.FileRoute,
                ["classPath"] = Path.GetFullPath(classPath),
                ["fieldCount"] = fields.Count,
                ["accessorsCreated"] = created.Count,
                ["accessorVisCreated"] = wanted.Count,
                ["created"] = created,
                ["alreadyListed"] = already.Count == 0 ? null : OwnerMembershipFileRoute.Names(already),
                ["membersBefore"] = membersBefore,
                ["membersAfter"] = LvClass.Read(classPath).Members.Count,
                ["moreToDo"] = false,
                ["nextFromField"] = fields.Count,
                ["iconsSet"] = polish.Count(p => p["icon"]?.GetValue<bool>() == true),
                ["accessorsSourceOnly"] = wanted.Count == 0 ? null : true,
                ["notLaidOut"] = notLaidOut.Count == 0 ? null : new JsonArray([.. notLaidOut.Select(p => p.DeepClone())]),
                ["savedAs"] = SaveVersions.Of(classPath),
                ["backupPath"] = backup,
                ["memoryCheck"] = guard.Check,
                ["totalElapsedMs"] = watch.ElapsedMilliseconds,
                ["note"] = wanted.Count == 0
                    ? "Every accessor asked for is listed in the class already; nothing was written."
                    : "Written in the files with no LabVIEW and no project, as LabVIEW's accessor wizard writes them. " +
                      "Executability was not read: lvai_exec_state once the class is complete.",
            }), null, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return (null, "fileRouteFailed", e.Message);
        }
        finally
        {
            // ours alone: none of them was there before this call (inTheWay above)
            if (!written)
                foreach (var w in wanted)
                    try { File.Delete(w.Vi); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            try { Directory.Delete(work, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>One accessor composed, laid out, its panel arranged; null with why when it could not be composed.</summary>
    private static async Task<(JsonObject? Step, string? Kind, string? Detail)> ComposeOneAsync(
        Request request, IReadOnlyList<string> chain, Field field, bool read, string vi, string work,
        StaleInMemoryGuard.Reading memory, int timeoutSeconds, CancellationToken ct)
    {
        var aixml = Path.Combine(work, "accessor.xml");
        await File.WriteAllTextAsync(aixml,
            AixmlShorthand.Expand(Aixml(chain, field, read, request.Dynamic, request.ErrorTerminals)).Xml, new UTF8Encoding(false), ct);
        // AsyncLocal: set in this branch of the flow alone
        AixmlComposer.DefaultPane.Value = MemberPane;
        AixmlComposer.TargetProject.Value = request.ProjectPath ?? AixmlComposer.TargetProject.Value;
        if (request.SetIcons && DefaultIcon.RenderForComposer(vi, null, DefaultIcon.Kind.ClassMember, request.ClassPath, work) is { } icon)
            AixmlComposer.Icon.Value = (vi, icon.Png);
        AixmlComposer.ExtraSearch.Value = ClassFolders(field, request);
        var composed = await AixmlComposer.ComposeAsync(BackendRoute.Setup(), aixml, vi,
            [Path.GetDirectoryName(vi)!], timeoutSeconds, ct, strict: true);
        if (!composed.Written || !File.Exists(vi))
            return (null, composed.Refused ? "composerRefused" : "composeFailed", $"{Path.GetFileName(vi)}: {composed.Message}");
        // a typedef the composer names as not bound would leave the accessor with a copy of it
        if (composed.Report.FirstOrDefault(r => r.StartsWith("typedefNotBound", StringComparison.Ordinal)) is { } unbound)
            return (null, "typedefNotBound", $"{Path.GetFileName(vi)}: {unbound}");
        if (field.Ctl is not null && !composed.Report.Any(r => r.StartsWith("typedefBound", StringComparison.Ordinal)))
            return (null, "typedefNotBound", $"{Path.GetFileName(vi)}: the composer did not bind {field.Ctl}");

        var layout = JsonNode.Parse(await new DiagramLayoutTools().LayoutCoreAsync(vi, dryRun: false, verify: false,
            render: false, renderDirectory: null, timeoutSeconds, ct, route: "file", memory: memory)) as JsonObject;
        var (panel, panelKind, panelDetail) = await new DiagramCleanup().ArrangePanelInFileAsync(vi, timeoutSeconds, ct, memory);
        var laidOut = layout?["ok"]?.GetValue<bool>() == true && panel is not null;
        var step = new JsonObject
        {
            ["vi"] = vi, ["laidOut"] = laidOut,
            ["icon"] = composed.Report.Any(r => r.StartsWith(AixmlComposer.IconWrittenReport, StringComparison.Ordinal)),
        };
        if (!laidOut)
            step["reason"] = layout?["ok"]?.GetValue<bool>() == true
                ? $"panel: {panelKind}: {panelDetail}"
                : $"diagram: {layout?["errorKind"]?.GetValue<string>()}: {layout?["message"]?.GetValue<string>()}";
        return (step, null, null);
    }

    /// <summary>Where the classes inside a field's type are looked for: the parent folder of the class
    /// and the project's, besides the folder of the class itself.</summary>
    private static string[]? ClassFolders(Field field, Request request) => field.Classes.Count == 0 ? AixmlComposer.ExtraSearch.Value
        : [.. (AixmlComposer.ExtraSearch.Value ?? []).Concat(new[]
            {
                Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(request.ClassPath))),
                request.ProjectPath is { Length: > 0 } p ? Path.GetDirectoryName(Path.GetFullPath(p)) : null,
            }.OfType<string>()).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>What the written files got wrong; empty when the class and every accessor agree.</summary>
    internal static List<string> Verify(string classPath, LvClass.ClassInfo before, IReadOnlyList<string> chain, IReadOnlyList<string> vis)
    {
        var wrong = new List<string>();
        var after = LvClass.Read(classPath);
        var names = after.Members.Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        wrong.AddRange(before.Members.Where(m => !names.Contains(m.Name)).Select(m => $"member {m.Name} was lost"));
        foreach (var vi in vis)
        {
            var name = Path.GetFileName(vi);
            if (!names.Contains(name)) wrong.Add($"{name} is not listed");
            if (!File.Exists(vi)) { wrong.Add($"{name} is not on disk"); continue; }
            if (!ViFile.Owners(vi).SequenceEqual(chain, StringComparer.OrdinalIgnoreCase))
                wrong.Add($"{name} does not name {string.Join(":", chain)} as its owner");
            if (ClassTools.CompiledBlocks(vi) is { Count: > 0 } blocks) wrong.Add($"{name} carries compiled code ({string.Join(", ", blocks)})");
        }
        return wrong;
    }

    /// <summary>Why a field's accessor is LabVIEW's to make, or null.</summary>
    internal static (string Kind, string Detail)? Unfit(Field field)
    {
        if (field.Name.Length == 0 || field.Name.Trim() != field.Name ||
            field.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return ("fieldName", $"the field '{field.Name}' is no file name, and LabVIEW's wizard has its own spelling for one");
        if (field.TypedefMissing is { } missing)
            return ("typedefNotFound", $"the typedef of field '{field.Name}' was not found ({missing})");
        if (field.NestedTypedef)
            return ("nestedTypedef", $"field '{field.Name}' holds a typedef inside a type that is none, which the composer would write unbound");
        return null;
    }

    /// <summary>The class's fields, read off the file, or null and why.</summary>
    internal static async Task<(IReadOnlyList<Field>? Fields, string? Why)> FieldsAsync(
        PyLabview.Bundle bundle, string scripts, string classPath, int timeoutSeconds, CancellationToken ct)
    {
        var run = await BulkTools.RunScriptAsync(bundle, scripts, FieldsScript, [Path.GetFullPath(classPath)],
                                                 "classFields", timeoutSeconds, ct);
        if (run["exitCode"]?.GetValue<int>() is not 0)
            return (null, run["stderr"]?.GetValue<string>() ?? "the private data could not be read");
        return (ParseFields(run["stdout"]?.GetValue<string>() ?? ""), null);
    }

    internal static IReadOnlyList<Field> ParseFields(string json) =>
        [.. (JsonNode.Parse(json)?["fields"] as JsonArray ?? []).OfType<JsonObject>().Select(f => new Field(
            f["name"]!.GetValue<string>(), f["nameAttribute"]!.GetValue<string>(), f["escaped"]!.GetValue<string>(),
            f["type"]!.GetValue<string>(), f["value"]?.GetValue<string>(), f["ctl"]?.GetValue<string>(),
            f["typedefMissing"]?.GetValue<string>(),
            [.. (f["classes"] as JsonArray ?? []).Select(c => c!.GetValue<string>())],
            f["nestedTypedef"]?.GetValue<bool>() == true))];

    // ------------------------------------------------------------------ the AIXML

    private const string ErrorType = "cluster{bool.status,int32.code,string.source}";

    /// <summary>
    /// The accessor's AIXML. Uids from 4200; the case's Out1 is the class, Out2 the error, Out3 the
    /// field, In1 the class, In2 the new value - the wizard's own tunnel names.
    /// </summary>
    internal static string Aixml(IReadOnlyList<string> ownerChain, Field field, bool read, bool dynamic, bool errorTerminals)
    {
        var className = Path.GetFileNameWithoutExtension(ownerChain[^1]);
        var sb = new StringBuilder();
        string A(string s) => WebUtility.HtmlEncode(s);
        string Name(string s) => s.Replace("\\", "\\\\").Replace(":", "\\3A").Replace(",", "\\2C");
        void Line(string s) => sb.Append(s).Append('\n');
        var classIn = dynamic ? "dynamic" : "required";
        var classOut = dynamic ? "dynamic" : "recommended";
        var qualified = string.Join("\\3A", ownerChain.Append($"{(read ? "Read" : "Write")} {field.Name}.vi").Select(Name));
        var ctl = field.Ctl is { } c ? $" ctl=\"{A(c.Replace("\\", "\\5C"))}\"" : "";
        // the wizard keeps the class's own boolean look on both sides
        if (field.Type == "bool" && read && ctl.Length == 0) ctl = " look=\"Push Button\"";
        var value = A(field.Value ?? "");

        Line($"<VI _name=\"{A(qualified)}\" description=\"{(read ? "Reads" : "Writes")} one field of this class's private data. " +
             "Generated by lvai_create_accessors from the class private data control.\">");
        if (errorTerminals)
        {
            Line($"<Control _name=\"error in (no error)\" type=\"{ErrorType}\" uid=\"4220\" value=\"[false,0,]\" conIdx=\"8\" connection=\"recommended\" outputs=\"value:4220.value\"/>");
            Line($"<Indicator _name=\"error out\" type=\"{ErrorType}\" uid=\"4230\" value=\"[false,0,]\" conIdx=\"0\" connection=\"recommended\" inputs=\"value:4252.value\"/>");
        }
        var classNet = errorTerminals ? "4251.value" : read ? "4200.value" : "4280.output cluster";
        Line($"<Control _name=\"{A(Name(className))} in\" type=\"ref{{UDClassInst}}\" uid=\"4200\" value=\"\" conIdx=\"11\" connection=\"{classIn}\" outputs=\"value:4200.value\"/>");
        Line($"<Indicator _name=\"{A(Name(className))} out\" type=\"ref{{UDClassInst}}\" uid=\"4210\" value=\"\" conIdx=\"3\" connection=\"{classOut}\" inputs=\"value:{classNet}\"/>");
        var control = $"_name=\"{A(field.NameAttribute)}\" type=\"{A(field.Type)}\" uid=\"4240\" value=\"{value}\"";
        Line(read
            ? $"<Indicator {control} conIdx=\"2\" connection=\"recommended\" inputs=\"value:{(errorTerminals ? "4253.value" : "4280." + A(field.Escaped))}\"{ctl}/>"
            : $"<Control {control} conIdx=\"10\" connection=\"required\" outputs=\"value:4240.value\"{ctl}/>");

        string Node(string classFrom, string valueFrom) => read
            ? $"<Node _name=\"Unbundle By Name\" uid=\"4280\" fields=\"{A(field.Escaped)}\" outputs=\"{A(field.Escaped)}:4280.{A(field.Escaped)}\" inputs=\"input cluster:{classFrom}\"/>"
            : $"<Node _name=\"Bundle By Name\" uid=\"4280\" fields=\"{A(field.Escaped)}\" inputs=\"input cluster:{classFrom},{A(field.Escaped)}:{valueFrom}\" outputs=\"output cluster:4280.output cluster\"/>";

        if (errorTerminals)
        {
            Line("<Structure _name=\"Case Structure\" uid=\"4250\" selectin=\"4220.value\">");
            Line("<Tunnel _id=\"In1\" uid=\"4254\" inputs=\"value:4200.value\"/>");
            if (!read) Line("<Tunnel _id=\"In2\" uid=\"4255\" inputs=\"value:4240.value\"/>");
            foreach (var (uid, good) in new[] { (4260, true), (4270, false) })
            {
                Line($"<CaseFrame selector=\"{(good ? "No Error" : "Error")}\" uid=\"{uid}\" selectout=\"{uid}.value\">");
                Line($"<Tunnel _id=\"Out2\" uid=\"{uid + 1}\" inputs=\"value:{uid}.value\"/>");
                Line($"<Tunnel _id=\"Out1\" uid=\"{uid + 2}\" inputs=\"value:{(good && !read ? "4280.output cluster" : $"{uid + 3}.value")}\"/>");
                Line($"<Tunnel _id=\"In1\" uid=\"{uid + 3}\" outputs=\"value:{uid + 3}.value\"/>");
                Line(read
                    ? $"<Tunnel _id=\"Out3\" uid=\"{uid + 4}\" inputs=\"value:{(good ? "4280." + A(field.Escaped) : "")}\"/>"
                    : $"<Tunnel _id=\"In2\" uid=\"{uid + 4}\" outputs=\"value:{(good ? $"{uid + 4}.value" : "")}\"/>");
                if (good) Line(Node("4263.value", "4264.value"));
                Line("</CaseFrame>");
            }
            Line("<Tunnel _id=\"Out2\" uid=\"4252\" outputs=\"value:4252.value\"/>");
            Line("<Tunnel _id=\"Out1\" uid=\"4251\" outputs=\"value:4251.value\"/>");
            if (read) Line("<Tunnel _id=\"Out3\" uid=\"4253\" cond=\"true\" outputs=\"value:4253.value\"/>");
            Line("</Structure>");
        }
        else Line(Node("4200.value", "4240.value"));
        Line("</VI>");
        Line($"<?lvmcp pane=\"{MemberPane}\"?>");
        if (!dynamic && errorTerminals)
            Line("<?lvmcp exec IsReentrant=\"1\" PooledReentrancy=\"0\" IsSubroutine=\"0\" Priority=\"1\" PrefExecSyst=\"-1\" SaveParallel=\"0\" InStBit4=\"0\"?>");
        foreach (var uid in new[] { "4200", "4210" })
            Line($"<?lvmcp classes uid=\"{uid}\" names=\"{A(string.Join(":", ownerChain))}\"?>");
        if (field.Classes.Count > 0) Line($"<?lvmcp classes uid=\"4240\" names=\"{A(string.Join("|", field.Classes))}\"?>");
        return sb.ToString();
    }
}
