using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Running a Caraya suite runner and reading what it reported - the JUnit file, never `error out`.
///
/// WHY THIS IS A TOOL. The runner's `error out` is Caraya's own and carries one error for the whole
/// suite: code 7002 when something failed, and a SOURCE that named `Test Channel.vi` while the case
/// that failed was in `Test Channel Defaults.vi` - measured 2026-09-25 on the second
/// TypedefAfterGDevCon build, with a deliberate negative control. Every test agent therefore ran
/// the runner with lvai_run_vi_and_read_values and then read the XML report by hand with a shell,
/// which is two steps and a parser per run, and the first of them tempts a reader towards the wrong
/// file. This runs it once and answers from the report, naming each failing case, its suite and
/// the test VI it lives in - and checks that the report was WRITTEN BY THIS RUN, because an old
/// green report beside a runner that failed to start reads exactly like a pass.
/// </summary>
[McpServerToolType]
internal sealed class CarayaRunTools
{
    [McpServerTool(Name = "lvai_run_caraya_tests", Destructive = true, OpenWorld = true,
                   Title = "Run a Caraya suite runner and read its JUnit report")]
    [Description("""
        Test: RUN a Caraya suite runner (from lvai_generate_caraya_test_runner) and answer from its
        JUnit report: per suite the test and failure counts, every failing case NAMED with its suite
        and test VI. `ok` only when the runner completed, the report was created or changed during
        the run (`reportFresh`), and it has at least one test and no failure or error.
        Executes the code under test.
        The runner's `error out` is NOT the verdict (7002 on any failure, and its source can name
        the wrong VI) - it is under `runnerErrorOut` with `sourceNamesAFailingSuite`. A Caraya
        failure body is just "FAIL", so the case LABEL identifies it.
        A run that ENDS without writing a report (Caraya's own error 1, the first time after the test
        VIs were saved again) is repeated ONCE: `repeated` then holds the first run's `error out`.
        LabVIEW is brought in front of the other programs for the run, and the window that was there comes
        back after it: a test of `Key Focus` fails behind one. `foreground` names the program.
        fixturesJson copies each fixture file over its working copies BEFORE the run, so tests that
        write files start from the same state every time (`fixturesReset`).
        """)]
    public async Task<string> RunCarayaTestsAsync(
        [Description(@"Absolute path to the Caraya runner .vi")] string runnerViPath,
        [Description("""
            The JUnit report path; omit to take the .xml this run wrote beside the runner.
            """)]
        string? reportPath = null,
        [Description("""
            JSON array of {"from":"<file>","to":["<file>",...]}, paths absolute or relative to the
            runner's folder: each "from" is copied over every "to" before the run (folders created).
            """)]
        string? fixturesJson = null,
        [Description("Local budget in seconds - a suite runs every test VI in it")]
        int timeoutSeconds = 600,
        CancellationToken ct = default)
    {
        // Every answer names the backend that ran - the run's own answer had neither field until
        // 2026-10-12, so a suite run on pylabview read exactly like one on grpc.
        return AixmlBackend.Named(await RunCarayaTestsCoreAsync(runnerViPath, reportPath, fixturesJson,
            timeoutSeconds, ct, () => DateTime.UtcNow, (runner, timeout, token) =>
                new RunTools().RunViAndReadValuesAsync(
                    runner, inputsJson: null, timeoutSeconds: timeout, ct: token)), AixmlBackend.Current);
    }

