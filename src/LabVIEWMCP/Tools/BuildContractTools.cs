using System.ComponentModel;
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// <c>lvai_check_build_contract</c> - the gate around the BUILD CONTRACT (<see cref="BuildContract"/>,
/// `docs/build-contract.md`): before the first agent, the contract is checked without LabVIEW and
/// turned into build waves and Call skeletons; after each wave, the built VIs are read back and
/// compared with it, so a deviation is caught before any caller is built against it.
/// </summary>
[McpServerToolType]
internal sealed class BuildContractTools
{
    [McpServerTool(Name = "lvai_check_build_contract", ReadOnly = true,
                   Title = "Check a build contract, or the VIs built against it")]
    [Description("""
        Build: check the BUILD CONTRACT of a multi-VI application - one JSON file naming every VI
        with its path, owner, builder agent, connector pane (terminal names, types, conIdx,
        connection) and what it calls. The orchestrator writes it BEFORE spawning any agent and
        hands each agent the file; agents implement against it instead of settling interfaces
        themselves. Format and workflow: docs/build-contract.md.
        mode=plan (no LabVIEW): refuses unknown keys, then checks the house rules for every VI the
        build creates (error in required + error out, error cluster type, no required output,
        every terminal on a slot of its pattern, error corners), duplicate and clashing file
        names, calls that resolve to no or several VIs (a bare `Deposit.vi` beside
        `Account Manager.lvlib:Deposit.vi`), installation namesakes, two builders in one folder,
        and cycles. Answers the build WAVES (what can be built in parallel, in order) and, for the
        names in `callSkeletonsFor`, a ready `<Call>` per VI so a caller needs no lvai_vi_terminals.
        A BUILDER asks with `forBuilder` and gets only ITS part - its VIs' entries, the types they
        name, a `<Call>` per callee and its waves - instead of reading the whole contract file -
        and the `messages` (sender, handler, WHEN it is sent, what its DATA carries) its VIs send or
        handle, so both sides read one entry. A TEST agent, named with its VIs in the contract's
        `testAgents`, gets the VIs it tests (`tests`), and mode=callees waits for them.
        mode=verify (after a wave): exports each built VI named in `vis` (default: all that exist)
        and compares its pane with the contract - missing or extra terminals, type (white space
        in a field label counts), conIdx, connection, direction, and a terminal's `class` by file
        name. `ok` is false on any difference or on a named VI not yet built; a label twice on one
        pane is that VI's difference, and a qualified name two entries share is refused - name it
        by its path.
        mode=callees (during a parallel build, no LabVIEW): `ready` once every VI that
        `forBuilder`'s VIs call, directly or through other contract VIs, is REAL - no stub, not
        broken, not being generated, pane as promised. Overrides of a method they call, and the method an override calls as its
        parent's, count too (`reachedAs`). Waits up to 40 s by itself, else `notReady` names what is missing; call
        again. The main-VI builder asks it after its scaffold and grafts on `ready`.
        """)]
    public async Task<string> CheckBuildContractAsync(
        [Description("Absolute path to the contract JSON (build-contract.json)")] string contractPath,
        [Description("plan (default): check the contract, no LabVIEW. verify: compare built VIs with it. " +
                     "callees: wait until what forBuilder's VIs call is real")]
        string mode = "plan",
        [Description("verify only: the VIs to compare, one per line, as contract paths or names " +
                     "(a test agent's `writes` too: existence only). Empty: every contract VI that exists on disk")]
        string? vis = null,
        [Description("plan only: VI names or paths, one per line, whose Call skeleton to return")]
        string? callSkeletonsFor = null,
        [Description("Local budget in seconds per exported VI (verify); callees: the wait, at most 40")] int timeoutSeconds = 180,
        [Description("plan: a `builder` name of the contract. The answer is that builder's slice " +
                     "(`slice`), which replaces reading build-contract.json. callees: the builder that waits")]
        string? forBuilder = null,
        CancellationToken ct = default)
    {
        if (!File.Exists(contractPath))
            return Json.Error("fileNotFound", $"No contract at '{contractPath}'.", new { contractPath });

        BuildContract.Document doc;
        var contractText = await File.ReadAllTextAsync(contractPath, ct);
        try { doc = BuildContract.Parse(contractText, contractPath); }
        catch (ArgumentException e) { return Json.Error("badContract", e.Message, new { contractPath }); }

        return mode switch
        {
            "plan" => Plan(doc, contractPath, callSkeletonsFor, forBuilder, contractText,
                           await ReadUndescribedAsync(doc, callSkeletonsFor, forBuilder, timeoutSeconds, ct)),
            "verify" => await VerifyAsync(doc, contractPath, vis, timeoutSeconds, ct),
            "callees" => await CalleesAsync(doc, contractPath, forBuilder, timeoutSeconds, ct),
            _ => Json.Error("badArguments", $"mode \"{mode}\" is not plan, verify or callees.", new { mode }),
        };
    }

    // ------------------------------------------------------------------ plan

    /// <summary>
    /// How the agents are spawned, said where the orchestrator reads it. Both notes said "spawn every
    /// builder at once" until 2026-12-21, and ATM runs 16 and 24 did so in ONE message: no agent read
    /// another's prompt cache (0 of 7, against 4 of 7), about 0.35 M more cache write
    /// (docs/build-contract.md §5a).
    /// </summary>
    internal const string SpawnRule =
        "spawn the builders and test agents without waiting for any, but ONE AGENT PER MESSAGE, one of each " +
        "agent type first: a later agent of the same type then reads its prompt prefix from the cache. mode=plan " +
        "answers them in that order under `spawn`, each with its whole prompt - write no prompt files: what an " +
        "agent needs beyond the contract goes into the contract (`notes`, `builders`) and reaches it as `slice.brief`.";

