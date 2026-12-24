using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A library member beyond the caller's surroundings is found by the link the reader kept.
/// Found by composing NI's shipping examples unedited, 2026-12-24. SKIPS without the bundled interpreter.
/// </summary>
public sealed class ComposerMemberByLinkTests
{
    private static async Task<string> ComposeAsync(TempTree tree, string xml, string vi)
    {
        var composed = await new AixmlTools().ConvertAixmlToViAsync(xml, vi, checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
        var back = Path.ChangeExtension(vi, ".back.xml");
        await new AixmlTools().ConvertViToAixmlAsync(vi, back);
        return back;
    }

    [Fact]
    public async Task A_library_member_far_from_the_caller_is_found_by_the_link_the_reader_kept()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        Directory.CreateDirectory(tree.PathOf(@"Far\Deep\Msg"));
        Directory.CreateDirectory(tree.PathOf(@"App\a\b\c"));
        var callee = tree.PathOf(@"Far\Deep\Msg\Callee Probe.vi");
        await File.WriteAllTextAsync(tree.PathOf("callee.xml"), """
            <VI _name="Callee Probe.vi" description="Callee probe.">
              <Control _name="x" type="double" value="0" uid="4201" uid_parent="root" outputs="value:4201.v" conIdx="8" connection="required"/>
              <Indicator _name="y" type="double" value="0" uid="4202" uid_parent="root" inputs="value:4201.v" conIdx="0" connection="recommended"/>
            </VI>
            <?lvmcp pane="4815"?>
            """);
        await ComposeAsync(tree, tree.PathOf("callee.xml"), callee);
        await File.WriteAllTextAsync(tree.PathOf(@"Far\FarProbe.lvlib"), """
            <?xml version='1.0' encoding='UTF-8'?>
            <Library LVVersion="26008000">
            	<Property Name="NI.Lib.Version" Type="Str">1.0.0.0</Property>
            	<Item Name="Callee Probe.vi" Type="VI" URL="../Deep/Msg/Callee Probe.vi"/>
            </Library>
            """);
        string Caller(string trailer) => $"""
            <VI _name="Caller.vi" description="Caller probe.">
              <Constant _name="x" type="double" value="2" uid="4201" uid_parent="root" outputs="value:4201.v"/>
              <Call uid="4205" uid_parent="root" target="FarProbe.lvlib\3ACallee Probe.vi" inputs="x:4201.v" outputs="y:4205.y"/>
              <Indicator _name="y" type="double" value="0" uid="4202" uid_parent="root" inputs="value:4205.y"/>
            </VI>
            {trailer}
            """;
        var xml = tree.PathOf(@"App\a\b\c\caller.xml");   // its folder is searched too
        var vi = tree.PathOf(@"App\a\b\c\Caller.vi");
        // the fixture is far enough: the name alone finds nothing
        await File.WriteAllTextAsync(xml, Caller(""));
        var refused = await new AixmlTools().ConvertAixmlToViAsync(xml, vi, checkExecutable: false);
        Assert.Contains("FarProbe.lvlib", Res.Str(refused, "errorMessage"));

        await File.WriteAllTextAsync(xml, Caller("<?lvmcp calllink uid=\"4205\" tp=\"1\" path=\"|||||Far|Deep|Msg|Callee Probe.vi\"?>"));
        var back = XDocument.Load(await ComposeAsync(tree, xml, vi)).Root!;
        Assert.Equal(@"FarProbe.lvlib\3ACallee Probe.vi", back.Descendants("Call").Single().Attribute("target")!.Value.Replace(":", @"\3A"));
    }
}
