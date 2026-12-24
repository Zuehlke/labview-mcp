using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// controlStyle beyond Fuse, and a custom control BUILT from its .ctl (issue #259, 2026-12-18). The
/// issue: with controlStyle "fuse" the composer wrote a classic control and LabVIEW's Replace kept
/// its colours, sizes, alignment and a cluster's layout. Now the composer cuts the .ctl's own object
/// off the file and builds the control from it; a style is any palette FOLDER of .ctl files - Fuse
/// and Silver mapped by role, any other folder by what its files hold. The mapping cases run on a
/// synthetic tree; the composer cases need the bundled interpreter and an installed NXG_controls
/// folder and skip without them.
/// </summary>
public sealed class ControlStyleTests
{
    private static string? NxgFolder()
    {
        var folder = Path.Combine(InstalledLabView.Ni, "LabVIEW 2026", "vi.lib", "NXG_controls");
        return Directory.Exists(folder) ? folder : null;
    }

    /// <summary>A LabVIEW folder with the named palettes' file names, empty files: RoleCtl asks only whether they exist.</summary>
    private static TempTree FakeLabView()
    {
        var tree = new TempTree("lvmcp-styles-");
        foreach (var (sub, suffix) in new[] { ("NXG_controls", "NI_NXG"), ("silver_ctls", "NI_Silver") })
        {
            foreach (var n in new[]
                     {
                         @"ArrayMatrixCluster\Error In", @"ArrayMatrixCluster\Error Out", @"Numeric\Numeric Control",
                         @"Numeric\Numeric Indicator", @"Numeric\Time Stamp Control", @"RingEnum\Enum", @"Boolean\LED",
                         @"Boolean\Push Button", @"Boolean\Stop Button", @"String\String Control", @"String\String Indicator",
                         @"String\File Path Control",
                     })
                tree.Write($@"vi.lib\{sub}\{n} {suffix}.ctl", "");
            if (sub == "NXG_controls") tree.Write($@"vi.lib\{sub}\String\File Path Indicator {suffix}.ctl", "");
        }
        tree.Write(@"user.lib\My Palette\Big Knob.ctl", "");
        return tree;
    }

    [Theory]
    [InlineData("fuse", "fuse")]
    [InlineData("NXG", "fuse")]
    [InlineData("Fuse Design System", "fuse")]
    [InlineData("silver", "silver")]
    public void A_named_style_resolves_to_its_palette_folder(string value, string name)
    {
        using var lv = FakeLabView();
        var (style, refusal) = ControlLook.ResolveStyle(value, lv.Root);
        Assert.Null(refusal);
        Assert.Equal(name, style!.Name);
        Assert.NotNull(style.Suffix);
    }

    [Theory]
    [InlineData("modern")]
    [InlineData("default")]
    [InlineData("")]
    [InlineData(null)]
    public void Modern_and_default_are_LabVIEWs_own_controls(string? value)
    {
        using var lv = FakeLabView();
        Assert.Equal((null, null), ControlLook.ResolveStyle(value, lv.Root));
    }

    [Theory]
    [InlineData("system", "holds no .ctl files")]
    [InlineData("classic", "holds no .ctl files")]
    [InlineData("glossy", "is not known")]
    public void A_palette_with_no_ctl_files_or_an_unknown_name_is_refused_by_name(string value, string said)
    {
        using var lv = FakeLabView();
        var (style, refusal) = ControlLook.ResolveStyle(value, lv.Root);
        Assert.Null(style);
        Assert.Contains(said, refusal);
    }

    [Fact]
    public void A_folder_of_ctl_files_is_a_style_relative_to_user_lib_or_absolute()
    {
        using var lv = FakeLabView();
        var (relative, _) = ControlLook.ResolveStyle("My Palette", lv.Root);
        Assert.Equal(lv.PathOf(@"user.lib\My Palette"), relative!.Folder);
        Assert.Null(relative.Suffix);
        var (absolute, _) = ControlLook.ResolveStyle(lv.PathOf(@"user.lib\My Palette"), null);
        Assert.Equal("My Palette", absolute!.Name);
        var (_, empty) = ControlLook.ResolveStyle(lv.PathOf("vi.lib"), lv.Root);
        Assert.Null(empty);     // vi.lib holds .ctl files below it: a folder style too
    }

