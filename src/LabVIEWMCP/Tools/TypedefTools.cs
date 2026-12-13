using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Lvai;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Binding a generated VI's block diagram constants to the typedefs its subVI expects.
///
/// WHY THIS IS A TOOL. A generated VI reaches project-local code by exactly one route:
/// <see cref="PlaceholderTools"/> clones the subject's connector pane into a stub, AIXML calls the
/// stub, and <c>pylv_apply</c>'s retarget re-points the call at the real VI. That route works - and
/// it is silently lossy whenever the subject's pane carries typedefs, because AIXML cannot express
/// that a control is an instance of a `.ctl` and the stub therefore comes out with the bare
/// underlying type. The call then links, runs and validates while every such terminal wears a
/// COERCION DOT. Measured 2026-08-29 on a strict typedef pair: `Borkenkaefer.ctl` and
/// `PFColorctl.ctl` are both `Control VI Type` = 2, the generated constants came out plain `bool`
/// and `uint32`, and `{LV.Terminal} Coercion Dot?` read true on both inputs.
///
/// Nothing in the chain reports it. That is the same defect class as the connector pane, which
/// <c>lvai_generate_vi</c> already refuses to call `ok` for the same reason: validation passes, the
/// run passes, and only a human looking at the diagram sees it.
///
/// THE MECHANISM, and it is not the obvious one.
/// <list type="bullet">
/// <item><c>{LV.Terminal} Create Constant</c> makes a constant carrying the terminal's EXACT type,
/// typedef and all, deriving the `.ctl` path with nothing passed in - but it does NOT rewire.
/// Measured: the diagram gained an object (6 -> 7), the old bare constant stayed wired and the
/// coercion dot stayed true. So it cannot be the fix on its own.</item>
/// <item><c>{LV.Constant} Replace</c> with that path re-points the WIRED constant, which is what
/// preserves the wire. Measured dot before = true, dot after = false.</item>
/// </list>
/// So the helper does both: Create Constant to learn the type, read `Typedef:Path` off it, Delete
/// it again, then Replace the real one. The caller never supplies a `.ctl` path.
///
/// ADDRESSING, which took two corrections to get right. <c>{LV.SubVI} Terminals[]</c> is indexed
/// by connector pane SLOT - on pattern 4833 it is 16 entries of which most are empty - so a
/// terminal is found by `Name`, and a constant by its own `Label`.
///
/// A CALL NODE, THOUGH, IS FOUND BY ITS INDEX IN <c>All Objects[]</c>, not by VI Name. Matching on
/// name collapses every call to one node, and a diagram may call one subVI several times: measured
/// on a caller with four coerced terminals across two nodes, the check reported two, and it could
/// equally have reported `clean` while a second node still wore dots - a check tool handing out a
/// green light it had not earned. A hard-coded index is unsafe (one read `CalculateSomething.vi` in
/// one VI and error 1099 in another built from the same AIXML), but an index ENUMERATED and USED in
/// the same call is not: nothing persists it.
///
/// The repair helper still matches the subVI by name, and that is sound: it uses the node only to
/// derive the terminal's TYPE, which is a property of the callee's pane rather than of the call
/// node. What a single node cannot speak for is coercion, so that verdict comes from a sweep over
/// every node instead.
///
/// THE CONSTANT'S LABEL IS THE CONTRACT. AIXML's `_name` on a `Constant` becomes that constant's
/// block diagram label - measured - so authoring
/// <c>&lt;Constant _name="Borkenkaefer" …/&gt;</c> is what makes it findable afterwards. Name every
/// constant you wire into a subVI call after the terminal it feeds; this tool has no other way to
/// tell two boolean constants apart.
/// </summary>
[McpServerToolType]
internal sealed class TypedefTools(LvaiConnection connection)
{
    /// <summary>Name of the helper's AIXML source inside the scripts folder.</summary>
    internal const string HelperAixmlFileName = "lvbd_bind_constant.xml";

    [McpServerTool(Name = "lvai_bind_typedef_constants", Destructive = true, OpenWorld = true,
                   Title = "Bind a call's constants to the typedefs its subVI expects")]
    [Description("""
        Typedef: re-point block diagram CONSTANTS wired into a subVI call so they carry the typedef
        the subVI terminal expects - removes the coercion dots a placeholder swap leaves (AIXML
        cannot express a typedef). Saves the VI in place. No .ctl path is passed: it is read off the
        terminal. For a dot whose source is a pane CONTROL use lvai_bind_pane_typedef instead.
        Each constant is found by its LABEL: author it as `_name="<terminal name>"`, else pass
        constantLabels.
        By default the bind is written INTO THE FILE with no LabVIEW and no project (`route:
        "file"`; save version kept; `coercedAfter` read from the file). Where that does not fit -
        a VI LabVIEW holds, a library-owned, array or nested typedef, a constant already bound -
        LabVIEW's route runs and `fileRouteSkipped` says why. docs/typedef-constants.md §3c.
        LabVIEW's route needs a project OPEN and ACTIVE in the IDE (else Error 1055): pass
        projectPath and the call opens it (and closes it again if it opened it), or open it first.
        subViName is resolved first: a bare class-member name maps onto the one qualified name it
        matches; no match (`subViNotOnDiagram`) or several (`subViNameAmbiguous`) is refused before
        any edit, listing the diagram's names. `subViNameResolved` says which name was used.
        THE VERDICT is a sweep over every subVI node, not the per-terminal rows (wrong when one
        subVI is called twice): `coercedAtBoundTerminals: 0` - no dot left on the terminals asked
        for, on any node of that call - is the proof; null means the sweep could not run -
        conclude nothing. Dots elsewhere stay listed in `stillCoerced`/`coercedAfter` and do not
        fail the bind.
        Finally broken wires are removed (`removeBadWires`), listed under `badWireCleanup`; a sink
        that lost its source makes `ok` false.
        """)]
    public async Task<string> BindTypedefConstantsAsync(
        [Description(@"Absolute path to the .vi whose constants should be bound")] string viPath,
        [Description("""
            The subVI call by VI Name, e.g. 'CalculateSomething.vi'; a class member bare ('Write
            Config.vi') or qualified ('Channel.lvclass:Write Config.vi').
            """)]
        string subViName,
        [Description("""
            Comma-separated terminal names on that call, exactly as lvai_vi_terminals prints them,
            e.g. 'Borkenkaefer,PlantColor'. An already-bound one is replaced again harmlessly.
            """)]
        string terminals,
        [Description("""
            Comma-separated constant labels, matched positionally to `terminals`. Only when the
            labels differ from the terminal names.
            """)]
        string? constantLabels = null,
        [Description("Where to keep the generated helper VI (default: a per-user temp directory)")]
        string? helperViPath = null,
        [Description("The helper's AIXML source (default: lvbd_bind_constant.xml in scriptsDirectory)")]
        string? helperAixmlPath = null,
        [Description("Regenerate the helper VI even when it already exists")]
        bool regenerateHelper = false,
        [Description("Local budget in seconds")] int timeoutSeconds = 300,
        [Description("""
            After the binds, remove broken wires (BD.Remove Bad Wires) and list each under
            `badWireCleanup`; a sink that lost its source fails `ok`
            (`errorKind: badWireCleanupLostConnection`). A VI with no broken wire is not touched.
            """)]
        bool removeBadWires = true,
        [Description(BindRouteDescription)] string? route = null,
        [Description(AixmlBackend.RouteParameterDescription)] string? backend = null,
        [Description("""
            The .lvproj that lists the VI. Used only on LabVIEW's route, which needs it OPEN and
            ACTIVE: the call opens it and closes it again if it opened it (`projectLeftOpen`).
            Without it, LabVIEW's route answers Error 1055 unless a project is active already.
            The file route needs none.
            """)]
        string? projectPath = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(backend, "lvai_bind_typedef_constants", async () =>
        {
            if (!File.Exists(viPath))
                throw new FileNotFoundException($"No VI at '{viPath}'.", viPath);
            if (projectPath is { Length: > 0 } && !File.Exists(projectPath))
                return Json.Error("badArguments", $"No .lvproj at projectPath '{projectPath}'.");

            var wanted = Split(terminals);
            if (wanted.Length == 0)
                return Json.Error("badArguments",
                    "No terminal names were given. Pass `terminals` as a comma-separated list, " +
                    "e.g. 'Borkenkaefer,PlantColor'.",
                    new { terminals });

            var labels = constantLabels is null ? wanted : Split(constantLabels);
            if (labels.Length != wanted.Length)
                return Json.Error("badArguments",
                    $"`constantLabels` has {labels.Length} entries but `terminals` has " +
                    $"{wanted.Length}; they are matched positionally. Omit constantLabels " +
                    "entirely when the labels equal the terminal names, which is the convention.",
                    new { terminals = wanted, constantLabels = labels });

            // ---- 0. THE FILE ROUTE (2026-12-06): the holders, links and dots written as
            // LabVIEW's Replace saves them, no LabVIEW, no project (docs/typedef-constants.md §3c)
            if (InPlaceEditTools.RepresentationRoute(route, out var badRoute) is not { } fileOnly) return badRoute!;
            JsonObject? fileRouteSkipped = null;
            if (!InPlaceEditTools.LabViewOnly(route))
            {
                var (answer, kind, detail) = await BindInFileAsync(viPath, subViName, wanted, labels, timeoutSeconds, ct);
                if (answer is not null) return answer;
                if (fileOnly)
                    return Json.Error("fileRouteRefused",
                        $"The file route does not take this bind ({kind}): {detail}. Nothing was written. Omit " +
                        "route to let LabVIEW do it.", new { viPath, reason = kind });
                fileRouteSkipped = new JsonObject { ["reason"] = kind, ["detail"] = detail };
            }

            var aixml = helperAixmlPath ?? DefaultHelperAixmlPath()
                ?? throw new FileNotFoundException(
                    "The helper's AIXML source could not be located: no scripts folder next to " +
                    "the exe (lvai_status reports it as scriptsDirectory). Pass helperAixmlPath " +
                    $"explicitly, pointing at {HelperAixmlFileName}.");
            if (!File.Exists(aixml))
                throw new FileNotFoundException($"No helper AIXML at '{aixml}'.", aixml);

            var helperVi = Path.GetFullPath(helperViPath ?? DefaultHelperViPath());
            if (Path.GetDirectoryName(helperVi) is { Length: > 0 } directory)
                Directory.CreateDirectory(directory);

            var helperGenerated = false;
            if (regenerateHelper || HelperCache.NeedsRebuild(aixml, helperVi))
            {
                if (await GenerateHelperAsync(aixml, helperVi, timeoutSeconds, ct: ct)
                    is { } failure) return failure;
                helperGenerated = true;
            }

            // LabVIEW's route needs the project ACTIVE; a project opened here is closed at the end
            // (second branch acceptance G2, 2026-12-07: a VI LabVIEW had saved in the pinned
            // instance carries a data space, the file route refuses it, and this tool - unlike
            // bind_pane_typedef and set_representation - had no projectPath, so it answered 1055
            // until the project was opened by hand)
            var openedHere = false;
            JsonObject? openStep = null;
            if (projectPath is { Length: > 0 })
            {
                (var active, openStep) = await TypedefCreateTools.EnsureProjectActiveAsync(
                    connection, Path.GetFullPath(projectPath), timeoutSeconds, ct);
                if (!active)
                    return Json.Error("projectDidNotBecomeActive",
                        "The project did not become active, and {LV.Constant} Replace is a SILENT no-op " +
                        "outside the IDE's own application instance. Nothing was edited.",
                        new JsonObject { ["openProject"] = openStep, ["fileRouteSkipped"] = fileRouteSkipped });
                openedHere = openStep["alreadyActive"] is null;
            }
            try
            {
                var sweepBefore = await SweepAsync(viPath, timeoutSeconds, ct: ct);
                var before = sweepBefore?.Coerced;

                // RESOLVE THE NAME BEFORE THE HELPER SEES IT. The helper matches `{LV.SubVI} VI Name`
                // exactly, and a class member's VI Name is QUALIFIED (`Channel.lvclass:Write
                // Config.vi`), so a bare name used to match no node; the helper then read Terminals[]
                // off an invalid reference, answered Error 1055, and Hint() blamed a missing active
                // project. The sweep already lists every node's name, so the name is settled here.
                // A sweep that could not run resolves nothing: the name goes on as given, and the
                // answer says so in `subViNameResolved`.
                var resolution = sweepBefore is null
                    ? null
                    : ResolveSubViName(subViName, sweepBefore.SubViNames);
                if (resolution is { Resolved: null } refused)
                    return refused.Ambiguous.Count > 0
                        ? Json.Error("subViNameAmbiguous",
                            $"'{subViName}' is a bare name and matches {refused.Ambiguous.Count} " +
                            "different qualified subVIs on this diagram, so it does not say which " +
                            "call is meant. Pass one of the qualified names listed below. Nothing " +
                            "was edited.",
                            new
                            {
                                subViName, candidates = refused.Ambiguous,
                                subVisOnDiagram = refused.OnDiagram,
                            })
                        : Json.Error("subViNotOnDiagram",
                            $"No subVI call on this diagram is named '{subViName}'. A class or " +
                            "library member is matched by its bare name as well as its qualified " +
                            "one; the names actually on the diagram are listed below. Nothing was " +
                            "edited.",
                            new { subViName, subVisOnDiagram = refused.OnDiagram });
                var helperSubVi = resolution?.Resolved ?? subViName;

                // One helper run per terminal, in order. LabVIEW serialises this work anyway - six
                // generate calls issued together were measured at 559 ms against 543 ms sequentially -
                // so there is nothing to win by fanning out, and each run saves the VI, which makes
                // overlapping them actively unsafe.
                var runner = new RunTools(connection);
                var answers = new List<string>(wanted.Length);
                for (var i = 0; i < wanted.Length; i++)
                {
                    var inputs = new JsonObject
                    {
                        ["vi path"] = Path.GetFullPath(viPath),
                        ["subvi name"] = helperSubVi,
                        ["terminal name"] = wanted[i],
                        ["constant label"] = labels[i],
                    }.ToJsonString();

                    answers.Add(await runner.RunViAndReadValuesAsync(
                        helperVi, inputs, includeRawXml: false, helperViPath: null,
                        helperAixmlPath: null, regenerateHelper: false, timeoutSeconds, ct: ct));
                }

                // THE VERDICT IS A SWEEP, not the helper's own reading. The helper matches the subVI by
                // name and can therefore only see ONE call node, so on a diagram that calls the same
                // subVI twice its dot reading described the wrong node: measured, it reported
                // `alreadyClean` for constants it had in fact just replaced. A sweep before and after
                // covers every node and is the only honest proof.
                // THE CLEANUP RUNS BEFORE THE SWEEP, so the sweep reads the diagram as it is left.
                var cleanup = removeBadWires
                    ? await new BadWireCleanup(connection).RunAsync(viPath, timeoutSeconds, ct)
                    : BadWireCleanup.Skipped("removeBadWires was false.");

                var after = await CoercedTerminalsAsync(viPath, timeoutSeconds, ct: ct);

                var described = Describe(answers, wanted, viPath, subViName, helperVi, aixml,
                                         helperGenerated, before, after, resolution);
                if (JsonNode.Parse(described) is not JsonObject result) return described;
                BadWireCleanup.Attach(result, cleanup);
                result["route"] = "labview";
                result["fileRouteSkipped"] = fileRouteSkipped;
                if (openStep is not null)
                {
                    result["openProject"] = openStep;
                    result["projectLeftOpen"] = !openedHere;
                }
                return Json.Document(result);
            }
            finally
            {
                if (openedHere)
                    await new CloseTools(connection).CloseActiveProjectAsync(
                        projectPath: Path.GetFullPath(projectPath!), timeoutSeconds: timeoutSeconds, ct: ct);
            }
        }));

