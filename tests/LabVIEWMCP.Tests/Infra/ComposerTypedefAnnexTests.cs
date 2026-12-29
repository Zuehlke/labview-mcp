using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A bound string or path typedef kept `annexDDOFlag` on the HOLDER's annex as well as on the body's, and
/// LabVIEW logged `Insane Annex {flags} (0x1000): owner=Type Definition` for each at every load. In what
/// LabVIEW saves it stands on the body alone (2026-12-24, experiments/semantic-oracle, seed 97001).
/// SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerTypedefAnnexTests
{
    [Fact]
    public async Task A_bound_string_typedef_carries_its_drag_and_drop_flag_on_the_body_only()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        var ctl = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "typedef-file", "Note.ctl").Replace("\\", "\\5C");
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $"""
            <VI _name="Probe.vi" description="Bound string typedefs.">
              <Control _name="Note in" type="string" ctl="{ctl}" value="" outputs="value:" uid="4200" uid_parent="root"/>
              <Constant _name="Fixed" type="string" ctl="{ctl}" value="abc" outputs="value:4201.v" uid="4201" uid_parent="root"/>
              <Indicator _name="Note out" type="string" value="" inputs="value:4201.v" uid="4202" uid_parent="root"/>
            </VI>
            """);
        var composed = await new AixmlTools().ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
        var extract = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy,
            ["-x", "-i", tree.PathOf("probe.vi"), "-m", tree.PathOf("probe-main.xml")], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);

        foreach (var heap in new[] { "*_FPHb.xml", "*_BDHb.xml" })
        {
            var holder = XElement.Load(Directory.GetFiles(tree.Root, heap).Single()).Descendants()
                .Single(e => (string?)e.Attribute("class") == "typeDef");
            var body = holder.Element("partsList")!.Elements().Single(e => (string?)e.Attribute("class") == "stdString");
            Assert.Null(Annex(holder).Element("annexDDOFlag"));
            Assert.Equal("2", (string?)Annex(body).Element("annexDDOFlag"));
        }
    }

    private static XElement Annex(XElement owner) =>
        owner.Element("partsList")!.Elements().Single(e => (string?)e.Attribute("class") == "annex");
}
