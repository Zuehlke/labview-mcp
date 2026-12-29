using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A comment anchored to a node (`comment=` on its element) was read and then skipped by the composer,
/// so every edit of an existing VI lost it (2026-12-24, experiments/semantic-oracle/corpus.py).
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerAnchoredCommentTests
{
    [Fact]
    public async Task A_comment_anchored_to_an_element_survives_the_round_trip()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, """
            <VI _name="Probe.vi" description="Anchored comment probe.">
              <Control _name="x" type="double" value="0" outputs="value:4201.v" uid="4201" uid_parent="root" comment="the raw reading"/>
              <Structure _name="While Loop" uid="4210" uid_parent="root" count="" comment="one pass per sample">
                <Tunnel _id="In1" uid="4211" uid_parent="4210" inputs="value:4201.v" outputs="value:4211.v" comment="constant while it runs"/>
                <Node _name="Add" uid="4212" uid_parent="4210" inputs="x:4211.v,y:4213.v" outputs="x+y:4212.v" comment="offset, then store"/>
                <Constant _name="Offset" type="double" value="2" outputs="value:4213.v" uid="4213" uid_parent="4210"/>
                <Indicator _name="y" type="double" value="0" inputs="value:4212.v" uid="4214" uid_parent="4210"/>
                <Constant _name="Stop" type="bool" value="true" outputs="value:4215.v" uid="4215" uid_parent="4210"/>
                <Condition uid="4216" uid_parent="4210" value="stop" inputs="value:4215.v"/>
              </Structure>
            </VI>
            """);
        var tools = new AixmlTools();
        var composed = await tools.ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));

        var back = tree.PathOf("back.xml");
        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), back);
        var vi = XDocument.Load(back).Root!;
        string? CommentOf(string name) => vi.Descendants().Single(e => (string?)e.Attribute("_name") == name).Attribute("comment")?.Value;
        Assert.Equal("the raw reading", CommentOf("x"));
        Assert.Equal("one pass per sample", CommentOf("While Loop"));
        Assert.Equal(@"offset\2C then store", CommentOf("Add"));
        // a tunnel's object is the DCO on the border, as in NI's Map Collection example; a free comment until 2026-12-25
        Assert.Equal("constant while it runs", vi.Descendants("Tunnel").Single().Attribute("comment")?.Value);
        Assert.Empty(vi.Descendants("FreeLabel"));
    }
}