    internal static async Task<string> RunCarayaTestsCoreAsync(
        string runnerViPath, string? reportPath, string? fixturesJson, int timeoutSeconds,
        CancellationToken ct, Func<DateTime> utcNow, Func<string, int, CancellationToken, Task<string>> runVi) =>
        await Rpc.GuardAsync(async () =>
        {
            var runner = Path.GetFullPath(runnerViPath);
            if (!File.Exists(runner))
                return Json.Error("fileNotFound", $"No runner at '{runner}'.", new { runnerViPath });
            var folder = Path.GetDirectoryName(runner)!;

            // ---- the fixtures, all checked before ANY is copied and before the run: a half-reset
            // set is the state the ATM build's forgotten hand reset left behind (2026-10-31).
            List<Fixture> fixtures;
            try { fixtures = ParseFixtures(fixturesJson, folder); }
            catch (ArgumentException bad) { return Json.Error("badArguments", bad.Message); }
            if (fixtures.Where(f => !File.Exists(f.From)).Select(f => f.From).ToArray() is { Length: > 0 } missing)
                return Json.Error("fixtureNotFound",
                    "These fixture sources do not exist, so nothing was reset and nothing ran.",
                    new { missing });
            JsonArray? reset = null;
            if (fixtures.Count > 0)
            {
                try { reset = ResetFixtures(fixtures); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return Json.Error("fixtureResetFailed",
                        $"A fixture could not be copied, so the suite was not run: {e.Message}");
                }
            }

            async Task<Attempt> RunOnceAsync(int budgetSeconds)
            {
                var before = SnapshotReports(folder, reportPath);
                var beside = reportPath is { Length: > 0 } ? SnapshotReports(folder, null) : before;
                var started = utcNow().AddSeconds(-2);   // file-system clock granularity
                var foreground = new LabViewForeground();
                LabViewCom.Foreground.Value = foreground;
                JsonObject? ran;
                try { ran = JsonNode.Parse(await runVi(runner, budgetSeconds, ct)) as JsonObject; }
                finally { LabViewCom.Foreground.Value = null; }
                var found = FindReport(folder, runner, reportPath, started, before);
                // Written, but not where the caller said: another run would put it there again.
                var elsewhere = found.Fresh || reportPath is not { Length: > 0 } ? null
                    : FindReport(folder, runner, null, started, beside) is { Fresh: true } other ? other.Path : null;
                return new(ErrorOut(ran?["values"] as JsonObject), ExecutionProblem(ran), found, elsewhere, foreground);
            }

            var wall = Stopwatch.StartNew();
            var attempt = await RunOnceAsync(timeoutSeconds);

            // ---- CARAYA CAN END ITS RUN WITHOUT WRITING THE REPORT, ONCE: error 1 at `Generate User
            // Event` in its own Send Test Event.vi, a refnum gone stale when the test VIs were saved
            // again. The next run is green (docs/labview-unit-testing.md 4b), and a build's closing step
            // is always that first run after a save - in ATM run 13 it failed a suite of 490 passed tests
            // (2026-12-30). So a run that ENDED without a report is made once more, and the answer says so.
            // Not one that never ended (a hung LabVIEW), and not one the budget has no room for.
            JsonObject? repeated = null;
            var firstMs = wall.ElapsedMilliseconds;
            if (attempt is { ExecutionProblem: null, Report.Fresh: false, WrittenElsewhere: null }
                && firstMs * 2 <= timeoutSeconds * 1000L)
            {
                repeated = new JsonObject
                {
                    ["reason"] = "The first run ended without a new JUnit report, so the suite was run once more.",
                    ["firstRunErrorOut"] = attempt.ErrorOut,
                    ["firstRunMs"] = firstMs,
                };
                if (fixtures.Count > 0)
                {
                    try { ResetFixtures(fixtures); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        return Json.Error("fixtureResetFailed",
                            "The first run ended without a JUnit report, and a fixture could not be copied for the " +
                            $"second one, so the suite has no result: {e.Message}", new { repeated });
                    }
                }
                attempt = await RunOnceAsync(timeoutSeconds - (int)(firstMs / 1000));
            }
            var (errorOut, executionProblem, report, writtenElsewhere, foreground) = attempt;

            var answer = new JsonObject
            {
                ["runnerViPath"] = runner,
                ["elapsedMs"] = wall.ElapsedMilliseconds,
                ["reportPath"] = report.Path,
                ["reportFresh"] = report.Fresh,
                ["fixturesReset"] = reset,
            };
            if (repeated is not null) answer["repeated"] = repeated;
            if (foreground.Describe() is { } windows) answer["foreground"] = windows;
            if (report.Path is null || !report.Fresh)
            {
                answer["ok"] = false;
                answer["runnerErrorOut"] = errorOut;
                var note = report.Path is null
                    ? "The run wrote no JUnit report at the expected location."
                    : "The existing JUnit report did not become fresh during this run.";
                answer["note"] = note + (executionProblem is not null ? " " + executionProblem
                    : writtenElsewhere is not null
                        ? $" It wrote one beside the runner: '{writtenElsewhere}' - leave reportPath out, or name that file."
                        : (repeated is not null ? " Neither did the first run." : "")
                          + " Read runnerErrorOut for errors from the runner.");
                return Json.Document(answer);
            }

            var parsed = ParseReport(XmlFile.Load(report.Path).Root!, folder);
            foreach (var (key, node) in parsed) answer[key] = node?.DeepClone();
            var failing = (parsed["failing"] as JsonArray)!;
            var suitesFailing = failing.Select(f => f?["suite"]?.GetValue<string>() ?? "")
                                       .Distinct().ToList();
            if (errorOut is not null)
            {
                var source = errorOut["source"]?.GetValue<string>() ?? "";
                errorOut["sourceNamesAFailingSuite"] = suitesFailing.Count == 0
                    ? null
                    : suitesFailing.Any(s => s.Length > 0 &&
                                             source.Contains(s, StringComparison.OrdinalIgnoreCase));
            }
            answer["runnerErrorOut"] = errorOut;
            var tests = parsed["tests"]!.GetValue<int>();
            answer["ok"] = executionProblem is null && tests > 0 && failing.Count == 0
                && parsed["errors"]!.GetValue<int>() == 0;
            answer["note"] = executionProblem ?? (failing.Count == 0
                ? tests > 0 ? $"All {tests} test(s) passed." : "The report carries no test at all."
                : $"{failing.Count} case(s) failed - named in `failing`, with the test VI each is in. " +
                  "Caraya's failure body is the literal \"FAIL\"; the label is the identification." +
                  (foreground.Missing ? " ANOTHER PROGRAM WAS IN FRONT OF LabVIEW (`foreground`): `Key Focus` reads FALSE " +
                                        "then although the VI is right, so run it again before changing anything." : ""));
            return Json.Document(answer);
        });

