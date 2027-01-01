using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>Read-only introspection: describe VIs and projects, query the info cache.</summary>
[McpServerToolType]
internal sealed class InspectTools
{
    [McpServerTool(Name = "lvai_describe_vi", ReadOnly = true, Title = "Describe a VI")]
    [Description("""
        Inspect: a JSON description of a VI - its description, controls and indicators, subVI
        list, owning project and its AIXML (diagram included) under 'viXml'. TO READ
        CODE, PREFER lvai_convert_vi_to_aixml: the same AIXML without this envelope. Cap the payload with maxContentChars. The VI need not be open; a first
        touch of a class member can take minutes - raise timeoutSeconds rather than conclude
        something is broken. Read from the FILE, with no running LabVIEW; viImage stays empty, and
        `booleanActions` names the latched and the switch boolean controls (`Cluster.Element`
        inside a cluster).
        """)]
    public async Task<string> DescribeViAsync(
        [Description(@"Absolute path to the .vi file, e.g. C:\path\To\My.vi")] string viPath,
        [Description("Max stream messages to collect")] int maxMessages = 10,
        [Description("Local budget in seconds")] int timeoutSeconds = 120,
        [Description("Truncate each message's infoJson to this many characters (0 = unlimited)")]
        int maxContentChars = 0,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(async () =>
        {
            if (!File.Exists(viPath))
                return Json.Error("viNotFound", $"No file at '{viPath}'.", new { viPath });
            var (aixml, code, message) = await BackendRoute.ExportAsync(
                viPath, "describe-vi", timeoutSeconds, ct);
            return FileDescriptions.Envelope(
                FileDescriptions.DescribeVi(viPath, aixml, code, aixml is null ? message : ""),
                maxMessages, maxContentChars);
        }));

    [McpServerTool(Name = "lvai_vi_terminals", ReadOnly = true,
                   Title = "Terminal names a Call to this VI needs")]
    [Description("""
        Inspect: the exact terminal names, types and conIdx of a VI, and a ready-to-paste `<Call>`
        for it. Use it after lvai_palette_index found a target - terminal names are literal and
        not derivable (`delimiter (\\t)`, two spaces in `max characters/row  (no limit\3A0)`).
        A POLYMORPHIC VI lists every instance with its own Call: the wrapper name goes in
        `target`, the instance name in `instance`.
        AN INSTALLED VI IS NAMED, NOT SEARCHED FOR: give what lvai_palette_index printed
        (`Search and Replace Pattern.vi`, `NI_AALPro.lvlib:FFT.vi`, `IMAQ Create`) and the answer
        says its file and its qualified target. Never grep vi.lib for it. Your own VI needs its
        path. A VI inside an `.llb` container file is read too - `...\task.llb\DAQmx Clear Task.vi`.
        Read-only; it does not block a later lvai_convert_aixml_to_vi of the path. Installation VIs
        come from the export cache (the last line says from where); `refresh` re-exports. For the
        VIs of a build contract, lvai_check_build_contract callSkeletonsFor answers without an
        export. A whole API at once: export an NI example that calls it (lvai_example_index).
        """)]
    public async Task<string> ViTerminalsAsync(
        [Description(@"Absolute path to the .vi whose terminals you need, or the NAME of an installed one " +
                     "as lvai_palette_index prints it")] string viPath,
        [Description("Re-export even when a cached export exists")] bool refresh = false,
        [Description("Local budget in seconds")] int timeoutSeconds = 180,
        CancellationToken ct = default) =>
        AixmlBackend.Named(await ViTerminalsCoreAsync(viPath, refresh, timeoutSeconds, ct),
                           AixmlBackend.Current);

