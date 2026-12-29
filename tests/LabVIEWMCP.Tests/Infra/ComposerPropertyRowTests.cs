using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A property named twice in one node, a VI property missing from the table and a method with two names.
/// Found by composing NI's shipping examples unedited, 2026-12-24. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerPropertyRowTests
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
    public async Task Retain_wire_values_of_a_vi_is_a_known_property()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var vi = await TwiceAsync(tree, """
            <VI _name="Probe.vi" description="Retain wire values.">
              <Constant _name="on" type="bool" value="true" uid="4201" uid_parent="root" outputs="value:4201.v"/>
              <Node _name="Property Node" uid="4210" uid_parent="root" type="{LV.VI}" fields="write+Execution\3ARetain Wire Values" inputs="reference:,error in (no error):,Execution\3ARetain Wire Values:4201.v" outputs="reference out:,error out:"/>
            </VI>
            """);
        Assert.Contains("Retain Wire Values", vi.Descendants("Node").Single().Attribute("fields")!.Value);
    }

    [Fact]
    public async Task A_property_written_twice_in_one_node_keeps_both_wires()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var vi = await TwiceAsync(tree, """
            <VI _name="Probe.vi" description="One property twice.">
              <Indicator _name="Graph" type="array.2{double}" style="graph21703" value="[]" uid="4201" uid_parent="root" inputs=""/>
              <Control _name="i" type="int32" value="0" uid="4202" uid_parent="root" outputs="value:4202.v"/>
              <Control _name="j" type="int32" value="1" uid="4203" uid_parent="root" outputs="value:4203.v"/>
              <Node _name="VI Server Reference" element="Graph" uid="4204" uid_parent="root" outputs="Graph:4204.v"/>
              <Node _name="Property Node" uid="4210" uid_parent="root" type="{LV.WaveformGraph}" fields="write+Active Plot,read+Plot.Plot Name,write+Active Plot,read+Plot.Plot Name" inputs="reference:4204.v,Active Plot:4202.v,Active Plot:4203.v" outputs="Plot.Plot Name:4210.a,Plot.Plot Name:4210.b"/>
              <Indicator _name="a" type="string" value="" uid="4211" uid_parent="root" inputs="value:4210.a"/>
              <Indicator _name="b" type="string" value="" uid="4212" uid_parent="root" inputs="value:4210.b"/>
            </VI>
            """);
        string Net(string tag, string name, string side) => vi.Elements(tag).Single(c => c.Attribute("_name")!.Value == name)
            .Attribute(side)!.Value["value:".Length..];
        var node = vi.Descendants("Node").Single(n => n.Attribute("_name")!.Value == "Property Node");
        Assert.Equal([Net("Control", "i", "outputs"), Net("Control", "j", "outputs")], Nets(node, "inputs", "Active Plot"));
        Assert.Equal([Net("Indicator", "a", "inputs"), Net("Indicator", "b", "inputs")], Nets(node, "outputs", "Plot.Plot Name"));
    }

    [Theory]
    [InlineData("string", "LV.String", "")]
    [InlineData("double", "LV.Digital", "0")]
    [InlineData("path", "LV.Path", "")]
    public async Task Reinit_to_default_reaches_a_plain_control(string type, string cls, string value)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var vi = await TwiceAsync(tree, $$$"""
            <VI _name="Probe.vi" description="Reinit To Default.">
              <Control _name="c" type="{{{type}}}" value="{{{value}}}" uid="4201" uid_parent="root" outputs="value:"/>
              <Node _name="Invoke Node" uid="4202" uid_parent="root" type="{{{{cls}}}}" link="c" target="Reinit To Default" inputs="error in (no error):" outputs="error out:"/>
            </VI>
            """);
        Assert.StartsWith("Reinit To D", vi.Descendants("Node").Single().Attribute("target")!.Value);
    }
}
