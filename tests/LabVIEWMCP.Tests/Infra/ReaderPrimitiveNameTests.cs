using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The composer reads three tables of primitive names and the reader read two, so 148 primitives
/// composed and came back as `?primResID 9107`, which composes no more - an edit of such a VI was
/// refused (2026-12-24, experiments/semantic-oracle). SKIPS without the bundled interpreter, as the
/// other composer tests do.
/// </summary>
public sealed class ReaderPrimitiveNameTests
{
    [Theory]
    [InlineData("Hyperbolic Sine", "x", "sinh(x)", "double", "double", "1", "0")]
    [InlineData("Number To Boolean Array", "number", "Boolean array", "int32", "array{bool}", "5", "[]")]
    [InlineData("Octal String To Number", "string", "number", "string", "int32", "17", "0")]
    public async Task A_primitive_named_only_in_LabVIEWs_table_reads_back_and_composes_again(
        string node, string input, string output, string from, string to, string value, string empty)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $"""
            <VI _name="Probe.vi" description="Primitive name probe.">
              <Constant _name="In" type="{from}" value="{value}" outputs="value:4201.v" uid="4201" uid_parent="root"/>
              <Node _name="{node}" inputs="{input}:4201.v" outputs="{output}:4202.v" uid="4202" uid_parent="root"/>
              <Indicator _name="Out" type="{to}" value="{empty}" inputs="value:4202.v" uid="4203" uid_parent="root"/>
            </VI>
            """);
        var tools = new AixmlTools();
        var composed = await tools.ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));

        var back = tree.PathOf("back.xml");
        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), back);
        Assert.Contains($"_name=\"{node}\"", await File.ReadAllTextAsync(back));

        var again = await tools.ConvertAixmlToViAsync(back, tree.PathOf("again.vi"), checkExecutable: false);
        Assert.True(Res.Int(again, "errorCode") == 0, Res.Str(again, "errorMessage"));
    }
}
