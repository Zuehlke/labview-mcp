using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Build Array's concat="true" is a flag on its FIRST input (LabVIEW's, over the DQMH VIs of 2026-12-25). The composer set
/// it wherever that input was an array and nowhere else: one mode was gained in an edit, the other lost.
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerBuildArrayModeTests
{
    private static async Task<XElement> TwiceAsync(string body)
    {
        using var tree = new TempTree("lvmcp-composer-");
        await File.WriteAllTextAsync(tree.PathOf("probe.xml"), $"<VI _name=\"Probe.vi\" description=\"Probe.\">{body}</VI>");
        var tools = new AixmlTools();
        var made = await tools.ConvertAixmlToViAsync(tree.PathOf("probe.xml"), tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(made, "errorCode") == 0, Res.Str(made, "errorMessage"));
        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), tree.PathOf("back.xml"));
        var text = await File.ReadAllTextAsync(tree.PathOf("back.xml"));
        return XElement.Parse(text[..(text.IndexOf("</VI>", StringComparison.Ordinal) + 5)]);
    }

    [Theory]
    [InlineData("", "array:4200.v,element:4201.v")]
    [InlineData(" concat=\"true\"", "array:4200.v,element:4201.v")]
    [InlineData("", "element:4201.v,array:4200.v")]
    [InlineData(" concat=\"true\"", "element:4201.v,array:4200.v")]
    public async Task Build_Array_keeps_its_mode(string concat, string inputs)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var back = await TwiceAsync(
            "<Constant _name=\"Values\" type=\"array{int32}\" value=\"[1,2]\" uid=\"4200\" uid_parent=\"root\" outputs=\"value:4200.v\"/>" +
            "<Constant _name=\"More\" type=\"int32\" value=\"3\" uid=\"4201\" uid_parent=\"root\" outputs=\"value:4201.v\"/>" +
            $"<Node _name=\"Build Array\" uid=\"4202\" uid_parent=\"root\"{concat} inputs=\"{inputs}\" outputs=\"appended array:4202.a\"/>" +
            "<Indicator _name=\"All\" type=\"array{int32}\" value=\"[]\" uid=\"4203\" uid_parent=\"root\" inputs=\"value:4202.a\"/>");
        var node = back.Elements("Node").Single();
        Assert.Equal(concat.Length == 0 ? null : "true", (string?)node.Attribute("concat"));
        Assert.Equal(inputs.Split(',').Select(i => i[..i.IndexOf(':')]),
            ((string)node.Attribute("inputs")!).Split(',').Select(i => i[..i.IndexOf(':')]));
    }
}
