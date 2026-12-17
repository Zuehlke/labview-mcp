using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// An array inside the element cluster of an array is an ARRAY object (indArr) holding an element
/// of its own type, on the panel and in a constant. Until 2026-12-17 it came out as a String
/// object carrying the array's type: VI Server answered Class Name "String", and To More Specific
/// Class to LV.Array was Error 1057 (issue #257). The shape is NI's own, read off 1D Explorer.vi
/// and Modal Analysis of a Plate.vi (docs/aixml-backends.md).
/// SKIPS where the bundled interpreter or the composer is missing.
/// </summary>
public sealed class ComposerNestedArrayTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nestarr-" + Guid.NewGuid().ToString("n")[..8]);

    public ComposerNestedArrayTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private const string Type =
        "array{cluster{double.x,array{double}.Temps,array{string}.Names,array.2{double}.Matrix," +
        "array{cluster{int32.Id,array{bool}.Flags}}.Entries}}";

    private const string Document = $"""
        <VI _name="nested.vi" description="Arrays inside an array of clusters">
          <Control _name="data" type="{Type}" uid="4200" uid_parent="root" value="" outputs="value:4200.value"/>
          <Indicator _name="from control" type="{Type}" uid="4201" uid_parent="root" value="" inputs="value:4200.value"/>
          <Constant _name="const" type="{Type}" uid="4202" uid_parent="root" value="[]" outputs="value:4202.value"/>
          <Indicator _name="from constant" type="{Type}" uid="4203" uid_parent="root" value="" inputs="value:4202.value"/>
        </VI>
        """;

    // fields of the outer element cluster, then of the one nested in Entries
    private static readonly string[] Expected =
    [
        "stdNum", "indArr/1/stdNum", "indArr/1/stdString", "indArr/2/stdNum", "indArr/1/stdClust",
        "stdNum", "indArr/1/stdBool",
    ];

    [Fact]
    public async Task An_array_in_an_array_element_cluster_is_an_array_object()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        var xml = Path.Combine(_dir, "nested.xml");
        var vi = Path.Combine(_dir, "nested.vi");
        await File.WriteAllTextAsync(xml, Document);
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            ["--parts", setup.PartsDirectory, xml, vi], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        var back = Path.Combine(_dir, "x", "a.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(back)!);
        var extract = await PyLabview.RunAsync(setup.Bundle, setup.Bundle.ReadRsrcPy, ["-x", "-i", vi, "-m", back], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);

        var panel = OuterArrays(Path.Combine(_dir, "x", "a_FPHb.xml"));
        Assert.Equal(3, panel.Count);
        Assert.All(panel, a => Assert.Equal(Expected, Fields(a)));

        var constant = Assert.Single(OuterArrays(Path.Combine(_dir, "x", "a_BDHb.xml")));
        Assert.Equal(Expected, Fields(constant));
    }

    /// <summary>A cluster inside another panel object carries the negated place it has in its frame
    /// as docBounds; left at the part donor's, LabVIEW drew it empty (2026-12-17). An array's
    /// element carries it exactly, so its fields are checked to lie inside its pane too.</summary>
    [Fact]
    public async Task A_cluster_in_an_array_on_the_panel_holds_its_fields_where_it_sits()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        const string type = "cluster{bool.Head,array{cluster{double.x,array{cluster{string.k}}.Inner}}.Rows}";
        var xml = Path.Combine(_dir, "frames.xml");
        var vi = Path.Combine(_dir, "frames.vi");
        await File.WriteAllTextAsync(xml, $"""
            <VI _name="frames.vi" description="Element frames">
              <Control _name="plain" type="array{"{"}cluster{"{"}double.x,string.s{"}"}{"}"}" uid="4200" uid_parent="root" value="" outputs="value:4200.value"/>
              <Control _name="nested" type="{type}" uid="4201" uid_parent="root" value="" outputs="value:4201.value"/>
            </VI>
            """);
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            ["--parts", setup.PartsDirectory, xml, vi], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        var back = Path.Combine(_dir, "f", "a.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(back)!);
        var extract = await PyLabview.RunAsync(setup.Bundle, setup.Bundle.ReadRsrcPy, ["-x", "-i", vi, "-m", back], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);

        var elements = XElement.Load(Path.Combine(_dir, "f", "a_FPHb.xml")).Descendants()
            .Where(e => Is(e, "stdClust") && Is(e.Parent!, "indArr")).ToList();
        Assert.Equal(3, elements.Count);
        foreach (var e in elements)
        {
            var (top, left) = Frame(e);
            var doc = Rect(e.Element("paneHierarchy")!.Element("docBounds")!);
            Assert.Equal((-top, -left), (doc[0], doc[1]));
            // the array's frame stands 4 px round its element and ends the array's box: at the
            // donor's size the panel clean-up put `error in` on top of a tall array
            var own = Rect(e.Element("bounds")!);
            var frame = Rect(e.Parent!.Element("partsList")!.Elements()
                .Single(p => Is(p, "cosm") && p.Element("partID")!.Value == "9").Element("bounds")!);
            Assert.Equal((own[0] - 4, own[1] - 4, own[2] + 4, own[3] + 4), (frame[0], frame[1], frame[2], frame[3]));
            var box = Rect(e.Parent!.Element("bounds")!);
            Assert.Equal((frame[2], frame[3]), (box[2] - box[0], box[3] - box[1]));
            var pane = Rect(e.Element("paneHierarchy")!.Element("bounds")!);
            Assert.All(e.Element("paneHierarchy")!.Element("zPlaneList")!.Elements(), f =>
            {
                var b = Rect(f.Element("bounds")!);
                Assert.InRange(b[0] + top, 0, pane[2] - pane[0]);
                Assert.InRange(b[1] + left, 0, pane[3] - pane[1]);
            });
        }
    }

    private static (int Top, int Left) Frame(XElement cluster)
    {
        var own = Rect(cluster.Element("bounds")!);
        var (top, left) = (own[0], own[1]);
        if (Is(cluster.Parent!, "indArr"))
        {
            var array = Rect(cluster.Parent!.Element("bounds")!);
            (top, left) = (top + array[0], left + array[1]);
        }
        if (cluster.Ancestors().FirstOrDefault(a => Is(a, "stdClust")) is not { } outer) return (top, left);
        var (ot, ol) = Frame(outer);
        var pane = Rect(outer.Element("paneHierarchy")!.Element("bounds")!);
        return (top + ot + pane[0], left + ol + pane[1]);
    }

    private static int[] Rect(XElement bounds) =>
        bounds.Value.Trim('(', ')', ' ').Split(',').Select(s => int.Parse(s.Trim())).ToArray();

    private static bool Is(XElement e, string cls) => (string?)e.Attribute("class") == cls;

    private static List<XElement> OuterArrays(string heap) => XElement.Load(heap).Descendants()
        .Where(e => Is(e, "indArr") && !e.Ancestors().Any(a => Is(a, "indArr"))).ToList();

    /// <summary>The element cluster's fields in order, each as class, or class/rank/element class;
    /// a nested cluster array's own fields follow.</summary>
    private static List<string> Fields(XElement array)
    {
        var cluster = array.Element("ddo")!;
        Assert.True(Is(cluster, "stdClust"));
        var fields = cluster.Element("paneHierarchy")!.Element("zPlaneList")!.Elements().Reverse().ToList();
        var answer = fields.Select(f => Is(f, "indArr")
            ? $"indArr/{f.Element("arrayIndices")!.Elements().Count()}/{(string?)f.Element("ddo")!.Attribute("class")}"
            : (string)f.Attribute("class")!).ToList();
        foreach (var f in fields.Where(f => Is(f, "indArr") && Is(f.Element("ddo")!, "stdClust")))
            answer.AddRange(Fields(f));
        return answer;
    }
}
