using System.Text.RegularExpressions;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A Formula Node is as wide as its text is drawn, and a long line of it is broken where white space means nothing
/// (docs/diagram-size.md §7): `Read Accounts.vi` of two ATM builds was too wide for a condition of 50 characters.
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerFormulaWidthTests
{
    private static async Task<string?> FormulaReadBackAsync(string code)
    {
        if (AixmlComposer.Locate(out _) is null) return null;
        using var tree = new TempTree("lvmcp-formula-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml,
            "<VI _name=\"Probe.vi\" description=\"Probe.\">" +
            "<Constant _name=\"X\" type=\"double\" value=\"1\" outputs=\"value:4200.value\" uid=\"4200\" uid_parent=\"root\"/>" +
            $"<Node _name=\"Formula Node\" text=\"{code}\" inputs=\"x:4200.value\" outputs=\"y:4201.y\" uid=\"4201\" uid_parent=\"root\"/>" +
            "<Indicator _name=\"Y\" type=\"int32\" value=\"0\" inputs=\"value:4201.y\" uid=\"4202\" uid_parent=\"root\"/></VI>");
        var tools = new AixmlTools();
        var made = await tools.ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(made, "errorCode") == 0, made.ToString());
        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), tree.PathOf("back.xml"));
        var back = await File.ReadAllTextAsync(tree.PathOf("back.xml"));
        var text = Regex.Match(back, "<Node _name=\"Formula Node\"[^>]* text=\"([^\"]*)\"").Groups[1].Value;
        return System.Net.WebUtility.HtmlDecode(text).Replace(@"\0A", "\n").Replace(@"\3A", ":").Replace(@"\2C", ",").Replace("\r", "");
    }

    [Fact]
    public async Task A_long_condition_is_broken_and_says_the_same()
    {
        const string code = "int32 y;&#10;y = (x == 4 &amp;&amp; x &gt; 0 &amp;&amp; x == x &amp;&amp; abs(x) &lt; 1e15 &amp;&amp; x &lt; 99) ? 1 \\3A 0;";
        if (await FormulaReadBackAsync(code) is not { } back) return;
        var lines = back.Split('\n');
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("    &&", lines[2]);
        Assert.Equal("int32 y; y = (x == 4 && x > 0 && x == x && abs(x) < 1e15 && x < 99) ? 1 : 0;", Regex.Replace(back, @"\s+", " ").Trim());
    }

    [Fact]
    public async Task A_line_with_a_comment_stays_whole()
    {
        const string code = "int32 y;&#10;y = x &gt; 0 ? 1 \\3A 0; // one where x is positive and a comment that runs on for long";
        if (await FormulaReadBackAsync(code) is not { } back) return;
        Assert.Equal(2, back.Split('\n').Length);
    }
}
