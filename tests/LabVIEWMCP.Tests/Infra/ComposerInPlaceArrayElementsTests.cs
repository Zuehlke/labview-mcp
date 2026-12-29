using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Several elements of one array in one Array Index / Replace Elements pair.
/// Found by composing NI's shipping examples unedited, 2026-12-24. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerInPlaceArrayElementsTests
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

    /// <summary>The nets of one repeated terminal, in order.</summary>
    private static string[] Nets(XElement node, string side, string terminal) => node.Attribute(side)!.Value.Split(',')
        .Where(p => p.StartsWith(terminal + ":", StringComparison.Ordinal)).Select(p => p[(terminal.Length + 1)..]).ToArray();

    [Fact]
    public async Task Two_elements_of_an_array_are_swapped_in_place()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var vi = await TwiceAsync(tree, """
            <VI _name="Probe.vi" description="Swap in place.">
              <Control _name="a" type="array{int32}" value="[]" uid="4201" uid_parent="root" outputs="value:4201.v"/>
              <Control _name="i" type="int32" value="0" uid="4202" uid_parent="root" outputs="value:4202.v"/>
              <Control _name="j" type="int32" value="2" uid="4203" uid_parent="root" outputs="value:4203.v"/>
              <Structure _name="In Place Element Structure" uid="4210" uid_parent="root">
                <Node _name="Array Index / Replace Elements" uid="4211" uid_parent="4210" inputs="array:4201.v,index:4202.v,index:4203.v" outputs="element:4211.a,element:4211.b"/>
                <Node _name="Array Index / Replace Elements" _id="4211" uid="4213" uid_parent="4210" inputs="element:4211.b,element:4211.a" outputs="array:4213.v,index:,index:"/>
              </Structure>
              <Indicator _name="out" type="array{int32}" value="[]" uid="4204" uid_parent="root" inputs="value:4213.v"/>
            </VI>
            """);
        string Net(string control) => vi.Elements("Control").Single(c => c.Attribute("_name")!.Value == control)
            .Attribute("outputs")!.Value["value:".Length..];
        var halves = vi.Descendants("Node").ToArray();
        var left = halves.Single(n => n.Attribute("_id") is null);
        var right = halves.Single(n => n.Attribute("_id") is not null);
        Assert.Equal([Net("i"), Net("j")], Nets(left, "inputs", "index"));
        Assert.Equal(Nets(left, "outputs", "element").Reverse(), Nets(right, "inputs", "element"));
    }
}
