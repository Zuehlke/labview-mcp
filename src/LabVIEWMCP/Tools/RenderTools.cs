using System.ComponentModel;
using System.Text.Json.Nodes;
using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Lvai;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Rendering a VI's block diagram to PNG, for SEVERAL VIs in one call.
///
/// WHY IT EXISTS, and the number is the whole argument. Nothing programmatic can see whether a
/// diagram comment reads well - measured three times on 2026-09-08, the render was the only check
/// that caught a clipped caption, an obscured Case selector, and a comment pushed off the visible
/// diagram, all of which had passed validation, rebuild, export, link check and a run. So looking
/// is mandatory, and it was costing more than the work it verified: in one agent run that built
/// three small VIs, driving the print helper by hand took 7 <c>lvai_run_vi_and_read_values</c>
/// calls plus 3 <c>mkdir</c> calls - and that run spent 1000 s of wall clock against 120 s inside
/// its tools, so a round trip is worth about 9.8 s and those 10 calls were about 100 s of pure
/// latency.
///
/// TWO TRAPS ARE ENCODED HERE rather than left to be rediscovered. The image directory MUST EXIST
/// - LabVIEW answers <c>Error 118</c> and creates nothing - so this creates it. And the helper's
/// own return value is unusable, exactly as in <see cref="IconTools"/>: RunVIAsTopLevel cannot
/// marshal an int32 indicator back, so the verdict comes from the PNG files that appeared during
/// the call, never from <c>errorCode</c>.
///
/// The image FILE NAMES come from the HTML file's base name, not the VI's: LabVIEW writes
/// <c>&lt;base&gt;d.png</c> for the top-level diagram and <c>&lt;base&gt;d1..dN.png</c> one per HIDDEN
/// frame of the whole VI (docs/diagram-comments.md, "Which image shows which frame"). That is why each VI gets its own HTML base here - a shared one would have the VIs
/// overwrite each other's pictures.
/// </summary>
[McpServerToolType]
internal sealed class RenderTools(LvaiConnection connection)
{
    /// <summary>Name of the helper's AIXML source inside the scripts folder.</summary>
    internal const string HelperAixmlFileName = "lvdoc_print.xml";

    [McpServerTool(Name = "lvai_render_diagrams", Destructive = false, OpenWorld = true,
                   Title = "Render VI block diagrams to PNG")]
    [Description("""
        Inspect: render the BLOCK DIAGRAM of one or more VIs to PNG (LabVIEW's Print.VI To HTML)
        and list the image files per VI - then READ them. Several VIs in ONE call. The only check
        that sees a clipped comment, a comment on the wrong node, or a dynamic event wire not drawn.
        The verdict is `rendered` per VI (from the PNGs that appeared), NOT errorCode - a good render
        can report 91. `diagrams`: the top-level diagram first, then one image per HIDDEN frame of
        any structure, numbered depth first over the whole VI. `frames` says which frame each image
        shows (`shows`, `in`), and `shownFrames` where each structure's visible frame is drawn - it
        has no image of its own, it is inside the image around it.
        It LOADS each VI into LabVIEW: do any pylabview edit (pylv_apply) BEFORE rendering, never
        after, or LabVIEW keeps serving the copy it loaded.
        """)]
    public async Task<string> RenderDiagramsAsync(
        [Description("""
            The VIs to render, ONE ABSOLUTE PATH PER LINE (plain text, not JSON).
            """)]
        string viPaths,
        [Description("""
            Directory for the HTML and PNG output, created if missing (default: a per-user temp
            directory).
            """)]
        string? outputDirectory = null,
        [Description("Where to keep the generated helper VI (default: a per-user cache directory)")]
        string? helperViPath = null,
        [Description("The helper's AIXML source (default: lvdoc_print.xml in scriptsDirectory)")]
        string? helperAixmlPath = null,
        [Description("Regenerate the helper VI even when it already exists")]
        bool regenerateHelper = false,
        [Description("Local budget in seconds, per VI")]
        int timeoutSeconds = 300,
        [Description(AixmlBackend.ParameterDescription + """
             On pylabview the helper arguments are unused and LabVIEW must already be running.
            """)]
        string? backend = null,
        CancellationToken ct = default)
    {
        if (!AixmlBackend.TryResolve(backend, "lvai_render_diagrams", out var choice, out var badBackend))
            return AixmlBackend.Refusal(badBackend);
        return AixmlBackend.Named(await RenderDiagramsCoreAsync(viPaths, outputDirectory, helperViPath,
            helperAixmlPath, regenerateHelper, timeoutSeconds, choice, ct), choice);
    }

