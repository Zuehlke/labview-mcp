using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// A typedef binding the export cannot name is a COMMENT in the AIXML, which a caller that reads the
/// answer never saw: lvai_convert_vi_to_aixml and lvai_convert_vis_to_aixml name it (2026-12-25).
/// </summary>
public sealed class TypedefNotCarriedTests
{
    private const string Line = "Control 'A &lt;m&gt;' is an instance of C:\\x\\RealMatrix.ctl, an array typedef";

    [Fact]
    public void The_readers_note_becomes_a_field_beside_the_one_for_looks()
    {
        using var tree = new TempTree("lvmcp-notcarried-");
        var xml = tree.PathOf("a.xml");
        File.WriteAllText(xml, $"<VI _name=\"a.vi\" description=\"\"/>\n<!-- vi2aixml: typedef not carried: {Line} -->\n" +
                               "<!-- vi2aixml: look not carried: 'B' is Menu Ring -->");
        var fields = ControlLooks.NotCarriedFields(xml, notes: true).ToDictionary(f => f.Key, f => f.Value);
        Assert.Equal(["lookNotCarried", "lookNote", "typedefNotCarried", "typedefNote"], fields.Keys);
        Assert.Equal("Control 'A <m>' is an instance of C:\\x\\RealMatrix.ctl, an array typedef",
                     (string?)Assert.Single(fields["typedefNotCarried"]!.AsArray()));
        File.WriteAllText(xml, "<VI _name=\"a.vi\" description=\"\"/>");
        Assert.Empty(ControlLooks.NotCarriedFields(xml, notes: true));
    }

    [Fact]
    public async Task Both_export_tools_name_a_typedef_inside_a_set()
    {
        if (AixmlComposer.Locate(out _) is not { } setup ||
            ShippingExamples.Find(@"Design Patterns\Registration Map\Move Window Into Unused Position.vi") is not { } vi) return;
        using var tree = new TempTree("lvmcp-notcarried-");
        var one = JsonNode.Parse(await AixmlTools.ReadViCoreAsync(vi, tree.PathOf("one.xml"), returnContent: false,
            maxContentChars: 1000, timeoutSeconds: 180, refresh: false, roots: []))!;
        Assert.Contains("LVRectTypeDef.ctl", one["typedefNotCarried"]!.ToJsonString());
        Assert.Contains("lvai_bind_pane_typedef", (string?)one["typedefNote"]);

        var many = JsonNode.Parse(await new AixmlTools().ConvertVisToAixmlCoreAsync(vi, tree.PathOf("many"),
            returnContent: false, maxContentChars: 1000, timeoutSeconds: 180, refresh: false, roots: []))!;
        Assert.Matches("typedefNotCarried[^]]*LVRectTypeDef.ctl", many.ToJsonString());
    }
}
