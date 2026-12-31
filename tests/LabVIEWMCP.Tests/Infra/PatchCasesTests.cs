using System.Text.RegularExpressions;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// patch_cases.py: structures changed in the ORIGINAL file (issue #336) - selectors, frames and tunnels that go, event frames
/// that join, Event Data Nodes, references to controls that are there. The same edits were loaded and RUN in LabVIEW 2026 on
/// 2026-12-31 (docs/in-place-edits.md section 17). The cases SKIP without the bundled interpreter.
/// </summary>
public sealed class PatchCasesTests
{
    private const string Events = """
        <VI _name="E.vi" description="Events.">
          <Control _name="go" type="bool" uid="4201" uid_parent="root" value="false" outputs="value:"/>
          <Control _name="num" type="double" uid="4202" uid_parent="root" value="1" outputs="value:4202.v"/>
          <Control _name="txt" type="string" uid="4203" uid_parent="root" value="" outputs="value:"/>
          <Structure _name="While Loop" uid="4400" uid_parent="root">
            <Control _name="stop" type="bool" uid="4204" uid_parent="4400" value="false" outputs="value:4204.v"/>
            <Condition inputs="value:4204.v" uid="4401" uid_parent="4400" value="stop"/>
            <Tunnel _id="In1" uid="4420" uid_parent="4400" inputs="value:4202.v" outputs="value:4420.v"/>
            <Structure _name="Event Structure" uid="4500" uid_parent="4400">
              <Tunnel _id="In1" uid="4501" uid_parent="4500" inputs="value:4420.v"/>
              <CaseFrame selector="Timeout" uid="4510" uid_parent="4500">
                <Tunnel _id="In1" uid="4511" uid_parent="4510" outputs="value:4511.v"/>
                <Tunnel _id="Out1" uid="4512" uid_parent="4510" inputs="value:4511.v"/>
              </CaseFrame>
              <CaseFrame selector="&quot;go&quot;\3A Value Change" uid="4520" uid_parent="4500">
                <Tunnel _id="In1" uid="4521" uid_parent="4520" outputs="value:4521.v"/>
                <Node _name="Event Data Node" fields="NewVal" outputs="NewVal:4524.n" uid="4524" uid_parent="4520"/>
                <Node _name="Not" uid="4527" uid_parent="4520" inputs="x:4524.n" outputs="not x?:"/>
                <Node _name="Negate" uid="4523" uid_parent="4520" inputs="x:4521.v" outputs="-x:4523.s"/>
                <Tunnel _id="Out1" uid="4522" uid_parent="4520" inputs="value:4523.s"/>
              </CaseFrame>
              <CaseFrame selector="&quot;stop&quot;\3A Value Change" uid="4530" uid_parent="4500">
                <Tunnel _id="In1" uid="4531" uid_parent="4530" outputs="value:4531.v"/>
                <Tunnel _id="Out1" uid="4532" uid_parent="4530" inputs="value:4531.v"/>
              </CaseFrame>
              <Tunnel _id="Out1" uid="4595" uid_parent="4500" outputs="value:4595.v"/>
            </Structure>
            <Tunnel _id="Out1" uid="4430" uid_parent="4400" inputs="value:4595.v" outputs="value:4430.v"/>
          </Structure>
          <Indicator _name="out" type="double" uid="4205" uid_parent="root" value="0" inputs="value:4430.v"/>
        </VI>
        """;