    private async Task<string> RenderDiagramsCoreAsync(
        string viPaths, string? outputDirectory, string? helperViPath, string? helperAixmlPath,
        bool regenerateHelper, int timeoutSeconds, AixmlBackend.Choice choice, CancellationToken ct)
    {
        var targets = viPaths
            .Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToArray();

        if (targets.Length == 0)
            return Json.Error("badArguments",
                "viPaths was empty. Pass one absolute .vi path per line.",
                new { viPaths });

        if (targets.FirstOrDefault(t => !File.Exists(t)) is { } missing)
            return Json.Error("viNotFound",
                $"No file at '{missing}'. Every path is checked before LabVIEW is asked to " +
                "render anything, so a typo costs a message rather than a half-finished set.",
                new { missing, requested = targets.Length });

        if (choice.Name == AixmlBackend.PyLabview)
        {
            var renders = Path.GetFullPath(outputDirectory ?? DefaultOutputDirectory());
            Directory.CreateDirectory(renders);
            return await RenderOverComAllAsync(targets, renders, timeoutSeconds, ct);
        }

        var aixml = helperAixmlPath ?? DefaultHelperAixmlPath()
            ?? throw new FileNotFoundException(
                "The helper's AIXML source could not be located: no scripts folder next to the " +
                "exe (lvai_status reports it as scriptsDirectory). Pass helperAixmlPath " +
                $"explicitly, pointing at {HelperAixmlFileName}.");
        if (!File.Exists(aixml))
            throw new FileNotFoundException($"No helper AIXML at '{aixml}'.", aixml);

        var outputs = Path.GetFullPath(outputDirectory ?? DefaultOutputDirectory());
        Directory.CreateDirectory(outputs);

        var helperVi = Path.GetFullPath(helperViPath ?? DefaultHelperViPath());
        if (Path.GetDirectoryName(helperVi) is { Length: > 0 } helperDirectory)
            Directory.CreateDirectory(helperDirectory);

        var helperGenerated = false;
        if (regenerateHelper || !File.Exists(helperVi))
        {
            if (await GenerateHelperAsync(aixml, helperVi, timeoutSeconds, ct: ct)
                is { } generationFailure) return generationFailure;
            helperGenerated = true;
        }

        var results = new JsonArray();
        var renderedCount = 0;
        var basesUsed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var toLabel = new List<(JsonObject Entry, string ViPath, List<string> Diagrams)>();

        foreach (var target in targets)
        {
            var viPath = Path.GetFullPath(target);
            // The HTML base name decides the PNG names, so it has to be unique per VI and free
            // of characters LabVIEW strips. Spaces are the common case: "Clamp Array.vi" would
            // otherwise collide with anything else whose name differs only by them.
            // AND UNIQUE WITHIN THE CALL: two VIs of one file name from two folders - the main VI
            // of three builds, measured 2026-09-25 - got one base, the later render overwrote the
            // earlier PNGs, and all three answered `rendered: true` pointing at the same picture.
            var htmlBase = UniqueBase(SafeBaseName(Path.GetFileNameWithoutExtension(viPath)), basesUsed);
            var htmlPath = Path.Combine(outputs, htmlBase + ".html");

            var startedUtc = DateTime.UtcNow;

            var request = new RunVIAsTopLevelRequest { ViPath = helperVi };
            request.Inputs["VI Path"] = viPath;
            request.Inputs["HTML File Path"] = htmlPath;
            request.Inputs["Image Directory"] = outputs;

            var response = await connection.InvokeAsync((c, t) =>
                c.RunVIAsTopLevelAsync(request,
                    deadline: Rpc.Deadline(timeoutSeconds), cancellationToken: t).ResponseAsync, ct);

            var diagrams = DiagramImages(outputs, htmlBase, startedUtc);
            var rendered = diagrams.Count > 0;
            if (rendered) renderedCount++;

            var entry = new JsonObject
            {
                ["viPath"] = viPath,
                ["rendered"] = rendered,
                ["htmlPath"] = File.Exists(htmlPath) ? htmlPath : null,
                ["diagrams"] = new JsonArray([.. diagrams.Select(d => JsonValue.Create(d))]),
                ["diagramCount"] = diagrams.Count,
                ["helperErrorCode"] = response.ErrorCode,
            };
            if (rendered) toLabel.Add((entry, viPath, diagrams));

            if (!rendered)
                entry["hint"] =
                    "No diagram PNG appeared during this call. LabVIEW answers Error 118 when the " +
                    "image directory does not exist - this tool creates it, so that is not the " +
                    "cause here; the likelier one is that the VI could not be loaded. Read " +
                    "helperErrorCode's message, and check the VI opens.";

            results.Add(entry);
        }
        await LabelFramesAsync(toLabel, timeoutSeconds, ct);

        return Json.Document(new JsonObject
        {
            // `ok` is every VI rendering, not the helper's errorCode - which is 91 on success.
            ["ok"] = renderedCount == targets.Length,
            ["requested"] = targets.Length,
            ["rendered"] = renderedCount,
            ["failed"] = targets.Length - renderedCount,
            ["outputDirectory"] = outputs,
            ["helperViPath"] = helperVi,
            ["helperAixmlPath"] = Path.GetFullPath(aixml),
            ["helperGenerated"] = helperGenerated,
            ["results"] = results,
            ["note"] =
                FramesNote + " Looking is the only check that sees a clipped or obscured comment. " +
                "errorCode 91 from the helper is the known RunVIAsTopLevel read-back artefact and " +
                "does NOT mean the render failed.",
        });
    }