    /// <summary>
    /// The body of <see cref="ViTerminalsAsync"/>: the export is the READER's - the Caraya agent's
    /// two terminal lookups were the calls that kept a "pylabview" build from being NI-free
    /// (2026-10-12).
    /// </summary>
    private static async Task<string> ViTerminalsCoreAsync(string viPath, bool refresh, int timeoutSeconds,
                                                            CancellationToken ct) =>
        await Rpc.GuardAsync(async () =>
        {
            // A NAME instead of a path: the palette index prints names, and this tool wanted paths, so an
            // agent looked for the file by shell - 2:01 min of grep over vi.lib at the end of a Boiler build
            // (2027-01-01, docs/cold-build-three-apps-1.md §6). Resolved as a Call of that name is.
            var found = "";
            if (InstalledName(viPath) is { } name)
            {
                if (AixmlComposer.Locate(out var notThere) is not { } at)
                    return Json.Error("backendNotAvailable", notThere, new { viPath });
                var vi = await AixmlComposer.FindAsync(at, name, timeoutSeconds, ct);
                if (vi.Path is null)
                    return Json.Error("viNameNotFound",
                        $"{vi.Error}." + (vi.Similar.Length > 0
                            ? " `similar` holds the names with the same words: call again with one of them."
                            : " Look it up with lvai_palette_index, fewer words match more. A built-in function is a " +
                              "`Node`, not a VI: lvai_aixml_reference node=<name> has its terminals. Do not search " +
                              "the LabVIEW folder by shell.") +
                        " A VI of your own project is given by its path.",
                        new { name, similar = vi.Similar });
                found = $"File: {vi.Path}{Environment.NewLine}Call target: {vi.Target}{Environment.NewLine}" +
                        (vi.Others.Length == 0 ? "" :
                            "Other files of this name, NOT this target: " +
                            string.Join("; ", vi.Others) + Environment.NewLine) + Environment.NewLine;
                viPath = vi.Path;
            }

            // A path THROUGH an .llb container file is a VI too - the reader reads its member
            // (LlbPath), so only a path that is neither is refused here.
            if (!LlbPath.Exists(viPath))
                throw new FileNotFoundException($"No VI at '{viPath}'.", viPath);

            var read = await ReadTerminalsAsync(viPath, refresh, timeoutSeconds, ct);
            if (read.Parsed is not { } parsed) return read.Error!;

            // A childless <VI> is the documented silent failure: the diagram was withheld, not
            // absent. Saying "0 terminals" here would be the empty answer this tool exists to
            // prevent.
            if (parsed.Inputs.Count == 0 && parsed.Outputs.Count == 0 && parsed.Instances.Count == 0)
                return Json.Error("noTerminalsFound",
                    $"'{parsed.ViName}' exported with no controls, indicators or instances. For a " +
                    "200-byte export that means the diagram was not readable - password-protected " +
                    "or otherwise withheld - not that the VI has no terminals.",
                    new { viPath, viName = parsed.ViName, xmlBytes = read.XmlBytes });

            return found + ViTerminals.Render(parsed) + Environment.NewLine + Environment.NewLine +
                   read.Provenance;
        });

    /// <summary>
    /// The `Call` target when <paramref name="asked"/> is a name and not a path - no folder in it and no file
    /// at hand - with an export's `\3A` read as the colon it stands for; else null.
    /// </summary>
    internal static string? InstalledName(string asked)
    {
        var name = asked.Trim().Replace(@"\3A", ":", StringComparison.OrdinalIgnoreCase);
        return name.Length == 0 || name.AsSpan().IndexOfAny('\\', '/') >= 0 || Path.IsPathRooted(name) ||
               LlbPath.Exists(asked)
            ? null
            : name;
    }

    /// <summary>What <see cref="ReadTerminalsAsync"/> found: the parsed export, or the error answer.</summary>
    internal sealed record TerminalRead(ViTerminals.Result? Parsed, string? Error, string Provenance, int XmlBytes)
    {
        public static TerminalRead Failed(string error) => new(null, error, "", 0);
    }

