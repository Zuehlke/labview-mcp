using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Fakes;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A control's CAPTION, <c>caption="text"</c> (shown, label hidden) and <c>caption="text"
/// captionVisible="false"</c> (hidden, its own text) on Control and Indicator (measured on LabVIEW
/// 2026, 2026-12-01; docs/aixml-reference.md "Caption"). THE FIXTURES are real: Fixtures/reader/caption
/// holds captions patched in, the same VI after LabVIEW's own save, a VI composed from AIXML and the
/// same after {LV.Control} Replace with a typedef - VI Server read every caption of all four as
/// written. The pylabview cases skip without the bundled interpreter.
/// </summary>
public sealed class CaptionTests
{
    private static string Fixture(string name) =>
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "reader", "caption", name);

    private static readonly Dictionary<string, (string? Caption, string? Visible)> Patched = new()
    {
        ["num A"] = ("Speed [m/s]", null), ["num B"] = ("hidden caption", "false"),
        ["bool A"] = ("Motor on", null), ["str A"] = ("A much longer caption text", null),
    };

    private static readonly Dictionary<string, (string? Caption, string? Visible)> Composed = new()
    {
        ["num cap"] = ("Speed [m/s]", null), ["bool cap"] = ("Motor on", null),
        ["str cap"] = ("A much longer caption text, with comma: and colon", null),
        ["num hidcap"] = ("hidden prompt", "false"), ["td cap"] = ("Typedef caption", null),
        ["dis cap"] = ("Disabled one", null), ["out cap"] = ("Result [m/s]", null),
    };

    private const string Probe = """
        <?xml version="1.0" encoding="UTF-8"?>
        <VI _name="Caption.vi" description="Caption probe.">
          <Control _name="speed" type="double" caption="Speed [m/s], max: 10" outputs="value:" uid="4200" uid_parent="root" value="0"/>
          <Control _name="prompt" type="string" caption="Enter a name" captionVisible="false" outputs="value:" uid="4201" uid_parent="root" value=""/>
          <Control _name="run" type="bool" caption="Motor on" disabled="true" outputs="value:" uid="4202" uid_parent="root" value="false"/>
          <Indicator _name="plain" type="double" inputs="value:" uid="4203" uid_parent="root" value="0"/>
        </VI>
        """;

    private static async Task<XElement> ReadAsync(string vi)
    {
        var setup = AixmlComposer.Locate(out _);
        Assert.NotNull(setup);
        var output = Path.Combine(Path.GetTempPath(), "caption-" + Guid.NewGuid().ToString("n")[..8] + ".xml");
        try
        {
            var result = await AixmlComposer.ReadAsync(setup, vi, output, 120, default);
            Assert.True(result.Written, result.Message);
            return XElement.Load(output);
        }
        finally
        {
            try { File.Delete(output); } catch (IOException) { }
        }
    }

    /// <summary>(caption, captionVisible) of a control, the caption unescaped as AIXML text.</summary>
    private static (string?, string?) CaptionOf(XElement vi, string label)
    {
        var el = vi.Descendants().Single(e => e.Name.LocalName is "Control" or "Indicator"
                                              && (string?)e.Attribute("_name") == label);
        var caption = (string?)el.Attribute("caption");
        return (caption?.Replace("\\2C", ",", StringComparison.Ordinal).Replace("\\3A", ":", StringComparison.Ordinal),
                (string?)el.Attribute("captionVisible"));
    }

    [Theory]
    [InlineData("Caption Patched.vi")]
    [InlineData("Caption Saved.vi")]
    [InlineData("Caption Composed.vi")]
    [InlineData("Caption Replaced.vi")]
    public async Task The_reader_writes_every_caption_LabVIEW_read_and_none_of_the_noise(string fixture)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var vi = await ReadAsync(Fixture(fixture));
        var wanted = fixture.Contains("Patched") || fixture.Contains("Saved") ? Patched : Composed;
        // Caption Saved.vi carries a hidden caption equal to the label on EVERY other control
        // (what reading Caption.Text through VI Server leaves behind): none of them is emitted
        foreach (var el in vi.Descendants().Where(e => e.Name.LocalName is "Control" or "Indicator"))
        {
            var label = (string)el.Attribute("_name")!;
            var want = wanted.GetValueOrDefault(label, (null, null));
            Assert.True(want == CaptionOf(vi, label), $"{fixture} {label}: {CaptionOf(vi, label)}");
        }
    }

    [Fact]
    public async Task A_composed_caption_reads_back_as_written()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        await using var server = await LvaiTestServer.StartAsync();
        var xml = server.TempPath("caption.xml");
        var vi = server.TempPath("caption.vi");
        await File.WriteAllTextAsync(xml, Probe);

        var composed = await new AixmlTools(server.Connection).ConvertAixmlToViAsync(
            xml, vi, checkExecutable: false, backend: "pylabview");
        Assert.Equal(0, Res.Int(composed, "errorCode"));

        var back = await ReadAsync(vi);
        Assert.Equal(("Speed [m/s], max: 10", null), CaptionOf(back, "speed"));
        Assert.Equal(("Enter a name", "false"), CaptionOf(back, "prompt"));
        Assert.Equal(("Motor on", null), CaptionOf(back, "run"));
        Assert.Equal("true", (string?)back.Descendants().Single(e => (string?)e.Attribute("_name") == "run").Attribute("disabled"));
        Assert.Equal((null, null), CaptionOf(back, "plain"));
    }

    [Theory]
    [InlineData("caption=\"Speed [m/s], max: 10\"", "caption=\"\"", "caption=\"\"")]
    [InlineData("caption=\"Enter a name\" captionVisible=\"false\"", "captionVisible=\"false\"", "without caption=")]
    [InlineData("captionVisible=\"false\"", "captionVisible=\"no\"", "captionVisible='no'")]
    public async Task The_composer_refuses_a_bad_caption_by_name(string from, string to, string named)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        await using var server = await LvaiTestServer.StartAsync();
        var xml = server.TempPath("caption-bad.xml");
        await File.WriteAllTextAsync(xml, Probe.Replace(from, to, StringComparison.Ordinal));

        var composed = await new AixmlTools(server.Connection).ConvertAixmlToViAsync(
            xml, server.TempPath("caption-bad.vi"), checkExecutable: false, backend: "pylabview");

        Assert.NotEqual(0, Res.Int(composed, "errorCode"));
        Assert.Contains(named, Res.Str(composed, "errorMessage"));
    }

    /// <summary>The composer's part against LabVIEW's own save and Replace (Python\test_caption.py).</summary>
    [Fact]
    public async Task The_composer_writes_the_part_LabVIEWs_save_keeps()
    {
        var bundle = PyLabview.Locate();
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_caption.py");
        if (bundle is null) return;

        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 60, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
        Assert.Contains("OK", run.StdErr);
    }

    [Fact]
    public void A_bad_caption_is_an_error_and_a_caption_on_a_constant_a_warning()
    {
        var xml = Probe
            .Replace("caption=\"Speed [m/s], max: 10\"", "caption=\"\"", StringComparison.Ordinal)
            .Replace("caption=\"Motor on\"", "captionVisible=\"false\"", StringComparison.Ordinal)
            .Replace("</VI>", """
                  <Control _name="odd" type="bool" caption="c" captionVisible="maybe" outputs="value:" uid="4204" uid_parent="root" value="false"/>
                  <Constant _name="k" type="double" caption="c" outputs="value:" uid="4205" uid_parent="root" value="0"/></VI>
                """, StringComparison.Ordinal);

        var findings = AixmlCheck.Check(xml)
            .Where(f => f.Code.StartsWith("frontPanelState", StringComparison.Ordinal) || f.Code.StartsWith("caption", StringComparison.Ordinal))
            .Select(f => (f.Code, f.Uid, f.Severity)).OrderBy(f => f.Uid).ToList();

        var expected = new (string, string?, AixmlCheck.Severity)[]
        {
            ("captionEmpty", "4200", AixmlCheck.Severity.Error),
            ("captionVisibleWithoutCaption", "4202", AixmlCheck.Severity.Error),
            ("frontPanelStateUnknown", "4204", AixmlCheck.Severity.Error),
            ("frontPanelStateOnConstant", "4205", AixmlCheck.Severity.Warning),
        };
        Assert.Equal(expected, findings);
        Assert.Empty(AixmlCheck.Check(Probe).Where(f => f.Code.StartsWith("caption", StringComparison.Ordinal)
                                                        || f.Code.StartsWith("frontPanelState", StringComparison.Ordinal)));
    }

    /// <summary>The lint carries the same rules, or the two drift (CLAUDE.md).</summary>
    [Fact]
    public void The_lint_carries_the_same_rules()
    {
        var lint = File.ReadAllText(Path.Combine(RepoTree.Root, "scripts", "aixml_lint.py"));
        Assert.Contains("caption-empty", lint);
        Assert.Contains("caption-visible-without-caption", lint);
        Assert.Contains("""
            "captionVisible": ("true", "false")}
            """, lint);
        Assert.Equal(["true", "false"], FrontPanelState.Values["captionVisible"]);
        var composer = File.ReadAllText(Path.Combine(RepoTree.Root, "scripts", "aixml-pylabview", "aixml2vi.py"));
        Assert.Contains("""CAPTION_VISIBLE = ("true", "false")""", composer);
    }

    [Fact]
    public void On_grpc_the_caption_is_stripped_and_the_controls_named()
    {
        var (aixml, ignored, stripped) = FrontPanelState.Strip(Probe);

        Assert.True(stripped);
        Assert.DoesNotContain(" caption=", aixml);
        Assert.DoesNotContain("captionVisible=", aixml);
        Assert.DoesNotContain("disabled=", aixml);
        Assert.Equal(["speed", "prompt", "run"], ignored);
        Assert.Contains("""<Control _name="speed" type="double" outputs="value:" """, aixml);

        var answer = BulkTools.WithFrontPanelStateIgnored("""{ "ok": true, "note": "Done." }""", ignored);
        var o = JsonNode.Parse(answer)!.AsObject();
        Assert.Equal(3, o["frontPanelStateIgnored"]!.AsArray().Count);
        Assert.Contains("caption=", (string?)o["note"]);
    }
}
