using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A sub-array - a piece of an In Place array split - is an array to every consumer: a nested In Place
/// index pair and a concatenating tunnel refused it, and an indexing tunnel built an array of arrays.
/// Found with experiments/semantic-oracle (2026-12-24). SKIPS without the bundled interpreter, as
/// the other composer tests do.
/// </summary>
public sealed class ComposerSubArrayInStructuresTests
{
    private const string IndexPair = """
        <VI _name="Probe.vi" description="x">
        <Constant _name="Values" type="array{int32}" value="[5,6,7]" outputs="value:4201.v" uid="4201" uid_parent="root"/>
        <Constant _name="Index" type="int32" value="1" outputs="value:4202.v" uid="4202" uid_parent="root"/>
        <Structure _name="In Place Element Structure" uid="4250" uid_parent="root">
        <Node _name="Array Split / Replace Subarrays" inputs="array:4201.v,split length:4202.v" outputs="element:4251.v,element:4252.v" uid="4251" uid_parent="4250"/>
        <Tunnel _id="In1" inputs="value:4202.v" outputs="value:4254.v" uid="4254" uid_parent="4250"/>
        <Node _id="4251" _name="Array Split / Replace Subarrays" inputs="element:4251.v,element:4311.v" outputs="array:4253.v" uid="4253" uid_parent="4250"/>
        <Structure _name="In Place Element Structure" uid="4300" uid_parent="4250">
        <Tunnel _id="In1" inputs="value:4254.v" outputs="value:4303.v" uid="4303" uid_parent="4300"/>
        <Node _name="Array Index / Replace Elements" inputs="array:4252.v,index:4254.v" outputs="element:4310.v" uid="4310" uid_parent="4300"/>
        <Node _id="4310" _name="Array Index / Replace Elements" inputs="element:4303.v" outputs="array:4311.v" uid="4311" uid_parent="4300"/>
        </Structure>
        </Structure>
        <Indicator _name="Result" type="array{int32}" value="[]" inputs="value:4253.v" uid="4400" uid_parent="root"/>
        </VI>
        """;

    private const string Tunnels = """
        <VI _name="Probe.vi" description="x">
        <Constant _name="Values" type="array{int32}" value="[5,6,7]" outputs="value:4201.v" uid="4201" uid_parent="root"/>
        <Constant _name="Index" type="int32" value="1" outputs="value:4202.v" uid="4202" uid_parent="root"/>
        <Structure _name="In Place Element Structure" uid="4250" uid_parent="root">
        <Node _name="Array Split / Replace Subarrays" inputs="array:4201.v,split length:4202.v" outputs="element:4251.v,element:4252.v" uid="4251" uid_parent="4250"/>
        <Tunnel _id="In1" inputs="value:4202.v" outputs="value:4254.v" uid="4254" uid_parent="4250"/>
        <Node _id="4251" _name="Array Split / Replace Subarrays" inputs="element:4251.v,element:4252.v" outputs="array:4253.v" uid="4253" uid_parent="4250"/>
        <Structure _name="For Loop" count="" maxin="4254.v" maxout="" uid="4300" uid_parent="4250">
        <Tunnel _id="In1" inputs="value:4252.v" outputs="value:4301.v" uid="4301" uid_parent="4300"/>
        <Tunnel _id="Out1" mode="index" inputs="value:4301.v" outputs="value:4312.v" uid="4312" uid_parent="4300"/>
        <Tunnel _id="Out2" mode="concat" inputs="value:4301.v" outputs="value:4313.v" uid="4313" uid_parent="4300"/>
        </Structure>
        <Node _name="Index Array" dimensions="2" inputs="array:4312.v,index (row):4254.v,index (col):4254.v" outputs="element:4321.v" uid="4321" uid_parent="4250"/>
        <Tunnel _id="Out1" inputs="value:4321.v" outputs="value:4322.v" uid="4322" uid_parent="4250"/>
        <Tunnel _id="Out2" inputs="value:4313.v" outputs="value:4323.v" uid="4323" uid_parent="4250"/>
        </Structure>
        <Indicator _name="Element" type="int32" value="0" inputs="value:4322.v" uid="4401" uid_parent="root"/>
        <Indicator _name="Result" type="array{int32}" value="[]" inputs="value:4323.v" uid="4400" uid_parent="root"/>
        </VI>
        """;

    [Fact]
    public Task An_in_place_index_pair_takes_a_piece() => CheckAsync(IndexPair);

    [Fact]
    public Task Loop_tunnels_collect_and_concatenate_a_piece() => CheckAsync(Tunnels);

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
