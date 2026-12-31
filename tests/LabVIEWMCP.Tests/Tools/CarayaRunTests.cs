using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

public sealed class CarayaRunTests : IDisposable
{
    private static readonly DateTime RunStart = new(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);
    private const string PassingReport = """
        <testsuites>
          <testsuite name="Example test" tests="1" failures="0" errors="0">
            <testcase name="passes" />
          </testsuite>
        </testsuites>
        """;

    private readonly string _folder = Directory.CreateTempSubdirectory("caraya-report-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_unchanged_passing_report_inside_the_tolerance_window_is_stale(bool explicitPath)
    {
        WriteReport(RunStart.AddSeconds(-1));

        var answer = await RunAsync(explicitPath);

        Assert.Equal(ReportPath, (string?)answer["reportPath"]);
        Assert.False((bool?)answer["reportFresh"]);
        Assert.False((bool?)answer["ok"]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_new_or_rewritten_passing_report_is_accepted(bool explicitPath, bool rewrite)
    {
        if (rewrite) WriteReport(RunStart.AddSeconds(-1));

        var answer = await RunAsync(explicitPath, () => WriteReport(RunStart));

        Assert.Equal(ReportPath, (string?)answer["reportPath"]);
        Assert.True((bool?)answer["reportFresh"]);
        Assert.True((bool?)answer["ok"]);
        Assert.Equal(1, (int?)answer["tests"]);
    }

    [Theory]
    [InlineData("""{"ok":false,"errorKind":"panelNotRead","error":"The panel could not be read."}""", "panelNotRead")]
    [InlineData("""{"ok":false,"finished":false,"note":"DID NOT FINISH within the budget."}""", "within the budget")]
    [InlineData("""{"errorCode":1003,"errorMessage":"The VI is not executable."}""", "1003")]
    [InlineData("""{"errorCode":0,"helperFailed":true,"helperErrorCode":1055}""", "1055")]
    public async Task A_fresh_passing_report_does_not_hide_an_execution_failure(string reply, string diagnosis)
    {
        var answer = await RunAsync(explicitPath: false, () => WriteReport(RunStart), reply);

        Assert.True((bool?)answer["reportFresh"]);
        Assert.False((bool?)answer["ok"]);
        Assert.Contains(diagnosis, (string?)answer["note"]);
    }

    [Fact]
    public async Task A_refusal_with_no_report_names_the_execution_problem()
    {
        var answer = await RunAsync(explicitPath: false, reply:
            """{"ok":false,"errorKind":"labviewNotRunning","error":"LabVIEW is not running."}""");

        Assert.Null(answer["reportPath"]);
        Assert.False((bool?)answer["reportFresh"]);
        Assert.False((bool?)answer["ok"]);
        Assert.Contains("labviewNotRunning", (string?)answer["note"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Discovery_skips_a_newer_unchanged_report_and_an_explicit_path_takes_precedence(bool explicitPath)
    {
        WriteReport(RunStart);
        var otherReport = Path.Combine(_folder, "New-TestReport.xml");

        var answer = await RunAsync(explicitPath, () =>
        {
            File.WriteAllText(otherReport, PassingReport);
            File.SetLastWriteTimeUtc(otherReport, RunStart.AddSeconds(-1));
        });

        Assert.Equal(explicitPath ? ReportPath : otherReport, (string?)answer["reportPath"]);
        Assert.Equal(!explicitPath, (bool?)answer["reportFresh"]);
        Assert.Equal(!explicitPath, (bool?)answer["ok"]);
    }

    [Fact]
    public async Task A_gRPC_execution_reply_can_pass_without_an_ok_field()
    {
        var answer = await RunAsync(explicitPath: false, () => WriteReport(RunStart),
            """{"errorCode":0,"errorMessage":"No Error","helperFailed":false}""");

        Assert.True((bool?)answer["ok"]);
    }

    [Fact]
    public async Task A_failing_assertion_keeps_its_JUnit_case_and_Caraya_error()
    {
        const string reply = """
            {
              "ok": true,
              "values": {
                "error out": {
                  "xml": "<Cluster><Name>error out</Name><NumElts>3</NumElts><Boolean><Name>status</Name><Val>1</Val></Boolean><I32><Name>code</Name><Val>7002</Val></I32><String><Name>source</Name><Val>Example test.vi</Val></String></Cluster>"
                }
              }
            }
            """;
        var answer = await RunAsync(explicitPath: true, () =>
        {
            var failed = PassingReport.Replace("""failures="0" """, """failures="1" """)
                .Replace("""<testcase name="passes" />""",
                         """<testcase name="expected value"><failure>FAIL</failure></testcase>""");
            File.WriteAllText(ReportPath, failed);
            File.SetLastWriteTimeUtc(ReportPath, RunStart);
        }, reply);

        Assert.True((bool?)answer["reportFresh"]);
        Assert.False((bool?)answer["ok"]);
        Assert.Equal(1, (int?)answer["failures"]);
        Assert.Equal("expected value", (string?)Assert.Single(answer["failing"]!.AsArray())?["case"]);
        Assert.Equal(7002, (int?)answer["runnerErrorOut"]?["code"]);
        Assert.True((bool?)answer["runnerErrorOut"]?["sourceNamesAFailingSuite"]);
    }

    // Caraya's sporadic end: its own error 1, every test passed, no report (ATM run 13, 2026-12-30).
    private const string StaleRefnumReply = """
        {
          "ok": true,
          "values": {
            "error out": {
              "xml": "<Cluster><Name>error out</Name><NumElts>3</NumElts><Boolean><Name>status</Name><Val>1</Val></Boolean><I32><Name>code</Name><Val>1</Val></I32><String><Name>source</Name><Val>Generate User Event in Caraya.lvlib:Basic Test Manager.lvclass:Send Test Event.vi</Val></String></Cluster>"
            }
          }
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_run_that_ends_without_a_report_is_repeated_and_the_first_error_is_named(bool stale)
    {
        if (stale) WriteReport(RunStart.AddSeconds(-1));
        var runs = 0;

        var answer = await RunAsync(explicitPath: false, () => { if (++runs == 2) WriteReport(RunStart); }, StaleRefnumReply);

        Assert.Equal(2, runs);
        Assert.True((bool?)answer["ok"]);
        Assert.Equal(1, (int?)answer["repeated"]?["firstRunErrorOut"]?["code"]);
        Assert.Contains("Send Test Event", (string?)answer["repeated"]?["firstRunErrorOut"]?["source"]);
    }

    [Fact]
    public async Task Two_runs_without_a_report_are_a_failure_that_names_the_error()
    {
        var runs = 0;

        var answer = await RunAsync(explicitPath: false, () => runs++, StaleRefnumReply);

        Assert.Equal(2, runs);
        Assert.False((bool?)answer["ok"]);
        Assert.Contains("Neither did the first run", (string?)answer["note"]);
        Assert.Equal(1, (int?)answer["runnerErrorOut"]?["code"]);
        Assert.NotNull(answer["repeated"]);
    }

    [Fact]
    public async Task A_run_that_never_ended_is_not_repeated()
    {
        var runs = 0;

        var answer = await RunAsync(explicitPath: false, () => runs++,
            """{"ok":false,"finished":false,"note":"DID NOT FINISH within the budget."}""");

        Assert.Equal(1, runs);
        Assert.Null(answer["repeated"]);
    }

    [Fact]
    public async Task A_failing_suite_with_its_report_is_not_repeated()
    {
        var runs = 0;

        var answer = await RunAsync(explicitPath: false, () =>
        {
            runs++;
            File.WriteAllText(ReportPath, PassingReport.Replace("<testcase name=\"passes\" />",
                "<testcase name=\"wrong\"><failure>FAIL</failure></testcase>"));
            File.SetLastWriteTimeUtc(ReportPath, RunStart);
        });

        Assert.Equal(1, runs);
        Assert.False((bool?)answer["ok"]);
        Assert.Null(answer["repeated"]);
    }

    [Fact]
    public async Task A_report_written_elsewhere_is_named_and_not_repeated()
    {
        var runs = 0;
        var other = Path.Combine(_folder, "Other-TestReport.xml");

        var answer = await RunAsync(explicitPath: true, () =>
        {
            runs++;
            File.WriteAllText(other, PassingReport);
            File.SetLastWriteTimeUtc(other, RunStart);
        });

        Assert.Equal(1, runs);
        Assert.False((bool?)answer["ok"]);
        Assert.Contains(other, (string?)answer["note"]);
    }

    [Fact]
    public async Task A_run_the_budget_has_no_room_to_repeat_is_not_repeated()
    {
        var runs = 0;

        var answer = await RunAsync(explicitPath: false, () => { runs++; Thread.Sleep(700); }, StaleRefnumReply,
            timeoutSeconds: 1);

        Assert.Equal(1, runs);
        Assert.False((bool?)answer["ok"]);
    }

    [Fact]
    public async Task The_fixtures_are_put_back_before_the_second_run()
    {
        File.WriteAllText(Path.Combine(_folder, "good.txt"), "good");
        var work = Path.Combine(_folder, "work.txt");
        var seen = new List<string>();

        await RunAsync(explicitPath: false, () => { seen.Add(File.ReadAllText(work)); File.WriteAllText(work, "changed"); },
            StaleRefnumReply, fixtures: """[{"from":"good.txt","to":["work.txt"]}]""");

        Assert.Equal(["good", "good"], seen);
    }

    [Fact]
    public async Task The_run_carries_the_foreground_and_a_red_suite_says_when_another_program_was_in_front()
    {
        LabViewForeground.ForTest.Value = new(() => (7, "OUTLOOK"), () => 0, _ => { });   // LabVIEW has no window to bring
        LabViewForeground? carried = null;

        var red = await RunAsync(explicitPath: false, () =>
        {
            carried = LabViewCom.Foreground.Value;
            carried!.Take();
            carried.GiveBack();
            File.WriteAllText(ReportPath, PassingReport.Replace("<testcase name=\"passes\" />",
                "<testcase name=\"account entry - Key Focus\"><failure>FAIL</failure></testcase>"));
            File.SetLastWriteTimeUtc(ReportPath, RunStart);
        });

        Assert.NotNull(carried);
        Assert.Null(LabViewCom.Foreground.Value);
        Assert.Equal("OUTLOOK", (string?)red["foreground"]?["stayedInFront"]);
        Assert.Contains("ANOTHER PROGRAM", (string?)red["note"]);
    }

    [Fact]
    public async Task A_run_with_LabVIEW_in_front_says_nothing_about_windows()
    {
        LabViewForeground.ForTest.Value = new(() => (1, "LabVIEW"), () => 1, _ => { });

        var answer = await RunAsync(explicitPath: false, () =>
        {
            LabViewCom.Foreground.Value!.Take();
            LabViewCom.Foreground.Value!.GiveBack();
            WriteReport(RunStart);
        });

        Assert.True((bool?)answer["ok"]);
        Assert.Null(answer["foreground"]);
    }

    private string ReportPath => Path.Combine(_folder, "Run Tests-TestReport.xml");

    private void WriteReport(DateTime lastWriteUtc)
    {
        File.WriteAllText(ReportPath, PassingReport);
        File.SetLastWriteTimeUtc(ReportPath, lastWriteUtc);
    }

    private async Task<JsonObject> RunAsync(bool explicitPath, Action? writeDuringRun = null,
                                            string reply = """{"ok":true}""", int timeoutSeconds = 30,
                                            string? fixtures = null)
    {
        var runner = Path.Combine(_folder, "Run Tests.vi");
        File.WriteAllText(runner, "");
        var result = await CarayaRunTools.RunCarayaTestsCoreAsync(
            runner, explicitPath ? ReportPath : null, fixturesJson: fixtures,
            timeoutSeconds: timeoutSeconds, CancellationToken.None, utcNow: () => RunStart,
            runVi: (_, _, _) =>
            {
                writeDuringRun?.Invoke();
                return Task.FromResult(reply);
            });
        return JsonNode.Parse(result)!.AsObject();
    }
}
