using System.Text.Json.Nodes;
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
        var tools = new BulkTools(PyLabviewStandIn.NoService())
        {
            MeasureDiagram = (_, _, _) => Task.FromResult<((int, int)?, string?)>((null, null)),
            CleanUp = NoCleanUp,
            CleanUpPanel = NoCleanUp,
            TidyConstants = NoCleanUp,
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

    [Fact]
    public async Task Skipping_the_pane_measurement_says_so_instead_of_implying_it_passed()
    {
        var tools = new BulkTools(PyLabviewStandIn.NoService())
        {
            MeasureDiagram = (_, _, _) => Task.FromResult<((int, int)?, string?)>((null, null)),
            CleanUp = NoCleanUp,
            CleanUpPanel = NoCleanUp,
            TidyConstants = NoCleanUp,
        };

        var result = await tools.GenerateViAsync(CallerAixml(), _dir.PathOf("Out.vi"), measurePane: false);

        Assert.True(Res.Bool(result, "ok"), result);
        Assert.False(Res.Has(result, "paneViolations"));
        Assert.Contains("NOT measured", Res.Str(result, "note"));
    }
}
