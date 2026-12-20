using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Lvai;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Two fixed-order sequences, each collapsed into one call.
///
/// WHY THESE TWO AND NOT A GENERAL BULK ENDPOINT. Measured over one full generation session
/// (DaqReadAndTDMS.vi plus its subVI, 2026-08-25): 55 tool-call turns, 810 s of wall clock, and
/// the LabVIEW-side time the tools themselves reported for every writing step added up to
/// **19 s** - 4.2 s across three validates, 11.4 s across three generations, 1.0 s across two
/// extracts, 2.3 s across three rebuilds. The rest was turn latency, which CLAUDE.md already
/// measures at about 7 s per turn. So the thing worth removing is round trips.
///
/// But only where the ORDER IS KNOWN IN ADVANCE. Most of that session's sequence was not bulkable
/// and still is not: `--list` the anchors, then choose a mapping; measure a pane, then decide
/// whether the pattern or the assignment is the wrong half. Each of those needs a human or a model
/// to read the previous answer. Two sequences never do:
///
///   validate -> convert -> measure the pane        (<see cref="GenerateViAsync"/>)
///   close project -> extract -> edit -> rebuild    (<see cref="PyApplyAsync"/>)
///
/// LATENCY IS THE SMALLER HALF OF THE REASON. Both sequences have a step that is easy to skip and
/// expensive to skip. `lvai_convert_aixml_to_vi` cannot see a badly placed connector pane -
/// CLAUDE.md records that shipping twice - so <see cref="GenerateViAsync"/> will not report success
/// without the measurement. `pylv_rebuild` answers with a `gatesNotChecked` list because it cannot
/// check them itself; <see cref="PyApplyAsync"/> is the composition that can, and closing the
/// project first is the gate whose omission wedged a session on 2026-08-24.
///
/// PARALLEL FAN-OUT is the pylabview backend's only (<see cref="GenerationSchedule"/>, 2026-12-17).
/// On NI's service six generate calls issued together took 559 ms against 543 ms one after another -
/// LabVIEW serialises that work - and this comment ruled it out for every backend until then.
/// </summary>
[McpServerToolType]
internal sealed class BulkTools(LvaiConnection connection)
{
    private static readonly JsonSerializerOptions Indented = Json.Answer;

    // ---------------------------------------------------------------- generate

    [McpServerTool(Name = "lvai_generate_vi", Destructive = true, OpenWorld = true,
                   Title = "Validate, generate and pane-check a VI in one call")]
    [Description("""
        Generate: a VI from AIXML in one call - check/repair, validate, convert, connector-pane
        check, diagram layout and size, panel clean-up, icon. Use it instead of calling
        lvai_validate_aixml + lvai_convert_aixml_to_vi + lvai_connector_pane by hand; it stops at
        the first failing step (`failedAtStep`) and returns each step's answer under `steps`.
        A `.vim` target is refused (use lvai_make_malleable). A fault LabVIEW would accept silently
        and that cannot be repaired (`danglingParent`, `uidParentContradictsNesting`,
        `noRequiredInput`) stops it before anything is written.
        REGENERATING AN EXISTING VI (export, edit, generate): its icon is kept when no `icon` is
        given (`keptFromPreviousVi`), and the reader's export names every bound typedef instance
        with ctl=, so the bindings - and the controls' descriptions - come back. Its connector pane
        PATTERN is kept too when no `panePattern` is given (`panePatternKept`): another one breaks
        every caller. One that changed all the same is `panePatternChanged`, with `possibleCallers`.
        `ok` is false when the pane breaches NI's style guide; the corrected conIdx values come back
        to paste into the AIXML. `ok: false` with `paneViolations` > 0 or `failedAtStep:
        execState` still means the .vi WAS WRITTEN. `diagramSize.withinBudget: false` (over
        1920 x 1080) does not fail the call but means fold the named chain into a subVI.
        A Call to your OWN project code works when that code is OPEN in LabVIEW (lvai_open_file
        through its project; for a class, one member): validation refusing ONLY `Unsupported
        SubVI` is converted anyway and gated on executability (`loadedSubVIs`); not loaded, the
        convert answers Error 53 naming the targets. A .ctl is not a Call target; a constant
        feeding a typedef input still needs lvai_bind_typedef_constants.
        A `<Call target="Match Regular Expression.xnode">` places the real XNode (step `xnodes`;
        no capture groups - aixml-reference section 9).
        docs/aixml-call-loaded-vi.md. On success each step is slimmed to its verdict (`execState`,
        `preCheck` and `repairs` lifted to the top); a failed step keeps its whole answer.
        """)]
    public async Task<string> GenerateViToolAsync(
        [Description(@"Absolute path to the source AIXML .xml file")] string aiXmlFilePath,
        [Description(@"Absolute path of the .vi to create - WILL BE OVERWRITTEN")] string viPath,
        [Description("Open the created VI in the LabVIEW editor")] bool openVI = false,
        [Description("Measure the connector pane afterwards and gate `ok` on it")]
        bool measurePane = true,
        [Description("""
            Connector pane PATTERN to put the VI on, e.g. 4815; omit to keep an existing VI's, and
            for LabVIEW.ini's DefaultConPane on a new one. Use it to match an existing pane - the same conIdx means different
            edges on another pattern. Moves no terminal; closes the active project first; the VI
            comes back source-only. docs/pylabview-stale-compiled-code.md.
            """)]
        int? panePattern = null,
        [Description("Local budget in seconds, per step")] int timeoutSeconds = 300,
        CancellationToken ct = default,
        [Description("""
            Render the diagram and report `diagramSize` against the 1920 x 1080 budget, with the
            longest dependency chain. Over budget does not fail the call. False also skips
            clean-up and a NEW icon (for helpers and carriers); an overwritten VI's icon is kept.
            """)]
        bool measureDiagram = true,
        [Description(AixmlBackend.ParameterDescription + """
             On pylabview the validate step is skipped and executability is read instead (the
            composer does not type-check wiring); every step then needs a RUNNING LabVIEW over
            ActiveX, never NI's service.
            """)]
        string? backend = null,
        [Description("""
            Lay out the block diagram with lvai_layout_diagram's engine and save in place before it
            is measured. Omit to follow measureDiagram. Skipped with openVI and for a DQMH Main.vi.
            A failed layout puts the VI back as generated and does not fail the call.
            """)]
        bool? cleanUpDiagram = null,
        [Description("""
            Arrange the FRONT PANEL as LabVIEW's Clean Up Panel does, in the file. Pass false for
            the application's MAIN VI, whose panel is the user interface. Omit to follow
            cleanUpDiagram. A panel with a tab control or splitter is skipped.
            """)]
        bool? cleanUpPanel = null,
        [Description(DefaultIcon.ParameterDescription + """
             Drawn on every deliverable (whenever the diagram is measured); helpers and carriers get
            none.
            """)]
        string? icon = null,
        [Description("Return every step's full answer even on success")] bool verbose = false,
        [Description(ControlLook.StyleParameterDescription)] string? controlStyle = null,
        [Description(ComposerSearch.ProjectPathDescription)] string? projectPath = null,
        [Description(ComposerSearch.SearchDirsDescription)] string? searchDirs = null)
    {
        var (folders, problem) = ComposerSearch.Resolve(projectPath, searchDirs);
        if (problem is not null)
            return Json.Error("badArguments", problem, new { projectPath, searchDirs, nothingWritten = true });
        using var search = ComposerSearch.Use(folders, projectPath);
        if (OnComposer(backend, "lvai_generate_vi") &&
            await new StaleInMemoryGuard(connection).RefusalAsync([viPath], timeoutSeconds, ct) is { } stale)
            return stale;
        var answer = await GenerateViAsync(aiXmlFilePath, viPath, openVI, measurePane, panePattern,
                                           timeoutSeconds, ct, measureDiagram, backend, cleanUpDiagram,
                                           cleanUpPanel, icon, controlStyle);
        return verbose ? answer : CompactGenerateAnswer(answer);
    }

    /// <summary>Whether a call with this <paramref name="backend"/> goes through the pylabview composer.</summary>
    internal static bool OnComposer(string? backend, string tool) =>
        AixmlBackend.TryResolve(backend, tool, out var choice, out _) && choice.Name == AixmlBackend.PyLabview;

    /// <summary>
    /// lvai_generate_vi with every step's whole answer - what the server's own route tools call
    /// (twenty-odd of them parse `steps`), so the compaction of <see cref="GenerateViToolAsync"/>
    /// happens only at the MCP boundary.
    /// </summary>
    public async Task<string> GenerateViAsync(
        string aiXmlFilePath, string viPath, bool openVI = false, bool measurePane = true,
        int? panePattern = null, int timeoutSeconds = 300, CancellationToken ct = default,
        bool measureDiagram = true, string? backend = null, bool? cleanUpDiagram = null,
        bool? cleanUpPanel = null, string? icon = null, string? controlStyle = null)
    {
        if (!AixmlBackend.TryResolve(backend, "lvai_generate_vi", out var choice, out var badBackend))
            return AixmlBackend.Refusal(badBackend);
        // WHAT THE AUTHOR LEFT OUT - uid_parent, self-named outputs - is written back into a copy
        // FIRST, so every step below reads the full document (AixmlShorthand). A file that leaves
        // nothing out is used as it is.
        aiXmlFilePath = AixmlShorthand.ExpandedPath(aiXmlFilePath);
        var (source, xnodes, xnodeRefusal) = XNodeStandIn(aiXmlFilePath);
        if (xnodeRefusal is not null)
            return AixmlTools.WithBackend(Json.Error("xnodeCallRefused", xnodeRefusal,
                new { aiXmlFilePath, nothingWritten = true }), choice);
        var (looked, look) = await ControlLookPlanAsync(source, controlStyle,
                                                        keepTypedefCtl: choice.Name == AixmlBackend.PyLabview,
                                                        timeoutSeconds, ct);
        if (look?.Refusal is { } lookRefusal)
        {
            if (source != aiXmlFilePath && File.Exists(source)) File.Delete(source);
            return AixmlTools.WithBackend(Json.Error("controlLookRefused", lookRefusal,
                new { aiXmlFilePath, nothingWritten = true }), choice);
        }
        // visible= / disabled= / caption= / format= ON grpc: NI's schema is closed (Error -2628 for the whole document), so
        // they are stripped and the answer says which controls lose their state - never in silence
        var (stateless, stateIgnored) = choice.Name == AixmlBackend.PyLabview
            ? (looked, (IReadOnlyList<string>)[]) : FrontPanelStateStripped(looked);
        var cleanDiagram = cleanUpDiagram ?? measureDiagram;
        // A REGENERATION KEEPS THE VI'S ICON: an existing VI's 32x32 icon is read out (pylabview, no
        // LabVIEW) before it is overwritten and put back instead of a derived one - unless an `icon`
        // was asked for. An AF build (request of 2026-11-28, point 9) lost every icon on each edit.
        // WITHOUT measureDiagram TOO since 2026-12-16 (issue #244): keeping an icon draws nothing, and
        // a library member regenerated that way came back blank. With openVI only where the composer
        // writes it: a VI opened in LabVIEW is not saved behind its window.
        var onComposer = choice.Name == AixmlBackend.PyLabview;
        var previous = await ReadPreviousViAsync(viPath, timeoutSeconds, ct);
        var (keptIcon, iconNotKept) = icon is null && (onComposer || !openVI)
            ? (previous.Icon, previous.IconNotKept) : (null, null);
        // AND ITS CONNECTOR PANE PATTERN (issue #251, 2026-12-17): composed on the station's default
        // instead, a regenerated subVI broke every caller ("Bad linkage to subVI") although no conIdx
        // had moved. Composed in, not repaired afterwards, so a pattern the document names wins.
        var keptPattern = onComposer && panePattern is null && AixmlComposer.DefaultPane.Value is null
            ? previous.Pattern : null;
        var existed = File.Exists(viPath);      // a contract stub too: its callers hold the stub's pane
        // ON pylabview THE COMPOSER WRITES THE ICON (2026-12-04): drawn here, before the VI exists,
        // and handed over with --icon - no LabVIEW save, so a pinned save version survives and the
        // icon is no longer among the steps skipped for it
        var composerIcon = onComposer && (keptIcon is not null || (measureDiagram && !openVI))
            ? ComposerIcon(viPath, icon, keptIcon) : null;
        var iconBefore = AixmlComposer.Icon.Value;
        if (composerIcon is { } drawn) AixmlComposer.Icon.Value = (viPath, drawn.Png);
        string answer;
        try
        {
            answer = AixmlTools.WithBackend(await GenerateViCoreAsync(
                stateless, viPath, openVI, measurePane, panePattern, timeoutSeconds, measureDiagram,
                choice, cleanDiagram, cleanUpPanel ?? cleanDiagram, ct, look, keptPattern), choice);
        }
        finally
        {
            AixmlComposer.Icon.Value = iconBefore;
            if (composerIcon is { Folder: { } drawnIn })
                try { Directory.Delete(drawnIn, recursive: true); }
                catch (IOException) { }
            if (stateless != looked && File.Exists(stateless)) File.Delete(stateless);
            if (looked != source && File.Exists(looked)) File.Delete(looked);
            if (source != aiXmlFilePath && File.Exists(source)) File.Delete(source);
        }
        answer = choice.Name == AixmlBackend.PyLabview ? WithUnmeasuredExecutability(answer)
                                                       : WithExecTrailerIgnored(answer, aiXmlFilePath);
        answer = WithFrontPanelStateIgnored(answer, stateIgnored);
        answer = WithLayoutVerdict(answer, cleanDiagram, openVI);
        if (existed) answer = WithPreviousPane(answer, viPath, previous, keptPattern);
        if (iconNotKept is not null && Parsed(answer) is JsonObject unkept && IsTrue(unkept["viExistsNow"]))
        {
            unkept["iconNotKept"] = iconNotKept;
            answer = unkept.ToJsonString(Indented);
        }
        if (xnodes.Count > 0)
            answer = await WithXNodesPlacedAsync(answer, viPath, xnodes, timeoutSeconds, ct);
        try
        {
            if (composerIcon is { } written && Parsed(answer) is JsonObject done && IconWanted(done)
                && DefaultIcon.ComposedStep(ComposerReport(done), viPath, written.Lines,
                                            kept: written.Lines is null) is { } composedStep)
                return DefaultIcon.AppendTo(answer, composedStep);
            return await WithIconAsync(answer, viPath, icon,
                                       (measureDiagram || keptIcon is not null) && !openVI && KeptForOlderLabView(viPath) is null,
                                       choice.Name,
                                       timeoutSeconds, ct, keptIcon);
        }
        finally
        {
            if (previous.Icon is not null)
                try { Directory.Delete(Path.GetDirectoryName(previous.Icon)!, recursive: true); }
                catch (IOException) { }
        }
    }

    /// <summary>
    /// The PNG the composer writes as the icon: the KEPT icon of the VI being overwritten (Lines
    /// null), or one drawn from <paramref name="icon"/>'s lines or the VI's name in a temp folder
    /// the caller deletes. Null for "none", or when drawing failed - LabVIEW's step then runs.
    /// </summary>
    internal static (string Png, (string L1, string? L2, string? L3)? Lines, string? Folder)? ComposerIcon(
        string viPath, string? icon, string? keptIcon)
    {
        if (keptIcon is not null && File.Exists(keptIcon)) return (keptIcon, null, null);
        var folder = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "icons", Guid.NewGuid().ToString("N"));
        try
        {
            return DefaultIcon.RenderForComposer(viPath, icon, DefaultIcon.Kind.Plain, owner: null, folder)
                is { } drawn ? (drawn.Png, drawn.Lines, folder) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The composer's report lines out of a generate answer's convert step.</summary>
    internal static JsonArray? ComposerReport(JsonObject answer) =>
        answer["steps"]?.AsArray()
            .LastOrDefault(s => s?["step"]?.GetValue<string>() == "convert")?["answer"]?["composerReport"] as JsonArray;

    /// <summary>
    /// What a regeneration keeps of the VI it overwrites. Icon: its 32x32 icon as a PNG in a temp
    /// folder the caller deletes, null for LabVIEW's blank default; IconNotKept: why one that may be
    /// there was not read. Pattern: its connector pane pattern, null without a pane or when unread
    /// (PatternNotRead says why); Rotated: the pane is turned, which the composer does not write.
    /// </summary>
    internal sealed record PreviousVi(string? Icon = null, string? IconNotKept = null, int? Pattern = null,
                                      bool Rotated = false, string? PatternNotRead = null);

    /// <summary>The pattern in an extracted front-panel heap, or null for a VI without a pane.</summary>
    internal static (int? Pattern, bool Rotated) PaneOf(string frontPanelHeapXml)
    {
        var start = frontPanelHeapXml.IndexOf("<conPane", StringComparison.Ordinal);
        if (start < 0) return (null, false);
        var pane = frontPanelHeapXml[start..];
        if (pane.IndexOf("</conPane>", StringComparison.Ordinal) is var end and > 0) pane = pane[..end];
        var id = System.Text.RegularExpressions.Regex.Match(pane, @"<conId>(\d+)</conId>");
        if (!id.Success || !pane.Contains("<cons", StringComparison.Ordinal)) return (null, false);
        return (int.Parse(id.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture),
                System.Text.RegularExpressions.Regex.IsMatch(pane, @"<permutation>0*[1-9A-Fa-f]"));
    }

    /// <summary>
    /// The VI about to be overwritten, read with pylabview in ONE extraction and no LabVIEW; an
    /// empty record when there is no VI or no pylabview.
    /// </summary>
    internal async Task<PreviousVi> ReadPreviousViAsync(string viPath, int timeoutSeconds, CancellationToken ct)
    {
        if (!File.Exists(viPath) || PyLabview.Locate() is null) return new();
        var dir = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "kept-icons", Guid.NewGuid().ToString("N")[..12]);
        try
        {
            var answer = await new PyLabviewTools(connection).ExtractAsync(viPath, dir, annotate: false,
                                                                            Math.Min(timeoutSeconds, 45), ct: ct);
            var heap = Directory.Exists(dir)
                ? Directory.EnumerateFiles(dir, "*_FPH*.xml").FirstOrDefault() : null;
            var (pattern, rotated) = heap is null ? (null, false) : PaneOf(await File.ReadAllTextAsync(heap, ct));
            var pane = new PreviousVi(Pattern: pattern, Rotated: rotated,
                PatternNotRead: heap is null ? "pylabview found no front-panel heap in the file." : null);
            var png = Directory.Exists(dir)
                ? Directory.EnumerateFiles(dir, "*_icl8.png").FirstOrDefault() : null;
            if (png is null || DefaultIcon.IsBlankIcon(png))
            {
                var unread = png is null;
                try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
                return pane with { IconNotKept = unread ? IconNotKept("pylabview found no icon in the file.") : null };
            }
            var kept = Path.Combine(dir, "kept-icon.png");
            if (!IconImage.WritePylabviewIcl8AsLabview(png, kept)) File.Copy(png, kept, overwrite: true);
            return pane with { Icon = kept };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
                                  || (e is TimeoutException && !ct.IsCancellationRequested))
        {
            return new(IconNotKept: IconNotKept(e.Message), PatternNotRead: e.Message);
        }

        static string IconNotKept(string why) =>
            "The icon of the VI that was overwritten could not be read, so it was NOT kept: " + why +
            " Set it again with lvai_set_vi_icon.";
    }

