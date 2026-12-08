using System.Text.RegularExpressions;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Fakes;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A Boolean's or ring's palette LOOK, <c>look="Stop Button"</c> (issue #186, 2026-12-08). THE
/// FIXTURES are real: Fixtures/reader/looks/Palette Looks.vi was made by LabVIEW itself - New VI
/// Object with each style id, then Save Instrument (make_look_donor.py) - and holds the fourteen
/// catalogued looks plus two it does not carry (OK Button (system), Menu Ring (classic)); Looks
/// Composed.vi is a VI the composer built from look= and LabVIEW loaded executable, and its panel
/// image showed a Menu Ring, a Stop Button and a Round LED. The pylabview cases skip without the
/// bundled interpreter.
/// </summary>
public sealed class ControlLookTests
{
    private static string Fixture(string name) =>
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "reader", "looks", name);

    /// <summary>Label -> the look the reader must write; null for the composer's default look.</summary>
    private static readonly Dictionary<string, string?> PaletteLooks = new()
    {
        ["Boolean"] = null, ["Boolean 2"] = "Rocker", ["Boolean 3"] = "Vert Rocker", ["Boolean 4"] = null,
        ["Boolean 5"] = "Square LED (modern)", ["Boolean 6"] = "Horizontal Toggle Switch (modern)",
        ["Boolean 7"] = "Vertical Toggle Switch (modern)", ["Boolean 8"] = "Slide Switch",
        ["Boolean 9"] = "Vertical Slide Switch (modern)", ["OK Button"] = "OK Button (modern)",
        ["Cancel Button"] = "Cancel Button (modern)", ["stop"] = "Stop Button", ["Ring"] = null,
        ["Ring 2"] = "Menu Ring (modern)", ["Boolean 10"] = null, ["Ring 3"] = null,
    };

    private const string Probe = """
        <?xml version="1.0" encoding="UTF-8"?>
        <VI _name="Looks.vi" description="Look probe.">
          <Control _name="Speed" type="uint16" items="Off,Slow,Fast" style="Ring" look="Menu Ring" outputs="value:" uid="4200" uid_parent="root" value="1"/>
          <Indicator _name="Speed 2" type="uint16" items="Off,Slow,Fast" style="Ring" look="Menu Ring (modern)" inputs="value:" uid="4201" uid_parent="root" value="2"/>
          <Control _name="stop" type="bool" style="latchWhenReleased" look="Stop Button" outputs="value:" uid="4202" uid_parent="root" value="false"/>
          <Control _name="Lamp" type="bool" look="round led" outputs="value:" uid="4203" uid_parent="root" value="true"/>
          <Control _name="plain" type="bool" outputs="value:" uid="4204" uid_parent="root" value="false"/>
        </VI>
        """;

    private static async Task<(XElement Vi, string Text)> ReadAsync(string vi)
    {
        var setup = AixmlComposer.Locate(out _);
        Assert.NotNull(setup);
        var output = Path.Combine(Path.GetTempPath(), "look-" + Guid.NewGuid().ToString("n")[..8] + ".xml");
        try
        {
            var result = await AixmlComposer.ReadAsync(setup, vi, output, 120, default);
            Assert.True(result.Written, result.Message);
            return (XElement.Load(output), File.ReadAllText(output));
        }
        finally
        {
            try { File.Delete(output); } catch (IOException) { }
        }
    }

    private static string? LookOf(XElement vi, string label) =>
        (string?)vi.Descendants().Single(e => e.Name.LocalName is "Control" or "Indicator"
                                              && (string?)e.Attribute("_name") == label).Attribute("look");

    [Fact]
    public async Task The_reader_names_every_catalogued_look_LabVIEW_drew_and_notes_the_others()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var (vi, text) = await ReadAsync(Fixture("Palette Looks.vi"));

        foreach (var (label, look) in PaletteLooks)
            Assert.True(look == LookOf(vi, label), $"{label}: {LookOf(vi, label)}");
        Assert.Contains("'Boolean 10' is OK Button (system) (style id 3130)", text);
        Assert.Contains("'Ring 3' is Menu Ring (classic) (style id 3018)", text);

        var path = Path.Combine(Path.GetTempPath(), "look-notes-" + Guid.NewGuid().ToString("n")[..8] + ".xml");
        try
        {
            File.WriteAllText(path, text);
            var notCarried = ControlLooks.NotCarriedIn(path);
            Assert.NotNull(notCarried);
            Assert.Equal(2, notCarried!.Count);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task A_composed_look_reads_back_as_written()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        await using var server = await LvaiTestServer.StartAsync();
        var xml = server.TempPath("looks.xml");
        var vi = server.TempPath("looks.vi");
        await File.WriteAllTextAsync(xml, Probe);

        var composed = await new AixmlTools(server.Connection).ConvertAixmlToViAsync(
            xml, vi, checkExecutable: false, backend: "pylabview");
        Assert.Equal(0, Res.Int(composed, "errorCode"));

        var (back, _) = await ReadAsync(vi);
        Assert.Equal("Menu Ring (modern)", LookOf(back, "Speed"));
        Assert.Equal("Menu Ring (modern)", LookOf(back, "Speed 2"));
        Assert.Equal("Stop Button", LookOf(back, "stop"));
        Assert.Equal("Round LED (modern)", LookOf(back, "Lamp"));
        Assert.Null(LookOf(back, "plain"));
        // the action is style='s alone: the Stop Button's part latches, the probe says so too
        var stop = back.Descendants().Single(e => (string?)e.Attribute("_name") == "stop");
        Assert.Equal("latchWhenReleased", (string?)stop.Attribute("style"));
        Assert.Null((string?)back.Descendants().Single(e => (string?)e.Attribute("_name") == "Lamp").Attribute("style"));
    }

    [Fact]
    public async Task The_fixture_the_composer_built_reads_back_with_its_looks()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var (vi, _) = await ReadAsync(Fixture("Looks Composed.vi"));
        Assert.Equal("Menu Ring (modern)", LookOf(vi, "Speed"));
        Assert.Equal("Stop Button", LookOf(vi, "Running"));
        Assert.Equal("Round LED (modern)", LookOf(vi, "Lamp"));
    }

    [Theory]
    [InlineData("look=\"Menu Ring\"", "look=\"Fancy Ring\"", "is not one the composer knows")]
    [InlineData("look=\"round led\"", "look=\"Menu Ring\"", "is a ring's - it needs style")]
    [InlineData("look=\"Menu Ring\"", "look=\"Stop Button\"", "is a Boolean's, not a NumUInt16's")]
    public async Task The_composer_refuses_a_bad_look_by_name(string from, string to, string named)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        await using var server = await LvaiTestServer.StartAsync();
        var xml = server.TempPath("look-bad.xml");
        await File.WriteAllTextAsync(xml, Probe.Replace(from, to, StringComparison.Ordinal));

        var composed = await new AixmlTools(server.Connection).ConvertAixmlToViAsync(
            xml, server.TempPath("look-bad.vi"), checkExecutable: false, backend: "pylabview");

        Assert.NotEqual(0, Res.Int(composed, "errorCode"));
        Assert.Contains(named, Res.Str(composed, "errorMessage"));
    }

    [Fact]
    public void A_bad_look_is_an_error_and_a_look_on_a_constant_a_warning()
    {
        var xml = Probe
            .Replace("look=\"Menu Ring\"", "look=\"Fancy Ring\"", StringComparison.Ordinal)
            .Replace("look=\"round led\"", "look=\"Menu Ring\"", StringComparison.Ordinal)
            .Replace("</VI>", """
                  <Control _name="n" type="double" look="Stop Button" outputs="value:" uid="4205" uid_parent="root" value="0"/>
                  <Constant _name="k" type="bool" look="Stop Button" outputs="value:" uid="4206" uid_parent="root" value="false"/></VI>
                """, StringComparison.Ordinal);

        var findings = AixmlCheck.Check(xml).Where(f => f.Code.StartsWith("look", StringComparison.Ordinal))
            .Select(f => (f.Code, f.Uid, f.Severity)).OrderBy(f => f.Uid).ToList();

        var expected = new (string, string?, AixmlCheck.Severity)[]
        {
            ("lookUnknown", "4200", AixmlCheck.Severity.Error),
            ("lookWrongType", "4203", AixmlCheck.Severity.Error),
            ("lookWrongType", "4205", AixmlCheck.Severity.Error),
            ("lookOnConstant", "4206", AixmlCheck.Severity.Warning),
        };
        Assert.Equal(expected, findings);
        Assert.Empty(AixmlCheck.Check(Probe).Where(f => f.Code.StartsWith("look", StringComparison.Ordinal)));
    }

    private static readonly Regex Entry = new(@"""([^""]+)"":\s*\(""(std\w+)"",\s*(\d+)\)", RegexOptions.Compiled);

    private static Dictionary<string, (string, int)> Table(string text, string start)
    {
        var i = text.IndexOf(start, StringComparison.Ordinal);
        Assert.True(i >= 0, start);
        var body = text[i..text.IndexOf('}', i)];
        return Entry.Matches(body).ToDictionary(m => m.Groups[1].Value,
            m => (m.Groups[2].Value, int.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture)));
    }

    /// <summary>The composer, the lint and the check name the same looks, or they drift (CLAUDE.md).</summary>
    [Fact]
    public void The_composer_the_lint_and_the_check_know_the_same_looks()
    {
        var composer = Table(File.ReadAllText(Path.Combine(RepoTree.Root, "scripts", "aixml-pylabview", "aixml2vi.py")),
                             "CONTROL_LOOKS = {");
        var lint = Table(File.ReadAllText(Path.Combine(RepoTree.Root, "scripts", "aixml_lint.py")), "CONTROL_LOOKS = {");
        var check = ControlLooks.Names.ToDictionary(kv => kv.Key, kv => (kv.Value.Class, kv.Value.StyleId));

        Assert.Equal(check.OrderBy(k => k.Key), composer.OrderBy(k => k.Key));
        Assert.Equal(check.OrderBy(k => k.Key), lint.OrderBy(k => k.Key));
    }

    /// <summary>Every look the composer builds beyond its default has a part harvested for it.</summary>
    [Fact]
    public void Every_look_but_the_default_has_its_part()
    {
        var parts = Path.Combine(RepoTree.Root, "scripts", "aixml-pylabview", "parts");
        foreach (var (name, (cls, id)) in ControlLooks.Names)
        {
            if (name == "Text Ring (modern)") continue;     // the stdRing default, both directions
            Assert.True(Directory.EnumerateFiles(parts, $"fpdco__{cls}@{id}__*.xml").Any(), name);
        }
    }

    [Fact]
    public void A_look_resolves_without_its_modern_suffix_and_case()
    {
        Assert.Equal("Menu Ring (modern)", ControlLooks.Resolve("menu ring"));
        Assert.Equal("Stop Button", ControlLooks.Resolve("STOP BUTTON"));
        Assert.Null(ControlLooks.Resolve("Menu Ring (classic)"));
        Assert.Null(ControlLooks.Resolve(""));
    }

    [Fact]
    public void On_grpc_the_look_is_stripped_and_the_controls_named()
    {
        var (aixml, ignored, stripped) = FrontPanelState.Strip(Probe);

        Assert.True(stripped);
        Assert.DoesNotContain("look=", aixml);
        Assert.Equal(["Speed", "Speed 2", "stop", "Lamp"], ignored);
    }
}
