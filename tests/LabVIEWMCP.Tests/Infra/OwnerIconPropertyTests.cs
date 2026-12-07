// OwnerIconPropertyTests.cs - NI.Lib.Icon encoded and decoded with no LabVIEW, and lvai_set_owner_icon's
// FILE route (2026-12-06). The reference is LabVIEW's own write (Fixtures/owner-icon: `Tool by-labview`
// is `Tool before` after lvai_set_owner_icon on LabVIEW's route with test.png, `Alpha by-labview` the
// same with alpha.png, LabVIEW 2026). LabVIEW's zlib stream and its choice for off-cube colours are
// not reproduced (docs/class-icons.md §9c), so the comparison is of what LabVIEW reads: the header,
// the palette, the web-safe indices and the mask.
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

public sealed class OwnerIconPropertyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ownericon-" + Guid.NewGuid().ToString("n")[..8]);

    public OwnerIconPropertyTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static string Fixture(string name) =>
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "owner-icon", name);

    private static string IconText(string owner) => IconOwners.Read(Fixture(owner)).IconProperty!;

    [Theory]
    [InlineData("Tool before.lvclass")]
    [InlineData("Tool by-labview.lvclass")]
    [InlineData("GH_Render 20.lvlib")]
    public void LabViewsSixBitTextRoundTrips(string owner)
    {
        var text = IconText(owner);
        Assert.Equal(text, OwnerIconProperty.SixBit(OwnerIconProperty.FromSixBit(text)));
    }

    [Fact]
    public void LabViewsWriteDecodesToTheMeasuredLayout()
    {
        var bytes = OwnerIconProperty.FromSixBit(IconText("Tool by-labview.lvclass"));
        Assert.Equal(OwnerIconProperty.Constant, bytes[4..(4 + OwnerIconProperty.Constant.Length)]);
        var icon = OwnerIconProperty.Decode(IconText("Tool by-labview.lvclass"));
        Assert.Equal(0x26008000u, icon.Version);
        Assert.Equal(OwnerIconProperty.Palette, icon.Colours);
        Assert.Equal(1024, icon.Indices.Length);
        Assert.Equal(128, icon.Mask.Length);
        Assert.Equal(0x20008000u, OwnerIconProperty.Decode(IconText("GH_Render 20.lvlib")).Version);
    }

    [Fact]
    public void WebSafePixelsAndTheMaskAreLabViews()
    {
        var png = PngPixels.Decode(Fixture("test.png"));
        var ours = OwnerIconProperty.FromImage(png, 0x26008000);
        var labview = OwnerIconProperty.Decode(IconText("Tool by-labview.lvclass"));
        var differing = 0;
        for (var i = 0; i < 1024; i++)
        {
            var p = png.Pixels[i];
            if (ours.Indices[i] == labview.Indices[i]) continue;
            differing++;
            Assert.False(p.A == 0 || IconImage.IsWebSafe(new IconImage.Rgb(p.R, p.G, p.B)),
                $"pixel {i % 32},{i / 32} ({p}) is web-safe: ours {ours.Indices[i]}, LabVIEW {labview.Indices[i]}");
        }
        Assert.True(differing <= 8, $"{differing} pixels differ (LabVIEW's off-cube choice measured 8)");
        Assert.Equal(labview.Mask, ours.Mask);
    }

    [Fact]
    public void TheMaskFollowsAlphaFourteenAndLeavesWhiteOut()
    {
        var ours = OwnerIconProperty.FromImage(PngPixels.Decode(Fixture("alpha.png")), 0x26008000);
        Assert.Equal(OwnerIconProperty.Decode(IconText("Alpha by-labview.lvclass")).Mask, ours.Mask);
    }

    [Fact]
    public void EncodedIconDecodesToItself()
    {
        var ours = OwnerIconProperty.FromImage(PngPixels.Decode(Fixture("test.png")), 0x20008000);
        var back = OwnerIconProperty.Decode(OwnerIconProperty.Encode(ours));
        Assert.Equal(ours.Version, back.Version);
        Assert.Equal(ours.Indices, back.Indices);
        Assert.Equal(ours.Mask, back.Mask);
        Assert.Equal(ours.Bits, back.Bits);
        Assert.Equal(ours.Colours, back.Colours);
    }

    [Fact]
    public void FileRouteChangesTheIconLineOnlyAndKeepsThePin()
    {
        var lib = Path.Combine(_dir, "GH_Render.lvlib");
        File.Copy(Fixture("GH_Render 20.lvlib"), lib);
        var before = File.ReadAllText(lib).Split('\n');
        var png = Fixture("test.png");
        var image = PngPixels.Decode(png);
        var answer = JsonNode.Parse(OwnerIconTools.WriteIconFile(IconOwners.Read(lib), png, image,
            PngPixels.NonWebSafeColours(image), Path.Combine(_dir, "read", "GH_Render.lvlib.png"), "test"))!;

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        Assert.Equal("20008000", answer["ownerLvVersionAfter"]!.GetValue<string>());
        var after = File.ReadAllText(lib).Split('\n');
        Assert.Equal(before.Length, after.Length);
        var changed = Enumerable.Range(0, before.Length).Where(i => before[i] != after[i]).ToList();
        Assert.Single(changed);
        Assert.StartsWith("\t<Property Name=\"NI.Lib.Icon\" Type=\"Bin\">", after[changed[0]]);
        Assert.Equal(0x20008000u, OwnerIconProperty.Decode(IconOwners.Read(lib).IconProperty!).Version);
        Assert.True(File.Exists(answer["ownerIcon"]!["readBackPng"]!.GetValue<string>()));
    }

    [Fact]
    public void AMissingIconIsInsertedInNameOrder()
    {
        var lines = File.ReadAllText(Fixture("GH_Render 20.lvlib")).Split('\n')
            .Where(l => !l.Contains("NI.Lib.Icon")).ToArray();
        var edited = OwnerXmlEdit.SetIcon(string.Join('\n', lines), "!!#!").Split('\n');
        var at = Array.FindIndex(edited, l => l.Contains("NI.Lib.Icon"));
        Assert.Contains("NI.Lib.Description", edited[at - 1]);
        Assert.Contains("NI.Lib.Version", edited[at + 1]);
        Assert.Equal("\t<Property Name=\"NI.Lib.Icon\" Type=\"Bin\">!!#!</Property>", edited[at].TrimEnd('\r'));
    }

    /// <summary>
    /// lvai_read_icons reads an owner's icon from its file, no LabVIEW - icons drawn in the icon
    /// editor (masks with white inside), each against LabVIEW's own Get Icon read (2026-12-06).
    /// </summary>
    [Fact]
    public async Task ReadIconsReadsOwnersFromTheFilesAsLabViewDoes()
    {
        var fixtures = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures");
        var flathead = Path.Combine(fixtures, "basic-interfaces", "Flathead", "Flathead.lvclass");
        var weather = Path.Combine(fixtures, "housekeeping", "Weather Monitor Views.lvlib");
        var outDir = Path.Combine(_dir, "out");
        var answer = JsonNode.Parse(await new OwnerIconTools(null!).ReadIconsAsync(
            flathead + "\n" + weather, outDir, baseDir: fixtures))!;

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal(2, answer["ownersFromFile"]!.GetValue<int>());
        Assert.Equal(PngPixels.Decode(Fixture("Flathead-labview.png")).Pixels,
                     PngPixels.Decode(Path.Combine(outDir, "basic-interfaces", "Flathead", "Flathead.lvclass.png")).Pixels);
        Assert.Equal(PngPixels.Decode(Fixture("Weather Monitor Views-labview.png")).Pixels,
                     PngPixels.Decode(Path.Combine(outDir, "housekeeping", "Weather Monitor Views.lvlib.png")).Pixels);
    }
}