    /// <summary>
    /// The diagram PNGs LabVIEW wrote for one HTML base, top-level first then one per HIDDEN frame,
    /// in LabVIEW's numbering (<see cref="AttachFrames"/> says which frame each one shows).
    ///
    /// MATCHED BY NAME AND BY WRITE TIME, both deliberately. By name because the same directory
    /// holds every VI's pictures plus a control glyph per data type (cdbl.png, i1dbool.png and so
    /// on), and those are not diagrams. By time because a re-render into a directory that already
    /// holds an older set would otherwise report stale files as this call's output - which is the
    /// same class of mistake as trusting an in-memory copy over the file on disk.
    /// </summary>
    internal static List<string> DiagramImages(string directory, string htmlBase, DateTime startedUtc)
    {
        var found = new List<(int Frame, string Path)>();
        var cutoff = startedUtc.AddSeconds(-2);

        foreach (var file in Directory.EnumerateFiles(directory, htmlBase + "d*.png"))
        {
            if (File.GetLastWriteTimeUtc(file) < cutoff) continue;

            // "<base>d.png" is the top level; "<base>d<N>.png" the N-th hidden frame of the VI,
            // counted depth first over every structure - NOT frame N of a Case structure (issue 195).
            var tail = Path.GetFileNameWithoutExtension(file)[(htmlBase.Length + 1)..];
            if (tail.Length == 0) found.Add((0, file));
            else if (int.TryParse(tail, out var frame)) found.Add((frame + 1, file));
        }

        return [.. found.OrderBy(f => f.Frame).Select(f => f.Path)];
    }

    internal const string FramesNote =
        "The top-level diagram is the FIRST entry of each `diagrams` list; each later one shows a " +
        "HIDDEN frame of a structure, and `frames` names it (`shows`, `in`). A structure's VISIBLE " +
        "frame has no image of its own: `shownFrames` names the image it is drawn in. Read them - " +
        "`rendered: true` says a picture exists, never that the diagram looks right.";

    internal const string FrameScript = "frame_images.py";

    /// <summary>
    /// Which frame each image shows, read from the VI files by scripts\aixml-pylabview\frame_images.py
    /// in ONE call for every rendered VI and written into each entry by <see cref="AttachFrames"/>.
    /// A failure here costs the labels, never the render: the entry then says why it has none
    /// (`framesNotLabelled`).
    /// </summary>
    private static async Task LabelFramesAsync(
        List<(JsonObject Entry, string ViPath, List<string> Diagrams)> rendered, int timeoutSeconds,
        CancellationToken ct)
    {
        if (rendered.Count == 0) return;
        JsonObject? maps = null;
        string? why = null;
        if (PyLabview.Locate() is not { } bundle) why = "the pylabview bundle is not installed";
        else if (StatusTools.ScriptsDirectory() is not { } scripts) why = "no scripts folder beside the exe";
        else
        {
            var run = await BulkTools.RunScriptAsync(bundle, scripts, Path.Combine("aixml-pylabview", FrameScript),
                [.. rendered.Select(r => r.ViPath)], "frameImages", timeoutSeconds, ct);
            try
            {
                maps = run["exitCode"]?.GetValue<int>() == 0
                    ? JsonNode.Parse(run["stdout"]?.GetValue<string>() ?? "") as JsonObject : null;
            }
            catch (System.Text.Json.JsonException) { maps = null; }
            if (maps is null) why = "reading the files failed: " + (run["stderr"]?.GetValue<string>() ?? "no answer");
        }
        foreach (var (entry, viPath, diagrams) in rendered)
            AttachFrames(entry, diagrams, maps?[viPath], why);
    }

