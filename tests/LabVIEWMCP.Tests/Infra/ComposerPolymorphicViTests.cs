using System.Text.RegularExpressions;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A POLYMORPHIC VI read and composed again: refused for a panel width of -17 (its panel is 0 x 0, the scroll bars
/// taken off), and where the panel had a size, an ordinary VI with loose calls (2026-12-25). Uses Trim Whitespace.vi
/// of an installed LabVIEW; SKIPS without it or the bundled interpreter.
/// </summary>
public sealed class ComposerPolymorphicViTests
{
    [Fact]
    public async Task A_polymorphic_vi_stays_one_when_composed_again()
    {
        if (AixmlComposer.Locate(out _) is not { } setup || PyLabview.Locate() is not { } bundle) return;
        var source = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
            .Select(f => Path.Combine(InstalledLabView.ProgramFiles(f), "National Instruments"))
            .Where(Directory.Exists).SelectMany(d => Directory.EnumerateDirectories(d, "LabVIEW 20*"))
            .Select(d => Path.Combine(d, "vi.lib", "Utility", "error.llb", "Trim Whitespace.vi")).FirstOrDefault(LlbPath.Exists);
        if (source is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var read = await AixmlComposer.ReadAsync(setup, source, tree.PathOf("one.xml"), 120, default);
        Assert.True(read.Written, read.Message);
        var first = await File.ReadAllTextAsync(tree.PathOf("one.xml"));
        Assert.DoesNotMatch("<\\?lvmcp window[^?]*(width|height)=\"-", first);

        var tools = new AixmlTools();
        var made = await tools.ConvertAixmlToViAsync(tree.PathOf("one.xml"), tree.PathOf("Trim Whitespace.vi"), checkExecutable: false);
        Assert.True(Res.Int(made, "errorCode") == 0, Res.Str(made, "errorMessage"));
        var extract = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy,
            ["-x", "-i", tree.PathOf("Trim Whitespace.vi"), "-m", tree.PathOf("two-main.xml")], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);
        Assert.Equal("Polymorph", (string?)XElement.Load(tree.PathOf("two-main.xml")).Descendants("Instrument").Single().Attribute("Type"));

        // the same instances in the same order, under the same names: what every caller's fixed instance counts by
        await tools.ConvertViToAixmlAsync(tree.PathOf("Trim Whitespace.vi"), tree.PathOf("two.xml"));
        var second = await File.ReadAllTextAsync(tree.PathOf("two.xml"));
        Assert.NotEmpty(Instances(first));
        Assert.Equal(Instances(first), Instances(second));
        string Rest(string text) => Regex.Match(text, "<\\?lvmcp polymorph uids=\"[^\"]*\"([^?]*)\\?>").Groups[1].Value;
        Assert.NotEqual("", Rest(first));
        Assert.Equal(Rest(first), Rest(second));
    }

    private static List<string?> Instances(string text)
    {
        var calls = XElement.Parse(text[..(text.IndexOf("</VI>", StringComparison.Ordinal) + 5)]).Elements("Call")
            .ToDictionary(c => (string)c.Attribute("uid")!, c => (string?)c.Attribute("target"));
        return Regex.Match(text, "<\\?lvmcp polymorph uids=\"([^\"]*)\"").Groups[1].Value
            .Split(',', StringSplitOptions.RemoveEmptyEntries).Select(u => calls[u]).ToList();
    }
}
