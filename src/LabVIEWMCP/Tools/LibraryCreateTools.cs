// =============================================================================
// LibraryCreateTools.cs - lvai_create_library: a new .lvlib through LabVIEW's own
// Library.Create, listed in its project, optionally described and filled.
// =============================================================================
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Creating a LabVIEW library. Until 2026-10-17 nothing here did: lvai_add_to_library fills a
/// library that EXISTS, and the IconDemo build wrote its `.lvlib` by hand. A `.lvlib` is plain
/// XML and LabVIEW accepted the hand-written one, but the file LabVIEW writes itself is the
/// canonical one, and NI's route is two VI Server methods - `{LV.Application}` `Library.Create`
/// and `{LV.Library}` `Save` - the pair `scripts/lvai_create_actor_library.xml` already drives
/// for NI's AddActor recipe.
///
/// ORDER, because the open and closed project rules decide it: the library is created and
/// described with the project OPEN and ACTIVE (NI's API writes), the project is then CLOSED and
/// the `.lvproj` entry written as a file edit (ours writes), and only then are members added,
/// through lvai_add_to_library, which opens the project again.
/// </summary>
[McpServerToolType]
internal sealed class LibraryCreateTools(LvaiConnection connection)
{
    private static readonly JsonSerializerOptions Indented = Json.Answer;
    internal const string HelperAixmlFileName = "lvai_create_library.xml";

