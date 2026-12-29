using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// `cond=` was composed on an indexing output tunnel only; LabVIEW has the conditional terminal on a
/// concatenating and on a last-value output tunnel as well.
/// Found with experiments/semantic-oracle (2026-12-24). SKIPS without the bundled interpreter, as
/// the other composer tests do.
/// </summary>
public sealed class ComposerConditionalTunnelModesTests
{
    private const string Concatenating = """
        <VI _name="Probe.vi" description="x">
        <Constant _name="Values" type="array{int32}" value="[5,6,7]" outputs="value:4201.v" uid="4201" uid_parent="root"/>
        <Constant _name="Keep" type="bool" value="true" outputs="value:4202.v" uid="4202" uid_parent="root"/>
        <Constant _name="Count" type="int32" value="3" outputs="value:4205.v" uid="4205" uid_parent="root"/>
        <Structure _name="For Loop" count="" maxin="4205.v" maxout="" uid="4300" uid_parent="root">
        <Tunnel _id="In1" inputs="value:4201.v" outputs="value:4301.v" uid="4301" uid_parent="4300"/>
        <Tunnel _id="In2" inputs="value:4202.v" outputs="value:4302.v" uid="4302" uid_parent="4300"/>
        <Tunnel _id="Out1" mode="concat" cond="4302.v" inputs="value:4301.v" outputs="value:4311.v" uid="4311" uid_parent="4300"/>
        </Structure>
        <Indicator _name="Result" type="array{int32}" value="[]" inputs="value:4311.v" uid="4400" uid_parent="root"/>
        </VI>
        """;

    private const string LastValue = """
        <VI _name="Probe.vi" description="x">
        <Constant _name="Values" type="array{int32}" value="[5,6,7]" outputs="value:4201.v" uid="4201" uid_parent="root"/>
        <Constant _name="Keep" type="bool" value="true" outputs="value:4202.v" uid="4202" uid_parent="root"/>
        <Constant _name="Count" type="int32" value="3" outputs="value:4205.v" uid="4205" uid_parent="root"/>
        <Structure _name="For Loop" count="" maxin="4205.v" maxout="" uid="4300" uid_parent="root">
        <Tunnel _id="In1" inputs="value:4201.v" outputs="value:4301.v" uid="4301" uid_parent="4300"/>
        <Tunnel _id="In2" inputs="value:4202.v" outputs="value:4302.v" uid="4302" uid_parent="4300"/>
        <Tunnel _id="Out1" cond="4302.v" inputs="value:4301.v" outputs="value:4311.v" uid="4311" uid_parent="4300"/>
        </Structure>
        <Indicator _name="Result" type="array{int32}" value="[]" inputs="value:4311.v" uid="4400" uid_parent="root"/>
        </VI>
        """;

    [Fact]
    public Task A_concatenating_tunnel_takes_a_condition() => CheckAsync(Concatenating);

    [Fact]
    public Task A_last_value_tunnel_takes_a_condition() => CheckAsync(LastValue);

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
