using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// `Initialize Array` composed one or two dimension sizes only, the sizes its parts were harvested
/// in; three were refused as "no template with terminals" although the node grows like any other
/// (2026-12-24, experiments/semantic-oracle). SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerInitializeArrayDimensionsTests
{
    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public async Task Any_number_of_dimension_sizes_composes(int dims)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var inputs = "element:4201.v" + string.Concat(Enumerable.Repeat(",dimension size:4202.v", dims));
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $$"""
            <VI _name="Probe.vi" description="Initialize Array dimensions probe.">
              <Constant _name="E" type="int32" value="7" outputs="value:4201.v" uid="4201" uid_parent="root"/>
              <Constant _name="N" type="int32" value="2" outputs="value:4202.v" uid="4202" uid_parent="root"/>
              <Node _name="Initialize Array" inputs="{{inputs}}" outputs="initialized array:4203.v" uid="4203" uid_parent="root"/>
              <Node _name="Array Size" inputs="array:4203.v" outputs="size(s):4204.v" uid="4204" uid_parent="root"/>
              <Indicator _name="Sizes" type="array{int32}" value="[]" inputs="value:4204.v" uid="4205" uid_parent="root"/>
            </VI>
            """);
        var composed = await new AixmlTools().ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
    }
}
