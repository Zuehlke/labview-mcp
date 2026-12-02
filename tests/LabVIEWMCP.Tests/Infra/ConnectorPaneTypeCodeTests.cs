using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Guards `docs/connector-pane-typecodes.tsv`, the second half of a connector pane.
///
/// WHY A TABLE NEEDS A TEST. A pane is written into a VI TWICE - `conId` in the front-panel heap
/// and a two-byte `Pattern` on the pane's own Function type descriptor - and the second is the first
/// shifted three places, plus the orientation in the low three bits. `scripts/pylv-conpane.py` cannot change a pane's pattern without both,
/// and a wrong pair produces a VI whose heap and type descriptor disagree, which is the kind of
/// damage that shows up as a crash rather than a message. The table is harvested, so the risk is
/// not that it is wrong today but that a re-harvest after a LabVIEW upgrade silently drops rows or
/// writes a code that no longer fits the pattern id.
///
/// Nothing here touches LabVIEW: it is arithmetic over two checked-in tables.
/// </summary>
public class ConnectorPaneTypeCodeTests
{
    private static IReadOnlyList<string[]> Rows(string relativePath)
    {
        var path = Res.FindRepoFile(relativePath);
        Assert.NotNull(path);
        return File.ReadAllLines(path!)
            .Where(l => !l.StartsWith('#') && l.Trim().Length > 0)
            .Select(l => l.Split('\t'))
            .Where(c => int.TryParse(c[0], out _))     // both tables carry a bare header row
            .ToList();
    }

    private static IReadOnlyList<string[]> TypeCodes() => Rows("docs/connector-pane-typecodes.tsv");
    private static IReadOnlyList<string[]> Geometry() => Rows("docs/connector-pane-patterns.tsv");

    /// <summary>
    /// A truncated harvest would pass every other check in this file by having nothing left to
    /// disagree with. 25 of the 36 patterns were measured on 2026-08-24; since 2026-12-02 a row stands
    /// for every pattern with measured geometry (32).
    /// </summary>
    [Fact]
    public void TheHarvestIsNotTruncated()
    {
        var rows = TypeCodes();
        Assert.True(rows.Count >= 32, $"only {rows.Count} pattern codes - was the harvest cut short?");
        Assert.All(rows, c => Assert.InRange(int.Parse(c[0]), 4800, 4835));
        Assert.All(rows, c => Assert.InRange(Convert.ToInt32(c[1], 16), 0, 0xFFFF));
    }

    /// <summary>
    /// Every pattern code must pair with a pattern whose GEOMETRY is known, and the two tables must
    /// agree on how many slots that pattern has. A code without geometry is unusable - the script
    /// needs the rectangles to decide which slot is an edge - and a slot count that disagrees means
    /// one of the two tables was harvested from a different LabVIEW.
    /// </summary>
    [Fact]
    public void EveryCodeHasMeasuredGeometryOfTheSameSize()
    {
        var geometry = Geometry().ToDictionary(c => int.Parse(c[0]), c => c);

        foreach (var row in TypeCodes())
        {
            var conId = int.Parse(row[0]);
            Assert.True(geometry.TryGetValue(conId, out var geo),
                $"pattern {conId} has a type code but no row in connector-pane-patterns.tsv");

            var slots = geo![8].Trim();
            Assert.False(slots is "" or "-",
                $"pattern {conId} has a type code but its geometry was never measured");
            Assert.Equal(int.Parse(row[2]), slots.Split(';').Length);
        }
    }

    /// <summary>
    /// EVERY CODE IS UPRIGHT: `Pattern == (conId - 4800) << 3`. The low three bits of a pane's code
    /// are its ORIENTATION (1 Rotate 90, 2 Flip Horizontal, 4 mirror top to bottom), mirrored by the
    /// heap's conPane `permutation` - 244 of 244 random vi.lib VIs agreed on LabVIEW 2026,
    /// 2026-12-02. The table holds what the composer and `pylv-conpane.py` write onto a pane with no
    /// `permutation`, so a turned code here would make heap and type disagree.
    ///
    /// Until 2026-12-02 this file asserted the opposite ("the low field is not the orientation")
    /// and the table carried six sample VIs' orientations (4804, 4808, 4809, 4821, 4829, 4831).
    /// </summary>
    [Fact]
    public void EveryCodeIsTheUprightShiftedPatternId()
    {
        foreach (var row in TypeCodes())
        {
            var conId = int.Parse(row[0]);
            Assert.Equal($"0x{(conId - 4800) << 3:X}", row[1]);
        }
    }
}
