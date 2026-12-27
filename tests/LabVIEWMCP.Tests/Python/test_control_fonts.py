"""pylv-set-control-fonts.py on small heaps with LabVIEW 2026's numbers (docs/control-fonts.md).

The bounds, FTAB entries and mode bits asserted here were read from VIs LabVIEW saved itself after
a VI Server write of the same font, 2026-12-26.
"""
import importlib.util
import os
import sys
import unittest
import xml.etree.ElementTree as ET

ROOT = sys.argv.pop(1)
spec = importlib.util.spec_from_file_location("fonts", os.path.join(ROOT, "scripts", "pylv-set-control-fonts.py"))
fonts = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fonts)


def table():
    s = ET.Element("Section", Prop3="1")
    for name in ("Segoe UI", "0", "1"):
        ET.SubElement(ET.SubElement(s, "Font", Prop2="32768", Prop3="33792", Prop4="32768",
                                    Prop6="13", Prop7="212", Prop8="196"), "Name").text = name
    return s


def control(cls, bounds, parts):
    ddo = ET.Element("ddo", {"class": cls})
    ET.SubElement(ddo, "bounds").text = bounds
    held = ET.SubElement(ddo, "partsList")
    for pid, how, box, mode in parts:
        p = ET.SubElement(held, "SL__arrayElement")
        ET.SubElement(p, "partID").text = pid
        ET.SubElement(p, "howGrow").text = how
        ET.SubElement(p, "bounds").text = box
        if mode:
            ET.SubElement(ET.SubElement(p, "textRec"), "mode").text = mode
    return ddo


STRING = lambda: control("stdString", "(24, 24, 62, 124)", [
    ("16", "4096", "(0, 0, 15, 26)", "1028"), ("15", "4104", "(19, 4, 31, 10)", None),
    ("118", "4288", "(17, 4, 34, 10)", None), ("11", "240", "(19, 4, 34, 96)", "8913924"),
    ("9", "240", "(15, 0, 38, 100)", None)])
NUMERIC = lambda: control("stdNum", "(24, 24, 62, 89)", [
    ("16", "4096", "(0, 11, 15, 37)", "1028"), ("10", "240", "(19, 15, 34, 61)", "8913922"),
    ("2", "12288", "(14, 0, 26, 12)", None), ("3", "12288", "(26, 0, 38, 12)", None),
    ("15", "4288", "(19, 15, 34, 21)", None), ("9", "240", "(15, 11, 38, 65)", None)])


def put(obj, section, part="text", **wanted):
    owner, p = fonts.text_part(obj, part)
    grew = fonts.set_font(owner, p, wanted, section)
    return p, grew, [obj.findtext("bounds")] + [q.findtext("bounds") for q in obj.find("partsList")]


class ControlFonts(unittest.TestCase):
    def test_size_and_bold_of_a_string(self):
        s = table()
        p, grew, _ = put(STRING(), s, size=14, bold=True)
        self.assertEqual((grew, p.findtext("textRec/fr/SL__arrayElement/fontid")), (0, "2"))
        self.assertEqual(dict(s[-1].attrib), {"Prop2": "14", "Prop3": "1024", "Prop4": "1000",
                                              "Prop6": "13", "Prop7": "216", "Prop8": "207"})

    def test_an_entry_the_table_has_is_used_again(self):
        s = table()
        put(STRING(), s, size=14, bold=True)
        put(NUMERIC(), s, size=14, bold=True)
        self.assertEqual(len(s), 4)
        p, _, _ = put(STRING(), s, bold=False)          # the station's own font: no run at all
        self.assertIsNone(p.find("textRec/fr"))

    def test_a_large_string_grows_downwards(self):
        _, grew, boxes = put(STRING(), table(), size=24, name="Courier New")
        self.assertEqual(grew, 11)
        self.assertEqual(boxes, ["(24, 24, 73, 124)", "(0, 0, 15, 26)", "(24, 4, 36, 10)", "(17, 4, 45, 10)",
                                 "(19, 4, 45, 96)", "(15, 0, 49, 100)"])

    def test_a_large_numeric_moves_its_lower_button(self):
        p, _, boxes = put(NUMERIC(), table(), size=24, align="center")
        self.assertEqual(p.findtext("textRec/mode"), "8913954")
        self.assertEqual(boxes, ["(24, 24, 72, 89)", "(0, 11, 15, 37)", "(19, 15, 44, 61)", "(14, 0, 26, 12)",
                                 "(36, 0, 48, 12)", "(19, 15, 44, 21)", "(15, 11, 48, 65)"])

    def test_a_large_label_moves_the_controls_top_up(self):
        p, _, boxes = put(STRING(), table(), part="label", size=20, italic=True, color="#FF0000")
        self.assertEqual(p.findtext("textRec/fr/SL__arrayElement/fontcolor"), "00FF0000")
        self.assertEqual((boxes[0], boxes[4], boxes[5]), ("(17, 24, 62, 124)", "(26, 4, 41, 96)", "(22, 0, 45, 100)"))

    def test_a_button_grows_about_its_middle(self):
        button = lambda: control("stdBool", "(24, 24, 62, 64)", [
            ("16", "4096", "(0, 0, 15, 26)", "1028"), ("22", "15", "(21, 11, 36, 29)", "1060"),
            ("21", "240", "(18, 1, 38, 40)", None)])
        _, _, boxes = put(button(), table(), size=9)
        self.assertEqual((boxes[0], boxes[2:]), ("(24, 24, 62, 64)", ["(23, 14, 34, 27)", "(18, 1, 38, 40)"]))
        _, _, boxes = put(button(), table(), size=24)
        self.assertEqual((boxes[0], boxes[2:]), ("(20, 24, 66, 64)", ["(20, 7, 45, 33)", "(18, 1, 46, 40)"]))

    def test_alignment_and_styles(self):
        s = table()
        p, _, _ = put(STRING(), s, underline=True, strikeout=True, align="right")
        self.assertEqual((p.findtext("textRec/mode"), s[-1].get("Prop3")), ("8913940", "1029"))
        got = fonts.read(p.find("textRec"), s)
        self.assertEqual((got["underline"], got["strikeout"], got["italic"], got["align"], got["size"]),
                         (True, True, False, "right", None))
        p, _, _ = put(STRING(), s, align="center")      # an alignment alone writes no font
        self.assertIsNone(p.find("textRec/fr"))


if __name__ == "__main__":
    # the class by name: the server's resident worker runs a script through exec, where unittest.main() finds no test
    result = unittest.TextTestRunner().run(unittest.TestLoader().loadTestsFromTestCase(ControlFonts))
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
