namespace LabVIEWMcp.Layout;

/// <summary>
/// The last look at a finished plan, for its WIRES: heights are changed - of the tunnels on
/// a structure's border, and of the terminals and constants that are wired to nothing else - where that makes the wires
/// straighter, shorter or cross less. The user's review of the Car Wash main VI (2026-12-22): wires
/// running back, crossings nobody needs, bends that could go. Until then a tunnel followed ONE rule
/// (level with its inside wire) and a terminal another (level with its tunnel, where there is
/// room), and nothing weighed the two sides of a border against each other.
///
/// It is a search, not a rule: every change is taken only when the cost of the diagrams it touches
/// FALLS, so it ends, and it never leaves a plan worse than it found it. Nothing changes its column,
/// no structure changes its size or place, and nothing comes nearer to anything than the plan's own
/// gaps. docs/diagram-layout.md 8z.
/// </summary>
internal static class LayoutPolish
{
    public const int Bend = 24;          // px a bend is worth - as the router counts (lvbd_maze.BEND)
    public const int Cross = 20;         // px a crossing is worth - as lvbd_refine.CROSS
    public const int Blocked = 48;       // an object in the wire's way: two more bends, at least
    public const int ErrorWeight = 4;    // a step in an error wire counts as four: the rail stays a line
    public const int UnderError = 100;    // a port under the error port of its border
    public const int PinOrder = 120;     // two feeders of one node, in one column, against the order of its inputs
    private const int Overlap = 10000;   // no room gained elsewhere pays for two things on one another
    public const int MaxWires = 250;     // a diagram with more is left as planned
    private const int Gain = 6;          // less is a shuffle
    private const int Sweeps = 6;
    private const string Reference = "ControlReferenceConstant";
    private const int Hair = 1;          // px: pins of two nodes on one rail differ by as much, and no height mends that
    private const int PortsTight = 2;    // px between two ports of a border, where the plan's own gap has no room left
    [ThreadStatic] private static int PortGap;
    private const int RowGrow = 32;      // px a structure may get taller for a terminal that leaves a wire's row
    private const int RowTouch = 4;      // px between two wires, under which one is seen to lie on the other
    private const int TerminalW = 32;    // a control terminal's own width; the dump's holds its name too
    private const int RowClear = 6;      // px between a constant and the row of a wire that passes it
    private const int WireRoom = 20;     // px between a node and its frame's border where a wire runs between the two
    private const int NameLane = 6;      // px between two wires that turn before one border
    private const int FeederSteps = 60;  // px the node before a stop terminal may go up or down for a free row
    private const int FeederUp = 24;     // px further it goes down than up for one
    private const int WireLane = 10;     // px between two constants where a wire runs between them
    private const int Ahead = 400;       // what another order may cost before things stand level again
    private const int Looks = 60000;     // changes looked at in one plan: a count, so a plan is the same on every machine

    /// <summary>For the tests: what a change was said to gain, and what the whole cost, counted anew, fell by.</summary>
    [ThreadStatic] internal static Action<double, double>? Audit;

    private sealed class Var
    {
        public DObject? Obj;             // an object, or
        public LayoutTunnel? Port;       // a port of Owner
        public DObject? Owner;
        public required Diagram Home;
        public int Y0, Y;                // top of the object / of the port
        public int H;                    // a stacked register's with its further left terminals (Below)
        public int Below;
        public Box Ext;                  // what an object covers, label and tied comments included, at Y0
        public List<Box> Parts = [];     // Ext piece by piece: itself, and each comment tied to it
        public bool Movable, Left, Both, Error;
        public readonly List<Net> Nets = [];
        // fixed while the search runs - only heights change - and looked up once (Prepare)
        public List<Var> Column = [];    // what stands over or under it, near enough in x to be too close
        public List<Var> Border = [];    // the ports of its border that share a side with it
        public List<Var> Hiding = [];    // Event Data Nodes on its border
        public int Lowest, Highest;      // the border's room for a port
        public int D => Y - Y0;
        public Box Extent => Ext with { T = Ext.T + D };
    }

    private sealed record End(Var? V, int X, int Dy, int FixedY, bool Top)
    {
        /// <summary>An error terminal or a tunnel - not an Or that reads the error as a value.</summary>
        public bool Rail { get; set; }
        public int Y => V is null ? FixedY : V.Y + Dy;
    }

    private sealed class Net
    {
        public required Diagram D;
        public required End From;
        public List<End> To = [];
        public bool Error;
        public HashSet<Var> Holders = [];

        // fixed while the search runs (Prepare)
        public int Index, MinX, MaxX;
        public List<Var>[] InTheWay = [];   // per end of To: what could stand in that wire's way, by x
        public List<Link> Links = [];       // the wires it could cross or be out of order with

        // the search's memory: Rev counts the changes taken, and a cost is good as long as it stands
        public int Rev, OwnRev = -1, OwnSceneRev = -1, Stamp, Touched;
        public double OwnNow;
    }

    /// <summary>Two wires of one diagram, seen from P, and the pairs of their ends that can cost anything
    /// whatever the heights are. By x alone most pairs of a diagram can not.</summary>
    private sealed class Link(Net p, Net q)
    {
        public readonly Net P = p, Q = q;
        public readonly List<(End A, End B, bool Cross, bool Sinks, bool Sources)> Pairs = [];
        public readonly double Share = Math.Max(p.To.Count, q.To.Count);
        public int RevP = -1, RevQ = -1;
        public double Now;
    }

    /// <summary>What one try needs, kept from try to try: a plan makes up to 120 000 of them.</summary>
    private sealed class Work
    {
        public int Stamp;
        public readonly List<Net> Touched = [], Beside = [];
        public readonly List<DObject> Owners = [];
        public readonly List<(Var V, int Old, int New)> Moves = [];
        public readonly List<(Var V, int Lack)> Crowded = [];
        public readonly List<Net> Bent = [];
    }

    private sealed class Scene
    {
        public required Diagram D;
        public List<Net> Nets = [];
        public List<Var> Objects = [];
        public int Top, Bottom;
        public int Rev;                  // changes taken that moved an object of it
    }

