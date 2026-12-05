// ViIconFileTests.cs - a VI's icon read out of the FILE equals LabVIEW's own read (Get VI Icon),
// measured 2026-12-05: Palette.vi carries every icl8 index four times, the *-labview.png files are
// what lvai_read_icons route "labview" wrote for them. Increment.vi is the VI that showed LabVIEW's
// reading table differs from the Mac palette in the 40 ramp entries.
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

public sealed class ViIconFileTests
{
    private static string Icons(string name) =>
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "icons", name);

    private static string Layout(string name) =>
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "hotpoints", name);

    private static IconImage.Rgb[] Png(string path) =>
        [.. PngPixels.Decode(path).Pixels.Select(p => new IconImage.Rgb(p.R, p.G, p.B))];

    [Theory]
    [InlineData("Palette.vi", "Palette-labview.png")]
    [InlineData("ScaleAndJoin-set-by-labview.vi", "ScaleAndJoin-set-by-labview.png")]
    public void The_file_read_equals_LabVIEWs_read(string vi, string labviewPng)
    {
        var icon = ViIconFile.Read(File.ReadAllBytes(Icons(vi)));
        Assert.NotNull(icon);
        Assert.Equal(ViIconFile.Icl8, icon.Value.Source);
        Assert.Equal(Png(Icons(labviewPng)), icon.Value.Pixels);
    }

    [Theory]
    [InlineData("Increment.vi", "Increment-labview.png")]
    [InlineData("Deposit.vi", "Deposit-labview.png")]
    public void Real_VIs_read_as_LabVIEW_reads_them(string vi, string labviewPng) =>
        Assert.Equal(Png(Icons(labviewPng)), ViIconFile.Read(File.ReadAllBytes(Layout(vi)))!.Value.Pixels);

    [Fact]
    public void The_reading_table_differs_from_the_Mac_table_only_in_the_ramps_and_index_0()
    {
        var differing = Enumerable.Range(0, 256)
            .Where(i => ViIconFile.Palette256[i] != ViIconFile.MacPalette256[i]).ToList();
        Assert.Equal(0, differing[0]);                          // white, F1F1F1 in pylabview
        Assert.All(differing.Skip(1), i => Assert.InRange(i, 215, 254));
        Assert.Equal(new IconImage.Rgb(0xFF, 0xFF, 0xFF), ViIconFile.Palette256[0]);
        Assert.Equal(new IconImage.Rgb(0xFF, 0xFF, 0xCC), ViIconFile.MacPalette256[1]);
        Assert.Equal(new IconImage.Rgb(0xEE, 0x00, 0x00), ViIconFile.MacPalette256[215]);
        Assert.Equal(new IconImage.Rgb(0x11, 0x11, 0x11), ViIconFile.MacPalette256[254]);
        Assert.Equal(new IconImage.Rgb(0, 0, 0), ViIconFile.Palette256[255]);
        Assert.Equal(256, ViIconFile.MacPalette256.Distinct().Count());
    }

    [Fact]
    public void WritePng_writes_the_icon_and_names_its_source()
    {
        var png = Path.Combine(Path.GetTempPath(), "viiconfile-" + Guid.NewGuid().ToString("n")[..8] + ".png");
        try
        {
            Assert.Equal(ViIconFile.Icl8, ViIconFile.WritePng(Icons("Palette.vi"), png));
            Assert.Equal(Png(Icons("Palette-labview.png")), Png(png));
        }
        finally { File.Delete(png); }
    }
}
