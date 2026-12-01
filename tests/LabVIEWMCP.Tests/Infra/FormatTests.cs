using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Fakes;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A numeric's DISPLAY FORMAT, <c>format="%.2f"</c> on Control and Indicator (measured on LabVIEW
/// 2026, 2026-12-01; docs/aixml-reference.md "Display format"). THE FIXTURES are real:
/// Fixtures/reader/format holds formats patched in, the same VI after LabVIEW's own save, a VI
/// composed from AIXML, the same after {LV.Control} Replace with a plain and a STRICT typedef, and
/// a strict instance patched and saved by LabVIEW - VI Server's Numeric Text.Format String read
/// every format of all of them as listed. The pylabview cases skip without the bundled interpreter.
/// </summary>
public sealed class FormatTests
{
    private static string Fixture(string name) =>
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "reader", "format", name);

    private static readonly Dictionary<string, string> Patched = new()
    {
        ["num A"] = "%.2f", ["num B"] = "%.2p", ["num C"] = "%.1f VA", ["num D"] = "%#.3g",
        ["td A"] = "%.3f", ["td B"] = "%_4g",
    };

    private static readonly Dictionary<string, string> Composed = new()
    {
        ["hex"] = "%x", ["bin"] = "%b", ["oct"] = "%o", ["dec"] = "%d", ["si"] = "%.2p", ["va"] = "%.1f VA",
        ["out"] = "%#.4g", ["txt"] = "%.2f A, max: 9", ["td"] = "%.3f", ["tds"] = "%.1f", ["sgl"] = "%.3e",
        ["ext"] = "%.5f",
    };

    private const string Probe = """
        <?xml version="1.0" encoding="UTF-8"?>
        <VI _name="Format.vi" description="Format probe.">
          <Control _name="hex" type="int32" format="%x" outputs="value:" uid="4200" uid_parent="root" value="255"/>
          <Control _name="si" type="double" format="%.2p" outputs="value:4201.value" uid="4201" uid_parent="root" value="0.001"/>
          <Indicator _name="out" type="double" format="%.1f VA, max: 9" inputs="value:4201.value" uid="4202" uid_parent="root" value="0"/>
          <Control _name="plain" type="double" outputs="value:" uid="4203" uid_parent="root" value="0"/>
          <Control _name="count" type="int32" outputs="value:" uid="4204" uid_parent="root" value="0"/>
        </VI>
        """;

    private static async Task<XElement> ReadAsync(string vi)
    {
        var setup = AixmlComposer.Locate(out _);
        Assert.NotNull(setup);
        var output = Path.Combine(Path.GetTempPath(), "format-" + Guid.NewGuid().ToString("n")[..8] + ".xml");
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

    /// <summary>label -> format of every Control and Indicator, unescaped as AIXML text; null for none.</summary>
    private static Dictionary<string, string?> FormatsOf(XElement vi) =>
        vi.Descendants().Where(e => e.Name.LocalName is "Control" or "Indicator")
          .ToDictionary(e => (string)e.Attribute("_name")!,
                        e => ((string?)e.Attribute("format"))?.Replace("\\2C", ",", StringComparison.Ordinal)
                                                             .Replace("\\3A", ":", StringComparison.Ordinal));

    [Theory]
    [InlineData("Format Patched.vi")]
    [InlineData("Format Saved.vi")]
    [InlineData("Format Composed.vi")]
    [InlineData("Format Composed TD.vi")]
    [InlineData("Format Strict Saved.vi")]
    public async Task The_reader_writes_every_format_LabVIEW_read_and_no_default(string fixture)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var vi = await ReadAsync(Fixture(fixture));
        var wanted = fixture.Contains("Composed") ? new Dictionary<string, string>(Composed) : new Dictionary<string, string>(Patched);
        // the STRICT typedef took its .ctl's %.4f in the Replace; a strict instance patched to %.2f
        // kept it through LabVIEW's load and save
        if (fixture.Contains("TD")) wanted["tds"] = "%.4f";
        foreach (var (label, format) in FormatsOf(vi))
            Assert.True(wanted.GetValueOrDefault(label) == format, $"{fixture} {label}: {format}");
    }

    [Fact]
    public async Task A_composed_format_reads_back_as_written()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        await using var server = await LvaiTestServer.StartAsync();
        var xml = server.TempPath("format.xml");
        var vi = server.TempPath("format.vi");
        await File.WriteAllTextAsync(xml, Probe);

        var composed = await new AixmlTools(server.Connection).ConvertAixmlToViAsync(
            xml, vi, checkExecutable: false, backend: "pylabview");
        Assert.Equal(0, Res.Int(composed, "errorCode"));

        var back = FormatsOf(await ReadAsync(vi));
        Assert.Equal("%x", back["hex"]);
        Assert.Equal("%.2p", back["si"]);
        Assert.Equal("%.1f VA, max: 9", back["out"]);
        Assert.Null(back["plain"]);     // the composer's defaults, %#_g and %.0f, are not written back
        Assert.Null(back["count"]);
    }

    [Theory]
    [InlineData("format=\"%x\"", "format=\"\"", "format=\"\"")]
    [InlineData("format=\"%x\"", "format=\"hex\"", "no numeric conversion")]
    [InlineData("type=\"double\" outputs=\"value:\" uid=\"4203\"", "type=\"string\" format=\"%.2f\" outputs=\"value:\" uid=\"4203\"", "format= is for a numeric control")]
    public async Task The_composer_refuses_a_bad_format_by_name(string from, string to, string named)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        await using var server = await LvaiTestServer.StartAsync();
        var xml = server.TempPath("format-bad.xml");
        await File.WriteAllTextAsync(xml, Probe.Replace(from, to, StringComparison.Ordinal));

        var composed = await new AixmlTools(server.Connection).ConvertAixmlToViAsync(
            xml, server.TempPath("format-bad.vi"), checkExecutable: false, backend: "pylabview");

        Assert.NotEqual(0, Res.Int(composed, "errorCode"));
        Assert.Contains(named, Res.Str(composed, "errorMessage"));
    }

    /// <summary>The composer's number label against LabVIEW's own save (Python\test_format.py).</summary>
    [Fact]
    public async Task The_composer_writes_the_format_LabVIEWs_save_keeps()
    {
        var bundle = PyLabview.Locate();
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_format.py");
        if (bundle is null) return;

        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 120, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
        Assert.Contains("OK", run.StdErr);
    }

    [Fact]
    public void A_bad_format_is_an_error_and_a_format_on_a_constant_a_warning()
    {
        var xml = Probe
            .Replace("format=\"%x\"", "format=\"\"", StringComparison.Ordinal)
            .Replace("format=\"%.2p\"", "format=\"100 percent\"", StringComparison.Ordinal)
            .Replace("</VI>", """
                  <Control _name="name" type="string" format="%.2f" outputs="value:" uid="4205" uid_parent="root" value=""/>
                  <Control _name="mode" type="uint16{a,b}" format="%d" outputs="value:" uid="4206" uid_parent="root" value="0"/>
                  <Control _name="metres" type="double{m}" format="%.2f" outputs="value:" uid="4207" uid_parent="root" value="0"/>
                  <Constant _name="k" type="double" format="%.2f" outputs="value:" uid="4208" uid_parent="root" value="0"/></VI>
                """, StringComparison.Ordinal);

        var findings = AixmlCheck.Check(xml)
            .Where(f => f.Code.StartsWith("format", StringComparison.Ordinal) || f.Code.StartsWith("frontPanelState", StringComparison.Ordinal))
            .Select(f => (f.Code, f.Uid, f.Severity)).OrderBy(f => f.Uid).ToList();

        var expected = new (string, string?, AixmlCheck.Severity)[]
        {
            ("formatInvalid", "4200", AixmlCheck.Severity.Error),
            ("formatInvalid", "4201", AixmlCheck.Severity.Error),
            ("formatNotNumeric", "4205", AixmlCheck.Severity.Error),
            ("formatNotNumeric", "4206", AixmlCheck.Severity.Error),
            ("frontPanelStateOnConstant", "4208", AixmlCheck.Severity.Warning),
        };
        Assert.Equal(expected, findings);
        Assert.DoesNotContain(AixmlCheck.Check(Probe), f => f.Code.StartsWith("format", StringComparison.Ordinal)
                                                            || f.Code.StartsWith("frontPanelState", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("int32", true)]
    [InlineData("uint8", true)]
    [InlineData("double", true)]
    [InlineData("extended", true)]
    [InlineData("double{m}", true)]
    [InlineData("uint16{Off,On}", false)]
    [InlineData("complexdouble", false)]
    [InlineData("string", false)]
    [InlineData("array{double}", false)]
    public void Which_types_take_a_format(string type, bool takes) =>
        Assert.Equal(takes, FrontPanelState.TakesFormat(type));

    /// <summary>The lint and the composer carry the same rules, or the three drift (CLAUDE.md).</summary>
    [Fact]
    public void The_lint_and_the_composer_carry_the_same_rules()
    {
        var lint = File.ReadAllText(Path.Combine(RepoTree.Root, "scripts", "aixml_lint.py"));
        var composer = File.ReadAllText(Path.Combine(RepoTree.Root, "scripts", "aixml-pylabview", "aixml2vi.py"));
        Assert.Contains("format-invalid", lint);
        Assert.Contains("format-not-numeric", lint);
        const string conversion = """%(?:<|[-+#0 ^_]*\d*(?:[._]\d+)?[fegdxobup])""";
        Assert.Contains(conversion, lint);
        Assert.Contains(conversion, composer);
        // one line at a time: the checkout's line endings are not the test's
        Assert.Contains("""FORMAT_TYPES = ("int8", "int16", "int32", "int64", "uint8", "uint16", "uint32", "uint64",""", lint);
        Assert.Contains("""                "single", "double", "extended")""", lint);
        Assert.Equal(["int8", "int16", "int32", "int64", "uint8", "uint16", "uint32", "uint64", "single", "double", "extended"],
                     FrontPanelState.FormatTypes);
        Assert.Contains("""FORMAT_DEFAULTS = {"int": "%.0f", "float": "%#_g"}""", composer);
    }

    [Fact]
    public void On_grpc_the_format_is_stripped_and_the_controls_named()
    {
        var (aixml, ignored, stripped) = FrontPanelState.Strip(Probe);

        Assert.True(stripped);
        Assert.DoesNotContain("format=", aixml);
        Assert.Equal(["hex", "si", "out"], ignored);

        var answer = BulkTools.WithFrontPanelStateIgnored("""{ "ok": true, "note": "Done." }""", ignored);
        var o = JsonNode.Parse(answer)!.AsObject();
        Assert.Equal(3, o["frontPanelStateIgnored"]!.AsArray().Count);
        Assert.Contains("format=", (string?)o["note"]);
    }

    /// <summary>The controlLook step compares the format before and after the Replace by FormatKey.</summary>
    [Fact]
    public void ControlLook_keeps_each_format_apart_from_the_types()
    {
        var types = ControlLook.TypesOf(XElement.Parse(Probe.Replace("<?xml version=\"1.0\" encoding=\"UTF-8\"?>", "", StringComparison.Ordinal)));
        Assert.Equal("int32", types["hex"]);
        Assert.Equal("%x", types[ControlLook.FormatKey("hex")]);
        Assert.Equal("%.1f VA, max: 9", types[ControlLook.FormatKey("out")]);
        Assert.False(types.ContainsKey(ControlLook.FormatKey("plain")));
    }
}