    public static int Apply(DiagramModel model, LayoutPlan plan)
    {
        Box At(DObject o) => plan.Predicted.TryGetValue(o.Key, out var p) ? p : o.Box;
        var vars = new Dictionary<DObject, Var>();
        var ports = new Dictionary<(DObject, bool Sr, bool Sel, bool Dyn, int Index), Var>();
        var scenes = new Dictionary<Diagram, Scene>();
        var byPath = model.Diagrams.Values.GroupBy(d => d.ApplyPath).ToDictionary(g => g.Key, g => g.First());

        foreach (var t in plan.Tunnels)
        {
            if (!byPath.TryGetValue(t.ApplyPath, out var d) || d.Objects.FirstOrDefault(o => o.Index == t.Index) is not { } o) continue;
            if (OldPort(o, t) is not { } old) continue;
            var left = old.L <= o.Box.L + 4;
            var side = left || old.R >= o.Box.R - 4;
            ports[(o, t.ShiftRegister, t.Selector, t.Dynamic, t.Tunnel)] = new Var
            {
                Port = t, Owner = o, Home = d, Y0 = t.Y, Y = t.Y, H = old.H + (t.ShiftRegister ? o.Below(t.Tunnel) : 0),
                Below = t.ShiftRegister ? o.Below(t.Tunnel) : 0, Left = left, Both = t.ShiftRegister,
                Movable = side && !t.Dynamic && old.H < 30,
            };
        }

        foreach (var d in model.Diagrams.Values)
        {
            // a frame of a structure moved as a whole is not ours to rearrange
            if (d.Owner is { } ow && !plan.Sizes.Any(s => s.ApplyPath == byPathOf(ow) && s.Index == ow.Index)) continue;
            var scene = new Scene { D = d };
            foreach (var o in d.Objects.Where(o => !o.IsDecoration))
            {
                var b = At(o);
                if (o.IsSubdiagramLabel && d.Owner is { } frameOwner)
                {
                    var ob = At(frameOwner);
                    b = new Box(ob.L, ob.T + o.Box.T - frameOwner.Box.T, ob.W, o.Box.H);
                }
                else if (d.Owner is { } es && DiagramLayout.IsBorderNode(d, o))
                {
                    // an Event Data Node goes with its structure, lifted where the planned bottom needs it
                    var ob = At(es);
                    b = new Box(ob.L + o.Box.L - es.Box.L, ob.T + Math.Min(o.Box.T - es.Box.T, Math.Max(0, ob.H - 6 - o.Box.H)), o.Box.W, o.Box.H);
                }
                var (oL, oT, oR, oB) = o.Overhang;
                if (o.IsText) (oL, oT, oR, oB) = (0, 0, 0, 0);
                vars[o] = new Var
                {
                    Obj = o, Home = d, Y0 = b.T, Y = b.T, H = b.H, Ext = new Box(b.L - oL, b.T - oT, b.W + oL + oR, b.H + oT + oB),
                    Movable = !o.IsStructure && !o.IsText && !o.IsLoopTerminal && plan.Predicted.ContainsKey(o.Key)
                              && !DiagramLayout.IsBorderNode(d, o) && b.H <= 120,
                };
                vars[o].Parts.Add(vars[o].Ext);
                scene.Objects.Add(vars[o]);
            }
            if (d.Owner is { } s)
            {
                var box = At(s);
                var label = d.Objects.Where(o => o.IsSubdiagramLabel).Select(o => vars[o].Ext.B + 6).DefaultIfEmpty(box.T + 24).Max();
                var content = scene.Objects.Where(v => v.Obj!.IsText is false).Select(v => v.Ext).ToList();
                scene.Top = Math.Min(label, content.Count > 0 ? content.Min(c => c.T) : label);
                scene.Bottom = Math.Max(box.B - 12, content.Count > 0 ? content.Max(c => c.B) : 0);
            }
            else if (scene.Objects.Count > 0)
                (scene.Top, scene.Bottom) = (scene.Objects.Min(v => v.Ext.T), scene.Objects.Max(v => v.Ext.B));
            scenes[d] = scene;
        }
        string byPathOf(DObject o) => model.Diagrams[o.DiagramId].ApplyPath;

        // a comment that stands by a node belongs to it and goes along; its box is the node's then
        var tied = new Dictionary<Var, List<Var>>();
        foreach (var scene in scenes.Values)
            foreach (var t in scene.Objects.Where(v => v.Obj!.IsText && !v.Obj.IsSubdiagramLabel).ToList())
            {
                var near = scene.Objects.Where(v => v.Movable && v.Ext.Overlaps(t.Ext, 10)).OrderBy(v => Math.Abs(v.Ext.T - t.Ext.T)).FirstOrDefault();
                if (near is null) continue;
                (tied.TryGetValue(near, out var l) ? l : tied[near] = []).Add(t);
                near.Ext = Box.Union([near.Ext, t.Ext]);
                near.Parts.Add(t.Ext);
                scene.Objects.Remove(t);
            }

        End? Resolve(Diagram d, int x, int y, out bool source, out bool error)
        {
            (source, error) = (false, false);
            foreach (var o in d.Objects)
            {
                if (o.IsText || o.IsDecoration) continue;
                var term = o.Terms.FirstOrDefault(t => t.Box.L == x && t.Box.T == y);
                if (term is null && !((o.IsControlTerminal || o.IsLoopTerminal || o.IsConstant) && o.Box.L == x && o.Box.T == y)) continue;
                if (!vars.TryGetValue(o, out var v)) return null;
                var b = At(o);
                if (term is null)
                {
                    source = o.IsConstant || o.OwnSource;
                    error = DiagramLayout.IsError(o.OwnName);
                    return new End(v, source ? b.R : b.L, b.H / 2, 0, false);
                }
                (source, error) = (term.Source, DiagramLayout.IsError(term.Name));
                if (o.IsStructure)
                {
                    var p = PortAt(o, x, y, out var leftEnd);
                    if (p is null) return new End(null, b.L + x - o.Box.L, 0, b.T + y - o.Box.T + term.Box.H / 2, false);
                    return new End(p, leftEnd ? b.L : b.R, Middle(o, p, y, leftEnd), 0, false);
                }
                return new End(v, b.L + term.Box.L - o.Box.L + term.Box.W / 2, term.Box.T - o.Box.T + term.Box.H / 2, 0,
                               DiagramLayout.IsTopEntered(o, term));
            }
            if (d.Owner is { } owner && PortAt(owner, x, y, out var atLeft) is { } inner)
            {
                source = atLeft;
                var ob = At(owner);
                return new End(inner, atLeft ? ob.L + 5 : ob.R - 5, Middle(owner, inner, y, atLeft), 0, false);
            }
            return null;
        }
        Var? PortAt(DObject o, int x, int y, out bool left)
        {
            left = x < o.Box.L + o.Box.W / 2;
            foreach (var (k, v) in ports)
            {
                if (k.Item1 != o || OldPort(o, v.Port!) is not { } old) continue;
                if (old.Meets(x, y)) return v;
                if (v.Both && left && y >= old.T - 2 && y <= old.T + v.Below + 2) return v;
            }
            return null;
        }

        foreach (var (d, scene) in scenes)
        {
            if (d.Wires.Count > MaxWires) continue;
            foreach (var w in d.Wires)
            {
                var ends = new List<(End E, bool Source, bool Error)>();
                foreach (var (x, y) in w.Ends)
                    if (Resolve(d, x, y, out var src, out var err) is { } e)
                    {
                        e.Rail = err || e.V?.Port is not null;
                        ends.Add((e, src, err));
                    }
                if (ends.Count < 2 || ends.Count != w.Ends.Count) continue;
                var from = ends.FindIndex(e => e.Source);
                if (from < 0) continue;
                var net = new Net { D = d, From = ends[from].E, Error = ends.Any(e => e.Error) };
                net.To.AddRange(ends.Where((_, i) => i != from).Select(e => e.E));
                scene.Nets.Add(net);
                foreach (var e in ends)
                    if (e.E.V is { } v)
                    {
                        if (net.Holders.Add(v)) v.Nets.Add(net);
                        if (net.Error) v.Error |= v.Port is not null;
                    }
            }
        }

        // NODES STAY, and so does what stands by a node: some 24 of the layout's rules - bands, the merge on its
        // rail, constants beside their node, references in one column - broke when everything could move
        // (2026-12-22). What moves is a border's ports, and a terminal or constant that feeds or shows
        // nothing but ports.
        foreach (var v in vars.Values.Where(v => v.Movable))
            v.Movable = (v.Obj!.IsControlTerminal || v.Obj.IsConstant)
                        && PortsOnly(v)
                        || IsStackedReference(v);
        // one of two or more control references in one column: they change ORDER to follow the inputs they
        // feed, and stay a column (the user's review of 2026-12-22: Start stood over Wash Options, and
        // fed the input under it)
        bool IsStackedReference(Var v) =>
            v.Obj!.Class == Reference && v.Nets.Count > 0
            && scenes[v.Home].Objects.Any(o => o != v && o.Obj!.Class == v.Obj.Class && o.Obj.IsText == false && Math.Abs(o.Ext.L - v.Ext.L) <= 2);
        var all = vars.Values.Concat(ports.Values).Where(v => v.Movable && v.Nets.Count > 0)
            .OrderBy(v => v.Home.Id, StringComparer.Ordinal).ThenBy(v => v.Y0).ToList();
        var portsOf = ports.Values.GroupBy(v => v.Owner!).ToDictionary(g => g.Key, g => g.ToList());
        var changes = Order();
        OutOfTheRow();
        NamesOffTheWires();
        ReferenceNames();
        LaneBetweenConstants();
        FeederBesideStop();
        FeederOffTheRows();
        BorderRoom();
        return changes;

        // A control terminal or a constant IN THE ROW of a port's wire to something behind it: the wire lay
        // under it and on its own wire (the Sprinkler main VI's Zone Setup Array in the row of the shift
        // register over it - no wire lies on another, the user's rule of 2026-12-22). It steps out of the row
        void Shift(DObject o, int dy)
        {
            plan.Predicted[o.Key] = plan.Predicted[o.Key].Offset(0, dy);
            for (var i = 0; i < plan.Moves.Count; i++)
                if (plan.Moves[i].DiagramId == o.DiagramId && plan.Moves[i].Index == o.Index)
                    plan.Moves[i] = plan.Moves[i] with { Y = plan.Moves[i].Y + dy };
        }

        void OutOfTheRow()
        {
            foreach (var (d, scene) in scenes)
            {
                var owner = d.Owner;
                foreach (var v in scene.Objects.Where(v => v.Obj is { } o && (o.IsControlTerminal || o.IsConstant) && v.H <= 40 && plan.Predicted.ContainsKey(o.Key)).ToList())
                {
                    Box Now(Var o) => o.Ext.Offset(0, At(o.Obj!).T - o.Y0);
                    var (box, now) = (At(v.Obj!), Now(v));
                    // the dump gives a terminal the width of its control; without a label over it, it is as wide as drawn
                    if (now.T >= box.T && now.R > box.R) now = now with { W = box.R - now.L };
                    var others = scene.Nets.Where(n => !n.Holders.Contains(v)).ToList();
                    // a port's wire to something behind it passes the whole terminal; the last few px into an input
                    // right behind it only have to keep off the terminal's own wire
                    var through = others.Where(n => n.From.V?.Port is not null && n.From.X < box.L && n.To.Any(e => e.X > box.R)).Select(n => n.From.Y).ToList();
                    // and so does the wire of a NODE it stands close behind: with no room to turn before it, that wire ran
                    // on behind it (a test VI's text constant 10 px off an Unbundle By Name, 2026-12-22)
                    var tight = others.Where(n => n.From.V is { Port: null, Obj: { } from } && At(from) is var f && f.R <= now.L && now.L - f.R < WireRoom
                                                  && n.From.Y > now.T - 2 && n.From.Y < now.B + 2 && n.To.Any(e => e.X > box.R)).ToList();
                    if (tight.Count > 0)
                        through.AddRange(others.Where(n => n.From.V == tight[0].From.V && n.To.Any(e => e.X > box.R)).Select(n => n.From.Y));
                    var beside = others.SelectMany(n => n.To).Where(e => !e.Top && e.X > box.R && e.X < box.R + WireRoom).Select(e => e.Y).ToList();
                    bool Meets(int k) => through.Concat(beside).Any(y => Math.Abs(y - (box.T + box.H / 2 + k)) < RowTouch);
                    // near enough for the two wires to touch: a wire that only grazes the object goes round it
                    if (tight.Count == 0 && !v.Nets.Any(n => n.From.V == v && Meets(0))) continue;
                    var frame = owner is null ? new Box(0, -100000, 0, 200000) : At(owner);
                    var free = scene.Objects.Where(o => o != v).ToList();
                    var label = d.Objects.Where(o => o.IsSubdiagramLabel).Select(o => vars[o].Ext.B).DefaultIfEmpty(frame.T + 12).Max();
                    // the iteration terminal stands in the corner and goes down with the border
                    bool Corner(Var o) => o.Obj!.IsLoopTerminal && !scene.Nets.Any(n => n.To.Any(e => e.V == o));
                    for (var more = 0; more <= RowGrow; more += 4)
                    {
                        if (more > 0 && (owner is null || !RoomUnder(owner, frame, more))) break;
                        var step = Enumerable.Range(1, 60).SelectMany(k => new[] { -k, k })
                            .FirstOrDefault(k => !Meets(k) && through.All(y => y <= now.T + k - 2 || y >= now.B + k + RowClear) && now.T + k > label + 4 && now.B + k < frame.B + more - 12
                                                 && !free.Any(o => Now(o).Offset(0, Corner(o) ? more : 0).Overlaps(now.Offset(0, k), DiagramLayout.StackGap)));
                        if (step == 0) continue;
                        if (more > 0)
                        {
                            if (!Taller(owner!, frame, more)) break;
                            foreach (var o in free.Where(o => Corner(o) && plan.Predicted.ContainsKey(o.Obj!.Key))) Shift(o.Obj!, more);
                        }
                        Shift(v.Obj!, step);
                        break;
                    }
                }
            }
        }

        bool Taller(DObject owner, Box frame, int more)
        {
            var at = plan.Sizes.FindIndex(s => s.DiagramId == owner.DiagramId && s.Index == owner.Index);
            if (at < 0) return false;
            var s = plan.Sizes[at];
            plan.Sizes[at] = s with { FrameH = s.FrameH + more, Target = s.Target with { H = s.Target.H + more } };
            plan.Predicted[owner.Key] = frame with { H = frame.H + more };
            return true;
        }

        // An indicator's NAME stands right of it, and a wire on its way down to the node behind ran through it
        // (the Car Wash main VI's `Car Wash Indicators`, the user's picture of 2026-12-22). The column of
        // indicators goes left until the name ends before those wires, or as far as there is room
        void NamesOffTheWires()
        {
            foreach (var (_, scene) in scenes)
            {
                Box Now(Var o) => o.Ext.Offset(0, At(o.Obj!).T - o.Y0);
                var columns = scene.Objects.Where(v => v.Obj is { IsControlTerminal: true } && plan.Predicted.ContainsKey(v.Obj.Key)
                                                       && v.Nets.Count > 0 && v.Nets.All(n => n.From.V != v)).GroupBy(v => At(v.Obj!).L).ToList();
                foreach (var column in columns)
                {
                    var members = column.ToList();
                    var passing = scene.Nets.Where(n => n.From.X < column.Key && !n.Holders.Any(members.Contains))
                        .SelectMany(n => n.To.Select(e => (n.From, To: e))).ToList();
                    var hit = members.Select(v => (Name: Now(v), Wires: passing.Where(w => w.To.X > column.Key + TerminalW && w.To.X <= Now(v).R + RowClear
                                  && Math.Min(w.From.Y, w.To.Y) < Now(v).T && Math.Max(w.From.Y, w.To.Y) > Now(v).B).ToList()))
                        .Where(h => h.Wires.Count > 0).ToList();
                    if (hit.Count == 0) continue;
                    var need = hit.Max(h => h.Name.R - (h.Wires.Min(w => w.To.X) - 10 - 16 * (h.Wires.Count - 1)));
                    var beside = scene.Objects.Where(o => !members.Contains(o) && !o.Obj!.IsText).Select(Now)
                        .Where(b => b.L < column.Key && members.Any(v => b.T < Now(v).B + RowClear && Now(v).T < b.B + RowClear)).Select(b => b.R);
                    var room = column.Key - beside.DefaultIfEmpty(0).Max() - WireRoom;
                    var left = Math.Min(need, room);          // all of it, or as far as there is room
                    // no use unless a name then ends before the first of its wires: halfway, more wires ran through it
                    if (left <= 0 || hit.Any(h => h.Name.R - left > h.Wires.Min(w => w.To.X) - 10)) continue;
                    foreach (var v in members) ShiftX(v.Obj!, -left);
                }
            }
        }

        // A control reference's NAME stands over it and is often wider than it: the lanes before the loop it
        // feeds lay on the name's end - its own wire's, and those of wires that come down past it (`Card
        // Simulator` of the ATM main VI, 2026-12-22). It goes left until its name ends before them
        void ReferenceNames()
        {
            foreach (var (_, scene) in scenes)
            {
                Box Now(Var o) => o.Ext.Offset(0, At(o.Obj!).T - o.Y0);
                foreach (var column in scene.Objects.Where(v => v.Obj!.Class == Reference && v.Nets.Count > 0 && plan.Predicted.ContainsKey(v.Obj.Key))
                                                    .GroupBy(v => At(v.Obj!).L).Where(c => c.Count() == 1).ToList())
                {
                    var v = column.First();
                    var name = Now(v);
                    var rows = (T: name.T, B: At(v.Obj!).T);
                    // the wires that turn between here and the first border or node behind
                    var turning = scene.Nets.SelectMany(n => n.To.Select(e => (n.From, To: e, Own: n.From.V == v)))
                        .Where(w => !w.To.Top && w.To.X > name.L + TerminalW && w.To.X <= name.R + 2 * WireRoom && w.From.X < name.R
                                    && Math.Min(w.From.Y, w.To.Y) < rows.B && Math.Max(w.From.Y, w.To.Y) > rows.T && w.From.Y != w.To.Y).ToList();
                    if (!turning.Any(w => w.Own)) continue;
                    var need = name.R + RowClear - (turning.Min(w => w.To.X) - 12 - NameLane * (turning.Count - 1));
                    var beside = scene.Objects.Where(o => o != v && !o.Obj!.IsText).Select(Now)
                        .Where(b => b.L < name.L && name.T < b.B + RowClear && b.T < name.B + RowClear).Select(b => b.R);
                    if (need > 0 && need <= name.L - beside.DefaultIfEmpty(name.L - WireRoom - TerminalW).Max() - RowClear) ShiftX(v.Obj!, -need);
                }
            }
        }

        // THE CLUSTER OF A BUNDLE BY NAME comes in at half its height, between two of the constants stacked for its fields,
        // and the stack's gap is no way through: the class wire of `Handle ATM Command` ran 1 px under the
        // message constant (2026-12-22). The constants under the pin go down by what a wire lacks there
        void LaneBetweenConstants()
        {
            foreach (var (d, scene) in scenes)
                foreach (var node in scene.Objects.Where(v => v.Obj!.Terms.Any(t => t.Name == "input cluster")).ToList())
                {
                    var (o, box) = (node.Obj!, At(node.Obj!));
                    var term = o.Terms.First(t => t.Name == "input cluster");
                    var pin = box.T + term.Box.T - o.Box.T + term.Box.H / 2;
                    Box Now(Var c) => c.Ext.Offset(0, At(c.Obj!).T - c.Y0);
                    var fields = scene.Nets.Where(n => n.From.V is { Obj.IsConstant: true, Nets.Count: 1 } c && plan.Predicted.ContainsKey(c.Obj!.Key) && n.To.Count == 1 && n.To[0].V == node)
                        .Select(n => (C: n.From.V!, Pin: box.T + n.To[0].Dy)).Where(f => f.Pin != pin).ToList();
                    var (over, under) = (fields.Where(f => f.Pin < pin).Select(f => f.C).ToList(), fields.Where(f => f.Pin > pin).Select(f => f.C).ToList());
                    if (over.Count == 0 || under.Count == 0) continue;
                    var left = fields.Min(f => Now(f.C).L);
                    var cluster = scene.Nets.FirstOrDefault(n => n.To.Any(e => e.V == node && box.T + e.Dy == pin && e.X >= box.L + term.Box.L - o.Box.L));
                    if (cluster is null || cluster.From.V is { Obj.IsConstant: true } || cluster.From.X >= left) continue;
                    var lack = over.Max(c => Now(c).B) + WireLane - under.Min(c => Now(c).T);
                    if (lack is <= 0 or > WireLane) continue;
                    // everything stacked under the way goes along, or nothing does
                    var free = scene.Objects.Where(x => !under.Contains(x)).ToList();
                    if (under.Any(c => free.Any(x => Now(x).Overlaps(Now(c).Offset(0, lack), 2) && !Now(x).Overlaps(Now(c), 2)))) continue;
                    if (d.Owner is { } owner)
                    {
                        var frame = At(owner);
                        var more = under.Max(c => Now(c).B) + lack + 12 - frame.B;
                        if (more > 0 && !(RoomUnder(owner, frame, more) && Taller(owner, frame, more))) continue;
                    }
                    foreach (var c in under) Shift(c.Obj!, lack);
                }
        }

        // THE NODE THAT FEEDS THE STOP TERMINAL stands right of what feeds IT. In the ATM consumer the Or
        // stood under the Merge Errors it reads, and the error wire ran back round it (the review of
        // 2026-12-22). The loop gets wider by what is missing, and what stands right of it makes room.
        // Here and not where the loop is sized: 80 px more there sent the search of the Car Wash main VI
        // to another arrangement, with 17 bends more and two wires on others
        void FeederBesideStop()
        {
            if (DiagramLayout.StopFeederLane <= 0) return;
            foreach (var (d, scene) in scenes)
            {
                if (d.Owner is not { } loop || DiagramLayout.StopFeeder(d) is not { } feeder || !plan.Predicted.ContainsKey(feeder.Node.Key)) continue;
                if (d.Objects.FirstOrDefault(o => o.IsLoopTerminal && !o.OwnSource) is not { } stop || !plan.Predicted.ContainsKey(stop.Key)) continue;
                var reach = scene.Nets.Where(n => n.From.V is { Obj: not null } && n.To.Any(e => e.V?.Obj == feeder.Node))
                    .Select(n => At(n.From.V!.Obj!).R).DefaultIfEmpty(int.MinValue / 2).Max();
                var more = reach + DiagramLayout.StopFeederLane - At(feeder.Node).L;
                if (more <= 0 || !Wider(loop, more)) continue;
                ShiftX(feeder.Node, more);
                ShiftX(stop, more);
            }
        }

        // AND OFF THE ROWS OF THE PORTS on the loop's right border. The Or of the ATM main VI stood in the row of
        // the queue's tunnel (cold build 31, 2026-12-22): the wire ran straight on behind the Or, and
        // the Or's own wire, leaving in that row, shut the only other way to the tunnel. It goes to the next
        // height where every such row passes clear of it, down rather than up: over the queue's row the Or's two
        // input wires lay 4 px apart at every height tried, or the queue ran behind the Event Structure again
        void FeederOffTheRows()
        {
            if (DiagramLayout.StopFeederLane <= 0) return;
            foreach (var (d, scene) in scenes)
            {
                if (d.Owner is not { } loop || DiagramLayout.StopFeeder(d, any: true) is not { } feeder || !plan.Predicted.ContainsKey(feeder.Node.Key)) continue;
                var (node, frame, home) = (At(feeder.Node), At(loop), model.Diagrams[loop.DiagramId].ApplyPath);
                var rows = plan.Tunnels.Where(t => t.ApplyPath == home && t.Index == loop.Index && t.X > frame.L + frame.W / 2)
                    .Select(t => t.Y + (OldPort(loop, t)?.H ?? 0) / 2).ToList();
                // RowTouch and no more: two rows of a border stand some 25 px apart, and the node is 16 px high
                bool Clear(int k) => rows.All(y => y <= node.T + k - RowTouch || y >= node.B + k + RowTouch);
                if (Clear(0)) continue;
                var others = scene.Objects.Where(o => o.Obj != feeder.Node && !o.Obj!.IsStructure).Select(o => Whole(o.Obj!)).ToList();
                var structures = scene.Objects.Where(o => o.Obj!.IsStructure).Select(o => At(o.Obj!)).ToList();
                var top = d.Objects.Where(o => o.IsSubdiagramLabel).Select(o => vars[o].Ext.B).DefaultIfEmpty(frame.T + 12).Max() + RowClear;
                var step = Enumerable.Range(1, FeederSteps).SelectMany(k => new[] { k, -k }).OrderBy(k => k > 0 ? k : FeederUp - k)
                    .FirstOrDefault(k => Clear(k) && node.T + k > top && node.B + k < frame.B - WireRoom
                                         && !others.Concat(structures).Any(b => b.Overlaps(node.Offset(0, k), DiagramLayout.StackGap) && !b.Overlaps(node, DiagramLayout.StackGap)));
                DiagramLayout.Trace?.Invoke($"FEEDER {feeder.Node.Key} {node} rows {string.Join(',', rows)}: {step:+0;-0;0}");
                if (step != 0) Shift(feeder.Node, step);
            }
        }

        bool Wider(DObject owner, int more)
        {
            // a structure round it would have to grow as well, and so on out: only on the top diagram
            var home = model.Diagrams[owner.DiagramId];
            var at = plan.Sizes.FindIndex(s => s.DiagramId == owner.DiagramId && s.Index == owner.Index);
            if (home.Owner is not null || at < 0) return false;
            var box = At(owner);
            var others = home.Objects.Where(o => o != owner && !o.IsDecoration).ToList();
            var right = others.Where(o => At(o).L >= box.R).ToList();
            var room = right.Select(o => Whole(o).L).DefaultIfEmpty(int.MaxValue / 2).Min() - box.R;
            var push = Math.Max(0, more - Math.Max(0, room - WireRoom));
            if (push > 0 && right.Any(o => o.IsStructure || !plan.Predicted.ContainsKey(o.Key))) return false;
            var grown = box with { W = box.W + more };
            if (others.Except(right).Any(o => Whole(o).Overlaps(grown, 4) && !Whole(o).Overlaps(box, 4))) return false;
            foreach (var o in right.Where(_ => push > 0)) ShiftX(o, push);
            var s = plan.Sizes[at];
            plan.Sizes[at] = s with { FrameW = s.FrameW + more, Target = s.Target with { W = s.Target.W + more } };
            plan.Predicted[owner.Key] = grown;
            for (var i = 0; i < plan.Tunnels.Count; i++)
                if (plan.Tunnels[i] is var t && t.ApplyPath == home.ApplyPath && t.Index == owner.Index && t.X > box.L + box.W / 2)
                    plan.Tunnels[i] = t with { X = t.X + more };
            return true;
        }

        // the box with the name that belongs to it, where it stands now
        Box Whole(DObject o)
        {
            var (b, over) = (At(o), o.IsText ? default : o.Overhang);
            return new Box(b.L - over.L, b.T - over.T, b.W + over.L + over.R, b.H + over.T + over.B);
        }

        void ShiftX(DObject o, int dx)
        {
            plan.Predicted[o.Key] = plan.Predicted[o.Key].Offset(dx, 0);
            for (var i = 0; i < plan.Moves.Count; i++)
                if (plan.Moves[i].DiagramId == o.DiagramId && plan.Moves[i].Index == o.Index)
                    plan.Moves[i] = plan.Moves[i] with { X = plan.Moves[i].X + dx };
        }

        // A WIRE THAT RUNS BACK needs room between its node and the border of the frame: out of an Or at the right
        // border round to the stop terminal, or under an Or to its lower input. There was room for the
        // wire alone, and it touched the border (the user's review, 2026-12-22). The node goes left, the
        // structure gets taller - where nothing is in the way
        void BorderRoom()
        {
            foreach (var (d, scene) in scenes)
            {
                if (d.Owner is not { } owner) continue;
                foreach (var v in scene.Objects.Where(v => v.Obj is { IsText: false, IsStructure: false, IsLoopTerminal: false }
                                                           && plan.Predicted.ContainsKey(v.Obj.Key) && !DiagramLayout.IsBorderNode(d, v.Obj)))
                {
                    var (box, frame) = (At(v.Obj!), At(owner));
                    var left = WireRoom - (frame.R - box.R);
                    if (left is > 0 and < WireRoom
                        && v.Nets.Any(n => n.From.V == v && n.From.X >= box.R - 12 && n.To.All(e => e.V != v && e.X < box.R + 8))
                        && v.Nets.All(n => n.From.V == v || n.From.X < box.L - left - 12)
                        && scene.Objects.All(o => o == v || !o.Ext.Offset(0, At(o.Obj!).T - o.Y0).Overlaps(box.Offset(-left, 0), RowClear)
                                                  || o.Ext.Overlaps(box, RowClear)))
                    {
                        ShiftX(v.Obj!, -left);
                    }
                    var down = WireRoom - (frame.B - box.B);
                    if (down is > 0 and <= WireRoom
                        && v.Nets.Any(n => n.From.V != v && n.From.X > box.R && n.To.Any(e => e.V == v && e.X < box.L + box.W / 2))
                        && RoomUnder(owner, frame, down))
                        Taller(owner, frame, down);
                }
            }
        }
        bool RoomUnder(DObject o, Box box, int more)
        {
            var strip = new Box(box.L, box.B, box.W, more);
            var home = model.Diagrams[o.DiagramId];
            return home.Objects.All(x => x == o || x.IsDecoration || !At(x).Overlaps(strip, 12))
                   && (home.Owner is not { } outer || At(outer).B - box.B >= more + 12);
        }

        // a change is TAKEN: what was remembered of the wires it holds is no longer so
        void Take(Var v, int y)
        {
            if (v.Y == y) return;
            v.Y = y;
            foreach (var n in v.Nets) n.Rev++;
            if (v.Obj is not null) scenes[v.Home].Rev++;
        }

        double Total() => scenes.Values.Sum(s => DiagramCost(s)) + portsOf.Values.Sum(BorderCost);
        int Order()
        {
        // TWO SEARCHES, the second on from the first: then a constant may also step out of a wire's row, and
        // ports may stand closer together. A queue and a time-out go into inputs 7 px apart, and at
        // the plan's gap one of the two tunnels stood off its row. From the START both were worse: ports
        // packed before anything else had found its place
        Prepare(all, scenes, portsOf, At);
        var work = new Work();
        var start = Total();
        var tries = new List<(double Cost, int Taken, Dictionary<Var, int> At)>();
        var steps = 0;
        foreach (var (clear, gap) in new[] { (false, DiagramLayout.StackGap), (true, PortsTight) })
        {
            PortGap = gap;
            var n = Search(clear, work);
            if (n > 0) tries.Add((Total(), steps += n, all.ToDictionary(v => v, v => v.Y)));
            DiagramLayout.Trace?.Invoke($"POLISH clear={clear} taken={n} cost {start:0} -> {Total():0}");
        }
        var crossed = DiagramLayout.DataCrossings(model, plan, plannedPorts: true);
        var (tunnels, moves, predicted) = (plan.Tunnels.ToList(), plan.Moves.ToList(), new Dictionary<string, Box>(plan.Predicted));
        foreach (var (cost, taken, at) in tries.Where(e => e.Cost < start).OrderBy(e => e.Cost))
        {
            foreach (var (v, y) in at) v.Y = y;
            WriteBack();
            var now = DiagramLayout.DataCrossings(model, plan, plannedPorts: true);
            DiagramLayout.Trace?.Invoke($"POLISH cost {cost:0}: data crossings {crossed} -> {now}");
            if (now <= crossed) return taken;
            // its own estimate said better, the plan's count of crossings says worse: as it was, and the next
            plan.Tunnels.Clear();
            plan.Tunnels.AddRange(tunnels);
            plan.Moves.Clear();
            plan.Moves.AddRange(moves);
            foreach (var (key, box) in predicted) plan.Predicted[key] = box;
        }
        return 0;

        void WriteBack()
        {
            for (var i = 0; i < plan.Tunnels.Count; i++)
            {
                var hit = ports.Values.FirstOrDefault(v => ReferenceEquals(v.Port, tunnels[i]));
                if (hit is { } p && p.D != 0) plan.Tunnels[i] = plan.Tunnels[i] with { Y = p.Y };
            }
            foreach (var v in vars.Values.Where(v => v.D != 0))
            {
                Shift(v.Obj!, v.D);
                foreach (var t in tied.GetValueOrDefault(v) ?? [])
                    if (plan.Predicted.ContainsKey(t.Obj!.Key)) Shift(t.Obj!, v.D);
            }
        }
        }

        int Search(bool clear, Work work)
        {
            var taken = 0;
            var looks = Looks;
            // the best single change of one var, taken where it gains more than `least`
            double Improve(Var v, double least, bool level)
            {
                Dictionary<Var, int>? best = null;
                var gain = least;
                foreach (var move in Moves(v, all, scenes, portsOf, level, clear))
                {
                    looks--;
                    var g = Try(move, scenes, portsOf, work);
                    if (g > gain + 0.01) (best, gain) = (move, g);
                }
                if (best is null) return 0;
                var before = Audit is null ? 0 : Total();
                foreach (var (m, y) in best) Take(m, y);
                Audit?.Invoke(gain, before - Total());
                return gain;
            }
            for (var round = 0; round < 4 && looks > 0; round++)
            {
                for (var sweep = 0; sweep < Sweeps && looks > 0; sweep++)
                {
                    var n = 0;
                    foreach (var v in all)
                        if (looks > 0 && Improve(v, Gain, level: false) > 0) n++;
                    taken += n;
                    if (n == 0) break;
                }
                // TWO STEPS AHEAD, once no single change gains: another order costs at first, and pays only
                // when what changed places stands level again. The class constant of the Car Wash main VI
                // stood on the error rail, one place below its own tunnel, and no single change freed it
                var found = 0;
                foreach (var v in all)
                {
                    if (looks <= 0) break;
                    foreach (var move in Moves(v, all, scenes, portsOf, false, clear).Where(m => m.Count > 1).ToList())
                    {
                        if (--looks <= 0) break;
                        var g = Try(move, scenes, portsOf, work);
                        if (g < -Ahead) continue;
                        var was = all.ToDictionary(x => x, x => x.Y);
                        foreach (var (m, y) in move) Take(m, y);
                        var after = move.Keys.Concat(move.Keys.SelectMany(m => m.Nets).SelectMany(n => n.Holders)).Where(x => x.Movable).Distinct().ToList();
                        for (var again = 0; again < 2; again++)
                            foreach (var x in after) g += Improve(x, 0.5, level: true);
                        if (g > Gain + 0.01) { found++; break; }      // as in Improve: a sum of thirds is never exactly Gain
                        foreach (var (x, y) in was) Take(x, y);
                    }
                }
                taken += found;
                if (found == 0) break;
            }
            return taken;
        }
    }

