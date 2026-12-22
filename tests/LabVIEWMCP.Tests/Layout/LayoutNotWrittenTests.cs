using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// ATM run 33, 2026-12-22 (docs/diagram-layout.md 8z): another program held `Find Account.vi` open while
/// the finished layout was written back. The answer was `ok: true` and `laidOut: true`, the file had the
/// composer's arrangement, two wires behind its For Loop.
/// </summary>
[Collection("StaleInMemoryGuard")]
public sealed class LayoutNotWrittenTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("notwritten-").FullName;
    private readonly TimeSpan _wait = PyLabviewTools.BusyWait;

    public LayoutNotWrittenTests() => StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>([]);

    public void Dispose()
    {
        StaleInMemoryGuard.Override = null;
        PyLabviewTools.BusyWait = _wait;
        Directory.Delete(_dir, recursive: true);
    }

    private string Vi()
    {
        var vi = Path.Combine(_dir, "Inner.vi");
        File.Copy(Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "add-to-library", "before", "Inner.vi"), vi);
        return vi;
    }

    private static async Task<JsonObject> Layout(string vi) =>
        (JsonObject)JsonNode.Parse(await new DiagramLayoutTools().LayoutCoreAsync(vi, dryRun: false, verify: false,
            render: false, renderDirectory: null, 45, default, route: "file"))!;

    [Fact]
    public async Task A_file_held_for_a_moment_is_written_after_it()
    {
        if (PyLabview.Locate() is null) return;
        var vi = Vi();
        var before = File.ReadAllBytes(vi);
        var held = new FileStream(vi, FileMode.Open, FileAccess.Read, FileShare.Read);
        var free = Task.Run(async () => { await Task.Delay(4000); held.Dispose(); });
        var answer = await Layout(vi);
        await free;
        Assert.True((bool)answer["ok"]!, answer.ToJsonString());
        Assert.False(before.AsSpan().SequenceEqual(File.ReadAllBytes(vi)));
    }

    [Fact]
    public async Task A_layout_that_did_not_reach_the_file_is_not_ok()
    {
        if (PyLabview.Locate() is null) return;
        PyLabviewTools.BusyWait = TimeSpan.FromMilliseconds(300);
        var vi = Vi();
        var before = File.ReadAllBytes(vi);
        JsonObject answer;
        using (new FileStream(vi, FileMode.Open, FileAccess.Read, FileShare.Read)) answer = await Layout(vi);
        Assert.False((bool)answer["ok"]!);
        Assert.Equal("layoutNotWritten", (string?)answer["errorKind"]);
        Assert.Equal("fileBusy", (string?)answer["rebuild"]!["errorKind"]);
        Assert.Contains("holds it open", (string)answer["note"]!);
        Assert.Equal(before, File.ReadAllBytes(vi));
    }

    [Fact]
    public void A_half_written_file_gets_its_diagram_back()
    {
        var vi = Path.Combine(_dir, "A.vi");
        var backup = Path.Combine(_dir, "backup.vi");
        File.WriteAllText(vi, "half");
        File.WriteAllText(backup, "whole");
        var answer = (JsonObject)JsonNode.Parse(DiagramLayoutTools.NotWritten(vi, backup, [], null))!;
        Assert.False((bool)answer["ok"]!);
        Assert.True((bool)answer["restored"]!);
        Assert.Equal("whole", File.ReadAllText(vi));
    }
}
