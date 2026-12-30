using LabVIEWMcp.Infra;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>LabVIEW serves the copy it loaded before while a rewritten file has its size and nearly its
/// time: three set constants, three runs of the old code (PCTests3, 2026-12-15).</summary>
public sealed class StaleLoadsTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
    private readonly string folder = Directory.CreateTempSubdirectory("stale_").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private string Write(string name, string content, double seconds)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, content);
        File.SetLastWriteTimeUtc(path, T0.AddSeconds(seconds));
        return path;
    }

    private static double Seconds(string path) => (File.GetLastWriteTimeUtc(path) - T0).TotalSeconds;

    [Theory]
    [InlineData("BBBB", 3, 21)]      // same size, near: moved past the window
    [InlineData("BBBB", -3, 21)]
    [InlineData("BBBBB", 3, 3)]      // another size is loaded again anyway
    [InlineData("BBBB", 60, 60)]     // far enough
    public void A_same_size_rewrite_is_moved_out_of_the_window(string content, double at, double expected)
    {
        var vi = Write("A.vi", "AAAA", 0);
        StaleLoads.Note(vi);

        ViSwap.Into(Write("A.part", content, at), vi);

        Assert.Equal(expected, Seconds(vi));
        Assert.Equal(content, File.ReadAllText(vi));
    }

    [Fact]
    public void A_burst_of_edits_stays_clear_of_every_state_loaded()
    {
        var vi = Write("B.vi", "1", 0);
        StaleLoads.Note(vi);
        var seen = new List<double> { 0 };
        for (var i = 1; i <= 4; i++)
        {
            ViSwap.Into(Write("B.part", i.ToString(), i), vi);
            Assert.All(seen, s => Assert.True(Math.Abs(s - Seconds(vi)) > 20, $"{Seconds(vi)} beside {s}"));
            seen.Add(Seconds(vi));
        }
    }

    /// <summary>ATM run 8 (2026-12-30): the time moved after the write, under a VI a caller had loaded by then -
    /// "has changed on disk", a dialog that stopped the build for minutes.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]      // loaded as somebody's subVI: nobody noted it
    public void A_swapped_file_has_its_final_time_at_once(bool noted)
    {
        var vi = Write("D.vi", "AAAA", 0);
        if (noted) StaleLoads.Note(vi);

        ViSwap.Into(Write("D.part", "BBBB", 3), vi);

        Assert.Equal("BBBB", File.ReadAllText(vi));
        Assert.Equal(21, Seconds(vi));
    }

    /// <summary>The other half: whatever a call does after the write, a file LabVIEW may hold keeps its time,
    /// however near it lies to a state noted before.</summary>
    [Fact]
    public void Noting_a_file_never_moves_its_time()
    {
        var vi = Write("E.vi", "AAAA", 0);
        StaleLoads.Note(vi);
        Write("E.vi", "BBBB", 3);      // LabVIEW's own save, or a script's

        StaleLoads.Note(vi);

        Assert.Equal(3, Seconds(vi));
    }

    /// <summary>A state replaced counts later too: A, another size, then A's size again within the window.</summary>
    [Fact]
    public void A_state_replaced_two_writes_ago_still_counts()
    {
        var vi = Write("F.vi", "AAAA", 0);
        ViSwap.Into(Write("F1.part", "BBBBB", 1), vi);
        Assert.Equal(1, Seconds(vi));

        ViSwap.Into(Write("F2.part", "CCCC", 2), vi);

        Assert.Equal(21, Seconds(vi));
    }

    /// <summary>A file deleted and written anew is one LabVIEW may have loaded before the deletion.</summary>
    [Fact]
    public void A_file_deleted_in_between_is_moved_as_well()
    {
        var vi = Write("G.vi", "AAAA", 0);
        StaleLoads.Note(vi);
        File.Delete(vi);

        ViSwap.Into(Write("G.part", "BBBB", 3), vi);

        Assert.Equal(21, Seconds(vi));
    }

    [Fact]
    public void An_unchanged_file_and_other_files_keep_their_time()
    {
        var vi = Write("C.vi", "AAAA", 0);
        var text = Write("C.txt", "AAAA", 0);
        StaleLoads.Note(vi);
        StaleLoads.Note(text);
        Write("C.txt", "BBBB", 2);

        StaleLoads.Note(vi);

        Assert.Equal(0, Seconds(vi));
        Assert.Equal(2, Seconds(text));
    }
}
