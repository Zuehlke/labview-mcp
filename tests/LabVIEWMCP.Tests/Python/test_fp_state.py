# -*- coding: utf-8 -*-
"""aixml2vi.set_fp_state / read_fp_state - a control's visible and disabled bits - against
LabVIEW's own files (measured 2026-12-01, docs/aixml-reference.md "Visible and disabled").

    python test_fp_state.py <repo root>

Run by FrontPanelStateTests through the bundled interpreter. The fixtures in
Fixtures/reader/fp-state are REAL: State Fixture.vi (composed, no state bits), State Patched.vi
(the bits patched in, td C's disable bits on the typedef HOLDER) and State Saved.vi (Patched after
LabVIEW's Save Instrument, which moved td C's bits to the BODY). LabVIEW's VI Server read every
state of Patched and Saved as WANTED below.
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

FIXTURES = os.path.join(REPO, "tests", "LabVIEWMCP.Tests", "Fixtures", "reader", "fp-state")

# label -> (visible, disabled) as AIXML spells them; None is the default
WANTED = {
    "num A": ("false", None), "num B": (None, "true"), "num C": (None, "grayed"), "num D": ("false", "grayed"),
    "bool A": (None, "true"), "bool B": (None, "grayed"), "bool C": ("false", None),
    "str A": (None, "grayed"), "str B": ("false", None), "str C": (None, "true"),
    "td A": ("false", None), "td B": (None, "true"), "td C": (None, "grayed"),
    "error in": (None, None), "error out": (None, None),
}


def panel(vi):
    """label -> ddo of every front-panel control of `vi`."""
    work = tempfile.mkdtemp(prefix="fpstate_")
    main = lvheap.extract(vi, work)
    root = ET.parse(main).getroot()
    heap = ET.parse(os.path.join(work, root.find("FPHb/Section").get("File"))).getroot()
    return {label_text(fp.find("ddo")): fp.find("ddo") for fp in heap.iter()
            if fp.get("class") == "fPDCO" and fp.find("ddo") is not None}


def flags(rec):
    return int(rec.findtext("objFlags") or 0)


class FrontPanelState(unittest.TestCase):
    def test_reader_reads_every_state_of_the_patched_and_the_saved_vi(self):
        for name in ("State Patched.vi", "State Saved.vi"):
            for label, ddo in panel(os.path.join(FIXTURES, name)).items():
                self.assertEqual(WANTED[label], aixml2vi.read_fp_state(ddo), "%s %s" % (name, label))

    def test_composer_bits_equal_labviews_own_save(self):
        """The bits set on the unpatched fixture are, flag word for flag word, what LabVIEW's save
        wrote - the typedef holder's 0x8 on the holder, its disable bits on the body."""
        saved = panel(os.path.join(FIXTURES, "State Saved.vi"))
        for label, ddo in panel(os.path.join(FIXTURES, "State Fixture.vi")).items():
            visible, disabled = WANTED[label]
            aixml2vi.set_fp_state(ddo, aixml2vi.FP_VISIBLE[visible or "true"],
                                  aixml2vi.FP_DISABLED[disabled or "false"])
            self.assertEqual(flags(saved[label]), flags(ddo), label)
            if ddo.get("class") == "typeDef":
                self.assertEqual(flags(aixml2vi.typedef_body(saved[label])), flags(aixml2vi.typedef_body(ddo)), label)

    def test_holder_disable_bits_move_to_the_body(self):
        """td C of State Patched carries 0x280 on the HOLDER; writing its state puts it on the body."""
        td = panel(os.path.join(FIXTURES, "State Patched.vi"))["td C"]
        self.assertEqual(0x280, flags(td) & 0x280)
        aixml2vi.set_fp_state(td, None, aixml2vi.FP_DISABLED["grayed"])
        self.assertEqual(0, flags(td) & 0x280)
        self.assertEqual(0x280, flags(aixml2vi.typedef_body(td)) & 0x280)

    def test_none_leaves_the_record_alone_and_unknown_values_are_refused(self):
        ddo = ET.fromstring('<ddo class="stdNum"><partsList/></ddo>')
        aixml2vi.set_fp_state(ddo, None, None)
        self.assertIsNone(ddo.find("objFlags"))
        aixml2vi.set_fp_state(ddo, 0x8, 0x200)
        self.assertEqual("objFlags", ddo[0].tag)    # created as the record's FIRST child
        self.assertEqual(0x208, flags(ddo))
        el = ET.fromstring('<Control _name="x" disabled="yes"/>')
        with self.assertRaises(aixml2vi.Unsupported):
            aixml2vi.fp_state_wanted(el)
        self.assertEqual((0x8, 0x280), aixml2vi.fp_state_wanted(ET.fromstring('<Control visible="false" disabled="grayed"/>')))
        self.assertEqual((None, None), aixml2vi.fp_state_wanted(ET.fromstring('<Control/>')))


if __name__ == "__main__":
    # the class by name, not unittest.main(): the server's resident worker (worker.py) runs a
    # script through exec, so sys.modules["__main__"] is the WORKER and main() finds no tests
    suite = unittest.TestLoader().loadTestsFromTestCase(FrontPanelState)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
