# -*- coding: utf-8 -*-
"""aixml2vi.set_panel_window / read_panel_window / window_trailer - the front panel WINDOW's place,
size and scroll bars - against LabVIEW's own files (measured 2026-12-01, docs/aixml-reference.md
"Panel window").

    python test_window.py <repo root>

Run by WindowTests through the bundled interpreter. The fixtures in Fixtures/reader/window are
REAL, and VI Server's Front Panel Window:Panel Bounds and Show Scroll Bars (experiments/
mech-action-measure/Read Panel Window.vi) read each as listed in PANEL: Window Composed.vi and
Window Composed NoScroll.vi composed from AIXML with the trailer, their `Saved` copies after
LabVIEW's Save Instrument, Window Patched.vi (State Fixture.vi with only origin, pBounds and the
pane's bounds patched - its parts are STALE, and shown scroll bars do not care) and Window NoScroll2
Saved.vi (patched with the parts, then saved by LabVIEW).
"""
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

FIXTURES = os.path.join(REPO, "tests", "LabVIEWMCP.Tests", "Fixtures", "reader")
WINDOW = os.path.join(FIXTURES, "window")

# fixture -> Panel Bounds (left, top, width, height) and Show Scroll Bars as VI Server read them
PANEL = {
    "Window Composed.vi": (300, 200, 503, 323, True),
    "Window Composed Saved.vi": (300, 200, 503, 323, True),
    "Window Patched.vi": (300, 200, 503, 323, True),
    "Window Composed NoScroll.vi": (120, 150, 400, 260, False),
    "Window Composed NoScroll Saved.vi": (120, 150, 400, 260, False),
    "Window NoScroll2 Saved.vi": (120, 150, 400, 260, False),
}

PROBE = """<?xml version="1.0" encoding="UTF-8"?>
<VI _name="Window Probe.vi" description="Panel window probe.">
  <FreeLabel comment="Pass the number through" uid="4200" uid_parent="root"/>
  <Control _name="x" type="double" outputs="value:4201.value" uid="4201" uid_parent="root" value="0"/>
  <Indicator _name="y" type="double" inputs="value:4201.value" uid="4202" uid_parent="root" value="0"/>
</VI>
"""


def bundle(vi):
    work = tempfile.mkdtemp(prefix="window_")
    try:
        return lvheap.Bundle(lvheap.extract(vi, work), collections=False)
    finally:
        shutil.rmtree(work, ignore_errors=True)


def as_tuple(win):
    return (win["left"], win["top"], win["width"], win["height"], win["scrollBars"])


def parts(fp):
    pane = fp.find("root/paneHierarchy")
    return {p.findtext("partID"): (p.findtext("bounds"), int(p.findtext("objFlags") or 0))
            for p in pane.find("partsList") if p.findtext("partID") in ("28", "38", "39", "44")}


def compose(trailer):
    """A probe composed with `trailer` after </VI>: (bundle of the VI, the composer's report)."""
    work = tempfile.mkdtemp(prefix="window_compose_")
    try:
        xml = os.path.join(work, "probe.xml")
        with open(xml, "w", encoding="utf-8") as f:
            f.write(PROBE + trailer + "\n")
        c = aixml2vi.Composer(aixml2vi.OWN_PARTS)
        c.search_dirs = [work]
        c.caller_file = os.path.join(work, "probe.vi")
        c.compose(xml)
        main = c.write(os.path.join(work, "bundle"), "probe")
        vi = os.path.join(work, "probe.vi")
        lvheap.rebuild(main, vi)
        return bundle(vi), list(c.report)
    finally:
        shutil.rmtree(work, ignore_errors=True)


