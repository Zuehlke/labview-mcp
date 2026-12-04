# -*- coding: utf-8 -*-
"""The fast paths patched into pylabview's LVxml.py answer what upstream's code answers
(tools/pylabview/patches/patches.json `xml-fast-path-*`, docs/diagram-layout.md section 8e).

    python test_lvxml_fast_path.py <repo root>

Run by LvxmlFastPathTests through the bundled interpreter. Upstream ran every text through one
str.replace per control character; the patch returns a text with nothing to escape as it is and
tests for control characters with one regular expression. The reference below is upstream's
loop, written out again, and every text is put through both.
"""
import os
import sys
import unittest

REPO = sys.argv.pop(1) if len(sys.argv) > 1 else os.getcwd()
sys.path.insert(0, os.path.join(REPO, "scripts"))
import lvbd_backward_wires as bw  # noqa: E402

sys.path.insert(0, os.path.dirname(bw.readrsrc()))
from pylabview import LVxml  # noqa: E402

NOT_WS = [i for i in range(0, 32) if i not in (ord("\n"), ord("\t"))]


def ref_escape(text):
    for i in NOT_WS:
        text = text.replace(chr(i), "&#x{:02X};".format(i))
    return text


def ref_unescape(text):
    for i in NOT_WS:
        text = text.replace("&#x{:02X};".format(i), chr(i))
    return text


TEXTS = [
    "", "plain", "two\nlines", "tab\there", "umlaut ä and €", "a & b < c > d \"q\"",
    "carriage\rreturn", "crlf\r\nline", "nul\x00byte", "bell\x07", "unit\x1fsep", "&#x0D; as text",
    "&#x41; is no control character", "&#x", "mixed\x01\n\t\x1e&#x02;end",
] + [chr(i) for i in range(0, 40)] + ["x" + chr(i) + "y" for i in range(0, 40)]


class FastPaths(unittest.TestCase):
    def test_the_patch_is_in_the_bundle(self):
        self.assertTrue(hasattr(LVxml, "_CONTROL_CHARS"), "LVxml.py of the bundle is not patched")

    def test_escape_answers_what_the_loop_answers(self):
        for t in TEXTS:
            self.assertEqual(LVxml.escape_cdata_control_chars(t), ref_escape(t), repr(t))

    def test_unescape_answers_what_the_loop_answers(self):
        for t in TEXTS + [ref_escape(t) for t in TEXTS]:
            self.assertEqual(LVxml.unescape_cdata_control_chars(t), ref_unescape(t), repr(t))

    def test_a_text_survives_the_round_trip(self):
        for t in TEXTS:
            if "&#x" in t:
                continue    # upstream's own limit: a literal "&#x0D;" comes back as the character
            self.assertEqual(LVxml.unescape_cdata_control_chars(LVxml.escape_cdata_control_chars(t)), t, repr(t))

    def test_cdata_is_chosen_for_the_same_texts(self):
        for t in TEXTS:
            want = any(chr(c) in t for c in NOT_WS)
            self.assertEqual(LVxml._CONTROL_NOT_WS.search(t) is not None, want, repr(t))
            self.assertEqual(LVxml._CONTROL_CHARS.search(t) is not None, any(chr(c) in t for c in range(0, 32)), repr(t))

    def test_bytes_are_left_to_upstream(self):
        # not a str: the fast path steps aside and upstream's own error handling answers
        with self.assertRaises(TypeError):
            LVxml.escape_cdata_control_chars(b"\x01")


if __name__ == "__main__":
    suite = unittest.TestSuite()
    for case in (FastPaths,):
        suite.addTests(unittest.TestLoader().loadTestsFromTestCase(case))
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
