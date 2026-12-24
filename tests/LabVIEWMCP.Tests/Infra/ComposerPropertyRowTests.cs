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
}
