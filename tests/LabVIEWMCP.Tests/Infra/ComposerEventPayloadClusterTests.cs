using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// An Event Data Node names a field by its DEPTH-FIRST number: a cluster in the payload counts itself
/// and every element in it. The composer wrote the position instead, so in the Sprinkler build of
/// 2026-12-17 the field after a five-element cluster read that cluster's first element
/// (docs/cold-build-sprinkler-pc-oo-1.md §2.1). Read back from the block diagram heap, because the
/// reader names a field by its own type and shows the wrong one as right. SKIPS where the bundled
/// interpreter or the composer is missing.
/// </summary>
public sealed class ComposerEventPayloadClusterTests
{
    [Fact]
    public async Task A_field_after_a_cluster_is_numbered_past_the_clusters_elements()
    {
        var setup = AixmlComposer.Locate(out _);
        var bundle = PyLabview.Locate();
        if (setup is null || bundle is null) return;
        var skeleton = await File.ReadAllTextAsync(RepoTree.Path("scripts", "aixml-skeletons", "user-event-two-loops.xml"));
        var doc = skeleton
            .Replace("""<Constant _name="Tick" outputs="value:4201.value" type="bool" uid="4201" uid_parent="root" value="false"/>""",
                     """<Constant _name="Tick" outputs="value:4201.value" type="cluster{cluster{string.A,string.B}.Inner,bool.Last}" uid="4201" uid_parent="root" value="[[,],false]"/>""")
            .Replace("event data cluster:4218.x &gt;= y?", "event data cluster:4211.value")
            .Replace("""<Node _name="Event Data Node" fields="Source,Type,Time" outputs="Source:,Type:,Time:" uid="4244" uid_parent="4240"/>""",
                     """<Node _name="Event Data Node" fields="Inner,Last" outputs="Inner:,Last:4244.Last" uid="4244" uid_parent="4240"/>""")
            .Replace("""<Constant _name="Payload Placeholder" outputs="value:4280.value" type="bool" uid="4280" uid_parent="4240" value="false"/>""", "")
            .Replace("y:4280.value", "y:4244.Last");
        Assert.DoesNotContain("4280", doc);

        var dir = Path.Combine(Path.GetTempPath(), "payload-" + Guid.NewGuid().ToString("n")[..8]);
        Directory.CreateDirectory(Path.Combine(dir, "x"));
        try
        {
            var xml = Path.Combine(dir, "probe.xml");
            var vi = Path.Combine(dir, "Payload Probe.vi");
            await File.WriteAllTextAsync(xml, doc);
            var composed = await AixmlComposer.ComposeAsync(setup, xml, vi, [], 300, default);
            Assert.True(composed.Written, composed.Message);

            var extract = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy,
                ["-x", "-i", vi, "-m", Path.Combine(dir, "x", "p.xml")], 120, default);
            Assert.True(extract.ExitCode == 0, extract.StdErr);
            var heap = XElement.Load(Directory.GetFiles(Path.Combine(dir, "x"), "*_BDHb.xml").Single());
            var numbers = heap.Descendants().Where(e => (string?)e.Attribute("class") == "eventDataNode")
                .Select(n => n.Element("termList")!.Elements().Skip(1).Select(t => (string?)t.Element("dco")?.Element("i")).ToList())
                .ToList();

            // Source, Type, Time and the event's refnum are 0..3, Inner is 4 with A and B as 5 and 6
            Assert.Contains(numbers, n => n.SequenceEqual(["4", "7"]));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
