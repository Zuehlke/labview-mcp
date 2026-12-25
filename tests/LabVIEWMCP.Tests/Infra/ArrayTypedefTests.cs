using System.Text.RegularExpressions;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A typedef of a whole ARRAY (NI's RealMatrix.ctl), named by arrayctl=, and one inside a bound cluster
/// (2026-12-25). Reads NI's shipping examples; SKIPS without the bundled interpreter or the example.
/// </summary>
public sealed class ArrayTypedefTests
{
    private static async Task<(int Exit, string Text)> Tool(AixmlComposer.Setup setup, string script, params string[] arguments)
    {
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, script), arguments, 300, default);
        return (run.ExitCode, run.ExitCode == 0 && script == "vi2aixml.py" ? await File.ReadAllTextAsync(arguments[1]) : run.StdOut + run.StdErr);
    }

    [Theory]
    [InlineData(@"Mathematics\Linear Algebra\Matrix to a Power.vi", "arrayctl=")]
    [InlineData(@"Strings\Unflatten From JSON.vi", "arrayctl=")]
    [InlineData(@"Application Control\Palette Editing API\Create New Palette.vi", " ctl=")]    // an array typedef inside the cluster's
    public async Task A_typedef_of_an_array_stays_bound(string example, string attribute)
    {
        if (AixmlComposer.Locate(out _) is not { } setup || ShippingExamples.Find(example) is not { } original) return;
        using var tree = new TempTree("lvmcp-arraytypedef-");
        var before = await Tool(setup, "vi2aixml.py", original, tree.PathOf("a.xml"));
        var made = await Tool(setup, "aixml2vi.py", tree.PathOf("a.xml"), tree.PathOf("a.vi"), "--search", Path.GetDirectoryName(original)!);
        Assert.True(made.Exit == 0, made.Text);
        var after = await Tool(setup, "vi2aixml.py", tree.PathOf("a.vi"), tree.PathOf("b.xml"));
        var bound = Regex.Matches(before.Text, attribute).Count;
        Assert.NotEqual(0, bound);
        Assert.Equal(bound, Regex.Matches(after.Text, attribute).Count);
        Assert.DoesNotContain("which the attribute cannot name", before.Text);
    }

    [Fact]
    public async Task What_is_no_typedef_of_an_array_is_refused()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("lvmcp-arraytypedef-");
        await File.WriteAllTextAsync(tree.PathOf("a.xml"), """
            <VI _name="a.vi" description="d">
              <Control _name="M" type="double" uid="4200" uid_parent="root" value="0" outputs="value:" arrayctl="C:\5Cx\5CM.ctl"/>
            </VI>
            """);
        var made = await Tool(setup, "aixml2vi.py", tree.PathOf("a.xml"), tree.PathOf("a.vi"));
        Assert.Contains("it is for an array, instead of ctl=", made.Text);
    }
}
