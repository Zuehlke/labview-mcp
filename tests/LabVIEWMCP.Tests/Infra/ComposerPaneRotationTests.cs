using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A connector pane that is turned or mirrored stays so.
/// Found by composing NI's shipping examples unedited, 2026-12-24. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerPaneRotationTests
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
    public async Task A_turned_connector_pane_stays_turned()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        await TwiceAsync(tree, """
            <VI _name="Probe.vi" description="Turned pane.">
              <Control _name="a" type="double" value="0" uid="4201" uid_parent="root" conIdx="0" connection="required" outputs="value:4201.v"/>
              <Indicator _name="b" type="double" value="0" uid="4202" uid_parent="root" conIdx="1" connection="recommended" inputs="value:4201.v"/>
            </VI>
            <?lvmcp pane="4802"?>
            <?lvmcp paneturn="2"?>
            """);
        Assert.Contains("<?lvmcp paneturn=\"2\"?>", File.ReadAllText(tree.PathOf("again.back.xml")));
    }
}
