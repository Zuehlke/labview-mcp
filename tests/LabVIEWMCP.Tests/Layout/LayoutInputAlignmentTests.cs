using LabVIEWMcp.Layout;
using LabVIEWMcp.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace LabVIEWMcp.Tests.Layout;

/// <summary>
/// A control terminal on the left sits level with what its wire feeds, so the wire runs straight.
/// The user's review of 2026-12-01: in Handle ATM Command the five inputs stood 34 px apart in
/// pane order while the case structure's tunnels were 15 px apart, and every wire but the error
/// one bent; in Deposit To File and Prompt For Amount the same (docs/diagram-layout.md 7j).
/// Fixtures: the REAL dumps of those ATM VIs as our layout left them.
/// </summary>
public sealed class LayoutInputAlignmentTests(ITestOutputHelper output)
{
    private static DiagramModel Load(string name) =>
        DiagramModel.Parse(File.ReadAllLines(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout", name)));

    /// <summary>Per wire from a top-level control terminal to ONE other end: the planned height of
    /// the wire at the terminal and at the other end.</summary>
    internal static List<(string Name, int From, int To)> InputWires(DiagramModel model, LayoutPlan plan)
    {
        var d = model.Top;
        int PlannedT(DObject o) => plan.Predicted.TryGetValue(o.Key, out var p) ? p.T : o.Box.T;
        int? EndY(int x, int y, out DObject? owner)
        {
            owner = null;
            foreach (var o in d.Objects)
            {
                if (o.IsControlTerminal && o.Box.L == x && o.Box.T == y)
                {
                    owner = o;
                    return PlannedT(o) + o.Box.H / 2;
                }
                if (o.IsStructure)
                {
                    for (var i = 0; i < o.Tunnels.Count; i++)
                        if (o.Tunnels[i].L == x && o.Tunnels[i].T == y)
                        {
                            owner = o;
                            var t = plan.Tunnels.FirstOrDefault(p => p.ApplyPath == d.ApplyPath && p.Index == o.Index && !p.ShiftRegister && !p.Selector && p.Tunnel == i);
                            return (t is null ? PlannedT(o) + y - o.Box.T : t.Y) + o.Tunnels[i].H / 2;
                        }
                    if (o.Selector is { } s && s.Box.L == x && s.Box.T == y)
                    {
                        owner = o;
                        var t = plan.Tunnels.FirstOrDefault(p => p.ApplyPath == d.ApplyPath && p.Index == o.Index && p.Selector);
                        return (t is null ? PlannedT(o) + y - o.Box.T : t.Y) + s.Box.H / 2;
                    }
                }
                foreach (var t in o.Terms)
                    if (!o.IsStructure && t.Box.L == x && t.Box.T == y)
                    {
                        // a Bundle's cluster input is entered from above: no height to be level with (7s)
                        if (DiagramLayout.IsTopEntered(o, t)) return null;
                        owner = o;
                        return PlannedT(o) + t.Box.T - o.Box.T + t.Box.H / 2;
                    }
            }
            return null;
        }
        var list = new List<(string, int, int)>();
        foreach (var w in d.Wires.Where(w => w.Ends.Count == 2))
        {
            var a = EndY(w.Ends[0].X, w.Ends[0].Y, out var oa);
            var b = EndY(w.Ends[1].X, w.Ends[1].Y, out var ob);
            if (a is null || b is null || oa is null || ob is null) continue;
            if (oa.IsControlTerminal && oa.OwnSource) list.Add((oa.OwnName, a.Value, b.Value));
            else if (ob.IsControlTerminal && ob.OwnSource) list.Add((ob.OwnName, b.Value, a.Value));
        }
        return list;
    }

    /// <summary>Inputs that feed a structure's tunnels run straight: before 2026-12-01 Handle ATM
    /// Command bent 4 of 5, Handle Enter 1 of 2 and Process Samples 3 of 3.</summary>
    [Theory]
    [InlineData("atm-handle-atm-command-ours.txt")]
    [InlineData("atm-handle-enter-ours.txt")]
    [InlineData("process-samples-ours.txt")]
    public void Inputs_into_tunnels_run_straight(string fixture)
    {
        var model = Load(fixture);
        var bent = InputWires(model, DiagramLayout.Plan(model)).Where(w => Math.Abs(w.From - w.To) > 1).ToList();
        foreach (var w in bent) output.WriteLine($"{w.Name}: {w.From} -> {w.To}");
        Assert.Empty(bent);
    }

    /// <summary>Two neighbouring inputs that BOTH fan out to free nodes keep RowGap apart. At
    /// TerminalGap, Verify Session Account's Session in and Account Number, each feeding two nodes
    /// above, stood so close that LabVIEW took their wires back round the terminals: 4 backward
    /// wires against 1, and NI's Clean Up kept (2026-12-01, docs/diagram-layout.md 7j).</summary>
    [Fact]
    public void Two_fanning_inputs_keep_a_row_gap()
    {
        var model = Load("atm-verify-session-account-ours.txt");
        var plan = DiagramLayout.Plan(model);
        Box P(string name) => plan.Predicted[model.Top.Objects.Single(o => o.OwnName == name).Key];
        var gap = P("Account Number").T - P("Session in").B;
        output.WriteLine($"Session in to Account Number: {gap} px");
        Assert.True(gap >= DiagramLayout.RowGap, $"{gap} px between two fanning inputs");
    }

    /// <summary>An input that alone feeds a tunnel or selector runs straight even where the
    /// inputs over it cannot: Build ATM Message's First Name and Last Name go into Concatenate's
    /// terminals 8 px apart, and stacked top down they pushed Message Name 5 px off the case
    /// selector (the user's review, 2026-12-01, docs/diagram-layout.md 7m).</summary>
    [Fact]
    public void An_input_into_a_selector_runs_straight_under_a_tight_pair()
    {
        var model = Load("atm-build-atm-message-ours.txt");
        var wire = InputWires(model, DiagramLayout.Plan(model)).Single(w => w.Name == "Message Name");
        output.WriteLine($"Message Name: {wire.From} -> {wire.To}");
        Assert.InRange(wire.To - wire.From, -1, 1);
    }

    /// <summary>Over every fixture: 45 of 71 input wires bent before 2026-12-01, 24 after (of 74 with Verify Session Account), 25 of 81 with Build ATM Message and Terminate Session. What
    /// is left feeds subVIs, whose terminals stand 6 px apart (docs/diagram-layout.md 7j).</summary>
    [Fact]
    public void Print_bent_inputs_over_all_fixtures()
    {
        int all = 0, bent = 0;
        foreach (var f in Directory.GetFiles(RepoTree.Path("tests", "LabVIEWMCP.Tests", "Fixtures", "layout"), "*.txt").OrderBy(x => x))
        {
            var model = DiagramModel.Parse(File.ReadAllLines(f));
            var plan = DiagramLayout.Plan(model);
            var wires = InputWires(model, plan);
            var b = wires.Where(w => Math.Abs(w.From - w.To) > 1).ToList();
            all += wires.Count;
            bent += b.Count;
            if (b.Count > 0)
                output.WriteLine($"{Path.GetFileName(f)}: {b.Count}/{wires.Count} bent - "
                                 + string.Join(", ", b.Select(w => $"{w.Name} {w.From}->{w.To}")));
        }
        output.WriteLine($"TOTAL {bent}/{all} bent");
        // 26 since 7o: the taller Main Menu frame moved Build ATM Message's case selector, and
        // Message Name keeps its straight wire at the cost of Last Name, into Concatenate
        // 27 of 83 since 7p: DQMH's Close Module, its fixture new then, brings two of its own
        // 28 of 86 since 7s: Start Session's fixture brings its error in, bent before 7s too; a
        // Bundle's cluster input, entered from above, is no longer counted
        // 29 of 90 since 7z: the Logger's Do.vi fixture brings its Log Line Msg, bent before 7z too
        // 30 of 91 since 7ab: Cold_10's DQMH Main fixture brings its Module Admin, 2 px off
        Assert.True(bent <= 30, $"{bent} of {all} input wires bent; 30 of 91 on 2026-12-02");
    }
}
