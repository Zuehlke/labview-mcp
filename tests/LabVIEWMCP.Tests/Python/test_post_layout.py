# -*- coding: utf-8 -*-
"""lvbd_post_layout.py and the router's faster search (docs/diagram-layout.md section 7aa).

    python test_post_layout.py <repo root>

Run by PostLayoutTests through the bundled interpreter.
- The one process writes the heap the separate steps wrote: router, refine, then view fit, on the REAL
  Status Updated.vi (Fixtures/layout/comments), its comment resized so that the router changes
  something. --no-route leaves the comment alone (the negative control).
- seg_index/along_ix answer what along answers, and _last_true what a linear scan answers. On
  Cold_10's 82 heaps the router wrote identical tables with both (measured 2026-12-02).
"""
import contextlib
import glob
import io
import os
import random
import shutil
import subprocess
import sys
import tempfile
import unittest

REPO = sys.argv.pop(1) if len(sys.argv) > 1 else os.getcwd()
sys.path.insert(0, os.path.join(REPO, "scripts"))
sys.path.insert(0, os.path.join(REPO, "scripts", "aixml-pylabview"))
import json  # noqa: E402
import lvbd_backward_wires as bw  # noqa: E402
import lvbd_fan_route as fr  # noqa: E402
import lvbd_fit_view as fv  # noqa: E402
import lvbd_post_layout as pl  # noqa: E402
import lvbd_refine  # noqa: E402

VI = os.path.join(REPO, "tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "comments", "Status Updated.vi")
TEXT = "Send the Status Updated event to any VI Registered to listen to events from the owning Module."


def quiet(fn, *a):
    out = io.StringIO()
    with contextlib.redirect_stdout(out):
        rc = fn(*a)
    return rc, out.getvalue()


class PostLayout(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.tmp = tempfile.mkdtemp()
        rd = bw.readrsrc()
        subprocess.run([sys.executable, "-I", rd, "-x", "-i", VI, "-m", os.path.join(cls.tmp, "x.xml")],
                       capture_output=True, check=True, cwd=os.path.dirname(os.path.dirname(rd)))
        cls.heap = glob.glob(os.path.join(cls.tmp, "*_BDHb.xml"))[0]
        cls.sizes = os.path.join(cls.tmp, "comments.json")
        with open(cls.sizes, "w", encoding="utf-8") as f:
            json.dump([{"text": TEXT, "w": 340, "h": 32}], f)

    @classmethod
    def tearDownClass(cls):
        shutil.rmtree(cls.tmp, ignore_errors=True)

    def copy(self, name):
        p = os.path.join(self.tmp, name)
        shutil.copy(self.heap, p)
        return p

    def read(self, p):
        return open(p, encoding="utf-8", newline="").read()

    def test_one_process_writes_what_the_separate_steps_wrote(self):
        apart, together = self.copy("apart.xml"), self.copy("together.xml")
        rc1, out1 = quiet(fr.main, ["lvbd_fan_route.py", apart, "--comments", self.sizes])
        # the wires drawn again together, between the two (8z)
        new, stats = lvbd_refine.refine(self.read(apart))
        self.assertGreater(stats["rerouted"], 0)
        with open(apart, "w", encoding="utf-8", newline="") as f:
            f.write(new)
        rc2, out2 = quiet(fv.main, ["lvbd_fit_view.py", apart])
        rc3, out3 = quiet(pl.main, ["lvbd_post_layout.py", together, "--comments", self.sizes])
        self.assertEqual((rc1, rc2, rc3), (0, 0, 0))
        self.assertIn("comments 1", out3)
        self.assertIn("refined {", out3)
        plain = "".join(x for x in out3.splitlines(True) if not x.startswith("refined "))
        self.assertTrue(plain.startswith(out1 + out2), out3)
        self.assertRegex(out3.splitlines()[-1], r"^metrics \{")
        self.assertNotEqual(self.read(together), self.read(self.heap))
        self.assertEqual(self.read(together), self.read(apart))

    def test_no_route_leaves_the_comment_alone(self):
        p = self.copy("noroute.xml")
        rc, out = quiet(pl.main, ["lvbd_post_layout.py", p, "--no-route", "--comments", self.sizes])
        self.assertEqual(rc, 0)
        self.assertNotIn("comments ", out)
        rc2, out2 = quiet(fv.main, ["lvbd_fit_view.py", self.copy("fitonly.xml")])
        self.assertEqual(self.read(p), self.read(os.path.join(self.tmp, "fitonly.xml")))


class FastSearch(unittest.TestCase):
    def test_the_index_answers_what_the_scan_answers(self):
        rnd = random.Random(7)
        lines = {}
        for uid in range(40):
            segs = []
            for _ in range(rnd.randint(1, 6)):
                y, x = rnd.randint(0, 300), rnd.randint(0, 300)
                if rnd.random() < 0.5:
                    segs.append(((y, x), (y, x + rnd.randint(-80, 80))))
                else:
                    segs.append(((y, x), (y + rnd.randint(-80, 80), x)))
            lines[str(uid)] = segs
        own = "3"
        ix = fr.seg_index(lines, own)
        hits = 0
        for _ in range(4000):
            y, x = rnd.randint(0, 300), rnd.randint(0, 300)
            b = (y, x + rnd.randint(-60, 60)) if rnd.random() < 0.5 else (y + rnd.randint(-60, 60), x)
            for tol, run in ((fr.ALONG, fr.ALONG_MIN), (fr.ON_WIRE, fr.ON_WIRE_RUN)):
                want = fr.along((y, x), b, lines, own, tol, run)
                hits += want
                self.assertEqual(fr.along_ix((y, x), b, ix, tol, run), want, ((y, x), b, tol, run))
        self.assertGreater(hits, 50)    # the comparison saw both answers

    def test_the_binary_search_finds_the_last_true(self):
        for lo, hi in ((0, 0), (0, 1), (3, 40), (-10, 10)):
            for cut in range(lo - 1, hi + 1):
                ok = lambda v: v <= cut
                linear = max([v for v in range(lo, hi) if ok(v)], default=lo - 1)
                self.assertEqual(fr._last_true(lo, hi, ok), linear, (lo, hi, cut))


if __name__ == "__main__":
    suite = unittest.TestSuite()
    for case in (PostLayout, FastSearch):
        suite.addTests(unittest.TestLoader().loadTestsFromTestCase(case))
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
