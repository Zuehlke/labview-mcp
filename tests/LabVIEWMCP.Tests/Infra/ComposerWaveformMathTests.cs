using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Sine and other maths LabVIEW does not take on a waveform composed a VI it called broken (2026-12-24).
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerWaveformMathTests
{
    private static async Task<(int Code, string Message, string Back)> ComposeAsync(TempTree tree, string body)
    {
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, "<VI _name=\"Probe.vi\" description=\"Probe.\">" + body + "</VI>");
        var tools = new AixmlTools();
        var made = await tools.ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        var code = Res.Int(made, "errorCode");
        if (code != 0) return (code, made.ToString() ?? "", "");
        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), tree.PathOf("back.xml"));
        return (0, "", await File.ReadAllTextAsync(tree.PathOf("back.xml")));
    }

    [Fact]
    public async Task Sine_of_a_waveform_is_refused_by_name()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var (code, message, back) = await ComposeAsync(tree, """
            <Constant _name="Dt" type="double" value="1" outputs="value:4201.v" uid="4201" uid_parent="root"/>
            <Constant _name="Y" type="array{double}" value="[1,2]" outputs="value:4202.v" uid="4202" uid_parent="root"/>
            <Node _name="Build Waveform" inputs="waveform:,Y:4202.v,dt:4201.v" outputs="output waveform:4203.v" uid="4203" uid_parent="root"/>
            <Node _name="Sine" inputs="x:4203.v" outputs="sin(x):4204.v" uid="4204" uid_parent="root"/>
            """);
        Assert.NotEqual(0, code);
        Assert.Contains("does not take a waveform", message);
    }

    [Fact]
    public async Task Exponential_of_a_waveform_composes()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var (code, message, back) = await ComposeAsync(tree, """
            <Constant _name="Dt" type="double" value="1" outputs="value:4201.v" uid="4201" uid_parent="root"/>
            <Constant _name="Y" type="array{double}" value="[1,2]" outputs="value:4202.v" uid="4202" uid_parent="root"/>
            <Node _name="Build Waveform" inputs="waveform:,Y:4202.v,dt:4201.v" outputs="output waveform:4203.v" uid="4203" uid_parent="root"/>
            <Node _name="Exponential" inputs="x:4203.v" outputs="exp(x):4204.v" uid="4204" uid_parent="root"/>
            """);
        Assert.True(code == 0, message);
    }
}
