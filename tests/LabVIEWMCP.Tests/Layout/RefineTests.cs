using LabVIEWMcp.Infra;
using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// Wires running back, crossings nobody needs, bends that could go (the user's review of the Car Wash
/// main VI, 2026-12-22, docs/diagram-layout.md 8z): the heights of a finished plan searched for its
/// wires (<see cref="LayoutPolish"/>), and the wires drawn again together (lvbd_refine.py).
/// </summary>
public sealed class RefineTests(ITestOutputHelper output)
{
    private static LayoutPlan Plan(DiagramModel model, int polish)
    {
        var was = DiagramLayout.Polish;
        DiagramLayout.Polish = polish;
        try { return DiagramLayout.Plan(model); }
        finally { DiagramLayout.Polish = was; }
    }

    private static DiagramModel Load(string name) =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", name)));

    [Fact]
    public async Task The_wires_of_a_diagram_are_drawn_again_together()
    {
        var bundle = PyLabview.Locate();
        if (bundle is null) return;
        var script = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Python", "test_refine.py");
        var run = await PyLabview.RunAsync(bundle, script, [RepoTree.Root], 300, CancellationToken.None);
        Assert.True(run.ExitCode == 0, run.StdErr + run.StdOut);
        Assert.Contains("OK", run.StdErr);
    }

    /// <summary>Only heights change: every column, and the place and size of every structure, are the
    /// plan's own; and the data wires cross no more than before. (A loop made wider for the node before
    /// its stop terminal is a later step, with a test of its own.)</summary>
    [Theory]
    [InlineData("atm-start-session-ours.txt")]
    [InlineData("atm-verify-session-account-ours.txt")]
    [InlineData("layoutcheck-main-2026-12-19.txt")]
    [InlineData("cold10-atm-main-2026-12-19.txt")]
    public void The_height_search_keeps_columns_and_structures(string fixture)
    {
        var model = Load(fixture);
        var (plain, polished) = (Plan(model, 0), PlanWithLane(model, 0));
        var structures = model.Diagrams.Values.SelectMany(d => d.Objects).Where(o => o.IsStructure).Select(o => o.Key).ToHashSet();
        Assert.Equal(plain.Predicted.Keys.Order(), polished.Predicted.Keys.Order());
        foreach (var (key, b) in plain.Predicted)
        {
            var now = polished.Predicted[key];
            Assert.Equal((b.L, b.W, b.H), (now.L, now.W, now.H));
            if (structures.Contains(key)) Assert.Equal(b, now);
        }
        var (before, after) = (DiagramLayout.DataCrossings(model, plain, true), DiagramLayout.DataCrossings(model, polished, true));
        output.WriteLine($"{fixture}: {before} -> {after} crossings, {plain.Predicted.Count(p => polished.Predicted[p.Key] != p.Value)} objects moved");
        Assert.True(after <= before, $"{before} data wires crossed, now {after}");
    }

    /// <summary>The search remembers what wires cost and weighs only the pairs that can meet (2026-12-23). What it
    /// says a change gains is what the whole cost, counted anew, falls by - else something remembered is stale.</summary>
    [Theory]
    [InlineData("car-wash-oo-main-2026-12-22.txt")]
    [InlineData("atm-main-run30-2026-12-22.txt")]
    [InlineData("mp3-synthesize-original.txt")]
    public void What_the_height_search_remembers_is_still_so(string fixture)
    {
        var changes = new List<(double Said, double Is)>();
        LayoutPolish.Audit = (said, @is) => changes.Add((said, @is));
        try { Plan(Load(fixture), 1); }
        finally { LayoutPolish.Audit = null; }
        output.WriteLine($"{fixture}: {changes.Count} changes");
        Assert.True(changes.Count > 10, $"only {changes.Count} changes");
        Assert.All(changes, c => Assert.Equal(c.Is, c.Said, 6));
    }