    /// <summary>
    /// The panes of the VIs a skeleton is asked for whose entry names NO terminals - an accessor, listed as
    /// `existing` - read from their files. Until 2026-12-25 their skeleton was a call with no terminal at all.
    /// </summary>
    private static async Task<IReadOnlyDictionary<int, ViTerminals.Result>> ReadUndescribedAsync(
        BuildContract.Document doc, string? callSkeletonsFor, string? forBuilder, int timeoutSeconds, CancellationToken ct)
    {
        var builder = forBuilder?.Trim() ?? "";
        var byQualified = BuildContract.QualifiedIndex(doc);
        var wanted = Lines(callSkeletonsFor)
            .Concat(doc.Vis.Where(v => builder.Length > 0 && string.Equals(v.Builder, builder, StringComparison.OrdinalIgnoreCase))
                           .SelectMany(v => v.Calls))
            .Select(n => BuildContract.Resolve(doc, byQualified, n)).Where(h => h is { Count: 1 }).Select(h => h![0])
            .Concat(builder.Length > 0 ? BuildContract.SubjectsOf(doc, builder) : [])
            .Where(v => Undescribed(v) && File.Exists(v.FullPath)).DistinctBy(v => v.Index).ToList();
        var read = new System.Collections.Concurrent.ConcurrentDictionary<int, ViTerminals.Result>();
        await Parallel.ForEachAsync(wanted, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (vi, token) =>
        {
            try
            {
                if ((await InspectTools.ReadTerminalsAsync(vi.FullPath, false, timeoutSeconds, token)).Parsed is { } parsed)
                    read[vi.Index] = parsed with { ViName = vi.BuildName };
            }
            catch (Exception e) when (e is IOException or TimeoutException or InvalidOperationException) { }
        });
        return read;
    }

    private static bool Undescribed(BuildContract.Vi vi) => vi.Kind != BuildContract.KindNew && !vi.Terminals.Any();

    /// <summary>A VI's `call` skeleton: from the contract, else from its file, else why there is none.</summary>
    internal static JsonNode Skeleton(BuildContract.Vi vi, IReadOnlyDictionary<int, ViTerminals.Result>? read) =>
        !Undescribed(vi) ? ViTerminals.SkeletonJson(ToResult(vi))
        : read is not null && read.TryGetValue(vi.Index, out var pane) ? ViTerminals.SkeletonJson(pane)
        : JsonValue.Create($"the contract names no terminals for it and its file could not be read ({vi.FullPath}): " +
                           "ask again once it exists")!;

    /// <summary>The class file of a contract member and the classes above it, read from the files once per instance.</summary>
    internal static Func<BuildContract.Vi, (string? File, IReadOnlyList<string> Above)> ClassesOf()
    {
        var classes = new Dictionary<int, (string? File, IReadOnlyList<string> Above)>();
        return vi =>
        {
            if (classes.TryGetValue(vi.Index, out var known)) return known;
            var file = ClassMemberListing.FindClass(vi.FullPath, vi.Owner!.Split(':')[^1]);
            return classes[vi.Index] = (file, file is null ? [] : ClassLineage.Above(file));
        };
    }

    internal static string Plan(BuildContract.Document doc, string contractPath, string? callSkeletonsFor,
                                string? forBuilder = null, string? contractText = null,
                                IReadOnlyDictionary<int, ViTerminals.Result>? panes = null)
    {
        var station = StationPaneDefault.ForNewViHere();
        var result = BuildContract.Plan(doc, station.Pattern, InstallationNamesake);

        var answer = new JsonObject
        {
            ["ok"] = result.Errors.Count == 0,
            ["mode"] = "plan",
            ["contractPath"] = contractPath,
            ["root"] = doc.Root,
            ["vis"] = doc.Vis.Count,
            ["stationPanePattern"] = station.Pattern,
            ["stationPaneSource"] = station.Note,
            ["errors"] = new JsonArray([.. result.Errors.Select(f => (JsonNode)f.ToJson())]),
            ["warnings"] = new JsonArray([.. result.Warnings.Select(f => (JsonNode)f.ToJson())]),
            ["waves"] = new JsonArray([.. result.Waves.Select((wave, i) => (JsonNode)new JsonObject
            {
                ["wave"] = i,
                ["vis"] = new JsonArray([.. wave.Select(v => (JsonNode)JsonValue.Create(
                    v.Builder is null ? v.Path : $"{v.Path} [{v.Builder}]")!)]),
            })]),
        };

        if (!string.IsNullOrWhiteSpace(callSkeletonsFor))
        {
            var byQualified = BuildContract.QualifiedIndex(doc);
            var skeletons = new JsonObject();
            foreach (var name in Lines(callSkeletonsFor))
            {
                var hit = BuildContract.Resolve(doc, byQualified, name);
                skeletons[name] = hit is { Count: 1 }
                    ? Skeleton(hit[0], panes)
                    : hit is null ? "not a VI of this contract" : BuildContract.AmbiguityHint(name);
            }
            answer["callSkeletons"] = skeletons;
        }

        if (!string.IsNullOrWhiteSpace(forBuilder))
        {
            if (BuildContractSlice.For(doc, contractText ?? "", forBuilder.Trim(), result.Waves, panes) is not { } slice)
                return NoSuchBuilder(doc, contractPath, forBuilder.Trim());
            // the whole application's waves and other builders' warnings are what the slice spares
            answer.Remove("waves");
            var mine = slice.Names;
            var all = result.Warnings.Count;
            // `ownerCreatedLater` is on the builder's own entries already
            var kept = result.Warnings.Where(f => f.Rule != "ownerCreatedLater" && (f.Vi is null || mine.Contains(f.Vi))).ToList();
            answer["warnings"] = new JsonArray([.. kept.Select(f => (JsonNode)f.ToJson())]);
            if (kept.Count < all) answer["warningsAboutOtherVis"] = all - kept.Count;
            answer["slice"] = slice.Json;
            answer["note"] = "`slice.brief` is your task. " + (slice.Json["tests"] is null ? "" :
                                  "`slice.tests` holds the VIs you TEST, as the contract promises them; " +
                                  "mode=callees with your name waits until they are real. " +
                                  (slice.Json["testedUse"] is null ? "" : "`slice.testedUse` says what the VIs they call are for. ")) +
                             "`slice` is your whole part of the contract - build from it and do not read the " +
                             "contract file. `callSkeletons` holds, for every VI yours call, a ready <Call> " +
                             "(`call`, no `outputs` - the server writes them) and its `outputTerminals`, " +
                             "read as `<uid>.<name>`. When " +
                             "done, run mode=verify with your VIs.";
            return Json.Document(answer);
        }

        if (result.Errors.Count == 0) answer["spawn"] = BuildContractSlice.Spawns(doc, contractPath);
        answer["note"] = result.Errors.Count == 0
            ? "NOW, IN ONE MESSAGE: lvai_generate_contract_stubs (typedefs, classes and stubs) AND the first agent of `spawn` - " +
              "an agent reads for a minute before it needs a stub. Then " +
              SpawnRule + " The waves order only what " +
              "was not stubbed (`skipped`) and when a caller may be RUN: after its callees are real. " +
              "Each builder runs mode=verify on its own VIs."
            : "Fix the errors in the contract before any agent builds against it.";
        return Json.Document(answer);
    }