    /// <summary>The middle of the terminal of <paramref name="v"/> a wire ends on: of a stacked register the
    /// left one of several that stands at <paramref name="y"/>.</summary>
    private static int Middle(DObject o, Var v, int y, bool left) =>
        (v.H - v.Below) / 2 + (v.Below > 0 && left && OldPort(o, v.Port!) is { } old ? Math.Clamp(y - old.T, 0, v.Below) : 0);

    internal static Box? OldPort(DObject o, LayoutTunnel t) =>
        t.Selector ? o.Selector?.Box
        : t.Dynamic ? o.DynamicTerms.Where(x => (x.Box.L <= o.Box.L + 4) == (t.Tunnel == 0)).Select(x => (Box?)x.Box).FirstOrDefault()
        : t.ShiftRegister ? (t.Tunnel < o.ShiftRegs.Count ? o.ShiftRegs[t.Tunnel] : null)
        : t.Tunnel < o.Tunnels.Count ? o.Tunnels[t.Tunnel] : null;

    // ------------------------------------------------------------------ what is tried

    /// <summary>What <paramref name="v"/> could do: stand level with an end it is wired to, change
    /// places with a neighbour, or go to the free row above or below something - alone, and
    /// together with what is level with it already, so that a straight wire stays straight.</summary>
    private static IEnumerable<Dictionary<Var, int>> Moves(Var v, List<Var> all, Dictionary<Diagram, Scene> scenes,
                                                           Dictionary<DObject, List<Var>> portsOf, bool level, bool clear)
    {
        if (v.Obj?.Class == Reference && !PortsOnly(v))
        {
            // two control references that feed ONE node against the order of its inputs change places,
            // and nothing else: their column stays, and any other order is the layout's
            if (level) yield break;
            foreach (var p in all.Where(p => p != v && p.Obj?.Class == Reference && p.Home == v.Home && Math.Abs(p.Ext.L - v.Ext.L) <= 2))
                if (v.Nets.Any(a => p.Nets.Any(b => a.To.Any(x => b.To.Any(y => Inverted(x, y, a.From, b.From))))))
                {
                    var swapped = Swapped(v, p);
                    yield return swapped;
                    // and the two together at the height that makes one of them level with its input
                    foreach (var (m, y) in swapped)
                        foreach (var n in m.Nets.Where(n => n.From.V == m))
                            foreach (var e in n.To.Where(e => e.V is { Port: null } && !e.Top))
                                yield return swapped.ToDictionary(x => x.Key, x => x.Value + e.Y - (y + n.From.Dy));
                }
            yield break;
        }
        var shifts = new HashSet<int>();
        foreach (var n in v.Nets)
            foreach (var mine in new[] { n.From }.Concat(n.To).Where(e => e.V == v && !e.Top))
                foreach (var other in new[] { n.From }.Concat(n.To).Where(e => e.V != v && !e.Top))
                    if (mine == n.From || other == n.From) shifts.Add(other.Y - mine.Y);
        var tight = Tight(v);
        // out of the row of a wire it stands in: the class constant of the Car Wash main VI reached 1 px into
        // the queue's row, and the queue went round it (2026-12-22)
        foreach (var t in tight.Where(t => clear && t.Port is null))
            foreach (var n in scenes[t.Home].Nets.Where(n => !n.Holders.Contains(t)))
                foreach (var e in n.To)
                    foreach (var (y, l, r) in new[] { (n.From.Y, n.From.X, e.X), (e.Y, n.From.X, e.X) })
                        if (l < t.Ext.R && t.Ext.L < r && y > t.Extent.T - RowClear && y < t.Extent.B + RowClear)
                        {
                            shifts.Add(y - RowClear - t.Extent.B);
                            shifts.Add(y + RowClear - t.Extent.T);
                        }
        var peers = v.Port is not null
            ? portsOf[v.Owner!].Where(p => p != v && p.Movable && (p.Left == v.Left || p.Both || v.Both)).ToList()
            : all.Where(p => p != v && p.Obj is not null && p.Home == v.Home && p.Ext.L < v.Ext.R && v.Ext.L < p.Ext.R).ToList();
        if (v.Port is null)
            foreach (var o in scenes[v.Home].Objects.Where(o => o != v && o.Ext.L < v.Ext.R + 4 && v.Ext.L < o.Ext.R + 4))
            {
                shifts.Add(o.Extent.T - DiagramLayout.StackGap - v.Extent.B);
                shifts.Add(o.Extent.B + DiagramLayout.StackGap - v.Extent.T);
            }
        else
            foreach (var p in peers)
            {
                shifts.Add(p.Y - PortGap - v.H - v.Y);
                shifts.Add(p.Y + p.H + PortGap - v.Y);
            }
        shifts.Remove(0);
        foreach (var s in shifts)
        {
            yield return new() { [v] = v.Y + s };
            if (tight.Count > 1) yield return tight.ToDictionary(t => t, t => t.Y + s);
            if (v.Port is null) continue;
            // the ports in its way make room, what is level with each going along
            var push = Pushed(v, s, peers);
            if (push.Count == 1) continue;
            yield return push;
            var with2 = new Dictionary<Var, int>(push);
            foreach (var (p, y) in push)
                foreach (var t in Tight(p).Where(t => !peers.Contains(t)))
                    with2.TryAdd(t, t.Y + y - p.Y);
            if (with2.Count > push.Count) yield return with2;
        }
        if (level) yield break;
        foreach (var order in Reorders(v, peers))
        {
            yield return order;
            // and what is level with each going along
            var with = new Dictionary<Var, int>(order);
            foreach (var (p, y) in order)
                foreach (var t in Tight(p).Where(t => !peers.Contains(t)))
                    with.TryAdd(t, t.Y + y - p.Y);
            if (with.Count > order.Count) yield return with;
        }
        foreach (var p in peers)
        {
            // change places: the upper takes the lower's bottom, the lower the upper's top
            var (up, low) = v.Y <= p.Y ? (v, p) : (p, v);
            var (a, b) = up.Port is null ? (up.Extent, low.Extent) : (new Box(0, up.Y, 1, up.H), new Box(0, low.Y, 1, low.H));
            var (dUp, dLow) = (b.B - a.B, a.T - b.T);
            var change = new Dictionary<Var, int> { [up] = up.Y + dUp, [low] = low.Y + dLow };
            yield return change;
            if (up.Port is not null && MadeRoom(change, portsOf[v.Owner!]) is { } roomy) yield return roomy;
            var (tu, tl) = (Tight(up), Tight(low));
            if (tu.Count + tl.Count == 2 || tu.Overlaps(tl)) continue;
            var move = tu.ToDictionary(t => t, t => t.Y + dUp);
            foreach (var t in tl) move[t] = t.Y + dLow;
            yield return move;
        }
    }