class Window(unittest.TestCase):
    def test_read_panel_window_is_what_vi_server_read(self):
        for name, want in PANEL.items():
            self.assertEqual(want, as_tuple(aixml2vi.read_panel_window(bundle(os.path.join(WINDOW, name)).fp)), name)

    def test_the_trailer_comes_back_and_a_default_window_none(self):
        self.assertEqual('<?lvmcp window left="300" top="200" width="503" height="323"?>',
                         aixml2vi.window_trailer(dict(left=300, top=200, width=503, height=323, scrollBars=True), None))
        self.assertEqual('<?lvmcp window left="120" top="150" width="400" height="260" scrollBars="false" '
                         'behavior="modal"?>',
                         aixml2vi.window_trailer(dict(left=120, top=150, width=400, height=260, scrollBars=False), "modal"))
        self.assertEqual('<?lvmcp window behavior="floating"?>',
                         aixml2vi.window_trailer(aixml2vi.skeleton_window(), "floating"))
        self.assertEqual("", aixml2vi.window_trailer(aixml2vi.skeleton_window(), None))
        self.assertEqual((466, 209, 817, 520, True), as_tuple(aixml2vi.skeleton_window()))
        # one scroll bar hidden (no NI VI scanned has it): the place only
        self.assertEqual('<?lvmcp window left="5" top="6"?>', aixml2vi.window_trailer(dict(left=5, top=6), None))

    def test_composed_heap_is_what_labviews_save_kept(self):
        """The composer writes the fields LabVIEW's save kept for the same window: root origin,
        pBounds, the pane's bounds and flags, the four parts and their 0x8, LVSR ShowScrollBar."""
        for trailer, saved in (('<?lvmcp window left="300" top="200" width="503" height="323"?>', "Window Composed Saved.vi"),
                               ('<?lvmcp window left="120" top="150" width="400" height="260" scrollBars="false" behavior="modal"?>',
                                "Window NoScroll2 Saved.vi")):
            got, report = compose(trailer)
            want = bundle(os.path.join(WINDOW, saved))
            for field in ("origin", "pBounds"):
                self.assertEqual(want.fp.findtext(field), got.fp.findtext(field), saved + " " + field)
            gp, wp = got.fp.find("root/paneHierarchy"), want.fp.find("root/paneHierarchy")
            self.assertEqual(wp.findtext("bounds"), gp.findtext("bounds"), saved)
            self.assertEqual(int(wp.findtext("paneFlags")) & 0xC, int(gp.findtext("paneFlags")) & 0xC, saved)
            self.assertEqual(parts(want.fp), parts(got.fp), saved)
            self.assertEqual(want.main.find("LVSR/Section/FrontPanel").get("ShowScrollBar"),
                             got.main.find("LVSR/Section/FrontPanel").get("ShowScrollBar"), saved)
            self.assertTrue(any(r.startswith("panel window ") for r in report), report)
        _, report = compose("")
        self.assertFalse(any(r.startswith("panel window ") for r in report), report)

    def test_the_behavior_alone_still_composes_and_keeps_the_window(self):
        got, _ = compose('<?lvmcp window behavior="modal"?>')
        self.assertEqual("1", got.main.find("LVSR/Section/Flags12").get("WndBit0"))
        self.assertEqual(aixml2vi.skeleton_window(), aixml2vi.read_panel_window(got.fp))

    def test_scroll_bars_alone_keep_the_place_and_the_visible_size(self):
        got, _ = compose('<?lvmcp window scrollBars="false"?>')
        self.assertEqual((466, 209, 817, 520, False), as_tuple(aixml2vi.read_panel_window(got.fp)))

    def test_parse_and_refusals(self):
        p = aixml2vi.parse_window_trailer
        self.assertEqual((None, dict(left=-5, top=0, width=1, height=16384, scrollBars=True)),
                         p(dict(left="-5", top="0", width="1", height="16384", scrollBars="true")))
        self.assertEqual(("floating/auto-hide", {}), p(dict(behavior="Floating/Auto-Hide")))
        for bad in (dict(width="0"), dict(height="16385"), dict(left="1.5"), dict(top=" 3"), dict(left="20000"),
                    dict(scrollBars="no"), dict(behavior="dialog"), dict(size="3")):
            with self.assertRaises(aixml2vi.Unsupported, msg=str(bad)):
                p(bad)

    def test_a_malformed_trailer_refuses_the_document(self):
        for trailer in ('<?lvmcp window width=503?>', '<?lvmcp window left="1" depth="2"?>'):
            with self.assertRaises(aixml2vi.Unsupported, msg=trailer):
                compose(trailer)


if __name__ == "__main__":
    # the class by name, not unittest.main(): the server's resident worker (worker.py) runs a
    # script through exec, so sys.modules["__main__"] is the WORKER and main() finds no tests
    suite = unittest.TestLoader().loadTestsFromTestCase(Window)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