    /// <summary>
    /// Puts `frames` (one per image, in `diagrams` order) and `shownFrames` into one VI's entry, from
    /// <paramref name="prediction"/> - frame_images.py's answer for that VI. MEASURED 2026-12-10 on 39
    /// NI examples, 527 frame images, each as wide and as high as the structure it was predicted for:
    /// LabVIEW writes one image per hidden frame, depth first over the heap. Labels are left out,
    /// with the reason, when the file cannot say (an old file that records no shown frame) or when
    /// the count differs from what LabVIEW wrote - no labels rather than wrong ones.
    /// </summary>
    internal static void AttachFrames(JsonObject entry, IReadOnlyList<string> diagrams, JsonNode? prediction,
                                      string? failure = null)
    {
        string why;
        if (prediction is not JsonObject p)
            why = failure ?? "the file was not read";
        else if (p["shownFrameUnknown"]?.GetValue<string>() is { } unknown)
            why = "the file does not record which frame of a structure is shown (" + unknown +
                  "), so the images cannot be told apart";
        else if (p["error"]?.GetValue<string>() is { } error)
            why = "the file could not be read: " + error;
        else if (p["images"] is not JsonArray images)
            why = "the file was not read";
        else if (images.Count != diagrams.Count)
            why = $"LabVIEW wrote {diagrams.Count} diagram images and the file accounts for {images.Count}";
        else
        {
            entry["frames"] = new JsonArray([.. images.Select((img, i) => (JsonNode)Frame(img!, diagrams[i], i))]);
            if (p["shown"] is JsonArray shown && shown.Count > 0)
                entry["shownFrames"] = new JsonArray([.. shown.Select(x => (JsonNode)Shown(x!, diagrams))]);
            return;
        }
        entry["framesNotLabelled"] = why;
    }

    private static JsonObject Frame(JsonNode img, string file, int image)
    {
        var o = new JsonObject { ["image"] = image, ["file"] = file };
        if (image == 0) { o["shows"] = "the top-level diagram"; return o; }
        o["shows"] = Shows(img);
        if (In(img) is { } within) o["in"] = within;
        return o;
    }

    private static JsonObject Shown(JsonNode s, IReadOnlyList<string> diagrams)
    {
        var o = new JsonObject { ["shows"] = Shows(s) };
        if (In(s) is { } within) o["in"] = within;
        var k = s["drawnInImage"]?.GetValue<int>() ?? 0;
        o["drawnInImage"] = k;
        o["drawnInFile"] = k < diagrams.Count ? diagrams[k] : null;
        return o;
    }

    /// <summary>`Case Structure "Flash"`, `Event Structure [3] "Exit": Value Change`, `Stacked Sequence Structure frame 2`.</summary>
    private static string Shows(JsonNode f)
    {
        var kind = f["structure"]?.GetValue<string>() ?? "structure";
        if (f["structureLabel"]?.GetValue<string>() is { Length: > 0 } label) kind += $" ({label})";
        var index = f["frameIndex"]?.GetValue<int>() ?? 0;
        var selector = f["selector"]?.GetValue<string>();
        if (kind.StartsWith("Event", StringComparison.Ordinal)) return $"{kind} [{index}] {selector}".TrimEnd();
        return selector is { Length: > 0 } ? $"{kind} {selector}" : $"{kind} frame {index}";
    }

    /// <summary>The structures around a frame, outermost first, or null at the top level.</summary>
    private static string? In(JsonNode f) =>
        f["path"] is JsonArray path && path.Count > 0
            ? string.Join(" > ", path.Select(x => x!.GetValue<string>()))
            : null;

    /// <summary>
    /// A base name LabVIEW will not alter, so the PNG names are predictable. Anything outside
    /// letters and digits goes, which also collapses the space in "Clamp Array" the way LabVIEW
    /// itself does in its generated image names.
    /// </summary>
    internal static string SafeBaseName(string name)
    {
        var kept = new string([.. name.Where(char.IsLetterOrDigit)]);
        return kept.Length > 0 ? kept : "diagram";
    }

