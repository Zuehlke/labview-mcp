# -*- coding: utf-8 -*-
"""lvbd_tree_route.py and the `trees` pass of lvbd_fan_route.py - our own geometry for fan-out
wires (docs/diagram-layout.md section 7d).

    python test_tree_route.py <repo root>

Run by TreeRouteTests through the bundled interpreter. The fixtures in Fixtures/layout/tree-route
are REAL: Oven Main.vi and Mixer Main.vi as lvai_layout_diagram left them on 2026-11-27, each with
the `Limits` cluster wire LabVIEW's Clean Up Wire drew with branches running 42-49 px on past the
error rail (the user's review of 2026-12-01). Rewritten by the router, both loaded with no
"Wiring insanity" in LabVIEW's log and stayed executable (measured 2026-12-01, section 7d).
"""
import glob
import os
import subprocess
import sys
import tempfile
import unittest

REPO = sys.argv.pop(1) if len(sys.argv) > 1 else os.getcwd()
sys.path.insert(0, os.path.join(REPO, "scripts"))
sys.path.insert(0, os.path.join(REPO, "scripts", "aixml-pylabview"))
import lvbd_backward_wires as bw  # noqa: E402
import lvbd_fanout_audit as audit  # noqa: E402
import lvbd_tree_route as tr  # noqa: E402
import wire_tree as wt  # noqa: E402