    private const string Cases = """
        <VI _name="K.vi" description="Case.">
          <Control _name="sel" type="int32" uid="4201" uid_parent="root" value="0" outputs="value:4201.v"/>
          <Control _name="num" type="double" uid="4202" uid_parent="root" value="1" outputs="value:4202.v"/>
          <Structure _name="Case Structure" selectin="4201.v" uid="4300" uid_parent="root">
            <Tunnel _id="In1" uid="4301" uid_parent="4300" inputs="value:4202.v"/>
            <CaseFrame selector="0, Default" uid="4310" uid_parent="4300" selectout="">
              <Tunnel _id="In1" uid="4311" uid_parent="4310" outputs="value:4311.v"/>
              <Tunnel _id="Out1" uid="4312" uid_parent="4310" inputs="value:4311.v"/>
            </CaseFrame>
            <CaseFrame selector="1" uid="4320" uid_parent="4300" selectout="">
              <Tunnel _id="In1" uid="4321" uid_parent="4320" outputs="value:4321.v"/>
              <Node _name="Negate" uid="4323" uid_parent="4320" inputs="x:4321.v" outputs="-x:4323.n"/>
              <Tunnel _id="Out1" uid="4322" uid_parent="4320" inputs="value:4323.n"/>
            </CaseFrame>
            <CaseFrame selector="2..4" uid="4330" uid_parent="4300" selectout="">
              <Tunnel _id="In1" uid="4331" uid_parent="4330" outputs="value:4331.v"/>
              <Tunnel _id="Out1" uid="4332" uid_parent="4330" inputs="value:4331.v"/>
            </CaseFrame>
            <Tunnel _id="Out1" uid="4302" uid_parent="4300" outputs="value:4302.v"/>
          </Structure>
          <Indicator _name="out" type="double" uid="4203" uid_parent="root" value="0" inputs="value:4302.v"/>
        </VI>
        """;

    private static XElement Structure(XElement vi, string name) =>
        vi.Descendants("Structure").First(e => e.Attribute("_name")!.Value == name);
    private static List<XElement> Frames(XElement vi, string name) => Structure(vi, name).Elements("CaseFrame").ToList();
    private static string[] Selectors(XElement vi, string name) =>
        Frames(vi, name).Select(f => Regex.Replace(f.Attribute("selector")!.Value.Replace("\\2C", ","), @"\s+", " ").Trim()).ToArray();
    private static XElement Named(XElement vi, string name) => vi.Descendants().First(e => e.Attribute("_name")?.Value == name);
    private static string Uid(XElement e) => e.Attribute("uid")!.Value;

    private static XElement Into(XElement parent, string xml)
    {
        var e = XElement.Parse(xml);
        foreach (var x in e.DescendantsAndSelf()) x.SetAttributeValue("uid_parent", x == e ? Uid(parent) : Uid(x.Parent!));
        parent.Add(e);
        return e;
    }

    /// <summary>Every element both documents hold by uid lies in the same diagram: nothing was made anew.</summary>
    private static void AssertKept(PatchEditTests.Result r, params string[] uids)
    {
        var after = r.After!.Descendants().Where(e => e.Attribute("uid") is not null).ToDictionary(Uid);
        foreach (var u in uids) Assert.True(after.ContainsKey(u), "uid " + u + " is gone");
    }

    [Fact]
    public async Task A_case_selector_changes_in_place()
    {
        var r = await PatchEditTests.PatchAsync(vi =>
        {
            var f = Frames(vi, "Case Structure");
            f[0].SetAttributeValue("selector", "0");
            f[1].SetAttributeValue("selector", "1, 7");
            f[2].SetAttributeValue("selector", "2..5, Default");
        }, probe: Cases);
        if (r is null) return;
        Assert.True(r.Exit == 0, r.Error);
        Assert.Equal(["0", "1, 7", "2..5, Default"], Selectors(r.After!, "Case Structure"));
        AssertKept(r, r.Before.Descendants().Where(e => e.Attribute("uid") is not null).Select(Uid).ToArray());
    }

    [Fact]
    public async Task An_event_selector_changes_in_place()
    {
        var r = await PatchEditTests.PatchAsync(vi =>
        {
            var f = Frames(vi, "Event Structure");
            f[1].SetAttributeValue("selector", "\"go\", \"stop\"\\3A Value Change");
            f[2].SetAttributeValue("selector", "\"txt\"\\3A Mouse Down");
            // the export names the data node the composer gave the frame; NewVal is no field of a mouse event
            f[2].Elements("Node").Where(n => n.Attribute("_name")!.Value == "Event Data Node").Remove();
        }, probe: Events);
        if (r is null) return;
        Assert.True(r.Exit == 0, r.Error);
        var now = Selectors(r.After!, "Event Structure");
        Assert.Contains("\"stop\"", now[1]);
        Assert.Contains("\"txt\"", now[2]);
        Assert.Contains("Mouse Down", now[2]);
        AssertKept(r, Uid(Named(r.Before, "Negate")), Uid(Named(r.Before, "Not")));
    }

