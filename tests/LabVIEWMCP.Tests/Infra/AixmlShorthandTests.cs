using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// AixmlShorthand writes back what an author left out of AIXML: <c>uid_parent</c> from the
/// nesting and self-named <c>outputs</c> from the references. The fixtures are AIXML files agents
/// wrote by hand in ATM run 12 and Sprinkler run 2 (2026-12-19/17), not plausible inventions: each
/// is SHORTENED the way an author may now write it, expanded, and must come back as the original.
/// </summary>
public sealed class AixmlShorthandTests
{
    private static readonly string FixtureDir = Path.Combine(
        RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "aixml", "shorthand");

    public static TheoryData<string> Fixtures()
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.GetFiles(FixtureDir, "*.xml").OrderBy(f => f))
            data.Add(Path.GetFileName(file));
        return data;
    }

    // ---- the round trip on real files ----

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void A_shortened_real_file_expands_back_to_the_original(string name)
    {
        var original = File.ReadAllText(Path.Combine(FixtureDir, name));
        var (shortened, dropped) = Shorten(original);
        Assert.True(dropped > 10, $"{name}: the fixture should have something to leave out ({dropped})");
        Assert.True(shortened.Length < original.Length * 0.9, $"{name}: {shortened.Length} of {original.Length}");

        var expanded = AixmlShorthand.Expand(shortened);

        Assert.Empty(expanded.NotDerived);
        Assert.Equal(Canonical(original), Canonical(expanded.Xml));
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void A_full_real_file_is_returned_as_the_same_string(string name)
    {
        var original = File.ReadAllText(Path.Combine(FixtureDir, name));
        var expanded = AixmlShorthand.Expand(original);
        Assert.False(expanded.Changed);
        Assert.Same(original, expanded.Xml);
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void The_check_finds_nothing_new_in_a_shortened_real_file(string name)
    {
        var original = File.ReadAllText(Path.Combine(FixtureDir, name));
        var before = AixmlCheck.Check(original).Select(f => f.Code).OrderBy(c => c).ToList();
        var after = AixmlCheck.Check(Shorten(original).Xml).Select(f => f.Code).OrderBy(c => c).ToList();
        Assert.Equal(before, after);
    }

    // ---- the rules ----

    [Fact]
    public void Uid_parent_comes_from_the_nesting_and_root_from_the_VI()
    {
        var xml = """
            <VI _name="X.vi" description="d">
              <Control _name="n" type="double" uid="a" outputs="value:a.value" value="0"/>
              <Structure _name="For Loop" uid="loop" count="a.value">
                <Node _name="Increment" uid="inc" inputs="x:a.value" outputs="x+1:inc.x+1"/>
              </Structure>
            </VI>
            """;
        var root = XElement.Parse(AixmlShorthand.Expand(xml).Xml);
        Assert.Equal("root", Of(root, "a").Attribute("uid_parent")!.Value);
        Assert.Equal("root", Of(root, "loop").Attribute("uid_parent")!.Value);
        Assert.Equal("loop", Of(root, "inc").Attribute("uid_parent")!.Value);
    }

    [Fact]
    public void Outputs_come_from_what_other_elements_read_in_order_of_first_reading()
    {
        var xml = """
            <VI _name="X.vi" description="d">
              <Control _name="s" type="string" uid="s" uid_parent="root" value=""/>
              <Node _name="Match Pattern" uid="m" uid_parent="root" inputs="string:s.value"/>
              <Indicator _name="after" type="string" uid="o1" uid_parent="root" inputs="value:m.after substring"/>
              <Indicator _name="match" type="string" uid="o2" uid_parent="root" inputs="value:m.match substring"/>
              <Indicator _name="again" type="string" uid="o3" uid_parent="root" inputs="value:m.after substring"/>
            </VI>
            """;
        var result = AixmlShorthand.Expand(xml);
        var root = XElement.Parse(result.Xml);
        Assert.Equal("value:s.value", Of(root, "s").Attribute("outputs")!.Value);
        Assert.Equal("after substring:m.after substring,match substring:m.match substring",
                     Of(root, "m").Attribute("outputs")!.Value);
        Assert.Equal(2, result.OutputsAdded);
        Assert.Equal(0, result.ParentsAdded);
    }

    /// <summary>An agent's first draft wrote `<FixedConst _name="PI" uid="4204"/>` as it wrote its Constants, and was
    /// refused with "net '4204.value' has no source" (2026-12-25).</summary>
    [Fact]
    public void A_built_in_constant_gets_its_output_like_any_other()
    {
        var expanded = AixmlShorthand.Expand("""
            <VI _name="Probe.vi" description="Pi doubled.">
              <FixedConst _name="PI" uid="4204"/>
              <Node _name="Add" inputs="x:4204.value,y:4204.value" uid="4206"/>
              <Indicator _name="tau" type="double" value="0" uid="4207" inputs="value:4206.x+y"/>
            </VI>
            """);
        Assert.Empty(expanded.NotDerived);
        Assert.Equal("value:4204.value", (string?)XElement.Parse(expanded.Xml).Element("FixedConst")!.Attribute("outputs"));
    }

    [Fact]
    public void Written_outputs_win_and_a_declared_net_is_never_derived_twice()
    {
        var xml = """
            <VI _name="X.vi" description="d">
              <Control _name="a" type="double" uid="a" uid_parent="root" value="0" outputs="value:a.value"/>
              <Node _name="Increment" uid="inc" uid_parent="root" inputs="x:a.value" outputs="x+1:inc.x+1"/>
              <Node _name="Decrement" uid="dec" uid_parent="root" inputs="x:inc.other"/>
              <Constant _name="k" type="double" uid="k" uid_parent="root" value="1" outputs="value:dec.x-1"/>
              <Indicator _name="o" type="double" uid="o" uid_parent="root" inputs="value:dec.x-1"/>
            </VI>
            """;
        var root = XElement.Parse(AixmlShorthand.Expand(xml).Xml);
        Assert.Equal("x+1:inc.x+1", Of(root, "inc").Attribute("outputs")!.Value);   // not grown
        Assert.Null(Of(root, "dec").Attribute("outputs"));   // dec.x-1 is the constant's net
    }

    [Fact]
    public void A_control_or_constant_nobody_reads_gets_the_empty_value_output()
    {
        var xml = """
            <VI _name="X.vi" description="d">
              <Control _name="unused" type="double" uid="c" uid_parent="root" value="0"/>
              <Constant _name="k" type="double" uid="k" uid_parent="root" value="1"/>
            </VI>
            """;
        var root = XElement.Parse(AixmlShorthand.Expand(xml).Xml);
        Assert.Equal("value:", Of(root, "c").Attribute("outputs")!.Value);
        Assert.Equal("value:", Of(root, "k").Attribute("outputs")!.Value);
    }

    [Fact]
    public void A_repeating_terminal_is_not_guessed_and_the_check_says_so()
    {
        var xml = """
            <VI _name="X.vi" description="d">
              <Control _name="c" type="cluster{double.a,double.b}" uid="c" uid_parent="root" value="[0,0]" outputs="value:c.value"/>
              <Node _name="Unbundle" uid="u" uid_parent="root" inputs="cluster:c.value"/>
              <Indicator _name="o" type="double" uid="o" uid_parent="root" inputs="value:u.element"/>
            </VI>
            """;
        var result = AixmlShorthand.Expand(xml);
        Assert.Null(Of(XElement.Parse(result.Xml), "u").Attribute("outputs"));
        Assert.Single(result.NotDerived);
        Assert.Contains(AixmlCheck.Check(xml),
            f => f.Code == AixmlCheck.OutputsNotDerivable && f.Severity == AixmlCheck.Severity.Error);
    }

    [Fact]
    public void An_element_that_does_not_repeat_is_derived()
    {
        // ATM run 12, deq.xml: refusing every `element` broke a Dequeue Element (2026-12-20)
        var xml = """
            <VI _name="X.vi" description="d">
              <Control _name="q" type="ref{Queue}{string}" uid="q" uid_parent="root" value="" outputs="value:q.value"/>
              <Node _name="Dequeue Element" uid="dq" uid_parent="root" inputs="queue:q.value"/>
              <Indicator _name="e" type="string" uid="e" uid_parent="root" inputs="value:dq.element"/>
              <Indicator _name="t" type="bool" uid="t" uid_parent="root" inputs="value:dq.timed out?"/>
            </VI>
            """;
        var result = AixmlShorthand.Expand(xml);
        Assert.Empty(result.NotDerived);
        Assert.Equal("element:dq.element,timed out?:dq.timed out?",
                     Of(XElement.Parse(result.Xml), "dq").Attribute("outputs")!.Value);
    }

    [Fact]
    public void An_Index_Array_with_one_index_is_derived_and_with_two_is_refused()
    {
        // five real files broke when every Index Array `element` was refused (2026-12-20)
        static string Doc(string indices) => $$"""
            <VI _name="X.vi" description="d">
              <Control _name="a" type="array.2{double}" uid="a" uid_parent="root" value="" outputs="value:a.value"/>
              <Constant _name="i" type="int32" uid="i" uid_parent="root" value="0" outputs="value:i.value"/>
              <Node _name="Index Array" uid="ix" uid_parent="root" inputs="array:a.value,{{indices}}"/>
              <Indicator _name="e" type="double" uid="e" uid_parent="root" inputs="value:ix.element"/>
            </VI>
            """;
        var one = AixmlShorthand.Expand(Doc("index:i.value"));
        Assert.Empty(one.NotDerived);
        Assert.Equal("element:ix.element", Of(XElement.Parse(one.Xml), "ix").Attribute("outputs")!.Value);

        var two = AixmlShorthand.Expand(Doc("index:i.value,index:i.value"));
        Assert.Single(two.NotDerived);
        Assert.Null(Of(XElement.Parse(two.Xml), "ix").Attribute("outputs"));
    }

    [Fact]
    public void A_net_read_by_a_dynreg_trailer_is_derived_and_a_dynout_net_is_not()
    {
        var xml = """
            <VI _name="X.vi" description="d">
              <Node _name="Register For Events" uid="reg" uid_parent="root" inputs="event registration refnum:"/>
              <Node _name="Increment" uid="inc" uid_parent="root" inputs="x:"/>
            </VI>
            <?lvmcp dynreg uid="es" net="reg.event registration refnum"?>
            <?lvmcp dynout uid="es" net="inc.x+1"?>
            """;
        var root = XDocument.Parse(AixmlShorthand.Expand(xml).Xml).Root!;
        Assert.Equal("event registration refnum:reg.event registration refnum",
                     Of(root, "reg").Attribute("outputs")!.Value);
        Assert.Null(Of(root, "inc").Attribute("outputs"));
    }

    [Fact]
    public void A_dynframe_trailer_drives_its_in_net_and_reads_its_out_net()
    {
        var xml = """
            <VI _name="X.vi" description="d">
              <Node _name="Register For Events" uid="reg" uid_parent="root" inputs="event registration refnum:inc.x+1"/>
              <Node _name="Increment" uid="inc" uid_parent="root" inputs="x:"/>
            </VI>
            <?lvmcp dynframe uid="fr" in="inc.x+1" out="reg.event registration refnum"?>
            """;
        var root = XDocument.Parse(AixmlShorthand.Expand(xml).Xml).Root!;
        Assert.Equal("event registration refnum:reg.event registration refnum",
                     Of(root, "reg").Attribute("outputs")!.Value);
        Assert.Null(Of(root, "inc").Attribute("outputs"));
    }

    [Fact]
    public void Case_tunnels_get_outputs_on_the_side_the_data_leaves()
    {
        var xml = """
            <VI _name="X.vi" description="d">
              <Control _name="b" type="bool" uid="b" value="false"/>
              <Control _name="x" type="double" uid="x" value="0"/>
              <Structure _name="Case Structure" uid="cs" selectin="b.value">
                <Tunnel _id="In1" uid="ti" inputs="value:x.value"/>
                <Tunnel _id="Out1" uid="to"/>
                <CaseFrame selector="True" selectout="" uid="t">
                  <Tunnel _id="In1" uid="tin"/>
                  <Node _name="Increment" uid="inc" inputs="x:tin.value"/>
                  <Tunnel _id="Out1" uid="tout" inputs="value:inc.x+1"/>
                </CaseFrame>
                <CaseFrame selector="False" selectout="" uid="f">
                  <Tunnel _id="In1" uid="fin"/>
                  <Tunnel _id="Out1" uid="fout" inputs="value:fin.value"/>
                </CaseFrame>
              </Structure>
              <Indicator _name="y" type="double" uid="y" inputs="value:to.value"/>
            </VI>
            """;
        var root = XElement.Parse(AixmlShorthand.Expand(xml).Xml);
        Assert.Equal("value:tin.value", Of(root, "tin").Attribute("outputs")!.Value);
        Assert.Equal("value:to.value", Of(root, "to").Attribute("outputs")!.Value);
        Assert.Equal("x+1:inc.x+1", Of(root, "inc").Attribute("outputs")!.Value);
        Assert.Null(Of(root, "ti").Attribute("outputs"));      // the structure side of an In tunnel
        Assert.Null(Of(root, "tout").Attribute("outputs"));    // the frame side of an Out tunnel
        Assert.Equal("t", Of(root, "tin").Attribute("uid_parent")!.Value);
        Assert.Equal("cs", Of(root, "t").Attribute("uid_parent")!.Value);
    }

    [Fact]
    public void Lines_stay_where_the_author_wrote_them()
    {
        var xml = "<VI _name=\"X.vi\" description=\"d\">\n" +
                  "  <Control _name=\"a\" type=\"double\"\n" +
                  "           uid=\"a\" value=\"0\"/>\n" +
                  "  <Indicator _name=\"o\" type=\"double\" uid=\"o\" inputs=\"value:a.value\"/>\n" +
                  "</VI>\n";
        var expanded = AixmlShorthand.Expand(xml).Xml;
        Assert.Equal(xml.Split('\n').Length, expanded.Split('\n').Length);
        Assert.StartsWith("  <Control uid_parent=\"root\" outputs=\"value:a.value\" _name=\"a\"",
                          expanded.Split('\n')[1]);
    }

    [Fact]
    public void Anything_that_is_no_AIXML_comes_back_unchanged()
    {
        foreach (var text in new[] { "", "not xml <", "<Other uid=\"a\"><X uid=\"b\"/></Other>" })
            Assert.Same(text, AixmlShorthand.Expand(text).Xml);
    }

    [Fact]
    public void Symbolic_uids_and_the_composer_route_read_the_expanded_document()
    {
        var dir = Directory.CreateTempSubdirectory("lvai-shorthand").FullName;
        try
        {
            var path = Path.Combine(dir, "short.xml");
            File.WriteAllText(path, """
                <VI _name="X.vi" description="d">
                  <Control _name="a" type="double" uid="a" value="0"/>
                  <Indicator _name="o" type="double" uid="o" inputs="value:a.value"/>
                </VI>
                """);
            var prepared = SymbolicUids.Prepare(path);
            Assert.NotEqual(path, prepared.PathForLabview);
            var root = XElement.Load(prepared.PathForLabview);
            var control = root.Elements("Control").Single();
            Assert.Equal("root", control.Attribute("uid_parent")!.Value);
            var number = control.Attribute("uid")!.Value;
            Assert.Equal($"value:{number}.value", control.Attribute("outputs")!.Value);

            var copy = AixmlShorthand.ExpandedPath(path);
            Assert.NotEqual(path, copy);
            Assert.Equal(AixmlShorthand.Expand(File.ReadAllText(path)).Xml, File.ReadAllText(copy));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // ---- helpers ----

    private static XElement Of(XElement root, string uid) =>
        root.DescendantsAndSelf().Single(e => (string?)e.Attribute("uid") == uid);

    /// <summary>What an author may now leave out: a uid_parent that repeats the nesting, and
    /// outputs whose every pair is Term:uid.Term.</summary>
    private static (string Xml, int Dropped) Shorten(string xml)
    {
        var document = XDocument.Parse(xml, LoadOptions.PreserveWhitespace);
        var root = document.Root!;
        var dropped = 0;
        foreach (var element in root.Descendants().ToList())
        {
            var parent = element.Parent == root ? "root" : (string?)element.Parent!.Attribute("uid");
            if (element.Attribute("uid_parent") is { } up && up.Value == parent) { up.Remove(); dropped++; }
            if (element.Attribute("outputs") is { } outputs && element.Attribute("uid") is { } uid
                && SelfNamed(outputs.Value, uid.Value))
            {
                outputs.Remove();
                dropped++;
            }
        }
        return (document.ToString(SaveOptions.DisableFormatting), dropped);
    }

    private static bool SelfNamed(string outputs, string uid)
    {
        var items = outputs.Split(',', StringSplitOptions.RemoveEmptyEntries);
        return items.Length > 0 && items.All(item =>
        {
            var colon = item.LastIndexOf(':');
            if (colon < 0) return false;
            var term = item[..colon];
            var net = item[(colon + 1)..];
            return net.Length == 0 || net == uid + "." + term;
        });
    }

    /// <summary>Attributes as sets; an output pair counts only when something reads its net, since
    /// a declared output nothing wires (<c>cancelled:</c>, <c>value:</c>) is no wire either way -
    /// that the composer builds the same VI without them is checked against the composer itself
    /// (docs/aixml-shorthand.md).</summary>
    private static string Canonical(string xml)
    {
        var root = XElement.Parse(xml);
        var read = root.DescendantsAndSelf()
            .SelectMany(e => AixmlShorthand.NetsIn((string?)e.Attribute("inputs"))
                .Concat(new[] { "selectin", "cond", "count", "maxin", "timeoutin", "workersin" }
                    .Select(a => (string?)e.Attribute(a) ?? "")))
            .Where(n => n.Length > 0)
            .ToHashSet(StringComparer.Ordinal);
        var lines = new List<string>();
        foreach (var e in root.DescendantsAndSelf())
        {
            var attributes = e.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a =>
            {
                if (a.Name.LocalName != "outputs") return $"{a.Name}={a.Value}";
                var kept = a.Value.Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Where(p => read.Contains(p[(p.LastIndexOf(':') + 1)..])).OrderBy(p => p, StringComparer.Ordinal);
                return "outputs=" + string.Join(",", kept);
            }).Where(s => s != "outputs=").OrderBy(s => s, StringComparer.Ordinal);
            lines.Add(e.Name.LocalName + " " + string.Join(" ", attributes));
        }
        return string.Join("\n", lines);
    }
}
