using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// The AIXML round-trip: LabVIEW's textual representation of a block diagram.
/// VI -> XML is read-only; XML -> VI and apply-to-VI create or modify real code on disk.
///
/// The format has no published schema (no XSD ships with the addon), so the practical
/// way to author it is: convert a similar VI first, study the output, then modify it.
/// Nodes carry a 'uid' and wires are expressed as "terminal:uid.terminal" references in
/// the inputs/outputs attributes.
/// </summary>
[McpServerToolType]
internal sealed class AixmlTools
{
    [McpServerTool(Name = "lvai_convert_vi_to_aixml", ReadOnly = true,
                   Title = "Convert a VI to AIXML")]
    [Description("""
        Inspect: export an existing VI to AIXML text and write it to
        aiXmlFilePath; the VI is not modified. With returnContent the XML also comes back inline.
        The reference path for learning AIXML: export an NI example or palette VI and copy its shape.
        Exports of INSTALLATION VIs (examples, vi.lib, user.lib, LVAddons) are cached on disk, so a
        second read is not read again; your own code is NEVER cached (its subVIs change behind it).
        `fromCache`/`cacheNote` say which happened; `refresh` re-exports.
        A VI inside an `.llb` container file (every DAQmx VI) is read by its path THROUGH the `.llb`:
        `...\configure\task.llb\DAQmx Clear Task.vi`.
        A cached NI export is served first, then the reader's own. `exportBy` names whose export
        came back.
        """)]
    public async Task<string> ConvertViToAixmlAsync(
        [Description(@"Absolute path to the source .vi")] string viPath,
        [Description(@"Absolute local path of the .xml file to write. An earlier AIXML export there is replaced, so `xmlWritten` true means THIS call wrote it; any other file is refused and kept")] string aiXmlFilePath,
        [Description("Also return the written XML inline")] bool returnContent = true,
        [Description("Truncate inline content to this many characters (0 = unlimited)")]
        int maxContentChars = 60000,
        [Description("Local budget in seconds")] int timeoutSeconds = 180,
        [Description("Ignore any cached export and read the VI again")] bool refresh = false,
        CancellationToken ct = default)
    {
        if (CtlRefusal(viPath) is { } ctl) return ctl;
        return await ReadWithComposerAsync(viPath, aiXmlFilePath, returnContent, maxContentChars,
                                           timeoutSeconds, AixmlBackend.Current, ct, refresh);
    }

    /// <summary>
    /// A `.ctl` has no diagram to export: the convert answered an EMPTY document for one, which a
    /// field build read as "the type is empty" (report 2026-11-28). Refused by name instead, with
    /// the tool that does read a control's type.
    /// </summary>
    internal static string? CtlRefusal(string viPath) =>
        string.Equals(Path.GetExtension(viPath), ".ctl", StringComparison.OrdinalIgnoreCase)
            ? Json.Error("ctlNotConvertible",
                "A .ctl is a control, not a VI: AIXML export answers an empty document for it. " +
                "Read its type with lvai_describe_ctl (fields, enum items, array element types); " +
                "to use it in AIXML, write the type literal and bind the instance afterwards " +
                "(ctl= on a Control/Indicator, lvai_bind_typedef_constants for a constant).",
                new { viPath })
            : null;

    [McpServerTool(Name = "lvai_convert_vis_to_aixml", ReadOnly = true,
                   Title = "Convert several VIs to AIXML in one call")]
    [Description("""
        Inspect: export SEVERAL VIs to AIXML in one call, into outputDirectory. Use it to triage
        candidates (which example or template to start from) instead of one call per VI or parallel
        lvai_convert_vi_to_aixml calls: the VIs are read four at once, cached exports straight from
        the cache.
        Caching rules are those of lvai_convert_vi_to_aixml (installation VIs only). Content is not
        returned inline by default; each answer gives that VI's xmlPath to read.
        """)]
    public async Task<string> ConvertVisToAixmlAsync(
        [Description("Absolute .vi paths, ONE PER LINE")] string viPaths,
        [Description(@"Absolute path of the directory to write the .xml files into")]
        string outputDirectory,
        [Description("Also return each export inline")] bool returnContent = false,
        [Description("Truncate each inline export to this many characters (0 = unlimited)")]
        int maxContentChars = 20000,
        [Description("Local budget in seconds, per VI")] int timeoutSeconds = 180,
        [Description("Ignore cached exports and read the VIs again")] bool refresh = false,
        CancellationToken ct = default) =>
        WithBackend(await ConvertVisToAixmlCoreAsync(viPaths, outputDirectory, returnContent,
            maxContentChars, timeoutSeconds, refresh, roots: null, ct), AixmlBackend.Current);

