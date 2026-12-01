# -*- coding: utf-8 -*-
"""aixml2vi.set_format / read_format - a numeric's display format string - against LabVIEW's own
files (measured 2026-12-01, docs/aixml-reference.md "Display format").

    python test_format.py <repo root>

Run by FormatTests through the bundled interpreter. The fixtures in Fixtures/reader/format are
REAL: Format Patched.vi (formats patched into fp-state's State Fixture.vi, typedef instances td A
and td B on their body's number label), Format Saved.vi (Patched after LabVIEW's Save Instrument),
Format Composed.vi (composed from AIXML with format=), Format Composed TD.vi (Composed after
{LV.Control} Replace of `td` with the plain State Num.ctl and `tds` with the STRICT State Num
Strict.ctl, whose own format is %.4f) and Format Strict Saved.vi (a strict instance patched to
%.2f, loaded and saved by LabVIEW). VI Server's Numeric Text.Format String read every string below.
"""
import html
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
from vi2aixml import label_text  # noqa: E402

FIXTURES = os.path.join(REPO, "tests", "LabVIEWMCP.Tests", "Fixtures", "reader")
FORMAT = os.path.join(FIXTURES, "format")

# label -> format= as the reader writes it (unescaped); anything else on the panel: none
PATCHED = {"num A": "%.2f", "num B": "%.2p", "num C": "%.1f VA", "num D": "%#.3g",
           "td A": "%.3f", "td B": "%_4g"}
COMPOSED = {"hex": "%x", "bin": "%b", "oct": "%o", "dec": "%d", "si": "%.2p", "va": "%.1f VA",
            "out": "%#.4g", "txt": "%.2f A, max: 9", "td": "%.3f", "tds": "%.1f", "sgl": "%.3e",
            "ext": "%.5f"}
COMPOSED_TD = dict(COMPOSED, tds="%.4f")       # the STRICT typedef brought its .ctl's format
STRICT_SAVED = dict(PATCHED, **{"num A": "%.2f"})

DOUBLE = ET.fromstring('<TypeDesc Type="NumFloat64"/>')
INT32 = ET.fromstring('<TypeDesc Type="NumInt32"/>')


def exported(vi):
    """label -> format= of every Control and Indicator the reader writes for `vi` (unescaped)."""
    work = tempfile.mkdtemp(prefix="format_")
    try:
        main = lvheap.extract(vi, work)
        root = vi2aixml.Reader(main, vi_path=os.path.abspath(vi)).read()
    finally:
        shutil.rmtree(work, ignore_errors=True)
    return {aixml2vi.unescape(e.get("_name")): (aixml2vi.unescape(e.get("format")) if e.get("format") else None)
            for e in root.iter() if e.tag in ("Control", "Indicator")}


def panel(vi):
    work = tempfile.mkdtemp(prefix="format_")
    main = lvheap.extract(vi, work)
    root = ET.parse(main).getroot()
    heap = ET.parse(os.path.join(work, root.find("FPHb/Section").get("File"))).getroot()
    return {label_text(fp.find("ddo")): fp.find("ddo") for fp in heap.iter()
            if fp.get("class") == "fPDCO" and fp.find("ddo") is not None}


def num_label_format(ddo):
    return aixml2vi._num_label(ddo).findtext("format")


