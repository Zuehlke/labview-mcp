using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// What NI's AIXML has no word for and ours carries since 2026-12-28, the format being ours to extend: typedefs inside a
/// plain cluster (<c>ctlInside=</c>, issue #322), a channel several writers join and a cluster of event registrations
/// (issue #319), a global VI (<c>&lt;?lvmcp global?&gt;</c>, issue #320). Each was loaded by LabVIEW 2026 on NI's examples.
/// SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerCarriedDetailsTests
{
    private sealed record Built(int Exit, string Output, XDocument? Main, XDocument? Panel, XDocument? Diagram, string Read);

    private static async Task<Built?> ComposeAsync(string elements, string trailer = "")
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return null;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $"<VI _name=\"Probe.vi\" description=\"Probe.\">\n{elements}\n</VI>\n{trailer}");
        var (vi, back, bundle) = (tree.PathOf("Probe.vi"), tree.PathOf("back.xml"), tree.PathOf("bundle"));
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            [xml, vi, "--keep", bundle], 300, default);
        if (run.ExitCode != 0) return new(run.ExitCode, run.StdOut + run.StdErr, null, null, null, "");
        var read = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"), [vi, back], 300, default);
        Assert.True(read.ExitCode == 0, read.StdErr);
        XDocument Part(string name) => XDocument.Load(Path.Combine(bundle, name));
        return new(0, run.StdOut, Part("Probe.xml"), Part("Probe_FPHb.xml"), Part("Probe_BDHb.xml"), await File.ReadAllTextAsync(back));
    }

    private static string Mode => Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "nested-typedef", "Mode.ctl");

    [Fact]
    public async Task Typedefs_inside_plain_clusters_arrays_and_refnums_are_bound_and_read_back()
    {
        const string type = "uint16{Off,Run,Pause}";
        var ctl = Mode.Replace(@"\", @"\5C");
        var job = "cluster{double.Gain," + type + ".Mode}";
        var nested = "array{cluster{cluster{" + type + ".Mode}.Inner}}";
        var queue = "ref{Queue}{cluster{" + type + ".Mode,double.x}.element}";
        if (await ComposeAsync($$"""
            <Control _name="Job" type="{{job}}" uid="4201" uid_parent="root" value="[1,0]" outputs="value:" ctlInside="Mode={{ctl}}"/>
            <Control _name="Jobs" type="{{nested}}" uid="4202" uid_parent="root" value="[]" outputs="value:" ctlInside="[].Inner.Mode={{ctl}}"/>
            <Control _name="Queue" type="{{queue}}" uid="4203" uid_parent="root" value="" outputs="value:" ctlInside="{}.Mode={{ctl}}"/>
            <Constant _name="Fixed" type="{{job}}" uid="4204" uid_parent="root" value="[1,0]" outputs="value:" ctlInside="Mode={{ctl}}"/>
            """) is not { } vi) return;
        Assert.True(vi.Exit == 0, vi.Output);
        Assert.Equal(4, XDocument.Parse(vi.Read[..(vi.Read.IndexOf("</VI>", StringComparison.Ordinal) + 5)]).Descendants()
            .Count(e => ((string?)e.Attribute("ctlInside"))?.EndsWith("Mode=" + ctl, StringComparison.OrdinalIgnoreCase) == true));
        Assert.DoesNotContain("typedef not carried", vi.Read);
        Assert.Equal(3, vi.Panel!.Descendants().Count(e => (string?)e.Attribute("class") == "typeDef"));
        Assert.Equal(1, vi.Diagram!.Descendants().Count(e => (string?)e.Attribute("class") == "typeDef"));
    }

    /// <summary>A palette's look dropped the typedefs beside it in silence until 2026-12-28 (NI's XY Multi Plot.vi).</summary>
    [Fact]
    public async Task Typedefs_inside_a_cluster_or_array_of_a_palettes_look_are_bound_too()
    {
        const string job = "cluster{double.Gain,uint16{Off,Run,Pause}.Mode}";
        var ctl = Mode.Replace(@"\", @"\5C");
        if (await ComposeAsync($$"""
            <Control _name="Job" type="{{job}}" palette="Silver Cluster" uid="4201" uid_parent="root" value="[1,0]" outputs="value:" ctlInside="Mode={{ctl}}"/>
            <Control _name="Jobs" type="array{{{job}}}" palette="Silver Array" uid="4202" uid_parent="root" value="[]" outputs="value:" ctlInside="[].Mode={{ctl}}"/>
            """) is not { } vi) return;
        Assert.True(vi.Exit == 0, vi.Output);
        Assert.Equal(2, vi.Panel!.Descendants().Count(e => (string?)e.Attribute("class") == "typeDef"));
        var read = XDocument.Parse(vi.Read[..(vi.Read.IndexOf("</VI>", StringComparison.Ordinal) + 5)]).Descendants("Control").ToList();
        Assert.All(read, e => Assert.EndsWith("Mode=" + ctl, (string?)e.Attribute("ctlInside"), StringComparison.OrdinalIgnoreCase));
        if (!vi.Output.Contains("no such palette control"))
            Assert.Equal(["Silver Cluster", "Silver Array"], read.Select(e => (string?)e.Attribute("palette")));
    }

    [Theory]
    [InlineData("Nowhere=C:\\5Cx.ctl", "there is no 'Nowhere' in it")]
    [InlineData("Gain", "each entry is")]
    public async Task A_place_the_type_does_not_have_is_refused_by_name(string inside, string says)
    {
        if (await ComposeAsync($$"""
            <Control _name="Job" type="cluster{double.Gain,double.Offset}" uid="4201" uid_parent="root" value="[1,0]" outputs="value:" ctlInside="{{inside}}"/>
            """) is not { } vi) return;
        Assert.NotEqual(0, vi.Exit);
        Assert.Contains(says, vi.Output);
    }

    [Fact]
    public async Task A_global_has_its_variables_as_pane_type_no_terminals_and_keeps_their_order()
    {
        if (await ComposeAsync("""
            <Control _name="Count" type="int32" uid="4201" uid_parent="root" value="7" outputs="value:"/>
            <Indicator _name="Mode" type="uint16{Off,On}" uid="4202" uid_parent="root" value="1" inputs="value:"/>
            <Control _name="Name" type="string" uid="4203" uid_parent="root" value="a" outputs="value:"/>
            """, "<?lvmcp global?>") is not { } vi) return;
        Assert.True(vi.Exit == 0, vi.Output);
        Assert.Contains("<?lvmcp global?>", vi.Read);
        Assert.Equal(["Count", "Mode", "Name"], XDocument.Parse(vi.Read[..(vi.Read.IndexOf("</VI>", StringComparison.Ordinal) + 5)])
            .Root!.Elements().Select(e => (string?)e.Attribute("_name")));
        Assert.DoesNotContain("terminal was not found", vi.Read);
        Assert.Equal("Global", (string?)vi.Main!.Descendants("Instrument").Single().Attribute("Type"));
        // LabVIEW ended itself on loading one whose controls counted a terminal the diagram does not have
        Assert.Empty(vi.Panel!.Descendants().Where(e => (string?)e.Attribute("class") == "fPDCO").Elements("termListLength"));
        Assert.Empty(vi.Main.Descendants("BDPW"));
        Assert.Equal("0", (string?)vi.Diagram!.Descendants("zPlaneList").First().Attribute("elements"));
    }

    [Fact]
    public async Task A_global_with_code_is_refused()
    {
        if (await ComposeAsync("<Constant _name=\"c\" type=\"int32\" uid=\"4201\" uid_parent=\"root\" value=\"7\" outputs=\"value:\"/>",
                "<?lvmcp global?>") is not { } vi) return;
        Assert.NotEqual(0, vi.Exit);
        Assert.Contains("no diagram", vi.Output);
    }

    [Fact]
    public async Task One_net_name_on_two_outputs_is_a_channel_or_refused()
    {
        if (await ComposeAsync("""
            <Constant _name="a" type="int32" uid="4201" uid_parent="root" value="1" outputs="value:4201.v"/>
            <Constant _name="b" type="int32" uid="4202" uid_parent="root" value="2" outputs="value:4201.v"/>
            <Indicator _name="i" type="int32" uid="4203" uid_parent="root" value="0" inputs="value:4201.v"/>
            """) is not { } vi) return;
        Assert.NotEqual(0, vi.Exit);
        Assert.Contains("has two sources", vi.Output);
    }

    [Fact]
    public async Task A_disable_structure_is_as_tall_as_its_tunnels_need()
    {
        var tunnels = string.Join("\n", Enumerable.Range(1, 6).Select(i =>
            $"""<Tunnel _id="In{i}" uid="{4400 + i}" uid_parent="4300" inputs="value:4201.v"/>"""));
        var inner = string.Join("\n", Enumerable.Range(1, 6).Select(i =>
            $"""<Tunnel _id="In{i}" uid="{4500 + i}" uid_parent="4301" outputs="value:"/>"""));
        if (await ComposeAsync($"""
            <Constant _name="a" type="int32" uid="4201" uid_parent="root" value="1" outputs="value:4201.v"/>
            <Node _name="Diagram Disable Structure" uid="4300" uid_parent="root">
            <Diagram selector=" Enabled " uid="4301" uid_parent="4300">
            {inner}
            </Diagram>
            {tunnels}
            </Node>
            """) is not { } vi) return;
        Assert.True(vi.Exit == 0, vi.Output);
        var node = vi.Diagram!.Descendants().Single(e => (string?)e.Attribute("class") == "commentNode");
        int[] Box(string? s) => s!.Trim('(', ')').Split(',').Select(int.Parse).ToArray();
        var box = Box((string?)node.Element("bounds"));
        // LabVIEW's log named every tunnel below the border: Insane Code Disable Tunnel {graphics}
        Assert.All(node.Elements("termList").Descendants("termBounds"), t => Assert.True(Box((string?)t)[2] <= box[2] - box[0], $"{t} in {node.Element("bounds")}"));
    }

    /// <summary>Where a control stands, its size, its label's place and the same of every field (issue #325).</summary>
    [Fact]
    public async Task Sizes_and_places_come_back_exactly_also_two_clusters_deep()
    {
        string[] entries = ["4201:20,30,s60x210,l-17,0", "4202:20,300,s36x140,h", "4203:120,30,s200x300,l-17,0", "4203.0:20,10,s28x80,l-17,0",
            "4203.1:70,10,s110x200,l-17,0", "4203.1.0:20,5,s30x90,l-17,0", "4203.1.1:20,120,s21x50,l-17,0", "4204:360,80,s100x120,l-17,0"];
        if (await ComposeAsync("""
            <Control _name="Name" type="string" uid="4201" uid_parent="root" value="" outputs="value:"/>
            <Control _name="Run" type="bool" uid="4202" uid_parent="root" value="false" outputs="value:"/>
            <Control _name="Job" type="cluster{double.Gain,cluster{string.Id,bool.On}.Inner}" uid="4203" uid_parent="root" value="[1,[,false]]" outputs="value:"/>
            <Control _name="List" type="array{double}" uid="4204" uid_parent="root" value="[1,2]" outputs="value:"/>
            """, $"<?lvmcp place at=\"{string.Join(' ', entries)}\"?>") is not { } vi) return;
        Assert.True(vi.Exit == 0, vi.Output);
        foreach (var entry in entries[..^1]) Assert.Contains(entry, vi.Read);
        // the array's frame takes whole elements only: one that ended in a part of one was "Insane {graphics}" on load
        var list = vi.Panel!.Descendants().Single(e => (string?)e.Attribute("class") == "indArr");
        int[] Box(XElement e) => ((string)e.Element("bounds")!).Trim('(', ')').Split(',').Select(int.Parse).ToArray();
        var (cell, element) = (Box(list.Element("partsList")!.Elements().Single(p => (string?)p.Element("partID") == "28")), Box(list.Element("ddo")!));
        Assert.Equal(0, (cell[2] - cell[0]) % (element[2] - element[0]));
        Assert.Equal(0, (cell[3] - cell[1]) % (element[3] - element[1]));
    }

    [Fact]
    public async Task A_file_of_LabVIEW_8_2_is_refused_with_its_version_and_the_way_out()
    {
        if (AixmlComposer.Locate(out _) is not { } setup || ShippingExamples.Find(@"JKI\VI Tester\Queue TestCase\setUp.vi") is not { } old) return;
        using var tree = new TempTree("lvmcp-composer-");
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"), [old, tree.PathOf("a.xml")], 300, default);
        Assert.NotEqual(0, run.ExitCode);
        if (run.StdErr.Contains("saved by LabVIEW 8.2")) Assert.Contains("save it, and read it again", run.StdErr);
        Assert.DoesNotContain("TypeError", run.StdErr);
    }

    [Fact]
    public async Task A_quote_in_an_enum_item_comes_back()
    {
        if (await ComposeAsync("""
            <Control _name="Mode" type="uint16{a &quot;b&quot;,c}" uid="4201" uid_parent="root" value="0" outputs="value:"/>
            """) is not { } vi) return;
        Assert.True(vi.Exit == 0, vi.Output);
        Assert.Contains("uint16{a &quot;b&quot;,c}", vi.Read);
    }

    /// <summary>A palette's look is read off its parts and built from NI's own .ctl; one this LabVIEW lacks is a note, never a refusal.</summary>
    [Fact]
    public async Task A_palette_look_comes_back_and_an_unknown_one_is_named()
    {
        if (await ComposeAsync("""
            <Control _name="Stop" type="bool" uid="4201" uid_parent="root" value="false" outputs="value:" palette="Silver Stop Button"/>
            <Control _name="Level" type="int32" uid="4202" uid_parent="root" value="3" outputs="value:" palette="Silver Numeric Control"/>
            <Indicator _name="Jobs" type="cluster{double.Gain,string.Id}" uid="4203" uid_parent="root" value="[1,]" inputs="value:" palette="Silver Cluster"/>
            <Control _name="Mode" type="uint16{a,b}" uid="4204" uid_parent="root" value="0" outputs="value:" palette="Silver Nothing"/>
            """) is not { } vi) return;
        Assert.True(vi.Exit == 0, vi.Output);
        Assert.Contains("NOTE: 'Mode' is composed in LabVIEW's own look, not as palette 'Silver Nothing'", vi.Output);
        if (vi.Output.Contains("'Stop' is composed in LabVIEW's own look")) return;      // no LabVIEW here
        foreach (var name in new[] { "Silver Stop Button", "Silver Numeric Control", "Silver Cluster" })
            Assert.Contains($"palette=\"{name}\"", vi.Read);
        Assert.DoesNotContain("customControl", vi.Output);      // the server would hand that to LabVIEW's Replace
    }

    [Fact]
    public void Renumbering_follows_into_the_fields_of_a_place_line()
    {
        var doc = XDocument.Parse("<VI/><?lvmcp place at=\"10:1,2,s3x4 10.0.e:5,6 101:7,8\"?>");
        AixmlTrailers.Rename(doc, new Dictionary<string, string> { ["10"] = "4200" });
        Assert.Equal("place at=\"4200:1,2,s3x4 4200.0.e:5,6 101:7,8\"", doc.Nodes().OfType<XProcessingInstruction>().Single().Data);
    }

    /// <summary>NI's examples of channels, their instances being on this machine once LabVIEW has loaded the originals.</summary>
    [Theory]
    [InlineData("TARGET_TYPE==Windows||TARGET_TYPE==Mac||Symbol1==True", "0", "FB", 11, 5)]
    [InlineData("RUN_TIME_ENGINE==True&&TARGET_TYPE!=RT", "1", "FC", 7, 4)]
    [InlineData("(TARGET_TYPE==Windows||OTHER==1)&&RUN_TIME_ENGINE!=True", "0", "FC", 11, 6)]
    public async Task A_condition_of_several_comparisons_comes_back_and_decides_the_frame_that_runs(
        string condition, string runs, string root, int nodes, int texts)
    {
        var written = condition.Replace("&", "&amp;");
        if (await ComposeAsync($$"""
            <Node _name="Conditional Disable Structure" uid="4201" uid_parent="root">
              <Diagram selector=" {{written}} " uid="4202" uid_parent="4201"/>
              <Diagram selector=" Default " uid="4203" uid_parent="4201"/>
            </Node>
            """) is not { } vi) return;
        Assert.True(vi.Exit == 0, vi.Output);
        Assert.Contains($"selector=\" {written} \"", vi.Read);
        var node = vi.Diagram!.Descendants().Single(e => (string?)e.Attribute("class") == "commentNode");
        Assert.Equal(runs, node.Element("dIdx")?.Value ?? "0");
        var info = node.Element("commentSelInfoArray")!.Elements().First().Element("activeDiag")!;
        Assert.Equal(texts, info.Element("Tag0000")!.Elements().Count());          // each text once
        var tree = info.Element("activeDiag")!.Elements().ToList();
        Assert.Equal(nodes, tree.Count);
        Assert.Equal("FF", tree[0].Element("Tag0000")!.Value);
        Assert.Equal(root, tree[0].Element("activePlot")!.Value);
    }

    [Theory]
    [InlineData("TARGET_TYPE=Windows")]
    [InlineData("TARGET_TYPE==Windows||")]
    [InlineData("(TARGET_TYPE==Windows")]
    public async Task A_condition_LabVIEW_has_no_table_for_is_refused_by_name(string condition)
    {
        if (await ComposeAsync($$"""
            <Node _name="Conditional Disable Structure" uid="4201" uid_parent="root">
              <Diagram selector=" {{condition}} " uid="4202" uid_parent="4201"/>
              <Diagram selector=" Default " uid="4203" uid_parent="4201"/>
            </Node>
            """) is not { } vi) return;
        Assert.NotEqual(0, vi.Exit);
        Assert.Contains("is no condition - write SYMBOL==VALUE", vi.Output);
    }

    /// <summary>LabVIEW logs "attachment not at the beginning of the zPlaneList" and "Could not find space in ReferenceList"
    /// for a VI without these two.</summary>
    [Fact]
    public async Task A_sub_panel_reference_is_counted_on_the_panel()
    {
        if (await ComposeAsync("""
            <Node _name="VI Server Reference" uid="4201" uid_parent="root" type="{LV.SubPanel}" outputs="View:4201.View"/>
            """, "<?lvmcp subpanel name=\"View\" bounds=\"10, 10, 200, 300\"?>") is not { } vi) return;
        Assert.True(vi.Exit == 0, vi.Output);
        Assert.Contains("type=\"{LV.SubPanel}\"", vi.Read);
        Assert.Contains("1", vi.Panel!.Descendants("refListLength").Select(e => e.Value));
    }

    [Theory]
    [InlineData(@"Channels\Basics\Channel Basics Lesson 7.vi", "channel:487.channel", 2)]          // two writers, one wire
    [InlineData(@"Channels\Basics\Channel Basics Lesson 5.vi", "ctlInside=", 1)]                    // a channel on Call By Reference
    [InlineData(@"MGI\Panel Manager\Basic Panels\4. Panel Control.vi", "{LV.SubPanel}", 1)]
    [InlineData(@"MGI\Panel Manager\Basic Panels\3. Panel Events.vi", "user event out", 1)]          // a terminal type= names, the refnum's pane does not
    [InlineData(@"Design Patterns\Registration Map\Registration Map Usage.vi", ",set{", 1)]                  // a set as the value of a map, on the diagram
    [InlineData(@"Design Patterns\Registration Map\Unregister From Hotel.vi", ",set{", 1)]                  // and on the panel
    [InlineData(@"JDP Science\JDP Science Common Utilities\Shortcut Menu from Cluster.vi", "Menu Activation?", 1)]
    [InlineData(@"Channels\Event Messenger\Event Messenger Channel Lesson 2.vi", "dynreg", 1)]     // a cluster of registrations
    public async Task A_channel_example_comes_back_as_it_was_read(string example, string holds, int times)
    {
        if (AixmlComposer.Locate(out _) is not { } setup || ShippingExamples.Find(example) is not { } original) return;
        using var tree = new TempTree("lvmcp-composer-");
        string Script(string s) => Path.Combine(setup.ComposerDirectory, s);
        var (a, b, vi) = (tree.PathOf("a.xml"), tree.PathOf("b.xml"), tree.PathOf(Path.GetFileName(original)));
        var run = await PyLabview.RunAsync(setup.Bundle, Script("vi2aixml.py"), [original, a], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        Assert.True((await File.ReadAllTextAsync(a)).Split(holds).Length - 1 >= times, $"{holds} is not in the export");
        run = await PyLabview.RunAsync(setup.Bundle, Script("aixml2vi.py"), ["--search", Path.GetDirectoryName(original)!, a, vi], 300, default);
        if ((run.StdOut + run.StdErr).Contains("not on this machine")) return;       // LabVIEW never loaded this example here
        Assert.True(run.ExitCode == 0, run.StdErr);
        run = await PyLabview.RunAsync(setup.Bundle, Script("vi2aixml.py"), [vi, b], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        List<string> Wires(string f) => XDocument.Load(f).Descendants().Where(e => e.Name.LocalName is "Call" or "Node")
            .Select(e => $"{e.Name.LocalName} {e.Attribute("target")?.Value} {e.Attribute("inputs")?.Value.Count(c => c == '.')} {e.Attribute("ctlInside")?.Value}").Order(StringComparer.Ordinal).ToList();
        Assert.Equal(Wires(a), Wires(b));
    }
}
