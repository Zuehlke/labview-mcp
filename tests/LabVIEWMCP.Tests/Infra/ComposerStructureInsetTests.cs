using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A composed structure's content rectangle (contRect) keeps the inset LabVIEW writes for its
/// kind: an Event Structure 8 px on every side, a Case Structure 6. The composer wrote 6 for
/// both until 2026-12-14, so an event frame's Event Data Node, at x 8, stood 2 px inside the
/// frame instead of on its left border - LabVIEW drew it there, but after the VI was reopened it
/// could be dragged freely into the frame. Measured in the editor by the user on variants of
/// their own palette-made VI and of a composed one: every variant with the contRect 8 px in held
/// the node to the border (flags, dynamic terminals, InStBit13, uids, a taller structure each
/// changed nothing), the composed VI with only the contRect moved to 8 px held it too.
/// SKIPS where the bundled interpreter or the composer is missing.
/// </summary>
public sealed class ComposerStructureInsetTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "inset-" + Guid.NewGuid().ToString("n")[..8]);

    public ComposerStructureInsetTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private const string Document = """
        <VI _name="inset.vi" description="Structure insets">
          <Structure _name="Event Structure" uid="4200" uid_parent="root">
            <CaseFrame selector=" Timeout " uid="4201" uid_parent="4200">
              <Node _name="Event Data Node" uid="4202" uid_parent="4201" fields="Source,Type,Time" outputs="Source:,Type:,Time:" />
            </CaseFrame>
          </Structure>
          <Control _name="flag" outputs="value:4210.value" type="bool" uid="4210" uid_parent="root"/>
          <Structure _name="Case Structure" selectin="4210.value" uid="4211" uid_parent="root">
            <CaseFrame selector="True" selectout="" uid="4212" uid_parent="4211"/>
            <CaseFrame selector="False" selectout="" uid="4213" uid_parent="4211"/>
          </Structure>
        </VI>
        """;

    [Fact]
    public async Task An_event_structure_is_inset_8_px_and_its_data_node_stands_on_the_border()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        var xml = Path.Combine(_dir, "inset.xml");
        var vi = Path.Combine(_dir, "inset.vi");
        await File.WriteAllTextAsync(xml, Document);
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            ["--parts", setup.PartsDirectory, xml, vi], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        var back = Path.Combine(_dir, "x", "a.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(back)!);
        var extract = await PyLabview.RunAsync(setup.Bundle, setup.Bundle.ReadRsrcPy, ["-x", "-i", vi, "-m", back], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);
        var heap = XElement.Load(Path.Combine(_dir, "x", "a_BDHb.xml"));

        var ev = heap.Descendants().Single(e => (string?)e.Attribute("class") == "eventStruct");
        Assert.Equal((8, 8, 8, 8), Inset(ev));
        var node = ev.Descendants().Single(e => (string?)e.Attribute("class") == "eventDataNode");
        // a frame's positions count from the structure's top-left: on the border is x = the inset
        Assert.Equal(8, Rect(node.Element("bounds")!.Value)[1]);

        var cs = heap.Descendants().Single(e => (string?)e.Attribute("class") == "select");
        Assert.Equal((6, 6, 6, 6), Inset(cs));
    }

    private static (int, int, int, int) Inset(XElement s)
    {
        var b = Rect(s.Element("bounds")!.Value);
        var c = Rect(s.Element("contRect")!.Value);
        return (c[0] - b[0], c[1] - b[1], b[2] - c[2], b[3] - c[3]);
    }

    private static int[] Rect(string bounds) =>
        bounds.Trim('(', ')', ' ').Split(',').Select(s => int.Parse(s.Trim())).ToArray();
}