    /// <summary>
    /// A VI's export, parsed for its terminals, through the export cache -
    /// the read behind <c>lvai_vi_terminals</c>, shared with <c>lvai_check_build_contract</c> so
    /// the two cannot come to read a pane differently. The caller checks that the path exists.
    /// </summary>
    internal static async Task<TerminalRead> ReadTerminalsAsync(string viPath,
        bool refresh, int timeoutSeconds, CancellationToken ct)
    {
        // Keep transient exports under the cache root and give each read its own file.
        var folder = CacheDirectory.Scratch;
        Directory.CreateDirectory(folder);
        var scratch = Path.Combine(folder, $"terminals-{Guid.NewGuid():N}.xml");
        var keep = false;

        try
        {
            // The reader goes through the cache too since 2026-10-15, under its own key
            // (CachedReader): NI's cached export first, then its own, then a fresh read.
            // Where the export came from is said in the caller's words: three VI-generator runs
            // reported a hit and a fresh export looking identical.
            if (AixmlComposer.Locate(out var missing) is not { } setup)
                return TerminalRead.Failed(Json.Error("backendNotAvailable", missing, new { viPath }));

            var cached = await CachedReader.ReadAsync(setup, viPath, scratch, timeoutSeconds, ct,
                                                      refresh);
            var read = cached.Result;
            if (!read.Written)
                return TerminalRead.Failed(Json.Error("exportFailed",
                    $"vi2aixml.py could not read '{viPath}': {read.Message}",
                    new { viPath, readerExitCode = read.ExitCode }));

            // whose export it is, then where it came from - each said once
            var provenance = cached.ServedFrom == AixmlBackend.Grpc
                ? cached.Note
                : CachedReader.ReaderProvenance + " " + cached.Note;

            // The reader writes the file; the content is not on the result.
            var xml = File.Exists(scratch) ? await File.ReadAllTextAsync(scratch, ct) : null;

            var parsed = ViTerminals.Parse(xml);
            if (parsed is null)
            {
                // the answer names the file, so an unreadable one stays for inspection
                keep = xml is not null;
                return TerminalRead.Failed(Json.Error("exportUnreadable",
                    "The export reported success but no readable AIXML was written.",
                    new { viPath, exportPath = keep ? scratch : null, xmlBytes = xml?.Length ?? 0 }));
            }

            return new TerminalRead(parsed, null, provenance, xml?.Length ?? 0);
        }
        finally
        {
            if (!keep)
                try { File.Delete(scratch); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    [McpServerTool(Name = "lvai_describe_project", ReadOnly = true, Title = "Describe a LabVIEW project")]
    [Description("""
        Inspect: a JSON description of a .lvproj - items, hierarchy, targets, libraries, classes.
        Use it before describing individual VIs to see what a project contains. `saveVersion` is the
        version the project pins (NI.LV.All.SaveVersion, e.g. "21.0") or "Editor version";
        `projectFileSavedBy` the LabVIEW that last saved the file. Read from the .lvproj and its
        .lvlib files in NI's shape, with no running LabVIEW; a target's address stays empty.
        """)]
    public async Task<string> DescribeProjectAsync(
        [Description(@"Absolute path to the .lvproj file")] string projectPath,
        [Description("Max stream messages to collect")] int maxMessages = 10,
        [Description("Local budget in seconds")] int timeoutSeconds = 120,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(() =>
            Task.FromResult(WithSaveVersion(DescribeProjectCore(projectPath, maxMessages),
                                            projectPath))));

    /// <summary>
    /// The project's save version, added to the description: what it pins with
    /// NI.LV.All.SaveVersion ("21.0") or "Editor version", and the LabVIEW that last saved the file.
    /// Both field reports kept projects for an older LabVIEW, and no tool said so.
    /// </summary>
    internal static string WithSaveVersion(string answer, string projectPath)
    {
        if (!File.Exists(projectPath)) return answer;
        try
        {
            if (JsonNode.Parse(answer) is not JsonObject o) return answer;
            o["saveVersion"] = SaveVersions.Pinned(projectPath) ?? "Editor version";
            o["projectFileSavedBy"] = SaveVersions.Of(projectPath);
            return Json.Document(o);
        }
        catch (JsonException) { return answer; }
    }

    private static string DescribeProjectCore(string projectPath, int maxMessages)
    {
        return File.Exists(projectPath)
            ? FileDescriptions.Envelope(FileDescriptions.DescribeProject(projectPath), maxMessages)
            : Json.Error("fileNotFound", $"No .lvproj at '{projectPath}'.", new { projectPath });
    }
}