    [Theory]
    [InlineData("double", false, "x", @"Numeric\Numeric Control NI_Silver.ctl")]
    [InlineData("int32", true, "x", @"Numeric\Numeric Indicator NI_Silver.ctl")]
    [InlineData("bool", false, "stop", @"Boolean\Stop Button NI_Silver.ctl")]
    [InlineData("bool", false, "Run", @"Boolean\Push Button NI_Silver.ctl")]
    [InlineData("bool", true, "Lamp", @"Boolean\LED NI_Silver.ctl")]
    [InlineData("uint16{Off,On}", true, "Mode", @"RingEnum\Enum NI_Silver.ctl")]
    [InlineData("cluster{bool.status,int32.code,string.source}", true, "error out", @"ArrayMatrixCluster\Error Out NI_Silver.ctl")]
    // Silver has no File Path Indicator: the control's file, which the composer flips
    [InlineData("path", true, "p", @"String\File Path Control NI_Silver.ctl")]
    [InlineData("timestamp", true, "t", @"Numeric\Time Stamp Control NI_Silver.ctl")]
    [InlineData("array{double}", false, "a", null)]
    [InlineData("cluster{int32.a}", false, "c", null)]
    public void Silver_is_mapped_by_role(string type, bool indicator, string label, string? file)
    {
        using var lv = FakeLabView();
        var (style, _) = ControlLook.ResolveStyle("silver", lv.Root);
        var got = ControlLook.RoleCtl(style!, type, indicator, label);
        Assert.Equal(file is null ? null : Path.Combine(lv.Root, "vi.lib", "silver_ctls", file), got);
    }

    private static readonly ControlLook.CtlEntry[] Catalogue =
    [
        new(@"P\Dial.ctl", "Dial", false, "double", "stdKnob", false),
        new(@"P\Listbox.ctl", "Listbox", false, "int32", "listbox", false),
        new(@"P\Numeric - Frameless.ctl", "Numeric - Frameless", false, "double", "stdNum", false),
        new(@"P\Numeric Control.ctl", "Numeric Control", false, "double", "stdNum", false),
        new(@"P\Numeric Indicator.ctl", "Numeric Indicator", true, "double", "stdNum", false),
        new(@"P\Stop Button.ctl", "Stop Button", false, "bool", "stdBool", false),
        new(@"P\Push Button.ctl", "Push Button", false, "bool", "stdBool", false),
        new(@"P\Big LED.ctl", "Big LED", true, "bool", "stdBool", false),
        new(@"P\Enum.ctl", "Enum", false, "uint16{}", "stdRing", false),
        new(@"P\Text Ring.ctl", "Text Ring", false, "uint16", "stdRing", false),
        new(@"P\Error Out.ctl", "Error Out", true, "cluster{bool.status,int32.code,string.source}", "stdClust", false),
        new(@"P\Point.ctl", "Point", false, "cluster{double.X,double.Y}", "stdClust", false),
        new(@"P\Broken.ctl", "Broken", false, null, null, false),
    ];

    [Theory]
    [InlineData("int32", false, "n", @"P\Numeric Control.ctl")]     // a stdNum, not the knob or the listbox
    [InlineData("double", true, "n", @"P\Numeric Indicator.ctl")]
    [InlineData("bool", false, "stop", @"P\Stop Button.ctl")]
    [InlineData("bool", false, "OK", @"P\Push Button.ctl")]         // not the stop button
    [InlineData("bool", true, "Lamp", @"P\Big LED.ctl")]
    [InlineData("uint8{A,B}", false, "e", @"P\Enum.ctl")]           // an enum, not the ring
    [InlineData("cluster{bool.status,int32.code,string.source}", false, "error in", @"P\Error Out.ctl")]
    [InlineData("string", false, "s", null)]
    public void A_folder_is_mapped_from_what_its_files_hold(string type, bool indicator, string label, string? file)
    {
        Assert.Equal(file, ControlLook.PickFromCatalogue(Catalogue, type, indicator, label, containers: false));
    }

    [Fact]
    public void A_cluster_takes_a_folders_control_only_of_exactly_its_type_and_only_where_the_composer_builds_it()
    {
        Assert.Null(ControlLook.PickFromCatalogue(Catalogue, "cluster{double.X,double.Y}", false, "p", containers: false));
        Assert.Equal(@"P\Point.ctl", ControlLook.PickFromCatalogue(Catalogue, "cluster{double.X,double.Y}", false, "p", containers: true));
        Assert.Null(ControlLook.PickFromCatalogue(Catalogue, "cluster{double.X,double.Z}", false, "p", containers: true));
    }

