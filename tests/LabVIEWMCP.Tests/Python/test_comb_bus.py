# -*- coding: utf-8 -*-
"""The comb-with-bus tree of lvbd_tree_route.py: one spine for the sinks alone on their rows, a
short bus with taps for sinks sharing a row (docs/diagram-layout.md section 7w).

    python test_comb_bus.py <repo root>

Run by CombBusTests through the bundled interpreter. The fixture in Fixtures/layout/comb-bus is
REAL: Build ATM Message.vi (ATM) as lvai_layout_diagram left it on 2026-12-02 with the wire router
off. Its Amount feeds Round To Nearest, Equal? and two Format Into Strings on one row. The plain
comb refuses a shared row, so the bus ran under the error rail, and Round and Equal? each rose
from it on a riser of its own across the rail (the user's review of 2026-12-02).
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
import lvbd_fanout_audit as audit  # noqa: E402
import wire_route  # noqa: E402

VI = os.path.join(REPO, "tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "comb-bus", "Build ATM Message.vi")


def amount_tree(comb_bus):
    """The segments of Amount's tree after the tree pass, relative to Amount, and the rows of its
    sinks."""
    rd = bw.readrsrc()
    with tempfile.TemporaryDirectory() as tmp:
        subprocess.run([sys.executable, "-I", rd, "-x", "-i", VI, "-m", os.path.join(tmp, "x.xml")],
                       capture_output=True, check=True, cwd=os.path.dirname(os.path.dirname(rd)))
        root = ET.parse(glob.glob(os.path.join(tmp, "*_BDHb.xml"))[0]).getroot()
    geo = wire_route.Geometry(root)
    hot = wire_route.Hotpoints(os.path.join(REPO, "scripts", "aixml-pylabview", "parts"))
    if not comb_bus:
        os.environ["LVBD_NO_COMB_BUS"] = "1"
    try:
        tables, _ = fr.trees(root, geo, hot, set())
    finally:
        os.environ.pop("LVBD_NO_COMB_BUS", None)
    for sig in root.iter("SL__arrayElement"):
        tl = sig.find("termList")
        if sig.get("class") != "signal" or tl is None or len(tl) != 5:
            continue
        table = tables.get(sig.get("uid")) or sig.findtext("compressedWireTable").strip()
        segs, _, ends = audit.tree_points(table)
        return segs, sorted({dy for dy, _ in ends if (dy, _) != (0, 0)})
    raise AssertionError("no wire with five ends - Amount's - in the fixture")


class CombBus(unittest.TestCase):
    def test_amount_rises_once_for_round_and_equal(self):
        old, rows = amount_tree(comb_bus=False)
        new, _ = amount_tree(comb_bus=True)
        lowest = lambda segs: max(max(a[0], b[0]) for a, b in segs)
        risers = lambda segs: len({a[1] for a, b in segs if a[1] == b[1] and min(a[0], b[0]) < 0})
        print("Amount's tree reaches %d px under Amount without the shape, %d with it; risers %d -> %d"
              % (lowest(old), lowest(new), risers(old), risers(new)), file=sys.stderr)
        # the negative control: Round and Equal? each had a riser of its own from the trunk under
        # the rail; with the shape one spine reaches both, and the bus stays under the formats
        self.assertGreater(risers(old), 1)
        self.assertEqual(risers(new), 1)
        self.assertLessEqual(lowest(new), max(rows) + 12)


if __name__ == "__main__":
    suite = unittest.TestLoader().loadTestsFromTestCase(CombBus)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