    [McpServerTool(Name = "lvai_create_library", Destructive = true, OpenWorld = true,
                   Title = "Create a LabVIEW library (.lvlib)")]
    [Description("""
        Library: creates a NEW .lvlib through NI's VI Server, lists it in the project at target
        level, and optionally sets its description and adds existing VIs, classes or controls (via
        lvai_add_to_library; their loose project entries are removed, `looseEntriesRemoved`). An
        existing library is refused (fill it with lvai_add_to_library). projectPath is required:
        opened and made active, then CLOSED before the .lvproj entry is written. A description
        outside Windows-1252 is refused before anything is created. Verified from the saved files.
        The icon is a separate call: lvai_set_owner_icon, project closed.
        """)]
    public async Task<string> CreateLibraryAsync(
        [Description("Absolute path of the new .lvlib, e.g. C:\\p\\Utils\\Utils.lvlib. Its folder is created if missing")]
        string libraryPath,
        [Description("The .lvproj the library belongs to - opened and made active, and given the entry")]
        string projectPath,
        [Description("Optional description of the library, Windows-1252 characters only")]
        string? description = null,
        [Description("""
            Optional JSON array of EXISTING files to put into the library, exactly as
            lvai_add_to_library takes them: [{"path":"C:\\p\\Utils\\A.vi"}, ...]
            """)]
        string? itemsJson = null,
        [Description("Local budget in seconds, per LabVIEW step")] int timeoutSeconds = 300,
        [Description(AixmlBackend.RouteParameterDescription)] string? backend = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(backend, "lvai_create_library", async () =>
        {
            // ---- everything that needs no LabVIEW, first ----
            if (string.IsNullOrWhiteSpace(libraryPath) || !Path.IsPathRooted(libraryPath))
                return Json.Error("badArguments", "libraryPath must be an absolute path to a .lvlib.",
                    new { libraryPath });
            var library = Path.GetFullPath(libraryPath);
            if (!library.EndsWith(".lvlib", StringComparison.OrdinalIgnoreCase))
                return Json.Error("badArguments", $"'{library}' does not end in .lvlib.", new { libraryPath = library });
            if (File.Exists(library))
                return Json.Error("libraryExists",
                    $"'{library}' already exists and is not overwritten. Fill it with lvai_add_to_library.",
                    new { libraryPath = library });
            if (string.IsNullOrWhiteSpace(projectPath) || !File.Exists(projectPath))
                return Json.Error("fileNotFound", $"No .lvproj at projectPath '{projectPath}'.", new { projectPath });
            var project = Path.GetFullPath(projectPath);
            if (description is { Length: > 0 } && OwnerDescriptionTools.TextRefusal(description, "description") is { } bad)
                return bad;
            if (itemsJson is { Length: > 0 })
            {
                try { if (JsonNode.Parse(itemsJson) is not JsonArray) throw new JsonException("not an array"); }
                catch (JsonException e)
                {
                    return Json.Error("badArguments", $"itemsJson is not a JSON array: {e.Message}", new { itemsJson });
                }
            }

            // Another open project holding a library of this name: AddItem of a class answers
            // 56003 after the library was created (measured 2026-12-11) - refused before anything.
            if (OpenProjects.Refusal(project, library) is { } clash) return clash;

            var scripts = StatusTools.ScriptsDirectory();
            var aixml = scripts is null ? null : Path.Combine(scripts, HelperAixmlFileName);
            if (aixml is null || !File.Exists(aixml))
                return Json.Error("helperMissing", $"{HelperAixmlFileName} was not found beside the exe.");
            Directory.CreateDirectory(Path.GetDirectoryName(library)!);

            var steps = new JsonArray();
            var helperVi = Path.Combine(AixmlBackend.HelperFolder(), "lvai_create_library.vi");
            var (builtVi, failure, _) = await BackendRoute.HelperAsync(aixml, helperVi, false,
                () => BackendRoute.ConvertAsync(connection, aixml, helperVi, timeoutSeconds, ct),
                timeoutSeconds, ct);
            if (failure is not null)
                return Json.Error("helperNotBuilt", failure, new { helperViPath = helperVi });

            // ---- 1. project open and active ----
            var opened = await new ActionTools(connection).OpenFileAsync(
                viPath: null, viName: null, projectPath: project, projectName: Path.GetFileName(project),
                checkActive: true, timeoutSeconds, ct: ct);
            steps.Add(new JsonObject { ["step"] = "openProject", ["answer"] = Read(opened) });
            if ((Read(opened) as JsonObject)?["projectBecameActive"]?.GetValue<bool>() is not true)
                return Json.Error("projectDidNotBecomeActive",
                    "The project did not become active, and Library.Create runs in the active project's " +
                    "instance. Nothing was created.", new JsonObject { ["steps"] = steps });

            // ---- 2. Library.Create + Save ----
            var inputs = new JsonObject { ["library path"] = library };
            var run = await new RunTools(connection).RunViAndReadValuesAsync(
                builtVi, inputs.ToJsonString(), includeRawXml: false, helperViPath: null,
                helperAixmlPath: null, regenerateHelper: false, timeoutSeconds, ct: ct);
            steps.Add(new JsonObject { ["step"] = "createLibrary", ["answer"] = Read(run) });
            if (BackendRoute.RunRefusal(run) is { } refusal)
                return Json.Error(refusal, "The helper did not run - `steps` holds the refusal.",
                    new JsonObject { ["steps"] = steps });
            var code = ErrorCode(Values(run));
            if (code is not 0 || !File.Exists(library))
                return Json.Error("libraryNotCreated",
                    $"Library.Create / Save answered error {code?.ToString() ?? "?"} and " +
                    (File.Exists(library) ? "the file exists." : "no file was written."),
                    new JsonObject { ["libraryPath"] = library, ["steps"] = steps });

            // ---- 3. description, project still open ----
            JsonNode? described = null;
            if (description is { Length: > 0 })
            {
                var set = await new OwnerDescriptionTools(connection).SetClassDescriptionAsync(
                    library, description, projectPath: null, checkUnsaved: false, timeoutSeconds,
                    backend: BackendRoute.Current, ct: ct);
                described = Read(set);
                steps.Add(new JsonObject { ["step"] = "setDescription", ["answer"] = described });
            }

            // ---- 4. close, then the .lvproj entry as a file edit ----
            var closed = await new CloseTools(connection).CloseActiveProjectAsync(
                projectPath: project, timeoutSeconds: timeoutSeconds, ct: ct, backend: BackendRoute.Current);
            steps.Add(new JsonObject { ["step"] = "closeProject", ["answer"] = Read(closed) });
            bool entryAdded;
            try
            {
                entryAdded = LvClass.AddLibraryToProject(project, Path.GetFileName(library),
                                                         LvClass.RelativeUrl(project, library));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or System.Xml.XmlException)
            {
                return Json.Error("projectEntryNotWritten",
                    $"The library was created, but the project could not be edited: {e.Message}",
                    new JsonObject { ["libraryPath"] = library, ["steps"] = steps });
            }

            // ---- 5. members, through NI's AddItem ----
            JsonObject? filled = null;
            var looseRemoved = new JsonArray();
            var looseGoneAlready = new JsonArray();
            var looseLeft = new JsonArray();
            if (itemsJson is { Length: > 0 })
            {
                var add = await new LibraryTools(connection).AddToLibraryAsync(
                    library, itemsJson, folder: null, projectPath: project, timeoutSeconds: timeoutSeconds,
                    backend: BackendRoute.Current, ct: ct);
                filled = Read(add) as JsonObject;
                steps.Add(new JsonObject { ["step"] = "addMembers", ["answer"] = filled?.DeepClone() });

                // A member listed on its own belongs through the library now. Close (LabVIEW's
                // save has been seen to drop those entries itself) and take out any left at
                // target level; one inside a folder is named, not moved.
                var close2 = await new CloseTools(connection).CloseActiveProjectAsync(
                    projectPath: project, timeoutSeconds: timeoutSeconds, ct: ct, backend: BackendRoute.Current);
                steps.Add(new JsonObject { ["step"] = "closeProjectAfterMembers", ["answer"] = Read(close2) });
                var loose = (filled?["projectEntriesToRemove"] as JsonArray)?
                    .Select(n => n?.GetValue<string>()).OfType<string>().ToList() ?? [];
                // THREE OUTCOMES, EACH NAMED, read off the FILE after the close. The AFDemo2 build
                // (2026-10-17) showed `looseEntriesRemoved: []` beside the inner step's
                // `projectEntriesToRemove: ["Heater.lvclass"]` - LabVIEW's own save had already
                // swapped the class entry for the library, and the answer said nothing of it.
                var (before, after) = (LooseAtTarget(project, loose), (HashSet<string>?)null);
                foreach (var name in RemoveLooseEntries(project, before)) looseRemoved.Add(name);
                after = LooseAtTarget(project, loose);
                foreach (var name in loose)
                {
                    if (after.Contains(name)) looseLeft.Add(name);
                    else if (!before.Contains(name)) looseGoneAlready.Add(name);
                }
            }

            // ---- 6. verify from the files ----
            var verify = Verify(library, project, description, filled);
            var ok = verify["libraryOnDisk"]!.GetValue<bool>() && verify["listedInProject"]!.GetValue<bool>()
                     && verify["descriptionMatches"]?.GetValue<bool>() is not false
                     && (filled is null || filled["ok"]?.GetValue<bool>() is true);
            var answer = new JsonObject
            {
                ["ok"] = ok,
                ["libraryPath"] = library,
            };
            // The ATM build of 2026-12-11 read only this top level: the inner step named the eight
            // test VIs it left broken, and `ok: true` hid them (LibraryTools.ClassCallersLeftBroken).
            LibraryTools.AddCallersLeftBroken(answer,
                (filled?["callersLeftBroken"] as JsonArray)?.Select(n => n?.GetValue<string>())
                    .OfType<string>().ToList() ?? []);
            // Likewise a members step that STOPPED part-way (ATM run 4, 2026-12-11: 56003 after four
            // items, seven test VIs left unrelinked and nothing at this level said so).
            LibraryTools.AddCallersLeftUnrelinked(answer,
                (filled?["callersLeftUnrelinked"] as JsonArray)?.Select(n => n?.GetValue<string>())
                    .OfType<string>().ToList() ?? []);
            foreach (var (key, value) in new JsonObject
            {
                ["projectPath"] = project,
                ["projectEntryAdded"] = entryAdded,
                // removed by this call; already gone because LabVIEW's save swapped it for the
                // library; still listed on its own (inside a folder, or a line not edited by guesswork)
                ["looseEntriesRemoved"] = looseRemoved,
                ["looseEntriesGoneAlready"] = looseGoneAlready,
                ["looseEntriesLeft"] = looseLeft,
                ["projectLeftOpen"] = false,
                ["verify"] = verify,
                ["steps"] = Json.SlimSteps(steps, keep: !ok),
                ["note"] = ok
                    ? "Created by LabVIEW, listed in the project, read back from the files. The project is " +
                      "closed. Give it an icon with lvai_set_owner_icon (project closed)."
                    : "Something did not read back - `verify` names it, `steps` has every sub-answer.",
            })
                answer[key] = value?.DeepClone();
            return answer.ToJsonString(Indented);
        }));

