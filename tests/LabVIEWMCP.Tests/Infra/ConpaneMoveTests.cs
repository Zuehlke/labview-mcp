using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// <c>pylv-conpane.py --move</c>: a terminal moved to another slot of the same pattern, in the three
/// places LabVIEW keeps a slot - the wrapper's <c>conNum</c>, conPane <c>cons</c>, and both pane
/// copies in VCTP. Measured 2026-12-02 in <c>experiments/pane-move</c>.
///
/// The fixtures are LabVIEW's OWN saves of one VI, generated twice with A at conIdx 11 and at 7
/// and saved by LabVIEW (<c>SaveInstrument</c>). Moving A 11 -> 7 in the first must give the
/// second's front-panel heap byte for byte. The main XML is not compared byte for byte: LabVIEW
/// numbers its flat types in pane order and the script does not renumber them; LabVIEW's resave
/// of the moved VI did, and then matched its own slot-7 save in everything but signature and GUID.
/// </summary>
public sealed class ConpaneMoveTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "conpane-move-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static string Fixture(string slot, string name) =>
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "pane", "move", slot, name);

    private string Stage()
    {
        Directory.CreateDirectory(_dir);
        foreach (var name in new[] { "Move.xml", "Move_FPHb.xml" })
            File.Copy(Fixture("slot11", name), Path.Combine(_dir, name));
        return Path.Combine(_dir, "Move.xml");
    }

    private static async Task<PyLabview.Run?> RunAsync(params string[] args)
    {
        var bundle = PyLabview.Locate();
        var script = Path.Combine(RepoTree.Root, "scripts", "pylv-conpane.py");
        if (bundle is null || !File.Exists(script)) return null;
        return await PyLabview.RunAsync(bundle, script, args, 30, CancellationToken.None);
    }

    [Fact]
    public async Task A_move_writes_the_panel_heap_LabVIEW_writes()
    {
        var main = Stage();
        var run = await RunAsync(main, "--move=7=A");
        if (run is null) return;

        Assert.True(run.ExitCode == 0, run.StdErr);
        Assert.Contains("A: conIdx 11 -> 7", run.StdOut);
        Assert.Equal(await File.ReadAllTextAsync(Fixture("slot7", "Move_FPHb.xml")),
                     await File.ReadAllTextAsync(Path.Combine(_dir, "Move_FPHb.xml")));
        // X shares memory with A: its in-place partner follows A to slot 7, as LabVIEW's save has it
        var moved = await File.ReadAllTextAsync(main);
        Assert.Contains("Flags=\"0x0D07\"", moved);
        Assert.DoesNotContain("Flags=\"0x0D0B\"", moved);
    }

    [Fact]
    public async Task A_move_and_its_reverse_give_back_the_file_byte_for_byte()
    {
        var main = Stage();
        var originalMain = await File.ReadAllTextAsync(main);
        var originalHeap = await File.ReadAllTextAsync(Path.Combine(_dir, "Move_FPHb.xml"));

        var there = await RunAsync(main, "--move=7=A");
        if (there is null) return;
        Assert.True(there.ExitCode == 0, there.StdErr);
        var back = await RunAsync(main, "--move=11=A");
        Assert.True(back!.ExitCode == 0, back.StdErr);

        Assert.Equal(originalMain, await File.ReadAllTextAsync(main));
        Assert.Equal(originalHeap, await File.ReadAllTextAsync(Path.Combine(_dir, "Move_FPHb.xml")));
    }

    [Fact]
    public async Task A_move_onto_slot_0_drops_conNum_and_one_off_it_writes_it()
    {
        var main = Stage();
        var run = await RunAsync(main, "--move=1=error out", "--move=0=X");
        if (run is null) return;
        Assert.True(run.ExitCode == 0, run.StdErr);

        var heap = await File.ReadAllTextAsync(Path.Combine(_dir, "Move_FPHb.xml"));
        Assert.Contains("<conNum>1</conNum>", heap);
        Assert.DoesNotContain("<conNum>2</conNum>", heap);
        Assert.DoesNotContain("<conNum>0</conNum>", heap);
    }

    [Theory]
    [InlineData("--move=10=A", "would hold both")]
    [InlineData("--move=12=A", "not on this pattern")]
    [InlineData("--move=7=Nope", "no terminal labelled 'Nope'")]
    public async Task A_bad_move_is_refused_and_writes_nothing(string spec, string message)
    {
        var main = Stage();
        var before = await File.ReadAllTextAsync(main);
        var run = await RunAsync(main, spec);
        if (run is null) return;

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(message, run.StdOut + run.StdErr);
        Assert.Equal(before, await File.ReadAllTextAsync(main));
    }

    [Fact]
    public async Task A_pattern_change_rewrites_the_CPC2_copy_too()
    {
        var main = Stage();
        var run = await RunAsync(main, "--pattern", "4833");
        if (run is null) return;
        Assert.True(run.ExitCode == 0, run.StdErr);

        var text = await File.ReadAllTextAsync(main);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(text, "Pattern=\"0x108\"").Count);
        Assert.DoesNotContain("Pattern=\"0x78\"", text);
    }
}
