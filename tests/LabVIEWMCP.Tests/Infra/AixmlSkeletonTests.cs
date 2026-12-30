using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The AIXML skeletons agents copy from (scripts/aixml-skeletons). Six were added 2026-11-18 from
/// a count over 762 agent-written AIXML files; each was generated on both backends and run. What
/// is pinned here is what needs no LabVIEW: the files stay free of what our own pre-check refuses,
/// keep the house rules they are meant to teach, and the index names every one of them - an agent
/// reads the index, so a skeleton missing from it does not exist.
/// </summary>
public sealed class AixmlSkeletonTests
{
    private static readonly string[] Added =
    [
        "cluster-array-loop", "text-table-read", "text-table-write",
        "find-by-key", "control-group-disable", "string-command-queue",
        "record-update", "path-beside-vi", "log-append", "error-case",
        "graph-plot-names", "panel-close-event", "event-timeout", "clean-key-and-round",
        "two-controls-one-frame", "user-event-cleanup", "caraya-test",
        "caraya-focus-test", "focus-control",
    ];

    public static TheoryData<string> AddedSkeletons => new(Added);

    private static string Folder => RepoTree.Path("scripts", "aixml-skeletons");

    private static string Text(string name) => File.ReadAllText(Path.Combine(Folder, name + ".xml"));

    [Theory]
    [MemberData(nameof(AddedSkeletons))]
    public void ASkeletonPassesThePreCheckWithNoErrorAndNoWarning(string name)
    {
        var findings = AixmlCheck.Check(Text(name));

        Assert.DoesNotContain(findings, f => f.Severity is AixmlCheck.Severity.Error or AixmlCheck.Severity.Warning);
    }

    [Theory]
    [MemberData(nameof(AddedSkeletons))]
    public void ASkeletonKeepsTheHouseRulesItTeaches(string name)
    {
        var text = Text(name);
        var vi = XDocument.Parse(text).Root!;

        // an XML comment before or inside <VI> empties the VI or refuses the file
        Assert.DoesNotContain("<!--", text);
        Assert.Equal(name + ".vi", vi.Attribute("_name")!.Value);

        var errorIn = vi.Elements("Control").Single(c => c.Attribute("_name")!.Value == "error in");
        Assert.Equal("required", errorIn.Attribute("connection")!.Value);
        Assert.Equal("11", errorIn.Attribute("conIdx")!.Value);
        Assert.Equal(BuildContract.ErrorClusterType, errorIn.Attribute("type")!.Value);

        var errorOut = vi.Elements("Indicator").Single(c => c.Attribute("_name")!.Value == "error out");
        Assert.Equal("recommended", errorOut.Attribute("connection")!.Value);
        Assert.Equal("15", errorOut.Attribute("conIdx")!.Value);
        // error out is wired - to the chain, or to error in where nothing in the VI can fail
        Assert.NotEmpty(errorOut.Attribute("inputs")!.Value);

        // every output on the pane is recommended, every terminal says its connection
        Assert.All(vi.Elements().Where(e => e.Attribute("conIdx") is not null),
                   e => Assert.NotNull(e.Attribute("connection")));
        Assert.All(vi.Elements("Indicator").Where(i => i.Attribute("conIdx") is not null),
                   i => Assert.Equal("recommended", i.Attribute("connection")!.Value));

        // one diagram comment, short enough for its box
        var comment = vi.Elements("FreeLabel").Single().Attribute("comment")!.Value;
        Assert.InRange(comment.Length, 1, 45);

        // uids from 4200, each once
        var uids = vi.DescendantsAndSelf().Select(e => e.Attribute("uid")?.Value).Where(u => u is not null).ToList();
        Assert.All(uids, u => Assert.True(int.Parse(u!) >= AixmlCheck.SafeUidBase, $"uid {u} is below {AixmlCheck.SafeUidBase}"));
        Assert.Equal(uids.Count, uids.Distinct().Count());
    }

