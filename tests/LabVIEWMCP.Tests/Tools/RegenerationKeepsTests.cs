using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// Point 9 of the 2026-11-28 request: "every edit is a full regeneration. It loses diagram layout
/// and the icon, drops typedef bindings on panes". MEASURED 2026-11-29 on LabVIEW 2026: Use
/// Config.vi (a Config.ctl control, indicator and constant, all bound) exported, a control's
/// description edited, regenerated with lvai_generate_vi - all three still TDCC-linked to
/// Config.ctl, the new description on the control, and the icon pixel-identical in icl8, icl4 and
/// the 1-bit ICON. The fixture is that VI with its typedef, as LabVIEW saved them.
/// </summary>
public sealed class RegenerationKeepsTests
{
    private static string Fixture(string name) =>
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "typedef-ctl", name);

    /// <summary>The reader writes `ctl=` for every bound instance, from the file's TDCC links (their
    /// LinkOffsetList names the uids) - so a regeneration from the export binds them again.</summary>
    [Fact]
    public async Task The_reader_names_the_typedef_of_every_bound_instance()
    {
        var setup = AixmlComposer.Locate(out _);
        if (setup is null) return;
        var dir = Directory.CreateTempSubdirectory("ctlx").FullName;
        try
        {
            var vi = Path.Combine(dir, "Use Config.vi");
            File.Copy(Fixture("Use Config.vi"), vi);
            Directory.CreateDirectory(Path.Combine(dir, "Types"));
            File.Copy(Fixture(Path.Combine("Types", "Config.ctl")), Path.Combine(dir, "Types", "Config.ctl"));
            var xml = Path.Combine(dir, "out.xml");
            var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"),
                [vi, xml], 120, default);
            Assert.True(run.ExitCode == 0, run.StdErr);
            var text = await File.ReadAllTextAsync(xml);
            var ctl = Path.Combine(dir, "Types", "Config.ctl").Replace("\\", "\\5C");
            foreach (var name in new[] { "Config in", "Config out", "default config" })
                Assert.Matches($"_name=\"{name}\"[^>]*ctl=\"{System.Text.RegularExpressions.Regex.Escape(ctl)}\"", text);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    /// <summary>pylabview paints icl8 index 0 as F1F1F1 where LabVIEW means white; set back unchanged
    /// LabVIEW stored it as DDDDDD (626 pixels of a kept icon darkened). The kept PNG says white.</summary>
    [Fact]
    public void A_kept_icon_is_written_in_LabVIEWs_colours()
    {
        var output = Path.Combine(Path.GetTempPath(), $"kept-{Guid.NewGuid():N}.png");
        try
        {
            Assert.True(IconImage.WritePylabviewIcl8AsLabview(Fixture("kept-icon-pylabview.png"), output));
            var before = PngPixels.Decode(Fixture("kept-icon-pylabview.png"));
            var after = PngPixels.Decode(output);
            Assert.Equal(626, before.Pixels.Count(p => p is { R: 0xF1, G: 0xF1, B: 0xF1 }));
            Assert.DoesNotContain(after.Pixels, p => p is { R: 0xF1, G: 0xF1, B: 0xF1 });
            Assert.Equal(626, after.Pixels.Count(p => p is { R: 0xFF, G: 0xFF, B: 0xFF }));
        }
        finally { File.Delete(output); }
    }

    /// <summary>LabVIEW's blank default - the composer skeleton's icon - is not kept: a VI that never
    /// had an icon drawn still gets a derived one on regeneration.</summary>
    [Fact]
    public void The_blank_default_icon_is_not_kept()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        Assert.True(DefaultIcon.IsBlankIcon(Fixture("blank-icon-pylabview.png")));
        Assert.False(DefaultIcon.IsBlankIcon(Fixture("kept-icon-pylabview.png")));
    }
}
