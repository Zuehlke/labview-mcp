# -*- coding: utf-8 -*-
"""The spread step of lvbd_fan_route.py: two two-ended wires that run closer than 12 px side by
side AND cross are rerouted together (docs/diagram-layout.md section 7r).

    python test_spread.py <repo root>

Run by SpreadTests through the bundled interpreter. The fixtures in Fixtures/layout/spread are
REAL, as lvai_layout_diagram left them on 2026-12-01 with the step switched off
(LVBD_NO_SPREAD=1): DQMH's Error Reported, already with the planner's lanes, whose Broadcast error
out runs 8 px under the error rail across the Error frame (the user's review of 2026-12-01),
and Destroy Request Events, whose nine error wires step into Merge Errors 10 px apart - a
staircase that keeps its order, which the step must leave alone.
"""
import glob
import os
import random
import subprocess
import sys
import tempfile
import unittest

REPO = sys.argv.pop(1) if len(sys.argv) > 1 else os.getcwd()
sys.path.insert(0, os.path.join(REPO, "scripts"))
sys.path.insert(0, os.path.join(REPO, "scripts", "aixml-pylabview"))
import xml.etree.ElementTree as ET  # noqa: E402
import lvbd_backward_wires as bw  # noqa: E402
import lvbd_fan_route as fr  # noqa: E402
import wire_route  # noqa: E402

FIXTURES = os.path.join(REPO, "tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "spread")


def heap_of(vi, tmp):
    rd = bw.readrsrc()
    subprocess.run([sys.executable, "-I", rd, "-x", "-i", vi, "-m", os.path.join(tmp, "x.xml")],
                   capture_output=True, check=True, cwd=os.path.dirname(os.path.dirname(rd)))
    return glob.glob(os.path.join(tmp, "*_BDHb.xml"))[0]


def worst_pair(vi, spread):
    """The longest close run between two crossing two-ended wires, after the detour pass with or
    without the spread step, and the uids the pass rewrote for being beside a wire."""
    with tempfile.TemporaryDirectory() as tmp:
        root = ET.parse(heap_of(vi, tmp)).getroot()
    geo = wire_route.Geometry(root)
    hot = wire_route.Hotpoints(os.path.join(REPO, "scripts", "aixml-pylabview", "parts"))
    if spread:
        os.environ.pop("LVBD_NO_SPREAD", None)
    else:
        os.environ["LVBD_NO_SPREAD"] = "1"
    fr.WHY.clear()
    tables = fr.detours(root, geo, hot, set())
    os.environ.pop("LVBD_NO_SPREAD", None)
    worst = 0
    for diag in root.iter():
        if diag.get("class") != "diag" or diag.find("signalList") is None:
            continue
        lines = fr.wire_lines(diag, geo, hot)
        two = {}
        for sig in diag.find("signalList"):
            uid, tl = sig.get("uid"), sig.find("termList")
            if tl is None or len(tl) != 2 or uid not in lines:
                continue
            table = tables.get(uid) or sig.findtext("compressedWireTable").strip()
            ends = [geo.rect(x.get("uid")) for x in tl]
            pts = fr._path(fr._segments(table), hot.of(*ends[0]), hot.of(*ends[1]))
            two[uid] = pts
            lines[uid] = list(zip(pts, pts[1:]))
        for a in two:
            for b in two:
                if a < b and fr._cross(two[a], two[b]):
                    worst = max(worst, fr.close_run(two[a], {b: lines[b]}, set()))
    return worst, fr.WHY["beside a wire"]


class Spread(unittest.TestCase):
    def test_the_error_rail_and_broadcast_error_part(self):
        vi = os.path.join(FIXTURES, "Error Reported.vi")
        before, _ = worst_pair(vi, spread=False)
        after, moved = worst_pair(vi, spread=True)
        print("Error Reported: worst close run %d px without the step, %d with it, %d wires moved"
              % (before, after, moved), file=sys.stderr)
        # the negative control: without the step the pair runs side by side over 500 px and more
        self.assertGreaterEqual(before, 500)
        # what is left is where both enter Merge Errors, at inputs 8 px apart
        self.assertLessEqual(after, 40)
        self.assertEqual(moved, 2)

    def test_a_staircase_into_merge_errors_stays(self):
        vi = os.path.join(FIXTURES, "Destroy Request Events.vi")
        _, moved = worst_pair(vi, spread=True)
        self.assertEqual(moved, 0)

    def test_what_is_looked_up_once_a_line_answers_as_a_look_at_everything(self):
        """line_test and close_run_of are the fast forms (2026-12-23) of a look at every box and every wire."""
        r = random.Random(20261223)
        m = fr.MARGIN

        def seg():
            y, x = r.randrange(0, 320), r.randrange(0, 560)
            return ((y, x), (y, x + r.randrange(-120, 120))) if r.random() < .5 else ((y, x), (y + r.randrange(-90, 90), x))
        hit = 0
        for _ in range(60):
            boxes = [(t, l, t + r.randrange(4, 90), l + r.randrange(4, 130))
                     for t, l in ((r.randrange(0, 300), r.randrange(0, 500)) for _ in range(6))]
            lines = {i: [seg() for _ in range(3)] for i in range(8)}
            ix = fr.seg_index(lines, 0)
            blocked = fr.line_test(boxes, ix)
            beside = fr.level_and_upright(lines, {0})
            for _ in range(60):
                (y1, x1), (y2, x2) = seg()
                lx, hx, ly, hy = min(x1, x2), max(x1, x2), min(y1, y2), max(y1, y2)
                want = (any(t - m < hy and ly < b + m and l - m < hx and lx < q + m for t, l, b, q in boxes)
                        or fr.along_ix((y1, x1), (y2, x2), ix))
                self.assertEqual(want, blocked(x1, y1, x2, y2), (x1, y1, x2, y2))
                hit += want
                pts = [(y1, x1), (y1, x2 + 30), (y2 + 40, x2 + 30)]
                self.assertEqual(fr.close_run(pts, lines, {0}), fr.close_run_of(pts, *beside), pts)
        self.assertTrue(600 < hit < 3000, hit)              # both answers, often


if __name__ == "__main__":
    # loaded by hand, as test_tree_route.py: unittest.main() under the bundled interpreter found
    # no tests
    suite = unittest.TestLoader().loadTestsFromTestCase(Spread)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
