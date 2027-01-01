using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// <c>lvai_finish_build</c> - everything that follows the last builder of a multi-VI build, in one call and
/// from the BUILD CONTRACT. ATM run cold-9 did it in eleven calls and 2:15 min, with the file lists written by
/// hand from a shell listing, although the contract names every one of them (docs/build-contract.md §11).
/// It adds no way of its own to write a library or a project: each step is the tool that did it before.
/// </summary>
[McpServerToolType]
internal sealed class FinishBuildTools
{
    internal const string RunnerName = "Run All Tests.vi";
    internal const string TypedefFolder = "Typedefs";

    /// <summary>One library the build creates or fills: its file and its members by virtual folder ("" = the root).</summary>
    internal sealed record LibraryJob(string Path, bool Exists, IReadOnlyDictionary<string, List<string>> Folders)
    {
        public IEnumerable<string> Members => Folders.SelectMany(f => f.Value);
    }

    /// <summary>What the contract says the closing step has to do; files as absolute paths.</summary>
    internal sealed record Closing(
        IReadOnlyList<string> TopLevel, IReadOnlyList<string> TestFolderVis, IReadOnlyList<string> Suite,
        string? Runner, IReadOnlyList<LibraryJob> Libraries, IReadOnlyList<string> Check,
        IReadOnlyList<string> Missing, IReadOnlyList<string> Stubs, IReadOnlyList<string> AddedToSuite);