class Format(unittest.TestCase):
    def test_reader_writes_every_format_labview_read_and_no_default(self):
        for name, wanted in (("Format Patched.vi", PATCHED), ("Format Saved.vi", PATCHED),
                             ("Format Composed.vi", COMPOSED), ("Format Composed TD.vi", COMPOSED_TD),
                             ("Format Strict Saved.vi", STRICT_SAVED)):
            got = exported(os.path.join(FORMAT, name))
            for label, fmt in got.items():
                self.assertEqual(wanted.get(label), fmt, "%s %s" % (name, label))

    def test_a_plain_vi_exports_no_format(self):
        """%#_g on doubles and typedefs, %.0f on the composed int32: the composer's defaults."""
        self.assertTrue(all(f is None for f in exported(os.path.join(FIXTURES, "fp-state", "State Fixture.vi")).values()))

    def test_set_format_writes_what_labviews_save_kept(self):
        """set_format on the unpatched fixture gives each numeric the number label LabVIEW's save
        kept - on a typedef instance its BODY's - with nothing else of the part changed."""
        saved = panel(os.path.join(FORMAT, "Format Saved.vi"))
        fixture = panel(os.path.join(FIXTURES, "fp-state", "State Fixture.vi"))
        for label, fmt in PATCHED.items():
            ddo = fixture[label]
            before = ET.tostring(aixml2vi._num_label(ddo))
            aixml2vi.set_format(ddo, fmt, label)
            self.assertEqual(num_label_format(saved[label]), num_label_format(ddo), label)
            self.assertEqual(fmt, aixml2vi.read_format(ddo, DOUBLE), label)
            self.assertEqual([c.tag for c in aixml2vi._num_label(saved[label])],
                             [c.tag for c in aixml2vi._num_label(ddo)], label)
            self.assertEqual(before.replace(b'"%#_g"', ('"%s"' % fmt).encode()), ET.tostring(aixml2vi._num_label(ddo)), label)
        self.assertEqual("typeDef", fixture["td A"].get("class"))

    def test_read_format_leaves_the_default_out_per_kind(self):
        ddo = panel(os.path.join(FIXTURES, "fp-state", "State Fixture.vi"))["num A"]
        self.assertIsNone(aixml2vi.read_format(ddo, DOUBLE))           # %#_g on a double
        self.assertEqual("%#_g", aixml2vi.read_format(ddo, INT32))     # not an integer's default
        aixml2vi.set_format(ddo, "%.0f")
        self.assertIsNone(aixml2vi.read_format(ddo, INT32))
        aixml2vi.set_format(ddo, "no conversion")                      # never emitted: the composer refuses it
        self.assertIsNone(aixml2vi.read_format(ddo, DOUBLE))

    def test_set_format_refuses_a_record_without_a_number_label(self):
        ddo = panel(os.path.join(FIXTURES, "fp-state", "State Fixture.vi"))["bool A"]
        with self.assertRaises(aixml2vi.Unsupported):
            aixml2vi.set_format(ddo, "%.2f", "bool A")

    def test_format_kind(self):
        kind = aixml2vi.format_kind
        for t, k in (("NumInt32", "int"), ("NumUInt8", "int"), ("NumFloat64", "float"), ("NumFloat32", "float"),
                     ("NumFloatExt", "float"), ("NumComplex128", None), ("String", None), ("FixedPoint", None)):
            self.assertEqual(k, kind(ET.fromstring('<TypeDesc Type="%s"/>' % t)), t)
        self.assertEqual("float", kind(ET.fromstring('<TypeDesc Type="UnitFloat64"><PhysUnit Val1="3" Val2="1"/></TypeDesc>')))
        self.assertIsNone(kind(ET.fromstring('<TypeDesc Type="UnitUInt16"><EnumLabel>a</EnumLabel></TypeDesc>')))
        self.assertEqual("float", kind(ET.fromstring('<TypeDesc Type="TypeDef"><TypeDesc Type="NumFloat64"/></TypeDesc>')))

    def test_wanted_and_refusals(self):
        w = aixml2vi.format_wanted
        self.assertIsNone(w(ET.fromstring('<Control _name="x"/>'), DOUBLE))
        self.assertEqual("%.2f A, max: 9", w(ET.fromstring('<Control _name="x" format="%.2f A\\2C max\\3A 9"/>'), DOUBLE))
        self.assertEqual("%.2f A, max: 9", w(ET.fromstring('<Control _name="x" format="%.2f A, max: 9"/>'), DOUBLE))
        for ok in ("%x", "%b", "%o", "%d", "%u", "%.2p", "%#_6p", "%_19f", "%1f", "%.0d", "%<%.3X>t", "%.1f VA"):
            # `<` is &lt; in an XML attribute - the time format %<...> is written %&lt;...&gt;
            self.assertEqual(ok, w(ET.fromstring('<Control _name="x" format="%s"/>' % html.escape(ok)), INT32), ok)
        for bad, tree in (('format=""', DOUBLE), ('format="abc"', DOUBLE), ('format="100%"', DOUBLE),
                          ('format="%.2f"', ET.fromstring('<TypeDesc Type="String"/>')),
                          ('format="%.2f"', ET.fromstring('<TypeDesc Type="UnitUInt16"><EnumLabel>a</EnumLabel></TypeDesc>')),
                          ('format="%.2f"', ET.fromstring('<TypeDesc Type="NumComplex128"/>'))):
            with self.assertRaises(aixml2vi.Unsupported, msg=bad):
                w(ET.fromstring('<Control _name="x" type="t" %s/>' % bad), tree)


if __name__ == "__main__":
    # the class by name, not unittest.main(): the server's resident worker (worker.py) runs a
    # script through exec, so sys.modules["__main__"] is the WORKER and main() finds no tests
    suite = unittest.TestLoader().loadTestsFromTestCase(Format)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
