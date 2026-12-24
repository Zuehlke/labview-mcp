using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Unwired terminals of two XNodes stay unwired.
/// Found by composing NI's shipping examples unedited, 2026-12-24. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerXNodeTerminalTests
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
    public async Task Unwired_terminals_of_two_XNodes_are_not_wired_together()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        static string Frame(int uid) => System.Security.SecurityElement.Escape(
            $"<Structure _name=\"Flat Sequence Frame\" uid=\"{uid}\" uid_parent=\"root\">" +
            $"<Tunnel _id=\"In1\" xterm=\"x\" uid=\"{uid + 1}\" uid_parent=\"{uid}\" outputs=\"value:{uid + 1}.v\"/>" +
            $"<Constant type=\"double\" value=\"1\" uid=\"{uid + 2}\" uid_parent=\"{uid}\" outputs=\"value:{uid + 2}.v\"/>" +
            $"<Tunnel _id=\"Out1\" xterm=\"y\" uid=\"{uid + 3}\" uid_parent=\"{uid}\" inputs=\"value:{uid + 2}.v\"/>" +
            "</Structure>");
        var vi = await TwiceAsync(tree, $"""
            <VI _name="Probe.vi" description="XNodes.">
              <Call uid="4210" uid_parent="root" target="A.xnode" inputs="x:" outputs="y:"/>
              <Call uid="4220" uid_parent="root" target="B.xnode" inputs="x:" outputs="y:"/>
            </VI>
            <?lvmcp xnodeinline uid="4210" frame="{Frame(4210)}"?>
            <?lvmcp xnodeinline uid="4220" frame="{Frame(4220)}"?>
            """);
        Assert.DoesNotContain(vi.Elements("Tunnel").Concat(vi.Elements("Structure").Elements("Tunnel")),
            t => t.Attribute("_id")!.Value.StartsWith("In") && t.Attribute("inputs")?.Value is { } i && i != "value:");
    }
}
