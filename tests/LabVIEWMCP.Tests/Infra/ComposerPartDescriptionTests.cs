using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>A control does not get the Context Help text of its part's donor. Found on NI's shipping examples, 2026-12-24. SKIPS without the bundled interpreter.</summary>
public sealed class ComposerPartDescriptionTests
{
    [Fact]
    public async Task A_control_without_a_description_does_not_get_its_parts_donors()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, """
            <VI _name="Probe.vi" description="Knobs.">
              <Control _name="bare" type="double" value="0" uid="4201" uid_parent="root" outputs="value:"/>
              <Control _name="told" type="double" value="0" description="Mine" uid="4202" uid_parent="root" outputs="value:"/>
            </VI>
            <?lvmcp fpclass uid="4201" class="stdKnob" rsrc="21732"?>
            <?lvmcp fpclass uid="4202" class="stdKnob" rsrc="21732"?>
            """);
        var bundle = tree.PathOf("bundle");
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            [xml, tree.PathOf("Probe.vi"), "--keep", bundle], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        var back = tree.PathOf("back.xml");
        run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"),
            [Path.Combine(bundle, "Probe.xml"), back], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        Assert.Contains("stdKnob", File.ReadAllText(Path.Combine(bundle, "Probe_FPHb.xml")));
        Assert.Equal([null, "Mine"], XDocument.Load(back).Descendants("Control").Select(c => c.Attribute("description")?.Value));
    }
}