    [Fact]
    public async Task A_case_goes_with_its_code_and_the_others_keep_theirs()
    {
        var r = await PatchEditTests.PatchAsync(vi =>
        {
            var f = Frames(vi, "Case Structure");
            f[0].Remove();
            f[1].SetAttributeValue("selector", "1, Default");
        }, probe: Cases);
        if (r is null) return;
        Assert.True(r.Exit == 0, r.Error);
        Assert.Equal(["1, Default", "2..4"], Selectors(r.After!, "Case Structure"));
        AssertKept(r, Uid(Named(r.Before, "Negate")), Uid(Structure(r.Before, "Case Structure")));
    }

    [Fact]
    public async Task A_tunnel_goes_and_what_it_fed_is_left_unwired()
    {
        var r = await PatchEditTests.PatchAsync(vi =>
        {
            foreach (var t in Structure(vi, "Case Structure").Descendants("Tunnel").Where(t => t.Attribute("_id")!.Value == "Out1").ToList())
                t.Remove();
        }, probe: Cases);
        if (r is null) return;
        Assert.True(r.Exit == 0, r.Error);
        Assert.DoesNotContain(r.After!.Descendants("Tunnel"), t => t.Attribute("_id")!.Value == "Out1");
        Assert.Equal("value:", Named(r.After!, "out").Attribute("inputs")!.Value);
    }

    [Fact]
    public async Task An_event_frame_joins_in_the_middle_with_its_data_node_and_a_property_node()
    {
        var r = await PatchEditTests.PatchAsync(vi =>
        {
            var s = Structure(vi, "Event Structure");
            var f = Into(s, """
                <CaseFrame selector="&quot;txt&quot;\3A Value Change" uid="990100">
                  <Tunnel _id="In1" uid="990101" outputs="value:990101.v"/>
                  <Tunnel _id="Out1" uid="990103" inputs="value:990101.v"/>
                  <Node _name="Event Data Node" fields="CtlRef,NewVal" outputs="CtlRef:990105.c,NewVal:" uid="990105"/>
                  <Node _name="Property Node" type="{LV.Control}" uid="990106" fields="read+Visible" inputs="reference:990105.c" outputs="reference out:,Visible:"/>
                </CaseFrame>
                """);
            f.Remove();
            Frames(vi, "Event Structure")[0].AddAfterSelf(f);
        }, probe: Events);
        if (r is null) return;
        Assert.True(r.Exit == 0, r.Error);
        var f = Frames(r.After!, "Event Structure");
        Assert.Equal(4, f.Count);
        Assert.Contains("\"txt\"", f[1].Attribute("selector")!.Value);
        var data = f[1].Elements("Node").Single(n => n.Attribute("_name")!.Value == "Event Data Node");
        Assert.Contains(data.Attribute("outputs")!.Value["CtlRef:".Length..].Split(',')[0], Named(f[1], "Property Node").Attribute("inputs")!.Value);
        AssertKept(r, Uid(Named(r.Before, "Negate")), Uid(Named(r.Before, "Not")));
    }

    /// <summary>An output tunnel no frame of the scratch VI wires had no type there ("no typed wire reaches it"): ten of the first
    /// twelve event frames added to NI's examples.</summary>
    [Fact]
    public async Task A_new_event_frame_may_leave_the_tunnels_unwired()
    {
        var r = await PatchEditTests.PatchAsync(vi =>
        {
            var s = Structure(vi, "Event Structure");
            Frames(vi, "Event Structure")[0].AddAfterSelf(XElement.Parse($"""
                <CaseFrame selector="&quot;txt&quot;\3A Mouse Down" uid="990500" uid_parent="{Uid(s)}">
                  <Tunnel _id="In1" uid="990501" uid_parent="990500" outputs="value:"/>
                  <Tunnel _id="Out1" uid="990502" uid_parent="990500" inputs="value:"/>
                </CaseFrame>
                """));
        }, probe: Events);
        if (r is null) return;
        Assert.True(r.Exit == 0, r.Error);
        Assert.Equal(4, Frames(r.After!, "Event Structure").Count);
        Assert.DoesNotContain("lvmcp", r.After!.ToString());
    }

