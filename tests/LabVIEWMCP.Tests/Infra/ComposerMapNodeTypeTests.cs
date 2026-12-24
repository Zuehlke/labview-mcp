using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// `value` of Look In Map and Remove From Map kept the donor's type (a variant, a double) instead of
/// the wired map's value type, and an Unbundle By Name on it was refused.
/// Found with experiments/semantic-oracle (2026-12-24). SKIPS without the bundled interpreter, as
/// the other composer tests do.
/// </summary>
public sealed class ComposerMapNodeTypeTests
{
    private const string Look = """
        <VI _name="Probe.vi" description="x">
        <Constant _name="Records" type="map{int32.key,cluster{bool.status,int32.code,string.source}.value}" value="" outputs="value:4203.v" uid="4203" uid_parent="root"/>
        <Constant _name="id" type="int32" value="3" outputs="value:4201.v" uid="4201" uid_parent="root"/>
        <Constant _name="record" type="cluster{bool.status,int32.code,string.source}" value="[true,7,here]" outputs="value:4202.v" uid="4202" uid_parent="root"/>
        <Node _name="Insert Into Map" inputs="map in:4203.v,key:4201.v,value:4202.v" outputs="map out:4210.v" uid="4210" uid_parent="root"/>
        <Node _name="Look In Map" inputs="map:4210.v,key:4201.v" outputs="value:4211.v" uid="4211" uid_parent="root"/>
        <Node _name="Unbundle By Name" fields="code" inputs="input cluster:4211.v" outputs="code:4212.v" uid="4212" uid_parent="root"/>
        <Indicator _name="Code" type="int32" value="0" inputs="value:4212.v" uid="4400" uid_parent="root"/>
        </VI>
        """;

    private const string Remove = """
        <VI _name="Probe.vi" description="x">
        <Constant _name="Records" type="map{int32.key,cluster{bool.status,int32.code,string.source}.value}" value="" outputs="value:4203.v" uid="4203" uid_parent="root"/>
        <Constant _name="id" type="int32" value="3" outputs="value:4201.v" uid="4201" uid_parent="root"/>
        <Constant _name="record" type="cluster{bool.status,int32.code,string.source}" value="[true,7,here]" outputs="value:4202.v" uid="4202" uid_parent="root"/>
        <Node _name="Insert Into Map" inputs="map in:4203.v,key:4201.v,value:4202.v" outputs="map out:4210.v" uid="4210" uid_parent="root"/>
        <Node _name="Remove From Map" inputs="map in:4210.v,key:4201.v" outputs="value:4211.v" uid="4211" uid_parent="root"/>
        <Node _name="Unbundle By Name" fields="code" inputs="input cluster:4211.v" outputs="code:4212.v" uid="4212" uid_parent="root"/>
        <Indicator _name="Code" type="int32" value="0" inputs="value:4212.v" uid="4400" uid_parent="root"/>
        </VI>
        """;

    [Fact]
    public Task Look_In_Map_answers_the_value_type() => CheckAsync(Look);

    [Fact]
    public Task Remove_From_Map_answers_the_value_type() => CheckAsync(Remove);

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
