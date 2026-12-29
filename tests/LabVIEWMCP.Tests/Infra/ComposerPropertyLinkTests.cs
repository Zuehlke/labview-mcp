using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A property node bound to an element inside a cluster keeps its link.
/// Found by composing NI's shipping examples unedited, 2026-12-24. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerPropertyLinkTests
{
    private static async Task<XElement> TwiceAsync(TempTree tree, string aixml)
    {
        var tools = new AixmlTools();
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, aixml);
        foreach (var (from, name) in new[] { (xml, "probe"), (tree.PathOf("probe.back.xml"), "again") })
        {
            var composed = await tools.ConvertAixmlToViAsync(from, tree.PathOf(name + ".vi"), checkExecutable: false);
            Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
            await tools.ConvertViToAixmlAsync(tree.PathOf(name + ".vi"), tree.PathOf(name + ".back.xml"));
        }
        return XDocument.Load(tree.PathOf("again.back.xml")).Root!;
    }

    [Fact]
    public async Task A_property_node_bound_to_a_cluster_element_keeps_its_link()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var vi = await TwiceAsync(tree, $"""
            <VI _name="Probe.vi" description="Element.">
              <Control _name="Pen" type="{"cluster{double.Width,double.Style}"}" value="[1,2]" uid="4201" uid_parent="root" outputs="value:"/>
              <Constant type="bool" value="true" uid="4202" uid_parent="root" outputs="value:4202.v"/>
              <Node _name="Property Node" uid="4203" uid_parent="root" fields="write+Visible" link="Pen.Style" type="{"{LV.Digital}"}" inputs="Visible:4202.v"/>
            </VI>
            """);
        var node = Assert.Single(vi.Elements("Node"));
        Assert.Equal("Pen.Style", node.Attribute("link")?.Value);
    }
}