    private static string NoSuchBuilder(BuildContract.Document doc, string contractPath, string builder) =>
        Json.Error("noSuchBuilder", $"No VI of this contract has the builder \"{builder}\", and it names no such " +
            "test agent. An agent that only writes tests is named with the VIs it tests: \"testAgents\": " +
            $"[{{\"builder\": \"{builder}\", \"tests\": [\"<VI as a call names it>\"]}}].",
            new { contractPath, builders = doc.BuilderNames });

    /// <summary>
    /// The contract entry as the terminal list an export would give, so the one Call-skeleton
    /// writer serves both. Only pane terminals - a contract has no others.
    /// </summary>
    internal static ViTerminals.Result ToResult(BuildContract.Vi vi) =>
        new(vi.BuildName,
            [.. vi.Inputs.Select(t => new ViTerminals.Terminal(t.Name, t.Type, t.ConIdx ?? 0, t.Connection))],
            [.. vi.Outputs.Select(t => new ViTerminals.Terminal(t.Name, t.Type, t.ConIdx ?? 0, t.Connection))],
            [], null);

    /// <summary>
    /// Where an installation VI of this bare name lives, from the palette index (cached on disk),
    /// or null. A VI only inside an `.llb` container off every palette is not seen.
    /// </summary>
    private static string? InstallationNamesake(string fileName)
    {
        try
        {
            return PaletteIndex.Build().Vis
                .FirstOrDefault(v => string.Equals(v.Name, fileName, StringComparison.OrdinalIgnoreCase))
                ?.PaletteFile;
        }
        catch (Exception)
        {
            return null; // no installation here - the check is advisory
        }
    }

    // ------------------------------------------------------------------ stubs

    [McpServerTool(Name = "lvai_generate_contract_stubs", Destructive = false, OpenWorld = false,
                   Title = "Write a stub VI for every called VI of a build contract")]
    [Description("""
        Build: create the contract's `typedefs` (inner ones first) and `classes` (a parent first), listed in
        the project, then write a STUB for every VI another contract VI calls or a `testAgents` entry
        tests - the
        contract's pane (names, types, conIdx, connection, pattern; a terminal's `ctl` typedef
        BOUND, `typedefsNotBound` names the rest), `error in` wired to
        `error out`, no logic - so EVERY builder can start at once: a caller is composed against
        its callees' stubs, and each builder's lvai_generate_vi replaces its own stub at the same
        path. The caller's link holds (measured, docs/build-contract.md §9), so the waves collapse.
        A caller's BEHAVIOUR - a run, a test - is checked only once its callees are real.
        Composed in the file, NO LabVIEW; the contract must pass mode=plan first. Never overwrites
        a file (`exists`). A CLASS MEMBER (owner `X.lvclass` or `L.lvlib:X.lvclass`) is stubbed
        as that class's member and listed in it (`classMembership`); a member of an EXISTING
        library joins it in the files (`libraryMembership`). A class not in `classes` must exist first;
        no project may hold one open. A class-object terminal carries its owner's class or
        the terminal's `class`. Not stubbed, and built in waves as before: a deeper nesting, kind
        other than `new`, a VI nobody calls (`skipped` says which). Run it once, in the
        message that spawns the first agent.
        """)]
    public async Task<string> GenerateContractStubsAsync(
        [Description("Absolute path to the contract JSON (build-contract.json)")] string contractPath,
        [Description("The VIs to stub, one per line, as contract paths or names. Empty: every called VI")]
        string? vis = null,
        [Description("Local budget in seconds per stub")] int timeoutSeconds = 120,
        CancellationToken ct = default)
    {
        if (!File.Exists(contractPath))
            return Json.Error("fileNotFound", $"No contract at '{contractPath}'.", new { contractPath });

        BuildContract.Document doc;
        try { doc = BuildContract.Parse(await File.ReadAllTextAsync(contractPath, ct), contractPath); }
        catch (ArgumentException e) { return Json.Error("badContract", e.Message, new { contractPath }); }

        var station = StationPaneDefault.ForNewViHere();
        var plan = BuildContract.Plan(doc, station.Pattern, InstallationNamesake);
        if (plan.Errors.Count > 0)
            return Json.Error("contractHasErrors",
                $"The contract has {plan.Errors.Count} error(s); no stub is written against a contract that " +
                "fails mode=plan. Run lvai_check_build_contract mode=plan and fix them.",
                new { contractPath, errors = plan.Errors.Select(f => f.ToJson().ToJsonString()).ToArray() });

        var byQualified = BuildContract.QualifiedIndex(doc);
        var called = new HashSet<int>();
        foreach (var caller in doc.Vis)
            foreach (var call in caller.Calls)
                if (BuildContract.Resolve(doc, byQualified, call) is { Count: 1 } hit)
                    called.Add(hit[0].Index);
        // a VI a test agent tests is waited for as a callee is: its tests are generated against the stub
        foreach (var agent in doc.TestAgents)
            called.UnionWith(BuildContract.SubjectsOf(doc, agent.Builder).Select(v => v.Index));

        var named = Lines(vis).ToList();
        List<BuildContract.Vi> selected;
        if (named.Count == 0)
            selected = [.. doc.Vis];
        else
        {
            selected = [];
            foreach (var name in named)
            {
                var hit = BuildContract.Resolve(doc, byQualified, name);
                if (hit is not { Count: 1 })
                    return Json.Error("badArguments",
                        $"'{name}' in vis is {(hit is null ? "not a VI of this contract" : BuildContract.AmbiguityHint(name))}.",
                        new { name });
                selected.Add(hit[0]);
            }
        }

        AixmlComposer.Setup? setup = null;
        var stubbed = new JsonArray();
        var skipped = new JsonArray();
        var failed = new JsonArray();
        var folder = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "contract-stubs");
        var gate = new object();

