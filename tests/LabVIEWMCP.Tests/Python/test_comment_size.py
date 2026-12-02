# -*- coding: utf-8 -*-
"""lvbd_fan_route.py's --comments: a top-level comment the planner wrapped anew gets its size in
the saved VI, found by its text (docs/diagram-layout.md section 7z).

    python test_comment_size.py <repo root>

Run by CommentSizeTests through the bundled interpreter. The fixture in Fixtures/layout/comments
is REAL: DQMH's Status Updated.vi (ATM) as lvai_layout_diagram left it on 2026-12-02. Its comment
"Send the Status Updated event ..." is 164 x 72 in four lines; set to 340 x 32 in the file,
LabVIEW showed it in two (measured that day, rendered).
"""
import glob
import os
import subprocess
import sys
import tempfile
import unittest

REPO = sys.argv.pop(1) if len(sys.argv) > 1 else os.getcwd()
sys.path.insert(0, os.path.join(REPO, "scripts"))
sys.path.insert(0, os.path.join(REPO, "scripts", "aixml-pylabview"))
import xml.etree.ElementTree as ET  # noqa: E402
import lvbd_backward_wires as bw  # noqa: E402
import lvbd_fan_route as fr  # noqa: E402

VI = os.path.join(REPO, "tests", "LabVIEWMCP.Tests", "Fixtures", "layout", "comments", "Status Updated.vi")
TEXT = "Send the Status Updated event to any VI Registered to listen to events from the owning Module."


def heap_text():
    rd = bw.readrsrc()
    with tempfile.TemporaryDirectory() as tmp:
        subprocess.run([sys.executable, "-I", rd, "-x", "-i", VI, "-m", os.path.join(tmp, "x.xml")],
                       capture_output=True, check=True, cwd=os.path.dirname(os.path.dirname(rd)))
        return open(glob.glob(os.path.join(tmp, "*_BDHb.xml"))[0], encoding="utf-8").read()


def bounds_of(text):
    root = ET.fromstring(text)
    for x in root.iter("SL__arrayElement"):
        if x.get("class") == "label" and fr.comment_text(x.findtext("textRec/text")) == TEXT:
            return tuple(int(v) for v in x.findtext("bounds").strip("()").split(","))
    return None


class CommentSize(unittest.TestCase):
    def test_the_comment_gets_its_planned_size_and_keeps_its_corner(self):
        text = heap_text()
        before = bounds_of(text)
        self.assertIsNotNone(before)
        out, count = fr.comment_sizes(text, [{"text": TEXT, "w": 340, "h": 32}])
        after = bounds_of(out)
        print("comment %s -> %s" % (before, after), file=sys.stderr)
        self.assertEqual(count, 1)
        self.assertEqual(after, (before[0], before[1], before[0] + 32, before[1] + 340))

    def test_the_files_xml_entities_are_read_as_their_characters(self):
        # DQMH's banner reads "Tools &gt; DQMH Consortium" in the file; matched raw, its planned
        # size was never written and LabVIEW drew it one line long over the case (7z)
        self.assertEqual(fr.comment_text('"used by the Tools &gt; DQMH Consortium &gt; DQMH utilities."'),
                         "used by the Tools > DQMH Consortium > DQMH utilities.")

    def test_a_text_that_matches_no_comment_changes_nothing(self):
        text = heap_text()
        out, count = fr.comment_sizes(text, [{"text": "no such comment", "w": 340, "h": 32}])
        self.assertEqual(count, 0)
        self.assertEqual(out, text)


if __name__ == "__main__":
    suite = unittest.TestLoader().loadTestsFromTestCase(CommentSize)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
