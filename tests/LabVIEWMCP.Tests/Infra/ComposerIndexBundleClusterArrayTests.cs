using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// `Index &amp; Bundle Cluster Array` composed with two or three inputs only, the sizes its parts were
/// harvested in, and the reader named the inputs of a node `component element` - Build Cluster
/// Array's name - so an exported one did not compose again (2026-12-24, experiments/semantic-oracle).
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerIndexBundleClusterArrayTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    public async Task Any_number_of_arrays_composes_and_reads_back_to_a_document_that_composes(int count)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        string[] nets = ["4203.v", "4204.v", "4205.v"];
        string[] types = ["int32", "bool", "string"];
        var inputs = string.Join(",", Enumerable.Range(0, count).Select(i => $"component array:{nets[i % 3]}"));
        var record = "array{cluster{" + string.Join(",", Enumerable.Range(0, count).Select(i => $"{types[i % 3]}.f{i}")) + "}}";
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $$"""
            <VI _name="Probe.vi" description="Index and Bundle Cluster Array probe.">
              <Constant _name="Numbers" type="array{int32}" value="[1,2,3]" outputs="value:4203.v" uid="4203" uid_parent="root"/>
              <Constant _name="Flags" type="array{bool}" value="[true,false]" outputs="value:4204.v" uid="4204" uid_parent="root"/>
              <Constant _name="Texts" type="array{string}" value="[a,b]" outputs="value:4205.v" uid="4205" uid_parent="root"/>
              <Node _name="Index &amp; Bundle Cluster Array" inputs="{{inputs}}" outputs="array of clusters:4210.v" uid="4210" uid_parent="root"/>
              <Indicator _name="Records" type="{{record}}" value="[]" inputs="value:4210.v" uid="4212" uid_parent="root"/>
            </VI>
            """);
        var tools = new AixmlTools();
        var composed = await tools.ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));

        var back = tree.PathOf("back.xml");
        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), back);
        Assert.Contains("component array:", await File.ReadAllTextAsync(back));

        var again = await tools.ConvertAixmlToViAsync(back, tree.PathOf("again.vi"), checkExecutable: false);
        Assert.True(Res.Int(again, "errorCode") == 0, Res.Str(again, "errorMessage"));
    }
}
