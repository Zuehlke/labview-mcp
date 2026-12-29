using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>Compose the constant e. Found on NI's shipping examples, 2026-12-24. SKIPS without the bundled interpreter.</summary>
public sealed class ComposerConstantETests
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
    public async Task The_constant_e_is_composed()
    {
        if (await ComposeAsync("""
            <FixedConst _name="E" uid="4201" uid_parent="root" outputs="value:4201.v"/>
            <Indicator _name="x" type="double" uid="4220" uid_parent="root" value="0" inputs="value:4201.v"/>
            """) is not { } vi) return;
        Assert.Contains("FixedConst _name=\"E\"", vi.Read);
        Assert.Contains("4005BF0A8B145769", vi.Heap.ToString());
    }
}
