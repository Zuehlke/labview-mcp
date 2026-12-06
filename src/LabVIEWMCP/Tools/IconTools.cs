using System.Buffers.Binary;
using System.ComponentModel;
using System.Text.Json.Nodes;
using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Lvai;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Setting a VI's icon - the first capability here that is COMPOSED rather than a thin wrapper
/// over one RPC. AIXML cannot carry an icon ("VI icon graphics" is on NI's not-supported list),
/// so this generates the VI Server helper from scripts\lvdoc_set_icon.xml, runs it, and then
/// verifies the outcome from the filesystem - because the helper's own return value is
/// unusable: RunVIAsTopLevel cannot marshal its indicators back and reports errorCode 91
/// after the VI has already done its work. The recipe and the measurements behind it are in
/// docs/vi-server-reference.md, "Writing back: setting a VI's icon".
/// </summary>
[McpServerToolType]
internal sealed class IconTools(LvaiConnection connection)
{
    /// <summary>Name of the helper's AIXML source inside the scripts folder.</summary>
    internal const string HelperAixmlFileName = "lvdoc_set_icon.xml";

    [McpServerTool(Name = "lvai_set_vi_icon", Destructive = true, OpenWorld = true,
                   Title = "Set a VI's icon from an image file")]
    [Description("""
        Icon: set the 32x32 icon of an EXISTING .vi and save it in place - AIXML cannot carry an
        icon. MUTATING. Pass line1/line2/line3 to have the icon DRAWN here (banner plus two lines,
        5 characters each) - prefer that over drawing a PNG yourself - or iconImagePath for your
        own 32x32 PNG.
        CALL IT LAST: regenerating a VI from AIXML destroys its icon, so re-apply after every
        regeneration. Setting an icon leaves nothing in memory.
        `ok` is `verified` (the icon read back out of the VI); errorCode 91 on success is dropped,
        an unexpected runner code is kept under `runnerErrorCode`.
        It FLATTENS the icon editor's layers into pixels. To refresh only the class/library
        TEMPLATE while keeping the VI's own layer, pass keepOwnLayer instead of an image.
        Several VIs in one call: iconsJson; the answer carries `failed`, and `results` a failed VI's
        whole answer and a verified one's verdict (verbose keeps all). For a class or library icon
        pushed onto members, lvai_set_owner_icon.
        """)]
    public async Task<string> SetViIconAsync(
        [Description(@"Absolute path to the .vi whose icon is replaced - it is saved in place. Optional when iconsJson is given.")]
        string? viPath = null,
        [Description("""
            Absolute path to a ready-made 32x32 PNG; wins over the lines if both are given.
            """)]
        string? iconImagePath = null,
        [Description("Where to write the icon read back out of the VI; defaults to a temp file, directory created.")]
        string? readBackPath = null,
        [Description("Where to keep the generated helper VI; defaults to a per-user cache directory.")]
        string? helperViPath = null,
        [Description("The helper's AIXML source; defaults to lvdoc_set_icon.xml in lvai_status's scriptsDirectory.")]
        string? helperAixmlPath = null,
        [Description("Regenerate the helper VI even when it already exists")]
        bool regenerateHelper = false,
        [Description("""
            Banner text of a drawn icon, e.g. "DAQ": up to 5 characters of A-Z, 0-9, space and
            - . / : + # (lowercase is upper-cased; anything else is reported).
            """)]
        string? line1 = null,
        [Description("Second line of a drawn icon, under the banner. Up to 5 characters")]
        string? line2 = null,
        [Description("Third line of a drawn icon. Up to 5 characters")]
        string? line3 = null,
        [Description("""
            Banner colour as RRGGBB or #RRGGBB, default 006699. LabVIEW stores web-safe colours
            only; another reads back changed and is reported in warnings.
            """)]
        string? bannerColor = null,
        [Description(@"Body background of a drawn icon as RRGGBB. Defaults to white FFFFFF")]
        string? backgroundColor = null,
        [Description(@"1 px frame of a drawn icon as RRGGBB. Defaults to black 000000")]
        string? borderColor = null,
        [Description("Local budget in seconds")] int timeoutSeconds = 300,
        [Description("""
            Keep the VI's own icon layer and re-apply only its class/library TEMPLATE (no image, no
            lines with it); the project must be CLOSED. Judge the call by iconLayersAfter,
            templateMissing and pixelsChangedOutsideTemplate - an editable-text own layer is untested.
            """)]
        bool keepOwnLayer = false,
        [Description("""
            With keepOwnLayer: the template's .lvclass/.lvlib; defaults to the owner listing the VI
            in its folder or up to three above.
            """)]
        string? ownerPath = null,
        CancellationToken ct = default,
        [Description(AixmlBackend.RouteParameterDescription)] string? backend = null,
        [Description("""
            JSON array for several VIs: [{"viPath":"...","line1":"...","line2":"...","line3":"...",
            "iconImagePath":"..."}]. viPath required; missing keys fall back to this call's
            parameters; an unknown key is refused.
            """)]
        string? iconsJson = null,
        [Description("With iconsJson: keep every VI's whole answer under `results`; by default only a failed VI's.")]
        bool verbose = false,
        [Description("""
            Omit it: write the icon into the VI file with no LabVIEW - the pinned save version is
            kept; a VI LabVIEW holds in memory goes to LabVIEW's route (`fileRouteSkipped`), which
            saves in the running version. "file": that route only, a held VI refused (viInMemory).
            "labview": Set VI Icon through LabVIEW. keepOwnLayer is always LabVIEW.
            """)]
        string? route = null) =>
        await Rpc.GuardAsync(async () =>
        {
            if (iconsJson is { Length: > 0 })
                return await SetManyAsync(iconsJson, viPath, iconImagePath, line1, line2, line3,
                    entry => SetViIconAsync(entry.ViPath, entry.IconImagePath, readBackPath, helperViPath,
                        helperAixmlPath, regenerateHelper, entry.Line1, entry.Line2, entry.Line3,
                        bannerColor, backgroundColor, borderColor, timeoutSeconds, keepOwnLayer,
                        ownerPath, ct, backend, route: route), verbose);
            if (viPath is not { Length: > 0 })
                return BatchAnswer.NothingAsked("lvai_set_vi_icon", "viPath", "iconsJson");

            if (route is { Length: > 0 } && route != FileRoute && route != LabViewRoute)
                return Json.Error("badArguments", $"route '{route}' is not known: \"{FileRoute}\" (default) or \"{LabViewRoute}\".");
            if (!AixmlBackend.TryResolve(backend, "lvai_set_vi_icon", out var choice, out var badBackend))
                return AixmlBackend.Refusal(badBackend);
            if (!File.Exists(viPath))
                throw new FileNotFoundException($"No VI at '{viPath}'.", viPath);

            // KEEPING THE OWN LAYER MEANS SETTING NO PIXELS AT ALL - an image or lines would be the
            // very flattening keepOwnLayer exists to avoid, so the combination is refused rather
            // than one half silently ignored.
            if (keepOwnLayer)
            {
                if (iconImagePath is { Length: > 0 } || HasAnyLine(line1, line2, line3))
                    return Json.Error("conflictingArguments",
                        "keepOwnLayer re-applies only the class or library template and sets no pixels; " +
                        "iconImagePath and line1/line2/line3 set the VI's pixels and flatten its layers. " +
                        "Pass one or the other.");
                return await BackendRoute.WithBackendAsync(choice.Name, "lvai_set_vi_icon", () => new OwnerIconTools(connection).ReapplyTemplateAsync(
                    viPath, ownerPath, readBackPath,
                    helperViPath is { Length: > 0 } ? Path.GetDirectoryName(Path.GetFullPath(helperViPath)) : null,
                    regenerateHelper, timeoutSeconds, ct));
            }
            if (ownerPath is { Length: > 0 })
                return Json.Error("badArguments",
                    "ownerPath is only used with keepOwnLayer: true. Setting an icon from an image or " +
                    "lines needs no owner.");

            // Notes gathered while working out the image, folded into `warnings` further down.
            // They are warnings, never errors: a cut line or an undrawable character still
            // produces a usable icon, and failing the whole call over one would be worse.
            var imageNotes = new List<string>();
            var iconRendered = false;

            if (iconImagePath is { Length: > 0 })
            {
                if (!File.Exists(iconImagePath))
                    throw new FileNotFoundException($"No icon image at '{iconImagePath}'.", iconImagePath);
                if (HasAnyLine(line1, line2, line3))
                    imageNotes.Add("Both iconImagePath and line1/line2/line3 were given. The file was " +
                                   "used and the lines were ignored.");
            }
            else if (HasAnyLine(line1, line2, line3))
            {
                var banner = Colour(bannerColor, NiBlue, nameof(bannerColor), imageNotes);
                var background = Colour(backgroundColor, White, nameof(backgroundColor), imageNotes);
                var border = Colour(borderColor, Black, nameof(borderColor), imageNotes);

                foreach (var (line, name) in new[]
                         { (line1, nameof(line1)), (line2, nameof(line2)), (line3, nameof(line3)) })
                    NoteLineProblems(line, name, imageNotes);

                iconImagePath = Path.GetFullPath(DefaultRenderedIconPath(viPath));
                EnsureDirectoryOf(iconImagePath);
                await File.WriteAllBytesAsync(iconImagePath,
                    IconImage.Render(line1, line2, line3, banner, background, border,
                                     IconImage.ReadableOn(banner), IconImage.ReadableOn(background)),
                    ct);
                iconRendered = true;
            }
            else
            {
                throw new ArgumentException(
                    "Nothing to apply: pass line1 (and optionally line2/line3) to have a 32x32 icon " +
                    "drawn here, or iconImagePath to use your own image. Drawing is cheaper - " +
                    "producing the PNG yourself costs an extra tool call and about 12 s.",
                    nameof(line1));
            }

            // A VI LabVIEW holds goes to LabVIEW's route unless route "file" was asked for, as the
            // layout's file route does: the default refused it until 2026-12-06, and every icon
            // lvai_create_accessors set (through DefaultIcon, with the project holding the new
            // accessors) answered viInMemory and stayed unset.
            JsonObject? skipped = null;
            if (route is null or FileRoute)
            {
                var inFile = await SetIconInFileAsync(viPath, iconImagePath, readBackPath, imageNotes,
                                                      iconRendered, timeoutSeconds, ct);
                if (route == FileRoute || !HeldInMemory(inFile, out var held)) return inFile;
                skipped = new JsonObject { ["reason"] = "viInMemory", ["detail"] = held };
            }
            string Skipped(string answer)
            {
                if (skipped is null || JsonNode.Parse(answer) is not JsonObject o) return answer;
                o["route"] = LabViewRoute;
                o["fileRouteSkipped"] = skipped.DeepClone();
                return Json.Document(o);
            }

            var aixml = helperAixmlPath ?? DefaultHelperAixmlPath()
                ?? throw new FileNotFoundException(
                    $"The helper's AIXML source could not be located: no scripts folder next to " +
                    $"the exe (lvai_status reports it as scriptsDirectory). Pass helperAixmlPath " +
                    $"explicitly, pointing at {HelperAixmlFileName}.");
            if (!File.Exists(aixml))
                throw new FileNotFoundException($"No helper AIXML at '{aixml}'.", aixml);

            if (choice.Name == AixmlBackend.PyLabview)
                return Skipped(AixmlTools.WithBackend(
                    await SetIconOverComAsync(viPath, iconImagePath, readBackPath, imageNotes,
                                              iconRendered, timeoutSeconds, ct), choice));

            var helperVi = Path.GetFullPath(helperViPath ?? DefaultHelperViPath());
            var readBack = Path.GetFullPath(readBackPath ?? DefaultReadBackPath(viPath));
            EnsureDirectoryOf(helperVi);
            EnsureDirectoryOf(readBack);

            var helperGenerated = false;
            if (regenerateHelper || !File.Exists(helperVi))
            {
                if (await GenerateHelperAsync(aixml, helperVi, timeoutSeconds, ct: ct)
                    is { } generationFailure) return generationFailure;
                helperGenerated = true;
            }

            var viBefore = Snapshot(viPath);
            var runStartedUtc = DateTime.UtcNow;

            var request = new RunVIAsTopLevelRequest { ViPath = helperVi };
            request.Inputs["VI Path"] = Path.GetFullPath(viPath);
            request.Inputs["Icon File Path"] = Path.GetFullPath(iconImagePath);
            request.Inputs["Read Back Path"] = readBack;

            var response = await connection.InvokeAsync((c, t) =>
                c.RunVIAsTopLevelAsync(request,
                    deadline: Rpc.Deadline(timeoutSeconds), cancellationToken: t).ResponseAsync, ct);

            var viAfter = Snapshot(viPath);
            var readBackAfter = Snapshot(readBack);

            // The helper writes the read-back file LAST, after Set VI Icon from File and
            // Save:Instrument, so a file written during this call is the one honest signal
            // that all three steps ran. The VI's own bytes are NOT that signal: an icon
            // identical to the one already there leaves the VI unmodified and unsaved.
            var verified = readBackAfter.Exists
                        && readBackAfter.WriteUtc >= runStartedUtc.AddSeconds(-2);

            var warnings = new JsonArray();
            foreach (var note in imageNotes) warnings.Add(note);
            var iconSize = PngSize(iconImagePath);
            if (iconSize is null)
                warnings.Add("The icon image is not a PNG. Only 32x32 PNG has been measured.");
            else if (iconSize != "32x32")
                warnings.Add($"The icon image is {iconSize}, not 32x32. LabVIEW icons are 32x32; " +
                             "whether it scales or crops has not been measured.");
            if (!verified)
                warnings.Add("No read-back file was written, so the icon was probably NOT applied. " +
                             "Check errorMessage, and that the VI is not read-only or locked by a library.");

            return Skipped(Verdict(Json.Message(response,
                ("verified", JsonValue.Create(verified)),
                ("helperViPath", JsonValue.Create(helperVi)),
                ("helperAixmlPath", JsonValue.Create(Path.GetFullPath(aixml))),
                ("helperGenerated", JsonValue.Create(helperGenerated)),
                ("viBytesBefore", JsonValue.Create(viBefore.Bytes)),
                ("viBytesAfter", JsonValue.Create(viAfter.Bytes)),
                ("viResaved", JsonValue.Create(viAfter.WriteUtc != viBefore.WriteUtc)),
                ("readBackPath", JsonValue.Create(readBack)),
                ("readBackBytes", JsonValue.Create(readBackAfter.Bytes)),
                ("readBackSize", JsonValue.Create(readBackAfter.Exists ? PngSize(readBack) : null)),
                ("iconImagePath", JsonValue.Create(iconImagePath)),
                ("iconRendered", JsonValue.Create(iconRendered)),
                ("iconImageSize", JsonValue.Create(iconSize)),
                ("warnings", warnings),
                ("note", JsonValue.Create(
                    "Judged by `verified` - a read-back file written during this call - and not by " +
                    "RunVIAsTopLevel, which cannot read this helper's indicators back and answers " +
                    "91 on success; on a verified run that 91 is dropped, and any other runner " +
                    "code is kept under runnerErrorCode. Open readBackPath to see the icon now " +
                    "stored in the VI."))), verified));
        });

