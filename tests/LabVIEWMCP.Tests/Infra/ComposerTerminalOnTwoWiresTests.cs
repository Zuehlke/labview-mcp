using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// An output's name written as an INPUT put two wires on the output terminal, and LabVIEW ended on
/// loading the VI ("Insane Wire {sub}", DAbort 0x1A7102DF, 2026-12-24). SKIPS without the bundled
/// interpreter.
/// </summary>
public sealed class ComposerTerminalOnTwoWiresTests
{
    private static async Task<string?> ComposeAsync(TempTree tree, string input, string indicator)
    {
        if (AixmlComposer.Locate(out _) is null) return null;
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $"""
            <VI _name="Probe.vi" description="Build Array probe.">
              <Constant _name="A" type="array{"{"}int32{"}"}" value="[1,2]" outputs="value:4201.v" uid="4201" uid_parent="root"/>
              <Node _name="Build Array" inputs="{input}:4201.v" outputs="appended array:4210.v" uid="4210" uid_parent="root"/>
              {indicator}
            </VI>
            """);
        return await new AixmlTools().ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
    }

    private const string Shown =
        """<Indicator _name="Out" type="array{int32}" value="[]" inputs="value:4210.v" uid="4212" uid_parent="root"/>""";

    [Theory]
    [InlineData(Shown)]
    [InlineData("")]
    public async Task An_outputs_name_on_an_input_is_refused(string indicator)
    {
        using var tree = new TempTree("lvmcp-composer-");
        var composed = await ComposeAsync(tree, "appended array", indicator);
        if (composed is null) return;
        Assert.NotEqual(0, Res.Int(composed, "errorCode"));
        Assert.Contains("'appended array'", Res.Str(composed, "errorMessage"));
        Assert.Contains("lvai_aixml_reference node=Build Array", Res.Str(composed, "errorMessage"));
    }

    [Fact]
    public async Task The_inputs_own_name_composes()
    {
        using var tree = new TempTree("lvmcp-composer-");
        var composed = await ComposeAsync(tree, "array", Shown);
        if (composed is null) return;
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
    }
}
