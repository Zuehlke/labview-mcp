using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;

namespace LabVIEWMcp.Tools;

/// <summary>
/// A new class or interface written with no LabVIEW: the file route of lvai_create_class and
/// lvai_create_interface (docs/lvclass-creation.md §11). The private data control is one cluster,
/// composed by the pylabview composer and turned into a class's private data typedef by
/// pylv-compose-ctl.py; <see cref="NewClassFile"/> writes the document around it.
/// </summary>
internal static class ClassFileRoute
{
    internal const string RouteDescription = """
        Omit it: the FILE route - the .lvclass and the project entry written with no LabVIEW, in the
        project's pinned save version; LabVIEW's provider where that does not fit, and the answer
        says why (`fileRouteSkipped`). "file": that route only (`fileRouteRefused`). "labview": the
        provider only.
        """;

    /// <summary>`route` of the tools that change or extend a class that exists.</summary>
    internal const string EditRouteDescription = """
        Omit it: the FILE route - written with no LabVIEW and no project; LabVIEW's own route where
        that does not fit, and the answer says why (`fileRouteSkipped`). "file": that route only
        (`fileRouteRefused`). "labview": LabVIEW's only.
        """;

    /// <summary>The label LabVIEW gives the cluster of every class's private data.</summary>
    private const string ClusterLabel = "Cluster of class private data";

    /// <summary>What was asked for; <see cref="Fields"/> null makes an interface.</summary>
    internal sealed record Request(
        string ClassPath, IReadOnlyList<LvClass.Field>? Fields, string? ParentClass,
        IReadOnlyList<string> Interfaces, string? Project);

    /// <summary>The written class, or null and why the call is LabVIEW's.</summary>
    internal sealed record Result(JsonObject? Step, string? Kind, string? Detail)
    {
        internal static Result No(string kind, string detail) => new(null, kind, detail);
    }

    /// <summary>
    /// For tests: whether LabVIEW holds the project (a reason) in place of the live reading.
    /// </summary>
    internal static Func<string, Task<string?>>? ProjectHeldOverride { get; set; }

    /// <summary>For tests: the version to stamp on a machine with no LabVIEW, in the calling async flow only.</summary>
    internal static readonly AsyncLocal<string?> StampForTest = new();

    /// <summary>
    /// The LabVIEW the class is for: the running one (or the override), and with none running the one
    /// in use, as the composer stamps its VIs - this route needs no LabVIEW. Two running releases
    /// stay a refusal.
    /// </summary>
    internal static string RunningStamp()
    {
        if (StampForTest.Value is { } given) return given;
        try { return LabViewVersionStamp.Resolve().Stamp; }
        catch (LabViewVersionStamp.UnknownVersionException) when (LabViewVersionStamp.RunningReleases().Count == 0 &&
                                                                  AixmlBackend.LabViewInUse() is >= 2000 and <= 2099)
        {
            return LabViewVersionStamp.Stamp(AixmlBackend.LabViewInUse()!.Value);
        }
    }