    /// <summary>
    /// THE FILE ROUTE: `pylv-bind-typedef.py` turns each constant into a typedef holder
    /// as LabVIEW's {LV.Constant} Replace saves it - holder, TDCC (and VICC where LabVIEW writes
    /// one), the call's coercion dot cleared, BDEx grown - then compiled code is stripped and the
    /// VI rebuilt over itself, a backup kept first. The verdict is the file's own dot list.
    /// Answers (null, kind, detail) where the bind is not the file route's to make: the VI is in
    /// LabVIEW's memory, or the script refused (a library typedef, an array, a nested typedef, a
    /// constant already bound, ...). Measured against LabVIEW's bind 2026-12-06.
    /// </summary>
    private async Task<(string? Answer, string? Kind, string? Detail)> BindInFileAsync(
        string viPath, string subViName, IReadOnlyList<string> terminals, IReadOnlyList<string> labels,
        int timeoutSeconds, CancellationToken ct)
    {
        var file = Path.GetFullPath(viPath);
        if (Path.GetExtension(file).ToLowerInvariant() is not (".vi" or ".vit"))
            return (null, "fileKind", $"the file route edits .vi and .vit files, not {Path.GetExtension(file)}");
        if (PyLabview.Locate() is not { } bundle) return (null, "notProvisioned", PyLabview.NotProvisionedMessage());
        if (StatusTools.ScriptsDirectory() is not { } scripts) return (null, "noScriptsDirectory", "the scripts folder is missing");
        var memory = await new StaleInMemoryGuard(connection).ReadingAsync(Math.Min(timeoutSeconds, 60), ct);
        if (memory.Held.TryGetValue(file, out var where))
            return (null, "viInMemory", $"LabVIEW holds the VI in memory ({where.Context} instance" +
                                        (where.Modified ? ", with UNSAVED changes" : "") + ")");

        var work = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "bind-constants", Guid.NewGuid().ToString("N")[..12]);
        try
        {
            var py = new PyLabviewTools(connection);
            var extract = JsonNode.Parse(await py.ExtractAsync(file, work, annotate: false, timeoutSeconds, ct));
            var mainXml = extract?["mainXml"]?.GetValue<string>();
            if (mainXml is null || !File.Exists(mainXml)) return (null, "extractFailed", "pylabview could not read the VI");
            var pairs = new JsonArray();
            for (var i = 0; i < terminals.Count; i++)
                pairs.Add(new JsonObject { ["terminal"] = terminals[i], ["constant"] = labels[i] });
            var spec = Path.Combine(work, "spec.json");
            await File.WriteAllTextAsync(spec, new JsonObject
            {
                ["viPath"] = file, ["subVi"] = subViName, ["pairs"] = pairs,
            }.ToJsonString(), ct);
            var bind = await BulkTools.RunScriptAsync(bundle, scripts, "pylv-bind-typedef.py",
                [mainXml, spec], "bindConstants", timeoutSeconds, ct);
            if (bind["exitCode"]?.GetValue<int>() is not 0)
                return BindRefusal(bind["stderr"]?.GetValue<string>());
            var strip = await BulkTools.RunScriptAsync(bundle, scripts, "pylv-strip-compiled.py",
                [work, Path.GetFileNameWithoutExtension(mainXml)], "stripCompiled", timeoutSeconds, ct);
            if (strip["exitCode"]?.GetValue<int>() is not 0)
                return (Json.Error("writeFailed", "Stripping compiled code failed; nothing was written.",
                                   new { viPath = file, step = strip.DeepClone() }), null, null);
            var rebuilt = Path.Combine(work, "rebuilt" + Path.GetExtension(file));
            var rebuild = JsonNode.Parse(await py.RebuildAsync(mainXml, rebuilt, timeoutSeconds, ct));
            if (rebuild?["ok"]?.GetValue<bool>() != true || !File.Exists(rebuilt))
                return (Json.Error("writeFailed", "The rebuild failed; the file is untouched.",
                                   new { viPath = file, rebuild = rebuild?.DeepClone() }), null, null);

            var backup = InPlaceEditTools.Backup(file, InPlaceEditTools.BackupFolder());
            File.Copy(rebuilt, file, overwrite: true);

            JsonArray? bound = null;
            string? callee = null;
            try
            {
                var report = JsonNode.Parse(bind["stdout"]?.GetValue<string>() ?? "");
                bound = report?["bound"] as JsonArray;
                callee = (string?)report?["callee"];
            }
            catch (JsonException) { }

            // THE VERDICT is the file's own dot list over every node, as in the LabVIEW route
            var (dotsAnswer, _, dotsWhy) = await FileDotsAsync(file, subViName, timeoutSeconds, ct);
            var dots = dotsAnswer is null ? null : JsonNode.Parse(dotsAnswer) as JsonObject;
            var stillCoerced = dots?["calls"] is JsonArray calls
                ? calls.OfType<JsonObject>().SelectMany(c => (c["terminals"] as JsonArray ?? []).OfType<JsonObject>()
                        .Where(t => (bool?)t["coercionDot"] == true && (bool?)t["intoVariant"] != true)
                        .Select(t => $"{(string?)c["subVi"]} / {(string?)t["terminal"]}")).ToList()
                : null;
            // THE VERDICT IS THE BIND'S OWN TERMINALS: a dot elsewhere on the diagram made `ok`
            // false although every constant asked for was bound (acceptance F7, 2026-12-07)
            var atBound = stillCoerced?.Where(e => AtBoundTerminal(e, subViName, terminals)).ToList();
            var ok = bound is { Count: > 0 } && atBound is { Count: 0 };
            return (Json.Document(new JsonObject
            {
                ["ok"] = ok,
                ["viPath"] = file,
                ["subViName"] = subViName,
                ["callee"] = callee,
                ["saved"] = true,
                ["route"] = "file",
                ["bound"] = bound?.DeepClone(),
                ["coercedAfter"] = stillCoerced?.Count,
                ["coercedAtBoundTerminals"] = atBound?.Count,
                ["stillCoerced"] = stillCoerced is null ? null : new JsonArray([.. stillCoerced.Select(s => (JsonNode?)s)]),
                ["dotsNotReadBecause"] = dots is null ? dotsWhy : null,
                ["backupPath"] = backup,
                ["savedAs"] = SaveVersions.Of(file),
                ["note"] = ok
                    ? "Written into the file with no LabVIEW and no project, as LabVIEW's Replace saves it: each " +
                      "constant is a typedef instance linked to its .ctl, and the bound terminals carry no dot " +
                      "(`coercedAtBoundTerminals: 0`, read from the file)" +
                      (stillCoerced is { Count: > 0 } ? $"; {stillCoerced.Count} dot(s) elsewhere on the diagram remain " +
                          "(`stillCoerced`) - not this bind's, so they do not make it fail" : "") +
                      ". The save version is kept. Executability was not read: lvai_exec_state for that."
                    : stillCoerced is null
                        ? "Written, but the file's dot list could not be read (`dotsNotReadBecause`) - conclude " +
                          "nothing; lvai_coercion_dots reads it. backupPath is the file as it was."
                        : "Written, but a bound terminal still carries a dot (`stillCoerced`, " +
                          "`coercedAtBoundTerminals`). backupPath is the file as it was.",
            }), null, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return (Json.Error("writeFailed", e.Message, new { viPath = file }), null, null);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The script's `CANNOT BIND (kind): detail` line as (null, kind, detail).</summary>
    internal static (string? Answer, string? Kind, string? Detail) BindRefusal(string? stderr)
    {
        var line = (stderr ?? "").Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("CANNOT BIND", StringComparison.Ordinal));
        var m = line is null ? null : System.Text.RegularExpressions.Regex.Match(line, @"^CANNOT BIND \((\w+)\): (.*)$");
        return m is { Success: true }
            ? (null, m.Groups[1].Value, m.Groups[2].Value)
            : (null, "scriptFailed", (stderr ?? "").Length > 400 ? stderr![^400..] : stderr);
    }

    internal const string BindRouteDescription = """
        Omit it: the FILE route, written with no LabVIEW and no project (pinned save version kept),
        as LabVIEW's Replace saves it; where it does not fit LabVIEW's route runs and
        `fileRouteSkipped` says why. "file": that route only, refused where it does not fit.
        "labview": LabVIEW's helper only (needs an active project).
        """;

    /// <summary>
    /// How a requested `subViName` maps onto the names a sweep saw. <see cref="Resolved"/> is the
    /// name to hand the helper, or null when the request was refused; <see cref="Ambiguous"/> is
    /// non-empty only for a bare name matching several distinct qualified names.
    /// </summary>
    internal sealed record SubViResolution(
        string Requested, string? Resolved, IReadOnlyList<string> Ambiguous,
        IReadOnlyList<string> OnDiagram);

    /// <summary>
    /// Settle a requested subVI name against the names on the diagram. An exact match wins; else
    /// a bare name maps onto the ONE qualified name it is the tail of (<see cref="MatchesSubVi"/>);
    /// no match, or several distinct ones, is refused - the same rule as a duplicate label
    /// elsewhere: a request that does not say which node is meant is not guessed at.
    /// </summary>
    internal static SubViResolution ResolveSubViName(
        string requested, IReadOnlyList<string> namesOnDiagram)
    {
        var onDiagram = namesOnDiagram.Where(n => n.Length > 0)
            .Distinct(StringComparer.Ordinal).ToList();

        if (onDiagram.Contains(requested, StringComparer.Ordinal))
            return new(requested, requested, [], onDiagram);

        var matches = onDiagram.Where(n => MatchesSubVi(n, requested)).ToList();
        return matches.Count == 1
            ? new(requested, matches[0], [], onDiagram)
            : new(requested, null, matches.Count > 1 ? matches : [], onDiagram);
    }

    /// <summary>
    /// Turn the per-terminal helper runs into this tool's answer. Kept apart from the RPC work so
    /// the verdict logic - which is where the interesting failures live - is unit-testable with no
    /// LabVIEW running.
    /// </summary>
    internal static string Describe(
        IReadOnlyList<string> runnerAnswers, IReadOnlyList<string> wanted, string viPath,
        string subViName, string helperVi, string aixml, bool helperGenerated,
        IReadOnlyList<string>? before, IReadOnlyList<string>? after,
        SubViResolution? resolution = null)
    {
        // Whether the sweep CONFIRMED the subVI is on the diagram. It decides what a 1055 means:
        // with the node confirmed, the helper's only 1055 left is the project hop.
        var onDiagram = resolution?.Resolved is not null;
        var rows = new JsonArray();
        var replaced = 0;
        var failed = 0;
        string? firstHint = null;

        for (var i = 0; i < runnerAnswers.Count; i++)
        {
            var name = i < wanted.Count ? wanted[i] : $"#{i}";
            var values = ValuesOf(runnerAnswers[i]);

            // The helper's own error cluster decides, not the runner's errorCode: that one belongs
            // to the runner and reads 0 whenever the target merely ran.
            var code = Value(values, "code");
            var raised = Value(values, "status") is { } s && s != "0";
            var foundSubVi = Value(values, "subvi found") ?? "";
            var foundTerminal = Value(values, "terminal found") ?? "";
            var constantClass = Value(values, "constant class") ?? "";
            var typedefPath = Value(values, "typedef path") ?? "";

            var row = new JsonObject
            {
                ["terminal"] = name,
                ["subViFound"] = foundSubVi,
                ["terminalFound"] = foundTerminal,
                ["constantClass"] = constantClass,
                ["typedefPath"] = typedefPath,
            };

            if (values is null)
            {
                row["outcome"] = "unreadable";
                row["note"] = "The helper returned nothing this tool could read.";
                failed++;
            }
            else if (raised)
            {
                row["outcome"] = "error";
                row["errorCode"] = int.TryParse(code, out var parsed) ? parsed : 0;
                row["errorSource"] = Value(values, "source") ?? "";
                if (Hint(code, foundSubVi, foundTerminal, constantClass, onDiagram) is { } hint)
                {
                    row["hint"] = hint;
                    firstHint ??= hint;
                }
                failed++;
            }
            else if (typedefPath.Length == 0)
            {
                row["outcome"] = "notATypedef";
                row["note"] =
                    "The terminal carries no typedef, so there was nothing to bind to. A mismatch " +
                    "here is an ordinary type difference this tool cannot repair.";
            }
            else
            {
                row["outcome"] = "replaced";
                replaced++;
            }

            rows.Add(row);
        }

        // THE VERDICT IS THE SWEEP. Per-terminal dot readings used to decide this and were wrong
        // on any diagram calling one subVI twice: the helper sees a single node, so it reported
        // `alreadyClean` for constants it had just replaced. before/after cover every node.
        var stillCoerced = new JsonArray();
        foreach (var t in after ?? []) stillCoerced.Add(t);
        // ...over the bind's OWN terminals: a dot elsewhere made `ok` false although every
        // constant asked for was bound (acceptance F7, 2026-12-07)
        var boundName = resolution?.Resolved ?? subViName;
        var atBound = after?.Count(e => AtBoundTerminal(e, boundName, wanted));

        var result = new JsonObject
        {
            ["ok"] = failed == 0 && atBound == 0,
            ["viPath"] = Path.GetFullPath(viPath),
            ["subViName"] = subViName,
            ["subViNameResolved"] = resolution?.Resolved,
            ["replaced"] = replaced,
            ["failed"] = failed,
            ["coercedBefore"] = before?.Count,
            ["coercedAfter"] = after?.Count,
            ["coercedAtBoundTerminals"] = atBound,
            ["stillCoerced"] = stillCoerced,
            ["terminals"] = rows,
            ["helperViPath"] = helperVi,
            ["helperAixmlPath"] = Path.GetFullPath(aixml),
            ["helperGenerated"] = helperGenerated,
        };

        if (firstHint is { } h) result["hint"] = h;

        var nameNote = resolution is null
            ? "The sweep before the edit could not run, so the name was NOT checked against the " +
              "diagram and went to the helper as given. A class member's VI Name is qualified " +
              "('Channel.lvclass:Write Config.vi'); a bare name then matches no node."
            : resolution.Resolved is { } resolved && resolved != subViName
            ? $"'{subViName}' was resolved to '{resolved}', the one qualified name on the " +
              "diagram it matches, and that is the name the helper used."
            : null;
        if (nameNote is not null) result["subViNameNote"] = nameNote;

        result["note"] = after is null
            ? "The VI was edited but the verifying sweep could not run, so NOTHING here says the " +
              "coercion dots are gone. Check with lvai_coercion_dots before believing this."
            : failed == 0 && atBound == 0
            ? "A sweep over EVERY subVI call node reports no coercion dot left on the bound terminals " +
              "(`coercedAtBoundTerminals: 0`). That sweep is the verdict, not the per-terminal rows: the " +
              "helper matches one node by name and cannot speak for a diagram that calls the same subVI " +
              "twice. The VI was saved in place." +
              (after.Count > 0 ? $" {after.Count} dot(s) elsewhere remain (`stillCoerced`) - not this bind's." : "")
            : "Coercion dots remain on the bound terminals - see stillCoerced, which names every call node. The VI may " +
              "have been saved by the terminals that did succeed, so re-run rather than assuming " +
              "nothing changed.";

        return Json.Document(result);
    }

    /// <summary>
    /// What a failing run most likely means. The three that matter are all preconditions rather
    /// than faults, and each was measured while building this tool.
    /// </summary>
    internal static string? Hint(
        string? code, string subViFound, string terminalFound, string constantClass,
        bool subViOnDiagram = false) =>
        // 1055 IS NOT ONE CAUSE. It is what 'Project:Active Project' answers with no active
        // project, AND what the helper's next Property Node answers when no call node matched the
        // name and it reads Terminals[] off the resulting invalid reference. This hint used to
        // check 1055 first and blamed the project for both - measured on a bare class-member name,
        // whose VI Name is qualified. So the project is blamed only once the node is known to be
        // there: found by the helper, or confirmed by the sweep that ran before it.
        code == "1055" && (subViFound.Length > 0 || subViOnDiagram)
            ? "Error 1055 is 'Project:Active Project' finding no ACTIVE project in the IDE. This " +
              "helper edits the copy the project holds, so open the VI's .lvproj and make it " +
              "active, then try again."
        : code == "1055"
            ? "Error 1055 with no subVI found: either no call node matched `subViName` - the " +
              "helper then reads Terminals[] off an invalid reference, which is this error - or " +
              "no project is ACTIVE in the IDE, which fails the same way one node earlier. " +
              "`subViName` is matched against {LV.SubVI} VI Name, and a class or library " +
              "member's VI Name is QUALIFIED ('Channel.lvclass:Write Config.vi'); " +
              "lvai_coercion_dots lists the names on the diagram without needing a project."
        : subViFound.Length == 0
            ? "The subVI was not found on the diagram. `subViName` is matched against " +
              "{LV.SubVI} VI Name exactly - check the spelling, including the .vi extension, " +
              "against what lvai_describe_vi reports. A subVI whose file cannot be resolved from " +
              "the caller's folder also reads as not found: that is error 1099, and it is what a " +
              "VI generated outside its subVI's directory looks like."
        : terminalFound.Length == 0
            ? "The terminal was not found on that call. Names come from lvai_vi_terminals and " +
              "must match exactly, including any double spaces. Note that Terminals[] is indexed " +
              "by connector pane SLOT, so a name that exists is still found by search, not by " +
              "position - a miss here is a spelling problem, not an ordering one."
        : constantClass.Length == 0
            ? "No constant with that Label was found on the diagram. AIXML's `_name` on a " +
              "Constant becomes its block diagram label, so the constant must have been authored " +
              "as `_name=\"<terminal name>\"`, or its label passed in constantLabels. A constant " +
              "created by hand in the IDE usually has no label at all."
        : null;

    /// <summary>
    /// Every coerced terminal on a VI, as "SubVI.vi / terminal". Empty means clean; null means the
    /// probe could not run and nothing should be concluded.
    ///
    /// FAILS SOFT for the same reason <see cref="PaneTypedefsAsync"/> does: this annotates
    /// pylv_apply's verify step, and a probe that cannot run must not turn a sound retarget into a
    /// reported failure. It needs no active project - with none, the helper opens the VI in its
    /// own instance, which matters because pylv_apply has just closed the project. With one, it
    /// opens the VI in the PROJECT's instance: measured 2026-10-13, a second copy opened in the
    /// helper's own instance read NO subVI calls while the project held the VI, so every sweep
    /// inside lvai_bind_typedef_constants - which needs the project - came back empty.
    /// </summary>
    internal async Task<IReadOnlyList<string>?> CoercedTerminalsAsync(
        string viPath, int timeoutSeconds, CancellationToken ct) =>
        (await SweepAsync(viPath, timeoutSeconds, ct: ct))?.Coerced;

    /// <summary>
    /// What one sweep over a diagram saw: every subVI call node, as (VI Name, index), and every
    /// coerced terminal on them.
    /// </summary>
    internal sealed record DiagramSweep(
        IReadOnlyList<(string Name, int Index)> Nodes, IReadOnlyList<string> Coerced)
    {
        /// <summary>The distinct VI Names on the diagram, in diagram order.</summary>
        public IReadOnlyList<string> SubViNames =>
            Nodes.Select(n => n.Name).Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// The sweep behind <see cref="CoercedTerminalsAsync"/>, exposing the call NODES as well as
    /// the coerced terminals - lvai_bind_typedef_constants resolves its `subViName` against those
    /// names before its repair helper runs. Null means the sweep could not run, with the same
    /// fail-soft contract.
    /// </summary>
    internal async Task<DiagramSweep?> SweepAsync(
        string viPath, int timeoutSeconds, CancellationToken ct)
    {
        try
        {
            if (StatusTools.ScriptsDirectory() is not { } scripts) return null;
            var aixml = Path.Combine(scripts, DotsHelperAixmlFileName);
            if (!File.Exists(aixml)) return null;

            var helperVi = Path.GetFullPath(DefaultDotsHelperViPath());
            if (Path.GetDirectoryName(helperVi) is { Length: > 0 } directory)
                Directory.CreateDirectory(directory);

            if (HelperCache.NeedsRebuild(aixml, helperVi) &&
                await GenerateHelperAsync(aixml, helperVi, timeoutSeconds, ct: ct) is not null)
                return null;

            var runner = new RunTools(connection);
            var full = Path.GetFullPath(viPath);

            async Task<JsonObject?> Run(int nodeIndex)
            {
                JsonObject? values = null;
                for (var attempt = 0; attempt < SweepAttempts; attempt++)
                {
                    values = ValuesOf(await runner.RunViAndReadValuesAsync(
                        helperVi, Inputs(full, nodeIndex),
                        includeRawXml: false, helperViPath: null, helperAixmlPath: null,
                        regenerateHelper: false, timeoutSeconds, ct: ct));
                    if (SweepRunRead(values, nodeIndex)) break;
                }
                return values;
            }

            var first = await Run(EnumerateOnly);
            if (first is null || SweepCoverage(first, EnumerateOnly) is not null) return null;

            var nodes = Nodes(first, subViName: null);

            // pylv_apply only ever calls this after retargeting a subVI call, so a diagram with no
            // calls at all means the enumeration failed rather than that there is nothing to
            // check. Null says "unknown", which the verify step reports as such.
            if (nodes.Count == 0) return null;

            var coerced = new List<string>();
            foreach (var (name, index) in nodes)
            {
                if (await Run(index) is not { } values) continue;
                // a cut read proves nothing about the terminals it missed: unknown, as above
                if (SweepCoverage(values, index) is not null) return null;

                var names = StringArray(values, "terminal names");
                var flags = BoolArray(values, "coercion dots");
                var codes = IntArray(values, "terminal type codes");
                for (var i = 0; i < names.Count; i++)
                    if (names[i].Length > 0 && i < flags.Count && flags[i] && !IntoVariant(codes, i))
                        coerced.Add(Where(name, index, nodes, names[i]));
            }

            return new DiagramSweep(nodes, coerced);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>Name of the pane-typedef probe's AIXML source inside the scripts folder.</summary>
    internal const string PaneHelperAixmlFileName = "lvbd_pane_typedefs.xml";

    /// <summary>
    /// Which of a VI's front panel controls are typedef instances, as control name -> `.ctl` path.
    /// Only typedef-carrying controls appear; a plain control is simply absent.
    ///
    /// FAILS SOFT, and deliberately: this annotates other tools' answers rather than being anyone's
    /// result, so a probe that cannot run must not turn a working placeholder into an error. Null
    /// means "could not determine", which the caller reports as such instead of as "none".
    ///
    /// ON PYLABVIEW IT READS THE FILE (2026-12-05): the reader's export writes `ctl=` on every
    /// Control and Indicator bound to a typedef, from the file's TDCC links (since 2026-11-29), so
    /// no LabVIEW is needed. Measured against this method's VI Server helper on eight VIs (af
    /// branch test, housekeeping fixtures): the same controls with the same paths, except a CLASS
    /// terminal, which the helper reports as `X.lvclass\X.ctl` (its private data) and the file does
    /// not - the placeholder removed those again anyway. The helper route stays for grpc.
    /// Until that day this comment said the export could not name the `.ctl`, which was NI's
    /// export only.
    /// </summary>
    internal async Task<IReadOnlyDictionary<string, string>?> PaneTypedefsAsync(
        string viPath, int timeoutSeconds, CancellationToken ct)
    {
        if (BackendRoute.OnPyLabview) return await PaneTypedefsFromFileAsync(viPath, timeoutSeconds, ct);
        try
        {
            if (StatusTools.ScriptsDirectory() is not { } scripts) return null;
            var aixml = Path.Combine(scripts, PaneHelperAixmlFileName);
            if (!File.Exists(aixml)) return null;

            var helperVi = Path.Combine(
                AixmlBackend.HelperFolder(), "lvbd_pane_typedefs.vi");
            if (Path.GetDirectoryName(helperVi) is { Length: > 0 } directory)
                Directory.CreateDirectory(directory);

            if (!File.Exists(helperVi) &&
                await GenerateHelperAsync(aixml, helperVi, timeoutSeconds, ct: ct) is not null)
                return null;

            var answer = await new RunTools(connection).RunViAndReadValuesAsync(
                helperVi,
                new JsonObject { ["vi path"] = Path.GetFullPath(viPath) }.ToJsonString(),
                includeRawXml: false, helperViPath: null, helperAixmlPath: null,
                regenerateHelper: false, timeoutSeconds, ct: ct);

            var values = ValuesOf(answer);
            if (values is null) return null;

            var names = StringArray(values, "control names");
            var flags = BoolArray(values, "is typedef");
            var paths = StringArray(values, "typedef paths");
            if (names.Count == 0) return null;

            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = 0; i < names.Count; i++)
                if (i < flags.Count && flags[i] && names[i].Length > 0)
                    map[names[i]] = i < paths.Count ? paths[i] : "";
            return map;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>The pylabview route of <see cref="PaneTypedefsAsync"/>: the reader's export, no LabVIEW.</summary>
    private async Task<IReadOnlyDictionary<string, string>?> PaneTypedefsFromFileAsync(
        string viPath, int timeoutSeconds, CancellationToken ct)
    {
        var target = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "panetypedefs",
                                  Guid.NewGuid().ToString("N")[..12] + ".xml");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var answer = await new AixmlTools(connection).ConvertViToAixmlAsync(
                Path.GetFullPath(viPath), target, returnContent: true, maxContentChars: 0,
                timeoutSeconds, backend: AixmlBackend.PyLabview, ct: ct);
            return (JsonNode.Parse(answer) as JsonObject)?["xml"]?.GetValue<string>() is { Length: > 0 } xml
                ? PaneTypedefsFromExport(xml)
                : null;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return null;
        }
        finally
        {
            try { File.Delete(target); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Control name -> `.ctl` path of every top-level Control and Indicator of a reader export that
    /// carries `ctl=`; null when the text is no AIXML.
    /// </summary>
    internal static IReadOnlyDictionary<string, string>? PaneTypedefsFromExport(string aixml)
    {
        XElement root;
        try { root = XElement.Parse(aixml); }
        catch (System.Xml.XmlException) { return null; }
        if (root.Name.LocalName != "VI") return null;
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var el in root.Elements())
            if (el.Name.LocalName is "Control" or "Indicator" &&
                (string?)el.Attribute("_name") is { Length: > 0 } name &&
                (string?)el.Attribute("ctl") is { Length: > 0 } ctl)
                map[name] = ctl.Replace(@"\5C", @"\", StringComparison.OrdinalIgnoreCase);
        return map;
    }

    /// <summary>Name of the coercion check helper's AIXML source inside the scripts folder.</summary>
    internal const string DotsHelperAixmlFileName = "lvbd_coercion_dots.xml";

    [McpServerTool(Name = "lvai_coercion_dots", ReadOnly = true, OpenWorld = true,
                   Title = "Find coercion dots on a VI's subVI calls")]
    [Description("""
        Typedef: report every terminal of every subVI call on a VI's diagram with its Coercion Dot?.
        Read-only. The only check that sees the dots a placeholder swap leaves where the real subVI
        carries a typedef - validation, the swap and a run all pass in that state.
        `repairs` names the fix per source: a diagram CONSTANT -> lvai_bind_typedef_constants, a
        front-panel CONTROL of the caller -> lvai_bind_pane_typedef.
        By default read from the FILE with no LabVIEW (`route: "file"` in the answer; a coerced input
        names its `source` and `repair` there); LabVIEW's sweep where the file is unfit, see `route`.
        No active project needed; with one active, the VI is read in that project's instance.
        One entry per call NODE (`nodeIndex`, `uid` from the file), so a subVI called twice is reported twice. `clean` is
        true only when nodes were actually examined. A dot on a VARIANT input is not a finding:
        reported as `intoVariant`, counted under `coercedIntoVariant`, and does not make `clean`
        false.
        """)]
    public async Task<string> CoercionDotsAsync(
        [Description(@"Absolute path to the .vi to inspect")] string viPath,
        [Description("""
            Only this subVI's calls, by VI Name (bare or class-qualified); a name matching nothing is
            refused with the diagram's names. Omit to sweep every call.
            """)]
        string? subViName = null,
        [Description("Where to keep the generated helper VI (default: a per-user temp directory)")]
        string? helperViPath = null,
        [Description("The helper's AIXML source (default: lvbd_coercion_dots.xml in scriptsDirectory)")]
        string? helperAixmlPath = null,
        [Description("Regenerate the helper VI even when it already exists")]
        bool regenerateHelper = false,
        [Description("Local budget in seconds")] int timeoutSeconds = 300,
        [Description(AixmlBackend.RouteParameterDescription)] string? backend = null,
        [Description(DotsRouteDescription)] string? route = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(backend, "lvai_coercion_dots", async () =>
        {
            if (!File.Exists(viPath))
                throw new FileNotFoundException($"No VI at '{viPath}'.", viPath);

            // THE FILE ROUTE (2026-12-05): the dots LabVIEW saved - and the composer writes as LabVIEW
            // does - read from the file by our reader, no LabVIEW. It steps aside for LabVIEW's
            // sweep where the file may not say what LabVIEW draws now (DotsFileUnfit).
            if (DotsRoute(route, out var badRoute) is not { } askedFile) return badRoute!;
            string? fileRouteSkipped = null;
            if (askedFile || DotsAuto(route))
            {
                var (fileAnswer, skipped, detail) = await FileDotsAsync(viPath, subViName, timeoutSeconds, ct);
                if (fileAnswer is not null) return fileAnswer;
                if (askedFile)
                    return Json.Error("fileRouteRefused", detail ?? skipped ?? "",
                        new { viPath = Path.GetFullPath(viPath), reason = skipped, hint = "route \"labview\" asks LabVIEW" });
                fileRouteSkipped = skipped;
            }

            var aixml = helperAixmlPath ?? DefaultDotsHelperAixmlPath()
                ?? throw new FileNotFoundException(
                    "The helper's AIXML source could not be located: no scripts folder next to " +
                    "the exe (lvai_status reports it as scriptsDirectory). Pass helperAixmlPath " +
                    $"explicitly, pointing at {DotsHelperAixmlFileName}.");
            if (!File.Exists(aixml))
                throw new FileNotFoundException($"No helper AIXML at '{aixml}'.", aixml);

            var helperVi = Path.GetFullPath(helperViPath ?? DefaultDotsHelperViPath());
            if (Path.GetDirectoryName(helperVi) is { Length: > 0 } directory)
                Directory.CreateDirectory(directory);

            var helperGenerated = false;
            if (regenerateHelper || HelperCache.NeedsRebuild(aixml, helperVi))
            {
                if (await GenerateHelperAsync(aixml, helperVi, timeoutSeconds, ct: ct)
                    is { } failure) return failure;
                helperGenerated = true;
            }

            var runner = new RunTools(connection);
            var full = Path.GetFullPath(viPath);

            var retriedRuns = 0;
            async Task<string> RunFor(int nodeIndex)
            {
                var answer = "";
                for (var attempt = 0; attempt < SweepAttempts; attempt++)
                {
                    answer = await runner.RunViAndReadValuesAsync(
                        helperVi, Inputs(full, nodeIndex),
                        includeRawXml: false, helperViPath: null, helperAixmlPath: null,
                        regenerateHelper: false, timeoutSeconds, ct: ct);
                    if (SweepRunRead(ValuesOf(answer), nodeIndex)) break;
                    if (attempt < SweepAttempts - 1) retriedRuns++;
                }
                return answer;
            }

            // `subvis seen` is filled by an indexed output tunnel that runs whatever the node
            // index is, so one run with the enumerate-only index is the cheapest way to learn
            // which objects are calls and where they sit.
            var first = await RunFor(EnumerateOnly);
            if (ValuesOf(first) is not { } firstValues)
                return Json.Error("sweepFailed",
                    "The helper ran but returned nothing this tool could read, so NOTHING can be " +
                    "concluded about this VI - in particular not that it is clean. The runner's " +
                    "answer follows.",
                    new JsonObject { ["run"] = JsonNode.Parse(first) });

            if (SweepCoverage(firstValues, EnumerateOnly) is { } cutEnumeration)
                return Json.Error("sweepIncomplete",
                    $"The helper's enumeration was cut short in every retry - {cutEnumeration} - so NOTHING " +
                    "can be concluded about this VI, in particular not that it is clean.",
                    new JsonObject { ["run"] = JsonNode.Parse(first), ["retriedRuns"] = retriedRuns });

            var matched = Nodes(firstValues, subViName);
            if (subViName is { Length: > 0 } && matched.Count == 0)
                return Json.Error("subViNotOnDiagram",
                    $"No subVI call on this diagram is named '{subViName}'. A class or library " +
                    "member is matched by its bare name as well as its qualified one; the names " +
                    "actually on the diagram are listed below.",
                    new
                    {
                        subViName,
                        subVisOnDiagram = Nodes(firstValues, null).Select(n => n.Name)
                            .Distinct(StringComparer.Ordinal).ToArray(),
                    });

            var answers = new List<(string SubVi, int NodeIndex, string Answer)>();
            foreach (var node in matched)
                answers.Add((node.Name, node.Index, await RunFor(node.Index)));

            var described = DescribeDots(answers, viPath, helperVi, aixml, helperGenerated);
            if (JsonNode.Parse(described) is not JsonObject result) return described;
            result["retriedRuns"] = retriedRuns;
            result["route"] = "labview";
            if (fileRouteSkipped is not null) result["fileRouteSkipped"] = fileRouteSkipped;
            return Json.Document(result);
        }));

    internal const string DotsRouteDescription =
        "Who answers. Omitted (or \"auto\"): the FILE - the dots LabVIEW saved, read with no LabVIEW - " +
        "unless LabVIEW holds the VI with unsaved changes, a callee's pane changed since the VI was " +
        "saved, or the reader fails; then LabVIEW's sweep (`fileRouteSkipped` says why). \"file\": the " +
        "file only, refused in those cases. \"labview\": LabVIEW's sweep of the loaded VI";

    /// <summary>The `route` argument: true for the file only, false otherwise, or a refusal.</summary>
    internal static bool? DotsRoute(string? route, out string? refusal)
    {
        refusal = null;
        switch ((route ?? "").Trim().ToLowerInvariant())
        {
            case "" or "auto" or "labview": return false;
            case "file": return true;
            default:
                refusal = Json.Error("badArguments", $"route is \"auto\", \"file\" or \"labview\", not '{route}'.", new { route });
                return null;
        }
    }

    /// <summary>Whether this `route` is the default that reads the file unless it is unfit.
    /// LABVIEWMCP_COERCION_READ=labview restores LabVIEW's sweep as the default.</summary>
    internal static bool DotsAuto(string? route) =>
        (route ?? "").Trim().ToLowerInvariant() is "" or "auto"
        && Environment.GetEnvironmentVariable("LABVIEWMCP_COERCION_READ") != "labview";

    /// <summary>
    /// The file route: our reader with <c>--coercion-dots</c>, then <see cref="DescribeFileDots"/>.
    /// Answer null with the reason it stepped aside.
    /// </summary>
    private async Task<(string? Answer, string? Skipped, string? Detail)> FileDotsAsync(
        string viPath, string? subViName, int timeoutSeconds, CancellationToken ct)
    {
        var full = Path.GetFullPath(viPath);
        if (AixmlComposer.Locate(out var why) is not { } setup)
            return (null, "readerMissing", why);

        // a VI LabVIEW holds with UNSAVED changes is drawn from memory, not from the file
        var memory = await new StaleInMemoryGuard(connection).ReadingAsync(DiagramLayoutTools.MemoryCheckSeconds, ct);
        if (memory.Held.TryGetValue(full, out var where) && where.Modified)
            return (null, "viModifiedInMemory",
                $"LabVIEW holds '{full}' with UNSAVED changes ({where.Context} instance): its dots are in memory, not in the file.");

        var dir = Directory.CreateTempSubdirectory("dots").FullName;
        try
        {
            var json = Path.Combine(dir, "dots.json");
            var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"),
                [.. AixmlComposer.ContextArgs(LabViewContext.Resolve(full)), full, Path.Combine(dir, "vi.xml"),
                 "--coercion-dots", json], timeoutSeconds, ct);
            if (run.ExitCode != 0 || !File.Exists(json))
                return (null, "readerFailed", (run.StdErr + run.StdOut).Trim() is { Length: > 0 } t ? t[^Math.Min(t.Length, 600)..] : "no output");
            if (JsonNode.Parse(await File.ReadAllTextAsync(json, ct)) is not JsonObject dots)
                return (null, "readerFailed", "the reader's dot list is not JSON");
            if (DotsFileUnfit(dots) is { } unfit)
                return (null, "calleeChanged", unfit);
            var answer = DescribeFileDots(dots, full, subViName);
            if (JsonNode.Parse(answer) is JsonObject a && !memory.Read) { a["memoryCheck"] = "notRead"; answer = Json.Document(a); }
            return (answer, null, null);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>
    /// The typedef repair a coerced file-route terminal needs, or null. A binding repairs only a
    /// source feeding a terminal that IS a typedef (`sinkTypedef`) and is not bound to that typedef
    /// already: an I32 control into a plain DBL input is a real conversion, and the repair named
    /// for it until 2026-12-13 sent an agent at a tool that replaces the control and saves the VI
    /// (issue #232).
    /// </summary>
    internal static string? FileDotRepair(JsonObject source, string? sinkTypedef)
    {
        if (sinkTypedef is not { Length: > 0 }) return null;
        var sinkCtl = sinkTypedef.Split(':')[^1];
        if ((string?)source["ctl"] is { Length: > 0 } bound &&
            string.Equals(Path.GetFileName(bound), sinkCtl, StringComparison.OrdinalIgnoreCase))
            return null;
        return (string?)source["kind"] switch
        {
            "Constant" => "lvai_bind_typedef_constants",
            "Control" => "lvai_bind_pane_typedef",
            _ => null,
        };
    }

    /// <summary>
    /// Why the saved dots may not be what LabVIEW draws now, or null: a callee whose connector pane
    /// changed since the VI was saved (or could not be read) - LabVIEW loads the caller against
    /// the callee as it is, and draws the dots for that.
    /// </summary>
    internal static string? DotsFileUnfit(JsonObject dots)
    {
        var changed = (dots["calls"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Where(c => c["paneCheck"] is JsonObject)
            .Select(c => $"{(string?)c["subVi"]} ({(string?)c["paneCheck"]!["status"]}: {(string?)c["paneCheck"]!["detail"]})")
            .ToList();
        return changed.Count == 0 ? null
            : "The pane of " + string.Join("; ", changed) + " is not the one this VI was saved against, " +
              "so the dots in the file may not be the ones LabVIEW draws now.";
    }

    /// <summary>
    /// The file route's answer, in the fields of <see cref="DescribeDots"/>. Each call is one node
    /// (`uid`), and a coerced input names its `source` and the `repair` that source needs - which
    /// LabVIEW's sweep cannot tell (<see cref="Repairs"/>).
    /// </summary>
    internal static string DescribeFileDots(JsonObject dots, string viPath, string? subViName)
    {
        var all = (dots["calls"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var chosen = subViName is { Length: > 0 }
            ? all.Where(c => MatchesSubVi((string?)c["subVi"] ?? "", subViName)).ToList()
            : all;
        if (subViName is { Length: > 0 } && chosen.Count == 0)
            return Json.Error("subViNotOnDiagram",
                $"No subVI call on this diagram is named '{subViName}'. A class or library member is " +
                "matched by its bare name as well as its qualified one; the names actually on the " +
                "diagram are listed below.",
                new { subViName, subVisOnDiagram = all.Select(c => (string?)c["subVi"]).Distinct().ToArray() });

        var calls = new JsonArray();
        int coerced = 0, intoVariant = 0, checkedTerminals = 0;
        foreach (var c in chosen)
        {
            var terminals = new JsonArray();
            var callCoerced = 0;
            foreach (var t in (c["terminals"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var dot = (bool?)t["coercionDot"] == true;
                var variant = dot && (bool?)t["intoVariant"] == true;
                checkedTerminals++;
                if (variant) intoVariant++;
                else if (dot) { callCoerced++; coerced++; }
                var terminal = new JsonObject
                {
                    ["terminal"] = (string?)t["terminal"],
                    ["paneSlot"] = (int?)t["paneSlot"],
                    ["coercionDot"] = dot,
                };
                if (variant) terminal["intoVariant"] = true;
                if (dot && !variant && (string?)t["sinkTypedef"] is { Length: > 0 } sinkTypedef)
                    terminal["sinkTypedef"] = sinkTypedef;
                if (dot && !variant && t["source"] is JsonObject source)
                {
                    terminal["source"] = source.DeepClone();
                    if (FileDotRepair(source, (string?)t["sinkTypedef"]) is { } repair)
                        terminal["repair"] = repair;
                    else
                        terminal["conversion"] = (string?)t["sinkTypedef"] is { Length: > 0 }
                            ? "The source is already bound to the terminal's typedef, or is no constant or control: " +
                              "binding it repairs nothing."
                            : "A real conversion into a terminal that is no typedef - no typedef binding removes it.";
                }
                terminals.Add(terminal);
            }
            calls.Add(new JsonObject
            {
                ["subVi"] = (string?)c["subVi"],
                ["uid"] = (string?)c["uid"],
                ["coerced"] = callCoerced,
                ["terminals"] = terminals,
            });
        }

        var none = chosen.Count == 0;
        var result = new JsonObject
        {
            ["ok"] = true,
            ["clean"] = !none && coerced == 0,
            ["route"] = "file",
            ["viPath"] = viPath,
            ["subViCalls"] = chosen.Count,
            ["terminalsChecked"] = checkedTerminals,
            ["coerced"] = coerced,
            ["coercedIntoVariant"] = intoVariant,
            ["calls"] = calls,
            ["note"] = none
                ? "This diagram has no subVI call, read from the file - so there is no terminal a dot could be on."
                : coerced == 0
                    ? intoVariant > 0
                        ? $"Nothing to repair. The {intoVariant} dot(s) there are on VARIANT inputs (marked " +
                          "intoVariant) - an ordinary conversion into a Variant, which no typedef binding changes."
                        : "No coercion dot on any subVI call terminal. Nothing to repair."
                    : $"{coerced} terminal(s) are coerced. Each names its `source` (read from the file: what " +
                      "is wired into the terminal). Where the terminal is a typedef (`sinkTypedef`) it names " +
                      "the `repair` that binds the source; any other dot is a real conversion (`conversion`) " +
                      "that no typedef binding removes.",
        };
        if (coerced > 0) result["repairs"] = Repairs();
        return Json.Document(result);
    }

    /// <summary>
    /// How often one sweep run is tried. Measured 2026-10-13 with a project active and the caller
    /// NOT held open in the IDE: eight sweeps in a row read 1, 0, 0, 1, 0, 1, 0, 1 calls - every
    /// failure EMPTY, never wrong, and the same eight with the caller held open read 1 every time.
    /// The VI is loaded and unloaded on each helper run, and a run that catches it mid-way reads
    /// nothing (CLAUDE.md records the same for the first open of a VI). Two failures in a row
    /// occurred, so three tries.
    /// </summary>
    internal const int SweepAttempts = 3;

    /// <summary>
    /// Whether one sweep run read its VI: the enumerate-only run saw at least one call, and a
    /// node run found its subVI. A diagram that genuinely has no calls costs two extra runs.
    /// </summary>
    internal static bool SweepRunRead(JsonObject? values, int nodeIndex) =>
        values is not null && (nodeIndex == EnumerateOnly
            ? Nodes(values, subViName: null).Count > 0
            : (Value(values, "subvi found") ?? "").Length > 0) && SweepCoverage(values, nodeIndex) is null;

    /// <summary>
    /// Why one sweep run read LESS than it found, or null: the helper reports how many calls the
    /// traversal returned (`call count`) and how many pane slots the call has (`terminal count`),
    /// and the loops' outputs must hold that many. A run whose VI reference was closed while its
    /// loops still read answered 7, 6 and 0 of 12 terminals - and `clean` (issue #228). A helper
    /// built before those indicators existed reports neither, and nothing is checked.
    /// </summary>
    internal static string? SweepCoverage(JsonObject? values, int nodeIndex)
    {
        if (values is null) return null;
        static int? Count(JsonObject v, string name) =>
            int.TryParse(Value(v, name), System.Globalization.NumberStyles.Integer,
                         System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;
        var seen = StringArray(values, "subvis seen").Count;
        if (Count(values, "call count") is { } calls && seen < calls)
            return $"the enumeration read {seen} of the {calls} subVI calls LabVIEW listed";
        if (nodeIndex != EnumerateOnly && (Value(values, "subvi found") ?? "").Length > 0 &&
            Count(values, "terminal count") is { } slots && StringArray(values, "terminal names").Count < slots)
            return $"the call's terminals were read for {StringArray(values, "terminal names").Count} of its {slots} pane slots";
        return null;
    }

    /// <summary>
    /// Turn the per-subVI helper runs into this tool's answer. Separated from the RPC work so the
    /// pairing of names to dots - which is where an off-by-one would hide - is unit-testable.
    /// </summary>
    internal static string DescribeDots(
        IReadOnlyList<(string SubVi, int NodeIndex, string Answer)> runs, string viPath,
        string helperVi,
        string aixml, bool helperGenerated)
    {
        var calls = new JsonArray();
        var coerced = 0;
        var intoVariant = 0;
        var checkedTerminals = 0;
        var failed = 0;

        foreach (var (subVi, nodeIndex, answer) in runs)
        {
            var values = ValuesOf(answer);
            var found = Value(values, "subvi found") ?? "";
            var code = Value(values, "code");
            var names = StringArray(values, "terminal names");
            var dots = BoolArray(values, "coercion dots");
            var codes = IntArray(values, "terminal type codes");

            var terminals = new JsonArray();
            var callCoerced = 0;

            // Terminals[] is indexed by connector pane SLOT, so on pattern 4833 it is 16 entries of
            // which most are unassigned and come back nameless. Those are not terminals and must
            // not be reported as clean ones.
            for (var i = 0; i < names.Count; i++)
            {
                if (names[i].Length == 0) continue;
                var dot = i < dots.Count && dots[i];
                var variant = dot && IntoVariant(codes, i);
                checkedTerminals++;
                if (variant) intoVariant++;
                else if (dot) { callCoerced++; coerced++; }
                var terminal = new JsonObject
                {
                    ["terminal"] = names[i],
                    ["paneSlot"] = i,
                    ["coercionDot"] = dot,
                };
                if (variant) terminal["intoVariant"] = true;
                terminals.Add(terminal);
            }

            var call = new JsonObject
            {
                ["subVi"] = subVi,
                ["nodeIndex"] = nodeIndex,
                ["subViFound"] = found,
                ["coerced"] = callCoerced,
                ["terminals"] = terminals,
            };

            if (values is not null && found.Length > 0 && SweepCoverage(values, nodeIndex) is { } cut)
            {
                // a cut read is no negative result: the terminals it did not reach may carry dots
                failed++;
                call["coverage"] = "incomplete";
                call["note"] = $"The sweep read less than the call has - {cut} - in every retry, so this " +
                               "call is NOT shown to be free of dots.";
            }
            else if (values is null || found.Length == 0)
            {
                failed++;
                call["note"] = values is null
                    ? "The helper returned nothing this tool could read."
                    : "The subVI was not found on the diagram. Error 1099 here means its file " +
                      "could not be resolved from the caller's folder, which is what a VI " +
                      "generated outside its subVI's directory looks like.";
                if (int.TryParse(code, out var parsed) && parsed != 0) call["errorCode"] = parsed;
            }

            calls.Add(call);
        }

        // A sweep that examined NOTHING is not a clean sweep, and saying so was a real defect:
        // an empty enumeration reported `clean: true` on a VI with two coerced terminals. Zero
        // calls is only honest as "no subVI calls on this diagram", never as "no dots".
        var examinedNothing = runs.Count == 0;

        var result = new JsonObject
        {
            ["ok"] = failed == 0 && !examinedNothing,
            ["clean"] = failed == 0 && coerced == 0 && !examinedNothing,
            ["viPath"] = Path.GetFullPath(viPath),
            ["subViCalls"] = runs.Count,
            ["terminalsChecked"] = checkedTerminals,
            ["coerced"] = coerced,
            // A dot on a VARIANT terminal is LabVIEW's ordinary To Variant on the wire - every
            // Caraya assert input is one - and there is no typedef to bind. Counted apart so it
            // no longer makes `clean` false; measured 2026-09-25, a test with three assert calls
            // answered clean: false on six such dots and an agent read 55 terminals to see why.
            ["coercedIntoVariant"] = intoVariant,
            ["calls"] = calls,
            ["helperViPath"] = helperVi,
            ["helperAixmlPath"] = Path.GetFullPath(aixml),
            ["helperGenerated"] = helperGenerated,
            ["note"] = examinedNothing
                ? "No subVI call was examined, so this says NOTHING about coercion - it is not a " +
                  "clean bill of health. Either the diagram has no subVI calls at all, or the " +
                  "enumeration failed. lvai_describe_vi will settle which."
                : failed > 0
                    ? "At least one subVI call could not be read - see its note."
                    : coerced == 0
                        ? intoVariant > 0
                            ? $"Nothing to repair. The {intoVariant} dot(s) there are on VARIANT " +
                              "inputs (marked intoVariant) - an ordinary conversion into a " +
                              "Variant, which no typedef binding changes."
                            : "No coercion dot on any subVI call terminal. Nothing to repair."
                        : $"{coerced} terminal(s) are coerced. WHICH REPAIR DEPENDS ON WHAT FEEDS " +
                          "THE TERMINAL - see `repairs`. This note named only the constant one " +
                          "until 2026-09-18, and sent a real build at a tool that could not reach " +
                          "its case.",
        };

        if (coerced > 0) result["repairs"] = Repairs();

        return Json.Document(result);
    }

    /// <summary>
    /// The two repairs a coercion dot can need, and the question that picks between them.
    ///
    /// WHY THIS IS A LIST AND NOT A BRANCH. Telling them apart automatically means reading what is
    /// WIRED to the coerced terminal - <c>{LV.Terminal} Connected Wire</c> and then the wire's
    /// source object. `Connected Wire` exists, and the class it returns is NOT in the VI Server
    /// catalogue this repository ships: there is no <c>{LV.Wire}</c> entry at all. Authoring a
    /// helper against a class the catalogue does not list is the measured signature that preceded
    /// three LabVIEW deaths - <c>OMAutoClasses.cpp(74) DWarn, index: -1, nObj: 0</c>, fired while
    /// LabVIEW PARSES the AIXML. So the discriminator is handed to the reader, who can see the
    /// diagram, rather than guessed at by a helper that might take the session down.
    ///
    /// Naming both is still strictly better than what was here before, which asserted the constant
    /// repair for every dot and was measured wrong on a real build: the coerced source was a
    /// front-panel CONTROL on a generated class method's own pane, and
    /// <c>lvai_bind_typedef_constants</c> finds its target by the CONSTANT's label.
    /// </summary>
    internal static JsonArray Repairs() =>
    [
        new JsonObject
        {
            ["whenTheSourceIs"] = "a diagram CONSTANT wired into the terminal",
            ["tool"] = "lvai_bind_typedef_constants",
            ["note"] = "Derives the .ctl from the terminal itself - you supply no path - and " +
                       "finds each constant by its LABEL, so it must have been authored as " +
                       "_name=\"<terminal>\".",
        },
        new JsonObject
        {
            ["whenTheSourceIs"] = "a FRONT-PANEL CONTROL of the calling VI",
            ["tool"] = "lvai_bind_pane_typedef",
            ["note"] = "A generated VI's own pane control is the bare underlying type, because " +
                       "AIXML has no typedef in its grammar and lvai_add_class_method retypes " +
                       "only the CLASS terminals. Needs the owning .lvclass: Save.Instrument " +
                       "alone does not commit a Replace.",
        },
    ];

    /// <summary>
    /// A 1D array indicator out of the runner's payload. Arrays come back with `value` null and
    /// the whole thing flattened into `xml`, so this reads the elements' Val nodes in order.
    /// </summary>
    internal static IReadOnlyList<string> StringArray(JsonObject? values, string name)
    {
        if (values?[name] is not JsonObject entry ||
            entry["xml"]?.GetValue<string>() is not { } xml) return [];

        try
        {
            return System.Xml.Linq.XDocument.Parse(xml).Root?
                .Elements()
                .Where(e => e.Name.LocalName is not ("Name" or "Dimsize"))
                .Select(e => e.Element("Val")?.Value ?? "")
                .ToList() ?? [];
        }
        catch (System.Xml.XmlException) { return []; }
    }

    /// <summary>The same, read as LabVIEW's 0/1 booleans.</summary>
    internal static IReadOnlyList<bool> BoolArray(JsonObject? values, string name) =>
        StringArray(values, name).Select(v => v == "1").ToList();

    internal static IReadOnlyList<int> IntArray(JsonObject? values, string name) =>
        StringArray(values, name)
            .Select(v => int.TryParse(v, System.Globalization.NumberStyles.Integer,
                                      System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0)
            .ToList();

    /// <summary>LabVIEW's type code for a Variant, the low byte of a type descriptor's word 1.</summary>
    internal const int VariantTypeCode = 0x53;

    /// <summary>
    /// Whether pane slot <paramref name="slot"/> is a VARIANT terminal, from {LV.Terminal}
    /// Type Descriptor[1]. Measured 2026-09-25 on Caraya's Assert Equal Value_Variant.vi: Actual
    /// and Expected read 0x4053, a double 0x400A, an error cluster 0x4050, a class 0x4070. A
    /// helper built before the codes existed returns none, and then nothing counts as a variant.
    /// </summary>
    internal static bool IntoVariant(IReadOnlyList<int> codes, int slot) =>
        slot < codes.Count && (codes[slot] & 0xFF) == VariantTypeCode;

    // ------------------------------------------------------- the CONTROL half of the repair

    /// <summary>Name of the pane-binding helper's AIXML source inside the scripts folder.</summary>
    internal const string PaneBindHelperAixmlFileName = "lvai_bind_pane_typedef.xml";

    /// <summary>
    /// The pane-binding helper for a VI that is NOT a class member: no class open or save, the VI
    /// saved right after the Replace loop. Measured 2026-11-18 on a CLD Boiler's library-member
    /// subVI, project active: both pane terminals bound in the SAVED file, the caller's dots gone.
    /// </summary>
    internal const string PaneBindPlainHelperAixmlFileName = "lvai_bind_pane_typedef_plain.xml";

    /// <summary>Name of the .ctl resave helper's AIXML source inside the scripts folder.</summary>
    internal const string ResaveCtlHelperAixmlFileName = "lvai_resave_ctl.xml";

    /// <summary>
    /// Every `.ctl` named by a <c>&lt;Label&gt;</c> anywhere in an extracted VI - which is how a
    /// bound typedef announces itself, as a <c>&lt;TypeDesc Type="TypeDef"&gt;</c> whose Label
    /// children name the owning library and the file. Measured on a real class member:
    /// <c>&lt;Label Text="Ofen.lvlib" /&gt;</c> then <c>&lt;Label Text="Ofenprofil.ctl" /&gt;</c>.
    ///
    /// THIS IS THE VERDICT, and it is the only one that caught the defect it exists for. A run
    /// that answered `terminals bound: 1` with every error cluster zero left a file carrying ZERO
    /// typedef objects - measured 2026-09-18 on a VI with no owning class. Reading the file is what
    /// separated "LabVIEW did it" from "LabVIEW said yes", the same rule
    /// <c>lvai_add_class_method</c>'s on-disk verify already encodes.
    /// </summary>
    internal static SortedSet<string> TypedefCtlNames(XElement rsrc)
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var label in rsrc.Descendants("Label"))
            if ((string?)label.Attribute("Text") is { Length: > 0 } text &&
                text.EndsWith(".ctl", StringComparison.OrdinalIgnoreCase))
                names.Add(text);
        return names;
    }

    /// <summary>A connector-pane terminal whose type IN THE SAVED FILE is a typedef.</summary>
    /// <param name="Terminal">The terminal's label, from the typedef's inner type.</param>
    /// <param name="Ctl">The `.ctl` file name the typedef names.</param>
    internal sealed record PaneTypedef(string Terminal, string Ctl);

    /// <summary>What a saved VI says about typedefs.</summary>
    /// <param name="CtlNames">Every `.ctl` named anywhere in its type list - <see cref="TypedefCtlNames"/>.</param>
    /// <param name="Pane">The typedefs ON ITS CONNECTOR PANE - <see cref="PaneTypedefs"/>; null when
    /// the pane's type could not be laid out from the file.</param>
    internal sealed record SavedTypedefs(SortedSet<string> CtlNames, IReadOnlyList<PaneTypedef>? Pane);

    /// <summary>
    /// The connector-pane terminals of an extracted VI whose type is a TYPEDEF, read from the
    /// pane's own type: <c>CONP</c> names an index of <c>VCTP</c>'s <c>TopLevel</c> list, that
    /// names a flat type <c>Function</c>, and each terminal of the function names its flat type.
    /// A bound terminal's type is <c>&lt;TypeDesc Type="TypeDef"&gt;</c> whose inner TypeDesc
    /// carries the terminal's label and whose Label children name the owner and the `.ctl` -
    /// measured on Write Drink Type.vi (the housekeeping fixture): CONP 1 -> TopLevel 1 -> flat 9
    /// Function, terminal flat 7 = TypeDef, inner Label "Drink Type", Labels Beverage.lvclass and
    /// Drink Type.ctl.
    ///
    /// WHY NOT <see cref="TypedefCtlNames"/>. A `.ctl` is named in the type list wherever the VI
    /// uses it - a constant, a subVI's pane, a class's private data. Get Cost.vi of the same
    /// fixture names Drink Type.ctl through Beverage.ctl and has no typedef on its pane at all, so
    /// "the .ctl is in the file" said "verified" for a terminal that was never bound - which a field
    /// project measured twice (2026-11, a saved file with no typedef link on the terminal).
    /// Null when the file's pane type cannot be laid out (a raw VCTP, no CONP).
    /// </summary>
    internal static IReadOnlyList<PaneTypedef>? PaneTypedefs(XElement rsrc)
    {
        var vctp = rsrc.Element("VCTP")?.Element("Section");
        var conp = rsrc.Element("CONP")?.Element("Section")?.Element("TypeDesc");
        if (vctp is null || conp is null || (string?)conp.Attribute("TypeID") is not { } topIndex) return null;
        var flat = vctp.Elements("TypeDesc").ToList();
        var top = vctp.Element("TopLevel")?.Elements("TypeDesc")
            .FirstOrDefault(t => (string?)t.Attribute("Index") == topIndex);
        if (!int.TryParse((string?)top?.Attribute("FlatTypeID"), out var functionId) ||
            functionId < 0 || functionId >= flat.Count ||
            (string?)flat[functionId].Attribute("Type") != "Function")
            return null;

        var found = new List<PaneTypedef>();
        foreach (var terminal in flat[functionId].Elements("TypeDesc"))
        {
            if (!int.TryParse((string?)terminal.Attribute("TypeID"), out var id) || id < 0 || id >= flat.Count)
                continue;
            var type = flat[id];
            if ((string?)type.Attribute("Type") != "TypeDef") continue;
            var ctl = type.Elements("Label").Select(l => (string?)l.Attribute("Text"))
                .LastOrDefault(t => t is not null && t.EndsWith(".ctl", StringComparison.OrdinalIgnoreCase));
            if (ctl is null) continue;
            found.Add(new PaneTypedef((string?)type.Element("TypeDesc")?.Attribute("Label") ?? "", ctl));
        }
        return found;
    }

    /// <summary>One requested binding: which pane terminal gets which `.ctl`.</summary>
    internal sealed record PaneBinding(string Terminal, string CtlPath);

    /// <summary>
    /// Parse <c>bindingsJson</c>. Unknown keys are REFUSED by name rather than dropped - the
    /// silence inside a JSON string argument is a defect this repository has already measured
    /// costing two agents a suite that asserted the opposite of what was asked for.
    /// </summary>
    internal static IReadOnlyList<PaneBinding> ParseBindings(string bindingsJson)
    {
        JsonNode? parsed;
        try { parsed = JsonNode.Parse(bindingsJson); }
        catch (JsonException bad)
        {
            throw new ArgumentException(
                $"bindingsJson is not valid JSON: {bad.Message}. It is an ARRAY, e.g. " +
                """[{"terminal":"Profil","ctlPath":"C:\\p\\Ofenprofil.ctl"}]""");
        }

        if (parsed is not JsonArray array || array.Count == 0)
            throw new ArgumentException(
                "bindingsJson must be a non-empty JSON ARRAY, e.g. " +
                """[{"terminal":"Profil","ctlPath":"C:\\p\\Ofenprofil.ctl"}]""");

        var accepted = new[] { "terminal", "ctlPath" };
        var bindings = new List<PaneBinding>(array.Count);
        foreach (var entry in array)
        {
            if (entry is not JsonObject o)
                throw new ArgumentException("Every entry of bindingsJson must be an object.");

            foreach (var key in o.Select(p => p.Key))
                if (!accepted.Contains(key, StringComparer.Ordinal))
                    throw new ArgumentException(
                        $"'{key}' is not a key this tool reads. Accepted: " +
                        $"{string.Join(", ", accepted)}. A key nobody reads is dropped in " +
                        "silence otherwise, which is how a call comes to report success for " +
                        "something it never did.");

            var terminal = o["terminal"]?.GetValue<string>();
            var ctl = o["ctlPath"]?.GetValue<string>();
            if (terminal is not { Length: > 0 } || ctl is not { Length: > 0 })
                throw new ArgumentException(
                    "Every entry needs a non-empty `terminal` and `ctlPath`.");
            if (terminal.Contains('|') || ctl.Contains('|'))
                throw new ArgumentException(
                    $"'{terminal}' / '{ctl}': the helper pairs names with paths on a PIPE, so " +
                    "neither may contain one. A '|' is in Path.GetInvalidFileNameChars() on " +
                    "Windows, so no real path carries one.");
            bindings.Add(new PaneBinding(terminal, ctl));
        }

        return bindings;
    }

    [McpServerTool(Name = "lvai_bind_pane_typedef", Destructive = true, OpenWorld = true,
                   Title = "Bind a .ctl typedef onto a VI's own pane controls")]
    [Description("""
        Typedef: install a .ctl typedef onto named FRONT PANEL controls of an existing VI
        ({LV.Control} Replace) and save it - a class member with its owning class (lvclassPath) in
        one run, any other VI (a library member, a loose subVI) on its own, right after the Replace.
        Use it for a coercion dot whose source is the VI's own pane CONTROL (AIXML has no typedef, so
        a generated subVI's pane is the bare type) - lvai_bind_typedef_constants reaches only
        constants.
        A VI that is no class member is bound IN THE FILE by default, with no LabVIEW and no
        project (`route: "file"`, descriptions kept, save version kept); where that does not fit -
        a VI LabVIEW holds, a class member, a library-owned, array or nested typedef, a styled
        control, a primitive on the control's wire - LabVIEW's route runs and `fileRouteSkipped`
        says why. docs/typedef-constants.md §3d.
        LabVIEW's route needs a project OPEN and ACTIVE (pass projectPath) - Replace is a SILENT
        no-op outside the IDE's instance. Whether it bound is `verified`, never the route.
        THE VERDICT IS `verified`, three conditions: each terminal's type on the SAVED VI's
        connector pane is its .ctl (read with pylabview - a .ctl used elsewhere in the VI does not
        count), every requested terminal is on the panel, and the helper matched as many as asked.
        `terminalsBound` alone is not the verdict. `terminalsNotBoundOnSavedPane` and
        `terminalsNotOnPanel` name what failed; `savedPaneTypedefs` and `terminalNamesSeen` list
        what the file and the panel carry. A first open can read every control name as empty; the
        tool retries once and says so in `retriedAfterEmptyNames`.
        """)]
    public async Task<string> BindPaneTypedefAsync(
        [Description(@"Absolute path to the .vi whose pane controls should be bound")]
        string viPath,
        [Description("""
            JSON array, e.g. [{"terminal":"Profil","ctlPath":"C:\\p\\Ofenprofil.ctl"}]; `terminal`
            is the label as lvai_vi_terminals prints it. Unknown keys are refused.
            """)]
        string bindingsJson,
        [Description("""
            A CLASS MEMBER: absolute path to the .lvclass owning the VI - its Save commits the
            binding on LabVIEW's route. Omit for any other VI.
            """)]
        string? lvclassPath = null,
        [Description("""
            The .lvproj LabVIEW's route opens first. The file route needs none; where it refuses
            (`projectPathNeeded` names why) a VI that is no class member needs this.
            """)]
        string? projectPath = null,
        [Description("Where to keep the generated helper VI")] string? helperViPath = null,
        [Description("The helper's AIXML source; defaults to the scripts folder's copy")]
        string? helperAixmlPath = null,
        [Description("Regenerate the helper VI even when it exists")] bool regenerateHelper = false,
        [Description("Local budget in seconds")] int timeoutSeconds = 300,
        [Description(PaneBindRouteDescription)] string? route = null,
        [Description(AixmlBackend.RouteParameterDescription)] string? backend = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(async () =>
        {
            Task<string> Bind() => BindPaneCoreAsync(viPath, lvclassPath, bindingsJson, projectPath, helperViPath,
                                                     helperAixmlPath, regenerateHelper, timeoutSeconds, route, ct);
            // No second run through NI's service when the saved pane does not show the binding: the
            // fork this came from retried there, behind a probe of the service that this repository
            // removed (#158), and gRPC is being phased out. `verified` false is the answer.
            return await BackendRoute.WithBackendAsync(backend, "lvai_bind_pane_typedef", Bind);
        });

    private async Task<string> BindPaneCoreAsync(
        string viPath, string? lvclassPath, string bindingsJson, string? projectPath, string? helperViPath,
        string? helperAixmlPath, bool regenerateHelper, int timeoutSeconds, string? route, CancellationToken ct)
    {
        if (!File.Exists(viPath)) return Json.Error("badArguments", $"No .vi at '{viPath}'.");
        var plain = string.IsNullOrWhiteSpace(lvclassPath);
        if (!plain && !File.Exists(lvclassPath))
            return Json.Error("badArguments", $"No .lvclass at '{lvclassPath}'.");
        if (InPlaceEditTools.RepresentationRoute(route, out var badRoute) is not { } fileOnly) return badRoute!;

        // ---- 0. THE FILE ROUTE (2026-12-06): holders, TDCC in LIfp, the pane's TypeDefs and the
        // dots written as LabVIEW's Replace saves them, no LabVIEW, no project
        // (docs/typedef-constants.md §3d)
        JsonObject? fileRouteSkipped = null;
        if (!InPlaceEditTools.LabViewOnly(route))
        {
            IReadOnlyList<PaneBinding> asked;
            try { asked = ParseBindings(bindingsJson); }
            catch (ArgumentException bad) { return Json.Error("badArguments", bad.Message); }
            // A CLASS MEMBER TOO (2026-12-06): LabVIEW's bind of an accessor changed the member VI
            // and only the member's cached NI.ClassItem.State in the .lvclass, a copy LabVIEW does
            // not read back; the member bound in the file, the .lvclass untouched, loaded
            // executable with its siblings (docs/typedef-constants.md §3d)
            var (fileAnswer, kind, detail) = await BindPaneInFileAsync(viPath, asked, timeoutSeconds, ct);
            if (fileAnswer is not null) return fileAnswer;
            if (fileOnly)
                return Json.Error("fileRouteRefused",
                    $"The file route does not take this bind ({kind}): {detail}. Nothing was written. Omit " +
                    "route to let LabVIEW do it.", new { viPath, reason = kind });
            fileRouteSkipped = new JsonObject { ["reason"] = kind, ["detail"] = detail };
        }

        // THE PROJECT IS THE PRECONDITION A PLAIN VI CANNOT DO WITHOUT: the 2026-09-18 refusal was
        // measured on a VI in no project (Replace a silent no-op), and the 2026-11-18 bind that
        // worked had the project open and active.
        // THE FILE ROUTE'S REFUSAL IS PART OF THE ANSWER: without it the caller read "needs
        // projectPath" as the tool's whole rule and the file route as broken (acceptance F3,
        // 2026-12-07: Mode Name.vi's control feeds Format Into String, `typePropagates`)
        if (plain && string.IsNullOrWhiteSpace(projectPath))
            return fileRouteSkipped is not null
                ? Json.Error("projectPathNeeded",
                    $"The file route does not take this bind ({(string?)fileRouteSkipped["reason"]}): " +
                    $"{(string?)fileRouteSkipped["detail"]}. LabVIEW's route does, and for a VI that is " +
                    "no class member it needs projectPath - the project that lists the VI, opened and " +
                    "made active here: Replace is a silent no-op outside the IDE's instance. Nothing " +
                    "was written.",
                    new { viPath, fileRouteSkipped = fileRouteSkipped.DeepClone() })
                : Json.Error("badArguments",
                    "A VI that is not a class member needs projectPath on LabVIEW's route - the project " +
                    "that lists it, opened and made active here: Replace is a silent no-op outside the " +
                    "IDE's instance.");
        if (projectPath is { Length: > 0 } && !File.Exists(projectPath))
            return Json.Error("badArguments", $"No .lvproj at projectPath '{projectPath}'.");

        IReadOnlyList<PaneBinding> bindings;
        try { bindings = ParseBindings(bindingsJson); }
        catch (ArgumentException bad) { return Json.Error("badArguments", bad.Message); }

        foreach (var binding in bindings)
            if (!File.Exists(binding.CtlPath))
                return Json.Error("badArguments",
                    $"No .ctl at '{binding.CtlPath}' for terminal '{binding.Terminal}'.");

        var helperName = plain ? PaneBindPlainHelperAixmlFileName : PaneBindHelperAixmlFileName;
        var aixml = helperAixmlPath ?? ScriptPath(helperName)
            ?? throw new FileNotFoundException(
                "The helper's AIXML source could not be located; pass helperAixmlPath " +
                $"explicitly, pointing at {helperName}.");
        if (!File.Exists(aixml))
            throw new FileNotFoundException($"No helper AIXML at '{aixml}'.", aixml);

        var helperVi = Path.GetFullPath(helperViPath ??
            Path.Combine(AixmlBackend.HelperFolder(),
                         Path.ChangeExtension(helperName, ".vi")));
        if (Path.GetDirectoryName(helperVi) is { Length: > 0 } directory)
            Directory.CreateDirectory(directory);

        var steps = new JsonArray();
        var helperGenerated = false;
        if (regenerateHelper || HelperCache.NeedsRebuild(aixml, helperVi))
        {
            if (await GenerateHelperAsync(aixml, helperVi, timeoutSeconds, ct: ct)
                is { } failure) return failure;
            helperGenerated = true;
        }

        if (projectPath is { Length: > 0 })
        {
            var opened = await new ActionTools(connection).OpenFileAsync(
                viPath: null, viName: null, projectPath: Path.GetFullPath(projectPath),
                projectName: Path.GetFileName(projectPath),
                checkActive: true, timeoutSeconds, ct: ct);
            steps.Add(new JsonObject
            {
                ["step"] = "openProject",
                ["answer"] = Parse(opened),
            });
            if ((Parse(opened) as JsonObject)?["projectBecameActive"]?.GetValue<bool>() is false)
                return Json.Error("projectDidNotBecomeActive",
                    "The project did not become active, and {LV.Control} Replace is a SILENT " +
                    "no-op outside the IDE's own application instance - it would report " +
                    "terminals retyped and change nothing.",
                    new JsonObject { ["steps"] = steps });
        }

        var inputValues = new JsonObject
        {
            ["vi path"] = Path.GetFullPath(viPath),
            ["terminal names"] = string.Join("|", bindings.Select(b => b.Terminal)),
            ["ctl paths"] =
                string.Join("|", bindings.Select(b => Path.GetFullPath(b.CtlPath))),
        };
        if (!plain) inputValues["class path"] = Path.GetFullPath(lvclassPath!);
        var inputs = inputValues.ToJsonString();

        var runner = new RunTools(connection);
        var answer = await runner.RunViAndReadValuesAsync(
            helperVi, inputs, includeRawXml: false, helperViPath: null,
            helperAixmlPath: null, regenerateHelper: false, timeoutSeconds, ct: ct);
        steps.Add(new JsonObject { ["step"] = "bind", ["answer"] = Parse(answer) });

        // A FIRST OPEN READS EVERY CONTROL NAME AS EMPTY, measured twice on one fixture. One
        // retry costs a second and turns a silent no-bind into a bind; more than one would be
        // guessing, so a second empty reading is reported rather than hammered at.
        var retried = false;
        if (StringArray(ValuesOf(answer), "terminal names seen").All(n => n.Length == 0))
        {
            retried = true;
            answer = await runner.RunViAndReadValuesAsync(
                helperVi, inputs, includeRawXml: false, helperViPath: null,
                helperAixmlPath: null, regenerateHelper: false, timeoutSeconds, ct: ct);
            steps.Add(new JsonObject { ["step"] = "bindRetry", ["answer"] = Parse(answer) });
        }

        var described = DescribePaneBind(answer, bindings, viPath, lvclassPath, helperVi, aixml,
                                         helperGenerated, retried, steps,
                                         await SavedTypedefsAsync(viPath, timeoutSeconds, ct));
        if (JsonNode.Parse(described) is not JsonObject result) return described;
        result["route"] = "labview";
        result["fileRouteSkipped"] = fileRouteSkipped;
        return Json.Document(result);
    }

    internal const string PaneBindRouteDescription = """
        Omit it: the FILE route, a class member's included (its .lvclass is not touched), written
        with no LabVIEW and no project (pinned save version kept), as LabVIEW's Replace saves it -
        descriptions kept; where
        it does not fit LabVIEW's route runs and `fileRouteSkipped` says why. "file": that route
        only, refused where it does not fit. "labview": LabVIEW's helper only.
        """;

    /// <summary>
    /// THE FILE ROUTE of the pane bind: `pylv-bind-typedef.py` in pane mode turns each panel
    /// control into a typedef holder as LabVIEW's {LV.Control} Replace saves it - holder, TDCC in
    /// LIfp, FPEx grown, the connector pane's type at the terminal's slot, the dots on its wire -
    /// then compiled code is stripped and the VI rebuilt over itself, a backup kept. The verdict
    /// is the saved pane's own typedefs (<see cref="SavedTypedefsAsync"/>), as on LabVIEW's route.
    /// Unlike LabVIEW's Replace the controls keep their descriptions (LabVIEW's dropped all three
    /// on PaneSub, 2026-12-06).
    /// </summary>
    private async Task<(string? Answer, string? Kind, string? Detail)> BindPaneInFileAsync(
        string viPath, IReadOnlyList<PaneBinding> bindings, int timeoutSeconds, CancellationToken ct)
    {
        var file = Path.GetFullPath(viPath);
        if (Path.GetExtension(file).ToLowerInvariant() is not (".vi" or ".vit"))
            return (null, "fileKind", $"the file route edits .vi and .vit files, not {Path.GetExtension(file)}");
        if (bindings.FirstOrDefault(b => !File.Exists(b.CtlPath)) is { } gone)
            return (Json.Error("badArguments", $"No .ctl at '{gone.CtlPath}' for terminal '{gone.Terminal}'."), null, null);
        if (PyLabview.Locate() is not { } bundle) return (null, "notProvisioned", PyLabview.NotProvisionedMessage());
        if (StatusTools.ScriptsDirectory() is not { } scripts) return (null, "noScriptsDirectory", "the scripts folder is missing");
        var memory = await new StaleInMemoryGuard(connection).ReadingAsync(Math.Min(timeoutSeconds, 60), ct);
        if (memory.Held.TryGetValue(file, out var where))
            return (null, "viInMemory", $"LabVIEW holds the VI in memory ({where.Context} instance" +
                                        (where.Modified ? ", with UNSAVED changes" : "") + ")");

        var work = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "bind-pane", Guid.NewGuid().ToString("N")[..12]);
        try
        {
            var py = new PyLabviewTools(connection);
            var extract = JsonNode.Parse(await py.ExtractAsync(file, work, annotate: false, timeoutSeconds, ct));
            var mainXml = extract?["mainXml"]?.GetValue<string>();
            if (mainXml is null || !File.Exists(mainXml)) return (null, "extractFailed", "pylabview could not read the VI");
            var pairs = new JsonArray();
            foreach (var b in bindings)
                pairs.Add(new JsonObject { ["terminal"] = b.Terminal, ["ctlPath"] = Path.GetFullPath(b.CtlPath) });
            var spec = Path.Combine(work, "spec.json");
            await File.WriteAllTextAsync(spec, new JsonObject
            {
                ["viPath"] = file, ["mode"] = "pane", ["pairs"] = pairs,
            }.ToJsonString(), ct);
            var bind = await BulkTools.RunScriptAsync(bundle, scripts, "pylv-bind-typedef.py",
                [mainXml, spec], "bindPane", timeoutSeconds, ct);
            if (bind["exitCode"]?.GetValue<int>() is not 0)
                return BindRefusal(bind["stderr"]?.GetValue<string>());
            var strip = await BulkTools.RunScriptAsync(bundle, scripts, "pylv-strip-compiled.py",
                [work, Path.GetFileNameWithoutExtension(mainXml)], "stripCompiled", timeoutSeconds, ct);
            if (strip["exitCode"]?.GetValue<int>() is not 0)
                return (Json.Error("writeFailed", "Stripping compiled code failed; nothing was written.",
                                   new { viPath = file, step = strip.DeepClone() }), null, null);
            var rebuilt = Path.Combine(work, "rebuilt" + Path.GetExtension(file));
            var rebuild = JsonNode.Parse(await py.RebuildAsync(mainXml, rebuilt, timeoutSeconds, ct));
            if (rebuild?["ok"]?.GetValue<bool>() != true || !File.Exists(rebuilt))
                return (Json.Error("writeFailed", "The rebuild failed; the file is untouched.",
                                   new { viPath = file, rebuild = rebuild?.DeepClone() }), null, null);

            var backup = InPlaceEditTools.Backup(file, InPlaceEditTools.BackupFolder());
            File.Copy(rebuilt, file, overwrite: true);

            JsonArray? bound = null;
            try { bound = JsonNode.Parse(bind["stdout"]?.GetValue<string>() ?? "")?["bound"] as JsonArray; }
            catch (JsonException) { }

            // THE VERDICT: each terminal's type on the SAVED pane is its .ctl, read from the file
            var onDisk = await SavedTypedefsAsync(file, timeoutSeconds, ct);
            var notOnPane = bindings.Where(b => onDisk?.Pane?.Any(p => p.Terminal == b.Terminal &&
                    string.Equals(p.Ctl, Path.GetFileName(b.CtlPath), StringComparison.OrdinalIgnoreCase)) != true)
                .Select(b => b.Terminal).ToList();
            var verified = onDisk?.Pane is null ? (bool?)null : notOnPane.Count == 0;
            return (Json.Document(new JsonObject
            {
                ["ok"] = verified is true,
                ["verified"] = verified,
                ["viPath"] = file,
                ["saved"] = true,
                ["route"] = "file",
                ["terminalsAsked"] = bindings.Count,
                ["terminalsBound"] = bound?.Count ?? 0,
                ["bound"] = bound?.DeepClone(),
                ["terminalsNotBoundOnSavedPane"] = new JsonArray([.. notOnPane.Select(t => (JsonNode?)t)]),
                ["savedPaneTypedefs"] = onDisk?.Pane is { } pane
                    ? new JsonArray([.. pane.Select(p => (JsonNode)new JsonObject { ["terminal"] = p.Terminal, ["ctl"] = p.Ctl })])
                    : null,
                ["backupPath"] = backup,
                ["savedAs"] = SaveVersions.Of(file),
                ["note"] = verified switch
                {
                    true => "Written into the file with no LabVIEW and no project, as LabVIEW's Replace saves it: " +
                            "each terminal's type on the saved connector pane is its typedef (read from the file), " +
                            "the controls keep their descriptions, and the dots on their wires follow " +
                            "(`bound[].dots`). The save version is kept. Callers relink when LabVIEW loads them - " +
                            "lvai_coercion_dots on a caller shows what the binding changed there. Executability " +
                            "was not read: lvai_exec_state.",
                    false => "Written, but the saved pane does not carry every typedef asked " +
                             "(`terminalsNotBoundOnSavedPane`). backupPath is the file as it was.",
                    null => "Written, but the saved pane could not be read - conclude nothing. backupPath is the " +
                            "file as it was.",
                },
            }), null, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return (Json.Error("writeFailed", e.Message, new { viPath = file }), null, null);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// The pane-bind verdict, kept apart from the RPC work so the part that decides `ok` is
    /// unit-testable with no LabVIEW and no pylabview.
    /// </summary>
    internal static string DescribePaneBind(
        string runnerAnswer, IReadOnlyList<PaneBinding> bindings, string viPath, string? lvclassPath,
        string helperVi, string aixml, bool helperGenerated, bool retried, JsonArray steps,
        SavedTypedefs? onDisk)
    {
        var values = ValuesOf(runnerAnswer);
        var bound = int.TryParse(Value(values, "terminals bound"), out var parsed) ? parsed : 0;
        var namesSeen = StringArray(values, "terminal names seen");

        var rows = new JsonArray();
        var missing = new JsonArray();
        var notOnPanel = new JsonArray();
        var notOnPane = new JsonArray();
        foreach (var binding in bindings)
        {
            var wanted = Path.GetFileName(binding.CtlPath);
            var present = onDisk?.CtlNames.Contains(wanted);
            // THE TERMINAL'S OWN TYPE on the saved pane, not "the .ctl is somewhere in the file".
            var onPane = onDisk?.Pane?.Any(p => p.Terminal == binding.Terminal &&
                                                string.Equals(p.Ctl, wanted, StringComparison.OrdinalIgnoreCase));
            var onPanel = namesSeen.Contains(binding.Terminal);
            rows.Add(new JsonObject
            {
                ["terminal"] = binding.Terminal,
                ["ctl"] = wanted,
                ["terminalOnPanel"] = onPanel,
                ["typedefInSavedFile"] = present,
                ["boundOnSavedPane"] = onPane,
            });
            if (present is false) missing.Add(wanted);
            if (onPane is false) notOnPane.Add(binding.Terminal);
            if (!onPanel) notOnPanel.Add(binding.Terminal);
        }

        // THREE CONDITIONS, AND THE FILE ALONE IS NOT ENOUGH - measured on acceptance, 2026-09-18.
        //
        // The file check answers "is this .ctl in the VI?", which a bind that already happened
        // satisfies just as well as one that just did. Asked to bind a terminal named `Gibtsnicht`
        // onto a VI whose `Profil` was ALREADY bound to the same .ctl, this answered `ok: true`,
        // `verified: true`, `terminalsBound: 0`, `terminalOnPanel: false` - a green verdict for a
        // terminal that does not exist. Both disqualifying facts were in the answer and neither
        // gated it, which is exactly the shape `nodesSwapped` had when it reported the REQUEST
        // rather than the outcome.
        //
        // So the helper's count is not the verdict AND is not ignorable either: it is one of three.
        // Every requested terminal must be on the panel, the helper must have matched as many as
        // were asked for, and every terminal must carry its .ctl ON THE SAVED PANE. Until
        // 2026-11-14 the last was "the .ctl is in the saved file", which any constant, subVI pane
        // or class data using the .ctl satisfies too - a field project saw "verified" twice for a
        // terminal with no typedef link (PaneTypedefs). A file whose pane cannot be laid out
        // answers null rather than true.
        var allOnPanel = notOnPanel.Count == 0;
        var boundAsManyAsAsked = bound >= bindings.Count;
        static bool ReplaceRefusedBrokenSource(JsonObject? values) =>
            values?["replace errors"]?["xml"]?.GetValue<string>() is { } xml &&
            xml.Contains("<Val>1154</Val>", StringComparison.Ordinal);
        var verified = onDisk?.Pane is null
            ? (bool?)null
            : notOnPane.Count == 0 && allOnPanel && boundAsManyAsAsked;

        return Json.Document(new JsonObject
        {
            ["ok"] = verified is true,
            ["verified"] = verified,
            ["viPath"] = Path.GetFullPath(viPath),
            ["lvclassPath"] = string.IsNullOrWhiteSpace(lvclassPath) ? null : Path.GetFullPath(lvclassPath),
            ["terminalsAsked"] = bindings.Count,
            ["terminalsBound"] = bound,
            ["retriedAfterEmptyNames"] = retried,
            ["terminalNamesSeen"] = new JsonArray([.. namesSeen.Select(n => JsonValue.Create(n))]),
            ["bindings"] = rows,
            ["typedefsMissingFromSavedFile"] = missing,
            ["terminalsNotBoundOnSavedPane"] = notOnPane,
            ["savedPaneTypedefs"] = onDisk?.Pane is { } pane
                ? new JsonArray([.. pane.Select(p => (JsonNode)new JsonObject
                    { ["terminal"] = p.Terminal, ["ctl"] = p.Ctl })])
                : null,
            ["terminalsNotOnPanel"] = notOnPanel,
            ["helperViPath"] = helperVi,
            ["helperAixmlPath"] = Path.GetFullPath(aixml),
            ["helperGenerated"] = helperGenerated,
            ["steps"] = steps,
            ["note"] = verified switch
            {
                true => "Every requested terminal's type on the connector pane of the SAVED VI is " +
                        "its typedef - read from the file with pylabview, not from the session. " +
                        "Check the caller with lvai_coercion_dots, which is what the repair is for.",
                // 1154 FROM Replace IS THE .ctl, NOT THE PROJECT: measured 2026-11-18, a typedef that
                // names a class as its owner, used outside it, loads broken and Replace answered
                // 1154 on every stage - while this note said "check that a project is active".
                false when ReplaceRefusedBrokenSource(values) =>
                    "Replace answered Error 1154: LabVIEW refused the .ctl itself. It is most often a " +
                    "typedef that is BROKEN where it is used - one that names a class or library as its " +
                    "owner, used outside it, or one with a missing dependency. Check it with " +
                    "lvai_exec_state (state 0 is broken) and bind a .ctl that loads clean.",
                false when notOnPanel.Count > 0 =>
                    "A requested terminal is NOT on this VI's panel - read terminalsNotOnPanel " +
                    "against terminalNamesSeen, which is what the panel really has, including any " +
                    "double spaces. Nothing was bound for it.",
                false when notOnPane.Count > 0 && missing.Count == notOnPane.Count =>
                    "At least one .ctl is NOT in the saved file, so the bind did not land whatever " +
                    "the helper reported. Check that a project is open and ACTIVE - Replace is a " +
                    "silent no-op outside the IDE's own application instance.",
                false when notOnPane.Count > 0 =>
                    "At least one terminal is NOT bound on the saved pane (terminalsNotBoundOnSavedPane; " +
                    "savedPaneTypedefs lists what the pane does carry). Where its .ctl is still in the " +
                    "file (typedefInSavedFile), something else in the VI uses it - a constant, a " +
                    "subVI's pane, class data - and that is no evidence for the terminal. Check that " +
                    "a project is open and ACTIVE - Replace is a silent no-op outside the IDE's own " +
                    "application instance - and that the first bind after a project open landed.",
                false =>
                    "The helper matched fewer terminals than were asked for - read terminalsBound " +
                    "against terminalsAsked, and the per-stage errors under steps.",
                null => "The saved file's connector pane could not be read back, so NOTHING is " +
                        "concluded here - in particular not that the bind landed. The helper's own " +
                        "answer is under steps.",
            },
        });
    }

    [McpServerTool(Name = "lvai_resave_ctl", Destructive = true, OpenWorld = true,
                   Title = "Make LabVIEW write a flag-patched .ctl in its own shape")]
    [Description("""
        Typedef: open a flag-patched .ctl in the IDE's instance and save it in place
        (Save.Instrument, path unwired), so LabVIEW writes it in its own shape. Needed when
        lvai_describe_ctl reports `needsLabviewSave` (`wrappedType: "Function"`): such a .ctl still
        carries a connector pane, and NI's accessor wizard (lvai_create_accessors) answers Error 1061
        on its field. A NEW typedef is better made with lvai_create_typedef, which needs no resave.
        It converts only a .ctl that was generated with the project CLOSED.
        PRECONDITION: a project OPEN and ACTIVE (pass projectPath; a project this call opens it
        closes again - `projectLeftOpen`).
        THE VERDICT IS `wrappedTypeAfter`, re-read from the saved file: it must be `TypeDef`;
        `errorCode 0` alone proves nothing. A no-op on a .ctl LabVIEW already wrote.
        """)]
    public async Task<string> ResaveCtlAsync(
        [Description(@"Absolute path to the .ctl to rewrite in place")] string ctlPath,
        [Description("""
            The .lvproj to open first. Without an active project the helper answers Error 1055.
            Omit only when you have opened one yourself.
            """)]
        string? projectPath = null,
        [Description("Where to keep the generated helper VI")] string? helperViPath = null,
        [Description("The helper's AIXML source; defaults to the scripts folder's copy")]
        string? helperAixmlPath = null,
        [Description("Regenerate the helper VI even when it exists")] bool regenerateHelper = false,
        [Description("Local budget in seconds")] int timeoutSeconds = 300,
        [Description(AixmlBackend.RouteParameterDescription)] string? backend = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(backend, "lvai_resave_ctl", async () =>
        {
            if (!File.Exists(ctlPath)) return Json.Error("badArguments", $"No file at '{ctlPath}'.");
            if (Path.GetExtension(ctlPath) is not ".ctl")
                return Json.Error("badArguments",
                    $"'{ctlPath}' is not a .ctl. This rewrites a CONTROL in place; a VI is saved " +
                    "by whatever wrote it.");
            if (projectPath is { Length: > 0 } && !File.Exists(projectPath))
                return Json.Error("badArguments", $"No .lvproj at projectPath '{projectPath}'.");

            var aixml = helperAixmlPath ?? ScriptPath(ResaveCtlHelperAixmlFileName)
                ?? throw new FileNotFoundException(
                    "The helper's AIXML source could not be located; pass helperAixmlPath " +
                    $"explicitly, pointing at {ResaveCtlHelperAixmlFileName}.");
            if (!File.Exists(aixml))
                throw new FileNotFoundException($"No helper AIXML at '{aixml}'.", aixml);

            var helperVi = Path.GetFullPath(helperViPath ??
                Path.Combine(AixmlBackend.HelperFolder(), "lvai_resave_ctl.vi"));
            if (Path.GetDirectoryName(helperVi) is { Length: > 0 } directory)
                Directory.CreateDirectory(directory);

            var steps = new JsonArray();
            var helperGenerated = false;
            if (regenerateHelper || HelperCache.NeedsRebuild(aixml, helperVi))
            {
                if (await GenerateHelperAsync(aixml, helperVi, timeoutSeconds, ct: ct)
                    is { } failure) return failure;
                helperGenerated = true;
            }

            // A project this call opened is closed again at the end, as lvai_create_typedef does;
            // one that was already active stays as the caller left it. Measured 2026-11-20: the
            // project used to stay open and active, and the answer did not say so.
            var openedHere = false;
            if (projectPath is { Length: > 0 })
            {
                var (active, openStep) = await TypedefCreateTools.EnsureProjectActiveAsync(
                    connection, Path.GetFullPath(projectPath), timeoutSeconds, ct);
                openedHere = active && openStep["alreadyActive"] is null;
                steps.Add(openStep);
            }

            var before = await DescribeCtlOnDiskAsync(ctlPath, timeoutSeconds, ct);
            var bytesBefore = new FileInfo(ctlPath).Length;

            var answer = await new RunTools(connection).RunViAndReadValuesAsync(
                helperVi,
                new JsonObject { ["ctl path"] = Path.GetFullPath(ctlPath) }.ToJsonString(),
                includeRawXml: false, helperViPath: null, helperAixmlPath: null,
                regenerateHelper: false, timeoutSeconds, ct: ct);
            var resaveAnswer = Parse(answer);
            steps.Add(new JsonObject { ["step"] = "resave", ["answer"] = resaveAnswer });
            // The helper's own error out decides as much as the file does: a file that already
            // read TypeDef passes the file test even when the helper reached nothing (measured
            // 2026-11-20 - Error 1055 with no project active, file untouched, ok was true).
            var helperError = CarayaRunTools.ErrorOut(resaveAnswer?["values"] as JsonObject);
            var helperFailed = helperError?["status"]?.GetValue<bool>() == true ||
                               helperError?["code"]?.GetValue<int?>() is { } errorCode and not 0;

            if (openedHere)
                steps.Add(new JsonObject
                {
                    ["step"] = "closeProject",
                    ["answer"] = Parse(await new CloseTools(connection).CloseActiveProjectAsync(
                        projectPath: Path.GetFullPath(projectPath!), timeoutSeconds: timeoutSeconds,
                        ct: ct)),
                });

            var after = await DescribeCtlOnDiskAsync(ctlPath, timeoutSeconds, ct);
            var wrappedAfter = after?["wrappedType"]?.GetValue<string>();

            return Json.Document(new JsonObject
            {
                ["ok"] = wrappedAfter == "TypeDef" && !helperFailed,
                ["projectLeftOpen"] = projectPath is { Length: > 0 } ? !openedHere : null,
                ["helperErrorOut"] = helperError?.DeepClone(),
                ["ctlPath"] = Path.GetFullPath(ctlPath),
                ["wrappedTypeBefore"] = before?["wrappedType"]?.GetValue<string>(),
                ["wrappedTypeAfter"] = wrappedAfter,
                ["needsLabviewSaveBefore"] = before?["needsLabviewSave"]?.GetValue<bool>(),
                ["needsLabviewSaveAfter"] = after?["needsLabviewSave"]?.GetValue<bool>(),
                ["bytesBefore"] = bytesBefore,
                ["bytesAfter"] = File.Exists(ctlPath) ? new FileInfo(ctlPath).Length : 0,
                ["helperViPath"] = helperVi,
                ["helperAixmlPath"] = Path.GetFullPath(aixml),
                ["helperGenerated"] = helperGenerated,
                ["steps"] = steps,
                ["note"] = helperFailed
                    ? $"The helper failed (error out code {helperError?["code"]}) and the file was " +
                      "not rewritten by it" +
                      (helperError?["code"]?.GetValue<int?>() == 1055
                          ? " - Error 1055: no project was open and active, so the helper reached " +
                            "nothing. Pass projectPath."
                          : ".")
                    : wrappedAfter == "TypeDef"
                    ? "The saved file now reads wrappedType 'TypeDef' - LabVIEW has written it in " +
                      "its own shape and NI's accessor wizard will take it. Read from the file " +
                      "with pylabview, not from the session."
                    : "The file does NOT read wrappedType 'TypeDef' afterwards. If a project was " +
                      "not open and active the helper reached nothing; Error 1055 in the resave " +
                      "step says so.",
            });
        }));

    /// <summary>
    /// <c>lvai_describe_ctl</c>'s verdict for one file, as a JsonObject - no LabVIEW, no RPC.
    /// Null when the file could not be read, so a caller cannot mistake a failed read for a
    /// finding.
    /// </summary>
    private static async Task<JsonObject?> DescribeCtlOnDiskAsync(
        string ctlPath, int timeoutSeconds, CancellationToken ct)
    {
        var outDirectory = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "ctl",
            Path.GetRandomFileName());
        try
        {
            var (mainXml, failure) =
                await CtlTools.ExtractAsync(ctlPath, outDirectory, timeoutSeconds, ct);
            if (failure is not null || mainXml is null) return null;
            return CtlTools.Describe(XDocument.Load(mainXml).Root!, ctlPath);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return null;
        }
        finally
        {
            try { Directory.Delete(outDirectory, recursive: true); } catch { /* best effort */ }
        }
    }

    /// <summary>The typedefs a saved VI names - all of them, and those on its pane - or null when it cannot be read.</summary>
    internal static async Task<SavedTypedefs?> SavedTypedefsAsync(
        string viPath, int timeoutSeconds, CancellationToken ct)
    {
        var outDirectory = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "panebind",
            Path.GetRandomFileName());
        try
        {
            var (mainXml, failure) =
                await CtlTools.ExtractAsync(viPath, outDirectory, timeoutSeconds, ct);
            if (failure is not null || mainXml is null) return null;
            var rsrc = XDocument.Load(mainXml).Root!;
            return new SavedTypedefs(TypedefCtlNames(rsrc), PaneTypedefs(rsrc));
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return null;
        }
        finally
        {
            try { Directory.Delete(outDirectory, recursive: true); } catch { /* best effort */ }
        }
    }

    /// <summary>A file inside the scripts folder beside the exe, or null when there is none.</summary>
    private static string? ScriptPath(string fileName) =>
        StatusTools.ScriptsDirectory() is { } scripts ? Path.Combine(scripts, fileName) : null;

    /// <summary>A runner answer as JSON, or the raw string when it will not parse.</summary>
    private static JsonNode? Parse(string answer)
    {
        try { return JsonNode.Parse(answer); }
        catch (JsonException) { return JsonValue.Create(answer); }
    }

    private static string? DefaultDotsHelperAixmlPath() =>
        StatusTools.ScriptsDirectory() is { } scripts
            ? Path.Combine(scripts, DotsHelperAixmlFileName)
            : null;

    private static string DefaultDotsHelperViPath() =>
        Path.Combine(AixmlBackend.HelperFolder(), "lvbd_coercion_dots.vi");

    /// <summary>
    /// The helper's inputs. `subvi name` is OMITTED rather than passed empty, because the runner
    /// rejects an empty value outright - names and values are paired by position and an empty one
    /// would shift every later input onto the wrong control. An omitted control keeps its own
    /// default, which is the empty string, so "match nothing and just enumerate" is expressed by
    /// leaving it out. Passing "" instead cost a false `clean: true` on a VI with two coerced
    /// terminals: the run failed, the enumeration came back empty, and an empty sweep read as a
    /// clean one.
    /// </summary>
    /// <summary>
    /// The node index that addresses no call at all. The helper still fills `subvis seen` on such
    /// a run, so this is how the diagram is enumerated before anything is inspected.
    /// </summary>
    internal const int EnumerateOnly = -1;

    /// <summary>
    /// How a coerced terminal is named for a human. The node index is only shown when the diagram
    /// calls that subVI more than once - which is exactly the case the old name-only addressing
    /// got wrong, and exactly the case where "CalculateSomething.vi / PlantColor" on its own would
    /// leave the reader unable to tell which call to look at.
    /// </summary>
    private static string Where(string name, int index,
                                IReadOnlyList<(string Name, int Index)> nodes, string terminal) =>
        nodes.Count(n => string.Equals(n.Name, name, StringComparison.Ordinal)) > 1
            ? $"{name} [node {index}] / {terminal}"
            : $"{name} / {terminal}";

    private static string Inputs(string viPath, int nodeIndex) =>
        new JsonObject
        {
            ["vi path"] = viPath,
            // Always a non-empty string: the runner rejects an empty value outright, and passing
            // "" once cost a false `clean: true` on a VI with two coerced terminals. -1 is the
            // enumerate-only index - it addresses no node while still filling `subvis seen`.
            ["node index"] = nodeIndex.ToString(),
        }.ToJsonString();

    /// <summary>
    /// The diagram's subVI call NODES, as (VI name, index into All Objects[]).
    ///
    /// ADDRESSED BY INDEX, NOT BY NAME, and that is the whole point of this helper. A diagram may
    /// call one subVI several times: measured on a caller with four coerced terminals across two
    /// nodes, matching on VI Name collapsed them to one and reported two - and it could equally
    /// report `clean` while a second node still wore dots. The index is resolved in the same
    /// session it is used in and never persisted, so the instability that rules index addressing
    /// out elsewhere does not apply.
    /// </summary>
    private static IReadOnlyList<(string Name, int Index)> Nodes(JsonObject values,
                                                                 string? subViName) =>
        StringArray(values, "subvis seen")
            .Select((name, index) => (Name: name, Index: index))
            .Where(n => n.Name.Length > 0)
            .Where(n => subViName is null || MatchesSubVi(n.Name, subViName))
            .ToList();

    /// <summary>
    /// Whether a node's VI Name is the subVI asked for: the exact name, or - for a bare name - the
    /// same VI inside a class or library, whose VI Name is QUALIFIED.
    ///
    /// WHY. `{LV.SubVI} VI Name` of a class member reads `Channel.lvclass:Write Config.vi`, so a
    /// call with `subViName: "Write Config.vi"` matched nothing and answered `subViCalls: 0`,
    /// `ok: false` - measured 2026-09-25 on the third TypedefAfterGDevCon build, where the agent had
    /// to find the qualified spelling by itself. A qualified request still matches only itself.
    /// </summary>
    /// <summary>
    /// Whether a sweep entry ("Name / terminal", or "Name [node 2] / terminal") is a dot on one of
    /// the terminals a bind of <paramref name="subVi"/> asked for.
    /// </summary>
    internal static bool AtBoundTerminal(string entry, string subVi, IReadOnlyList<string> terminals)
    {
        var at = entry.LastIndexOf(" / ", StringComparison.Ordinal);
        if (at < 0) return false;
        var name = entry[..at];
        var node = name.IndexOf(" [node ", StringComparison.Ordinal);
        if (node >= 0) name = name[..node];
        return MatchesSubVi(name, subVi) && terminals.Contains(entry[(at + 3)..], StringComparer.Ordinal);
    }

    internal static bool MatchesSubVi(string nodeName, string requested) =>
        string.Equals(nodeName, requested, StringComparison.Ordinal)
        || (!requested.Contains(':') &&
            nodeName.EndsWith(":" + requested, StringComparison.Ordinal));

    /// <summary>The runner's `values` map, or null when the payload is not readable.</summary>
    private static JsonObject? ValuesOf(string runnerAnswer)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(runnerAnswer); }
        catch (JsonException) { return null; }

        if (root is not JsonObject payload ||
            (payload.TryGetPropertyValue("ok", out var ok) && ok?.GetValue<bool>() == false))
            return null;

        return payload["values"] as JsonObject;
    }

    /// <summary>One indicator's plain value out of the runner's `values` map, or null.</summary>
    private static string? Value(JsonObject? values, string name) =>
        values?[name] is JsonObject entry ? entry["value"]?.GetValue<string>() : null;

    /// <summary>
    /// Comma-separated list to trimmed entries. Empty entries are dropped rather than passed on as
    /// blank names, which the helper would match against every unassigned pane slot.
    /// </summary>
    internal static string[] Split(string value) =>
        value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// Validate then generate the helper VI. Returns null on success, or a ready-made error
    /// payload. Mirrors <see cref="CloseTools"/>, including the Error 1051 advice: a failed
    /// generation leaves the name occupied for the rest of the LabVIEW session.
    /// </summary>
    private async Task<string?> GenerateHelperAsync(
        string aixml, string helperVi, int timeoutSeconds, CancellationToken ct)
    {
        // ON PYLABVIEW the helper is COMPOSED, into the path the caller chose - which
        // AixmlBackend.HelperFolder() already puts in helpers-pylabview on that route
        if (BackendRoute.OnPyLabview)
            return await BackendRoute.ConvertAsync(connection, aixml, helperVi, timeoutSeconds, ct)
                is { } refused
                ? Json.Error("helperNotComposable", refused, new { aiXmlPath = Path.GetFullPath(aixml) })
                : null;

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
                    1051 => "Error 1051 means a LabVIEW file of that NAME is already in memory - " +
                            "and it is the destination FILENAME that is occupied, not the AIXML's " +
                            "_name attribute: changing _name alone was measured to leave the same " +
                            "error. Pass a different helperViPath, or restart LabVIEW.",
                    7 => "Error 7 is LabVIEW refusing to save into " +
                         $"'{Path.GetDirectoryName(helperVi)}'. That has been measured under " +
                         "%LOCALAPPDATA%; pass helperViPath somewhere under %TEMP% instead.",
                    _ => null,
                },
            });
    }

    private static string? DefaultHelperAixmlPath() =>
        StatusTools.ScriptsDirectory() is { } scripts
            ? Path.Combine(scripts, HelperAixmlFileName)
            : null;

    /// <summary>
    /// Under TEMP for the reason IconTools measured: Save:Instrument fails with Error 7 under
    /// %LOCALAPPDATA% with the directory present and writable, while %TEMP% accepts it.
    /// </summary>
    private static string DefaultHelperViPath() =>
        Path.Combine(AixmlBackend.HelperFolder(), "lvbd_bind_constant.vi");
}
