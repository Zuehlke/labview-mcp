using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A Call with `instance=` was composed as a call of the INSTANCE: read and composed again, a DQMH module lost the
/// selector of every Enqueue Message and Search and Replace Pattern. LabVIEW saves such a node as `polyIUse`, linked to
/// both VIs, with the instance's place in the polymorphic VI as preferredInstIndex (FF = automatic; 2026-12-25).
/// Uses Trim Whitespace.vi of an installed LabVIEW; SKIPS without it or the bundled interpreter.
/// </summary>
public sealed class ComposerPolymorphicSelectorTests
{
    private static bool Installed() =>
        new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
            .Select(f => Path.Combine(InstalledLabView.ProgramFiles(f), "National Instruments"))
            .Where(Directory.Exists).SelectMany(d => Directory.EnumerateDirectories(d, "LabVIEW 20*"))
            .Any(d => LlbPath.Exists(Path.Combine(d, "vi.lib", "Utility", "error.llb", "Trim Whitespace.vi")));

    [Fact]
    public async Task A_call_of_a_polymorphic_vi_stays_one_with_its_instance()
    {
        if (AixmlComposer.Locate(out _) is null || PyLabview.Locate() is not { } bundle || !Installed()) return;
        using var tree = new TempTree("lvmcp-composer-");
        await File.WriteAllTextAsync(tree.PathOf("probe.xml"), """
            <VI _name="Probe.vi" description="Polymorphic calls.">
              <Control _name="text" type="string" value="" uid="4200" uid_parent="root" outputs="value:4200.v"/>
              <Call uid="4210" uid_parent="root" target="Trim Whitespace.vi" adapt="true" instance="Trim Whitespace (string).vi" inputs="string:4200.v,location (both):" outputs="trimmed string:4210.t"/>
              <Call uid="4220" uid_parent="root" target="Trim Whitespace.vi" instance="Trim Whitespace (string).vi" inputs="string:4210.t,location (both):" outputs="trimmed string:4220.t"/>
              <Call uid="4230" uid_parent="root" target="Trim Whitespace (string).vi" inputs="string:4220.t,location (both):" outputs="trimmed string:4230.t"/>
              <Indicator _name="trimmed" type="string" value="" uid="4240" uid_parent="root" inputs="value:4230.t"/>
            </VI>
            """);
        var tools = new AixmlTools();
        var composed = await tools.ConvertAixmlToViAsync(tree.PathOf("probe.xml"), tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));

        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), tree.PathOf("back.xml"));
        var text = await File.ReadAllTextAsync(tree.PathOf("back.xml"));
        var calls = XElement.Parse(text[..(text.IndexOf("</VI>", StringComparison.Ordinal) + 5)]).Elements("Call")
            .Select(c => $"{(string?)c.Attribute("target")}|{(string?)c.Attribute("instance")}|{(string?)c.Attribute("adapt")}")
            .Order(StringComparer.Ordinal);
        // automatic, fixed, and a call of the instance itself, which stays one
        Assert.Equal(["Trim Whitespace (string).vi||", "Trim Whitespace.vi|Trim Whitespace (string).vi|",
                      "Trim Whitespace.vi|Trim Whitespace (string).vi|true"], calls);

        var extract = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy,
            ["-x", "-i", tree.PathOf("probe.vi"), "-m", tree.PathOf("probe-main.xml")], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);
        // both links in both blocks: the instance's own (VIVI, IUVI) and the polymorphic VI's (VIPV, PUPV)
        var main = XElement.Load(tree.PathOf("probe-main.xml"));
        string Linked(string tag, string part) => string.Join(",", main.Descendants(tag)
            .Select(l => l.Element("LinkSaveQualName")!.Elements("String").Last().Value + part + l.Descendants("Offset").Count()));
        Assert.Equal("Trim Whitespace (string).vi x3", Linked("IUVI", " x"));
        Assert.Equal("Trim Whitespace.vi x2", Linked("PUPV", " x"));
        Assert.Single(main.Descendants("VIPV"));
    }
}
