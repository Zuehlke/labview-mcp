using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Comments attached to a tunnel, shift register or in-place node (2026-12-25).
/// Reads NI's shipping examples; SKIPS without the bundled interpreter or the example.
/// </summary>
public sealed class CommentOnTunnelTests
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
    [InlineData(@"Design Patterns\Registration Map\Do Cleaning Service.vi")]                                // shift registers
    [InlineData(@"Collections\Map Collection - Comparing Test Results.vi")]                                // a tunnel
    [InlineData(@"Performance\Variant Attribute Lookup Table\Lookup Or Add Variant Attribute.vi")]         // in-place nodes
    public async Task A_comment_stays_on_what_it_is_attached_to(string example)
    {
        // the text came back as a free label
        if (await RoundTripAsync(example) is not { } t) return;
        Assert.Equal(Count(t.Before, "<FreeLabel"), Count(t.After, "<FreeLabel"));
        Assert.Equal(Count(t.Before, " comment="), Count(t.After, " comment="));
    }
}
