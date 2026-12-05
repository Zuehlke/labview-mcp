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

    /// <summary>THE COMPOSER BINDS a typedef instance in the file (2026-12-05): Use Config.vi's export
    /// recomposed gives three bound instances - the reader finds each one's TDCC link again - and a
    /// ctl= whose .ctl holds another type is composed plain and named for LabVIEW's Replace. The
    /// composed probe loaded executable in LabVIEW 2026, ran, and kept every link through LabVIEW's
    /// own save (docs/typedef-constants.md §3b).</summary>
    [Fact]
    public async Task The_composer_binds_a_typedef_instance_in_the_file()
    {
        var setup = AixmlComposer.Locate(out _);
        if (setup is null) return;
        var dir = Directory.CreateTempSubdirectory("ctlb").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "Types"));
            var ctlPath = Path.Combine(dir, "Types", "Config.ctl");
            File.Copy(Fixture(Path.Combine("Types", "Config.ctl")), ctlPath);
            var vi = Path.Combine(dir, "Use Config.vi");
            File.Copy(Fixture("Use Config.vi"), vi);
            var xml = Path.Combine(dir, "export.xml");
            var read = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"),
                [vi, xml], 120, default);
            Assert.True(read.ExitCode == 0, read.StdErr);
            var ctl = ctlPath.Replace("\\", "\\5C");
            // one more control whose ctl= names a typedef of ANOTHER type: composed plain
            var text = (await File.ReadAllTextAsync(xml)).Replace("</VI>",
                $"  <Control _name=\"Gain\" type=\"double\" value=\"0\" uid=\"4300\" uid_parent=\"root\" outputs=\"value:\" ctl=\"{ctl}\" />\r\n</VI>");
            await File.WriteAllTextAsync(xml, text);

            var composed = Path.Combine(dir, "Out", "Composed.vi");
            Directory.CreateDirectory(Path.GetDirectoryName(composed)!);
            var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
                [xml, composed], 300, default);
            Assert.True(run.ExitCode == 0, run.StdErr);
            var report = run.StdOut + run.StdErr;
            foreach (var name in new[] { "Config in", "Config out", "default config" })
                Assert.Contains($"|{name}|", report.Split('\n').Where(l => l.StartsWith("typedefBound ")).Aggregate("", (a, l) => a + l));
            Assert.Contains("typedefNotBound control|Gain|its type is not the terminal's", report);

            var back = Path.Combine(dir, "back.xml");
            read = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"),
                [composed, back], 120, default);
            Assert.True(read.ExitCode == 0, read.StdErr);
            var again = await File.ReadAllTextAsync(back);
            foreach (var name in new[] { "Config in", "Config out", "default config" })
                Assert.Matches($"_name=\"{name}\"[^>]*ctl=\"{System.Text.RegularExpressions.Regex.Escape(ctl)}\"", again);
            Assert.DoesNotMatch("_name=\"Gain\"[^>]*uid=\"4300\"[^>]*ctl=", again);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    /// <summary>A link whose target moved resolves as LabVIEW loads it: to the same-named `.ctl` beside
    /// the VI. Write Drink Type.vi links ..\..\TypeDefs\Drink Type.ctl, which is not there, and VI
    /// Server's Typedef:Path answered the Drink Type.ctl next to it (2026-12-05). The pane-typedef
    /// read of the placeholder and test tools comes from this export.</summary>
    [Fact]
    public async Task A_moved_typedef_link_resolves_beside_the_VI_as_LabVIEW_does()
    {
        var setup = AixmlComposer.Locate(out _);
        if (setup is null) return;
        var dir = Directory.CreateTempSubdirectory("ctlm").FullName;
        try
        {
            var housekeeping = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "housekeeping");
            var vi = Path.Combine(dir, "Write Drink Type.vi");
            File.Copy(Path.Combine(housekeeping, "Write Drink Type.vi"), vi);
            File.Copy(Path.Combine(housekeeping, "Drink Type.ctl"), Path.Combine(dir, "Drink Type.ctl"));
            var xml = Path.Combine(dir, "out.xml");
            var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"),
                [vi, xml], 120, default);
            Assert.True(run.ExitCode == 0, run.StdErr);
            var pane = TypedefTools.PaneTypedefsFromExport(await File.ReadAllTextAsync(xml));
            Assert.NotNull(pane);
            Assert.Equal(Path.Combine(dir, "Drink Type.ctl"), pane["Drink Type"]);
            Assert.Single(pane);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void PaneTypedefsFromExport_reads_top_level_ctl_attributes_only()
    {
        var pane = TypedefTools.PaneTypedefsFromExport("""
            <VI _name="A.vi" description="">
              <Control _name="Mode" ctl="C:\5CT\5CMode.ctl" type="uint16" value="0" outputs="value:"/>
              <Control _name="plain" type="int32" value="0" outputs="value:"/>
              <Indicator _name="Mode out" ctl="C:\5CT\5CMode.ctl" type="uint16" value="0" inputs="value:"/>
              <Structure _name="Case Structure"><Constant _name="k" ctl="C:\5CT\5CK.ctl" type="int32" value="0"/></Structure>
            </VI>
            """);
        Assert.NotNull(pane);
        Assert.Equal(2, pane.Count);
        Assert.Equal(@"C:\T\Mode.ctl", pane["Mode"]);
        Assert.Equal(@"C:\T\Mode.ctl", pane["Mode out"]);
        Assert.Null(TypedefTools.PaneTypedefsFromExport("not xml"));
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
