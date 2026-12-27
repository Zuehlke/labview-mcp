using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// lvai_generate_vi's steps after the composition, on the pylabview route with the composer and
/// LabVIEW answered by the test (PyLabviewStandIn). Tests of NI's route until its removal
/// (2026-12-21, docs/grpc-removal-plan.md); the steps are the server's own.
/// </summary>
public sealed class GenerateViOnPylabviewTests : IDisposable
{
    private readonly TempTree _dir = new("lvai-generate-pylabview");
    private readonly PyLabviewStandIn _lv = PyLabviewStandIn.Use();

    public void Dispose() => _dir.Dispose();

    /// <summary>A clean-up that does nothing: the step's own helper would otherwise be composed and run.</summary>
    internal static readonly Func<string, string, int, CancellationToken, Task<JsonObject>> NoCleanUp =
        (_, _, _, _) => Task.FromResult(new JsonObject { ["step"] = "cleanUpDiagram", ["ok"] = true });

    private string CallerAixml() => _dir.Write("in.xml",
        """<VI _name="Caller.vi" description="Calls project code."><FreeLabel comment="c" uid="4200" uid_parent="root"/></VI>""");

    /// <summary>
    /// A VI written with COMPILED CODE is stripped before it is reported - NI's converter wrote one
    /// when the callees of a direct Call were loaded; the step guards every route. A source-only
    /// VI is left alone.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_generated_VI_carrying_compiled_code_is_stripped(bool compiled)
    {
        var withCode = RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "compiled-code", "Compiled Caller.vi");
        var sourceOnly = RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "reader", "Test Rectangle Accessors.vi");
        _lv.OnCompose = (_, vi) =>
        {
            File.Copy(compiled ? withCode : sourceOnly, vi, overwrite: true);
            return PyLabviewStandIn.Written();
        };
        var stripped = new List<string>();
        var tools = new BulkTools()
        {
            MeasureDiagram = (_, _, _) => Task.FromResult<((int, int)?, string?)>((null, null)),
            CleanUp = NoCleanUp,
            CleanUpPanel = NoCleanUp,
            StripCompiled = (vi, _, _) =>
            {
                stripped.Add(vi);
                File.Copy(sourceOnly, vi, overwrite: true);       // what the real strip leaves
                return Task.FromResult(new JsonObject { ["ok"] = true });
            },
        };
        var vi = _dir.PathOf("Out.vi");

        var result = await tools.GenerateViAsync(CallerAixml(), vi, measurePane: false);

        Assert.Equal(compiled ? [vi] : [], stripped);
        Assert.False(BulkTools.ContainsCompiledCode(vi));
        var steps = Res.Obj(result)["steps"]!.AsArray().Select(s => s?["step"]?.GetValue<string>()).ToList();
        Assert.Equal(compiled, steps.Contains("stripCompiled"));
    }

    /// <summary>
    /// The state is that of the file DELIVERED: a layout that breaks a VI which ran as composed fails
    /// the call (issue #293: answered `executable: true`, and LabVIEW could not load the file).
    /// </summary>
    [Theory]
    [InlineData("unopenable")]
    [InlineData("broken")]
    [InlineData("sound")]
    [InlineData("unmeasured")]
    [InlineData("unchanged")]
    public async Task The_execution_state_is_read_again_after_a_later_step_wrote_the_file(string outcome)
    {
        var laidOut = false;
        var reads = 0;
        _lv.ExecState = _ =>
        {
            reads++;
            return !laidOut ? 1 : outcome switch
            {
                "unopenable" => throw new LabViewCom.ComException(LabViewCom.ViNotOpened, "LabVIEW load error code 1."),
                "unmeasured" => throw new LabViewCom.ComException("labviewNotRunning", "LabVIEW is gone."),
                "broken" => 0,
                _ => 1,
            };
        };
        var tools = new BulkTools()
        {
            MeasureDiagram = (_, _, _) => Task.FromResult<((int, int)?, string?)>((null, null)),
            CleanUpPanel = NoCleanUp,
            CleanUp = (vi, _, _, _) =>
            {
                laidOut = true;
                if (outcome != "unchanged") File.AppendAllText(vi, "rewritten");
                return Task.FromResult(new JsonObject { ["step"] = "cleanUpDiagram", ["ok"] = true });
            },
        };

        var result = await tools.GenerateViAsync(CallerAixml(), _dir.PathOf("Out.vi"), measurePane: false, icon: "none");

        Assert.DoesNotContain("composedSha256", result);
        var final = Res.Obj(result)["steps"]!.AsArray().SingleOrDefault(s => s?["step"]?.GetValue<string>() == "finalState");
        if (outcome == "unchanged") { Assert.Null(final); Assert.Equal(1, reads); return; }
        Assert.NotNull(final);
        var runs = outcome is "sound" or "unmeasured";
        Assert.Equal(runs, Res.Bool(result, "ok"));
        if (outcome == "sound") Assert.True(Res.Obj(BulkTools.CompactGenerateAnswer(result))["executable"]!.GetValue<bool>());
        if (outcome == "unmeasured") Assert.Contains("NOT read again", Res.Str(result, "note"));
        if (runs) return;
        Assert.Equal("finalState", Res.Str(result, "failedAtStep"));
        Assert.Contains("EXECUTABLE AS COMPOSED", Res.Str(result, "note"));
        if (outcome == "unopenable") Assert.Contains("load error code 1", Res.Str(result, "note"));
    }

    [Fact]
    public async Task Skipping_the_pane_measurement_says_so_instead_of_implying_it_passed()
    {
        var tools = new BulkTools()
        {
            MeasureDiagram = (_, _, _) => Task.FromResult<((int, int)?, string?)>((null, null)),
            CleanUp = NoCleanUp,
            CleanUpPanel = NoCleanUp,
        };

        var result = await tools.GenerateViAsync(CallerAixml(), _dir.PathOf("Out.vi"), measurePane: false);

        Assert.True(Res.Bool(result, "ok"), result);
        Assert.False(Res.Has(result, "paneViolations"));
        Assert.Contains("NOT measured", Res.Str(result, "note"));
    }
}
