using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A diagram beyond 32767 px ended in a raw OverflowError of the rebuild (2026-12-24).
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerDiagramSizeTests
{
    private static async Task<(int Code, string Message, string Back)> ComposeAsync(TempTree tree, string body)
    {
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, "<VI _name=\"Probe.vi\" description=\"Probe.\">" + body + "</VI>");
        var tools = new AixmlTools();
        var made = await tools.ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        var code = Res.Int(made, "errorCode");
        if (code != 0) return (code, made.ToString() ?? "", "");
        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), tree.PathOf("back.xml"));
        return (0, "", await File.ReadAllTextAsync(tree.PathOf("back.xml")));
    }

    [Fact]
    public async Task A_diagram_beyond_16_bits_is_refused_with_its_size()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        // four sequence frames of 100 nodes in a row: each frame is as wide as its chain
        var body = new System.Text.StringBuilder("<Constant _name=\"X\" type=\"double\" value=\"0\" outputs=\"value:4200.v\" uid=\"4200\" uid_parent=\"root\"/><Structure _name=\"Flat Sequence Frame\" uid=\"4201\" uid_parent=\"root\">");
        var uid = 4202;
        var net = "4200.v";
        for (var f = 0; f < 4; f++)
        {
            var frame = uid++;
            var tunnel = uid++;
            body.Append($"<Diagram label=\"f{f}\" uid=\"{frame}\" uid_parent=\"4201\"><Tunnel _id=\"In1\" inputs=\"value:{net}\" outputs=\"value:{tunnel}.v\" uid=\"{tunnel}\" uid_parent=\"{frame}\"/>");
            net = $"{tunnel}.v";
            for (var i = 0; i < 100; i++, uid++)
            {
                body.Append($"<Node _name=\"Increment\" inputs=\"x:{net}\" outputs=\"x+1:{uid}.v\" uid=\"{uid}\" uid_parent=\"{frame}\"/>");
                net = $"{uid}.v";
            }
            body.Append($"<Tunnel _id=\"Out1\" inputs=\"value:{net}\" outputs=\"value:{uid}.v\" uid=\"{uid}\" uid_parent=\"{frame}\"/></Diagram>");
            net = $"{uid++}.v";
        }
        body.Append($"</Structure><Indicator _name=\"Y\" type=\"double\" value=\"0\" inputs=\"value:{net}\" uid=\"{uid}\" uid_parent=\"root\"/>");
        var (code, message, _) = await ComposeAsync(tree, body.ToString());
        Assert.NotEqual(0, code);
        Assert.Contains("px wide", message);
        Assert.Contains("32767", message);
    }
}
