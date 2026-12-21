using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// <see cref="WiringCheck"/> (issues #280, #281). The fixture pairs are REAL: four skeletons
/// composed and read back by our reader on 2026-12-21 (Fixtures/aixml/wiring, `*.plan.xml` as
/// authored, `*.export.xml` as read). They carry everything that changes on the way - uids, net
/// names, `inputs` order, case output tunnels renumbered, `Error` read as `Error ..`, an adapting
/// Call exported by its instance - and must still match. The flat fixtures are the proposal's own
/// (MatthiasHSE, codex/check-aixml-wiring at 1b6f72a4), ported.
/// </summary>
public sealed class WiringCheckTests
{
    private static readonly string Folder = Path.Combine(
        RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "aixml", "wiring");

    private static string Plan(string name) => File.ReadAllText(Path.Combine(Folder, name + ".plan.xml"));
    private static string Export(string name) => File.ReadAllText(Path.Combine(Folder, name + ".export.xml"));

    [Theory]
    [InlineData("error-case")]
    [InlineData("find-by-key")]
    [InlineData("record-update")]
    [InlineData("accumulate-across-a-loop")]
    [InlineData("chain")]
    public void A_skeleton_matches_the_export_of_the_VI_composed_from_it(string name)
    {
        var outcome = WiringCheck.Compare(Plan(name), Export(name));

        Assert.True(outcome.Matched, string.Join("\n", outcome.Differences.Select(d => d.Message)));
        Assert.True(outcome.WiredInputs > 5);
    }

    /// <summary>The issue's case: two sources exchanged on one node - the VI still runs, the result is wrong.</summary>
    [Fact]
    public void Exchanged_operands_inside_a_case_frame_are_named_by_terminal()
    {
        var swapped = Export("error-case").Replace("inputs=\"f:20176.value,s:4235.x &lt; 0?,t:4238.error out\"",
                                                   "inputs=\"t:20176.value,s:4235.x &lt; 0?,f:4238.error out\"");
        Assert.NotEqual(Export("error-case"), swapped);

        var outcome = WiringCheck.Compare(Plan("error-case"), swapped);

        Assert.False(outcome.Matched);
        Assert.Equal(["f", "t"], outcome.Differences.Where(d => d.Code == "driver").Select(d => d.Terminal).Order());
        Assert.All(outcome.Differences, d => Assert.Equal("4239", d.PlanUid));
        Assert.Contains("Node 'Select'", outcome.Differences[0].Message);
    }

    [Fact]
    public void A_loop_input_wired_from_the_wrong_source_is_found()
    {
        // the second Empty Array? reads the shift register instead of the block tunnel
        var wrong = Export("accumulate-across-a-loop").Replace("inputs=\"array:20725.value\"", "inputs=\"array:20731.value\"");

        var outcome = WiringCheck.Compare(Plan("accumulate-across-a-loop"), wrong);

        Assert.False(outcome.Matched);
        Assert.Contains(outcome.Differences, d => d.Code == "driver" && d.Message.Contains("Empty Array?"));
    }

    /// <summary>
    /// Build Array's two `element` inputs are two slots. In the first version of the check the
    /// later entry overwrote the earlier one, so only the LAST element was compared: a wrong FIRST
    /// element matched the plan, and a repair wrote into the wrong slot.
    /// Fixture: Chain.vi of the test project, composed and read back (C:\temp\WiringCheckTest).
    /// </summary>
    [Fact]
    public void A_wrong_first_element_of_a_Build_Array_is_found()
    {
        // Second twice instead of First and Second: the last entry is right, the first is not
        var wrong = Export("chain").Replace("inputs=\"element:4210.Scaled,element:4211.Scaled\"",
                                            "inputs=\"element:4211.Scaled,element:4211.Scaled\"");
        Assert.NotEqual(Export("chain"), wrong);

        var outcome = WiringCheck.Compare(Plan("chain"), wrong);

        Assert.Equal("element", Assert.Single(outcome.Differences).Terminal);
        var repaired = WiringCheck.Repair(wrong, outcome);
        Assert.Contains("element:4210.Scaled,element:4211.Scaled", repaired.Xml);
        Assert.True(WiringCheck.Compare(Plan("chain"), repaired.Xml!).Matched);
    }

