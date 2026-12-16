# -*- coding: utf-8 -*-
"""aixml2vi.label_shown - labelVisible="true" on a <Constant> keeps its label SHOWN through
tidy_constants, which hides every other constant's label (gap report 2026-12-14: label="visible"
was dropped in silence and the only switch was the server-wide AIXML2VI_NO_TIDY).

    python test_label_visible.py <repo root>

Run by LabelVisibleTests through the bundled interpreter. Composes a probe and reads the label
part (partID 16) of each constant in the block-diagram heap: objFlags 0x8 is a hidden label.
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
import aixml2vi  # noqa: E402

PROBE = """<VI _name="LabelProbe.vi" description="labelVisible probe.">
  <Constant _name="Gain" type="double" labelVisible="true" outputs="value:4200.value" uid="4200" uid_parent="root" value="2"/>
  <Constant _name="Offset" type="double" outputs="value:4201.value" uid="4201" uid_parent="root" value="1"/>
  <Constant _name="Scale" type="double" labelVisible="false" outputs="value:4202.value" uid="4202" uid_parent="root" value="3"/>
  <Indicator _name="gain out" type="double" inputs="value:4200.value" uid="4210" uid_parent="root" value="0"/>
  <Indicator _name="offset out" type="double" inputs="value:4201.value" uid="4211" uid_parent="root" value="0"/>
  <Indicator _name="scale out" type="double" inputs="value:4202.value" uid="4212" uid_parent="root" value="0"/>
</VI>
"""


def compose(aixml):
    """(exit code, stdout+stderr, {constant label -> label part objFlags}) of composing `aixml`."""
    work = tempfile.mkdtemp(prefix="labelvis_")
    try:
        src = os.path.join(work, "probe.xml")
        with open(src, "w", encoding="utf-8") as f:
            f.write(aixml)
        keep = os.path.join(work, "bundle")
        out = io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(out):
            code = aixml2vi.main([src, os.path.join(work, "LabelProbe.vi"), "--keep", keep])
        flags = {}
        if code == 0:
            for name in os.listdir(keep):
                if not name.endswith(".xml"):
                    continue
                try:
                    root = ET.parse(os.path.join(keep, name)).getroot()
                except ET.ParseError:
                    continue
                for e in root.iter():
                    parts = e.find("partsList")
                    if e.get("class") in ("label", None) or parts is None:
                        continue
                    for p in parts:
                        if p.get("class") == "label" and p.findtext("partID") == "16":
                            text = (p.findtext("textRec/text") or "").strip('"')
                            if text in ("Gain", "Offset", "Scale") and e.get("class") != "fPDCO":
                                flags.setdefault(text, int(p.findtext("objFlags") or 0))
        return code, out.getvalue(), flags
    finally:
        shutil.rmtree(work, ignore_errors=True)


class LabelVisible(unittest.TestCase):
    def test_only_the_constant_that_asks_keeps_its_label(self):
        code, log, flags = compose(PROBE)
        self.assertEqual(0, code, log)
        self.assertEqual({"Gain", "Offset", "Scale"}, set(flags), log)
        self.assertEqual(0, flags["Gain"] & 8, "Gain's label must stay shown")
        self.assertEqual(8, flags["Offset"] & 8, "Offset's label is hidden by tidy")
        self.assertEqual(8, flags["Scale"] & 8, "labelVisible=false is the default")
        self.assertIn("1 labels shown (labelVisible)", log)

    def test_the_reader_writes_it_back(self):
        import vi2aixml
        work = tempfile.mkdtemp(prefix="labelvis_")
        try:
            src, vi, back = (os.path.join(work, n) for n in ("probe.xml", "LabelProbe.vi", "back.xml"))
            with open(src, "w", encoding="utf-8") as f:
                f.write(PROBE)
            with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
                self.assertEqual(0, aixml2vi.main([src, vi]))
                vi2aixml.main([vi, back])
            shown = {e.get("_name"): e.get("labelVisible") for e in ET.parse(back).getroot().iter("Constant")}
            self.assertEqual({"Gain": "true", "Offset": None, "Scale": None}, shown)
        finally:
            shutil.rmtree(work, ignore_errors=True)

    def test_a_value_other_than_true_or_false_is_refused_by_name(self):
        code, log, _ = compose(PROBE.replace('labelVisible="true"', 'labelVisible="visible"'))
        self.assertEqual(2, code)
        self.assertIn("labelVisible", log)
        self.assertIn("Gain", log)


if __name__ == "__main__":
    # the class by name, not unittest.main(): the server's resident worker runs a script through
    # exec, so sys.modules["__main__"] is the WORKER and main() finds no tests (as test_format.py)
    suite = unittest.TestLoader().loadTestsFromTestCase(LabelVisible)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
