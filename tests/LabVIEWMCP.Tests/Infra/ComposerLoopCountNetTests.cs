using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A For Loop whose `i` and inner `N` are both wired: the reader gave both nets one name, so an edited VI
/// computed with N wherever it had read `i` - executable, and wrong in silence (2026-12-24,
/// experiments/semantic-oracle/corpus.py; 12 of the first 697 NI examples).
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerLoopCountNetTests
{
    private static string Loop(string count, string maxout) => $"""
        <VI _name="Probe.vi" description="Loop count probe.">
          <Constant _name="Points" type="int32" value="4" outputs="value:4201.v" uid="4201" uid_parent="root"/>
          <Structure _name="For Loop" uid="4210" uid_parent="root" count="{count}" maxin="4201.v" maxout="{maxout}">
            <Node _name="Divide" uid="4212" uid_parent="4210" inputs="x:{count},y:{maxout}" outputs="x/y:4212.v"/>
            <Tunnel _id="Out1" uid="4213" uid_parent="4210" mode="index" inputs="value:4212.v" outputs="value:4213.v"/>
          </Structure>
          <Indicator _name="ratio" type="array{"{double}"}" value="[]" inputs="value:4213.v" uid="4214" uid_parent="root"/>
        </VI>
        """;

    [Fact]
    public async Task The_iteration_and_the_count_keep_nets_of_their_own()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, Loop("4210.i", "4210.n"));
        var tools = new AixmlTools();
        var composed = await tools.ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));

        var back = tree.PathOf("back.xml");
        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), back);
        var vi = XDocument.Load(back).Root!;
        var loop = vi.Descendants("Structure").Single();
        var divide = vi.Descendants("Node").Single().Attribute("inputs")!.Value.Split(',');
        Assert.NotEqual(loop.Attribute("count")!.Value, loop.Attribute("maxout")!.Value);
        Assert.Contains("x:" + loop.Attribute("count")!.Value, divide);
        Assert.Contains("y:" + loop.Attribute("maxout")!.Value, divide);
    }

    [Fact]
    public async Task One_net_with_two_sources_is_refused_by_name()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, Loop("4210.v", "4210.v"));
        var composed = await new AixmlTools().ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.NotEqual(0, Res.Int(composed, "errorCode"));
        Assert.Contains("has two sources", Res.Str(composed, "errorMessage"));
    }

    /// <summary>The number of iterations written into count= was taken for `i` in silence.</summary>
    [Fact]
    public async Task A_count_fed_from_outside_names_maxin()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, Loop("4201.v", ""));
        var composed = await new AixmlTools().ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.NotEqual(0, Res.Int(composed, "errorCode"));
        Assert.Contains("maxin=", Res.Str(composed, "errorMessage"));
    }
}