        void Add(JsonArray list, JsonObject entry) { lock (gate) list.Add((JsonNode)entry); }

        if (selected.Any(v => BuildContract.StubRefusal(v) is null && !File.Exists(v.FullPath))
            && (setup = AixmlComposer.Locate(out var missing)) is null)
            return Json.Error("backendNotAvailable",
                $"The pylabview composer is not available, so no stub was written: {missing}");

        var (typedefs, typedefsFailed) = await CreateTypedefsAsync(doc, timeoutSeconds, ct);
        if (typedefsFailed)
            return Json.Document(new JsonObject
            {
                ["ok"] = false,
                ["failedAtStep"] = "typedefs",
                ["contractPath"] = contractPath,
                ["typedefs"] = typedefs,
                ["note"] = "A typedef was not created, so no stub was written: a stub with an unbound copy of its type " +
                           "would stay (a file is never overwritten). Fix the type in the contract and call again - " +
                           "what exists is kept.",
            });

        // THE CLASSES AFTER THE TYPEDEFS (a field may be one) AND BEFORE THE STUBS (a member is listed in its class)
        var (classes, classesFailed) = await CreateClassesAsync(doc, timeoutSeconds, ct);
        if (classesFailed)
            return Json.Document(new JsonObject
            {
                ["ok"] = false,
                ["failedAtStep"] = "classes",
                ["contractPath"] = contractPath,
                ["typedefs"] = typedefs,
                ["classes"] = classes,
                ["note"] = "A class was not created, so no stub was written. Fix its entry in the contract and call again - what exists is kept.",
            });

