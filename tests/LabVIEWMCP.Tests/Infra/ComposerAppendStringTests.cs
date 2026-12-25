using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>Compose Append String on a string indicator. Found on NI's shipping examples, 2026-12-24. SKIPS without the bundled interpreter.</summary>
public sealed class ComposerAppendStringTests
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

    [Theory]
    [InlineData("link=\"log\"", "", "")]
    [InlineData("", "reference:4209.log,", "<Node _name=\"VI Server Reference\" uid=\"4209\" uid_parent=\"root\" element=\"log\" outputs=\"log:4209.log\"/>")]
    public async Task Append_String_is_composed_on_a_string(string link, string reference, string source)
    {
        // newer than the method catalogue, which said a plain string has no such method. Run: "a" + "bc" -> "abc"
        if (await ComposeAsync($$"""
            <Constant _name="more" type="string" uid="4201" uid_parent="root" value="bc" outputs="value:4201.v"/>
            <Indicator _name="log" type="string" uid="4202" uid_parent="root" value="a" inputs="value:"/>
            {{source}}
            <Node _name="Invoke Node" uid="4210" uid_parent="root" target="Append String" type="{LV.String}" {{link}} inputs="{{reference}}string:4201.v" outputs="error out:"/>
            """) is not { } vi) return;
        Assert.Matches("target=\"Append String\"[^>]*string:4201.value", vi.Read);
    }
}
