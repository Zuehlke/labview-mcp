using System.Text.RegularExpressions;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The label a wire shows was lost in every edit, and nothing said so (2026-12-25). It travels after
/// &lt;/VI&gt; as `wirelabel`, by the wire's net. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerWireLabelTests
{
    private static async Task<string> RunAsync(string script, params string[] arguments)
    {
        var setup = AixmlComposer.Locate(out _)!;
        var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, script), arguments, 300, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        return run.StdOut;
    }

    private static string[] Labels(string xml) =>
        [.. Regex.Matches(File.ReadAllText(xml), "<\\?lvmcp wirelabel net=\"[^\"]+\" text=\"([^\"]*)\"").Select(m => m.Groups[1].Value).Order()];

    [Fact]
    public async Task A_label_stays_on_its_wire_and_one_without_a_wire_is_named()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-wirelabel-");
        var (xml, vi, back) = (tree.PathOf("a.xml"), tree.PathOf("a.vi"), tree.PathOf("b.xml"));
        // one wire of two ends, one of three
        File.WriteAllText(xml, """
            <VI name="a.vi" description="d">
            <Control uid="4201" _name="a" type="double" value="0" outputs="value:4201.value"/>
            <Node uid="4202" _name="Increment" inputs="x:4201.value" outputs="x+1:4202.r"/>
            <Indicator uid="4203" _name="b" type="double" value="0" inputs="value:4202.r"/>
            <Indicator uid="4204" _name="c" type="double" value="0" inputs="value:4202.r"/>
            </VI>
            <?lvmcp wirelabel net="4201.value" text="raw &lt;V&gt;"?>
            <?lvmcp wirelabel net="4202.r" text="scaled"?>
            <?lvmcp wirelabel net="99.gone" text="old"?>
            """);
        var said = await RunAsync("aixml2vi.py", xml, vi);
        await RunAsync("vi2aixml.py", vi, back);
        Assert.Equal(["raw &lt;V&gt;", "scaled"], Labels(back));
        Assert.Contains("wire label 'old' not written", said);
    }

    [Fact]
    public async Task The_labels_of_an_example_survive_an_edit()
    {
        if (AixmlComposer.Locate(out _) is null || ShippingExamples.Find(@"Strings\Parse Postfix (RPN) String.vi") is not { } example) return;
        using var tree = new TempTree("lvmcp-wirelabel-");
        var (xml, vi, back) = (tree.PathOf("a.xml"), tree.PathOf("Parse Postfix (RPN) String.vi"), tree.PathOf("b.xml"));
        await RunAsync("vi2aixml.py", example, xml);
        // the labels it hides are not among them
        Assert.Equal(["offset past token", "operator", "rest of stack", "top two on stack"], Labels(xml));
        await RunAsync("aixml2vi.py", xml, vi, "--search", Path.GetDirectoryName(example)!);
        await RunAsync("vi2aixml.py", vi, back);
        Assert.Equal(Labels(xml), Labels(back));
    }
}
