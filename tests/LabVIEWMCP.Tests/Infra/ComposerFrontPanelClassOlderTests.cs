using System.Text.RegularExpressions;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A class-typed CONTROL and INDICATOR in a file for a LabVIEW older than 2026 (issue #169). The
/// older-layout branch of write_class_links returned before the front-panel links, so a VI
/// composed into a project pinned to 25.0 was eBad: "LabVIEW Object 'Box in': Refers to a missing
/// LabVIEW class". LabVIEW 2026's Save for Previous to 25.0 of the same VI (2026-11-30) writes ONE
/// FPPI per class in LIfp and NO DDPI; the 2026 file has both. The composed 25.0 file with that
/// layout is execState 1 in LabVIEW 2026 (docs/aixml-backends.md). These pin the file and SKIP
/// where the composer or its interpreter is missing.
/// </summary>
public sealed class ComposerFrontPanelClassOlderTests
{
    private const string PassThrough = """
        <VI _name="Probe.vi" description="x">
          <Control _name="Motor in" type="ref{UDClassInst}" class="Motor.lvclass" uid="4200" uid_parent="root" value="" outputs="value:4200.value"/>
          <Indicator _name="Motor out" type="ref{UDClassInst}" class="Motor.lvclass" uid="4210" uid_parent="root" value="" inputs="value:4200.value"/>
        </VI>
        """;

    private static async Task<string?> FrontPanelLinksAsync(int major)
    {
        var setup = AixmlComposer.Locate(out _);
        if (setup is null) return null;
        var src = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "classprop");
        var dir = Path.Combine(Path.GetTempPath(), "fpclass-" + Guid.NewGuid().ToString("n")[..8]);
        try
        {
            foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
            {
                var to = Path.Combine(dir, Path.GetRelativePath(src, f));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(f, to);
            }
            var xml = Path.Combine(dir, "probe.xml");
            await File.WriteAllTextAsync(xml, PassThrough);
            var bundle = Path.Combine(dir, "bundle");
            var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
                ["--parts", setup.PartsDirectory, "--lv-version", major.ToString(System.Globalization.CultureInfo.InvariantCulture),
                 xml, Path.Combine(dir, "Probe.vi"), "--keep", bundle], 300, default);
            Assert.True(run.ExitCode == 0, run.StdErr);
            var main = await File.ReadAllTextAsync(Path.Combine(bundle, "Probe.xml"));
            var lifp = Regex.Match(main, "<LIfp>.*?</LIfp>", RegexOptions.Singleline);
            Assert.True(lifp.Success, "no LIfp section in the composed file");
            return lifp.Value;
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    private static int Count(string text, string tag) => Regex.Matches(text, "<" + tag + "[ >]").Count;

    [Fact]
    public async Task A_file_for_LabVIEW_2025_links_its_front_panel_class_with_one_FPPI_and_no_DDPI()
    {
        if (await FrontPanelLinksAsync(25) is not { } lifp) return;

        Assert.Equal(1, Count(lifp, "FPPI"));
        Assert.Equal(0, Count(lifp, "DDPI"));
        Assert.Contains("Motor.lvclass", lifp);
    }

    [Fact]
    public async Task A_file_for_LabVIEW_2026_keeps_FPPI_and_DDPI()
    {
        if (await FrontPanelLinksAsync(26) is not { } lifp) return;

        Assert.Equal(1, Count(lifp, "FPPI"));
        Assert.Equal(1, Count(lifp, "DDPI"));
    }
}