    /// <summary>
    /// Write <paramref name="r"/>'s class. Nothing is on disk after a refusal; an existing class
    /// (overwrite) is backed up first and put back.
    /// </summary>
    internal static async Task<Result> CreateAsync(Request r, int timeoutSeconds, CancellationToken ct)
    {
        var className = Path.GetFileNameWithoutExtension(r.ClassPath);
        if (r.Project is { Length: > 0 } project && await ProjectHeldAsync(project, timeoutSeconds, ct) is { } held)
            return Result.No("projectInMemory", held);
        if (File.Exists(r.ClassPath))
        {
            var guard = await new OwnerMemoryGuard().CheckAsync(OwnerFile.Read(r.ClassPath), timeoutSeconds, ct);
            if (guard.Held) return Result.No("ownerInMemory", guard.Reason);
        }
        if (AnsiText.NameProblem("the class's name", className) is { } bad)
            return Result.No("nameNotCp1252", bad);

        // ---- the version: the project's pin (or the nearest one above), else the running LabVIEW's
        var pin = ClassTools.ScratchPin(r.Project, r.ClassPath);
        string running;
        try { running = RunningStamp(); }
        catch (LabViewVersionStamp.UnknownVersionException e) { return Result.No("versionUnknown", e.Message); }
        var stamp = pin is null ? running : NewLibraryFile.StampFor(pin);
        if (stamp is null) return Result.No("versionUnknown", $"the project pins '{pin}', which is no version this route can stamp");
        if (r.Fields is null && string.CompareOrdinal(stamp, LabViewVersionStamp.Stamp(2020)) < 0)
            return Result.No("interfaceTooOld", $"interfaces came with LabVIEW 2020, and the project pins '{pin}'");

        // ---- the parents, as LabVIEW spells them
        var parents = new List<NewClassFile.Parent>();
        foreach (var (path, isInterface) in (r.ParentClass is { Length: > 0 } pc ? new[] { (pc, false) } : [])
                     .Concat(r.Interfaces.Select(i => (i, true))))
        {
            if (NewClassFile.ParentUrl(r.ClassPath, path) is not { } url)
                return Result.No("parentSpelling", $"how LabVIEW names a parent at '{path}' was not measured");
            try
            {
                if (!isInterface && LvClass.Read(path).IsInterface)
                    return Result.No("parentIsInterface", $"'{path}' is an interface, given as the parent class");
            }
            catch (Exception e) when (e is IOException or InvalidDataException or System.Xml.XmlException)
            {
                return Result.No("parentUnread", $"'{path}': {e.Message}");
            }
            parents.Add(new NewClassFile.Parent(LvClass.QualifiedName(path), url, isInterface));
        }

        byte[]? control = null;
        byte[] defaults = [];
        if (r.Fields is { } fields)
        {
            try { defaults = [.. fields.SelectMany(f => NewClassFile.Flatten(f.Type, Literal(f)))]; }
            catch (ClassGeneology.Refused e) { return Result.No(e.Kind, e.Message); }
            var (composed, kind, detail) = await PrivateDataAsync(r.ClassPath, fields, stamp, timeoutSeconds, ct);
            if (composed is null) return Result.No(kind!, detail!);
            control = composed;
        }

        string? backup = null;
        var fill = NewLibraryFile.FillFor(Path.GetFileName(r.ClassPath));
        try
        {
            var text = NewClassFile.Compose(className, stamp, running,
                NewLibraryFile.IconText(NewClassFile.Word(stamp), fill), control, r.Fields is { Count: > 0 }, defaults, parents);
            System.Xml.Linq.XDocument.Parse(text);
            Directory.CreateDirectory(Path.GetDirectoryName(r.ClassPath)!);
            if (File.Exists(r.ClassPath) && (backup = InPlaceEditTools.Backup(r.ClassPath, InPlaceEditTools.BackupFolder())) is null)
                return Result.No("backupFailed", "the class to overwrite could not be backed up");
            await OwnerXmlEdit.WriteAsync(r.ClassPath, new OwnerXmlEdit.Text(text, Bom: true), ct);

            // ---- read back from the FILE
            var wrong = await VerifyAsync(r, parents, timeoutSeconds, ct);
            if (wrong.Count > 0)
            {
                TakeBack();
                return Result.No("verifyFailed", string.Join("; ", wrong) + " - nothing was left written");
            }
        }
        catch (ClassGeneology.Refused e) { TakeBack(); return Result.No(e.Kind, e.Message); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException or InvalidDataException)
        {
            TakeBack();
            return Result.No("fileRouteFailed", e.Message);
        }

        return new Result(new JsonObject
        {
            ["step"] = "writeClass",
            ["lvVersion"] = stamp,
            ["saveVersion"] = pin,
            ["classVersion"] = r.Fields is null ? "1.0.0.0" : NewClassFile.Version(r.ParentClass is { Length: > 0 }, r.Fields.Count > 0),
            ["privateDataBytes"] = control?.Length,
            ["parents"] = new JsonArray([.. parents.Select(p => (JsonNode)new JsonObject { ["name"] = p.QualifiedName, ["url"] = p.Url })]),
            ["iconFill"] = fill,
            ["backupPath"] = backup,
        }, null, null);

        void TakeBack()
        {
            try
            {
                if (backup is not null) File.Copy(backup, r.ClassPath, overwrite: true);
                else if (File.Exists(r.ClassPath)) File.Delete(r.ClassPath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// After the typedef fields were bound: the history written again from the control as it is now.
    /// The bind rewrites it for scalar typedefs only; for a cluster's it kept the entry of the
    /// placeholder, where LabVIEW's names the typedef. The class has no other history yet.
    /// </summary>
    internal static async Task<string?> RewriteHistoryAsync(Request r, CancellationToken ct)
    {
        try
        {
            var (text, style) = LvTextFile.Read(r.ClassPath);
            var history = ClassGeneology.Property.Match(text);
            var data = ClassGeneology.PrivateData.Match(text);
            if (!history.Success || !data.Success) return "the class file carries no history";
            var bytes = NewClassFile.History(Path.GetFileNameWithoutExtension(r.ClassPath),
                r.ParentClass is { Length: > 0 } p ? LvClass.QualifiedName(p) : null, RunningStamp(),
                LvClass.Unwrap(data.Groups[2].Value),
                [.. r.Fields!.SelectMany(f => NewClassFile.Flatten(f.Type, Literal(f)))]);
            var at = history.Groups[2];
            await LvTextFile.WriteAsync(r.ClassPath, text[..at.Index] + LvClass.EncodeProperty(bytes) + text[(at.Index + at.Length)..], style, ct);
            return null;
        }
        catch (Exception e) when (e is ClassGeneology.Refused or IOException or InvalidDataException
                                      or LabViewVersionStamp.UnknownVersionException)
        {
            return e.Message;
        }
    }

    /// <summary>A field's default as an AIXML literal, not XML-escaped.</summary>
    private static string Literal(LvClass.Field f) =>
        f.Literal ?? (f.Default is { } d ? f.Type == "bool" ? d.ToLowerInvariant() : d.Replace("\\", "\\5C") : LvClass.LiteralFor(f.Type) ?? "");

    private static async Task<List<string>> VerifyAsync(Request r, List<NewClassFile.Parent> parents, int timeoutSeconds, CancellationToken ct)
    {
        var wrong = new List<string>();
        var info = LvClass.Read(r.ClassPath);
        if (info.IsInterface != r.Fields is null) wrong.Add("the interface flag reads back wrong");
        foreach (var p in parents.Where(p => !info.Ancestors.Any(a => string.Equals(a, p.QualifiedName, StringComparison.OrdinalIgnoreCase))))
            wrong.Add($"the parent {p.QualifiedName} did not read back (read: {string.Join(", ", info.Ancestors)})");
        if (r.Fields is not { } fields) return wrong;
        if (info.PrivateDataBytes <= 0) wrong.Add("the private data does not decode");
        if (fields.Count == 0) return wrong;
        var after = await ClassBindTools.PrivateDataFields.ReadAsync(r.ClassPath, timeoutSeconds, ct: ct);
        if (after.Unavailable is { } why) wrong.Add("the fields could not be read back: " + why);
        else if (!after.Labels.SequenceEqual(fields.Select(f => f.Name)))
            wrong.Add($"the fields read back as {string.Join(", ", after.Labels)}");
        return wrong;
    }

    /// <summary>The private data control of <paramref name="fields"/>, as bytes, or null and why.</summary>
    private static async Task<(byte[]? Control, string? Kind, string? Detail)> PrivateDataAsync(
        string classPath, IReadOnlyList<LvClass.Field> fields, string stamp, int timeoutSeconds, CancellationToken ct)
    {
        if (PyLabview.Locate() is not { } bundle) return (null, "notProvisioned", PyLabview.NotProvisionedMessage());
        if (StatusTools.ScriptsDirectory() is not { } scripts) return (null, "noScriptsDirectory", "the scripts folder is missing");
        if (fields.FirstOrDefault(f => f.Name.IndexOfAny([',', '{', '}', '[', ']', '"', '\r', '\n']) >= 0 ||
                                       FlatPath.NameBytes(f.Name) is null) is { } odd)
            return (null, "fieldName", $"the field name '{odd.Name}' is not written into a cluster type by the file route");
        var literals = fields.Select(Literal).ToList();
        for (var i = 0; i < fields.Count; i++)
            if (fields[i].Literal is null && literals[i].IndexOfAny([',', '[', ']', '{', '}', '"', '<', '>', '&']) >= 0)
                return (null, "fieldDefault", $"the default '{fields[i].Default}' is not written into a cluster literal by the file route");

        var empty = fields.Count == 0;
        var type = empty ? "bool.x" : string.Join(",", fields.Select(f => $"{f.Type}.{f.Name.Replace("\\", "\\5C").Replace(":", "\\3A")}"));
        var value = empty ? "false" : string.Join(",", literals);
        var work = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "new-class", Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(work);
        try
        {
            var carrierXml = Path.Combine(work, "carrier.xml");
            await File.WriteAllTextAsync(carrierXml,
                $"<VI _name=\"private data.vi\" description=\"\"><Control _name=\"{ClusterLabel}\" type=\"cluster{{{SecurityElement.Escape(type)}}}\" " +
                $"value=\"[{SecurityElement.Escape(value)}]\" uid=\"4200\" uid_parent=\"root\" outputs=\"value:4200.value\"/></VI>",
                new UTF8Encoding(false), ct);
            var carrierVi = Path.Combine(work, "carrier.vi");
            var release = SaveVersions.Release($"{stamp[..2]}.{stamp[2]}");
            var (pinBefore, releaseBefore) = (AixmlComposer.PinPath.Value, AixmlComposer.WriteRelease.Value);
            AixmlComposer.PinPath.Value = classPath;
            AixmlComposer.WriteRelease.Value = release;
            string? refused;
            try { refused = await BackendRoute.ConvertAsync(carrierXml, carrierVi, timeoutSeconds, ct); }
            finally { (AixmlComposer.PinPath.Value, AixmlComposer.WriteRelease.Value) = (pinBefore, releaseBefore); }
            if (refused is not null || !File.Exists(carrierVi)) return (null, "composerRefused", refused ?? "no carrier written");
            if (SaveVersions.Of(carrierVi) is { } wrote && SaveVersions.Release(wrote) != release)
                return (null, "versionMismatch", $"the composer wrote {wrote} for a class of {stamp}");

            var py = new PyLabviewTools();
            var main = JsonNode.Parse(await py.ExtractAsync(carrierVi, Path.Combine(work, "ctl"), annotate: false, timeoutSeconds, ct))?["mainXml"]?.GetValue<string>();
            if (main is null || !File.Exists(main)) return (null, "extractFailed", "pylabview could not read the composed control");
            List<string> args = [main, Path.GetFileNameWithoutExtension(classPath) + ".ctl", "--private-data", Path.GetFileName(classPath)];
            if (empty) args.Add("--empty");
            var made = await BulkTools.RunScriptAsync(bundle, scripts, "pylv-compose-ctl.py", [.. args], "composeCtl", timeoutSeconds, ct);
            if (made["exitCode"]?.GetValue<int>() is not 0)
            {
                var (_, kind, detail) = InPlaceEditTools.ScriptRefusal(made["stderr"]?.GetValue<string>());
                return (null, kind, detail);
            }
            var ctl = Path.Combine(work, "private data.ctl");
            var rebuild = JsonNode.Parse(await py.RebuildAsync(main, ctl, timeoutSeconds, ct));
            return rebuild?["ok"]?.GetValue<bool>() == true && File.Exists(ctl)
                ? (await File.ReadAllBytesAsync(ctl, ct), null, null)
                : (null, "rebuildFailed", "pylabview could not build the private data control");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return (null, "fileRouteFailed", e.Message);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Whether LabVIEW holds the project: its next save would write its own copy over the new entry.</summary>
    private static async Task<string?> ProjectHeldAsync(string project, int timeoutSeconds, CancellationToken ct)
    {
        if (ProjectHeldOverride is not null) return await ProjectHeldOverride(project);
        if (!File.Exists(project) || LabViewCom.NotReady() is not null) return null;
        if (OpenProjects.WindowOpen(project))
            return $"LabVIEW shows a Project Explorer of '{Path.GetFileName(project)}'";
        var (active, _, path) = await new ActionTools().ProjectIsActiveAsync(Math.Min(timeoutSeconds, 60), ct);
        return active is true && path is { Length: > 0 } &&
               string.Equals(Path.GetFullPath(path), Path.GetFullPath(project), StringComparison.OrdinalIgnoreCase)
            ? $"'{project}' is LabVIEW's active project" : null;
    }
}
