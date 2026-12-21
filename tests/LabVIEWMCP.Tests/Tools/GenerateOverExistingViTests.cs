using System.Text.Json.Nodes;
using LabVIEWMcp.Tests.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// Issues #243 and #244, both seen regenerating an existing VI: a layout that THREW (pylabview past
/// its 45 s) ended the whole call as `written: false` over a written VI, and measureDiagram: false
/// replaced the VI's icon with LabVIEW's blank one.
/// </summary>
public sealed class GenerateOverExistingViTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("genover").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static string VI(string name) =>
        RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "typedef-ctl", name);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_layout_that_throws_fails_its_step_and_puts_the_VI_back(bool halfWritten)
    {
        var vi = Path.Combine(_dir, "Out.vi");
        File.Copy(VI("Use Config.vi"), vi);
        var asGenerated = await File.ReadAllBytesAsync(vi);
        var cleanup = new DiagramCleanup(null!)
        {
            Layout = async (path, ct) =>
            {
                if (halfWritten) await File.WriteAllTextAsync(path, "half a VI", ct);
                throw new TimeoutException(PyLabview.TimeoutMessage(45));
            },
        };

        var step = await cleanup.RunAsync(vi, AixmlBackend.PyLabview, 300, default);

        Assert.False(step["ok"]!.GetValue<bool>());
        Assert.Equal("cleanUpDiagram", step["step"]!.GetValue<string>());
        Assert.Contains("did not finish within 45s", step["note"]!.GetValue<string>());
        Assert.True(step["restored"]!.GetValue<bool>());
        Assert.Equal(asGenerated, await File.ReadAllBytesAsync(vi));

        var answer = BulkTools.WithLayoutVerdict(new JsonObject
        {
            ["ok"] = true, ["viExistsNow"] = true, ["steps"] = new JsonArray(step.DeepClone()),
        }.ToJsonString(), layoutAsked: true, openVI: false);
        Assert.False(Res.Bool(answer, "laidOut"));
        Assert.Equal("layoutFailed", Res.Obj(answer)["notLaidOut"]!["reason"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_cancelled_call_is_not_turned_into_a_failed_layout()
    {
        var vi = Path.Combine(_dir, "Out.vi");
        File.Copy(VI("Use Config.vi"), vi);
        using var cancel = new CancellationTokenSource();
        var cleanup = new DiagramCleanup(null!)
        {
            Layout = (_, ct) => { cancel.Cancel(); ct.ThrowIfCancellationRequested(); return Task.FromResult("{}"); },
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => cleanup.RunAsync(vi, AixmlBackend.PyLabview, 300, cancel.Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_overwritten_VIs_icon_is_kept_whether_or_not_the_diagram_is_measured(bool measureDiagram)
    {
        if (PyLabview.Locate() is null) return;
        var lv = PyLabviewStandIn.Use();
        var vi = Path.Combine(_dir, "Out.vi");
        File.Copy(VI("Use Config.vi"), vi);
        lv.OnCompose = (_, target) =>
        {
            File.Copy(VI("Use Config.vi"), target, overwrite: true);
            return PyLabviewStandIn.Written();
        };
        var xml = Path.Combine(_dir, "in.xml");
        await File.WriteAllTextAsync(xml,
            """<VI _name="Out.vi" description="d"><FreeLabel comment="c" uid="4200" uid_parent="root"/></VI>""");
        var tools = new BulkTools(PyLabviewStandIn.NoService())
        {
            MeasureDiagram = (_, _, _) => Task.FromResult<((int, int)?, string?)>((null, null)),
            CleanUp = GenerateViOnPylabviewTests.NoCleanUp,
            CleanUpPanel = GenerateViOnPylabviewTests.NoCleanUp,
            TidyConstants = GenerateViOnPylabviewTests.NoCleanUp,
        };

        var answer = await tools.GenerateViAsync(xml, vi, measurePane: false, measureDiagram: measureDiagram);

        var icon = Res.Obj(answer)["steps"]!.AsArray().SingleOrDefault(s => s?["step"]?.GetValue<string>() == "icon");
        Assert.True(icon?["keptFromPreviousVi"]?.GetValue<bool>() == true, answer);
    }

    /// <summary>An icon that cannot be read is named, not lost in silence.</summary>
    [Fact]
    public async Task An_icon_that_could_not_be_read_is_reported()
    {
        if (PyLabview.Locate() is null) return;
        var vi = Path.Combine(_dir, "Broken.vi");
        await File.WriteAllTextAsync(vi, "not a VI");
        var previous = await new BulkTools(null!).ReadPreviousViAsync(vi, 45, default);
        Assert.Null(previous.Icon);
        Assert.Contains("NOT kept", previous.IconNotKept);
        Assert.Null(previous.Pattern);
        Assert.NotNull(previous.PatternNotRead);
    }
}
