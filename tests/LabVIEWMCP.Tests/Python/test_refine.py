# -*- coding: utf-8 -*-
"""lvbd_refine.py - the wires of a laid-out diagram drawn again together (docs/diagram-layout.md 8z).

    python test_refine.py <repo root>

Run by RefineTests through the bundled interpreter, on REAL heaps the layout's file route was
given (Fixtures/layout/file-route).
"""
import json
import os
import sys
import unittest

REPO = sys.argv.pop(1) if len(sys.argv) > 1 else os.getcwd()
sys.path.insert(0, os.path.join(REPO, "scripts"))
sys.path.insert(0, os.path.join(REPO, "scripts", "aixml-pylabview"))
import xml.etree.ElementTree as ET  # noqa: E402
import lvbd_maze as maze  # noqa: E402
import lvbd_refine as rf  # noqa: E402
import wire_route  # noqa: E402

FIX = os.path.join(REPO, "tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "file-route")
HEAPS = ("atm-main", "verify-account-in-file", "class-constant-fan-out")


def heap(name):
    with open(os.path.join(FIX, name, "x_BDHb.xml"), encoding="utf-8", newline="") as f:
        return f.read()


def drawn(text, frames=None):
    """{wire uid: (source, sinks, segments)} and what all the wires cost together."""
    root = ET.fromstring(text.encode("utf-8"))
    geo = wire_route.Geometry(root)
    hot = wire_route.Hotpoints(os.path.join(REPO, "scripts", "aixml-pylabview", "parts"))
    wires, cost = {}, 0
    for n, diag in enumerate(root.iter()):
        if diag.get("class") != "diag" or diag.find("signalList") is None:
            continue
        ws, fixed, _ = rf.read(diag, geo, hot, None)
        for i, w in enumerate(ws):
            wires[w.sig.get("uid")] = (w.src, sorted(w.sinks), w.segs)
            if frames is not None:
                frames[w.sig.get("uid")] = n
            rest = [s for v in ws[i + 1:] for s in v.segs] + [s for _, segs in fixed for s in segs]
            cost += rf.shape_cost(w.segs) + rf.meet_cost(w.segs, rest)
    return wires, cost


def lying(text):
    """The pairs of wires of one diagram with runs closer than 4 px over 4 px or more: seen, one lies on the other."""
    frames = {}
    wires, _ = drawn(text, frames)
    out, items = [], sorted(wires.items())
    for n, (u, (_, _, a)) in enumerate(items):
        for v, (_, _, b) in [x for x in items[n + 1:] if frames[x[0]] == frames[u]]:
            for p, q in a:
                for r, s in b:
                    for i in (0, 1):
                        j = 1 - i
                        if p[i] == q[i] and r[i] == s[i] and p != q and r != s and abs(p[i] - r[i]) < 4 \
                                and min(max(p[j], q[j]), max(r[j], s[j])) - max(min(p[j], q[j]), min(r[j], s[j])) >= 4:
                            out.append((u, v))
    return out


class Refine(unittest.TestCase):
    def test_the_wires_together_get_cheaper_and_keep_their_ends(self):
        changed = 0
        for name in HEAPS:
            text = heap(name)
            out, stats = rf.refine(text)
            (before, dear), (after, cheap) = drawn(text), drawn(out)
            self.assertEqual({u: w[:2] for u, w in before.items()}, {u: w[:2] for u, w in after.items()}, name)
            if stats.get("rerouted"):
                changed += 1
                self.assertLess(cheap, dear, name)
            else:
                self.assertEqual(text, out, name)
        self.assertGreater(changed, 0)

    def test_only_wire_tables_change(self):
        import re
        text = heap("atm-main")
        out, _ = rf.refine(text)
        blank = lambda t: re.sub(r"<compressedWireTable>[0-9A-Fa-f]*", "<compressedWireTable>", t)  # noqa: E731
        self.assertEqual(blank(text), blank(out))

    def test_the_tunnels_of_a_flat_sequence_stand_level_with_their_wires(self):
        """The Car Wash main VI's `Read the clock after the wait` (2026-12-22): the error wire stepped 24 px
        down inside the sequence and up again behind it, its right tunnel under the clock's."""
        import re
        text = heap("flat-sequence")

        def tunnels(t):
            return {u: [int(v) for v in b.split(",")] for u, b in
                    re.findall(r'class="seqTun" uid="(\d+)">.*?<termBounds>\(([^)]*)\)', t, flags=re.S)}
        before = tunnels(text)
        out, stats = rf.refine(text)
        after = tunnels(out)
        self.assertEqual(2, stats.get("sequenceTunnels"))
        self.assertNotEqual(before["1517"][0], before["1521"][0])
        self.assertEqual(after["1517"][0], after["1521"][0])                  # error in and error out: one line
        self.assertEqual(before["1517"], after["1517"])
        for u, b in before.items():                                           # moved along the border, nothing else
            a = after[u]
            self.assertEqual((b[1], b[3], b[2] - b[0]), (a[1], a[3], a[2] - a[0]))
        right = sorted((after["1513"], after["1521"]))
        self.assertGreaterEqual(right[1][0], right[0][2] + 1)
        blank = lambda t: re.sub(r"<(compressedWireTable|termBounds)>[^<]*", "", t)  # noqa: E731
        self.assertEqual(blank(text), blank(out))
        # the wires meet the tunnels where they are now, and all is cheaper
        (_, dear), (wires, cheap) = drawn(text), drawn(out)
        self.assertEqual(len(drawn(text)[0]), len(wires))
        self.assertLess(cheap, dear)
        self.assertNotIn("sequenceTunnels", rf.refine(out)[1])

    def test_a_wire_goes_round_another_where_the_crossing_costs_more_than_the_way(self):
        # a wall of its own: another wire stands from y 80 to 110 across the straight run at y 100
        other = [((80, 60), (110, 60))]
        free = maze.route((100, 0), (100, 120), [], lines=other)
        self.assertEqual([(100, 0), (100, 120)], free)
        dear = maze.route((100, 0), (100, 120), [], lines=other, cross=10 * maze.BEND)
        self.assertFalse(any(rf._across(p, q, *other[0]) for p, q in zip(dear, dear[1:])), dear)
        # no more is looked for than the wire may cost
        self.assertIsNone(maze.route((100, 0), (100, 120), [], lines=other, cross=10 * maze.BEND, most=125))

    def test_a_wire_keeps_off_the_inside_of_its_frames_border(self):
        """A Boolean came down 3 px beside an Event Structure's border to its tunnel (2026-12-22)."""
        limit = (8, 8, 192, 292)                                    # the inside of a 200 x 300 frame
        pts = maze.route((50, 100), (130, 296), [], limit=limit)
        self.assertEqual([(50, 100), (130, 296)], [pts[0], pts[-1]])
        down = [p[1] for p, q in zip(pts, pts[1:]) if p[1] == q[1]]
        self.assertTrue(down and max(down) <= 292 - maze.EDGE, pts)
        # where there is no room for that it still finds its way
        wall = [(0, 110, 200, 283)]
        self.assertIsNotNone(maze.route((50, 288), (130, 296), wall, limit=limit))
        # and a tunnel's own column is the border: no way for a wire, as long as there is another (a wire
        # of Get Display went back to it and down over the next tunnels)
        lanes = [((0, 14), (200, 14)), ((0, 20), (200, 20))]
        for lines in ([], lanes):
            pts = maze.route((50, 4), (90, 60), [], lines=lines, limit=limit)
            self.assertFalse([p for p, q in zip(pts, pts[1:]) if p[1] == q[1] and p[1] < limit[1]], pts)
        near, off = [((50, 100), (50, 289)), ((50, 289), (130, 289)), ((130, 289), (130, 296))], [((50, 100), (50, 280)), ((50, 280), (130, 280)), ((130, 280), (130, 296))]
        self.assertEqual(rf.EDGE, rf.own_cost(near, limit) - rf.own_cost(off, limit))
        self.assertEqual(rf.shape_cost(near), rf.own_cost(near, None))

    def test_no_wire_lies_on_another(self):
        """Two inputs of one Bundle By Name in ONE row: the class wire came in from the left, along the row and
        under the field's own wire. It comes down from above now (the user's rule of 2026-12-22)."""
        text = heap("set-car-position")
        out, _ = rf.refine(text)
        (before, _), (after, _) = drawn(text), drawn(out)
        self.assertEqual({u: w[:2] for u, w in before.items()}, {u: w[:2] for u, w in after.items()})
        self.assertGreater(len(lying(text)), 0, "the fixture shows the fault")
        self.assertEqual([], lying(out))

    def test_a_terminal_in_the_middle_of_a_node_is_entered_from_above_or_below(self):
        box = (100, 100, 132, 132)
        for end, last in ((95, 95), (137, 137)):
            pts = maze.route((50, 20), (108, 116), [], own=[box], end=end)
            self.assertEqual(((50, 20), (108, 116)), (pts[0], pts[-1]))
            self.assertEqual(116, pts[-2][1], pts)                      # down or up the terminal's own column
            self.assertTrue(pts[-2][0] <= last if end < 116 else pts[-2][0] >= last, pts)
            self.assertIsNotNone(maze.encode(pts))

    def test_a_wire_across_its_own_node_costs_more_than_the_terminals_hidden_beside_it(self):
        box = [(10, 20, 40, 60)]
        across, into = [((25, 0), (25, 90))], [((25, 0), (25, 24))]
        self.assertEqual(rf.BEHIND, rf.own_cost(across, None, box) - rf.own_cost(across, None))
        self.assertGreater(rf.BEHIND, 4 * (rf.CROSS + maze.COVER))
        self.assertEqual(rf.own_cost(into, None), rf.own_cost(into, None, box))

    def test_a_small_primitive_is_drawn_in_the_middle_of_its_cell(self):
        """The VI path constant's output taken 7 px too high: the router drew its wire along the one beside it
        and saw nothing (Sprinkler's main VI, 2026-12-22)."""
        with open(os.path.join(REPO, "scripts", "aixml-pylabview", "parts", "hotpoints.json"), encoding="utf-8") as f:
            table = json.load(f)
        found = [v["1426/0"] for v in [table, *table.values()] if isinstance(v, dict) and "1426/0" in v]
        self.assertEqual([[7, 7]], found)

    def test_the_name_of_a_terminal_stands_beside_it(self):
        """Left of a control, right of an indicator, where the names of a supplied panel stood over the terminals,
        in the rows of other wires (the user's wish of 2026-12-22). Nothing but those boxes changes."""
        import lvbd_cluster_icons as icons
        import lvbd_terminal_labels as names
        path = os.path.join(FIX, "terminal-names", "x_BDHb.xml")
        text, way = heap("terminal-names"), names.directions(path)
        root, lines = icons._parse(text)
        self.assertEqual({True, False}, set(way.values()))
        out, n = names.move(text, root, lines, way)
        self.assertEqual(9, n)
        rows = [(a, b) for a, b in zip(text.split("\n"), out.split("\n")) if a != b]
        self.assertEqual(n, len(rows))
        self.assertTrue(all("<bounds>" in b for _, b in rows))
        seen = set()
        for term in ET.fromstring(out.encode("utf-8")).iter():
            if term.get("class") == "fPTerm":
                t, l, b, r = names._box(term.find("label"))
                indicator = way[term.find("dco").get("uid")]
                seen.add(indicator)
                self.assertEqual(0, t)
                self.assertEqual(32 if indicator else 0, l if indicator else r)
        self.assertEqual({True, False}, seen)
        root, lines = icons._parse(out)
        self.assertEqual((out, 0), names.move(out, root, lines, way))
        # a direction nobody tells: left alone
        root, lines = icons._parse(text)
        self.assertEqual((text, 0), names.move(text, root, lines, {}))

    def test_a_wire_goes_round_a_name(self):
        name = (90, 60, 105, 140)
        w = rf.Wire(None, (97, 10), [(97, 200)], [((97, 10), (97, 200))], [], [], None)
        w.names = [name]
        self.assertEqual(rf.NAME, rf.own_cost(w.segs, None, (), w.names) - rf.own_cost(w.segs, None))
        ways = rf.round_names(w, set(), [])
        self.assertTrue(ways)
        self.assertFalse([s for s, _ in ways if rf.over(s, w.names)])
        self.assertEqual([], w.others)                              # the name is no wall for the ordinary ways
        w.names = []
        self.assertEqual([], rf.round_names(w, set(), []))

    def test_the_name_of_a_control_reference_is_read(self):
        """A wire ran through "Card Simulator" of the ATM main VI (2026-12-22): only a terminal's name counted."""
        root = ET.fromstring(heap("atm-main").encode("utf-8"))
        geo = wire_route.Geometry(root)
        hot = wire_route.Hotpoints(os.path.join(REPO, "scripts", "aixml-pylabview", "parts"))
        seen = 0
        for diag in root.iter():
            if diag.get("class") != "diag" or diag.find("signalList") is None:
                continue
            want = []
            for o, b in rf.fan.diag_objects(diag):
                lab = o.find("label") if o.get("class") == "ctlRefConst" else None
                if lab is not None and lab.findtext("bounds") and not int(lab.findtext("objFlags") or "0") & 8:
                    t, l, bb, r = [int(v) for v in lab.findtext("bounds").strip("()").split(",")]
                    want.append((b[0] + t + 1, b[1] + l + 1, b[0] + bb - 1, b[1] + r - 1))
            wires, _, _ = rf.read(diag, geo, hot, None)
            if want and wires:
                seen += len(want)
                self.assertLessEqual(set(want), set(wires[0].names))
        self.assertGreater(seen, 0)

    def test_the_lowest_wire_goes_under_the_code(self):
        """The error wire of `Handle ATM Command` found a constant and the Bundle in its row (2026-12-22)."""
        limit = (8, 8, 200, 300)

        class Sig(dict):
            pass

        def wire(uid, src, sink, segs):
            return rf.Wire(Sig(uid=uid), src, [sink], segs, [(40, 60, 140, 240)], [], limit)
        up = [((100, 4), (100, 20)), ((100, 20), (30, 20)), ((30, 20), (30, 280)), ((30, 280), (100, 280)), ((100, 280), (100, 304))]
        err, data = wire("1", (100, 4), (100, 304), up), wire("2", (60, 4), (60, 55), [((60, 4), (60, 55))])
        lines = {w.sig.get("uid"): w.segs for w in (err, data)}
        self.assertIs(err, rf.lowest_through([data, err], lines, limit))
        # a corner just inside the border is no end there, an end on the border is one
        self.assertIs(err, rf.lowest_through([err], {**lines, "3": [((60, 4), (60, 11)), ((60, 11), (120, 11)), ((120, 11), (120, 50))]}, limit))
        self.assertIsNone(rf.lowest_through([err], {**lines, "3": [((120, 4), (120, 55))]}, limit))
        self.assertEqual(rf.own_cost(up, limit), err.cost(up))
        err.low = 100 - maze.LANE
        self.assertEqual(rf.own_cost(up, limit) + rf.OVER, err.cost(up))
        ways = rf.draw(err, set(), [], None)
        self.assertTrue(ways)
        self.assertTrue(all(min(y for s in segs for y, _ in s) >= err.low for segs, _ in ways))
        self.assertEqual([(40, 60, 140, 240)], err.others)          # the wall over it is gone again
        # no way under it: over the code, as any other wire
        err.others = [(40, 60, 400, 240)]
        self.assertTrue(rf.draw(err, set(), [], None))

    def test_an_object_is_passed_closely_only_where_the_wire_starts(self):
        """The class wire that started 3 px left of a constant ran on 1 px under it (2026-12-22)."""
        box = (158, 16, 220, 219)
        pts = maze.route((171, 4), (199, 327), [box], [], limit=(8, 8, 400, 400), edges=(0,))
        self.assertTrue(pts)
        rows = [p[0] for p, q in zip(pts, pts[1:]) if p[0] == q[0] and min(p[1], q[1]) < box[3] and max(p[1], q[1]) > box[1] + 20]
        self.assertTrue(rows)
        self.assertTrue(all(y <= box[0] - maze.MARGIN or y >= box[2] + maze.MARGIN for y in rows), rows)

    def test_an_object_right_behind_the_node_is_no_hole(self):
        """`Accounts File` ran behind a whole For Loop, in at its left edge and out at its right (2026-12-22): the
        stub out of its node ended inside the loop's margin, and the loop was no wall at all then."""
        node, loop = (198, 124, 215, 216), (34, 220, 221, 558)
        for box in (node, node[:3] + (217,)):                       # the stub ends on the margin's edge, and in it
            pts = maze.route((206, box[3] - 38), (206, 657), [loop], [box], cross=rf.CROSS, back=rf.BACK)
            self.assertTrue(pts)
            self.assertFalse(rf.lw._hit(pts, [loop], 0), pts)
            self.assertLess(pts[1][1], loop[1])
        # and the same on the way in
        pts = maze.route((206, 100), (206, 600), [(34, 200, 221, 588)], [(190, 592, 222, 624)])
        self.assertTrue(pts)
        self.assertFalse(rf.lw._hit(pts, [(34, 200, 221, 588)], 0), pts)
        # a structure another branch ends on, close behind a constant: `User Input` ran behind the first Case to the second
        first, second, constant = (44, 520, 201, 720), (44, 750, 200, 950), (116, 476, 132, 508)
        pts = maze.route((124, 492), (124, 754), [], [first, second, constant], wide={first, second})
        self.assertTrue(pts)
        self.assertFalse(rf.lw._hit(pts, [first], 0), pts)

    def test_a_crossing_beside_a_terminal_costs_more(self):
        """The queue came up 4 px before `Send ATM Command`, across its four other inputs: they looked
        unconnected (the ATM main VI, 2026-12-22)."""
        data = [((100, 0), (100, 208))]                             # into a node at x 200, 8 px inside it
        near, off = [((140, 196), (60, 196))], [((140, 150), (60, 150))]
        self.assertEqual(rf.CROSS, rf.meet_cost(off, data, {(100, 208)}))
        self.assertEqual(rf.CROSS + maze.COVER, rf.meet_cost(near, data, {(100, 208)}))
        self.assertEqual(rf.CROSS + maze.COVER, rf.meet_cost(data, near, (), [(100, 208)]))     # seen from the other
        self.assertEqual(rf.CROSS, rf.meet_cost(near, data))
        # the router goes across further off, where it has the choice
        node = [(50, 200, 130, 232)]

        def column(pins):
            pts = maze.route((160, 20), (60, 208), [], node, lines=data, cross=rf.CROSS, back=rf.BACK, pins=pins)
            return next(p[1] for p, q in zip(pts, pts[1:]) if p[1] == q[1] and min(p[0], q[0]) < 100 < max(p[0], q[0]))
        self.assertLessEqual(column({(100, 0), (100, 208)}), 208 - maze.PIN)

    def test_no_way_leads_through_the_node(self):
        """With the crossings dear, the queue came up THROUGH `Send ATM Command` to its pin (2026-12-22)."""
        node = (203, 414, 235, 446)
        data = [((y, 373), (y, 417)) for y in (213, 219, 225, 231)]
        segs = maze.route_tree((207, 4), [(207, 539), (206, 417)], [], [node], lines=data, limit=(8, 8, 291, 536),
                               cross=rf.CROSS, back=rf.BACK, pins={b for _, b in data})
        self.assertTrue(segs)
        inside = [s for s in segs for y, x in s if node[0] < y < node[2] and node[1] < x < node[3] and (y, x) != (206, 417)]
        self.assertEqual([], inside)
        self.assertFalse([s for s in segs for d in data if rf._across(*s, *d)], segs)      # and across none of the inputs

    def test_a_search_that_met_no_edge_is_not_repeated_wider(self):
        calls, inner = [], maze._route

        def counted(*a, **k):
            calls.append(inner(*a, **k))
            return calls[-1]
        maze._route = counted
        try:
            shut = [(60, 40, 64, 160), (136, 40, 140, 160), (60, 156, 140, 160), (60, 40, 140, 44)]
            self.assertIsNone(maze.route((100, 70), (100, 300), shut))
        finally:
            maze._route = inner
        self.assertEqual([False], calls)

    def test_what_a_wire_costs(self):
        straight, step = [((10, 0), (10, 50))], [((10, 0), (10, 20)), ((10, 20), (30, 20)), ((30, 20), (30, 50))]
        self.assertEqual(50, rf.shape_cost(straight))
        self.assertEqual(70 + 2 * rf.BEND, rf.shape_cost(step))
        self.assertEqual(50 + rf.BACK, rf.shape_cost([((10, 50), (10, 0))]))
        self.assertEqual(rf.CROSS, rf.meet_cost(straight, [((0, 25), (20, 25))]))
        self.assertEqual(0, rf.meet_cost(straight, [((10, 50), (20, 50))]))      # they only touch


if __name__ == "__main__":
    # the class by name: the server's resident worker runs a script through exec
    suite = unittest.TestLoader().loadTestsFromTestCase(Refine)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
