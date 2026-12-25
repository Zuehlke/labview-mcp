using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Two ways the composer built a DIFFERENT VI than its document described, without a word - found
/// by composing every example of LabVIEW 2026 from the reader's export and loading the result
/// (docs/aixml-backends.md, "The composer over NI's shipping examples", 2026-11-06):
/// 1. a vi2aixml export whose notes say it LOST STRUCTURE (a node it does not read, the wires
///    touching it) composed into a VI missing that node - 30 of the 74 broken composed free VIs,
///    and some 50 that loaded executable while doing less than their original;
/// 2. a chart whose style has no part was composed as a plain cluster, and a Property Node bound to
///    it by `link=` was then `Invalid dotted property` in LabVIEW.
/// Both are refused by name now; each test also pins the case that must still compose.
/// SKIPS where the bundled interpreter or the composer is missing.
/// </summary>
public sealed class ComposerSilentLossTests
{
    private static async Task<AixmlComposer.Result?> ComposeAsync(string document)
    {
        var setup = AixmlComposer.Locate(out _);
        if (setup is null || PyLabview.Locate() is null) return null;
        var dir = Path.Combine(Path.GetTempPath(), "silentloss-" + Guid.NewGuid().ToString("n")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var xml = Path.Combine(dir, "probe.xml");
            await File.WriteAllTextAsync(xml, document);
            return await AixmlComposer.ComposeAsync(setup, xml, Path.Combine(dir, "Probe.vi"), [], 300, default);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    private const string Body = """
          <Control _name="input" type="string" uid="4201" uid_parent="root" value="abc" outputs="value:4201.value" />
          <Node _name="String Length" uid="4202" uid_parent="root" inputs="string:4201.value" outputs="length:4202.length" />
          <Indicator _name="length" type="int32" uid="4203" uid_parent="root" value="0" inputs="value:4202.length" />
        """;

    [Fact]
    public async Task A_reader_export_that_lost_a_node_is_refused_by_name()
    {
        var doc = "<VI _name=\"Probe.vi\" description=\"x\">\n" + Body +
                  "  <!-- vi2aixml: diagram node of class extFunc (uid 37) not read -->\n" +
                  "  <!-- vi2aixml: signal 227 touches an unread terminal -->\n</VI>\n";
        if (await ComposeAsync(doc) is not { } result) return;

        Assert.False(result.Written);
        Assert.True(result.Refused, result.Message);
        Assert.Contains("LOST STRUCTURE", result.Message);
        Assert.Contains("extFunc", result.Message);
    }

    [Fact]
    public async Task A_reader_note_about_a_value_only_still_composes()
    {
        var doc = "<VI _name=\"Probe.vi\" description=\"x\">\n" + Body +
                  "  <!-- vi2aixml: constant 55: value of type LVVariant not decoded -->\n</VI>\n";
        if (await ComposeAsync(doc) is not { } result) return;

        Assert.True(result.Written, result.Message);
    }

    // a type NO chart shows, so it is composed as the plain cluster; clusters of numbers keep their
    // chart since 2026-12-24
    private const string Chart = """
          <Indicator _name="Chart" type="cluster{double.initial PV,string.setpoint}" style="graph21717" uid="4300" uid_parent="root" value="[0,]" inputs="value:" />
          <Constant _name="k" type="double" uid="4301" uid_parent="root" value="15" outputs="value:4301.value" />
        """;

    [Fact]
    public async Task A_property_node_bound_to_a_chart_composed_as_a_plain_cluster_is_refused()
    {
        var doc = "<VI _name=\"Probe.vi\" description=\"x\">\n" + Chart +
                  "  <Node _name=\"Property Node\" uid=\"4310\" uid_parent=\"root\" fields=\"write+X Scale.Range\\3AMaximum\" " +
                  "link=\"Chart\" type=\"{LV.WaveformChart}\" inputs=\"X Scale.Range\\3AMaximum:4301.value\" />\n</VI>\n";
        if (await ComposeAsync(doc) is not { } result) return;

        Assert.False(result.Written);
        Assert.True(result.Refused, result.Message);
        Assert.Contains("VI Server node is bound to 'Chart'", result.Message);
    }

    /// <summary>
    /// The two Array-typed listbox parts, both cut from NI's System Mixed Checkbox.vi, KILLED
    /// LabVIEW on load whatever control they served - an int32 multicolumn listbox (they were the
    /// only 21791 parts) and an array{int32} listbox (they were its exact type) alike, 2026-11-06.
    /// They are denylisted; a NumInt32 part re-typed serves both and loads. Neither control may be
    /// composed from that donor again.
    /// </summary>
    [Theory]
    [InlineData("int32", "21791", "[[2, 2], [&quot;b&quot;, &quot;d&quot;, &quot;c&quot;, &quot;e&quot;], []]")]
    [InlineData("array{int32}", "21791", "[[5, 2], [&quot;T1&quot;, &quot;Fail&quot;, &quot;T2&quot;, &quot;Fail&quot;, &quot;T3&quot;, &quot;Pass&quot;, &quot;T4&quot;, &quot;Fail&quot;, &quot;T5&quot;, &quot;Pass&quot;], []]")]
    [InlineData("array{int32}", "21792", "[[3, 1], [&quot;a&quot;, &quot;b&quot;, &quot;c&quot;], []]")]
    public async Task A_listbox_is_never_composed_from_the_denylisted_array_parts(string type, string rsrc, string strings)
    {
        var doc = $"""
            <VI _name="Probe.vi" description="x">
              <Control _name="Listbox" type="{type}" uid="4201" uid_parent="root" value="0" outputs="value:" />
            </VI>
            <?lvmcp fpclass uid="4201" class="listbox" rsrc="{rsrc}" strings="{strings}"?>
            """.Replace("value=\"0\"", type.StartsWith("array", StringComparison.Ordinal) ? "value=\"[]\"" : "value=\"0\"");
        if (await ComposeAsync(doc) is not { } result) return;

        Assert.True(result.Written, result.Message);
        var donor = Assert.Single(result.Report, line => line.StartsWith("Control 'Listbox' <-", StringComparison.Ordinal));
        Assert.DoesNotContain("System Mixed Checkbox", donor);
    }

    /// <summary>
    /// NI's Vertical Fill Slide.vi writes {LV.Slide} Fill Color to an indicator the reader exports
    /// as a plain double - no style, no class - so it is composed as a digital numeric, and
    /// LV.Digital has no Fill Color: LabVIEW loaded the node `Invalid property` (2026-11-06; the
    /// trees of the Tree examples and the PID slides the same way). Refused by name now; a member
    /// the plain class has (Visible) still composes.
    /// </summary>
    [Theory]
    [InlineData("Fill Color", true)]
    [InlineData("Visible", false)]
    public async Task A_node_bound_to_a_plain_control_is_refused_only_for_members_the_plain_class_lacks(string property, bool refused)
    {
        var doc = $"""
            <VI _name="Probe.vi" description="x">
              <Indicator _name="Slide" type="double" uid="4201" uid_parent="root" value="0" inputs="value:" />
              <Constant _name="v" type="bool" uid="4202" uid_parent="root" value="true" outputs="value:4202.value" />
              <Node _name="Property Node" uid="4203" uid_parent="root" fields="write+{property}" link="Slide" type="{"{"}LV.Slide{"}"}" inputs="{property}:4202.value" />
            </VI>
            """;
        if (await ComposeAsync(doc) is not { } result) return;

        Assert.Equal(refused, result.Refused);
        if (refused)
            Assert.Contains("composed as a plain LV.Digital", result.Message);
        else
            Assert.True(result.Written, result.Message);
    }

    /// <summary>
    /// 16 of the 36 graph parts with an AIXML type made a probe holding the graph ALONE unloadable
    /// (`Cannot load front panel`, 1013; one killed LabVIEW) - every non-double numeric graph or
    /// chart, dynamic data, the intensity parts - while the double-typed ones load (2026-11-06,
    /// graph_part_probes.py). They are denylisted; such a graph is composed as its plain data type,
    /// and 13 examples whose panel would not load are executable since.
    /// </summary>
    /// <remarks>An array{int16} was the case here until 2026-12-24: such a graph is retyped from a clean
    /// part now and loads (the two tests below it). A type no graph shows still becomes its plain type.</remarks>
    [Fact]
    public async Task A_graph_whose_part_is_denylisted_is_composed_as_its_plain_type()
    {
        const string doc = """
            <VI _name="Probe.vi" description="x">
              <Indicator _name="Unflattened Data" type="array{complexdouble}" style="graph21703" uid="4201" uid_parent="root" value="[]" inputs="value:" />
            </VI>
            """;
        if (await ComposeAsync(doc) is not { } result) return;

        Assert.True(result.Written, result.Message);
        Assert.Contains(result.Report, line => line.Contains("not composed", StringComparison.Ordinal)
                                               && line.Contains("Unflattened Data", StringComparison.Ordinal));
    }

    /// <summary>The two former cases, run in LabVIEW 2026 on 2026-12-24: both keep their graph.</summary>
    [Theory]
    [InlineData("array{int16}", "graph21703", "[]", "WaveformGraph")]
    [InlineData("cluster{double.initial PV,double.setpoint}", "graph21717", "[0,0]", "WaveformChart")]
    public async Task A_graph_of_a_type_without_a_part_keeps_its_class_for_a_property_node(string type, string style, string value, string cls)
    {
        var doc = $$"""
            <VI _name="Probe.vi" description="x">
              <Indicator _name="Chart" type="{{type}}" style="{{style}}" uid="4300" uid_parent="root" value="{{value}}" inputs="value:" />
              <Constant _name="k" type="double" uid="4301" uid_parent="root" value="15" outputs="value:4301.value" />
              <Node _name="Property Node" uid="4310" uid_parent="root" fields="write+X Scale.Range\3AMaximum" link="Chart" type="{LV.{{cls}}}" inputs="X Scale.Range\3AMaximum:4301.value" />
            </VI>
            """;
        if (await ComposeAsync(doc) is not { } result) return;

        Assert.True(result.Written, result.Message);
        Assert.DoesNotContain(result.Report, line => line.Contains("not composed", StringComparison.Ordinal));
    }

    /// <summary>
    /// A static reference to a graph composed as its plain type is a reference of the plain class:
    /// NI's fuzzy greenhouse example hands its XY graph's reference to FL Plot Variable's `graph
    /// refnum`, and the composed VI was `Wire: Class conflict` (2026-11-06). Refused by name now.
    /// </summary>
    [Fact]
    public async Task A_static_reference_to_a_degraded_graph_is_refused()
    {
        var doc = "<VI _name=\"Probe.vi\" description=\"x\">\n" + Chart +
                  "  <Node _name=\"VI Server Reference\" uid=\"4310\" uid_parent=\"root\" element=\"Chart\" outputs=\"Chart:4310.Chart\" />\n</VI>\n";
        if (await ComposeAsync(doc) is not { } result) return;

        Assert.True(result.Refused, result.Message);
        Assert.Contains("its reference would be of that class", result.Message);
    }

    /// <summary>
    /// A Conditional Disable frame with a COMPOUND condition (`A==B||C==D`) is not decoded by the
    /// reader; written as Default it gave NI's Conditional Disable Structure.vi two Default frames
    /// (`multiple cases with same expression`, 2026-11-06). The reader notes it, and the composer
    /// refuses the note as lost structure.
    /// </summary>
    [Fact]
    public async Task A_conditional_disable_frame_whose_condition_was_not_read_is_refused()
    {
        var doc = "<VI _name=\"Probe.vi\" description=\"x\">\n" + Body +
                  "  <!-- vi2aixml: Conditional Disable 61 frame 1: condition not read -->\n</VI>\n";
        if (await ComposeAsync(doc) is not { } result) return;

        Assert.True(result.Refused, result.Message);
        Assert.Contains("Conditional Disable 61", result.Message);
    }

    /// <summary>
    /// A Web Browser control (htmlControl) has no part, so it is composed as its plain string; an
    /// event only that class has (Load Finished) then has no source, and LabVIEW broke the frame -
    /// NI's Notify and Filter Events.vi, 2026-11-06. Refused by name; Value Change on the same
    /// plain control still composes.
    /// </summary>
    [Theory]
    [InlineData("Load Finished", true)]
    [InlineData("Value Change", false)]
    public async Task An_event_only_a_web_browser_control_has_is_refused(string kind, bool refused)
    {
        var doc = $"""
            <VI _name="Probe.vi" description="x">
              <Control _name="Web Browser Control" type="string" uid="4201" uid_parent="root" value="" outputs="value:" />
              <Structure _name="While Loop" uid="4210" uid_parent="root">
                <Structure _name="Event Structure" uid="4220" uid_parent="4210">
                  <CaseFrame selector=" &quot;Web Browser Control&quot;\3A {kind} " uid="4230" uid_parent="4220" label="" />
                </Structure>
              </Structure>
            </VI>
            """;
        if (await ComposeAsync(doc) is not { } result) return;

        Assert.Equal(refused, result.Refused);
        if (refused)
            Assert.Contains("an event of a htmlControl only", result.Message);
        else
            Assert.True(result.Written, result.Message);
    }

    /// <summary>
    /// A Tab Control arrives from the reader as its enum, so it is composed as an LV.Enum, which
    /// has no `Pages` - NI's Programmatically Manipulate a Tab Control.vi loaded `Invalid property`
    /// (2026-11-06). Refused by name; a member LV.Enum has (Visible) still composes.
    /// </summary>
    [Theory]
    [InlineData("Pages", true)]
    [InlineData("Visible", false)]
    public async Task A_node_bound_to_a_tab_control_composed_as_an_enum_is_refused_for_tab_members(string property, bool refused)
    {
        var doc = $"""
            <VI _name="Probe.vi" description="x">
              <Control _name="Tab" type="uint16{"{"}a,b{"}"}" uid="4201" uid_parent="root" value="0" outputs="value:" />
              <Node _name="Property Node" uid="4203" uid_parent="root" fields="read+{property}" link="Tab" type="{"{"}LV.TabControl{"}"}" outputs="{property}:4203.{property}" />
            </VI>
            """;
        if (await ComposeAsync(doc) is not { } result) return;

        Assert.Equal(refused, result.Refused);
        if (refused)
            Assert.Contains("composed as a plain LV.Enum", result.Message);
        else
            Assert.True(result.Written, result.Message);
    }

    [Fact]
    public async Task The_same_chart_without_a_bound_node_still_composes_as_a_plain_cluster()
    {
        var doc = "<VI _name=\"Probe.vi\" description=\"x\">\n" + Chart + "</VI>\n";
        if (await ComposeAsync(doc) is not { } result) return;

        Assert.True(result.Written, result.Message);
    }

    [Fact]
    public async Task An_XControl_methods_signature_leaves_out_the_states_LabVIEW_hands_it()
    {
        // with the bound state typedefs counted as parameters every VI holding the XControl was broken
        const string folder = @"Controls and Indicators\XControls\Dual Mode Thermometer";
        if (AixmlComposer.Locate(out _) is not { } setup ||
            ShippingExamples.Find(folder + @"\Convert C to F.vi") is not { } vi) return;
        using var tree = new TempTree("lvmcp-composer-");
        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(vi)!))
        {
            File.Copy(file, tree.PathOf(Path.GetFileName(file)));
            File.SetAttributes(tree.PathOf(Path.GetFileName(file)), FileAttributes.Normal);
        }
        var method = tree.PathOf("Convert C to F.vi");
        var (back, bundle) = (tree.PathOf("back.xml"), tree.PathOf("bundle"));
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"), [method, back], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            [back, method, "--keep", bundle], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        // Degrees Fahrenheit (1) returned, one parameter, Degrees Celsius (10) - NI's own bytes
        Assert.Equal("000100000001000AFFFF", Convert.ToHexString(await File.ReadAllBytesAsync(
            Directory.GetFiles(bundle, "*_VIMS.bin").Single())));
    }