    [McpServerTool(Name = "lvai_finish_build", Destructive = true, OpenWorld = true,
                   Title = "Finish a multi-VI build from its contract: project, library, tests, checks")]
    [Description("""
        Build: the CLOSING STEP of a build made against a build contract, in ONE call, after the last
        agent reported. MUTATING, and it RUNS the tests. In order: the top-level VIs and every VI of the test folders
        are listed in the project; the library the contract names as `owner` is created with its VIs and the
        contract's typedefs, one virtual folder per disk folder (or takes what it lacks); one Caraya
        runner over all test VIs of `testAgents` (`Run All Tests.vi`) is generated - a `Test *.vi` an agent added
        beside its `writes` included (`addedToSuite`); every contract VI's
        Execution State is read; the suite is run; the panes are compared with the contract.
        Refused with nothing written while a VI is missing or still a stub (`notReady`). A failed step ends the
        call (`failedAtStep`); failing tests do not. Call it again after a fix: what is done already is kept.
        `ok` means all of it held. It does not drive the application: do that with lvai_running_vi afterwards.
        Answers `stillRunning` with a jobId when it takes longer than the client waits.
        """)]
    public async Task<string> FinishBuildAsync(
        [Description("Absolute path to the contract JSON (build-contract.json)")] string contractPath,
        [Description("Description of a library this call creates; omit for one made from the contract's `application`")]
        string? libraryDescription = null,
        [Description("""
            Further EXISTING files for the library, one absolute path per line - its classes above all, which
            the contract names only as owners. Needs a contract with exactly one library.
            """)]
        string? alsoInLibrary = null,
        [Description("Run the suite (default true); false only generates the runner")] bool runTests = true,
        [Description("Local budget in seconds, per step")] int timeoutSeconds = 300,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(async () =>
        {
            if (!File.Exists(contractPath))
                return Json.Error("fileNotFound", $"No contract at '{contractPath}'.", new { contractPath });
            BuildContract.Document doc;
            try { doc = BuildContract.Parse(await File.ReadAllTextAsync(contractPath, ct), contractPath); }
            catch (ArgumentException e) { return Json.Error("badContract", e.Message, new { contractPath }); }
            if (doc.Project is not { Length: > 0 } || Path.GetFullPath(Path.Combine(doc.Root, doc.Project)) is not { } project
                || !File.Exists(project))
                return Json.Error("noProject", "The contract names no `project` that exists on disk, and everything here is " +
                                               "listed in one. Nothing was written.", new { contractPath, doc.Project });

            var extra = (alsoInLibrary ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(Path.GetFullPath).ToList();
            if (extra.Where(f => !File.Exists(f)).ToList() is { Count: > 0 } absent)
                return Json.Error("fileNotFound", "alsoInLibrary names files that do not exist. Nothing was written.", new { absent });
            var plan = PlanOf(doc, extra, out var refusal);
            if (plan is null) return Json.Error("badArguments", refusal! + " Nothing was written.", new { contractPath });
            if (plan.Missing.Count + plan.Stubs.Count > 0)
                return Json.Error("notReady",
                    "The build is not finished: " + string.Join("; ", new[]
                    {
                        plan.Missing.Count > 0 ? "not on disk: " + string.Join(", ", plan.Missing) : null,
                        plan.Stubs.Count > 0 ? "still a contract stub: " + string.Join(", ", plan.Stubs) : null,
                    }.OfType<string>()) + ". Nothing was written.",
                    new { missing = plan.Missing, stubs = plan.Stubs });

            var total = Stopwatch.StartNew();
            var answer = new JsonObject { ["ok"] = false, ["failedAtStep"] = null, ["contractPath"] = contractPath };
            var ms = new JsonObject();
            var gate = new object();
            string Failed(string step, JsonNode? detail)
            {
                answer["failedAtStep"] = step;
                answer["failure"] = detail?.DeepClone();
                answer["ms"] = ms;
                return Json.Document(answer);
            }
            async Task<JsonObject> Timed(string step, Func<Task<JsonObject>> work)
            {
                var clock = Stopwatch.StartNew();
                try { return await work(); }
                finally { lock (gate) ms[step] = (ms[step]?.GetValue<long>() ?? 0) + clock.ElapsedMilliseconds; }
            }

            // ---- 1. the runner, composed while the project and the library are written: it names the
            // test VIs by path only, so neither changes it (14 s of the first measured call, 61 s).
            // IN FILES ONLY: reading its state and size meanwhile made it and the library wait for each
            // other in LabVIEW, 27 s for a library step that takes 17 alone (2026-12-31). Its state is read
            // with the others below.
            var composing = plan.Runner is not { } runner ? null
                : Timed("runner", async () =>
                {
                    GenerationSchedule.LabviewDeferred.Value = true;
                    if (!File.Exists(runner)) StaleInMemoryGuard.NeverOpened.Value = runner;
                    return Read(await new TestTools().GenerateCarayaTestRunnerAsync(
                        string.Join('\n', plan.Suite), runner, timeoutSeconds: timeoutSeconds, ct: ct));
                });
            async Task<string> FailedAfterRunner(string step, JsonNode? detail)
            {
                if (composing is not null) await composing;   // no composition outlives the answer
                return Failed(step, detail);
            }

            // ---- 2. listed BEFORE the library: a caller the project does not list may stay on the old link
            var listed = new JsonObject();
            answer["listed"] = listed;
            async Task<JsonObject?> List(string folder, IReadOnlyList<string> vis)
            {
                if (vis.Count == 0) return null;
                var step = await Timed("project", () => new TestTools().ListInProjectAsync(project, folder, vis, timeoutSeconds, ct,
                    reopen: false, moveTargetLevel: folder.Length > 0));
                var there = LvClass.ListedVis(project).Select(v => Path.GetFileName(v.Url.Replace('/', '\\')))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var notListed = vis.Where(v => !there.Contains(Path.GetFileName(v))).ToList();
                if (notListed.Count > 0) return step;
                var key = folder.Length == 0 ? "topLevel" : folder;
                listed[key] = (listed[key]?.GetValue<int>() ?? 0) + vis.Count;
                return null;
            }
            var others = plan.TestFolderVis.Where(v => !string.Equals(v, plan.Runner, StringComparison.OrdinalIgnoreCase)).ToList();
            if ((await List("", plan.TopLevel) ?? await List("Tests", others)) is { } unlisted)
                return await FailedAfterRunner("project", unlisted);

            // ---- 3. the library, its members and its folders
            var libraries = new JsonArray();
            if (plan.Libraries.Count > 0) answer["libraries"] = libraries;
            foreach (var job in plan.Libraries)
            {
                var entry = new JsonObject { ["path"] = job.Path, ["created"] = !job.Exists };
                libraries.Add((JsonNode)entry);
                using var turn = OwnerTurn.Hold(job.Path);
                var items = new JsonArray([.. job.Members.Select(m => (JsonNode)new JsonObject { ["path"] = m })]);
                if (items.Count > 0 || !job.Exists)
                {
                    var made = await Timed("library", async () => Read(job.Exists
                        ? await new LibraryTools().AddToLibraryAsync(job.Path, items.ToJsonString(), timeoutSeconds: timeoutSeconds, ct: ct,
                            projectPath: project)
                        : await new LibraryCreateTools().CreateLibraryAsync(job.Path, project,
                            libraryDescription is { Length: > 0 } ? libraryDescription : DefaultDescription(doc), items.ToJsonString(),
                            timeoutSeconds, ct)));
                    if (!Ok(made)) return await FailedAfterRunner("library", made);
                    foreach (var key in new[] { "callersLeftBroken", "callersLeftUnrelinked", "fileRouteSkipped" })
                        if (made[key] is { } kept) entry[key] = kept.DeepClone();
                    ByProductsApart(entry, doc.Root);
                }
                var folders = new JsonObject();
                foreach (var (folder, files) in job.Folders)
                {
                    folders[folder.Length == 0 ? "(root)" : folder] = files.Count;
                    if (folder.Length == 0) continue;
                    var moved = await Timed("folders", async () => Read(await new FolderTools().MoveToFolderAsync(job.Path, folder,
                        new JsonArray([.. files.Select(f => (JsonNode)Path.GetFileName(f))]).ToJsonString(),
                        checkUnsaved: false, timeoutSeconds: timeoutSeconds, ct: ct)));
                    if (!Ok(moved)) return await FailedAfterRunner("folders", moved);
                }
                entry["added"] = folders;
            }

            if (composing is not null)
            {
                if (await composing is var made && !Ok(made)) return Failed("runner", made);
                if (await List("Tests", [plan.Runner!]) is { } runnerUnlisted) return Failed("project", runnerUnlisted);
            }

            // ---- 4. the panes, from the files, while LabVIEW loads and runs the rest
            var panes = Timed("contract", async () => Read(await new BuildContractTools().CheckBuildContractAsync(
                contractPath, "verify", timeoutSeconds: timeoutSeconds, ct: ct)));

            // ---- 5. the states BEFORE the suite: a VI the suite reserves reads 3, whatever its diagram is
            List<string> check = plan.Runner is null ? [.. plan.Check] : [.. plan.Check, plan.Runner];
            var states = await Timed("execState", async () => Read(await new ExecStateTools().ExecStateAsync(
                viPaths: string.Join('\n', check), timeoutSeconds: timeoutSeconds, ct: ct)));
            var (checkedCount, notRunnable) = States(states);
            answer["execState"] = new JsonObject
            {
                ["checked"] = checkedCount, ["of"] = check.Count,
                ["notRunnable"] = notRunnable,
            };
            if (checkedCount == 0 && check.Count > 0) answer["execState"]!["answer"] = states.DeepClone();
            var statesOk = checkedCount == check.Count && notRunnable.Count == 0;

            // ---- 6. the suite
            var testsOk = true;
            if (plan.Runner is not null)
            {
                if (runTests)
                {
                    var run = await Timed("tests", async () => Read(await new CarayaRunTools().RunCarayaTestsAsync(plan.Runner, ct: ct)));
                    testsOk = Ok(run);
                    answer["tests"] = SuiteAnswer(run, plan.Runner, plan.Suite.Count);
                }
                else answer["tests"] = new JsonObject { ["notRun"] = true, ["runnerViPath"] = plan.Runner, ["testVis"] = plan.Suite.Count };
                if (plan.AddedToSuite.Count > 0)
                    answer["tests"]!["addedToSuite"] = new JsonArray([.. plan.AddedToSuite.Select(n => (JsonNode)n!)]);
            }

            var verified = await panes;
            var contract = new JsonObject();
            foreach (var key in new[] { "matched", "differs", "unreadable", "existsOnly" }) contract[key] = verified[key]?.DeepClone();
            if (!Ok(verified))
                contract["results"] = verified["results"] is JsonArray results
                    ? new JsonArray([.. results.Where(r => r?["status"]?.GetValue<string>() is not ("match" or "exists")).Select(r => r?.DeepClone())])
                    : verified.DeepClone();
            answer["contract"] = contract;

            answer["ok"] = statesOk && testsOk && Ok(verified);
            answer["failedAtStep"] = !statesOk ? "execState" : !testsOk ? "tests" : !Ok(verified) ? "contract" : null;
            answer["ms"] = ms;
            answer["totalElapsedMs"] = total.ElapsedMilliseconds;
            answer["next"] = "The project is closed. Drive the application with lvai_running_vi (steps) - nothing here did.";
            return Json.Document(answer);
        });

    internal static string DefaultDescription(BuildContract.Document doc) =>
        $"VIs and type definitions of {(doc.Application is { Length: > 0 } a ? a : Path.GetFileNameWithoutExtension(doc.Project))}.";

    private static JsonObject Read(string answer) => JsonNode.Parse(answer) as JsonObject ?? new JsonObject { ["answer"] = answer };

    /// <summary>
    /// What the closing step says about the suite. A suite that is not green keeps the runner's own
    /// `error out`: run 13's answer said "Read runnerErrorOut" and left it out, so nobody could (2026-12-30).
    /// </summary>
    internal static JsonObject SuiteAnswer(JsonObject run, string runner, int testVis)
    {
        var tests = new JsonObject { ["ok"] = Ok(run), ["runnerViPath"] = runner, ["testVis"] = testVis };
        string[] keys = ["tests", "failures", "errors", "failing", "reportPath", "error", "errorKind", "repeated"];
        foreach (var key in Ok(run) ? keys : [.. keys, "note", "runnerErrorOut", "foreground"])
            if (run[key] is { } kept) tests[key] = kept.DeepClone();
        return tests;
    }

    /// <summary>
    /// Harnesses and scaffolds the builders left in the build's Scratch folder call the classes too and
    /// stay on the old link; nobody runs them again. They are counted, not listed, so a name under
    /// `callersLeftBroken` is one to act on (three of three were by-products, twice, 2026-12-31).
    /// </summary>
    internal static void ByProductsApart(JsonObject entry, string root)
    {
        if (entry["callersLeftBroken"] is not JsonArray broken) return;
        var scratch = Path.Combine(root, "Scratch") + Path.DirectorySeparatorChar;
        var paths = broken.Select(n => n!.GetValue<string>()).ToList();
        var kept = paths.Where(p => !p.StartsWith(scratch, StringComparison.OrdinalIgnoreCase)).ToList();
        if (kept.Count == paths.Count) return;
        if (kept.Count == 0) entry.Remove("callersLeftBroken");
        else entry["callersLeftBroken"] = new JsonArray([.. kept.Select(p => (JsonNode)p)]);
        entry["scratchLeftBroken"] = paths.Count - kept.Count;
    }

    private static bool Ok(JsonObject answer) => answer["ok"] is JsonValue v && v.TryGetValue<bool>(out var ok) && ok;

    /// <summary>How many states were read, and the VIs whose state is not a running or runnable one.</summary>
    internal static (int Checked, JsonArray NotRunnable) States(JsonObject answer)
    {
        var entries = answer["results"] is JsonArray many ? many.OfType<JsonObject>().ToList() : [answer];
        var bad = new JsonArray();
        var read = 0;
        foreach (var e in entries)
        {
            if (e["execState"] is not JsonValue v || !v.TryGetValue<int>(out var state)) continue;
            if (state >= 0) read++;
            if (state <= 0) bad.Add((JsonNode)new JsonObject
            {
                ["viPath"] = e["viPath"]?.DeepClone(), ["execState"] = state, ["errors"] = e["errors"]?.DeepClone(),
            });
        }
        return (read, bad);
    }

    // ------------------------------------------------------------------ what there is to do

    internal static Closing? PlanOf(BuildContract.Document doc, IReadOnlyList<string> extra, out string? refusal)
    {
        refusal = null;
        var missing = doc.Vis.Where(v => !File.Exists(v.FullPath)).Select(v => v.Path).ToList();
        var stubs = doc.Vis.Where(v => File.Exists(v.FullPath) && BuildContract.IsStubFile(v.FullPath)).Select(v => v.Path).ToList();
        // `existing` code is never moved into a library, nor listed again
        var ours = doc.Vis.Where(v => v.Kind != BuildContract.KindExisting).ToList();

        // ---- the tests: what `writes` names, and every `Test *.vi` beside them - a too wide test VI is split
        // into two by its agent, and the second one's 24 assertions were left out of ATM run cold-11's suite
        var suite = new List<string>();
        var testFolders = new List<string>();
        foreach (var agent in doc.TestAgents)
        {
            var named = doc.Builders.TryGetValue(agent.Builder, out var entry) && entry.Folder is { Length: > 0 } f
                ? Path.GetFullPath(Path.Combine(doc.Root, f)) : null;
            if (named is not null) testFolders.Add(named);
            foreach (var name in agent.Writes)
            {
                var path = named is not null && File.Exists(Path.Combine(named, name)) ? Path.Combine(named, name) : InRoot(doc.Root, name);
                if (path is null) { missing.Add($"{name} ({agent.Builder})"); continue; }
                suite.Add(path);
                testFolders.Add(Path.GetDirectoryName(path)!);
            }
        }
        testFolders = [.. testFolders.Distinct(StringComparer.OrdinalIgnoreCase)];
        var promised = doc.TestAgents.Any(a => a.Writes.Count > 0);
        var added = testFolders.SelectMany(VisIn).Where(LooksLikeATest)
            .Except([.. suite, .. ours.Select(v => v.FullPath)], StringComparer.OrdinalIgnoreCase).ToList();
        suite = [.. suite.Concat(added).Distinct(StringComparer.OrdinalIgnoreCase)];
        var runner = suite.Count == 0 ? null : Path.Combine(CommonFolder(suite), RunnerName);
        var contractVis = ours.Select(v => v.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var inTestFolders = testFolders.SelectMany(VisIn).Where(v => !contractVis.Contains(v))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (runner is not null && !inTestFolders.Contains(runner, StringComparer.OrdinalIgnoreCase)) inTestFolders.Insert(0, runner);
        List<string> addedToSuite = promised ? [.. added.Select(v => Path.GetRelativePath(doc.Root, v))] : [];

        // ---- the libraries: the owners that are a plain `.lvlib`
        var owners = ours.Where(v => v.Owner is { } o && o.EndsWith(".lvlib", StringComparison.OrdinalIgnoreCase) && !o.Contains(':'))
            .GroupBy(v => v.Owner!, StringComparer.OrdinalIgnoreCase).ToList();
        if (extra.Count > 0 && owners.Count != 1)
        {
            refusal = $"alsoInLibrary needs a contract with exactly one library as an `owner`; this one has {owners.Count}.";
            return null;
        }
        var ownedAlready = Members(Directory.Exists(doc.Root)
            ? Directory.EnumerateFiles(doc.Root, "*.lvlib", Everywhere) : []);
        var jobs = new List<LibraryJob>();
        foreach (var group in owners)
        {
            var file = InRoot(doc.Root, group.Key) ?? Path.GetFullPath(Path.Combine(doc.Root, group.Key));
            var folders = new SortedDictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            void Put(string folder, string member)
            {
                if (ownedAlready.Contains(member)) return;
                if (!folders.TryGetValue(folder, out var list)) folders[folder] = list = [];
                if (!list.Contains(member, StringComparer.OrdinalIgnoreCase)) list.Add(member);
            }
            foreach (var vi in group) Put(FolderFor(file, vi.FullPath), vi.FullPath);
            // the typedefs belong to the application's one library; with several the contract does not say to which
            if (owners.Count == 1)
                foreach (var ctl in doc.Typedefs.Values.Select(c => Path.GetFullPath(Path.Combine(doc.Root, c))).Where(File.Exists))
                    Put(TypedefFolder, ctl);
            foreach (var other in extra) Put(FolderFor(file, other), other);
            jobs.Add(new LibraryJob(file, File.Exists(file), folders));
        }

        return new Closing(
            [.. ours.Where(v => v.Owner is null && v.Kind != BuildContract.KindTest && File.Exists(v.FullPath)).Select(v => v.FullPath)],
            inTestFolders, suite, runner, jobs,
            [.. ours.Where(v => File.Exists(v.FullPath)).Select(v => v.FullPath)],
            missing, stubs, addedToSuite);
    }

    private static readonly EnumerationOptions Everywhere = new() { RecurseSubdirectories = true, IgnoreInaccessible = true };

    private static bool LooksLikeATest(string vi) => Path.GetFileName(vi).StartsWith("Test ", StringComparison.OrdinalIgnoreCase);

    /// <summary>The VIs directly in a folder: a sub-folder holds work copies and fixtures.</summary>
    private static IEnumerable<string> VisIn(string folder) => !Directory.Exists(folder) ? []
        : Directory.EnumerateFiles(folder, "*.vi").Order(StringComparer.OrdinalIgnoreCase);

    private static string? InRoot(string root, string name) => !Directory.Exists(root) ? null
        : Directory.EnumerateFiles(root, name, Everywhere)
            .OrderBy(p => p.Count(c => c == '\\')).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).FirstOrDefault();

    /// <summary>The virtual folder of a member: its disk folder's name, or none beside the library itself.</summary>
    private static string FolderFor(string library, string member)
    {
        var folder = Path.GetDirectoryName(member)!;
        // a class stands in a folder of its own name; the one above says what it is for
        if (member.EndsWith(".lvclass", StringComparison.OrdinalIgnoreCase)
            && string.Equals(Path.GetFileName(folder), Path.GetFileNameWithoutExtension(member), StringComparison.OrdinalIgnoreCase))
            folder = Path.GetDirectoryName(folder)!;
        return string.Equals(folder, Path.GetDirectoryName(library), StringComparison.OrdinalIgnoreCase) ? "" : Path.GetFileName(folder);
    }

    private static string CommonFolder(IReadOnlyList<string> files)
    {
        var common = Path.GetDirectoryName(files[0])!;
        foreach (var file in files)
            while (!file.StartsWith(common.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                common = Path.GetDirectoryName(common)!;
        return common;
    }

    /// <summary>Every file the given libraries list, by absolute path.</summary>
    private static HashSet<string> Members(IEnumerable<string> libraries)
    {
        var members = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var library in libraries)
        {
            try
            {
                foreach (var url in XmlFile.Load(library).Descendants("Item").Select(i => (string?)i.Attribute("URL")).OfType<string>())
                    // a .lvlib's URL is relative to the FILE, so the first `..` leaves its name
                    if (url.StartsWith("../", StringComparison.Ordinal))
                        members.Add(Path.GetFullPath(Path.Combine(library, url.Replace('/', '\\'))));
            }
            catch (Exception e) when (e is IOException or System.Xml.XmlException) { }
        }
        return members;
    }
}
