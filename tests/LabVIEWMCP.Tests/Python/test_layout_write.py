# -*- coding: utf-8 -*-
"""lvbd_layout_write.py writes a layout plan into a block-diagram heap: positions, sizes and the
wire tables, with no LabVIEW (docs/diagram-layout.md section 8).

    python test_layout_write.py <repo root>

Run by LayoutWriteTests through the bundled interpreter. The fixtures in Fixtures/layout/file-route
are REAL: the block-diagram heap of two VIs of the ATM test project as pylabview extracted them,
each with the plan our planner made for it on 2026-12-04.

  atm-main                 the main VI, two cluster constants in its loops
  verify-account-in-file   ten wires, one of them routed round a node
"""
import json
import os
import shutil
import subprocess
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET

REPO = sys.argv.pop(1) if len(sys.argv) > 1 else os.getcwd()
SCRIPTS = os.path.join(REPO, "scripts")
sys.path.insert(0, SCRIPTS)
sys.path.insert(0, os.path.join(SCRIPTS, "aixml-pylabview"))
import lvbd_fan_route as fr  # noqa: E402
import wire_route  # noqa: E402

FIXTURES = os.path.join(REPO, "tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "file-route")
TMP = tempfile.mkdtemp()


def write(name, *args, env=None):
    """Runs the writer on a copy of a fixture's heap: (its answer, the heap it left, the heap before)."""
    src = os.path.join(FIXTURES, name)
    heap = os.path.join(TMP, name + "_BDHb.xml")
    shutil.copyfile(os.path.join(src, "x_BDHb.xml"), heap)
    run = subprocess.run([sys.executable, "-I", os.path.join(SCRIPTS, "lvbd_layout_write.py"), heap,
                          os.path.join(src, "plan.json")] + list(args),
                         capture_output=True, text=True, env=dict(os.environ, **(env or {})))
    if run.returncode != 0:
        raise AssertionError(run.stdout + run.stderr)
    return json.loads(run.stdout.strip().splitlines()[-1]), heap, os.path.join(src, "x_BDHb.xml")


def read(path):
    with open(path, encoding="utf-8", newline="") as f:
        return f.read()


def ints(text):
    return [int(v) for v in text.strip("() ").split(",")]


def cluster_panes(path):
    """{uid of a cluster constant's data object: (bounds, origin, minPaneSize, docBounds, kids' bounds)}
    for the OUTER pane of each."""
    root = ET.parse(path).getroot()
    parent = {c: p for p in root.iter() for c in p}
    out = {}
    for pane in root.iter():
        if pane.get("class") != "pane":
            continue
        chain, p = [], parent.get(pane)
        while p is not None:
            chain.append(p)
            p = parent.get(p)
        if any(c.get("class") == "pane" for c in chain):
            continue
        owner = next(c for c in chain if c.get("class") == "stdClust")
        kids = pane.find("zPlaneList")
        out[owner.get("uid")] = (ints(owner.findtext("bounds")), ints(pane.findtext("origin")),
                                 ints(pane.findtext("minPaneSize")), ints(pane.findtext("docBounds")),
                                 [ints(k.findtext("bounds")) for k in (kids if kids is not None else [])])
    return out


class Writer(unittest.TestCase):
    def test_every_object_of_the_plan_is_found_and_the_heap_is_written(self):
        for name in ("atm-main", "verify-account-in-file"):
            answer, heap, before = write(name)
            self.assertTrue(answer["written"], answer)
            self.assertEqual(answer["unmatched"], [], answer)
            self.assertEqual(answer["diagramsMissing"], [], answer)
            self.assertGreater(answer["matched"], 0)
            self.assertNotEqual(read(heap), read(before))
            ET.parse(heap)    # still an XML document

    def test_a_fitted_comment_gets_the_size_the_plan_counted_with(self):
        """Left as wide as the composer made it, a comment reached 13 px over the class constant beside
        it (Test Measure Dispatch.vi, 2026-12-25)."""
        name = "atm-main"
        plan = json.load(open(os.path.join(FIXTURES, name, "plan.json"), encoding="utf-8"))
        rows = plan["objects"] if isinstance(plan, dict) else plan
        note = next(o for o in rows if o["c"] == "Text" and o.get("n") and not o.get("sub"))
        sizes = []
        for fit in (False, True):
            row = dict(note, n=note["n"][:2] + [123, 15], **({"fit": True} if fit else {}))
            text = json.dumps(dict(plan, objects=[row if o is note else o for o in rows]) if isinstance(plan, dict)
                              else [row if o is note else o for o in rows])
            heap, path = os.path.join(TMP, "fit_BDHb.xml"), os.path.join(TMP, "fit.json")
            shutil.copyfile(os.path.join(FIXTURES, name, "x_BDHb.xml"), heap)
            with open(path, "w", encoding="utf-8") as f:
                f.write(text)
            run = subprocess.run([sys.executable, "-I", os.path.join(SCRIPTS, "lvbd_layout_write.py"), heap, path],
                                 capture_output=True, text=True)
            self.assertEqual(run.returncode, 0, run.stdout + run.stderr)
            sizes.append({(b[3] - b[1], b[2] - b[0]) for b in (ints(e.findtext("bounds"))
                          for e in ET.parse(heap).getroot().iter("SL__arrayElement") if e.get("class") == "label" and e.find("bounds") is not None)})
        self.assertNotIn((123, 15), sizes[0])
        self.assertIn((123, 15), sizes[1])

    def test_check_writes_nothing(self):
        answer, heap, before = write("verify-account-in-file", "--check")
        self.assertFalse(answer["written"])
        self.assertEqual(read(heap), read(before))

    def test_only_rectangles_and_wire_tables_change(self):
        """The heap is patched as TEXT, line by line: written back through ElementTree a CDATA
        string came out escaped. So the file keeps its lines, and a changed line differs in its
        numbers or its wire table only."""
        import re
        answer, heap, before = write("atm-main")
        a = read(before).split("\n")
        b = read(heap).split("\n")
        self.assertEqual(len(a), len(b))
        blank = re.compile(r"\(-?\d+(, -?\d+)+\)|<compressedWireTable>[0-9A-Fa-f]*</compressedWireTable>")
        changed = [(x, y) for x, y in zip(a, b) if x != y]
        self.assertGreater(len(changed), 50)
        for x, y in changed:
            self.assertEqual(blank.sub("#", x), blank.sub("#", y), x + " -> " + y)

    def test_a_cluster_constant_keeps_its_elements(self):
        """THE CLUSTER CONSTANTS CAME OUT EMPTY (the user's review of 2026-12-04): a cluster
        constant's pane holds the constant's ABSOLUTE place, negated - docBounds (-top, -left,
        -top, -left), origin and minPaneSize a fixed offset from (-left, -top), every element's
        bounds a fixed offset from docBounds. The constant moved and the pane stayed, so LabVIEW
        drew the elements where the constant had been."""
        answer, heap, before = write("atm-main")
        was, now = cluster_panes(before), cluster_panes(heap)
        self.assertGreaterEqual(len(was), 2)
        moved = 0
        for uid, (b0, o0, m0, d0, k0) in was.items():
            b1, o1, m1, d1, k1 = now[uid]
            moved += b0[:2] != b1[:2]
            self.assertEqual(d1, [-b1[0], -b1[1], -b1[0], -b1[1]], "docBounds of " + uid)
            # fixed offsets, before and after
            self.assertEqual([o1[0] + b1[1], o1[1] + b1[0]], [o0[0] + b0[1], o0[1] + b0[0]], "origin of " + uid)
            self.assertEqual([m1[0] + b1[1], m1[1] + b1[0]], [m0[0] + b0[1], m0[1] + b0[0]], "minPaneSize of " + uid)
            self.assertEqual(len(k0), len(k1))
            for x, y in zip(k0, k1):
                self.assertEqual([y[0] + b1[0], y[1] + b1[1]], [x[0] + b0[0], x[1] + b0[1]], "an element of " + uid)
        self.assertGreaterEqual(moved, 2, "the plan moves the cluster constants; the test proves nothing otherwise")


class NestedArrays(unittest.TestCase):
    """An array constant's nRC/oRC follow it over the diagram; those of an array that is a FIELD of
    its element cluster count from the cluster and stay. Moved along, LabVIEW drew a cluster-array
    constant with no inner array at all (the test project of issue #257, 2026-12-17)."""

    HEAP = """<ddo class="indArr"><bounds>(102, 40, 177, 194)</bounds>
      <ddo class="stdClust"><bounds>(3, 35, 72, 93)</bounds><paneHierarchy class="pane">
        <origin>(-107, -142)</origin><docBounds>(-105, -75, -105, -75)</docBounds>
        <zPlaneList><SL__arrayElement class="indArr"><bounds>(-88, -75, -65, -24)</bounds>
          <nRC>(-28, -31)</nRC><oRC>(-28, -31)</oRC></SL__arrayElement></zPlaneList>
      </paneHierarchy></ddo><nRC>(-116, -139)</nRC><oRC>(-117, -139)</oRC></ddo>"""

    def test_only_the_outer_arrays_anchor_moves(self):
        import lvbd_layout_write as lw
        root = ET.fromstring(self.HEAP)
        w = lw.Writer(lw.Heap(root), {"objects": []})
        w.object({"o": [40, 102, 154, 75], "n": [100, 76, 154, 75]}, root, "bounds", "0", (0, 0), (0, 0), 0)
        inner = root.find("ddo/paneHierarchy/zPlaneList/SL__arrayElement")
        edits = {(id(e), tag): r for e, tag, r in w.edits}
        self.assertEqual([76, 100, 151, 254], edits[(id(root), "bounds")])
        self.assertEqual([-176, -113], edits[(id(root), "nRC")])
        self.assertEqual([-177, -113], edits[(id(root), "oRC")])
        self.assertEqual([-62, -135, -39, -84], edits[(id(inner), "bounds")])
        self.assertNotIn((id(inner), "nRC"), edits)
        self.assertNotIn((id(inner), "oRC"), edits)


class Wires(unittest.TestCase):
    def lines(self, heap):
        root = ET.parse(heap).getroot()
        geo = wire_route.Geometry(root)
        hot = wire_route.Hotpoints(os.path.join(SCRIPTS, "aixml-pylabview", "parts"))
        diag = next(d for d in root.iter() if d.get("class") == "diag" and d.find("signalList") is not None)
        return fr.wire_lines(diag, geo, hot)

    def test_every_wire_still_ends_on_its_terminals(self):
        """A table is a path from the first end's hotpoint; drawn from there it has to arrive at
        the other end, or LabVIEW shows a broken wire."""
        answer, heap, before = write("verify-account-in-file")
        root = ET.parse(heap).getroot()
        geo = wire_route.Geometry(root)
        hot = wire_route.Hotpoints(os.path.join(SCRIPTS, "aixml-pylabview", "parts"))
        checked = 0
        for sig in root.iter("SL__arrayElement"):
            tl = sig.find("termList")
            if sig.get("class") != "signal" or tl is None or len(tl) != 2:
                continue
            rects = [geo.rect(x.get("uid")) for x in tl]
            segs = fr._segments(sig.findtext("compressedWireTable").strip())
            a, b = hot.of(*rects[0]), hot.of(*rects[1])
            end = fr._path(segs, a, b)[-1]
            self.assertLessEqual(abs(end[0] - b[0]) + abs(end[1] - b[1]), 12, sig.get("uid"))
            checked += 1
        self.assertEqual(checked, 10)

    def test_the_vertical_of_a_wire_round_a_node_stands_in_the_middle_of_the_gap(self):
        """Account Number runs over Read File into Find Account: right, down, right. The vertical
        stood 6 px beside the node it passed, where a wire turns at the earliest (the user's review
        of 2026-12-04: "das senkrechte Stueck mittig in die Luecke setzen"). The gap is between
        the two subVIs: 134..164 in the plan."""
        answer, heap, before = write("verify-account-in-file")
        plan = json.loads(read(os.path.join(FIXTURES, "verify-account-in-file", "plan.json")))
        box = {o["i"]: o["n"] for o in plan["objects"] if o["d"] == "0" and "n" in o}
        gap = (box[3][0] + box[3][2], box[2][0])
        verticals = [(p, q) for p, q in self.lines(heap)["20314"] if p[1] == q[1] and p[0] != q[0]]
        self.assertEqual(len(verticals), 1, verticals)
        x = verticals[0][0][1]
        self.assertLessEqual(abs(x - (gap[0] + gap[1]) / 2), 1, "vertical at x %d, the gap is %d..%d" % (x, gap[0], gap[1]))

    def test_no_wire_lies_on_another(self):
        """Two parallel runs closer than 2 px over 14 px or more read as one wire."""
        for name in ("verify-account-in-file", "atm-main"):
            answer, heap, before = write(name)
            root = ET.parse(heap).getroot()
            geo = wire_route.Geometry(root)
            hot = wire_route.Hotpoints(os.path.join(SCRIPTS, "aixml-pylabview", "parts"))
            for diag in root.iter():
                if diag.get("class") != "diag" or diag.find("signalList") is None:
                    continue
                lines = fr.wire_lines(diag, geo, hot)
                uids = sorted(lines)
                for i, u in enumerate(uids):
                    for v in uids[i + 1:]:
                        for p, q in lines[u]:
                            for r, s in lines[v]:
                                self.assertLess(overlap(p, q, r, s), 14, "%s: wires %s and %s" % (name, u, v))

    def test_the_composers_comb_is_a_placeholder_too(self):
        """Since 2026-12-17 the composer writes wire_tree.generic(3) where it wrote 0200087F (issue
        #254). The comb can be WALKED, so it passes for a route whose ends do not match - the
        writer knows it by its bytes and plans the wire anew, exactly as before."""
        src = os.path.join(FIXTURES, "class-constant-fan-out")
        comb = wire_route.wire_tree.generic(3)
        self.assertIsNotNone(wire_route.wire_tree.walk(comb))
        trees = []
        for placeholder in ("0200087F", comb):
            heap = os.path.join(TMP, "placeholder_BDHb.xml")
            text = read(os.path.join(src, "x_BDHb.xml"))
            self.assertEqual(1, text.count("0200087F"))
            with open(heap, "w", encoding="utf-8", newline="") as f:
                f.write(text.replace("0200087F", placeholder))
            run = subprocess.run([sys.executable, "-I", os.path.join(SCRIPTS, "lvbd_layout_write.py"), heap,
                                  os.path.join(src, "plan.json")], capture_output=True, text=True)
            self.assertEqual(0, run.returncode, run.stdout + run.stderr)
            trees.append([s.findtext("compressedWireTable").strip() for s in ET.parse(heap).getroot().iter("SL__arrayElement")
                          if s.get("class") == "signal"])
        self.assertEqual(trees[0], trees[1])
        self.assertNotIn(comb, trees[1])

    def test_a_fan_out_with_a_placeholder_table_gets_a_tree_of_its_own(self):
        """#177's demo caller, 2026-12-07: a class constant feeds two dynamic-dispatch calls. The
        composer knows the constant's hotpoint only as an estimate, so it left the harvested
        placeholder 0200087F, which says nothing about where the ends are; the writer kept it and
        LabVIEW drew the wire through the FIRST call (index 3 in the plan), which it does not feed -
        the diagram read as Base -> Compute -> Compute. Now the tree is planned from the estimates:
        it reaches both calls and stays off the first."""
        answer, heap, before = write("class-constant-fan-out")
        self.assertIn("0200087F", read(before))
        root = ET.parse(heap).getroot()
        sig = next(s for s in root.iter("SL__arrayElement") if s.get("class") == "signal"
                   and s.find("termList") is not None and len(s.find("termList")) == 3)
        table = sig.findtext("compressedWireTable").strip()
        self.assertNotEqual(table, "0200087F")
        geo = wire_route.Geometry(root)
        hot = wire_route.Hotpoints(os.path.join(SCRIPTS, "aixml-pylabview", "parts"))
        ests = [hot.of(*geo.rect(x.get("uid"))) for x in sig.find("termList")]
        sinks = wire_route.wire_tree.walk(table)
        self.assertEqual(sorted((ests[0][0] + dy, ests[0][1] + dx) for dy, dx in sinks), sorted(ests[1:]))
        plan = json.loads(read(os.path.join(FIXTURES, "class-constant-fan-out", "plan.json")))
        l, t, w, h = next(o["n"] for o in plan["objects"] if o["d"] == "0" and o["i"] == 3)
        for (y1, x1), (y2, x2) in fr.tree_lines(table, ests):
            hits = min(x1, x2) <= l + w and max(x1, x2) >= l and min(y1, y2) <= t + h and max(y1, y2) >= t
            self.assertFalse(hits, "segment %s-%s crosses the first call %s" % ((y1, x1), (y2, x2), (l, t, w, h)))


def overlap(p, q, r, s):
    """px two parallel segments run within 2 px of each other."""
    if p[0] == q[0] and r[0] == s[0] and abs(p[0] - r[0]) < 2:
        return min(max(p[1], q[1]), max(r[1], s[1])) - max(min(p[1], q[1]), min(r[1], s[1]))
    if p[1] == q[1] and r[1] == s[1] and abs(p[1] - r[1]) < 2:
        return min(max(p[0], q[0]), max(r[0], s[0])) - max(min(p[0], q[0]), min(r[0], s[0]))
    return 0


if __name__ == "__main__":
    suite = unittest.TestSuite()
    for case in (Writer, NestedArrays, Wires):
        suite.addTests(unittest.TestLoader().loadTestsFromTestCase(case))
    try:
        result = unittest.TextTestRunner(verbosity=2).run(suite)
    finally:
        shutil.rmtree(TMP, ignore_errors=True)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