        async Task StubAsync(BuildContract.Vi vi)
        {
            string? reason = BuildContract.StubRefusal(vi);
            if (reason is null && named.Count == 0 && !called.Contains(vi.Index))
                reason = "no VI of the contract calls it and no test agent tests it, so nobody waits for it";
            if (reason is null && File.Exists(vi.FullPath))
            {
                // A STUB OF AN EARLIER RUN whose class never listed it (issue #214: the class file
                // was read-only then). Skipping it as `exists` told its callers to proceed while the
                // stub read "library does not claim to own this VI" - so the retry LISTS it now, as
                // the first run would have. Only a recognised stub: a real VI is never touched.
                if (vi.IsClassMember && BuildContract.IsStubFile(vi.FullPath)
                    && ClassMemberListing.Ensure(vi.FullPath, write: false) is { Action: "notListed" })
                {
                    var relisted = ClassMemberListing.Ensure(vi.FullPath);
                    if (relisted is { Action: "listed" or "alreadyListed" })
                        Add(stubbed, new JsonObject
                        {
                            ["vi"] = vi.Path,
                            ["path"] = vi.FullPath,
                            ["builder"] = vi.Builder,
                            ["stubOfEarlierRun"] = true,
                            ["classMembership"] = relisted.Fact(),
                        });
                    else
                        Add(failed, new JsonObject
                        {
                            ["vi"] = vi.Path,
                            ["errorKind"] = "classMembership",
                            ["message"] = $"A stub of an earlier run is at this path and its class does not list it; " +
                                          $"listing it failed ({relisted?.Action}): {relisted?.Note} Make the class " +
                                          "file writable, close any project holding it, and run again.",
                            ["classMembership"] = relisted?.Fact(),
                        });
                    return;
                }
                reason = "exists: a file at this path is never overwritten - it may be the real VI";
            }
            if (reason is not null)
            {
                Add(skipped, new JsonObject { ["vi"] = vi.Path, ["reason"] = reason });
                return;
            }

            var pattern = BuildContract.EffectivePattern(vi, doc, station.Pattern, out _);
            Directory.CreateDirectory(folder);
            Directory.CreateDirectory(Path.GetDirectoryName(vi.FullPath)!);
            var aixml = Path.Combine(folder, $"{Guid.NewGuid():N}.xml");
            await File.WriteAllTextAsync(aixml, BuildContract.StubAixml(vi), ct);

            AixmlComposer.Result result;
            var previousPane = AixmlComposer.DefaultPane.Value;
            try
            {
                AixmlComposer.DefaultPane.Value = pattern;
                result = await AixmlComposer.ComposeAsync(setup!, aixml, vi.FullPath, [], timeoutSeconds, ct);
            }
            finally
            {
                AixmlComposer.DefaultPane.Value = previousPane;
            }

            // a CLASS MEMBER's stub is composed as the member; the class must list it, or the VI
            // reads "library does not claim to own this VI" (ClassMemberListing, measured 2026-11-29)
            var listing = result.Written && vi.IsClassMember ? ClassMemberListing.Ensure(vi.FullPath) : null;
            if (listing is not null && listing.Action is not ("listed" or "alreadyListed"))
            {
                Add(failed, new JsonObject
                {
                    ["vi"] = vi.Path,
                    ["errorKind"] = "classMembership",
                    ["message"] = $"The stub was written but its class does not list it ({listing.Action}): {listing.Note}",
                    ["classMembership"] = listing.Fact(),
                });
                return;
            }

            // a member of an EXISTING LIBRARY joins it through lvai_add_to_library's file route (no
            // LabVIEW: library item and LIBN as LabVIEW's add writes them). No caller exists yet.
            JsonObject? joined = null;
            if (result.Written && vi.IsLibraryMember && BuildContract.OwnerLibraryFile(vi) is { } library)
            {
                var (added, why, detail) = await OwnerMembershipFileRoute.AddAsync(
                    new OwnerMembershipFileRoute.Request(library, [vi.FullPath], Folder: null, PrivateScope: false,
                        Callers: [], ProjectPath: doc.Project is { Length: > 0 } p
                            ? Path.GetFullPath(Path.IsPathRooted(p) ? p : Path.Combine(doc.Root, p)) : null),
                    timeoutSeconds, ct);
                if (added is null || added["verified"]?.GetValue<bool>() != true)
                {
                    // a loose stub at the member's path would answer `exists` to the next run and
                    // resolve under the wrong name: it goes
                    try { File.Delete(vi.FullPath); File.Delete(aixml); } catch (IOException) { }
                    Add(failed, new JsonObject
                    {
                        ["vi"] = vi.Path,
                        ["errorKind"] = "libraryMembership",
                        ["message"] = $"The stub could not join {vi.Owner} in the files ({why ?? "not verified"}): " +
                                      $"{detail ?? added?["problems"]?.ToJsonString()}. It was removed; its callers wait for the real VI.",
                    });
                    return;
                }
                joined = new JsonObject { ["library"] = library, ["route"] = "file" };
            }

            if (result.Written)
            {
                File.Delete(aixml);
                var entry = new JsonObject
                {
                    ["vi"] = vi.Path,
                    ["path"] = vi.FullPath,
                    ["panePattern"] = pattern,
                    ["builder"] = vi.Builder,
                };
                if (listing is not null) entry["classMembership"] = listing.Fact();
                if (joined is not null) entry["libraryMembership"] = joined;
                // A TYPEDEF THE CONTRACT NAMES (`ctl`): bound by the composer in the file, or left a
                // plain copy - a .ctl not on disk yet, an array typedef. A caller saved
                // against a plain copy holds no coercion dot the bound VI will draw; the dots' file
                // route recognises that drift and asks LabVIEW (measured 2026-12-07, build-contract.md §9)
                var bound = ControlLook.BoundByComposer(new JsonArray([.. result.Report.Select(r => (JsonNode)JsonValue.Create(r)!)]))
                    .Select(b => b.Label).ToHashSet(StringComparer.Ordinal);
                var typed = vi.Terminals.Where(t => t.Ctl is not null).ToList();
                if (typed.Count > 0)
                {
                    entry["typedefsBound"] = new JsonArray([.. typed.Where(t => bound.Contains(t.Name))
                        .Select(t => (JsonNode)JsonValue.Create(t.Name)!)]);
                    var plain = typed.Where(t => !bound.Contains(t.Name)).ToList();
                    if (plain.Count > 0)
                        entry["typedefsNotBound"] = new JsonArray([.. plain.Select(t => (JsonNode)new JsonObject
                        {
                            ["terminal"] = t.Name,
                            ["ctl"] = t.Ctl,
                            ["why"] = File.Exists(t.Ctl) ? "the composer binds only a scalar typedef outside a library in the file"
                                                         : "the .ctl does not exist yet - create the typedefs before the stubs",
                        })]);
                }
                Add(stubbed, entry);
            }
            else
                Add(failed, new JsonObject
                {
                    ["vi"] = vi.Path,
                    ["errorKind"] = result.Kind,
                    ["message"] = result.Message,
                    ["aixml"] = aixml,
                });
        }