    /// <summary>The names of <paramref name="names"/> listed DIRECTLY under My Computer, any item kind.</summary>
    internal static HashSet<string> LooseAtTarget(string project, IReadOnlyCollection<string> names)
    {
        var target = XDocument.Load(project).Root?.Elements("Item")
            .FirstOrDefault(i => (string?)i.Attribute("Type") == "My Computer");
        var wanted = names.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return (target?.Elements("Item") ?? [])
            .Where(i => (string?)i.Attribute("Type") is not ("Library" or "Folder" or "Dependencies" or "Build"))
            .Select(i => (string?)i.Attribute("Name") ?? "")
            .Where(wanted.Contains)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Takes the named self-closing items out from directly under My Computer - a VI or a class
    /// that belongs through the library now - as a line edit that keeps the file's own style.
    /// The project must be CLOSED. A line that is not one self-closing item is left alone.
    /// </summary>
    internal static IReadOnlyList<string> RemoveLooseEntries(string project, IReadOnlyCollection<string> names)
    {
        if (names.Count == 0) return [];
        var (text, style) = LvTextFile.Read(project);
        var lines = text.Split(style.Newline).ToList();
        var removed = new List<string>();
        var depth = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var t = lines[i].Trim();
            if (depth == 2 && t.StartsWith("<Item ", StringComparison.Ordinal) && t.EndsWith("/>", StringComparison.Ordinal))
            {
                var item = XElement.Parse(t);
                var name = (string?)item.Attribute("Name") ?? "";
                if (names.Contains(name, StringComparer.OrdinalIgnoreCase) &&
                    (string?)item.Attribute("Type") is not ("Library" or "Folder"))
                {
                    removed.Add(name);
                    lines.RemoveAt(i--);
                    continue;
                }
            }
            if (t.StartsWith("<Item ", StringComparison.Ordinal) && !t.EndsWith("/>", StringComparison.Ordinal)) depth++;
            else if (t == "</Item>") depth--;
            else if (t.StartsWith("<Project", StringComparison.Ordinal)) depth = 1;
        }
        if (removed.Count > 0) LvTextFile.Write(project, string.Join(style.Newline, lines), style);
        return removed;
    }

