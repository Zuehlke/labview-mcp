using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Scripting properties and one method seven DQMH VIs use, which the composer's table did not hold: "not in the
/// harvested table", "no invoke node LV.Application.Save All harvested yet". Harvested from those installed VIs
/// (2026-12-25). SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerScriptingMembersTests
{
    private static async Task<XElement> TwiceAsync(string node)
    {
        using var tree = new TempTree("lvmcp-composer-");
        await File.WriteAllTextAsync(tree.PathOf("probe.xml"),
            $"<VI _name=\"Probe.vi\" description=\"Scripting members.\">{node}</VI>");
        var tools = new AixmlTools();
        var made = await tools.ConvertAixmlToViAsync(tree.PathOf("probe.xml"), tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(made, "errorCode") == 0, Res.Str(made, "errorMessage"));
        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), tree.PathOf("back.xml"));
        var text = await File.ReadAllTextAsync(tree.PathOf("back.xml"));
        return XElement.Parse(text[..(text.IndexOf("</VI>", StringComparison.Ordinal) + 5)]).Elements("Node").Single();
    }

    [Theory]
    [InlineData("LV.ProjectItem", "read", "Find Callers")]
    [InlineData("LV.GObject", "read", "UID")]
    [InlineData("LV.Text", "write", "BGColor")]
    [InlineData("LV.Wire", "read", "Owner")]
    [InlineData("LV.EventStructure", "read", "Owner")]
    [InlineData("LV.CaseStructure", "read", "FrameCount")]
    public async Task A_scripting_property_is_known(string type, string mode, string name)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var (more, value) = mode == "read" ? ("", $",{name}:") : ($",{name}:", "");
        var node = await TwiceAsync($"<Node _name=\"Property Node\" uid=\"4210\" uid_parent=\"root\" type=\"{{{type}}}\" fields=\"{mode}+{name}\" " +
            $"inputs=\"reference:,error in (no error):{more}\" outputs=\"reference out:,error out:{value}\"/>");
        Assert.Equal($"{{{type}}}", (string?)node.Attribute("type"));
        Assert.Equal($"{mode}+{name}", (string?)node.Attribute("fields"));
    }

    [Fact]
    public async Task Save_All_of_the_application_is_known()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var node = await TwiceAsync("<Node _name=\"Invoke Node\" uid=\"4210\" uid_parent=\"root\" type=\"{LV.Application}\" target=\"Save All\" " +
            "inputs=\"reference:,error in (no error):\" outputs=\"reference out:,error out:\"/>");
        Assert.Equal("Save All", (string?)node.Attribute("target"));
    }
}
