using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A Feedback Node's Enable Terminal and P of a parallel For Loop, which an edit refused (2026-12-25).
/// Reads NI's shipping examples; SKIPS without the bundled interpreter or the example.
/// </summary>
public sealed class LoopAndFeedbackTerminalTests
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

    [Theory]
    [InlineData(@"Structures\Feedback Node\Feedback Node - Enable Terminal.vi", ",enable:")]
    [InlineData(@"Structures\Parallel For Loop\Parallel For Loop Iteration Order.vi", "workersin=\"5459.value\" workersout=\"256.P\"")]
    public async Task A_wired_extra_terminal_comes_back(string example, string terminal)
    {
        if (await RoundTripAsync(example) is not { } t) return;
        Assert.Contains(terminal, t.Before);
        Assert.Contains(terminal.Split('=', ':')[0], t.After);
        Assert.DoesNotContain("unread terminal", t.Before + t.After);
    }

    [Fact]
    public async Task P_needs_a_parallel_loop()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("lvmcp-workers-");
        await File.WriteAllTextAsync(tree.PathOf("a.xml"), """
            <VI _name="a.vi" description="d">
              <Constant type="int32" uid="4200" uid_parent="root" value="3" outputs="value:4200.value"/>
              <Structure _name="For Loop" uid="4210" uid_parent="root" count="" maxin="4200.value" maxout="" workersin="4200.value"/>
            </VI>
            """);
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            [tree.PathOf("a.xml"), tree.PathOf("a.vi")], 300, default);
        Assert.Contains("which only a parallel loop has", run.StdOut + run.StdErr);
    }
}
