using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// A typedef with a typedef as a FIELD (issue136's Outer.ctl holds Inner.ctl, as every DQMH "Module Data--cluster.ctl"
/// holds the module's own) was composed plain and left to LabVIEW's Replace. LabVIEW saves the inner one as a holder of
/// its own INSIDE the outer's body, with a TDCC link of its own whose TypedLinkFlags are 2048 (all 525 DQMH VIs,
/// 2026-12-25). SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerTypedefFieldTests
{
    [Fact]
    public async Task A_typedef_with_a_typedef_field_is_composed_bound_with_the_inner_link()
    {
        if (AixmlComposer.Locate(out _) is null || PyLabview.Locate() is not { } bundle) return;
        using var tree = new TempTree("lvmcp-composer-");
        foreach (var f in (string[])["Inner.ctl", "Outer.ctl"])
        {
            File.Copy(Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "reader", "issue136", f), tree.PathOf(f));
            // both older than the VI composed below, Inner no newer than Outer: nothing has drifted
            File.SetLastWriteTimeUtc(tree.PathOf(f), new DateTime(2026, 11, 18, 17, 10, 0, DateTimeKind.Utc));
        }

        XElement Terminal(string kind, string name, int uid, XAttribute wire) => new(kind,
            new XAttribute("_name", name), new XAttribute("type", "cluster{cluster{double.A,double.B}.Inner,int32.Count}"),
            new XAttribute("ctl", tree.PathOf("Outer.ctl").Replace("\\", "\\5C")), new XAttribute("value", "[[1.5,2.5],7]"),
            new XAttribute("uid", uid), new XAttribute("uid_parent", "root"), wire);
        new XElement("VI", new XAttribute("_name", "Probe.vi"), new XAttribute("description", "Nested typedefs."),
            Terminal("Constant", "Fixed", 4200, new XAttribute("outputs", "value:4200.v")),
            Terminal("Indicator", "Out", 4201, new XAttribute("inputs", "value:4200.v"))).Save(tree.PathOf("probe.xml"));
        var tools = new AixmlTools();
        var composed = await tools.ConvertAixmlToViAsync(tree.PathOf("probe.xml"), tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));

        var extract = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy,
            ["-x", "-i", tree.PathOf("probe.vi"), "-m", tree.PathOf("probe-main.xml")], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);
        // the panel and the diagram link both typedefs, the inner one flagged as nested
        var main = XElement.Load(tree.PathOf("probe-main.xml"));
        foreach (var block in (string[])["LIfp", "LIbd"])
            Assert.Equal(["Inner.ctl 2048", "Outer.ctl 0"], main.Descendants(block).Single().Descendants("TDCC")
                .Select(l => l.Element("LinkSaveQualName")!.Elements("String").Last().Value + " " + (string?)l.Attribute("TypedLinkFlags"))
                .Order(StringComparer.Ordinal));

        // and read again nothing is lost: bound, with the value it was given
        await tools.ConvertViToAixmlAsync(tree.PathOf("probe.vi"), tree.PathOf("back.xml"));
        var text = await File.ReadAllTextAsync(tree.PathOf("back.xml"));
        var bound = XElement.Parse(text[..(text.IndexOf("</VI>", StringComparison.Ordinal) + 5)]).Elements()
            .Where(e => ((string?)e.Attribute("ctl"))?.EndsWith("Outer.ctl", StringComparison.Ordinal) == true).ToList();
        Assert.Equal(["Constant", "Indicator"], bound.Select(e => e.Name.LocalName).Order(StringComparer.Ordinal));
        Assert.Equal("[[1.5,2.5],7]", (string?)bound.Single(e => e.Name.LocalName == "Constant").Attribute("value"));
    }

    /// <summary>
    /// Create User Event fed by such a constant labelled the TypeDef itself instead of the type inside it, and
    /// LabVIEW would not load the VI: "LabVIEW load error code 1", all three event VIs of the Thermal Chamber
    /// example with the 50 VIs calling them (2026-12-27).
    /// </summary>
    [Fact]
    public async Task A_user_event_of_a_bound_typedef_names_the_type_inside_the_typedef()
    {
        if (AixmlComposer.Locate(out _) is null || PyLabview.Locate() is not { } bundle) return;
        using var tree = new TempTree("lvmcp-composer-");
        foreach (var f in (string[])["Inner.ctl", "Outer.ctl"])
        {
            File.Copy(Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "reader", "issue136", f), tree.PathOf(f));
            File.SetLastWriteTimeUtc(tree.PathOf(f), new DateTime(2026, 11, 18, 17, 10, 0, DateTimeKind.Utc));
        }
        var ctl = tree.PathOf("Outer.ctl").Replace("\\", "\\5C");
        await File.WriteAllTextAsync(tree.PathOf("probe.xml"), $$"""
            <VI _name="Probe.vi" description="A user event of a typedef.">
              <Constant _name="Moved" type="cluster{cluster{double.A,double.B}.Inner,int32.Count}" ctl="{{ctl}}" value="[[0,0],0]" uid="4200" uid_parent="root" outputs="value:4200.value"/>
              <Node _name="Create User Event" uid="4201" uid_parent="root" inputs="user event datatype:4200.value" outputs="user event:4201.user event"/>
            </VI>
            """);
        var composed = await new AixmlTools().ConvertAixmlToViAsync(tree.PathOf("probe.xml"), tree.PathOf("probe.vi"), checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
        var extract = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy,
            ["-x", "-i", tree.PathOf("probe.vi"), "-m", tree.PathOf("probe-main.xml")], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);
        var types = XElement.Load(tree.PathOf("probe-main.xml")).Descendants("VCTP").Single().Descendants("TypeDesc").ToList();
        Assert.Contains(types, t => (string?)t.Attribute("RefType") == "UserEvent");
        Assert.DoesNotContain(types, t => (string?)t.Attribute("Type") == "TypeDef" && t.Attribute("Label") is not null);
    }
}
