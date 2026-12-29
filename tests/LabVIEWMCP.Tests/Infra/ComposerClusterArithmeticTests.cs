using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>Type arithmetic on clusters field by field. Found on NI's shipping examples, 2026-12-24. SKIPS without the bundled interpreter.</summary>
public sealed class ComposerClusterArithmeticTests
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
    public async Task Arithmetic_on_clusters_answers_the_cluster()
    {
        // NI's PDE Flexible Element_Grid Points.vi multiplies an array of points by a number: the result was typed a double
        if (await ComposeAsync("""
            <Constant _name="pts" type="array{cluster{double.X,double.Y}}" uid="4201" uid_parent="root" value="[[1,2]]" outputs="value:4201.v"/>
            <Constant _name="two" type="double" uid="4202" uid_parent="root" value="2" outputs="value:4202.v"/>
            <Node _name="Multiply" uid="4210" uid_parent="root" inputs="x:4201.v,y:4202.v" outputs="x*y:4210.o"/>
            <Node _name="Build Array" uid="4212" uid_parent="root" concat="true" inputs="array:4210.o,array:4201.v" outputs="appended array:4212.o"/>
            <Indicator _name="all" type="array{cluster{double.X,double.Y}}" uid="4220" uid_parent="root" value="[]" inputs="value:4212.o"/>
            """) is not { } vi) return;
        Assert.Contains("array:4210.x*y,array:4201.value", vi.Read);
    }
}
