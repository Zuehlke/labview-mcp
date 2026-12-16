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
        Write("A.vi", content, at);

        StaleLoads.SettleAll();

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
            Write("B.vi", i.ToString(), i);
            StaleLoads.Note(vi);
            Assert.All(seen, s => Assert.True(Math.Abs(s - Seconds(vi)) > 20, $"{Seconds(vi)} beside {s}"));
            seen.Add(Seconds(vi));
        }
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
        StaleLoads.SettleAll();

        Assert.Equal(0, Seconds(vi));
        Assert.Equal(2, Seconds(text));
    }
}
