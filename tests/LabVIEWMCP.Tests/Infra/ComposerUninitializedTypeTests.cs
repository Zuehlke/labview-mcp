using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// What a register or a Feedback Node with nothing on its initializer holds, classes included.
/// Found by composing NI's shipping examples unedited, 2026-12-24. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerUninitializedTypeTests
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

    /// <summary>A class file beside the VI, for a node or register to hold.</summary>
    private static Task ProbeClassAsync(TempTree tree) => File.WriteAllTextAsync(tree.PathOf("Probe Object.lvclass"), """
        <?xml version='1.0' encoding='UTF-8'?>
        <LVClass LVVersion="26008000">
        	<Property Name="NI.Lib.Version" Type="Str">1.0.0.0</Property>
        </LVClass>
        """);

    [Fact]
    public async Task An_uninitialized_register_of_objects_keeps_its_class()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        await ProbeClassAsync(tree);
        var back = await FirstExportAsync(tree, """
            <VI _name="Probe.vi" description="Object register probe.">
              <Constant _name="Points" type="int32" value="1" outputs="value:4203.v" uid="4203" uid_parent="root"/>
              <Structure _name="For Loop" uid="4210" uid_parent="root" count="" maxin="4203.v" maxout="">
                <ShiftReg uid="4211" uid_parent="4210">
                  <Left uid="4212" uid_parent="4211" inputs="value:" outputs="value:4212.v"/>
                  <Right uid="4213" uid_parent="4211" inputs="value:4212.v" outputs="value:4213.v"/>
                </ShiftReg>
              </Structure>
              <Indicator _name="object out" type="ref{UDClassInst}" value="" uid="4202" uid_parent="root" inputs="value:4213.v"/>
            </VI>
            <?lvmcp classes uid="4202" names="Probe Object.lvclass"?>
            <?lvmcp srtype uid="4211" type="ref{UDClassInst}" classes="Probe Object.lvclass"?>
            """);
        Assert.Contains("type=\"ref{UDClassInst}\" classes=\"Probe Object.lvclass\"", back);
    }

    [Fact]
    public async Task A_class_inside_a_strict_vi_reference_is_named_by_the_reader()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        await ProbeClassAsync(tree);
        const string type = "ref{LV.VI}{function{78,0,0,1200{void,void,ref{UDClassInst}.object}}}";
        var back = await FirstExportAsync(tree, $"""
            <VI _name="Probe.vi" description="Strict reference probe.">
              <Control _name="vi" type="{type}" value="" uid="4201" uid_parent="root" outputs="value:4201.v"/>
              <Indicator _name="vi out" type="{type}" value="" uid="4202" uid_parent="root" inputs="value:4201.v"/>
            </VI>
            <?lvmcp classes uid="4201" names="Probe Object.lvclass"?>
            <?lvmcp classes uid="4202" names="Probe Object.lvclass"?>
            """);
        Assert.Equal(2, back.Split("names=\"Probe Object.lvclass\"").Length - 1);
    }

    [Fact]
    public async Task A_functional_global_on_a_feedback_node_keeps_its_type()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var back = await FirstExportAsync(tree, """
            <VI _name="Probe.vi" description="Feedback probe.">
              <Node _name="Feedback Node" uid="4205" uid_parent="root" inputs="initializer:,next value:4206.v" outputs="previous value:4205.v"/>
              <Node _name="Increment" uid="4206" uid_parent="root" inputs="x:4205.v" outputs="x+1:4206.v"/>
              <Indicator _name="calls" type="int32" value="0" uid="4202" uid_parent="root" inputs="value:4206.v"/>
            </VI>
            <?lvmcp srtype uid="4205" type="int32"?>
            """);
        Assert.Matches("lvmcp srtype uid=\"[0-9]+\" type=\"int32\"", back);
    }

    [Fact]
    public async Task A_functional_global_of_objects_keeps_its_class()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        await ProbeClassAsync(tree);
        var back = await FirstExportAsync(tree, """
            <VI _name="Probe.vi" description="Object feedback probe.">
              <Control _name="new" type="ref{UDClassInst}" value="" uid="4201" uid_parent="root" outputs="value:4201.v"/>
              <Control _name="set" type="bool" value="false" uid="4202" uid_parent="root" outputs="value:4202.v"/>
              <Node _name="Feedback Node" uid="4205" uid_parent="root" inputs="initializer:,next value:4217.v" outputs="previous value:4205.v"/>
              <Structure _name="Case Structure" uid="4210" uid_parent="root" selectin="4202.v">
                <Tunnel _id="In1" uid="4211" uid_parent="4210" inputs="value:4205.v"/>
                <Tunnel _id="In2" uid="4212" uid_parent="4210" inputs="value:4201.v"/>
                <CaseFrame selector="True" selectout="" uid="4213" uid_parent="4210">
                  <Tunnel _id="In2" uid="4214" uid_parent="4213" outputs="value:4214.v"/>
                  <Tunnel _id="Out1" uid="4215" uid_parent="4213" inputs="value:4214.v"/>
                </CaseFrame>
                <CaseFrame selector="False" selectout="" uid="4216" uid_parent="4210">
                  <Tunnel _id="In1" uid="4218" uid_parent="4216" outputs="value:4218.v"/>
                  <Tunnel _id="Out1" uid="4219" uid_parent="4216" inputs="value:4218.v"/>
                </CaseFrame>
                <Tunnel _id="Out1" uid="4217" uid_parent="4210" outputs="value:4217.v"/>
              </Structure>
            </VI>
            <?lvmcp classes uid="4201" names="Probe Object.lvclass"?>
            <?lvmcp srtype uid="4205" type="ref{UDClassInst}" classes="Probe Object.lvclass"?>
            """);
        Assert.Contains("type=\"ref{UDClassInst}\" classes=\"Probe Object.lvclass\"", back);
    }

    [Fact]
    public async Task An_uninitialized_feedback_node_sits_in_a_case_frame()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var vi = await TwiceAsync(tree, """
            <VI _name="Probe.vi" description="Feedback in a frame.">
              <Control _name="go" type="bool" value="false" uid="4201" uid_parent="root" outputs="value:4201.v"/>
              <Structure _name="Case Structure" uid="4220" uid_parent="root" selectin="4201.v">
                <CaseFrame selector="True" uid="4221" uid_parent="4220" selectout="">
                  <Node _name="Feedback Node" uid="4222" uid_parent="4221" inputs="initializer:,next value:4223.v" outputs="previous value:4222.v"/>
                  <Node _name="Increment" uid="4223" uid_parent="4221" inputs="x:4222.v" outputs="x+1:4223.v"/>
                </CaseFrame>
                <CaseFrame selector="False" uid="4225" uid_parent="4220" selectout=""/>
              </Structure>
            </VI>
            <?lvmcp srtype uid="4222" type="int32"?>
            """);
        var node = vi.Descendants("Node").Single(n => n.Attribute("_name")!.Value == "Feedback Node");
        Assert.Equal("True", node.Parent!.Attribute("selector")!.Value);
    }
}