    /// <summary>
    /// <paramref name="candidate"/>, or it with a counter when an earlier VI in the same call
    /// already took it. The counter goes BEFORE LabVIEW's own <c>d</c>/<c>dN</c> suffix, so
    /// <c>ATMMain2d.png</c> can never be read as frame 2 of <c>ATMMain</c>.
    /// </summary>
    internal static string UniqueBase(string candidate, HashSet<string> used)
    {
        var name = candidate;
        for (var n = 2; !used.Add(name); n++) name = $"{candidate}{n}";
        return name;
    }

    /// <summary>
    /// The top-level block diagram's pixel size, from one render into a fresh folder - the
    /// measurement the generators report as `diagramSize`. Null when no picture appeared.
    /// </summary>
    internal async Task<((int Width, int Height)? Size, string? Png)> TopLevelSizeAsync(
        string viPath, int timeoutSeconds, CancellationToken ct)
    {
        var folder = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "diagramsize",
                                  $"{Path.GetFileNameWithoutExtension(viPath)}-{Guid.NewGuid():N}"[..^24]);
        // A measurement must never cost the generation it measures: whatever goes wrong here is an
        // unknown size, reported as one, and never an exception out of the generator.
        try
        {
            var answer = await RenderDiagramsAsync(viPath, outputDirectory: folder,
                                                   timeoutSeconds: timeoutSeconds, ct: ct);
            var png = (JsonNode.Parse(answer)?["results"]?[0]?["diagrams"]?[0])?.GetValue<string>();
            return png is null ? (null, null) : (DiagramSize.PngSize(png), png);
        }
        catch (Exception e) when (e is not OperationCanceledException) { return (null, null); }
    }

    /// <summary>
    /// The same measurement over ActiveX, for the pylabview backend: LabVIEW's own documentation
    /// print, called on the VI directly instead of from a helper NI's service runs. Unknown, never
    /// an exception, for the same reason as above.
    /// </summary>
    internal static async Task<((int Width, int Height)? Size, string? Png)> TopLevelSizeOverComAsync(
        string viPath, int timeoutSeconds, CancellationToken ct)
    {
        var htmlBase = SafeBaseName(Path.GetFileNameWithoutExtension(viPath));
        var folder = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "diagramsize",
                                  $"{htmlBase}-{Guid.NewGuid():N}"[..^24]);
        try
        {
            var (diagrams, _) = await RenderOverComAsync(viPath, folder, htmlBase, timeoutSeconds, ct);
            var png = diagrams.FirstOrDefault();
            return png is null ? (null, null) : (DiagramSize.PngSize(png), png);
        }
        catch (Exception e) when (e is not OperationCanceledException) { return (null, null); }
    }

    /// <summary>
    /// One VI printed by LabVIEW's own Print.VI To HTML over ActiveX into <paramref name="folder"/>
    /// (created first - Error 118 otherwise), and the diagram PNGs this call wrote. The route the
    /// `diagramSize` step and lvai_render_diagrams take on the pylabview backend. A COM refusal is
    /// returned as its kind and text, never thrown, so one VI that will not load does not cost the
    /// others their pictures.
    /// </summary>
    internal static async Task<(List<string> Diagrams, LabViewCom.ComException? Failure)>
        RenderOverComAsync(string viPath, string folder, string htmlBase, int timeoutSeconds,
                           CancellationToken ct, PrintToHtml? print = null)
    {
        Directory.CreateDirectory(folder);
        var started = DateTime.UtcNow;
        LabViewCom.ComException? failure = null;
        try
        {
            await (print ?? LabViewCom.PrintToHtmlAsync)(viPath, Path.Combine(folder, htmlBase + ".html"),
                                                         folder, timeoutSeconds, ct);
        }
        catch (LabViewCom.ComException e) { failure = e; }
        return (DiagramImages(folder, htmlBase, started), failure);
    }

    /// <summary>The shape of <see cref="LabViewCom.PrintToHtmlAsync"/>: VI, HTML file, image folder.</summary>
    internal delegate Task<bool> PrintToHtml(string viPath, string htmlPath, string imageDirectory,
                                             int timeoutSeconds, CancellationToken ct);

    /// <summary>Test seam for the ActiveX print on the pylabview route; null in production.</summary>
    internal PrintToHtml? PrintOverCom { get; init; }

    /// <summary>Test seam for <see cref="LabViewCom.NotReady"/>; null in production.</summary>
    internal Func<string?>? ComNotReady { get; init; }

    /// <summary>
    /// lvai_render_diagrams on the pylabview backend: every VI printed over ActiveX, nothing
    /// through NI's service - no helper VI to build, none to run. The answer keeps the gRPC
    /// route's shape (`ok`, `results`, `diagrams` per VI) so a reader parses both alike; what
    /// differs is named. LabVIEW must already be running: this route never starts it.
    /// </summary>
    private async Task<string> RenderOverComAllAsync(
        string[] targets, string outputs, int timeoutSeconds, CancellationToken ct)
    {
        if ((ComNotReady ?? LabViewCom.NotReady)() is { } notReady)
            return Json.Error("labviewNotRunning", notReady, new { requested = targets.Length });

        var results = new JsonArray();
        var renderedCount = 0;
        var basesUsed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var toLabel = new List<(JsonObject Entry, string ViPath, List<string> Diagrams)>();
        foreach (var target in targets)
        {
            var viPath = Path.GetFullPath(target);
            var htmlBase = UniqueBase(SafeBaseName(Path.GetFileNameWithoutExtension(viPath)), basesUsed);
            var htmlPath = Path.Combine(outputs, htmlBase + ".html");

            // A render once KILLED LabVIEW 2025 (bug report of 2026-10-12) and the generator
            // answered "could not be rendered" - so the process table is asked before and after.
            var running = LabViewCom.RunningPids();
            var (diagrams, failure) = await RenderOverComAsync(viPath, outputs, htmlBase,
                                                               timeoutSeconds, ct, PrintOverCom);
            var rendered = diagrams.Count > 0;
            if (rendered) renderedCount++;

            var entry = new JsonObject
            {
                ["viPath"] = viPath,
                ["rendered"] = rendered,
                ["htmlPath"] = File.Exists(htmlPath) ? htmlPath : null,
                ["diagrams"] = new JsonArray([.. diagrams.Select(d => JsonValue.Create(d))]),
                ["diagramCount"] = diagrams.Count,
            };
            if (rendered) toLabel.Add((entry, viPath, diagrams));
            if (failure is not null)
            {
                entry["errorKind"] = failure.Kind;
                entry["error"] = failure.Message;
            }
            if (!rendered && LabViewCom.AnyGone(running))
            {
                entry["labviewDied"] = true;
                entry["hint"] = "LABVIEW DIED DURING THIS RENDER - a LabVIEW process that ran " +
                                "before it is gone. Start LabVIEW again before any later call; its " +
                                "log (%TEMP%\\LabVIEW_*_cur.txt) is overwritten on the next start - " +
                                "copy it first.";
            }
            else if (!rendered)
                entry["hint"] = failure is not null
                    ? "LabVIEW refused the print - error above. A VI LabVIEW cannot open is the " +
                      "likeliest cause; lvai_exec_state says whether it loads."
                    : "No diagram PNG appeared, and LabVIEW raised no error. Check the VI opens.";
            results.Add(entry);
        }
        await LabelFramesAsync(toLabel, timeoutSeconds, ct);

        return Json.Document(new JsonObject
        {
            ["ok"] = renderedCount == targets.Length,
            ["requested"] = targets.Length,
            ["rendered"] = renderedCount,
            ["failed"] = targets.Length - renderedCount,
            ["outputDirectory"] = outputs,
            ["renderedBy"] = "LabVIEW's Print.VI To HTML over ActiveX, format Standard - no helper " +
                             "VI and no NI service",
            ["results"] = results,
            ["note"] =
                FramesNote + " The helper arguments are not used on this backend.",
        });
    }

    /// <summary>
    /// Generate the helper VI from its AIXML. Validated first - the shipped file is known-good
    /// but it is a plain file a user can edit, and validation is the cheap failure path.
    /// </summary>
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

        if (generation.ErrorCode != 0)
            return Json.Error("helperGenerationFailed",
                $"The helper VI could not be generated: {generation.ErrorMessage}",
                new { helperViPath = helperVi, errorCode = generation.ErrorCode });

        return null;
    }

    private static string? DefaultHelperAixmlPath() =>
        StatusTools.ScriptsDirectory() is { } scripts
            ? Path.Combine(scripts, HelperAixmlFileName)
            : null;

    private static string DefaultHelperViPath() =>
        Path.Combine(AixmlBackend.HelperFolder(), "lvdoc_print.vi");

    private static string DefaultOutputDirectory() =>
        Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "renders");
}
