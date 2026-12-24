using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A wire to several sinks is routed only where every end's hotpoint is known exactly; an array, enum
/// or time stamp constant, the map and set nodes, Interleave 1D Arrays and others were not, and the
/// wire kept a placeholder table LabVIEW repaired at every load ("Cannot find terminal hotpoint in wire",
/// "Bad Edge"; 2026-12-24, experiments/semantic-oracle). SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerFanoutHotpointTests
{
    [Theory]
    [InlineData("array{int32}", "[1,2]")]
    [InlineData("uint16{Off,Slow,Fast}", "1")]
    [InlineData("timestamp", "1970-01-01T00:00:00Z")]
    public Task A_constant_read_twice_gets_a_real_route(string type, string value) => AssertRoutedAsync($"""
            <Constant _name="k" type="{type}" value="{value}" outputs="value:4201.v" uid="4201" uid_parent="root"/>
            <Indicator _name="a" type="{type}" value="{value}" inputs="value:4201.v" uid="4202" uid_parent="root"/>
            <Indicator _name="b" type="{type}" value="{value}" inputs="value:4201.v" uid="4203" uid_parent="root"/>
            """);

    [Fact]
    public Task A_set_node_and_an_interleave_on_a_shared_wire_get_a_real_route() => AssertRoutedAsync("""
        <Control _name="Set" type="set{int32}" value="" outputs="value:4201.v" uid="4201" uid_parent="root"/>
        <Control _name="N" type="int32" value="1" outputs="value:4202.v" uid="4202" uid_parent="root"/>
        <Control _name="A" type="array{int32}" value="[]" outputs="value:4203.v" uid="4203" uid_parent="root"/>
        <Node _name="Insert Into Set" inputs="set in:4201.v,element:4202.v" outputs="set out:4210.v,already included?:" uid="4210" uid_parent="root"/>
        <Node _name="Interleave 1D Arrays" inputs="array:4203.v,array:4203.v" outputs="interleaved array:4211.v" uid="4211" uid_parent="root"/>
        <Indicator _name="Set out" type="set{int32}" value="" inputs="value:4210.v" uid="4212" uid_parent="root"/>
        <Indicator _name="Set too" type="set{int32}" value="" inputs="value:4210.v" uid="4213" uid_parent="root"/>
        <Indicator _name="N out" type="int32" value="0" inputs="value:4202.v" uid="4214" uid_parent="root"/>
        <Indicator _name="Mixed" type="array{int32}" value="[]" inputs="value:4211.v" uid="4215" uid_parent="root"/>
        """);

    private static async Task AssertRoutedAsync(string body)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $"<VI _name=\"Probe.vi\" description=\"Shared wires.\">\n{body}\n</VI>\n");
        var composed = await new AixmlTools().ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
        var extract = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy,
            ["-x", "-i", tree.PathOf("probe.vi"), "-m", tree.PathOf("probe-main.xml")], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);
        var tables = XElement.Load(Directory.GetFiles(tree.Root, "*_BDHb.xml").Single()).Descendants("compressedWireTable")
            .Select(t => t.Value.Trim()).ToList();
        Assert.NotEmpty(tables);
        Assert.DoesNotContain("060008000500033210103232", tables);   // parts/wiretables.json, three ends
    }
}
