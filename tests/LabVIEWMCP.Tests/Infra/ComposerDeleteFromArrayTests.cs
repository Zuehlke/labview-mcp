using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Constructs of NI's shipping examples the composer refused, or wrote as something else, until
/// 2026-12-25. Each was run in LabVIEW 2026 with the values the comments name. SKIPS without the
/// bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerDeleteFromArrayTests
{
    /// <summary>Composes a VI of these elements; answers its block diagram and what the reader makes of it.</summary>
    private static async Task<(XDocument Heap, XDocument Main, string Read)?> ComposeAsync(string elements, string trailer = "")
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return null;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $"<VI _name=\"Probe.vi\" description=\"Probe.\">\n{elements}\n</VI>\n{trailer}");
        var (vi, back, bundle) = (tree.PathOf("Probe.vi"), tree.PathOf("back.xml"), tree.PathOf("bundle"));
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            [xml, vi, "--keep", bundle], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"), [vi, back], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        return (XDocument.Load(Path.Combine(bundle, "Probe_BDHb.xml")), XDocument.Load(Path.Combine(bundle, "Probe.xml")),
            await File.ReadAllTextAsync(back));
    }

    [Theory]
    [InlineData("disabled index (row):,index (col):4202.v")]
    [InlineData("index (row):4202.v,disabled index (col):")]
    public async Task A_row_or_a_column_is_deleted_from_a_2D_array(string indices)
    {
        // [[1,2,3],[4,5,6]] without column 1 is [[1,3],[4,6]], and the portion [2,5]. Without a length
        // the portion was typed as ONE ELEMENT of the array, for a row as well.
        if (await ComposeAsync($$"""
            <Constant _name="a" type="array.2{int32}" uid="4201" uid_parent="root" value="[[1,2,3],[4,5,6]]" outputs="value:4201.v"/>
            <Constant _name="i" type="int32" uid="4202" uid_parent="root" value="1" outputs="value:4202.v"/>
            <Node _name="Delete From Array" uid="4210" uid_parent="root" dimensions="2" inputs="array:4201.v,length:,{{indices}}" outputs="deleted portion:4210.d,array w/ subset deleted:4210.a"/>
            <Node _name="Index Array" uid="4220" uid_parent="root" inputs="array:4210.d,index:4202.v" outputs="element:4220.e"/>
            <Indicator _name="second" type="int32" uid="4230" uid_parent="root" value="0" inputs="value:4220.e"/>
            """) is not { } vi) return;
        var node = vi.Heap.Descendants().Single(e => e.Attribute("class")?.Value == "aDelete");
        if (indices.StartsWith("disabled"))
        {
            Assert.Contains("dimensions=\"2\"", vi.Read);
            Assert.Contains("index (col):4202", vi.Read);
            Assert.Equal([0x210000, 0x400000], node.Element("dcoList")!.Elements()
                .Select(e => node.Descendants("dco").Single(d => d.Attribute("uid")?.Value == e.Attribute("uid")!.Value))
                .Select(d => (int)d.Element("objFlags")!));
        }
    }
}