    /// <summary>Wired to nothing but tunnels and shift registers.</summary>
    private static bool PortsOnly(Var v) => v.Nets.All(n => n.To.Append(n.From).All(e => e.V == v || e.V?.Port is not null));

    /// <summary>The two change places: the upper takes the lower's bottom, the lower the upper's top.</summary>
    private static Dictionary<Var, int> Swapped(Var v, Var p)
    {
        var (up, low) = v.Y <= p.Y ? (v, p) : (p, v);
        return new() { [up] = up.Y + low.Extent.B - up.Extent.B, [low] = low.Y + up.Extent.T - low.Extent.T };
    }

    /// <summary>The move, and the ports it runs into going to the other side of what came: a shift register
    /// stands on BOTH borders, and one that would change places with a tunnel on the left was stopped by a
    /// tunnel on the right (the Car Wash main VI's queue). Null where nothing was in the way.</summary>
    private static Dictionary<Var, int>? MadeRoom(Dictionary<Var, int> move, List<Var> ports)
    {
        var all = new Dictionary<Var, int>(move);
        var open = new Queue<Var>(move.Keys);
        while (open.Count > 0 && all.Count < 10)
        {
            var q = open.Dequeue();
            var y = all[q];
            foreach (var p in ports.Where(p => p.Movable && !all.ContainsKey(p) && (p.Left == q.Left || p.Both || q.Both)
                                               && p.Y < y + q.H + PortGap && y < p.Y + p.H + PortGap).ToList())
            {
                all[p] = y < q.Y ? y + q.H + PortGap : y - PortGap - p.H;
                open.Enqueue(p);
            }
        }
        return all.Count > move.Count ? all : null;
    }