    [Fact]
    public async Task A_new_tunnel_leaves_every_frame_of_an_event_structure()
    {
        var r = await PatchEditTests.PatchAsync(vi =>
        {
            var s = Structure(vi, "Event Structure");
            var k = 990600;
            foreach (var f in Frames(vi, "Event Structure"))
            {
                Into(f, $"""<Constant type="string" value="s{k}" uid="{k}" outputs="value:{k}.v"/>""");
                Into(f, $"""<Tunnel _id="Out9" uid="{k + 1}" inputs="value:{k}.v"/>""");
                k += 2;
            }
            Into(s, """<Tunnel _id="Out9" uid="990650" outputs="value:990650.v"/>""");
            Into(s.Parent!, """<Indicator _name="which" type="string" uid="990651" value="" inputs="value:990650.v"/>""");
        }, probe: Events);
        if (r is null) return;
        Assert.True(r.Exit == 0, r.Error);
        Assert.Equal(["s990600", "s990602", "s990604"], Frames(r.After!, "Event Structure").Select(
            f => f.Elements("Constant").Single().Attribute("value")!.Value));
        Assert.NotEqual("value:", Named(r.After!, "which").Attribute("inputs")!.Value);
    }

    /// <summary>The issue's acceptance example in small: controls and the event frames that handle them go together, one array
    /// and one frame take their place, all in one edit.</summary>
    [Fact]
    public async Task A_control_and_the_event_frame_that_handles_it_go_in_one_edit()
    {
        var r = await PatchEditTests.PatchAsync(vi =>
        {
            Named(vi, "go").Remove();
            var gone = Frames(vi, "Event Structure")[1];
            gone.AddAfterSelf(XElement.Parse($"""
                <CaseFrame selector="&quot;Boxes&quot;\3A Mouse Down" uid="990200" uid_parent="{Uid(gone.Parent!)}">
                  <Tunnel _id="In1" uid="990201" uid_parent="990200" outputs="value:990201.v"/>
                  <Tunnel _id="Out1" uid="990202" uid_parent="990200" inputs="value:990201.v"/>
                  <Node _name="Event Data Node" fields="Button,Coords" outputs="Button:,Coords:" uid="990203" uid_parent="990200"/>
                </CaseFrame>
                """));
            gone.Remove();
            vi.Add(XElement.Parse("""<Indicator _name="Boxes" type="array.2{string}" uid="990210" uid_parent="root" value="" inputs="value:"/>"""));
        }, probe: Events);
        if (r is null) return;
        Assert.True(r.Exit == 0, r.Error);
        Assert.DoesNotContain(r.After!.Descendants(), e => e.Attribute("_name")?.Value is "go" or "Negate");
        Assert.Equal("array.2{string}", Named(r.After!, "Boxes").Attribute("type")!.Value);
        Assert.Contains("\"Boxes\"", Selectors(r.After!, "Event Structure")[1]);
        Assert.Equal(3, Frames(r.After!, "Event Structure").Count);
    }

    [Fact]
    public async Task A_control_an_event_frame_still_handles_stays()
    {
        var r = await PatchEditTests.PatchAsync(vi => Named(vi, "go").Remove(), probe: Events);
        if (r is null) return;
        Assert.Equal(2, r.Exit);
        Assert.Contains("CANNOT PATCH", r.Error);
        Assert.DoesNotContain("internalError", r.Error);
        Assert.False(r.Written);
    }

