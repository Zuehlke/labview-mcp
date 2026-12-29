using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>Turn a cluster of numbers into a cluster of strings. Found on NI's shipping examples, 2026-12-24. SKIPS without the bundled interpreter.</summary>
public sealed class ComposerClusterToStringsTests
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
    public async Task A_cluster_of_numbers_becomes_a_cluster_of_strings()
    {
        // NI's Get Table Values.vi wires it on into Cluster To Array, which had no cluster to type its array from
        if (await ComposeAsync("""
            <Constant _name="pt" type="cluster{double.X,double.Y}" uid="4201" uid_parent="root" value="[1.5,20]" outputs="value:4201.v"/>
            <Node _name="Number To Fractional String" uid="4210" uid_parent="root" inputs="number:4201.v" outputs="F-format string:4210.o"/>
            <Node _name="Cluster To Array" uid="4211" uid_parent="root" inputs="cluster:4210.o" outputs="array:4211.o"/>
            <Indicator _name="s" type="array{string}" uid="4220" uid_parent="root" value="[]" inputs="value:4211.o"/>
            """) is not { } vi) return;
        Assert.Contains("inputs=\"value:4211.array\"", vi.Read);
    }
}
