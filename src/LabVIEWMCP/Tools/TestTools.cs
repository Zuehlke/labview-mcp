using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Generating a Caraya unit test for a VI, end to end.
///
/// WHAT THIS COMPOSES, and why it is worth one tool rather than four calls: a generated test has to
/// call its subject, which AIXML cannot author (`Error 53`), so the sequence is
/// lvai_placeholder_subvi to get a call node AIXML IS allowed to create, then lvai_generate_vi, then
/// pylv_apply's retarget to point that node at the subject. Measured before this existed: eighteen
/// tool calls, ten of them hand-editing an object heap.
///
/// THE DIAGRAM SHAPE IS DELIBERATE, and one part of it was a real defect first. Every assertion
/// takes its `error in` from Define Test rather than from the assertion before it, and the three
/// error wires are merged at the end. Chaining them looks tidier and silently loses cases: with a
/// deliberately broken subject the chained version reported ONE failure where two were due, because
/// the later cases never ran. The error cluster carries the first error only, so a partial run and a
/// single failure are indistinguishable - which is why the JUnit report, not `error out`, is the
/// thing to read.
///
/// WHAT IS NOT HERE: assertions other than equality, and non-scalar values. A case's value is
/// written verbatim into an AIXML constant, so anything the format can express as a constant works;
/// anything else is refused by name at validation rather than guessed at.
/// </summary>
[McpServerToolType]
internal sealed class TestTools(LvaiConnection connection)
{
    private const string DefineTest = @"Caraya.lvlib\3ATest.lvclass\3ADefine Test.vi";
    private const string AssertEqual =
        @"Caraya.lvlib\3AAssert.lvclass\3AAssert Equal Value_Variant.vi";
    // Expected/Actual/Tolerance are `extended`; read off the installed file's export, 2026-11-01
    private const string AssertAlmostEqual =
        @"Caraya.lvlib\3AAssert.lvclass\3AAssert Almost Equal_Float.vi";
    private const string ErrorCluster = "cluster{bool.status,int32.code,string.source}";

    // The runner is a POLYMORPHIC call: `target` is the wrapper, `instance` picks the array-of-paths
    // member. Both spellings measured off a working runner's own export, not guessed.
    private const string RunTests = @"Caraya.lvlib\3ARun Tests.vi";
    private const string RunTestArrayPath = @"Caraya.lvlib\3ARun Test (Array Path).vi";

    /// <summary>
    /// Set by a test generator's `leaveProjectOpen`: close NO project and list NOTHING for the rest
    /// of this call. CLAUDE.md gives project state to the orchestrator in a parallel build, and on
    /// pylabview the listing step closed the active project whenever it was the one named in
    /// `projectPath` - the build's own. Measured 2026-11-05 (ATM DQMH cold build 5): the Caraya
    /// agent could keep the orchestrator's project open only by passing a scratch .lvproj that was
    /// never opened (docs/cold-build-atm-dqmh-cold-5.md §3). An AsyncLocal, like
    /// <see cref="AixmlBackend.Inherited"/>, so every helper of one call sees it and no other call.
    /// </summary>
    internal static readonly AsyncLocal<bool> LeaveProjectOpen = new();

    private sealed class PreviousTest { internal string? Copy; }

    private static readonly AsyncLocal<PreviousTest?> Previous = new();

    /// <summary>
    /// The generators write a test .vi to a path the caller names. They said "WILL BE OVERWRITTEN"
    /// and were marked destructive, and a client's automatic permission check refused one that only
    /// created a new file (2026-12-15). Since 2026-12-16 a test already there is copied first, the
    /// answer names the copy, and they are no longer marked destructive. No copy, no write.
    /// </summary>
    internal static async Task<string> KeepingPreviousTestAsync(Func<Task<string>> generate)
    {
        var kept = new PreviousTest();
        Previous.Value = kept;
        var answer = await generate();
        if (kept.Copy is null || JsonNode.Parse(answer) is not JsonObject o) return answer;
        o["previousTestVi"] = kept.Copy;
        return o.ToJsonString(Json.Answer);
    }

    /// <summary>The copy of the test .vi about to be replaced; a refusal when it cannot be made.</summary>
    internal static string? KeepPreviousTest(string testViPath)
    {
        if (!File.Exists(testViPath)) return null;
        if (InPlaceEditTools.Backup(testViPath) is not { } copy)
            return Json.Error("previousTestNotKept",
                $"'{testViPath}' exists and could not be copied, so it was not replaced and nothing was written.",
                new { testViPath });
        if (Previous.Value is { } kept) kept.Copy = copy;
        return null;
    }

    internal const string LeaveProjectOpenDescription = """
        true: close NO project and list nothing - for a build where several agents share one
        LabVIEW and the orchestrator owns the project. `projectEntry` comes back `deferred` with
        the lvai_add_vis_to_project call to make afterwards. Default false.
        """;

    /// <summary>What a listing step answers under <see cref="LeaveProjectOpen"/>: nothing done, and what to do.</summary>
    internal static JsonObject DeferredListing(string projectPath, string folderName,
                                               IEnumerable<string> viPaths)
    {
        var vis = viPaths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new JsonObject
        {
            ["step"] = "projectEntry",
            ["ok"] = true,
            ["deferred"] = true,
            ["projectPath"] = projectPath,
            ["folder"] = folderName,
            ["vis"] = new JsonArray([.. vis.Select(v => (JsonNode)v)]),
            ["note"] = "leaveProjectOpen: no project was closed and nothing was listed. List these " +
                       $"with lvai_add_vis_to_project projectPath='{projectPath}' folderName=" +
                       $"'{folderName}' once no agent needs the project open.",
        };
    }

    /// <summary>The project sentence of a generator's closing message, true to <see cref="LeaveProjectOpen"/>.</summary>
    internal static string ProjectLeftNote(string closedNote) =>
        LeaveProjectOpen.Value
            ? "NO PROJECT WAS CLOSED AND THE TEST IS NOT LISTED (leaveProjectOpen) - list it with " +
              "lvai_add_vis_to_project when the build is done."
            : closedNote;

