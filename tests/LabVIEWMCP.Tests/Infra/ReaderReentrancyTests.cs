using System.Text.RegularExpressions;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// vi2aixml.py's execution trailer, <c>&lt;?lvmcp exec ...?&gt;</c>, on VIs LabVIEW saved itself.
///
/// THE FIXTURES ARE REAL ARTEFACTS (2026-12-20): one VI composed preallocated, one shared and one
/// not reentrant, then saved by LabVIEW 2026 - normally (`Preallocated Saved 2026.vi`) and with
/// Save for Previous to 2023. LabVIEW reads them over COM (lvai_exec_state) as preallocated,
/// shared clones and preallocated. The 2023 files carry IsReentrant 0 with SaveParallel 1, as
/// most of vi.lib does; the reader copied the raw bits, and an agent reading `IsReentrant="0"`
/// told a user their preallocated VI was not reentrant.
/// </summary>
public sealed class ReaderReentrancyTests
{
    private static async Task<Dictionary<string, string>?> TrailerAsync(string fixture)
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return null;
        var path = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "reader", "reentrancy", fixture);
        var output = Path.Combine(Path.GetTempPath(), "reader-" + Guid.NewGuid().ToString("n")[..8] + ".xml");
        try
        {
            var result = await AixmlComposer.ReadAsync(setup, path, output, 120, default);
            Assert.True(result.Written, result.Message);
            var trailer = Regex.Match(File.ReadAllText(output), @"<\?lvmcp exec ([^?]*)\?>");
            Assert.True(trailer.Success, "no exec trailer");
            return Regex.Matches(trailer.Groups[1].Value, @"(\w+)=""([^""]*)""")
                        .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
        }
        finally
        {
            try { File.Delete(output); } catch (IOException) { }
        }
    }

    [Theory]
    [InlineData("Preallocated Saved 2023.vi", "1", "0")]
    [InlineData("Shared Saved 2023.vi", "1", "1")]
    [InlineData("Preallocated Saved 2026.vi", "1", "0")]
    [InlineData("Not Reentrant.vi", "0", "0")]
    public async Task The_trailer_reads_reentrancy_as_LabVIEW_does(string fixture, string reentrant, string pooled)
    {
        if (await TrailerAsync(fixture) is not { } exec) return;
        Assert.Equal(reentrant, exec["IsReentrant"]);
        Assert.Equal(pooled, exec["PooledReentrancy"]);
    }
}
