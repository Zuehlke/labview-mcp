using System.Text.Json;
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;

namespace LabVIEWMcp.Tools;

/// <summary>
/// THE MEMBERSHIP FILE ROUTE (2026-12-06), shared by lvai_add_to_class and lvai_add_to_library:
/// what LabVIEW's add and its saves write, written with no LabVIEW. A bare item in the owner file
/// (<see cref="OwnerXmlEdit.AddItems"/>), LIBN in each added file, the owner prepended to the
/// qualified names of a caller's link records and to every file's typedef labels, and a member's
/// bare links to another member saved RELATIVE, LinkSaveFlag 2 (scripts/pylv-add-to-class.py;
/// left at 0, a caller from outside the project read Error 7, Bad Linkage - 2026-12-07, docs/library-creation.md §8a). Measured on both owners that day: a class and a library get the
/// same edits (docs/lvclass-creation.md §10g, docs/library-creation.md §8). Every file is composed
/// first and written only when all of them were; a failed verify puts every old file back.
/// </summary>
internal static class OwnerMembershipFileRoute
{
    /// <summary>One file the route rewrites, and what it is to the owner.</summary>
    internal sealed record FileEdit(string Path, string Role, bool InsideOwner, bool AddLibn);

    /// <summary>What to add: the owner, the files, where, and the callers outside the owner.</summary>
    internal sealed record Request(string OwnerPath, IReadOnlyList<string> Items, string? Folder,
                                   bool PrivateScope, IReadOnlyList<string> Callers, string? ProjectPath);

    private static readonly string[] MemberExtensions = [".vi", ".ctl", ".vim"];

    /// <summary>
    /// The files the route rewrites: the items (LIBN), the owner's own members that link to an
    /// item (labels only), and every caller outside the owner.
    /// </summary>
    internal static List<FileEdit> FileEdits(IReadOnlyList<string> items, OwnerFile owner, IEnumerable<string> callers)
    {
        var targets = items.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var edits = items.Select(i => new FileEdit(i, "item", true, true)).ToList();
        foreach (var member in owner.Items.Select(i => i.ResolvedPath).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (targets.Contains(member) || !File.Exists(member)
                || !MemberExtensions.Contains(Path.GetExtension(member).ToLowerInvariant())) continue;
            try
            {
                if (ViFile.LinkedPaths(member).Overlaps(targets)) edits.Add(new FileEdit(member, "member", true, false));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException
                                          or OverflowException) { }
        }
        var listed = edits.Select(e => e.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var caller in callers.Distinct(StringComparer.OrdinalIgnoreCase))
            if (listed.Add(caller)) edits.Add(new FileEdit(caller, "caller", false, false));
        return edits;
    }