    private const string Probe = """
        <VI _name="Styled.vi" description="Style probe.">
          <Control _name="error in" type="cluster{bool.status,int32.code,string.source}" value="[false,0,]" uid="4200" uid_parent="root" outputs="value:4200.value"/>
          <Indicator _name="error out" type="cluster{bool.status,int32.code,string.source}" uid="4201" uid_parent="root" inputs="value:4200.value"/>
          <Control _name="Numeric" type="int32" value="0" uid="4202" uid_parent="root" outputs="value:4202.value"/>
          <Indicator _name="Numeric Out" type="int32" uid="4203" uid_parent="root" inputs="value:4202.value"/>
          <Control _name="stop" type="bool" style="latched" value="false" uid="4204" uid_parent="root" outputs="value:4204.value"/>
          <Control _name="Lamp" type="bool" look="Round LED" value="false" uid="4205" uid_parent="root" outputs="value:4205.value"/>
          <Control _name="Values" type="array{double}" value="[]" uid="4206" uid_parent="root" outputs="value:4206.value"/>
          <FreeLabel comment="Style probe" uid="4207" uid_parent="root"/>
        </VI>
        """;

    [Fact]
    public void On_the_composer_a_style_writes_ctl_into_the_document_and_without_keepTypedefCtl_it_does_not()
    {
        using var lv = FakeLabView();
        var composer = ControlLook.Rewrite(Probe, "silver", lv.Root, keepTypedefCtl: true);
        Assert.Null(composer.Refusal);
        var doc = XElement.Parse(composer.Aixml);
        string? Ctl(string label) => (string?)doc.Elements().Single(e => (string?)e.Attribute("_name") == label).Attribute("ctl");
        Assert.Equal(Path.Combine(lv.Root, @"vi.lib\silver_ctls\Numeric\Numeric Indicator NI_Silver.ctl").Replace("\\", "\\5C"),
                     Ctl("Numeric Out"));
        Assert.EndsWith("Stop Button NI_Silver.ctl", Ctl("stop"));     // latched is an action, not a look
        Assert.Null(Ctl("Lamp"));                                       // a look= is kept
        Assert.Null(Ctl("Values"));                                     // this tree has no Array shell
        Assert.Equal(5, composer.Replacements.Count);
        Assert.Equal(["Lamp", "Values"], composer.Skipped.Select(s => s["control"]!.GetValue<string>()));

        // with the palette's shells an array gets ctl= and the controls it is filled from (issue #295)
        lv.Write(@"vi.lib\silver_ctls\ArrayMatrixCluster\Array NI_Silver.ctl", "");
        doc = XElement.Parse(ControlLook.Rewrite(Probe, "silver", lv.Root, keepTypedefCtl: true).Aixml);
        Assert.EndsWith("Array NI_Silver.ctl", Ctl("Values"));
        var parts = (string?)doc.Elements().Single(e => (string?)e.Attribute("_name") == "Values").Attribute(ControlLook.PaletteAttribute);
        Assert.Contains("numeric=", parts);
        Assert.Contains("Numeric Control NI_Silver.ctl", parts);
        Assert.Null(ControlLook.PaletteShell(ControlLook.ResolveStyle("silver", lv.Root).Style!, "array.2{double}"));

        var unchanged = ControlLook.Rewrite(Probe, "silver", lv.Root);
        Assert.Equal(Probe, unchanged.Aixml);
        Assert.Equal(5, unchanged.Replacements.Count);
    }

    [Fact]
    public void The_composers_report_names_what_it_built_and_what_it_left()
    {
        var report = new JsonArray("customControl control|Numeric|C:\\x\\N.ctl", "typedefBound control|T|C:\\t.ctl",
                                   "customControlNotComposed control|Values|a array is built from a .ctl only of exactly its own type");
        Assert.Equal([("Numeric", "C:\\x\\N.ctl")], ControlLook.CustomByComposer(report));
        Assert.Equal("Values", Assert.Single(ControlLook.CustomByComposer(report, ControlLook.CustomNotComposedPrefix)).Label);
    }