    [Fact]
    public void Each_repeated_element_input_of_a_Build_Array_is_its_own_slot()
    {
        var wrong = Export("chain").Replace("inputs=\"element:4210.Scaled,element:4211.Scaled\"",
                                            "inputs=\"element:4210.Scaled,element:4210.Scaled\"");
        Assert.NotEqual(Export("chain"), wrong);

        var outcome = WiringCheck.Compare(Plan("chain"), wrong);

        var difference = Assert.Single(outcome.Differences);
        Assert.Equal("element#2", difference.Terminal);
        var repaired = WiringCheck.Repair(wrong, outcome);
        Assert.Contains("element:4210.Scaled,element:4211.Scaled", repaired.Xml);
        Assert.True(WiringCheck.Compare(Plan("chain"), repaired.Xml!).Matched);
    }

    [Fact]
    public void Exchanged_elements_of_a_Build_Array_are_found()
    {
        var swapped = Export("chain").Replace("inputs=\"element:4210.Scaled,element:4211.Scaled\"",
                                              "inputs=\"element:4211.Scaled,element:4210.Scaled\"");

        var outcome = WiringCheck.Compare(Plan("chain"), swapped);

        Assert.Equal(["element", "element#2"], outcome.Differences.Select(d => d.Terminal).Order());
    }

    [Fact]
    public void A_missing_node_is_structural()
    {
        var plan = Plan("error-case");
        var without = Export("error-case").Replace(
            "<Node _name=\"Less Than 0?\" uid=\"4235\" uid_parent=\"20036\" inputs=\"x:20180.value\" outputs=\"x &lt; 0?:4235.x &lt; 0?\" />", "")
            .Replace("s:4235.x &lt; 0?", "s:");

        var outcome = WiringCheck.Compare(plan, without);

        Assert.Contains(outcome.Differences, d => d.Code == "missing" && d.Message.Contains("Less Than 0?"));
    }

    // ---- the proposal's flat fixtures

    private const string Source = """
        <VI _name="Example.vi">
          <Control uid="1" _name="First" type="double" conIdx="0" outputs="value:sample"/>
          <Control uid="2" _name="Second" type="double" conIdx="1" outputs="value:other"/>
          <Control uid="3" _name="error in" type="cluster{bool.status,int32.code,string.source}" conIdx="2" outputs="value:initial"/>
          <Call uid="4" target="Read.vi" inputs="in\3A\2Cput:sample,error in:initial" outputs="value:reading,alternate:alternate,error out:first"/>
          <Call uid="5" target="Adjust.vi" inputs="input:reading,offset:other,error in:first" outputs="result:result,error out:final,spare:unused"/>
          <Indicator uid="6" _name="Raw" type="double" conIdx="3" inputs="value:reading"/>
          <Indicator uid="7" _name="Adjusted" type="double" conIdx="4" inputs="value:result"/>
          <Indicator uid="8" _name="error out" type="cluster{bool.status,int32.code,string.source}" conIdx="5" inputs="value:final"/>
        </VI>
        """;

    private const string Repeated = """
        <VI _name="Repeat.vi">
          <Control uid="1" _name="Input" type="double" outputs="value:sample"/>
          <Call uid="2" target="Read.vi" inputs="value:sample" outputs="result:first"/>
          <Call uid="3" target="Read.vi" inputs="value:sample" outputs="result:second"/>
          <Indicator uid="4" _name="First" type="double" inputs="value:first"/>
          <Indicator uid="5" _name="Second" type="double" inputs="value:second"/>
        </VI>
        """;

    /// <summary>Reversed element order, renamed uids and nets, reversed inputs lists - what a save may do.</summary>
    private static string Renumbered(string xml)
    {
        var root = System.Xml.Linq.XElement.Parse(xml);
        var children = root.Elements().Reverse().ToList();
        root.RemoveNodes();
        foreach (var e in children)
        {
            e.SetAttributeValue("uid", "n" + (string)e.Attribute("uid")!);
            foreach (var attribute in new[] { "inputs", "outputs" })
                if ((string?)e.Attribute(attribute) is { } list)
                    e.SetAttributeValue(attribute, string.Join(",", list.Split(',').Reverse()
                        .Select(x => x[..x.IndexOf(':')] + ":" + (x.EndsWith(':') ? "" : "net-" + x[(x.IndexOf(':') + 1)..]))));
            root.Add(e);
        }
        return root.ToString();
    }

    [Fact]
    public void Uids_nets_and_order_may_change()
    {
        Assert.True(WiringCheck.Compare(Source, Renumbered(Source)).Matched);
        Assert.True(WiringCheck.Compare(Repeated, Renumbered(Repeated)).Matched);
    }