    /// <summary>What the user marked in the laid-out Car Wash main VI: Start stood over Wash Options and
    /// fed the input under it, and the class constant reached into the queue's row, so the queue went
    /// down, back and up again beside itself. Fixture: that VI's dump, 2026-12-22.</summary>
    [Fact]
    public void References_follow_the_inputs_and_the_queue_runs_straight()
    {
        var model = Load("car-wash-oo-main-2026-12-22.txt");
        var plan = Plan(model, 1);
        Box Ref(string name) => plan.Predicted[model.Top.Objects.Single(o => o.Class == "ControlReferenceConstant" && o.Terms[0].Name == name).Key];
        var (first, second, slider) = (Ref("Wash Options"), Ref("Start"), Ref("Car Position Slider"));
        Assert.True(first.B < second.T && second.B < slider.T, $"{first} / {second} / {slider}");
        Assert.True(first.L == second.L && second.L == slider.L);
        var array = model.Top.Objects.Single(o => o.Class == "BuildArray");
        var input = array.Terms.Where(t => !t.Source).OrderBy(t => t.Box.T).First();
        var pin = plan.Predicted[array.Key].T + input.Box.T - array.Box.T + input.Box.H / 2;
        Assert.Equal(pin, first.T + first.H / 2);

        // the queue: out of Obtain Queue, through its tunnel, no more than 1 px off the row
        var wire = model.Top.Wires.Single(w => w.Ends.Contains((145, 585)));
        var loop = model.Top.Objects.Where(o => o.IsStructure).OrderByDescending(o => o.Box.T).First();
        var at = loop.Tunnels.ToList().FindIndex(t => wire.Ends.Contains((t.L, t.T)));
        var tunnel = plan.Tunnels.Single(t => t.ApplyPath == model.Top.ApplyPath && t.Index == loop.Index && t.Tunnel == at
                                              && !t.ShiftRegister && !t.Selector && !t.Dynamic);
        // the row is the one of the node's own output: how high the loop came out is not the point
        var (obtain, output) = model.Top.Objects.SelectMany(o => o.Terms.Select(t => (o, t)))
            .Single(x => x.t.Source && x.o.Class == "Function" && x.t.Box.Meets(145, 585));
        var row = plan.Predicted[obtain.Key].T + output.Box.T - obtain.Box.T + output.Box.H / 2;
        Assert.InRange(tunnel.Y + 4 - row, -1, 1);
        var constant = plan.Predicted[model.Top.Objects.Single(o => o.Class == "LabVIEWClassConstant").Key];
        Assert.True(constant.B < row - 4, $"{constant} stands in the queue's row");
    }

    /// <summary>An Or 4 px over the loop's bottom, its error wire coming back under it, and an Or 14 px from
    /// the right border, its output going back round to the stop terminal: both wires touched
    /// the border (the user's review, 2026-12-22). The one loop gets taller, the other Or goes left.</summary>
    [Fact]
    public void A_wire_that_runs_back_has_room_between_its_node_and_the_border()
    {
        var model = Load("car-wash-oo-main-2026-12-22.txt");
        var plan = PlanWithLane(model, 0);      // with the lane no wire runs back here any more
        var loops = model.Top.Objects.Where(o => o.Class == "WhileLoop").OrderBy(o => plan.Predicted[o.Key].T).ToList();
        var (producer, consumer) = (loops[0], loops[1]);
        List<Box> Nodes(DObject loop) => loop.Frames[0].Objects.Where(o => o.Class == "Function").Select(o => plan.Predicted[o.Key]).ToList();
        var right = Nodes(producer).Max(b => b.R);
        Assert.InRange(plan.Predicted[producer.Key].R - right, 20, 40);
        var size = plan.Sizes.Single(s => s.DiagramId == consumer.DiagramId && s.Index == consumer.Index);
        Assert.Equal(plan.Predicted[consumer.Key].H, size.Target.H);
        Assert.InRange(plan.Predicted[consumer.Key].B - Nodes(consumer).Max(b => b.B), 20, 40);
    }

    private static LayoutPlan PlanWithLane(DiagramModel model, int lane)
    {
        var was = DiagramLayout.StopFeederLane;
        DiagramLayout.StopFeederLane = lane;
        try { return Plan(model, 1); }
        finally { DiagramLayout.StopFeederLane = was; }
    }

