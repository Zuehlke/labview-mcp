using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>An error case whose Default is its first frame. Found on NI's shipping examples, 2026-12-24. SKIPS without the bundled interpreter.</summary>
public sealed class ComposerErrorCaseDefaultTests
{
    [Fact]
    public async Task An_error_case_whose_default_is_its_first_frame_keeps_it()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $"""
            <VI _name="Probe.vi" description="Default first.">
              <Constant type="{"cluster{bool.status,int32.code,string.source}"}" value="[true,7,]" uid="4201" uid_parent="root" outputs="value:4201.v"/>
              <Structure _name="Case Structure" uid="4210" uid_parent="root" selectin="4201.v">
                <CaseFrame selector="Default" uid="4220" uid_parent="4210" selectout=""/>
                <CaseFrame selector="Error 62\2C 64" uid="4221" uid_parent="4210" selectout=""/>
              </Structure>
            </VI>
            """);
        var bundle = tree.PathOf("bundle");
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            [xml, tree.PathOf("Probe.vi"), "--keep", bundle], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        // LabVIEW never writes SelectDefaultCase 00: absent means frame 0
        var heap = Path.Combine(bundle, "Probe_BDHb.xml");
        var text = File.ReadAllText(heap);
        Assert.Contains("<SelectDefaultCase>00</SelectDefaultCase>", text);
        File.WriteAllText(heap, text.Replace("<SelectDefaultCase>00</SelectDefaultCase>", ""));
        var back = tree.PathOf("back.xml");
        run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"),
            [Path.Combine(bundle, "Probe.xml"), back], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        Assert.Equal(["Default", @"Error 62\2C 64"], XDocument.Load(back).Descendants("CaseFrame").Select(f => f.Attribute("selector")!.Value));
    }
}