    /// <summary>v moved by s, and the ports that stand in its way pushed on just far enough: a tunnel
    /// 4 px off its wire stayed there for want of 4 px under it (the Car Wash main VI's queue).</summary>
    private static Dictionary<Var, int> Pushed(Var v, int s, List<Var> peers)
    {
        var move = new Dictionary<Var, int> { [v] = v.Y + s };
        if (s > 0)
        {
            var at = v.Y + s + v.H + PortGap;
            foreach (var p in peers.Where(p => p.Y > v.Y).OrderBy(p => p.Y).TakeWhile(p => p.Y < at))
                (move[p], at) = (at, at + p.H + PortGap);
        }
        else
        {
            var at = v.Y + s - PortGap;
            foreach (var p in peers.Where(p => p.Y < v.Y).OrderByDescending(p => p.Y).TakeWhile(p => p.Y + p.H > at))
                (move[p], at) = (at - p.H, at - p.H - PortGap);
        }
        return move;
    }

    /// <summary>Everything of v's border side, or of v's column, in another ORDER: v taken out and put
    /// in at another place, the ones between closing up - what no single change of places reaches.
    /// The gaps stay as they are.</summary>
    private static IEnumerable<Dictionary<Var, int>> Reorders(Var v, List<Var> peers)
    {
        var row = peers.Append(v).OrderBy(p => p.Y).ToList();
        if (row.Count is < 3 or > 14) yield break;
        (int T, int B) Span(Var x) => x.Port is null ? (x.Extent.T, x.Extent.B) : (x.Y, x.Y + x.H);
        var from = row.IndexOf(v);
        for (var to = 0; to < row.Count; to++)
        {
            if (Math.Abs(to - from) < 2) continue;                  // a change of places does those
            var order = row.ToList();
            order.RemoveAt(from);
            order.Insert(to, v);
            var (lo, hi) = (Math.Min(from, to), Math.Max(from, to));
            var gaps = Enumerable.Range(lo, hi - lo).Select(i => Span(row[i + 1]).T - Span(row[i]).B).ToList();
            var at = Span(row[lo]).T;
            var move = new Dictionary<Var, int>();
            for (var i = lo; i <= hi; i++)
            {
                var (t, b) = Span(order[i]);
                if (at != t) move[order[i]] = order[i].Y + at - t;
                at += b - t + (i < hi ? gaps[i - lo] : 0);
            }
            if (move.Count > 0) yield return move;
        }
    }

