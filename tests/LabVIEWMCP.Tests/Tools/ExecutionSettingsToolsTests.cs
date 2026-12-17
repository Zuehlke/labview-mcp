// ExecutionSettingsToolsTests.cs - lvai_set_vi_execution when LabVIEW cannot OPEN the VI it wrote
// (execState -1, 2026-12-17): until then -1 passed for a success, because only 0 is "broken". The
// file is real (Fixtures/diagram-edit/Num.vi, through extract, patch, strip and rebuild); LabVIEW's
// reading is faked. The patch itself is ViExecutionSettingsTests'. SKIPS without the bundle.
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

[Collection("StaleInMemoryGuard")]
public sealed class ExecutionSettingsToolsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "execset-" + Guid.NewGuid().ToString("n")[..8]);
    private readonly string _vi;
    private readonly byte[] _original;

    public ExecutionSettingsToolsTests()
    {
        Directory.CreateDirectory(_dir);
        _vi = Path.Combine(_dir, "Num.vi");
        File.Copy(Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "diagram-edit", "Num.vi"), _vi);
        _original = File.ReadAllBytes(_vi);
    }

    public void Dispose()
    {
        ExecutionSettingsTools.ReadExecState = null;
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static bool Ready() => PyLabview.Locate() is not null && StatusTools.ScriptsDirectory() is not null;

    private async Task<JsonNode> SetPriorityAsync() =>
        JsonNode.Parse(await new ExecutionSettingsTools(null!).SetViExecutionAsync(
            _vi, priority: "high", closeProject: false))!;

    private static ExecStateReading Unopened => new(-1, "", 42, "LabVIEW load error code 6");

    [Fact]
    public async Task An_edit_that_stops_the_VI_from_opening_is_not_ok_and_the_file_goes_back()
    {
        if (!Ready()) return;
        var asked = new List<byte[]>();
        ExecutionSettingsTools.ReadExecState = p =>
        {
            asked.Add(File.ReadAllBytes(p));
            return Task.FromResult<ExecStateReading?>(asked.Count == 1 ? Unopened : new ExecStateReading(1, "", 0, ""));
        };
        var answer = await SetPriorityAsync();
        Assert.False(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("viDoesNotLoad", answer["errorKind"]!.GetValue<string>());
        Assert.Equal("execState", answer["failedAtStep"]!.GetValue<string>());
        Assert.Contains("load error code 6", answer["openError"]!.GetValue<string>());
        Assert.True(answer["restored"]!.GetValue<bool>());
        Assert.Equal(2, asked.Count);
        Assert.NotEqual(_original, asked[0]);               // the edited file was asked about first
        Assert.Equal(_original, asked[1]);                  // then the one before it
        Assert.Equal(_original, File.ReadAllBytes(_vi));    // which is the one left
        Assert.Equal(_original, File.ReadAllBytes(answer["backupPath"]!.GetValue<string>()));
        Assert.NotEqual("high", answer["fileAfter"]!["priority"]?.GetValue<string>());
    }

    [Fact]
    public async Task A_VI_that_did_not_open_before_either_keeps_the_edit_and_says_so()
    {
        if (!Ready()) return;
        ExecutionSettingsTools.ReadExecState = _ => Task.FromResult<ExecStateReading?>(Unopened);
        var answer = await SetPriorityAsync();
        Assert.Null(answer["errorKind"]);
        Assert.Equal("high", answer["fileAfter"]!["priority"]!.GetValue<string>());
        Assert.NotEqual(_original, File.ReadAllBytes(_vi));
        var state = answer["steps"]!.AsArray().Single(s => s!["step"]!.GetValue<string>() == "execState")!;
        Assert.Equal(-1, state["originalExecState"]!.GetValue<int>());
        Assert.Contains("could not open it before the edit either", answer["note"]!.GetValue<string>());
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
    }

    [Theory]
    [InlineData(1, -1, true)]       // the edit did it
    [InlineData(0, -1, true)]       // broken, but it opened
    [InlineData(null, -1, true)]    // not read before: no excuse
    [InlineData(-1, -1, false)]     // never opened
    [InlineData(1, 0, false)]       // broken is another verdict
    [InlineData(1, 1, false)]
    [InlineData(1, null, false)]    // not read: nothing is known
    public void Only_a_VI_that_opened_before_stopped_loading(int? before, int? after, bool stopped)
    {
        static ExecStateReading? At(int? state) => state is { } s ? new(s, "", 0, "") : null;
        Assert.Equal(stopped, ExecStateReading.StoppedLoading(At(before), At(after)));
    }
}
