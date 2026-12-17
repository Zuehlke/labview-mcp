"""The reference fan of lvbd_fan_route.py (docs/diagram-layout.md 8x) on the ATM's main VI of
2026-12-17, as the layout writes it: seven control references in one column into a Bundle By Name,
the first one into the start subVI too. Run: python -I test_reference_fan.py <repo root>"""
import gzip
import os
import sys
import unittest
import xml.etree.ElementTree as ET

ROOT = sys.argv.pop(1)
sys.path[:0] = [os.path.join(ROOT, "scripts"), os.path.join(ROOT, "scripts", "aixml-pylabview")]
import lvbd_fan_route as fan  # noqa: E402
import wire_route  # noqa: E402

HEAP = os.path.join(ROOT, "tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "reference-fan", "atm9-main_BDHb.xml.gz")


def lines(table, ends):
    if len(ends) > 2:
        return fan.tree_lines(table, ends)
    p = fan._path(fan._segments(table), ends[0], ends[1])
    return list(zip(p, p[1:]))


class ReferenceFan(unittest.TestCase):
    def setUp(self):
        self.root = ET.fromstring(gzip.open(HEAP).read())
        self.geo = wire_route.Geometry(self.root)
        self.hot = wire_route.Hotpoints(os.path.join(ROOT, "scripts", "aixml-pylabview", "parts"))
        self.tables = fan.reference_fans(self.root, self.geo, self.hot)
        self.drawn = {}
        for s in self.root.iter("SL__arrayElement"):
            if s.get("class") == "signal" and s.get("uid") in self.tables:
                rects = [self.geo.rect(x.get("uid")) for x in s.find("termList")]
                self.drawn[s.get("uid")] = (rects, lines(self.tables[s.get("uid")], [self.hot.of(*r) for r in rects]))

    def test_every_reference_gets_a_lane(self):
        self.assertEqual(7, len(self.tables))

    def test_no_two_cross(self):
        pts = [[a for a, _ in d] + [d[-1][1]] for rects, d in self.drawn.values() if len(rects) == 2]
        self.assertEqual(6, len(pts))
        for i, a in enumerate(pts):
            for b in pts[i + 1:]:
                self.assertFalse(fan._cross(a, b), (a, b))

    def test_no_vertical_stands_in_the_bundle(self):
        left = min(r[0][1] for rects, _ in self.drawn.values() for r in rects if "nMux" in (r[3] or ""))
        for _, d in self.drawn.values():
            for a, b in d:
                if a[1] == b[1] and a[0] != b[0]:
                    self.assertLess(a[1], left)


if __name__ == "__main__":
    # loaded by hand, as test_spread.py: unittest.main() finds no tests under the bundled interpreter
    suite = unittest.TestLoader().loadTestsFromTestCase(ReferenceFan)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
