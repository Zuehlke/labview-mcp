using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Terminal names that come from a type's label (2026-12-25).
/// Reads NI's shipping examples; SKIPS without the bundled interpreter or the example.
/// </summary>
public sealed class NamesFromTypeLabelsTests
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

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    [Theory]
    [InlineData(@"Graphics and Sound\2D Picture Control\subVIs\robot - Rectangle Converter.vi", "outputs=\"element:")]
    [InlineData(@"File IO\XML\Parse XML\Load XML with Parser API.vi", "inputs=\"DOM document out:")]
    [InlineData(@"File IO\XML\Parse XML\Load XML with Parser API.vi", "inputs=\"Node List:")]
    public async Task A_terminal_keeps_the_name_the_file_gives_it(string example, string named)
    {
        // Unbundle took the wire's field names, a node of the XML parser `reference` or its part's donor's
        if (await RoundTripAsync(example) is not { } t) return;
        Assert.NotEqual(0, Count(t.Before, named));
        Assert.Equal(Count(t.Before, named), Count(t.After, named));
    }
}
