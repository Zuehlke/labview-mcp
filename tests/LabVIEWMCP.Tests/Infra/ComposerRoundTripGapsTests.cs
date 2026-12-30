using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// What NI's LabVIEW 2026 examples lost, or were refused for, on the way VI -> AIXML -> VI (issues #320, #321, #325,
/// 2026-12-29). Every shape here was loaded, and the arrays' node run, in LabVIEW 2026. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerRoundTripGapsTests
{
    private sealed record Built(string Output, XDocument Panel, XDocument Diagram, string Read)
    {
        public XElement[] Elements => [.. XDocument.Parse(Read[..(Read.IndexOf("</VI>", StringComparison.Ordinal) + 5)]).Descendants()];
        public XElement Named(string name) => Elements.Single(e => (string?)e.Attribute("_name") == name);
        public XDocument? Main { get; init; }
    }

    private static async Task<Built?> ComposeAsync(string elements)
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return null;
        using var tree = new TempTree("lvmcp-gaps-");
        var (xml, vi, back, bundle) = (tree.PathOf("p.xml"), tree.PathOf("Probe.vi"), tree.PathOf("back.xml"), tree.PathOf("bundle"));
        await File.WriteAllTextAsync(xml, $"<VI _name=\"Probe.vi\" description=\"Probe.\">\n{elements}\n</VI>\n");
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            [xml, vi, "--keep", bundle], 300, default);
        Assert.True(run.ExitCode == 0, run.StdOut + run.StdErr);
        var read = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"), [vi, back], 300, default);
        Assert.True(read.ExitCode == 0, read.StdErr);
        return new(run.StdOut, XDocument.Load(Path.Combine(bundle, "Probe_FPHb.xml")),
            XDocument.Load(Path.Combine(bundle, "Probe_BDHb.xml")), await File.ReadAllTextAsync(back))
            { Main = XDocument.Load(Path.Combine(bundle, "Probe.xml")) };
    }

    /// <summary>A part names its font by a number into its DONOR's table; the same number is bold in the VI composed. Every
    /// graph said "Amplitud" and "Tim" in bold, and a classic Boolean lost the end of its label (2026-12-29).</summary>
    [Theory]
    [InlineData("bool", "look=\"Round LED (classic)\"", "false", "16", "1")]
    [InlineData("bool", "look=\"Round Stop Button\"", "false", "22", "1")]
    [InlineData("bool", "look=\"Checkbox (system)\"", "false", "16", "2")]
    [InlineData("array{double}", "style=\"graph21703\"", "[]", "94", "1")]
    public async Task A_parts_text_is_in_the_font_it_was_drawn_in(string type, string look, string value, string part, string font)
    {
        if (await ComposeAsync($$"""
            <Indicator _name="c" type="{{type}}" {{look}} uid="4201" uid_parent="root" value="{{value}}" inputs="value:"/>
            """) is not { } vi) return;
        var table = vi.Main!.Descendants("FTAB").Single().Element("Section")!;
        var fonts = table.Elements("Font").Skip(int.Parse((string?)table.Attribute("Prop3") ?? "0")).ToList();
        var runs = vi.Panel.Descendants().Where(e => e.Element("partID")?.Value == part && e.Element("textRec") is not null)
            .SelectMany(e => e.Descendants("fontid")).Select(e => fonts[int.Parse(e.Value)]).ToList();
        Assert.NotEmpty(runs);
        Assert.All(runs, f => Assert.Equal((font, "32768"), (f.Element("Name")!.Value, (string?)f.Attribute("Prop4"))));
    }

    /// <summary>A run whose font is the plain one has nothing in it, and LabVIEW 2026 loaded no panel with such a run
    /// written as an empty leaf ("Could not load front panel", NI's Register For Hotel.vi).</summary>
    [Fact]
    public async Task A_run_in_the_plain_font_is_no_empty_leaf()
    {
        if (await ComposeAsync("""
            <Control _name="m" type="map{string.key,set{string.element}.value}" uid="4201" uid_parent="root" value="0" outputs="value:"/>
            """) is not { } vi) return;
        var runs = vi.Panel.Descendants().Concat(vi.Diagram.Descendants()).Where(e => Class(e) == "fontRun" && !e.HasElements).ToList();
        Assert.NotEmpty(runs);
        Assert.All(runs, r => Assert.Equal("0", (string?)r.Attribute("ScopeInfo")));
    }

    /// <summary>Refused until 2026-12-29: a reference to a time stamp or waveform control (NI's Comparison Functions.vi).</summary>
    [Theory]
    [InlineData("timestamp")]
    [InlineData("doublewaveform")]
    public async Task A_control_of_measurement_data_has_a_reference(string type)
    {
        if (await ComposeAsync($$"""
            <Control _name="t" type="{{type}}" uid="4201" uid_parent="root" value="" outputs="value:"/>
            <Node _name="VI Server Reference" element="t" uid="4202" uid_parent="root" outputs="t:4202.t"/>
            <Node _name="Property Node" type="{LV.Control}" fields="read+Label.Text" uid="4203" uid_parent="root" inputs="reference:4202.t,error in (no error):" outputs="reference out:,error out:,Label.Text:4203.Label.Text"/>
            <Indicator _name="s" type="string" uid="4204" uid_parent="root" value="" inputs="value:4203.Label.Text"/>
            """) is not { } vi) return;
        Assert.Equal("t", (string?)vi.Named("VI Server Reference").Attribute("element"));
    }

    private static string? Class(XElement e) => (string?)e.Attribute("class");

    private static string[] Limits(Built vi) =>
        [.. vi.Panel.Descendants().Where(e => Class(e) == "stdNum" && e.Element("StdNumMin")?.Attribute("Format") is not null)
            .Select(e => e.Element("StdNumMin")!.Value + ".." + e.Element("StdNumMax")!.Value)];

    [Theory]
    [InlineData("fixed{+/-,32,16}", "0", "80000000..7FFFFFFF")]
    [InlineData("fixed{+/-,6,3}", "0", "E0..1F")]
    [InlineData("fixed{+,8,8}", "0", "00..00FF")]
    // these could not be written at all: the element kept a double's limits (NI's JSONtext LabVIEW Data Types.vi)
    [InlineData("array{fixed{+/-,32,16}}", "[]", "80000000..7FFFFFFF")]
    [InlineData("array{cluster{fixed{+/-,8,8}.f,int32.n}}", "[]", "80..7F")]
    public async Task A_fixed_point_numeric_has_the_limits_of_its_word_length(string type, string value, string limits)
    {
        if (await ComposeAsync($$"""
            <Control _name="a" type="{{type}}" uid="4201" uid_parent="root" value="{{value}}" outputs="value:"/>
            """) is not { } vi) return;
        Assert.Contains(limits, Limits(vi));
        Assert.Equal(type, (string?)vi.Named("a").Attribute("type"));
    }

    [Theory]
    [InlineData("disabled index (row):,index (col):4203.value", 0x210000, 0x400000)]
    [InlineData("index (row):4203.value,disabled index (col):", 0x200000, 0x410000)]
    public async Task Insert_Into_Array_puts_in_a_row_or_a_column_and_reads_back(string index, int row, int column)
    {
        // the reader called the disabled row index an OUTPUT, which the composer refused (NI's Excel - Write Table.vi)
        if (await ComposeAsync($$"""
            <Control _name="a" type="array.2{double}" uid="4201" uid_parent="root" value="[]" outputs="value:4201.value"/>
            <Control _name="s" type="array{double}" uid="4202" uid_parent="root" value="[]" outputs="value:4202.value"/>
            <Control _name="i" type="int32" uid="4203" uid_parent="root" value="1" outputs="value:4203.value"/>
            <Node _name="Insert Into Array" uid="4204" uid_parent="root" dimensions="2" inputs="array:4201.value,{{index}},new element/subarray:4202.value" outputs="output array:4204.output array"/>
            <Indicator _name="r" type="array.2{double}" uid="4205" uid_parent="root" value="[]" inputs="value:4204.output array"/>
            """) is not { } vi) return;
        var flags = vi.Diagram.Descendants().Where(e => Class(e) == "aInsDCO")
            .Select(e => int.Parse(e.Element("objFlags")!.Value)).Where(f => (f & 0x600000) != 0);
        Assert.Equal([row, column], flags);
        var node = vi.Named("Insert Into Array");
        var wired = index.Split(',').Select(i => i.Split(':')[0]);
        Assert.Equal(["array", .. wired, "new element/subarray"], ((string)node.Attribute("inputs")!).Split(',').Select(i => i.Split(':')[0]));
        Assert.StartsWith("output array:", (string?)node.Attribute("outputs"));
        Assert.DoesNotContain(",", (string?)node.Attribute("outputs"));
    }

    [Theory]
    [InlineData("extended", "1.5", "Silver Numeric Control")]
    [InlineData("complexdouble", "1+2i", "Silver Numeric Control")]
    // "Could not load front panel" while they were drawn around LabVIEW's own numeric (BLAS Examples)
    [InlineData("array{complexdouble}", "[]", "Silver Array")]
    [InlineData("array.2{double}", "[]", "Silver Array")]
    [InlineData("array.3{int32}", "[]", "Silver Array")]
    public async Task A_palettes_look_holds_for_wide_numerics_and_for_arrays_of_any_dimension(string type, string value, string palette)
    {
        if (await ComposeAsync($$"""
            <Control _name="a" type="{{type}}" palette="{{palette}}" uid="4201" uid_parent="root" value="{{value}}" outputs="value:"/>
            """) is not { } vi || vi.Output.Contains("no such palette control")) return;
        Assert.Equal(type, (string?)vi.Named("a").Attribute("type"));
        Assert.Equal(palette, (string?)vi.Named("a").Attribute("palette"));
    }

    [Theory]
    [InlineData("Silver Waveform Graph", "array.2{double}", "graph21703")]
    [InlineData("Silver Waveform Chart", "int32", "graph21717")]
    public async Task A_palettes_graph_takes_any_data_its_kind_takes(string palette, string type, string style)
    {
        if (await ComposeAsync($$"""
            <Indicator _name="g" type="{{type}}" palette="{{palette}}" style="{{style}}" uid="4201" uid_parent="root" value="{{(type[0] == 'a' ? "[]" : "0")}}" inputs="value:"/>
            """) is not { } vi || vi.Output.Contains("no such palette control")) return;
        Assert.Equal(palette, (string?)vi.Named("g").Attribute("palette"));
        Assert.Equal(type, (string?)vi.Named("g").Attribute("type"));
    }

    [Theory]
    [InlineData("hide=\"Plot Legend\"", true)]
    [InlineData("", false)]
    public async Task A_graphs_plot_legend_is_hidden_on_request_and_read_back(string attribute, bool hidden)
    {
        if (await ComposeAsync($$"""
            <Indicator _name="g" type="array{double}" style="graph21703" {{attribute}} uid="4201" uid_parent="root" value="[]" inputs="value:"/>
            """) is not { } vi) return;
        var legend = vi.Panel.Descendants().Single(e => Class(e) == "stdGraph").Element("partsList")!.Elements()
            .Single(p => p.Element("partID")?.Value == "8023");
        Assert.Equal(hidden, (int.Parse(legend.Element("objFlags")!.Value) & 8) != 0);
        Assert.Equal(hidden ? "Plot Legend" : null, (string?)vi.Named("g").Attribute("hide"));
    }

    [Theory]
    [InlineData("double", "look=\"Horizontal Pointer Slide (modern)\" limits=\"0,100,5\" scale=\"0,100,20,5\"")]
    [InlineData("double", "look=\"Tank (modern)\" scale=\"1,1000,10,1,log\" show=\"Digital Display\" hide=\"Scale\"")]
    [InlineData("double", "look=\"Gauge (modern)\" scale=\"-5,5,2.5,0.5\"")]
    [InlineData("int32", "limits=\"-3,7\"")]
    [InlineData("int32", "look=\"Horizontal Scrollbar\"")]
    [InlineData("array{int32}", "show=\"Vertical Scrollbar,Horizontal Scrollbar\" hide=\"Index Display\"")]
    [InlineData("array{double}", "style=\"graph21717\" show=\"Digital Display 2\"")]
    public async Task What_a_control_shows_and_allows_is_composed_and_read_back(string type, string attributes)
    {
        if (await ComposeAsync($$"""
            <Control _name="c" type="{{type}}" {{attributes}} uid="4201" uid_parent="root" value="{{(type[0] == 'a' ? "[]" : "1")}}" outputs="value:"/>
            """) is not { } vi) return;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(attributes, "(\\w+)=\"([^\"]*)\""))
            Assert.Equal((m.Groups[1].Value, m.Groups[2].Value), (m.Groups[1].Value, (string?)vi.Named("c").Attribute(m.Groups[1].Value)));
    }

    /// <summary>A round scale's centre is an absolute place: in the middle of a gauge, below a meter's body. Kept where
    /// the part was cut, a gauge had neither scale nor needle.</summary>
    [Theory]
    [InlineData("Gauge (modern)", 0)]
    [InlineData("Knob (modern)", 0)]
    [InlineData("Meter (modern)", 90)]
    public async Task A_round_scale_turns_about_its_own_control(string look, int below)
    {
        if (await ComposeAsync($$"""
            <Control _name="other" type="double" uid="4200" uid_parent="root" value="0" outputs="value:"/>
            <Control _name="c" type="double" look="{{look}}" uid="4201" uid_parent="root" value="1" outputs="value:"/>
            """) is not { } vi) return;
        var knob = vi.Panel.Descendants().Single(e => Class(e) == "stdKnob");
        int[] Bounds(System.Xml.Linq.XElement e) => e.Element("bounds")!.Value.Trim('(', ')').Split(',').Select(int.Parse).ToArray();
        var (place, body) = (Bounds(knob), Bounds(knob.Element("partsList")!.Elements().Single(p => p.Element("partID")?.Value == "8")));
        var centre = Convert.ToInt32(knob.Descendants("scaleCenter").Single().Value, 16);
        Assert.InRange((centre >> 16) - place[0] - (body[0] + body[2]) / 2, below - 2, below + 2);
        Assert.InRange((centre & 0xFFFF) - place[1] - (body[1] + body[3]) / 2, -3, 3);
    }

    /// <summary>With the class file out of reach the name on the terminal's type is all a reader has: 29 of NI's
    /// examples said <c>?</c> after an edit.</summary>
    [Fact]
    public async Task The_fields_of_an_In_Place_Element_carry_their_names()
    {
        if (await ComposeAsync("""
            <Control _name="c" type="cluster{double.gain,int32.count}" uid="4201" uid_parent="root" value="[1,2]" outputs="value:4201.value"/>
            <Structure _name="In Place Element Structure" uid="4210" uid_parent="root">
              <Node _name="Unbundle / Bundle Elements" uid="4211" uid_parent="4210" fields="count" inputs="input cluster:4201.value" outputs="count:4211.count"/>
              <Node _name="Unbundle / Bundle Elements" _id="4211" uid="4212" uid_parent="4210" inputs="count:4211.count" outputs="output cluster:4212.output cluster"/>
            </Structure>
            <Indicator _name="r" type="cluster{double.gain,int32.count}" uid="4202" uid_parent="root" value="[0,0]" inputs="value:4212.output cluster"/>
            """) is not { } vi) return;
        var fields = vi.Diagram.Descendants().Where(e => Class(e) == "decomposeClusterDCO" && e.Element("index") is not null).ToList();
        Assert.Equal(2, fields.Count);
        Assert.Contains("count:", (string?)vi.Elements.First(e => (string?)e.Attribute("uid") == "4211").Attribute("outputs"));
    }

    [Fact]
    public async Task An_array_whose_element_is_a_typedef_keeps_the_typedef_and_the_look()
    {
        var ctl = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "nested-typedef", "Mode.ctl").Replace(@"\", @"\5C");
        if (await ComposeAsync($$"""
            <Control _name="a" type="array{uint16{Off,Run,Pause}.Mode}" ctl="{{ctl}}" palette="Silver Array" uid="4201" uid_parent="root" value="[]" outputs="value:"/>
            """) is not { } vi) return;
        Assert.Equal(ctl, (string?)vi.Named("a").Attribute("ctl"), ignoreCase: true);
        Assert.Equal("array{uint16{Off,Run,Pause}.Mode}", (string?)vi.Named("a").Attribute("type"));
        if (!vi.Output.Contains("no such palette control"))
            Assert.Equal("Silver Array", (string?)vi.Named("a").Attribute("palette"));
    }

    /// <summary>LabVIEW keeps the inner object of an indexing tunnel when the indexing is switched off (42 of 168 in a
    /// sample of NI's examples), and the reader took each such tunnel for an indexing one.</summary>
    [Fact]
    public async Task A_loop_tunnel_that_no_longer_indexes_is_not_read_as_one_that_does()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("lvmcp-gaps-");
        var probe = tree.PathOf("probe.py");
        await File.WriteAllTextAsync(probe, """
            import sys, xml.etree.ElementTree as ET
            sys.path.insert(0, sys.argv[1])
            import vi2aixml
            num = ET.fromstring('<TypeDesc Type="NumFloat64"/>')
            arr = ET.fromstring('<TypeDesc Type="Array"><Dimension/><TypeDesc Type="NumFloat64"/></TypeDesc>')
            TUNNEL
            """.Replace("TUNNEL", """
            types = {}
            class R(vi2aixml.Reader):
                def __init__(self): pass
                def tid_tree(self, el, **k): return types.get(el.get("uid"))
            def dco(outer, inner):
                types.update({"1": outer, "2": inner})
                return ET.fromstring('<dco class="lpTun" uid="1"><typeDesc>TypeID(1)</typeDesc>'
                                     '<innerLpTunDCO class="innerLpTunDCO" uid="2"><typeDesc>TypeID(2)</typeDesc></innerLpTunDCO></dco>')
            print(bool(R()._tunnel_indexes(dco(arr, num))), bool(R()._tunnel_indexes(dco(arr, arr))))
            """));
        var run = await PyLabview.RunAsync(setup.Bundle, probe, [setup.ComposerDirectory], 60, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        Assert.Equal("True False", run.StdOut.Trim());
    }
}
