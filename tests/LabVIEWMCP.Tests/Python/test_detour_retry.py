# -*- coding: utf-8 -*-
"""The detour pass of lvbd_fan_route.py routes a diagram's wires a second time when a wire running
back found no route, with those wires first (docs/diagram-layout.md section 7t).

    python test_detour_retry.py <repo root>

Run by DetourRetryTests through the bundled interpreter. The fixture in Fixtures/layout/detour is
REAL: Test Account Manager API.vi (ATM, DQMH) as lvai_layout_diagram left it on 2026-12-02 with
the wire router off (routeFans false). In its request frames three wires run from a column of
terminals into a column of subVIs through a 30 px gap; with terminals as obstacles (7s), the
ones routed first took the middle lanes, the last found none and kept LabVIEW's route back, and
the VI fell back to NI's Clean Up.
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

VI = os.path.join(REPO, "tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "detour", "Test Account Manager API.vi")


def unrouted_back(retry):
    """Wires from a control terminal that still run back after the detour pass."""
    rd = bw.readrsrc()
    with tempfile.TemporaryDirectory() as tmp:
        subprocess.run([sys.executable, "-I", rd, "-x", "-i", VI, "-m", os.path.join(tmp, "x.xml")],
                       capture_output=True, check=True, cwd=os.path.dirname(os.path.dirname(rd)))
        root = ET.parse(glob.glob(os.path.join(tmp, "*_BDHb.xml"))[0]).getroot()
    geo = wire_route.Geometry(root)
    hot = wire_route.Hotpoints(os.path.join(REPO, "scripts", "aixml-pylabview", "parts"))
    if retry:
        os.environ.pop("LVBD_NO_RETRY", None)
    else:
        os.environ["LVBD_NO_RETRY"] = "1"
    os.environ["LVBD_NO_SPREAD"] = "1"
    try:
        tables = fr.detours(root, geo, hot, set())
    finally:
        os.environ.pop("LVBD_NO_RETRY", None)
        os.environ.pop("LVBD_NO_SPREAD", None)
    left = []
    for sig in root.iter("SL__arrayElement"):
        tl = sig.find("termList")
        if sig.get("class") != "signal" or tl is None or len(tl) != 2:
            continue
        ends = [geo.rect(x.get("uid")) for x in tl]
        if None in ends or ends[0][3] != "fPTerm":
            continue
        table = tables.get(sig.get("uid")) or sig.findtext("compressedWireTable").strip()
        segs = fr._segments(table)
        if segs and any(d == fr.W for d, _ in segs):
            left.append(sig.get("uid"))
    return left


class Retry(unittest.TestCase):
    def test_the_retry_routes_the_wire_without_a_lane(self):
        without = unrouted_back(retry=False)
        with_retry = unrouted_back(retry=True)
        print("terminal wires still running back: %d without the retry, %d with it"
              % (len(without), len(with_retry)), file=sys.stderr)
        # the negative control: in list order one wire found no lane; the retry routes it and
        # leaves none running back that was routed before. The one left in both, in another
        # frame, has a west step in LabVIEW's own table that the backward-wire count does not
        # see (its west run stays right of its source)
        self.assertLess(len(with_retry), len(without))
        self.assertTrue(set(with_retry) <= set(without), with_retry)


if __name__ == "__main__":
    suite = unittest.TestLoader().loadTestsFromTestCase(Retry)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
