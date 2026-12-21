using System.Text.Json.Nodes;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// Class members of one lvai_generate_vis batch compose at once, and LabVIEW reads them - execution
/// state and the diagram's rendered size - only once every member file is written (2026-12-21,
/// docs/cold-build-atm-pc-oo-19.md §6-§7). Composer and LabVIEW are the test's (PyLabviewStandIn).
/// </summary>
public sealed class GenerateVisClassMembersTests : IDisposable
{
    private readonly TempTree _dir = new("lvai-generate-members");
    private readonly PyLabviewStandIn _lv = PyLabviewStandIn.Use();

    public void Dispose() => _dir.Dispose();

    private string Member(string name) => _dir.Write($"{name}.xml",
        $"""<VI _name="X.lvclass\3A{name}.vi" description="A method."><FreeLabel comment="c" uid="4200" uid_parent="root"/></VI>""");

    [Fact]
    public async Task Members_compose_together_and_LabVIEW_reads_them_after_the_last_is_written()
    {
        var events = new List<string>();
        void Log(string e) { lock (events) events.Add(e); }
        var both = new Barrier(2);
        var overlapped = false;
        _lv.OnCompose = (_, vi) =>
        {
            if (vi.StartsWith(_dir.Root, StringComparison.OrdinalIgnoreCase))
            {
                Log("compose " + Path.GetFileNameWithoutExtension(vi));
                if (both.SignalAndWait(TimeSpan.FromSeconds(20))) overlapped = true;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(vi)!);
            File.WriteAllText(vi, "STAND-IN-VI");
            return PyLabviewStandIn.Written();
        };
        _lv.ExecState = vi =>
        {
            Log("execState " + Path.GetFileNameWithoutExtension(vi));
            return Path.GetFileNameWithoutExtension(vi) == "B" ? 0 : 1;
        };
        var tools = new BulkTools
        {
            MeasureDiagram = (vi, _, _) =>
            {
                Log("render " + Path.GetFileNameWithoutExtension(vi));
                return Task.FromResult<((int, int)?, string?)>(((400, 200), null));
            },
            CleanUp = GenerateViOnPylabviewTests.NoCleanUp,
            CleanUpPanel = GenerateViOnPylabviewTests.NoCleanUp,
        };
        var (a, b) = (Member("A"), Member("B"));
        var pairs = new JsonArray(
            new JsonObject { ["aixml"] = a, ["vi"] = _dir.PathOf("A.vi") },
            new JsonObject { ["aixml"] = b, ["vi"] = _dir.PathOf("B.vi") }).ToJsonString();

        var result = Res.Obj(await tools.GenerateVisAsync(pairs, measurePane: false));

        Assert.True(overlapped, "the two members did not compose at once");
        var firstRead = events.FindIndex(e => !e.StartsWith("compose"));
        Assert.True(firstRead >= 2 && events.Take(firstRead).All(e => e.StartsWith("compose")), string.Join(", ", events));
        Assert.Contains("render A", events);
        Assert.DoesNotContain("render B", events);       // broken: its sequence stops at convert

        var entries = result["results"]!.AsArray();
        var okOne = entries[0]!["answer"]!.AsObject();
        Assert.True(okOne["ok"]!.GetValue<bool>(), okOne.ToJsonString());
        Assert.Equal(400, okOne["diagramSize"]?["width"]?.GetValue<int>());
        Assert.Contains(okOne["steps"]!.AsArray(), s => s?["step"]?.GetValue<string>() == "diagramSize");
        var convertA = okOne["steps"]!.AsArray().First(s => s?["step"]?.GetValue<string>() == "convert")!["answer"]!;
        Assert.True(convertA["executable"]!.GetValue<bool>());
        Assert.Null(convertA["execStateDeferred"]);

        var broken = entries[1]!["answer"]!.AsObject();
        Assert.False(broken["ok"]!.GetValue<bool>());
        Assert.Equal("convert", broken["failedAtStep"]!.GetValue<string>());
        Assert.Contains("NOT executable", broken["note"]!.GetValue<string>());

        Assert.Equal(1, result["generated"]!.GetValue<int>());
        Assert.Equal(1, result["failed"]!.GetValue<int>());
        Assert.False(File.Exists(a));                    // ok: its AIXML deleted
        Assert.True(File.Exists(b));                     // broken: kept, it says why
    }

    [Fact]
    public async Task A_single_member_keeps_its_whole_sequence()
    {
        var reads = new List<string>();
        _lv.ExecState = vi => { lock (reads) reads.Add(vi); return 1; };
        var tools = new BulkTools
        {
            MeasureDiagram = (_, _, _) => Task.FromResult<((int, int)?, string?)>(((400, 200), null)),
            CleanUp = GenerateViOnPylabviewTests.NoCleanUp,
            CleanUpPanel = GenerateViOnPylabviewTests.NoCleanUp,
        };
        var pairs = new JsonArray(new JsonObject { ["aixml"] = Member("A"), ["vi"] = _dir.PathOf("A.vi") }).ToJsonString();

        var result = Res.Obj(await tools.GenerateVisAsync(pairs, measurePane: false));

        var convert = result["results"]![0]!["answer"]!["steps"]!.AsArray()
            .First(s => s?["step"]?.GetValue<string>() == "convert")!["answer"]!;
        Assert.Null(convert["execStateReadAtBatchEnd"]);
        Assert.True(convert["executable"]!.GetValue<bool>());
        Assert.Single(reads);
    }
}
