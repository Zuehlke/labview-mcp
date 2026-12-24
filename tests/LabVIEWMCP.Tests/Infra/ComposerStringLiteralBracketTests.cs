using System.Text.RegularExpressions;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A bracket or brace inside a string element of a literal was counted as structure (2026-12-24, experiments/semantic-oracle/ops_strings.py).
/// SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerStringLiteralBracketTests
{
    private static async Task<string?> ComposeAndReadBackAsync(TempTree tree, string body)
    {
        if (AixmlComposer.Locate(out _) is null) return null;
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $"""
            <VI _name="Probe.vi" description="String probe.">
            {body}
            </VI>
            """);
        var tools = new AixmlTools();
        var composed = await tools.ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
        var back = tree.PathOf("back.xml");
        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), back);
        var again = await tools.ConvertAixmlToViAsync(back, tree.PathOf("again.vi"), checkExecutable: false);
        Assert.True(Res.Int(again, "errorCode") == 0, Res.Str(again, "errorMessage"));
        return await File.ReadAllTextAsync(back);
    }

    /// <summary>A literal's items: split at the commas that are structure, then \XX undone - the
    /// reader spells brackets and braces that way, a comma inside a string is always \2C.</summary>
    private static string[] Items(string value) => value.Split(',')
        .Select(item => Regex.Replace(item, @"\\([0-9A-F]{2})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString()))
        .ToArray();

    /// <summary>`["{","}"]` composed as ONE string `{,}` - brackets were counted without the type - and
    /// an element starting with `[` was refused.</summary>
    [Theory]
    [InlineData("array{string}", "[{,}]")]
    [InlineData("array{string}", "[[x,a]")]
    [InlineData("array{string}", "[[,\\5D,}{]")]
    [InlineData("array.2{string}", "[[c:d,[x\\5D],[{,|]]")]
    [InlineData("cluster{string.s,int32.n,array{string}.t}", "[[,5,[[[,x]]")]
    public async Task A_bracket_inside_a_string_element_is_text(string type, string value)
    {
        using var tree = new TempTree("lvmcp-composer-");
        var back = await ComposeAndReadBackAsync(tree, $"""
              <Constant _name="Texts" type="{type}" value="{value}" outputs="value:4203.v" uid="4203" uid_parent="root"/>
              <Indicator _name="Out" type="{type}" value="[]" inputs="value:4203.v" uid="4205" uid_parent="root"/>
            """);
        if (back is null) return;
        var read = XDocument.Parse(back).Descendants("Constant").Single().Attribute("value")!.Value;
        Assert.Equal(Items(value), Items(read));
    }
}
