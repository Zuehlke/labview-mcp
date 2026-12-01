# -*- coding: utf-8 -*-
"""aixml2vi.set_caption / read_caption - a control's caption part - against LabVIEW's own files
(measured 2026-12-01, docs/aixml-reference.md "Caption").

    python test_caption.py <repo root>

Run by CaptionTests through the bundled interpreter. The fixtures in Fixtures/reader/caption are
REAL: Caption Patched.vi (captions patched into fp-state's State Fixture.vi: num A shown, num B
hidden with its own text, bool A and str A shown), Caption Saved.vi (Patched after LabVIEW's Save
Instrument - which also wrote the hidden caption equal to the label that reading Caption.Text
through VI Server creates on every other control), Caption Composed.vi (composed from AIXML with
caption=) and Caption Replaced.vi (Composed after {LV.Control} Replace of `td cap` with
State Num.ctl - LabVIEW kept the caption and grew the typedef holder around it). VI Server read
every caption of all four as WANTED below.
"""
import os
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET

REPO = sys.argv.pop(1) if len(sys.argv) > 1 else os.getcwd()
sys.path.insert(0, os.path.join(REPO, "scripts", "aixml-pylabview"))
import aixml2vi  # noqa: E402
import lvheap  # noqa: E402
from vi2aixml import label_text  # noqa: E402

FIXTURES = os.path.join(REPO, "tests", "LabVIEWMCP.Tests", "Fixtures", "reader")
CAPTION = os.path.join(FIXTURES, "caption")

# label -> (caption, captionVisible) as the reader writes them; anything else on the panel: none
PATCHED = {"num A": ("Speed [m/s]", None), "num B": ("hidden caption", "false"),
           "bool A": ("Motor on", None), "str A": ("A much longer caption text", None)}
COMPOSED = {"num cap": ("Speed [m/s]", None), "bool cap": ("Motor on", None),
            "str cap": ("A much longer caption text, with comma: and colon", None),
            "num hidcap": ("hidden prompt", "false"), "td cap": ("Typedef caption", None),
            "dis cap": ("Disabled one", None), "out cap": ("Result [m/s]", None)}


def panel(vi):
    """(label -> ddo of every front-panel control of `vi`, the set of uids over BOTH heaps)."""
    work = tempfile.mkdtemp(prefix="caption_")
    main = lvheap.extract(vi, work)
    root = ET.parse(main).getroot()
    heaps = [ET.parse(os.path.join(work, root.find(s + "/Section").get("File"))).getroot() for s in ("FPHb", "BDHb")]
    uids = {int(e.get("uid")) for h in heaps for e in h.iter() if (e.get("uid") or "").isdigit()}
    return {label_text(fp.find("ddo")): fp.find("ddo") for fp in heaps[0].iter()
            if fp.get("class") == "fPDCO" and fp.find("ddo") is not None}, uids


def flags(rec):
    return int(rec.findtext("objFlags") or 0)


def bounds(rec):
    return lvheap.parse_bounds(rec.findtext("bounds"))


