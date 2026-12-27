using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A `Call` of a polymorphic VI without `instance` was refused as having no such input on an empty pane
/// (2026-12-24). Needs an installed LabVIEW for the callee, and passes without one.
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerPolymorphicCallTests
{
    private static async Task<(int Code, string Message, string Back)> ComposeAsync(TempTree tree, string body)
    {
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, "<VI _name=\"Probe.vi\" description=\"Probe.\">" + body + "</VI>");
        var tools = new AixmlTools();
        var made = await tools.ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        var code = Res.Int(made, "errorCode");
        if (code != 0) return (code, made.ToString() ?? "", "");
        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), tree.PathOf("back.xml"));
        return (0, "", await File.ReadAllTextAsync(tree.PathOf("back.xml")));
    }

    [Fact]
    public async Task The_refusal_names_the_attribute_and_the_instances()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var (code, message, back) = await ComposeAsync(tree, """
            <Constant _name="Text" type="string" value=" a " outputs="value:4201.v" uid="4201" uid_parent="root"/>
            <Call target="Trim Whitespace.vi" inputs="string:4201.v" outputs="trimmed string:4202.v" uid="4202" uid_parent="root"/>
            """);
        Assert.NotEqual(0, code);
        if (!message.Contains("polymorphic") && !message.Contains("on its pane")) return;   // the callee was not found
        Assert.Contains("Trim Whitespace (string).vi", message);
        Assert.Contains("instance=", message);
    }
}
