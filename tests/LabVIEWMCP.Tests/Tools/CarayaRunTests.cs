using System.Text.Json.Nodes;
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

    private string ReportPath => Path.Combine(_folder, "Run Tests-TestReport.xml");

    private void WriteReport(DateTime lastWriteUtc)
    {
        File.WriteAllText(ReportPath, PassingReport);
        File.SetLastWriteTimeUtc(ReportPath, lastWriteUtc);
    }

    private async Task<JsonObject> RunAsync(bool explicitPath, Action? writeDuringRun = null,
                                            string reply = """{"ok":true}""")
    {
        var runner = Path.Combine(_folder, "Run Tests.vi");
        File.WriteAllText(runner, "");
        var result = await CarayaRunTools.RunCarayaTestsCoreAsync(
            runner, explicitPath ? ReportPath : null, fixturesJson: null,
            timeoutSeconds: 30, CancellationToken.None, utcNow: () => RunStart,
            runVi: (_, _, _) =>
            {
                writeDuringRun?.Invoke();
                return Task.FromResult(reply);
            });
        return JsonNode.Parse(result)!.AsObject();
    }
}
