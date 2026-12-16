using System.Text.Json;
using System.Text.Json.Nodes;
using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Lvai;

namespace LabVIEWMcp.Tools;

/// <summary>
/// The clean-up every VI this server has just written goes through, and the save in place - the
/// user's recommendation of 2026-10-12, on both backends: neither NI's converter nor our composer
/// lays a diagram out, and a person opening the VI should not have to press Ctrl+U first.
///
/// THE DIAGRAM IS LAID OUT BY OUR OWN ENGINE since 2026-10-16, the user's decision: the pipeline of
/// <c>lvai_layout_diagram</c> (<see cref="DiagramLayoutTools.LayoutCoreAsync"/>), without its verify
/// pass. Until then it was LabVIEW's <c>{LV.VI}</c> <c>BD.CleanUp</c>, which spread a DQMH Main.vi
/// from 1344 x 805 to 3805 x 1692 px and tore comments off their nodes (docs/diagram-layout.md).
/// The step keeps its name, `cleanUpDiagram`, and says which ran in `engine`. A layout that does not
/// finish puts the VI back as it was generated, from the copy the pipeline keeps.
///
/// THE FRONT PANEL is LabVIEW's own algorithm, ported and written into the file since 2026-12-06
/// (`cleanUpPanel`, <see cref="RunPanelAsync"/>); LabVIEW runs it only where the file route steps aside.
///
/// A SAVE BY LabVIEW CAN WRITE COMPILED CODE, which the VIs we write must never carry. So the file
/// is checked afterwards: a VI that had no VICD before and has one now is stripped back to source
/// only with pylabview (pylv-strip-compiled.py), and the answer says so. A VI that already carried
/// compiled code - NI's converter writes it - is left as it was.
/// </summary>
internal sealed class DiagramCleanup(LvaiConnection connection)
{
    /// <summary>What the `engine` field of a `cleanUpDiagram` step names.</summary>
    internal const string Engine = "lvai_layout_diagram";

    /// <summary>
    /// THE FRONT PANEL'S counterpart, the user's request of 2026-10-12 for every VI that is not a
    /// main VI: the algorithm behind Edit - Clean Up Panel. The IDE's own plugin
    /// (resource\plugins\Call Clean Up Panel.vi) first chooses between Nigel and that algorithm in
    /// a dialog, so the helper calls the algorithm directly - Arrange VIWin - Arrange FP.vi under
    /// resource\dialog\QuickDrop, by path, with the VI's reference. It answers a panel holding a
    /// tab control or a splitter with a MODAL One Button Dialog, which stops everything behind it,
    /// so the helper counts both first and leaves such a panel alone (`arranged` false).
    /// </summary>
    internal const string PanelHelperFileName = "lvai_cleanup_panel.xml";

    private sealed record Kind(string Step, string Helper, string What, string Done);

    private static readonly Kind Panel = new("cleanUpPanel", PanelHelperFileName, "front panel",
        "LabVIEW's Clean Up Panel algorithm (Arrange FP) ran and the VI was saved in place");

    /// <summary>
    /// The block diagram CONSTANTS the way a LabVIEW developer places them - the user's rule of
    /// 2026-11-11 after user-forum feedback: no label (hidden, so a tool that finds a constant by
    /// its label still does), a white-space-only string in '\' Codes Display, an array constant
    /// showing all its elements (1..20). Both backends write every constant with its label shown,
    /// a blank string as blank and an array as one element (measured on a probe the same day).
    /// Runs before the layout, which then lays out the constants' real sizes.
    /// </summary>
    internal const string TidyConstantsHelperFileName = "lvbd_tidy_constants.xml";

    private static readonly Kind Constants = new("tidyConstants", TidyConstantsHelperFileName, "block diagram constants",
        "Every block diagram constant was tidied (label hidden, white-space strings as codes, arrays sized) and the VI saved in place");

    /// <summary>The `tidyConstants` step for one VI (see <see cref="TidyConstantsHelperFileName"/>).</summary>
    public Task<JsonObject> RunTidyConstantsAsync(string viPath, string backend, int timeoutSeconds,
                                                  CancellationToken ct) =>
        RunAsync(Constants, viPath, backend, timeoutSeconds, ct);

    /// <summary>LabVIEW's own Clean Up Diagram (<c>{LV.VI}</c> <c>BD.CleanUp</c>, then
    /// <c>Save.Instrument</c>): the fallback <see cref="DiagramLayoutTools.LayoutCoreAsync"/> tries
    /// on a diagram too dense for our engine (<see cref="Layout.DiagramLayout.TooDense"/>).</summary>
    internal const string NiDiagramHelperFileName = "lvai_cleanup_diagram.xml";

    private static readonly Kind NiDiagram = new("niCleanUpDiagram", NiDiagramHelperFileName, "block diagram",
        "LabVIEW's Clean Up Diagram (BD.CleanUp) ran and the VI was saved in place");

    /// <summary>One BD.CleanUp at a time across lvai_layout_diagrams' parallel workers.</summary>
    private static readonly SemaphoreSlim NiCleanUpGate = new(1, 1);

    /// <summary>How often a clean-up LabVIEW answered with a transient error is tried in all.</summary>
    internal const int NiCleanUpAttempts = 3;

    /// <summary>
    /// LabVIEW's answer to BD.CleanUp that is worth trying again: Error 2. Measured 2026-11-05 on
    /// lvai_layout_diagrams with 4 workers over the MP3 VIs: MP3 Granule Info's clean-up answered
    /// `Error 2, Invoke Node ... Block Diagram:Clean Up` while another worker laid out its caller,
    /// MP3 Decode Channel; alone, and with the caller open in the IDE, the same VI cleaned up.
    /// </summary>
    internal static bool IsTransientCleanUpError(int? code) => code == 2;

