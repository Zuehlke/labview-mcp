# -*- coding: utf-8 -*-
"""What the third producer/consumer round (PCTests3, 2026-12-15) found in older code:

- the panel clean-up moved a TYPEDEF cluster's holder without the cluster inside it, so its fields
  stayed where it had been and an output cluster came out empty - in every generated subVI with one;
- it left a button off the connector pane where it was, on top of error in (the composer carried
  the part's on-the-pane flag along);
- the reader named Format Into String with ONE input after the FILE variant's template, which
  merely has as many terminals: the composer refused that export. (Scan From String with four
  values meets the same template clash; the composer builds it with one value only, so only its
  one-value shape is checked here.)

    python test_panel_typedef.py <repo root>

Run by PanelTypedefTests through the bundled interpreter. Fixtures/panel-layout/Composed Monitor.vi
is lvai_generate_vi's own output with the clean-up off.
"""
import contextlib
import importlib.util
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
import lvheap  # noqa: E402
import vi2aixml  # noqa: E402

spec = importlib.util.spec_from_file_location("arrange", os.path.join(REPO, "scripts", "pylv-arrange-panel.py"))
arrange = importlib.util.module_from_spec(spec)
spec.loader.exec_module(arrange)


class Temp(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="paneltd_")

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)


class Panel(Temp):
    def arranged(self, by_hand=None):
        src = os.path.join(REPO, "tests", "LabVIEWMCP.Tests", "Fixtures", "panel-layout", "Composed Monitor.vi")
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            main = lvheap.extract(src, os.path.join(self.tmp, "x"))
        a = arrange.Arrange(main)
        before = self.fields(a)
        a.run()
        return a, before

    @staticmethod
    def fields(a):
        """State's fields as they sit IN the cluster: own top-left plus the holder's."""
        holder = next(o for o in a.objects() if o.label == "State").ddo
        t, l = lvheap.parse_bounds(holder.findtext("bounds"))[:2]
        zs = aixml2vi.typedef_body(holder).find("paneHierarchy/zPlaneList")
        return {aixml2vi.vi_label(f): (lvheap.parse_bounds(f.findtext("bounds"))[0] + t,
                                       lvheap.parse_bounds(f.findtext("bounds"))[1] + l)
                for f in zs if f.find("partsList") is not None}

    def test_a_typedef_clusters_fields_move_with_it(self):
        a, before = self.arranged()
        self.assertEqual({"Last", "Peak", "Count", "Message"}, set(before))
        self.assertTrue(any(m["label"] == "State" for m in a.moved))
        self.assertEqual(before, self.fields(a))

    def test_no_button_lands_on_a_pane_control(self):
        a, _ = self.arranged()
        rects = {o.label: o.total_abs() for o in a.objects()}
        for name in ("Send", "Reset", "Stop"):
            for other, (t, l, b, r) in rects.items():
                if other == name:
                    continue
                t1, l1, b1, r1 = rects[name]
                self.assertFalse(t1 < b and t < b1 and l1 < r and l < r1, "%s on %s" % (name, other))

    def test_a_control_off_the_pane_carries_no_pane_flag(self):
        src = os.path.join(self.tmp, "B.xml")
        with open(src, "w", encoding="utf-8") as f:
            f.write('<VI _name="B.vi" description="Off the pane.">'
                    '<Control _name="Go" type="bool" outputs="value:" uid="4200" uid_parent="root" value="false"/>'
                    '</VI>')
        keep = os.path.join(self.tmp, "keep")
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(0, aixml2vi.main([src, os.path.join(self.tmp, "B.vi"), "--keep", keep]))
        fp = next(os.path.join(keep, n) for n in os.listdir(keep) if n.endswith("_FPHb.xml"))
        dco = next(e for e in ET.parse(fp).getroot().iter() if e.get("class") == "fPDCO")
        self.assertEqual("-1", dco.findtext("conNum"))
        self.assertEqual(0, int(dco.findtext("objFlags") or 0) & 0x10280)


class StringNodes(Temp):
    PROBE = """<VI _name="F.vi" description="Format and scan.">
      <Constant _name="x" type="double" outputs="value:4200.value" uid="4200" uid_parent="root" value="1"/>
      <Constant _name="f1" type="string" outputs="value:4201.value" uid="4201" uid_parent="root" value="%f"/>
      <Constant _name="f4" type="string" outputs="value:4202.value" uid="4202" uid_parent="root" value="%f"/>
      <Node _name="Format Into String" inputs="format string:4201.value,initial string:,error in:,input 1:4200.value" outputs="resulting string:4210.s,error out:" uid="4210" uid_parent="root"/>
      <Node _name="Scan From String" inputs="input string:4210.s,format string:4202.value,initial scan location:,error in:,default value 1:4200.value" outputs="remaining string:,offset past scan:,error out:,output 1:4211.d" uid="4211" uid_parent="root"/>
      <Indicator _name="y" type="double" inputs="value:4211.d" uid="4220" uid_parent="root" value="0"/>
    </VI>"""

    def compose(self, text, name):
        src = os.path.join(self.tmp, name + ".xml")
        with open(src, "w", encoding="utf-8") as f:
            f.write(text)
        vi = os.path.join(self.tmp, name + ".vi")
        out = io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(out):
            code = aixml2vi.main([src, vi])
        self.assertEqual(0, code, out.getvalue())
        return vi

    def test_the_export_names_the_string_variants_and_composes_again(self):
        vi = self.compose(self.PROBE, "F")
        xml = os.path.join(self.tmp, "out.xml")
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            vi2aixml.main([vi, xml])
        with open(xml, encoding="utf-8") as f:
            text = f.read()
        self.assertNotIn("input file", text)
        nodes = {e.get("_name"): e for e in ET.fromstring(text[:text.index("</VI>") + 5]).iter("Node")}
        self.assertIn("initial string:", nodes["Format Into String"].get("inputs"))
        self.assertIn("resulting string:", nodes["Format Into String"].get("outputs"))
        self.assertIn("input string:", nodes["Scan From String"].get("inputs"))
        self.assertIn("output 1:", nodes["Scan From String"].get("outputs"))
        self.compose(text, "Again")



class ClassData(Temp):
    def test_a_changed_class_is_read_again_in_the_same_process(self):
        """The resident worker kept a class's fields by path alone: after a rename it went on naming
        the old field, and lvai_remove_class_field removed one two accessors used (2026-12-15)."""
        fixtures = os.path.join(REPO, "tests", "LabVIEWMCP.Tests", "Fixtures", "class-data-cache")
        cls = os.path.join(self.tmp, "Limit Filter.lvclass")
        ref = ET.fromstring('<TypeDesc Type="Refnum" RefType="UDClassInst"><Item Text="Limit Filter.lvclass"/></TypeDesc>')

        def labels():
            return [c.get("Label") for c in aixml2vi.class_private_data(ref, [self.tmp]).findall("TypeDesc")]

        shutil.copy(os.path.join(fixtures, "before", "Limit Filter.lvclass"), cls)
        self.assertEqual(labels(), ["Limit", "Note"])
        shutil.copy(os.path.join(fixtures, "after", "Limit Filter.lvclass"), cls)
        self.assertEqual(labels(), ["Limit"])


if __name__ == "__main__":
    # the classes by name, not unittest.main(): the server's resident worker (worker.py) runs a
    # script through exec, where `__main__` is the worker - it found no test and passed
    suite = unittest.TestSuite(unittest.TestLoader().loadTestsFromTestCase(c) for c in (Panel, StringNodes, ClassData,))
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
