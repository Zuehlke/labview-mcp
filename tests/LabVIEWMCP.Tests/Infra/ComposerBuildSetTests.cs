using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// `Build Set` had no part, and the reader did not read the node (2026-12-24).
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerBuildSetTests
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
    public async Task Three_elements_compose_and_read_back()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var (code, message, back) = await ComposeAsync(tree, """
            <Constant _name="N4201" type="int32" value="1" outputs="value:4201.v" uid="4201" uid_parent="root"/>
            <Constant _name="N4202" type="int32" value="1" outputs="value:4202.v" uid="4202" uid_parent="root"/>
            <Constant _name="N4203" type="int32" value="1" outputs="value:4203.v" uid="4203" uid_parent="root"/>
            <Node _name="Build Set" inputs="element:4201.v,element:4202.v,element:4203.v" outputs="set:4204.v" uid="4204" uid_parent="root"/>
            <Node _name="Collection Size" inputs="collection:4204.v" outputs="size:4205.v" uid="4205" uid_parent="root"/>
            <Indicator _name="Size" type="int32" value="0" inputs="value:4205.v" uid="4206" uid_parent="root"/>
            """);
        Assert.True(code == 0, message);
        Assert.Contains("_name=\"Build Set\"", back);
    }
}