    /// <summary>What the files say: the library, its description and members, the project entry.</summary>
    internal static JsonObject Verify(string library, string project, string? description, JsonObject? filled)
    {
        var verify = new JsonObject { ["libraryOnDisk"] = false, ["listedInProject"] = false };
        try
        {
            var lib = XDocument.Load(library);
            verify["libraryOnDisk"] = lib.Root?.Name.LocalName == "Library";
            var text = lib.Root?.Elements("Property")
                .FirstOrDefault(p => (string?)p.Attribute("Name") == "NI.Lib.Description")?.Value;
            if (description is { Length: > 0 })
                verify["descriptionMatches"] =
                    string.Equals(text?.Replace("\r\n", "\n"), description.Replace("\r\n", "\n"), StringComparison.Ordinal);
            verify["members"] = new JsonArray([.. lib.Root!.Descendants("Item")
                .Where(i => (string?)i.Attribute("Type") != "Folder")
                .Select(i => (JsonNode)((string?)i.Attribute("Name") ?? ""))]);
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException)
        {
            verify["problem"] = e.Message;
        }
        try
        {
            var name = Path.GetFileName(library);
            verify["listedInProject"] = XDocument.Load(project).Descendants("Item").Any(i =>
                (string?)i.Attribute("Type") == "Library" &&
                string.Equals((string?)i.Attribute("Name"), name, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException)
        {
            verify["projectProblem"] = e.Message;
        }
        return verify;
    }

    private static JsonNode? Read(string answer)
    {
        try { return JsonNode.Parse(answer); }
        catch (JsonException) { return JsonValue.Create(answer); }
    }

    private static JsonObject? Values(string answer) => (Read(answer) as JsonObject)?["values"] as JsonObject;

    private static int? ErrorCode(JsonObject? values)
    {
        if ((values?["error out"] as JsonObject)?["xml"]?.GetValue<string>() is not { } xml) return null;
        var match = Regex.Match(xml, "<Name>code</Name>\\s*<Val>(-?\\d+)</Val>");
        return match.Success && int.TryParse(match.Groups[1].Value, out var code) ? code : null;
    }
}
