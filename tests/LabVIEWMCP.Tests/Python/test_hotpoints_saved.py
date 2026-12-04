# -*- coding: utf-8 -*-
"""wire_route's hotpoint model against the wire tables LabVIEW itself saved
(docs/diagram-layout.md section 8h).

    python test_hotpoints_saved.py <repo root>

Run by HotpointsSavedTests through the bundled interpreter. The fixtures in
Fixtures/layout/hotpoints are REAL: six VIs of the ATM build, laid out by the file route and then
loaded and SAVED by LabVIEW 2026 on 2026-12-04, so every table in them is LabVIEW's own. Before
the fix the model missed their ends in five ways, and LabVIEW redrew the wires the route had
written there:

- Deposit Amount: Bundle By Name's cluster INPUT, 8 px left of the DCO it shares with the output;
- Deposit: a flat sequence's tunnels, hundreds of px off without the sequence's own top-left;
- Error Reported, Get Module Execution Status: a typedef constant's output, the middle of the
  control inside it (right of centre in one, left in the other);
- Get Sync Refnums: a numeric and a boolean constant with a visible label, 14 and 8 px lower;
- Test Find Account: an array constant 80 px tall, its output half way down.

Increment.vi is of the second project measured (an Actor Framework build, 8i): a path constant
with its label to the LEFT, whose output is the middle of the value box and not 10 px from the
right edge - 95 px apart there.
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
import wire_tree  # noqa: E402

FIXTURES = os.path.join(REPO, "tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "hotpoints")
HOT = wire_route.Hotpoints(os.path.join(REPO, "scripts", "aixml-pylabview", "parts"))


def heap(name):
    rd = bw.readrsrc()
    with tempfile.TemporaryDirectory() as tmp:
        subprocess.run([sys.executable, "-I", rd, "-x", "-i", os.path.join(FIXTURES, name), "-m", os.path.join(tmp, "x.xml")],
                       capture_output=True, check=True, cwd=os.path.dirname(os.path.dirname(rd)))
        return ET.parse(glob.glob(os.path.join(tmp, "*_BDHb.xml"))[0]).getroot()


def disagreements(name):
    """(wires compared, [what differs]) - a tree by every end's offset from its source, a
    two-ended wire by the offset across its last segment (the one its table fixes)."""
    root = heap(name)
    geo = wire_route.Geometry(root)
    seen, bad = 0, []
    for s in root.iter("SL__arrayElement"):
        tl = s.find("termList")
        tab = (s.findtext("compressedWireTable") or "").strip()
        if s.get("class") != "signal" or tl is None or len(tl) < 2 or not tab:
            continue
        ends = [geo.rect(x.get("uid")) for x in tl]
        if None in ends:
            bad.append("uid %s: an end not located" % s.get("uid"))
            continue
        hp = [HOT.of(*e) for e in ends]
        seen += 1
        if len(tl) == 2:
            segs = fr._segments(tab)
            axis = 0 if segs[-1][0][0] == 0 else 1
            table = sum(d[axis] * n for d, n in segs if n is not None)
            model = hp[1][axis] - hp[0][axis]
        else:
            table = sorted(wire_tree.walk(tab))
            model = sorted((h[0] - hp[0][0], h[1] - hp[0][1]) for h in hp[1:])
        if table != model:
            bad.append("uid %s (%s): LabVIEW %s, model %s" % (s.get("uid"), " -> ".join(e[3] for e in ends), table, model))
    return seen, bad


class SavedTables(unittest.TestCase):
    def check(self, name, at_least):
        seen, bad = disagreements(name)
        self.assertGreaterEqual(seen, at_least)
        self.assertEqual([], bad)

    def test_bundle_by_name_cluster_input(self):
        self.check("Deposit Amount.vi", 5)

    def test_flat_sequence_tunnels(self):
        self.check("Deposit.vi", 20)

    def test_typedef_constant_right_of_centre(self):
        self.check("Error Reported.vi", 5)

    def test_typedef_constant_left_of_centre(self):
        self.check("Get Module Execution Status.vi", 5)

    def test_labelled_numeric_and_boolean_constants(self):
        self.check("Get Sync Refnums.vi", 5)

    def test_tall_array_constant(self):
        self.check("Test Find Account.vi", 20)

    def test_path_constant_with_its_label_beside_it(self):
        self.check("Increment.vi", 5)


if __name__ == "__main__":
    suite = unittest.TestLoader().loadTestsFromTestCase(SavedTables)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
