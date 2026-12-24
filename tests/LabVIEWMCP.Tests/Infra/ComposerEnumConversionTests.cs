using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A numeric conversion of an ENUM answers the plain number. The output kept the part donor's int32
/// ARRAY, and a case on it was refused as "an integer case on a Array wire" (2026-12-24,
/// experiments/semantic-oracle, seed 143008). LabVIEW re-derives the wire on load, so only what the
/// composer builds next shows it. SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerEnumConversionTests
{
    private static async Task ComposesAsync(string type, string value, string body)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $"""
            <VI _name="Probe.vi" description="An enum converted to a number.">
              <Constant _name="Mode" type="{type}" value="{value}" outputs="value:4200.v" uid="4200" uid_parent="root"/>
            {body}
              <Structure _name="Case Structure" selectin="4210.v" uid="4220" uid_parent="root">
                <CaseFrame selector="Default" selectout="" uid="4221" uid_parent="4220"/>
                <CaseFrame selector="7, 10.." selectout="" uid="4222" uid_parent="4220"/>
              </Structure>
            </VI>
            """);
        var composed = await new AixmlTools().ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
    }

    [Theory]
    [InlineData("To Long Integer", "32bit integer")]
    [InlineData("To Unsigned Byte Integer", "unsigned 8bit integer")]
    public Task A_scalar_enum_becomes_a_number(string node, string output) =>
        ComposesAsync("uint16{A,B,C}", "1", $"""
              <Node _name="{node}" inputs="number:4200.v" outputs="{output}:4210.v" uid="4210" uid_parent="root"/>
            """);

    [Fact]
    public Task An_array_of_enums_becomes_an_array_of_numbers() =>
        ComposesAsync("array{uint16{A,B,C}}", "[1,2]", """
              <Node _name="To Long Integer" inputs="number:4200.v" outputs="32bit integer:4205.v" uid="4205" uid_parent="root"/>
              <Constant _name="I" type="int32" value="0" outputs="value:4206.v" uid="4206" uid_parent="root"/>
              <Node _name="Index Array" inputs="array:4205.v,index:4206.v" outputs="element:4210.v" uid="4210" uid_parent="root"/>
            """);
}
