using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// patch_edit.py writes an AIXML edit into the ORIGINAL file: what the edit does not name keeps its uid, place and wires
/// (docs/in-place-edits.md section 17). The cases SKIP without the bundled interpreter.
/// </summary>
public sealed class PatchEditTests
{
    private const string Probe = """
        <VI _name="Probe.vi" description="Probe.">
          <Control _name="x" type="double" uid="4201" uid_parent="root" value="0" outputs="value:4201.v"/>
          <Control _name="pick" type="bool" uid="4202" uid_parent="root" value="false" outputs="value:4202.v"/>
          <Constant type="double" uid="4203" uid_parent="root" value="2" outputs="value:4203.v"/>
          <Structure _name="Case Structure" selectin="4202.v" uid="4210" uid_parent="root">
            <Tunnel _id="In1" uid="4211" uid_parent="4210" inputs="value:4201.v"/>
            <CaseFrame selector="True" uid="4220" uid_parent="4210" selectout="">
              <Tunnel _id="In1" uid="4221" uid_parent="4220" outputs="value:4221.v"/>
              <Node _name="Negate" uid="4222" uid_parent="4220" inputs="x:4221.v" outputs="-x:4222.n"/>
              <Tunnel _id="Out1" uid="4223" uid_parent="4220" inputs="value:4222.n"/>
            </CaseFrame>
            <CaseFrame selector="False" uid="4230" uid_parent="4210" selectout="">
              <Tunnel _id="In1" uid="4231" uid_parent="4230" outputs="value:4231.v"/>
              <Tunnel _id="Out1" uid="4233" uid_parent="4230" inputs="value:4231.v"/>
            </CaseFrame>
            <Tunnel _id="Out1" uid="4212" uid_parent="4210" outputs="value:4212.v"/>
          </Structure>
          <Node _name="Multiply" uid="4240" uid_parent="root" inputs="x:4212.v,y:4203.v" outputs="x*y:4240.p"/>
          <Indicator _name="out" type="double" uid="4241" uid_parent="root" value="0" inputs="value:4240.p"/>
        </VI>
        """;

    internal sealed record Result(int Exit, string Error, XElement Before, XElement? After, bool Written);

