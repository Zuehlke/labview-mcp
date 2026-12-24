using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A Bundle without a cluster, fed by a subVI output that is a typedef: the type inside the typedef kept the
/// terminal's name, and the composer took it for the field's (2026-12-24, experiments/semantic-oracle, seed
/// 193010). SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerBundleTypedefTests
{
    [Fact]
    public async Task A_typedef_from_a_subVI_goes_into_a_Bundle_unnamed()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var ctl = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "typedef-file", "Gain.ctl").Replace("\\", "\\5C");
        using var tree = new TempTree("lvmcp-composer-");
        var tools = new AixmlTools();
        foreach (var (name, body) in new[]
        {
            ("Callee", $"""
                <Constant _name="k" type="double" value="2.5" outputs="value:4201.v" uid="4201" uid_parent="root"/>
                <Indicator _name="n" type="double" ctl="{ctl}" value="0" inputs="value:4201.v" conIdx="0" connection="recommended" uid="4202" uid_parent="root"/>
                """),
            ("Caller", """
                <Call target="Callee.vi" inputs="" outputs="n:4201.v" uid="4201" uid_parent="root"/>
                <Constant _name="k" type="int32" value="3" outputs="value:4202.v" uid="4202" uid_parent="root"/>
                <Node _name="Bundle" inputs="element:4201.v,element:4202.v,cluster:" outputs="output cluster:4203.v" uid="4203" uid_parent="root"/>
                <Indicator _name="c" type="cluster{double.a,int32.b}" value="[0,0]" inputs="value:4203.v" uid="4204" uid_parent="root"/>
                """),
        })
        {
            var xml = tree.PathOf(name + ".xml");
            await File.WriteAllTextAsync(xml, $"<VI _name=\"{name}.vi\" description=\"{name}.\">{body}</VI>");
            var composed = await tools.ConvertAixmlToViAsync(xml, tree.PathOf(name + ".vi"), checkExecutable: false);
            Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
        }
        await tools.ConvertViToAixmlAsync(tree.PathOf("Caller.vi"), tree.PathOf("back.xml"));
        Assert.Contains("inputs=\"element:", await File.ReadAllTextAsync(tree.PathOf("back.xml")));
    }
}
