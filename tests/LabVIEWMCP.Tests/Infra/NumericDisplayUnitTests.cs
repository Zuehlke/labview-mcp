using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The unit a number is SHOWN in, which an edit replaced by the base unit (2026-12-25).
/// Reads NI's shipping examples; SKIPS without the bundled interpreter or the example.
/// </summary>
public sealed class NumericDisplayUnitTests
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
    [InlineData(@"Controls and Indicators\Numeric\Numeric with Units.vi", "unit=\"ft\"", 4)]
    [InlineData(@"Malleable VIs\Class Adaptation\Compressor Cooler\Read Temperature.vi", "unit=\"degC\"", 1)]
    [InlineData(@"Malleable VIs\Class Adaptation\Compressor Cooler\Read Temperature.vi", "unit=\"Cdeg\"", 1)]
    public async Task The_unit_a_number_is_shown_in_survives(string example, string unit, int times)
    {
        // feet came back as metres and degC as K, a constant's unit hidden, and no export said so
        if (await RoundTripAsync(example) is not { } t) return;
        Assert.Equal(times, Count(t.Before, unit));
        Assert.Equal(times, Count(t.After, unit));
        Assert.Equal(Count(t.Before, "format="), Count(t.After, "format="));
    }

    [Theory]
    [InlineData("double", "ft")]
    [InlineData("double{m}", "")]
    public async Task A_unit_no_number_can_show_is_refused(string type, string unit)
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("lvmcp-roundtrip-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $"""
            <VI _name="Probe.vi" description="Probe.">
              <Control _name="x" type="{type}" unit="{unit}" uid="4201" uid_parent="root" value="0" outputs="value:"/>
            </VI>
            """);
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            [xml, tree.PathOf("Probe.vi")], 300, default);
        Assert.Contains("UNSUPPORTED", run.StdErr);
        Assert.Contains("unit=", run.StdErr);
    }
}