    /// <summary>The body of <see cref="ConvertVisToAixmlAsync"/>, with the installation roots
    /// left open: tests pass their own tree, so the cache rules run on the code that ships.</summary>
    internal async Task<string> ConvertVisToAixmlCoreAsync(
        string viPaths, string outputDirectory, bool returnContent, int maxContentChars,
        int timeoutSeconds, bool refresh, IReadOnlyList<string>? roots,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(async () =>
        {
            if (AixmlComposer.Locate(out var missing) is not { } setup)
                return Json.Error("backendNotAvailable", missing);
            // NEWLINE separated, deliberately not on commas or semicolons as well (the removed
            // Rpc.SplitList did): both are legal characters in a Windows path - a VI under
            // `C:\Data\Rev 2, final\` would arrive as two nonexistent paths and be reported as two
            // failures. A line break cannot occur in a path: Path.GetInvalidFileNameChars covers
            // the control characters.
            //
            // Duplicates collapse rather than being exported twice; the same VI named twice in one
            // request is a caller assembling a candidate list, not a request for two exports.
            var paths = viPaths
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries |
                                     StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var folder = Path.GetFullPath(outputDirectory);
            Directory.CreateDirectory(folder);

            var outputs = paths.Select(vi => Path.Combine(folder, ExportName(vi))).ToList();
            var stopwatch = Stopwatch.StartNew();

            // the reader: each VI through the export cache, NI's cached export first - the
            // single-VI tool's route; reads run in the resident Python workers, four at once
            var rowsRead = new JsonNode?[paths.Count];
            int cached = 0, readFresh = 0, readFailed = 0;
            await Parallel.ForEachAsync(Enumerable.Range(0, paths.Count),
                new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
                async (i, token) =>
                {
                    var outcome = await CachedReader.ReadAsync(setup, paths[i], outputs[i],
                        timeoutSeconds, token, refresh, roots);
                    var ok = outcome.Result.Written;
                    if (!ok) Interlocked.Increment(ref readFailed);
                    else if (outcome.ServedFrom is not null) Interlocked.Increment(ref cached);
                    else Interlocked.Increment(ref readFresh);
                    var row = await RowAsync(i, outcome.ServedFrom is not null, ok ? 0 : -1,
                                             ok ? "No Error" : outcome.Result.Message);
                    row["exportBy"] = outcome.ServedFrom == AixmlBackend.Grpc ? "NI's converter (cached)" : "vi2aixml.py";
                    row["cacheNote"] = outcome.Note;
                    if (ok)
                        foreach (var (key, value) in ControlLooks.NotCarriedFields(outputs[i], notes: false))
                            row[key] = value;
                    rowsRead[i] = row;
                });
            stopwatch.Stop();
            return Json.Document(new JsonObject
            {
                ["requested"] = paths.Count,
                ["fromCache"] = cached,
                ["exported"] = readFresh,
                ["failed"] = readFailed,
                ["elapsedMs"] = stopwatch.ElapsedMilliseconds,
                ["outputDirectory"] = folder,
                ["note"] = "Read by the pylabview backend's reader through the export cache - " +
                           "no LabVIEW asked. " + CachedReader.ReaderProvenance,
                ["results"] = new JsonArray([.. rowsRead]),
            });

            async Task<JsonNode> RowAsync(int i, bool fromCache, int errorCode, string errorMessage)
            {
                var written = File.Exists(outputs[i]);
                var row = new JsonObject
                {
                    ["viPath"] = paths[i],
                    ["xmlWritten"] = written,
                    ["xmlPath"] = written ? outputs[i] : null,
                    ["xmlBytes"] = written ? File.Info(outputs[i]).Length : 0,
                    ["fromCache"] = fromCache,
                    ["errorCode"] = errorCode,
                    ["errorMessage"] = errorMessage,
                };

                if (!returnContent || !written) return row;

                var text = await File.ReadAllTextAsync(outputs[i], ct);
                var truncated = maxContentChars > 0 && text.Length > maxContentChars;
                row["xmlTruncated"] = truncated;
                row["xml"] = truncated ? text[..maxContentChars] : text;
                return row;
            }
        });

    /// <summary>
    /// A readable file name that cannot collide. Two examples called <c>Read Data.vi</c> in
    /// different folders are different VIs, so the leaf name alone would have one overwrite the
    /// other; the hash of the full path keeps them apart while the name stays recognisable.
    /// </summary>
    internal static string ExportName(string viPath)
    {
        var hash = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(
            System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(viPath).ToLowerInvariant())))[..8];

        var stem = Path.GetFileNameWithoutExtension(viPath);
        foreach (var c in Path.GetInvalidFileNameChars()) stem = stem.Replace(c, '_');

