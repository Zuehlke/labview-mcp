# -*- coding: utf-8 -*-
"""The boxes the composer sizes to a NAME, as LabVIEW sizes its own (2026-12-16, the open findings
of PCTests3): a local variable is its control's name + 24 px, a linked Property Node's label its
text + 6 at least, and an In Place Unbundle / Bundle pair's halves the longest field + 24.

    python test_node_widths.py <repo root>

Run by NodeWidthTests through the bundled interpreter.
"""
import contextlib
import io
import os
import shutil
import sys
import tempfile
import unittest

REPO = sys.argv.pop(1) if len(sys.argv) > 1 else os.getcwd()
sys.path.insert(0, os.path.join(REPO, "scripts", "aixml-pylabview"))
import aixml2vi  # noqa: E402
import lvheap  # noqa: E402

PROBE = """<VI _name="WidthProbe.vi" description="Names wider than the parts' boxes.">
  <Control _name="State in" type="cluster{double.Last,string.Message}" outputs="value:4200.value" uid="4200" uid_parent="root" value="[0,]"/>
  <Indicator _name="Status" type="string" inputs="value:" uid="4201" uid_parent="root" value=""/>
  <Indicator _name="Log" type="string" inputs="value:" uid="4202" uid_parent="root" value=""/>
  <Constant _name="text" type="string" outputs="value:4203.value" uid="4203" uid_parent="root" value="Stopped"/>
  <Node _name="Local Variable" element="Status" inputs="Status:4203.value" uid="4204" uid_parent="root"/>
  <Node _name="Property Node" fields="write+Value" link="Log" type="{LV.String}" inputs="Value:4203.value,error in (no error):" outputs="error out:" uid="4205" uid_parent="root"/>
  <Structure _name="In Place Element Structure" uid="4210" uid_parent="root">
    <Node _name="Unbundle / Bundle Elements" fields="Last,Message" inputs="input cluster:4200.value" outputs="Last:4211.Last,Message:4211.Message" uid="4211" uid_parent="4210"/>
    <Node _name="Increment" inputs="x:4211.Last" outputs="x+1:4212.x" uid="4212" uid_parent="4210"/>
    <Node _name="Unbundle / Bundle Elements" _id="4211" fields="Last,Message" inputs="Last:4212.x,Message:4211.Message" outputs="output cluster:4213.out" uid="4213" uid_parent="4210"/>
  </Structure>
  <Indicator _name="State out" type="cluster{double.Last,string.Message}" inputs="value:4213.out" uid="4220" uid_parent="root" value="[0,]"/>
</VI>
"""


