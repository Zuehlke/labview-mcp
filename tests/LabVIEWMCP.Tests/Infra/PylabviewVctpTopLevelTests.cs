using System.Text;
using System.Text.RegularExpressions;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// VCTP's TopLevel list survives a pylabview round trip past 32 767 entries (patches.json
/// `vctp-toplevel-u2p2`, issue #213). LabVIEW writes the list's count, and each entry, in the
/// variable-size form the reader reads (2 bytes, or 4 with the top bit set above 0x7FFF); upstream
/// pylabview wrote 2 bytes whatever the value. A 2 MB top-level application VI of LabVIEW 2025 with
/// 46 161 entries then came back from a pure extract + rebuild with a count of `b4 51` instead of
/// `80 00 b4 51`, and the reader looped over 877 723 648 entries.
///
/// No VI that large is checked in: the test grows the TopLevel list of `Large Enum.ctl`'s extract
/// to 33 009 entries (each naming an existing flat type), rebuilds, and reads it back. Measured
/// against upstream's writer on 2026-12-13: the re-extract read 14 018 489 entries and was stopped
/// after 60 s. SKIPS where the bundled interpreter is missing.
/// </summary>
public sealed class PylabviewVctpTopLevelTests
{
    private static readonly string Fixture = Path.Combine(
        RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "large-typedesc", "Large Enum.ctl");

    private static readonly Regex Entry = new(@"<TypeDesc Index=""(\d+)"" FlatTypeID=""(\d+)"" />", RegexOptions.Compiled);

    private static List<string> TopLevel(string xml)
    {
        var start = xml.IndexOf("<TopLevel>", StringComparison.Ordinal);
        var end = xml.IndexOf("</TopLevel>", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "the extract has no VCTP TopLevel list");
        return Entry.Matches(xml[start..end]).Select(m => m.Groups[2].Value).ToList();
    }

    [Fact]
    public async Task A_top_level_list_past_32767_entries_is_rebuilt_and_read_back()
    {
        if (PyLabview.Locate() is not { } bundle) return;
        var dir = Path.Combine(Path.GetTempPath(), "vctptop-" + Guid.NewGuid().ToString("n")[..8]);
        try
        {
            var xml = Path.Combine(dir, "x", "a.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(xml)!);
            var extract = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy, ["-x", "-i", Fixture, "-m", xml], 120, default);
            Assert.True(extract.ExitCode == 0, extract.StdErr);

            var text = await File.ReadAllTextAsync(xml);
            var original = TopLevel(text);
            Assert.NotEmpty(original);
            const int grown = 33_009; // past 0x7FFF, so the count takes the 4-byte form
            var at = text.IndexOf("</TopLevel>", StringComparison.Ordinal);
            var indent = text[..at].Length - text[..at].TrimEnd(' ').Length;
            var add = new StringBuilder();
            for (var i = original.Count; i < grown; i++)
                add.Append("  <TypeDesc Index=\"").Append(i + 1).Append("\" FlatTypeID=\"").Append(original[i % original.Count])
                   .Append("\" />\n").Append(' ', indent);
            await File.WriteAllTextAsync(xml, text[..at] + add + text[at..]);

            var rebuilt = Path.Combine(dir, "rebuilt.ctl");
            var create = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy, ["-c", "-m", xml, "-i", rebuilt], 120, default);
            Assert.True(create.ExitCode == 0, create.StdErr);

            // unpatched, this read never ends: the count is read as (0x80F1 & 0x7FFF) << 16 | the first entry
            var again = Path.Combine(dir, "y", "a.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(again)!);
            var reread = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy, ["-x", "-i", rebuilt, "-m", again], 60, default);
            Assert.True(reread.ExitCode == 0, reread.StdErr);
            var back = TopLevel(await File.ReadAllTextAsync(again));
            Assert.Equal(grown, back.Count);
            Assert.Equal(TopLevel(await File.ReadAllTextAsync(xml)), back);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }
}
