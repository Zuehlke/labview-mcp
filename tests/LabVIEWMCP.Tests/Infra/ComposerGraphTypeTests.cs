using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A graph or chart of a type without a part of its own stays a graph.
/// Found by composing NI's shipping examples unedited, 2026-12-24. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerGraphTypeTests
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

    [Theory]
    [InlineData("graph21717", "int32", "0")]
    [InlineData("graph21717", "cluster{double,double}", "[0,0]")]
    [InlineData("graph21717", "array{int32}", "[]")]
    [InlineData("graph21703", "array{int16}", "[]")]
    [InlineData("graph21716", "cluster{array{int32},array{double}}", "[[],[]]")]
    [InlineData("graph21720", "array.2{single}", "[]")]
    [InlineData("graph21719", "array.2{double}", "[]")]
    public async Task A_graph_of_a_type_without_a_part_stays_a_graph(string style, string type, string value)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var vi = await TwiceAsync(tree, $$"""
            <VI _name="Probe.vi" description="A graph.">
              <Indicator _name="g" type="{{type}}" style="{{style}}" value="{{value}}" uid="4201" uid_parent="root" inputs="value:"/>
            </VI>
            """);
        Assert.Equal(style, vi.Element("Indicator")!.Attribute("style")?.Value);
        Assert.Equal(type, vi.Element("Indicator")!.Attribute("type")!.Value);
    }
}