    /// <summary>One VI of an iconsJson batch, after the fallbacks to the call's own parameters.</summary>
    internal sealed record IconEntry(string ViPath, string? IconImagePath, string? Line1, string? Line2, string? Line3);

    /// <summary>
    /// The per-VI call a batch makes in place of the live one - set by a test only, which then
    /// needs neither LabVIEW nor the helper.
    /// </summary>
    internal Func<IconEntry, Task<string>>? SingleOverride { get; init; }

    private static readonly string[] IconEntryKeys = ["viPath", "line1", "line2", "line3", "iconImagePath"];

    /// <summary>
    /// Reads iconsJson. An unknown key is REFUSED rather than dropped: a key that vanishes in
    /// silence is how `expectFieldValue` once produced a green suite asserting the opposite of what
    /// was asked (CLAUDE.md, "the same silence lives one layer in, inside any casesJson").
    /// </summary>
    internal static List<IconEntry> ParseIconsJson(string iconsJson, string? viPath, string? iconImagePath,
                                                   string? line1, string? line2, string? line3,
                                                   out string? refusal)
    {
        refusal = null;
        JsonNode? node;
        try { node = JsonNode.Parse(iconsJson); }
        catch (System.Text.Json.JsonException e)
        {
            refusal = Json.Error("badArguments", $"iconsJson is not valid JSON: {e.Message}");
            return [];
        }
        if (node is not JsonArray array || array.Count == 0)
        {
            refusal = Json.Error("badArguments",
                "iconsJson must be a non-empty JSON array of objects, each with a viPath.",
                new { accepted = IconEntryKeys });
            return [];
        }
        var entries = new List<IconEntry>();
        for (var i = 0; i < array.Count; i++)
        {
            if (array[i] is not JsonObject o)
            {
                refusal = Json.Error("badArguments", $"iconsJson[{i}] is not an object.",
                    new { accepted = IconEntryKeys });
                return [];
            }
            var unknown = o.Select(kv => kv.Key).Where(k => !IconEntryKeys.Contains(k)).ToList();
            if (unknown.Count > 0)
            {
                refusal = Json.Error("badArguments",
                    $"iconsJson[{i}] has unknown key(s) {string.Join(", ", unknown)}. Colours, helper " +
                    "settings and timeout are shared and set once on the call itself.",
                    new { accepted = IconEntryKeys, unknown });
                return [];
            }
            var path = o["viPath"]?.GetValue<string>();
            if (path is not { Length: > 0 })
            {
                refusal = Json.Error("badArguments", $"iconsJson[{i}] has no viPath.",
                    new { accepted = IconEntryKeys });
                return [];
            }
            static string? Str(JsonObject obj, string key, string? fallback) =>
                obj[key] is { } v ? v.GetValue<string>() : fallback;
            entries.Add(new IconEntry(path,
                Str(o, "iconImagePath", iconImagePath),
                Str(o, "line1", line1), Str(o, "line2", line2), Str(o, "line3", line3)));
        }
        // A viPath given beside the list is one more entry, with the call's own image or lines.
        if (viPath is { Length: > 0 } &&
            !entries.Any(e => string.Equals(Path.GetFullPath(e.ViPath), Path.GetFullPath(viPath),
                                            StringComparison.OrdinalIgnoreCase)))
            entries.Insert(0, new IconEntry(viPath, iconImagePath, line1, line2, line3));
        return entries;
    }

