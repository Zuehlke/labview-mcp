using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A class or library found again by the link of the original VI (2026-12-25).
/// Reads NI's shipping examples; SKIPS without the bundled interpreter or the example.
/// </summary>
public sealed class ClassByLinkedFileTests
{
    /// <summary>The export of an example and, where asked for, of its copy; null where a prerequisite is missing.</summary>
    private static async Task<(string Before, string After)?> ReadAsync(string example, bool copy)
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
        if (!copy) return (before, "");
        await Tool("aixml2vi.py", tree.PathOf("before.xml"), tree.PathOf("Copy.vi"), "--search", folder);
        return (before, await Tool("vi2aixml.py", tree.PathOf("Copy.vi"), tree.PathOf("after.xml")));
    }

    [Theory]
    [InlineData(@"Design Patterns\Actor Framework\Utilities\Build Order.vi", "Beverage.lvclass", true)]
    [InlineData(@"Object-Oriented Programming\Actors and Interfaces\Caller B\Caller B\Actor Core.vi", "Parent of Caller B.lvclass", false)]     // not composed: a method of its log control
    public async Task A_class_the_VI_links_is_found_wherever_it_lies(string example, string owner, bool copy)
    {
        // refused: in the same project, but outside the folders searched by name
        if (await ReadAsync(example, copy) is not { } t) return;
        Assert.Contains($"<?lvmcp ownerlink name=\"{owner}\" path=\"|", t.Before);
    }

    [Theory]
    [InlineData(@"File IO\TDMS\Advanced Read and Write\In Memory Network Read and Write\TDMS In Memory Read from Network.vi")]
    [InlineData(@"Connectivity\Dot NET Core\support\Callback - DNCoreEventHappened.vi")]
    public async Task A_VI_whose_links_stay_binary_is_read(string example)
    {
        // the class links were looked up in a folder already removed: the reader ended with FileNotFoundError
        if (AixmlComposer.Locate(out _) is not { } setup || ShippingExamples.Find(example) is not { } original) return;
        using var tree = new TempTree("lvmcp-roundtrip-");
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"),
            [original, tree.PathOf("export.xml")], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
    }
}
