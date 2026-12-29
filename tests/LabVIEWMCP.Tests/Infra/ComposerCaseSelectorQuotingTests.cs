using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A selector's range dots and the word Default count only OUTSIDE the quotes: `"x..y"` was read as a
/// range, and the frame of an enum item named Default became the default frame in silence.
/// Found by experiments/semantic-oracle/ops_subvi.py, 2026-12-24. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerCaseSelectorQuotingTests
{
    private static async Task<(bool Ran, int Code, string Message, string Back)> RoundTripAsync(string body, string trailer = "")
    {
        if (AixmlComposer.Locate(out _) is null) return (false, 0, "", "");
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $"<VI _name=\"Probe.vi\" description=\"Probe.\">\n{body}\n</VI>\n{trailer}");
        var tools = new AixmlTools();
        var composed = await tools.ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        if (Res.Int(composed, "errorCode") != 0) return (true, Res.Int(composed, "errorCode"), Res.Str(composed, "errorMessage"), "");
        var back = tree.PathOf("back.xml");
        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), back);
        return (true, 0, "", await File.ReadAllTextAsync(back));
    }

    private static string Constant(string type, string value, int uid) =>
        $"<Constant _name=\"k{uid}\" type=\"{type}\" value=\"{value}\" outputs=\"value:{uid}.v\" uid=\"{uid}\" uid_parent=\"root\"/>";

    /// <summary>Range dots and the word Default INSIDE the quotes belong to the item.</summary>
    [Fact]
    public async Task Enum_items_named_like_selector_syntax_keep_their_own_frames()
    {
        var r = await RoundTripAsync(Constant("uint16{Default,x..y,Custom,z}", "0", 4203) + """
            <Structure _name="Case Structure" selectin="4203.v" uid="4300" uid_parent="root">
              <CaseFrame selector='"Default"' selectout="" uid="4301" uid_parent="4300"/>
              <CaseFrame selector='"x..y"' selectout="" uid="4302" uid_parent="4300"/>
              <CaseFrame selector="Default" selectout="" uid="4303" uid_parent="4300"/>
            </Structure>
            """);
        if (!r.Ran) return;
        Assert.True(r.Code == 0, r.Message);
        Assert.Contains("selector=\"&quot;Default&quot;\"", r.Back);
        Assert.Contains("selector=\"&quot;x..y&quot;\"", r.Back);
        Assert.Contains("selector=\"Default\"", r.Back);
    }

    [Fact]
    public async Task A_string_with_two_dots_is_no_range()
    {
        var r = await RoundTripAsync(Constant("string", "a", 4203) + """
            <Structure _name="Case Structure" selectin="4203.v" uid="4300" uid_parent="root">
              <CaseFrame selector='"a..b"' selectout="" uid="4301" uid_parent="4300"/>
              <CaseFrame selector="Default" selectout="" uid="4302" uid_parent="4300"/>
            </Structure>
            """);
        if (!r.Ran) return;
        Assert.True(r.Code == 0, r.Message);
        Assert.Contains("selector=\"&quot;a..b&quot;\"", r.Back);
    }
}