FIXTURES = os.path.join(REPO, "tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "tree-route")


def heap_of(vi, tmp):
    subprocess.run([sys.executable, "-I", bw.readrsrc(), "-x", "-i", vi, "-m", os.path.join(tmp, "x.xml")],
                   capture_output=True, check=True)
    return glob.glob(os.path.join(tmp, "*_BDHb.xml"))[0]


def tables(heap):
    import xml.etree.ElementTree as ET
    out = {}
    for s in ET.parse(heap).getroot().iter("SL__arrayElement"):
        if s.get("class") == "signal" and s.findtext("compressedWireTable"):
            out[s.get("uid")] = s.findtext("compressedWireTable").strip()
    return out


class Encoder(unittest.TestCase):
    def test_a_comb_is_written_as_wire_tree_writes_it(self):
        for sinks, xs in (([(-20, 100), (15, 140), (40, 200)], 50),
                          ([(16, 80), (32, 80)], 40),
                          ([(-30, 60), (-10, 90), (12, 70), (50, 120)], 30)):
            self.assertEqual(tr.encode(tr.comb(sinks, xs), sinks), wt.encode(sinks, xs), sinks)

    def test_a_bus_walks_back_to_its_sinks(self):
        sinks = [(16, 80), (16, 180), (16, 260)]
        for y in (0, -14, 30):
            table = tr.encode(tr.bus(sinks, y, [x - 8 for _, x in sinks]), sinks)
            self.assertIsNotNone(table, y)
            self.assertEqual(sorted(wt.walk(table)), sorted(sinks))

    def test_several_taps_are_read_as_gaps_after_the_first(self):
        # a straight wire south through three indicators to a fourth: taps stored 00 00 00 are
        # joints 0, 1, 2 (LabVIEW's Wire.Joints: Bends with Flags 1 at y 51, 100, 149)
        table = "05030000000402020233313131"
        self.assertEqual(wt.parse(table)[4], [0, 1, 2])
        self.assertEqual(wt.walk(table), [(51, 0), (100, 0), (149, 0), (198, 0)])

    def test_a_tap_past_the_last_joint_leaves_the_lengths_unread(self):
        # one bend, then the unstored last segment to the sink: n-2 lengths
        self.assertIsNone(wt.parse("0301010400" + "04")[2])

    def test_a_sink_on_the_trunk_is_refused(self):
        # the trunk at the middle sink's own height would run through it: no tree of leaves
        sinks = [(0, 80), (0, 180), (20, 260)]
        self.assertIsNone(tr.encode(tr.bus(sinks, 0, [x - 8 for _, x in sinks]), sinks))

    def test_a_cycle_is_refused(self):
        segs = [((0, 0), (0, 20)), ((0, 20), (10, 20)), ((10, 20), (10, 40)), ((0, 20), (0, 40)),
                ((0, 40), (10, 40)), ((10, 40), (10, 60)), ((0, 40), (0, 60))]
        self.assertIsNone(tr.encode(segs, [(10, 60), (0, 60)]))


class ThroughAnObject(unittest.TestCase):
    """lvbd_fan_route.crosses: a stored two-ended route that runs through an object is rerouted
    even when it is not long (Main.vi's Error frame, 2026-12-01)."""

    def test_a_route_through_a_box_is_seen_and_one_beside_it_is_not(self):
        import lvbd_fan_route as fr
        box = (20, 40, 60, 80)                                  # t, l, b, r

        def blocked(a, b):
            (y1, x1), (y2, x2) = a, b
            t, l, bb, r = box
            return t < max(y1, y2) and min(y1, y2) < bb and l < max(x1, x2) and min(x1, x2) < r
        # east 60, down 70, east into the sink: the vertical at x 60 runs through the box
        through = fr._segments("040800003C" + "46")             # lengths in hex: 60, 70
        self.assertTrue(fr.crosses(through, (0, 0), (70, 120), blocked))
        # east 100, down 70, east: the vertical at x 100 passes right of it
        beside = fr._segments("0408000064" + "46")
        self.assertFalse(fr.crosses(beside, (0, 0), (70, 120), blocked))


class OnAnotherWire(unittest.TestCase):
    """lvbd_fan_route.along: a segment laid ON another wire is refused, a crossing is not."""

    def test_parallel_runs_are_caught_and_crossings_pass(self):
        import lvbd_fan_route as fr
        lines = {"rail": [((100, 0), (100, 400))]}             # an error wire along y = 100
        self.assertTrue(fr.along((103, 50), (103, 200), lines, "me"))          # 3 px off, 150 px
        self.assertFalse(fr.along((110, 50), (110, 200), lines, "me"))         # 10 px off
        self.assertFalse(fr.along((50, 120), (150, 120), lines, "me"))         # crosses it
        self.assertFalse(fr.along((100, 50), (100, 200), lines, "rail"))       # its own run
        # an EXISTING route counts as laid on the wire only when it lies on it over a long run
        self.assertTrue(fr.along((101, 50), (101, 200), lines, "me", tol=fr.ON_WIRE, run=fr.ON_WIRE_RUN))
        self.assertFalse(fr.along((101, 50), (101, 60), lines, "me", tol=fr.ON_WIRE, run=fr.ON_WIRE_RUN))
        self.assertFalse(fr.along((104, 50), (104, 200), lines, "me", tol=fr.ON_WIRE, run=fr.ON_WIRE_RUN))


class OnLabVIEWsOwnFiles(unittest.TestCase):
    def run_route(self, name):
        tmp = tempfile.mkdtemp()
        heap = heap_of(os.path.join(FIXTURES, name), tmp)
        before = tables(heap)
        run = subprocess.run([sys.executable, "-I", os.path.join(REPO, "scripts", "lvbd_fan_route.py"), heap],
                             capture_output=True, text=True)
        self.assertEqual(run.returncode, 0, run.stderr + run.stdout)
        return before, tables(heap), run.stdout

    def test_every_rewritten_tree_reaches_the_same_ends_to_the_pixel(self):
        for name in ("Oven Main.vi", "Mixer Main.vi"):
            before, after, out = self.run_route(name)
            changed = [u for u in after if after[u] != before[u] and wt.parse(before[u])]
            self.assertTrue(changed, out)
            for u in changed:
                # the same ends; their walk ORDER may differ - LabVIEW's save kept 64 of 64 such
                # tables on ATM_20261118_kalt2, 20 reordered (docs/diagram-layout.md 7d)
                self.assertEqual(sorted(wt.walk(after[u])), sorted(wt.walk(before[u])), (name, u))

    def test_the_stub_past_the_rail_is_gone(self):
        for name in ("Oven Main.vi", "Mixer Main.vi"):
            before, after, _ = self.run_route(name)

            def worst(ts):
                found = [audit.tree_points(t) for t in ts.values()]
                return max(self.overshoot(f) for f in found if f)
            self.assertGreaterEqual(worst(before), 40, name)       # LabVIEW's, 42-49 px
            self.assertLess(worst(after), 40, name)

    @staticmethod
    def overshoot(found):
        segs, _, ends = found
        ys = [p[0] for p in ends]
        return max(max(min(ys) - y, y - max(ys), 0) for s in segs for y in (s[0][0], s[1][0]))

    def test_a_second_run_changes_nothing(self):
        tmp = tempfile.mkdtemp()
        heap = heap_of(os.path.join(FIXTURES, "Oven Main.vi"), tmp)
        script = os.path.join(REPO, "scripts", "lvbd_fan_route.py")
        subprocess.run([sys.executable, "-I", script, heap], capture_output=True, check=True)
        once = tables(heap)
        run = subprocess.run([sys.executable, "-I", script, heap], capture_output=True, text=True, check=True)
        self.assertEqual(tables(heap), once)
        self.assertIn("trees 0", run.stdout)


class AlongAStructure(unittest.TestCase):
    """A run alongside a structure's border (docs/diagram-layout.md 7am). Producer Consumer.vi is
    the VI lvai_generate_vi wrote on 2026-12-04: the queue's comb into both loops stood 3 px
    beside their left borders. Find Account.vi is ATM's, laid out without the rule: its Accounts
    tree runs 3 px under the For Loop, and the only tree off the border is 108 px longer."""

    QUEUE, ACCOUNTS = "20638", "20394"
    run_route = OnLabVIEWsOwnFiles.run_route

    @staticmethod
    def arms(table):
        segs, _, ends = audit.tree_points(table)
        return sorted(abs(a[1] - b[1]) for a, b in segs if a[0] == b[0] and b in ends and a != (0, 0))

    def test_the_spine_into_two_loops_stands_off_their_borders(self):
        before, after, out = self.run_route("Producer Consumer.vi")
        self.assertEqual(self.arms(before[self.QUEUE]), [7, 7])
        self.assertGreaterEqual(min(self.arms(after[self.QUEUE])), tr.STRUCT_CLEAR + 4, out)
        self.assertEqual(sorted(wt.walk(after[self.QUEUE])), sorted(wt.walk(before[self.QUEUE])))
        self.assertIn("off-the-border", out)

    def test_a_tree_off_the_border_that_costs_too_much_is_not_taken(self):
        before, after, out = self.run_route("Find Account.vi")
        self.assertEqual(after[self.ACCOUNTS], before[self.ACCOUNTS], out)

    def test_a_second_run_leaves_the_spine_where_it_is(self):
        tmp = tempfile.mkdtemp()
        heap = heap_of(os.path.join(FIXTURES, "Producer Consumer.vi"), tmp)
        script = os.path.join(REPO, "scripts", "lvbd_fan_route.py")
        subprocess.run([sys.executable, "-I", script, heap], capture_output=True, check=True)
        once = tables(heap)
        subprocess.run([sys.executable, "-I", script, heap], capture_output=True, check=True)
        self.assertEqual(tables(heap)[self.QUEUE], once[self.QUEUE])

    def test_beside_sees_a_run_along_a_border_and_not_the_arm_into_it(self):
        loop = (40, 100, 200, 400)                               # t, l, b, r
        own = {(50, 104): {0}}
        spine = [((0, 0), (0, 97)), ((0, 97), (50, 97)), ((50, 97), (50, 104))]
        self.assertTrue(tr.beside(spine, (0, 0), [loop], [0], own))
        off = [((0, 0), (0, 88)), ((0, 88), (50, 88)), ((50, 88), (50, 104))]
        self.assertFalse(tr.beside(off, (0, 0), [loop], [0], own))
        under = [((0, 0), (0, 20)), ((0, 20), (205, 20)), ((205, 20), (205, 450))]
        self.assertTrue(tr.beside(under, (0, 0), [loop], [0], {}))


if __name__ == "__main__":
    # the classes by name, not unittest.main(): the server's resident worker (worker.py) runs a
    # script through exec, so sys.modules["__main__"] is the WORKER and main() finds no tests -
    # TreeRouteTests answered "Ran 0 tests" through it (2026-12-01)
    loader = unittest.TestLoader()
    suite = unittest.TestSuite(loader.loadTestsFromTestCase(c)
                               for c in (Encoder, ThroughAnObject, OnAnotherWire, OnLabVIEWsOwnFiles,
                                        AlongAStructure))
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
