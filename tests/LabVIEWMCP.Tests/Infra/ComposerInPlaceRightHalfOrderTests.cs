using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The RIGHT half of an In Place pair fed from a constant was composed before its left half, whose
/// input came from a node, and the document was refused as `no left Variant To / From Element`.
/// Found with experiments/semantic-oracle (2026-12-24). SKIPS without the bundled interpreter, as
/// the other composer tests do.
/// </summary>
public sealed class ComposerInPlaceRightHalfOrderTests
{
    private const string Pair = """
        <VI _name="Probe.vi" description="x">
        <Structure _name="In Place Element Structure" uid="4300" uid_parent="root">
        <Node _name="Variant To / From Element" inputs="Variant:4210.v,type:4201.v" outputs="data:4310.v,error out:" uid="4310" uid_parent="4300"/>
        <Constant _name="New" type="double" value="2.5" outputs="value:4311.v" uid="4311" uid_parent="4300"/>
        <Node _id="4310" _name="Variant To / From Element" inputs="data:4311.v" outputs="Variant:4312.v,error out:" uid="4312" uid_parent="4300"/>
        </Structure>
        <Constant _name="Type" type="double" value="0" outputs="value:4201.v" uid="4201" uid_parent="root"/>
        <Node _name="To Variant" inputs="anything:4201.v" outputs="Variant:4210.v" uid="4210" uid_parent="root"/>
        <Indicator _name="Result" type="variant" value="" inputs="value:4312.v" uid="4400" uid_parent="root"/>
        </VI>
        """;

    [Fact]
    public Task The_right_half_waits_for_its_left_half() => CheckAsync(Pair);

    private static async Task CheckAsync(string document)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, document);
        var composed = await new AixmlTools().ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
    }
}
