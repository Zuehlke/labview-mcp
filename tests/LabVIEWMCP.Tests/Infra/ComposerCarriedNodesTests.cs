using System.Text.RegularExpressions;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// What a VI lost, or was refused for, when it was read and composed again (issues #319, #321, #325; 2026-12-30): NI's
/// shipping examples read, composed and read back, and the part each is about compared. Every one of them also loaded
/// executable in LabVIEW 2026 when this was written. SKIPS without the bundled interpreter or the examples.
/// </summary>
public sealed class ComposerCarriedNodesTests
{
    private static async Task RunAsync(string script, params string[] args)
    {
        var setup = AixmlComposer.Locate(out _)!;
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, script), args, 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
    }

    private static async Task<(string First, string Second)?> RoundTripAsync(string example)
    {
        if (AixmlComposer.Locate(out _) is null || ShippingExamples.Find(example) is not { } ni) return null;
        using var tree = new TempTree("lvmcp-carried-");
        var (a, vi, b) = (tree.PathOf("a.xml"), tree.PathOf(Path.GetFileName(ni)), tree.PathOf("b.xml"));
        await RunAsync("vi2aixml.py", ni, a);
        await RunAsync("aixml2vi.py", a, vi, "--search", Path.GetDirectoryName(ni)!);
        await RunAsync("vi2aixml.py", vi, b);
        return (await File.ReadAllTextAsync(a), await File.ReadAllTextAsync(b));
    }

    private static string[] Matches(string text, string pattern) =>
        [.. Regex.Matches(text, pattern).Select(m => Regex.Replace(m.Value, "\\buid(_parent)?=\"\\d+\"", "uid")).Order(StringComparer.Ordinal)];

    [Theory]
    // a Shared Variable node, a State Diagram's transition, a Timed Loop: carried as they are
    [InlineData(@"Data Communication\Shared Variable\Shared Variable Client - Variable Nodes.vi", "<Node _name=\"Shared Variable\"")]
    [InlineData(@"State Diagram\Word Finder\Word Finder.vi", "_name=\"State Diagram Transition\"")]
    [InlineData(@"Scan Engine\Forcing.vi", "<Structure _name=\"Timed Loop\"")]
    // .NET Core, and callbacks: the class with the version its assembly really has
    [InlineData(@"Connectivity\Dot NET Core\Calling a .NET Core Assembly.vi", "<Node _name=\"Constructor Node\"")]
    [InlineData(@"Connectivity\Dot NET Core\support\Callback - DNCoreEventHappened.vi", "type=\"ref\\{DotNetCore\\}[^\"]*\"")]
    [InlineData(@"Connectivity\Dot NET\support\Callback - EventHappened.vi", "type=\"ref\\{DotNet\\}[^\"]*\"")]
    [InlineData(@"Connectivity\Excel\Excel - ActiveX Event Callback.vi", "<Node _name=\"Register Event Callback\"")]
    // a property the type library declares as a variable, on what a method returned
    [InlineData(@"Controls and Indicators\Graphs and Charts\Math Plots - 3D (ActiveX)\3D Curve Graph (ActiveX).vi", "fields=\"write\\+ColorMapStyle\"")]
    [InlineData(@"MATLAB Node\Cell Phone Towers\MATLAB - Cell Phone Towers.vi", "_name=\"Call MATLAB Function\"")]
    // digital data and waveforms with their values
    [InlineData(@"Controls and Indicators\Graphs and Charts\Digital Waveform Graph\Append Digital Data By Sample.vi", "type=\"digital[^>]* value=\"[^\"]*\"")]
    [InlineData(@"Controls and Indicators\Graphs and Charts\Mixed Signal Graph\Mixed Signal Graph.vi", "style=\"graph21721\"")]
    // a Web Browser's methods and events
    [InlineData(@"Controls and Indicators\Web Browser\Navigation History Methods.vi", "target=\"[^\"]*\" type=\"\\{LV\\.WebBrowser\\}\"")]
    // a listbox inside a typedef is a listbox, and its Double Click an event
    [InlineData(@"Design Patterns\Actor Framework\Classes\Coffee Shop\Actor Core.vi", "<\\?lvmcp fpclass [^>]*class=\"listbox\"")]
    // a Fuse chart of a cluster
    [InlineData(@"UTF-8\Multilingual User Interface\Multilingual Temperature Monitor.vi", "palette=\"Fuse Waveform Chart\" style=\"graph3501\"")]
    // texts inside a cluster, units inside a map
    [InlineData(@"control\fuzzy\Car Parking\FuzzyEx Car Backward Parking.vi", "<\\?lvmcp paneltext inside=[^>]*>")]
    [InlineData(@"Collections\Map Collection - Comparing Test Results.vi", "<\\?lvmcp innerunit [^>]*>")]
    public async Task An_NI_example_keeps_it(string example, string pattern)
    {
        if (await RoundTripAsync(example) is not { } got) return;
        Assert.NotEmpty(Matches(got.First, pattern));
        Assert.Equal(Matches(got.First, pattern), Matches(got.Second, pattern));
        Assert.DoesNotContain("LOST STRUCTURE", got.Second);
    }

    /// <summary>A document composed and read back, and the front panel's and the diagram's heap.</summary>
    private static async Task<(XDocument Panel, XDocument Diagram, string Read)?> ComposeAsync(string elements, string trailers = "")
    {
        if (AixmlComposer.Locate(out _) is null) return null;
        using var tree = new TempTree("lvmcp-carried-");
        var (xml, vi, back, bundle) = (tree.PathOf("p.xml"), tree.PathOf("Probe.vi"), tree.PathOf("back.xml"), tree.PathOf("bundle"));
        await File.WriteAllTextAsync(xml, $"<VI _name=\"Probe.vi\" description=\"Probe.\">\n{elements}\n</VI>\n{trailers}");
        await RunAsync("aixml2vi.py", xml, vi, "--keep", bundle);
        await RunAsync("vi2aixml.py", vi, back);
        return (XDocument.Load(Path.Combine(bundle, "Probe_FPHb.xml")), XDocument.Load(Path.Combine(bundle, "Probe_BDHb.xml")),
                await File.ReadAllTextAsync(back));
    }

    [Fact]
    public async Task A_text_and_a_unit_inside_a_cluster_need_no_LabVIEW()
    {
        if (await ComposeAsync("""
            <Control _name="c" type="cluster{double{m}.length,double.x}" uid="4201" uid_parent="root" value="[0,0]" outputs="value:"/>
            """, """
            <?lvmcp window left="100" top="100" width="600" height="400"?>
            <?lvmcp paneltext inside="4201:0" z="0" bounds="2,3,17,40" text="inside"?>
            <?lvmcp innerunit uid="4201" number="0" unit="ft"?>
            """) is not { } vi) return;
        Assert.Contains("<?lvmcp paneltext inside=\"4201:0\" z=\"0\" bounds=\"2,3,17,40\" text=\"inside\"", vi.Read);
        Assert.Contains("<?lvmcp innerunit uid=\"4201\" number=\"0\" unit=\"ft\"?>", vi.Read);
        Assert.All(vi.Panel.Descendants("zPlaneList"), z => Assert.Equal(z.Elements().Count().ToString(), z.Attribute("elements")?.Value));
    }

    [Fact]
    public async Task An_empty_map_or_set_is_read_without_a_note()
    {
        if (await ComposeAsync("""
            <Constant _name="m" type="map{string.name,int32.count}" uid="4201" uid_parent="root" value="" outputs="value:"/>
            <Constant _name="s" type="set{string}" uid="4202" uid_parent="root" value="" outputs="value:"/>
            """) is not { } vi) return;
        Assert.DoesNotContain("not decoded", vi.Read);
    }

    /// <summary>No constant decides how wide a diagram is (the ATM build of 2026-12-30 regenerated VIs for it).</summary>
    [Fact]
    public async Task A_long_constant_is_wrapped_and_keeps_its_value()
    {
        var text = string.Join(' ', Enumerable.Repeat("a sentence that goes on", 12));
        var items = string.Join(',', Enumerable.Range(1, 40));
        if (await ComposeAsync($"""
            <Constant _name="t" type="string" uid="4201" uid_parent="root" value="{text}" outputs="value:4201.v"/>
            <Constant _name="a" type="array{'{'}int32{'}'}" uid="4202" uid_parent="root" value="[{items}]" outputs="value:4202.v"/>
            <Indicator _name="ti" type="string" uid="4203" uid_parent="root" value="" inputs="value:4201.v"/>
            <Indicator _name="ai" type="array{'{'}int32{'}'}" uid="4204" uid_parent="root" value="[]" inputs="value:4202.v"/>
            """) is not { } vi) return;
        Assert.Contains($"value=\"{text}\"", vi.Read);
        Assert.Contains($"value=\"[{items}]\"", vi.Read);
        var widths = vi.Diagram.Descendants().Where(e => e.Attribute("class")?.Value is "stdString" or "indArr" && e.Element("bounds") is not null)
            .Select(e => e.Element("bounds")!.Value.Trim('(', ')').Split(',').Select(int.Parse).ToArray()).Select(b => b[3] - b[1]).ToArray();
        Assert.NotEmpty(widths);
        Assert.All(widths, w => Assert.InRange(w, 1, 520));
    }

    /// <summary>The text a button's palette look comes with is what the parts in the repository really show: the composer
    /// leaves it out of an export, and a list that disagreed would rename a button in silence.</summary>
    [Fact]
    public async Task The_palette_texts_of_a_button_are_the_parts_own()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("lvmcp-carried-");
        var probe = tree.PathOf("probe.py");
        await File.WriteAllTextAsync(probe, """
            import glob, os, re, sys
            sys.path.insert(0, sys.argv[1])
            import aixml2vi, lvheap
            bad = []
            for rid, texts in aixml2vi.BUTTON_TEXT.items():
                for f in glob.glob(os.path.join(lvheap.own_parts(), "fpdco__stdBool@%d__*.xml" % rid)):
                    import xml.etree.ElementTree as ET
                    part = aixml2vi._button_text_part(ET.parse(f).getroot().find(".//ddo"))
                    shown = re.findall('"([^"]*)"', part.findtext("buf") or "") if part is not None else []
                    if shown and shown[0] not in texts:
                        bad.append("%s: %s, listed %s" % (os.path.basename(f), shown, texts))
            print("\n".join(bad) or "ok")
            """);
        var run = await PyLabview.RunAsync(setup.Bundle, probe, [setup.ComposerDirectory], 120, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        Assert.Equal("ok", run.StdOut.Trim());
    }
}