    private async Task<string> SetManyAsync(string iconsJson, string? viPath, string? iconImagePath,
                                            string? line1, string? line2, string? line3,
                                            Func<IconEntry, Task<string>> one, bool verbose = false)
    {
        var entries = ParseIconsJson(iconsJson, viPath, iconImagePath, line1, line2, line3, out var refusal);
        if (refusal is not null) return refusal;

        var items = new List<(string, string)>(entries.Count);
        foreach (var entry in entries)
        {
            CallProgress.Item("set icon", items.Count, entries.Count, entry.ViPath);
            string answer;
            try { answer = await (SingleOverride ?? one)(entry); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                answer = BatchAnswer.Threw(entry.ViPath, e);
            }
            items.Add((entry.ViPath, answer));
        }
        static bool Verified(JsonObject n) => n["ok"]?.GetValue<bool>() == true;
        var batch = BatchAnswer.Aggregate(items, Verified);
        if (!verbose) BatchAnswer.Compact(batch, Verified);
        batch["note"] = "One answer for several VIs, set one after another. `ok` means every icon was " +
                        "VERIFIED by its read-back file; `failed` names the VIs whose were not. " +
                        (verbose
                            ? "Each VI's full single answer, read-back path included, is under `results`."
                            : "`results` keeps a failed VI's whole answer and a verified one's verdict " +
                              "and warnings (`slimmed`); verbose: true keeps every answer whole.");
        return Json.Document(batch);
    }

