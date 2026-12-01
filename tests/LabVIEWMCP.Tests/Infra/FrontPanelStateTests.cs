using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Fakes;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A control's VISIBLE and DISABLED state, <c>visible="false"</c> and <c>disabled="true|grayed"</c>
/// on Control and Indicator (measured on LabVIEW 2026, 2026-12-01; docs/aixml-reference.md "Visible
/// and disabled"). THE FIXTURES are real: Fixtures/reader/fp-state holds a composed VI, the same VI
/// with the bits patched in, and that VI after LabVIEW's own save - VI Server read every state of the
/// last two as <see cref="Wanted"/> says. The pylabview cases skip without the bundled interpreter.
/// </summary>
public sealed class FrontPanelStateTests
{
    private static string Fixture(string name) =>
        Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "reader", "fp-state", name);

    /// <summary>label -> (visible, disabled) as the reader writes them; null is the default.</summary>
    private static readonly Dictionary<string, (string? Visible, string? Disabled)> Wanted = new()
    {
        ["num A"] = ("false", null), ["num B"] = (null, "true"), ["num C"] = (null, "grayed"), ["num D"] = ("false", "grayed"),
        ["bool A"] = (null, "true"), ["bool B"] = (null, "grayed"), ["bool C"] = ("false", null),
        ["str A"] = (null, "grayed"), ["str B"] = ("false", null), ["str C"] = (null, "true"),
        ["td A"] = ("false", null), ["td B"] = (null, "true"), ["td C"] = (null, "grayed"),
        ["error in"] = (null, null), ["error out"] = (null, null),
    };

    private const string Probe = """
        <?xml version="1.0" encoding="UTF-8"?>
        <VI _name="State.vi" description="Front-panel state probe.">
          <Control _name="hidden" type="double" visible="false" outputs="value:" uid="4200" uid_parent="root" value="0"/>
          <Control _name="off" type="bool" disabled="true" outputs="value:" uid="4201" uid_parent="root" value="false"/>
          <Control _name="gray" type="string" disabled="grayed" visible="false" outputs="value:" uid="4202" uid_parent="root" value=""/>
          <Control _name="plain" type="int32" visible="true" disabled="false" outputs="value:" uid="4203" uid_parent="root" value="0"/>
          <Indicator _name="shown" type="double" disabled="grayed" inputs="value:" uid="4204" uid_parent="root" value="0"/>
        </VI>
        """;

    private static async Task<XElement> ReadAsync(string vi)
    {
        var setup = AixmlComposer.Locate(out _);
        Assert.NotNull(setup);
        var output = Path.Combine(Path.GetTempPath(), "fpstate-" + Guid.NewGuid().ToString("n")[..8] + ".xml");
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

    private static (string?, string?) StateOf(XElement vi, string label)
    {
        var el = vi.Descendants().Single(e => e.Name.LocalName is "Control" or "Indicator"
                                              && (string?)e.Attribute("_name") == label);
        return ((string?)el.Attribute("visible"), (string?)el.Attribute("disabled"));
    }

    [Theory]
    [InlineData("State Patched.vi")]
    [InlineData("State Saved.vi")]
    public async Task The_reader_writes_every_state_LabVIEW_read(string fixture)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var vi = await ReadAsync(Fixture(fixture));
        foreach (var (label, state) in Wanted)
            Assert.True(state == StateOf(vi, label), $"{fixture} {label}: {StateOf(vi, label)}");
    }

    [Fact]
    public async Task A_composed_state_reads_back_as_written()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        await using var server = await LvaiTestServer.StartAsync();
        var xml = server.TempPath("state.xml");
        var vi = server.TempPath("state.vi");
        await File.WriteAllTextAsync(xml, Probe);

        var composed = await new AixmlTools(server.Connection).ConvertAixmlToViAsync(
            xml, vi, checkExecutable: false, backend: "pylabview");
        Assert.Equal(0, Res.Int(composed, "errorCode"));

        var back = await ReadAsync(vi);
        Assert.Equal(("false", null), StateOf(back, "hidden"));
        Assert.Equal((null, "true"), StateOf(back, "off"));
        Assert.Equal(("false", "grayed"), StateOf(back, "gray"));
        Assert.Equal((null, null), StateOf(back, "plain"));
        Assert.Equal((null, "grayed"), StateOf(back, "shown"));
    }

    [Fact]
    public async Task The_composer_refuses_an_unknown_value_by_name()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        await using var server = await LvaiTestServer.StartAsync();
        var xml = server.TempPath("state-bad.xml");
        await File.WriteAllTextAsync(xml, Probe.Replace("disabled=\"true\"", "disabled=\"yes\"", StringComparison.Ordinal));

        var composed = await new AixmlTools(server.Connection).ConvertAixmlToViAsync(
            xml, server.TempPath("state-bad.vi"), checkExecutable: false, backend: "pylabview");

        Assert.NotEqual(0, Res.Int(composed, "errorCode"));
        Assert.Contains("disabled='yes'", Res.Str(composed, "errorMessage"));
    }

    /// <summary>The composer's bits against LabVIEW's own save, the typedef split included (Python\test_fp_state.py).</summary>
    [Fact]
    public async Task The_composer_writes_the_bits_where_LabVIEWs_save_puts_them()
    {
        var bundle = PyLabview.Locate();
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_fp_state.py");
        if (bundle is null) return;

        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 60, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
        Assert.Contains("OK", run.StdErr);
    }

    [Fact]
    public void An_unknown_value_is_an_error_and_a_state_on_a_constant_a_warning()
    {
        var xml = Probe.Replace("disabled=\"true\"", "disabled=\"yes\"", StringComparison.Ordinal)
                       .Replace("</VI>", """  <Constant _name="k" type="double" visible="false" outputs="value:" uid="4205" uid_parent="root" value="0"/></VI>""",
                                StringComparison.Ordinal);

        var findings = AixmlCheck.Check(xml).Where(f => f.Code.StartsWith("frontPanelState", StringComparison.Ordinal)).ToList();

        var unknown = Assert.Single(findings, f => f.Code == "frontPanelStateUnknown");
        Assert.Equal(AixmlCheck.Severity.Error, unknown.Severity);
        Assert.Equal("4201", unknown.Uid);
        Assert.Contains("disabled=\"yes\"", unknown.Message);
        Assert.Equal("4205", Assert.Single(findings, f => f.Code == "frontPanelStateOnConstant").Uid);
        Assert.Equal(2, findings.Count);
    }

    /// <summary>The lint carries the same rule and the same values, or the two drift (CLAUDE.md).</summary>
    [Fact]
    public void The_lint_carries_the_same_rule()
    {
        var lint = File.ReadAllText(Path.Combine(RepoTree.Root, "scripts", "aixml_lint.py"));
        Assert.Contains("front-panel-state-unknown", lint);
        Assert.Contains("front-panel-state-on-constant", lint);
        // captionVisible follows on the next line since 2026-12-01 (CaptionTests checks it)
        Assert.Contains("""{"visible": ("true", "false"), "disabled": ("false", "true", "grayed"),""", lint);
        Assert.Equal(["true", "false"], FrontPanelState.Values["visible"]);
        Assert.Equal(["false", "true", "grayed"], FrontPanelState.Values["disabled"]);
    }

    [Fact]
    public void On_grpc_the_attributes_are_stripped_and_the_controls_named()
    {
        var (aixml, ignored, stripped) = FrontPanelState.Strip(Probe);

        Assert.True(stripped);
        Assert.DoesNotContain("visible=", aixml);
        Assert.DoesNotContain("disabled=", aixml);
        // `plain` asks only for the defaults: stripped, and nothing lost
        Assert.Equal(["hidden", "off", "gray", "shown"], ignored);
        Assert.Contains("""<Control _name="plain" type="int32" outputs="value:" """, aixml);

        var answer = BulkTools.WithFrontPanelStateIgnored("""{ "ok": true, "note": "Done." }""", ignored);
        var o = JsonNode.Parse(answer)!.AsObject();
        Assert.Equal(4, o["frontPanelStateIgnored"]!.AsArray().Count);
        Assert.Contains("STRIPPED", (string?)o["note"]);
        Assert.Equal("""{ "ok": true }""", BulkTools.WithFrontPanelStateIgnored("""{ "ok": true }""", []));
    }

    [Fact]
    public void A_document_without_a_state_is_handed_on_unchanged()
    {
        var path = Path.Combine(Path.GetTempPath(), "fpstate-none-" + Guid.NewGuid().ToString("n")[..8] + ".xml");
        File.WriteAllText(path, Probe.Replace(" visible=\"false\"", "").Replace(" visible=\"true\"", "")
                                     .Replace(" disabled=\"true\"", "").Replace(" disabled=\"false\"", "")
                                     .Replace(" disabled=\"grayed\"", ""));
        try
        {
            var (source, ignored) = BulkTools.FrontPanelStateStripped(path);
            Assert.Equal(path, source);
            Assert.Empty(ignored);
        }
        finally { File.Delete(path); }
    }
}