    /// <summary>
    /// The pane facts of an OVERWRITTEN VI on a generate answer (issue #251): `panePatternKept`, or
    /// `panePatternChanged` with the callers it breaks, or `panePatternNotRead`. And where the pane
    /// breaches the style guide, the callers a re-indexing would break - a caller binds by SLOT.
    /// </summary>
    internal static string WithPreviousPane(string answer, string viPath, PreviousVi previous, int? keptPattern)
    {
        if (Parsed(answer) is not JsonObject o || !IsTrue(o["viExistsNow"])) return answer;
        // a step that failed before the convert left the OLD file: nothing about it changed
        if (o["steps"]?.AsArray().OfType<JsonObject>().LastOrDefault(s => StepName(s) == "convert") is not { } convert
            || convert["errorCode"] is JsonValue code && code.TryGetValue<int>(out var failed) && failed != 0)
            return answer;
        if (previous.PatternNotRead is { } unread)
        {
            o["panePatternNotRead"] = "The connector pane pattern of the VI that was overwritten could not be " +
                $"read, so it was NOT kept: {unread} If callers report \"Bad linkage to subVI\", generate again with panePattern.";
            return o.ToJsonString(Indented);
        }
        if (previous.Pattern is not { } from) return answer;

        var to = o["panePattern"] is JsonValue measured && measured.TryGetValue<int>(out var m) ? m : ComposedPattern(o);
        var changed = to is { } now && (now != from || previous.Rotated);
        var breach = o["failedAtStep"] is JsonValue at && at.TryGetValue<string>(out var step) && step == "connectorPane";
        if (!changed && keptPattern is not null && to == from) o["panePatternKept"] = from;
        if (changed || breach)
        {
            var (callers, scanned, truncated) = PossibleCallers(viPath);
            var facts = new JsonObject
            {
                ["possibleCallers"] = new JsonArray([.. callers.Select(c => (JsonNode)c)]),
                ["scannedFiles"] = scanned,
                ["scanTruncated"] = truncated,
            };
            const string Scope = " possibleCallers is a byte search of the VI's folder - callers elsewhere are not seen.";
            if (changed)
            {
                facts["from"] = from;
                facts["to"] = to;
                if (previous.Rotated) facts["wasRotated"] = true;
                facts["warning"] = (previous.Rotated
                        ? $"The overwritten VI's pane was pattern {from} TURNED, and the composer writes panes upright. "
                        : $"The connector pane went from pattern {from} to {to}. ") +
                    "Every caller still holds the old pane and is BROKEN (\"Bad linkage to subVI\") until it is " +
                    "regenerated or relinked" + (previous.Rotated ? "." : $"; to keep them, generate again with panePattern {from} " +
                    "and every conIdx within its slots.") + Scope;
                o["panePatternChanged"] = facts;
            }
            else
            {
                facts["warning"] = "Re-indexing the terminals BREAKS every caller of this VI." + Scope;
                o["paneCallers"] = facts;
            }
        }
        return o.ToJsonString(Indented);
    }

    /// <summary>The pattern the composer says it wrote, for an answer whose pane was not measured.</summary>
    private static int? ComposedPattern(JsonObject answer) =>
        ComposerReport(answer)?.Select(l => l?.GetValue<string>() ?? "")
            .Select(l => System.Text.RegularExpressions.Regex.Match(l, @"^connector pane pattern (\d+)$"))
            .Where(x => x.Success)
            .Select(x => (int?)int.Parse(x.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))
            .LastOrDefault();

    /// <summary>
    /// Which connector-pane rule a generation follows. A VI whose file ALREADY EXISTS is being
    /// extended or revised and keeps every flag - code that calls it must keep running. A NEW
    /// deliverable (one whose diagram is measured - helpers, carriers and class methods on their way
    /// into a class pass measureDiagram false) gets the user's rule of 2026-10-31: a required input.
    /// The existence is read BEFORE anything is written, which is the only moment it means "new".
    /// A contract STUB (lvai_generate_contract_stubs) counts as absent: it stands in for the
    /// builder's first version, which is the new VI.
    /// </summary>
    internal static AixmlCheck.PanePolicy PanePolicyFor(string viPath, bool deliverable) =>
        File.Exists(viPath) && !BuildContract.IsStubFile(viPath) ? AixmlCheck.PanePolicy.KeepAsIs
        : deliverable ? AixmlCheck.PanePolicy.NewVi
        : AixmlCheck.PanePolicy.Authored;

    /// <summary>
    /// Whether a generate answer left a VI that will be KEPT: ok, stopped at execState (the gRPC
    /// loaded-subVI route), or - on pylabview - written by the composer and only not executable yet.
    /// That last one is the routine state of a class test whose seeds are still paths, and leaving it
    /// out drew no icon on lvai_generate_class_test's test VI in the cold build of 2026-10-17.
    /// </summary>
    /// <summary>
    /// The `tidyConstants` step of a COMPOSED VI, read from the composer's report line
    /// "constants tidied: H of N labels hidden, S strings as codes, A arrays sized, C clusters as
    /// icons" (the cluster count since 2026-12-08; a line without it is still read).
    /// </summary>
    internal static JsonObject ComposedTidyStep(JsonArray? composerReport)
    {
        var step = new JsonObject { ["step"] = "tidyConstants", ["composed"] = true };
        var line = composerReport?.Select(l => l?.GetValue<string>())
            .FirstOrDefault(l => l?.StartsWith(AixmlComposer.TidyReport, StringComparison.Ordinal) == true);
        var m = line is null ? null : System.Text.RegularExpressions.Regex.Match(line,
            @"(\d+) of (\d+) labels hidden, (\d+) strings as codes, (\d+) arrays sized");
        if (m is { Success: true })
        {
            step["ok"] = true;
            step["labelsHidden"] = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            step["constants"] = int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            step["stringsAsCodes"] = int.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
            step["arraysSized"] = int.Parse(m.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture);
            var icons = System.Text.RegularExpressions.Regex.Match(line!, @"(\d+) clusters as icons");
            if (icons.Success)
                step["clustersAsIcons"] = int.Parse(icons.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        }
        else
        {
            step["ok"] = line is not null;
            step["skipped"] = true;
            step["note"] = line ?? "The composer did not report a constant tidy - labels may show.";
        }
        return step;
    }

    internal static bool IconWanted(JsonObject answer) =>
        answer["ok"]?.GetValue<bool>() == true || WrittenNotExecutable(answer);

    /// <summary>
    /// Whether a generate answer WROTE the VI and LabVIEW cannot run it - on either backend. gRPC
    /// stops at `execState`; the pylabview composer stops at `convert` with `executable: false`.
    /// lvai_generate_test read only the first and answered `ok: true` for a broken test VI on
    /// pylabview (PC AI DI TDMS cold build, 2026-11-01).
    /// </summary>
    internal static bool WrittenNotExecutable(JsonObject answer)
    {
        var failedAt = answer["failedAtStep"]?.GetValue<string>();
        if (failedAt == "execState") return true;
        if (failedAt != "convert") return false;
        var convert = answer["steps"]?.AsArray()
            .LastOrDefault(s => s?["step"]?.GetValue<string>() == "convert")?["answer"];
        return convert?["errorCode"]?.GetValue<int>() == 0
               && convert["executable"]?.GetValue<bool>() == false;
    }

    /// <summary>
    /// The `icon` step of lvai_generate_vi: on a written deliverable whose run got past the
    /// diagram - ok, or stopped only at execState (the routine state of a class method or a caller
    /// whose class seed is still a path, repaired later by a Replace that keeps the icon).
    /// </summary>
    internal async Task<string> WithIconAsync(string answer, string viPath, string? icon, bool wanted,
                                              string backend, int timeoutSeconds, CancellationToken ct,
                                              string? keptIcon = null)
    {
        if (!wanted || !File.Exists(viPath) || Parsed(answer) is not JsonObject o) return answer;
        if (!IconWanted(o)) return answer;
        if (keptIcon is not null && File.Exists(keptIcon))
        {
            var kept = await DefaultIcon.ApplyImageAsync(connection, viPath, keptIcon, backend, timeoutSeconds, ct);
            kept["keptFromPreviousVi"] = true;
            return DefaultIcon.AppendTo(answer, kept);
        }
        var step = await DefaultIcon.ApplyAsync(connection, viPath, icon, DefaultIcon.Kind.Plain,
                                                owner: null, backend, timeoutSeconds, ct);
        return DefaultIcon.AppendTo(answer, step);
    }

    /// <summary>
    /// On pylabview NEITHER of the two things that vouch for a VI ran when LabVIEW was absent: NI's
    /// validation is skipped by design and the execution state could not be read. Measured over
    /// stdio 2026-10-10: the answer was `ok: true` with a note about the pane alone, and the reason
    /// sat inside the convert step. So it is lifted into the note a reader actually reads.
    /// </summary>
    private static string WithUnmeasuredExecutability(string answer)
    {
        if (Parsed(answer) is not JsonObject o || o["ok"]?.GetValue<bool>() != true) return answer;
        var convert = o["steps"]?.AsArray()
            .FirstOrDefault(s => s?["step"]?.GetValue<string>() == "convert");
        if (convert?["answer"]?["executableNote"]?.GetValue<string>() is not { } unmeasured) return answer;
        o["note"] = (o["note"]?.GetValue<string>() ?? "") + " NOTHING VOUCHES FOR THIS VI'S WIRING: " +
                    "the pylabview backend skips NI's validation, and executability was not read - " +
                    unmeasured;
        return o.ToJsonString(Indented);
    }

    /// <summary>
    /// The document to compose when it asks for custom controls (a <c>ctl</c> attribute, or
    /// <paramref name="controlStyle"/>): a copy beside it with every ctl attribute removed - NI's
    /// schema is closed and the composer knows none - and the replacements to make afterwards
    /// (issue #139, <see cref="ControlLook"/>). Neither asked: the document itself and no plan.
    /// </summary>
    internal static async Task<(string Source, ControlLook.Plan? Plan)> ControlLookPlanAsync(
        string aiXmlFilePath, string? controlStyle, bool keepTypedefCtl = false, int timeoutSeconds = 120,
        CancellationToken ct = default)
    {
        string text;
        try { text = File.ReadAllText(aiXmlFilePath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (aiXmlFilePath, null); }
        if (string.IsNullOrWhiteSpace(controlStyle)
            // a Constant too: a document whose only ctl= sat on a Constant skipped the step and
            // left the constant unbound, in silence (found 2026-11-29 on a queue's element type)
            && !System.Text.RegularExpressions.Regex.IsMatch(text, @"<(Control|Indicator|Constant)\b[^>]*\sctl\s*="))
            return (aiXmlFilePath, null);
        var root = LabViewContext.Resolve(aiXmlFilePath).Root;
        // A STYLE THAT IS A FOLDER of .ctl files (no named palette) is mapped from what its files hold
        IReadOnlyList<ControlLook.CtlEntry>? catalogue = null;
        if (ControlLook.ResolveStyle(controlStyle, root) is ({ Suffix: null } folderStyle, null))
        {
            var (entries, problem) = await ControlLook.CatalogueAsync(folderStyle.Folder, timeoutSeconds, ct);
            if (entries is null)
                return (aiXmlFilePath, new ControlLook.Plan(text, [], [],
                    $"controlStyle '{controlStyle}': the .ctl files of {folderStyle.Folder} could not be read - {problem}"));
            catalogue = entries;
        }
        var plan = ControlLook.Rewrite(text, controlStyle, root, keepTypedefCtl, catalogue);
        if (plan.Refusal is not null || plan.Aixml == text) return (aiXmlFilePath, plan);
        var copy = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(aiXmlFilePath))!,
                                Path.GetFileNameWithoutExtension(aiXmlFilePath) + $".ctl-standin-{Guid.NewGuid():N}.xml");
        File.WriteAllText(copy, plan.Aixml);
        return (copy, plan);
    }