    /// <summary>v and what a straight wire ties to it, on and on, as far as things may move.</summary>
    private static HashSet<Var> Tight(Var v)
    {
        var set = new HashSet<Var> { v };
        var open = new Stack<Var>([v]);
        while (open.Count > 0 && set.Count < 12)
            foreach (var n in open.Pop().Nets)
                foreach (var e in n.To)
                    if (!e.Top && e.Y == n.From.Y && (set.Contains(n.From.V!) || (e.V is not null && set.Contains(e.V))))
                        foreach (var x in new[] { n.From.V, e.V })
                            if (x is { Movable: true } && set.Add(x)) open.Push(x);
        return set;
    }

    // ------------------------------------------------------------------ what it is worth

    /// <summary>What the search asks again and again and no change of heights can alter: neighbours by x,
    /// and the pairs of wires that can meet at all. Without it 60 000 looks weighed every wire of a diagram
    /// against every other, and a plan took up to 13 s (2026-12-23, docs/diagram-layout.md 8z).</summary>
    private static void Prepare(List<Var> all, Dictionary<Diagram, Scene> scenes, Dictionary<DObject, List<Var>> portsOf, Func<DObject, Box> at)
    {
        foreach (var v in all)
        {
            if (v.Port is null)
            {
                v.Column = scenes[v.Home].Objects.Where(o => o != v && o.Ext.L < v.Ext.R + 4 && v.Ext.L < o.Ext.R + 4).ToList();
                continue;
            }
            var (owner, box) = (v.Owner!, at(v.Owner!));
            v.Border = portsOf[owner].Where(p => p != v && (p.Left == v.Left || p.Both || v.Both)).ToList();
            // clear of the border's corners and of the frames' labels
            v.Highest = owner.Frames.SelectMany(f => scenes.TryGetValue(f, out var s) ? s.Objects.Where(o => o.Obj!.IsSubdiagramLabel).Select(o => o.Ext.B + 2) : [])
                .DefaultIfEmpty(box.T + 20).Max();
            v.Lowest = v.Below > 0 && DiagramLayout.StackFloor(owner, box.H) is { } floor ? box.T + floor : box.B - 12;
            // what stands on the border itself - an Event Data Node - hides a wire behind it
            if (v.Left || v.Both)
                v.Hiding = owner.Frames.SelectMany(f => scenes.TryGetValue(f, out var s)
                    ? s.Objects.Where(o => !o.Obj!.IsText && DiagramLayout.IsBorderNode(f, o.Obj!) && o.Ext.L < box.L + 20) : []).ToList();
        }
        foreach (var scene in scenes.Values)
        {
            for (var i = 0; i < scene.Nets.Count; i++)
            {
                var n = scene.Nets[i];
                n.Index = i;
                (n.MinX, n.MaxX) = (Math.Min(n.From.X, n.To.Min(t => t.X)), Math.Max(n.From.X, n.To.Max(t => t.X)));
                n.InTheWay = n.To.Select(t => scene.Objects.Where(o => CanHit(o, n.From, t)).ToList()).ToArray();
            }
            foreach (var p in scene.Nets)
                foreach (var q in scene.Nets)
                {
                    if (p == q) continue;
                    var link = new Link(p, q);
                    foreach (var a in p.To)
                        foreach (var b in q.To)
                        {
                            var cross = !(Math.Max(p.From.X, a.X) <= Math.Min(q.From.X, b.X) || Math.Max(q.From.X, b.X) <= Math.Min(p.From.X, a.X));
                            var (sinks, sources) = (CanInvert(a, b, p.From, q.From), CanInvert(p.From, q.From, a, b));
                            if (cross || sinks || sources) link.Pairs.Add((a, b, cross, sinks, sources));
                        }
                    if (link.Pairs.Count > 0) p.Links.Add(link);
                }
        }
    }