    /// <summary>The Or before the stop terminal stood under the Merge Errors it reads, and the error wire ran
    /// back round it (the review of the ATM main VI, 2026-12-22). The loop gets wider AFTER the search: the
    /// rest of the diagram keeps its arrangement, and what stands right of the loop makes room.</summary>
    [Theory]
    [InlineData("atm-main-run30-2026-12-22.txt")]
    [InlineData("car-wash-oo-main-2026-12-22.txt")]
    public void The_node_before_the_stop_terminal_stands_right_of_what_feeds_it(string fixture)
    {
        var model = Load(fixture);
        var (before, plan) = (PlanWithLane(model, 0), Plan(model, 1));
        var widened = 0;
        foreach (var d in model.Diagrams.Values)
        {
            if (DiagramLayout.StopFeeder(d) is not { } feeder || d.Owner is not { } loop) continue;
            var fed = d.Wires.Where(w => w.Ends.Any(e => feeder.Node.Terms.Any(t => !t.Source && (t.Box.L, t.Box.T) == e))).SelectMany(w => w.Ends).ToHashSet();
            var sources = d.Objects.Where(o => !o.IsStructure && o.Terms.Any(t => t.Source && fed.Contains((t.Box.L, t.Box.T)))).ToList();
            var (or, box) = (plan.Predicted[feeder.Node.Key], plan.Predicted[loop.Key]);
            foreach (var s in sources) Assert.True(plan.Predicted[s.Key].R + DiagramLayout.StopFeederLane <= or.L, $"{s.Key} {plan.Predicted[s.Key]} / {or}");
            var more = box.W - before.Predicted[loop.Key].W;
            if (more == 0) continue;
            widened++;
            // no wire runs back under the node any more, so the loop needs no room for one there
            Assert.Equal(before.Predicted[loop.Key] with { W = box.W, H = box.H }, box);
            Assert.InRange(before.Predicted[loop.Key].H - box.H, 0, 8);
            Assert.Equal(box.W, plan.Sizes.Single(s => s.DiagramId == loop.DiagramId && s.Index == loop.Index).Target.W);
            var stop = plan.Predicted[d.Objects.Single(o => o.IsLoopTerminal && !o.OwnSource).Key];
            Assert.True(or.R < stop.L && stop.R < box.R);
            var home = model.Diagrams[loop.DiagramId];
            foreach (var t in plan.Tunnels.Where(t => t.ApplyPath == home.ApplyPath && t.Index == loop.Index && t.X > box.L + box.W / 2))
                Assert.InRange(t.X, box.R - 16, box.R);
            foreach (var o in home.Objects.Where(o => o != loop && !o.IsDecoration && plan.Predicted.ContainsKey(o.Key)))
            {
                Assert.False(plan.Predicted[o.Key].Overlaps(box, 0), $"{o.Key} lies on the loop");
                Assert.InRange(plan.Predicted[o.Key].L - before.Predicted[o.Key].L, 0, more);
            }
        }
        Assert.Equal(1, widened);
    }

    /// <summary>The Or of the producer loop stood in the row of the queue's tunnel on the loop's right border (cold
    /// build 31 of the ATM, 2026-12-22): the queue ran behind the Event Structure and the Or, and
    /// the Or's own wire shut the way round. Its loop holds two objects only.</summary>
    [Theory]
    [InlineData("atm-main-run30-2026-12-22.txt")]
    [InlineData("atm-main-run31-2026-12-22.txt")]
    public void The_node_before_the_stop_terminal_stands_in_no_row_of_a_port(string fixture)
    {
        var model = Load(fixture);
        var (before, plan) = (PlanWithLane(model, 0), Plan(model, 1));
        var moved = 0;
        foreach (var d in model.Diagrams.Values)
        {
            if (DiagramLayout.StopFeeder(d, any: true) is not { } feeder || d.Owner is not { } loop) continue;
            var home = model.Diagrams[loop.DiagramId];
            int Near(LayoutPlan p)
            {
                var (or, box) = (p.Predicted[feeder.Node.Key], p.Predicted[loop.Key]);
                return p.Tunnels.Where(t => t.ApplyPath == home.ApplyPath && t.Index == loop.Index && t.X > box.L + box.W / 2)
                    .Select(t => t.Y + (LayoutPolish.OldPort(loop, t)?.H ?? 0) / 2).Min(y => Math.Max(or.T - y, y - or.B));
            }
            output.WriteLine($"{feeder.Node.Key}: {Near(before)} -> {Near(plan)} px");
            Assert.True(Near(plan) >= 4, $"{feeder.Node.Key} stands {Near(plan)} px from a port's row");
            if (Near(before) < 0) moved++;
        }
        Assert.Equal(1, moved);
    }

