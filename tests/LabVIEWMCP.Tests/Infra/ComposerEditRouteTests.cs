using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Constructs NI's shipping examples use and the composer refused (2026-12-24, experiments/semantic-oracle/corpus.py).
/// Each document is composed, read back and composed again. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerEditRouteTests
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
}
