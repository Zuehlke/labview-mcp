using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A VI is replaced whole (<see cref="ViSwap"/>): a reader of the path gets the old file or the new
/// one. Written in place, an agent composing a caller read a callee half-written in ATM run 40
/// (2026-12-25). The readers here are opened as Python's and LabVIEW's are, sharing read and write.
/// </summary>
public sealed class ViSwapTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("viswap-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static byte[] Filled(byte value) => Enumerable.Repeat(value, 3_000_000).ToArray();

    /// <summary>Reads <paramref name="vi"/> while <paramref name="write"/> runs, and answers every
    /// state seen that is neither whole file.</summary>
    private static async Task<(int Reads, List<string> Broken)> WatchAsync(string vi, Func<Task> write, params byte[][] whole)
    {
        var broken = new List<string>();
        var reads = 0;
        var writing = Task.Run(write);
        while (!writing.IsCompleted)
        {
            byte[] seen;
            try
            {
                using var s = new FileStream(vi, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var m = new MemoryStream();
                s.CopyTo(m);
                seen = m.ToArray();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            reads++;
            await Task.Delay(1);       // a real reader lets go between two reads
            if (!whole.Any(w => w.AsSpan().SequenceEqual(seen))) broken.Add(seen.Length + " bytes");
        }
        await writing;
        return (reads, broken);
    }

    [Theory]
    [InlineData("copy")]
    [InlineData("bytes")]
    [InlineData("bytesAsync")]
    public async Task A_reader_never_sees_half_a_VI(string how)
    {
        var vi = Path.Combine(_dir, "A.vi");
        byte[] a = Filled(1), b = Filled(2);
        GuardedFile.WriteAllBytes(vi, a);
        string fromA = Path.Combine(_dir, "a.bin"), fromB = Path.Combine(_dir, "b.bin");
        GuardedFile.WriteAllBytes(fromA, a);
        GuardedFile.WriteAllBytes(fromB, b);
        var (reads, broken) = await WatchAsync(vi, async () =>
        {
            for (var i = 0; i < 30; i++)
            {
                var even = i % 2 == 0;
                if (how == "copy") GuardedFile.Copy(even ? fromB : fromA, vi, overwrite: true);
                else if (how == "bytes") GuardedFile.WriteAllBytes(vi, even ? b : a);
                else await GuardedFile.WriteAllBytesAsync(vi, even ? b : a);
                await Task.Delay(5);
            }
        }, a, b);
        Assert.True(reads > 0);
        Assert.Empty(broken);
        Assert.Equal(a, File.ReadAllBytes(vi));
        Assert.Empty(Directory.GetFiles(_dir, "*.part~"));
    }

    /// <summary>The control: written in place, as before, the same watcher does see half a file.</summary>
    [Fact]
    public async Task Written_in_place_a_reader_does_see_half_a_VI()
    {
        var vi = Path.Combine(_dir, "A.vi");
        byte[] a = Filled(1), b = Filled(2);
        System.IO.File.WriteAllBytes(vi, a);
        var broken = new List<string>();
        for (var round = 0; round < 10 && broken.Count == 0; round++)
            broken = (await WatchAsync(vi, async () =>
            {
                for (var i = 0; i < 30; i++)
                {
                    try { System.IO.File.WriteAllBytes(vi, i % 2 == 0 ? b : a); } catch (IOException) { }
                    await Task.Delay(5);
                }
            }, a, b)).Broken;
        Assert.NotEmpty(broken);
    }

    [Fact]
    public async Task A_rebuild_replaces_the_VI_whole()
    {
        if (PyLabview.Locate() is null) return;
        var source = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "bind-typedef", "class", "Gain.ctl");
        var vi = Path.Combine(_dir, "Gain.ctl");
        GuardedFile.WriteAllBytes(vi, File.ReadAllBytes(source));
        var py = new PyLabviewTools();
        var main = (string)JsonNode.Parse(await py.ExtractAsync(vi, Path.Combine(_dir, "x")))!["mainXml"]!;
        var first = File.ReadAllBytes(vi);
        // what a rebuild writes, for the reader to compare with
        var other = Path.Combine(_dir, "Other.ctl");
        Assert.True((bool)JsonNode.Parse(await py.RebuildAsync(main, other))!["ok"]!);
        JsonNode? answer = null;
        var (reads, broken) = await WatchAsync(vi, async () => answer = JsonNode.Parse(await py.RebuildAsync(main, vi)),
                                               first, File.ReadAllBytes(other));
        Assert.True((bool)answer!["ok"]!, answer.ToJsonString());
        Assert.True(reads > 0);
        Assert.Empty(broken);
        Assert.Equal(File.ReadAllBytes(other), File.ReadAllBytes(vi));
        Assert.Empty(Directory.GetFiles(_dir, "*.part~"));
    }

    [Fact]
    public void A_copy_keeps_the_time_of_its_source()
    {
        var from = Path.Combine(_dir, "from.vi");
        var to = Path.Combine(_dir, "to.vi");
        GuardedFile.WriteAllBytes(from, [1]);
        GuardedFile.WriteAllBytes(to, [2]);
        var written = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(from, written);
        GuardedFile.Copy(from, to, overwrite: true);
        Assert.Equal(written, File.GetLastWriteTimeUtc(to));
    }

    /// <summary>A reader without delete sharing (the one python opens) delays the rename; one that
    /// stays, but lets others write, gets the file written in place, as before.</summary>
    [Fact]
    public void A_held_VI_is_still_written_when_its_holder_allows_writing()
    {
        var vi = Path.Combine(_dir, "A.vi");
        GuardedFile.WriteAllBytes(vi, [1, 1, 1]);
        using (new FileStream(vi, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            GuardedFile.WriteAllBytes(vi, [2, 2]);
        Assert.Equal([2, 2], File.ReadAllBytes(vi));
        Assert.Empty(Directory.GetFiles(_dir, "*.part~"));
    }

    [Fact]
    public void A_read_only_VI_is_refused_and_kept()
    {
        var vi = Path.Combine(_dir, "A.vi");
        GuardedFile.WriteAllBytes(vi, [1]);
        File.SetAttributes(vi, FileAttributes.ReadOnly);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => GuardedFile.WriteAllBytes(vi, [2]));
            Assert.Equal([1], File.ReadAllBytes(vi));
            Assert.Empty(Directory.GetFiles(_dir, "*.part~"));
        }
        finally { File.SetAttributes(vi, FileAttributes.Normal); }
    }
}