    /// <summary>What <paramref name="move"/> gains: the cost of what it touches as it stands, less the cost after it.</summary>
    private static double Try(Dictionary<Var, int> move, Dictionary<Diagram, Scene> scenes,
                              Dictionary<DObject, List<Var>> portsOf, Work w)
    {
        w.Moves.Clear(); w.Touched.Clear(); w.Beside.Clear(); w.Owners.Clear(); w.Crowded.Clear(); w.Bent.Clear();
        var stamp = ++w.Stamp;
        foreach (var (v, y) in move)
        {
            w.Moves.Add((v, v.Y, y));
            if (v.Port is not null && !w.Owners.Contains(v.Owner!)) w.Owners.Add(v.Owner!);
            foreach (var n in v.Nets)
                if (n.Stamp != stamp)
                {
                    n.Stamp = n.Touched = stamp;
                    w.Touched.Add(n);
                }
        }
        Set(after: true);
        foreach (var (v, _, _) in w.Moves)
            if (Crowding(v, scenes) is > 0 and var lack) w.Crowded.Add((v, lack));
        foreach (var n in w.Touched)
            if (!Held(n)) w.Bent.Add(n);
        if (w.Crowded.Count + w.Bent.Count > 0)
        {
            // against the room as it is now: a pair that is close already may stay as close
            Set(after: false);
            foreach (var (v, lack) in w.Crowded)
                if (lack > Crowding(v, scenes)) return double.MinValue;
            foreach (var n in w.Bent)
                if (Held(n)) return double.MinValue;
            Set(after: true);
        }
        // only an object that moves can come into the way of a wire it does not hold
        foreach (var (v, old, y) in w.Moves)
            if (v.Obj is not null)
                foreach (var n in scenes[v.Home].Nets)
                    if (n.Stamp != stamp && v.Ext.L < n.MaxX && n.MinX < v.Ext.R && Passes(n, Math.Min(old, y) - 5, Math.Max(old, y) + v.H + 5))
                    {
                        n.Stamp = stamp;
                        w.Beside.Add(n);
                    }
        double after = 0, now = 0;
        foreach (var n in w.Beside) after += Self(n);
        foreach (var n in w.Touched)
        {
            after += Self(n);
            foreach (var l in n.Links)
                if (Counts(l)) after += Between(l);
        }
        foreach (var o in w.Owners) after += BorderCost(portsOf[o]);
        Set(after: false);
        foreach (var n in w.Beside) now += SelfNow(n);
        foreach (var n in w.Touched)
        {
            now += SelfNow(n);
            foreach (var l in n.Links)
                if (Counts(l)) now += BetweenNow(l);
        }
        foreach (var o in w.Owners) now += BorderCost(portsOf[o]);
        return now - after;

        void Set(bool after)
        {
            foreach (var (v, old, y) in w.Moves) v.Y = after ? y : old;
        }

        // a pair counts once: of two touched wires, seen from the first
        bool Counts(Link l) => l.Q.Index > l.P.Index || l.Q.Touched != stamp;

        double SelfNow(Net n)
        {
            var rev = scenes[n.D].Rev;
            if (n.OwnRev != n.Rev || n.OwnSceneRev != rev) (n.OwnNow, n.OwnRev, n.OwnSceneRev) = (Self(n), n.Rev, rev);
            return n.OwnNow;
        }

        static double BetweenNow(Link l)
        {
            if (l.RevP != l.P.Rev || l.RevQ != l.Q.Rev) (l.Now, l.RevP, l.RevQ) = (Between(l), l.P.Rev, l.Q.Rev);
            return l.Now;
        }

        static bool Passes(Net n, int top, int bottom)
        {
            var (lo, hi) = (n.From.Y, n.From.Y);
            foreach (var t in n.To) (lo, hi) = (Math.Min(lo, t.Y), Math.Max(hi, t.Y));
            return lo < bottom && top < hi;
        }
    }

