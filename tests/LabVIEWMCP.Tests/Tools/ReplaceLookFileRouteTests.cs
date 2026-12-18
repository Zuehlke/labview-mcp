// ReplaceLookFileRouteTests.cs - lvai_replace_controls' `look` entries on the FILE route
// (2026-12-14): a front-panel Boolean replaced with another palette Boolean with no LabVIEW. The
// reference is LabVIEW 2026's own Replace ({LV.Control} Replace by Style, scripted) of the same
// control on the same VI: Fixtures/replace-look holds the two bases as LabVIEW saved them and one
// LabVIEW result per case. The control's ddo is compared uid-free; the right edges of the label,
// the caption and the ddo are left out - LabVIEW re-measures a label's width on Replace (one pixel
// less on these composed labels), which the file route does not (docs/custom-controls.md "Palette
// looks in the file"). SKIPS where the bundled interpreter is missing.
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

[Collection("StaleInMemoryGuard")]
public sealed class ReplaceLookFileRouteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lookfile-" + Guid.NewGuid().ToString("n")[..8]);

    public ReplaceLookFileRouteTests()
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

    private static string Fixture(string folder, string name) =>
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", folder, name);

    private static bool Ready() => PyLabview.Locate() is not null && StatusTools.ScriptsDirectory() is not null;

    private string Copy(string folder, string fixture)
    {
        var vi = Path.Combine(_dir, fixture);
        File.Copy(Fixture(folder, fixture), vi);
        return vi;
    }

    private async Task<(XDocument Fp, string Bd)> Heaps(string vi)
    {
        var dir = Path.Combine(_dir, "x-" + Guid.NewGuid().ToString("n")[..6]);
        var answer = JsonNode.Parse(await new PyLabviewTools(null!).ExtractAsync(vi, dir, annotate: false, 120, default))!;
        var main = answer["mainXml"]!.GetValue<string>();
        var b = Path.Combine(dir, Path.GetFileNameWithoutExtension(main));
        return (XDocument.Load(b + "_FPHb.xml"), await File.ReadAllTextAsync(b + "_BDHb.xml"));
    }

    /// <summary>The ddo of the control labelled <paramref name="label"/>, uid-free, without the right
    /// edges LabVIEW re-measures (label, caption, the ddo itself).</summary>
    private static string Ddo(XDocument fp, string label)
    {
        var ddo = fp.Descendants().Where(e => (string?)e.Attribute("class") == "fPDCO")
            .Select(w => w.Element("ddo")).Single(d => d is not null && d.Element("partsList")!.Elements()
                .Any(p => (string?)p.Element("partID") == "16" && (string?)p.Element("textRec")?.Element("text") == $"\"{label}\""))!;
        var copy = new XElement(ddo);
        foreach (var e in copy.DescendantsAndSelf()) e.Attribute("uid")?.Remove();
        var cut = new[] { copy.Element("bounds") }.Concat(copy.Element("partsList")!.Elements()
            .Where(p => (string?)p.Element("partID") is "16" or "82").Select(p => p.Element("bounds")));
        foreach (var b in cut.OfType<XElement>())
            b.Value = Regex.Replace(b.Value, @",\s*-?\d+\)$", ", *)");
        return Regex.Replace(copy.ToString(SaveOptions.DisableFormatting), @">\s+<", "><");
    }

    [Theory]
    [InlineData("Base Bool.vi", "Switch", "Vertical Slide Switch", "LabVIEW Switch Vertical Slide Switch.vi")]   // colours carried, body corner kept
    [InlineData("Base Bool.vi", "Slider", "Push Button", "LabVIEW Slider Push Button.vi")]                       // default TRUE: state index
    [InlineData("Base Bool.vi", "Lamp", "Square LED", "LabVIEW Lamp Square LED.vi")]                             // an indicator
    [InlineData("Base Text.vi", "OK", "Stop Button", "LabVIEW OK Stop Button.vi")]                               // the old Boolean text kept
    [InlineData("Base Text.vi", "stop", "Push Button", "LabVIEW stop Push Button.vi")]                           // the text dropped
    [InlineData("Base Text.vi", "Run", "Vertical Slide Switch", "LabVIEW Run Vertical Slide Switch.vi")]         // caption kept in front
    public async Task The_file_route_writes_what_LabVIEWs_Replace_saves(string fixture, string control, string look, string labview)
    {
        if (!Ready()) return;
        var vi = Copy("replace-look", fixture);
        var version = SaveVersions.Of(vi);
        var (_, bdBefore) = await Heaps(vi);
        var answer = JsonNode.Parse(await new ControlLookTools(null!).ReplaceControlsAsync(
            vi, replacementsJson: $"[{{\"control\":\"{control}\",\"look\":\"{look}\"}}]"))!;
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal("file", answer["route"]!.GetValue<string>());
        var entry = answer["looks"]!.AsArray().Single()!;
        Assert.True(entry["replaced"]!.GetValue<bool>());
        Assert.True(entry["typeKept"]!.GetValue<bool>());
        Assert.Equal(version, SaveVersions.Of(vi));
        Assert.False(BulkTools.ContainsCompiledCode(vi));
        var (fp, bd) = await Heaps(vi);
        Assert.Equal(bdBefore, bd);
        Assert.Equal(Ddo((await Heaps(Fixture("replace-look", labview))).Fp, control), Ddo(fp, control));
    }

    /// <summary>A file pinned to LabVIEW 20.0 stays 20.0; a control and an indicator in one rebuild.</summary>
    [Fact]
    public async Task A_pinned_VI_keeps_its_save_version()
    {
        if (!Ready()) return;
        var vi = Copy("replace-primitive", "Prim File 20.vi");
        Assert.Equal("20.0", SaveVersions.Of(vi));
        var answer = JsonNode.Parse(await new ControlLookTools(null!).ReplaceControlsAsync(
            vi, replacementsJson: """[{"control":"a","look":"Slide Switch"},{"control":"gate","look":"Square LED"}]"""))!;
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal(2, answer["looks"]!.AsArray().Count(e => e!["replaced"]!.GetValue<bool>()));
        Assert.Equal("20.0", SaveVersions.Of(vi));
        Assert.NotNull(answer["backupPath"]);
    }

    /// <summary>What the file route does not take is refused by name with route "file", the file untouched.</summary>
    [Theory]
    [InlineData("x", "Push Button", "notBoolean")]       // a numeric
    [InlineData("nope", "Push Button", "noSuchControl")]
    [InlineData("a", "Menu Ring", "ring")]                // a ring look: not the file route's
    public async Task What_the_file_route_does_not_take_is_refused_and_nothing_is_written(string control, string look, string reason)
    {
        if (!Ready()) return;
        var vi = Copy("replace-primitive", "Prim File 20.vi");
        var before = await File.ReadAllBytesAsync(vi);
        var answer = JsonNode.Parse(await new ControlLookTools(null!).ReplaceControlsAsync(
            vi, replacementsJson: $"[{{\"control\":\"{control}\",\"look\":\"{look}\"}}]", route: "file"))!;
        Assert.False(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        Assert.Equal(reason, answer["looks"]![0]!["refused"]!.GetValue<string>());
        Assert.Equal(before, await File.ReadAllBytesAsync(vi));
    }

    /// <summary>Measured 2026-12-15: the look a control has already rewrote its ddo (howGrow added) and
    /// answered `replaced`. Now `unchanged`, the call ok, the file byte for byte as it was.</summary>
    [Fact]
    public async Task The_look_a_control_has_already_writes_nothing()
    {
        if (!Ready()) return;
        var vi = Copy("replace-look", "Base Bool.vi");
        var before = await File.ReadAllBytesAsync(vi);
        var answer = JsonNode.Parse(await new ControlLookTools(null!).ReplaceControlsAsync(
            vi, replacementsJson: """[{"control":"Lamp","look":"Round LED"}]"""))!;
        Assert.True(answer["ok"]!.GetValue<bool>(), answer.ToJsonString());
        var entry = answer["looks"]!.AsArray().Single()!;
        Assert.True(entry["unchanged"]!.GetValue<bool>());
        Assert.False(entry["replaced"]!.GetValue<bool>());
        Assert.Contains("Nothing was written", answer["note"]!.GetValue<string>());
        Assert.Equal(before, await File.ReadAllBytesAsync(vi));
    }

    [Fact]
    public void A_note_never_claims_a_write_that_did_not_happen()
    {
        var refused = new JsonObject
        {
            ["ok"] = false, ["route"] = "file",
            ["looks"] = new JsonArray(new JsonObject { ["control"] = "a", ["replaced"] = false, ["refused"] = "ring" }),
        };
        Assert.StartsWith("NOTHING was replaced", ControlLookTools.LookNote(refused));
        var mixed = new JsonObject
        {
            ["ok"] = true, ["route"] = "file",
            ["looks"] = new JsonArray(new JsonObject { ["control"] = "a", ["replaced"] = true },
                                      new JsonObject { ["control"] = "b", ["replaced"] = false, ["unchanged"] = true }),
        };
        Assert.StartsWith("Replaced. Written into the file", ControlLookTools.LookNote(mixed));
    }

    [Theory]
    [InlineData("""[{"control":"a","look":"Push Button","ctl":"x.ctl"}]""", "EITHER ctl OR look")]
    [InlineData("""[{"control":"a"}]""", "EITHER ctl OR look")]
    [InlineData("""[{"control":"a","look":"Knob"}]""", "not a palette look")]
    [InlineData("""[{"control":"a","look":"Push Button"},{"control":"a","look":"Rocker"}]""", "twice")]
    public void A_look_entry_is_checked_before_anything_runs(string json, string fragment)
    {
        var (_, _, problem) = ControlLookTools.Parse(json, null);
        Assert.NotNull(problem);
        Assert.Contains(fragment, problem);
    }

    [Fact]
    public void A_look_resolves_without_its_modern_suffix_and_case()
    {
        var (_, looks, problem) = ControlLookTools.Parse("""[{"control":"a","look":"round led"}]""", null);
        Assert.Null(problem);
        Assert.Equal(("Round LED (modern)", "stdBool", 21012), (looks[0].Name, looks[0].Class, looks[0].StyleId));
    }

    [Fact]
    public async Task An_unknown_route_is_refused()
    {
        var vi = Copy("replace-primitive", "Prim File 20.vi");
        var answer = JsonNode.Parse(await new ControlLookTools(null!).ReplaceControlsAsync(
            vi, controlStyle: "fuse", route: "vi server"))!;
        Assert.Equal("badArguments", answer["errorKind"]?.GetValue<string>());
    }
}
