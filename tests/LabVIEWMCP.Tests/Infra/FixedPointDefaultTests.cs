using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The default value of a fixed-point control (2026-12-25).
/// Reads NI's shipping examples; SKIPS without the bundled interpreter or the example.
/// </summary>
public sealed class FixedPointDefaultTests
{
    /// <summary>The export of an example and of its copy; null where a prerequisite is missing.</summary>
    private static async Task<(string Before, string After)?> RoundTripAsync(string example)
    {
        if (AixmlComposer.Locate(out _) is not { } setup || ShippingExamples.Find(example) is not { } original) return null;
        using var tree = new TempTree("lvmcp-roundtrip-");
        var folder = Path.GetDirectoryName(original)!;
        async Task<string> Tool(string script, params string[] arguments)
        {
            var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, script), arguments, 300, default);
            Assert.True(run.ExitCode == 0, run.StdErr);
            return await File.ReadAllTextAsync(arguments[1]);
        }
        var before = await Tool("vi2aixml.py", original, tree.PathOf("before.xml"));
        await Tool("aixml2vi.py", tree.PathOf("before.xml"), tree.PathOf("Copy.vi"), "--search", folder);
        return (before, await Tool("vi2aixml.py", tree.PathOf("Copy.vi"), tree.PathOf("after.xml")));
    }

    /// <summary>Every bit behind the point and the first two missing: the length stands as 4294967294 in the bundle, and
    /// three examples of the Digital Filter Design add-on could not be exported for it (2026-12-31).</summary>
    [Fact]
    public async Task A_negative_integer_word_length_survives()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("lvmcp-fixed-");
        tree.Write("a.xml", """
            <VI _name="F.vi" description="d">
            <Control _name="x" uid="4200" type="fixed{+/-,16,-2}" value="-0.0625" outputs="value:4200.value"/>
            <Indicator _name="y" uid="4201" type="fixed{+/-,16,-2}" value="0" inputs="value:4200.value"/>
            </VI>
            """);
        foreach (var (script, from, to) in new[] { ("aixml2vi.py", "a.xml", "F.vi"), ("vi2aixml.py", "F.vi", "b.xml") })
        {
            var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, script),
                [tree.PathOf(from), tree.PathOf(to)], 300, default);
            Assert.True(run.ExitCode == 0, run.StdErr);
        }
        var x = XDocument.Load(tree.PathOf("b.xml")).Descendants("Control").Single();
        Assert.Equal(("fixed{+/-,16,-2}", "-0.0625"), ((string?)x.Attribute("type"), (string?)x.Attribute("value")));
    }

    [Fact]
    public async Task A_fixed_point_default_survives()
    {
        // decoded inside a cluster only: the export said nothing and the copy started with 0
        if (await RoundTripAsync(@"Numerics\Fixed-Point Cast.vi") is not { } t) return;
        static List<string> Values(string xml) => XDocument.Parse(xml).Descendants()
            .Where(e => ((string?)e.Attribute("type"))?.StartsWith("fixed{") == true)
            .Select(e => e.Attribute("_name")!.Value + "=" + e.Attribute("value")!.Value).Order().ToList();
        Assert.Contains("<+/-\\2C 6\\2C 3>=-4", Values(t.Before));
        Assert.Equal(Values(t.Before), Values(t.After));
    }
}