    /// <summary>Straight by a rule of the plan, and kept so whatever a bend would save elsewhere: an input
    /// into its tunnel (the user's review of 2026-12-01), and a wire that fans out inside a border, level
    /// with its lowest end.</summary>
    private static bool Held(Net n) =>
        n.To.Count == 1
            ? n.From.V is { Obj.IsControlTerminal: true } && n.To[0].V is { Port: not null } && n.From.Y == n.To[0].Y
            : n.From.V is { Port: not null } && Math.Abs(n.To.Max(t => t.Y) - n.From.Y) <= 2;

    /// <summary>How much v lacks of the room it should have: 0 where nothing is too near.</summary>
    private static int Crowding(Var v, Dictionary<Diagram, Scene> scenes)
    {
        var lack = 0;
        if (v.Port is null)
        {
            var scene = scenes[v.Home];
            var e = v.Extent;
            lack += Math.Max(0, scene.Top - e.T) + Math.Max(0, e.B - scene.Bottom);
            foreach (var o in v.Column)
            {
                var want = DiagramLayout.StackGap + (o.Obj!.IsStructure ? 6 : 0);
                // piece by piece: the hull of a node and its comment has corners where nothing stands
                foreach (var a in v.Parts)
                    foreach (var b in o.Parts)
                    {
                        if (a.L >= b.R + 4 || b.L >= a.R + 4) continue;
                        var gap = Math.Max(b.T + o.D - a.B - v.D, a.T + v.D - b.B - o.D);
                        lack += Math.Max(0, want - gap) + (gap < 0 ? Overlap : 0);
                    }
            }
            return lack;
        }
        lack += Math.Max(0, v.Highest - v.Y) + Math.Max(0, v.Y + v.H - v.Lowest);
        foreach (var p in v.Border)
            lack += Math.Max(0, PortGap - Math.Max(p.Y - v.Y - v.H, v.Y - p.Y - p.H));
        foreach (var o in v.Hiding)
            lack += Math.Max(0, 4 - Math.Max(o.Extent.T - v.Y - v.H, v.Y - o.Extent.B));
        return lack;
    }

    private static double BorderCost(List<Var> ports)
    {
        double c = 0;
        foreach (var e in ports.Where(p => p.Error))
            c += UnderError * ports.Count(p => !p.Error && p.Y > e.Y && (p.Left == e.Left || p.Both || e.Both));
        return c;
    }

    private static double DiagramCost(Scene scene)
    {
        double c = 0;
        foreach (var n in scene.Nets)
        {
            c += Self(n);
            foreach (var l in n.Links)
                if (l.Q.Index > n.Index) c += Between(l);
        }
        return c;
    }

    private static double Between(Link l)
    {
        double c = 0;
        var (p, q) = (l.P.From, l.Q.From);
        foreach (var (a, b, cross, sinks, sources) in l.Pairs)
        {
            if (cross) c += Cross * MustCross(p, a, q, b) / l.Share;
            // the feeders of one node stand in the order of its inputs (the user's review of 2026-12-08)
            // and the ports one node feeds in the order of its outputs
            if (sinks && Inverted(a, b, p, q) || sources && Inverted(p, q, a, b)) c += PinOrder;
        }
        return c;
    }

    /// <summary>Two pins of one node, and what they are wired to in one column in the other order.</summary>
    private static bool Inverted(End a, End b, End f, End h) =>
        a.Y != b.Y && (a.Y < b.Y) != (f.Y < h.Y) && CanInvert(a, b, f, h);

    /// <summary>The part of <see cref="Inverted"/> no height changes.</summary>
    private static bool CanInvert(End a, End b, End f, End h) =>
        a.V is { Port: null } && a.V == b.V && !a.Top && !b.Top && !f.Top && !h.Top
        && f.V is not null && h.V is not null && f.V != h.V && Math.Abs(f.X - h.X) < 40;

    private static double Self(Net n)
    {
        double c = 0;
        for (var i = 0; i < n.To.Count; i++)
        {
            var (t, way) = (n.To[i], n.InTheWay[i]);
            var dy = Math.Abs(t.Y - n.From.Y);
            c += dy;
            if (t.Top)
            {
                // entered from above: the run belongs over the node, with nothing in its way
                c += Bend + (n.From.Y >= t.Y - 4 ? 2 * Blocked : 0) + Blocked * Hits(way, n.From, t, t.X);
                continue;
            }
            // ends in one row share their bend
            var first = true;
            for (var k = 0; k < i && first; k++) first = n.To[k].Top || n.To[k].Y != t.Y;
            if (dy > 0 && first) c += (dy <= Hair ? Bend / 2 : 2 * Bend) * (n.Error && t.Rail ? ErrorWeight : 1);
            // what stands in the way of the best of its plain routes: the vertical by either end, or halfway
            // (a reference under a wider one can turn neither before it nor beside the loop)
            var hits = Hits(way, n.From, t, (n.From.X + t.X) / 2);
            if (hits > 0)
            {
                var (x1, x2) = Turns(n.From, t);
                hits = Math.Min(hits, Hits(way, n.From, t, x1));
                if (hits > 0 && x2 != x1) hits = Math.Min(hits, Hits(way, n.From, t, x2));
            }
            c += Blocked * hits * (n.Error && t.Rail ? ErrorWeight : 1);
        }
        return c;
    }

    private static (int, int) Turns(End a, End b) =>
        a.Y == b.Y || b.X - a.X < 24 ? ((a.X + b.X) / 2, (a.X + b.X) / 2) : (a.X + 12, b.X - 12);

    /// <summary>Whether o could be in the way of a wire from a to b at some height. Its own two ends are not in
    /// its way; another node the same wire feeds is: an Or that reads the error stood ON the rail, and the
    /// wire went round it.</summary>
    private static bool CanHit(Var o, End a, End b) =>
        !(o.Obj!.IsText || o == a.V || o == b.V || (o.Obj.IsStructure && (a.V?.Owner == o.Obj || b.V?.Owner == o.Obj)))
        && Math.Min(a.X, b.X) < o.Ext.R && o.Ext.L < Math.Max(a.X, b.X);

    private static int Hits(List<Var> way, End a, End b, int x)
    {
        var hits = 0;
        var (ay, by) = (a.Y, b.Y);
        foreach (var o in way)
        {
            var y = o.Y;
            var structure = o.Obj!.IsStructure;
            var (l, r, t, bt) = (o.Ext.L, o.Ext.R, structure ? o.Extent.T - 4 : y - 5, structure ? o.Extent.B + 4 : y + o.H + 5);
            if (Row(a.X, x, ay) || Row(x, b.X, by) || (x > l && x < r && Math.Min(ay, by) < bt && t < Math.Max(ay, by))) hits++;
            bool Row(int x1, int x2, int yy) => yy > t && yy < bt && Math.Min(x1, x2) < r && l < Math.Max(x1, x2);
        }
        return hits;
    }

    /// <summary>How often two wires cross however their one vertical is placed: the least over the
    /// turns near the source and near the sink of each.</summary>
    private static int MustCross(End a1, End a2, End b1, End b2)
    {
        if (Math.Max(a1.X, a2.X) <= Math.Min(b1.X, b2.X) || Math.Max(b1.X, b2.X) <= Math.Min(a1.X, a2.X)) return 0;
        var (alo, ahi) = (Math.Min(a1.Y, a2.Y), Math.Max(a1.Y, a2.Y));
        var (blo, bhi) = (Math.Min(b1.Y, b2.Y), Math.Max(b1.Y, b2.Y));
        if (ahi < blo || bhi < alo) return 0;
        var ((x1, x2), (u1, u2)) = (Turns(a1, a2), Turns(b1, b2));
        var least = With(x1, u1);
        if (least > 0 && u2 != u1) least = Math.Min(least, With(x1, u2));
        if (least > 0 && x2 != x1) least = Math.Min(least, With(x2, u1));
        if (least > 0 && x2 != x1 && u2 != u1) least = Math.Min(least, With(x2, u2));
        return least;
        int With(int x, int u) => Hit(a1.X, x, a1.Y, u, blo, bhi) + Hit(x, a2.X, a2.Y, u, blo, bhi)
                                  + Hit(b1.X, u, b1.Y, x, alo, ahi) + Hit(u, b2.X, b2.Y, x, alo, ahi);
        static int Hit(int x1, int x2, int y, int v, int lo, int hi) =>
            Math.Min(x1, x2) < v && v < Math.Max(x1, x2) && lo < y && y < hi ? 1 : 0;
    }
}