    [Theory]
    [InlineData("input:reading,offset:other", "input:other,offset:reading", "driver")]
    [InlineData("inputs=\"value:reading\"", "inputs=\"value:result\"", "driver")]
    [InlineData("inputs=\"value:reading\"", "inputs=\"value:\"", "driver")]
    [InlineData("error in:first", "error in:initial", "driver")]
    [InlineData("input:reading", "input:alternate", "driver")]
    [InlineData("error in:first", "error in:first,extra:other", "driver")]
    [InlineData("target=\"Read.vi\"", "target=\"Wrong.vi\"", "missing")]
    [InlineData("_name=\"Raw\"", "_name=\"Wrong\"", "unexpected")]
    [InlineData("</VI>", "<Call uid=\"9\" target=\"Extra.vi\"/></VI>", "unexpected")]
    [InlineData("conIdx=\"3\"", "conIdx=\"6\"", "panel")]
    [InlineData("_name=\"Raw\" type=\"double\"", "_name=\"Raw\" type=\"single\"", "panel")]
    [InlineData("_name=\"Second\" type=\"double\" conIdx=\"1\"", "_name=\"Second\" type=\"double\" conIdx=\"1\" connection=\"optional\"", "panel")]
    [InlineData("_name=\"First\" type=\"double\"", "_name=\"First\" type=\"double\" ctl=\"C\\3A\\5CReading.ctl\"", "panel")]
    public void A_changed_wire_or_element_is_a_difference(string old, string replacement, string code)
    {
        var candidate = Source.Replace(old, replacement);
        Assert.NotEqual(Source, candidate);

        var outcome = WiringCheck.Compare(Source, candidate);

        Assert.False(outcome.Matched);
        Assert.Contains(outcome.Differences, d => d.Code == code);
    }

    /// <summary>
    /// Both indicators read the FIRST call: the two Read.vi calls can no longer be told apart by
    /// their wires, and the difference is still named - on the indicator, in the plan's terms.
    /// </summary>
    [Fact]
    public void A_rewired_repeated_call_is_found()
    {
        var outcome = WiringCheck.Compare(Repeated, Repeated.Replace("inputs=\"value:second\"", "inputs=\"value:first\""));

        var difference = Assert.Single(outcome.Differences);
        Assert.Equal("driver", difference.Code);
        Assert.Equal("5", difference.PlanUid);
    }

    /// <summary>
    /// The proposal refused two calls nothing tells apart. Their wiring is the same whichever is
    /// which, so here it MATCHES - a difference would have to name a wire, and there is none.
    /// </summary>
    [Fact]
    public void Interchangeable_repeated_calls_match()
    {
        var ambiguous = Repeated.Replace(" inputs=\"value:first\"", " inputs=\"value:\"").Replace(" inputs=\"value:second\"", " inputs=\"value:\"");

        Assert.True(WiringCheck.Compare(ambiguous, Renumbered(ambiguous)).Matched);
    }

    [Theory]
    [InlineData("uid=\"2\"", "uid=\"1\"", "twice")]
    [InlineData("value:sample\"/>", "value:other\"/>", "two producers")]
    [InlineData("<VI _name", "<NotVI _name", "not readable XML")]
    public void A_document_that_cannot_be_followed_is_refused(string old, string replacement, string message)
    {
        var bad = Source.Replace(old, replacement);
        var e = Assert.Throws<FormatException>(() => WiringCheck.Compare(Source, bad));
        Assert.Contains(message, e.Message);
    }

    // ---- repair (#281)

    [Fact]
    public void Exchanged_inputs_are_restored_and_the_repair_matches()
    {
        var candidate = Source.Replace("input:reading,offset:other", "input:other,offset:reading");
        var outcome = WiringCheck.Compare(Source, candidate);

        var repaired = WiringCheck.Repair(candidate, outcome);

        Assert.Null(repaired.Refusal);
        Assert.Equal(2, repaired.WiresChanged);
        Assert.Equal(Source, repaired.Xml);     // byte for byte: nothing but the two nets moved
    }

    [Fact]
    public void A_missing_input_is_written_back_onto_a_renumbered_candidate()
    {
        var candidate = Renumbered(Source).Replace("offset:net-other", "offset:");
        var outcome = WiringCheck.Compare(Source, candidate);

        var repaired = WiringCheck.Repair(candidate, outcome);

        Assert.Equal(1, repaired.WiresChanged);
        Assert.Contains("offset:net-other", repaired.Xml);      // the candidate's own net, not the plan's
        Assert.True(WiringCheck.Compare(Source, repaired.Xml!).Matched);
    }