    /// <summary>
    /// Measured 2026-11-18: Release Queue fed straight from Obtain Queue ran before the first
    /// Enqueue - Error 1, nothing handled, and neither validation nor execState saw it.
    /// </summary>
    [Fact]
    public void TheQueueIsReleasedOnlyAfterTheConsumerLoop()
    {
        var vi = XDocument.Parse(Text("string-command-queue")).Root!;
        static string Name(XElement e) => e.Attribute("_name")?.Value ?? "";

        var obtain = vi.Descendants("Node").Single(n => Name(n) == "Obtain Queue");
        var release = vi.Descendants("Node").Single(n => Name(n) == "Release Queue");
        var consumer = vi.Elements("Structure").Single(s => Name(s) == "While Loop");

        var queueIntoRelease = release.Attribute("inputs")!.Value.Split(',')[0];
        Assert.DoesNotContain(obtain.Attribute("uid")!.Value + ".", queueIntoRelease);
        var outTunnels = consumer.Elements("Tunnel").Where(t => t.Attribute("_id")!.Value.StartsWith("Out"))
                                 .Select(t => t.Attribute("uid")!.Value);
        Assert.Contains(outTunnels, uid => queueIntoRelease == $"queue:{uid}.value");
    }

    /// <summary>
    /// Measured 2026-11-20: with the data wired to the graph's TERMINAL, the pylabview build ran the
    /// naming loop first and `Active Plot` 1 answered Error 1077 on a one-plot graph. The data goes
    /// in through `write+Value` on the error chain, before any Active Plot, and every plot field is
    /// the dotted sub-object field with its access prefix.
    /// </summary>
    [Fact]
    public void ThePlotsExistBeforeTheyAreNamed_and_every_plot_field_is_dotted()
    {
        var vi = XDocument.Parse(Text("graph-plot-names")).Root!;
        var graph = vi.Elements("Indicator").Single(i => i.Attribute("_name")!.Value == "Graph");
        Assert.Equal("value:", graph.Attribute("inputs")!.Value);

        var nodes = vi.Descendants("Node").Where(n => n.Attribute("_name")!.Value == "Property Node").ToList();
        var first = nodes.Single(n => n.Parent == vi);
        Assert.StartsWith("write+Value,", first.Attribute("fields")!.Value);

        var fields = nodes.SelectMany(n => n.Attribute("fields")!.Value.Split(',')).ToList();
        Assert.All(fields, f => Assert.Matches("^(read|write)\\+", f));
        Assert.DoesNotContain(fields, f => f.EndsWith("+Plot Name", StringComparison.Ordinal));
        Assert.All(nodes.Where(n => n.Attribute("fields")!.Value.Contains("Plot.Plot Name")),
                   n => Assert.StartsWith("write+Active Plot,", n.Attribute("fields")!.Value));
    }

    [Fact]
    public void PanelClose_is_the_VIs_own_filter_event_with_its_filter_node()
    {
        var vi = XDocument.Parse(Text("panel-close-event")).Root!;
        var frame = vi.Descendants("CaseFrame").Single(f => f.Attribute("selector")!.Value == " Panel Close? ");
        var filter = frame.Elements("Node").Single(n => n.Attribute("_name")!.Value == "Event Filter Node");
        Assert.Equal("Discard?", filter.Attribute("fields")!.Value);
    }

    /// <summary>
    /// A user's prompt "create a .vi containing a bare event structure. nothing extra" led agents
    /// on long detours (2026-12-14). The bare skeleton has no loop, and its Timeout frame comes
    /// with a WIRED timeout: unwired it is -1, the frame never fires and the VI never ends.
    /// </summary>
    [Fact]
    public void A_bare_event_structure_has_no_loop_and_wires_the_timeout_of_its_Timeout_frame()
    {
        var vi = XDocument.Parse(Text("event-timeout")).Root!;
        var ev = vi.Elements("Structure").Single();
        Assert.Equal("Event Structure", ev.Attribute("_name")!.Value);
        Assert.Contains(ev.Elements("CaseFrame"), f => f.Attribute("selector")!.Value == " Timeout ");
        var net = ev.Attribute("timeoutin")!.Value;
        var expanded = XDocument.Parse(AixmlShorthand.Expand(Text("event-timeout")).Xml).Root!;
        Assert.Contains(expanded.Elements("Control"), c => c.Attribute("outputs")!.Value == "value:" + net);
    }

