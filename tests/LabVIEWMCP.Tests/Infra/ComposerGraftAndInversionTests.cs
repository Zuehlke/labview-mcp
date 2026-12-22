using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Two composer faults the CLD cold builds of 2026-12-22 met (docs/keep-supplied-front-panel.md 6j):
/// - a Compound Arithmetic with no `inversions` kept its DONOR's inverted input: a three-input AND
///   came out as a AND NOT b AND c, with every check clean;
/// - a ctl= bound INDICATOR's typedef holder lacked bit 0x1, which LabVIEW sets on every
///   indicator's. Pasted by lvai_graft_diagram the terminal became a CONTROL and lost its wire.
/// SKIPS where the bundled interpreter is missing, as the other composer tests do.
/// </summary>
public sealed class ComposerGraftAndInversionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cldfix-" + Guid.NewGuid().ToString("n")[..8]);

    public ComposerGraftAndInversionTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private async Task<string?> ComposeAsync(string aixml)
    {
        if (AixmlComposer.Locate(out _) is not { } setup || PyLabview.Locate() is null) return null;
        var xml = Path.Combine(_dir, "probe.xml");
        var vi = Path.Combine(_dir, "Probe.vi");
        await File.WriteAllTextAsync(xml, aixml);
        var composed = await AixmlComposer.ComposeAsync(setup, xml, vi, [], 300, default);
        Assert.True(composed.Written, composed.Message);
        return vi;
    }

    private async Task<XElement> HeapAsync(string vi, string suffix)
    {
        var x = Path.Combine(_dir, "x");
        Directory.CreateDirectory(x);
        var bundle = PyLabview.Locate()!;
        var run = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy, ["-x", "-i", vi, "-m", Path.Combine(x, "Probe.xml")], 120, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        return XElement.Load(Directory.GetFiles(x, "*" + suffix).Single());
    }

    [Theory]
    [InlineData("", 0)]                                         // none written: none inverted
    [InlineData(" inversions=\"i, , , \"", 1)]                  // the control: a written one is kept
    public async Task A_compound_arithmetic_inverts_only_what_the_document_says(string inversions, int inverted)
    {
        var vi = await ComposeAsync($"""
            <VI _name="Probe.vi" description="Three-input AND.">
              <Control _name="a" type="bool" value="false" outputs="value:4210.v" uid="4210" uid_parent="root"/>
              <Control _name="b" type="bool" value="false" outputs="value:4211.v" uid="4211" uid_parent="root"/>
              <Control _name="c" type="bool" value="false" outputs="value:4212.v" uid="4212" uid_parent="root"/>
              <Node _name="Compound Arithmetic" operation="AND"{inversions} inputs="value:4210.v,value:4211.v,value:4212.v" outputs="result:4220.r" uid="4220" uid_parent="root"/>
              <Indicator _name="all" type="bool" value="false" inputs="value:4220.r" uid="4230" uid_parent="root"/>
            </VI>
            """);
        if (vi is null) return;
        var back = Path.Combine(_dir, "back.xml");
        var script = Path.Combine(RepoTree.Root, "scripts", "aixml-pylabview", "vi2aixml.py");
        var run = await PyLabview.RunAsync(PyLabview.Locate()!, script, [vi, back], 120, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        var node = XElement.Load(back).Descendants("Node").Single(n => (string?)n.Attribute("_name") == "Compound Arithmetic");
        Assert.Equal(inverted, ((string?)node.Attribute("inversions") ?? "").Split(',').Count(i => i.Trim().Length > 0));
    }

    [Theory]
    [InlineData("Indicator", 1)]
    [InlineData("Control", 0)]
    public async Task A_bound_typedef_holder_says_whether_it_is_an_indicator(string kind, int bit)
    {
        var ctl = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "bind-typedef", "Types", "Gain.ctl");
        var bind = ctl.Replace("\\", "\\5C").Replace(":", "\\3A");
        var vi = await ComposeAsync(kind == "Indicator"
            ? $"""
              <VI _name="Probe.vi" description="x">
                <Constant _name="c" type="double" value="1" outputs="value:4210.v" uid="4210" uid_parent="root"/>
                <Indicator _name="Gain" type="double" value="0" inputs="value:4210.v" ctl="{bind}" uid="4230" uid_parent="root"/>
              </VI>
              """
            : $"""
              <VI _name="Probe.vi" description="x">
                <Control _name="Gain" type="double" value="0" outputs="value:4230.v" ctl="{bind}" uid="4230" uid_parent="root"/>
                <Indicator _name="o" type="double" value="0" inputs="value:4230.v" uid="4231" uid_parent="root"/>
              </VI>
              """);
        if (vi is null) return;
        var holder = (await HeapAsync(vi, "_FPHb.xml")).Descendants("ddo").Single(d => (string?)d.Attribute("class") == "typeDef");
        Assert.Equal(bit, int.Parse(holder.Element("objFlags")!.Value) & 1);
    }
}
