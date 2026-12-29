using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>Renumbering an element left the lines after the VI on its old uid: NI's Generate Table Data.vi (class terminal uid 11)
/// was refused through the server, while the composer alone took it (2026-12-28).</summary>
public sealed class AixmlTrailersTests
{
    private static string[] Lines(XDocument document) =>
        [.. document.Nodes().OfType<XProcessingInstruction>().Select(p => p.Data)];

    [Fact]
    public void A_raised_uid_takes_its_lines_along()
    {
        var made = AixmlCheck.Fix("""
            <VI _name="X.vi" description="d">
              <Control _name="a" type="ref{UDClassInst}" value="" uid="11" uid_parent="root" outputs="value:11.value"/>
              <Control _name="b" type="double" value="0" uid="110" uid_parent="root" outputs="value:"/>
            </VI>
            <?lvmcp dynamic uids="11,110"?>
            <?lvmcp classes uid="11" names="A.lvlib:11.lvclass"?>
            <?lvmcp place page="11:0" at="11:16,40 110:60,40,h s0:120,8"?>
            <?lvmcp dynreg uid="110" net="11.value"?>
            <?lvmcp polymorph uids="11,12" id="11"?>
            """);
        var document = XDocument.Parse(made.Xml);
        var uid = document.Root!.Elements().First().Attribute("uid")!.Value;
        Assert.NotEqual("11", uid);
        Assert.Equal([$"dynamic uids=\"{uid},110\"", $"classes uid=\"{uid}\" names=\"A.lvlib:11.lvclass\"",
            $"place page=\"{uid}:0\" at=\"{uid}:16,40 110:60,40,h s0:120,8\"", "dynreg uid=\"110\" net=\"11.value\"",
            "polymorph uids=\"11,12\" id=\"11\""], Lines(document));
    }

    [Fact]
    public void A_symbol_is_numbered_in_the_lines_as_well()
    {
        using var tree = new TempTree("lvmcp-trailers-");
        var made = SymbolicUids.Prepare(tree.Write("x.xml", """
            <VI _name="X.vi" description="d">
              <Control _name="a" type="ref{UDClassInst}" value="" uid="obj" uid_parent="root" outputs="value:obj.value"/>
            </VI>
            <?lvmcp classes uid="obj" names="obj.lvclass"?>
            <?lvmcp wirelabel net="obj.value" text="obj.value"?>
            """));
        Assert.Equal([$"classes uid=\"{made.Map["obj"]}\" names=\"obj.lvclass\"",
            $"wirelabel net=\"{made.Map["obj"]}.value\" text=\"obj.value\""], Lines(XDocument.Load(made.PathForLabview)));
    }
}