    private static string? ExecutionProblem(JsonObject? run)
    {
        if (run is null) return "The runner returned no execution result.";
        if ((bool?)run["ok"] == false)
            return (string?)run["errorKind"] is { } kind
                ? $"Runner execution failed ({kind}). {(string?)run["error"]}"
                : $"Runner execution failed. {(string?)run["note"]}";
        // The gRPC reply has an RPC code and a separate helper status. The VI's own error out
        // belongs to the suite and never controls whether execution reached the report.
        if ((int?)run["errorCode"] is { } code && code != 0)
            return $"Runner execution failed (LabVIEW error {code}). {(string?)run["errorMessage"]}";
        if ((bool?)run["helperFailed"] == true)
            return $"Runner execution helper failed (LabVIEW error {(int?)run["helperErrorCode"]}).";
        return null;
    }

    internal readonly record struct Report(string? Path, bool Fresh);

    /// <summary>One run of the runner: what it said, what kept it from ending, and the report it left.</summary>
    private sealed record Attempt(JsonObject? ErrorOut, string? ExecutionProblem, Report Report, string? WrittenElsewhere,
                                  LabViewForeground Foreground);

    internal readonly record struct ReportStamp(DateTime CreatedUtc, DateTime WrittenUtc, long Length)
    {
        public static ReportStamp Read(FileInfo file) =>
            new(file.CreationTimeUtc, file.LastWriteTimeUtc, file.Length);
    }

    internal sealed record Fixture(string From, IReadOnlyList<string> To);

    internal static readonly string[] FixtureKeys = ["from", "to"];

