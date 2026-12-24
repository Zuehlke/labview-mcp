using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Ring constants and their value lists, a listbox's reference and a table's Edit Position.
/// Found by composing NI's shipping examples unedited, 2026-12-24. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerRingAndListboxTests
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
    [InlineData("int32", "[5,-7,900]", "-7")]
    [InlineData("uint16", "[0,1,2]", "1")]
    [InlineData("uint32", "[1,2,4294967295]", "4294967295")]
    public async Task A_ring_constant_keeps_its_items_and_values(string type, string values, string value)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var vi = await TwiceAsync(tree, $$"""
            <VI _name="Probe.vi" description="A ring constant.">
              <Constant type="{{type}}" uid="4201" uid_parent="root" items="Linear,Log\2C 10,c" style="Ring" values="{{values}}" value="{{value}}" outputs="value:4201.v"/>
              <Indicator _name="o" type="{{type}}" value="0" uid="4202" uid_parent="root" inputs="value:4201.v"/>
            </VI>
            """);
        var ring = vi.Element("Constant")!;
        Assert.Equal("Ring", ring.Attribute("style")?.Value);
        Assert.Equal("Linear,Log\\2C 10,c", ring.Attribute("items")?.Value);
        Assert.Equal(values, ring.Attribute("values")?.Value);
        Assert.Equal(value, ring.Attribute("value")?.Value);
    }

    [Fact]
    public async Task A_reference_to_a_listbox_is_a_listbox_reference()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var vi = await TwiceAsync(tree, """
            <VI _name="Probe.vi" description="A listbox reference.">
              <Control _name="lb" type="int32" value="0" uid="4201" uid_parent="root" outputs="value:"/>
              <Node _name="VI Server Reference" element="lb" uid="4203" uid_parent="root" outputs="lb:4203.lb"/>
              <Node _name="Property Node" uid="4205" uid_parent="root" fields="read+Item Names" type="{LV.ListBox}" inputs="reference:4203.lb,error in (no error):" outputs="reference out:,error out:,Item Names:4205.n"/>
              <Indicator _name="names" type="array{string}" value="[]" uid="4206" uid_parent="root" inputs="value:4205.n"/>
            </VI>
            <?lvmcp fpclass uid="4201" class="listbox" rsrc="21792" strings="[[0, 1], [], [null]]"?>
            """);
        Assert.Equal("{LV.ListBox}", vi.Descendants("Node")
            .Single(n => n.Attribute("_name")!.Value == "Property Node").Attribute("type")!.Value);
    }
}
