using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The initializer of a Feedback Node in a loop is a terminal on the loop's border. Wired from a
/// constant INSIDE the loop - the obvious way to write it - it was refused as a net that "crosses a
/// diagram boundary without a tunnel", and a tunnel does not repair it (2026-12-24). SKIPS without
/// the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerFeedbackInitializerTests
{
    private static async Task<(int Code, string? Message)> ComposeAsync(string outside, string inside, string net)
    {
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $"""
            <VI _name="Probe.vi" description="Feedback initializer probe.">
              <Constant _name="N" type="int32" value="3" outputs="value:4200.v" uid="4200" uid_parent="root"/>
              {outside}
              <Structure _name="For Loop" count="4210.i" maxin="4200.v" maxout="" uid="4210" uid_parent="root">
                {inside}
                <Node _name="Increment" inputs="x:4221.v" outputs="x+1:4220.v" uid="4220" uid_parent="4210"/>
                <Node _name="Feedback Node" inputs="initializer:{net},next value:4220.v" outputs="previous value:4221.v" uid="4221" uid_parent="4210"/>
                <Tunnel _id="Out1" inputs="value:4220.v" outputs="value:4230.v" uid="4230" uid_parent="4210"/>
              </Structure>
              <Indicator _name="Last" type="int32" value="0" inputs="value:4230.v" uid="4240" uid_parent="root"/>
            </VI>
            """);
        var composed = await new AixmlTools().ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        return (Res.Int(composed, "errorCode"), Res.Str(composed, "errorMessage"));
    }

    private static string Zero(string parent) =>
        $"""<Constant _name="Zero" type="int32" value="0" outputs="value:4201.v" uid="4201" uid_parent="{parent}"/>""";

    [Fact]
    public async Task An_initializer_from_around_the_loop_composes()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var (code, message) = await ComposeAsync(Zero("root"), "", "4201.v");
        Assert.True(code == 0, message);
    }

    [Fact]
    public async Task A_constant_inside_the_loop_is_refused_with_the_repair()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var (code, message) = await ComposeAsync("", Zero("4210"), "4201.v");
        Assert.NotEqual(0, code);
        Assert.Contains("Feedback Node 4221", message);
        Assert.Contains("move the constant out of the loop", message);
    }

    [Fact]
    public async Task A_tunnel_is_refused_with_the_repair()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        const string tunnel =
            """<Tunnel _id="In1" inputs="value:4201.v" outputs="value:4202.v" uid="4202" uid_parent="4210"/>""";
        var (code, message) = await ComposeAsync(Zero("root"), tunnel, "4202.v");
        Assert.NotEqual(0, code);
        Assert.Contains("name the net that feeds the tunnel", message);
    }
}