    /// <summary>
    /// The fixtures of a fixturesJson argument, every path made absolute against the runner's
    /// folder. Throws ArgumentException naming the entry: an unknown key is refused like a case
    /// key (a dropped "target" would leave a test running on yesterday's file), and a "to" equal
    /// to its "from" is refused because the copy would be a no-op that reads like a reset.
    /// </summary>
    internal static List<Fixture> ParseFixtures(string? json, string folder)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        JsonNode? parsed;
        try { parsed = JsonNode.Parse(json); }
        catch (JsonException e) { throw new ArgumentException($"fixturesJson is not valid JSON: {e.Message}"); }
        if (parsed is not JsonArray array)
            throw new ArgumentException(
                "fixturesJson must be a JSON ARRAY of {\"from\":\"<file>\",\"to\":[\"<file>\",...]}.");

        string Resolve(string path) => Path.GetFullPath(Path.Combine(folder, path));
        var fixtures = new List<Fixture>();
        for (var i = 0; i < array.Count; i++)
        {
            if (array[i] is not JsonObject o)
                throw new ArgumentException($"fixturesJson[{i}] is not an object of \"from\" and \"to\".");
            TestTools.RejectUnknownCaseKeys(o, i, FixtureKeys, arrayName: "fixturesJson");
            if (o["from"] is not JsonValue fromValue || !fromValue.TryGetValue<string>(out var from)
                || string.IsNullOrWhiteSpace(from))
                throw new ArgumentException($"fixturesJson[{i}] has no \"from\" file path.");
            if (o["to"] is not JsonArray toArray || toArray.Count == 0)
                throw new ArgumentException(
                    $"fixturesJson[{i}] has no \"to\" - an ARRAY of one or more file paths.");
            var source = Resolve(from);
            var targets = new List<string>();
            foreach (var node in toArray)
            {
                if (node is not JsonValue v || !v.TryGetValue<string>(out var to) || string.IsNullOrWhiteSpace(to))
                    throw new ArgumentException($"fixturesJson[{i}].to holds an entry that is not a file path.");
                var target = Resolve(to);
                if (string.Equals(target, source, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException(
                        $"fixturesJson[{i}] copies '{source}' onto itself. \"from\" is the pristine " +
                        "fixture and must not be one of the files the tests write.");
                targets.Add(target);
            }
            fixtures.Add(new Fixture(source, targets));
        }
        return fixtures;
    }

    /// <summary>Copies each fixture over every target, creating folders; what was reset.</summary>
    internal static JsonArray ResetFixtures(IReadOnlyList<Fixture> fixtures)
    {
        var reset = new JsonArray();
        foreach (var fixture in fixtures)
        {
            foreach (var target in fixture.To)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                // File.Copy carries a read-only source's attribute over, and the tests then cannot
                // write the copy - nor can the next reset overwrite it.
                if (File.Exists(target)) File.SetAttributes(target, FileAttributes.Normal);
                File.Copy(fixture.From, target, overwrite: true);
                File.SetAttributes(target, File.GetAttributes(target) & ~FileAttributes.ReadOnly);
            }
            reset.Add(new JsonObject
            {
                ["from"] = fixture.From,
                ["to"] = new JsonArray(fixture.To.Select(t => (JsonNode)t).ToArray()),
            });
        }
        return reset;
    }

    internal static Dictionary<string, ReportStamp> SnapshotReports(string folder, string? reportPath)
    {
        IEnumerable<FileInfo> files = reportPath is { Length: > 0 }
            ? [File.Info(reportPath)]
            : Directory.Info(folder).EnumerateFiles("*.xml");
        return files.Where(file => file.Exists).ToDictionary(file => file.FullName, ReportStamp.Read);
    }

