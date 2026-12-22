# -*- coding: utf-8 -*-
"""wire_labels.py - labels on wires (lvai_set_wire_labels, 2026-12-22), on VIs LabVIEW 2026 saved
itself (Fixtures/diagram-edit).

    python test_wire_labels.py <repo root>

Run by DiagramEditToolsTests through the bundled interpreter. The form asserted is LabVIEW's own,
read off 1 329 wire labels of NI's examples (docs/diagram-comments.md, "Wire labels").
"""
import contextlib
import io
import os
import shutil
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET

REPO = sys.argv.pop(1) if len(sys.argv) > 1 else os.getcwd()
sys.path.insert(0, os.path.join(REPO, "scripts", "aixml-pylabview"))
import heap_edit  # noqa: E402
import lvheap  # noqa: E402
import wire_labels as wl  # noqa: E402

FIX = os.path.join(REPO, "tests", "LabVIEWMCP.Tests", "Fixtures", "diagram-edit")


class WireLabels(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="wirelabel_")

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def edit(self, vi, name="x"):
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            return heap_edit.DiagramEdit(lvheap.extract(vi, os.path.join(self.tmp, name)), vi)

    def labelled(self, text="Speed", uid="4200", vi="Num.vi", **spec):
        e = self.edit(os.path.join(FIX, vi))
        row = {"from": {"uid": uid}, "text": text}
        return e, e.set_wire_labels({"labels": [row], "overlap": True, **spec})

    @staticmethod
    def signal(edit, answer):
        return next(s for s in edit.signals() if s.get("uid") == answer["wireLabels"][0]["wire"])

    def test_the_label_has_the_form_LabVIEW_saves(self):
        e, a = self.labelled()
        s = self.signal(e, a)
        self.assertEqual("label", list(s)[list(s).index(s.find("termList")) + 1].tag)
        lab = s.find("label")
        self.assertEqual(("1507586", "16", "4096", "-619"),
                         (lab.findtext("objFlags"), lab.findtext("partID"), lab.findtext("howGrow"),
                          lab.findtext("image/ImageResID")))
        self.assertEqual('"Speed"', lab.findtext("textRec/text"))
        t, l, b, r = a["wireLabels"][0]["bounds"]
        self.assertEqual(17, b - t)
        self.assertEqual("(%d, %d, %d, %d)" % (t, l, b, r), lab.findtext("bounds"))
        uids = [x.get("uid") for x in e.bd.iter() if x.get("uid") and x.get("class")]
        self.assertEqual(1, uids.count(lab.get("uid")))

    def test_a_label_on_its_wire_is_centred_on_the_line(self):
        e, _ = self.labelled("x")
        for d, make in wl.diagrams(e.bd):
            dia = make()
            for s in e.signals():
                if wl.text_of(s):
                    top, left, _, right = dia.labels[s.get("uid")]
                    self.assertTrue(any(y - 8 == top and lo <= left and right <= hi
                                        for y, lo, hi in dia.runs(s.get("uid"))))

    def test_it_reads_back_from_the_rebuilt_file_with_every_wire_kept(self):
        e, a = self.labelled("Größe 5 °C")
        e.save()
        vi = os.path.join(self.tmp, "Num.vi")
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            lvheap.rebuild(e.main_xml, vi)
        back = self.edit(vi, "back")
        self.assertEqual({"verified": True, "missing": []}, back.check_wire_labels(a))
        self.assertEqual(["Größe 5 °C"], [w["label"] for w in back.list_wires() if w["label"]])
        # the negative control: the check sees a label that is not there
        a["wireLabels"][0]["text"] = "Other"
        self.assertFalse(back.check_wire_labels(a)["verified"])

    def test_a_second_text_reuses_the_label_and_an_empty_one_removes_it(self):
        e, a = self.labelled("Speed")
        uid = self.signal(e, a).find("label").get("uid")
        again = e.set_wire_labels({"labels": [{"from": {"uid": "4200"}, "text": "RPM"}], "overlap": True})
        self.assertEqual("Speed", again["wireLabels"][0]["before"])
        self.assertEqual(uid, self.signal(e, a).find("label").get("uid"))
        e.set_wire_labels({"labels": [{"from": {"uid": "4200"}, "text": ""}]})
        self.assertIsNone(self.signal(e, a).find("label"))

    def test_a_hidden_label_is_not_shown_text(self):
        e, a = self.labelled("Speed")
        s = self.signal(e, a)
        s.find("label/objFlags").text = "1507594"       # as LabVIEW saves a hidden one
        self.assertIsNone(wl.text_of(s))
        e.set_wire_labels({"labels": [{"from": {"uid": "4200"}, "text": "RPM"}], "overlap": True})
        self.assertEqual(("RPM", "1507586"), (wl.text_of(s), s.findtext("label/objFlags")))

    def test_a_wire_through_the_text_is_never_room(self):
        """One wire straight down through a long label covers less than ROOM of it and strikes a letter out
        ("ATM Session" of the ATM main VI, 2026-12-22); one that only grazes the rim is room."""
        e, _ = self.labelled("x")
        make = next(m for d, m in wl.diagrams(e.bd) if d.find("signalList") is not None)
        dia, box = make(), (1000, 1000, 1017, 1100)
        free, limit = dia._cost("none", box), wl.ROOM * 17 * 100
        self.assertEqual(0, free)
        dia.lines["999999"] = [((900, 1050), (1100, 1050))]
        self.assertGreater(dia._cost("none", box), limit)
        dia.lines["999999"] = [((900, 1100), (1100, 1100))]
        self.assertLessEqual(dia._cost("none", box), limit)

    def test_no_room_is_answered_and_nothing_written(self):
        cost = wl.Diagram._cost
        self.addCleanup(setattr, wl.Diagram, "_cost", cost)
        wl.Diagram._cost = lambda self, uid, box: 10 ** 6        # every spot taken
        e, a = self.labelled(uid="4210", vi="Chain.vi", overlap=False)
        self.assertIn("noRoom", a["wireLabels"][0])
        self.assertTrue(a["unchanged"])
        self.assertTrue(all(s.find("label") is None or wl.text_of(s) is None for s in e.signals()))

    def test_a_label_that_repeats_what_stands_there_is_not_written(self):
        e = self.edit(os.path.join(FIX, "Chain.vi"))
        wire = next(w for w in e.list_wires() if w["from"].startswith("Control "))
        name = wire["from"].partition(":")[2]
        where = {"from": {"uid": wire["fromUid"]}}
        a = e.set_wire_labels({"labels": [dict(where, text=name.upper()[:24])]})
        self.assertIn("same words", a["wireLabels"][0]["needless"])
        self.assertTrue(a["unchanged"])
        self.assertFalse([w for w in e.list_wires() if w["label"]])
        # a different word on the same wire is no repetition
        self.assertNotIn("needless", e.set_wire_labels({"labels": [dict(where, text="Raw")]})["wireLabels"][0])

    def test_one_text_stands_once_on_a_diagram(self):
        e = self.edit(os.path.join(FIX, "Chain.vi"))
        ends = [{"uid": w["fromUid"], "terminal": w["fromTerminal"]} for w in e.list_wires()][:2]
        self.assertEqual(2, len(ends))
        e.set_wire_labels({"labels": [{"from": ends[0], "text": "Raw"}], "overlap": True})
        a = e.set_wire_labels({"labels": [{"from": ends[1], "text": "raw"}]})
        self.assertIn("another wire", a["wireLabels"][0]["needless"])

    def test_a_dry_run_writes_nothing(self):
        e = self.edit(os.path.join(FIX, "Num.vi"))
        before = ET.tostring(e.bd)
        e.set_wire_labels({"labels": [{"from": {"uid": "4200"}, "text": "Speed"}], "overlap": True}, dry_run=True)
        self.assertEqual(before, ET.tostring(e.bd))

    def test_refusals(self):
        e = self.edit(os.path.join(FIX, "Num.vi"))
        one = {"from": {"uid": "4200"}, "text": "a"}
        for labels, kind in (([one, one], "wireNamedTwice"), ([dict(one, text="a\nb")], "badSpec"),
                             ([dict(one, text="a" * 25)], "textTooLong"), ([], "badSpec")):
            with self.assertRaises(heap_edit.Refusal) as r:
                e.set_wire_labels({"labels": labels})
            self.assertEqual(kind, r.exception.kind)

    def test_a_label_left_away_from_its_wire_is_put_back(self):
        e, a = self.labelled("x")
        text = ET.tostring(e.bd, encoding="unicode")
        self.assertEqual((text, 0), wl.reseat_text(text))       # where it belongs: untouched
        good = self.signal(e, a).findtext("label/bounds")
        away = text.replace("<bounds>%s</bounds>" % good, "<bounds>(900, 900, 917, 917)</bounds>")
        self.assertNotEqual(text, away)
        fixed, moved = wl.reseat_text(away)
        self.assertEqual(1, moved)
        self.assertNotIn("(900, 900,", fixed)


if __name__ == "__main__":
    # the class by name, not unittest.main(): the server's resident worker (worker.py) runs a
    # script through exec, where `__main__` is the worker - it found no test
    suite = unittest.TestLoader().loadTestsFromTestCase(WireLabels)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