    /// <summary>
    /// THE ISSUE'S PROBE, composed from the Fuse .ctl files: every terminal BUILT from its .ctl
    /// (customControl), its type and label kept, and the saved panel holding no colour that the
    /// .ctl files do not hold but the panel background - the classic control's grey fill
    /// (00D1D1D1 on a classic numeric indicator) is what the issue saw carried over.
    /// </summary>
    [Fact]
    public async Task The_issues_probe_is_built_from_the_fuse_files_with_types_and_labels_kept()
    {
        if (AixmlComposer.Locate(out _) is not { } setup || NxgFolder() is not { } nxg) return;
        using var dir = new TempTree("lvai-control-style");
        // the two controls the style leaves alone (a look=, an array) are LabVIEW's own: not in this probe
        var styledOnly = string.Join("\n", Probe.Split('\n').Where(l => !l.Contains("\"Lamp\"", StringComparison.Ordinal)
                                                                        && !l.Contains("\"Values\"", StringComparison.Ordinal)));
        var plan = ControlLook.Rewrite(styledOnly, "fuse", Path.GetDirectoryName(Path.GetDirectoryName(nxg)), keepTypedefCtl: true);
        var xml = dir.PathOf("styled.xml");
        var vi = dir.PathOf("styled.vi");
        await File.WriteAllTextAsync(xml, plan.Aixml);

        var composed = await new AixmlTools().ConvertAixmlToViAsync(
            xml, vi, checkExecutable: false);
        Assert.Equal(0, Res.Int(composed, "errorCode"));
        var report = JsonNode.Parse(composed)!["composerReport"] as JsonArray;
        var built = ControlLook.CustomByComposer(report).Select(b => b.Label).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["Numeric", "Numeric Out", "error in", "error out", "stop"], built);

        var back = dir.PathOf("styled-back.xml");
        Assert.True((await AixmlComposer.ReadAsync(setup, vi, back, 120, default)).Written);
        var types = ControlLook.TypesOf(XElement.Load(back));
        Assert.Equal("int32", types["Numeric"]);
        Assert.Equal("int32", types["Numeric Out"]);
        Assert.Equal("cluster{bool.status,int32.code,string.source}", types["error out"]);
        Assert.Equal("latched", (string?)XElement.Load(back).Descendants()
            .Single(e => (string?)e.Attribute("_name") == "stop").Attribute("style"));

        var colours = await ControlLook.ColoursAsync(setup,
            [vi, .. plan.Replacements.Select(r => r.Ctl).Distinct()], 120, default);
        var own = colours.Where(c => !string.Equals(c.Key, vi, StringComparison.OrdinalIgnoreCase))
                         .SelectMany(c => c.Value).ToHashSet();
        var foreign = colours[vi].Except(own).ToList();
        Assert.True(foreign.Count <= 1, "colours from no .ctl: " + string.Join(", ", foreign));
    }

    [Fact]
    public async Task The_catalogue_of_the_fuse_folder_names_type_class_and_direction()
    {
        if (AixmlComposer.Locate(out _) is null || NxgFolder() is not { } nxg) return;
        var (entries, problem) = await ControlLook.CatalogueAsync(nxg, 280, default);
        Assert.Null(problem);
        var numeric = entries!.Single(e => e.Name == "Numeric Indicator NI_NXG");
        Assert.Equal(("double", "stdNum", true), (numeric.Type, numeric.Class, numeric.Indicator));
        Assert.Equal("stdKnob", entries!.Single(e => e.Name == "Knob NI_NXG").Class);
        // the generic mapping picks what the role table picks for Fuse
        Assert.EndsWith(@"Numeric\Numeric Control NI_NXG.ctl", ControlLook.PickFromCatalogue(entries!, "int32", false, "n", false));
        Assert.EndsWith(@"Boolean\LED NI_NXG.ctl", ControlLook.PickFromCatalogue(entries!, "bool", true, "l", false));
        Assert.EndsWith(@"Boolean\Stop Button NI_NXG.ctl", ControlLook.PickFromCatalogue(entries!, "bool", false, "stop", false));
        Assert.EndsWith(@"Boolean\Push Button NI_NXG.ctl", ControlLook.PickFromCatalogue(entries!, "bool", false, "go", false));
        Assert.EndsWith(@"String\File Path Indicator NI_NXG.ctl", ControlLook.PickFromCatalogue(entries!, "path", true, "p", false));
        Assert.EndsWith(@"Error Out NI_NXG.ctl", ControlLook.PickFromCatalogue(entries!, "cluster{bool.status,int32.code,string.source}", true, "e", false));
    }
}
