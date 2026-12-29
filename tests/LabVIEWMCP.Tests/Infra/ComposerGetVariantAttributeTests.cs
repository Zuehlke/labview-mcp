using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Get Variant Attribute has two forms on one part: with `name` wired `value` and `found`, without it
/// `values` and `names`. The first form was refused (no terminal `value`), and the outputs kept the
/// types of the part's donor.
/// Found with experiments/semantic-oracle (2026-12-24). SKIPS without the bundled interpreter, as
/// the other composer tests do.
/// </summary>
public sealed class ComposerGetVariantAttributeTests
{
    private const string BothForms = """
        <VI _name="Probe.vi" description="x">
        <Constant _name="Data" type="double" value="1" outputs="value:4201.v" uid="4201" uid_parent="root"/>
        <Constant _name="Name" type="string" value="a" outputs="value:4202.v" uid="4202" uid_parent="root"/>
        <Constant _name="Default" type="array{int32}" value="[1,2]" outputs="value:4203.v" uid="4203" uid_parent="root"/>
        <Node _name="To Variant" inputs="anything:4201.v" outputs="Variant:4210.v" uid="4210" uid_parent="root"/>
        <Node _name="Set Variant Attribute" inputs="Variant:4210.v,name:4202.v,value:4203.v" outputs="Variant out:4211.v" uid="4211" uid_parent="root"/>
        <Node _name="Get Variant Attribute" inputs="Variant:4211.v,name:4202.v,default value (empty Variant):4203.v" outputs="value:4212.v,found:4213.v" uid="4212" uid_parent="root"/>
        <Node _name="Array Size" inputs="array:4212.v" outputs="size(s):4214.v" uid="4214" uid_parent="root"/>
        <Node _name="Not" inputs="x:4213.v" outputs=".not. x?:4215.v" uid="4215" uid_parent="root"/>
        <Node _name="Get Variant Attribute" inputs="Variant:4211.v" outputs="values:4216.v,names:4217.v" uid="4216" uid_parent="root"/>
        <Node _name="Index Array" inputs="array:4217.v" outputs="element:4218.v" uid="4218" uid_parent="root"/>
        <Node _name="String Length" inputs="string:4218.v" outputs="length:4219.v" uid="4219" uid_parent="root"/>
        <Indicator _name="Size" type="int32" value="0" inputs="value:4214.v" uid="4400" uid_parent="root"/>
        <Indicator _name="Length" type="int32" value="0" inputs="value:4219.v" uid="4401" uid_parent="root"/>
        </VI>
        """;

    [Fact]
    public Task Both_forms_answer_their_own_types() => CheckAsync(BothForms);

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