    /// <summary>
    /// ATM run 44 (2026-12-25): the main builder searched the repository for a frame with two events. Both
    /// controls' terminals sit in the frame - a latch that is not read there stays pressed.
    /// </summary>
    [Fact]
    public void One_frame_handles_two_controls_and_reads_both_terminals()
    {
        var frame = XDocument.Parse(Text("two-controls-one-frame")).Root!.Descendants("CaseFrame")
            .Single(f => f.Attribute("selector")!.Value.Contains(';'));
        Assert.Equal(@" ""Add 1""\3A Value Change; ""Add 10""\3A Value Change ", frame.Attribute("selector")!.Value);
        Assert.Equal(["Add 1", "Add 10"], frame.Elements("Control").Select(c => c.Attribute("_name")!.Value));
    }

    /// <summary>The test skeleton calls its subject statically - a skeleton that ships beside it.</summary>
    [Fact]
    public void The_Caraya_skeleton_calls_a_shipped_skeleton_statically()
    {
        var calls = XDocument.Parse(Text("caraya-test")).Root!.Descendants("Call").Select(c => c.Attribute("target")!.Value).ToList();
        Assert.Equal(2, calls.Count(c => c == "error-case.vi"));
        Assert.Contains(@"Caraya.lvlib\3ATest.lvclass\3ADefine Test.vi", calls);
        Assert.Equal(2, calls.Count(c => c.EndsWith("Assert Equal Value_Variant.vi", StringComparison.Ordinal)));
        Assert.True(File.Exists(Path.Combine(Folder, "error-case.xml")));
    }

    /// <summary>
    /// ATM run 11 (2026-12-30): `Key Focus` reads FALSE unless the panel is the frontmost LabVIEW window. The
    /// skeleton activates it in EVERY row before the subject, says in the label whether it was in front, and
    /// closes it whatever the rows answered - an open panel blocks the regeneration of the test VI.
    /// </summary>
    [Fact]
    public void The_focus_skeleton_activates_its_panel_in_every_row_and_closes_it()
    {
        var vi = XDocument.Parse(Text("caraya-focus-test")).Root!;
        XElement Uid(string uid) => vi.Descendants().Single(e => e.Attribute("uid")?.Value == uid);
        string Inputs(XElement e) => e.Attribute("inputs")!.Value;
        string Id(XElement e) => e.Attribute("uid")!.Value;

        var loop = vi.Elements("Structure").Single();
        var open = loop.Elements("Node").Single(n => n.Attribute("target")?.Value == "FP.Open");
        var activate = System.Text.RegularExpressions.Regex.Match(Inputs(open), @"Activate:(\d+)\.value").Groups[1].Value;
        Assert.Equal("true", Uid(activate).Attribute("value")!.Value);

        var subject = loop.Elements("Call").Single(c => c.Attribute("target")!.Value == "focus-control.vi");
        Assert.Contains($"error in:{Id(open)}.error out", Inputs(subject));
        var focus = loop.Elements("Node").Single(n => n.Attribute("fields")?.Value == "read+Key Focus");
        Assert.Contains($"{Id(subject)}.error out", Inputs(focus));
        var front = loop.Elements("Node").Single(n => n.Attribute("fields")?.Value == @"read+Front Panel Window\3AIs Frontmost");
        Assert.Contains($"{Id(focus)}.error out", Inputs(front));
        Assert.Contains($"s:{Id(front)}.", Inputs(loop.Elements("Node").Single(n => n.Attribute("_name")!.Value == "Select")));

        var close = vi.Elements("Node").Single(n => n.Attribute("fields")?.Value == @"write+Front Panel Window\3AOpen");
        var clear = vi.Elements("Call").Single(c => c.Attribute("target")!.Value == "Clear Errors.vi");
        Assert.Contains($"{Id(clear)}.error out", Inputs(close));
        Assert.True(File.Exists(Path.Combine(Folder, "focus-control.xml")));
    }

    public static TheoryData<string> ClassMethodSkeletons => new(["class-method-state-step", "class-method-set-fields"]);