    /// <summary>
    /// The pylabview route: the same helper COMPOSED and run over LabVIEW's ActiveX server, and the
    /// same verdict - a read-back file written during this call, which the helper writes LAST.
    /// Until 2026-10-11 this tool took the backend parameter and still ran the helper through NI's
    /// RunVIAsTopLevel, measured with NI's port dead: the parameter promised a route the code did
    /// not take.
    /// </summary>
    private async Task<string> SetIconOverComAsync(string viPath, string iconImagePath,
                                                   string? readBackPath, List<string> imageNotes,
                                                   bool iconRendered, int timeoutSeconds,
                                                   CancellationToken ct)
    {
        var (helper, problem) = await ComposedHelpers.EnsureAsync(HelperAixmlFileName, timeoutSeconds, ct);
        if (helper is null)
            return Json.Error("helperNotComposable", problem!, new { viPath });

        var readBack = Path.GetFullPath(readBackPath ?? DefaultReadBackPath(viPath));
        EnsureDirectoryOf(readBack);
        var viBefore = Snapshot(viPath);
        var started = DateTime.UtcNow;
        var run = await new RunTools(connection).RunViAndReadValuesAsync(
            helper, new JsonObject
            {
                ["VI Path"] = Path.GetFullPath(viPath),
                ["Icon File Path"] = Path.GetFullPath(iconImagePath),
                ["Read Back Path"] = readBack,
            }.ToJsonString(), timeoutSeconds: timeoutSeconds, backend: AixmlBackend.PyLabview, ct: ct);
        var viAfter = Snapshot(viPath);
        var readBackAfter = Snapshot(readBack);
        var verified = readBackAfter.Exists && readBackAfter.WriteUtc >= started.AddSeconds(-2);

        var warnings = new JsonArray();
        foreach (var note in imageNotes) warnings.Add(note);
        if (!verified)
            warnings.Add("No read-back file was written, so the icon was probably NOT applied. " +
                         "Read `run` for the helper's own answer.");
        return Json.Document(new JsonObject
        {
            ["ok"] = verified,
            ["verified"] = verified,
            ["via"] = "ActiveX",
            ["helperViPath"] = helper,
            ["viBytesBefore"] = viBefore.Bytes,
            ["viBytesAfter"] = viAfter.Bytes,
            ["viResaved"] = viAfter.WriteUtc != viBefore.WriteUtc,
            ["readBackPath"] = readBack,
            ["readBackBytes"] = readBackAfter.Bytes,
            ["readBackSize"] = readBackAfter.Exists ? PngSize(readBack) : null,
            ["iconImagePath"] = iconImagePath,
            ["iconRendered"] = iconRendered,
            ["warnings"] = warnings,
            ["run"] = verified ? null : JsonNode.Parse(run),
            ["note"] = "Judged by `verified` - a read-back file written during this call. Open " +
                       "readBackPath to see the icon now stored in the VI.",
        });
    }

