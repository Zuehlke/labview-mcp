using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>Compose a parent class's method on the subclass. Found on NI's shipping examples, 2026-12-24. SKIPS without the bundled interpreter.</summary>
public sealed class ComposerParentClassMethodTests
{
    private static async Task<(XDocument Heap, XDocument Main, string Read)?> ComposeAsync(string elements, string trailer = "")
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return null;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $"<VI _name=\"Probe.vi\" description=\"Probe.\">\n{elements}\n</VI>\n{trailer}");
        var (vi, back, bundle) = (tree.PathOf("Probe.vi"), tree.PathOf("back.xml"), tree.PathOf("bundle"));
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            [xml, vi, "--keep", bundle], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"), [vi, back], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        return (XDocument.Load(Path.Combine(bundle, "Probe_BDHb.xml")), XDocument.Load(Path.Combine(bundle, "Probe.xml")),
            await File.ReadAllTextAsync(back));
    }

    [Fact]
    public async Task A_method_of_a_parent_class_is_composed_on_the_subclass()
    {
        // NI's Create Data Image.vi: Get Image was cut from every graph but the XY graph. Run: a 24 bit image, no error
        if (await ComposeAsync("""
            <Constant _name="depth" type="int32" uid="4201" uid_parent="root" value="24" outputs="value:4201.v"/>
            <Indicator _name="XY" type="cluster{array{int32},array{double}}" style="graph21716" uid="4202" uid_parent="root" value="[[],[]]" inputs="value:"/>
            <Node _name="Invoke Node" uid="4210" uid_parent="root" target="Get Image" type="{LV.XYGraph}" link="XY" inputs="image depth:4201.v" outputs="image data:4210.d,error out:"/>
            """) is not { } vi) return;
        var node = vi.Heap.Descendants().Single(e => e.Attribute("class")?.Value == "invokeNode");
        Assert.Equal("\"XYGraph\"", node.Element("nodeName")!.Value);
        Assert.Equal("104012812", node.Element("methCode")!.Value);
        Assert.Contains("target=\"Get Image\" type=\"{LV.XYGraph}\"", vi.Read);
    }
}
