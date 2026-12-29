using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Unwired terminals the reader left out of an export: two flag bits LabVIEW sets on some, and a typedef'd slot's label (2026-12-25).
/// Reads NI's shipping examples; SKIPS without the bundled interpreter or the example.
/// </summary>
public sealed class ReaderUnwiredTerminalTests
{
    private const string Channels = @"Channels\Replacing The Function At The Heart Of An Algorithm At Run Time\";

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

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    [Theory]
    [InlineData(@"Application Control\Palette Editing API\Insert an Empty Slot.vi", "inputs=\"reference:,", true)]
    [InlineData(@"Dialog and User Interface\Events\Dynamic Event Generation.vi", "event registration refnum:,", false)]  // not composed: its event frames
    [InlineData(@"Mathematics\Fitting\Sum of 3 Gaussians with offset fit.vi", "output control:,", true)]
    public async Task An_unwired_terminal_is_in_the_first_export_as_in_the_second(string example, string terminal, bool copy)
    {
        // left out of the first: two flag bits LabVIEW sets on some, and a typedef'd slot's label
        if (await ReadAsync(example, copy) is not { } t) return;
        Assert.Contains(terminal, t.Before);
        if (copy) Assert.Equal(Count(t.After, terminal), Count(t.Before, terminal));
    }

    [Fact]
    public async Task A_wire_to_a_typedefd_slot_of_Call_By_Reference_is_read()
    {
        // read as `?`
        if (await ReadAsync(Channels + "Bubble Sort Person Array Using Refnum.vi", false) is not { } t) return;
        Assert.DoesNotMatch("[\",][?]:", t.Before);
    }
}