    /// <summary>What the reader writes for one of NI's shipping examples; null without the interpreter or the example.</summary>
    private static async Task<string?> ReadExampleAsync(string relative)
    {
        if (AixmlComposer.Locate(out _) is not { } setup || ShippingExamples.Find(relative) is not { } vi) return null;
        using var tree = new TempTree("lvmcp-reader-");
        var back = tree.PathOf("back.xml");
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"), [vi, back], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        return await File.ReadAllTextAsync(back);
    }

    [Fact]
    public async Task A_typedef_in_an_llb_folder_is_named()
    {
        // composed again and loaded in LabVIEW 2026: 87 examples with such a typedef, every one executable
        if (await ReadExampleAsync(@"control\fuzzy\Car Parking\subVIs\fuzzyex Animate Moving Car.vi") is not { } read) return;
        Assert.Matches("ctl=\"[^\"]*picture.llb.5Cimagedata.ctl\"", read);
    }

    [Fact]
    public async Task A_typedef_the_export_cannot_name_is_reported_with_the_reason()
    {
        // constants sharing a label were such a reason until the composer's own binding was used for them
        if (await ReadExampleAsync(@"Mathematics\Linear Algebra\Matrix to a Power.vi") is not { } read) return;
        Assert.Matches("typedef not carried: [A-Z][a-z]+ '[^']+' is an instance of [^>]*RealMatrix.ctl, an array typedef", read);
        Assert.DoesNotContain("shares its label", read);
    }
}