    /// <summary>`Card Simulator` over its reference was wider than the reference, and the lanes before the
    /// loop lay on the name's end (the ATM main VI, 2026-12-22): it stands further left.</summary>
    [Fact]
    public void A_references_name_ends_before_the_lanes_of_the_loop()
    {
        var model = Load("atm-main-run30-2026-12-22.txt");
        var plan = Plan(model, 1);
        var reference = model.Top.Objects.Single(o => o.Class == "ControlReferenceConstant" && o.Terms[0].Name == "Card Simulator");
        var name = plan.Predicted[reference.Key].L - reference.Overhang.L + reference.Box.W + reference.Overhang.L + reference.Overhang.R;
        var loop = model.Top.Objects.Where(o => o.IsStructure).Min(o => plan.Predicted[o.Key].L);
        Assert.True(loop - name >= 24, $"{loop - name} px for the lanes");
    }

    /// <summary>The class wire into the Bundle By Name of `Handle ATM Command` had 6 px between the message
    /// and the constant under it (2026-12-22): the constants under the cluster input make room.</summary>
    [Fact]
    public void The_cluster_of_a_bundle_has_a_lane_between_the_constants()
    {
        var model = Load("atm-handle-command-2026-12-22.txt");
        var plan = Plan(model, 1);
        var frame = model.Diagrams.Values.Single(d => d.Objects.Any(o => o.Class == "StringConstant" && o.Box.H == 60));
        var bundle = frame.Objects.Single(o => o.Class == "NamedBundler");
        var pin = plan.Predicted[bundle.Key].T + bundle.Box.H / 2;
        var constants = frame.Objects.Where(o => o.IsConstant).Select(o => plan.Predicted[o.Key]).OrderBy(b => b.T).ToList();
        var message = constants.Single(b => b.H == 60);
        var under = constants.Where(b => b.T >= message.B).ToList();
        Assert.Equal(6, under.Count);
        Assert.True(under[0].T - message.B >= 10, $"{message} / {under[0]}, pin {pin}");
        Assert.True(under.Zip(under.Skip(1)).All(p => p.First.B <= p.Second.T));
        Assert.True(under[^1].B + 12 <= plan.Predicted[frame.Owner!.Key].B);
    }

    /// <summary>A shift register 8 px under a 9 px tunnel: a wire that ends on it was taken for the
    /// tunnel's, because its corner lies in the tunnel's box (the Car Wash main VI's class constant).</summary>
    [Fact]
    public void A_wire_end_belongs_to_the_port_whose_corner_it_is()
    {
        var tunnel = new Box(288, 562, 9, 9);
        var register = new Box(288, 570, 16, 12);
        Assert.True(register.Meets(288, 570));
        Assert.False(tunnel.Meets(288, 570));
        Assert.True(tunnel.Contains(288, 570, 1));      // what was asked before
    }

