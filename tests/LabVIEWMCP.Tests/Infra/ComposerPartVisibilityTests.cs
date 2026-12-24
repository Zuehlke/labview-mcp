using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>A control is not hidden because its part was cut from a hidden one. Found on NI's shipping examples, 2026-12-24. SKIPS without the bundled interpreter.</summary>
public sealed class ComposerPartVisibilityTests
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
    public async Task A_graph_of_dynamic_data_is_visible()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var vi = await TwiceAsync(tree, """
            <VI _name="Probe.vi" description="Graph.">
              <Indicator _name="shown" type="dynamicdata" style="graph21703" value="" uid="4201" uid_parent="root" inputs="value:"/>
              <Indicator _name="gone" type="dynamicdata" style="graph21703" visible="false" value="" uid="4202" uid_parent="root" inputs="value:"/>
            </VI>
            """);
        Assert.Equal([("shown", null), ("gone", "false")], vi.Descendants("Indicator")
            .Select(i => (i.Attribute("_name")!.Value, i.Attribute("visible")?.Value)).OrderByDescending(i => i.Item1));
    }
}