    /// <summary>Composes the probe, exports it, edits the export and patches the file.</summary>
    internal static async Task<Result?> PatchAsync(Action<XElement> edit, string? example = null,
                                                   Func<AixmlComposer.Setup, string, Task>? written = null,
                                                   string probe = Probe)
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return null;
        using var tree = new TempTree("lvmcp-patch-");
        string P(string n) => tree.PathOf(n);
        async Task<(int Exit, string Error)> Run(string script, params string[] args)
        {
            var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, script), args, 300, default);
            return (run.ExitCode, run.StdErr);
        }
        var vi = P("Probe.vi");
        if (example is not null) CopyWithNeighbours(example, tree.Root, ref vi);
        else
        {
            await File.WriteAllTextAsync(P("p.xml"), probe);
            Assert.Equal(0, (await Run("aixml2vi.py", P("p.xml"), vi)).Exit);
        }
        Assert.Equal(0, (await Run("vi2aixml.py", vi, P("was.xml"))).Exit);
        var doc = XDocument.Load(P("was.xml"), LoadOptions.PreserveWhitespace);
        var before = new XElement(doc.Root!);
        edit(doc.Root!);
        await File.WriteAllTextAsync(P("want.xml"), doc.Root!.ToString(SaveOptions.DisableFormatting)
            + string.Concat(doc.Root!.NodesAfterSelf().Select(n => n.ToString())));
        var (exit, error) = await Run("patch_edit.py", vi, P("was.xml"), P("want.xml"), P("Out.vi"));
        XElement? after = null;
        if (exit == 0)
        {
            Assert.Equal(0, (await Run("vi2aixml.py", P("Out.vi"), P("is.xml"))).Exit);
            after = XDocument.Load(P("is.xml")).Root;
            if (written is not null) await written(setup, P("Out.vi"));
        }
        return new Result(exit, error, before, after, File.Exists(P("Out.vi")));
    }

    /// <summary>The example's folder copied: its class or subVIs are found beside it.</summary>
    private static void CopyWithNeighbours(string example, string to, ref string vi)
    {
        var from = Path.GetDirectoryName(example)!;
        var dir = Path.Combine(to, "example");
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(dir, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(f, target);
            File.SetAttributes(target, FileAttributes.Normal);
        }
        vi = Path.Combine(dir, Path.GetFileName(example));
    }

    private static XElement Uid(XElement vi, string uid) => vi.Descendants().Single(e => e.Attribute("uid")?.Value == uid);
    private static void Add(XElement parent, string xml) => parent.Add(XElement.Parse(xml));

    /// <summary>Every element of the original is there again, under its own uid, with every attribute it had.</summary>
    private static void AssertUntouched(XElement before, XElement after, params string[] changed)
    {
        var now = after.Descendants().Where(e => e.Attribute("uid") is not null).ToDictionary(e => e.Attribute("uid")!.Value);
        foreach (var e in before.Descendants().Where(e => e.Attribute("uid") is not null))
        {
            var uid = e.Attribute("uid")!.Value;
            if (changed.Contains(uid)) continue;
            Assert.True(now.TryGetValue(uid, out var same), $"{e.Name} {uid} is gone");
            Assert.Equal(e.Attributes().Select(a => a.ToString()).Order(), same!.Attributes().Select(a => a.ToString()).Order());
        }
    }

    [Fact]
    public async Task A_node_and_an_indicator_join_and_everything_else_stays()
    {
        var r = await PatchAsync(vi =>
        {
            var net = Uid(vi, "4240").Attribute("outputs")!.Value.Split(':')[1];
            Add(vi, $"<Node _name=\"Square Root\" uid=\"90001\" uid_parent=\"root\" inputs=\"x:{net}\" outputs=\"sqrt(x):90001.r\"/>");
            Add(vi, "<Indicator _name=\"root\" type=\"double\" uid=\"90002\" uid_parent=\"root\" value=\"0\" inputs=\"value:90001.r\"/>");
        });
        if (r is null) return;
        Assert.True(r.Exit == 0, r.Error);
        AssertUntouched(r.Before, r.After!);
        var node = r.After!.Descendants("Node").Single(e => e.Attribute("_name")!.Value == "Square Root");
        var made = r.After!.Elements("Indicator").Single(e => e.Attribute("_name")!.Value == "root");
        Assert.Contains(Uid(r.After!, "4240").Attribute("outputs")!.Value.Split(':')[1], node.Attribute("inputs")!.Value);
        Assert.Contains(made.Attribute("inputs")!.Value.Split(':')[1], node.Attribute("outputs")!.Value);
    }

    [Fact]
    public async Task New_terminals_take_the_slot_and_the_kind_the_edit_names()
    {
        (string Name, string Slot, string? Kind)[] made = [("a", "0", "required"), ("b", "1", "optional"), ("c", "2", "recommended"), ("d", "3", null)];
        var r = await PatchAsync(vi =>
        {
            foreach (var (name, slot, kind) in made)
                Add(vi, $"<Control _name=\"{name}\" type=\"double\" uid=\"9000{slot}\" uid_parent=\"root\" value=\"0\" conIdx=\"{slot}\""
                        + (kind is null ? "" : $" connection=\"{kind}\"") + $" outputs=\"value:9000{slot}.v\"/>");
        });
        if (r is null) return;
        Assert.True(r.Exit == 0, r.Error);
        AssertUntouched(r.Before, r.After!);
        foreach (var (name, slot, kind) in made)
        {
            var c = r.After!.Elements("Control").Single(e => e.Attribute("_name")!.Value == name);
            Assert.Equal((slot, kind ?? "required"), (c.Attribute("conIdx")!.Value, c.Attribute("connection")!.Value));
        }
    }

    [Fact]
    public async Task A_changed_constant_keeps_its_wire()
    {
        // its old wire stayed behind without a source at first, and LabVIEW ended while loading the file (2026-12-26)
        string? uid = null;
        var r = await PatchAsync(vi =>
        {
            var c = vi.Elements("Constant").Single();
            (uid, c.Attribute("value")!.Value) = (c.Attribute("uid")!.Value, "3");
        });
        if (r is null) return;
        Assert.True(r.Exit == 0, r.Error);
        var c = r.After!.Elements("Constant").Single();
        Assert.Equal("3", c.Attribute("value")!.Value);
        Assert.Contains(c.Attribute("outputs")!.Value.Split(':')[1], Uid(r.After!, "4240").Attribute("inputs")!.Value);
        AssertUntouched(r.Before, r.After!, uid!, "4240");
    }

    [Fact]
    public async Task A_new_tunnel_leaves_every_frame()
    {
        var r = await PatchAsync(vi =>
        {
            var frames = vi.Descendants("CaseFrame").ToList();
            for (var i = 0; i < 2; i++)
            {
                var f = frames[i].Attribute("uid")!.Value;
                Add(frames[i], $"<Constant type=\"int32\" uid=\"9001{i}\" uid_parent=\"{f}\" value=\"{i + 7}\" outputs=\"value:9001{i}.v\"/>");
                Add(frames[i], $"<Tunnel _id=\"Out2\" uid=\"9002{i}\" uid_parent=\"{f}\" inputs=\"value:9001{i}.v\"/>");
            }
            Add(Uid(vi, "4210"), "<Tunnel _id=\"Out2\" uid=\"90030\" uid_parent=\"4210\" outputs=\"value:90030.v\"/>");
            Add(vi, "<Indicator _name=\"which\" type=\"int32\" uid=\"90031\" uid_parent=\"root\" value=\"0\" inputs=\"value:90030.v\"/>");
        });
        if (r is null) return;
        Assert.True(r.Exit == 0, r.Error);
        AssertUntouched(r.Before, r.After!);
        Assert.Equal(["7", "8"], r.After!.Descendants("CaseFrame").Select(f => f.Elements("Constant").Single().Attribute("value")!.Value));
        var outer = Uid(r.After!, "4210").Elements("Tunnel").Count(t => t.Attribute("_id")!.Value.StartsWith("Out", StringComparison.Ordinal));
        Assert.Equal(2, outer);
    }

    [Fact]
    public async Task What_it_cannot_carry_is_refused_by_name_and_nothing_is_written()
    {
        var r = await PatchAsync(vi => vi.Elements("Indicator").Single().SetAttributeValue("type", "int32"));
        if (r is null) return;
        Assert.Equal(2, r.Exit);
        Assert.Contains("CANNOT PATCH (elementChanged)", r.Error);
        Assert.False(r.Written);
    }

    [Fact]
    public async Task An_example_the_composer_refuses_is_edited_all_the_same()
    {
        // a Timed Loop with wired timing: refused as a whole by the composer
        if (ShippingExamples.Find(@"Structures\Timed Loop\Timed Loop Offset.vi") is not { } example) return;
        var r = await PatchAsync(vi =>
        {
            Add(vi, "<Constant type=\"double\" uid=\"990001\" uid_parent=\"root\" value=\"7.5\" outputs=\"value:990001.v\"/>");
            Add(vi, "<Indicator _name=\"added\" type=\"double\" uid=\"990002\" uid_parent=\"root\" value=\"0\" inputs=\"value:990001.v\"/>");
        }, example);
        if (r is null) return;
        Assert.True(r.Exit == 0, r.Error);
        AssertUntouched(r.Before, r.After!);
        Assert.Contains(r.After!.Elements("Indicator"), e => e.Attribute("_name")!.Value == "added");
    }

    /// <summary>BDEx holds one entry per link record: a call exchanged is one off and one on. One short was "error of type 200"
    /// on load (2026-12-27); a plain append or a plain delete counted right.</summary>
    [Fact]
    public async Task A_class_call_exchanged_leaves_one_link_count_per_record()
    {
        if (ShippingExamples.Find(@"Object-Oriented Programming\Data Encapsulation\Data Encapsulation.vi") is not { } example) return;
        (int Count, int Records)? counted = null;
        var r = await PatchAsync(vi =>
        {
            var call = vi.Descendants("Call").First(c => c.Attribute("target")!.Value.Contains("Write data member A"));
            var old = call.Attribute("uid")!.Value;
            call.SetAttributeValue("uid", "990001");
            foreach (var a in vi.Descendants().Attributes().Where(a => a.Name == "inputs" || a.Name == "outputs"))
                a.Value = System.Text.RegularExpressions.Regex.Replace(a.Value, $@"(?<=[:,]){old}\.", "990001.");
        }, example, async (setup, vi) =>
        {
            var dir = Path.Combine(Path.GetDirectoryName(vi)!, "back");
            Directory.CreateDirectory(dir);
            var main = Path.Combine(dir, "Out.xml");
            var run = await PyLabview.RunAsync(setup.Bundle, setup.Bundle.ReadRsrcPy, ["-x", "-i", vi, "-m", main], 120, default);
            Assert.True(run.ExitCode == 0, run.StdErr);
            var root = XDocument.Load(main).Root!;
            var data = await File.ReadAllBytesAsync(Path.Combine(dir, root.Element("BDEx")!.Element("Section")!.Attribute("File")!.Value));
            counted = ((data[0] << 24) | (data[1] << 16) | (data[2] << 8) | data[3],
                       root.Element("LIbd")!.Element("Section")!.Elements().First().Elements().Count());
        });
        if (r is null) return;
        Assert.True(r.Exit == 0, r.Error);
        Assert.True(counted!.Value.Count > 0);
        Assert.Equal(counted.Value.Records, counted.Value.Count);
    }

    /// <summary>The server writes `X.lvlib:Y.vi` as `X.lvlib\3AY.vi` before it compares: the same callee, not an exchanged call.</summary>
    [Fact]
    public async Task A_target_with_its_colon_escaped_is_the_same_call()
    {
        if (ShippingExamples.Find(@"Object-Oriented Programming\Data Encapsulation\Data Encapsulation.vi") is not { } example) return;
        var r = await PatchAsync(vi =>
        {
            foreach (var c in vi.Descendants("Call")) c.SetAttributeValue("target", c.Attribute("target")!.Value.Replace(":", @"\3A"));
            Add(vi, "<Constant type=\"double\" uid=\"990001\" uid_parent=\"root\" value=\"7.5\" outputs=\"value:990001.v\"/>");
            Add(vi, "<Indicator _name=\"added\" type=\"double\" uid=\"990002\" uid_parent=\"root\" value=\"0\" inputs=\"value:990001.v\"/>");
        }, example);
        if (r is null) return;
        Assert.True(r.Exit == 0, r.Error);
        AssertUntouched(r.Before, r.After!);
    }

    /// <summary>A primitive the composer has by name and the reader only by number is found again in the written file.</summary>
    [Fact]
    public async Task A_primitive_the_reader_has_no_name_for_passes_the_reading_back()
    {
        if (ShippingExamples.Find(@"Collections\Map Collection - Word Counting.vi") is not { } example) return;
        var r = await PatchAsync(vi =>
        {
            var map = vi.Descendants("Indicator").First(i => i.Attribute("type")!.Value.StartsWith("map{")).Attribute("inputs")!.Value.Split(':', 2)[1];
            Add(vi, $"<Node _name=\"Collection Size\" uid=\"990001\" uid_parent=\"root\" inputs=\"collection:{map}\" outputs=\"size:990001.s\"/>");
            Add(vi, "<Indicator _name=\"added\" type=\"int32\" uid=\"990002\" uid_parent=\"root\" value=\"0\" inputs=\"value:990001.s\"/>");
        }, example);
        if (r is null) return;
        Assert.True(r.Exit == 0, r.Error);
    }

    /// <summary>An export names the typedef of an array's ELEMENT on the array (2026-12-25). The reading back of the written file
    /// has to name it as well: without the heaps it did not, and right files were refused as `notVerified`.</summary>
    [Fact]
    public async Task An_array_whose_element_is_a_typedef_passes_the_reading_back()
    {
        if (ShippingExamples.Find(@"Channels\Replacing The Function At The Heart Of An Algorithm At Run Time\Replacing The Heart - Lesson 6.vi")
            is not { } example) return;
        var r = await PatchAsync(vi =>
        {
            Add(vi, "<Constant type=\"double\" uid=\"990001\" uid_parent=\"root\" value=\"7.5\" outputs=\"value:990001.v\"/>");
            Add(vi, "<Indicator _name=\"added\" type=\"double\" uid=\"990002\" uid_parent=\"root\" value=\"0\" inputs=\"value:990001.v\"/>");
        }, example);
        if (r is null) return;
        Assert.Contains(r.Before.Descendants("Indicator"),
            e => e.Attribute("type")!.Value.StartsWith("array{") && e.Attribute("ctl")?.Value.EndsWith("Person Information.ctl") == true);
        Assert.True(r.Exit == 0, r.Error);
    }

    /// <summary>Every comment made in LabVIEW owns an `attachment` object. Exchanging the comment left it without an owner, and
    /// LabVIEW ended on loading the VI ("Fatal insanities", 2026-12-27, three VIs of a practice test). The composer's own
    /// comments have none, which is why no probe showed it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_comment_made_in_LabVIEW_is_changed_or_removed_with_its_arrow(bool change)
    {
        if (ShippingExamples.Find(@"Strings\Unflatten From JSON.vi") is not { } example) return;
        XElement? heap = null;
        var r = await PatchAsync(vi =>
        {
            foreach (var c in vi.Descendants("FreeLabel").ToList())
                if (change) c.SetAttributeValue("comment", "Changed: " + c.Attribute("comment")!.Value); else c.Remove();
        }, example, async (setup, vi) =>
        {
            var dir = Path.Combine(Path.GetDirectoryName(vi)!, "back");
            Directory.CreateDirectory(dir);
            var run = await PyLabview.RunAsync(setup.Bundle, setup.Bundle.ReadRsrcPy, ["-x", "-i", vi, "-m", Path.Combine(dir, "Out.xml")], 120, default);
            Assert.True(run.ExitCode == 0, run.StdErr);
            heap = XDocument.Load(Directory.GetFiles(dir, "*BDHb*.xml").Single()).Root;
        });
        if (r is null) return;
        Assert.True(r.Exit == 0, r.Error);
        var arrows = heap!.Descendants().Where(e => e.Attribute("class")?.Value == "attachment").Select(e => e.Attribute("uid")!.Value).Order();
        var owned = heap.Descendants("attachment").Select(e => e.Attribute("uid")!.Value).Order();
        Assert.Equal(owned, arrows);
        // and every arrow stands before the first other object of its z order: a comment read before its arrow ended LabVIEW too
        var kind = heap.Descendants().Where(e => e.Attribute("class") is not null && e.Attribute("uid") is not null)
            .GroupBy(e => e.Attribute("uid")!.Value).ToDictionary(g => g.Key, g => g.First().Attribute("class")!.Value);
        foreach (var z in heap.Descendants("zPlaneList"))
        {
            var isArrow = z.Elements().Select(e => kind.GetValueOrDefault(e.Attribute("uid")?.Value ?? "") == "attachment").ToList();
            Assert.DoesNotContain(true, isArrow.SkipWhile(a => a));
        }
        Assert.Equal(change ? 3 : 0, r.After!.Descendants("FreeLabel").Count(c => c.Attribute("comment")!.Value.StartsWith("Changed")));
    }

    /// <summary>A changed array constant keeps its object, and one that is exchanged takes its anchor (nRC, oRC) along: left at the
    /// composed place, LabVIEW drew a grid of elements over a third of the diagram while every value was right (2026-12-27).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_changed_array_constant_stays_where_it_is_drawn(bool exchanged)
    {
        if (ShippingExamples.Find(@"Strings\Unflatten From JSON.vi") is not { } example) return;
        XElement? heap = null;
        var r = await PatchAsync(vi =>
        {
            var c = vi.Descendants("Constant").Single(e => e.Attribute("value")!.Value == "[Data,1,3]");
            c.SetAttributeValue("value", "[Data,1,1]");
            if (exchanged) c.SetAttributeValue("_name", "Cell path");
        }, example, async (setup, vi) =>
        {
            var dir = Path.Combine(Path.GetDirectoryName(vi)!, "back");
            Directory.CreateDirectory(dir);
            var run = await PyLabview.RunAsync(setup.Bundle, setup.Bundle.ReadRsrcPy, ["-x", "-i", vi, "-m", Path.Combine(dir, "Out.xml")], 120, default);
            Assert.True(run.ExitCode == 0, run.StdErr);
            heap = XDocument.Load(Directory.GetFiles(dir, "*BDHb*.xml").Single()).Root;
        });
        if (r is null) return;
        Assert.True(r.Exit == 0, r.Error);
        var dco = heap!.Descendants("dco").Single(d => d.Element("ConstValue")?.Value.Trim() == "00000003000000044461746100000001310000000131");
        Assert.Equal(!exchanged, dco.Attribute("uid")!.Value == "1511");
        static int[] Numbers(XElement e) => [.. e.Value.Trim().Trim('(', ')').Split(',').Select(n => int.Parse(n))];
        var array = dco.Element("ddo")!;
        var box = Numbers(array.Element("bounds")!);
        foreach (var name in new[] { "nRC", "oRC" })
        {
            var at = Numbers(array.Element(name)!);      // (h, v), negated
            Assert.InRange(-at[0], box[1], box[3]);
            Assert.InRange(-at[1], box[0], box[2]);
        }
    }

    /// <summary>Refused with objectNotFound until 2026-12-27: the composer puts a Boolean case's False frame first.</summary>
    [Fact]
    public async Task A_comment_of_a_case_frame_changes_together_with_a_new_tunnel()
    {
        if (ShippingExamples.Find(@"Mathematics\Probability and Statistics\subVIs\Stem-and-Leaf Plot.vi") is not { } example) return;
        var r = await PatchAsync(vi =>
        {
            vi.Descendants("FreeLabel").Single(e => e.Attribute("comment")!.Value == "Array is empty so do nothing")
                .SetAttributeValue("comment", "Array is empty so return 0");
            var structure = vi.Descendants("Structure").Single(e => e.Attribute("uid")!.Value == "91");
            var frames = structure.Elements("CaseFrame").ToList();
            var minimum = vi.Descendants("Node").Single(e => e.Attribute("uid")!.Value == "697");
            frames[0].Add(new XElement("Constant", new XAttribute("_name", "none"), new XAttribute("type", "double"), new XAttribute("uid", "90001"),
                new XAttribute("uid_parent", "98"), new XAttribute("value", "0"), new XAttribute("outputs", "value:90001.value")));
            frames[0].Add(Tunnel("90002", "98", "inputs", "value:90001.value"));
            frames[1].Add(Tunnel("90003", "124", "inputs", "value:697.min value"));
            structure.Add(Tunnel("90004", "91", "outputs", "value:90004.value"));
            vi.Add(new XElement("Indicator", new XAttribute("_name", "Smallest"), new XAttribute("type", "double"), new XAttribute("uid", "90005"),
                new XAttribute("uid_parent", "root"), new XAttribute("value", "0"), new XAttribute("inputs", "value:90004.value")));
        }, example);
        if (r is null) return;
        Assert.True(r.Exit == 0, r.Error);
        Assert.Contains(r.After!.Descendants("FreeLabel"), c => c.Attribute("comment")!.Value == "Array is empty so return 0");

        static XElement Tunnel(string uid, string parent, string side, string net) => new("Tunnel", new XAttribute("_id", "Out2"),
            new XAttribute("uid", uid), new XAttribute("uid_parent", parent), new XAttribute(side, net));
    }

    private const string PanelProbe = """
        <VI _name="Probe.vi" description="Probe.">
          <Control _name="x" type="double" uid="4201" uid_parent="root" value="0" outputs="value:4201.v"/>
          <Indicator _name="spare" type="double" uid="4202" uid_parent="root" value="0" inputs="value:4201.v"/>
          <Indicator _name="kept" type="double" uid="4203" uid_parent="root" value="0" inputs="value:4201.v"/>
          <Indicator _name="later" type="double" uid="4204" uid_parent="root" value="0" inputs="value:4201.v"/>
          <Node _name="Local Variable" element="later" uid="4210" uid_parent="root" outputs="later:4210.o"/>
          <Node _name="Increment" uid="4211" uid_parent="root" inputs="x:4210.o" outputs="x+1:4211.o"/>
          <Indicator _name="next" type="double" uid="4212" uid_parent="root" value="0" inputs="value:4211.o"/>
        </VI>
        """;

    private static XElement Named(XElement vi, string name) => vi.Elements().Single(e => e.Attribute("_name")?.Value == name);

    /// <summary>
    /// A control leaves the panel (2026-12-28). A local variable names its control by the PLACE in the panel's ddoList, so
    /// the local of a later control moves up with it; left alone it would name another control in silence.
    /// </summary>
    [Fact]
    public async Task A_control_leaves_the_panel_and_the_local_of_a_later_one_still_names_it()
    {
        var r = await PatchAsync(vi => Named(vi, "spare").Remove(), probe: PanelProbe);
        if (r is null) return;
        Assert.True(r.Exit == 0, r.Error);
        Assert.Equal(["x", "kept", "later", "next"],
                     r.After!.Elements().Where(e => e.Name.LocalName is "Control" or "Indicator").Select(e => e.Attribute("_name")!.Value).Order(
                         Comparer<string>.Create((a, b) => Array.IndexOf(["x", "kept", "later", "next"], a) - Array.IndexOf(["x", "kept", "later", "next"], b))));
        AssertUntouched(r.Before, r.After!, Named(r.Before, "spare").Attribute("uid")!.Value, Named(r.Before, "x").Attribute("uid")!.Value);
    }

    [Fact]
    public async Task A_control_a_local_variable_still_names_stays_on_the_panel()
    {
        var r = await PatchAsync(vi => Named(vi, "later").Remove(), probe: PanelProbe);
        if (r is null) return;
        Assert.Equal(2, r.Exit);
        Assert.Contains("panelRemoved", r.Error);
        Assert.Contains("local variable", r.Error);
        Assert.False(r.Written);
    }

    /// <summary>
    /// The two rules behind the look of a new object (2026-12-28): a fontid counts the rows of its own file's font table, so
    /// it is looked up in this one's; and a control takes a free place the window shows before one below everything.
    /// </summary>
    [Fact]
    public async Task A_font_is_looked_up_here_and_a_control_takes_a_free_place_in_view()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("lvmcp-patch-rules-");
        var script = tree.Write("rules.py", """
            import sys
            import xml.etree.ElementTree as ET
            sys.path.insert(0, sys.argv[1])
            import heap_edit, patch_edit

            def table(*rows):
                return ET.fromstring("<R><FTAB><Section Prop3='1'><Font Prop4='0'><Name>lead</Name></Font>%s</Section></FTAB></R>"
                                     % "".join("<Font Prop4='%s'><Name>%s</Name></Font>" % r for r in rows))
            here = table(("32768", "bold"), ("0", "plain"))
            print(heap_edit.font_map(here, table(("0", "plain"), ("7", "new"), ("9", "unused")), {"0", "1"}), len(here.findall("FTAB/Section/Font")))
            spot = patch_edit.Patch.panel_spot
            print(spot([([10, 10, 50, 200], False)], (0, 0, 300, 400), 40, 80))
            print(spot([([0, 0, 290, 390], False)], (0, 0, 300, 400), 40, 80))
            print(spot([([0, 0, 290, 390], True)], (0, 0, 300, 400), 40, 80)[2])
            """);
        var run = await PyLabview.RunAsync(setup.Bundle, script, [setup.ComposerDirectory], 60, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        var lines = run.StdOut.Replace("\r", "").Trim().Split('\n');
        Assert.Equal("{'0': '1', '1': '2'} 4", lines[0]);
        Assert.EndsWith("True)", lines[1]);         // under the one that is there, in view
        Assert.Equal("(330, 8, False)", lines[2]);  // a panel that is full: under everything, and said so
        Assert.Equal("True", lines[3]);             // a decoration holds it
    }
}
