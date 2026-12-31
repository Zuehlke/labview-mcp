using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The size rule, offline: the longest-chain estimate against the AIXML of VIs whose renders were
/// MEASURED on 2026-09-25, the PNG reader, the verdict, and the generator's step. The fixtures are
/// the fifth ATM build's own sources - its main VI rendered 4152 x 1023, its state machine
/// 2012 x 404, Find Account 714 x 350 - so the numbers asserted here are the ones the calibration
/// in DiagramSize's summary was drawn from, recomputed by an independent Python prototype.
/// </summary>
public sealed class DiagramSizeTests : IDisposable
{
    private readonly TempTree _dir = new("lvai-diagram-size");
    private readonly PyLabviewStandIn _lv = PyLabviewStandIn.Use();

    public void Dispose() => _dir.Dispose();

    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "diagram-size", name));

    [Theory]
    [InlineData("ATM Main run5.xml", 25)]           // rendered 4152 px wide
    [InlineData("Handle ATM Action run5.xml", 12)]  // rendered 2012 px wide
    [InlineData("Find Account run5.xml", 7)]        // rendered 714 px wide
    public void TheChainOfAMeasuredVIIsWhatThePrototypeCounted(string fixture, double stages) =>
        Assert.Equal(stages, DiagramSize.Chain(Fixture(fixture))!.Stages);

    /// <summary>The width estimated from the text against the render, on VIs the weights were NOT fitted to,
    /// and on the one of the thirty that stayed too wide.</summary>
    [Theory]
    [InlineData("ATM Main run5.xml", 4152)]
    [InlineData("Handle ATM Action run5.xml", 2012)]
    [InlineData("Find Account run5.xml", 714)]
    [InlineData("Read Accounts cold-9.xml", 2005)]
    public void TheWidthIsEstimatedFromTheText(string fixture, int rendered)
    {
        var width = DiagramSize.EstimateWidth(AixmlShorthand.Expand(Fixture(fixture)).Xml)!;
        Assert.True(width.Pixels > rendered * 0.65 && width.Pixels < rendered * 1.35, $"{width.Pixels} for {rendered}");
    }

    [Fact]
    public void AnOverwideDiagramNamesItsWidestElements()
    {
        var width = DiagramSize.EstimateWidth(AixmlShorthand.Expand(Fixture("Read Accounts cold-9.xml")).Xml);
        var note = DiagramSize.Step((2005, 466), new DiagramSize.ChainResult(11, []), estimate: width)["note"]!.GetValue<string>();
        Assert.Contains("Formula Node", note);
        Assert.DoesNotContain("widest elements", DiagramSize.Step((900, 466), new DiagramSize.ChainResult(3, []), estimate: width)["note"]!.GetValue<string>());
    }

    [Fact]
    public void ATooWideTestViIsToldToMoveCasesAndNotToFold()
    {
        var note = DiagramSize.Step((2514, 677), new DiagramSize.ChainResult(16, []), testVi: true)["note"]!.GetValue<string>();
        Assert.Contains("another test VI", note);
        Assert.DoesNotContain("new subVI", note);
        Assert.Contains("new subVI", DiagramSize.Step((2514, 677), new DiagramSize.ChainResult(16, []))["note"]!.GetValue<string>());
    }

    [Fact]
    public void TheChainNamesTheElementsAlongIt_DownIntoTheWidestStructure()
    {
        var chain = DiagramSize.Chain(Fixture("ATM Main run5.xml"))!.Chain;
        var loop = chain.OfType<JsonObject>().Single(e => e["inside"] is JsonArray { Count: > 0 });

        Assert.Contains("While Loop", loop["element"]!.GetValue<string>());
        Assert.Contains(loop["inside"]!.AsArray(), e => e!["element"]!.GetValue<string>() == "Handle ATM Action.vi");
    }

    [Fact]
    public void AStraightChainCountsItsNodes_AndAParallelBranchDoesNot()
    {
        const string xml = """
            <VI _name="X.vi" description="d">
              <Constant outputs="value:c.value" type="double" uid="4200" uid_parent="root" value="1"/>
              <Node _name="Increment" inputs="x:c.value" outputs="x+1:a.x+1" uid="4201" uid_parent="root"/>
              <Node _name="Increment" inputs="x:a.x+1" outputs="x+1:b.x+1" uid="4202" uid_parent="root"/>
              <Node _name="Increment" inputs="x:b.x+1" outputs="x+1:d.x+1" uid="4203" uid_parent="root"/>
              <Node _name="Decrement" inputs="x:c.value" outputs="x-1:e.x-1" uid="4204" uid_parent="root"/>
              <Indicator _name="out" inputs="value:d.x+1" type="double" uid="4205" uid_parent="root" value="0"/>
            </VI>
            """;

        Assert.Equal(3, DiagramSize.Chain(xml)!.Stages);
    }

    [Fact]
    public void AStructureIsOneStagePlusItsWidestInside_AndAShiftRegisterIsNotACycle()
    {
        var chain = DiagramSize.Chain(Fixture("Find Account run5.xml"))!;
        Assert.Contains(chain.Chain, e => e!["element"]!.GetValue<string>().Contains("For Loop"));
        Assert.True(chain.Stages > 1);
    }

    [Fact]
    public void AnUnparseableDocumentHasNoChain_RatherThanAWrongOne() =>
        Assert.Null(DiagramSize.Chain("<VI"));

    [Fact]
    public void ThePngReaderReadsTheIhdrSize()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lvmcp-{Guid.NewGuid():N}.png");
        byte[] header = [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 0, 0, 0, 13,
                         (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0x10, 0x38, 0, 0, 0x03, 0xFF];
        File.WriteAllBytes(path, header);
        try { Assert.Equal((4152, 1023), DiagramSize.PngSize(path)); }
        finally { File.Delete(path); }
        Assert.Null(DiagramSize.PngSize(Path.Combine(Path.GetTempPath(), "none.png")));
    }

    [Theory]
    [InlineData(1900, 1000, true, "")]
    [InlineData(4152, 1023, false, "fold a SEQUENTIAL stretch")]
    [InlineData(1500, 1400, false, "PARALLEL")]
    public void TheVerdictIsTheRenderedSize(int width, int height, bool within, string says)
    {
        var step = DiagramSize.Step((width, height), new DiagramSize.ChainResult(25, []));

        Assert.Equal(within, step["withinBudget"]!.GetValue<bool>());
        Assert.Contains(says, step["note"]!.GetValue<string>());
    }

    /// <summary>A test VI a little over is done, any other VI one over by less than a node (1922 px was generated again
    /// twice in ATM run cold-17); one far over is not.</summary>
    [Theory]
    [InlineData(2075, 1004, true, true)]
    [InlineData(2075, 1004, false, false)]
    [InlineData(1922, 700, false, true)]
    [InlineData(1977, 1112, false, true)]
    [InlineData(1978, 700, false, false)]
    [InlineData(1500, 1113, false, false)]
    [InlineData(2559, 522, true, false)]
    public void ATestViMayBeALittleOver(int width, int height, bool testVi, bool within)
    {
        var step = DiagramSize.Step((width, height), null, testVi);
        Assert.Equal(within, step["withinBudget"]!.GetValue<bool>());
        Assert.Equal(within, step["note"]!.GetValue<string>().Contains("no second pass"));
        Assert.True(DiagramSize.IsTestVi("<VI><Call target=\"Caraya.lvlib\\3ATest.lvclass\\3ADefine Test.vi\"/></VI>"));
        Assert.False(DiagramSize.IsTestVi("<VI><Call target=\"Read.vi\"/></VI>"));
    }

    [Fact]
    public void NoRenderIsReportedAsUnknown_NeverAsWithinBudget()
    {
        var step = DiagramSize.Step(null, null);
        Assert.Null(step["withinBudget"]);
        Assert.Contains("NOT known", step["note"]!.GetValue<string>());
    }

    [Fact]
    public void TwoVIsOfOneNameGetTwoBases()
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Assert.Equal("ATMMain", RenderTools.UniqueBase("ATMMain", used));
        Assert.Equal("ATMMain2", RenderTools.UniqueBase("ATMMain", used));
        Assert.Equal("ATMMain3", RenderTools.UniqueBase("ATMMain", used));
    }

    [Fact]
    public void CheckAixmlReportsTheChainBeforeAnythingIsGenerated()
    {
        var estimate = AixmlTools.ChainEstimate(Fixture("ATM Main run5.xml"))!;
        Assert.False(estimate["withinBudget"]!.GetValue<bool>());
        Assert.Contains("ONE new subVI", estimate["note"]!.GetValue<string>());

        Assert.True(AixmlTools.ChainEstimate(Fixture("Find Account run5.xml"))!["withinBudget"]!.GetValue<bool>());
    }

    [Fact]
    public void A_chain_exactly_at_the_budget_is_flagged_because_it_rendered_over()
    {
        // The fifth Web Browser acceptance's second scaffold: ten stages, rendered 1977 px wide.
        var estimate = AixmlTools.ChainEstimate(Fixture("Browser History v2.xml"))!;
        Assert.Equal(10, estimate["longestChainStages"]!.GetValue<double>());
        Assert.True(estimate["withinBudget"]!.GetValue<bool>());
        Assert.True(estimate["atBudget"]!.GetValue<bool>());
        Assert.Contains("1977 px", estimate["note"]!.GetValue<string>());

        Assert.False(AixmlTools.ChainEstimate(Fixture("Find Account run5.xml"))!["atBudget"]!.GetValue<bool>());
    }

    // ------------------------------------------------------------------ the generator

    private string Aixml() => _dir.Write("in.xml", Fixture("Find Account run5.xml"));

    [Fact]
    public async Task GenerateViReportsTheSizeAtTopLevel_AndSaysSoWhenItIsOver()
    {
        var tools = new BulkTools()
        {
            MeasureDiagram = (_, _, _) => Task.FromResult<((int, int)?, string?)>(((4152, 1023), @"C:\x\d.png")),
            CleanUp = LabVIEWMcp.Tests.Tools.GenerateViOnPylabviewTests.NoCleanUp,
            CleanUpPanel = LabVIEWMcp.Tests.Tools.GenerateViOnPylabviewTests.NoCleanUp,
        };

        var result = await tools.GenerateViAsync(Aixml(), _dir.PathOf("Out.vi"), measurePane: false);

        var size = Res.Obj(result)["diagramSize"]!;
        Assert.Equal(4152, size["width"]!.GetValue<int>());
        Assert.False(size["withinBudget"]!.GetValue<bool>());
        Assert.True(Res.Bool(result, "ok"));   // the VI is written; the size needs another pass
        Assert.Contains("OVER THE SIZE BUDGET", Res.Str(result, "note"));
    }

    [Fact]
    public async Task AnInternalCallerTurnsTheMeasurementOff()
    {
        var asked = 0;
        var tools = new BulkTools()
        {
            MeasureDiagram = (_, _, _) => { asked++; return Task.FromResult<((int, int)?, string?)>((null, null)); },
        };

        var result = await tools.GenerateViAsync(Aixml(), _dir.PathOf("Out.vi"),
                                                 measurePane: false, measureDiagram: false);

        Assert.Equal(0, asked);
        Assert.False(Res.Has(result, "diagramSize"));
    }

    // ---- LabVIEW's own Clean Up Diagram, the user's recommendation of 2026-10-12

    private static (BulkTools Tools, List<(string Vi, string Backend)> Asked) Cleaning(
        bool ok = true, List<string>? panels = null)
    {
        var asked = new List<(string, string)>();
        var tools = new BulkTools()
        {
            MeasureDiagram = (_, _, _) => Task.FromResult<((int, int)?, string?)>(((900, 400), @"C:\x\d.png")),
            CleanUp = (vi, backend, _, _) =>
            {
                asked.Add((vi, backend));
                return Task.FromResult(new JsonObject
                {
                    ["step"] = "cleanUpDiagram",
                    ["ok"] = ok,
                    ["note"] = ok ? "cleaned" : "LabVIEW answered error 1003 to the clean-up",
                });
            },
            CleanUpPanel = (vi, _, _, _) =>
            {
                panels?.Add(vi);
                return Task.FromResult(new JsonObject { ["step"] = "cleanUpPanel", ["ok"] = true });
            },
        };
        return (tools, asked);
    }

    [Fact]
    public async Task The_constants_are_tidied_before_panel_and_diagram_and_only_on_a_deliverable()
    {
        var (tools, _) = Cleaning();
        var result = await tools.GenerateViAsync(Aixml(), _dir.PathOf("Sub.vi"), measurePane: false);
        var names = Res.Obj(result)["steps"]!.AsArray().Select(s => s!["step"]!.GetValue<string>()).ToList();
        Assert.True(names.IndexOf("tidyConstants") >= 0
                    && names.IndexOf("tidyConstants") < names.IndexOf("cleanUpPanel")
                    && names.IndexOf("tidyConstants") < names.IndexOf("cleanUpDiagram"), string.Join(", ", names));

        // a helper or carrier (measureDiagram false) keeps its constants as written
        var helper = await tools.GenerateViAsync(Aixml(), _dir.PathOf("Helper.vi"), measurePane: false,
                                                 measureDiagram: false);
        Assert.DoesNotContain("tidyConstants", Res.Obj(helper)["steps"]!.ToJsonString());
    }

    [Fact]
    public async Task The_front_panel_is_cleaned_up_first_and_not_on_the_main_VI()
    {
        var panels = new List<string>();
        var (tools, asked) = Cleaning(panels: panels);
        var sub = _dir.PathOf("Sub.vi");

        var result = await tools.GenerateViAsync(Aixml(), sub, measurePane: false);
        // the application's main VI: its panel is the user interface, laid out on purpose
        await tools.GenerateViAsync(Aixml(), _dir.PathOf("Main.vi"), measurePane: false,
                                    cleanUpPanel: false);

        Assert.Equal([sub], panels);
        Assert.Equal(2, asked.Count);           // the diagram is cleaned up on both
        var names = Res.Obj(result)["steps"]!.AsArray().Select(s => s!["step"]!.GetValue<string>()).ToList();
        Assert.True(names.IndexOf("cleanUpPanel") >= 0 && names.IndexOf("cleanUpPanel") < names.IndexOf("cleanUpDiagram"),
                    string.Join(", ", names));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("FALSE", false)]
    [InlineData("0", false)]
    public void The_panel_helpers_arranged_flag_is_read_off_either_backend(string literal, bool expected) =>
        Assert.Equal(expected, DiagramCleanup.Arranged(new JsonObject
        {
            ["arranged"] = new JsonObject { ["literal"] = literal },
        }));

    [Fact]
    public async Task A_deliverable_is_cleaned_up_before_its_size_is_measured()
    {
        var (tools, asked) = Cleaning();
        var vi = _dir.PathOf("Out.vi");

        var result = await tools.GenerateViAsync(Aixml(), vi, measurePane: false);

        Assert.Equal([(vi, AixmlBackend.PyLabview)], asked);
        var names = Res.Obj(result)["steps"]!.AsArray().Select(s => s!["step"]!.GetValue<string>()).ToList();
        Assert.True(names.IndexOf("cleanUpDiagram") >= 0 && names.IndexOf("cleanUpDiagram") < names.IndexOf("diagramSize"),
                    string.Join(", ", names));
        Assert.True(Res.Bool(result, "ok"));
    }

    [Fact]
    public async Task The_clean_up_can_be_turned_off_and_follows_the_measurement_by_default()
    {
        var (tools, asked) = Cleaning();

        await tools.GenerateViAsync(Aixml(), _dir.PathOf("A.vi"), measurePane: false,
                                    cleanUpDiagram: false);
        // a helper or carrier: measureDiagram false and nothing said about the clean-up
        await tools.GenerateViAsync(Aixml(), _dir.PathOf("B.vi"), measurePane: false,
                                    measureDiagram: false);
        // the IDE holds its own copy of an opened VI
        await tools.GenerateViAsync(Aixml(), _dir.PathOf("C.vi"), openVI: true,
                                    measurePane: false);

        Assert.Empty(asked);
    }

    [Fact]
    public async Task A_failed_clean_up_does_not_fail_the_generation_and_says_so()
    {
        var (tools, _) = Cleaning(ok: false);

        var result = await tools.GenerateViAsync(Aixml(), _dir.PathOf("Out.vi"), measurePane: false);

        Assert.True(Res.Bool(result, "ok"));
        Assert.Contains("NOT cleaned up", Res.Str(result, "note"));
        Assert.Contains("1003", Res.Str(result, "note"));
    }

    [Fact]
    public void A_test_generator_lifts_its_test_VIs_size_out_of_the_generate_step()
    {
        // The sixth ATM build's thirteen-case method test: 4345 x 4084, and no answer said so.
        var steps = new JsonArray(
            new JsonObject { ["step"] = "sockets", ["answer"] = new JsonObject() },
            TestTools.GenerateStepBeforeSeeds(new JsonObject
            {
                ["ok"] = false,
                ["failedAtStep"] = "execState",
                ["diagramSize"] = new JsonObject
                {
                    ["width"] = 4345, ["height"] = 4084, ["withinBudget"] = false,
                    ["longestChainStages"] = 30,
                },
            }));

        var size = TestTools.GeneratedDiagramSize(steps)!;

        Assert.Equal(4084, size["height"]!.GetValue<int>());
        Assert.Contains("4345 x 4084", TestTools.TestSizeNote(size));
        Assert.Contains("Split the cases", TestTools.TestSizeNote(size));
    }

    [Fact]
    public void A_size_measured_after_the_later_layout_wins_over_the_generate_steps()
    {
        // The grpc build of 2026-10-17: generate measured 668 x 527, the seeds step's layout
        // then made the method test 1080 x 264.
        var steps = new JsonArray(
            new JsonObject { ["step"] = "generate", ["answer"] = new JsonObject
                { ["diagramSize"] = new JsonObject { ["width"] = 668, ["height"] = 527 } } },
            new JsonObject { ["step"] = "seeds", ["answer"] = new JsonObject { ["cleanUpDiagram"] = new JsonObject() } },
            new JsonObject { ["step"] = "diagramSize", ["size"] = new JsonObject { ["width"] = 1080, ["height"] = 264 } });

        Assert.Equal(1080, TestTools.GeneratedDiagramSize(steps)!["width"]!.GetValue<int>());
    }

    [Fact]
    public void A_test_VI_within_budget_or_unmeasured_adds_no_note()
    {
        var within = new JsonObject { ["width"] = 900, ["height"] = 600, ["withinBudget"] = true };
        var unmeasured = new JsonObject { ["withinBudget"] = null };

        Assert.Equal("", TestTools.TestSizeNote(within));
        Assert.Equal("", TestTools.TestSizeNote(unmeasured));
        Assert.Equal("", TestTools.TestSizeNote(null));
        Assert.Null(TestTools.GeneratedDiagramSize(new JsonArray(
            new JsonObject { ["step"] = "generate", ["answer"] = new JsonObject { ["ok"] = true } })));
    }

    [Fact]
    public void Assertions_merge_as_a_balanced_tree_so_width_stops_growing_with_their_count()
    {
        // The sixth ATM build: a LINEAR chain made seven assertions 1827-1880 px wide.
        var sb = new System.Text.StringBuilder();
        var uid = 9000;
        var last = TestTools.MergeAssertionErrors(sb, ref uid, [1, 2, 3, 4, 5, 6, 7]);

        var aixml = "<VI _name=\"t.vi\" description=\"d\">\n" + sb +
                    $"  <Indicator _name=\"error out\" inputs=\"value:{last}\" type=\"string\" uid=\"8000\" uid_parent=\"root\" value=\"\"/>\n</VI>";
        var merges = System.Xml.Linq.XElement.Parse(aixml).Elements("Node").ToList();

        Assert.Equal(6, merges.Count);                                // n-1 merges, as before
        Assert.Equal(3, DiagramSize.Chain(aixml).Stages);             // ceil(log2 7), not 6
        // THE FIRST FAILED ASSERTION STILL WINS: the earliest pair is merged left-first
        Assert.Equal("error in:1.error out,error in:2.error out",
                     (string)merges[0].Attribute("inputs")!);
    }

    [Fact]
    public void One_assertion_needs_no_merge()
    {
        var sb = new System.Text.StringBuilder();
        var uid = 9000;
        Assert.Equal("5.error out", TestTools.MergeAssertionErrors(sb, ref uid, [5]));
        Assert.Equal(0, sb.Length);
        Assert.Equal(9000, uid);
    }

    [Fact]
    public void A_runForMs_snapshot_reports_every_controls_disabled_state()
    {
        const string labels = """
            <Array><Name>labels</Name><Dimsize>3</Dimsize>
            <String><Name></Name><Val>User Input</Val></String>
            <String><Name></Name><Val>Enter</Val></String>
            <String><Name></Name><Val>Card Simulator</Val></String>
            </Array>
            """;
        const string states = """
            <Array><Name>states</Name><Dimsize>3</Dimsize>
            <U8><Name></Name><Val>2</Val></U8><U8><Name></Name><Val>2</Val></U8><U8><Name></Name><Val>0</Val></U8>
            </Array>
            """;

        var list = RunTools.DisabledStates(labels, states)!;

        Assert.Equal(3, list.Count);
        Assert.Equal("User Input", list[0]!["label"]!.GetValue<string>());
        Assert.Equal(2, list[0]!["disabled"]!.GetValue<int>());
        Assert.Equal(0, list[2]!["disabled"]!.GetValue<int>());
        // an older helper, or a read that failed on its own chain, answers null - never a guess
        Assert.Null(RunTools.DisabledStates(null, states));
        Assert.Null(RunTools.DisabledStates(labels, "<Array><Dimsize>1</Dimsize><U8><Val>2</Val></U8></Array>"));
    }

    [Fact]
    public void A_slimmed_sub_answer_keeps_its_diagram_size()
    {
        // The class test tool slims its generate step; the size is a verdict, not evidence.
        var slim = Json.Slim(new JsonObject
        {
            ["ok"] = true,
            ["steps"] = new JsonArray(),
            ["diagramSize"] = new JsonObject { ["width"] = 800, ["withinBudget"] = true },
        }, keep: false)!;

        Assert.Equal(800, slim["diagramSize"]!["width"]!.GetValue<int>());
        Assert.Null(slim["steps"]);
    }
}
