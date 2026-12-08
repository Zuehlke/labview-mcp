using System.Text;
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// lvai_generate_vi's constant tidy and icon, done by the COMPOSER on pylabview (2026-12-04)
/// instead of by a LabVIEW save: a pinned save version survives both. The semantics were
/// measured against LabVIEW's own helpers file for file - every label LabVIEW hid, the composer
/// hides; the icon's icl8, icl4 and ICON came out pixel-identical to LabVIEW's Set VI Icon and
/// LabVIEW read the same icon back (docs/aixml-reference.md "Constant tidy", docs/class-icons.md).
/// The compose cases SKIP where the bundled interpreter or the composer is missing.
/// </summary>
public sealed class ComposerTidyAndIconTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tidyicon-" + Guid.NewGuid().ToString("n")[..8]);

    public ComposerTidyAndIconTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private const string Probe = """
        <VI _name="Probe.vi" description="Tidy and icon probe.">
          <Constant _name="offset" type="double" uid="4200" uid_parent="root" value="2" outputs="value:4200.value" />
          <Constant _name="separator" type="string" uid="4201" uid_parent="root" value="&#10;" outputs="value:4201.value" />
          <Constant _name="values" type="array{double}" uid="4202" uid_parent="root" value="[1,2,3]" outputs="value:4202.value" />
          <Control _name="x" type="double" uid="4203" uid_parent="root" value="0" outputs="value:4203.value" />
          <Node _name="Add" uid="4204" uid_parent="root" inputs="x:4203.value,y:4200.value" outputs="x+y:4204.out" />
          <Indicator _name="y" type="double" uid="4205" uid_parent="root" value="0" inputs="value:4204.out" />
          <Indicator _name="s" type="string" uid="4206" uid_parent="root" value="" inputs="value:4201.value" />
          <Indicator _name="a" type="array{double}" uid="4207" uid_parent="root" value="[]" inputs="value:4202.value" />
        </VI>
        """;

    private async Task<(AixmlComposer.Result Result, string Vi)?> ComposeAsync(string name, (string, string)? icon)
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return null;
        var xml = Path.Combine(_dir, name + ".xml");
        var vi = Path.Combine(_dir, name + ".vi");
        await File.WriteAllTextAsync(xml, Probe);
        var before = AixmlComposer.Icon.Value;
        AixmlComposer.Icon.Value = icon;
        try { return (await AixmlComposer.ComposeAsync(setup, xml, vi, [], 300, default), vi); }
        finally { AixmlComposer.Icon.Value = before; }
    }

    private static bool HoldsResourceType(string vi, string type) =>
        Encoding.ASCII.GetString(File.ReadAllBytes(vi)).Contains(type, StringComparison.Ordinal);

    [Fact]
    public async Task The_composer_tidies_the_constants_and_writes_the_icon_it_is_given()
    {
        var drawn = DefaultIcon.RenderForComposer(Path.Combine(_dir, "Probe.vi"), "PRB|TIDY", DefaultIcon.Kind.Plain,
                                                  owner: null, Path.Combine(_dir, "icon"));
        Assert.NotNull(drawn);
        if (await ComposeAsync("Probe", (Path.Combine(_dir, "Probe.vi"), drawn!.Value.Png)) is not { } got) return;
        Assert.True(got.Result.Written, got.Result.Message);

        var report = new JsonArray([.. got.Result.Report.Select(r => (JsonNode)r)]);
        var tidy = BulkTools.ComposedTidyStep(report);
        Assert.True(tidy["ok"]!.GetValue<bool>(), tidy.ToJsonString());
        Assert.Equal(3, tidy["constants"]!.GetValue<int>());
        Assert.Equal(3, tidy["labelsHidden"]!.GetValue<int>());
        Assert.Equal(1, tidy["stringsAsCodes"]!.GetValue<int>());
        Assert.Equal(1, tidy["arraysSized"]!.GetValue<int>());

        var icon = DefaultIcon.ComposedStep(report, got.Vi, drawn.Value.Lines, kept: false);
        Assert.NotNull(icon);
        Assert.True(icon!["composed"]!.GetValue<bool>());
        // the skeleton carries no 4-bit icon; LabVIEW's Set VI Icon writes one, and so does the composer
        Assert.True(HoldsResourceType(got.Vi, "icl4"));
    }

    [Fact]
    public async Task A_VI_composed_under_another_path_does_not_get_the_icon()
    {
        var drawn = DefaultIcon.RenderForComposer(Path.Combine(_dir, "Probe.vi"), null, DefaultIcon.Kind.Plain,
                                                  owner: null, Path.Combine(_dir, "icon2"));
        // the icon is for Probe.vi; a helper composed in the same flow is Helper.vi
        if (await ComposeAsync("Helper", (Path.Combine(_dir, "Probe.vi"), drawn!.Value.Png)) is not { } got) return;
        Assert.True(got.Result.Written, got.Result.Message);
        Assert.Null(DefaultIcon.ComposedStep(new JsonArray([.. got.Result.Report.Select(r => (JsonNode)r)]),
                                             got.Vi, drawn.Value.Lines, kept: false));
        Assert.False(HoldsResourceType(got.Vi, "icl4"));
    }

    [Fact]
    public void An_icon_of_none_is_not_drawn_and_a_kept_icon_is_used_as_it_is()
    {
        Assert.Null(DefaultIcon.RenderForComposer(Path.Combine(_dir, "X.vi"), "none", DefaultIcon.Kind.Plain,
                                                  owner: null, Path.Combine(_dir, "none")));
        Assert.Null(BulkTools.ComposerIcon(Path.Combine(_dir, "X.vi"), "none", keptIcon: null));

        var kept = Path.Combine(_dir, "kept.png");
        File.WriteAllBytes(kept, [1]);
        var chosen = BulkTools.ComposerIcon(Path.Combine(_dir, "X.vi"), null, kept);
        Assert.Equal(kept, chosen!.Value.Png);
        Assert.Null(chosen.Value.Lines);
        Assert.Null(chosen.Value.Folder);   // the caller's own temp folder, not deleted by the step
    }

    [Fact]
    public void The_tidy_step_reads_the_composer_report_and_says_when_there_is_none()
    {
        var step = BulkTools.ComposedTidyStep(new JsonArray(
            "constants tidied: 5 of 6 labels hidden, 2 strings as codes, 1 arrays sized"));
        Assert.True(step["ok"]!.GetValue<bool>());
        Assert.Equal(5, step["labelsHidden"]!.GetValue<int>());
        Assert.Equal(6, step["constants"]!.GetValue<int>());
        Assert.Null(step["clustersAsIcons"]);   // a line written before 2026-12-08

        var icons = BulkTools.ComposedTidyStep(new JsonArray(
            "constants tidied: 5 of 6 labels hidden, 2 strings as codes, 1 arrays sized, 3 clusters as icons"));
        Assert.Equal(3, icons["clustersAsIcons"]!.GetValue<int>());
        Assert.Equal(1, icons["arraysSized"]!.GetValue<int>());

        var skipped = BulkTools.ComposedTidyStep(new JsonArray("constants tidied: skipped (AIXML2VI_NO_TIDY)"));
        Assert.True(skipped["ok"]!.GetValue<bool>());
        Assert.True(skipped["skipped"]!.GetValue<bool>());

        var missing = BulkTools.ComposedTidyStep(new JsonArray("something else"));
        Assert.False(missing["ok"]!.GetValue<bool>());
    }
}