    internal const string FileRoute = "file";
    internal const string LabViewRoute = "labview";

    /// <summary>
    /// THE FILE ROUTE (2026-12-05): an icon is three resources of the VI - icl8, icl4, ICON - plus
    /// the icon editor's layers in the VITS tag `NI_IconEditor`, which LabVIEW's Set VI Icon
    /// removes. `pylv-set-icon.py` writes exactly that (the composer's write_icon, matched to
    /// LabVIEW pixel for pixel on 2026-12-04), then compiled code is stripped and the VI rebuilt
    /// beside itself and copied over only when its icon reads back as written. LabVIEW takes no
    /// part, so the file keeps its version: the LabVIEW route wrote 26.0 into a project pinned to
    /// 20.0 (2026-11-27). A VI LabVIEW holds in memory is refused - its next save would write the
    /// old icon back.
    /// </summary>
    /// <summary>Whether the file route refused because LabVIEW holds the VI; its message as detail.</summary>
    internal static bool HeldInMemory(string answer, out string? detail)
    {
        detail = null;
        try
        {
            if (JsonNode.Parse(answer) is not JsonObject o || o["errorKind"]?.GetValue<string>() != "viInMemory")
                return false;
            detail = o["error"]?.GetValue<string>();
            return true;
        }
        catch (System.Text.Json.JsonException) { return false; }
    }