        return $"{stem}.{hash}.xml";
    }

    [McpServerTool(Name = "lvai_check_aixml", ReadOnly = true,
                   Title = "Pre-check an AIXML file without LabVIEW")]
    [Description("""
        Inspect: pre-check an AIXML file for faults composing does NOT catch. Pure text
        analysis - no LabVIEW, milliseconds, works in CI. Run it BEFORE lvai_validate_aixml, never
        instead of it: terminal names, types, wiring and cycles are left to the composer and LabVIEW.
        ERRORS: a `uid_parent` naming no element (the element lands on the top-level diagram); a
        Control, Indicator or Constant with no `value`, or with no net attribute (`outputs` on
        Control/Constant, `inputs` on Indicator - required even when unwired, spelled
        `outputs="value:"`) - each costs the WHOLE document with nothing written;
        `propertyNameUnknown`, a property name with its category dropped (`read+Version Number` on
        {LV.Application} killed LabVIEW; lvai_convert_aixml_to_vi and lvai_validate_aixml REFUSE such
        a document).
        WARNINGS: a duplicate `uid` (renumbered silently); a Ring default not in its `values`; an
        enum `value` given as a LABEL (written as 0) or past the last item (clamped); a pane terminal
        with no `connection` (read as REQUIRED - a required output breaks every caller with 1003); a
        `timestamp` value that is no literal (ISO 8601 or LabVIEW seconds); `propertyNameNotKnown`/`methodNameNotKnown`/`viServerClassUnknown` with the
        nearest known name (a prompt to verify, not a verdict). INFO: uids in LabVIEW's reserved range.
        Not checked: an attribute the schema does not declare (`text` on FreeLabel).
        `fix` writes a missing value literal for a Control/Indicator but NEVER for a Constant (the
        literal is data), never repairs a timestamp, and writes a missing net only where the document
        decides it (empty net if nothing reads it, the net if exactly one thing does).
        newVi (default): the house default is `error in` connection="required", or without `error in`
        the most important input. A flag the AIXML STATES is kept, with a warning
        (`errorInNotRequired`, `noRequiredInput`); fix writes required only where `error in` has no
        `connection`. Pass newVi: false for a VI that ALREADY EXISTS - then no pane flag is checked
        or repaired.
        """)]
    public Task<string> CheckAixmlAsync(
        [Description(@"Absolute path to the .xml file to check")] string aiXmlFilePath,
        [Description("Also REPAIR what is unambiguous: a duplicate uid, a reserved-range uid, an enum "
                   + "LABEL value (to its index), an output with no `connection` (to recommended), a "
                   + "property name missing its category when exactly one full name fits. Never "
                   + "repaired: a dangling uid_parent, a bad Ring default, an enum index out of range, "
                   + "a required INPUT")]
        bool fix = false,
        [Description("Where to write the repaired XML. Omit to overwrite aiXmlFilePath in place")]
        string? fixedPath = null,
        CancellationToken ct = default,
        [Description("""
            True for a COMPLETELY NEW VI (needs a required input); false for a VI that already
            exists, so no pane flag is checked or repaired and its callers keep working.
            """)]
        bool newVi = true)
    {
        _ = ct;
        var policy = newVi ? AixmlCheck.PanePolicy.NewVi : AixmlCheck.PanePolicy.KeepAsIs;
        if (!File.Exists(aiXmlFilePath))
            return Task.FromResult(Json.Error("badArguments", $"No file at '{aiXmlFilePath}'."));

        string text;
        try { text = File.ReadAllText(aiXmlFilePath); }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException
                                        or ArgumentException or NotSupportedException)
        {
            return Task.FromResult(Json.Error("unreadable",
                $"'{aiXmlFilePath}' could not be read as text."));
        }

        // TIMED like every other tool. Without it the only way to learn what the check costs is
        // to bracket the call from outside, which in an agent loop measures model latency - about
        // 7 s per turn - and not the analysis. It is also the number that makes the case for this
        // tool: measured locally, 0.91 ms for a 47.5 kB VI against 477-610 ms for ValidateAIXML.
        var clock = Stopwatch.StartNew();

        if (!fix)
        {
            var plain = AixmlCheck.Summarise(AixmlCheck.Check(text, policy));
            plain["aiXmlFilePath"] = Path.GetFullPath(aiXmlFilePath);
            plain["diagramChain"] = ChainEstimate(text);
            return Task.FromResult(Json.Document(Timed(plain, clock)));
        }

        var repaired = AixmlCheck.Fix(text, policy);
        var answer = AixmlCheck.Summarise(repaired.Remaining);
        answer["aiXmlFilePath"] = Path.GetFullPath(aiXmlFilePath);
        answer["diagramChain"] = ChainEstimate(text);
        answer["repairs"] =
            new JsonArray([.. repaired.Repairs.Select(r => (JsonNode)r.ToJson())]);

        // NOTHING IS WRITTEN WHEN NOTHING WAS REPAIRED, so a clean file is never rewritten - and
        // therefore never reformatted - by asking for a repair that turned out unnecessary.
        if (repaired.Repairs.Count == 0)
        {
            answer["written"] = false;
            answer["writeNote"] = "Nothing was repairable, so no file was written.";
            return Task.FromResult(Json.Document(Timed(answer, clock)));
        }

        var target = fixedPath ?? aiXmlFilePath;
        try { File.WriteAllText(target, repaired.Xml); }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException
                                        or ArgumentException or NotSupportedException
                                        or DirectoryNotFoundException)
        {
            answer["written"] = false;
            answer["writeNote"] = $"Repaired in memory but could not write '{target}': "
                                  + failure.Message;
            return Task.FromResult(Json.Document(Timed(answer, clock)));
        }

        answer["written"] = true;
        answer["writtenTo"] = Path.GetFullPath(target);
        if (AixmlShorthand.Expand(text).Changed)
            answer["writtenInFull"] = "uid_parent and outputs you left out are written out in this file.";
        answer["writeNote"] = "Re-read the file before editing it further: repairing renumbers "
                            + "elements, so uids in your notes may be stale. No wire name changed - "
                            + "a wire name is a token, not a reference to a uid.";
        return Task.FromResult(Json.Document(Timed(answer, clock)));
    }

    /// <summary>
    /// The longest dependency chain of the document, BEFORE anything is generated - the cheap half
    /// of the size rule (DiagramSize). Not a finding: a long chain is not a fault LabVIEW would
    /// accept silently, it is a diagram that will render too wide, and the answer names the
    /// elements along the chain so the stretch to fold into a subVI is visible.
    /// </summary>
    internal static JsonObject? ChainEstimate(string text)
    {
        text = AixmlShorthand.Expand(text).Xml;
        if (DiagramSize.Chain(text) is not { } chain) return null;
        var width = DiagramSize.EstimateWidth(text);
        var wide = width is { } w && w.Pixels > DiagramSize.MaxWidth * 1.1;
        var over = chain.Stages > DiagramSize.MaxChainStages;
        // AT the budget is not safely within it: measured 2026-10-02, ten stages rendered 1797 px
        // (the ATM main VI) and 1977 px (a Web Browser program, two loops with Case structures
        // nested in them), so the per-stage width of a structure-heavy diagram is ~200 px.
        var atBudget = chain.Stages == DiagramSize.MaxChainStages;
        return new JsonObject
        {
            ["longestChainStages"] = chain.Stages,
            ["budgetStages"] = DiagramSize.MaxChainStages,
            ["withinBudget"] = !over && !wide,
            ["atBudget"] = atBudget,
            ["longestChain"] = chain.Chain,
            ["estimatedWidth"] = width?.Pixels,
            ["widest"] = wide ? width!.Widest.DeepClone() : null,
            ["note"] = wide
                ? $"THIS DIAGRAM WILL PROBABLY COME OUT TOO WIDE: about {width!.Pixels} px against {DiagramSize.MaxWidth} " +
                  $"(estimated from the text, usually within 15 %).{DiagramSize.WidestText(width)} Change it before " +
                  "generating: fold a SEQUENTIAL stretch of `longestChain` into ONE new subVI, break a formula's long line, " +
                  "or give cases fewer columns. Loops with no wire between them cost nothing: they are placed one above the other."
                : atBudget
                ? $"The longest chain is exactly the budget of {DiagramSize.MaxChainStages} stages, and " +
                  "that is not safely within it: ten stages have rendered 1797 px and 1977 px, the wider " +
                  "one with Case structures nested in loops (~200 px a stage). If the chain runs through " +
                  "nested structures, fold one stage into a subVI now; otherwise the render decides."
                : over
                ? $"The longest chain is {chain.Stages} stages against a budget of " +
                  $"{DiagramSize.MaxChainStages} - one stage renders about 145-185 px, so this " +
                  "diagram will come out wider than 1920 px. Fold a SEQUENTIAL stretch of " +
                  "`longestChain` (inside the widest structure, if that is where it runs) into " +
                  "ONE new subVI before generating."
                : "Within the chain budget. The render after generation is still the verdict: " +
                  "long constants and labels widen a diagram without adding a stage.",
        };
    }

    /// <summary>
    /// The path to hand to LabVIEW, repaired if it needed and could be repaired. A repair goes to a
    /// COPY in TEMP and never touches the caller's file - the same discipline
    /// <see cref="SymbolicUids"/> uses, and for the same reason: this sits between an author and
    /// code generation, where a surprise edit is worse than a reported fault.
    /// </summary>
    internal static (string Path, JsonObject? Report) Repaired(string aixmlPath,
        AixmlCheck.PanePolicy policy = AixmlCheck.PanePolicy.Authored)
    {
        string text;
        try { text = File.ReadAllText(aixmlPath); }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException
                                        or ArgumentException or NotSupportedException)
        {
            return (aixmlPath, null);
        }

        var fixedUp = AixmlCheck.Fix(text, policy);
        if (fixedUp.Repairs.Count == 0) return (aixmlPath, null);

        var target = AixmlShorthand.DerivedPath("repaired", aixmlPath, Path.GetFileName(aixmlPath));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, fixedUp.Xml);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException
                                        or ArgumentException or NotSupportedException)
        {
            return (aixmlPath, null);   // generate from the original rather than not at all
        }

        return (target, new JsonObject
        {
            ["repaired"] = true,
            ["repairs"] = new JsonArray([.. fixedUp.Repairs.Select(r => (JsonNode)r.ToJson())]),
            ["generatedFrom"] = target,
            ["note"] = "Your file was NOT modified. The faults above are ones LabVIEW accepts "
                     + "silently, so they were repaired into a copy and the VI was generated from "
                     + "that. Apply them to your source with lvai_check_aixml fix:true if you want "
                     + "the two to match.",
        });
    }

    /// <summary>
    /// The one pre-check finding that BLOCKS an RPC: a Property Node field with its category
    /// dropped (<see cref="AixmlCheck.CrashingPropertyName"/>). Every other finding is reported and
    /// left to LabVIEW, because LabVIEW accepts those documents; this one was measured killing
    /// LabVIEW inside ConvertAIXMLToVI (4 of 4 runs, `Fatal insanities ... in ReportInsanities`),
    /// and a crash takes the whole session with it - every later call answers `Unavailable` until
    /// a restart. ValidateAIXML is guarded too: it hands the document to the same generator, and
    /// whether it survives the name is NOT measured, which is no reason to find out on a live
    /// session. Returns the refusal, or null to go ahead (also when the file cannot be read - the
    /// RPC reports that in the vocabulary the caller knows).
    /// </summary>
    internal static string? CrashGuard(string aixmlPath, bool allow)
    {
        if (allow) return null;
        string text;
        try { text = File.ReadAllText(aixmlPath); }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException
                                        or ArgumentException or NotSupportedException) { return null; }

        var fatal = AixmlCheck.Check(text).Where(f => f.Code == AixmlCheck.CrashingPropertyName).ToList();
        if (fatal.Count == 0) return null;
        return Json.Error("propertyNameWouldCrashLabview",
            "Nothing was sent to LabVIEW: this document uses a property name with its category "
            + "dropped, and that was measured KILLING LabVIEW inside NI's ConvertAIXMLToVI (removed 2026-12-21). Each finding "
            + "names the full property. lvai_check_aixml with fix: true writes the full names into "
            + "the file (fields and terminal names), and lvai_generate_vi repairs it by itself; "
            + "allowUnknownPropertyNames: true sends the document anyway.",
            new
            {
                aiXmlFilePath = Path.GetFullPath(aixmlPath),
                findings = fatal.Select(f => new { f.Code, f.Uid, f.Message }).ToArray(),
            });
    }

    /// <summary>
    /// The pre-check as a sub-answer for the RPC tools. Returns null when the file cannot be read,
    /// which is deliberately NOT an error here: the RPC below will report a missing or unreadable
    /// file in the vocabulary the caller already knows.
    /// </summary>
    internal static JsonObject? PreCheck(string aixmlPath,
        AixmlCheck.PanePolicy policy = AixmlCheck.PanePolicy.Authored)
    {
        string text;
        try { text = File.ReadAllText(aixmlPath); }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException
                                        or ArgumentException or NotSupportedException) { return null; }

        return AixmlCheck.Summarise(AixmlCheck.Check(text, policy));
    }

    /// <summary>
    /// The pre-check reduced to what belongs in another tool's answer: nothing at all when the file
    /// is clean, so a passing call is not made noisier by a check that found nothing.
    /// </summary>
    internal static JsonNode? PreCheckIfInteresting(string aixmlPath)
    {
        var answer = PreCheck(aixmlPath);
        if (answer is null) return null;
        var interesting = answer["errors"]?.GetValue<int>() > 0
                          || answer["warnings"]?.GetValue<int>() > 0;
        return interesting ? answer : null;
    }

    /// <summary>
    /// Stamps a check answer with how long the analysis took. Separate from the RPC tools' own
    /// timing because this one never reaches LabVIEW: the number's job is to show the DIFFERENCE -
    /// sub-millisecond text analysis against hundreds of milliseconds for ValidateAIXML - which is
    /// the whole argument for running it first, and in CI where there is no LabVIEW at all.
    /// </summary>
    private static JsonObject Timed(JsonObject answer, Stopwatch clock)
    {
        clock.Stop();
        answer["elapsedMs"] = clock.Elapsed.TotalMilliseconds;
        answer["labviewNeeded"] = false;
        return answer;
    }

    [McpServerTool(Name = "lvai_validate_aixml", ReadOnly = true, Title = "Validate an AIXML file")]
    [Description("""
        Generate: validate an AIXML file without creating anything - the document is COMPOSED into
        a scratch folder and deleted, so errorCode 0 means the composer can build it; what it cannot
        build it refuses by name (`composerRefused`). An unwired REQUIRED subVI input, or a wire no
        coercion fits into an indicator or subVI input, is named in `wiringFaults` - and REFUSED
        with `strict`. Neither proves behaviour (a swapped same-type wire passes): convert and run.
        lvai_generate_vi runs the whole chain for you. Authoring rules: lvai_aixml_reference.
        """)]
    public async Task<string> ValidateAixmlAsync(
        [Description(@"Absolute path to the .xml file to validate")] string aiXmlFilePath,
        [Description("Local budget in seconds")] int timeoutSeconds = 120,
        [Description("""
            Send a document whose property name lacks its category (`Version Number`) instead of
            refusing it; that shape has killed LabVIEW. Only for measuring it.
            """)]
        bool allowUnknownPropertyNames = false,
        [Description("""
            Refuse the document (errorCode non-zero, composerRefused) for a wiring fault LabVIEW
            would load broken - an unwired required subVI input above all - instead of answering
            errorCode 0 with it in `wiringFaults`. Default false.
            """)]
        bool strict = false,
        CancellationToken ct = default)
    {
        return WithBackend(await Rpc.GuardAsync(async () =>
        {
            if (CrashGuard(aiXmlFilePath, allowUnknownPropertyNames) is { } refusal) return refusal;
            return await ValidateWithComposerAsync(aiXmlFilePath, timeoutSeconds, AixmlBackend.Current, ct, strict);
        }), AixmlBackend.Current);
    }

    [McpServerTool(Name = "lvai_convert_aixml_to_vi", Destructive = true, OpenWorld = true,
                   Title = "Create a VI from AIXML (writes a .vi)")]
    [Description("""
        Generate: create a .vi at viPath from an AIXML file, OVERWRITING whatever is there. Prefer lvai_generate_vi, which validates, converts, checks the pane and
        lays out in one call. Read lvai_aixml_reference before authoring: a `uid.terminal` string
        names a NET, fan-out repeats it, and terminal names are literal labels to look up.
        The composer does not type-check wiring, so a written file is not a working one:
        checkExecutable answers `executable`, and a broken VI comes back ok false with a `warning`
        and LabVIEW's Error List lines under `errors`.
        A Call to project-local code resolves BY FILE: near the caller, or anywhere projectPath or
        searchDirs name. A .ctl is never accepted as a target. docs/aixml-call-loaded-vi.md.
        """)]
    public async Task<string> ConvertAixmlToViAsync(
        [Description(@"Absolute path to the source AIXML .xml file")] string aiXmlFilePath,
        [Description(@"Absolute path of the .vi to create - WILL BE OVERWRITTEN")] string viPath,
        [Description("Open the created VI in the LabVIEW editor")] bool openVI = false,
        [Description("Local budget in seconds")] int timeoutSeconds = 240,
        [Description("Read the written VI's execution state and answer `executable`; a broken VI then answers ok false")]
        bool checkExecutable = true,
        [Description("""
            Convert a document whose property name lacks its category (`Version Number`) instead of
            refusing it; that shape KILLS LabVIEW here. lvai_check_aixml with fix repairs it.
            """)]
        bool allowUnknownPropertyNames = false,
        CancellationToken ct = default,
        [Description(ComposerSearch.ProjectPathDescription)] string? projectPath = null,
        [Description(ComposerSearch.SearchDirsDescription)] string? searchDirs = null)
    {
        var choice = AixmlBackend.Current;
        var (folders, searchProblem) = ComposerSearch.Resolve(projectPath, searchDirs);
        if (searchProblem is not null)
            return Json.Error("badArguments", searchProblem, new { projectPath, searchDirs, nothingWritten = true });
        using var search = ComposerSearch.Use(folders, projectPath);
        var converted = WithBackend(await Rpc.GuardAsync(async () =>
        {
            // BEFORE THE RPC, because after it there may be no LabVIEW left to answer: the preCheck
            // further down is reported in the answer, which a crashed LabVIEW never produces.
            if (CrashGuard(aiXmlFilePath, allowUnknownPropertyNames) is { } refusal) return refusal;

            // THE SAME GUARD AS lvai_generate_vi's, one layer down. This RPC is what a caller
            // reaches for when they want LabVIEW's own tolerance - and here there is none worth
            // having: a .vim target is accepted, answers errorCode 0, and writes a VI that is
            // eBad. MalleableVi carries the measurement and the route that works.
            if (MalleableVi.IsMalleableTarget(viPath))
                return Json.Error("malleableTarget", MalleableVi.Refusal,
                                  new { viPath = Path.GetFullPath(viPath) });

            // only for the CLIENT's own convert: the server's tools that convert onto an
            // existing VI do it inside their own close-and-reopen sequence (StaleInMemoryGuard)
            if (AixmlBackend.ClientTool.Value == "lvai_convert_aixml_to_vi")
            {
                var (stale, watch) = await new StaleInMemoryGuard().CheckAsync([viPath], timeoutSeconds, ct);
                if (stale is not null) return stale;
                StaleInMemoryGuard.Composing.Value = watch;
            }
            return await ConvertWithComposerAsync(aiXmlFilePath, viPath, openVI, timeoutSeconds,
                                                  checkExecutable, choice, ct);
        }), choice);
        return AixmlBackend.ClientTool.Value == "lvai_convert_aixml_to_vi" ? WithNotLaidOut(converted) : converted;
    }

    /// <summary>
    /// A VI the CLIENT converted itself is not laid out: this RPC composes and writes, and only
    /// lvai_generate_vi runs our layout after it. A user's diagram of 2026-12-08 - constants in a
    /// column at the left edge, wires running back - looked exactly like that, and the answer gave
    /// no hint. The server's own tools convert through here too and lay out afterwards, so only the
    /// client's call is marked.
    /// </summary>
    internal static string WithNotLaidOut(string answer)
    {
        if (JsonNode.Parse(answer) is not JsonObject o || o["viExistsNow"]?.GetValue<bool>() != true) return answer;
        o["laidOut"] = false;
        o["notLaidOut"] = new JsonObject
        {
            ["reason"] = "convertOnly",
            ["note"] = "lvai_convert_aixml_to_vi writes the VI as composed - the block diagram is NOT laid out " +
                       "and the panel not cleaned up. For a deliverable use lvai_generate_vi, or lay this VI out " +
                       "now with lvai_layout_diagram.",
        };
        return o.ToJsonString(Indented);
    }

    // ------------------------------------------------------------ the pylabview backend
    //
    // The same three tools, answered by our own composer and reader instead of NI's service. The
    // answers keep the RPC shape - errorCode and errorMessage first - so lvai_generate_vi and every
    // caller that reads them stays unchanged; what differs is said in the answer, never implied.

    private static readonly JsonSerializerOptions Indented = Json.Answer;

    /// <summary>An answer with the backend that produced it added.</summary>
    internal static string WithBackend(string answer, AixmlBackend.Choice choice)
    {
        if (JsonNode.Parse(answer) is not JsonObject o) return answer;
        o["backend"] = choice.Name;
        o["backendSource"] = choice.Source;
        return o.ToJsonString(Indented);
    }

    private static string BackendNotAvailable(string missing, AixmlBackend.Choice choice) =>
        Json.Error("backendNotAvailable", missing,
                   new { backend = choice.Name, backendSource = choice.Source });

    internal static string ComposerAnswer(AixmlComposer.Result result, AixmlBackend.Choice choice,
                                         IEnumerable<(string Key, JsonNode? Value)> facts)
    {
        var o = new JsonObject
        {
            ["errorCode"] = result.ErrorCode,
            ["errorMessage"] = result.Message,
        };
        if (!result.Written) o["errorKind"] = result.Kind;
        o["backend"] = choice.Name;
        o["backendSource"] = choice.Source;
        foreach (var (key, value) in facts) o[key] = value;
        if (result.Report.Length > 0)
            o["composerReport"] = new JsonArray([.. result.Report.Select(r => (JsonNode)r)]);
        if (result.Warning is { } warning) o["versionWarning"] = warning;
        o["elapsedMs"] = result.ElapsedMs;
        return o.ToJsonString(Indented);
    }

    /// <summary>
    /// The folder the AIXML sits in, searched for Call targets after the VI's own folder - the
    /// composer resolves a sibling by file, where NI's converter resolves one by being loaded.
    /// </summary>
    internal static string[] SearchFolders(string aixmlPath, string? viPath = null)
    {
        var folders = new List<string>();
        // NOT OUR OWN SCRATCH TREE: the generators keep their AIXML in %TEMP%\LabVIEWMCP, and the
        // composer searches a folder three levels deep - into the layout step's backups, copies of
        // the user's VIs. A test VI regenerated from such an AIXML linked its subject to
        // layout\<id>\Detect Pump Changes.vi (2026-11-01). That folder is scratch, never a project.
        if (Path.GetDirectoryName(Path.GetFullPath(aixmlPath)) is { Length: > 0 } folder &&
            !IsOurScratch(folder))
            folders.Add(folder);
        // THE PROJECT THE VI BELONGS TO: the folder of the nearest .lvproj up to three levels
        // above the target. A test VI in Tests\Acquisition calls SubVIs\Acquisition\X.vi, which
        // neither its own folder nor the AIXML's reaches - the gap the first PC AI DI TDMS build
        // hit with lvai_generate_vi (docs/cold-build-pc-ai-di-tdms.md, item 4).
        if (viPath is not null && NearestProjectFolder(viPath) is { } project &&
            !folders.Contains(project, StringComparer.OrdinalIgnoreCase))
            folders.Add(project);
        return [.. folders];
    }

    internal static bool IsOurScratch(string folder)
    {
        var scratch = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "LabVIEWMCP"));
        var full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
        return full.Equals(scratch, StringComparison.OrdinalIgnoreCase) ||
               full.StartsWith(scratch + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    internal static string? NearestProjectFolder(string viPath)
    {
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(viPath));
            for (var level = 0; level <= 3 && dir is { Length: > 0 }; level++)
            {
                if (IsOurScratch(dir)) return null;
                if (Directory.EnumerateFiles(dir, "*.lvproj").Any()) return dir;
                dir = Path.GetDirectoryName(dir);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private static async Task<string> ValidateWithComposerAsync(
        string aixmlPath, int timeoutSeconds, AixmlBackend.Choice choice, CancellationToken ct, bool strict = false)
    {
        if (AixmlComposer.Locate(out var missing) is not { } setup)
            return BackendNotAvailable(missing, choice);

        var symbolic = SymbolicUids.Prepare(aixmlPath);
        var scratch = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "compose-validate",
                                   Guid.NewGuid().ToString("N"));
        try
        {
            var result = await AixmlComposer.ComposeAsync(setup, symbolic.PathForLabview,
                Path.Combine(scratch, Path.GetFileNameWithoutExtension(aixmlPath) + ".vi"),
                SearchFolders(aixmlPath), timeoutSeconds, ct, strict);
            // THE WIRING FAULTS BY NAME (issue #272): an unwired required subVI input answered
            // errorCode 0 with the fault only as a WARNING line in composerReport, and LabVIEW
            // loaded the VI broken
            var faults = WiringFaults(result.Report);
            (string, JsonNode?)[] faultFacts = faults.Count > 0
                ? [("wiringFaults", new JsonArray([.. faults.Select(f => (JsonNode)f)]))]
                : [];
            return ComposerAnswer(result, choice,
                [.. SymbolicFacts(symbolic),
                 ("validatedBy", JsonValue.Create("composer")),
                 ("strict", JsonValue.Create(strict)),
                 .. faultFacts,
                 ("validateNote", JsonValue.Create(
                     "The pylabview backend has no separate validation: this COMPOSED the VI into a " +
                     "scratch folder and deleted it. errorCode 0 means the composer can build the " +
                     "document; it refuses by name what it cannot (errorKind composerRefused). " +
                     (strict
                         ? "strict: a wiring fault LabVIEW would load broken was refused too. "
                         : "A wiring fault LabVIEW would load broken is listed in wiringFaults, not " +
                           "refused - pass strict to refuse it. ") +
                     "Neither checks behaviour: convert it, read executable, and run it.")),
                 ("preCheck", PreCheckIfInteresting(aixmlPath))]);
        }
        finally
        {
            try { Directory.Delete(scratch, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The composer's `WARNING: wiring: ...` report lines, as the fault text alone.</summary>
    internal static List<string> WiringFaults(IEnumerable<string> report)
    {
        const string prefix = "WARNING: wiring: ";
        const string suffix = " - LabVIEW will load this VI broken";
        return [.. report.Where(r => r.StartsWith(prefix, StringComparison.Ordinal))
                         .Select(r => r[prefix.Length..] is var f && f.EndsWith(suffix, StringComparison.Ordinal)
                             ? f[..^suffix.Length] : r[prefix.Length..])];
    }

    private async Task<string> ConvertWithComposerAsync(
        string aixmlPath, string viPath, bool openVI, int timeoutSeconds, bool checkExecutable,
        AixmlBackend.Choice choice, CancellationToken ct)
    {
        if (AixmlComposer.Locate(out var missing) is not { } setup)
            return BackendNotAvailable(missing, choice);

        var existedBefore = File.Exists(viPath);
        var symbolic = SymbolicUids.Prepare(aixmlPath);
        // A LIBRARY MEMBER STAYS ONE: a bare _name is qualified with the owners the file it
        // replaces names for itself, in a copy of the document (LibraryMembership)
        var membership = LibraryMembership.Prepare(symbolic.PathForLabview, viPath);
        if (membership.Decision?.Refusal is { } ownerMismatch)
            return Json.Error("libraryOwnerMismatch", ownerMismatch,
                              new { viPath = Path.GetFullPath(viPath), owners = membership.Decision.Owners });
        var result = await AixmlComposer.ComposeAsync(setup, membership.PathForComposer, viPath,
                                                      SearchFolders(aixmlPath, viPath), timeoutSeconds, ct);

        // loaded by another call while it was composed: refused as the check before it would have been
        if (result.HeldInMemory is { } nowHeld)
        {
            var full = Path.GetFullPath(viPath);
            return StaleInMemoryGuard.RefusalJson([full],
                new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase) { [full] = nowHeld });
        }

        // A CLASS METHOD COMPOSED AS ITS MEMBER (`X.lvclass\3AM.vi`) is listed in that class BEFORE
        // LabVIEW reads it - otherwise it loads as "the library does not claim to own this VI"
        var classListing = result.Written ? ClassMemberListing.Ensure(viPath) : null;

        // AN ENTRY OF A BATCH WHOSE LabVIEW WORK WAITS FOR THE BATCH'S END (a class member beside its
        // siblings, GenerationSchedule.LabviewDeferred): reading the state now would load the class
        // while a sibling is still being written
        var deferred = checkExecutable && result.Written && GenerationSchedule.LabviewDeferred.Value;
        var read = checkExecutable && result.Written && !deferred
            ? await ReadExecutabilityAsync(viPath, timeoutSeconds, ct)
            : Executability.NotRead;
        var compiled = result.Written && File.Exists(viPath) && ContainsCompiledCode(viPath);
        return ComposerAnswer(result, choice,
            [.. SymbolicFacts(symbolic),
             ("viPath", JsonValue.Create(Path.GetFullPath(viPath))),
             ("viExisted", JsonValue.Create(existedBefore)),
             ("libraryMembership", membership.Fact()),
             ("classMembership", classListing?.Fact()),
             ("viExistsNow", JsonValue.Create(File.Exists(viPath))),
             ("viBytes", JsonValue.Create(File.Exists(viPath) ? File.Info(viPath).Length : 0)),
             ("sourceOnly", result.Written ? JsonValue.Create(!compiled) : null),
             .. read.Facts(checkExecutable && result.Written),
             ("execStateDeferred", deferred ? JsonValue.Create(true) : null),
             ("openVINote", openVI
                 ? JsonValue.Create("Not opened: the pylabview backend writes the file and has no " +
                                    "road into the IDE. Open it with lvai_open_file.")
                 : null),
             ("memoryNote", existedBefore && result.Written
                 ? JsonValue.Create("A VI already at this path was overwritten ON DISK. If LabVIEW " +
                     "has it loaded it keeps serving its in-memory copy, which the composer cannot " +
                     "see. Close the project " +
                     "(lvai_close_active_project) before trusting a run.")
                 : null),
             ("preCheck", PreCheckIfInteresting(aixmlPath))]);
    }

    /// <summary>
    /// What LabVIEW says of a written VI: its execution state, the Error List's lines when it is
    /// broken, or why it could not be opened or measured. Read by the convert step, and at the end
    /// of an lvai_generate_vis batch for the entries whose LabVIEW work waited (GenerationSchedule).
    /// </summary>
    internal sealed record Executability(int? ExecState, string? ExecNote, string? OpenError,
                                         JsonNode? Errors, string? ErrorsNotRead)
    {
        internal static readonly Executability NotRead = new(null, null, null, null, null);

        /// <summary>The broken files the Error List blames and nothing else, or null (<see cref="CalleesAtWork"/>).</summary>
        internal IReadOnlyList<string>? OnlyCalleesBroken => Broken ? CalleesAtWork.OnlyDependencies(Errors) : null;
        /// <summary>Callees another call was still writing when the wait for them ended.</summary>
        internal IReadOnlyList<string> CalleesStillWritten { get; init; } = [];
        internal long WaitedForCalleesMs { get; init; }

        internal bool Broken => ExecState == 0;
        internal bool Unopenable => OpenError is not null;

        /// <summary>The convert answer's fields, in its order; <paramref name="asked"/> is a read that was asked for.</summary>
        internal IEnumerable<(string, JsonNode?)> Facts(bool asked) =>
        [
            ("execState", ExecState is null ? null : JsonValue.Create(ExecState.Value)),
            ("executable", Unopenable ? JsonValue.Create(false)
                : ExecState is null or < 0 ? null : JsonValue.Create(ExecState.Value != 0)),
            ("ok", Unopenable ? JsonValue.Create(false)
                : asked && ExecState is >= 0 ? JsonValue.Create(!Broken) : null),
            ("openError", Unopenable ? JsonValue.Create(OpenError) : null),
            ("errors", Errors?.DeepClone()),
            ("errorsNotReadBecause", ErrorsNotRead is null ? null : JsonValue.Create(ErrorsNotRead)),
            ("executableNote", ExecNote is null ? null : JsonValue.Create(ExecNote)),
            .. OnlyCalleesBroken is { Count: > 0 } blamed
                ? new (string, JsonNode?)[] { ("onlyCalleesBroken", new JsonArray([.. blamed.Select(b => (JsonNode)b)])) } : [],
            .. CalleesStillWritten.Count > 0
                ? new (string, JsonNode?)[] { ("calleesBeingWritten",
                    new JsonArray([.. CalleesStillWritten.Select(b => (JsonNode)b)])) } : [],
            .. WaitedForCalleesMs >= 500
                ? new (string, JsonNode?)[] { ("waitedForCalleesMs", JsonValue.Create(WaitedForCalleesMs)) } : [],
            ("warning", Broken
                ? JsonValue.Create("The VI was WRITTEN but is BROKEN (execState 0). The composer " +
                    "does not type-check wiring; `errors` holds the lines LabVIEW's Error List " +
                    "shows for it, each with its explanation" + (Errors is null
                        ? " - not read this time: ask lvai_exec_state for them."
                        : "."))
                : Unopenable
                    ? JsonValue.Create("The VI was WRITTEN and LabVIEW could NOT OPEN it - " +
                        OpenError + ". A file LabVIEW refuses to load is broken, not unmeasured; " +
                        "report it with LabVIEW's message.")
                    : null),
        ];
    }

    /// <summary>
    /// The state of a VI as it will be used: while it reads as broken and another call is writing one of its
    /// callees, it is read again when that is done.
    /// </summary>
    internal static async Task<Executability> ReadExecutabilityAsync(string viPath, int timeoutSeconds,
                                                                     CancellationToken ct)
    {
        var (read, atWork, waited) = await CalleesAtWork.ReadSettledAsync(
            viPath, () => ReadExecutabilityOnceAsync(viPath, timeoutSeconds, ct), r => r.Broken || r.Unopenable, ct);
        return read with { CalleesStillWritten = atWork, WaitedForCalleesMs = waited };
    }

    private static async Task<Executability> ReadExecutabilityOnceAsync(string viPath, int timeoutSeconds,
                                                                        CancellationToken ct)
    {
        // OVER ActiveX, NOT NI's SERVICE - the whole point of this backend is not to need it. The
        // COM route refuses to START LabVIEW (one started that way quits when the call ends and
        // leaves a dialog behind), so with no LabVIEW running the state is reported unmeasured.
        int? execState = null;
        string? execNote = null;
        var written = ViVerdicts.WrittenOf(viPath);
        // A VI LabVIEW CANNOT OPEN is a verdict, not a missing measurement: LabVIEW was reached and
        // refused the file. It answered `ok: null` with the reason only in executableNote until
        // 2026-10-12 - the user's bug report, a composed test calling eight class methods that
        // LabVIEW refused as `Memory or data structure corrupt` (Error 74).
        string? openError = null;
        try
        {
            if (ToolkitHold.Current.Value is { } toolkits) await toolkits.AddAsync(viPath, timeoutSeconds, ct);
            execState = await LabViewCom.ExecStateAsync(viPath, timeoutSeconds, ct);
        }
        catch (LabViewCom.ComException e) when (e.Kind == LabViewCom.ViNotOpened)
        {
            openError = e.Message.TrimEnd('.');
        }
        catch (LabViewCom.ComException e)
        {
            execNote = $"Not measured ({e.Kind}): {e.Message.TrimEnd('.')}. The VI is written; " +
                       "whether it runs is unknown.";
        }

        // what waits for this VI (lvai_check_build_contract mode=callees) must not take it for done
        if (openError is not null || execState >= 0)
            ViVerdicts.Read(viPath, openError is not null || execState == 0, written);

        // THE COMPOSER DOES NOT TYPE-CHECK WIRING, so a broken result is where the cause matters
        // most: the composed exec-state helper reads the Error List's lines (Get Errors), only
        // here, because the direct read above has no such property.
        JsonNode? errors = null;
        string? errorsNotRead = null;
        if (execState == 0)
        {
            try
            {
                var read = await ExecStateTools.ReadOverComAsync(viPath, timeoutSeconds, ct);
                errors = ExecStateTools.ErrorsNode(read.Reading);
                if (errors is null)
                    errorsNotRead = read.WhyNoHelper ?? ExecStateTools.ErrorsNotReadBecause(read.Reading);
            }
            catch (LabViewCom.ComException e) { errorsNotRead = $"{e.Kind}: {e.Message}"; }
        }
        return new Executability(execState, execNote, openError, errors, errorsNotRead);
    }

    /// <summary>
    /// The read of <see cref="ConvertViToAixmlAsync"/> with the installation roots left open:
    /// tests pass their own tree, so the cache rules run on the code that ships.
    /// </summary>
    internal static Task<string> ReadViCoreAsync(
        string viPath, string aixmlPath, bool returnContent, int maxContentChars, int timeoutSeconds,
        bool refresh, IReadOnlyList<string>? roots, CancellationToken ct = default) =>
        ReadWithComposerAsync(viPath, aixmlPath, returnContent, maxContentChars, timeoutSeconds,
                              AixmlBackend.Current, ct, refresh, roots);

    private static async Task<string> ReadWithComposerAsync(
        string viPath, string aixmlPath, bool returnContent, int maxContentChars, int timeoutSeconds,
        AixmlBackend.Choice choice, CancellationToken ct, bool refresh = false,
        IReadOnlyList<string>? roots = null)
    {
        if (AixmlComposer.Locate(out var missing) is not { } setup)
            return BackendNotAvailable(missing, choice);
        if (StaleTargetRefusal(aixmlPath) is { } locked) return locked;

        // Through the export cache since 2026-10-15: NI's cached export first, then the reader's
        // own, then a fresh read that is cached under the reader's key (CachedReader).
        var read = await CachedReader.ReadAsync(setup, viPath, aixmlPath, timeoutSeconds, ct,
                                                refresh, roots);
        return ComposerAnswer(read.Result, choice,
            [.. await FileFactsAsync(aixmlPath, returnContent, maxContentChars, ct),
             .. (read.Result.Written ? ControlLooks.NotCarriedFields(aixmlPath, notes: true) : []),
             ("fromCache", JsonValue.Create(read.ServedFrom is not null)),
             ("exportBy", JsonValue.Create(read.ServedFrom == AixmlBackend.Grpc
                 ? "NI's converter (from the cache)" : "vi2aixml.py, the pylabview reader")),
             ("cacheNote", JsonValue.Create(read.Note)),
             ("readerNote", JsonValue.Create(read.ServedFrom == AixmlBackend.Grpc
                 ? "This export is NI's own, served from the cache - not the reader's. Pass refresh " +
                   "to read the VI with vi2aixml.py."
                 : "Read by vi2aixml.py, NOT by NI's converter. Measured 2026-10-12 against NI's own " +
                 "exports of 747 VIs (locked VIs and stale cache entries left out): 392 identical in " +
                 "every fact; elements 97.7 %, constant values 96.4 %, wires 93.5 %, attributes " +
                 "95.5 %. Read back and recomposed, 129 of the composer's 130 tests still compute " +
                 "what they did. Treat a difference from an NI export as the reader's until shown " +
                 "otherwise."))]);
    }

    /// <summary>
    /// Whether a VI carries compiled code - the `VICD` block. Ours are written source-only, and a
    /// stale compiled block was measured running the OLD diagram (docs/pylabview-stale-compiled-code.md),
    /// so this is asked of the file rather than assumed.
    /// </summary>
    internal static bool ContainsCompiledCode(string viPath)
    {
        var bytes = File.ReadAllBytes(viPath);
        ReadOnlySpan<byte> tag = "VICD"u8;
        return bytes.AsSpan().IndexOf(tag) >= 0;
    }

    /// <summary>
    /// What to add to a response when the source used symbolic uids - nothing at all when it did
    /// not, so an ordinary numbered file's answer keeps exactly the shape it always had.
    /// </summary>
    private static (string, JsonNode?)[] SymbolicFacts(SymbolicUids.Result symbolic)
    {
        if (!symbolic.Rewritten) return [];

        var map = new JsonObject();
        foreach (var pair in symbolic.Map) map[pair.Key] = JsonValue.Create(pair.Value);

        return [
            ("symbolicUids", map),
            ("aiXmlSentToLabview", JsonValue.Create(symbolic.PathForLabview)),
            ("symbolicNote", JsonValue.Create(
                "This source used symbolic uids; they were numbered before LabVIEW saw it. A " +
                "message naming a number refers to the file at aiXmlSentToLabview, and " +
                "symbolicUids gives the symbol each number came from.")),
        ];
    }

    /// <summary>
    /// A file already at the export target is REMOVED before the export (issues #215, #217). The
    /// answer's `xmlWritten`, `xmlBytes` and `xml` describe whatever file sits at the path
    /// afterwards, so a failed read - the reader's or NI's - over a file an earlier call left there
    /// answered that earlier VI's content as this one's: `pylv_apply` verified call targets and
    /// `lvai_swap_subvis` counted sockets on the wrong export. Null when the target is free; a
    /// refusal when the old file cannot be removed, because it would be read back as this export -
    /// and, since 2026-12-16, when it is no earlier export at all (<see cref="ExportTarget"/>): until
    /// then any file the path named was deleted.
    /// </summary>
    internal static string? StaleTargetRefusal(string aixmlPath)
    {
        if (ExportTarget.AixmlRefusal(aixmlPath) is { } refused) return refused;
        try
        {
            if (File.Exists(aixmlPath)) File.Delete(aixmlPath);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Json.Error("exportTargetLocked",
                $"A file already at '{aixmlPath}' could not be removed ({e.Message}), and it would be " +
                "read back as this export. Pass another aiXmlFilePath.",
                new { aiXmlFilePath = aixmlPath });
        }
    }

    private static async Task<(string, JsonNode?)[]> FileFactsAsync(
        string path, bool includeContent, int maxChars, CancellationToken ct)
    {
        if (!File.Exists(path))
            return [("xmlWritten", JsonValue.Create(false))];

        var info = File.Info(path);
        var facts = new List<(string, JsonNode?)>
        {
            ("xmlWritten", JsonValue.Create(true)),
            ("xmlPath", JsonValue.Create(info.FullName)),
            ("xmlBytes", JsonValue.Create(info.Length)),
        };

        if (includeContent)
        {
            var text = await File.ReadAllTextAsync(path, ct);
            var truncated = maxChars > 0 && text.Length > maxChars;
            facts.Add(("xmlTruncated", JsonValue.Create(truncated)));
            facts.Add(("xml", JsonValue.Create(truncated ? text[..maxChars] : text)));
        }

        return [.. facts];
    }
}
