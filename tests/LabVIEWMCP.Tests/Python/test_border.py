# -*- coding: utf-8 -*-
"""The detour pass of lvbd_fan_route.py keeps wires off the bottom border of their frame
(docs/diagram-layout.md section 7u).

    python test_border.py <repo root>

Run by BorderTests through the bundled interpreter. The fixture in Fixtures/layout/border is REAL:
Automatic Teller Machine (ATM).vi as lvai_layout_diagram left it on 2026-12-02 (commit 06607a3a).
In the producer's event frame the queue and error wires from the left ports dropped beside the
Event Data Node and ran 450 px along the event structure's bottom into Enqueue Element (the
user's review of 2026-12-02).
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
import xml.etree.ElementTree as ET  # noqa: E402
import lvbd_backward_wires as bw  # noqa: E402
import lvbd_fan_route as fr  # noqa: E402
import wire_route  # noqa: E402

VI = os.path.join(REPO, "tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "border", "Automatic Teller Machine (ATM).vi")


def longest_border_run(border):
    """The longest run along a frame's bottom of a wire from a frame's LEFT PORT, after the detour
    pass. Wires between two nodes standing on the frame's rail run straight along it whatever
    the router does: room under the rail is the planner's (Insets, 7u)."""
    rd = bw.readrsrc()
    with tempfile.TemporaryDirectory() as tmp:
        subprocess.run([sys.executable, "-I", rd, "-x", "-i", VI, "-m", os.path.join(tmp, "x.xml")],
                       capture_output=True, check=True, cwd=os.path.dirname(os.path.dirname(rd)))
        root = ET.parse(glob.glob(os.path.join(tmp, "*_BDHb.xml"))[0]).getroot()
    geo = wire_route.Geometry(root)
    hot = wire_route.Hotpoints(os.path.join(REPO, "scripts", "aixml-pylabview", "parts"))
    os.environ["LVBD_NO_SPREAD"] = "1"
    if not border:
        os.environ["LVBD_NO_BORDER"] = "1"
    try:
        tables = fr.detours(root, geo, hot, set())
    finally:
        os.environ.pop("LVBD_NO_SPREAD", None)
        os.environ.pop("LVBD_NO_BORDER", None)
    parent = {c: p for p in root.iter() for c in p}
    worst = 0
    for diag in root.iter():
        if diag.get("class") != "diag" or diag.find("signalList") is None:
            continue
        bottom = fr.frame_bottom(diag, parent, fr.diag_objects(diag))
        if bottom is None:
            continue
        for sig in diag.find("signalList"):
            tl = sig.find("termList")
            if tl is None or len(tl) != 2:
                continue
            ends = [geo.rect(x.get("uid")) for x in tl]
            table = tables.get(sig.get("uid")) or (sig.findtext("compressedWireTable") or "").strip()
            segs = fr._segments(table) if table else None
            if None in ends or not segs or not ends[0][3].startswith("inner:"):
                continue
            pts = fr._path(segs, hot.of(*ends[0]), hot.of(*ends[1]))
            run = sum(abs(b[1] - a[1]) for a, b in zip(pts, pts[1:])
                      if a[0] == b[0] and bottom - a[0] < fr.BORDER)
            worst = max(worst, run)
    return worst


class Border(unittest.TestCase):
    def test_no_wire_runs_along_a_frame_bottom(self):
        before = longest_border_run(border=False)
        after = longest_border_run(border=True)
        print("longest run along a frame's bottom: %d px without the rule, %d with it" % (before, after),
              file=sys.stderr)
        # the negative control: the producer's error wire ran 450 px along the event frame's bottom
        self.assertGreaterEqual(before, 400)
        self.assertLessEqual(after, 3 * fr.BORDER_RUN)


if __name__ == "__main__":
    suite = unittest.TestLoader().loadTestsFromTestCase(Border)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