    /// <summary>
    /// The document to generate: <paramref name="aiXmlFilePath"/> itself, or - when it calls an
    /// XNode (<see cref="XNodeCalls"/>) - a copy beside it with each such Call turned into its
    /// stand-in subVI, which the caller deletes. A Call naming a terminal the route does not carry
    /// is refused before anything is written.
    /// </summary>
    internal static (string Source, IReadOnlyList<(string Uid, XNodeCalls.Route Route)> XNodes, string? Refusal)
        XNodeStandIn(string aiXmlFilePath)
    {
        string text;
        try { text = File.ReadAllText(aiXmlFilePath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (aiXmlFilePath, [], null); }
        if (!text.Contains(".xnode", StringComparison.OrdinalIgnoreCase)) return (aiXmlFilePath, [], null);
        var rewritten = XNodeCalls.Rewrite(text);
        if (rewritten.Calls.Count == 0) return (aiXmlFilePath, [], null);
        if (rewritten.Refusal is not null) return (aiXmlFilePath, rewritten.Calls, rewritten.Refusal);
        var copy = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(aiXmlFilePath))!,
                                Path.GetFileNameWithoutExtension(aiXmlFilePath) + $".xnode-standin-{Guid.NewGuid():N}.xml");
        File.WriteAllText(copy, rewritten.Aixml);
        return (copy, rewritten.Calls, null);
    }

    /// <summary>
    /// The `xnodes` step: each stand-in Call of a WRITTEN VI replaced by its XNode through LabVIEW's
    /// own {LV.SubVI} Replace (lvai_swap_subvis's helper, one node per call), then the VI's
    /// execution state read. Measured 2026-11-11: it needs no active project, and LabVIEW builds the
    /// XNode with its state and generated code. A failure here sets ok false and
    /// failedAtStep `xnodes`; the VI then still calls the stand-in.
    /// </summary>
    private async Task<string> WithXNodesPlacedAsync(string answer, string viPath,
        IReadOnlyList<(string Uid, XNodeCalls.Route Route)> xnodes, int timeoutSeconds, CancellationToken ct)
    {
        if (Parsed(answer) is not JsonObject o || !File.Exists(viPath)
            || o["failedAtStep"]?.GetValue<string>() is { } failed && failed != "execState" && failed != "connectorPane")
            return answer;
        var step = new JsonObject { ["step"] = "xnodes" };
        var placed = new JsonArray();
        string? failure = null;
        foreach (var (uid, route) in xnodes)
        {
            if (XNodeCalls.XNodePath(route) is not { } xnode)
            {
                failure = $"{route.XNodeFile} was not found under the LabVIEW in use";
                break;
            }
            var swaps = new JsonArray(new JsonObject { ["socket"] = route.StandIn, ["target"] = xnode }).ToJsonString();
            var swapped = Parsed(await new SwapTools(connection).OneAsync(
                viPath, swaps, null, verify: false, verbose: false, helperViPath: null, helperAixmlPath: null,
                regenerateHelper: false, timeoutSeconds, removeBadWires: false, ct)) as JsonObject;
            if (swapped?["nodesSwapped"]?.GetValue<int>() != 1)
            {
                failure = $"Replace of Call {uid} ({route.StandIn}) by {xnode} did not land: " +
                          (swapped?["errorMessage"] ?? swapped?["note"] ?? swapped?["errorKind"])?.ToString();
                break;
            }
            placed.Add(new JsonObject { ["uid"] = uid, ["xnode"] = xnode });
        }
        step["placed"] = placed;
        var state = failure is null
            ? (JsonNode.Parse(await new ExecStateTools(connection).ExecStateAsync(viPath, timeoutSeconds: timeoutSeconds, ct: ct))
                  as JsonObject)?["execState"]?.GetValue<int>()
            : null;
        step["execState"] = state;
        if (failure is null && state != 1)
            failure = $"the VI is not executable after the XNode was placed (execState {state?.ToString() ?? "unread"})";
        step["ok"] = failure is null;
        if (failure is not null) step["failure"] = failure;
        (o["steps"] as JsonArray)?.Add(step);
        o["xnodesPlaced"] = placed.Count;
        if (failure is null)
        {
            o["executable"] = true;
            o["note"] = (o["note"]?.GetValue<string>() ?? "") + $" {placed.Count} XNode(s) placed by LabVIEW's " +
                        "Replace in place of their stand-in subVI; the VI is executable with them.";
        }
        else
        {
            o["ok"] = false;
            o["executable"] = state == 1;
            o["failedAtStep"] = "xnodes";
            o["note"] = (o["note"]?.GetValue<string>() ?? "") + " THE XNODE STEP FAILED: " + failure +
                        ". The VI was written and may still call the stand-in subVI.";
        }
        return o.ToJsonString(Indented);
    }

    /// <summary>
    /// NI's converter ignores everything after <c>&lt;/VI&gt;</c>, so on grpc a reentrancy asked for
    /// in the <c>&lt;?lvmcp exec?&gt;</c> trailer is lost without a word. Said in the note, as
    /// <c>execTrailerIgnored</c>, where the trailer asks for a reentrant VI.
    /// </summary>
    internal static string WithExecTrailerIgnored(string answer, string aiXmlFilePath)
    {
        string text;
        try { text = File.ReadAllText(aiXmlFilePath); }
        catch (IOException) { return answer; }
        catch (UnauthorizedAccessException) { return answer; }
        var reentrant = AsksForReentrancy(text);
        var window = AsksForWindowBehavior(text);
        var layout = AsksForWindowLayout(text);
        if (!(reentrant || window || layout) || Parsed(answer) is not JsonObject o) return answer;
        if (reentrant)
        {
            o["execTrailerIgnored"] = true;
            o["note"] = (o["note"]?.GetValue<string>() ?? "") + " The <?lvmcp exec?> trailer asks for a " +
                        "REENTRANT VI, and NI's converter ignores everything after </VI>: this VI is NOT " +
                        "reentrant. Generate it on the pylabview backend, which writes the trailer.";
        }
        if (window)
        {
            o["windowTrailerIgnored"] = true;
            o["note"] = (o["note"]?.GetValue<string>() ?? "") + " The <?lvmcp window?> trailer asks for a " +
                        "window behavior NI's converter does not write (it ignores everything after </VI>): " +
                        "set it with lvai_set_vi_execution windowBehavior, or generate on pylabview.";
        }
        if (layout)
        {
            o["windowTrailerIgnored"] = true;
            o["note"] = (o["note"]?.GetValue<string>() ?? "") + " The <?lvmcp window?> trailer asks for the " +
                        "panel window's place, size or scroll bars, and NI's converter ignores everything " +
                        "after </VI>: the panel has the converter's default window. Generate on the pylabview " +
                        "backend, which writes them.";
        }
        return o.ToJsonString(Indented);
    }

    /// <summary>
    /// The document to hand NI's converter: <paramref name="aiXmlFilePath"/> itself, or a copy
    /// beside it with every <c>visible</c>/<c>disabled</c>/<c>caption</c>/<c>captionVisible</c>/<c>format</c> attribute removed (<see cref="FrontPanelState"/>),
    /// which the caller deletes; and the labels that asked for a non-default state.
    /// </summary>
    internal static (string Source, IReadOnlyList<string> Ignored) FrontPanelStateStripped(string aiXmlFilePath)
    {
        string text;
        try { text = File.ReadAllText(aiXmlFilePath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (aiXmlFilePath, []); }
        var (aixml, ignored, stripped) = FrontPanelState.Strip(text);
        if (!stripped) return (aiXmlFilePath, []);
        var copy = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(aiXmlFilePath))!,
                                Path.GetFileNameWithoutExtension(aiXmlFilePath) + $".fpstate-{Guid.NewGuid():N}.xml");
        File.WriteAllText(copy, aixml);
        return (copy, ignored);
    }

    /// <summary>
    /// `laidOut` at the TOP of a generate answer, and `notLaidOut` with the reason when the block
    /// diagram was NOT laid out by our engine. A user's generated diagram (2026-12-08: constants in
    /// a column at the left edge, wires running back, nodes on wires) showed the composer's tidy but
    /// no layout - and nothing in an answer said so above a step's note: a failed layout puts the
    /// VI back as generated and keeps `ok` true, and `cleanUpDiagram: false` or `measureDiagram:
    /// false` (helpers) skip it in silence. A model with little context reads `ok` and stops there.
    /// Report-only: `ok` is never changed. Nothing is added for a VI that was not written.
    /// </summary>
    internal static string WithLayoutVerdict(string answer, bool layoutAsked, bool openVI)
    {
        if (Parsed(answer) is not JsonObject o || !IsTrue(o["viExistsNow"])) return answer;
        var step = (o["steps"] as JsonArray)?.OfType<JsonObject>()
            .LastOrDefault(s => s["step"]?.GetValue<string>() == "cleanUpDiagram");
        string? reason = null, note = null;
        if (step is not null && IsTrue(step["ok"]) && IsTrue(step["skipped"]))
            (reason, note) = ("dqmhMain", step["note"]?.GetValue<string>());
        else if (step is not null && !IsTrue(step["ok"]))
            (reason, note) = ("layoutFailed", (step["note"]?.GetValue<string>() ?? "") +
                              " Lay it out with lvai_layout_diagram.");
        else if (step is null && openVI)
            (reason, note) = ("openVI", "openVI skips the layout. Lay it out with lvai_layout_diagram.");
        else if (step is null && !layoutAsked)
            (reason, note) = ("notAsked", "cleanUpDiagram (or measureDiagram) was false - right for a helper " +
                              "or a carrier, wrong for a deliverable. Lay a deliverable out with lvai_layout_diagram.");
        else if (step is null)
            (reason, note) = ("skipped", "The layout step did not run (read savingStepsSkipped). Lay the VI " +
                              "out with lvai_layout_diagram.");
        o["laidOut"] = reason is null;
        if (reason is not null)
            o["notLaidOut"] = new JsonObject { ["reason"] = reason, ["note"] = note?.Trim() };
        // a structure kind the engine moves WHOLE: `laidOut: true` was all the short answer said of
        // Update State.vi, whose In Place structure kept the composer's inside (2026-12-16)
        else if (step?["structuresKeptAsTheyAre"] is JsonArray { Count: > 0 } kept)
            o["contentsNotLaidOut"] = new JsonObject
            {
                ["structures"] = kept.DeepClone(),
                ["note"] = "Moved whole, their contents kept as they were: in-place, sequence and timed " +
                           "structures. Look at the inside with lvai_render_diagrams.",
            };
        return o.ToJsonString(Indented);
    }

    /// <summary>
    /// On grpc: <c>frontPanelStateIgnored</c> naming each control whose visible/disabled state, caption or display format NI's
    /// converter cannot write - the attributes were stripped so the document is not refused whole.
    /// </summary>
    internal static string WithFrontPanelStateIgnored(string answer, IReadOnlyList<string> ignored)
    {
        if (ignored.Count == 0 || Parsed(answer) is not JsonObject o) return answer;
        o["frontPanelStateIgnored"] = new JsonArray([.. ignored.Select(l => (JsonNode)l)]);
        o["note"] = (o["note"]?.GetValue<string>() ?? "") + " visible=/disabled=/caption=/format= on " + ignored.Count +
                    " control(s) were STRIPPED: NI's schema has none of them (an undeclared attribute refuses " +
                    "the whole document), so these controls are visible, enabled, show their label with no " +
                    "caption and keep the default display format. Generate on the pylabview backend, which writes them.";
        return o.ToJsonString(Indented);
    }

    /// <summary>A <c>&lt;?lvmcp window behavior?&gt;</c> trailer asking for anything but the default
    /// (behavior= anywhere in the window trailer, beside left/top/width/height/scrollBars).</summary>
    internal static bool AsksForWindowBehavior(string aixml)
    {
        var end = aixml.LastIndexOf("</VI>", StringComparison.Ordinal);
        return end >= 0 && System.Text.RegularExpressions.Regex.IsMatch(aixml[end..],
            @"<\?lvmcp\s+window\s[^?]*\bbehavior=""(?!default"")[^""]+""");
    }

    /// <summary>A <c>&lt;?lvmcp window?&gt;</c> trailer naming the panel window's place or size
    /// (left, top, width, height) - what LabVIEW's Clean Up Panel would move.</summary>
    internal static bool AsksForWindowGeometry(string aixml) => WindowTrailerKeys(aixml)
        .Any(k => k is "left" or "top" or "width" or "height");

    /// <summary>A <c>&lt;?lvmcp window?&gt;</c> trailer naming scroll bars, place or size.</summary>
    internal static bool AsksForWindowLayout(string aixml) => WindowTrailerKeys(aixml)
        .Any(k => k is "left" or "top" or "width" or "height" or "scrollBars");

    private static IEnumerable<string> WindowTrailerKeys(string aixml)
    {
        var end = aixml.LastIndexOf("</VI>", StringComparison.Ordinal);
        if (end < 0) return [];
        return System.Text.RegularExpressions.Regex.Matches(aixml[end..], @"<\?lvmcp\s+window\s+([^?]*)\?>")
            .SelectMany(m => System.Text.RegularExpressions.Regex.Matches(m.Groups[1].Value, @"(\w+)=""")
                                 .Select(p => p.Groups[1].Value))
            .ToList();
    }

    private static string ReadTextOrEmpty(string path)
    {
        try { return File.ReadAllText(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    internal static bool AsksForReentrancy(string aixml)
    {
        var end = aixml.LastIndexOf("</VI>", StringComparison.Ordinal);
        return end >= 0 && System.Text.RegularExpressions.Regex.IsMatch(aixml[end..],
            @"<\?lvmcp\s+exec\s[^?]*\b(IsReentrant|PooledReentrancy)=""1""");
    }

    private async Task<string> GenerateViCoreAsync(
        string aiXmlFilePath, string viPath, bool openVI, bool measurePane, int? panePattern,
        int timeoutSeconds, bool measureDiagram, AixmlBackend.Choice choice, bool cleanUp,
        bool cleanUpPanel, CancellationToken ct, ControlLook.Plan? look = null, int? keptPattern = null) =>
        await Rpc.GuardAsync(async () =>
        {
            var total = Stopwatch.StartNew();
            var steps = new JsonArray();
            var aixml = new AixmlTools(connection);
            var sourceAixml = aiXmlFilePath;
            var panePolicy = PanePolicyFor(viPath, measureDiagram);

            // A .vim TARGET IS REFUSED BEFORE ANYTHING IS WRITTEN. ConvertAIXMLToVI accepts one
            // and produces a BROKEN malleable VI while this tool reports ok: true with
            // paneViolations: 0 - measured 2026-09-17, with NI's own VIM as the control. The
            // refusal has to come first: the point is that no broken file is left on disk for
            // someone to find later and believe. MalleableVi.Refusal names the four-step route
            // that does work.
            if (MalleableVi.IsMalleableTarget(viPath))
            {
                steps.Add(new JsonObject
                {
                    ["step"] = "malleableTarget",
                    ["errorCode"] = 1,
                    ["answer"] = new JsonObject
                    {
                        ["refused"] = true,
                        ["viPath"] = Path.GetFullPath(viPath),
                    },
                });
                return Outcome(false, "malleableTarget", steps, total, viPath, null,
                               MalleableVi.Refusal);
            }

            // THE CHECK GOES FIRST BECAUSE IT COSTS NOTHING AND LabVIEW CANNOT DO IT. It covers the
            // three faults ValidateAIXML was measured to accept, of which a dangling `uid_parent`
            // is the damaging one: LabVIEW silently reparents that element to the top-level
            // diagram, so a node meant to sit inside a loop ends up outside it with nothing
            // reported at validate, convert or run. Blocking here is consistent with this tool's
            // existing contract - it stops at the first failure and names it - and the raw RPCs
            // stay open for a caller who wants LabVIEW's own tolerance.
            if (File.Exists(aiXmlFilePath))
            {
                // REPAIR FIRST, INTO A COPY, and fail only on what cannot be repaired. A duplicate
                // uid nothing is nested inside, and a uid in the reserved range, are both mechanical
                // - the numbers are ours to choose and no wire refers to them. What is left is
                // exactly the set where the author's intent is unknowable, and guessing there would
                // turn a reported fault into a hidden one.
                var (source, repairReport) = AixmlTools.Repaired(aiXmlFilePath, panePolicy);
                if (repairReport is not null) steps.Add(Step("repair", repairReport));
                aiXmlFilePath = source;

                if (AixmlTools.PreCheck(aiXmlFilePath, panePolicy) is { } check
                    && check["errors"]?.GetValue<int>() > 0)
                {
                    steps.Add(Step("check", check));
                    return Outcome(false, "check", steps, total, viPath, null,
                        "The AIXML has a fault LabVIEW would ACCEPT silently and that cannot be " +
                        "repaired without guessing, so nothing was written. `danglingParent` is " +
                        "the one that changes the diagram: LabVIEW places that element on the " +
                        "top-level diagram instead of inside the structure you named, and reports " +
                        "nothing anywhere - which is why setting it to root here would hide the " +
                        "fault rather than fix it. Name the structure's real uid. " +
                        "`uidParentContradictsNesting` is its converse: an element written INSIDE " +
                        "a structure whose uid_parent names something else lands inside it anyway. " +
                        "`noRequiredInput` is the rule for a VI generated completely new: one input " +
                        "must be required - `error in`, or without one its most important input. " +
                        "lvai_convert_aixml_to_vi still generates it if you want LabVIEW's own " +
                        "behaviour.");
                }
            }

            // THE COMPOSER HAS NO SEPARATE VALIDATION: composing twice would double the cost and
            // answer the same question. Its refusal comes from the convert step, by name, and the
            // execution state stands in for NI's type check further down.
            string validate;
            if (choice.Name == AixmlBackend.PyLabview)
            {
                validate = """{ "errorCode": 0 }""";
                steps.Add(new JsonObject
                {
                    ["step"] = "validate",
                    ["skipped"] = true,
                    ["backend"] = choice.Name,
                    ["note"] = "Not run on the pylabview backend: the composer refuses by name " +
                               "what it cannot build, at the convert step, and the VI's execution " +
                               "state is read afterwards in place of NI's wiring check.",
                });
            }
            else
            {
                validate = await aixml.ValidateAixmlAsync(aiXmlFilePath, timeoutSeconds,
                                                          backend: choice.Name, ct: ct);
                steps.Add(Step("validate", validate));
            }

            // THE LOADED-SUBVI ROUTE. ValidateAIXML refuses a Call to project-local code in EVERY
            // state, while ConvertAIXMLToVI resolves it by name once the target is OPEN in
            // LabVIEW - through its project or loose, and for a class once any one member is open.
            // Measured 2026-09-25, docs/aixml-call-loaded-vi.md. So a refusal that names NOTHING
            // BUT unresolved Call targets is not a verdict; the conversion is.
            var unresolved = Failed(validate)
                ? UnresolvedCallTargetsOnly(Field(validate, "errorMessage"))
                : null;
            if (Failed(validate) && unresolved is null)
                return Outcome(false, "validate", steps, total, viPath, null,
                    "The AIXML was refused, so nothing was written. Read the message under " +
                    "steps[0]: \"Object terminal not found\" is a misspelled terminal name. An " +
                    "\"Unsupported SubVI\" line ON ITS OWN would have been converted anyway, " +
                    "because a target that is open in LabVIEW resolves at conversion - here " +
                    "there is at least one other fault, so fix that first.");

            // A FAILED CONVERT BURNS THE NAME, so the route converts under a throwaway one. The
            // saved VI takes its name from the FILE, not from _name - measured - so nothing about
            // the result changes; what changes is that a refusal leaves only an orphan nobody
            // will ever ask for.
            using var throwaway = unresolved is null
                ? null
                : ValidationScratch.Create(aiXmlFilePath, preserveName: false,
                                           prefix: "LVMCP Convert", unique: true);

            // THE TARGET FOLDER IS CREATED ON EVERY ROUTE. ConvertAIXMLToVI does not create it and
            // answers Error 7 at Save:Instrument - and this was done only on the loaded-subVI route
            // until 2026-09-25, so an ordinary generation into a new folder failed with a note about
            // 1357 and 1051 that sends the reader hunting a memory conflict for a missing folder.
            // On the loaded route it matters more still: there a Save-time failure with a project
            // active leaves a path-less VI that makes the project unclosable (1019).
            if (Path.GetDirectoryName(Path.GetFullPath(viPath)) is { Length: > 0 } folder)
                Directory.CreateDirectory(folder);

            if (unresolved is not null)
            {
                steps.Add(new JsonObject
                {
                    ["step"] = "loadedSubVIs",
                    ["unresolvedAtValidate"] = new JsonArray([.. unresolved.Select(n => (JsonNode)n)]),
                    ["convertedAs"] = throwaway!.ValidatedAs,
                    ["note"] = "Validation named ONLY unresolved Call targets, so the conversion " +
                               "decides: a target open in LabVIEW resolves there. Converted " +
                               "under a throwaway _name so a refusal cannot burn the real one; " +
                               "the saved VI is named after its file either way.",
                });
            }

            var composed = choice.Name == AixmlBackend.PyLabview;
            // ON pylabview THE PATTERN IS COMPOSED IN, not only repaired afterwards (see
            // AixmlComposer.DefaultPane); the repair below then finds it in place
            var paneBefore = AixmlComposer.DefaultPane.Value;
            if (composed && (panePattern ?? keptPattern) is { } composePane) AixmlComposer.DefaultPane.Value = composePane;
            string convert;
            try
            {
                convert = await aixml.ConvertAixmlToViAsync(throwaway?.Path ?? aiXmlFilePath,
                                                            viPath, openVI, timeoutSeconds,
                                                            checkExecutable: composed,
                                                            backend: choice.Name, ct: ct);
            }
            finally { AixmlComposer.DefaultPane.Value = paneBefore; }
            steps.Add(Step("convert", convert));
            // A WRITTEN but BROKEN VI answers ok:false too, which Failed() reads as a failure, so
            // this is decided first: until 2026-10-14 such a VI was reported as "the composer
            // failed and wrote nothing: No Error" beside a file on disk and its Error List lines.
            if (composed && ErrorCode(convert) is 0 && Parsed(convert)?["executable"]?.GetValue<bool>() == false)
                return Outcome(false, "convert", steps, total, viPath, null,
                    "THE VI WAS WRITTEN by the pylabview composer and LabVIEW reports it NOT " +
                    "executable" + (Parsed(convert)?["errors"] is JsonArray { Count: > 0 } lines
                        ? $" - its Error List says: {lines[0]?["error"]}" +
                          (lines.Count > 1 ? $" (and {lines.Count - 1} more)" : "")
                        : "") +
                    ". The composer does not type-check wiring the way NI's validation does: " +
                    (Parsed(convert)?["errors"] is JsonArray
                        ? "`errors` in the convert step holds the Error List's lines with their " +
                          "explanation - fix those."
                        : "the Error List's lines were NOT read (`errorsNotReadBecause` in the " +
                          "convert step) - ask lvai_exec_state for them."));
            if (composed && Failed(convert))
                return Outcome(false, "convert", steps, total, viPath, null,
                    (Field(convert, "errorKind") == "composerRefused"
                        ? "The pylabview composer REFUSED the document, by name, and wrote nothing: "
                        : "The pylabview composer failed and wrote nothing: ") +
                    Field(convert, "errorMessage") + ". The composer covers a subset of what NI's " +
                    "converter does (docs/aixml-backends.md): report the refusal as it stands. NI's " +
                    "service is used only when the user asks for it.");
            if (composed && Field(convert, "openError") is { Length: > 0 } openError)
                return Outcome(false, "convert", steps, total, viPath, null,
                    "THE VI WAS WRITTEN by the pylabview composer and LabVIEW could NOT OPEN it - " +
                    openError + ". A file LabVIEW refuses to load is broken, not unmeasured; " +
                    "report it with LabVIEW's message.");
            if (Failed(convert) && unresolved is not null &&
                RouteFailure(ErrorCode(convert), Field(convert, "errorMessage"),
                             unresolved, throwaway!.ValidatedAs) is { } routeNote)
                return Outcome(false, "convert", steps, total, viPath, null, routeNote,
                    Route(unresolved, null, Resolution(ErrorCode(convert), Field(convert, "errorMessage"))));
            if (Failed(convert))
                return Outcome(false, "convert", steps, total, viPath, null,
                    // A DROPPED RPC CAN LEAVE THE FILE BEHIND, and then the pane is a trap rather
                    // than a missing file. Measured 2026-09-01 in an eight-entry lvai_generate_vis
                    // batch: one entry answered `Unavailable: An existing connection was forcibly
                    // closed by the remote host` with viExistsNow true and 5 959 bytes on disk,
                    // LabVIEW alive and the other seven fine. Because panePattern is applied AFTER
                    // convert, that file kept the station default - measured at 4833 with three
                    // style violations - and nothing anywhere said so: the file exists, is the
                    // right size, and the answer only mentions convert.
                    (File.Exists(viPath)
                        ? "THE .vi FILE EXISTS ANYWAY, and its connector pane is NOT the one you " +
                          "asked for: panePattern is applied after this step, so the file is on " +
                          "the station default from LabVIEW.ini. Treat the pane as unset - " +
                          "regenerate this VI, or repair it with pylv_apply " +
                          "[{\"op\":\"conpane\",\"pattern\":N}] and measure with " +
                          "lvai_connector_pane. A transport error here (Unavailable, \"connection " +
                          "forcibly closed\") is usually one dropped call rather than a LabVIEW " +
                          "death - check the process before concluding anything worse. "
                        : "Nothing was written. ") +
                    "The two errors that otherwise get here are " +
                    "different and the wording is the tell. Error 1357, \"from that path\": " +
                    "LabVIEW holds THIS path in memory - close the project " +
                    "(lvai_close_active_project) rather than opening it. Error 1051, \"of that " +
                    "name\": something else carries the VI's internal name, and the commonest " +
                    "source is YOUR OWN LAST FAILED VALIDATION of the same _name - measured, " +
                    "twice in a row on the same document. Generate under a fresh name; the old " +
                    "one stays poisoned until LabVIEW restarts. THE OTHER MEASURED SOURCE is a " +
                    "same-named VI from ANOTHER FOLDER still in memory - an earlier build of the " +
                    "same application, 2026-09-25 - and then a bare-name Call to that name links " +
                    "to the OTHER folder's file without any error: do not generate callers until " +
                    "LabVIEW has been restarted, and grep their link paths afterwards.",
                    unresolved is null ? null
                        : Route(unresolved, null, Resolution(ErrorCode(convert), Field(convert, "errorMessage"))));

            // EXECUTABILITY STANDS IN FOR THE VALIDATION THAT COULD NOT LOOK. ValidateAIXML
            // type-checks every Call's wiring and could not do that for the calls it could not
            // resolve. A misspelt terminal does NOT get past the converter - measured 2026-09-25,
            // it answers Error 1 and writes nothing - but the converter is known to write a
            // diagram validation would refuse (a class wire, docs/labview-lunit-testing.md §3), so
            // a written file is not proof of a sound one. Only on this route: the ordinary one has
            // already been validated.
            JsonObject? route = null;
            if (unresolved is not null)
            {
                var reading = await (ReadExecState?.Invoke(viPath, timeoutSeconds, ct)
                    ?? new ExecStateTools(connection).ReadAsync(
                        viPath, helperAixmlPath: null, helperViPath: null,
                        regenerateHelper: false, timeoutSeconds, ct: ct));
                steps.Add(new JsonObject
                {
                    ["step"] = "execState",
                    ["measured"] = reading is { CouldNotOpen: false },
                    ["execState"] = reading?.State,
                    ["meaning"] = reading is null ? null : ExecStateTools.Meaning(reading.State),
                    ["linkerErrors"] = reading?.LinkerErrors,
                    ["errors"] = ExecStateTools.ErrorsNode(reading),
                });
                route = Route(unresolved,
                    reading is null or { CouldNotOpen: true } ? null : !reading.Broken, resolved: true);

                // THE SIZE IS MEASURED HERE TOO, because this is the ROUTINE outcome for a class
                // method and for any caller whose class seed is still a path: both are broken until
                // a later step repairs them, and the diagram is already final. Returning before the
                // size step skipped the measurement on exactly the VIs it was built for - found by
                // the sixth ATM build on 2026-09-26, whose class method came back with no size.
                if (reading is { Broken: true })
                {
                    var brokenSize = measureDiagram
                        ? await DiagramSizeStepAsync(sourceAixml, viPath, timeoutSeconds, ct)
                        : null;
                    if (brokenSize is not null) steps.Add(brokenSize);

                    // AND THE PANE, for the same reason: the pane is final too, and returning here
                    // left a caller whose class seed is a path to call lvai_connector_pane itself
                    // after the swap - measured on an acceptance build 2026-10-05. A pane read on a
                    // broken VI is reported, never a verdict: this answer is already not ok.
                    PaneTools.PaneVerdict? brokenPane = null;
                    if (measurePane)
                    {
                        brokenPane = await new PaneTools(connection).MeasureViAsync(
                            viPath, helperViPath: null, helperAixmlPath: null,
                            regenerateHelper: false, timeoutSeconds, ct: ct);
                        steps.Add(new JsonObject
                        {
                            ["step"] = "connectorPane",
                            ["pattern"] = brokenPane.Pattern,
                            ["violations"] = brokenPane.Measured ? brokenPane.Violations : null,
                            ["warnings"] = brokenPane.Measured ? brokenPane.Warnings : null,
                            ["answer"] = brokenPane.Text,
                        });
                    }

                    return Outcome(false, "execState", steps, total, viPath, brokenPane,
                        "THE VI WAS WRITTEN, and LabVIEW cannot run it. IF A CLASS INPUT IS FED BY "
                        + "A `path` SEED CONSTANT, THIS IS EXPECTED: turn the seed into the class "
                        + "with lvai_swap_subvis constantsJson and read lvai_exec_state again. "
                        + "Otherwise: validation was skipped " +
                        "because it could not resolve these Call targets: " +
                        string.Join(", ", unresolved) + " - so it never checked their wiring, " +
                        "and the converter wrote something it would have refused. Compare each " +
                        "Call's wire TYPES against lvai_vi_terminals on its target (a misspelt " +
                        "terminal NAME does not get this far - the converter refuses it with " +
                        "Error 1), and read errors and linkerErrors in the execState step." +
                        (brokenPane is { Measured: true, Clean: false }
                            ? " The connector pane breaches the style guide as well - see the " +
                              "connectorPane step."
                            : "") +
                        (brokenSize?["note"]?.GetValue<string>() ?? ""), route, brokenSize);
                }
            }
            else if (!composed)
            {
                // AND ON THE VALIDATED gRPC ROUTE. It answered `execState: null` for every VI until
                // 2026-10-27 - the convert runs without checkExecutable there, on the grounds that
                // ValidateAIXML had already looked - while the composed route always read it. A
                // passed validation is not a running VI, so the state is read here as well.
                var reading = await (ReadExecState?.Invoke(viPath, timeoutSeconds, ct)
                    ?? new ExecStateTools(connection).ReadAsync(
                        viPath, helperAixmlPath: null, helperViPath: null,
                        regenerateHelper: false, timeoutSeconds, ct: ct));
                steps.Add(new JsonObject
                {
                    ["step"] = "execState",
                    ["measured"] = reading is { CouldNotOpen: false },
                    ["execState"] = reading?.State,
                    ["meaning"] = reading is null ? null : ExecStateTools.Meaning(reading.State),
                    ["linkerErrors"] = reading?.LinkerErrors,
                    ["errors"] = ExecStateTools.ErrorsNode(reading),
                });
                if (reading is { CouldNotOpen: false, Broken: true })
                    return Outcome(false, "execState", steps, total, viPath, null,
                        "THE VI WAS WRITTEN and passed NI's validation, and LabVIEW cannot run it. " +
                        "Read errors and linkerErrors in the execState step - they are the Error " +
                        "List's own lines. IF A CLASS INPUT IS FED BY A `path` SEED CONSTANT, THIS IS " +
                        "EXPECTED: turn the seed into the class with lvai_swap_subvis constantsJson.");
            }

            // The pattern repair goes BEFORE the measurement, so what gets reported is the pane
            // the caller will actually get. Doing it the other way round measures a pane that is
            // about to change, which is worse than not measuring at all.
            if (panePattern is { } pattern)
            {
                var repair = await PyApplyAsync(
                    viPath, $$"""[{"op":"conpane","pattern":{{pattern}}}]""",
                    // Not on pylabview: closing the project is a gRPC call, and the composed VI
                    // is not held - ActiveX released it, measured re-read after every rewrite.
                    closeProject: !composed, verify: false, bundleDirectory: null,
                    timeoutSeconds: timeoutSeconds, ct: ct);
                steps.Add(Step("panePattern", repair));
                if (Parsed(repair)?["ok"]?.GetValue<bool>() is not true)
                    return Outcome(false, "panePattern", steps, total, viPath, null,
                        "THE VI WAS WRITTEN and its diagram is sound - what failed is putting it " +
                        "on pattern " + pattern + ". It is still on the station default, so a " +
                        "caller whose wires expect the other pattern will report itself as not " +
                        "executable. Read the panePattern step.", route);
            }

            // THE CLEAN-UP, after any pane repair - it is a LabVIEW SAVE, and a pylabview rebuild
            // after it would write under the copy LabVIEW just saved - and before the size, so
            // diagramSize measures the diagram the caller gets. The user's recommendation of
            // 2026-10-12, for both backends; a failure leaves the VI as generated and is reported.
            var cleanNote = "";
            // NI VISION'S IMAGE DISPLAY: the composer wrote each one as the plain IMAQ Image refnum
            // and named it in its report; it is replaced with NI's .ctl below, before the panel is
            // arranged and the diagram laid out around the display's real size (2026-11-17)
            var displays = composed
                ? DiagramCleanup.ImageDisplaysIn(Parsed(convert)?["composerReport"] as JsonArray)
                : [];
            // A TYPEDEF INSTANCE THE COMPOSER BOUND IN THE FILE (ctl= on pylabview, 2026-12-05) needs
            // no {LV.Control} Replace and no LabVIEW save: it leaves the controlLook list, so a VI kept
            // for an older LabVIEW gets its binding too
            var boundByComposer = composed
                ? ControlLook.BoundByComposer(Parsed(convert)?["composerReport"] as JsonArray)
                : [];
            if (look is not null && boundByComposer.Count > 0)
            {
                look = look with
                {
                    Replacements = [.. look.Replacements.Where(r => r.ArrayElement
                        || !boundByComposer.Any(b => b.IsConstant == r.IsConstant && b.Label == r.Label))],
                };
                steps.Add(new JsonObject
                {
                    ["step"] = "typedefsBound",
                    ["by"] = "composer",
                    ["ok"] = true,
                    ["bound"] = new JsonArray([.. boundByComposer.Select(b => (JsonNode)new JsonObject
                    {
                        [b.IsConstant ? "constant" : "control"] = b.Label, ["ctl"] = b.Ctl,
                    })]),
                    ["note"] = "Composed as bound typedef instances in the file (TDCC links, as LabVIEW " +
                               "writes them) - no LabVIEW Replace and no save through LabVIEW.",
                });
            }
            // A CUSTOM CONTROL THE COMPOSER BUILT FROM ITS .ctl (issue #259): the palette's own object,
            // nothing of a classic control left - no Replace and no LabVIEW save for it either
            var builtByComposer = composed
                ? ControlLook.CustomByComposer(Parsed(convert)?["composerReport"] as JsonArray)
                : [];
            var leftToReplace = composed
                ? ControlLook.CustomByComposer(Parsed(convert)?["composerReport"] as JsonArray,
                                               ControlLook.CustomNotComposedPrefix)
                : [];
            if (look is not null && (builtByComposer.Count > 0 || leftToReplace.Count > 0))
            {
                look = look with
                {
                    Replacements = [.. look.Replacements.Where(r => r.IsConstant || r.ArrayElement
                        || !builtByComposer.Any(b => b.Label == r.Label))],
                };
                steps.Add(new JsonObject
                {
                    ["step"] = "customControlsComposed",
                    ["by"] = "composer",
                    ["ok"] = true,
                    ["composed"] = new JsonArray([.. builtByComposer.Select(b => (JsonNode)new JsonObject
                    {
                        ["control"] = b.Label, ["ctl"] = b.Detail,
                    })]),
                    ["leftToReplace"] = leftToReplace.Count == 0 ? null : new JsonArray([.. leftToReplace.Select(b =>
                        (JsonNode)new JsonObject { ["control"] = b.Label, ["why"] = b.Detail })]),
                    ["note"] = "Built from each .ctl's own front-panel object, as a palette drop builds it - its " +
                               "colours, sizes, text alignment and a cluster's layout - with no LabVIEW Replace and no " +
                               "save through LabVIEW. Label, type, value, pane slot and wiring are the AIXML's.",
                });
            }
            var customControls = look is { Replacements.Count: > 0 };
            var savingStepsAllowed = true;
            // A VI WRITTEN FOR AN OLDER LabVIEW than the one running - its project pins that version -
            // is not handed to the steps that SAVE it through LabVIEW: each would write the running
            // LabVIEW's version over it (measured by both field reports). The Image Display and the
            // custom controls are placed by a LabVIEW save too, so they are held back with the rest.
            if (KeptForOlderLabView(viPath) is { } kept && !openVI
                && (measureDiagram || cleanUpPanel || cleanUp || displays.Count > 0 || customControls))
            {
                // the constant tidy and the icon are the COMPOSER's on pylabview (2026-12-04): no save
                var skipped = composed ? new JsonArray("cleanUpPanel")
                                       : new JsonArray("tidyConstants", "cleanUpPanel", "cleanUpDiagram", "icon");
                if (displays.Count > 0) skipped.Add("imageDisplays");
                if (customControls) skipped.Add("controlLook");
                steps.Add(new JsonObject
                {
                    ["step"] = "savingStepsSkipped",
                    ["savedAs"] = kept.Version,
                    ["labviewInUse"] = kept.Running,
                    ["skipped"] = skipped,
                    ["note"] = $"The VI is a LabVIEW {kept.Version} file and LabVIEW {kept.Running} is running: " +
                               (composed
                                   ? "the panel clean-up SAVES through LabVIEW and would rewrite it as " +
                                     kept.Running + ". It was skipped. The diagram is laid out in the FILE " +
                                     "(cleanUpDiagram, route \"file\"), the constants are tidied and the icon " +
                                     "written by the composer - all in the file's own version."
                                   : "the constant tidy, the panel and diagram clean-up and the icon each SAVE through " +
                                     "LabVIEW and would rewrite it as " + kept.Running + ". They were skipped, so the " +
                                     "diagram is the composer's own layout. Lay it out in a LabVIEW of the project's " +
                                     "version, or accept the upgrade with lvai_layout_diagram.") +
                               (displays.Count > 0
                                   ? " The Image Display was NOT placed for the same reason: the control is a " +
                                     "plain IMAQ Image refnum."
                                   : "") +
                               (customControls
                                   ? " The custom controls (ctl attribute, controlStyle) were NOT placed for the " +
                                     "same reason: the panel carries the stand-in controls."
                                   : ""),
                });
                cleanNote += " Kept as a LabVIEW " + kept.Version + " file: the steps that save through LabVIEW " +
                             "were skipped (savingStepsSkipped).";
                savingStepsAllowed = false;
            }
            if (displays.Count > 0 && savingStepsAllowed)
            {
                var placed = await new DiagramCleanup(connection).RunImageDisplaysAsync(
                    viPath, choice.Name, displays, timeoutSeconds, ct);
                steps.Add(placed);
                if (placed["ok"]?.GetValue<bool>() != true)
                    cleanNote += " The Image Display was NOT placed - the control is a plain IMAQ Image " +
                                 "refnum: " + placed["note"]?.GetValue<string>();
            }
            // CUSTOM CONTROLS (a ctl attribute, controlStyle "fuse"): replaced from their .ctl in
            // LabVIEW, before the panel is arranged around their real sizes (issue #139)
            if (savingStepsAllowed && (customControls || look?.Skipped.Count > 0))
            {
                var looked = await ControlLook.RunAsync(connection, viPath, choice.Name, look!.Replacements,
                                                        timeoutSeconds, ct);
                if (look.Skipped.Count > 0)
                    looked["skipped"] = new JsonArray([.. look.Skipped.Select(s => (JsonNode)s.DeepClone())]);
                steps.Add(looked);
                if (looked["ok"]?.GetValue<bool>() != true)
                    cleanNote += " The custom controls were NOT all placed: " + looked["note"]?.GetValue<string>();
                // A REPLACE THAT CHANGED A TERMINAL'S TYPE breaks the wires to it, and `executable`
                // above was read BEFORE it: Process Samples of the week test (2026-11-30) answered
                // ok true and was execState 0. The state is read again and decides.
                if ((looked["replacements"] as JsonArray)?.OfType<JsonObject>()
                        .Any(e => e["typeKept"]?.GetValue<bool>() == false) == true)
                {
                    var after = await (ReadExecState?.Invoke(viPath, timeoutSeconds, ct)
                        ?? new ExecStateTools(connection).ReadAsync(
                            viPath, helperAixmlPath: null, helperViPath: null,
                            regenerateHelper: false, timeoutSeconds, ct: ct));
                    steps.Add(new JsonObject
                    {
                        ["step"] = "execStateAfterControlLook",
                        ["measured"] = after is { CouldNotOpen: false },
                        ["execState"] = after?.State,
                        ["meaning"] = after is null ? null : ExecStateTools.Meaning(after.State),
                        ["errors"] = ExecStateTools.ErrorsNode(after),
                    });
                    return Outcome(false, "controlLook", steps, total, viPath, null,
                        "THE VI WAS WRITTEN, and a ctl= Replace CHANGED the data type of a terminal " +
                        "(`typeKept: false` in the controlLook step)" +
                        (after is { CouldNotOpen: false, Broken: true }
                            ? " - LabVIEW cannot run it now (execStateAfterControlLook). "
                            : ". ") +
                        "A .ctl must hold the terminal's own type; on an array Control or Indicator it " +
                        "names the ELEMENT's type. Fix the ctl attribute and generate again.", route);
                }
            }
            if (measureDiagram && !openVI && composed)
            {
                // ON pylabview THE COMPOSER TIDIED THE CONSTANTS while writing the VI (2026-12-04,
                // the semantics of LabVIEW's own tidy measured file for file) - no LabVIEW save
                steps.Add(ComposedTidyStep(Parsed(convert)?["composerReport"] as JsonArray));
            }
            else if (measureDiagram && !openVI && savingStepsAllowed)
            {
                // the CONSTANTS first (labels, white-space strings, array sizes), so the layout
                // below lays out their final sizes - every deliverable, the user's rule of 2026-11-11
                var tidied = await (TidyConstants?.Invoke(viPath, choice.Name, timeoutSeconds, ct)
                    ?? new DiagramCleanup(connection).RunTidyConstantsAsync(viPath, choice.Name, timeoutSeconds, ct));
                steps.Add(tidied);
                if (tidied["ok"]?.GetValue<bool>() != true)
                    cleanNote += " The block diagram constants were NOT tidied - labels may show: " +
                                 tidied["note"]?.GetValue<string>();
            }
            // AN AUTHORED PANEL WINDOW (<?lvmcp window left/top/width/height?>) is not handed to the
            // panel clean-up: LabVIEW's Arrange FP MOVES AND RESIZES the window to fit the controls -
            // measured 2026-12-01 on a composed 503 x 323 panel at (300, 200): 663 x 86 at (25, 94)
            // after the step. The diagram layout, the constant tidy, a control Replace and the icon
            // kept Panel Bounds and Show Scroll Bars exactly (docs/aixml-reference.md "Panel window").
            if (cleanUpPanel && !openVI && savingStepsAllowed && composed && AsksForWindowGeometry(ReadTextOrEmpty(sourceAixml)))
            {
                steps.Add(new JsonObject
                {
                    ["step"] = "cleanUpPanel",
                    ["ok"] = true,
                    ["skipped"] = true,
                    ["reason"] = "windowAuthored",
                    ["note"] = "The AIXML authors the panel window's place or size (<?lvmcp window?>), and " +
                               "LabVIEW's Clean Up Panel would move and resize that window to fit the " +
                               "controls - so the panel was left as composed.",
                });
            }
            else if (cleanUpPanel && !openVI && savingStepsAllowed)
            {
                // the FRONT PANEL first, for every VI but the main one (the user's rule of
                // 2026-10-12); a LabVIEW save like the diagram's, so it too precedes the size
                var arranged = await (CleanUpPanel?.Invoke(viPath, choice.Name, timeoutSeconds, ct)
                    ?? new DiagramCleanup(connection).RunPanelAsync(viPath, choice.Name, timeoutSeconds, ct));
                steps.Add(arranged);
                if (arranged["ok"]?.GetValue<bool>() != true)
                    cleanNote += " The front panel was NOT cleaned up - it is as generated: " +
                                 arranged["note"]?.GetValue<string>();
            }
            // THE DIAGRAM IS LAID OUT IN THE FILE (2026-12-05): the file route that steps aside for a
            // VI LabVIEW holds - and for a VI kept for an OLDER LabVIEW the file route ALONE, which
            // writes no running version (docs/diagram-layout.md 8j.3); that one was skipped until then
            var pinnedFileLayout = !savingStepsAllowed && composed;
            if (cleanUp && !openVI && (savingStepsAllowed || pinnedFileLayout))
            {
                var cleaned = await (CleanUp?.Invoke(viPath, choice.Name, timeoutSeconds, ct)
                    ?? new DiagramCleanup(connection).RunAsync(viPath, choice.Name, timeoutSeconds, ct,
                        route: savingStepsAllowed ? DiagramLayoutTools.AutoRoute : "file"));
                steps.Add(cleaned);
                if (cleaned["ok"]?.GetValue<bool>() != true)
                    cleanNote += " The block diagram was NOT cleaned up - the VI is as generated: " +
                                 cleaned["note"]?.GetValue<string>();
            }

            // A VI WE WRITE IS SOURCE-ONLY, whoever put compiled code into it. The clean-up strips
            // what its own save brought in and leaves what was there before - so a VI NI's converter
            // wrote WITH compiled code, as it does when the callees of a direct Call are loaded, kept
            // it: Evaluate TDMS File in the gRPC cold build of LayoutCheck (2026-10-16), the one VI of
            // nine with a VICD block. A pylabview edit of such a file runs the old compiled code
            // (docs/pylabview-stale-compiled-code.md), so it goes here, before anything else reads it.
            if (!openVI && ContainsCompiledCode(viPath))
            {
                JsonObject strip;
                try
                {
                    strip = await (StripCompiled?.Invoke(viPath, timeoutSeconds, ct)
                        ?? new DiagramCleanup(connection).StripCompiledAsync(viPath, timeoutSeconds, ct));
                }
                catch (TimeoutException e) when (!ct.IsCancellationRequested)
                {
                    strip = new JsonObject { ["ok"] = false, ["errorKind"] = nameof(TimeoutException), ["error"] = e.Message };
                }
                var clean = !ContainsCompiledCode(viPath);
                steps.Add(new JsonObject
                {
                    ["step"] = "stripCompiled",
                    ["ok"] = clean,
                    ["note"] = clean
                        ? "The converter wrote compiled code into the VI; it is stripped - the file is source-only."
                        : "The converter wrote compiled code into the VI and stripping it FAILED - a later " +
                          "pylabview edit of this file would run the old compiled code. Read detail.",
                    ["detail"] = strip,
                });
                if (!clean)
                    cleanNote += " The VI still carries compiled code: read the stripCompiled step.";
            }

            // THE SIZE, after any pane repair (a render loads the VI, and a pylabview rebuild
            // after that would write under LabVIEW's loaded copy) and before the pane measurement.
            JsonObject? size = null;
            if (measureDiagram)
            {
                size = await DiagramSizeStepAsync(sourceAixml, viPath, timeoutSeconds, ct,
                                                  overCom: composed);
                steps.Add(size);
            }
            var sizeNote = (size?["note"]?.GetValue<string>() ?? "") + cleanNote;

            if (!measurePane)
                return Outcome(true, null, steps, total, viPath, null,
                    "Generated. The connector pane was NOT measured because measurePane was " +
                    "false, so nothing here says the terminals are on the right edges." +
                    RouteNote(route) + sizeNote, route, size);

            // On pylabview the pane is read from the FILE - no LabVIEW at all, and measured to give
            // the probe's own verdict.
            var verdict = composed
                ? await PaneTools.MeasureWithPylabviewAsync(viPath, timeoutSeconds, ct)
                : await new PaneTools(connection).MeasureViAsync(
                    viPath, helperViPath: null, helperAixmlPath: null, regenerateHelper: false,
                    timeoutSeconds, ct: ct);
            steps.Add(new JsonObject
            {
                ["step"] = "connectorPane",
                ["pattern"] = verdict.Pattern,
                ["violations"] = verdict.Measured ? verdict.Violations : null,
                ["warnings"] = verdict.Measured ? verdict.Warnings : null,
                ["answer"] = verdict.Text,
            });

            if (!verdict.Measured)
                return Outcome(true, null, steps, total, viPath, verdict,
                    "Generated, but the pane could not be measured - so this answer does NOT " +
                    "confirm the terminals are placed correctly. Call lvai_connector_pane " +
                    "yourself to find out why." + RouteNote(route) + sizeNote, route, size);

            // Pattern 0 is the pylabview reading of a VI with NO pane - nothing to breach, and
            // nothing a caller can wire, which "follows the style guide" would hide.
            return verdict.Clean
                ? Outcome(true, null, steps, total, viPath, verdict,
                    (verdict.Pattern == 0
                        ? "Generated. It has NO connector pane - no terminal in the AIXML has a " +
                          "conIdx - so a caller can wire nothing to it."
                        : "Generated, and the connector pane follows NI's style guide.") +
                    RouteNote(route) + sizeNote, route, size)
                : Outcome(false, "connectorPane", steps, total, viPath, verdict,
                    "THE VI WAS WRITTEN - generation succeeded. What failed is the connector " +
                    "pane: the terminals are not on the edges NI's style guide puts them on. " +
                    (panePolicy == AixmlCheck.PanePolicy.KeepAsIs
                        ? "THIS VI EXISTED BEFORE, and a caller binds its terminals by SLOT: do NOT write " +
                          "the corrected conIdx values into the AIXML unless the VI has no caller or the " +
                          "user asks for it - every caller would have to be rewired. Read " +
                          "panePatternChanged or paneCallers first; a pane the VI already had is left alone."
                        : "The corrected conIdx values are in the connectorPane step; write them into the " +
                          "AIXML and call this again. Nothing else about the VI has to change.") +
                    RouteNote(route) + sizeNote, route, size);
        });

    /// <summary>
    /// The `diagramSize` step: one render of the written VI plus the longest chain of its AIXML.
    /// Shared with lvai_generate_vi_with_events, which builds the main VIs that ran largest.
    /// </summary>
    internal async Task<JsonObject> DiagramSizeStepAsync(string? aixmlPath, string viPath,
                                                         int timeoutSeconds, CancellationToken ct,
                                                         bool overCom = false)
    {
        var watch = Stopwatch.StartNew();
        DiagramSize.ChainResult? chain = null;
        // no AIXML where the VI comes from another tool (lvai_wire_dynamic_events): no chain
        if (aixmlPath is not null)
            try { chain = DiagramSize.Chain(await File.ReadAllTextAsync(aixmlPath, ct)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var running = LabViewCom.RunningPids();
        var (measured, png) = await (MeasureDiagram?.Invoke(viPath, timeoutSeconds, ct)
            ?? (overCom
                ? RenderTools.TopLevelSizeOverComAsync(viPath, timeoutSeconds, ct)
                : new RenderTools(connection).TopLevelSizeAsync(viPath, timeoutSeconds, ct)));
        var step = DiagramSize.Step(measured, chain);
        // A RENDER THAT KILLED LabVIEW read as "could not be rendered" beside `ok: true` - the
        // user's bug report of 2026-10-12, where LabVIEW 2025 died in exactly this step and
        // nothing in the answer said so.
        if (measured is null && LabViewCom.AnyGone(running))
        {
            step["labviewDied"] = true;
            step["note"] = " LabVIEW DIED DURING THIS RENDER - a LabVIEW process that ran before " +
                           "it is gone. The VI is written; every later call needs LabVIEW started " +
                           "again. Its own log (%TEMP%\\LabVIEW_*_cur.txt) is overwritten on the " +
                           "next start - copy it first." + step["note"]?.GetValue<string>();
        }
        step["png"] = png;
        step["elapsedMs"] = watch.ElapsedMilliseconds;
        return step;
    }

    /// <summary>Test seam for the render behind `diagramSize`; null in production.</summary>
    internal Func<string, int, CancellationToken, Task<((int Width, int Height)? Size, string? Png)>>? MeasureDiagram
    {
        get; init;
    }

    /// <summary>Test seam for the `cleanUpDiagram` step (viPath, backend); null in production, where
    /// <see cref="DiagramCleanup"/> runs our layout engine.</summary>
    internal Func<string, string, int, CancellationToken, Task<JsonObject>>? CleanUp
    {
        get; init;
    }

    /// <summary>Test seam for the `stripCompiled` step (viPath); null in production, where
    /// <see cref="DiagramCleanup.StripCompiledAsync"/> strips the file through pylabview.</summary>
    internal Func<string, int, CancellationToken, Task<JsonObject>>? StripCompiled
    {
        get; init;
    }

    /// <summary>Test seam for the `tidyConstants` step (viPath, backend); null in production.</summary>
    internal Func<string, string, int, CancellationToken, Task<JsonObject>>? TidyConstants
    {
        get; init;
    }

    /// <summary>Test seam for the `cleanUpPanel` step (viPath, backend); null in production.</summary>
    internal Func<string, string, int, CancellationToken, Task<JsonObject>>? CleanUpPanel
    {
        get; init;
    }

    /// <summary>
    /// Test seam for the loaded-subVI route's executability check. Null in production, where the
    /// real <see cref="ExecStateTools"/> helper runs; a test sets it because that helper is a
    /// generated VI and cannot run against the fake service.
    /// </summary>
    internal Func<string, int, CancellationToken, Task<ExecStateReading?>>? ReadExecState
    {
        get; init;
    }

    /// <summary>
    /// Every <c>Unsupported SubVI:</c> target in a validate refusal, whatever else it lists -
    /// the list lvai_generate_vi_with_events names when ConvertAIXMLToVI's Error 53 names nothing.
    /// </summary>
    internal static IReadOnlyList<string> UnsupportedSubVIs(string? message)
    {
        const string prefix = "Unsupported SubVI:";
        if (string.IsNullOrEmpty(message)) return [];
        return [.. message.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries |
                                              StringSplitOptions.TrimEntries)
                          .Where(l => l.StartsWith(prefix, StringComparison.Ordinal))
                          .Select(l => l[prefix.Length..].Trim())
                          .Where(n => n.Length > 0)
                          .Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// The Call targets a validate refusal names, when it names NOTHING ELSE - or null.
    ///
    /// LabVIEW lists each fault as its own line under an <c>Errors:</c> header, and an unresolved
    /// target reads <c>Unsupported SubVI: IMC Counter.lvclass:Read Count.vi</c>. One line of any
    /// other kind means a real fault is present, and converting past it would write a diagram
    /// LabVIEW refused for a reason this route knows nothing about - so it is null, and the
    /// ordinary stop at validate applies. No <c>Errors:</c> block at all is also null: that shape
    /// was never measured carrying only SubVI lines.
    /// </summary>
    internal static IReadOnlyList<string>? UnresolvedCallTargetsOnly(string? message)
    {
        const string header = "Errors:";
        const string prefix = "Unsupported SubVI:";
        if (string.IsNullOrEmpty(message)) return null;

        var at = message.IndexOf(header, StringComparison.Ordinal);
        if (at < 0) return null;

        var lines = message[(at + header.Length)..]
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0) return null;

        var names = new List<string>();
        foreach (var line in lines)
        {
            if (!line.StartsWith(prefix, StringComparison.Ordinal)) return null;
            var name = line[prefix.Length..].Trim();
            if (name.Length == 0) return null;
            if (!names.Contains(name, StringComparer.Ordinal)) names.Add(name);
        }
        return names;
    }

    /// <summary>
    /// The note for a conversion that failed on the loaded-subVI route, chosen by WHERE LabVIEW
    /// failed - or null to fall back to the ordinary convert note. Measured 2026-09-25, three
    /// shapes, and they need opposite advice:
    ///   53 from the generator     - the targets are not loaded; nothing is left behind.
    ///   1 from the generator      - a misspelt terminal on a call validation could not check;
    ///                               the converter refuses it and nothing is left behind either.
    ///   anything at Save:Instrument - resolution passed and the SAVE failed, which with a project
    ///                               active leaves a path-less VI that makes the project's own
    ///                               Save answer 1019. The first draft of this note gave that
    ///                               warning for EVERY failure, including the Error 1 above,
    ///                               after which the project closed normally.
    /// </summary>
    internal static string? RouteFailure(int? code, string? message,
                                         IReadOnlyList<string> unresolved, string? throwaway)
    {
        var generator = message?.Contains("VI generator.vi", StringComparison.Ordinal) == true;
        var atSave = message?.Contains("Save:Instrument", StringComparison.Ordinal) == true;
        var targets = string.Join(", ", unresolved);

        if (code == 53 && !atSave)
            return "Nothing was written, and nothing was burned - the attempt ran under a " +
                   "throwaway name. These Call targets are NOT LOADED in LabVIEW: " + targets +
                   ". A project-local VI resolves once it is OPEN - open it through its project " +
                   "with lvai_open_file (for a class, one member is enough) and call this again. " +
                   "Otherwise the route is lvai_placeholder_subvi + lvai_swap_subvis. A .ctl is " +
                   "never a Call target.";
        if (code == 1 && generator && !atSave)
            return "Nothing was written. The targets RESOLVED - this is past the not-loaded " +
                   "case - and the generator then refused the document with Error 1, which is " +
                   "what a misspelt terminal name on one of these calls produces (measured): " +
                   targets + ". Validation would have named it, and could not, because it cannot " +
                   "resolve them. Take each Call's input and output names from lvai_vi_terminals " +
                   "on its target.";
        if (atSave)
            return "The targets RESOLVED and the SAVE failed. That leaves an unsaved VI called '" +
                   throwaway + "' in LabVIEW, and with a project active the project's own Save " +
                   "then answers Error 1019, so lvai_close_active_project cannot close it until " +
                   "that VI is saved to a path - open it BY NAME in the project's application " +
                   "instance and Save.Instrument it, docs/aixml-call-loaded-vi.md section 3. " +
                   "1357 means this path is loaded, 1051 that a VI of this FILE's name already " +
                   "is - including a project item of that name at another path.";
        return null;
    }

    /// <summary>
    /// The top-level summary of a generation that took the loaded-subVI route. The targets are
    /// the ones validation could not resolve, and the KEY says what conversion made of them:
    /// <c>resolvedAtConversion</c> when it wrote the VI (or failed past resolving them),
    /// <c>notResolvedAtConversion</c> on the not-loaded Error 53, and <c>unresolvedAtValidate</c>
    /// when the failure says nothing either way.
    ///
    /// THIS WAS ALWAYS <c>resolvedAtConversion</c> until 2026-09-25, so an Error 53 answer listed
    /// under "resolved" the very VIs whose not being loaded was the failure - while the note beside
    /// it said "NOT LOADED". Found on the fourth ATM cold build; a field that contradicts the
    /// sentence next to it is read by whoever trusts the field.
    /// </summary>
    private static JsonObject Route(IReadOnlyList<string> unresolved, bool? executable,
                                    bool? resolved) => new()
    {
        ["route"] = "loadedSubVIs",
        [resolved switch
        {
            true => "resolvedAtConversion",
            false => "notResolvedAtConversion",
            null => "unresolvedAtValidate",
        }] = new JsonArray([.. unresolved.Select(n => (JsonNode)n)]),
        ["executable"] = executable,
    };

    /// <summary>
    /// Whether a FAILED conversion got past resolving the Call targets, read the way
    /// <see cref="RouteFailure"/> reads it: the not-loaded Error 53 did not; a generator Error 1
    /// or a Save-time failure did; anything else is not known.
    /// </summary>
    internal static bool? Resolution(int? code, string? message)
    {
        var atSave = message?.Contains("Save:Instrument", StringComparison.Ordinal) == true;
        var generator = message?.Contains("VI generator.vi", StringComparison.Ordinal) == true;
        if (code == 53 && !atSave) return false;
        if (atSave || (code == 1 && generator)) return true;
        return null;
    }

    private static string RouteNote(JsonObject? route) => route is null
        ? ""
        : route["executable"]?.GetValue<bool>() is true
            ? " Validation was SKIPPED for Call targets it could not resolve - they resolved at " +
              "conversion because they are open in LabVIEW - and the VI was confirmed executable " +
              "in its place. The links are in the file; the targets need not stay open."
            : " Validation was SKIPPED for Call targets it could not resolve, and executability " +
              "could NOT be read afterwards - so nothing here confirms the wiring of those calls. " +
              "Run lvai_exec_state on the VI before relying on it.";

    /// <summary>One entry in the `steps` array: the sub-tool's own answer, kept whole.</summary>
    private static JsonObject Step(string name, string answer) => new()
    {
        ["step"] = name,
        ["errorCode"] = ErrorCode(answer),
        ["answer"] = Parsed(answer),
    };

    /// <summary>
    /// A step whose answer was produced here rather than by LabVIEW, so there is no RPC error code
    /// to report - the pre-check is the only one so far.
    /// </summary>
    private static JsonObject Step(string name, JsonObject answer) => new()
    {
        ["step"] = name,
        ["errorCode"] = answer["errors"]?.GetValue<int>() > 0 ? 1 : 0,
        ["answer"] = answer.DeepClone(),
    };

    private static string Outcome(bool ok, string? failedAt, JsonArray steps, Stopwatch total,
                                  string viPath, PaneTools.PaneVerdict? pane, string note,
                                  JsonObject? route = null, JsonObject? size = null)
    {
        total.Stop();
        var result = new JsonObject
        {
            ["ok"] = ok,
            ["failedAtStep"] = failedAt,
            ["viPath"] = Path.GetFullPath(viPath),
            ["viExistsNow"] = File.Exists(viPath),
            ["viBytes"] = File.Exists(viPath) ? File.Info(viPath).Length : 0,
        };
        // Top level rather than only inside `steps`, because it changes what `ok` vouches for:
        // on this route validation did not look at the unresolved calls, and `executable` is what
        // stood in for it.
        if (route is not null) result["loadedSubVIs"] = route.DeepClone();
        if (pane is { Measured: true })
        {
            result["panePattern"] = pane.Pattern;
            result["paneViolations"] = pane.Violations;
            result["paneWarnings"] = pane.Warnings;
        }
        // Top level as well, because it is a verdict a reader should not have to dig for: the
        // size rule held for weeks only in prose, and a number inside `steps` is read by nobody.
        if (size is not null)
            result["diagramSize"] = new JsonObject
            {
                ["width"] = size["width"]?.DeepClone(),
                ["height"] = size["height"]?.DeepClone(),
                ["withinBudget"] = size["withinBudget"]?.DeepClone(),
                ["longestChainStages"] = size["longestChainStages"]?.DeepClone(),
            };
        result["steps"] = steps;
        // Wall clock for the whole sequence, against the per-step elapsedMs inside `steps`. The
        // difference between them is this server's own overhead, which is the only way to tell a
        // slow LabVIEW from a slow composition without bracketing the call from outside - and
        // bracketing from outside measures the model's turn, not the work.
        result["totalElapsedMs"] = total.ElapsedMilliseconds;
        result["note"] = note;
        return result.ToJsonString(Indented);
    }

    // ---------------------------------------------------------------- compact answers

    /// <summary>
    /// lvai_generate_vi's answer as the MCP client gets it by default: unchanged when the call did
    /// not succeed, else every step that did not fail slimmed to its verdict and the fields a
    /// reader acts on lifted to the top. Measured in an application build
    /// (docs/ideen-schneller-und-weniger-tokens.md §4): a batch of these answered 32-43 k
    /// characters, almost all of it the steps' sub-answers of VIs that had SUCCEEDED.
    /// </summary>
    internal static string CompactGenerateAnswer(string answer) =>
        Parse(answer) is JsonObject o ? Json.Document(CompactGenerate(o, keepSteps: true)) : answer;

    /// <summary>
    /// The compaction itself. <paramref name="keepSteps"/> false drops the successful steps
    /// entirely (lvai_generate_vis) and keeps only the failed ones, under `failedSteps`.
    /// </summary>
    internal static JsonObject CompactGenerate(JsonObject full, bool keepSteps)
    {
        if (!IsTrue(full["ok"]) || full["steps"] is not JsonArray steps) return full;

        var compact = new JsonObject();
        foreach (var (key, value) in full)
            if (key != "steps") compact[key] = value?.DeepClone();

        JsonObject? Named(string name) =>
            steps.OfType<JsonObject>().LastOrDefault(s => StepName(s) == name);

        // what stands for executability: the execState step (both routes read it) and, on
        // pylabview, the convert answer's own `executable`
        var execStep = Named("execState");
        var convertAnswer = Named("convert")?["answer"] as JsonObject;
        if (execStep is not null)
        {
            compact["execState"] = execStep["execState"]?.DeepClone();
            if (execStep["measured"] is JsonValue m && m.TryGetValue<bool>(out var measured) && !measured)
                compact["execStateMeasured"] = false;
        }
        if (convertAnswer?["executable"] is JsonValue executable)
            compact["executable"] = executable.DeepClone();
        else if (execStep?["execState"] is JsonValue stateNode && stateNode.TryGetValue<int>(out var state)
                 && IsTrue(execStep["measured"]))
            compact["executable"] = state > 0;

        // the warnings: the pre-check findings on the validate (else convert) answer, the repairs
        // made into the copy, and the pane's warnings when there are any
        var preCheck = (Named("validate")?["answer"] as JsonObject)?["preCheck"] ?? convertAnswer?["preCheck"];
        if (preCheck is not null) compact["preCheck"] = preCheck.DeepClone();
        // a class method composed as its member: the class file was edited, which the caller
        // must know (ClassMemberListing)
        if (convertAnswer?["classMembership"] is JsonObject classMembership)
            compact["classMembership"] = classMembership.DeepClone();
        // the composer's notes on an OLDER target: the file's version and what is not measured for
        // it (AixmlComposer.PinnedTarget, WarningForOlderLabView). Slimmed away until 2026-12-07,
        // so a 2015 VI's "no LabVIEW 2015 has loaded a composed file yet" reached no agent
        foreach (var key in new[] { "versionWarning", "warning" })
            if (convertAnswer?[key] is JsonValue note && note.TryGetValue<string>(out var text)
                && !string.IsNullOrWhiteSpace(text))
                compact[key] = text;
        if ((Named("repair")?["answer"] as JsonObject)?["repairs"] is { } repairs)
            compact["repairs"] = repairs.DeepClone();
        if (full["paneWarnings"] is JsonValue pw && pw.TryGetValue<int>(out var paneWarnings)
            && paneWarnings > 0 && Named("connectorPane")?["answer"] is { } paneText)
            compact["paneWarningsDetail"] = paneText.DeepClone();

        var reduced = new JsonArray();
        var failedSteps = new JsonArray();
        foreach (var step in steps.OfType<JsonObject>())
        {
            if (StepFailed(step))
            {
                reduced.Add(step.DeepClone());
                failedSteps.Add(step.DeepClone());
                continue;
            }
            if (!keepSteps) continue;
            var slim = new JsonObject { ["step"] = StepName(step) };
            if (step["skipped"] is { } skipped) slim["skipped"] = skipped.DeepClone();
            if (step.ContainsKey("errorCode")) slim["errorCode"] = step["errorCode"]?.DeepClone();
            if (step["answer"] is JsonObject inner)
                slim["answer"] = Json.Slim(inner, keep: false)?.DeepClone();
            else
                slim["slimmed"] = true;
            reduced.Add(slim);
        }
        if (keepSteps) compact["steps"] = reduced;
        else if (failedSteps.Count > 0) compact["failedSteps"] = failedSteps;
        return compact;
    }

    /// <summary>
    /// A step that must keep its whole answer: Slim's failure rule on the step or on its answer, a
    /// stripCompiled/clean-up/icon step answering ok false, or a diagram over budget - whose chain
    /// names what to fold into a subVI.
    /// </summary>
    internal static bool StepFailed(JsonObject step) =>
        Json.LooksFailed(step)
        || (step["answer"] is JsonObject answer && Json.LooksFailed(answer))
        || (step["withinBudget"] is JsonValue within && within.TryGetValue<bool>(out var w) && !w);

    /// <summary>
    /// The VI's saved version and the running LabVIEW's, when the file is OLDER than that LabVIEW - which
    /// a composed VI is only when its project pins an older save version (AixmlComposer.PinnedTarget).
    /// Null when either is unknown or the file is not older.
    /// </summary>
    internal static (string Version, string Running)? KeptForOlderLabView(string viPath)
    {
        if (!File.Exists(viPath) || SaveVersions.Of(viPath) is not { } version) return null;
        if (AixmlBackend.LabViewInUse() is not { } inUse) return null;
        var running = $"{inUse - 2000}.0";
        return SaveVersions.Compare(version, running) < 0 ? (version, running) : null;
    }

    private static string? StepName(JsonObject step) =>
        step["step"] is JsonValue v && v.TryGetValue<string>(out var name) ? name : null;

    private static bool IsTrue(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// <summary>What a generated entry of lvai_generate_vis does not need to repeat.</summary>
    private static readonly string[] EntryRedundant =
        ["viPath", "viExistsNow", "viBytes", "failedAtStep", "backend", "backendSource", "totalElapsedMs"];

    /// <summary>
    /// lvai_generate_vis's answer as the MCP client gets it by default: each entry whose answer is
    /// ok reduced to its decision fields (<see cref="CompactGenerate"/> without steps), the entry's
    /// own path and backend fields dropped (the entry and the batch carry them), and a `note` every
    /// generated entry shares said once under `common`. Failed entries are untouched.
    /// </summary>
    internal static string CompactGenerateVisAnswer(string answer)
    {
        if (Parse(answer) is not JsonObject batch || batch["results"] is not JsonArray results)
            return answer;

        var compacted = new List<JsonObject>();
        foreach (var entry in results.OfType<JsonObject>())
        {
            if (entry["answer"] is not JsonObject inner || !IsTrue(inner["ok"])) continue;
            var c = CompactGenerate(inner, keepSteps: false);
            if (ReferenceEquals(c, inner)) continue;   // no steps to reduce: left as it is
            foreach (var key in EntryRedundant) c.Remove(key);
            foreach (var key in c.Where(p => p.Value is null).Select(p => p.Key).ToList()) c.Remove(key);
            entry["answer"] = c;
            compacted.Add(c);
        }
        if (compacted.Count == 0) return answer;

        var common = Json.Hoist(compacted, ["note", "versionWarning", "warning"]);
        if (common.Count > 0) batch["common"] = common;
        batch["slimmed"] = compacted.Count;
        batch["slimmedNote"] = "Entries that generated carry only their decision fields; `common` " +
                               "holds what they all said. verbose: true returns each whole answer.";
        return Json.Document(batch);
    }

    // ---------------------------------------------------------------- pylv_apply

    // ---------------------------------------------------------------- generate, plural

    [McpServerTool(Name = "lvai_generate_vis", Destructive = true, OpenWorld = true,
                   Title = "Generate several VIs from AIXML in one call")]
    [Description("""
        Generate: several AIXML files through the lvai_generate_vi sequence (validate, convert,
        pane check) in ONE call - the fast way for two or more VIs: independent entries run at
        once. An entry naming another entry's VI waits for the one given first, so list a callee
        before its caller; a class member runs alone. `results` keeps the given order. pairsJson is a JSON ARRAY, one object per VI:
          [{"aixml":"C:\\t\\a.xml","vi":"C:\\t\\a.vi","panePattern":4815},
           {"aixml":"C:\\t\\b.xml","vi":"C:\\t\\b.vi"}]
        `panePattern` is optional and per VI. With openVI the entries run one by one.
        It does NOT stop at the first failure: each entry has its own answer, and `ok` is true only
        when every entry's own answer is ok - a VI written with a pane that failed its check
        counts under `generated` and `paneFailed`, not as ok. The AIXML is deleted on success and
        kept otherwise, unless keepAixml. An entry that generated keeps only its decision fields (execState, diagramSize,
        pane, warnings) with notes shared by all said once under `common`; a failed one keeps all.
        """)]
    public async Task<string> GenerateVisToolAsync(
        [Description("JSON array of {aixml, vi, panePattern?} objects, a callee before its caller")]
        string pairsJson,
        [Description("Open each created VI in the LabVIEW editor")] bool openVI = false,
        [Description("Measure each connector pane afterwards and gate `ok` on it")]
        bool measurePane = true,
        [Description("Keep the AIXML sources instead of deleting the ones that succeeded")]
        bool keepAixml = false,
        [Description("Local budget in seconds, per VI")] int timeoutSeconds = 300,
        [Description(AixmlBackend.ParameterDescription)] string? backend = null,
        CancellationToken ct = default,
        [Description("Return every step's full answer even on success")] bool verbose = false,
        [Description(ControlLook.StyleParameterDescription)] string? controlStyle = null,
        [Description(ComposerSearch.ProjectPathDescription)] string? projectPath = null,
        [Description(ComposerSearch.SearchDirsDescription)] string? searchDirs = null)
    {
        var (folders, problem) = ComposerSearch.Resolve(projectPath, searchDirs);
        if (problem is not null)
            return Json.Error("badArguments", problem, new { projectPath, searchDirs, nothingWritten = true });
        using var search = ComposerSearch.Use(folders, projectPath);
        if (OnComposer(backend, "lvai_generate_vis"))
        {
            List<GenerationRequest>? requests = null;
            try { requests = GenerationRequest.ParseAll(pairsJson); }
            catch (ArgumentException) { }   // the batch itself answers badArguments
            // ONE READING FOR THE BATCH: what is in memory BEFORE anything is written is what can
            // be stale; an entry generated earlier in the batch is LabVIEW's new copy, not an old one
            if (requests is not null &&
                await new StaleInMemoryGuard(connection).RefusalAsync(requests.Select(r => r.Vi), timeoutSeconds, ct) is { } stale)
                return stale;
        }
        var answer = await GenerateVisAsync(pairsJson, openVI, measurePane, keepAixml, timeoutSeconds,
                                            backend, ct, controlStyle);
        return verbose ? answer : CompactGenerateVisAnswer(answer);
    }

    /// <summary>
    /// lvai_generate_vis with every entry's whole answer - what lvai_generate_test and
    /// lvai_generate_method_test call for their sockets; the compaction happens only at the MCP
    /// boundary, in <see cref="GenerateVisToolAsync"/>.
    /// </summary>
    public async Task<string> GenerateVisAsync(
        string pairsJson, bool openVI = false, bool measurePane = true, bool keepAixml = false,
        int timeoutSeconds = 300, string? backend = null, CancellationToken ct = default,
        string? controlStyle = null)
    {
        if (!AixmlBackend.TryResolve(backend, "lvai_generate_vis", out var choice, out var badBackend))
            return AixmlBackend.Refusal(badBackend);
        return AixmlTools.WithBackend(
            await GenerateVisCoreAsync(pairsJson, openVI, measurePane, keepAixml, timeoutSeconds,
                                       choice, ct, controlStyle), choice);
    }

    private async Task<string> GenerateVisCoreAsync(
        string pairsJson, bool openVI, bool measurePane, bool keepAixml, int timeoutSeconds,
        AixmlBackend.Choice choice, CancellationToken ct, string? controlStyle = null) =>
        await Rpc.GuardAsync(async () =>
        {
            List<GenerationRequest> requests;
            try { requests = GenerationRequest.ParseAll(pairsJson); }
            catch (ArgumentException bad) { return Json.Error("badArguments", bad.Message); }

            var total = Stopwatch.StartNew();
            var answers = new JsonNode?[requests.Count];
            int generated = 0, failed = 0, paneFailed = 0, removed = 0;

            // A PANE REPAIR CLOSES THE PROJECT, AND EVERY ENTRY AFTER IT LOSES ITS LOADED CALLEES.
            // `panePattern` is a pylabview rebuild, which closes the active project first - and a
            // closed project is an UNLOADED one, so a later entry calling project code by name
            // answered Error 53. Measured 2026-09-26 in the sixth ATM build: one pattern entry
            // early in a batch cost a reopen and a second batch. So the entries WITHOUT a pattern
            // run first and the pattern entries last, each group in the order given; `results`
            // stays in the order asked for. Nothing is lost by it: generating a VI does not load
            // it, so a later entry could never have called an earlier one without an open anyway.
            // ONLY ON NI's SERVICE (2026-12-17): on pylabview the pattern is composed in and its
            // repair closes no project, and a later entry DOES resolve an earlier one, by file.
            var composed = choice.Name == AixmlBackend.PyLabview;
            var order = Enumerable.Range(0, requests.Count)
                .OrderBy(i => composed || requests[i].PanePattern is null ? 0 : 1)
                .ToList();
            var movedLast = order.Where((original, position) => original != position)
                .Where(i => requests[i].PanePattern is not null)
                .Select(i => (JsonNode?)JsonValue.Create(requests[i].Vi))
                .ToArray();

            // INDEPENDENT ENTRIES RUN AT ONCE ON pylabview. The composer and the layout are Python
            // processes of their own and only the executability read and the panel steps wait for
            // LabVIEW: seven leaf VIs took 10.0 s one after the other and 3.5 s at once (measured
            // 2026-12-17). GenerationSchedule says which entry waits for which.
            var schedule = composed && !openVI
                ? GenerationSchedule.Of([.. requests.Select(r => (r.Vi, GenerationSchedule.TextOf(r.Aixml)))])
                : null;
            await using var toolkits = composed && requests.Count > 1 ? new ToolkitHold() : null;
            ToolkitHold.Current.Value = toolkits;
            var finished = 0;
            var tally = new object();
            if (schedule is null)
                foreach (var index in order) await OneAsync(index);
            else
                await GenerationSchedule.RunAsync(schedule, OneAsync, ct);

            async Task OneAsync(int index)
            {
                var request = requests[index];
                CallProgress.Item("generate", Volatile.Read(ref finished), requests.Count, request.Vi);
                try { await GenerateOneAsync(index, request); }
                finally { Interlocked.Increment(ref finished); }
            }

            async Task GenerateOneAsync(int index, GenerationRequest request)
            {
                if (!File.Exists(request.Aixml))
                {
                    lock (tally) failed++;
                    answers[index] = new JsonObject
                    {
                        ["vi"] = request.Vi,
                        ["aixml"] = request.Aixml,
                        ["ok"] = false,
                        ["note"] = $"No AIXML at '{request.Aixml}', so this VI was not attempted.",
                    };
                    return;
                }

                var answer = await GenerateViAsync(request.Aixml, request.Vi, openVI, measurePane,
                                                   request.PanePattern, timeoutSeconds, ct: ct,
                                                   backend: choice.Name, controlStyle: controlStyle);
                var parsed = Parse(answer);
                // THE SUB-ANSWER'S OWN VERDICT, NOT `viExistsNow`. That field is true for a file
                // some EARLIER run left behind, so a batch over targets that already existed
                // reported `generated: 6, failed: 0` while five of the six entries carried
                // `ok: false` - LabVIEW had gone down mid-batch and not one AIXML was even
                // validated. Measured 2026-08-29. A green summary over red entries is the worst
                // thing this tool could do, because the entries are exactly what nobody re-reads.
                //
                // `failedAtStep: connectorPane` is the one failure that still WROTE the file: the
                // diagram is sound and the pane needs another pass, which lvai_generate_vi says in
                // those words. It counts as generated here and keeps its own answer.
                var wrote = CountsAsGenerated(parsed as JsonObject);
                lock (tally) { if (wrote) generated++; else failed++; }
                // WRITTEN IS NOT OK (2026-12-15): such an entry read `ok: true` over its own answer's
                // `ok: false`, and so did the batch - measurePane says it gates `ok`, and it did not
                var entryOk = EntryOk(parsed as JsonObject);
                if (wrote && !entryOk) lock (tally) paneFailed++;

                // Deleted only when the VI came out ok. A kept AIXML after a failure is the
                // only thing that says WHY - the answer names the node, the file is what you fix.
                if (entryOk && !keepAixml)
                {
                    try { File.Delete(request.Aixml); lock (tally) removed++; }
                    catch (Exception failure) when (failure is IOException
                                                    or UnauthorizedAccessException) { }
                }

                answers[index] = new JsonObject
                {
                    ["vi"] = request.Vi,
                    ["aixml"] = entryOk && !keepAixml ? null : request.Aixml,
                    ["ok"] = entryOk,
                    ["written"] = wrote,
                    ["answer"] = parsed,
                };
            }

            var reordered = movedLast.Length > 0
                ? $" {movedLast.Length} entr{(movedLast.Length == 1 ? "y" : "ies")} with a " +
                  "panePattern ran LAST (named under `ranLast`), because a pane repair closes " +
                  "the project and would unload the callees of every entry after it; `results` " +
                  "is in the order you gave."
                : "";

            return Json.Document(new JsonObject
            {
                ["ok"] = failed == 0 && paneFailed == 0 && requests.Count > 0,
                ["requested"] = requests.Count,
                ["generated"] = generated,
                ["failed"] = failed,
                ["paneFailed"] = paneFailed > 0 ? paneFailed : null,
                ["aixmlDeleted"] = removed,
                ["ranLast"] = movedLast.Length > 0 ? new JsonArray(movedLast) : null,
                ["results"] = new JsonArray(answers),
                ["totalElapsedMs"] = total.ElapsedMilliseconds,
                ["note"] = failed == 0 && paneFailed > 0
                    ? $"{generated} VI(s) written, {paneFailed} of them with a connector pane that failed " +
                      "its check (`failedAtStep: connectorPane` in the entry's answer, which names the " +
                      "terminals); their AIXML was kept." + reordered
                    : failed == 0
                    ? $"{generated} VI(s) generated{(movedLast.Length == 0 && schedule is null ? " in order" : "")}. " + (keepAixml
                        ? "The AIXML sources were kept."
                        : $"{removed} AIXML source(s) deleted - the .vi is the artefact.") +
                      reordered
                    : $"{failed} of {requests.Count} did NOT generate; their AIXML was kept and is " +
                      "named in `results`. Each entry carries the same answer lvai_generate_vi " +
                      "would have given, so read that rather than this summary." + reordered,
            });
        });

    /// <summary>
    /// Did THIS run write the VI? Read from <see cref="GenerateViAsync"/>'s own verdict, never from
    /// <c>viExistsNow</c> — that field is true for a file some EARLIER run left behind.
    ///
    /// Measured 2026-08-29: a batch of six sockets that all already existed reported
    /// <c>generated: 6, failed: 0</c> while five of the six entries carried <c>ok: false</c>,
    /// because LabVIEW had gone down mid-batch and not one AIXML was even validated. A green
    /// summary over red entries is the worst thing a batch tool can do, since the entries are
    /// exactly what nobody re-reads.
    ///
    /// <c>failedAtStep: connectorPane</c> is the one failure that still WROTE the file — the
    /// diagram is sound and only the pane needs another pass — so it counts, and keeps its own
    /// answer for the reader.
    /// </summary>
    internal static bool CountsAsGenerated(JsonObject? answer) =>
        answer?["ok"]?.GetValue<bool>() is true
        || (answer?["failedAtStep"]?.GetValue<string>() == "connectorPane"
            && answer["viExistsNow"]?.GetValue<bool>() is true);

    /// <summary>
    /// An entry's `ok`: written AND its own answer ok. A VI written with a pane that failed its
    /// check counts as generated (<see cref="CountsAsGenerated"/>) but is not ok - until
    /// 2026-12-15 it was, and the batch read `ok: true` over an entry whose answer said false.
    /// </summary>
    internal static bool EntryOk(JsonObject? answer) =>
        CountsAsGenerated(answer) && answer?["ok"]?.GetValue<bool>() is true;

    /// <summary>One entry of <see cref="GenerateVisAsync"/>'s <c>pairsJson</c>.</summary>
    internal sealed record GenerationRequest(string Aixml, string Vi, int? PanePattern)
    {
        public static List<GenerationRequest> ParseAll(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new ArgumentException("pairsJson is empty; name at least one VI to generate.");

            JsonNode? parsed;
            try { parsed = JsonNode.Parse(json); }
            catch (JsonException bad)
            { throw new ArgumentException($"pairsJson is not JSON: {bad.Message}"); }

            if (parsed is not JsonArray array || array.Count == 0)
                throw new ArgumentException(
                    "pairsJson must be a non-empty JSON array, e.g. " +
                    "[{\"aixml\":\"C:\\\\t\\\\a.xml\",\"vi\":\"C:\\\\t\\\\a.vi\"}].");

            return [.. array.Select((entry, i) => One(entry, i))];
        }

        private static GenerationRequest One(JsonNode? entry, int index)
        {
            if (entry is not JsonObject o)
                throw new ArgumentException($"pairsJson[{index}] is not an object.");

            var aixml = o["aixml"]?.GetValue<string>();
            var vi = o["vi"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(aixml) || string.IsNullOrWhiteSpace(vi))
                throw new ArgumentException(
                    $"pairsJson[{index}] needs both \"aixml\" and \"vi\" as absolute paths.");

            int? pattern = o["panePattern"] is { } p && int.TryParse(p.ToString(), out var value)
                ? value : null;
            return new GenerationRequest(Path.GetFullPath(aixml), Path.GetFullPath(vi), pattern);
        }
    }

    private static JsonNode? Parse(string answer)
    {
        try { return JsonNode.Parse(answer); }
        catch (JsonException) { return null; }
    }

    [McpServerTool(Name = "pylv_apply", Destructive = true, OpenWorld = true,
                   Title = "Close, extract, edit and rebuild a VI in one call")]
    [Description("""
        pylabview: the whole edit cycle of an existing VI in one call - close the active project,
        extract, run the operations, strip compiled code, rebuild, AIXML-export to verify. Use it
        instead of pylv_extract + pylv_rebuild by hand: a rebuild under a loaded VI leaves LabVIEW
        serving its stale copy, which is why closeProject runs FIRST. The bundle is deleted on
        success and kept (and named) on failure.
        WITH NO OPERATIONS it is READ-ONLY and inspects: the pane (`--show`), the subVI link table
        and the diagram comments with their anchors. Make that call FIRST - operations are written
        from those listings. Nothing is rebuilt and the project is NOT closed.
        operationsJson is a JSON ARRAY, applied IN ORDER:
          {"op":"conpane","pattern":4815}
              change the pane PATTERN, moving no terminal. Every CALLER is still BROKEN ("Bad
              linkage to subVI") until relinked - regenerate it; `possibleCallers` names them.
          {"op":"move","moves":{"A":7,"B":11}}
              ONLY ON AN EXPLICIT REQUEST: move terminals to other slots of the same pattern IN
              PLACE (panel, layout, icon kept) - wrapper conNum, the pane's cons list and both pane
              type copies, as LabVIEW's own save writes them; swaps in one op. Refuses a slot off
              the pattern, two terminals on one slot, a pane slot with ThrallSources (class
              in/out) and a password-protected VI. EVERY CALLER wiring a moved terminal is BROKEN
              until rewired (it binds by slot): `possibleCallers` names those in the VI's folder.
          {"op":"retarget","from":"Old.vi","to":"New.vi","path":"C:\\dir\\New.vi"}
              point a subVI Call at another subVI; give `path` when it is in another folder. A
              POLYMORPHIC target needs TWO entries (instance and wrapper). `from` is the qualified
              name the inspect listing prints (`NI_Gmath.lvlib:Error Function.vi`) or a unique file
              name; `to` is a plain file name - a library-owned NEW target is refused. The pane
              contract must hold (check with lvai_connector_pane): a breach shows only as the
              CALLER not executable.
          {"op":"placeLabels","place":"9001:130,9002:140","side":"auto","gap":20}
              move diagram comments onto nodes; `side` auto|above|below.
          {"op":"connection","terminal":"B","connection":"required"}
              ONLY ON AN EXPLICIT REQUEST: set a pane terminal's required|recommended|optional
              IN PLACE (panel, layout, icon kept). Writes the control's wrapper flags - the one
              place LabVIEW reads - and both pane type slots. Refuses a label not on the pane, an
              ambiguous label, a dynamic dispatch terminal and a password-protected VI. A caller
              that leaves a now-required terminal unwired is BROKEN: the answer names the VIs in
              the VI's folder that link to it (`possibleCallers`) - check them with lvai_exec_state.
        Every edit strips compiled code (`stripCompiled`); a VICD block left in the rebuilt file
        fails the call. The pylabview half needs no LabVIEW; closeProject and verify do, and are
        reported as skipped when LabVIEW is unreachable.
        """)]
    public async Task<string> PyApplyAsync(
        [Description(@"Absolute path to the .vi to edit - WILL BE OVERWRITTEN unless operations is empty")]
        string viPath,
        [Description("""
            JSON array of operations, applied in order; omit or [] for the read-only inspect mode.
            """)]
        string? operationsJson = null,
        [Description("Save and close the project active in the IDE before extracting")]
        bool closeProject = true,
        [Description("""
            AIXML-export the rebuilt VI, report its Call targets, and read whether LabVIEW can
            still run it.
            """)]
        bool verify = true,
        [Description("""
            Where to put the extracted bundle; omit for a temp directory deleted on success.
            """)]
        string? bundleDirectory = null,
        [Description("Local budget in seconds, per step")] int timeoutSeconds = 120,
        [Description("""
            Let a NOT EXECUTABLE result make `ok` false. `ok: false` is NOT a rollback - the .vi
            carries the edit. Turn off for a deliberately unfinished intermediate state.
            """)]
        bool gateOnExecState = true,
        [Description(AixmlBackend.RouteParameterDescription)] string? backend = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(backend, "pylv_apply", async () =>
        {
            if (!File.Exists(viPath))
                return Json.Error("badArguments", $"No file at viPath '{viPath}'.");

            if (PyLabview.Locate() is not { } bundle)
                return Json.Error("notProvisioned",
                    PyLabview.NotProvisionedMessage());

            if (StatusTools.ScriptsDirectory() is not { } scripts)
                return Json.Error("noScriptsDirectory",
                    "No scripts folder next to the exe - lvai_status reports it as " +
                    "scriptsDirectory. The helper scripts this tool drives live there.");

            List<Operation> operations;
            try { operations = Operation.ParseAll(operationsJson); }
            catch (ArgumentException bad) { return Json.Error("badArguments", bad.Message); }

            var total = Stopwatch.StartNew();
            var steps = new JsonArray();
            var keepBundle = bundleDirectory is not null;
            var directory = Path.GetFullPath(bundleDirectory ?? Path.Combine(
                Path.GetTempPath(), "LabVIEWMCP", "bundles",
                $"{Path.GetFileNameWithoutExtension(viPath)}-{Environment.ProcessId}-{total.GetHashCode():x}"));

            // 1. the gate. First, because everything after it is worthless under a loaded VI - but
            // ONLY when something is going to be written. Inspect mode must not close the project
            // somebody is working in: it reads the VI and rebuilds nothing, so the gate it protects
            // (LabVIEW serving a stale in-memory copy of a file we replaced) cannot be reached.
            if (closeProject && operations.Count > 0)
                steps.Add(await CloseStepAsync(timeoutSeconds, ct: ct));

            // 2. extract
            var extract = await new PyLabviewTools(connection).ExtractAsync(
                viPath, directory, annotate: true, timeoutSeconds, ct: ct);
            steps.Add(Step("extract", extract));
            if (!Succeeded(extract))
                return PyOutcome(false, "extract", steps, total, viPath, directory, true,
                    "pylabview could not read the VI, so nothing was changed.");

            if (Field(extract, "mainXml") is not { } mainXml)
                return PyOutcome(false, "extract", steps, total, viPath, directory, true,
                    "The extract reported no mainXml, which this tool cannot continue without.");

            var heaps = Directory.GetFiles(directory, "*_BDHb.xml");

            // 3a. no operations: every listing at once, and stop before touching the .vi
            if (operations.Count == 0)
            {
                foreach (var listing in Listings(mainXml, heaps, directory))
                    steps.Add(await RunScriptAsync(bundle, scripts, listing.Script, listing.Args,
                                                   listing.Label, timeoutSeconds, ct: ct));
                return PyOutcome(true, null, steps, total, viPath, directory, keepBundle,
                    "INSPECTED ONLY - no operations were given, so the VI is untouched and the " +
                    "active project was NOT closed. The listings above are what an operations " +
                    "array is written from: uids on the left of a placeLabels pair are comments, " +
                    "uids on the right are anchors.");
            }

            // 3b. apply, in the order given
            foreach (var operation in operations)
            {
                if (operation.NeedsSingleHeap && heaps.Length != 1)
                    return PyOutcome(false, operation.Op, steps, total, viPath, directory, true,
                        heaps.Length == 0
                            ? $"'{operation.Op}' edits the block diagram, and this bundle has no " +
                              "diagram heap (no *_BDHb.xml). A VI with no block diagram cannot be " +
                              "edited this way."
                            : $"'{operation.Op}' needs one diagram heap and this bundle has " +
                              $"{heaps.Length}. Name the heap yourself and drive the script " +
                              "directly - this tool will not guess which one you meant.");

                var step = await RunScriptAsync(bundle, scripts, operation.Script,
                    operation.Arguments(mainXml, heaps.FirstOrDefault(), directory),
                    operation.Op, timeoutSeconds, ct: ct);
                steps.Add(step);
                if (step["exitCode"]?.GetValue<int>() != 0)
                    return PyOutcome(false, operation.Op, steps, total, viPath, directory, true,
                        $"The '{operation.Op}' operation failed, so the rebuild was NOT run and " +
                        "the .vi on disk is untouched. The bundle is kept - the operations " +
                        "before this one have been applied to it.");
            }

            // 3c. THE STRIP, after every edit and never optional. A VI converted while its
            //     callees are loaded carries COMPILED CODE (VICD and friends), and pylabview
            //     copies it through unparsed - so after any heap edit it describes the VI as it
            //     was BEFORE the edit, and LabVIEW runs that. Measured 2026-09-29 on a crash
            //     report: a conpane-only change 4833 -> 4834 gave result 0 where the unedited VI
            //     gives 8, error out clean, execState 1, and LabVIEW's own log reading "was
            //     trying to execute when it had not been compiled correctly". The same file with
            //     this strip gave 8. A reporter on 64-bit LabVIEW saw it as a hard crash.
            var strip = await RunScriptAsync(bundle, scripts, "pylv-strip-compiled.py",
                [directory, Path.GetFileNameWithoutExtension(mainXml)], "stripCompiled",
                timeoutSeconds, ct);
            steps.Add(strip);
            if (strip["exitCode"]?.GetValue<int>() != 0)
                return PyOutcome(false, "stripCompiled", steps, total, viPath, directory, true,
                    "The edits applied but stripping the compiled code failed, so the rebuild was " +
                    "NOT run: a rebuild without it writes a VI whose compiled code describes the " +
                    "diagram before the edit. The .vi on disk is untouched; the bundle is kept.");

            // 4. rebuild
            var rebuild = await new PyLabviewTools(connection).RebuildAsync(mainXml, viPath, timeoutSeconds, ct: ct);
            steps.Add(Step("rebuild", rebuild));
            if (!Succeeded(rebuild))
                return PyOutcome(false, "rebuild", steps, total, viPath, directory, true,
                    "The edits applied but the rebuild failed. The bundle is kept.");

            // Ask the FILE, not the session: execState and a run both read LabVIEW's view, and
            // both were green over the stale compiled code this step exists to remove.
            if (ContainsCompiledCode(viPath))
                return PyOutcome(false, "stripCompiled", steps, total, viPath, directory, true,
                    "The rebuilt file STILL carries compiled code (a VICD block), so LabVIEW may " +
                    "run the VI as it was before the edit - measured as a silently wrong result " +
                    "on 32-bit and reported as a crash on 64-bit. Do not use this VI; the bundle " +
                    "is kept.");

            // 4b. a terminal made REQUIRED breaks every caller that leaves it unwired (measured
            //     2026-12-01: "required input 'B' is not wired"), and nothing in this VI's own
            //     verify shows that - so the callers are named here, from the files.
            if (operations.Any(o => o.Op is "connection" or "move" or "conpane"))
                steps.Add(CallerCheckStep(viPath, operations));

            // 5. verify - the third gate pylv_rebuild names and cannot check
            JsonObject? verifyStep = null;
            if (verify)
            {
                verifyStep = await VerifyStepAsync(viPath, timeoutSeconds, ct: ct);
                steps.Add(verifyStep);
            }

            // GATED ON EXECUTABILITY, because `ok` is the field a script reads and moves on from.
            // `ok: false` here reports execution state after the file was written.
            // gateOnExecState turns it off for a deliberately unfinished intermediate state -
            // the placeholder-plus-retarget route is built out of those, and
            // a gate that forbids them would break the one workflow this tool exists to serve.
            var broken = gateOnExecState && verifyStep?["broken"]?.GetValue<bool>() == true;
            if (broken)
                return PyOutcome(false, "verify", steps, total, viPath, directory, keepBundle,
                    "The edit was applied and the result is NOT " +
                    "EXECUTABLE (eBad). Nothing was rolled back; the .vi on disk carries the " +
                    "change. Read errors and linkerErrors in the verify step. The usual cause is a breached " +
                    "connector pane contract, which never mentions linking in its symptom. Pass " +
                    "gateOnExecState: false when the VI is deliberately unfinished at this point.");

            return PyOutcome(true, null, steps, total, viPath, directory, keepBundle,
                verifyStep?["ran"]?.GetValue<bool>() switch
                {
                    true => "Rebuilt. Read the verify step's callTargets to confirm the intended " +
                            "change and its execState for whether LabVIEW can run the caller.",
                    false => "Rebuilt. The AIXML export was unavailable or incomplete. Call targets " +
                             "remain unverified. Read execState for the independent execution check.",
                    null => "Rebuilt with verification disabled. Call targets and executability " +
                            "remain unverified.",
                });
        }));

    /// <summary>
    /// The close, as a step rather than a precondition. An unreachable LabVIEW is reported as a
    /// skip with the reason, not as a failure: nothing can be holding the VI in memory when the
    /// IDE is not running, so the gate this protects is already satisfied.
    /// </summary>
    private async Task<JsonObject> CloseStepAsync(int timeoutSeconds, CancellationToken ct)
    {
        var answer = await new CloseTools(connection).CloseActiveProjectAsync(
            helperViPath: null, helperAixmlPath: null, regenerateHelper: false, timeoutSeconds: timeoutSeconds, ct: ct);

        // 1055 is "no project was active", which is the desired end state, not a problem.
        var code = ErrorCode(answer);
        return new JsonObject
        {
            ["step"] = "closeActiveProject",
            ["ran"] = Parsed(answer) is JsonObject o && o["ok"]?.GetValue<bool>() != false,
            ["errorCode"] = code,
            ["note"] = code == 1055
                ? "Error 1055 means no project was active - nothing to close, which is the state " +
                  "this step is trying to reach."
                : null,
            ["answer"] = Parsed(answer),
        };
    }

    /// <summary>
    /// The AIXML export of the rebuilt file. The distinct `target=` values are pulled out
    /// because a retarget is the operation whose success is least visible otherwise - the script
    /// reports how many strings it rewrote, which is not the same as LabVIEW resolving them.
    /// </summary>
    internal async Task<JsonObject> VerifyExportAsync(string viPath, int timeoutSeconds,
                                                       CancellationToken ct = default,
                                                       Func<string, Stream>? openRead = null)
    {
        var exportDirectory = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "verify",
                                           Path.GetRandomFileName());
        var exportPath = Path.Combine(exportDirectory, $"{Path.GetFileNameWithoutExtension(viPath)}-verify.xml");
        int? errorCode = null;
        string? errorMessage = null;
        XElement? vi = null;
        try
        {
            Directory.CreateDirectory(exportDirectory);
            var answer = await new AixmlTools(connection).ConvertViToAixmlAsync(
                viPath, exportPath, returnContent: false, maxContentChars: 0, timeoutSeconds,
                refresh: true, ct: ct);
            errorCode = ErrorCode(answer);
            if (!Failed(answer) && Parsed(answer)?["xmlBytes"]?.GetValue<long>() > 0)
            {
                try
                {
                    await using var stream = openRead is null ? File.OpenRead(exportPath) : openRead(exportPath);
                    using var reader = XmlReader.Create(stream, new XmlReaderSettings
                    {
                        Async = true,
                        DtdProcessing = DtdProcessing.Prohibit,
                    });
                    vi = (await XDocument.LoadAsync(reader, LoadOptions.None, ct)).Root;
                }
                catch (XmlException)
                {
                    // Keep the failed export at its reported path for inspection.
                }
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // The VI has already been rebuilt. Keep the export failure local to this step.
            vi = null;
            errorMessage = failure.Message;
        }

        var ran = false;
        var targets = new JsonArray();
        if (vi?.Name == "VI")
        {
            ran = true;
            foreach (var target in vi.Descendants("Call").Attributes("target")
                         .Select(attribute => attribute.Value).Distinct().Order())
                targets.Add(target);
        }

        // ONE FOLDER PER CALL, so it goes again: kept only for a failed export that left a file to
        // inspect, and then named in the answer. A verified export, or one that wrote nothing,
        // leaves no folder behind - every pylv_apply used to add one to %TEMP% for good.
        var keep = !ran && File.Exists(exportPath);
        if (!keep) RemoveVerifyFolder(exportDirectory);
        SweepVerifyFolders(Path.GetDirectoryName(exportDirectory)!, TimeSpan.FromDays(1));

        var step = new JsonObject
        {
            ["step"] = "verify",
            ["ran"] = ran,
            ["errorCode"] = errorCode,
            ["callTargets"] = targets,
            ["exportPath"] = keep ? exportPath : null,
        };
        if (errorMessage is not null)
            step["note"] = "The AIXML export was unavailable. Call targets remain unverified. " + errorMessage;
        return step;
    }

    private static void RemoveVerifyFolder(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The failed exports kept for inspection go after a day, so they cannot pile up either.</summary>
    internal static void SweepVerifyFolders(string root, TimeSpan olderThan)
    {
        if (!Directory.Exists(root)) return;
        var cutoff = DateTime.UtcNow - olderThan;
        foreach (var folder in Directory.EnumerateDirectories(root))
            if (Directory.GetLastWriteTimeUtc(folder) < cutoff)
                RemoveVerifyFolder(folder);
    }

    private async Task<JsonObject> VerifyStepAsync(string viPath, int timeoutSeconds,
                                                   CancellationToken ct)
    {
        var step = await VerifyExportAsync(viPath, timeoutSeconds, ct);

        // Call targets report which VI each call points at. Check the wire types independently.
        // After a retarget onto a subVI whose pane holds
        // typedefs they do not: the stub was cloned with the bare underlying type, so every wired
        // input comes out coerced. Nothing else in this cycle sees that - validation, the
        // retarget and a run all pass - which is why the check belongs here, at the step that
        // creates the defect, rather than at generation time where the call still targets the stub
        // and no dot can exist yet.
        var dots = await new TypedefTools(connection).CoercedTerminalsAsync(viPath,
            timeoutSeconds, ct: ct);

        if (dots is null)
        {
            step["coercionDots"] = null;
        }
        else
        {
            step["coercionDots"] = dots.Count;
            if (dots.Count > 0)
            {
                var where = new JsonArray();
                foreach (var d in dots) where.Add(d);
                step["coercedTerminals"] = where;
            }
        }

        // THE GATE pylv_rebuild has always named and never checked: "ExecState was not read - do
        // it through VI Server; 0 means eBad". A retarget that breaks the connector pane contract
        // shows up ONLY here - measured 2026-09-09, a caller was Error 1003 while this step's
        // callTargets were all correct, the export was clean and validate answered errorCode 0.
        var reading = await new ExecStateTools(connection).ReadAsync(
            viPath, helperAixmlPath: null, helperViPath: null, regenerateHelper: false,
            timeoutSeconds, ct: ct);

        if (reading is null)
        {
            step["execState"] = null;
            step["execStateNote"] = "not read - the helper could not be run. That is not a clean " +
                                    "bill of health; it is no measurement at all.";
        }
        else
        {
            step["execState"] = reading.State;
            step["execStateMeaning"] = ExecStateTools.Meaning(reading.State);
            step["broken"] = reading.Broken;
            if (reading.LinkerErrors.Length > 0) step["linkerErrors"] = reading.LinkerErrors;
            if (reading.Errors is { Count: > 0 }) step["errors"] = ExecStateTools.ErrorsNode(reading);
            if (reading.CouldNotOpen) step["execStateCode"] = reading.Code;
        }

        step["note"] = (step["note"]?.GetValue<string>()
                       ?? (step["ran"]!.GetValue<bool>()
                           ? "Exporting does not keep the VI in memory - measured - so the path can " +
                             "still be regenerated afterwards. Only lvai_open_file burns it."
                           : "The AIXML export was unavailable or incomplete. Call targets remain unverified.")) +
                       (dots is { Count: > 0 }
                           ? $" {dots.Count} terminal(s) now wear a COERCION DOT: the retarget " +
                             "linked, but the subVI's pane carries typedefs the stub could not. " +
                             "Repair with lvai_bind_typedef_constants."
                           : "") +
                       (reading is { Broken: true }
                           ? " THE VI IS NOT EXECUTABLE (eBad). The edit was written. A breached " +
                             "connector pane contract is the usual cause and it never mentions linking."
                           : "");
        return step;
    }

    /// <summary>
    /// After a <c>connection</c> operation: the VIs under the edited VI's folder that link to it,
    /// and - when a terminal was made required - the warning that each one leaving it unwired is
    /// now broken. LabVIEW reads only the CALLEE's flags (measured 2026-12-01: a caller built
    /// against B recommended was broken once B was required), so a caller's own copy protects
    /// nothing.
    /// </summary>
    private static JsonObject CallerCheckStep(string viPath, IReadOnlyList<Operation> operations)
    {
        var required = operations.Where(o => o.Op == "connection")
            .Select(o => o.Tail[0]["--connection=".Length..])
            .Where(spec => spec.StartsWith("required=", StringComparison.Ordinal))
            .Select(spec => spec["required=".Length..])
            .ToList();
        // a caller binds a subVI's terminals BY SLOT: a caller built before a move still wires the
        // old slots and is broken ("source double, sink void" - measured 2026-12-02)
        var moved = operations.Where(o => o.Op == "move")
            .SelectMany(o => o.Tail)
            .Select(spec => spec["--move=".Length..])
            .Select(spec => spec[(spec.IndexOf('=') + 1)..])
            .ToList();
        // a caller keeps its own copy of the callee's pane: after a PATTERN change it is "Bad
        // linkage to subVI" although no conIdx moved (4833 -> 4835 under Use Scale.vi, 2026-12-02;
        // the script told the user no caller had to be touched until then). Regenerating the
        // caller relinks it.
        var patternChanged = operations.Any(o => o.Op == "conpane");
        var (callers, scanned, truncated) = PossibleCallers(viPath);
        var list = new JsonArray();
        foreach (var c in callers) list.Add(c);
        var warnings = new List<string>();
        if (required.Count > 0)
            warnings.Add($"{string.Join(", ", required.Select(r => $"'{r}'"))} is now REQUIRED: every " +
                         "caller that leaves it unwired is BROKEN (LabVIEW: \"required input '<label>' " +
                         "is not wired\").");
        if (moved.Count > 0)
            warnings.Add($"{string.Join(", ", moved.Select(m => $"'{m}'"))} moved to another slot: a " +
                         "caller binds by SLOT, so every caller wiring a moved terminal still wires " +
                         "the old slot and is BROKEN (LabVIEW: \"You have connected two terminals of " +
                         "different types ... the sink is void\") until that call is rewired.");
        if (patternChanged)
            warnings.Add("The PATTERN changed: no terminal moved, but every caller still holds the " +
                         "old pane and is BROKEN (LabVIEW: \"SubVI '<name>': Bad linkage to subVI\") " +
                         "until it is relinked - regenerate it, or Relink To SubVI in LabVIEW.");
        return new JsonObject
        {
            ["step"] = "callerCheck",
            ["madeRequired"] = new JsonArray([.. required.Select(r => (JsonNode)r)]),
            ["moved"] = new JsonArray([.. moved.Select(m => (JsonNode)m)]),
            ["patternChanged"] = patternChanged,
            ["possibleCallers"] = list,
            ["scannedFiles"] = scanned,
            ["scanTruncated"] = truncated,
            ["warning"] = warnings.Count == 0
                ? null
                : string.Join(" ", warnings) + " Check each possibleCaller with lvai_exec_state. The " +
                  "list is a byte search of the VI's folder for its file name - callers elsewhere " +
                  "are not seen.",
        };
    }

    /// <summary>
    /// Files under the VI's folder whose bytes hold the VI's file name as LabVIEW's link info
    /// writes it: a length byte, then the name (measured on Pane Caller.vi, 2026-12-01). A byte
    /// search, so it is "possible": a same-named VI elsewhere matches too, and so does a renamed
    /// COPY of the VI, which holds its own original name the same way.
    /// </summary>
    internal static (List<string> Callers, int Scanned, bool Truncated) PossibleCallers(
        string viPath, int maxFiles = 3000)
    {
        var full = Path.GetFullPath(viPath);
        var name = Path.GetFileName(full);
        var nameBytes = System.Text.Encoding.Latin1.GetBytes(name);
        if (nameBytes.Length > 255) return ([], 0, false);
        byte[] needle = [(byte)nameBytes.Length, .. nameBytes];

        var callers = new List<string>();
        var scanned = 0;
        var truncated = false;
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(Path.GetDirectoryName(full)!, "*.*",
                    SearchOption.AllDirectories)
                .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".vi" or ".vim" or ".vit");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { return ([], 0, false); }

        foreach (var file in files)
        {
            if (string.Equals(Path.GetFullPath(file), full, StringComparison.OrdinalIgnoreCase))
                continue;
            if (scanned >= maxFiles) { truncated = true; break; }
            scanned++;
            try
            {
                if (File.Info(file).Length > 64L << 20) continue;
                if (File.ReadAllBytes(file).AsSpan().IndexOf(needle) >= 0) callers.Add(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        callers.Sort(StringComparer.OrdinalIgnoreCase);
        return (callers, scanned, truncated);
    }

    /// <summary>
    /// Whether a saved .vi still carries compiled code. The resource map names each block by its
    /// four-character type, so a VICD block leaves the ASCII bytes <c>VICD</c> in the file. Measured
    /// 2026-09-29: present in a VI converted while its callee was loaded, absent after
    /// pylv-strip-compiled.py and in a VI converted with nothing loaded.
    /// </summary>
    internal static bool ContainsCompiledCode(string viPath)
    {
        if (!File.Exists(viPath)) return false;
        // The file's OWN resource map, not its bytes: a caller of a .vim embeds each instance as a
        // whole VI with its own VICD (RsrcMap).
        return RsrcMap.Lists(File.ReadAllBytes(viPath), "VICD");
    }

    private static string PyOutcome(bool ok, string? failedAt, JsonArray steps, Stopwatch total,
                                    string viPath, string bundleDirectory, bool keepBundle,
                                    string note)
    {
        total.Stop();
        if (!keepBundle && Directory.Exists(bundleDirectory))
            try { Directory.Delete(bundleDirectory, recursive: true); }
            catch (IOException) { keepBundle = true; }
            catch (UnauthorizedAccessException) { keepBundle = true; }

        return new JsonObject
        {
            ["ok"] = ok,
            ["failedAtStep"] = failedAt,
            ["viPath"] = Path.GetFullPath(viPath),
            ["viBytes"] = File.Exists(viPath) ? File.Info(viPath).Length : 0,
            ["bundleDirectory"] = keepBundle ? bundleDirectory : null,
            ["bundleKept"] = keepBundle,
            ["steps"] = steps,
            ["totalElapsedMs"] = total.ElapsedMilliseconds,
            ["note"] = note,
        }.ToJsonString(Indented);
    }

    // ---------------------------------------------------------------- operations

    /// <summary>
    /// One entry of operationsJson. Parsed into a record rather than handled as free JSON so a
    /// misspelling is refused HERE, by name, before anything on disk has been touched - a bad
    /// operation discovered after the extract would leave a half-applied bundle behind.
    /// </summary>
    internal sealed record Operation(string Op, string Script, bool NeedsSingleHeap,
                                     IReadOnlyList<string> Tail)
    {
        public IEnumerable<string> Arguments(string mainXml, string? heapXml, string directory) =>
            Op switch
            {
                // conpane reads the whole bundle; the other two are diagram edits and need the heap.
                "conpane" or "connection" or "move" => [directory, .. Tail],
                "retarget" => [mainXml, heapXml!, .. Tail],
                _ => [heapXml!, .. Tail],
            };

        public static List<Operation> ParseAll(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return [];

            JsonNode? node;
            try { node = JsonNode.Parse(json); }
            catch (JsonException bad)
            {
                throw new ArgumentException(
                    $"operationsJson is not valid JSON: {bad.Message}. It is a JSON array, for " +
                    """example [{"op":"conpane","pattern":4815}].""");
            }

            if (node is not JsonArray array)
                throw new ArgumentException(
                    "operationsJson must be a JSON ARRAY of operations, even for a single one.");

            return [.. array.Select((entry, i) => Parse(entry, i))];
        }

        private static Operation Parse(JsonNode? entry, int index)
        {
            if (entry is not JsonObject o)
                throw new ArgumentException($"operationsJson[{index}] is not an object.");

            var op = o["op"]?.GetValue<string>()
                ?? throw new ArgumentException($"operationsJson[{index}] has no \"op\".");

            switch (op)
            {
                case "conpane":
                    var pattern = Int(o, "pattern", index, op);
                    return new Operation(op, "pylv-conpane.py", false,
                        ["--pattern", pattern.ToString()]);

                case "retarget":
                    var tail = new List<string> { Text(o, "from", index, op), Text(o, "to", index, op) };
                    if (o["path"]?.GetValue<string>() is { Length: > 0 } path)
                        tail.AddRange(["--path", path]);
                    return new Operation(op, "pylv-retarget-subvi.py", true, tail);

                case "placeLabels":
                    var place = new List<string> { "--place", Text(o, "place", index, op) };
                    if (o["side"]?.GetValue<string>() is { Length: > 0 } side)
                    {
                        if (side is not ("auto" or "above" or "below"))
                            throw new ArgumentException(
                                $"operationsJson[{index}] \"side\" is '{side}'; it must be auto, " +
                                "above or below.");
                        place.AddRange(["--side", side]);
                    }
                    if (o["gap"] is { } gap) place.AddRange(["--gap", gap.GetValue<int>().ToString()]);
                    return new Operation(op, "pylv-place-labels.py", true, place);

                case "connection":
                    // Only on an explicit request (the user's rule of 2026-12-01): an existing
                    // VI keeps its flags otherwise, so no tool issues this op on its own.
                    var terminal = Text(o, "terminal", index, op);
                    var connection = Text(o, "connection", index, op);
                    if (connection is not ("required" or "recommended" or "optional"))
                        throw new ArgumentException(
                            $"operationsJson[{index}] \"connection\" is '{connection}'; it must be " +
                            "required, recommended or optional.");
                    // One argument, `=` form, so a label that starts with '-' is not read as an
                    // option; the connection word comes first, so a label may hold '='.
                    return new Operation(op, "pylv-conpane.py", false,
                        [$"--connection={connection}={terminal}"]);

                case "move":
                    // Only on an explicit request, like connection: every caller wiring a moved
                    // terminal is broken afterwards (measured 2026-12-02, experiments/pane-move).
                    if (o["moves"] is not JsonObject moves || moves.Count == 0)
                        throw new ArgumentException(
                            $"operationsJson[{index}] is a 'move' operation and needs \"moves\": " +
                            """an object of label -> conIdx, e.g. {"A":7,"B":11}.""");
                    var specs = new List<string>();
                    foreach (var (label, slot) in moves)
                    {
                        if (slot is not JsonValue v || !v.TryGetValue<int>(out var conIdx) || conIdx < 0)
                            throw new ArgumentException(
                                $"operationsJson[{index}] \"moves\": '{label}' must map to a conIdx " +
                                "(a whole number from 0).");
                        specs.Add($"--move={conIdx}={label}");
                    }
                    return new Operation(op, "pylv-conpane.py", false, specs);

                default:
                    throw new ArgumentException(
                        $"operationsJson[{index}] has op '{op}', which this build does not know. " +
                        "The five are conpane, connection, move, retarget and placeLabels.");
            }
        }

        private static string Text(JsonObject o, string key, int index, string op) =>
            o[key]?.GetValue<string>() is { Length: > 0 } value ? value
                : throw new ArgumentException(
                    $"operationsJson[{index}] is a '{op}' operation and needs \"{key}\".");

        private static int Int(JsonObject o, string key, int index, string op) =>
            o[key] is { } value ? value.GetValue<int>()
                : throw new ArgumentException(
                    $"operationsJson[{index}] is a '{op}' operation and needs \"{key}\".");
    }

    /// <summary>Every helper script's listing mode, which is what inspect mode runs.</summary>
    private static IEnumerable<(string Label, string Script, string[] Args)> Listings(
        string mainXml, string[] heaps, string directory)
    {
        yield return ("connectorPane", "pylv-conpane.py", [directory, "--show"]);
        if (heaps.Length == 1)
        {
            yield return ("subViLinks", "pylv-retarget-subvi.py", [mainXml, heaps[0], "--list"]);
            yield return ("diagramLabels", "pylv-place-labels.py", [heaps[0], "--list"]);
        }
    }

    internal static async Task<JsonObject> RunScriptAsync(
        PyLabview.Bundle bundle, string scriptsDirectory, string script, IEnumerable<string> args,
        string label, int timeoutSeconds, CancellationToken ct)
    {
        var path = Path.Combine(scriptsDirectory, script);
        if (!File.Exists(path))
            return new JsonObject
            {
                ["step"] = label,
                ["exitCode"] = -1,
                ["stderr"] = $"No helper script at '{path}'. It ships under scripts\\ next to the " +
                             "exe; a source checkout has it under scripts\\ in the repository.",
            };

        var run = await PyLabview.RunAsync(bundle, path, args, Rpc.ClampToolWait(timeoutSeconds), ct);
        return new JsonObject
        {
            ["step"] = label,
            ["script"] = script,
            ["exitCode"] = run.ExitCode,
            ["stdout"] = run.StdOut.TrimEnd(),
            ["stderr"] = run.StdErr.Length == 0 ? null : run.StdErr.TrimEnd(),
            ["elapsedMs"] = run.ElapsedMs,
        };
    }

    // ---------------------------------------------------------------- reading sub-answers

    /// <summary>
    /// A sub-tool's answer as a node, or the raw string when it is not JSON at all. Kept whole
    /// rather than summarised: the whole point of composing these is that a failure must read the
    /// same as it would from calling the tool directly.
    /// </summary>
    private static JsonNode? Parsed(string answer)
    {
        try { return JsonNode.Parse(answer); }
        catch (JsonException) { return JsonValue.Create(answer); }
    }

    private static int? ErrorCode(string answer) =>
        Parsed(answer) is JsonObject o && o.TryGetPropertyValue("errorCode", out var code)
            ? code?.GetValue<int>() : null;

    private static string? Field(string answer, string key) =>
        Parsed(answer) is JsonObject o ? o[key]?.GetValue<string>() : null;

    /// <summary>An lvai RPC answer failed when its errorCode is not 0, or when Rpc.Guard wrapped it.</summary>
    private static bool Failed(string answer) => ErrorCode(answer) is not 0 || Guarded(answer);

    /// <summary>A pylv tool answer succeeded when it says so - those carry `ok`, not `errorCode`.</summary>
    private static bool Succeeded(string answer) =>
        Parsed(answer) is JsonObject o && o["ok"]?.GetValue<bool>() == true;

    private static bool Guarded(string answer) =>
        Parsed(answer) is JsonObject o && o.TryGetPropertyValue("ok", out var ok) &&
        ok?.GetValue<bool>() == false;
}
