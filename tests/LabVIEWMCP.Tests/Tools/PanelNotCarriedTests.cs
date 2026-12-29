using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// What a front panel shows beside its controls has no AIXML element. Until 2026-12-25 an export lost it
/// without a word: 794 of the 1607 VIs of NI's LabVIEW 2026 examples have free texts, 58 a tab control,
/// 122 lines, boxes or pictures. What no trailer carries is a comment in the export and a field of the answer.
/// </summary>
public sealed class PanelNotCarriedTests
{
    [Fact]
    public void The_readers_panel_note_becomes_a_field_of_the_answer()
    {
        using var tree = new TempTree("lvmcp-panelnote-");
        var xml = tree.PathOf("a.xml");
        File.WriteAllText(xml, "<VI _name=\"a.vi\" description=\"\"/>\n" +
                               "<!-- vi2aixml: panel not carried: 3 panes with splitter bars &amp; more -->\n" +
                               "<!-- vi2aixml: panel not carried: 2 pictures -->");
        var fields = ControlLooks.NotCarriedFields(xml, notes: true).ToDictionary(f => f.Key, f => f.Value);
        Assert.Equal(["panelNotCarried", "panelNote"], fields.Keys);
        Assert.Equal(["3 panes with splitter bars & more", "2 pictures"],
                     fields["panelNotCarried"]!.AsArray().Select(l => (string?)l));
    }

    [Theory]
    [InlineData(@"Controls and Indicators\Containers\Resizable Panel with Splitter Bars.vi", "3 panes with splitter bars")]
    [InlineData(@"control\PID\Gain Scheduling Simulator.vi", "2 group(s) of objects")]
    public async Task The_export_of_an_NI_example_names_what_it_loses(string example, string expected)
    {
        if (AixmlComposer.Locate(out _) is null || ShippingExamples.Find(example) is not { } vi) return;
        using var tree = new TempTree("lvmcp-panelnote-");
        var answer = JsonNode.Parse(await AixmlTools.ReadViCoreAsync(vi, tree.PathOf("one.xml"), returnContent: false,
            maxContentChars: 1000, timeoutSeconds: 180, refresh: false, roots: []))!;
        Assert.Contains(answer["panelNotCarried"]!.AsArray(), l => ((string)l!).Contains(expected));
        Assert.Contains("pylv_route", (string?)answer["panelNote"]);
    }
}