    /// <summary>NO WIRE ON ANOTHER (the user's rule of 2026-12-22), what the plan has to do for it: a terminal
    /// does not stand in the row of a port's wire that passes it. The loop gets taller for that.</summary>
    [Fact]
    public void A_terminal_leaves_the_row_of_a_wire_that_passes_it()
    {
        var model = Load("sprinkler-main-2026-12-22.txt");
        var plan = Plan(model, 1);
        var loop = model.Top.Objects.Single(o => o.Class == "WhileLoop");
        var array = plan.Predicted[loop.Frames[0].Objects.Single(o => o.IsControlTerminal && o.OwnName == "Zone Setup Array").Key];
        var rows = plan.Tunnels.Where(t => t.ApplyPath == model.Top.ApplyPath && t.Index == loop.Index && t.ShiftRegister).Select(t => t.Y + 6).ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, y => Assert.False(y > array.T - 6 && y < array.B + 6, $"row {y}, terminal {array.T}-{array.B}"));
        Assert.True(array.B < plan.Predicted[loop.Key].B - 12);
    }

    /// <summary>Nor in the row of an input right behind it, where the two wires met.</summary>
    [Fact]
    public void A_terminal_leaves_the_row_of_an_input_right_behind_it()
    {
        var model = Load("decide-next-state-2026-12-22.txt");
        var plan = Plan(model, 1);
        var array = plan.Predicted[model.Top.Objects.Single(o => o.IsControlTerminal && o.OwnName == "Zone Setup Array").Key];
        var node = model.Top.Objects.Single(o => o.Index == 13);
        var box = plan.Predicted[node.Key];
        Assert.InRange(box.L - array.R, 0, 20);
        foreach (var t in node.Terms.Where(t => t.Box.L == node.Box.L))
            Assert.True(Math.Abs(box.T + t.Box.T - node.Box.T + t.Box.H / 2 - (array.T + array.H / 2)) >= 4, $"{t.Box} beside {array}");
    }

    /// <summary>Nor in the row of an output of a node close before it: that wire had no room to turn, and ran on
    /// BEHIND the constant and two more nodes (a test VI of the ATM cold build 32).</summary>
    [Fact]
    public void A_constant_leaves_the_row_of_a_node_close_before_it()
    {
        var model = Load("test-read-write-accounts-2026-12-22.txt");
        LayoutPlan plan;
        DiagramLayout.AssertColumn = 0;          // with it the constant stands elsewhere, before its assertion
        try { plan = Plan(model, 1); }
        finally { DiagramLayout.AssertColumn = 1; }
        var frame = model.Top.Objects.Single(o => o.Class == "ForLoop").Frames[0];
        var node = frame.Objects.Single(o => o.Index == 23);
        var constant = plan.Predicted[frame.Objects.Single(o => o.Index == 28).Key];
        var box = plan.Predicted[node.Key];
        Assert.True(constant.L - box.R is >= 0 and < 20, $"{constant} behind {box}");
        var expected = node.Terms.Where(t => t.Box.R >= node.Box.R - 2).Max(t => box.T + t.Box.T - node.Box.T + t.Box.H / 2);
        Assert.True(expected >= constant.B + 6, $"row {expected}, constant {constant.T}-{constant.B}");
    }

    /// <summary>The five assertions of a test stand one under another, each with its label's Concatenate Strings
    /// just before it (the user's review of 2026-12-22: they stood in four columns).</summary>
    [Fact]
    public void The_assertions_of_a_test_stand_in_one_column()
    {
        var model = Load("test-read-write-accounts-2026-12-22.txt");
        var plan = Plan(model, 1);
        var frame = model.Top.Objects.Single(o => o.Class == "ForLoop").Frames[0];
        var asserts = frame.Objects.Where(o => o.Terms.Any(t => t.Name == "Expected") && o.Terms.Any(t => t.Name == "Actual")
                                               && o.Class == "SubVI").Select(o => plan.Predicted[o.Key]).OrderBy(b => b.T).ToList();
        Assert.Equal(5, asserts.Count);
        Assert.Single(asserts.Select(b => b.L).Distinct());
        Assert.All(asserts.Zip(asserts.Skip(1)), p => Assert.True(p.Second.T >= p.First.B, $"{p.First} over {p.Second}"));
        // what makes the labels: the five two-input growable functions before the column
        var labels = frame.Objects.Where(o => o.Class == "Bundler" && o.Terms.Count == 3).Select(o => plan.Predicted[o.Key]).ToList();
        Assert.Equal(5, labels.Count(b => b.R < asserts[0].L && asserts[0].L - b.R <= 80));
        Assert.All(plan.Predicted.Values.Where(b => b.L > asserts[0].L && b.T > plan.Predicted[model.Top.Objects.Single(o => o.Class == "ForLoop").Key].T),
                   b => Assert.True(b.L >= asserts[0].R));
    }

    /// <summary>Beside a loop too: moved up to it one by one, the two assertions there stood 60 px apart
    /// (ATM run 33, 2026-12-22).</summary>
    [Fact]
    public void The_assertions_beside_a_loop_stand_in_one_column()
    {
        var model = Load("test-read-accounts-2026-12-22.txt");
        var plan = Plan(model, 1);
        var asserts = model.Top.Objects.Where(o => o.Class == "SubVI" && o.Terms.Any(t => t.Name == "Expected"))
            .Select(o => plan.Predicted[o.Key]).ToList();
        Assert.Equal(2, asserts.Count);
        Assert.Equal(asserts[0].L, asserts[1].L);
    }

    /// <summary>Where another node takes the place before the assertion, its label goes over that node,
    /// not to the far left of the frame ("- message", 190 px off; ATM run 33, 2026-12-22).</summary>
    [Fact]
    public void An_assertions_label_stays_in_its_column_where_its_place_is_taken()
    {
        var model = Load("test-session-login-2026-12-22.txt");
        var plan = Plan(model, 1);
        var frame = model.Top.Objects.Single(o => o.Class == "ForLoop").Frames[0];
        var left = frame.Objects.Where(o => o.Class == "SubVI" && o.Terms.Any(t => t.Name == "Expected")).Select(o => plan.Predicted[o.Key].L).Distinct().Single();
        var labels = frame.Objects.Where(o => o.Class == "Bundler" && o.Terms.Count == 3).Select(o => plan.Predicted[o.Key]).ToList();
        Assert.Equal(4, labels.Count);
        Assert.All(labels, b => Assert.True(b.R < left && left - b.R <= 80, $"{b} before {left}"));
        // and its text just before it: "- message" stood 207 px left of its Concatenate Strings
        var texts = frame.Objects.Where(o => o.IsConstant).Select(o => plan.Predicted[o.Key]).ToList();
        Assert.All(labels, b => Assert.Contains(texts, t => t.R <= b.L && b.L - t.R <= 40 && t.B > b.T - 30 && t.T < b.B + 30));
    }

    /// <summary>Two error ports on one border, a tunnel and a shift register: the register stands on both
    /// borders, was put on the error rail for the right one alone and came down on the tunnel.</summary>
    [Fact]
    public void A_shift_register_does_not_stand_on_an_error_tunnel()
    {
        var model = Load("car-wash-indicators-test-2026-12-22.txt");
        var loop = model.Top.Objects.Single(o => o.Class == "ForLoop");
        foreach (var polish in new[] { 0, 1 })
        {
            var plan = Plan(model, polish);
            var ports = plan.Tunnels.Where(t => t.ApplyPath == model.Top.ApplyPath && t.Index == loop.Index).ToList();
            var register = ports.Single(t => t.ShiftRegister);
            foreach (var t in ports.Where(t => !t.ShiftRegister))
                Assert.True(t.Y + 9 <= register.Y || t.Y >= register.Y + 12, $"tunnel {t.Y}, register {register.Y}");
        }
    }

    /// <summary>With the names beside their terminals the consumer's code needed less height, its error row came
    /// up, and six ports over it stood on one spot.</summary>
    [Fact]
    public void The_ports_over_the_error_row_have_room_each()
    {
        var model = Load("car-wash-oo-names-beside-2026-12-22.txt");
        foreach (var polish in new[] { 0, 1 })
        {
            var plan = Plan(model, polish);
            foreach (var loop in model.Top.Objects.Where(o => o.Class == "WhileLoop"))
            {
                var ports = plan.Tunnels.Where(t => t.ApplyPath == model.Top.ApplyPath && t.Index == loop.Index).ToList();
                var middle = plan.Predicted[loop.Key].L + 40;
                // a shift register stands on both borders
                foreach (var side in new[] { true, false })
                {
                    var rows = ports.Where(t => t.ShiftRegister || t.X < middle == side).Select(t => t.Y).Order().ToList();
                    foreach (var (a, b) in rows.Zip(rows.Skip(1))) Assert.True(b - a >= 9, $"ports at {string.Join(", ", rows)}");
                }
            }
        }
    }

    /// <summary>A name right of its indicator ends before the wires that go down to the node behind.</summary>
    [Fact]
    public void A_column_of_indicators_goes_left_of_the_wires_that_pass_its_names()
    {
        var model = Load("car-wash-oo-names-beside-2026-12-22.txt");
        var (plain, plan) = (Plan(model, 0), Plan(model, 1));
        var all = model.Diagrams.Values.SelectMany(d => d.Objects).Where(o => o.IsControlTerminal).ToList();
        var column = new[] { "Car Wash Indicators", "Elapsed Time", "Wash Entry" }.Select(n => all.Single(o => o.OwnName == n)).ToList();
        var left = Assert.Single(column.Select(o => plan.Predicted[o.Key].L).Distinct());
        Assert.True(left < plain.Predicted[column[0].Key].L, "it stayed");
        foreach (var o in column)
            Assert.Contains(plan.Moves, m => m.DiagramId == o.DiagramId && m.Index == o.Index && m.X == left);
    }
}
