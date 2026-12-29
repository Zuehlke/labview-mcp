using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A control whose label is HIDDEN keeps it hidden through an export and a composition: labelVisible="false".
/// Until 2026-12-25 the label came back in sight without a word where no place trailer named the control (19 of 114
/// hidden labels in 225 of NI's examples).
/// The composer cases SKIP without the bundled interpreter.
/// </summary>
public sealed class ComposerHiddenLabelTests
{
    private const string Probe = """
        <VI _name="Probe.vi" description="Probe.">
          <Control _name="hid" type="double" labelVisible="false" uid="4201" uid_parent="root" value="0" outputs="value:4201.v"/>
          <Indicator _name="shown" type="double" uid="4202" uid_parent="root" value="0" inputs="value:4201.v"/>
          <Control _name="named" type="bool" caption="Go" uid="4203" uid_parent="root" value="false" outputs="value:"/>
        </VI>
        """;

    private static async Task<(XDocument Panel, XElement Read)?> ComposeAsync(string document)
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return null;
        using var tree = new TempTree("lvmcp-label-");
        var (xml, vi, back, bundle) = (tree.PathOf("p.xml"), tree.PathOf("Probe.vi"), tree.PathOf("back.xml"), tree.PathOf("bundle"));
        await File.WriteAllTextAsync(xml, document);
        foreach (var (script, args) in new (string, string[])[]
                 { ("aixml2vi.py", [xml, vi, "--keep", bundle]), ("vi2aixml.py", [vi, back]) })
        {
            var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, script), args, 300, default);
            Assert.True(run.ExitCode == 0, run.StdErr);
        }
        return (XDocument.Load(Path.Combine(bundle, "Probe_FPHb.xml")), XDocument.Load(back).Root!);
    }

    private static bool Hidden(XDocument panel, string label) =>
        (int.Parse(panel.Descendants().Single(e => e.Attribute("class")?.Value == "label" && e.Element("partID")?.Value == "16"
            && e.Element("textRec")?.Element("text")?.Value == $"\"{label}\"").Element("objFlags")!.Value) & 8) != 0;

    private static string? Said(XElement vi, string name) =>
        vi.Elements().Single(e => e.Attribute("_name")?.Value == name).Attribute("labelVisible")?.Value;

    [Fact]
    public async Task A_hidden_label_stays_hidden_and_is_read_back()
    {
        if (await ComposeAsync(Probe) is not { } vi) return;
        Assert.True(Hidden(vi.Panel, "hid"));
        Assert.False(Hidden(vi.Panel, "shown"));
        Assert.Equal("false", Said(vi.Read, "hid"));
        Assert.Null(Said(vi.Read, "shown"));
        Assert.Null(Said(vi.Read, "named"));        // the shown caption says it
    }

    [Fact]
    public async Task The_attribute_holds_beside_a_place_that_does_not_say_hidden()
    {
        if (await ComposeAsync(Probe + """

            <?lvmcp place at="4201:100,40 4202:100,240"?>
            <?lvmcp paneltext z="0" bounds="10,20,60,400" text="Overview"?>
            """) is not { } vi) return;
        Assert.True(Hidden(vi.Panel, "hid"));
        Assert.False(Hidden(vi.Panel, "shown"));
    }

    [Fact]
    public void The_check_takes_the_attribute_and_names_an_unknown_value()
    {
        Assert.DoesNotContain(AixmlCheck.Check(Probe), f => f.Code == "labelVisibleUnknown");
        var bad = Probe.Replace("labelVisible=\"false\"", "labelVisible=\"no\"", StringComparison.Ordinal);
        var finding = Assert.Single(AixmlCheck.Check(bad), f => f.Code == "labelVisibleUnknown");
        Assert.Equal(("4201", AixmlCheck.Severity.Error), (finding.Uid, finding.Severity));
    }
}
