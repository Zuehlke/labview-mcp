// ViIconFileRouteTests.cs - lvai_set_vi_icon route "file": the icon written into a real VI with no
// LabVIEW. The reference is LabVIEW's own Set VI Icon of the same lines on the same 20.0 VI
// (ScaleAndJoin-set-by-labview.vi, 2026-12-05): the three icon resources must be byte-identical,
// and the file must keep its version where LabVIEW wrote 26.0. SKIPS where the bundled interpreter
// is missing.
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

[Collection("StaleInMemoryGuard")]
public sealed class ViIconFileRouteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "iconfile-" + Guid.NewGuid().ToString("n")[..8]);

    public ViIconFileRouteTests()
    {
        Directory.CreateDirectory(_dir);
        StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(
            new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase));
    }

    public void Dispose()
    {
        StaleInMemoryGuard.Override = null;
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static string Fixture(params string[] parts) =>
        Path.Combine([RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", .. parts]);

    private string Copy(string source, string name)
    {
        var target = Path.Combine(_dir, name);
        File.Copy(source, target);
        return target;
    }

    private static bool Ready() => PyLabview.Locate() is not null && StatusTools.ScriptsDirectory() is not null;

    [Fact]
    public async Task Drawn_lines_land_as_LabVIEWs_Set_VI_Icon_writes_them_and_the_version_is_kept()
    {
        if (!Ready()) return;
        // Palette.vi is the same 20.0 VI LabVIEW set the reference icon on, with another icon
        var vi = Copy(Fixture("icons", "Palette.vi"), "Scale And Join.vi");
        var version = SaveVersions.Of(vi);

        var answer = JsonNode.Parse(await new IconTools(null!).SetViIconAsync(
            vi, line1: "SCALE", line2: "JOIN", bannerColor: "993366",
            readBackPath: Path.Combine(_dir, "readback.png")))!;

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        var reference = File.ReadAllBytes(Fixture("icons", "ScaleAndJoin-set-by-labview.vi"));
        var written = File.ReadAllBytes(vi);
        foreach (var type in new[] { "ICON", "icl4", "icl8" })
            Assert.Equal(RsrcMap.Blocks(reference, type)[0], RsrcMap.Blocks(written, type)[0]);
        Assert.Equal(version, SaveVersions.Of(vi));
        Assert.False(BulkTools.ContainsCompiledCode(vi));
        // the read-back is the icon as LabVIEW's reader shows it
        Assert.Equal(PngPixels.Decode(Fixture("icons", "ScaleAndJoin-set-by-labview.png")).Pixels,
                     PngPixels.Decode(Path.Combine(_dir, "readback.png")).Pixels);
    }

    [Fact]
    public async Task The_icon_editors_layers_are_removed_and_the_other_tags_kept()
    {
        if (!Ready()) return;
        var vi = Copy(Fixture("layout", "hotpoints", "Deposit.vi"), "Deposit.vi");
        Assert.True(ViIconLayers.Read(vi).HasIconEditorData);

        var answer = JsonNode.Parse(await new IconTools(null!).SetViIconAsync(
            vi, line1: "DEP", readBackPath: Path.Combine(_dir, "readback.png")))!;

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.True(answer["iconLayersRemoved"]!.GetValue<bool>());
        Assert.False(ViIconLayers.Read(vi).HasIconEditorData);
        var vits = RsrcMap.Blocks(File.ReadAllBytes(vi), "VITS")[0];
        Assert.Contains("DQMH_Event_Type", System.Text.Encoding.Latin1.GetString(vits));
    }

    [Fact]
    public async Task A_VI_LabVIEW_holds_in_memory_is_not_written_on_route_file()
    {
        if (!Ready()) return;
        var vi = Copy(Fixture("icons", "Palette.vi"), "Palette.vi");
        var before = File.ReadAllBytes(vi);
        StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(
            new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase) { [vi] = ("main", true) });

        var answer = JsonNode.Parse(await new IconTools(null!).SetViIconAsync(vi, line1: "NO", route: "file"))!;

        Assert.Equal("viInMemory", answer["errorKind"]!.GetValue<string>());
        Assert.Equal(before, File.ReadAllBytes(vi));
    }

    /// <summary>
    /// The default route hands a held VI to LabVIEW (2026-12-06): this is the test of what it
    /// recognises as "held". The fallback itself needs a running LabVIEW and was measured live
    /// (lvai_create_accessors' icons, docs/class-icons.md).
    /// </summary>
    [Fact]
    public void Only_a_viInMemory_refusal_sends_the_default_route_to_LabVIEW()
    {
        Assert.True(IconTools.HeldInMemory(Json.Error("viInMemory", "held"), out var detail));
        Assert.Equal("held", detail);
        Assert.False(IconTools.HeldInMemory(Json.Error("badIconImage", "x"), out _));
        Assert.False(IconTools.HeldInMemory("{\"ok\":true}", out _));
        Assert.False(IconTools.HeldInMemory("not json", out _));
    }

    [Fact]
    public async Task An_unknown_route_is_refused()
    {
        var answer = JsonNode.Parse(await new IconTools(null!).SetViIconAsync(
            Fixture("icons", "Palette.vi"), line1: "X", route: "disk"))!;
        Assert.Equal("badArguments", answer["errorKind"]!.GetValue<string>());
    }

    [Fact]
    public async Task Read_icons_reads_VIs_from_the_files_without_LabVIEW()
    {
        var outDir = Path.Combine(_dir, "out");
        var answer = JsonNode.Parse(await new OwnerIconTools(null!).ReadIconsAsync(
            Fixture("icons", "Palette.vi") + "\n" + Fixture("icons", "ScaleAndJoin-set-by-labview.vi"), outDir))!;

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("file", answer["viRoute"]!.GetValue<string>());
        Assert.Equal(PngPixels.Decode(Fixture("icons", "Palette-labview.png")).Pixels,
                     PngPixels.Decode(Path.Combine(outDir, "Palette.png")).Pixels);
    }
}
