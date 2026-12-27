using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The initializer of a Feedback Node in a loop is a terminal on the loop's border when it is wired from
/// AROUND the loop (read at every start of the loop), and stays on the node when it is wired from inside
/// (read on the first call) - refused until 2026-12-25, though NI's Light a Scene.vi is drawn that way.
/// SKIPS without the bundled interpreter, as the other composer tests do.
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
    public async Task A_constant_inside_the_loop_composes()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var (code, message) = await ComposeAsync("", Zero("4210"), "4201.v");
        Assert.True(code == 0, message);
    }

    /// <summary>...and so does what a structure inside the loop hands on, or the loop's own inner N.</summary>
    [Fact]
    public async Task A_case_inside_the_loop_composes()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        const string choice = """
            <Constant _name="Yes" type="bool" value="true" outputs="value:4249.v" uid="4249" uid_parent="4210"/>
            <Structure _name="Case Structure" selectin="4249.v" uid="4250" uid_parent="4210">
              <CaseFrame selector="True" selectout="" uid="4251" uid_parent="4250">
                <Constant _name="a" type="int32" value="7" outputs="value:4252.v" uid="4252" uid_parent="4251"/>
                <Tunnel _id="Out1" inputs="value:4252.v" uid="4253" uid_parent="4251"/>
              </CaseFrame>
              <CaseFrame selector="False" selectout="" uid="4254" uid_parent="4250">
                <Constant _name="b" type="int32" value="8" outputs="value:4255.v" uid="4255" uid_parent="4254"/>
                <Tunnel _id="Out1" inputs="value:4255.v" uid="4256" uid_parent="4254"/>
              </CaseFrame>
              <Tunnel _id="Out1" outputs="value:4257.v" uid="4257" uid_parent="4250"/>
            </Structure>
            """;
        var (code, message) = await ComposeAsync("", choice, "4257.v");
        Assert.True(code == 0, message);
    }

    [Fact]
    public async Task A_tunnel_composes()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        const string tunnel =
            """<Tunnel _id="In1" inputs="value:4201.v" outputs="value:4202.v" uid="4202" uid_parent="4210"/>""";
        var (code, message) = await ComposeAsync(Zero("root"), tunnel, "4202.v");
        Assert.True(code == 0, message);
    }

    /// <summary>Delay 5 of NI's Feedback Node - Setting a Delay Value.vi was read and written as 1. Its
    /// initializer is an array there, one value per iteration of the delay.</summary>
    [Fact]
    public async Task The_delay_and_the_place_of_the_initializer_come_back()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, """
            <VI _name="Probe.vi" description="Delay.">
              <Constant _name="N" type="int32" value="6" outputs="value:4200.v" uid="4200" uid_parent="root"/>
              <Constant _name="old" type="array{int32}" value="[70,80]" outputs="value:4201.v" uid="4201" uid_parent="root"/>
              <Structure _name="For Loop" count="4210.i" maxin="4200.v" maxout="" uid="4210" uid_parent="root">
                <Constant _name="in" type="int32" value="9" outputs="value:4202.v" uid="4202" uid_parent="4210"/>
                <Node _name="Feedback Node" delay="2" inputs="initializer:4201.v,next value:4210.i" outputs="previous value:4221.v" uid="4221" uid_parent="4210"/>
                <Node _name="Feedback Node" delay="300" inputs="initializer:4202.v,next value:4210.i" outputs="previous value:4222.v" uid="4222" uid_parent="4210"/>
                <Tunnel _id="Out1" mode="index" inputs="value:4221.v" outputs="value:4230.v" uid="4230" uid_parent="4210"/>
                <Tunnel _id="Out2" mode="index" inputs="value:4222.v" outputs="value:4231.v" uid="4231" uid_parent="4210"/>
              </Structure>
              <Indicator _name="a" type="array{int32}" value="[]" inputs="value:4230.v" uid="4240" uid_parent="root"/>
              <Indicator _name="b" type="array{int32}" value="[]" inputs="value:4231.v" uid="4241" uid_parent="root"/>
            </VI>
            """);
        var vi = tree.PathOf("Probe.vi");
        var bundle = tree.PathOf("bundle");
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            [xml, vi, "--keep", bundle], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        var back = tree.PathOf("back.xml");
        run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"), [vi, back], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        var read = await File.ReadAllTextAsync(back);
        Assert.Matches("Feedback Node\"[^>]* delay=\"2\"", read);
        Assert.Matches("Feedback Node\"[^>]* delay=\"300\"", read);
        var heap = XDocument.Load(Path.Combine(bundle, "Probe_BDHb.xml"));
        var onNode = heap.Descendants().Where(e => e.Attribute("class")?.Value == "hiddenFBNode" && e.Element("termList") is not null)
            .Select(e => (Delay: e.Element("feedbackNodeDelay")!.Value,
                Init: e.Element("termList")!.Elements().Any(t => t.Element("dco")?.Attribute("class")?.Value == "initFeedback")))
            .Order().ToList();
        Assert.Equal([("012C", true), ("02", false)], onNode);
    }
}