    /// <summary>
    /// A Property Node, a reference and a local variable name controls that were there before. The node's class is an index into
    /// its file's type list (oMId): carried over as it was, LabVIEW answered "Property Node: Invalid property".
    /// </summary>
    [Fact]
    public async Task New_code_links_to_the_controls_that_are_there()
    {
        var r = await PatchEditTests.PatchAsync(vi =>
        {
            var f = Frames(vi, "Event Structure")[1];
            Into(f, """<Node _name="Property Node" link="num" type="{LV.Digital}" fields="write+Disabled" uid="990300" inputs="Disabled:990301.v"/>""");
            Into(f, """<Constant type="uint8" value="2" uid="990301" outputs="value:990301.v"/>""");
            Into(f, """<Node _name="Local Variable" element="txt" uid="990302" inputs="txt:990303.v"/>""");
            Into(f, """<Constant type="string" value="hi" uid="990303" outputs="value:990303.v"/>""");
            Into(f, """<Node _name="VI Server Reference" element="txt" uid="990304" outputs="txt:990304.r"/>""");
            Into(f, """<Node _name="Property Node" type="{LV.Control}" uid="990305" fields="read+Visible" inputs="reference:990304.r" outputs="reference out:,Visible:"/>""");
        }, probe: Events, written: async (setup, vi) =>
        {
            var dir = Path.Combine(Path.GetDirectoryName(vi)!, "classes");
            var script = Path.Combine(Path.GetDirectoryName(vi)!, "classes.py");
            await File.WriteAllTextAsync(script, """
                import sys, xml.etree.ElementTree as ET
                sys.path.insert(0, sys.argv[1])
                import lvheap
                b = lvheap.Bundle(lvheap.extract(sys.argv[2], sys.argv[3]), collections=True)
                for n in [n for n in b.bd.iter() if n.get("class") == "propNode"]:
                    t = b.tree(b.flat_of_consolidated(int(n.findtext("oMId"), 16)))
                    print(t.get("Type"), t.get("RefType"), len(t.get("Label") or ""))
                """);
            var run = await PyLabview.RunAsync(setup.Bundle, script, [setup.ComposerDirectory, vi, dir], 60, default);
            Assert.True(run.ExitCode == 0, run.StdErr);
            var lines = run.StdOut.Replace("\r", "").Trim().Split('\n').Where(l => l.Contains("Refnum") || !l.Contains('.')).ToArray();
            Assert.Equal(["Refnum LVObjCtl 0", "Refnum LVObjCtl 0"], lines);
        });
        if (r is null) return;
        Assert.True(r.Exit == 0, r.Error);
        var now = Frames(r.After!, "Event Structure")[1];
        Assert.Equal("num", now.Elements("Node").Single(n => n.Attribute("link") is not null).Attribute("link")!.Value);
        Assert.Equal("txt", Named(now, "Local Variable").Attribute("element")!.Value);
        Assert.Equal("txt", Named(now, "VI Server Reference").Attribute("element")!.Value);
        Assert.Equal(r.Before.Descendants("Control").Count(), r.After!.Descendants("Control").Count());
    }

    [Fact]
    public async Task The_cluster_of_a_property_node_feeds_an_unbundle()
    {
        var r = await PatchEditTests.PatchAsync(vi =>
        {
            var f = Frames(vi, "Event Structure")[2];
            Into(f, """<Node _name="Property Node" link="txt" type="{LV.String}" fields="read+Bounds" uid="990400" outputs="Bounds:990400.b"/>""");
            Into(f, """<Node _name="Unbundle By Name" uid="990401" inputs="input cluster:990400.b" outputs="Width:990401.w"/>""");
            Into(f, """<Node _name="Increment" uid="990402" inputs="x:990401.w" outputs="x+1:"/>""");
        }, probe: Events);
        if (r is null) return;
        Assert.True(r.Exit == 0, r.Error);
        Assert.DoesNotContain("x:\"", Named(Frames(r.After!, "Event Structure")[2], "Increment").ToString());
    }

    [Fact]
    public async Task Everything_that_cannot_be_written_is_refused_together()
    {
        var r = await PatchEditTests.PatchAsync(vi =>
        {
            Named(vi, "out").SetAttributeValue("type", "int32");
            Named(vi, "txt").SetAttributeValue("type", "path");
            vi.SetAttributeValue("execution", "x");
        }, probe: Events);
        if (r is null) return;
        Assert.Equal(2, r.Exit);
        Assert.Contains("(out)", r.Error);
        Assert.Contains("(txt)", r.Error);
        Assert.Contains("execution of <VI>", r.Error);
        Assert.False(r.Written);
    }

    /// <summary>A document often comes back without the lines after &lt;/VI&gt;: the registration an event frame of a user
    /// event needs is then read from the original export.</summary>
    [Fact]
    public async Task A_user_event_frame_is_changed_without_the_trailers()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var skeleton = await File.ReadAllTextAsync(RepoTree.Path("scripts", "aixml-skeletons", "user-event-two-loops.xml"));
        var r = await PatchEditTests.PatchAsync(vi =>
        {
            foreach (var n in vi.NodesAfterSelf().ToList()) n.Remove();
            Frames(vi, "Event Structure")[0].SetAttributeValue("selector", "<Tick>\\3A User Event ; \"Ticks To Send\"\\3A Value Change");
        }, probe: AixmlShorthand.Expand(skeleton).Xml);
        Assert.True(r!.Exit == 0, r.Error);
        var now = Selectors(r.After!, "Event Structure")[0];
        Assert.Contains("<Tick>", now);
        Assert.Contains("\"Ticks To Send\"", now);
    }
}
