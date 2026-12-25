using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// LabVIEW spells one parameter of its tag methods `IsPersistent`, older versions `IsPersistant`, and the composer knew
/// only the one its part was cut from: the other, wired, was connected to the return value in silence (2026-12-25).
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerTagSpellingTests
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
    [InlineData("IsPersistent")]
    [InlineData("IsPersistant")]
    public async Task A_tag_method_keeps_the_spelling_it_was_given(string name)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var back = await TwiceAsync(
            "<Constant _name=\"Name\" type=\"string\" value=\"x\" uid=\"4200\" uid_parent=\"root\" outputs=\"value:4200.v\"/>" +
            "<Node _name=\"Invoke Node\" target=\"Tag.Get Tag\" type=\"{LV.VI}\" uid=\"4201\" uid_parent=\"root\" " +
            $"inputs=\"reference:,error in (no error):,TagName:4200.v\" outputs=\"reference out:,error out:,GetTag:,{name}:4201.p,Value:\"/>" +
            "<Indicator _name=\"Kept\" type=\"bool\" value=\"false\" uid=\"4202\" uid_parent=\"root\" inputs=\"value:4201.p\"/>");
        Assert.Contains($",{name}:4201.", (string)back.Elements("Node").Single().Attribute("outputs")!);
    }
}
