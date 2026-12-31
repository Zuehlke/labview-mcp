using System.Text.RegularExpressions;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A row of an array constant that would be higher than 300 px goes on in a second column (2026-12-31). A test
/// table whose row holds two whole session clusters was 540 px high, and two loops over such tables made
/// diagrams of 1416 and 1454 px (ATM run cold-15); laid out again with this, the same eight test VIs all came
/// out within the budget. The composed VI is read back with pylabview; SKIPS where the interpreter is missing.
/// </summary>
public sealed class ComposerTallArrayRowTests
{
    private static int[] Box(XElement e) =>
        [.. Regex.Matches(e.Element("bounds")!.Value, "-?\\d+").Select(m => int.Parse(m.Value))];

    /// <summary>The element cluster of the one array constant of <paramref name="fields"/> strings, its fields in order.</summary>
    private static async Task<(int[] Element, List<int[]> Fields)?> RowAsync(int fields)
    {
        if (AixmlComposer.Locate(out _) is not { } setup || PyLabview.Locate() is not { } bundle) return null;
        var dir = Path.Combine(Path.GetTempPath(), "tallrow-" + Guid.NewGuid().ToString("n")[..8]);
        Directory.CreateDirectory(Path.Combine(dir, "x"));
        try
        {
            var type = "array{cluster{" + string.Join(",", Enumerable.Range(1, fields).Select(i => $"string.F{i}")) + "}}";
            var value = "[[" + string.Join(",", Enumerable.Range(1, fields).Select(i => $"v{i}")) + "]]";
            var xml = Path.Combine(dir, "Row.xml");
            var vi = Path.Combine(dir, "Row.vi");
            await File.WriteAllTextAsync(xml, $"""
                <VI _name="Row.vi" description="One tall row.">
                  <Constant _name="Cases" outputs="value:4202.value" type="{type}" uid="4202" value="{value}"/>
                  <Indicator _name="Out" inputs="value:4202.value" type="{type}" uid="4210" value="[]"/>
                </VI>
                """);
            var composed = await AixmlComposer.ComposeAsync(setup, xml, vi, [], 300, default);
            Assert.True(composed.Written, composed.Message);
            var extract = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy,
                ["-x", "-i", vi, "-m", Path.Combine(dir, "x", "Row.xml")], 120, default);
            Assert.True(extract.ExitCode == 0, extract.StdErr);
            var heap = XElement.Load(Directory.GetFiles(Path.Combine(dir, "x"), "*_BDHb.xml").Single());
            var row = heap.Descendants().Single(d => (string?)d.Attribute("class") == "indArr" && d.Element("ddo") is not null).Element("ddo")!;
            var byUid = row.Element("paneHierarchy")!.Element("zPlaneList")!.Elements().ToDictionary(e => (string)e.Attribute("uid")!);
            return (Box(row), [.. row.Element("ddoList")!.Elements().Select(e => Box(byUid[(string)e.Attribute("uid")!]))]);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task A_row_within_300_px_stays_one_column()
    {
        if (await RowAsync(8) is not { } row) return;
        Assert.Single(row.Fields.Select(f => f[1]).Distinct());
        Assert.Equal(row.Fields.Select(f => f[0]).Order(), row.Fields.Select(f => f[0]));
    }

    [Fact]
    public async Task A_higher_row_goes_on_in_columns_its_fields_in_order_and_none_covering_another()
    {
        if (await RowAsync(40) is not { } row) return;
        Assert.True(row.Element[2] - row.Element[0] <= 306, $"{string.Join(",", row.Element)}");   // 300 and the frame
        Assert.True(row.Fields.Select(f => f[1]).Distinct().Count() >= 2);
        for (var i = 1; i < row.Fields.Count; i++)
        {
            var (a, b) = (row.Fields[i - 1], row.Fields[i]);
            // under the one before, or at the top of the next column
            Assert.True((b[1] == a[1] && b[0] >= a[2]) || (b[1] >= a[3] && b[0] == row.Fields[0][0]), $"field {i}");
        }
        // the frame holds the last column too
        var wide = row.Fields.Max(f => f[3]) - row.Fields.Min(f => f[1]);
        Assert.InRange(row.Element[3] - row.Element[1], wide, wide + 12);
    }
}
