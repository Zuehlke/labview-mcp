using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The reader named the terminals of the In Place `Variant To / From Element` pair by their TYPE, so
/// an element that is itself an error cluster had `type` and `data` exported as `error out`, and the
/// export was refused: "needs a constant of the element's type wired into `type`". Found with
/// experiments/semantic-oracle on the edit route (2026-12-24). SKIPS without the bundled interpreter.
/// </summary>
public sealed class ReaderVariantElementPairTests
{
    [Fact]
    public async Task An_error_cluster_element_reads_back_to_a_document_that_composes()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, """
            <VI _name="Probe.vi" description="x">
              <Constant _name="Record" type="cluster{bool.status,int32.code,string.source}" value="[true,7,here]" outputs="value:4201.v" uid="4201" uid_parent="root"/>
              <Node _name="To Variant" inputs="anything:4201.v" outputs="Variant:4210.v" uid="4210" uid_parent="root"/>
              <Structure _name="In Place Element Structure" uid="4300" uid_parent="root">
                <Node _name="Variant To / From Element" inputs="Variant:4210.v,type:4201.v" outputs="data:4310.v,error out:" uid="4310" uid_parent="4300"/>
                <Node _id="4310" _name="Variant To / From Element" inputs="data:4310.v" outputs="Variant:4312.v,error out:" uid="4312" uid_parent="4300"/>
              </Structure>
              <Indicator _name="Result" type="variant" value="" inputs="value:4312.v" uid="4400" uid_parent="root"/>
            </VI>
            """);
        var tools = new AixmlTools();
        var composed = await tools.ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));

        var back = tree.PathOf("back.xml");
        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), back);
        Assert.Contains("type:4201.value", await File.ReadAllTextAsync(back));

        var again = await tools.ConvertAixmlToViAsync(back, tree.PathOf("again.vi"), checkExecutable: false);
        Assert.True(Res.Int(again, "errorCode") == 0, Res.Str(again, "errorMessage"));
    }
}
