using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A class constant's shown label, a picture constant's bytes and an Expression Node on an array.
/// Found by composing NI's shipping examples unedited, 2026-12-24. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerConstantDetailTests
{
    private static async Task<string> ComposeAsync(TempTree tree, string xml, string vi)
    {
        var composed = await new AixmlTools().ConvertAixmlToViAsync(xml, vi, checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
        var back = Path.ChangeExtension(vi, ".back.xml");
        await new AixmlTools().ConvertViToAixmlAsync(vi, back);
        return back;
    }

    /// <summary>compose, read, and compose what was read: the edit route with nothing edited</summary>
    private static async Task<string> FirstExportAsync(TempTree tree, string aixml)
    {
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, aixml);
        var first = await ComposeAsync(tree, xml, tree.PathOf("probe.vi"));
        await ComposeAsync(tree, first, tree.PathOf("again.vi"));
        return await File.ReadAllTextAsync(first);
    }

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
    public async Task A_class_constant_with_a_shown_label_keeps_it_shown()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        await File.WriteAllTextAsync(tree.PathOf("Probe Object.lvclass"), """
            <?xml version='1.0' encoding='UTF-8'?>
            <LVClass LVVersion="26008000">
            	<Property Name="NI.Lib.Version" Type="Str">1.0.0.0</Property>
            </LVClass>
            """);
        var back = await FirstExportAsync(tree, """
            <VI _name="Probe.vi" description="Class constant probe.">
              <Constant _name="shown" type="ref{UDClassInst}" class="Probe Object.lvclass" value="" labelVisible="true" uid="4201" uid_parent="root" outputs="value:4201.v"/>
              <Constant _name="hidden" type="ref{UDClassInst}" class="Probe Object.lvclass" value="" uid="4202" uid_parent="root" outputs="value:4202.v"/>
            </VI>
            """);
        var constants = XDocument.Parse(back[..(back.IndexOf("</VI>", StringComparison.Ordinal) + 5)]).Descendants("Constant")
            .ToDictionary(c => c.Attribute("_name")!.Value, c => c.Attribute("labelVisible")?.Value);
        Assert.Equal("true", constants["shown"]);
        Assert.Null(constants["hidden"]);
    }

    [Fact]
    public async Task An_expression_node_computes_on_an_array()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var vi = await TwiceAsync(tree, """
            <VI _name="Probe.vi" description="Expression on an array.">
              <Control _name="xs" type="array{double}" value="[]" uid="4201" uid_parent="root" outputs="value:4201.v"/>
              <Node _name="Expression Node" uid="4202" uid_parent="root" text="3*A" inputs="input:4201.v" outputs="output:4202.v"/>
              <Indicator _name="ys" type="array{double}" value="[]" uid="4203" uid_parent="root" inputs="value:4202.v"/>
            </VI>
            """);
        Assert.Equal("3*A", vi.Descendants("Node").Single().Attribute("text")!.Value);
        Assert.Equal("array{double}", vi.Element("Indicator")!.Attribute("type")!.Value);
    }

    [Fact]
    public async Task A_picture_constant_keeps_its_bytes()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var vi = await TwiceAsync(tree, """
            <VI _name="Probe.vi" description="Picture constant.">
              <Constant _name="p" type="picture" value="\00(\00\01AB" uid="4201" uid_parent="root" outputs="value:4201.v"/>
              <Indicator _name="out" type="picture" value="" uid="4202" uid_parent="root" inputs="value:4201.v"/>
            </VI>
            """);
        Assert.Equal(@"\00(\00\01AB", vi.Element("Constant")!.Attribute("value")!.Value);
    }
}
