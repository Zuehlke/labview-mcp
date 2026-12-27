// TipStripTests.cs - a front-panel control's TIP STRIP: read from a VI LabVIEW saved, composed from
// tipStrip=, and written into an existing VI by lvai_set_vi_descriptions. No LabVIEW needed; SKIPS
// where the bundled interpreter or the composer is missing.
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The fixture <c>Fixtures/reader/tip-strip/Tip Saved.vi</c> is REAL: composed from AIXML, then its
/// texts written through VI Server (<c>Tip Strip</c>, <c>Description</c>) and saved by LabVIEW 2026
/// (2026-12-24). It holds a tip strip with and without a description, on a cluster and on a typedef
/// instance, and a description whose tip strip was written empty.
/// </summary>
[Collection("StaleInMemoryGuard")]
public sealed class TipStripTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tipstrip-" + Guid.NewGuid().ToString("n")[..8]);

    public TipStripTests()
    {
        Directory.CreateDirectory(_dir);
        StaleInMemoryGuard.Override = () => Task.FromResult<Dictionary<string, (string, bool)>?>(
            new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase));
    }

    public void Dispose()
    {
        StaleInMemoryGuard.Override = null;
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static bool Ready() =>
        PyLabview.Locate() is not null && StatusTools.ScriptsDirectory() is not null
        && AixmlComposer.Locate(out _) is not null;

    private string Saved()
    {
        var target = Path.Combine(_dir, "Tip Saved.vi");
        File.Copy(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "reader", "tip-strip", "Tip Saved.vi"), target);
        return target;
    }

    /// <summary>label -> (description, tipStrip) as the reader writes them, null for no attribute.</summary>
    private async Task<Dictionary<string, (string?, string?)>> TextsAsync(string vi)
    {
        var output = Path.Combine(_dir, Guid.NewGuid().ToString("n")[..8] + ".xml");
        var result = await AixmlComposer.ReadAsync(AixmlComposer.Locate(out _)!, vi, output, 120, default);
        Assert.True(result.Written, result.Message);
        return XElement.Load(output).Elements().Where(e => e.Name.LocalName is "Control" or "Indicator")
            .ToDictionary(e => (string)e.Attribute("_name")!,
                          e => ((string?)e.Attribute("description"), (string?)e.Attribute("tipStrip")));
    }

    private static async Task<JsonNode> SetAsync(string vi, string controls, string? description = null)
    {
        var entry = new JsonObject { ["viPath"] = vi, ["controls"] = JsonNode.Parse(controls) };
        if (description is not null) entry["description"] = description;
        return JsonNode.Parse(await new ViDescriptionTools().SetViDescriptionsAsync(new JsonArray(entry).ToJsonString()))!;
    }

    [Fact]
    public async Task The_reader_reads_what_LabVIEW_saved()
    {
        if (!Ready()) return;
        var texts = await TextsAsync(Saved());

        Assert.Equal((null, "Just a tip"), texts["Tip Only"]);
        Assert.Equal(("New text.", "Tip B"), texts["Both"]);
        Assert.Equal(("Keep me.", null), texts["Desc Only"]);
        Assert.Equal(("Höhe", "Grösse in µm\\2C 5 €"), texts["Umlaut"]);
        Assert.Equal((null, "Group tip"), texts["Grp"]);
        Assert.Equal(("Mode text", "Mode tip"), texts["Mode"]);
    }

    /// <summary>Every character that has a spelling of its own on the way: a quote, a comma, a
    /// colon, a backslash, a line break, an ampersand and text outside ASCII.</summary>
    [Fact]
    public async Task A_composed_tip_strip_comes_back_as_written()
    {
        if (!Ready()) return;
        const string odd = "Say \"yes\" & <go>\\2C C\\3A\\\\temp\\0AGrösse 5 €";
        var xml = Path.Combine(_dir, "tip.xml");
        new XElement("VI", new XAttribute("_name", "Tip.vi"), new XAttribute("description", "Tip strips."),
            Panel("Control", "Only", "4200", null, odd), Panel("Control", "Both", "4201", "Text.", "Tip."),
            Panel("Indicator", "Out", "4202", "Shown.", "Result")).Save(xml);
        var vi = Path.Combine(_dir, "Tip.vi");

        var composed = await new AixmlTools().ConvertAixmlToViAsync(xml, vi, checkExecutable: false);

        Assert.True(File.Exists(vi), composed);
        var texts = await TextsAsync(vi);
        Assert.Equal((null, odd), texts["Only"]);
        Assert.Equal(("Text.", "Tip."), texts["Both"]);
        Assert.Equal(("Shown.", "Result"), texts["Out"]);

        // The reader forgives what an older composer wrote for a quote; the tool reads the file as
        // it is. LabVIEW showed `&#x22;alle&#x22;` on the panel while a reader round trip was green.
        var strict = await SetAsync(vi, """[{"control":"Only","description":"a \"b\""},{"control":"Both","tipStrip":"x"}]""");
        Assert.Equal("Say \"yes\" & <go>, C:\\temp\nGrösse 5 €",
                     strict["results"]![0]!["controls"]![0]!["tipStripBefore"]!.GetValue<string>());
        strict = await SetAsync(vi, """[{"control":"Only","tipStrip":""}]""");
        Assert.Equal("a \"b\"", strict["results"]![0]!["controls"]![0]!["descriptionBefore"]!.GetValue<string>());
    }

    private static XElement Panel(string tag, string name, string uid, string? description, string tip) => new(tag,
        new XAttribute("_name", name), new XAttribute("type", "string"), new XAttribute("value", ""),
        new XAttribute(tag == "Control" ? "outputs" : "inputs", "value:"), new XAttribute("uid", uid),
        new XAttribute("uid_parent", "root"), new XAttribute("tipStrip", tip),
        description is null ? null : new XAttribute("description", description));

    /// <summary>One text is written, the other kept; "" clears; a typedef's body takes the text; and
    /// a control nobody named, the VI's description, version and icon stay.</summary>
    [Fact]
    public async Task The_tool_writes_tip_strips_into_an_existing_VI()
    {
        if (!Ready()) return;
        var vi = Saved();
        var (version, icon, description) = (SaveVersions.Of(vi), ViFile.IconHash(vi), ViFile.Description(vi));

        var answer = await SetAsync(vi, """
            [{"control":"Desc Only","tipStrip":"Added: \"quoted\", 5 °C"},
             {"control":"Both","tipStrip":""},
             {"control":"Mode","tipStrip":"New mode tip"},
             {"control":"Grp","description":"Group text"},
             {"control":"Grp.Text","tipStrip":"Field tip","description":"Line 1\nLine 2"}]
            """);

        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("Tip B", answer["results"]![0]!["controls"]![1]!["tipStripBefore"]!.GetValue<string>());
        var texts = await TextsAsync(vi);
        Assert.Equal(("Keep me.", "Added\\3A \"quoted\"\\2C 5 °C"), texts["Desc Only"]);
        Assert.Equal(("New text.", null), texts["Both"]);
        Assert.Equal(("Mode text", "New mode tip"), texts["Mode"]);
        Assert.Equal(("Group text", "Group tip"), texts["Grp"]);
        Assert.Equal((null, "Just a tip"), texts["Tip Only"]);
        Assert.Equal(version, SaveVersions.Of(vi));
        Assert.Equal(icon, ViFile.IconHash(vi));
        Assert.Equal(description, ViFile.Description(vi));
        Assert.False(BulkTools.ContainsCompiledCode(vi));

        // AIXML has no place for a field's texts, so the field is read back by the tool itself
        var again = await SetAsync(vi, """[{"control":"Grp.Text","tipStrip":"x"}]""", "The VI's own.");
        var field = again["results"]![0]!["controls"]![0]!;
        Assert.Equal("Field tip", field["tipStripBefore"]!.GetValue<string>());
        Assert.Equal("Line 1\nLine 2", field["descriptionBefore"]!.GetValue<string>());
        Assert.Equal("The VI's own.", ViFile.Description(vi));
    }

    [Theory]
    [InlineData("Nope")]
    [InlineData("Grp.Nope")]
    public async Task An_unknown_control_writes_nothing(string control)
    {
        if (!Ready()) return;
        var vi = Saved();
        var before = File.ReadAllBytes(vi);

        var answer = await SetAsync(vi, $$"""[{"control":"Both","tipStrip":"x"},{"control":"{{control}}","tipStrip":"x"}]""");

        var result = answer["results"]![0]!;
        Assert.False(answer["ok"]!.GetValue<bool>());
        Assert.Equal("controlNotFound", result["errorKind"]!.GetValue<string>());
        Assert.Contains("Umlaut", result["detail"]!["controls"]!.AsArray().Select(c => c!.GetValue<string>()));
        Assert.Equal(before, File.ReadAllBytes(vi));
    }

    [Theory]
    [InlineData("""[{"control":"Both"}]""", "badArguments")]
    [InlineData("""[{"tipStrip":"x"}]""", "badArguments")]
    [InlineData("""[]""", "badArguments")]
    [InlineData("""[{"control":"Both","tip":"x"}]""", "badArguments")]
    [InlineData("""[{"control":"Both","tipStrip":"x"},{"control":"Both","tipStrip":"y"}]""", "badArguments")]
    [InlineData("""[{"control":"Both","tipStrip":"a → b"}]""", "textNotCp1252")]
    public async Task A_controls_list_that_cannot_be_written_is_refused_before_any_file(string controls, string kind) =>
        Assert.Equal(kind, (await SetAsync(Saved(), controls))["errorKind"]!.GetValue<string>());

    [Fact]
    public async Task The_LabVIEW_route_refuses_controls()
    {
        var entry = new JsonArray(new JsonObject
        {
            ["viPath"] = Saved(),
            ["controls"] = JsonNode.Parse("""[{"control":"Both","tipStrip":"x"}]"""),
        });
        var answer = JsonNode.Parse(await new ViDescriptionTools()
            .SetViDescriptionsAsync(entry.ToJsonString(), route: "labview"))!;
        Assert.Equal("badArguments", answer["errorKind"]!.GetValue<string>());
        Assert.Contains("file", answer["error"]!.GetValue<string>());
    }

    [Fact]
    public void A_tip_strip_on_a_constant_is_a_warning()
    {
        var findings = AixmlCheck.Check("""
            <VI _name="T.vi" description="d">
              <Constant _name="k" type="double" tipStrip="t" outputs="value:" uid="4205" uid_parent="root" value="0"/>
              <Control _name="c" type="double" tipStrip="t" outputs="value:" uid="4206" uid_parent="root" value="0"/>
            </VI>
            """).Where(f => f.Code == "frontPanelStateOnConstant").ToList();
        Assert.Equal("4205", Assert.Single(findings).Uid);
    }
}