    [McpServerTool(Name = "lvai_generate_test", Destructive = false, OpenWorld = true,
                   Title = "Generate a Caraya unit test for a VI, wired to call it")]
    [Description("""
        Test: generate a Caraya unit-test VI that calls viPath as an ordinary static subVI, one
        node per case, ready to run. MUTATING.
        `route` says which ran: DIRECT (default) opens the subject through the .lvproj that lists
        it, calls it by name, closes the project and lists the test under testFolderName; the
        PLACEHOLDER route (no single listing project, or the subject does not resolve) uses
        lvai_placeholder_subvi plus a pylabview retarget. The active project is closed at the end -
        unless `leaveProjectOpen`, which closes nothing and lists nothing (a shared LabVIEW).
        Sub-answers come back under `steps`.
        Case keys are only `label`, `inputs`, `expect`, `setup`, `tolerance`; any other is REFUSED.
        `inputs`/`expect` use the subject's CONNECTOR-PANE terminal names (lvai_vi_terminals) -
        an off-pane control, an output under `inputs` or an input under `expect` is refused.
        Values are written verbatim as constants of the terminal's type; a JSON array or object
        value becomes the AIXML literal with its strings escaped (a comma in an element is kept).
        `setup` (direct route) calls other VIs first, chained by error wires; each needs error
        in/out. The cases of one test VI RUN IN PARALLEL, so a setup path used by another case is
        REFUSED - give every case its own fixture.
        Assertions are `Assert Equal Value_Variant`, EXACT. A case's `tolerance` (a number >= 0)
        compares its float scalars with `Assert Almost Equal_Float` and its float arrays (any rank)
        element by element, sizes included; a case with no float expectation is refused. Expected
        constants are labelled `expected <n>` (`expectedConstants`) for lvai_set_constant.
        Read the JUnit report (lvai_run_caraya_tests), not `error out` - it carries the first
        failure only. `failedAtStep: retarget` means the test VI was written and still calls the
        placeholder. Plan about three cases per test VI (diagram size budget).
        """)]
    public async Task<string> GenerateTestAsync(
        [Description(@"Absolute path to the VI under test")] string viPath,
        [Description("""
            JSON array, one object per case:
            [{"label":"boiling point","inputs":{"celsius":"100"},"expect":{"fahrenheit":"212"},
              "setup":[{"vi":"C:\\...\\Write File.vi","inputs":{"path":"..."}}]}] - setup optional.
            """)]
        string casesJson,
        [Description(@"Absolute path of the test .vi; one already there is kept as a copy (`previousTestVi`). Defaults to
                       'Test <subject>.vi' beside the subject.")]
        string? testViPath = null,
        [Description("""
            The subject's .lvproj for the DIRECT route; omitted, the one project listing it at or up
            to three folders above is used (none or several: placeholder route).
            """)]
        string? projectPath = null,
        [Description("Call the subject directly through its project; false forces the placeholder route.")]
        bool directCall = true,
        [Description("""
            Project virtual folder the test is listed in (direct route); a test already listed
            elsewhere before the call stays there.
            """)]
        string testFolderName = "Tests",
        [Description("Local budget in seconds, per step")] int timeoutSeconds = 300,
        CancellationToken ct = default,
        [Description(AixmlBackend.RouteParameterDescription)] string? backend = null,
        [Description(MeasureTestDiagramDescription)] bool measureDiagram = true,
        [Description(LeaveProjectOpenDescription)] bool leaveProjectOpen = false) =>
        await TestTools.KeepingPreviousTestAsync(() => Rpc.GuardAsync(async () =>
        {
            if (!AixmlBackend.TryResolve(backend, "lvai_generate_test", out _, out var badBackend))
                return AixmlBackend.Refusal(badBackend);
            if (!File.Exists(viPath))
                return Json.Error("badArguments", $"No file at viPath '{viPath}'.");
            LeaveProjectOpen.Value = leaveProjectOpen;

            List<Case> cases;
            try { cases = Case.ParseAll(casesJson); }
            catch (ArgumentException bad) { return Json.Error("badArguments", bad.Message); }

            var subjectName = Path.GetFileNameWithoutExtension(viPath);
            testViPath ??= Path.Combine(Path.GetDirectoryName(viPath)!, $"Test {subjectName}.vi");
            if (TestTools.KeepPreviousTest(testViPath) is { } notKept) return notKept;
            // CREATE THE TARGET DIRECTORY. ConvertAIXMLToVI does not, and its failure names
            // the wrong cause: `Error 7, File not found ... Method Name: Save:Instrument`,
            // whose own note then discusses Error 1357 and 1051 - a memory conflict - for a
            // folder that simply is not there. Measured twice on 2026-09-03: once by hand,
            // then AGAIN by a test agent after the fix went into lvai_generate_method_test
            // ONLY. Fixing one of three tools that write a VI to a caller-named path just
            // moves which one bites.
            if (Path.GetDirectoryName(Path.GetFullPath(testViPath)) is { Length: > 0 } folderToMake)
                Directory.CreateDirectory(folderToMake);


            var total = Stopwatch.StartNew();
            var steps = new JsonArray();

            // 0. THE DIRECT ROUTE FIRST. A subject open in LabVIEW is a legal Call target
            // (docs/aixml-call-loaded-vi.md), which removes the placeholder, the retarget and the
            // pylabview round trip in between. It either finishes the job or hands back WHY it
            // could not start, and then the placeholder route below runs as it always has.
            var route = new JsonObject { ["route"] = "placeholder" };
            if (!directCall)
                route["reason"] = "directCall was false.";
            else
            {
                var (done, fallback) = await DirectAsync(viPath, testViPath, subjectName, cases,
                                                         projectPath, testFolderName, steps, total,
                                                         route, measureDiagram, timeoutSeconds, ct);
                if (done is not null) return done;
                route["route"] = "placeholder";
                route["reason"] = fallback;
            }

            // A SETUP CALL NEEDS THE DIRECT ROUTE: its VI is named in a Call, which resolves only
            // while it is loaded, and the placeholder route loads nothing.
            if (cases.Any(c => c.Calls.Count > 0))
                return Outcome(false, "cases", steps, total, testViPath, null,
                    "A case carries `setup`, which only the DIRECT route can author - each setup VI " +
                    "is called by name and must be opened through the project first. The direct " +
                    $"route did not run: {route["reason"]}", route: route);

            // THE GRPC PLACEHOLDER ROUTE ENDS IN A PYLABVIEW RETARGET, which closes the active
            // project first (stale compiled code otherwise) - exactly what leaveProjectOpen
            // forbids. Refused here, before anything is written; pylabview swaps instead.
            if (leaveProjectOpen && AixmlBackend.InEffect != AixmlBackend.PyLabview)
                return Outcome(false, "placeholder", steps, total, testViPath, null,
                    "leaveProjectOpen, and the direct route did not run, so the placeholder route " +
                    "would end in a pylabview retarget that CLOSES the active project. Nothing was " +
                    $"written. The direct route's reason: {route["reason"]}", route: route);

            // 1. the call node AIXML is allowed to create
            var placeholder = await new PlaceholderTools(connection)
                .PlaceholderSubViAsync(viPath, refresh: false, viPaths: null,
                                       timeoutSeconds: timeoutSeconds, ct: ct);
            steps.Add(new JsonObject { ["step"] = "placeholder", ["answer"] = Read(placeholder) });

            if (Read(placeholder) is not JsonObject stub || stub["ok"]?.GetValue<bool>() is not true)
                return Outcome(false, "placeholder", steps, total, testViPath, null,
                    "No placeholder, so there is no call node to give the test. Read the " +
                    "placeholder step - it says whether the subject could be exported and whether " +
                    "user.lib could be written.", route: route);

            var stubName = stub["placeholder"]!.GetValue<string>();
            var terminals = Terminal.From(stub["terminals"] as JsonArray);

            if (CaseNames(cases, subjectName + ".vi", terminals,
                          Terminal.From(stub["notOnPane"] as JsonArray)) is { Ok: false } refused)
                return Outcome(false, "cases", steps, total, testViPath, null,
                    refused.Message("casesJson"), route: route, refusal: refused.ToJson());
            if (ToleranceFault(cases, terminals) is { } toleranceFault)
                return Outcome(false, "cases", steps, total, testViPath, null, toleranceFault,
                    route: route);
            if (RequiredInputFault(cases, terminals) is { } requiredFault)
                return Outcome(false, "cases", steps, total, testViPath, null, requiredFault,
                    route: route);

            // 2. author and generate against the placeholder
            var aixmlPath = Path.Combine(Path.GetTempPath(), "LabVIEWMCP",
                                         Path.ChangeExtension(Path.GetFileName(testViPath), ".xml"));
            Directory.CreateDirectory(Path.GetDirectoryName(aixmlPath)!);
            await File.WriteAllTextAsync(aixmlPath, await CarayaAssert.AdaptToInstalledAsync(
                connection, TestAixml(testViPath, subjectName, stubName, cases, terminals),
                timeoutSeconds, ct), ct);

            var generated = await new BulkTools(connection).GenerateViAsync(
                aixmlPath, testViPath, openVI: false, measurePane: true, panePattern: null,
                timeoutSeconds, ct: ct, measureDiagram: measureDiagram);
            steps.Add(new JsonObject { ["step"] = "generate", ["answer"] = Read(generated) });

            if ((Read(generated) as JsonObject)?["viExistsNow"]?.GetValue<bool>() is not true)
                return Outcome(false, "generate", steps, total, testViPath, aixmlPath,
                    "The test VI was not written. The generate step carries LabVIEW's own message.",
                    route: route);

            // 3. point the call node at the subject
            // ON PYLABVIEW WITH LabVIEW's OWN REPLACE, not the pylabview retarget. Measured
            // 2026-10-11 with NI's service unreachable: the retarget answered ok - its verify reads
            // link NAMES - and the test VI, one folder below its subject, then failed to load with
            // Error 7 Bad Linkage, the case docs/labview-unit-testing.md §3 records for this route.
            // gRPC never meets it because its direct route names the subject; pylabview has no
            // direct route, and {LV.SubVI} Replace run over ActiveX - in LabVIEW's main instance,
            // with no project needed - is what the class and method tests already swap with.
            if (AixmlBackend.InEffect == AixmlBackend.PyLabview)
            {
                // ONE CALL PER NODE: every case calls the same stub, and a swap replaces one node
                // per call (measured to N=3, CLAUDE.md) - so repeat until no socket is left, and
                // stop early on a call that landed nothing.
                JsonObject? swapAnswer = null;
                for (var round = 0; round < Math.Max(1, cases.Count); round++)
                {
                    var swapped = await new SwapTools(connection).SwapSubVisAsync(
                        testViPath,
                        new JsonArray(new JsonObject
                        { ["socket"] = stubName, ["target"] = Path.GetFullPath(viPath) }).ToJsonString(),
                        null, verify: true, verbose: false, helperViPath: null, helperAixmlPath: null,
                        regenerateHelper: false, editsJson: null, timeoutSeconds, ct: ct);
                    steps.Add(new JsonObject { ["step"] = "swap", ["round"] = round + 1, ["answer"] = Read(swapped) });
                    swapAnswer = Read(swapped) as JsonObject;
                    if (swapAnswer?["ok"]?.GetValue<bool>() is true
                        || swapAnswer?["nodesSwapped"]?.GetValue<int>() is not > 0)
                        break;
                }
                if (swapAnswer is null || swapAnswer["ok"]?.GetValue<bool>() is not true)
                    return Outcome(false, "swap", steps, total, testViPath, aixmlPath,
                        "THE TEST VI WAS WRITTEN and still calls the placeholder, so it would test " +
                        "nothing. Read the swap step.", route: route);
                return Outcome(true, null, steps, total, testViPath, aixmlPath,
                    $"Generated. {cases.Count} case(s), each a static call to " +
                    $"'{Path.GetFileName(viPath)}', linked by LabVIEW's own Replace. Run it through " +
                    "Caraya's runner with a Report Path ending in .xml and read the JUnit report - the " +
                    "VI's own error cluster carries only the first failed assertion.",
                    swapAnswer["callTargets"]?.DeepClone(), route, ExpectedConstants(cases, terminals));
            }

            var retarget = new JsonArray(new JsonObject
            {
                ["op"] = "retarget",
                ["from"] = stubName,
                ["to"] = Path.GetFileName(viPath),
                ["path"] = Path.GetFullPath(viPath),
            }).ToJsonString();

            var applied = await new BulkTools(connection).PyApplyAsync(
                testViPath, retarget, closeProject: true, verify: true, bundleDirectory: null,
                timeoutSeconds, ct: ct);
            steps.Add(new JsonObject { ["step"] = "retarget", ["answer"] = Read(applied) });

            if ((Read(applied) as JsonObject)?["ok"]?.GetValue<bool>() is not true)
                return Outcome(false, "retarget", steps, total, testViPath, aixmlPath,
                    "THE TEST VI WAS WRITTEN and is sound - what failed is repointing its call " +
                    $"from '{stubName}' at the subject, so it still calls the placeholder and " +
                    "would test nothing. Read the retarget step.", route: route);

            // LabVIEW's own export of the result is the only thing that proves the swap landed.
            var targets = (Read(applied) as JsonObject)?["steps"]?.AsArray()
                .Select(s => s?["callTargets"]).FirstOrDefault(t => t is not null);

            return Outcome(true, null, steps, total, testViPath, aixmlPath,
                $"Generated. {cases.Count} case(s), each a static call to " +
                $"'{Path.GetFileName(viPath)}'. Run it through Caraya's runner with a Report Path " +
                "ending in .xml and read the JUnit report - the VI's own error cluster carries " +
                "only the first failed assertion.", targets?.DeepClone(), route,
                ExpectedConstants(cases, terminals));
        }));

    /// <summary>
    /// The test against the SUBJECT ITSELF: its project opened, its own name as the Call target,
    /// the project closed again. Returns the finished answer, or null and the reason the
    /// placeholder route has to run instead.
    ///
    /// WHAT IT REPLACES. The placeholder route is export -> clone a stub into user.lib -> generate
    /// against it -> close the project -> pylabview extract -> retarget -> rebuild -> export to
    /// verify. None of that is needed when the subject can be named: ConvertAIXMLToVI resolves a
    /// project VI by bare name once it is loaded, and lvai_generate_vi now converts past the
    /// validate refusal that always accompanies it and gates on executability instead.
    ///
    /// WHY THE PROJECT IS CLOSED AT THE END. Opening the subject is what makes it resolvable, and
    /// it is also what makes the next regeneration OF THE SUBJECT answer Error 1357. The close
    /// releases it, and its save lists the new test VI in the project, which is where CLAUDE.md
    /// wants every generated VI. The placeholder route closed the active project too, inside its
    /// retarget step.
    /// </summary>
    private async Task<(string? Done, string? Fallback)> DirectAsync(
        string viPath, string testViPath, string subjectName, List<Case> cases,
        string? projectPath, string testFolderName, JsonArray steps, Stopwatch total,
        JsonObject route, bool measureDiagram, int timeoutSeconds, CancellationToken ct)
    {
        // 1. the project that owns the subject
        string project;
        if (projectPath is { Length: > 0 })
        {
            if (!File.Exists(projectPath))
                return (Json.Error("badArguments", $"No file at projectPath '{projectPath}'."), null);
            project = Path.GetFullPath(projectPath);
            route["projectFrom"] = "argument";
        }
        else
        {
            var owners = ProjectMembership.ProjectsListing(viPath);
            if (owners.Count != 1)
                return (null, owners.Count == 0
                    ? $"No .lvproj at or up to {ProjectMembership.LevelsUp} folders above the " +
                      "subject lists it, so there is no project to open it through. A library " +
                      "or class member is never listed - its library is. Pass projectPath to " +
                      "take the direct route anyway."
                    : $"{owners.Count} projects list the subject ({string.Join(", ", owners)}); " +
                      "pass projectPath to choose one.");
            project = owners[0];
            route["projectFrom"] = "discovered";
        }
        route["projectPath"] = project;
        // THE SUBJECT's membership, named so: as `listedInProject` it was read as the TEST VI's, and
        // a subject not listed yet (a fresh test helper) looked like a failed listing (2026-11-01).
        // The test VI's own is `testListedInProject`, read from the file after the listing step.
        route["subjectListedInProject"] = ProjectMembership.Lists(project, viPath);

        // 2. the subject's own terminals - the same export the placeholder clones its pane from
        var exportPath = Path.Combine(Path.GetTempPath(), "LabVIEWMCP",
                                      $"direct-subject-{Environment.ProcessId}.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(exportPath)!);
        var export = await new AixmlTools(connection).ConvertViToAixmlAsync(
            viPath, exportPath, returnContent: true, maxContentChars: 0,
            timeoutSeconds: timeoutSeconds, refresh: false, ct: ct);
        if (Read(export)?["xml"]?.GetValue<string>() is not { Length: > 0 } subjectXml ||
            ViTerminals.Parse(subjectXml) is not { } subject)
            return (null, "The subject could not be exported, so its terminals are unknown; the " +
                          "placeholder route reports the same failure in its own words.");
        if (subject.Instances.Count > 0 || subject.PaneInputs.Count + subject.PaneOutputs.Count == 0)
            return (null, "The subject is polymorphic or has no terminals on its connector pane; " +
                          "the placeholder route refuses it with the specific reason.");

        // A typedef on the pane is not a reason to fall back: the Call is to the REAL subject, so
        // its terminals carry the typedef and only the constants the test wires in are bare.
        // PANE TERMINALS ONLY - the Call below lists every one of them, and a front-panel object
        // with no conIdx in that list is `Error 1 ... An input parameter is invalid` (2026-10-12).
        var typedefs = await new TypedefTools(connection).PaneTypedefsAsync(viPath, timeoutSeconds, ct);
        var terminals = Terminal.From(PlaceholderTools.Terminals(subject, typedefs));
        var offPane = Terminal.From(PlaceholderTools.OffPane(subject));
        steps.Add(new JsonObject
        {
            ["step"] = "subject",
            ["viName"] = subject.ViName,
            ["inputs"] = subject.PaneInputs.Count,
            ["outputs"] = subject.PaneOutputs.Count,
            ["notOnPane"] = new JsonArray([.. offPane.Select(t => (JsonNode)t.Name)]),
            ["typedefTerminals"] = typedefs?.Count,
        });

        if (CaseNames(cases, subject.ViName, terminals, offPane) is { Ok: false } refused)
            return (Outcome(false, "cases", steps, total, testViPath, null,
                refused.Message("casesJson"), route: Direct(route), refusal: refused.ToJson()), null);
        if (ToleranceFault(cases, terminals) is { } toleranceFault)
            return (Outcome(false, "cases", steps, total, testViPath, null, toleranceFault,
                route: Direct(route)), null);
        if (RequiredInputFault(cases, terminals) is { } requiredFault)
            return (Outcome(false, "cases", steps, total, testViPath, null, requiredFault,
                route: Direct(route)), null);

        // 2b. THE SETUP VIs, each read off its own export like the subject, and refused before
        //     anything is opened when it cannot be chained: the error wire is what orders the
        //     calls, so the setup VI needs `error in` and `error out` and the subject `error in`.
        var (setups, setupKind, setupWhy) = await SetupShapesAsync(
            cases.SelectMany(c => c.Calls), exportPath, timeoutSeconds, ct);
        if (setups is null)
            return (setupKind == "badArguments"
                ? Json.Error("badArguments", setupWhy!)
                : Outcome(false, "setup", steps, total, testViPath, null, setupWhy!,
                          route: Direct(route)), null);
        if (setups.Count > 0)
        {
            if (!terminals.Any(t => t.IsInput && ConnectorPane.IsErrorIn(t.Name)))
                return (Outcome(false, "setup", steps, total, testViPath, null,
                    "The cases carry `setup`, and the subject has no `error in` for the last setup " +
                    "call's error to feed - nothing would order the calls.", route: Direct(route)), null);
            if (SharedFixturePaths(cases, setups, terminals) is { Count: > 0 } shared)
                return (Outcome(false, "setup", steps, total, testViPath, null,
                    SharedFixtureNote(shared), route: Direct(route)), null);
            steps.Add(new JsonObject
            {
                ["step"] = "setupVIs",
                ["vis"] = new JsonArray([.. setups.Select(s => (JsonNode)new JsonObject
                    { ["vi"] = s.Key, ["target"] = s.Value.Target })]),
            });
        }

        // 3. load the subject - and every setup VI - THROUGH its project, which is what makes
        //    them resolvable. ON PYLABVIEW NOTHING IS LOADED: the composer resolves them by FILE,
        //    so their folders are searched instead (2026-10-11)
        // `route: direct` names the CALL (a static subVI call, no placeholder); HOW the subject was
        // found is said beside it - "direct" read as "opened through its project" on pylabview,
        // where nothing is opened (the pump-station cold build, 2026-11-01)
        route["subjectResolvedBy"] = AixmlBackend.InEffect == AixmlBackend.PyLabview
            ? "file (pylabview composer; nothing opened)"
            : "project (opened through it, then released)";
        if (AixmlBackend.InEffect == AixmlBackend.PyLabview)
        {
            AixmlComposer.ExtraSearch.Value =
                [.. new[] { viPath }.Concat(setups.Keys)
                    .Select(f => Path.GetDirectoryName(Path.GetFullPath(f))!)
                    .Distinct(StringComparer.OrdinalIgnoreCase)];
            steps.Add(new JsonObject
            {
                ["step"] = "openSubject",
                ["skipped"] = true,
                ["note"] = "pylabview backend: the composer finds the subject and any setup VI " +
                           "by FILE, so nothing is opened; their folders are searched instead.",
            });
        }
        else
        {
            var open = await new ActionTools(connection).OpenFileAsync(
                viPath, Path.GetFileName(viPath), project, Path.GetFileName(project),
                checkActive: true, timeoutSeconds, ct,
                viPaths: setups.Count > 0 ? string.Join("\n", setups.Keys) : null);
            steps.Add(new JsonObject { ["step"] = "openSubject", ["answer"] = Read(open) });
            if (Read(open) is not JsonObject opened || opened["errorCode"]?.GetValue<int>() is not 0 ||
                opened["projectBecameActive"]?.GetValue<bool>() is not true ||
                opened["allOpened"]?.GetValue<bool>() is false)
                return (null, "The subject's project did not become active, or a setup VI did not " +
                              "open, so they are not known to be loaded - read the openSubject step.");
        }

        // 4. author the test against the subject's own name, and generate
        var aixmlPath = Path.Combine(Path.GetTempPath(), "LabVIEWMCP",
                                     Path.ChangeExtension(Path.GetFileName(testViPath), ".xml"));
        await File.WriteAllTextAsync(aixmlPath, await CarayaAssert.AdaptToInstalledAsync(connection,
            TestAixml(testViPath, subjectName, subject.ViName.Replace(":", @"\3A"), cases, terminals,
                      setups),
            timeoutSeconds, ct), ct);
        var generated = await new BulkTools(connection).GenerateViAsync(
            aixmlPath, testViPath, openVI: false, measurePane: true, panePattern: null,
            timeoutSeconds, ct: ct, measureDiagram: measureDiagram);
        steps.Add(new JsonObject { ["step"] = "generate", ["answer"] = Read(generated) });
        var answer = Read(generated) as JsonObject;

        // 5. release the subject whatever happened - a loaded subject blocks its own regeneration.
        //    When a test was written, the release goes through the LISTING step, which closes the
        //    project and then puts the test in testFolderName. A bare close left it wherever
        //    LabVIEW's save dropped it - the project's top level, every time, measured 2026-09-25
        //    on four ATM suites - and a later listing then correctly treated it as placed by
        //    someone and left it there (docs/class-method-tooling.md D2).
        if (!NotResolved(answer) && answer?["viExistsNow"]?.GetValue<bool>() is true)
        {
            steps.Add(await ListInProjectAsync(project, testFolderName, [testViPath],
                                               timeoutSeconds, ct, reopen: false));
            route["testListedInProject"] = ProjectMembership.Lists(project, testViPath);
        }
        else
            steps.Add(await ReleaseProjectAsync(project, timeoutSeconds, ct));

        if (NotResolved(answer))
            return (null, "The subject was opened through its project and still did not resolve " +
                          "as a Call target (Error 53 at conversion). Nothing was written.");

        if (answer?["viExistsNow"]?.GetValue<bool>() is not true)
            return (Outcome(false, "generate", steps, total, testViPath, aixmlPath,
                "The test VI was not written. The generate step carries LabVIEW's own message.",
                route: Direct(route)), null);

        if (BulkTools.WrittenNotExecutable(answer))
            return (Outcome(false, "generate", steps, total, testViPath, aixmlPath,
                "THE TEST VI WAS WRITTEN and LabVIEW cannot run it - read the generate step's " +
                "execState, or on pylabview its convert step's `errors`. The direct route skipped " +
                "validation for the subject call, which is what executability stands in for.",
                route: Direct(route)), null);

        var typedefNote = typedefs is { Count: > 0 }
            ? $" {typedefs.Count} of the subject's terminals are TYPEDEFS; the case constants " +
              "wired into them were authored with ctl= and bound to the .ctl by the generator " +
              "(its controlLook step) - lvai_coercion_dots confirms none is left."
            : "";
        var setupNote = setups.Count > 0
            ? $" {cases.Count(c => c.Calls.Count > 0)} case(s) call {setups.Count} setup VI(s) " +
              "first, chained into the subject by the error wire."
            : "";
        return (Outcome(true, null, steps, total, testViPath, aixmlPath,
            $"Generated. {cases.Count} case(s), each a static call to '{subject.ViName}', called " +
            "DIRECTLY - no placeholder, no retarget." + setupNote + " Run it through Caraya's " +
            "runner with a Report Path ending in .xml and read the JUnit report - the VI's own " +
            "error cluster carries only the first failed assertion. For a negative control " +
            "break one of `expectedConstants` with lvai_set_constant." + typedefNote,
            new JsonArray(JsonValue.Create(subject.ViName)), Direct(route),
            ExpectedConstants(cases, terminals)), null);
    }

    private static JsonObject Direct(JsonObject route)
    {
        route["route"] = "direct";
        return route;
    }

    /// <summary>The direct route's one reason to fall back after generating: the target never resolved.</summary>
    internal static bool NotResolved(JsonObject? generated) =>
        generated?["failedAtStep"]?.GetValue<string>() == "convert" &&
        generated["loadedSubVIs"] is not null &&
        generated["steps"]?.AsArray().Any(s =>
            s?["step"]?.GetValue<string>() == "convert" &&
            s["errorCode"]?.GetValue<int>() == 53) == true;

    [McpServerTool(Name = "lvai_generate_class_test", Destructive = false, OpenWorld = true,
                   Title = "Generate a Caraya round-trip test for a class's accessors")]
    [Description("""
        Test: generate a Caraya unit test of a .lvclass's ACCESSORS, called as ordinary static
        subVIs - one write-then-read round trip per field (or a default case) - ready to run.
        MUTATING. For METHODS use lvai_generate_method_test.
        `route` says which ran: DIRECT (default) opens one accessor through the project listing the
        class, calls the real accessors and turns the seed `path` constant into the class; the
        SOCKET route (no single listing project, or accessors do not resolve) authors `path`
        stand-in sockets and swaps them with {LV.SubVI} Replace.
        Case keys are only `field`, `value`, `expectDefault`, `label`, `type`; any other is REFUSED
        by name (a value a field holds AFTER a method ran is lvai_generate_method_test's
        `expectFieldValue`). `type` is read off the Write accessor when omitted.
        The expected value of a round trip IS the written value (one constant feeds both). Float
        equality is EXACT. A cluster `value` is AIXML's literal: elements in order, bracketed,
        strings unquoted, an enum as its INDEX - "[CH1,1,[-10,10],1000]". `expectDefault` reads a
        fresh object's field with no Write. seedClassPath = a CHILD class tests inheritance.
        A client timeout is not proof of failure: check the .vi on disk before retrying.
        Read the JUnit report, not `error out`. Prove it can fail: lvai_set_constant on a DEFAULT
        case's `expected <n>` (a round trip's `written <n>` feeds both sides and cannot be broken).
        """)]
    public async Task<string> GenerateClassTestAsync(
        [Description(@"Absolute path to the .lvclass whose accessors are the subject")]
        string lvclassPath,
        [Description("""
            JSON array, one object per case:
            [{"field":"Hersteller","value":"Fluke"},{"field":"Gain","expectDefault":"1"}]
            """)]
        string casesJson,
        [Description(@"Absolute path of the test .vi; one already there is kept as a copy (`previousTestVi`). Defaults to
                       'Test <Class>.vi' beside the class.")]
        string? testViPath = null,
        [Description("The class each chain is seeded with; defaults to lvclassPath. A CHILD class tests inherited accessors.")]
        string? seedClassPath = null,
        [Description("""
            The .lvproj to LIST the test VIs in - pass it whenever the class has a project. It is
            CLOSED for the edit and left closed (not with leaveProjectOpen). Omitted on the direct
            route, the project listing the class is used.
            """)]
        string? projectPath = null,
        [Description("""
            Project virtual folder for the tests; a test LabVIEW just adopted at top level is moved
            in, one listed elsewhere before the call stays (`listedElsewhere`).
            """)]
        string testFolderName = "Tests",
        [Description("""
            More VIs to list in that folder (normally the suite runner), ONE ABSOLUTE PATH PER LINE,
            not JSON. Each file MUST ALREADY EXIST (else `notOnDisk`) - generate the runner first.
            """)]
        string? alsoListInProject = null,
        [Description("Keep the generated AIXML instead of deleting what succeeded")]
        bool keepAixml = false,
        [Description("Keep every sub-answer whole (very large); a FAILED step is always reported whole.")]
        bool verbose = false,
        [Description("Call the real accessors through the class's project; false forces the socket route.")]
        bool directCall = true,
        [Description("Local budget in seconds, per step")] int timeoutSeconds = 300,
        CancellationToken ct = default,
        [Description(AixmlBackend.RouteParameterDescription)] string? backend = null,
        [Description(MeasureTestDiagramDescription)] bool measureDiagram = true,
        [Description(LeaveProjectOpenDescription)] bool leaveProjectOpen = false) =>
        await TestTools.KeepingPreviousTestAsync(() => Rpc.GuardAsync(async () =>
        {
            if (!AixmlBackend.TryResolve(backend, "lvai_generate_class_test", out _, out var badBackend))
                return AixmlBackend.Refusal(badBackend);
            if (!File.Exists(lvclassPath))
                return Json.Error("badArguments", $"No .lvclass at '{lvclassPath}'.");
            LeaveProjectOpen.Value = leaveProjectOpen;

            if (projectPath is { Length: > 0 } && !File.Exists(projectPath))
                return Json.Error("badArguments", $"No .lvproj at projectPath '{projectPath}'.");

            // REFUSED BEFORE ANY WORK IS DONE, the way pylv_apply refuses a malformed operation
            // before the extract: nothing has been generated yet, so a bad argument costs a message
            // rather than a half-finished suite.
            if (PathListFault(alsoListInProject, nameof(alsoListInProject)) is { } listFault)
                return Json.Error("badArguments", listFault,
                    new { parameter = nameof(alsoListInProject), arrived = alsoListInProject });
            if (PathListFault(testViPath, nameof(testViPath)) is { } viFault)
                return Json.Error("badArguments", viFault,
                    new { parameter = nameof(testViPath), arrived = testViPath });

            var seed = Path.GetFullPath(seedClassPath ?? lvclassPath);
            if (!File.Exists(seed))
                return Json.Error("badArguments", $"No .lvclass at seedClassPath '{seed}'.");

            var folder = Path.GetDirectoryName(Path.GetFullPath(lvclassPath))!;
            var className = Path.GetFileNameWithoutExtension(lvclassPath);
            testViPath ??= Path.Combine(folder, $"Test {className}.vi");
            if (TestTools.KeepPreviousTest(testViPath) is { } notKept) return notKept;
            // CREATE THE TARGET DIRECTORY. ConvertAIXMLToVI does not, and its failure names
            // the wrong cause: `Error 7, File not found ... Method Name: Save:Instrument`,
            // whose own note then discusses Error 1357 and 1051 - a memory conflict - for a
            // folder that simply is not there. Measured twice on 2026-09-03: once by hand,
            // then AGAIN by a test agent after the fix went into lvai_generate_method_test
            // ONLY. Fixing one of three tools that write a VI to a caller-named path just
            // moves which one bites.
            if (Path.GetDirectoryName(Path.GetFullPath(testViPath)) is { Length: > 0 } folderToMake)
                Directory.CreateDirectory(folderToMake);


            List<ClassCaseRequest> requested;
            try { requested = ClassCaseRequest.ParseAll(casesJson); }
            catch (ArgumentException bad) { return Json.Error("badArguments", bad.Message); }

            var total = Stopwatch.StartNew();
            var steps = new JsonArray();

            // Locate the accessors and settle each field's type. Both come from the FILES rather
            // than from a convention: an accessor that is not there is a class whose accessors were
            // never generated, and that is worth saying plainly instead of failing at validation.
            var cases = new List<ClassCase>();
            for (var i = 0; i < requested.Count; i++)
            {
                var request = requested[i];
                var write = Path.Combine(folder, $"Write {request.Field}.vi");
                var read = Path.Combine(folder, $"Read {request.Field}.vi");
                if (!File.Exists(write) || !File.Exists(read))
                    return Json.Error("accessorMissing",
                        $"'{request.Field}' has no accessor pair beside the class - expected " +
                        $"'{Path.GetFileName(write)}' and '{Path.GetFileName(read)}'. Generate the " +
                        "accessors with lvai_create_accessors first.",
                        new { field = request.Field, write, read });

                var type = request.Type;
                if (type is null)
                {
                    var (found, note) = await FieldTypeAsync(write, request.Field, timeoutSeconds, ct: ct);
                    if (found is null)
                        return Json.Error("fieldTypeUnknown",
                            $"The type of '{request.Field}' could not be read off " +
                            $"'{Path.GetFileName(write)}'. {note} Pass \"type\" in the case.",
                            new { field = request.Field, accessor = write });
                    type = found;
                }

                cases.Add(new ClassCase(i + 1, request.Field, type, request.Value,
                                        request.Label ?? (request.DefaultOnly
                                            ? $"{request.Field} defaults to {request.Value}"
                                            : $"{request.Field} round trip"),
                                        write, read, seed, request.DefaultOnly));
            }

            var scratch = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "classtest");
            Directory.CreateDirectory(scratch);

            // 0. THE DIRECT ROUTE FIRST: a class with one member open is a legal Call target for
            // every member (docs/aixml-call-loaded-vi.md §4), which removes both sockets per field
            // and both node swaps. It finishes the job or says why the socket route has to run.
            var route = new JsonObject { ["route"] = "sockets" };
            if (!directCall)
                route["reason"] = "directCall was false.";
            else
            {
                var (done, fallback) = await DirectClassTestAsync(
                    lvclassPath, className, testViPath, cases, projectPath, testFolderName,
                    alsoListInProject, scratch, keepAixml, verbose, steps, total, route,
                    measureDiagram, timeoutSeconds, ct);
                if (done is not null) return done;
                route["route"] = "sockets";
                route["reason"] = fallback;
            }

            // 1. the sockets, all of them in one call
            var socketRoot = SocketDirectory();
            if (socketRoot is null)
                return Json.Error("noUserLib",
                    "user.lib\\LV_MCP could not be located or created, and a socket has to live " +
                    "under a LabVIEW symbolic root to resolve as a Call target by bare name.");

            var pairs = new JsonArray();
            foreach (var test in cases)
                foreach (var (name, isWrite) in new[] { (test.WriteSocket, true),
                                                        (test.ReadSocket, false) })
                {
                    // A default case writes nothing, so it has no Write socket to author or swap.
                    if (isWrite && test.DefaultOnly) continue;
                    var source = Path.Combine(scratch, Path.ChangeExtension(name, ".xml"));
                    await File.WriteAllTextAsync(
                        source, SocketAixml(name, test.DataType, isWrite), ct);

                    // DELETE AN EXISTING SOCKET RATHER THAN OVERWRITE IT. Regenerating over one
                    // KILLED LabVIEW, measured 2026-08-29:
                    //   source\panel\HeapObjMapImpl.cpp(226) : DWarn 0xBB613420:
                    //     trying to override with non-reserved UID, request: 11 res: 0 max: 59
                    //   VI call stack: LV AI Core.lvlibp:VI generator.vi -> ConvertAIXMLToVI.vi
                    // The requests were 10-13, which are exactly the uids this socket's AIXML
                    // assigns: the generator forces them into the heap object map of the file
                    // already on disk, where they are not reserved. A file that is not there has
                    // no map to collide with, and the sockets are cheap to rebuild.
                    var target = Path.Combine(socketRoot, name);
                    try { if (File.Exists(target)) File.Delete(target); }
                    catch (Exception failure) when (failure is IOException
                                                    or UnauthorizedAccessException) { }

                    pairs.Add(new JsonObject
                    {
                        ["aixml"] = source,
                        ["vi"] = target,
                        ["panePattern"] = AccessorPanePattern,
                    });
                }

            var sockets = await new BulkTools(connection).GenerateVisAsync(
                pairs.ToJsonString(), openVI: false, measurePane: false, keepAixml, timeoutSeconds,
                ct: ct);
            steps.Add(new JsonObject
            { ["step"] = "sockets", ["answer"] = Json.Slim(Read(sockets), verbose) });
            if ((Read(sockets) as JsonObject)?["ok"]?.GetValue<bool>() is not true)
                return Outcome(false, "sockets", steps, total, testViPath, null,
                    "The sockets could not all be generated, so the test was not authored. Each " +
                    "socket's own answer is in the sockets step.", route: route);

            // 2. the test itself, against those sockets
            var testAixml = Path.Combine(scratch,
                Path.ChangeExtension(Path.GetFileName(testViPath), ".xml"));
            await File.WriteAllTextAsync(testAixml, await CarayaAssert.AdaptToInstalledAsync(
                connection, ClassTestAixml(testViPath, className, cases), timeoutSeconds, ct), ct);

            var generated = await new BulkTools(connection).GenerateViAsync(
                testAixml, testViPath, openVI: false, measurePane: true, panePattern: null,
                timeoutSeconds, ct: ct, measureDiagram: measureDiagram);
            steps.Add(new JsonObject
            { ["step"] = "generate", ["answer"] = Json.Slim(Read(generated), verbose) });
            if ((Read(generated) as JsonObject)?["viExistsNow"]?.GetValue<bool>() is not true)
                return Outcome(false, "generate", steps, total, testViPath, testAixml,
                    "The test VI was not written. The generate step carries LabVIEW's own message.",
                    route: route);

            // 3. swap every socket for its accessor and every path constant for the class - nodes
            //    first, constants last, which is what lvai_swap_subvis enforces.
            var swaps = new JsonArray();
            var seeds = new JsonArray();
            foreach (var test in cases)
            {
                if (!test.DefaultOnly)
                    swaps.Add(new JsonObject
                    { ["socket"] = test.WriteSocket, ["target"] = test.WriteAccessor });
                swaps.Add(new JsonObject
                { ["socket"] = test.ReadSocket, ["target"] = test.ReadAccessor });
                seeds.Add(new JsonObject
                { ["label"] = test.SeedLabel, ["class"] = test.SeedClassPath });
            }

            var swapped = await new SwapTools(connection).SwapSubVisAsync(
                // verbose: false deliberately - this tool inlines the swap answer into its own
                // `steps`, so the whole AIXML export would land inside a second composed answer.
                testViPath, swaps.ToJsonString(), seeds.ToJsonString(), verify: true,
                verbose: false, helperViPath: null, helperAixmlPath: null,
                regenerateHelper: false, editsJson: null,
                timeoutSeconds, ct: ct);
            steps.Add(new JsonObject { ["step"] = "swap", ["answer"] = Read(swapped) });

            var swapAnswer = Read(swapped) as JsonObject;
            if (swapAnswer?["ok"]?.GetValue<bool>() is not true)
                return Outcome(false, "swap", steps, total, testViPath, testAixml,
                    "THE TEST VI WAS WRITTEN and still calls the sockets, so it would test " +
                    "nothing. Read the swap step - `socketsNotOnDiagram` and `socketsLeft` say " +
                    "which half failed.", route: route);
            await TestTools.AddFinalDiagramSizeAsync(connection, steps, testViPath, timeoutSeconds, ct);

            if (!keepAixml)
            {
                try { File.Delete(testAixml); }
                catch (Exception failure) when (failure is IOException
                                                or UnauthorizedAccessException) { }
            }

            // 4. list the test in the project, and take out whatever LabVIEW adopted while it was
            //    open. The close is not optional: LabVIEW's close SAVES its own copy over the file,
            //    so an edit made while it holds the project is destroyed by the next close.
            if (projectPath is { Length: > 0 })
            {
                // NEWLINE separated, deliberately not a comma: both a comma and a semicolon are
                // legal in a Windows path, and a runner under `C:\Data\Rev 2, final\` would arrive
                // as two nonexistent files.
                var extra = (alsoListInProject ?? "")
                    .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries |
                                         StringSplitOptions.TrimEntries);
                // reopen: false — a generator must leave no project active, or the NEXT generate
                // call runs under an open one. See ListInProjectAsync's `reopen` parameter.
                steps.Add(await ListInProjectAsync(projectPath, testFolderName,
                                                   [testViPath, .. extra], timeoutSeconds, ct,
                                                   reopen: false));
            }

            return Outcome(true, null, steps, total, testViPath, keepAixml ? testAixml : null,
                $"Generated. {CaseSummary(cases)}, each a static call to the class's own " +
                $"Write and Read accessors, verified against {AixmlBackend.ExportName()}. Run it through " +
                "Caraya's runner with a Report Path ending in .xml and read the JUnit report - and " +
                "break one case on purpose once, because an all-green first run proves very " +
                "little: " + NegativeControlHint + " " + ProjectLeftNote(
                    "THE PROJECT IS LEFT CLOSED, which is the state the next generate call " +
                    "needs, and lvai_run_caraya_tests runs the suite with it closed."),
                swapAnswer["callTargets"]?.DeepClone(), route, ClassExpectedConstants(cases));
        }));

    /// <summary>
    /// What the suite holds, for the closing note. It said "{n} round trip(s)" for every case until
    /// 2026-09-25, and the fifth TypedefAfterGDevCon build counted a default case among them.
    /// </summary>
    internal static string CaseSummary(IReadOnlyList<ClassCase> cases)
    {
        var defaults = cases.Count(c => c.DefaultOnly);
        var trips = cases.Count - defaults;
        var parts = new List<string>();
        if (trips > 0) parts.Add($"{trips} round trip(s)");
        if (defaults > 0) parts.Add($"{defaults} default case(s)");
        return string.Join(" and ", parts);
    }

    /// <summary>
    /// Which constant a negative control can break. A round trip's `written n` feeds the Write AND
    /// the assertion, so changing it changes both sides and the case stays green - measured on the
    /// fifth build; only an `expected n` constant (a default case) can be broken alone.
    /// </summary>
    internal const string NegativeControlHint =
        "lvai_set_constant on a default case's `expected <n>` constant is the one-call way. A " +
        "round trip's `written <n>` feeds both the Write and the assertion, so breaking it proves " +
        "nothing.";

    /// <summary>
    /// The round-trip test against the REAL accessors: one member opened through the class's
    /// project, the accessors named in the Calls, the seed constants replaced by the class, the
    /// project closed. Returns the finished answer, or null and the reason the socket route has to
    /// run instead.
    ///
    /// WHAT IT REPLACES: two socket VIs per field generated into user.lib, and two node swaps per
    /// field. What it keeps is the seed: AIXML has no class constant, so each chain still starts at
    /// a PATH constant that {LV.Constant} Replace turns into the class - measured 2026-09-25, eBad
    /// straight after the convert (the path is wired into a class input) and execState 1 after the
    /// Replace, with `42` read back.
    /// </summary>
    private async Task<(string? Done, string? Fallback)> DirectClassTestAsync(
        string lvclassPath, string className, string testViPath, List<ClassCase> cases,
        string? projectPath, string testFolderName, string? alsoListInProject, string scratch,
        bool keepAixml, bool verbose, JsonArray steps, Stopwatch total, JsonObject route,
        bool measureDiagram, int timeoutSeconds, CancellationToken ct)
    {
        // 1. the project that owns the class
        string project;
        if (projectPath is { Length: > 0 })
        {
            project = Path.GetFullPath(projectPath);
            route["projectFrom"] = "argument";
        }
        else
        {
            var owners = ProjectMembership.ProjectsListing(lvclassPath);
            if (owners.Count != 1)
                return (null, owners.Count == 0
                    ? $"No .lvproj at or up to {ProjectMembership.LevelsUp} folders above the class " +
                      "lists it, so there is no project to open an accessor through. Pass " +
                      "projectPath to take the direct route anyway."
                    : $"{owners.Count} projects list the class ({string.Join(", ", owners)}); pass " +
                      "projectPath to choose one.");
            project = owners[0];
            route["projectFrom"] = "discovered";
        }
        route["projectPath"] = project;

        // 2. each accessor pair as it really spells itself
        var shapes = new List<DirectAccessorCall>();
        foreach (var test in cases)
        {
            var write = await ExportedTerminalsAsync(test.WriteAccessor, scratch, timeoutSeconds, ct);
            var read = await ExportedTerminalsAsync(test.ReadAccessor, scratch, timeoutSeconds, ct);
            if (write is null || read is null)
                return (null, $"The accessors of '{test.Field}' could not be exported, so their " +
                              "terminal names are unknown.");
            var (shape, why) = DirectAccessorCall.From(write, read,
                DirectAccessorCall.Target(lvclassPath, test.WriteAccessor),
                DirectAccessorCall.Target(lvclassPath, test.ReadAccessor));
            if (shape is null) return (null, why);
            shapes.Add(shape);
        }
        steps.Add(new JsonObject
        {
            ["step"] = "accessors",
            ["pairs"] = shapes.Count,
            ["defaultCases"] = cases.Count(c => c.DefaultOnly),
            // A DEFAULT case calls only the Read: listing its Write as well described a node that
            // is not on the diagram (fifth TypedefAfterGDevCon build, 2026-09-25).
            ["targets"] = new JsonArray([.. shapes.Zip(cases).SelectMany(p => p.Second.DefaultOnly
                ? new[] { (JsonNode)p.First.ReadTarget }
                : new[] { (JsonNode)p.First.WriteTarget, p.First.ReadTarget })]),
        });

        // 3. load the class through its project - one member is enough for all of them. ON
        //    PYLABVIEW NOTHING IS LOADED: the composer resolves the accessors by FILE, so the
        //    class's folder is named as a search folder instead (2026-10-11)
        var composed = AixmlBackend.InEffect == AixmlBackend.PyLabview;
        if (composed)
        {
            AixmlComposer.ExtraSearch.Value = [Path.GetDirectoryName(Path.GetFullPath(lvclassPath))!];
            steps.Add(new JsonObject
            {
                ["step"] = "openClass",
                ["skipped"] = true,
                ["note"] = "pylabview backend: the composer finds the class by FILE, so nothing " +
                           "is opened; the class's folder is searched instead.",
            });
        }
        else
        {
            var open = await new ActionTools(connection).OpenFileAsync(
                cases[0].WriteAccessor, Path.GetFileName(cases[0].WriteAccessor), project,
                Path.GetFileName(project), checkActive: true, timeoutSeconds, ct);
            steps.Add(new JsonObject { ["step"] = "openClass", ["answer"] = Read(open) });
            if (Read(open) is not JsonObject opened || opened["errorCode"]?.GetValue<int>() is not 0 ||
                opened["projectBecameActive"]?.GetValue<bool>() is not true)
                return (null, "The class's project did not become active, so the class is not known " +
                              "to be loaded - read the openClass step.");
        }

        // 4. author against the real accessors and generate. `execState` failing HERE is expected
        //    and is not a failure: the seeds are still paths wired into class inputs.
        var testAixml = Path.Combine(scratch,
            Path.ChangeExtension(Path.GetFileName(testViPath), ".xml"));
        await File.WriteAllTextAsync(testAixml, await CarayaAssert.AdaptToInstalledAsync(connection,
            ClassTestAixml(testViPath, className, cases, shapes, classSeeds: composed),
            timeoutSeconds, ct), ct);
        var generated = await new BulkTools(connection).GenerateViAsync(
            testAixml, testViPath, openVI: false, measurePane: true, panePattern: null,
            timeoutSeconds, ct: ct, measureDiagram: measureDiagram);
        steps.Add(GenerateStepBeforeSeeds(Json.Slim(Read(generated), verbose)));
        var answer = Read(generated) as JsonObject;

        async Task<string?> CloseAsync()
        {
            steps.Add(await ReleaseProjectAsync(project, timeoutSeconds, ct));
            return null;
        }

        if (NotResolved(answer))
        {
            await CloseAsync();
            return (null, "The class was opened through its project and its accessors still did " +
                          "not resolve as Call targets (Error 53 at conversion). Nothing was written.");
        }
        if (answer?["viExistsNow"]?.GetValue<bool>() is not true)
        {
            await CloseAsync();
            return (Outcome(false, "generate", steps, total, testViPath, testAixml,
                "The test VI was not written. The generate step carries LabVIEW's own message.",
                route: Direct(route)), null);
        }

        // 5. the seeds become the class - the one Replace this route cannot do without. NOT on
        //    pylabview: the composer wrote them as class constants in the first place
        JsonNode? callTargets;
        if (composed)
        {
            callTargets = await ComposedCallTargetsAsync(testViPath, scratch, timeoutSeconds, ct);
            steps.Add(new JsonObject
            {
                ["step"] = "seeds",
                ["skipped"] = true,
                ["note"] = "pylabview backend: the seeds were composed as class constants, so " +
                           "no Replace is needed.",
            });
        }
        else
        {
            var seeds = new JsonArray([.. cases.Select(test => (JsonNode)new JsonObject
            { ["label"] = test.SeedLabel, ["class"] = test.SeedClassPath })]);
            var swapped = await new SwapTools(connection).SwapSubVisAsync(
                testViPath, null, seeds.ToJsonString(), verify: true, verbose: false,
                helperViPath: null, helperAixmlPath: null, regenerateHelper: false, editsJson: null,
                timeoutSeconds, ct: ct);
            steps.Add(new JsonObject { ["step"] = "seeds", ["answer"] = Read(swapped) });
            var swapAnswer = Read(swapped) as JsonObject;
            callTargets = swapAnswer?["callTargets"]?.DeepClone();
            if (swapAnswer?["ok"]?.GetValue<bool>() is not true)
            {
                await CloseAsync();
                return (Outcome(false, "seeds", steps, total, testViPath, testAixml,
                    "THE TEST VI WAS WRITTEN and calls the real accessors, but its seed constants are " +
                    "still paths, so it cannot run. Read the seeds step.", route: Direct(route)), null);
            }
            await TestTools.AddFinalDiagramSizeAsync(connection, steps, testViPath, timeoutSeconds, ct);
        }

        // 5b. a written value feeding a TYPEDEF terminal carries the typedef, or it wears a dot
        steps.Add(await BindTypedefConstantsStepAsync(testViPath,
            [.. cases.Select((test, index) => (test, index))
                .Where(x => !x.test.DefaultOnly)          // nothing is written, nothing to bind
                .Select(x => new TypedefCandidate(x.test.WriteAccessor,
                    ViNameOf(shapes[x.index].WriteTarget), shapes[x.index].WriteData,
                    $"written {x.test.Slot}"))],
            timeoutSeconds, ct));

        // 6. executable now, or the direct route produced something the socket route would not
        var reading = await new ExecStateTools(connection).ReadAsync(
            testViPath, helperAixmlPath: null, helperViPath: null, regenerateHelper: false,
            timeoutSeconds, ct: ct);
        steps.Add(new JsonObject
        {
            ["step"] = "execState",
            ["execState"] = reading?.State,
            ["linkerErrors"] = reading?.LinkerErrors,
            ["errors"] = ExecStateTools.ErrorsNode(reading),
            ["openError"] = reading is { CouldNotOpen: true } ? $"{reading.Code}: {reading.Source}" : null,
        });
        if (reading is { Broken: true })
        {
            await CloseAsync();
            return (Outcome(false, "execState", steps, total, testViPath, testAixml,
                "THE TEST VI WAS WRITTEN and LabVIEW cannot run it after the seeds were replaced - " +
                "read errors and linkerErrors in the execState step.", route: Direct(route)), null);
        }
        // A VI LabVIEW CANNOT EVEN OPEN, or one nobody could read, is not a deliverable either:
        // measured 2026-10-12, a composed test calling six accessors answered `ok: true` with
        // execState null while LabVIEW refused to open it (`Memory or data structure corrupt`),
        // because only Broken was gated on.
        if (reading is null or { CouldNotOpen: true })
        {
            await CloseAsync();
            return (Outcome(false, "execState", steps, total, testViPath, testAixml,
                reading is null
                    ? "THE TEST VI WAS WRITTEN and its executability could not be read, so nothing " +
                      "says it runs. Read it with lvai_exec_state before using it."
                    : "THE TEST VI WAS WRITTEN and LabVIEW could NOT OPEN it - " + reading.Code + ": " +
                      reading.Source + ". A file LabVIEW refuses to load is not a test.",
                route: Direct(route)), null);
        }

        if (!keepAixml)
        {
            try { File.Delete(testAixml); }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { }
        }

        // 7. release the class and list the test - ALSO when the project was only discovered.
        //    LabVIEW's save writes the test into the project either way, since it was generated
        //    with the project open; going through the listing step is what puts it in
        //    testFolderName rather than wherever that save dropped it.
        var extra = (alsoListInProject ?? "")
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries |
                                 StringSplitOptions.TrimEntries);
        steps.Add(await ListInProjectAsync(project, testFolderName, [testViPath, .. extra],
                                           timeoutSeconds, ct, reopen: false));

        return (Outcome(true, null, steps, total, testViPath, keepAixml ? testAixml : null,
            $"Generated. {CaseSummary(cases)}, each calling the class's own accessors " +
            "DIRECTLY - no sockets, no node swaps; " +
            (composed ? "the seeds were composed as class constants. "
                      : "only the seed constants were replaced. ") +
            "Run it through Caraya's runner with a Report Path ending in .xml and read " +
            "the JUnit report - and break one case on purpose once, because an all-green first " +
            "run proves very little: " + NegativeControlHint + " " +
            ProjectLeftNote("THE PROJECT IS LEFT CLOSED."),
            callTargets, Direct(route),
            ClassExpectedConstants(cases)), null);
    }

    /// <summary>
    /// The constants a negative control can break, the same `expectedConstants` field the other
    /// two generators answer with. This one had none, so an accessor suite of round trips named
    /// no breakable label anywhere in its answer and the reader had to infer from the note that
    /// there was nothing to break - measured on a cold build 2026-10-05. A round trip is listed
    /// too, under its `written <n>`, and says outright that breaking it proves nothing.
    /// </summary>
    /// <summary>
    /// The type a test's class SEED is authored as: a path for NI's converter, which cannot write
    /// a class constant and has {LV.Constant} Replace turn it into the class afterwards - and the
    /// class constant itself for the composer, which infers the class from the terminal the
    /// constant feeds, as NI's export spells one (ref{UDClassInst}).
    /// </summary>
    internal static string SeedType(bool classSeeds) => classSeeds ? "ref{UDClassInst}" : "path";

    /// <summary>
    /// The seed constant of a class or method test. On the class-constant route it NAMES its class
    /// with class="&lt;.lvclass path&gt;": without it the composer took the class of the Call the
    /// constant feeds - the method's OWN class - so `seedClassPath` naming a child was dropped in
    /// silence and a test of an override ran the parent's method (integration test of 2026-11-30:
    /// Fast Worker seeds came out Worker, 3 failures, no warning).
    /// </summary>
    internal static string SeedConstant(int uid, bool classSeeds, string seedClassPath, string label)
    {
        var line = Constant(uid, SeedType(classSeeds), "", label);
        return classSeeds && !string.IsNullOrEmpty(seedClassPath)
            ? line.Replace(" type=\"", $" class=\"{EscapeValue(Path.GetFullPath(seedClassPath))}\" type=\"")
            : line;
    }

    /// <summary>What a composed test VI calls, read off the reader's export of the saved file.</summary>
    internal async Task<JsonNode?> ComposedCallTargetsAsync(string viPath, string scratch,
                                                             int timeoutSeconds, CancellationToken ct)
    {
        var export = Path.Combine(scratch, $"{Path.GetFileNameWithoutExtension(viPath)}-{Guid.NewGuid():N}.targets.xml");
        var answer = await new AixmlTools(connection).ConvertViToAixmlAsync(
            viPath, export, returnContent: true, maxContentChars: 0, timeoutSeconds, refresh: true, ct: ct);
        try { File.Delete(export); }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { }
        return (Read(answer) as JsonObject)?["xml"]?.GetValue<string>() is { } xml
            ? new JsonArray([.. SwapTools.Targets(xml).Distinct().Select(t => (JsonNode)t!)])
            : null;
    }

    internal static JsonArray ClassExpectedConstants(IEnumerable<ClassCase> cases)
    {
        var list = new JsonArray();
        foreach (var c in cases)
            list.Add(c.DefaultOnly
                ? new JsonObject { ["label"] = $"expected {c.Slot}", ["case"] = c.Label,
                                   ["asserts"] = "default value", ["value"] = c.Value }
                : new JsonObject { ["label"] = $"written {c.Slot}", ["case"] = c.Label,
                                   ["asserts"] = "round trip", ["value"] = c.Value,
                                   ["note"] = "one constant feeds the Write AND the comparison, " +
                                              "so changing it is not a negative control - add a " +
                                              "default case, or break a method test instead" });
        return list;
    }

    /// <summary>One VI's terminals off its own export, or null when it could not be exported.</summary>
    internal async Task<ViTerminals.Result?> ExportedTerminalsAsync(
        string viPath, string scratch, int timeoutSeconds, CancellationToken ct)
    {
        var export = Path.Combine(scratch, $"{Path.GetFileNameWithoutExtension(viPath)}-{Guid.NewGuid():N}.shape.xml");
        try
        {
            var answer = await new AixmlTools(connection).ConvertViToAixmlAsync(
                viPath, export, returnContent: true, maxContentChars: 0,
                timeoutSeconds: timeoutSeconds, refresh: false, ct: ct);
            return ViTerminals.Parse(Read(answer)?["xml"]?.GetValue<string>());
        }
        finally
        {
            try { File.Delete(export); }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { }
        }
    }

    [McpServerTool(Name = "lvai_add_vis_to_project", Destructive = true, OpenWorld = true,
                   Title = "List VIs under a folder of a LabVIEW project")]
    [Description("""
        Project: list VIs in a `.lvproj` under one virtual folder, as a file edit with the project
        CLOSED (the active project is closed first, left closed unless `reopen`). MUTATING. Use
        this, never a hand edit - a file listed twice makes the project answer Error 74 on open.
        A VI is never listed twice: one at target level is MOVED into the folder
        (`movedIntoFolder`), one in another folder stays (`listedElsewhere`); existing duplicates
        are repaired (`duplicateEntriesRemoved`) - the fix when lvai_open_file refuses
        `duplicateProjectEntries`. Stray helper VIs and sockets are swept. A path with no file is
        not listed (`notOnDisk`). `targetLevel: true` lists directly under My Computer instead.
        """)]
    public async Task<string> AddVisToProjectAsync(
        [Description("The .lvproj to list the VIs in")] string projectPath,
        [Description("The VIs to list, one absolute path per line")] string viPaths,
        [Description("Virtual folder, created if missing; name it for what it holds. Ignored with targetLevel")]
        string folderName = "SubVIs",
        [Description("Open the project again afterwards. Leave false when the next step generates")]
        bool reopen = false,
        [Description("List the VIs directly under My Computer - for a top-level application VI")]
        bool targetLevel = false,
        [Description("Local budget in seconds")] int timeoutSeconds = 300,
        CancellationToken ct = default,
        [Description(AixmlBackend.RouteParameterDescription)] string? backend = null) =>
        await Rpc.GuardAsync(async () =>
        {
            if (!AixmlBackend.TryResolve(backend, "lvai_add_vis_to_project", out _, out var badBackend))
                return AixmlBackend.Refusal(badBackend);
            if (!File.Exists(projectPath))
                return Json.Error("fileNotFound", $"No .lvproj at projectPath '{projectPath}'.",
                    new { projectPath });
            if (PathListFault(viPaths, nameof(viPaths)) is { } listFault)
                return Json.Error("badArguments", listFault,
                    new { parameter = nameof(viPaths), arrived = viPaths });
            if (!targetLevel && string.IsNullOrWhiteSpace(folderName))
                return Json.Error("badArguments",
                    "folderName is empty. Name the virtual folder the VIs belong under, or pass " +
                    "targetLevel: true to list them directly under My Computer - an empty folder " +
                    "name is not taken to mean target level, because that is also what LabVIEW's " +
                    "own save writes for a VI it adopts.");

            var paths = (viPaths ?? "")
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries |
                                     StringSplitOptions.TrimEntries)
                .ToList();
            var step = await ListInProjectAsync(Path.GetFullPath(projectPath),
                                                targetLevel ? "" : folderName.Trim(),
                                                paths, timeoutSeconds, ct, reopen,
                                                moveTargetLevel: !targetLevel);
            return Json.Document(step);
        });

    [McpServerTool(Name = "lvai_generate_caraya_test_runner", Destructive = true, OpenWorld = true,
                   Title = "Generate the Caraya suite runner for a set of test VIs")]
    [Description("""
        Test: generate the ONE runner VI of a Caraya suite - every test VI's path relative to the
        runner, handed to Caraya's `Run Tests.vi` non-interactively with a .xml JUnit report - and
        list it in the project. MUTATING. Caraya only; run it with lvai_run_caraya_tests.
        A test VI not under the runner's own folder is REFUSED (the suite must survive a copy).
        Read the JUnit report, not `error out`: 7002 means the suite FAILED (a verdict, not a
        fault) and the cluster holds the first failure only. The report's path comes back in
        `Report Path used`.
        """)]
    public async Task<string> GenerateCarayaTestRunnerAsync(
        [Description("""
            The test VIs, ONE ABSOLUTE PATH PER LINE, not JSON; each under the runner's folder or a
            subfolder of it.
            """)]
        string testViPaths,
        [Description(@"Absolute path of the runner .vi - WILL BE OVERWRITTEN.")]
        string runnerViPath,
        [Description("JUnit report file name beside the runner; MUST end in .xml. Defaults to '<runner>-TestReport.xml'.")]
        string? reportFileName = null,
        [Description("""
            The .lvproj to list the runner in; CLOSED for the edit and left closed (the runner runs
            with it closed).
            """)]
        string? projectPath = null,
        [Description("Virtual folder inside the project to list the runner in")]
        string testFolderName = "Tests",
        [Description("Keep the generated AIXML instead of deleting what succeeded")]
        bool keepAixml = false,
        [Description("Local budget in seconds, per step")] int timeoutSeconds = 300,
        CancellationToken ct = default,
        [Description(AixmlBackend.RouteParameterDescription)] string? backend = null,
        [Description(LeaveProjectOpenDescription)] bool leaveProjectOpen = false) =>
        await Rpc.GuardAsync(async () =>
        {
            if (!AixmlBackend.TryResolve(backend, "lvai_generate_caraya_test_runner", out _, out var badBackend))
                return AixmlBackend.Refusal(badBackend);
            LeaveProjectOpen.Value = leaveProjectOpen;
            // The third tool that writes a VI where the caller says. Same reason as the other
            // two: ConvertAIXMLToVI does not create the folder and blames a memory conflict.
            if (Path.GetDirectoryName(Path.GetFullPath(runnerViPath)) is { Length: > 0 } runnerFolder)
                Directory.CreateDirectory(runnerFolder);

            if (PathListFault(testViPaths, nameof(testViPaths)) is { } listFault)
                return Json.Error("badArguments", listFault,
                    new { parameter = nameof(testViPaths), arrived = testViPaths });
            if (PathListFault(runnerViPath, nameof(runnerViPath)) is { } runnerFault)
                return Json.Error("badArguments", runnerFault,
                    new { parameter = nameof(runnerViPath), arrived = runnerViPath });
            if (projectPath is { Length: > 0 } && !File.Exists(projectPath))
                return Json.Error("badArguments", $"No .lvproj at projectPath '{projectPath}'.");

            var tests = testViPaths
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries |
                                     StringSplitOptions.TrimEntries)
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (tests.Count == 0)
                return Json.Error("badArguments", "testViPaths named no test VI.");

            var missing = tests.Where(t => !File.Exists(t)).ToList();
            if (missing.Count > 0)
                return Json.Error("badArguments",
                    "No file at " + string.Join(", ", missing.Select(m => $"'{m}'")) +
                    ". Generate the test VIs first - a runner listing a VI that is not there fails " +
                    "at run time with Error 7, and the report says nothing about which path it was.",
                    new { missing });

            // The relative-path rule, enforced where it can still be explained. Writing an absolute
            // constant instead would generate happily and strand the suite the first time anyone
            // copied the folder.
            var relatives = new List<string>();
            var outside = new List<string>();
            foreach (var test in tests)
            {
                if (RelativeToRunner(runnerViPath, test) is { } relative) relatives.Add(relative);
                else outside.Add(test);
            }
            if (outside.Count > 0)
                return Json.Error("badArguments",
                    "These test VIs are not under the runner's folder '" +
                    Path.GetDirectoryName(Path.GetFullPath(runnerViPath)) + "': " +
                    string.Join(", ", outside.Select(o => $"'{o}'")) +
                    ". The runner builds every path relative to its own location so the suite moves " +
                    "with the folder; put the runner above the tests, or generate one runner per " +
                    "folder.",
                    new { outside });

            reportFileName ??=
                $"{Path.GetFileNameWithoutExtension(runnerViPath)}-TestReport.xml";
            if (!reportFileName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                return Json.Error("badArguments",
                    $"reportFileName '{reportFileName}' does not end in .xml. Caraya writes no " +
                    "report file at all for any other extension, and answers no error about it.");

            var total = Stopwatch.StartNew();
            var steps = new JsonArray();

            var aixml = Path.ChangeExtension(runnerViPath, ".runner.xml");
            await File.WriteAllTextAsync(
                aixml, CarayaRunnerAixml(runnerViPath, relatives, reportFileName), ct);

            // THE PANE IS MEASURED, which it was not until 2026-09-25: measurePane was false, so
            // nothing ever said where the runner's terminals sat. NO panePattern - that is a
            // pylabview rebuild, and the conIdx values are already the station pattern's.
            var generated = await new BulkTools(connection).GenerateViAsync(
                aixml, runnerViPath, openVI: false, measurePane: true, panePattern: null,
                timeoutSeconds: timeoutSeconds, ct: ct);
            steps.Add(new JsonObject { ["step"] = "generate", ["answer"] = Read(generated) });

            if ((Read(generated) as JsonObject)?["ok"]?.GetValue<bool>() is not true)
                return RunnerOutcome(false, "generate", steps, total, runnerViPath, aixml,
                    reportFileName, relatives.Count,
                    File.Exists(runnerViPath)
                        ? "The runner was written but did not pass the generate step - read it; " +
                          "failedAtStep connectorPane means the pane, not the diagram, needs work."
                        : "The runner was NOT generated. Read the generate step - a Caraya target " +
                          "that does not resolve on this station shows up there as an unresolved Call.");

            if (!keepAixml)
            {
                try { File.Delete(aixml); }
                catch (Exception failure) when (failure is IOException
                                                or UnauthorizedAccessException) { }
            }

            // THE SUITES GO IN TOO, NOT ONLY THE RUNNER. This listed `[runnerViPath]` alone while
            // holding every suite path in `tests` two statements up - invisible for a suite built
            // entirely by the generators, because each of those lists its own test VI as it goes,
            // and reached the moment ONE test VI is hand-authored. Measured 2026-09-15: a case
            // needing two seeded fields cannot be expressed in lvai_generate_method_test at all, so
            // both agents of that build hand-wrote their most valuable test and then had to edit
            // the closed .lvproj themselves - the failure `projectEntry` exists to prevent,
            // reachable by stepping one foot off the generated path.
            //
            // A path already listed is not listed twice: ListInProjectAsync reads what the project
            // holds before the close and re-asserts it, so passing a generated suite again is a
            // no-op rather than a duplicate entry.
            //
            // reopen: FALSE, like every other generator. This said TRUE "deliberately - the
            // caller's next move is to RUN this runner, which needs the project's classes linked".
            // Measured 2026-09-25 and it does not: a runner over two class suites and a plain one,
            // run with the project CLOSED, reported 11 tests, 0 failures. What the reopen did cost
            // was a project left open behind the tool (`projectLeftOpen: true`), which the next
            // tool that edits the .lvproj as a file then loses its edit to.
            if (projectPath is { Length: > 0 })
                steps.Add(await ListInProjectAsync(projectPath, testFolderName,
                                                   [runnerViPath, .. tests],
                                                   timeoutSeconds, ct, reopen: false));

            return RunnerOutcome(true, null, steps, total, runnerViPath,
                keepAixml ? aixml : null, reportFileName, relatives.Count,
                $"Generated. It runs {relatives.Count} test VI(s) and writes " +
                $"'{reportFileName}' beside itself. Run it, then read that JUnit report rather " +
                "than `error out` - 7002 means a suite failed, not that the runner did.");
        });

    private static string RunnerOutcome(bool ok, string? failedAt, JsonArray steps, Stopwatch total,
                                        string runnerViPath, string? aixmlPath,
                                        string reportFileName, int testCount, string note) =>
        Json.Document(new JsonObject
        {
            ["ok"] = ok,
            ["failedAtStep"] = failedAt,
            ["runnerViPath"] = runnerViPath,
            ["runnerExistsNow"] = File.Exists(runnerViPath),
            ["reportPath"] = Path.Combine(
                Path.GetDirectoryName(Path.GetFullPath(runnerViPath)) ?? "", reportFileName),
            ["testCount"] = testCount,
            ["aixml"] = aixmlPath,
            ["diagramSize"] = GeneratedDiagramSize(steps),
            ["steps"] = steps,
            ["totalElapsedMs"] = total.ElapsedMilliseconds,
            ["note"] = note,
        });

    /// <summary>
    /// What is wrong with a path-list argument, or <c>null</c> when nothing is.
    ///
    /// THE BUG THIS CLOSES. `alsoListInProject` is a NEWLINE-separated list of absolute paths, and
    /// on its first live run a caller sent it as JSON - <c>["C:\temp\…\Run Tests.vi"]</c> arriving
    /// as one string. Nothing rejected it. <c>Path.GetFullPath</c> resolved the array literal
    /// against the SERVER's working directory and produced
    /// <c>C:\Windows\system32\["C:\temp\…"]</c>, which was then written into the user's `.lvproj`
    /// and swept back out again by the tidy pass. It became visible only once `notOnDisk` existed,
    /// and before that it was invisible altogether - measured 2026-08-29.
    ///
    /// A RELATIVE PATH IS THE SAME TRAP WITHOUT THE JSON. The server's working directory is not
    /// the caller's, so `Tests\Run.vi` lands somewhere neither of them meant. Refused rather than
    /// guessed at: there is no directory this tool could sensibly resolve it against.
    /// </summary>
    internal static string? PathListFault(string? value, string parameterName)
    {
        if (value is not { Length: > 0 }) return null;

        var trimmed = value.TrimStart();
        if (trimmed.StartsWith('[') || trimmed.StartsWith('{'))
            return $"`{parameterName}` is a NEWLINE-separated list of absolute paths, not JSON - " +
                   "it starts with a bracket. Send one path per line. A JSON literal is not " +
                   "refused by the path layer: it is resolved against the server's working " +
                   "directory and becomes a path that cannot exist.";

        foreach (var line in value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries |
                                                       StringSplitOptions.TrimEntries))
        {
            if (line.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
                return $"`{parameterName}` contains a character no path may hold, in '{line}'. " +
                       "Send one absolute path per line, unquoted.";

            if (!Path.IsPathRooted(line))
                return $"`{parameterName}` needs ABSOLUTE paths and '{line}' is relative. It " +
                       "would be resolved against the server's working directory, which is not " +
                       "yours. Quotes around a path make it relative too - send it bare.";
        }

        return null;
    }

    /// <summary>
    /// Close the project, list the test VI in it, strip whatever LabVIEW adopted, re-open.
    ///
    /// THE ORDER IS THE WHOLE POINT. LabVIEW's close SAVES its own copy of the project over the
    /// file, so a `.lvproj` edited while the IDE holds it open is silently reverted by the next
    /// close - measured with a marker item, gone afterwards. Closing first is what makes the edit
    /// stick, and re-opening leaves the user where they were.
    ///
    /// Failure here is REPORTED, NOT FATAL: the tests exist and run whether or not the project
    /// lists them, so a project that could not be edited must not turn a green suite into a failed
    /// call. It comes back as its own step with `ok: false` and says what to do by hand.
    /// </summary>
    /// <param name="reopen">
    /// Open the project again after the entry is written. TRUE for the suite RUNNER, which the
    /// caller is about to execute and which needs its classes linked; FALSE for a generator,
    /// because the next generation must run with no project active.
    ///
    /// IT USED TO BE UNCONDITIONAL, AND THAT LEFT EVERY CALLER IN THE WRONG STATE. Measured
    /// 2026-09-07 on a five-suite cold build: `lvai_generate_class_test` ends by re-opening the
    /// project, so the NEXT call's generation ran with one active - the documented VICD /
    /// `Error 7, Bad Linkage` condition. The agent doing that build had to insert four
    /// `lvai_close_active_project` calls nothing asked it for, and each reported
    /// `nothingToClose: true, errorCode 1055` in this step, because this step closes at its own
    /// start. Nothing failed and NO TOOL WARNED; trusting the sequence would have generated four
    /// of five suites under an open project.
    /// </param>
    /// <summary>
    /// The generate step of a DIRECT route, where the test is converted while its seed constants
    /// are still `path`s wired into class inputs - so lvai_generate_vi's own gate reads `execState`
    /// 0 and answers `ok: false` by design, and the seeds step two steps later makes it the class.
    /// Measured 2026-09-25 as a finding: a test agent read that sub-answer as a failure the tool
    /// had swallowed. The answer is left whole; the step says why it looks like this, and that the
    /// verdict is the `execState` step after the seeds.
    /// </summary>
    internal static JsonObject GenerateStepBeforeSeeds(JsonNode? answer)
    {
        var step = new JsonObject { ["step"] = "generate", ["answer"] = answer };
        if (answer is JsonObject inner && inner["failedAtStep"]?.GetValue<string>() == "execState")
        {
            step["notExecutableYetIsExpected"] = true;
            step["note"] = "`ok: false` at execState is EXPECTED here: the seed constants are still " +
                           "paths wired into class inputs until the seeds step replaces them. The " +
                           "verdict is the execState step after the seeds, not this one.";
            // THE GENERATOR'S OWN TEXT IS MOVED ASIDE, not left beside that note. It explains a
            // broken VI by wire types, which is right in general and wrong here, and the sixth
            // TypedefAfterGDevCon build read it as the finding (2026-09-25).
            foreach (var key in new[] { "note", "hint" })
                if (inner[key] is { } text)
                {
                    inner.Remove(key);
                    inner[$"{key}BeforeSeeds"] = text;
                }
        }
        return step;
    }

    /// <summary>
    /// One constant a generated test wires into a subVI terminal: the callee, the node's VI Name
    /// as LabVIEW reports it, the terminal, and the constant's block diagram label.
    /// </summary>
    internal sealed record TypedefCandidate(string CalleeVi, string SubViName, string Terminal,
                                            string ConstantLabel);

    /// <summary>An AIXML Call target as the node's `VI Name` reads it: `X.lvclass\3AY.vi` -> `X.lvclass:Y.vi`.</summary>
    internal static string ViNameOf(string aixmlTarget) =>
        aixmlTarget.Replace("\\3A", ":", StringComparison.Ordinal);

    /// <summary>
    /// BINDS EVERY GENERATED CONSTANT THAT FEEDS A TYPEDEF TERMINAL, so the test has no coercion dot.
    ///
    /// WHY THE GENERATORS DO THIS THEMSELVES. AIXML has no spelling for a typedef constant -
    /// measured 2026-09-25, thirteen spellings with the `.ctl` loaded, every one refused - so a
    /// round trip over a typedef field wrote a bare cluster into `Write Config`, which ran, passed
    /// and wore a coercion dot that only lvai_coercion_dots saw. The repair
    /// (lvai_bind_typedef_constants) was in neither test agent's roster, so the agent that built the
    /// TypedefAfterGDevCon suite could only report the dot. Doing it here means it cannot be missed.
    ///
    /// WHICH CONSTANTS: only those whose callee's pane control of that name IS a typedef, read
    /// through VI Server from the callee (one read per callee). The bind itself derives the `.ctl`
    /// from the terminal, so no path is passed. Needs an ACTIVE project - the direct routes call
    /// this while the class's project is still open.
    ///
    /// REPORTED, NOT GATED. The value is right either way and the suite runs either way; the same
    /// move on `wiringLost` was retracted after it suppressed correct steps. `stillCoerced` is
    /// filtered to the bound terminals, because a Caraya assertion's Variant inputs always wear a
    /// dot and that is not this step's business.
    /// </summary>
    internal async Task<JsonObject> BindTypedefConstantsStepAsync(
        string testViPath, IReadOnlyList<TypedefCandidate> candidates, int timeoutSeconds,
        CancellationToken ct)
    {
        var step = new JsonObject { ["step"] = "typedefConstants" };
        var typedefs = new TypedefTools(connection);
        var panes = new Dictionary<string, IReadOnlyDictionary<string, string>?>(
            StringComparer.OrdinalIgnoreCase);
        var toBind = new List<TypedefCandidate>();
        var unreadable = new List<string>();
        foreach (var candidate in candidates)
        {
            if (!panes.TryGetValue(candidate.CalleeVi, out var pane))
                panes[candidate.CalleeVi] = pane =
                    await typedefs.PaneTypedefsAsync(candidate.CalleeVi, timeoutSeconds, ct);
            if (pane is null) unreadable.Add(Path.GetFileName(candidate.CalleeVi));
            else if (pane.ContainsKey(candidate.Terminal) && !candidate.Terminal.Contains(',')
                     && !candidate.ConstantLabel.Contains(','))
                toBind.Add(candidate);
        }

        if (unreadable.Count > 0)
            step["calleesNotReadable"] = new JsonArray([.. unreadable.Distinct().Select(n => (JsonNode)n)]);
        if (toBind.Count == 0)
        {
            step["bound"] = 0;
            step["note"] = unreadable.Count > 0
                ? "Whether a callee's terminal is a typedef could not be read for the callees " +
                  "listed, so nothing was bound. Run lvai_coercion_dots on the test."
                : "No generated constant feeds a typedef terminal - nothing to bind.";
            return step;
        }

        var replaced = 0;
        var still = new JsonArray();
        var calls = new JsonArray();
        foreach (var group in toBind.GroupBy(c => c.SubViName, StringComparer.Ordinal))
        {
            var answer = await typedefs.BindTypedefConstantsAsync(
                testViPath, group.Key,
                string.Join(",", group.Select(c => c.Terminal)),
                string.Join(",", group.Select(c => c.ConstantLabel)),
                helperViPath: null, helperAixmlPath: null, regenerateHelper: false,
                timeoutSeconds, ct: ct);
            var parsed = Read(answer) as JsonObject;
            replaced += parsed?["replaced"]?.GetValue<int>() ?? 0;
            foreach (var entry in (parsed?["stillCoerced"] as JsonArray ?? []).Select(e => e?.ToString() ?? ""))
                if (entry.StartsWith(group.Key, StringComparison.Ordinal) &&
                    group.Any(c => entry.EndsWith("/ " + c.Terminal, StringComparison.Ordinal)))
                    still.Add(entry);
            calls.Add(new JsonObject
            {
                ["subVi"] = group.Key,
                ["constants"] = new JsonArray([.. group.Select(c => (JsonNode)c.ConstantLabel)]),
                ["replaced"] = parsed?["replaced"]?.DeepClone(),
                ["failed"] = parsed?["failed"]?.DeepClone(),
                ["hint"] = parsed?["hint"]?.DeepClone(),
            });
        }

        step["ok"] = replaced == toBind.Count && still.Count == 0;
        step["bound"] = replaced;
        step["asked"] = toBind.Count;
        step["stillCoerced"] = still;
        step["calls"] = calls;
        step["note"] = still.Count == 0 && replaced == toBind.Count
            ? $"{replaced} constant(s) now carry the typedef their terminal expects - no coercion dot " +
              "on them. The dots on Caraya's Variant inputs are the ordinary conversion into a Variant."
            : "Not every typedef constant was bound - read calls. The test still runs and asserts the " +
              "right value; only the dot remains. lvai_bind_typedef_constants repairs it by hand.";
        return step;
    }

    /// <summary>
    /// Release the project a test generator's direct route opened: its `closeProject` step. ON
    /// PYLABVIEW that route opened nothing, so LabVIEW's active project is closed only when it IS
    /// <paramref name="project"/> - see <see cref="KeepActiveProjectReason"/>.
    /// </summary>
    internal async Task<JsonObject> ReleaseProjectAsync(string project, int timeoutSeconds,
                                                        CancellationToken ct)
    {
        if (LeaveProjectOpen.Value)
            return new JsonObject
            {
                ["step"] = "closeProject", ["skipped"] = true,
                ["reason"] = "leaveProjectOpen: the caller owns project state.",
            };
        if (await KeepActiveProjectAsync(project, timeoutSeconds, ct) is { } keep)
            return new JsonObject { ["step"] = "closeProject", ["skipped"] = true, ["reason"] = keep };
        var closed = await new CloseTools(connection).CloseActiveProjectAsync(
            projectPath: project, timeoutSeconds: timeoutSeconds, ct: ct);
        return new JsonObject { ["step"] = "closeProject", ["answer"] = Read(closed) };
    }

    /// <summary>
    /// <see cref="KeepActiveProjectReason"/> with LabVIEW asked which project is active - only on
    /// pylabview, so the grpc routes pay nothing.
    /// </summary>
    private async Task<string?> KeepActiveProjectAsync(string project, int timeoutSeconds,
                                                      CancellationToken ct)
    {
        var backend = AixmlBackend.InEffect;
        if (backend != AixmlBackend.PyLabview) return null;
        var (active, _, activePath) = await new ActionTools(connection)
            .ProjectIsActiveAsync(timeoutSeconds, ct, AixmlBackend.PyLabview);
        return KeepActiveProjectReason(backend, active, activePath, project);
    }

    /// <summary>
    /// Why the active project must be LEFT OPEN, or null when closing it is this route's business.
    ///
    /// THE DIRECT ROUTES CLOSE "THE ACTIVE PROJECT", and on grpc that is the one they opened. ON
    /// PYLABVIEW THEY OPEN NOTHING - the composer finds the subject, the class and the setup VIs by
    /// FILE (2026-10-11) - so the same close, run over ActiveX, closed whatever project LabVIEW
    /// had active: another agent's, the user's. Found 2026-10-12 while preparing a pylabview
    /// acceptance run on a LabVIEW shared with other agents, where closing a project is forbidden.
    /// So on pylabview the close runs only when the active project IS the one this call lists the
    /// test in - then LabVIEW holds it and a file edit would be lost on its next save. Anything
    /// else - another project, none, a check that could not run - is left alone, and the listing
    /// is a file edit with LabVIEW uninvolved.
    /// </summary>
    internal static string? KeepActiveProjectReason(string? backend, bool? active, string? activePath,
                                                    string project)
    {
        if (backend != AixmlBackend.PyLabview) return null;
        if (active is true && activePath is { Length: > 0 } &&
            string.Equals(SafeFullPath(activePath), SafeFullPath(project), StringComparison.OrdinalIgnoreCase))
            return null;
        return active switch
        {
            true => $"pylabview backend: nothing was opened, and LabVIEW's active project is " +
                    $"'{(activePath is { Length: > 0 } ? activePath : "(path not reported)")}', not " +
                    "this one - it is not this call's to close.",
            false => "pylabview backend: nothing was opened and no project is active - nothing to close.",
            null => "pylabview backend: nothing was opened, and which project LabVIEW has active " +
                    "could not be read - left alone rather than closing an unknown one.",
        };

        static string SafeFullPath(string path)
        {
            try { return Path.GetFullPath(path); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
            { return path; }
        }
    }

    internal async Task<JsonObject> ListInProjectAsync(
        string projectPath, string folderName, IReadOnlyList<string> viPaths, int timeoutSeconds,
        CancellationToken ct, bool reopen = true, bool moveTargetLevel = false)
    {
        // THE LISTING IS A FILE EDIT WITH THE PROJECT CLOSED, so under leaveProjectOpen it is not
        // made at all - half a listing (edit while LabVIEW holds the project) is lost on its save.
        if (LeaveProjectOpen.Value)
            return DeferredListing(projectPath, folderName, viPaths);
        var step = new JsonObject { ["step"] = "projectEntry", ["projectPath"] = projectPath };
        try
        {
            // READ WHAT IS LISTED BEFORE THE CLOSE. LabVIEW's close saves its own copy of the
            // project over the file and drops VI items it never had in memory, so the PREVIOUS
            // call's suite is gone by the time this one writes. Measured 2026-08-29: five suites
            // generated one call at a time left a single test listed, and the other five VIs had
            // to be put in by hand. `AddClassToProject` has re-asserted class entries for this
            // same reason since 2026-08-28; this route did not, and that is half of the defect.
            var listedBefore = LvClass.ListedVis(projectPath);

            // ON PYLABVIEW ONLY THIS PROJECT IS CLOSED, never whatever else is active - see
            // KeepActiveProjectReason.
            if (await KeepActiveProjectAsync(projectPath, timeoutSeconds, ct) is { } keep)
            {
                step["closed"] = null;
                step["closeSkipped"] = keep;
            }
            else
            {
                var closed = await new CloseTools(connection)
                    .CloseActiveProjectAsync(null, null, false, timeoutSeconds: timeoutSeconds, ct: ct);
                step["closed"] = Read(closed);
            }

            // A VI THAT IS NOT ON DISK IS REFUSED RATHER THAN LISTED. It used to be added, counted
            // in `added`, and then swept straight back out by the tidy pass's dangling check - so
            // naming a runner in `alsoListInProject` before that runner had been generated gave
            // `ok: true` and an empty tree. That is the other half of the defect, and the half
            // that made it silent.
            var wanted = viPaths
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var notOnDisk = wanted.Where(vi => !File.Exists(vi)).ToList();
            var entries = wanted
                .Where(File.Exists)
                .Select(vi => (Name: Path.GetFileName(vi),
                               Url: LvClass.RelativeUrl(projectPath, vi)))
                .ToList();

            // MOVE WHAT THIS VERY CLOSE ADOPTED, before anything is added. LabVIEW's save drops a
            // VI it has open at TARGET level, and AddVisToProject then declines to list the file a
            // second time - so every test generated with the project open landed outside the
            // folder, measured 2026-09-25 on every direct-route run. `JustAdopted` picks only the
            // entries the save made: asked for, NOT listed before the close, at target level after
            // it. A VI the user put anywhere - including at target level - was listed before and
            // stays where it is.
            // `moveTargetLevel` - the explicit listing tool - moves a requested VI out of target
            // level whoever put it there: the caller named the VI AND the folder.
            // AT TARGET LEVEL NOTHING IS MOVED: an entry LabVIEW's save made there is already where
            // the caller asked for it.
            var adopted = folderName.Length == 0
                ? []
                : JustAdopted(entries.Select(e => e.Name),
                              moveTargetLevel ? [] : listedBefore.Select(v => v.Name),
                              LvClass.ListedViPlaces(projectPath));
            var moved = LvClass.RemoveTargetLevelVis(projectPath, adopted);

            // RESTORE, ADD, THEN TIDY - in that order. Tidy last is what makes the pass safe: it
            // can only ever remove an entry whose file is missing or which points into one of our
            // temp trees, and nothing written above is either. AddVisToProject is idempotent, so
            // an entry that survived the close costs nothing.
            // A VI MOVED ABOVE IS NOT RESTORED: it was listed before the close only at target
            // level, and putting that entry "back" into the folder would count a requested move as
            // the close clobbering the file - measured on the explicit tool's first live run.
            var restored = LvClass.AddVisToProject(projectPath, folderName,
                [.. listedBefore.Where(v => !moved.Contains(v.Name, StringComparer.OrdinalIgnoreCase))]);
            var added = entries.Count > 0
                ? LvClass.AddVisToProject(projectPath, folderName, entries)
                : 0;

            var (projectText, projectStyle) = LvTextFile.Read(projectPath);
            var (tidied, removed, strayNames) = ClassTools.StripHelperItems(projectText, projectPath);
            if (removed > 0) await LvTextFile.WriteAsync(projectPath, tidied, projectStyle, ct);

            // AND NO FILE LISTED TWICE, whoever wrote the second entry: that project answers
            // `Error 74` on the next open. AddVisToProject never adds one; this repairs one made
            // by hand or by an earlier run.
            var duplicates = LvClass.RemoveDuplicateViEntries(projectPath);

            // VERIFY FROM THE FILE, NOT FROM THE COUNT. `added` says what was written; this says
            // what survived, and the two differ whenever the tidy pass fires.
            var listedNow = LvClass.ListedVis(projectPath)
                .Select(v => v.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var notListed = entries
                .Select(e => e.Name)
                .Where(name => !listedNow.Contains(name))
                .ToList();

            // AND WHERE IT IS, not only that it is somewhere. See `ListedElsewhere`.
            var elsewhere = ListedElsewhere(
                entries.Select(e => e.Name), LvClass.ListedViPlaces(projectPath), folderName);

            var reopened = reopen
                ? Read(await new ActionTools(connection).OpenFileAsync(
                      null, null, projectPath, Path.GetFileName(projectPath), true,
                      timeoutSeconds, ct: ct))
                : null;

            step["ok"] = notOnDisk.Count == 0 && notListed.Count == 0;
            step["projectLeftOpen"] = reopen;
            step["added"] = added;
            step["restored"] = restored;
            step["folder"] = folderName;
            step["targetLevel"] = folderName.Length == 0;
            // THE REQUESTED FOLDER, AS A FIELD RATHER THAN A SENTENCE. Measured 2026-09-15 on the
            // WeighBridge build: two calls with identical arguments (`testFolderName: "Tests"`)
            // produced two different layouts - one runner under `Tests`, the other left at target
            // level, because LabVIEW's save had already adopted it there and this step declines to
            // list it twice. Both answered `ok: true`, and the only field that disagreed was
            // `added: 0` sitting beside a populated `listed`, which reads as "already fine".
            // The note below has always SAID it; a caller comparing two runs was left diffing
            // prose. `ok` is deliberately NOT gated on this - the same move was made on
            // `wiringLost` and retracted a day later after it suppressed the caller's own steps on
            // correct diagrams, costing two agents ~135 s each. Report it; do not decide with it.
            step["inRequestedFolder"] = elsewhere.Count == 0;
            step["movedIntoFolder"] = new JsonArray([.. moved.Select(v => (JsonNode)v)]);
            // `url` names the FIRST entry only - kept for the single-VI callers that read it - and
            // `urls` names every one: with two VIs the answer used to show one URL for two listings,
            // reported by the third Web Browser acceptance build 2026-10-02.
            step["url"] = entries.Count > 0 ? entries[0].Url : null;
            step["urls"] = new JsonArray([.. entries.Select(e => (JsonNode?)e.Url)]);
            step["listed"] = new JsonArray([.. entries.Select(e => (JsonNode)e.Name)]);
            step["straysRemoved"] = removed;
            step["straysRemovedNames"] = new JsonArray([.. strayNames.Select(v => (JsonNode)v)]);
            step["duplicateEntriesRemoved"] = new JsonArray([.. duplicates.Select(v => (JsonNode)v)]);
            step["reopened"] = reopened;
            if (notOnDisk.Count > 0)
                step["notOnDisk"] = new JsonArray([.. notOnDisk.Select(v => (JsonNode)v)]);
            if (notListed.Count > 0)
                step["notListed"] = new JsonArray([.. notListed.Select(v => (JsonNode)v)]);
            if (elsewhere.Count > 0)
                step["listedElsewhere"] = new JsonArray([.. elsewhere.Select(e => (JsonNode)
                    new JsonObject { ["name"] = e.Name, ["folder"] = e.Folder })]);

            var note = new List<string>();
            if (notOnDisk.Count > 0)
                note.Add("NOT LISTED, because no file exists at that path: " +
                         string.Join(", ", notOnDisk.Select(v => $"'{v}'")) +
                         ". Generate the VI first, then name it in `alsoListInProject` - a path " +
                         "listed ahead of its file is removed again by the tidy pass.");
            if (notListed.Count > 0)
                note.Add("WRITTEN AND THEN REMOVED AGAIN: " +
                         string.Join(", ", notListed.Select(v => $"'{v}'")) +
                         ". The tidy pass took them back out; list them by hand with the project " +
                         "CLOSED, because LabVIEW's close saves over the file.");
            if (added > 0) note.Add(folderName.Length == 0 ? "Listed at target level." : $"Listed under '{folderName}'.");
            else if (notOnDisk.Count == 0 && notListed.Count == 0)
                note.Add("Already listed; nothing added.");
            if (moved.Count > 0)
                note.Add(moveTargetLevel
                    ? $"{moved.Count} of them sat at target level " +
                      $"({string.Join(", ", moved.Select(v => $"'{v}'"))}) - moved into " +
                      $"'{folderName}' as asked, rather than listed a second time."
                    : $"{moved.Count} of them LabVIEW's own save had just adopted at target " +
                      $"level ({string.Join(", ", moved.Select(v => $"'{v}'"))}) - moved into " +
                      $"'{folderName}', because they were not in the project before this call.");
            var unmatched = adopted.Except(moved, StringComparer.OrdinalIgnoreCase).ToList();
            if (unmatched.Count > 0)
                note.Add("LabVIEW's save had just adopted " +
                         string.Join(", ", unmatched.Select(v => $"'{v}'")) + " at target level, " +
                         "but its line in the .lvproj did not read as one self-closing item, so it " +
                         "was left rather than edited by guesswork.");
            var chosen = elsewhere.Where(e => !unmatched.Contains(e.Name,
                                                                  StringComparer.OrdinalIgnoreCase))
                                  .ToList();
            if (chosen.Count > 0)
                note.Add((folderName.Length == 0 ? "BUT NOT AT TARGET LEVEL: " : "BUT NOT UNDER '" + folderName + "': ") +
                         string.Join(", ", chosen.Select(e => $"'{e.Name}' is in {e.Folder}")) +
                         ". Left there deliberately - only an entry THIS call's own save created " +
                         "at target level is moved, and this one was in the project before the " +
                         "call or sits inside another item, so the place is someone's choice or " +
                         "an earlier run's. Listing it twice would give the project two items for " +
                         "one file, and an item inside a class or a library is owned by it. It is " +
                         "findable and it runs; move it in the Project Explorer if the folder " +
                         "matters.");
            if (restored > 0)
                note.Add($"{restored} entry/entries LabVIEW's close had deleted from the .lvproj " +
                         "were put back - anything above 0 means the close clobbered the file, " +
                         "which is a known and unexplained behaviour.");
            if (duplicates.Count > 0)
                note.Add($"{duplicates.Count} entry/entries listed a file a second time and were " +
                         "removed - a project listing one file twice answers Error 74 on open: " +
                         string.Join(", ", duplicates.Select(v => $"'{v}'")) + ".");
            if (removed > 0)
                // EACH ITEM WITH ITS REASON, as StripHelperItems names it. This said "a socket out of
                // user.lib\LV_MCP" for every stray until 2026-11-01, when the item was the entry of
                // a test VI an agent had deleted (the pump-station cold build).
                note.Add($"{removed} stray item(s) removed: " + string.Join("; ", strayNames) + ".");
            step["note"] = string.Join(" ", note);
            return step;
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException
                                        or System.Xml.XmlException
                                        or UnauthorizedAccessException)
        {
            step["ok"] = false;
            step["note"] = "The VIs exist and are sound, but the project could not be " +
                           $"edited: {failure.Message}. List " +
                           string.Join(", ", viPaths.Select(v => $"'{Path.GetFileName(v)}'")) +
                           " by hand - and do it with the project CLOSED, because LabVIEW's close " +
                           "saves over the file.";
            return step;
        }
    }

    /// <summary>
    /// Which of the VIs we asked for were put at target level BY THIS CALL'S OWN CLOSE, and may
    /// therefore be moved into the requested folder without overriding anyone's choice.
    ///
    /// THE DISCRIMINATOR IS TIME, NOT PLACE. LabVIEW's save adopts a VI it has open and drops it
    /// at target level; a user may equally have put one there on purpose. What separates the two
    /// is whether the project listed the VI BEFORE the close - which ListInProjectAsync reads
    /// anyway, to put back what the close deletes. Not listed before and at target level after
    /// means the save made the entry, so moving it changes nothing anybody chose. Measured
    /// 2026-09-25: the direct test routes generate with the project open, and every one of their
    /// tests landed at target level while `testFolderName` said `Tests`.
    ///
    /// Target level ONLY: a VI found inside a class or library is owned by that item, and one in a
    /// folder was put there by something other than an adopting save.
    /// </summary>
    internal static List<string> JustAdopted(
        IEnumerable<string> asked, IEnumerable<string> listedBefore,
        IReadOnlyList<(string Name, string Url, string Folder)> placesAfter)
    {
        var before = listedBefore.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var atTarget = placesAfter.Where(p => p.Folder.Length == 0)
                                  .Select(p => p.Name)
                                  .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. asked.Where(name => !before.Contains(name) && atTarget.Contains(name))
                        .Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Which of the VIs we asked for are listed somewhere OTHER than the folder we asked for, and
    /// where each one actually sits.
    ///
    /// THE DEFECT THIS ANSWERS, measured 2026-09-03 and reproduced by two agents independently
    /// (<c>docs/class-method-tooling.md</c> D2): both Caraya runners sat at TARGET level while the
    /// step reported <c>added: 0</c> and <c>"Already listed; nothing added."</c> Every word of that
    /// was true and it reads as "the folder is correct". The cause is LabVIEW's own save adopting a
    /// VI it has open and dropping it at target level, and <c>AddVisToProject</c> then correctly
    /// declining to list the same file twice.
    ///
    /// IT REPORTS, and <c>ok</c> does not turn on it. The one case that IS moved is decided before
    /// this runs, by <see cref="JustAdopted"/> - an entry the close's own save created - so what
    /// this still reports is a place that predates the call: moving that would be a change to the
    /// user's project nobody asked for, and an item inside a class or a library is owned by that
    /// item. The VI is findable and it runs, so this is information, not a verdict. Same rule as
    /// <c>wiringLost</c>, which gated <c>ok</c> for one day and was wrong every time it fired.
    ///
    /// A folder chain that ENDS in the wanted name counts as the right place: the folder the caller
    /// asked for may itself be nested, and <c>AddVisToProject</c> finds it by name at any depth.
    /// </summary>
    internal static List<(string Name, string Folder)> ListedElsewhere(
        IEnumerable<string> names,
        IReadOnlyList<(string Name, string Url, string Folder)> places,
        string folderName)
    {
        var found = new List<(string, string)>();
        foreach (var name in names)
        {
            var place = places.FirstOrDefault(
                p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (place.Name is not { Length: > 0 }) continue;

            var leaf = place.Folder.Split('/')[^1];
            if (string.Equals(leaf, folderName, StringComparison.OrdinalIgnoreCase)) continue;

            found.Add((place.Name,
                       place.Folder.Length > 0 ? $"'{place.Folder}'" : "the target itself"));
        }
        return found;
    }

    /// <summary>
    /// A field's type, read off its Write accessor's own export. Authoritative where a convention
    /// would be a guess: the accessor's data control carries exactly the type the private data
    /// cluster declares, including the int width.
    /// </summary>
    internal async Task<(string? Type, string Note)> FieldTypeAsync(
        string writeAccessor, string field, int timeoutSeconds, CancellationToken ct)
    {
        var export = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "classtest",
            Path.ChangeExtension(Path.GetFileName(writeAccessor), ".type.xml"));
        Directory.CreateDirectory(Path.GetDirectoryName(export)!);
        try
        {
            var answer = await new AixmlTools(connection).ConvertViToAixmlAsync(
                writeAccessor, export, returnContent: true, maxContentChars: 0, timeoutSeconds,
                refresh: true, ct: ct);
            if (Read(answer) is not JsonObject o || o["xml"]?.GetValue<string>() is not { } xml)
                return (null, "The accessor could not be exported.");

            // PARSED, NOT MATCHED. This was a regex requiring `type=` to follow `_name=` with
            // no `>` between them, and it broke on the first class whose field was itself an
            // error cluster: measured 2026-09-03, `fieldTypeUnknown` for a Control that was
            // plainly in the export under exactly that name. Attribute order is not promised and
            // a `description` may legitimately contain `>`, so the shape of the answer was never
            // safe to assume. An XML document has none of those hazards.
            System.Xml.Linq.XElement root;
            try { root = System.Xml.Linq.XElement.Parse(xml); }
            catch (System.Xml.XmlException bad)
            {
                return (null, $"Its export did not parse: {bad.Message}.");
            }

            return FieldTypeFromExport(root, field);
        }
        finally
        {
            try { File.Delete(export); }
            catch (Exception failure) when (failure is IOException
                                            or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// The field's type out of its Write accessor's export: the Control named after the field, or
    /// - when there is none - the accessor's ONE data input, the Control that is neither the class
    /// wire nor the error cluster.
    ///
    /// WHY THE FALLBACK. NI's wizard names the data terminal after the TYPEDEF when the field is
    /// bound to one: the field `Config`, bound to `Channel Config.ctl`, gets `Write Config.vi` with
    /// a terminal called `Channel Config`. Measured 2026-09-25 on the second TypedefAfterGDevCon
    /// build - the lookup by field name answered `fieldTypeUnknown` and the test agent had to pass
    /// `type` by hand, while the direct route's DirectAccessorCall already found the same terminal
    /// by type. A Write accessor has exactly one data input by construction; two candidates are
    /// refused rather than guessed between.
    /// </summary>
    internal static (string? Type, string Note) FieldTypeFromExport(System.Xml.Linq.XElement root,
                                                                   string field)
    {
        var controls = root.Elements()
            .Where(e => e.Name.LocalName is "Control" or "Indicator")
            .ToList();
        var named = controls.FirstOrDefault(e =>
            string.Equals((string?)e.Attribute("_name"), field, StringComparison.Ordinal));
        if (named is not null)
            return named.Attribute("type") is { } type
                ? (type.Value, "")
                : (null, $"'{field}' is in the export but has no `type` attribute.");

        var data = controls
            .Where(e => e.Name.LocalName == "Control")
            .Where(e => !((string?)e.Attribute("type") ?? "").StartsWith("ref{UDClassInst}",
                                                                        StringComparison.Ordinal))
            .Where(e => !ConnectorPane.IsErrorIn((string?)e.Attribute("_name") ?? ""))
            .Where(e => e.Attribute("type") is not null)
            .ToList();
        if (data.Count == 1)
            return ((string)data[0].Attribute("type")!,
                    $"read off the accessor's one data input '{(string?)data[0].Attribute("_name")}', " +
                    "which is named after the typedef the field is bound to.");

        var present = string.Join(", ", controls.Select(e => (string?)e.Attribute("_name")));
        return (null, data.Count == 0
            ? $"Its export has no Control named '{field}' and no data input. It carries: {present}."
            : $"Its export has no Control named '{field}', and {data.Count} data inputs to choose " +
              $"from. It carries: {present}.");
    }

    /// <summary>Where a socket has to live to resolve as a Call target by its bare name: a plain
    /// folder under a LabVIEW symbolic root. Same folder lvai_placeholder_subvi uses.</summary>
    internal static string? SocketDirectory()
    {
        try
        {
            var root = PlaceholderTools.UserLibFolder();
            if (root is null) return null;
            Directory.CreateDirectory(root);
            return root;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <param name="DefaultOnly">
    /// The case is `expectDefault`: read the field off a FRESH object and assert <paramref name="Value"/>,
    /// with no Write. Before 2026-09-25 a default could only be asserted through
    /// lvai_generate_method_test's `expectOutput` on the Read accessor, in a VI of its own - measured
    /// on the second TypedefAfterGDevCon build, where `Gain` defaults to 1.
    /// </param>
    internal sealed record ClassCaseRequest(string Field, string Value, string? Label, string? Type,
                                            bool DefaultOnly = false)
    {
        /// <summary>Every key a case may carry. Anything else is refused by name.</summary>
        private static readonly HashSet<string> CaseKeys =
            new(StringComparer.Ordinal) { "field", "value", "label", "type", "expectDefault" };

        /// <summary>Every value here is a string; the round trip has nothing structural in it.</summary>
        private static readonly Dictionary<string, JsonValueKind> Kinds = new(StringComparer.Ordinal)
        {
            ["field"] = JsonValueKind.String,
            ["value"] = JsonValueKind.String,
            ["label"] = JsonValueKind.String,
            ["type"] = JsonValueKind.String,
            ["expectDefault"] = JsonValueKind.String,
        };

        public static List<ClassCaseRequest> ParseAll(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new ArgumentException("casesJson is empty; a test needs at least one field.");

            JsonNode? parsed;
            try { parsed = JsonNode.Parse(json); }
            catch (System.Text.Json.JsonException bad)
            { throw new ArgumentException($"casesJson is not JSON: {bad.Message}"); }

            if (parsed is not JsonArray array || array.Count == 0)
                throw new ArgumentException(
                    "casesJson must be a non-empty JSON array, e.g. " +
                    "[{\"field\":\"Hersteller\",\"value\":\"Fluke\"}].");

            var cases = array.Select((entry, i) =>
            {
                if (entry is not JsonObject o)
                    throw new ArgumentException($"casesJson[{i}] is not an object.");

                RejectUnknownCaseKeys(o, i, CaseKeys,
                    "This tool does ONE ROUND TRIP per field - write \"value\" into \"field\", " +
                    "read it back, assert they match - or reads a fresh object's DEFAULT with " +
                    "\"expectDefault\", so there is nothing to give it beyond the field, the " +
                    "value or default, an optional \"type\" and an optional \"label\". A value " +
                    "the class should hold AFTER some method ran is lvai_generate_method_test's " +
                    "\"expectFieldValue\", not a case key here.");
                RejectWrongCaseValueKinds(o, i, Kinds);

                var field = o["field"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(field))
                    throw new ArgumentException($"casesJson[{i}] has no \"field\".");

                var value = o["value"]?.ToString();
                var expectDefault = o["expectDefault"]?.GetValue<string>();
                if (value is not null && expectDefault is not null)
                    throw new ArgumentException(
                        $"casesJson[{i}] gives both \"value\" and \"expectDefault\". A round trip " +
                        "WRITES value and reads it back; a default case writes nothing and reads a " +
                        "fresh object. Give the same field twice, one case of each, to test both.");
                if (value is null && expectDefault is null)
                    throw new ArgumentException(
                        $"casesJson[{i}] has no \"value\". A round trip writes something and reads " +
                        "it back; there is nothing to assert without it. To assert a fresh " +
                        "object's DEFAULT instead, pass \"expectDefault\".");

                return new ClassCaseRequest(field, value ?? expectDefault!, o["label"]?.GetValue<string>(),
                                            o["type"]?.GetValue<string>(), expectDefault is not null);
            }).ToList();

            if (cases.GroupBy(c => (Field: c.Field.ToLowerInvariant(), c.DefaultOnly))
                     .FirstOrDefault(g => g.Count() > 1) is { } twice)
                throw new ArgumentException(
                    $"'{twice.First().Field}' appears {twice.Count()} times in casesJson as a " +
                    (twice.Key.DefaultOnly ? "default case" : "round trip") + ". One of each per " +
                    "field - two would need two socket pairs with the same accessor, and the swap " +
                    "matches by name.");

            return cases;
        }
    }

    // ------------------------------------------------------------------ class round trips

    /// <summary>Socket pane, cloned from what NI's accessor wizard produces: pattern 4815 with the
    /// class terminals at 11 and 3, the Write accessor's data input at 10 and the Read accessor's
    /// data output at 2.</summary>
    internal const int AccessorPanePattern = 4815;

    /// <summary>
    /// The AIXML for one socket - a Write socket when <paramref name="dataConIdx"/> is 10 and the
    /// data terminal is a Control, a Read socket when it is 2 and the terminal is an Indicator.
    ///
    /// THE CLASS TERMINALS ARE `path`, NOT the class. AIXML refuses `UDClassInst` outright, and a
    /// path is the one type no private data field uses - which is what keeps the class-source
    /// constant findable among the diagram's objects by its own class name.
    ///
    /// THE DATA TERMINAL IS TYPED TO THE FIELD, and that is not interchangeable with a Variant. A
    /// constant is wired into it while it is still the socket's type, and `Replace` re-types the
    /// wire to the accessor's; a Variant constant meeting a `string` terminal afterwards is a type
    /// conflict LabVIEW will not coerce away.
    /// </summary>
    /// <summary>
    /// Where generated AIXML starts numbering, chosen to sit ABOVE LabVIEW's reserved uid range.
    ///
    /// A uid inside that range costs TWO log lines per object per generation:
    /// <c>panel\HeapObjMapImpl.cpp(226) : DWarn 0xBB613420: trying to override with non-reserved
    /// UID, request: 10 res: 0 max: 42</c>. LabVIEW allocates immediately above the ceiling it
    /// reports, replaces our number with its own, and logs the substitution.
    ///
    /// MEASURED 2026-09-07 as a controlled pair rather than taken on the rule, which is what
    /// <c>docs/labview-crash-signatures.md</c> demands: one socket-shaped VI generated twice,
    /// identical but for the four uid numbers.
    ///
    /// | uids | UID warnings |
    /// |---|---|
    /// | 10, 11, 12, 13 | **4** — one per uid |
    /// | 4200, 4210, 4220, 4230 | **0** |
    ///
    /// It matters because <c>dwarnCount</c> saturates and <c>looksDegraded</c> flips with it, so a
    /// signature we emit ourselves crowds out the ones that mean something. A cold class build
    /// with five test suites logged 24 of these — 60 % of that run's 40 warnings.
    ///
    /// THE UNIT OF THAT 24/40 PAIR IS NOT RECOVERABLE, because NI writes each event on TWO lines
    /// and <c>dwarnCount</c> counted lines until 2026-09-08. If they came from the counter they
    /// are 12 events of 20. The 60 % holds either way, which is what the argument rests on.
    /// The table above is NOT affected: re-measured 2026-09-08 with the same four uids, 4 objects
    /// produced 4 events (8 lines), so "one per uid" was and is an event count. Ceiling: 100
    /// events. See docs/labview-crash-signatures.md, 2026-09-08.
    ///
    /// The helpers under <c>scripts\</c> are deliberately NOT renumbered: they were measured
    /// silent, they are generated once and cached, and the same document warns against
    /// renumbering 39 files on the strength of a rule. This constant covers what the TOOLS emit
    /// on every run, which is what that document names as the part that still costs.
    /// </summary>
    internal const int UidBase = AixmlCheck.SafeUidBase;

    internal static string SocketAixml(string socketName, string dataType, bool write)
    {
        var sb = new StringBuilder();
        sb.Append($"<VI _name=\"{Escape(socketName)}\" description=\"Socket for a class ")
          .Append(write ? "WRITE" : "READ")
          .Append(" accessor\\2C generated by lvai_generate_class_test. NEVER EXECUTED - it exists ")
          .Append("only so that AIXML has a call node it is allowed to create\\2C which LabVIEW's ")
          .Append("own {LV.SubVI} Replace then swaps for the real accessor. The pane is NI's ")
          .Append("accessor layout (4815) with the class terminals stood in for by paths\\2C ")
          .AppendLine("because AIXML refuses a class-typed terminal.\">");

        sb.AppendLine(
            $"  <Control _name=\"obj in\" conIdx=\"11\" connection=\"recommended\" " +
            $"description=\"Stands in for the class input.\" outputs=\"value:{UidBase}.value\" " +
            $"type=\"path\" uid=\"{UidBase}\" uid_parent=\"root\" value=\"\"/>");

        var empty = DefaultFor(dataType);
        if (write)
        {
            // `outputs` IS REQUIRED even though nothing consumes this net. Omitting it answers
            // `Error -2628 ... missing required attribute 'outputs'` with a line and column, which
            // reads like malformed XML and is a missing attribute - measured 2026-08-29.
            sb.AppendLine(
                $"  <Control _name=\"value\" conIdx=\"10\" connection=\"recommended\" " +
                $"description=\"Stands in for the data input.\" outputs=\"value:{UidBase + 10}.value\" " +
                $"type=\"{Escape(dataType)}\" uid=\"{UidBase + 10}\" uid_parent=\"root\" " +
                $"value=\"{EscapeValue(empty)}\"/>");
            sb.AppendLine(
                $"  <Indicator _name=\"obj out\" conIdx=\"3\" connection=\"recommended\" " +
                $"description=\"Stands in for the class output.\" inputs=\"value:{UidBase}.value\" " +
                $"type=\"path\" uid=\"{UidBase + 20}\" uid_parent=\"root\" value=\"\"/>");
        }
        else
        {
            // The data OUTPUT needs a source of its own type; a path cannot feed it.
            sb.AppendLine(
                $"  <Constant _name=\"empty\" outputs=\"value:{UidBase + 10}.value\" " +
                $"type=\"{Escape(dataType)}\" uid=\"{UidBase + 10}\" uid_parent=\"root\" " +
                $"value=\"{EscapeValue(empty)}\"/>");
            sb.AppendLine(
                $"  <Indicator _name=\"obj out\" conIdx=\"3\" connection=\"recommended\" " +
                $"description=\"Stands in for the class output.\" inputs=\"value:{UidBase}.value\" " +
                $"type=\"path\" uid=\"{UidBase + 20}\" uid_parent=\"root\" value=\"\"/>");
            sb.AppendLine(
                $"  <Indicator _name=\"value\" conIdx=\"2\" connection=\"recommended\" " +
                $"description=\"Stands in for the data output.\" inputs=\"value:{UidBase + 10}.value\" " +
                $"type=\"{Escape(dataType)}\" uid=\"{UidBase + 30}\" uid_parent=\"root\" " +
                $"value=\"{EscapeValue(empty)}\"/>");
        }

        sb.AppendLine("</VI>");
        return sb.ToString();
    }

    /// <summary>
    /// The class round-trip test diagram: per case a class-source constant, a write socket, a read
    /// socket and one assertion, with the assertions merged at the end.
    ///
    /// A ROUND TRIP IS THE UNIT, not a single accessor call, because a Read on its own has nothing
    /// to check against and a Write on its own produces nothing observable. Writing a value and
    /// reading it back catches a mis-generated accessor pair, a wrong dispatch and a broken private
    /// data control at once - and the expected value is definitionally what was written, so nothing
    /// has to be invented.
    ///
    /// EVERY CASE GETS ITS OWN SOCKET PAIR AND ITS OWN CLASS CONSTANT, numbered. Matching in
    /// lvai_swap_subvis is by name, so two cases sharing a socket would be indistinguishable and the
    /// wrong accessor would land in the wrong case with no error at all.
    ///
    /// THE CLASS SOURCE IS A CONSTANT AND IT IS NOT OPTIONAL: a dynamic dispatch input is a REQUIRED
    /// terminal, so an unwired one gives `Error 1003, VI is not executable` - after the file
    /// generated and the swap succeeded and the export looked right.
    /// </summary>
    internal static string ClassTestAixml(string testViPath, string className,
                                          IReadOnlyList<ClassCase> cases,
                                          IReadOnlyList<DirectAccessorCall>? direct = null,
                                          bool classSeeds = false)
    {
        var geometry = StationPaneDefault.Read().Pattern is { } pattern
            ? ConnectorPanePatterns.Find(pattern)?.Geometry
            : null;

        var sb = new StringBuilder();
        sb.Append($"<VI _name=\"{Escape(Path.GetFileName(testViPath))}\" description=\"")
          .Append($"Caraya round-trip test for {Escape(className)}\\2C generated by ")
          .Append("lvai_generate_class_test.\\0A\\0AEach case writes a value through the class's ")
          .Append("own Write accessor and reads it back through the Read accessor\\2C both called ")
          .Append(direct is null
              ? "as ORDINARY STATIC SUBVIS. AIXML cannot author a class-typed terminal\\2C so the " +
                "calls were generated against sockets and swapped for the real accessors with " +
                "LabVIEW's own Replace\\2C which re-types the wires."
              : "as ORDINARY STATIC SUBVIS\\2C named directly while the class was open in LabVIEW. " +
                "Each object comes from a class constant.")
          .Append("\\0A\\0AThe error cluster ")
          .AppendLine("carries the FIRST failure only. Read the JUnit report for all of them.\">");

        var uid = UidBase;
        var errorIn = uid++;
        sb.AppendLine(
            $"  <Control _name=\"error in\"{ConIdx(geometry?.ErrorIn)} " +
            "connection=\"required\" description=\"Error cluster in.\" " +
            $"outputs=\"value:{errorIn}.value\" type=\"{ErrorCluster}\" uid=\"{errorIn}\" " +
            "uid_parent=\"root\" value=\"[false,0,]\"/>");

        // THE SUITE NAME IS THE TEST VI'S OWN, not the class's. Caraya puts this string in the
        // report as `<testsuite name="…">`, and deriving it from the class made every test of one
        // class report under the same name - measured 2026-08-29, a five-suite report where three
        // suites were called `Test Netzteil`, two of them inheritance tests seeded with a different
        // class. A report you cannot map back to a file is not much of a report.
        var title = uid++;
        sb.AppendLine(Constant(title, "string",
            Path.GetFileNameWithoutExtension(testViPath), "Label (VI Title)"));

        var define = uid++;
        sb.AppendLine(
            $"  <Call target=\"{DefineTest}\" inputs=\"Label (VI Title):{title}.value," +
            $"register caller level (0):,error in (no error):{errorIn}.value\" " +
            $"outputs=\"Properties.Test:,error out:{define}.error out\" uid=\"{define}\" " +
            "uid_parent=\"root\"/>");

        var assertions = new List<int>();
        for (var index = 0; index < cases.Count; index++)
        {
            var test = cases[index];

            // The class source. Authored as a PATH constant and named, because lvai_swap_subvis
            // finds it by its block diagram label - AIXML's _name becomes that label.
            var seed = uid++;
            sb.AppendLine(SeedConstant(seed, classSeeds, test.SeedClassPath, test.SeedLabel));

            // A DEFAULT CASE writes nothing: the fresh object goes straight into the Read, and the
            // constant is the EXPECTED default rather than a written value.
            var written = uid++;
            sb.AppendLine(Constant(written, test.DataType, ValueFor(test.DataType, test.Value),
                                   test.DefaultOnly ? $"expected {test.Slot}" : $"written {test.Slot}"));

            // THE REAL ACCESSORS on the direct route, the sockets otherwise - same wiring, only the
            // target and the terminal names change. The seed is still a PATH constant either way:
            // AIXML has no class constant, so the converter writes a broken wire into the class
            // input and the {LV.Constant} Replace afterwards is what makes it a class - measured
            // 2026-09-25, eBad after the convert and execState 1 after the Replace.
            var shape = direct?[index];
            var write = uid++;
            var objectIntoRead = test.DefaultOnly ? $"{seed}.value" : $"{write}.obj out";
            if (!test.DefaultOnly)
            {
                sb.AppendLine(shape is null
                ? $"  <Call target=\"{Escape(test.WriteSocket)}\" " +
                  $"inputs=\"obj in:{seed}.value,value:{written}.value\" " +
                  $"outputs=\"obj out:{write}.obj out\" uid=\"{write}\" uid_parent=\"root\"/>"
                : $"  <Call target=\"{Escape(shape.WriteTarget)}\" " +
                  $"inputs=\"{shape.WriteClassIn}:{seed}.value,{shape.WriteData}:{written}.value\" " +
                  $"outputs=\"{shape.WriteClassOut}:{write}.obj out\" uid=\"{write}\" " +
                  "uid_parent=\"root\"/>");
            }

            var read = uid++;
            sb.AppendLine(shape is null
                ? $"  <Call target=\"{Escape(test.ReadSocket)}\" " +
                  $"inputs=\"obj in:{objectIntoRead}\" " +
                  $"outputs=\"value:{read}.value\" uid=\"{read}\" uid_parent=\"root\"/>"
                : $"  <Call target=\"{Escape(shape.ReadTarget)}\" " +
                  $"inputs=\"{shape.ReadClassIn}:{objectIntoRead}\" " +
                  $"outputs=\"{shape.ReadData}:{read}.value\" uid=\"{read}\" uid_parent=\"root\"/>");

            // Expected IS what was written - the constant is reused rather than restated, so the
            // two can never drift apart. For a default case it is the expected default itself.
            var label = uid++;
            sb.AppendLine(Constant(label, "string", test.Label, "Label"));

            var assertion = uid++;
            assertions.Add(assertion);
            sb.AppendLine(
                $"  <Call target=\"{AssertEqual}\" inputs=\"Expected:{written}.value," +
                $"Actual:{read}.value,Register with caller test (F):," +
                $"error in (no error):{define}.error out,Label:{label}.value," +
                "Assert Only? (F):,error code (1):,Execution time (s):\" " +
                $"outputs=\"Properties.Assert:,error out:{assertion}.error out\" " +
                $"uid=\"{assertion}\" uid_parent=\"root\"/>");
        }

        var last = MergeAssertionErrors(sb, ref uid, assertions);

        var errorOut = uid++;
        sb.AppendLine(
            $"  <Indicator _name=\"error out\"{ConIdx(geometry?.ErrorOut)} " +
            "connection=\"recommended\" description=\"Error cluster out. Carries the FIRST failed " +
            "assertion only - the JUnit report carries them all.\" " +
            $"inputs=\"value:{last}\" type=\"{ErrorCluster}\" uid=\"{errorOut}\" " +
            "uid_parent=\"root\" value=\"[false,0,]\"/>");

        sb.AppendLine(TestTools.DiagramComment(uid++));
        sb.AppendLine("</VI>");
        return sb.ToString();
    }

    /// <summary>
    /// An empty value of the given AIXML type, for a socket terminal nothing meaningful feeds.
    ///
    /// AN EMPTY STRING IS NOT UNIVERSALLY LEGAL, which is what makes this a function rather than a
    /// literal. Measured 2026-08-29: `type="string" value=""` validates, and `type="double"
    /// value=""` answers `Error 53 - Unrecognized or unsupported attribute set in Constant with UID
    /// 11`, naming the object rather than the attribute. The three string-typed sockets of a class
    /// therefore generated while the two double-typed ones did not, in the same batch.
    /// </summary>
    /// <summary>
    /// A case's value as AIXML spells it for that type.
    ///
    /// A BOOLEAN IS THE ONE THAT BITES, and it does so SILENTLY. `type="bool" value="TRUE"` is
    /// accepted, generates and runs - and LabVIEW's own export reads the constant back as
    /// `value="false"`, because the format wants lower case. Measured 2026-08-29 on a round trip
    /// that therefore wrote FALSE onto a default-FALSE object and passed while testing nothing.
    /// Nothing anywhere reports it: validation is happy, the run is green, and only reading the
    /// export shows the value that was actually authored.
    ///
    /// Anything unrecognised is passed through untouched, so a genuinely wrong value still fails
    /// at validation rather than being quietly reinterpreted here.
    /// </summary>
    internal static string ValueFor(string type, string value)
    {
        if (!type.StartsWith("bool", StringComparison.Ordinal)) return value;
        return value.Trim().ToLowerInvariant() switch
        {
            "true" or "t" or "1" or "yes" => "true",
            "false" or "f" or "0" or "no" => "false",
            _ => value,
        };
    }

    /// <summary>
    /// An empty value literal for any AIXML type, COMPOUND TYPES INCLUDED.
    ///
    /// THIS USED TO END <c>_ =&gt; "0"</c> AND THAT ONE LINE COST A WHOLE SUITE. Measured
    /// 2026-09-02 building a HAL class whose first field was the standard error cluster: the
    /// socket came out as <c>type="cluster{bool.status,int32.code,string.source}" value="0"</c>,
    /// which <c>ValidateAIXML</c> refuses with <c>Error 53 - Unrecognized or unsupported attribute
    /// set in Constant</c>. So <c>lvai_generate_class_test</c> - the call that is supposed to
    /// replace about forty - refused EVERY non-scalar field, and the agent that hit it rebuilt two
    /// suites by hand at roughly 240 s of wall clock for 24 s of LabVIEW time.
    ///
    /// The catch-all was right for exactly the types it was written against (every int width,
    /// single, double, extended) and silently wrong for everything else. A cluster wants
    /// <c>[false,0,]</c>, an array <c>[]</c>, a refnum an empty literal - and a cluster's own
    /// literal is its fields' literals, which is why this recurses rather than growing three more
    /// cases.
    ///
    /// COMMAS HERE ARE STRUCTURE, NOT CONTENT, so they are NEVER escaped as <c>\2C</c> -
    /// <c>docs/aixml-reference.md</c> section 5 counted 51 raw separators against one escaped byte
    /// inside a picture payload. A cluster whose last field is a string ends in a trailing comma
    /// because an empty string literal is empty: <c>[false,0,]</c> is what NI's own exports carry,
    /// and it is not a typo.
    /// </summary>
    internal static string DefaultFor(string type)
    {
        var t = type.Trim();

        // A refnum has no meaningful literal - `ref{...}` and the IO name controls take an empty
        // one, which is how a DAQmx task constant is authored.
        if (t.StartsWith("ref{", StringComparison.Ordinal) ||
            t.StartsWith("tag{", StringComparison.Ordinal) ||
            t.StartsWith("{LV.", StringComparison.Ordinal) ||
            t.StartsWith("variant", StringComparison.Ordinal) ||
            t.StartsWith("string", StringComparison.Ordinal) ||
            t.StartsWith("path", StringComparison.Ordinal) ||
            // A TIMESTAMP IS EMPTY, NOT ZERO - and this function said otherwise until 2026-09-14,
            // while `LvClass.Literals` next door said "" with a measurement behind it. Two
            // implementations of one rule disagreeing is what `CLAUDE.md` warns about for the uid
            // base; this is the same shape, and the comment below was the wrong half - it listed
            // timestamp among the numerics on assertion alone. Settled by counting LabVIEW's OWN
            // exports, which needs no LabVIEW: across 701 cached exports, all 40 elements carrying
            // `type="timestamp"` carry `value=""` and not one carries "0".
            t.StartsWith("timestamp", StringComparison.Ordinal))
            return "";

        if (t.StartsWith("bool", StringComparison.Ordinal)) return "false";

        // `array{X}` and `array.N{X}` alike: an empty array is empty at every rank, so the element
        // type never has to be walked.
        if (t.StartsWith("array{", StringComparison.Ordinal) ||
            t.StartsWith("array.", StringComparison.Ordinal))
            return "[]";

        if (t.StartsWith("cluster{", StringComparison.Ordinal))
        {
            var inner = Braced(t);
            if (inner is null) return "[]";
            return "[" + string.Join(",",
                SplitTopLevel(inner).Select(f => DefaultFor(FieldType(f)))) + "]";
        }

        // Every int width, single, double and extended - and an enum, whose braces carry item
        // strings rather than types and whose base is numeric. TIMESTAMP IS NOT HERE any more: it
        // is handled with the empty literals above, counted off LabVIEW's own exports.
        return "0";
    }

    /// <summary>
    /// A cluster type literal's top-level members, in cluster order, as (type, name) - or null when
    /// the literal is not a cluster. The order is the one {LV.Cluster} Controls[] indexes by,
    /// which is what lvai_create_typedef binds elements with.
    /// </summary>
    internal static IReadOnlyList<(string Type, string Name)>? ClusterMembers(string type)
    {
        var t = type.Trim();
        if (!t.StartsWith("cluster{", StringComparison.Ordinal) || Braced(t) is not { } inner)
            return null;
        return [.. SplitTopLevel(inner).Select(member =>
        {
            var memberType = FieldType(member);
            var name = member.Length > memberType.Length ? member[(memberType.Length + 1)..] : "";
            return (memberType, name);
        })];
    }

    /// <summary>The text inside the type's outermost braces, or null when they are unbalanced.</summary>
    internal static string? Braced(string type)
    {
        var open = type.IndexOf('{');
        if (open < 0) return null;
        var depth = 0;
        for (var i = open; i < type.Length; i++)
        {
            if (type[i] == '{') depth++;
            else if (type[i] == '}' && --depth == 0) return type[(open + 1)..i];
        }
        return null;
    }

    /// <summary>
    /// Split a cluster's member list on the commas that are SEPARATORS - the ones at brace depth
    /// zero. A nested cluster carries its own commas and must not be torn apart by them.
    /// </summary>
    internal static List<string> SplitTopLevel(string inner)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < inner.Length; i++)
        {
            if (inner[i] == '{') depth++;
            else if (inner[i] == '}') depth--;
            else if (inner[i] == ',' && depth == 0)
            {
                parts.Add(inner[start..i]);
                start = i + 1;
            }
        }
        parts.Add(inner[start..]);
        return parts;
    }

    /// <summary>
    /// The TYPE half of a cluster member, dropping the <c>.FieldName</c> that names the instance.
    ///
    /// THE SEPARATOR IS THE FIRST DOT AFTER THE LAST CLOSING BRACE, not the last dot: a field name
    /// may itself contain one (<c>double.Max. Spannung</c>) and <c>array.2{double}</c> carries a
    /// dot in the TYPE. Both spellings are attested in NI's own exports.
    /// </summary>
    internal static string FieldType(string member)
    {
        var depth = 0;
        var lastClose = -1;
        for (var i = 0; i < member.Length; i++)
        {
            if (member[i] == '{') depth++;
            else if (member[i] == '}' && --depth == 0) lastClose = i;
        }
        var dot = member.IndexOf('.', lastClose + 1);
        return dot < 0 ? member : member[..dot];
    }

    /// <summary>One field round trip: which accessors, which sockets, and the value to write.</summary>
    internal sealed record ClassCase(int Slot, string Field, string DataType, string Value,
                                    string Label, string WriteAccessor, string ReadAccessor,
                                    string SeedClassPath, bool DefaultOnly = false)
    {
        public string WriteSocket => $"LVMCP ClsW{Slot}.vi";
        public string ReadSocket => $"LVMCP ClsR{Slot}.vi";
        public string SeedLabel => $"object {Slot}";
    }

    /// <summary>
    /// One round trip's two calls as the REAL accessors spell them, for the direct route: the
    /// qualified Call targets and the terminal names read off each accessor's own export.
    ///
    /// THE NAMES ARE READ, NOT ASSUMED. The sockets used generic `obj in` / `value` / `obj out`, and
    /// NI's wizard does name the class terminals `&lt;Class&gt; in` / `&lt;Class&gt; out` and the data
    /// terminal after the field - until the field is a typedef: measured 2026-09-25, a field created
    /// as `Profile` and bound to `IMC Setpoint.ctl` gave accessors named `Read Profile.vi` whose data
    /// terminal is `IMC Setpoint`. So the class terminals are recognised by TYPE (`ref{UDClassInst}`)
    /// and the data terminal is the one left over once the error cluster is set aside.
    /// </summary>
    internal sealed record DirectAccessorCall(
        string WriteTarget, string WriteClassIn, string WriteData, string WriteClassOut,
        string ReadTarget, string ReadClassIn, string ReadData)
    {
        private const string ClassType = "ref{UDClassInst}";

        /// <summary>The pair, or null and the reason it could not be recognised.</summary>
        internal static (DirectAccessorCall? Call, string? Why) From(
            ViTerminals.Result write, ViTerminals.Result read, string writeTarget, string readTarget)
        {
            static ViTerminals.Terminal? One(IEnumerable<ViTerminals.Terminal> terminals,
                                             Func<ViTerminals.Terminal, bool> which)
            {
                var hits = terminals.Where(which).ToList();
                return hits.Count == 1 ? hits[0] : null;
            }
            static bool IsClass(ViTerminals.Terminal t) => t.Type == ClassType;
            static bool IsData(ViTerminals.Terminal t) => t.Type != ClassType && t.Type != ErrorCluster;

            // PANE TERMINALS ONLY - the names picked here go into a Call, and a panel object with
            // no conIdx would also count as a second "data terminal" and refuse a sound pair.
            var writeIn = One(write.PaneInputs, IsClass);
            var writeOut = One(write.PaneOutputs, IsClass);
            var writeData = One(write.PaneInputs, IsData);
            var readIn = One(read.PaneInputs, IsClass);
            var readData = One(read.PaneOutputs, IsData);

            if (writeIn is null || writeOut is null || readIn is null)
                return (null, $"'{write.ViName}' / '{read.ViName}' do not carry exactly one class " +
                              "input and output each, so they are not a wizard accessor pair.");
            if (writeData is null || readData is null)
                return (null, $"'{write.ViName}' / '{read.ViName}' do not carry exactly one data " +
                              "terminal each beside the class and error terminals.");

            return (new DirectAccessorCall(writeTarget, writeIn.Value.Name, writeData.Value.Name,
                                           writeOut.Value.Name, readTarget, readIn.Value.Name,
                                           readData.Value.Name), null);
        }

        /// <summary>
        /// The Call target for a class member: the class's qualified name (library-owned or not,
        /// read off the .lvclass) plus the accessor's file name, with every `:` as `\3A`.
        /// </summary>
        internal static string Target(string lvclassPath, string accessorPath) =>
            $"{LvClass.QualifiedName(lvclassPath)}:{Path.GetFileName(accessorPath)}"
                .Replace(":", @"\3A");
    }

    // ------------------------------------------------------------------ authoring

    /// <summary>
    /// The test diagram. Define Test, then one (constants -> subVI call -> assertion) group per
    /// case, then the assertions merged into `error out`.
    /// </summary>
    internal static string TestAixml(string testViPath, string subjectName, string stubName,
                                    IReadOnlyList<Case> cases, IReadOnlyList<Terminal> terminals,
                                    IReadOnlyDictionary<string, SetupShape>? setups = null)
    {
        // The station's own default pattern decides where the error terminals belong. Guessing it
        // put inputs on the output edge in a VI that validated and ran, twice.
        var geometry = StationPaneDefault.Read().Pattern is { } pattern
            ? ConnectorPanePatterns.Find(pattern)?.Geometry
            : null;

        var sb = new StringBuilder();
        sb.Append($"<VI _name=\"{Escape(Path.GetFileName(testViPath))}\" description=\"")
          .Append($"Caraya unit test for {Escape(subjectName)}.vi\\2C generated by ")
          .Append("lvai_generate_test.\\0A\\0AOne static subVI call per case. Every assertion takes ")
          .Append("its error in from Define Test rather than from the assertion before it\\2C so a ")
          .Append("failing case cannot stop a later one - chaining them silently loses cases\\2C ")
          .Append("measured.\\0A\\0AThe error cluster carries the FIRST failure only. Read the ")
          .AppendLine("JUnit report for all of them.\">");

        var uid = UidBase;
        var errorIn = uid++;
        sb.AppendLine(
            $"  <Control _name=\"error in\"{ConIdx(geometry?.ErrorIn)} " +
            $"connection=\"required\" description=\"Error cluster in.\" " +
            $"outputs=\"value:{errorIn}.value\" type=\"{ErrorCluster}\" uid=\"{errorIn}\" " +
            "uid_parent=\"root\" value=\"[false,0,]\"/>");

        // THE SUITE NAME IS THE TEST VI'S OWN NAME, as the class and method generators already had
        // it. It was `Test <subject>` until 2026-09-25, so two test VIs over one subject - the
        // fourth ATM build split Handle ATM Action into a navigation and a transaction suite -
        // reported the same JUnit suite name, and lvai_run_caraya_tests could map neither back to
        // its VI (`testVi: null`). A file name is unique within its folder by construction.
        var title = uid++;
        sb.AppendLine(Constant(title, "string", Path.GetFileNameWithoutExtension(testViPath),
                               "Label (VI Title)"));

        var define = uid++;
        sb.AppendLine(
            $"  <Call target=\"{DefineTest}\" inputs=\"Label (VI Title):{title}.value," +
            $"register caller level (0):,error in (no error):{errorIn}.value\" " +
            $"outputs=\"Properties.Test:,error out:{define}.error out\" uid=\"{define}\" " +
            "uid_parent=\"root\"/>");

        var assertions = new List<int>();
        var expectedCount = 0;
        var typedefLabels = new Dictionary<string, int>(StringComparer.Ordinal);
        var fixtures = new FixturePaths(testViPath);
        foreach (var (test, index) in cases.Select((c, i) => (c, i)))
        {
            // NO XML COMMENT MARKS THE CASE, and it is not for want of trying. A `<!-- case 1 -->`
            // between the groups makes the whole document unparseable to the generator: measured
            // 2026-08-27, `Error 42 ... Generic error`, which names nothing and points nowhere.
            // The same file with the comment lines stripped validates and generates. The case
            // labels survive as the assertion Labels, which is where they are wanted anyway.
            _ = index;

            // THE SETUP CALLS, in order, each one's error out into the next one's error in and the
            // last one's into the SUBJECT's - the error wire is what orders them on the diagram.
            var chain = test.Calls.Count > 0
                ? EmitSetupCalls(sb, ref uid, test.Calls, setups!, fixtures)
                : null;

            // One constant per supplied input, typed from the subject's own terminal.
            var wired = new List<string>();
            foreach (var terminal in terminals.Where(t => t.IsInput))
            {
                if (chain is not null && ConnectorPane.IsErrorIn(terminal.Name))
                {
                    wired.Add($"{terminal.Name}:{chain}");  // after the setup, on its error wire
                    continue;
                }
                if (!test.Inputs.TryGetValue(terminal.Name, out var value))
                {
                    if (NoErrorConstant(sb, ref uid, terminal) is { } noError)
                        wired.Add($"{terminal.Name}:{noError}");
                    else
                        wired.Add($"{terminal.Name}:");    // unwired: the subject's own default
                    continue;
                }
                // NAMED AFTER THE TERMINAL IT FEEDS: that label is how lvai_bind_typedef_constants
                // finds the constant when the terminal turns out to be a typedef, and with the
                // direct route the terminal is the subject's own, typedef and all.
                // A TYPEDEF case constant is bound by its label (controlLook), and a label two
                // constants share reaches only one of them - measured live 2026-11-30: 2 of 3 `Mode`
                // constants kept their dots. So the second and later ones are `Mode 2`, `Mode 3`.
                string? label = null;
                if (terminal.TypedefPath is { Length: > 0 })
                {
                    var n = typedefLabels[terminal.Name] = typedefLabels.GetValueOrDefault(terminal.Name) + 1;
                    if (n > 1) label = $"{terminal.Name} {n}";
                }
                // a fixture path in the test VI's folder is built relative to the VI (FixturePaths)
                wired.Add($"{terminal.Name}:{fixtures.Wire(sb, ref uid, terminal.Type, value, label ?? terminal.Name, terminal.TypedefPath)}");
            }

            var call = uid++;
            var produced = terminals.Where(t => !t.IsInput)
                .Select(t => $"{t.Name}:{call}.{t.Name}");
            sb.AppendLine($"  <Call target=\"{Escape(stubName)}\" " +
                          $"inputs=\"{string.Join(",", wired)}\" " +
                          $"outputs=\"{string.Join(",", produced)}\" uid=\"{call}\" " +
                          "uid_parent=\"root\"/>");

            // One assertion per expectation. Several on one case is normal - a VI with two
            // outputs is checked twice against the same call.
            foreach (var (name, expected) in test.Expect)
            {
                var terminal = terminals.First(t => t.Name == name);
                // LABELLED `expected <n>`, numbered over the suite in the order ExpectedConstants
                // lists them, so lvai_set_constant can break one for a negative control. They were
                // unlabelled until 2026-09-25, and the third ATM build could not do its negative
                // control on any suite this tool wrote. A fixture path in it is built relative to
                // the test VI, as the input that put it there (FixturePaths).
                var wanted = fixtures.Wire(sb, ref uid, terminal.Type, expected, $"expected {++expectedCount}");

                var label = uid++;
                var text = test.Expect.Count > 1 ? $"{test.Label} - {name}" : test.Label;
                sb.AppendLine(Constant(label, "string", text, "Label"));

                var assertion = uid++;
                assertions.Add(assertion);
                if (test.Tolerance is { } tolerance && IsFloat(terminal.Type))
                {
                    // Caraya's own float assertion: |Expected - Actual| <= Tolerance
                    var tol = uid++;
                    sb.AppendLine(Constant(tol, "double", Invariant(tolerance), "Tolerance"));
                    sb.AppendLine(
                        $"  <Call target=\"{AssertAlmostEqual}\" inputs=\"Label:{label}.value," +
                        $"error in (no error):{define}.error out,Expected:{wanted}," +
                        $"Actual:{call}.{name},Assert Only? (F):,Tolerance:{tol}.value," +
                        "Use Percentage of X (F):,Execution time (s):\" " +
                        $"outputs=\"error out:{assertion}.error out,Properties.Assert:\" " +
                        $"uid=\"{assertion}\" uid_parent=\"root\"/>");
                    continue;
                }

                var actual = $"{call}.{name}";
                var wantedNet = wanted;
                if (test.Tolerance is { } arrayTolerance && IsFloatArray(terminal.Type))
                {
                    // ELEMENT BY ELEMENT, AND THE LENGTHS: Subtract truncates to the shorter
                    // array, so a missing element would pass on the differences alone.
                    actual = EmitWithinTolerance(sb, ref uid, actual, wantedNet, arrayTolerance,
                                                 FloatArrayRank(terminal.Type));
                    var allTrue = uid++;
                    sb.AppendLine(Constant(allTrue, "bool", "true", "within tolerance"));
                    wantedNet = $"{allTrue}.value";
                }

                sb.AppendLine(
                    $"  <Call target=\"{AssertEqual}\" inputs=\"Expected:{wantedNet}," +
                    $"Actual:{actual},Register with caller test (F):," +
                    $"error in (no error):{define}.error out,Label:{label}.value," +
                    "Assert Only? (F):,error code (1):,Execution time (s):\" " +
                    $"outputs=\"Properties.Assert:,error out:{assertion}.error out\" " +
                    $"uid=\"{assertion}\" uid_parent=\"root\"/>");
            }
        }

        // It keeps the FIRST error, which is why the report matters more than this cluster.
        var last = MergeAssertionErrors(sb, ref uid, assertions);

        var errorOut = uid++;
        sb.AppendLine(
            $"  <Indicator _name=\"error out\"{ConIdx(geometry?.ErrorOut)} " +
            "connection=\"recommended\" description=\"Error cluster out. Carries the FIRST failed " +
            "assertion only - the JUnit report carries them all.\" " +
            $"inputs=\"value:{last}\" type=\"{ErrorCluster}\" uid=\"{errorOut}\" " +
            "uid_parent=\"root\" value=\"[false,0,]\"/>");

        sb.AppendLine(TestTools.DiagramComment(uid++));
        sb.AppendLine("</VI>");
        return sb.ToString();
    }

    /// <summary>
    /// The `expected <n>` label of every assertion TestAixml writes, with the case and terminal it
    /// checks - in the same order, so the answer can say which constant to break.
    /// </summary>
    /// <summary>
    /// Every setup VI the cases name, read off its own export, and the refusals that belong before
    /// anything is opened: a VI that is not there (<c>badArguments</c>), one that cannot be
    /// exported, one with no error pair to chain on, and an input naming a terminal it lacks
    /// (<c>setup</c>). Shared by lvai_generate_test and lvai_generate_method_test, so the two
    /// cannot come to disagree about what a setup call may be.
    /// </summary>
    internal async Task<(Dictionary<string, SetupShape>? Shapes, string? Kind, string? Why)>
        SetupShapesAsync(IEnumerable<SetupCall> calls, string exportPath, int timeoutSeconds,
                         CancellationToken ct)
    {
        var all = calls.ToList();
        var setups = new Dictionary<string, SetupShape>(StringComparer.OrdinalIgnoreCase);
        var exported = new Dictionary<string, ViTerminals.Result>(StringComparer.OrdinalIgnoreCase);
        foreach (var setupVi in all.Select(s => Path.GetFullPath(s.ViPath))
                                   .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(setupVi))
                return (null, "badArguments", $"A setup call names a VI that does not exist: {setupVi}");
            var setupExport = await new AixmlTools(connection).ConvertViToAixmlAsync(
                setupVi, exportPath, returnContent: true, maxContentChars: 0,
                timeoutSeconds: timeoutSeconds, refresh: false, ct: ct);
            if (Read(setupExport)?["xml"]?.GetValue<string>() is not { Length: > 0 } setupXml ||
                ViTerminals.Parse(setupXml) is not { } setupSubject)
                return (null, "setup",
                    $"The setup VI '{setupVi}' could not be exported, so its terminals are unknown.");
            var setupTerminals = Terminal.From(PlaceholderTools.Terminals(setupSubject, null));
            if (!setupTerminals.Any(t => t.IsInput && ConnectorPane.IsErrorIn(t.Name)) ||
                !setupTerminals.Any(t => !t.IsInput && ConnectorPane.IsErrorOut(t.Name)))
                return (null, "setup",
                    $"The setup VI '{Path.GetFileName(setupVi)}' has no `error in` / `error out` pair, " +
                    "and the error wire is the only thing that orders a setup call before the " +
                    "subject.");
            setups[setupVi] = new SetupShape(setupSubject.ViName.Replace(":", @"\3A"), setupTerminals);
            exported[setupVi] = setupSubject;
        }

        // THE SAME RULE AS THE SUBJECT'S: a setup Call lists the setup VI's pane, so a value for a
        // panel object off the pane, for an output, or for no terminal at all is refused by name.
        foreach (var (setupVi, vi) in exported)
        {
            var check = ViTerminals.CheckCallNames(vi,
                all.Where(s => Path.GetFullPath(s.ViPath).Equals(setupVi, StringComparison.OrdinalIgnoreCase))
                   .SelectMany(s => s.Inputs.Keys),
                []);
            if (!check.Ok)
                return (null, "setup", check.Message($"The setup inputs for '{Path.GetFileName(setupVi)}'"));
        }
        return (setups, null, null);
    }

    /// <summary>
    /// One case's setup calls, in order, each one's error out into the next one's error in. Returns
    /// the LAST call's error out - the net the subject's error in takes - or null when the case
    /// has no setup. The first call's error in is left unwired: there is nothing before it.
    /// </summary>
    internal static string? EmitSetupCalls(StringBuilder sb, ref int uid, IReadOnlyList<SetupCall> calls,
                                           IReadOnlyDictionary<string, SetupShape> setups,
                                           FixturePaths? fixtures = null)
    {
        string? chain = null;
        foreach (var setup in calls)
        {
            var shape = setups[Path.GetFullPath(setup.ViPath)];
            var setupWired = new List<string>();
            foreach (var terminal in shape.Terminals.Where(t => t.IsInput))
            {
                // The FIRST call has nothing before it: a supplied value, else a no-error constant
                // when the input is required. Both were dropped until 2026-11-01, and a setup VI
                // with a required `error in` made every test VI calling it eBad.
                if (ConnectorPane.IsErrorIn(terminal.Name) &&
                    (chain is not null || !setup.Inputs.ContainsKey(terminal.Name)))
                    setupWired.Add($"{terminal.Name}:{chain ?? NoErrorConstant(sb, ref uid, terminal)}");
                else if (setup.Inputs.TryGetValue(terminal.Name, out var value))
                {
                    if (fixtures is not null)
                        setupWired.Add($"{terminal.Name}:{fixtures.Wire(sb, ref uid, terminal.Type, value, terminal.Name)}");
                    else
                    {
                        var constant = uid++;
                        sb.AppendLine(Constant(constant, terminal.Type,
                                               ValueFor(terminal.Type, value), terminal.Name));
                        setupWired.Add($"{terminal.Name}:{constant}.value");
                    }
                }
                else setupWired.Add($"{terminal.Name}:");
            }
            var setupCall = uid++;
            var errorOutName = shape.Terminals.First(t => !t.IsInput && ConnectorPane.IsErrorOut(t.Name)).Name;
            var setupOutputs = shape.Terminals.Where(t => !t.IsInput)
                .Select(t => t.Name == errorOutName ? $"{t.Name}:{setupCall}.{t.Name}" : $"{t.Name}:");
            sb.AppendLine($"  <Call target=\"{Escape(shape.Target)}\" " +
                          $"inputs=\"{string.Join(",", setupWired)}\" " +
                          $"outputs=\"{string.Join(",", setupOutputs)}\" uid=\"{setupCall}\" " +
                          "uid_parent=\"root\"/>");
            chain = $"{setupCall}.{errorOutName}";
        }
        return chain;
    }

    /// <summary>The refusal for <see cref="SharedFixturePaths"/>, worded once for both generators.</summary>
    internal static string SharedFixtureNote(List<(string Path, List<string> Cases)> shared) =>
        "THE CASES OF ONE TEST VI RUN IN PARALLEL, and these paths are given to a SETUP call in " +
        "one case and used by another: " +
        string.Join("; ", shared.Select(s =>
            $"'{s.Path}' in {string.Join(", ", s.Cases.Select(c => $"\"{c}\""))}")) +
        ". Only a case's own error wire orders its setup before its subject; nothing orders one " +
        "case against another, so one setup rewrites the file while another case reads it. " +
        "Measured on the fourth ATM cold build: 165 tests, 3 failures that came and went, a " +
        "fixture withdrawn twice. Give every case that writes in its setup its OWN fixture path.";

    internal static List<(string Path, List<string> Cases)> SharedFixturePaths(
        IReadOnlyList<Case> cases, IReadOnlyDictionary<string, SetupShape> setups,
        IReadOnlyList<Terminal> terminals) =>
        SharedFixturePaths(
            [.. cases.Select(test => (test.Label, test.Calls,
                (IReadOnlyList<string>)[.. test.Inputs
                    .Where(i => terminals.Any(t => t.IsInput && t.Name == i.Key && t.Type == "path"))
                    .Select(i => i.Value)]))],
            setups);

    internal static List<(string Path, List<string> Cases)> SharedFixturePaths(
        IReadOnlyList<(string Label, IReadOnlyList<SetupCall> Setup, IReadOnlyList<string> InputPaths)> cases,
        IReadOnlyDictionary<string, SetupShape> setups)
    {
        // Every path a case hands a SETUP call (what it may write), and every path it uses at
        // all (setup and subject). A path in one case's first set and another case's second is a
        // race: the cases hang off Define Test side by side and LabVIEW runs them in parallel.
        static string Key(string value)
        {
            try { return Path.IsPathRooted(value) ? Path.GetFullPath(value) : value; }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
            { return value; }
        }

        var written = new List<HashSet<string>>();
        var used = new List<HashSet<string>>();
        foreach (var test in cases)
        {
            var w = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var call in test.Setup)
            {
                if (!setups.TryGetValue(Path.GetFullPath(call.ViPath), out var shape)) continue;
                foreach (var (name, value) in call.Inputs)
                    if (value.Length > 0 && shape.Terminals.Any(t => t.IsInput && t.Name == name && t.Type == "path"))
                        w.Add(Key(value));
            }
            var u = new HashSet<string>(w, StringComparer.OrdinalIgnoreCase);
            foreach (var value in test.InputPaths.Where(v => v.Length > 0))
                u.Add(Key(value));
            written.Add(w);
            used.Add(u);
        }

        var shared = new Dictionary<string, SortedSet<int>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < cases.Count; i++)
            foreach (var path in written[i])
                for (var j = 0; j < cases.Count; j++)
                    if (j != i && used[j].Contains(path))
                    {
                        if (!shared.TryGetValue(path, out var set)) shared[path] = set = [];
                        set.Add(i);
                        set.Add(j);
                    }

        return [.. shared.Select(s => (s.Key, s.Value.Select(i => cases[i].Label).ToList()))];
    }

    internal static JsonArray ExpectedConstants(IReadOnlyList<Case> cases,
                                                IReadOnlyList<Terminal>? terminals = null)
    {
        var list = new JsonArray();
        var n = 0;
        foreach (var test in cases)
            foreach (var (name, expected) in test.Expect)
            {
                var entry = new JsonObject
                {
                    ["label"] = $"expected {++n}",
                    ["case"] = test.Label,
                    ["terminal"] = name,
                    ["value"] = expected,
                };
                // ONLY where it was applied: a float or float array. Listed on every expectation of
                // the case until 2026-11-01, it claimed a tolerance on the pump station's U8 array,
                // which TestAixml compares exactly.
                if (test.Tolerance is { } tolerance &&
                    terminals?.FirstOrDefault(t => t.Name == name && !t.IsInput) is { } terminal &&
                    (IsFloat(terminal.Type) || IsFloatArray(terminal.Type)))
                    entry["tolerance"] = tolerance;
                list.Add(entry);
            }
        return list;
    }

    /// <summary>
    /// A no-error constant for a REQUIRED `error in` that nothing else feeds, as its net; null for
    /// every other terminal, which stays unwired and keeps the callee's default. Every VI we
    /// generate has `error in` required, so without it each generated test of one was eBad.
    /// </summary>
    /// <summary>
    /// The net of one boolean: every |actual - expected| &lt;= tolerance AND both arrays the same
    /// length. Primitives only, terminal names from docs/aixml-reference.md.
    /// </summary>
    internal static string EmitWithinTolerance(StringBuilder sb, ref int uid, string actual,
                                               string expected, double tolerance, int rank = 1)
    {
        // Array Size of a 2D array is an ARRAY of sizes; compared as aggregates it is one verdict
        var aggregate = rank > 1 ? " aggregate=\"true\"" : "";
        var diff = uid++;
        sb.AppendLine($"  <Node _name=\"Subtract\" inputs=\"x:{actual},y:{expected}\" " +
                      $"outputs=\"x-y:{diff}.x-y\" uid=\"{diff}\" uid_parent=\"root\"/>");
        var abs = uid++;
        sb.AppendLine($"  <Node _name=\"Absolute Value\" inputs=\"x:{diff}.x-y\" " +
                      $"outputs=\"abs(x):{abs}.abs(x)\" uid=\"{abs}\" uid_parent=\"root\"/>");
        var tol = uid++;
        sb.AppendLine(Constant(tol, "double", Invariant(tolerance), "Tolerance"));
        var within = uid++;
        sb.AppendLine($"  <Node _name=\"Less Or Equal?\" inputs=\"x:{abs}.abs(x),y:{tol}.value\" " +
                      $"outputs=\"x &lt;= y?:{within}.x &lt;= y?\" uid=\"{within}\" uid_parent=\"root\"/>");
        var all = uid++;
        sb.AppendLine($"  <Node _name=\"And Array Elements\" inputs=\"Boolean array:{within}.x &lt;= y?\" " +
                      $"outputs=\"logical AND:{all}.logical AND\" uid=\"{all}\" uid_parent=\"root\"/>");
        var actualSize = uid++;
        sb.AppendLine($"  <Node _name=\"Array Size\" inputs=\"array:{actual}\" " +
                      $"outputs=\"size(s):{actualSize}.size(s)\" uid=\"{actualSize}\" uid_parent=\"root\"/>");
        var expectedSize = uid++;
        sb.AppendLine($"  <Node _name=\"Array Size\" inputs=\"array:{expected}\" " +
                      $"outputs=\"size(s):{expectedSize}.size(s)\" uid=\"{expectedSize}\" uid_parent=\"root\"/>");
        var sameSize = uid++;
        sb.AppendLine($"  <Node _name=\"Equal?\"{aggregate} inputs=\"x:{actualSize}.size(s),y:{expectedSize}.size(s)\" " +
                      $"outputs=\"x = y?:{sameSize}.x = y?\" uid=\"{sameSize}\" uid_parent=\"root\"/>");
        var both = uid++;
        sb.AppendLine($"  <Node _name=\"And\" inputs=\"x:{all}.logical AND,y:{sameSize}.x = y?\" " +
                      $"outputs=\"x .and. y?:{both}.x .and. y?\" uid=\"{both}\" uid_parent=\"root\"/>");
        return $"{both}.x .and. y?";
    }

    private static string Invariant(double value) =>
        value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

    internal static string? NoErrorConstant(StringBuilder sb, ref int uid, Terminal terminal)
    {
        if (!terminal.IsInput || !terminal.Required || !ConnectorPane.IsErrorIn(terminal.Name))
            return null;
        var constant = uid++;
        sb.AppendLine(Constant(constant, terminal.Type, "[false,0,]", terminal.Name));
        return $"{constant}.value";
    }

    internal static string Constant(int uid, string type, string value, string? name = null)
    {
        var named = name is null ? "" : $" _name=\"{Escape(name)}\"";
        return $"  <Constant{named} outputs=\"value:{uid}.value\" type=\"{Escape(type)}\" " +
               $"uid=\"{uid}\" uid_parent=\"root\" value=\"{EscapeValue(value)}\"/>";
    }

    /// <summary>
    /// The suite runner's AIXML: every test VI's path built RELATIVE TO THE RUNNER'S OWN LOCATION,
    /// collected into an array, and handed to Caraya's array-of-paths runner with the report path
    /// beside them.
    ///
    /// RELATIVE IS THE WHOLE DESIGN. `Current VI's Path` → `Strip Path` → `Build Path` per test
    /// means the folder can be copied or renamed and the suite still runs; a runner holding
    /// absolute path constants breaks the moment anyone moves it, and it breaks at run time with
    /// `Error 7` rather than at edit time. That is also why a test VI outside the runner's own
    /// folder is refused by the caller rather than silently written as an absolute constant.
    ///
    /// `Interactive (T)` IS FALSE AND MUST STAY FALSE. TRUE opens Caraya's modal report dialog,
    /// and a modal dialog stops LabVIEW's whole gRPC service until a human dismisses it - which in
    /// an unattended run is nobody.
    /// </summary>
    /// <summary>
    /// THE ONE DIAGRAM COMMENT EVERY GENERATED TEST VI CARRIES (CLAUDE.md, 2026-09-08), written to
    /// be true wherever LabVIEW drops it and kept under 45 characters so no box clips it. The test
    /// generators and the runner emitted none until the sixth TypedefAfterGDevCon build noticed.
    /// </summary>
    internal const string TestComment = "Each case is one chain asserted by Caraya";

    internal const string RunnerComment = "Test paths are relative to this VI";

    /// <summary>
    /// Every assertion's error wire merged into ONE, as a BALANCED tree of two-input
    /// <c>Merge Errors</c>, and the net that carries the result.
    ///
    /// IT WAS A LINEAR CHAIN until 2026-09-26, and the chain is the diagram's longest dependency
    /// path: n assertions put n-1 merges one after another, and a test VI's WIDTH grew with every
    /// assertion - measured in the sixth ATM build, 7 assertions rendered 1827 and 1880 px wide,
    /// against the 1920 px budget. A tree needs the same n-1 merges at a depth of ceil(log2 n), so
    /// 7 assertions are 3 merges deep instead of 6. Pairs are taken in order and the left input is
    /// always the earlier one, so the FIRST failed assertion is still the one that survives -
    /// the same verdict the chain gave.
    /// </summary>
    internal static string MergeAssertionErrors(StringBuilder sb, ref int uid, IReadOnlyList<int> assertions)
    {
        var level = assertions.Select(a => $"{a}.error out").ToList();
        while (level.Count > 1)
        {
            var next = new List<string>();
            for (var i = 0; i < level.Count; i += 2)
            {
                if (i + 1 == level.Count) { next.Add(level[i]); continue; }
                var merge = uid++;
                sb.AppendLine($"  <Node _name=\"Merge Errors\" inputs=\"error in:{level[i]}," +
                              $"error in:{level[i + 1]}\" outputs=\"error out:{merge}.error out\" " +
                              $"uid=\"{merge}\" uid_parent=\"root\"/>");
                next.Add($"{merge}.error out");
            }
            level = next;
        }
        return level[0];
    }

    internal static string DiagramComment(int uid, string text = TestComment) =>
        $"  <FreeLabel comment=\"{Escape(text)}\" uid=\"{uid}\" uid_parent=\"root\"/>";

    internal static string CarayaRunnerAixml(string runnerViPath, IReadOnlyList<string> relativeTestPaths,
                                       string reportFileName, ConnectorPane.Geometry? geometry = null)
    {
        // THE STATION'S OWN PATTERN, read from LabVIEW.ini like the test generators do, so the
        // conIdx values are written into the AIXML and nothing has to move them afterwards. The
        // first version of this (2026-09-25) forced pattern 4815 through the generate step's
        // pylabview pane rebuild, and the fifth TypedefAfterGDevCon build - asked for no
        // pyLabVIEW - found it running there with no way to turn it off.
        geometry ??= StationPaneDefault.Read().Pattern is { } pattern
            ? ConnectorPanePatterns.Find(pattern)?.Geometry
            : null;

        var sb = new StringBuilder();
        sb.Append($"<VI _name=\"{Escape(Path.GetFileName(runnerViPath))}\" description=\"")
          .Append("Caraya suite runner\\2C generated by lvai_generate_caraya_test_runner.\\0A\\0AIt builds ")
          .Append("every test VI's path relative to its OWN location\\2C so the suite moves with the ")
          .Append("folder\\2C and runs them through Caraya's Run Tests.vi (Array Path instance) with ")
          .Append("Interactive FALSE - a TRUE there opens a modal report dialog\\2C which stops ")
          .Append("LabVIEW's gRPC service until a human dismisses it.\\0A\\0ARead the JUnit report ")
          .AppendLine("named by 'Report Path used'\\2C not 'error out'\\3A the error cluster carries " +
                      "the FIRST failed assertion only.\">");

        // Spaced ranges rather than one running counter: the name constants and their Build Path
        // nodes are parallel arrays, and a suite of forty tests must not have uid 20+n collide with
        // the node block.
        //
        // ALL OF THEM ABOVE `UidBase`. `here`, `strip` and `array` used to be 10, 11 and 40, which
        // are inside LabVIEW's reserved range - and the generator's own repair pass was raising
        // exactly those three on every single runner build (`10`->`4200`, `11`->`4210`,
        // `40`->`4220`, reported in its `steps`). Fixing them at source makes that pass a no-op
        // instead of a routine three-item repair, and stops the six log lines it cost.
        const int here = UidBase, strip = UidBase + 10, array = UidBase + 40,
                  interactive = UidBase + 50, call = UidBase + 60, errorIn = UidBase + 63;
        // TWO SHAPES. Up to LoopRunnerFrom - 1 tests, one name constant and one Build Path per
        // test into a Build Array: the shape the runner's export was taken from. From
        // LoopRunnerFrom on, ONE array constant of names and ONE Build Path in a For Loop: the
        // Strip Path output fanned out to every Build Path is a wire the composer cannot draw past
        // about 60 ends (wire_tree's joint count is one byte; 150 tests needed 577 joints), and an
        // Actor Framework build of 2026-11 wrote its runner of more than 100 tests by hand. The
        // per-test shape grows about 60 px a test: 39 tests composed and ran but laid out 618 x
        // 2324 px against the 1920 x 1080 budget, so the loop starts at 16 (measured 2026-11-29;
        // the loop runner of 150 tests: 1102 x 178 px, all 150 passed).
        int nameBase = UidBase + 100, reportName = UidBase + 199,
            buildBase = UidBase + 200, reportBuild = UidBase + 299;
        string paths;

        sb.AppendLine($"  <Node _name=\"Current VI's Path\" outputs=\"path:{here}.path\" " +
                      $"uid=\"{here}\" uid_parent=\"root\"/>");
        sb.AppendLine($"  <Node _name=\"Strip Path\" inputs=\"path:{here}.path\" " +
                      $"outputs=\"stripped path:{strip}.stripped path,name:\" uid=\"{strip}\" " +
                      "uid_parent=\"root\"/>");

        if (relativeTestPaths.Count >= LoopRunnerFrom)
        {
            const int loop = UidBase + 70, inNames = UidBase + 71, inBase = UidBase + 72,
                      build = UidBase + 73, outPaths = UidBase + 74;
            sb.AppendLine($"  <Constant _name=\"names or relative paths\" outputs=\"value:{nameBase}.value\" " +
                          $"type=\"array{{string}}\" uid=\"{nameBase}\" uid_parent=\"root\" " +
                          $"value=\"{EscapeValue(NamesLiteral(relativeTestPaths))}\"/>");
            sb.AppendLine(Constant(reportName, "string", reportFileName, "report file name"));
            sb.AppendLine($"  <Structure _name=\"For Loop\" count=\"\" maxin=\"\" maxout=\"\" uid=\"{loop}\" " +
                          "uid_parent=\"root\" label=\"One test path per iteration\">");
            sb.AppendLine($"    <Tunnel _id=\"In1\" inputs=\"value:{nameBase}.value\" mode=\"index\" " +
                          $"outputs=\"value:{inNames}.value\" uid=\"{inNames}\" uid_parent=\"{loop}\"/>");
            sb.AppendLine($"    <Tunnel _id=\"In2\" inputs=\"value:{strip}.stripped path\" " +
                          $"outputs=\"value:{inBase}.value\" uid=\"{inBase}\" uid_parent=\"{loop}\"/>");
            sb.AppendLine($"    <Node _name=\"Build Path\" inputs=\"base path:{inBase}.value," +
                          $"name or relative path:{inNames}.value\" " +
                          $"outputs=\"appended path:{build}.appended path\" uid=\"{build}\" uid_parent=\"{loop}\"/>");
            sb.AppendLine($"    <Tunnel _id=\"Out1\" inputs=\"value:{build}.appended path\" mode=\"index\" " +
                          $"outputs=\"value:{outPaths}.value\" uid=\"{outPaths}\" uid_parent=\"{loop}\"/>");
            sb.AppendLine("  </Structure>");
            paths = $"{outPaths}.value";
        }
        else
        {
            for (var i = 0; i < relativeTestPaths.Count; i++)
                sb.AppendLine(Constant(nameBase + i, "string", relativeTestPaths[i],
                                       $"name or relative path {i + 1}"));
            sb.AppendLine(Constant(reportName, "string", reportFileName, "report file name"));

            for (var i = 0; i < relativeTestPaths.Count; i++)
                sb.AppendLine($"  <Node _name=\"Build Path\" inputs=\"base path:{strip}.stripped path," +
                              $"name or relative path:{nameBase + i}.value\" " +
                              $"outputs=\"appended path:{buildBase + i}.appended path\" " +
                              $"uid=\"{buildBase + i}\" uid_parent=\"root\"/>");

            var elements = string.Join(",", Enumerable.Range(0, relativeTestPaths.Count)
                .Select(i => $"element:{buildBase + i}.appended path"));
            sb.AppendLine($"  <Node _name=\"Build Array\" inputs=\"{elements}\" " +
                          $"outputs=\"appended array:{array}.appended array\" uid=\"{array}\" " +
                          "uid_parent=\"root\"/>");
            paths = $"{array}.appended array";
        }
        sb.AppendLine($"  <Node _name=\"Build Path\" inputs=\"base path:{strip}.stripped path," +
                      $"name or relative path:{reportName}.value\" " +
                      $"outputs=\"appended path:{reportBuild}.appended path\" " +
                      $"uid=\"{reportBuild}\" uid_parent=\"root\"/>");

        sb.AppendLine(Constant(interactive, "bool", "false", "Interactive (T)"));

        // THE RUNNER CARRIES `error in` AND `error out` ON THE BOTTOM ROW like every VI we create
        // (CLAUDE.md, 2026-09-12). It had neither an `error in` nor a single conIdx until
        // 2026-09-25 - the fourth TypedefAfterGDevCon build noticed that nothing measured its
        // pane. The numbers are the station pattern's, from `geometry` above.
        sb.AppendLine($"  <Control _name=\"error in\"{ConIdx(geometry?.ErrorIn)} " +
                      "connection=\"required\" description=\"Runs nothing when it carries an " +
                      $"error.\" outputs=\"value:{errorIn}.value\" type=\"{ErrorCluster}\" " +
                      $"uid=\"{errorIn}\" uid_parent=\"root\" value=\"[false,0,]\"/>");

        // Every terminal is named, the unwired ones with an empty target - that is the shape a
        // working runner's own export has, and a Call that lists only some of a polymorphic
        // instance's terminals is not one this generator will accept.
        sb.AppendLine($"  <Call adapt=\"true\" inputs=\"Interactive (T):{interactive}.value," +
                      $"Paths:{paths},Inspect Recursively (T):,error in:{errorIn}.value," +
                      $"Report Path:{reportBuild}.appended path,Test Report:,Verbose:," +
                      $"timeout (2000 ms):\" instance=\"{RunTestArrayPath}\" " +
                      $"outputs=\"Test Results:,error out:{call}.error out\" target=\"{RunTests}\" " +
                      $"uid=\"{call}\" uid_parent=\"root\"/>");

        sb.AppendLine($"  <Indicator _name=\"Report Path used\"{ConIdx(geometry?.FirstOutput)} " +
                      "connection=\"recommended\" description=\"Absolute path of the " +
                      $"JUnit XML report this run wrote.\" inputs=\"value:{reportBuild}.appended path\" " +
                      $"type=\"path\" uid=\"{UidBase + 61}\" uid_parent=\"root\" value=\"\"/>");
        sb.AppendLine($"  <Indicator _name=\"error out\"{ConIdx(geometry?.ErrorOut)} " +
                      "connection=\"recommended\" description=\"Caraya returns 7002 when a " +
                      "test suite FAILED - that is a pass/fail signal\\2C not a fault. It also " +
                      "carries the FIRST failed assertion only; read the JUnit report for all of " +
                      $"them.\" inputs=\"value:{call}.error out\" type=\"{ErrorCluster}\" " +
                      $"uid=\"{UidBase + 62}\" uid_parent=\"root\" value=\"[false,0,]\"/>");

        sb.AppendLine(DiagramComment(UidBase + 64, RunnerComment));
        sb.AppendLine("</VI>");
        return sb.ToString();
    }

    /// <summary>From this many tests on the runner builds its paths in a For Loop over one array
    /// constant (see <see cref="CarayaRunnerAixml"/>).</summary>
    internal const int LoopRunnerFrom = 16;

    /// <summary>The names as an AIXML string-array literal, a comma inside a name escaped as `\2C`
    /// (which <see cref="EscapeValue"/> passes through) so it is text, not structure.</summary>
    internal static string NamesLiteral(IEnumerable<string> names) =>
        "[" + string.Join(",", names.Select(n => n.Replace(",", "\\2C"))) + "]";

    /// <summary>
    /// A test VI's path as the runner must spell it: relative to the runner's own directory, with
    /// backslashes, or <c>null</c> when it does not live under that directory at all.
    /// </summary>
    internal static string? RelativeToRunner(string runnerViPath, string testViPath)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(runnerViPath));
        if (folder is not { Length: > 0 }) return null;

        var relative = Path.GetRelativePath(folder, Path.GetFullPath(testViPath));

        // GetRelativePath happily walks upwards, and `..\..\Other\Test.vi` is exactly the kind of
        // path that survives generation and breaks when the folder is copied somewhere else.
        // Rooted means it could not make it relative at all - a different drive.
        if (Path.IsPathRooted(relative) || relative.StartsWith("..", StringComparison.Ordinal))
            return null;

        return relative.Replace('/', '\\');
    }

    private static string ConIdx(int? slot) => slot is { } idx ? $" conIdx=\"{idx}\"" : "";

    // ------------------------------------------------------------------ inputs

    /// <summary>
    /// Refuse a case key this tool does not understand, by name, listing the ones it does.
    ///
    /// WHY THIS EXISTS AT ALL. The argument wrapper guards a tool's MCP ARGUMENTS; a case list
    /// arrives as a JSON string it never inspects, so an unknown key inside one was exactly as
    /// silent as an undeclared argument used to be - and docs/tool-argument-errors.md records that
    /// the silent version cost eighteen days. Measured 2026-09-15 on
    /// <c>lvai_generate_method_test</c>: two test agents independently reached for a plausible
    /// <c>expectFieldValue</c>, had it discarded, and got <c>ok: true</c> back for a suite whose
    /// assertion asserted the OPPOSITE of the one they asked for.
    ///
    /// WHY IT IS SHARED RATHER THAN COPIED. Three tools take a <c>casesJson</c> and each read a
    /// small fixed key set. Three copies of this rule would drift, and this repository has already
    /// paid for that once - <c>AixmlCheck.SafeUidBase</c> and the lint's own ceiling disagreed for
    /// days and spent them telling readers their compliant files were wrong.
    ///
    /// NOT FOLDED ONTO A NEAR MISS, deliberately, the way the argument layer folds <c>vi_path</c>
    /// onto <c>viPath</c>. Folding is a second behaviour that can itself be wrong; what was
    /// measured is the silence, and naming the key with the accepted set beside it settles a typo
    /// just as well and cannot mis-aim.
    /// </summary>
    /// <param name="hint">
    /// Appended to the refusal. Use it where an unknown key names something the tool really can do
    /// under another spelling - refusing without saying so just moves the caller's cost.
    /// </param>
    /// <param name="arrayName">
    /// The argument the array arrived in, so the refusal names what the caller actually passed.
    /// Defaults to <c>casesJson</c>, which is what the three test tools take; <c>lvai_add_to_library</c>
    /// passes <c>itemsJson</c>. It is a parameter rather than a fourth copy of this method for the
    /// reason in the summary - the copies drift, and only the message ever differed.
    /// </param>
    internal static void RejectUnknownCaseKeys(
        JsonObject o, int index, IReadOnlyCollection<string> accepted, string? hint = null,
        string arrayName = "casesJson")
    {
        foreach (var key in o.Select(pair => pair.Key))
            if (!accepted.Contains(key))
                throw new ArgumentException(
                    $"{arrayName}[{index}] carries \"{key}\", which is not a case key. Accepted: " +
                    string.Join(", ", accepted) + "."
                    + (hint is { Length: > 0 } ? " " + hint : ""));
    }

    /// <summary>
    /// Refuse a RECOGNISED case key whose value is of the wrong JSON kind, by name, saying which
    /// kind arrived and which is wanted.
    ///
    /// THE SAME SILENCE AS AN UNKNOWN KEY, ONE STEP IN, and the half the 2026-09-15 work left open.
    /// A key that passes <see cref="RejectUnknownCaseKeys"/> is then read with
    /// <c>GetValue&lt;string&gt;()</c>, which throws <c>InvalidOperationException: The node must be
    /// of type 'JsonValue'</c> for anything that is not a scalar. Measured 2026-09-15 on
    /// <c>lvai_generate_method_test</c>: <c>"writeField":["Last Count","Pulses Per Revolution"]</c>
    /// - the spelling an author reaches for on discovering that a case cannot seed two fields -
    /// answered with that exception type and nothing else. No case index, no key name, no accepted
    /// shape: a .NET internal surfacing as a tool result, which is precisely what
    /// <c>docs/tool-argument-errors.md</c> exists to stop.
    ///
    /// The older sibling of this check was written for ONE key: <c>expectErrorCode</c> had to be an
    /// unquoted number, because a quoted one was read as nothing and discarded. That was right and
    /// too narrow - every other key had the same hole with a louder failure. It is folded in here
    /// through <paramref name="notes"/> rather than kept beside this as a second implementation.
    /// </summary>
    /// <param name="expected">Key to the JSON kind its value must have.</param>
    /// <param name="notes">
    /// Optional per-key sentence appended to the refusal, for a key whose wrong kind has a reason
    /// worth naming - quoting a number out of habit, say.
    /// </param>
    internal static void RejectWrongCaseValueKinds(
        JsonObject o, int index, IReadOnlyDictionary<string, JsonValueKind> expected,
        IReadOnlyDictionary<string, string>? notes = null)
    {
        foreach (var (key, node) in o)
        {
            if (node is null) continue;
            if (!expected.TryGetValue(key, out var want)) continue;
            var got = node.GetValueKind();
            if (got == want) continue;

            // NOTHING IS TOLERATED, INCLUDING A NUMBER WHERE A STRING BELONGS, and that is a
            // deliberate second thought rather than strictness for its own sake. `"value":12.5`
            // reads naturally for a numeric field and the author's meaning is obvious - but the
            // reader below is GetValue<string>(), which throws on a number node just as it does on
            // an array. Tolerating the kind here without changing every read site would move the
            // raw exception rather than remove it, which is the defect this guard exists for.
            var wanted = want switch
            {
                JsonValueKind.String => "a STRING",
                JsonValueKind.Number => "a NUMBER - unquoted",
                JsonValueKind.Object => "an OBJECT",
                _ => want.ToString(),
            };
            throw new ArgumentException(
                $"casesJson[{index}] gives \"{key}\" as {got}, and it must be {wanted}. "
                + (got is JsonValueKind.Array
                    ? "A case describes ONE assertion, so no key takes a list; write one case per "
                      + "thing you want to assert. "
                    : got is JsonValueKind.Number && want == JsonValueKind.String
                        ? "Quote it - every value in a case is a string, whatever the field's own "
                          + "type is. "
                        : "")
                + (notes is not null && notes.TryGetValue(key, out var note) ? note : ""));
        }
    }

    /// <summary>
    /// One call a case makes BEFORE the subject: another VI, by path, with literal inputs. Its
    /// `error out` feeds the next call's `error in`, which is what orders them - so a round trip
    /// (write, then read back) or a reset-then-transaction is one case. Added 2026-09-25 after
    /// the third ATM cold build hand-wrote three suites for exactly those two shapes.
    /// </summary>
    internal sealed record SetupCall(string ViPath, Dictionary<string, string> Inputs);

    /// <summary>A setup VI as the test calls it: its Call target and its own terminals.</summary>
    internal sealed record SetupShape(string Target, IReadOnlyList<Terminal> Terminals);

    /// <summary>
    /// A case that leaves a REQUIRED input of the subject unwired: the test VI would be written and
    /// broken ("required input 'Text' is not wired"), reported only after LabVIEW read it. Refused
    /// before anything is written, naming case and terminal (loop re-test of 2026-11-30). `error in`
    /// is left out - the generator wires a no-error constant into it.
    /// </summary>
    internal static string? RequiredInputFault(IReadOnlyList<Case> cases, IReadOnlyList<Terminal> terminals)
    {
        var missing = cases.SelectMany(c => terminals
                .Where(t => t.IsInput && t.Required && !ConnectorPane.IsErrorIn(t.Name) && !c.Inputs.ContainsKey(t.Name))
                .Select(t => $"case '{c.Label}' leaves '{t.Name}' unwired"))
            .ToList();
        return missing.Count == 0
            ? null
            : "The subject marks these inputs REQUIRED, and a call that leaves one unwired is broken: " +
              string.Join("; ", missing) + ". Give each case a value for them.";
    }

    internal sealed record Case(string Label, Dictionary<string, string> Inputs,
                               Dictionary<string, string> Expect,
                               IReadOnlyList<SetupCall>? Setup = null, double? Tolerance = null)
    {
        public IReadOnlyList<SetupCall> Calls => Setup ?? [];

        /// <summary>Every key a case may carry. Anything else is refused by name.</summary>
        private static readonly HashSet<string> CaseKeys =
            new(StringComparer.Ordinal) { "label", "inputs", "expect", "setup", "tolerance" };

        /// <summary>
        /// Only <c>label</c>. <c>inputs</c> and <c>expect</c> are deliberately absent: <see
        /// cref="Map"/> already refuses a non-object for those with a BETTER message - it names
        /// them as maps of terminal name to value, which is the thing the author has to picture -
        /// and it is covered by its own test. The shared guard exists to close a hole, not to win
        /// a turf war with a check that is doing the job properly; adding it here would only
        /// replace a specific message with a generic one.
        /// </summary>
        private static readonly Dictionary<string, JsonValueKind> Kinds = new(StringComparer.Ordinal)
        {
            ["label"] = JsonValueKind.String,
            ["setup"] = JsonValueKind.Array,
            ["tolerance"] = JsonValueKind.Number,
        };

        public static List<Case> ParseAll(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new ArgumentException("casesJson is empty; a test needs at least one case.");

            JsonNode? parsed;
            try { parsed = JsonNode.Parse(json); }
            catch (System.Text.Json.JsonException bad)
            { throw new ArgumentException($"casesJson is not JSON: {bad.Message}"); }

            if (parsed is not JsonArray array || array.Count == 0)
                throw new ArgumentException(
                    "casesJson must be a non-empty JSON array of case objects, e.g. " +
                    "[{\"label\":\"boiling point\",\"inputs\":{\"celsius\":\"100\"}," +
                    "\"expect\":{\"fahrenheit\":\"212\"}}].");

            return [.. array.Select((entry, i) => One(entry, i))];
        }

        private static Case One(JsonNode? entry, int index)
        {
            if (entry is not JsonObject o)
                throw new ArgumentException($"casesJson[{index}] is not an object.");

            RejectUnknownCaseKeys(o, index, CaseKeys,
                "This tool tests a PLAIN VI: a case names the terminals to set in \"inputs\" and " +
                "the ones to assert in \"expect\", both as terminal-name-to-value objects. To " +
                "test a class's accessors use lvai_generate_class_test, and for its methods " +
                "lvai_generate_method_test - those take different case shapes.");
            RejectWrongCaseValueKinds(o, index, Kinds);

            var label = o["label"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(label))
                throw new ArgumentException(
                    $"casesJson[{index}] has no \"label\". The label is what names the case in the " +
                    "JUnit report, so a nameless case is unreadable when it fails.");

            var expect = Map(o["expect"], index, "expect");
            if (expect.Count == 0)
                throw new ArgumentException(
                    $"casesJson[{index}] asserts nothing: \"expect\" is missing or empty. A case " +
                    "that calls the subject and checks no output always passes.");

            double? tolerance = null;
            if (o["tolerance"] is JsonValue t)
            {
                var value = t.GetValue<double>();
                if (!double.IsFinite(value) || value < 0)
                    throw new ArgumentException(
                        $"casesJson[{index}] \"tolerance\" is {value}; it is the largest absolute " +
                        "difference a floating-point expectation may have, so it must be 0 or more.");
                tolerance = value;
            }

            return new Case(label, Map(o["inputs"], index, "inputs"), expect,
                            SetupOf(o["setup"] as JsonArray, index), tolerance);
        }

        internal static List<SetupCall> SetupOf(JsonArray? setup, int index)
        {
            var calls = new List<SetupCall>();
            foreach (var (entry, i) in (setup ?? []).Select((e, i) => (e, i)))
            {
                if (entry is not JsonObject call)
                    throw new ArgumentException(
                        $"casesJson[{index}] \"setup\"[{i}] is not an object of \"vi\" and \"inputs\".");
                var unknown = call.Select(p => p.Key).Where(k => k is not ("vi" or "inputs")).ToList();
                if (unknown.Count > 0)
                    throw new ArgumentException(
                        $"casesJson[{index}] \"setup\"[{i}] carries {string.Join(", ", unknown.Select(u => $"\"{u}\""))}; " +
                        "a setup call takes only \"vi\" (the VI's absolute path) and \"inputs\" " +
                        "(its terminal names to literal values).");
                if (call["vi"] is not JsonValue vi || vi.GetValueKind() != JsonValueKind.String ||
                    vi.GetValue<string>() is not { Length: > 0 } path || !Path.IsPathRooted(path))
                    throw new ArgumentException(
                        $"casesJson[{index}] \"setup\"[{i}] needs \"vi\": the ABSOLUTE path of the VI to call.");
                calls.Add(new SetupCall(path, Map(call["inputs"], index, $"setup[{i}].inputs")));
            }
            return calls;
        }

        private static Dictionary<string, string> Map(JsonNode? node, int index, string key)
        {
            var map = new Dictionary<string, string>();
            if (node is null) return map;
            if (node is not JsonObject o)
                throw new ArgumentException(
                    $"casesJson[{index}] \"{key}\" is not an object of terminal name to value.");

            foreach (var (name, value) in o)
                map[name] = value switch
                {
                    null => throw new ArgumentException(
                        $"casesJson[{index}] \"{key}\" has a null value for '{name}'."),
                    // structure, not text: ["Source,Event","Tank 0,High"] is two strings
                    JsonArray or JsonObject => AixmlLiteral(value),
                    _ => value.ToString(),
                };
            return map;
        }
    }

    internal sealed record Terminal(string Name, string Type, bool IsInput, string? Connection = null,
                                    string? TypedefPath = null)
    {
        /// <summary>An omitted `connection` is how LabVIEW writes REQUIRED.</summary>
        public bool Required => Connection is null ||
                                string.Equals(Connection, "required", StringComparison.OrdinalIgnoreCase);

        public static List<Terminal> From(JsonArray? terminals) =>
            [.. (terminals ?? []).Select(t => new Terminal(
                t!["name"]!.GetValue<string>(),
                t["type"]!.GetValue<string>(),
                t["direction"]!.GetValue<string>() == "input",
                t["connection"]?.GetValue<string>(),
                t["typedefPath"]?.GetValue<string>()))];
    }

    /// <summary>
    /// A case's input constant, named after the terminal it feeds - and, when that terminal is a
    /// TYPEDEF, bound to it with ctl= so lvai_generate_vi replaces it from the .ctl (step
    /// controlLook). Before 2026-11-30 every case's constant was the bare type and carried the
    /// same label, so lvai_bind_typedef_constants - which finds a constant by label - reached only
    /// the first, and the dots on the others stayed (integration test, F7: three `Mode` constants).
    /// </summary>
    internal static string InputConstant(int uid, Terminal terminal, string value, string? label = null)
    {
        var line = Constant(uid, terminal.Type, ValueFor(terminal.Type, value), label ?? terminal.Name);
        return terminal.TypedefPath is { Length: > 0 } ctl && File.Exists(ctl)
            ? line.Replace(" type=\"", $" ctl=\"{EscapeValue(Path.GetFullPath(ctl))}\" type=\"")
            : line;
    }

    /// <summary>
    /// The names in the cases a Call to the subject cannot wire: a typo or a stale case list
    /// (no such terminal), an `inputs` key that is an output or an `expect` key that is an input,
    /// and - measured 2026-10-12 - a front-panel object that is NOT ON THE PANE. Caught here because
    /// LabVIEW's own message names none of them: a typo names the generated constant, and an
    /// off-pane `Stop` came back as `Error 1 ... An input parameter is invalid`.
    ///
    /// AN `inputs` KEY NAMING AN OUTPUT USED TO VANISH: TestAixml walks the subject's INPUTS and
    /// looks each up in the case, so the value was never read and the case ran on the default.
    /// <paramref name="terminals"/> are the pane terminals the Call lists;
    /// <paramref name="offPane"/> the panel objects it must not - the rule itself is
    /// <c>ViTerminals.CheckCallNames</c>, shared with lvai_generate_method_test.
    /// </summary>
    internal static ViTerminals.CallNameCheck CaseNames(
        IReadOnlyList<Case> cases, string viName, IReadOnlyList<Terminal> terminals,
        IReadOnlyList<Terminal> offPane) =>
        ViTerminals.CheckCallNames(viName,
            [.. terminals.Select(t => (t.Name, t.IsInput))],
            [.. offPane.Select(t => (t.Name, t.IsInput))],
            cases.SelectMany(c => c.Inputs.Keys),
            cases.SelectMany(c => c.Expect.Keys));

    private static readonly HashSet<string> FloatTypes =
        new(StringComparer.Ordinal) { "double", "single", "extended" };

    /// <summary>A floating-point scalar: compared with Caraya's Assert Almost Equal_Float.</summary>
    internal static bool IsFloat(string type) => FloatTypes.Contains(type);

    /// <summary>
    /// A floating-point array of any rank (`array{double}`, `array.2{double}`): compared element by
    /// element, every dimension's size included. 2D was left out until the tank-monitor cold build
    /// of 2026-11-01 could not assert the levels its TDMS read-back returned.
    /// </summary>
    internal static bool IsFloatArray(string type) => FloatArrayRank(type) > 0;

    private static readonly System.Text.RegularExpressions.Regex FloatArrayType =
        new(@"^array(?:\.(\d+))?\{(double|single|extended)\}$");

    /// <summary>The rank of a floating-point array type, 0 for anything else.</summary>
    internal static int FloatArrayRank(string type) =>
        FloatArrayType.Match(type) is { Success: true } m
            ? (m.Groups[1].Success ? int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 1)
            : 0;

    /// <summary>
    /// A case whose `tolerance` would compare nothing: none of its expectations is a float or a
    /// 1D float array. Refused rather than ignored - a tolerance that silently does nothing reads
    /// as a looser test than the exact one that actually ran.
    /// </summary>
    internal static string? ToleranceFault(IReadOnlyList<Case> cases, IReadOnlyList<Terminal> terminals)
    {
        foreach (var test in cases.Where(c => c.Tolerance is not null))
        {
            var types = test.Expect.Keys
                .Select(name => terminals.FirstOrDefault(t => t.Name == name && !t.IsInput))
                .Where(t => t is not null).Select(t => t!).ToList();
            if (!types.Any(t => IsFloat(t.Type) || IsFloatArray(t.Type)))
                return $"Case '{test.Label}' carries a \"tolerance\", and none of its expectations is " +
                       $"a floating-point scalar or a 1D floating-point array ({string.Join(", ", types.Select(t => $"'{t.Name}' {t.Type}"))}), " +
                       "so it would compare nothing. Drop it, or expect a float output.";
        }
        return null;
    }

    // ------------------------------------------------------------------ answer

    private static string Outcome(bool ok, string? failedAt, JsonArray steps, Stopwatch total,
                                  string testViPath, string? aixmlPath, string note,
                                  JsonNode? callTargets = null, JsonObject? route = null,
                                  JsonArray? expectedConstants = null, JsonObject? refusal = null)
    {
        var result = new JsonObject
        {
            ["ok"] = ok,
            ["failedAtStep"] = failedAt,
            ["testViPath"] = testViPath,
            ["testViExistsNow"] = File.Exists(testViPath),
            ["aixml"] = aixmlPath,
            ["callTargets"] = callTargets,
        };
        // Which names the cases got wrong and what the pane DOES carry, as data.
        if (refusal is not null) result["refusal"] = refusal;
        // Which constant to break for a negative control, by lvai_set_constant.
        if (expectedConstants is not null) result["expectedConstants"] = expectedConstants;
        // Which route ran, and when it was the placeholder one, why the direct one did not.
        if (route is not null) result["route"] = route.DeepClone();
        var size = GeneratedDiagramSize(steps);
        if (size is not null) result["diagramSize"] = size;
        result["steps"] = steps;
        result["totalElapsedMs"] = total.ElapsedMilliseconds;
        result["note"] = note + TestSizeNote(size);
        return Json.Document(result);
    }

    /// <summary>
    /// The test VI's own `diagramSize`, lifted out of its generate step - or null when that step
    /// did not measure. A generated TEST VI is a deliverable like any other and has the same
    /// 1920 x 1080 budget: the sixth ATM build (2026-09-26) produced a thirteen-case method test of
    /// 4345 x 4084 px, and nothing said so, because the test generators passed
    /// <c>measureDiagram: false</c> on the grounds that a test VI was internal.
    /// </summary>
    internal static JsonObject? GeneratedDiagramSize(JsonArray steps)
    {
        // a re-measure after a later layout wins: that is the diagram the caller gets
        if (steps.OfType<JsonObject>().LastOrDefault(s => s["step"]?.GetValue<string>() == "diagramSize")
            is { } final && final["size"] is JsonObject after)
            return (JsonObject)after.DeepClone();
        return steps.OfType<JsonObject>()
             .LastOrDefault(s => s["step"]?.GetValue<string>() == "generate")?["answer"]
             is JsonObject answer && answer["diagramSize"] is JsonObject size
            ? (JsonObject)size.DeepClone()
            : null;
    }

    /// <summary>
    /// Measures the test VI again when a step AFTER the generate laid its diagram out once more -
    /// the swap or seeds step's own clean-up. Until 2026-10-17 `diagramSize` was the generate
    /// step's render, taken before that layout: a grpc build reported 758 x 462 and 668 x 527 for
    /// diagrams the later layout made 876 x 509 and 1080 x 264. Adds nothing when nothing was
    /// measured to begin with (measureDiagram: false) or no later step laid the diagram out.
    /// </summary>
    internal static async Task AddFinalDiagramSizeAsync(LvaiConnection connection, JsonArray steps,
                                                       string viPath, int timeoutSeconds,
                                                       CancellationToken ct)
    {
        var list = steps.OfType<JsonObject>().ToList();
        var generate = list.FindLastIndex(s => s["step"]?.GetValue<string>() == "generate");
        if (generate < 0 || (list[generate]["answer"] as JsonObject)?["diagramSize"] is not JsonObject) return;
        var laidOutLater = list.Skip(generate + 1)
            .Any(s => (s["answer"] as JsonObject)?["cleanUpDiagram"] is JsonObject);
        if (!laidOutLater) return;
        var size = await new BulkTools(connection).DiagramSizeStepAsync(null, viPath, timeoutSeconds, ct);
        steps.Add(new JsonObject
        {
            ["step"] = "diagramSize",
            ["size"] = size,
            ["note"] = "Measured again after the layout a later step ran; this is the size reported.",
        });
    }

    /// <summary>The `measureDiagram` switch of the three Caraya test generators.</summary>
    internal const string MeasureTestDiagramDescription = """
        Lay out the test VI's diagram and report its `diagramSize` against the 1920 x 1080 budget;
        false skips the render AND the layout.
        """;

    /// <summary>What to do when a generated test VI is over the size budget, or "" when it is not.</summary>
    internal static string TestSizeNote(JsonObject? size) =>
        size?["withinBudget"]?.GetValue<bool>() is false
            ? $" THE TEST VI IS OVER THE 1920 x 1080 BUDGET: {size["width"]} x {size["height"]} px. " +
              "Every case adds its own row of calls and assertions, so the height grows with the " +
              "case count - measured 2026-09-26, 13 cases gave 4084 px, about 310 px per case. " +
              "Split the cases over several test VIs of about three each and list them all in one " +
              "runner; what the suite asserts does not change."
            : "";

    private static JsonNode? Read(string answer)
    {
        try { return JsonNode.Parse(answer); }
        catch (System.Text.Json.JsonException) { return null; }
    }

    internal static string Escape(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

    /// <summary>
    /// XML escaping PLUS the AIXML backslash escape, for a raw literal going into a
    /// <c>value=</c> attribute.
    ///
    /// A BACKSLASH IN A `value` IS AN ESCAPE INTRODUCER, NOT DATA. Measured 2026-09-07 on two
    /// one-constant probes: <c>value="Bicycle\5CTest Bicycle.vi"</c> validates in 72 ms, and the
    /// same string with a raw backslash is <c>Error 42 ... "values in the input are not escaped
    /// correctly"</c>, which names the offending string and nothing else.
    ///
    /// It shipped as a defect in <see cref="CarayaRunnerAixml"/>: a test VI in a SUBFOLDER of the
    /// runner's own directory produces a relative path with a separator in it, and the whole
    /// runner was then refused. A flat <c>Tests\</c> folder never hits it - which is why it
    /// survived until the one-agent-one-output-directory rule forced per-class subfolders.
    ///
    /// ONLY THE BACKSLASH. A raw <c>:</c> has never been measured failing here, and the
    /// validator's own message names backslashes alone; escaping the colon as well would be an
    /// unmeasured change to every value this generator writes. <see cref="Escape"/> stays as it
    /// is for <c>target=</c> and <c>fields=</c>, whose callers pass strings that ALREADY carry
    /// <c>\3A</c> escapes - putting this on those would double-escape them.
    ///
    /// AND A LINE BREAK OR A TAB IS A CHARACTER REFERENCE, because XML attribute normalisation
    /// turns a RAW one into a SPACE before LabVIEW ever sees it. Found 2026-09-25 by a Caraya agent
    /// on the ATM build: `Your Balance Is:\n$ 550.00` arrived as `Your Balance Is: $ 550.00`, so
    /// exactly the multi-line expectations failed while every single-line one passed. Measured the
    /// same day on one probe VI, with the raw newline as the control arm: `&amp;#10;` gave a
    /// three-character `a\nb`, `&amp;#13;&amp;#10;` four characters, `&amp;#9;` three with no space,
    /// and the raw newline a space at offset 1. The caller cannot pre-escape it either - LabVIEW's
    /// own `\0A` spelling would come out of the backslash rule above as `\5C0A`.
    /// </summary>
    internal static string EscapeValue(string value) =>
        ControlCharacter.Replace(
            AuthoredEscape.Replace(Escape(value), "\\5C")
                         .Replace("\r", "&#13;").Replace("\n", "&#10;").Replace("\t", "&#9;"),
            m => $"\\{(int)m.Value[0]:X2}");

    /// <summary>
    /// Any other CONTROL CHARACTER (ESC, ETB, ...) is written as AIXML's `\1B`: raw in an attribute
    /// it is not XML at all, and a test case with ESC in a string - the 2026-11-28 request's point
    /// 15 - made the whole test document "not well-formed XML" and wrote no test VI (loop
    /// re-test of 2026-11-30). Replaced AFTER the backslash rule, so its own backslash stays.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex ControlCharacter =
        new("[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F]");

    /// <summary>
    /// A backslash that does NOT already start AIXML's `\2C` (comma) or `\5C` (backslash). Those two
    /// are the author writing AIXML and pass through: `[Source\2CEvent,plain]` is two strings, the
    /// first with a comma in it, on both backends (measured 2026-11-01). Escaping them as well
    /// turned it into the text `Source\2CEvent`, and a Caraya agent's assertion failed against a
    /// correct subject - the tank-monitor cold build. A JSON array in the case is the other way to
    /// write such a value (<see cref="Case"/>).
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex AuthoredEscape =
        new(@"\\(?!2C|5C)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// A case value given as JSON structure, as the AIXML literal of it: an array is `[...]`, an
    /// object is a cluster `[...]` in its field order, a string element escapes `\` as `\5C` and
    /// `,` as `\2C`, a boolean is lower case and a number keeps its JSON text.
    /// </summary>
    internal static string AixmlLiteral(JsonNode? node) => node switch
    {
        null => "",
        JsonArray items => "[" + string.Join(",", items.Select(AixmlLiteral)) + "]",
        JsonObject fields => "[" + string.Join(",", fields.Select(f => AixmlLiteral(f.Value))) + "]",
        JsonValue v when v.GetValueKind() == JsonValueKind.String =>
            v.GetValue<string>().Replace("\\", "\\5C").Replace(",", "\\2C"),
        JsonValue v when v.GetValueKind() is JsonValueKind.True or JsonValueKind.False =>
            v.GetValue<bool>() ? "true" : "false",
        _ => node.ToJsonString(),
    };
}