        // LOOSE STUBS SIDE BY SIDE (2026-12-30: 21 of them took 14 s one after another); a member edits its
        // class's or library's file, so those go one by one
        var loose = selected.Where(v => !v.IsClassMember && !v.IsLibraryMember).ToList();
        await Parallel.ForEachAsync(loose, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct },
                                    async (vi, _) => await StubAsync(vi));
        foreach (var vi in selected.Except(loose)) await StubAsync(vi);
        foreach (var list in new[] { stubbed, skipped, failed }) InContractOrder(list, doc);

        var answer = new JsonObject
        {
            ["ok"] = failed.Count == 0,
            ["contractPath"] = contractPath,
            ["typedefs"] = typedefs,
            ["classes"] = classes,
            ["stubbed"] = stubbed,
            ["skipped"] = skipped,
            ["failed"] = failed,
            ["note"] = failed.Count > 0
                ? "A stub failed: its callers wait for the real VI, as in the waves."
                : "For every builder whose callees are stubbed or built now - waves no longer order them - " +
                  SpawnRule + " Tell each builder its VI may exist as a stub (it regenerates it; staleInMemory there means a " +
                  "project you left open holds it - close it). Run and test a caller only after its " +
                  "callees are real; each builder runs mode=verify on its own VIs.",
        };
        return Json.Document(answer);
    }

    private static void InContractOrder(JsonArray list, BuildContract.Document doc)
    {
        var order = doc.Vis.ToDictionary(v => v.Path, v => v.Index, StringComparer.OrdinalIgnoreCase);
        var sorted = list.OrderBy(e => order.GetValueOrDefault(e!["vi"]!.GetValue<string>())).Select(e => e!.DeepClone()).ToList();
        list.Clear();
        foreach (var entry in sorted) list.Add(entry);
    }

    /// <summary>
    /// The contract's `typedefs` that do not exist yet, created level by level - inner ones first - and
    /// listed in the project in one go. In ATM run cold-7 the eleven took eleven calls in three
    /// messages, 65 s in which no agent worked (docs/cold-build-atm-pc-cold-7.md).
    /// </summary>
    private static async Task<(JsonObject? Answer, bool Failed)> CreateTypedefsAsync(
        BuildContract.Document doc, int timeoutSeconds, CancellationToken ct)
    {
        if (doc.Typedefs.Count == 0) return (null, false);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var gate = new object();
        var created = new JsonArray();
        var existing = new JsonArray();
        var failed = new JsonArray();
        foreach (var level in BuildContract.TypedefLevels(doc))
        {
            await Parallel.ForEachAsync(level, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (job, token) =>
            {
                if (File.Exists(job.Ctl)) { lock (gate) existing.Add((JsonNode)job.Name); return; }
                var elements = job.Elements.Count == 0 ? null
                    : new JsonObject([.. job.Elements.Select(e => KeyValuePair.Create(e.Key, (JsonNode?)e.Value))]).ToJsonString();
                var made = JsonNode.Parse(await new TypedefCreateTools().CreateTypedefAsync(
                    job.Ctl, job.Type, elementTypedefsJson: elements, timeoutSeconds: timeoutSeconds, ct: token)) as JsonObject;
                lock (gate)
                    if (made?["ok"]?.GetValue<bool>() == true)
                        created.Add((JsonNode)new JsonObject
                        {
                            ["name"] = job.Name,
                            ["ctl"] = job.Ctl,
                            ["route"] = made["route"]?.DeepClone(),
                            ["boundElements"] = new JsonArray([.. job.Elements.Keys.Select(k => (JsonNode)k!)]),
                        });
                    else failed.Add((JsonNode)new JsonObject { ["name"] = job.Name, ["ctl"] = job.Ctl, ["answer"] = made?.DeepClone() });
            });
            if (failed.Count > 0) break;
        }
        var answer = new JsonObject { ["created"] = created, ["existing"] = existing, ["failed"] = failed };
        if (created.Count > 0 && doc.Project is { Length: > 0 } project && File.Exists(Path.Combine(doc.Root, project)))
        {
            var listed = await new TestTools().ListInProjectAsync(Path.GetFullPath(Path.Combine(doc.Root, project)), "Typedefs",
                [.. created.Select(c => c!["ctl"]!.GetValue<string>())], timeoutSeconds, ct, reopen: false, moveTargetLevel: true);
            answer["listed"] = listed["added"]?.DeepClone() ?? listed.DeepClone();
        }
        answer["ms"] = clock.ElapsedMilliseconds;
        return (answer, failed.Count > 0);
    }

    /// <summary>The contract's `classes` that do not exist yet, a parent before its children, each through
    /// lvai_create_class and listed in the project by it.</summary>
    private static async Task<(JsonObject? Answer, bool Failed)> CreateClassesAsync(
        BuildContract.Document doc, int timeoutSeconds, CancellationToken ct)
    {
        if (doc.Classes.Count == 0) return (null, false);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var created = new JsonArray();
        var existing = new JsonArray();
        var failed = new JsonArray();
        var project = doc.Project is { Length: > 0 } p ? Path.GetFullPath(Path.Combine(doc.Root, p)) : null;
        foreach (var job in BuildContract.ClassJobs(doc))
        {
            if (File.Exists(job.Class.File)) { existing.Add((JsonNode)job.Class.Name); continue; }
            // the other class tools take this turn from their arguments; this call has none that names the class
            using var turn = OwnerTurn.Hold(job.Class.File);
            var typedefFields = job.TypedefFields.Count == 0 ? null
                : new JsonObject([.. job.TypedefFields.Select(f => KeyValuePair.Create(f.Key, (JsonNode?)f.Value))]).ToJsonString();
            var made = JsonNode.Parse(await new ClassTools().CreateClassAsync(
                job.Class.Name, Path.GetDirectoryName(job.Class.File)!, fields: job.Fields.Length == 0 ? null : job.Fields,
                typedefFieldsJson: typedefFields, parentClassPath: job.ParentFile, projectPath: project,
                timeoutSeconds: timeoutSeconds, ct: ct)) as JsonObject;
            if (made?["ok"]?.GetValue<bool>() != true)
            {
                failed.Add((JsonNode)new JsonObject { ["name"] = job.Class.Name, ["answer"] = made?.DeepClone() });
                break;
            }
            var entry = new JsonObject { ["name"] = job.Class.Name, ["file"] = job.Class.File };
            foreach (var key in new[] { "route", "fileRouteSkipped" })
                if (made[key] is { } kept) entry[key] = kept.DeepClone();
            if (job.Class.Description is { Length: > 0 } text)
            {
                var described = JsonNode.Parse(await new OwnerDescriptionTools().SetClassDescriptionAsync(
                    job.Class.File, text, checkUnsaved: false, timeoutSeconds: timeoutSeconds, ct: ct)) as JsonObject;
                // a class without its text is still the class the members need: said, not failed
                if (described?["ok"]?.GetValue<bool>() != true) entry["descriptionNotSet"] = described?.DeepClone();
            }
            created.Add((JsonNode)entry);
        }
        return (new JsonObject { ["created"] = created, ["existing"] = existing, ["failed"] = failed, ["ms"] = clock.ElapsedMilliseconds },
                failed.Count > 0);
    }

    // ------------------------------------------------------------------ verify

    private async Task<string> VerifyAsync(BuildContract.Document doc, string contractPath, string? vis,
                                           int timeoutSeconds, CancellationToken ct)
    {
        var choice = AixmlBackend.Current;

        List<BuildContract.Vi> selected;
        var named = Lines(vis).ToList();
        var testVis = new List<(string Agent, string Name)>();
        if (named.Count == 0)
            selected = [.. doc.Vis];
        else
        {
            var byQualified = BuildContract.QualifiedIndex(doc);
            selected = [];
            foreach (var name in named)
            {
                var hit = BuildContract.Resolve(doc, byQualified, name);
                if (hit is null && doc.TestAgents.FirstOrDefault(t => t.Writes.Contains(BuildContract.TestViFile(name.Trim()),
                                                                       StringComparer.OrdinalIgnoreCase)) is { } agent)
                {
                    testVis.Add((agent.Builder, name.Trim()));
                    continue;
                }
                if (hit is not { Count: 1 })
                    return Json.Error("badArguments",
                        $"'{name}' in vis is {(hit is null ? "not a VI of this contract" : BuildContract.AmbiguityHint(name))}.",
                        new { name });
                selected.Add(hit[0]);
            }
        }

        var results = new JsonArray();
        int matched = 0, differing = 0, notBuilt = 0, unreadable = 0, notCompared = 0;

        foreach (var vi in selected)
        {
            var entry = await CompareAsync(vi, timeoutSeconds, ct);
            switch (entry["status"]!.GetValue<string>())
            {
                // Without a list, an unbuilt VI is the next wave's - listed, not a failure.
                case "notBuilt": if (named.Count > 0) notBuilt++; break;
                case "exists": notCompared++; break;
                case "unreadable": unreadable++; break;
                case "match": matched++; break;
                default: differing++; break;
            }
            results.Add(entry);
        }
        foreach (var (agent, name) in testVis)
        {
            var entry = TestViEntry(doc.Root, agent, name);
            if (entry["status"]!.GetValue<string>() == "exists") notCompared++;
            else notBuilt++;
            results.Add(entry);
        }

        var answer = new JsonObject
        {
            ["ok"] = differing == 0 && notBuilt == 0 && unreadable == 0,
            ["mode"] = "verify",
            ["contractPath"] = contractPath,
            ["matched"] = matched,
            ["differs"] = differing,
            ["notBuilt"] = results.Count(r => r!["status"]!.GetValue<string>() == "notBuilt"),
            ["unreadable"] = unreadable,
            ["existsOnly"] = notCompared,
            ["results"] = results,
        };
        if (differing > 0)
            answer["note"] = "Fix the VI, or - if the contract was wrong - change the contract and tell every builder " +
                             "whose VIs call this one. Do not build the next wave against a differing VI.";
        return AixmlBackend.Named(Json.Document(answer), choice);
    }

    /// <summary>
    /// A TEST VI a test agent's `writes` names: the contract promises no pane for it, so it exists or it
    /// does not. A test agent told to verify its VIs was refused "not a VI of this contract" (ATM run 46).
    /// A bare name is looked for under the root, because `writes` holds file names only.
    /// </summary>
    internal static JsonObject TestViEntry(string root, string agent, string name)
    {
        var relative = name.Replace('/', '\\');
        if (!relative.EndsWith(".vi", StringComparison.OrdinalIgnoreCase)) relative += ".vi";
        var path = Path.GetFullPath(Path.Combine(root, relative));
        if (!File.Exists(path) && !relative.Contains('\\') && Directory.Exists(root))
            path = Directory.EnumerateFiles(root, relative, new EnumerationOptions
                { RecurseSubdirectories = true, IgnoreInaccessible = true }).FirstOrDefault() ?? path;
        var exists = File.Exists(path);
        var entry = new JsonObject
        {
            ["vi"] = name,
            ["testAgent"] = agent,
            ["status"] = exists ? "exists" : "notBuilt",
        };
        if (exists)
        {
            entry["path"] = path;
            entry["note"] = "A test VI: the contract promises no pane for it, so only its file was checked. " +
                            "lvai_exec_state says whether it runs.";
        }
        return entry;
    }

    /// <summary>One built VI against its contract entry: `status` and what goes with it.</summary>
    private static async Task<JsonObject> CompareAsync(BuildContract.Vi vi, int timeoutSeconds, CancellationToken ct)
    {
        var entry = new JsonObject { ["vi"] = vi.Path };
        if (!File.Exists(vi.FullPath))
        {
            entry["status"] = "notBuilt";
            return entry;
        }

        // A supplied panel and a VI the contract describes no terminals for: existence is all.
        if (vi.Kind == BuildContract.KindSupplied || !vi.Terminals.Any())
        {
            entry["status"] = "exists";
            return entry;
        }

        InspectTools.TerminalRead read;
        try { read = await InspectTools.ReadTerminalsAsync(vi.FullPath, false, timeoutSeconds, ct); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            read = InspectTools.TerminalRead.Failed(e.Message);
        }

        if (read.Parsed is not { } parsed)
        {
            entry["status"] = "unreadable";
            entry["error"] = ErrorNode(read.Error);
            return entry;
        }

        var differences = BuildContract.Compare(vi, parsed.PaneInputs, parsed.PaneOutputs);
        entry["status"] = differences.Count == 0 ? "match" : "differs";
        if (differences.Count > 0)
            entry["differences"] = new JsonArray([.. differences.Select(d => (JsonNode)JsonValue.Create(d)!)]);
        return entry;
    }

    // ------------------------------------------------------------------ callees

    /// <summary>
    /// The longest one call waits: below the 50 s after which <c>LateCalls</c> answers
    /// `stillRunning`, with room for the last comparison.
    /// </summary>
    internal const int LongestCalleeWaitSeconds = 40;

    /// <summary>
    /// Whether every VI a builder's VIs reach is REAL - no stub, readable, its pane as promised - and
    /// the wait for it. It lets the main-VI builder graft as soon as its callees are there instead of
    /// after the last agent's report: 35 s of ATM run 28 (docs/build-contract.md §8b). Reads files
    /// only, so it is no call into LabVIEW and holds nobody up (<see cref="ParallelCalls.NotCounted"/>).
    /// </summary>
    private static async Task<string> CalleesAsync(BuildContract.Document doc, string contractPath, string? forBuilder,
                                                   int timeoutSeconds, CancellationToken ct)
    {
        var builder = forBuilder?.Trim();
        if (string.IsNullOrEmpty(builder))
            return Json.Error("badArguments", "mode=callees needs forBuilder: the builder whose VIs' callees are asked for.",
                new { contractPath });
        if (!doc.BuilderNames.Contains(builder, StringComparer.OrdinalIgnoreCase))
            return NoSuchBuilder(doc, contractPath, builder);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var until = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 0, LongestCalleeWaitSeconds));
        // a VI is read again only when its file changed: a poll costs a look at the files
        var seen = new Dictionary<int, (DateTime Written, JsonObject Entry)>();
        List<JsonObject> open;
        List<BuildContract.Vi> callees;
        while (true)
        {
            open = [];
            // asked again on every look: a class made meanwhile says which methods are overrides
            var reachedAs = new Dictionary<int, string>();
            callees = BuildContract.CalleesOf(doc, builder, ClassesOf(), reachedAs);
            void Open(BuildContract.Vi vi, JsonObject entry)
            {
                if (reachedAs.TryGetValue(vi.Index, out var why)) entry["reachedAs"] = why;
                open.Add(entry);
            }
            foreach (var vi in callees)
            {
                if (!File.Exists(vi.FullPath) || BuildContract.IsStubFile(vi.FullPath))
                {
                    Open(vi, new JsonObject
                    {
                        ["vi"] = vi.Path,
                        ["builder"] = vi.Builder,
                        ["status"] = File.Exists(vi.FullPath) ? "stub" : "notBuilt",
                    });
                    continue;
                }
                // real, and not usable: only the tool that wrote it knows (ATM run 43, ViVerdicts)
                if (ViVerdicts.Against(vi.FullPath) is { } against)
                {
                    Open(vi, new JsonObject { ["vi"] = vi.Path, ["builder"] = vi.Builder, ["status"] = against });
                    continue;
                }
                var written = File.GetLastWriteTimeUtc(vi.FullPath);
                if (!seen.TryGetValue(vi.Index, out var last) || last.Written != written)
                    seen[vi.Index] = last = (written, await CompareAsync(vi, LongestCalleeWaitSeconds, ct));
                if (last.Entry["status"]!.GetValue<string>() is "match" or "exists") continue;
                var entry = last.Entry.DeepClone().AsObject();
                entry["builder"] = vi.Builder;
                Open(vi, entry);
                // read in the middle of its builder's write: look again next time
                if (entry["status"]!.GetValue<string>() == "unreadable") seen.Remove(vi.Index);
            }
            if (open.Count == 0 || clock.Elapsed >= until) break;
            var left = until - clock.Elapsed;
            await Task.Delay(left < TimeSpan.FromSeconds(1) ? left : TimeSpan.FromSeconds(1), ct);
        }

        var ready = open.Count == 0;
        return Json.Document(new JsonObject
        {
            ["ok"] = true,
            ["mode"] = "callees",
            ["ready"] = ready,
            ["builder"] = builder,
            ["callees"] = callees.Count,
            ["real"] = callees.Count - open.Count,
            ["waitedMs"] = clock.ElapsedMilliseconds,
            ["notReady"] = new JsonArray([.. open.Select(e => (JsonNode)e)]),
            ["note"] = ready
                ? "Every VI yours reach is real and has the contract's pane: go on (graft, run). Its builder may still " +
                  "be testing it; one it writes again keeps its link."
                : "Not yet: do not graft and do not run. Call again with the same arguments - each call waits by " +
                  "itself, so no sleep. When `notReady` is the same after 5 calls, or says `differs`, report it. " +
                  "`broken`: its builder has written it and LabVIEW cannot run it; lvai_exec_state on it reads it " +
                  "again when its cause is repaired in another VI.",
        });
    }

    /// <summary>An export's error answer as JSON when it is JSON, else as its text.</summary>
    private static JsonNode? ErrorNode(string? error)
    {
        try { return JsonNode.Parse(error ?? ""); }
        catch (System.Text.Json.JsonException) { return JsonValue.Create(error); }
    }

    private static IEnumerable<string> Lines(string? text) =>
        (text ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);
}
