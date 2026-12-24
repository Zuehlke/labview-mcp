using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>A member whose library lies in a subfolder. Found on NI's shipping examples, 2026-12-24. SKIPS without the bundled interpreter.</summary>
public sealed class ComposerLibraryMembershipTests
{
    [Fact]
    public async Task A_member_whose_library_lies_in_a_subfolder_stays_a_member()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        Directory.CreateDirectory(tree.PathOf("support"));
        File.WriteAllText(tree.PathOf("support/Queue.lvlib"), """
            <?xml version='1.0' encoding='UTF-8'?>
            <Library LVVersion="26008000">
              <Item Name="probe.vi" Type="VI" URL="../../probe.vi"/>
            </Library>
            """);
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, """
            <VI _name="Queue.lvlib\3Aprobe.vi" description="Member."><Control _name="a" type="double" value="0" uid="4201" uid_parent="root" outputs="value:"/></VI>
            """);
        var tools = new AixmlTools();
        var composed = await tools.ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
        Assert.True(File.ReadAllBytes(tree.PathOf("probe.vi")).AsSpan().IndexOf("LIBN"u8) >= 0, "the library membership is lost");
    }
}
