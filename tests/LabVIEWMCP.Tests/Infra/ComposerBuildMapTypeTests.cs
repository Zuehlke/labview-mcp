using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Build Map kept its donor's type, a map of string `name` to double `amount`, whatever was wired: an
/// Unbundle By Name behind an indexing tunnel found no field of the real entry.
/// Found with experiments/semantic-oracle (2026-12-24). SKIPS without the bundled interpreter, as
/// the other composer tests do.
/// </summary>
public sealed class ComposerBuildMapTypeTests
{
    private const string Entries = """
        <VI _name="Probe.vi" description="x">
        <Constant _name="id" type="int32" value="3" outputs="value:4201.v" uid="4201" uid_parent="root"/>
        <Constant _name="record" type="cluster{bool.status,int32.code,string.source}" value="[true,7,here]" outputs="value:4202.v" uid="4202" uid_parent="root"/>
        <Node _name="Build Map" inputs="key:4201.v,value:4202.v" outputs="map:4210.v" uid="4210" uid_parent="root"/>
        <Structure _name="For Loop" count="" maxin="" maxout="" uid="4300" uid_parent="root">
        <Tunnel _id="In1" mode="index" inputs="value:4210.v" outputs="value:4301.v" uid="4301" uid_parent="4300"/>
        <Node _name="Unbundle By Name" fields="id,record.code" inputs="input cluster:4301.v" outputs="id:4302.v,record.code:4303.v" uid="4302" uid_parent="4300"/>
        <Node _name="Add" inputs="x:4302.v,y:4303.v" outputs="x+y:4304.v" uid="4304" uid_parent="4300"/>
        <Tunnel _id="Out1" mode="index" inputs="value:4304.v" outputs="value:4305.v" uid="4305" uid_parent="4300"/>
        </Structure>
        <Indicator _name="Sums" type="array{int32}" value="[]" inputs="value:4305.v" uid="4400" uid_parent="root"/>
        </VI>
        """;

    [Fact]
    public Task The_map_is_typed_and_labelled_from_the_first_pair() => CheckAsync(Entries);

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
