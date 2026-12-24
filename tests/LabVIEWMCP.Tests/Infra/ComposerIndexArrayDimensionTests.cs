using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// `Index Array` on three and more dimensions was refused, and an index declared other than it is wired
/// ran with another value: LabVIEW enables an index by its wire (2026-12-24).
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerIndexArrayDimensionTests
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
    public async Task A_cell_of_a_three_dimensional_array_composes()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var (code, message, back) = await ComposeAsync(tree, """
            <Constant _name="Size" type="int32" value="2" outputs="value:4201.v" uid="4201" uid_parent="root"/>
            <Node _name="Initialize Array" inputs="element:4201.v,dimension size:4201.v,dimension size:4201.v,dimension size:4201.v" outputs="initialized array:4202.v" uid="4202" uid_parent="root"/>
            <Node _name="Index Array" inputs="array:4202.v,index (page):4201.v,index (row):4201.v,index (col):4201.v" outputs="element:4203.v" uid="4203" uid_parent="root"/>
            <Indicator _name="Cell" type="int32" value="0" inputs="value:4203.v" uid="4204" uid_parent="root"/>
            """);
        Assert.True(code == 0, message);
        Assert.Contains("index (page):", back);
    }

    [Fact]
    public async Task An_enabled_index_beside_a_disabled_one_must_be_wired()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var (code, message, back) = await ComposeAsync(tree, """
            <Constant _name="Size" type="int32" value="2" outputs="value:4201.v" uid="4201" uid_parent="root"/>
            <Node _name="Initialize Array" inputs="element:4201.v,dimension size:4201.v,dimension size:4201.v" outputs="initialized array:4202.v" uid="4202" uid_parent="root"/>
            <Node _name="Index Array" inputs="array:4202.v,disabled index (row):,index (col):" outputs="subarray:4203.v" uid="4203" uid_parent="root"/>
            <Indicator _name="Line" type="array{int32}" value="[]" inputs="value:4203.v" uid="4204" uid_parent="root"/>
            """);
        Assert.NotEqual(0, code);
        Assert.Contains("WIRED indices", message);
    }
}