    [Fact]
    public void A_wire_inside_a_case_frame_of_a_real_export_is_repaired()
    {
        var swapped = Export("error-case").Replace("inputs=\"f:20176.value,s:4235.x &lt; 0?,t:4238.error out\"",
                                                   "inputs=\"t:20176.value,s:4235.x &lt; 0?,f:4238.error out\"");
        var repaired = WiringCheck.Repair(swapped, WiringCheck.Compare(Plan("error-case"), swapped));

        Assert.Null(repaired.Refusal);
        Assert.True(WiringCheck.Compare(Plan("error-case"), repaired.Xml!).Matched);
        // byte for byte the candidate, its entry order included - only the two nets are set
        Assert.Equal(swapped.Replace("inputs=\"t:20176.value,s:4235.x &lt; 0?,f:4238.error out\"",
                                     "inputs=\"t:4238.error out,s:4235.x &lt; 0?,f:20176.value\""), repaired.Xml);
    }

    /// <summary>
    /// #281 promises formatting outside the repaired values is kept. The first repair re-serialised
    /// the document through XDocument: multi-line attributes joined, " />", the declaration moved
    /// (measured 2026-12-21). An authored skeleton with a declaration, a multi-line Call and an
    /// `&amp;lt;` in a net must come back exactly.
    /// </summary>
    [Fact]
    public void A_repair_of_an_authored_file_changes_nothing_but_the_repaired_values()
    {
        var plan = Plan("error-case");
        var swapped = plan.Replace("inputs=\"t:4238.error out,s:4235.x &lt; 0?,f:4231.value\"",
                                   "inputs=\"f:4238.error out,s:4235.x &lt; 0?,t:4231.value\"");
        Assert.NotEqual(plan, swapped);

        var repaired = WiringCheck.Repair(swapped, WiringCheck.Compare(plan, swapped));

        // the candidate's own entry order stays; only the nets of f and t are set
        Assert.Equal(swapped.Replace("inputs=\"f:4238.error out,s:4235.x &lt; 0?,t:4231.value\"",
                                     "inputs=\"f:4231.value,s:4235.x &lt; 0?,t:4238.error out\""), repaired.Xml);
        Assert.True(WiringCheck.Compare(plan, repaired.Xml!).Matched);
    }

    [Fact]
    public void An_input_list_the_candidate_lacks_is_inserted_after_the_element_name()
    {
        var candidate = Source.Replace("<Indicator uid=\"6\" _name=\"Raw\" type=\"double\" conIdx=\"3\" inputs=\"value:reading\"/>",
                                       "<Indicator uid=\"6\" _name=\"Raw\" type=\"double\" conIdx=\"3\"/>");
        Assert.NotEqual(Source, candidate);

        var repaired = WiringCheck.Repair(candidate, WiringCheck.Compare(Source, candidate));

        Assert.Contains("<Indicator inputs=\"value:reading\" uid=\"6\"", repaired.Xml);
        Assert.True(WiringCheck.Compare(Source, repaired.Xml!).Matched);
    }

    /// <summary>#281 refused a changed connector index; a repair here must too.</summary>
    [Fact]
    public void A_moved_pane_slot_refuses_the_repair()
    {
        var candidate = Source.Replace("conIdx=\"3\"", "conIdx=\"6\"").Replace("input:reading,offset:other", "input:other,offset:reading");

        var repaired = WiringCheck.Repair(candidate, WiringCheck.Compare(Source, candidate));

        Assert.Null(repaired.Xml);
        Assert.Contains("conIdx", repaired.Refusal);
    }

    /// <summary>A connection left out next to a conIdx is `required`, so writing it out changes nothing.</summary>
    [Fact]
    public void An_omitted_connection_beside_a_slot_reads_as_required()
    {
        var spelled = Source.Replace("_name=\"First\" type=\"double\" conIdx=\"0\"", "_name=\"First\" type=\"double\" conIdx=\"0\" connection=\"required\"");
        Assert.NotEqual(Source, spelled);

        Assert.True(WiringCheck.Compare(Source, spelled).Matched);
    }

    [Fact]
    public void A_changed_target_refuses_the_repair()
    {
        var candidate = Source.Replace("target=\"Adjust.vi\"", "target=\"Other.vi\"");

        var repaired = WiringCheck.Repair(candidate, WiringCheck.Compare(Source, candidate));

        Assert.Null(repaired.Xml);
        Assert.Contains("structural", repaired.Refusal);
    }
}
