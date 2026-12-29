using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Not, And and Or of an ERROR CLUSTER answer a boolean, its status. The wire kept the cluster's type,
/// and whatever was built behind it was typed as a cluster; an Unbundle By Name on it is the witness.
/// Found with experiments/semantic-oracle (2026-12-24). SKIPS without the bundled interpreter, as
/// the other composer tests do.
/// </summary>
public sealed class ComposerErrorClusterLogicTests
{
    private const string Status = """
        <VI _name="Probe.vi" description="x">
        <Constant _name="Error" type="cluster{bool.status,int32.code,string.source}" value="[true,7,here]" outputs="value:4201.v" uid="4201" uid_parent="root"/>
        <Node _name="Not" inputs="x:4201.v" outputs=".not. x?:4210.v" uid="4210" uid_parent="root"/>
        <Node _name="Unbundle By Name" fields="status" inputs="input cluster:4210.v" outputs="status:4212.v" uid="4212" uid_parent="root"/>
        <Indicator _name="S" type="bool" value="false" inputs="value:4212.v" uid="4400" uid_parent="root"/>
        </VI>
        """;

    [Fact]
    public Task Not_of_an_error_cluster_is_a_boolean() => CheckAsync(Status);

    private static async Task CheckAsync(string document)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, document);
        var composed = await new AixmlTools().ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.Contains("input is Boolean, not a cluster", Res.Str(composed, "errorMessage"));
    }
}
