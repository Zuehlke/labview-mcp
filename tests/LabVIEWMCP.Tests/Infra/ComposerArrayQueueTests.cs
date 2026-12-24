using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The elements of a queue of ARRAYS leave `Flush Queue` in one-field clusters, as LabVIEW has no array
/// of arrays; they were typed as an array of arrays (2026-12-24).
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerArrayQueueTests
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
    public async Task Flushed_arrays_come_out_in_clusters()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var (code, message, back) = await ComposeAsync(tree, """
            <Constant _name="Item" type="array{int32}" value="[1,2]" outputs="value:4201.v" uid="4201" uid_parent="root"/>
            <Node _name="Obtain Queue" inputs="element data type:4201.v" outputs="queue out:4202.q" uid="4202" uid_parent="root"/>
            <Node _name="Flush Queue" inputs="queue:4202.q" outputs="remaining elements:4203.v" uid="4203" uid_parent="root"/>
            <Constant _name="Zero" type="int32" value="0" outputs="value:4204.v" uid="4204" uid_parent="root"/>
            <Node _name="Index Array" inputs="array:4203.v,index:4204.v" outputs="element:4205.v" uid="4205" uid_parent="root"/>
            <Node _name="Unbundle" inputs="cluster:4205.v" outputs="element:4206.v" uid="4206" uid_parent="root"/>
            <Indicator _name="First" type="array{int32}" value="[]" inputs="value:4206.v" uid="4207" uid_parent="root"/>
            """);
        Assert.True(code == 0, message);
    }
}
