using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Free texts, lines and boxes of a front panel, and the places of the controls among them, survive an export
/// and a composition; until 2026-12-25 they were gone without a word (794 of the 1607 VIs of NI's LabVIEW 2026
/// examples have a free text). A TAB CONTROL is composed since 2026-12-29 (AIXML2VI_TABS=0: as its enum): LabVIEW ended on two
/// copies of 2026-12-25 and hung on others, until their faults were found. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerPanelObjectsTests
{
    private const string Controls = """
        <Control _name="a" type="double" uid="4201" uid_parent="root" value="0" outputs="value:4201.v"/>
        <Indicator _name="b" type="double" uid="4202" uid_parent="root" value="0" inputs="value:4201.v"/>
        <Control _name="new" type="bool" uid="4203" uid_parent="root" value="false" outputs="value:"/>
        """;

    private const string TabControl = """
        <Control _name="Tab" type="uint32{One,Two}" uid="4210" uid_parent="root" value="1" outputs="value:"/>
        """;

    private const string TabTrailers = """
        <?lvmcp place at="4210:125,40,h"?>
        <?lvmcp place page="4210:0" at="4201:60,20"?>
        <?lvmcp place page="4210:1" at="4202:70,30"?>
        <?lvmcp paneltext page="4210:1" z="0" bounds="90,20,106,120" text="on two"?>
        <?lvmcp tab uid="4210" size="200,300" look="3332"?>
        """;

    /// <summary>Runs a script of the composer, with AIXML2VI_TABS=0 for its own process only when asked.</summary>
    private static async Task RunAsync(TempTree tree, string script, bool tabs, params string[] args)
    {
        var setup = AixmlComposer.Locate(out _)!;
        var path = Path.Combine(setup.ComposerDirectory, script);
        if (!tabs)
        {
            var shim = tree.PathOf("without_tabs.py");
            await File.WriteAllTextAsync(shim,
                "import os, runpy, sys\nos.environ['AIXML2VI_TABS'] = '0'\nsys.argv = sys.argv[1:]\n" +
                "try:\n    runpy.run_path(sys.argv[0], run_name='__main__')\nfinally:\n    del os.environ['AIXML2VI_TABS']\n");
            args = [path, .. args];
            path = shim;
        }
        var run = await PyLabview.RunAsync(setup.Bundle, path, args, 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
    }

    // an authored window, as nearly every NI export has one: its pane starts at (0, 0)
    private const string Window = "<?lvmcp window left=\"100\" top=\"100\" width=\"600\" height=\"400\"?>\n";

    /// <summary>The front panel composed of a document, and the document read back.</summary>
    private static async Task<(XDocument Panel, string Read)?> ComposeAsync(string elements, string trailers, bool tabs = true)
    {
        if (AixmlComposer.Locate(out _) is null) return null;
        using var tree = new TempTree("lvmcp-panel-");
        var (xml, vi, back, bundle) = (tree.PathOf("p.xml"), tree.PathOf("Probe.vi"), tree.PathOf("back.xml"), tree.PathOf("bundle"));
        await File.WriteAllTextAsync(xml, $"<VI _name=\"Probe.vi\" description=\"Probe.\">\n{elements}\n</VI>\n{trailers}");
        await RunAsync(tree, "aixml2vi.py", tabs, xml, vi, "--keep", bundle);
        await RunAsync(tree, "vi2aixml.py", tabs, vi, back);
        return (XDocument.Load(Path.Combine(bundle, "Probe_FPHb.xml")), await File.ReadAllTextAsync(back));
    }

    private static string? Class(XElement e) => e.Attribute("class")?.Value;

    /// <summary>A list that counts more objects than it holds has null entries, and LabVIEW ends on those.</summary>
    private static void AssertCounted(XDocument panel) =>
        Assert.All(panel.Descendants("zPlaneList"), z => Assert.Equal(z.Elements().Count().ToString(), z.Attribute("elements")?.Value));

    private static XElement[] OnPanel(XDocument panel) =>
        [.. panel.Root!.Element("root")!.Element("paneHierarchy")!.Element("zPlaneList")!.Elements()];

    [Fact]
    public async Task A_free_text_and_a_box_are_composed_where_they_were_and_read_back()
    {
        if (await ComposeAsync(Controls, Window + """
            <?lvmcp place at="4201:100,40 4202:100,240,h"?>
            <?lvmcp paneltext z="0" bounds="10,20,60,400" segments="[[&quot;Overview&quot;, &quot;bold&quot;], [&quot;: a &lt; \u00fc\\nsecond line&quot;, &quot;&quot;]]"?>
            <?lvmcp paneltext z="2" bounds="95,180,130,200" text="+" style="size:36"?>
            <?lvmcp panelshape z="4" bounds="80,10,140,420" image="-303" flags="1" colours=",00B3B3B3"?>
            """) is not { } vi) return;
        AssertCounted(vi.Panel);
        var objects = OnPanel(vi.Panel);
        // front to back: the control the edit added, then the text, a, the plus sign, b and the box behind
        Assert.Equal(["fPDCO", "label", "fPDCO", "label", "fPDCO", "cosm"], objects.Select(Class));
        Assert.Equal("(10, 20, 60, 400)", objects[1].Element("bounds")!.Value);
        Assert.StartsWith("\"Overview: a", objects[1].Element("textRec")!.Element("text")!.Value);
        Assert.Contains("<?lvmcp place at=\"4203:", vi.Read);
        Assert.Matches(" 4201:100,40,\\S* 4202:100,240,\\S*,h[ \"]", vi.Read);
        Assert.Contains("[&quot;Overview&quot;, &quot;bold&quot;], [&quot;: a &lt; ü\\\\nsecond line&quot;", vi.Read);
        Assert.Contains("text=\"+\" style=\"size:36\"", vi.Read);
        Assert.Contains("bounds=\"80,10,140,420\" image=\"-303\"", vi.Read);
        Assert.DoesNotContain("panel not carried", vi.Read);
        // the added control lies below everything
        Assert.True(int.Parse(objects[0].Element("ddo")!.Element("bounds")!.Value.Trim('(').Split(',')[0]) >= 140);
    }

    [Fact]
    public async Task A_text_that_begins_in_the_plain_style_has_a_scope_as_its_first_run()
    {
        // written as a leaf, the empty first run made the VI broken: Intensity Graph and Chart Data Types.vi, LabVIEW 2026
        if (await ComposeAsync(Controls, Window + """
            <?lvmcp paneltext z="0" bounds="10,20,60,400" segments="[[&quot;The &quot;, &quot;&quot;], [&quot;Graph&quot;, &quot;bold&quot;]]"?>
            """) is not { } vi) return;
        var run = OnPanel(vi.Panel).Single(o => Class(o) == "label").Descendants().First(e => Class(e) == "fontRun");
        Assert.False(run.HasElements);
        Assert.Equal("0", run.Attribute("ScopeInfo")?.Value);
    }

    [Fact]
    public async Task A_line_keeps_its_ends()
    {
        // without the picture that holds them the VI was broken: Weather Simulator.vi, LabVIEW 2026
        const string line = """
            bounds="80,10,83,311" image="-503" flags="1" colours="00B3B3B3,00B3B3B3" line="00021002:1,0,1,300"
            """;
        if (await ComposeAsync(Controls, Window + $"<?lvmcp panelshape z=\"0\" {line}?>") is not { } vi) return;
        Assert.Single(OnPanel(vi.Panel), o => Class(o) == "cosm" && o.Element("image")!.Element("ImageInternalsResID") is not null);
        Assert.Contains(line, vi.Read);
    }

    [Fact]
    public async Task A_line_without_its_ends_is_refused()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => ComposeAsync(Controls, Window +
            """<?lvmcp panelshape z="0" bounds="80,10,83,311" image="-503" flags="1"?>"""));
        Assert.Contains("needs line=", refused.Message);
    }

    [Fact]
    public async Task A_document_without_the_trailers_is_composed_as_before()
    {
        if (await ComposeAsync(Controls, "") is not { } vi) return;
        Assert.All(OnPanel(vi.Panel), o => Assert.Equal("fPDCO", Class(o)));
        Assert.DoesNotContain("lvmcp paneltext", vi.Read);
        Assert.Contains("<?lvmcp place at=", vi.Read);      // a panel's places and sizes are always read (issue #325)
    }

    [Fact]
    public async Task Switched_off_a_tab_control_is_its_enum_and_nothing_of_its_pages_is_strewn_over_the_panel()
    {
        if (await ComposeAsync(Controls + TabControl, Window + TabTrailers, tabs: false) is not { } vi) return;
        Assert.DoesNotContain(vi.Panel.Descendants(), e => Class(e) == "tabControl");
        Assert.All(OnPanel(vi.Panel), o => Assert.Equal("fPDCO", Class(o)));
        Assert.Contains("uint32{One,Two}", vi.Read);
    }

    [Fact]
    public async Task A_tab_control_has_its_pages_with_their_controls_and_texts()
    {
        if (await ComposeAsync(Controls + TabControl, Window + TabTrailers) is not { } vi) return;
        AssertCounted(vi.Panel);
        var tab = Assert.Single(vi.Panel.Descendants(), e => Class(e) == "tabControl");
        var pages = tab.Element("pageList")!.Elements().Select(p => p.Element("zPlaneList")!.Elements().Select(Class).ToArray()).ToArray();
        Assert.Equal(2, pages.Length);
        Assert.Equal(["fPDCO"], pages[0]);
        Assert.Equal(["label", "fPDCO"], pages[1]);
        Assert.Equal("(100, 40, 300, 340)", tab.Element("bounds")!.Value);
        Assert.Equal(["4F6E65", "54776F"], tab.Element("tabControlPageInfoArray")!.Elements().Select(p => p.Element("caption")!.Value));
        Assert.Contains("page=\"4210:1\" at=\"4202:70,30,", vi.Read);
        Assert.Contains("uint32{One,Two}", vi.Read);
        // the arrow buttons of the enum inside keep both of their pictures
        var ring = tab.Element("partsList")!.Elements().First(p => Class(p) == "stdRing");
        Assert.All(ring.Descendants("table").Where(t => t.Parent!.Element("partID")!.Value is "2" or "3"),
                   t => Assert.Equal(2, t.Elements().Count()));
    }

    /// <summary>The parts of the looks 3330, 3331 and of an indicator have a page chosen that their donor had: past the last
    /// page of the tab control made of them, LabVIEW 2026 never finished loading the VI (NI's Channel Basics Lesson 3.vi).</summary>
    [Theory]
    [InlineData("3330")]
    [InlineData("3331")]
    [InlineData("3332")]
    public async Task A_tab_control_has_no_page_chosen_that_it_lacks(string look)
    {
        if (await ComposeAsync(Controls + TabControl, Window + TabTrailers.Replace("look=\"3332\"", $"look=\"{look}\"")) is not { } vi) return;
        var row = vi.Panel.Descendants().Single(e => Class(e) == "tabArray");
        Assert.All(row.Element("partsList")!.Elements().Elements("index"), i => Assert.True(int.Parse(i.Value) < 2, i.Value));
    }

    /// <summary>An export of a VI without elements ended in <c>/&gt;</c>, and all that stands behind the VI was lost.</summary>
    [Fact]
    public async Task A_VI_with_nothing_but_a_text_keeps_it()
    {
        if (await ComposeAsync("", Window + "<?lvmcp paneltext z=\"0\" bounds=\"10,20,60,400\" text=\"Read me\"?>") is not { } vi) return;
        Assert.Contains("</VI>", vi.Read);
        Assert.Contains("text=\"Read me\"", vi.Read);
    }

    [Fact]
    public async Task An_NI_example_keeps_its_overview_and_its_tab_control()
    {
        if (AixmlComposer.Locate(out _) is null || ShippingExamples.Find(@"Numerics\Numeric Functions.vi") is not { } ni) return;
        using var tree = new TempTree("lvmcp-panel-");
        var (xml, vi, back) = (tree.PathOf("a.xml"), tree.PathOf("Numeric Functions.vi"), tree.PathOf("b.xml"));
        await RunAsync(tree, "vi2aixml.py", true, ni, xml);
        await RunAsync(tree, "aixml2vi.py", true, xml, vi);
        await RunAsync(tree, "vi2aixml.py", true, vi, back);
        static string Overview(string path) => File.ReadLines(path)
            .Single(l => l.StartsWith("<?lvmcp paneltext z=") && l.Contains("Overview")).Split(" bounds=")[1];
        Assert.Equal(Overview(xml), Overview(back));
        static string[] Pages(string path) => [.. File.ReadLines(path)
            .Where(l => l.StartsWith("<?lvmcp tab ") || l.StartsWith("<?lvmcp place page="))
            // the places, not the sizes: the matrix typedef on the third page snaps to whole rows and columns
            .Select(l => l.StartsWith("<?lvmcp tab ") ? l : System.Text.RegularExpressions.Regex.Replace(l, ",s\\d+x\\d+", ""))
            .Order(StringComparer.Ordinal)];
        Assert.NotEmpty(Pages(xml));
        Assert.Equal(Pages(xml), Pages(back));
    }

    [Theory]
    [InlineData(@"Collections\Map Collection - Word Counting.vi", 12)]
    [InlineData(@"Application Control\VI Server\To More Specific Class\To More Specific Class.vi", 11)]
    public async Task A_text_stands_where_the_panel_shows_it(string example, int top)
    {
        // these panes start at (46, 0), and the texts at -34 and -35: taken as they are, they were above the window
        if (AixmlComposer.Locate(out _) is null || ShippingExamples.Find(example) is not { } ni) return;
        using var tree = new TempTree("lvmcp-panel-");
        var xml = tree.PathOf("a.xml");
        await RunAsync(tree, "vi2aixml.py", false, ni, xml);
        Assert.Contains($"bounds=\"{top},", File.ReadLines(xml).Single(l => l.StartsWith("<?lvmcp paneltext") && l.Contains("Overview")));
    }

    [Fact]
    public async Task A_control_keeps_its_distance_from_the_texts()
    {
        // its bounds are the shown ones where a text counts from the pane's corner: it stood 46 px too low, under the line
        if (AixmlComposer.Locate(out _) is null ||
            ShippingExamples.Find(@"Connectivity\Web Services\Weather Monitor\Application\Weather Simulator.vi") is not { } ni) return;
        using var tree = new TempTree("lvmcp-panel-");
        var xml = tree.PathOf("a.xml");
        await RunAsync(tree, "vi2aixml.py", false, ni, xml);
        var read = await File.ReadAllTextAsync(xml);
        Assert.Contains("bounds=\"241,228,271,441\" text=\"Weather Data Simulator\"", read);
        Assert.Contains("bounds=\"412,180,415,481\"", read);
        Assert.Matches("<\\?lvmcp place at=\"[^\"]*:357,396,[^\"]*:300,180,", read);
    }
}