    private async Task<string> SetIconInFileAsync(string viPath, string iconImagePath, string? readBackPath,
                                                  List<string> imageNotes, bool iconRendered,
                                                  int timeoutSeconds, CancellationToken ct)
    {
        viPath = Path.GetFullPath(viPath);
        iconImagePath = Path.GetFullPath(iconImagePath);
        if (PyLabview.Locate() is not { } bundle)
            return Json.Error("notProvisioned", PyLabview.NotProvisionedMessage());
        if (StatusTools.ScriptsDirectory() is not { } scripts)
            return Json.Error("noScriptsDirectory", "No scripts folder next to the exe - lvai_status " +
                                                    "reports it as scriptsDirectory.");
        if (PngSize(iconImagePath) is not "32x32" and var size)
            return Json.Error("badIconImage",
                size is null ? $"'{iconImagePath}' is not a PNG." : $"The icon image is {size}, not 32x32.",
                new { iconImagePath });
        var memory = await new StaleInMemoryGuard(connection).ReadingAsync(Math.Min(timeoutSeconds, 60), ct);
        if (memory.Held.TryGetValue(viPath, out var where))
            return Json.Error("viInMemory",
                $"LabVIEW holds this VI in memory ({where.Context} instance" +
                (where.Modified ? ", with UNSAVED changes" : "") + "), and its next save would write the old " +
                "icon back. Nothing was written. Close it or its project (lvai_close_active_project, " +
                "lvai_close_vi), then call again - or pass route \"labview\".", new { viPath });

        var readBack = Path.GetFullPath(readBackPath ?? DefaultReadBackPath(viPath));
        EnsureDirectoryOf(readBack);
        var viBefore = Snapshot(viPath);
        var layersBefore = ViIconLayers.Read(viPath);
        var work = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "vi-icons", Guid.NewGuid().ToString("N")[..12]);
        JsonNode? Step(JsonNode? n) => n?.DeepClone();
        bool layersRemoved;
        byte[] expected;
        try
        {
            var py = new PyLabviewTools(connection);
            var extract = JsonNode.Parse(await py.ExtractAsync(viPath, work, annotate: false, timeoutSeconds, ct));
            var mainXml = extract?["mainXml"]?.GetValue<string>();
            if (mainXml is null || !File.Exists(mainXml))
                return Json.Error("extractFailed", "pylabview could not read the VI; nothing was written.",
                                  new { viPath, extract = Step(extract) });
            var set = await BulkTools.RunScriptAsync(bundle, scripts, "pylv-set-icon.py", [mainXml, iconImagePath],
                                                     "setIcon", timeoutSeconds, ct);
            if (set["exitCode"]?.GetValue<int>() != 0)
                return Json.Error("writeFailed", "The icon could not be set in the bundle; nothing was written.",
                                  new { viPath, step = Step(set) });
            layersRemoved = set["stdout"]?.GetValue<string>().Contains("layers removed") is true;
            var baseName = Path.GetFileNameWithoutExtension(mainXml);
            var strip = await BulkTools.RunScriptAsync(bundle, scripts, "pylv-strip-compiled.py",
                [work, baseName], "stripCompiled", timeoutSeconds, ct);
            if (strip["exitCode"]?.GetValue<int>() != 0)
                return Json.Error("writeFailed", "Stripping compiled code failed; nothing was written.",
                                  new { viPath, step = Step(strip) });

            // the icl8 INDICES the script wrote are what the rebuilt VI must carry
            if (ViIconFile.IndicesOfPylabviewIcl8(Path.Combine(work, baseName + "_icl8.png")) is not { } indices)
                return Json.Error("writeFailed", "The bundle's icl8 is not a 32x32 image in LabVIEW's palette; " +
                                                 "nothing was written.", new { viPath });
            expected = indices;

            var rebuilt = Path.Combine(work, "rebuilt.vi");
            var rebuild = JsonNode.Parse(await py.RebuildAsync(mainXml, rebuilt, timeoutSeconds, ct));
            if (rebuild?["ok"]?.GetValue<bool>() != true || !File.Exists(rebuilt))
                return Json.Error("writeFailed", "The rebuild failed; the VI is untouched.",
                                  new { viPath, rebuild = Step(rebuild) });
            if (ViIconFile.Icl8Indices(File.ReadAllBytes(rebuilt)) is not { } built || !built.SequenceEqual(expected))
                return Json.Error("writeFailed", "The rebuilt VI does not carry the icon written into it; " +
                                                 "the VI is untouched.", new { viPath });
            File.Copy(rebuilt, viPath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
                                      or InvalidDataException or PngPixels.PngException)
        {
            return Json.Error("writeFailed", e.Message, new { viPath });
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        // verified from the FILE: its icl8 indices are the ones written; the read-back PNG shows them
        // in the colours LabVIEW's own reader answers (ViIconFile)
        var verified = false;
        IconImage.Rgb[] shown = [];
        try
        {
            var file = File.ReadAllBytes(viPath);
            verified = ViIconFile.Icl8Indices(file) is { } onDisk && onDisk.SequenceEqual(expected);
            if (ViIconFile.Read(file) is { } icon)
            {
                shown = icon.Pixels;
                File.WriteAllBytes(readBack, IconImage.Encode(shown));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            imageNotes.Add($"Read-back failed: {e.Message}");
        }
        var layersAfter = ViIconLayers.Read(viPath);

        var warnings = new JsonArray();
        foreach (var note in imageNotes) warnings.Add(note);
        var quantised = QuantisedPixels(iconImagePath, shown);
        if (quantised > 0)
            warnings.Add($"{quantised} pixel(s) read back in another colour than the image's: LabVIEW keeps 256 " +
                         "colours, stores the nearest (as its own Set VI Icon does) and reads a few of them back " +
                         "web-safe. readBackPath shows the icon as LabVIEW reads it.");
        if (!verified)
            warnings.Add("The icon read back out of the VI differs from the one written. Inspect readBackPath.");
        return Json.Document(new JsonObject
        {
            ["ok"] = verified,
            ["verified"] = verified,
            ["route"] = FileRoute,
            ["viBytesBefore"] = viBefore.Bytes,
            ["viBytesAfter"] = Snapshot(viPath).Bytes,
            ["readBackPath"] = readBack,
            ["readBackSize"] = File.Exists(readBack) ? PngSize(readBack) : null,
            ["iconImagePath"] = iconImagePath,
            ["iconRendered"] = iconRendered,
            ["iconLayersRemoved"] = layersRemoved,
            ["iconLayersBefore"] = layersBefore.HasIconEditorData,
            ["iconLayersAfter"] = layersAfter.HasIconEditorData,
            ["quantisedPixels"] = quantised,
            ["memoryCheck"] = memory.Read ? "read" : "notRead",
            ["warnings"] = warnings,
            ["note"] = "Written into the file with no LabVIEW (route \"file\"), so the file kept its save " +
                       "version; `verified` compares the icon read back out of the file with the one written. " +
                       "The icon editor's layers are removed, as LabVIEW's Set VI Icon removes them.",
        });
    }

    /// <summary>Pixels of the source image (composited on white) whose colour the palette changed.</summary>
    private static int QuantisedPixels(string iconImagePath, IconImage.Rgb[] stored)
    {
        try
        {
            var source = PngPixels.Decode(iconImagePath);
            var count = 0;
            for (var i = 0; i < stored.Length && i < source.Pixels.Length; i++)
            {
                var p = source.Pixels[i];
                byte Over(byte c) => (byte)((c * p.A + 255 * (255 - p.A) + 127) / 255);
                if (new IconImage.Rgb(Over(p.R), Over(p.G), Over(p.B)) != stored[i]) count++;
            }
            return count;
        }
        catch (PngPixels.PngException) { return 0; }
    }

    /// <summary>RunVIAsTopLevel's code on a SUCCESSFUL run of a helper whose outputs it cannot read.</summary>
    internal const int RunnerReadBackArtefact = 91;

    /// <summary>
    /// `ok` and `errorCode` from `verified`, with RunVIAsTopLevel's own code kept aside.
    ///
    /// WHY. The answer used to carry `errorCode 91` on every SUCCESSFUL run - the read-back artefact
    /// of RunVIAsTopLevel - with `verified: true` beside it and a note saying to ignore the code. An
    /// agent reported it as a finding on the third TypedefAfterGDevCon build (2026-09-25): a field
    /// named errorCode that must be ignored is read as an error. On a verified run it is 0 now; an
    /// unverified run keeps the real code.
    ///
    /// AND THE KNOWN 91 IS DROPPED, NOT KEPT ASIDE. Keeping it under runnerErrorCode was the next
    /// finding (fourth build, same day): `ok: true` beside a `runnerErrorCode 91` still reads as
    /// something to look at. On a verified run 91 carries no information, so it goes; any OTHER
    /// runner code on a verified run is unexpected and stays visible under runnerErrorCode.
    /// </summary>
    internal static string Verdict(string answer, bool verified)
    {
        if (System.Text.Json.Nodes.JsonNode.Parse(answer) is not JsonObject o) return answer;
        var code = o["errorCode"]?.GetValue<int>() ?? 0;
        o["ok"] = verified;
        if (verified && code != 0)
        {
            if (code != RunnerReadBackArtefact)
            {
                o["runnerErrorCode"] = code;
                o["runnerErrorMessage"] = o["errorMessage"]?.DeepClone();
            }
            o["errorCode"] = 0;
            o["errorMessage"] = "";
        }
        return Json.Document(o);
    }

    /// <summary>
    /// Validate then generate the helper VI. Returns null on success, or a ready-made error
    /// payload - the two failures here need different advice than a generic RPC error, and
    /// Error 1051 in particular is unrecoverable without changing the target name.
    /// </summary>
    private async Task<string?> GenerateHelperAsync(
        string aixml, string helperVi, int timeoutSeconds, CancellationToken ct)
    {
        // The shipped helper is known-good, but it is a plain file a user can edit, so the
        // repository's own rule applies: validate before converting. It is the cheap path.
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
            new
            {
                helperViPath = helperVi,
                errorCode = generation.ErrorCode,
                viExistsNow = File.Exists(helperVi),
                hint = generation.ErrorCode switch
                {
                    1051 => "Error 1051 means a VI of that name is already in LabVIEW's memory - " +
                            "and a failed generation leaves the name occupied for the rest of the " +
                            "session. Pass a different helperViPath, or restart LabVIEW.",
                    // Not the documented "directory does not exist" case: this tool creates the
                    // directory. Measured under %LOCALAPPDATA%, where Save:Instrument refuses the
                    // location itself while %TEMP% accepts it.
                    7 => "Error 7 is LabVIEW refusing to save into " +
                         $"'{Path.GetDirectoryName(helperVi)}'. The directory does exist - this " +
                         "tool creates it - so the location itself is being refused; that has been " +
                         "measured under %LOCALAPPDATA%. Pass helperViPath somewhere else, " +
                         "somewhere under %TEMP% for instance.",
                    _ => null,
                },
            });
    }

    /// <summary>
    /// NI blue is 005A9C, and this is deliberately its web-safe neighbour instead. LabVIEW
    /// quantises a stored icon to the web-safe cube (vi-server-reference.md), so 005A9C would come
    /// back out as 006699 anyway - defaulting to the value that survives means the PNG this tool
    /// wrote and the icon read back out of the VI are the same image, and comparing them is
    /// therefore meaningful rather than a guaranteed mismatch.
    /// </summary>
    internal static readonly IconImage.Rgb NiBlue = new(0x00, 0x66, 0x99);
    internal static readonly IconImage.Rgb White = new(0xFF, 0xFF, 0xFF);
    internal static readonly IconImage.Rgb Black = new(0x00, 0x00, 0x00);

    private static bool HasAnyLine(params string?[] lines) =>
        lines.Any(l => !string.IsNullOrWhiteSpace(l));

    /// <summary>
    /// Parse a colour, or fall back to the default and say so. An unparseable colour is not worth
    /// failing the call over - but it is worth reporting, because silently drawing the default is
    /// how a caller comes to believe the parameter does nothing.
    /// </summary>
    private static IconImage.Rgb Colour(
        string? text, IconImage.Rgb fallback, string parameter, List<string> notes)
    {
        if (string.IsNullOrWhiteSpace(text)) return fallback;

        if (IconImage.ParseColor(text) is not { } parsed)
        {
            notes.Add($"{parameter} '{text}' is not RRGGBB or #RRGGBB and was ignored; " +
                      $"used {Hex(fallback)} instead.");
            return fallback;
        }

        // Not an error and not corrected: the caller asked for this colour, and saying what
        // LabVIEW will do with it beats letting them discover it from the read-back.
        if (!IconImage.IsWebSafe(parsed))
            notes.Add($"{parameter} {Hex(parsed)} is not web-safe. LabVIEW quantises a stored icon " +
                      $"to the web-safe cube, so it will read back as {Hex(IconImage.Quantise(parsed))}.");

        return parsed;
    }

    private static string Hex(IconImage.Rgb c) => $"{c.R:X2}{c.G:X2}{c.B:X2}";

    private static void NoteLineProblems(string? line, string parameter, List<string> notes)
    {
        if (string.IsNullOrWhiteSpace(line)) return;

        var trimmed = line.Trim();
        if (trimmed.Length > IconImage.MaxCharsPerLine)
            notes.Add($"{parameter} is {trimmed.Length} characters. Only the first " +
                      $"{IconImage.MaxCharsPerLine} fit across a 32x32 icon; the rest was cut, " +
                      $"leaving '{trimmed[..IconImage.MaxCharsPerLine]}'.");

        if (IconImage.Unsupported(trimmed) is { Length: > 0 } missing)
            notes.Add($"{parameter} contains characters the icon font cannot draw, left blank: " +
                      $"'{missing}'. Drawable: A-Z, 0-9, space, - . / : + #");
    }

    private static void EnsureDirectoryOf(string filePath)
    {
        if (Path.GetDirectoryName(filePath) is { Length: > 0 } directory)
            Directory.CreateDirectory(directory);
    }

    private static string? DefaultHelperAixmlPath() =>
        StatusTools.ScriptsDirectory() is { } scripts
            ? Path.Combine(scripts, HelperAixmlFileName)
            : null;

    /// <summary>
    /// Under TEMP rather than in the scripts folder, which an install below Program Files cannot
    /// write to - and the generated helper is a build artifact, not a shipped file.
    ///
    /// Measured, and the reason this is NOT %LOCALAPPDATA%: LabVIEW's Save:Instrument fails with
    /// Error 7 "File not found" when generating into %LOCALAPPDATA%\LabVIEWMCP\helpers - twice,
    /// minutes apart, with the directory present and writable by another process - while the very
    /// same call into %TEMP%\LabVIEWMCP\helpers and into C:\Temp succeeds. The cause is not
    /// explained; the only difference observed is that a directory under %LOCALAPPDATA% inherits
    /// an AppContainer ACE which TEMP does not. Error 7 therefore carries its own hint below.
    /// </summary>
    private static string DefaultHelperViPath() =>
        Path.Combine(AixmlBackend.HelperFolder(), "lvdoc_set_icon.vi");

    /// <summary>
    /// Where a drawn icon lands. Kept rather than written to a scratch file and deleted: the
    /// response reports the path, and being able to open the PNG that was sent to LabVIEW is how
    /// you tell "the icon is wrong" from "the icon did not apply".
    /// </summary>
    private static string DefaultRenderedIconPath(string viPath) =>
        Path.Combine(Path.GetTempPath(), "LabVIEWMCP",
            $"{Path.GetFileNameWithoutExtension(viPath)}-icon.png");

    private static string DefaultReadBackPath(string viPath) =>
        Path.Combine(Path.GetTempPath(), "LabVIEWMCP",
            $"{Path.GetFileNameWithoutExtension(viPath)}-icon-readback.png");

    private readonly record struct FileFacts(bool Exists, long Bytes, DateTime WriteUtc);

    private static FileFacts Snapshot(string path) =>
        File.Exists(path)
            ? new FileFacts(true, new FileInfo(path).Length, File.GetLastWriteTimeUtc(path))
            : new FileFacts(false, 0, default);

    /// <summary>
    /// "WxH" from a PNG's IHDR chunk, or null for anything that is not a PNG. The first 24
    /// bytes carry both, which is why reporting icon dimensions needs no imaging dependency.
    /// </summary>
    private static string? PngSize(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var head = new byte[24];
            if (stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) < head.Length)
                return null;

            ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
            if (!head.AsSpan(0, 8).SequenceEqual(signature)) return null;

            var width = BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(16, 4));
            var height = BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(20, 4));
            return $"{width}x{height}";
        }
        catch (IOException)
        {
            return null;
        }
    }
}