    /// <summary>
    /// Adds the items in the files. Answers the route's fields (the caller adds its own), or
    /// (null, kind, detail) when the add is not the file route's.
    /// </summary>
    internal static async Task<(JsonObject? Answer, string? Kind, string? Detail)> AddAsync(
        Request request, int timeoutSeconds, CancellationToken ct)
    {
        if (PyLabview.Locate() is not { } bundle) return (null, "notProvisioned", PyLabview.NotProvisionedMessage());
        if (StatusTools.ScriptsDirectory() is not { } scripts) return (null, "noScriptsDirectory", "the scripts folder is missing");
        var ownerPath = request.OwnerPath;
        var owner = OwnerFile.Read(ownerPath);
        var guard = await new OwnerMemoryGuard().CheckAsync(owner, timeoutSeconds, ct);
        if (guard.Held) return (null, "ownerInMemory", guard.Reason);
        var edits = FileEdits(request.Items, owner, request.Callers);
        var memory = await new StaleInMemoryGuard().ReadingAsync(Math.Min(timeoutSeconds, 60), ct);
        if (edits.FirstOrDefault(e => memory.Held.ContainsKey(e.Path)) is { } held)
            return (null, "viInMemory", $"LabVIEW holds '{held.Path}' in memory ({memory.Held[held.Path].Context} instance)");

        var ownerName = Path.GetFileName(ownerPath);
        var chain = OwnerChain(ownerPath);
        // the owner's members before the add: an item's link to one of them is a sibling link too
        var members = Names(owner.Items.Select(i => i.ResolvedPath).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase));
        var work =Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "add-to-owner", Guid.NewGuid().ToString("N")[..12]);
        var py = new PyLabviewTools();
        var composed = new List<(FileEdit Edit, string Rebuilt, JsonNode? Answer)>();
        try
        {
            // Each file is composed beside the originals and reads none of the others' results, so they run
            // at once, as many as there are Python workers. Twenty files
            // took 6.7 s one after the other and take 3.0 (2026-12-31). Nothing is written before all are done.
            var specs = edits.Select(edit => new JsonObject
            {
                ["owner"] = ownerName,
                ["ownerChain"] = Names(chain),
                ["ownerPath"] = ownerPath,
                ["items"] = Names(request.Items),
                ["members"] = members.DeepClone(),
                ["insideOwner"] = edit.InsideOwner,
                ["addLibn"] = edit.AddLibn,
            }).ToList();
            var results = await Task.WhenAll(edits.Select((edit, i) => ComposeAsync(py, bundle, scripts, edit.Path, specs[i],
                Path.Combine(work, i.ToString(System.Globalization.CultureInfo.InvariantCulture)), timeoutSeconds, ct)));
            for (var i = 0; i < edits.Count; i++)
            {
                var (rebuilt, answer, kind, detail) = results[i];
                if (rebuilt is null) return (null, kind, detail);
                composed.Add((edits[i], rebuilt, answer));
            }

            string ownerText;
            OwnerXmlEdit.Text loaded;
            try
            {
                loaded = OwnerXmlEdit.Load(ownerPath);
                ownerText = OwnerXmlEdit.AddItems(loaded.Content,
                    [.. request.Items.Select(p => (Path.GetFileName(p), ClassMemberListing.Url(ownerPath, p)))],
                    request.Folder, request.PrivateScope);
                System.Xml.Linq.XDocument.Parse(ownerText);
            }
            catch (Exception e) when (e is IOException or FormatException or System.Xml.XmlException)
            {
                return (null, "ownerEditFailed", e.Message);
            }

            // ---- every file composed: back up, write, verify, restore on a mismatch
            var backupFolder = InPlaceEditTools.BackupFolder();
            var originals = new List<(string Path, byte[] Bytes)> { (ownerPath, await File.ReadAllBytesAsync(ownerPath, ct)) };
            if (request.ProjectPath is { } project && File.Exists(project))
                originals.Add((project, await File.ReadAllBytesAsync(project, ct)));
            foreach (var (edit, _, _) in composed)
                originals.Add((edit.Path, await File.ReadAllBytesAsync(edit.Path, ct)));
            for (var i = 0; i < originals.Count; i++)
                InPlaceEditTools.Backup(originals[i].Path, backupFolder, $"{i}-{Path.GetFileName(originals[i].Path)}");
            // OwnerXmlEdit.Bytes keeps the BOM and line endings it read
            File.WriteAllBytes(owner.Path, OwnerXmlEdit.Bytes(loaded with { Content = ownerText }));
            foreach (var (edit, rebuilt, _) in composed) File.Copy(rebuilt, edit.Path, overwrite: true);
            var foldersEmptied = new List<string>();
            var dropped = request.ProjectPath is { } p2 && File.Exists(p2)
                ? DropProjectEntries(p2, ownerPath, request.Items, foldersEmptied) : [];

            var saved = OwnerFile.Read(ownerPath);
            var placed = new JsonObject();
            var problems = new List<string>();
            foreach (var item in request.Items)
            {
                var listed = saved.ItemAt(item);
                placed[Path.GetFileName(item)] = listed is null ? null
                    : listed.Folders.Count == 0 ? "(root)" : string.Join("/", listed.Folders);
                if (listed is null || (request.Folder is not null && !OwnerFolderSpec.Holds(listed, request.Folder)))
                    problems.Add($"{Path.GetFileName(item)} is not listed where asked");
                if (!ViFile.Owners(item).SequenceEqual(chain, StringComparer.OrdinalIgnoreCase))
                    problems.Add($"{Path.GetFileName(item)}'s LIBN does not name {string.Join(":", chain)}");
            }
            var lost = owner.Items.Select(i => i.Name).Where(n => saved.Item(n) is null).ToList();
            problems.AddRange(lost.Select(n => $"member {n} was lost"));
            foreach (var (edit, _, answer) in composed)
                if (edit.Role == "caller" && answer?["links"]?.GetValue<int>() is not > 0)
                    problems.Add($"caller {Path.GetFileName(edit.Path)}: no link record named an item");
            var verified = problems.Count == 0;
            if (!verified)
                foreach (var (path, bytes) in originals) await File.WriteAllBytesAsync(path, bytes, ct);

            JsonArray Of(string role) => Names(composed.Where(c => c.Edit.Role == role).Select(c => c.Edit.Path));
            return (new JsonObject
            {
                ["ok"] = verified,
                ["verified"] = verified,
                ["route"] = OwnerDescriptionTools.FileRoute,
                ["folder"] = request.Folder,
                ["itemsAdded"] = Names(verified ? request.Items : []),
                ["placedIn"] = placed,
                ["callersRewritten"] = Of("caller"),
                ["membersRelabelled"] = Of("member"),
                ["siblingLinks"] = composed.Sum(c => c.Answer?["siblingLinks"]?.GetValue<int>() ?? 0),
                ["projectEntriesDropped"] = Names(verified ? dropped : []),
                ["projectFoldersRemoved"] = Names(verified ? foldersEmptied : []),
                ["problems"] = Names(problems),
                ["filesChanged"] = Names(verified
                    ? originals.Select(o => o.Path).Where(p => p != request.ProjectPath || dropped.Count > 0)
                    : []),
                ["backupFolder"] = backupFolder,
                ["memoryCheck"] = guard.Check,
            }, null, null);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// One file through pylabview: extracted into <paramref name="dir"/>, patched by
    /// scripts/pylv-add-to-class.py with <paramref name="spec"/>, its compiled code stripped, rebuilt.
    /// Answers the rebuilt file and the script's answer, or (null, null, kind, detail).
    /// </summary>
    internal static async Task<(string? Rebuilt, JsonNode? Answer, string? Kind, string? Detail)> ComposeAsync(
        PyLabviewTools py, PyLabview.Bundle bundle, string scripts, string path, JsonObject spec, string dir,
        int timeoutSeconds, CancellationToken ct)
    {
        var extract = JsonNode.Parse(await py.ExtractAsync(path, dir, annotate: false, timeoutSeconds, ct));
        var mainXml = extract?["mainXml"]?.GetValue<string>();
        if (mainXml is null || !File.Exists(mainXml))
            return (null, null, "extractFailed", $"pylabview could not read '{path}'");
        var specFile = Path.Combine(dir, "spec.json");
        await File.WriteAllTextAsync(specFile, spec.ToJsonString(), ct);
        var patched = await BulkTools.RunScriptAsync(bundle, scripts, "pylv-add-to-class.py",
            [mainXml, path, specFile], "membership", timeoutSeconds, ct);
        if (patched["exitCode"]?.GetValue<int>() is not 0)
        {
            var (_, kind, detail) = InPlaceEditTools.ScriptRefusal(patched["stderr"]?.GetValue<string>());
            return (null, null, kind, detail);
        }
        var strip = await BulkTools.RunScriptAsync(bundle, scripts, "pylv-strip-compiled.py",
            [dir, Path.GetFileNameWithoutExtension(mainXml)], "stripCompiled", timeoutSeconds, ct);
        if (strip["exitCode"]?.GetValue<int>() is not 0)
            return (null, null, "stripFailed", $"stripping compiled code from '{path}' failed");
        var rebuilt = Path.Combine(dir, "rebuilt" + Path.GetExtension(path));
        var rebuild = JsonNode.Parse(await py.RebuildAsync(mainXml, rebuilt, timeoutSeconds, ct));
        if (rebuild?["ok"]?.GetValue<bool>() != true || !File.Exists(rebuilt))
            return (null, null, "rebuildFailed", $"pylabview could not rebuild '{path}'");
        JsonNode? answer = null;
        try { answer = JsonNode.Parse(patched["stdout"]?.GetValue<string>()?.Trim() ?? ""); }
        catch (JsonException) { }
        return (rebuilt, answer, null, null);
    }

    /// <summary>
    /// The items' own entries dropped from a project that lists the owner, or a library holding it
    /// (a class inside a library is listed through the library; G5, 2026-12-07) - what LabVIEW's next
    /// save of the project does (`movedIntoLibraryOrClass`, measured 2026-12-06 for a class and a
    /// library). Only a flat, self-closing VI line whose URL resolves to an item goes; anything
    /// else stays. Text level, every other byte kept. Answers the paths whose entries were dropped.
    /// A FOLDER THIS DROP EMPTIED goes too, and its name is added to <paramref name="foldersRemoved"/>:
    /// measured 2026-12-11 (ATM P/C OO run 3), LabVIEW's route of lvai_create_library had taken 7 of
    /// a `SubVIs` folder's 9 VIs, this route dropped the last 2 and left the folder as an empty
    /// open/close pair - the close sweep's ledger never saw it (no close followed, and it removes
    /// only LabVIEW's self-closing form). A folder that was empty BEFORE is a user's and stays.
    /// </summary>
    internal static List<string> DropProjectEntries(string projectPath, string ownerPath, IReadOnlyList<string> items,
        List<string>? foldersRemoved = null)
    {
        var dropped = new List<string>();
        if (!OwnerChainPaths(ownerPath).Any(o => OwnerMemoryGuard.Lists(projectPath, o))) return dropped;
        using var turn = OwnerTurn.Hold(projectPath);
        var (text, style) = LvTextFile.Read(projectPath);
        var directory = Path.GetFullPath(projectPath);
        var lines = text.Split('\n');
        var kept = new List<(string Line, int Index)>();
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            var m = System.Text.RegularExpressions.Regex.Match(line,
                "^\\s*<Item Name=\"[^\"]*\" Type=\"VI\" URL=\"([^\"<]+)\"/>\\s*$");
            if (m.Success)
            {
                var full = Path.GetFullPath(Path.Combine(directory,
                    System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Replace('/', '\\')));
                if (items.FirstOrDefault(i => string.Equals(i, full, StringComparison.OrdinalIgnoreCase)) is { } hit)
                {
                    dropped.Add(hit);
                    continue;
                }
            }
            kept.Add((line, index));
        }
        if (dropped.Count == 0) return dropped;

        // An open folder line now directly followed by its close line, where the two were NOT
        // adjacent before, was emptied by this drop; repeated, so a parent emptied with it goes too.
        var folderOpen = new System.Text.RegularExpressions.Regex("^\\s*<Item Name=\"([^\"]*)\" Type=\"Folder\">\\s*$");
        var close = new System.Text.RegularExpressions.Regex("^\\s*</Item>\\s*$");
        for (var changed = true; changed;)
        {
            changed = false;
            for (var k = 0; k + 1 < kept.Count; k++)
            {
                var open = folderOpen.Match(kept[k].Line);
                if (!open.Success || !close.IsMatch(kept[k + 1].Line) || kept[k + 1].Index == kept[k].Index + 1) continue;
                foldersRemoved?.Add(System.Net.WebUtility.HtmlDecode(open.Groups[1].Value));
                kept.RemoveRange(k, 2);
                changed = true;
                break;
            }
        }
        LvTextFile.Write(projectPath, string.Join('\n', kept.Select(k => k.Line)), style);
        return dropped;
    }

    internal static JsonArray Names(IEnumerable<string> values) => new([.. values.Select(v => (JsonNode)v)]);

    /// <summary>
    /// The owner's full name as a member's LIBN and a caller's qualified name spell it, outermost
    /// library first: <c>Lab.lvlib</c>, <c>Rack.lvclass</c> for a class inside a library. Read up
    /// the owner files' <c>NI.Lib.ContainingLibPath</c> (relative to the file, the file counting as
    /// one level). The owner alone wrote LIBN <c>Rack.lvclass</c> into a member of such a class, and
    /// the class and every caller broke "Missing subVI" while the answer said verified
    /// (Accept2, 2026-12-07).
    /// </summary>
    internal static List<string> OwnerChain(string ownerPath) => [.. WalkOwners(ownerPath).Select(o => o.Name)];

    /// <summary>
    /// The owner files of <see cref="OwnerChain"/> whose path resolves (the owner always), outermost first - what a project may
    /// list instead of the owner itself: a class inside a library is listed through the library
    /// (G5, FixDemo 2026-12-07).
    /// </summary>
    internal static List<string> OwnerChainPaths(string ownerPath) =>
        [.. WalkOwners(ownerPath).Select(o => o.Path).OfType<string>()];

    private static List<(string Name, string? Path)> WalkOwners(string ownerPath)
    {
        var chain = new List<(string Name, string? Path)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? current = Path.GetFullPath(ownerPath);
        while (current is not null && seen.Add(current) && chain.Count < 16)
        {
            chain.Insert(0, (Path.GetFileName(current), current));
            string? next = null;
            try
            {
                var root = XmlFile.Load(current).Root;
                string? Prop(string name) => root?.Elements("Property")
                    .FirstOrDefault(p => (string?)p.Attribute("Name") == name)?.Value;
                var library = Prop("NI.Lib.ContainingLib");
                var relative = Prop("NI.Lib.ContainingLibPath");
                if (!string.IsNullOrEmpty(library))
                {
                    next = string.IsNullOrEmpty(relative) ? null
                        : Path.GetFullPath(Path.Combine(current, relative.Replace('/', '\\')));
                    if (next is null || !File.Exists(next))
                    {
                        // the name is the authority; a path that does not resolve still names it
                        chain.Insert(0, (library, null));
                        next = null;
                    }
                }
            }
            catch (Exception e) when (e is IOException or System.Xml.XmlException or UnauthorizedAccessException
                                          or ArgumentException or NotSupportedException) { }
            current = next;
        }
        return chain;
    }
}
