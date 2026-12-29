using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>Keep the name of a constant whose part has no label. Found on NI's shipping examples, 2026-12-24. SKIPS without the bundled interpreter.</summary>
public sealed class ComposerConstantNameTests
{
    private static async Task<(XDocument Heap, XDocument Main, string Read)?> ComposeAsync(string elements, string trailer = "")
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return null;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $"<VI _name=\"Probe.vi\" description=\"Probe.\">\n{elements}\n</VI>\n{trailer}");
        var (vi, back, bundle) = (tree.PathOf("Probe.vi"), tree.PathOf("back.xml"), tree.PathOf("bundle"));
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "aixml2vi.py"),
            [xml, vi, "--keep", bundle], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "vi2aixml.py"), [vi, back], 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        return (XDocument.Load(Path.Combine(bundle, "Probe_BDHb.xml")), XDocument.Load(Path.Combine(bundle, "Probe.xml")),
            await File.ReadAllTextAsync(back));
    }

    [Fact]
    public async Task A_constant_whose_part_has_no_label_keeps_its_name()
    {
        // NI's Set Collection - Word Counting.vi: `empty set` came back nameless, and so did arrays of refnums
        if (await ComposeAsync("""
            <Constant _name="empty set" type="set{string}" uid="4201" uid_parent="root" labelVisible="true" value="" outputs="value:"/>
            <Constant _name="no events" type="array{ref{UserEvent}{bool.Stop}}" uid="4202" uid_parent="root" value="[]" outputs="value:"/>
            """) is not { } vi) return;
        Assert.Matches("Constant _name=\"empty set\"[^>]* labelVisible=\"true\"", vi.Read);
        Assert.Contains("Constant _name=\"no events\"", vi.Read);
    }
}
