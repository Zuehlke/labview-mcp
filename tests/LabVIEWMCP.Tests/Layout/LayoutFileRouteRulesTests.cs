using LabVIEWMcp.Infra;
using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// The planner rules of 2026-12-04 (docs/diagram-layout.md 8c), each from the user's review of
/// the ATM test project laid out through the file, and the reader that takes a diagram from the
/// file (8a). Fixtures: the REAL dump of Cold_10's ATM main VI before any layout, and
/// `Verify Account In File.vi` of the same project as pylabview extracted it.
/// </summary>
public sealed class LayoutFileRouteRulesTests(ITestOutputHelper output)
{
    private static string Fixture(params string[] parts) =>
        RepoTree.Path(["tests", "LabVIEWMCP.Tests", "Fixtures", "layout", .. parts]);

    private static DiagramModel Load(string name) => DiagramModel.Parse(File.ReadAllLines(Fixture(name)));

    /// <summary>Two of the references of the ATM's main VI stood inside the diagram, at the height
    /// of the tunnels they feed, the others at the edge. The four that feed the loops stand in ONE
    /// column at the left edge (at x 30 and 38 without the rule).</summary>
    [Fact]
    public void Control_references_stand_in_one_column_at_the_left_edge()
    {
        var model = Load("cold10-atm-main-original.txt");
        var plan = DiagramLayout.Plan(model);
        var left = model.Top.Objects.Where(o => !o.IsText && plan.Predicted.ContainsKey(o.Key)).Min(o => plan.Predicted[o.Key].L);
        var refs = model.Top.Objects.Where(o => o.Class == "ControlReferenceConstant").Select(o => plan.Predicted[o.Key]).ToList();
        output.WriteLine($"left edge {left}, references at {string.Join(", ", refs.Select(b => b.L))}");
        Assert.True(refs.Count(b => b.L == left) >= 4, $"references at {string.Join(", ", refs.Select(b => b.L))}, the edge is {left}");
    }

    /// <summary>The Queue Element constant stood 110 px left of and 120 px under its Obtain Queue.
    /// A constant far from the one node it feeds goes just before it, level with the input. Since the
    /// producer stands on top (2026-12-19) the test runs on the real dump of that day: the tool views
    /// the old cluster constant as an icon before it plans (8s), and the older dump, without that,
    /// put the 20 x 40 constant level with the producer's tunnel instead.</summary>
    [Fact]
    public void A_constant_far_from_its_node_goes_just_before_it()
    {
        var plan = DiagramLayout.Plan(Load("cold10-atm-main-2026-12-19.txt"));
        var constant = plan.Predicted["0#30"];
        var node = plan.Predicted["0#20"];
        output.WriteLine($"constant {constant}, node {node}");
        Assert.True(constant.R <= node.L && node.L - constant.R <= 40, $"the constant ends at {constant.R}, the node starts at {node.L}");
        Assert.True(constant.T < node.B && constant.B > node.T, $"the constant at {constant.T}..{constant.B} is not beside the node at {node.T}..{node.B}");
    }

    /// <summary>Start Module has no inputs and feeds Init Session. While the diagram was arranged
    /// another node had the place before Init Session, it went 16 px under it, and its error wire
    /// kept a step after that node had moved away. Asked again at the end, it stands level.</summary>
    [Fact]
    public void A_node_fed_by_nothing_stands_level_with_the_node_it_feeds()
    {
        var plan = DiagramLayout.Plan(Load("cold10-atm-main-original.txt"));
        var source = plan.Predicted["0#19"];
        var consumer = plan.Predicted["0#12"];
        output.WriteLine($"source {source}, consumer {consumer}");
        Assert.Equal(consumer.T, source.T);
        Assert.True(source.R <= consumer.L, $"the source ends at {source.R}, its consumer starts at {consumer.L}");
    }

    /// <summary>Init Session stood 10 px before the two loops and seven wires went round it in
    /// that strip. What is wired to a wall of structures keeps the room its wires turn in.</summary>
    [Fact]
    public void A_node_before_a_wall_of_structures_keeps_room_for_the_wires()
    {
        var model = Load("cold10-atm-main-original.txt");
        var plan = DiagramLayout.Plan(model);
        var node = plan.Predicted["0#12"];
        var loops = model.Top.Objects.Where(o => o.Class == "WhileLoop").Select(o => plan.Predicted[o.Key]).ToList();
        output.WriteLine($"node ends at {node.R}, loops start at {string.Join(", ", loops.Select(b => b.L))}");
        Assert.Equal(2, loops.Count);
        Assert.All(loops, l => Assert.True(l.L - node.R >= 28, $"{l.L - node.R} px between the node and a loop"));
    }

    /// <summary>In Verify Account In File the Account Number terminal stood level with Read File,
    /// which takes Accounts File: its wire went down, under the node and across the error wire
    /// twice. Two input terminals in a column change places where the lower one's wire is shut in.</summary>
    [Fact]
    public void Two_input_terminals_change_places_where_a_wire_is_shut_in()
    {
        var model = Load("cold10-verify-account-in-file-from-file.txt");
        var plan = DiagramLayout.Plan(model);
        Box Of(string name) => plan.Predicted[model.Top.Objects.Single(o => o.IsControlTerminal && o.OwnName == name).Key];
        var number = Of("Account Number");
        var file = Of("Accounts File");
        var error = Of("error in");
        output.WriteLine($"Account Number {number}, Accounts File {file}, error in {error}");
        Assert.Equal(file.L, number.L);
        Assert.True(number.B <= file.T, $"Account Number at {number.T} stands under Accounts File at {file.T}");
        Assert.True(file.B <= error.T, $"Accounts File at {file.T} stands under error in at {error.T}");
    }

    /// <summary>The diagram read from the FILE: lvbd_file_dump.py answers, for the block-diagram
    /// heap of a pylabview extract, the lines DiagramModel.Parse reads - with no LabVIEW. Names and
    /// direction of the terminals come from the front-panel heap beside it. SKIPS where the
    /// bundled interpreter is missing.</summary>
    [Fact]
    public async Task The_file_dump_answers_the_lines_the_engine_reads()
    {
        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        var script = Path.Combine(RepoTree.Root, "scripts", "lvbd_file_dump.py");
        var target = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "filedump-test-" + Path.GetRandomFileName() + ".txt");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        try
        {
            var run = await PyLabview.RunAsync(bundle, script,
                [Fixture("file-route", "verify-account-in-file-extract", "va_BDHb.xml"), target], 120, CancellationToken.None);
            Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);

            var lines = File.ReadAllLines(target);
            Assert.Equal(File.ReadAllLines(Fixture("cold10-verify-account-in-file-from-file.txt")), lines);
            var model = DiagramModel.Parse(lines);
            Assert.Equal(11, model.Top.Objects.Count);
            Assert.Equal(3, model.Top.Objects.Count(o => o.IsControlTerminal && o.OwnSource));
            Assert.Equal(4, model.Top.Objects.Count(o => o.IsControlTerminal && !o.OwnSource));
            Assert.Equal(10, lines.Count(l => l.StartsWith("W|")));
        }
        finally
        {
            try { File.Delete(target); } catch { /* best effort */ }
        }
    }
}