class Caption(unittest.TestCase):
    def test_reader_reads_every_caption_labview_read_and_no_noise(self):
        for name, wanted in (("Caption Patched.vi", PATCHED), ("Caption Saved.vi", PATCHED),
                             ("Caption Composed.vi", COMPOSED), ("Caption Replaced.vi", COMPOSED)):
            for label, ddo in panel(os.path.join(CAPTION, name))[0].items():
                self.assertEqual(wanted.get(label, (None, None)), aixml2vi.read_caption(ddo, label),
                                 "%s %s" % (name, label))

    def test_saved_vi_carries_hidden_label_copies_the_reader_leaves_out(self):
        """The noise is real: Caption Saved.vi has a caption part on EVERY control."""
        ddos = panel(os.path.join(CAPTION, "Caption Saved.vi"))[0]
        self.assertTrue(all(aixml2vi._label_parts(d)[1] is not None for d in ddos.values()))

    def test_composer_caption_part_equals_labviews_saved_one(self):
        """set_caption on the unpatched fixture gives each control the part LabVIEW's save kept:
        partID 82 right before the label, the label's own fields, the same flags on both parts,
        the elements count; the box at the label's top-left and the label's height."""
        saved = panel(os.path.join(CAPTION, "Caption Saved.vi"))[0]
        fixture, uids = panel(os.path.join(FIXTURES, "fp-state", "State Fixture.vi"))
        new = []

        def alloc():
            u = max(uids) + 1
            uids.add(u)
            new.append(u)
            return u
        for label, (text, vis) in PATCHED.items():
            ddo = fixture[label]
            aixml2vi.set_caption(ddo, text, vis != "false", alloc)
            lab, cap = aixml2vi._label_parts(ddo)
            slab, scap = aixml2vi._label_parts(saved[label])
            parts = list(ddo.find("partsList"))
            self.assertEqual(parts.index(lab) - 1, parts.index(cap), label)
            self.assertEqual(str(len(parts)), ddo.find("partsList").get("elements"), label)
            self.assertEqual((flags(scap), flags(slab)), (flags(cap), flags(lab)), label)
            self.assertEqual([c.tag for c in scap], [c.tag for c in cap], label)
            self.assertEqual(scap.findtext("textRec/text"), cap.findtext("textRec/text"), label)
            lt, ll, lb, _ = bounds(lab)
            ct, cl, cb, cr = bounds(cap)
            self.assertEqual((lt, ll, lb), (ct, cl, cb), label)
            self.assertGreater(cr - cl, len(text) * 4, label)
            self.assertEqual(int(cap.get("uid")), new[-1], label)
            self.assertEqual(aixml2vi.read_caption(ddo, label), (text, vis), label)

    def test_typedef_holder_grows_around_its_caption_as_labviews_replace_does(self):
        """A caption box beyond a typedef HOLDER's bounds was `Insane Type Definition(102) {graphics}`;
        LabVIEW's own Replace (Caption Replaced.vi) leaves the holder exactly as wide as the
        caption's right edge - set_caption grows the holder the same way."""
        lv = panel(os.path.join(CAPTION, "Caption Replaced.vi"))[0]["td cap"]
        self.assertEqual("typeDef", lv.get("class"))
        self.assertEqual(bounds(lv)[1] + bounds(aixml2vi._label_parts(lv)[1])[3], bounds(lv)[3])
        fixture, uids = panel(os.path.join(FIXTURES, "fp-state", "State Fixture.vi"))
        td = fixture["td A"]
        before = bounds(td)
        aixml2vi.set_caption(td, "A long typedef caption text", True, lambda: max(uids) + 1)
        cap = bounds(aixml2vi._label_parts(td)[1])
        self.assertEqual(before[1] + cap[3], bounds(td)[3])
        self.assertEqual(before[:3], bounds(td)[:3])

    def test_an_ordinary_control_keeps_its_bounds(self):
        """LabVIEW's save left str A's object box (100 wide) under its 185 px caption."""
        fixture, uids = panel(os.path.join(FIXTURES, "fp-state", "State Fixture.vi"))
        ddo = fixture["str A"]
        before = bounds(ddo)
        aixml2vi.set_caption(ddo, "A much longer caption text", True, lambda: max(uids) + 1)
        self.assertEqual(before, bounds(ddo))

    def test_wanted_and_refusals(self):
        w = aixml2vi.caption_wanted
        self.assertIsNone(w(ET.fromstring('<Control _name="x"/>')))
        self.assertEqual(("a, b: c", True), w(ET.fromstring('<Control _name="x" caption="a, b\\3A c"/>')))
        self.assertEqual(("p", False), w(ET.fromstring('<Control caption="p" captionVisible="false"/>')))
        self.assertEqual(("p", True), w(ET.fromstring('<Control caption="p" captionVisible="true"/>')))
        for bad in ('<Control _name="x" caption=""/>', '<Control _name="x" captionVisible="false"/>',
                    '<Control _name="x" caption="c" captionVisible="no"/>'):
            with self.assertRaises(aixml2vi.Unsupported, msg=bad):
                w(ET.fromstring(bad))


if __name__ == "__main__":
    # the class by name, not unittest.main(): the server's resident worker (worker.py) runs a
    # script through exec, so sys.modules["__main__"] is the WORKER and main() finds no tests
    suite = unittest.TestLoader().loadTestsFromTestCase(Caption)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