    /// <summary>LabVIEW's Clean Up Diagram on one VI, saved in place; compiled code a save brought
    /// in is stripped again. Never throws for a LabVIEW refusal: read `ok`. Serialised across
    /// parallel workers and tried again on a transient error (`attempts` in the answer).</summary>
    public async Task<JsonObject> RunNiDiagramAsync(string viPath, string backend, int timeoutSeconds,
                                                    CancellationToken ct)
    {
        await NiCleanUpGate.WaitAsync(ct);
        try
        {
            JsonObject step = new();
            for (var attempt = 1; attempt <= NiCleanUpAttempts; attempt++)
            {
                step = await RunAsync(NiDiagram, viPath, backend, timeoutSeconds, ct);
                step["attempts"] = attempt;
                if (step["ok"]?.GetValue<bool>() == true
                    || !IsTransientCleanUpError(step["helperErrorCode"]?.GetValue<int?>())) break;
                await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt), ct);
            }
            return step;
        }
        finally
        {
            NiCleanUpGate.Release();
        }
    }

    /// <summary>Test seam for the layout itself (viPath); null in production.</summary>
    internal Func<string, CancellationToken, Task<string>>? Layout { get; init; }

    /// <summary>The `cleanUpDiagram` step for one VI: our layout, saved in place. Never throws
    /// for a LabVIEW refusal: the answer's `ok` says whether the diagram was laid out and saved.
    /// Nor for a layout that THROWS - pylabview past its 45 s, a script that died: until 2026-12-16
    /// that TimeoutException ended the whole lvai_generate_vi, which answered `written: false` over
    /// a VI that was written and executable (issue #243).
    /// <paramref name="includeDqmhMain"/>: a tool that has just SCRIPTED WIRES into a DQMH Main.vi
    /// lays it out too (the user's rule of 2026-11-12: scripted connections are always followed by
    /// a layout); every other caller leaves Main.vi as Delacor drew it.
    /// <paramref name="route"/>: "labview" for a tool that has just SCRIPTED into the loaded VI (the
    /// VI is in memory by construction, docs/diagram-layout.md 8j); lvai_generate_vi passes "auto",
    /// the file route that steps aside for a VI LabVIEW holds.</summary>
    public async Task<JsonObject> RunAsync(string viPath, string backend, int timeoutSeconds,
                                           CancellationToken ct, bool includeDqmhMain = false,
                                           string route = "labview")
    {
        var full = Path.GetFullPath(viPath);
        var step = new JsonObject { ["step"] = "cleanUpDiagram", ["backend"] = backend, ["engine"] = Engine };
        if (!File.Exists(full)) return Fail(step, "There is no VI at " + full + " to clean up.");
        if (!includeDqmhMain && IsDqmhMain(full)) return DqmhSkipped(step);

        var compiledBefore = BulkTools.ContainsCompiledCode(full);
        var asGenerated = await File.ReadAllBytesAsync(full, ct);
        JsonObject? answer;
        try
        {
            answer = JsonNode.Parse(await BackendRoute.WithBackendAsync(backend, "cleanUpDiagram",
                () => Layout?.Invoke(full, ct)
                      ?? new DiagramLayoutTools(connection).LayoutCoreAsync(full, dryRun: false, verify: false,
                                                                     render: false, renderDirectory: null,
                                                                     timeoutSeconds, ct, route: route))) as JsonObject;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // the pipeline's own backup path went with the exception, so the copy is ours
            var restored = true;
            try
            {
                if (!(await File.ReadAllBytesAsync(full, ct)).SequenceEqual(asGenerated))
                    await File.WriteAllBytesAsync(full, asGenerated, ct);
            }
            catch (Exception io) when (io is IOException or UnauthorizedAccessException) { restored = false; }
            step["restored"] = restored;
            step["errorKind"] = e.GetType().Name;
            return Fail(step, "Our layout did not finish (" + e.Message + "). The VI is as it was generated" +
                              (restored ? "." : ", unless putting it back failed - read restored."));
        }
        foreach (var key in new[] { "before", "planned", "moves", "structuresSized", "tunnelsMoved",
                                    "structuresKeptAsTheyAre", "heldInMemory", "moveErrors", "sizeErrors",
                                    "tunnelErrors", "compiledCodeStripped", "plannedCrossings", "tooDense",
                                    "niCleanup", "wireMetrics", "tangledFallback", "tangled", "fileRouteSkipped", "route" })
            if (answer?[key] is { } value) step[key] = value.DeepClone();
        // a diagram too dense for our engine may have been saved with LabVIEW's layout instead
        if (answer?["layoutEngine"]?.GetValue<string>() is { } engine) step["engine"] = engine;

        if (answer?["ok"]?.GetValue<bool>() != true)
        {
            // a layout that stopped half way may have saved a half-arranged diagram: the copy the
            // pipeline took before applying is the VI as it was generated
            if (answer?["backupPath"]?.GetValue<string>() is { } backup && File.Exists(backup))
            {
                try { File.Copy(backup, full, overwrite: true); step["restored"] = true; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { step["restored"] = false; }
            }
            step["layout"] = answer?.DeepClone();
            var why = answer?["note"]?.GetValue<string>() ?? answer?["error"]?.GetValue<string>() ?? "no answer";
            return Fail(step, "Our layout did not finish (" + why + "). The VI is as it was generated" +
                              (step["restored"]?.GetValue<bool>() == false ? ", unless putting it back failed - read restored." : "."));
        }
        if (!compiledBefore && BulkTools.ContainsCompiledCode(full))
            return Fail(step, "The diagram was laid out and saved, and LabVIEW's save wrote COMPILED CODE " +
                              "into a VI that had none; stripping it again failed. Read compiledCodeStripped.");
        step["ok"] = true;
        step["note"] = (step["engine"]?.GetValue<string>() == DiagramLayoutTools.LayoutEngineNi
                           ? "Our plan was too dense; LabVIEW's Clean Up Diagram crossed fewer data wires and was kept, the VI saved in place"
                           : "Our block diagram layout (lvai_layout_diagram) ran and the VI was saved in place") +
                       (compiledBefore ? " (it carried compiled code before, and still does)." : ", source only.");
        return step;
    }

    private static JsonObject DqmhSkipped(JsonObject step)
    {
        step["ok"] = true;
        step["skipped"] = true;
        step["note"] = "This is a DQMH module's Main.vi, which the automatic clean-up never touches - its " +
                       "layout is Delacor's, and the DQMH tools rely on it (the user's rule of 2026-10-13). " +
                       "lvai_layout_diagram named directly does lay it out.";
        return step;
    }

    /// <summary>
    /// LabVIEW's Clean Up Diagram as the FALLBACK of our layout, on a DQMH Main.vi: our layout ran
    /// and stays, only NI's is not tried (it spread a Main.vi from 1344 x 805 to 3805 x 1692 px).
    /// The note used to be <see cref="DqmhSkipped"/>'s, which said Main.vi is never touched - read
    /// inside the answer of a layout that had just laid it out (Branch_Retest, 2026-11-12).
    /// </summary>
    internal static JsonObject NiSkippedOnDqmhMain(JsonObject step)
    {
        step["ok"] = true;
        step["skipped"] = true;
        step["note"] = "LabVIEW's Clean Up Diagram is not tried on a DQMH module's Main.vi - it spreads " +
                       "Delacor's diagram over several screens. Our layout ran and is kept.";
        return step;
    }

    /// <summary>The script that arranges a panel in the file: a port of NI's Arrange FP.</summary>
    internal const string PanelScript = "pylv-arrange-panel.py";

    /// <summary>What the `engine` field of a `cleanUpPanel` step names on the file route.</summary>
    internal const string PanelFileEngine = "pylv-arrange-panel.py (NI's Arrange FP, ported)";

    /// <summary>
    /// The `cleanUpPanel` step for one VI; `skipped` when its panel holds a tab control or a
    /// splitter, which the algorithm would answer with a modal dialog.
    ///
    /// THE PANEL IS ARRANGED IN THE FILE since 2026-12-06, with no LabVIEW: <see cref="PanelScript"/>
    /// ports NI's own Arrange FP (resource\dialog\QuickDrop\plugins\_Arrange VIWin SubVIs) - columns
    /// by the connector pane terminals' left edges, rows by their top edges, the bottom row (error
    /// in, error out) on one height, a 12 px grid - and wrote what LabVIEW's run wrote on ten probe
    /// VIs, position for position (docs/panel-layout.md). Until then this step ran that G code
    /// through a helper and saved through LabVIEW. A VI LabVIEW holds, a turned pane or a pattern
    /// never measured goes to LabVIEW's route still (`fileRouteSkipped`).
    /// </summary>
    public async Task<JsonObject> RunPanelAsync(string viPath, string backend, int timeoutSeconds,
                                                CancellationToken ct)
    {
        var full = Path.GetFullPath(viPath);
        if (!File.Exists(full) || IsDqmhMain(full)) return await RunAsync(Panel, viPath, backend, timeoutSeconds, ct);
        var (done, kind, detail) = await ArrangePanelInFileAsync(full, backend, timeoutSeconds, ct);
        if (done is not null) return done;
        var step = await RunAsync(Panel, viPath, backend, timeoutSeconds, ct);
        step["route"] = "labview";
        step["fileRouteSkipped"] = new JsonObject { ["reason"] = kind, ["detail"] = detail };
        return step;
    }

    /// <summary>`CANNOT ARRANGE (kind): detail` of the script's stderr, or (scriptFailed, tail).</summary>
    internal static (string Kind, string Detail) PanelScriptRefusal(string? stderr)
    {
        var m = System.Text.RegularExpressions.Regex.Match(stderr ?? "", @"CANNOT ARRANGE \((\w+)\): (.*)");
        if (m.Success) return (m.Groups[1].Value, m.Groups[2].Value.Trim());
        var text = (stderr ?? "").Trim();
        return ("scriptFailed", text.Length > 400 ? text[^400..] : text);
    }

    /// <summary>The file route of the panel step: (the step, null, null) when it ran or skipped
    /// a tab/splitter panel, (null, kind, detail) when LabVIEW's route must take it.</summary>
    private async Task<(JsonObject? Step, string? Kind, string? Detail)> ArrangePanelInFileAsync(
        string full, string backend, int timeoutSeconds, CancellationToken ct)
    {
        if (PyLabview.Locate() is not { } bundle) return (null, "notProvisioned", PyLabview.NotProvisionedMessage());
        if (StatusTools.ScriptsDirectory() is not { } scripts) return (null, "noScriptsDirectory", "the scripts folder is missing");
        var memory = await new StaleInMemoryGuard(connection).ReadingAsync(Math.Min(timeoutSeconds, 60), ct);
        if (memory.Held.TryGetValue(full, out var where))
            return (null, "viInMemory", $"LabVIEW holds the VI in memory ({where.Context} instance" +
                                        (where.Modified ? ", with UNSAVED changes" : "") + ")");

        var step = new JsonObject
        {
            ["step"] = Panel.Step, ["backend"] = backend, ["route"] = "file", ["engine"] = PanelFileEngine,
        };
        var work = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "arrange-panel", Guid.NewGuid().ToString("N")[..12]);
        try
        {
            var py = new PyLabviewTools(connection);
            var extract = JsonNode.Parse(await py.ExtractAsync(full, work, annotate: false, timeoutSeconds, ct));
            var mainXml = extract?["mainXml"]?.GetValue<string>();
            if (mainXml is null || !File.Exists(mainXml)) return (null, "extractFailed", "pylabview could not read the VI");
            var run = await BulkTools.RunScriptAsync(bundle, scripts, PanelScript, [mainXml], "arrangePanel", timeoutSeconds, ct);
            if (run["exitCode"]?.GetValue<int>() is not 0)
            {
                var (kind, detail) = PanelScriptRefusal(run["stderr"]?.GetValue<string>());
                if (kind != "tabOrSplitter") return (null, kind, detail);
                step["ok"] = true;
                step["skipped"] = true;
                step["note"] = "The front panel holds a tab control or a splitter, on which LabVIEW's " +
                               "arrangement answers with a modal dialog, so it was left as generated.";
                return (step, null, null);
            }
            var rebuilt = Path.Combine(work, "rebuilt" + Path.GetExtension(full));
            var rebuild = JsonNode.Parse(await py.RebuildAsync(mainXml, rebuilt, timeoutSeconds, ct));
            if (rebuild?["ok"]?.GetValue<bool>() != true || !File.Exists(rebuilt))
                return (null, "rebuildFailed", rebuild?["error"]?.GetValue<string>() ?? "pylabview could not rebuild the VI");
            File.Copy(rebuilt, full, overwrite: true);

            JsonObject? answer = null;
            try { answer = JsonNode.Parse(run["stdout"]?.GetValue<string>() ?? "") as JsonObject; }
            catch (JsonException) { }
            step["arranged"] = answer?["arranged"]?.DeepClone();
            step["moved"] = (answer?["moved"] as JsonArray)?.Count;
            step["panelBounds"] = answer?["panelBounds"]?.DeepClone();
            step["ok"] = true;
            step["note"] = "The front panel was arranged in the file as LabVIEW's Clean Up Panel arranges it " +
                           "(NI's Arrange FP, ported: columns and rows from the connector pane, error in and " +
                           "error out on the bottom row, the window fitted) - no LabVIEW save, the save version kept.";
            return (step, null, null);
        }
        catch (TimeoutException e) when (!ct.IsCancellationRequested)
        {
            // the VI is written by the last step alone, so it is untouched here (issue #243)
            return (null, "timedOut", e.Message);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private async Task<JsonObject> RunAsync(Kind kind, string viPath, string backend, int timeoutSeconds,
                                            CancellationToken ct)
    {
        var full = Path.GetFullPath(viPath);
        var step = new JsonObject { ["step"] = kind.Step, ["backend"] = backend };
        if (!File.Exists(full)) return Fail(step, "There is no VI at " + full + " to clean up.");
        if (IsDqmhMain(full)) return kind == NiDiagram ? NiSkippedOnDqmhMain(step) : DqmhSkipped(step);

        var compiledBefore = BulkTools.ContainsCompiledCode(full);
        var writtenBefore = File.GetLastWriteTimeUtc(full);
        var helperFile = kind.Helper;

        string helperVi;
        if (backend == AixmlBackend.PyLabview)
        {
            var (composed, problem) = await ComposedHelpers.EnsureAsync(helperFile, timeoutSeconds, ct);
            if (composed is null) return Fail(step, "The clean-up helper could not be composed: " + problem);
            helperVi = composed;
        }
        else
        {
            var source = StatusTools.ScriptsDirectory() is { } scripts
                ? Path.Combine(scripts, helperFile) : null;
            if (source is null || !File.Exists(source))
                return Fail(step, $"{helperFile} was not found in the scripts folder beside the server.");
            helperVi = Path.Combine(AixmlBackend.HelperFolder(), Path.ChangeExtension(helperFile, ".vi"));
            Directory.CreateDirectory(Path.GetDirectoryName(helperVi)!);
            if (HelperCache.NeedsRebuild(source, helperVi))
            {
                var built = await new BulkTools(connection).GenerateViAsync(
                    source, helperVi, openVI: false, measurePane: false, panePattern: null,
                    timeoutSeconds, ct: ct, measureDiagram: false, backend: backend);
                if (!File.Exists(helperVi))
                {
                    step["helper"] = JsonNode.Parse(built);
                    return Fail(step, "The clean-up helper could not be generated.");
                }
            }
        }

        var run = JsonNode.Parse(await new RunTools(connection).RunViAndReadValuesAsync(
            helperVi, new JsonObject { ["vi path"] = full }.ToJsonString(),
            timeoutSeconds: timeoutSeconds, backend: backend, ct: ct)) as JsonObject;
        var error = CarayaRunTools.ErrorOut(run?["values"] as JsonObject);
        var code = error?["code"]?.GetValue<int?>();
        var saved = File.GetLastWriteTimeUtc(full) > writtenBefore;
        step["helperErrorCode"] = code;
        step["helperErrorSource"] = error?["source"]?.GetValue<string>();
        step["saved"] = saved;
        if (kind == Panel && code is 0 && Arranged(run?["values"] as JsonObject) is false)
        {
            step["ok"] = true;
            step["skipped"] = true;
            step["note"] = "The front panel holds a tab control or a splitter, on which LabVIEW's " +
                           "arrangement answers with a modal dialog, so it was left as generated.";
            return step;
        }
        if (kind == Constants && run?["values"] is JsonObject counts)
            foreach (var (field, key) in new[] { ("constants seen", "constantsSeen"), ("strings escaped", "stringsEscaped"),
                                                 ("arrays sized", "arraysSized") })
                if (counts[field] is JsonObject entry) step[key] = (entry["value"] ?? entry["literal"])?.DeepClone();
        if (code is not 0 || !saved)
        {
            step["run"] = run;
            return Fail(step, code is null
                ? $"The clean-up helper's error out could not be read, so nothing says the {kind.What} " +
                  "was cleaned up. The VI is as it was generated."
                : code != 0
                    ? $"LabVIEW answered error {code} to the clean-up; the VI is as it was generated."
                    : "The helper answered no error but the file was not rewritten, so the clean-up " +
                      "did not reach it.");
        }

        // COMPILED CODE A LabVIEW SAVE BROUGHT IN goes back out - only when the file had none
        // before, so a VI that came with it (NI's converter) is not changed here.
        if (!compiledBefore && BulkTools.ContainsCompiledCode(full))
        {
            var strip = await StripCompiledAsync(full, timeoutSeconds, ct);
            step["compiledCodeStripped"] = strip;
            if (BulkTools.ContainsCompiledCode(full))
                return Fail(step, $"The {kind.What} was cleaned up and saved, and LabVIEW's save wrote " +
                                  "COMPILED CODE into a VI that had none; stripping it again failed. " +
                                  "Read compiledCodeStripped.");
        }
        step["ok"] = true;
        step["note"] = kind.Done +
                       (compiledBefore ? " (it carried compiled code before, and still does)." : ", source only.");
        return step;
    }

    /// <summary>
    /// NI VISION'S IMAGE DISPLAY on a generated panel (user feedback of 2026-11-17: with only the
    /// plain IMAQ Image refnum control an agent drew bounding boxes into a 2D Picture instead).
    /// The AIXML asks for it as <c>style="Image Display"</c> (or <c>(Classic)</c>, <c>(Silver)</c>)
    /// on a <c>ref{GenClassTagFlatten.IMAQImage.IMAQImage}</c>; the composer writes the plain refnum
    /// and reports <c>imageDisplay &lt;label&gt;|&lt;ctl&gt;</c>, and this step REPLACES each one with
    /// NI's .ctl from <c>vi.lib\vision\Image Display Controls.llb</c> through <c>{LV.Control}</c>
    /// <c>Replace</c>, saving in place. Composing the plug-in object (className ImageControl,
    /// nivision.dll) directly gave a panel LabVIEW refused to load, every field identical to NI's;
    /// the Replace gives the object LabVIEW drops from the palette (docs/imaq-support.md).
    /// </summary>
    internal const string ImageDisplayHelperFileName = "lvai_replace_image_display.xml";

    /// <summary>The prefix of the composer's report line naming an Image Display to place.</summary>
    internal const string ImageDisplayReportPrefix = "imageDisplay ";

    /// <summary>(label, .ctl file name) of every Image Display a composer report asks for.</summary>
    internal static List<(string Label, string Ctl)> ImageDisplaysIn(JsonArray? report) =>
        report is null ? [] :
        [.. report.Select(r => r?.GetValue<string>() ?? "")
                  .Where(r => r.StartsWith(ImageDisplayReportPrefix, StringComparison.Ordinal))
                  .Select(r => r[ImageDisplayReportPrefix.Length..].Split('|', 2))
                  .Where(p => p.Length == 2 && p[0].Length > 0)
                  .Select(p => (p[0], p[1]))];

    /// <summary>Where NI Vision Common keeps its display controls on this station, or null:
    /// the add-ons LabVIEW loads first, then the installation's own vi.lib.</summary>
    internal static string? ImageDisplayLlb()
    {
        const string relative = @"vi.lib\vision\Image Display Controls.llb";
        var context = LabViewContext.Resolve();
        var roots = context.SelectedAddons().Select(a => a.Folder).ToList();
        if (context.ExePath is { } exe && Path.GetDirectoryName(exe) is { } install) roots.Add(install);
        return roots.Select(r => Path.Combine(r, relative)).FirstOrDefault(File.Exists);
    }

    /// <summary>The `imageDisplay` step: every display of <paramref name="displays"/> replaced and
    /// the VI saved; compiled code a save brought in is stripped again. Never throws for a LabVIEW
    /// refusal: read `ok`, and `replaced` / `failed` per control.</summary>
    public async Task<JsonObject> RunImageDisplaysAsync(string viPath, string backend,
                                                        IReadOnlyList<(string Label, string Ctl)> displays,
                                                        int timeoutSeconds, CancellationToken ct)
    {
        var full = Path.GetFullPath(viPath);
        var step = new JsonObject { ["step"] = "imageDisplay", ["backend"] = backend };
        if (backend != AixmlBackend.PyLabview)
            return Fail(step, "An Image Display is placed after the pylabview composer only; NI's " +
                              "converter builds the IMAQ Image itself wrongly (docs/imaq-support.md).");
        if (ImageDisplayLlb() is not { } llb)
            return Fail(step, "NI Vision Common's Image Display Controls.llb was not found in the add-ons " +
                              "LabVIEW loads or in its vi.lib - the controls stay plain IMAQ Image refnums.");
        var (helperVi, problem) = await ComposedHelpers.EnsureAsync(ImageDisplayHelperFileName, timeoutSeconds, ct);
        if (helperVi is null) return Fail(step, "The Image Display helper could not be composed: " + problem);

        var compiledBefore = BulkTools.ContainsCompiledCode(full);
        var replaced = new JsonArray();
        var failed = new JsonArray();
        foreach (var (label, ctl) in displays)
        {
            var run = JsonNode.Parse(await new RunTools(connection).RunViAndReadValuesAsync(
                helperVi, new JsonObject
                {
                    ["vi path"] = full, ["control name"] = label, ["ctl path"] = Path.Combine(llb, ctl),
                }.ToJsonString(), timeoutSeconds: timeoutSeconds, backend: backend, ct: ct)) as JsonObject;
            var error = CarayaRunTools.ErrorOut(run?["values"] as JsonObject);
            if (error?["code"]?.GetValue<int?>() is 0)
                replaced.Add(new JsonObject { ["control"] = label, ["ctl"] = ctl });
            else
                failed.Add(new JsonObject
                {
                    ["control"] = label, ["ctl"] = ctl,
                    ["code"] = error?["code"]?.DeepClone(), ["source"] = error?["source"]?.DeepClone(),
                });
        }
        step["replaced"] = replaced;
        if (failed.Count > 0) step["failed"] = failed;
        if (!compiledBefore && BulkTools.ContainsCompiledCode(full))
            step["compiledCodeStripped"] = await StripCompiledAsync(full, timeoutSeconds, ct);
        if (failed.Count > 0)
            return Fail(step, $"{failed.Count} of {displays.Count} Image Display(s) were not placed and " +
                              "stay plain IMAQ Image refnum controls - read `failed`.");
        if (BulkTools.ContainsCompiledCode(full) && !compiledBefore)
            return Fail(step, "The Image Display was placed and LabVIEW's save wrote COMPILED CODE; " +
                              "stripping it again failed. Read compiledCodeStripped.");
        step["ok"] = true;
        step["note"] = $"{replaced.Count} IMAQ Image control(s) replaced with NI Vision's Image Display " +
                       "and the VI saved in place, source only.";
        return step;
    }

    /// <summary>
    /// A DQMH module's Main.vi: named Main.vi, beside the two event clusters every module folder
    /// carries. The DQMH tools never clean up at all; this guards every other route to the same file.
    /// </summary>
    internal static bool IsDqmhMain(string viPath)
    {
        if (!string.Equals(Path.GetFileName(viPath), "Main.vi", StringComparison.OrdinalIgnoreCase))
            return false;
        var folder = Path.GetDirectoryName(viPath);
        return folder is not null &&
               File.Exists(Path.Combine(folder, "Request Events--cluster.ctl")) &&
               File.Exists(Path.Combine(folder, "Broadcast Events--cluster.ctl"));
    }

    /// <summary>The panel helper's `arranged` boolean, read off either backend's answer; null when
    /// it is not there.</summary>
    internal static bool? Arranged(JsonObject? values)
    {
        if (values?["arranged"] is not JsonObject entry) return null;
        var text = (entry["literal"] ?? entry["value"])?.ToString()?.Trim().ToLowerInvariant();
        return text switch
        {
            "true" or "1" => true,
            "false" or "0" => false,
            _ => entry["xml"]?.GetValue<string>() is { } xml
                ? xml.Contains("<Val>1</Val>") || xml.Contains("<Val>TRUE</Val>")
                : null,
        };
    }

    /// <summary>Extract, pylv-strip-compiled.py, rebuild - the same three steps pylv_apply ends with.</summary>
    internal async Task<JsonObject> StripCompiledAsync(string viPath, int timeoutSeconds, CancellationToken ct)
    {
        var answer = new JsonObject();
        if (PyLabview.Locate() is not { } bundle || StatusTools.ScriptsDirectory() is not { } scripts)
        {
            answer["ok"] = false;
            answer["note"] = "pylabview or the scripts folder is not available.";
            return answer;
        }
        var directory = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "cleanup", Path.GetRandomFileName());
        try
        {
            var pylv = new PyLabviewTools(connection);
            var extract = JsonNode.Parse(await pylv.ExtractAsync(viPath, directory, annotate: false,
                                                                 timeoutSeconds, ct: ct));
            if (extract?["mainXml"]?.GetValue<string>() is not { } mainXml)
            {
                answer["ok"] = false;
                answer["extract"] = extract?.DeepClone();
                return answer;
            }
            var strip = await EventStructureTools.RunScriptAsync(bundle, scripts, "pylv-strip-compiled.py",
                [directory, Path.GetFileNameWithoutExtension(mainXml)], "strip", timeoutSeconds, ct);
            if (strip["exitCode"]?.GetValue<int>() != 0)
            {
                answer["ok"] = false;
                answer["strip"] = strip;
                return answer;
            }
            var rebuild = JsonNode.Parse(await pylv.RebuildAsync(mainXml, viPath, timeoutSeconds, ct: ct));
            answer["ok"] = rebuild?["ok"]?.GetValue<bool>() == true && !BulkTools.ContainsCompiledCode(viPath);
            if (answer["ok"]?.GetValue<bool>() != true) answer["rebuild"] = rebuild?.DeepClone();
            return answer;
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }

    /// <summary>
    /// A VI this server just saved INSIDE an open project - a DQMH Main.vi after
    /// lvai_dqmh_place_handler, an override after an AF hook tool - made source only (the user's
    /// decision of 2026-11-12: Delacor's and NI's providers write compiled code into those VIs, and
    /// our saves kept it). The strip is a pylabview edit, which needs the project CLOSED (CLAUDE.md),
    /// so the project is closed (a save), the VI stripped and marked `SourceOnly="1"`, and the
    /// project opened again and made active, because the next DQMH or AF call needs it. Nothing
    /// happens to a VI that is source only already. Delacor's next scripting run saves Main.vi with
    /// compiled code and `SourceOnly="0"` again (measured 2026-11-12), so every placement pays it.
    /// </summary>
    internal async Task<JsonObject> SourceOnlyInProjectAsync(string viPath, string projectPath,
                                                             int timeoutSeconds, CancellationToken ct)
    {
        var step = new JsonObject { ["step"] = "sourceOnly", ["vi"] = viPath };
        if (!BulkTools.ContainsCompiledCode(viPath))
        {
            step["ok"] = true;
            step["skipped"] = "The VI is source only already.";
            return step;
        }
        if (ParallelCalls.Shared.ProjectChangeRefusalFromInside() is { } parallel)
        {
            // NOT while other agents share this LabVIEW: closing the project under them raised a
            // modal dialog that stalled every agent (cold ATM build, 2026-11-18). The strip waits
            // for the orchestrator's next close of this project.
            DeferredSourceOnly.Add(viPath, projectPath);
            step["ok"] = true;
            step["deferred"] = true;
            step["sourceOnly"] = false;
            step["projectActive"] = true;
            step["note"] = "DEFERRED: the project was NOT closed for the strip, because " + parallel +
                           " The VI keeps its compiled code until the orchestrator closes this project " +
                           "with lvai_close_active_project, which strips it then (`deferredSourceOnly`).";
            return step;
        }
        var closed = await new CloseTools(connection).CloseActiveProjectAsync(
            projectPath: Path.GetFullPath(projectPath), timeoutSeconds: timeoutSeconds, ct: ct,
            backend: BackendRoute.Current);
        step["closeProject"] = SafeParse(closed);
        step["strip"] = await StripCompiledAsync(viPath, timeoutSeconds, ct);
        var (opened, openFailure) = await new HousekeepingHelpers(connection).OpenProjectAsync(projectPath, timeoutSeconds, ct);
        step["reopenProject"] = openFailure is null ? opened?.DeepClone() : SafeParse(openFailure);
        var stripped = !BulkTools.ContainsCompiledCode(viPath);
        step["sourceOnly"] = stripped;
        step["projectActive"] = openFailure is null;
        step["ok"] = stripped && openFailure is null;
        step["note"] = !stripped
            ? "The VI still carries compiled code; read strip."
            : openFailure is not null
                ? "The VI is source only now, but the project did not become active again - open it with lvai_open_file before the next call."
                : "Compiled code removed, the VI marked source only; the project is open and active again.";
        return step;
    }

    /// <summary>
    /// The layout step's note says the VI "carried compiled code before, and still does" - true when
    /// it was written, and overtaken by a <see cref="SourceOnlyInProjectAsync"/> that stripped it
    /// right after (Branch_Retest, 2026-11-12). The note is brought up to date.
    /// </summary>
    internal static void NoteStripped(JsonObject? cleanUp, JsonObject? sourceOnly)
    {
        if (cleanUp?["note"]?.GetValue<string>() is not { } note
            || sourceOnly?["sourceOnly"]?.GetValue<bool>() != true || sourceOnly["skipped"] is not null) return;
        const string stale = " (it carried compiled code before, and still does).";
        if (note.EndsWith(stale, StringComparison.Ordinal))
            cleanUp["note"] = note[..^stale.Length] + "; its compiled code was removed afterwards (read sourceOnly).";
    }

    private static JsonNode? SafeParse(string text)
    {
        try { return JsonNode.Parse(text); }
        catch (System.Text.Json.JsonException) { return text; }
    }

    internal const string FanRouteScript = "lvbd_fan_route.py";

    /// <summary>
    /// Extract, lvbd_fan_route.py, rebuild: each constant fan's wires get staggered geometry of our
    /// own - two or more constants into one node, which LabVIEW's Clean Up Wire lays out one wire
    /// at a time and may cross (Find Account's column constants, 2026-10-18). Runs AFTER the
    /// layout's save, whose Clean Up Wire would replace it, on a VI LabVIEW does not hold; the
    /// VI is rebuilt only when a table changed. A VI carrying compiled code is left alone, as every
    /// pylabview edit in this repository leaves it (CLAUDE.md, "close the project").
    /// </summary>
    internal async Task<JsonObject> FanRouteAsync(string viPath, int timeoutSeconds, CancellationToken ct,
                                                 IReadOnlyList<LabVIEWMcp.Layout.LayoutCommentSize>? comments = null)
    {
        var answer = new JsonObject();
        if (BulkTools.ContainsCompiledCode(viPath))
        {
            answer["ok"] = true;
            answer["skipped"] = "The VI carries compiled code; its wires are left as LabVIEW routed them.";
            return answer;
        }
        if (PyLabview.Locate() is not { } bundle || StatusTools.ScriptsDirectory() is not { } scripts)
        {
            answer["ok"] = false;
            answer["note"] = "pylabview or the scripts folder is not available.";
            return answer;
        }
        var directory = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "fanroute", Path.GetRandomFileName());
        try
        {
            var pylv = new PyLabviewTools(connection);
            var extract = JsonNode.Parse(await pylv.ExtractAsync(viPath, directory, annotate: false,
                                                                 timeoutSeconds, ct: ct));
            if (extract?["mainXml"]?.GetValue<string>() is not { } mainXml)
            {
                answer["ok"] = false;
                answer["extract"] = extract?.DeepClone();
                return answer;
            }
            var heap = Path.Combine(directory, Path.GetFileNameWithoutExtension(mainXml) + "_BDHb.xml");
            if (!File.Exists(heap))
            {
                answer["ok"] = true;
                answer["wiresRewritten"] = 0;
                answer["note"] = "No block-diagram heap in the file.";
                return answer;
            }
            // comments the planner wrapped anew: their size goes into the file with the wires (7z)
            var args = new List<string> { heap };
            if (comments is { Count: > 0 })
            {
                var sizes = Path.Combine(directory, "comments.json");
                await File.WriteAllTextAsync(sizes, new JsonArray(comments.Select(c => (JsonNode)new JsonObject
                {
                    ["text"] = c.Text, ["w"] = c.W, ["h"] = c.H,
                }).ToArray()).ToJsonString(), ct);
                args.Add("--comments");
                args.Add(sizes);
            }
            var run = await EventStructureTools.RunScriptAsync(bundle, scripts, FanRouteScript, args.ToArray(), "fanRoute",
                                                               timeoutSeconds, ct);
            if (run["exitCode"]?.GetValue<int>() != 0)
            {
                answer["ok"] = false;
                answer["fanRoute"] = run;
                return answer;
            }
            var (fans, rewritten) = ParseFanRoute(run["stdout"]?.GetValue<string>());
            answer["fans"] = fans;
            answer["wiresRewritten"] = rewritten;
            // wires LabVIEW drew the long way, given the plain step (docs/diagram-layout.md 6m)
            answer["detours"] = ParseDetours(run["stdout"]?.GetValue<string>());
            // fan-out wires given a tree of our own instead of Clean Up Wire's (docs/diagram-layout.md 7d)
            answer["trees"] = ParseTrees(run["stdout"]?.GetValue<string>());
            var resized = ParseComments(run["stdout"]?.GetValue<string>());
            if (resized > 0) answer["commentsResized"] = resized;
            if (rewritten == 0 && resized == 0)
            {
                answer["ok"] = true;
                return answer;
            }
            var rebuild = JsonNode.Parse(await pylv.RebuildAsync(mainXml, viPath, timeoutSeconds, ct: ct));
            answer["ok"] = rebuild?["ok"]?.GetValue<bool>() == true && !BulkTools.ContainsCompiledCode(viPath);
            if (answer["ok"]?.GetValue<bool>() != true) answer["rebuild"] = rebuild?.DeepClone();
            return answer;
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }

    /// <summary>ONE EXTRACTION OF A VI SHARED BY THE STEPS OF A FILE LAYOUT: the dump, the comment
    /// arrows, the plan write and the post pass each extracted the VI, and the last two each
    /// rebuilt it - four extractions and two rebuilds, 8.0 of the 8.2 s the layout of a DQMH
    /// Main.vi took (measured 2026-12-04: one extraction 1.0 s, one rebuild 2.0 s). Dirty: the heap
    /// holds changes the file does not have yet.</summary>
    internal sealed class SharedExtract
    {
        public required string Directory { get; init; }
        public required string MainXml { get; init; }
        public required string Heap { get; init; }
        public bool Dirty { get; set; }
    }

    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SharedExtract> Shared =
        new(StringComparer.OrdinalIgnoreCase);

    internal async Task<SharedExtract?> ShareAsync(string viPath, int timeoutSeconds, CancellationToken ct)
    {
        var directory = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "shared", Path.GetRandomFileName());
        var extract = JsonNode.Parse(await new PyLabviewTools(connection).ExtractAsync(viPath, directory, annotate: false, timeoutSeconds, ct: ct));
        if (extract?["mainXml"]?.GetValue<string>() is not { } mainXml)
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
            return null;
        }
        var shared = new SharedExtract
        {
            Directory = directory, MainXml = mainXml,
            Heap = Path.Combine(directory, Path.GetFileNameWithoutExtension(mainXml) + "_BDHb.xml"),
        };
        Shared[viPath] = shared;
        return shared;
    }

    /// <summary>Writes what the shared heap holds into the file, if it holds more than the file.</summary>
    internal async Task<bool> FlushAsync(string viPath, int timeoutSeconds, CancellationToken ct)
    {
        if (!Shared.TryGetValue(viPath, out var shared) || !shared.Dirty) return true;
        var rebuild = JsonNode.Parse(await new PyLabviewTools(connection).RebuildAsync(shared.MainXml, viPath, timeoutSeconds, ct: ct));
        shared.Dirty = false;
        return rebuild?["ok"]?.GetValue<bool>() == true;
    }

    internal static void Unshare(string viPath)
    {
        if (!Shared.TryRemove(viPath, out var shared)) return;
        try { Directory.Delete(shared.Directory, recursive: true); } catch { /* best effort */ }
    }

    internal const string ClusterIconsScript = "lvbd_cluster_icons.py";

    /// <summary>1: the file route views every expanded cluster constant as an icon before it
    /// lays the diagram out, as the composer writes one since 2026-12-08 (the user's review that
    /// day: a VI generated before kept its full `Display` cluster). 0: left as they are. Also off
    /// with LABVIEWMCP_LAYOUT_CLUSTER_ICONS=0.</summary>
    internal static int ClusterConstantsAsIcons = 1;

    /// <summary>The cluster constants of the SHARED heap viewed as icons (lvbd_cluster_icons.py),
    /// before the dump reads it, so the plan sees their icon size. Answers how many, or null where
    /// the step did not run - no shared extraction, the switch off, the script failed.</summary>
    internal async Task<int?> ClusterIconsAsync(string viPath, int timeoutSeconds, CancellationToken ct)
    {
        if (ClusterConstantsAsIcons != 1 || Environment.GetEnvironmentVariable("LABVIEWMCP_LAYOUT_CLUSTER_ICONS") == "0")
            return null;
        if (!Shared.TryGetValue(viPath, out var shared) || !File.Exists(shared.Heap)) return null;
        if (PyLabview.Locate() is not { } bundle || StatusTools.ScriptsDirectory() is not { } scripts) return null;
        var run = await EventStructureTools.RunScriptAsync(bundle, scripts, ClusterIconsScript, [shared.Heap], "clusterIcons",
                                                           timeoutSeconds, ct);
        if (run["exitCode"]?.GetValue<int>() != 0) return null;
        var m = System.Text.RegularExpressions.Regex.Match(run["stdout"]?.GetValue<string>() ?? "", @"clusters as icons (\d+)");
        if (!m.Success) return null;
        var count = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        if (count > 0) shared.Dirty = true;
        return count;
    }

    internal const string LayoutWriteScript = "lvbd_layout_write.py";
    internal const string FileDumpScript = "lvbd_file_dump.py";

    /// <summary>THE FILE ROUTE (LABVIEWMCP_LAYOUT_READ=file): the layout dump read from the file - extract, lvbd_file_dump.py - with no
    /// LabVIEW.</summary>
    internal async Task<(List<string>? Lines, string? Failure)> FileDumpAsync(string viPath, int timeoutSeconds, CancellationToken ct)
    {
        if (PyLabview.Locate() is not { } bundle || StatusTools.ScriptsDirectory() is not { } scripts)
            return (null, Json.Error("noPylabview", "pylabview or the scripts folder is not available."));
        var directory = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "filedump", Path.GetRandomFileName());
        try
        {
            string heap;
            if (Shared.TryGetValue(viPath, out var shared))
            {
                Directory.CreateDirectory(directory);
                heap = shared.Heap;
            }
            else
            {
                var extract = JsonNode.Parse(await new PyLabviewTools(connection).ExtractAsync(viPath, directory, annotate: false, timeoutSeconds, ct: ct));
                if (extract?["mainXml"]?.GetValue<string>() is not { } mainXml)
                    return (null, Json.Error("extractFailed", "The VI could not be extracted.", new { viPath }));
                heap = Path.Combine(directory, Path.GetFileNameWithoutExtension(mainXml) + "_BDHb.xml");
            }
            var output = Path.Combine(directory, "dump.txt");
            var run = await EventStructureTools.RunScriptAsync(bundle, scripts, FileDumpScript, [heap, output], "fileDump", timeoutSeconds, ct);
            if (run["exitCode"]?.GetValue<int>() != 0 || !File.Exists(output))
                return (null, Json.Error("fileDumpFailed", run.ToJsonString()));
            return ((await File.ReadAllLinesAsync(output, ct)).ToList(), null);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }

    /// <summary>THE FILE ROUTE: extract, lvbd_layout_write.py, rebuild - the plan's positions written into
    /// the block-diagram heap. The VI must not be held by LabVIEW.</summary>
    internal async Task<JsonObject> WritePlanAsync(string viPath, JsonObject filePlan, string work,
                                                  int timeoutSeconds, CancellationToken ct, bool defer = false)
    {
        var answer = new JsonObject { ["ok"] = false };
        if (PyLabview.Locate() is not { } bundle || StatusTools.ScriptsDirectory() is not { } scripts)
        {
            answer["note"] = "pylabview or the scripts folder is not available.";
            return answer;
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var directory = Path.Combine(work, "write");
        Directory.CreateDirectory(directory);
        var planPath = Path.Combine(work, "plan.json");
        await File.WriteAllTextAsync(planPath, filePlan.ToJsonString(), ct);
        answer["planPath"] = planPath;
        var pylv = new PyLabviewTools(connection);
        string mainXml, heap;
        Shared.TryGetValue(viPath, out var shared);
        if (shared is not null) (mainXml, heap) = (shared.MainXml, shared.Heap);
        else
        {
            var extract = JsonNode.Parse(await pylv.ExtractAsync(viPath, directory, annotate: false, timeoutSeconds, ct: ct));
            if (extract?["mainXml"]?.GetValue<string>() is not { } extracted)
            {
                answer["extract"] = extract?.DeepClone();
                return answer;
            }
            mainXml = extracted;
            heap = Path.Combine(directory, Path.GetFileNameWithoutExtension(mainXml) + "_BDHb.xml");
        }
        answer["extractMs"] = clock.ElapsedMilliseconds;
        var run = await EventStructureTools.RunScriptAsync(bundle, scripts, LayoutWriteScript, [heap, planPath], "layoutWrite",
                                                           timeoutSeconds, ct);
        answer["scriptMs"] = clock.ElapsedMilliseconds;
        try { answer["write"] = JsonNode.Parse(run["stdout"]?.GetValue<string>() ?? "null"); }
        catch (System.Text.Json.JsonException) { answer["write"] = run.DeepClone(); }
        if (run["exitCode"]?.GetValue<int>() != 0)
        {
            answer["run"] = run.DeepClone();
            return answer;
        }
        if (shared is not null && defer)
        {
            // the post pass works on the same heap and rebuilds once for both
            shared.Dirty = true;
            answer["rebuildDeferred"] = true;
            answer["ok"] = true;
            return answer;
        }
        var rebuild = JsonNode.Parse(await pylv.RebuildAsync(mainXml, viPath, timeoutSeconds, ct: ct));
        answer["rebuildMs"] = clock.ElapsedMilliseconds;
        answer["ok"] = rebuild?["ok"]?.GetValue<bool>() == true;
        if (answer["ok"]?.GetValue<bool>() != true) answer["rebuild"] = rebuild?.DeepClone();
        return answer;
    }

    /// <summary>"comments N" of lvbd_fan_route.py: the comments it gave the planned size.</summary>
    internal static int ParseComments(string? stdout)
    {
        var m = System.Text.RegularExpressions.Regex.Match(stdout ?? "", @"^comments (\d+)", System.Text.RegularExpressions.RegexOptions.Multiline);
        return m.Success ? int.Parse(m.Groups[1].Value) : 0;
    }

    internal const string PostLayoutScript = "lvbd_post_layout.py";

    /// <summary>
    /// The router (<see cref="FanRouteAsync"/>), the window's view (<see cref="FitViewAsync"/>) and
    /// the wire metrics in ONE extraction, one process and at most one rebuild: each step had its
    /// own extraction and the first two a rebuild of their own (2026-12-02, docs/diagram-layout.md
    /// 7aa). Answers the three steps' answers as they did, null where the VI carries compiled code
    /// or pylabview is missing - the caller then takes the separate steps.
    /// </summary>
    internal async Task<(JsonObject Routing, JsonObject View, WireMetrics? Metrics)?> PostLayoutAsync(
        string viPath, bool route, IReadOnlyList<LabVIEWMcp.Layout.LayoutCommentSize>? comments,
        int timeoutSeconds, CancellationToken ct)
    {
        if (BulkTools.ContainsCompiledCode(viPath)) return null;
        if (PyLabview.Locate() is not { } bundle || StatusTools.ScriptsDirectory() is not { } scripts) return null;
        var directory = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "postlayout", Path.GetRandomFileName());
        try
        {
            var pylv = new PyLabviewTools(connection);
            string mainXml, heap;
            Shared.TryGetValue(viPath, out var shared);
            if (shared is not null)
            {
                Directory.CreateDirectory(directory);
                (mainXml, heap) = (shared.MainXml, shared.Heap);
            }
            else
            {
                var extract = JsonNode.Parse(await pylv.ExtractAsync(viPath, directory, annotate: false, timeoutSeconds, ct: ct));
                if (extract?["mainXml"]?.GetValue<string>() is not { } extracted) return null;
                mainXml = extracted;
                heap = Path.Combine(directory, Path.GetFileNameWithoutExtension(mainXml) + "_BDHb.xml");
            }
            var routing = new JsonObject();
            var view = new JsonObject();
            if (!File.Exists(heap))
            {
                routing["ok"] = true;
                routing["wiresRewritten"] = 0;
                routing["note"] = "No block-diagram heap in the file.";
                view["ok"] = true;
                view["fitted"] = false;
                return (routing, view, null);
            }
            var args = new List<string> { heap };
            if (!route) args.Add("--no-route");
            if (route && comments is { Count: > 0 })
            {
                var sizes = Path.Combine(directory, "comments.json");
                await File.WriteAllTextAsync(sizes, new JsonArray(comments.Select(c => (JsonNode)new JsonObject
                {
                    ["text"] = c.Text, ["w"] = c.W, ["h"] = c.H,
                }).ToArray()).ToJsonString(), ct);
                args.Add("--comments");
                args.Add(sizes);
            }
            var run = await EventStructureTools.RunScriptAsync(bundle, scripts, PostLayoutScript, args.ToArray(), "postLayout",
                                                               timeoutSeconds, ct);
            if (run["exitCode"]?.GetValue<int>() != 0) return null;
            var stdout = run["stdout"]?.GetValue<string>();
            var (fans, rewritten) = ParseFanRoute(stdout);
            var resized = ParseComments(stdout);
            if (route)
            {
                routing["fans"] = fans;
                routing["wiresRewritten"] = rewritten;
                routing["detours"] = ParseDetours(stdout);
                routing["trees"] = ParseTrees(stdout);
                if (resized > 0) routing["commentsResized"] = resized;
            }
            var fitted = ParseFitView(stdout);
            view["fitted"] = fitted is not null;
            if (fitted is not null) view["view"] = fitted;
            var metricsLine = (stdout ?? "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("metrics "));
            var metrics = metricsLine is null ? null : ParseWireMetrics(metricsLine["metrics ".Length..]);
            var ok = true;
            if (rewritten > 0 || resized > 0 || fitted is not null || shared is { Dirty: true })
            {
                var rebuild = JsonNode.Parse(await pylv.RebuildAsync(mainXml, viPath, timeoutSeconds, ct: ct));
                if (shared is not null) shared.Dirty = false;
                ok = rebuild?["ok"]?.GetValue<bool>() == true && !BulkTools.ContainsCompiledCode(viPath);
                if (!ok) routing["rebuild"] = rebuild?.DeepClone();
            }
            routing["ok"] = ok;
            view["ok"] = ok;
            return (routing, view, metrics);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }

    internal const string WireMetricsScript = "lvbd_wire_metrics.py";

    /// <summary>How a saved diagram's wires are drawn (lvbd_wire_metrics.py): bends, wire length
    /// and backward segments, read from the file with no LabVIEW.</summary>
    internal sealed record WireMetrics(int Wires, int Bends, int Length, int Backward, int Undecoded)
    {
        public double BendsPerWire => Wires == 0 ? 0 : (double)Bends / Wires;
        public JsonObject ToJson() => new()
        {
            ["wires"] = Wires, ["bends"] = Bends, ["bendsPerWire"] = Math.Round(BendsPerWire, 2),
            ["length"] = Length, ["backward"] = Backward, ["undecoded"] = Undecoded,
        };
    }

    /// <summary>The script's one JSON line for one VI; null when it carries an error or no counts.</summary>
    internal static WireMetrics? ParseWireMetrics(string? stdout)
    {
        foreach (var line in (stdout ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!line.StartsWith('{')) continue;
            try
            {
                if (JsonNode.Parse(line) is not JsonObject o || o["error"] is not null || o["wires"] is null) continue;
                return new WireMetrics(o["wires"]!.GetValue<int>(), o["bends"]!.GetValue<int>(), o["length"]!.GetValue<int>(),
                                       o["backward"]!.GetValue<int>(), o["undecoded"]?.GetValue<int>() ?? 0);
            }
            catch (System.Text.Json.JsonException) { }
        }
        return null;
    }

    /// <summary>lvbd_wire_metrics.py on a saved VI LabVIEW does not hold; null when it could not be read.</summary>
    internal async Task<WireMetrics?> WireMetricsAsync(string viPath, int timeoutSeconds, CancellationToken ct)
    {
        if (PyLabview.Locate() is not { } bundle || StatusTools.ScriptsDirectory() is not { } scripts) return null;
        var run = await EventStructureTools.RunScriptAsync(bundle, scripts, WireMetricsScript, [viPath], "wireMetrics",
                                                           timeoutSeconds, ct);
        return run["exitCode"]?.GetValue<int>() == 0 ? ParseWireMetrics(run["stdout"]?.GetValue<string>()) : null;
    }

    internal const string FitViewScript = "lvbd_fit_view.py";

    /// <summary>
    /// Extract, lvbd_fit_view.py, rebuild: the block diagram window's view (pBounds) over the
    /// code, 0/0 where the code allows. The layout moves the code and LabVIEW's save keeps the view,
    /// so a VI could open on an empty diagram with its code off to the side (the user's screenshot,
    /// 2026-10-31). Skipped for a VI with compiled code, like the fan routing.
    /// </summary>
    internal async Task<JsonObject> FitViewAsync(string viPath, int timeoutSeconds, CancellationToken ct)
    {
        var answer = new JsonObject();
        if (BulkTools.ContainsCompiledCode(viPath))
        {
            answer["ok"] = true;
            answer["skipped"] = "The VI carries compiled code; its window view is left as it was.";
            return answer;
        }
        if (PyLabview.Locate() is not { } bundle || StatusTools.ScriptsDirectory() is not { } scripts)
        {
            answer["ok"] = false;
            answer["note"] = "pylabview or the scripts folder is not available.";
            return answer;
        }
        var directory = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "fitview", Path.GetRandomFileName());
        try
        {
            var pylv = new PyLabviewTools(connection);
            var extract = JsonNode.Parse(await pylv.ExtractAsync(viPath, directory, annotate: false,
                                                                 timeoutSeconds, ct: ct));
            if (extract?["mainXml"]?.GetValue<string>() is not { } mainXml)
            {
                answer["ok"] = false;
                answer["extract"] = extract?.DeepClone();
                return answer;
            }
            var heap = Path.Combine(directory, Path.GetFileNameWithoutExtension(mainXml) + "_BDHb.xml");
            if (!File.Exists(heap))
            {
                answer["ok"] = true;
                answer["fitted"] = false;
                return answer;
            }
            var run = await EventStructureTools.RunScriptAsync(bundle, scripts, FitViewScript, [heap], "fitView",
                                                               timeoutSeconds, ct);
            if (run["exitCode"]?.GetValue<int>() != 0)
            {
                answer["ok"] = false;
                answer["fitView"] = run;
                return answer;
            }
            var view = ParseFitView(run["stdout"]?.GetValue<string>());
            answer["fitted"] = view is not null;
            if (view is null)
            {
                answer["ok"] = true;
                return answer;
            }
            answer["view"] = view;
            var rebuild = JsonNode.Parse(await pylv.RebuildAsync(mainXml, viPath, timeoutSeconds, ct: ct));
            answer["ok"] = rebuild?["ok"]?.GetValue<bool>() == true && !BulkTools.ContainsCompiledCode(viPath);
            if (answer["ok"]?.GetValue<bool>() != true) answer["rebuild"] = rebuild?.DeepClone();
            return answer;
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }

    /// <summary>The fit script's line: "view fitted (t, l, b, r)" gives the new view; "view unchanged" null.</summary>
    internal static string? ParseFitView(string? stdout)
    {
        var m = System.Text.RegularExpressions.Regex.Match(stdout ?? "", @"view fitted (\([-\d, ]+\))");
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>The script's first line: "fans N, wires rewritten M".</summary>
    internal static (int Fans, int Rewritten) ParseFanRoute(string? stdout)
    {
        var m = System.Text.RegularExpressions.Regex.Match(stdout ?? "", @"fans (\d+), wires rewritten (\d+)");
        return m.Success ? (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) : (0, 0);
    }

    /// <summary>The script's "detours N" line: wires drawn the long way that got the plain step.</summary>
    internal static int ParseDetours(string? stdout)
    {
        var m = System.Text.RegularExpressions.Regex.Match(stdout ?? "", @"detours (\d+)");
        return m.Success ? int.Parse(m.Groups[1].Value) : 0;
    }

    /// <summary>The script's "trees N (...)" line: fan-out wires given a tree of our own.</summary>
    internal static int ParseTrees(string? stdout)
    {
        var m = System.Text.RegularExpressions.Regex.Match(stdout ?? "", @"(?m)^trees (\d+)");
        return m.Success ? int.Parse(m.Groups[1].Value) : 0;
    }

    private static JsonObject Fail(JsonObject step, string note)
    {
        step["ok"] = false;
        step["note"] = note;
        return step;
    }
}
