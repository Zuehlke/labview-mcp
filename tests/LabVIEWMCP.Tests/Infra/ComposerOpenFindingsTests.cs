using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// What the open findings of issues #319 to #323 turned out to be: elements the composer refused, a type a case tunnel
/// narrowed, and the boxes LabVIEW 2026 logged as <c>Insane ... {graphics}</c>. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerOpenFindingsTests
{
    private static async Task<(XElement Back, XElement Diagram, XElement Panel)?> RoundTripAsync(TempTree tree, string source)
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return null;
        string vi = tree.PathOf("Out.vi"), back = tree.PathOf("back.xml"), heaps = tree.PathOf("heaps");
        async Task Run(string script, params string[] args)
        {
            var run = await PyLabview.RunAsync(setup.Bundle, script, args, 300, default);
            Assert.True(run.ExitCode == 0, run.StdErr);
        }
        string composer = Path.Combine(setup.ComposerDirectory, "aixml2vi.py"), reader = Path.Combine(setup.ComposerDirectory, "vi2aixml.py");
        var xml = tree.PathOf("probe.xml");
        if (source.StartsWith('<')) await File.WriteAllTextAsync(xml, source); else await Run(reader, source, xml);
        await Run(composer, [xml, vi, .. source.StartsWith('<') ? Array.Empty<string>() : ["--search", Path.GetDirectoryName(source)!]]);
        await Run(reader, vi, back);
        Directory.CreateDirectory(heaps);
        await Run(setup.Bundle.ReadRsrcPy, "-x", "-i", vi, "-m", Path.Combine(heaps, "Out.xml"));
        XElement Heap(string kind) => XDocument.Load(Directory.GetFiles(heaps, $"*{kind}*.xml").Single()).Root!;
        return (XDocument.Load(back).Root!, Heap("BDHb"), Heap("FPHb"));
    }

    private static int[] Numbers(string? text) => [.. text!.Trim().Trim('(', ')').Split(',').Select(n => int.Parse(n))];

    private static int[] Box(XElement e) => Numbers(e.Element("bounds")!.Value);

    private static int[] Part(XElement o, string id) =>
        Box(o.Element("partsList")!.Elements().First(p => p.Element("partID")?.Value.Trim() == id && p.Element("bounds") is not null));

    private static IEnumerable<XElement> Arrays(XElement heap) =>
        heap.Descendants().Where(e => e.Attribute("class")?.Value == "indArr" && e.Element("ddo") is not null);

    [Fact]
    public async Task Elements_without_a_wire_or_a_field_are_composed()
    {
        using var tree = new TempTree("lvmcp-findings-");
        if (await RoundTripAsync(tree, """
            <VI _name="Probe.vi" description="Nothing filled in yet.">
              <Control _name="later" type="cluster{}" value="[]" uid="4201" uid_parent="root" outputs="value:"/>
              <Constant _name="log" type="ref{DataLog}{uint32.Numeric}" value="" uid="4202" uid_parent="root" outputs="value:"/>
              <Node _name="Build Array" uid="4203" uid_parent="root" inputs="element:" outputs="appended array:"/>
              <Node _name="Open Python Session" uid="4204" uid_parent="root" inputs="python version:4205.v,python path:,error in (no error):" outputs="session out:4204.s,error out:"/>
              <Constant type="string" uid="4205" uid_parent="root" value="3.10" outputs="value:4205.v"/>
              <Constant type="path" uid="4206" uid_parent="root" value="a.py" outputs="value:4206.v"/>
              <Node _name="Python Node" uid="4207" uid_parent="root" inputs="session in:4204.s,module path:4206.v,function name:4205.v,error in (no error):,return type:" outputs="session out:,error out:,return value:"/>
            </VI>
            """) is not { } r) return;
        Assert.Equal("cluster{}", r.Back.Element("Control")!.Attribute("type")!.Value);
        Assert.Contains(r.Back.Elements("Constant"), c => c.Attribute("type")!.Value == "ref{DataLog}{uint32.Numeric}");
        Assert.Equal(["Build Array", "Open Python Session", "Python Node"], r.Back.Elements("Node").Select(n => n.Attribute("_name")!.Value).Order());
    }

    [Theory]
    [InlineData("b,s", "{LV.Control}")]
    [InlineData("b,b", "{LV.Boolean}")]
    public async Task A_case_that_answers_references_to_different_controls_answers_their_common_class(string pair, string type)
    {
        using var tree = new TempTree("lvmcp-findings-");
        var names = pair.Split(',');
        if (await RoundTripAsync(tree, $"""
            <VI _name="Probe.vi" description="One of two controls.">
              <Control _name="b" type="bool" uid="4201" uid_parent="root" value="false" outputs="value:4201.v"/>
              <Control _name="s" type="string" uid="4202" uid_parent="root" value="" outputs="value:"/>
              <Structure _name="Case Structure" selectin="4201.v" uid="4210" uid_parent="root">
                <CaseFrame selector="True" uid="4211" uid_parent="4210">
                  <Node _name="VI Server Reference" element="{names[0]}" uid="4212" uid_parent="4211" outputs="{names[0]}:4212.r"/>
                  <Tunnel _id="Out1" uid="4213" uid_parent="4211" inputs="value:4212.r"/>
                </CaseFrame>
                <CaseFrame selector="False" uid="4214" uid_parent="4210">
                  <Node _name="VI Server Reference" element="{names[1]}" uid="4215" uid_parent="4214" outputs="{names[1]}:4215.r"/>
                  <Tunnel _id="Out1" uid="4216" uid_parent="4214" inputs="value:4215.r"/>
                </CaseFrame>
                <Tunnel _id="Out1" uid="4217" uid_parent="4210" outputs="value:4217.v"/>
              </Structure>
              <Node _name="Property Node" fields="write+Visible" type="{type}" uid="4220" uid_parent="root" inputs="reference:4217.v,error in (no error):,Visible:4201.v" outputs="reference out:,error out:"/>
            </VI>
            """) is not { } r) return;
        Assert.Equal(type, r.Back.Elements("Node").Single(n => n.Attribute("_name")!.Value == "Property Node").Attribute("type")!.Value);
    }

    /// <summary>A 57 px array in a cluster constant had a box of 71 px: the donor's rest, where LabVIEW ends it with the frame -
    /// or with the two rows of a 2D array's index display.</summary>
    [Theory]
    [InlineData("array{cluster{double.Slope,double.Offset}}")]
    [InlineData("array.2{string}")]
    public async Task An_array_in_a_cluster_constant_ends_with_its_parts(string type)
    {
        using var tree = new TempTree("lvmcp-findings-");
        if (await RoundTripAsync(tree, $$"""
            <VI _name="Probe.vi" description="A cluster constant.">
              <Constant _name="c" type="cluster{uint16.kind,{{type}}.cal,path.base}" value="[0,[],]" uid="4201" uid_parent="root" outputs="value:"/>
            </VI>
            """) is not { } r) return;
        var array = Arrays(r.Diagram).Single();
        int[] box = Box(array), frame = Part(array, "9"), index = Part(array, "30");
        Assert.Equal((Math.Max(frame[2], index[2]), frame[3]), (box[2] - box[0], box[3] - box[1]));
    }

    /// <summary>Shown as an icon the outer cluster has no label beside it, so its fields start at docBounds; the cluster inside the
    /// refnum counts the refnum's own place (61 of 61 in NI's files). Off by either, an array further in was insane.</summary>
    [Fact]
    public async Task A_cluster_in_a_refnum_of_a_cluster_constant_lies_where_the_refnum_does()
    {
        using var tree = new TempTree("lvmcp-findings-");
        if (await RoundTripAsync(tree, """
            <VI _name="Probe.vi" description="A refnum in a cluster constant.">
              <Constant _name="A long name" type="cluster{ref{Notifier}{cluster{double.a,array{int32}.list}}.reply,bool.wait}" value="[,false]" labelVisible="true" uid="4201" uid_parent="root" outputs="value:"/>
            </VI>
            """) is not { } r) return;
        static int[] Doc(XElement cluster) => Numbers(cluster.Element("paneHierarchy")!.Element("docBounds")!.Value);
        var refnum = r.Diagram.Descendants().Single(e => e.Attribute("class")?.Value == "stdRefNum");
        var outer = refnum.Ancestors().First(e => e.Attribute("class")?.Value == "stdClust");
        var inner = refnum.Descendants().First(e => e.Attribute("class")?.Value == "stdClust");
        Assert.Equal(Doc(outer)[..2], refnum.Parent!.Elements().Select(Box).Aggregate((a, b) => [Math.Min(a[0], b[0]), Math.Min(a[1], b[1])])[..2]);
        var pane = Box(outer.Element("paneHierarchy")!);
        Assert.Equal([.. new[] { 0, 1 }.Select(i => -(Box(refnum)[i] - Doc(outer)[i] + pane[i] + Box(inner)[i]))], Doc(inner)[..2]);
    }

    /// <summary>LabVIEW 2026 logged <c>Insane Type Definition {graphics}</c> for these at every load: the element of an array lay
    /// where the label had been before the typedef took it, and the holder was wider than what it holds.</summary>
    [Theory]
    [InlineData(@"Strings\Unflatten From JSON.vi")]
    [InlineData(@"Mathematics\Linear Algebra\Matrix to a Power.vi")]
    public async Task An_array_typedef_on_the_panel_holds_its_element_in_its_cell(string name)
    {
        if (ShippingExamples.Find(name) is not { } example) return;
        using var tree = new TempTree("lvmcp-findings-");
        if (await RoundTripAsync(tree, example) is not { } r) return;
        var bound = Arrays(r.Panel).Where(a => a.Element("partID")?.Value.Trim() == "8010").ToList();
        Assert.NotEmpty(bound);
        foreach (var array in bound)
        {
            Assert.Equal(Part(array, "28")[..2], Box(array.Element("ddo")!)[..2]);
            var holder = array.Ancestors().First(e => e.Attribute("class")?.Value == "typeDef");
            var box = Box(holder);
            Assert.Equal(Math.Max(Part(array, "9")[3], Part(holder, "16")[3]), box[3] - box[1]);
        }
    }

    /// <summary>The pane of the call spells a channel as the bare queue refnum, and LabVIEW answered "two terminals of
    /// different types": the typedefs in it are named by ctlInside= since 2026-12-28. Without them the VI is refused.</summary>
    [Fact]
    public async Task A_channel_on_the_pane_of_call_by_reference_needs_its_typedefs_named()
    {
        if (ShippingExamples.Find(@"Channels\Basics\Channel Basics Lesson 5.vi") is not { } example) return;
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("lvmcp-findings-");
        string xml = tree.PathOf("probe.xml"), vi = tree.PathOf("Out.vi");
        var read = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"), [example, xml], 300, default);
        Assert.True(read.ExitCode == 0, read.StdErr);
        var given = await File.ReadAllTextAsync(xml);
        await File.WriteAllTextAsync(xml, System.Text.RegularExpressions.Regex.Replace(given, @"(<Node _name=""Call By Reference""[^>]*?) ctlInside=""[^""]*""", "$1"));
        Assert.NotEqual(given, await File.ReadAllTextAsync(xml));
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            [xml, vi, "--search", Path.GetDirectoryName(example)!], 300, default);
        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("UNSUPPORTED", run.StdOut + run.StdErr);
        Assert.False(File.Exists(vi));
    }

    /// <summary>The Y array inside a waveform constant is anchored from the cluster's first field, and that field lies at the
    /// cluster's negated place on the diagram - as in NI's file, whose pair is (-28, -68) as well.</summary>
    [Fact]
    public async Task A_waveform_constant_moves_its_inner_cluster_along()
    {
        using var tree = new TempTree("lvmcp-findings-");
        if (await RoundTripAsync(tree, """
            <VI _name="Probe.vi" description="A waveform constant.">
              <Constant _name="w" type="doublewaveform" value="" uid="4201" uid_parent="root" outputs="value:"/>
            </VI>
            """) is not { } r) return;
        var array = Arrays(r.Diagram).Single();
        Assert.Equal([-28, -68], Numbers(array.Element("nRC")!.Value));
        var cluster = array.Ancestors().First(e => e.Attribute("class")?.Value == "stdClust");
        var waveform = cluster.Ancestors().First(e => e.Attribute("class")?.Value == "stdMeasureData");
        var first = array.Parent!.Elements().Select(Box).ToList();
        Assert.Equal(-(Box(waveform)[0] + Box(cluster)[0]), first.Min(b => b[0]));
        Assert.Equal(-(Box(waveform)[1] + Box(cluster)[1]), first.Min(b => b[1]));
    }
}
