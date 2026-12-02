using System.Text.RegularExpressions;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The In Place Element Structure's Data Value Reference Read / Write Element pair on the
/// pylabview backend (2026-12-02). A user's agent could place the structure but not the DVR border
/// nodes: the composer refused `In Place ...` pairs it did not know, and the reader skipped the
/// pair with every wire through it. In the heap the pair is two decomposeDataValRefNodes joined by
/// a dataValRefPoserInterface, part cut from vi.lib's SFTP Read Packet.vi; every terminal is
/// called `value` and goes by position, as NI's export writes it. Measured in LabVIEW with
/// experiments/aixml-without-grpc/tests/t232 and t233 (a double and a cluster, written back and
/// read out of the reference after the write). SKIPS where the composer or pylabview is missing.
/// </summary>
public sealed class ComposerInPlaceDvrTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "inplacedvr-" + Guid.NewGuid().ToString("n")[..8]);

    public ComposerInPlaceDvrTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private const string Document = """
        <VI _name="Probe.vi" description="x">
          <Control _name="value" outputs="value:4200.value" type="double" uid="4200" uid_parent="root" value="0"/>
          <Control _name="offset" outputs="value:4205.value" type="double" uid="4205" uid_parent="root" value="0"/>
          <Node _name="New Data Value Reference" inputs="data value:4200.value" outputs="data value reference:4210.data value reference,error out:4210.error out" uid="4210" uid_parent="root"/>
          <Structure _name="In Place Element Structure" uid="4300" uid_parent="root">
            <Node _name="Data Value Reference Read / Write Element" inputs="value:4210.data value reference" outputs="value:4310.value,value:4310.error" uid="4310" uid_parent="4300"/>
            <Tunnel _id="In1" inputs="value:4205.value" outputs="value:4305.value" uid="4305" uid_parent="4300"/>
            <Node _name="Add" inputs="x:4310.value,y:4305.value" outputs="x+y:4320.x+y" uid="4320" uid_parent="4300"/>
            <Node _id="4310" _name="Data Value Reference Read / Write Element" inputs="value:4320.x+y" outputs="value:4330.value,value:4330.error" uid="4330" uid_parent="4300"/>
            <Tunnel _id="Out1" inputs="value:4310.error" outputs="value:4335.value" uid="4335" uid_parent="4300"/>
          </Structure>
          <Node _name="Merge Errors" inputs="error in:4210.error out,error in:4335.value,error in:4330.error" outputs="error out:4350.error out" uid="4350" uid_parent="root"/>
          <Node _name="Delete Data Value Reference" inputs="data value reference:4330.value,error in:4350.error out" outputs="data value:4360.data value,error out:4360.error out" uid="4360" uid_parent="root"/>
          <Indicator _name="value out" inputs="value:4360.data value" type="double" uid="4400" uid_parent="root" value="0"/>
          <Indicator _name="error out" inputs="value:4360.error out" type="cluster{bool.status,int32.code,string.source}" uid="4410" uid_parent="root" value="[false,0,]"/>
        </VI>
        """;

    private async Task<(AixmlComposer.Result Result, string Vi)?> ComposeAsync(string document)
    {
        var setup = AixmlComposer.Locate(out _);
        if (setup is null || PyLabview.Locate() is null) return null;
        var xml = Path.Combine(_dir, "probe.xml");
        var vi = Path.Combine(_dir, "Probe.vi");
        await File.WriteAllTextAsync(xml, document);
        return (await AixmlComposer.ComposeAsync(setup, xml, vi, [], 300, default), vi);
    }

    private async Task<(XElement Heap, string Main)> ExtractAsync(string vi)
    {
        var bundle = PyLabview.Locate()!;
        var x = Path.Combine(_dir, "x");
        Directory.CreateDirectory(x);
        var main = Path.Combine(x, "Probe.xml");
        var extract = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy, ["-x", "-i", vi, "-m", main], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);
        return (XElement.Load(Directory.GetFiles(x, "*_BDHb.xml").Single()), await File.ReadAllTextAsync(main));
    }

    private static string HeapTypeName(string main, XElement dco)
    {
        var id = Regex.Match(dco.Element("typeDesc")!.Value, @"\d+").Value;
        return Regex.Match(main, $@"Heap TypeID {id} = Consolidated TypeID \d+: (\w+)").Groups[1].Value;
    }

    private static string? Class(XElement e) => (string?)e.Attribute("class");

    private static string? Uid(XElement? e) => (string?)e?.Attribute("uid");

    [Fact]
    public async Task The_pair_is_two_data_value_reference_nodes_joined_by_their_poser()
    {
        var got = await ComposeAsync(Document);
        if (got is not { } g) return;
        Assert.True(g.Result.Written, g.Result.Message);

        var (heap, main) = await ExtractAsync(g.Vi);
        var structure = heap.Descendants("SL__arrayElement").Single(e => Class(e) == "decomposeRecomposeStructure");
        var poser = structure.Element("multiSegPipeFlange2Size")!.Elements().Single();
        Assert.Equal("dataValRefPoserInterface", Class(poser));

        var halves = structure.Descendants("SL__arrayElement").Where(e => Class(e) == "decomposeDataValRefNode").ToList();
        Assert.Equal(2, halves.Count);
        var (left, right) = (halves.Single(h => Uid(h) == Uid(poser.Element("multiSegPipeFlange1Depth"))),
                             halves.Single(h => Uid(h) == Uid(poser.Element("multiSegPipeFlange2Depth"))));
        Assert.All(halves, h => Assert.Equal(Uid(poser), Uid(h.Element("poser"))));

        XElement Dco(XElement half, string role) =>
            half.Descendants("dco").Single(d => Uid(d) == Uid(half.Element(role)));
        // the reference and the element are the composed types, the error the standard cluster
        foreach (var half in halves)
        {
            Assert.Equal("Refnum", HeapTypeName(main, Dco(half, "dataValRefDCO")));
            Assert.Equal("NumFloat64", HeapTypeName(main, Dco(half, "funcName")));
            Assert.Equal("Cluster", HeapTypeName(main, Dco(half, "errOut")));
        }
        // on the structure's edge: the left reference, the right reference and the right error;
        // the left error and both elements stay inside
        var onEdge = structure.Element("termList")!.Elements()
            .Select(t => Uid(t.Element("dco"))).ToHashSet();
        Assert.Contains(Uid(Dco(left, "dataValRefDCO")), onEdge);
        Assert.Contains(Uid(Dco(right, "dataValRefDCO")), onEdge);
        Assert.Contains(Uid(Dco(right, "errOut")), onEdge);
        Assert.DoesNotContain(Uid(Dco(left, "errOut")), onEdge);
        Assert.DoesNotContain(Uid(Dco(left, "funcName")), onEdge);
        Assert.DoesNotContain(Uid(Dco(right, "funcName")), onEdge);

        // every one of the pair's six terminals carries a wire
        var wired = heap.Descendants("SL__arrayElement").Where(e => Class(e) == "signal")
            .SelectMany(s => s.Element("termList")!.Elements()).Select(Uid).ToHashSet();
        var pairTerms = halves.SelectMany(h => h.Element("termList")!.Elements()).ToList();
        var outerOf = structure.Element("termList")!.Elements()
            .ToDictionary(t => Uid(t.Element("dco"))!, t => Uid(t));
        foreach (var t in pairTerms)
        {
            var dco = Uid(t.Element("dco"))!;
            Assert.True(wired.Contains(Uid(t)) || (outerOf.TryGetValue(dco, out var o) && wired.Contains(o)),
                        $"pair terminal {Uid(t)} carries no wire");
        }
    }

    [Fact]
    public async Task The_reader_gives_the_pair_back_as_NI_exports_it()
    {
        var got = await ComposeAsync(Document);
        if (got is not { } g) return;
        Assert.True(g.Result.Written, g.Result.Message);

        var setup = AixmlComposer.Locate(out _)!;
        var xml = Path.Combine(_dir, "read.xml");
        var read = await AixmlComposer.ReadAsync(setup, g.Vi, xml, 300, default);
        Assert.True(read.Written, read.Message);
        var text = await File.ReadAllTextAsync(xml);

        Assert.DoesNotContain("not read", text);
        var nodes = XElement.Parse(Regex.Replace(text, @"<\?lvmcp[^>]*\?>", ""))
            .Descendants("Node").Where(n => (string?)n.Attribute("_name") == "Data Value Reference Read / Write Element").ToList();
        Assert.Equal(2, nodes.Count);
        var left = nodes.Single(n => n.Attribute("_id") is null);
        var right = nodes.Single(n => n.Attribute("_id") is not null);
        Assert.Equal((string?)left.Attribute("uid"), (string?)right.Attribute("_id"));
        Assert.Equal("value:4210.data value reference", (string?)left.Attribute("inputs"));
        Assert.Matches(@"^value:4310\.value,value:\S+$", (string?)left.Attribute("outputs"));
        Assert.Equal("value:4320.x+y", (string?)right.Attribute("inputs"));
        Assert.Matches(@"^value:4330\.value,value:\S+$", (string?)right.Attribute("outputs"));
    }

    /// <summary>
    /// A DVR of a CLASS (Counter.lvclass:Bump.vi in C:\temp\Gaps2Demo, 2026-12-02): composed with
    /// class= it ran, but the reader named no class for `ref{DataValue}{ref{UDClassInst}}`, so the
    /// VI's own export could not be composed again ("a class object needs its class named").
    /// </summary>
    [Fact]
    public async Task The_reader_names_the_class_inside_a_data_value_reference()
    {
        var src = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "classprop", "Motor");
        Directory.CreateDirectory(Path.Combine(_dir, "Motor"));
        foreach (var f in Directory.EnumerateFiles(src))
            File.Copy(f, Path.Combine(_dir, "Motor", Path.GetFileName(f)));
        var cls = Path.Combine(_dir, "Motor", "Motor.lvclass").Replace("\\", "\\5C");
        var got = await ComposeAsync($"""
            <VI _name="Probe.vi" description="x">
              <Control _name="motor ref" class="{cls}" outputs="value:4200.value" type="ref{"{"}DataValue{"}"}{"{"}ref{"{"}UDClassInst{"}"}{"}"}" uid="4200" uid_parent="root" value=""/>
              <Indicator _name="motor ref out" class="{cls}" inputs="value:4200.value" type="ref{"{"}DataValue{"}"}{"{"}ref{"{"}UDClassInst{"}"}{"}"}" uid="4400" uid_parent="root" value=""/>
            </VI>
            """);
        if (got is not { } g) return;
        Assert.True(g.Result.Written, g.Result.Message);

        var setup = AixmlComposer.Locate(out _)!;
        var xml = Path.Combine(_dir, "read.xml");
        var read = await AixmlComposer.ReadAsync(setup, g.Vi, xml, 300, default);
        Assert.True(read.Written, read.Message);
        var text = await File.ReadAllTextAsync(xml);
        Assert.Contains("<?lvmcp classes uid=\"4200\" names=\"Motor.lvclass\"?>", text);
        Assert.Contains("<?lvmcp classes uid=\"4400\" names=\"Motor.lvclass\"?>", text);
    }

    [Fact]
    public async Task A_wire_that_is_no_data_value_reference_is_refused_by_name()
    {
        var got = await ComposeAsync(Document.Replace("inputs=\"value:4210.data value reference\"", "inputs=\"value:4200.value\""));
        if (got is not { } g) return;
        Assert.False(g.Result.Written);
        Assert.Contains("needs a data value reference", g.Result.Message);
    }
}