    /// <summary>The given path, or the newest fresh Caraya JUnit file beside the runner.</summary>
    internal static Report FindReport(string folder, string runner, string? reportPath, DateTime startedUtc,
                                      IReadOnlyDictionary<string, ReportStamp> before)
    {
        // The clock tolerance allows a coarse timestamp on a new write. A report that already
        // had that timestamp when the run started also needs an observable file change.
        bool IsFresh(FileInfo file) =>
            file.LastWriteTimeUtc >= startedUtc &&
            (!before.TryGetValue(file.FullName, out var stamp) || stamp != ReportStamp.Read(file));

        if (reportPath is { Length: > 0 })
        {
            var given = File.Info(reportPath);
            return given.Exists ? new Report(given.FullName, IsFresh(given)) : new Report(null, false);
        }

        var candidates = Directory.Info(folder).EnumerateFiles("*.xml")
            .Where(file => IsCarayaReport(file.FullName))
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .ToList();
        var fresh = candidates.FirstOrDefault(IsFresh);
        if (fresh is not null) return new Report(fresh.FullName, true);

        var byName = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(runner)}-TestReport.xml");
        var stale = File.Exists(byName) ? byName : candidates.FirstOrDefault()?.FullName;
        return new Report(stale, false);
    }

    private static bool IsCarayaReport(string file)
    {
        try
        {
            var root = XmlFile.Load(file).Root;
            return root?.Name.LocalName == "testsuites";
        }
        catch (Exception e) when (e is System.Xml.XmlException or IOException) { return false; }
    }

    /// <summary>Counts and the failing cases, each with its suite and - when found - its test VI.</summary>
    internal static JsonObject ParseReport(XElement root, string folder)
    {
        int Int(XElement e, string name) =>
            int.TryParse((string?)e.Attribute(name), out var n) ? n : 0;

        var suites = new JsonArray();
        var failing = new JsonArray();
        int tests = 0, failures = 0, errors = 0;
        foreach (var suite in root.Elements("testsuite"))
        {
            var name = (string?)suite.Attribute("name") ?? "";
            var testVi = TestViFor(folder, name);
            tests += Int(suite, "tests");
            failures += Int(suite, "failures");
            errors += Int(suite, "errors");
            suites.Add(new JsonObject
            {
                ["suite"] = name,
                ["testVi"] = testVi,
                ["tests"] = Int(suite, "tests"),
                ["failures"] = Int(suite, "failures"),
                ["errors"] = Int(suite, "errors"),
                ["timestamp"] = (string?)suite.Attribute("timestamp"),
            });
            foreach (var testCase in suite.Elements("testcase"))
            {
                var fault = testCase.Element("failure") ?? testCase.Element("error");
                if (fault is null) continue;
                failing.Add(new JsonObject
                {
                    ["suite"] = name,
                    ["testVi"] = testVi,
                    ["case"] = (string?)testCase.Attribute("name"),
                    ["kind"] = fault.Name.LocalName,
                    ["body"] = fault.Value.Trim(),
                });
            }
        }
        return new JsonObject
        {
            ["tests"] = tests,
            ["failures"] = failures,
            ["errors"] = errors,
            ["suites"] = suites,
            ["failing"] = failing,
        };
    }

    /// <summary>
    /// The test VI a suite came from. Caraya names the suite after the VI's title, which the
    /// generators set to the file name; the runner's own folder and its subfolders are searched.
    /// </summary>
    private static string? TestViFor(string folder, string suite)
    {
        if (suite.Length == 0) return null;
        try
        {
            return Directory.EnumerateFiles(folder, suite + ".vi", SearchOption.AllDirectories)
                .FirstOrDefault();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The runner's `error out`, as code and source, out of the values the run read back.</summary>
    internal static JsonObject? ErrorOut(JsonObject? values)
    {
        if (values?["error out"] is not JsonObject entry ||
            entry["xml"]?.GetValue<string>() is not { } xml) return null;
        try
        {
            var root = XDocument.Parse(xml).Root!;
            string? Val(string name) => root.Elements()
                .FirstOrDefault(e => e.Element("Name")?.Value == name)?.Element("Val")?.Value;
            return new JsonObject
            {
                ["status"] = Val("status") == "1",
                ["code"] = int.TryParse(Val("code"), out var code) ? code : null,
                ["source"] = Val("source") ?? "",
            };
        }
        catch (System.Xml.XmlException) { return null; }
    }
}