class NodeWidths(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.work = tempfile.mkdtemp(prefix="widths_")
        src, vi = os.path.join(cls.work, "probe.xml"), os.path.join(cls.work, "WidthProbe.vi")
        with open(src, "w", encoding="utf-8") as f:
            f.write(PROBE)
        out = io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(out):
            code = aixml2vi.main([src, vi])
        assert code == 0, out.getvalue()
        cls.bd = lvheap.Bundle(lvheap.extract(vi, os.path.join(cls.work, "b"))).bd

    @classmethod
    def tearDownClass(cls):
        shutil.rmtree(cls.work, ignore_errors=True)

    def nodes(self, cls_name):
        return [n for n in self.bd.iter("SL__arrayElement") if n.get("class") == cls_name]

    @staticmethod
    def width(text):
        b = lvheap.parse_bounds(text)
        return b[3] - b[1]

    def test_a_local_is_its_name_plus_24(self):
        local, = self.nodes("gRef")
        self.assertEqual(32 + 24, self.width(local.findtext("bounds")))        # `Status` is 32 px
        self.assertEqual(32 + 24, self.width(local.find("termList")[0].findtext("dco/termBounds")))

    def test_a_linked_property_nodes_label_holds_its_text(self):
        prop, = self.nodes("propNode")
        self.assertGreaterEqual(self.width(prop.findtext("label/bounds")), aixml2vi.text_width("Log") + 6)

    def test_an_in_place_pair_is_as_wide_as_labview_makes_it(self):
        left, right = sorted(self.nodes("decomposeClusterNode"),
                             key=lambda n: lvheap.parse_bounds(n.findtext("bounds"))[1])
        # `Message` is 45 px: LabVIEW's own save of Update State.vi has both halves at 69
        self.assertEqual([69, 69], [self.width(h.findtext("bounds")) for h in (left, right)])
        inner = [n for n in self.nodes("prim")]
        self.assertEqual(1, len(inner))
        b = lvheap.parse_bounds(inner[0].findtext("bounds"))
        self.assertGreater(b[1], lvheap.parse_bounds(left.findtext("bounds"))[3] + 10)
        self.assertLess(b[3], lvheap.parse_bounds(right.findtext("bounds"))[1] - 10)

    def test_a_global_is_wider_than_a_local(self):
        import xml.etree.ElementTree as ET
        node = ET.fromstring('<n><termList><t><dco><termBounds>(0, 0, 16, 31)</termBounds></dco></t></termList>'
                             '<bounds>(5, 7, 21, 38)</bounds></n>')
        aixml2vi.fit_variable(node, "Status", aixml2vi.GLOBAL_PAD)
        self.assertEqual("(5, 7, 21, 66)", node.findtext("bounds"))


class TypedefIcons(unittest.TestCase):
    """A typedef cluster constant viewed as an icon is 38 x 38 px in LabVIEW's own saves; after
    {LV.Constant} Replace it kept the open cluster's frame. Fixture: PCTests3's Monitor Main.vi as
    the controlLook step left it, five such constants in it."""

    def test_replace_leaves_no_icon_in_an_open_clusters_frame(self):
        sys.path.insert(0, os.path.join(REPO, "scripts"))
        import lvbd_cluster_icons
        vi = os.path.join(REPO, "tests", "LabVIEWMCP.Tests", "Fixtures", "typedef-icons", "Monitor Main.vi")
        work = tempfile.mkdtemp(prefix="tdicons_")
        try:
            lvheap.extract(vi, work)
            heap = next(os.path.join(work, f) for f in os.listdir(work) if f.endswith("_BDHb.xml"))
            said = []
            for _ in range(2):
                out = io.StringIO()
                with contextlib.redirect_stdout(out):
                    self.assertEqual(0, lvbd_cluster_icons.main(["", heap]))
                said.append(out.getvalue().strip())
            self.assertEqual(["clusters as icons 5", "clusters as icons 0"], said)
            boxes = set()
            for dco in lvheap.ET.parse(heap).getroot().iter():
                ddo = dco.find("ddo") if dco.get("class") == "bDConstDCO" else None
                if ddo is not None and ddo.get("class") == "typeDef":
                    body = next(p for p in ddo.find("partsList") if p.get("class") == "stdClust")
                    b = lvheap.parse_bounds(ddo.findtext("bounds"))
                    boxes.add((b[2] - b[0], b[3] - b[1], body.findtext("bounds"), body.findtext("paneHierarchy/bounds")))
            self.assertEqual({(38, 38, "(0, 0, 38, 38)", "(3, 3, 35, 35)")}, boxes)
        finally:
            shutil.rmtree(work, ignore_errors=True)

    def test_an_expanded_typedef_cluster_becomes_an_icon(self):
        """The Sprinkler main VI's two constants, composed expanded, stayed so through every layout
        (the user's review, 2026-12-17). Here the fixture's five lose the icon flag first."""
        sys.path.insert(0, os.path.join(REPO, "scripts"))
        import lvbd_cluster_icons
        vi = os.path.join(REPO, "tests", "LabVIEWMCP.Tests", "Fixtures", "typedef-icons", "Monitor Main.vi")
        work = tempfile.mkdtemp(prefix="tdicons_")
        try:
            lvheap.extract(vi, work)
            heap = next(os.path.join(work, f) for f in os.listdir(work) if f.endswith("_BDHb.xml"))

            def bodies(root):
                for dco in root.iter():
                    ddo = dco.find("ddo") if dco.get("class") == "bDConstDCO" else None
                    if ddo is not None and ddo.get("class") == "typeDef":
                        yield next(p for p in ddo.find("partsList") if p.get("class") == "stdClust")

            tree = lvheap.ET.parse(heap)
            for body in bodies(tree.getroot()):
                flags = body.find("objFlags")
                flags.text = str(int(flags.text) & ~0x10000020)
            tree.write(heap, encoding="utf-8")
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                self.assertEqual(0, lvbd_cluster_icons.main(["", heap]))
            self.assertEqual("clusters as icons 5", out.getvalue().strip())
            seen = {(int(b.findtext("objFlags")) & 0x10000020, b.findtext("bounds"), b.findtext("paneHierarchy/bounds"))
                    for b in bodies(lvheap.ET.parse(heap).getroot())}
            self.assertEqual({(0x10000020, "(0, 0, 38, 38)", "(3, 3, 35, 35)")}, seen)
        finally:
            shutil.rmtree(work, ignore_errors=True)


if __name__ == "__main__":
    suite = unittest.TestSuite(unittest.TestLoader().loadTestsFromTestCase(c) for c in (NodeWidths, TypedefIcons))
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
