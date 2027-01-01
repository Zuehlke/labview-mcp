namespace LabVIEWMcp.Layout;

/// <summary>Late: applied after the structures' sizes - a While Loop's own terminals, which LabVIEW
/// repositions itself when Frame Size shrinks the loop.</summary>
internal sealed record LayoutMove(string DiagramId, string ApplyPath, int Index, int X, int Y, int Depth, string Class,
                                  bool Late = false);
internal sealed record LayoutSize(string DiagramId, string ApplyPath, int Index, int FrameW, int FrameH, int Depth, Box Target);
internal sealed record LayoutCommentSize(string Text, int W, int H);
internal sealed record LayoutTunnel(string ApplyPath, int Index, int Tunnel, int X, int Y, bool ShiftRegister,
                                    bool Selector = false, bool Dynamic = false);

/// <summary>What lvbd_layout_apply is handed, plus the geometry the engine expects afterwards.</summary>
internal sealed class LayoutPlan
{
    public List<LayoutMove> Moves { get; } = [];
    public List<LayoutSize> Sizes { get; } = [];
    public List<LayoutTunnel> Tunnels { get; } = [];
    public List<string> WireDiagrams { get; } = [];
    /// <summary>Comments to fit to their text before anything moves, "path;index": their text
    /// did not fit the box, and LabVIEW clipped it in silence.</summary>
    public List<string> SizeToText { get; } = [];
    public List<string> Notes { get; } = [];
    /// <summary>Top-level comments given another size, wrapped anew (docs/diagram-layout.md 7z):
    /// the router writes it into the saved VI, found by its text.</summary>
    public List<LayoutCommentSize> CommentSizes { get; } = [];
    /// <summary>Where every moved object is expected to end up, by <see cref="DObject.Key"/>.</summary>
    public Dictionary<string, Box> Predicted { get; } = new(StringComparer.Ordinal);
    /// <summary>The expected outline of the top-level diagram's contents.</summary>
    public Box PredictedTop { get; set; }
    /// <summary>Structures the engine laid out INSIDE, and those it moved as a whole.</summary>
    public int StructuresArranged { get; set; }
    public List<string> StructuresKeptAsTheyAre { get; } = [];
}

/// <summary>
/// Our replacement for LabVIEW's Clean Up Diagram: a layered left-to-right layout per diagram,
/// innermost diagrams first, with the error chain as one straight rail along the bottom.
///
/// WHY NOT NI's CLEAN UP. Measured 2026-10-16 on a DQMH Main.vi: BD.CleanUp took the top-level
/// diagram from 1344 x 805 to 3805 x 1692 px, made every frame of a case structure as wide as its
/// widest frame, detached comments from their nodes and put kinks into the error wire. It lays the
/// whole diagram out as one data flow and knows nothing of the shape a person gave it.
///
/// THE RULES, each one something a LabVIEW developer reads at a glance:
/// - columns follow data flow (longest path from the sources); a constant is not a column of its
///   own but hangs on the node it feeds, left of the terminal it feeds;
/// - the error chain is a RAIL: every node on it sits so its error terminal is on one y, at the
///   bottom of the diagram, and everything else stacks above it;
/// - parallel structures in one column stack vertically (DQMH's two loops);
/// - on the top level, controls go to the first column and indicators to the last;
/// - a comment moves with the object it describes, measured from the edge it sat beside;
/// - a structure is sized to its contents through Frame Size, the frames of a case aligned on one
///   rail so their shared tunnels can be straight.
/// Structures of a kind the engine has not been measured on (flat and stacked sequences, timed
/// loops, in-place element, disable) are moved as a whole and their insides left as they are.
/// </summary>
internal static class DiagramLayout
{
    // the user's review of 2026-10-16: "in X and in Y a little more room - it looks very squeezed".
    // Before it: 28, 14, 12 and 2 px, and every structure's inset 8 px tighter (6 at the top).
    // Then 40, 24, 18, WireLane 6; the user's two reviews of 2026-10-18 found that too large (the
    // goal named: about 1600 x 950 for DQMH's Main.vi). Now the tightest the tests allow - RowGap
    // below 18 put constants into wire runs - with each structure's side inset 4 px tighter: Main.vi
    // planned 2224 x 1176 then and 1752 x 1044 now (docs/diagram-layout.md, "The spacing")
    public static int ColumnGap = 28;
    public static int RowGap = 18;
    public static int ConstantGap = 10;
    /// <summary>Between constants stacked on one node, and between ports on one border: the same
    /// gap, so a constant stays level with the port it feeds.</summary>
    public static int StackGap = 6;
    /// <summary>Between two control terminals stacked in one column, and so the pitch of the
    /// tunnels they feed: at RowGap the five inputs of Handle ATM Command stood 34 px apart while
    /// the case structure's tunnels were 15 px apart, and every wire but the error one bent
    /// (the user's review, 2026-12-01, docs/diagram-layout.md 7j).</summary>
    public static int TerminalGap = 8;
    public static int LabelGap = 8;
    public const int AnchorReach = 220;
    /// <summary>How much higher a free room must be before a free note inside the code moves up
    /// into it (7ac): less is a shuffle, not a better place.</summary>
    public const int NoteRise = 100;
    /// <summary>A comment further than this from every node, or wider than NoteWidth, describes
    /// the diagram rather than one node: it goes to the top of the diagram as a note, the way a
    /// DQMH template carries its #CodeNeeded texts above the code of a frame.</summary>
    public const int AnchorDistance = 40;
    public const int NoteWidth = 300;
    /// <summary>Inside a frame, a comment this tall (three lines and more) is the frame's own note -
    /// a DQMH #CodeNeeded block - not a label for one node. It goes to the top of the frame.</summary>
    public const int FrameNoteHeight = 40;
    /// <summary>A subdiagram label keeps its height when its structure narrows and CLIPS its text
    /// (measured 2026-10-16: a 304 px label in a case made 142 wide showed two of its three lines).
    /// The dump does not carry the text, so a structure is kept as wide as its label up to this.</summary>
    public const int SubdiagramLabelKeep = 320;
    /// <summary>What a subdiagram label needs beyond its text, and the widest a structure grows
    /// for one whose text the dump read.</summary>
    public const int LabelTextPad = 24;
    public const int SubdiagramLabelMax = 600;
    /// <summary>How much wider than its selector label a Case, Event or Disable Structure stays:
    /// LabVIEW centres the label at ceil((W - w) / 2) - 6, at least 8, with its arrows beside it.
    /// No structure of 264 measured in vi.lib and NI's examples was narrower than its label + 27
    /// (2026-12-14); sized to its contents alone, our layout made a case 60 px wide under a 62 px
    /// "Ethernet" label, and an Event Structure's label hung outside it (issue #238).</summary>
    public const int SelectorLabelSpare = 28;
    /// <summary>Extra inset where a structure inside sits against the border: room for a wire
    /// between its ports and ours to run up or down.</summary>
    public static int Lane = 8;
    /// <summary>How far a constant hanging left of a node stays off the row of an input a wire feeds.</summary>
    public static int WireClear = 6;
    /// <summary>Extra width a gap between columns gets per wire crossing it beyond the second.</summary>
    public static int WireLane = 2;
    public static int ChannelPitch = 8;
    /// <summary>How far a constant may rise above its terminal to let its node move left. With no
    /// limit, an ATM test's expected value rose 150 px and wired down past four assertions; over
    /// the 45 VIs of that project 120 px cost 3 % of the mean width.</summary>
    public const int MaxLift = 120;
    /// <summary>Half the height a wire's run keeps clear of nodes and constants.</summary>
    public static int Corridor = 5;
    /// <summary>How far apart the wires run that pass a column along the rail: closer, two wires
    /// read as one (the user's review of 2026-12-01, docs/diagram-layout.md 7r).</summary>
    public static int PassLane = 12;
    /// <summary>How far a terminal into a Bundle's cluster input rises over what stands in its run (7s).</summary>
    public const int MaxRunLift = 40;
    /// <summary>How much less two neighbours' wires must climb for them to change places, where
    /// they cross as many data wires (7v).</summary>
    public const int SwapGain = 16;
    /// <summary>The tallest node that changes places with its neighbour (7v).</summary>
    public const int SwapMaxH = 40;
    /// <summary>What a comment's box holds beside its text, left and right together (7z).</summary>
    public const int CommentPadW = 8;

    private static readonly HashSet<string> Arrangeable = new(StringComparer.Ordinal)
        { "WhileLoop", "ForLoop", "CaseStructure", "EventStructure", "DisableStructure" };

    /// <summary>Insets from a structure's outer edge to where its contents may start, in px:
    /// left, top, right, bottom. A loop's bottom keeps room for i and the stop terminal.</summary>
    /// <summary>A structure's border and the room inside it. The bottom keeps the rail's wires off
    /// the border: at 16 px the error rail of a case or event frame ran 14 px over it, the nodes
    /// on it 10 px (the user's rule of 2026-12-02, docs/diagram-layout.md 7u). Loops had room
    /// for their iteration terminal already.</summary>
    /// <summary>An Event Structure's border: its contRect lies 8 px inside its bounds on every side
    /// (LabVIEW's save; the composer wrote 6 until 2026-12-14).</summary>
    private const int EventFrameInset = 8;

    private static (int L, int T, int R, int B) Insets(string cls) => cls switch
    {
        "WhileLoop" => (18, 17, 18, 36),
        "ForLoop" => (24, 25, 18, 36),
        "CaseStructure" or "DisableStructure" => (16, 25, 16, 24),
        "EventStructure" => (16, 29, 16, 24),
        _ => (16, 23, 16, 24),
    };

    private sealed class Arrangement
    {
        public Dictionary<DObject, (int X, int Y)> Pos { get; } = [];
        public int W { get; set; }
        public int H { get; set; }
        public int? Rail { get; set; }
        /// <summary>Objects placed in the FRAME's coordinates rather than the content's: when the
        /// content moves down to the structure's shared rail, these stay where they are.</summary>
        public HashSet<DObject> Pinned { get; } = [];
        /// <summary>A frame's notes, placed by <see cref="Shape"/> once every frame's size is known:
        /// into room the frame has, where it has any.</summary>
        public List<DObject> Notes { get; } = [];
        /// <summary>Ports of the structures in this diagram moved by this arrangement - a case
        /// selector to a height its wire reaches (<see cref="FreeSelectors"/>). Kept here, not on
        /// the shared shape, because a variant that is not chosen must not move them.</summary>
        public Dictionary<Port, int> PortY { get; } = [];
        /// <summary>Data wires crossing, and wires running from right to left, in this diagram.</summary>
        public int Crossings { get; set; }
        public int Backward { get; set; }
    }

    /// <summary>A tunnel or a left shift register on a structure's border, and the y of its middle
    /// relative to the structure's top once the structure is laid out.</summary>
    private sealed class Port
    {
        public bool ShiftRegister;
        /// <summary>What a stacked register's further left terminals take under the first.</summary>
        public int Below;
        public bool Selector;
        /// <summary>An event structure's dynamic event terminal; Index 0 left, 1 right.</summary>
        public bool Dynamic;
        public bool Error;
        /// <summary>The y the inside wire asks for, before the rail or the spread decide.</summary>
        public int? Inner;
        /// <summary>The node outside that the port's wire runs to, and where on it.</summary>
        public DObject? OuterNode;
        public int OuterOffset;
        public int Index;
        public Box Old;
        public bool Left;
        public int RelY;
        /// <summary>The height the port's slot on the border needs: its own, or the constant's
        /// outside that feeds it, so the constants in front of a border stack with straight wires.</summary>
        public int Room;
    }

    private sealed class StructShape
    {
        public int W, H;
        public int? Rail;                 // y of the rail from the structure's top, when it has one
        public int Top;                   // where frame contents start (inset + label)
        public int PortTop;               // where ports may start on the side borders: room
                                          // added for them goes between this and Top
        public int Left;
        /// <summary>Per frame, how far right of <see cref="Left"/> its contents start: an event
        /// frame's code begins right of its own data node.</summary>
        public Dictionary<Diagram, int> FrameDx { get; } = [];
        public Dictionary<Diagram, (Arrangement A, int Dy)> Frames { get; } = [];
        public List<Port> Ports { get; } = [];
        /// <summary>Tunnels on the TOP border, with the x of their left edge from the structure's
        /// left (<see cref="TopTunnels"/>).</summary>
        public List<(int Index, Box Old, int RelX)> TopPorts { get; } = [];
        public bool Opaque;
    }

    private sealed class Context(DiagramModel model, LayoutPlan plan, bool bands)
    {
        public bool Bands { get; } = bands;
        public DiagramModel Model { get; } = model;
        public LayoutPlan Plan { get; } = plan;
        public Dictionary<DObject, StructShape> Shapes { get; } = [];
        /// <summary>Parallel loops by the CONVENTION, not by where the author drew them: the top
        /// and bottom each one would have with a producer above the rest (<see cref="StackOrder"/>).</summary>
        public Dictionary<DObject, (int T, int B)> StackY { get; } = [];
        public int Top(DObject n) => StackY.TryGetValue(n, out var v) ? v.T : n.Box.T;
        public int Bottom(DObject n) => StackY.TryGetValue(n, out var v) ? v.B : n.Box.B;
        public Dictionary<DObject, Box> Final { get; } = [];
        /// <summary>Comments placed at another size than they had (7z).</summary>
        public Dictionary<DObject, (int W, int H)> TextSizes { get; } = [];
        public bool NoBalance { get; set; }
        /// <summary>Every parallel structure of the top level shares a column, not While Loops alone
        /// (<see cref="Plan"/>'s second try).</summary>
        public bool StackStructures { get; init; }
        /// <summary>Room kept over or under a structure for a wire that has to pass it
        /// (<see cref="BypassLane"/>): part of its extent from then on, so every later pass keeps it.</summary>
        public Dictionary<DObject, (int Top, int Bottom)> Lane { get; } = [];
        /// <summary>Set while a variant is arranged that hangs nodes UNDER the rail where the
        /// terminal they feed is under it (<see cref="Variants"/>).</summary>
        public bool BelowRail { get; set; }
        /// <summary>Set while a variant is arranged that sets the nodes of a column feeding one node
        /// on the rail side by side, each level with its terminal, rather than stacked.</summary>
        public bool Diagonal { get; set; }
        /// <summary>How hard a variant evens out its columns: 0 as always, 1 and 2 reach further and
        /// open more new columns, control terminals included - flatter and wider.</summary>
        public int Flat { get; set; }
        public Dictionary<Diagram, List<Variant>> VariantCache { get; } = [];
        /// <summary>Per structure, the shapes its frames can take together, narrowest first, none
        /// both wider and taller than another (<see cref="JointFrames"/>).</summary>
        public Dictionary<DObject, List<(int W, int H, double Cost)>> Pareto { get; } = [];
        /// <summary>Per structure, which of its <see cref="Pareto"/> shapes the diagram round it
        /// asked for; absent, the cheapest.</summary>
        public Dictionary<DObject, int> Choice { get; } = [];
    }

    /// <summary>
    /// The plan of a whole diagram. One that comes out WIDER THAN THE SIZE BUDGET is planned again with
    /// every pair of parallel top-level structures in one column, one above the other, and that plan is
    /// taken where it meets the budget or comes nearer to it. Until 2026-12-30 only While Loops stood so:
    /// two test VIs of ATM run cold-9 had two For Loops with no wire between them side by side, 2725 and
    /// 2535 px, and their agents spent a second pass splitting them. As a second try only, so no diagram
    /// that fits is arranged differently (docs/diagram-layout.md 8zd, 8ze).
    /// </summary>
    public static LayoutPlan Plan(DiagramModel model, bool bands = true)
    {
        const int maxW = LabVIEWMcp.Infra.DiagramSize.MaxWidth, maxH = LabVIEWMcp.Infra.DiagramSize.MaxHeight;
        var plan = PlanOnce(model, bands, stackStructures: false);
        var stackable = model.Top.Objects.Count(o => o.IsStructure) >= 2;
        // then with the tables of cases over the code before their loop (TablesAside), then with both
        foreach (var (stack, tables) in new[] { (true, false), (false, true), (true, true) })
        {
            if (plan.PredictedTop.W <= maxW) break;
            if ((stack && !stackable) || (tables && !HasTable(model.Top))) continue;
            var other = PlanOnce(model, bands, stack, tables);
            // height is bought with width only inside the budget
            if (other.PredictedTop.W < plan.PredictedTop.W
                && other.PredictedTop.H <= Math.Max(maxH, plan.PredictedTop.H)) plan = other;
        }
        return plan;
    }

    /// <summary>From this width on a constant before a structure is a table (<see cref="TablesAside"/>).</summary>
    public const int TableWidth = 150;

    private static bool IsTable(DObject o) => o.IsConstant && o.Box.W >= TableWidth;
    private static bool HasTable(Diagram d) => d.Objects.Any(IsTable) && d.Objects.Any(o => o.IsStructure);

    /// <summary>
    /// The wide constants that feed ONE structure - a test's table of cases - leave the columns and stand over
    /// (or under) the code before that structure, which then moves left by the room they took. In a column of
    /// its own a table of five cases took 450 px: three of the five diagrams that agents generated a second time
    /// in the builds of 2026-12-31 were too wide for that alone. Only in a plan that is too wide without it
    /// (docs/diagram-layout.md 8ze).
    /// </summary>
    private static void TablesAside(Context ctx, Diagram d, Arrangement a)
    {
        var code = a.Pos.Keys.Where(o => !o.IsText).ToList();
        var graph = Graph.Build(d, code);
        foreach (var s in code.Where(o => o.IsStructure).OrderBy(o => a.Pos[o].X).ToList())
        {
            var tables = code.Where(c => IsTable(c) && graph.Out(c).Count > 0 && graph.Out(c).All(e => e.To == s)
                                         && a.Pos[c].X < a.Pos[s].X).OrderBy(c => a.Pos[c].Y).ToList();
            if (tables.Count == 0) continue;
            Box Ext(DObject o) => Extent(ctx, o, a.Pos[o].X, a.Pos[o].Y);
            var sx = a.Pos[s].X;
            var before = code.Where(o => !tables.Contains(o) && a.Pos[o].X < sx).ToList();
            var after = a.Pos.Keys.Where(o => a.Pos[o].X >= sx).ToList();
            // every wire that runs on past the code before keeps its lane in the gap
            var lanes = before.SelectMany(o => graph.Out(o)).Where(e => a.Pos.ContainsKey(e.To) && a.Pos[e.To].X >= sx)
                              .Select(e => (e.From, e.FromTerm)).Distinct().Count() + tables.Count;
            var gap = ColumnGap + WireLane * Math.Max(0, lanes - 2);
            var widest = tables.Max(c => Ext(c).W);
            var left = before.Count == 0 ? 0 : before.Min(o => Ext(o).L);
            var to = Math.Max(before.Count == 0 ? 0 : before.Max(o => Ext(o).R) + gap, left + widest + gap);
            if (to >= sx) continue;
            foreach (var o in after) a.Pos[o] = (a.Pos[o].X + to - sx, a.Pos[o].Y);

            var high = tables.Sum(c => Ext(c).H + RowGap);
            var top = before.Count == 0 ? a.Pos[s].Y : before.Min(o => Ext(o).T);
            var bottom = before.Count == 0 ? a.Pos[s].Y : before.Max(o => Ext(o).B);
            var all = code.Where(o => !tables.Contains(o)).Select(Ext).ToList();
            var (allT, allB) = (all.Min(b => b.T), all.Max(b => b.B));
            // over the code; under it, where the error wire runs and the table's wire has to cross it, only
            // where the diagram would come out too high
            var overH = Math.Max(allB, bottom) - Math.Min(allT, top - high);
            var over = overH <= LabVIEWMcp.Infra.DiagramSize.MaxHeight
                       || overH <= Math.Max(allB, bottom + high) - Math.Min(allT, top);
            var y = over ? top - high : bottom + RowGap;
            var was = Ext(tables[0]).L;
            foreach (var c in tables)
            {
                var e = Ext(c);
                a.Pos[c] = (to - gap - (e.R - a.Pos[c].X), y + a.Pos[c].Y - e.T);
                y += e.H + RowGap;
            }
            // a comment that stood by the tables, where the structure is now, goes with them, and one the
            // tables came to stand on makes room: both over the first table
            var covered = tables.Select(Ext).ToList();
            var first = covered[0];
            foreach (var t in a.Pos.Keys.Where(o => o.IsText && !after.Contains(o)).ToList())
            {
                var beside = Ext(t).R > to - gap;
                if (!beside && !covered.Any(b => b.Overlaps(Ext(t), 2))) continue;
                var e = Ext(t);
                a.Pos[t] = (beside ? Math.Max(first.L, Math.Min(first.L + e.L - was, first.R - e.W)) + a.Pos[t].X - e.L : a.Pos[t].X,
                            covered.Min(b => b.T) - StackGap - e.H + a.Pos[t].Y - e.T);
                covered.Add(Ext(t));
            }
            Trace?.Invoke($"TABLES {string.Join(",", tables.Select(c => c.Key))} {(over ? "over" : "under")}, {s.Key} {sx} -> {to}");
        }
        var (minX, minY) = (a.Pos.Keys.Min(o => Extent(ctx, o, a.Pos[o].X, a.Pos[o].Y).L), a.Pos.Keys.Min(o => Extent(ctx, o, a.Pos[o].X, a.Pos[o].Y).T));
        foreach (var o in a.Pos.Keys.ToList()) a.Pos[o] = (a.Pos[o].X - minX, a.Pos[o].Y - minY);
        a.W = a.Pos.Keys.Max(o => Extent(ctx, o, a.Pos[o].X, a.Pos[o].Y).R);
        a.H = a.Pos.Keys.Max(o => Extent(ctx, o, a.Pos[o].X, a.Pos[o].Y).B);
    }

    private static LayoutPlan PlanOnce(DiagramModel model, bool bands, bool stackStructures, bool tablesAside = false)
    {
        var plan = new LayoutPlan();
        var ctx = new Context(model, plan, bands) { StackStructures = stackStructures };
        var top = ArrangeTop(ctx, model);
        if (Joint == 1 && JointTop == 1) top = Descend(ctx, model, top);
        // loops stacked in one frame take the width of the widest: the room is there anyway (the
        // user's rule of 2026-12-03)
        if (EqualLoops == 1)
            foreach (var shape in ctx.Shapes.Values.ToList())
            foreach (var (f, (fa, _)) in shape.Frames)
            {
                var loops = fa.Pos.Keys.Where(o => o.Class == "WhileLoop" && ctx.Shapes.ContainsKey(o)).ToList();
                if (loops.Count < 2) continue;
                var right = loops.Max(o => fa.Pos[o].X + ctx.Shapes[o].W);
                // and none starts further left than it must: each moves right to the left edge of
                // the one furthest right, as far as its own width allows - room for the wires that
                // run down before the loops (the user's review, 2026-12-03)
                var leftMost = loops.Max(o => fa.Pos[o].X);
                foreach (var l in loops)
                {
                    var nx = Math.Min(leftMost, right - ctx.Shapes[l].W);
                    if (nx <= fa.Pos[l].X) continue;
                    var moved = new Box(nx, fa.Pos[l].Y, ctx.Shapes[l].W, ctx.Shapes[l].H);
                    if (fa.Pos.Keys.Any(o => o != l && !o.IsText && Extent(ctx, o, fa.Pos[o].X, fa.Pos[o].Y).Overlaps(moved, 4))) continue;
                    Trace?.Invoke($"EQUAL {l.Key} left {fa.Pos[l].X} -> {nx}");
                    fa.Pos[l] = (nx, fa.Pos[l].Y);
                }
                foreach (var l in loops)
                {
                    var add = right - (fa.Pos[l].X + ctx.Shapes[l].W);
                    if (add <= 0) continue;
                    var strip = new Box(fa.Pos[l].X + ctx.Shapes[l].W, fa.Pos[l].Y, add, ctx.Shapes[l].H);
                    if (fa.Pos.Keys.Any(o => o != l && Extent(ctx, o, fa.Pos[o].X, fa.Pos[o].Y).Overlaps(strip, 4))) continue;
                    ctx.Shapes[l].W += add;
                    Trace?.Invoke($"EQUAL {l.Key} +{add}");
                }
            }
        if (PinOrder == 1)
        {
            InPinOrder(ctx, model.Top, top.Pos);
            foreach (var shape in ctx.Shapes.Values.ToList())
            foreach (var (f, (fa, _)) in shape.Frames)
                InPinOrder(ctx, f, fa.Pos);
        }
        if (RefsLeft == 1) ReferencesLeft(ctx, model.Top, top.Pos);
        if (LevelConstants == 1) ConstantsLevel(ctx, model.Top, top.Pos);
        if (LevelSources == 1)
        {
            LevelWithConsumer(ctx, model.Top, top.Pos);
            foreach (var shape in ctx.Shapes.Values.ToList())
            foreach (var (f, (fa, _)) in shape.Frames)
                LevelWithConsumer(ctx, f, fa.Pos);
        }
        if (StraightenWires == 1)
        {
            Straighten(ctx, model.Top, top.Pos);
            foreach (var shape in ctx.Shapes.Values.ToList())
            foreach (var (f, (fa, _)) in shape.Frames)
                Straighten(ctx, f, fa.Pos);
        }
        // last of the passes that move code: what it sets level and apart stays so
        if (LeftPart == 1) ArrangeLeftPart(ctx, model.Top, top);
        if (RefsLeft == 1)
        {
            ReferencesColumn(ctx, model.Top, top.Pos);
            CollectorBesideColumn(ctx, model.Top, top.Pos);
        }
        if (LooseIndicatorsColumn == 1)
        {
            IndicatorsInColumn(ctx, model.Top, top.Pos);
            foreach (var shape in ctx.Shapes.Values.ToList())
            foreach (var (f, (fa, _)) in shape.Frames)
                IndicatorsInColumn(ctx, f, fa.Pos);
        }
        if (tablesAside) TablesAside(ctx, model.Top, top);
        if (Trace is not null)
        {
            var rg = Graph.Build(model.Top, top.Pos.Keys.Where(o => !o.IsText).ToList());
            var re = top.Pos.Keys.Where(o => !o.IsText).SelectMany(n => rg.Out(n)).Where(e => e.From != e.To && top.Pos.ContainsKey(e.To)).ToList();
            var rw = re.Where(e => !e.Error).Select(e => (A: ((double)e.From.Box.R, (double)e.From.Box.T + TermY(ctx, e.From, e.FromTerm)),
                B: ((double)e.To.Box.L, (double)e.To.Box.T + TermY(ctx, e.To, e.ToTerm)), (object)e.From, (object)e.To)).ToList();
            Trace($"REFQ edges={re.Count} cross={OrthogonalCrossings(rw)} back={re.Count(e => e.To.Box.L < e.From.Box.R)} now cross={top.Crossings} back={top.Backward}");
            foreach (var e in re.Where(e => top.Pos[e.From].X > 1200 || top.Pos[e.To].X > 1200))
                Trace($"EDGE {e.From.Key}:{e.From.Class}@{top.Pos[e.From].X},{top.Pos[e.From].Y}+{TermY(ctx, e.From, e.FromTerm)} '{e.FromTerm?.Name}' -> {e.To.Key}:{e.To.Class}@{top.Pos[e.To].X},{top.Pos[e.To].Y}+{TermY(ctx, e.To, e.ToTerm)} '{e.ToTerm?.Name}' err={e.Error}");
            Trace($"TOPRAIL {top.Rail}");
            foreach (var e in re.Where(e => top.Pos[e.To].X < top.Pos[e.From].X + Size(ctx, e.From).W))
                Trace($"BACK {e.From.Key}:{e.From.Class} -> {e.To.Key}:{e.To.Class} err={e.Error} ref={(e.To.Box.L < e.From.Box.R)}");
        }

        // keep the diagram where it was: its contents, labels included, start at the old top-left
        // corner of its contents, labels included. Taken from the boxes alone, every pass moved the
        // whole diagram right by the width of the labels left of the controls - 95 px a pass on
        // LayoutCheck Main (2026-10-16)
        var movable = model.Top.Objects.Where(o => !o.IsDecoration).ToList();
        var origin = movable.Count == 0 ? (0, 0)
            : (movable.Min(o => o.Box.L - o.Overhang.L), movable.Min(o => o.Box.T - o.Overhang.T));
        Place(ctx, model.Top, top, origin.Item1, origin.Item2);
        plan.PredictedTop = new Box(origin.Item1, origin.Item2, top.W, top.H);
        // comments of the top level placed at another size: the router writes it into the file (7z)
        foreach (var (t, size) in ctx.TextSizes)
            if (t.Text is { Length: > 0 } text)
                plan.CommentSizes.Add(new LayoutCommentSize(text, size.W, size.H));

        foreach (var d in model.Diagrams.Values.OrderBy(d => d.Depth))
        {
            plan.WireDiagrams.Add(d.ApplyPath);
            foreach (var t in d.Objects.Where(o => o.FitToText))
                plan.SizeToText.Add($"{d.ApplyPath};{t.Index}");
        }
        plan.Moves.Sort((a, b) => a.Depth.CompareTo(b.Depth));
        plan.Sizes.Sort((a, b) => b.Depth.CompareTo(a.Depth));
        if (Polish == 1)
        {
            var polished = LayoutPolish.Apply(model, plan);
            Trace?.Invoke($"POLISH {polished}");
        }
        return plan;
    }

    // ------------------------------------------------------------------ one diagram

    /// <summary>
    /// One diagram, arranged in columns - and, where it is several independent chains, ALSO in
    /// bands (<see cref="Bands"/>), the one kept that crosses fewer data wires. Both are tried
    /// because a band is right for a generated test's cases and wrong for a diagram whose second
    /// chain is a stray constant next to a loop: on the fixtures DQMH Main grew 50 px and a small
    /// LayoutCheck VI went from 1 crossing to 4 when bands were applied unconditionally
    /// (2026-10-17). On equal crossings the shorter vertical wire run wins: a grpc method test
    /// tied at 0 and kept columns that stacked both cases' Reads in one column, and LabVIEW drew
    /// the class wires across each other. That tie-break needs two bands that are real chains fed
    /// by constants - three nodes or more besides constants and no panel terminal, a test's cases.
    /// On two small LayoutCheck helpers, whose chains start at panel terminals, it only added
    /// height or lifted error-chain nodes off the rail. A full tie keeps the columns.
    /// </summary>
    private static Arrangement Arrange(Context ctx, Diagram d, bool isTop, int extraGap = 0)
    {
        var plain = ArrangeCore(ctx, d, isTop, useBands: false, out var plainScore, out var bandsPossible, out var chains, extraGap);
        if (!bandsPossible || !ctx.Bands) return plain;
        var banded = ArrangeCore(ctx, d, isTop, useBands: true, out var bandedScore, out _, out _, extraGap);
        // THE SIZE BUDGET DECIDES FIRST, when exactly one of the two fits it. Measured 2026-11-01 on
        // a generated test of the pump-station build: three cases with three assertions laid out in
        // columns at 1432 x 350; the same with a fourth assertion was banded at 1033 x 1110 - over
        // the 1080 px budget, beside a column arrangement that fits - because bands won on
        // crossings. Crossings still decide when both fit, or neither.
        if (isTop && Fits(plain) != Fits(banded)) return Fits(plain) ? plain : banded;
        return bandedScore.Crossings < plainScore.Crossings
               || (chains && bandedScore.Crossings == plainScore.Crossings && bandedScore.Vertical < plainScore.Vertical)
            ? banded : plain;

        static bool Fits(Arrangement a) =>
            a.W <= LabVIEWMcp.Infra.DiagramSize.MaxWidth && a.H <= LabVIEWMcp.Infra.DiagramSize.MaxHeight;
    }

    private static Arrangement ArrangeCore(Context ctx, Diagram d, bool isTop, bool useBands,
                                           out (int Crossings, double Vertical) score, out bool bandsPossible,
                                           out bool chains, int extraGap = 0)
    {
        // a frame with room to spare - its structure is as wide as its widest frame - is arranged
        // again with wider gaps and no constant lifted over the node before: the staircase saves
        // width, and there width costs nothing (Shape, "use the room")
        var gap = ColumnGap + extraGap;
        var noBalance = ctx.NoBalance;
        var belowRail = ctx.BelowRail;
        var diagonal = ctx.Diagonal;
        var flat = ctx.Flat;
        score = (0, 0);
        bandsPossible = false;
        chains = false;
        // structures first, so their sizes are known
        // a structure's shape depends on nothing outside it: arranged again - a second variant, the
        // spread pass - its parent reuses it
        foreach (var s in d.Objects.Where(o => o.IsStructure))
            if (!ctx.Shapes.ContainsKey(s)) ctx.Shapes[s] = Shape(ctx, s);

        var a = new Arrangement();
        var subLabels = d.Owner is { } owner ? SubdiagramLabels(d, owner) : new HashSet<DObject>();
        var nodes = d.Objects.Where(o => !o.IsText && !o.IsDecoration && !o.IsLoopTerminal && !IsBorderNode(d, o)).ToList();
        if (StopFeeder(d) is { } feeder) nodes.Remove(feeder.Node);
        if (nodes.Count == 0 && d.Objects.All(o => o.IsDecoration || o.IsLoopTerminal || subLabels.Contains(o)))
            return a;

        var graph = Graph.Build(d, nodes);
        StackOrder(ctx, graph, nodes);

        // constants that feed exactly one node hang on it
        var attached = new Dictionary<DObject, List<(DObject C, Term? To)>>();
        foreach (var c in nodes.Where(n => n.IsConstant))
        {
            var outs = graph.Out(c).Select(e => e.To).Distinct().ToList();
            if (outs.Count == 1 && graph.In(c).Count == 0 && !outs[0].IsConstant)
            {
                var to = graph.Out(c).First();
                if (!attached.TryGetValue(to.To, out var list)) attached[to.To] = list = [];
                list.Add((c, to.ToTerm));
            }
        }
        var hanging = attached.Values.SelectMany(l => l.Select(x => x.C)).ToHashSet();
        // a constant for a filter node's Discard? goes where that node is, at the top right
        var topRight = nodes.Where(n => n.IsConstant && graph.FeedsFilterNode.Contains(n) && !hanging.Contains(n)).ToList();
        var layoutNodes = nodes.Where(n => !hanging.Contains(n) && !topRight.Contains(n)).ToList();

        // comments hang on the object they describe
        var labels = d.Objects.Where(o => o.IsText && !subLabels.Contains(o)).ToList();
        var anchored = new Dictionary<DObject, List<DObject>>();
        var notes = new List<DObject>();
        foreach (var t in labels)
        {
            // a comment with an ARROW hangs on what the arrow points at, however far off it sat:
            // as a note it went to a corner and its arrow ran across the diagram (DQMH 7.x loose
            // #CodeNeeded calls, 2026-10-30)
            if (CommentArrows.TargetOf(t, layoutNodes, ctx.Model.Arrows) is { } pointed)
            {
                if (!anchored.TryGetValue(pointed, out var own)) anchored[pointed] = own = [];
                own.Add(t);
                continue;
            }
            // a frame's own note goes to the top of the frame whatever it sits next to: NI's
            // clean-up puts such blocks beside any node, so nearness says nothing about them
            if (d.Owner is not null && (t.Box.H >= FrameNoteHeight || t.Box.W > NoteWidth))
            {
                notes.Add(t);
                continue;
            }
            // a control or indicator on the top level is no anchor: its wire leaves sideways
            // through where the comment would hang, and its own label already names it
            var anchor = t.Box.W > NoteWidth
                ? NearestAnchor(t, layoutNodes.Where(n => n.IsStructure).ToList())
                : NearestAnchor(t, layoutNodes.Where(n => d.Owner is not null || !n.IsControlTerminal).ToList());
            if (anchor is null) notes.Add(t);
            else
            {
                if (!anchored.TryGetValue(anchor, out var list)) anchored[anchor] = list = [];
                list.Add(t);
            }
        }

        var freeNotes = notes.ToHashSet();          // placed as notes, not hung on a node (7y)
        var mainChain = graph.MainErrorChain(layoutNodes);
        // on the top level, where TWO structures or more are on the chain, the rail is the error
        // PATH through the lowest one - what leads into it and what follows it - not one node per
        // column chosen alone: by column the ATM main put the font property node and Stop Module
        // on the rail, and Release Queue's error ran under Stop Module into Merge Errors' second
        // input, 18 px down (the user's review, 2026-12-01, docs/diagram-layout.md 7p). With one
        // structure the column choice stands: DQMH's Close Module lost Module Did Stop off its rail
        var railPath = d.Owner is null ? RailPath(ctx, graph, mainChain) : null;
        // in a FRAME the rail is the error wire from the left port: only what it reaches goes on
        // it. By column, Error Reported's Error frame put Broadcast Error Reported and the node
        // after it on the rail - both with their error in unwired - and the wire from the port ran
        // under both and climbed 16 px into Merge Errors at the end (the user's review,
        // 2026-12-01, docs/diagram-layout.md 7q). Where the port's wire reaches no node, as it
        // stands; on the top level the same rule broke rails at unnamed tunnels (7p)
        var frameRail = d.Owner is not null ? FrameRail(graph, mainChain) : null;
        var railFrom = 0;
        // independent chains each keep a band of their own, in the order they meet the rail; a
        // node of a chain of two or more then stays in its band rather than going on the rail,
        // which keeps only the pure error chain (Merge Errors, the test's Define Test)
        // TOP LEVEL ONLY: inside a frame a band moved DQMH Main's frame notes off the frame's top,
        // and a frame's contents were never the case that needed it
        // nor bands then: they are for a test's independent cases and give the rail up
        var possible = d.Owner is null && railPath is null ? Bands(graph, layoutNodes, mainChain, []) : null;
        // else chains that meet only in an array: they win on fewer crossings, never on a tie
        var joined = possible is null && JoinedBands == 1 && d.Owner is null && railPath is null ? AfterJoins(graph, layoutNodes) : [];
        if (joined.Count > 0) possible = Bands(graph, layoutNodes, mainChain, joined);
        bandsPossible = possible is not null;
        chains = possible is not null && joined.Count == 0
                 && possible.GroupBy(kv => kv.Value).Count(gr => gr.Count(kv => !kv.Key.IsConstant) >= 3
                                                                 && !gr.Any(kv => kv.Key.IsControlTerminal)) >= 2;
        var band = useBands ? possible : null;
        var inBand = band is null ? [] : band.GroupBy(kv => kv.Value).Where(g => g.Count() >= 2)
                                              .SelectMany(g => g.Select(kv => kv.Key)).ToHashSet();

        // ---- blocks: a node with what hangs on it, in coordinates relative to the node
        var assertions = AssertColumn == 1 ? Assertions(graph, layoutNodes) : [];
        var blocks = new Dictionary<DObject, Block>();
        foreach (var n in layoutNodes)
            blocks[n] = MakeBlock(ctx, n, attached.GetValueOrDefault(n), anchored.GetValueOrDefault(n),
                                  onRail: d.Owner is not null && mainChain.Contains(n) && RailOffset(ctx, n, graph) is not null,
                                  // and the inputs fed from the frame's left border: the Message Queue into
                                  // DQMH's Enqueue Message ran into the Verify Account constant over its row.
                                  // Until 2026-12-01 only where the frame had room to spare (everywhere it
                                  // had lifted every Enqueue's constants and made DQMH's Main 80 px higher):
                                  // then Handle Menu Button's Session and Controls wires ran BEHIND its two
                                  // message constants, and once our wire router draws what the tables say
                                  // that shows (docs/diagram-layout.md 7g)
                                  wired: graph.In(n).Where(e => e.From != n && !e.From.IsConstant && e.ToTerm is not null)
                                                    .Select(e => e.ToTerm!)
                                                    .Concat(graph.LeftEdges
                                                        .Where(le => le.Node == n && le.Term.Term is not null)
                                                        .Select(le => le.Term.Term!)).ToList(),
                                  lane: assertions.Contains(n));

        // control terminals stack TerminalGap apart, so each can stand level with what it feeds -
        // but two that BOTH fan out to free nodes keep RowGap (into a structure, Handle Enter's
        // Controls and Session in, their tunnels take the pitch with them): at TerminalGap
        // Verify Session Account's Session in
        // and Account Number, each feeding two nodes above, stood so close that LabVIEW took their
        // wires back round the terminals (4 backward wires against 1, and NI's Clean Up kept;
        // 2026-12-01, docs/diagram-layout.md 7j)
        foreach (var n in layoutNodes.Where(n => n.IsControlTerminal))
        {
            blocks[n].Terminal = true;
            var to = graph.Out(n).Where(e => e.To != n).Select(e => e.To).Distinct().ToList();
            blocks[n].Fans = to.Count > 1 && !to.Any(t => t.IsStructure);
        }

        // ---- columns
        var layer = Layers(graph, layoutNodes, isTop, ctx.StackStructures);
        if (inBand.Count > 0) CollectAfterBands(graph, layoutNodes, layer, inBand);
        if (!noBalance && (BalanceColumns == 2 || (BalanceColumns == 1 && d.Owner is not null)))
            Balance(graph, layoutNodes, layer, n => blocks[n].Box.H, flat);
        // a node wired to nothing on the top level goes into the latest column wide enough to take
        // it with room above: in the first one it widened the column for everything else
        if (TopLoose == 1 && isTop) ShiftSideParts(graph, layoutNodes, layer, mainChain, n => blocks[n].Box);
        // in a frame a node wired to NOTHING - a control terminal an event case only holds - is free:
        // stacked in the first column with the code it made the frame taller than its code (eight
        // event frames of a DQMH Main stood 200 px high for 150 px of code). It goes to the column
        // that stays lowest with it, where the tallest column was its own
        if (FrameLoose == 1 && !isTop)
        {
            int H(DObject n) => blocks[n].Box.H + RowGap;
            var loose = layoutNodes.Where(n => !n.IsStructure && graph.In(n).Count == 0 && graph.Out(n).Count == 0
                                               && !graph.LeftFed.ContainsKey(n) && !graph.RightFed.ContainsKey(n)
                                               && !graph.FeedsRight.Contains(n)).OrderByDescending(H).ToList();
            if (loose.Count > 0 && loose.Count < layoutNodes.Count)
            {
                var colH = layoutNodes.Except(loose).GroupBy(n => layer[n]).ToDictionary(c => c.Key, c => c.Sum(H));
                foreach (var n in loose)
                {
                    var bestL = colH.OrderBy(kv => kv.Value).ThenBy(kv => Math.Abs(kv.Key - layer[n])).First().Key;
                    if (colH.GetValueOrDefault(layer[n]) + H(n) > colH[bestL] + H(n)) layer[n] = bestL;
                    colH[layer[n]] = colH.GetValueOrDefault(layer[n]) + H(n);
                }
            }
        }
        if (isTop) Trace?.Invoke("LAYERS " + string.Join(" ", layoutNodes.OrderBy(n => layer[n]).Select(n => $"{n.Key}:{layer[n]}{(n.IsConstant ? "c" : "")}")) + " hanging " + string.Join(",", hanging.Select(h => h.Key)));
        var columns =layoutNodes.GroupBy(n => layer[n]).OrderBy(g => g.Key).Select(g => g.ToList()).ToList();
        if (railPath is not null)
            railFrom = layer[railPath.Where(n => n.IsStructure).OrderByDescending(ctx.Bottom).First()];

        // ---- the rail
        var railOf = new Dictionary<DObject, int>();
        foreach (var n in layoutNodes.Where(mainChain.Contains))
            if (!IsErrorBranchSink(graph, n) && RailOffset(ctx, n, graph) is { } r) railOf[n] = r;

        // per column: one node on the rail, the rest stacked above it in their current order
        var colPlans = new List<(List<DObject> Above, DObject? OnRail)>();
        (List<DObject> Above, DObject? OnRail) ColumnPlan(List<DObject> col)
        {
            // from the lowest structure's column on: left of it the column choice put Obtain Queue
            // and Enqueue Initialize side by side on the ATM's rail, the way the user liked it;
            // held to the path, Enqueue (whose error goes to the consumer) went up and its error
            // wire ran backwards (7p)
            var candidates = col.Where(n => railOf.ContainsKey(n) && !inBand.Contains(n)
                                            && (railPath is null || railPath.Contains(n) || layer[n] < railFrom)
                                            // a structure stays a candidate: its unnamed tunnels do
                                            // not tell the graph where its error goes, and DQMH
                                            // Main's event structure fell off its rail, 26 px higher
                                            && (frameRail is null || n.IsStructure || frameRail.Contains(n))).ToList();
            var onRail = candidates.OrderByDescending(n => graph.ErrorDegree(n))
                                   .ThenByDescending(ctx.Top).FirstOrDefault();
            var above = col.Where(n => n != onRail)
                           .OrderBy(n => band?.GetValueOrDefault(n) ?? 0)
                           .ThenBy(n => (ctx.Top(n) + ctx.Bottom(n)) / 2).ToList();
            return (above, onRail);
        }
        foreach (var col in columns)
        {
            // a node does not stack on a structure: it gets a column of its own in front of it,
            // as a person draws it - a structure's height is what a diagram can least afford twice
            var plan = ColumnPlan(col);
            var loose = plan.Above.Where(n => !n.IsStructure).ToList();
            if (loose.Count > 0 && col.Any(n => n.IsStructure) && loose.Count < col.Count)
            {
                colPlans.Add(ColumnPlan(loose));
                colPlans.Add(ColumnPlan(col.Except(loose).ToList()));
            }
            else colPlans.Add(plan);
        }
        if (Trace is not null && d.Id == Environment.GetEnvironmentVariable("LO_TRACE_DIAG"))
            Trace($"COLS {d.Id} " + string.Join(" | ", colPlans.Select(c => string.Join(",", c.Above.Select(n => n.Key.Split('#')[1] + ":" + n.Class)) + " / rail " + (c.OnRail is null ? "-" : c.OnRail.Key.Split('#')[1] + ":" + c.OnRail.Class))));
        var anyRail = colPlans.Any(c => c.OnRail is not null);
        // a node on the rail with SEVERAL error inputs - Merge Errors - meets it on the input the
        // rail before feeds, level with that node's error OUTPUT, not on its first input
        var railPlace = new Dictionary<DObject, int>();
        var railSoFar = new List<DObject>();
        foreach (var (_, on) in colPlans)
        {
            if (on is null) continue;
            // a node, not a structure: a structure's ports are planned by Ports, and Error Reported's
            // case structure, with an `Error` and an `error in` tunnel, went 50 px under its rail
            if (!on.IsStructure && on.Terms.Count(t => !t.Source && IsError(t.Name)) > 1
                && graph.In(on).Where(e => e.Error && e.ToTerm is not null && railSoFar.Contains(e.From))
                       .OrderByDescending(e => railSoFar.IndexOf(e.From)).FirstOrDefault() is { } fed)
            {
                var src = fed.From;
                var outOff = fed.FromTerm is { } ft && !ctx.Shapes.ContainsKey(src)
                    ? ft.Box.T + ft.Box.H / 2 - src.Box.T - railOf[src] : 0;
                railPlace[on] = fed.ToTerm!.Box.T + fed.ToTerm.Box.H / 2 - on.Box.T - outOff;
            }
            railSoFar.Add(on);
        }

        // a gap is as wide as the wires crossing it need: 28 px carried eight wires from the ATM
        // consumer loop's shift registers past three subVIs, and CleanUpWire knotted them above
        // the nodes. Column -1 is the left border, the last column's gap the right border's
        var colOf = new Dictionary<DObject, int>();
        for (var i = 0; i < colPlans.Count; i++)
            foreach (var n in colPlans[i].Above.Append(colPlans[i].OnRail).OfType<DObject>()) colOf[n] = i;
        var nets = layoutNodes.SelectMany(n => graph.Out(n))
            .Where(e => e.From != e.To && colOf.ContainsKey(e.From) && colOf.ContainsKey(e.To))
            .GroupBy(e => (e.From, e.FromTerm)).ToList();
        int Lanes(int i)
        {
            var crossing = nets.Count(g => colOf[g.Key.From] <= i && g.Any(e => colOf[e.To] > i))
                // per WIRE from the left border, not per node it feeds: DQMH's Initialize frame
                // fans its queue and admin refnums out to many nodes, and counted per node they
                // reserved 140 px of lanes left of the code (ATM_DQMH_Cold, 2026-10-18)
                + graph.LeftWires.Count(w => w.Any(k => colOf.TryGetValue(k, out var c) && c > i))
                + colOf.Where(kv => kv.Value <= i).Sum(kv => graph.RightFed.GetValueOrDefault(kv.Key));
            // the wires between the SAME two nodes each take a column of their own in the gap
            // (the writer's channels): ChannelPitch px each, less what the column gap gives anyway
            var channel = ChannelPitch <= 0 ? 0 : nets.SelectMany(g => g)
                .Where(e => colOf[e.From] <= i && colOf[e.To] > i)
                .GroupBy(e => (e.From, e.To)).Select(g => g.Select(e => e.FromTerm).Distinct().Count())
                .DefaultIfEmpty(0).Max();
            // and so do the wires from the left border, or the data node on it, into ONE node of
            // the first column
            if (ChannelPitch > 0 && i == -1)
                channel = Math.Max(channel, graph.LeftEdges.Select(e => (e.Node, e.Term.Wire)).Concat(graph.SideEdges)
                    .Where(e => colOf.TryGetValue(e.Node, out var c) && c == 0)
                    .GroupBy(e => e.Node).Select(g => g.Select(e => e.Wire).Distinct().Count()).DefaultIfEmpty(0).Max());
            return Math.Max(WireLane * Math.Max(0, crossing - 2), channel < 3 ? 0 : (channel - 1) * ChannelPitch - 16);
        }

        var onRailSet = colPlans.Select(c => c.OnRail).OfType<DObject>().ToHashSet();
        // the wires that pass column i along the rail without touching it - from a column before
        // it, or the left border, to one after it - other than the rail's own
        int Passing(int i) =>
            nets.Count(g => colOf[g.Key.From] < i && g.Any(e => colOf[e.To] > i)
                            && !(onRailSet.Contains(g.Key.From) && g.All(e => onRailSet.Contains(e.To))))
            + graph.LeftWires.Count(w => w.Any(k => colOf.TryGetValue(k, out var c) && c > i)
                                         && !w.All(onRailSet.Contains));

        // scratch: a node whose every wire runs into a terminal UNDER the rail of the node on it -
        // the inputs of Register For Events, 130 px tall with its error at the top - hangs under
        // the rail rather than over it
        var under = new HashSet<DObject>();
        if (belowRail && anyRail)
            foreach (var n in colPlans.SelectMany(c => c.Above))
            {
                var outs = graph.Out(n).Where(e => e.To != n).ToList();
                if (n.IsStructure || outs.Count == 0 || graph.OnErrorChain(n)) continue;
                if (outs.All(e => onRailSet.Contains(e.To) && colOf.TryGetValue(e.To, out var tc) && tc > colOf[n]
                                  && TermY(ctx, e.To, e.ToTerm) - railOf[e.To] > RowGap))
                    under.Add(n);
            }
        // scratch: a column with no node on the rail whose nodes all feed ONE node on the rail in
        // the next column sets them side by side, each level with the terminal it feeds, as near
        // the rail as it may come - the staircase NI's clean-up draws in front of Register For
        // Events. Their y relative to the rail.
        var diagY = new Dictionary<DObject, int>();
        if (diagonal && anyRail)
            for (var c = 0; c + 1 < colPlans.Count; c++)
            {
                var (ab, on) = colPlans[c];
                if (on is not null || colPlans[c + 1].OnRail is not { } tgt || ab.Count < 2
                    || !ab.All(n => !n.IsStructure && graph.Out(n).Where(e => e.To != n).Select(e => e.To).Distinct().SequenceEqual([tgt])))
                    continue;
                foreach (var n in ab)
                {
                    var e0 = graph.Out(n).First(e => e.To == tgt);
                    var want = -railPlace.GetValueOrDefault(tgt, railOf[tgt]) + TermY(ctx, tgt, e0.ToTerm) - TermY(ctx, n, e0.FromTerm);
                    diagY[n] = Math.Min(want, -RowGap - blocks[n].Box.B);
                }
            }
        int railY = 0;
        if (anyRail)
        {
            foreach (var (above, onRail) in colPlans)
            {
                var b = onRail is null ? 0 : railOf[onRail] - blocks[onRail].Box.T;
                if (above.Count > 0 && above.All(diagY.ContainsKey))
                {
                    railY = Math.Max(railY, above.Max(n => -diagY[n] - blocks[n].Box.T));
                    continue;
                }
                var stack = above.Where(n => !under.Contains(n)).Sum(n => blocks[n].Box.H + RowGap);
                railY = Math.Max(railY, stack + b + (onRail is null ? RowGap : 0));
            }
        }

        // nodes of one column share a left edge; constants hanging on them reach back into the gap
        int x = 0;
        var column = -1;
        foreach (var (above, onRail) in colPlans)
        {
            column++;
            var colNodes = onRail is null ? above.ToList() : above.Append(onRail).ToList();
            var lead = colNodes.Max(n => Math.Max(0, -blocks[n].WidthBox.L));
            var reach = colNodes.Max(n => blocks[n].WidthBox.R);
            var nx = x + lead;
            if (anyRail)
            {
                var lower = new List<DObject>();
                if (onRail is not null)
                {
                    var bt = railY - railPlace.GetValueOrDefault(onRail, railOf[onRail]);   // node top
                    a.Pos[onRail] = (nx, bt);
                    lower.Add(onRail);
                }
                var hung = onRail is null ? new List<DObject>() : [onRail];
                foreach (var n in above.Where(under.Contains)
                             .OrderBy(n => graph.Out(n).Min(e => TermY(ctx, e.To, e.ToTerm) - railOf[e.To])))
                {
                    var ny = hung.Count == 0 ? railY + RowGap - blocks[n].Box.T
                        : hung.Max(u => a.Pos[u].Y + Clearance(blocks[u], blocks[n]));
                    a.Pos[n] = (nx, ny);
                    hung.Add(n);
                }
                // scratch: a column with no node on the rail whose nodes all feed ONE node on the
                // rail in the next column: each level with the terminal it feeds, as near the rail
                // as it may come, side by side where they would overlap - the staircase NI's
                // clean-up draws in front of Register For Events
                if (above.Count > 0 && above.All(diagY.ContainsKey))
                {
                    var placed = new List<(DObject N, int X, int Y)>();
                    foreach (var n in above.OrderBy(n => diagY[n]))
                    {
                        var ny = railY + diagY[n];
                        var px = nx;
                        foreach (var (q, qx, qy) in placed)
                            if (qy + blocks[q].Box.T < ny + blocks[n].Box.B + StackGap && ny + blocks[n].Box.T < qy + blocks[q].Box.B + StackGap)
                                px = Math.Max(px, qx + blocks[q].WidthBox.R + ConstantGap - blocks[n].WidthBox.L);
                        a.Pos[n] = (px, ny);
                        placed.Add((n, px, ny));
                    }
                    reach = placed.Max(t => t.X - nx + blocks[t.N].WidthBox.R);
                    x = nx + reach + gap + Lanes(column);
                    continue;
                }
                for (var i = above.Count - 1; i >= 0; i--)
                {
                    var n = above[i];
                    if (under.Contains(n)) continue;
                    var ny = lower.Count == 0 ? railY - RowGap - blocks[n].Box.B
                        : lower.Min(l => a.Pos[l].Y - Clearance(blocks[n], blocks[l]));
                    a.Pos[n] = (nx, ny);
                    lower.Add(n);
                }
            }
            else
            {
                var upper = new List<DObject>();
                foreach (var n in colNodes)
                {
                    var ny = upper.Count == 0 ? -blocks[n].Box.T
                        : upper.Max(u => a.Pos[u].Y + Clearance(blocks[u], blocks[n]));
                    a.Pos[n] = (nx, ny);
                    upper.Add(n);
                }
            }
            x = nx + reach + gap + Lanes(column);
        }

        void Tp(string tag) { if (Trace is not null && d.Id == Environment.GetEnvironmentVariable("LO_TRACE_DIAG")) Trace($"TP {tag} diag={diagonal} " + string.Join(" ", a.Pos.Select(kv => $"{kv.Key.Key.Split('#')[1]}:{kv.Value.X},{kv.Value.Y}"))); }
        Tp("placed");
        var diagPos = diagY.Keys.Where(a.Pos.ContainsKey).ToDictionary(n => n, n => a.Pos[n]);
        if (band is not null && colPlans.Count > 1)
        {
            BandRows(colPlans, blocks, band, a.Pos, anyRail ? railY : null,
                     layoutNodes.Where(n => n.IsConstant && graph.Out(n).Select(e => e.To).Where(t => t != n).Distinct().Count() >= 2).ToHashSet());
        }
        else if (colPlans.Count > 1)
            AlignToNeighbours(ctx, graph, colPlans, blocks, a.Pos, anyRail ? railY : null);
        Tp("aligned");
        if (colPlans.Count > 1) TreeRows(ctx, graph, colPlans, blocks, a.Pos, anyRail ? railY : null);
        foreach (var (n, p0) in diagPos) a.Pos[n] = p0;
        Tp("tree");

        // ---- compaction: a node moves left as far as nothing beside it and no wire into it
        // forbids. Columns alone kept the ATM's Init ATM Panel 300 px to the right, across empty
        // diagram, behind the long constant of the Build Path that shares its column. Where only
        // a node's own constants hold it back - a chain of subVIs, each with a long label constant
        // at the height of the chain - the constants rise until they are clear and the node moves
        // left: the staircase a person draws, each constant above the node before, wired down
        if (colPlans.Count > 1)
        {
            var obstacles = new List<(Box B, int Col, bool Text)>();
            var indicators = isTop ? layoutNodes.Where(n => n.IsControlTerminal && !n.OwnSource).ToHashSet() : [];
            var first = isTop && colPlans[0].Above.Append(colPlans[0].OnRail).OfType<DObject>().All(n => n.IsControlTerminal) ? 1 : 0;
            List<(Box B, bool Node, int Member)> Parts(DObject n)
            {
                var parts = new List<(Box B, bool Node, int Member)> { (Extent(ctx, n, 0, 0), true, -1) };
                var m = blocks[n].Members;
                for (var i = 0; i < m.Count; i++)
                    parts.Add((Extent(ctx, m[i].O, m[i].Dx, m[i].Dy), m[i].O.IsText, i));
                return parts;
            }
            // nothing reaches further left than the first column it may move into already does
            var firstCol = colPlans[Math.Min(first, colPlans.Count - 1)];
            var floorX = firstCol.Above.Append(firstCol.OnRail).OfType<DObject>()
                .Min(n => a.Pos[n].X + Parts(n).Min(p => p.B.L));
            int Clear(Box rel, int y, bool node, int c, int fromX)
            {
                // the least x at which rel, placed at (x, y), keeps clear of what is settled
                var x = Math.Max(fromX, floorX - rel.L);
                // a constant keeps StackGap off what is beside it in height, as stacked constants
                // keep off each other: at 2 px the label of Dosing Main's Start reference hung 2 px
                // under the Select of the column before it (2026-12-01, docs/diagram-layout.md 7i)
                var m = node ? RowGap / 2 : StackGap;
                foreach (var (b, col, text) in obstacles)
                    // with room to spare a constant stays right of the columns before it, whatever
                    // its height: lifted over the Bundle before it, the Get Balance frame's string
                    // constant hung where the Event Data Node's wires come down
                    if ((b.T < y + rel.B + m && y + rel.T < b.B + m) || (extraGap > 0 && !node && !text && col < c))
                        x = Math.Max(x, b.R - rel.L + (node ? gap + (col == c - 1 ? Lanes(c - 1) : 0) : ConstantGap + extraGap));
                return x;
            }
            int PredX(DObject n, int c)
            {
                var x = int.MinValue;
                foreach (var e in graph.In(n))
                    if (e.From != n && colOf.TryGetValue(e.From, out var pc) && pc < c && a.Pos.TryGetValue(e.From, out var pp))
                        x = Math.Max(x, pp.X + Size(ctx, e.From).W + gap + (pc == c - 1 ? Lanes(c - 1) : 0));
                // a source on the top level stays right of the column before its own: with no wire
                // into it nothing held it, and Main.vi's two static VI references slid 740 px left
                // of the case they feed
                if (TopSources == 1 && isTop && c > 0 && !n.IsConstant && !n.IsControlTerminal
                    && !graph.In(n).Any(e => e.From != n) && graph.Out(n).Any(e => e.To != n))
                    foreach (var p in colPlans[c - 1].Above.Append(colPlans[c - 1].OnRail).OfType<DObject>())
                        if (!indicators.Contains(p) && a.Pos.TryGetValue(p, out var q))
                            x = Math.Max(x, q.X + Size(ctx, p).W + gap);
                return x;
            }
            // the least x at which the constants hanging left of n leave a lane free for each wire
            // that climbs or drops into n from an earlier column, beside its source: hung over
            // that gap, Spreadsheet String To Array's three constants in Read Accounts File stood
            // where the text from Read from Text File, 120 px lower, had to climb, and LabVIEW
            // took the wire back left round them (the user's review, 2026-12-01, 7k)
            int ClimbLane(DObject n, int c, int py)
            {
                var x = int.MinValue;
                var held = Parts(n).Where(p => !p.Node).Select(p => p.B).ToList();
                if (held.Count == 0) return x;
                foreach (var e in graph.In(n))
                {
                    if (e.From == n || e.From.IsConstant || !colOf.TryGetValue(e.From, out var sc) || sc >= c
                        || !a.Pos.TryGetValue(e.From, out var sp)) continue;
                    var y1 = sp.Y + TermY(ctx, e.From, e.FromTerm);
                    var y2 = py + TermY(ctx, n, e.ToTerm);
                    if (Math.Abs(y1 - y2) <= Lane) continue;
                    var (lo, hi) = (Math.Min(y1, y2), Math.Max(y1, y2));
                    var srcR = sp.X + Size(ctx, e.From).W;
                    foreach (var b in held.Where(b => py + b.T < hi && lo < py + b.B))
                        x = Math.Max(x, srcR + Lane - b.L);
                }
                return x;
            }
            void Settle(DObject n, int c)
            {
                var (x, y) = a.Pos[n];
                foreach (var p in Parts(n)) obstacles.Add((p.B.Offset(x, y), c, p.Member >= 0 && blocks[n].Members[p.Member].O.IsText));
            }
            for (var c = 0; c < colPlans.Count; c++)
            {
                var members = colPlans[c].Above.Append(colPlans[c].OnRail).OfType<DObject>().ToList();
                var movable = members.Where(n => c > first && !indicators.Contains(n)).ToList();
                // structures of one column keep their shared left edge: stacked loops stay stacked
                var structures = movable.Where(n => n.IsStructure).ToList();
                if (structures.Count > 0)
                {
                    var target = structures.Max(n => Parts(n).Aggregate(PredX(n, c),
                        (x, p) => Math.Max(x, Clear(p.B, a.Pos[n].Y, true, c, int.MinValue))));
                    foreach (var n in structures)
                        a.Pos[n] = (Math.Min(a.Pos[n].X, structures.Count > 1 ? target
                            : Parts(n).Aggregate(PredX(n, c), (x, p) => Math.Max(x, Clear(p.B, a.Pos[n].Y, true, c, int.MinValue)))), a.Pos[n].Y);
                    foreach (var n in structures) Settle(n, c);
                }
                // nodes of one kind in a column - a test's eight assertions - move together too:
                // one by one they zigzagged, each as far as its own constants allowed
                var kinds = movable.Where(n => !n.IsStructure)
                    .GroupBy(n => (n.Class, n.Terms.Count, n.Box.W, n.Box.H)).Where(g => g.Count() > 1)
                    .Select(g => g.ToList()).ToList();
                foreach (var kind in kinds)
                {
                    var target = kind.Max(n => Parts(n).Aggregate(PredX(n, c),
                        (x, p) => Math.Max(x, Clear(p.B, a.Pos[n].Y, p.Node, c, int.MinValue))));
                    foreach (var n in kind) a.Pos[n] = (Math.Min(a.Pos[n].X, target), a.Pos[n].Y);
                    foreach (var n in kind) Settle(n, c);
                }
                var grouped = kinds.SelectMany(k => k).ToHashSet();
                foreach (var n in members.Except(structures).Where(n => !grouped.Contains(n)).OrderBy(n => a.Pos[n].Y))
                {
                    if (!movable.Contains(n))
                    {
                        if (!indicators.Contains(n)) Settle(n, c);
                        continue;
                    }
                    var (px, py) = a.Pos[n];
                    var parts = Parts(n);
                    var own = parts.Where(p => p.Node).ToList();
                    var held = parts.Where(p => !p.Node).ToList();
                    var xNode = own.Aggregate(PredX(n, c), (x, p) => Math.Max(x, Clear(p.B, py, true, c, int.MinValue)));
                    var xFull = held.Aggregate(xNode, (x, p) => Math.Max(x, Clear(p.B, py, false, c, int.MinValue)));
                    var nx = xFull;
                    // ONE constant rises: the staircase is for a chain of subVIs with a long
                    // constant each. Several - an Index Array's indices - feed terminals 8 px apart,
                    // and lifted together over the node Find Account's three column constants
                    // dropped their wires into an 18 px gap that LabVIEW knotted (2026-10-18)
                    if (extraGap == 0 && xFull - xNode > ColumnGap && held.Count == 1)
                    {
                        for (var lift = 4; lift <= MaxLift; lift += 4)
                        {
                            if (held.Any(p => Clear(p.B.Offset(0, -lift), py, false, c, int.MinValue) > xNode)) continue;
                            var m = blocks[n].Members;
                            foreach (var p in held) m[p.Member] = (m[p.Member].O, m[p.Member].Dx, m[p.Member].Dy - lift);
                            nx = xNode;
                            break;
                        }
                    }
                    nx = Math.Max(nx, ClimbLane(n, c, py));
                    a.Pos[n] = (Math.Min(px, nx), py);
                    if (!indicators.Contains(n)) Settle(n, c);
                }
            }
            // the indicators end the diagram again, in one column
            if (indicators.Count > 0 && obstacles.Count > 0)
            {
                var right = obstacles.Max(o => o.B.R) + gap;
                var x0 = indicators.Max(n => right - Parts(n).Min(p => p.B.L));
                foreach (var n in indicators)
                    if (x0 < a.Pos[n].X) a.Pos[n] = (x0, a.Pos[n].Y);
            }
        }

        Tp("compact");
        // hanging things follow their node
        foreach (var (n, b) in blocks)
        {
            if (!a.Pos.TryGetValue(n, out var p)) continue;
            foreach (var (o, dx, dy) in b.Members) a.Pos[o] = (p.X + dx, p.Y + dy);
        }

        // a wire past nodes runs at the height of one of its ends: what stands there moves clear
        ClearCorridors(ctx, graph, layoutNodes, blocks, a.Pos, colPlans.Select(c => c.OnRail).OfType<DObject>().ToHashSet());
        OverNodeOffWires(ctx, graph, blocks, a.Pos);
        FreeSelectors(ctx, graph, layoutNodes, blocks, a.Pos, a.PortY);

        Tp("corridors");
        // comments clear of what they would cover: nodes always, and wires as far as their ends
        // tell - a wire runs inside the box its two ends span, and CleanUpWire draws it through a
        // comment as readily as through empty diagram
        var wireBoxes = WireBoxes(ctx, graph, nodes, a.Pos);
        var commentOf = blocks.SelectMany(kv => kv.Value.Members.Where(m => m.O.IsText).Select(m => (m.O, N: kv.Key)))
                              .ToDictionary(p => p.O, p => p.N);
        foreach (var (t, n) in commentOf)
        {
            if (!a.Pos.TryGetValue(t, out var tp) || !a.Pos.TryGetValue(n, out var np)) continue;
            var others = a.Pos.Where(kv => kv.Key != t).Select(kv => Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y)).ToList();
            var best = PlaceComment(new Box(tp.X, tp.Y, t.Box.W, t.Box.H), Extent(ctx, n, np.X, np.Y), others,
                                    wireBoxes.Select(w => w.B).ToList());
            a.Pos[t] = (best.L, best.T);
        }

        // on the top level a note goes beside the structure it was nearest: at its top on the side
        // it was on, else on the other side, else above it - wherever the diagram grows least.
        // The DQMH HowTo block sits to the right of the case structure's top that way.
        if (d.Owner is null && notes.Count > 0)
        {
            var structures = layoutNodes.Where(n => n.IsStructure && a.Pos.ContainsKey(n)).ToList();
            foreach (var t in notes.OrderBy(t => t.Box.T).ToList())
            {
                var s = structures.OrderBy(n => Distance(t.Box, n.Box)).FirstOrDefault();
                if (s is null) break;
                var placedNow = a.Pos.Select(kv => Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y)).ToList();
                var content = Box.Union(placedNow);
                var sb = Extent(ctx, s, a.Pos[s].X, a.Pos[s].Y);
                var right = t.Box.L + t.Box.W / 2 > s.Box.L + s.Box.W / 2;
                Box? best = null;
                (int W, int H) bestSize = (t.Box.W, t.Box.H);
                var bestCost = long.MaxValue;
                // its own size and the other widths its text wraps to (7z)
                foreach (var (size, sizeRank) in CommentSizes(t).Select((z, i) => (z, i)))
                {
                    var e = new Box(0, 0, size.W, size.H);
                    Box Beside(bool r) => r ? new Box(sb.R + ColumnGap, sb.T, e.W, e.H) : new Box(sb.L - ColumnGap - e.W, sb.T, e.W, e.H);
                    // beside it on its own side, sliding up that side as far as the diagram goes before
                    // the other side is tried: LayoutCheck Main's note found the left of the consumer
                    // loop full of the wires climbing to the producer, and went to the far right of
                    // the diagram while the top left stood empty
                    var candidates = new List<(Box B, int Rank)>();
                    foreach (var (side, rank) in new[] { (right, 0), (!right, 1000) })
                        for (var k = 0; k == 0 || Beside(side).T - k * 12 >= content.T; k++)
                            candidates.Add((Beside(side).Offset(0, -k * 12), rank + k));
                    candidates.Add((right ? new Box(sb.R - e.W, sb.T - RowGap - e.H, e.W, e.H) : new Box(sb.L, sb.T - RowGap - e.H, e.W, e.H), 2000));
                    candidates.Add((right ? new Box(sb.L, sb.T - RowGap - e.H, e.W, e.H) : new Box(sb.R - e.W, sb.T - RowGap - e.H, e.W, e.H), 2001));
                    foreach (var (c, rank) in candidates)
                    {
                        if (placedNow.Any(p => p.Overlaps(c, RowGap))) continue;
                        var u = Box.Union([content, c]);
                        // a wire through it first, then growth, then the preference order
                        var cost = wireBoxes.Count(w => w.B.Overlaps(c)) * 1_000_000_000L
                                 + ((long)u.W * u.H - (long)content.W * content.H) * 4 + rank + sizeRank * 400L;
                        if (cost < bestCost) { bestCost = cost; best = c; bestSize = size; }
                    }
                }
                if (best is not { } b) continue;
                if (bestSize != (t.Box.W, t.Box.H)) ctx.TextSizes[t] = bestSize;
                a.Pos[t] = (b.L + t.Overhang.L, b.T + t.Overhang.T);
                notes.Remove(t);
            }
        }

        // notes: stacked at the top of the diagram, on the side they were on; a Discard? constant
        // first of all on the right, nearest the filter node
        if (d.Owner is not null)
        {
            a.Notes.AddRange(notes);
            notes.Clear();
        }
        if (notes.Count > 0 || topRight.Count > 0)
        {
            var placed = a.Pos.Select(kv => Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y)).ToList();
            var content = placed.Count == 0 ? default : Box.Union(placed);
            var oldContent = Box.Union(layoutNodes.Select(n => n.Box).DefaultIfEmpty(default));
            var mid = oldContent.L + oldContent.W / 2;
            var yLeft = content.T;
            var yRight = content.T;
            var order = notes.OrderByDescending(t => t.Box.T).Select(t => (O: t, Right: t.Box.L + t.Box.W / 2 > mid && oldContent.W > 0))
                             .Concat(topRight.Select(c => (O: c, Right: true)));
            foreach (var (t, right) in order)
            {
                var e = Extent(ctx, t, 0, 0);
                if (right)
                {
                    yRight -= e.H + RowGap;
                    a.Pos[t] = (content.R - e.R, yRight - e.T);
                }
                else
                {
                    yLeft -= e.H + RowGap;
                    a.Pos[t] = (content.L - e.L, yLeft - e.T);
                }
            }
            // in a frame the Discard? constant stays at the top, by the filter node, when the
            // content moves down to the shared rail
            if (d.Owner is not null)
                foreach (var (t, _) in order) a.Pinned.Add(t);
        }

        // the lowest node of a column over the rail leaves the wires that pass the column a lane
        // each, PassLane apart (7r). In DQMH's Error Reported every node stood RowGap over the
        // rail, and the five wires between them ran 4 and 6 px apart across the Error frame. In
        // a frame only: on the top level the wires passing a column run between its nodes, and
        // lifted for them Deposit To File's nodes crossed 24 data wires instead of 5
        if (anyRail && d.Owner is not null)
            for (var col = 0; col < colPlans.Count; col++)
            {
                var lowest = colPlans[col].Above.Where(n => a.Pos.ContainsKey(n) && !n.IsText)
                    .Select(n => (N: n, B: Extent(ctx, n, a.Pos[n].X, a.Pos[n].Y)))
                    .Where(t => t.B.B <= railY + RowGap)
                    .OrderByDescending(t => t.B.B).FirstOrDefault();
                if (lowest.N is null) continue;
                var need = railY - Math.Max(RowGap, PassLane * (Passing(col) + 1));
                if (lowest.B.B <= need) continue;
                var dy = need - lowest.B.B;
                // it rises with what stands over it; anything beside it or on the rail holds it
                var group = new HashSet<DObject> { lowest.N };
                if (blocks.TryGetValue(lowest.N, out var lb)) foreach (var m in lb.Members) group.Add(m.O);
                var ok = true;
                for (var grew = true; grew && ok;)
                {
                    grew = false;
                    var risen = group.Select(o => Extent(ctx, o, a.Pos[o].X, a.Pos[o].Y + dy)).ToList();
                    foreach (var o in a.Pos.Keys.Where(o => !o.IsText && !group.Contains(o)).ToList())
                    {
                        var ob = Extent(ctx, o, a.Pos[o].X, a.Pos[o].Y);
                        if (!risen.Any(r => r.Overlaps(ob, StackGap))) continue;
                        if (ob.B > lowest.B.T || onRailSet.Contains(o)) { ok = false; break; }
                        group.Add(o);
                        grew = true;
                    }
                }
                // a straight wire to what stays keeps it: lifted, the Initialize frame's Status
                // bundle left the module data's straight wire, and LabVIEW took it over the top
                int Y(DObject o, Term? t) => a.Pos[o].Y + TermY(ctx, o, t);
                if (!ok || group.Where(o => a.Pos.ContainsKey(o) && !o.IsStructure).Any(o =>
                        graph.Out(o).Any(e => e.To != o && a.Pos.ContainsKey(e.To) && !group.Contains(e.To)
                                              && Math.Abs(Y(o, e.FromTerm) - Y(e.To, e.ToTerm)) <= 1)
                        || graph.In(o).Any(e => e.From != o && a.Pos.ContainsKey(e.From) && !group.Contains(e.From)
                                                && Math.Abs(Y(e.From, e.FromTerm) - Y(o, e.ToTerm)) <= 1)))
                    continue;
                foreach (var o in group) a.Pos[o] = (a.Pos[o].X, a.Pos[o].Y + dy);
            }

        Tp("lanes");
        // a node with no inputs - Current VI's Path, a constant-like function - stands just before
        // what it feeds, level with the input: nothing holds it, and the compaction slid Cold_10's
        // Current VI's Path to the diagram's left edge, 390 px before its Strip Path (the user's
        // review of 2026-12-02, docs/diagram-layout.md 7y)
        foreach (var n in layoutNodes.Where(n => a.Pos.ContainsKey(n) && !n.IsControlTerminal && !n.IsConstant
                                                 && !n.IsStructure && !n.IsText).ToList())
        {
            // fed by nothing: no wire in, none from the frame's border either (a Dequeue fed by a
            // tunnel went beside Handle ATM Command and squeezed the lanes between them), and small
            if (graph.In(n).Any(e => e.From != n) || graph.LeftEdges.Any(le => le.Node == n)
                || Size(ctx, n).W > 32 || Size(ctx, n).H > 32) continue;
            var outs = graph.Out(n).Where(e => e.To != n && a.Pos.ContainsKey(e.To)).ToList();
            if (outs.Count == 0 || outs.Select(e => e.To).Distinct().Count() != 1) continue;
            var (to, into) = (outs[0].To, outs[0].ToTerm);
            var width = Size(ctx, n).W;
            var nx = a.Pos[to].X - ColumnGap - width;
            if (nx <= a.Pos[n].X) continue;
            var ny = a.Pos[to].Y + TermY(ctx, to, into) - TermY(ctx, n, outs[0].FromTerm);
            var others = a.Pos.Where(kv => kv.Key != n && !kv.Key.IsText)
                .Select(kv => Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y)).ToList();
            var spot = new[] { 0, -8, 8, -16, 16, -24, 24, -32, 32 }
                .Select(dy => (int?)dy).FirstOrDefault(dy => !others.Any(o => o.Overlaps(Extent(ctx, n, nx, ny + dy!.Value), StackGap)));
            if (spot is not { } sd) continue;
            // what hangs on it goes along
            var dxn = nx - a.Pos[n].X;
            var dyn = ny + sd - a.Pos[n].Y;
            var along = (blocks.TryGetValue(n, out var bn) ? bn.Members.Select(m => m.O) : [])
                .Concat(anchored.TryGetValue(n, out var own) ? own : []).Where(a.Pos.ContainsKey).Distinct().ToList();
            foreach (var m in along)
                a.Pos[m] = (a.Pos[m].X + dxn, a.Pos[m].Y + dyn);
            a.Pos[n] = (nx, ny + sd);
        }

        Tp("noinput");
        // two neighbours in a column change places where that crosses fewer data wires: the stack
        // keeps the order the nodes had, and in the ATM consumer the Or, fed from the rail and
        // feeding the stop terminal, stood over the Unbundle By Name, its wires across the
        // Unbundle's (the user's review of 2026-12-02, docs/diagram-layout.md 7v)
        List<((double, double) A, (double, double) B, object, object)> Wires() => layoutNodes.SelectMany(n => graph.Out(n))
            .Where(e => !e.Error && e.From != e.To && a.Pos.ContainsKey(e.From) && a.Pos.ContainsKey(e.To))
            .Select(e => (A: ((double)a.Pos[e.From].X + Size(ctx, e.From).W, (double)a.Pos[e.From].Y + TermY(ctx, e.From, e.FromTerm)),
                          B: ((double)a.Pos[e.To].X, (double)a.Pos[e.To].Y + TermY(ctx, e.To, e.ToTerm)),
                          (object)e.From, (object)e.To)).ToList();
        // and, where they cross as many, the one whose wires - error wires too - climb less: the
        // crossing count sees data wires only, and the Or's are its error input and the stop
        int Travel() => layoutNodes.SelectMany(n => graph.Out(n))
            .Where(e => e.From != e.To && a.Pos.ContainsKey(e.From) && a.Pos.ContainsKey(e.To))
            .Sum(e => Math.Abs(a.Pos[e.From].Y + TermY(ctx, e.From, e.FromTerm) - a.Pos[e.To].Y - TermY(ctx, e.To, e.ToTerm)));
        // TWO INPUT TERMINALS STACKED IN A COLUMN CHANGE PLACES WHERE THE LOWER ONE'S WIRE IS SHUT
        // IN: its consumer stands further right than the upper one's, and a node stands in its
        // row before that consumer. In Verify Account In File the Account Number terminal stood
        // level with Read File, its wire went down, under the node and across the error wire
        // twice, and Accounts File, which Read File takes, came in from above with a step (the
        // user's review of 2026-12-04). The crossing count does not see a node in the way.
        if (TerminalOrder == 1)
            foreach (var (above, _) in colPlans)
            {
                var st = above.Where(n => a.Pos.ContainsKey(n) && n.IsControlTerminal).OrderBy(n => a.Pos[n].Y).ToList();
                DObject? To(DObject o)
                {
                    var outs = graph.Out(o).Where(e => e.To != o && a.Pos.ContainsKey(e.To)).Select(e => e.To).Distinct().ToList();
                    return outs.Count == 1 && !graph.In(o).Any(e => e.From != o) ? outs[0] : null;
                }
                bool Shut(DObject o, DObject to, int y) => a.Pos.Keys.Any(q => q != o && q != to && !q.IsText
                    && Extent(ctx, q, a.Pos[q].X, a.Pos[q].Y) is var b && b.L > a.Pos[o].X && b.R <= a.Pos[to].X && b.T <= y && b.B >= y);
                for (var pass = 0; pass < st.Count; pass++)
                for (var i = 0; i + 1 < st.Count; i++)
                {
                    var (u, l) = (st[i], st[i + 1]);
                    if (To(u) is not { } tu || To(l) is not { } tl || tu == tl || a.Pos[tu].X >= a.Pos[tl].X) continue;
                    var (yu, yl) = (a.Pos[u].Y + Size(ctx, u).H / 2, a.Pos[l].Y + Size(ctx, l).H / 2);
                    if (!Shut(l, tl, yl) || Shut(l, tl, yu)) continue;
                    Trace?.Invoke($"TERMORDER {u.Key} <-> {l.Key}");
                    var (pu, pl) = (a.Pos[u], a.Pos[l]);
                    a.Pos[u] = (pu.X, pl.Y);
                    a.Pos[l] = (pl.X, pu.Y);
                    (st[i], st[i + 1]) = (l, u);
                }
            }
        foreach (var (above, _) in colPlans)
        {
            var stack = above.Where(n => a.Pos.ContainsKey(n) && !n.IsStructure).OrderBy(n => a.Pos[n].Y).ToList();
            // small loose nodes only: a node with a comment or constants hanging on it moves its
            // whole block - Close Module's Module Did Stop went 265 px up with its note, Start
            // Session's Controls branch under the bundle
            bool Loose(DObject o) => !o.IsControlTerminal && Size(ctx, o).H <= SwapMaxH
                                     && (!blocks.TryGetValue(o, out var bl) || bl.Members.Count == 0);
            for (var i = 0; i + 1 < stack.Count; i++)
            {
                var (u, l) = (stack[i], stack[i + 1]);
                if (!Loose(u) || !Loose(l)) continue;
                List<DObject> Grp(DObject o) => blocks.TryGetValue(o, out var b) ? [o, .. b.Members.Select(m => m.O)] : [o];
                Box Span(DObject o) => Box.Union(Grp(o).Where(x => !x.IsText && a.Pos.ContainsKey(x)).Select(x => Extent(ctx, x, a.Pos[x].X, a.Pos[x].Y)));
                var (su, sl) = (Span(u), Span(l));
                var (du, dl) = (sl.B - su.B, su.T - sl.T);          // u to l's bottom, l to u's top
                var before = OrthogonalCrossings(Wires());
                var travel = Travel();
                void Move(DObject o, int dy) { foreach (var x in Grp(o).Where(a.Pos.ContainsKey)) a.Pos[x] = (a.Pos[x].X, a.Pos[x].Y + dy); }
                Move(u, du);
                Move(l, dl);
                var pair = Grp(u).Concat(Grp(l)).ToHashSet();
                var clear = pair.Where(x => !x.IsText && a.Pos.ContainsKey(x)).All(x =>
                    a.Pos.Keys.Where(o => !o.IsText && !pair.Contains(o))
                        .All(o => !Extent(ctx, o, a.Pos[o].X, a.Pos[o].Y).Overlaps(Extent(ctx, x, a.Pos[x].X, a.Pos[x].Y), StackGap)));
                var after = OrthogonalCrossings(Wires());
                if (clear && (after < before || after == before && Travel() <= travel - SwapGain))
                {
                    (stack[i], stack[i + 1]) = (l, u);
                    continue;
                }
                Move(u, -du);
                Move(l, -dl);
            }
        }

        Tp("swapped");
        LabelsBesideAssertions(ctx, graph, a.Pos);
        TerminalsNearTheirNodes(ctx, graph, layoutNodes, a, blocks, anchored, Wires);

        // a control terminal that only feeds a Bundle's cluster input stands where that wire runs:
        // a Lane over the bundle and what hangs over it, so it goes straight and comes down onto
        // the strip. Level with the bundle, Start Session's Session in wired up round the True
        // constant over the node and down (the user's review of 2026-12-01, 7s). Only where the
        // terminal lands on nothing and its run passes nothing
        foreach (var k in layoutNodes.Where(o => o.IsControlTerminal && a.Pos.ContainsKey(o)).ToList())
        {
            var outs = graph.Out(k).Where(e => e.To != k).ToList();
            if (outs.Count != 1 || !graph.In(k).All(e => e.From == k)) continue;
            var (n, into) = (outs[0].To, outs[0].ToTerm);
            if (into is null || !IsTopEntered(n, into) || !a.Pos.ContainsKey(n)) continue;
            var nodeBox = Extent(ctx, n, a.Pos[n].X, a.Pos[n].Y);
            var stripX = a.Pos[n].X + into.Box.L - n.Box.L + into.Box.W / 2;
            var kBox = Extent(ctx, k, a.Pos[k].X, a.Pos[k].Y);
            if (kBox.R >= stripX) continue;
            // what stands over the node's top, between the terminal and the strip, the run passes over
            var overNode = a.Pos.Where(kv => kv.Key != k && kv.Key != n && !kv.Key.IsText)
                .Select(kv => Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y))
                .Where(b => b.T < nodeBox.T && b.B > nodeBox.T - RowGap && b.L < stripX && b.R > kBox.R)
                .ToList();
            var first = Math.Min(nodeBox.T, overNode.Count > 0 ? overNode.Min(b => b.T) : nodeBox.T) - Lane;
            var others = a.Pos.Where(kv => kv.Key != k && !kv.Key.IsText)
                .Select(kv => Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y)).ToList();
            // over what stands in the run, up to MaxRunLift: in Start Session the Index Array's 0
            // stood there, between the terminal and the bundle
            int? found = null;
            for (var run = first; run >= first - MaxRunLift && found is null;)
            {
                var lane = new Box(kBox.R, run - Corridor, stripX - kBox.R, 2 * Corridor);
                var hit = others.Where(b => b != nodeBox && b.Overlaps(lane, 0)).ToList();
                var risen = kBox.Offset(0, run - (a.Pos[k].Y + TermY(ctx, k, null)));
                if (hit.Count == 0 && !others.Any(b => b.Overlaps(risen, StackGap))) found = run;
                else run = hit.Count > 0 ? hit.Min(b => b.T) - Lane : run - 2;
            }
            if (found is not { } at) continue;
            var dy = at - (a.Pos[k].Y + TermY(ctx, k, null));
            if (dy >= 0) continue;
            a.Pos[k] = (a.Pos[k].X, a.Pos[k].Y + dy);
        }

        var dataWires = layoutNodes.SelectMany(n => graph.Out(n))
            .Where(e => !e.Error && e.From != e.To && a.Pos.ContainsKey(e.From) && a.Pos.ContainsKey(e.To))
            .Select(e => (A: ((double)a.Pos[e.From].X + Size(ctx, e.From).W, (double)a.Pos[e.From].Y + TermY(ctx, e.From, e.FromTerm)),
                          B: ((double)a.Pos[e.To].X, (double)a.Pos[e.To].Y + TermY(ctx, e.To, e.ToTerm)),
                          (object)e.From, (object)e.To)).ToList();
        score = (OrthogonalCrossings(dataWires), dataWires.Sum(w => Math.Abs(w.A.Item2 - w.B.Item2)));
        (a.Crossings, a.Backward) = Quality(ctx, graph, a);

        // a comment never becomes the leftmost thing on the diagram: the arrangement starts at its
        // leftmost object, so a comment hanging further left than any code moved ALL the code right
        // behind empty diagram - 172 px in DQMH's Initialize frame. Slid right to where the code
        // starts, at the nearest height where it lands on nothing - level with where it was it
        // touched the Initialize frame's Initial Message constant 4 px above it
        var codeBoxes = a.Pos.Where(kv => !kv.Key.IsText).Select(kv => Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y)).ToList();
        if (codeBoxes.Count > 0)
        {
            var codeL = codeBoxes.Min(b => b.L);
            foreach (var t in a.Pos.Keys.Where(o => o.IsText && !a.Notes.Contains(o)).ToList())
            {
                var e = Extent(ctx, t, a.Pos[t].X, a.Pos[t].Y);
                if (e.L >= codeL) continue;
                var others = a.Pos.Where(kv => kv.Key != t).Select(kv => Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y)).ToList();
                int? found = null;
                for (var k = 0; k <= 40 && found is null; k++)
                {
                    var dy = (k % 2 == 0 ? 1 : -1) * ((k + 1) / 2) * 4;
                    if (!others.Any(b => b.Overlaps(e.Offset(codeL - e.L, dy), LabelGap))) found = dy;
                }
                // the code is dense there: above all of it, which costs a line of height where
                // staying put cost the comment's width - 142 px in the Initialize frame
                if (found is null)
                {
                    var top = others.Min(b => b.T);
                    for (var y = top - e.H - LabelGap; found is null && y > top - 400; y -= 4)
                        if (!others.Any(b => b.Overlaps(e.Offset(codeL - e.L, y - e.T), LabelGap))) found = y - e.T;
                }
                if (found is { } fy) a.Pos[t] = (a.Pos[t].X + codeL - e.L, a.Pos[t].Y + fy);
            }
        }

        // a comment that alone makes the diagram larger goes inside it: to the nearest free place
        // within what the code takes anyway, off every object and the wires' boxes. Cold_10's
        // "Producer sends commands; consumer runs them" stood at the left edge, 80 px before the
        // code (the user's review of 2026-12-02, docs/diagram-layout.md 7y)
        if (d.Owner is null)
        {
            var wiresNow = WireBoxes(ctx, graph, nodes, a.Pos).Select(w => w.B).ToList();
            // a comment hung on a node stays in that node's region, within AnchorReach of it - it
            // says something about that code; a free note may go anywhere inside (the user's
            // review of 2026-12-02, 7z). A note over Send Block and Wait's controls came down
            // among their wires, so wires' boxes stay out of bounds for every comment
            foreach (var t in a.Pos.Keys.Where(o => o.IsText && !a.Notes.Contains(o)).ToList())
            {
                var e = Extent(ctx, t, a.Pos[t].X, a.Pos[t].Y);
                var rest = a.Pos.Where(kv => kv.Key != t).Select(kv => Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y)).ToList();
                if (rest.Count == 0) continue;
                var box = Box.Union(rest);
                var hungOn = anchored.FirstOrDefault(kv => kv.Value.Contains(t)).Key;
                if (e.L >= box.L && e.R <= box.R && e.T >= box.T && e.B <= box.B)
                {
                    // a free note inside the code goes up into free room at the top, where a reader
                    // starts: Cold_10's "Producer sends commands; consumer runs them" stood under
                    // the code at the bottom left with the top left empty (the user's review of
                    // 2026-12-02, docs/diagram-layout.md 7ac)
                    // One hung on a whole structure or on a constant counts as free: such a note
                    // describes the program, not that object - the producer note hung on the Right
                    // Buttons reference only because it sat nearest to it
                    if (freeNotes.Contains(t) || hungOn is null || hungOn.IsStructure || hungOn.IsConstant)
                        foreach (var (w, h) in CommentSizes(t, oneLine: true))
                        {
                            (int X, int Y)? up = null;
                            for (var cy = box.T; up is null && cy + h <= e.T - NoteRise; cy += 4)
                                for (var cx = box.L; up is null && cx + w <= box.R; cx += 8)
                                {
                                    var c = new Box(cx, cy, w, h);
                                    if (!rest.Any(r => r.Overlaps(c, LabelGap)) && !wiresNow.Any(wb => wb.Overlaps(c, LabelGap)))
                                        up = (cx, cy);
                                }
                            if (up is not { } u) continue;
                            if ((w, h) != (t.Box.W, t.Box.H)) ctx.TextSizes[t] = (w, h);
                            a.Pos[t] = (a.Pos[t].X + u.X - e.L, a.Pos[t].Y + u.Y - e.T);
                            break;
                        }
                    continue;
                }
                Box? region = hungOn is not null && a.Pos.ContainsKey(hungOn) && !freeNotes.Contains(t)
                    ? Extent(ctx, hungOn, a.Pos[hungOn].X, a.Pos[hungOn].Y) is var ob
                        ? new Box(ob.L - AnchorReach, ob.T - AnchorReach, ob.W + 2 * AnchorReach, ob.H + 2 * AnchorReach) : null
                    : null;
                // at its own size first, else wrapped to another width (7z)
                foreach (var (w, h) in CommentSizes(t, oneLine: true))
                {
                    if (w > box.W || h > box.H) continue;
                    (int X, int Y)? best = null;
                    var bestD = long.MaxValue;
                    for (var cy = box.T; cy + h <= box.B; cy += 4)
                        for (var cx = box.L; cx + w <= box.R; cx += 8)
                        {
                            var c = new Box(cx, cy, w, h);
                            if (region is { } rg && !(c.L >= rg.L && c.R <= rg.R && c.T >= rg.T && c.B <= rg.B)) continue;
                            if (rest.Any(r => r.Overlaps(c, LabelGap)) || wiresNow.Any(wb => wb.Overlaps(c))) continue;
                            var dist = (long)(cx - e.L) * (cx - e.L) + (long)(cy - e.T) * (cy - e.T);
                            if (dist < bestD) { bestD = dist; best = (cx, cy); }
                        }
                    if (best is not { } p) continue;
                    if ((w, h) != (t.Box.W, t.Box.H)) ctx.TextSizes[t] = (w, h);
                    a.Pos[t] = (a.Pos[t].X + p.X - e.L, a.Pos[t].Y + p.Y - e.T);
                    break;
                }
            }
        }

        if (Trace is not null && d.Id == Environment.GetEnvironmentVariable("LO_TRACE_DIAG"))
            Trace($"POS {d.Id} diag={diagonal} railY={railY} " + string.Join(" ", a.Pos.Select(kv => $"{kv.Key.Key.Split('#')[1]}:{Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y)}{(a.Pinned.Contains(kv.Key) ? "P" : "")}")));
        // normalise to (0,0)
        var boxes = a.Pos.Select(kv => Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y)).ToList();
        // A LANE FOR THE WIRE THAT PASSES A STRUCTURE: a wire from a node left of a structure to
        // one right of it, with the structure standing between their rows, has to go round it -
        // and inside a frame the content ends at the structure's edge, so the router found no
        // way under a case structure and took the wire over its top, through its label (the
        // user's review of 2026-12-04, the Message Handling Loop of a DQMH Main.vi). The side
        // nearer to the two nodes gets BypassLane px of room.
        if (BypassLane > 0 && d.Owner is not null)
            foreach (var st in a.Pos.Keys.Where(o => o.IsStructure).ToList())
            {
                var sb = Extent(ctx, st, a.Pos[st].X, a.Pos[st].Y);
                foreach (var ed in nodes.SelectMany(n => graph.Out(n)))
                {
                    if (ed.From == st || ed.To == st || !a.Pos.ContainsKey(ed.From) || !a.Pos.ContainsKey(ed.To)) continue;
                    var fb = Extent(ctx, ed.From, a.Pos[ed.From].X, a.Pos[ed.From].Y);
                    var tb = Extent(ctx, ed.To, a.Pos[ed.To].X, a.Pos[ed.To].Y);
                    if (fb.R > sb.L || tb.L < sb.R) continue;
                    var fy = fb.T + fb.H / 2;
                    var ty = tb.T + tb.H / 2;
                    if (Math.Max(fy, ty) <= sb.T || Math.Min(fy, ty) >= sb.B) continue;
                    var below = sb.B - fy + sb.B - ty <= fy - sb.T + ty - sb.T;
                    if (ctx.Lane.ContainsKey(st)) break;
                    ctx.Lane[st] = below ? (0, BypassLane) : (BypassLane, 0);
                    boxes.Add(below ? new Box(sb.L, sb.B, 1, BypassLane) : new Box(sb.L, sb.T - BypassLane, 1, BypassLane));
                    break;
                }
            }
        var all = Box.Union(boxes);
        var moved = a.Pos.Keys.ToList();
        // in a frame the wires from and to the border cross its inset the same way
        var leadIn = d.Owner is null ? 0 : Lanes(-1) + extraGap;
        var leadOut = d.Owner is null ? 0 : Lanes(colPlans.Count - 1);
        foreach (var o in moved) a.Pos[o] = (a.Pos[o].X - all.L + leadIn, a.Pos[o].Y - all.T);
        a.W = all.W + leadIn + leadOut;
        a.H = all.H;
        if (anyRail) a.Rail = railY - all.T;
        return a;
    }

    /// <summary>How far from the node it is wired to a terminal may stand before it moves up to it (7af).</summary>
    public static int ControlReach = 64;
    public static int GroupTerminals = 1;
    public static Action<string>? Trace;
    public static int BalanceColumns = 1;
    public static int BalanceBest = 1;
    public static int BalanceReach = 1;
    public static int BalanceNew = 1;
    public static int RailSlack = 0;
    public static int FoldFrames = 0;
    public static int NotesTop = 1;
    public static int FoldTopRoom = 0;
    public static int RailNotes = 1;
    public static int FoldPenalty = 20;
    public static int FoldStep = 20;
    public static int FoldIndent = 28;
    public static int FoldGap = 30;
    public static int TopSources = 1;
    /// <summary>A test's assertions in one column (<see cref="Assertions"/>).</summary>
    public static int AssertColumn = 1;

    /// <summary>Px up or down its column an assertion's label may stand off it.</summary>
    public static int LabelReach = 120;

    /// <summary>Px left of its assertion from which a label counts as standing far off.</summary>
    public static int LabelFar = 80;
    public static int TopLoose = 1;
    /// <summary>The 7af rule of 2026-12-03 back, for measuring: a terminal moves to its node when the
    /// data wires cross NO MORE than before. Per thread, so a measuring test leaves the others alone.</summary>
    [ThreadStatic] public static bool TerminalMovesWithoutGain;

    /// <summary>Code at least this wide makes a diagram COMPLEX, where terminals stand by their
    /// nodes (7af); narrower code with no structure keeps them at the edges (7an).</summary>
    public static int TerminalLongReach = 1000;

    /// <summary>Whether a terminal's move towards its node pays: controls are typically left and
    /// indicators right. Where its wire from the edge would cross the code - a structure, a long
    /// stretch - the move is taken when no more data wires cross (7af); in a simple diagram only
    /// when at least TerminalSimpleGain fewer cross (the user's review of 2026-12-10,
    /// docs/diagram-layout.md 7an).</summary>
    private static bool Gained(int after, int before, bool complex) =>
        complex || TerminalMovesWithoutGain ? after <= before : after <= before - TerminalSimpleGain;

    /// <summary>The crossings a terminal's move must save in a simple diagram (7an).</summary>
    public static int TerminalSimpleGain = 2;

    /// <summary>
    /// A control terminal stands just before the node that reads it, an indicator just after the
    /// node that writes it - level with the terminal it is wired to, or else under or over that
    /// node - as a LabVIEW developer draws them; not in a column of all controls at the left edge
    /// and one of all indicators at the right, from which every wire ran across the code (the
    /// user's reference layouts, a customer project's GUI and login libraries, docs/diagram-layout.md 7af). Only
    /// where the spot is free, off the straight runs of other wires, and no more data wires cross
    /// than before. `error in` and `error out` stay where the rail starts and ends.
    /// </summary>
    private static void TerminalsNearTheirNodes(Context ctx, Graph graph, List<DObject> layoutNodes, Arrangement a,
        Dictionary<DObject, Block> blocks, Dictionary<DObject, List<DObject>> anchored,
        Func<List<((double, double) A, (double, double) B, object, object)>> wires)
    {
        (DObject N, Term? NTerm, Term? KTerm)? TargetOf(DObject k, bool source)
        {
            var edges = source
                ? graph.Out(k).Where(e => e.To != k && a.Pos.ContainsKey(e.To) && !e.To.IsText).ToList()
                : graph.In(k).Where(e => e.From != k && a.Pos.ContainsKey(e.From) && !e.From.IsText).ToList();
            if (edges.Count == 0) return null;
            var e0 = source ? edges.OrderBy(e => a.Pos[e.To].X).ThenBy(e => a.Pos[e.To].Y).First()
                            : edges.OrderByDescending(e => a.Pos[e.From].X + Size(ctx, e.From).W).First();
            return source ? (e0.To, e0.ToTerm, e0.FromTerm) : (e0.From, e0.FromTerm, e0.ToTerm);
        }

        static bool Packed(List<int> ys, int h)
        {
            var s = ys.OrderBy(y => y).ToList();
            return s.Zip(s.Skip(1)).Any(p => p.Second - p.First < h + TerminalGap);
        }

        // a COMPLEX diagram - one holding a structure, or code wider than TerminalLongReach - is where
        // a terminal by its node is the simpler drawing (7af); in a simple one, a short chain of
        // nodes, controls stay left and indicators right unless a move saves crossings (UDP Session
        // Loopback.vi, the user's review of 2026-12-10, 7an). Decided once for the whole diagram: per
        // terminal, the DQMH request VIs moved half their group and crossed 2 wires where 7af crossed 0
        var code = a.Pos.Where(kv => !kv.Key.IsControlTerminal && !kv.Key.IsText)
            .Select(kv => Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y)).ToList();
        var complex = code.Any(b => b.W > 0) && (a.Pos.Keys.Any(o => o.IsStructure)
                                                 || code.Max(b => b.R) - code.Min(b => b.L) >= TerminalLongReach);

        foreach (var source in new[] { true, false })
        {
            var order = layoutNodes.Where(k => k.IsControlTerminal && k.OwnSource == source && a.Pos.ContainsKey(k)
                                                && !IsError(k.OwnName)
                                                && (source ? graph.In(k).All(e => e.From == k) : graph.Out(k).All(e => e.To == k)))
                .OrderByDescending(k => a.Pos[k].Y).ToList();
            // a COLUMN of terminals all wired to one node - the references into an In Place
            // Element's border nodes, the inputs of a Bundle - moves as one block or stays: pulled
            // one by one, the terminals the node's input pitch had no room for went into a second
            // column, and wires crossed (InitTSRefs of a DQMH Main, 12 references, 7ah)
            var grouped = new HashSet<DObject>();
            foreach (var g in order.Select(k => (K: k, T: TargetOf(k, source)))
                         .Where(x => x.T is not null)
                         .GroupBy(x => (x.T!.Value.N, Edge: source ? a.Pos[x.K].X + Size(ctx, x.K).W : a.Pos[x.K].X))
                         .Where(g => GroupTerminals == 1 && g.Count() >= 2
                                     // only where the node's inputs stand closer than the terminals
                                     // can stack: elsewhere each one finds its own level (StateMachine
                                     // of the login popup crossed 6 wires more when they all went together)
                                     && Packed(g.Select(x => a.Pos[g.Key.N].Y + TermY(ctx, g.Key.N, x.T!.Value.NTerm)).ToList(),
                                               g.Min(x => Size(ctx, x.K).H))))
            {
                var ks = g.Select(x => x.K).ToList();
                grouped.UnionWith(ks);
                var n = g.Key.N;
                var nx = source ? a.Pos[n].X - ColumnGap : a.Pos[n].X + Size(ctx, n).W + ColumnGap;
                var dx = nx - g.Key.Edge;
                if (Math.Abs(dx) <= ControlReach || (source ? dx < 0 : dx > 0)) continue;
                var along = ks.SelectMany(k => (blocks.TryGetValue(k, out var bk) ? bk.Members.Select(m => m.O) : [])
                        .Concat(anchored.TryGetValue(k, out var own) ? own : []).Append(k))
                    .Where(a.Pos.ContainsKey).Distinct().ToList();
                var others = a.Pos.Where(kv => !along.Contains(kv.Key))
                    .Select(kv => (O: kv.Key, B: Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y))).ToList();
                var runs = WireBoxes(ctx, graph, layoutNodes, a.Pos).Where(w => w.B.H <= 8 && !w.Ends.Any(along.Contains))
                    .Select(w => w.B).ToList();
                var before = OrthogonalCrossings(wires());
                var old = along.ToDictionary(m => m, m => a.Pos[m]);
                // the whole way, or in steps back towards where the column stood
                foreach (var step in new[] { dx, dx * 3 / 4, dx / 2 })
                {
                    if (Math.Abs(step) <= ControlReach) break;
                    var boxes = along.Select(m => Extent(ctx, m, old[m].X + step, old[m].Y)).ToList();
                    if (boxes.Any(b => others.Any(o => o.B.Overlaps(b, StackGap)) || runs.Any(r => r.Overlaps(b, Corridor)))) continue;
                    foreach (var m in along) a.Pos[m] = (old[m].X + step, old[m].Y);
                    if (Gained(OrthogonalCrossings(wires()), before, complex)) break;
                    foreach (var m in along) a.Pos[m] = old[m];
                }
            }
            foreach (var k in order.Where(k => !grouped.Contains(k)))
            {
                var edges = source
                    ? graph.Out(k).Where(e => e.To != k && a.Pos.ContainsKey(e.To) && !e.To.IsText).ToList()
                    : graph.In(k).Where(e => e.From != k && a.Pos.ContainsKey(e.From) && !e.From.IsText).ToList();
                if (edges.Count == 0) continue;
                // a control goes to its first reader; an indicator to its writer
                var e0 = source ? edges.OrderBy(e => a.Pos[e.To].X).ThenBy(e => a.Pos[e.To].Y).First()
                                : edges.OrderByDescending(e => a.Pos[e.From].X + Size(ctx, e.From).W).First();
                var (n, nTerm, kTerm) = source ? (e0.To, e0.ToTerm, e0.FromTerm) : (e0.From, e0.FromTerm, e0.ToTerm);
                var size = Size(ctx, k);
                var nSize = Size(ctx, n);
                var nx = source ? a.Pos[n].X - ColumnGap - size.W : a.Pos[n].X + nSize.W + ColumnGap;
                if (source ? nx - a.Pos[k].X <= ControlReach : a.Pos[k].X - nx <= ControlReach) continue;
                var ny = a.Pos[n].Y + TermY(ctx, n, nTerm) - TermY(ctx, k, kTerm);
                var along = (blocks.TryGetValue(k, out var bk) ? bk.Members.Select(m => m.O) : [])
                    .Concat(anchored.TryGetValue(k, out var own) ? own : []).Where(a.Pos.ContainsKey).Distinct().ToList();
                // comments are obstacles too: one moved into DQMH's note over the frame (7af)
                var others = a.Pos.Where(kv => kv.Key != k && !along.Contains(kv.Key))
                    .Select(kv => (O: kv.Key, B: Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y))).ToList();
                // straight runs of other wires - the rail above all - are no place for a terminal
                var runs = WireBoxes(ctx, graph, layoutNodes, a.Pos).Where(w => w.B.H <= 8 && !w.Ends.Contains(k))
                    .Select(w => w.B).ToList();
                var before = OrthogonalCrossings(wires());
                var old = a.Pos[k];
                // level first, then under or over the node: a control's right edge before the
                // node's left one, an indicator's left edge after its right one, as the reference
                // draws a terminal into a row of tall nodes
                var nBox = Extent(ctx, n, a.Pos[n].X, a.Pos[n].Y);
                var ux = source ? a.Pos[n].X - size.W - 2 * StackGap : a.Pos[n].X + nSize.W + 2 * StackGap;
                var kTop = Extent(ctx, k, ux, 0);
                var spots = new[] { 0, -8, 8, -16, 16, -24, 24, -32, 32 }.Select(dy => (X: nx, Y: ny + dy))
                    .Concat(Enumerable.Range(0, 7).Select(i => (X: ux, Y: nBox.B + RowGap + 8 * i - kTop.T)))
                    .Concat(Enumerable.Range(0, 7).Select(i => (X: ux, Y: nBox.T - RowGap - 8 * i - kTop.B)))
                    .ToList();
                (int X, int Y)? found = null;
                foreach (var (sx, sy) in spots)
                {
                    var spot = Extent(ctx, k, sx, sy);
                    if ((source ? sx <= old.X : sx >= old.X) || others.Any(o => o.B.Overlaps(spot, StackGap))
                        || runs.Any(r => r.Overlaps(spot, Corridor))) continue;
                    // and its own wire runs past nothing: out of the terminal, a turn, into the node
                    // (a control's wire ran through the Samples constant of Evaluate TDMS File)
                    var yk = sy + TermY(ctx, k, kTerm);
                    var yn = a.Pos[n].Y + TermY(ctx, n, nTerm);
                    var (x1, x2) = source ? (sx + size.W, a.Pos[n].X) : (a.Pos[n].X + nSize.W, sx);
                    var xt = source ? Math.Max(x1, x2 - 2 * StackGap) : Math.Min(x1 + 2 * StackGap, x2);
                    Box[] run = source
                        ? [new Box(x1, yk - 1, xt - x1, 2), new Box(xt - 1, Math.Min(yk, yn), 2, Math.Abs(yk - yn)), new Box(xt, yn - 1, x2 - xt, 2)]
                        : [new Box(x1, yn - 1, xt - x1, 2), new Box(xt - 1, Math.Min(yk, yn), 2, Math.Abs(yk - yn)), new Box(xt, yk - 1, x2 - xt, 2)];
                    if (others.Any(o => o.O != n && run.Any(r => r.W > 0 && r.H > 0 && r.Overlaps(o.B, 1)))) continue;
                    a.Pos[k] = (sx, sy);
                    var after = OrthogonalCrossings(wires());
                    a.Pos[k] = old;
                    if (Gained(after, before, complex)) { found = (sx, sy); break; }
                }
                if (found is not { } at) continue;
                var (dxn, dyn) = (at.X - old.X, at.Y - old.Y);
                foreach (var m in along) a.Pos[m] = (a.Pos[m].X + dxn, a.Pos[m].Y + dyn);
                a.Pos[k] = at;
            }
        }
    }

    /// <summary>Where each wire will run: inside the box its two ends span, a line when they are
    /// level. CleanUpWire picks the turn, so nothing finer is known before it ran.</summary>
    private static List<(Box B, DObject[] Ends)> WireBoxes(Context ctx, Graph g, List<DObject> nodes,
                                                         Dictionary<DObject, (int X, int Y)> pos)
    {
        var list = new List<(Box, DObject[])>();
        foreach (var e in nodes.SelectMany(n => g.Out(n)))
        {
            if (e.From == e.To || !pos.TryGetValue(e.From, out var ps) || !pos.TryGetValue(e.To, out var pt)) continue;
            var xs = ps.X + Size(ctx, e.From).W;
            var xt = pt.X;
            var ys = ps.Y + TermY(ctx, e.From, e.FromTerm);
            var yt = pt.Y + TermY(ctx, e.To, e.ToTerm);
            var l = Math.Min(xs, xt);
            list.Add((new Box(l, Math.Min(ys, yt) - 2, Math.Max(xs, xt) - l, Math.Abs(ys - yt) + 4), [e.From, e.To]));
        }
        return list;
    }

    /// <summary>
    /// A comment's place near its node: where it is, unless it covers a node or a wire - then the
    /// nearest place above or below, or at either end of the node's top or bottom, that covers
    /// nothing; failing that, the one that covers fewest wires. Nodes are never covered.
    /// </summary>
    private static Box PlaceComment(Box start, Box anchor, List<Box> objects, List<Box> wires)
    {
        var w = start.W;
        var h = start.H;
        var candidates = new List<Box> { start };
        for (var k = 1; k * 6 <= MaxLift; k++)
        {
            candidates.Add(start.Offset(0, -k * 6));
            candidates.Add(start.Offset(0, k * 6));
        }
        foreach (var x in new[] { anchor.L, anchor.R - w, anchor.L + (anchor.W - w) / 2 })
            for (var k = 0; k * 6 <= 60; k++)
            {
                candidates.Add(new Box(x, anchor.T - h - LabelGap - k * 6, w, h));
                candidates.Add(new Box(x, anchor.B + LabelGap + k * 6, w, h));
            }
        var best = start;
        var bestCost = long.MaxValue;
        // a comment that reaches past the code makes the diagram bigger by that much, wider most of
        // all: DQMH's "If the module is running standalone ..." kept its place right of its subVI and
        // made the Error frame's inner case 260 px wider, with room for it above the code (the
        // user's review, 2026-10-18)
        var code = objects.Count == 0 ? (Box?)null : Box.Union(objects);
        int Growth(Box c) => code is not { } k ? 0
            : 3 * (Math.Max(0, c.R - k.R) + Math.Max(0, k.L - c.L)) + 2 * (Math.Max(0, k.T - c.T) + Math.Max(0, c.B - k.B));
        foreach (var c in candidates)
        {
            if (objects.Any(o => o.Overlaps(c, 4))) continue;
            var cost = wires.Count(b => b.Overlaps(c, 1)) * 10_000L + Math.Abs(c.L - start.L) + Math.Abs(c.T - start.T) + Growth(c);
            if (cost < bestCost) { bestCost = cost; best = c; }
        }
        return best;
    }

    /// <summary>
    /// A wire that passes nodes on its way runs at the height of one of its ends - CleanUpWire
    /// turns it just after its source or just before its target - and is drawn through whatever
    /// stands at that height: LayoutCheck Main's TDMS File Path wire ran through the Samples array
    /// constant hanging on Create User Event. Where both heights are blocked, what blocks one of
    /// them moves clear of it, the shorter way: a hanging constant alone, a free node with what
    /// hangs on it. A wire crossing another reads; a wire through a constant does not.
    /// </summary>
    private static void ClearCorridors(Context ctx, Graph g, List<DObject> nodes, Dictionary<DObject, Block> blocks,
                                       Dictionary<DObject, (int X, int Y)> pos, HashSet<DObject> onRail)
    {
        var owner = new Dictionary<DObject, DObject>();
        foreach (var (n, b) in blocks)
            foreach (var m in b.Members) owner[m.O] = n;
        // what moves as one: a node with all that hangs on it, or one hanging constant alone
        List<DObject> Group(DObject o) => blocks.TryGetValue(o, out var b) ? [o, .. b.Members.Select(m => m.O)] : [o];
        bool Movable(DObject o) => owner.ContainsKey(o)
            ? o.IsConstant
            : !o.IsStructure && !o.IsControlTerminal && !onRail.Contains(o) && !o.IsText;
        Box Ext(DObject o) => Extent(ctx, o, pos[o].X, pos[o].Y);

        var edges = nodes.SelectMany(n => g.Out(n))
            .Where(e => e.From != e.To && pos.ContainsKey(e.From) && pos.ContainsKey(e.To))
            .Select(e => (E: e, Xs: pos[e.From].X + Size(ctx, e.From).W, Xt: pos[e.To].X))
            .Where(t => t.Xt - t.Xs > 2 * ColumnGap)
            .OrderByDescending(t => t.Xt - t.Xs).ToList();
        foreach (var (e, xs, xt) in edges)
        {
            List<DObject> Hits(int y) => pos.Keys
                .Where(o => !o.IsText && o != e.From && o != e.To && !(owner.TryGetValue(o, out var w) && w == e.From))
                .Where(o => { var b = Ext(o); return b.R > xs + 2 && b.L < xt - 2 && b.T < y + Corridor && b.B > y - Corridor; })
                .ToList();
            var ys = pos[e.From].Y + TermY(ctx, e.From, e.FromTerm);
            var yt = pos[e.To].Y + TermY(ctx, e.To, e.ToTerm);
            var hs = Hits(ys);
            var ht = Hits(yt);
            if (hs.Count == 0 || ht.Count == 0) continue;
            foreach (var (y, hits) in new[] { (yt, ht), (ys, hs) }.OrderBy(p => p.Item2.Count))
                if (MoveClear(y, hits)) break;
        }

        // a wire from the frame's LEFT border runs at the height of what it feeds: its port is
        // levelled with that terminal. In DQMH's Verify Account frame the Message Queue wire ran
        // at the Bundle's height into the Enqueue Message beside it, and LabVIEW took it down
        // under the rail and back up (the user's review of ATM_DQMH_Cold, 2026-10-19)
        if (nodes.Count > 0 && g.LeftEdges.Count > 0)
        {
            var x0 = pos.Values.Min(p => p.X);
            foreach (var (k, term) in g.LeftEdges)
            {
                if (!pos.ContainsKey(k) || g.LeftEdges.Count(le => le.Term.Wire == term.Wire) > 1) continue;
                var xt = pos[k].X;
                var y = pos[k].Y + TermY(ctx, k, term.Term);
                var hits = pos.Keys
                    .Where(o => !o.IsText && o != k && !(owner.TryGetValue(o, out var w) && w == k))
                    .Where(o => { var b = Ext(o); return b.R > x0 && b.L < xt - 2 && b.T < y + Corridor && b.B > y - Corridor; })
                    .ToList();
                // a small step only: in the Stop Module frame the Bundle By Name went 32 px down,
                // under the Event Data Node's rows that feed it (2026-10-20)
                if (hits.Count > 0) MoveClear(y, hits, RowGap);
            }
        }

        bool MoveClear(int y, List<DObject> hits, int reach = int.MaxValue)
        {
            if (!hits.All(Movable)) return false;
            var moves = new Dictionary<DObject, int>();
            foreach (var key in hits.Distinct())
            {
                var grp = Group(key);
                var box = Box.Union(grp.Where(o => !o.IsText).Select(Ext));
                var gap = owner.ContainsKey(key) ? StackGap : RowGap / 2;
                var up = y - Corridor - box.B;
                var down = y + Corridor - box.T;
                foreach (var dy in Math.Abs(up) <= Math.Abs(down) ? new[] { up, down } : [down, up])
                {
                    if (Math.Abs(dy) > reach) continue;
                    var shifted = grp.Where(o => !o.IsText).Select(o => Ext(o).Offset(0, dy)).ToList();
                    if (pos.Keys.Any(o => !o.IsText && !grp.Contains(o) && shifted.Any(sb => sb.Overlaps(Ext(o), gap))))
                        continue;
                    moves[key] = dy;
                    break;
                }
                if (!moves.ContainsKey(key)) return false;
            }
            foreach (var (key, dy) in moves)
                foreach (var o in Group(key)) pos[o] = (pos[o].X, pos[o].Y + dy);
            return true;
        }
    }

    /// <summary>
    /// A constant over its node keeps a little room from the wires coming into that node: the
    /// Event Data Node's Account Number wire ran level with the top of Get Balance's cluster
    /// constant and down its left side, touching it (the user's review, 2026-10-20). Where a wire
    /// into the node runs within WireClear of the constant's top or bottom, the constant moves away
    /// from it - down while it stays StackGap over the node, else up.
    /// </summary>
    private static void OverNodeOffWires(Context ctx, Graph g, Dictionary<DObject, Block> blocks,
                                         Dictionary<DObject, (int X, int Y)> pos)
    {
        foreach (var (n, b) in blocks)
            foreach (var c in b.OverNode)
            {
                if (!pos.ContainsKey(n) || !pos.ContainsKey(c)) continue;
                var rows = g.In(n).Where(e => e.From != n && e.From != c && pos.ContainsKey(e.From))
                    .Select(e => pos[e.From].Y + TermY(ctx, e.From, e.FromTerm))
                    // a wire from the left border runs at the height of the terminal it feeds
                    .Concat(g.LeftEdges.Where(le => le.Node == n).Select(le => pos[n].Y + TermY(ctx, n, le.Term.Term)))
                    .ToList();
                var cb = Extent(ctx, c, pos[c].X, pos[c].Y);
                bool Touches(Box k) => rows.Any(y => AlongEdge(y, k));
                if (!Touches(cb)) continue;
                var nodeTop = Extent(ctx, n, pos[n].X, pos[n].Y).T;
                int? best = null;
                for (var d = 1; d <= MaxLift && best is null; d++)
                    foreach (var dy in new[] { d, -d })
                    {
                        var k = cb.Offset(0, dy);
                        if (k.B + StackGap > nodeTop || Touches(k)) continue;
                        best = dy;
                        break;
                    }
                if (best is { } m) pos[c] = (pos[c].X, pos[c].Y + m);
            }
    }

    /// <summary>
    /// The same for the wires out of an event frame's Event Data Node, which is not laid out - it
    /// stays on the border, at its height below the structure's top - so its wires are in no graph:
    /// once the frame's place in the structure is known, a constant over a Bundle that one of them
    /// feeds moves away from it.
    /// </summary>
    /// <summary>A wire at <paramref name="y"/> runs along the top or bottom edge of <paramref name="k"/>,
    /// closer than WireClear: one well inside the box's height ends beside it, left of it.</summary>
    private static bool AlongEdge(int y, Box k) =>
        Math.Abs(y - k.T) < WireClear + 2 || Math.Abs(y - k.B) < WireClear + 2;

    private static void DataNodeOffConstants(Context ctx, DObject s, StructShape shape)
    {
        foreach (var (f, (a, dy)) in shape.Frames)
        {
            var data = f.Objects.FirstOrDefault(o => IsBorderNode(f, o) && IsEventDataNode(o));
            if (data is null) continue;
            var outs = data.Terms.Where(t => t.Source && t.Box.W > 0).ToList();
            foreach (var n in f.Objects.Where(o => o.Class is "Bundler" or "NamedBundler" && a.Pos.ContainsKey(o)))
            {
                var top = n.Terms.FirstOrDefault(t => IsTopEntered(n, t));
                if (top is null) continue;
                bool Joins(Wire w, Term t) => w.Ends.Any(e => e.X == t.Box.L && e.Y == t.Box.T);
                var c = f.Objects.FirstOrDefault(o => o.IsConstant && a.Pos.ContainsKey(o)
                    && f.Wires.Any(w => Joins(w, top) && w.Ends.Any(e => o.Box.Contains(e.X, e.Y, 2))));
                if (c is null) continue;
                // in the frame's content coordinates
                var rows = outs.Where(t => f.Wires.Any(w => Joins(w, t) && n.Terms.Any(nt => Joins(w, nt))))
                               .Select(t => t.Box.T + t.Box.H / 2 - s.Box.T - shape.Top - dy).ToList();
                if (rows.Count == 0 || a.Pinned.Contains(c)) continue;
                var cb = Extent(ctx, c, a.Pos[c].X, a.Pos[c].Y);
                bool Touches(Box k) => rows.Any(y => AlongEdge(y, k));
                if (!Touches(cb)) continue;
                // the constant alone, between the wire and its node or up into the band the shared
                // rail leaves above this frame's code. Moving the Bundle with it was tried: in the
                // Stop Module frame it went down under the Event Data Node's rows and took the
                // Message Queue wire round it (2026-10-20)
                var nodeTop = Extent(ctx, n, a.Pos[n].X, a.Pos[n].Y).T;
                bool Clear(List<DObject> moving, int k) => a.Pos.Where(kv => !moving.Contains(kv.Key))
                    .Select(kv => Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y + (a.Pinned.Contains(kv.Key) ? -dy : 0)))
                    .All(o => moving.All(mo => !o.Overlaps(Extent(ctx, mo, a.Pos[mo].X, a.Pos[mo].Y + k), StackGap)));
                // nor into the run of a wire from the left border, where the Message Queue runs
                var runs = shape.Ports.Where(q => q.Left && !q.Error).Select(q => q.RelY - shape.Top - dy).ToList();
                int Off(List<DObject> moving, int k, int y) => moving.Min(o =>
                {
                    var b = Extent(ctx, o, a.Pos[o].X, a.Pos[o].Y + k);
                    return y < b.T ? b.T - y : y > b.B ? y - b.B : 0;
                });
                // closer to a run than Corridor, and closer than it was
                bool IntoRun(List<DObject> moving, int k) =>
                    runs.Any(y => Off(moving, k, y) < Corridor + 2 && Off(moving, k, y) < Off(moving, 0, y));
                int? found = null;
                for (var d = 1; d <= 2 * RowGap && found is null; d++)
                    foreach (var k in new[] { d, -d })
                    {
                        var kb = cb.Offset(0, k);
                        if (kb.B + StackGap > nodeTop || kb.T < -dy || Touches(kb) || !Clear([c], k) || IntoRun([c], k)) continue;
                        found = k;
                        break;
                    }
                if (found is { } mv) a.Pos[c] = (a.Pos[c].X, a.Pos[c].Y + mv);
            }
        }
    }

    /// <summary>
    /// A case selector wired from a node in the same diagram goes to a height its wire can reach
    /// by a plain step - out, one vertical, in - past nothing in between. The selector has no wire
    /// inside to be level with, so it sat where the border spread put it, and in DQMH's Deposit and
    /// Withdraw frames both that height and the source's were blocked: by the reply payload
    /// constant over the Bundle By Name, and by the subVI on the rail. LabVIEW took the `wait for
    /// reply` wire down under the rail and along the frame's bottom border, flush with it, where
    /// nobody sees it (the user's review of ATM_DQMH_Cold, 2026-10-19). The nearest free height
    /// wins; a crossing with another wire is accepted, a detour is not.
    /// </summary>
    private static void FreeSelectors(Context ctx, Graph g, List<DObject> nodes, Dictionary<DObject, Block> blocks,
                                      Dictionary<DObject, (int X, int Y)> pos,
                                      Dictionary<Port, int> portY)
    {
        foreach (var s in nodes.Where(n => n.Class == "CaseStructure" && pos.ContainsKey(n)))
        {
            if (!ctx.Shapes.TryGetValue(s, out var shape) || shape.Opaque) continue;
            var p = shape.Ports.FirstOrDefault(q => q.Selector && q.Left && !q.Error);
            if (p is null) continue;
            var e = g.In(s).FirstOrDefault(x => x.From != s && pos.ContainsKey(x.From) && x.ToTerm is { } t
                                                && PortOf(shape, t.Box.L, t.Box.T) == p);
            if (e is null) continue;
            var xs = pos[e.From].X + Size(ctx, e.From).W;
            var ys = pos[e.From].Y + TermY(ctx, e.From, e.FromTerm);
            var xt = pos[s].X;
            if (xt - xs < 2 * ColumnGap / 3) continue;
            var obstacles = pos.Where(kv => kv.Key != s && kv.Key != e.From)
                               .Select(kv => Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y)).ToList();
            bool Blocked(int x1, int y1, int x2, int y2) =>
                obstacles.Any(b => b.L < Math.Max(x1, x2) + 3 && Math.Min(x1, x2) - 3 < b.R
                                && b.T < Math.Max(y1, y2) + 3 && Math.Min(y1, y2) - 3 < b.B);
            bool Free(int yt)
            {
                for (var vx = xs + 6; vx <= xt - 6; vx += 2)
                    if (!Blocked(xs, ys, vx, ys) && !Blocked(vx, ys, vx, yt) && !Blocked(vx, yt, xt, yt)) return true;
                return false;
            }
            var top = pos[s].Y;
            if (Free(top + p.RelY)) continue;
            // the range the selector may take on its border: under the ports that start the
            // border, above the error ports, clear of every other port on the left
            var others = shape.Ports.Where(q => q != p && (q.Left || q.ShiftRegister)).ToList();
            var low = shape.PortTop + p.Old.H / 2;
            var high = others.Where(q => q.Error).Select(q => q.RelY - q.Old.H / 2 - StackGap - p.Old.H / 2)
                             .DefaultIfEmpty(shape.H - 16 - p.Old.H / 2).Min();
            bool Room(int y) => others.All(q => Math.Abs(y - q.RelY) >= (p.Old.H + q.Old.H) / 2 + StackGap);
            int? moved = null;
            for (var d = 2; d <= shape.H && moved is null; d += 2)
                moved = new[] { p.RelY - d, p.RelY + d }.Where(y => y >= low && y <= high && Room(y) && Free(top + y))
                                                        .Cast<int?>().FirstOrDefault();
            if (moved is { } my) { portY[p] = my; continue; }
            // no free height on its border: a structure off the rail moves itself, as little as it
            // can and onto nothing - Deposit's notifier case is 78 px high, and the free height
            // is above the Merge Errors over it
            if (g.OnErrorChain(s)) continue;
            var group = blocks.TryGetValue(s, out var bl) ? bl.Members.Select(m => m.O).Append(s).ToHashSet() : [s];
            var mine = group.Where(pos.ContainsKey).Select(o => Extent(ctx, o, pos[o].X, pos[o].Y)).ToList();
            var around = pos.Where(kv => !group.Contains(kv.Key)).Select(kv => Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y)).ToList();
            for (var d = 2; d <= MaxLift; d += 2)
            {
                var dy = new[] { -d, d }.Cast<int?>().FirstOrDefault(k =>
                    !around.Any(b => mine.Any(m => b.Overlaps(m.Offset(0, k!.Value), RowGap / 2))) && Free(top + k!.Value + p.RelY));
                if (dy is not { } k) continue;
                foreach (var o in group.Where(pos.ContainsKey)) pos[o] = (pos[o].X, pos[o].Y + k);
                break;
            }
        }
    }

    // ------------------------------------------------------------------ structures

    private static StructShape Shape(Context ctx, DObject s)
    {
        var shape = new StructShape();
        if (!Arrangeable.Contains(s.Class) || s.Frames.Count == 0)
        {
            shape.Opaque = true;
            shape.W = s.Box.W;
            shape.H = s.Box.H;
            var err = s.Terms.FirstOrDefault(t => IsError(t.Name));
            shape.Rail = err is null ? null : err.Box.T + err.Box.H / 2 - s.Box.T;
            shape.Rail ??= BorderRail(ctx, s);
            ctx.Plan.StructuresKeptAsTheyAre.Add($"{s.Class} {s.Key}");
            return shape;
        }
        ctx.Plan.StructuresArranged++;
        var (il, it, ir, ib) = Insets(s.Class);
        // an event frame's data node sits on the left border: THAT frame's contents start right of
        // it. Taken over all frames, the widest data node of DQMH's Main (149 px, Stop Module's
        // event) pushed the code of all twelve frames 191 px in, the narrowest data node 39 px
        var dataNode = s.Frames.ToDictionary(f => f, f => f.Objects
            .Where(o => IsBorderNode(f, o) && IsEventDataNode(o))
            .Select(o => o.Box.R - s.Box.L + ColumnGap / 2).DefaultIfEmpty(0).Max());
        var contentH = 0;
        var contentW = 0;
        int rail;
        if (Joint == 1)
            JointFrames(ctx, s, shape, f => Math.Max(0, dataNode[f] - il), out contentW, out contentH, out rail);
        else
        {
        var arrangements = s.Frames.ToDictionary(f => f, f => BalanceBest == 1 ? LowerOf(ctx, f) : Arrange(ctx, f, isTop: false));
        UseTheRoom(ctx, arrangements, f => Math.Max(0, dataNode[f] - il));
        if (FoldFrames > 0) FoldWide(ctx, arrangements, f => Math.Max(0, dataNode[f] - il));
        rail = arrangements.Values.Where(a => a.Rail is not null).Select(a => a.Rail!.Value).DefaultIfEmpty(-1).Max();
        var target = int.MaxValue;
        if (RailSlack >= 0 && rail >= 0 && arrangements.Count > 1 && (RailNotes == 1 || arrangements.Values.All(a => a.Notes.Count == 0)))
        {
            // scratch: the rail every frame meets costs max above + max below; take the height of
            // the tallest frame (plus slack) and the rail y the most frames can meet inside it
            var railed = arrangements.Values.Where(a => a.Rail is not null).ToList();
            var full = railed.Max(a => a.Rail!.Value) + railed.Max(a => a.H - a.Rail!.Value);
            var t = arrangements.Values.Max(a => a.H) + RailSlack;
            if (t < full)
            {
                var best = (R: rail, N: -1);
                var noted = railed.Where(a => a.Notes.Count > 0).Select(a => a.Rail!.Value).DefaultIfEmpty(0).Max();
                foreach (var cand in railed.Select(a => a.Rail!.Value).Concat(railed.Select(a => t - a.H + a.Rail!.Value)).Where(c => RailNotes == 1 || c >= noted).Distinct())
                {
                    var n = railed.Count(a => cand >= a.Rail!.Value && cand - a.Rail!.Value <= t - a.H);
                    if (n > best.N || (n == best.N && cand < best.R)) best = (cand, n);
                }
                rail = best.R;
                target = t;
            }
        }
        foreach (var (f, a) in arrangements)
        {
            var dy = rail >= 0 && a.Rail is { } r ? Math.Clamp(rail - r, 0, Math.Max(0, target == int.MaxValue || a.Notes.Count > 0 ? rail - r : target - a.H)) : 0;
            shape.Frames[f] = (a, dy);
            contentH = Math.Max(contentH, a.H + dy);
            contentW = Math.Max(contentW, a.W);
        }
        if (Trace is { } tr)
            foreach (var (f, (a, dy)) in shape.Frames) tr($"FRAME {f.Id} of {s.Key} W={a.W} H={a.H} rail={a.Rail} dy={dy} sharedRail={rail}");
        FitNotes(ctx, shape, ref contentW, ref contentH, ref rail, f => Math.Max(0, dataNode[f] - il));
        }
        // a lane between a structure inside and this border, where a wire from its port to ours
        // runs up or down: with the plain inset that lane was 7 px wide, and CleanUpWire routed the
        // event loop's error wire backwards round its corner to get down it
        var cw = contentW;
        bool StructureAt(Func<Box, bool> edge) => shape.Frames.Values.Any(v => v.A.Pos.Any(kv =>
            kv.Key.IsStructure && edge(Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y))));
        if (StructureAt(b => b.L <= 0)) il += Lane;
        if (StructureAt(b => b.R >= cw)) ir += Lane;
        il += TopTunnelRoom(ctx, s, shape);
        shape.Left = il;
        var used = il + contentW;
        foreach (var (f, (a, _)) in shape.Frames)
        {
            if (dataNode[f] <= il) continue;
            shape.FrameDx[f] = dataNode[f] - il;
            var right = a.Pos.Select(kv => Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y).R).DefaultIfEmpty(0).Max();
            used = Math.Max(used, dataNode[f] + right);
        }
        var labels = s.Frames.SelectMany(f => SubdiagramLabels(f, s)).ToList();
        var labelW = labels.Select(t => t.Box.W).DefaultIfEmpty(0).Max();
        shape.W = Math.Max(Math.Max(used + ir, 60), Math.Min(labelW, SubdiagramLabelKeep) + (s.Box.W - labelW > 0 && s.Box.W - labelW < 40 ? s.Box.W - labelW : 12));
        // a label whose TEXT the dump read is as wide as its text: NI's converter sizes a
        // structure to its contents and clips the label - "Append one line per" of "Append one
        // line per channel" (the gRPC cold build of LayoutCheck, 2026-10-16) - and LabVIEW widens
        // the label with the structure, measured. The box alone carried only the clipped width.
        // A label taller than one line WRAPS its text: it needs only the width at which the text
        // fits the lines its box holds. Measured as if on one line, Delacor's six-line notes in
        // DQMH's Main and Stop Module widened their cases to ~500 px, and the empty band their old
        // height left above the code made Stop Module 3081 px wide against 1600 (2026-10-18)
        var textW = labels.Where(t => t.Text is not null).Select(LabelWidth).DefaultIfEmpty(0).Max();
        shape.W = Math.Max(shape.W, Math.Min(textW, SubdiagramLabelMax));
        if (s.SelectorLabelW > 0) shape.W = Math.Max(shape.W, s.SelectorLabelW + SelectorLabelSpare);
        // the band a subdiagram label takes above the code: LabVIEW re-wraps a multi-line label to
        // the structure's width, so it needs the lines its text wraps to THERE, not its old height.
        // Kept at the old height, Delacor's six-line note over the Error frame's inner case made a
        // band of 103 px for three lines of text, and DQMH's Main.vi 1089 px high (2026-10-18)
        // ... and a frame with NO code needs no band: its label stands over the empty frame, and
        // takes a band only by what it is taller than the code of the others. The six-line label
        // of Stop Module's empty False frame over Elapsed Time made that case 100 px taller than
        // its code, and the loop and every structure round it as much (the user's review of
        // Cold_10, 2026-12-02, docs/diagram-layout.md 7ae)
        var labelH = s.Frames.Select(f => SubdiagramLabels(f, s).Select(t => LabelBand(t, shape.W) + 4)
            .Select(b => shape.Frames.TryGetValue(f, out var fr) && fr.A.Pos.Count == 0 ? Math.Max(0, b - contentH) : b)
            .DefaultIfEmpty(0).Max()).DefaultIfEmpty(0).Max();
        shape.Top = it + labelH;
        if (Trace is not null && s.Key == Environment.GetEnvironmentVariable("LO_TRACE_LBL"))
            foreach (var f in s.Frames)
            {
                if (!shape.Frames.TryGetValue(f, out var fr) || fr.A.Pos.Count == 0) continue;
                var lb = SubdiagramLabels(f, s).ToList();
                var natW = lb.Where(t => t.Text is not null).Select(LabelWidth).DefaultIfEmpty(0).Max();
                var band = lb.Select(t => LabelBand(t, shape.W) + 4).DefaultIfEmpty(0).Max();
                var bx = fr.A.Pos.Select(kv => Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y)).ToList();
                var h = bx.Max(b => b.B) - bx.Min(b => b.T);
                var under = bx.Where(b => b.L < natW + 10).Select(b => b.T - bx.Min(q => q.T)).DefaultIfEmpty(h).Min();
                var lines = lb.Select(t => (t.Text ?? "").Split((char)10).Length).DefaultIfEmpty(0).Max();
                var longest = lb.SelectMany(t => (t.Text ?? "").Split((char)10)).Select(x => x.Length).DefaultIfEmpty(0).Max();
                Trace($"LBL {f.Id} W={shape.W} natW={natW} band={band} lines={lines} longest={longest} code={h} dy={fr.Dy} freeUnder={under} boxH={lb.Select(t => t.Box.H).DefaultIfEmpty(0).Max()}");
            }
        // a frame that moved up under its own label keeps clear of it at the width the structure
        // got (the label may wrap to more lines than the joint search assumed)
        foreach (var f in shape.Frames.Keys.ToList())
        {
            var (fa, fdy) = shape.Frames[f];
            if (fdy >= 0) continue;
            var own = SubdiagramLabels(f, s).Select(t => LabelBand(t, shape.W) + 4).DefaultIfEmpty(0).Max();
            var codeTop = fa.Pos.Where(kv => !fa.Pinned.Contains(kv.Key)).Select(kv => Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y).T).DefaultIfEmpty(0).Min();
            var needDy = own - labelH - codeTop;
            if (fdy < needDy) shape.Frames[f] = (fa, needDy);
        }
        if (Joint == 1)
            contentH = shape.Frames.Values.Select(v => v.A.Pos.Count == 0 ? 0
                : v.A.Pos.Max(kv => Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y + (v.A.Pinned.Contains(kv.Key) ? 0 : v.Dy)).B)).DefaultIfEmpty(0).Max();
        // a loop keeps 36 px under its code for i and the stop terminal. Where the code leaves both
        // bottom corners free the terminals stand IN them, beside the code, and the loop ends 22 px
        // sooner (the reference keeps i beside the code; three stacked loops, 66 px)
        if (LoopCorners == 1 && s.Class is "WhileLoop" or "ForLoop" && shape.Frames.Count == 1 && s.Frames.Count == 1)
        {
            var (fa, fdy) = shape.Frames.Values.First();
            var boxes = fa.Pos.Where(kv => !kv.Key.IsLoopTerminal)
                .Select(kv => (O: kv.Key, B: Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y + (fa.Pinned.Contains(kv.Key) ? 0 : fdy)))).ToList();
            // a terminal wired to a TUNNEL on the near border of a structure in the loop - i into a
            // left tunnel, the stop terminal from a right one - gets a lane of its own between it
            // and that structure: standing under the structure's edge, its wire ran up (down)
            // exactly ON the border, hidden by the frame (the user's review of 2026-12-13, the
            // user-event demo: "Hier soll der Wire nicht hinter der Event Structure sein")
            if (TerminalLanes == 1)
                foreach (var t in s.Frames[0].Objects.Where(o => o.IsLoopTerminal))
                {
                    var target = LaneTarget(s.Frames[0], t);
                    if (target is null) continue;
                    var sb = boxes.FirstOrDefault(b => b.O == target).B;
                    if (sb == default) continue;
                    if (t.OwnSource)
                    {
                        var x = 11 - shape.Left;
                        var lane = x + t.Box.W + TerminalLane - sb.L;
                        if (lane > 0) { shape.Left += lane; shape.W += lane; }
                    }
                    else
                    {
                        var x = shape.W - 18 - t.Box.W - shape.Left;
                        var lane = sb.R + TerminalLane - x;
                        if (lane > 0) shape.W += lane;
                    }
                }
            // where each terminal stands with the short inset, in the code's coordinates, 4 px clear
            var free = boxes.Count > 0 && StopFeeder(s.Frames[0]) is null;
            var push = 0;
            foreach (var t in s.Frames[0].Objects.Where(o => o.IsLoopTerminal))
            {
                var x = (t.OwnSource ? 11 : shape.W - 18 - t.Box.W) - shape.Left;
                var spot = new Box(x - 4, contentH - 17, t.Box.W + 8, 22);
                var hit = boxes.Where(b => b.B.Overlaps(spot, 0)).ToList();
                if (hit.Count == 0) continue;
                // i stands beside the code: the code moves right by what the terminal needs, as
                // the original keeps i left of an event structure that fills the loop
                if (LoopPush == 1 && t.OwnSource && hit.Max(b => spot.R - b.B.L) <= 20) push = Math.Max(push, hit.Max(b => spot.R - b.B.L));
                else free = false;
            }
            // a node on those rows has wires to the border that would run through a terminal; a
            // structure has no tunnel that low
            if (boxes.Any(b => !b.O.IsStructure && !b.O.IsText && b.B.B > contentH - 17)) free = false;
            if (free)
            {
                ib = 14;
                shape.Left += push;
                shape.W += push;
            }
        }
        shape.PortTop = shape.Top;
        shape.H = Math.Max(shape.Top + contentH + ib, 50);
        // an event frame keeps its Event Data Node inside: the node is not laid out, and the FILE
        // route leaves it where it stands. Sized to its code alone, a frame holding nothing else
        // came out 75 px high with its 49 px node standing at 30 - 4 px out under the structure
        // (2026-12-14); LabVIEW's route slides such a node up, the file route does not
        var nodeBottom = s.Frames.SelectMany(f => f.Objects.Where(o => IsBorderNode(f, o) && IsEventDataNode(o)))
            .Select(o => o.Box.B - s.Box.T + EventFrameInset).DefaultIfEmpty(0).Max();
        shape.H = Math.Max(shape.H, nodeBottom);
        if (Trace is not null && s.Key == Environment.GetEnvironmentVariable("LO_TRACE_LBL"))
            Trace($"SHAPEH {s.Key} W={shape.W} it={it} labelH={labelH} contentH={contentH} ib={ib} H={shape.H} dys={string.Join(",", shape.Frames.Select(kv => kv.Key.Id.Split('.')[^1] + ":" + kv.Value.Dy))}");
        shape.Rail = rail >= 0 ? shape.Top + rail : null;
        if (shape.Rail is null && (s.Terms.Any(t => IsError(t.Name))
                                   || s.Tunnels.Concat(s.ShiftRegs).Any(b => OuterIsError(ctx, s, b))))
            shape.Rail = shape.H - ib - 8;      // an error tunnel with no rail inside: low, where one would be
        // the rail keeps that room under it inside the border too (the user's review of 2026-12-08:
        // the ATM producer's Left/Right Button cases had their error tunnels ON the bottom border,
        // 2 px above the structure's bottom - a frame moved up under its label left its rail below
        // its code, and the border's room for the ports then pushed it down to the edge)
        if (RoomUnderRail == 1 && shape.Rail is { } r1 && r1 > shape.H - ib - 8)
            shape.H = r1 + ib + 8;
        // a border holds its ports: five shift registers and two tunnels on the ATM's consumer
        // loop, no taller than its code, were pushed onto each other at the top. The room goes
        // above the code, where the ports stack over the error port
        var need = BorderNeed(ctx, s);
        var room = shape.H - ib - shape.PortTop;
        // over the error port, so what lies under the rail is no room for them: the Car Wash main VI's consumer
        // was tall enough and its rail halfway down, and six ports came out on one spot (2026-12-22)
        if (shape.Rail is { } r2 && (s.Terms.Any(t => IsError(t.Name)) || s.Tunnels.Concat(s.ShiftRegs).Any(b => OuterIsError(ctx, s, b))))
            room = Math.Min(room, r2 + 8 - shape.PortTop);
        if (StackFloor(s, shape.H) is { } floor) room = Math.Min(room, floor - shape.PortTop);
        if (need > room)
        {
            var extra = need - room;
            shape.Top += extra;
            shape.H += extra;
            if (shape.Rail is { } r0) shape.Rail = r0 + extra;
        }
        Ports(ctx, s, shape, ib);
        TopTunnels(ctx, s, shape, ir);
        DataNodeOffConstants(ctx, s, shape);
        return shape;
    }

    /// <summary>Scratch: the frames of a structure chosen TOGETHER. Each frame offers variants -
    /// its columns evened out or not, folded to a narrower width or not, its notes beside its code
    /// or stacked over it - and the structure takes the combination with the least
    /// width x height x (1 + penalties): for each width, shared rail and height, every frame takes
    /// its cheapest variant that fits. A frame may stay off the shared rail (its error wire bends)
    /// at <see cref="BendEach"/> %; a folded frame costs <see cref="FoldEach"/> %.</summary>
    public static int Joint = 1;
    public static int FoldEach = 4;
    public static int BendEach = 3;

    private sealed record Variant(bool NoBalance, int FoldTo, Arrangement A, int Folds)
    {
        public bool Under { get; init; }
        public bool Diag { get; init; }
        public int Flat { get; init; }
    }
    public static int FlatVariants = 0;
    public static int BelowRailVariants = 0;
    public static int OwnLabels = 1;
    public static int DiagonalVariants = 1;

    private sealed record Option(Variant V, Arrangement A, Dictionary<DObject, (int W, int H)> Sizes)
    {
        public int H => A.H;
        public int? Rail => A.Rail;
    }

    public static int FoldTop = 1;
    static DiagramLayout()
    {
        // for tuning and for a trace of one run: LO_SET="Name=1;Other=0" sets the int switches of
        // this class, LO_DBG=<file> appends the planner's trace to a file (docs/diagram-layout.md 8)
        if (Environment.GetEnvironmentVariable("LO_DBG") is { Length: > 0 } dbg) Trace = t => File.AppendAllText(dbg, t + Environment.NewLine);
        foreach (var kv in (Environment.GetEnvironmentVariable("LO_SET") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = kv.Split('=');
            typeof(DiagramLayout).GetField(p[0].Trim())?.SetValue(null, int.Parse(p[1]));
        }
    }
    public static int BypassLane = 16;
    public static int SinkBelow = 1;
    public static int FreeNotesTop = 1;
    public static int FoldTopPenalty = 5;

    private static Arrangement ArrangeTop(Context ctx, DiagramModel model)
    {
        var a = Arrange(ctx, model.Top, isTop: true);
        return FoldTop == 1 ? FoldSides(ctx, model.Top, a) : a;
    }

    public static int CompactFrames = 1;
    public static int IslandsTop = 1;

    /// <summary>Scratch: X COMPACTION of one diagram. Every object moves left as far as what
    /// feeds it and what stands in its own height band allow - a gap is never made wider than it
    /// was, nor narrower than the column gap. Columns stop being shared between rows. A comment
    /// goes with the node nearest to it.</summary>
    private static void CompactX(Context ctx, Graph g, Arrangement a)
    {
        Box Ext(DObject o) => Extent(ctx, o, a.Pos[o].X, a.Pos[o].Y);
        var objs = a.Pos.Keys.Where(o => !o.IsText && !a.Pinned.Contains(o) && !a.Notes.Contains(o)).ToList();
        if (objs.Count < 2) return;
        var orig = a.Pos.Keys.ToDictionary(o => o, Ext);
        var left0 = objs.Min(o => orig[o].L);
        var dxOf = new Dictionary<DObject, int>();
        var placed = new List<(DObject O, Box B)>();
        // a test's assertions move together, or each slides out of their column as far as its own
        // wires allow
        var column = AssertColumn == 1 ? Assertions(g, objs) : [];
        int Limit(DObject o)
        {
            var e = orig[o];
            var lim = left0;
            // every wire into it turns in the gap before it: 8 px a wire beyond the second
            var channel = 8 * Math.Max(0, g.In(o).Select(ed => (ed.From, ed.FromTerm)).Distinct().Count() - 2);
            foreach (var (q, b) in placed)
            {
                var wired = g.In(o).Any(ed => ed.From == q) || g.Out(o).Any(ed => ed.To == q);
                var inBand = b.T < e.B + RowGap && b.B > e.T - RowGap;
                if (!wired && !inBand) continue;
                // and every wire that CROSSES the gap keeps its lane, as the columns gave it
                // (GapExtra): compacted to the plain column gap, the five shift-register wires of
                // the ATM consumer loop were back in 28 px (A_gap_crossed_by_many_wires_is_wider,
                // red from 2026-12-03 to 2026-12-04)
                var crossing = objs.SelectMany(u => g.Out(u)).Count(ed => orig.ContainsKey(ed.To) && orig[ed.From].R <= orig[q].R && orig[ed.To].L >= e.L)
                    + g.LeftWires.Count(w => w.Any(k => orig.ContainsKey(k) && orig[k].L >= e.L))
                    + objs.Where(k => orig[k].R <= orig[q].R).Sum(k => g.RightFed.GetValueOrDefault(k));
                var lane = WireLane * Math.Max(0, crossing - 2);
                lim = Math.Max(lim, b.R + Math.Min(ColumnGap + Math.Max(channel, lane), e.L - orig[q].R));
            }
            return lim;
        }
        foreach (var o in objs.OrderBy(o => orig[o].L).ThenBy(o => orig[o].T))
        {
            if (dxOf.ContainsKey(o)) continue;
            var together = column.Contains(o) ? column.Where(k => orig[k].L == orig[o].L).ToList() : [o];
            var dx = Math.Min(0, together.Max(k => Limit(k) - orig[k].L));
            foreach (var k in together)
            {
                dxOf[k] = dx;
                a.Pos[k] = (a.Pos[k].X + dx, a.Pos[k].Y);
                placed.Add((k, Ext(k)));
            }
        }
        LabelsBesideAssertions(ctx, g, a.Pos);
        foreach (var t in a.Pos.Keys.Where(o => o.IsText && !a.Pinned.Contains(o) && !a.Notes.Contains(o)).ToList())
        {
            var e = orig[t];
            var near = objs.MinBy(o => Math.Max(0, Math.Max(orig[o].L - e.R, e.L - orig[o].R)) + Math.Max(0, Math.Max(orig[o].T - e.B, e.T - orig[o].B)));
            if (near is null) continue;
            // ... unless that lays it ON a node: the nodes round it moved by different amounts.
            // Then the first of these that is free: with the next nearest nodes, or where it was.
            // In the Initialize frame of a DQMH Main.vi the comment over the Boolean constant
            // followed it 333 px left, onto the subVI and the reference that had moved 4 and
            // 50 px (Nothing_overlaps_after_compaction, red from 2026-12-03 to 2026-12-04)
            var x0 = a.Pos[t].X;
            int Far(DObject o) => Math.Max(0, Math.Max(orig[o].L - e.R, e.L - orig[o].R)) + Math.Max(0, Math.Max(orig[o].T - e.B, e.T - orig[o].B));
            foreach (var dx in objs.OrderBy(Far).Select(o => dxOf[o]).Append(0).Distinct().ToList())
            {
                a.Pos[t] = (x0 + dx, a.Pos[t].Y);
                var box = Ext(t);
                if (!objs.Any(o => Ext(o).Overlaps(box))) break;
                a.Pos[t] = (x0 + dxOf[near], a.Pos[t].Y);
            }
        }
        a.W = Math.Max(1, a.Pos.Keys.Max(o => Ext(o).R));
    }

    public static int CompactTop = 1;
    public static int LoopCorners = 1;
    public static int FrameLoose = 1;
    public static int LoopOrder = 1;
    public static int LoopPush = 0;
    /// <summary>A loop terminal wired to a tunnel on the near border of a structure keeps a lane
    /// of <see cref="TerminalLane"/> px between it and that structure (2026-12-13).</summary>
    public static int TerminalLanes = 1;
    /// <summary>A free comment the side compaction left on wires moves up into free room (2026-12-13).</summary>
    public static int CommentsOffWires = 1;
    public const int TerminalLane = 16;

    /// <summary>The structure whose NEAR border a loop terminal is wired to through a tunnel: i
    /// to a tunnel on a structure's left border, the stop terminal from one on its right border.
    /// Null for anything else (a node, a shift register, a tunnel on the far side).</summary>
    private static DObject? LaneTarget(Diagram d, DObject terminal)
    {
        var end = (terminal.Box.L, terminal.Box.T);
        foreach (var w in d.Wires.Where(w => w.Ends.Count == 2 && w.Ends.Contains(end)))
        {
            var other = w.Ends.First(e => e != end);
            foreach (var st in d.Objects.Where(o => o.IsStructure))
                foreach (var b in st.Tunnels.Where(b => b.L == other.X && b.T == other.Y))
                {
                    if (terminal.OwnSource && b.L <= st.Box.L + 4) return st;
                    if (!terminal.OwnSource && b.R >= st.Box.R - 4) return st;
                }
        }
        return null;
    }
    public static int CommentsFollow = 1;
    public static int StraightErrors = 1;
    public static int MergeByOutput = 1;
    public static int StraightFeeders = 1;
    public static int EqualLoops = 1;
    public static int AlignFeeders = 1;
    public static int FoldLoops = 0;
    public static int StructureGap = 1;
    public static int LevelSources = 1;
    public static int RefsLeft = 1;
    public static int TerminalOrder = 1;
    public static int LevelConstants = 1;
    public static int PinOrder = 1;
    public static int LeftPart = 1;
    public static int StraightenWires = 1;
    public static int RoomUnderRail = 1;
    public static int LooseIndicatorsColumn = 1;

    /// <summary>THE FEEDERS OF A NODE WITH MANY INPUTS STAND IN THE ORDER OF ITS INPUTS, and what feeds
    /// them in the order of what it feeds (the user's review of 2026-12-08, the ATM main VI of
    /// Cold_3: nine To More Generic Class casts into a nine-input Bundle By Name stood in the order
    /// they were made, the User Input reference at the BOTTOM fed the two TOP inputs, and its wires
    /// ran up across all the others). Two steps, each a permutation of the places the objects already
    /// hold - nothing new is laid out, so nothing else moves:
    ///  1. a node with three or more inputs, each fed by its own node that feeds nothing else and
    ///     stands left of it: those feeders take their places in the order of the inputs they feed;
    ///  2. the SOURCES left of the feeders (references, constants, terminals - nothing wired into
    ///     them, feeding only feeders) trade their heights in the order of the mean height of the
    ///     inputs they feed, or stack from the first top where trading lays one onto another; one
    ///     that enters a node from the TOP sorts just above it; one entering several from the top
    ///     stays.
    /// It is kept only when it lays nothing onto anything and crosses fewer data wires (straight
    /// segments; the ATM: 15 -> 8).</summary>
    private static void InPinOrder(Context ctx, Diagram d, Dictionary<DObject, (int X, int Y)> pos)
    {
        var code = pos.Keys.Where(o => !o.IsText).ToList();
        if (code.Count < 4) return;
        var g = Graph.Build(d, code);
        foreach (var target in code.Where(o => !o.IsStructure).ToList())
        {
            // the inputs on its LEFT edge: a Bundle's cluster input sits on the right, its constant
            // above it (the ATM's bundle), and a top-entered terminal is fed from above
            var ins = g.In(target).Where(e => !e.Error && e.From != target && pos.ContainsKey(e.From)
                                              && e.ToTerm is { } tt && tt.Box.L - target.Box.L <= 2
                                              && !IsTopEntered(target, tt)).ToList();
            var feeders = ins.Select(e => e.From).Distinct().ToList();
            if (feeders.Count < 3 || feeders.Count != ins.Count) continue;
            // a feeder may feed more, further right (the ATM's Card Simulator cast feeds a property
            // node beside the bundle too); the crossing count below decides whether that costs
            if (feeders.Any(f => f.IsStructure || f.IsText || pos[f].X + Size(ctx, f).W > pos[target].X
                                 || g.Out(f).Any(e => e.To != target && pos.ContainsKey(e.To) && pos[e.To].X < pos[target].X)))
                continue;
            int PinY(DObject f) => TermY(ctx, target, ins.First(e => e.From == f).ToTerm);
            var wanted = feeders.OrderBy(PinY).ToList();
            var moved = Permuted(ctx, pos, feeders, wanted);
            if (moved is null) continue;

            // the sources of those feeders, in the order of what they feed
            var set = feeders.ToHashSet();
            var sources = feeders.SelectMany(f => g.In(f)).Select(e => e.From)
                .Where(s => pos.ContainsKey(s) && !s.IsStructure && g.In(s).All(e => e.From == s)
                            && g.Out(s).All(e => set.Contains(e.To)))
                .Distinct().ToList();
            // a constant that enters SEVERAL feeders from the top (the ATM's Control class
            // constant, into seven casts) stays where it is: no height suits all of them. Moving
            // the feeders alone made it worse (15 -> 45 crossings): the references kept the old
            // order, and the User Input reference feeds TWO casts, so it moves too
            Dictionary<DObject, (int X, int Y)>? moved2 = null;
            var followers = sources.Where(s => g.Out(s).Count(e => e.ToTerm is { } t && IsTopEntered(e.To, t)) <= 1).ToList();
            if (followers.Count >= 1)
            {
                // they trade the heights they hold, each keeping its X, in the order of the mean
                // height of the inputs they feed (one entering from the top first, so its wire
                // comes down in front of its feeder); where that lays one onto another (the ATM's
                // sources stand in three staggered columns), they stack from the first top instead
                double Key(DObject s) => g.Out(s).Average(e =>
                    e.ToTerm is { } t && IsTopEntered(e.To, t) ? moved[e.To].Y - 0.5 : moved[e.To].Y + TermY(ctx, e.To, e.ToTerm));
                var order = followers.OrderBy(Key).ToList();
                var slots = followers.Select(s => pos[s].Y).OrderBy(y => y).ToList();
                var traded = new Dictionary<DObject, (int X, int Y)>(moved);
                for (var i = 0; i < order.Count; i++) traded[order[i]] = (pos[order[i]].X, slots[i]);
                var stacked = new Dictionary<DObject, (int X, int Y)>(moved);
                var top = followers.Min(s => Extent(ctx, s, pos[s].X, pos[s].Y).T);
                foreach (var s in order)
                {
                    var e = Extent(ctx, s, pos[s].X, pos[s].Y);
                    var ny = pos[s].Y + top - e.T;
                    stacked[s] = (pos[s].X, ny);
                    top = Extent(ctx, s, pos[s].X, ny).B + StackGap;
                }
                bool Clear(Dictionary<DObject, (int X, int Y)> p) => followers.All(s =>
                {
                    var b = Extent(ctx, s, p[s].X, p[s].Y);
                    return !code.Any(q => q != s && Extent(ctx, q, p[q].X, p[q].Y).Overlaps(b, 2));
                });
                moved2 = Clear(traded) ? traded : Clear(stacked) ? stacked : null;
            }
            var best = moved2 ?? moved;
            int Cross(Dictionary<DObject, (int X, int Y)> p) => Crossings(ctx, g, code, p);
            var before = Cross(pos);
            if (moved2 is not null && Cross(moved2) >= Cross(moved)) best = moved;
            var after = Cross(best);
            Trace?.Invoke($"PINORDER {target.Key} feeders={feeders.Count} followers={followers.Count} cross {before} -> {after}");
            if (after >= before) continue;
            foreach (var (o, p) in best) pos[o] = p;
        }
    }

    /// <summary>The places <paramref name="objs"/> hold, handed out again in the order of
    /// <paramref name="order"/>: each keeps its own X, the heights are stacked from the first top
    /// with each gap as it was. Null when the order is already the order, or when an object would
    /// then lie on one that does not move.</summary>
    private static Dictionary<DObject, (int X, int Y)>? Permuted(Context ctx, Dictionary<DObject, (int X, int Y)> pos,
                                                               List<DObject> objs, List<DObject> order)
    {
        Box Ext(DObject o, int y) => Extent(ctx, o, pos[o].X, y);
        var now = objs.OrderBy(o => Ext(o, pos[o].Y).T).ToList();
        if (now.SequenceEqual(order)) return null;
        var gaps = new List<int>();
        for (var i = 1; i < now.Count; i++)
            gaps.Add(Math.Max(StackGap, Ext(now[i], pos[now[i]].Y).T - Ext(now[i - 1], pos[now[i - 1]].Y).B));
        var result = new Dictionary<DObject, (int X, int Y)>(pos);
        var top = Ext(now[0], pos[now[0]].Y).T;
        for (var i = 0; i < order.Count; i++)
        {
            var o = order[i];
            var e = Ext(o, pos[o].Y);
            var ny = pos[o].Y + top - e.T;
            result[o] = (pos[o].X, ny);
            top = Extent(ctx, o, pos[o].X, ny).B + (i < gaps.Count ? gaps[i] : StackGap);
        }
        var still = pos.Keys.Where(o => !o.IsText && !objs.Contains(o)).ToList();
        foreach (var o in objs)
        {
            var b = Extent(ctx, o, result[o].X, result[o].Y);
            if (still.Any(q => Extent(ctx, q, pos[q].X, pos[q].Y).Overlaps(b, 2))) return null;
        }
        return result;
    }

    /// <summary>Data wires of one diagram drawn as straight segments from source to sink terminal,
    /// crossed - the measure <see cref="InPinOrder"/> keeps a permutation by.</summary>
    private static int Crossings(Context ctx, Graph g, List<DObject> code, Dictionary<DObject, (int X, int Y)> p)
    {
        var wires = code.SelectMany(n => g.Out(n)).Where(e => !e.Error && e.From != e.To && p.ContainsKey(e.To))
            .Select(e => (A: ((double)p[e.From].X + Size(ctx, e.From).W, (double)p[e.From].Y + TermY(ctx, e.From, e.FromTerm)),
                          B: ((double)p[e.To].X, (double)p[e.To].Y + TermY(ctx, e.To, e.ToTerm)), (object)e.From, (object)e.To))
            .ToList();
        var n = 0;
        for (var i = 0; i < wires.Count; i++)
        for (var j = i + 1; j < wires.Count; j++)
        {
            var (a, b) = (wires[i], wires[j]);
            if (a.Item3 == b.Item3 || a.Item4 == b.Item4) continue;
            if (SegmentsCross(a.A, a.B, b.A, b.B)) n++;
        }
        return n;
    }

    private static int OrthCrossings(Context ctx, Graph g, List<DObject> code, Dictionary<DObject, (int X, int Y)> p) =>
        OrthogonalCrossings(code.SelectMany(n => g.Out(n)).Where(e => !e.Error && e.From != e.To && p.ContainsKey(e.To))
            .Select(e => (((double)p[e.From].X + Size(ctx, e.From).W, (double)p[e.From].Y + TermY(ctx, e.From, e.FromTerm)),
                          ((double)p[e.To].X, (double)p[e.To].Y + TermY(ctx, e.To, e.ToTerm)), (object)e.From, (object)e.To)).ToList());

    private static bool SegmentsCross((double X, double Y) p1, (double X, double Y) p2, (double X, double Y) q1, (double X, double Y) q2)
    {
        static double Cr((double X, double Y) o, (double X, double Y) a, (double X, double Y) b) =>
            (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        var d1 = Cr(q1, q2, p1); var d2 = Cr(q1, q2, p2); var d3 = Cr(p1, p2, q1); var d4 = Cr(p1, p2, q2);
        return d1 * d2 < 0 && d3 * d4 < 0;
    }

    /// <summary>THE CONTROL REFERENCES OF THE TOP DIAGRAM STAND IN ONE COLUMN AT ITS LEFT EDGE, where
    /// there is room (the user's review of 2026-12-04: two of the five references of the ATM's
    /// main VI stood 450 px inside the diagram, at the height of the tunnels they feed, the others
    /// at the edge). Each keeps its height, or the nearest free one; a comment that then lies
    /// under a reference goes over the column.</summary>
    private static void ReferencesLeft(Context ctx, Diagram d, Dictionary<DObject, (int X, int Y)> pos)
    {
        Box Ext(DObject o) => Extent(ctx, o, pos[o].X, pos[o].Y);
        var code = pos.Keys.Where(o => !o.IsText).ToList();
        var structures = code.Where(o => o.IsStructure).ToList();
        if (structures.Count == 0) return;
        var wall = structures.Min(o => Ext(o).L);
        var refs = code.Where(o => o.Class == "ControlReferenceConstant" && Ext(o).R <= wall).OrderBy(o => pos[o].Y).ToList();
        if (refs.Count < 2) return;
        var g = Graph.Build(d, code);
        var left = code.Min(o => Ext(o).L);
        var moved = new List<DObject>();
        foreach (var r in refs)
        {
            var e = Ext(r);
            var dx = left - e.L;
            if (dx >= 0 || g.Out(r).Any(ed => pos.ContainsKey(ed.To) && Ext(ed.To).L < e.R)) continue;
            foreach (var dy in new[] { 0, -8, 8, -16, 16, -24, 24, -32, 32, -40, 40 })
            {
                var nb = new Box(e.L + dx, e.T + dy, e.W, e.H);
                if (code.Any(q => q != r && Ext(q).Overlaps(nb, RowGap / 2))) continue;
                Trace?.Invoke($"REFLEFT {r.Key} x {pos[r].X} -> {pos[r].X + dx} dy={dy}");
                pos[r] = (pos[r].X + dx, pos[r].Y + dy);
                moved.Add(r);
                break;
            }
        }
        foreach (var t in pos.Keys.Where(o => o.IsText).ToList())
        {
            var te = Ext(t);
            if (!moved.Any(r => Ext(r).Overlaps(te, 4))) continue;
            var top = pos.Keys.Where(o => o != t && Ext(o).L < te.R && Ext(o).R > te.L).Min(o => Ext(o).T);
            var ny = top - RowGap - te.H;
            if (ny < pos.Keys.Where(o => o != t).Min(o => Ext(o).T)) continue;
            Trace?.Invoke($"REFLEFT note {t.Key} y {pos[t].Y} -> {pos[t].Y + ny - te.T}");
            pos[t] = (pos[t].X, pos[t].Y + ny - te.T);
        }
    }

    /// <summary>THE REFERENCES THAT STILL STAND STAGGERED after <see cref="ReferencesLeft"/> and
    /// <see cref="ArrangeLeftPart"/> - one blocked another's row, so neither reached the edge - are
    /// stacked into one column at the left edge, where nothing then lies on anything.</summary>
    private static void ReferencesColumn(Context ctx, Diagram d, Dictionary<DObject, (int X, int Y)> pos)
    {
        Box Ext(DObject o) => Extent(ctx, o, pos[o].X, pos[o].Y);
        var code = pos.Keys.Where(o => !o.IsText).ToList();
        var structures = code.Where(o => o.IsStructure).ToList();
        if (structures.Count == 0) return;
        var wall = structures.Min(o => Ext(o).L);
        var refs = code.Where(o => o.Class == "ControlReferenceConstant" && Ext(o).R <= wall).ToList();
        if (refs.Count < 2) return;
        var g = Graph.Build(d, code);
        var left = code.Min(o => Ext(o).L);
        var moved = new List<DObject>();
        // where one blocks another's row the column is stacked whole instead, each as high as it stood
        // or just under the one above (the user's review of 2026-12-19: with
        // the producer on top, the ATM's User Input reference came up between the cluster references,
        // and three of them stayed 67 px right of the edge, a staggered column)
        // a staggered one stands within a reference's width of the edge; one further in stands by
        // what it feeds (the ATM's Card Simulator, by the loop) and stays
        var reach = left + refs.Max(r => Ext(r).W) + ColumnGap;
        var astray = refs.Where(r => Ext(r).L != left && Ext(r).L < reach
                                     && !g.Out(r).Any(ed => pos.ContainsKey(ed.To) && Ext(ed.To).L < Ext(r).R)).ToList();
        if (astray.Count == 0) return;
        // in the order of the inputs they feed - one that feeds several by its highest or by its lowest -
        // or in the order they stand: of these the one whose data wires cross least, and no more than
        // before, where nothing lies on anything (run 12's User Input feeds the Enter bundle at the top
        // and Register For Events at the bottom: by the lowest, 23 -> 21; Cold_10's stood by the Build
        // Array it feeds, and every column crossed more, so it stays)
        IEnumerable<int> Fed(DObject r) => g.Out(r).Where(ed => pos.ContainsKey(ed.To)).Select(ed => pos[ed.To].Y + TermY(ctx, ed.To, ed.ToTerm))
            .DefaultIfEmpty(pos[r].Y);
        var members = refs.Where(r => Ext(r).L == left || astray.Contains(r)).ToList();
        var others = code.Where(q => !members.Contains(q)).ToList();
        var start = members.Min(r => Ext(r).T);
        var ceiling = code.Min(q => Ext(q).T);
        var before = Crossings(ctx, g, code, pos);
        var orthBefore = OrthCrossings(ctx, g, code, pos);
        Dictionary<DObject, (int X, int Y)>? best = null;
        List<DObject>? bestColumn = null;
        var bestCross = int.MaxValue;
        foreach (var column in new[] { members.OrderBy(r => Fed(r).Min()).ToList(), members.OrderBy(r => Fed(r).Max()).ToList(), members.OrderBy(r => Ext(r).T).ToList() })
        {
            // a column taller than the room it had rises, up to the top of the diagram
            Dictionary<DObject, (int X, int Y)>? found = null;
            for (var up = 0; found is null && start - up >= ceiling; up += 4)
            {
                var stacked = new Dictionary<DObject, (int X, int Y)>(pos);
                var floor = start - up;
                foreach (var r in column)
                {
                    var e = Ext(r);
                    var t = Math.Max(e.T - up, floor);
                    stacked[r] = (pos[r].X + left - e.L, pos[r].Y + t - e.T);
                    floor = t + e.H + StackGap;
                }
                var clear = column.All(r =>
                {
                    var bx = Extent(ctx, r, stacked[r].X, stacked[r].Y);
                    return !others.Any(q => Ext(q).Overlaps(bx, RowGap / 2))
                           && !g.Out(r).Any(ed => stacked.ContainsKey(ed.To) && Extent(ctx, ed.To, stacked[ed.To].X, stacked[ed.To].Y).L < bx.R);
                });
                if (clear) found = stacked;
            }
            var after = found is null ? -1 : Crossings(ctx, g, code, found);
            var orthAfter = found is null ? -1 : OrthCrossings(ctx, g, code, found);
            Trace?.Invoke($"REFCOLUMN {column.Count} astray={astray.Count} placed={found is not null} cross {before} -> {after} orth {orthBefore} -> {orthAfter}");
            // straight segments and wires with one bend in the middle both only estimate how
            // LabVIEW routes them, and here they disagree: run 12's column is 23 -> 21 straight and
            // 17 -> 26 bent, Cold_10's Enter 14 -> 15 straight and 19 -> 19 bent. The column stands
            // where one of the two does not rise (the user's preference for the column, 2026-12-19)
            if (found is null || (after > before && orthAfter > orthBefore) || (best is not null && after >= bestCross)) continue;
            (best, bestCross, bestColumn) = (found, after, column);
        }
        if (best is null) return;
        foreach (var r in bestColumn!)
        {
            pos[r] = best[r];
            moved.Add(r);
        }
        foreach (var t in pos.Keys.Where(o => o.IsText).ToList())
        {
            var te = Ext(t);
            if (!moved.Any(r => Ext(r).Overlaps(te, 4))) continue;
            var top = pos.Keys.Where(o => o != t && Ext(o).L < te.R && Ext(o).R > te.L).Min(o => Ext(o).T);
            var ny = top - RowGap - te.H;
            if (ny < pos.Keys.Where(o => o != t).Min(o => Ext(o).T)) continue;
            Trace?.Invoke($"REFCOLUMN note {t.Key} y {pos[t].Y} -> {pos[t].Y + ny - te.T}");
            pos[t] = (pos[t].X, pos[t].Y + ny - te.T);
        }
    }

    /// <summary>THE NODE THAT COLLECTS THE REFERENCES STANDS BESIDE THEIR COLUMN. Compacted towards
    /// the loops, Cold_10's Build Array of four references slid to 494 px, 430 px right of the column,
    /// once the producer stood on top and nothing stood in its row any more, and four reference wires
    /// ran across the left part instead of one (2026-12-19). It comes back at its height, its inputs'
    /// lanes before it, where nothing lies on anything and one of the two crossing counts does not rise.</summary>
    private static void CollectorBesideColumn(Context ctx, Diagram d, Dictionary<DObject, (int X, int Y)> pos)
    {
        Box Ext(DObject o, Dictionary<DObject, (int X, int Y)> p) => Extent(ctx, o, p[o].X, p[o].Y);
        var code = pos.Keys.Where(o => !o.IsText).ToList();
        var structures = code.Where(o => o.IsStructure).ToList();
        if (structures.Count == 0) return;
        var wall = structures.Min(o => Ext(o, pos).L);
        var left = code.Min(o => Ext(o, pos).L);
        var column = code.Where(o => o.Class == "ControlReferenceConstant" && Ext(o, pos).L == left).ToList();
        if (column.Count < 3) return;
        var g = Graph.Build(d, code);
        var collector = code.Where(o => !o.IsConstant && !o.IsStructure && !o.IsControlTerminal && Ext(o, pos).R <= wall)
            .Select(o => (Node: o, Refs: g.In(o).Where(e => column.Contains(e.From)).Select(e => e.From).Distinct().ToList()))
            .Where(x => x.Refs.Count >= 3 && g.In(x.Node).All(e => e.From == x.Node || column.Contains(e.From) || e.From.IsConstant))
            .OrderByDescending(x => x.Refs.Count).FirstOrDefault();
        if (collector.Node is not { } n) return;
        var columnRight = column.Max(o => Ext(o, pos).R);
        var x0 = columnRight + ColumnGap + ChannelPitch * (collector.Refs.Count - 1);
        var e0 = Ext(n, pos);
        if (e0.L <= x0) return;
        var moved = new Dictionary<DObject, (int X, int Y)>(pos) { [n] = (pos[n].X + x0 - e0.L, pos[n].Y) };
        var nb = Ext(n, moved);
        var hit = code.FirstOrDefault(q => q != n && Ext(q, pos).Overlaps(nb, RowGap / 2));
        var (before, after) = (Crossings(ctx, g, code, pos), Crossings(ctx, g, code, moved));
        var (orthBefore, orthAfter) = (OrthCrossings(ctx, g, code, pos), OrthCrossings(ctx, g, code, moved));
        Trace?.Invoke($"COLLECTOR {n.Key} x {e0.L} -> {x0} hit={hit?.Key} cross {before} -> {after} orth {orthBefore} -> {orthAfter}");
        if (hit is not null || (after > before && orthAfter > orthBefore)) return;
        pos[n] = moved[n];
    }

    /// <summary>The distance of two reference wires' verticals, px (MIN_STEP of the router is 4).</summary>
    private const int LanePitch = 6;

    /// <summary>THE LEFT PART OF A MAIN VI, as the user draws it (the review of 2026-12-17, the ATM of
    /// run 9, docs/diagram-layout.md 8x): what starts the program stands beside the node it feeds, and
    /// the control references stand in ONE column, evenly spaced, in the order of the inputs they feed.
    /// Before, the start subVI stood at the bottom on the error rail, because its error reaches the
    /// lower loop, while the Register For Events it feeds stood at the top: three wires went back up
    /// across everything, and the references stood in two staggered columns.
    /// Only what stands left of every structure takes part:
    ///  - the collector: the node that takes three or more references on its left edge (a Bundle);
    ///  - the starter: a node fed by constants and references alone that feeds ONE node there, which
    ///    stands more than its own height above it. Without one the references are arranged alone.
    /// Collector and starter share a left edge, a lane per reference right of the column; the starter
    /// is level with its consumer by their first wire that can run straight. The rest of the diagram
    /// moves right by what is missing. Kept only where nothing lies on anything and the data wires
    /// cross no more than before.</summary>
    private static void ArrangeLeftPart(Context ctx, Diagram d, Arrangement a)
    {
        var pos = a.Pos;
        var code = pos.Keys.Where(o => !o.IsText).ToList();
        var structures = code.Where(o => o.IsStructure).ToList();
        if (structures.Count == 0) return;
        var g = Graph.Build(d, code);
        Box Ext(Dictionary<DObject, (int X, int Y)> q, DObject o) => Extent(ctx, o, q[o].X, q[o].Y);
        var wall = structures.Min(o => Ext(pos, o).L);
        bool Left(DObject o) => pos.ContainsKey(o) && !o.IsStructure && Ext(pos, o).R <= wall;
        List<Edge> Outs(DObject o) => g.Out(o).Where(e => e.To != o && pos.ContainsKey(e.To)).ToList();
        List<Edge> Ins(DObject o) => g.In(o).Where(e => e.From != o && pos.ContainsKey(e.From)).ToList();

        // a reference may also run on into a structure: Cold_10's Left and Right Buttons feed the
        // Build Array and the producer, and with them left out the collector had two references and
        // the left part stayed as the columns left it (2026-12-19)
        var refs = code.Where(o => o.Class == "ControlReferenceConstant" && Left(o) && Outs(o).Any(e => Left(e.To))
                                   && Outs(o).All(e => Left(e.To) || e.To.IsStructure)).ToList();
        var collector = code.Where(o => Left(o) && !o.IsConstant)
            .Select(o => (Node: o, Refs: Ins(o).Where(e => refs.Contains(e.From) && e.ToTerm is { } t
                                                           && t.Box.L - o.Box.L <= 2 && !IsTopEntered(o, t))
                                               .Select(e => e.From).Distinct().ToList()))
            .OrderByDescending(x => x.Refs.Count).FirstOrDefault();
        if (collector.Node is null || collector.Refs.Count < 3) return;
        var target = collector.Node;
        // what else feeds it stands where the column would go: not this picture
        refs = collector.Refs;
        if (Ins(target).Any(e => !e.From.IsConstant && !refs.Contains(e.From))) return;

        // a constant belongs to the one node it feeds and moves with it, and so does a node nothing is
        // wired into - Current VI's Path before the starter
        List<DObject> Own(DObject n) => Ins(n).Select(e => e.From)
            .Where(c => !refs.Contains(c) && !c.IsStructure && !c.IsControlTerminal && Ins(c).Count == 0
                        && Outs(c).All(e => e.To == n)).Distinct().ToList();

        DObject? start = null, fed = null;
        foreach (var n in code.Where(o => Left(o) && o != target && !o.IsConstant && !o.IsControlTerminal))
        {
            var into = Ins(n);
            if (into.Count == 0 || into.Any(e => !refs.Contains(e.From) && !Own(n).Contains(e.From))) continue;
            var to = Outs(n).Select(e => e.To).Where(o => !o.IsStructure && Left(o)).Distinct().ToList();
            if (to.Count != 1 || to[0] == target || to[0].IsConstant) continue;
            if (Ins(to[0]).Any(e => e.From != n && !Own(to[0]).Contains(e.From))) continue;
            if (pos[to[0]].Y + Size(ctx, to[0]).H + Size(ctx, to[0]).H > pos[n].Y) continue;
            (start, fed) = (n, to[0]);
            break;
        }

        var now = new Dictionary<DObject, (int X, int Y)>(pos);
        void Move(DObject n, int x, int y)
        {
            var (dx, dy) = (x - now[n].X, y - now[n].Y);
            foreach (var o in Own(n).Append(n)) now[o] = (now[o].X + dx, now[o].Y + dy);
        }
        Box Block(DObject n) => Box.Union(Own(n).Append(n).Select(o => Ext(now, o)));

        var x0 = refs.Min(o => Ext(pos, o).L);
        var refsRight = x0 + refs.Max(o => Ext(pos, o).W);
        var tx = refsRight + ColumnGap + ChannelPitch * (refs.Count - 1);
        // the wires that run down between the left part and the structures keep the gap they had
        var members = new List<DObject> { target };
        if (start is not null) members.AddRange([start, fed!]);
        var gap = wall - members.Max(o => Ext(pos, o).R);
        if (start is not null)
        {
            var reach = pos[start].X - Block(start).L;
            // a reference that branches into the starter comes down left of the starter's constants,
            // right of every other reference wire (lvbd_fan_route.reference_fans): a lane for each
            var lanes = Ins(start).Any(e => refs.Contains(e.From)) ? LanePitch * (refs.Count + 1) : 0;
            tx = Math.Max(tx, refsRight + Math.Max(ColumnGap, lanes) + reach);
            Move(start, tx, now[start].Y);
            Move(fed!, Math.Max(tx + Size(ctx, start).W + ColumnGap, tx + Size(ctx, start).W + pos[fed!].X - Block(fed!).L + ConstantGap), now[fed!].Y);
            var wire = Outs(start).Where(e => e.To == fed).OrderByDescending(e => e.Error).First();
            Move(start, tx, now[fed!].Y + TermY(ctx, fed!, wire.ToTerm) - TermY(ctx, start, wire.FromTerm));
            // its own constants hang below the row a reference comes in on
            var hung = Own(start).Where(o => Ext(now, o).R <= now[start].X).OrderBy(o => Ext(now, o).T).ToList();
            var rows = Ins(start).Where(e => refs.Contains(e.From) && e.ToTerm is not null)
                .Select(e => now[start].Y + TermY(ctx, start, e.ToTerm)).ToList();
            if (hung.Count > 0 && rows.Count > 0 && Ext(now, hung[0]).T < rows.Max() + WireClear && Ext(now, hung[^1]).B > rows.Min() - WireClear)
            {
                var under = rows.Max() + WireClear;
                foreach (var o in hung)
                {
                    var e = Ext(now, o);
                    now[o] = (now[o].X, now[o].Y + under - e.T);
                    under += e.H + StackGap;
                }
            }
        }
        Move(target, tx, now[target].Y);
        if (start is not null)
        {
            var floor = Math.Max(Block(start).B, Block(fed!).B) + RowGap;
            if (Block(target).T < floor) Move(target, tx, now[target].Y + floor - Block(target).T);
        }

        // the column: in the order of the inputs, what feeds the starter first
        double Pin(DObject o) => Outs(o).Where(e => e.To == target).Average(e => TermY(ctx, target, e.ToTerm));
        bool Starts(DObject o) => start is not null && Outs(o).Any(e => e.To == start);
        var order = refs.OrderBy(o => Starts(o) ? 0 : 1).ThenBy(Pin).ToList();
        // without a starter there is only the column to make: one that stands already stays
        if (start is null && refs.Select(o => pos[o].X).Distinct().Count() == 1 && order.Zip(order.Skip(1)).All(p => pos[p.First].Y < pos[p.Second].Y)) return;
        var total = order.Sum(o => Ext(pos, o).H);
        int top;
        var first = order[0];
        var above = pos[first].Y - Ext(pos, first).T;          // the label over the object
        if (Starts(first))
        {
            var e = Outs(first).First(e => e.To == start);
            top = now[start!].Y + TermY(ctx, start!, e.ToTerm) - TermY(ctx, first, e.FromTerm) - above;
        }
        else top = now[target].Y + (int)order.Average(Pin) - (total + RowGap * (order.Count - 1)) / 2;
        // evenly spaced, closer where the diagram is not tall enough
        var floorAll = pos.Keys.Max(o => Ext(pos, o).B);
        var ceiling = pos.Keys.Min(o => Ext(pos, o).T);
        var step = order.Count < 2 ? RowGap : Math.Clamp((floorAll - Math.Max(top, ceiling) - total) / (order.Count - 1), StackGap, RowGap);
        top = Math.Max(ceiling, top);
        foreach (var o in order)
        {
            var e = Ext(pos, o);
            now[o] = (pos[o].X + x0 - e.L, pos[o].Y + top - e.T);
            top += e.H + step;
        }

        var part = members.SelectMany(n => Own(n).Append(n)).Concat(refs).ToHashSet();
        var shift = Math.Max(0, members.Max(o => Ext(now, o).R) + gap - wall);
        if (shift > 0)
            foreach (var o in pos.Keys.Where(o => !part.Contains(o)).ToList()) now[o] = (now[o].X + shift, now[o].Y);

        // a wide constant into a structure - the session's class constant - stood between the left part
        // and the structures, where the starter's wires run down to the lower loop, and they went round
        // it: it goes back under the left part, level with the tunnel it feeds
        if (start is not null)
        {
            var edge = members.Max(o => Ext(now, o).R);
            foreach (var c in code.Where(o => o.IsConstant && !part.Contains(o) && Outs(o).Count > 0 && Outs(o).All(e => e.To.IsStructure)
                                              && Size(ctx, o).W > ColumnGap && Ext(now, o).R > edge - RowGap && Ext(now, o).R <= wall + shift).ToList())
            {
                var e = Outs(c)[0];
                var x = edge - RowGap - (Ext(now, c).R - now[c].X);
                foreach (var y in new[] { now[e.To].Y + TermY(ctx, e.To, e.ToTerm) - TermY(ctx, c, e.FromTerm), now[c].Y })
                {
                    var at = Extent(ctx, c, x, y);
                    if (pos.Keys.Any(q => q != c && Ext(now, q).Overlaps(at, RowGap / 2))) continue;
                    now[c] = (x, y);
                    part.Add(c);
                    break;
                }
            }
        }

        var hit = part.SelectMany(o => pos.Keys.Where(q => q != o && Ext(now, q).Overlaps(Ext(now, o), 2)
                                                           && !Ext(pos, q).Overlaps(Ext(pos, o), 2)).Select(q => (o, q))).FirstOrDefault();
        var (before, after) = (Crossings(ctx, g, code, pos), Crossings(ctx, g, code, now));
        Trace?.Invoke($"LEFTPART target={target.Key} start={start?.Key} fed={fed?.Key} refs={refs.Count} shift={shift} cross {before} -> {after} hit={hit.o?.Key}/{hit.q?.Key}");
        if (hit.o is not null || after > before) return;
        foreach (var (o, q) in now) pos[o] = q;
        a.W += shift;
    }

    /// <summary>A CONSTANT THAT STANDS FAR FROM THE ONE NODE IT FEEDS GOES JUST BEFORE IT, LEVEL WITH
    /// THE INPUT, where that place is free and no other wire into the node runs through it (the
    /// user's review of 2026-12-04: the Queue Element constant of the ATM's main VI stood 110 px
    /// left of and 120 px under its Obtain Queue). A constant hung on its node already is left.</summary>
    private static void ConstantsLevel(Context ctx, Diagram d, Dictionary<DObject, (int X, int Y)> pos)
    {
        Box Ext(DObject o) => Extent(ctx, o, pos[o].X, pos[o].Y);
        var code = pos.Keys.Where(o => !o.IsText).ToList();
        var g = Graph.Build(d, code);
        foreach (var c in code.Where(o => o.IsConstant && o.Class != "ControlReferenceConstant").ToList())
        {
            // the one NODE it feeds: a branch of the wire into a structure further right follows
            var outs = g.Out(c).Where(e => e.To != c && pos.ContainsKey(e.To) && !e.To.IsStructure).ToList();
            if (outs.Count != 1) continue;
            var (to, e0) = (outs[0].To, Ext(c));
            if (pos[to].X - e0.R <= 2 * ColumnGap) continue;
            var size = Size(ctx, c);
            var nx = pos[to].X - ColumnGap - size.W;
            var ny = pos[to].Y + TermY(ctx, to, outs[0].ToTerm) - TermY(ctx, c, outs[0].FromTerm);
            var nb = Extent(ctx, c, nx, ny);
            var hit = code.FirstOrDefault(q => q != c && Ext(q).Overlaps(nb, StackGap));
            var wire = g.In(to).Any(e => e.From != c && pos.ContainsKey(e.From) && pos[e.From].X < nb.R
                                         && pos[to].Y + TermY(ctx, to, e.ToTerm) is var ty && ty >= nb.T - 2 && ty <= nb.B + 2);
            Trace?.Invoke($"CONSTLEVEL {c.Key} {pos[c]} -> {nx},{ny} hit={hit?.Key} wire={wire}");
            if (hit is null && !wire) pos[c] = (nx, ny);
        }
    }

    /// <summary>INDICATORS WIRED TO NOTHING STAND IN ONE COLUMN, ONE UNDER THE OTHER WITH EVEN GAPS
    /// (the user's review of 2026-12-08: in the ATM AF main VI the ATM Messages, Left Menu and Right
    /// Menu indicators, written through references only, stood right of the event loop at three
    /// heights and two lefts). Each side of the diagram on its own: those whose middle lies right
    /// of the diagram's middle form one column, the rest another. The column stands on the line of
    /// the panel terminals at that edge - under `error out` on the right - and starts at the top
    /// of the highest; the order stays. Kept only where it lays nothing onto anything.</summary>
    private static void IndicatorsInColumn(Context ctx, Diagram d, Dictionary<DObject, (int X, int Y)> pos)
    {
        var code = pos.Keys.Where(o => !o.IsText).ToList();
        if (code.Count < 3) return;
        var g = Graph.Build(d, code);
        Box Ext(DObject o, int x, int y) => Extent(ctx, o, x, y);
        var area = Box.Union(code.Select(o => Ext(o, pos[o].X, pos[o].Y)));
        var middle = area.L + area.W / 2;
        var loose = code.Where(o => o.IsControlTerminal && !o.OwnSource && g.In(o).Count == 0 && g.Out(o).Count == 0
                                    && !g.LeftFed.ContainsKey(o) && !g.RightFed.ContainsKey(o)).ToList();
        foreach (var side in loose.GroupBy(o => pos[o].X + Size(ctx, o).W / 2 > middle))
        {
            var group = side.OrderBy(o => Ext(o, pos[o].X, pos[o].Y).T).ToList();
            if (group.Count < 2) continue;
            // on the line of the panel terminals at that EDGE: on the right the left edge of the
            // terminal furthest right, wired ones included (the user's review: the ATM AF's three
            // belong under `error out`, at the diagram's right edge, not where the furthest left
            // of them stood); on the left that of the terminal furthest left. The BOX's edge,
            // labels above it, as LabVIEW aligns left edges
            var rightSide = side.Key;
            var edge = code.Where(o => o.IsControlTerminal && (pos[o].X + Size(ctx, o).W / 2 > middle) == rightSide).ToList();
            var left = rightSide ? edge.Max(o => pos[o].X) : edge.Min(o => pos[o].X);
            var top = group.Min(o => Ext(o, pos[o].X, pos[o].Y).T);
            var next = new Dictionary<DObject, (int X, int Y)>();
            foreach (var o in group)
            {
                var e = Ext(o, left, pos[o].Y);
                var ny = pos[o].Y + top - e.T;
                next[o] = (left, ny);
                top = Ext(o, left, ny).B + RowGap;
            }
            // what blocks the column below goes first: the column rises above it, where the diagram
            // has room (the ATM AF's Right Menu stood further right because Stop Actor sat on the
            // rail where the third indicator of the column would come)
            var others = code.Except(group).ToList();
            DObject? Hit() => others.FirstOrDefault(q => group.Any(o => Ext(q, pos[q].X, pos[q].Y).Overlaps(Ext(o, next[o].X, next[o].Y), StackGap)));
            for (var tries = 0; tries < 4 && Hit() is { } hit; tries++)
            {
                var column = Box.Union(group.Select(o => Ext(o, next[o].X, next[o].Y)));
                var up = column.B - (Ext(hit, pos[hit].X, pos[hit].Y).T - RowGap);
                if (up <= 0 || column.T - up < area.T) break;
                foreach (var o in group) next[o] = (next[o].X, next[o].Y - up);
            }
            if (Hit() is not null)
            {
                Trace?.Invoke($"INDCOL {string.Join(",", group.Select(o => o.Key))} would lie on something");
                continue;
            }
            foreach (var (o, p) in next) pos[o] = p;
            Trace?.Invoke($"INDCOL {string.Join(",", group.Select(o => o.Key))} at {left}");
        }
    }

    /// <summary>NO WIRE KEEPS A STEP IT DOES NOT NEED (the user's review of 2026-12-08: the casts of
    /// the ATM's main VI stood level neither with the references feeding them nor with the bundle
    /// pins they feed, so both wires stepped; the subVIs likewise). Once everything stands, each
    /// node is offered the heights that would make one of its wires straight, and takes the one
    /// that straightens the most of its wires - more than it bends - onto free diagram, inside the
    /// diagram's present height. Each move straightens more wires than it bends, so the passes end.
    /// A node wired to its frame's border stays: its tunnel was placed to it.</summary>
    private static void Straighten(Context ctx, Diagram d, Dictionary<DObject, (int X, int Y)> pos)
    {
        var code = pos.Keys.Where(o => !o.IsText).ToList();
        if (code.Count < 2) return;
        var g = Graph.Build(d, code);
        var area = Box.Union(code.Select(o => Extent(ctx, o, pos[o].X, pos[o].Y)));
        var bordered = g.LeftEdges.Select(le => le.Node).ToHashSet();
        List<(DObject Other, Term? Mine, Term? Theirs)> Wires(DObject n) =>
            g.In(n).Where(e => e.From != n && pos.ContainsKey(e.From) && e.ToTerm is { } t && !IsTopEntered(n, t))
                .Select(e => (e.From, e.ToTerm, e.FromTerm))
                .Concat(g.Out(n).Where(e => e.To != n && pos.ContainsKey(e.To) && !(e.ToTerm is { } t && IsTopEntered(e.To, t)))
                    .Select(e => (e.To, e.FromTerm, e.ToTerm)))
                .Where(w => w.Item2 is not null && w.Item3 is not null).ToList();
        int Straight(DObject n, int y, List<(DObject Other, Term? Mine, Term? Theirs)> ws) =>
            ws.Count(w => y + TermY(ctx, n, w.Mine) == pos[w.Other].Y + TermY(ctx, w.Other, w.Theirs));
        // a straight wire is not worth a crossing (the ATM's main VI: 18 -> 40 crossings without
        // this, the casts levelled with references whose wires then ran across the others)
        var data = code.SelectMany(o => g.Out(o)).Where(e => !e.Error && e.From != e.To && pos.ContainsKey(e.To)).ToList();
        // the wire ends as DataCrossings takes them: terminal centres
        (double X, double Y) End(DObject o, Term? t, bool source) => t is { } tt
            ? (pos[o].X + tt.Box.L - o.Box.L + tt.Box.W / 2.0, pos[o].Y + tt.Box.T - o.Box.T + tt.Box.H / 2.0)
            : (pos[o].X + (source ? Size(ctx, o).W : 0), pos[o].Y + Size(ctx, o).H / 2.0);
        int Crossed() => OrthogonalCrossings(data.Select(e =>
            (End(e.From, e.FromTerm, true), End(e.To, e.ToTerm, false), (object)e.From, (object)e.To)).ToList());
        var crossed = Crossed();
        for (var round = 0; round < 6; round++)
        {
            var changed = false;
            // a node on the error rail stays on it
            foreach (var n in code.Where(o => !o.IsStructure && !bordered.Contains(o) && !g.OnErrorChain(o)))
            {
                var ws = Wires(n);
                if (ws.Count == 0) continue;
                var now = Straight(n, pos[n].Y, ws);
                var old = pos[n];
                var best = ws.Select(w => pos[w.Other].Y + TermY(ctx, w.Other, w.Theirs) - TermY(ctx, n, w.Mine))
                    .Distinct().Where(y => y != old.Y)
                    .Select(y => (Y: y, Gain: Straight(n, y, ws) - now))
                    .Where(c => c.Gain > 0)
                    .OrderByDescending(c => c.Gain).ThenBy(c => Math.Abs(c.Y - old.Y))
                    .Where(c =>
                    {
                        // it SLIDES there through free diagram: it passes nothing, so the order of
                        // a column stays (the bundle's casts kept their pin order)
                        var b = Extent(ctx, n, old.X, c.Y);
                        var swept = Box.Union([b, Extent(ctx, n, old.X, old.Y)]);
                        if (b.T < area.T || b.B > area.B
                            || code.Any(q => q != n && Extent(ctx, q, pos[q].X, pos[q].Y).Overlaps(swept, StackGap))) return false;
                        pos[n] = (old.X, c.Y);
                        var x = Crossed();
                        pos[n] = old;
                        return x <= crossed;
                    })
                    .Select(c => (int?)c.Y).FirstOrDefault();
                if (best is not { } ny) continue;
                Trace?.Invoke($"STRAIGHTEN {n.Key} y {old.Y} -> {ny}");
                pos[n] = (old.X, ny);
                crossed = Crossed();
                changed = true;
            }
            if (!changed) break;
        }
    }

    /// <summary>A NODE WITH NO INPUTS THAT FEEDS ONE NODE STANDS LEVEL WITH THE INPUT IT FEEDS,
    /// asked again once everything else stands: while the diagram was arranged another node had
    /// the place before Init Session, Start Module went 16 px under it and its error wire kept a
    /// step after that node had moved away (the user's review of 2026-12-04). Only a step of up
    /// to a node's height, only onto free diagram.</summary>
    private static void LevelWithConsumer(Context ctx, Diagram d, Dictionary<DObject, (int X, int Y)> pos)
    {
        var nodes = pos.Keys.Where(o => !o.IsText).ToList();
        var g = Graph.Build(d, nodes);
        foreach (var n in nodes.Where(n => !n.IsControlTerminal && !n.IsConstant && !n.IsStructure))
        {
            if (g.In(n).Any(e => e.From != n) || g.LeftEdges.Any(le => le.Node == n)) continue;
            var outs = g.Out(n).Where(e => e.To != n && pos.ContainsKey(e.To)).ToList();
            if (outs.Count == 0 || outs.Select(e => e.To).Distinct().Count() != 1) continue;
            var to = outs[0].To;
            if (to.IsStructure || pos[n].X + Size(ctx, n).W > pos[to].X) continue;
            var ny = pos[to].Y + TermY(ctx, to, outs[0].ToTerm) - TermY(ctx, n, outs[0].FromTerm);
            if (ny == pos[n].Y || Math.Abs(ny - pos[n].Y) > 32) continue;
            var box = Extent(ctx, n, pos[n].X, ny);
            var hit = pos.FirstOrDefault(kv => kv.Key != n && Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y).Overlaps(box, StackGap)).Key;
            Trace?.Invoke($"LEVEL {n.Key} y {pos[n].Y} -> {ny} hit={hit?.Key}");
            if (hit is null) pos[n] = (pos[n].X, ny);
        }
    }

    /// <summary>Scratch: X COMPACTION beside the dominant structure, as a chip's cells are pushed
    /// together along one axis. Every object left of the structure moves right, every object right
    /// of it left, as far as three things allow: the structure, what it is wired to on that side
    /// (the wire keeps running left to right), and whatever stands in its own height band. Heights
    /// stay, so nothing leaves the rail; columns stop being shared between rows.</summary>
    private static Arrangement CompactSides(Context ctx, Graph g, Arrangement a, DObject s)
    {
        Box Ext(Arrangement x, DObject o) => Extent(ctx, o, x.Pos[o].X, x.Pos[o].Y);
        var c = Clone(a);
        // islands: what is wired to nothing the structure is wired to - a debug switch with its
        // property node - is taken out of the rows and set at the TOP beside the structure, out
        // of the way of the wires (the user's review, 2026-12-03)
        var islands = new List<List<DObject>>();
        if (IslandsTop == 1)
        {
            var comp = new Dictionary<DObject, DObject>();
            DObject Find(DObject x) { while (comp[x] != x) x = comp[x] = comp[comp[x]]; return x; }
            var nodes = a.Pos.Keys.Where(o => !o.IsText).ToList();
            foreach (var o in nodes) comp[o] = o;
            foreach (var o in nodes)
                foreach (var ed in g.Out(o))
                    if (comp.ContainsKey(ed.To)) comp[Find(o)] = Find(ed.To);
            islands = nodes.GroupBy(Find).Where(grp => !grp.Contains(s) && grp.Count() >= 2).Select(grp => grp.ToList()).ToList();
        }
        var islandSet = islands.SelectMany(i => i).ToHashSet();
        // what feeds the structure with a data wire and stands off the rail goes to the height of
        // the tunnel it feeds, where that place is free: the wire runs straight in (the user's
        // review, 2026-12-03: Register For Events on one line with the event structure's input)
        if (AlignFeeders == 1)
        {
            var sx = Ext(c, s);
            foreach (var o in c.Pos.Keys.Where(o => o != s && !o.IsText && !o.IsStructure && Ext(c, o).R <= sx.L)
                         .OrderByDescending(o => Size(ctx, o).H).ToList())
            {
                // a node on the rail stays there - but Register For Events, whose refnum is the wire that counts
                if (o.Class != "RegisterForEvents" && g.OnErrorChain(o) && c.Rail is { } rl && Ext(c, o).T <= rl && Ext(c, o).B >= rl) continue;
                var ed = g.Out(o).FirstOrDefault(x => x.To == s && !x.Error);
                if (ed is null) continue;
                var y = c.Pos[s].Y + TermY(ctx, s, ed.ToTerm) - TermY(ctx, o, ed.FromTerm);
                if (y == c.Pos[o].Y) continue;
                var old = c.Pos[o];
                var before = Quality(ctx, g, c);
                // what feeds nothing but this node - a constant, a reference - goes with it
                var group = new List<DObject> { o };
                for (var gi = 0; gi < group.Count; gi++)
                    foreach (var fe in g.In(group[gi]))
                        if (!group.Contains(fe.From) && fe.From != s && c.Pos.ContainsKey(fe.From) && !g.OnErrorChain(fe.From)
                            && g.Out(fe.From).All(x => group.Contains(x.To)))
                            group.Add(fe.From);
                var olds = group.ToDictionary(q => q, q => c.Pos[q]);
                foreach (var q in group) c.Pos[q] = (olds[q].X, olds[q].Y + y - old.Y);
                var nb = Box.Union(group.Select(q => Ext(c, q)));
                var after = Quality(ctx, g, c);
                // a free comment does not hold code back: it steps aside once the code stands (the
                // comments off code below). LayoutCheck's "Producer sends blocks" kept Register For
                // Events at the bottom, 280 px under the event loop it registers for, 7 crossings
                // where 3 were possible (2026-12-19)
                var hit = c.Pos.Keys.FirstOrDefault(q => !group.Contains(q) && !(q.IsText && !c.Pinned.Contains(q) && !c.Notes.Contains(q))
                                                         && group.Any(m => Ext(c, q).Overlaps(Ext(c, m), RowGap)));
                if (nb.T < sx.T || nb.B > sx.B || after.Crossings > before.Crossings || hit is not null)
                {
                    foreach (var q in group) c.Pos[q] = olds[q];
                    Trace?.Invoke($"ALIGN? {o.Key}:{o.Class} y {old.Y} -> {y} out={nb.T < sx.T || nb.B > sx.B} cross {before.Crossings}->{after.Crossings} hit={hit?.Key}:{hit?.Class}");
                }
                else Trace?.Invoke($"ALIGN {o.Key}:{o.Class} y {old.Y} -> {y}");
            }
        }
        a = Clone(c);
        var sb = Ext(a, s);
        foreach (var left in new[] { true, false })
        {
            var side = a.Pos.Keys.Where(o => o != s && !islandSet.Contains(o) && (left ? Ext(a, o).R <= sb.L : Ext(a, o).L >= sb.R)).ToList();
            if (side.Count == 0) continue;
            var near = left ? sb.L - side.Max(o => Ext(a, o).R) : side.Min(o => Ext(a, o).L) - sb.R;
            var placed = new List<(DObject O, Box B)>();
            int Shift(DObject o)
            {
                var e = Ext(a, o);
                var lim = left ? sb.L - near : sb.R + near;
                // what is wired to the structure keeps the room its wires turn in: 8 px for every
                // wire that enters the structure from this side beyond the first, never more than
                // the gap it had. Pushed up to the nearest object's distance, Init Session stood
                // 10 px before the two loops of the ATM's main VI and seven wires went round it in
                // that strip (the user's review of 2026-12-04)
                // The structure and what is stacked with it on the same edge - the second loop of
                // a producer/consumer - are one wall: Init Session feeds the OTHER loop
                var wall = a.Pos.Keys.Where(q => q.IsStructure && Math.Abs(left ? Ext(a, q).L - sb.L : Ext(a, q).R - sb.R) <= 4).ToHashSet();
                if (StructureGap == 1 && !o.IsText && (left ? g.Out(o).Any(ed => wall.Contains(ed.To)) : g.In(o).Any(ed => wall.Contains(ed.From))))
                {
                    var turning = left
                        ? wall.SelectMany(q => g.In(q)).Where(ed => side.Contains(ed.From)).Select(ed => (ed.From, ed.FromTerm)).Distinct().Count()
                        : wall.SelectMany(q => g.Out(q)).Where(ed => side.Contains(ed.To)).Select(ed => (ed.To, ed.ToTerm)).Distinct().Count();
                    var had = left ? sb.L - e.R : e.L - sb.R;
                    var room = Math.Max(near, Math.Min(had, ColumnGap + 8 * Math.Max(0, turning - 1)));
                    Trace?.Invoke($"STRUCTGAP {o.Key} left={left} near={near} had={had} turning={turning} room={room}");
                    lim = left ? sb.L - room : sb.R + room;
                }
                foreach (var (q, b) in placed)
                {
                    var wired = !o.IsText && !q.IsText && (left ? g.Out(o).Any(ed => ed.To == q) : g.In(o).Any(ed => ed.From == q));
                    var inBand = b.T < e.B + RowGap && b.B > e.T - RowGap;
                    if (!wired && !inBand) continue;
                    var gap = o.IsText || q.IsText ? RowGap : ColumnGap;
                    if (wired)
                    {
                        // the wires between the two turn in the gap: 8 px for every output of the
                        // feeder beyond the first and every input of the consumer beyond the second,
                        // never more than the gap they had
                        var (fd, cs) = left ? (o, q) : (q, o);
                        var channel = 8 * Math.Max(0, g.Out(fd).Select(ed => ed.FromTerm).Distinct().Count() - 1)
                                      + 8 * Math.Max(0, g.In(cs).Select(ed => (ed.From, ed.FromTerm)).Distinct().Count() - 2);
                        var had = left ? Ext(a, q).L - e.R : e.L - Ext(a, q).R;
                        gap = Math.Max(ColumnGap, Math.Min(had, ColumnGap + channel));
                        // a wire that CLIMBS to its consumer keeps its lane beside the source
                        // (7k): the constants hung left of the consumer, in the rows the wire
                        // passes, stand in its way like the consumer itself. Pushed up to the
                        // consumer's column gap, Read from Text File ended 1 px before the three
                        // constants of Spreadsheet String To Array (LayoutClimbLaneTests, red
                        // from 2026-12-03 to 2026-12-04)
                        if (left && g.Out(o).FirstOrDefault(x => x.To == q) is { } up)
                        {
                            var y1 = a.Pos[o].Y + TermY(ctx, o, up.FromTerm);
                            var y2 = a.Pos[q].Y + TermY(ctx, q, up.ToTerm);
                            foreach (var h in g.In(q).Select(x => x.From).Where(h => h != o && h.IsConstant && a.Pos.ContainsKey(h)).Distinct())
                            {
                                var hb = placed.Where(pl => pl.O == h).Select(pl => (Box?)pl.B).FirstOrDefault() ?? Ext(a, h);
                                if (hb.R <= b.L && hb.B >= Math.Min(y1, y2) && hb.T <= Math.Max(y1, y2))
                                    lim = Math.Min(lim, hb.L - Lane);
                            }
                        }
                    }
                    lim = left ? Math.Min(lim, b.L - gap) : Math.Max(lim, b.R + gap);
                }
                return left ? Math.Max(0, lim - e.R) : Math.Min(0, lim - e.L);
            }
            // a test's assertions move together, as in CompactX: one by one the two beside the loop of
            // Test Read Accounts.vi came to stand 60 px apart (2026-12-22)
            var column = AssertColumn == 1 ? Assertions(g, side.Where(o => !o.IsText).ToList()) : [];
            var done = new HashSet<DObject>();
            foreach (var o in left ? side.OrderByDescending(o => Ext(a, o).R).ToList() : side.OrderBy(o => Ext(a, o).L).ToList())
            {
                if (done.Contains(o)) continue;
                var together = column.Contains(o) ? column.Where(k => a.Pos[k].X == a.Pos[o].X).ToList() : [o];
                var dx = left ? together.Min(Shift) : together.Max(Shift);
                foreach (var k in together)
                {
                    done.Add(k);
                    c.Pos[k] = (a.Pos[k].X + dx, a.Pos[k].Y);
                    placed.Add((k, Ext(c, k)));
                }
            }
        }
        // a node with one consumer, off the rail, goes to the height of the terminal it feeds and
        // as close before it as there is room: the wire runs straight (the user's review,
        // 2026-12-03: Module Name on one line with the helper VI it names)
        // the error wire beside the structure runs straight: a Merge Errors stands with its OUTPUT
        // at the height of the error input it feeds, and a node the error only ends in - an error
        // handler nothing follows - stands under it, out of the wire's way, not over it (the
        // user's review, 2026-12-03)
        if (StraightErrors == 1)
            foreach (var m in c.Pos.Keys.Where(o => o != s && !o.IsStructure && !o.IsText).ToList())
            {
                var outE = g.Out(m).FirstOrDefault(x => x.Error && x.To != s && !x.To.IsStructure && c.Pos.ContainsKey(x.To));
                if (outE is null || g.In(m).Count(x => x.Error) < 2) continue;
                // into a mere indicator the INDICATOR comes to the Merge Errors, which stays on
                // the rail with the input the rail feeds (7p): moved to `error out`, the last
                // Merge Errors of the ATM's main VI stood 4 px off the rail it ends
                // (LayoutMergeRailTests and LayoutTopRailTests, red from 2026-12-03 to 2026-12-04)
                if (outE.To.IsControlTerminal)
                {
                    var t = outE.To;
                    var tOld = c.Pos[t];
                    c.Pos[t] = (tOld.X, c.Pos[m].Y + TermY(ctx, m, outE.FromTerm) - TermY(ctx, t, outE.ToTerm));
                    if (c.Pos.Keys.Any(o => o != t && Ext(c, o).Overlaps(Ext(c, t), 6))) c.Pos[t] = tOld;
                    continue;
                }
                var my = c.Pos[outE.To].Y + TermY(ctx, outE.To, outE.ToTerm) - TermY(ctx, m, outE.FromTerm);
                var mOld = c.Pos[m];
                var sinks = c.Pos.Keys.Where(z => z != m && z != s && !z.IsText && !z.IsStructure && !z.IsControlTerminal
                    && g.Out(z).Count == 0 && g.In(z).Any(x => x.Error)
                    && Ext(c, z).L < Ext(c, m).R && Ext(c, z).R > Ext(c, m).L && Math.Abs(Ext(c, z).T - Ext(c, m).T) < 120).ToList();
                var olds = sinks.ToDictionary(z => z, z => c.Pos[z]);
                c.Pos[m] = (mOld.X, my);
                var below = Ext(c, m).B + 8;
                foreach (var z in sinks)
                {
                    c.Pos[z] = (olds[z].X, olds[z].Y + below - Ext(c, z).T);
                    below = Ext(c, z).B + 8;
                }
                var moved = sinks.Append(m).ToList();
                if (c.Pos.Keys.Any(o => !moved.Contains(o) && moved.Any(z => Ext(c, o).Overlaps(Ext(c, z), 6))))
                {
                    c.Pos[m] = mOld;
                    foreach (var z in sinks) c.Pos[z] = olds[z];
                    Trace?.Invoke($"ERRWIRE? {m.Key}");
                }
                else Trace?.Invoke($"ERRWIRE {m.Key} y {mOld.Y} -> {my} sinks {string.Join(",", sinks.Select(z => z.Key))}");
            }
        if (StraightFeeders == 1)
        {
            var sxs = Ext(c, s);
            foreach (var o in c.Pos.Keys.Where(o => o != s && !o.IsText && !o.IsStructure && !o.IsConstant).ToList())
            {
                if (g.In(o).Any(x => x.Error) || g.Out(o).Any(x => x.Error)) { if (o.Key == "0#6") Trace?.Invoke("STRAIGHT? 0#6 on error chain"); continue; }
                var outs = g.Out(o).Where(x => x.To != o).ToList();
                if (outs.Count == 0 || outs.Select(x => x.To).Distinct().Count() != 1 || outs[0].To == s || !c.Pos.ContainsKey(outs[0].To)) continue;
                var qn = outs[0].To;
                if (qn.IsStructure) continue;
                var ys = c.Pos[qn].Y + TermY(ctx, qn, outs[0].ToTerm) - TermY(ctx, o, outs[0].FromTerm);
                var old = c.Pos[o];
                var e0 = Ext(c, o);
                var before = Quality(ctx, g, c);
                var done = false;
                for (var rr = Ext(c, qn).L - ColumnGap; !done && rr >= Ext(c, qn).L - 400; rr -= 8)
                {
                    c.Pos[o] = (old.X + rr - e0.R, ys);
                    var nb = Ext(c, o);
                    if ((nb.R <= sxs.L) != (e0.R <= sxs.L) || c.Pos.Keys.Any(z => z != o && Ext(c, z).Overlaps(nb, RowGap))) continue;
                    var after = Quality(ctx, g, c);
                    if (after.Crossings > before.Crossings || after.Backward > before.Backward) continue;
                    done = true;
                    Trace?.Invoke($"STRAIGHT {o.Key}:{o.Class} -> {qn.Key} at {c.Pos[o]}");
                }
                if (!done)
                {
                    c.Pos[o] = old;
                    // no room before the consumer: the consumer comes to its feeder's height
                    if (!qn.IsControlTerminal && !g.In(qn).Any(x => x.Error) && !g.Out(qn).Any(x => x.Error))
                    {
                        var qOld = c.Pos[qn];
                        var dT = TermY(ctx, qn, outs[0].ToTerm) - TermY(ctx, o, outs[0].FromTerm);
                        var found = false;
                        // both together, at every height between the two, the feeder before the consumer
                        for (var qy = qOld.Y; !found && (old.Y < qOld.Y ? qy >= old.Y - dT : qy <= old.Y - dT); qy += old.Y < qOld.Y ? -8 : 8)
                            for (var rr = Ext(c, qn).L - ColumnGap; !found && rr >= Ext(c, qn).L - 200; rr -= 8)
                            {
                                c.Pos[qn] = (qOld.X, qy);
                                c.Pos[o] = (old.X + rr - e0.R, qy + dT);
                                var qb = Ext(c, qn);
                                var ob = Ext(c, o);
                                if (c.Pos.Keys.Any(z => z != qn && z != o && (Ext(c, z).Overlaps(qb, RowGap) || Ext(c, z).Overlaps(ob, RowGap)))) continue;
                                var after = Quality(ctx, g, c);
                                if (after.Crossings > before.Crossings || after.Backward > before.Backward) continue;
                                found = true;
                                Trace?.Invoke($"STRAIGHT pair {o.Key},{qn.Key} at {c.Pos[o]} {c.Pos[qn]}");
                            }
                        if (!found) { c.Pos[qn] = qOld; c.Pos[o] = old; Trace?.Invoke($"STRAIGHT? {o.Key}:{o.Class} -> {qn.Key}"); }
                    }
                }
            }
            // a node fed by NOTHING that found no place on the line still stands just before
            // what it feeds, at the nearest free height (7y) - asked once the others stand, for
            // the consumer may have moved since. The rows beside the structure left Current VI's
            // Path of the ATM's main VI 179 px before its Strip Path, the consumer's constants in
            // between (LayoutSourceNodeTests, red from 2026-12-03 to 2026-12-04)
            foreach (var o in c.Pos.Keys.Where(o => o != s && !o.IsText && !o.IsStructure && !o.IsConstant && !o.IsControlTerminal).ToList())
            {
                if (g.In(o).Any(x => x.From != o) || g.Out(o).Any(x => x.Error)) continue;
                var outs = g.Out(o).Where(x => x.To != o).ToList();
                if (outs.Count == 0 || outs.Select(x => x.To).Distinct().Count() != 1 || outs[0].To == s || !c.Pos.ContainsKey(outs[0].To)) continue;
                var qn = outs[0].To;
                var (old, e0) = (c.Pos[o], Ext(c, o));
                if (qn.IsStructure || Ext(c, qn).L - e0.R <= ColumnGap + 8) continue;
                var ys = c.Pos[qn].Y + TermY(ctx, qn, outs[0].ToTerm) - TermY(ctx, o, outs[0].FromTerm);
                var before = Quality(ctx, g, c);
                foreach (var dy in new[] { 0, -8, 8, -16, 16, -24, 24, -32, 32, -40, 40, -48, 48 })
                {
                    c.Pos[o] = (old.X + Ext(c, qn).L - ColumnGap - e0.R, ys + dy);
                    var nb = Ext(c, o);
                    var after = Quality(ctx, g, c);
                    if ((nb.R <= sxs.L) == (e0.R <= sxs.L) && !c.Pos.Keys.Any(z => z != o && Ext(c, z).Overlaps(nb, StackGap))
                        && after.Crossings <= before.Crossings && after.Backward <= before.Backward)
                    {
                        Trace?.Invoke($"STRAIGHT near {o.Key}:{o.Class} -> {qn.Key} dy={dy}");
                        break;
                    }
                    c.Pos[o] = old;
                }
            }
        }
        foreach (var isl in islands)
        {
            var sx = Ext(c, s);
            var bb = Box.Union(isl.Select(o => Ext(c, o)));
            var onLeft = bb.R <= sx.L;
            var others = c.Pos.Keys.Where(o => !isl.Contains(o)).Select(o => Ext(c, o)).ToList();
            var minL = others.Min(b => b.L);
            var maxR = others.Max(b => b.R);
            (int X, int Y)? spot = null;
            for (var y = sx.T; spot is null && y + bb.H <= sx.B; y += 8)
                for (var x = onLeft ? sx.L - ColumnGap - bb.W : sx.R + ColumnGap; onLeft ? x >= minL : x + bb.W <= maxR; x += onLeft ? -8 : 8)
                {
                    var nb = new Box(x, y, bb.W, bb.H);
                    if (others.Any(b => b.Overlaps(nb, RowGap))) continue;
                    spot = (x, y);
                    break;
                }
            if (spot is not { } sp) continue;
            foreach (var o in isl) c.Pos[o] = (c.Pos[o].X + sp.X - bb.L, c.Pos[o].Y + sp.Y - bb.T);
            Trace?.Invoke($"ISLAND {string.Join(",", isl.Select(o => o.Key))} -> {sp.X},{sp.Y}");
        }
        // a free comment stays with the node it stood at: where that node went, the comment goes,
        // at the same offset, or - where that place is taken - over the node, as near as is free
        // (the user's review, 2026-12-03: the clock comment stayed behind, in the wires' way)
        if (CommentsFollow == 1)
        {
            var sxt = Ext(c, s);
            var nodesT = c.Pos.Keys.Where(o => o != s && !o.IsText && !o.IsStructure).ToList();
            foreach (var t in c.Pos.Keys.Where(o => o.IsText && !c.Pinned.Contains(o) && !c.Notes.Contains(o)).ToList())
            {
                int Dist(DObject o) => Math.Max(0, Math.Max(o.Box.L - t.Box.R, t.Box.L - o.Box.R)) + Math.Max(0, Math.Max(o.Box.T - t.Box.B, t.Box.T - o.Box.B));
                var n = nodesT.MinBy(Dist);
                if (n is null || Dist(n) > 40) { Trace?.Invoke($"COMMENT? {t.Key} far {n?.Key}"); continue; }
                // one that stood nearest a constant describes the program, not that constant (7ac):
                // it is a free note and keeps the place the note rules gave it
                if (n.IsConstant) continue;
                var te = Ext(c, t);
                var ne = Ext(c, n);
                bool Free(Box b) => (b.R <= sxt.L || b.L >= sxt.R) && !c.Pos.Keys.Any(o => o != t && Ext(c, o).Overlaps(b, 6));
                var want = new Box(c.Pos[n].X + t.Box.L - n.Box.L, c.Pos[n].Y + t.Box.T - n.Box.T, te.W, te.H);
                Box? spot = Free(want) ? want : null;
                for (var y = ne.T - 8 - te.H; spot is null && y >= ne.T - 300; y -= 8)
                    if (Free(new Box(ne.L, y, te.W, te.H))) spot = new Box(ne.L, y, te.W, te.H);
                if (spot is not { } sp || (sp.L == te.L && sp.T == te.T)) { Trace?.Invoke($"COMMENT? {t.Key} near {n.Key} spot={spot is not null} te={te.L},{te.T} ne={ne.L},{ne.T}"); continue; }
                c.Pos[t] = (c.Pos[t].X + sp.L - te.L, c.Pos[t].Y + sp.T - te.T);
                Trace?.Invoke($"COMMENT {t.Key} follows {n.Key} to {sp.L},{sp.T}");
            }
        }
        // a free comment the compaction left ON wires goes up into free room, as a free note inside
        // the code does (7ac): the note rules placed it clear of the wires as they ran then, and the
        // sides moved under it - the user-event demo's "Two loops, joined only by the Tick event."
        // came down over Register For Events' wires once the event loop stood 22 px lower
        // (2026-12-13)
        if (CommentsOffWires == 1)
        {
            var nodesW = c.Pos.Keys.Where(o => !o.IsText).ToList();
            var wires = WireBoxes(ctx, g, nodesW, c.Pos).Select(w => w.B).ToList();
            foreach (var t in c.Pos.Keys.Where(o => o.IsText && !c.Pinned.Contains(o) && !c.Notes.Contains(o)).ToList())
            {
                var te = Ext(c, t);
                if (!wires.Any(w => w.Overlaps(te)) && !nodesW.Any(o => Ext(c, o).Overlaps(te, 4))) continue;
                var rest = c.Pos.Keys.Where(o => o != t).Select(o => Ext(c, o)).ToList();
                var box = Box.Union(rest);
                bool Clear(Box b) => !rest.Any(r => r.Overlaps(b, 6)) && !wires.Any(w => w.Overlaps(b));
                Box? spot = null;
                // free room in the TOP HALF of the code, from the top down, nearest its own column
                // first: lower down the wires the writer routes later run where the plan's wire
                // boxes say nothing (a spot right of Register For Events came out on two of them)
                for (var cy = box.T; spot is null && cy + te.H <= box.T + box.H / 2; cy += 4)
                    foreach (var cx in new[] { te.L, box.L }.Concat(Enumerable.Range(0, Math.Max(0, (box.W - te.W) / 8) + 1).Select(k => box.L + k * 8)))
                        if (cx >= box.L && cx + te.W <= box.R && Clear(new Box(cx, cy, te.W, te.H))) { spot = new Box(cx, cy, te.W, te.H); break; }
                // else above all of it, in its own column
                spot ??= new Box(Math.Max(box.L, Math.Min(te.L, box.R - te.W)), box.T - RowGap - te.H, te.W, te.H);
                c.Pos[t] = (c.Pos[t].X + spot.Value.L - te.L, c.Pos[t].Y + spot.Value.T - te.T);
                Trace?.Invoke($"COMMENT {t.Key} off wires to {spot.Value.L},{spot.Value.T}");
            }
        }
        var all = Box.Union(c.Pos.Keys.Select(o => Ext(c, o)));
        foreach (var o in c.Pos.Keys.ToList()) c.Pos[o] = (c.Pos[o].X - all.L, c.Pos[o].Y - all.T);
        c.W = all.W;
        c.H = all.H;
        if (c.Rail is { } r) c.Rail = r - all.T;
        (c.Crossings, c.Backward) = Quality(ctx, g, c);
        Trace?.Invoke($"COMPACT {a.W}x{a.H} -> {c.W}x{c.H} cross={c.Crossings} back={c.Backward}");
        return c;
    }

    /// <summary>Scratch: ROWS beside the dominant structure, as cells are set in rows on a chip.
    /// What stands left of the tallest structure of the top level, and what stands right of it,
    /// is folded into rows going up from the rail - the height is there anyway - for the width
    /// that makes the whole diagram smallest. The part next to the structure keeps its place on
    /// the rail.</summary>
    private static Arrangement FoldSides(Context ctx, Diagram d, Arrangement a)
    {
        var g = Graph.Build(d, a.Pos.Keys.Where(o => !o.IsText).ToList());
        var s = a.Pos.Keys.Where(o => o.IsStructure).OrderByDescending(o => (long)Size(ctx, o).W * Size(ctx, o).H).FirstOrDefault();
        if (s is null) return a;
        Box Ext(Arrangement x, DObject o) => Extent(ctx, o, x.Pos[o].X, x.Pos[o].Y);
        if (CompactTop == 1 && Extent(ctx, s, a.Pos[s].X, a.Pos[s].Y).H * 2 >= a.H)
        {
            // compaction is taken only where it compacts: with the code in one row beside a small
            // structure it pulled the row apart - 1347 px wide for 1217, 25 crossings on 25 wires
            int Span(Arrangement x) => x.Pos.Keys.Max(o => Ext(x, o).R) - x.Pos.Keys.Min(o => Ext(x, o).L);
            var c = CompactSides(ctx, g, a, s);
            if (Span(c) <= Span(a)) a = c;
        }
        var best = a;
        foreach (var left in new[] { true, false })
        {
            var cur = best;
            var sb = Ext(cur, s);
            if (sb.H * 2 < cur.H) break;
            var side = cur.Pos.Keys.Where(o => o != s && (left ? Ext(cur, o).R <= sb.L : Ext(cur, o).L >= sb.R)).ToList();
            // satellites: a free comment, or a node wired to nothing else on its side - the static
            // VI references into the case's top. They stay where they are beside the structure and
            // step aside for the rows
            var sideSet = side.ToHashSet();
            var satellites = side.Where(o => (left && o.IsText)
                || (left && !o.IsStructure && !g.In(o).Concat(g.Out(o)).Any(e => e.From != e.To && sideSet.Contains(e.From == o ? e.To : e.From)))).ToList();
            side = side.Except(satellites).ToList();
            if (side.Count(o => !o.IsText) < 2) continue;
            var rest = cur.Pos.Keys.Where(o => !side.Contains(o)).ToList();
            var whole = Box.Union(side.Select(o => Ext(cur, o)));
            // the part that stays on the rail: the node nearest the structure
            var anchor = side.Where(o => !o.IsText).OrderBy(o => left ? -Ext(cur, o).R : Ext(cur, o).L).First();
            // Fold moves the right part left and DOWN: the left side is folded as it is and put
            // back so that its right part keeps its height (the left part rises); the right side
            // is folded upside down, so its right part rises
            int Flip(DObject o, int y) { var e = Extent(ctx, o, 0, 0); return -y - e.T - e.B; }
            var sub = new Arrangement { W = whole.W, H = whole.H };
            foreach (var o in side)
                sub.Pos[o] = (cur.Pos[o].X - whole.L, left ? cur.Pos[o].Y - whole.T : Flip(o, cur.Pos[o].Y));
            if (!left)
            {
                var t0 = side.Min(o => Extent(ctx, o, sub.Pos[o].X, sub.Pos[o].Y).T);
                foreach (var o in side) sub.Pos[o] = (sub.Pos[o].X, sub.Pos[o].Y - t0);
            }
            double Cost(Arrangement x, Box all) =>
                (double)all.W * all.H * (1 + (x.Crossings * CrossEach + x.Backward * BackEach) / 1000.0);
            (cur.Crossings, cur.Backward) = Quality(ctx, g, cur);
            var bestCost = Cost(cur, new Box(0, 0, cur.W, cur.H));
            Trace?.Invoke($"FOLDTOP left={left} side={side.Count} sub={sub.W}x{sub.H} cur={cur.W}x{cur.H} cross={cur.Crossings} back={cur.Backward}");
            void Take(Arrangement c, double penalty)
            {
                var all = Box.Union(c.Pos.Keys.Select(o => Ext(c, o)));
                (c.Crossings, c.Backward) = Quality(ctx, g, c);
                var cost = Cost(c, all) * (1 + penalty);
                Trace?.Invoke($"FOLDTOP left={left} cand all={all.W}x{all.H} cross={c.Crossings} back={c.Backward} cost={cost:0} best={bestCost:0}");
                if (cost >= bestCost) return;
                foreach (var o in c.Pos.Keys.ToList()) c.Pos[o] = (c.Pos[o].X - all.L, c.Pos[o].Y - all.T);
                c.W = all.W;
                c.H = all.H;
                if (c.Rail is { } r) c.Rail = r - all.T;
                bestCost = cost;
                best = c;
            }
            Arrangement Copy()
            {
                var c = new Arrangement { Rail = cur.Rail };
                foreach (var kv in cur.Pos) c.Pos[kv.Key] = kv.Value;
                foreach (var kv in cur.PortY) c.PortY[kv.Key] = kv.Value;
                foreach (var o in cur.Pinned) c.Pinned.Add(o);
                c.Notes.AddRange(cur.Notes);
                return c;
            }
            // right of the structure: what stands on the rail's row stays in a row, closed up, and
            // everything else - the structures the row feeds, their notes - stacks over it, the
            // way the original keeps `error out` on the rail. Once from the left edge, once each
            // no further left than what feeds it (no wire back)
            if (!left && cur.Rail is { } railY)
            {
                var onRow = side.Where(o => !o.IsText && !o.IsStructure && Ext(cur, o).T <= railY && Ext(cur, o).B >= railY).ToList();
                if (onRow.Count > 0)
                {
                    var band = Box.Union(onRow.Select(o => Ext(cur, o)));
                    var row = side.Where(o => !o.IsStructure && Ext(cur, o).B > band.T - RowGap && Ext(cur, o).T < band.B + RowGap
                                              && (!o.IsText || Ext(cur, o).H < 40)).ToList();
                    var floaters = side.Except(row).OrderBy(o => Ext(cur, o).L).ThenByDescending(o => Ext(cur, o).B).ToList();
                    // what a comment hangs on: what its arrow points at, else the node it stood at
                    var nodesSide = side.Where(o => !o.IsText).ToList();
                    int Gap(DObject p, DObject q) => Math.Max(0, Math.Max(p.Box.L - q.Box.R, q.Box.L - p.Box.R))
                                                     + Math.Max(0, Math.Max(p.Box.T - q.Box.B, q.Box.T - p.Box.B));
                    var hung = floaters.Where(o => o.IsText).ToDictionary(t => t, t =>
                        CommentArrows.TargetOf(t, nodesSide, ctx.Model.Arrows)
                        ?? nodesSide.Where(n => Gap(n, t) <= 40).MinBy(n => Gap(n, t)));
                    var under = SinkBelow == 1
                        ? floaters.Where(o => !o.IsText && !o.IsStructure && g.Out(o).All(ed => ed.To == o)
                                              && g.In(o).Any(ed => ed.From != o) && g.In(o).All(ed => ed.From == o || row.Contains(ed.From))).ToList()
                        : [];
                    var withUnder = floaters.Where(o => o.IsText && hung[o] is { } h && under.Contains(h)).ToList();
                    // the stack over the row: free comments last, so they come out on top
                    var stack = floaters.Except(under).Except(withUnder)
                        .OrderBy(o => o.IsText && hung[o] is null ? 1 : 0).ToList();
                    if (floaters.Count > 0)
                        foreach (var noBack in new[] { false, true })
                        {
                            var c = Copy();
                            // close the row up
                            var shift = 0;
                            var edge = whole.L;
                            foreach (var o in row.OrderBy(o => Ext(cur, o).L))
                            {
                                var e = Ext(cur, o);
                                if (e.L - shift > edge + ColumnGap) shift = e.L - edge - ColumnGap;
                                c.Pos[o] = (cur.Pos[o].X - shift, cur.Pos[o].Y);
                                edge = Math.Max(edge, e.R - shift);
                            }
                            band = Box.Union(row.Select(o => Ext(c, o)));
                            var placed = new List<Box>();
                            // UNDER the row: a node that only takes what the row gives it and
                            // feeds nothing - a local variable, an indicator - with the comment
                            // hung on it. Stacked over the row it stood among the structures and
                            // its wire shared a column with its neighbour's (the user's review of
                            // 2026-12-04, the Module Admin local of a DQMH Main.vi)
                            var low = new List<Box>();
                            foreach (var o in under.OrderBy(o => Ext(cur, o).L))
                            {
                                var e = Ext(cur, o);
                                var minX = g.In(o).Where(ed => ed.From != o).Max(ed => Ext(c, ed.From).R + ColumnGap);
                                var y = band.B + RowGap;
                                foreach (var q in low.Where(q => q.L < minX + e.W + ColumnGap && q.R > minX - ColumnGap))
                                    y = Math.Max(y, q.B + RowGap);
                                c.Pos[o] = (cur.Pos[o].X + minX - e.L, cur.Pos[o].Y + y - e.T);
                                low.Add(Ext(c, o));
                                foreach (var t in withUnder.Where(t => hung[t] == o))
                                {
                                    var te = Ext(cur, t);
                                    var ty = low.Where(q => q.L < minX + te.W + ColumnGap && q.R > minX - ColumnGap).Max(q => q.B) + RowGap;
                                    c.Pos[t] = (cur.Pos[t].X + minX - te.L, cur.Pos[t].Y + ty - te.T);
                                    low.Add(Ext(c, t));
                                }
                            }
                            foreach (var o in stack)
                            {
                                var e = Ext(cur, o);
                                var minX = whole.L;
                                if (noBack)
                                    foreach (var ed in g.In(o))
                                        if (ed.From != o && c.Pos.ContainsKey(ed.From) && row.Contains(ed.From))
                                            minX = Math.Max(minX, Ext(c, ed.From).R + ColumnGap);
                                var y = band.T - RowGap - e.H;
                                foreach (var q in placed.Where(q => q.L < minX + e.W + ColumnGap && q.R > minX - ColumnGap))
                                    y = Math.Min(y, q.T - RowGap - e.H);
                                // and clear of what stays where it was: with the producer on top, wider
                                // than the consumer under it, Stop Module's constant was stacked at the
                                // side's left edge 1 px after Card Simulator's property node, which
                                // stands beside the consumer, under the producer (2026-12-19)
                                for (var k = 0; k < 20; k++)
                                {
                                    var at = new Box(minX, y, e.W, e.H);
                                    var hit = rest.Where(q => !q.IsText && !q.IsStructure && Ext(c, q).Overlaps(at, StackGap)).Select(q => Ext(c, q)).ToList();
                                    if (hit.Count == 0) break;
                                    minX = hit.Max(q => q.R) + (o.IsConstant ? ConstantGap : ColumnGap);
                                    y = band.T - RowGap - e.H;
                                    foreach (var q in placed.Where(q => q.L < minX + e.W + ColumnGap && q.R > minX - ColumnGap))
                                        y = Math.Min(y, q.T - RowGap - e.H);
                                }
                                // a FREE comment - one that hangs on no node - goes to the top,
                                // level with the structure, where a reader starts: in the stack
                                // it stood between the row and what the row feeds
                                if (FreeNotesTop == 1 && o.IsText && hung[o] is null && sb.T < y
                                    && !placed.Any(q => q.Overlaps(new Box(minX, sb.T, e.W, e.H), RowGap)))
                                    y = sb.T;
                                c.Pos[o] = (cur.Pos[o].X + minX - e.L, cur.Pos[o].Y + y - e.T);
                                placed.Add(Ext(c, o));
                            }
                            Take(c, 0);
                        }
                }
            }
            var seen = new HashSet<(int, int)>();
            for (var target = sub.W - FoldStep; target >= 120; target -= FoldStep)
            {
                var f = Fold(ctx, sub, target);
                if (f is null) break;
                if (!seen.Add((f.W, f.H))) continue;
                var c = new Arrangement { Rail = cur.Rail };
                foreach (var kv in cur.PortY) c.PortY[kv.Key] = kv.Value;
                foreach (var o in cur.Pinned) c.Pinned.Add(o);
                c.Notes.AddRange(cur.Notes);
                var saved = sub.W - f.W;
                foreach (var o in rest)
                    c.Pos[o] = (satellites.Contains(o) ? Math.Max(cur.Pos[o].X - (left ? saved : 0), cur.Pos[o].X - Ext(cur, o).L + whole.L) : cur.Pos[o].X - (left ? saved : 0), cur.Pos[o].Y);
                var ay = left ? f.Pos[anchor].Y : Flip(anchor, f.Pos[anchor].Y);
                var dy = cur.Pos[anchor].Y - ay;
                foreach (var o in side)
                    c.Pos[o] = (whole.L + f.Pos[o].X, (left ? f.Pos[o].Y : Flip(o, f.Pos[o].Y)) + dy);
                // satellites step up or down to the nearest free place
                var taken = c.Pos.Keys.Where(o => !satellites.Contains(o)).Select(o => Ext(c, o)).ToList();
                foreach (var o in satellites.OrderBy(o => c.Pos[o].Y))
                {
                    var e0 = Ext(c, o);
                    for (var k = 0; k < 600; k++)
                    {
                        var off = (k + 1) / 2 * 4 * (k % 2 == 0 ? 1 : -1);
                        var e = e0.Offset(0, off);
                        if (taken.Any(t => t.Overlaps(e, RowGap))) continue;
                        c.Pos[o] = (c.Pos[o].X, c.Pos[o].Y + off);
                        break;
                    }
                    taken.Add(Ext(c, o));
                }
                // nothing folded onto what stays
                var kept = rest.Where(o => !satellites.Contains(o)).Select(o => Ext(c, o)).ToList();
                if (side.Any(o => kept.Any(k => k.Overlaps(Ext(c, o), RowGap)))) { Trace?.Invoke($"FOLDTOP left={left} target={target} f={f.W}x{f.H} overlaps"); continue; }
                Take(c, FoldTopPenalty / 100.0);
            }
        }
        return best;
    }

    public static int JointTop = 1;
    public static int DescendPasses = 2;
    public static int DescendPairs = 0;

    /// <summary>Scratch: the shapes of the structures chosen for the WHOLE diagram, by coordinate
    /// descent - each structure, largest first, takes each shape its frames allow, and the one
    /// that makes the top level smallest stays.</summary>
    private static Arrangement Descend(Context ctx, DiagramModel model, Arrangement top)
    {
        static double Cost(Arrangement a) => (double)a.W * a.H * (1 + (a.Crossings * CrossEach + a.Backward * BackEach) / 1000.0);
        var bestCost = Cost(top);
        var start = Cost(top);
        var trials = 0;
        var bestShapes = new Dictionary<DObject, StructShape>(ctx.Shapes);
        var bestChoice = new Dictionary<DObject, int>(ctx.Choice);
        for (var pass = 0; pass < DescendPasses; pass++)
        {
            var improved = false;
            var order = ctx.Pareto.Where(kv => kv.Value.Count > 1)
                .OrderByDescending(kv => kv.Value.Max(p => (double)p.W * p.H)).Select(kv => kv.Key).ToList();
            foreach (var s in order)
            {
                if (!ctx.Pareto.TryGetValue(s, out var front) || front.Count < 2) continue;
                var cur = ctx.Choice.TryGetValue(s, out var c0) ? c0 : -1;
                var curIx = cur >= 0 ? cur : front.IndexOf(front.MinBy(q => q.Cost));
                for (var k = 0; k < front.Count; k++)
                {
                    if (k == curIx) continue;
                    ctx.Choice[s] = k;
                    // the structures around it choose anew: an index pinned there names another
                    // shape once this one changed, and held the outer case at its old width
                    var freed = new Dictionary<DObject, int>();
                    DObject? freedPair = null;
                    var freedWas = model.Diagrams.TryGetValue(s.DiagramId, out var dq) && dq.Owner is { } po && ctx.Choice.TryGetValue(po, out var pw) ? pw : -1;
                    for (var x = model.Diagrams.TryGetValue(s.DiagramId, out var d0) ? d0.Owner : null; x is not null;
                         x = model.Diagrams.TryGetValue(x.DiagramId, out var d1) ? d1.Owner : null)
                        if (ctx.Choice.Remove(x, out var was)) freed[x] = was;
                    Invalidate(ctx, model, s);
                    var t = ArrangeTop(ctx, model);
                    trials++;
                    // the structure around it judges its own shapes by its own area; what the WHOLE
                    // diagram gains shows only at the top - under loops made equally wide a flatter
                    // shape costs no width. So its best few shapes are tried with this one
                    var parent = model.Diagrams.TryGetValue(s.DiagramId, out var dp) ? dp.Owner : null;
                    if (DescendPairs > 0 && parent is not null && ctx.Pareto.TryGetValue(parent, out var pf) && pf.Count > 1)
                    {
                        var pBest = -1;
                        var tBest = t;
                        foreach (var pk in Enumerable.Range(0, pf.Count).OrderBy(i => pf[i].Cost).Take(DescendPairs).ToList())
                        {
                            ctx.Choice[parent] = pk;
                            Invalidate(ctx, model, parent);
                            var tp = ArrangeTop(ctx, model);
                            trials++;
                            if (Cost(tp) < Cost(tBest) - 1) { tBest = tp; pBest = pk; }
                        }
                        if (pBest >= 0) ctx.Choice[parent] = pBest; else ctx.Choice.Remove(parent);
                        Invalidate(ctx, model, parent);
                        if (pBest >= 0) { t = ArrangeTop(ctx, model); freed.Remove(parent); freedPair = parent; }
                    }
                    if (Cost(t) < bestCost - 1)
                    {
                        bestCost = Cost(t);
                        top = t;
                        bestShapes = new Dictionary<DObject, StructShape>(ctx.Shapes);
                        bestChoice = new Dictionary<DObject, int>(ctx.Choice);
                        cur = curIx = k;
                        improved = true;
                    }
                    else
                    {
                        if (cur < 0) ctx.Choice.Remove(s); else ctx.Choice[s] = cur;
                        if (freedPair is not null) { if (freedWas >= 0) ctx.Choice[freedPair] = freedWas; else ctx.Choice.Remove(freedPair); }
                        foreach (var kv in freed) ctx.Choice[kv.Key] = kv.Value;
                        Invalidate(ctx, model, s);
                    }
                }
            }
            if (!improved) break;
        }
        // the diagram the search found, with the shapes it was made of: arranged once more the
        // shapes left from rejected trials gave another, larger one (2957798 against 2936365)
        ctx.Shapes.Clear();
        foreach (var kv in bestShapes) ctx.Shapes[kv.Key] = kv.Value;
        ctx.Choice.Clear();
        foreach (var kv in bestChoice) ctx.Choice[kv.Key] = kv.Value;
        ctx.VariantCache.Clear();
        Trace?.Invoke($"DESCEND {start:0} -> {Cost(top):0} trials={trials} choices={string.Join(",", ctx.Choice.Select(kv => kv.Key.Key + ":" + kv.Value))}");
        return top;
    }

    private static void Invalidate(Context ctx, DiagramModel model, DObject s)
    {
        for (DObject? x = s; x is not null; x = model.Diagrams.TryGetValue(x.DiagramId, out var d) ? d.Owner : null)
        {
            ctx.Shapes.Remove(x);
            if (model.Diagrams.TryGetValue(x.DiagramId, out var own)) ctx.VariantCache.Remove(own);
        }
    }

    /// <summary>Data wires that cross, and wires - error wires too - whose sink starts left of
    /// where their source ends.</summary>
    private static (int Crossings, int Backward) Quality(Context ctx, Graph g, Arrangement a)
    {
        var edges = a.Pos.Keys.Where(o => !o.IsText).SelectMany(n => g.Out(n))
            .Where(e => e.From != e.To && a.Pos.ContainsKey(e.From) && a.Pos.ContainsKey(e.To)).ToList();
        var wires = edges.Where(e => !e.Error)
            .Select(e => (A: ((double)a.Pos[e.From].X + Size(ctx, e.From).W, (double)a.Pos[e.From].Y + TermY(ctx, e.From, e.FromTerm)),
                          B: ((double)a.Pos[e.To].X, (double)a.Pos[e.To].Y + TermY(ctx, e.To, e.ToTerm)),
                          (object)e.From, (object)e.To)).ToList();
        var back = edges.Count(e => a.Pos[e.To].X < a.Pos[e.From].X + Size(ctx, e.From).W);
        return (OrthogonalCrossings(wires), back);
    }

    public static int CrossEach = 10;   // per mille of the area, per crossing
    // 100 since 2026-12-04 (30 before): over 168 diagrams 27 fewer wires back for 1.7 % more area
    public static int BackEach = 100;

    private static Arrangement Clone(Arrangement a)
    {
        var b = new Arrangement { W = a.W, H = a.H, Rail = a.Rail, Crossings = a.Crossings, Backward = a.Backward };
        foreach (var kv in a.Pos) b.Pos[kv.Key] = kv.Value;
        foreach (var o in a.Pinned) b.Pinned.Add(o);
        b.Notes.AddRange(a.Notes);
        foreach (var kv in a.PortY) b.PortY[kv.Key] = kv.Value;
        return b;
    }

    private static List<Variant> Variants(Context ctx, Diagram f)
    {
        if (ctx.VariantCache.TryGetValue(f, out var cached)) return cached;
        var list = new List<Variant>();
        ctx.VariantCache[f] = list;
        Graph? fg = null;
        var under = false;
        foreach (var diag in DiagonalVariants == 1 ? new[] { false, true } : new[] { false })
        foreach (var level in FlatVariants == 1 ? new[] { 0, -1, 1, 2 } : new[] { 0, -1 })
        {
            var nb = level < 0;
            ctx.NoBalance = nb;
            ctx.Flat = Math.Max(0, level);
            ctx.Diagonal = diag;
            var a = Arrange(ctx, f, isTop: false);
            ctx.Flat = 0;
            ctx.Diagonal = false;
            if (CompactFrames == 1 && a.Pos.Count > 2)
            {
                a = Clone(a);
                fg ??= Graph.Build(f, a.Pos.Keys.Where(o => !o.IsText).ToList());
                var w0 = a.W;
                CompactX(ctx, fg, a);
                if (a.W != w0) (a.Crossings, a.Backward) = Quality(ctx, fg, a);
            }
            if (list.Any(v => v.Folds == 0 && Same(v.A, a))) continue;
            if (Trace is not null && f.Id == Environment.GetEnvironmentVariable("LO_TRACE_DIAG"))
                Trace($"VARIANT {f.Id} nb={nb} diag={diag} W={a.W} H={a.H} rail={a.Rail}");
            list.Add(new Variant(nb, 0, a, 0) { Under = under, Diag = diag, Flat = Math.Max(0, level) });
            if (FoldFrames == 0 || level > 0) continue;
            // a loop's rail runs straight through: no fold, which would turn its error wire back
            if (FoldLoops == 0 && f.Owner is { Class: "WhileLoop" or "ForLoop" }) continue;
            var seen = new HashSet<(int, int)>();
            for (var target = a.W - FoldStep; target >= 200; target -= FoldStep)
            {
                var b = Fold(ctx, a, target);
                if (b is null) break;
                if (!seen.Add((b.W, b.H))) continue;
                fg ??= Graph.Build(f, a.Pos.Keys.Where(o => !o.IsText).ToList());
                (b.Crossings, b.Backward) = Quality(ctx, fg, b);
                list.Add(new Variant(nb, target, b, 1) { Under = under, Diag = diag, Flat = Math.Max(0, level) });
            }
        }
        ctx.NoBalance = false;
        return list;

        static bool Same(Arrangement x, Arrangement y) =>
            x.W == y.W && x.H == y.H && x.Rail == y.Rail && x.Pos.All(kv => y.Pos.TryGetValue(kv.Key, out var p) && p == kv.Value);
    }

    /// <summary>A variant's notes placed into <paramref name="width"/>: beside its code at the top
    /// where they fit, else stacked at the top-left with the code moved down by what the stack
    /// lacks - in THIS frame only.</summary>
    private static Option NotesAt(Context ctx, Variant v, int width)
    {
        var sizes = new Dictionary<DObject, (int W, int H)>();
        if (v.A.Notes.Count == 0) return new Option(v, v.A, sizes);
        var a = Clone(v.A);
        var code = a.Pos.Where(kv => !a.Notes.Contains(kv.Key)).Select(kv => Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y)).ToList();
        var codeTop = code.Count == 0 ? int.MaxValue : code.Min(b => b.T);
        var tall = Math.Max(a.H, 0) + a.Notes.Sum(t => Extent(ctx, t, 0, 0).H + RowGap) + 200;
        var spots = Fit(ctx, a.Notes, code, width, tall, width, maxTop: NotesTop == 1 ? codeTop : int.MaxValue);
        if (spots is not null)
        {
            foreach (var (t, sp) in spots)
            {
                var e = Extent(ctx, t, 0, 0);
                if ((sp.W, sp.H) != (e.W, e.H)) sizes[t] = (sp.W, sp.H);
                a.Pos[t] = (sp.L - e.L, sp.T - e.T);
                a.Pinned.Add(t);
                a.W = Math.Max(a.W, sp.R);
                a.H = Math.Max(a.H, sp.B);
            }
            return new Option(v, a, sizes);
        }
        var y0 = 0;
        foreach (var t in a.Notes.OrderBy(t => t.Box.T))
        {
            var own = Extent(ctx, t, 0, 0);
            var (w, h) = (own.W, own.H);
            if (t.Text is { Length: > 0 } text
                && ctx.Model.Diagrams.Values.Sum(d => d.Objects.Count(o => o.IsText && o.Text == text)) == 1)
            {
                var room = Math.Max(2 * own.W, width);
                var (fw, fh) = CommentSizes(t).Where(z => z.W <= room).MinBy(z => (z.H, z.W));
                if (own.H - fh >= 2 * TextMetrics.LineHeight) { sizes[t] = (fw, fh); (w, h) = (fw, fh); }
            }
            a.Pos[t] = (-own.L, y0 - own.T);
            a.Pinned.Add(t);
            a.W = Math.Max(a.W, w);
            y0 += h + RowGap;
        }
        var shift = Math.Max(0, y0 - (code.Count == 0 ? a.H : codeTop));
        if (shift > 0)
        {
            foreach (var o in a.Pos.Keys.Where(o => !a.Pinned.Contains(o)).ToList()) a.Pos[o] = (a.Pos[o].X, a.Pos[o].Y + shift);
            a.H += shift;
            if (a.Rail is { } r) a.Rail = r + shift;
        }
        a.H = Math.Max(a.H, y0 - RowGap);
        return new Option(v, a, sizes);
    }

    private static void JointFrames(Context ctx, DObject s, StructShape shape, Func<Diagram, int> offset,
                                    out int contentW, out int contentH, out int rail)
    {
        var keep = ctx.NoBalance;
        var frames = s.Frames.ToList();
        var variants = frames.ToDictionary(f => f, f => Variants(ctx, f));
        // scratch: a frame whose label is lower than the tallest may start higher, under its own
        // label - not with a note of its own, which stands in the frame's coordinates
        int Band(Diagram f) => SubdiagramLabels(f, s).Select(t => LabelBand(t, s.Box.W) + 4).DefaultIfEmpty(0).Max();
        var maxBand = frames.Max(Band);
        var slack = frames.ToDictionary(f => f, f => OwnLabels == 1 && variants[f][0].A.Notes.Count == 0 ? maxBand - Band(f) : 0);
        var noteW = frames.ToDictionary(f => f, f => variants[f][0].A.Notes.Select(t => Extent(ctx, t, 0, 0).W).DefaultIfEmpty(0).Max());
        var floor = frames.Max(f => variants[f].Min(v => offset(f) + v.A.W));
        var widths = frames.SelectMany(f => variants[f].SelectMany(v => new[] { offset(f) + v.A.W, offset(f) + v.A.W + noteW[f] }))
            .Where(w => w >= floor).Distinct().OrderBy(w => w).ToList();
        var cache = new Dictionary<(Diagram, Variant, int), Option>();
        Option At(Diagram f, Variant v, int wt)
        {
            var key = (f, v, v.A.Notes.Count == 0 ? 0 : wt);
            if (!cache.TryGetValue(key, out var o)) cache[key] = o = NotesAt(ctx, v, wt - offset(f));
            return o;
        }
        // notes stacked over the code may need more than the code: those widths too
        widths = widths.Concat(frames.SelectMany(f => variants[f].Select(v => offset(f) + At(f, v, floor).A.W)))
            .Where(w => w >= floor).Distinct().OrderBy(w => w).ToList();
        (double Cost, int Wt, int R, int Ht, Dictionary<Diagram, (Option O, int Dy)> Pick)? best = null;
        var configs = new List<(double Cost, int Wt, int R, int Ht, Dictionary<Diagram, (Option O, int Dy)> Pick)>();
        foreach (var folding in FoldFrames == 0 ? new[] { false } : new[] { false, true })
        foreach (var wt in widths)
        {
            best = null;
            var opts = frames.ToDictionary(f => f, f => variants[f].Where(v => (folding || v.Folds == 0) && offset(f) + v.A.W <= wt)
                .Select(v => At(f, v, wt)).Where(o => offset(f) + o.A.W <= wt).ToList());
            if (opts.Values.Any(l => l.Count == 0)) continue;
            var rails = opts.Values.SelectMany(l => l).Where(o => o.Rail is not null).Select(o => o.Rail!.Value).Distinct().ToList();
            if (rails.Count == 0) rails.Add(-1);
            var hFloor = opts.Max(kv => kv.Value.Min(o => o.H - slack[kv.Key]));
            foreach (var r in rails)
            {
                var hs = opts.SelectMany(kv => kv.Value.Select(o => o.Rail is { } q && r - q >= -slack[kv.Key] ? r - q + o.H : o.H - slack[kv.Key]))
                    .Where(h => h >= hFloor).Append(hFloor).Distinct().OrderBy(h => h).ToList();
                foreach (var ht in hs)
                {
                    if (best is { } b0 && (double)wt * ht >= b0.Cost) break;
                    var pen = 0.0;
                    var pick = new Dictionary<Diagram, (Option, int)>();
                    foreach (var f in frames)
                    {
                        (double P, Option O, int Dy)? c = null;
                        foreach (var o in opts[f])
                        {
                            var lo = -slack[f];
                            if (o.H + lo > ht) continue;
                            var p = (o.A.Crossings * CrossEach + o.A.Backward * BackEach) / 1000.0 / frames.Count;
                            int dy;
                            if (o.Rail is { } q && r >= 0)
                            {
                                var on = r - q;
                                if (on >= lo && on + o.H <= ht) dy = on;
                                else { dy = on >= lo ? ht - o.H : lo; p += BendEach / 100.0; }
                            }
                            else dy = lo;
                            // on a tie the variant with its columns evened out and the narrower
                            if (c is null || p < c.Value.P - 1e-9 || (Math.Abs(p - c.Value.P) < 1e-9
                                    && (o.V.Folds, o.A.W) .CompareTo((c.Value.O.V.Folds, c.Value.O.A.W)) < 0))
                                c = (p, o, dy);
                        }
                        if (c is null) { pen = double.MaxValue; break; }
                        pen += c.Value.P;
                        pick[f] = (c.Value.O, c.Value.Dy);
                    }
                    if (pen == double.MaxValue) continue;
                    if (folding && pick.Values.Any(v => v.Item1.V.Folds > 0)) pen += FoldPenalty / 100.0;
                    var cost = (double)wt * ht * (1 + pen);
                    if (best is null || cost < best.Value.Cost) best = (cost, wt, r, ht, pick);
                }
            }
            if (best is { } bb) configs.Add(bb);
        }
        // a width only a NOTE asks for has to earn it: it stays a candidate where no code's width
        // will do, or where it makes the structure a row (16 px) lower than the code's widths do.
        // The Stop Module frame's note, set in one line, made DQMH Main's event structure 93 px
        // wider than every frame's code to be 6 px lower (7ac; the joint choice had brought that
        // back); the six-line label of Stop Module's empty frame saves 33 px in one line (7ae)
        var codeWidths = frames.SelectMany(f => variants[f].Select(v => offset(f) + v.A.W)).ToHashSet();
        var codeConfigs = configs.Where(c => codeWidths.Contains(c.Wt)).ToList();
        if (codeConfigs.Count > 0)
            configs.RemoveAll(c => !codeWidths.Contains(c.Wt) && c.Ht > codeConfigs.Where(q => q.Wt <= c.Wt).Select(q => q.Ht).DefaultIfEmpty(int.MaxValue).Min() - 16);
        if (configs.Count == 0)
        {
            var pick0 = frames.ToDictionary(f => f, f => (At(f, variants[f][0], floor), 0));
            var w0 = frames.Max(f => offset(f) + pick0[f].Item1.A.W);
            var h0 = frames.Max(f => pick0[f].Item1.A.H);
            configs.Add(((double)w0 * h0, w0, -1, h0, pick0));
        }
        // the shapes none of the others beats in both width and height (penalties counted as height)
        var front = new List<(double Cost, int Wt, int R, int Ht, Dictionary<Diagram, (Option O, int Dy)> Pick)>();
        foreach (var c in configs.OrderBy(c => c.Wt).ThenBy(c => c.Cost))
            if (front.Count == 0 || c.Cost / c.Wt < front.Min(q => q.Cost / q.Wt) - 1e-6) front.Add(c);
        ctx.Pareto[s] = front.Select(c => (c.Wt, c.Ht, c.Cost)).ToList();
        Trace?.Invoke($"PARETO {s.Key} " + string.Join(" ", front.Select(c => $"{c.Wt}x{c.Ht}")));
        var pickIx = ctx.Choice.TryGetValue(s, out var ch) ? Math.Clamp(ch, 0, front.Count - 1)
            : front.IndexOf(front.MinBy(c => c.Cost));
        var (_, bw, br, bh, bp) = front[pickIx];
        contentW = 0;
        contentH = 0;
        foreach (var f in frames)
        {
            var (o, dy) = bp[f];
            // the chosen variant arranged once more, so the context holds what it decided
            var chosen = NotesAt(ctx, o.V with { A = Clone(o.V.A) }, bw - offset(f));
            foreach (var (t, z) in chosen.Sizes) ctx.TextSizes[t] = z;
            shape.Frames[f] = (chosen.A, dy);
            contentW = Math.Max(contentW, chosen.A.W);
            contentH = Math.Max(contentH, chosen.A.Pos.Count == 0 ? 0
                : chosen.A.Pos.Max(kv => Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y + (chosen.A.Pinned.Contains(kv.Key) ? 0 : dy)).B));
        }
        ctx.NoBalance = keep;
        rail = br;
        if (Trace is { } tr)
            foreach (var (f, (a, dy)) in shape.Frames) tr($"FRAME {f.Id} of {s.Key} W={a.W} H={a.H} rail={a.Rail} dy={dy} sharedRail={rail} joint={bw}x{bh}");
    }

    /// <summary>Scratch: STAIRCASE. NI's clean-up of a customer GUI keeps every frame of a case
    /// about 500 px wide and puts what follows a wide structure UNDER it, a little to the right,
    /// accepting the backward wire. Tried for target widths from the widest frame down: every
    /// frame wider than the target is folded once - its right part moved left, onto the left
    /// part's indent, and down just as far as it must to clear it - and the target with the
    /// smallest structure area (times 1 + FoldPenalty/100 for any fold) is kept.</summary>
    private static void FoldWide(Context ctx, Dictionary<Diagram, Arrangement> arrangements, Func<Diagram, int> offset)
    {
        if (arrangements.Count < 2) return;
        int W(Dictionary<Diagram, Arrangement> m) => m.Max(kv => offset(kv.Key) + kv.Value.W);
        int H(Dictionary<Diagram, Arrangement> m) => m.Values.Max(a => a.H);
        var bestArea = (double)W(arrangements) * H(arrangements);
        Dictionary<Diagram, Arrangement>? best = null;
        var cache = new Dictionary<(Diagram, int), Arrangement?>();
        for (var target = W(arrangements) - FoldStep; target >= 200; target -= FoldStep)
        {
            var trial = new Dictionary<Diagram, Arrangement>(arrangements);
            var ok = true;
            foreach (var f in arrangements.Keys)
            {
                if (offset(f) + arrangements[f].W <= target) continue;
                var key = (f, target - offset(f));
                if (!cache.TryGetValue(key, out var b)) cache[key] = b = Fold(ctx, arrangements[f], target - offset(f));
                if (b is null) { ok = false; break; }
                trial[f] = b;
            }
            if (!ok) break;
            // a frame's notes that fitted beside its code at the top must still fit there: narrowed
            // below that, DQMH Main's Start Measurement note went beside its code LOWER down
            if (FoldTopRoom == 1 && arrangements.Any(kv => kv.Value.Notes.Count > 0
                                       && TopRoom(ctx, kv.Value, W(arrangements) - offset(kv.Key), H(arrangements))
                                       && !TopRoom(ctx, trial[kv.Key], W(trial) - offset(kv.Key), H(trial))))
                continue;
            var area = (double)W(trial) * H(trial) * (1 + FoldPenalty / 100.0);
            if (area < bestArea) { bestArea = area; best = trial; }
        }
        if (best is not null) foreach (var kv in best) arrangements[kv.Key] = kv.Value;
    }

    private static bool TopRoom(Context ctx, Arrangement a, int width, int height)
    {
        var code = a.Pos.Where(kv => !a.Notes.Contains(kv.Key)).Select(kv => Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y)).ToList();
        return Fit(ctx, a.Notes, code, width, height, width, maxTop: code.Count == 0 ? int.MaxValue : code.Min(b => b.T)) is not null;
    }

    /// <summary>Folds of a frame's content to at most <paramref name="maxW"/>, the lowest result;
    /// where one fold is not enough the narrowest is folded again in what it moved (3 at most).</summary>
    private static Arrangement? Fold(Context ctx, Arrangement a, int maxW, HashSet<DObject>? frozen = null, int depth = 0)
    {
        frozen ??= [];
        var boxes = a.Pos.Where(kv => !a.Pinned.Contains(kv.Key))
            .Select(kv => (O: kv.Key, B: Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y))).ToList();
        var code = boxes.Where(t => !t.O.IsText && !frozen.Contains(t.O)).ToList();
        if (code.Count < 2) return null;
        var whole = Box.Union(boxes.Select(t => t.B));
        var leadOut = a.W - whole.R;
        var leadIn = whole.L;
        Arrangement? best = null;
        var bestH = int.MaxValue;
        (Arrangement A, HashSet<DObject> Left)? narrowest = null;
        var narrowW = a.W;
        foreach (var cut in code.Select(c => c.B.L).Distinct().OrderBy(x => x).Skip(1))
        {
            if (code.Any(c => c.B.L < cut && c.B.R > cut - ColumnGap / 2)) continue;
            bool Right((DObject O, Box B) t) => !frozen.Contains(t.O) && (t.O.IsText ? t.B.L + t.B.W / 2 >= cut : t.B.L >= cut);
            var left = boxes.Where(t => !Right(t)).Select(t => t.B).ToList();
            var leftSet = boxes.Where(t => !Right(t)).Select(t => t.O).ToHashSet();
            var right = boxes.Where(Right).Select(t => t.B).ToList();
            if (left.Count == 0 || right.Count == 0) continue;
            var lb = Box.Union(left);
            var rb = Box.Union(right);
            var anchors = boxes.Where(t => !Right(t) && !frozen.Contains(t.O)).Select(t => t.B.L).Append(lb.L).Distinct();
            foreach (var anchor in anchors)
            {
                var dx = anchor + FoldIndent - rb.L;
                if (dx >= 0) continue;
                var newW = Math.Max(lb.R, rb.R + dx) - Math.Min(lb.L, rb.L + dx) + leadIn + leadOut;
                var dy = 0;
                foreach (var r in right)
                    foreach (var l in left)
                        if (r.L + dx < l.R + StackGap && r.R + dx > l.L - StackGap)
                            dy = Math.Max(dy, l.B + FoldGap - r.T);
                var newH = Math.Max(lb.B, rb.B + dy) - Math.Min(lb.T, rb.T + dy);
                if (newW > maxW && (newW >= narrowW || depth >= 2)) continue;
                if (newW <= maxW && newH >= bestH) continue;
                var top = Math.Min(lb.T, rb.T + dy) - whole.T;
                var lft = Math.Min(lb.L, rb.L + dx) - whole.L;
                var b = new Arrangement { W = newW, H = newH, Rail = a.Rail is { } r0 ? r0 - top : null };
                foreach (var kv in a.Pos)
                {
                    if (a.Pinned.Contains(kv.Key)) { b.Pos[kv.Key] = kv.Value; continue; }
                    var move = Right((kv.Key, Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y)));
                    b.Pos[kv.Key] = (kv.Value.X + (move ? dx : 0) - lft, kv.Value.Y + (move ? dy : 0) - top);
                }
                foreach (var o in a.Pinned) b.Pinned.Add(o);
                b.Notes.AddRange(a.Notes);
                foreach (var kv in a.PortY) b.PortY[kv.Key] = kv.Value;
                if (newW <= maxW) { best = b; bestH = newH; }
                else { narrowest = (b, leftSet); narrowW = newW; }
            }
        }
        if (best is null && narrowest is { } n && depth < 2)
            return Fold(ctx, n.A, maxW, n.Left, depth + 1);
        return best;
    }

    /// <summary>A frame arranged with its columns evened out and without, the lower kept (the narrower
    /// on a tie): evened out, DQMH's event frames came out taller where a new column took a node
    /// the rail then had to pass.</summary>
    private static Arrangement LowerOf(Context ctx, Diagram f)
    {
        ctx.NoBalance = true;
        var plain = Arrange(ctx, f, isTop: false);
        ctx.NoBalance = false;
        var even = Arrange(ctx, f, isTop: false);
        if (even.H < plain.H || (even.H == plain.H && even.W <= plain.W)) return even;
        ctx.NoBalance = true;
        plain = Arrange(ctx, f, isTop: false);
        ctx.NoBalance = false;
        return plain;
    }

    /// <summary>Wider gaps a frame may take, tried widest first, when its structure is wider than
    /// the frame needs.</summary>
    private static readonly int[] SpreadSteps = [48, 36, 24, 12];

    /// <summary>
    /// "If you have the room, use it" (the user's review of ATM_DQMH_Cold, 2026-10-19). Every frame
    /// of a structure gets the size of the largest, so a short event frame - Verify Account, Get
    /// Balance - sat squeezed at the left of 772 px with 250 px of code: its constants stacked
    /// and lifted over the node before, where the wire from the Event Data Node had to come down,
    /// and LabVIEW took that wire round the far side and back. Such a frame is arranged again with
    /// wider gaps and no lifted constant, kept when it stays inside what the structure has anyway:
    /// no wider than the widest frame, no higher above the shared rail or below it than the
    /// highest.
    /// </summary>
    private static void UseTheRoom(Context ctx, Dictionary<Diagram, Arrangement> arrangements, Func<Diagram, int> offset)
    {
        if (arrangements.Count < 2) return;
        var width = arrangements.Max(kv => offset(kv.Key) + kv.Value.W);
        var railed = arrangements.Values.Where(a => a.Rail is not null).ToList();
        var above = railed.Select(a => a.Rail!.Value).DefaultIfEmpty(0).Max();
        var below = railed.Select(a => a.H - a.Rail!.Value).DefaultIfEmpty(0).Max();
        var height = arrangements.Values.Max(a => a.H);
        foreach (var f in arrangements.Keys.ToList())
        {
            var a = arrangements[f];
            // a frame with a note of its own keeps its room for the note: spread, the code of the
            // NI-cleaned DQMH's Start Measurement frame rose, and its #CodeNeeded block went from
            // the frame's top left to its bottom right
            if (a.Pos.Count < 2 || a.Notes.Count > 0 || offset(f) + a.W > width - 2 * ColumnGap) continue;
            foreach (var extra in SpreadSteps)
            {
                var b = Arrange(ctx, f, isTop: false, extraGap: extra);
                var fits = offset(f) + b.W <= width && (b.Rail is { } r
                    ? a.Rail is not null && r <= above && b.H - r <= below
                    : a.Rail is null && b.H <= height);
                if (!fits) continue;
                arrangements[f] = b;
                break;
            }
        }
    }

    /// <summary>
    /// Where a tunnel on the TOP border feeds a terminal inside, the terminal's x in each frame's
    /// content - the wire leaves the tunnel downwards. The reply payload of DQMH's request-and-reply
    /// frames enters the notifier case through its top border; left where the scripting put it,
    /// at the right, its wire ran 33 px west to Send Notification in four frames (the user's
    /// review of ATM_DQMH_Cold, 2026-10-20).
    /// </summary>
    private static List<(Box Port, int Index, int X)> TopSinks(Context ctx, DObject s, StructShape shape)
    {
        var list = new List<(Box, int, int)>();
        for (var i = 0; i < s.Tunnels.Count; i++)
        {
            var port = s.Tunnels[i];
            if (port.T > s.Box.T + 4 || port.L <= s.Box.L + 4 || port.R >= s.Box.R - 4) continue;
            foreach (var (f, (a, _)) in shape.Frames)
                foreach (var w in f.Wires.Where(w => w.Ends.Any(e => port.Meets(e.X, e.Y))))
                    foreach (var (ex, ey) in w.Ends.Where(e => !port.Meets(e.X, e.Y)))
                        foreach (var o in f.Objects.Where(a.Pos.ContainsKey))
                            if (o.Terms.FirstOrDefault(t => t.Box.L == ex && t.Box.T == ey) is { } t)
                                list.Add((port, i, a.Pos[o].X + t.Box.L - o.Box.L + shape.FrameDx.GetValueOrDefault(f)));
        }
        return list;
    }

    /// <summary>The room a top tunnel needs left of the terminal it feeds: its own width and a
    /// lane, so its wire comes down and turns right into the terminal.</summary>
    private static int TopTunnelRoom(Context ctx, DObject s, StructShape shape) =>
        TopSinks(ctx, s, shape).Select(t => t.Port.W + Lane + 6 - t.X).DefaultIfEmpty(0).Max() is var need && need > 0 ? need : 0;

    private static void TopTunnels(Context ctx, DObject s, StructShape shape, int rightInset)
    {
        foreach (var g in TopSinks(ctx, s, shape).GroupBy(t => t.Index))
        {
            var port = g.First().Port;
            var x = shape.Left + g.Min(t => t.X) - Lane - port.W;
            shape.TopPorts.Add((g.Key, port, Math.Clamp(x, 4, Math.Max(4, shape.W - rightInset - port.W))));
        }
    }

    /// <summary>The height a subdiagram label takes on a structure <paramref name="structureW"/>
    /// wide: its own box for a one-line label or one whose text the dump did not read, else the
    /// lines its text wraps to at that width, never more than its box held.</summary>
    internal static int LabelBand(DObject t, int structureW)
    {
        var capacity = t.Box.H / TextMetrics.LineHeight;
        if (t.Text is null || capacity <= 1) return t.Box.H;
        var lines = Math.Min(capacity, TextMetrics.WrappedLines(t.Text, Math.Max(1, structureW - LabelTextPad)));
        return t.Box.H - (capacity - lines) * TextMetrics.LineHeight;
    }

    /// <summary>The width a subdiagram label needs to show its text in the lines its box holds:
    /// on one line for a one-line label, else the narrowest width (from its own box up) at which
    /// the wrapped text fits.</summary>
    internal static int LabelWidth(DObject t)
    {
        var text = t.Text!;
        var oneLine = TextMetrics.Lines(text).Max(l => TextMetrics.Width(l)) + LabelTextPad;
        var capacity = Math.Max(1, t.Box.H / TextMetrics.LineHeight);
        if (capacity == 1) return oneLine;
        for (var w = Math.Max(t.Box.W, 2 * LabelTextPad); w < oneLine && w < SubdiagramLabelMax; w += 8)
            if (TextMetrics.WrappedLines(text, w - LabelTextPad) <= capacity) return w;
        return Math.Min(oneLine, SubdiagramLabelMax);
    }

    /// <summary>
    /// A frame's notes go where the frame has room - the top left first, then beside the code -
    /// once every frame's size is known, since all frames of a structure share one size and a
    /// frame with little code has room to spare. Only a note that fits nowhere makes the structure
    /// grow: a band across its top that every frame's code moves down by. Stacking each note above
    /// its code instead made the frames as tall as the tallest code plus the tallest notes, and
    /// put the code of every short frame at the bottom under an empty field.
    /// </summary>
    private static void FitNotes(Context ctx, StructShape shape, ref int contentW, ref int contentH, ref int rail,
                                 Func<Diagram, int> dataDx)
    {
        var all = shape.Frames.Values.SelectMany(v => v.A.Notes).ToList();
        if (all.Count == 0) return;
        contentW = Math.Max(contentW, all.Max(t => Extent(ctx, t, 0, 0).W));
        var shortfall = new Dictionary<Diagram, int>();
        foreach (var (f, (a, dy)) in shape.Frames)
        {
            if (a.Notes.Count == 0) continue;
            var code = a.Pos.Where(kv => !a.Notes.Contains(kv.Key))
                .Select(kv => Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y + (a.Pinned.Contains(kv.Key) ? 0 : dy))).ToList();
            // a frame whose code starts right of a wide Event Data Node has that much less width:
            // fitted into the whole width, the Stop Module frame's note stood 94 px past every
            // frame's code and widened DQMH Main's event structure by that (7ac)
            var dx = dataDx(f);
            // at the top only - above the code or beside it, never lower down (the user's decision of
            // 2026-12-03: a note may rather move above the code and make the frame taller)
            var codeTopN = code.Count == 0 ? int.MaxValue : code.Min(b => b.T);
            var spots = Fit(ctx, a.Notes, code, contentW - dx, contentH, contentW - dx, maxTop: NotesTop == 1 ? codeTopN : int.MaxValue);
            if (spots is null)
            {
                // no room at this width: a frame as tall as the code and a little wider may hold
                // them beside it - taken where widening costs less area than growing would
                var stackH = a.Notes.Sum(t => Extent(ctx, t, 0, 0).H + RowGap);
                var codeTop0 = code.Count == 0 ? contentH : code.Min(b => b.T);
                // widened, the note goes BESIDE the code at the frame's top, never lower: the first
                // free spot scanning down put Start Measurement's #CodeNeeded block at the bottom
                // right once a constant over a Bundle raised that frame's code (2026-12-01)
                var wide = Fit(ctx, a.Notes, code, contentW - dx + a.Notes.Max(t => Extent(ctx, t, 0, 0).W), contentH, contentW - dx,
                               maxTop: codeTop0);
                // the cost of each way out, in area: growing by the stack's shortfall above the code
                var best = (long)Math.Max(0, stackH - codeTop0) * contentW;
                var extraW = 0;
                if (wide is not null)
                {
                    var w = Math.Max(0, wide.Values.Max(b => b.R) + dx - contentW);
                    // width counts double: a diagram runs out of width first (a 1920 px screen,
                    // and the user's goal of about 1600 x 950 for DQMH's Main). Counted alike, the
                    // Error frame's notes went beside its code once the Initialize frame was
                    // balanced lower, and the message loop grew 340 px wider for 137 px less height
                    if (2L * w * contentH < best)
                    {
                        spots = wide;
                        extraW = w;
                        best = 2L * w * contentH;
                    }
                }
                // or a few px taller, where the note fits under the code: the cluster constant
                // over the Stop Module frame's Bundle By Name raised its code 7 px, the note under
                // it no longer fitted, and went beside it at 174 px more width (2026-10-19)
                var extraH = 0;
                // ... counted double as well, since it takes the note off the frame's top: at par,
                // Start Measurement's #CodeNeeded block went under its code for 28 px of height
                // rather than beside it at the top for 32 px of width (2026-12-01)
                for (var k = 4; k <= 3 * RowGap && 2L * k * contentW < best; k += 4)
                {
                    if (NotesTop == 1 || Fit(ctx, a.Notes, code, contentW - dx, contentH + k, contentW - dx) is not { } tall) continue;
                    spots = tall;
                    extraW = 0;
                    extraH = k;
                    break;
                }
                contentW += extraW;
                contentH += extraH;
            }
            if (spots is not null)
            {
                foreach (var (t, sp) in spots)
                {
                    var e = Extent(ctx, t, 0, 0);
                    if ((sp.W, sp.H) != (e.W, e.H)) ctx.TextSizes[t] = (sp.W, sp.H);
                    a.Pos[t] = (sp.L - e.L, sp.T - e.T);
                    a.Pinned.Add(t);
                }
                continue;
            }
            // no room for all of them: they stack at the frame's top-left, and the structure grows
            // by what that stack lacks above this frame's code - not by the whole stack
            var y0 = 0;
            foreach (var t in a.Notes.OrderBy(t => t.Box.T))
            {
                // each at its FLATTEST size that the frame's width holds: at its own 98 x 107 the
                // timeout note of Stop Module's "No Error" case made that case, and every structure
                // round it, 70 px taller than their code (the user's review of Cold_10, 7ae). Only
                // a text no other comment of the VI has, since the router finds it by its text
                if (t.Text is { Length: > 0 } text
                    && ctx.Model.Diagrams.Values.Sum(d => d.Objects.Count(o => o.IsText && o.Text == text)) == 1)
                {
                    var own = Extent(ctx, t, 0, 0);
                    var room = Math.Max(2 * own.W, contentW - dx);
                    var (fw, fh) = CommentSizes(t).Where(z => z.W <= room).MinBy(z => (z.H, z.W));
                    if (own.H - fh >= 2 * TextMetrics.LineHeight) ctx.TextSizes[t] = (fw, fh);
                }
                var e = Extent(ctx, t, 0, 0);
                a.Pos[t] = (-e.L, y0 - e.T);
                y0 += e.H + RowGap;
            }
            var codeTop = code.Count == 0 ? contentH : code.Min(b => b.T);
            shortfall[f] = Math.Max(0, y0 - codeTop);
        }
        if (shortfall.Count == 0) return;
        // frames on the shared rail all move down by the largest shortfall among them; a frame
        // with no rail keeps its code at the top and moves only by its own
        var growth = shortfall.Where(kv => shape.Frames[kv.Key].A.Rail is not null).Select(kv => kv.Value).DefaultIfEmpty(0).Max();
        foreach (var f in shape.Frames.Keys.ToList())
        {
            var (a, dy) = shape.Frames[f];
            var shift = a.Rail is not null && rail >= 0 ? growth : shortfall.GetValueOrDefault(f);
            if (shift > 0)
                foreach (var o in a.Pinned.Where(o => NotesTop == 0 || !a.Notes.Contains(o)).ToList()) a.Pos[o] = (a.Pos[o].X, a.Pos[o].Y + shift);
            if (shortfall.ContainsKey(f)) foreach (var t in a.Notes) a.Pinned.Add(t);
            shape.Frames[f] = (a, dy + shift);
        }
        if (rail >= 0) rail += growth;
        contentH = shape.Frames.Values.Max(v => v.A.Pos.Count == 0 ? 0
            : v.A.Pos.Max(kv => Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y + (v.A.Pinned.Contains(kv.Key) ? 0 : v.Dy)).B));
    }

    /// <summary>Spots for every note of a frame, top-left first, clear of its code and of each
    /// other within width x height; null when one does not fit. A spot past
    /// <paramref name="preferredW"/> is taken only where nothing inside it fits.</summary>
    private static Dictionary<DObject, Box>? Fit(Context ctx, List<DObject> notes, List<Box> code, int width, int height, int preferredW,
                                                int maxTop = int.MaxValue)
    {
        var taken = code.ToList();
        var spots = new Dictionary<DObject, Box>();
        foreach (var t in notes.OrderBy(t => t.Box.T).ThenBy(t => t.Box.L))
        {
            var e = Extent(ctx, t, 0, 0);
            Box? spot = null;
            foreach (var limit in width > preferredW ? new[] { preferredW, width } : [width])
            {
                for (var y = 0; y + e.H <= height && y <= maxTop && spot is null; y += 4)
                    for (var x = 0; x + e.W <= limit; x += 8)
                    {
                        var c = new Box(x, y, e.W, e.H);
                        if (taken.Any(b => b.Overlaps(c, LabelGap))) continue;
                        spot = c;
                        break;
                    }
                if (spot is not null) break;
            }
            // else wrapped to another size, inside the preferred width only: a note at its own size
            // beside the Stop Module frame's code made the event structure 94 px wider than any
            // frame's code (7ac). Only a text no other comment of the VI has, since the router
            // finds the comment by its text
            if (spot is null && t.Text is { Length: > 0 } text
                && ctx.Model.Diagrams.Values.Sum(d => d.Objects.Count(o => o.IsText && o.Text == text)) == 1)
                foreach (var (w, h) in CommentSizes(t).Skip(1).Reverse())
                {
                    for (var y = 0; y + h <= height && y <= maxTop && spot is null; y += 4)
                        for (var x = 0; x + w <= Math.Min(width, preferredW); x += 8)
                        {
                            var c = new Box(x, y, w, h);
                            if (taken.Any(b => b.Overlaps(c, LabelGap))) continue;
                            spot = c;
                            break;
                        }
                    if (spot is not null) break;
                }
            if (spot is not { } sp) return null;
            spots[t] = sp;
            taken.Add(sp);
        }
        return spots;
    }

    /// <summary>
    /// Where each tunnel, shift register and case selector goes, per border:
    /// <list type="bullet">
    /// <item>An error port sits on the rail. With several error ports on one border, the one whose
    /// inside wire comes from the rail keeps it, and the others stack above it in the order their
    /// wires come from, so two error wires meet a Merge Errors outside without crossing.</item>
    /// <item>Any other port is level with the terminal its inside wire meets. A port with nothing
    /// inside to level with (a refnum passed straight through every frame) goes to the top, where
    /// DQMH's own layout carries such refnums.</item>
    /// <item>Error ports are the lowest on their border. With the event loop's shift register left
    /// under its error tunnel, CleanUpWire routed the error wire round the whole loop to avoid
    /// crossing it.</item>
    /// </list>
    /// </summary>
    private static void Ports(Context ctx, DObject s, StructShape shape, int bottomInset)
    {
        var ports = s.Tunnels.Select((b, i) => new Port { Index = i, Old = b })
            .Concat(s.ShiftRegs.Select((b, i) => new Port { ShiftRegister = true, Index = i, Old = b, Below = s.Below(i) }))
            .ToList();
        // the selector ("?") is not in Tunnels[], and an error cluster wired to it enters every frame
        // through it: left where it was it made the error rail bend down to it and back
        if (s.Selector is { } sel) ports.Add(new Port { Selector = true, Old = sel.Box });
        // the dynamic event terminals go to the top, under the timeout terminal, where LabVIEW puts
        // them and every DQMH Main has them: left where NI's clean-up had them they sat by the rail
        foreach (var t in s.DynamicTerms)
            ports.Add(new Port { Dynamic = true, Index = t.Box.L <= s.Box.L + 4 ? 0 : 1, Old = t.Box });
        foreach (var p in ports)
        {
            // Shift Registers[] hands back the RIGHT register of each pair (measured: on the right
            // border); the side is read from where the port is, for every kind
            var left = p.Old.L <= s.Box.L + 4;
            var right = p.Old.R >= s.Box.R - 4;
            if (left == right) continue;                    // top or bottom border: left alone
            p.Left = left;
            var outer = s.Terms.FirstOrDefault(t => p.Old.Meets(t.Box.L, t.Box.T));
            // or where its outside wire ends on an error terminal: the dump names a tunnel only
            // after a control terminal that feeds it, so the ATM's loops, fed by Obtain Queue's
            // `error out`, had unnamed error tunnels and the producer loop no rail at all
            p.Error = (outer is not null && IsError(outer.Name)) || OuterIsError(ctx, s, p.Old);
            p.Inner = p.Dynamic ? null : InnerY(ctx, s, shape, p);
            p.RelY = p.Dynamic ? shape.PortTop + 2 + p.Old.H / 2 : p.Inner ?? (shape.PortTop + 6 + p.Old.H / 2);
            (p.OuterNode, p.OuterOffset) = OuterEnd(ctx, s, p.Old);
            p.Room = PortRoom(p.Old, p.OuterNode);
            shape.Ports.Add(p);
        }
        // ports fed by one node outside keep that node's terminal order: DQMH's Dequeue Message
        // feeds the queue, the message (the selector) and the message data, and levelled each by
        // its own inside wire the three crossed - CleanUpWire then took the data wire right round
        // the case structure. A port with nothing inside to level with goes next to its neighbour.
        foreach (var group in shape.Ports.Where(p => !p.Error && !p.Dynamic && p.OuterNode is not null)
                     .GroupBy(p => (p.Left, p.OuterNode)).Where(g => g.Count() > 1))
        {
            var ordered = group.OrderBy(p => p.OuterOffset).ToList();
            var known = ordered.Where(p => p.Inner is not null).Select(p => p.RelY).OrderBy(y => y).ToList();
            var start = known.Count > 0 ? known[0] : ordered[0].RelY;
            int? prev = null;
            foreach (var p in ordered)
            {
                var y = p.Inner is null ? (prev ?? start) : p.RelY;
                if (prev is { } pv) y = Math.Max(y, pv + p.Old.H + 2);
                p.RelY = y;
                prev = y + p.Below;
            }
        }
        // a shift register is a PAIR, one register on each border at one height: it counts on both
        // sides. Spread per side alone, a left tunnel of the ATM consumer loop landed on the left
        // register of a pair that was only ever sorted on the right
        var maxBottom = Math.Max(shape.PortTop, shape.H - bottomInset);
        var stackFloor = Math.Min(maxBottom, StackFloor(s, shape.H) ?? maxBottom);
        int Floor(Port p) => p.Below > 0 ? stackFloor : maxBottom;
        bool[] SidesOf(Port p) => p.ShiftRegister ? [true, false] : [p.Left];
        // an event frame's Event Data Node covers the left border where it stands, and a wire
        // from a left port at that height runs BEHIND it: the error and queue wires of the ATM's
        // Right Buttons frame did (the user's review, 2026-12-01, docs/diagram-layout.md 7k).
        // LabVIEW does not move it - it stays where it was and only rises with a bottom that
        // shrinks past it - so the left ports stay above it
        // only one in the LOWER half: where it stands at the top (DosingLine's event frames) the
        // ports are below it already, and pushed over it they would pile up under the label
        // the lower half of the STRUCTURE: taken of the ports' range, a border that needed room
        // for its ports (the range then starts 58 px down) put the ATM's data node at 123 one
        // pixel into the upper half, and two ports went behind it again
        var dataTop = DataNodeTop(s, shape, bottomInset) is { } dn && dn >= shape.H / 2 ? dn : (int?)null;
        var errTop = new Dictionary<bool, int> { [true] = int.MaxValue, [false] = int.MaxValue };
        foreach (var side in new[] { true, false })
        {
            var errors = shape.Ports.Where(p => p.Error && SidesOf(p).Contains(side)).ToList();
            if (shape.Rail is not { } rail || errors.Count == 0) continue;
            // the one whose wire comes from the rail keeps it; the rest stack above it,
            // the nearest to the rail lowest
            // of two as near, the SHIFT REGISTER: it stands on both borders, and put on the rail for the right
            // one alone it came down on the left tunnel that had kept it (a test VI of 2026-12-22)
            // and a register before any tunnel, however near: each side is stacked by itself, the right one had
            // only the register and put it on the rail, where the left one had put its tunnel - the two lay on
            // each other, and LabVIEW dropped the wire into both from a 17.0 file (eBad, 2026-12-24)
            var keeper = errors.OrderBy(p => !p.ShiftRegister).ThenBy(p => Math.Abs((p.Inner ?? int.MinValue / 2) - rail)).First();
            keeper.RelY = side && dataTop is { } dt0 && rail + keeper.Room / 2 + StackGap > dt0
                ? Math.Max(shape.PortTop + keeper.Room / 2, dt0 - StackGap - keeper.Room / 2) : rail;
            // by their ROOM, as the ports above them are: by the bare tunnel height the port over
            // Handle ATM Command's error tunnel stood 5 px nearer it than its control terminal
            // stood to `error in`, and that wire bent
            var top = keeper.RelY - keeper.Room / 2;
            foreach (var p in errors.Where(p => p != keeper).OrderBy(p => !p.ShiftRegister).ThenByDescending(p => p.Inner ?? int.MinValue))
            {
                top -= StackGap + p.Room + p.Below;
                p.RelY = top + p.Room / 2;
            }
            errTop[side] = top;
        }
        // everything else: in the order it asks for, without overlap on either border it sits on,
        // then pushed up above the error ports and off the bottom
        var rest = shape.Ports.Where(p => !p.Error || shape.Rail is null).OrderBy(p => !p.Dynamic).ThenBy(p => p.RelY).ToList();
        var prevBottom = new Dictionary<bool, int> { [true] = shape.PortTop - StackGap, [false] = shape.PortTop - StackGap };
        foreach (var p in rest)
        {
            var sides = SidesOf(p);
            var t = Math.Max(p.RelY - p.Room / 2, sides.Max(sd => prevBottom[sd]) + StackGap);
            t = Math.Min(t, Floor(p) - p.Room - p.Below);
            p.RelY = t + p.Room / 2;
            foreach (var sd in sides) prevBottom[sd] = t + p.Room + p.Below;
        }
        var limit = new Dictionary<bool, int>
        {
            [true] = Math.Min(dataTop is { } dt ? Math.Min(maxBottom, dt - StackGap) : maxBottom, errTop[true] - StackGap),
            [false] = Math.Min(maxBottom, errTop[false] - StackGap),
        };
        for (var i = rest.Count - 1; i >= 0; i--)
        {
            var p = rest[i];
            var sides = SidesOf(p);
            var lim = Math.Min(Floor(p), sides.Min(sd => limit[sd]));
            if (p.RelY - p.Room / 2 + p.Room + p.Below > lim) p.RelY = Math.Max(shape.PortTop, lim - p.Room - p.Below) + p.Room / 2;
            foreach (var sd in sides) limit[sd] = p.RelY - p.Room / 2 - StackGap;
        }
    }

    /// <summary>Where the highest Event Data Node of an event structure's frames will stand once the
    /// structure has its planned height, below the structure's top: where it stood, or higher where
    /// the planned bottom comes up past it (measured on the ATM's main VI: after our layout every
    /// data node of the event structure sat exactly on its frame's bottom, 40 px higher than before).
    /// Null for anything without one.</summary>
    private static int? DataNodeTop(DObject s, StructShape shape, int bottomInset)
    {
        var tops = s.Frames.SelectMany(f => f.Objects.Where(o => IsBorderNode(f, o) && IsEventDataNode(o)))
            .Select(o => Math.Min(o.Box.T - s.Box.T, shape.H - bottomInset - o.Box.H)).ToList();
        return tops.Count == 0 ? null : tops.Min();
    }

    /// <summary>The height the busier side border needs to hold its ports one above the other:
    /// tunnels, shift registers (a pair, so both sides), the case selector and the dynamic event
    /// terminals.</summary>
    private static int BorderNeed(Context ctx, DObject s)
    {
        int left = 0, right = 0;
        void Add(Box b, bool both, int below = 0)
        {
            var l = b.L <= s.Box.L + 4;
            var r = b.R >= s.Box.R - 4;
            var room = PortRoom(b, OuterEnd(ctx, s, b).Node) + below;
            if (both || (l && !r)) left += room + StackGap;
            if (both || (r && !l)) right += room + StackGap;
        }
        foreach (var t in s.Tunnels) Add(t, false);
        for (var i = 0; i < s.ShiftRegs.Count; i++) Add(s.ShiftRegs[i], true, s.Below(i));
        if (s.Selector is { } sel) Add(sel.Box, false);
        foreach (var t in s.DynamicTerms) Add(t.Box, false);
        return Math.Max(left, right) + 4;
    }

    private static int PortRoom(Box port, DObject? outer) => outer switch
    {
        { IsConstant: true } c => Math.Max(port.H, c.Box.H + c.Overhang.T + c.Overhang.B),
        // a port fed by a control terminal takes the terminals' pitch, so each can stand level
        // with its port: 15 px apart, Handle ATM Command's tunnels left every input wire bent
        { IsControlTerminal: true } t => Math.Max(port.H, t.Box.H + TerminalGap - StackGap),
        _ => port.H,
    };

    /// <summary>The node a port's OUTSIDE wire runs to, in the structure's own diagram, and the
    /// middle of that terminal below the node's top; (null, 0) for a wire to another border or to
    /// nothing.</summary>
    /// <summary>Whether a port's OUTSIDE wire ends on an error terminal of a node. A shift
    /// register on the right border counts with its left partner at the same height: Shift
    /// Registers[] lists only the right one, and the ATM's producer loop takes its error in by
    /// the left.</summary>
    private static bool OuterIsError(Context ctx, DObject s, Box port)
    {
        if (!ctx.Model.Diagrams.TryGetValue(s.DiagramId, out var d)) return false;
        var boxes = port.L > s.Box.L + s.Box.W / 2 ? new[] { port, port with { L = s.Box.L } } : [port];
        foreach (var w in d.Wires.Where(w => w.Ends.Any(e => boxes.Any(b => b.Meets(e.X, e.Y)))))
            foreach (var (ex, ey) in w.Ends.Where(e => !boxes.Any(b => b.Meets(e.X, e.Y))))
                foreach (var o in d.Objects.Where(o => o != s && !o.IsStructure))
                    if (o.Terms.Any(t => t.Box.L == ex && t.Box.T == ey && IsError(t.Name))
                        || (o.IsControlTerminal && o.Box.L == ex && o.Box.T == ey && IsError(o.OwnName)))
                        return true;
        return false;
    }

    private static (DObject? Node, int Offset) OuterEnd(Context ctx, DObject s, Box port)
    {
        if (!ctx.Model.Diagrams.TryGetValue(s.DiagramId, out var d)) return (null, 0);
        foreach (var w in d.Wires.Where(w => w.Ends.Any(e => port.Meets(e.X, e.Y))))
            foreach (var (ex, ey) in w.Ends.Where(e => !port.Meets(e.X, e.Y)))
            {
                foreach (var o in d.Objects.Where(o => o != s && !o.IsStructure))
                    if (o.Terms.FirstOrDefault(t => t.Box.L == ex && t.Box.T == ey) is { } t)
                        return (o, t.Box.T + t.Box.H / 2 - o.Box.T);
                // a constant lists no terminal: its wire ends on its body; nor does a control
                // terminal, whose wire ends at its top-left corner
                if (d.Objects.Where(o => o.IsConstant && o.Box.Contains(ex, ey, 2))
                        .OrderBy(o => o.Box.L == ex && o.Box.T == ey ? 0 : 1).FirstOrDefault() is { } c)
                    return (c, c.Box.H / 2);
                if (d.Objects.FirstOrDefault(o => o.IsControlTerminal && o.Box.L == ex && o.Box.T == ey) is { } ct)
                    return (ct, ct.Box.H / 2);
            }
        return (null, 0);
    }

    /// <summary>The y a port's inside wire asks for: the terminal it meets in the first frame that
    /// has one. Where the wire fans out inside that frame - DQMH's class wire runs to both loops -
    /// the LOWEST end wins: the wire then arrives near the rail, where its source outside sits, and
    /// branches up inside instead of climbing outside and coming back down.</summary>
    private static int? InnerY(Context ctx, DObject s, StructShape shape, Port p0)
    {
        var (port, shiftRegister) = (p0.Old, p0.ShiftRegister);
        // Shift Registers[] gives the RIGHT register; its LEFT twin is the end at the same height
        // on the left border - and only there: a dynamic event terminal level with the register
        // inside counted as the register too, and the port lost its inside end
        bool AtPort((int X, int Y) e) => port.Meets(e.X, e.Y)
            || (shiftRegister && LevelWith(p0, e.Y) && e.X <= s.Box.L + port.W + 2);
        foreach (var (f, (a, dy)) in shape.Frames)
        {
            var found = new List<int>();
            foreach (var w in f.Wires.Where(w => w.Ends.Any(AtPort)))
            {
                // a stacked register's lower terminals ask for the height of the FIRST one
                var under = p0.Below > 0 ? Math.Max(0, w.Ends.First(AtPort).Y - port.T) : 0;
                foreach (var (ex, ey) in w.Ends.Where(e => !AtPort(e)))
                    foreach (var o in f.Objects)
                    {
                        if (!a.Pos.TryGetValue(o, out var p)) continue;
                        var term = o.Terms.FirstOrDefault(t => t.Box.L == ex && t.Box.T == ey);
                        var oy = a.Pinned.Contains(o) ? 0 : dy;
                        if (term is not null) { found.Add(shape.Top + oy + p.Y + TermY(ctx, o, term) - under); break; }
                        if ((o.IsControlTerminal || o.IsConstant) && o.Box.Contains(ex, ey, 1))
                        { found.Add(shape.Top + oy + p.Y + o.Box.H / 2 - under); break; }
                    }
            }
            if (found.Count > 0) return found.Max();
        }
        return null;
    }

    /// <summary>The y of a terminal's middle below its node's top, AFTER layout: a structure's
    /// tunnel or shift register is where its port was planned, anything else where it is on the node.</summary>
    private static int TermY(Context ctx, DObject o, Term? t)
    {
        if (t is null) return Size(ctx, o).H / 2;
        if (ctx.Shapes.TryGetValue(o, out var s) && !s.Opaque && PortOf(s, t.Box.L, t.Box.T) is { } port)
            return port.RelY + (port.Below > 0 && port.Old.L > t.Box.L ? Math.Max(0, t.Box.T - port.Old.T) : 0);
        return t.Box.T - o.Box.T + t.Box.H / 2;
    }

    /// <summary>The port at a point: a tunnel or shift register containing it, or - since
    /// Shift Registers[] gives only the right register of a pair - a shift register at the same
    /// height on the other border.</summary>
    private static Port? PortOf(StructShape s, int x, int y) =>
        s.Ports.FirstOrDefault(p => p.Old.Meets(x, y))
        ?? s.Ports.FirstOrDefault(p => p.ShiftRegister && LevelWith(p, y));

    /// <summary>Whether a left terminal at <paramref name="y"/> is this register's: level with the right
    /// one, or one of the further ones under it on a stacked register.</summary>
    private static bool LevelWith(Port p, int y) => y >= p.Old.T - 2 && y <= p.Old.T + p.Below + 2;

    /// <summary>
    /// Straight wires: each node moves up or down its column so that its terminal is level with the
    /// terminal it is wired to - right to left against what it feeds, then left to right against
    /// what feeds it for a node that feeds nothing further right. A column keeps its nodes apart and
    /// above the rail, and the node on the rail does not move.
    /// </summary>
    /// <summary>Heights as near <paramref name="wish"/> as they can be in sum of distances, each at
    /// least <paramref name="gap"/>[i] below the one before: the L1 isotonic fit (pool adjacent
    /// violators, a pool at its median) of the wishes less the gaps accumulated up to each.</summary>
    internal static List<int> Pooled(List<int> wish, List<int> gap, List<int>? weight = null)
    {
        var off = new int[wish.Count];
        for (var i = 1; i < wish.Count; i++) off[i] = off[i - 1] + gap[i];
        var pools = new List<List<(int Z, int W)>>();
        foreach (var (z, i) in wish.Select((w, i) => (w - off[i], i)))
        {
            pools.Add([(z, weight?[i] ?? 1)]);
            while (pools.Count > 1 && Median(pools[^2]) > Median(pools[^1]))
            {
                pools[^2].AddRange(pools[^1]);
                pools.RemoveAt(pools.Count - 1);
            }
        }
        var result = new List<int>();
        foreach (var pool in pools) result.AddRange(Enumerable.Repeat(Median(pool), pool.Count));
        return result.Select((z, i) => z + off[i]).ToList();

        // the weighted median: the least value with at least half the weight at or below it,
        // the heavier side winning a tie
        static int Median(List<(int Z, int W)> v)
        {
            var o = v.OrderBy(x => x.Z).ThenByDescending(x => x.W).ToList();
            var total = o.Sum(x => x.W);
            var acc = 0;
            for (var i = 0; i < o.Count; i++)
            {
                acc += o[i].W;
                // exactly half: every value up to the next one is as good - the heavier of the two
                // takes it (Message Name's selector against First Name's Concatenate, 7o)
                if (2 * acc == total && i + 1 < o.Count) return o[i + 1].W > o[i].W ? o[i + 1].Z : o[i].Z;
                if (2 * acc > total) return o[i].Z;
            }
            return o[^1].Z;
        }
    }

    private static void AlignToNeighbours(Context ctx, Graph g, List<(List<DObject> Above, DObject? OnRail)> cols,
                                          Dictionary<DObject, Block> blocks, Dictionary<DObject, (int X, int Y)> pos,
                                          int? railY)
    {
        var colOf = new Dictionary<DObject, int>();
        for (var c = 0; c < cols.Count; c++)
        {
            foreach (var n in cols[c].Above) colOf[n] = c;
            if (cols[c].OnRail is { } r) colOf[r] = c;
        }

        // where a node wants to be, and the right edge of the node its wire comes from
        (int Y, int SrcX)? Desired(DObject n, bool downstream)
        {
            var wants = new List<(int Y, int X)>();
            var edges = downstream ? g.Out(n) : g.In(n);
            foreach (var e in edges)
            {
                var other = downstream ? e.To : e.From;
                if (other == n || !colOf.TryGetValue(other, out var oc) || !pos.TryGetValue(other, out var op)) continue;
                if (downstream ? oc <= colOf[n] : oc >= colOf[n]) continue;
                var myTerm = downstream ? e.FromTerm : e.ToTerm;
                var theirTerm = downstream ? e.ToTerm : e.FromTerm;
                wants.Add((op.Y + TermY(ctx, other, theirTerm) - TermY(ctx, n, myTerm), op.X + Size(ctx, other).W));
            }
            if (wants.Count == 0) return null;
            wants.Sort((p, q) => p.Y.CompareTo(q.Y));
            // of two middle wishes a source takes the NEARER sink's: the short wire runs straight
            // and the long one crosses open diagram. Level with the lower one, Cold_10's User
            // Input reference stood by Initialize Session at the bottom, and its wire up to the
            // Build Array beside it ran back left round the other references (the user's review
            // of 2026-12-02, docs/diagram-layout.md 7ad)
            // A constant only: for control terminals the lower wish keeps Handle Enter's inputs
            // level with their tunnels, and nodes over the rail their lanes
            if (downstream && n.IsConstant && wants.Count % 2 == 0)
            {
                var (a, b) = (wants[wants.Count / 2 - 1], wants[wants.Count / 2]);
                return a.X < b.X ? a : b;
            }
            return wants[wants.Count / 2];
        }

        // the nodes in this order, each as near its wanted y as the ones before it allow, and all
        // above the node on the rail, or above the rail line
        List<(DObject N, int Y)> Stack(int c, List<(DObject N, int Y, int? X)> order)
        {
            var onRail = cols[c].OnRail;
            var placed = new List<(DObject N, int Y)>();
            // the heights nearest their wishes IN SUM, not top down: filled greedily, every wish
            // the stack could not meet pushed all below it - Build ATM Message's First Name and
            // Last Name, into Concatenate's terminals 8 px apart, pushed Message Name 5 px off the
            // case selector it alone feeds (the user's review, 2026-12-01, 7m). Pool adjacent
            // violators with medians over the heights less the gaps before each. In a column of
            // terminals only: over nodes it lifted DQMH Main's Start Measurement code up into the
            // band its frame note takes
            if (order.Count > 1 && order.All(o => o.N.IsControlTerminal))
                // a terminal into or out of a STRUCTURE counts twice: a tunnel or selector can be met
                // exactly, a subVI's terminals 8 px apart cannot all be. Even-handed, Build ATM
                // Message's Message Name and First Name tied and the median took First Name's
                order = order.Zip(Pooled(order.Select(o => o.Y).ToList(),
                                     order.Select((o, i) => i == 0 ? 0 : Clearance(blocks[order[i - 1].N], blocks[o.N])).ToList(),
                                     order.Select(o => g.Out(o.N).Concat(g.In(o.N)).Any(e => e.From.IsStructure || e.To.IsStructure) ? 2 : 1).ToList()),
                              (o, y) => (o.N, y, o.X)).ToList();
            foreach (var (n, y0, _) in order)
            {
                var y = placed.Count == 0 ? y0 : Math.Max(y0, placed.Max(p => p.Y + Clearance(blocks[p.N], blocks[n])));
                placed.Add((n, y));
            }
            for (var i = placed.Count - 1; i >= 0; i--)
            {
                var (n, y) = placed[i];
                if (onRail is not null) y = Math.Min(y, pos[onRail].Y - Clearance(blocks[n], blocks[onRail]));
                else if (railY is { } ry) y = Math.Min(y, ry - RowGap - blocks[n].Box.B);
                for (var j = i + 1; j < placed.Count; j++)
                    y = Math.Min(y, placed[j].Y - Clearance(blocks[n], blocks[placed[j].N]));
                placed[i] = (n, y);
            }
            return placed;
        }

        void Settle(int c, Func<DObject, (int Y, int SrcX)?> want, bool upstream)
        {
            var above = cols[c].Above;
            if (above.Count == 0) return;
            var target = above.Select(n => (N: n, W: want(n)))
                              .Select(t => (t.N, Y: t.W?.Y ?? pos[t.N].Y, X: t.W?.SrcX)).OrderBy(t => t.Y).ToList();
            // parallel loops stacked in one column keep the order their author gave them: which
            // loop is read first is a convention, not a matter of wires - a DQMH Main has its
            // event handling loop on top (the user's review, 2026-12-03). The convention first: a
            // loop holding an Event Structure - the producer - goes above the loops without one,
            // as in DQMH. The ATM's main VI of run 12 had its consumer authored on top and kept
            // it there, the producer below (the user's review, 2026-12-19)
            void KeepLoops(List<(DObject N, int Y, int? X)> list)
            {
                if (LoopOrder != 1) return;
                var slots = Enumerable.Range(0, list.Count).Where(i => list[i].N.Class == "WhileLoop").ToList();
                if (slots.Count < 2) return;
                var loops = slots.Select(i => list[i]).OrderBy(t => ctx.Top(t.N)).ToList();
                for (var i = 0; i < slots.Count; i++) list[slots[i]] = (loops[i].N, list[slots[i]].Y, loops[i].X);
            }
            KeepLoops(target);
            var placed = Stack(c, target);
            // nodes pushed together off their wires cross each other's wires unless the wire that
            // turns first runs outermost: CleanUpWire turns a wire just after its source, so of the
            // wires climbing to a stack the one from furthest left goes on top, and of those
            // dropping to it at the bottom. In the order of their sources' heights the three
            // indicators of Evaluate TDMS File came out upside down, every wire across the others
            if (upstream && placed.Count > 1)
            {
                var at = placed.ToDictionary(p => p.N, p => p.Y);
                var order = new List<(DObject N, int Y, int? X)>();
                for (var i = 0; i < target.Count;)
                {
                    var j = i;
                    while (j + 1 < placed.Count && placed[j + 1].Y + blocks[placed[j + 1].N].Box.T
                           - (placed[j].Y + blocks[placed[j].N].Box.B) <= RowGap) j++;
                    var run = target.Skip(i).Take(j - i + 1).ToList();
                    // a LEVEL wire is level only where no node stands across it: with terminals
                    // TerminalGap apart Evaluate TDMS File's Channel Names came level with its
                    // source and went below the others, its wire through the two subVIs between
                    // (2026-12-01); one that has to go round climbs like the rising ones
                    bool Blocked((DObject N, int Y, int? X) t)
                    {
                        var wy = at[t.N] + Size(ctx, t.N).H / 2;
                        return pos.Any(kv => kv.Key != t.N && !kv.Key.IsText && kv.Value.X >= t.X && kv.Value.X < pos[t.N].X
                                             && kv.Value.Y <= wy && wy <= kv.Value.Y + Size(ctx, kv.Key).H);
                    }
                    var rising = run.Where(t => t.X is not null && (at[t.N] < t.Y - 2 || (at[t.N] <= t.Y + 2 && Blocked(t))))
                                    .OrderBy(t => t.X).ThenBy(t => t.Y).ToList();
                    var falling = run.Where(t => t.X is not null && at[t.N] > t.Y + 2).OrderByDescending(t => t.X).ThenBy(t => t.Y);
                    var level = run.Except(rising).Except(falling);
                    order.AddRange(rising.Concat(level).Concat(falling));
                    i = j + 1;
                }
                KeepLoops(order);
                placed = Stack(c, order);
            }
            foreach (var (n, y) in placed) pos[n] = (pos[n].X, y);
        }

        for (var c = cols.Count - 2; c >= 0; c--)
            Settle(c, n => Desired(n, downstream: true), upstream: false);
        for (var c = 1; c < cols.Count; c++)
            Settle(c, n => g.Out(n).Any(e => colOf.TryGetValue(e.To, out var oc) && oc > c) ? null : Desired(n, downstream: false),
                   upstream: true);
    }

    /// <summary>
    /// Parallel loops stack by CONVENTION: a loop holding an Event Structure - the producer - goes
    /// above the loops without one, as in a DQMH Main; otherwise the author's order stands. Every
    /// decision that reads which loop is higher reads <see cref="Context.Top"/> and
    /// <see cref="Context.Bottom"/> instead of the drawn box - the rail through the lowest
    /// structure included, or the producer drawn below kept the rail and stayed below. Run 12 of
    /// the ATM came out with its consumer on top (the user's review, 2026-12-19).
    /// </summary>
    private static void StackOrder(Context ctx, Graph g, List<DObject> nodes)
    {
        var byX = nodes.ToDictionary(n => n, n => n.Box.L);
        foreach (var group in ParallelLoops(g, nodes, byX))
        {
            var slots = group.Select(n => (n.Box.T, n.Box.B)).OrderBy(s => s.T).ToList();
            var ranked = group.OrderBy(n => HoldsEventStructure(n) ? 0 : 1).ThenBy(n => n.Box.T).ToList();
            for (var i = 0; i < ranked.Count; i++) ctx.StackY[ranked[i]] = slots[i];
        }
    }

    /// <summary>A structure with an Event Structure anywhere inside it: a producer loop.</summary>
    private static bool HoldsEventStructure(DObject s) =>
        s.Frames.SelectMany(f => f.Objects).Any(o => o.Class == "EventStructure" || HoldsEventStructure(o));

    /// <summary>
    /// An Event Data Node on the left border of an event frame, or a filter event's Event Filter
    /// Node (Discard?) on the right one: LabVIEW keeps both there - a Move lands them back
    /// (measured 2026-10-16: eleven data nodes asked for 117/186 and the like, and one filter node,
    /// all came back at their border). They are not laid out; the contents start right of the data
    /// node.
    /// Told by KIND, not by place: the cluster terminal LabVIEW hides on the border is zero
    /// wide. By place the test missed every composed data node - LabVIEW keeps those 30 px in
    /// from the left, not 8 - and caught an indicator whose LABEL reached the right border, so
    /// that indicator stayed where it was and a constant was laid over it (LayoutCheck,
    /// 2026-10-16).
    /// </summary>
    /// <summary>
    /// A node the error chain only BRANCHES into: it reads the error and passes nothing on - no wire
    /// out, no border - while the node feeding it carries the error on elsewhere. DQMH's Error frame
    /// writes its `error out` local that way; on the rail the local stood between Merge Errors and
    /// the border, with the rail running through it (the user's review, 2026-10-18). It goes above.
    /// </summary>
    private static bool IsErrorBranchSink(Graph g, DObject n)
    {
        // by the SOURCE's terminal too: a local variable's own terminal carries no error name, so
        // the edge into DQMH's `error out` local is not an error edge by its sink
        static bool Err(Edge e) => e.Error || (e.FromTerm is { } t && IsError(t.Name));
        // "no border" as well: a node whose wire leaves by the RIGHT border passes something on.
        // Unchecked until 2026-12-01, the For Loop of Process Samples.vi took Classify Value - its
        // error out to the shift register, its Mode to an output tunnel - for a sink, put it 22 px
        // over the rail, and the error wire climbed to it and dropped back (docs/diagram-layout.md 7h)
        return g.Out(n).Count == 0 && !g.FeedsRight.Contains(n)
               && g.In(n).Where(e => e.From != n && Err(e)).ToList() is { Count: > 0 } ins
               // carried on elsewhere: to another node, or out by the right border
               && ins.All(e => g.FeedsRight.Contains(e.From) || g.Out(e.From).Any(o => Err(o) && o.To != n));
    }

    internal static bool IsBorderNode(Diagram d, DObject o) =>
        d.Owner is { Class: "EventStructure" } && (IsEventDataNode(o) || IsFilterNode(o));

    /// <summary>A Bundle's or Bundle By Name's cluster input: the full-height strip left of the
    /// output, which a wire enters from the top.</summary>
    internal static bool IsTopEntered(DObject n, Term t) =>
        n.Class is "Bundler" or "NamedBundler" && !t.Source && t.Name is "cluster" or "input cluster"
        && t.Box.H >= n.Box.H - 2 && t.Box.W <= 12 && t.Box.L > n.Box.L;

    private static bool IsEventDataNode(DObject o) =>
        o.Class == "NamedUnbundler" && o.Terms.Any(t => !t.Source && t.Box.W == 0);

    private static bool IsFilterNode(DObject o) =>
        o.Class == "NamedBundler" && o.Terms.Any(t => t.Source && t.Box.W == 0);

    /// <summary>A frame's subdiagram label: a Text as wide as the frame, at its top.</summary>
    private static HashSet<DObject> SubdiagramLabels(Diagram frame, DObject owner) =>
        frame.Objects.Where(o => o.IsText && o.Box.W >= owner.Box.W * 0.7 && o.Box.T - owner.Box.T < 45).ToHashSet();

    private static (int W, int H) Size(Context ctx, DObject o) =>
        ctx.Shapes.TryGetValue(o, out var s) ? (s.W, s.H)
        : ctx.TextSizes.TryGetValue(o, out var ts) ? ts : (o.Box.W, o.Box.H);

    /// <summary>The sizes a comment can take, its own first: its text wrapped at other widths, as
    /// LabVIEW wraps a comment whose box is not sized to its text (measured 2026-12-02 on Status
    /// Updated's comment, 164 x 72 in four lines, set to 340 x 32 in the file: two lines). The
    /// margins are the comment's own: what its box holds beyond its lines.</summary>
    internal static IEnumerable<(int W, int H)> CommentSizes(DObject t, bool oneLine = false)
    {
        yield return (t.Box.W, t.Box.H);
        if (t.Text is not { Length: > 0 } text || t.Box.W < 40) yield break;
        // a one-line comment is wrapped only into FREE room inside the diagram (oneLine): placed
        // beside the code in three lines, DQMH's banner "Note: Do not modify or remove the DQMH
        // labels" sat where the request VIs' wires ran, and LabVIEW took four of them back
        var single = t.Box.H <= TextMetrics.LineHeight + 6;
        if (single && !oneLine) yield break;
        var own = TextMetrics.WrappedLines(text, Math.Max(1, t.Box.W - CommentPadW));
        var padH = Math.Max(6, t.Box.H - own * TextMetrics.LineHeight);
        var widest = TextMetrics.Lines(text).Max(l => TextMetrics.Width(l)) + CommentPadW;
        var seen = new HashSet<int> { own };
        for (var w = Math.Max(100, single ? t.Box.W / 4 : t.Box.W / 2); w <= Math.Min(widest, Math.Max(2 * t.Box.W, 480)); w += 16)
        {
            var lines = TextMetrics.WrappedLines(text, w - CommentPadW);
            if (!seen.Add(lines)) continue;
            // the narrowest width that still fits these lines
            yield return (w, lines * TextMetrics.LineHeight + padH);
        }
    }

    /// <summary>What an object covers at (x, y): itself and its label.</summary>
    private static Box Extent(Context ctx, DObject o, int x, int y)
    {
        var (w, h) = Size(ctx, o);
        var (oL, oT, oR, oB) = o.Overhang;
        if (ctx.Lane.TryGetValue(o, out var lane)) (oT, oB) = (oT + lane.Top, oB + lane.Bottom);
        return new Box(x - oL, y - oT, w + oL + oR, h + oT + oB);
    }

    // ------------------------------------------------------------------ blocks

    private sealed class Block
    {
        /// <summary>The block's outline relative to the node's top-left corner, comments included:
        /// what the column stacks vertically.</summary>
        public Box Box;
        /// <summary>The node and the constants hanging on it, without comments: what sets the
        /// column's width. A comment may reach into the next column; the collision pass moves it
        /// clear of whatever it would cover.</summary>
        public Box WidthBox;
        public List<(DObject O, int Dx, int Dy)> Members { get; } = [];
        /// <summary>The node and each thing hanging on it, relative to the node: what another
        /// block stacked in the same column has to clear, part by part (<see cref="Clearance"/>).</summary>
        public List<Box> Parts { get; } = [];
        /// <summary>Constants hung OVER the node: a Bundle's cluster constant.</summary>
        public HashSet<DObject> OverNode { get; } = [];
        /// <summary>A control terminal: two of them stack TerminalGap apart, not RowGap, unless both
        /// <see cref="Fans"/>.</summary>
        public bool Terminal;
        /// <summary>A control terminal whose wire goes to more than one node, none a structure.</summary>
        public bool Fans;
    }

    /// <summary>
    /// How far below the top of <paramref name="upper"/>'s node the top of <paramref name="lower"/>'s
    /// node must be when the two stack in one column, sharing a left edge: only parts that share
    /// some x keep RowGap between them. Taken as whole rectangles, a cluster constant over DQMH's
    /// Bundle By Name pushed the Status local beside it 41 px up, and the Stop Module frame's note
    /// no longer fitted under the code (2026-10-19).
    /// </summary>
    private static int Clearance(Block upper, Block lower)
    {
        var rowGap = upper.Terminal && lower.Terminal && !(upper.Fans && lower.Fans) ? TerminalGap : RowGap;
        var need = upper.Parts[0].B + rowGap - lower.Parts[0].T;      // node over node, always
        // a part BESIDE its node - a constant hanging left, a comment right - is wired into the
        // node across that row, so it counts as reaching over the node: slid beside another
        // block's node, a Caraya test's label constant sat on that node's error in row
        static IEnumerable<Box> Reach(Block b) => b.Parts.Select(p =>
            p.L >= b.Parts[0].L - 2 && p.R <= b.Parts[0].R + 2 ? p
            : Box.Union([p, new Box(b.Parts[0].L, p.T, b.Parts[0].W, p.H)]));
        foreach (var pu in Reach(upper))
            foreach (var pl in Reach(lower))
                if (pu.L < pl.R + LabelGap && pl.L < pu.R + LabelGap)
                    need = Math.Max(need, pu.B + rowGap - pl.T);
        return need;
    }

    /// <summary>The terminals of <paramref name="n"/> the wire from constant <paramref name="c"/>
    /// ends on.</summary>
    private static List<Term> FanTerms(Context ctx, DObject c, DObject n)
    {
        if (!ctx.Model.Diagrams.TryGetValue(n.DiagramId, out var d)) return [];
        // not an end that is the corner of ANOTHER constant stacked against this one
        bool Mine((int X, int Y) e) => c.Box.Contains(e.X, e.Y, 2)
            && ((c.Box.L == e.X && c.Box.T == e.Y) || !d.Objects.Any(o => o != c && o.IsConstant && o.Box.L == e.X && o.Box.T == e.Y));
        return d.Wires.Where(w => w.Ends.Any(Mine))
            .SelectMany(w => w.Ends.SelectMany(e => n.Terms.Where(t => t.Box.L == e.X && t.Box.T == e.Y)))
            .Distinct().ToList();
    }

    /// <summary>A polymorphic subVI's visible selector, relative to the node's top-left corner:
    /// the band under the icon (below its lowest terminal) that reaches left past the icon. Its
    /// Bounds start at the icon; Total Bounds start at the band, 34 px further left on Cold_10's
    /// Send Message (100 x 52 against a 32 px icon). Null for any other node.</summary>
    internal static Box? SelectorBand(DObject n)
    {
        if (n.Class != "PolymorphicSubVI" || n.Total is not { } t || n.Terms.Count == 0) return null;
        var (oL, _, _, oB) = n.Overhang;
        if (oL <= 0) return null;
        var icon = n.Terms.Max(x => x.Box.B) - n.Box.T;
        if (icon >= n.Box.H + oB) return null;
        return new Box(-oL, icon, t.R - t.L, n.Box.H + oB - icon);
    }

    private static Block MakeBlock(Context ctx, DObject n, List<(DObject C, Term? To)>? constants, List<DObject>? labels,
                                   bool onRail = false, List<Term>? wired = null, bool lane = false)
    {
        var (w, h) = Size(ctx, n);
        var block = new Block();
        // the node's own label (DQMH_REG_EVENTS above a node) takes room too
        var (oL, oT, oR, oB) = n.Overhang;
        var parts = new List<Box> { new(-oL, -oT, w + oL + oR, h + oT + oB) };
        // a label ABOVE or BELOW the node takes no column width: it stays an obstacle (Box) but
        // the next column may start beside it, where Find Account's indicators stood 118 px right
        // of "Fract/Exp String To Number" for nothing but its label
        // It may reach into the gap beside the node, never past it: at a 28 px ColumnGap
        // "Fract/Exp String To Number" reached over the gap onto the indicator beside it
        var reachL = Math.Max(0, oL - ColumnGap + LabelGap);
        var reachR = Math.Max(0, oR - ColumnGap + LabelGap);
        var widthParts = new List<Box> { oT > 0 || oB > 0 ? new Box(-reachL, -oT, w + reachL + reachR, h + oT + oB) : parts[0] };
        var wanted = new List<(DObject C, Box B, int L, int T)>();
        var overNode = new List<(DObject C, Box B, int L, int T)>();
        foreach (var (c, to) in constants ?? new List<(DObject C, Term? To)>())
        {
            // a Bundle's cluster input is entered from ABOVE: its terminal is the strip beside the
            // output, the full height of the node, and the wire comes down onto its top. Delacor
            // puts the cluster constant over the node; hung left of the strip's middle, DQMH's
            // Stop Module and Withdraw constants wired up round the node's elements (the user's
            // review of ATM_DQMH_Cold, 2026-10-19)
            if (to is not null && IsTopEntered(n, to))
            {
                var (kL, kT, kR, kB) = c.Overhang;
                var right = to.Box.L - n.Box.L + to.Box.W / 2 - LabelGap;
                overNode.Add((c, new Box(right - c.Box.W - kR - kL, -oT - StackGap - c.Box.H - kB - kT,
                                         c.Box.W + kL + kR, c.Box.H + kT + kB), kL, kT));
                continue;
            }
            var port = to is not null && ctx.Shapes.TryGetValue(n, out var ns) ? PortOf(ns, to.Box.L, to.Box.T) : null;
            var ty = port is not null ? port.RelY : to is null ? h / 2 : to.Box.T + to.Box.H / 2 - n.Box.T;
            // a constant feeding several terminals stands at the middle of them, its fan spread
            // evenly up and down: at the first one Terminate Session's empty string went over the
            // False of Card Inserted, and its fan came down as one trunk the Session wire crossed
            var fan = FanTerms(ctx, c, n);
            if (port is null && fan.Count > 1)
                ty = (fan.Min(t => t.Box.T + t.Box.H / 2) + fan.Max(t => t.Box.T + t.Box.H / 2)) / 2 - n.Box.T;
            // the constant's label comes along: a numeric with its label on the left reaches far
            var (cL, cT, cR, cB) = c.Overhang;
            // a constant that feeds SEVERAL of the node's terminals stands a column gap off: at
            // ConstantGap the empty string feeding five elements of Terminate Session's Bundle By
            // Name stood 10 px from the node, its five wires hardly visible (the user's review,
            // 2026-12-01, docs/diagram-layout.md 7m)
            // and so does one before an assertion of a column: the error wire comes down between them.
            // At ConstantGap it went round the assertions' right and came back under each (2026-12-22)
            var cGap = fan.Count > 1 || lane ? ColumnGap : ConstantGap;
            wanted.Add((c, new Box(-c.Box.W - cR - cGap - cL, ty - c.Box.H / 2 - cT,
                                   c.Box.W + cL + cR, c.Box.H + cT + cB), cL, cT));
        }
        // constants that would cover each other stack one above the other, in their terminals'
        // order and centred on them. Side by side they made a staircase as wide as all of them: an
        // ATM test's assertion with its label and its expected value took 490 px, and since a
        // column shares one left edge, every assertion in it moved right by that much
        var stacked = new List<(DObject C, Box B, int L, int T)>();
        var prevBottom = int.MinValue / 2;
        foreach (var x in wanted.OrderBy(x => x.B.T + x.B.H / 2))
        {
            var b = x.B.T < prevBottom + StackGap ? x.B.Offset(0, prevBottom + StackGap - x.B.T) : x.B;
            stacked.Add((x.C, b, x.L, x.T));
            prevBottom = b.B;
        }
        // stacked one above the other, their BODIES share a left edge: by the right edge of
        // label and body the ATM's four control references, labels above and of four widths,
        // stood ragged at both ends (the user's review, 2026-12-01, docs/diagram-layout.md 7n)
        // Constants of ONE kind before a node only: a False beside a fan constant would run a
        // long wire, and constants before a structure's border keep one right edge, on its ports
        if (stacked.Count > 1 && !n.IsStructure && stacked.Select(x => x.C.Class).Distinct().Count() == 1)
        {
            var bodyL = stacked.Min(x => x.B.L + x.L);
            stacked = stacked.Select(x => (x.C, x.B with { L = bodyL - x.L }, x.L, x.T)).ToList();
        }
        var lift = stacked.Count == 0 ? 0 : (stacked.Sum(x => x.B.T) - wanted.Sum(x => x.B.T)) / stacked.Count;
        // the stack keeps the rows of the node's OTHER inputs clear, those a wire feeds: an
        // assert's Label constant, stacked under its Expected, sat on the rows of Actual and of
        // error in, and the error fan-out from Define Test came in from above and turned 25 px
        // back into every assert of Test Find Account (2026-10-18). Lifted above them instead.
        // Not on a structure: its border is ports, which Ports places - lifted, the ATM command
        // loop's shift-register constants stood over the loop with two wires turning back
        // a Bundle's cluster input is entered from the top: as tall as the node, it blocked every
        // row and lifted Terminate Session's empty string over the whole node (7m)
        var rows = (wired ?? []).Where(t => !IsTopEntered(n, t)).Select(t => (T: t.Box.T - n.Box.T, B: t.Box.B - n.Box.T)).ToList();
        var split = new Dictionary<DObject, int>();
        if (!n.IsStructure && stacked.Count > 0 && rows.Count > 0)
        {
            bool Covers(int dl) => stacked.Any(x => rows.Any(r => x.B.T - dl < r.B + WireClear && x.B.B - dl > r.T - WireClear));
            // constants whose terminals lie on BOTH sides of the wired rows split there, each part
            // as near its terminals as the rows allow: moved under the wired middle input as one
            // stack, Build ATM Message's "Welcome to Acme Bank" stood 22 px below the top input it
            // feeds and its wire climbed past the constant's corner (the user's review, 7o)
            var top = rows.Min(r => r.T) - WireClear;
            var bottom = rows.Max(r => r.B) + WireClear;
            var mid = (top + bottom) / 2;
            var aboveRows = stacked.Where(x => wanted.First(w => w.C == x.C).B is var wb && wb.T + wb.H / 2 < mid).ToList();
            var belowRows = stacked.Except(aboveRows).ToList();
            if (Covers(lift) && aboveRows.Count > 0 && belowRows.Count > 0)
            {
                // each part as its own stack, centred on its terminals and then off the rows
                void Part(List<(DObject C, Box B, int L, int T)> part, bool above)
                {
                    var want = part.Sum(x => wanted.First(w => w.C == x.C).B.T) / part.Count;
                    var dy = part.Sum(x => x.B.T) / part.Count - want;                 // its own lift
                    var limit = above ? part.Max(x => x.B.B) - top : bottom - part.Min(x => x.B.T);
                    if (above) dy = Math.Max(dy, limit);
                    else dy = Math.Min(dy, -limit);
                    foreach (var x in part) split[x.C] = dy;
                }
                Part(aboveRows, above: true);
                Part(belowRows, above: false);
            }
            else if (Covers(lift))
            {
                // above the wired rows or below them, whichever is the shorter way: an Index
                // Array's index constants belong UNDER its wired array input - lifted over the
                // node, Find Account's three column constants dropped into an 18 px gap and
                // LabVIEW knotted their wires (the user's review, 2026-10-18)
                var up = stacked.Max(x => x.B.B) - (rows.Min(r => r.T) - WireClear);
                var down = stacked.Min(x => x.B.T) - (rows.Max(r => r.B) + WireClear);
                var options = new[] { up, down }.Where(v => !Covers(v)).OrderBy(v => Math.Abs(v - lift)).ToList();
                if (options.Count > 0) lift = options[0];
            }
        }
        var band = SelectorBand(n);
        foreach (var (c, b0, cL, cT) in stacked)
        {
            // a part moved off its terminals' rows climbs to them: a column gap gives that climb
            // room - at ConstantGap the Welcome wire ran past the constant's corner
            var cb = split.TryGetValue(c, out var sl)
                ? b0.Offset(-(ColumnGap - ConstantGap), -sl)
                : b0.Offset(0, -lift);
            // a polymorphic subVI's selector band hangs under its icon and reaches left of it:
            // hung beside the icon and lifted, Cold_10 Main's string into Send Message stood 1 px
            // above the band and 24 px over it (docs/diagram-layout.md 7ab). It hangs left of it
            if (band is { } sb && cb.Overlaps(sb, LabelGap))
                cb = cb.Offset(sb.L - ConstantGap - cb.R, 0);
            parts.Add(cb);
            widthParts.Add(cb);
            block.Members.Add((c, cb.L + cL, cb.T + cT));
        }
        foreach (var (c, cb, cL, cT) in overNode)
        {
            parts.Add(cb);
            widthParts.Add(cb);
            block.Members.Add((c, cb.L + cL, cb.T + cT));
            block.OverNode.Add(c);
        }
        block.WidthBox = Box.Union(widthParts);
        foreach (var t in labels ?? new List<DObject>())
        {
            var (dx, dy) = LabelOffset(t, n, w, h);
            // in a frame nothing hangs below the rail: there it would make every frame of the
            // structure taller by its height, since all frames share one size and one rail
            if (onRail && dy >= h) dy = -t.Box.H - LabelGap;
            // a comment never reaches LEFT of its block: kept as far left of its node as it sat,
            // Delacor's "#CodeNeeded - Initialize your state data here." hung 180 px out and held
            // every node of the Initialize frame that far right of empty diagram (the user's review
            // of ATM_DQMH_Cold, 2026-10-18). Pulled in, it goes above its node, or below a subVI.
            // Only a comment BESIDE its node: one above or below may still reach left - Delacor's
            // long note under Synchronize Caller Events' case, pulled right, made it 1144 px wide
            // against 791, over diagram it held nothing back on
            if (dx < block.WidthBox.L && dy > -t.Box.H && dy < h)
            {
                dx = block.WidthBox.L;
                dy = n.Class is "SubVI" or "DynamicDispatchSubVI" or "PolymorphicSubVI" && !onRail
                    ? h + LabelGap : -t.Box.H - LabelGap;
            }
            var lb = new Box(dx, dy, t.Box.W, t.Box.H);
            parts.Add(lb);
            block.Members.Add((t, dx, dy));
        }
        block.Box = Box.Union(parts);
        block.Parts.AddRange(parts);
        return block;
    }

    /// <summary>Where a comment goes relative to its node: kept beside the edge it sat beside, as
    /// far off as it was but no further than AnchorReach; a comment that overlapped its node goes
    /// above it, or below a subVI, whose own label is above (CLAUDE.md, comment placement).</summary>
    private static (int Dx, int Dy) LabelOffset(DObject t, DObject n, int w, int h)
    {
        var b = n.Box;
        var tb = t.Box;
        int dx, dy;
        var cx = tb.L + tb.W / 2;
        var cy = tb.T + tb.H / 2;
        if (!tb.Overlaps(b))
        {
            dx = cx < b.L + b.W / 2 ? tb.L - b.L : w - (b.R - tb.L);
            dy = cy < b.T + b.H / 2 ? tb.T - b.T : h - (b.B - tb.T);
            if (tb.B <= b.T) dy = -Math.Min(b.T - tb.T, tb.H + AnchorReach);
            if (tb.T >= b.B) dy = h + Math.Min(tb.T - b.B, AnchorReach);
            dx = Math.Clamp(dx, -tb.W - AnchorReach, w + AnchorReach);
            if (tb.Overlaps(new Box(b.L - 2, b.T - 2, w + 4, h + 4))) dy = -tb.H - LabelGap;
            return (dx, dy);
        }
        var below = n.Class is "SubVI" or "DynamicDispatchSubVI" or "PolymorphicSubVI";
        return (0, below ? h + LabelGap : -tb.H - LabelGap);
    }

    private static DObject? NearestAnchor(DObject t, List<DObject> nodes)
    {
        DObject? best = null;
        var bestD = double.MaxValue;
        foreach (var n in nodes)
        {
            var d = Distance(t.Box, n.Box);
            // a big structure the comment merely sits inside of is not what it describes
            if (n.IsStructure && t.Box.L >= n.Box.L && t.Box.R <= n.Box.R && t.Box.T >= n.Box.T && t.Box.B <= n.Box.B)
                continue;
            if (d < bestD) { bestD = d; best = n; }
        }
        return bestD <= AnchorDistance ? best : null;
    }

    private static double Distance(Box a, Box b)
    {
        var dx = Math.Max(0, Math.Max(a.L - b.R, b.L - a.R));
        var dy = Math.Max(0, Math.Max(a.T - b.B, b.T - a.B));
        return Math.Sqrt(dx * dx + dy * dy);
    }

    // ------------------------------------------------------------------ layers and rails

    /// <summary>
    /// In bands, what collects the bands' errors (Merge Errors, error out) goes after the last band
    /// column. By longest path the first Merge Errors of Test Heater.vi took the column of the
    /// round-trip assertions, and LabVIEW routed the short bands' error wires back round it
    /// (2026-10-17). Everything off the bands from the first collector on moves by the same
    /// amount, so the rail keeps its order; nothing moves if a band node comes after a collector.
    /// </summary>
    private static void CollectAfterBands(Graph g, List<DObject> nodes, Dictionary<DObject, int> layer, HashSet<DObject> inBand)
    {
        var collectors = nodes.Where(n => !inBand.Contains(n) && g.In(n).Any(e => e.From != n && inBand.Contains(e.From))).ToList();
        if (collectors.Count == 0) return;
        var start = collectors.Min(n => layer[n]);
        if (inBand.Any(n => layer[n] >= start && g.In(n).Any(e => collectors.Contains(e.From)))) return;
        var shift = inBand.Max(n => layer[n]) + 1 - start;
        if (shift <= 0) return;
        foreach (var n in nodes.Where(n => !inBand.Contains(n) && layer[n] >= start && !n.IsConstant)) layer[n] += shift;
    }

    /// <summary>Scratch: free sinks and sources leave the tallest column for a lower one in reach.</summary>
    private static void Balance(Graph g, List<DObject> nodes, Dictionary<DObject, int> layer, Func<DObject, int> height, int flat = 0)
    {
        if (nodes.Count < (flat > 0 ? 2 : 4)) return;
        var BalanceReach = flat == 0 ? DiagramLayout.BalanceReach : flat == 1 ? 3 : 8;
        var BalanceNew = flat == 0 ? DiagramLayout.BalanceNew : flat == 1 ? 2 : 6;
        var maxL = layer.Values.Max();
        int ColH(int l) => nodes.Where(n => layer[n] == l && !n.IsConstant).Sum(n => height(n) + RowGap);
        (int Lo, int Hi)? Range(DObject n)
        {
            if (n.IsConstant || (flat == 0 && n.IsControlTerminal) || g.OnErrorChain(n) || g.FeedsRight.Contains(n)) return null;
            var preds = g.In(n).Select(e => e.From).Where(p => p != n && layer.ContainsKey(p) && !p.IsConstant).ToList();
            var succs = g.Out(n).Select(e => e.To).Where(k => k != n && layer.ContainsKey(k) && !k.IsConstant).ToList();
            if (succs.Count == 0 && preds.Count > 0)
                return (layer[n], Math.Min(maxL + BalanceNew, layer[n] + BalanceReach));
            if (preds.Count == 0 && succs.Count > 0)
                return (Math.Max(0, layer[n] - BalanceReach), Math.Min(layer[n] + BalanceReach, succs.Min(k => layer[k]) - 1));
            if (preds.Count == 0 && succs.Count == 0)
                return (Math.Max(0, layer[n] - BalanceReach), Math.Min(maxL + BalanceNew, layer[n] + BalanceReach));
            return null;
        }
        for (var guard = 0; guard < 200; guard++)
        {
            var cols = Enumerable.Range(0, maxL + BalanceNew + 1).ToDictionary(l => l, ColH);
            var tall = cols.OrderByDescending(kv => kv.Value).First();
            var moved = false;
            foreach (var n in nodes.Where(n => layer[n] == tall.Key).OrderByDescending(height))
            {
                if (Range(n) is not { } r) continue;
                var h = height(n) + RowGap;
                var best = Enumerable.Range(r.Lo, r.Hi - r.Lo + 1).Where(l => l != tall.Key)
                    .OrderBy(l => cols[l]).ThenBy(l => Math.Abs(l - tall.Key)).Select(l => (int?)l).FirstOrDefault();
                if (best is not { } b || cols[b] + h >= tall.Value) continue;
                layer[n] = b;
                maxL = Math.Max(maxL, b);
                moved = true;
                break;
            }
            if (!moved) break;
        }
        // constants follow what they feed
        foreach (var c in nodes.Where(n => n.IsConstant))
        {
            var consumers = g.Out(c).Select(e => e.To).Where(k => k != c && layer.ContainsKey(k)).ToList();
            if (consumers.Count > 0) layer[c] = Math.Max(0, consumers.Min(k => layer[k]) - 1);
        }
        var used = layer.Values.Distinct().OrderBy(v => v).Select((v, i) => (v, i)).ToDictionary(p => p.v, p => p.i);
        foreach (var n in layer.Keys.ToList()) layer[n] = used[layer[n]];
    }

    /// <summary>
    /// A small part of the top level wired to nothing else - an unwired disable structure, a
    /// structure and the property node it feeds - moves as a whole to the columns where it adds
    /// the least width and still fits under the tallest column. Longest path put such parts in
    /// the first columns, where their width held back the whole init chain.
    /// </summary>
    private static void ShiftSideParts(Graph g, List<DObject> nodes, Dictionary<DObject, int> layer,
                                       HashSet<DObject> chain, Func<DObject, Box> box)
    {
        var set = nodes.ToHashSet();
        var part = new Dictionary<DObject, int>();
        var parts = new List<List<DObject>>();
        foreach (var n in nodes)
        {
            if (part.ContainsKey(n)) continue;
            var members = new List<DObject>();
            var stack = new Stack<DObject>([n]);
            part[n] = parts.Count;
            while (stack.Count > 0)
            {
                var k = stack.Pop();
                members.Add(k);
                foreach (var o in g.Out(k).Select(e => e.To).Concat(g.In(k).Select(e => e.From)))
                    if (set.Contains(o) && part.TryAdd(o, parts.Count)) stack.Push(o);
            }
            parts.Add(members);
        }
        if (parts.Count < 2) return;
        var main = parts.OrderByDescending(p => p.Count).First();
        var side = parts.Where(p => p != main && p.Count <= 4 && !p.Any(n => n.IsControlTerminal || chain.Contains(n)))
                        .OrderByDescending(p => p.Max(n => box(n).W)).ToList();
        if (side.Count == 0) return;
        var placed = nodes.Except(side.SelectMany(p => p)).ToList();
        var maxL = placed.Max(n => layer[n]);
        var tall = placed.GroupBy(n => layer[n]).Max(c => c.Sum(n => box(n).H + RowGap));
        foreach (var p in side)
        {
            var from = p.Min(n => layer[n]);
            var rel = p.ToDictionary(n => n, n => layer[n] - from);
            var span = rel.Values.Max();
            var best = (Cost: int.MaxValue, Shift: from);
            for (var s = 0; s + span <= maxL; s++)
            {
                var cost = 0;
                var fits = true;
                foreach (var grp in p.GroupBy(n => s + rel[n]))
                {
                    var col = placed.Where(n => layer[n] == grp.Key && !n.IsControlTerminal).ToList();
                    var w = grp.Max(n => box(n).W);
                    var h = grp.Sum(n => box(n).H + RowGap) + col.Sum(n => box(n).H + RowGap);
                    if (h > tall || placed.Any(n => layer[n] == grp.Key && n.IsControlTerminal)) { fits = false; break; }
                    // a node beside a structure gets a column of its own in front of it
                    var mixed = col.Any(n => n.IsStructure) && grp.Any(n => !n.IsStructure);
                    cost += mixed || col.Count == 0 ? w + ColumnGap : Math.Max(0, w - col.Max(n => box(n).W));
                }
                if (!fits) continue;
                if (cost < best.Cost || (cost == best.Cost && Math.Abs(s - from) < Math.Abs(best.Shift - from)))
                    best = (cost, s);
            }
            Trace?.Invoke($"SIDE {string.Join(",", p.Select(n => n.Key))} from {from} -> {best.Shift} cost {best.Cost}");
            if (best.Cost == int.MaxValue) continue;
            foreach (var n in p) layer[n] = best.Shift + rel[n];
            placed.AddRange(p);
        }
    }

    /// <summary>THE ASSERTIONS OF A TEST STAND ONE UNDER ANOTHER (the user's review of 2026-12-22): by
    /// longest path the five of an ATM test stood in four columns, each as early as what it checks,
    /// and their error wires ran round one another. A subVI with an expected and an actual input
    /// that gives on nothing but its error; none where one waits for another - a chain has a
    /// direction to be read in.</summary>
    private static HashSet<DObject> Assertions(Graph g, List<DObject> nodes)
    {
        static bool Input(DObject n, string name) =>
            n.Terms.Any(t => !t.Source && t.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase));
        var found = nodes.Where(n => n.Class == "SubVI" && Input(n, "Expected") && Input(n, "Actual")
                                     && g.Out(n).All(e => e.Error || e.To == n)).ToHashSet();
        if (found.Count < 2) return [];
        foreach (var start in found)
        {
            var seen = new HashSet<DObject>();
            var open = new Stack<DObject>(g.Out(start).Select(e => e.To).Where(k => k != start));
            while (open.Count > 0)
            {
                var n = open.Pop();
                if (!seen.Add(n)) continue;
                if (n != start && found.Contains(n)) return [];
                foreach (var e in g.Out(n)) open.Push(e.To);
            }
        }
        return found;
    }

    /// <summary>What puts an assertion's LABEL together - a Concatenate Strings, its text constant
    /// with it - stands just before that assertion, over the rows of its expected and actual value:
    /// as far left as its inputs allowed, five of them stood 400 px off and their wires ran past
    /// everything between.</summary>
    private static void LabelsBesideAssertions(Context ctx, Graph g, Dictionary<DObject, (int X, int Y)> pos)
    {
        if (AssertColumn != 1) return;
        var column = Assertions(g, pos.Keys.Where(o => !o.IsText).ToList());
        if (column.Count == 0) return;
        var labels = column.OrderBy(o => pos[o].Y).SelectMany(to => g.In(to)
                .Where(e => e.ToTerm?.Name.StartsWith("Label", StringComparison.OrdinalIgnoreCase) == true)
                .Select(e => (To: to, N: e.From, Out: e.FromTerm)))
            .Where(l => pos.ContainsKey(l.N) && !l.N.IsConstant && !l.N.IsStructure && !l.N.IsControlTerminal && !g.OnErrorChain(l.N)
                        && g.Out(l.N).All(e => e.To == l.To || e.To == l.N))
            .DistinctBy(l => l.N)
            .Select(l => (l.To, l.N, l.Out, Texts: g.In(l.N).Where(e => e.From.IsConstant && pos.ContainsKey(e.From) && g.Out(e.From).All(k => k.To == l.N))
                .DistinctBy(e => e.From).ToList())).ToList();
        if (labels.Count == 0) return;
        // the wires of the column turn between the two
        var room = ColumnGap + 8 * (Math.Min(6, column.Count) - 1);
        var moving = labels.SelectMany(l => l.Texts.Select(e => e.From).Append(l.N)).ToHashSet();
        var taken = pos.Where(kv => !moving.Contains(kv.Key) && !kv.Key.IsText).Select(kv => Extent(ctx, kv.Key, kv.Value.X, kv.Value.Y)).ToList();
        var next = new Dictionary<DObject, (int X, int Y)>();
        bool Free(DObject o, int x, int y) => !taken.Any(b => b.Overlaps(Extent(ctx, o, x, y), StackGap));
        void Take(DObject o, int x, int y)
        {
            next[o] = (x, y);
            taken.Add(Extent(ctx, o, x, y));
        }
        var held = new List<(DObject N, List<DObject> Texts)>();
        foreach (var l in labels)
        {
            var x = pos[l.To].X - room - Size(ctx, l.N).W;
            var y0 = pos[l.To].Y - 12 - TermY(ctx, l.N, l.Out);
            var done = false;
            // else, for one that stands far off, further up or down the same column: over the node that takes
            // the place, not at the far left of the frame ("- message" of Test Session Login.vi, 2026-12-22).
            // One near its assertion stays: moved too, it only led more wires across terminals (28 -> 51)
            var far = pos[l.To].X - Extent(ctx, l.N, pos[l.N].X, pos[l.N].Y).R > LabelFar || Math.Abs(pos[l.N].Y - y0) > LabelReach
                      || l.Texts.Any(e => pos[l.N].X - Extent(ctx, e.From, pos[e.From].X, pos[e.From].Y).R > LabelFar);
            foreach (var y in new[] { 0, -4, 4, -8, 8, -12, 12, -16, 16, 20, 24 }
                         .Concat(far ? Enumerable.Range(5, (LabelReach - 16) / 4).SelectMany(k => k * 4 > 24 ? new[] { -4 * k, 4 * k } : [-4 * k]) : [])
                         .Select(v => y0 + v))
            {
                if (!Free(l.N, x, y)) continue;
                // each text level with the input it feeds, or a little off it
                var texts = new List<(DObject O, int X, int Y)>();
                foreach (var e in l.Texts)
                {
                    var tx = x - ConstantGap - Size(ctx, e.From).W;
                    var at = y + TermY(ctx, l.N, e.ToTerm) - TermY(ctx, e.From, e.FromTerm);
                    if (new[] { 0, 4, -4, 8, -8, 12, -12, 16, -16, 20, -20, 24, -24, 28, -28, 32, -32, 40, -40 }.Select(v => (int?)(at + v)).FirstOrDefault(v => Free(e.From, tx, v!.Value)
                            && !texts.Any(t => Extent(ctx, t.O, t.X, t.Y).Overlaps(Extent(ctx, e.From, tx, v.Value), StackGap))) is not { } ty) break;
                    texts.Add((e.From, tx, ty));
                }
                if (texts.Count < l.Texts.Count) continue;
                Take(l.N, x, y);
                foreach (var t in texts) Take(t.O, t.X, t.Y);
                done = true;
                break;
            }
            Trace?.Invoke($"LABELBESIDE {l.N.Key} -> {l.To.Key} {(done ? next[l.N] : "no room")}");
            if (!done) held.Add((l.N, l.Texts.Select(e => e.From).ToList()));
        }
        // one with no room stays where it was; where another went there, all stay
        foreach (var (n, texts) in held)
            foreach (var o in texts.Append(n))
            {
                if (taken.Any(b => b.Overlaps(Extent(ctx, o, pos[o].X, pos[o].Y)))) return;
                Take(o, pos[o].X, pos[o].Y);
            }
        foreach (var (o, p) in next) pos[o] = p;
    }

    private static Dictionary<DObject, int> Layers(Graph g, List<DObject> nodes, bool isTop, bool stackStructures = false)
    {
        var layer = new Dictionary<DObject, int>();
        var floor = new Dictionary<DObject, int>();
        var onStack = new HashSet<DObject>();
        int Of(DObject n)
        {
            if (layer.TryGetValue(n, out var l)) return l;
            if (!onStack.Add(n)) return 0;           // a cycle - feedback node, shift register
            var preds = g.In(n).Select(e => e.From).Where(p => p != n && nodes.Contains(p) && !p.IsConstant).Distinct();
            l = Math.Max(floor.GetValueOrDefault(n), preds.Select(p => Of(p) + 1).DefaultIfEmpty(0).Max());
            onStack.Remove(n);
            return layer[n] = l;
        }
        // on the top level the controls have the first column to themselves. As a floor, so what
        // follows moves along: raised after the fact, the ATM's Current VI's Path came to share a
        // column with the Strip Path it feeds, and its wire dropped and climbed between them
        if (isTop && nodes.Any(n => n.IsControlTerminal && n.OwnSource))
            foreach (var n in nodes.Where(n => !n.IsControlTerminal)) floor[n] = 1;
        foreach (var n in nodes) Of(n);
        // parallel loops share a column, the later of theirs, and stack: a producer and a consumer
        // with no wire path between them either way. By longest path alone the ATM's consumer came
        // three columns after its producer - behind the panel set-up only it waits for - and the
        // two loops ran side by side across 2295 px
        foreach (var group in ParallelLoops(g, nodes, layer, isTop && stackStructures))
        {
            var at = group.Max(s => layer[s]);
            foreach (var s in group) floor[s] = at;
        }
        // and so do the assertions of a test
        var serves = new HashSet<DObject>();
        var assertions = AssertColumn == 1 ? Assertions(g, nodes) : [];
        if (assertions.Count > 0)
        {
            var at = assertions.Max(n => layer[n]);
            foreach (var n in assertions) floor[n] = at;
        }
        if (floor.Count > 0)
        {
            layer.Clear();
            foreach (var n in nodes) Of(n);
        }
        // a structure off the error chain goes as late as what it feeds allows: as early as its
        // inputs allowed, Write Samples to TDMS's For Loop took the column before TDMS Open, which
        // it does not feed, and the path wire into TDMS Open went round the loop
        var stacked = ParallelLoops(g, nodes, layer, isTop && stackStructures).SelectMany(gr => gr).ToHashSet();
        foreach (var s in nodes.Where(n => n.IsStructure && !g.OnErrorChain(n) && !stacked.Contains(n)))
        {
            var consumers = g.Out(s).Select(e => e.To).Where(k => k != s && layer.ContainsKey(k) && !k.IsConstant).ToList();
            if (consumers.Count > 0 && consumers.Min(k => layer[k]) - 1 > layer[s]) layer[s] = consumers.Min(k => layer[k]) - 1;
        }
        // a source off the error chain - a static VI reference, a call with no input - goes as late
        // as what it feeds allows
        if (TopSources == 1 && isTop)
            foreach (var s in nodes.Where(n => !n.IsConstant && !n.IsControlTerminal && !g.OnErrorChain(n)
                                               && !g.In(n).Any(e => e.From != n)))
            {
                var consumers = g.Out(s).Select(e => e.To).Where(k => k != s && layer.ContainsKey(k) && !k.IsConstant).ToList();
                if (consumers.Count > 0 && consumers.Min(k => layer[k]) - 1 > layer[s]) layer[s] = consumers.Min(k => layer[k]) - 1;
            }
        // what serves an assertion alone - the Concatenate Strings of its label, the Unbundle of its
        // code - stands just before it
        if (assertions.Count > 0)
            foreach (var n in nodes.Where(n => !n.IsConstant && !n.IsControlTerminal && !n.IsStructure && !assertions.Contains(n)
                                               && !g.OnErrorChain(n)).OrderByDescending(n => layer[n]).ToList())
            {
                var consumers = g.Out(n).Select(e => e.To).Where(k => k != n && layer.ContainsKey(k)).Distinct().ToList();
                if (consumers.Count > 0 && consumers.All(k => assertions.Contains(k) || serves.Contains(k)))
                {
                    layer[n] = consumers.Min(k => layer[k]) - 1;
                    serves.Add(n);
                }
            }
        // an unattached constant goes one column before its earliest consumer
        foreach (var c in nodes.Where(n => n.IsConstant))
        {
            var consumers = g.Out(c).Select(e => e.To).Where(layer.ContainsKey).ToList();
            if (consumers.Count > 0) layer[c] = Math.Max(0, consumers.Min(k => layer[k]) - 1);
        }
        // what feeds only the right border - a constant into the stop terminal or a filter node, a
        // value leaving by an output tunnel - goes to the last column, beside where its wire leaves
        var sinks = nodes.Where(n => g.FeedsRight.Contains(n) && !g.OnErrorChain(n)
                                     && !g.Out(n).Any(e => e.To != n && nodes.Contains(e.To))).ToList();
        if (sinks.Count > 0 && sinks.Count < nodes.Count)
        {
            var last = nodes.Except(sinks).Max(n => layer[n]);
            foreach (var n in sinks) layer[n] = Math.Max(layer[n], last);
        }
        if (isTop)
        {
            var max = layer.Values.DefaultIfEmpty(0).Max();
            foreach (var n in nodes.Where(n => n.IsControlTerminal))
                layer[n] = n.OwnSource ? 0 : max + 1;
            if (nodes.Any(n => n.IsControlTerminal && n.OwnSource))
                foreach (var n in nodes.Where(n => !n.IsControlTerminal)) layer[n] = Math.Max(layer[n], 1);
        }
        // a constant never shares the column of what it feeds: there it was stacked beside it and its
        // wire ran back. On the top level the controls' floor lifted Test Heater.vi's `written 1`
        // into its Write's column (2026-10-17); in DQMH's Initialize frame a constant feeding the
        // Status indicator and the Status bundle stood in the indicator's column, the indicator's
        // only input being that constant (2026-10-20). What it feeds moves one column on
        var lifted = nodes.Where(c => c.IsConstant && g.Out(c).Any(e => e.To != c && layer.ContainsKey(e.To)
                                                                        && layer[e.To] <= layer[c])).ToList();
        if (lifted.Count > 0 && isTop)
        {
            var from = lifted.Min(c => layer[c]);
            foreach (var n in nodes.Where(n => !n.IsControlTerminal && !n.IsConstant && layer[n] >= from)) layer[n]++;
            foreach (var n in nodes.Where(n => n.IsControlTerminal && !n.OwnSource)) layer[n]++;
        }
        else if (lifted.Count > 0)
        {
            // in a frame only what the constant feeds moves, and after it what must stay right of
            // that: moving every node from that column on gave DQMH's Initialize frame, where most
            // nodes start in the first column, a column more and Main.vi 200 px of width
            var queue = new Queue<DObject>();
            foreach (var c in lifted)
                foreach (var e in g.Out(c).Where(e => e.To != c && layer.ContainsKey(e.To) && !e.To.IsConstant && layer[e.To] <= layer[c]))
                {
                    layer[e.To] = layer[c] + 1;
                    queue.Enqueue(e.To);
                }
            var guard = 0;
            while (queue.Count > 0 && guard++ < 10_000)
            {
                var n = queue.Dequeue();
                foreach (var e in g.Out(n).Where(e => e.To != n && layer.ContainsKey(e.To) && !e.To.IsConstant && layer[e.To] <= layer[n]))
                {
                    layer[e.To] = layer[n] + 1;
                    queue.Enqueue(e.To);
                }
            }
        }
        // compact: no empty columns
        var used = layer.Values.Distinct().OrderBy(v => v).Select((v, i) => (v, i)).ToDictionary(p => p.v, p => p.i);
        foreach (var n in layer.Keys.ToList()) layer[n] = used[layer[n]];
        return layer;
    }

    /// <summary>While Loops - or every structure, <paramref name="everyStructure"/> - that run side by side: no wire path from one to the other, either way.
    /// Each group holds loops parallel to every other loop in it, in column order.</summary>
    private static List<List<DObject>> ParallelLoops(Graph g, List<DObject> nodes, Dictionary<DObject, int> layer,
                                                     bool everyStructure = false)
    {
        var loops = nodes.Where(n => n.Class == "WhileLoop" || (everyStructure && n.IsStructure)).OrderBy(n => layer[n]).ToList();
        if (loops.Count < 2) return [];
        var reach = loops.ToDictionary(l => l, l =>
        {
            var seen = new HashSet<DObject>();
            var stack = new Stack<DObject>([l]);
            while (stack.Count > 0)
                foreach (var e in g.Out(stack.Pop()))
                    if (e.To != l && nodes.Contains(e.To) && seen.Add(e.To)) stack.Push(e.To);
            return seen;
        });
        var groups = new List<List<DObject>>();
        foreach (var l in loops)
        {
            var home = groups.FirstOrDefault(gr => gr.All(o => !reach[o].Contains(l) && !reach[l].Contains(o)));
            if (home is null) groups.Add([l]);
            else home.Add(l);
        }
        return groups.Where(gr => gr.Count > 1).ToList();
    }

    internal static bool IsError(string name) =>
        name.Contains("error", StringComparison.OrdinalIgnoreCase);

    /// <summary>How far below the node's top its error terminal's middle is, when it has one on
    /// the error chain.</summary>
    private static int? RailOffset(Context ctx, DObject n, Graph g)
    {
        if (!g.OnErrorChain(n)) return null;
        if (ctx.Shapes.TryGetValue(n, out var s)) return s.Rail;
        if (n.IsControlTerminal) return IsError(n.OwnName) ? n.Box.H / 2 : null;
        // a Merge Errors whose error leaves by the right border is on the rail by its OUTPUT,
        // which sits at the node's middle: by its first input Wait on Event Sync's True frame had
        // its right port, and the wire outside to error out, 8 px off the rail (7q)
        if ((MergeByOutput == 1 || g.FeedsRight.Contains(n)) && n.Terms.Count(t => !t.Source && IsError(t.Name)) > 1
            && n.Terms.FirstOrDefault(t => t.Source && IsError(t.Name)) is { } output)
            return output.Box.T + output.Box.H / 2 - n.Box.T;
        var t = n.Terms.Where(t => IsError(t.Name)).OrderBy(t => t.Source).FirstOrDefault();
        return t is null ? BorderRail(ctx, n) : t.Box.T + t.Box.H / 2 - n.Box.T;
    }

    /// <summary>The rail of an object the dump lists no terminals or tunnels for - a flat sequence:
    /// where the error wire ends on its left or right edge. Without it the sequence stood OVER
    /// the rail and `error in` and `error out` alone on it, their wires bent up to the tunnels
    /// (the user's review of 2026-12-04, DQMH's Obtain Request Events.vi).</summary>
    private static int? BorderRail(Context ctx, DObject s)
    {
        if (s.Terms.Count > 0 || !ctx.Model.Diagrams.TryGetValue(s.DiagramId, out var od)) return null;
        foreach (var w in od.Wires)
        {
            var on = w.Ends.Where(e => e.Y >= s.Box.T && e.Y <= s.Box.B
                                       && (Math.Abs(e.X - s.Box.L) <= 4 || (e.X >= s.Box.R - 12 && e.X <= s.Box.R + 1))).ToList();
            if (on.Count == 0) continue;
            var error = w.Ends.Except(on).Any(e => od.Objects.Any(o => o != s && !o.IsStructure
                && (o.Terms.Any(t => t.Box.L == e.X && t.Box.T == e.Y && IsError(t.Name))
                    || (o.IsControlTerminal && o.Box.L == e.X && o.Box.T == e.Y && IsError(o.OwnName)))));
            if (error) return on[0].Y + 4 - s.Box.T;
        }
        return null;
    }

    // ------------------------------------------------------------------ absolute placement

    private static void Place(Context ctx, Diagram d, Arrangement a, int ox, int oy, int dy = 0)
    {
        foreach (var (o, p) in a.Pos)
        {
            var x = ox + p.X;
            var y = oy + p.Y + (a.Pinned.Contains(o) ? 0 : dy);
            var (w, h) = Size(ctx, o);
            var box = new Box(x, y, w, h);
            ctx.Final[o] = box;
            ctx.Plan.Predicted[o.Key] = box;
            ctx.Plan.Moves.Add(new LayoutMove(d.Id, d.ApplyPath, o.Index, x, y, d.Depth, o.Class));
            if (ctx.Shapes.TryGetValue(o, out var shape) && !shape.Opaque)
            {
                var dW = o.FrameSize is { } fs ? o.Box.W - fs.W : 0;
                var dH = o.FrameSize is { } fs2 ? o.Box.H - fs2.H : 0;
                ctx.Plan.Sizes.Add(new LayoutSize(d.Id, d.ApplyPath, o.Index, shape.W - dW, shape.H - dH, d.Depth, box));
                foreach (var (f, (fa, fdy)) in shape.Frames)
                    Place(ctx, f, fa, x + shape.Left + shape.FrameDx.GetValueOrDefault(f), y + shape.Top, fdy);
                PlaceLoopTerminals(ctx, o, box);
                foreach (var (index, old, relX) in shape.TopPorts)
                    ctx.Plan.Tunnels.Add(new LayoutTunnel(d.ApplyPath, o.Index, index, box.L + relX, box.T + old.T - o.Box.T, false));
                foreach (var port in shape.Ports)
                    ctx.Plan.Tunnels.Add(new LayoutTunnel(d.ApplyPath, o.Index, port.Index,
                        port.Left ? box.L : box.R - port.Old.W, box.T + a.PortY.GetValueOrDefault(port, port.RelY) - port.Old.H / 2,
                        port.ShiftRegister, port.Selector, port.Dynamic));
            }
        }
    }

    /// <summary>The heights of terminals, constants, nodes and tunnels looked at once more for the
    /// wires (<see cref="LayoutPolish"/>, 8z).</summary>
    public static int Polish = 1;

    public static int StopRow = 1;
    /// <summary>px between the right edge of what feeds the stop terminal's node and that node (LayoutPolish).</summary>
    public static int StopFeederLane = 14;

    /// <summary>The small node that feeds a While Loop's stop terminal and nothing else - the Or
    /// of two stop conditions. It stands in the terminals' row at the bottom, beside the stop
    /// terminal, as a developer puts it; in a column of the code it made the loop a row taller
    /// (a DQMH helper loop of 32 px of code stood 168 px high). <paramref name="any"/>: also in a loop of two
    /// objects, where it stays in the code - an Event Structure and its Or.</summary>
    internal static (DObject Node, Term Out)? StopFeeder(Diagram d, bool any = false)
    {
        if (StopRow != 1 || d.Owner is not { Class: "WhileLoop" }) return null;
        var stop = d.Objects.FirstOrDefault(o => o.IsLoopTerminal && !o.OwnSource);
        if (stop is null) return null;
        bool At((int X, int Y) e, Box b) => e.X == b.L && e.Y == b.T;
        var wire = d.Wires.FirstOrDefault(w => w.Ends.Count == 2 && w.Ends.Any(e => At(e, stop.Box)));
        if (wire is null) return null;
        var other = wire.Ends.First(e => !At(e, stop.Box));
        foreach (var o in d.Objects.Where(o => !o.IsStructure && !o.IsConstant && !o.IsText && !o.IsLoopTerminal && !o.IsControlTerminal && o.Box.H <= 24))
        {
            var t = o.Terms.FirstOrDefault(x => x.Source && At(other, x.Box));
            if (t is null) continue;
            // nothing else leaves it, and no constant hangs on it
            if (d.Wires.Count(w => w.Ends.Any(e => o.Terms.Any(x => x.Source && At(e, x.Box)))) != 1) return null;
            var ins = d.Wires.Where(w => w.Ends.Any(e => o.Terms.Any(x => !x.Source && At(e, x.Box)))).ToList();
            if (ins.Any(w => w.Ends.Any(e => d.Objects.Any(c => c.IsConstant && c.Box.Contains(e.X, e.Y, 2))))) return null;
            if (!any && d.Objects.Count(x => !x.IsText && !x.IsDecoration && !x.IsLoopTerminal) < 3) return null;
            return (o, t);
        }
        return null;
    }

    /// <summary>The lowest a STACKED register may reach on a loop <paramref name="height"/> high: clear of the
    /// iteration terminal, which PlaceLoopTerminals puts 11 px in at the bottom left while the register is
    /// 16 px wide. Null where the structure has no stacked register or no such terminal.</summary>
    internal static int? StackFloor(DObject s, int height) =>
        s.StackBelow.Any(b => b > 0) && s.Frames.SelectMany(f => f.Objects).FirstOrDefault(o => o.IsLoopTerminal && o.OwnSource) is { } i
            ? height - 12 - i.Box.H - StackGap : null;

    private static void PlaceLoopTerminals(Context ctx, DObject loop, Box box)
    {
        // a loop's stop terminal goes bottom right, inside, and its iteration terminal bottom left,
        // 11 px in as LabVIEW puts it in a new loop. Left where it was, the i of a loop the layout
        // made shorter sat under its bottom border, hidden, its wire running down into the border -
        // in a While Loop and in a For Loop alike (LayoutCheck, 2026-10-16; this said LabVIEW kept
        // a For Loop's i in place itself, and the cold rebuild showed one 29 px under the border).
        // A For Loop's N is no Terminal object: it stays on the border
        if (loop.Class is not ("WhileLoop" or "ForLoop")) return;
        foreach (var f in loop.Frames)
            foreach (var t in f.Objects.Where(o => o.IsLoopTerminal))
            {
                var x = t.OwnSource ? box.L + 11 : box.R - 18 - t.Box.W;
                var y = box.B - 12 - t.Box.H;
                ctx.Plan.Moves.Add(new LayoutMove(f.Id, f.ApplyPath, t.Index, x, y, f.Depth, t.Class, Late: true));
                ctx.Plan.Predicted[t.Key] = new Box(x, y, t.Box.W, t.Box.H);
                if (!t.OwnSource && StopFeeder(f) is { } sf)
                {
                    var n = sf.Node;
                    var nx = x - ColumnGap - n.Box.W;
                    var ny = y + t.Box.H / 2 - (sf.Out.Box.T + sf.Out.Box.H / 2 - n.Box.T);
                    ctx.Plan.Moves.Add(new LayoutMove(f.Id, f.ApplyPath, n.Index, nx, ny, f.Depth, n.Class, Late: true));
                    ctx.Plan.Predicted[n.Key] = new Box(nx, ny, n.Box.W, n.Box.H);
                }
            }
    }

    // ------------------------------------------------------------------ the wiring graph

    internal sealed record Edge(DObject From, DObject To, Term? FromTerm, Term? ToTerm, bool Error);

    internal sealed class Graph
    {
        private readonly Dictionary<DObject, List<Edge>> _out = [];
        private readonly Dictionary<DObject, List<Edge>> _in = [];
        public List<Edge> Out(DObject n) => _out.GetValueOrDefault(n) ?? [];
        public List<Edge> In(DObject n) => _in.GetValueOrDefault(n) ?? [];
        public bool OnErrorChain(DObject n) => Out(n).Any(e => e.Error) || In(n).Any(e => e.Error);
        /// <summary>Nodes with a wire out through the RIGHT border - an output tunnel, a shift
        /// register, the loop's stop terminal, a filter node.</summary>
        public HashSet<DObject> FeedsRight { get; } = [];
        /// <summary>Nodes wired to a node LabVIEW keeps on the right border - the Discard? of a
        /// filter event, at the frame's top right.</summary>
        public HashSet<DObject> FeedsFilterNode { get; } = [];
        /// <summary>Per node, the wires from the frame's LEFT border into it, and from it to the
        /// RIGHT border: they cross every gap between the border and the node.</summary>
        public Dictionary<DObject, int> LeftFed { get; } = [];
        public Dictionary<DObject, int> RightFed { get; } = [];
        /// <summary>Per wire from the frame's LEFT border, the nodes it feeds: a fan-out takes ONE
        /// lane across a gap, however many nodes beyond it hang on its branches.</summary>
        public List<HashSet<DObject>> LeftWires { get; } = [];
        /// <summary>Each end of a wire from the frame's LEFT border on a node, with the terminal
        /// it meets and the wire's index.</summary>
        public List<(DObject Node, (Term? Term, int Wire) Term)> LeftEdges { get; } = [];
        /// <summary>The wires out of a node on the left border (an event data node), by the node each feeds.</summary>
        public List<(DObject Node, int Wire)> SideEdges { get; } = [];

        /// <summary>
        /// The error chain the rail carries: the one that enters or leaves by the border, else the
        /// one with most nodes. A second chain - three property nodes chained among themselves -
        /// is not put on the same line, where the main chain's wire would run through it; its own
        /// wires align it above.
        /// </summary>
        public HashSet<DObject> MainErrorChain(List<DObject> nodes)
        {
            var groups = new List<List<DObject>>();
            var seen = new HashSet<DObject>();
            foreach (var n in nodes.Where(OnErrorChain))
            {
                if (!seen.Add(n)) continue;
                var group = new List<DObject>();
                var stack = new Stack<DObject>([n]);
                while (stack.Count > 0)
                {
                    var x = stack.Pop();
                    group.Add(x);
                    foreach (var e in Out(x).Concat(In(x)).Where(e => e.Error))
                        foreach (var y in new[] { e.From, e.To })
                            if (nodes.Contains(y) && seen.Add(y)) stack.Push(y);
                }
                groups.Add(group);
            }
            if (groups.Count <= 1) return groups.SelectMany(g => g).ToHashSet();
            bool Border(DObject n) => In(n).Any(e => e.From == n && e.To == n);
            // on a tie the chain that ran lowest keeps the rail: two loops side by side in DQMH's
            // Main, the message loop under the event loop
            var candidates = groups.Any(g => g.Any(Border)) ? groups.Where(g => g.Any(Border)) : groups;
            var pick = candidates.OrderByDescending(g => g.Count).ThenByDescending(g => g.Max(n => n.Box.B)).First();
            return pick.ToHashSet();
        }
        public int ErrorDegree(DObject n) => Out(n).Count(e => e.Error) + In(n).Count(e => e.Error);
        public static Graph Build(Diagram d, List<DObject> nodes)
        {
            var g = new Graph();
            var byPoint = new Dictionary<(int, int), (DObject O, Term? T, bool Source)>();
            foreach (var o in d.Objects)
            {
                foreach (var t in o.Terms) byPoint.TryAdd((t.Box.L, t.Box.T), (o, t, t.Source));
                if (o.IsControlTerminal || o.IsLoopTerminal)
                    byPoint.TryAdd((o.Box.L, o.Box.T), (o, new Term(o.OwnName, o.OwnSource, o.Box), o.OwnSource));
            }
            foreach (var w in d.Wires)
            {
                var ends = new List<(DObject? O, Term? T, bool Source, bool Border)>();
                foreach (var (x, y) in w.Ends)
                {
                    if (byPoint.TryGetValue((x, y), out var hit)) { ends.Add((hit.O, hit.T, hit.Source, false)); continue; }
                    // a constant's wire ends at its top-left corner. Of two constants stacked without a
                    // gap that corner lies on the upper one's bottom edge as well: the one whose
                    // corner it is owns the wire (a T under a 60000 lost its wire to the number,
                    // stood as a node of its own and its wire crossed the neighbours')
                    var inside = d.Objects.Where(o => !o.IsText && !o.IsDecoration && !o.IsStructure && o.Box.Contains(x, y, 2))
                        .OrderBy(o => o.Box.L == x && o.Box.T == y ? 0 : o.Box.Contains(x, y) ? 1 : 2).FirstOrDefault();
                    // an object the dump lists no terminals for - a flat sequence - is wired where
                    // the wire ends on it: that point is its terminal, an output on its right half.
                    // By its middle instead, the terminals it is wired to stood off their tunnels
                    if (inside is not null && inside.Terms.Count == 0 && !inside.IsConstant && !inside.IsControlTerminal
                        && !inside.IsLoopTerminal && inside.Box.H > 64)
                    {
                        var output = x > inside.Box.L + inside.Box.W / 2;
                        ends.Add((inside, new Term("", output, new Box(x, y, 8, 8)), output, false));
                        continue;
                    }
                    if (inside is not null) { ends.Add((inside, null, inside.IsConstant, false)); continue; }
                    var owner = d.Owner;
                    var leftBorder = owner is not null && x < owner.Box.L + owner.Box.W / 2;
                    ends.Add((null, null, leftBorder, true));
                }
                if (ends.Count < 2) continue;
                var src = ends.FindIndex(e => e.Source && !e.Border);
                if (src < 0) src = ends.FindIndex(e => e.Source);
                if (src < 0) src = 0;
                var s = ends[src];
                bool RightSink((DObject? O, Term? T, bool Source, bool Border) e) =>
                    e.Border ? !e.Source
                    : e.O is { } o && !e.Source && !nodes.Contains(o) && !o.IsText && !o.IsDecoration
                      && (o.IsLoopTerminal || d.Owner is { } ow && o.Box.L > ow.Box.L + ow.Box.W / 2);
                // out of a node that stands ON the border - an event structure's data node
                if (!s.Border && s.Source && s.O is { } onBorder && IsBorderNode(d, onBorder))
                    foreach (var en in ends.Where((e, i) => i != src && !e.Border && e.O is not null && nodes.Contains(e.O)))
                        g.SideEdges.Add((en.O!, w.Index));
                if (s.Border && s.Source)
                {
                    var fed = ends.Where((e, i) => i != src && !e.Border && e.O is not null && nodes.Contains(e.O))
                                  .Select(e => e.O!).ToHashSet();
                    foreach (var k in fed) g.LeftFed[k] = g.LeftFed.GetValueOrDefault(k) + 1;
                    foreach (var en in ends.Where((e, i) => i != src && !e.Border && e.O is not null && nodes.Contains(e.O)))
                        g.LeftEdges.Add((en.O!, (en.T, w.Index)));
                    if (fed.Count > 0) g.LeftWires.Add(fed);
                }
                if (s.O is not null && nodes.Contains(s.O) && ends.Where((_, i) => i != src).Any(e => e.Border && !e.Source))
                    g.RightFed[s.O] = g.RightFed.GetValueOrDefault(s.O) + 1;
                if (s.O is not null && nodes.Contains(s.O) && ends.Where((_, i) => i != src).Any(RightSink))
                {
                    g.FeedsRight.Add(s.O);
                    if (ends.Where((_, i) => i != src).Any(e => RightSink(e) && !e.Border && e.O is { IsLoopTerminal: false }))
                        g.FeedsFilterNode.Add(s.O);
                }
                foreach (var (k, i) in ends.Select((e, i) => (e, i)))
                {
                    if (i == src || k.O is null || s.O is null || k.O == s.O) continue;
                    if (!nodes.Contains(s.O) || !nodes.Contains(k.O)) continue;
                    var error = IsError(s.T?.Name ?? "") || IsError(k.T?.Name ?? "");
                    var e = new Edge(s.O, k.O, s.T, k.T, error);
                    (g._out.TryGetValue(s.O, out var lo) ? lo : g._out[s.O] = []).Add(e);
                    (g._in.TryGetValue(k.O, out var li) ? li : g._in[k.O] = []).Add(e);
                }
                // a wire from the border onto a node's error terminal puts that node on the chain too
                if (s.Border || ends.Any(e => e.Border))
                    foreach (var k in ends.Where(e => e.O is not null && IsError(e.T?.Name ?? "")))
                    {
                        var self = new Edge(k.O!, k.O!, k.T, k.T, true);
                        (g._in.TryGetValue(k.O!, out var li) ? li : g._in[k.O!] = []).Add(self);
                    }
            }
            return g;
        }
    }

    /// <summary>The chain nodes the error wire from a frame's left port reaches: fed by it, and
    /// on from those along error wires. Null when it reaches none.</summary>
    private static HashSet<DObject>? FrameRail(Graph g, HashSet<DObject> chain)
    {
        var seen = chain.Where(n => g.In(n).Any(e => e.Error && e.From == n && e.To == n)).ToHashSet();
        if (seen.Count == 0) return null;
        var stack = new Stack<DObject>(seen);
        while (stack.Count > 0)
            foreach (var e in g.Out(stack.Pop()).Where(e => e.Error && e.From != e.To))
                if (chain.Contains(e.To) && seen.Add(e.To)) stack.Push(e.To);
        return seen;
    }

    /// <summary>
    /// The error path through the LOWEST structure on the chain - what leads into it and what
    /// follows it - when two structures or more are on the chain and it holds more than that one
    /// path; null otherwise.
    /// </summary>
    private static HashSet<DObject>? RailPath(Context ctx, Graph g, HashSet<DObject> chain)
    {
        if (chain.Count(n => n.IsStructure) < 2) return null;
        var lowest = chain.Where(n => n.IsStructure).OrderByDescending(ctx.Bottom).First();
        var path = Reach(lowest, forward: false);
        path.UnionWith(Reach(lowest, forward: true));
        path.Add(lowest);
        return path.Count < chain.Count ? path : null;

        HashSet<DObject> Reach(DObject n, bool forward)
        {
            var seen = new HashSet<DObject>();
            var stack = new Stack<DObject>([n]);
            while (stack.Count > 0)
            {
                var x = stack.Pop();
                foreach (var e in (forward ? g.Out(x) : g.In(x)).Where(e => e.Error && e.From != e.To))
                {
                    var y = forward ? e.To : e.From;
                    if (chain.Contains(y) && seen.Add(y)) stack.Push(y);
                }
            }
            return seen;
        }
    }

    // ------------------------------------------------------------------ bands

    /// <summary>
    /// The band of each node when the diagram is SEVERAL INDEPENDENT CHAINS that share nothing but
    /// the error wire - the cases of a generated Caraya test, each a constant, a Write, a Read and
    /// an assertion. Columns alone put every case's constant in one column, every accessor in the
    /// next and every assertion at the end, in whatever order the generator left them, so each
    /// case's wires crossed every other's (the AFDemo3 test, 2026-10-17). A band is one connected
    /// component of the DATA wires; bands are ranked by where they meet the error rail, left to
    /// right, so the first case sits on top. Null when there are not two chains of two nodes - a
    /// diagram that is one chain keeps the order it had.
    /// </summary>
    private static Dictionary<DObject, int>? Bands(Graph g, List<DObject> nodes, HashSet<DObject> chain, HashSet<DObject> apart)
    {
        var set = nodes.Where(n => !apart.Contains(n)).ToHashSet();
        var groups = new List<List<DObject>>();
        var seen = new HashSet<DObject>();
        foreach (var n in nodes)
        {
            if (!seen.Add(n)) continue;
            if (apart.Contains(n)) { groups.Add([n]); continue; }
            var group = new List<DObject>();
            var stack = new Stack<DObject>([n]);
            while (stack.Count > 0)
            {
                var x = stack.Pop();
                group.Add(x);
                foreach (var e in g.Out(x).Concat(g.In(x)).Where(e => !e.Error || ReadsErrorAsData(e)))
                    foreach (var y in new[] { e.From, e.To })
                        if (set.Contains(y) && seen.Add(y)) stack.Push(y);
            }
            groups.Add(group);
        }
        // chains that join later are told by their nodes: a constant and the one VI it feeds is a feeder, no chain
        if (groups.Count(gr => gr.Count(n => apart.Count == 0 || !n.IsConstant) >= 2) < 2) return null;
        var ranked = groups
            .OrderBy(gr => gr.Where(chain.Contains).Select(n => n.Box.L).DefaultIfEmpty(int.MaxValue).Min())
            .ThenBy(gr => gr.Min(n => n.Box.T))
            .ToList();
        var band = new Dictionary<DObject, int>();
        for (var i = 0; i < ranked.Count; i++)
            foreach (var n in ranked[i]) band[n] = i;
        return Interleaved(g, set, band, ranked) || InSeries(g, set, band, ranked) ? null : band;
    }

    public static int JoinedBands = 1;

    /// <summary>
    /// Every Build Array that collects two chains or more, and all it feeds: what comes AFTER chains that
    /// are independent up to there. `Build Demo Station.vi` (2026-12-25) makes four devices, each its own
    /// chain of class constant, Initialize, cast and settings, and adds them in one loop: one data
    /// component, so columns only, and 14 crossings (docs/diagram-layout.md 8zb).
    /// </summary>
    private static HashSet<DObject> AfterJoins(Graph g, List<DObject> nodes)
    {
        var after = new HashSet<DObject>();
        var open = new Stack<DObject>(nodes.Where(n => n.Class == "BuildArray"
            && g.In(n).Where(e => e.From != n && !e.From.IsConstant && !e.From.IsControlTerminal).Select(e => e.From).Distinct().Count() >= 2));
        while (open.Count > 0)
        {
            var n = open.Pop();
            if (!after.Add(n)) continue;
            foreach (var e in g.Out(n)) if (nodes.Contains(e.To)) open.Push(e.To);
        }
        return after;
    }

    /// <summary>
    /// True when the error wire runs STRAIGHT from one band of two nodes or more into another:
    /// the bands are then steps of one sequence, not cases beside each other. DQMH's Start
    /// Module (Cold_10, 2026-12-02) runs error in, Module Main VI Info and the case structure
    /// in one data component, and from the case on into Broadcast Events in another; banded,
    /// only error in and error out stayed on the rail, at the bottom, and the error wire
    /// climbed 330 px to the first node and dropped again at the end (the user's review,
    /// docs/diagram-layout.md 7ae). A generated test's cases meet the error wire from the rail
    /// - Define Test's fan-out - never one case from another.
    /// </summary>
    private static bool InSeries(Graph g, HashSet<DObject> nodes, Dictionary<DObject, int> band,
                                 List<List<DObject>> ranked)
    {
        int Of(DObject n) => band.TryGetValue(n, out var b) && ranked[b].Count >= 2 ? b : -1;
        return nodes.SelectMany(g.Out).Any(e => e.Error && e.From != e.To && nodes.Contains(e.To)
                                                && Of(e.From) >= 0 && Of(e.To) >= 0 && Of(e.From) != Of(e.To));
    }

    /// <summary>
    /// True when the error wire LEAVES a band and COMES BACK to it - the chains are then not
    /// independent cases but steps of one sequence, and bands make the error wire climb to each
    /// band and drop back to the rail at every step. `Read CSV (baseline).vi` (2026-10-27) times
    /// its whole run: Relative Seconds, then the file chain, then Relative Seconds again, on one
    /// error wire. Its timers and their subtraction are one data component and the file chain
    /// another, so it was banded, the timers in a band along the top and the rail left holding
    /// only `error in`, Clear Errors and `error out`. The crossing count that chose it counts no
    /// error wire, so the zigzag cost nothing there. A generated test's cases each take ONE
    /// stretch of the error wire and pass this: Define Test's fan-out into every Assert enters
    /// each band from the rail, never from another band. Only bands of two nodes or more count;
    /// a node alone - Merge Errors, Define Test, a panel terminal - is the rail.
    /// </summary>
    private static bool Interleaved(Graph g, HashSet<DObject> nodes, Dictionary<DObject, int> band,
                                    List<List<DObject>> ranked)
    {
        int Of(DObject n) => band.TryGetValue(n, out var b) && ranked[b].Count >= 2 ? b : -1;
        foreach (var start in nodes.Where(n => Of(n) >= 0))
        {
            var home = Of(start);
            // forward along the error wire; once it has passed through another band, reaching home
            // again means home is not one stretch of it
            var seen = new HashSet<(DObject, bool)>();
            var stack = new Stack<(DObject N, bool Away)>([(start, false)]);
            while (stack.Count > 0)
            {
                var (x, away) = stack.Pop();
                foreach (var e in g.Out(x).Where(e => e.Error && e.From != e.To && nodes.Contains(e.To)))
                {
                    var b = Of(e.To);
                    if (away && b == home) return true;
                    var next = (e.To, away || (b >= 0 && b != home));
                    if (seen.Add(next)) stack.Push(next);
                }
            }
        }
        return false;
    }

    /// <summary>
    /// An error cluster wired into a NAMED input that is not an error input - `Unbundle By Name`'s
    /// `input cluster`, to assert the code - is data the case reads, not the chain passing on.
    /// Counted as error, it split such a case in two: IfaceUE_TDMS3's method test (2026-10-18) put
    /// the class constant and `Open` at the bottom and the unbundle and its Assert at the top.
    /// </summary>
    private static bool ReadsErrorAsData(Edge e) =>
        e.ToTerm is { Name.Length: > 0 } t && !IsError(t.Name) && e.From != e.To;

    /// <summary>
    /// The heights of a diagram made of bands: each band one row across the columns - its nodes'
    /// tops on one line, so a chain of equal-sized calls runs straight - with nodes of one band
    /// in one column stacked in it; the bands stacked from the rail up, the first on top. The
    /// nodes on the rail stay where they are; x is left to the columns and the compaction.
    /// </summary>
    private static void BandRows(List<(List<DObject> Above, DObject? OnRail)> cols, Dictionary<DObject, Block> blocks,
                                 Dictionary<DObject, int> band, Dictionary<DObject, (int X, int Y)> pos, int? railY,
                                 HashSet<DObject> under)
    {
        var rows = new SortedDictionary<int, List<(int Col, DObject N)>>();
        for (var c = 0; c < cols.Count; c++)
            foreach (var n in cols[c].Above)
            {
                var b = band.GetValueOrDefault(n);
                if (!rows.TryGetValue(b, out var list)) rows[b] = list = [];
                list.Add((c, n));
            }
        if (rows.Count == 0) return;

        // each band laid out on its own, its top at 0: per column a stack, the columns' first
        // nodes on one line
        var laid = new List<(List<(DObject N, int Y)> Nodes, int Top, int Bottom)>();
        foreach (var (_, members) in rows)
        {
            // a constant feeding several nodes of its band goes UNDER the chain: level with it, its
            // wire to the far node ran at the chain's height and ClearCorridors stepped the nodes
            // between down out of its way, a staircase per band (Test Heater.vi, 2026-10-17)
            var stacks = members.Where(m => !under.Contains(m.N)).GroupBy(m => m.Col)
                .Select(g => g.Select(m => m.N).OrderBy(n => pos[n].Y).ToList()).ToList();
            if (stacks.Count == 0) stacks = members.GroupBy(m => m.Col).Select(g => g.Select(m => m.N).ToList()).ToList();
            var line = stacks.Max(s => -blocks[s[0]].Box.T);    // room for what hangs above the first
            var nodes = new List<(DObject N, int Y)>();
            foreach (var s in stacks)
            {
                var y = line;
                foreach (var n in s)
                {
                    nodes.Add((n, y));
                    y += blocks[n].Box.B + RowGap - (s.IndexOf(n) + 1 < s.Count ? blocks[s[s.IndexOf(n) + 1]].Box.T : 0);
                }
            }
            var low = nodes.Max(p => p.Y + blocks[p.N].Box.B) + RowGap;
            foreach (var g in members.Where(m => under.Contains(m.N) && !nodes.Any(p => p.N == m.N)).GroupBy(m => m.Col))
            {
                var y = low;
                foreach (var n in g.Select(m => m.N).OrderBy(n => pos[n].Y))
                {
                    nodes.Add((n, y - blocks[n].Box.T));
                    y += blocks[n].Box.H + RowGap;
                }
            }
            laid.Add((nodes, nodes.Min(p => p.Y + blocks[p.N].Box.T), nodes.Max(p => p.Y + blocks[p.N].Box.B)));
        }

        // stacked: from the rail up when there is one, the last band lowest; else from 0 down
        var railTop = cols.Select(c => c.OnRail).OfType<DObject>()
            .Select(n => pos[n].Y + blocks[n].Box.T).DefaultIfEmpty(int.MaxValue).Min();
        if (railY is { } ry) railTop = Math.Min(railTop, ry);
        if (railTop != int.MaxValue)
        {
            var limit = railTop - RowGap;
            for (var i = laid.Count - 1; i >= 0; i--)
            {
                var (nodes, top, bottom) = laid[i];
                var dy = limit - bottom;
                foreach (var (n, y) in nodes) pos[n] = (pos[n].X, y + dy);
                limit = top + dy - RowGap;
            }
        }
        else
        {
            var y0 = 0;
            foreach (var (nodes, top, bottom) in laid)
            {
                var dy = y0 - top;
                foreach (var (n, y) in nodes) pos[n] = (pos[n].X, y + dy);
                y0 = bottom + dy + RowGap;
            }
        }
    }

    /// <summary>
    /// What collects the bands' errors - a Caraya test's tree of Merge Errors - sits at the height
    /// of what it collects, column by column: each node centred on its inputs, the next level on
    /// those. Stacked from the rail up instead, the first-level merges of Test Find Account sat at
    /// y 618-828 under asserts spread from 52 to 809; twelve error wires ran up to 570 px down a
    /// 100 px gap, and LabVIEW took ten of them past the merges and 25 px back (2026-10-18).
    /// The node on the rail stays there, and a column is moved only when everything above its rail
    /// is such a collector.
    /// </summary>
    private static void TreeRows(Context ctx, Graph g, List<(List<DObject> Above, DObject? OnRail)> cols,
                                 Dictionary<DObject, Block> blocks, Dictionary<DObject, (int X, int Y)> pos, int? railY)
    {
        // a pure error collector: two inputs or more, every one an error wire
        bool Collector(DObject n)
        {
            var ins = g.In(n).Where(e => e.From != n).ToList();
            return ins.Count >= 2 && ins.All(e => e.Error) && g.Out(n).All(e => e.Error);
        }
        for (var c = 0; c < cols.Count; c++)
        {
            if (cols[c].Above.Count == 0 || !cols[c].Above.All(Collector)) continue;
            var movers = cols[c].Above;
            var wanted = new List<(DObject N, int Top)>();
            foreach (var n in movers)
            {
                var ins = g.In(n).Where(e => e.From != n && pos.ContainsKey(e.From) && !e.From.IsConstant).ToList();
                if (ins.Count == 0) { wanted.Clear(); break; }
                var mid = (int)ins.Average(e => pos[e.From].Y + TermY(ctx, e.From, e.FromTerm));
                var meet = (int)ins.Average(e => TermY(ctx, n, e.ToTerm));
                wanted.Add((n, mid - meet));
            }
            if (wanted.Count == 0) continue;
            // in order, without overlap, and clear above the rail's node of this column
            var placed = new List<(DObject N, int Top)>();
            var prevBottom = int.MinValue / 2;
            foreach (var (n, top0) in wanted.OrderBy(w => w.Top))
            {
                var b = blocks[n].Box;
                var top = Math.Max(top0, prevBottom + RowGap - b.T);
                placed.Add((n, top));
                prevBottom = top + b.B;
            }
            var limit = cols[c].OnRail is { } onRail ? pos[onRail].Y + blocks[onRail].Box.T - RowGap
                      : railY is { } ry ? ry - RowGap : int.MaxValue;
            var excess = Math.Max(0, prevBottom - limit);
            foreach (var (n, top) in placed) pos[n] = (pos[n].X, top - excess);
        }
    }

    // ------------------------------------------------------------------ measuring a plan

    /// <summary>
    /// How many DATA wires of the top-level diagram cross one another in the plan, each wire taken
    /// as the straight line between its two terminals - LabVIEW's router bends them, so this is a
    /// measure for comparing two plans of one diagram, not a count of what will be drawn. Error
    /// wires run on the rail and are left out, as are wires sharing a source (a fan-out meets at
    /// its source by design).
    /// </summary>
    internal static int DataCrossings(DiagramModel model, LayoutPlan plan, bool plannedPorts = false) =>
        DataCrossingsAndWires(model, plan, plannedPorts).Crossings;

    /// <summary>At least this many crossings per top-level data wire, and at least
    /// <see cref="DenseMinCrossings"/>, and our plan is too dense to keep without asking NI.</summary>
    public const double DenseCrossingsPerWire = 1.0;
    public const int DenseMinCrossings = 20;

    /// <summary>
    /// WHERE OUR ENGINE IS NOT THE RIGHT ONE: a plan that crosses at least one data wire per data
    /// wire on the top level, and 20 or more. Measured 2026-11-04 over the 25 layout fixtures:
    /// MP3 Synthesize.vi planned 522 crossings on 127 wires (4.1 a wire) - five constants fanned out
    /// across a flat diagram - and ATM's Update Panel 48 on 25 (1.9); every other fixture 0.8 or
    /// less, most 0. Such a diagram is then ALSO cleaned up by LabVIEW and the two measured with
    /// the same count (<see cref="DiagramLayoutTools.LayoutCoreAsync"/>): the threshold only
    /// decides when NI is asked, never that NI wins.
    /// </summary>
    internal static bool TooDense(DiagramModel model, LayoutPlan plan, out int crossings, out int wires)
    {
        (crossings, wires) = DataCrossingsAndWires(model, plan);
        return crossings >= DenseMinCrossings && crossings >= DenseCrossingsPerWire * Math.Max(1, wires);
    }

    /// <summary>The top level's data wires, one per source and sink, as <see cref="DataCrossings"/> counts them.</summary>
    internal static int DataWires(DiagramModel model) => DataCrossingsAndWires(model, new LayoutPlan()).Wires;

    private static (int Crossings, int Wires) DataCrossingsAndWires(DiagramModel model, LayoutPlan plan, bool plannedPorts = false)
    {
        var d = model.Top;
        var nodes = d.Objects.Where(o => !o.IsText && !o.IsDecoration && !o.IsLoopTerminal).ToList();
        var g = Graph.Build(d, nodes);
        var ports = new Dictionary<(int, int, int), int>();
        foreach (var t in plan.Tunnels.Where(t => plannedPorts && t.ApplyPath == d.ApplyPath))
            if (d.Objects.FirstOrDefault(o => o.Index == t.Index) is { } s && LayoutPolish.OldPort(s, t) is { } old)
                foreach (var term in s.Terms.Where(x => old.Meets(x.Box.L, x.Box.T)))
                    ports[(s.Index, term.Box.L, term.Box.T)] = t.Y;
        (double X, double Y) At(DObject o, Term? t, bool source)
        {
            var b = plan.Predicted.TryGetValue(o.Key, out var p) ? p : o.Box;
            double dx = b.L - o.Box.L, dy = b.T - o.Box.T;
            // plannedPorts: a tunnel where the plan puts it, which the polish (8z) changes; without it a
            // tunnel goes along with its structure, as this count was measured
            if (o.IsStructure && t is { } port && ports.TryGetValue((o.Index, port.Box.L, port.Box.T), out var planned))
                return (b.L + port.Box.L - o.Box.L + port.Box.W / 2.0, planned + port.Box.H / 2.0);
            return t is { } tt
                ? (tt.Box.L + tt.Box.W / 2.0 + dx, tt.Box.T + tt.Box.H / 2.0 + dy)
                : (source ? b.R : b.L, b.T + b.H / 2.0);
        }
        var wires = nodes.SelectMany(n => g.Out(n)).Where(e => !e.Error && e.From != e.To)
            .Select(e => (At(e.From, e.FromTerm, true), At(e.To, e.ToTerm, false), (object)e.From, (object)e.To)).ToList();
        return (OrthogonalCrossings(wires), wires.Count);
    }

    /// <summary>WIRES WITH A STEP, in every diagram: the two terminals they join are not at one
    /// height (the user's review of 2026-12-08: "unnecessary steps", the ATM's main VI and its
    /// subVIs). A terminal entered from the top and a wire into a structure's border are left out -
    /// LabVIEW bends the first by design, and the engine places tunnels to their wires.</summary>
    internal static List<string> WireSteps(DiagramModel model, LayoutPlan plan)
    {
        var result = new List<string>();
        foreach (var d in model.Diagrams.Values)
        {
            var nodes = d.Objects.Where(o => !o.IsText && !o.IsDecoration && !o.IsLoopTerminal).ToList();
            var g = Graph.Build(d, nodes);
            double Y(DObject o, Term t) =>
                t.Box.T + t.Box.H / 2.0 + ((plan.Predicted.TryGetValue(o.Key, out var p) ? p : o.Box).T - o.Box.T);
            foreach (var e in nodes.SelectMany(n => g.Out(n)))
            {
                if (e.From == e.To || e.FromTerm is not { } ft || e.ToTerm is not { } tt) continue;
                if (e.From.IsStructure || e.To.IsStructure || IsTopEntered(e.To, tt)) continue;
                var dy = Y(e.To, tt) - Y(e.From, ft);
                if (Math.Abs(dy) >= 1)
                    result.Add($"{e.From.Key} {e.From.Class}.{ft.Name} -> {e.To.Key} {e.To.Class}.{tt.Name} dy {dy}");
            }
        }
        return result;
    }

    /// <summary>Wires of the top diagram, data or error, whose sink lies left of their source's
    /// right edge - LabVIEW routes those backwards round a node.</summary>
    internal static List<string> BackwardWires(DiagramModel model, LayoutPlan plan, Diagram? diagram = null)
    {
        var d = diagram ?? model.Top;
        var nodes = d.Objects.Where(o => !o.IsText && !o.IsDecoration && !o.IsLoopTerminal).ToList();
        var g = Graph.Build(d, nodes);
        Box At(DObject o) => plan.Predicted.TryGetValue(o.Key, out var p) ? p : o.Box;
        return nodes.SelectMany(n => g.Out(n)).Where(e => e.From != e.To && At(e.To).L < At(e.From).R)
            .Select(e => $"{e.From.Class} {e.From.Key} @{At(e.From).L}-{At(e.From).R} -> {e.To.Class} {e.To.Key} @{At(e.To).L}{(e.Error ? " (error)" : "")}")
            .ToList();
    }

    /// <summary>
    /// Crossings of wires routed as LabVIEW's CleanUpWire routes a simple one: out of the source
    /// horizontally, a vertical just after it, then horizontally into the sink. Wires that share an
    /// end are not counted - they meet there by design.
    /// </summary>
    private static int OrthogonalCrossings(List<((double X, double Y) A, (double X, double Y) B, object From, object To)> wires)
    {
        const double Turn = 10;
        var routes = wires.Select(w =>
        {
            var xt = w.A.X + Turn;
            var horizontal = new List<(double X1, double X2, double Y)>
            {
                (Math.Min(w.A.X, xt), Math.Max(w.A.X, xt), w.A.Y),
                (Math.Min(xt, w.B.X), Math.Max(xt, w.B.X), w.B.Y),
            };
            var vertical = (X: xt, Y1: Math.Min(w.A.Y, w.B.Y), Y2: Math.Max(w.A.Y, w.B.Y));
            return (w.From, w.To, H: horizontal, V: vertical);
        }).ToList();
        static bool Hits((double X1, double X2, double Y) h, (double X, double Y1, double Y2) v) =>
            h.X1 < v.X && v.X < h.X2 && v.Y1 < h.Y && h.Y < v.Y2;
        var count = 0;
        for (var i = 0; i < routes.Count; i++)
            for (var j = i + 1; j < routes.Count; j++)
            {
                var (r, q) = (routes[i], routes[j]);
                if (Equals(r.From, q.From) || Equals(r.To, q.To) || Equals(r.From, q.To) || Equals(r.To, q.From)) continue;
                count += r.H.Count(h => Hits(h, q.V)) + q.H.Count(h => Hits(h, r.V));
            }
        return count;
    }
}