    /// <summary>
    /// A class method skeleton (2026-12-21, from ATM run 20) teaches the composed member's pane:
    /// 4815 with the class in on 11 and out on 3, both dynamic, `error in` on 8 required, `error
    /// out` on 0, and the pre-check clean.
    /// </summary>
    [Theory]
    [MemberData(nameof(ClassMethodSkeletons))]
    public void A_class_method_skeleton_has_the_members_pane_and_passes_the_pre_check(string name)
    {
        var text = Text(name);
        Assert.DoesNotContain(AixmlCheck.Check(text), f => f.Severity is AixmlCheck.Severity.Error or AixmlCheck.Severity.Warning);
        Assert.DoesNotContain("<!--", text);
        var vi = XDocument.Parse(text).Root!;
        Assert.StartsWith("Machine.lvclass\\3A", vi.Attribute("_name")!.Value);

        XElement Terminal(string kind, string label) =>
            vi.Elements(kind).Single(e => e.Attribute("_name")!.Value == label);
        void Pane(XElement e, string conIdx, string connection)
        {
            Assert.Equal(conIdx, e.Attribute("conIdx")!.Value);
            Assert.Equal(connection, e.Attribute("connection")!.Value);
        }
        Pane(Terminal("Control", "Machine in"), "11", "dynamic");
        Pane(Terminal("Indicator", "Machine out"), "3", "dynamic");
        Pane(Terminal("Control", "error in"), "8", "required");
        Pane(Terminal("Indicator", "error out"), "0", "recommended");
    }

    /// <summary>
    /// The shape the ATM session builder searched the repository for in run 20: several values in
    /// ONE string case frame, and a sibling method called by its qualified name.
    /// </summary>
    [Fact]
    public void The_state_step_has_a_two_value_frame_and_calls_its_sibling()
    {
        var vi = XDocument.Parse(Text("class-method-state-step")).Root!;
        Assert.Contains(vi.Descendants("CaseFrame"), f => f.Attribute("selector")!.Value == "\"Start\", \"Restart\"");
        Assert.Contains(vi.Descendants("Call"), c => c.Attribute("target")!.Value == "Machine.lvclass\\3AReset.vi");
        Assert.Equal("Machine.lvclass\\3AReset.vi", XDocument.Parse(Text("class-method-set-fields")).Root!.Attribute("_name")!.Value);
    }

    public static TheoryData<string> EverySkeleton =>
        new(Directory.GetFiles(Folder, "*.xml").Select(Path.GetFileNameWithoutExtension).Order()!);

    /// <summary>
    /// Every skeleton is written in the SHORT form agents are told to write (2026-12-20): no
    /// `uid_parent` and no self-named `outputs`, both of which the server writes back. Written in
    /// full, they taught the long form - in ATM run 13 the agents still wrote 88 % of their
    /// outputs self-named (docs/cold-build-atm-pc-oo-13.md). And the server can expand each one:
    /// nothing is left it cannot derive.
    /// </summary>
    [Theory]
    [MemberData(nameof(EverySkeleton))]
    public void A_skeleton_is_written_in_the_short_form_and_expands_completely(string name)
    {
        var text = Text(name);
        Assert.DoesNotContain("uid_parent=", text);
        foreach (var e in XDocument.Parse(text).Descendants().Where(e => e.Attribute("outputs") is not null))
        {
            var uid = e.Attribute("uid")!.Value;
            var pairs = e.Attribute("outputs")!.Value.Split(',', StringSplitOptions.RemoveEmptyEntries);
            Assert.False(pairs.Length > 0 && pairs.All(p => p.EndsWith(':') || p == $"{p[..p.LastIndexOf(':')]}:{uid}.{p[..p.LastIndexOf(':')]}"),
                         $"{name}: uid {uid} writes outputs the server derives: {e.Attribute("outputs")!.Value}");
        }
        Assert.Empty(AixmlShorthand.Expand(text).NotDerived);
    }

    [Fact]
    public void TheIndexNamesEverySkeletonFile()
    {
        var index = File.ReadAllText(Path.Combine(Folder, "README.md"));

        Assert.All(Directory.GetFiles(Folder, "*.xml").Select(Path.GetFileName),
                   file => Assert.Contains($"`{file}`", index));
    }

    /// <summary>What a skeleton writes to disk ends its lines as Windows text files do: a builder copied
    /// a bare LF into an accounts file and its tests failed (ATM run 40, 2026-12-25).</summary>
    [Theory]
    [InlineData("text-table-write")]
    [InlineData("log-append")]
    public void A_text_file_is_written_with_CR_LF(string name)
    {
        var document = System.Xml.Linq.XDocument.Load(Path.Combine(RepoTree.Root, "scripts", "aixml-skeletons", name + ".xml"));
        var end = document.Descendants("Constant").Single(c => (string?)c.Attribute("_name") == "line end");
        Assert.Equal("\r\n", (string?)end.Attribute("value"));
    }
}
