using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The composer's LabVIEW 2015 output against LabVIEW's OWN 2015 files (2026-12-07).
///
/// THE FIXTURES ARE THE REAL ARTEFACT: `Fixtures/lv2015/*.vi` are ten skeletons of
/// `scripts/aixml-skeletons` composed as 2026, loaded by LabVIEW 2026 and saved by its IDE dialog
/// File > Save for Previous Version > 2015. Composed afresh with --lv-version 15, each must carry
/// the same version stamps, the same SourceOnly variant bytes (VITS), the same LVSR Field90 - 16
/// zero bytes in 2015, where 2019 and later write the MD5 of nothing - and the same block-diagram
/// link records as LabVIEW's file. The rest of the comparison (FPHb differs only in TypeID
/// numbering, BDHb only in clumpNum/dsw/inplace/dIdx, the extra blocks LabVIEW 2019 also accepted)
/// is in docs/aixml-backends.md. No LabVIEW 2015 has loaded a composed file: this is the whole
/// evidence. SKIPS where the bundled interpreter or the composer is missing, or a skeleton's
/// callee is not installed (the release runner has no LabVIEW).
/// </summary>
public sealed class ComposerLv2015ReferenceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lv2015ref-" + Guid.NewGuid().ToString("n")[..8]);

    public ComposerLv2015ReferenceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static string Skeletons => Path.Combine(RepoTree.Root, "scripts", "aixml-skeletons");

    private static string Fixtures => Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "lv2015");

    private sealed record Extracted(XElement Main, byte[] Vits, byte[] Field90);

    private async Task<Extracted> ExtractAsync(PyLabview.Bundle bundle, string vi, string name)
    {
        var x = Path.Combine(_dir, "x-" + name);
        Directory.CreateDirectory(x);
        var main = Path.Combine(x, "m.xml");
        var run = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy, ["-x", "-i", vi, "-m", main], 120, default);
        Assert.True(File.Exists(main), run.StdErr);
        return new Extracted(XElement.Load(main),
            await File.ReadAllBytesAsync(Path.Combine(x, "m_VITS.bin")),
            await File.ReadAllBytesAsync(Path.Combine(x, "m_LVSR_Field90.bin")));
    }

    private static List<string> DiagramLinks(XElement main) =>
        main.Descendants("LIbd").Descendants("BDHP").Elements()
            .Select(rec => string.Join(" | ",
                rec.Name.LocalName,
                string.Join("/", rec.Element("LinkSaveQualName")?.Elements("String").Select(s => s.Value) ?? []),
                rec.Element("APILinkContent")?.Value ?? "",
                string.Join(",", rec.Descendants("Offset").Select(o => o.Value))))
            .ToList();

    private static IEnumerable<string> Versions(XElement main) =>
        main.Descendants("Version").Take(2).Select(v => (string?)v.Attribute("Major") + "." + (string?)v.Attribute("Minor"));

    public static TheoryData<string> Names() =>
        new(Directory.EnumerateFiles(Fixtures, "*.vi").Select(Path.GetFileNameWithoutExtension).OfType<string>().Order());

    [Theory]
    [MemberData(nameof(Names))]
    public async Task Composed_as_15_the_file_carries_LabVIEWs_own_2015_records(string name)
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        var vi = Path.Combine(_dir, name + ".vi");
        // the skeleton is in the short form; the composer reads what the server hands it, expanded
        var xml = Path.Combine(_dir, name + ".xml");
        await File.WriteAllTextAsync(xml, AixmlShorthand.Expand(await File.ReadAllTextAsync(Path.Combine(Skeletons, name + ".xml"))).Xml);
        var compose = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            ["--parts", setup.PartsDirectory, "--lv-version", "15", xml, vi], 300, default);
        if (compose.StdErr.Contains("neither near the caller nor in the installation", StringComparison.Ordinal)) return;
        Assert.True(compose.ExitCode == 0, compose.StdErr);

        var ours = await ExtractAsync(setup.Bundle, vi, "composed");
        var labview = await ExtractAsync(setup.Bundle, Path.Combine(Fixtures, name + ".vi"), "labview");

        Assert.Equal(["15.0", "15.0"], Versions(labview.Main));
        Assert.Equal(Versions(labview.Main), Versions(ours.Main));
        Assert.Equal(labview.Vits, ours.Vits);
        Assert.Equal(new byte[16], labview.Field90);
        Assert.Equal(labview.Field90, ours.Field90);
        Assert.Equal(DiagramLinks(labview.Main), DiagramLinks(ours.Main));
    }

    /// <summary>A map is LabVIEW 2019 and later: composed as 15 it is refused, as 19 it is written.</summary>
    [Fact]
    public async Task A_map_is_refused_for_LabVIEW_2015_and_written_for_2019()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        var aixml = Path.Combine(RepoTree.Root, "experiments", "aixml-without-grpc", "tests", "t215_map_insert_look.xml");
        var composer = Path.Combine(setup.ComposerDirectory, "aixml2vi.py");

        var old = await PyLabview.RunAsync(setup.Bundle, composer,
            ["--parts", setup.PartsDirectory, "--lv-version", "15", aixml, Path.Combine(_dir, "m15.vi")], 300, default);
        Assert.Equal(2, old.ExitCode);
        Assert.Contains("UNSUPPORTED:", old.StdErr);
        Assert.Contains("map or set type is LabVIEW 2019 and later", old.StdErr);

        var newer = await PyLabview.RunAsync(setup.Bundle, composer,
            ["--parts", setup.PartsDirectory, "--lv-version", "19", aixml, Path.Combine(_dir, "m19.vi")], 300, default);
        Assert.True(newer.ExitCode == 0, newer.StdErr);
    }
}
