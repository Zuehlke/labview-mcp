# -*- coding: utf-8 -*-
"""AIXML -> .vi with NO LabVIEW and NO NI gRPC service: compose the heap with pylabview.

    aixml2vi.py <in.xml> <out.vi> [--parts DIR] [--keep DIR]

The VI is assembled from PARTS (harvest_parts.py): a skeleton bundle for the empty VI, plus one
heap subtree per front-panel control, diagram terminal, constant and primitive, each carrying
its types as self-contained trees. The composer renumbers every part, gives it its AIXML name,
type and value, wires the nets as heap `signal`s, writes the VCTP type table, the heap type
slice and the connector pane, and hands the bundle to pylabview's own writer.

Source-only VIs carry no compiled code, so LabVIEW recompiles from the diagram on load
(experiments/pylabview/FINDINGS.md section 3.7): geometry and scheduling fields are free, only
identity, topology and types are load-bearing.

SCOPE (what this prototype composes): Control, Indicator, Constant of the scalar types
double/single/intN/uintN/bool/string/path; Node for any primitive whose part has been
harvested and whose name is in primitive-names.tsv; conIdx/connection on the connector pane.
Structures, subVI calls, clusters and arrays are refused by name rather than half-written.
"""
import collections
import copy
import csv
import html
import json
import os
import pathlib
import random
import re
import shutil
import struct
import subprocess
import sys
import tempfile
import time
import xml.etree.ElementTree as ET

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))  # the bundle's ._pth leaves it off
import lvheap  # noqa: E402
import resolve  # noqa: E402
import wire_route  # noqa: E402

HERE = os.path.dirname(os.path.abspath(__file__))
# primitive-names.tsv and terminal-names.tsv: a checkout's experiments\pylabview, else the copies
# the pylabview bundle carries in app\ (provision.ps1 puts them there, byte-identical)
TABLES = next((d for d in (os.path.join(lvheap.REPO, "experiments", "pylabview"),
                           os.path.join(os.path.dirname(lvheap.PYLABVIEW_CMD), "app"))
               if os.path.exists(os.path.join(d, "primitive-names.tsv"))),
              os.path.join(lvheap.REPO, "experiments", "pylabview"))
DOCS = os.path.join(lvheap.REPO, "docs")
OWN_PARTS = lvheap.own_parts()

INDEX_SHIFT = 3   # consolidated 1 and 2 are the two connector-pane Function types

# a label objFlags bit only one donor carries - Composer.instantiate clears it
LABEL_FLAG_DONOR_ONLY = 0x20000000
# a While Loop's lTst DCO: set for Stop if True (objFlags 65537, the harvested shell), clear for
# Continue if True (objFlags 1) - which NI's exporter writes as a <Condition> with NO value
LOOP_STOP_IF_TRUE = 0x10000

SCALARS = {
    "double": ("NumFloat64", "stdNum"), "single": ("NumFloat32", "stdNum"),
    "int8": ("NumInt8", "stdNum"), "int16": ("NumInt16", "stdNum"),
    "int32": ("NumInt32", "stdNum"), "int64": ("NumInt64", "stdNum"),
    "uint8": ("NumUInt8", "stdNum"), "uint16": ("NumUInt16", "stdNum"),
    "uint32": ("NumUInt32", "stdNum"), "uint64": ("NumUInt64", "stdNum"),
    "bool": ("Boolean", "stdBool"), "string": ("String", "stdString"),
    "path": ("Path", "stdPath"),
    "extended": ("NumFloatExt", "stdNum"), "complexsingle": ("NumComplex64", "stdNum"),
    "complexdouble": ("NumComplex128", "stdNum"), "complexextended": ("NumComplexExt", "stdNum"),
    "variant": ("LVVariant", "stdLvVariant"),
    # a timestamp and a waveform are MeasureData with a Flavor (measured on an AIXML-generated VI)
    "timestamp": ("MeasureData.TimeStamp", "absTime"),
    "doublewaveform": ("MeasureData.Float64Waveform", "stdMeasureData"),
    # the IQ data of an niRFSA read, as NI's export of niRFSA Fetch IQ (Complex WDT 1Rec 1Chan).vi
    # names its `data` indicator (2026-10-30)
    "complexdoublewaveform": ("MeasureData.Complex128Waveform", "stdMeasureData"),
    # every other waveform the same way: NI's export spells it <scalar>waveform - int8waveform,
    # extendedwaveform (WDT Number of Waveform Samples I8/EXT.vi, 2026-11-08) - the Flavor
    # pylabview's MEASURE_DATA_FLAVOR names
    **{s + "waveform": ("MeasureData.%sWaveform" % f, "stdMeasureData") for s, f in (
        ("int8", "Int8"), ("int16", "Int16"), ("int32", "Int32"), ("int64", "Int64"),
        ("uint8", "UInt8"), ("uint16", "UInt16"), ("uint32", "UInt32"), ("uint64", "UInt64"),
        ("single", "Float32"), ("extended", "FloatExt"),
        ("complexsingle", "Complex64"), ("complexextended", "ComplexExt"))},
}
# the styles that make an IMAQ Image control NI Vision's IMAGE DISPLAY (a plugInDDO that DRAWS the
# image, where the plain refnum control shows only its name) - one per control NI ships in
# vi.lib\vision\Image Display Controls.llb. Written by the reader, accepted by the composer; NI's
# own export carries no style there.
#
# THE COMPOSER DOES NOT BUILD THE DISPLAY ITSELF. Its part, harvested from NI's Acquire Single
# Image (Snap).vi and placed with every object, type, image and plug-in field identical to the
# donor's (className ImageControl, nivision.dll, LoadImageControlVTable), composed a VI whose panel
# LabVIEW refused - `Cannot load front panel` (1013), "Going from good to bad after compiling" -
# while the same donor round-tripped through pylabview, even with the display's type swapped for the
# plain refnum, loaded executable (2026-11-17). So the control is composed as the plain IMAQ Image
# refnum, reported under `imageDisplay` in the report, and lvai_generate_vi REPLACES it with NI's
# .ctl through {LV.Control} Replace in LabVIEW - which gives exactly the object LabVIEW drops from
# the Vision palette. Measured: Replace + Save.Instrument on a composed VI, panel object plugInDDO
# typed IMAQ Image.ctl, still source-only, executable, runs.
# a combo box's style as the composer reads it - NI's AIXML has none (_set_combo_box)
# A Boolean CONTROL's MECHANICAL ACTION, as `style=`: bits 16-18 of its ddo objFlags. Measured
# 2026-11-29 (docs/aixml-reference.md, "Mechanical action"): six booleans set through VI Server
# `Mechanical Action` 0..5 (the dialog's order) and saved by LabVIEW, the flags read per LABEL; then
# each style composed and LabVIEW's `Mechanical Action` read back 0..5. 0x20000 is the latch bit in
# every latch variant (what lvai_running_vi and describe_vi `booleanActions` test). `latched` is NI's
# own spelling and stays 0x20000, what NI's converter writes; NI's palette Stop buttons carry 0x60000.
MECHANICAL_ACTIONS = {
    "switchWhenPressed": 0x00000,
    "switchWhenReleased": 0x40000,
    "switchUntilReleased": 0x10000,
    "latchWhenPressed": 0x20000,
    "latched": 0x20000,
    "latchWhenReleased": 0x60000,
    "latchUntilReleased": 0x30000,
}
# The front panel WINDOW BEHAVIOR, LVSR Flags12, measured 2026-11-29 (docs/vi-execution-settings.md):
# a bit set alone in a copy of one VI, LabVIEW's VI Server `Front Panel Window:Behavior` read back -
# WndBit0 4 (Modal), WndFloatUnk1 3 (Floating/Auto-Hide), WndFloatUnk1 + WndBit10 2 (Floating),
# none 1 (Default). NI's Error Code Dialog.vi carries WndBit0. A VI Server WRITE of the property
# answered no error and changed nothing on a VI in edit mode, so the file is the route.
WINDOW_BEHAVIORS = {
    "default": {"WndBit0": "0", "WndFloatUnk1": "0", "WndBit10": "0"},
    "floating": {"WndBit0": "0", "WndFloatUnk1": "1", "WndBit10": "1"},
    "floating/auto-hide": {"WndBit0": "0", "WndFloatUnk1": "1", "WndBit10": "0"},
    "modal": {"WndBit0": "1", "WndFloatUnk1": "0", "WndBit10": "0"},
}
MECHANICAL_ACTION_MASK = 0x70000

# The front panel WINDOW's place, size and scroll bars, as `<?lvmcp window left= top= width= height=
# scrollBars=?>` after </VI> (beside `behavior=`). left/top/width/height are VI Server's
# `Front Panel Window:Panel Bounds` - the content area a user sees; Window Bounds adds a frame
# LabVIEW draws and stores nowhere. Measured on LabVIEW 2026, 2026-12-01 (docs/aixml-reference.md,
# "Panel window"; experiments/fp-state-measure/patch_window.py, Read Panel Window.vi): the FPHb root's
# `origin` is the content's top-left on screen, written (LEFT, TOP); its `pBounds` is the panel area
# INCLUDING scroll bars that show - only its SIZE counts; Panel Bounds = origin + that size, less 17 px
# per dimension while the scroll bars show (10 NI VIs, 6 shown and 4 hidden, all exact). The top-level
# pane's `paneFlags` 0xC hides the scroll bars (VI Server Show Scroll Bars false; 396 of 400 NI VIs
# have neither bit, 4 both, none one); its parts 28 (content), 39 (vertical bar), 38 (horizontal) and
# 44 (corner) are laid out W' x H' = the pane less 17 where the bars show, the whole pane where they
# do not, and a hidden bar carries objFlags 0x8. With the bars hidden LabVIEW takes the panel size
# from part 28 - patching pBounds alone left the old size and LabVIEW's save wrote it back - so every
# one is written. LabVIEW's save also writes LVSR FrontPanel ShowScrollBar 0 (hidden) / 3 (shown).
WINDOW_GEOMETRY_KEYS = ("left", "top", "width", "height", "scrollBars")
WINDOW_KEYS = WINDOW_GEOMETRY_KEYS + ("behavior",)
WINDOW_SCROLL_BAR = 17          # px a shown scroll bar takes from the panel (Windows, LabVIEW 2026)
WINDOW_SCROLL_HIDDEN = 0xC      # paneFlags bits: both scroll bars hidden
WINDOW_MAX_SIZE = 16384         # px; pBounds is a 16-bit rectangle - a larger panel is a typo
WINDOW_MAX_POS = 16384          # |left|, |top| on any screen arrangement


def parse_window_trailer(attrs):
    """{key: value} of a `<?lvmcp window ...?>` trailer, checked: (behavior, geometry dict). Raises
    Unsupported naming the key - an unknown key or a value the composer cannot write is refused,
    never dropped (aixml_lint.py and AixmlCheck.cs refuse the same before the composer runs)."""
    behavior, geo = None, {}
    for k, v in attrs.items():
        if k == "behavior":
            behavior = next((b for b in WINDOW_BEHAVIORS if re.sub("[^a-z]", "", b) == re.sub("[^a-z]", "", v.lower())), None)
            if behavior is None:
                raise Unsupported("<?lvmcp window behavior=%r?>: not one of %s" % (v, ", ".join(sorted(WINDOW_BEHAVIORS))))
        elif k == "scrollBars":
            if v not in ("true", "false"):
                raise Unsupported('<?lvmcp window scrollBars=%r?>: write "true" or "false"' % v)
            geo[k] = v == "true"
        elif k in WINDOW_GEOMETRY_KEYS:
            if not re.fullmatch(r"-?\d+", v):
                raise Unsupported("<?lvmcp window %s=%r?>: not an integer (pixels)" % (k, v))
            n = int(v)
            if k in ("width", "height") and not 1 <= n <= WINDOW_MAX_SIZE:
                raise Unsupported("<?lvmcp window %s=%r?>: the panel's %s must be 1..%d px" % (k, v, k, WINDOW_MAX_SIZE))
            if k in ("left", "top") and abs(n) > WINDOW_MAX_POS:
                raise Unsupported("<?lvmcp window %s=%r?>: beyond +-%d px" % (k, v, WINDOW_MAX_POS))
            geo[k] = n
        else:
            raise Unsupported("<?lvmcp window %s=...?>: not a window setting the composer writes - known: %s"
                              % (k, ", ".join(WINDOW_KEYS)))
    return behavior, geo


def read_panel_window(fp):
    """The panel window of a front-panel heap as VI Server reads it: {left, top, width, height,
    scrollBars} (Panel Bounds; see WINDOW_GEOMETRY_KEYS above), or None when the heap has no top-level
    pane. With only ONE scroll bar hidden (no NI VI scanned has it) the size is not known: left/top only."""
    if fp is None:
        return None
    pane = fp.find("root/paneHierarchy")
    org, pb = fp.findtext("origin"), fp.findtext("pBounds")
    if pane is None or org is None or pb is None:
        return None
    left, top = [int(x) for x in org.strip("() ").split(",")][:2]
    t, l, b, r = lvheap.parse_bounds(pb)
    bits = int(pane.findtext("paneFlags") or 0) & WINDOW_SCROLL_HIDDEN
    win = {"left": left, "top": top}
    if bits in (0, WINDOW_SCROLL_HIDDEN):
        shown = bits == 0
        sb = WINDOW_SCROLL_BAR if shown else 0
        win.update(width=r - l - sb, height=b - t - sb, scrollBars=shown)
    return win


_SKELETON_WINDOW = []


def skeleton_window():
    """The panel window every composed VI gets without a trailer (the skeleton's: left 466, top 209,
    817 x 520, scroll bars shown). The reader leaves a window equal to it out of an export."""
    if not _SKELETON_WINDOW:
        path = os.path.join(OWN_PARTS, "skeleton", "skeleton_FPHb.xml")
        _SKELETON_WINDOW.append(read_panel_window(ET.parse(path).getroot()) if os.path.isfile(path) else None)
    return _SKELETON_WINDOW[0]


def window_trailer(win, behavior):
    """The `<?lvmcp window ...?>` trailer text for a read window and behavior, or "" when both are
    the composer's defaults - so an export of a composed VI that asked for neither carries none."""
    parts = []
    if win and win != skeleton_window():
        for k in ("left", "top", "width", "height"):
            if k in win:
                parts.append('%s="%d"' % (k, win[k]))
        if win.get("scrollBars") is False:
            parts.append('scrollBars="false"')
    if behavior:
        parts.append('behavior="%s"' % behavior)
    return "<?lvmcp window %s?>" % " ".join(parts) if parts else ""


def set_panel_window(fp, main, geo):
    """Write a panel window (left/top/width/height as Panel Bounds, scrollBars) into a front-panel heap
    and the LVSR record; a key geo leaves out keeps what the heap has. The pane's scroll position goes
    back to (0, 0), where the composer lays out the controls. Returns the window as written."""
    now = read_panel_window(fp)
    pane = fp.find("root/paneHierarchy")
    if now is None or pane is None:
        raise Unsupported("<?lvmcp window?>: the front panel has no top-level pane to size")
    win = dict(now)
    win.update(geo)
    if "width" not in win or "height" not in win:
        raise Unsupported("<?lvmcp window?>: the panel shows one scroll bar only - give width, height and scrollBars")
    shown = win["scrollBars"]
    sb = WINDOW_SCROLL_BAR if shown else 0
    W, H = win["width"] + sb, win["height"] + sb
    fp.find("origin").text = "(%d, %d)" % (win["left"], win["top"])
    rect = "(0, 0, %d, %d)" % (H, W)
    fp.find("pBounds").text = rect
    pane.find("bounds").text = rect
    pf = pane.find("paneFlags")
    pf.text = str((int(pf.text) | WINDOW_SCROLL_HIDDEN) if not shown else (int(pf.text) & ~WINDOW_SCROLL_HIDDEN))
    if pane.find("origin") is not None:
        pane.find("origin").text = "(0, 0)"
    w, h = win["width"], win["height"]
    S = WINDOW_SCROLL_BAR
    layout = {"28": (0, 0, h, w), "39": (0, w, h, w + S), "38": (h, 0, h + S, w), "44": (h, w, h + S, w + S)}
    for p in pane.find("partsList"):
        pid = p.findtext("partID")
        if pid not in layout or p.find("bounds") is None:
            continue
        p.find("bounds").text = lvheap.fmt_bounds(layout[pid])
        of = p.find("objFlags")
        if pid != "28" and of is not None:
            of.text = str((int(of.text) & ~0x8) if shown else (int(of.text) | 0x8))
    lvfp = main.find("LVSR/Section/FrontPanel") if main is not None else None
    if lvfp is not None and lvfp.get("ShowScrollBar") is not None:
        lvfp.set("ShowScrollBar", "3" if shown else "0")
    return win

# A front-panel control's VISIBLE and DISABLED state, as `visible=` and `disabled=` on Control and
# Indicator - NI's AIXML has neither (its schema is closed; lvai_generate_vi strips both on grpc and
# reports `frontPanelStateIgnored`). Measured on LabVIEW 2026, 2026-12-01 (docs/aixml-reference.md,
# "Visible and disabled"): the bits live in the CONTROL RECORD's own objFlags - the fPDCO's child
# `ddo` (stdNum, stdBool, stdString, ...), never the fPDCO's objFlags, which hold the pane bits
# 0x10000/0x200/0x80. 0x8 = not visible, 0x200 = Disabled, 0x280 = Disabled and Grayed Out. A
# TYPEDEF instance (ddo class typeDef, the holder) carries 0x8 on the HOLDER and 0x200/0x80 on its
# BODY - the element of the holder's partsList that is neither label nor annex: written on the
# holder LabVIEW reads them right, but its next save MOVES the disable bits to the body. Evidence:
# 316 shipping example VIs scanned, the 7 with bits agree with VI Server (Resizable Panel with
# Splitter Bars.vi three hidden strings 0x8; AF Worker Actor Core.vi Worker Type 0x200 -> Disabled 1;
# AF Customer Actor Core.vi Make Order 0x280 -> 2), and a patched VI loaded executable, read back
# as written, and kept every bit through LabVIEW's save (experiments/fp-state-measure).
FP_DISABLED = {"false": 0x000, "true": 0x200, "grayed": 0x280}
FP_VISIBLE = {"true": 0x000, "false": 0x008}
FP_DISABLED_MASK = 0x280
FP_HIDDEN_BIT = 0x008


def fp_state_wanted(el):
    """(hidden bits, disabled bits) an AIXML Control or Indicator asks for, None for an attribute
    it does not carry; refuses an unknown value by name (lvai_check_aixml refuses it first)."""
    out = []
    for attr, table in (("visible", FP_VISIBLE), ("disabled", FP_DISABLED)):
        v = el.get(attr)
        if v is None:
            out.append(None)
        elif v not in table:
            raise Unsupported("%s %r: %s=%r is not one of %s" % (el.tag, unescape(el.get("_name") or ""), attr, v,
                                                                 ", ".join('"%s"' % k for k in table)))
        else:
            out.append(table[v])
    return tuple(out)


def typedef_body(holder):
    """The BODY of a typedef holder (ddo class typeDef): the element of its own partsList that is
    neither its label nor its annex - a DBL typedef's stdNum, partID 8010 (measured 2026-12-01)."""
    parts = holder.find("partsList")
    for p in (parts if parts is not None else []):
        if p.get("class") not in (None, "label", "annex"):
            return p
    return None


# A TYPEDEF INSTANCE COMPOSED BOUND (`ctl=` on a Control, Indicator or Constant naming a typedef
# .ctl, 2026-12-05). Until that day the composer wrote the plain control and lvai_generate_vi
# replaced it through LabVIEW ({LV.Control} Replace, step controlLook) - a LabVIEW save, which a
# project pinned to an older LabVIEW could not take. Read off a VI LabVIEW bound itself (the plain
# probe Replace'd from Config.ctl and saved), field for field:
#   the fPDCO (a constant's bDConstDCO) is typed with the TypeDef - TypeDef{Cluster Nested,
#   labelled as the INSTANCE} + Label "Config.ctl";
#   its ddo becomes a HOLDER, class typeDef, the TypeDef typed too: the old label (masterPart
#   8010), on the diagram a glyph cosm, the BODY - the old ddo, partID 8010, typed with the inner
#   type WITHOUT its label, its own label a blank one - and the old annex;
#   TDCC in LIfp / LIbd names the .ctl and the holders' uids (LinkOffsetList), VICC in LIvi the
#   .ctl with the TypeDef as the .ctl defines it.
# Bound here: a typedef .ctl outside any library, holding no typedef of its own, of exactly the
# terminal's type. Anything else is composed plain and left to LabVIEW's Replace (reported as
# typedefNotBound, read by lvai_generate_vi). Not measured: a STRICT typedef, whose look LabVIEW
# takes from the .ctl - the body is the composer's own look.
TYPEDEF_BOUND_REPORT = "typedefBound "
TYPEDEF_NOT_BOUND_REPORT = "typedefNotBound "
_CTL_TYPEDEFS = {}


def ctl_typedef(path):
    """(the TypeDef a .ctl defines, its owner libraries, None) or (None, [], why not)."""
    try:
        st = os.stat(path)
    except OSError:
        return None, [], "the file does not exist"
    key = (os.path.normcase(os.path.abspath(path)), st.st_mtime_ns, st.st_size)
    if key in _CTL_TYPEDEFS:
        return _CTL_TYPEDEFS[key]
    tmp = tempfile.mkdtemp(prefix="ctl_")
    try:
        b = lvheap.Bundle(lvheap.extract(path, tmp))
        libs = [l.text.strip() for l in b.main.findall("LIBN/Section/Library") if (l.text or "").strip()]
        cons = b.main.find("CONP/Section/TypeDesc")
        tree = b.tree(b.flat_of_consolidated(int(cons.get("TypeID")))) if cons is not None else None
        if tree is None or tree.get("Type") != "TypeDef":
            result = (None, libs, "it is no typedef (a plain custom control)")
        else:
            result = (tree, libs, None)
    except Exception as ex:      # an unreadable file is composed plain, never a failed VI
        result = (None, [], "%s: %s" % (type(ex).__name__, str(ex)[:200]))
    finally:
        shutil.rmtree(tmp, ignore_errors=True)
    _CTL_TYPEDEFS[key] = result
    return result


def _type_shape(tree, top=True):
    """A type's structure for comparing a terminal with its .ctl: every attribute but layout and
    the outermost label (the instance's own)."""
    attrs = tuple(sorted((k, v) for k, v in tree.attrib.items()
                         if k not in ("Format", "Nested") and not k.startswith("ref.")
                         and not (top and k in ("Label", "HasLabel"))))
    kids = tuple(_type_shape(c, False) if c.tag == "TypeDesc" else (c.tag, tuple(sorted(c.attrib.items())))
                 for c in tree if isinstance(c.tag, str))
    return (attrs, kids)


def _set_obj_flags(rec, mask, bits):
    f = rec.find("objFlags")
    if f is None:
        if not bits:
            return
        # created as the record's FIRST child, where LabVIEW writes it (as the mechanical action)
        f = ET.Element("objFlags")
        rec.insert(0, f)
    f.text = str((int(f.text or 0) & ~mask) | bits)


def set_fp_state(ddo, hidden=None, disabled=None):
    """Write the visible/disabled bits onto a control record (FP_DISABLED above): 0x8 on the
    record itself, 0x200/0x80 on the record - or on a typedef holder's BODY, where LabVIEW's own
    save puts them. None leaves that state as the record has it; every other bit is kept."""
    if hidden is not None:
        _set_obj_flags(ddo, FP_HIDDEN_BIT, hidden)
    if disabled is not None:
        body = typedef_body(ddo) if ddo.get("class") == "typeDef" else None
        if body is not None:
            # the holder's own disable bits go: LabVIEW would read them, but its save moves them
            _set_obj_flags(ddo, FP_DISABLED_MASK, 0)
        _set_obj_flags(body if body is not None else ddo, FP_DISABLED_MASK, disabled)


def read_fp_state(ddo):
    """(visible, disabled) as AIXML spells them, None for the default (visible, enabled): 0x8 on
    the record; 0x200/0x80 on the record or, for a typedef holder, on its body - LabVIEW reads both."""
    flags = int(ddo.findtext("objFlags") or 0)
    dis = flags & FP_DISABLED_MASK
    if ddo.get("class") == "typeDef":
        body = typedef_body(ddo)
        if body is not None:
            dis |= int(body.findtext("objFlags") or 0) & FP_DISABLED_MASK
    disabled = "grayed" if dis == 0x280 else "true" if dis == 0x200 else None
    return ("false" if flags & FP_HIDDEN_BIT else None), disabled


# A front-panel control's CAPTION, as `caption="<text>"` (a SHOWN caption, the label HIDDEN - the
# convention vi.lib follows) and `caption="<text>" captionVisible="false"` (a hidden caption with
# its own text, the label as it is) on Control and Indicator; NI's AIXML has neither (stripped on
# grpc, `frontPanelStateIgnored`). Measured on LabVIEW 2026, 2026-12-01 (docs/aixml-reference.md,
# "Caption"): a caption is a PART of the control record's partsList - class `label`, partID 82, a
# copy of the label part (partID 16: masterPart, howGrow, image, colours, textRec with its mode)
# with its own text and bounds, placed IMMEDIATELY BEFORE the label part (7 of 7 LabVIEW-saved
# captions in 500 vi.lib and example VIs). Visibility is 0x8 in each part's objFlags: every SHOWN
# caption in vi.lib has its label hidden (3 of 3, VI Server agrees). Without a caption part VI
# Server answers Caption.Text = the label and Caption.Visible false - and READING Caption.Text
# creates a hidden caption part equal to the label that the next save writes, so such parts are
# noise the reader does not emit. A new part's uid comes from the composer's allocation over BOTH
# heaps: a first hand-made one took max(front-panel uids)+1, collided with a diagram signal, and
# LabVIEW died on load ("Insane Diagram(3) in BDHP", DAbort). The box sits at the label's top-left,
# the label's height, as wide as the text (the panel label's own width rule). On a TYPEDEF holder a
# caption box reaching beyond the HOLDER's bounds is "Insane Type Definition(102) ... {graphics}"
# on load, so the holder's bounds grow to contain it (measured: the same VI with the holder grown
# loaded and read clean); an ordinary control keeps its bounds, as LabVIEW's own save does.
CAPTION_PART_ID = "82"
LABEL_PART_ID = "16"
CAPTION_VISIBLE = ("true", "false")
CAPTION_PAD = 4          # Composer.FP_LABEL_PAD: a panel label's text advances + 4 px


def _label_parts(ddo):
    """(label part, caption part) of a control record - for a typedef the HOLDER's own parts."""
    parts = ddo.find("partsList")
    lab = cap = None
    for p in (parts if parts is not None else []):
        if p.get("class") == "label" and p.findtext("partID") == LABEL_PART_ID:
            lab = lab if lab is not None else p
        elif p.get("class") == "label" and p.findtext("partID") == CAPTION_PART_ID:
            cap = cap if cap is not None else p
    return lab, cap


def caption_wanted(el):
    """(text, shown) an AIXML Control or Indicator asks for, None without `caption`. Refuses an
    empty caption, an unknown captionVisible and captionVisible without a caption (lvai_check_aixml
    names them first). The text is a TEXT attribute: raw comma and colon, \\XX read as a description."""
    text, vis = el.get("caption"), el.get("captionVisible")
    name = unescape(el.get("_name") or "")
    if vis is not None and vis not in CAPTION_VISIBLE:
        raise Unsupported('%s %r: captionVisible=%r is not "true" or "false"' % (el.tag, name, vis))
    if text is None:
        if vis is not None:
            raise Unsupported("%s %r: captionVisible=%r without caption= - give the caption's text"
                              % (el.tag, name, vis))
        return None
    text = unescape(text)
    if not text:
        raise Unsupported('%s %r: caption="" - a caption needs text; omit caption= for none' % (el.tag, name))
    return text, vis != "false"


def _set_flag(part, bit, on):
    f = part.find("objFlags")
    if f is None:
        f = ET.Element("objFlags")
        part.insert(0, f)
    f.text = str((int(f.text or 0) & ~bit) | (bit if on else 0))


def set_caption(ddo, text, shown, alloc):
    """Give a control record a caption part (CAPTION_PART_ID above): a copy of its label part with
    partID 82, a uid from `alloc` (the composer's, unique over both heaps), its own text and box,
    inserted just before the label. Shown: the caption without 0x8 and the label with it; hidden:
    the caption with 0x8 and the label untouched. An existing caption part is reused."""
    parts = ddo.find("partsList")
    lab, cap = _label_parts(ddo)
    if lab is None or parts is None:
        raise Unsupported("caption %r: the control has no label part to copy" % text)
    if cap is None:
        cap = copy.deepcopy(lab)
        cap.set("uid", str(alloc()))
        cap.find("partID").text = CAPTION_PART_ID
        parts.insert(list(parts).index(lab), cap)
        parts.set("elements", str(len(list(parts))))
    tr = cap.find("textRec")
    txt = tr.find("text")
    if txt is None:
        txt = ET.Element("text")
        tr.insert(1, txt)
    txt.text = '"%s"' % lv_text(text)
    lb = lab.findtext("bounds")
    if lb:
        t, l, b, _ = lvheap.parse_bounds(lb)
        w = int(-(-text_width(text) // 1)) + CAPTION_PAD
        cap.find("bounds").text = lvheap.fmt_bounds((t, l, b, l + w))
        ob = ddo.find("bounds")
        if ddo.get("class") == "typeDef" and ob is not None:
            # a typedef holder must CONTAIN its caption, or LabVIEW logs it insane ({graphics})
            o = lvheap.parse_bounds(ob.text)
            ob.text = lvheap.fmt_bounds((o[0], o[1], max(o[2], o[0] + b), max(o[3], o[1] + l + w)))
    _set_flag(cap, FP_HIDDEN_BIT, not shown)
    if shown:
        _set_flag(lab, FP_HIDDEN_BIT, True)


def read_caption(ddo, label):
    """(caption, captionVisible) as AIXML spells them, None for none: a SHOWN caption part gives
    its text; a HIDDEN one only when its text differs from the label (`label`) - a hidden caption
    equal to the label is what reading Caption.Text through VI Server leaves behind, noise."""
    _, cap = _label_parts(ddo)
    if cap is None:
        return None, None
    t = cap.findtext("textRec/text")
    if t and len(t) > 1 and t.startswith('"') and t.endswith('"'):
        t = t[1:-1]
    text = "" if t in (None, "[NULL]") else lvheap.pylv_to_text(t.replace("&#x00;", ""))
    if not text:
        return None, None
    if not int(cap.findtext("objFlags") or 0) & FP_HIDDEN_BIT:
        return text, None
    return (text, "false") if text != label else (None, None)


# A numeric control's DISPLAY FORMAT, as `format="%.2f"` on a Control or Indicator; NI's AIXML has
# no such attribute (stripped on grpc, `frontPanelStateIgnored`). Measured on LabVIEW 2026,
# 2026-12-01 (docs/aixml-reference.md, "Display format"): the whole Display Format is ONE string,
# the `<format>` of the number-label part (class numLabel, partID 10) in the control record's
# partsList - for a typedef instance in its BODY's partsList (typedef_body). VI Server's
# `Numeric Text.Format String` equals the file's string on every top-level numeric compared (16
# VIs), and Format/Precision are derived from it (%.2f -> 0/2, %.2p -> 8/2 SI, %#.3g -> 9/3; text
# around the conversion such as `%.1f VA` is kept and maps onto neither). Strings patched in -
# %.2f, %.2p, %.1f VA, %#.3g, and %.3f, %_4g on typedef instances - loaded as written and LabVIEW's
# own save kept every one, no line in its log. 602 numerics in 232 vi.lib/example VIs carry 21
# distinct strings (%.0f 208, %#_g 135, %d 133, %#.6g 45, ...). Without `format` the composer
# keeps what it always wrote (adapt_numeric): %.0f for an integer, %#_g for floating point - the
# reader leaves exactly those out, so a plain export stays clean.
# Only a plain numeric (record class stdNum) of a real type takes it: an integer, single, double,
# extended, or a floating-point number with a unit. Complex, fixed-point, enums, rings, slides and
# knobs carry number labels of their own that were NOT measured, and are refused by name.
FORMAT_INT_TYPES = ("NumInt8", "NumInt16", "NumInt32", "NumInt64",
                    "NumUInt8", "NumUInt16", "NumUInt32", "NumUInt64")
FORMAT_FLOAT_TYPES = ("NumFloat32", "NumFloat64", "NumFloatExt")
FORMAT_DEFAULTS = {"int": "%.0f", "float": "%#_g"}
# a conversion LabVIEW's numeric format takes: flags, width, precision, then f e g d x o b u p - or
# a time format %<...>. Searched, not matched whole: LabVIEW keeps free text around it (`%.1f VA`)
FORMAT_CONVERSION = re.compile(r"%(?:<|[-+#0 ^_]*\d*(?:[._]\d+)?[fegdxobup])", re.IGNORECASE)
NUM_LABEL_PART_ID = "10"


def format_kind(tree):
    """"int" or "float" for a type that takes `format=`, None otherwise (a typedef by what it wraps)."""
    tree = typedef_inner(tree)
    t = (tree.get("Type") or "") if tree is not None else ""
    if t.startswith("Unit"):
        if tree.find("EnumLabel") is not None:
            return None         # an enum: a ring's number label, not measured
        t = "Num" + t[4:]
    return "int" if t in FORMAT_INT_TYPES else "float" if t in FORMAT_FLOAT_TYPES else None


def format_problem(fmt):
    """Why a format string is refused, None when it is taken. Deliberately minimal: a conversion
    must be in it, anything around it is LabVIEW's business."""
    if fmt == "":
        return 'format="" - a display format needs a conversion such as %.2f; omit format= for the default'
    if not FORMAT_CONVERSION.search(fmt):
        return ("format=%r has no numeric conversion - it needs %% plus one of f e g d x o b u p "
                "(%%.2f, %%#.3g, %%x, %%.2p ...) or a time format %%<...>" % fmt)
    return None


def format_wanted(el, tree):
    """The display format string an AIXML Control or Indicator asks for, None without `format`.
    Refuses an empty or conversion-less string and a type that has none (lvai_check_aixml names
    both first). A TEXT attribute: raw comma and colon, \\XX read as in a description."""
    fmt = el.get("format")
    if fmt is None:
        return None
    fmt = unescape(fmt)
    name = unescape(el.get("_name") or "")
    bad = format_problem(fmt)
    if bad:
        raise Unsupported("%s %r: %s" % (el.tag, name, bad))
    if format_kind(tree) is None:
        raise Unsupported("%s %r: format= is for a numeric control (integer, single, double, extended) - "
                          "a %s has no display format the composer writes" % (el.tag, name, el.get("type")))
    return fmt


def _num_label(ddo):
    """The number-label part of a plain numeric record (or a typedef holder's stdNum body), None
    for any other record."""
    owner = typedef_body(ddo) if ddo.get("class") == "typeDef" else ddo
    if owner is None or owner.get("class") != "stdNum":
        return None
    parts = owner.find("partsList")
    return next((p for p in (parts if parts is not None else [])
                 if p.get("class") == "numLabel" and p.findtext("partID") == NUM_LABEL_PART_ID), None)


def set_format(ddo, fmt, name=""):
    """Write a display format string into a numeric record's number label (FORMAT_DEFAULTS above)."""
    nl = _num_label(ddo)
    if nl is None:
        raise Unsupported("%r: format= needs a plain numeric control - this one is a %s, whose display "
                          "format is not measured (a slide, knob or ring)" % (name, ddo.get("class")))
    f = nl.find("format")
    if f is None:
        f = ET.SubElement(nl, "format")
    f.text = '"%s"' % lv_text(fmt)


def read_format(ddo, tree):
    """The display format as AIXML spells it, None for none: only for a type format_wanted takes,
    and only when it differs from what the composer writes without one (FORMAT_DEFAULTS)."""
    kind = format_kind(tree)
    nl = _num_label(ddo) if kind else None
    if nl is None:
        return None
    t = nl.findtext("format")
    if t and len(t) > 1 and t.startswith('"') and t.endswith('"'):
        t = t[1:-1]
    text = "" if t in (None, "[NULL]") else lvheap.pylv_to_text(t)
    # a string the composer would refuse is left out: a regeneration then falls back to the default
    # instead of failing whole
    return None if not text or text == FORMAT_DEFAULTS[kind] or format_problem(text) else text

COMBO_BOX_STYLES = ("Combo Box", "ComboBox")
# A control's LOOK, `look=` (issue #186, 2026-12-08): WHICH palette object of its class it is. A
# Boolean or a ring is one object class whatever the palette showed (stdBool, stdRing), and the
# look is the class's annex `rsrcID` - the palette object's STYLE ID, the value LabVIEW's own
# `New VI Object` style ring gives each name (read off that ring in vi.lib, 1 089 names; the Modern
# palette's 3dbool.mnu and 3dring.mnu list exactly these ids). Until that day the reader wrote no
# look and the composer built every Boolean as a Push Button (an LED as indicator) and every ring
# as a Text Ring: a Menu Ring came back with increment arrows and a Stop Button without STOP, in
# silence. The names are LabVIEW's style names; each has a part harvested from a real panel object
# (harvest_parts.py keys it `fpdco/<class>@<id>/...`). A name without its `(modern)` suffix is
# taken too. A Pict Ring is left out: its pictures are content, not a look.
CONTROL_LOOKS = {
    "Push Button": ("stdBool", 21001),
    "Rocker": ("stdBool", 21002),
    "Vert Rocker": ("stdBool", 21740),
    "Round LED (modern)": ("stdBool", 21012),
    "Square LED (modern)": ("stdBool", 21013),
    "Horizontal Toggle Switch (modern)": ("stdBool", 21700),
    "Vertical Toggle Switch (modern)": ("stdBool", 21005),
    "Slide Switch": ("stdBool", 21011),
    "Vertical Slide Switch (modern)": ("stdBool", 21741),
    "OK Button (modern)": ("stdBool", 21738),
    "Cancel Button (modern)": ("stdBool", 21739),
    "Stop Button": ("stdBool", 21230),
    "Text Ring (modern)": ("stdRing", 21601),
    "Menu Ring (modern)": ("stdRing", 21600),
}
# the look the composer builds with no look= - the class's default part, so the reader writes none
DEFAULT_LOOKS = {("stdBool", "ctl"): 21001, ("stdBool", "ind"): 21012,
                 ("stdRing", "ctl"): 21601, ("stdRing", "ind"): 21601}


def look_wanted(name):
    """(canonical name, class, style id) for a look= value, or None for one the composer does not
    know. `Menu Ring` is `Menu Ring (modern)`; case is ignored."""
    if not name:
        return None
    k = name.strip().lower()
    for full, (cls, rid) in CONTROL_LOOKS.items():
        if k in (full.lower(), full.lower().replace(" (modern)", "")):
            return full, cls, rid
    return None


def look_names():
    return ", ".join(sorted(CONTROL_LOOKS))


IMAGE_DISPLAY_STYLES = {
    "Image Display": "Image Display.ctl",
    "Image Display (Classic)": "Image Display (Classic).ctl",
    "Image Display (Silver)": "Image Display (Silver).ctl",
}
# type key (lvheap.type_key) -> the front-panel class of its object
DDO_OF_KEY = {v[0]: v[1] for v in SCALARS.values()}
DDO_OF_KEY.update({"Refnum.LVObjCtl": "stdRefNum", "Refnum.VisaRef": "stdRefNum", "Refnum.UsrDefndTag": "stdRefNum",
                   # NI Vision's IMAQ Image (a tag FLATTEN refnum): the same refnum object (2026-11-13)
                   "Refnum.UsrDefTagFlt": "stdRefNum",
                   "Refnum.IVIRef": "stdRefNum",
                   # an ACTIVEX refnum with its interface (NI's Excel - Write Table.vi, 2026-12-10)
                   "Refnum.AutoRef": "stdRefNum",
                   "Refnum.Queue": "stdRefNum",
                   # a MENU refnum in a cluster (MGI's Event Cluster) and an event registration
                   # or user event refnum on a pane: the same refnum object, retyped
                   "Refnum.Menu": "stdRefNum", "Refnum.EventReg": "stdRefNum", "Refnum.UserEvent": "stdRefNum",
                   # a USER-DEFINED refnum control (XML DOM, TDM storage ...): the harvested
                   # Refnum.UsrDefined refnum object, retyped (2026-11-08)
                   "Refnum.UsrDefined": "stdRefNum",
                   # a CLASS control or a class in a cluster (the 3D Math Plots' Display State):
                   # parts cut from NI's own udClassDDO objects (the XControl sweep, 2026-10-22)
                   "Refnum.UDClassInst": "udClassDDO",
                   "Picture": "stdPict", "MeasureData.Dynamicdata": "stdMeasureData"})


DOTNET_MSCORLIB = ", mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"
# .NET Framework parameter types a Constructor Node's terminal carries as a LabVIEW type
DOTNET_PARAM_TYPES = {"System.String": "string", "System.Int32": "int32", "System.Double": "double",
                      "System.Boolean": "bool", "System.Int16": "int16", "System.Int64": "int64",
                      "System.SByte": "int8", "System.Byte": "uint8", "System.UInt16": "uint16",
                      "System.UInt32": "uint32", "System.UInt64": "uint64", "System.Single": "single"}


def dotnet_vctp_name(aqn):
    """The assembly-qualified name as VCTP keeps it: Version zeroed, the rest as written."""
    return re.sub(r"Version=[0-9.]+", "Version=0.0.0.0", aqn.strip())


def _load_refnum_kinds():
    """parts/refnum-kinds.json: the BARE refnum kinds (a Refnum with nothing nested, no Ident, no
    TypeName) - TCP and UDP connections, the TLS configuration ... - each with its AIXML literal,
    pylabview's RefType spelling and the test that measured its wire. One code path serves them
    all; until 2026-12-10 every kind was a special case of its own in type_tree, DDO_OF_KEY, the
    wire admission and the reader (issues #192, #197, the TLS report)."""
    path = os.path.join(os.path.dirname(os.path.abspath(__file__)), "parts", "refnum-kinds.json")
    try:
        with open(path, encoding="utf-8") as f:
            return json.load(f).get("kinds", [])
    except (OSError, ValueError):
        return []


REFNUM_KINDS = _load_refnum_kinds()
BARE_REFNUM_BY_LITERAL = {k["literal"]: k for k in REFNUM_KINDS}
BARE_REFNUM_BY_REFTYPE = {k["refType"]: k for k in REFNUM_KINDS}
for _k in REFNUM_KINDS:
    DDO_OF_KEY.setdefault("Refnum." + _k["refType"], "stdRefNum")


def is_bare_refnum(tree):
    """True for a Refnum of a kind parts/refnum-kinds.json lists, with nothing nested in it."""
    return tree is not None and tree.get("Type") == "Refnum" \
        and tree.get("RefType") in BARE_REFNUM_BY_REFTYPE and not fields(tree) \
        and not tree.get("Ident") and not tree.get("TypeName")


def bare_refnum_admitted(ref_type):
    """A bare kind's WIRE is composed once a test measured it (`wire` in refnum-kinds.json).
    AIXML2VI_ADMIT_REFNUM (comma-separated RefTypes) admits one for a measurement only -
    learn_refnum_kind.py composes its probes with it."""
    kind = BARE_REFNUM_BY_REFTYPE.get(ref_type)
    if kind is None:
        return False
    return bool(kind.get("wire")) or ref_type in os.environ.get("AIXML2VI_ADMIT_REFNUM", "").split(",")


# LabVIEW's type codes; a signal's lastSignalKind is 0x100 | code for a scalar - measured
# 266 on double wires, 259 on int32, 289 on boolean in NI's own VIs.
TYPE_CODE = {"NumInt8": 0x01, "NumInt16": 0x02, "NumInt32": 0x03, "NumInt64": 0x04,
             "NumUInt8": 0x05, "NumUInt16": 0x06, "NumUInt32": 0x07, "NumUInt64": 0x08,
             "NumFloat32": 0x09, "NumFloat64": 0x0A, "NumFloatExt": 0x0B,
             "NumComplex64": 0x0C, "NumComplex128": 0x0D, "NumComplexExt": 0x0E,
             "Boolean": 0x21, "String": 0x30, "Path": 0x32}
INT_FMT = {"NumInt8": ">b", "NumInt16": ">h", "NumInt32": ">i", "NumInt64": ">q",
           "NumUInt8": ">B", "NumUInt16": ">H", "NumUInt32": ">I", "NumUInt64": ">Q"}


# lvheap's: a type its TypeTable cannot write (a raw descriptor a callee carries) is refused by the
# same name as everything else the composer cannot build (issue #140)
Unsupported = lvheap.RawTypeError


# The notes vi2aixml.py writes into an export when it LOST STRUCTURE: a diagram node it does not
# read, a wire with an end on such a node (dropped whole, so its other ends lose their source too), an
# In Place pair, a panel terminal it could not place. Composed anyway, such a document builds a
# DIFFERENT VI without a word - measured 2026-11-06 over every example of LabVIEW 2026: 32 of the 74
# composed free VIs that were broken carried these notes (a Call Library Function node left out, so
# the String Length beside it lost its input), and 69 that loaded EXECUTABLE carried them too - VIs
# that run and do less than their original. Notes about a VALUE (a constant not decoded) or an XNode
# read as its Call are not structural and pass. docs/aixml-backends.md.
_LOSSY_READER_NOTE = re.compile(
    r"^(diagram node of class \S+ \(uid \S+\) not read"
    r"|signal \S+ touches an unread terminal"
    r"|In Place pair \S+ not read"
    r"|Conditional Disable \S+ frame \d+: condition not read"
    r"|Call Library Function Node \S+: its library and function are not carried by AIXML"
    r"|Event Structure \S+: its wired timeout is not carried by AIXML"
    r"|Timed Loop \S+: its wired timing is not carried by AIXML"
    r"|Stacked Sequence \S+: its \d+ frames are written as one, as NI's export writes them"
    r"|\S+ '.*': its terminal was not found on a walked diagram)$")


def refuse_lossy_reader_export(text):
    """Refuse a vi2aixml export whose notes say it lost structure (_LOSSY_READER_NOTE)."""
    lost = [m.group(1).strip() for m in re.finditer(r"<!--\s*vi2aixml:\s*(.*?)\s*-->", text, re.S)]
    lost = [n for n in lost if _LOSSY_READER_NOTE.match(n)]
    if not lost:
        return
    kinds = collections.Counter(" ".join(re.sub(r"\(uid \S+\)|signal \S+", "", n).split()) for n in lost)
    raise Unsupported(
        "this document is a vi2aixml export that says it LOST STRUCTURE (%d note(s): %s) - composed, "
        "it would be a different VI than the one read. Edit that VI in place (pylv_apply), or write "
        "the missing part into the document and remove the note."
        % (len(lost), "; ".join("%s x%d" % (k, n) for k, n in kinds.most_common(4))))


_CALLEES = {}
_CALLEE_DIRS = []


def _cleanup_callees():
    import shutil
    for d in _CALLEE_DIRS:
        shutil.rmtree(d, ignore_errors=True)


import atexit  # noqa: E402
atexit.register(_cleanup_callees)


def _parent_from_link_info(cls_root):
    """The parent class NAME an older class file stores in NI.LVClass.ParentClassLinkInfo (issue
    #177), or None - lvheap.parent_link_info."""
    text = next((p.text or "" for p in cls_root.iter("Property")
                 if p.get("Name") == "NI.LVClass.ParentClassLinkInfo"), "")
    return lvheap.parent_link_info(text)[0]


def _extract_callee(path):
    """A callee's bundle, extracted once per process - a coverage run meets the same vi.lib VIs
    hundreds of times. A callee pylabview cannot read in 30 s (several Wovalab VIs hang it) is
    refused, and remembered as refused."""
    # keyed on the file's size and time too: in the server's resident worker (worker.py) this
    # cache outlives one compose, and a callee rebuilt since must be read again
    key = os.path.normcase(os.path.abspath(path))
    try:
        st = os.stat(resolve.materialize(path) or path)
        key = (key, st.st_size, st.st_mtime_ns)
    except OSError:
        pass
    got = _CALLEES.get(key)
    if got is None:
        try:
            # a member of an .llb CONTAINER has a virtual path through it; read its extracted file
            real = resolve.materialize(path) or path
            d = tempfile.mkdtemp(prefix="callee_")
            _CALLEE_DIRS.append(d)
            got = lvheap.extract(real, d, timeout=30)
        except RuntimeError as ex:
            got = ex
        _CALLEES[key] = got
    if isinstance(got, Exception):
        raise Unsupported("callee %s cannot be read: %s" % (os.path.basename(path), str(got).splitlines()[0][:400]))
    return got


def normalise_property_access(vi):
    """A Property Node field with no `read+`/`write+` prefix READS, as the AIXML reference says
    (and NI's converter takes it). Every site here partitions on "+", so a bare `Disabled` became
    the property '' - "LV.Boolean declares no property ''" in a CLD benchmark build, 2026-11-17.
    Rewritten once, at load, to the explicit `read+` form."""
    for el in vi.iter("Node"):
        if el.get("_name") != "Property Node" or not el.get("fields"):
            continue
        parts = split_top(el.get("fields"))
        fixed = [p if (not p or "+" in p) else "read+" + p for p in parts]
        if fixed != parts:
            el.set("fields", ",".join(fixed))


TUNNEL_ID_RE = re.compile(r"(In|Out|Local)[1-9][0-9]*")


def refuse_bad_tunnel_ids(vi):
    """A Tunnel's `_id` IS its direction: every site here reads `startswith("In")` as input and
    anything else as output. NI's schema allows only `(In|Out)[1-9][0-9]*` (stacked-sequence
    locals add `LocalN`); gRPC refuses anything else at the schema. The composer took `_id="iFD"`
    as an OUTPUT and failed far later with "case tunnel iFD: no typed wire reaches it" - a CLD
    benchmark build lost a regeneration cycle to it, 2026-11-18. Refused here, by name, first."""
    bad = [(el.get("uid"), el.get("_id")) for el in vi.iter("Tunnel")
           if not TUNNEL_ID_RE.fullmatch(el.get("_id") or "")]
    if bad:
        raise Unsupported(
            "Tunnel _id %s: a tunnel's _id must be In<n> (input) or Out<n> (output), n from 1 - "
            "the prefix IS the direction (NI's schema: (In|Out)[1-9][0-9]*)"
            % ", ".join("%r (uid %s)" % (i or "", u) for u, i in bad[:5]))


def split_top(s, sep=","):
    """Split at `sep` outside braces and brackets."""
    out, depth, cur = [], 0, []
    for ch in s:
        if ch in "{[":
            depth += 1
        elif ch in "}]":
            depth -= 1
        if ch == sep and depth == 0:
            out.append("".join(cur))
            cur = []
        else:
            cur.append(ch)
    out.append("".join(cur))
    return out


def split_field(s):
    """'array.2{double}.Readings' -> ('array.2{double}', 'Readings'); 'double' -> ('double', None).
    The type is read greedily - a word, an optional .N after `array`, an optional {...} (two of
    them after `ref`: ref{UserEvent}{bool.stop}) - and whatever follows a '.' is the label, which
    may itself contain anything."""
    m = re.match(r"[A-Za-z0-9_]+", s)
    if not m:
        raise Unsupported("unreadable type %r" % s)
    i = m.end()
    if m.group(0) == "array":
        m2 = re.match(r"\.(\d+)(?=\{)", s[i:])
        if m2:
            i += m2.end()
    # a refnum that holds a type - ref{Queue|UserEvent|Notifier}{T}, ref{LV.X}{T} - carries its
    # payload in a SECOND brace group; read with one, a cluster of user events (the helper loop's
    # events typedef, cluster{ref{UserEvent}{bool.stop}.stop}) was refused as unreadable
    # (2026-10-26) while the same refnum composed as a top-level control
    # (also a strictly typed refnum, ref{LV.SceneGraphDisplay}{ref{LV.SceneNode}}, as a queue's
    # element - NI's 3D Picture Control VIs)
    for _ in range(2 if m.group(0) == "ref" else 1):
        if not (i < len(s) and s[i] == "{"):
            break
        depth = 0
        for j in range(i, len(s)):
            depth += {"{": 1, "}": -1}.get(s[j], 0)
            if depth == 0:
                i = j + 1
                break
    rest = s[i:]
    if rest and not rest.startswith("."):
        raise Unsupported("unreadable type %r" % s)
    return s[:i], (unescape(rest[1:]) if rest else None)


ENUM_BASE = {"uint8": "UnitUInt8", "uint16": "UnitUInt16", "uint32": "UnitUInt32"}

DDO_OF_KEY.update({"FixedPoint": "stdNum", "FixedPoint.ov": "stdNum", "UnitFloat64": "stdNum", "UnitFloat32": "stdNum", "UnitInt32": "stdNum", "UnitInt16": "stdNum"})


# a numeric WITH A PHYSICAL UNIT: the Unit- type with one PhysUnit per SI base unit (Val1 the base,
# Val2 the exponent as a u16) - what vi2aixml.unit_text reads, written back. Bases as measured
# there: 2 s, 3 m, 4 kg, 6 temperature (NI's export: Cdeg). double{m^-3 kg} is base 3 at -3 and
# base 4 at 1 (NI's Map Collection example, 2026-12-10)
UNIT_BASE = {"double": "UnitFloat64", "single": "UnitFloat32", "int32": "UnitInt32", "int16": "UnitInt16"}


# FIXED POINT with its word lengths: fixed{+/-,16,8} (sign, word length, integer word length) and
# fixed{+/-,16,8,ov} with the overflow status - LabVIEW's own <+/-, 16, 8> notation. NI's export
# writes `fixed` bare, its word lengths dropped, so that spelling stays refused. In VCTP:
# FixedPoint, DataEncoding 1 signed / 0 unsigned, Field1E the word length, Field20 the integer word
# length, AllocOv the overflow status, and three Ranges (min, max, delta), each a mantissa times
# 2^(Prop3 - Prop2), Prop2 the mantissa's bit length and Prop1 1 for a negative one - read off
# LabVIEW's own <+/-, 6, 3>, <+, 10, 4> and <+/-, 32, 16> (2026-12-10). A value is the integer
# value * 2^(WL - IWL), eight bytes two's complement, then one flag byte with the overflow status.
FIXED_RE = re.compile(r"fixed\{\s*(\+/-|\+)\s*,\s*(\d+)\s*,\s*(-?\d+)\s*(,\s*ov\s*)?\}$")


def fixed_params(tree):
    return (tree.get("DataEncoding") == "1", int(tree.get("Field1E")), int(tree.get("Field20")),
            tree.get("AllocOv") == "1")


def fixed_literal(tree):
    signed, wl, iwl, ov = fixed_params(tree)
    return "fixed{%s,%d,%d%s}" % ("+/-" if signed else "+", wl, iwl, ",ov" if ov else "")


def _fixed_range(mant, exp):
    """One Range element: value = mant * 2^(exp - bits(mant))."""
    neg = mant < 0
    bits = 1 if mant in (0, -1) else abs(mant).bit_length()
    raw = mant & 0xFFFFFFFFFFFFFFFF
    el = ET.Element("Range", {"Prop1": "1" if neg else "0", "Prop2": str(bits), "Prop3": str(exp)})
    el.text = "%r (0x%016X)" % (struct.unpack(">d", struct.pack(">Q", raw))[0], raw)
    return el


def fixed_type(text):
    m = FIXED_RE.match(text.strip())
    if not m:
        return None
    signed, wl, iwl, ov = m.group(1) == "+/-", int(m.group(2)), int(m.group(3)), bool(m.group(4))
    if not 1 <= wl <= 64:
        raise Unsupported("fixed point word length %d is outside 1..64" % wl)
    el = ET.Element("TypeDesc", {"Type": "FixedPoint", "DataVersion": "1", "RangeFormat": "1",
                                 "DataEncoding": "1" if signed else "0", "DataEndianness": "0",
                                 "DataUnit": "3", "AllocOv": "1" if ov else "0", "LeftovFlags": "2",
                                 "Field1E": str(wl), "Field20": str(iwl), "Format": "inline"})
    if signed:
        el.append(_fixed_range(-1, iwl))                               # -2^(iwl-1)
        el.append(_fixed_range((1 << (wl - 1)) - 1, iwl - 1))
    else:
        el.append(_fixed_range(0, 1))
        el.append(_fixed_range((1 << wl) - 1, iwl))
    el.append(_fixed_range(1, iwl - wl + 1))                           # delta 2^-(wl-iwl)
    return el


def fixed_hex(tree, value):
    from fractions import Fraction
    signed, wl, iwl, ov = fixed_params(tree)
    try:
        q = Fraction(str(value).strip() or "0")
    except ValueError:
        raise _bad_literal(tree, value, "a fixed-point value is a number")
    raw = round(q * (1 << (wl - iwl)) if wl >= iwl else q / (1 << (iwl - wl)))
    lo, hi = (-(1 << (wl - 1)), (1 << (wl - 1)) - 1) if signed else (0, (1 << wl) - 1)
    if not lo <= raw <= hi:
        raise _bad_literal(tree, value, "outside the range of %s" % fixed_literal(tree))
    return struct.pack(">Q", raw & 0xFFFFFFFFFFFFFFFF).hex().upper() + ("00" if ov else "")


def fixed_text(tree, b, pos):
    """(decimal text, next position) of a flattened fixed-point value."""
    from fractions import Fraction
    signed, wl, iwl, ov = fixed_params(tree)
    raw = struct.unpack(">Q", b[pos:pos + 8])[0]
    raw &= (1 << wl) - 1
    if signed and raw >= 1 << (wl - 1):
        raw -= 1 << wl
    q = Fraction(raw) / (1 << (wl - iwl)) if wl >= iwl else Fraction(raw * (1 << (iwl - wl)))
    d = q.numerator / q.denominator
    text = repr(d) if Fraction(d) == q else str(q)
    if text.endswith(".0"):
        text = text[:-2]
    return text, pos + 8 + (1 if ov else 0)


# the symbol a UNIT LABEL shows per base; temperature's is to be measured (NI's export spells the
# TYPE Cdeg, which need not be a label LabVIEW accepts). Bases 0, 1, 5, 7, 8 since 2026-12-14
# (vi2aixml.PHYS_UNITS says how they were settled)
UNIT_SYMBOL = {0: "rad", 1: "sr", 2: "s", 3: "m", 4: "kg", 5: "A",
               6: os.environ.get("AIXML2VI_TEMP_UNIT", "K"), 7: "mol", 8: "cd"}


def unit_label_text(tree):
    """`m^-3 kg` for a Unit type's PhysUnits, in base order, exponent 1 bare."""
    out = []
    for u in sorted(tree.findall("PhysUnit"), key=lambda u: int(u.get("Val1") or 0)):
        sym = UNIT_SYMBOL.get(int(u.get("Val1") or -1))
        if sym is None:
            return None
        e = int(u.get("Val2") or 1)
        e = e - 0x10000 if e >= 0x8000 else e
        out.append(sym if e == 1 else "%s^%d" % (sym, e))
    return " ".join(out)


def phys_units(text):
    """[(base, exponent)] of `m^-3 kg`, or None when a name is no measured base."""
    import vi2aixml
    by_name = {v: k for k, v in vi2aixml.PHYS_UNITS.items()}
    out = []
    for tok in text.split():
        mt = re.fullmatch(r"([A-Za-z]+)(?:\^(-?\d+))?", tok)
        if not mt or mt.group(1) not in by_name:
            return None
        out.append((by_name[mt.group(1)], int(mt.group(2) or 1)))
    return sorted(out) or None


# AIXML's refnum kind -> VCTP's RefType, for the refnums that hold a data type
REFNUM_CONTAINERS = {"Queue": "Queue", "UserEvent": "UserEvent", "Notifier": "NotifierRef",
                     # a DATALOG file refnum and a DATA VALUE REFERENCE hold their record / value
                     # type the same way - ref{DataLog}{T}, ref{DataValue}{T} as NI's export
                     # writes them; VCTP Refnum DataLog, Refnum DataValueRef IsExternal 0x00
                     # (Close WDT Array Dlog File+.vi, the VI Analyzer's Session Handle.ctl; the
                     # vi.lib sweep refused 181 VIs on DataLog and 51 on a DVR typedef, 2026-11-08)
                     "DataLog": "DataLog", "DataValue": "DataValueRef"}
# VCTP attributes a container refnum carries between RefType and Format
REFNUM_EXTRA_ATTRS = {"DataValueRef": (("IsExternal", "0x00"),)}


# the classes of the element whose type is being read, in the order its ref{UDClassInst}s appear -
# from the reader's <?lvmcp classes?> after </VI>; type_tree's top-level call restarts the count
_CLASS_CTX = {"names": [], "i": 0}
# from the reader's <?lvmcp xctlrefs?>: the XControl each VI Server refnum of the type is typed to
_XCTL_CTX = {"items": [], "i": 0}
# an XControl's link stamp (GILinkProp5), read off a VI that links it; unknown ones are 0
XCTL_STAMPS = {}


def _xctl_apply(el):
    """Type the next VI Server refnum to its XControl, when the reader named one: HasItem 1,
    ItmIdent LVXC and the Item texts after any nested type, as VCTP holds 3DPC_SurfacePlot.xctl's
    refnum in Gaussian surface data.vi. A plain ref{LV.Control} wired into an XControl-typed
    terminal was "Wire: Class conflict"."""
    i = _XCTL_CTX["i"]
    if i >= len(_XCTL_CTX["items"]):
        return el
    _XCTL_CTX["i"] = i + 1
    own = _XCTL_CTX["items"][i]
    if own:
        attrs = [(k, v) for k, v in el.attrib.items() if k not in ("HasItem", "ItmIdent", "Format", "Label")]
        rest = [(k, el.get(k)) for k in ("Format", "Label") if el.get(k) is not None]
        el.attrib.clear()
        for k, v in attrs + [("HasItem", "1"), ("ItmIdent", "LVXC")] + rest:
            el.set(k, v)
        for text in own.split(";"):
            ET.SubElement(el, "Item", {"Text": text})
    return el


def class_ref_type(qual):
    """A class refnum as VCTP writes it - NI's Light Color Read.vi: Refnum UDClassInst,
    Field0 0x0000, MultiItem 1, one Item per step of the qualified name."""
    el = ET.Element("TypeDesc", {"Type": "Refnum", "RefType": "UDClassInst", "Field0": "0x0000",
                                 "MultiItem": "1", "Format": "inline"})
    for q in qual.split(":"):
        ET.SubElement(el, "Item", {"Text": q})
    return el


def type_tree(aixml_type, label=None, constant=False, _top=True):
    """AIXML's type grammar -> an inlined TypeDesc tree as VCTP writes it:
    scalars, cluster{T.name,...}, array{T} / array.N{T}, enums uintN{a,b,c}."""
    if _top:
        _CLASS_CTX["i"] = 0
        _XCTL_CTX["i"] = 0
    aixml_type = aixml_type.strip()
    if aixml_type.replace(" ", "") == "ref{UDClassInst}" and _CLASS_CTX["i"] < len(_CLASS_CTX["names"]):
        el = class_ref_type(_CLASS_CTX["names"][_CLASS_CTX["i"]])
        _CLASS_CTX["i"] += 1
        if label:
            el.set("Label", label)
        return el
    if aixml_type == "ref{Menu}":
        # a MENU refnum, as NI writes one (ref{Menu}) and VCTP holds it: a bare Refnum Menu -
        # inside MGI's Event Cluster typedef (Path Selector XControl, 2026-10-22)
        el = ET.Element("TypeDesc", {"Type": "Refnum", "RefType": "Menu", "Format": "inline"})
        if label:
            el.set("Label", label)
        return el
    ma = re.fullmatch(r"ref\{ActiveX\}\{([^{}]+)\}", aixml_type)
    if ma:
        # an ACTIVEX refnum of one interface: ref{ActiveX}{01=<type library>;02=<coclass>;
        # 04=<interface>;kind=<Field24>}, the GUIDs as pylabview spells VCTP's AutoRef items
        # (NI's Excel - Write Table.vi: Excel._Application has 01, 02 and 04, Field24 2; a
        # Workbook from Add only 01 and 04, Field24 5) - measured 2026-12-10
        kv = dict(x.split("=", 1) for x in ma.group(1).split(";") if "=" in x)
        el = ET.Element("TypeDesc", {"Type": "Refnum", "RefType": "AutoRef", "RefFlags": "0x01",
                                     "Field20": "1", "Field24": kv.pop("kind", "2"), "Format": "inline"})
        if label:
            el.set("Label", label)
        for uid in sorted(kv, key=lambda k: int(k, 16)):
            ET.SubElement(el, "Item", {"UID": "0x%02X" % int(uid, 16), "ClassID": kv[uid].strip("{}")})
        return el
    md = re.fullmatch(r"ref\{DotNet\}\{(.+)\}", aixml_type, re.S)
    if md:
        # a .NET REFNUM of one class: ref{DotNet}{<assembly-qualified name>}. VCTP holds it with
        # the assembly's Version zeroed (NI's Task Monitor Using .NET Objects.vi: 4.0.0.0 in the
        # constructor's dnetItemInfo, 0.0.0.0 in the type), dNetFlags 0x00 (2026-12-10)
        el = ET.Element("TypeDesc", {"Type": "Refnum", "RefType": "DotNet", "dNetFlags": "0x00",
                                     "dNetTypeName": dotnet_vctp_name(md.group(1)), "Format": "inline"})
        if label:
            el.set("Label", label)
        return el
    mb = re.fullmatch(r"ref\{(\w+)\}", aixml_type)
    if mb and mb.group(1) in BARE_REFNUM_BY_LITERAL:
        # a BARE refnum kind (parts/refnum-kinds.json) as a control, indicator, constant or
        # cluster element: VCTP holds a Refnum of that RefType with nothing nested (TCP Listen.vi,
        # UDP Get Raw Net Object.vi, Connect to TLS Server.vi). TCP and UDP were special cases
        # here until 2026-12-10 (issue #197); NI's own exporter's spelling is not measured - the
        # reader writes this one back.
        el = ET.Element("TypeDesc", {"Type": "Refnum", "RefType": BARE_REFNUM_BY_LITERAL[mb.group(1)]["refType"],
                                     "Format": "inline"})
        if label:
            el.set("Label", label)
        return el
    me = re.fullmatch(r"ref\{EventReg\}\{(.*)\}", aixml_type, re.S)
    if me:
        # an EVENT REGISTRATION refnum of USER EVENTS, as a subVI's terminal carries one: Refnum
        # EventReg around each event's refnum, which carries the code Register For Events writes
        # for a user event (CField0 0x0001, CField2 0x0000, CField4 0x03E8). Other events need
        # their measured codes and stay refused here
        el = ET.Element("TypeDesc", {"Type": "Refnum", "RefType": "EventReg", "Field0": "0x0000", "Format": "inline"})
        for item in split_top(me.group(1)):
            t, lab = split_field(item)
            kid = type_tree(t, lab, _top=False)
            if kid.get("RefType") != "UserEvent":
                raise Unsupported("type %r: only user events are composable in an event registration" % aixml_type)
            for k, v in (("ref.CField0", "0x0001"), ("ref.CField2", "0x0000"), ("ref.CField4", "0x03E8")):
                kid.set(k, v)
            el.append(kid)
        if label:
            el.set("Label", label)
        return el
    mq = re.fullmatch(r"ref\{(Queue|UserEvent|Notifier|DataLog|DataValue)\}\{(.*)\}", aixml_type, re.S)
    if mq:
        # a QUEUE refnum, as NI's exporter writes one - ref{Queue}{<element type>.<label>} - and
        # VCTP holds it: Refnum Queue around the element's type (the ATM build's producer and
        # consumer could only share a NAMED queue without it, 2026-10-12). A USER EVENT and a
        # NOTIFIER are written the same way and held the same way, Refnum UserEvent and Refnum
        # NotifierRef around their data type - as a subVI's CONTROL they were refused here, and the
        # two LayoutCheck subVIs that take them went to NI's service (2026-10-16)
        t, lab = split_field(mq.group(2))
        rt = REFNUM_CONTAINERS[mq.group(1)]
        el = ET.Element("TypeDesc", dict([("Type", "Refnum"), ("RefType", rt)] +
                                         list(REFNUM_EXTRA_ATTRS.get(rt, ())) + [("Format", "inline")]))
        el.append(type_tree(t, lab, _top=False))
        if label:
            el.set("Label", label)
        return el
    ms = re.fullmatch(r"ref\{(LV\.[A-Za-z0-9_]+)\}\{(.*)\}", aixml_type, re.S)
    if ms:
        # a STRICTLY TYPED control refnum - ref{LV.WaveformChart}{double}, as NI's exporter writes
        # a subVI's chart reference terminal: the class's plain refnum with the control's data type
        # nested, unlabelled - VCTP of NI's Control References example's Helper - Modify Chart.vi
        # (CtlFlags 0x0017 around a bare NumFloat64), the shape control_ref_type gives a VI Server
        # Reference node (2026-10-20)
        el = refnum_type(ms.group(1))
        n = _XCTL_CTX["i"]
        _XCTL_CTX["i"] += 1         # pre-order: this refnum before the ones its type nests
        t, _ = split_field(ms.group(2))
        el.append(lvheap.strip_label(type_tree(t, _top=False)))
        after = _XCTL_CTX["i"]
        _XCTL_CTX["i"] = n
        _xctl_apply(el)
        _XCTL_CTX["i"] = after
        if label:
            el.set("Label", label)
        return el
    m = re.match(r"([A-Za-z0-9_]+)(?:\.(\d+))?\{(.*)\}$", aixml_type, re.S)
    if m and m.group(1) == "cluster":
        el = ET.Element("TypeDesc", {"Type": "Cluster", "Format": "inline"})
        for item in split_top(m.group(3)):
            t, lab = split_field(item)
            el.append(type_tree(t, lab, _top=False))
    elif m and m.group(1) == "array":
        el = ET.Element("TypeDesc", {"Type": "Array", "Format": "inline"})
        for _ in range(int(m.group(2) or 1)):
            ET.SubElement(el, "Dimension", {"Flags": "0x00FF", "FixedSize": "0xFFFFFF"})
        t, lab = split_field(m.group(3))
        el.append(type_tree(t, lab, _top=False))
    elif m and m.group(1) in ("map", "set") and m.group(2) is None:
        # a MAP or SET: map{<key type>.<label>,<value type>.<label>}, set{<element type>}, as the
        # reader writes them (lvheap.Bundle's collections). VCTP holds them RAW - TypeTable
        # writes the descriptor (issue #140); nested in a cluster or an array they compose too
        items = split_top(m.group(3))
        kind = "Map" if m.group(1) == "map" else "Set"
        if len(items) != (2 if kind == "Map" else 1):
            raise Unsupported("type %r: a %s takes %s" % (aixml_type, m.group(1),
                              "a key and a value type" if kind == "Map" else "one element type"))
        el = ET.Element("TypeDesc", {"Type": kind, "Format": "inline"})
        for item in items:
            t, lab = split_field(item)
            el.append(type_tree(t, lab, _top=False))
    elif m and m.group(1) == "function" and m.group(2) is None and "{" in m.group(3):
        # a CONNECTOR PANE, NI's literal for Call By Reference's type= and a strictly typed VI
        # refnum: function{<pattern>,<flags per slot>{<type.label per slot>}}, hex, `void` for an
        # unused slot - VCTP's Function with one Flags-carrying entry per slot (Gaussian surface
        # data.vi, FuncFlags 0x300 on both)
        head, _, body = m.group(3).partition("{")
        if not body.endswith("}"):
            raise Unsupported("unreadable function type %r" % aixml_type)
        nums = [x.strip() for x in head.split(",")]
        items = split_top(body[:-1])
        if len(nums) != len(items) + 1:
            raise Unsupported("function type %r: %d flags for %d slots" % (aixml_type, len(nums) - 1, len(items)))
        el = ET.Element("TypeDesc", {"Type": "Function", "FuncFlags": "0x300", "Pattern": "0x%X" % int(nums[0], 16),
                                     "HasThrall": "0", "Format": "inline"})
        for flag, item in zip(nums[1:], items):
            if item.strip() == "void":
                kid = ET.Element("TypeDesc", {"Type": "Void", "Format": "inline"})
            else:
                t, lab = split_field(item)
                kid = type_tree(t, lab, _top=False)
            kid.set("ref.Flags", "0x%04X" % int(flag, 16))
            el.append(kid)
    elif m and m.group(1) == "fixed" and m.group(2) is None and fixed_type(aixml_type) is not None:
        el = fixed_type(aixml_type)
    elif m and m.group(1) in UNIT_BASE and m.group(2) is None and phys_units(m.group(3)):
        el = ET.Element("TypeDesc", {"Type": UNIT_BASE[m.group(1)], "Prop1": "0", "Format": "inline"})
        for base, exp in phys_units(m.group(3)):
            ET.SubElement(el, "PhysUnit", {"Val1": str(base), "Val2": str(exp & 0xFFFF)})
    elif m and m.group(1) in ENUM_BASE and m.group(2) is None:
        # an enum is the unit-typed integer with one EnumLabel per item (measured: UnitUInt16
        # with Off/On/Auto for uint16{Off,On,Auto})
        el = ET.Element("TypeDesc", {"Type": ENUM_BASE[m.group(1)], "Prop1": "0", "Format": "inline"})
        for item in split_top(m.group(3)):
            ET.SubElement(el, "EnumLabel").text = unescape(item)
    elif m and m.group(1) == "ref" and m.group(2) is None:
        # A CONSTANT of a control class (ref{LV.Cluster} as To More Specific Class' target) is a
        # PLAIN refnum: measured on NI's converter's own build of lvai_typedef_bind.xml, the type is
        # Refnum LVObjCtl CtlFlags 0x001E with nothing nested and the heap object an ordinary
        # stdRefNum - the nested object refnum-classes.tsv records belongs to front-panel CONTROLS.
        el = refnum_type(m.group(3), plain_class=constant)
        if el.get("RefType") == "LVObjCtl":
            _xctl_apply(el)
    elif m and m.group(1) == "tag" and m.group(2) is None:
        # tag{N}: an I/O name control - N is pylabview's TAG_TYPE (13 a DAQmx terminal, 14 a
        # DAQmx physical channel, 2 the old DAQ channel), read off an AIXML-generated probe
        name = TAG_TYPES.get(m.group(3).strip())
        if name is None:
            raise Unsupported("type %r is not composable yet" % aixml_type)
        el = ET.Element("TypeDesc", {"Type": "Tag", "Prop1": "0xFFFFFFFF", "TagType": name, "Format": "inline"})
        el.append(_void_variant())
    elif aixml_type == "picture":
        el = ET.Element("TypeDesc", {"Type": "Picture", "Prop1": "0xFFFFFFFF", "Format": "inline"})
    elif aixml_type == "dynamicdata":
        el = ET.Element("TypeDesc", {"Type": "MeasureData", "Flavor": "Dynamicdata", "Format": "inline"})
    elif aixml_type == "string{utf8}":
        # a UTF-8 string: the string type with Bit3 set, as VCTP holds it and NI's export spells
        # it (Multilingual Temperature Monitor.vi, 2026-11-06)
        el = ET.Element("TypeDesc", {"Type": "String", "Prop1": "0xFFFFFFFF", "Format": "inline", "Bit3": "1"})
    elif aixml_type in SCALARS:
        t, _ = SCALARS[aixml_type]
        if t.startswith("MeasureData."):
            el = ET.Element("TypeDesc", {"Type": "MeasureData", "Flavor": t.split(".", 1)[1], "Format": "inline"})
        else:
            el = ET.Element("TypeDesc", {"Type": t})
            if t not in ("Boolean", "LVVariant"):
                el.set("Prop1", "0xFFFFFFFF" if t in ("String", "Path") else "0")
            el.set("Format", "inline")
    else:
        raise Unsupported("type %r is not composable yet" % aixml_type)
    if label:
        el.set("Label", label)
    return el


_REF_CLASSES = None
EMPTY_STR_SECTION = ('<Section Index="0" Format="inline"><LVVariant HasVarItem2="1" VarType2="0" '
                     'Version="auto"><DataType Index="0" Type="Void" Format="inline" />'
                     '<DataFill><Void /></DataFill></LVVariant></Section>')
TAG_TYPES = {"1": "SharedVarCtl", "2": "DAQChannelOld", "3": "IVILogicalName", "4": "VISArsrcName",
             "5": "UserDefined", "7": "FldPointIOPoint", "8": "MotionResource", "9": "DAQmxTaskName",
             "10": "DAQmxChannel", "11": "DAQmxScaleName", "12": "DAQmxDeviceName", "13": "DAQmxTerminal",
             "14": "DAQmxPhysChannel", "16": "DAQmxSwitch"}


def _void_variant():
    v = ET.Element("LVVariant", {"Index": "0", "HasVarItem2": "1", "VarType2": "0", "Version": "auto"})
    ET.SubElement(v, "DataType", {"Index": "0", "Type": "Void", "Format": "inline"})
    return v


_CONTROL_EVENTS = None


def control_events():
    """'<VI Server class>|<event>' -> what LabVIEW wrote for that event registered DYNAMICALLY on
    a reference of that class, in its own saves: the registration item's code (its CField2 and
    CField4), the item dco's objFlags, the frame's EventSpec fields and the event's data cluster.
    parts/control-events.json, built by build_event_kinds.py over scan_event_regs.py's survey of
    the installation (2026-10-10). The code is not derivable - Picture's Mouse Down is 0C663C09,
    its Mouse Up 0C663C02 - so a pair the installation never saved is refused by name."""
    global _CONTROL_EVENTS
    if _CONTROL_EVENTS is None:
        _CONTROL_EVENTS = {}
        p = os.path.join(OWN_PARTS, "control-events.json")
        if os.path.exists(p):
            with open(p, encoding="utf-8") as f:
                _CONTROL_EVENTS = json.load(f)
    return _CONTROL_EVENTS.get("kinds", {})


_STATIC_EVENTS = None


def static_event(event, ctl=None):
    """parts/static-events.json's row for a STATIC event beyond EVENT_SPECS - its EventSpec and the
    data fields after the reference, read off NI's own VIs by static_event_survey.py
    (build_static_events.py). None when the survey never saw it. An event of the VI that a CONTROL
    has too under the same name (Key Down?) carries `controlVariant`, used when the selector names
    a source `ctl` (measured on LabVIEW's own save, 2026-10-11)."""
    global _STATIC_EVENTS
    if _STATIC_EVENTS is None:
        p = os.path.join(OWN_PARTS, "static-events.json")
        _STATIC_EVENTS = json.load(open(p, encoding="utf-8")) if os.path.exists(p) else {}
    r = _STATIC_EVENTS.get(event)
    if r is not None and ctl is not None and r.get("sourceKind") != "control" and r.get("controlVariant"):
        r = dict(r, **r["controlVariant"])
        r.pop("controlVariant", None)
    elif r is not None and ctl is None and r.get("sourceKind") == "control" and r.get("viVariant"):
        # the other way round: a control's event the VI has too (the notify Key Down, Key Repeat,
        # Key Up - measured 2026-10-11), used when the selector names no source
        r = dict(r, **r["viVariant"])
        r.pop("viVariant", None)
    return r


def control_event_row(cls, event):
    """The measured row for `event` registered on a reference of class `cls`: its own, or one read
    on ANOTHER class when the code's family (its CField2) is declared by `cls` or an ancestor of
    it. 0C66 is LV.Control's - Value Change read on an LV.Control reference itself, and the same
    0C663C00 on Array and Digital - so a Boolean's Mouse Down is the Picture's 0C663C09. The
    hierarchy is LabVIEW's own: a refnum's CtlFlags is the class id, docs/vi-server-classes.tsv the
    parent by id (build_event_kinds.py). None when nothing applies."""
    kinds = control_events()
    row = kinds.get("%s|%s" % (cls, event))
    if row is not None:
        return row
    parents, declared = _CONTROL_EVENTS.get("parents", {}), _CONTROL_EVENTS.get("declaredBy", {})
    line, c = [cls], cls
    while c in parents and parents[c] not in line:
        c = parents[c]
        line.append(c)
    # a row read on the nearest ANCESTOR first (LV.Control's own Value Change for a Path), then
    # one read on another descendant of the declaring class (a Picture's Mouse Down for a Path)
    hits = [(line.index(key.split("|")[0]) if key.split("|")[0] in line else len(line), key, r)
            for key, r in kinds.items()
            if key.split("|", 1)[1] == event and len(r["code"]) == 8 and declared.get(r["code"][:4]) in line]
    return min(hits, key=lambda h: (h[0], h[1]))[2] if hits else None


def refnum_type(inner, plain_class=False):
    """ref{LV.<Class>} -> Refnum RefType=LVObjCtl with the class's ID in CtlFlags, read off one
    AIXML-generated control per class (parts/refnum-classes.tsv); ref{Visa.Instr} -> the VISA
    refnum with its Void variant, as the same probe wrote it. A CONTROL refnum (ref{LV.String},
    ref{LV.Boolean} ...) is the same plain class refnum - NI's converter's build of
    probes/pref2.xml has nothing nested in VCTP for any of them; the object of the control's own
    class it carries lives in the front-panel object, which build_ddo takes from a part filed by
    the class."""
    global _REF_CLASSES
    if _REF_CLASSES is None:
        _REF_CLASSES = {}
        with open(os.path.join(OWN_PARTS, "refnum-classes.tsv"), encoding="utf-8") as f:
            for line in f:
                row = line.rstrip("\r\n").split("\t")
                if line.startswith("#") or row[0] == "class" or not line.strip():
                    continue
                cls, flags, nested = (row + [""])[:3]
                _REF_CLASSES[cls] = (flags, nested)
    inner = inner.strip()
    mf = re.fullmatch(r"GenClassTagFlatten\.([^.]+)\.(.+)", inner)
    if mf:
        # a user-defined tag FLATTEN refnum - NI Vision's IMAQ Image: Ident and TypeName the
        # class (IMAQImage), no client, a void variant. NI's own converter builds this type as
        # `Generic Tag Thing` and the VI breaks on its first wire ("IMAQ Image.ctl" against
        # "Generic Tag Thing"), so the class comes from NI's examples; the examples' client - a
        # Tag with an empty ident - is left out, as NI's converter leaves it out. MEASURED
        # 2026-11-13: IMAQ Create -> an Image indicator of this type -> Imaq Dispose composes
        # executable and RUNS (image "probe" created and disposed, no error); NI's build of the
        # probe with only the class changed loads executable too.
        el = ET.Element("TypeDesc", {"Type": "Refnum", "RefType": "UsrDefTagFlt", "Ident": mf.group(1),
                                     "FirstClient": "0", "TypeName": mf.group(2), "Format": "inline"})
        el.append(_void_variant())
        return el
    m = re.fullmatch(r"GenClassTag\.([^.]+)\.(.+)", inner)
    if m:
        # a user-defined tag refnum (NI System Configuration, DataFinder, DAQmx task ...): a
        # UsrDefndTag refnum holding a UserDefined Tag that names the class, as the probe wrote it
        el = ET.Element("TypeDesc", {"Type": "Refnum", "RefType": "UsrDefndTag", "Ident": m.group(1),
                                     "FirstClient": "1", "TypeName": m.group(2), "Format": "inline"})
        tag = ET.SubElement(el, "TypeDesc", {"Type": "Tag", "Prop1": "0xFFFFFFFF", "TagType": "UserDefined", "Format": "inline"})
        ET.SubElement(tag, "Ident").text = m.group(2)
        tag.append(_void_variant())
        el.append(_void_variant())
        return el
    mg = re.fullmatch(r"GenClass\.([^{}]+)\.([^.{}]+)", inner)
    if mg:
        # a USER-DEFINED refnum (XML DOM, TDM storage, security, adaptive filters, System
        # Configuration ...): NI's export writes ref{GenClass.<Ident>.<TypeName>} -
        # ref{GenClass.XML_Element.DOMUserDefRef} - and VCTP holds the VISA shape with RefType
        # UsrDefined and the TypeName beside the Ident (Get Array of Elements.vi, 2026-11-08)
        el = ET.Element("TypeDesc", {"Type": "Refnum", "RefType": "UsrDefined", "Ident": mg.group(1),
                                     "FirstClient": "0", "TypeName": mg.group(2), "Format": "inline"})
        v = ET.SubElement(el, "LVVariant", {"Index": "0", "HasVarItem2": "1", "VarType2": "0", "Version": "auto"})
        ET.SubElement(v, "DataType", {"Index": "0", "Type": "Void", "Format": "inline"})
        return el
    mv = re.fullmatch(r"Visa\.([^{}]+)", inner)
    if mv:
        # every VISA class has this shape, its class in Ident as the reader writes it back:
        # Instr, USB Raw, PXI Backplane, Generic Event (NI's Instrument IO examples, 2026-11-07)
        el = ET.Element("TypeDesc", {"Type": "Refnum", "RefType": "VisaRef", "Ident": mv.group(1),
                                     "FirstClient": "0", "Format": "inline"})
        v = ET.SubElement(el, "LVVariant", {"Index": "0", "HasVarItem2": "1", "VarType2": "0", "Version": "auto"})
        ET.SubElement(v, "DataType", {"Index": "0", "Type": "Void", "Format": "inline"})
        return el
    m = re.fullmatch(r"IVI\.([^.{}]+)", inner)
    if m:
        # an IVI instrument session (niRFSA, niDMM ...): the VISA shape with RefType IVIRef and the
        # driver's class in Ident, as NI's converter wrote probes/ptypes-ivi.xml (2026-10-30)
        el = ET.Element("TypeDesc", {"Type": "Refnum", "RefType": "IVIRef", "Ident": m.group(1),
                                     "FirstClient": "0", "Format": "inline"})
        el.append(_void_variant())
        return el
    row = _REF_CLASSES.get(inner)
    if row is None:
        # a class the probe had no control for, whose id learn_node_classes.py read off NI's own
        # exports (LV.Pane 0x004B, LV.SceneMesh 0x0076, LV.SceneGraphDisplay 0x0064): the plain
        # class refnum, as for every class above (the XControl sweep, 2026-10-22)
        p = os.path.join(OWN_PARTS, "class-ids-learned.json")
        learned = json.load(open(p, encoding="utf-8")).get("classes", {}) if os.path.exists(p) else {}
        flags = next((f for f, c in learned.items() if c == inner), None)
        if flags is None and inner == "UDClassInst":
            # a CLASS OBJECT whose class nothing named - inside a cluster above all, where no
            # class= reaches it. It composes once named; "not composable yet" sent an author of
            # the 2026-11-30 integration test looking for a missing feature
            raise Unsupported("type 'ref{UDClassInst}': a class object needs its class named - class=\"X.lvclass\" "
                              "(or the .lvclass path) on a Control, Indicator or Constant of that type, or after "
                              "</VI> <?lvmcp classes uid=\"<uid>\" names=\"X.lvclass\"?> with one name per "
                              "ref{UDClassInst} in the type, in order (a class inside a cluster needs the trailer)")
        if flags is None:
            raise Unsupported("type 'ref{%s}' is not composable yet" % inner)
        row = ("0x%04X" % int(flags, 16), "")
    return ET.Element("TypeDesc", {"Type": "Refnum", "RefType": "LVObjCtl", "CtlFlags": row[0],
                                   "HasItem": "0", "Format": "inline"})


# The VI Server class of a reference TO a front-panel object, by the object's data type, and
# whether the strictly typed refnum carries that data type inside - read off an AIXML-generated
# probe with one control reference per kind (probes/pvsr2.xml, 2026-10-10).
CONTROL_REF_CLASS = {"Boolean": ("0x0008", True), "String": ("0x001B", False), "Path": ("0x000B", False),
                     "Cluster": ("0x001E", True), "Array": ("0x000E", True),
                     # a 2D picture: plain, as NI writes ref{LV.Picture} (17 times, never typed)
                     "Picture": ("0x000F", False)}


# A GRAPH's control refnum is of the graph's class, not of its data type's: LabVIEW's save of
# tests/t129_graph_events.xml wrote these where the composer had written Array 0x000E, Digital
# 0x0012 and Cluster 0x001E (2026-10-11). The first three match parts/refnum-classes.tsv; XY Graph
# is not in it and was read off that save.
# Front-panel objects AIXML writes as their plain data type - a slide or a knob as a double, a tab
# control as its enum, a tree as a string, a Web Browser as a string - whose CLASS the reader names
# after </VI> (`fpclass`), with the CtlFlags of a reference to one (parts/refnum-classes.tsv) and
# whether that reference carries the data type inside. Composed plain, a node bound to one read
# `Pages` off an LV.Enum or `Fill Color` off an LV.Digital and was refused (palette sweep,
# 2026-11-19: 16 NI examples)
# A TAB CONTROL is not among them: its pages are panel objects of their own, holding the controls
# placed on them, and a harvested part carries its donor's pages - composed from one, a two-page
# tab answered `Cannot load front panel` (1013) on its own (2026-11-19). It stays its enum.
FPCLASS_REF = {"stdSlide": ("0x0015", True), "stdKnob": ("0x0020", True),
               "treeControl": ("0x0042", False), "htmlControl": ("0x008B", False)}
FPCLASS_PLAIN_DATA = tuple(FPCLASS_REF)

GRAPH_STYLE_CLASS = {"graph21703": "0x0018",    # Waveform Graph
                     "graph21717": "0x0017",    # Waveform Chart
                     "graph21716": "0x0053",    # XY Graph
                     "graph21720": "0x001A"}    # Intensity Graph


def control_ref_type(ctl_tree, label=None, style=None):
    """A strictly typed control refnum for a control of type `ctl_tree`: Refnum LVObjCtl with the
    control's class (Digital 0x0012 for every numeric, Enum 0x0023, ...) and, for those that are
    typed by their data, the data type inside. `style` is a graph style the object was COMPOSED
    as - the class is then the graph's (GRAPH_STYLE_CLASS), with the data type inside."""
    t = ctl_tree.get("Type") or ""
    if style in GRAPH_STYLE_CLASS:
        flags, inner = GRAPH_STYLE_CLASS[style], True
    elif (style or "").startswith("fpclass:") and style[8:] in FPCLASS_REF:
        flags, inner = FPCLASS_REF[style[8:]]
    elif style == "Combo Box":
        # a combo box's reference: ComboBox 0x001D, untyped - NI's Pulse Generation (178x Smart
        # Camera).vi writes its Strings [] through exactly this (parts/refnum-classes.tsv agrees)
        flags, inner = "0x001D", False
    elif style == "Ring":
        # LabVIEW's save of a ring of uint16's Operate Menu Dismissed: Ring 0x0022, the data type
        # inside - where the data type alone gave Digital 0x0012 (2026-10-11)
        flags, inner = "0x0022", True
    elif is_enum(ctl_tree):
        flags, inner = "0x0023", True
    elif t.startswith("Num"):
        flags, inner = "0x0012", True
    elif t.startswith("Unit"):
        # a RING (an integer of a unit type with no item names): Ring 0x0022, the data inside, as
        # LabVIEW's save of a ring's Operate Menu Dismissed wrote it (style "Ring" above)
        flags, inner = "0x0022", True
    elif t in CONTROL_REF_CLASS:
        flags, inner = CONTROL_REF_CLASS[t]
    elif t == "Refnum" and ctl_tree.get("RefType") != "UDClassInst":
        # a REFNUM control's reference: LVObjectRefNum (0x003B) with the refnum's type inside, as
        # NI's export writes it - ref{LV.LVObjectRefNum}{ref{LV.SceneWindow}} - and the 3D Math
        # Plots' XControl facades reference their scene refnum (the XControl sweep, 2026-10-22)
        flags, inner = "0x003B", True
    else:
        raise Unsupported("a reference to a %s control is not composable yet" % t)
    el = ET.Element("TypeDesc", {"Type": "Refnum", "RefType": "LVObjCtl", "CtlFlags": flags,
                                 "HasItem": "0", "Format": "inline"})
    if inner:
        el.append(lvheap.strip_label(ctl_tree))
    if label:
        el.set("Label", label)
    return el


def is_compound(tree):
    return tree.get("Type") in ("Cluster", "Array")


def is_enum(tree):
    return tree.get("Type", "").startswith("Unit") and tree.find("EnumLabel") is not None


def fields(tree):
    return [c for c in tree if c.tag == "TypeDesc"]


# an ANALOG waveform's fields as Build Waveform, Get Waveform Components and the In Place pair
# count them - t0 0, dt 1, Y 2, error 3, attributes 4 (Composer.add_waveform_node, measured); Y's
# element by the MeasureData flavor
WAVEFORM_Y = {"Float64Waveform": "double", "Complex128Waveform": "complexdouble",
              "Float32Waveform": "single", "FloatExtWaveform": "extended",
              "Int8Waveform": "int8", "Int16Waveform": "int16", "Int32Waveform": "int32", "Int64Waveform": "int64",
              "UInt8Waveform": "uint8", "UInt16Waveform": "uint16", "UInt32Waveform": "uint32", "UInt64Waveform": "uint64"}


def waveform_paths(tree):
    """[(label, type)] of an analog waveform's fields in index order, or None for any other
    MeasureData (a digital waveform, a timestamp, dynamic data)."""
    y = WAVEFORM_Y.get(tree.get("Flavor") or "") if tree is not None and tree.get("Type") == "MeasureData" else None
    if y is None:
        return None
    return [("t0", type_tree("timestamp", "t0")), ("dt", type_tree("double", "dt")),
            ("Y", type_tree("array{%s}" % y, "Y")),
            ("error", type_tree("cluster{bool.status,int32.code,string.source}", "error")),
            ("attributes", type_tree("variant", "attributes"))]


def field_paths(cluster):
    """Every element a Bundle/Unbundle By Name can select, in the order its terminals' <i>
    counts them: depth-first, a nested cluster before its own fields (Unflatten From JSON.vi,
    `Description.Name`, `Description.Time`, `Data`, `Error` are i = 1, 2, 3, 4 - 0 is
    `Description` itself). Each entry is (dotted path as NI's export writes it, type)."""
    out = []

    def walk(tree, prefix):
        for f in fields(typedef_inner(tree)):
            # a typedef'd field carries its label on the type it wraps
            path = prefix + [f.get("Label") or typedef_inner(f).get("Label") or ""]
            out.append((".".join(path), f))
            if typedef_inner(f).get("Type") == "Cluster":
                walk(f, path)
    walk(cluster, [])
    return out


def _split_outside(text, sep):
    """Split on `sep` where it is not inside "..." or <...>."""
    parts, cur, quoted, angled = [], [], False, 0
    for ch in text:
        if ch == '"':
            quoted = not quoted
        elif ch == "<" and not quoted:
            angled += 1
        elif ch == ">" and not quoted and angled:
            angled -= 1
        if ch == sep and not quoted and not angled:
            parts.append("".join(cur))
            cur = []
        else:
            cur.append(ch)
    parts.append("".join(cur))
    return parts


def event_items(sel):
    """An Event Structure frame's selector (unescaped) -> one '<source>: <event>' item per
    registered pair, '"Stop": Value Change' or 'Timeout' for a static one. Events are separated by
    ';' and one event may name several sources: ' <Preview>, <Terminals>: Mouse Down ' is two
    pairs, in the order LabVIEW numbers their EventSpecs - read off NI's exports of the icon
    editor's Buffer for lossless tracking.vi and NewProjectDialog.vi (`"Next": Value Change;
    <Next! Ref>: Value Change`). A comma used to be read as the separator, which split a
    multi-source event into a bare source and a remainder."""
    out = []
    for part in _split_outside(sel, ";"):
        part = part.strip()
        if not part:
            continue
        pieces = _split_outside(part, ":")
        if len(pieces) < 2:
            out.append(part)
            continue
        srcs, ev = ":".join(pieces[:-1]), pieces[-1].strip()
        for s in _split_outside(srcs, ","):
            if s.strip():
                out.append("%s: %s" % (s.strip(), ev))
    return out


WIRE_SAFE = {"Boolean", "String", "Path", "LVVariant", "Void", "NumInt8", "NumInt16", "NumInt32", "NumInt64",
             "NumUInt8", "NumUInt16", "NumUInt32", "NumUInt64", "NumFloat32", "NumFloat64", "NumFloatExt",
             "NumComplex64", "NumComplex128", "NumComplexExt", "UnitUInt8", "UnitUInt16", "UnitUInt32",
             "UnitFloat64", "UnitFloat32", "UnitInt32", "UnitInt16",
             # t99, 2026-10-10: DAQmx terminal / physical channel / old DAQ channel tags and a
             # picture wired control -> indicator, no insanity, values through
             "Tag", "Picture",
             # t260, 2026-12-10: fixed{+/-,16,8} control and constant through Add, To Fixed-Point
             # into fixed{+,10,4}, To Double Precision Float - values exact, no insanity
             "FixedPoint",
             # t104: Transpose 2D Array's sub-array between two Reshape Arrays, values through
             "SubArray"}


def unverified_wire_type(tree):
    """None when every part of a wire's type is one a composed wire has carried in a test that
    loads clean; otherwise a short name of the first part that is not (a DataLog refnum, a
    picture ...). Two of the three VIs that KILLED LabVIEW in the 2026-10-10 load check had a
    wire of such a type."""
    if tree is None:
        return None
    t = tree.get("Type") or ""
    if t == "TypeDef":
        # judged by the type it wraps. Measured 2026-10-10: an LVPositionTypeDef.ctl cluster
        # (lvbd_graft_clear.xml), an array of LVRectTypeDef.ctl (lvpane_probe.xml) and an
        # ItemRef.ctl uint64 between three subVI calls (NI's Get Item Info.vi) all load
        # executable. That last VI's FATAL "Insane Wire" had been blamed on the typedef and was
        # out_key's shared terminal; no .ctl link is written, and NI's converter writes none.
        return unverified_wire_type(typedef_inner(tree))
    if t in ("Cluster", "Array", "Map", "Set"):
        # MAP: judged by its key and value. Measured 2026-11-19 (issue #140): map{string,variant}
        # and a cluster holding one, wired control -> indicator, into and out of a LabVIEW-saved
        # subVI, and map{string,int32} through Insert Into Map -> Look In Map (alpha -> 42, beta
        # not found) - all executable, no insanity. SET likewise, by its element: t220, a set
        # through Insert Into Set -> Element of Set? and a set constant into an indicator
        for f in fields(tree):
            bad = unverified_wire_type(f)
            if bad:
                return bad
        return None
    if t == "MeasureData":
        # Complex128Waveform: t196, Build Waveform -> Get Waveform Components carried a complex Y
        # and dt through, no insanity (2026-10-30) - the wire of every niRFSA IQ read
        # Int8Waveform, FloatExtWaveform: a control into WDT Number of Waveform Samples I8/EXT.vi
        # and its waveform out into a second call, no insanity (t207, 2026-11-08). The other
        # integer, single and complex flavors are typed since the same day and not measured
        return None if tree.get("Flavor") in ("Float64Waveform", "TimeStamp", "Dynamicdata", "Complex128Waveform",
                                              "Int8Waveform", "FloatExtWaveform") \
            else "MeasureData." + (tree.get("Flavor") or "")
    if t == "Refnum":
        # TDMSFile: t109, TDMS Open -> TDMS Close, file written and path back (2026-10-10)
        # UDClassInst: a class object out of a subVI (DQMH's Default Module Icon.vi), through a
        # case tunnel into the next call - lvdqmh_new_module.xml loaded executable with no
        # insanity in LabVIEW's log (2026-10-10); loaded, not run - it creates a module
        # UserEvent, EventReg: the user-event skeleton composed and RAN - Create, Register, the
        # dynamic event terminal, Generate, Unregister, Destroy - with Ticks Received = 5 and no
        # insanity in the log, and stopped by the payload alone in a variant (2026-10-10)
        # Menu: Current VI's Menubar -> Insert Menu Items -> Get Menu Item Info read the inserted
        # item back by tag (t141), and a Shortcut Menu Activation? frame's MenuRef took two items
        # LabVIEW then showed in the control's menu (t142, a real right-click) - no insanity, no
        # unexpected DWarn, identical to LabVIEW's own save (2026-10-11)
        # Queue: Obtain Queue (string) -> Enqueue -> Dequeue -> Release ran with the element and
        # `timed out?` read back, no insanity, no unexpected DWarn (t144, 2026-10-11) - the
        # producer/consumer of the CLD ATM exam
        # ByteStream: Open/Create/Replace File (replace or create) -> Write to Text File -> Close
        # File replaced a longer file's content whole, read back by path (t147, 2026-10-11)
        # NotifierRef: Obtain Notifier (string) -> Send -> Wait on Notification -> Release ran with
        # the notification, `timed out?` and the last notification read back (t154, 2026-10-12)
        # IVIRef: niRFSA Initialize -> niRFSA Close on the instrument handle, composed, loaded
        # executable, no insanity (t194, 2026-10-30)
        # DataValueRef: New Data Value Reference -> Delete Data Value Reference carried a double
        # through and back, no insanity (t203, 2026-11-08)
        # DataLog: Open/Create/Replace Datalog (record type double) -> Write Datalog -> Set Datalog
        # Position -> Read Datalog -> Close File read the record back (t204, 2026-11-08). The
        # FATAL "Insane Wire" this list cites for DataLog came from a refnum whose RECORD TYPE was
        # missing; type_tree writes ref{DataLog}{T} with its record type since the same day
        if tree.get("RefType") in ("DataValueRef", "DataLog") and not fields(tree):
            # only the CONTAINER form is measured; a bare one stays refused
            return "Refnum.%s (no element type)" % tree.get("RefType")
        # Occurrence: Generate Occurrence -> Set Occurrence -> Wait on Occurrence (100 ms) read
        # `timed out` false, no insanity (t226, 2026-11-19)
        # A BARE kind (TCPNetConn t227, UDPNetConn t234, ...): its measurement is DATA, in
        # parts/refnum-kinds.json - `wire` and `evidence` (written there by learn_refnum_kind.py
        # since 2026-12-10; TCP and UDP were entries of the list below until then)
        if is_bare_refnum(tree):
            return None if bare_refnum_admitted(tree.get("RefType")) else "Refnum." + tree.get("RefType")
        # DotNet: Constructor Node (StringBuilder(Int32)) -> Close Reference ran, .NET's own error
        # 1172 for a negative capacity, no insanity, once oMId named the class (t280, 2026-12-11)
        if tree.get("RefType") == "AutoRef":
            # ActiveX: Automation Open -> Close Reference on the Scripting Runtime ran (t279)
            return None if tree.find("Item") is not None else "Refnum.ActiveX"
        if tree.get("RefType") == "DotNet":
            return None if tree.get("dNetTypeName") else "Refnum.DotNet"
        if tree.get("RefType") not in ("LVObjCtl", "VisaRef", "IVIRef", "UsrDefndTag", "UsrDefTagFlt", "TDMSFile", "UDClassInst",
                                       "UserEvent", "EventReg", "Callback", "Menu", "Queue", "ByteStream", "NotifierRef",
                                       "DataValueRef", "DataLog", "Occurrence"):
            # UsrDefined is a family of unrelated classes; only NI-TClk's session reference is
            # measured - niRFSA Get Session Reference -> Build Array -> niTClk Configure For
            # Homogeneous Triggers -> niTClk Synchronize answered NI's own build's error, no
            # insanity (t197, 2026-10-30)
            # DOMUserDefRef (the XML parser's family): NI_XML New.vi -> Close Reference(Node).vi
            # carried an XML_Document into a node input and closed it with no error and no
            # insanity (t205, 2026-11-08)
            # Storage (TDM/DIAdem): _openDataStorage.vi -> CloseDataStorageRefnum.vi created and
            # closed a .tdm file, twice over the same file, no insanity (t206, 2026-11-08)
            # AdaptiveFilters (Adaptive Filter Toolkit): AFT Create FIR LMS (Real) -> AFT Destroy
            # Adaptive Filter ran with no error and no insanity (t224, 2026-11-19)
            # NOT nisysapi (NI System Configuration's Filter and Hardware): t225 - Initialize Session,
            # Create Filter, Find Hardware, Close (Resources) - ended LabVIEW without a word in its
            # log, and a shorter Create Filter -> Close (Filter) was still running after 90 s, while
            # Initialize Session -> Close (System) alone ran clean in 12 s. Unresolved, so refused
            if not (tree.get("RefType") == "UsrDefined" and (tree.get("Ident") == "sessionReferenceClass"
                                                            or tree.get("TypeName") in ("DOMUserDefRef", "Storage",
                                                                                        "AdaptiveFilters"))):
                return "Refnum." + (tree.get("RefType") or "?")
        if tree.get("RefType") == "LVObjCtl" and [f.get("Type") for f in fields(tree)] == ["Function"]:
            # a strictly typed VI reference: its pane is the callee's own (t103)
            return None if os.environ.get("AIXML2VI_STRICT_VI_REF_OK", "1") == "1" else "Refnum.StrictVI"
        for f in fields(tree):
            bad = unverified_wire_type(f)
            if bad:
                return bad
        return None
    return None if t in WIRE_SAFE else t


def typedef_inner(tree):
    """The type a TypeDef wraps (its nested TypeDesc); any other type itself."""
    while tree is not None and tree.get("Type") == "TypeDef" and fields(tree):
        tree = fields(tree)[0]
    return tree


def _as_array(tree):
    """A SUB-ARRAY type (VCTP Type SubArray: Reverse 1D Array, Transpose 2D Array, Array Subset)
    as the Array it is a view of - same element, same dimensions; any other type itself."""
    if tree is not None and tree.get("Type") == "SubArray":
        tree = copy.deepcopy(tree)
        tree.set("Type", "Array")
    return tree


def elem_of(tree):
    return fields(tree)[0]


def wire_class(tree):
    """The coercion class of a wire's type, for the wiring check: numeric (an enum included),
    bool, string, path, or ("array", element class). None for everything the check does not
    judge - clusters, refnums, variants, waveforms - so an unknown type is never a fault."""
    tree = typedef_inner(tree)
    if tree is None:
        return None
    t = tree.get("Type") or ""
    if t.startswith("Num") or t.startswith("Unit"):
        return "numeric"
    if t in ("Boolean", "String", "Path"):
        return t.lower()
    if t == "Array" and fields(tree):
        inner = wire_class(elem_of(tree))
        return ("array", inner) if inner is not None else None
    return None


def wire_mismatch(src, want):
    """True where LabVIEW has NO coercion from `src` to `want` - a broken wire NI's validation
    refuses and the composer used to write in silence. Numeric to numeric coerces (a dot); a
    variant, cluster or refnum on either side is not judged."""
    a, b = wire_class(src), wire_class(want)
    if a is None or b is None:
        return False
    if isinstance(a, tuple) and isinstance(b, tuple):
        return a[1] != b[1]
    return a != b


def typedef_qualified_name(tree):
    """The qualified name of the typedef a type IS (its Label children, `Lib.lvlib:Gain.ctl`), or
    None for a plain type or a typedef that carries no name."""
    if tree is None or tree.get("Type") != "TypeDef":
        return None
    return ":".join(l.get("Text") or "" for l in tree.findall("Label")) or None


def call_input_dot(wired, want):
    """The `dsw` of the coercion dot LabVIEW draws where a wire of type `wired` feeds a subVI input
    of type `want`, or None for no dot. A PLAIN value into a TYPEDEF terminal: 1024 (NI's
    converter, mxLvGetProjectPath.vi's `Item`). A non-variant into a VARIANT, and a number into a
    number of another representation (an array of numbers element-wise): 2048, as LabVIEW saved an
    int32 constant into a double and into a variant input of a subVI (2026-12-05) - the composer
    wrote neither until then, so a file it composed showed no dot LabVIEW draws, and the file
    route of lvai_coercion_dots reads these bits. A TYPEDEF wire into a PLAIN sink: 1024 as well,
    as LabVIEW saved a Gain.ctl control wired to a plain DBL indicator after its pane bind
    (PaneSub, 2026-12-06)."""
    if wired is None or want is None:
        return None
    if (want.get("Type") == "TypeDef") != (wired.get("Type") == "TypeDef"):
        return 1024
    a_name, b_name = typedef_qualified_name(wired), typedef_qualified_name(want)
    if a_name and b_name and a_name.lower() != b_name.lower():
        # one typedef into ANOTHER: LabVIEW draws the dot as on a plain value into a typedef
        # (a Gain.ctl wire into a Bias.ctl input, issue #231); the dsw of this case was not
        # measured apart, and the file route reads the dot's bit, not the dsw
        return 1024
    a, b = typedef_inner(wired), typedef_inner(want)
    if a is None or b is None:
        return None
    if b.get("Type") == "LVVariant":
        return 2048 if a.get("Type") != "LVVariant" else None
    while a.get("Type") == "Array" and b.get("Type") == "Array" and fields(a) and fields(b):
        a, b = typedef_inner(elem_of(a)), typedef_inner(elem_of(b))
        if a is None or b is None:
            return None
    if a.get("Type") in NUM_RANK and b.get("Type") in NUM_RANK and a.get("Type") != b.get("Type"):
        return 2048
    return None


def class_text(c):
    return "array of %s" % c[1] if isinstance(c, tuple) else c


def unlabel(tree):
    """The type a WIRE carries: the outer label goes, field labels stay (they are the type)."""
    return lvheap.strip_label(tree)


def set_label(tree, name):
    """Name a type as LabVIEW names it: a TYPEDEF on the type INSIDE its wrapper. A label on the
    wrapper made the heap unloadable ("Memory is full", nothing more) twice on 2026-10-23 - a
    Bundle field holding a typedef'd enum (MGI Path Selector's Restore.vi) and a property
    typed by LVBoundsTypeDef (Numeric Text.Size, ex_hanldeValueCellMouseDown.vi)."""
    inner = next((c for c in tree if c.tag == "TypeDesc"), None) if tree.get("Type") == "TypeDef" else None
    (inner if inner is not None else tree).set("Label", name)
    if inner is not None:
        tree.attrib.pop("Label", None)


def signal_kind(tree):
    """lastSignalKind as LabVIEW writes it for the wire's type, low 16 bits - measured on
    AIXML-generated VIs: 0x100|code for a scalar, 0x200|element code for a 1D array, 0x230 for a
    string, 0x350 for a cluster. LabVIEW recomputes it; the value is advisory."""
    if tree is None:
        return 266
    t = tree.get("Type")
    if t == "Array":
        return 0x200 | TYPE_CODE.get(elem_of(tree).get("Type"), 0)
    if t == "Cluster":
        return 0x350
    if t == "String":
        return 0x230
    if t == "Refnum":
        # measured on an AIXML-generated probe: 0x170 on VI Server refnum wires, 0x237 on VISA -
        # and on an IVI session, NI's build of the niRFSA Initialize -> Close probe (2026-10-30)
        return 0x237 if tree.get("RefType") in ("VisaRef", "IVIRef") else 0x170
    if t in ENUM_BASE.values():
        t = "Num" + t[4:]
    code = TYPE_CODE.get(t)
    return 0x100 | code if code else 266


NUM_RANK = ["NumUInt8", "NumInt8", "NumUInt16", "NumInt16", "NumUInt32", "NumInt32",
            "NumUInt64", "NumInt64", "NumFloat32", "NumFloat64", "NumFloatExt",
            "NumComplex64", "NumComplex128", "NumComplexExt"]


def grow_base(key):
    """The kind of a growable node's terminal: `element#2` is an element, and Format Into
    String's numbered `input 5` is an input - its arguments are printfArg DCOs in the node's
    dcoList with no index of their own, so a fifth one is a clone of the fourth."""
    return re.sub(r" \d+$", "", key.split("#")[0])


def type_sig(tree):
    """A type's shape with every label and reference annotation dropped - for deciding whether
    a part was built around exactly this type."""
    t = plain(tree)
    for e in t.iter():
        e.text = e.tail = None      # a part's type carries pylabview's indentation
        for k in [k for k in e.attrib if k == "Label" or k.startswith("ref.")]:
            del e.attrib[k]
    return ET.tostring(t)


def plain(tree):
    """A donor type without units or enum labels: UnitFloat64+PhysUnit -> NumFloat64."""
    t = copy.deepcopy(tree)
    if (t.get("Type") or "").startswith("Unit"):
        t.set("Type", "Num" + t.get("Type")[4:])
        for c in list(t):
            if c.tag in ("PhysUnit", "EnumLabel"):
                t.remove(c)
    if t.get("Type") == "SubString":
        # LabVIEW's internal view of part of a string, saved on Match Pattern's outputs in an
        # IDE-saved donor (MGI's Update Label.vi); NI's converter types the same outputs String
        # (its build of lvai_create_accessors.xml, 2026-10-10), and no wire may carry it
        t.set("Type", "String")
    return t


def enum_type(tree):
    """A primitive's own enum type from its part: no label, the items without pylabview's
    indentation (issue #223)."""
    t = lvheap.strip_label(tree)
    for e in t.iter():
        e.tail = None
        if e.tag != "EnumLabel":
            e.text = None
    return t


def enum_sig(tree):
    """An enum's shape WITH its items - type_sig drops them: a wire carrying the same items
    into a fixed enum terminal is no coercion, a plain U16 or another enum is."""
    t = enum_type(typedef_inner(tree))
    for e in t.iter():
        for k in [k for k in e.attrib if k == "Label" or k.startswith("ref.")]:
            del e.attrib[k]
    return ET.tostring(t)


def coercion_dot(term):
    """MEASURED on NI's Continuous Decimating.vi: a coerced input terminal carries objFlags bit
    0x40000 - the coercion dot - with dsw 1024 on its dco."""
    f = term.find("objFlags")
    if f is None:
        f = ET.Element("objFlags")
        term.insert(0, f)
    f.text = str(int(f.text or 0) | 0x40000)
    dco = term.find("dco")
    dsw = dco.find("dsw")
    if dsw is None:
        dsw = ET.Element("dsw")
        dco.insert(list(dco).index(dco.find("typeDesc")) + 1, dsw)
    dsw.text = "1024"


def numeric_join(types):
    """The type LabVIEW coerces mixed numeric inputs to: the widest representation wins.
    Non-numeric groups are returned as the first member - they are not coerced."""
    ranked = [t for t in types if t.get("Type") in NUM_RANK]
    if len(ranked) != len(types):
        return types[0]
    return max(ranked, key=lambda t: NUM_RANK.index(t.get("Type")))


INT_RANGE = {"NumInt8": (-2 ** 7, 2 ** 7 - 1), "NumInt16": (-2 ** 15, 2 ** 15 - 1),
             "NumInt32": (-2 ** 31, 2 ** 31 - 1), "NumInt64": (-2 ** 63, 2 ** 63 - 1),
             "NumUInt8": (0, 2 ** 8 - 1), "NumUInt16": (0, 2 ** 16 - 1),
             "NumUInt32": (0, 2 ** 32 - 1), "NumUInt64": (0, 2 ** 64 - 1)}
FLOAT_RANGE = {"NumFloat64": ("-inf (0xFFF0000000000000)", "inf (0x7FF0000000000000)", "0 (0x0000000000000000)"),
               "NumFloat32": ("-inf (0xFF800000)", "inf (0x7F800000)", "0 (0x00000000)")}


def adapt_numeric(ddo, t):
    """Make a numeric control part carry representation t. StdNumMin/Max/Inc are typed by the
    control's own type (pylabview reads them as data of that type), so a double part's
    '-inf (0x...)' would not parse as an int32. Format strings follow what LabVIEW wrote on
    AIXML-generated controls: %#_g for floating point, %.0f for integers."""
    if ddo.get("class") != "stdNum" or t not in NUM_RANK:
        return
    if t not in INT_RANGE and t not in FLOAT_RANGE:
        return      # complex and extended come from parts of their own representation
    if t in INT_RANGE:
        lo, hi = INT_RANGE[t]
        vals, fmt = (str(lo), str(hi), "0"), '"%.0f"'
    elif t in FLOAT_RANGE:
        vals, fmt = FLOAT_RANGE[t], '"%#_g"'
    else:
        raise Unsupported("numeric representation %s is not adaptable yet" % t)
    for tag, v in zip(("StdNumMin", "StdNumMax", "StdNumInc"), vals):
        e = ddo.find(tag)
        if e is not None:
            e.text = v
    for part in ddo.find("partsList"):
        if part.get("class") == "numLabel" and part.find("format") is not None:
            part.find("format").text = fmt


def _shift_bounds(e, dy, dx):
    if e is not None and e.text:
        t, l, b, r = lvheap.parse_bounds(e.text)
        e.text = lvheap.fmt_bounds((t + dy, l + dx, b + dy, r + dx))


def internal_shift(o, dy, dx):
    """Shift what a cluster or array holds in ITS OWN frame by (dy, dx). A cluster's pane frame
    is tied to where the cluster sits: docBounds is the negated top-left of the cluster
    (measured on every top-level cluster of three AIXML-generated VIs, front panel and diagram
    alike), and the fields' bounds live in that frame - so is an array's cluster element."""
    cls = o.get("class")
    if cls == "stdClust":
        pane = o.find("paneHierarchy")
        _shift_bounds(pane.find("docBounds"), dy, dx)
        for f in pane.find("zPlaneList"):
            # a compensating move inside the pane's own frame: the field stays where it was on the
            # panel, so its ABSOLUTE scale ends stay too
            move_obj(f, dy, dx, scales=False)
    elif cls == "indArr" and o.find("ddo") is not None:
        internal_shift(o.find("ddo"), dy, dx)   # the element itself sits relative to the array


def _position_pair(o):
    """An array's nRC/oRC when it is a POSITION: a negated (h, v) pair tied to where the array
    sits - the donor's (-60, -2393) at bounds (2382, 2, ...). A waveform control's (0, 4) /
    (0, 1) is not one, and is left alone."""
    pair = [c for c in o if c.tag in ("nRC", "oRC")]
    if pair and any(v < 0 for c in pair for v in _pair_values(c)):
        return pair
    return []


def _pair_values(c):
    return [int(x) for x in (c.text or "0, 0").strip("() ").split(",")[:2]]


# An array constant's nRC/oRC ANCHOR: -(where the array sits + k), (h, v) order, where "sits" is
# its ABSOLUTE place on the diagram - its own top-left plus that of every structure around it -
# or, for a field of a cluster, its place in the cluster pane's document (own top-left minus the
# pane's docBounds). k is the anchor's offset into the array, read off the donor; LabVIEW's own
# arrays carry k = (25..118, 11..81). Read off NI's VIs 2026-10-12 (scratchpad nrc_abs.py): at the
# top level and in Case frames to the pixel, in loops within that band. An anchor ABOVE-LEFT of
# the array - (0, 0) when the pair is missing - draws the constant as a grid of greyed elements
# reaching to it; one far BELOW it (a donor's pair left at a new place) is "Insane Array Constant
# {graphics} (0x80)" (2026-10-09).
ANCHOR_K = "_anchor_k"
SHOWN_K = "_shown"         # elements a 1D array constant shows (Composer._size_array), for its nRC
COLLECTION_CLASSES = ("Class0185", "Class0186")   # the set and the map object
MAP_DOC_K = "_map_doc"     # a map key/value cluster: where the donor array sat (_place_map_documents)
ANCHOR_K_SANE = ((0, 200), (0, 120))


def _cluster_frame_of(arr, up):
    """An array's place in the document of the cluster pane it is a field of - own top-left minus
    the pane's docBounds plus the pane's top-left, the frame set_array_anchors places it in - or
    None when it is no cluster's field."""
    e = up.get(arr)
    while e is not None:
        cls = e.get("class") or ""
        if cls == "stdClust":
            doc = e.find("paneHierarchy/docBounds")
            if doc is None:
                return None
            t, l = lvheap.parse_bounds(arr.findtext("bounds"))[:2]
            dt, dl = lvheap.parse_bounds(doc.text)[:2]
            pt, pl = lvheap.parse_bounds(e.findtext("paneHierarchy/bounds") or "(0, 0, 0, 0)")[:2]
            return (t - dt + pt, l - dl + pl)
        if e.tag == "ddo" or cls in ("stdMeasureData", "indArr", "bDConstDCO"):
            return None
        e = up.get(e)
    return None


def _anchor_k(arr, frame=None):
    """The anchor offset of a part's array, from the donor's own pair and bounds - or, for a field
    of a cluster, from its place in the cluster pane's document (`frame`), the frame its pair is
    set in again: read off the raw bounds, the Y array of a waveform constant's element came out
    one pixel off and was "Insane Array Constant {graphics}" (2026-10-30). A donor that sat
    inside a structure gives no usable k, and the array's index display decides."""
    pair = _position_pair(arr)
    t, l = frame if frame is not None else lvheap.parse_bounds(arr.findtext("bounds"))[:2]
    h, v = _pair_values(pair[0])
    k = (-h - l, -v - t)
    if all(lo <= x <= hi for x, (lo, hi) in zip(k, ANCHOR_K_SANE)):
        return k
    idx = next((p for p in (arr.find("partsList") if arr.find("partsList") is not None else [])
                if p.findtext("partID") == "8002"), None)
    il = lvheap.parse_bounds(idx.findtext("bounds"))[1] if idx is not None else 2
    return (il + 23, 12)           # NI's arrays with the index at x 2: k = (25, 12)


def shift_scale_ends(o, dy, dx):
    """A SCALE's end points are ABSOLUTE panel pixels, not relative to the object it belongs to:
    `scaleRMin32`/`scaleRMax32` of a vertical slide cut at panel top 169 read 371/204 (169 +
    202/35), a waveform chart's x axis at left 43 read 119/676. Moved without them, a slide drew
    its scale, fill and pointer below its housing and a graph its plot area beside its frame (the
    demo project of 2026-11-20). A scale is horizontal when its dynBounds are wider than tall -
    its ends then move with x, else with y. A knob's scale has none (it is circular)."""
    for rect in o.iter("scaleRect"):
        # a graph's GraphScaleData keeps each axis' rectangle ABSOLUTE as well - a chart's x axis
        # at relative (145, 54) under a frame at (125, 43) reads (270, 97); left behind, the plot
        # area was drawn beside the frame
        _shift_bounds(rect, dy, dx)
    for s in o.iter("SL__arrayElement"):
        lo, hi = s.find("scaleRMin32"), s.find("scaleRMax32")
        if lo is None or hi is None:
            continue
        box = s.findtext("dynBounds") or s.findtext("bounds")
        if not box:
            continue
        t, l, b, r = lvheap.parse_bounds(box)
        d = dx if (r - l) > (b - t) else dy
        for e in (lo, hi):
            try:
                e.text = str(int(e.text) + d)
            except (TypeError, ValueError):
                pass


def shift_picc(hx, donor, dy, dx, margin=8):
    """A PICC picture (12 bytes: a 4-byte header, then two (y, x) points as signed 16-bit
    big-endian - a line from one to the other; every PICC in the parts has this shape) moved by
    (dy, dx) when BOTH its points lie on `donor`, the object's bounds on the donor's panel (with
    a margin for a tick drawn on the edge). Anything else comes back unchanged."""
    if len(hx) != 24:
        return hx
    raw = bytes.fromhex(hx)
    pts = struct.unpack(">4h", raw[4:])
    if donor is not None:
        t, l, b, r = donor
        inside = all(t - margin <= pts[i] <= b + margin and l - margin <= pts[i + 1] <= r + margin for i in (0, 2))
        if not inside:
            return hx
    moved = (pts[0] + dy, pts[1] + dx, pts[2] + dy, pts[3] + dx)
    if any(not -32768 <= v <= 32767 for v in moved):
        return hx
    return (raw[:4] + struct.pack(">4h", *moved)).hex().upper()


def move_obj(o, dy, dx, scales=True):
    """Move an object by (dy, dx) and keep a cluster's or array's insides consistent with it:
    moving a cluster constant without them was `Insane Array Constant {graphics}` on an array
    field (and a field outside the pane). An array's anchor pair is set once every position is
    final (Composer.set_array_anchors). `scales`: also move the absolute scale ends inside it
    (shift_scale_ends) - not for internal_shift's compensating moves, which leave a field where
    it is on the panel."""
    _shift_bounds(o.find("bounds"), dy, dx)
    if scales and (dy or dx):
        shift_scale_ends(o, dy, dx)
    if o.get("class") in ("fBox", "scriptNode"):
        # a Formula / script node's code box is ABSOLUTE, 8 px inside its bounds (prep.vi)
        _shift_bounds(o.find("contRect"), dy, dx)
    internal_shift(o, -dy, -dx)


def write_icon(png, out_dir, base, main):
    """THE VI's ICON from a 32x32 image, as LabVIEW's Set VI Icon from File writes it - with no
    LabVIEW. Measured 2026-12-04 (C:\\Temp\\LVMCP_Tidy, one composed VI with and without the
    lvai_set_vi_icon step): LabVIEW wrote three resources and nothing else - icl8 (8 bpp), icl4
    (4 bpp, ADDED; the skeleton has none) and ICON (1 bpp) - no icon-editor layers, so the icon is
    flat as it is from the VI Server route. Each pixel is the NEAREST colour of LabVIEW's palette:
    icl8 from the image, icl4 and ICON from that icl8 colour, which matched LabVIEW's own icl4
    and ICON pixel for pixel. A transparent pixel is white."""
    from PIL import Image
    from pylabview.LVmisc import (LABVIEW_COLOR_PALETTE_256 as p256, LABVIEW_COLOR_PALETTE_16 as p16,
                                  LABVIEW_COLOR_PALETTE_2 as p2)
    src = Image.open(png).convert("RGBA")
    if src.size != (32, 32):
        raise Unsupported("the icon image %s is %dx%d, not 32x32" % (png, src.size[0], src.size[1]))
    white = Image.new("RGBA", (32, 32), (255, 255, 255, 255))
    white.alpha_composite(src)
    flat = white.convert("RGB")
    pixels = [flat.getpixel((x, y)) for y in range(32) for x in range(32)]

    def rgb(c):
        return ((c >> 16) & 255, (c >> 8) & 255, c & 255)

    def nearest(pal, px, cache):
        if px not in cache:
            cache[px] = min(range(len(pal)), key=lambda i: sum((a - b) ** 2 for a, b in zip(rgb(pal[i]), px)))
        return cache[px]

    c8, c4, c2 = {}, {}, {}
    idx8 = [nearest(p256, px, c8) for px in pixels]
    lv8 = [rgb(p256[i]) for i in idx8]
    for tag, pal, data in (("icl8", p256, idx8),
                           ("icl4", p16, [nearest(p16, px, c4) for px in lv8]),
                           ("ICON", p2, [nearest(p2, px, c2) for px in lv8])):
        img = Image.new("P", (32, 32))
        flat = [v for c in pal for v in rgb(c)]
        img.putpalette(flat + [0] * (768 - len(flat)), rawmode="RGB")
        img.putdata(data)
        img.save(os.path.join(out_dir, "%s_%s.png" % (base, tag)), format="PNG")
        if main.find(tag) is None:
            # in LabVIEW's order, ICON - icl4 - icl8
            el = ET.Element(tag)
            ET.SubElement(el, "Section", {"Index": "0", "Format": "png", "File": "%s_%s.png" % (base, tag)})
            after = main.find("ICON")
            main.insert(list(main).index(after) + 1 if after is not None else len(main), el)


def place_obj(o, top, left):
    b = o.find("bounds")
    if b is None:
        return
    t, l, _, _ = lvheap.parse_bounds(b.text)
    move_obj(o, top - t, left - l)


def vi_label(ddo):
    for part in ddo.find("partsList") if ddo.find("partsList") is not None else []:
        if part.get("class") == "label" and part.findtext("partID") == "16":
            t = part.findtext("textRec/text") or ""
            t = t[1:-1] if t.startswith('"') and t.endswith('"') else t
            # pylabview writes control characters other than LF and TAB as literal &#xNN; text;
            # a label that is one NUL is EMPTY, as the reader reads it (_L_localizedStrings.vi)
            return re.sub(r"&#x([0-9A-Fa-f]{2});", lambda m: chr(int(m.group(1), 16)), t).replace("\x00", "")
    return ""


def label_shown(el):
    """labelVisible= on a <Constant>: "true" keeps its label SHOWN when tidy_constants hides every
    other constant's (the house rule) - a constant whose name documents the diagram (Gain, Offset).
    "false" or absent is the default. Any other value is refused: until 2026-12-15 an attribute the
    composer did not know - label="visible" in the gap report of 2026-12-14 - was dropped in silence."""
    v = el.get("labelVisible")
    if v is None or v == "false":
        return False
    if v == "true":
        return True
    raise Unsupported("Constant %r: labelVisible=%r is not \"true\" or \"false\"" % (el.get("_name"), v))


def unescape(s):
    """AIXML escapes a few characters in names as \\XX hex - and a BACKSLASH in a terminal name
    as a doubled backslash: NI writes the label `delimiter (\\t)` as `delimiter (\\\\t)`,
    counted in its own exports, where a value would carry \\5C."""
    out, i = [], 0
    while i < len(s):
        if s.startswith("\\\\", i):
            out.append("\\")
            i += 2
        elif s[i] == "\\" and i + 2 < len(s) + 1 and all(c in "0123456789ABCDEFabcdef" for c in s[i + 1:i + 3]):
            out.append(chr(int(s[i + 1:i + 3], 16)))
            i += 3
        else:
            out.append(s[i])
            i += 1
    return "".join(out)


# Heap classes read and composed as primitives. The Network Streams' Write/Read Single Element
# nodes are sharedVariableDynamicWrite/Read: a resource ID in hex (SharedVariableDynamicResID 5CF6
# = 23798, beside the stream prims 23794-23811) and each input's slot as a hex terminal_ID where a
# prim writes a decimal parmIndex (issue #96, 2026-10-21). The Shared Variable API's Open Variable
# Connection is the same kind of node, sharedVariableDynamicOpen with ResID 5CE3 = 23779; Read
# Variable is sharedVariableDynamicRead 5CE5 (request of 2026-11-28, point 6; parts cut from NI's
# `Shared Variable Client - Variable API.vi`, 2026-11-29).
PRIM_CLASSES = ("prim", "sharedVariableDynamicRead", "sharedVariableDynamicWrite", "sharedVariableDynamicOpen")


def tag_class(tree, node_name=None):
    """The VI Server class NI's exporter writes for a property or invoke node on a user-defined TAG
    refnum (RefType UsrDefndTag): `GenClassTag.<Ident>.<TypeName>` - `NetworkStream.DataExchange`,
    `nisyscfgSession.nisyscfg` - except DAQmx, whose one `Task` refnum carries five property classes
    and is named by the NODE: `GenClassTag.DAQmx Timing.NIDAQ` (learn_node_classes.py over 21 VIs,
    98 nodes, 2026-10-21; issue #96). An IVI instrument session is named by its driver,
    `IVI.niRFSA`, as NI's export writes `type="{IVI.niRFSA}"` (2026-10-30). None for any other
    refnum. A TYPEDEF'd refnum is read through: an IMAQdx session is the driver's `IMAQdx
    Session` typedef around `GenClassTag.IMAQdx.IMAQdx` (2026-11-13)."""
    while tree is not None and tree.get("Type") == "TypeDef":
        tree = next((c for c in tree if c.tag == "TypeDesc"), None)
    if tree is not None and tree.get("RefType") == "IVIRef" and tree.get("Ident"):
        return "IVI.%s" % tree.get("Ident")
    if tree is None or tree.get("RefType") != "UsrDefndTag" or not tree.get("TypeName"):
        return None
    node_name = (node_name or "").strip('"')
    if tree.get("TypeName") == "NIDAQ" and node_name:
        return "GenClassTag.%s.%s" % (node_name, tree.get("TypeName"))
    if tree.get("Ident"):
        return "GenClassTag.%s.%s" % (tree.get("Ident"), tree.get("TypeName"))
    return "GenClassTag.%s.%s" % (node_name, tree.get("TypeName")) if node_name else None


def session_class(tree):
    """The class NI's export writes on a property node whose reference is a VISA session -
    `Visa.<Ident>` (`Visa.Instr`, `Visa.USB Raw`) - or a user-defined refnum -
    `GenClass.<Ident>.<TypeName>` (`GenClass.nisysapiHardware.nisysapi`), as vi2aixml.py's
    _vi_server_class names them. None for any other refnum. Both were refused as `class ... is
    not composable yet` (palette sweep, 2026-11-19: 11 + 9 NI examples)."""
    while tree is not None and tree.get("Type") == "TypeDef":
        tree = next((c for c in tree if c.tag == "TypeDesc"), None)
    if tree is None or tree.get("Type") != "Refnum":
        return None
    if tree.get("RefType") == "VisaRef":
        return "Visa.%s" % (tree.get("Ident") or "Instr")
    if tree.get("RefType") == "UsrDefined" and tree.get("Ident") and tree.get("TypeName"):
        return "GenClass.%s.%s" % (tree.get("Ident"), tree.get("TypeName"))
    return None


def prim_res_id(node):
    """A primitive-like node's resource ID as the name tables key it (decimal text), or None."""
    rid = node.findtext("primResID")
    if rid is None and node.findtext("SharedVariableDynamicResID"):
        rid = str(int(node.findtext("SharedVariableDynamicResID"), 16))
    return rid


def term_slot(dco, node_class="prim"):
    """A primitive terminal's slot as the name tables key it: its parmIndex, else - on a
    sharedVariableDynamic node - its hex terminal_ID in decimal, else 'out'."""
    pidx = dco.findtext("parmIndex")
    if pidx:
        return pidx
    if node_class != "prim" and dco.findtext("terminal_ID"):
        return str(int(dco.findtext("terminal_ID"), 16))
    return "out"


def pairs(attr):
    """'x:5.value,y:7.out' -> [('x', '5.value'), ('y', '7.out')]; an empty net is None."""
    out = []
    for item in (attr or "").split(","):
        if not item:
            continue
        term, _, net = item.rpartition(":")
        out.append((unescape(term), net or None))
    return out


def rep_key(name, n):
    """The n-th terminal of one name: Build Array's and Unbundle's `element` repeats."""
    return name if n == 0 else "%s#%d" % (name, n)


def keyed(ps):
    """pairs() with repeated terminal names numbered in order: element, element#1, ..."""
    seen, out = {}, []
    for t, n in ps:
        out.append((rep_key(t, seen.get(t, 0)), n))
        seen[t] = seen.get(t, 0) + 1
    return out


_PRIM_NAMES = None


def _prim_names():
    global _PRIM_NAMES
    if _PRIM_NAMES is None:
        _PRIM_NAMES = set(load_names()[0])
    return _PRIM_NAMES


def out_key(el, tname):
    """The endpoint key of an OUTPUT terminal: its name, or name + NUL + "out" when an input of
    the same element has that name too. A subVI's pane may carry an input and an output with one
    label - mxLvGetProjectPath.vi's `Item` in and `Item` out - and keyed by name alone both ends
    landed on ONE terminal: a wire into it and a wire out of it, three "Insane Wire {sub}" and a
    FATAL DAbort (NI's Get Item Info.vi, 2026-10-10). Only subVI calls and invoke nodes, which
    name terminals after the callee's labels; a primitive keeps its own naming rules. A PROPERTY
    NODE too: `write+Value,read+Value` is two terminals both named Value, and keyed by name the
    write's constant and the read's indicator met on one - the same three insane wires and DAbort,
    found by the suite's t168 on 2026-10-20."""
    if el.tag == "Call" or (el.tag == "Node" and (el.get("_name") in ("Invoke Node", "Register For Events", "Property Node",
                                                                  "Call Parent Class Method", "Formula Node", "MATLAB script",
                                                                  "Call By Reference", "Call Library Function Node",
                                                                  "Start Asynchronous Call", "Wait On Asynchronous Call",
                                                                  "Register Event Callback")
                                                  or unescape(el.get("_name") or "") in _prim_names())):
        # ...and a PRIMITIVE: Rotate Right With Carry's input and output are both `value`, and
        # keyed by name alone the wire in and the wire out met on one terminal - LabVIEW died
        # loading NI's Lossy Stream.vi composed (2026-11-07). A REPEATED name is compared in its
        # keyed form (`x#1`): a CLFN lists each parameter on both sides, two of one label among them
        ins = pairs(el.get("inputs"))
        if tname in {t for t, _ in ins} | {t for t, _ in keyed(ins)}:
            return tname + "\x00out"
    return tname


_FONT = {}


def text_width(s):
    """How wide LabVIEW draws s on a block diagram, in px: the sum of its characters' advances in
    the diagram font (parts/font-widths.json - Segoe UI 11 px, read off GDI and fitted against
    the boxes LabVIEW sized itself, 2026-10-12). A character outside the table counts 6."""
    if not _FONT:
        p = os.path.join(lvheap.own_parts(), "font-widths.json")
        _FONT.update(json.load(open(p, encoding="utf-8"))["advances"] if os.path.exists(p) else {})
    return sum(float(_FONT.get(str(ord(c)), 6)) for c in s)


INT_TYPES = set(INT_RANGE)


def numeric_display(value, t):
    """The text a numeric constant shows: an integer as such, a float as LabVIEW's default
    %#_g - six significant digits, no trailing zeros, an exponent as E-3."""
    try:
        v = float(unescape(value or "0"))
    except ValueError:
        return value or "0"
    if t in INT_TYPES:
        return str(int(v))
    s = "%.6g" % v
    if "e" in s:
        m, e = s.split("e")
        s = "%sE%d" % (m, int(e))
    return s


def const_value(tree, value):
    """A constant's ConstValue as LabVIEW writes it in the heap: big-endian flattened data,
    and ONE EXTRA ZERO BYTE when the data is all zero. Measured over 120 NI VIs, every
    numeric, boolean and string constant: a default value carries exactly one more byte than
    its type, a non-default one never does - 0 as int32 is 0000000000, false is 0000, the
    empty string 0000000000. Without that byte a zero constant breaks the VI on its own."""
    h = _const_value(tree, value)
    return h + "00" if set(h) <= {"0"} else h


class Verbatim(str):
    """A literal item written in DOUBLE QUOTES: its text as it stands, never unescaped."""


def _text(value):
    """A scalar literal's text: a quoted item verbatim, anything else with AIXML's \\XX undone."""
    return value if isinstance(value, Verbatim) else unescape(value or "")


def _quote_end(s, open_, nested):
    """The index of the quote closing the one at `open_`: the first later quote followed, past
    spaces, by a comma or the end - or, inside a nested list, a closing bracket. None when there
    is none, and the quote is then an ordinary character. ComValues.QuoteEnd's rule."""
    q = s.find('"', open_ + 1)
    while q >= 0:
        a = q + 1
        while a < len(s) and s[a] == " ":
            a += 1
        if a >= len(s) or s[a] == "," or (nested and s[a] in "]}"):
            return q
        q = s.find('"', q + 1)
    return None


def split_items(s):
    """Top-level items of a literal's inside, QUOTE-AWARE: an item in double quotes comes back
    as a Verbatim without its quotes, and a quoted element of a NESTED list is skipped whole, so
    a comma or bracket inside it is not structure at this level either. The same rule as the run
    tool's ComValues.SplitItems: until 2026-11-05 the composer split `[",,"]` into three items
    while a run took it as one string."""
    items, i = [], 0
    while True:
        k = i
        while k < len(s) and s[k] == " ":
            k += 1
        close = _quote_end(s, k, False) if k < len(s) and s[k] == '"' else None
        if close is not None:
            items.append(Verbatim(s[k + 1:close]))
            a = close + 1
            while a < len(s) and s[a] == " ":
                a += 1
            if a >= len(s):
                return items
            i = a + 1
            continue
        depth, j, at_elem = 0, i, False
        while j < len(s):
            c = s[j]
            if at_elem and c == " ":
                j += 1
                continue
            if at_elem and c == '"' and depth > 0:
                end = _quote_end(s, j, True)
                if end is not None:
                    j, at_elem = end + 1, False
                    continue
            at_elem = False
            if c in "[{":
                depth, at_elem = depth + 1, True
            elif c in "]}":
                depth -= 1
            elif c == "," and depth == 0:
                break
            elif c == ",":
                at_elem = True
            j += 1
        items.append(s[i:j])
        if j >= len(s):
            return items
        i = j + 1


def parse_literal(s):
    """An AIXML compound value - '[7,true]', '[1,2,3]', '[[1,2],[3,4]]', '[false,0,]' - into
    nested lists of still-escaped scalar strings. Commas inside a string arrive as \\2C, or the
    item is written in double quotes and taken verbatim (`["a,b",c]` is two strings)."""
    if isinstance(s, Verbatim):
        return s
    # a SCALAR keeps its spaces - `[ Close? ,1]` composed "Close?" until 2026-11-29 while the run
    # tool (ComValues.Literal) kept " Close? "; numbers, booleans and enums strip for themselves
    if not (s or "").strip().startswith("["):
        return s or ""
    s = s.strip()
    if not s.endswith("]"):
        raise Unsupported("literal %r opens a list it never closes" % s)
    inner = s[1:-1]
    if inner == "":
        return []
    return [parse_literal(x) for x in split_items(inner)]


def _bad_literal(tree, value, why):
    return Unsupported("value %r does not fit %s: %s - a wrong literal used to compose in silence "
                       "as the type's default" % (value, tree.get("Type"), why))


def _flat(tree, value):
    """Flattened data, big-endian, as LabVIEW's DefaultData/ConstValue carry it: a cluster is
    its fields in order, an array is one int32 per dimension then the elements (measured:
    array{int32} [1,2,3] = 00000003 00000001 00000002 00000003; cluster{int32,bool} [7,true] =
    00000007 01)."""
    t = tree.get("Type")
    if t in ("Map", "Set"):
        # an EMPTY map or set flattens to its int32 count, 0 - NI's "empty map" constant carries
        # 0000000000 (Map Collection - Comparing Test Results.vi), the count plus the zero byte
        # const_value adds to all-zero data. A literal with entries is not measured yet
        if value in (None, "", "[]", "{}", "0") or value == []:
            return "00000000"
        raise Unsupported("a %s value with entries is not composable yet - leave it empty and "
                          "fill it on the diagram (Insert Into Map, Insert Into Set)" % t.lower())
    if t == "Cluster":
        vals = parse_literal(value) if isinstance(value, str) else value
        if not isinstance(vals, list):
            if vals.strip() not in ("", "0"):   # `0`: the reader's default for a cluster until 2026-10
                raise _bad_literal(tree, value, "a cluster is written [field,field,...]")
            vals = []
        fs = fields(tree)
        if len(vals) > len(fs):
            raise _bad_literal(tree, value, "%d items for %d fields" % (len(vals), len(fs)))
        return "".join(_flat(f, vals[i] if i < len(vals) else "") for i, f in enumerate(fs))
    if t == "Array":
        vals = parse_literal(value) if isinstance(value, str) else value
        if not isinstance(vals, list):
            if vals.strip() not in ("", "0"):   # `0`: as for a cluster, the reader's old default
                raise _bad_literal(tree, value, "an array is written [item,item,...]")
            vals = []
        ndims = len(tree.findall("Dimension"))
        elem = elem_of(tree)
        compound = elem.get("Type") in ("Cluster", "Array")
        dims, cur = [], vals
        for _ in range(ndims):
            dims.append(len(cur) if isinstance(cur, list) else 0)
            cur = cur[0] if isinstance(cur, list) and cur else []

        def leaves(v, depth, shape):
            # the nesting must match the rank: `[[true,false,true]]` for a 1D bool array composed
            # as [FALSE] (one element, the inner list read as a boolean), and a ragged 2D literal
            # as rows of the wrong length - both silently, found by an ATM build's LUnit tests
            if depth == 0:
                if isinstance(v, list) and not compound:
                    raise _bad_literal(tree, value, "nested deeper than the array's %d dimension(s)" % ndims)
                return [v]
            if not isinstance(v, list):
                raise _bad_literal(tree, value, "%r where a list of %d dimension(s) belongs" % (v, depth))
            if len(v) != shape[0]:
                raise _bad_literal(tree, value, "ragged - rows of %d and %d items" % (shape[0], len(v)))
            return [x for item in v for x in leaves(item, depth - 1, shape[1:])]
        return "".join(struct.pack(">i", d).hex().upper() for d in dims) + \
            "".join(_flat(elem, x) for x in leaves(vals, ndims, dims))
    if isinstance(value, list):
        raise _bad_literal(tree, value, "a list where a scalar belongs")
    if t in ENUM_BASE.values():
        labels = [e.text for e in tree.findall("EnumLabel")]
        v = _text(value or "0")
        if v not in labels:
            v = v.strip()
        idx = labels.index(v) if v in labels else int(float(v or 0))
        return struct.pack(INT_FMT["Num" + t[4:]], idx).hex().upper()
    return _const_value(tree, value)


def mac_roman_text(s):
    """`s` with every character MacRoman lacks replaced - the skeleton's heap is MacRoman, and
    pylabview refuses the whole VI on one such character (`'charmap' codec can't encode '\\xad'`:
    a soft hyphen in a comment of WA Denoise (Manual Threshold).vi, `\\xd7` in a JKI picture VI,
    vi.lib sweep 2026-11-08). A character with a compatibility form keeps it (NFKD), a soft
    hyphen is dropped, anything else becomes `?`."""
    try:
        s.encode("mac_roman")
        return s
    except UnicodeEncodeError:
        pass
    import unicodedata
    out = []
    for ch in s:
        try:
            ch.encode("mac_roman")
            out.append(ch)
            continue
        except UnicodeEncodeError:
            pass
        if ch == "\xad":
            continue
        alt = {"\xd7": "x", "−": "-"}.get(ch) or unicodedata.normalize("NFKD", ch)
        try:
            alt.encode("mac_roman")
            out.append(alt)
        except UnicodeEncodeError:
            out.append("?")
    return "".join(out)


# authored text as pylabview has to be handed it - lvheap.lv_text says why
lv_text = lvheap.lv_text


# not a line feed or tab (pylabview leaves those), and not a CR: written raw, the XML parser
# turned CR LF into LF, which every composed label has relied on
_HEAP_CONTROL_CHARS = re.compile("[\x00-\x08\x0b\x0c\x0e-\x1f]")


def escape_heap_control_chars(root):
    """A control character in heap TEXT (not a line break, not a tab) as pylabview spells it in
    its heap XML - `&#x00;`, which its reader turns back into the byte (LVxml
    unescape_cdata_control_chars). Written raw, the heap file was not well-formed XML and the
    rebuild died: TLS Client and Server with Self-Signed Server Certificate.vi has a comment that
    STARTS with a NUL, which the reader carries as `\\00` (2026-12-10)."""
    for el in root.iter():
        if el.text and _HEAP_CONTROL_CHARS.search(el.text):
            el.text = _HEAP_CONTROL_CHARS.sub(lambda m: "&#x%02X;" % ord(m.group()), el.text)


def fit_heap_text(root):
    """Every quoted string of a heap tree (pylabview writes string content as `"..."`) made
    MacRoman-safe in place."""
    for e in root.iter():
        t = e.text
        if t and len(t) >= 2 and t[0] == '"' and t[-1] == '"':
            fixed = mac_roman_text(t)
            if fixed is not t:
                e.text = fixed


def heap_uint(n):
    """An unsigned count as raw heap content: whole bytes, big-endian, as few as hold it. `%X`
    wrote a formula of 13 characters as `D`, which pylabview cannot read back (`fromhex() arg must
    contain an even number of hexadecimal digits` - Formula Template.vi, vi.lib sweep 2026-11-08).
    NI's parts carry one byte (09, 5F). The value is SIGNED: LabVIEW writes 0xF9 as `00F9` (a CLFN's
    funcTD in Complex SVD Decomposition.vi; `0107`, `011E` beside it), and a one-byte `9D` read as a
    negative type id killed LabVIEW on load - `Insanity detected in heap BDHP: {id }`, 46 of 655
    composed CLFN VIs, every one with more than 127 types (2026-11-08)."""
    for width in (1, 2, 4):
        if n < 1 << (8 * width - 1):
            return "%0*X" % (2 * width, n)
    raise Unsupported("count %d does not fit a heap integer" % n)


def heap_int(n):
    """A SIGNED integer as raw heap content: whole bytes, big-endian two's complement, as few as
    hold it - a ring's ringSparseValues in NI's parts read `FF` for -1, `00` for 0, `3C8C`."""
    for width in (1, 2, 4):
        if -(1 << (8 * width - 1)) <= n < 1 << (8 * width - 1):
            return "%0*X" % (2 * width, n & ((1 << (8 * width)) - 1))
    raise Unsupported("integer %d does not fit a heap integer" % n)


def _quad(x):
    """A float as LabVIEW flattens an extended: IEEE 754 binary128, big-endian - measured,
    100 is 4005 9000 0000 0000 0000 0000 0000 0000."""
    import math
    if x == 0:
        return "00" * 16
    sign = 1 if math.copysign(1.0, x) < 0 else 0
    if math.isnan(x):
        # a quiet NaN: all-ones exponent, the fraction's top bit set (frexp of a NaN cannot be
        # packed - `Mean (CDB).vi`, vi.lib sweep 2026-11-08)
        return ("%04X" % ((sign << 15) | 0x7FFF)) + "8000" + "00" * 12
    if math.isinf(x):
        return ("%04X" % ((sign << 15) | 0x7FFF)) + "00" * 14
    m, e = math.frexp(abs(x))                   # x = m * 2^e, 0.5 <= m < 1
    frac = int((m * 2 - 1) * (1 << 52)) << 60   # 52 bits of a double into 112
    return ("%04X" % ((sign << 15) | (e - 1 + 16383))) + ("%028X" % frac)


_REAL = r"(?:nan|inf(?:inity)?|(?:\d+\.?\d*|\.\d+)(?:e[+-]?\d+)?)"


def _complex(value):
    """'3', '1.5+2i', '-1-0.5i', '1e-05+2e+03i', 'nan+nani' -> (re, im). An exponent's sign is no
    split point (`1e-05+2i` was refused until 2026-11-08), and `nannani` - what the reader wrote
    for a NaN imaginary part until then - is read as NaN + NaN i."""
    v = unescape(value or "0").replace(" ", "").lower()
    m = (re.fullmatch(r"([+-]?%s)(?:([+-]?%s)i)?" % (_REAL, _REAL), v)
         or re.fullmatch(r"()([+-]?%s)i" % _REAL, v))
    if not m:
        raise Unsupported("complex literal %r is not readable" % value)
    return float(m.group(1) or 0), float(m.group(2)) if m.group(2) else 0.0


def _int_literal(value):
    """An integer literal EXACTLY: int(float(...)) rounds 18446744073709551615 up past uint64's
    range (dfd_DFXP negate (vv).vi, vi.lib sweep 2026-11-08). A float literal is truncated as
    before."""
    v = (value or "0").strip()
    try:
        return int(v, 0) if v.lower().startswith(("0x", "-0x")) else int(v)
    except ValueError:
        return int(float(v or 0))


LV_EPOCH = None  # 1904-01-01T00:00:00Z, set on first use


def timestamp_hex(text, tree=None):
    """A LabVIEW timestamp literal -> its 16 flattened bytes: int64 whole seconds since
    1904-01-01 00:00:00 UTC, then uint64 fractions of a second (2^-64). The literal is ISO 8601 -
    `2026-11-29T12:34:56.789Z`, an offset `+01:00`, no offset read as UTC - or a plain number of
    LabVIEW seconds (`3847000000.5`); empty is zero, LabVIEW's empty timestamp. Microsecond
    precision from ISO, exact decimal fractions from a number. Measured 2026-11-29: written,
    run, read back by LabVIEW (docs/aixml-reference.md, "Timestamp literals")."""
    import datetime
    import decimal
    global LV_EPOCH
    if LV_EPOCH is None:
        LV_EPOCH = datetime.datetime(1904, 1, 1, tzinfo=datetime.timezone.utc)
    s = (text or "").strip()
    if not s:
        return "00" * 16
    try:
        total = decimal.Decimal(s)
        if not total.is_finite():
            raise decimal.InvalidOperation
    except decimal.InvalidOperation:
        try:
            dt = datetime.datetime.fromisoformat(s.replace("z", "Z"))
        except ValueError:
            raise _bad_literal(tree if tree is not None else ET.Element("TypeDesc", {"Type": "MeasureData"}), text,
                               "a timestamp is ISO 8601 (2026-11-29T12:34:56.789Z) or LabVIEW seconds "
                               "since 1904 (3847000000.5)")
        if dt.tzinfo is None:
            dt = dt.replace(tzinfo=datetime.timezone.utc)
        micros = (dt - LV_EPOCH) // datetime.timedelta(microseconds=1)
        total = decimal.Decimal(micros) / decimal.Decimal(1000000)
    whole = int(total.to_integral_value(rounding=decimal.ROUND_FLOOR))
    frac = int(((total - whole) * (1 << 64)).to_integral_value(rounding=decimal.ROUND_HALF_EVEN))
    if frac >= 1 << 64:
        whole, frac = whole + 1, 0
    return struct.pack(">qQ", whole, frac).hex().upper()


def _const_value(tree, value):
    t = tree.get("Type")
    if t == "FixedPoint":
        return fixed_hex(tree, value)
    if t.startswith("Unit") and tree.find("PhysUnit") is not None:
        # a numeric with a unit holds its value in SI BASE units, flattened as the plain number
        # (NI's Map Collection example: 9.9999999999999995e-07 for 1 mg/L as kg m^-3)
        t = "Num" + t[4:]
    if t in ("Cluster", "Array", "Map", "Set") or t in ENUM_BASE.values():
        return _flat(tree, value)
    if isinstance(value, list):
        raise _bad_literal(tree, value, "a list where a scalar belongs")
    if t == "NumFloat64":
        return struct.pack(">d", float(value or 0)).hex().upper()
    if t == "NumFloat32":
        return struct.pack(">f", float(value or 0)).hex().upper()
    if t in INT_FMT:
        return struct.pack(INT_FMT[t], _int_literal(value)).hex().upper()
    if t == "Boolean":
        # true/false (NI's exports), 1/0; anything else - T, yes, a stray list - was false in
        # silence until 2026-11-05
        b = (value or "").strip().lower()
        if b not in ("true", "false", "1", "0", ""):
            raise _bad_literal(tree, value, "a boolean is true or false")
        return "01" if b in ("true", "1") else "00"
    if t == "LVVariant" and not value:
        # an EMPTY variant, the only one NI's exports write (value=""): flattened with the
        # version stamp of the LabVIEW that wrote it, read off probes/pclean.xml's constant
        return "2600800000000001000400000001000000000000"
    if t in ("String", "Tag"):
        # a Tag constant (a DAQmx terminal name ...) is flattened like a string: measured
        # 0000000C 4F6E626F617264436C6F636B for "OnboardClock"
        b = lvheap.value_bytes(_text(value))
        return (struct.pack(">I", len(b)) + b).hex().upper()
    if t == "NumFloatExt":
        return _quad(float(value or 0))
    if t in ("NumComplex128", "NumComplex64"):
        re_, im = _complex(value)
        f = ">d" if t == "NumComplex128" else ">f"
        return (struct.pack(f, re_) + struct.pack(f, im)).hex().upper()
    if t == "NumComplexExt":
        re_, im = _complex(value)
        return _quad(re_) + _quad(im)
    if t == "MeasureData" and tree.get("Flavor") == "TimeStamp":
        # a TIMESTAMP literal - OUR extension (request of 2026-11-28, point 7; NI's converter
        # discards any value): ISO 8601 or LabVIEW's seconds since 1904, empty is zero
        return timestamp_hex(_text(value), tree)
    if t == "Path":
        v = _text(value)
        if not v:
            # LabVIEW's empty path, as NI's own constants carry it: type 0, no components
            body = struct.pack(">HH", 0, 0)
        else:
            absolute = len(v) > 1 and v[1] == ":"
            comps = [c for c in v.replace("/", "\\").split("\\") if c]
            if absolute:
                # the drive is stored WITHOUT its colon - LabVIEW adds it back: `C:` as written
                # read back `C::\probe\in.txt` (t122, 2026-10-10)
                comps[0] = comps[0].rstrip(":")
            body = struct.pack(">HH", 0 if absolute else 1, len(comps))
            for c in comps:
                cb = lvheap.value_bytes(c)
                body += struct.pack(">B", len(cb)) + cb
        return (b"PTH0" + struct.pack(">I", len(body)) + body).hex().upper()
    if t == "Refnum" and tree.get("RefType") == "UsrDefTagFlt":
        # NI Vision's IMAQ Image, the null one: NI's converter writes 20 bytes for it -
        # 00000000 00000000 00000000 00000001 00000000 (its build of probes/ptypes-imaq.xml,
        # 2026-11-13) - and the composer's 4-byte null refnum broke the VI on its own (a lone
        # image constant, execState 0, while a control wired to an indicator ran)
        if (value or "").strip():
            raise Unsupported("an IMAQ Image constant has no literal value (%r)" % value)
        return "0000000000000000000000000000000100000000"
    if t == "Refnum" and tree.get("RefType") in ("IVIRef", "VisaRef", "UsrDefndTag"):
        # an IVI or VISA session or a DAQmx task holds its NAME, flattened like a string: NI's
        # converter wrote 00000007 53696D52465341 for value="SimRFSA" (probes/pivi-sim.xml),
        # 00000010 + "GPIB0::22::INSTR" for a VISA constant and 00000009 + "OtherTask" for a
        # DAQmx task one, the same for each control's default (probes/pvisa-values.xml,
        # 2026-10-30); the null one is the empty name, 00000000
        b = lvheap.value_bytes(unescape(value or ""))
        return (struct.pack(">I", len(b)) + b).hex().upper()
    if t == "Refnum":
        # a refnum constant is the null refnum - 4 zero bytes (an AIXML-generated probe wrote
        # 0000000000: those plus the default marker); there is no literal for a live one
        if (value or "").strip():
            raise Unsupported("a refnum constant has no literal value (%r)" % value)
        return "00000000"
    raise Unsupported("no constant encoding for %s" % t)


def _tsv(path):
    if not os.path.exists(path):
        return []
    with open(path, encoding="utf-8") as f:
        return [r for r in csv.reader((l for l in f if not l.startswith("#")), delimiter="\t")
                if r and r[0] != "primResID"]


# A terminal whose NI name depends on the instance: Get Waveform Attribute's slot 1 is `values`
# with `name` unwired (every attribute) and `value` with it wired - NI's converter wrote `value`
# for the Read CSV cold build's Summarize Waveforms.vi, slots 4/5/6/out read off that VI's heap
# (2026-10-27).
TERM_ALIASES = {("8208", "1"): ("value",)}


def load_names():
    """primitive-names.tsv / terminal-names.tsv (experiments/pylabview), plus local supplements:
    names primitive-names.tsv lacks (Greater?, Greater Or Equal? ... primitive-names-extra.tsv),
    terminal names learned from NI's exports and re-harvested on 2026-10-10."""
    prim_by_name = {}
    for row in _tsv(os.path.join(TABLES, "primitive-names.tsv")) + _tsv(os.path.join(HERE, "primitive-names-extra.tsv")):
        # the tables keep AIXML's escaping, XML entities AND \XX ("Boolean To (0\2C1)"),
        # while a node's _name is compared unescaped
        rid, name = row[0], unescape(html.unescape(row[1]))
        seen = int(row[2]) if len(row) > 2 and row[2].isdigit() else 0
        if name not in prim_by_name or seen > prim_by_name[name][1]:
            prim_by_name[name] = (rid, seen)
    # LabVIEW's OWN names (labview.rsc, block DNm#; learn_primitives.py), last: a name the tables
    # above already map keeps its primResID, so only primitives nothing else named come from here
    # - the 134 palette primitives no NI example uses, among them (2026-12-10)
    # ONLY where a prim part exists: DNm# names every node class too (Build Array, Bundle, Property
    # Node, Format Into File ...), and 57 such names of NI's code would have turned from the
    # composer's own node templates into "primitives" (`nm not in self.prim_by_name` decides it)
    for row in _tsv(os.path.join(HERE, "primitive-names-labview.tsv")):
        if os.path.exists(os.path.join(HERE, "parts", "prim__%s.xml" % row[0])):
            prim_by_name.setdefault(unescape(html.unescape(row[1])), (row[0], 0))
    terms = {}
    for row in _tsv(os.path.join(TABLES, "terminal-names.tsv")):
        terms[(row[0], row[2])] = unescape(html.unescape(row[3]))
    for extra in ("terminal-names-learned.tsv", "terminal-names-extra.tsv", "terminal-names-labview.tsv"):
        for row in _tsv(os.path.join(HERE, extra)):
            terms.setdefault((row[0], row[2]), unescape(html.unescape(row[3])))
    return {n: r for n, (r, _) in prim_by_name.items()}, terms


def load_pane_tables():
    codes, geo = {}, {}
    with open(os.path.join(DOCS, "connector-pane-typecodes.tsv"), encoding="utf-8") as f:
        for l in f:
            if l.startswith("#") or not l.strip():
                continue
            c = l.rstrip("\n").split("\t")
            # UPRIGHT, from the conId: the code's low three bits are the pane's orientation and
            # must agree with conPane `permutation`, which a composed pane never carries
            codes[int(c[0])] = ((int(c[0]) - 4800) << 3, int(c[2]))
    return codes


def load_pane_geometry():
    """conId -> {slot: (top, left, bottom, right)} from docs/connector-pane-patterns.tsv.
    The table writes a slot as left,top,right,bottom; a heap termBounds is top,left,bottom,right
    - checked against a call node on 4815, whose slot 1 reads 24,16,32,24 in the table and
    (16, 24, 24, 32) in the heap."""
    geo = {}
    with open(os.path.join(DOCS, "connector-pane-patterns.tsv"), encoding="utf-8") as f:
        for l in f:
            c = l.rstrip("\n").split("\t")
            if l.startswith("#") or len(c) < 9 or not c[0].isdigit():
                continue
            slots = {}
            for item in c[8].split(";"):
                if ":" in item:
                    i, b = item.split(":")
                    x0, y0, x1, y1 = [int(v) for v in b.split(",")]
                    slots[int(i)] = (y0, x0, y1, x1)
            geo[int(c[0])] = slots
    return geo


class Parts:
    def __init__(self, d):
        self.d = d

    def get(self, key):
        p = os.path.join(self.d, key.replace("/", "__").replace(".", "_") + ".xml")
        if not os.path.exists(p):
            return None
        root = ET.parse(p).getroot()
        types = list(root.find("types"))
        # A part harvested before 2026-10-10 may carry its DONOR's type ids inside a typedef's
        # inline type (lvheap.Bundle._inline); composed from, it yields a VI whose typedef points
        # at unrelated types and loads broken. Refused by name - repair_nested_types.py fixes it.
        # NOT inside an LVVariant: a variant that stores its types inline numbers them in its OWN
        # list (<DataType Index="0">), and a typedef there names them by that index - a Network
        # Stream endpoint's NI_VAR_DATATYPE does (issue #96, 2026-10-21).
        def outside_variants(el):
            for c in el:
                if c.tag != "LVVariant":
                    yield c
                    yield from outside_variants(c)
        for t in types:
            for n in [t] + list(outside_variants(t)):
                if n.tag == "TypeDesc" and n.get("Nested") == "True" and \
                        any(c.tag == "TypeDesc" and c.get("TypeID") is not None for c in n):
                    raise Unsupported("part %s carries its donor's type ids inside a typedef - run "
                                      "repair_nested_types.py on %s" % (key, self.d))
        heap = copy.deepcopy(list(root.find("heap"))[0])
        images = {int(i.get("index")): i.text for i in root.find("images")} if root.find("images") is not None else {}
        if images:
            heap.set("_images", json.dumps(images))   # carried to instantiate(), removed there
        if root.find("piccs") is not None:
            heap.set("_piccs", json.dumps({int(i.get("index")): i.text for i in root.find("piccs")}))
        if root.find("strs") is not None:
            heap.set("_strs", json.dumps({s.get("Index"): ET.tostring(s, encoding="unicode")
                                          for s in root.find("strs")}))
        return heap, types, root.get("source")

    def clean(self, key):
        p = os.path.join(self.d, key.replace("/", "__").replace(".", "_") + ".xml")
        with open(p, encoding="utf-8") as f:
            head = f.read(600)
        return 'clean="1"' in head


class Diagram:
    """One block diagram: the VI's root, or the inside of a structure. Every diagram has its
    own sRN (the node that owns constants and front-panel terminals), its own z-order list,
    node list and signal list - a wire never crosses a diagram, a tunnel splits it in two."""

    def __init__(self, diag_el, owner=None):
        self.el = diag_el
        self.z = diag_el.find("zPlaneList")
        self.nodes = diag_el.find("nodeList")
        self.srn = self.nodes.find("SL__arrayElement[@class='sRN']")
        self.srn_terms = self.srn.find("termList")
        self.signals = diag_el.find("signalList")
        self.owner = owner          # the AIXML <Structure>, None for the root
        self.placed = []            # (heap object with bounds, AIXML element)
        self.sublabel = None        # its subdiagram label: {"text", "grey", "h"} (label=)

    def lists(self):
        return (self.z, self.nodes, self.srn_terms, self.signals)


_CLASS_DATA = {}


def class_private_data(tree, search_dirs, resolver=None):
    """A CLASS wire's private data cluster, for a Bundle/Unbundle By Name on it inside a class
    member; any other type as it is. The class is the refnum's qualified name, its file found as
    a Call's would be, and the cluster read off NI.LVClass.FlattenedPrivateDataCTL through
    scripts/pylv-class-privatedata.py's decoder. MGI's Path Selector Store.vi and Restore.vi were
    refused "input is Refnum, not a cluster", and read with leaf names where NI's export writes
    the paths (P.Style) - the reader and the composer share this (2026-10-22)."""
    if tree is None or tree.get("Type") != "Refnum" or tree.get("RefType") != "UDClassInst":
        return tree
    qual = [i.get("Text") for i in tree.findall("Item")]
    if not qual:
        raise Unsupported("a Bundle/Unbundle By Name on a class wire whose class is not named "
                          "(the reader writes it after </VI>)")
    resolver = resolver or resolve.Resolver()
    owners = resolver._owner_files(qual[-1], search_dirs)
    if not owners:
        raise Unsupported("class %s: no such .lvclass near the VI or in the installation" % ":".join(qual))
    key = os.path.normcase(owners[0])
    if key not in _CLASS_DATA:
        import importlib.util
        spec = importlib.util.spec_from_file_location(
            "pylv_class_privatedata", os.path.join(os.path.dirname(HERE), "pylv-class-privatedata.py"))
        mod = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(mod)
        work = tempfile.mkdtemp(prefix="classdata_")
        try:
            ctl = os.path.join(work, "pdc.ctl")
            import contextlib
            import io
            with contextlib.redirect_stdout(io.StringIO()):
                mod.decode(pathlib.Path(resolve.materialize(owners[0]) or owners[0]), pathlib.Path(ctl))
            b = lvheap.Bundle(lvheap.extract(ctl, work))
            # the cluster LabVIEW labels "Cluster of class private data" - NOT always TopLevel 1:
            # a class whose fields are typedefs lists those first (MGI Path Selector: 1 a
            # Persistent Data Cluster, 2 Control Style, 3 the private data)
            found = None
            for k in range(1, len(b.toplevel) + 1):
                try:
                    t = typedef_inner(b.tree(b.flat_of_consolidated(k)))
                except (IndexError, KeyError, ValueError, TypeError):
                    break
                if t is not None and t.get("Label") == "Cluster of class private data":
                    found = t
                    break
            if found is None and b.fp is not None:
                # a private data cluster that is itself a TYPEDEF carries that typedef's label,
                # listed after the typedefs inside it (Channels Messenger's Gesture.lvclass: 1 an
                # enum, 2 Point32, 3 `gesture`) - the panel's control, the FP heap's first
                # typeDesc, is the private data (2026-11-07)
                td = b.fp.find(".//typeDesc")
                mt = re.fullmatch(r"TypeID\((\d+)\)", (td.text or "").strip()) if td is not None else None
                if mt:
                    try:
                        t = typedef_inner(b.heap_type_tree(int(mt.group(1))))
                        if t is not None and t.get("Type") == "Cluster":
                            found = t
                    except (IndexError, KeyError, ValueError, TypeError):
                        pass
            _CLASS_DATA[key] = found if found is not None else typedef_inner(b.tree(b.flat_of_consolidated(1)))
        except (SystemExit, Exception) as ex:   # noqa: BLE001 - named in the refusal
            raise Unsupported("class %s: its private data could not be read (%s)" % (":".join(qual), ex))
        finally:
            shutil.rmtree(work, ignore_errors=True)
    return _CLASS_DATA[key]


class Composer:
    def __init__(self, parts_dir):
        self.parts = Parts(parts_dir)
        self.skel = os.path.join(parts_dir, "skeleton")
        self.types = lvheap.TypeTable()
        self.types.toplevel = [None, None]   # consolidated 1, 2: filled in by the pane
        self.next_uid = 20000
        self.prim_by_name, self.term_names = load_names()
        self.pane_codes = load_pane_tables()
        self.pane_geometry = load_pane_geometry()
        wt = os.path.join(parts_dir, "wiretables.json")
        self.wiretables = json.load(open(wt)) if os.path.exists(wt) else {}
        self.wiretables["2"] = "0208"   # measured on every two-ended wire; the harvest's "01" is not
        # the hotpoint corrections the real wire geometry needs per primitive (learn_hotpoints.py)
        self.hotpoints = wire_route.Hotpoints(parts_dir)
        self.fp = ET.parse(os.path.join(self.skel, "skeleton_FPHb.xml")).getroot()
        self.bd = ET.parse(os.path.join(self.skel, "skeleton_BDHb.xml")).getroot()
        self.main = ET.parse(os.path.join(self.skel, "skeleton.xml")).getroot()
        # empty the skeleton's own two controls
        root = self.fp.find("root")
        self.ddo_list = root.find("ddoList")
        self.pane_z = root.find("paneHierarchy/zPlaneList")
        self.cons = root.find("conPane/cons")
        self.con_id = int(root.findtext("conPane/conId"))
        for lst in (self.ddo_list, self.pane_z, self.cons):
            for c in list(lst):
                lst.remove(c)
        self.root = Diagram(self.bd.find("root"))
        for lst in (self.root.z, self.root.srn_terms, self.root.signals):
            for c in list(lst):
                lst.remove(c)
        self.diagrams = {"root": self.root}     # AIXML uid of a structure -> its Diagram
        self.used_uids = set(lvheap.all_uids(self.fp)) | set(lvheap.all_uids(self.bd))
        self.ends = {}               # (aixml uid, terminal) -> (heap term uid, Diagram)
        self.net_type = {}           # net -> inlined type tree (unlabelled)
        # net -> the TypeDef a Control or Constant with ctl= is composed BOUND to: its wire carries
        # that typedef, which only the coercion dot of a Call input reads (call_input_dot) - the
        # net's own type stays as it was for every other consumer (issues #230, #231)
        self.net_bound = {}
        # (what, net, wanted type tree) for a sink whose type is FIXED - judged after wiring,
        # when every net's type is known (check_wiring); and faults found while composing
        self.sink_checks = []
        self.wiring_faults = []
        self.loops = []              # (loop heap element, its inner Diagram, parent Diagram)
        self.report = []
        self.validating = False     # --validate: wiring faults refuse instead of being reported
        self.search_dirs = []        # where a <Call> target is looked for; the output dir first
        self.resolver = None         # built on the first <Call> that needs the installation
        self.links = {}              # callee path -> {"name", "flat", "cons", "offsets": [uid]}
        self.dyn_links = {}          # dynamic-dispatch callee path -> resolver result + dynLink uids
        self.class_consts = {}       # .lvclass path -> {"qual", "lib_ref", "uids": [ddo uid]}
        self.tidy_consts = []        # (diagram constant ddo, 1D array element count or None, label shown)
        self.tidy_codes = 0          # white-space string constants switched to '\' codes
        self.tidy_icons = 0          # cluster constants viewed as an icon
        self.tcpi = {}             # .lvclass path -> {"qual", "lib_ref", "uids": [adapted input term uid]}
        self.class_props = {}        # .lvclass path -> {"qual", "lib_ref", "items": [(VI name, propItem uid, accessor key)]}
        self.prop_accessors = {}     # accessor VI path -> resolver result + "pane" (its VIVI in LIvi)
        self.target_major = None     # --lv-version: the LabVIEW major to write for (25 for 2025)
        self.bound_type_ids = set()  # flat ids of typedefs bound in the file (retarget_version)

    # ---- uids and types ------------------------------------------------------------------
    def alloc(self):
        while self.next_uid in self.used_uids:
            self.next_uid += 1
        self.used_uids.add(self.next_uid)
        return self.next_uid

    def claim(self, uid):
        try:
            uid = int(uid)
        except (TypeError, ValueError):
            # a uid may be a NAME - `wb`, `lbl` in aixml-skeletons/web-browser-read-page-title.xml,
            # which NI's converter builds executable - and the heap then gets a number of its own
            return self.alloc()
        if uid in self.used_uids:
            return self.alloc()
        self.used_uids.add(uid)
        return uid

    def heap_tid(self, tree):
        fid = self.types.register(tree)
        cons = self.types.use(fid)
        return cons - INDEX_SHIFT + 1

    def instantiate(self, key, own_uid=None, own_path=None):
        got = self.parts.get(key)
        if got is None:
            return None
        heap, types, source = got
        lvheap.renumber(heap, self.alloc)
        for label in heap.iter():
            # A LABEL's objFlags bit 29 is the donor's, never ours: Launcher.vi's class constant
            # carries it (538378570) - 1 of the 192 class constants in NI's examples, and 1 of the
            # 17 797 objects in every part - and the 191 others read 1507658 / 1507650 with the
            # bit clear, so the majority value is written. It was suspected of LabVIEW 2025's
            # render abort ("bad image in ValidateImage") and the user's retest REFUTED that: a
            # VI with the bit clear aborted the same way (bug report 2, 2026-10-12). The class
            # link LAYOUT is the remaining suspect - Composer.write_class_links.
            if label.get("class") == "label" and label.findtext("objFlags"):
                flags = int(label.findtext("objFlags"))
                if flags & LABEL_FLAG_DONOR_ONLY:
                    label.find("objFlags").text = str(flags & ~LABEL_FLAG_DONOR_ONLY)
        if key.startswith("prim/"):
            # a primitive shows no label, as LabVIEW places one: 12 of the harvested prims carry
            # their donor's VISIBLE label (objFlags 1507650, 0x8 clear) - Find Account's
            # "Fract/Exp String To Number" stood over its icon, 150 px wide, and held the
            # indicators 118 px right of it (ATM_DQMH_Cold, 2026-10-18). 0x8 hides it
            own = heap.find("label")
            if own is not None and own.findtext("objFlags"):
                own.find("objFlags").text = str(int(own.findtext("objFlags")) | 0x8)
        if heap.get("_images"):
            # Images EMBEDDED in the donor (DSIM sections, positive ImageResIDs) come along under
            # numbers free in this VI: a waveform control without them was "Could not load the
            # image" and a broken VI. Identical images share one section.
            mapping = {}
            for old, hx in json.loads(heap.get("_images")).items():
                self.images = getattr(self, "images", {})
                same = next((i for i, h in self.images.items() if h == hx), None)
                if same is None:
                    same = max([1] + list(self.images)) + 1
                    self.images[same] = hx
                mapping[int(old)] = same
            for e in heap.iter("ImageResID"):
                try:
                    v = int(e.text)
                except (TypeError, ValueError):
                    continue
                if v in mapping:
                    e.text = str(mapping[v])
            del heap.attrib["_images"]
        if heap.get("_piccs"):
            # a graph's plot pictures (PICC sections, named by ImageInternalsResID) come along
            # under numbers free in this VI, identical pictures sharing one section
            mapping = {}
            self.piccs = getattr(self, "piccs", {})
            for old, hx in json.loads(heap.get("_piccs")).items():
                same = next((i for i, h in self.piccs.items() if h == hx), None)
                if same is None:
                    same = max([1] + list(self.piccs)) + 1
                    self.piccs[same] = hx
                mapping[int(old)] = same
            for e in heap.iter("ImageInternalsResID"):
                try:
                    v = int(e.text)
                except (TypeError, ValueError):
                    continue
                if v in mapping:
                    e.text = str(mapping[v])
            del heap.attrib["_piccs"]
        if heap.get("_strs") or any(True for _ in heap.iter("variantIndex")):
            # a tag control or refnum names its STR section (displayFilter, typeClass): each
            # object gets a section of its own under a number free in this VI, as LabVIEW's
            # own files do. A part harvested before the STR sections were kept has none - it
            # then gets an empty attribute list rather than an index into nothing.
            strs = json.loads(heap.get("_strs") or "{}")
            self.strs = getattr(self, "strs", {})
            for e in heap.iter("variantIndex"):
                old = (e.text or "").strip()
                if not old.isdigit():
                    continue
                new = max([1] + list(self.strs)) + 1
                sec = ET.fromstring(strs[old]) if old in strs else None
                if sec is None:
                    sec = ET.fromstring(EMPTY_STR_SECTION)
                sec.set("Index", str(new))
                self.strs[new] = sec
                e.text = str(new)
            heap.attrib.pop("_strs", None)
        # An array's nRC/oRC is an anchor tied to where the DONOR sat: the same array constant was
        # clean at the donor's (417, 231) and "Insane Array Constant {graphics} (0x80)" at
        # (102, 40) (2026-10-09). Stripped, it loaded clean and LabVIEW drew it as a grid of
        # greyed elements (2026-10-12) - so an indArr keeps the donor's anchor OFFSET and gets
        # its pair back once its place is final (set_array_anchors, ANCHOR_K). Any other owner's
        # negative pair (a waveform's insides) is still stripped, as measured clean.
        up = {c: q for q in heap.iter() for c in q}
        for p in heap.iter():
            pair = _position_pair(p)
            if not pair:
                continue
            if p.get("class") == "indArr" and p.find("bounds") is not None:
                p.set(ANCHOR_K, "%d,%d" % _anchor_k(p, _cluster_frame_of(p, up)))
            for c in pair:
                p.remove(c)
        if own_uid is not None:
            target = heap if own_path is None else heap.find(own_path)
            old = target.get("uid")
            new = self.claim(own_uid)
            target.set("uid", str(new))
            self.used_uids.discard(int(old))
        return heap, types, source

    def diag_of(self, el):
        d = self.diagrams.get(el.get("uid_parent") or "root")
        if d is None:
            raise Unsupported("%s %s sits in %s, which is not a composable diagram"
                              % (el.tag, el.get("uid"), el.get("uid_parent")))
        return d

    # ---- data objects: scalars, enums, clusters, arrays -------------------------------------
    DDO_CLASS = {"Cluster": "stdClust", "Array": "indArr"}

    @staticmethod
    def _direction(e, is_ind):
        f = e.find("objFlags")
        v = int(f.text) if f is not None else 0
        v = v | 1 if is_ind else v & ~1
        if f is None:
            if not v:
                return      # no field means 0; an added <objFlags>0</objFlags> differs from LabVIEW's form
            f = ET.Element("objFlags")
            e.insert(0, f)
        f.text = str(v)

    def _typed_donor(self, holder, donor_types, keep):
        """Type every TypeID in `holder` that is NOT under one of the `keep` subtrees with the
        donor's own type, in order - the index display of an array, say."""
        skip = set()
        for k in keep:
            skip.update(id(x) for x in k.iter("typeDesc"))
        for i, e in enumerate(lvheap.typeid_elements(holder)):
            if id(e) not in skip and e.get("_t") is not None:
                tree = plain(lvheap.strip_label(donor_types[int(e.get("_t"))]))
                e.text = "TypeID(%d)" % self.heap_tid(tree)
        for e in holder.iter("typeDesc"):
            e.attrib.pop("_t", None)

    # A refnum CONSTANT of a VI Server class is a CLASS SPECIFIER CONSTANT (control resource 2094,
    # showing its class) in NI's converter's builds - 18 of 18 classes in probes/prefcls.xml, and
    # Cluster, Array and ClassSpecifierConstant in the helpers - except VI and Application, which
    # are plain refnum constants (3412, probes/pref). Composed from the generic part, lvai_class_
    # names.xml could not find its own `csc` through Open VI Object Reference: Error 1054,
    # measured 2026-10-10; LabVIEW loaded it executable all the same.
    CSC_KEY = "const/stdRefNum/Refnum.LVObjCtl.ClassSpecifier"

    @staticmethod
    def _is_class_specifier(tree, prefix):
        if prefix != "const" or tree.get("Type") != "Refnum" or tree.get("RefType") != "LVObjCtl" or fields(tree):
            return False
        try:
            return int(tree.get("CtlFlags") or "0", 16) not in (0x0001, 0x0002)
        except ValueError:
            return False

    @staticmethod
    def _class_of_refnum(tree):
        refnum_type("LV.VI", plain_class=True)          # loads _REF_CLASSES
        flags = (tree.get("CtlFlags") or "").upper()
        return next((c for c, (f, _) in _REF_CLASSES.items() if f.upper() == flags), "LV.Generic")

    @staticmethod
    def _ddo_of(holder):
        """The data object inside a part: an fPDCO's <ddo>, a constant term's dco/ddo, or - for
        an array-element part - the part itself."""
        if holder.find("ddo") is not None:
            return holder.find("ddo")
        if holder.find("dco/ddo") is not None:
            return holder.find("dco/ddo")
        return holder

    # the harvested map parts (NI's Map Collection - Comparing Test Results.vi): an indicator and a
    # diagram constant. pylabview kept their own map type as `ByteStream`, so every type in them is
    # set here from the tree asked for, never from the donor's list (issue #140)
    MAP_PARTS = {"fpdco": "fpdco/Class0186/ind/116", "const": "const/Class0186/116"}
    # a SET is the same construction with one field, the element (NI's Set Collection - Word
    # Counting.vi): Class0185 around an indArr of cluster{T} (issue #140's sibling, 2026-11-19)
    SET_PARTS = {"fpdco": "fpdco/Class0185/ind/115", "const": "const/Class0185/115"}

    def _build_map_ddo(self, tree, is_ind, prefix, tag, in_array):
        """A MAP control, indicator or constant: LabVIEW's map object (Class0186) holds an indArr
        of the key/value CLUSTER, whose two objects - key, then value, with the arrow decorations
        between them - display one entry. The donor's key and value objects are replaced by ones
        built for the requested types, at the donor's places (the value moved right when the key
        is wider), and every typeDesc of the four containers is set from `tree`: the fPDCO/
        constant and the map object to the map, the indArr to array{cluster{K,V}}, the cluster to
        cluster{K,V}. The array's index display keeps the donor's own uint32."""
        kind = "set" if tree.get("Type") == "Set" else "map"
        parts = self.SET_PARTS if kind == "set" else self.MAP_PARTS
        if in_array or prefix not in parts or self.parts.get(parts[prefix]) is None:
            raise Unsupported("no %s part for a %s%s" % (prefix, kind, " inside an array" if in_array else ""))
        kv = [c for c in tree if c.tag == "TypeDesc"]
        holder, donor_types, src = self.instantiate(parts[prefix])
        for i, e in enumerate(lvheap.typeid_elements(holder)):
            e.set("_t", str(i))
        ddo = self._ddo_of(holder)
        arr = next((p for p in ddo.find("partsList") if p.get("class") == "indArr"), None)
        clust = arr.find("ddo") if arr is not None else None
        if clust is None or clust.get("class") != "stdClust":
            raise Unsupported("the %s part has no element cluster - re-harvest it" % kind)
        # where the DONOR's key/value array sat: its cluster's document coordinates are tied to
        # it, and are moved with the map once its place is final (_place_map_documents)
        dt, dl = lvheap.parse_bounds(ddo.findtext("bounds"))[:2]
        at, al = lvheap.parse_bounds(arr.findtext("bounds"))[:2]
        clust.set(MAP_DOC_K, "%d,%d,%d" % (dt + at, dl + al, 1 if prefix == "const" else 0))
        z = clust.find("paneHierarchy/zPlaneList")
        dl = clust.find("ddoList")
        by_uid = {c.get("uid"): c for c in z}
        olds = [by_uid.get(e.get("uid")) for e in dl]
        if len(olds) != len(kv) or None in olds:
            raise Unsupported("the %s part's cluster does not hold %d field(s) - re-harvest it" % (kind, len(kv)))
        kids = []
        right = None
        for old, f in zip(olds, kv):
            child, _, h, w = self.build_ddo(f, is_ind, prefix, "SL__arrayElement", True)
            ot, ol = lvheap.parse_bounds(old.find("bounds").text)[:2]
            if right is not None:
                ol = max(ol, right + 12)
            place_obj(child, ot, ol)
            right = lvheap.parse_bounds(child.find("bounds").text)[3]
            z.insert(list(z).index(old), child)
            z.remove(old)
            for e in dl:
                if e.get("uid") == old.get("uid"):
                    e.set("uid", child.get("uid"))
            kids.append(child)
        # the cluster, its pane, the array and the map object grow by what the pair outgrew
        tops = [lvheap.parse_bounds(c.find("bounds").text) for c in kids]
        need_h = max(b[2] for b in tops) - min(b[0] for b in tops)
        need_w = max(b[3] for b in tops) - min(b[1] for b in tops)
        pane = clust.find("paneHierarchy")
        pb = lvheap.parse_bounds(pane.find("bounds").text)
        dh, dw = max(0, need_h - (pb[2] - pb[0])), max(0, need_w - (pb[3] - pb[1]))
        if dh or dw:
            # the decorations INSIDE the array, the cluster and the pane follow: one that spans
            # its owner (the frame, a cell) widens, one at its far edge (a second column's or
            # row's cell) moves along - otherwise a set{int32}'s numeric, wider than NI's string
            # donor, was drawn clipped to the donor's 21 px frame (set demo, 2026-11-19). The
            # pane's document widens with it
            for o in (arr, clust, pane):
                ot, ol, ob, orr = lvheap.parse_bounds(o.find("bounds").text)
                w0, h0 = orr - ol, ob - ot
                for part in (o.find("partsList") if o.find("partsList") is not None else []):
                    if part.get("class") != "cosm" or part.find("bounds") is None:
                        continue
                    t, l, b, r = lvheap.parse_bounds(part.find("bounds").text)
                    if r <= 0 or b <= 0:
                        continue        # outside to the left or above: the index display's frame
                    l2, r2 = (l + dw, r + dw) if l >= w0 // 2 else (l, r + dw)
                    t2, b2 = (t + dh, b + dh) if t >= h0 // 2 else (t, b + dh)
                    part.find("bounds").text = lvheap.fmt_bounds((t2, l2, b2, r2))
            doc = pane.find("docBounds")
            if doc is not None and doc.text:
                t, l, b, r = lvheap.parse_bounds(doc.text)
                doc.text = lvheap.fmt_bounds((t, l, b + dh, r + dw))
            for o in (pane, clust, arr, ddo):
                b = lvheap.parse_bounds(o.find("bounds").text)
                o.find("bounds").text = lvheap.fmt_bounds((b[0], b[1], b[2] + dh, b[3] + dw))
            for part in ddo.find("partsList"):
                # the frame around the array and the header label span the array's width
                if (part.get("class") in ("cosm", "label") and part.findtext("masterPart") in ("8025", "9")
                        and part.findtext("partID") != "16" and part.find("bounds") is not None):
                    b = lvheap.parse_bounds(part.find("bounds").text)
                    part.find("bounds").text = lvheap.fmt_bounds(
                        (b[0], b[1], b[2] + (dh if part.get("class") == "cosm" else 0), b[3] + dw))
        pair = ET.Element("TypeDesc", {"Type": "Cluster", "Format": "inline"})
        for f in kv:
            pair.append(copy.deepcopy(f))
        array = ET.Element("TypeDesc", {"Type": "Array", "Format": "inline"})
        ET.SubElement(array, "Dimension", {"Flags": "0x00FF", "FixedSize": "0xFFFFFF"})
        array.append(copy.deepcopy(pair))
        own = [(e, tree) for e in (holder.find("typeDesc"), holder.find("dco/typeDesc"), ddo.find("typeDesc"))
               if e is not None]
        own += [(arr.find("typeDesc"), array), (clust.find("typeDesc"), pair)]
        for e, t in own:
            e.text = "TypeID(%d)" % self.heap_tid(t)
            e.attrib.pop("_t", None)
        if prefix == "fpdco" and is_ind is not None:
            for o in (ddo, arr, clust):
                self._direction(o, is_ind)
        self._typed_donor(holder, donor_types, kids)
        self._set_label(ddo, tree.get("Label") or "")
        ddo = self._retag(ddo, tag)
        h, w = lvheap.size_of(ddo)
        return (holder if tag is None else ddo), src, h, w

    def build_ddo(self, tree, is_ind, prefix="fpdco", tag="ddo", in_array=False, force_class=None):
        """One data object for `tree` (labelled: the label is the object's name), composed from
        parts. A cluster is a stdClust whose paneHierarchy holds one object per field (ddoList
        oldest first, zPlaneList newest first); an array is an indArr whose inner <ddo> is the
        element - measured on AIXML-generated VIs. Inside an array (in_array) objects come from
        arrelem/ parts: an array constant's element and its fields are frameless objects of
        their own kind. Returns (ddo, source, height, width)."""
        t = tree.get("Type")
        name = tree.get("Label") or ""
        if t in ("Map", "Set") and not force_class:
            return self._build_map_ddo(tree, is_ind, prefix, tag, in_array)
        want, other = ("ind", "ctl") if is_ind else ("ctl", "ind")
        if prefix == "const":
            want = other = None
        # A QUEUE refnum control is a CONTAINER like an array: the refnum object holds a data
        # object of the element's type (the donor's: a typedef'd cluster of two int32), and
        # re-typing the refnum alone left the two disagreeing - "Going from good to bad after
        # compiling" (2026-10-12). So it takes the array's route, its element rebuilt from parts.
        # A USER-EVENT and a NOTIFIER refnum control hold their data type's object the same way
        # (the parts cut off mxLvBuildNewItem.ctl and Acquire.vi, a cluster and an array inside)
        queue = t == "Refnum" and tree.get("RefType") in REFNUM_CONTAINERS.values() and not force_class
        if (t in self.DDO_CLASS and not force_class) or queue:
            cls = "stdRefNum" if queue else self.DDO_CLASS[t]
            key = None
            if queue:
                for d in (want, other):
                    k = "%s/stdRefNum/%s/Refnum.%s" % (prefix, d, tree.get("RefType"))
                    if d and self.parts.get(k) is not None:
                        key = k
                        break
                if key is None and prefix == "const" and self.parts.get("const/stdRefNum/Refnum.%s" % tree.get("RefType")):
                    # a CONSTANT has no ctl/ind half in its key - a Queue constant in a cluster
                    # constant of the 3D Graph's Init.vi was refused for it
                    key = "const/stdRefNum/Refnum.%s" % tree.get("RefType")
                if key is None:
                    raise Unsupported("no %s part for a %s refnum" % (prefix, tree.get("RefType")))
            # the frameless element part is a ONE-dimensional array: a 2D array inside a container
            # (a user event carrying a block of samples) takes a part of its own rank
            if key is None and in_array and self.parts.get("arrelem/%s/%s" % (prefix, cls)) is not None                     and not (t == "Array" and len(tree.findall("Dimension")) > 1):
                key = "arrelem/%s/%s" % (prefix, cls)
            if key is None:
                # best part: same element kind and direction, then same element kind, then any
                # array/cluster part of the direction (its element is then built from parts)
                exact = lvheap.type_key(unlabel(tree)).replace(".", "_")
                dims_key = exact.split("_")[0]          # Array, Array2, Cluster
                best = None
                for k in self._keys("%s/%s/" % (prefix, cls)):
                    last = k.split("/")[-1]
                    d = k.split("/")[2] if prefix == "fpdco" else None
                    if not (last == exact or last == t or last.startswith(t)):
                        continue
                    if t == "Array" and last.split("_")[0] != dims_key:
                        continue    # the number of dimensions is the container's own shape
                    rank = (0 if last == exact else 2) + (0 if want is None or d == want else 1)
                    if best is None or rank < best[0]:
                        best = (rank, k)
                key = best[1] if best else None
            if key is None:
                raise Unsupported("no %s part for a %s" % (prefix, t))
            holder, donor_types, src = self.instantiate(key)
            for i, e in enumerate(lvheap.typeid_elements(holder)):
                e.set("_t", str(i))
            ddo = self._ddo_of(holder)
            if t == "Cluster":
                dl = ddo.find("ddoList")
                z = ddo.find("paneHierarchy/zPlaneList")
                # fields are stacked from where the donor's first field sat: a front-panel
                # cluster's pane and a diagram constant's use different origins (measured
                # (-31,-16) under origin (-4,-4) against (-222,-227) under (-241,-243))
                tops = [lvheap.parse_bounds(c.find("bounds").text) for c in z if c.find("bounds") is not None]
                y0 = min(b[0] for b in tops) if tops else -31
                x0 = min(b[1] for b in tops) if tops else -16
                for lst in (dl, z):
                    for c in list(lst):
                        lst.remove(c)
                y, w = y0, 0
                kids = []
                for f in fields(tree):
                    child, _, h, cw = self.build_ddo(f, is_ind, prefix, "SL__arrayElement", in_array)
                    if prefix == "const" and in_array and child.get("class") == "stdNum":
                        cw = self._narrow_array_field(child)
                    place_obj(child, y, x0)
                    y += max(h, 14) + (0 if in_array else 4)
                    w = max(w, cw)
                    z.insert(0, child)
                    ET.SubElement(dl, "SL__arrayElement", {"uid": child.get("uid")})
                    kids.append(child)
                dl.set("elements", str(len(dl)))
                z.set("elements", str(len(z)))
                pane = ddo.find("paneHierarchy")
                # the pane shows the fields from its ORIGIN on: a diagram constant's origin sits
                # 19 px above its first field, so sizing the pane to the fields alone cut the
                # last one off - "Insane Array Constant {graphics}" for an array field
                oy, ox = (lvheap.parse_bounds("(%s, 0, 0)" % pane.findtext("origin").strip("() "))[:2]
                          if pane.find("origin") is not None else (y0, x0))
                ph = max(y - y0, y - oy + 3)
                pw = max(w, x0 + w - ox + 3)
                if prefix == "fpdco" and not in_array and kids:
                    # A FRONT-PANEL cluster's pane is EXACTLY around its fields, as LabVIEW sizes
                    # it when it loads the VI (measured 2026-12-06, docs/panel-layout.md): the rule
                    # above left 4 px under the last field and, read through the donor's origin,
                    # made an error-in pane 186 px wide for 100 px of fields - LabVIEW drew 100, and
                    # a panel arranged from the file's 186 put the next column 96 px too far right
                    fb = [lvheap.parse_bounds(k.find("bounds").text) for k in kids if k.find("bounds") is not None]
                    ph = max(f[2] for f in fb) - min(f[0] for f in fb)
                    pw = max(f[3] for f in fb) - min(f[1] for f in fb)
                if prefix == "const" and in_array:
                    # THE ELEMENT OF A CLUSTER-ARRAY CONSTANT gets NI's shape, the pane exactly
                    # around its fields and the frame 3 px outside (NI's t74: pane (3, 3, 37, 16),
                    # cluster (3, 54, 43, 73)) - its origin is set from that later
                    # (_set_cluster_frames). The rule above reads `origin` as (v, h) where it is
                    # (h, v); the cluster-array donor's (-262, -512) then made the pane 301 px
                    # wide and the element 308, and Print.VI To HTML of the constant KILLED
                    # LabVIEW 2026 - `Unable to create DIB Section`, every time, t74 (2026-10-12).
                    # NI's 19 px element alone in the same file, nothing else changed, drew.
                    ph, pw = y - y0, w
                    ddo.set(self.CLUSTER_ORIGIN, "1")
                    self._size_cluster_parts(ddo, pane, ph, pw)
                pb = lvheap.parse_bounds(pane.find("bounds").text)
                pane.find("bounds").text = lvheap.fmt_bounds((pb[0], pb[1], pb[0] + ph, pb[1] + pw))
                b = lvheap.parse_bounds(ddo.find("bounds").text)
                pad = 3 if prefix == "const" and in_array else 4
                ddo.find("bounds").text = lvheap.fmt_bounds((b[0], b[1], b[0] + pb[0] + ph + pad, b[1] + pb[1] + pw + pad))
                if prefix == "fpdco":
                    self._fit_fp_cluster_frame(ddo, pane, kids)
            else:
                old = ddo.find("ddo")
                kids = []
                elem = elem_of(tree)
                dims = len(tree.findall("Dimension"))
                ai = ddo.find("arrayIndices")
                donor_dims = len(ai) if ai is not None else 1
                if not queue and dims != donor_dims:
                    raise Unsupported("no %d-dimensional array part (the donor has %d)" % (dims, donor_dims))
                if not queue and elem.get("Type") == "Refnum" and elem.get("RefType") == "VisaRef":
                    # An ARRAY OF VISA SESSIONS killed LabVIEW on load - control or indicator, wired
                    # or not, on every pane pattern (4802, 4815, 4833, 4835), with the generic
                    # refnum element and with the donor's own stdRefNum+stdTag element alike; no
                    # insanity logged. A scalar ref{Visa.Instr} beside an array{double} loads.
                    # Refused until the difference to LabVIEW's own Open Sessions.vi is found
                    # (the CLFN sweep, 2026-11-08; docs/aixml-backends.md)
                    raise Unsupported("an array of VISA sessions is not composable yet - composed, it "
                                      "killed LabVIEW on load")
                want_cls = "stdRing" if is_enum(elem) else self.DDO_CLASS.get(elem.get("Type")) or \
                    SCALARS.get(next((k for k, v in SCALARS.items() if v[0] == elem.get("Type")), ""), (None, None))[1]
                if old is not None and old.get("class") == want_cls and want_cls in ("stdNum", "stdBool", "stdString", "stdPath"):
                    # An element OF THE DONOR'S KIND is the donor's own element, re-typed: in an
                    # array CONSTANT it is a frameless object with no label (objFlags 0x20000,
                    # parts placed from x=1), and a standalone constant part in its place was
                    # "Insane Array Constant {graphics} (0x80)" whatever its box.
                    adapt_numeric(old, elem.get("Type"))
                    if prefix == "fpdco":
                        self._direction(old, is_ind)
                    for e in old.iter("typeDesc"):
                        if lvheap.TYPEID_RE.fullmatch((e.text or "").strip()):
                            e.text = "TypeID(%d)" % self.heap_tid(elem)
                            e.attrib.pop("_t", None)
                    kids.append(old)
                elif old is not None:
                    child, _, h, cw = self.build_ddo(elem, is_ind, prefix, "ddo", True)
                    place_obj(child, *lvheap.parse_bounds(old.find("bounds").text)[:2])
                    if child.get("class") == old.get("class") and child.get("class") != "stdClust":
                        # an element of the same kind takes the donor element's exact box: a
                        # numeric part's own 50 px in an array constant whose cell is 13 px was
                        # "Insane Array Constant {graphics} (0x80)" even inside a wider array
                        child.find("bounds").text = old.find("bounds").text
                    if queue:
                        # THE OBJECT INSIDE A REFNUM CONTAINER is an element, as NI's converter
                        # writes the 2D array inside a user-event refnum control: objFlags 0x3C
                        # where a front-panel part has 0x4, howGrow 240, no description, its label
                        # hidden (0x8) - built from a front-panel part it carried the part's own
                        # (LayoutCheck's Send Block and Wait, 2026-10-16)
                        f = child.find("objFlags")
                        if f is None:
                            f = ET.Element("objFlags")
                            child.insert(0, f)
                        f.text = str(int(f.text or 0) | 0x38)
                        if child.find("howGrow") is None:
                            hg = ET.Element("howGrow")
                            hg.text = "240"
                            child.insert(list(child).index(f) + 1, hg)
                        for dsc in child.findall("description"):
                            child.remove(dsc)
                        pl = child.find("partsList")
                        for part in (pl if pl is not None else []):
                            if part.get("class") == "label" and part.findtext("partID") == "16":
                                pf = part.find("objFlags")
                                if pf is not None:
                                    pf.text = str(int(pf.text or 0) | 0x8)
                    pos = list(ddo).index(old)
                    ddo.remove(old)
                    ddo.insert(pos, child)
                    kids.append(child)
                    # the element is placed in the array's own coordinates and must lie inside
                    # it: an int32 element 50 px wide in a 73 px array constant was measured
                    # "Insane Array Constant {graphics} (0x80)"
                    ct, cl, cb, cr = lvheap.parse_bounds(child.find("bounds").text)
                    b = lvheap.parse_bounds(ddo.find("bounds").text)
                    ddo.find("bounds").text = lvheap.fmt_bounds(
                        (b[0], b[1], max(b[2], b[0] + cb + 3), max(b[3], b[1] + cr + 3)))
                    if prefix == "const" and child.get("class") == "stdClust":
                        self._fit_array_cell(ddo, child)
                        if ddo.get(ANCHOR_K) is not None:
                            # THE ANCHOR IS THE CENTRE OF THE ARRAY'S BOX, k = (w div 2, h div 2):
                            # exact on all ten arrays NI's converter built on 2026-10-12 - six
                            # cluster arrays of different fields, a numeric, string and boolean
                            # array. The donor's (38, 23) fits only a 76 x 46 box: under a wider
                            # element LabVIEW drew the grid a cell to the left (element 1 over the
                            # index display, the cell greyed), and one pixel right of or below
                            # the centre is `Insane Array Constant {graphics} (0x80)` - measured
                            # as a scan, k_h 33..38 clean and 39..41 insane on a 77 px box, k_v
                            # 22..23 clean and 24 insane on a 46 px one.
                            at_, al_, ab_, ar_ = lvheap.parse_bounds(ddo.findtext("bounds"))
                            ddo.set(ANCHOR_K, "%d,%d" % ((ar_ - al_) // 2, (ab_ - at_) // 2))
            if is_ind is not None and prefix == "fpdco":
                self._direction(ddo, is_ind)
            self._typed_donor(holder, donor_types, kids)
            own = [e for e in (holder.find("typeDesc"), ddo.find("typeDesc"),
                               holder.find("dco/typeDesc")) if e is not None]
            for e in own:
                e.text = "TypeID(%d)" % self.heap_tid(tree)
            self._set_label(ddo, name)
            ddo = self._retag(ddo, tag)
            h, w = lvheap.size_of(ddo)
            return (holder if tag is None else ddo), src, h, w
        # scalars and enums: a front-panel or constant part's ddo, or an array element's
        tkey = lvheap.type_key(tree)
        ddo_class = DDO_OF_KEY.get(tkey) or ("stdTag" if tkey.startswith("Tag.") else None)
        if is_enum(tree):
            ddo_class = "stdRing"
        if force_class:
            ddo_class = force_class     # a text ring, a table: the style picks the object
        if ddo_class is None:
            raise Unsupported("no data object for type %s" % t)
        key = None
        if in_array and tkey == "Refnum.UsrDefndTag" and lvheap.tag_refnum_class(tree) and \
                self.parts.get("arrelem/%s/%s/%s" % (prefix, ddo_class, lvheap.tag_refnum_class(tree))) is not None:
            # a tag refnum ELEMENT is class-specific like the scalar (the guard below): the generic
            # arrelem part is a VI Server refnum - Search Variable Container's refnum array out,
            # cut from LabVIEW's own Create Indicator (2026-12-10)
            key = "arrelem/%s/%s/%s" % (prefix, ddo_class, lvheap.tag_refnum_class(tree))
        if key is None and in_array and self.parts.get("arrelem/%s/%s" % (prefix, ddo_class)) is not None:
            key = "arrelem/%s/%s" % (prefix, ddo_class)
        if key is None and self._is_class_specifier(tree, prefix) and self.parts.get(self.CSC_KEY) is not None:
            key = self.CSC_KEY
        if key is None and prefix == "fpdco" and tkey == "Refnum.LVObjCtl":
            # a CONTROL refnum control holds an object of the control's own class (a stdString in
            # a ref{LV.String}) - the part cut for exactly that class (harvest_parts.py, off NI's
            # build of probes/pref2.xml); a plain class (LV.VI) keeps the generic part
            cls = self._class_of_refnum(tree)
            nested = _REF_CLASSES.get(cls, ("", ""))[1]
            if nested:
                key, _ = self.pick("fpdco/stdRefNum/", want, other, "%s.%s" % (tkey, tree.get("CtlFlags")))
                if key is None:
                    raise Unsupported("no front-panel part for a ref{%s} control (it holds a %s)" % (cls, nested))
        if key is None and ddo_class == "xControl":
            # an XControl instance holds no data object of its own (its facade draws it), so a
            # part of ANY data type serves, retyped - the exact type first, then the direction
            cands = sorted(k for k in self._keys("fpdco/xControl/"))
            key = next((k for k in cands if k == "fpdco/xControl/%s/%s" % (want, tkey)), None) or \
                next((k for k in cands if k.startswith("fpdco/xControl/%s/" % want)), None) or \
                next(iter(cands), None)
        if key is None and ddo_class == "listbox":
            key = self._listbox_part(want, tkey)
        if key is None and tkey in ("Refnum.UsrDefndTag", "Refnum.UsrDefTagFlt") and lvheap.tag_refnum_class(tree):
            # a user-defined tag refnum is class-specific inside (the guard below says why), so a
            # part harvested for THIS class is preferred; the generic key stays the fallback, and
            # a class with no part of its own still reaches that guard's named refusal
            key, _ = self.pick("%s/%s/" % (prefix, ddo_class), want, other,
                               "%s.%s" % (tkey, lvheap.tag_refnum_class(tree)))
        if key is None:
            key, _ = self.pick("%s/%s/" % (prefix, ddo_class), want, other, tkey)
        if key is None and is_enum(tree):
            key, _ = self.pick("%s/%s/" % (prefix, ddo_class), want, other, "UnitUInt16")
        if key is None and tkey == "FixedPoint.ov" and prefix == "const":
            # a CONSTANT with the overflow status takes the plain fixed-point part retyped: it
            # loaded executable and To Double Precision Float read 1.5 (2026-12-10); controls and
            # indicators have parts of their own - see lvheap.type_key
            key, _ = self.pick("%s/%s/" % (prefix, ddo_class), want, other, "FixedPoint")
        if key is None:
            raise Unsupported("no %s part for %s (%s)" % (prefix, ddo_class, t))
        holder, donor_types, src = self.instantiate(key)
        if key == self.CSC_KEY:
            # the constant SHOWS its class - the label part 84 reads `Cluster`, `Generic`...
            for part in self._ddo_of(holder).iter("SL__arrayElement"):
                if part.get("class") == "label" and part.findtext("partID") == "84" \
                        and part.find("textRec/text") is not None:
                    part.find("textRec/text").text = '"%s"' % self._class_of_refnum(tree)[3:]
        if tkey in ("Refnum.UsrDefndTag", "Refnum.IVIRef"):
            # a user-defined tag refnum is CLASS-specific inside: its tag ddo names the class's
            # DLL (tagDLLName "nisyscfg.*") and its STR section the class (typeClass) - a part
            # of another class would be a refnum to the wrong library. An IVI session's part
            # names its driver ONLY in typeClass (NI's build of probes/ptypes-ivi.xml: no DLL
            # name anywhere in the ddo), so the one part is retyped for every driver; only
            # niRFSA has been measured (2026-10-30)
            have = next((x.get("TypeName") for d in donor_types for x in d.iter("TypeDesc")
                         if x.get("RefType") == "UsrDefndTag"), None)
            if tkey == "Refnum.UsrDefndTag" and have != tree.get("TypeName"):
                raise Unsupported("no part for a %s refnum (the harvested one is %s)" % (tree.get("TypeName"), have))
            for vi_ in holder.iter("variantIndex"):
                sec = getattr(self, "strs", {}).get(int(vi_.text))
                tc = sec.find(".//LVVariant[@Name='typeClass']/DataFill/String") if sec is not None else None
                if tc is not None:
                    tc.text = tree.get("Ident")
        ddo = self._ddo_of(holder)
        adapt_numeric(ddo, t)
        if is_enum(tree):
            self._set_enum(ddo, tree)
        if prefix == "const" and in_array and ddo.get("class") == "stdMeasureData":
            # a WAVEFORM as an array constant's element draws its t0, dt and Y through a cluster
            # with a pane of its own, placed like a cluster element's: the donor's coordinates
            # came along (-4525, where pclean.vi holds it) - "Insane Array Constant {graphics}"
            # on load of NI's niRFSA Multi Record IQ example and of a one-constant probe, where
            # NI's own build of the probe carries -(the constant's place + the element's)
            # (2026-10-30)
            for c in ddo.iter("SL__arrayElement"):
                if c.get("class") == "stdClust" and c.find("paneHierarchy/origin") is not None:
                    c.set(self.CLUSTER_ORIGIN, "1")
        if prefix == "fpdco":
            # an LED indicator flipped to a control was measured working (a plain boolean control
            # has its own part since 2026-10-13, NI's push button); a field of a cluster follows
            # the cluster's direction
            self._direction(ddo, is_ind)
        self._set_label(ddo, name)
        if tree.find("PhysUnit") is not None:
            self._set_unit_label(ddo, tree)
        # the object's own type is retyped; what it holds inside (a waveform control's t0, dt and
        # Y, a timestamp's boolean part) keeps the donor's - all of them retyped, pylabview
        # could not even parse the waveform's numeric parts
        own = ET.tostring(plain(lvheap.strip_label(donor_types[0]))) if donor_types else None
        tids = []
        for dt in donor_types:
            same = ET.tostring(plain(lvheap.strip_label(dt))) == own
            # an inner part keeps its donor type WITH its label (the waveform's t0, dt, Y)
            tids.append(self.heap_tid(tree) if same else self.heap_tid(plain(dt)))
        lvheap.set_typeids(holder, tids or [self.heap_tid(tree) for _ in lvheap.typeid_elements(holder)])
        if tag is None:
            return holder, src, 0, 0
        h, w = lvheap.size_of(ddo)
        return self._retag(ddo, tag), src, h, w

    def _fit_fp_cluster_frame(self, ddo, pane, kids):
        """A FRONT-PANEL cluster's frame and pane parts at the pane's size, its box around them.
        The parts kept the donor's size while the fields were re-stacked, so an error cluster
        showed 111 px of a 122 px pane - its `source` cut at the bottom - and a 147 px frame in a
        108 px box, cut at the right (t161, 2026-10-12). Read off NI's converter's error cluster,
        whose parts are the same donor's: frame cosm 28 = the pane's bounds, cosm 9 = the pane's
        bounds grown by 4; the pane's own parts 28 (0, 0, H, W), the scroll bars 39 and 38 and
        their corner 44 one px beyond and 17 wide; the box down to cosm 9's corner."""
        pt, pl, pb, pr = lvheap.parse_bounds(pane.find("bounds").text)
        H, W = pb - pt, pr - pl
        right = pr + 4
        for p in ddo.find("partsList"):
            pid, cls = p.findtext("partID"), p.get("class")
            if p.find("bounds") is None:
                continue
            if cls == "cosm" and pid == "28":
                p.find("bounds").text = lvheap.fmt_bounds((pt, pl, pb, pr))
            elif cls == "cosm" and pid == "9":
                p.find("bounds").text = lvheap.fmt_bounds((pt - 4, pl - 4, pb + 4, pr + 4))
            elif cls == "label" and pid == "16" and not int(p.findtext("objFlags") or 0) & 8:
                right = max(right, lvheap.parse_bounds(p.findtext("bounds"))[3])
        own = {"28": (0, 0, H, W), "39": (0, W + 1, H + 1, W + 18),
               "38": (H + 1, 0, H + 18, W + 1), "44": (H + 1, W + 1, H + 18, W + 18)}
        for p in (pane.find("partsList") if pane.find("partsList") is not None else []):
            if p.get("class") == "cosm" and p.findtext("partID") in own and p.find("bounds") is not None:
                p.find("bounds").text = lvheap.fmt_bounds(own[p.findtext("partID")])
        b = lvheap.parse_bounds(ddo.find("bounds").text)
        ddo.find("bounds").text = lvheap.fmt_bounds((b[0], b[1], b[0] + pb + 4, b[1] + right))
        # the pane's document must still hold every field: the donor's docBounds was cut to its
        # own fields, and a cluster of more fields reaches past it
        doc = pane.find("docBounds")
        if doc is not None and kids:
            dt, dl, db, dr = lvheap.parse_bounds(doc.text)
            fb = [lvheap.parse_bounds(k.find("bounds").text) for k in kids if k.find("bounds") is not None]
            doc.text = lvheap.fmt_bounds((dt, dl, max(db, max(f[2] for f in fb) + 4),
                                          max(dr, max(f[3] for f in fb) + 4)))

    @staticmethod
    def _retag(ddo, tag):
        """A field of a cluster is <SL__arrayElement class=...>, a top-level or array element
        <ddo class=...> - same content."""
        if tag is None or ddo.tag == tag:
            return ddo
        new = ET.Element(tag, dict(ddo.attrib))
        new.text, new.tail = ddo.text, ddo.tail
        for c in ddo:
            new.append(c)
        return new

    @staticmethod
    def _set_enum(ddo, tree):
        """An enum control is a stdRing whose multiLabel `buf` lists the items -
        (3)"Off""On""Auto" - with StdNumMax the base type's maximum."""
        labels = [e.text or "" for e in tree.findall("EnumLabel")]
        if any('"' in x for x in labels):
            raise Unsupported("enum item with a quote is not composable yet")
        for part in ddo.iter("SL__arrayElement"):
            if part.get("class") == "multiLabel" and part.find("buf") is not None:
                part.find("buf").text = "(%d)%s" % (len(labels), "".join('"%s"' % lv_text(x) for x in labels))
        mx = {"UnitUInt8": "255", "UnitUInt16": "65535", "UnitUInt32": "4294967295"}.get(tree.get("Type"))
        if mx and ddo.find("StdNumMax") is not None:
            ddo.find("StdNumMax").text = mx
        if ddo.find("StdNumMin") is not None:
            ddo.find("StdNumMin").text = "0"
        if ddo.find("StdNumInc") is not None:
            ddo.find("StdNumInc").text = "0"

    @staticmethod
    def _set_ring(ddo, tree, items, values=None):
        """A TEXT RING (style="Ring", items="a,b,c"): a stdRing like an enum's, its multiLabel
        `buf` listing the items, but the type stays a plain number - the items live in the
        control, not in the type (read off an AIXML-generated probe, probes/pstyle.xml).
        Each item's VALUE (`values="[84082688,84148225]"`, NI's export) is the ddo's
        ringSparseValues, one signed heap integer per item (`FF` is -1, `3C8C` 15500 - the parts);
        without `values` they are 0..n-1. Until 2026-11-19 the attribute was dropped and the
        donor part's own list stayed, so a ring of CANopen abort codes answered 0, 1, 2 (a user's
        report; NI's converter keeps it)."""
        labels = [unescape(x) for x in split_top(items)] if items else []
        if any('"' in x for x in labels):
            raise Unsupported("ring item with a quote is not composable yet")
        for part in ddo.iter("SL__arrayElement"):
            if part.get("class") == "multiLabel" and part.find("buf") is not None:
                part.find("buf").text = "(%d)%s" % (len(labels), "".join('"%s"' % lv_text(x) for x in labels))
        vals = list(range(len(labels)))
        if values not in (None, ""):
            got = parse_literal(values)
            if not isinstance(got, list) or len(got) != len(labels):
                raise Unsupported("ring values %r: %d items need %d values" % (values, len(labels), len(labels)))
            try:
                vals = [int(str(v).strip()) for v in got]
            except ValueError:
                raise Unsupported("ring values %r: only integer values are composable yet" % values)
            # a value is held as a 32-bit heap integer: an unsigned one at 2^31 or more as its
            # two's complement (4294967295 is FF). Written as 8 bytes it left the VI broken,
            # `Unknown heap` in NI's export (2026-11-19)
            vals = [v - (1 << 32) if (1 << 31) <= v < (1 << 32) else v for v in vals]
            if any(not -(1 << 31) <= v < (1 << 31) for v in vals):
                raise Unsupported("ring values %r: a value outside 32 bits is not composable yet" % values)
        sparse = ddo.find("ringSparseValues")
        if sparse is None:
            sparse = ET.Element("ringSparseValues")
            dis = ddo.find("ringDisabledIndicies")
            ddo.insert(list(ddo).index(dis) if dis is not None else len(ddo), sparse)
        for x in list(sparse):
            sparse.remove(x)
        for v in vals:
            ET.SubElement(sparse, "SL__arrayElement").text = heap_int(v)
        sparse.set("elements", str(len(vals)))
        # the limits are data of the RING'S type: an int16 ring kept the int32 part's
        # -2147483648 and pylabview refused the VI (`int too big to convert`,
        # niFpgaCommUtilsConvertDataTypeRingToEnum.vi, vi.lib sweep 2026-11-08) - clamped into
        # the type's range
        t = (tree.get("Type") or "") if tree is not None else ""
        rng = INT_RANGE.get("Num" + t[4:] if t.startswith("Unit") else t)
        if rng:
            for tag, fallback in (("StdNumMin", rng[0]), ("StdNumMax", rng[1]), ("StdNumInc", 1)):
                e = ddo.find(tag)
                if e is None or not e.text:
                    continue
                try:
                    v = int(e.text.split()[0], 0)
                except ValueError:
                    continue
                if not rng[0] <= v <= rng[1]:
                    e.text = str(fallback)

    @staticmethod
    def _set_combo_box(ddo, items):
        """A COMBO BOX (style="Combo Box", items="a,b"): the stdComboBox part (cut from NI's Add
        Actor.vi) keeps its items as the strings of the listbox inside it -
        baseListboxItemStrings, an n x 1 array - and comboBoxValues empty, which is LabVIEW's
        "values match items" (the donor: two items, no values). Text in the station's code page
        (lv_text), a comma in an item `\\2C` as in a ring."""
        labels = [unescape(x) for x in split_top(items)] if items else []
        if any('"' in x for x in labels):
            raise Unsupported("combo box item with a quote is not composable yet")
        base = ddo.find(".//baseListboxItemStrings")
        if base is None or base.find("multiDimArraySizes") is None or base.find("multiDimArrayElems") is None:
            raise Unsupported("the combo box part carries no item list")
        sz = list(base.find("multiDimArraySizes"))
        for x, n in zip(sz, [len(labels)] + [1] * (len(sz) - 1)):
            x.text = str(n)
        elems = base.find("multiDimArrayElems")
        for x in list(elems):
            elems.remove(x)
        for t in labels:
            ET.SubElement(elems, "SL__arrayElement").text = '"%s"' % lv_text(t)
        elems.set("elements", str(len(labels)))
        vals = ddo.find("comboBoxValues")
        if vals is not None:
            for x in list(vals):
                vals.remove(x)
            vals.set("elements", "0")

    # ---- elements ------------------------------------------------------------------------
    def _set_description(self, ddo, text):
        """A control's or indicator's description (its tip strip and Context Help text): a
        cLStrObj on the ddo, before its typeDesc, the text quoted as pylabview writes it - read
        off vi.lib's Trim Whitespace (string).vi. The parts carry an EMPTY one ([NULL]) from
        their donors; the text replaces that."""
        if not text:
            return
        text = unescape(text)
        d = ddo.find("description")
        if d is None:
            d = ET.Element("description", {"class": "cLStrObj", "uid": str(self.alloc())})
            td = ddo.find("typeDesc")
            ddo.insert(list(ddo).index(td) if td is not None else len(ddo), d)
        for c in list(d):
            d.remove(c)
        strings = ET.SubElement(d, "strings", {"elements": "1"})
        ET.SubElement(strings, "SL__arrayElement").text = '"%s"' % lv_text(text).replace('"', "&#x22;")

    def _set_default(self, fpdco, tree, value, name):
        """A control's DEFAULT VALUE: the fPDCO's last child <DefaultData>, the flattened data
        as pylabview writes a heap string - MacRoman text in quotes, control characters other
        than \n and \t as the literal text &#xNN;. LabVIEW writes it only for a value that is
        not the type's default (3 of the many controls of NI's ODE-PredatorPrey.vi: an array
        [300,50] is 00000002 4072C00000000000 4049000000000000). Until 2026-10-10 the composer
        wrote none, so every control came out at its type's default; a part cut from an NI VI
        could also bring its DONOR's default along, which is removed here."""
        for old in fpdco.findall("DefaultData"):
            fpdco.remove(old)
        if value in (None, ""):
            return
        try:
            hx = _flat(unlabel(tree), value)
        except (Unsupported, ValueError, TypeError, KeyError, IndexError, struct.error) as ex:
            self.report.append("default value of %r not composed (%s)" % (name, ex))
            return
        if not hx or set(hx) <= {"0"}:
            return
        txt = bytes.fromhex(hx).decode("mac_roman")
        txt = "".join("&#x%02X;" % ord(c) if ord(c) < 32 and c not in "\n\t" else c for c in txt)
        ET.SubElement(fpdco, "DefaultData").text = '"%s"' % txt

    def _typedef_binding(self, el, tree, name, kind, plain_look=True):
        """The TypeDef an instance with ctl= is composed as (TYPEDEF_BOUND_REPORT says how), or
        None - then it is composed plain and named in the report for LabVIEW's Replace."""
        ctl = el.get("ctl")
        if not ctl:
            return None

        def no(why):
            self.report.append(TYPEDEF_NOT_BOUND_REPORT + "%s|%s|%s" % (kind, name, why))
            return None
        path = unescape(ctl)
        if not plain_look:
            return no("it has a style or class of its own, which LabVIEW's Replace keeps")
        if tree.get("Type") == "Array":
            return no("an array: ctl= names the ELEMENT's typedef, which LabVIEW's Replace places")
        if not os.path.isabs(path):
            return no("the .ctl path is not absolute")
        td, libs, why = ctl_typedef(path)
        if td is None:
            return no(why)
        if libs:
            return no("a member of %s: its link names the library" % ":".join(libs))
        inner = next((c for c in td if c.tag == "TypeDesc"), None)
        if inner is None:
            return no("the typedef wraps no type")
        if any(e.get("Type") == "TypeDef" for e in inner.iter()):
            return no("it holds a typedef of its own")
        if inner.get("Type") == "Array":
            return no("an array typedef is not composed bound yet")
        if _type_shape(inner) != _type_shape(tree):
            return no("its type is not the terminal's")
        inst = ET.Element("TypeDesc", {k: v for k, v in td.attrib.items() if k != "Format"})
        body = copy.deepcopy(tree)
        body.set("Nested", "True")
        inst.append(body)
        for lab in td.findall("Label"):
            inst.append(copy.deepcopy(lab))
        self.report.append(TYPEDEF_BOUND_REPORT + "%s|%s|%s" % (kind, name, path))
        return inst

    def bind_typedef_instances(self):
        """Each instance _typedef_binding bound becomes LabVIEW's typedef holder, after layout so
        it takes the control's final bounds (TYPEDEF_BOUND_REPORT has the measurement)."""
        self.typedef_links = {}
        for where, outer, ddo, td, ctl in self.typedef_binds:
            inner = lvheap.strip_label(next(c for c in td if c.tag == "TypeDesc"))
            inner.attrib.pop("Nested", None)
            fp = where == "fp"
            outer.find("typeDesc").text = "TypeID(%d)" % self.heap_tid(td)
            # the flat id heap_tid used, which retarget_version keeps - composing only: the bind
            # scripts (pylv-bind-typedef.py) build a Composer past __init__, with no type table
            if hasattr(self, "types") and hasattr(self, "bound_type_ids"):
                self.bound_type_ids.add(self.types.register(td))
            t, l, b, r = lvheap.parse_bounds(ddo.findtext("bounds"))[:4]
            parts = ddo.find("partsList")
            labels = [p for p in parts if p.findtext("partID") in ("16", str(CAPTION_PART_ID))]
            annex = next((p for p in parts if p.get("class") == "annex"), None)
            label = next((p for p in labels if p.findtext("partID") == "16"), None)
            lh = lvheap.parse_bounds(label.findtext("bounds"))[2] if fp and label is not None else 0

            holder = ET.Element("ddo", {"class": "typeDef", "uid": ddo.get("uid")})
            flags = int(ddo.findtext("objFlags") or 0)
            ET.SubElement(holder, "objFlags").text = str((524324 if fp else 36) | (flags & FP_HIDDEN_BIT))
            ET.SubElement(holder, "bounds").text = "(%d, %d, %d, %d)" % (t, l, b, r)
            hparts = ET.SubElement(holder, "partsList")
            for p in labels:
                parts.remove(p)
                mp = p.find("masterPart")
                if mp is not None:
                    mp.text = "8010"
                if p is label:
                    f = p.find("objFlags")
                    f.text = str(int(f.text) & ~0x4 if fp else int(f.text) | 0x4)
                hparts.append(p)
            if not fp:
                glyph = ET.SubElement(hparts, "SL__arrayElement", {"class": "cosm", "uid": str(self.alloc())})
                for tag, text in (("objFlags", "2096"), ("partID", "120"), ("masterPart", "9"),
                                  ("howGrow", "240"), ("bounds", "(0, 0, 8, 8)")):
                    ET.SubElement(glyph, tag).text = text
                ET.SubElement(ET.SubElement(glyph, "image", {"class": "Image"}), "ImageResID").text = "-768"
                ET.SubElement(glyph, "fgColor").text = "00464646"

            # the BODY: the old record, a part of the holder now, with a blank label of its own
            # the holder takes the record's place: a bDConstDCO LabVIEW saved keeps typeDesc and
            # dsw BEFORE its ddo, and its Replace leaves them there (2026-12-06,
            # pylv-bind-typedef.py)
            at = list(outer).index(ddo)
            outer.remove(ddo)
            outer.insert(at, holder)
            ddo.tag = "SL__arrayElement"
            ddo.set("uid", str(self.alloc()))
            if flags & FP_HIDDEN_BIT:
                ddo.find("objFlags").text = str(flags & ~FP_HIDDEN_BIT)
            at = list(ddo).index(ddo.find("objFlags")) + 1 if ddo.find("objFlags") is not None else 0
            ddo.insert(at, ET.Element("partID"))
            ddo[at].text = "8010"
            if not fp:
                ddo.insert(at + 1, ET.Element("howGrow"))
                ddo[at + 1].text = "240"
            ddo.find("bounds").text = "(%d, 0, %d, %d)" % (lh, b - t, r - l)
            if lh:
                # the body's parts are drawn relative to it, which now starts below the label
                for p in list(parts) + [ddo.find("paneHierarchy")]:
                    if p is not None and p.find("bounds") is not None:
                        _shift_bounds(p.find("bounds"), -lh, 0)
            blank = ET.Element("SL__arrayElement", {"class": "label", "uid": str(self.alloc())})
            lt, ll = (-15, 0) if fp else ((lvheap.parse_bounds(label.findtext("bounds"))[:2]) if label is not None
                                          else (-15, 0))
            for tag, text in (("objFlags", "1507662" if fp else "1507658"), ("partID", "16"), ("masterPart", "9"),
                              ("howGrow", "4096"), ("bounds", "(%d, %d, %d, %d)" % (lt, ll, lt + 15, ll + 8))):
                ET.SubElement(blank, tag).text = text
            ET.SubElement(ET.SubElement(blank, "image", {"class": "Image"}), "ImageResID").text = "-9"
            ET.SubElement(blank, "fgColor").text = "01000000"
            ET.SubElement(blank, "bgColor").text = "01000000"
            tr = ET.SubElement(blank, "textRec", {"class": "textHair"})
            ET.SubElement(tr, "mode").text = "1028"
            ET.SubElement(tr, "text").text = '"&#x00;"'
            ET.SubElement(tr, "bgColor").text = "01000000"
            parts.insert(0, blank)
            if annex is not None:
                own = copy.deepcopy(annex)
                own.set("uid", str(self.alloc()))
                if fp and own.find("rsrcID") is not None:
                    own.remove(own.find("rsrcID"))
                parts.remove(annex)
                parts.append(own)
                rs = annex.find("rsrcID")
                if rs is None:
                    rs = ET.SubElement(annex, "rsrcID")
                rs.text = "3403" if fp else "3411"
            parts.set("elements", str(len(parts)))
            ddo.find("typeDesc").text = "TypeID(%d)" % self.heap_tid(inner)
            # savedSize on a body that has one, or is a cluster: LabVIEW's Replace of a SCALAR
            # constant wrote none (Gain.ctl into a DBL constant, 2026-12-06)
            ss = ddo.find("savedSize")
            if ss is None and ddo.get("class") == "stdClust":
                ss = ET.SubElement(ddo, "savedSize")
            if ss is not None:
                ss.text = "(%d, %d, %d, %d)" % (-t, -l, -t, -l)
            hparts.append(ddo)
            if annex is not None:
                hparts.append(annex)
            hparts.set("elements", str(len(hparts)))
            ET.SubElement(holder, "typeDesc").text = "TypeID(%d)" % self.heap_tid(td)
            ET.SubElement(holder, "MouseWheelSupport").text = "0"
            ET.SubElement(holder, "kSLHDefaultValueMatchesCtlVI").text = "True"
            self.typedef_links.setdefault(os.path.normcase(unescape(ctl)), (unescape(ctl), td, [], []))[
                2 if fp else 3].append(int(holder.get("uid")))

    def write_dotnet_links(self, lvin):
        """DNVA ("VI To Assembly Object Ref") in LIvi, one per .NET assembly a Constructor Node
        names: the qualified name is the assembly's name, version 0.0.0.0, culture and public key
        token, the path empty for an assembly from the GAC, and a VILSPathRef of thirteen empty
        strings - as NI's Task Monitor Using .NET Objects.vi holds System."""
        for aqn in sorted(getattr(self, "dotnet_assemblies", ())):
            parts = [x.strip() for x in aqn.split(",")]
            name = parts[0]
            kv = dict(x.split("=", 1) for x in parts[1:] if "=" in x)
            token = kv.get("PublicKeyToken", "null")
            dll = None
            if token.lower() == "null":
                # a PRIVATE assembly (no strong name, not in the GAC) is found by its FILE: NI's
                # Passing Data to a .NET Event Callback.vi names EventExample.DLL with its real
                # version, the absolute path and the path relative to the VI - looked for here
                # beside the VI and in the search folders (2026-12-11)
                dll = self.find_assembly(name)
                if dll is None:
                    raise Unsupported(".NET assembly %s: a private assembly (PublicKeyToken=null) is found by "
                                      "its file - %s.dll beside the VI or in a search folder" % (name, name))
            rec = ET.SubElement(lvin, "DNVA", {"LinkSaveFlag": "0"})
            q = ET.SubElement(rec, "LinkSaveQualName")
            for x in (name, kv.get("Version", "0.0.0.0") if dll else "0.0.0.0", kv.get("Culture", "neutral"), token):
                ET.SubElement(q, "String").text = x
            if dll is None:
                ET.SubElement(rec, "LinkSavePathRef", {"Ident": "PTH0", "TpVal": "0"})
                vp = ET.SubElement(rec, "VILSPathRef", {"Ident": "PTH0", "TpVal": "1"})
                for _ in range(13):
                    ET.SubElement(vp, "String")
                continue
            drive, rest = os.path.splitdrive(os.path.abspath(dll))
            absolute = [drive.rstrip(":")] + [c for c in rest.split(os.sep) if c]
            rel = resolve.link_ref(getattr(self, "caller_file", None) or dll, dll)

            def path_ref(holder, tag, tp, comps):
                pr = ET.SubElement(holder, tag, {"Ident": "PTH0", "TpVal": tp})
                for c in comps:
                    ET.SubElement(pr, "String").text = c or None
            path_ref(rec, "LinkSavePathRef", "0", absolute)
            path_ref(rec, "VILSPathRef", *rel)
            # DNDA in the diagram's links, the objects that USE the private assembly - NI's
            # example lists its Constructor Node and the event source row of its Register Event
            # Callback; NI's Task Monitor, whose assembly is System's from the GAC, has none
            users = sorted(set(getattr(self, "dotnet_users", {}).get(", ".join(parts[1:]), ())))
            bdhp = self.main.find("LIbd/Section/BDHP")
            if users and bdhp is not None:
                d = ET.SubElement(bdhp, "DNDA", {"LinkSaveFlag": "0", "VILinkLibVersion": "1", "VILinkFieldA": "0",
                                                  "VILinkField4": "2", "VILinkFieldB": "", "VILinkFieldC": "",
                                                  "VILinkFieldD": "0", "TypedLinkFlags": "0"})
                q2 = ET.SubElement(d, "LinkSaveQualName")
                for x in (name, kv.get("Version", "0.0.0.0"), kv.get("Culture", "neutral"), token):
                    ET.SubElement(q2, "String").text = x
                path_ref(d, "LinkSavePathRef", "0", absolute)
                ET.SubElement(d, "TypeDesc", {"TypeID": "0"})
                ol = ET.SubElement(d, "LinkOffsetList")
                for u in users:
                    ET.SubElement(ol, "Offset").text = "0x%04X" % u
                path_ref(d, "VILSPathRef", *rel)

    def find_assembly(self, name):
        """The file of a private .NET assembly `name`: <name>.dll beside the VI being written, or
        in a search folder, the file name compared without case (NI ships EventExample.DLL)."""
        dirs = [os.path.dirname(self.caller_file)] if getattr(self, "caller_file", None) else []
        dirs += list(self.search_dirs or ())
        for d in dirs:
            if os.path.isdir(d):
                for f in os.listdir(d):
                    if f.lower() == name.lower() + ".dll":
                        return os.path.join(d, f)
        return None

    def write_typedef_links(self, lvin, path_ref, attrs):
        """VICC in LIvi per bound .ctl, TDCC in LIfp and LIbd naming its holders."""
        links = getattr(self, "typedef_links", None) or {}
        if not links:
            return
        fphp = self.main.find("LIfp/Section/FPHP")
        bdhp = self.main.find("LIbd/Section/BDHP")
        if self.resolver is None:
            self.resolver = resolve.Resolver()
        for path, td, fp_uids, bd_uids in links.values():
            ref = self.resolver.ref(path, getattr(self, "caller_file", None))
            qual = [l.get("Text") or "" for l in td.findall("Label")]
            own = copy.deepcopy(td)          # the TypeDef as the .ctl defines it, its own label
            cons = self.types.use(self.types.register(own))
            rec = ET.SubElement(lvin, "VICC", dict(attrs))
            q = ET.SubElement(rec, "LinkSaveQualName")
            for x in qual:
                ET.SubElement(q, "String").text = x
            path_ref(rec, "LinkSavePathRef", *ref)
            ET.SubElement(rec, "TypeDesc", {"TypeID": str(cons)})
            for holder, uids in ((fphp, fp_uids), (bdhp, bd_uids)):
                if not uids:
                    continue
                rec = ET.SubElement(holder, "TDCC", dict(attrs))
                q = ET.SubElement(rec, "LinkSaveQualName")
                for x in qual:
                    ET.SubElement(q, "String").text = x
                path_ref(rec, "LinkSavePathRef", *ref)
                ET.SubElement(rec, "TypeDesc", {"TypeID": "0"})
                ol = ET.SubElement(rec, "LinkOffsetList")
                for uid in sorted(uids):
                    ET.SubElement(ol, "Offset").text = "0x%04X" % uid
                ET.SubElement(rec, "VILSPathRef", {"Ident": "PTH0", "TpVal": "0", "ZeroFill": "True"})

    def add_fp(self, el, row):
        name = unescape(el.get("_name"))
        is_ind = el.tag == "Indicator"
        aixml_type = el.get("type")
        diag = self.diag_of(el)
        tree = type_tree(aixml_type, label=name)
        want = "ind" if is_ind else "ctl"
        # style: NI's exports write latched (414), Ring (376, with items=), Table (22) and the
        # graph and chart styles graphNNNNN (~420) - until 2026-10-10 all of them were dropped
        # without a word, so a latched Stop came out a switch
        style, items = el.get("style"), el.get("items")
        force = None
        if style in COMBO_BOX_STYLES:
            # a COMBO BOX: NI's AIXML has no spelling for one - NI's export writes it as a plain
            # string and its converter builds a plain string from this (items dropped, measured
            # 2026-11-19). Our extension: a stdComboBox whose items are the strings of its
            # embedded listbox (_set_combo_box)
            if tree.get("Type") != "String":
                raise Unsupported("%s %r: a combo box holds a string, not %s" % (el.tag, name, tree.get("Type")))
            if el.get("values") not in (None, ""):
                raise Unsupported("%s %r: combo box values apart from the items are not composable yet" % (el.tag, name))
            force = "stdComboBox"
        elif style == "Ring" or (items is not None and not is_enum(tree)):
            if not tree.get("Type", "").startswith("Num") or tree.get("Type") in ("NumComplex64", "NumComplex128", "NumComplexExt"):
                raise Unsupported("%s %r: a ring of %s is not composable yet" % (el.tag, name, tree.get("Type")))
            force = "stdRing"
        elif style == "Table":
            if tree.get("Type") != "Array":
                raise Unsupported("%s %r: style Table on %s" % (el.tag, name, tree.get("Type")))
            force = "tableControl"
        elif style and re.fullmatch(r"graph\d+", style):
            # a graph or chart: stdGraph whose annex rsrcID is the number (harvest_parts.py
            # keys the parts stdGraphNNNNN). Its plots are built around its data type, so a part
            # is used only for EXACTLY that type; otherwise the data is shown in the plain
            # control and the report says so (refusing them cost 237 of NI's VIs)
            force = "stdGraph" + style[5:]
            got = None
            for d in (("ind", "ctl") if is_ind else ("ctl", "ind")):
                got = self.parts.get("fpdco/%s/%s/%s" % (force, d, lvheap.type_key(tree)))
                if got is not None:
                    break
            if os.environ.get("AIXML2VI_GRAPHS") == "0":
                # ON by default since 2026-10-11. It was off because loading a composed graph VI
                # logged "bad mutex verifier in ThMutexDestroy" and hung every later COM call - a
                # CHART's history type (histTD) was never carried by a part, so it named whatever
                # its number meant in the new VI. A bisect over the ten objects of probes/pgraph.xml
                # showed only the charts hanging; with histTD carried all ten load clean
                # (lvheap.TYPEID_TAGS). AIXML2VI_GRAPHS=0 composes the plain controls instead.
                got = None
            if got is None or type_sig(got[1][0]) != type_sig(tree):
                self.report.append("style %r of %r not composed (no %s part for this type) - shown as a plain %s"
                                   % (style, name, force, tree.get("Type")))
                self._note_degraded(name, style, tree)
                force = None
        elif style in IMAGE_DISPLAY_STYLES:
            # NI Vision's IMAGE DISPLAY (user feedback, 2026-11-17: for want of it an agent drew
            # bounding boxes into a 2D Picture). Composed as the plain IMAQ Image refnum and
            # replaced by NI's .ctl afterwards - IMAGE_DISPLAY_STYLES says why
            if not (tree.get("Type") == "Refnum" and tree.get("RefType") == "UsrDefTagFlt"
                    and tree.get("Ident") == "IMAQImage"):
                raise Unsupported("%s %r: style %r needs type ref{GenClassTagFlatten.IMAQImage.IMAQImage}, not %s"
                                  % (el.tag, name, style, aixml_type))
            self.report.append("imageDisplay %s|%s" % (name, IMAGE_DISPLAY_STYLES[style]))
        elif style in MECHANICAL_ACTIONS and (is_ind or tree.get("Type") != "Boolean"):
            raise Unsupported("%s %r: style %s (a mechanical action) on a %s %s"
                              % (el.tag, name, style, "indicator" if is_ind else "control", tree.get("Type")))
        elif style not in (None, "") and style not in MECHANICAL_ACTIONS:
            self.report.append("style %r of %r not composed - shown as a plain %s" % (style, name, tree.get("Type")))
            self._note_degraded(name, style, tree)
        look_key = self._look_part(el, name, tree, is_ind, force)
        xctl = getattr(self, "xcontrol_given", {}).get(el.get("uid"))
        if xctl:
            # an XCONTROL INSTANCE, named after </VI> by the reader: an xControl object typed
            # with the XControl's data type, linked in write_xctl_links (VIXC, XCXI)
            force = "xControl"
        elif getattr(self, "fpclass_given", {}).get(el.get("uid")):
            # a LISTBOX: its own object class, its value the int32 AIXML carries
            force = self.fpclass_given[el.get("uid")]
            if force in FPCLASS_REF:
                # a slide, knob, tab control, tree or Web Browser: its own class where a part of
                # it holds exactly this data type, else the plain control as before (reported)
                got = None
                for d in (("ind", "ctl") if is_ind else ("ctl", "ind")):
                    got = got or self.parts.get("fpdco/%s/%s/%s" % (force, d, lvheap.type_key(tree)))
                if got is None or type_sig(got[1][0]) != type_sig(tree):
                    self.report.append("class %s of %r not composed (no part for this type) - shown as a plain %s"
                                       % (force, name, tree.get("Type")))
                    force = None
                else:
                    self.graph_styles = getattr(self, "graph_styles", {})
                    self.graph_styles[name] = "fpclass:" + force
        if force is None and not xctl and style in (None, "") and not el.get("ctl") \
                and (aixml_type or "").replace(" ", "") == self.ERROR_CLUSTER_TYPE \
                and self.parts.get("fpdco/errClust/%s/Cluster" % want) is not None:
            # an ERROR CLUSTER control or indicator is NI's own palette object, `error in
            # (no error)` / `error out` from vi.lib\errclust.llb (Error In 3D.ctl, Error Out
            # 3D.ctl): status as NI's check-mark button, code with its radix, source with a
            # scroll bar (the user's rule of 2026-12-07). Composed field by field from generic
            # parts it was the same cluster with a slide switch (an LED as indicator), a numeric
            # and a string stacked in a column. The parts are harvested whole and keep NI's
            # geometry; a ctl= or a style keeps its own route
            force = "errClust"
        self._listbox_rsrc = getattr(self, "fpclass_rsrc", {}).get(el.get("uid"))
        fpdco, src, h, _ = self.build_ddo(tree, is_ind, "fpdco", None, force_class=look_key or force)
        # ctl= naming a typedef: composed BOUND (TYPEDEF_BOUND_REPORT), its holder made after layout
        bound = self._typedef_binding(el, tree, name, "control",
                                      plain_look=force is None and not xctl and look_key is None)
        if bound is not None:
            self.typedef_binds.append(("fp", fpdco, fpdco.find("ddo"), bound, el.get("ctl")))
        self._listbox_rsrc = None
        if xctl:
            self._xcontrol_instance(fpdco, xctl)
        elif force in ("listbox", "mcListbox"):
            self._listbox_strings(fpdco.find("ddo"), getattr(self, "listbox_strings", {}).get(el.get("uid")))
        if _CLASS_CTX["names"]:
            # a control holding CLASSES gets their links in write_class_links: FPPI naming its
            # udClassDDO objects, DDPI naming the control (NI's Light Color Read.vi)
            self.class_fp = getattr(self, "class_fp", [])
            self.class_fp.append((fpdco, list(_CLASS_CTX["names"])))
        if any(_XCTL_CTX["items"]):
            # a control holding XControl-typed refnums gets VIXC and HXCI in write_xctl_links
            self.xctl_fp = getattr(self, "xctl_fp", [])
            self.xctl_fp.append((fpdco, [x for x in _XCTL_CTX["items"]]))
        if force == "stdComboBox":
            # a reference to it is a ComboBox's (0x001D), or `Strings []` is no member of it
            self.graph_styles = getattr(self, "graph_styles", {})
            self.graph_styles[name] = "Combo Box"
        if force and (force.startswith("stdGraph") or force == "stdRing"):
            # composed AS a graph or a RING: its control references are of that class, not the
            # data type's (a ring of uint16 is Ring 0x0022, not Digital 0x0012 - LabVIEW's save)
            self.graph_styles = getattr(self, "graph_styles", {})
            self.graph_styles[name] = style if force != "stdRing" else "Ring"
        ddo = fpdco.find("ddo")
        if force == "stdRing":
            self._set_ring(ddo, tree, items or "", el.get("values"))
        elif force == "stdComboBox":
            self._set_combo_box(ddo, items or "")
        if style in MECHANICAL_ACTIONS:
            # mechanical action: bits 16-18 of the boolean's ddo objFlags (MECHANICAL_ACTIONS);
            # "latched" is NI's spelling of 0x20000, what NI's converter writes
            f = ddo.find("objFlags")
            if f is None:
                f = ET.Element("objFlags")
                ddo.insert(0, f)
            f.text = str((int(f.text or 0) & ~MECHANICAL_ACTION_MASK) | MECHANICAL_ACTIONS[style])
        elif look_key and ddo.get("class") == "stdBool" and ddo.find("objFlags") is not None:
            # a look's part keeps its PALETTE action (a Stop Button latches when released); the
            # action is style='s alone, absent being Switch When Pressed, as the reader writes it
            f = ddo.find("objFlags")
            f.text = str(int(f.text or 0) & ~MECHANICAL_ACTION_MASK)
        # visible= / disabled=: the control record's own objFlags (FP_DISABLED says where)
        set_fp_state(ddo, *fp_state_wanted(el))
        # format=: the number label's format string (FORMAT_DEFAULTS says where), over the default
        # adapt_numeric wrote
        fmt = format_wanted(el, tree)
        if fmt is not None:
            set_format(ddo, fmt, name)
        old = int(ddo.get("uid"))
        ddo.set("uid", str(self.claim(el.get("uid"))))
        self.used_uids.discard(old)
        # caption= / captionVisible=: a caption PART before the label (CAPTION_PART_ID says how)
        cap = caption_wanted(el)
        if cap is not None:
            set_caption(ddo, cap[0], cap[1], self.alloc)
        self._direction(fpdco, is_ind)
        self._direction(ddo, is_ind)
        self._set_default(fpdco, tree, el.get("value"), name)
        self._set_description(ddo, el.get("description"))
        con = el.get("conIdx")
        # A conIdx a terminal EARLIER in the document already took leaves this one OFF the pane:
        # lvpane_probe.xml gives `VI Path` and `terminals` both conIdx 1, NI's converter's build
        # assigns VI Path and not terminals (measured 2026-10-10), and two terminals on one slot
        # was a FATAL insanity - "FrontPanelDataController ... {id } (0x4)", DAbort in fpsane.cpp,
        # LabVIEW gone. Not separated: whether NI keeps the earlier one or the CONTROL - here the
        # control came first.
        taken = getattr(self, "con_taken", None)
        if taken is None:
            taken = self.con_taken = {}
        if con is not None and con in taken:
            self.report.append("WARNING: %r claims conIdx %s, which %r already has - left off the pane, "
                               "as NI's converter does" % (name, con, taken[con]))
            con = None
        elif con is not None:
            taken[con] = name
        # conNum 0 is written by OMITTING the field, as LabVIEW's own files do; an explicit
        # <conNum>0</conNum> loads but LabVIEW logs the control as insane ({flags} 0x1000)
        conn = fpdco.find("conNum")
        if conn is None:
            conn = ET.SubElement(fpdco, "conNum")
        conn.text = con if con is not None else "-1"
        if conn.text == "0":
            fpdco.remove(conn)
        # A CONTROL HAS ITS DIAGRAM TERMINAL: termListLength 1 on the holder, as every holder of
        # NI's build carries. A part cut from a .ctl has none - the user-event refnum's, off
        # mxLvBuildNewItem.ctl - and its control came up "Insane FrontPanelDataController ...
        # termList n=0", a FATAL insanity that took LabVIEW down on load (2026-10-16)
        if fpdco.find("termListLength") is None:
            tll = ET.Element("termListLength")
            tll.text = "1"
            fpdco.append(tll)                    # after ddo and conNum, as LabVIEW writes it
        if con is not None:
            # A control ON the pane carries fPDCO objFlags 0x10000, plus 0x200 when recommended
            # and 0x80 when required - read off an AIXML-generated stub. Without it LabVIEW logs
            # the control as insane ({flags} 0x1000).
            need = el.get("connection") or "required"
            f = fpdco.find("objFlags")
            if f is None:
                f = ET.Element("objFlags")
                fpdco.insert(0, f)
            # The part's own 0x80/0x200 are cleared first, and a dispatch input is required
            # (0x80; NI's AF Do.vi: 0x11080). A donor cut from a required class terminal kept
            # its 0x80 beside a recommended 0x200 on Actor in, and every AF Do.vi override was "This VI does not match other VIs in the method;
            # connector pane terminal(s) are different" (2026-11-07; the VCTP pane was identical).
            # A dispatch OUTPUT is recommended (Stop Core.vi's Coffee Shop out: 0x11201).
            dyn = 0x200 if el.tag == "Indicator" else 0x80
            f.text = str((int(f.text or 0) & ~0x280) | 0x10000
                         | {"recommended": 0x200, "required": 0x80, "dynamic": dyn}.get(need, 0))
        fo = fpdco.find("objFlags")
        if fo is not None and "UDClassInst" in (el.get("type") or ""):
            # 0x1000 marks a DYNAMIC DISPATCH terminal - an input or the class output that
            # follows it - and a part cut from a dispatching accessor brings it along: MGI's
            # Class Read.vi got "Cannot have dynamic outputs without a dynamic input" on its plain
            # Value output (NI 0x10201, composed 0x11201). Set where the reader read it (after
            # </VI>, as AIXML writes a dynamic OUTPUT `recommended`) or the input is `dynamic`.
            dyn = el.get("uid") in self.dynamic_terms or el.get("connection") == "dynamic"
            fo.text = str((int(fo.text or 0) & ~0x1000) | (0x1000 if dyn else 0))
        col = 1 if is_ind else 0
        if con is not None and getattr(self, "facade_lib", None):
            # an XControl IS its facade's front panel, shown from the origin on: the terminals
            # LabVIEW passes the facade (Data In, Container State, Action, ...) go right of the
            # display, out of view, as in NI's own facades - at the origin they were what the
            # XControl showed (2026-10-11, rendered on a host VI)
            col += 4
        # stacked per column by real height: a cluster or array is taller than a numeric
        self.fp_y = getattr(self, "fp_y", {0: 16, 1: 16})
        self.fp_y.setdefault(col, 16)
        # where the part sat on its DONOR's panel: its pictures (PICC) are drawn in those
        # absolute coordinates and follow the object in renumber_piccs
        if ddo.findtext("bounds"):
            ddo.set("_donor_bounds", ddo.findtext("bounds"))
        place_obj(ddo, self.fp_y[col], 16 + 300 * col)
        self.fp_y[col] += max(lvheap.size_of(ddo)[0], 24) + 32
        # z-order lists run NEWEST FIRST in LabVIEW's own files (ddoList and termList run
        # oldest first); appending made the first control LabVIEW's insane one ({flags} 0x1000)
        self.pane_z.insert(0, fpdco)
        ET.SubElement(self.ddo_list, "SL__arrayElement", {"uid": fpdco.get("uid")})
        # a Local Variable names its control by this position in ddoList
        self.fp_info = getattr(self, "fp_info", {})
        self.fp_info.setdefault(name, (len(self.ddo_list) - 1, tree, fpdco))
        if con is not None:
            c = ET.SubElement(self.cons, "SL__arrayElement", {"class": "ConpaneConnection"})
            if con != "0":
                c.set("index", con)
            ET.SubElement(c, "ConnectionDCO", {"uid": fpdco.get("uid")})
            self.pane_terms.append((int(con), bound if bound is not None else tree, is_ind,
                                    el.get("connection") or "required"))
        # the diagram terminal goes where the AIXML puts the control: a control read INSIDE a
        # loop has its terminal in the loop's diagram, and so does its wire
        term, _, _ = self.instantiate("fpterm/%s" % want)
        term.find("dco").set("uid", fpdco.get("uid"))
        self._fit_term_label(term, name, is_ind)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": term.get("uid")}))
        diag.srn_terms.append(term)
        self.ends[(el.get("uid"), "value")] = (term.get("uid"), diag)
        diag.placed.append((term, el))
        if not is_ind:
            for _, net in pairs(el.get("outputs")):
                if net:
                    self.net_type[net] = type_tree(aixml_type)
                    if bound is not None:
                        self.net_bound[net] = bound
        self.report.append("%s %r <- %s" % (el.tag, name, src))

    def _callee_terminal(self, call_el, tname):
        """(slot type, resolver result) of the terminal `tname` on a Call's callee pane."""
        target = unescape(call_el.get("instance") or call_el.get("target") or "")
        if self.resolver is None:
            self.resolver = resolve.Resolver()
        res = self.resolver.resolve(target, self.search_dirs, getattr(self, "caller_file", None))
        if "error" in res:
            return None, res
        callee = lvheap.Bundle(_extract_callee(res["path"]))
        conp = int(callee.main.find("CONP/Section/TypeDesc").get("TypeID"))
        slots = [c for c in callee.tree(callee.flat_of_consolidated(conp)) if c.tag == "TypeDesc"]
        for fpdco in callee.fp.iter("SL__arrayElement"):
            if fpdco.get("class") != "fPDCO":
                continue
            con = fpdco.findtext("conNum")
            con = 0 if con is None else int(con)
            if 0 <= con < len(slots) and vi_label(fpdco.find("ddo")) == tname:
                t = copy.deepcopy(slots[con])
                for k in [k for k in t.attrib if k.startswith("ref.")]:
                    del t.attrib[k]
                return t, res
        return None, res

    # the casts a class constant TYPES: (node, the input the constant feeds, the output carrying its class)
    CLASS_CASTS = {"To More Specific Class": ("target class", "specific class reference"),
                   "Preserve Run-Time Class": ("target object", "object out")}

    def _class_const_sinks(self, nets):
        """(element, input terminal) of everything a class constant's wire reaches as ITS class:
        through a loop tunnel or shift register, into a Case/Event frame (the structure's tunnel
        and the frame tunnels of the same `_id`), and through a cast it is the target of."""
        reach, todo, sinks = set(nets), list(nets), []
        elements = self._elements
        while todo:
            n = todo.pop()
            for e in elements:
                ins = pairs(e.get("inputs"))
                if not any(net == n for _, net in ins):
                    continue
                grown = []
                if e.tag in ("Left", "Tunnel"):
                    grown = [o for _, o in pairs(e.get("outputs")) if o]
                    if e.tag == "Tunnel" and not grown and e.get("_id"):
                        frames = {f.get("uid") for f in elements if f.get("uid_parent") == e.get("uid_parent")}
                        for f in elements:
                            if f.tag == "Tunnel" and f.get("_id") == e.get("_id") and f.get("uid_parent") in frames:
                                grown += [o for _, o in pairs(f.get("outputs")) if o]
                elif e.tag == "Node" and unescape(e.get("_name") or "") in self.CLASS_CASTS:
                    target, out = self.CLASS_CASTS[unescape(e.get("_name") or "")]
                    if any(t == target and net == n for t, net in ins):
                        grown = [o for t, o in pairs(e.get("outputs")) if t == out and o]
                else:
                    sinks += [(e, t) for t, net in ins if net == n]
                for o in grown:
                    if o not in reach:
                        reach.add(o)
                        todo.append(o)
        return sinks

    def add_class_const(self, el):
        """A CLASS constant. NI's export writes one as type ref{UDClassInst} and never names the
        class - so, as NI's converter does, the class is the one its wire FEEDS: the class
        terminal of the Call the constant is wired into. The object is a bDConstDCO around a
        udClassDDO (a part cut from LabVIEW's own save of such a constant) and its value is the
        class's flattened DEFAULT: uint32 1, the qualified name as one length-prefixed run of
        Pascal strings ending in 00, PADDED TO 4, then 8 zero bytes - `00000001 13 11
        Rectangle.lvclass 00` + 8 x 00 in LabVIEW's file. The padding is measured, not read: that
        name happens to end on a multiple of 4, and padding to 2 left `Box.lvclass` (18 bytes)
        eBad, "error of type 200", where padding to 4 loads executable (A/B, 2026-10-11). Its
        links are written by write_class_links (FPPI, DDPI and the class's VIPI)."""
        name = unescape(el.get("_name") or "")
        nets = {n for _, n in pairs(el.get("outputs")) if n}
        cls_tree, res = None, None
        # AN AUTHOR NAMES THE CLASS with class="Lib.lvlib:Probe.lvclass" (or the .lvclass path):
        # the one way to say it when nothing downstream does - the TARGET of a To More Specific
        # Class whose output is left unwired, an element of a Bundle (2026-11-27). It wins.
        explicit = unescape(el.get("class") or "").strip()
        explicit_owner = None
        if explicit and (os.path.isabs(explicit) or "\\" in explicit or "/" in explicit):
            explicit_owner = os.path.abspath(explicit)
            if not os.path.isfile(explicit_owner):
                raise Unsupported("Constant %r %s: class=%r names no .lvclass file" % (name, el.get("uid"), explicit))
            try:
                with open(explicit_owner, encoding="utf-8", errors="replace") as fh:
                    lib = re.search(r'<Property Name="NI\.Lib\.ContainingLib"[^>]*>([^<]+)<', fh.read())
            except OSError:
                lib = None
            explicit = ":".join(([html.unescape(lib.group(1))] if lib else []) + [os.path.basename(explicit_owner)])
        # A class NAMED for this constant - class= or the reader's `<?lvmcp classes?>` trailer -
        # wins over the Call it feeds: a Fast Worker object wired into Worker.lvclass:Run Job.vi
        # is a CHILD of the terminal's class, and taking the terminal's class turned it into a
        # Worker in silence on every export -> regenerate (integration test of 2026-11-30: Done
        # 3 instead of 6). The Call names the class only when nothing else does.
        named = explicit or (getattr(self, "class_names", {}).get(el.get("uid")) or [None])[0]
        for e in self._elements:
            if named or e.tag != "Call" or cls_tree is not None:
                continue
            for tname, net in pairs(e.get("inputs")):
                if net in nets:
                    t, r = self._callee_terminal(e, tname)
                    if t is not None and t.get("RefType") == "UDClassInst":
                        cls_tree, res = t, r
                        break
        known = named
        if cls_tree is None and not known:
            # ...or the class terminal of the Call BEHIND A CAST: the constant is the `target class`
            # of a To More Specific Class (`target object` of a Preserve Run-Time Class) and the
            # cast's output feeds the Call - the shape of an Actor Framework message's Do.vi, where
            # the constant also passes a Case Structure's tunnel on the way (2026-11-27)
            for e, tname in self._class_const_sinks(nets):
                if e.tag != "Call":
                    continue
                t, r = self._callee_terminal(e, tname)
                if t is not None and t.get("RefType") == "UDClassInst" and r and r.get("owner"):
                    cls_tree, res = lvheap.strip_label(copy.deepcopy(t)), r
                    break
        if (cls_tree is None or not res or not res.get("owner")) and not known:
            # ...or the class a CLASS PROPERTY NODE it feeds names, type="{Auto.lvclass}" (#153)
            # ...also through a shift register or a tunnel on the way: a class wire seeded on a
            # loop's register into a node inside (measured 2026-11-24)
            reach, todo = set(nets), list(nets)
            while todo:
                n = todo.pop()
                for e in self._elements:
                    if e.tag in ("Left", "Tunnel") and n in {x for _, x in pairs(e.get("inputs"))}:
                        for _, o in pairs(e.get("outputs")):
                            if o and o not in reach:
                                reach.add(o)
                                todo.append(o)
            known = next((self._class_prop_type(e) for e in self._elements
                          if e.tag == "Node" and unescape(e.get("_name") or "") == "Property Node"
                          and self._class_prop_type(e) and dict(pairs(e.get("inputs"))).get("reference") in reach), None)
        if (cls_tree is None or not res or not res.get("owner")) and known:
            # the class the READER named after </VI> (`<?lvmcp classes?>`): a constant wired into
            # a Bundle, a cluster or a To More Specific Class, as MGI's Init.vi wires its
            # Persistent Path Selector - no Call terminal names it there
            parts = known.split(":")
            if self.resolver is None:
                self.resolver = resolve.Resolver()
            owners = [explicit_owner] if explicit_owner else self.resolver._owner_files(parts[-1], self.search_dirs)
            if owners:
                cls_tree = class_ref_type(known)
                res = {"owner": owners[0], "lib_ref": self.resolver.ref(owners[0], getattr(self, "caller_file", None))}
            elif explicit:
                raise Unsupported("Constant %r %s: class=%r - no such .lvclass in the installation or near "
                                  "the VI; write the .lvclass path instead" % (name, el.get("uid"), explicit))
        if (cls_tree is None or not res or not res.get("owner")) and named and not explicit:
            # the trailer named a class this composer cannot find: the Call it feeds, as before
            for e in self._elements:
                if e.tag != "Call" or (cls_tree is not None and res and res.get("owner")):
                    continue
                for tname, net in pairs(e.get("inputs")):
                    if net in nets:
                        t, r = self._callee_terminal(e, tname)
                        if t is not None and t.get("RefType") == "UDClassInst":
                            cls_tree, res = t, r
                            break
        if cls_tree is None or not res or not res.get("owner"):
            raise Unsupported("Constant %r %s: a class constant (ref{UDClassInst}) must feed a "
                              "class terminal of a Call, which names its class - directly or through a "
                              "To More Specific Class / Preserve Run-Time Class whose output feeds one. "
                              "Otherwise name it on the constant: class=\"Lib.lvlib:Name.lvclass\" or "
                              "class=\"<path to the .lvclass>\"" % (name, el.get("uid")))
        # A CLASS INSIDE A LIBRARY is its whole qualified name - `Heater.lvlib`, `Heater.lvclass` -
        # in the value (one Pascal string each, as below) AND in every link record. Read off
        # LabVIEW's own saves of two VIs holding a Heater.lvlib:Heater.lvclass constant
        # (2026-10-17): value 00000001 1D 0C Heater.lvlib 0E Heater.lvclass 00, FPPI/DDPI/VIPI
        # named [Heater.lvlib, Heater.lvclass, 07 00]. This refused it until then.
        qual = [i.get("Text") for i in cls_tree.findall("Item")]
        got = self.instantiate("const/udClassDDO/Refnum.UDClassInst")
        if got is None:
            raise Unsupported("no class-constant part harvested (const/udClassDDO/Refnum.UDClassInst)")
        term, donor_types, src = got
        dco = term.find("dco")
        ddo = dco.find("ddo")
        old = int(ddo.get("uid"))
        ddo.set("uid", str(self.claim(el.get("uid"))))
        self.used_uids.discard(old)
        self._set_label(ddo, name)
        typed = []
        for donor in donor_types:
            t = copy.deepcopy(cls_tree)
            if donor.get("Label") is not None and name:
                t.set("Label", name)
            else:
                t.attrib.pop("Label", None)
            typed.append(self.heap_tid(t))
        lvheap.set_typeids(term, typed)
        names = b"".join(bytes([len(q.encode("mac_roman"))]) + q.encode("mac_roman") for q in qual) + b"\x00"
        value = (1).to_bytes(4, "big") + bytes([len(names)]) + names
        value += b"\x00" * (-len(value) % 4) + b"\x00" * 8
        dco.find("ConstValue").text = value.hex().upper()
        diag = self.diag_of(el)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": term.get("uid")}))
        diag.srn_terms.append(term)
        self.ends[(el.get("uid"), "value")] = (term.get("uid"), diag)
        diag.placed.append((ddo, el))
        self.tidy_consts.append((ddo, None, label_shown(el)))
        for net in nets:
            self.net_type[net] = lvheap.strip_label(cls_tree)
        c = self.class_consts.setdefault(res["owner"], {"qual": qual, "lib_ref": res["lib_ref"], "uids": []})
        c["uids"].append(int(ddo.get("uid")))
        c.setdefault("dd", []).append(int(ddo.get("uid")))
        self.report.append("Constant %r <- %s (class %s)" % (name, src, ":".join(qual)))

    def add_const(self, el):
        aixml_type = el.get("type")
        if (aixml_type or "").replace(" ", "") == "ref{UDClassInst}":
            return self.add_class_const(el)
        diag = self.diag_of(el)
        name = unescape(el.get("_name") or "")
        tree = type_tree(aixml_type, label=name or None, constant=True)
        term, src, _, _ = self.build_ddo(tree, None, "const", None)
        dco = term.find("dco")
        ddo = dco.find("ddo")
        bound = self._typedef_binding(el, tree, name, "constant", plain_look=True)
        if bound is not None:
            self.typedef_binds.append(("bd", dco, ddo, bound, el.get("ctl")))
        old = int(ddo.get("uid"))
        ddo.set("uid", str(self.claim(el.get("uid"))))
        self.used_uids.discard(old)
        dco.find("ConstValue").text = const_value(tree, el.get("value"))
        if ddo.get("class") == "stdClust":
            vals = parse_literal(el.get("value"))
            self._fit_cluster(ddo, name, tree, vals if isinstance(vals, list) else [])
            if (aixml_type or "").replace(" ", "") == self.ERROR_CLUSTER_TYPE:
                self._error_constant_look(ddo)
            elif bound is not None:
                # a BOUND typedef cluster stays expanded: viewed as an icon LabVIEW draws the
                # .ctl's own 32 x 32 icon, which the 16 x 22 box of a plain cluster clips into a
                # pink frame (user forum, 2026-12-13: Create User Event fed by Custom.ctl)
                self.report.append("Constant %r: a typedef cluster, kept expanded (not as an icon)" % name)
            elif os.environ.get("AIXML2VI_NO_CLUSTER_ICON") != "1":
                self._cluster_icon_look(ddo)
        else:
            self._fit_const(ddo, name, tree, el.get("value"))
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": term.get("uid")}))
        diag.srn_terms.append(term)
        self.ends[(el.get("uid"), "value")] = (term.get("uid"), diag)
        diag.placed.append((ddo, el))
        count = None
        if ddo.get("class") == "indArr" and (aixml_type or "").replace(" ", "").startswith("array{"):
            vals = parse_literal(el.get("value") or "[]")
            count = len(vals) if isinstance(vals, list) else 0
        self.tidy_consts.append((ddo, count, label_shown(el)))
        for _, net in pairs(el.get("outputs")):
            if net:
                self.net_type[net] = type_tree(aixml_type, constant=True)
                if bound is not None:
                    self.net_bound[net] = bound
        if _CLASS_CTX["names"]:
            self._class_const_links(term, ddo, _CLASS_CTX["names"])
        self.report.append("Constant %r <- %s" % (name, src))

    ERROR_CLUSTER_TYPE = "cluster{bool.status,int32.code,string.source}"

    def _error_constant_look(self, ddo):
        """An ERROR CLUSTER constant the way NI places one: viewed as an icon, in the error colour.
        Composed like any cluster it was a full cluster in PINK - and NI's converter writes the same
        - which the user forum reported (2026-11-11: "viewed as an Icon but the color is pink, not
        brown"). Measured against NI's Constant-to-Constant Resampling.vi: the ddo's objFlags carry
        0x10000000 (View Cluster as Icon) with 0x01000000 and 0x20 beside it, the frame part
        (partID 9) is drawn in 007F7F00 instead of the cluster pink 00FF00FF, and the object is the
        16 x 22 icon with the inner part at (3, 3, 13, 19). The colour is the part's, not the type's:
        the flags alone gave a PINK icon. Rendered both ways on LabVIEW 2026."""
        flags = ddo.find("objFlags")
        if flags is not None:
            flags.text = str(int(flags.text or "0") | 0x01000000)
        self._cluster_icon_look(ddo, frame_color="007F7F00")

    # A CLUSTER CONSTANT VIEWED AS AN ICON (View Cluster as Icon), as LabVIEW 2026 saves one -
    # measured 2026-12-08 on the user's ATM main VI, three cluster constants switched by hand and
    # saved (a cluster of nine control references, a Timeout cluster, a cluster of Booleans and
    # an index), against seven left expanded in the same file: the ddo's objFlags gain 0x10000020,
    # the object is 16 x 22, frame part 9 (0, 0, 16, 22) and inner part 28 (3, 3, 13, 19), the
    # pane's bounds equal part 28 and its objFlags lose 0x4, the pane's scroll-bar parts (39, 38,
    # 44) and its own part 28 sit around a 10 x 16 view, and savedSize holds the EXPANDED object's
    # box. The frame colour stays the cluster's (pink, or brown for a numeric one). The fields'
    # own objects are left as they are. The user's request: "Konstanten im Block Diagram nur als
    # Icon darstellen - den genauen Inhalt muss ich nicht sehen" - the diagram gains the room.
    ICON_PANE_PARTS = {"39": "(0, 16, 10, 33)", "38": "(10, 0, 27, 16)", "44": "(10, 16, 27, 33)",
                       "28": "(0, 0, 10, 16)"}

    def _cluster_icon_look(self, ddo, frame_color=None):
        flags = ddo.find("objFlags")
        if flags is not None:
            flags.text = str(int(flags.text or "0") | 0x10000000 | 0x20)
        b = ddo.find("bounds")
        if b is not None and b.text:
            t, l = [int(v) for v in b.text.strip("()").split(",")][:2]
            ss = ddo.find("savedSize")
            if ss is not None:
                ss.text = b.text
            b.text = "(%d, %d, %d, %d)" % (t, l, t + 16, l + 22)
        parts = ddo.find("partsList")
        for part in (list(parts) if parts is not None else []):
            pid = part.findtext("partID")
            pb = part.find("bounds")
            if pid == "28" and pb is not None:
                pb.text = "(3, 3, 13, 19)"
            elif pid == "9":
                if pb is not None:
                    pb.text = "(0, 0, 16, 22)"
                fg = part.find("fgColor")
                if fg is not None and frame_color:
                    fg.text = frame_color
        pane = ddo.find("paneHierarchy")
        if pane is not None:
            pf = pane.find("objFlags")
            if pf is not None:
                pf.text = str(int(pf.text or "0") & ~0x4)
            pb = pane.find("bounds")
            if pb is not None:
                pb.text = "(3, 3, 13, 19)"
            for part in (list(pane.find("partsList")) if pane.find("partsList") is not None else []):
                box = self.ICON_PANE_PARTS.get(part.findtext("partID"))
                if box and part.find("bounds") is not None:
                    part.find("bounds").text = box
        self.tidy_icons += 1

    def _class_const_links(self, term, ddo, names):
        """A constant HOLDING classes - an array of them, NI's 2D Math Plot facades' `Data` -
        gets the links a front-panel control holding them gets: FPPI naming each udClassDDO in
        type order, DDPI naming the constant's own data object. Only a SCALAR class constant
        was linked (add_class_const), and the array "refers to a missing LabVIEW class",
        2026-10-23."""
        objs = [e for e in term.iter() if e.get("class") == "udClassDDO"]
        for obj, qual in zip(objs, names):
            parts = qual.split(":")
            if self.resolver is None:
                self.resolver = resolve.Resolver()
            owners = self.resolver._owner_files(parts[-1], self.search_dirs)
            if not owners:
                raise Unsupported("class %s of a constant: no such .lvclass in the installation or "
                                  "near the VI" % qual)
            c = self.class_consts.setdefault(owners[0], {"qual": parts, "lib_ref": self.resolver.ref(
                owners[0], getattr(self, "caller_file", None)), "uids": []})
            c["uids"].append(int(obj.get("uid")))
            dd = c.setdefault("dd", [])
            if int(ddo.get("uid")) not in dd:
                dd.append(int(ddo.get("uid")))

    # A string or numeric constant SIZED TO ITS TEXT, as LabVIEW sizes its own: the label part as
    # wide as the label, the value part as wide as the value, the frame around both - read off
    # NI's conversion of the same test VIs (2026-10-12): a label is its text's advances + 3 px,
    # 10 of 10, a value + 5. The donor part's fixed box (label 42 px, value 10) clipped
    # `written 1` to `written` and showed no value at all. (part class, partID, padding over the
    # value's advances, value part's offset after the label)
    FIT_PARTS = {"stdString": ("label", "11", 5, 3), "stdNum": ("numLabel", "10", 5, 1)}
    LABEL_PAD = 3
    LINE_PX = 15

    def _fit_term_label(self, term, name, is_ind):
        """A diagram terminal's label as wide as its text: left of a control's terminal, right of
        an indicator's - NI's (0, -(W + 3), 15, 0) and (0, 32, 15, 32 + W + 3), 7 of 7 in a
        converted VI. The donor's fixed 47 px cut `simple out` to `simple`."""
        lab = term.find("label")
        if lab is None or lab.find("bounds") is None or not name:
            return
        w = int(-(-text_width(name) // 1)) + self.LABEL_PAD
        lab.find("bounds").text = lvheap.fmt_bounds((0, 32, 15, 32 + w) if is_ind else (0, -w, 15, 0))

    # AN ENUM OR RING CONSTANT's parts, after the label: the frame (cosm 9), the glyph (cosm 1) 2 px
    # in, the item text (multiLabel 12) from 10 px in, the arrow (multiCosm 79) after the text, the
    # hidden number (numLabel 10) beyond the frame - read off the donor, whose item field was 12 px
    # wide, so LabVIEW drew the glyph and the arrow and no item at all (LayoutCheck, 2026-10-16).
    RING_ITEM_PAD = 6

    def _fit_inline(self, ddo, name):
        """A diagram constant whose label sits LEFT of its value - a Boolean, an enum, a ring, a
        path: every value part moves right of the label. _set_label widens the label to its text
        and nothing moved what followed it, so `use system decimal point` ran across its own T/F
        and `create or replace` across its enum (LayoutCheck, 2026-10-16). An enum or ring's item
        field becomes as wide as its longest item, the arrow and the frame following it."""
        parts = list(ddo.find("partsList"))
        label = next((p for p in parts if p.get("class") == "label" and p.findtext("partID") == "16"), None)
        if label is None or label.find("bounds") is None or not name or int(label.findtext("objFlags") or 0) & 8:
            return
        rest = [p for p in parts if p is not label and p.find("bounds") is not None]
        if not rest:
            return
        lt, ll, lb, _ = lvheap.parse_bounds(label.findtext("bounds"))
        lw = int(-(-text_width(name) // 1)) + self.LABEL_PAD
        fb = lvheap.fmt_bounds
        boxes = {id(p): list(lvheap.parse_bounds(p.findtext("bounds"))) for p in rest}
        # a label ABOVE the value (a front-panel style) is not inline, and nothing has to move
        if min(b[0] for b in boxes.values()) >= lb:
            return
        label.find("bounds").text = fb((lt, ll, lb, ll + lw))
        if ddo.get("class") == "stdRing":
            ml = next((p for p in rest if p.get("class") == "multiLabel" and p.find("buf") is not None), None)
            items = re.findall(r'"([^"]*)"', ml.findtext("buf") or "") if ml is not None else []
            if ml is not None and items:
                b = boxes[id(ml)]
                need = max(int(-(-text_width(i) // 1)) for i in items) + self.RING_ITEM_PAD
                grow = need - (b[3] - b[1])
                if grow > 0:
                    b[3] += grow
                    for p in rest:
                        q = boxes[id(p)]
                        if p is ml:
                            continue
                        if p.get("class") == "cosm" and p.findtext("partID") == "9":
                            q[3] += grow            # the frame widens around the item
                        elif q[1] >= b[1]:
                            q[1] += grow            # what sits right of the item moves along
                            q[3] += grow
        shift = ll + lw - min(b[1] for b in boxes.values())
        for p in rest:
            q = boxes[id(p)]
            if shift > 0:
                q[1] += shift
                q[3] += shift
            p.find("bounds").text = fb(tuple(q))
        # AN ARRAY'S ELEMENT moves with its frame. It is the array's own <ddo>, not a part, and it
        # stayed at the donor's offset while the frame moved right of the wider label: LabVIEW drew
        # the element left of the frame as a row of greyed elements and the frame empty (the pump
        # station's `No Previous Pressures`, 2026-11-01). NI's converter puts it 35 px into the
        # frame's first part, every array constant of its build of the same probe.
        inner = ddo.find("ddo") if ddo.get("class") == "indArr" else None
        if inner is not None and shift > 0:
            move_obj(inner, 0, shift)
        ob = ddo.find("bounds")
        if ob is not None:
            o = lvheap.parse_bounds(ob.text)
            right = max(max(b[3] for b in boxes.values()), ll + lw)
            # the hidden number field of a ring lies beyond its frame and is not drawn
            frame = next((boxes[id(p)] for p in rest if p.get("class") == "cosm" and p.findtext("partID") == "9"), None)
            if frame is not None:
                right = max(frame[3], ll + lw)
            ob.text = fb((o[0], o[1], o[2], o[1] + right))

    def _fit_const(self, ddo, name, tree, value):
        cls = ddo.get("class")
        spec = self.FIT_PARTS.get(cls)
        t = tree.get("Type")
        if spec is None:
            self._fit_inline(ddo, name)
            return
        if cls == "stdNum" and (t not in NUM_RANK or "Complex" in t):
            return
        parts = {(p.get("class"), p.findtext("partID")): p for p in ddo.find("partsList")}
        label, text = parts.get(("label", "16")), parts.get(spec[:2])
        mcosm, cosm = parts.get(("multiCosm", "15")), parts.get(("cosm", "9"))
        if label is None or text is None or cosm is None:
            return
        if cls == "stdString" and self._white_space_only(unescape(value or "")):
            # A WHITE-SPACE STRING is shown in '\' Codes Display, as a developer leaves it: one
            # line of codes (`\n`, `\s`), sized to that text - LabVIEW's own switch (the tidy
            # helper) left the box at the plain text's size, a `\n` two lines tall
            lines = [self._codes_text(unescape(value or ""))]
            self._codes_display(text)
        elif cls == "stdString":
            lines = unescape(value or "").replace("\r\n", "\n").replace("\r", "\n").split("\n")
        else:
            lines = [numeric_display(value, t)]
        tw = max(10 if cls == "stdString" else 11,
                 max(int(-(-text_width(l) // 1)) for l in lines) + spec[2])
        lw = int(-(-text_width(name) // 1)) + self.LABEL_PAD if name else 0
        extra = self.LINE_PX * (len(lines) - 1)
        off = spec[3]
        fb = lvheap.fmt_bounds
        label.find("bounds").text = fb((1, 0, 16, lw) if lw else (-15, 0, 0, 8))
        if mcosm is not None:
            mcosm.find("bounds").text = fb((2, lw - 4, 14, lw + 2))
        text.find("bounds").text = fb((1, lw + off, 16 + extra, lw + off + tw))
        cosm.find("bounds").text = fb((0, lw, 17 + extra, lw + off + tw + 1))
        top, left = lvheap.parse_bounds(ddo.findtext("bounds"))[:2]
        ddo.find("bounds").text = fb((top, left, top + 17 + extra, left + lw + off + tw + 1))

    # A CLUSTER CONSTANT as NI's converter lays one out (two clusters read off its build of the same
    # document, 2026-10-12): the fields stacked with no gap from the pane's document top, each at
    # x = docL - lw with its own label HIDDEN above it (objFlags | 8, bounds (-15, 0, 0, w)) and its
    # value from x = 0; the pane and frame part 28 exactly around them at (3, lw + 3), frame part 9
    # 3 px outside, the cluster's label centred beside them. Composed with the donor's boxes and its
    # own pane ORIGIN the constant was an empty frame: the origin is where the pane's view sits, and
    # NI's own file drew empty too with the donor's origin written in (A/B). set_anchors writes it.
    CLUSTER_ORIGIN = "_cluster_origin"

    # ---- the constant tidy ------------------------------------------------------------------
    # What lvbd_tidy_constants.vi made LabVIEW do to every diagram constant after the compose, now
    # written by the composer, so no LabVIEW save is needed (and a project's pinned save version
    # survives). Measured 2026-12-04 by a diff of one composed VI before and after the helper
    # (C:\Temp\LVMCP_Tidy, twelve constants of eleven kinds): LabVIEW changed nothing but
    #  - the LABEL: objFlags | 8, and the whole object's parts moved LEFT by dx while its left edge
    #    moved RIGHT by dx - the visible box stays where it was, the hidden label lies left of it.
    #    dx is where the value's own parts begin (the frame, the button, the index): the leftmost
    #    part that is neither the label nor a string's display-mode marker (partID 15). A
    #    cluster's pane (bounds and docBounds) and an array's element move with the parts;
    #    the object's bottom shrinks to its visible parts (a Boolean 15 -> 14 px);
    #  - a WHITE-SPACE STRING's value text: objFlags | 0x1000000 and textRec mode 4 -> 1;
    #  - a 1D ARRAY: as many elements shown as it holds, at least one, at most twenty - parts 28
    #    and 38 span the elements, 39 and 44 mark the last one, the frame 9 ends 3 px after them.
    WHITE_SPACE = " \t\r\n"
    CODES = {" ": "\\s", "\t": "\\t", "\r": "\\r", "\n": "\\n"}
    ARRAY_MOST_SHOWN = 20

    @classmethod
    def _white_space_only(cls, s):
        """The helper's test: not empty, and Match Pattern `[~ \\t\\r\\n]` finds nothing."""
        return bool(s) and not s.strip(cls.WHITE_SPACE)

    @classmethod
    def _codes_text(cls, s):
        return "".join(cls.CODES.get(c, c) for c in s)

    def _codes_display(self, text_part):
        flags = text_part.find("objFlags")
        if flags is not None:
            flags.text = str(int(flags.text or "0") | 0x1000000)
        mode = text_part.find("textRec/mode")
        if mode is not None:
            mode.text = str((int(mode.text or "0") & ~0x7) | 0x1)
        self.tidy_codes += 1

    def tidy_constants(self):
        """Hide every diagram constant's label and show each 1D array at its size (see above).
        Runs BEFORE the layout, which then places the compact objects. AIXML2VI_NO_TIDY=1 leaves
        the constants as composed - the state the measurement compared against."""
        if os.environ.get("AIXML2VI_NO_TIDY") == "1":
            self.report.append("constants tidied: skipped (AIXML2VI_NO_TIDY)")
            return
        hidden = sized = shown = 0
        for ddo, count, keep_label in self.tidy_consts:
            if keep_label:
                shown += 1          # labelVisible="true": the label stays as composed, inline left
            elif self._tidy_label(ddo):
                hidden += 1
            if count is not None and self._size_array(ddo, count):
                sized += 1
        # the order the server reads (BulkTools.ComposedTidyStep); the shown labels LAST
        self.report.append("constants tidied: %d of %d labels hidden, %d strings as codes, %d arrays sized"
                           ", %d clusters as icons, %d labels shown (labelVisible)"
                           % (hidden, len(self.tidy_consts), self.tidy_codes, sized, self.tidy_icons, shown))

    @staticmethod
    def _tidy_label(ddo):
        parts = ddo.find("partsList")
        if parts is None:
            return False
        label = next((p for p in parts if p.get("class") == "label" and p.findtext("partID") == "16"), None)
        if label is None or int(label.findtext("objFlags") or 0) & 8:
            return False
        rest = [p for p in parts if p is not label and p.find("bounds") is not None and p.find("bounds").text]
        value = [p for p in rest if p.findtext("partID") != "15"] or rest
        if not value:
            return False
        dx = min(lvheap.parse_bounds(p.findtext("bounds"))[1] for p in value)
        label.find("objFlags").text = str(int(label.findtext("objFlags") or 0) | 8)
        for p in [label] + rest:
            _shift_bounds(p.find("bounds"), 0, -dx)
        if ddo.get("class") == "stdClust" and ddo.find("paneHierarchy") is not None:
            _shift_bounds(ddo.find("paneHierarchy/bounds"), 0, -dx)
            _shift_bounds(ddo.find("paneHierarchy/docBounds"), 0, -dx)
        inner = ddo.find("ddo") if ddo.get("class") == "indArr" else None
        if inner is not None:
            move_obj(inner, 0, -dx)
        t, l, b, r = lvheap.parse_bounds(ddo.findtext("bounds"))
        bottom = max(lvheap.parse_bounds(p.findtext("bounds"))[2] for p in rest)
        ddo.find("bounds").text = lvheap.fmt_bounds((t, l + dx, t + bottom if bottom > 0 else b, r))
        return True

    def _size_array(self, ddo, count):
        """A 1D array constant showing `count` elements (1..20): the element area 28/38 widened, the
        last-element marks 39/44 and the frame 9 moved along, the object's right edge with them."""
        n = max(1, min(self.ARRAY_MOST_SHOWN, count))
        inner = ddo.find("ddo")
        parts = {p.findtext("partID"): p for p in ddo.find("partsList") if p.find("bounds") is not None}
        if inner is None or not all(k in parts for k in ("28", "38", "39", "44", "9")):
            return False
        it, il, ib, ir = lvheap.parse_bounds(inner.findtext("bounds"))
        area = lvheap.parse_bounds(parts["28"].findtext("bounds"))
        shown = (area[3] - area[1]) // max(1, ir - il)
        grow = (n - shown) * (ir - il)
        if ddo.get(ANCHOR_K) is not None:
            ddo.set(SHOWN_K, str(n))    # the box alone does not say it: set_array_anchors' nRC
        if grow == 0:
            return False
        for k in ("28", "38"):
            t, l, b, r = lvheap.parse_bounds(parts[k].findtext("bounds"))
            parts[k].find("bounds").text = lvheap.fmt_bounds((t, l, b, r + grow))
        for k in ("39", "44"):
            _shift_bounds(parts[k].find("bounds"), 0, grow)
        t, l, b, r = lvheap.parse_bounds(parts["9"].findtext("bounds"))
        parts["9"].find("bounds").text = lvheap.fmt_bounds((t, l, b, r + grow))
        t, l, b, r = lvheap.parse_bounds(ddo.findtext("bounds"))
        ddo.find("bounds").text = lvheap.fmt_bounds((t, l, b, r + grow))
        return True

    @staticmethod
    def _hide_label(obj):
        for p in obj.find("partsList") if obj.find("partsList") is not None else []:
            if p.get("class") == "label" and p.findtext("partID") == "16":
                if p.find("objFlags") is not None:
                    p.find("objFlags").text = str(int(p.findtext("objFlags") or 0) | 8)
                b = lvheap.parse_bounds(p.findtext("bounds"))
                p.find("bounds").text = lvheap.fmt_bounds((-15, 0, 0, max(8, b[3] - b[1])))

    def _fit_field(self, obj, tree, value):
        """One field of a cluster constant laid out with its label hidden and its value from x 0."""
        cls = obj.get("class")
        if cls == "stdClust":
            self._fit_cluster(obj, "", tree, value if isinstance(value, list) else [])
        elif cls in self.FIT_PARTS:
            self._fit_const(obj, "", tree, value if isinstance(value, str) else None)
        else:
            # any other object: the parts after its inline label move to x 0
            parts = [p for p in obj.find("partsList") if p.find("bounds") is not None
                     and not (p.get("class") == "label" and p.findtext("partID") == "16")]
            dx = min((lvheap.parse_bounds(p.findtext("bounds"))[1] for p in parts), default=0)
            if dx > 0:
                for p in parts:
                    _shift_bounds(p.find("bounds"), 0, -dx)
                if obj.find("ddo") is not None:
                    _shift_bounds(obj.find("ddo").find("bounds"), 0, -dx)
                t, l, b, r = lvheap.parse_bounds(obj.findtext("bounds"))
                obj.find("bounds").text = lvheap.fmt_bounds((t, l, b, r - dx))
            if cls == "indArr" and obj.get(ANCHOR_K) is not None:
                # NI's own array field with the index at x 2 anchors at (25, 11); the donor's offset
                # was taken with the label inline and would now point LEFT of the array - a grid.
                # And ONE PIXEL lower, 12, LabVIEW drew the array a row down, over the next field
                # (A/B on one probe, 2026-10-12)
                idx = next((p for p in parts if p.findtext("partID") == "8002"), None)
                il = lvheap.parse_bounds(idx.findtext("bounds"))[1] if idx is not None else 2
                obj.set(ANCHOR_K, "%d,%d" % (il + 23, 11))
        self._hide_label(obj)

    @staticmethod
    def _size_cluster_parts(ddo, pane, H, W):
        """A label-less cluster's frame parts around an H x W pane - the pane's own 28/39/38/44 and
        the cluster's 28 (the pane's place) and 9 (3 px outside), as _fit_cluster sizes a diagram
        cluster's. An array's element cluster kept the donor's two-field parts: a three-field
        element drew two fields and an empty band (2026-10-12)."""
        fb = lvheap.fmt_bounds
        for p in pane.find("partsList"):
            box = {"28": (0, 0, H, W), "39": (0, W, H, W + 17), "38": (H, 0, H + 17, W),
                   "44": (H, W, H + 17, W + 17)}.get(p.findtext("partID")) if p.get("class") == "cosm" else None
            if box is not None and p.find("bounds") is not None:
                p.find("bounds").text = fb(box)
        for p in ddo.find("partsList"):
            box = {"28": (3, 3, 3 + H, 3 + W), "9": (0, 0, H + 6, W + 6)}.get(p.findtext("partID")) \
                if p.get("class") == "cosm" else None
            if box is not None and p.find("bounds") is not None:
                p.find("bounds").text = fb(box)

    ARRAY_FIELD_NUM_W = 13

    def _narrow_array_field(self, obj):
        """A numeric field of a cluster-array constant at NI's 13 px (its converter: numLabel
        (1, 1, 16, 12), frame (0, 0, 17, 13), in every cluster array of 2026-10-12). The arrelem part
        is a 36 px numeric, which LabVIEW drew 13 px wide inside a 36 px box. Returns the width."""
        w = self.ARRAY_FIELD_NUM_W
        for p in obj.find("partsList"):
            if p.get("class") == "numLabel" and p.find("bounds") is not None:
                p.find("bounds").text = lvheap.fmt_bounds((1, 1, 16, w - 1))
            elif p.get("class") == "cosm" and p.findtext("partID") == "9" and p.find("bounds") is not None:
                p.find("bounds").text = lvheap.fmt_bounds((0, 0, 17, w))
        t, l, b, r = lvheap.parse_bounds(obj.findtext("bounds"))
        obj.find("bounds").text = lvheap.fmt_bounds((t, l, b, l + w))
        return w

    @staticmethod
    def _fit_array_cell(arr, elem):
        """An array constant's own CELL parts around its element, as NI's converter has them (t74,
        a cluster element at (3, 54, 43, 73)): the cell 28 the element's box, 39 and 38 its right
        and bottom 15 px, 44 their corner, the frame 9 three px outside. Left at the donor's 19 px
        cell under a wider element, LabVIEW drew several cells per element - greyed, doubled - and
        under the 308 px element the composer used to build, Print.VI To HTML died in `Unable to
        create DIB Section` (2026-10-12)."""
        t, l, b, r = lvheap.parse_bounds(elem.findtext("bounds"))
        boxes = {"28": (t, l, b, r), "39": (t, r - 15, b, r), "38": (b - 15, l, b, r),
                 "44": (b - 15, r - 15, b, r), "9": (t - 3, l - 3, b + 3, r + 3)}
        for p in arr.find("partsList"):
            box = boxes.get(p.findtext("partID")) if p.get("class") == "cosm" else None
            if box is not None and p.find("bounds") is not None:
                p.find("bounds").text = lvheap.fmt_bounds(box)
        # and the ARRAY's own box ends with that frame, as NI's (a cluster element to (43, 72) in
        # a 46 x 75 array): left at the donor's 46 px over a 23 px element, LabVIEW drew a column
        # of nine cells reaching far below the constant
        at, al = lvheap.parse_bounds(arr.findtext("bounds"))[:2]
        arr.find("bounds").text = lvheap.fmt_bounds((at, al, at + b + 3, al + r + 3))

    # A cluster constant holding ONLY numerics is drawn with a BROWN frame, as LabVIEW draws its
    # wire; any other cluster is pink. The colour is the frame part's (partID 9) fgColor, saved in
    # the file - LabVIEW does not derive it from the type on load. Measured 2026-12-07 on NI's
    # examples: {double,double}, {uint16,int16} and {uint32,uint32} carry 00993300, a cluster
    # with a bool or a string 00FF00FF (user feedback: "Use the correct cluster type for numeric
    # only data (the brown border)"; the composer kept the donor's pink for every cluster).
    # Rendered on LabVIEW 2026: the brown frame then matches LabVIEW's own brown wire and
    # terminal; a cluster holding a cluster is pink on the wire, and so is its frame here.
    NUMERIC_CLUSTER_FRAME = "00993300"

    @staticmethod
    def numeric_only_cluster(tree):
        inner = typedef_inner(tree)
        fs = fields(inner)
        if inner.get("Type") != "Cluster" or not fs:
            return False
        # numeric SCALARS only: a nested cluster, even of numerics, makes LabVIEW draw the wire
        # and terminal pink (rendered 2026-12-07), so the outer frame stays pink too
        return all((typedef_inner(f).get("Type") or "").startswith("Num") for f in fs)

    def _fit_cluster(self, ddo, name, tree, values):
        pane = ddo.find("paneHierarchy")
        dlist = ddo.find("ddoList")
        if pane is None or dlist is None or pane.find("docBounds") is None:
            return
        by_uid = {f.get("uid"): f for f in pane.find("zPlaneList")}
        objs = [by_uid.get(e.get("uid")) for e in dlist]
        trees = fields(tree)
        if None in objs or len(objs) != len(trees) or not objs:
            return
        values = list(values) + [None] * (len(objs) - len(values))
        dt, dl = lvheap.parse_bounds(pane.findtext("docBounds"))[:2]
        lw = int(-(-text_width(name) // 1)) + self.LABEL_PAD if name else 0
        y, W = dt, 0
        for obj, ftree, fval in zip(objs, trees, values):
            self._fit_field(obj, ftree, fval)
            t, l, b, r = lvheap.parse_bounds(obj.findtext("bounds"))
            place_obj(obj, y, dl - lw)
            y += b - t
            W = max(W, r - l)
        H = y - dt
        fb = lvheap.fmt_bounds
        # the PANE's own parts, in its own frame: 28 is the visible content area, exactly the
        # pane's size in NI's build, with the scroll bars' 39 / 38 / 44 beside and below it. Left
        # at the donor's (0, 0, 31, 16) LabVIEW drew a 16 px sliver of the fields and no more.
        pane_parts = {p.findtext("partID"): p for p in pane.find("partsList") if p.get("class") == "cosm"}
        for pid, box in (("28", (0, 0, H, W)), ("39", (0, W, H, W + 17)),
                         ("38", (H, 0, H + 17, W)), ("44", (H, W, H + 17, W + 17))):
            if pane_parts.get(pid) is not None and pane_parts[pid].find("bounds") is not None:
                pane_parts[pid].find("bounds").text = fb(box)
        # z-order = field order, as in NI's build; newest-first put the array behind the next field
        z = pane.find("zPlaneList")
        for obj in objs:
            z.remove(obj)
        for obj in objs:
            z.append(obj)
        for obj in objs:
            if obj.find("howGrow") is None and obj.find("objFlags") is not None:
                hg = ET.Element("howGrow")
                hg.text = "240"     # NI's fields carry it; the constant parts they come from do not
                obj.insert(list(obj).index(obj.find("objFlags")) + 1, hg)
        parts = {(p.get("class"), p.findtext("partID")): p for p in ddo.find("partsList")}
        pane.find("bounds").text = fb((3, lw + 3, 3 + H, lw + 3 + W))
        if parts.get(("cosm", "28")) is not None:
            parts[("cosm", "28")].find("bounds").text = fb((3, lw + 3, 3 + H, lw + 3 + W))
        if parts.get(("cosm", "9")) is not None:
            parts[("cosm", "9")].find("bounds").text = fb((0, lw, H + 6, lw + W + 6))
            fg = parts[("cosm", "9")].find("fgColor")
            if fg is not None and self.numeric_only_cluster(tree):
                fg.text = self.NUMERIC_CLUSTER_FRAME
        label = parts.get(("label", "16"))
        if label is not None:
            lt = (H + 6 - 15) // 2
            label.find("bounds").text = fb((lt, 0, lt + 15, lw) if lw else (-15, 0, 0, 8))
        top, left = lvheap.parse_bounds(ddo.findtext("bounds"))[:2]
        ddo.find("bounds").text = fb((top, left, top + H + 6, left + lw + W + 6))
        ddo.set(self.CLUSTER_ORIGIN, "1")

    # palette FIXED constants: AIXML's name -> the bDFixed ddo's `cnst` code (absent for 0),
    # read off an AIXML-generated VI holding all ten that NI's exports use
    FIXED = {"0STR": "03", "0PTH": "17", "2PI": "05", "PI": "04", "EOL": "19", "CRTN": "00",
             "TAB": "02", "+INF": "0F", "MEPS": "1C", "NREF": "1A",
             # OUR spellings, for codes no NI export in the cache names - NI's own export of the
             # 3D Picture Control's VIs, which hold Pi/2, is EMPTY past the pane (2026-10-22):
             # 06 is Pi/2 (3FF921FB54442D18, part cut from make_axes_grids.vi), 01 Line Feed
             # (0A, part from Read Line Ending.vi). Not accepted by NI's converter.
             "PI/2": "06", "LF": "01"}

    def add_fixed(self, el):
        """<FixedConst _name="PI"/>: a diagram constant whose ddo is a `bDFixed` carrying the
        constant's code; its type and value come with the part."""
        name = el.get("_name")
        code = self.FIXED.get(name)
        if code is None:
            raise Unsupported("FixedConst %r is not composable yet" % name)
        diag = self.diag_of(el)
        got = self.instantiate("fixed/%s" % code)
        if got is None:
            raise Unsupported("no part harvested for FixedConst %r" % name)
        term, donor_types, src = got
        ddo = term.find("dco/ddo")
        old = int(ddo.get("uid"))
        ddo.set("uid", str(self.claim(el.get("uid"))))
        self.used_uids.discard(old)
        self._set_label(ddo, "")
        tree = plain(lvheap.strip_label(donor_types[0]))
        lvheap.set_typeids(term, [self.heap_tid(tree) for _ in lvheap.typeid_elements(term)])
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": term.get("uid")}))
        diag.srn_terms.append(term)
        self.ends[(el.get("uid"), "value")] = (term.get("uid"), diag)
        diag.placed.append((ddo, el))
        for _, net in pairs(el.get("outputs")):
            if net:
                self.net_type[net] = tree
        self.report.append("FixedConst %r <- %s" % (name, src))

    # attributes a Node may carry that the composer writes faithfully; anything else is a MODE
    # (operation=OR, aggregate=true, includeLow, dimensions ...) that changes what the node
    # computes, and ignoring it composed a VI that loads and computes something else - measured
    # on NI's In Range and Coerce.vi (aggregate=true)
    NODE_ATTRS = {"_name", "inputs", "outputs", "uid", "uid_parent", "_id"}
    # palette functions that are XNODES, with the subVI that does their work - kept equal to
    # AixmlCheck.XNodeCallRoutes (Match Regular Expression: measured 2026-11-11, the Call runs)
    XNODE_CALL_ROUTES = {"Match Regular Expression": "Match Regular Expression_Execute.vi"}
    # (primResID, parmIndex) of every input that is a FIXED MODE ENUM - `operation (0:open)`,
    # `byte order`, `from (0:start)` - whose items come from its part (issue #223). Exactly the
    # enum inputs whose items occur ONCE in their part; an enum on SEVERAL terminals of one part
    # (Select's t, f and output, Coerce To Type's) is the donor's DATA, not the node's own type.
    # ComposerFixedEnumTests holds this list and the parts together after a re-harvest.
    FIXED_ENUM_INPUTS = frozenset({
        ("1084", "10"), ("1164", "9"), ("1165", "9"), ("1355", "4"), ("1600", "4"), ("1716", "7"),
        ("1731", "6"), ("1733", "10"), ("1734", "10"), ("2010", "1"), ("2012", "7"), ("2012", "9"),
        ("2012", "10"), ("2021", "10"), ("2022", "7"), ("2025", "9"), ("2033", "9"), ("2159", "7"),
        ("24135", "5"), ("8014", "9"), ("8050", "9"), ("8050", "10"), ("8051", "9"), ("8054", "9"),
        ("8054", "10"), ("8057", "6"), ("8072", "5"), ("8073", "5"), ("8078", "9")})
    PRIM_MODES = {"In Range and Coerce": ("includeHigh", "includeLow", "aggregate"),   # name -> mode attributes add_node writes
                  "Read from Text File": ("readLines", "convertEol"),
                  "Write to Text File": ("convertEol",),
                  "Array To Cluster": ("elements",)}
    # COMPARE AGGREGATES (aggregate="true") is the 0x80000 bit of a comparison prim's objFlags,
    # one boolean for two whole clusters or arrays: read off NI's 3D Graph axes_auto_range.vi
    # (Equal?/Not Equal? 0x90000 against 0x10000) and In Range and Coerce.vi, whose two nodes NI
    # exports with aggregate="true" differ from the other four by exactly that bit, 2026-10-23
    AGGREGATE_PRIMS = ("Equal?", "Not Equal?", "Greater?", "Less?", "Greater Or Equal?",
                       "Less Or Equal?", "Max & Min", "In Range and Coerce")
    for _n in AGGREGATE_PRIMS:
        PRIM_MODES.setdefault(_n, ("aggregate",))
    del _n
    # Array To Cluster's cluster size when `elements` is absent - LabVIEW's own default, read off
    # NI's converter's build of a probe without the attribute, 2026-10-15: nine fields
    ARRAY_TO_CLUSTER_DEFAULT = 9
    # a mode that is a bit of the prim's objFlags, read off probes/pmodes.xml through NI's own
    # converter: includeLow 0x200000, includeHigh 0x100000, neither 0 (NI's exports write the
    # attribute only when it is true, 21 of 27 In Range nodes with both)
    PRIM_MODE_BITS = {"In Range and Coerce": {"includeLow": 0x200000, "includeHigh": 0x100000},
                      # Read Lines: 640 -> 67109504 on NI's converter's build of a probe pair
                      # differing only in readLines="true", 2026-10-10 (lvpane_sweep.xml uses it)
                      # Convert EOL: 640 -> 33555072, the same way, 2026-11-01 (it was refused
                      # until then, and a test helper of the PC AI DI TDMS build dropped it)
                      "Read from Text File": {"readLines": 0x4000000, "convertEol": 0x2000000},
                      # the same bit on the Write prim (8080): NI's own Line Stream To File.vi,
                      # which NI exports with convertEol="true", has objFlags 33555072 there, and
                      # two VIs composed without the attribute have 640. It was REFUSED until
                      # 2026-11-19 ("mode convertEol=false is not composable yet", twice in a
                      # timed build), and the reader printed no attribute for a Write with it set
                      "Write to Text File": {"convertEol": 0x2000000}}
    for _n in AGGREGATE_PRIMS:
        PRIM_MODE_BITS.setdefault(_n, {})["aggregate"] = 0x80000
    del _n

    def check_attrs(self, el, extra=()):
        if el.get("comment"):
            # a comment NI attaches to a node is documentation, like a FreeLabel: reported, not
            # composed - refused, it stopped eight of NI's VIs at their first such node
            self.report.append("skipped comment on %s %s (comments are not composed yet)"
                               % (unescape(el.get("_name") or el.tag), el.get("uid")))
        unknown = [a for a in el.attrib if a not in self.NODE_ATTRS and a not in extra and a != "comment"]
        if unknown:
            raise Unsupported("Node %r: mode %s is not composable yet" % (
                unescape(el.get("_name") or ""), ", ".join("%s=%s" % (a, el.get(a)) for a in unknown)))

    def _array_to_cluster_type(self, el, net):
        """Array To Cluster's output: a cluster of `elements` fields, each the wired array's
        ELEMENT type - read off NI's converter's build of two probes, 2026-10-15: an array{double}
        with elements="3" answers Cluster{Items[0], Items[1], Items[2]} of NumFloat64, labelled
        after the wire's source `Items`, and without the attribute nine of them. The part's donor
        is a cluster of three STRINGS, which every Array To Cluster composed as until then - right
        by luck for the ATM's three menu captions, broken for any other element type or size -
        and `elements` itself was refused."""
        raw = el.get("elements")
        try:
            n = int(raw) if raw is not None else self.ARRAY_TO_CLUSTER_DEFAULT
        except ValueError:
            raise Unsupported("Array To Cluster %s: elements=%r is not a number" % (el.get("uid"), raw))
        if not 1 <= n <= 256:
            raise Unsupported("Array To Cluster %s: elements=%d is outside 1..256" % (el.get("uid"), n))
        arr = self.net_type.get(net) if net else None
        if arr is None or arr.get("Type") != "Array" or len(arr.findall("Dimension")) != 1:
            raise Unsupported("Array To Cluster %s: needs a wired 1D array to type its cluster" % el.get("uid"))
        item = elem_of(arr)
        lab = self._source_label(net) or ""
        out = ET.Element("TypeDesc", {"Type": "Cluster", "Format": "inline"})
        if lab:
            out.set("Label", lab)
        for i in range(n):
            f = copy.deepcopy(item)
            f.attrib.pop("Label", None)
            if lab:
                f.set("Label", "%s[%d]" % (lab, i))
            out.append(f)
        return out

    def _cluster_to_array_type(self, el, net):
        """Cluster To Array's output: a 1D array of the wired cluster's field type. The part's
        donor (2D Explorer.vi) converts a cluster of two doubles, and its output kept that array
        of double whatever was wired: a cluster of three STRINGS came out a double array, and a
        string case behind Index Array was refused as "string selectors on a NumFloat64 wire" -
        two ATM cold builds in a row (docs/cold-build-atm-pc-cold-1.md §3.4, -cold-2.md §3.4),
        reproduced in isolation 2026-12-08. LabVIEW accepts only a cluster whose fields share
        one type, so a mixed cluster is refused here rather than composed broken."""
        cl = self.net_type.get(net) if net else None
        cl = typedef_inner(cl) if cl is not None else None
        if cl is None or cl.get("Type") != "Cluster" or not fields(cl):
            raise Unsupported("Cluster To Array %s: needs a wired cluster to type its array" % el.get("uid"))
        items = [unlabel(lvheap.strip_label(copy.deepcopy(f))) for f in fields(cl)]
        if len({ET.tostring(i) for i in items}) != 1:
            raise Unsupported("Cluster To Array %s: the cluster's fields differ in type - LabVIEW "
                              "converts only a cluster of one type" % el.get("uid"))
        out = ET.Element("TypeDesc", {"Type": "Array", "Format": "inline"})
        ET.SubElement(out, "Dimension", {"Flags": "0x00FF", "FixedSize": "0xFFFFFF"})
        out.append(items[0])
        return out

    def add_node(self, el):
        name = unescape(el.get("_name"))
        rid = self.prim_by_name.get(name)
        if rid is None:
            if name in self.XNODE_CALL_ROUTES:
                raise Unsupported("Node %r is an XNode, not a primitive - Call %r instead (the VI that "
                                  "does its work; AixmlCheck.XNodeCallRoutes)" % (name, self.XNODE_CALL_ROUTES[name]))
            raise Unsupported("Node %r is not a primitive this prototype knows" % name)
        self.check_attrs(el, self.PRIM_MODES.get(name, ()))
        diag = self.diag_of(el)
        got = self.instantiate("prim/%s" % rid, own_uid=el.get("uid"))
        if got is None:
            raise Unsupported("Node %r (primResID %s) has no harvested part" % (name, rid))
        prim, donor_types, src = got
        bits = self.PRIM_MODE_BITS.get(name)
        if bits:
            f = prim.find("objFlags")
            if f is None:
                f = ET.Element("objFlags")
                prim.insert(0, f)
            v = int(f.text or 0)
            for attr, bit in bits.items():
                v = (v | bit) if (el.get(attr) or "").lower() == "true" else (v & ~bit)
            f.text = str(v)
            if not v:
                prim.remove(f)
        # `inplace` is a compiler hint from the DONOR's last compile: Add's output reusing an
        # input buffer. Carried into a node whose inputs now differ in type it is wrong, and a
        # source-only VI is recompiled anyway (FINDINGS 3.7), so it goes.
        for d in prim.iter("dco"):
            for e in d.findall("inplace"):
                d.remove(e)
        terms = [t for t in prim.find("termList") if t.get("class") == "term"]
        by_name = {}
        for t in terms:
            pidx = term_slot(t.find("dco"), prim.get("class"))
            tname = self.term_names.get((rid, pidx))
            if tname is None:
                # a terminal the name tables do not know is only a problem when the AIXML WIRES
                # it - an unwired one keeps a placeholder, and a wired name that matches nothing
                # is refused below with the list of known names
                tname = "?parm%s" % pidx
            if tname in by_name and (int(by_name[tname].find("dco").findtext("objFlags") or 0) & 1) !=                     (int(t.find("dco").findtext("objFlags") or 0) & 1):
                # an input and an OUTPUT of one name (Rotate Right With Carry's `value`): the
                # output goes under name + NUL + "out", as out_key keys its wire end
                if int(t.find("dco").findtext("objFlags") or 0) & 1:
                    by_name[tname + "\x00out"] = t
                else:
                    by_name[tname + "\x00out"] = by_name[tname]
                    by_name[tname] = t
            else:
                by_name[tname] = t
            # the placeholder stays a name of the terminal once the tables know its real one: a
            # document written while `create if not found? (T)` was still `?parm2` composes as
            # before (the ATM build's queue helpers, 2026-10-11)
            by_name.setdefault("?parm%s" % pidx, t)
            for alias in TERM_ALIASES.get((rid, pidx), ()):
                by_name.setdefault(alias, t)
        ins, outs = pairs(el.get("inputs")), pairs(el.get("outputs"))
        outs = [(t + "\x00out" if t + "\x00out" in by_name else t, n) for t, n in outs]
        for tname, net in ins + outs:
            if tname not in by_name and net is None:
                continue        # listed but unwired (NI's exports list every terminal): no need to place it
            if tname not in by_name:
                # NI's converter takes a terminal name in any case (`variant` for `Variant`)
                hit = [k for k in by_name if k.lower() == tname.lower()]
                if len(hit) == 1:
                    by_name[tname] = by_name[hit[0]]
                    continue
                raise Unsupported("Node %r has no terminal %r (known: %s)"
                                  % (name, tname, ", ".join(sorted(by_name))))
        # One typeDesc per term, in term order - checked rather than assumed, because the
        # whole type assignment below is indexed by it.
        tel = lvheap.typeid_elements(prim)
        term_td = [lvheap.typeid_elements(t) for t in terms]
        if len(tel) != len(terms) or any(len(x) != 1 for x in term_td):
            raise Unsupported("Node %r: part has %d typeDescs over %d terms" % (name, len(tel), len(terms)))
        idx_of = {id(t): i for i, t in enumerate(terms)}
        # Donor types lose their decorations first: a part cut from "Numeric with Units.vi"
        # carries UnitFloat64 with a PhysUnit, one from an enum example an EnumLabel list.
        donor = [plain(lvheap.strip_label(x)) for x in donor_types]
        new_types = list(donor)
        canon = [ET.tostring(x) for x in donor]
        # An ERROR terminal is never a member of a polymorphic group. The notifier parts' donor
        # sent an error cluster, so `notification` and `error in`/`error out` shared one donor
        # type: a string notification typed `error out` String and the VI went "from good to bad
        # after compiling" (t154, 2026-10-12)
        for i, t in enumerate(terms):
            if self.term_names.get((rid, term_slot(t.find("dco"), prim.get("class")))) in \
                    ("error in (no error)", "error in", "error out"):
                canon[i] = b"error terminal %d" % i
        # A FIXED MODE ENUM is the terminal's own type, not a member of any group: plain() made
        # Open/Create/Replace File's `operation` (6 items) and `access` (3 items) both a U16,
        # so they shared a group - unwired, both came out U16 and Create Constant made a number;
        # with only `operation` wired, `access` took its six items (issue #223).
        fixed = {}
        for i, t in enumerate(terms):
            if (rid, term_slot(t.find("dco"), prim.get("class"))) in self.FIXED_ENUM_INPUTS \
                    and lvheap.strip_label(donor_types[i]).find("EnumLabel") is not None:
                fixed[i] = enum_type(donor_types[i])
                donor[i] = new_types[i] = fixed[i]
                canon[i] = b"fixed enum %d" % i
        wired_in = {}
        for tname, net in ins:
            if net and net in self.net_type:
                i = idx_of[id(by_name[tname])]
                new_types[i] = self.net_type[net]
                wired_in[i] = net
        # A QUEUE's (notifier's, user event's) element follows the WIRED refnum's element type:
        # every terminal whose donor type is the donor refnum's element takes the wired one's.
        # The donor of Preview Queue Element (9112) queued an enum, so a cluster queue's
        # `element` came out UnitUInt16 and the Unbundle behind it was refused (26 of the Math
        # Plots' XControl VIs, 2026-10-22); the queue tests had matched their donor by chance.
        for i, net in list(wired_in.items()):
            d, w = donor[i], typedef_inner(self.net_type[net])
            if (d.get("Type") == "Refnum" and d.get("RefType") in REFNUM_CONTAINERS.values()
                    and w.get("Type") == "Refnum" and w.get("RefType") == d.get("RefType")
                    and fields(d) and fields(w)):
                de, we = ET.tostring(plain(lvheap.strip_label(fields(d)[0]))), unlabel(fields(w)[0])
                for j in range(len(terms)):
                    if (j != i and j not in wired_in and ET.tostring(donor[j]) == de
                            and not canon[j].startswith(b"error terminal")):
                        new_types[j] = we
                        canon[j] = b"queue element %d" % j
                    elif (j != i and j not in wired_in and donor[j].get("Type") == "Array" and fields(donor[j])
                          and ET.tostring(plain(lvheap.strip_label(fields(donor[j])[0]))) == de):
                        # an ARRAY of elements - Release Queue's `remaining elements`, Flush Queue's
                        # - of the wired element: XY Plot Matrix's Uninit.vi unbundled a Message
                        # cluster where its queue carries the control references
                        arr = copy.deepcopy(donor[j])
                        arr.remove(fields(arr)[0])
                        arr.append(copy.deepcopy(we))
                        new_types[j] = arr
                        canon[j] = b"queue elements %d" % j
        # A SUB-ARRAY output (Reverse 1D Array, Array Subset: Type SubArray in VCTP) is not in
        # its input's donor group, so it kept the donor's element - Reverse 1D Array cut from
        # GetID.xml reversed u8s, and an array of clusters came out u8[] (ex_readDaqmxClass.vi,
        # 2026-10-22). It takes the wired array's element, keeping its own dimensions.
        for j in range(len(terms)):
            d = donor[j]
            if j in wired_in or d.get("Type") != "SubArray" or not fields(d):
                continue
            de = ET.tostring(plain(lvheap.strip_label(fields(d)[0])))
            for i, net in wired_in.items():
                di, w = donor[i], typedef_inner(self.net_type[net])
                if (di.get("Type") == "Array" and fields(di) and w.get("Type") == "Array" and fields(w)
                        and ET.tostring(plain(lvheap.strip_label(fields(di)[0]))) == de):
                    r = copy.deepcopy(d)
                    r.remove(fields(r)[0])
                    r.append(copy.deepcopy(unlabel(fields(w)[0])))
                    new_types[j] = r
                    canon[j] = b"subarray of wired %d" % j
                    break
        # ARRAY SIZE of a 2D (or wider) array returns an ARRAY of sizes, one per dimension; the
        # donor sized a 1D array and returned one int32 - the Index Array behind it on vi.lib's
        # Native 3D Graph prep.vi was refused for an int32 array input (2026-10-22)
        if name == "Array Size":
            for i, net in wired_in.items():
                w = typedef_inner(self.net_type[net])
                if w.get("Type") == "Array" and len(w.findall("Dimension")) > 1:
                    for j in range(len(terms)):
                        if j not in wired_in and donor[j].get("Type") == "NumInt32":
                            new_types[j] = type_tree("array{int32}")
                            canon[j] = b"array size %d" % j
        # SPREADSHEET STRING TO ARRAY with `array type (2D Dbl)` UNWIRED returns LabVIEW's default,
        # a 2D double array - the terminal's own name says so. The donor (GPIB with VISA
        # functions.vi) wired a 1D double array, so its `array` came out 1D and a Build Array
        # appending the rows to a 2D shift register was refused as "different dimensions"
        # (the Read CSV cold build, 2026-10-27).
        if name == "Spreadsheet String To Array":
            at = by_name.get("array type (2D Dbl)")
            if at is not None and idx_of[id(at)] not in wired_in:
                g = canon[idx_of[id(at)]]
                arr2d = ET.Element("TypeDesc", {"Type": "Array", "Format": "inline"})
                for _ in range(2):
                    ET.SubElement(arr2d, "Dimension", {"Flags": "0x00FF", "FixedSize": "0xFFFFFF"})
                arr2d.append(type_tree("double"))
                for j in range(len(terms)):
                    if canon[j] == g and j not in wired_in:
                        new_types[j] = copy.deepcopy(arr2d)
                        canon[j] = b"spreadsheet default %d" % idx_of[id(at)]
        # ...and the other way round: a wired input that is the donor refnum's ELEMENT (Obtain
        # Queue's `element data type`) makes that refnum one of the wired type - t176's cluster
        # queue left Obtain Queue's `queue out` typed by its donor's {Message, Message Data}
        for i, net in list(wired_in.items()):
            # compared as type_sig - no labels, no indentation: Open/Create/Replace Datalog's
            # donor labels the `record type` input and the refnum's record alike (`datalog
            # record`) and indents the two differently, so a byte compare never matched -
            # `refnum out` stayed untyped and Write Datalog's refnum was refused (t204, 2026-11-08)
            di = type_sig(donor[i])
            for j in range(len(terms)):
                d = donor[j]
                if (j == i or j in wired_in or canon[i].startswith(b"error terminal") or d.get("Type") != "Refnum"
                        or d.get("RefType") not in REFNUM_CONTAINERS.values() or not fields(d)):
                    continue
                if type_sig(fields(d)[0]) == di:
                    r = copy.deepcopy(d)
                    r.remove(fields(r)[0])
                    r.insert(0, copy.deepcopy(unlabel(self.net_type[net])))
                    new_types[j] = r
                    canon[j] = b"queue of wired %d" % j
        # A polymorphic primitive ADAPTS: every terminal sharing a donor type (Add's x, y and
        # x+y) takes the coerced type of what is wired into that group - int32 + double makes
        # all three double. MEASURED on NI's Continuous Decimating.vi (Multiply, int32 into y):
        # a coerced input keeps the WIRED type on its terminal, and the terminal carries
        # objFlags bit 0x40000 - the coercion dot - with dsw 1024; the adapted type sits on
        # the other members. Typing the coerced terminal with the adapted type was BROKEN.
        joined = list(new_types)
        scalar_into_compound = set()
        for i in range(len(terms)):
            group = [j for j in range(len(terms)) if canon[j] == canon[i]]
            wired = [new_types[j] for j in group if j in wired_in]
            kinds = {w.get("Type") for w in wired}
            compound = [w for w in wired if w.get("Type") == "Cluster"]
            if (compound and kinds == {"Cluster"} and all(f.get("Type") in NUM_RANK for c in compound for f in fields(c))
                    and len({ET.tostring(unlabel(c)) for c in compound}) == 1):
                # clusters of numbers on every input (Multiply(cluster, cluster)): the result is
                # that cluster, element-wise
                joined[i] = unlabel(compound[0])
                continue
            if (len(compound) == 1 and kinds - {"Cluster"} and kinds - {"Cluster"} <= set(NUM_RANK)
                    and all(f.get("Type") in NUM_RANK for f in fields(compound[0]))):
                # a CLUSTER OF NUMBERS with a scalar: arithmetic works element-wise and the
                # result is the cluster - Divide(cluster{X,Y,Z}, Norm) in NI's find_angles_3d.vi
                # came out a single, and the Unbundle behind it was refused; the scalar gets no
                # coercion dot (2026-10-22)
                joined[i] = unlabel(compound[0])
                scalar_into_compound.update(j for j in group if j in wired_in and new_types[j].get("Type") != "Cluster")
                continue
            if len(kinds) > 1 and not kinds <= set(NUM_RANK):
                # Not one polymorphic group but terminals that merely SHARED a donor type: Build
                # Path cut from Create New Palette.vi has a path on all three, and with a STRING
                # wired into `name or relative path` NI's converter types that terminal String,
                # leaves `base path` and the output Path, and draws no coercion dot (measured
                # 2026-10-10 on its build of lvpdc_export.xml). Joining made all three String and
                # the VI loaded broken.
                continue
            if wired:
                joined[i] = numeric_join(wired)
        if name in self.ELEMENTWISE:
            # an ARITHMETIC primitive with a cluster of numbers on an input returns that cluster,
            # whatever the part's donor grouped together: Divide's donor had x and x/y in
            # different groups, so Divide(cluster, single) answered a single (find_angles_3d.vi)
            cl = [new_types[i] for i in wired_in if new_types[i].get("Type") == "Cluster"
                  and fields(new_types[i]) and all(f.get("Type") in NUM_RANK for f in fields(new_types[i]))]
            if cl:
                for j in range(len(terms)):
                    if j not in wired_in and donor[j].get("Type") in NUM_RANK and not canon[j].startswith(b"error terminal"):
                        joined[j] = unlabel(cl[0])
                scalar_into_compound.update(i for i in wired_in if new_types[i].get("Type") in NUM_RANK)
            # ...and an ARRAY of numbers with a scalar beside it returns the array: Multiply of a
            # double array and a double came out a double, and the Build Array concatenating it
            # was refused (Gaussian surface with offset model.vi)
            arr = [new_types[i] for i in wired_in if new_types[i].get("Type") == "Array"
                   and fields(new_types[i]) and fields(new_types[i])[0].get("Type") in NUM_RANK]
            if arr and not cl:
                elems = [unlabel(fields(a)[0]) for a in arr] + \
                        [new_types[i] for i in wired_in if new_types[i].get("Type") in NUM_RANK]
                out_t = copy.deepcopy(unlabel(arr[0]))
                out_t.remove(fields(out_t)[0])
                out_t.append(copy.deepcopy(numeric_join(elems)))
                for j in range(len(terms)):
                    if j not in wired_in and (donor[j].get("Type") in NUM_RANK or donor[j].get("Type") == "Array") \
                            and not canon[j].startswith(b"error terminal"):
                        joined[j] = out_t
                scalar_into_compound.update(i for i in wired_in if new_types[i].get("Type") in NUM_RANK)
        if name in self.CONVERT_TO:
            # a numeric CONVERSION of a cluster of numbers converts each field: To Double
            # Precision Float on the Caption Font Size cluster of make_axes_caption.vi is that
            # cluster with double fields, not a double
            cl = [new_types[i] for i in wired_in if new_types[i].get("Type") == "Cluster"
                  and fields(new_types[i]) and all(f.get("Type") in NUM_RANK for f in fields(new_types[i]))]
            if cl:
                conv = copy.deepcopy(unlabel(cl[0]))
                for f in fields(conv):
                    f.set("Type", self.CONVERT_TO[name])
                for j in range(len(terms)):
                    if j not in wired_in and donor[j].get("Type") in NUM_RANK:
                        joined[j] = conv
            else:
                # a SCALAR or an ARRAY of numbers converts likewise, whatever the donor converted:
                # To Long Integer cut from an array conversion answered an int32 ARRAY for a double
                # (interpolate_color.vi), and the Index Array behind it was refused
                num = [new_types[i] for i in wired_in if new_types[i].get("Type") in NUM_RANK or (
                    new_types[i].get("Type") == "Array" and fields(new_types[i])
                    and fields(new_types[i])[0].get("Type") in NUM_RANK)]
                if num:
                    conv = copy.deepcopy(unlabel(num[0]))
                    leaf = conv if conv.get("Type") in NUM_RANK else fields(conv)[0]
                    leaf.set("Type", self.CONVERT_TO[name])
                    for j in range(len(terms)):
                        if j not in wired_in and (donor[j].get("Type") in NUM_RANK or donor[j].get("Type") == "Array") \
                                and not canon[j].startswith(b"error terminal"):
                            joined[j] = conv
        for i, t in enumerate(terms):
            if i in scalar_into_compound:
                continue
            if i in wired_in and ET.tostring(joined[i]) != ET.tostring(new_types[i]):
                coercion_dot(t)
            elif i not in wired_in:
                new_types[i] = joined[i]
        # A fixed enum keeps its own type wired or not; anything but the same items (a plain U16,
        # another enum) wears a coercion dot, as on a node LabVIEW placed (issue #223)
        for i, ft in fixed.items():
            if i in wired_in and enum_sig(new_types[i]) != enum_sig(ft):
                coercion_dot(terms[i])
            new_types[i] = ft
        # An OUTPUT of another donor type follows the input's ARRAY SHAPE: Not A Number/Path/
        # Refnum? cut from a matrix example answers an array of booleans, and with a scalar wired
        # in LabVIEW answers one boolean. The output keeps its element type and loses (or gains)
        # as many array levels as the wired input differs from the donor's.
        def depth(x):
            n = 0
            while x is not None and x.get("Type") in ("Array", "TypeDef"):
                if x.get("Type") == "Array":
                    n += len(x.findall("Dimension"))
                kids = fields(x)
                x = kids[0] if kids else None
            return n

        def reshape(x, k):
            if k < 0:
                left = -k
                while left > 0:
                    if x.get("Type") != "Array" or len(x.findall("Dimension")) > left:
                        return None
                    left -= len(x.findall("Dimension"))
                    x = copy.deepcopy(elem_of(x))
                x.attrib.pop("Label", None)
                return x
            a = ET.Element("TypeDesc", {"Type": "Array", "Format": "inline"})
            for _ in range(k):
                ET.SubElement(a, "Dimension", {"Flags": "0x00FF", "FixedSize": "0xFFFFFF"})
            a.append(copy.deepcopy(x))
            return a
        deltas = {depth(new_types[i]) - depth(donor[i]) for i in wired_in}
        if name in self.STRING_TO_NUMBER and "string" in by_name and idx_of[id(by_name["string"])] in wired_in:
            # only the STRING sets the shape: an array of strings converts element-wise, and the
            # scalar `default` beside it does not hold the node scalar - NI's Stacked Bar Waveform
            # Graph.vi wires a 2D string array and a double default, and the composed `number`
            # stayed a scalar (two For Loops with no N, 2026-11-06)
            s = idx_of[id(by_name["string"])]
            deltas = {depth(new_types[s]) - depth(donor[s])}
        # A QUEUE's (notifier's, user event's) element is carried WHOLE: an array element does not
        # put the primitive in array mode. Obtain Queue of array{string} made `queue out`,
        # `created new?` and `error out` arrays, the Enqueue behind it followed through its wires,
        # and LabVIEW died on LOAD - `DAbort 0x87FB5957: I expected a container refnum here!`,
        # proptyp3.cpp(970) - three times in the ATM cold build of 2026-11-01 (tests/t186).
        carries_container = any(d.get("Type") == "Refnum" and d.get("RefType") in REFNUM_CONTAINERS.values()
                                for d in donor)
        if len(deltas) == 1 and 0 not in deltas and name not in self.WHOLE_VALUE and not carries_container:
            k = deltas.pop()
            donor_in_depth = {depth(donor[i]) for i in wired_in}
            for j, t in enumerate(terms):
                out = int(t.find("dco").findtext("objFlags") or 0) & 1
                same_group = any(canon[j] == canon[i] for i in wired_in)
                # an ERROR output is one cluster whatever shape went in: Close Reference on an
                # array of references reports one error, and the shape rule made it an array -
                # four NI exports in the AIXML cache, caught by the type guard (2026-11-01)
                if canon[j].startswith(b"error terminal"):
                    continue
                # a string conversion's `number` shares the donor type of `default`, and still
                # takes the string's shape
                if name in self.STRING_TO_NUMBER:
                    same_group = False
                if out and not same_group and j not in wired_in and depth(donor[j]) in donor_in_depth:
                    r = reshape(new_types[j], k)
                    if r is not None:
                        new_types[j] = r
        if name == "Create User Event" and "user event" in by_name:
            # its output is a UserEvent refnum around the datatype, NAMED by the datatype's label:
            # `Tick` in LabVIEW's own save of the user-event skeleton, and the event frame's
            # selector `<Tick>: User Event` must agree with it
            net = dict(ins).get("user event datatype")
            lab = self._source_label(net) if net else None
            dt = self.net_type.get(net) if net else None
            if dt is None or not lab:
                raise Unsupported("Create User Event %s: the datatype needs a LABELLED source - the label "
                                  "names the event" % el.get("uid"))
            u = ET.Element("TypeDesc", {"Type": "Refnum", "RefType": "UserEvent", "Format": "inline", "Label": lab})
            inner = copy.deepcopy(dt)
            inner.set("Label", lab)
            u.append(inner)
            new_types[idx_of[id(by_name["user event"])]] = u
        if name == "Read from Text File" and (el.get("readLines") or "").lower() == "true" \
                and dict(ins).get("count") and "text" in by_name:
            # reading LINES with `count` wired answers an ARRAY of strings - NI's build of the
            # same probe types `text` Array{String}. With count unwired it stays one string
            # (CLAUDE.md, "A mode attribute can change a node's output type")
            a = ET.Element("TypeDesc", {"Type": "Array", "Format": "inline"})
            ET.SubElement(a, "Dimension", {"Flags": "0x00FF", "FixedSize": "0xFFFFFF"})
            ET.SubElement(a, "TypeDesc", {"Type": "String", "Prop1": "0xFFFFFFFF", "Format": "inline"})
            new_types[idx_of[id(by_name["text"])]] = a
        if name == "Array To Cluster":
            # NI's converter takes the terminal names in any case (`array`/`cluster` in its
            # exports), so the lookup does too
            out_term = next(t for t in terms if int(t.find("dco").findtext("objFlags") or 0) & 1)
            arr_net = next((n for k, n in ins if k.lower() == "array"), None)
            new_types[idx_of[id(out_term)]] = self._array_to_cluster_type(el, arr_net)
        if name == "Cluster To Array":
            out_term = next(t for t in terms if int(t.find("dco").findtext("objFlags") or 0) & 1)
            cl_net = next((n for k, n in ins if k.lower() == "cluster"), None)
            new_types[idx_of[id(out_term)]] = self._cluster_to_array_type(el, cl_net)
        # A Network Stream's DATA TYPE travels with its endpoint: the parts carry their donor's
        # (the Host example's, which reads waveform arrays), and LabVIEW re-derives the refnum
        # from `data type` on load - but a node AFTER Read Single Element needs `data out` typed
        # at compose time: the Target example's Unbundle By Name met the donor's array (issue
        # #96, 2026-10-21). So the type wired into Create ... Endpoint follows the endpoint
        # wire through Write/Read/Flush and a tag property node, and types `data out`.
        stream_types = self.__dict__.setdefault("stream_types", {})
        insd, outsd = dict(ins), dict(outs)
        if name in ("Create Network Stream Writer Endpoint", "Create Network Stream Reader Endpoint"):
            st = self.net_type.get(insd.get("data type")) if insd.get("data type") else None
            for o in ("writer endpoint", "reader endpoint"):
                if st is not None and outsd.get(o):
                    stream_types[outsd[o]] = st
        elif name in ("Read Single Element from Stream", "Write Single Element to Stream", "Flush Stream"):
            st = self._stream_type(insd.get("endpoint in"))
            if st is not None:
                if outsd.get("endpoint out"):
                    stream_types[outsd["endpoint out"]] = st
                if name == "Read Single Element from Stream" and "data out" in by_name:
                    new_types[idx_of[id(by_name["data out"])]] = plain(lvheap.strip_label(copy.deepcopy(st)))
        self._guard_terminal_types(el, name, terms, by_name, donor, new_types, canon)
        for tname, net in outs:
            if net:
                self.net_type[net] = new_types[idx_of[id(by_name[tname])]]
        term_types = list(new_types)
        if name in self.WHOLE_VALUE:
            # the wired input carries its SOURCE's label, which these write into their result:
            # NI's converter's build of lvai_run_and_read.xml flattens `error out` as
            # <Cluster><Name>error out</Name>..., the composed one as <Name></Name> (2026-10-10).
            # LabVIEW reads the name off the wire's SOURCE end - a fresh copy with only this
            # input labelled still wrote <Name></Name> - so a primitive output feeding one is
            # labelled too, as NI's build labels every primitive terminal.
            for i, net in wired_in.items():
                lab = self._source_label(net)
                if lab:
                    term_types[i] = copy.deepcopy(new_types[i])
                    term_types[i].set("Label", lab)
                    self._label_primitive_source(net, lab)
        lvheap.set_typeids(prim, [self.heap_tid(term_types[i]) for i in range(len(terms))])
        for i, t in enumerate(terms):
            if int(t.find("dco").findtext("objFlags") or 0) & 1 and donor_types[i].get("Label"):
                # an output's label is the terminal's own (`error out`), read by _source_label
                self.term_label[t.get("uid")] = donor_types[i].get("Label")
        for tname, t in by_name.items():
            self.ends[(el.get("uid"), tname)] = (t.get("uid"), diag)
        diag.nodes.append(prim)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": prim.get("uid")}))
        diag.placed.append((prim, el))
        self.report.append("Node %r = primResID %s <- %s" % (name, rid, src))

    @staticmethod
    def _type_kind(t):
        """`Refnum(Queue)`, `Array`, `Cluster`, ... - what a guard compares, not the full type."""
        t = typedef_inner(t)
        return t.get("Type", "?") + ("(%s)" % t.get("RefType") if t.get("RefType") else "")

    def _guard_terminal_types(self, el, name, terms, by_name, donor, new_types, canon):
        """THE TYPE GUARD: the last look at a primitive's terminal types before they reach the file.

        The retyping above adapts a donor's terminals to what is wired, and a wrong adaptation is
        not a broken VI - LabVIEW can DIE loading it. Obtain Queue of an array{string} came out
        with `queue out`, `created new?` and `error out` as arrays, and LabVIEW aborted on load
        with `I expected a container refnum here!` (proptyp3.cpp, the ATM cold build of
        2026-11-01, three crashes) - while NI's converter built the same document clean. What
        the guard holds is what no adaptation may change, measured on NI's build of it:
          - a terminal the donor types as a QUEUE, NOTIFIER or USER EVENT refnum stays exactly
            that kind of refnum - an element type may change inside it, its kind may not. A
            breach is REFUSED by name: a refusal costs a fallback to the grpc backend, a crash
            costs LabVIEW and whatever else was open in it.
          - an ERROR OUTPUT stays an error cluster. A breach is only REPORTED: Close Reference on
            an array came out with an array `error out` (four cached NI exports), and LabVIEW
            loaded that VI executable anyway - it re-derives the type - so refusing it would turn
            a document LabVIEW accepts into a failure."""
        names = {id(t): n for n, t in by_name.items() if not n.startswith("?parm")}
        for j, t in enumerate(terms):
            d, n = typedef_inner(donor[j]), typedef_inner(new_types[j])
            tname = names.get(id(t), "terminal %d" % j)
            if d.get("Type") == "Refnum" and d.get("RefType") in REFNUM_CONTAINERS.values():
                if n.get("Type") != "Refnum" or n.get("RefType") != d.get("RefType"):
                    raise Unsupported(
                        "type guard: %s %s `%s` would be written as %s where the primitive carries a %s "
                        "refnum - refused, because LabVIEW dies loading such a VI ('I expected a "
                        "container refnum here!'). Convert this document with backend grpc."
                        % (name, el.get("uid"), tname, self._type_kind(n), d.get("RefType")))
            out = int(t.find("dco").findtext("objFlags") or 0) & 1
            if out and canon[j].startswith(b"error terminal") and d.get("Type") == "Cluster" \
                    and n.get("Type") != "Cluster":
                self.report.append(
                    "type guard WARNING: %s %s `%s` written as %s where it is an error cluster - "
                    "an adaptation went wrong; LabVIEW has re-derived such a type on load"
                    % (name, el.get("uid"), tname, self._type_kind(n)))

    STREAM_PASS = {"Read Single Element from Stream": ("endpoint in", "endpoint out"),
                   "Write Single Element to Stream": ("endpoint in", "endpoint out"),
                   "Flush Stream": ("endpoint in", "endpoint out")}

    def _stream_type(self, net, depth=0):
        """The data type of the Network Stream whose endpoint travels on `net`, followed BACK
        through the AIXML - shift registers, tunnels, stream nodes, a tag property node - to the
        `data type` wired into its Create ... Endpoint. Read off the document, not off what is
        composed so far: the Target example's Read sits in a loop and its endpoint arrives
        through a shift register (`<Left inputs="value:82.reader endpoint">`). None when unknown."""
        st = self.__dict__.get("stream_types", {}).get(net)
        if st is not None or not net or depth > 20:
            return st
        for e in self._by_uid.values():
            if e.tag in ("Left", "Right", "Tunnel"):
                srcs, sinks = self.endpoints(e)
                if any(n == net for n, _ in srcs):
                    for n, _ in sinks:
                        r = self._stream_type(n, depth + 1)
                        if r is not None:
                            return r
            elif e.tag == "Node":
                nm = unescape(e.get("_name") or "")
                outs = dict(pairs(e.get("outputs")))
                ins = dict(pairs(e.get("inputs")))
                if nm in ("Create Network Stream Writer Endpoint", "Create Network Stream Reader Endpoint") \
                        and net in (outs.get("writer endpoint"), outs.get("reader endpoint")) and ins.get("data type"):
                    return self.net_type.get(ins["data type"]) or self._constant_type(ins["data type"])
                if nm in self.STREAM_PASS and outs.get(self.STREAM_PASS[nm][1]) == net:
                    return self._stream_type(ins.get(self.STREAM_PASS[nm][0]), depth + 1)
                if nm == "Property Node" and (e.get("type") or "").startswith("{GenClassTag."):
                    errs = ("error in (no error)", "error in", "error out")
                    fields_ = {unescape(f).partition("+")[2] for f in split_top(e.get("fields") or "") if f}
                    if any(n == net and t not in errs and t not in fields_ for t, n in pairs(e.get("outputs"))):
                        ref = next((n for t, n in pairs(e.get("inputs")) if t not in errs and t not in fields_), None)
                        return self._stream_type(ref, depth + 1)
        return None

    def _constant_type(self, net):
        """The declared type of the Constant or Control driving `net`, from its AIXML `type`."""
        for e in self._by_uid.values():
            if e.tag in ("Constant", "Control") and any(n == net for _, n in pairs(e.get("outputs"))):
                try:
                    return type_tree(e.get("type"))
                except Exception:
                    return None
        return None

    # A primitive that takes its input WHOLE: its output does not follow the input's array shape
    # (Flatten To XML's `xml string` stays one string for an array in - the shape rule above made
    # it an array, measured 2026-10-10 on lvai_run_and_read.xml), and the input's LABEL is data
    # it writes out. Flatten To XML is the measured one; the other two flatten the same way.
    WHOLE_VALUE = {"Flatten To XML", "Flatten To String", "To Variant"}
    # string-to-number conversions: element-wise over an array of strings
    STRING_TO_NUMBER = {"Decimal String To Number", "Hexadecimal String To Number",
                        "Octal String To Number", "Fract/Exp String To Number", "Engineering String To Number"}
    # arithmetic that works element-wise on a cluster of numbers
    ELEMENTWISE = {"Add", "Subtract", "Multiply", "Divide", "Increment", "Decrement", "Negate",
                   "Absolute Value", "Square Root", "Square", "Reciprocal", "Round To Nearest"}
    CONVERT_TO = {"To Double Precision Float": "NumFloat64", "To Single Precision Float": "NumFloat32",
                  "To Extended Precision Float": "NumFloatExt", "To Quad Integer": "NumInt64",
                  "To Long Integer": "NumInt32", "To Word Integer": "NumInt16", "To Byte Integer": "NumInt8",
                  "To Unsigned Quad Integer": "NumUInt64", "To Unsigned Long Integer": "NumUInt32",
                  "To Unsigned Word Integer": "NumUInt16", "To Unsigned Byte Integer": "NumUInt8"}

    def _label_primitive_source(self, net, label):
        """Give the PRIMITIVE output driving `net` its own label on its type (see WHOLE_VALUE)."""
        for e in self._by_uid.values():
            for n, key in self.endpoints(e)[0]:
                if n != net or e.tag == "Control":
                    continue
                end = self.ends.get(key)
                if end is None or end[0] not in self.term_label or net not in self.net_type:
                    return
                term = next((x for x in end[1].el.iter() if x.get("uid") == end[0]), None)
                td = term.find("dco/typeDesc") if term is not None else None
                if td is not None:
                    labelled = copy.deepcopy(self.net_type[net])
                    labelled.set("Label", label)
                    td.text = "TypeID(%d)" % self.heap_tid(labelled)
                return

    def _source_label(self, net):
        """The label of the terminal that drives `net`: a control's name, a primitive output's own
        label, or the label on the source terminal's type. None when there is none."""
        for e in self._by_uid.values():
            srcs, _ = self.endpoints(e)
            for n, key in srcs:
                if n != net:
                    continue
                if e.tag in ("Control", "Constant"):
                    # (a constant's label names a user event: `<Constant _name="Tick">`)
                    return unescape(e.get("_name") or "") or None
                end = self.ends.get(key)
                if end is None:
                    return None
                tuid, diag = end
                if tuid in self.term_label:
                    return self.term_label[tuid]
                term = next((x for x in diag.el.iter() if x.get("uid") == tuid), None)
                td = term.find("dco/typeDesc") if term is not None else None
                m = lvheap.TYPEID_RE.fullmatch((td.text or "").strip()) if td is not None else None
                if m is None:
                    return None
                cons = int(m.group(1)) + INDEX_SHIFT - 1
                if not 0 < cons <= len(self.types.toplevel) or self.types.toplevel[cons - 1] is None:
                    return None
                return self.types.flat[self.types.toplevel[cons - 1]].get("Label")
        return None

    # ---- VI Server: property and invoke nodes ------------------------------------------------
    def _vi_server_table(self):
        t = getattr(self, "_vist", None)
        if t is None:
            path = os.path.join(self.parts.d, "vi-server-props.json")
            t = json.load(open(path, encoding="utf-8")) if os.path.exists(path) else {"classes": {}, "props": {}, "methods": {}}
            self._vist = t
        return t

    @staticmethod
    def _tag_reference_names(el):
        """NI's export names a TAG refnum node's reference terminals after the refnum wired into
        it - `writer name`/`writer name`, `System Session`/`System Session out`, `task out`/`task
        out` (every GenClassTag node in the cached exports) - where a VI Server node says
        `reference`/`reference out`. So on such a node the one input that is not the error
        cluster IS the reference, and an output that is neither a field nor `error out` is its
        `reference out`; both are renamed here so the rest composes as for any class."""
        fields_ = {unescape(f).partition("+")[2] for f in split_top(el.get("fields") or "") if f}
        for attr, err, role in (("inputs", ("error in (no error)", "error in"), "reference"),
                                ("outputs", ("error out",), "reference out")):
            items = []
            for item in (el.get(attr) or "").split(","):
                if not item:
                    continue
                term, _, net = item.rpartition(":")
                name = unescape(term)
                if name not in err and name not in fields_ and name != role:
                    term = role
                items.append("%s:%s" % (term, net))
            if items:
                el.set(attr, ",".join(items))

    @staticmethod
    def _vi_server_class(el):
        m = re.fullmatch(r"\{(LV\.[A-Za-z0-9]+|GenClassTag\.[^.{}]+\.[^{}]+|IVI\.[^.{}]+|Visa\.[^{}]+"
                         r"|GenClass\.[^.{}]+\.[^{}]+)\}", (el.get("type") or "").strip())
        if not m:
            raise Unsupported("%s %s: class %r is not composable yet" % (el.get("_name"), el.get("uid"), el.get("type")))
        return m.group(1)

    def _nested_property_row(self, cls, name):
        """`Label.Text`: the row for each level, the next level's class read off the previous
        level's data type - Label returns a refnum with CtlFlags 0x0005, which refnum-classes.tsv
        names LV.Text. None when any level is unknown or does not return an object."""
        refnum_type("LV.VI", plain_class=True)          # loads _REF_CLASSES
        by_flags = {}
        for c, (flags, _) in _REF_CLASSES.items():
            by_flags.setdefault(flags.upper(), c)
        owner, levels = cls, []
        parts_ = name.split(".")
        for i, part in enumerate(parts_):
            row = self._property_row(owner, part)
            if row is None:
                return None
            levels.append(dict(row, _name=part))
            if i < len(parts_) - 1:
                t = ET.fromstring(row["type"])
                if t.get("Type") != "Refnum" or t.get("RefType") != "LVObjCtl":
                    return None
                owner = by_flags.get((t.get("CtlFlags") or "").upper())
                if owner is None:
                    return None
        # the terminal's type is labelled with the WHOLE path, "Label.Text" - as NI's build of the
        # same node labels it - not with the last level's name alone
        return dict(levels[-1], levels=levels,
                    label=".".join(lvl.get("label") or lvl["_name"] for lvl in levels))

    def _property_row(self, cls, name):
        """The table row for property `name` on class `cls` - harvested off NI's VIs and probes
        (vi-server-props.json). A property seen only on OTHER classes is taken over when every
        class it was seen on agrees on its code (Visible is 104013824 on Array, Boolean, String
        ... - an inherited property keeps its code) AND LabVIEW's catalogue lists it for `cls`
        (docs/vi-server-properties.tsv lists inherited properties per class). Value and Disabled
        carry different codes per class (String 104093696, Path 104032256; Disabled and
        DisabledEnum) and are therefore never borrowed."""
        table = self._vi_server_table()["props"]
        row = table.get(cls, {}).get(name)
        if row is not None:
            return row
        # the SAME property under its other name: a class's row may be tabled under the short
        # name its node shows (`Val(Sgnl)`) where AIXML writes the long one (`Value (Signaling)`)
        # - LV.Boolean had only the short one, and the ATM build's producer could not wake itself
        # (2026-10-11). Two names are one property where some class tables both with one code.
        for alias in self._property_aliases().get(name, ()):
            row = table.get(cls, {}).get(alias)
            if row is not None:
                return row
        # the nearest ANCESTOR's row: a subclass inherits its parent's property with its code.
        # LV.XYGraph has no harvested Label, and the borrowing below refuses it because Label is
        # tabled with more than one type across the classes - so an XY graph's `Label.Text` did
        # not compose while the waveform graph's did (2026-11-20). The parent map is LabVIEW's own
        # (class id -> parent id, vi-server-classes.tsv, as control_events() carries it).
        control_events()
        parents = (_CONTROL_EVENTS or {}).get("parents", {})
        line, c = [cls], cls
        # Value and Disabled are redeclared per class with their own code (see above): never inherited
        while name not in ("Value", "Value (Signaling)", "Disabled") and c in parents and parents[c] not in line:
            c = parents[c]
            line.append(c)
            row = table.get(c, {}).get(name)
            if row is not None and (cls, name) in self._catalogue():
                return dict(row, declaredBy=cls)
        seen = [other[name] for other in table.values() if name in other]
        if not seen or len({r["code"] for r in seen}) != 1 or len({r["type"] for r in seen}) != 1:
            return None
        if (cls, name) not in self._catalogue():
            return None
        return dict(seen[0], declaredBy=cls)

    def _property_aliases(self):
        """name -> the other names one class tables the same property under (same code, same
        label): `Value (Signaling)` <-> `Val(Sgnl)`, read off the classes that carry both."""
        al = getattr(self, "_prop_aliases", None)
        if al is None:
            al = {}
            for props in self._vi_server_table()["props"].values():
                by = {}
                for n, r in props.items():
                    by.setdefault((r.get("code"), r.get("label")), []).append(n)
                for names in by.values():
                    for a in names:
                        for b in names:
                            if a != b:
                                al.setdefault(a, set()).add(b)
            # and the pairs no class tables both of: a property only LabVIEW's own VIs use, under
            # the short name their node shows (`UpdtWhileTyping`), where AIXML writes the long one
            # (`Update While Typing?`) - parts/property-names.json, each pair measured by its code
            p = os.path.join(OWN_PARTS, "property-names.json")
            if os.path.exists(p):
                for long_, r in json.load(open(p, encoding="utf-8")).items():
                    if isinstance(r, dict) and r.get("short"):
                        al.setdefault(long_, set()).add(r["short"])
                        al.setdefault(r["short"], set()).add(long_)
            self._prop_aliases = al
        return al

    def _method_by_row_label(self, cls, label):
        """The harvested method of `cls` whose part labels its FIRST row `label`, when exactly one
        does. Reads the part files only; nothing is instantiated."""
        import harvest_parts
        hits = []
        for k in self._vi_server_table().get("methods", {}).get(cls, {}):
            try:
                got = self.parts.get("invoke/%s/%s" % (cls, harvest_parts.meth_key(k)))
            except Unsupported:
                continue
            if got is None:
                continue
            heap, types, _ = got
            tel = lvheap.typeid_elements(heap)
            for t in heap.find("termList"):
                d = t.find("dco")
                if d is not None and d.get("class") == "invokeItem":
                    e = d.find("typeDesc")
                    i = next((n for n, x in enumerate(tel) if x is e), None)
                    if i is not None and types[i].get("Label") == label:
                        hits.append(k)
                    break
        return hits[0] if len(hits) == 1 else None

    def _wired_subclass(self, cls, el):
        """The class of the plain class refnum wired into `reference`, when it is a SUBCLASS of
        `cls` - judged from the catalogue, where a subclass lists every property of its parent
        (inherited ones included). None otherwise."""
        net = dict(pairs(el.get("inputs"))).get("reference")
        wired = self.net_type.get(net) if net else None
        if wired is None or wired.get("Type") != "Refnum" or wired.get("RefType") != "LVObjCtl" or fields(wired):
            return None
        refnum_type("LV.VI", plain_class=True)          # loads _REF_CLASSES
        flags = (wired.get("CtlFlags") or "").upper()
        sub = next((c for c, (f, _) in _REF_CLASSES.items() if f.upper() == flags), None)
        if sub is None or sub == cls:
            return None
        cat = self._catalogue()
        mine = {p for c, p in cat if c == cls}
        theirs = {p for c, p in cat if c == sub}
        return sub if mine and mine <= theirs else None

    # The VI Server class of a front-panel object composed from a PLAIN part. A slide, a tree, a
    # tab control the reader does not recognise as such (no style, no fpclass) arrives as its data
    # type and is composed as one of these.
    PLAIN_FP_CLASS = {"stdNum": "LV.Digital", "stdBool": "LV.Boolean", "stdString": "LV.String",
                      "stdPath": "LV.Path", "stdClust": "LV.Cluster", "indArr": "LV.Array",
                      "stdComboBox": "LV.ComboBox"}

    def _static_ref_element(self, el):
        """The control whose STATIC reference (a VI Server Reference node) is wired straight into
        this node's `reference` input, or None. Such a reference is of the class the control is
        COMPOSED as, so a plain-composed control fails a member of its original class exactly as
        a node bound by `link=` does - NI's Nonlinear Spring Constant fit.vi reads {LV.Slide}
        Scale.Range of a slide the reader exports as a plain double: `Invalid dotted property`
        (2026-11-06)."""
        net = dict(pairs(el.get("inputs"))).get("reference")
        src = getattr(self, "_by_uid", {}).get(net.split(".", 1)[0]) if net else None
        if src is None or src.tag != "Node" or unescape(src.get("_name") or "") != "VI Server Reference":
            return None
        element = src.get("element")
        return unescape(element) if element else None

    def _refuse_foreign_members(self, link, members, kind, uid):
        """Refuse a node bound by `link=` to a control composed as a PLAIN object when one of its
        properties (kind 'property') or methods ('method') is not that object's - LabVIEW loads such
        a node as `Invalid property` / `Invalid method` / `Invalid dotted property`. Measured
        2026-11-06: NI's Vertical Fill Slide.vi writes {LV.Slide} Fill Color to an indicator the
        reader exports as a plain double (no style), and LV.Digital has no Fill Color; the trees of
        the Tree examples and the PID examples' slides the same way. Judged from LabVIEW's catalogue
        (docs/vi-server-*.tsv list inherited members per class), so a member the plain class has
        passes whatever class the node names."""
        info = getattr(self, "fp_info", {}).get(link)
        ddo = info[2].find("ddo") if info is not None else None
        plain = self.PLAIN_FP_CLASS.get(ddo.get("class")) if ddo is not None else None
        if plain is None and ddo is not None and ddo.get("class") == "stdRing":
            # an enum or ring part: a TAB CONTROL arrives as its enum (NI's Programmatically
            # Manipulate a Tab Control.vi reads `Pages`, which LV.Enum has not - `Invalid
            # property`, 2026-11-06)
            plain = "LV.Enum" if is_enum(info[1]) else "LV.Ring"
        if plain is None:
            return
        have = {m for c, m in (self._catalogue() if kind == "property" else self._method_catalogue()) if c == plain}
        if not have:
            return
        top = (lambda m: m.split(".")[0].split(":")[0]) if kind == "property" else (lambda m: m)
        missing = [m for m in members if top(m) not in have and m not in have]
        if missing:
            raise Unsupported("%s %s: bound to %r, which is composed as a plain %s (the export names no "
                              "style or class for it), and %s has no %s %s"
                              % ("Property Node" if kind == "property" else "Invoke Node", uid, link,
                                 plain, plain, kind, ", ".join(repr(m) for m in missing)))

    def _method_catalogue(self):
        cat = getattr(self, "_mcat", None)
        if cat is None:
            cat = set()
            with open(os.path.join(DOCS, "vi-server-methods.tsv"), encoding="utf-8") as f:
                for line in f:
                    row = line.rstrip("\r\n").split("\t")
                    m = re.fullmatch(r"\{(LV\.[A-Za-z0-9]+)\}", row[0]) if row else None
                    if m and len(row) > 1:
                        cat.add((m.group(1), row[1]))
            self._mcat = cat
        return cat

    def _catalogue(self):
        cat = getattr(self, "_cat", None)
        if cat is None:
            cat = set()
            with open(os.path.join(DOCS, "vi-server-properties.tsv"), encoding="utf-8") as f:
                for line in f:
                    row = line.rstrip("\r\n").split("\t")
                    m = re.fullmatch(r"\{(LV\.[A-Za-z0-9]+)\}", row[0]) if row else None
                    if m and len(row) > 1:
                        cat.add((m.group(1), row[1]))
            self._cat = cat
        return cat

    def _nearest_property(self, cls, name):
        """The known property name `name` most likely meant, for a refusal's text, or None. The
        refusal named none, so `read+ClassName` cost a round trip where lvai_check_aixml had already
        said `Class Name` (session-7 report M9, 2026-11-03). Spaces, colons, dots and case are
        ignored first - that is the usual slip - then difflib over the class's own names."""
        import difflib
        table = self._vi_server_table()["props"]
        own = set(table.get(cls, {})) | {n for c, n in self._catalogue() if c == cls}
        every = own | {n for props in table.values() for n in props}
        squash = lambda s: re.sub(r"[\s:._?]", "", s).lower()
        for pool in (own, every):
            same = sorted(n for n in pool if squash(n) == squash(name))
            if same:
                return same[0]
        close = difflib.get_close_matches(name, sorted(own), n=1, cutoff=0.75)
        return close[0] if close else None

    def _hgrow_terms(self, node):
        """The four fixed terminals of a property/invoke node by role: their DCO objFlags are
        0x10000 reference, 0x40001 reference out, 0x20000 error in, 0x80001 error out."""
        roles = {0x10000: "reference", 0x40001: "reference out", 0x20000: "error in (no error)", 0x80001: "error out"}
        out = {}
        for t in node.find("termList"):
            d = t.find("dco")
            if d is not None and d.get("class") == "hGrowCItem":
                r = roles.get(int(d.findtext("objFlags") or 0))
                if r:
                    out[r] = t
        return out

    # names LabVIEW shows as a setting and no Property Node offers - refused with the route that
    # works, not as "not in the harvested table", which reads as a gap a harvest could close
    # (issue #237: no item in LabVIEW 2026's Property Node, scripting shown, 2026-12-14)
    NOT_VI_SERVER_PROPERTIES = {
        "Use Default if Unwired": "it is the right-click setting on an output tunnel, objFlags "
        "0x200000 on its selTun, which scripts/pylv-set-use-default.py sets in the file; for a VI "
        "LabVIEW holds open, give each frame a value ({LV.Terminal} Create Constant)",
    }

    def add_property_node(self, el):
        """A Property Node on a VI Server class (type="{LV.VI}"), composed from one harvested
        propNode: the four fixed terminals (reference, reference out, error in, error out) are
        kept and retyped with the class's refnum, then one propItem terminal per field, 16 px
        rows from y=18, each carrying a propItemInfo with the property's NAME, CODE, the data
        type twice (typeDesc labelled with the short name, dataTypeDesc bare) and the declaring
        class as VoidBlock{refnum} (omidTypeDesc) - measured on an AIXML-generated probe."""
        self.check_attrs(el, ("fields", "type", "link"))
        cls = self._vi_server_class(el)
        # an IVI session is a class named by its refnum too, and composed the same way
        tag = cls.startswith(("GenClassTag.", "IVI.", "Visa.", "GenClass."))
        session = cls.startswith(("Visa.", "GenClass."))
        if tag:
            self._tag_reference_names(el)
        table = self._vi_server_table()
        crow = table["classes"].get(cls)
        if crow is None:
            raise Unsupported("Property Node %s: no property node on %s harvested yet" % (el.get("uid"), cls))
        link = unescape(el.get("link") or "")
        linked = None
        if link:
            # an IMPLICIT node, bound to a front-panel object by name: it names that object's
            # ddo, carries a label with its name and hides its reference terminals
            # a control, a sub panel or a PANE by its label (NI writes link="Pane")
            linked = linked_uid = self._implicit_target(link)
            if linked is None:
                raise Unsupported("Property Node %s: no control %r to link to" % (el.get("uid"), link))
        fields_ = [unescape(f) for f in split_top(el.get("fields") or "") if f]
        if link:
            self._refuse_foreign_members(link, [f.partition("+")[2] for f in fields_], "property", el.get("uid"))
        elif self._static_ref_element(el) is not None:
            self._refuse_foreign_members(self._static_ref_element(el), [f.partition("+")[2] for f in fields_],
                                         "property", el.get("uid"))

        def rows_for(c):
            out = []
            for f in fields_:
                mode, _, name = f.partition("+")
                if mode not in ("read", "write") or not name:
                    raise Unsupported("Property Node %s: field %r is not read+/write+" % (el.get("uid"), f))
                row = self._property_row(c, name)
                if row is None and "." in name:
                    row = self._nested_property_row(c, name)
                if row is None:
                    return None, name
                if 'Nested="True"' in (row.get("type") or "") and any(
                        n.get("Nested") == "True" and any(x.tag == "TypeDesc" and x.get("TypeID") is not None for x in n)
                        for n in ET.fromstring(row["type"]).iter("TypeDesc")):
                    # the table's type still names its DONOR's type ids inside a typedef (three
                    # rows repair_nested_types.py could not verify against their donor)
                    raise Unsupported("Property Node %s: the table's type for %r of %s carries its "
                                      "donor's type ids - not composable" % (el.get("uid"), name, c))
                out.append((mode, name, row))
            return out, None

        items, missing = rows_for(cls)
        if items is None:
            # NI's converter types the node by the MORE SPECIFIC class wired into it: lvbd_graft_
            # rewire.xml asks {LV.Terminal} for `Diagram` on what Control.Terminal returned, and
            # NI's build is a CtrlTerm node (LV.ControlTerminal, 0x400B) whose `Diagram` is
            # 104112130 - measured 2026-10-10. Taken only where the declared class would be
            # refused, so nothing that composed before changes.
            sub = self._wired_subclass(cls, el)
            if sub is not None and table["classes"].get(sub) is not None:
                items_sub, _ = rows_for(sub)
                if items_sub is not None:
                    cls, items, crow = sub, items_sub, table["classes"][sub]
        if items is None and missing in self.NOT_VI_SERVER_PROPERTIES:
            raise Unsupported("Property Node %s: %r is not a VI Server property - %s"
                              % (el.get("uid"), missing, self.NOT_VI_SERVER_PROPERTIES[missing]))
        if items is None:
            near = self._nearest_property(cls, missing) if isinstance(missing, str) else None
            raise Unsupported("Property Node %s: property %r of %s is not in the harvested table%s"
                              % (el.get("uid"), missing, cls,
                                 " - did you mean %r?" % near if near and near != missing else ""))
        diag = self.diag_of(el)
        got = self.instantiate("node/propNode/implicit" if linked else "node/propNode", own_uid=el.get("uid"))
        if got is None:
            raise Unsupported("Property Node %s: no %s property node template harvested" % (el.get("uid"), "implicit" if linked else "explicit"))
        node, donor_types, src = got
        for i, e in enumerate(lvheap.typeid_elements(node)):
            e.set("_t", str(i))
        fixed = self._hgrow_terms(node)
        tl = node.find("termList")
        tpl = next((t for t in tl if t.find("dco") is not None and t.find("dco").get("class") == "propItem"), None)
        if tpl is None or len(fixed) != 4:
            raise Unsupported("Property Node %s: the harvested template is incomplete" % el.get("uid"))
        tpl = copy.deepcopy(tpl)
        for t in list(tl):
            if t not in fixed.values():
                tl.remove(t)
        ref_tree = refnum_type(cls, plain_class=True)
        ins0 = dict(pairs(el.get("inputs")))
        wired_ref = self.net_type.get(ins0.get("reference")) if ins0.get("reference") else None
        if tag:
            # a TYPEDEF'd session is typed by the refnum INSIDE it: `IMAQdx Open Camera.vi`'s
            # `Session Out` is the driver's IMAQdx.ctl around ref{GenClassTag.IMAQdx.IMAQdx}, and
            # with the typedef unread the node fell back to the bare class refnum and the VI did
            # not LOAD (`Memory is full`, load error code 1) - while a session CONTROL wired in
            # composed fine. Found 2026-11-13 by the agent building Read Camera Attribute.vi; it
            # is the cause of the five IMAQdx examples that composed but did not load.
            # The inner element cannot be taken over as it stands - its client Tag is an index
            # into the CALLEE's type table ("can't convert negative int to unsigned" on rebuild) -
            # so the refnum is built afresh from its class, as a session control's is.
            inner = wired_ref
            while inner is not None and inner.get("Type") == "TypeDef":
                inner = next((c for c in inner if c.tag == "TypeDesc"), None)
            if inner is not None and inner is not wired_ref and inner.get("RefType") == "UsrDefndTag" \
                    and inner.get("Ident") and inner.get("TypeName"):
                wired_ref = type_tree("ref{GenClassTag.%s.%s}" % (inner.get("Ident"), inner.get("TypeName")))
        strict = wired_ref is not None and wired_ref.get("Type") == "Refnum" and fields(wired_ref)
        if tag:
            # a TAG refnum's node is typed with the refnum WIRED into it, which carries more than
            # the class - a Network Stream endpoint holds its data type in NI_VAR_DATATYPE - and
            # NI's node there reads objFlags 131584 (Simple Network Streams - Host.vi, issue #96)
            if wired_ref is not None and wired_ref.get("RefType") in ("UsrDefndTag", "IVIRef", "VisaRef", "UsrDefined"):
                ref_tree = lvheap.strip_label(wired_ref)
                while ref_tree.get("Type") == "TypeDef" and session:
                    ref_tree = next((c for c in ref_tree if c.tag == "TypeDesc"), ref_tree)
                if cls.startswith("Visa.") and ref_tree.get("RefType") == "VisaRef":
                    # a VISA node is of the NODE's class, whatever session is wired in: NI's USB
                    # RAW - Interrupt.vi wires an Instr session into a {Visa.USB Raw} node, and typed
                    # with the wired Instr its `reference out` was "Wire: Class conflict" downstream
                    ref_tree = copy.deepcopy(ref_tree)
                    ref_tree.set("Ident", cls[len("Visa."):])
            elif session:
                # a VISA or user-defined session node is typed by its session refnum: with
                # nothing wired there is no refnum to type it with
                raise Unsupported("Property Node %s: a %s node needs its session wired into `reference`"
                                  % (el.get("uid"), cls))
            elif cls.endswith(".NIDAQ"):
                # DAQmx's class names the NODE, not the refnum (a Task's Timing properties): with
                # nothing wired there is no task refnum to type the node with
                raise Unsupported("Property Node %s: a %s node needs its task wired into `reference`"
                                  % (el.get("uid"), cls))
            node.find("objFlags").text = "131584"
            strict = True
        # the CLASS the node and its items name (oMId, omidTypeDesc): the wired refnum itself where
        # the class is named by it, but for DAQmx a refnum of the NODE's class - Ident "DAQmx Task",
        # FirstClient 0, no Tag, a Void variant - on a node of objFlags 4608, read off NI's
        # Strain (Rosette) - SW-Timed Input.vi; the wired Task refnum there was "Invalid property"
        class_tree = ref_tree
        if tag and cls.endswith(".NIDAQ"):
            class_tree = ET.Element("TypeDesc", {"Type": "Refnum", "RefType": "UsrDefndTag",
                                                 "Ident": cls.split(".")[1], "FirstClient": "0",
                                                 "TypeName": "NIDAQ", "Format": "inline"})
            class_tree.append(_void_variant())
            node.find("objFlags").text = "4608"
        elif session:
            # a VISA or user-defined session: the node typed and named by the wired session, its
            # objFlags as the donor read (0x10280 on Set Serial Break Event.vi's VISA node)
            class_tree = ref_tree
            node.find("objFlags").text = str(crow.get("objFlags") or 66176)
        elif tag and cls.startswith("IVI."):
            # an IVI session: the node typed and named by the wired session (the plain class
            # refnum when nothing is wired), objFlags 512, each item named by the AIXML field
            # verbatim with no item flags - NI's converter's build of probes/pivi-props.xml
            # (2026-10-30)
            class_tree = ref_tree
            node.find("objFlags").text = "512"
        elif strict:
            # behind a STRICTLY TYPED control reference (VI Server Reference element=...) the
            # node is typed with that refnum, its oMId names it, and its objFlags are 640, not
            # 0x2000280 (measured on an AIXML-generated probe, probes/pvsr.xml)
            ref_tree = lvheap.strip_label(wired_ref)
            node.find("objFlags").text = "640"
        for role in ("reference", "reference out"):
            # each fixed terminal its OWN labelled type, as LabVIEW writes them
            lab = copy.deepcopy(ref_tree)
            lab.set("Label", role)
            fixed[role].find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(lab)
            fixed[role].find("dco/typeDesc").attrib.pop("_t", None)
        for role in ("error in (no error)", "error out"):
            e = fixed[role].find("dco/typeDesc")
            lab = copy.deepcopy(donor_types[int(e.get("_t"))])
            lab.set("Label", role)
            e.text = "TypeID(%d)" % self.heap_tid(lab)
            del e.attrib["_t"]
        for e in node.iter("typeDesc"):
            if e.get("_t") is not None:
                e.text = "TypeID(%d)" % self.heap_tid(plain(lvheap.strip_label(donor_types[int(e.get("_t"))])))
                del e.attrib["_t"]
        ins = dict(pairs(el.get("inputs")))
        outs = dict(pairs(el.get("outputs")))
        dl = node.find("dcoList")
        for c in list(dl):
            dl.remove(c)
        width = int(lvheap.parse_bounds(node.find("bounds").text)[3] - lvheap.parse_bounds(node.find("bounds").text)[1])
        for k, (mode, name, row) in enumerate(items):
            t = copy.deepcopy(tpl)
            lvheap.renumber(t, self.alloc)
            d = t.find("dco")
            dt = ET.fromstring(row["type"])
            if name in ("Value", "Value (Signaling)"):
                # VALUE is the object's own data type, which the catalogue can only give for one
                # case: a listbox's is int32, or an array of int32 when it selects several - so
                # behind a STRICT reference it is that reference's data type, on an implicit node
                # the bound control's (ex_handleDelete.vi's MulticolumnListbox{array{int32}}
                # indexed a scalar and broke its For Loop, 2026-10-23)
                own = None
                if strict and wired_ref is not None and fields(wired_ref):
                    own = fields(wired_ref)[0]
                elif link and link in getattr(self, "fp_info", {}):
                    own = self.fp_info[link][1]
                if own is not None and own.get("Type") not in (None, "Void", "Refnum"):
                    dt = lvheap.strip_label(copy.deepcopy(own))
            lab = copy.deepcopy(dt)
            if row.get("label"):
                # a TYPEDEF'd property type carries its label on the type INSIDE the wrapper, as
                # LabVIEW writes Position's: a label on the wrapper (`NumText.Size` on the
                # LVBoundsTypeDef of Numeric Text.Size) made the heap unloadable - "Memory is
                # full" on ex_hanldeValueCellMouseDown.vi, 2026-10-23
                set_label(lab, row["label"])
            for e in t.iter():
                e.attrib.pop("_t", None)
            d.find("typeDesc").text = "TypeID(%d)" % self.heap_tid(lab)
            f = d.find("objFlags")
            if mode == "read":
                if f is None:
                    f = ET.Element("objFlags")
                    d.insert(0, f)
                f.text = "1"
            elif f is not None:
                d.remove(f)
            d.find("termBounds").text = lvheap.fmt_bounds((18 + 16 * k, 0, 34 + 16 * k, width))
            plist = d.find("propList")
            template = plist.find("SL__arrayElement")
            # A NESTED property (Label.Text) is ONE terminal carrying one propItemInfo PER LEVEL -
            # Label on the control, then Text on the text object Label returns - measured on NI's
            # converter's own build of lvbd_graft_paste.xml. A plain property has one level.
            levels = row.get("levels") or [dict(row, _name=name)]
            for c in list(plist):
                plist.remove(c)
            for lvl in levels:
                info = copy.deepcopy(template)
                if len(levels) > 1:
                    lvheap.renumber(info, self.alloc)
                # a tag refnum's item names the WIRED refnum as its declaring class, and its data
                # type may differ from the terminal's (I32 terminal, U32 dataTypeDesc on a Network
                # Stream's Available Elements for Reading), as may its objFlags (4096)
                decl = copy.deepcopy(class_tree) if tag else refnum_type(lvl.get("declaredBy") or cls, plain_class=True)
                vb = ET.Element("TypeDesc", {"Type": "VoidBlock", "Format": "inline"})
                vb.append(decl)
                info.find("omidTypeDesc").text = "TypeID(%d)" % self.heap_tid(vb)
                info.find("dataTypeDesc").text = "TypeID(%d)" % self.heap_tid(
                    ET.fromstring(lvl.get("dataType") or lvl["type"]))
                if lvl.get("infoFlags") is not None:
                    of = info.find("objFlags")
                    if of is None:
                        of = ET.Element("objFlags")
                        info.insert(0, of)
                    of.text = str(lvl["infoFlags"])
                elif tag and info.find("objFlags") is not None:
                    info.remove(info.find("objFlags"))
                # an ALIAS row (alias_props.py) maps NI's export name onto the one LabVIEW stores:
                # "Block Diagram Window:Open" is "BDWin.Open" in the heap
                info.find("PropItemName").text = '"%s"' % (lvl.get("heapName") or lvl.get("_name") or name)
                pc = info.find("PropItemCode")
                if lvl["code"]:
                    if pc is None:
                        pc = ET.SubElement(info, "PropItemCode")
                    pc.text = str(lvl["code"])
                elif pc is not None:
                    info.remove(pc)
                plist.append(info)
            plist.set("elements", str(len(levels)))
            tf = t.find("objFlags")
            if mode == "write":
                if tf is None:
                    tf = ET.Element("objFlags")
                    t.insert(0, tf)
                tf.text = "32768"
            elif tf is not None:
                t.remove(tf)
            tl.append(t)
            ET.SubElement(dl, "SL__arrayElement", {"uid": d.get("uid")})
            self.ends[(el.get("uid"), out_key(el, name) if mode == "read" else name)] = (t.get("uid"), diag)
            if mode == "read" and outs.get(name):
                self.net_type[outs[name]] = dt
        tl.set("elements", str(len(tl)))
        dl.set("elements", str(len(dl)))
        for role, t in fixed.items():
            self.ends[(el.get("uid"), role)] = (t.get("uid"), diag)
            if linked and role in ("reference", "reference out"):
                continue        # hidden (objFlags 0x800000), as the template has them
            if role in ("reference", "error in (no error)"):
                tf = t.find("objFlags")
                wired = bool(ins.get(role))
                if wired and tf is None:
                    tf = ET.Element("objFlags")
                    t.insert(0, tf)
                if tf is not None:
                    tf.text = str((int(tf.text or 0) | 0x8000) if wired else (int(tf.text or 0) & ~0x8000))
                    if tf.text == "0":
                        t.remove(tf)
        if outs.get("reference out"):
            self.net_type[outs["reference out"]] = ref_tree
            st = self.__dict__.get("stream_types", {}).get(ins.get("reference")) if tag else None
            if st is not None:
                self.stream_types[outs["reference out"]] = st      # the endpoint passes through
        if outs.get("error out"):
            self.net_type[outs["error out"]] = type_tree("cluster{bool.status,int32.code,string.source}")
        b = lvheap.parse_bounds(node.find("bounds").text)
        node.find("bounds").text = lvheap.fmt_bounds((b[0], b[1], b[0] + 18 + 16 * len(items) + 1, b[1] + width))
        node.find("nodeName").text = '"%s"' % crow["nodeName"]
        node.find("oMId").text = self._om_id_of(class_tree) if strict else self._om_id(cls)
        if linked:
            node.find("ddo").set("uid", linked_uid)
            lab = node.find("label")
            if lab is not None:
                lab.find("textRec/text").text = '"%s"' % link
                lb = lvheap.parse_bounds(lab.find("bounds").text)
                lab.find("bounds").text = lvheap.fmt_bounds((lb[0], lb[1], lb[2], lb[1] + max(8, 6 * len(link))))
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        self.report.append("Property Node %s %s <- %s" % (cls, ", ".join(n for _, n, _ in items), src))

    def add_invoke_node(self, el):
        """An Invoke Node: a whole harvested node per class and method (invoke/<class>/<method>),
        its parameter rows as LabVIEW laid them out. A row is two invokeItem terminals - the left
        one an input, the right one an output (DCO objFlags bit 0), Void where the row has no
        such side; the return value is the row named after the method. Terminals are named by
        the label of their type."""
        self.check_attrs(el, ("type", "target", "link"))
        cls = self._vi_server_class(el)
        meth = unescape(el.get("target") or "")
        link = unescape(el.get("link") or "")
        target = None
        if link:
            # an IMPLICIT invoke node, bound to a front-panel object by its label - a SUB PANEL's
            # Insert VI (NI's export writes link="Subpanel"): composed from the EXPLICIT part,
            # its reference terminals hidden, a <ddo> naming the object and a label with its name
            target = self._implicit_target(link)
            if target is None:
                raise Unsupported("Invoke Node %s: no front-panel object %r to link to" % (el.get("uid"), link))
            self._refuse_foreign_members(link, [meth], "method", el.get("uid"))
        elif self._static_ref_element(el) is not None:
            self._refuse_foreign_members(self._static_ref_element(el), [meth], "method", el.get("uid"))
        import harvest_parts
        got = self.instantiate("invoke/%s/%s" % (cls, harvest_parts.meth_key(meth)), own_uid=el.get("uid"))
        if got is None:
            # The part is filed under the name the HEAP stores; AIXML may spell the method the way
            # NI's export does ("Save VI Icon to File" for "VI Icon.Save to File"). alias_props.py
            # learns those pairs into the methods table as rows carrying `heapName`.
            alias = self._vi_server_table().get("methods", {}).get(cls, {}).get(meth, {}).get("heapName")
            if alias:
                got = self.instantiate("invoke/%s/%s" % (cls, harvest_parts.meth_key(alias)), own_uid=el.get("uid"))
        if got is None:
            # LabVIEW's CATALOGUE names a method one way and its export another - "Save VI Icon to
            # File" against "VI Icon.Save to File" - and NI's converter takes both. The one known
            # method of this class with exactly the same WORDS is the same method; two such and
            # it stays a refusal, because then it would be a guess.
            def words(name):
                return sorted(w for w in re.split(r"[ .:]+", name.lower()) if w)
            same = [k for k in self._vi_server_table().get("methods", {}).get(cls, {})
                    if words(k) == words(meth) and k != meth]
            if len(same) == 1:
                got = self.instantiate("invoke/%s/%s" % (cls, harvest_parts.meth_key(same[0])), own_uid=el.get("uid"))
        if got is None:
            # The catalogue's SHORT name - `Discon Typedef` - is the label LabVIEW gives the
            # method's first row; the heap stores `Disconnect From Typedef`. Measured 2026-10-10
            # on NI's converter's build of lvai_typedef_discon.xml. The one harvested method of
            # the class whose first row carries that label is the method; two stay a refusal.
            hit = self._method_by_row_label(cls, meth)
            if hit is not None:
                got = self.instantiate("invoke/%s/%s" % (cls, harvest_parts.meth_key(hit)), own_uid=el.get("uid"))
        if got is None:
            raise Unsupported("Invoke Node %s: no invoke node %s.%s harvested yet" % (el.get("uid"), cls, meth))
        node, donor_types, src = got
        if node.find("ddo") is not None:
            # an IMPLICIT invoke node - linked to one of the DONOR's front-panel objects - names
            # that object's ddo, which this VI does not have. Measured 2026-10-13: the shipped
            # LV.String Get Nth Line part, cut from an implicit node, loaded as "Unswizzled
            # references remain after loading heap" and LabVIEW died, twice on a fresh instance;
            # the same method cut from an explicit node loads clean. Refused, never a crash.
            raise Unsupported("Invoke Node %s: the %s.%s part is an implicit (front-panel-linked) node from %s"
                              % (el.get("uid"), cls, meth, src))
        diag = self.diag_of(el)
        tel = lvheap.typeid_elements(node)
        if len(tel) != len(donor_types):
            raise Unsupported("Invoke Node %s: part has %d typeDescs for %d types" % (el.get("uid"), len(tel), len(donor_types)))
        names = {}
        for e, tree in zip(tel, donor_types):
            e.text = "TypeID(%d)" % self.heap_tid(tree)
        ins = dict(pairs(el.get("inputs")))
        outs = dict(pairs(el.get("outputs")))
        for role, t in self._hgrow_terms(node).items():
            names[role] = t
        for t, tree in zip([x for x in node.find("termList")], [None] * len(node.find("termList"))):
            d = t.find("dco")
            if d is None or d.get("class") != "invokeItem":
                continue
            ty = self.parts_type_of(t, donor_types, tel)
            if ty is None or ty.get("Type") == "Void":
                continue
            out = int(d.findtext("objFlags") or 0) & 1
            # A TYPEDEF parameter carries its name on the type INSIDE it, not on the wrapper:
            # Control.Move's `position` is a TypeDef of LVPositionTypeDef.ctl around a cluster
            # labelled "position" (Phase 3, 2026-10-10 - six helpers refused for it).
            label = ty.get("Label") or ""
            if not label and ty.get("Type") == "TypeDef":
                inner = next((c for c in ty if c.tag == "TypeDesc"), None)
                label = (inner.get("Label") or "") if inner is not None else ""
            # THE FIRST ROW WITH A LABEL KEEPS IT. Two parameters of one type share ONE type
            # descriptor, labelled after the first: ProjectItem.Move's `New Parent` and
            # `Insert After` are both "New Parent". Last-wins wired New Parent's net to Insert
            # After - "Invoke Node: Contains unwired or bad terminal", where NI's converter wires
            # the first row (measured 2026-10-17 on lvai_move_to_folder_class.xml).
            names.setdefault(label + ("\x00out" if out else "\x00in"), t)
        # The RETURN value is the output side of the method's first row, labelled with the
        # method's DISPLAY name (`Open Library`, `Get Control Value Variant`). An AIXML output
        # name that matches no output terminal is that return value: NI's converter's builds
        # wire `Library.Open` (lvai_add_one_to_library.xml), `Controls` on Ctrl Val.Get All -
        # the name of its boolean INPUT - (lvai_run_and_read.xml) and `Value` on Ctrl Val.Get
        # (lvdqmh_module_types.xml) to it, measured 2026-10-10. Two such names on one node stay
        # a refusal: which one is the return would be a guess.
        ret = None
        for t in node.find("termList"):
            d = t.find("dco")
            if d is not None and d.get("class") == "invokeItem" and int(d.findtext("objFlags") or 0) & 1:
                ty = self.parts_type_of(t, donor_types, tel)
                ret = t if ty is not None and ty.get("Type") != "Void" else None
                break

        def find(tname, side):
            # (an Element with no children is FALSE in a boolean context - never `a or b` on them)
            t = names.get(tname)
            if t is None:
                t = names.get(tname + "\x00" + side)
            if t is None:
                # NI's converter takes a parameter in any case: `Path` for Library.Open's `path`
                want = (tname.lower(), (tname + "\x00" + side).lower())
                hit = {id(v): v for k, v in names.items() if k.lower() in want}
                if len(hit) == 1:
                    t = next(iter(hit.values()))
            return t

        unresolved = [n for n, net in outs.items() if net and find(n, "out") is None]

        for tname, net in ins.items():
            t = find(tname, "in")
            if t is None and net is None:
                continue    # listed and unwired, as NI's exports list every parameter
            if t is None:
                raise Unsupported("Invoke Node %s: %s.%s has no input %r" % (el.get("uid"), cls, meth, tname))
            self.ends[(el.get("uid"), tname)] = (t.get("uid"), diag)
        for tname, net in outs.items():
            t = find(tname, "out")
            if t is None and net is None:
                continue
            if t is None and ret is not None and unresolved == [tname]:
                t = ret         # the return value, by whatever name the document gives it
            if t is None:
                raise Unsupported("Invoke Node %s: %s.%s has no output %r" % (el.get("uid"), cls, meth, tname))
            self.ends[(el.get("uid"), out_key(el, tname))] = (t.get("uid"), diag)
            if net:
                ty = self.parts_type_of(t, donor_types, tel)
                self.net_type[net] = lvheap.strip_label(ty) if ty is not None else None
        # Term objFlags 0x8000 marks an INPUT as wired, and a harvested part keeps its DONOR's
        # wiring: Paste From Clipboard.vi wires TopLevelDiagram.Paste's `Pos`, which NI's own
        # build of lvbd_graft_paste.xml leaves unwired with the flag clear. So the flag follows
        # this document's wiring, as add_property_node already does it. Not a repair: measured
        # 2026-10-10 as an A/B, the donor's flag left on the unwired Pos still loads executable
        # (that VI's break was its typedef's type ids - lvheap.Bundle._inline).
        wired = set()
        for tname, net in ins.items():
            t = find(tname, "in")
            if t is not None and net:
                wired.add(t.get("uid"))
        for t in node.find("termList"):
            d = t.find("dco")
            if d is None or int(d.findtext("objFlags") or 0) & 1:
                continue        # an output
            tf = t.find("objFlags")
            on = t.get("uid") in wired
            if on and tf is None:
                tf = ET.Element("objFlags")
                t.insert(0, tf)
            if tf is not None:
                tf.text = str((int(tf.text or 0) | 0x8000) if on else (int(tf.text or 0) & ~0x8000))
                if tf.text == "0":
                    t.remove(tf)
        node.find("oMId").text = self._om_id(cls)
        if target is not None:
            self._make_implicit(node, target, link)
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        self.report.append("Invoke Node %s.%s%s <- %s" % (cls, meth, " on %r" % link if link else "", src))

    def _make_implicit(self, node, target, link):
        """An explicit property/invoke node made IMPLICIT, as NI's Multiple VIs in a Subpanel.vi
        has its Insert VI: the reference and reference out terminals hidden (term objFlags
        0x800000, nothing wired), a <ddo> after oMId naming the bound object, and a label with
        the object's name after the terminal list. Its annex count follows in count_bound_nodes."""
        for role, t in self._hgrow_terms(node).items():
            if role in ("reference", "reference out"):
                tf = t.find("objFlags")
                if tf is None:
                    tf = ET.Element("objFlags")
                    t.insert(0, tf)
                tf.text = "8388608"
        om = node.find("oMId")
        node.insert(list(node).index(om) + 1, ET.Element("ddo", {"uid": str(target)}))
        if node.find("label") is None:
            lab = ET.fromstring(
                '<label class="label" uid="%d"><objFlags>1507650</objFlags><partID>16</partID>'
                '<howGrow>4096</howGrow><bounds>(-17, 0, 0, %d)</bounds><image class="Image">'
                '<ImageResID>-619</ImageResID></image><fgColor>01000000</fgColor><bgColor>01000000</bgColor>'
                '<textRec class="textHair"><mode>82948</mode><text /><bgColor>01000000</bgColor></textRec>'
                '</label>' % (self.alloc(), max(12, 6 * len(link) + 4)))
            lab.find("textRec/text").text = '"%s"' % link.replace('"', "&#x22;")
            node.insert(list(node).index(node.find("termList")) + 1, lab)

    def _om_id_of(self, tree):
        """oMId for an arbitrary class refnum type (a strictly typed control refnum included):
        the consolidated index of the type without its label."""
        bare = lvheap.strip_label(tree)
        key = ET.tostring(bare, encoding="unicode")
        self._om_ids = getattr(self, "_om_ids", {})
        if key not in self._om_ids:
            cons = self.types.use(self.types.register(bare))
            if cons > 0x7FFF:
                raise Unsupported("oMId %d is not encodable yet" % cons)
            self._om_ids[key] = "%04X" % cons
        return self._om_ids[key]

    def _om_id(self, cls):
        """A property or invoke node's oMId is NOT a class number: it is the index, in THIS VI's
        flat type list (VCTP), of the class's bare refnum type - measured: NI's probe wrote 0003
        and 0004 where flat types 3 and 4 were the VI and Application refnums, and a composed
        VI carrying those numbers over had LabVIEW resolve neither class (property shown as
        {Generic} read+Property, oMId rewritten 000000 on save) and was broken."""
        # the CONSOLIDATED (TopLevel) index, which NI's file kept equal to the flat one
        return self._om_id_of(refnum_type(cls, plain_class=True))

    @staticmethod
    def parts_type_of(term, donor_types, tel):
        e = term.find("dco/typeDesc")
        for x, tree in zip(tel, donor_types):
            if x is e:
                return tree
        return None

    # ---- cluster and array nodes: classes of their own, not prims -------------------------
    AGG_NODES = {"Bundle": "node/mux", "Unbundle": "node/demux",
                 "Bundle By Name": "node/nMux/bundle", "Unbundle By Name": "node/nMux/unbundle",
                 "Index Array": "node/aIndx", "Build Array": "node/aBuild",
                 # BUILD MATRIX is the Build Array node with node objFlags 0x200000 (vi2aixml reads
                 # the flag; NI's export names it, Linear Algebra Calculator.vi, 2026-11-06)
                 "Build Matrix": "node/aBuild"}

    def _term_from(self, tpl, tree, flags=None, dco_flags=None, index=None):
        """A fresh copy of a template terminal, typed `tree`; `index` is the field number a
        nMux DCO carries as <i> (absent for field 0, as LabVIEW writes it)."""
        t = copy.deepcopy(tpl)
        lvheap.renumber(t, self.alloc)
        dco = t.find("dco")
        if flags is not None:
            t.find("objFlags").text = str(flags)
        if dco_flags is not None:
            f = dco.find("objFlags")
            if dco_flags == 0 and f is not None:
                dco.remove(f)
            elif dco_flags:
                if f is None:
                    f = ET.Element("objFlags")
                    dco.insert(0, f)
                f.text = str(dco_flags)
        i = dco.find("i")
        if index is not None:
            if index == 0 and i is not None:
                dco.remove(i)
            elif index:
                if i is None:
                    i = ET.SubElement(dco, "i")
                i.text = str(index)
        dco.find("typeDesc").text = "TypeID(%d)" % self.heap_tid(tree)
        return t

    NMUX_ROW = 16
    NMUX_PAD = 24

    def _nmux_geometry(self, node, agg, field_terms, names, bundle):
        """Size a Bundle/Unbundle By Name node for its fields, as LabVIEW sizes its own. The
        harvested part carries ONE field's geometry, and every further field used to be cloned
        onto that same first row at that part's width - a two-field Unbundle drew `code` over a
        clipped, empty second row (the user's report of 2026-10-14). Measured over 68 nMux nodes
        in NI's own VIs: width = the longest field name's text width + 24, height = 16 per field
        + 1, field k on row 16k; an Unbundle has its cluster terminal on the left (0, 0, H, 16)
        and its fields right of it (16k, 16, 16k+16, W), a Bundle has its output on the right
        (0, W-8, H, W) and its fields left (16k, 0, 16k+16, W-16)."""
        if not field_terms:
            return
        w = int(-(-max(text_width(n) for n in names) // 1)) + self.NMUX_PAD
        h = self.NMUX_ROW * len(field_terms) + 1
        b = node.find("bounds")
        if b is not None and b.text:
            top, left = lvheap.parse_bounds(b.text)[:2]
            b.text = lvheap.fmt_bounds((top, left, top + h, left + w))
        ab = agg.find("dco/termBounds")
        if ab is not None:
            ab.text = lvheap.fmt_bounds((0, w - 8, h, w) if bundle else (0, 0, h, 16))
        for k, t in enumerate(field_terms):
            tb = t.find("dco/termBounds")
            if tb is not None:
                r = self.NMUX_ROW * k
                tb.text = lvheap.fmt_bounds((r, 0, r + self.NMUX_ROW, w - 16) if bundle
                                            else (r, 16, r + self.NMUX_ROW, w))

    AGG_ROW = 8

    @staticmethod
    def _set_box(node, h, w=None):
        b = node.find("bounds")
        if b is not None and b.text:
            top, left, _, right = lvheap.parse_bounds(b.text)
            b.text = lvheap.fmt_bounds((top, left, top + h, left + (w if w is not None else right - left)))

    @staticmethod
    def _set_term(t, box):
        tb = t.find("dco/termBounds")
        if tb is not None:
            tb.text = lvheap.fmt_bounds(box)

    def _agg_rows(self, node, agg, row_terms, agg_box):
        """Build Array, Bundle and Unbundle grow 8 px a terminal, as LabVIEW draws them. The
        harvested part carries ONE row, and every further terminal was cloned onto it: a Build
        Array of four elements stayed 17 px high with its four inputs on one spot, and the wires
        into it ran past a box too small for them (LayoutCheck, 2026-10-16). Measured on NI's
        converter: 32 px wide, height 8 n + 1, terminal k on row 8 k, 16 px wide on its side; the
        other side's terminal spans the height. agg_box(h) gives that one. ONE terminal is 9 px:
        a floor of 17 drew a one-element Build Array twice its height with the input in its upper
        half (IfaceUE_TDMS3's Write Sample.vi, 2026-10-18); NI's converter draws Build Array,
        Bundle and Unbundle with one row all 9 px high, measured."""
        h = max(9, self.AGG_ROW * len(row_terms) + 1)
        self._set_box(node, h)
        self._set_term(agg, agg_box(h))
        return h

    def _index_array_geometry(self, node, tl, dims, groups):
        """Index Array grows 8 px a dimension and group. The harvested part carries one index,
        and every further index and output was cloned onto it: the three columns of the ATM's
        Find Account read through one Index Array arrived on ONE pin, and LabVIEW routed their
        wires round the node and back (the user's review of ATM_DQMH_Cold, 2026-10-18).
        Measured on NI's converter, 1D with one and three indices, 2D with a disabled column and
        2D with two groups: 32 px wide; the array input (0, 0, 18, 16); group g starts at
        y = 18 + 8 dims g, its indices 8 px apart on the left; group 0's output spans
        (0, 16, 18 + 8 dims + 1, 32), a later group's (y, 16, y + 8 dims, 32); the node is
        18 + 8 dims groups + 1 high."""
        terms = list(tl)
        h = 18 + 8 * dims * groups + 1
        self._set_box(node, h, 32)
        self._set_term(terms[0], (0, 0, 18, 16))
        k = 1
        for g in range(groups):
            y = 18 + 8 * dims * g
            self._set_term(terms[k], (0, 16, 18 + 8 * dims + 1, 32) if g == 0 else (y, 16, y + 8 * dims, 32))
            if g:
                # only group 0's tall output carries termHotPoint (0, 9): cloned onto an 8 px
                # output it lies outside the terminal, `Insane ArrayIndexerDCO {graphics}` on
                # prep.vi's three-group Index Array - NI's own later outputs have none
                d = terms[k].find("dco")
                for hp in d.findall("termHotPoint"):
                    d.remove(hp)
            k += 1
            for d in range(dims):
                self._set_term(terms[k], (y + 8 * d, 0, y + 8 * d + 8, 16))
                k += 1

    def _waveform_bundle_geometry(self, node, agg, field_terms, names):
        """Build Waveform: its fields start 12 px down, under the waveform input, 16 px a row; the
        output takes the right 16 px - NI's converter, Y and dt: 35 x 45, fields (12, 0, 28, 19)
        and (28, 0, 44, 19), output (0, 19, 45, 35)."""
        if not field_terms:
            return
        w = int(-(-max(text_width(n) for n in names) // 1)) + self.NMUX_PAD
        h = 12 + self.NMUX_ROW * len(field_terms) + 1
        self._set_box(node, h, w)
        self._set_term(agg, (0, w - 16, h, w))
        for k, t in enumerate(field_terms):
            r = 12 + self.NMUX_ROW * k
            self._set_term(t, (r, 0, r + self.NMUX_ROW, w - 16))

    def _class_data(self, tree):
        """class_private_data, with this composer's resolver and search folders."""
        if self.resolver is None:
            self.resolver = resolve.Resolver()
        return class_private_data(tree, self.search_dirs, self.resolver)

    def add_agg_node(self, el):
        """Bundle (mux), Unbundle (demux), Bundle/Unbundle By Name (nMux), Index Array (aIndx)
        and Build Array (aBuild), measured on an AIXML-generated VI:

          Unbundle By Name  [cluster in = dcoAgg, one out per field with <i> = field number]
          Bundle By Name    [out = dcoAgg whose termList is [out, cluster in], cluster in
                             (a bare <dco uid=agg/>, objFlags 0x28040), one in per field, <i>]
          Bundle            the same with one in per FIELD OF THE CLUSTER, wired (0x8040) or
                            not (0x40); its terminals are named after the fields
          Unbundle          [cluster in = dcoAgg, one out per field]
          Index Array       [array in = srcDCO, element out = dcoAgg, index in]
          Build Array       [array out = dcoAgg, one in per element]
        The terminal list is rebuilt from the WIRED types; dcoList names the per-field DCOs."""
        name = unescape(el.get("_name"))
        self.check_attrs(el, {"Unbundle By Name": ("fields",), "Bundle By Name": ("fields",),
                              "Build Array": ("concat",), "Build Matrix": ("concat",),
                              "Index Array": ("dimensions",)}.get(name, ()))
        diag = self.diag_of(el)
        got = self.instantiate(self.AGG_NODES[name], own_uid=el.get("uid"))
        if got is None:
            raise Unsupported("no part harvested for %r" % name)
        node, _, src = got
        if name == "Build Matrix":
            f = node.find("objFlags")
            if f is None:
                f = ET.SubElement(node, "objFlags")
                node.remove(f)
                node.insert(0, f)
            f.text = str(int(f.text or 0) | 0x200000)
        for d in node.iter("dco"):
            for e in d.findall("inplace"):
                d.remove(e)
        tl = node.find("termList")
        terms = list(tl)
        ins, outs = pairs(el.get("inputs")), pairs(el.get("outputs"))
        dl = node.find("dcoList")
        for c in list(dl):
            dl.remove(c)
        ends = {}

        def wired_type(net, what):
            if net not in self.net_type:
                raise Unsupported("%s %s: the type of %s (%r) is not known" % (name, el.get("uid"), what, net))
            return self.net_type[net]

        if name in ("Unbundle By Name", "Unbundle"):
            agg, tpl = terms[0], terms[1]
            cin = [n for t, n in ins if t in ("input cluster", "cluster")]
            ctype = wired_type(cin[0] if cin else None, "the cluster")
            inner = self._class_data(typedef_inner(ctype))
            if inner.get("Type") != "Cluster":
                raise Unsupported("%s %s: input is %s, not a cluster" % (name, el.get("uid"), inner.get("Type")))
            # a TYPEDEF'd cluster (a subVI's pane hands one out) keeps the typedef on the
            # terminal; its fields are the wrapped cluster's
            fs = fields(inner)
            agg.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(ctype)
            for c in terms[1:]:
                tl.remove(c)
            ends["input cluster" if name == "Unbundle By Name" else "cluster"] = (agg, None)
            labels = [f.get("Label") or typedef_inner(f).get("Label") or "element" for f in fs]
            if name == "Unbundle By Name":
                # a field is selected by its dotted path, and <i> counts depth-first over the
                # nested clusters (field_paths)
                paths = field_paths(inner)
                plabels = [p for p, _ in paths]
                want = [unescape(x) for x in split_top(el.get("fields") or "") if x] or [t for t, _ in outs]
                for w in want:
                    if w not in plabels:
                        raise Unsupported("%s %s: no field %r (has %s)" % (name, el.get("uid"), w, ", ".join(plabels)))
                picked = [(w, plabels.index(w), paths[plabels.index(w)][1]) for w in want]
            else:
                # every field, keyed like endpoints() keys repeated names: element, element#1...
                picked = [(rep_key(labels[i], labels[:i].count(labels[i])), i, fs[i]) for i in range(len(fs))]
            for key, idx, ftype in picked:
                t = self._term_from(tpl, ftype, index=idx if name == "Unbundle By Name" else None)
                tl.append(t)
                ET.SubElement(dl, "SL__arrayElement", {"uid": t.find("dco").get("uid")})
                ends[key] = (t, ftype)
            if name == "Unbundle" and any(k not in ends for k, _ in keyed(outs)) and \
                    all(k.split("#")[0] == "element" for k, _ in keyed(outs)):
                # NI writes `element` for every field of a cluster whose fields carry no label in
                # the VI, where the wire's type here may name them (a subVI's labelled pane type -
                # MGI's Resize Combobox.vi): the k-th `element` is then the k-th field
                order = [k for k in ends if k not in ("cluster", "input cluster")]
                ends.update({rep_key("element", i): ends[k] for i, k in enumerate(order)})
            for key, net in keyed(outs):
                if key not in ends:
                    raise Unsupported("%s %s: no output %r" % (name, el.get("uid"), key))
                if net:
                    self.net_type[net] = unlabel(ends[key][1])
            for key, (t, _) in ends.items():
                self.ends[(el.get("uid"), key)] = (t.get("uid"), diag)
            if name == "Unbundle By Name":
                self._nmux_geometry(node, agg, [ends[k][0] for k, _, _ in picked],
                                    [k for k, _, _ in picked], bundle=False)
            else:
                outs_ = [ends[k][0] for k, _, _ in picked]
                self._agg_rows(node, agg, outs_, lambda h: (0, 0, h, 16))
                for k, t in enumerate(outs_):
                    self._set_term(t, (self.AGG_ROW * k, 16, self.AGG_ROW * k + self.AGG_ROW, 32))
        elif name in ("Bundle By Name", "Bundle"):
            agg, cref, tpl = terms[0], terms[1], terms[2]
            cin = [n for t, n in ins if t in ("input cluster", "cluster")]
            if (not cin or cin[0] is None) and name == "Bundle":
                # NO cluster wired: the output is a cluster of the elements, each field named
                # like its terminal (NI's "Frequency Analysis of a Filter Design.vi": Fs, #s);
                # the unwired cluster input keeps its terminal, objFlags 0x20040 not 0x28040
                ctype = ET.Element("TypeDesc", {"Type": "Cluster", "Format": "inline"})
                for tname, net in ins:
                    if tname in ("cluster", "input cluster"):
                        continue
                    f = copy.deepcopy(unlabel(wired_type(net, "an element")))
                    if tname != "element":
                        set_label(f, tname)
                    ctype.append(f)
                cref.find("objFlags").text = str(0x20040)
            elif not cin or cin[0] is None:
                raise Unsupported("%s %s: a cluster input must be wired" % (name, el.get("uid")))
            else:
                ctype = wired_type(cin[0], "the cluster")
            cdata = self._class_data(typedef_inner(ctype))
            if cdata.get("Type") != "Cluster":
                raise Unsupported("%s %s: input is %s, not a cluster" % (name, el.get("uid"), typedef_inner(ctype).get("Type")))
            fs = fields(cdata)
            labels = [f.get("Label") or typedef_inner(f).get("Label") or "element" for f in fs]
            agg.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(ctype)
            for c in terms[2:]:
                tl.remove(c)
            self.ends[(el.get("uid"), "input cluster" if name == "Bundle By Name" else "cluster")] = (cref.get("uid"), diag)
            self.ends[(el.get("uid"), "output cluster")] = (agg.get("uid"), diag)
            field_ins = [(t, n) for t, n in ins if t not in ("input cluster", "cluster")]
            if name == "Bundle By Name":
                named = []
                paths = field_paths(cdata)
                plabels = [p for p, _ in paths]
                for fname, net in field_ins:
                    if fname not in plabels:
                        raise Unsupported("%s %s: no field %r (has %s)" % (name, el.get("uid"), fname, ", ".join(plabels)))
                    idx = plabels.index(fname)
                    t = self._term_from(tpl, paths[idx][1], flags=32832, index=idx)
                    tl.append(t)
                    ET.SubElement(dl, "SL__arrayElement", {"uid": t.find("dco").get("uid")})
                    self.ends[(el.get("uid"), fname)] = (t.get("uid"), diag)
                    named.append((t, fname))
                self._nmux_geometry(node, agg, [t for t, _ in named], [f for _, f in named], bundle=True)
            else:
                # one terminal per field, in field order; AIXML names them after the fields and
                # repeats "element" for unlabelled ones
                given = dict(keyed(field_ins))
                keys = []
                for idx, f in enumerate(fs):
                    k = rep_key(labels[idx], labels[:idx].count(labels[idx]))
                    keys.append(k)
                    t = self._term_from(tpl, f, flags=32832 if given.get(k) else 64, dco_flags=0)
                    tl.append(t)
                    ET.SubElement(dl, "SL__arrayElement", {"uid": t.find("dco").get("uid")})
                    self.ends[(el.get("uid"), k)] = (t.get("uid"), diag)
                unknown = [k for k in given if k not in keys]
                if unknown:
                    raise Unsupported("%s %s: no field %r (has %s)" % (name, el.get("uid"), unknown[0], ", ".join(labels)))
                rows = [t for t in tl if t is not agg and t is not cref]
                self._agg_rows(node, agg, rows, lambda h: (0, 24, h, 32))
                for k, t in enumerate(rows):
                    self._set_term(t, (self.AGG_ROW * k, 0, self.AGG_ROW * k + self.AGG_ROW, 16))
            for _, net in outs:
                if net:
                    self.net_type[net] = unlabel(ctype)
        elif name == "Index Array":
            # Measured on an AIXML-generated VI with four shapes: the terminals run
            # [array, out, its indices..., out, its indices...]; an index DCO carries 0x200000
            # for the FIRST dimension and 0x400000 for the LAST (both on a 1D array), plus
            # 0x10000 when disabled - a disabled index turns the output into a subarray; every
            # output after the first is DCO 0x40001, and the node 0x80000 once there are two.
            src_t, out_t, idx_t = terms[0], terms[1], terms[2]
            arr = [n for t, n in ins if t == "array"]
            atype = wired_type(arr[0] if arr else None, "the array")
            # a TYPEDEF'd array (a subVI's pane hands one out) keeps the typedef on the terminal,
            # as Unbundle By Name does; its shape and element are the wrapped array's (NI's
            # grow_prop_array.vi, the XControl sweep 2026-10-22)
            wrapped = typedef_inner(atype)
            if wrapped.get("Type") == "SubArray":
                # a SUB-ARRAY (Transpose 2D Array, Reverse 1D Array ...) indexes like the array it
                # is a view of, as an indexing tunnel takes it: a row of a transposed 2D array was
                # refused here, NI's converter builds it (tank-monitor cold build, 2026-11-01)
                wrapped = copy.deepcopy(wrapped)
                wrapped.set("Type", "Array")
                atype = wrapped
            n = len(wrapped.findall("Dimension")) if wrapped.get("Type") == "Array" else 0
            if n not in (1, 2):
                raise Unsupported("Index Array %s: a %s input is not composable yet"
                                  % (el.get("uid"), "%dD array" % n if n else atype.get("Type")))
            idx_ins = [(k, net) for (k, net), (t, _) in zip(keyed(ins), ins) if t != "array"]
            raw = [t for t, _ in ins if t != "array"]
            if not idx_ins:
                idx_ins, raw = [("index", None)], ["index"]
            if len(idx_ins) % n:
                raise Unsupported("Index Array %s: %d indices for a %dD array" % (el.get("uid"), len(idx_ins), n))
            for c in terms[1:]:
                tl.remove(c)
            src_t.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(atype)
            self.ends[(el.get("uid"), "array")] = (src_t.get("uid"), diag)
            out_keys = [k for k, _ in keyed(outs)]
            out_nets = [net for _, net in keyed(outs)]
            int32 = type_tree("int32")
            for g in range(len(idx_ins) // n):
                group = idx_ins[g * n:(g + 1) * n]
                disabled = [raw[g * n + d].startswith("disabled") for d in range(n)]
                keep = sum(disabled)
                if keep:
                    ot = ET.Element("TypeDesc", {"Type": "Array", "Format": "inline"})
                    for _ in range(keep):
                        ET.SubElement(ot, "Dimension", {"Flags": "0x00FF", "FixedSize": "0xFFFFFF"})
                    ot.append(copy.deepcopy(unlabel(elem_of(wrapped))))
                else:
                    ot = unlabel(elem_of(wrapped))
                o = out_t if g == 0 else self._term_from(out_t, ot, dco_flags=0x40001)
                o.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(ot)
                tl.append(o)
                if g > 0:
                    ET.SubElement(dl, "SL__arrayElement", {"uid": o.find("dco").get("uid")})
                if g < len(out_keys):
                    self.ends[(el.get("uid"), out_keys[g])] = (o.get("uid"), diag)
                    if out_nets[g]:
                        self.net_type[out_nets[g]] = ot
                for d, (key, net) in enumerate(group):
                    flags = (0x200000 if d == 0 else 0) | (0x400000 if d == n - 1 else 0) | \
                        (0x10000 if disabled[d] else 0)
                    t = self._term_from(idx_t, int32, flags=32832 if net else 64, dco_flags=flags)
                    tl.append(t)
                    ET.SubElement(dl, "SL__arrayElement", {"uid": t.find("dco").get("uid")})
                    self.ends[(el.get("uid"), key)] = (t.get("uid"), diag)
            self._index_array_geometry(node, tl, n, len(idx_ins) // n)
            if len(idx_ins) // n > 1:
                f = node.find("objFlags")
                if f is None:
                    f = ET.Element("objFlags")
                    node.insert(0, f)
                f.text = str(int(f.text or 0) | 0x80000)
        else:   # Build Array
            agg, tpl = terms[0], terms[1]
            types = [wired_type(n, "an input") for _, n in ins]
            concat = el.get("concat") == "true" or any(t == "array" for t, _ in ins)
            if concat:
                # CONCATENATING: every `array` input is an array of the output's own type, its
                # DCO flagged 0x10000, the first one 0x810000 (measured on an AIXML-generated
                # Build Array of two string arrays); an `element` input stays unflagged
                # a typedef'd array is concatenated as the array it wraps (grow_prop_array.vi)
                arrays = [typedef_inner(wt) for (tn, _), wt in zip(ins, types) if tn == "array"]
                # a SUB-ARRAY (Reverse 1D Array's output) concatenates as the array it is a view
                # of, as Index Array and an indexing tunnel take it - NI's Word Wrapping in Picture
                # Control.vi appends Reverse 1D Array's output to the array it reversed (2026-11-06)
                arrays = [_as_array(a) for a in arrays]
                dims = {len(a.findall("Dimension")) for a in arrays if a.get("Type") == "Array"}
                if any(a.get("Type") != "Array" for a in arrays) or len(dims) != 1:
                    shapes = ", ".join("%s=%s" % (n, "%dD" % len(a.findall("Dimension")) if a.get("Type") == "Array"
                                                  else a.get("Type")) for (tn, n), a in
                                       zip([i for i in ins if i[0] == "array"], arrays))
                    raise Unsupported("Build Array %s: arrays of different dimensions are not concatenated (%s)"
                                      % (el.get("uid"), shapes))
                ndim = dims.pop()
                # an N-D concatenation: `array` inputs of N dimensions, `element` inputs of N-1 -
                # a row appended to a 2D array (prop_value_pair_main.vi of the 3D Graph's dialog)
                rest = [typedef_inner(wt) for (tn, _), wt in zip(ins, types) if tn != "array"]
                if ndim > 1 and any(r.get("Type") != "Array" or len(r.findall("Dimension")) != ndim - 1 for r in rest):
                    raise Unsupported("Build Array %s: an element of a %dD concatenation must be %dD" % (el.get("uid"), ndim, ndim - 1))
                et = numeric_join([unlabel(elem_of(a)) for a in arrays] +
                                  [unlabel(elem_of(r)) if ndim > 1 else r for r in rest])
            else:
                ndim = 1
                # Build Array of N-D arrays WITHOUT concatenating stacks them: one dimension more
                # (rows into a 2D array), the elements' element type joined
                inner = [typedef_inner(t) for t in types]
                if inner and all(t.get("Type") == "Array" for t in inner) and                         len({len(t.findall("Dimension")) for t in inner}) == 1:
                    ndim = len(inner[0].findall("Dimension")) + 1
                    et = numeric_join([unlabel(elem_of(t)) for t in inner])
                else:
                    et = numeric_join(types) if types else type_tree("double")
            atype = ET.Element("TypeDesc", {"Type": "Array", "Format": "inline"})
            for _ in range(ndim):
                ET.SubElement(atype, "Dimension", {"Flags": "0x00FF", "FixedSize": "0xFFFFFF"})
            atype.append(copy.deepcopy(unlabel(et)))
            agg.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(atype)
            for c in terms[1:]:
                tl.remove(c)
            for k, (((key, net), (tname, _)), wt) in enumerate(zip(zip(keyed(ins), ins), types)):
                flags = None
                if concat and tname == "array":
                    flags = 0x810000 if k == 0 else 0x10000
                t = self._term_from(tpl, wt, dco_flags=flags)
                tl.append(t)
                ET.SubElement(dl, "SL__arrayElement", {"uid": t.find("dco").get("uid")})
                self.ends[(el.get("uid"), key)] = (t.get("uid"), diag)
            self.ends[(el.get("uid"), "appended array")] = (agg.get("uid"), diag)
            rows = [t for t in tl if t is not agg]
            self._agg_rows(node, agg, rows, lambda h: (0, 16, h, 32))
            for k, t in enumerate(rows):
                self._set_term(t, (self.AGG_ROW * k, 0, self.AGG_ROW * k + self.AGG_ROW, 16))
            for _, net in outs:
                if net:
                    self.net_type[net] = atype
        tl.set("elements", str(len(tl)))
        dl.set("elements", str(len(dl)))
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        self.report.append("Node %r <- %s" % (name, src))

    # ---- local variables and feedback nodes ---------------------------------------------------
    def add_local(self, el):
        """A Local Variable is a gRef node with one terminal typed like its control, pointing at
        the control by its position in the front panel's ddoList (paramIdx, absent for 0) -
        measured on an AIXML-generated VI: `copy`, third on the panel, carries paramIdx 2."""
        self.check_attrs(el, ("element",))
        name = unescape(el.get("element") or "")
        info = getattr(self, "fp_info", {}).get(name)
        if info is None:
            raise Unsupported("Local Variable %s: no control or indicator named %r" % (el.get("uid"), name))
        idx, tree, fpdco = info
        # the control's fPDCO counts every diagram object that refers to it - its terminal AND
        # each local (termListLength 2 with one local, measured); left at 1, the local's DCO was
        # "insane {sub}" and LabVIEW crashed on the next load
        tll = fpdco.find("termListLength")
        if tll is not None:
            tll.text = str(int(tll.text or 1) + 1)
        ins, outs = pairs(el.get("inputs")), pairs(el.get("outputs"))
        write = bool(ins)
        diag = self.diag_of(el)
        node, _, src = self.instantiate("node/gRef/%s" % ("write" if write else "read"))
        term = node.find("termList")[0]
        dco = term.find("dco")
        pi = dco.find("paramIdx")
        if idx == 0 and pi is not None:
            dco.remove(pi)
        elif idx:
            if pi is None:
                pi = ET.SubElement(dco, "paramIdx")
            pi.text = str(idx)
        dco.find("typeDesc").text = "TypeID(%d)" % self.heap_tid(tree)
        # the gRef's label names the VI that OWNS the control, not the control: LabVIEW's own
        # local read "pseq.vi"; the control's name there was an insane GRefDCO {sub} and a crash
        lab = node.find("label/textRec/text")
        if lab is not None:
            lab.text = '"%s"' % self.vi_name           # raw: pylabview escapes nothing
        self.ends[(el.get("uid"), name)] = (term.get("uid"), diag)
        for _, net in outs:
            if net:
                self.net_type[net] = unlabel(tree)
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        self.report.append("Local Variable %r <- %s" % (name, src))

    def add_global(self, el):
        """A Global Variable: the same gRef node as a local, plus connectorTM - the global VI's
        pane - and the call link pair (VIVI + IUVI naming the node), as a subVI call has; the
        terminal is typed like the global's control and paramIdx is that control's position in
        the global VI's ddoList. Read off NI's Add to Project.vi (Localized Strings.vi)."""
        self.check_attrs(el, ("element", "target"))
        name = unescape(el.get("element") or "")
        target = unescape(el.get("target") or "")
        if self.resolver is None:
            self.resolver = resolve.Resolver()
        res = self.resolver.resolve(target, self.search_dirs, getattr(self, "caller_file", None))
        if "error" in res:
            raise Unsupported("Global Variable %s: %s" % (el.get("uid"), res["error"]))
        g = lvheap.Bundle(_extract_callee(res["path"]))
        if (g.main.find("LVSR/Section/Instrument").get("Type") or "") != "Global":
            raise Unsupported("Global Variable %s: %r is not a global VI" % (el.get("uid"), target))
        order = [x.get("uid") for x in (g.fp.find("root/ddoList") if g.fp.find("root/ddoList") is not None else [])]
        hit = None
        for f in g.fp.iter("SL__arrayElement"):
            if f.get("class") == "fPDCO" and vi_label(f.find("ddo")) == name:
                hit = f
                break
        if hit is None or hit.get("uid") not in order:
            raise Unsupported("Global Variable %s: %r has no control %r" % (el.get("uid"), target, name))
        idx = order.index(hit.get("uid"))
        e = lvheap.typeid_elements(hit)[0]
        tree = g.heap_type_tree(int(lvheap.TYPEID_RE.fullmatch(e.text.strip()).group(1)))
        conp = int(g.main.find("CONP/Section/TypeDesc").get("TypeID"))
        pane = g.tree(g.flat_of_consolidated(conp))
        ins, outs = pairs(el.get("inputs")), pairs(el.get("outputs"))
        write = any(n for _, n in ins)
        diag = self.diag_of(el)
        got = self.instantiate("node/gRef/global/read", own_uid=el.get("uid"))
        if got is None:
            raise Unsupported("no global variable part harvested")
        node, _, src = got
        term = node.find("termList")[0]
        dco = term.find("dco")
        if write:
            # a WRITING gRef: the terminal is a sink (term objFlags 0x8000) and its DCO drops
            # the output bit - the difference between the local read and write parts
            tf = term.find("objFlags")
            if tf is None:
                tf = ET.Element("objFlags")
                term.insert(0, tf)
            tf.text = str(int(tf.text or 0) | 0x8000)
            df = dco.find("objFlags")
            if df is not None:
                dco.remove(df)
        pi = dco.find("paramIdx")
        if idx == 0 and pi is not None:
            dco.remove(pi)
        elif idx:
            if pi is None:
                pi = ET.SubElement(dco, "paramIdx")
            pi.text = str(idx)
        dco.find("typeDesc").text = "TypeID(%d)" % self.heap_tid(tree)
        node.find("connectorTM").text = "TypeID(%d)" % self.heap_tid(pane)
        for x in node.iter("typeDesc"):
            x.attrib.pop("_t", None)
        lab = node.find("label/textRec/text")
        if lab is not None:
            lab.text = '"%s"' % os.path.basename(res["path"])
        self.ends[(el.get("uid"), name)] = (term.get("uid"), diag)
        for _, net in outs:
            if net:
                self.net_type[net] = unlabel(tree)
        link = self.links.setdefault(res["path"], dict(res, pane=pane, offsets=[]))
        link["offsets"].append(int(node.get("uid")))
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        self.report.append("Global Variable %r of %r <- %s" % (name, target, src))

    def add_feedback(self, el):
        """A Feedback Node is two heap nodes naming each other - hiddenFBNode (previous value =
        leftFeedback, initializer = initFeedback) and slaveFBInputNode (next value =
        rightFeedback) - built like a shift register. Both sit in the diagram's node and z
        lists and share their bounds."""
        self.check_attrs(el)
        in_loop = None
        if (el.get("uid_parent") or "root") != "root":
            # INSIDE A LOOP the initializer is not the hidden node's: LabVIEW moves initFeedback
            # into the LOOP's termList (a border terminal fed from outside) naming the loop in
            # iFeedbackLoop - read off NI's "Feedback Node - Building an Array.vi". Composed with
            # the initializer on the node it was "good to bad after compiling".
            p = self._by_uid.get(el.get("uid_parent"))
            in_loop = next((x for x in self.loops if x[1].owner is p), None) if p is not None else None
            if in_loop is None:
                raise Unsupported("Feedback Node %s: only at the top level or directly in a loop" % el.get("uid"))
        ins, outs = dict(pairs(el.get("inputs"))), dict(pairs(el.get("outputs")))
        # (an Element with no children is falsy, so no `a or b` here)
        tree = self.net_type.get(ins.get("initializer"))
        if tree is None:
            tree = self.net_type.get(ins.get("next value"))
        if tree is None and el.get("uid") in getattr(self, "sr_given", {}):
            # an UNINITIALIZED node whose next value is computed FROM its previous value (the
            # functional-global pattern) cannot be typed from its wires - the cycle - so it takes
            # the shift register's `srtype` hint after </VI> (request of 2026-11-28, point 8)
            tree = type_tree(self.sr_given[el.get("uid")])
        if tree is None:
            raise Unsupported("Feedback Node %s: its type is not known - wire its initializer, or for an "
                              "uninitialized one write <?lvmcp srtype uid=\"%s\" type=\"...\"?> after </VI>"
                              % (el.get("uid"), el.get("uid")))
        diag = self.diag_of(el)
        wrap, _, src = self.instantiate("node/feedback")
        hidden, slave = list(wrap)
        lvheap.set_typeids(wrap, [self.heap_tid(tree) for _ in lvheap.typeid_elements(wrap)])
        terms = {t.find("dco").get("class"): t for n in (hidden, slave) for t in n.find("termList")}
        keys = {"initializer": "initFeedback", "previous value": "leftFeedback", "next value": "rightFeedback"}
        for k, cls in keys.items():
            self.ends[(el.get("uid"), k)] = (terms[cls].get("uid"), diag)
        if not ins.get("initializer"):
            t = terms["initFeedback"]
            t.find("objFlags").text = str(int(t.findtext("objFlags") or 0) & ~0x8000)
        if in_loop is not None and ins.get("initializer"):
            # (an UNINITIALIZED node keeps initFeedback on itself, unwired, with no
            # iFeedbackLoop - NI's Moving Histogram PtByPt.vi; moved to the border it was
            # a broken VI, t102)
            loop, inner, outer = in_loop
            it = terms["initFeedback"]
            hidden.find("termList").remove(it)
            hidden.find("termList").set("elements", str(len(hidden.find("termList"))))
            loop.find("termList").append(it)
            loop.find("termList").set("elements", str(len(loop.find("termList"))))
            d = it.find("dco")
            if d.find("iFeedbackLoop") is None:
                ET.SubElement(d, "iFeedbackLoop", {"uid": loop.get("uid")})
            self.ends[(el.get("uid"), "initializer")] = (it.get("uid"), outer)
        for net in outs.values():
            if net:
                self.net_type[net] = tree
        # LabVIEW's own order: hidden then slave in nodeList, so slave above hidden in the z list
        for n in (hidden, slave):
            diag.nodes.append(n)
            diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": n.get("uid")}))
        # a diagram holding a feedback node carries objFlags bit 0x200 (a loop's inner diagram:
        # 0x800 -> 0xA00, measured); without it the VI was "good to bad after compiling"
        f = diag.el.find("objFlags")
        if f is None:
            f = ET.Element("objFlags")
            diag.el.insert(0, f)
        f.text = str(int(f.text or 0) | 0x200)
        self.fb_origin = getattr(self, "fb_origin", {})
        self.fb_origin[id(hidden)] = lvheap.parse_bounds(hidden.find("bounds").text)[:2]
        diag.placed.append((hidden, el))
        self.fb_pairs = getattr(self, "fb_pairs", []) + [(hidden, slave)]
        self.report.append("Feedback Node <- %s" % src)

    # ---- waveforms --------------------------------------------------------------------------
    def waveform_fields(self):
        """The fields a Float64 waveform bundles, as LabVIEW's waveform control lists them."""
        err = type_tree("cluster{bool.status,int32.code,string.source}", "error")
        return [type_tree("timestamp", "t0"), type_tree("double", "dt"),
                type_tree("array{double}", "Y"), err, type_tree("variant", "attributes")]

    def add_waveform_node(self, el):
        """Build Waveform and Get Waveform Components are Bundle/Unbundle By Name (nMux) on the
        waveform's fields, the node flagged 0x80000 on top (0xC0000 / 0xD0000, measured on an
        AIXML-generated VI); each field DCO carries <i>, t0 0, dt 1, Y 2, error 3, attributes 4."""
        name = unescape(el.get("_name"))
        # `fields` restates which fields the node shows; the terminals named in inputs/outputs
        # already say it, so it is accepted and cross-checked rather than refused
        self.check_attrs(el, ("fields",))
        build = name == "Build Waveform"
        diag = self.diag_of(el)
        node, _, src = self.instantiate("node/nMux/%s" % ("bundle" if build else "unbundle"), own_uid=el.get("uid"))
        for d in node.iter("dco"):
            for e in d.findall("inplace"):
                d.remove(e)
        fs = self.waveform_fields()
        labels = [f.get("Label") for f in fs]
        wtype = type_tree("doublewaveform")
        tl = node.find("termList")
        terms = list(tl)
        dl = node.find("dcoList")
        for c in list(dl):
            dl.remove(c)
        ins, outs = keyed(pairs(el.get("inputs"))), keyed(pairs(el.get("outputs")))
        if build:
            agg, cref, tpl = terms[0], terms[1], terms[2]
            for c in terms[2:]:
                tl.remove(c)
            agg.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(wtype)
            win = dict(ins).get("waveform")
            if not win:
                cref.find("objFlags").text = str(0x20040)   # no waveform wired, as Bundle's
            self.ends[(el.get("uid"), "waveform")] = (cref.get("uid"), diag)
            self.ends[(el.get("uid"), "output waveform")] = (agg.get("uid"), diag)
            built = []
            for k, net in ins:
                if k == "waveform":
                    continue
                if k not in labels:
                    raise Unsupported("Build Waveform %s: no field %r" % (el.get("uid"), k))
                idx = labels.index(k)
                t = self._term_from(tpl, unlabel(fs[idx]) if k != "Y" else fs[idx], flags=32832, index=idx)
                tl.append(t)
                ET.SubElement(dl, "SL__arrayElement", {"uid": t.find("dco").get("uid")})
                self.ends[(el.get("uid"), k)] = (t.get("uid"), diag)
                built.append((t, k))
            self._waveform_bundle_geometry(node, agg, [t for t, _ in built], [k for _, k in built])
            for _, net in outs:
                if net:
                    self.net_type[net] = wtype
        else:
            agg, tpl = terms[0], terms[1]
            for c in terms[1:]:
                tl.remove(c)
            agg.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(wtype)
            self.ends[(el.get("uid"), "waveform")] = (agg.get("uid"), diag)
            got = []
            for k, net in outs:
                if k not in labels:
                    raise Unsupported("Get Waveform Components %s: no field %r" % (el.get("uid"), k))
                idx = labels.index(k)
                t = self._term_from(tpl, fs[idx], index=idx)
                tl.append(t)
                ET.SubElement(dl, "SL__arrayElement", {"uid": t.find("dco").get("uid")})
                self.ends[(el.get("uid"), k)] = (t.get("uid"), diag)
                got.append((t, k))
                if net:
                    self.net_type[net] = unlabel(fs[idx])
            # one row per field, as Unbundle By Name: the part's two-row box left a single Y
            # over an empty second row (the user's report of 2026-10-16)
            self._nmux_geometry(node, agg, [t for t, _ in got], [k for _, k in got], bundle=False)
        f = node.find("objFlags")
        if f is None:
            f = ET.Element("objFlags")
            node.insert(0, f)
        f.text = str(int(f.text or 0) | 0x80000)
        tl.set("elements", str(len(tl)))
        dl.set("elements", str(len(dl)))
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        self.report.append("Node %r <- %s" % (name, src))

    # ---- template nodes: heap nodes harvested with each terminal named (harvest_templates.py)
    CA_OPS = {"Add": 0, "Multiply": 0x10000, "AND": 0x20000, "OR": 0x30000, "XOR": 0x40000}
    # Build Map, Build Cluster Array, Merge Signals: templates harvested from NI's examples on
    # 2026-12-10. Build Map on its three-pair template with the third pair unwired loaded BROKEN,
    # all three wired executable - the Concatenate Strings case below, so they grow and shrink too
    GROWABLE = {"Merge Errors", "Concatenate Strings", "Compound Arithmetic", "Format Into String",
                "Build Map", "Build Cluster Array", "Merge Signals"}
    # inputs that grow in PAIRS (key, value, key, value): restacked one kind at a time they overlap
    PAIRED_GROWABLE = {"Build Map"}

    def _templates(self, name):
        if not hasattr(self, "_tcache"):
            self._tcache = {}
            for k in self._keys("tnode/"):
                p = os.path.join(self.parts.d, k.replace("/", "__").replace(".", "_") + ".xml")
                root = ET.parse(p).getroot()
                self._tcache.setdefault(root.get("node"), []).append(
                    (k, root.get("ins").split("|") if root.get("ins") else [],
                     root.get("outs").split("|") if root.get("outs") else []))
        return self._tcache.get(name, [])

    @staticmethod
    def _restack_growable(node, tl, before, after):
        """A growable node's repeated inputs after cloning or removing some: one below the other
        at the template's pitch, what lies below them moved down (Format Into String's error out),
        what spans them (Compound Arithmetic's result) and the node itself as much taller.
        A clone is a copy of the last input, termBounds included, so without this a sixth input
        lay on top of the fifth and the node kept the five-input template's height: MP3 Parse
        Frames.vi's six-input AND drew five inputs with six wires (the user's screenshot,
        2026-11-04). Inputs the template does not stack evenly are left as they were."""
        if not before or len(after) == len(before):
            return

        def tb(t):
            e = t.find("dco/termBounds")
            return lvheap.parse_bounds(e.text) if e is not None and e.text else None

        old = [tb(t) for t in before]
        if any(b is None for b in old):
            return
        tops = [b[0] for b in old]
        pitch = (tops[1] - tops[0]) if len(tops) > 1 else old[0][2] - old[0][0]
        if pitch <= 0 or any(tops[i + 1] - tops[i] != pitch for i in range(len(tops) - 1)):
            return
        top, bottom = tops[0], old[-1][2]
        height = old[0][2] - old[0][0]
        delta = (len(after) - len(before)) * pitch
        for i, t in enumerate(after):
            b = tb(t)
            if b is None:
                continue
            t.find("dco/termBounds").text = lvheap.fmt_bounds((top + i * pitch, b[1], top + i * pitch + height, b[3]))
        for t in tl:
            if any(t is a for a in after):
                continue
            b = tb(t)
            if b is None:
                continue
            if b[0] >= bottom:
                t.find("dco/termBounds").text = lvheap.fmt_bounds((b[0] + delta, b[1], b[2] + delta, b[3]))
            elif b[0] <= top and b[2] >= bottom:
                t.find("dco/termBounds").text = lvheap.fmt_bounds((b[0], b[1], b[2] + delta, b[3]))
        b = lvheap.parse_bounds(node.find("bounds").text)
        node.find("bounds").text = lvheap.fmt_bounds((b[0], b[1], b[2] + delta, b[3]))

    def _clone_replace_chunks(self, node, tl, by_key, chunks):
        """Replace Array Subset's element groups 2..n, each a clone of group 1's terminals shifted
        down by one group (8 px per index, 8 for the element - 16 on a 1D array, measured on
        prep.vi's three groups), its `disabled` flag set per terminal (dco 0x10000, the term's
        sink bit 0x8000 clear, read off the 2D templates); dcoList, nChunks, the output array's
        terminal and the node grow with them."""
        ndims = sum(1 for b in chunks[0] if b.startswith("index"))
        step = 8 * (ndims + 1)
        dl = node.find("dcoList")
        order = ["new element/subarray", "index", "index (row)", "index (col)"]
        for k, chunk in enumerate(chunks[1:], 1):
            for base in chunk:
                if base not in chunks[0]:
                    raise Unsupported("Replace Array Subset: group %d has %r, group 1 has not" % (k + 1, base))
            # EVERY group carries every terminal of group 1, unwired where the document names
            # none: colorarraytopixmap.vi writes R, G, B from one index (the later groups follow
            # it), and groups with no index terminal at all KILLED LabVIEW on load (2026-10-23)
            for base in sorted(chunks[0], key=order.index):
                key, t_name = chunk.get(base, (None, chunks[0][base][1].replace("disabled ", "")))
                proto = by_key[chunks[0][base][0]]
                t = copy.deepcopy(proto)
                lvheap.renumber(t, self.alloc)
                if key is not None:
                    t.set("aixml", key)
                else:
                    t.attrib.pop("aixml", None)
                d = t.find("dco")
                f = int(d.findtext("objFlags") or 0)
                tf = int(t.findtext("objFlags") or 0)
                if base != "new element/subarray":
                    if t_name.startswith("disabled "):
                        f, tf = f | 0x10000, tf & ~0x8000
                    else:
                        f, tf = f & ~0x10000, tf | 0x8000
                if key is None:
                    tf &= ~0x8000          # nothing wired into it
                if d.find("objFlags") is not None:
                    d.find("objFlags").text = str(f)
                if t.find("objFlags") is not None:
                    t.find("objFlags").text = str(tf)
                b = lvheap.parse_bounds(d.find("termBounds").text)
                d.find("termBounds").text = lvheap.fmt_bounds((b[0] + k * step, b[1], b[2] + k * step, b[3]))
                tl.append(t)
                ET.SubElement(dl, "SL__arrayElement", {"uid": d.get("uid")})
                # an unwired one under a key no document can name, so the typing below gives it
                # the donor's index type like any other terminal
                by_key[key if key is not None else "~group %d %s" % (k, base)] = t
        dl.set("elements", str(len(dl)))
        node.find("nChunks").text = "%02X" % len(chunks)
        bottom = 17 + step * len(chunks)
        agg = by_key.get("output array")
        if agg is not None:
            b = lvheap.parse_bounds(agg.find("dco/termBounds").text)
            agg.find("dco/termBounds").text = lvheap.fmt_bounds((b[0], b[1], bottom, b[3]))
        b = lvheap.parse_bounds(node.find("bounds").text)
        node.find("bounds").text = lvheap.fmt_bounds((b[0], b[1], b[0] + bottom, b[3]))

    def _delete_from_array_rows(self, el):
        """A 2D Delete From Array as NI's export writes it - dimensions="2", `index (row)` and
        `disabled index (col)` - on the one 1D template there is: deleting ROWS is what that
        template does on a 2D array (it composed and loaded executable), so the row index becomes
        `index` and the disabled column index goes. Deleting COLUMNS (`disabled index (row)`,
        `index (col)`, NI's Read Tab-Delimited File.vi) has no template, and composed as rows it
        was a different VI - refused (2026-11-06)."""
        ins = pairs(el.get("inputs"))
        names = [unescape(t) for t, _ in ins]
        if el.get("dimensions") != "2" or "index (row)" not in names or "index (col)" in names:
            raise Unsupported("Delete From Array %s: only a 2D node that deletes ROWS has a template "
                              "(its indices: %s)" % (el.get("uid"), ", ".join(n for n in names if "index" in n)))
        # changed IN PLACE: diag_of() finds the element's diagram by identity
        kept = []
        for t, net in ins:
            n = unescape(t)
            if n == "disabled index (col)":
                if net:
                    raise Unsupported("Delete From Array %s: a wire into its disabled column index" % el.get("uid"))
                continue
            kept.append("%s:%s" % ("index" if n == "index (row)" else t, net or ""))
        el.set("inputs", ",".join(kept))
        del el.attrib["dimensions"]
        return el

    def add_template_node(self, el):
        """A node rebuilt from a harvested template whose terminals carry their AIXML names.
        The template must have the element's terminals; a growable node (Merge Errors,
        Concatenate Strings, Compound Arithmetic) gets more inputs by cloning one."""
        name = unescape(el.get("_name"))
        if name == "Delete From Array" and el.get("dimensions"):
            el = self._delete_from_array_rows(el)
        dims_node = name in ("Array Subset", "Replace Array Subset")
        self.check_attrs(el, ("operation", "inversions") if name == "Compound Arithmetic" else
                         ("dimensions",) if dims_node else ())
        ins, outs = keyed(pairs(el.get("inputs"))), keyed(pairs(el.get("outputs")))
        want_in = [k for k, _ in ins]
        want_out = [k for k, _ in outs]
        # A Replace Array Subset grown to several ELEMENT GROUPS (nChunks > 1: one node replacing
        # three elements, vi.lib's Native 3D Graph prep.vi) is matched against the one-group
        # template on its FIRST group and the others are cloned from it below. Group k is the
        # k-th terminal of each dimension, so NI's order (indices, element) and the heap's
        # (element, indices) both group alike, and `disabled` may differ per group
        chunks = []
        if name == "Replace Array Subset":
            seen = {}
            for (key, _), (t, net) in zip(ins, pairs(el.get("inputs"))):
                base = t.replace("disabled ", "")
                if base in ("new element/subarray", "index", "index (row)", "index (col)"):
                    i = seen.get(base, 0)
                    seen[base] = i + 1
                    while len(chunks) <= i:
                        chunks.append({})
                    chunks[i][base] = (key, t)
            if len(chunks) > 1:
                later = {key for c in chunks[1:] for key, _ in c.values()}
                want_in = [k for k in want_in if k not in later]
        best = None
        for key, t_in, t_out in self._templates(name):
            if dims_node and el.get("dimensions"):
                # a node of N dimensions has N index terminals (index, index#1 / index (row),
                # index (col)); NI's export says how many in `dimensions`
                if sum(1 for k in t_in if "index" in k) != int(el.get("dimensions")):
                    continue
            if not set(want_out) <= set(t_out):
                continue
            if set(want_in) <= set(t_in):
                score = len(t_in) - len(want_in)
                if name in self.GROWABLE and score:
                    # a LARGER growable template leaves its surplus inputs unwired, and that broke
                    # Concatenate Strings: five inputs on the six-input template loaded broken,
                    # all six wired loaded executable (2026-10-10, lvai_inventory.xml). Cloning
                    # from a smaller one is preferred; this stays the fallback.
                    score += 200
            elif name in self.GROWABLE and all(grow_base(k) in {grow_base(x) for x in t_in} for k in want_in):
                score = 100 + len(want_in) - len(t_in)        # clone inputs
            else:
                continue
            if best is None or score < best[0]:
                best = (score, key, t_in, t_out)
        if best is None:
            raise Unsupported("Node %r: no template with terminals %s" % (name, ", ".join(want_in + want_out)))
        _, key, t_in, t_out = best
        diag = self.diag_of(el)
        node, donor_types, src = self.instantiate(key, own_uid=el.get("uid"))
        for i, e in enumerate(lvheap.typeid_elements(node)):
            e.set("_t", str(i))
        for d in node.iter("dco"):
            for e in d.findall("inplace"):
                d.remove(e)
        tl = node.find("termList")
        by_key = {t.get("aixml"): t for t in tl if t.get("aixml")}
        if len(chunks) > 1:
            self._clone_replace_chunks(node, tl, by_key, chunks)
        # the template's repeated inputs, per kind, before any is cloned or removed: their
        # stacking is re-laid below (_restack_growable)
        grown = {}
        if name in self.GROWABLE:
            for kk, t in by_key.items():
                if kk in t_in:
                    grown.setdefault(grow_base(kk), []).append(t)
        # growable: clone the last input of the repeated kind until every wanted key exists
        for k in want_in:
            if k in by_key:
                continue
            base = grow_base(k)
            proto = [t for kk, t in by_key.items() if grow_base(kk) == base][-1]
            t = copy.deepcopy(proto)
            lvheap.renumber(t, self.alloc)
            t.set("aixml", k)
            tl.insert(list(tl).index(proto) + 1, t)
            dl = node.find("dcoList")
            if dl is not None:
                ET.SubElement(dl, "SL__arrayElement", {"uid": t.find("dco").get("uid")})
                dl.set("elements", str(len(dl)))
            by_key[k] = t
        # growable, the other way: a REPEATED input the element does not have (input 2 beside
        # input 1) is removed, never a singular optional one (initial string). Left in, it was an
        # unwired argument, and that broke the VI: NI's Graph Events.vi formats ONE input with no
        # format string and composed eBad on the two-input template, executable with input 2
        # removed (2026-10-11) - the Concatenate Strings case above, from the other side
        if name in self.GROWABLE:
            kept = {grow_base(k) for k in want_in}
            for k in [k for k in list(by_key) if k in t_in and k not in want_in]:
                base = grow_base(k)
                if base == k.split("#")[0] and "#" not in k and not re.search(r" \d+$", k):
                    continue
                if base not in kept:
                    continue
                t = by_key.pop(k)
                tl.remove(t)
                dl = node.find("dcoList")
                du = t.find("dco").get("uid") if t.find("dco") is not None else None
                if dl is not None and du is not None:
                    for e in [e for e in dl if e.get("uid") == du]:
                        dl.remove(e)
                    dl.set("elements", str(len(dl)))
        tl.set("elements", str(len(tl)))
        for base, before in grown.items():
            if name in self.PAIRED_GROWABLE:
                break
            self._restack_growable(node, tl, before, [t for kk, t in by_key.items() if grow_base(kk) == base])

        def donor(t):
            e = t.find("dco/typeDesc")
            return plain(lvheap.strip_label(donor_types[int(e.get("_t"))])) if e is not None and e.get("_t") else None

        types = {}
        for k, net in ins:
            types[k] = self.net_type.get(net) if net else None
        wired = [types[k] for k, _ in ins if types.get(k) is not None]
        for k, t in by_key.items():
            if types.get(k) is None:
                types[k] = donor(t)
        # outputs whose type follows the inputs
        arr = types.get("array")
        if name == "Compound Arithmetic":
            for k in want_out:
                types[k] = numeric_join(wired) if wired else types.get(k)
        elif name == "Initialize Array" and types.get("element") is not None:
            a = ET.Element("TypeDesc", {"Type": "Array", "Format": "inline"})
            for _ in [k for k in by_key if k.startswith("dimension size")]:
                ET.SubElement(a, "Dimension", {"Flags": "0x00FF", "FixedSize": "0xFFFFFF"})
            a.append(copy.deepcopy(unlabel(types["element"])))
            types["initialized array"] = a
        elif name in ("Array Subset", "Replace Array Subset", "Insert Into Array", "Delete From Array") and arr is not None:
            for k in ("subarray", "output array", "array w/ subset deleted"):
                types[k] = arr
            if name == "Delete From Array":
                lw = dict(ins).get("length")
                types["deleted portion"] = arr if lw else unlabel(elem_of(arr)) if arr.get("Type") == "Array" else arr
        elif name == "Scan From String":
            for k in list(by_key):
                if k.startswith("output "):
                    dv = types.get("default value " + k.split(" ", 1)[1])
                    if dv is not None:
                        types[k] = dv
        for k, t in by_key.items():
            # a terminal sharing another's DCO (an in-place pair: <dco uid=../>) has no type
            if types.get(k) is not None and t.find("dco/typeDesc") is not None:
                t.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(types[k])
        for e in node.iter("typeDesc"):
            e.attrib.pop("_t", None)
        if name == "Compound Arithmetic":
            op = el.get("operation") or "Add"
            if op not in self.CA_OPS:
                raise Unsupported("Compound Arithmetic operation %r is not composable yet" % op)
            f = node.find("objFlags")
            if f is None:
                f = ET.Element("objFlags")
                node.insert(0, f)
            f.text = str((int(f.text or 0) & ~0x70000) | self.CA_OPS[op])
            # inversions: one entry per terminal, the OUTPUT first, then the inputs in order
            inv = (el.get("inversions") or "").split(",")
            order = ["result"] + [k for k in want_in]
            for k, flag in zip(order, inv):
                t = by_key.get(k)
                if t is None:
                    continue
                d = t.find("dco")
                f = d.find("objFlags")
                v = int(f.text) if f is not None else 0
                v = (v | 0x10000) if flag.strip() == "i" else (v & ~0x10000)
                if f is None and v:
                    f = ET.Element("objFlags")
                    d.insert(0, f)
                if f is not None:
                    if v:
                        f.text = str(v)
                    else:
                        d.remove(f)
        for k, t in by_key.items():
            self.ends[(el.get("uid"), k)] = (t.get("uid"), diag)
            t.attrib.pop("aixml", None)
            f = t.find("objFlags")
            if k in dict(ins) and f is not None:
                # bit 0x8000 marks a wired input (the reader's sink test)
                v = int(f.text or 0)
                f.text = str(v | 0x8000 if dict(ins)[k] else v & ~0x8000)
        for k, net in outs:
            if net and types.get(k) is not None:
                self.net_type[net] = unlabel(types[k])
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        self.report.append("Node %r <- template %s (%s)" % (name, key, src))

    # ---- structures ----------------------------------------------------------------------
    def add_loop(self, el):
        """A While Loop: the harvested shell keeps its counter `i` (lCnt) and its stop
        terminal (lTst); every tunnel, shift register and inner node of the DONOR is removed,
        one plain input and one plain output tunnel are kept as templates.

        Measured on NI's BUIP_Get_ProjItemRef_From_Path.vi: a tunnel is ONE lpTun DCO whose
        termList names [inner terminal, outer terminal]; the outer terminal sits in the loop's
        own termList, the inner one in the inner diagram's sRN with a bare <dco uid=lpTun/>.
        A plain input tunnel's DCO has objFlags 2048, a plain output's 2049 (bit 0 = output);
        an INDEXING tunnel adds TunnelType 01 and an innerLpTunDCO and is not composed yet."""
        kind = {"While Loop": "whileLoop", "For Loop": "forLoop"}.get(el.get("_name"))
        if kind is None:
            raise Unsupported("structure %r is not composable yet" % el.get("_name"))
        parent = self.diag_of(el)
        shell = "struct/%s" % kind
        if kind == "forLoop" and any(c.tag == "Condition" for c in el):
            # a For Loop with a conditional terminal is a shell of its own, carrying lTst beside
            # its N (NI's build of tests/t198_for_loop_conditional.xml, 2026-10-30)
            shell = "struct/forLoop/conditional"
        loop, donor_types, src = self.instantiate(shell, own_uid=el.get("uid"))
        for i, e in enumerate(lvheap.typeid_elements(loop)):
            e.set("_t", str(i))     # so pruning below cannot misalign donor types
        inner = Diagram(loop.find("diagramList/SL__arrayElement[@class='diag']"), owner=el)
        # A While Loop has a stop terminal (lTst); a For Loop has none and counts to N instead:
        # its loopLimitDCO names an lMax DCO whose termList is [inner N, outer N], the outer
        # terminal sitting on the loop's border beside the tunnels (TDMS Advanced Synchronous
        # Write.vi). Both keep their counter `i` (lCnt).
        lcnt, ltst = loop.find("loopIndexDCO"), loop.find("loopTestDCO")
        keep = {lcnt.find("termList")[0].get("uid")}
        if ltst is not None:
            keep.add(ltst.find("termList")[0].get("uid"))
            cond = next((c for c in el if c.tag == "Condition"), None)
            if cond is not None and cond.get("value") != "stop":
                # Continue if True: NI writes the Condition with no value (vi2aixml reads it so
                # since 2026-10-15); composed as Stop if True, such a loop ran inverted
                flags = ltst.find("objFlags")
                flags.text = str(int(flags.text or 0) & ~LOOP_STOP_IF_TRUE)
        lmax_outer = lmax_inner = None
        if loop.find("loopLimitDCO") is not None:
            lmax_uid = loop.find("loopLimitDCO").get("uid")
            for t in loop.find("termList"):
                if t.find("dco") is not None and t.find("dco").get("uid") == lmax_uid:
                    lmax_outer = t
            if lmax_outer is None:
                raise Unsupported("For Loop shell has no N terminal on its border")
            inner_n, _ = [x.get("uid") for x in lmax_outer.find("dco/termList")]
            keep.add(inner_n)
            lmax_inner = inner_n
        inner_by_dco = {t.find("dco").get("uid"): t for t in inner.srn_terms
                        if t.find("dco") is not None}
        for lst in (loop.find("termList"), loop.find("tunnelList"), loop.find("srDCOList"),
                    inner.signals):
            for c in list(lst):
                if c is not lmax_outer:
                    lst.remove(c)
        for c in list(inner.srn_terms):
            if c.get("uid") not in keep:
                inner.srn_terms.remove(c)
        for c in list(inner.nodes):
            if c.get("class") != "sRN":
                inner.nodes.remove(c)
        for c in list(inner.z):
            if c.get("uid") not in keep and c.get("class") != "attachment":
                inner.z.remove(c)
        # the counter and the stop terminal keep their donor types (int32, boolean)
        for e in lvheap.typeid_elements(loop):
            tree = plain(lvheap.strip_label(donor_types[int(e.get("_t"))]))
            e.text = "TypeID(%d)" % self.heap_tid(tree)
            del e.attrib["_t"]
        workers = getattr(self, "parallel_loops", {}).get(el.get("uid"))
        if workers is not None:
            self._parallel_for(el, loop, inner, lmax_inner, workers)
        parent.nodes.append(loop)
        parent.z.insert(0, ET.Element("SL__arrayElement", {"uid": loop.get("uid")}))
        parent.placed.append((loop, el))
        self.diagrams[el.get("uid")] = inner
        self.loops.append((loop, inner, parent))
        self.ends[(el.get("uid"), "count")] = (lcnt.find("termList")[0].get("uid"), inner)
        if ltst is not None:
            self.ends[(el.get("uid"), "stop")] = (ltst.find("termList")[0].get("uid"), inner)
        if lmax_outer is not None:
            self.ends[(el.get("uid"), "N")] = (lmax_outer.get("uid"), parent)
            self.ends[(el.get("uid"), "maxout")] = (lmax_inner, inner)
            if el.get("maxout"):
                self.net_type[el.get("maxout")] = ET.Element("TypeDesc", {"Type": "NumInt32", "Prop1": "0", "Format": "inline"})
        count = el.get("count") or ""
        if count:
            self.net_type[count] = ET.Element("TypeDesc", {"Type": "NumInt32", "Prop1": "0", "Format": "inline"})
        self.report.append("Structure %r <- %s" % (el.get("_name"), src))

    def _parallel_for(self, el, loop, inner, lmax_inner, workers):
        """`<?lvmcp parallel uid=".." workers="N"?>` after </VI> - OUR extension, NI's AIXML has no
        spelling for it and its export drops it - enables loop iteration parallelism with N generated instances
        and the P terminal left unwired (LabVIEW then uses the CPU count, capped at N). The shape
        is NI's own, read off its Parallel For Loop examples (2026-10-27): a `parForWorkers` DCO
        on the loop's border whose termList is [inner, outer], the inner terminal on the loop
        diagram's sRN (objFlags 0x20000), `<ParForWorkers uid=DCO/>` after the
        ConditionDCOList, ParForNumStaticWorkers in hex, and an int32 type."""
        if el.get("_name") != "For Loop":
            raise Unsupported("Structure %s: parallel is a For Loop setting" % el.get("uid"))
        try:
            workers = int(workers)
        except ValueError:
            raise Unsupported("For Loop %s: workers=%r is not a number of instances"
                              % (el.get("uid"), workers))
        if not 1 <= workers <= 255:
            raise Unsupported("For Loop %s: workers=%d is outside 1..255" % (el.get("uid"), workers))
        t_out, d_p, t_in = self.alloc(), self.alloc(), self.alloc()
        tid = "TypeID(%d)" % self.heap_tid(type_tree("int32"))
        term = ET.Element("SL__arrayElement", {"class": "term", "uid": str(t_out)})
        ET.SubElement(term, "objFlags").text = "64"
        dco = ET.SubElement(term, "dco", {"class": "parForWorkers", "uid": str(d_p)})
        tl = ET.SubElement(dco, "termList", {"elements": "2"})
        ET.SubElement(tl, "SL__arrayElement", {"uid": str(t_in)})
        ET.SubElement(tl, "SL__arrayElement", {"uid": str(t_out)})
        ET.SubElement(dco, "typeDesc").text = tid
        ET.SubElement(dco, "dcoFiller").text = "512"
        ET.SubElement(dco, "termBounds").text = "(34, 0, 50, 16)"
        ET.SubElement(dco, "termBMPs").text = "2"
        loop.find("termList").append(term)
        loop.find("termList").set("elements", str(len(loop.find("termList"))))
        it = ET.Element("SL__arrayElement", {"class": "term", "uid": str(t_in)})
        ET.SubElement(it, "objFlags").text = "131072"
        ET.SubElement(it, "dco", {"uid": str(d_p)})
        srn = inner.srn_terms
        after = next((i for i, t in enumerate(srn) if t.get("uid") == lmax_inner), len(srn) - 1)
        srn.insert(after + 1, it)
        srn.set("elements", str(len(srn)))
        trailer = list(loop)
        cond = loop.find("ConditionDCOList")
        if cond is None or loop.find("ParForNumStaticWorkers") is None:
            raise Unsupported("For Loop shell has no ParFor trailer")
        loop.insert(trailer.index(cond) + 1, ET.Element("ParForWorkers", {"uid": str(d_p)}))
        loop.find("ParForNumStaticWorkers").text = "%02X" % workers
        self.report.append("For Loop %s: iteration parallelism, %d instances" % (el.get("uid"), workers))

    def _library_qualified(self, res, callee):
        """A callee found by its bare name that is a LIBRARY MEMBER - its own LIBN says so - is
        linked under its full qualified name, as an explicitly qualified target is: the bare name
        made LabVIEW relink the call while the caller loaded, and the repair of OTHER wires in that
        frame then failed - "Bad edge will not be added to wire", "Cannot find terminal hotpoint" -
        on NI's Dual Mode Thermometer facade calling its library's F to C.vi (2026-10-11)."""
        if res.get("kind") not in ("sibling", "near the caller", "bare name") or len(res.get("qual") or []) != 1:
            return res
        libs = [l.text.strip() for l in callee.main.findall("LIBN/Section/Library") if (l.text or "").strip()]
        if not libs:
            return res
        # the library file: beside the member, or in a folder above it (a library's members may
        # sit in its subfolders)
        d = os.path.dirname(os.path.abspath(res["path"]))
        owner = None
        for _ in range(4):
            cand = os.path.join(d, libs[-1])
            if resolve.exists(cand):
                owner = cand
                break
            d = os.path.dirname(d)
        if owner is None:
            return res
        return dict(res, qual=libs + res["qual"], kind="library member", owner=owner,
                    lib_ref=self.resolver.ref(owner, getattr(self, "caller_file", None)))

    def _class_in_library(self, res):
        """A class member named WITHOUT its library (`Heater.lvclass:Read Setpoint.vi` for a class
        in Heater.lvlib) gets the library in front, read off the class file's own
        NI.Lib.ContainingLib - LabVIEW names every link of such a class with the library first,
        and a link missing it names a class that does not exist."""
        if res.get("kind") != "class member":
            return res
        qual = list(res.get("qual") or [])
        if len(qual) < 2 or qual[0].lower().endswith(".lvlib"):
            return res
        try:
            real = resolve.materialize(res["owner"])
            root = ET.parse(real).getroot() if real else None
        except (OSError, ET.ParseError):
            root = None
        lib = None
        for prop in (root.iter("Property") if root is not None else []):
            if prop.get("Name") == "NI.Lib.ContainingLib" and (prop.text or "").strip():
                lib = prop.text.strip()
        return dict(res, qual=[lib] + qual) if lib else res

    def add_call_parent(self, el):
        """CALL PARENT CLASS METHOD, as NI's export writes it: a Node with no target, inside a class
        member. In the heap a call of the SAME method of the PARENT class, node class
        callParentDynIUse instead of dynIUse, its DyOM link to the parent's method with
        APILinkCallParentNodes 2 - NI's Native 3D Graph Line.lvclass:prep.vi calling Base
        Datatype.lvclass:prep.vi. The parent is the class file's `Parent` item (the class
        itself, not an interface: a member with an interface parent calls no parent). Terminals
        named after this VI's own labels, where they differ from the parent's, are matched by
        pane position (2026-10-22)."""
        owner = getattr(self, "class_member_of", None)
        if not owner:
            raise Unsupported("Node %s: a Call Parent Class Method outside a class member" % el.get("uid"))
        if self.resolver is None:
            self.resolver = resolve.Resolver()
        owners = self.resolver._owner_files(owner[-1], self.search_dirs)
        if not owners:
            raise Unsupported("Node %s: class %s not found" % (el.get("uid"), ":".join(owner)))
        cls_file = resolve.materialize(owners[0]) or owners[0]
        parent = None
        cls_root = ET.parse(cls_file).getroot()
        for item in cls_root.iter("Item"):
            if item.get("Type") != "Parent" or not item.get("URL"):
                continue
            url = item.get("URL")
            if url.startswith("/<"):
                anchor, _, rest = url[1:].partition("/")
                cand = next((os.path.normpath(os.path.join(d, *rest.split("/"))) for a, d in self.resolver.roots
                             if a == anchor), None)
            else:
                cand = os.path.normpath(os.path.join(owners[0], *url.split("/")))
            if cand and resolve.exists(cand):
                try:
                    is_iface = any(p.get("Name") == "NI.LVClass.IsInterface" and (p.text or "").strip().lower() == "true"
                                   for p in ET.parse(resolve.materialize(cand) or cand).getroot().iter("Property"))
                except (OSError, ET.ParseError):
                    is_iface = False
                if not is_iface:
                    parent = cand
                    break
        # A class file written before the Parent item existed (LabVIEW 2019 and older, issue #177:
        # 2019's Coffee Shop.lvclass; MGI's Special Monitor.lvclass, LVVersion 13008000, ships with
        # LabVIEW 2026) names its parent only in the encoded NI.LVClass.ParentClassLinkInfo. That
        # record is ONE parent, the last .lvclass it spells - as LvClass.Ancestors reads it. Such a
        # file predates interfaces, so the parent is a class.
        parent_name = os.path.basename(parent) if parent else _parent_from_link_info(cls_root)
        if parent_name is None:
            raise Unsupported("Node %s: %s names no parent class - neither a Parent item nor "
                              "NI.LVClass.ParentClassLinkInfo in %s" % (el.get("uid"), ":".join(owner), owners[0]))
        target = "%s:%s" % (parent_name, self.vi_name.split(":")[-1])
        res = self.resolver.resolve(target, self.search_dirs, getattr(self, "caller_file", None))
        if "error" in res:
            raise Unsupported("Node %s: the parent method %s - %s" % (el.get("uid"), target, res["error"]))
        callee = lvheap.Bundle(_extract_callee(res["path"]))
        parent_at = {}
        for fpdco in callee.fp.iter("SL__arrayElement"):
            if fpdco.get("class") == "fPDCO" and fpdco.find("ddo") is not None:
                con = int(fpdco.findtext("conNum") or 0)
                if con >= 0:
                    parent_at[con] = vi_label(fpdco.find("ddo"))
        own_at = {unescape(e.get("_name") or ""): int(e.get("conIdx")) for e in self._elements
                  if e.tag in ("Control", "Indicator") and e.get("conIdx") is not None}
        known = set(parent_at.values())
        renamed = {}

        def translate(spec):
            out = []
            for tname, net in pairs(spec):
                new = tname
                if tname not in known and tname in own_at and own_at[tname] in parent_at:
                    new = parent_at[own_at[tname]]
                    renamed[new] = tname
                out.append("%s:%s" % ("".join("\\%02X" % ord(c) if c in ",:\\" else c for c in new), net or ""))
            return ",".join(out)
        call = ET.Element("Call", {"uid": el.get("uid"), "uid_parent": el.get("uid_parent"), "target": target,
                                   "inputs": translate(el.get("inputs")), "outputs": translate(el.get("outputs"))})
        self._call_parent = True
        try:
            self.add_call(call)
        finally:
            self._call_parent = False
        for new, old in renamed.items():
            for key in (new, new + "\x00out"):
                if (el.get("uid"), key) in self.ends:
                    self.ends[(el.get("uid"), key.replace(new, old, 1))] = self.ends[(el.get("uid"), key)]
        # the CLASS output follows the dynamic input: it carries the calling class, not the
        # parent - Line.lvclass:prep.vi unbundles Line's own fields off it (X Vector ...), and
        # typed by Base Datatype the Unbundle found no field at all
        own = class_ref_type(":".join(owner))
        for _, net in pairs(el.get("outputs")):
            t = self.net_type.get(net) if net else None
            if t is not None and typedef_inner(t).get("RefType") == "UDClassInst":
                self.net_type[net] = own

    def add_call(self, el):
        """A subVI call, composed from the CALLEE'S OWN FILE - no LabVIEW, no gRPC.

        The callee is read through pylabview: its pane Function type (CONP), its pattern
        (conPane/conId) and, per slot, the label of the control wired there. Measured on NI's
        Acquire Array of Waveforms (simulated).vi: the caller holds an IDENTICAL copy of the
        callee's CONP type; the iUse node has one terminal per pane slot, typed with the
        callee's labelled slot type (Void where unused), an input carrying term objFlags 0x8000
        and dco objFlags 0x200, an output dco objFlags 0x201; connectorTM is the pane type.
        The link lives twice - VIVI in the VI's link block and IUVI in the diagram's, the
        latter naming the node by uid in LinkOffsetList - with a path relative to the CALLER
        FILE: ["", "<name>.vi"] for a sibling, TpVal 1."""
        # A polymorphic call names its parent in `target` and the member it adapted to in
        # `instance`; calling the instance directly is the same diagram with the choice fixed.
        target = unescape(el.get("instance") or el.get("target") or "")
        if target.lower().endswith(".xnode") and el.get("uid") in getattr(self, "xnode_given", {}) \
                and os.environ.get("AIXML2VI_TRY_XNODE") == "1":
            # NOT ON BY DEFAULT: composed from the carried node, an Error Ring KILLED LabVIEW on
            # load once its icon (DSIM) came along, and loaded broken ("VI has an error of type
            # 200") without it - with the node, its links and its image byte-equal to the
            # original's (2026-11-08, docs/aixml-backends.md). Opened for a measurement only
            return self.add_xnode(el)
        if target.lower().endswith(".xnode"):
            # an XNODE, as NI's export and our reader write one: its node holds the code the
            # XNode generated, which nothing here composes yet
            raise Unsupported("Call %s: %s is an XNode - not composable yet%s" % (
                el.get("uid"), target,
                # lvai_generate_vi places these through a stand-in and LabVIEW's Replace (XNodeCalls.cs)
                "; lvai_generate_vi places it" if target.lower() in ("match regular expression.xnode",) else ""))
        if self.resolver is None:
            self.resolver = resolve.Resolver()
        res = self.resolver.resolve(target, self.search_dirs, getattr(self, "caller_file", None))
        link = getattr(self, "call_links", {}).get(el.get("uid"))
        if link and ":" not in target:
            # the file the ORIGINAL call linked, from the reader's <?lvmcp calllink?>: a bare name
            # resolves to the first namesake the installation has, and MGI's Set Combobox Value.vi
            # calls MGI's Compare Two Paths.vi, not NI's (the XControl sweep, 2026-10-23)
            cands = [getattr(self, "caller_file", None)] + [os.path.join(d, "caller.vi") for d in self.search_dirs]
            lp = self.resolver.linked_file(link[0], link[1], cands)
            if lp and os.path.basename(lp).lower() == target.split(":")[-1].lower() and                     os.path.normcase(lp) != os.path.normcase(res.get("path") or ""):
                res = {"path": lp, "qual": [target], "path_ref": self.resolver.ref(lp, getattr(self, "caller_file", None)),
                       "lib_ref": None, "kind": "linked"}
        if "error" in res and link and "CHANNEL template" in res["error"] and link[1][:2] == ["<extravilib>", "ChannelInstances"]:
            if self.target_major is not None and self.target_major < NEWER_THAN_TARGET["channel wire"]:
                raise Unsupported("Call %s: a channel wire is LabVIEW 20%02d and later, and this VI is "
                                  "written for LabVIEW 20%02d" % (el.get("uid"), NEWER_THAN_TARGET["channel wire"],
                                                                  self.target_major))
            # a CHANNEL call: NI's export names the template (Stream.lvlib:Write.vi), and the
            # reader's calllink the INSTANCE the original linked - <extravilib>/ChannelInstances/
            # Stream-i32/Write.vi, which LabVIEW generated per wire type. Where that instance is on
            # this machine it is called, as the original does (2026-11-07)
            cands = [getattr(self, "caller_file", None)] + [os.path.join(d, "caller.vi") for d in self.search_dirs]
            lp = self.resolver.linked_file(link[0], link[1], cands)
            if lp and os.path.isfile(lp) and len(link[1]) >= 4:
                # A channel ENDPOINT ON THE PANEL is the instance's `)Channel.ctl` typedef around a
                # queue refnum; NI's export and the reader write it as the bare ref{Queue}{T}, and
                # composed so it does not wire to the instance's terminal (`two terminals of
                # different types`, 18 of 20 broken channel examples). Refused until the composer
                # binds that typedef; a VI whose channels stay on its diagram composes and runs
                panel_refs = [e for e in self.doc.iter() if e.tag in ("Control", "Indicator")
                              and (e.get("type") or "").replace(" ", "").startswith("ref{Queue}")]
                if panel_refs:
                    raise Unsupported("Call %s: a channel endpoint on the panel (%r) is the instance's "
                                      ")Channel.ctl typedef, which AIXML writes as a bare queue refnum - "
                                      "not composable yet" % (el.get("uid"), unescape(panel_refs[0].get("_name") or "")))
                inst_dir = os.path.dirname(os.path.dirname(lp))
                qual = "%s.lvlib:%s" % (link[1][2], link[1][-1])
                res = self.resolver.resolve(qual, [inst_dir] + list(self.search_dirs), getattr(self, "caller_file", None))
        if "error" in res:
            raise Unsupported("Call %s: %s" % (el.get("uid"), res["error"]))
        path = res["path"]
        if (path.lower().endswith(".vim") and self.target_major is not None
                and self.target_major < NEWER_THAN_TARGET["malleable VI"]):
            raise Unsupported("Call %s: %s is a malleable VI, LabVIEW 20%02d and later, and this VI is "
                              "written for LabVIEW 20%02d" % (el.get("uid"), os.path.basename(path),
                                                              NEWER_THAN_TARGET["malleable VI"], self.target_major))
        diag = self.diag_of(el)
        callee = lvheap.Bundle(_extract_callee(path))
        res = self._library_qualified(res, callee)
        res = self._class_in_library(res)
        conp = int(callee.main.find("CONP/Section/TypeDesc").get("TypeID"))
        # dynamic dispatch is a PANE property: a terminal whose Flags carry 0x8000
        # (Infra/PaneDispatch.cs, measured against NI's IsStaticMethod) - the LVSR flag stays
        # unset on a wizard-made accessor that dispatches dynamically
        dynamic = (callee.main.find("LVSR/Section/Execution").get("DynamicDispatch") == "1"
                   or any(int(s.get("ref.Flags") or "0", 16) & 0x8000
                          for s in callee.tree(callee.flat_of_consolidated(conp)) if s.tag == "TypeDesc"))
        if dynamic:
            # A DYNAMIC-DISPATCH call (2026-10-11): the same call node as a static one, class
            # dynIUse, with one dynLink child; its link is a DyOM naming that child, beside VIPI
            # records for the class and the method - read off LabVIEW's own saves of test VIs
            # calling a class's accessors and methods (write_links). A class inside a LIBRARY
            # qualifies its names one level deeper - [Heater.lvlib, Heater.lvclass, member],
            # read off LabVIEW's saves of Caraya tests on Heater.lvlib:Heater.lvclass
            # (2026-10-17); this refused it until then.
            if res.get("kind") != "class member" or len(res.get("qual") or []) < 2:
                raise Unsupported("Call %s: %r is a dynamic-dispatch method this composer cannot "
                                  "link (not found as a member of a .lvclass)" % (el.get("uid"), target))
        # a STATIC class member (Caraya's Define Test.vi) stays an ordinary call with an IUVI that
        # names the class in VILSPathRef - composed and run that way since Phase 3
        pane = callee.tree(callee.flat_of_consolidated(conp))
        slots = [c for c in pane if c.tag == "TypeDesc"]
        con_id = int(callee.fp.findtext("root/conPane/conId"))
        geo = self.pane_geometry.get(con_id, {})
        name_at = {}
        required_at = set()
        for fpdco in callee.fp.iter("SL__arrayElement"):
            if fpdco.get("class") == "fPDCO":
                con = fpdco.findtext("conNum")
                con = 0 if con is None else int(con)
                if con >= 0:
                    name_at[con] = vi_label(fpdco.find("ddo"))
                    if int(fpdco.findtext("objFlags") or 0) & 0x80:
                        required_at.add(con)
        # the pane's own `cons` list decides the slot when a control carries no conNum (absent
        # reads as 0): lvStorage.llb's _L_localizedStrings.vi put its input on slot 0 beside the
        # output that way, and the call found no input at all. Sparse, as vi2aixml.callee_slots
        # reads it - an entry carries index= only where it jumps
        dcos = {e.get("uid"): e for e in callee.fp.iter("SL__arrayElement") if e.get("class") == "fPDCO"}
        cons = next(callee.fp.iter("cons"), None)
        cursor = 0
        for c in (cons if cons is not None else []):
            if c.get("index") is not None:
                cursor = int(c.get("index"))
            cd = c.find("ConnectionDCO")
            f = dcos.get(cd.get("uid")) if cd is not None else None
            if f is not None and f.find("ddo") is not None:
                name_at[cursor] = vi_label(f.find("ddo"))
            cursor += 1
        got = self.instantiate("iuse/node", own_uid=el.get("uid"))
        if got is None:
            raise Unsupported("no call-node part harvested")
        node, _, src = got
        tl = node.find("termList")
        tpl = {}
        for t in tl:
            d = t.find("dco")
            f = int(d.findtext("objFlags") or 0)
            kind = "out" if f & 1 else "in" if t.findtext("objFlags") == "32768" else "none"
            tpl.setdefault(kind, t)
        for kind in ("in", "out", "none"):
            if kind not in tpl:
                raise Unsupported("call-node part lacks a %s terminal" % kind)
        for c in list(tl):
            tl.remove(c)
        # inputs and outputs apart: a pane may label an input and an output alike (out_key)
        by_dir = {"in": {}, "out": {}}
        for i, slot in enumerate(slots):
            flags = int(slot.get("ref.Flags") or "0", 16)
            kind = "none" if slot.get("Type") == "Void" else "out" if flags & 0x100 else "in"
            t = copy.deepcopy(tpl[kind])
            lvheap.renumber(t, self.alloc)
            dco = t.find("dco")
            pi = dco.find("paramIdx")
            if i == 0 and pi is not None:
                dco.remove(pi)
            elif i > 0:
                if pi is None:
                    pi = ET.SubElement(dco, "paramIdx")
                pi.text = str(i)
            if i in geo and dco.find("termBounds") is not None:
                dco.find("termBounds").text = lvheap.fmt_bounds(geo[i])
            if kind == "in" and i in required_at and dco.find("objFlags") is not None:
                # an input the CALLEE marks required: DCO objFlags 0x80 where a recommended one
                # has 0x200 - NI's converter's build of Get Item Info.vi's export, 2026-10-10.
                # Matches NI's file; the A/B with 0x200 there loads executable too.
                dco.find("objFlags").text = str((int(dco.findtext("objFlags")) & ~0x280) | 0x80)
            slot_type = copy.deepcopy(slot)
            for k in [k for k in slot_type.attrib if k.startswith("ref.")]:
                del slot_type.attrib[k]
            dco.find("typeDesc").text = "TypeID(%d)" % self.heap_tid(slot_type)
            tl.append(t)
            if kind != "none" and i in name_at:
                by_dir[kind][name_at[i]] = (t, lvheap.strip_label(slot_type))
        # one terminal per slot of the CALLEE'S pattern: 16 on 4833 - the count must follow, or
        # the node keeps the donor's 12 and LabVIEW calls the caller broken (measured)
        tl.set("elements", str(len(tl)))
        node.find("connectorTM").text = "TypeID(%d)" % self.heap_tid(pane)
        # LabVIEW's own call node (AIXML-generated caller of a 4833 VI) carries objFlags 512;
        # the 4815 donor's 640 adds a bit LabVIEW did not write there
        node.find("objFlags").text = "512"
        for part in node.iter("label"):
            if part.find("textRec/text") is not None:
                part.find("textRec/text").text = '"%s"' % target.split(":")[-1]
                break
        listed = {"in": [], "out": []}
        for direction, attr in (("in", "inputs"), ("out", "outputs")):
            other = by_dir["out" if direction == "in" else "in"]
            for tname, net in pairs(el.get(attr)):
                if tname in by_dir[direction]:
                    listed[direction].append((tname, net))
                elif net is None and tname in other:
                    continue        # listed on the wrong side and unwired: nothing to place
                elif net is None:
                    # listed, unwired, and not on this callee's pane: a terminal a NEWER release of
                    # the callee added. Clear Errors.vi's `specific error code to clear` is not on
                    # LabVIEW 2020's, so the AF hook helpers would not compose there (B10, 2026-10-30)
                    continue
                else:
                    raise Unsupported("Call %r has no %s %r on its pane (has: %s)"
                                      % (target, "input" if direction == "in" else "output", tname,
                                         ", ".join(sorted(set(by_dir["in"]) | set(by_dir["out"])))))
        wired_in = {tname for tname, net in listed["in"] if net}
        for i in sorted(required_at):
            if name_at.get(i) in by_dir["in"] and name_at[i] not in wired_in:
                # NI's validation: "required input 'X' is not wired" - LabVIEW breaks the caller
                self.wiring_faults.append("Call %r: required input %r is not wired"
                                          % (target, name_at[i]))
        for tname, net in listed["in"]:
            if net:
                self.sink_checks.append(("Call %r input %r" % (target, tname), net,
                                         by_dir["in"][tname][1]))
            # its OWN name: as `src` it overwrote the part's source, and the report line below
            # printed a wire type (`<Element 'TypeDesc' at 0x...>`) or `None` as where the Call
            # came from - reported by the pump-station cold build, 2026-11-01
            wired = (getattr(self, "net_bound", {}).get(net) or self.net_type.get(net)) if net else None
            t, want = by_dir["in"][tname]
            dot = call_input_dot(wired, want)
            if dot is not None:
                # a PLAIN value into a TYPEDEF terminal is a coercion: term objFlags 0x40000 (the
                # dot) and dsw 1024, as NI's converter wrote a uint64 control into
                # mxLvGetProjectPath.vi's `Item` (ItemRef.ctl); a typedef into a plain sink - the
                # same Item into the uint64 indicator - carries no dot there. Matches NI's file,
                # repairs nothing: measured 2026-10-10 as an A/B, the VI loads executable without
                # it (that VI's FATAL "Insane Wire" was out_key's shared terminal). A number into
                # another representation and anything into a variant too, dsw 2048 (call_input_dot).
                f = t.find("objFlags")
                if f is None:
                    f = ET.Element("objFlags")
                    t.insert(0, f)
                f.text = str(int(f.text or 0) | 0x40000)
                dco = t.find("dco")
                dsw = dco.find("dsw")
                if dsw is None:
                    dsw = ET.Element("dsw")
                    dco.insert(list(dco).index(dco.find("typeDesc")) + 1, dsw)
                dsw.text = str(dot)
        for tname, net in listed["out"]:
            if net:
                self.net_type[net] = by_dir["out"][tname][1]
        self._adapt_class_terminals(by_dir, listed, static=not dynamic)
        for tname, (t, _) in by_dir["in"].items():
            self.ends[(el.get("uid"), tname)] = (t.get("uid"), diag)
        for tname, (t, _) in by_dir["out"].items():
            self.ends[(el.get("uid"), out_key(el, tname))] = (t.get("uid"), diag)
        if dynamic:
            parent_call = getattr(self, "_call_parent", False)
            node.set("class", "callParentDynIUse" if parent_call else "dynIUse")
            dyn = ET.SubElement(node, "dynLink", {"class": "dynLink", "uid": str(self.alloc()),
                                                  "ScopeInfo": "0"})
            link = self.dyn_links.setdefault(path + ("|callparent" if parent_call else ""),
                                             dict(res, offsets=[], call_parent=parent_call))
            link["offsets"].append(int(dyn.get("uid")))
        else:
            link = self.links.setdefault(path, dict(res, pane=pane, offsets=[]))
            link["offsets"].append(int(node.get("uid")))
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        self.report.append("Call %r <- %s (pane %d, %d slots)" % (target, src, con_id, len(slots)))

    # heap fields holding a type as a hex heap integer, not TypeID(n) (vi2aixml.HEX_TYPE_TAGS)
    HEX_TYPE_TAGS = ("stateTD", "funcTD")

    def _retype_payload(self, node):
        """A carried heap subtree's type trees (vi2aixml._typed_payload) registered here: each
        element holding a <TypeDesc> child gets TypeID(n) back, or a hex heap integer."""
        for e in list(node.iter()):
            if e.tag == "TypeDesc" or not len(e) or e[0].tag != "TypeDesc":
                continue
            tree = e[0]
            e.remove(tree)
            for k in [k for k in tree.attrib if k.startswith("ref.")]:
                del tree.attrib[k]
            tid = self.heap_tid(tree)
            e.text = heap_uint(tid) if e.tag in self.HEX_TYPE_TAGS else "TypeID(%d)" % tid

    def add_xnode(self, el):
        """An XNODE, from vi2aixml's <?lvmcp xnode?>: the xNode object as the original held it -
        its GENERATED diagram (a call of Error Cluster From Error Code.vi and three constants, for
        the Error Ring), StateData, stateTD, libVersion and icon - re-typed, renumbered and
        defined in the parent's z list, named in its nodeList (Reset Cal Data and Settings.vi).
        Its links: XNXI (the node -> its .xnode) into LIbd, VIXN into LIvi, and each call inside
        joins self.links like any subVI call, so write_links writes its VIVI/IUVI pair."""
        uid = el.get("uid")
        diag = self.diag_of(el)
        node = ET.fromstring(self.xnode_given[uid])
        links = node.find("lvmcpLinks")
        if links is not None:
            node.remove(links)
        imgs = node.find("lvmcpImages")
        if imgs is not None:
            # its DSIM images (the icon `image` names, positive ImageResIDs) under numbers free
            # here, as a part's come along (instantiate)
            node.remove(imgs)
            self.images = getattr(self, "images", {})
            mapping = {}
            for img in imgs:
                hx = img.text or ""
                same = next((i for i, h in self.images.items() if h == hx), None)
                if same is None:
                    same = max([1] + list(self.images)) + 1
                    self.images[same] = hx
                mapping[int(img.get("index"))] = same
            im = node.find("image")
            if im is not None and im.text and im.text.strip():
                old = int(im.text.strip(), 16)
                if old in mapping:
                    im.text = heap_uint(mapping[old])
            for e in node.iter("ImageResID"):
                try:
                    v = int(e.text)
                except (TypeError, ValueError):
                    continue
                if v in mapping:
                    e.text = str(mapping[v])
        term_type = {}
        for t in node.find("termList"):
            td = t.find("dco/typeDesc")
            if td is not None and len(td):
                term_type[t.get("uid")] = lvheap.strip_label(copy.deepcopy(td[0]))
        self._retype_payload(node)
        old_terms = [t.get("uid") for t in node.find("termList")]
        mapping = lvheap.renumber(node, self.alloc)
        side = {"in": {}, "out": {}}
        for old, t in zip(old_terms, node.find("termList")):
            name, direction = t.attrib.pop("lvmcp_name", None), t.attrib.pop("lvmcp_dir", None)
            if name is None or direction not in side:
                continue
            n = sum(1 for k in side[direction] if k == name or k.startswith(name + "#"))
            side[direction][rep_key(name, n)] = (t, term_type.get(old))
        for direction, attr in (("in", "inputs"), ("out", "outputs")):
            for tname, net in keyed(pairs(el.get(attr))):
                if tname not in side[direction]:
                    raise Unsupported("XNode %s has no %s %r (has: %s)" % (
                        uid, "input" if direction == "in" else "output", tname, ", ".join(sorted(side[direction]))))
                if direction == "out" and net and side["out"][tname][1] is not None:
                    self.net_type[net] = side["out"][tname][1]
        for tname, (t, _) in side["in"].items():
            self.ends[(uid, tname)] = (t.get("uid"), diag)
        for tname, (t, _) in side["out"].items():
            self.ends[(uid, out_key(el, tname))] = (t.get("uid"), diag)
        self.xnode_bd = getattr(self, "xnode_bd", [])
        self.xnode_vi = getattr(self, "xnode_vi", [])
        vivi = {}
        for rec in (links.find("vi") if links is not None else []):
            q = tuple(x.text for x in rec.findall("LinkSaveQualName/String"))
            if rec.tag == "VIVI":
                vivi[q] = rec
            elif rec.tag == "VIXN" and not any(
                    tuple(x.text for x in r.findall("LinkSaveQualName/String")) == q for r in self.xnode_vi):
                self.xnode_vi.append(rec)
        if self.resolver is None:
            self.resolver = resolve.Resolver()
        cands = [getattr(self, "caller_file", None)] + [os.path.join(d, "caller.vi") for d in self.search_dirs]
        for rec in (links.find("bd") if links is not None else []):
            offs = []
            for o in rec.findall("LinkOffsetList/Offset"):
                new = mapping.get(int(o.text, 16))
                if new is None:
                    raise Unsupported("XNode %s: a link names uid %s outside the node" % (uid, o.text))
                offs.append(new)
            q = tuple(x.text for x in rec.findall("LinkSaveQualName/String"))
            if rec.tag == "IUVI":
                # a call IN THE GENERATED CODE: an ordinary subVI link, its pane from the VIVI
                v = vivi.get(q)
                td = v.find("TypeDesc") if v is not None else None
                if td is None or not len(td):
                    raise Unsupported("XNode %s: the call to %s carries no pane type" % (uid, "|".join(q)))
                pr = rec.find("LinkSavePathRef")
                comps = [x.text or "" for x in pr.findall("String")]
                lib = rec.find("VILSPathRef")
                lib_ref = None if lib is None or lib.get("ZeroFill") == "True" else \
                    (lib.get("TpVal"), [x.text or "" for x in lib.findall("String")])
                real = self.resolver.linked_file(pr.get("TpVal"), comps, cands)
                key = real or "xnode-call:" + "|".join(comps)
                link = self.links.setdefault(key, {"qual": list(q), "path_ref": (pr.get("TpVal"), comps),
                                                   "lib_ref": lib_ref, "pane": copy.deepcopy(td[0]),
                                                   "offsets": []})
                link["offsets"].extend(offs)
            else:
                ol = rec.find("LinkOffsetList")
                for o in list(ol):
                    ol.remove(o)
                for u in offs:
                    ET.SubElement(ol, "Offset").text = "0x%04X" % u
                self.xnode_bd.append(rec)
        diag.z.insert(0, node)
        ET.SubElement(diag.nodes, "SL__arrayElement", {"uid": node.get("uid")})
        diag.placed.append((node, el))
        self.report.append("XNode %s (%s)" % (uid, el.get("target")))

    # A NEW Call Library Function Node, DECLARED (issue #183): the facts the Import Shared Library
    # wizard asks for, expanded into the extFunc object the reader writes for an existing node
    # (<?lvmcp clfn?>). Every field below was read off NI's DLL Calling VIs examples
    # (examples\Connectivity\Libraries and Executables\DLL Calling VIs, 54 VIs, CLF_Example.dll)
    # and _browser GetEnvironmentVariableA.vi, LabVIEW 2026, 2026-12-07:
    #   pass        funcTD (the C side)            terminal (the LabVIEW side)
    #   value       the number                     the number
    #   pointer     PtrTo{number}                  the number
    #   cString     CString                        string
    #   stringHandle String                        string
    #   arrayData   ArrayDataPtr{dims, element}    array
    #   arrayHandle Array{dims, element}           array
    #   adapt       Void                           any type (clusters, Boolean, complex, ext)
    # callType 01 = C (absent: stdcall), threadInfo 01 = any thread (absent: UI thread); one
    # ExtFuncParam per slot, the return value's first, Tag0000 01 = Constant. A void return keeps
    # its extFuncArg (objFlags 196608, no terminal to wire); a valued one 65536.
    CLFN_PASS = {"value", "pointer", "cstring", "stringhandle", "arraydata", "arraydatapointer",
                 "arrayhandle", "adapt", "adapttotype"}
    _ERR_TYPE = "cluster{bool.status,int32.code,string.source}"

    def clfn_payload_from_decl(self, el):
        uid = el.get("uid")
        lib, func = unescape(el.get("library") or ""), unescape(el.get("function") or "")
        if not lib or not func:
            raise Unsupported("Call Library Function Node %s: a declared node needs both `library` and "
                              "`function`" % uid)
        conv = (el.get("callingConvention") or "stdcall").lower()
        thread = (el.get("thread") or "ui").lower()
        if conv not in ("stdcall", "c") or thread not in ("ui", "any"):
            raise Unsupported("Call Library Function Node %s: callingConvention is stdcall or C, thread is "
                              "ui or any (got %r, %r)" % (uid, conv, thread))
        rets = [c for c in el if isinstance(c.tag, str) and c.tag == "Return"]
        params = [c for c in el if isinstance(c.tag, str) and c.tag == "Param"]
        other = [c.tag for c in el if isinstance(c.tag, str) and c.tag not in ("Return", "Param")]
        if other or len(rets) > 1:
            raise Unsupported("Call Library Function Node %s: only one <Return> and <Param> children are "
                              "declared (got %s)" % (uid, ", ".join(other) or "%d <Return>" % len(rets)))
        ret = rets[0] if rets else None
        ret_name = unescape((ret.get("name") if ret is not None else None) or "") or "return type"
        ret_type = ((ret.get("type") if ret is not None else None) or "void").strip()
        ids = iter(range(100, 100000))
        node = ET.Element("SL__arrayElement", {"class": "extFunc", "uid": uid})
        ET.SubElement(node, "objFlags").text = "262784"
        terms = ET.SubElement(node, "termList")
        perm, dcos = [], []

        def tdesc(holder, tree):
            ET.SubElement(holder, "typeDesc").append(tree)

        def fixed(label, flags, dflags, tree, bounds, name=None, direction=None):
            t = ET.SubElement(terms, "SL__arrayElement", {"class": "term", "uid": str(next(ids))})
            if name:
                t.set("lvmcp_name", name)
                t.set("lvmcp_dir", direction)
            if flags is not None:
                ET.SubElement(t, "objFlags").text = str(flags)
            d = ET.SubElement(t, "dco", {"class": "hGrowCItem", "uid": str(next(ids))})
            ET.SubElement(d, "objFlags").text = str(dflags)
            tdesc(d, tree)
            ET.SubElement(d, "termBounds").text = bounds
            perm.append(d.get("uid"))

        fixed("path in", 8388608, 134283264, ET.Element("TypeDesc", {"Type": "Void", "Format": "inline", "Label": "path in"}), "(0, 0, 9, 13)")
        fixed("path out", 8388608, 134479873, ET.Element("TypeDesc", {"Type": "Void", "Format": "inline", "Label": "path out"}), "(0, 27, 9, 40)")
        fixed("error in", 32768, 131072, type_tree(self._ERR_TYPE, label="error in (no error)"), "(9, 0, 18, 13)",
              "error in (no error)", "in")
        fixed("error out", None, 524289, type_tree(self._ERR_TYPE, label="error out"), "(9, 27, 18, 40)",
              "error out", "out")

        def arg(slot, name, term_tree, dflags, wired_in):
            """One extFuncArg: its input-side term owns the DCO, the output-side term refers to it."""
            tin = ET.SubElement(terms, "SL__arrayElement", {"class": "term", "uid": str(next(ids))})
            if wired_in:
                tin.set("lvmcp_name", name)
                tin.set("lvmcp_dir", "in")
                ET.SubElement(tin, "objFlags").text = "32768"
            d = ET.SubElement(tin, "dco", {"class": "extFuncArg", "uid": str(next(ids))})
            if dflags:
                ET.SubElement(d, "objFlags").text = str(dflags)
            tl = ET.SubElement(d, "termList", {"elements": "2"})
            tout_uid = str(next(ids))
            ET.SubElement(tl, "SL__arrayElement", {"uid": tin.get("uid")})
            ET.SubElement(tl, "SL__arrayElement", {"uid": tout_uid})
            tdesc(d, term_tree)
            top = 18 + 8 * slot
            ET.SubElement(d, "termBounds").text = "(%d, 0, %d, 20)" % (top, top + 8)
            tout = ET.SubElement(terms, "SL__arrayElement", {"class": "term", "uid": tout_uid})
            if term_tree.get("Type") != "Void":
                tout.set("lvmcp_name", name)
                tout.set("lvmcp_dir", "out")
            ET.SubElement(tout, "objFlags").text = "131072"
            ET.SubElement(tout, "dco", {"uid": d.get("uid")})
            dcos.append(d.get("uid"))

        func_td = ET.Element("TypeDesc", {"Type": "Cluster", "Format": "inline", "Label": func})
        consts = []
        if ret_type.lower() == "void":
            rtree = ET.Element("TypeDesc", {"Type": "Void", "Format": "inline", "Label": ret_name})
            arg(0, ret_name, rtree, 196608, False)
            func_td.append(copy.deepcopy(rtree))
        else:
            rtree = type_tree(ret_type, label=ret_name)
            if not (rtree.get("Type") or "").startswith("Num"):
                raise Unsupported("Call Library Function Node %s: a return value is void or a number "
                                  "(got %r)" % (uid, ret_type))
            arg(0, ret_name, rtree, 65536, False)
            func_td.append(copy.deepcopy(rtree))
        consts.append(False)
        for k, p in enumerate(params, start=1):
            name, ptype = unescape(p.get("name") or ""), (p.get("type") or "").strip()
            how = (p.get("pass") or "value").replace(" ", "").lower()
            if not name:
                raise Unsupported("Call Library Function Node %s: parameter %d has no name" % (uid, k))
            if how not in self.CLFN_PASS:
                raise Unsupported("Call Library Function Node %s: parameter %r passes as %r - one of value, "
                                  "pointer, cString, stringHandle, arrayData, arrayHandle, adapt"
                                  % (uid, name, p.get("pass")))
            if how in ("cstring", "stringhandle"):
                term_tree = type_tree("string", label=name)
                c_tree = (ET.Element("TypeDesc", {"Type": "CString", "Format": "inline", "Label": name})
                          if how == "cstring" else copy.deepcopy(term_tree))
            elif how in ("arraydata", "arraydatapointer", "arrayhandle"):
                if not ptype:
                    raise Unsupported("Call Library Function Node %s: array parameter %r needs a type"
                                      % (uid, name))
                atype = ptype if ptype.replace(" ", "").lower().startswith("array") else "array{%s}" % ptype
                term_tree = type_tree(atype, label=name)
                c_tree = copy.deepcopy(term_tree)
                if how != "arrayhandle":
                    c_tree.set("Type", "ArrayDataPtr")
            elif how in ("adapt", "adapttotype"):
                if not ptype:
                    raise Unsupported("Call Library Function Node %s: adapt-to-type parameter %r needs a type"
                                      % (uid, name))
                term_tree = type_tree(ptype, label=name)
                c_tree = ET.Element("TypeDesc", {"Type": "Void", "Format": "inline", "Label": name})
            else:
                term_tree = type_tree(ptype or "int32", label=name)
                if not (term_tree.get("Type") or "").startswith("Num"):
                    raise Unsupported("Call Library Function Node %s: parameter %r passed as %s must be a "
                                      "number (got %r) - strings are cString or stringHandle, arrays "
                                      "arrayData or arrayHandle, anything else adapt" % (uid, name, how, ptype))
                if how == "pointer":
                    c_tree = ET.Element("TypeDesc", {"Type": "PtrTo", "Format": "inline"})
                    c_tree.append(copy.deepcopy(term_tree))
                else:
                    c_tree = copy.deepcopy(term_tree)
            arg(k, name, term_tree, None, True)
            func_td.append(c_tree)
            consts.append((p.get("const") or "").lower() in ("true", "1", "yes"))
        terms.set("elements", str(len(terms)))
        # the label LabVIEW shows above the node: "<library file>:<function>"
        qual = lib.replace("/", "\\").split("\\")[-1]
        text = "%s:%s" % (qual, func)
        label = ET.SubElement(node, "label", {"class": "label", "uid": str(next(ids))})
        ET.SubElement(label, "objFlags").text = "1507650"
        ET.SubElement(label, "partID").text = "16"
        ET.SubElement(label, "howGrow").text = "4096"
        ET.SubElement(label, "bounds").text = "(-17, 0, 0, %d)" % (int(-(-text_width(text) // 1)) + 4)
        img = ET.SubElement(label, "image", {"class": "Image"})
        ET.SubElement(img, "ImageResID").text = "-619"
        ET.SubElement(label, "fgColor").text = "01000000"
        ET.SubElement(label, "bgColor").text = "01000000"
        tr = ET.SubElement(label, "textRec", {"class": "textHair"})
        ET.SubElement(tr, "mode").text = "82948"
        ET.SubElement(tr, "text").text = '"%s"' % text
        ET.SubElement(tr, "bgColor").text = "01000000"
        slots = 1 + len(params)
        ET.SubElement(node, "bounds").text = "(0, 0, %d, 40)" % (19 + 8 * slots)
        ET.SubElement(node, "shortCount").text = "6"
        ET.SubElement(node, "clumpNum").text = "131075"
        dl = ET.SubElement(node, "dcoList", {"elements": str(len(dcos))})
        for u in dcos:
            ET.SubElement(dl, "SL__arrayElement", {"uid": u})
        pl = ET.SubElement(node, "permDCOList", {"elements": str(len(perm))})
        for u in perm:
            ET.SubElement(pl, "SL__arrayElement", {"uid": u})
        ET.SubElement(node, "nodeName").text = '"%s"' % func
        ET.SubElement(node, "funcTD").append(func_td)
        if conv == "c":
            ET.SubElement(node, "callType").text = "01"
        # where the library is: a bare name is found on the OS search path (PTH0 type 1, the name
        # alone, as kernel32.dll in _browser GetEnvironmentVariableA.vi); a path - absolute, or
        # relative to the VI's FOLDER - is stored absolute in libPath and relative to the VI FILE in
        # the link ("" leaves the file: ["", "CLF_Example.dll"] beside the VI, as NI's examples)
        bare = not any(s in lib for s in ("\\", "/"))
        if bare:
            lib_comps, lib_kind, tp, link_comps = [lib], 1, "1", [lib]
        else:
            caller = getattr(self, "caller_file", None)
            full = lib if os.path.isabs(lib) else os.path.join(os.path.dirname(caller or os.getcwd()), lib)
            full = os.path.normpath(full)
            drive, rest = os.path.splitdrive(full)
            lib_comps = ([drive.rstrip(":")] if drive else []) + [c for c in rest.split(os.sep) if c]
            lib_kind = 0
            tp, link_comps = resolve.link_ref(caller, full) if caller else ("0", lib_comps)
        raw = b"".join(bytes([len(c.encode("mbcs" if os.name == "nt" else "latin-1"))]) +
                       c.encode("mbcs" if os.name == "nt" else "latin-1") for c in lib_comps)
        body = struct.pack(">HH", lib_kind, len(lib_comps)) + raw
        ET.SubElement(node, "libPath").text = (b"PTH0" + struct.pack(">I", len(body)) + body).hex().upper()
        if thread == "any":
            ET.SubElement(node, "threadInfo").text = "01"
        for cb in ("reserveCB", "unreserveCB", "abortCB"):
            ET.SubElement(node, cb)
        pi = ET.SubElement(node, "paramInfo", {"elements": str(len(consts))})
        for c in consts:
            e = ET.SubElement(pi, "SL__arrayElement", {"class": "ExtFuncParam"})
            ET.SubElement(e, "Tag0000").text = "01" if c else "00"
            ET.SubElement(e, "activeDiag")
        link = ET.SubElement(node, "lvmcpLink", {"LinkSaveFlag": "0", "ExtFuncProp3": "0", "ExtFuncProp4": "0",
                                                 "ExtFuncProp6": "0", "tp": tp, "function": func})
        ET.SubElement(link, "Qual").text = qual
        for c in link_comps:
            ET.SubElement(link, "Path").text = c or None
        return ET.tostring(node, encoding="unicode")

    def add_clfn(self, el):
        """A CALL LIBRARY FUNCTION NODE (extFunc), from the configuration vi2aixml wrote after
        </VI> (`<?lvmcp clfn uid=".." node=".."?>`, Reader.clfn_payload): the heap object as the
        original VI held it - nodeName, funcTD (the signature cluster; a parameter passed by
        pointer is a PtrTo there), callType, threadInfo, libPath, the callbacks and one paramInfo
        per parameter - with its types as trees and each listed terminal marked with its AIXML
        name and side. Its types are registered here, its uids renumbered, and its NEXF link (the
        library's path and the function) is written by write_links, naming the node's uid as an
        IUVI does. A terminal is an hGrowCItem (path in/out, error in/out), an extFuncArg (a
        parameter's input side; the return value's output) or a bare reference to the extFuncArg
        before it (that parameter's output side). NI's AIXML carries none of the configuration, so
        a CLFN without the instruction is refused."""
        uid = el.get("uid")
        payload = getattr(self, "clfn_given", {}).get(uid)
        if payload is None and el.get("library") is not None:
            payload = self.clfn_payload_from_decl(el)
        if payload is None:
            raise Unsupported("Call Library Function Node %s: its library, function and parameters are "
                              "not in this document - declare them (library=, function=, <Return>, "
                              "<Param>; docs/aixml-reference.md, 'Call Library Function Node') or "
                              "carry vi2aixml's <?lvmcp clfn?> after </VI>" % uid)
        diag = self.diag_of(el)
        node = ET.fromstring(payload)
        link = node.find("lvmcpLink")
        if link is None:
            raise Unsupported("Call Library Function Node %s: its <?lvmcp clfn?> names no library" % uid)
        node.remove(link)
        # each DCO's type, by its ORIGINAL uid: an output side is a bare reference to its DCO
        dco_type = {}
        for d in node.iter("dco"):
            td = d.find("typeDesc")
            if d.get("class") is not None and td is not None and len(td):
                dco_type[d.get("uid")] = lvheap.strip_label(copy.deepcopy(td[0]))
        term_type = {}
        for t in node.find("termList"):
            d = t.find("dco")
            if d is not None:
                term_type[t.get("uid")] = dco_type.get(d.get("uid"))
        for e in list(node.iter()):
            if e.tag in ("typeDesc", "funcTD") and len(e) and e[0].tag == "TypeDesc":
                tree = e[0]
                e.remove(tree)
                for k in [k for k in tree.attrib if k.startswith("ref.")]:
                    del tree.attrib[k]
                tid = self.heap_tid(tree)
                e.text = "TypeID(%d)" % tid if e.tag == "typeDesc" else heap_uint(tid)
        old_terms = [t.get("uid") for t in node.find("termList")]
        lvheap.renumber(node, self.alloc)
        side = {"in": {}, "out": {}}
        for old, t in zip(old_terms, node.find("termList")):
            name, direction = t.attrib.pop("lvmcp_name", None), t.attrib.pop("lvmcp_dir", None)
            if name is None or direction not in side:
                continue
            n = sum(1 for k in side[direction] if k == name or k.startswith(name + "#"))
            side[direction][rep_key(name, n)] = (t, term_type.get(old))
        for direction, attr in (("in", "inputs"), ("out", "outputs")):
            for tname, net in keyed(pairs(el.get(attr))):
                if tname not in side[direction]:
                    raise Unsupported("Call Library Function Node %s has no %s %r (has: %s)"
                                      % (uid, "input" if direction == "in" else "output", tname,
                                         ", ".join(sorted(side[direction]))))
                if direction == "out" and net and side["out"][tname][1] is not None:
                    self.net_type[net] = side["out"][tname][1]
        for tname, (t, _) in side["in"].items():
            self.ends[(uid, tname)] = (t.get("uid"), diag)
        for tname, (t, _) in side["out"].items():
            self.ends[(uid, out_key(el, tname))] = (t.get("uid"), diag)
        self.clfn_links = getattr(self, "clfn_links", [])
        self.clfn_links.append((link, int(node.get("uid"))))
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        self.report.append("Call Library Function Node %s -> %s in %s" % (
            uid, link.get("function"), "\\".join(x.text or "" for x in link.findall("Path"))))

    def write_script_links(self, bdhp):
        """One NSCR record per script node in LIbd/BDHP, as NI's MATLAB script node - Lorenz
        Diff Eq.vi holds it: matscript.dll by name, an empty path, seven bytes kept as read and
        the node's uid (2026-12-10)."""
        for node_uid in getattr(self, "script_links", []):
            rec = ET.SubElement(bdhp, "NSCR", {"LinkSaveFlag": "0"})
            q = ET.SubElement(rec, "LinkSaveQualName")
            ET.SubElement(q, "String").text = "matscript.dll"
            ET.SubElement(rec, "LinkSavePathRef", {"Ident": "PTH0", "TpVal": "0", "ZeroFill": "True"})
            ET.SubElement(rec, "NSCRWords").text = "00008200000000"
            ol = ET.SubElement(rec, "LinkOffsetList")
            ET.SubElement(ol, "Offset").text = "0x%04X" % node_uid

    def write_clfn_links(self, bdhp, path_ref):
        """One NEXF record per Call Library Function Node in LIbd/BDHP, as LabVIEW saves it: the
        library's name as the user typed it (lvanlys.*), its path (TpVal 0 from <resource>,
        <vilib> ...; 1 relative to the caller, or a bare name the OS search path finds), the node's
        uid and the function. A relative path is re-anchored on the composed file when the original
        caller's library is found, like a subVI's calllink; otherwise it is written as read."""
        for link, node_uid in getattr(self, "clfn_links", []):
            if link.get("none") == "1":
                continue
            attrs = {k: v for k, v in link.attrib.items() if k not in ("tp", "function")}
            rec = ET.SubElement(bdhp, "NEXF", attrs)
            qual = ET.SubElement(rec, "LinkSaveQualName")
            for q in link.findall("Qual"):
                ET.SubElement(qual, "String").text = q.text or None
            tp, comps = link.get("tp") or "0", [c.text or "" for c in link.findall("Path")]
            if tp == "1" and len(comps) > 1:
                if self.resolver is None:
                    self.resolver = resolve.Resolver()
                cands = [getattr(self, "caller_file", None)] + [os.path.join(d, "caller.vi") for d in self.search_dirs]
                lp = self.resolver.linked_file(tp, comps, cands)
                if lp and os.path.isfile(lp):
                    tp, comps = self.resolver.ref(lp, getattr(self, "caller_file", None))
            path_ref(rec, "LinkSavePathRef", tp, comps)
            ol = ET.SubElement(rec, "LinkOffsetList")
            ET.SubElement(ol, "Offset").text = "0x%04X" % node_uid
            ET.SubElement(rec, "ExtFuncLinkStr").text = link.get("function") or None

    def add_decimate(self, el):
        """DECIMATE 1D ARRAY (decimate): the array input, as tall as the outputs, and one
        decimateDCO output per element of the cycle - `elements at index 0`, ... - 8 px a row on
        the right, each typed like the input array. Read off make_plot_contour.vi (three outputs:
        input (0, 0, 25, 16), outputs (8k, 16, 8k + 8, 32), the node 25 x 32)."""
        ins, outs = pairs(el.get("inputs")), pairs(el.get("outputs"))
        net = dict(ins).get("array")
        tree = self.net_type.get(net) if net else None
        if tree is None or typedef_inner(tree).get("Type") != "Array":
            raise Unsupported("Decimate 1D Array %s: needs an array wired into `array`" % el.get("uid"))
        n = max(1, len(outs))
        got = self.instantiate("node/decimate", own_uid=el.get("uid"))
        if got is None:
            raise Unsupported("no decimate part harvested")
        node, _, src = got
        tl = node.find("termList")
        terms = list(tl)
        t_in = next(t for t in terms if not int(t.findtext("dco/objFlags") or 0) & 1)
        t_out = next(t for t in terms if int(t.findtext("dco/objFlags") or 0) & 1)
        for t in terms:
            tl.remove(t)
        diag = self.diag_of(el)
        arr = lvheap.strip_label(tree)
        tid = "TypeID(%d)" % self.heap_tid(arr)
        h = 8 * n + 1
        t_in.find("dco/typeDesc").text = tid
        t_in.find("dco/termBounds").text = lvheap.fmt_bounds((0, 0, h, 16))
        tl.append(t_in)
        self.ends[(el.get("uid"), "array")] = (t_in.get("uid"), diag)
        names = [k for k, _ in outs] or ["elements at index 0"]
        for k, name in enumerate(names):
            t = copy.deepcopy(t_out)
            lvheap.renumber(t, self.alloc)
            t.find("dco/typeDesc").text = tid
            t.find("dco/termBounds").text = lvheap.fmt_bounds((8 * k, 16, 8 * k + 8, 32))
            tl.append(t)
            self.ends[(el.get("uid"), name)] = (t.get("uid"), diag)
            o = dict(outs).get(name)
            if o:
                self.net_type[o] = arr
        for e in node.iter("typeDesc"):
            e.attrib.pop("_t", None)
        tl.set("elements", str(len(tl)))
        # dcoList names the OUTPUT DCOs, and shortCount is two per output (NI's ellipse model.vi:
        # two outputs, dcoList of their two DCOs, shortCount 4). The part's own three stayed, naming
        # DCOs that no longer exist, and every composed Decimate loaded `VI has an error of type
        # 200` with an empty Error List (ellipse model, Test For Square of Color, 2026-11-06)
        dl = node.find("dcoList")
        if dl is not None:
            for x in list(dl):
                dl.remove(x)
            for t in list(tl)[1:]:
                ET.SubElement(dl, "SL__arrayElement", {"uid": t.find("dco").get("uid")})
            dl.set("elements", str(len(dl)))
        if node.find("shortCount") is not None:
            node.find("shortCount").text = str(2 * len(names))
        b = lvheap.parse_bounds(node.find("bounds").text)
        node.find("bounds").text = lvheap.fmt_bounds((b[0], b[1], b[0] + h, b[1] + 32))
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        self.report.append("Decimate 1D Array (%d outputs) <- %s" % (len(names), src))

    # Call By Reference's own terminals by name -> their DCO objFlags in the part
    CBR_OWN = {"reference": 0x10000, "reference out": 0x40001, "error in (no error)": 0x20000,
               "error out": 0x80001}

    ASYNC_CALLS = {"Start Asynchronous Call": "start", "Wait On Asynchronous Call": "wait"}

    def add_call_by_ref(self, el):
        """CALL BY REFERENCE (callByRefNode), read off NI's Gaussian surface data.vi: four own
        terminals - reference and error in on top, their outs beside them - and below them the
        callee's connector pane drawn 32 x 32 at (23, 5), one iUseDCO per used slot with
        paramIdx = the slot (none for slot 0), an input's term objFlags 0x8000, an output's DCO
        objFlags bit 0; connectorTM the pane, which type="function{..}" spells (NI's own
        literal) or, without it, the strictly typed VI refnum wired into `reference` carries."""
        self.check_attrs(el, ("type",))
        ins, outs = keyed(pairs(el.get("inputs"))), keyed(pairs(el.get("outputs")))
        pane = None
        if el.get("type"):
            pane = type_tree(el.get("type"))
        else:
            ref = self.net_type.get(dict(ins).get("reference") or "")
            ref = typedef_inner(ref) if ref is not None else None
            if ref is not None and [f.get("Type") for f in fields(ref)] == ["Function"]:
                pane = copy.deepcopy(fields(ref)[0])
        if pane is None or pane.get("Type") != "Function":
            raise Unsupported("Call By Reference %s: no connector pane (type= or a strictly typed "
                              "VI refnum into reference)" % el.get("uid"))
        code = int(pane.get("Pattern"), 16)
        # the pattern is the code's high bits, its low three the orientation (a turned callee's
        # code matched no table row until 2026-12-02, and its geometry was then empty)
        con_id = 4800 + (code >> 3) if 4800 + (code >> 3) in self.pane_codes else None
        geo = self.pane_geometry.get(con_id, {}) if con_id is not None else {}
        slots = [c for c in pane if c.tag == "TypeDesc"]
        # the pattern does not say how the callee's pane is TURNED: Gaussian surface data.vi's
        # callee has 4811 rotated by 180 degrees, its outputs on the right. A pane whose outputs
        # would land on the left is drawn turned, so inputs stay left as LabVIEW shows them
        outs_left = [geo[i][1] < 16 for i, sl in enumerate(slots)
                     if i in geo and sl.get("Type") != "Void" and int(sl.get("ref.Flags") or "0", 16) & 0x100]
        if outs_left and sum(outs_left) * 2 > len(outs_left):
            geo = {i: (32 - b, 32 - r, 32 - t, 32 - l) for i, (t, l, b, r) in geo.items()}
        # START / WAIT ON ASYNCHRONOUS CALL are this node with CBRSaveStyle 01 / 02 and
        # JoinCBRTimeout, cut from NI's Asynchronous Call and Collect.vi: EVERY slot of the pane
        # has a term there, an unused one with DCO objFlags 0x40, and only Start marks its
        # inputs connectable (term objFlags 0x8000) - Wait's inputs and Start's outputs are
        # drawn but take no wire (2026-12-10)
        nm_ = unescape(el.get("_name") or "")
        async_ = self.ASYNC_CALLS.get(nm_)
        got = self.instantiate("node/callByRefNode" + ("/" + async_ if async_ else ""), own_uid=el.get("uid"))
        if got is None:
            raise Unsupported("no callByRefNode part harvested")
        node, donor_types, src = got
        # every type of the part is the donor's until it is registered here: the own error
        # terminals keep theirs (an unregistered id read as void - "The type of the source is void")
        for e, tree in zip(lvheap.typeid_elements(node), donor_types):
            e.text = "TypeID(%d)" % self.heap_tid(lvheap.strip_label(tree))
        tl = node.find("termList")
        own, tpl = {}, {}
        for t in list(tl):
            d = t.find("dco")
            f = int(d.findtext("objFlags") or 0)
            if d.get("class") == "hGrowCItem":
                own[f] = t
                continue
            kind = "out" if f & 1 else "in"
            if f == 0x40:
                tpl.setdefault("void", t)
                tl.remove(t)
                continue
            if kind not in tpl or (kind == "in" and t.findtext("objFlags") == "32768"):
                tpl[kind] = t
            tl.remove(t)
        if not {"in", "out"} <= set(tpl) or len(own) != 4 or (async_ and "void" not in tpl):
            raise Unsupported("callByRefNode part lacks its terminals")
        diag = self.diag_of(el)
        uid = el.get("uid")
        for name, f in self.CBR_OWN.items():
            t = own.get(f)
            if t is None:
                raise Unsupported("callByRefNode part lacks %r" % name)
            self.ends[(uid, out_key(el, name) if f & 1 else name)] = (t.get("uid"), diag)
        # the error cluster on reference in/out keeps the part's type; reference takes the wire's
        ref_net = dict(ins).get("reference")
        if ref_net and self.net_type.get(ref_net) is not None:
            for f in (0x10000, 0x40001):
                own[f].find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(lvheap.strip_label(self.net_type[ref_net]))
            if outs and dict(outs).get("reference out"):
                self.net_type[dict(outs)["reference out"]] = lvheap.strip_label(self.net_type[ref_net])
        if dict(outs).get("error out"):
            # the node's OWN error out (the callee's is `error out#1`)
            self.net_type[dict(outs)["error out"]] = type_tree("cluster{bool.status,int32.code,string.source}")
        for e in node.iter("typeDesc"):
            e.attrib.pop("_t", None)
        # the CALLEE's error out is the second `error out`: keyed() numbers it error out#1
        seen = {}
        for i, slot in enumerate(slots):
            if slot.get("Type") == "Void" and not async_:
                continue
            flags = int(slot.get("ref.Flags") or "0", 16)
            kind = "void" if slot.get("Type") == "Void" else "out" if flags & 0x100 else "in"
            t = copy.deepcopy(tpl[kind])
            lvheap.renumber(t, self.alloc)
            d = t.find("dco")
            pi = d.find("paramIdx")
            if i == 0 and pi is not None:
                d.remove(pi)
            elif i > 0:
                if pi is None:
                    pi = ET.Element("paramIdx")
                    d.append(pi)
                pi.text = str(i)
            if kind == "in" and async_ != "wait":
                of = t.find("objFlags")
                if of is None:
                    of = ET.Element("objFlags")
                    t.insert(0, of)
                of.text = "32768"
            elif async_ and t.find("objFlags") is not None:
                t.remove(t.find("objFlags"))
            if i in geo:
                g = geo[i]
                d.find("termBounds").text = lvheap.fmt_bounds((g[0] + 23, g[1] + 5, g[2] + 23, g[3] + 5))
            st = copy.deepcopy(slot)
            for k in [k for k in st.attrib if k.startswith("ref.")]:
                del st.attrib[k]
            d.find("typeDesc").text = "TypeID(%d)" % self.heap_tid(st)
            tl.append(t)
            if kind == "void":
                continue
            name = slot.get("Label") or ""
            if kind == "out":
                n = sum(1 for kk in self.CBR_OWN if kk == name) + seen.get(("out", name), 0)
                key = rep_key(name, n)
                seen[("out", name)] = seen.get(("out", name), 0) + 1
                self.ends[(uid, out_key(el, key))] = (t.get("uid"), diag)
                net = dict(outs).get(key)
                if net:
                    self.net_type[net] = lvheap.strip_label(st)
            else:
                n = sum(1 for kk in self.CBR_OWN if kk == name) + seen.get(("in", name), 0)
                key = rep_key(name, n)
                seen[("in", name)] = seen.get(("in", name), 0) + 1
                self.ends[(uid, key)] = (t.get("uid"), diag)
        tl.set("elements", str(len(tl)))
        node.find("connectorTM").text = "TypeID(%d)" % self.heap_tid(pane)
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        self.report.append("%s (pattern 0x%X, %d slots) <- %s" % (nm_, code, len(slots), src))

    def add_constructor(self, el):
        """A .NET CONSTRUCTOR NODE (constructorNode), cut from NI's Task Monitor Using .NET
        Objects.vi: four own terminals (reference in, new reference, error in, error out), then the
        constructor's item pair (Void in labelled with the class, the class's refnum out) and one
        item pair per parameter (the parameter's type in, a Void out labelled alike), each item a
        16-pixel row naming its .NET type in a dnetItemInfo (the assembly-qualified name with a NUL,
        hex). methName / nodeName are the class's short name, methCode the overload's index in
        Type.GetConstructors() (2 for PerformanceCounter(string, string, string), checked against
        .NET's own order), absent for 0. AIXML: target= the short name, type="{DotNet}{<assembly-
        qualified name>}", overload= the index, signature= the parameters' .NET types separated by
        `;` (System.String ...: DOTNET_PARAM_TYPES), their names on the inputs in order. 2026-12-10."""
        self.check_attrs(el, ("target", "type", "overload", "signature", "_probew"))
        m = re.fullmatch(r"\{DotNet\}\{(.+)\}", el.get("type") or "", re.S)
        if m is None:
            raise Unsupported("Constructor Node %s: type=\"{DotNet}{<assembly-qualified name>}\" is needed "
                              "(a .NET Core class is not composable yet)" % el.get("uid"))
        aqn = m.group(1).strip()
        short = unescape(el.get("target") or "") or aqn.split(",")[0].split(".")[-1]
        sig = [x.strip() for x in unescape(el.get("signature") or "").split(";") if x.strip()]
        bad = [x for x in sig if x not in DOTNET_PARAM_TYPES]
        if bad:
            raise Unsupported("Constructor Node %s: parameter type %s is not composable (known: %s)"
                              % (el.get("uid"), ", ".join(bad), ", ".join(sorted(DOTNET_PARAM_TYPES))))
        ins, outs = pairs(el.get("inputs")), pairs(el.get("outputs"))
        own_in = ("reference", "error in (no error)")
        pnames = [t for t, _ in ins if t not in own_in]
        if len(pnames) != len(sig):
            raise Unsupported("Constructor Node %s: %d parameter input(s) for a signature of %d"
                              % (el.get("uid"), len(pnames), len(sig)))
        got = self.instantiate("node/constructorNode", own_uid=el.get("uid"))
        if got is None:
            raise Unsupported("no constructorNode part harvested")
        node, donor_types, src = got
        # every terminal is typed below; the donor's own types (PerformanceCounter) are not
        # registered, or they stay in the VI's type list unused
        ref = type_tree("ref{DotNet}{%s}" % aqn)
        # oMId: the CONSOLIDATED index of the class's bare refnum type, as on a property or invoke
        # node (_om_id). The part carried NI's 0006 - in NI's Task Monitor the bare
        # PerformanceCounter refnum - and in a composed VI index 6 was any other type: every item
        # then loaded FATALLY insane `InvokeItem {size}` once an output was wired, and unwired
        # LabVIEW listed "Constructor Node: Invalid constructor" (2026-12-11; refused until then)
        node.find("oMId").text = self._om_id_of(ref)
        tl, dl = node.find("termList"), node.find("dcoList")
        terms = list(tl)
        own, items = terms[:4], terms[4:]
        p_in, p_out = items[2], items[3]
        for t in items[2:]:
            tl.remove(t)
        for c in list(dl):
            dl.remove(c)

        def hexname(name):
            return (name + "\0").encode("latin-1").hex().upper()

        def set_item(t, typ, dotnet):
            t.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(typ)
            t.find("dco/privDataList/SL__arrayElement/DotNetItemType").text = hexname(dotnet)
        diag = self.diag_of(el)
        uid = el.get("uid")
        # the own terminals typed as NI's node types them: reference and new reference with the
        # class, the error pair with the error cluster - each LABELLED with its terminal's name
        names = {65544: "reference", 262145: "new reference", 131072: "error in (no error)", 524289: "error out"}
        for t in own:
            nm = names.get(int(t.findtext("dco/objFlags") or 0))
            if nm in ("reference", "new reference"):
                lt = copy.deepcopy(ref)
            elif nm:
                lt = type_tree(self.ERROR_CLUSTER_TYPE)
            else:
                continue
            lt.set("Label", nm)
            t.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(lt)
        for t in own:
            nm = names.get(int(t.findtext("dco/objFlags") or 0))
            if nm:
                self.ends[(uid, nm)] = (t.get("uid"), diag)
        ctor_in, ctor_out = items[0], items[1]
        set_item(ctor_in, ET.Element("TypeDesc", {"Type": "Void", "Format": "inline", "Label": short}), aqn)
        cl = copy.deepcopy(ref)
        cl.set("Label", short)
        set_item(ctor_out, cl, aqn)
        ET.SubElement(dl, "SL__arrayElement", {"uid": ctor_in.find("dco").get("uid")})
        ET.SubElement(dl, "SL__arrayElement", {"uid": ctor_out.find("dco").get("uid")})
        for k, (pname, dn) in enumerate(zip(pnames, sig)):
            a, b = copy.deepcopy(p_in), copy.deepcopy(p_out)
            for t in (a, b):
                lvheap.renumber(t, self.alloc)
                tb = t.find("dco/termBounds")
                bb = lvheap.parse_bounds(tb.text)
                tb.text = lvheap.fmt_bounds((18 + 16 * k, bb[1], 34 + 16 * k, bb[3]))
            set_item(a, type_tree(DOTNET_PARAM_TYPES[dn], pname), dn + DOTNET_MSCORLIB)
            set_item(b, ET.Element("TypeDesc", {"Type": "Void", "Format": "inline", "Label": pname}),
                     dn + DOTNET_MSCORLIB)
            tl.extend([a, b])
            for t in (a, b):
                ET.SubElement(dl, "SL__arrayElement", {"uid": t.find("dco").get("uid")})
            self.ends[(uid, pname)] = (a.get("uid"), diag)
        tl.set("elements", str(len(tl)))
        dl.set("elements", str(len(dl)))
        # the dnetItemInfo uids stay in the composer's range: NI's Task Monitor with its two
        # Constructor Nodes renumbered that way (items, terms and dnetItemInfo high, term before
        # DCO as composed) loads sane and executable - "a LOW uid, as NI's" was written here as
        # the cure for the `{size}` insanity until 2026-12-10 and cured nothing
        bb = lvheap.parse_bounds(node.find("bounds").text)
        half = int(os.environ.get("AIXML2VI_PROBE_CTOR_W") and el.get("_probew") or 0)
        if half:
            # PROBE ONLY: a row half `half` px wide, to find the width LabVIEW accepts
            for t in list(tl)[:4]:
                tb = t.find("dco/termBounds")
                b_ = lvheap.parse_bounds(tb.text)
                if b_[1] > 0:
                    tb.text = lvheap.fmt_bounds((b_[0], 2 * half - 13, b_[2], 2 * half))
            for t in list(tl)[4:]:
                tb = t.find("dco/termBounds")
                b_ = lvheap.parse_bounds(tb.text)
                right = b_[1] > 0
                tb.text = lvheap.fmt_bounds((b_[0], half if right else 0, b_[2], 2 * half if right else half))
            bb = (bb[0], 0, bb[2], 2 * half)
        node.find("bounds").text = lvheap.fmt_bounds((0, 0, 19 + 16 * len(sig), bb[3] - bb[1]))
        for tag, val in (("nodeName", '"%s"' % short), ("methName", '"%s"' % short)):
            node.find(tag).text = val
        mc = node.find("methCode")
        ov = int(el.get("overload") or 0)
        if ov:
            mc.text = str(ov)
        elif mc is not None:
            node.remove(mc)
        for e in node.iter("typeDesc"):
            e.attrib.pop("_t", None)
        for key, net in outs:
            if net and key == "new reference":
                self.net_type[net] = ref
            elif net and key == "error out":
                self.net_type[net] = type_tree(self.ERROR_CLUSTER_TYPE)
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        # the assemblies the node names, for write_dotnet_links: the class's and its parameters'
        self.dotnet_assemblies = getattr(self, "dotnet_assemblies", set())
        self.dotnet_assemblies.add(", ".join(x.strip() for x in aqn.split(",")[1:]))
        self.dotnet_users = getattr(self, "dotnet_users", {})
        self.dotnet_users.setdefault(", ".join(x.strip() for x in aqn.split(",")[1:]), []).append(int(node.get("uid")))
        self.report.append("Constructor Node %s (%d parameter(s), overload %d) <- %s" % (short, len(sig), ov, src))

    def add_event_callback(self, el):
        """REGISTER EVENT CALLBACK (eventRegCallback), cut from NI's Passing Data to a .NET Event
        Callback.vi: the callback refnum pair and the error pair, then one eventRegCBItem row each
        for the event source, the callback VI's reference and the user parameter. WHICH event is
        registered is the source row's LABEL - the event's name on a copy of the source's refnum
        type (`EventHappened` on the DataWatcher refnum) - written by event=; the rows' other types
        are the wires': a strictly typed VI refnum (Static VI Reference strict="true") into VI Ref,
        anything into the user parameter, labelled with its terminal's name. oMId names the
        source's class as on a Constructor Node. The callback refnum is a Callback refnum `Event
        Callback`, labelled on the input as NI's node has it. Composed and checked loading and
        registering on NI's DataWatcher (t282, 2026-12-11)."""
        self.check_attrs(el, ("event",))
        event = unescape(el.get("event") or "")
        if not event:
            raise Unsupported("Register Event Callback %s: event= names the event to register" % el.get("uid"))
        ins, outs = pairs(el.get("inputs")), pairs(el.get("outputs"))
        fixed = ("event callback refnum", "error in (no error)", "event source", "VI Ref")
        insd = dict(ins)
        src = self.net_type.get(insd.get("event source") or "")
        src = typedef_inner(src) if src is not None else None
        if src is None or src.get("RefType") not in ("DotNet", "AutoRef"):
            raise Unsupported("Register Event Callback %s: event source must be wired from a .NET or "
                              "ActiveX refnum" % el.get("uid"))
        vref = self.net_type.get(insd.get("VI Ref") or "")
        if vref is None or not [f for f in fields(typedef_inner(vref)) if f.get("Type") == "Function"]:
            raise Unsupported("Register Event Callback %s: VI Ref must be wired from a strictly typed VI "
                              "reference (Static VI Reference strict=\"true\")" % el.get("uid"))
        users = [(t, n) for t, n in ins if t not in fixed]
        if len(users) != 1 or not users[0][1]:
            raise Unsupported("Register Event Callback %s: exactly one wired user parameter is composable "
                              "(the part's three rows)" % el.get("uid"))
        uname, unet = users[0]
        utype = self.net_type.get(unet)
        if utype is None:
            raise Unsupported("Register Event Callback %s: the user parameter's wire has no type" % el.get("uid"))
        got = self.instantiate("node/eventRegCallback", own_uid=el.get("uid"))
        if got is None:
            raise Unsupported("no eventRegCallback part harvested")
        node, _, src_ = got
        diag = self.diag_of(el)
        uid = el.get("uid")
        cb = ET.Element("TypeDesc", {"Type": "Refnum", "RefType": "Callback", "Ident": "Event Callback",
                                     "FirstClient": "0", "Format": "inline"})

        def labelled(tree, label):
            t = copy.deepcopy(lvheap.strip_label(tree))
            if label:
                t.set("Label", label)
            return t
        own = {65536: ("event callback refnum", labelled(cb, "event callback refnum"), False),
               262145: ("event callback refnum", cb, True),
               131072: ("error in (no error)", labelled(type_tree(self.ERROR_CLUSTER_TYPE), "error in (no error)"), False),
               524289: ("error out", labelled(type_tree(self.ERROR_CLUSTER_TYPE), "error out"), True)}
        rows = {131072: ("event source", labelled(src, event)),
                524288: ("VI Ref", labelled(typedef_inner(vref), "VI Ref")),
                1048576: (uname, labelled(utype, uname))}
        for t in node.find("termList"):
            d = t.find("dco")
            f = int(d.findtext("objFlags") or 0)
            if d.get("class") == "hGrowCItem" and f in own:
                name, tree, out = own[f]
                d.find("typeDesc").text = "TypeID(%d)" % self.heap_tid(tree)
                self.ends[(uid, out_key(el, name) if out else name)] = (t.get("uid"), diag)
                if out:
                    net = dict(outs).get(name)
                    if net:
                        self.net_type[net] = cb if name != "error out" else type_tree(self.ERROR_CLUSTER_TYPE)
            elif d.get("class") == "eventRegCBItem" and f in rows:
                name, tree = rows[f]
                d.find("typeDesc").text = "TypeID(%d)" % self.heap_tid(tree)
                self.ends[(uid, name)] = (t.get("uid"), diag)
                if f == 131072 and src.get("RefType") == "DotNet":
                    # the source row USES the class's assembly: DNDA names it (write_dotnet_links)
                    asm = ", ".join(x.strip() for x in (src.get("dNetTypeName") or "").split(",")[1:])
                    self.dotnet_users = getattr(self, "dotnet_users", {})
                    self.dotnet_users.setdefault(asm, []).append(int(d.get("uid")))
            else:
                raise Unsupported("Register Event Callback %s: an unknown row in the part" % uid)
        for e in node.iter("typeDesc"):
            e.attrib.pop("_t", None)
        node.find("oMId").text = self._om_id_of(src)
        b = lvheap.parse_bounds(node.find("bounds").text)
        node.find("bounds").text = lvheap.fmt_bounds((0, 0, b[2] - b[0], b[3] - b[1]))
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        self.report.append("Register Event Callback %s <- %s" % (event, src_))

    def dotnet_type(self, name, label=None):
        """(LabVIEW type tree, the .NET type an item names) for a .NET type in AIXML: a primitive
        by its short name (DOTNET_PARAM_TYPES, mscorlib), a class by its assembly-qualified name
        as a refnum of that class, System.Void as Void."""
        name = name.strip()
        if name in ("System.Void", "Void", ""):
            t = ET.Element("TypeDesc", {"Type": "Void", "Format": "inline"})
            dn = "System.Void" + DOTNET_MSCORLIB
        elif name in DOTNET_PARAM_TYPES:
            t = type_tree(DOTNET_PARAM_TYPES[name])
            dn = name + DOTNET_MSCORLIB
        elif "," in name:
            t = type_tree("ref{DotNet}{%s}" % name)
            dn = name
        else:
            raise Unsupported(".NET type %r is not composable (known: %s, a class by its assembly-qualified "
                              "name, System.Void)" % (name, ", ".join(sorted(DOTNET_PARAM_TYPES))))
        if label:
            t.set("Label", label)
        return t, dn

    def add_dotnet_node(self, el):
        """A PROPERTY or INVOKE NODE on a .NET class, cut from NI's Passing Data to a .NET Event
        Callback.vi (DataWatcher's DoubleValue written) and Calling a Private .NET Assembly.vi
        (Calculator's add(x, y)): the four own terminals (reference and error, in and out), then
        the rows. A property row is a propItem naming its .NET type in a dnetItemInfo (ObjMgrFlags
        01 written, 02 read) and its name in a propItemInfo (omidTypeDesc a VoidBlock around the
        class's bare refnum). An invoke node's method row is a Void item labelled with the method
        and its return item beside it, then an input / Void pair per parameter, as on a
        Constructor Node; methCode is the method's index in .NET's GetMethods() WITHOUT property
        accessors and events (NextValue 8 on PerformanceCounter, checked). oMId names the class as
        on a Constructor Node. The class is the wire's into `reference`.
        AIXML: type="{DotNet}"; a property node fields="read+Name,write+Name" with dotnet= the
        fields' .NET types separated by `;`; an invoke node target= the method, overload= its
        index, signature= its parameters' .NET types, returns= its return type (System.Void for
        none). 2026-12-11."""
        self.check_attrs(el, ("target", "type", "fields", "dotnet", "overload", "signature", "returns"))
        prop = unescape(el.get("_name") or "") == "Property Node"
        ins, outs = pairs(el.get("inputs")), pairs(el.get("outputs"))
        insd = dict(ins)
        m = re.fullmatch(r"\{DotNet\}(?:\{(.+)\})?", el.get("type") or "", re.S)
        if m is None:
            raise Unsupported("%s %s: type=\"{DotNet}\" is needed" % (el.get("_name"), el.get("uid")))
        ref = self.net_type.get(insd.get("reference") or "")
        ref = typedef_inner(ref) if ref is not None else None
        if ref is None or ref.get("RefType") != "DotNet":
            raise Unsupported("%s %s: a .NET class refnum must be wired into reference (a static member "
                              "is not composable yet)" % (el.get("_name"), el.get("uid")))
        bare = lvheap.strip_label(ref)
        cls_aqn = (ref.get("dNetTypeName") or "")
        short = cls_aqn.split(",")[0].split(".")[-1]
        got = self.instantiate("node/dotnetPropNode" if prop else "node/dotnetInvokeNode", own_uid=el.get("uid"))
        if got is None:
            raise Unsupported("no .NET %s part harvested" % ("property node" if prop else "invoke node"))
        node, _, src = got
        diag = self.diag_of(el)
        uid = el.get("uid")
        tl, dl = node.find("termList"), node.find("dcoList")
        terms = list(tl)
        own, rows = terms[:4], terms[4:]
        for t in rows:
            tl.remove(t)
        for c in list(dl):
            dl.remove(c)

        def hexname(name):
            return (name + "\0").encode("latin-1").hex().upper()

        def set_row(t, tree, dn, mgr=None):
            d = t.find("dco")
            d.find("typeDesc").text = "TypeID(%d)" % self.heap_tid(tree)
            info = d.find("privDataList/SL__arrayElement")
            info.find("DotNetItemType").text = hexname(dn)
            if mgr:
                info.find("DotNetItemObjMgrFlags").text = mgr

        def place(t, row, half=None):
            tb = t.find("dco/termBounds")
            b = lvheap.parse_bounds(tb.text)
            top = 18 + 16 * row
            tb.text = lvheap.fmt_bounds((top, b[1], top + 16, b[3]))

        def set_flag(e, value):
            f = e.find("objFlags")
            if value is None:
                if f is not None:
                    e.remove(f)
                return
            if f is None:
                f = ET.Element("objFlags")
                e.insert(0, f)
            f.text = str(value)
        # the own terminals: the reference typed as its wire, the error pair labelled
        names = {65536: ("reference", False), 262145: ("reference out", True),
                 131072: ("error in (no error)", False), 524289: ("error out", True)}
        for t in own:
            nm, out = names[int(t.findtext("dco/objFlags") or 0)]
            if nm.startswith("reference"):
                tree = copy.deepcopy(ref)
            else:
                tree = type_tree(self.ERROR_CLUSTER_TYPE)
                tree.set("Label", nm)
            t.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(tree)
            self.ends[(uid, out_key(el, nm) if out else nm)] = (t.get("uid"), diag)
            net = dict(outs).get(nm) if out else None
            if net:
                self.net_type[net] = copy.deepcopy(ref) if nm == "reference out" else type_tree(self.ERROR_CLUSTER_TYPE)
        nrows = 0
        if prop:
            fields_ = [f for f in unescape(el.get("fields") or "").split(",") if f]
            dts = [x for x in unescape(el.get("dotnet") or "").split(";") if x.strip()]
            if not fields_ or len(dts) != len(fields_):
                raise Unsupported("Property Node %s: one .NET type in dotnet= per field (%d fields, %d types)"
                                  % (uid, len(fields_), len(dts)))
            tpl = rows[0]
            void_block = ET.Element("TypeDesc", {"Type": "VoidBlock", "Format": "inline"})
            void_block.append(copy.deepcopy(bare))
            for k, (f, dt) in enumerate(zip(fields_, dts)):
                mode, _, name = f.partition("+")
                if mode not in ("read", "write"):
                    raise Unsupported("Property Node %s: field %r is not read+Name or write+Name" % (uid, f))
                tree, dn = self.dotnet_type(dt, name)
                t = copy.deepcopy(tpl)
                lvheap.renumber(t, self.alloc)
                d = t.find("dco")
                if mode == "write":
                    set_flag(t, 32768)
                    set_flag(d, None)
                else:
                    set_flag(t, None)
                    set_flag(d, 1)
                set_row(t, tree, dn, "01" if mode == "write" else "02")
                info = d.find("propList/SL__arrayElement")
                info.find("omidTypeDesc").text = "TypeID(%d)" % self.heap_tid(void_block)
                info.find("dataTypeDesc").text = "TypeID(%d)" % self.heap_tid(lvheap.strip_label(tree))
                info.find("PropItemName").text = '"%s"' % name
                place(t, k)
                tl.append(t)
                ET.SubElement(dl, "SL__arrayElement", {"uid": d.get("uid")})
                key = name if mode == "write" else out_key(el, name)
                self.ends[(uid, key)] = (t.get("uid"), diag)
                if mode == "read":
                    net = dict(outs).get(name)
                    if net:
                        self.net_type[net] = lvheap.strip_label(tree)
            nrows = len(fields_)
        else:
            meth = unescape(el.get("target") or "")
            if not meth:
                raise Unsupported("Invoke Node %s: target= names the method" % uid)
            sig = [x.strip() for x in unescape(el.get("signature") or "").split(";") if x.strip()]
            own_in = ("reference", "error in (no error)")
            pnames = [t for t, _ in ins if t not in own_in]
            if len(pnames) != len(sig):
                raise Unsupported("Invoke Node %s: %d parameter input(s) for a signature of %d" % (uid, len(pnames), len(sig)))
            ret_t, ret_dn = self.dotnet_type(el.get("returns") or "System.Void", meth)
            m_in, m_out, p_in, p_out = rows[0], rows[1], rows[2], rows[3]
            set_row(m_in, ET.Element("TypeDesc", {"Type": "Void", "Format": "inline", "Label": meth}), ret_dn)
            set_row(m_out, ret_t, ret_dn)
            for t in (m_in, m_out):
                place(t, 0)
                tl.append(t)
                ET.SubElement(dl, "SL__arrayElement", {"uid": t.find("dco").get("uid")})
            self.ends[(uid, out_key(el, meth))] = (m_out.get("uid"), diag)
            net = dict(outs).get(meth)
            if net and ret_t.get("Type") != "Void":
                self.net_type[net] = lvheap.strip_label(ret_t)
            for k, (pname, dt) in enumerate(zip(pnames, sig)):
                tree, dn = self.dotnet_type(dt, pname)
                a, b_ = copy.deepcopy(p_in), copy.deepcopy(p_out)
                for t in (a, b_):
                    lvheap.renumber(t, self.alloc)
                    place(t, k + 1)
                set_row(a, tree, dn)
                set_row(b_, ET.Element("TypeDesc", {"Type": "Void", "Format": "inline", "Label": pname}), dn)
                tl.extend([a, b_])
                for t in (a, b_):
                    ET.SubElement(dl, "SL__arrayElement", {"uid": t.find("dco").get("uid")})
                self.ends[(uid, pname)] = (a.get("uid"), diag)
            node.find("methName").text = '"%s"' % meth
            mc = node.find("methCode")
            ov = int(el.get("overload") or 0)
            if ov:
                if mc is None:
                    mc = ET.Element("methCode")
                    node.insert(list(node).index(node.find("methName")) + 1, mc)
                mc.text = str(ov)
            elif mc is not None:
                node.remove(mc)
            nrows = 1 + len(sig)
        tl.set("elements", str(len(tl)))
        dl.set("elements", str(len(dl)))
        for e in node.iter("typeDesc"):
            e.attrib.pop("_t", None)
        for e in node.iter("omidTypeDesc"):
            e.attrib.pop("_t", None)
        for e in node.iter("dataTypeDesc"):
            e.attrib.pop("_t", None)
        node.find("nodeName").text = '"%s"' % short
        node.find("oMId").text = self._om_id_of(bare)
        b = lvheap.parse_bounds(node.find("bounds").text)
        node.find("bounds").text = lvheap.fmt_bounds((0, 0, 19 + 16 * nrows, b[3] - b[1]))
        # the class's assembly linked as a Constructor Node links it - once: a constructor's
        # entry carries the real version, the refnum's VCTP name a zeroed one
        asm = ", ".join(x.strip() for x in cls_aqn.split(",")[1:])
        self.dotnet_assemblies = getattr(self, "dotnet_assemblies", set())
        if asm and not any(a.split(",")[0].strip() == asm.split(",")[0].strip() for a in self.dotnet_assemblies):
            self.dotnet_assemblies.add(asm)
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        self.report.append(".NET %s %s on %s <- %s" % ("Property Node" if prop else "Invoke Node",
                                                         el.get("fields") or el.get("target"), short, src))

    # VARTYPE -> the LabVIEW type an ActiveX terminal carries (LabVIEW's own mapping, read off NI's
    # Excel examples and the type library: BSTR a string, VARIANT a variant, VARIANT_BOOL a boolean)
    AX_VT_TYPES = {2: "int16", 3: "int32", 4: "single", 5: "double", 8: "string", 11: "bool",
                   12: "variant", 16: "int8", 17: "uint8", 18: "uint16", 19: "uint32", 20: "int64",
                   21: "uint64", 22: "int32", 23: "uint32"}
    _AX_TYPELIBS = {}

    def ax_members(self, typelib, iid):
        """The members of an ActiveX interface off its registered type library (ax-typelib.ps1),
        cached per process."""
        def std(g):
            h = g.replace("-", "").upper()
            return "%s-%s-%s-%s-%s" % (h[:8], h[8:12], h[12:16], h[16:20], h[20:])
        typelib, iid = std(typelib), std(iid)
        key = (typelib, iid)
        if key not in self._AX_TYPELIBS:
            script = os.path.join(os.path.dirname(os.path.abspath(__file__)), "ax-typelib.ps1")
            r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script,
                                "-TypeLib", typelib, "-Iid", iid], capture_output=True, text=True,
                               stdin=subprocess.DEVNULL, timeout=60)
            if r.returncode != 0 or not r.stdout.strip().startswith("{"):
                raise Unsupported("ActiveX type library %s, interface %s: not readable (%s)"
                                  % (typelib, iid, (r.stderr or r.stdout).strip().splitlines()[-1:] or "?"))
            self._AX_TYPELIBS[key] = json.loads(r.stdout)
        return self._AX_TYPELIBS[key]

    @staticmethod
    def ax_guid(g):
        """A GUID as the type library spells it -> as an AutoRef item carries it (pylabview's
        XXXXXXXX-XXXX-XXXX-XXXXXXXXXXXXXXXX)."""
        h = g.replace("-", "").upper()
        return "%s-%s-%s-%s" % (h[:8], h[8:12], h[12:16], h[16:])

    def ax_type(self, desc, typelib, label=None):
        """(LabVIEW type tree, kind) for a type-library type: a scalar, a VARIANT, an enum (an
        alias or TKIND_ENUM: int32, as NI's 3D graph's ColorMapStyle), or a pointer to an
        interface - an ActiveX refnum of that interface."""
        vt = desc.get("vt")
        if vt == 26 and desc.get("ptrTo") not in (None, 26, 29):
            # a parameter passed BY REFERENCE (IDictionary's VARIANT* Key) is wired as its type
            vt = desc["ptrTo"]
        if vt == 26 and desc.get("ptrTo") == 29 and desc.get("refKind") in ("TKIND_DISPATCH", "TKIND_INTERFACE"):
            t = type_tree("ref{ActiveX}{01=%s;04=%s;kind=4}" % (self.ax_guid(typelib), self.ax_guid(desc["ref"])))
            kind = "object"
        elif vt == 29 and desc.get("refKind") in ("TKIND_ENUM", "TKIND_ALIAS"):
            t, kind = type_tree("int32"), "enum"
        elif vt == 9:
            t, kind = type_tree("variant"), "dispatch"
        elif vt in self.AX_VT_TYPES:
            t = type_tree(self.AX_VT_TYPES[vt])
            kind = {8: "bstr", 11: "bool", 12: "variant"}.get(vt, "scalar")
        else:
            raise Unsupported("ActiveX type VARTYPE 0x%X is not composable yet" % vt)
        if label:
            t.set("Label", label)
        return t, kind

    @staticmethod
    def ax_mgr(role, kind, dual=False, lcid=False, get=False, put=False, byref=False):
        """An axItemInfo's ObjMgrFlags, as LabVIEW writes and re-derives them (NI's Excel - Write
        Table.vi and Excel - Macro.vi, 3D Curve Graph (ActiveX).vi, and LabVIEW's resaves of a
        composed FileSystemObject and Dictionary; 2026-12-11). The low byte: 01 a parameter, 02 a
        method's return, 10 a property and 11 one that can be WRITTEN (a read row of
        CompareMode is 11 too); 0x2000 a VARIANT, 0x4000 an IDispatch, 0x800 an enum; 0x8000 BY
        REFERENCE - a VARIANT* parameter, a return through retval (a void method has none); on a
        property 0x40000 / 0x20000 for the get / put the interface has, 0x100000 | 0x8000 on a
        DUAL interface (Range's Value2, not dual, lacks both) and 0x200 for an lcid parameter
        (Application's Visible). Written as LabVIEW does: the fewest big-endian bytes that keep
        the top bit clear (2001, 008002, 168811)."""
        f = {"param": 0x01, "return": 0x02, "read": 0x10, "write": 0x10}[role]
        f |= {"variant": 0x2000, "dispatch": 0x4000, "enum": 0x800}.get(kind, 0)
        if byref:
            f |= 0x8000
        if role == "return" and kind != "void":
            f |= 0x8000
        elif role in ("read", "write"):
            f |= (0x40000 if get else 0) | (0x20001 if put else 0)
            if dual:
                f |= 0x108000
            if lcid:
                f |= 0x200
        n = 1
        while f >= 1 << (8 * n - 1):
            n += 1
        return "%0*X" % (2 * n, f)

    def add_activex_node(self, el):
        """A PROPERTY or INVOKE NODE on an ActiveX interface, cut from NI's Excel - Write Table.vi:
        the four own terminals, then the rows, each with an axItemInfo (ObjMgrFlags ax_mgr, the
        original VARTYPE 00FFFF, the parameter's index). WHICH member is its DISPID - methCode on an
        invoke node, PropItemCode on a property row - and its parameters' and return's types come
        from the interface's TYPE LIBRARY (ax-typelib.ps1): AIXML names the member only. The
        interface is the wire's into `reference` (an ActiveX refnum with items 01 and 04). oMId
        names it as on a .NET node. 2026-12-11."""
        self.check_attrs(el, ("target", "type", "fields"))
        prop = unescape(el.get("_name") or "") == "Property Node"
        ins, outs = pairs(el.get("inputs")), pairs(el.get("outputs"))
        insd = dict(ins)
        uid = el.get("uid")
        ref = self.net_type.get(insd.get("reference") or "")
        ref = typedef_inner(ref) if ref is not None else None
        if ref is None or ref.get("RefType") != "AutoRef":
            raise Unsupported("%s %s: an ActiveX refnum must be wired into reference" % (el.get("_name"), uid))
        items = {i.get("UID"): i.get("ClassID") for i in ref.findall("Item")}
        if "0x01" not in items or "0x04" not in items:
            raise Unsupported("%s %s: the ActiveX refnum names no type library (01) and interface (04)"
                              % (el.get("_name"), uid))
        typelib, iid = items["0x01"], items["0x04"]
        lib = self.ax_members(typelib, iid)
        bare = lvheap.strip_label(ref)
        got = self.instantiate("node/axPropNode" if prop else "node/axInvokeNode", own_uid=uid)
        if got is None:
            raise Unsupported("no ActiveX %s part harvested" % ("property node" if prop else "invoke node"))
        node, _, src = got
        diag = self.diag_of(el)
        tl, dl = node.find("termList"), node.find("dcoList")
        terms = list(tl)
        own, rows = terms[:4], terms[4:]
        for t in rows:
            tl.remove(t)
        for c in list(dl):
            dl.remove(c)

        def set_flag(e, value):
            f = e.find("objFlags")
            if value is None:
                if f is not None:
                    e.remove(f)
                return
            if f is None:
                f = ET.Element("objFlags")
                e.insert(0, f)
            f.text = str(value)

        def set_row(t, tree, mgr, index, variant):
            # index None: no ActiveXItemOrigIndex at all (a void method's rows, as LabVIEW saves them)
            d = t.find("dco")
            d.find("typeDesc").text = "TypeID(%d)" % self.heap_tid(tree)
            dsw = d.find("dsw")
            if variant and dsw is None:
                dsw = ET.Element("dsw")
                dsw.text = "2048"
                d.insert(list(d).index(d.find("typeDesc")) + 1, dsw)
            elif not variant and dsw is not None:
                d.remove(dsw)
            info = d.find("privDataList/SL__arrayElement")
            info.find("ActiveXItemObjMgrFlags").text = mgr
            info.find("ActiveXItemOrigVarType").text = "00FFFF"
            oi = info.find("ActiveXItemOrigIndex")
            if index is None:
                if oi is not None:
                    info.remove(oi)
            else:
                if oi is None:
                    oi = ET.SubElement(info, "ActiveXItemOrigIndex")
                oi.text = index

        def place(t, row):
            tb = t.find("dco/termBounds")
            b = lvheap.parse_bounds(tb.text)
            top = 18 + 16 * row
            tb.text = lvheap.fmt_bounds((top, b[1], top + 16, b[3]))
        names = {65536: ("reference", False), 262145: ("reference out", True),
                 131072: ("error in (no error)", False), 524289: ("error out", True)}
        for t in own:
            nm, out = names[int(t.findtext("dco/objFlags") or 0)]
            tree = copy.deepcopy(ref) if nm.startswith("reference") else type_tree(self.ERROR_CLUSTER_TYPE)
            if not nm.startswith("reference"):
                tree.set("Label", nm)
            t.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(tree)
            self.ends[(uid, out_key(el, nm) if out else nm)] = (t.get("uid"), diag)
            net = dict(outs).get(nm) if out else None
            if net:
                self.net_type[net] = copy.deepcopy(ref) if nm == "reference out" else type_tree(self.ERROR_CLUSTER_TYPE)

        def member(name, kinds):
            # IUnknown's and IDispatch's own members (restricted, FUNCFLAG_FRESTRICTED) are no
            # members a node can call: a vtable interface lists them too
            ms = [m for m in lib["members"] if m["name"].lower() == name.lower() and m["invkind"] in kinds
                  and not m.get("flags", 0) & 1]
            if not ms:
                raise Unsupported("%s %s: %r is no %s of the interface (type library %s)" % (
                    el.get("_name"), uid, name, "property" if prop else "method", typelib))
            return ms[0]
        nrows = 0
        if prop:
            fields_ = [f for f in unescape(el.get("fields") or "").split(",") if f]
            tpl = rows[0]
            void_block = ET.Element("TypeDesc", {"Type": "VoidBlock", "Format": "inline"})
            void_block.append(copy.deepcopy(bare))
            for k, f in enumerate(fields_):
                mode, _, name = f.partition("+")
                if mode == "read":
                    m = member(name, (2,))
                    if m["params"]:
                        raise Unsupported("Property Node %s: %r takes parameters - an Invoke Node calls it" % (uid, name))
                    tree, kind = self.ax_type(m["ret"], typelib, m["name"])
                elif mode == "write":
                    m = member(name, (4, 8))
                    tree, kind = self.ax_type(m["params"][-1]["type"], typelib, m["name"])
                else:
                    raise Unsupported("Property Node %s: field %r is not read+Name or write+Name" % (uid, f))
                t = copy.deepcopy(tpl)
                lvheap.renumber(t, self.alloc)
                d = t.find("dco")
                if mode == "write":
                    set_flag(t, 294912 if kind == "variant" else 32768)
                    set_flag(d, None)
                else:
                    set_flag(t, None)
                    set_flag(d, 1)
                kinds = {x["invkind"] for x in lib["members"] if x["memid"] == m["memid"]}
                mgr = self.ax_mgr(mode, kind, dual=lib.get("dual"), lcid=bool(m.get("lcid")),
                                  get=2 in kinds, put=bool(kinds & {4, 8}))
                set_row(t, tree, mgr, "FF", kind == "variant")
                info = d.find("propList/SL__arrayElement")
                info.find("omidTypeDesc").text = "TypeID(%d)" % self.heap_tid(void_block)
                info.find("dataTypeDesc").text = "TypeID(%d)" % self.heap_tid(lvheap.strip_label(tree))
                info.find("PropItemName").text = '"%s"' % m["name"]
                code = info.find("PropItemCode")
                if code is None:
                    code = ET.SubElement(info, "PropItemCode")
                code.text = str(m["memid"])
                place(t, k)
                tl.append(t)
                ET.SubElement(dl, "SL__arrayElement", {"uid": d.get("uid")})
                key = m["name"] if mode == "write" else out_key(el, m["name"])
                self.ends[(uid, key)] = (t.get("uid"), diag)
                if name != m["name"]:
                    self.ends[(uid, name if mode == "write" else out_key(el, name))] = (t.get("uid"), diag)
                if mode == "read":
                    net = dict(outs).get(name)
                    if net:
                        self.net_type[net] = lvheap.strip_label(tree)
            nrows = len(fields_)
        else:
            m = member(unescape(el.get("target") or ""), (1, 2))
            meth = m["name"]
            own_in = ("reference", "error in (no error)")
            wired = {t: n for t, n in ins if t not in own_in}
            unknown = [t for t in wired if t not in [p["name"] for p in m["params"]]]
            if unknown:
                raise Unsupported("Invoke Node %s: %s is no parameter of %s (has: %s)" % (
                    uid, ", ".join(unknown), meth, ", ".join(p["name"] for p in m["params"])))
            if m["ret"].get("vt") == 24:
                ret_t, ret_kind = ET.Element("TypeDesc", {"Type": "Void", "Format": "inline", "Label": meth}), "void"
            else:
                ret_t, ret_kind = self.ax_type(m["ret"], typelib, meth)
            m_in, m_out, req_in, req_out, opt_in, opt_out = rows[:6]
            mgr = self.ax_mgr("return", ret_kind)
            # the method row's index counts the VTABLE's parameters - lcid and retval included
            # (Workbooks.Open 15 -> 0x11, Application.Run 31 -> 0x20, FileExists 1 -> 02)
            nvt = m.get("vtParams")
            if nvt is None:
                nvt = len(m["params"]) + (0 if ret_kind == "void" else 1)
            idx = None if ret_kind == "void" else "%02X" % nvt
            set_row(m_in, ET.Element("TypeDesc", {"Type": "Void", "Format": "inline", "Label": meth}), mgr, idx, False)
            set_row(m_out, ret_t, mgr, idx, False)
            for t in (m_in, m_out):
                place(t, 0)
                tl.append(t)
                ET.SubElement(dl, "SL__arrayElement", {"uid": t.find("dco").get("uid")})
            self.ends[(uid, out_key(el, meth))] = (m_out.get("uid"), diag)
            net = dict(outs).get(meth)
            if net and ret_kind != "void":
                self.net_type[net] = lvheap.strip_label(ret_t)
            for k, p in enumerate(m["params"]):
                optional = bool(p["flags"] & 0x10)
                tree, kind = self.ax_type(p["type"], typelib, p["name"])
                byref = p["type"].get("vt") == 26 and p["type"].get("ptrTo") not in (None, 29)
                a, b_ = copy.deepcopy(opt_in if optional else req_in), copy.deepcopy(opt_out if optional else req_out)
                for t in (a, b_):
                    lvheap.renumber(t, self.alloc)
                    place(t, k + 1)
                # a VARIANT passed by value is coerced into (294912, dsw 2048); one by reference
                # is wired as it is (32768, no dsw), as LabVIEW saves IDictionary's VARIANT* Key
                coerce = kind == "variant" and not byref
                # an optional parameter left unwired carries no flag (Workbooks.Open's in Excel -
                # Macro.vi); a wired one is flagged as a required one (Application.Run's Macro)
                if not optional or wired.get(p["name"]):
                    set_flag(a, 294912 if coerce else 32768)
                else:
                    set_flag(a, None)
                pm = self.ax_mgr("param", kind, byref=byref)
                set_row(a, tree, pm, "%02X" % (k + 1), coerce)
                set_row(b_, ET.Element("TypeDesc", {"Type": "Void", "Format": "inline", "Label": p["name"]}), pm,
                        "%02X" % (k + 1), False)
                tl.extend([a, b_])
                for t in (a, b_):
                    ET.SubElement(dl, "SL__arrayElement", {"uid": t.find("dco").get("uid")})
                self.ends[(uid, p["name"])] = (a.get("uid"), diag)
            node.find("methName").text = '"%s"' % meth
            mc = node.find("methCode")
            if mc is None:
                mc = ET.Element("methCode")
                node.insert(list(node).index(node.find("methName")) + 1, mc)
            mc.text = str(m["memid"])
            # invokeFlags: 8, the member's INVOKEKIND << 16, 0x100000 on a dual interface, 0x200
            # with an lcid parameter (Range on a Worksheet 140008, Workbooks.Add 110208,
            # Application.Run 110008, a non-dual CWPlots3D.Item 010008)
            node.find("invokeFlags").text = "%06X" % (8 | (m["invkind"] << 16) | (0x100000 if lib.get("dual") else 0)
                                                     | (0x200 if m.get("lcid") else 0))
            nrows = 1 + len(m["params"])
        tl.set("elements", str(len(tl)))
        dl.set("elements", str(len(dl)))
        for tag in ("typeDesc", "omidTypeDesc", "dataTypeDesc"):
            for e in node.iter(tag):
                e.attrib.pop("_t", None)
        node.find("oMId").text = self._om_id_of(bare)
        if node.find("nodeName") is not None and lib.get("name"):
            node.find("nodeName").text = '"%s"' % lib["name"]
        b = lvheap.parse_bounds(node.find("bounds").text)
        node.find("bounds").text = lvheap.fmt_bounds((0, 0, 19 + 16 * nrows, b[3] - b[1]))
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        self.report.append("ActiveX %s %s <- %s" % ("Property Node" if prop else "Invoke Node",
                                                     el.get("fields") or el.get("target"), src))

    # a Python Node's fixed terminals in its part's order (NI's PythonNode_AddTwoIntegers.vi)
    PYTHON_FIXED = ("session in", "session out", "module path", None, "function name", None,
                    "error in (no error)", "error out")
    # CALL MATLAB FUNCTION (Class0193 / Class0194 arguments) has the same layout, its fixed rows
    # session, source file path, an unnamed string pair and error (NI's MATLAB - Cell Phone
    # Towers.vi, 2026-12-10)
    SESSION_CALL_NODES = {"Python Node": ("node/pythonNode", PYTHON_FIXED),
                          "Call MATLAB Function": ("node/matlabNode",
                                                   ("session in", "session out", "source file path", None,
                                                    None, None, "error in (no error)", "error out"))}

    def add_python_node(self, el):
        """A PYTHON NODE (Class0183), cut from NI's PythonNode_AddTwoIntegers.vi: eight fixed
        hGrowCItems (session, module path, function name and error, each in and out; the pass-
        through outputs of path and name are not named), then one Class0184 argument per row of
        8 px from y = 32, each DCO with TWO terms - its input (term objFlags 0x8000) and its output
        (0x20000, a bare <dco uid> pointing back). The FIRST argument is the return value (DCO
        objFlags 0x30000), typed by the `return type` wire; every other one an `input parameter`,
        typed by its wire, its output `value`. AIXML as the reader writes it (vi2aixml.pythonnode).
        2026-12-10 (t274)."""
        ins, outs = keyed(pairs(el.get("inputs"))), keyed(pairs(el.get("outputs")))
        din = dict(ins)
        rt = self.net_type.get(din.get("return type") or "")
        if rt is None:
            raise Unsupported("%s %s: wire a constant of the return type into `return type`"
                              % (unescape(el.get("_name") or ""), el.get("uid")))
        params = [(k, n) for k, n in ins if k.split("#")[0] == "input parameter"]
        ptypes = []
        for k, n in params:
            tt = self.net_type.get(n or "")
            if tt is None:
                raise Unsupported("Python Node %s: %s needs a wire of a known type" % (el.get("uid"), k))
            ptypes.append(unlabel(tt))
        kind = unescape(el.get("_name") or "")
        part_key, fixed_names = self.SESSION_CALL_NODES[kind]
        got = self.instantiate(part_key, own_uid=el.get("uid"))
        if got is None:
            raise Unsupported("no %s part harvested" % part_key)
        node, donor_types, src = got
        for e, tree in zip(lvheap.typeid_elements(node), donor_types):
            e.text = "TypeID(%d)" % self.heap_tid(lvheap.strip_label(tree))
        tl, dl = node.find("termList"), node.find("dcoList")
        terms = list(tl)
        fixed, args = terms[:8], terms[8:]
        if len(args) < 4:
            raise Unsupported("%s part lacks its argument rows" % part_key)
        ret_pair, par_pair = (args[0], args[1]), (args[2], args[3])
        for t in args:
            tl.remove(t)
        for c in list(dl):
            dl.remove(c)
        diag = self.diag_of(el)
        uid = el.get("uid")
        for t, nm in zip(fixed, fixed_names):
            if nm:
                self.ends[(uid, nm)] = (t.get("uid"), diag)

        def add_pair(tpl, typ, row):
            a, b = copy.deepcopy(tpl[0]), copy.deepcopy(tpl[1])
            old_dco = a.find("dco").get("uid")
            old_a, old_b = a.get("uid"), b.get("uid")
            lvheap.renumber(a, self.alloc)
            new_dco = a.find("dco").get("uid")
            b.set("uid", str(self.alloc()))
            b.find("dco").set("uid", new_dco)
            refs = a.find("dco/termList")
            for r in refs:
                r.set("uid", {old_a: a.get("uid"), old_b: b.get("uid")}.get(r.get("uid"), r.get("uid")))
            d = a.find("dco")
            d.find("typeDesc").text = "TypeID(%d)" % self.heap_tid(typ)
            tb = lvheap.parse_bounds(d.find("termBounds").text)
            d.find("termBounds").text = lvheap.fmt_bounds((32 + 8 * row, tb[1], 40 + 8 * row, tb[3]))
            tl.extend([a, b])
            ET.SubElement(dl, "SL__arrayElement", {"uid": new_dco})
            return a, b
        ra, rb = add_pair(ret_pair, unlabel(rt), 0)
        self.ends[(uid, "return type")] = (ra.get("uid"), diag)
        self.ends[(uid, out_key(el, "return value"))] = (rb.get("uid"), diag)
        if dict(outs).get("return value"):
            self.net_type[dict(outs)["return value"]] = unlabel(rt)
        for i, ((k, _), typ) in enumerate(zip(params, ptypes)):
            a, b = add_pair(par_pair, typ, i + 1)
            self.ends[(uid, k)] = (a.get("uid"), diag)
            vk = rep_key("value", i)
            self.ends[(uid, out_key(el, vk))] = (b.get("uid"), diag)
            if dict(outs).get(vk):
                self.net_type[dict(outs)[vk]] = typ
        if dict(outs).get("error out"):
            self.net_type[dict(outs)["error out"]] = type_tree(self.ERROR_CLUSTER_TYPE)
        tl.set("elements", str(len(tl)))
        dl.set("elements", str(len(dl)))
        bb = lvheap.parse_bounds(node.find("bounds").text)
        node.find("bounds").text = lvheap.fmt_bounds((0, 0, 33 + 8 * (1 + len(params)), bb[3] - bb[1]))
        for e in node.iter("typeDesc"):
            e.attrib.pop("_t", None)
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        self.report.append("%s (%d parameter(s)) <- %s" % (kind, len(params), src))

    def add_expr_node(self, el):
        """An Expression Node (exprNode): one input and one output bDDCO typed with the wired
        numeric type, the formula as the text of its textNodeLabel and errOfst = the formula's
        length - read off NI's Bandlimited Signal Generation.vi (`n/4.0+0.5`, errOfst 09)."""
        self.check_attrs(el, ("text",))
        text = unescape(el.get("text") or "")
        if not text or len(text.encode("mac_roman", "replace")) > 0xFF:
            raise Unsupported("Expression Node %s: text %r is not composable" % (el.get("uid"), text))
        ins, outs = dict(pairs(el.get("inputs"))), dict(pairs(el.get("outputs")))
        src_net = ins.get("input")
        tree = self.net_type.get(src_net) if src_net else None
        if tree is None or not (tree.get("Type") or "").startswith("Num"):
            raise Unsupported("Expression Node %s: needs a numeric wire into input" % el.get("uid"))
        diag = self.diag_of(el)
        got = self.instantiate("node/exprNode", own_uid=el.get("uid"))
        if got is None:
            raise Unsupported("no exprNode part harvested")
        node, _, src = got
        tin, tout = list(node.find("termList"))
        for t in (tin, tout):
            t.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(lvheap.strip_label(tree))
        for e in node.iter("typeDesc"):
            e.attrib.pop("_t", None)
        tw = max(20, 6 * len(text))
        lab = node.find("textNodeLabel")
        lab.find("textRec/text").text = '"%s"' % lv_text(text)
        lab.find("bounds").text = lvheap.fmt_bounds((0, 8, 17, 8 + tw))
        tout.find("dco/termBounds").text = lvheap.fmt_bounds((0, 8 + tw, 17, 16 + tw))
        b = lvheap.parse_bounds(node.find("bounds").text)
        node.find("bounds").text = lvheap.fmt_bounds((b[0], b[1], b[0] + 17, b[1] + 16 + tw))
        node.find("errOfst").text = heap_uint(len(text.encode("mac_roman", "replace")))
        self.ends[(el.get("uid"), "input")] = (tin.get("uid"), diag)
        self.ends[(el.get("uid"), "output")] = (tout.get("uid"), diag)
        if outs.get("output"):
            self.net_type[outs["output"]] = lvheap.strip_label(tree)
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        self.report.append("Expression Node %r <- %s" % (text, src))

    # a Formula Node's declaration keywords -> AIXML type (LabVIEW Help, "Formula Node Syntax")
    FORMULA_TYPES = {"float": "double", "float64": "double", "float32": "single", "int": "int32",
                     "int8": "int8", "int16": "int16", "int32": "int32", "int64": "int64",
                     "uInt8": "uint8", "uInt16": "uint16", "uInt32": "uint32", "uInt64": "uint64"}

    def _formula_declared(self, code):
        """{variable: AIXML type} for the variables a Formula Node's code DECLARES, scalars only
        (`uInt32 t0,t1;`, `float64 x = 1;`); an array declaration is left to the default."""
        out = {}
        body = re.sub(r"/\*.*?\*/|//[^\n]*", " ", code, flags=re.S)
        for m in re.finditer(r"\b(%s)\s+([^;]+);" % "|".join(sorted(self.FORMULA_TYPES, key=len, reverse=True)), body):
            for part in m.group(2).split(","):
                v = re.match(r"\s*([A-Za-z_]\w*)\s*(\[)?", part)
                if v and not v.group(2):
                    out.setdefault(v.group(1), self.FORMULA_TYPES[m.group(1)])
        return out

    def add_script_node(self, el):
        """A SCRIPT NODE (MATLAB script, scriptNode): add_formula_node's shape with sNDCO
        variables, an error in and out (vblName "??") along the bottom edge, inputs of any type
        and the outputs typed as the reader read them (`scripttypes` after </VI>) - double when
        it named none. Read off NI's MATLAB script node - Lorenz Diff Eq.vi (2026-10-22).
        It also needs an NSCR link in LIbd (Node To Script, naming matscript.dll and the node's
        uid): composed without it, LabVIEW answered "Script support DLL not found" on a station
        where NI's own file compiles. pylabview neither read nor wrote that link until the
        nscr-link patch (2026-12-10); refused until then."""
        self.add_formula_node(el, script=True)
        # its NSCR link, written by write_script_links - pylabview reads and writes it since
        # 2026-12-10 (tools/pylabview/patches, nscr-link)
        self.script_links = getattr(self, "script_links", [])
        self.script_links.append(int(self.diag_of(el).placed[-1][0].get("uid")))

    def add_formula_node(self, el, script=False):
        """A FORMULA NODE (fBox): one fBoxDCO per variable on the node's border - inputs on the
        left typed with the wired value, outputs on the right typed as the code DECLARES them, a
        variable both read and written as its input, else double (LabVIEW's default for an
        undeclared output) - and the code in its formula textHair, errOfst = the code's length.
        Read off vi.lib's Native 3D Graph prep.vi (2026-10-22); NI's export carries no code, the
        reader writes it as text=."""
        self.check_attrs(el, ("text",))
        code = unescape(el.get("text") or "")
        ins, outs = pairs(el.get("inputs")), pairs(el.get("outputs"))
        key = "node/scriptNode" if script else "node/fBox"
        got = self.instantiate(key, own_uid=el.get("uid"))
        if got is None:
            raise Unsupported("no %s part harvested" % key)
        node, donor_types, src = got
        for e, tree in zip(lvheap.typeid_elements(node), donor_types):
            e.text = "TypeID(%d)" % self.heap_tid(lvheap.strip_label(tree))
        tl = node.find("termList")
        donors = list(tl)
        errs = [t for t in donors if t.findtext("dco/vblName/text") == '"??"']
        vars_ = [t for t in donors if t not in errs]
        t_in = next(t for t in vars_ if not int(t.findtext("dco/objFlags") or 0) & 1)
        t_out = next(t for t in vars_ if int(t.findtext("dco/objFlags") or 0) & 1)
        for t in vars_:
            tl.remove(t)
        declared = self._formula_declared(code) if not script else             dict(getattr(self, "script_types", {}).get(el.get("uid"), []))
        in_types = {}
        diag = self.diag_of(el)
        width = max(120, 7 * max([len(l) for l in code.split("\n")] + [10]) + 30)
        height = max(60, 16 * (code.count("\n") + 1) + 30, 24 * (max(len(ins), len(outs)) + 1))

        def term(donor, name, tree, row, out):
            t = copy.deepcopy(donor)
            lvheap.renumber(t, self.alloc)
            d = t.find("dco")
            d.find("typeDesc").text = "TypeID(%d)" % self.heap_tid(lvheap.strip_label(tree))
            d.find("typeDesc").attrib.pop("_t", None)
            d.find("vblName/text").text = '"%s"' % name
            w = max(9, 7 * len(name) + 4)
            top = 20 + 22 * row
            d.find("termBounds").text = lvheap.fmt_bounds(
                (top, width - w, top + 19, width) if out else (top, 0, top + 19, w))
            tl.append(t)
            return t

        ins = [(n, net) for n, net in ins if not (script and n == "error in")]
        outs_all = outs
        outs = [(n, net) for n, net in outs if not (script and n == "error out")]
        for row, (name, net) in enumerate(ins):
            tree = self.net_type.get(net) if net else None
            num = tree is not None and (typedef_inner(tree).get("Type") or "").startswith("Num") or (
                tree is not None and typedef_inner(tree).get("Type") == "Array" and fields(typedef_inner(tree))
                and (fields(typedef_inner(tree))[0].get("Type") or "").startswith("Num"))
            if tree is None or not (num or script):
                raise Unsupported("%s %s: input %r needs a numeric wire" % (el.get("_name"), el.get("uid"), name))
            in_types[name] = tree
            t = term(t_in, name, tree, row, False)
            self.ends[(el.get("uid"), name)] = (t.get("uid"), diag)
        for row, (name, net) in enumerate(outs):
            tree = in_types.get(name)
            if tree is None:
                tree = type_tree(declared.get(name, "double"), _top=False)
            t = term(t_out, name, tree, row, True)
            # a variable on both sides has two ends of one name: out_key keys the output apart
            self.ends[(el.get("uid"), out_key(el, name))] = (t.get("uid"), diag)
            if net:
                self.net_type[net] = lvheap.strip_label(tree)
        for t in errs:
            # the script node's error in (left) and out (right), along the bottom edge
            out = bool(int(t.findtext("dco/objFlags") or 0) & 1)
            d = t.find("dco")
            d.find("termBounds").text = lvheap.fmt_bounds(
                (height - 10, width - 9, height, width) if out else (height - 10, 0, height, 9))
            name = "error out" if out else "error in"
            if not out and dict(pairs(el.get("inputs"))).get("error in"):
                t.find("objFlags").text = "32832"
            self.ends[(el.get("uid"), out_key(el, name) if out else name)] = (t.get("uid"), diag)
            if out and dict(outs_all).get("error out"):
                self.net_type[dict(outs_all)["error out"]] = type_tree("cluster{bool.status,int32.code,string.source}")
        tl.set("elements", str(len(tl)))
        node.find("formula/text").text = '"%s"' % code
        if node.find("errOfst") is not None:
            node.find("errOfst").text = heap_uint(len(code.encode("mac_roman", "replace")))
        b = lvheap.parse_bounds(node.find("bounds").text)
        node.find("bounds").text = lvheap.fmt_bounds((b[0], b[1], b[0] + height, b[1] + width))
        node.find("contRect").text = lvheap.fmt_bounds((b[0] + 8, b[1] + 8, b[0] + height - 8, b[1] + width - 8))
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        self.report.append("%s (%d in, %d out) <- %s" % (el.get("_name"), len(ins), len(outs), src))

    def add_vi_server_ref(self, el):
        """VI Server Reference: element="<label>" is a reference to that front-panel object (a
        ctlRefConst naming its ddo, typed with the strictly typed control refnum); type="{LV.VI}"
        with the output This VI is the VI's own reference. Both carry an oMId and a label."""
        self.check_attrs(el, ("element", "type"))
        diag = self.diag_of(el)
        outs = pairs(el.get("outputs"))
        element = unescape(el.get("element") or "")
        pane_uid = None
        # element="" is a control whose label is EMPTY (ex_EditUserDefinedProperties' Facade 1.vi),
        # not the VI's own reference - that one carries type="{LV.VI}" and no element at all
        has_element = el.get("element") is not None and (element or element in getattr(self, "fp_info", {}))
        if has_element:
            info = getattr(self, "fp_info", {}).get(element)
            pane_uid = self._pane_uid(element) if info is None else None
            if info is None and pane_uid is None:
                raise Unsupported("VI Server Reference %s: no control %r" % (el.get("uid"), element))
            degraded = getattr(self, "degraded_controls", {}).get(element)
            if degraded is not None:
                # a reference to a graph composed as its plain type is a reference of the PLAIN
                # class, and a subVI that takes the graph's class rejects it - NI's fuzzy greenhouse
                # example hands its XY graph's reference to FL Plot Variable's `graph refnum`:
                # `Wire: Class conflict` (2026-11-06); the binding nodes refuse the same way
                raise Unsupported("VI Server Reference %s: %r has style %r, which has no part here - "
                                  "composed as a plain %s, its reference would be of that class, not "
                                  "the control's" % (el.get("uid"), element, degraded[0], degraded[1]))
            if pane_uid is not None:
                # a reference to a PANE (the 3D Math Plots' facades, their panel pane): a plain
                # LV.Pane refnum naming the pane object
                tree = refnum_type("LV.Pane", plain_class=True)
                tree.set("Label", element)
            else:
                tree = control_ref_type(info[1], element, style=getattr(self, "graph_styles", {}).get(element))
            key, text = "node/ctlRefConst/control", element
        else:
            if (el.get("type") or "").strip() != "{LV.VI}":
                raise Unsupported("VI Server Reference %s: %r is not composable yet" % (el.get("uid"), el.get("type")))
            tree = refnum_type("LV.VI", plain_class=True)
            tree.set("Label", "This VI")
            key, text = "node/ctlRefConst/thisvi", "This VI"
        got = self.instantiate(key, own_uid=el.get("uid"))
        if got is None:
            raise Unsupported("VI Server Reference %s: no %s part harvested" % (el.get("uid"), key))
        node, _, src = got
        t = node.find("termList/SL__arrayElement")
        t.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(tree)
        node.find("oMId").text = self._om_id_of(tree)
        lab = node.find("label")
        if lab is not None:
            lab.find("textRec/text").text = '"%s"' % lv_text(text)
            lb = lvheap.parse_bounds(lab.find("bounds").text)
            lab.find("bounds").text = lvheap.fmt_bounds((lb[0], lb[1], lb[2], lb[1] + max(8, 6 * len(text))))
        if has_element:
            node.find("ddo").set("uid", pane_uid or info[2].find("ddo").get("uid"))
        for e in node.iter("typeDesc"):
            e.attrib.pop("_t", None)
        for tname, net in outs:
            self.ends[(el.get("uid"), tname)] = (t.get("uid"), diag)
            if net:
                self.net_type[net] = lvheap.strip_label(tree)
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        self.report.append("VI Server Reference %s <- %s" % (text, src))

    def add_static_ref(self, el):
        """Static VI Reference: a statVIRef node (label = the VI's name, connectorTM = its pane,
        one VI-refnum output) and a link pair - BSVR in the VI's block typed with the VI refnum,
        SVVI in the diagram's naming the node by uid - as LabVIEW wrote them for Clear Errors.vi."""
        self.check_attrs(el, ("target", "strict"))
        target = unescape(el.get("target") or "")
        strict = (el.get("strict") or "").lower() == "true"
        if self.resolver is None:
            self.resolver = resolve.Resolver()
        res = self.resolver.resolve(target, self.search_dirs, getattr(self, "caller_file", None))
        if "error" in res:
            raise Unsupported("Static VI Reference %s: %s" % (el.get("uid"), res["error"]))
        callee = lvheap.Bundle(_extract_callee(res["path"]))
        conp = int(callee.main.find("CONP/Section/TypeDesc").get("TypeID"))
        pane = callee.tree(callee.flat_of_consolidated(conp))
        diag = self.diag_of(el)
        got = self.instantiate("node/statVIRef", own_uid=el.get("uid"))
        if got is None:
            raise Unsupported("Static VI Reference %s: no statVIRef part harvested" % el.get("uid"))
        node, _, src = got
        vi_ref = refnum_type("LV.VI", plain_class=True)
        if strict:
            # a STRICTLY TYPED reference: the VI refnum holds the callee's connector pane - the
            # same Function type as connectorTM - and the node carries 0x10000000 (NI's
            # ODE-PredatorPrey.vi: objFlags 268435968 against 512)
            vi_ref.append(copy.deepcopy(pane))
            f = node.find("objFlags")
            if f is None:
                f = ET.Element("objFlags")
                node.insert(0, f)
            f.text = str(int(f.text or 0) | 0x10000000)
        t = node.find("termList/SL__arrayElement")
        t.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(vi_ref)
        node.find("connectorTM").text = "TypeID(%d)" % self.heap_tid(pane)
        for e in node.iter("typeDesc"):
            e.attrib.pop("_t", None)
        lab = node.find("label")
        if lab is not None:
            name = target.split(":")[-1]
            lab.find("textRec/text").text = '"%s"' % name
            lb = lvheap.parse_bounds(lab.find("bounds").text)
            lab.find("bounds").text = lvheap.fmt_bounds((lb[0], lb[1], lb[2], lb[1] + max(8, 5 * len(name))))
        for tname, net in pairs(el.get("outputs")):
            self.ends[(el.get("uid"), tname)] = (t.get("uid"), diag)
            if net:
                self.net_type[net] = vi_ref
        self.static_links = getattr(self, "static_links", {})
        link = self.static_links.setdefault(res["path"], dict(res, offsets=[]))
        link["offsets"].append(int(node.get("uid")))
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        self.report.append("Static VI Reference %r <- %s" % (target, src))

    def write_links(self):
        """VIVI into LIvi/LVIN and IUVI into LIbd/BDHP, one pair per callee."""
        lvin = self.main.find("LIvi/Section/LVIN")
        bdhp = self.main.find("LIbd/Section/BDHP")
        # LinkSaveFlag stays 0: the qualified name is ABSOLUTE. 2 makes it RELATIVE to the caller's
        # - what LabVIEW writes for a callee in the caller's own library - and on a caller outside
        # any library LabVIEW then DIED on load, "DAbort ConvertRelativeLinkRefNameToAbsolute:
        # *relativeNameEncoding > referName.NumElts()" (t50_call, 2026-10-11). So a library member
        # is named in FULL instead (link_qual).
        attrs = {"LinkSaveFlag": "0", "VILinkLibVersion": "1", "VILinkFieldA": "0", "VILinkField4": "1",
                 "VILinkFieldB": "", "VILinkFieldC": "", "VILinkFieldD": "0", "TypedLinkFlags": "0"}
        def path_ref(holder, tag, tpval, comps):
            pr = ET.SubElement(holder, tag, {"Ident": "PTH0", "TpVal": tpval})
            for c in comps:
                ET.SubElement(pr, "String").text = c or None
            return pr
        for path, link in self.links.items():
            cons = self.types.use(self.types.register(link["pane"]))
            for tag, holder in (("VIVI", lvin), ("IUVI", bdhp)):
                rec = ET.SubElement(holder, tag, dict(attrs))
                qual = ET.SubElement(rec, "LinkSaveQualName")
                for q in link["qual"]:
                    ET.SubElement(qual, "String").text = q
                path_ref(rec, "LinkSavePathRef", *link["path_ref"])
                ET.SubElement(rec, "TypeDesc", {"TypeID": str(cons) if tag == "VIVI" else "0"})
                if tag == "IUVI":
                    ol = ET.SubElement(rec, "LinkOffsetList")
                    for uid in link["offsets"]:
                        ET.SubElement(ol, "Offset").text = "0x%04X" % uid
                    # a library member's diagram record names the .lvlib; anything else zero-fills
                    if link["lib_ref"]:
                        path_ref(rec, "VILSPathRef", *link["lib_ref"])
                    else:
                        ET.SubElement(rec, "VILSPathRef", {"Ident": "PTH0", "TpVal": "0", "ZeroFill": "True"})
                    ET.SubElement(rec, "IUseStr")
        for path, link in self.prop_accessors.items():
            # a class property row's accessor: VIVI only, its pane typed (NI's SFTP List Directory.vi)
            rec = ET.SubElement(lvin, "VIVI", dict(attrs))
            qual = ET.SubElement(rec, "LinkSaveQualName")
            for q in link["qual"]:
                ET.SubElement(qual, "String").text = q
            path_ref(rec, "LinkSavePathRef", *link["path_ref"])
            ET.SubElement(rec, "TypeDesc", {"TypeID": str(self.types.use(self.types.register(link["pane"])))})
            link["rec"] = rec
        self.write_class_links(lvin, bdhp, path_ref)
        self.write_typedef_links(lvin, path_ref, attrs)
        self.write_xctl_links(lvin, path_ref)
        self.write_dotnet_links(lvin)
        self.write_clfn_links(bdhp, path_ref)
        self.write_script_links(bdhp)
        for rec in getattr(self, "xnode_vi", []):
            lvin.append(rec)
        for rec in getattr(self, "xnode_bd", []):
            bdhp.append(rec)
        # NOT for an XControl member: with VILB LabVIEW holds it to the XControl's abilities and
        # wants Display State / Data typed by the .xctl's own State and Data typedefs, which AIXML
        # does not carry - t140's facade went "Ability State is missing" and "incorrect datatype";
        # without it the member stays loose and runs (A/B, 2026-10-22)
        owner_lib = (getattr(self, "class_member_of", None) or [None])[-1]
        if owner_lib:
            # a library member's FIRST link names its library FILE: VILB, LinkSaveFlag 2, no
            # qualified name, the path relative to the VI (NI's Get Directory.vi:
            # ["", "MGI Path Selector.lvclass"]). LIBN alone left a class member "Only VIs owned
            # by a LabVIEW class may use dynamic terminals" (the XControl sweep, 2026-10-22)
            if self.resolver is None:
                self.resolver = resolve.Resolver()
            owners = self.resolver._owner_files(owner_lib, self.search_dirs)
            if owners:
                rec = ET.Element("VILB", {"LinkSaveFlag": "2"})
                ET.SubElement(rec, "LinkSaveQualName")
                path_ref(rec, "LinkSavePathRef", *self.resolver.ref(owners[0], getattr(self, "caller_file", None)))
                lvin.insert(0, rec)
            else:
                self.report.append("NOTE: %s not found - written without its VILB link" % owner_lib)
        vi_ref_cons = None
        for path, link in getattr(self, "static_links", {}).items():
            if vi_ref_cons is None:
                vi_ref_cons = self.types.use(self.types.register(refnum_type("LV.VI", plain_class=True)))
            for tag, holder in (("BSVR", lvin), ("SVVI", bdhp)):
                rec = ET.SubElement(holder, tag, dict(attrs, VILinkProp2="0") if tag == "BSVR" else dict(attrs))
                qual = ET.SubElement(rec, "LinkSaveQualName")
                for q in link["qual"]:
                    ET.SubElement(qual, "String").text = q
                path_ref(rec, "LinkSavePathRef", *link["path_ref"])
                ET.SubElement(rec, "TypeDesc", {"TypeID": str(vi_ref_cons) if tag == "BSVR" else "0"})
                if tag == "SVVI":
                    ol = ET.SubElement(rec, "LinkOffsetList")
                    for uid in link["offsets"]:
                        ET.SubElement(ol, "Offset").text = "0x%04X" % uid
                    if link["lib_ref"]:
                        path_ref(rec, "VILSPathRef", *link["lib_ref"])
                    else:
                        ET.SubElement(rec, "VILSPathRef", {"Ident": "PTH0", "TpVal": "0", "ZeroFill": "True"})

    def renumber_piccs(self):
        """Give the graph pictures LabVIEW's numbering: in HEAP ORDER from 2, one PICC section
        per reference. NI's converter writes exactly that (42 references, 2..43, in document
        order, on probes/pgraph.xml); the composer numbered them in INSTANTIATION order and let
        identical pictures share one section, and a composed graph VI then logged "bad mutex
        verifier in ThMutexDestroy" on load (2026-10-10)."""
        piccs = getattr(self, "piccs", None)
        circular = self._circular_scale_moves()     # a knob's centre moves with or without pictures
        if not piccs:
            for e in self.fp.iter():
                e.attrib.pop("_donor_bounds", None)
            return
        refs = [e for heap in (self.fp, self.bd) for e in heap.iter("ImageInternalsResID")
                if (e.text or "").strip().isdigit() and int(e.text) in piccs]
        moved = self._picc_moves()
        moved.update(circular)
        fresh = {}
        for n, e in enumerate(refs, start=2):
            fresh[n] = shift_picc(piccs[int(e.text)], *moved[id(e)]) if id(e) in moved else piccs[int(e.text)]
            e.text = str(n)
        self.piccs = fresh
        for e in self.fp.iter():
            e.attrib.pop("_donor_bounds", None)

    def _picc_moves(self):
        """For each picture reference inside a front-panel object placed away from where its part
        sat on the donor's panel: (donor bounds, dy, dx). A PICC picture - a scale's tick, a
        graph's axis line - is drawn in ABSOLUTE panel coordinates (a slide indicator cut at
        (283, 247) draws its tick at (317, 247..251)), so it has to move as far as the object
        did; left behind, a slide drew its ticks 70 px beside its bar (the demo project of
        2026-11-20). Only a picture whose points lie on the donor object is moved: a scrollbar's
        pictures are relative, and a knob cut from a control inside a container draws in that
        container's frame."""
        out = {}
        for ddo in self.fp.iter():
            donor = ddo.get("_donor_bounds")
            if not donor or not ddo.findtext("bounds"):
                continue
            dt, dl, db, dr = lvheap.parse_bounds(donor)
            t, l = lvheap.parse_bounds(ddo.findtext("bounds"))[:2]
            if (t, l) == (dt, dl):
                continue
            for e in ddo.iter("ImageInternalsResID"):
                out[id(e)] = ((dt, dl, db, dr), t - dt, l - dl)
        return out

    def _circular_scale_moves(self):
        """A KNOB's (or dial's) round scale keeps its centre ABSOLUTE (`scaleCenter`, hex y then x)
        - and in the frame of whatever held the donor's knob: Pulse Demo.vi's knob, at (197, 42)
        in its container, has its centre at (354, 110), the middle of its body (part 1, (26..86,
        33..95)) once the container's (101, 4) is added. Composed elsewhere the scale, its labels
        and its pointer were drawn 60 px above and 30 px beside the knob (the demo project of
        2026-11-20). The centre is set to the middle of the body where the object now sits, and
        the object's pictures move as far as the centre did - their frame is the centre's, so no
        on-the-donor test applies. Returns {id(ImageInternalsResID): (None, dy, dx)}."""
        out = {}
        for ddo in self.fp.iter():
            if not ddo.get("_donor_bounds") or not ddo.findtext("bounds"):
                continue
            centres = [s for s in ddo.iter("scaleCenter") if re.fullmatch(r"[0-9A-Fa-f]{8}", (s.text or "").strip())]
            body = next((p for p in (ddo.find("partsList") if ddo.find("partsList") is not None else [])
                         if p.findtext("partID") == "1" and p.findtext("bounds")), None)
            if not centres or body is None:
                continue
            t, l = lvheap.parse_bounds(ddo.findtext("bounds"))[:2]
            bt, bl, bb, br = lvheap.parse_bounds(body.findtext("bounds"))
            cy, cx = t + (bt + bb) // 2, l + (bl + br) // 2
            oy, ox = struct.unpack(">2h", bytes.fromhex(centres[0].text.strip()))
            dy, dx = cy - oy, cx - ox
            if not (dy or dx):
                continue
            for s in centres:
                y, x = struct.unpack(">2h", bytes.fromhex(s.text.strip()))
                s.text = struct.pack(">2h", y + dy, x + dx).hex().upper()
            for e in ddo.iter("ImageInternalsResID"):
                out[id(e)] = (None, dy, dx)
        return out

    @staticmethod
    def _class_version(lvclass):
        """The version a class LINK RECORD holds (DyOM, FPPI, DDPI, TCPI): the class's
        NI.LVClass.LowestCompatibleVersion, else its NI.Lib.Version - four uint16, big-endian, one
        integer (1.0.0.0 is 281474976710656). Counted 2026-12-14 on LabVIEW 2026's vi.lib: of the
        records naming a class whose two versions differ (AppBuilder's AB_Build.lvclass 1.0.0.60,
        lowest compatible 1.0.0.45, and kin), 93 of 93 hold the lowest compatible version. Until that
        day this wrote NI.Lib.Version, which loaded too (docs/aixml-backends.md)."""
        try:
            props = {p.get("Name"): (p.text or "").strip() for p in ET.parse(lvclass).getroot().iter("Property")}
            text = props.get("NI.LVClass.LowestCompatibleVersion") or props.get("NI.Lib.Version")
            if text:
                parts = [int(x) for x in text.split(".")][:4] + [0, 0, 0, 0]
                return sum(v << (48 - 16 * i) for i, v in enumerate(parts[:4]))
        except (ET.ParseError, OSError, ValueError):
            pass
        return 1 << 48

    @staticmethod
    def _lit(data):
        """Bytes as pylabview reads a string back: a control byte as the literal text `&#xNN;` -
        EXCEPT TAB and LF, which pylabview neither escapes nor unescapes (LVxml's control-char
        list leaves out 0x09 and 0x0A), so those go in RAW - and a byte above 0x7E as its
        MacRoman character, the file's encoding. Written as `&#x09;` / `&#x0A;` they stayed six
        characters long in the file: a class-link content of 9 or 10 - the eighth method a VI
        calls - and LabVIEW refused the VI, `linker info inconsistent`, Error 74 (the user's
        bug report, 2026-10-12). A nested method name's length byte goes through here too."""
        out = []
        for b in data:
            if b in (0x09, 0x0A):
                out.append(chr(b))
            elif b < 0x20:
                out.append("&#x%02X;" % b)
            elif b > 0x7E:
                out.append(bytes([b]).decode("mac_roman"))
            else:
                out.append(chr(b))
        return "".join(out)

    # the terminals every XControl property and method VI carries, which the node does not show
    XCTL_STANDARD = {"Display State In", "Display State Out", "Container State", "error in (no error)",
                     "error in", "error out"}

    def _xctl_instance_of(self, el):
        """(AIXML control element, .xctl name) when el's link= names an XControl instance."""
        link = unescape(el.get("link") or "")
        if not link:
            return None
        for e in self._elements:
            if e.tag in ("Control", "Indicator") and unescape(e.get("_name") or "") == link \
                    and e.get("uid") in getattr(self, "xcontrol_given", {}):
                return e, self.xcontrol_given[e.get("uid")]
        return None

    def _xctl_members(self, name):
        """The .xctl's declared properties {identifier: [property VI paths]} and methods
        {VI name: path}, from its XML (`Property Folder` / `Method VI` items, URLs relative to
        the .xctl FILE treated as a directory)."""
        f = self._xctl_file(name)
        root = ET.parse(resolve.materialize(f) or f).getroot()
        props, meths = {}, {}

        def path_of(url):
            # a SYMBOLIC URL - `/<vilib>/Math Plots/3D Math Plots/...`, as NI's 3D Surface.xctl
            # lists its property VIs - starts at that installation folder, not at the .xctl
            return self._lib_item_path(f, url)
        for item in root.iter("Item"):
            if item.get("Type") == "Property Folder":
                pid = next((p.text for p in item.findall("Property") if p.get("Name") == "NI.LibItem.Prop.Identifier"),
                           item.get("Name"))
                props[pid] = [path_of(i.get("URL")) for i in item.findall("Item") if i.get("URL")]
            elif item.get("Type") == "Method VI" and item.get("URL"):
                meths[item.get("Name")] = path_of(item.get("URL"))
        return props, meths

    def _vi_pane_terms(self, path):
        """[(label, type, is_output)] of a VI's connector pane, the XControl standard ones left out."""
        callee = lvheap.Bundle(_extract_callee(path))
        conp = int(callee.main.find("CONP/Section/TypeDesc").get("TypeID"))
        out = []
        for slot in [c for c in callee.tree(callee.flat_of_consolidated(conp)) if c.tag == "TypeDesc"]:
            if slot.get("Type") == "Void":
                continue
            lab = slot.get("Label") or (typedef_inner(slot).get("Label") if typedef_inner(slot) is not None else "")
            if lab in self.XCTL_STANDARD:
                continue
            t = copy.deepcopy(slot)
            for k in [k for k in t.attrib if k.startswith("ref.")]:
                del t.attrib[k]
            out.append((lab, lvheap.strip_label(t), bool(int(slot.get("ref.Flags") or "0", 16) & 0x100)))
        return out

    def add_xctl_node(self, el, inst, xctl):
        """An XControl's OWN property or method on its instance: an implicit propNode/invokeNode
        bound to the xControl object, typed by an XControl refnum (LVObjCtl 0x0006, LVXC, the
        data type inside, items [file, name]), nodeName the .xctl's name cut to 31 characters,
        code -1 - read off NI's Run Dual Mode Thermometer XControl.vi (2026-10-23). A property is
        one propItem named by its identifier, typed by its read VI's `Value`; a method one row per
        parameter of its method VI - its single output the RETURN VALUE, named after the method
        (left Void 0x30000, right the type 0x10001), an input left the type, right Void 0x20001.
        Their HXCI link is written by write_xctl_links."""
        is_prop = el.get("_name") == "Property Node"
        props, meths = self._xctl_members(xctl)
        info = self.fp_info[unescape(inst.get("_name"))]
        data_t = lvheap.strip_label(info[1])
        file_name = os.path.basename(self._xctl_file(xctl))
        ref = ET.Element("TypeDesc", {"Type": "Refnum", "RefType": "LVObjCtl", "CtlFlags": "0x0006", "HasItem": "1",
                                      "ItmIdent": "LVXC", "Format": "inline"})
        ref.append(copy.deepcopy(data_t))
        for t in (file_name, os.path.splitext(file_name)[0]):
            ET.SubElement(ref, "Item", {"Text": t})
        got = self.instantiate("node/xctl/prop" if is_prop else "node/xctl/invoke", own_uid=el.get("uid"))
        if got is None:
            raise Unsupported("no XControl %s part harvested" % ("property" if is_prop else "method"))
        node, donor_types, src = got
        for e, tree in zip(lvheap.typeid_elements(node), donor_types):
            e.text = "TypeID(%d)" % self.heap_tid(lvheap.strip_label(tree))
        diag = self.diag_of(el)
        tl = node.find("termList")
        own = [t for t in tl if t.find("dco").get("class") == "hGrowCItem"]
        rows = [t for t in tl if t not in own]
        for t in rows:
            tl.remove(t)
        roles = {0x10000: ("reference", True), 0x40001: ("reference out", False),
                 0x20000: ("error in (no error)", True), 0x80001: ("error out", False)}
        uid = el.get("uid")
        for t in own:
            name, sink = roles.get(int(t.find("dco").findtext("objFlags") or 0), (None, None))
            if name in ("reference", "reference out"):
                labelled = copy.deepcopy(ref)
                labelled.set("Label", "reference")
                t.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(labelled)
            if name:
                self.ends[(uid, name if sink else out_key(el, name))] = (t.get("uid"), diag)
        for n, net in pairs(el.get("outputs")):
            # the fixed outputs' wires: an error chain on from an XControl's property node was
            # "the type of '1073.error out' is not known" (2D Interpolation.vi, 2026-10-23)
            if net and n == "error out":
                self.net_type[net] = type_tree("cluster{bool.status,int32.code,string.source}")
            elif net and n == "reference out":
                self.net_type[net] = copy.deepcopy(ref)
        width = lvheap.parse_bounds(node.find("bounds").text)
        width = width[3] - width[1]
        dl = node.find("dcoList")
        for c in list(dl):
            dl.remove(c)

        def row_term(proto, tree, dco_flags, term_flags, top, left, right):
            t = copy.deepcopy(proto)
            lvheap.renumber(t, self.alloc)
            d = t.find("dco")
            d.find("typeDesc").text = "TypeID(%d)" % self.heap_tid(tree)
            if d.find("objFlags") is None:
                d.insert(0, ET.Element("objFlags"))
            d.find("objFlags").text = str(dco_flags)
            if term_flags:
                if t.find("objFlags") is None:
                    t.insert(0, ET.Element("objFlags"))
                t.find("objFlags").text = str(term_flags)
            elif t.find("objFlags") is not None:
                t.remove(t.find("objFlags"))
            d.find("termBounds").text = lvheap.fmt_bounds((top, left, top + 16, right))
            tl.append(t)
            ET.SubElement(dl, "SL__arrayElement", {"uid": d.get("uid")})
            return t
        proto = rows[0]
        half = width // 2
        ins = dict(pairs(el.get("inputs")))
        if is_prop:
            # one row per field, 16 px apart from y=9 like LabVIEW's own property nodes; several
            # in one node are what NI's 3D Surface hosts write (2D Interpolation.vi: Active Plot,
            # Surface Color Ramp, Plot Opacity), refused until 2026-10-23
            fields_ = [x for x in split_top(el.get("fields") or "") if x]
            for r, field in enumerate(fields_):
                access, _, pid = unescape(field).partition("+")
                if pid not in props:
                    raise Unsupported("Property Node %s: %s declares no property %r" % (uid, xctl, pid))
                vt = None
                for pv in props[pid]:
                    vt = next((t for lab, t, o in self._vi_pane_terms(pv) if lab == "Value"), None)
                    if vt is not None:
                        break
                if vt is None:
                    raise Unsupported("Property Node %s: no `Value` on %s's property VIs" % (uid, pid))
                item_t = copy.deepcopy(vt)
                set_label(item_t, pid)
                read = access == "read"
                t = row_term(proto, item_t, 1 if read else 0, 0 if read else (32768 if ins.get(pid) else 0),
                             9 + 16 * r, 0, width)
                pi = t.find("dco/propList/SL__arrayElement")
                lvheap.renumber(pi, self.alloc)
                omid = ET.Element("TypeDesc", {"Type": "VoidBlock", "Format": "inline"})
                omid.append(copy.deepcopy(ref))
                pi.find("omidTypeDesc").text = "TypeID(%d)" % self.heap_tid(omid)
                val = copy.deepcopy(vt)
                set_label(val, "Value")
                pi.find("dataTypeDesc").text = "TypeID(%d)" % self.heap_tid(val)
                pi.find("PropItemName").text = '"%s"' % pid
                pi.find("PropItemCode").text = "-1"
                self.ends[(uid, pid if not read else out_key(el, pid))] = (t.get("uid"), diag)
                for n, net in pairs(el.get("outputs")):
                    if n == pid and net:
                        self.net_type[net] = lvheap.strip_label(vt)
            nrows = len(fields_)
        else:
            meth = unescape(el.get("target") or "")
            if meth not in meths:
                raise Unsupported("Invoke Node %s: %s declares no method %r" % (uid, xctl, meth))
            params = self._vi_pane_terms(meths[meth])
            outs = [p for p in params if p[2]]
            if len(outs) > 1:
                raise Unsupported("Invoke Node %s: a method with %d outputs is not composable yet" % (uid, len(outs)))
            r = 0
            void = lambda lab: ET.Element("TypeDesc", {"Type": "Void", "Format": "inline", "Label": lab})
            for lab, t_, _ in outs:
                lt = copy.deepcopy(t_)
                lt.set("Label", meth)
                row_term(proto, void(meth), 0x30000, 0, 9 + 16 * r, 0, half)
                t = row_term(proto, lt, 0x10001, 0, 9 + 16 * r, half, width)
                self.ends[(uid, out_key(el, meth))] = (t.get("uid"), diag)
                for n, net in pairs(el.get("outputs")):
                    if n == meth and net:
                        self.net_type[net] = lvheap.strip_label(t_)
                r += 1
            for lab, t_, _ in [p for p in params if not p[2]]:
                lt = copy.deepcopy(t_)
                lt.set("Label", lab)
                t = row_term(proto, lt, 0, 32768 if ins.get(lab) else 0, 9 + 16 * r, 0, half)
                row_term(proto, void(lab), 0x20001, 0, 9 + 16 * r, half, width)
                self.ends[(uid, lab)] = (t.get("uid"), diag)
                r += 1
            node.find("methName").text = '"%s"' % meth
            node.find("methCode").text = "-1"
            nrows = r
        dl.set("elements", str(len(dl)))
        tl.set("elements", str(len(tl)))
        node.find("nodeName").text = '"%s"' % os.path.splitext(file_name)[0][:31]
        node.find("ddo").set("uid", info[2].find("ddo").get("uid"))
        b = lvheap.parse_bounds(node.find("bounds").text)
        node.find("bounds").text = lvheap.fmt_bounds((b[0], b[1], b[0] + 9 + 16 * nrows + 1, b[3]))
        lab = node.find("label")
        if lab is not None and lab.find("textRec/text") is not None:
            lab.find("textRec/text").text = '"%s"' % lv_text(unescape(inst.get("_name")))
        for e in node.iter("typeDesc"):
            e.attrib.pop("_t", None)
        self.xctl_bd_nodes = getattr(self, "xctl_bd_nodes", [])
        self.xctl_bd_nodes.append((int(node.get("uid")), xctl))
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        self.report.append("XControl %s %s on %r <- %s" % ("property" if is_prop else "method",
                                                          el.get("fields") or el.get("target"), inst.get("_name"), src))

    CLASS_PROP_TYPE = re.compile(r"\{\s*((?:[^{}:]+\.lvlib:)*[^{}:]+\.lvclass)\s*\}", re.I)

    def _class_prop_type(self, el):
        """A Property Node on a LabVIEW CLASS wire: None when it is not one, else the qualified
        class it NAMES ("Lib.lvlib:Auto.lvclass") or "" when it leaves the class to its wire.
        NI's export writes `type="{UDClassInst}"` and never names the class (SFTP List
        Directory.vi); an author may write `type="{Auto.lvclass}"`, which also types a class
        constant wired into its `reference` (add_class_const) - issue #153."""
        t = (el.get("type") or "").replace(" ", "")
        if t == "{UDClassInst}":
            return ""
        m = self.CLASS_PROP_TYPE.fullmatch(unescape(el.get("type") or "").strip())
        return m.group(1) if m else None

    def _class_prop_defs(self, owner):
        """The Property Definitions of a .lvclass: {full name: {"short", "vis": [paths]}}, the
        full name its folders and its own name joined by ":" as LabVIEW names the property
        ("Properties:Name" in NI's File Attributes.lvclass), the VIs the accessors listed in it."""
        root = ET.parse(resolve.materialize(owner) or owner).getroot()
        out = {}

        def walk(holder, folders):
            for item in holder.findall("Item"):
                kind = item.get("Type")
                if kind == "Folder":
                    walk(item, folders + [item.get("Name")])
                elif kind == "Property Definition":
                    vis = [self._lib_item_path(owner, i.get("URL")) for i in item.iter("Item")
                           if i.get("Type") == "VI" and i.get("URL")]
                    out[":".join(folders + [item.get("Name")])] = {"short": item.get("Name"), "vis": vis}
        walk(root, [])
        return out

    def _file_class_qual(self, cls_file):
        """A .lvclass file's qualified name: its containing library (NI.Lib.ContainingLib), if any,
        then the file name."""
        try:
            root = ET.parse(resolve.materialize(cls_file) or cls_file).getroot()
        except (OSError, ET.ParseError):
            root = None
        lib = next(((p.text or "").strip() for p in (root.iter("Property") if root is not None else [])
                    if p.get("Name") == "NI.Lib.ContainingLib" and (p.text or "").strip()), None)
        return ([lib] if lib else []) + [os.path.basename(cls_file)]

    def _lib_item_path(self, f, url):
        """A library item's URL as a path: relative to the library FILE treated as a directory,
        or SYMBOLIC (`/<vilib>/net/SFTP/...`), starting at that installation folder."""
        parts = [p for p in html.unescape(url).split("/") if p]
        if parts and parts[0].startswith("<") and parts[0].endswith(">"):
            if self.resolver is None:
                self.resolver = resolve.Resolver()
            for anchor, d in self.resolver.roots:
                p = os.path.join(d, *parts[1:])
                if anchor == parts[0] and os.path.exists(p):
                    return p
        return os.path.normpath(os.path.join(f, *url.split("/")))

    def _accessor_value(self, path, read):
        """(label, type) of the value an accessor reads (its one output beside the class and the
        error cluster) or writes (its one such input); None when the VI is not that accessor."""
        vals = [(lab, t) for lab, t, out in self._vi_pane_terms(path)
                if out == read and not (t.get("Type") == "Refnum" and t.get("RefType") == "UDClassInst")]
        return vals[0] if len(vals) == 1 else None

    def _accessor_link(self, qual, vi):
        """The accessor VI a class property row calls, as a VIVI link in LIvi carrying its
        connector-pane Function type - NI's SFTP List Directory.vi links Read filename.vi and
        Read longname.vi so, with no IUVI in LIbd (the PNOM names the row). Returns its key."""
        path = os.path.normcase(os.path.abspath(vi))
        if path in self.prop_accessors:
            return path
        res = self.resolver.resolve(":".join(qual + [os.path.basename(vi)]), self.search_dirs,
                                    getattr(self, "caller_file", None))
        if "error" in res:
            raise Unsupported("class property accessor %s: %s" % (os.path.basename(vi), res["error"]))
        callee = lvheap.Bundle(_extract_callee(res["path"]))
        res = self._class_in_library(self._library_qualified(res, callee))
        conp = int(callee.main.find("CONP/Section/TypeDesc").get("TypeID"))
        self.prop_accessors[path] = dict(res, pane=callee.tree(callee.flat_of_consolidated(conp)))
        return path

    def add_class_property_node(self, el):
        """A Property Node on a CLASS wire - an LVOOP property, which reads or writes a Property
        Definition of the class through the accessor VI listed in it (issue #153). Composed from
        node/udclass/prop, cut off NI's SFTP List Directory.vi: a propNode, nodeName the class's
        name, oMId 000D, the four fixed terminals typed with the class refnum, then one propItem
        row per field - typeDesc the value labelled with the property's full name, omidTypeDesc
        VoidBlock{class refnum}, dataTypeDesc the accessor's value terminal, a
        udClassPropItemPrivInfo, and oMId the consolidated index of the class refnum type.
        LabVIEW binds each row by its PNOM link (write_class_links), naming the class and the
        accessor VI; measured by A/B on NI's own VI (2026-11-24): without the PNOMs it is eBad,
        while a PropItemCode of -1 and the name without its folder load executable. Composed
        callers write and read back what they wrote, a folder's property included."""
        self.check_attrs(el, ("fields", "type"))
        uid = el.get("uid")
        if self.target_major is not None and self.target_major < 26:
            raise Unsupported("Property Node %s: a class property node for LabVIEW 20%d is not measured yet"
                              % (uid, self.target_major))
        named = self._class_prop_type(el)
        ins = dict(pairs(el.get("inputs")))
        qual = named.split(":") if named else self._class_items(self.net_type.get(ins.get("reference")))
        if not qual:
            qual = (getattr(self, "class_names", {}).get(uid) or [""])[0].split(":")
        if not qual or not qual[-1]:
            raise Unsupported("Property Node %s: the class is not known - wire a class object into its "
                              "`reference`, or name the class in its type, type=\"{Auto.lvclass}\"" % uid)
        if self.resolver is None:
            self.resolver = resolve.Resolver()
        owners = self.resolver._owner_files(qual[-1], self.search_dirs)
        if not owners:
            raise Unsupported("Property Node %s: no %s near the VI or in the installation" % (uid, qual[-1]))
        owner = owners[0]
        # a class named WITHOUT its library gets it from the class file: every link names it
        qual = self._file_class_qual(owner) if len(qual) == 1 else qual
        defs = self._class_prop_defs(owner)
        ref = class_ref_type(":".join(qual))
        got = self.instantiate("node/udclass/prop", own_uid=uid)
        if got is None:
            raise Unsupported("no class property node part harvested (node/udclass/prop)")
        node, donor_types, src = got
        for e, tree in zip(lvheap.typeid_elements(node), donor_types):
            e.text = "TypeID(%d)" % self.heap_tid(lvheap.strip_label(tree))
        diag = self.diag_of(el)
        tl = node.find("termList")
        own = [t for t in tl if t.find("dco").get("class") == "hGrowCItem"]
        rows = [t for t in tl if t not in own]
        for t in rows:
            tl.remove(t)
        roles = {0x10000: ("reference", True), 0x40001: ("reference out", False),
                 0x20000: ("error in (no error)", True), 0x80001: ("error out", False)}
        for t in own:
            name, sink = roles.get(int(t.find("dco").findtext("objFlags") or 0), (None, None))
            if name in ("reference", "reference out"):
                labelled = copy.deepcopy(ref)
                labelled.set("Label", qual[-1].rsplit(".", 1)[0].lower())
                t.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(labelled)
            elif name == "error in (no error)":
                t.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(
                    type_tree(self.ERROR_CLUSTER_TYPE, label="error in (no error)"))
            elif name == "error out":
                t.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(
                    type_tree(self.ERROR_CLUSTER_TYPE, label="error out"))
            if not name:
                continue
            if sink:
                self.ends[(uid, name)] = (t.get("uid"), diag)
                if name == "error in (no error)":
                    self.ends[(uid, "error in")] = (t.get("uid"), diag)
            else:
                self.ends[(uid, out_key(el, name))] = (t.get("uid"), diag)
        for n, net in pairs(el.get("outputs")):
            if net and n == "error out":
                self.net_type[net] = type_tree(self.ERROR_CLUSTER_TYPE)
            elif net and n == "reference out":
                self.net_type[net] = copy.deepcopy(ref)
        width = lvheap.parse_bounds(node.find("bounds").text)
        width = width[3] - width[1]
        dl = node.find("dcoList")
        for c in list(dl):
            dl.remove(c)
        proto = rows[0]
        # the class and its ANCESTORS, nearest first: a child's wire reaches a property its
        # parent declares, bound to the class that declares it
        chain = [(owner, qual, defs)]
        for anc in self.resolver.class_parents(owner):
            chain.append((anc, self._file_class_qual(anc), self._class_prop_defs(anc)))
        fields_ = [x for x in split_top(el.get("fields") or "") if x]
        if not fields_:
            raise Unsupported("Property Node %s: no fields" % uid)
        for r, field in enumerate(fields_):
            access, _, pid = unescape(field).partition("+")
            read = access == "read"
            full = None
            for d_owner, d_qual, d_defs in chain:
                if pid in d_defs:
                    full = pid
                else:
                    hits = [k for k, d in d_defs.items() if d["short"] == pid]
                    if len(hits) > 1:
                        raise Unsupported("Property Node %s: %s names %r in several folders - write it "
                                          "with its folder: %s" % (uid, d_qual[-1], pid, ", ".join(hits)))
                    full = hits[0] if hits else None
                if full is not None:
                    break
            if full is None:
                every = sorted({k for _, _, d_defs in chain for k in d_defs})
                raise Unsupported("Property Node %s: %s has no property %r - its properties: %s. An "
                                  "accessor becomes one with lvai_create_accessors "
                                  "makeAvailableThroughPropertyNodes" % (uid, qual[-1], pid,
                                                                         ", ".join(every) or "none"))
            d_ref = class_ref_type(":".join(d_qual))
            links = self.class_props.setdefault(d_owner, {"qual": d_qual, "lib_ref": self.resolver.ref(
                d_owner, getattr(self, "caller_file", None)), "items": []})
            hit = None
            for vi in d_defs[full]["vis"]:
                v = self._accessor_value(vi, read)
                if v is not None:
                    hit = (vi, v)
                    break
            if hit is None:
                raise Unsupported("Property Node %s: %s's property %r has no %s accessor"
                                  % (uid, d_qual[-1], full, "read" if read else "write"))
            vi, (vlab, vt) = hit
            item_t = copy.deepcopy(vt)
            set_label(item_t, full)
            t = copy.deepcopy(proto)
            lvheap.renumber(t, self.alloc)
            d = t.find("dco")
            d.find("typeDesc").text = "TypeID(%d)" % self.heap_tid(item_t)
            d.find("objFlags").text = "1" if read else "0"
            if not read and ins.get(pid):
                if t.find("objFlags") is None:
                    t.insert(0, ET.Element("objFlags"))
                t.find("objFlags").text = "32768"
            elif t.find("objFlags") is not None:
                t.remove(t.find("objFlags"))
            top = 18 + 16 * r
            d.find("termBounds").text = lvheap.fmt_bounds((top, 0, top + 16, width))
            pi = d.find("propList/SL__arrayElement")
            omid = ET.Element("TypeDesc", {"Type": "VoidBlock", "Format": "inline"})
            omid.append(copy.deepcopy(d_ref))
            pi.find("omidTypeDesc").text = "TypeID(%d)" % self.heap_tid(omid)
            val = copy.deepcopy(vt)
            set_label(val, vlab)
            pi.find("dataTypeDesc").text = "TypeID(%d)" % self.heap_tid(val)
            pi.find("PropItemName").text = '"%s"' % lv_text(full)
            pi.find("PropItemCode").text = "-1"
            tl.append(t)
            ET.SubElement(dl, "SL__arrayElement", {"uid": d.get("uid")})
            links["items"].append((os.path.basename(vi), int(d.get("uid")), self._accessor_link(d_qual, vi)))
            self.ends[(uid, pid if not read else out_key(el, pid))] = (t.get("uid"), diag)
            for n, net in pairs(el.get("outputs")):
                if n == pid and net:
                    self.net_type[net] = lvheap.strip_label(vt)
        dl.set("elements", str(len(dl)))
        tl.set("elements", str(len(tl)))
        # oMId: the CONSOLIDATED type index (hex) of the class refnum, unlabelled - 000D in NI's
        # SFTP List Directory.vi and 0004 in a VI LabVIEW saved by hand (2026-11-24) both name
        # it. Kept at the donor's 000D it named this VI's error cluster, and LabVIEW died on load,
        # `Insane PropItem {size}` (docs/aixml-backends.md, "Class property nodes")
        node.find("oMId").text = "%04X" % self.types.use(self.types.register(lvheap.strip_label(ref)))
        # nodeName as LabVIEW 2026 writes it - the class's file name, "Motor.lvclass"
        node.find("nodeName").text = '"%s"' % lv_text(qual[-1])[:31]
        b = lvheap.parse_bounds(node.find("bounds").text)
        node.find("bounds").text = lvheap.fmt_bounds((b[0], b[1], b[0] + 18 + 16 * len(fields_) + 1, b[3]))
        for e in node.iter("typeDesc"):
            e.attrib.pop("_t", None)
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        self.report.append("Class property %s on %s <- %s" % (el.get("fields"), ":".join(qual), src))

    def _xctl_file(self, name):
        """The .xctl file a qualified XControl name names - beside the VI or in the installation."""
        if self.resolver is None:
            self.resolver = resolve.Resolver()
        files = self.resolver._owner_files(name.split(":")[-1], self.search_dirs)
        if not files:
            raise Unsupported("XControl %r is neither near the caller nor in the installation" % name)
        return files[0]

    # A LISTBOX and a MULTICOLUMN LISTBOX are one ddo class, `listbox`; the kind is the annex's
    # rsrcID, as a graph's is: 21791 (System Mixed Checkbox.vi, two column headers) and 21798
    # (dlgRenamedOnDisk.vi, three; NI's 3D Graph prop_value_pair_main.vi, whose property nodes
    # are LV.MulticolumnListbox) are multicolumn, 21792 (Listbox.vi) and 21805 (the 3D Graph's
    # prop_axes_main.vi) single. A single-column part under a multicolumn listbox's `Item Names`
    # node was `Property Node: Invalid property`, 2026-10-23.
    LISTBOX_KINDS = {"21791": "multi", "21798": "multi", "21792": "single", "21805": "single"}

    def add_subpanel(self, name, bounds):
        """A SUB PANEL, named after </VI> by the reader (AIXML has no element for it): the part
        fpobj/stdSubPanel - a grouper holding the stdSubPanel, cut off NI's Multiple VIs in a
        Subpanel.vi - typed by its LVObjCtl refnum, labelled, sized as the original, and put on
        the panel beside the controls. Its implicit invoke nodes find it by that label."""
        got = self.instantiate("fpobj/stdSubPanel")
        if got is None:
            raise Unsupported("Sub panel %r: no fpobj/stdSubPanel part harvested" % name)
        grp, donor_types, src = got
        for e, tree in zip(lvheap.typeid_elements(grp), donor_types):
            tree = copy.deepcopy(tree)
            if tree.get("Label") is not None:
                tree.set("Label", name)
            e.text = "TypeID(%d)" % self.heap_tid(tree)
        sp = next(p for p in grp.find("partsList") if p.get("class") == "stdSubPanel")
        dt, dl, db, dr = lvheap.parse_bounds(sp.findtext("bounds"))
        try:
            t, l, b, r = [int(x) for x in bounds.split(",")]
            h, w = max(b - t, 40), max(r - l, 60)
        except ValueError:
            h, w = db - dt, dr - dl
        dh, dw = h - (db - dt), w - (dr - dl)
        for part in sp.find("partsList"):
            bb = part.find("bounds")
            if bb is None:
                continue
            pt, pl, pb, pr = lvheap.parse_bounds(bb.text)
            if part.get("class") == "label":
                part.find("textRec/text").text = '"%s"' % lv_text(name).replace('"', "&#x22;")
                bb.text = lvheap.fmt_bounds((pt, pl, pb, pl + max(12, 6 * len(name) + 4)))
                continue
            # the frame parts keep their offset from the panel's own edges (the donor's 324 x 641)
            bb.text = lvheap.fmt_bounds((pt + dh if pt >= db - dt - 5 else pt, pl + dw if pl >= dr - dl - 5 else pl,
                                         pb + dh if pb >= db - dt - 5 else pb, pr + dw if pr >= dr - dl - 5 else pr))
        sp.find("bounds").text = lvheap.fmt_bounds((0, 0, h, w))
        self.fp_y = getattr(self, "fp_y", {0: 16, 1: 16})
        self.fp_y.setdefault(3, 16)
        top, left = self.fp_y[3], 16 + 300 * 3
        grp.find("bounds").text = lvheap.fmt_bounds((top, left, top + h, left + w))
        self.fp_y[3] += h + 32
        self.pane_z.insert(0, grp)
        self.subpanel_uid = getattr(self, "subpanel_uid", {})
        self.subpanel_uid[name] = sp.get("uid")
        self.report.append("Sub panel %r <- %s" % (name, src))

    def _look_part(self, el, name, tree, is_ind, force):
        """The force_class build_ddo takes for `look=` (CONTROL_LOOKS): `<class>@<style id>`, whose
        parts harvest_parts.py cut from real panel objects - or None for no look, the class's
        default look, or a look with no part for this type (reported, never silent)."""
        look = el.get("look")
        if look in (None, ""):
            if look == "":
                raise Unsupported("%s %r: look=\"\" - omit look= for the default; known looks: %s"
                                  % (el.tag, name, look_names()))
            return None
        got = look_wanted(unescape(look))
        if got is None:
            raise Unsupported("%s %r: look %r is not one the composer knows - known looks: %s"
                              % (el.tag, name, look, look_names()))
        full, cls, rid = got
        if cls == "stdBool" and tree.get("Type") != "Boolean":
            raise Unsupported("%s %r: look %r is a Boolean's, not a %s's" % (el.tag, name, full, tree.get("Type")))
        if cls == "stdRing" and force != "stdRing":
            raise Unsupported("%s %r: look %r is a ring's - it needs style=\"Ring\" and items=" % (el.tag, name, full))
        want, other = ("ind", "ctl") if is_ind else ("ctl", "ind")
        if DEFAULT_LOOKS.get((cls, want)) == rid:
            return None
        key, _ = self.pick("fpdco/%s@%d/" % (cls, rid), want, other, lvheap.type_key(tree))
        if key is None:
            self.report.append("look %r of %r not composed (no part for this type) - shown as the default %s"
                               % (full, name, "Boolean" if cls == "stdBool" else "Text Ring"))
            return None
        self.report.append("look %s|%s" % (name, full))
        return "%s@%d" % (cls, rid)

    def _note_degraded(self, name, style, tree):
        """A control whose STYLE had no part and was composed as its plain type (a chart as a
        cluster, a tree as a string). Kept so a node bound to it can refuse (_implicit_target)."""
        if not hasattr(self, "degraded_controls"):
            self.degraded_controls = {}
        self.degraded_controls[name] = (style, tree.get("Type"))

    def _implicit_target(self, link):
        """The <ddo> uid an IMPLICIT node bound by `link=` names: a control's data object, a
        SUB PANEL (add_subpanel) or a PANE by its label - None when nothing carries that name.

        REFUSED for a control whose style was degraded to its plain type: the node is typed by
        the control's class ({LV.WaveformChart}, {LV.TreeControl}) and LabVIEW rejects that class's
        properties and methods on a plain Cluster or String - `Invalid dotted property`, `Invalid
        method` - measured 2026-11-06 on NI's PID examples (X Scale.Range:Maximum on a chart
        composed as a cluster) and Setting Custom Tree Item Symbols.vi. Before this the VI was
        written and loaded broken; the panel-only degrade stays, it costs nothing without a node."""
        degraded = getattr(self, "degraded_controls", {}).get(link)
        if degraded is not None:
            raise Unsupported("a VI Server node is bound to %r, whose style %r has no part here - it "
                              "would be composed as a plain %s, on which the node's properties and "
                              "methods are invalid" % (link, degraded[0], degraded[1]))
        info = getattr(self, "fp_info", {}).get(link)
        if info is not None:
            return info[2].find("ddo").get("uid")
        if link in getattr(self, "subpanel_uid", {}):
            return self.subpanel_uid[link]
        return self._pane_uid(link)

    def _listbox_part(self, want, tkey):
        """The listbox part for the original's rsrcID (the reader's fpclass trailer): the same
        rsrcID first, then the same KIND, each preferring the direction, then the data type - a
        part of another type is re-typed, which loads (a NumInt32 part serves an array{int32}).

        The two Array-typed listbox parts, both cut from NI's System Mixed Checkbox.vi, KILLED
        LabVIEW on load whatever control they served - an int32 multicolumn listbox took them
        as the only 21791 parts, an array{int32} took them as its exact type (3 of the 9 composed
        examples that crashed, 2026-11-06). They are in parts/denylist.json now. For a day this
        took parts of the control's own type only, which read as the fix and moved the crash onto
        NI's Listbox.vi, whose array listbox then got those very parts."""
        rsrc = getattr(self, "_listbox_rsrc", None)
        if not rsrc:
            return None
        kind = self.LISTBOX_KINDS.get(rsrc)
        rank = []
        for k in self._keys("fpdco/listbox/"):
            try:
                txt = open(os.path.join(self.parts.d, k.replace("/", "__") + ".xml"), encoding="utf-8").read()
            except OSError:
                continue
            m = re.search(r"<partID>66</partID>\s*(?:<[^>]*>[^<]*</[^>]*>\s*)*?<rsrcID>(\d+)</rsrcID>", txt)
            r = m.group(1) if m else None
            same = 0 if r == rsrc else 1 if kind and self.LISTBOX_KINDS.get(r) == kind else None
            if same is None:
                continue
            d, t = k.split("/")[2], k.split("/")[3]
            rank.append((same, d != want, t != tkey, k))
        return min(rank)[3] if rank else None

    @staticmethod
    def _listbox_strings(ddo, given):
        """A listbox's item strings and column headers, from the reader's fpclass trailer
        ([sizes, items, headers]); without one, none. The donor part's own headers never stay:
        Exporting VIs.vi's listbox carries ONE [NULL] header, and that killed LabVIEW on load of
        NI's 3D Graph prop_axes_main.vi - `Insane object heap info: List (607): n=1: null`."""
        sizes, items, headers = given if given else ([], [], [])

        def put(parent, strs):
            for x in list(parent):
                parent.remove(x)
            for t in strs:
                ET.SubElement(parent, "SL__arrayElement").text = "[NULL]" if t is None else '"%s"' % lv_text(t).replace('"', "&#x22;")
            parent.set("elements", str(len(strs)))
        ch = ddo.find("columnHeaders")
        if ch is not None:
            put(ch, [h for h in headers] if any(h is not None for h in headers) else [])
        base = ddo.find("baseListboxItemStrings")
        if base is not None and base.find("multiDimArraySizes") is not None:
            sz = base.find("multiDimArraySizes")
            dims = sizes if len(sizes) == len(sz) else [len(items)] + [1] * (len(sz) - 1)
            for x, n in zip(list(sz), dims):
                x.text = str(n)
            put(base.find("multiDimArrayElems"), items)

    def _xcontrol_instance(self, fpdco, name):
        """Finish an xControl object: no xCtlState and no stateTD - LabVIEW builds the state from
        the XControl's State.ctl when it loads the instance (NI's Run Dual Mode Thermometer
        XControl.vi with both removed loaded executable with no DWarn, 2026-10-23) - and libVersion
        the .xctl's NI.Lib.Version as four u16 (1.0.0.0 -> 0001000000000000)."""
        ddo = fpdco.find("ddo")
        for tag in ("xCtlState", "stateTD"):
            for e in ddo.findall(tag):
                ddo.remove(e)
        f = self._xctl_file(name)
        try:
            root = ET.parse(resolve.materialize(f) or f).getroot()
            ver = next((p.text for p in root.iter("Property") if p.get("Name") == "NI.Lib.Version"), "1.0.0.0")
        except (OSError, ET.ParseError):
            ver = "1.0.0.0"
        nums = ([int(x) for x in re.findall(r"\d+", ver or "")] + [0, 0, 0, 0])[:4]
        lv = ddo.find("libVersion")
        if lv is None:
            lv = ET.SubElement(ddo, "libVersion")
        lv.text = "".join("%04X" % n for n in nums)
        self.xctl_instances = getattr(self, "xctl_instances", [])
        self.xctl_instances.append((ddo, name))      # its uid is final only once add_fp claimed it

    def write_xctl_links(self, lvin, path_ref):
        """The links of the XControls a VI holds, as LabVIEW saves them, one VIXC per .xctl in LIvi
        and in LIfp per kind of front-panel object - read off Gaussian surface data.vi (a refnum
        TYPED to 3DPC_SurfacePlot.xctl: HXCI naming its stdRefNum objects, GILinkProp2 1) and Run
        Dual Mode Thermometer XControl.vi (two INSTANCES: XCXI naming the xControl objects,
        GILinkProp2 0). GILinkProp5 is a per-.xctl stamp no file of it carries; written 0 both
        load executable with no DWarn (A/B on NI's Run Dual Mode Thermometer, 2026-10-23)."""
        refs, insts = {}, {}
        for fpdco, items in getattr(self, "xctl_fp", []):
            objs = [e for e in fpdco.iter() if e.get("class") == "stdRefNum"]
            for obj, own in zip(objs, [x for x in items if x is not None]):
                if own:
                    refs.setdefault(own.split(";")[0], []).append(int(obj.get("uid")))
        for ddo, name in getattr(self, "xctl_instances", []):
            insts.setdefault(name, []).append(int(ddo.get("uid")))
        bdn = {}
        for uid, name in getattr(self, "xctl_bd_nodes", []):
            bdn.setdefault(name, []).append(uid)
        if not refs and not insts and not bdn:
            return
        bdhp = self.main.find("LIbd/Section/BDHP")
        fphp = self.main.find("LIfp/Section/FPHP")
        heap_attrs = {"VILinkLibVersion": "1", "VILinkFieldA": "0", "VILinkField4": "2", "VILinkFieldB": "",
                      "VILinkFieldC": "", "VILinkFieldD": "0", "TypedLinkFlags": "0"}
        for name in list(dict.fromkeys(list(insts) + list(refs) + list(bdn))):
            ref = self.resolver.ref(self._xctl_file(name), getattr(self, "caller_file", None))
            stamp = str(XCTL_STAMPS.get(name.lower(), 0))

            def record(holder, tag, prop2, uids=None):
                attrs = {"LinkSaveFlag": "0"}
                if uids is not None:
                    attrs.update(heap_attrs)
                attrs.update({"GILinkProp1": "1", "GILinkProp2": prop2, "GILinkProp3": "0",
                              "GILinkProp4": "0", "GILinkProp5": stamp})
                rec = ET.SubElement(holder, tag, attrs)
                ET.SubElement(ET.SubElement(rec, "LinkSaveQualName"), "String").text = name
                path_ref(rec, "LinkSavePathRef", *ref)
                if uids is not None:
                    ET.SubElement(rec, "TypeDesc", {"TypeID": "0"})
                    ol = ET.SubElement(rec, "LinkOffsetList")
                    for uid in uids:
                        ET.SubElement(ol, "Offset").text = "0x%04X" % uid
            record(lvin, "VIXC", "0" if name in insts else "1")
            if name in insts:
                record(fphp, "XCXI", "0", insts[name])
            if name in refs:
                record(fphp, "HXCI", "1", refs[name])
            if name in bdn:
                # the XControl's own property and invoke nodes on its instance (NI: HXCI in BDHP)
                record(bdhp, "HXCI", "0", bdn[name])
            self.report.append("XControl %r: %d instance(s), %d refnum object(s)"
                               % (name, len(insts.get(name, [])), len(refs.get(name, []))))

    def write_class_links(self, lvin, bdhp, path_ref):
        """The links of a CLASS a VI uses, as LabVIEW 2026 saves them - read off its own saves of
        four test VIs that call a class's accessors and methods (2026-10-11), and readable as XML
        only with pylabview patched for the tail LabVIEW writes after a link cache's content
        (patches.json, class-link-tail).
          LIvi  VIPI per class, FIRST, second name 07 00, content 0;
                VIPI per method called, its name NESTED (01, length, name), content = an id
                unique among the method links - written as the record's own 0-based index
                among LIvi's records, the VIVI records before it counted
          LIbd  DyOM per method called: the same names, content = that method's VIPI content,
                its cache list the call nodes' dynLink uids
                FPPI and DDPI per class with constants: cache list the constants' ddo uids
        That tail is the class's ancestors, one byte, and a list of classes with their parents
        (decoded 2026-10-12 over NI's examples): written here with NO ancestors and an empty
        list, and the byte 0 in a VIPI and ff in the others, as LabVIEW wrote it in every one of
        the 22 records measured here - in heap records it is an uninitialised byte, not a field.
        LabVIEW itself lists a class's parent there (every Actor Framework actor names Actor);
        every composed caller loaded and ran without, so it is not written.
        The content is NOT strictly a position: NI's converter writes the 0-based index (content
        3..8 on LIvi records 3..8 of a Caraya test), and LabVIEW resaving one of our VIs wrote it
        one higher (4..9 on records 3..8) - both LabVIEW's own output, and both load. What
        broke the 1-based form until 2026-10-12 was the ENCODING: a content of 9 or 10 went into
        the file as six literal characters (`_lit`), so the sixth method of a Caraya test - two
        VIVI records before it - and the eighth of any VI were `Memory or data structure
        corrupt`, Error 74. t162_ten_class_links carries both values."""
        classes = {}
        for link in self.dyn_links.values():
            # the CLASS's qualified name: everything but the member's own name - one item for a
            # loose class, the library first for a class inside one (as LabVIEW names it)
            classes.setdefault(link["owner"], {"qual": link["qual"][:-1], "lib_ref": link["lib_ref"]})
        for owner, c in self.class_consts.items():
            classes.setdefault(owner, {"qual": c["qual"], "lib_ref": c["lib_ref"]})
        fp_classes = self._fp_class_links()
        for owner, c in fp_classes.items():
            classes.setdefault(owner, {"qual": c["qual"], "lib_ref": c["lib_ref"]})
        for owner, c in self.tcpi.items():
            classes.setdefault(owner, {"qual": c["qual"], "lib_ref": c["lib_ref"]})
        for owner, c in self.class_props.items():
            classes.setdefault(owner, {"qual": c["qual"], "lib_ref": c["lib_ref"]})
        if not classes:
            return

        def record(holder, tag, owner, second, content, tail, cache=None, at=None, call_parent=0):
            c = classes[owner]
            # APILinkCallParentNodes 2 on the DyOM of a CALL PARENT CLASS METHOD node - NI's
            # Native 3D Graph Line.lvclass:prep.vi, its call of Base Datatype.lvclass:prep.vi
            rec = ET.Element(tag, {"LinkSaveFlag": "0",
                                   "APILinkLibVersion": str(self._class_version(owner)),
                                   "APILinkIsInternal": "0", "APILinkBool2": "1",
                                   "APILinkCallParentNodes": str(call_parent), "APILinkTailByte": str(tail)})
            qual = ET.SubElement(rec, "LinkSaveQualName")
            for part in c["qual"]:
                ET.SubElement(qual, "String").text = part
            ET.SubElement(qual, "String").text = second
            path_ref(rec, "LinkSavePathRef", *c["lib_ref"])
            ET.SubElement(rec, "APILinkContent").text = self._lit(content.to_bytes(2, "big"))
            if cache is not None:
                cl = ET.SubElement(rec, "APILinkCacheList")
                for uid in cache:
                    ET.SubElement(cl, "Offset").text = "0x%04X" % uid
            if at is None:
                holder.append(rec)
            else:
                holder.insert(at, rec)
            return rec

        zero, heap_tail = 0, 255
        if self.target_major is not None and self.target_major < 26:
            # A FILE FOR AN OLDER LabVIEW GETS THE OLDER LAYOUT, read off LabVIEW 2026's own Save
            # for Previous of three composed callers (2025, and 2024 and 2020 answered the same):
            # NO VIPI in LIvi at all, NO DDPI, a DyOM's content the method's 1-based place among
            # the DyOMs, and the tail byte not ff - LabVIEW wrote a different one on every save
            # (00, 10, 58, 70, 80, a0, e0, f8): it is uninitialised memory, written zero here. The 2026 layout under a 2025 stamp loaded and ran in
            # LabVIEW 2025 and aborted its diagram render, `bad image in ValidateImage` (the
            # user's bug report, 2026-10-12, image2.cpp 262).
            for n, link in enumerate(self.dyn_links.values(), 1):
                name = link["qual"][-1].encode("mac_roman")
                nested = self._lit(bytes([1, len(name)])) + link["qual"][-1]
                record(bdhp, "DyOM", link["owner"], nested, n, zero, cache=link["offsets"],
                       call_parent=2 if link.get("call_parent") else 0)
            for owner, c in self.class_consts.items():
                record(bdhp, "FPPI", owner, self._lit(b"\x07\x00"), 0, zero, cache=c["uids"])
            # a class on the FRONT PANEL: FPPI in LIfp naming the udClassDDO objects, and NO DDPI -
            # LabVIEW 2026's Save for Previous to 25.0 of a VI with a class control and indicator
            # (2026-11-30, issue #169). Without it every class control "refers to a missing
            # LabVIEW class"; until that day this branch returned before writing any LIfp link.
            fphp = self.main.find("LIfp/Section/FPHP")
            for owner, c in fp_classes.items():
                record(fphp, "FPPI", owner, self._lit(b"\x07\x00"), 0, zero, cache=c["fp"])
            return
        for i, owner in enumerate(classes):
            record(lvin, "VIPI", owner, self._lit(b"\x07\x00"), 0, zero, at=i)
        for path, link in self.dyn_links.items():
            name = link["qual"][-1].encode("mac_roman")
            nested = self._lit(bytes([1, len(name)])) + link["qual"][-1]
            rec = record(lvin, "VIPI", link["owner"], nested, 0, zero)
            index = list(lvin).index(rec)
            rec.find("APILinkContent").text = self._lit(index.to_bytes(2, "big"))
            record(bdhp, "DyOM", link["owner"], nested, index, heap_tail, cache=link["offsets"],
                   call_parent=2 if link.get("call_parent") else 0)
        for owner, c in self.class_props.items():
            # PNOM per row of a CLASS PROPERTY NODE: the class, then the accessor VI's name
            # nested as 02, length, name; its cache list the propItem. NI's SFTP List
            # Directory.vi writes the content as an id (3, 4); 0 loads the same (A/B, 2026-11-24)
            for vi_name, item_uid, key in c["items"]:
                name = vi_name.encode("mac_roman")
                vivi = self.prop_accessors[key].get("rec")
                index = list(lvin).index(vivi) if vivi is not None else 0
                record(bdhp, "PNOM", owner, self._lit(bytes([2, len(name)])) + vi_name, index, heap_tail,
                       cache=[item_uid])
        for owner, c in self.class_consts.items():
            # FPPI names the class objects, DDPI the constants holding them - the same uids for
            # a scalar class constant, the element and the array for an array of classes
            record(bdhp, "FPPI", owner, self._lit(b"\x07\x00"), 0, heap_tail, cache=c["uids"])
            record(bdhp, "DDPI", owner, self._lit(b"\x07\x00"), 0, heap_tail, cache=c.get("dd", c["uids"]))
        for k, (owner, c) in enumerate(self.tcpi.items()):
            # TCPI, first in LIbd: a class whose objects flow into STATIC calls declared with an
            # ancestor - its cache list those calls' adapted inputs, its ancestors the class's
            # parent chain - read off NI's 2D Feather facade (2026-10-23), where every such call
            # is typed 2D Feather in and out (_adapt_class_terminals)
            rec = record(bdhp, "TCPI", owner, self._lit(b"\x07\x00"), 0, zero, cache=c["uids"], at=k)
            parents = self.resolver.class_parents(owner) if self.resolver is not None else []
            if parents:
                anc = ET.Element("APILinkAncestors")
                for p in parents:
                    a = ET.SubElement(anc, "Ancestor", {"Flag": "1"})
                    ET.SubElement(ET.SubElement(a, "QualifiedName"), "String").text = os.path.basename(p)
                    path_ref(a, "PathRef", *self.resolver.ref(p, getattr(self, "caller_file", None)))
                rec.insert(list(rec).index(rec.find("APILinkContent")), anc)
        fphp = self.main.find("LIfp/Section/FPHP")
        for owner, c in fp_classes.items():
            # a class on the FRONT PANEL, as NI's Light Color Read.vi links one in LIfp: FPPI
            # naming the udClassDDO objects (inside a cluster too), DDPI naming the controls
            # that hold them - without both the control "refers to a missing LabVIEW class"
            record(fphp, "FPPI", owner, self._lit(b"\x07\x00"), 0, zero, cache=c["fp"])
            record(fphp, "DDPI", owner, self._lit(b"\x07\x00"), 0, heap_tail, cache=c["dd"])

    @staticmethod
    def _class_items(tree):
        if tree is None or tree.get("Type") != "Refnum" or tree.get("RefType") != "UDClassInst":
            return None
        return [i.get("Text") for i in tree.findall("Item")]

    def _adapt_class_terminals(self, by_dir, listed, static=True):
        """A call's CLASS terminals carry the class WIRED in, not the callee's declared one: NI's
        2D Feather facade calls 2D Plot.lvclass methods - static and dynamic alike - with a 2D
        Feather object, and LabVIEW's file types that call's `2D Plot in` AND its `2D Plot out`
        2D Feather (every such call in it), so what comes out is bundled back into a 2D
        Feather field. Left at the declared 2D Plot that was "Wire: Class conflict",
        2026-10-23. An output adapts when it is declared with the same class as the input."""
        for tname, net in listed["in"]:
            if not net or tname not in by_dir["in"]:
                continue
            term, declared = by_dir["in"][tname]
            want, got = self._class_items(declared), self._class_items(self.net_type.get(net))
            if want is None or got is None or want == got:
                continue
            wired = lvheap.strip_label(copy.deepcopy(self.net_type[net]))

            def retype(t, label):
                lab = copy.deepcopy(wired)
                lab.set("Label", label)
                t.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(lab)
            retype(term, declared.get("Label") or tname)
            if static:
                # a STATIC call's adapted input is listed in a TCPI record of the wired class
                # (LIbd, write_class_links) - NI's facade lists all 12 of its calls there
                if self.resolver is None:
                    self.resolver = resolve.Resolver()
                owners = self.resolver._owner_files(got[-1], self.search_dirs)
                if owners:
                    t = self.tcpi.setdefault(owners[0], {"qual": got, "lib_ref": self.resolver.ref(
                        owners[0], getattr(self, "caller_file", None)), "uids": []})
                    t["uids"].append(int(term.get("uid")))
            for oname, onet in listed["out"]:
                ot, odecl = by_dir["out"].get(oname, (None, None))
                if ot is not None and self._class_items(odecl) == want:
                    retype(ot, odecl.get("Label") or oname)
                    if onet:
                        self.net_type[onet] = copy.deepcopy(wired)

    def _explicit_class_names(self, el):
        """class="Lib.lvlib:X.lvclass" (or the .lvclass's path) on a Control or Indicator: the
        class of every ref{UDClassInst} in its type, as the <?lvmcp classes?> trailer names them -
        so a class method is authored without a trailer (2026-11-29; a Constant took class= since
        2026-11-27). A path's folder is searched for the class, its library read from the file."""
        explicit = unescape(el.get("class") or "").strip()
        if not explicit:
            return []
        if os.path.isabs(explicit) or "\\" in explicit or "/" in explicit:
            owner = os.path.abspath(explicit)
            if not os.path.isfile(owner):
                raise Unsupported("%s %r %s: class=%r names no .lvclass file"
                                  % (el.tag, el.get("_name"), el.get("uid"), explicit))
            try:
                with open(owner, encoding="utf-8", errors="replace") as fh:
                    lib = re.search(r'<Property Name="NI\.Lib\.ContainingLib"[^>]*>([^<]+)<', fh.read())
            except OSError:
                lib = None
            folder = os.path.dirname(owner)
            if folder not in self.search_dirs:
                self.search_dirs.append(folder)
            explicit = ":".join(([html.unescape(lib.group(1))] if lib else []) + [os.path.basename(owner)])
        return [explicit] * max(1, (el.get("type") or "").count("UDClassInst"))

    def _fp_class_links(self):
        """owner .lvclass -> {qual, lib_ref, fp: [udClassDDO uids], dd: [control ddo uids]} for
        every class a front-panel control holds, its udClassDDOs taken in type order."""
        out = {}
        for fpdco, names in getattr(self, "class_fp", []):
            ddo = fpdco.find("ddo")
            # every udClassDDO under the control, whatever its tag - an ARRAY's element object is
            # not an SL__arrayElement, so an array of classes got no FPPI and "refers to a
            # missing LabVIEW class" (NI's Math Plot examples, 2026-10-22)
            objs = [e for e in fpdco.iter() if e.get("class") == "udClassDDO"]
            for obj, qual in zip(objs, names):
                parts = qual.split(":")
                if self.resolver is None:
                    self.resolver = resolve.Resolver()
                owners = self.resolver._owner_files(parts[-1], self.search_dirs)
                if not owners:
                    raise Unsupported("class %s of a front-panel control: no such .lvclass in the "
                                      "installation or near the VI" % qual)
                c = out.setdefault(owners[0], {"qual": parts, "lib_ref": self.resolver.ref(
                    owners[0], getattr(self, "caller_file", None)), "fp": [], "dd": []})
                c["fp"].append(int(obj.get("uid")))
                if ddo is not None and int(ddo.get("uid")) not in c["dd"]:
                    c["dd"].append(int(ddo.get("uid")))
        return out

    def add_case(self, el):
        frames_el = [f for f in el if isinstance(f.tag, str) and f.tag == "CaseFrame"]
        if sorted(f.get("selector") for f in frames_el) == ["False", "True"]:
            return self.add_case_bool(el)
        return self.add_case_n(el)

    @staticmethod
    def _selector_items(sel):
        """'0, 2..5, Default' -> ['0', '2..5', 'Default']; commas inside a quoted string stay."""
        items, cur, quoted = [], [], False
        for ch in sel:
            if ch == '"':
                quoted = not quoted
            if ch == "," and not quoted:
                items.append("".join(cur).strip())
                cur = []
            else:
                cur.append(ch)
        items.append("".join(cur).strip())
        return [x for x in items if x]

    def add_case_n(self, el):
        """A Case Structure on an integer, an enum, a string or an error cluster, with any
        number of frames. Measured on AIXML-generated VIs: every frame is a diagram whose sRN
        holds the caseSel's inner terminal; SelectRangeArray32 maps values to frames as
        {start, end, startRangeType, endRangeType, diagramIdx} - a single value is (v, v, 0, 0),
        a range a..b is (a, b, 1, 1), an open end is type 3 at INT_MIN/INT_MAX; a string case
        lists its strings (hex) in SelectStringArray and ranges over their indices;
        SelectDefaultCase is the Default frame's index as one hex byte, FF for none;
        SelectNRightType is the number of ranges. The selector's TYPE and the ranges are set in
        finish_cases(), once the wire into the selector is typed."""
        frames_el = [f for f in el if isinstance(f.tag, str) and f.tag == "CaseFrame"]
        sels = [unescape(f.get("selector") or "") for f in frames_el]
        items = [self._selector_items(s) for s in sels]
        flat = [x for its in items for x in its if x != "Default"]
        # NI's own export writes the error frame "Error .." (23 of 23 in the cache)
        items = [[("Error" if x.strip() == "Error .." else x) for x in its] for its in items]
        flat = [x for its in items for x in its if x != "Default"]
        if flat and all(x in ("No Error", "Error") for x in flat):
            kind = "error"
        elif any(x.startswith('"') for x in flat):
            kind = "string"
        elif all(re.fullmatch(r"-?(0x[0-9A-Fa-f]+|\d+)?(\.\.)?(-?(0x[0-9A-Fa-f]+|\d+))?", x) for x in flat):
            kind = "int"
        else:
            kind = "enum"
        parent = self.diag_of(el)
        got = self.instantiate("struct/select/%s" % ("int" if kind == "enum" else kind), own_uid=el.get("uid"))
        if got is None:
            raise Unsupported("no %s case structure part harvested" % kind)
        case, donor_types, src = got
        donor_ranges = [(int(r.findtext("diagramIdx") or 0), copy.deepcopy(r)) for r in case.find("SelectRangeArray32")]
        sel = next(t for t in case.find("termList") if t.find("dco").get("class") == "caseSel")
        sel_dco = sel.find("dco")
        dl = case.find("diagramList")
        proto = copy.deepcopy(dl[0])
        pd = Diagram(proto)
        for c in list(pd.srn_terms):
            d = c.find("dco")
            if d is None or d.get("uid") != sel_dco.get("uid"):
                pd.srn_terms.remove(c)
        for c in list(pd.nodes):
            if c.get("class") != "sRN":
                pd.nodes.remove(c)
        for lst in (pd.z, pd.signals):
            for c in list(lst):
                lst.remove(c)
        for c in list(dl):
            dl.remove(c)
        for c in list(case.find("termList")):
            if c is not sel:
                case.find("termList").remove(c)
        for c in list(case.find("tunnelList")):
            case.find("tunnelList").remove(c)
        sel_tl = sel_dco.find("termList")
        for c in list(sel_tl):
            sel_tl.remove(c)
        frame_diags = []
        for f in frames_el:
            d = copy.deepcopy(proto)
            lvheap.renumber(d, self.alloc)
            dl.append(d)
            fd = Diagram(d, owner=f)
            inner = fd.srn_terms[0]
            ET.SubElement(sel_tl, "SL__arrayElement", {"uid": inner.get("uid")})
            self.diagrams[f.get("uid")] = fd
            self.ends[(f.get("uid"), "selectout")] = (inner.get("uid"), fd)
            frame_diags.append(fd)
        ET.SubElement(sel_tl, "SL__arrayElement", {"uid": sel.get("uid")})
        sel_tl.set("elements", str(len(sel_tl)))
        dl.set("elements", str(len(dl)))
        if case.find("dIdx") is not None:
            case.find("dIdx").text = "0"
        for e in case.iter("typeDesc"):
            e.attrib.pop("_t", None)
        parent.nodes.append(case)
        parent.z.insert(0, ET.Element("SL__arrayElement", {"uid": case.get("uid")}))
        parent.placed.append((case, el))
        self.cases = getattr(self, "cases", [])
        self.case_by_uid = getattr(self, "case_by_uid", {})
        self.cases.append((case, frame_diags, parent))
        self._note_cont_inset(case)
        self.case_by_uid[el.get("uid")] = self.cases[-1]
        self.ends[(el.get("uid"), "sel")] = (sel.get("uid"), parent)
        self.pending_cases = getattr(self, "pending_cases", [])
        self.pending_cases.append((case, el, kind, items, donor_ranges, frames_el))
        self.report.append("Structure 'Case Structure' (%s, %d frames) <- %s" % (kind, len(frames_el), src))

    def finish_cases(self):
        """Selector type and value-to-frame ranges, once every wire is typed."""
        INT_MIN, INT_MAX = -2 ** 31, 2 ** 31 - 1
        for case, el, kind, items, donor_ranges, frames_el in getattr(self, "pending_cases", []):
            net = el.get("selectin")
            st = self.net_type.get(net)
            if st is None:
                raise Unsupported("Case Structure %s: the selector wire %r is not typed" % (el.get("uid"), net))
            sel = next(t for t in case.find("termList") if t.find("dco").get("class") == "caseSel")
            sel.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(st)
            for f in frames_el:
                if f.get("selectout"):
                    self.net_type[f.get("selectout")] = unlabel(st)
            ranges, strings, default = [], [], 0xFF
            # every test below is on the type a TYPEDEF wraps: a typedef enum or string wire was
            # refused as "string selectors on a TypeDef wire" - 140 VIs of a vi.lib sweep, the
            # largest typedef gap (2026-11-08). The caseSel itself keeps the typedef type.
            it = typedef_inner(st)
            if kind == "error":
                if it.get("Type") != "Cluster":
                    raise Unsupported("Case Structure %s: 'No Error'/'Error' frames need an error cluster" % el.get("uid"))
                # the donor's own two ranges, matched to the frames by name: the donor was
                # authored [No Error, Error], and LabVIEW kept that order
                by_name = {"No Error": 0, "Error": 1}
                for i, its in enumerate(items):
                    for x in its:
                        if x == "Default":
                            default = i
                            continue
                        for di, r in donor_ranges:
                            if di == by_name[x]:
                                r = copy.deepcopy(r)
                                r.find("diagramIdx").text = str(i)
                                # both ranges START at INT_MIN (No Error ..INT_MIN, Error the whole
                                # line), so the END breaks the tie: sorted by start alone an Error
                                # frame authored first went first and LabVIEW loaded the VI broken,
                                # "Selector values are not unique" (measured on LabVIEW 2020, 2026-10-28)
                                ranges.append(((int(r.findtext("start")), int(r.findtext("end"))), r))
            else:
                if kind == "string" and is_enum(it):
                    # NI's export QUOTES an enum case's items ("Off", "Auto".."Manual") - the
                    # wire, not the quotes, says it is an enum (11 NI VIs refused as a string case)
                    kind = "enum"
                    items = [[x.replace('"', "") for x in its] for its in items]
                if kind == "string":
                    if it.get("Type") != "String":
                        raise Unsupported("Case Structure %s: string selectors on a %s wire" % (el.get("uid"), it.get("Type")))
                    strs = sorted({x[1:-1] for its in items for x in its if x.startswith('"') and ".." not in x},
                                  key=lvheap.value_bytes)
                    strings = strs
                    value = lambda x: strs.index(x[1:-1])
                elif kind == "enum":
                    labels = [e.text for e in it.findall("EnumLabel")]
                    if not labels:
                        raise Unsupported("Case Structure %s: enum selectors on a %s wire" % (el.get("uid"), it.get("Type")))
                    def value(x, labels=labels):
                        if x not in labels:
                            raise Unsupported("Case Structure %s: %r is not an item of the enum" % (el.get("uid"), x))
                        return labels.index(x)
                else:
                    if it.get("Type") not in INT_RANGE and it.get("Type") not in ENUM_BASE.values():
                        if all(not (f.get("selector") or "").strip() for f in frames_el
                               if (f.get("selector") or "").strip() != "Default"):
                            # every frame but Default without a label: a LabVIEW 9.0 file keeps a
                            # string case's labels out of the heap (MGI's Handle Data Change.vi)
                            raise Unsupported("Case Structure %s: its frames carry no case labels (an old "
                                              "file keeps them in compiled code)" % el.get("uid"))
                        raise Unsupported("Case Structure %s: an integer case on a %s wire" % (el.get("uid"), it.get("Type")))
                    value = lambda x: int(x, 0)
                # AN OPEN END IS THE SELECTOR TYPE'S OWN LIMIT, not int32's. NI's Real Root
                # Finding.vi, a uint16 ring: `..0` is (0, 0, 3, 1), `1..` is (1, 65535, 1, 3).
                # Written as INT_MIN/INT_MAX into that table, the VI KILLED LabVIEW on load -
                # 5 of the 9 composed examples that crashed, 2026-11-06 (crash_ddmin.py shrank one
                # to this Case Structure). Types wider than int32 keep INT_MIN/INT_MAX: not measured.
                lo, hi = INT_MIN, INT_MAX
                num = {"UnitUInt8": "NumUInt8", "UnitUInt16": "NumUInt16",
                       "UnitUInt32": "NumUInt32"}.get(it.get("Type"), it.get("Type"))
                if num in INT_RANGE and INT_MIN <= INT_RANGE[num][0] and INT_RANGE[num][1] <= INT_MAX:
                    lo, hi = INT_RANGE[num]
                if kind == "enum":
                    # an ENUM's open end is its LAST ITEM, not the type's maximum: NI's Interpolation
                    # Solver.vi, `"Rational"..` on a 4-item uint16 enum is (3, 3, 1, 3), IIR Filter
                    # Design.vi's `"Bessel"..` on 5 items (4, 4, 1, 3) - both crashed composed with 65535
                    lo, hi = 0, len([e for e in it.findall("EnumLabel")]) - 1
                for i, its in enumerate(items):
                    for x in its:
                        if x == "Default":
                            default = i
                            continue
                        if ".." in x and kind != "string":
                            a, b = x.split("..", 1)
                            s, st_t = (value(a), 1) if a else (lo, 3)
                            e, et_t = (value(b), 1) if b else (hi, 3)
                        elif ".." in x:
                            raise Unsupported("Case Structure %s: string ranges are not composable yet" % el.get("uid"))
                        else:
                            s = e = value(x)
                            st_t = et_t = 0
                        r = ET.Element("SL__arrayElement", {"class": "SelectorRange"})
                        for tag, v in (("start", s), ("end", e), ("startRangeType", st_t),
                                       ("endRangeType", et_t), ("diagramIdx", i)):
                            ET.SubElement(r, tag).text = str(v)
                        ranges.append((s, r))
            ra = case.find("SelectRangeArray32")
            for c in list(ra):
                ra.remove(c)
            for _, r in sorted(ranges, key=lambda x: x[0]):
                ra.append(r)
            ra.set("elements", str(len(ra)))
            sa = case.find("SelectStringArray")
            for c in list(sa):
                sa.remove(c)
            for s in strings:
                ET.SubElement(sa, "SL__arrayElement").text = lvheap.value_bytes(s).hex().upper() or None
            sa.set("elements", str(len(sa)))
            case.find("SelectDefaultCase").text = "%02X" % default
            case.find("SelectNRightType").text = str(len(ra))
            # the selector label shows the frame dIdx names (0), as LabVIEW writes it: an enum's
            # items quoted, the rest as authored (issue #238: the template's text stayed)
            self._case_label(case, self._case_label_text(kind, items[0] if items else []), kind)

    def add_case_bool(self, el):
        """A Case Structure with a BOOLEAN selector and frames "True" and "False".

        Measured on NI's Multiply Force.vi: the selector is one caseSel DCO whose termList
        names one inner terminal per frame, then the outer one; each frame is a diagram of its
        own, mapped to a case value by SelectRangeArray32 (start 0 is the False frame, 1 the
        True one); a tunnel is one selTun DCO with an inner terminal in EVERY frame."""
        frames_el = [f for f in el if isinstance(f.tag, str) and f.tag == "CaseFrame"]
        if sorted(f.get("selector") for f in frames_el) != ["False", "True"]:
            raise Unsupported("Case Structure %s: only a boolean True/False case is composable yet"
                              % el.get("uid"))
        parent = self.diag_of(el)
        case, donor_types, src = self.instantiate("struct/select/bool", own_uid=el.get("uid"))
        for i, e in enumerate(lvheap.typeid_elements(case)):
            e.set("_t", str(i))
        diags = list(case.find("diagramList"))
        value_of = {}
        for r in case.find("SelectRangeArray32"):
            value_of[int(r.findtext("diagramIdx") or 0)] = int(r.findtext("start") or 0)
        sel = next(t for t in case.find("termList") if t.find("dco").get("class") == "caseSel")
        sel_inner = [x.get("uid") for x in sel.find("dco/termList")][:-1]
        for c in list(case.find("termList")):
            if c is not sel:
                case.find("termList").remove(c)
        for c in list(case.find("tunnelList")):
            case.find("tunnelList").remove(c)
        self.cases = getattr(self, "cases", [])
        self.case_by_uid = getattr(self, "case_by_uid", {})
        frame_diags = []
        for idx, d in enumerate(diags):
            fd = Diagram(d)
            for c in list(fd.srn_terms):
                if c.get("uid") not in sel_inner:
                    fd.srn_terms.remove(c)
            for c in list(fd.nodes):
                if c.get("class") != "sRN":
                    fd.nodes.remove(c)
            for lst in (fd.z, fd.signals):
                for c in list(lst):
                    lst.remove(c)
            frame_diags.append(fd)
            want = "True" if value_of.get(idx) == 1 else "False"
            frame = next(f for f in frames_el if f.get("selector") == want)
            fd.owner = frame
            self.diagrams[frame.get("uid")] = fd
            self.ends[(frame.get("uid"), "selectout")] = (sel_inner[idx], fd)
            if frame.get("selectout"):
                self.net_type[frame.get("selectout")] = ET.Element("TypeDesc", {"Type": "Boolean", "Format": "inline"})
        for e in lvheap.typeid_elements(case):
            tree = plain(lvheap.strip_label(donor_types[int(e.get("_t"))]))
            e.text = "TypeID(%d)" % self.heap_tid(tree)
            del e.attrib["_t"]
        parent.nodes.append(case)
        parent.z.insert(0, ET.Element("SL__arrayElement", {"uid": case.get("uid")}))
        parent.placed.append((case, el))
        self.cases.append((case, frame_diags, parent))
        self._note_cont_inset(case)
        self.case_by_uid[el.get("uid")] = self.cases[-1]
        self.ends[(el.get("uid"), "sel")] = (sel.get("uid"), parent)
        # the selector label shows the frame dIdx names - the template's own, kept
        shown = int(case.findtext("dIdx") or 0)
        self._case_label(case, "True" if value_of.get(shown) == 1 else "False", "bool")
        self.report.append("Structure 'Case Structure' (boolean) <- %s" % src)

    @staticmethod
    def _case_label_text(kind, its):
        """A frame's selector as LabVIEW's selector label shows it: '"Alpha", Default' for an
        enum (its items quoted, a range '"A".."C"'), everything else as authored ('0, Default',
        '"abc"', 'No Error'); the error frame 'Error ..', as LabVIEW saves it."""
        out = []
        for x in its:
            if kind == "enum" and x != "Default":
                if ".." in x:
                    a, b = x.split("..", 1)
                    x = ('"%s"' % a if a else "") + ".." + ('"%s"' % b if b else "")
                else:
                    x = '"%s"' % x
            elif kind == "error" and x == "Error":
                x = "Error .."
            out.append(x)
        return ", ".join(out)

    def _case_label(self, case, text, kind):
        """Write the selector label's TEXT now; its BOUNDS follow in place_case_labels(), once the
        structure's width is final. Also for an Event Structure (kind "event", text "[0] ...")
        and a Diagram Disable or Conditional Disable Structure (kind "disable")."""
        t = case.find("selString/textRec/text")
        if t is None:
            return
        t.text = '" %s "' % lv_text(text)
        self.case_labels = getattr(self, "case_labels", [])
        self.case_labels.append((case, text, kind))

    # The selector label of a Case Structure, as LabVIEW lays it out (issue #238): 15 px high, its
    # left edge ceil((W - w) / 2) - 6 but at least 8, W the structure's width and w the label's.
    # LabVIEW does NOT lay the label out on load - it draws the shown frame's name into the stored
    # bounds - so the template's (left-aligned, sized for the template's text) cut the name off
    # until the user changed the frame or resized the structure. The width is the text's width in
    # the diagram font plus CASE_LABEL_PAD, at least CASE_LABEL_MIN; an error case's is
    # CASE_LABEL_ERROR on both frames. Fitted on 141 Case Structures of 120 vi.lib VIs
    # (2026-12-14): the left edge held for 136, the width for 127 - the rest wider, labels
    # LabVIEW had not laid out again. docs/aixml-reference.md "Case selector label".
    # The SAME left edge holds for an Event Structure's label (10 of 11 in 150 NI examples) and a
    # Disable Structure's (6 of 6); an Event label's saved width rarely follows its text (frames
    # changed since), so it is estimated as text + EVENT_LABEL_PAD. Their height stays the
    # template's (17); the case label's 15 is LabVIEW 2025's own save from issue #238.
    CASE_LABEL_PAD = 10
    CASE_LABEL_MIN = 36
    CASE_LABEL_ERROR = 54
    EVENT_LABEL_PAD = 15

    @classmethod
    def case_label_bounds(cls, text, structure_width, kind=None, height=15):
        if kind == "error":
            w = cls.CASE_LABEL_ERROR
        else:
            pad = cls.EVENT_LABEL_PAD if kind == "event" else cls.CASE_LABEL_PAD
            w = max(cls.CASE_LABEL_MIN, -int(-text_width(text) // 1) + pad)
        left = max(8, -(-(structure_width - w) // 2) - 6)
        return (0, left, height, left + w)

    def place_case_labels(self):
        for case, text, kind in getattr(self, "case_labels", []):
            b = case.find("bounds")
            s = case.find("selString/bounds")
            if b is None or s is None:
                continue
            top, left, bottom, right = lvheap.parse_bounds(b.text)
            old = lvheap.parse_bounds(s.text)
            height = 15 if kind not in ("event", "disable") else old[2] - old[0]
            s.text = lvheap.fmt_bounds(self.case_label_bounds(text, right - left, kind, height))

    def add_case_tunnel(self, outer_el, case_el, halves):
        """One case tunnel: its outside half (`outer_el`, on the structure) and one inside half
        per frame (`halves`: frame uid -> Tunnel element), as AIXML writes it."""
        d = "in" if outer_el.get("_id", "").startswith("In") else "out"
        # by the AIXML uid: a uid that is a NAME (`cs`, `ev` in aixml-skeletons/web-browser-title-
        # poll.xml) or one already taken gets a heap number of its own (claim)
        case, frame_diags, parent = self.case_by_uid[case_el.get("uid")]
        part = getattr(self, "case_tunnel_part", {}).get(case.get("uid"))
        got = (self.instantiate("%s/%s" % (part, d)) if part else None) or             self.instantiate("seltun/bool/%s" % d) or self.instantiate("seltun/n/%s" % d)
        if got is None:
            raise Unsupported("no %s case-tunnel part harvested" % d)
        wrap = got[0]
        parts = list(wrap)
        outer, inner_terms = parts[0], parts[1:]
        if len(inner_terms) != len(frame_diags):
            # one inner terminal per FRAME: the template's first, cloned; the selTun DCO's
            # termList names them in frame order, then the outer terminal
            tpl = inner_terms[0]
            inner_terms = []
            for _ in frame_diags:
                t = copy.deepcopy(tpl)
                t.set("uid", str(self.alloc()))
                inner_terms.append(t)
            tl = outer.find("dco/termList")
            for c in list(tl):
                tl.remove(c)
            for t in inner_terms + [outer]:
                ET.SubElement(tl, "SL__arrayElement", {"uid": t.get("uid")})
            tl.set("elements", str(len(tl)))
        if d == "in":
            nets = [n for _, n in pairs(outer_el.get("inputs")) if n]
        else:
            nets = [n for h in halves.values() for _, n in pairs(h.get("inputs")) if n]
        tree = next((self.net_type[n] for n in nets if n in self.net_type), None)
        if tree is None:
            raise Unsupported("case tunnel %s: no typed wire reaches it" % outer_el.get("_id"))
        lvheap.set_typeids(wrap, [self.heap_tid(tree) for _ in lvheap.typeid_elements(wrap)])
        # cond="true" on an OUTPUT tunnel is the selTun's 0x300000 bits: LabVIEW exports NI's case
        # tunnel (objFlags 0x300801) with it and an AIXML-generated one without cond (0x801)
        # without (measured 2026-10-10); written only when the AIXML asks for it
        cond = outer_el.get("cond") or next((h.get("cond") for h in halves.values() if h.get("cond")), None)
        if cond not in (None, "true"):
            raise Unsupported("case tunnel %s: cond=%r is not composable yet" % (outer_el.get("_id"), cond))
        f = outer.find("dco/objFlags")
        if d == "out":
            f.text = str((int(f.text) & ~0x300000) | (0x300000 if cond == "true" else 0))
        elif cond == "true":
            # NI exports an INPUT tunnel with cond="true" as well: its selTun carries 0x200000,
            # the bit every cond="true" tunnel has (DataFinder_Pass_Fail_Analysis.vi: in
            # 0x200800, out 0x200801 and 0x300801, all exported cond="true")
            f.text = str(int(f.text) | 0x200000)
        case.find("termList").append(outer)
        ET.SubElement(case.find("tunnelList"), "SL__arrayElement", {"uid": outer.find("dco").get("uid")})
        self.ends[(outer_el.get("uid"), "in" if d == "in" else "out")] = (outer.get("uid"), parent)
        for fd, it in zip(frame_diags, inner_terms):
            fd.srn_terms.append(it)
            h = halves.get(fd.owner.get("uid"))
            if h is not None:
                self.ends[(h.get("uid"), "out" if d == "in" else "in")] = (it.get("uid"), fd)
                for _, n in pairs(h.get("outputs")):
                    if n:
                        self.net_type[n] = tree
        for _, n in pairs(outer_el.get("outputs")):
            if n:
                self.net_type[n] = tree
        self.report.append("Case tunnel %s (%s)" % (outer_el.get("_id"), d))

    # EventSpec rows by event kind, read off NI's own VIs (event_specs.py over 40 of them):
    # (source, regFlags, eSource, type, eFlags, bound to a control?)
    # "User Event": read off LabVIEW's own save of the finished user-event skeleton (2026-10-10):
    # source 1, regFlags 1, eSource 25, type 1000 (the 0x03E8 the registration carries), and
    # dynIndex 1 - the first dynamic-event terminal pair - where a static event has 0
    EVENT_SPECS = {"User Event": ("1", "1", "25", "1000", "0", False),
                   "Value Change": ("3", "1", "0", "1073741826", "4", True),
                   "Mouse Enter": ("3", "1", "0", "1073741839", "4", True),
                   "Mouse Leave": ("3", "1", "0", "1073741838", "4", True),
                   "Timeout": ("4", "0", "0", "1073741825", "1", False)}

    def _note_cont_inset(self, node):
        """Keep the content rectangle's inset the structure's donor has - LabVIEW's own: an Event
        Structure 8 px on every side, a Case Structure 6, a stacked sequence 10/6, a Diagram
        Disable 1, a Conditional Disable 3. Every one was written 6 px in until 2026-12-14, and
        an event frame's Event Data Node, at x 8, then stood 2 px INSIDE the frame instead of on
        its border: LabVIEW drew it there but let it be dragged freely into the frame after the
        VI was reopened. The user's palette-made VI and the composed one with the contRect alone
        set 8 px in held the node to the border; one with only a taller structure did not."""
        b = lvheap.parse_bounds(node.find("bounds").text)
        cr = node.find("contRect")
        if cr is None or not cr.text:
            return
        c = lvheap.parse_bounds(cr.text)
        self._cont_insets = getattr(self, "_cont_insets", {})
        self._cont_insets[id(node)] = (c[0] - b[0], c[1] - b[1], b[2] - c[2], b[3] - c[3])

    def add_event(self, el):
        """An Event Structure (eventStruct), built like a case structure: one diagram per frame,
        selTun tunnels with an inner terminal per frame, and the dynamic-event and timeout
        terminals (eventDynDCO left/right, eventTimeOut) whose termLists name one inner terminal
        per frame then the outer one. Which event a frame handles is an EventSpec in
        EventNodeEvents; the frame's Event Data Node is named in dataNodeList. Both are written
        in finish_events(), once the panel exists. Template: NI's Radio Buttons.vi."""
        frames_el = [f for f in el if isinstance(f.tag, str) and f.tag == "CaseFrame"]
        parent = self.diag_of(el)
        node, donor_types, src = self.instantiate("struct/event", own_uid=el.get("uid"))
        # the dynamic-event and timeout terminals keep the DONOR's TypeIDs until mapped into this
        # VI's table - left as they were they named whatever this VI had at 12-14 (two booleans,
        # measured), and LabVIEW died loading the VI
        for i, e in enumerate(lvheap.typeid_elements(node)):
            e.set("_t", str(i))
        dl = node.find("diagramList")
        keep_cls = ("eventDynDCO", "eventTimeOut")
        fixed = [t for t in node.find("termList") if t.find("dco").get("class") in keep_cls]
        for t in list(node.find("termList")):
            if t not in fixed:
                node.find("termList").remove(t)
        for c in list(node.find("tunnelList")):
            node.find("tunnelList").remove(c)
        fixed_dcos = {t.find("dco").get("uid"): t for t in fixed}
        # the DYNAMIC EVENT TERMINALS SHOWN, always (Show Dynamic Event Terminals): the part, cut
        # from NI's Radio Buttons.vi, carries them hidden (0x800000 on the term), so a composed
        # registration ran into a terminal nobody saw and an unwired one left nothing to wire to.
        # The user's rule of 2026-09-10, which pylv-show-dynamic-events.py applies on NI's route
        # (its A/B: 0x800040 -> 0x40); LabVIEW's save of a wired structure has 0x8040 left and 0x40
        # right, as NI's Dynamic Event Generation.vi (the user's structure, 2026-12-13)
        for t in fixed:
            tf = t.find("objFlags")
            if t.find("dco").get("class") == "eventDynDCO" and tf is not None:
                tf.text = str(int(tf.text or 0) & ~0x800000)
        proto = copy.deepcopy(dl[0])
        pd = Diagram(proto)
        for c in list(pd.srn_terms):
            d = c.find("dco")
            if c.get("class") != "term" or d is None or d.get("uid") not in fixed_dcos:
                pd.srn_terms.remove(c)
        for c in list(pd.nodes):
            if c.get("class") != "sRN":
                pd.nodes.remove(c)
        for lst in (pd.z, pd.signals):
            for c in list(lst):
                lst.remove(c)
        for c in list(dl):
            dl.remove(c)
        inner_of = {u: [] for u in fixed_dcos}
        frame_diags = []
        for f in frames_el:
            d = copy.deepcopy(proto)
            lvheap.renumber(d, self.alloc)
            dl.append(d)
            fd = Diagram(d, owner=f)
            self.diagrams[f.get("uid")] = fd
            frame_diags.append(fd)
            for t in fd.srn_terms:
                inner_of[t.find("dco").get("uid")].append(t.get("uid"))
                if f is not frames_el[0]:
                    # a frame not on display carries its inner event terminals as 0x420000
                    # (NI's Radio Buttons.vi), the displayed one as the template has them
                    t.find("objFlags").text = "4325376"
        for du, t in fixed_dcos.items():
            tl = t.find("dco/termList")
            for c in list(tl):
                tl.remove(c)
            for u in inner_of[du] + [t.get("uid")]:
                ET.SubElement(tl, "SL__arrayElement", {"uid": u})
            tl.set("elements", str(len(tl)))
        dl.set("elements", str(len(dl)))
        if node.find("dIdx") is not None:
            node.find("dIdx").text = "0"
        # the Timeout terminal (top-left corner) reads `timeoutin`, a net as a Case's `selectin`:
        # AIXML had no way to wire it, so a composed Event Structure waited for ever (-1) and a
        # Timeout frame never ran (B4, 2026-10-28)
        tmo = [t for t in fixed if t.find("dco").get("class") == "eventTimeOut"]
        if tmo:
            self.ends[(el.get("uid"), "timeout")] = (tmo[0].get("uid"), parent)
        for e in node.iter("typeDesc"):
            if e.get("_t") is not None:
                tree = plain(lvheap.strip_label(donor_types[int(e.get("_t"))]))
                e.text = "TypeID(%d)" % self.heap_tid(tree)
                del e.attrib["_t"]
        parent.nodes.append(node)
        parent.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        parent.placed.append((node, el))
        self.cases = getattr(self, "cases", [])
        self.case_by_uid = getattr(self, "case_by_uid", {})
        self.cases.append((node, frame_diags, parent))
        self._note_cont_inset(node)
        self.case_by_uid[el.get("uid")] = self.cases[-1]
        self.case_tunnel_part = getattr(self, "case_tunnel_part", {})
        self.case_tunnel_part[node.get("uid")] = "seltun/event"
        self.events = getattr(self, "events", [])
        self.events.append((node, el, frames_el))
        # EVERY event frame has its Event Data Node - LabVIEW does not let one be deleted, and
        # dataNodeList names one per frame; a frame without one in the AIXML gets an empty one
        have = {c.get("uid_parent") for c in el.iter("Node") if c.get("_name") == "Event Data Node"}
        self._synth_event_data = getattr(self, "_synth_event_data", [])
        for f in frames_el:
            if f.get("uid") not in have:
                # with one (unwired) field, as LabVIEW draws a fresh frame's node
                its = event_items(unescape(f.get("selector") or ""))
                _, kind = self._event_of(its[0])
                # Time is in every event's data, NewVal only in a lone Value Change's
                fld = "NewVal" if len(its) == 1 and kind == "Value Change" and not self._dyn_source(its[0]) else "Time"
                self._synth_event_data.append(ET.Element("Node", {"_name": "Event Data Node", "fields": fld,
                                                                  "outputs": fld + ":", "uid": "0", "uid_parent": f.get("uid")}))
        # and a FILTER event's frame its Event Filter Node: left out, LabVIEW makes one on load
        # whose field is no field (int32, <i>-1</i>, the node flagged 0x4) and the VI is broken -
        # measured, executable once the node is there. A frame without one in the AIXML gets one
        # with the event's first settable field, unwired (Drag Enter: Accepted?)
        have_f = {c.get("uid_parent") for c in el.iter("Node") if c.get("_name") == "Event Filter Node"}
        self._synth_event_filter = getattr(self, "_synth_event_filter", [])
        for f in frames_el:
            its = event_items(unescape(f.get("selector") or ""))
            rows = [static_event(self._event_of(it)[1], self._event_of(it)[0]) if self._dyn_source(it) is None else None
                    for it in its]
            filt = [r is not None and int(r["spec"]["type"]) < 0 for r in rows]
            if not any(filt):
                continue
            if not all(filt):
                # LabVIEW breaks it: Drop with a Value Change in one frame loaded ExecState 0, and
                # LabVIEW's own save made its placeholder filter node there (2026-10-11)
                raise Unsupported("Event Structure %s: a frame handling a filter event with a notify, dynamic or "
                                  "timeout event - LabVIEW breaks such a frame (measured)" % el.get("uid"))
            if f.get("uid") in have_f or not all(r.get("filterFields") for r in rows):
                continue
            # several filter events: the settable fields they ALL have, by name, in the first one's
            # order - the merge the frame's filter cluster gets (add_event_filter)
            per = [[self._field_label(x) for x in map(ET.fromstring, r["filterFields"]) if not self._hidden(x)]
                   for r in rows]
            settable = [x for x in per[0] if all(x in p for p in per[1:])]
            self._synth_event_filter.append(ET.Element("Node", {
                "_name": "Event Filter Node", "fields": settable[0] if settable else "",
                "inputs": (settable[0] + ":") if settable else "", "uid": "0", "uid_parent": f.get("uid")}))
        if el.get("timeoutin"):
            # the TIMEOUT input, `timeoutin="<net>"` like a Case Structure's `selectin`: the outer
            # eventTimeOut terminal is one more end of that net, on the structure's own diagram.
            # LabVIEW's save of a wired one (Wait Message Loop.vi) carries objFlags 0x8040 where
            # the unwired template has 0x40 - the 0x8000 the dynamic-event terminal gets when wired
            tt = [t for t in node.find("termList") if t.find("dco").get("class") == "eventTimeOut"]
            if len(tt) != 1:
                raise Unsupported("Event Structure %s: the part has no single timeout terminal" % el.get("uid"))
            f_ = tt[0].find("objFlags")
            if f_ is None:
                f_ = ET.Element("objFlags")
                tt[0].insert(0, f_)
            f_.text = str(int(f_.text or 0) | 0x8000)
            self.ends[(el.get("uid"), "timeout")] = (tt[0].get("uid"), parent)
        self.report.append("Structure 'Event Structure' (%d frames) <- %s" % (len(frames_el), src))

    @staticmethod
    def _event_of(selector):
        """' "Stop": Value Change ' -> ('Stop', 'Value Change'); ' Timeout ' -> (None, 'Timeout')."""
        s = unescape(selector or "").strip()
        m = re.fullmatch(r'"(.*)"\s*:\s*(.+)', s)
        if m:
            return m.group(1), m.group(2).strip()
        # ' <Tick>: User Event ' - the user event is named by its datatype's label
        u = re.fullmatch(r'<(.*)>\s*:\s*User Event', s)
        return (u.group(1), "User Event") if u else (None, s)

    def _is_user_event_frame(self, frame):
        """A frame handling a user event - among others, too (NewProjectDialog.vi's `<Resize>:
        User Event; "Main Pane": Pane Size`)."""
        return any(self._event_of(it)[1] == "User Event" for it in event_items(unescape(frame.get("selector") or "")))

    def _fold_unread_registration_tunnels(self, vi):
        """An Event Structure's registration refnum written as an ordinary <Tunnel> that NO frame
        reads becomes a direct wire onto the DYNAMIC EVENT terminal, as LabVIEW draws one wired by
        hand (the user, 2026-12-13: "So müsste das Icon aussehen, beim User Events Eingang"): the
        tunnel and its frame halves leave the document and the net is given as `dynreg`, the route
        the reader's export already takes. The tunnel stays the AUTHORING rule - it is how a
        document names the registration's net - and a tunnel a frame reads is kept. The net
        counts as a registration when it leads back, through loop and frame tunnels, to a
        `Register For Events` output; anything else is left alone."""
        producer = {}
        for e in vi.iter():
            if isinstance(e.tag, str):
                for _, n in pairs(e.get("outputs")):
                    if n:
                        producer[n] = e

        def from_register(net):
            for _ in range(32):
                e = producer.get(net)
                if e is None:
                    return False
                if e.tag == "Node" and e.get("_name") == "Register For Events":
                    return True
                if e.tag != "Tunnel":
                    return False
                ins = [n for _, n in pairs(e.get("inputs")) if n]
                if len(ins) != 1:
                    return False
                net = ins[0]
            return False

        parent_of = {c: p for p in vi.iter() for c in p}
        self.dyn_out_alias = {}
        for st in [e for e in vi.iter("Structure") if e.get("_name") == "Event Structure"]:
            frames = [f for f in st if isinstance(f.tag, str) and f.tag == "CaseFrame"]
            if not any(self._is_user_event_frame(f) or self._is_dyn_frame(f) for f in frames):
                continue
            regs = [t for t in st if isinstance(t.tag, str) and t.tag == "Tunnel"
                    and (t.get("_id") or "").startswith("In")
                    and any(n and from_register(n) for _, n in pairs(t.get("inputs")))]
            reg_net = self.dyn_given.get(st.get("uid")) or (
                next(n for _, n in pairs(regs[0].get("inputs")) if n) if len(regs) == 1 else None)
            if reg_net is None:
                continue
            out = self.dyn_out_given.get(st.get("uid"))
            if out is None and st.get("uid") not in self.dyn_given:
                # the registration TAKEN OFF THE RIGHT dynamic terminal: every consumer of the
                # net after the structure, on its diagram (the loop's output tunnel towards
                # Unregister For Events), reads that terminal, as LabVIEW code passes it on -
                # not a wire around the structure (the user, 2026-12-13)
                out = "%s.dynout" % st.get("uid")
                moved = 0
                for sib in parent_of.get(st, []):
                    if sib is st or not isinstance(sib.tag, str) or not sib.get("inputs"):
                        continue
                    raw = sib.get("inputs").split(",")
                    # the raw items, so a terminal name keeps its escapes (pairs() unescapes)
                    new = [(t + ":" + out) if t and n == reg_net else item
                           for item in raw for t, _, n in [item.rpartition(":")]]
                    if new != raw:
                        sib.set("inputs", ",".join(new))
                        moved += 1
                if moved:
                    self.dyn_out_given[st.get("uid")] = out
                    self.report.append("Event Structure %s: %d consumer(s) of the registration read the right "
                                       "dynamic event terminal" % (st.get("uid"), moved))
                else:
                    out = None
            if out is not None:
                self.dyn_out_alias[out] = reg_net
            if st.get("uid") in self.dyn_given or len(regs) != 1:
                continue
            tun = regs[0]
            halves = [h for f in frames for h in f if isinstance(h.tag, str) and h.tag == "Tunnel"
                      and h.get("_id") == tun.get("_id")]
            if any(n for h in halves for _, n in pairs(h.get("outputs"))):
                continue
            net = next(n for _, n in pairs(tun.get("inputs")) if n)
            st.remove(tun)
            for f in frames:
                for h in [h for h in f if h in halves]:
                    f.remove(h)
            self.dyn_given[st.get("uid")] = net
            self.report.append("Event Structure %s: the unread registration tunnel %s wired onto the dynamic "
                               "event terminal instead" % (st.get("uid"), tun.get("_id")))

    def _registration_of(self, struct_el):
        """(net, type) of the EVENT REGISTRATION REFNUM wired into an Event Structure through one
        of its input tunnels - the tunnel the skeleton routes it through on purpose."""
        for t in struct_el:
            if not isinstance(t.tag, str) or t.tag != "Tunnel":
                continue
            for _, n in pairs(t.get("inputs")):
                tree = self.net_type.get(n) if n else None
                if tree is not None and tree.get("Type") == "Refnum" and tree.get("RefType") == "EventReg":
                    return n, tree
        # no tunnel carries it: the net the reader saw on the DYNAMIC event terminal itself (a
        # registration through the loop's shift register - the 3D Graph's properties dialog)
        n = getattr(self, "dyn_given", {}).get(struct_el.get("uid")) if struct_el is not None else None
        tree = self.net_type.get(n) if n else None
        if tree is not None and tree.get("Type") == "Refnum" and tree.get("RefType") == "EventReg":
            return n, tree
        return None, None

    @staticmethod
    def _event_sources(reg):
        """[(path, dynIndex, item, inner)] of an EventReg type in PREORDER, the numbering LabVIEW
        gives an EventSpec's dynIndex: each item takes the next index, and an item that is a CLUSTER
        of event refnums is followed by its elements, named `Cluster.Element`. Measured 2026-12-15:
        DQMH's Main.vi registers `Account Manager Request Events` (1) and handles its nine events as
        2..10; NI's AF Customer Actor Core.vi registers Person Events {Show Panel} and Customer
        Events {Item, Order #, Stop} and handles 2, 4, 5, 6; Caraya's Test Properties Report
        (Events).vi registers a five-event cluster and then `report`, which is 7. `item` is the
        child as the registration carries it (a TypeDef holds the CFields), `inner` its type with
        typedefs unwrapped. A user event is named by its refnum's label, else its payload's; an
        unlabelled source by `#<dynIndex>`, as vi2aixml.event_selectors writes both."""
        out = []

        def walk(children, prefix):
            for c in children:
                inner = c
                while inner.get("Type") == "TypeDef" and inner.find("TypeDesc") is not None:
                    inner = inner.find("TypeDesc")
                label = c.get("Label") or inner.get("Label") or ""
                if not label and inner.get("Type") == "Refnum" and inner.get("RefType") == "UserEvent" and fields(inner):
                    label = fields(inner)[0].get("Label") or ""
                path = prefix + (label or "#%d" % (len(out) + 1))
                out.append((path, len(out) + 1, c, inner))
                if inner.get("Type") == "Cluster":
                    walk(fields(inner), path + ".")
        walk(fields(reg) if reg is not None else [], "")
        return out

    def _user_event_position(self, struct_el, name):
        """dynIndex of the user event `name` - its PREORDER position among ALL the registration's
        sources (_event_sources): a control reference before it counts (Dynamic Event
        Generation.vi numbers VI, Picture, Picture as dynIndex 1, 2, 3), and so does a cluster of
        user events, then each of its elements (`<Module Events.Stop>`)."""
        _, reg = self._registration_of(struct_el)
        order = [(p, i) for p, i, _, inner in self._event_sources(reg)
                 if inner.get("Type") == "Refnum" and inner.get("RefType") == "UserEvent"]
        for p, i in order:
            if p == name:
                return i
        # the selector names the event by the SOURCE's label (`<quit>`), the item may carry the
        # payload's (`Quit`) - prop_cursor_main.vi of the 3D Graph's properties dialog
        for p, i in order:
            if p.lower() == (name or "").lower():
                return i
        raise Unsupported("Event Structure %s: no user event %r in the registration (it has %s)"
                          % (struct_el.get("uid"), name, ", ".join(p for p, _ in order) or "none"))

    @staticmethod
    def _dyn_source(selector):
        """' <Picture>: Mouse Down ' -> ('Picture', 'Mouse Down'): an event registered dynamically
        on a VI Server reference - a control, the VI. ' <#1>: Mouse Move ' names an UNLABELLED
        source by its position in the registration (NI's export of Dynamic Event Generation.vi,
        a Not-a-Refnum VI constant at position 1). None for a static event and a user event."""
        s = unescape(selector or "").strip()
        m = re.fullmatch(r"<(.*)>\s*:\s*(.+)", s)
        if not m or m.group(2).strip() == "User Event":
            return None
        return m.group(1), m.group(2).strip()

    def _fp_info_of(self, name):
        """fp_info of the control `name` - or of the one whose label matches it TRIMMED: NI's
        selector names `"Method "` as `"Method"` (2D Interpolation.vi)."""
        info = getattr(self, "fp_info", {}).get(name)
        if info is None and name is not None:
            hits = [v for k, v in getattr(self, "fp_info", {}).items() if k.strip() == name.strip()]
            info = hits[0] if len(hits) == 1 else None
        return info

    def _nested_object(self, name):
        """(uid, type) of a labelled object INSIDE a front-panel control - a cluster's field - the
        reader names as an event source (`"Color Pair Array": Mouse Down`); None if none or more
        than one carries the name."""
        if not name:
            return None
        # NI's spelling is the PATH from the control - `Customized Plot Legend.Color Pair Array`;
        # the control's own field path finds the type, the last step the object
        for top, info in getattr(self, "fp_info", {}).items():
            if name.startswith(top.strip() + "."):
                sub = name[len(top.strip()) + 1:]
                f = next((f for p_, f in field_paths(info[1]) if p_ == sub), None)
                if f is not None:
                    name_last, want_type = sub.split(".")[-1], lvheap.strip_label(f)
                    hit = self._nested_object(name_last)
                    if hit is not None:
                        return hit[0], want_type
        tops = {info[2].find("ddo").get("uid") for info in getattr(self, "fp_info", {}).values()
                if info[2].find("ddo") is not None}
        hits = []
        for e in self.fp.iter():
            if not e.get("class") or not e.get("uid") or e.get("uid") in tops or e.get("class") in ("label", "pane"):
                continue
            pl = e.find("partsList")
            for part in pl if pl is not None else []:
                if part.get("class") == "label" and part.findtext("partID") == "16" and                         (part.findtext("textRec/text") or "").strip('"').strip() == lv_text(name):
                    hits.append(e.get("uid"))
                    break
        types = [f for info in getattr(self, "fp_info", {}).values()
                 for p_, f in field_paths(info[1]) if (f.get("Label") or typedef_inner(f).get("Label")) == name]             if hits else []
        if len(hits) != 1 or not types:
            return None
        return hits[0], lvheap.strip_label(types[0])

    def _pane_uid(self, name):
        """uid of the front-panel PANE named `name` - an event source NI's export names by the
        pane's label (`"Pane": Mouse Up`). The panel's own pane answers to its label, and to
        "Pane", LabVIEW's default, when the skeleton's pane carries none."""
        if not name:
            return None
        panes = [e for e in self.fp.iter() if e.get("class") == "pane" and e.get("uid")]
        for e in panes:
            for part in e.find("partsList") if e.find("partsList") is not None else []:
                if part.get("class") == "label" and (part.findtext("textRec/text") or "").strip('"').strip() == lv_text(name):
                    return e.get("uid")
        if name == "Pane" and panes:
            return panes[0].get("uid")
        return None

    # front-panel classes no part creates: a control of such a class arrives as its data type
    UNCOMPOSABLE_FP_CLASSES = {"htmlControl"}

    def _static_row(self, uid, ctl, kind):
        """The static-events.json row for a control's NOTIFY event, or a refusal naming why not:
        a filter event (`Mouse Down?`, type with the 0x80000000 bit) needs an Event Filter Node, a
        VI or application event has no control, and a class-dependent one was not generalised."""
        r = static_event(kind, ctl)
        if r is None:
            raise Unsupported("Event Structure %s: event %r is not composable yet" % (uid, kind))
        if int(r["spec"]["type"]) < 0 and not r.get("filterFields"):
            raise Unsupported("Event Structure %s: the filter event %r has no measured Event Filter Node "
                              "cluster (add_filter_fields.py)" % (uid, kind))
        if r["sourceKind"] in ("vi", "application"):
            # an event of the VI itself (Panel Close?, Key Down?) or of the APPLICATION (VI
            # Activation): NI writes the selector with NO source - " Panel Close? ", " VI
            # Activation " - and the spec as source 5, eFlags 2 for the VI, source 4, eFlags 1,
            # regFlags 0 for the application, ddoUID 0 both (NI's NewProjectDialog.vi, the MGI
            # Panel Manager actors, Using the VI Activation Event for VI Scripting.vi; 2026-10-11)
            if ctl is not None:
                raise Unsupported("Event Structure %s: %r is an event of the %s - its selector names no source, "
                                  "not %r" % (uid, kind, "VI" if r["sourceKind"] == "vi" else "application", ctl))
        elif r["sourceKind"] != "control" or ctl is None:
            raise Unsupported("Event Structure %s: the %s event %r is not composable yet" % (uid, r["sourceKind"], kind))
        if r.get("classDependent"):
            raise Unsupported("Event Structure %s: %r carries class-dependent data - not composable yet" % (uid, kind))
        seen = set(r.get("classes") or {})
        if seen and seen <= self.UNCOMPOSABLE_FP_CLASSES:
            # an event seen ONLY on a front-panel class AIXML cannot create (the Web Browser's
            # htmlControl): the control is composed as a plain object, the event has no source
            # there, and LabVIEW broke the frame - `One or more event cases have no events
            # defined`, NI's Notify and Filter Events.vi (URL Navigation?, Load Finished), 2026-11-06
            raise Unsupported("Event Structure %s: %r is an event of a %s only, which AIXML cannot create - "
                              "%r is composed as a plain object" % (uid, kind, " or ".join(sorted(seen)), ctl))
        # what LabVIEW's own load said (probe_scanned_events.py, 2026-10-11): an event no source an
        # AIXML document can name carries - an XControl's, a pane's - and an event bound to a class
        # on any other class (Operate Menu Dismissed on a string, Edit Cell? on a table) break the VI
        if r.get("refused") and not ("PANE" in r["refused"] and self._pane_uid(ctl) is not None):
            # a pane's event was refused while no selector could name a pane; the reader names it
            # by the pane's label now, as NI's export does
            raise Unsupported("Event Structure %s: %r is %s" % (uid, kind, r["refused"]))
        if r.get("onlyInFacade") and not getattr(self, "facade_lib", None):
            raise Unsupported("Event Structure %s: %r is an event of an XControl's facade VI - in a plain VI LabVIEW "
                              "breaks it (measured); name the VI as the facade, \"<X>.xctl:<Facade>.vi\"" % (uid, kind))
        only = r.get("onlyClasses")
        if only and ctl is not None:
            info = self._fp_info_of(ctl)
            ddo = info[2].find("ddo") if info is not None else None
            cls = ddo.get("class") if ddo is not None else None
            if cls is not None and cls not in only:
                raise Unsupported("Event Structure %s: %r is an event of a %s only - %r is a %s, and LabVIEW "
                                  "breaks the frame (measured)" % (uid, kind, " or ".join(only), ctl, cls))
        return r

    def _static_spec(self, uid, ctl, kind):
        r = self._static_row(uid, ctl, kind)
        s = r["spec"]
        # bound to a control (its ddoUID) unless it is the VI's own event
        return (s["source"], s["regFlags"], s["eSource"], s["type"], s["eFlags"], r["sourceKind"] == "control")

    def _is_dyn_frame(self, frame):
        return any(self._dyn_source(p) for p in event_items(unescape(frame.get("selector") or "")))

    @staticmethod
    def _reg_code(child):
        """The registration item code a child of an EventReg type stands for: a user event's is
        03E8 (CField4 alone, as LabVIEW writes the item), a control reference's CField2 + CField4."""
        c2 = (child.get("ref.CField2") or "0x0000")[2:].upper()
        c4 = (child.get("ref.CField4") or "0x0000")[2:].upper()
        return c4 if c2 == "0000" else c2 + c4

    def _dyn_row(self, child, event):
        row = control_event_row(self._class_of_refnum(child), event)
        return row if row is not None and row["code"].upper() == self._reg_code(child) else None

    def _dyn_position(self, struct_uid, reg, name, event):
        """(dynIndex, measured row) of the registration item that registers `event` on the source
        `name` - its label, or #<position> when it has none. The position is the PREORDER one
        (_event_sources): a cluster of user events before the reference counts with its elements."""
        for path, i, c, _ in self._event_sources(reg):
            if c.get("RefType") != "LVObjCtl" or path != name:
                continue
            row = self._dyn_row(c, event)
            if row is not None:
                return i, row
        raise Unsupported("Event Structure %s: the registration wired into it does not register %r on %r"
                          % (struct_uid, event, name))

    def _structures_fed_by(self, net):
        """The Event Structures a registration on `net` reaches: through loop tunnels and shift
        registers (inputs -> outputs), and into a case's frames by the inner tunnels sharing the
        outer one's _id, to a tunnel ON an Event Structure."""
        seen, todo, found = {net}, [net], []
        while todo:
            n = todo.pop()
            for e in self._elements:
                if e.tag not in ("Tunnel", "Left", "Right") or n not in [x for _, x in pairs(e.get("inputs"))]:
                    continue
                outs = [x for _, x in pairs(e.get("outputs")) if x]
                parent = self._by_uid.get(e.get("uid_parent"))
                if e.tag == "Tunnel" and parent is not None and parent.tag == "Structure":
                    if parent.get("_name") == "Event Structure" and parent not in found:
                        found.append(parent)
                    outs += [x for f in parent if isinstance(f.tag, str) and f.tag == "CaseFrame"
                             for t in f if isinstance(t.tag, str) and t.tag == "Tunnel" and t.get("_id") == e.get("_id")
                             for _, x in pairs(t.get("outputs")) if x]
                for x in outs:
                    if x not in seen:
                        seen.add(x)
                        todo.append(x)
        return found

    @classmethod
    def _user_events_of(cls, reg):
        """The UserEvent refnums a registration type carries, by name - an element of a cluster
        of user events by its path, `Module Events.Stop` (_event_sources)."""
        return {p: inner for p, _, _, inner in cls._event_sources(reg)
                if inner.get("Type") == "Refnum" and inner.get("RefType") == "UserEvent"}

    @staticmethod
    def _is_event_cluster(tree):
        """A cluster (a typedef too) whose every element is a user event refnum or such a cluster
        again - DQMH's `<Module> Request Events`, an AF actor's `Customer Events`."""
        while tree is not None and tree.get("Type") == "TypeDef" and tree.find("TypeDesc") is not None:
            tree = tree.find("TypeDesc")
        if tree is None or tree.get("Type") != "Cluster" or not fields(tree):
            return False
        for c in fields(tree):
            inner = c
            while inner.get("Type") == "TypeDef" and inner.find("TypeDesc") is not None:
                inner = inner.find("TypeDesc")
            if not (inner.get("Type") == "Refnum" and inner.get("RefType") == "UserEvent") and \
                    not Composer._is_event_cluster(inner):
                return False
        return True

    def finish_events(self):
        for node, el, frames_el in getattr(self, "events", []):
            if any(self._is_user_event_frame(f) or self._is_dyn_frame(f) for f in frames_el):
                self._wire_registration(node, el, frames_el)
            specs = node.find("EventNodeEvents")
            for c in list(specs):
                specs.remove(c)
            for i, f in enumerate(frames_el):
                for part in event_items(unescape(f.get("selector") or "")):
                    dyn = self._dyn_source(part)
                    if dyn is not None:
                        # a control reference's event: the spec as LabVIEW wrote it for that
                        # (class, event), dynIndex the item's position, no ddo
                        pos, drow = self._dyn_position(el.get("uid"), self._registration_of(el)[1], *dyn)
                        s_ = drow["spec"]
                        row = (s_["source"], s_["regFlags"], s_["eSource"], s_["type"], s_["eFlags"], False)
                        ctl, kind, dyn_index = dyn[0], dyn[1], str(pos)
                    else:
                        ctl, kind = self._event_of(part)
                        row = self.EVENT_SPECS.get(kind) or self._static_spec(el.get("uid"), ctl, kind)
                        # a user event's dynIndex is its 1-based POSITION in the registration - 1
                        # and 2 for the two events of MGI's Special Monitor Actor Core.vi; static 0
                        dyn_index = str(self._user_event_position(el, ctl)) if kind == "User Event" else "0"
                    ddo = "0"
                    if row[5]:
                        info = self._fp_info_of(ctl)
                        pane = self._pane_uid(ctl) if info is None else None
                        nested = self._nested_object(ctl) if info is None and pane is None else None
                        if info is None and pane is None and nested is None:
                            raise Unsupported("Event Structure %s: no control %r" % (el.get("uid"), ctl))
                        ddo = pane or (nested[0] if nested else info[2].find("ddo").get("uid"))
                    sp = ET.SubElement(specs, "SL__arrayElement", {"class": "EventSpec"})
                    for tag, v in (("diagramIdx", str(i)), ("source", row[0]), ("regFlags", row[1]),
                                   ("eSource", row[2]), ("type", row[3]), ("eFlags", row[4]),
                                   ("ddoUID", ddo)):
                        ET.SubElement(sp, tag).text = v
                    ET.SubElement(sp, "menuTag")
                    ET.SubElement(sp, "dynIndex").text = dyn_index
            specs.set("elements", str(len(specs)))
            dn = getattr(self, "event_data_nodes", {})
            for lst_tag in ("dataNodeList", "filterNodeList"):
                lst = node.find(lst_tag)
                for c in list(lst):
                    lst.remove(c)
                fn = getattr(self, "event_filter_nodes", {})
                for f in frames_el:
                    u = (dn if lst_tag == "dataNodeList" else fn).get(f.get("uid"), "0")
                    ET.SubElement(lst, "SL__arrayElement", {"uid": u})
                lst.set("elements", str(len(lst)))
            # the selector label caches the displayed frame's text (CLAUDE.md: written by hand,
            # LabVIEW does not regenerate it) - frame 0
            sel = node.find("selString/textRec/text")
            if sel is not None and frames_el:
                # bounds centred on the structure once its width is final (place_case_labels):
                # the template's sat at its own place, (0, 171, 17, 361) - outside a narrow structure
                self._case_label(node, "[0] %s" % unescape(frames_el[0].get("selector") or "").strip(), "event")

    def _wire_registration(self, node, el, frames_el):
        """A structure with user-event frames: its DYNAMIC EVENT terminals carry the registration
        type, and the left one is one more end of the registration's net - the tunnel the document
        routes it through stays, as in LabVIEW's own save (a four-ended wire there). This is the
        wire lvai_wire_dynamic_events makes after NI's converter; composed, it is there at once."""
        net, reg = self._registration_of(el)
        if net is None:
            raise Unsupported("Event Structure %s: a user-event frame needs the event registration refnum "
                              "wired into the structure through a tunnel" % el.get("uid"))
        have = self._user_events_of(reg)
        for f in frames_el:
            for part in event_items(unescape(f.get("selector") or "")):
                name, kind = self._event_of(part)
                if kind == "User Event" and name not in have and (name or "").lower() not in {k.lower() for k in have if k}:
                    raise Unsupported("Event Structure %s: no user event %r in the registration (it has %s)"
                                      % (el.get("uid"), name, ", ".join(sorted(have)) or "none"))
                if self._dyn_source(part) is not None:
                    self._dyn_position(el.get("uid"), reg, *self._dyn_source(part))
        dyn = [t for t in node.find("termList") if t.find("dco").get("class") == "eventDynDCO"]
        left = [t for t in dyn if not int(t.find("dco").findtext("objFlags") or 0) & 1]
        if len(dyn) != 2 or len(left) != 1:
            raise Unsupported("Event Structure %s: the part's dynamic-event terminals are not one pair" % el.get("uid"))
        labelled = copy.deepcopy(reg)
        labelled.set("Label", "Event Registration Refnum")
        for t in dyn:
            t.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(labelled)
        f_ = left[0].find("objFlags")
        if f_ is None:
            f_ = ET.Element("objFlags")
            left[0].insert(0, f_)
        f_.text = str(int(f_.text or 0) | 0x8000)
        self.dyn_reg = getattr(self, "dyn_reg", {})
        self.dyn_reg[el.get("uid")] = net
        self.ends[(el.get("uid"), "dyn")] = (left[0].get("uid"), self.diag_of(el))
        if el.get("uid") in getattr(self, "dyn_out_given", {}):
            # the RIGHT terminal drives the registration on (`dynout`); wired, it carries the
            # 0x8000 the left one does
            right = next(t for t in dyn if t is not left[0])
            rf = right.find("objFlags")
            rf.text = str(int(rf.text or 0) | 0x8000)
            self.ends[(el.get("uid"), "dynout")] = (right.get("uid"), self.diag_of(el))

    def add_event_reg(self, el):
        """Register For Events (eventRegNode): built like a property node - four fixed hGrowCItem
        terminals (registration refnum in and out, error in and out) and one eventRegItem per event
        source, code 03E8 for a user event. The registration type is the source's UserEvent refnum
        inside an EventReg refnum, the child carrying CField0 0x0001, CField2 0x0000, CField4
        0x03E8 - all read off LabVIEW's own save of the finished user-event skeleton (2026-10-10).
        SEVERAL user events: one eventRegItem each, all code 03E8, the registration carrying them in
        source order with the same three fields - read off MGI's Special Monitor Actor Core.vi, two
        user events in one node.

        A CONTROL REFERENCE (a control, the VI - any VI Server object whose event a frame names as
        `<Picture>: Mouse Down`): one item per (source, event), its code and the child's CField2 and
        CField4 the pair LabVIEW wrote for that class and event (control_events()). NI's AIXML does
        not say which event an item registers - its inputs are `event source:<net>` and nothing
        more - so each source's events are read off the Event Structures this registration reaches,
        in frame order; a source wired twice takes them in the order the frames first name them.
        Dynamic Event Generation.vi registers VI, Picture, Picture for Mouse Move, Mouse Down,
        Mouse Up, and its frames name Mouse Down, Mouse Move, Mouse Up - the Picture's two in the
        order of its items.

        RE-REGISTRATION (the refnum input wired, as inside that example's frames): the items are the
        incoming registration's, the i-th event source feeding the i-th item; an unwired source
        leaves its item as it is."""
        uid = el.get("uid")
        ins = keyed(pairs(el.get("inputs")))
        src_keys = [(k, n) for k, n in ins if grow_base(k) == "event source"]
        reg_in = dict(ins).get("event registration refnum")
        reg_in_t = self.net_type.get(reg_in) if reg_in else None
        if reg_in and (reg_in_t is None or reg_in_t.get("RefType") != "EventReg"):
            raise Unsupported("Register For Events %s: the registration refnum wired in is not typed" % uid)
        # one entry per item: (source key, net, item type, child CFields or None, dco objFlags, name)
        entries = []
        if reg_in_t is not None:
            reg = lvheap.strip_label(copy.deepcopy(reg_in_t))
            children = fields(reg)
            if len(src_keys) > len(children):
                raise Unsupported("Register For Events %s: %d event sources for a registration of %d items"
                                  % (uid, len(src_keys), len(children)))
            for i, child in enumerate(children):
                k, n = src_keys[i] if i < len(src_keys) else (None, None)
                it = copy.deepcopy(child)
                for a in [a for a in it.attrib if a.startswith("ref.")]:
                    del it.attrib[a]
                if n:
                    u = self.net_type.get(n)
                    if u is None or u.get("RefType") != child.get("RefType") or \
                            (child.get("RefType") == "LVObjCtl" and u.get("CtlFlags") != child.get("CtlFlags")):
                        raise Unsupported("Register For Events %s: event source %r does not match item %d of the "
                                          "registration wired in" % (uid, k, i + 1))
                flags = "0"
                if child.get("RefType") == "LVObjCtl":
                    # a code names one event of one declaring class, so any row carrying it will do
                    row = next((r for r in control_events().values() if r["code"].upper() == self._reg_code(child)), None)
                    flags = (row or {}).get("dcoFlags", "0")
                entries.append((k, n, it, None, flags, it.get("Label") or ""))
        else:
            srcs = [(k, n) for k, n in src_keys if n]
            if not srcs:
                raise Unsupported("Register For Events %s: no event source wired" % uid)
            if len(srcs) != len(src_keys):
                raise Unsupported("Register For Events %s: an unwired event source on a new registration" % uid)
            ctl = []
            for pos, (k, n) in enumerate(srcs, 1):
                u = self.net_type.get(n)
                if u is not None and u.get("Type") == "Refnum" and u.get("RefType") == "UserEvent" and fields(u):
                    nm = fields(u)[0].get("Label") or ""
                    uev = copy.deepcopy(u)
                    uev.set("Label", nm)
                    entries.append((k, n, uev, ("0x0001", "0x0000", "0x03E8"), "0", nm))
                elif u is not None and self._is_event_cluster(u):
                    # a CLUSTER of user events is ONE item, code 03E8, carrying the cluster type -
                    # a typedef's holder unlabelled, the label on the cluster inside, the CFields on
                    # the holder (DQMH's Main.vi as LabVIEW saved it, 2026-12-15); its elements are
                    # numbered after it in preorder (_event_sources)
                    it = copy.deepcopy(u)
                    for a in [a for a in it.attrib if a.startswith("ref.")]:
                        del it.attrib[a]
                    inner = it
                    while inner.get("Type") == "TypeDef" and inner.find("TypeDesc") is not None:
                        inner = inner.find("TypeDesc")
                    nm = inner.get("Label") or it.get("Label") or self._source_label(n) or ""
                    if inner is not it:
                        it.attrib.pop("Label", None)
                    if nm:
                        inner.set("Label", nm)
                    entries.append((k, n, it, ("0x0001", "0x0000", "0x03E8"), "0", nm))
                elif u is not None and u.get("Type") == "Refnum" and u.get("RefType") == "LVObjCtl":
                    label = self._source_label(n)
                    it = lvheap.strip_label(copy.deepcopy(u))
                    if label:
                        it.set("Label", label)
                    entries.append([k, n, it, None, "0", label or "#%d" % pos])
                    ctl.append(len(entries) - 1)
                else:
                    raise Unsupported("Register For Events %s: event source %r is neither a user event, a "
                                      "cluster of user events nor a VI Server reference" % (uid, k))
            if ctl:
                out_net = next((n for k, n in pairs(el.get("outputs")) if k == "event registration refnum" and n), None)
                structs = self._structures_fed_by(out_net) if out_net else []
                if not structs:
                    raise Unsupported("Register For Events %s: a VI Server reference registers the event an Event "
                                      "Structure names for it, and no Event Structure is reached from this "
                                      "registration - route the refnum into one through a tunnel" % uid)
                wanted = {}
                for st in structs:
                    for f in st:
                        if not isinstance(f.tag, str) or f.tag != "CaseFrame":
                            continue
                        for part in event_items(unescape(f.get("selector") or "")):
                            d = self._dyn_source(part)
                            if d is not None and d[1] not in wanted.setdefault(d[0], []):
                                wanted[d[0]].append(d[1])
                by_name = {}
                for i in ctl:
                    by_name.setdefault(entries[i][5], []).append(i)
                for name, idx in by_name.items():
                    evs = wanted.get(name, [])
                    if len(evs) != len(idx):
                        raise Unsupported("Register For Events %s: %d source(s) named %r, and the Event Structure "
                                          "handles %d event(s) of it (%s)" % (uid, len(idx), name, len(evs),
                                                                              ", ".join(evs) or "none"))
                    for i, ev in zip(idx, evs):
                        cls = self._class_of_refnum(entries[i][2])
                        row = control_event_row(cls, ev)
                        if row is None:
                            have = sorted({k_.split("|", 1)[1] for k_ in control_events()
                                           if control_event_row(cls, k_.split("|", 1)[1]) is not None})
                            raise Unsupported("Register For Events %s: no measured registration for %r on %s (measured "
                                              "for %s: %s)" % (uid, ev, cls, cls, ", ".join(have) or "nothing"))
                        code = row["code"].upper()
                        entries[i][3] = ("0x0001", "0x" + code[:4], "0x" + code[4:])
                        entries[i][4] = row.get("dcoFlags", "0")
                entries = [tuple(e) for e in entries]
            reg = ET.Element("TypeDesc", {"Type": "Refnum", "RefType": "EventReg", "Field0": "0x0000", "Format": "inline"})
            for _, _, it, cf, _, _ in entries:
                child = copy.deepcopy(it)
                for k_, v in zip(("ref.CField0", "ref.CField2", "ref.CField4"), cf):
                    child.set(k_, v)
                reg.append(child)
        names = [e[5] for e in entries]
        # a frame names a user event by its path (`<Module Events.Stop>`), so two alike leave a
        # frame no way to tell them apart
        paths = list(self._user_events_of(reg)) if reg is not None else []
        if len(paths) != len([p for p, _, _, inner in self._event_sources(reg)
                              if inner.get("Type") == "Refnum" and inner.get("RefType") == "UserEvent"]):
            raise Unsupported("Register For Events %s: two user events named alike (%s)" % (uid, ", ".join(names)))
        got = self.instantiate("node/eventReg", own_uid=uid)
        if got is None:
            raise Unsupported("Register For Events %s: no eventRegNode part harvested" % uid)
        node, donor_types, src = got
        diag = self.diag_of(el)
        terms = list(node.find("termList"))
        roles = {0x10000: "event registration refnum", 0x40001: "event registration refnum out",
                 0x20000: "error in (no error)", 0x80001: "error out"}
        by = {}
        item = None
        for t in terms:
            d = t.find("dco")
            if d.get("class") == "hGrowCItem":
                by[roles.get(int(d.findtext("objFlags") or 0))] = t
            elif d.get("class") == "eventRegItem":
                item = t
        if len(by) != 4 or item is None:
            raise Unsupported("Register For Events %s: the harvested part is not the measured shape" % uid)
        # one item per source: the part's own, then clones below it, a 16 px row each
        tl = node.find("termList")
        items = [item]
        for _ in entries[1:]:
            t = copy.deepcopy(items[-1])
            lvheap.renumber(t, self.alloc)
            tb = t.find("dco/termBounds")
            if tb is not None:
                a, l_, b_, r_ = lvheap.parse_bounds(tb.text)
                tb.text = lvheap.fmt_bounds((a + 16, l_, b_ + 16, r_))
            tl.insert(list(tl).index(items[-1]) + 1, t)
            ET.SubElement(node.find("dcoList"), "SL__arrayElement", {"uid": t.find("dco").get("uid")})
            items.append(t)
        tl.set("elements", str(len(tl)))
        node.find("dcoList").set("elements", str(len(node.find("dcoList"))))
        if len(entries) > 1:
            nb = lvheap.parse_bounds(node.find("bounds").text)
            node.find("bounds").text = lvheap.fmt_bounds((nb[0], nb[1], nb[2] + 16 * (len(entries) - 1), nb[3]))
        err = type_tree("cluster{bool.status,int32.code,string.source}")
        for role, label, tree in (("event registration refnum", "event registration refnum", reg),
                                  ("event registration refnum out", "Event Registration Refnum", reg),
                                  ("error in (no error)", "error in (no error)", err),
                                  ("error out", "error out", err)):
            tt = copy.deepcopy(tree)
            tt.set("Label", label)
            by[role].find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(tt)
        for t, (_, _, it, _, dco_flags, _), child in zip(items, entries, fields(reg)):
            d = t.find("dco")
            d.find("typeDesc").text = "TypeID(%d)" % self.heap_tid(it)
            # the item's code: a user event's 03E8, a control reference's CField2 + CField4
            d.find("code").text = self._reg_code(child)
            f = d.find("objFlags")
            if dco_flags not in ("0", "", None):
                if f is None:
                    f = ET.Element("objFlags")
                    d.insert(0, f)
                f.text = dco_flags
            elif f is not None:
                d.remove(f)
        wired = {k for k, n in ins if n}
        for t, on in [(by["event registration refnum"], "event registration refnum" in wired),
                      (by["error in (no error)"], "error in (no error)" in wired)] + \
                     [(it, bool(n)) for it, (_, n, _, _, _, _) in zip(items, entries)]:
            f = t.find("objFlags")
            if on and f is None:
                f = ET.Element("objFlags")
                t.insert(0, f)
            if f is not None:
                f.text = str((int(f.text or 0) | 0x8000) if on else (int(f.text or 0) & ~0x8000))
                if f.text == "0":
                    t.remove(f)
        for e in node.iter("typeDesc"):
            e.attrib.pop("_t", None)
        node.find("oMId").text = self._om_id_of(reg)
        self.ends[(uid, "event registration refnum")] = (by["event registration refnum"].get("uid"), diag)
        self.ends[(uid, out_key(el, "event registration refnum"))] = (by["event registration refnum out"].get("uid"), diag)
        self.ends[(uid, "error in (no error)")] = (by["error in (no error)"].get("uid"), diag)
        self.ends[(uid, "error out")] = (by["error out"].get("uid"), diag)
        for (k, _, _, _, _, _), it in zip(entries, items):
            if k is not None:
                self.ends[(uid, k)] = (it.get("uid"), diag)
        for k, n in pairs(el.get("outputs")):
            if n and k == "event registration refnum":
                self.net_type[n] = reg
            elif n and k == "error out":
                self.net_type[n] = err
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        self.report.append("Register For Events (%s%s) <- %s" % ("re-registering " if reg_in_t is not None else "",
                                                               ", ".join(n or "?" for n in names), src))

    @staticmethod
    def _field_label(f):
        """A data cluster field's name - Source and Type are TYPEDEFS whose label sits on the
        wrapped type, not on the TypeDef."""
        return f.get("Label") or (fields(f)[0].get("Label") if f.get("Type") == "TypeDef" and fields(f) else None)

    def _event_fields(self, el, frame, item, fs):
        """The data cluster of ONE (source, event) item of a frame, as a list of labelled fields.
        `fs` is the Event Data Node donor's own Value Change cluster: Source, Type, Time, CtlRef,
        OldVal, NewVal."""
        ctl, kind = self._event_of(item)
        dyn = self._dyn_source(item)
        fs = [copy.deepcopy(f) for f in fs]
        if dyn is not None:
            # a control reference's event: the data cluster LabVIEW wrote for that (class, event),
            # its reference field (CtlRef, VIRef) typed as the registered item - Source, Type and
            # Time stay the donor's typedefs, which carry the enum names
            st_el = self._by_uid.get(frame.get("uid_parent"))
            _, reg = self._registration_of(st_el)
            pos, row = self._dyn_position(st_el.get("uid"), reg, *dyn)
            if not row.get("data"):
                raise Unsupported("Event Data Node %s: no data cluster measured for %s" % (el.get("uid"), dyn[1]))
            dfs = fields(ET.fromstring(row["data"]))
            for f in dfs[3:]:
                for e in f.iter("TypeDesc"):
                    if e.get("Type", "").startswith("Unit") and not any(c.tag == "EnumLabel" for c in e):
                        raise Unsupported("Event Data Node %s: the measured %s data carries an enum without its "
                                          "item names - rebuild control-events.json with --enum-labels" % (el.get("uid"), dyn[1]))
            ref = copy.deepcopy(fields(reg)[pos - 1])
            for k in [k for k in ref.attrib if k.startswith("ref.")]:
                del ref.attrib[k]
            ref.set("Label", dfs[3].get("Label") or "CtlRef")
            fs = [fs[0], fs[1], fs[2], ref] + [copy.deepcopy(f) for f in dfs[4:]]
            # a STRICTLY typed reference's OldVal and NewVal are its data type, as for a static
            # Value Change they are the control's - not the measured donor's. A reference that is
            # not strict still fixes them where its class does: LabVIEW's own save of a composed VI
            # wrote Path for a Path reference and String for a String one (2026-10-10), where the
            # generic LV.Control reference carries a Variant (NewProjectDialog.vi)
            vt = fields(ref)[0] if fields(ref) else \
                {"0x000B": "path", "0x001B": "string"}.get((ref.get("CtlFlags") or "").upper().replace("0X", "0x"))
            if dyn[1] == "Value Change" and vt is not None:
                vt = type_tree(vt) if isinstance(vt, str) else vt
                for i, f in enumerate(fs[4:], 4):
                    if f.get("Label") in ("OldVal", "NewVal"):
                        fs[i] = lvheap.strip_label(copy.deepcopy(vt))
                        fs[i].set("Label", f.get("Label"))
            return fs
        static = None
        if kind not in ("Value Change", "Mouse Enter", "Mouse Leave", "Timeout", "User Event"):
            # the FRAME's uid in a refusal: the Event Data Node may be one the composer added (uid 0)
            static = self._static_row(frame.get("uid") or el.get("uid"), ctl, kind)
        if static is not None and static["sourceKind"] in ("vi", "application"):
            # the VI's own event: VIRef, a PLAIN VI refnum (LVObjCtl 0x0002), then the event's
            # fields - as LabVIEW wrote it in NI's NewProjectDialog.vi for Key Down? and Panel Close?;
            # the application's: AppRef, a plain Application refnum (0x0001) - NI's VI Activation
            # - and an XControl's event, in its facade: VIRef of class 0x004F, as in NI's Simple Dual
            # Mode Thermometer Facade.vi and LabVIEW's own save of the composed one (2026-10-11)
            vi_ev = static["sourceKind"] == "vi"
            ref = ET.Element("TypeDesc", {"Type": "Refnum", "RefType": "LVObjCtl",
                                          "CtlFlags": static.get("refClass") or (
                                              # a VI event INSIDE AN XCONTROL'S FACADE: its VIRef is
                                              # FacadeVI 0x004F (NI's 2D Error Bar facade, Panel Resize)
                                              ("0x004F" if getattr(self, "facade_lib", None) else "0x0002")
                                              if vi_ev else "0x0001"),
                                          "HasItem": "0", "Format": "inline",
                                          "Label": static.get("refLabel") or ("VIRef" if vi_ev else "AppRef")})
            return fs[:3] + [ref] + [ET.fromstring(x) for x in static["fields"]]
        if static is not None and ctl is not None and self._pane_uid(ctl) is not None and                 ctl not in getattr(self, "fp_info", {}):
            # a PANE's event: CtlRef a plain LV.Pane refnum (0x004B), then the event's fields
            ref = refnum_type("LV.Pane", plain_class=True)
            # labelled PaneRef for every pane event, as NI's Include Paths Control facade reads it
            ref.set("Label", "PaneRef")
            return fs[:3] + [ref] + [ET.fromstring(x) for x in static["fields"]]
        nested = self._nested_object(ctl) if ctl and ctl not in getattr(self, "fp_info", {}) else None
        if nested is not None and (static is not None or kind in ("Value Change", "Mouse Enter", "Mouse Leave")):
            # an object INSIDE a control: CtlRef the strictly typed reference of that field, and
            # for a Value Change its OldVal and NewVal of the field's type
            ref = control_ref_type(nested[1])
            ref.set("Label", "CtlRef")
            if kind == "Value Change":
                vals = []
                for lab in ("OldVal", "NewVal"):
                    v = copy.deepcopy(nested[1])
                    v.set("Label", lab)
                    vals.append(v)
                return fs[:3] + [ref] + vals
            return fs[:3] + [ref] + ([ET.fromstring(x) for x in static["fields"]] if static is not None else [])
        if kind in ("Value Change", "Mouse Enter", "Mouse Leave") or static is not None:
            ctl_el = next((e for e in self._by_uid.values() if e.tag in ("Control", "Indicator")
                           and unescape(e.get("_name") or "") == ctl), None) or                 next((e for e in self._by_uid.values() if e.tag in ("Control", "Indicator") and ctl is not None
                      and unescape(e.get("_name") or "").strip() == ctl.strip()), None)
            if ctl_el is None:
                raise Unsupported("Event Data Node %s: no control %r" % (el.get("uid"), ctl))
            ct = type_tree(ctl_el.get("type"))
            # CtlRef: the control's STRICTLY typed refnum - LabVIEW's save of a composed probe wrote
            # 0x0008{Boolean} and 0x0012{NumFloat64} for a switch Boolean's and a double's - EXCEPT
            # a LATCHED Boolean's, which is plain 0x0008: measured as an A/B on one probe, and the
            # shape of NI's Set Busy Cursor.vi and Manage DataPlugins.vi, all latched (2026-10-10).
            # A String's and a Path's have nothing inside either way
            ref = control_ref_type(ct, style=getattr(self, "graph_styles", {}).get(ctl))
            if MECHANICAL_ACTIONS.get(ctl_el.get("style") or "", 0) & 0x20000:
                for c in fields(ref):
                    ref.remove(c)
            ref.set("Label", "CtlRef")
            if static is not None:
                # a surveyed static event: its own fields after the reference, as NI's VIs carry
                # them (Mouse Down: Coords, Button, Mods, PlatMods)
                return fs[:3] + [ref] + [ET.fromstring(x) for x in static["fields"]]
            if kind != "Value Change":
                # Mouse Enter / Mouse Leave: Source, Type, Time, CtlRef and nothing else - LabVIEW's
                # save of a single one, and NI's Handling Mouse Events.vi with six in one frame
                return fs[:3] + [ref]
            out = fs[:3] + [ref]
            for lab in ("OldVal", "NewVal"):
                v = copy.deepcopy(ct)
                v.set("Label", lab)
                out.append(v)
            return out
        if kind == "Timeout":
            return fs[:3]
        if kind == "User Event":
            # LabVIEW's own save of the finished skeleton: Source (the typedef), Type and Time as
            # plain u32, UsrEvtRef the user event refnum, then the payload - field 4
            _, reg = self._registration_of(self._by_uid.get(frame.get("uid_parent")))
            evs = self._user_events_of(reg) if reg is not None else {}
            u = evs.get(ctl) or next((v for k, v in evs.items() if k and ctl and k.lower() == ctl.lower()), None)
            if u is None:
                raise Unsupported("Event Data Node %s: no registration carries the user event %r (it has %s)"
                                  % (el.get("uid"), ctl, ", ".join(sorted(evs)) or "none"))
            payload = copy.deepcopy(fields(u)[0])
            # a CLUSTER payload is FLATTENED: its elements are fields 4, 5, ... - LabVIEW's save of
            # a two-element one (Last, N) wrote Source, Type, Time, UsrEvtRef, Last, N, and NI's
            # export names `Last` in `fields=` directly (2026-10-10)
            # A TYPEDEF'd cluster too: DQMH's `Stop Argument--cluster.ctl` gives Origin, Exit via
            # Stop Module Req?, Wait for Module to stop? as plain fields, the typedef gone (Account
            # Manager Main.vi, 2026-12-15)
            flat = payload
            while flat.get("Type") == "TypeDef" and flat.find("TypeDesc") is not None:
                flat = flat.find("TypeDesc")
            payload = [copy.deepcopy(f) for f in fields(flat)] if flat.get("Type") == "Cluster" else [payload]
            uref = copy.deepcopy(u)
            for k in [k for k in uref.attrib if k.startswith("ref.")]:
                del uref.attrib[k]
            uref.set("Label", "UsrEvtRef")
            typ = ET.Element("TypeDesc", {"Type": "NumUInt32", "Prop1": "0", "Format": "inline", "Label": "Type"})
            return [fs[0], typ, fs[2], uref] + payload
        raise Unsupported("Event Data Node %s: the data of a %r event is not composable yet" % (el.get("uid"), kind))

    def _common_class_ref(self, uid, refs):
        """The PLAIN refnum of the nearest class every reference in `refs` descends from - what
        LabVIEW gives a frame's CtlRef when its sources differ: Ring, Numeric, Ring and Slide give
        LV.Numeric (2D Interpolation.vi), a Ring and an array LV.Control (Image Compression with
        DCT.vi), a Boolean and a generic reference LV.Control (NewProjectDialog.vi)."""
        control_events()                                  # loads the class hierarchy
        parents = (_CONTROL_EVENTS or {}).get("parents", {})

        def line(c):
            out = [c]
            while c in parents and parents[c] not in out:
                c = parents[c]
                out.append(c)
            return out
        classes = [self._class_of_refnum(r) for r in refs]
        for cand in line(classes[0]):
            if all(cand in line(c) for c in classes[1:]):
                row = _REF_CLASSES.get(cand)
                if row is None:
                    break
                return ET.Element("TypeDesc", {"Type": "Refnum", "RefType": "LVObjCtl", "CtlFlags": row[0],
                                               "HasItem": "0", "Format": "inline", "Label": refs[0].get("Label") or "CtlRef"})
        raise Unsupported("Event Data Node %s: no common class known for %s" % (uid, ", ".join(classes)))

    def _merge_event_fields(self, uid, clusters):
        """A frame handling SEVERAL events gets the fields they ALL have, by name, in the first
        one's order (NI's corpus, 17 frames: Value Change and Panel Close keep Source, Type, Time;
        Key Down and Key Repeat keep every field). A field all have with DIFFERENT types becomes:
        CtlRef the nearest common class's plain refnum, OldVal and NewVal a Variant (2D
        Interpolation.vi, four numerics of three representations), Type a plain u32 (a user event
        with a Pane Size, NewProjectDialog.vi), and UsrEvtRef is dropped. Any other such field is
        refused - not measured. Checked against LabVIEW's own save of two probes, 18 frames of
        single, several, user, dynamic and mixed events: identical in every one."""
        out = []
        for f in clusters[0]:
            lab = self._field_label(f)
            others = [next((g for g in c if self._field_label(g) == lab), None) for c in clusters[1:]]
            if any(o is None for o in others):
                continue
            if all(type_sig(f) == type_sig(o) for o in others):
                out.append(f)
            elif lab in ("CtlRef", "VIRef"):
                out.append(self._common_class_ref(uid, [f] + others))
            elif lab in ("OldVal", "NewVal"):
                out.append(ET.Element("TypeDesc", {"Type": "LVVariant", "Format": "inline", "Label": lab}))
            elif lab == "Type":
                out.append(ET.Element("TypeDesc", {"Type": "NumUInt32", "Prop1": "0", "Format": "inline", "Label": "Type"}))
            elif lab == "UsrEvtRef":
                # two user events of DIFFERENT payload types: LabVIEW's save drops the reference
                # (an int32 and a string, 2026-10-10); of ONE payload type it keeps it, labelled
                # with the first event's payload - which the identical-type branch above writes
                continue
            else:
                raise Unsupported("Event Data Node %s: the frame's events give %r different types - not measured"
                                  % (uid, lab))
        return out

    def add_event_data(self, el):
        """An Event Data Node: Unbundle By Name over the frame's "Event Data" cluster - for a
        Value Change Source, Type, Time, CtlRef, OldVal, NewVal (NewVal is field 5, measured),
        OldVal/NewVal typed like the control; for a Timeout Source, Type, Time."""
        self.check_attrs(el, ("fields",))
        frame = self._by_uid.get(el.get("uid_parent"))
        if frame is None or frame.tag != "CaseFrame":
            raise Unsupported("Event Data Node %s: not in an event frame" % el.get("uid"))
        sel_items = event_items(unescape(frame.get("selector") or ""))
        if not sel_items:
            # a frame naming no event: a LabVIEW 9.0 file keeps its registrations out of the heap
            # (MGI's Configure Dialog.vi has no EventNodeEvents), so the reader could not name them
            raise Unsupported("Event Data Node %s: its frame names no event" % el.get("uid"))
        ctl, kind = self._event_of(sel_items[0])
        diag = self.diag_of(el)
        node, donor_types, src = self.instantiate("node/eventData")
        terms = list(node.find("termList"))
        agg, tpl = terms[0], terms[1]
        donor = plain(lvheap.strip_label(donor_types[0]))
        clusters = [self._event_fields(el, frame, it, fields(donor)) for it in sel_items]
        fs = clusters[0] if len(clusters) == 1 else self._merge_event_fields(el.get("uid"), clusters)
        asked = [unescape(x) for x in split_top(el.get("fields") or "") if x] or [k for k, _ in pairs(el.get("outputs"))]
        if "CtlRef" in asked:
            # the reference LabVIEW writes was measured for these control types only (probes of
            # 2026-10-10) - reading it off another is refused rather than guessed
            for it in sel_items:
                c, k = self._event_of(it)
                c_el = next((e for e in self._by_uid.values() if e.tag in ("Control", "Indicator")
                             and unescape(e.get("_name") or "") == c), None) if self._dyn_source(it) is None else None
                t = type_tree(c_el.get("type")).get("Type", "") if c_el is not None else ""
                if c_el is not None and not (t in ("Boolean", "String", "Path", "Refnum") or t.startswith("Unit")
                                             or (t.startswith("Num") and not is_enum(type_tree(c_el.get("type"))))):
                    raise Unsupported("Event Data Node %s: CtlRef of a %s control is not measured yet" % (el.get("uid"), t))
        cl = ET.Element("TypeDesc", dict(donor.attrib))
        for f in fs:
            cl.append(f)
        cl.set("Label", "Event Data")
        # Source and Type are TYPEDEFS (eventsource.ctl, eventtype.ctl) whose label sits on the
        # wrapped type, not on the TypeDef: read as None they were "no field 'Source'" in 18
        # of NI's VIs
        labels = [self._field_label(f) for f in fs]
        for c in terms[1:]:
            node.find("termList").remove(c)
        dl = node.find("dcoList")
        for c in list(dl):
            dl.remove(c)
        agg.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(cl)
        want = [unescape(x) for x in split_top(el.get("fields") or "") if x] or [k for k, _ in pairs(el.get("outputs"))]
        outs = dict(keyed(pairs(el.get("outputs"))))
        for k in want:
            if k not in labels:
                raise Unsupported("Event Data Node %s: no field %r for %s" % (el.get("uid"), k, kind))
            idx = labels.index(k)
            if kind == "User Event" and labels.count(k) > 1:
                # a payload field named like the event's own (Source, Type, Time): the PAYLOAD,
                # which is what a handler reads - first-match gave the event's Source, and the
                # PC_UserEvent_CSV build needed lvai_set_event_data_fields to undo it (2026-11-01)
                idx = len(labels) - 1 - labels[::-1].index(k)
                self.report.append("Event Data Node %s: %r names an event field and a payload field - "
                                   "the payload's (field %d) is read" % (el.get("uid"), k, idx))
            t = self._term_from(tpl, fs[idx], index=idx)
            node.find("termList").append(t)
            ET.SubElement(dl, "SL__arrayElement", {"uid": t.find("dco").get("uid")})
            self.ends[(el.get("uid"), k)] = (t.get("uid"), diag)
            if outs.get(k):
                self.net_type[outs[k]] = unlabel(fs[idx])
        node.find("termList").set("elements", str(len(node.find("termList"))))
        dl.set("elements", str(len(dl)))
        # one row of 16 px per field, the fields from 8 px in: as LabVIEW draws its own, over the
        # eleven data nodes of Delacor's DQMH Main - width = the longest name's text + 16, height
        # 16 n + 1. Cloned onto the part's one row, Source, Samples and Time lay on one spot and
        # the node showed `Source` with the Samples wire leaving it (LayoutCheck, 2026-10-16)
        rows = list(node.find("termList"))[1:]
        if rows:
            w = int(-(-max(text_width(k) for k in want) // 1)) + 16
            self._set_box(node, self.NMUX_ROW * len(rows) + 1, w)
            for k, t in enumerate(rows):
                self._set_term(t, (self.NMUX_ROW * k, 8, self.NMUX_ROW * k + self.NMUX_ROW, w))
        for e in node.iter("typeDesc"):
            e.attrib.pop("_t", None)
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        self.event_data_nodes = getattr(self, "event_data_nodes", {})
        self.event_data_nodes[frame.get("uid")] = node.get("uid")
        self.report.append("Event Data Node <- %s" % src)

    @staticmethod
    def _hidden(f):
        """Bit7 on a cluster field - set on the wrapped type of a TypeDef, as LabVIEW writes it."""
        inner = fields(f)[0] if f.get("Type") == "TypeDef" and fields(f) else f
        return inner.get("Bit7") == "1"

    def add_event_filter(self, el):
        """An Event Filter Node - the second eventDataNode of a FILTER event's frame, through
        which the frame hands values BACK (Drag Enter's and Drop's Accepted?, a "?" event's
        Discard?). As LabVIEW writes it in NI's Drag and Drop - Passing Custom Drag Data.vi: the
        node's objFlags without the data node's 0x10000; its cluster "Event Filter Data" with
        Source, Type, Time and the reference hidden (Bit7 on each) and then the fields
        add_filter_fields.py read off NI's own filter node for that event; the aggregate DCO
        flagged 1 and carrying a termList of its own term and a second, DCO-less term (objFlags
        0x820000); one INPUT terminal per field, wired 0x8040, unwired 0x40, its DCO unflagged.
        A field Bit7 hides on this node cannot be set and is refused by name. `<i>` is written as
        the field's position; LabVIEW rewrites it on load (8 became 17 for Available Data Names on
        the data node, measured)."""
        self.check_attrs(el, ("fields",))
        frame = self._by_uid.get(el.get("uid_parent"))
        if frame is None or frame.tag != "CaseFrame":
            raise Unsupported("Event Filter Node %s: not in an event frame" % el.get("uid"))
        items = event_items(unescape(frame.get("selector") or ""))
        if any(self._dyn_source(it) is not None for it in items):
            raise Unsupported("Event Filter Node %s: a filter event registered dynamically is not measured"
                              % el.get("uid"))
        kind = self._event_of(items[0])[1]
        diag = self.diag_of(el)
        node, donor_types, src = self.instantiate("node/eventData")
        terms = list(node.find("termList"))
        agg, tpl = terms[0], terms[1]
        donor = plain(lvheap.strip_label(donor_types[0]))
        # one filter cluster per event - Source, Type, Time and the reference, then the event's
        # measured filter fields - merged by name as a frame's data clusters are when the frame
        # handles several (_merge_event_fields); the base fields are hidden (Bit7) on this node
        # whatever the merge made of them (a common class's plain refnum carries no bit)
        clusters = []
        for it in items:
            c_, k_ = self._event_of(it)
            row = static_event(k_, c_)
            if row is None or int(row["spec"]["type"]) >= 0 or not row.get("filterFields"):
                raise Unsupported("Event Filter Node %s: %r is not a filter event with a measured filter cluster"
                                  % (el.get("uid"), k_))
            clusters.append(self._event_fields(el, frame, it, fields(donor))[:4] +
                            [ET.fromstring(x) for x in row["filterFields"]])
        if len({self._event_of(it)[1] for it in items}) > 1:
            # DIFFERENT filter events share a frame only with IDENTICAL data, the reference's class
            # included - measured on LabVIEW's own load: Drag Enter and Drop on one graph, and on two
            # graphs, ExecState 1; on a graph and a string, and Panel Close? with Key Down?, 0. The
            # SAME event on several sources is fine across classes (Drag Enter on a graph and a
            # string): LabVIEW then gives the reference their common class
            sigs = {tuple(repr(type_sig(f)) + (self._field_label(f) or "") for f in c[3:]) for c in clusters}
            if len(sigs) > 1:
                raise Unsupported("Event Filter Node %s: the frame's filter events %s differ in their data or in "
                                  "their reference's class - LabVIEW breaks such a frame (measured)"
                                  % (el.get("uid"), " / ".join(it.strip() for it in items)))
        fs = clusters[0] if len(clusters) == 1 else self._merge_event_fields(el.get("uid"), clusters)
        fs = [copy.deepcopy(f) for f in fs]
        for f in fs:
            if self._field_label(f) in ("Source", "Type", "Time", "CtlRef", "VIRef", "AppRef"):
                (fields(f)[0] if f.get("Type") == "TypeDef" and fields(f) else f).set("Bit7", "1")
        cl = ET.Element("TypeDesc", dict(donor.attrib))
        for f in fs:
            cl.append(f)
        cl.set("Label", "Event Filter Data")
        labels = [self._field_label(f) for f in fs]
        nf = node.find("objFlags")
        nf.text = str(int(nf.text or 0) & ~0x10000)
        tl = node.find("termList")
        for c in terms[1:]:
            tl.remove(c)
        dl = node.find("dcoList")
        for c in list(dl):
            dl.remove(c)
        adco = agg.find("dco")
        adco.find("typeDesc").text = "TypeID(%d)" % self.heap_tid(cl)
        af = adco.find("objFlags")
        if af is None:
            af = ET.Element("objFlags")
            adco.insert(0, af)
        af.text = "1"
        second = ET.Element("SL__arrayElement", {"class": "term", "uid": str(self.alloc())})
        ET.SubElement(second, "objFlags").text = "8519680"
        ET.SubElement(second, "dco", {"uid": adco.get("uid")})
        tl.insert(1, second)
        atl = ET.Element("termList", {"elements": "2"})
        ET.SubElement(atl, "SL__arrayElement", {"uid": agg.get("uid")})
        ET.SubElement(atl, "SL__arrayElement", {"uid": second.get("uid")})
        adco.insert(1, atl)
        want = [unescape(x) for x in split_top(el.get("fields") or "") if x] or [k for k, _ in pairs(el.get("inputs"))]
        ins = dict(keyed(pairs(el.get("inputs"))))
        for k in want:
            if k not in labels:
                raise Unsupported("Event Filter Node %s: no field %r for %s (it has %s)" % (
                    el.get("uid"), k, kind, ", ".join(l for l, f in zip(labels, fs) if not self._hidden(f))))
            idx = labels.index(k)
            if self._hidden(fs[idx]):
                raise Unsupported("Event Filter Node %s: %r cannot be set for %s - LabVIEW hides it on the filter node"
                                  % (el.get("uid"), k, kind))
            t = self._term_from(tpl, fs[idx], flags=0x8040 if ins.get(k) else 0x40, dco_flags=0, index=idx)
            tl.append(t)
            ET.SubElement(dl, "SL__arrayElement", {"uid": t.find("dco").get("uid")})
            self.ends[(el.get("uid"), k)] = (t.get("uid"), diag)
        tl.set("elements", str(len(tl)))
        dl.set("elements", str(len(dl)))
        for e in node.iter("typeDesc"):
            e.attrib.pop("_t", None)
        diag.nodes.append(node)
        diag.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        diag.placed.append((node, el))
        self.event_filter_nodes = getattr(self, "event_filter_nodes", {})
        self.event_filter_nodes[frame.get("uid")] = node.get("uid")
        self.report.append("Event Filter Node <- %s" % src)

    DISABLES = {"Diagram Disable Structure": "diagram", "Conditional Disable Structure": "conditional"}

    # the symbols of the target a composed VI is loaded on: My Computer under Windows. Project
    # symbols are unknown here and compare unequal, as an undefined symbol does in LabVIEW.
    # TARGET_BITNESS follows LABVIEWMCP_TARGET_BITNESS, else 32 (the LabVIEW 2026 that hosts
    # NI's service on this station is the 32-bit one).
    TARGET_SYMBOLS = {"RUN_TIME_ENGINE": "False", "TARGET_TYPE": "Windows",
                      "TARGET_BITNESS": os.environ.get("LABVIEWMCP_TARGET_BITNESS", "32")}

    def _cond_true(self, sel):
        """Whether a Conditional Disable frame's condition holds on that target: `A==B`,
        `A!=B`, joined by || and &&."""
        def atom(a):
            m = re.fullmatch(r"\s*([A-Za-z_][A-Za-z0-9_]*)\s*(==|!=)\s*(\S+?)\s*", a)
            if not m:
                return False
            have = self.TARGET_SYMBOLS.get(m.group(1))
            eq = have is not None and have.lower() == m.group(3).lower()
            return eq if m.group(2) == "==" else not eq
        return any(all(atom(a) for a in part.split("&&")) for part in sel.split("||"))

    def _cond_expr(self, sel, el):
        """' RUN_TIME_ENGINE==True ' -> an ExpressionInfo as LabVIEW writes it: the strings in
        Tag0000, a prefix tree in activeDiag - an operator TreeElt (Tag0000 FF, two children,
        activePlot FD for ==) then one leaf per string (activePlot = its index). Measured on an
        AIXML-generated Conditional Disable Structure; other operators are refused."""
        info = ET.Element("activeDiag", {"class": "ExpressionInfo"})
        s = sel.strip()
        if s in ("Default", ""):
            ET.SubElement(info, "Tag0000", {"elements": "0"})
            ET.SubElement(info, "activeDiag", {"elements": "0"})
            return info
        # the operator is the root TreeElt's activePlot: FD for ==, FE for != (read off NI's
        # Scale TDMS Data.vi, " TARGET_TYPE!=RT ")
        m = re.fullmatch(r"([A-Za-z_][A-Za-z0-9_]*)\s*(==|!=)\s*(\S+)", s)
        if not m:
            raise Unsupported("Conditional Disable %s: condition %r is not composable yet" % (el.get("uid"), s))
        strs = ET.SubElement(info, "Tag0000", {"elements": "2"})
        for x in (m.group(1), m.group(3)):
            ET.SubElement(strs, "SL__arrayElement").text = x.encode("mac_roman").hex().upper()
        tree = ET.SubElement(info, "activeDiag", {"elements": "3"})
        op_plot = "FE" if m.group(2) == "!=" else "FD"
        for tag0, ad, mk, plot in (("FF", "01", "2", op_plot), ("00", "FF", "-1", "00"), ("00", "FF", "-1", "01")):
            t = ET.SubElement(tree, "SL__arrayElement", {"class": "TreeElt"})
            ET.SubElement(t, "Tag0000").text = tag0
            ET.SubElement(t, "activeDiag").text = ad
            ET.SubElement(t, "activeMarker").text = mk
            ET.SubElement(t, "activePlot").text = plot
        return info

    def add_disable(self, el):
        """Diagram Disable and Conditional Disable structures: a commentNode, built like a case
        structure - one diagram per frame, commentTun tunnels with an inner terminal per frame
        - plus commentSelInfoArray (one ExpressionInfo per frame). A Diagram Disable carries
        commentMode True and activeDiag/defaultDiag, the ENABLED frame's index: NI's own
        converter set it to the last frame whatever the labels said (its probe ran 'Disabled'),
        the composer sets the frame whose selector is ' Enabled '."""
        kind = self.DISABLES[unescape(el.get("_name"))]
        self.check_attrs(el)
        frames_el = [c for c in el if isinstance(c.tag, str) and c.tag == "Diagram"]
        parent = self.diag_of(el)
        node, _, src = self.instantiate("struct/disable/%s" % kind, own_uid=el.get("uid"))
        dl = node.find("diagramList")
        proto = copy.deepcopy(dl[0])
        pd = Diagram(proto)
        for c in list(pd.srn_terms):
            pd.srn_terms.remove(c)
        for c in list(pd.nodes):
            if c.get("class") != "sRN":
                pd.nodes.remove(c)
        for lst in (pd.z, pd.signals):
            for c in list(lst):
                lst.remove(c)
        for c in list(dl):
            dl.remove(c)
        for lst in (node.find("termList"), node.find("tunnelList")):
            for c in list(lst):
                lst.remove(c)
        info = node.find("commentSelInfoArray")
        proto_info = copy.deepcopy(info[0])
        for c in list(info):
            info.remove(c)
        frame_diags = []
        enabled = 0
        for i, f in enumerate(frames_el):
            d = copy.deepcopy(proto)
            lvheap.renumber(d, self.alloc)
            dl.append(d)
            fd = Diagram(d, owner=f)
            self.diagrams[f.get("uid")] = fd
            frame_diags.append(fd)
            e = copy.deepcopy(proto_info)
            sel = unescape(f.get("selector") or "")
            if kind == "conditional":
                e.remove(e.find("activeDiag"))
                e.append(self._cond_expr(sel, el))
            elif sel.strip() == "Enabled":
                enabled = i
            info.append(e)
        info.set("elements", str(len(info)))
        dl.set("elements", str(len(dl)))
        for tag in ("activeDiag", "defaultDiag"):
            if node.find(tag) is not None:
                node.find(tag).text = "%02X" % enabled
        if kind == "conditional":
            sels = [unescape(f.get("selector") or "").strip() for f in frames_el]
            # defaultDiag names the Default frame; without it LabVIEW takes frame 0, and a
            # Default frame elsewhere is then "an empty condition" (NI's ex_InitTabControl.vi:
            # TARGET_TYPE==Windows first, Default second, defaultDiag 01)
            dflt = next((i for i, s in enumerate(sels) if s in ("Default", "")), 0)
            # activeDiag is the frame that RUNS: LabVIEW does not evaluate the conditions on
            # load, it takes this index (absent: 0). Measured: Default first and
            # RUN_TIME_ENGINE==False second ran the Default frame until it was set; NI's Scale
            # TDMS Data.vi carries activeDiag 01 for its TARGET_TYPE!=RT frame. So the composer
            # evaluates them for the desktop target it writes for.
            active = next((i for i, s in enumerate(sels) if i != dflt and self._cond_true(s)), dflt)
            for tag, val in (("defaultDiag", dflt), ("activeDiag", active)):
                e = node.find(tag)
                if val == 0:
                    if e is not None:
                        node.remove(e)
                    continue
                if e is None:
                    e = ET.Element(tag)
                    node.insert(list(node).index(info), e)
                e.text = "%02X" % val
            # the selector label and dIdx show the frame that runs, as NI's own VIs do
            shown = active
        else:
            sels = [unescape(f.get("selector") or "").strip() for f in frames_el]
            shown = 0
        if sels:
            self._case_label(node, sels[shown], "disable")
        if node.find("dIdx") is not None:
            node.find("dIdx").text = str(shown)
        for e in node.iter("typeDesc"):
            e.attrib.pop("_t", None)
        parent.nodes.append(node)
        parent.z.insert(0, ET.Element("SL__arrayElement", {"uid": node.get("uid")}))
        parent.placed.append((node, el))
        self.cases = getattr(self, "cases", [])
        self.case_by_uid = getattr(self, "case_by_uid", {})
        self.cases.append((node, frame_diags, parent))
        self._note_cont_inset(node)
        self.case_by_uid[el.get("uid")] = self.cases[-1]
        self.case_tunnel_part = getattr(self, "case_tunnel_part", {})
        self.case_tunnel_part[node.get("uid")] = "commenttun"
        self.report.append("Structure %r (%d frames) <- %s" % (el.get("_name"), len(frames_el), src))

    def add_stacked(self, el):
        """A STACKED Sequence, from vi2aixml's frame-by-frame form (one <Diagram> per frame; a
        tunnel as an outer <Tunnel> plus a half per frame; a sequence local as halves only, _id
        Local<n>). LabVIEW's object (Serial Port Break.vi): a `sequence` DEFINED in the parent's
        z list and named in its nodeList, its frames stacked in one diagramList like a case
        structure's - so it is kept among self.cases, without a selector, and its seqTun tunnels
        are composed by add_case_tunnel from stackseqtun/ parts ([inner per frame..., outer]).
        Its sequence locals are sLoc DCOs in seqLocDCOList, one terminal per frame
        (add_stacked_local)."""
        frames_el = [c for c in el if isinstance(c.tag, str) and c.tag == "Diagram"]
        if not frames_el:
            raise Unsupported("Stacked Sequence %s: no frames - NI's export writes them as one; only "
                              "vi2aixml's frame-by-frame form is composable" % el.get("uid"))
        parent = self.diag_of(el)
        got = self.instantiate("struct/sequence", own_uid=el.get("uid"))
        if got is None:
            raise Unsupported("no stacked sequence part harvested")
        node, donor_types, src = got
        dl = node.find("diagramList")
        proto = copy.deepcopy(dl[0])
        pd = Diagram(proto)
        for c in list(pd.srn_terms):
            pd.srn_terms.remove(c)
        for c in list(pd.nodes):
            if c.get("class") != "sRN":
                pd.nodes.remove(c)
        for lst in (pd.z, pd.signals):
            for c in list(lst):
                lst.remove(c)
        for c in list(dl):
            dl.remove(c)
        for tag in ("termList", "tunnelList", "seqLocDCOList"):
            lst = node.find(tag)
            if lst is not None:
                for c in list(lst):
                    lst.remove(c)
        frame_diags = []
        for f in frames_el:
            d = copy.deepcopy(proto)
            lvheap.renumber(d, self.alloc)
            dl.append(d)
            fd = Diagram(d, owner=f)
            self.diagrams[f.get("uid")] = fd
            frame_diags.append(fd)
        dl.set("elements", str(len(dl)))
        for e in node.iter("typeDesc"):
            e.attrib.pop("_t", None)
        parent.z.insert(0, node)
        ET.SubElement(parent.nodes, "SL__arrayElement", {"uid": node.get("uid")})
        parent.placed.append((node, el))
        self.cases = getattr(self, "cases", [])
        self.case_by_uid = getattr(self, "case_by_uid", {})
        self.cases.append((node, frame_diags, parent))
        self._note_cont_inset(node)
        self.case_by_uid[el.get("uid")] = self.cases[-1]
        self.case_tunnel_part = getattr(self, "case_tunnel_part", {})
        self.case_tunnel_part[node.get("uid")] = "stackseqtun"
        self.report.append("Structure 'Stacked Sequence' (%d frames) <- %s" % (len(frames_el), src))

    def add_stacked_local(self, syn, halves):
        """One SEQUENCE LOCAL of a stacked sequence: an sLoc DCO (objFlags 1) in the structure's
        seqLocDCOList, typed by the value its writing frame wires in, whose termList names one
        terminal per frame, in the frame's sRN. The writing frame's terminal is a sink (objFlags
        0x428000), every other frame's a source (0x400000) - as LabVIEW saved Serial Port Break.vi."""
        node, frame_diags, parent = self.case_by_uid[syn.get("uid_parent")]
        got = self.instantiate("seqlocal/sloc")
        if got is None:
            raise Unsupported("no sequence local part harvested")
        wrap = got[0]
        loc, tpl = list(wrap)[0], list(wrap)[1]
        nets = [n for _, n in pairs(syn.get("inputs")) if n]
        tree = self.net_type.get(nets[0]) if nets else None
        if tree is None:
            raise Unsupported("sequence local %s: no typed wire writes it" % syn.get("_id"))
        loc.find("typeDesc").text = "TypeID(%d)" % self.heap_tid(tree)
        loc.find("typeDesc").attrib.pop("_t", None)
        tl = loc.find("termList")
        for c in list(tl):
            tl.remove(c)
        for fd in frame_diags:
            h = halves.get(fd.owner.get("uid"))
            writes = h is not None and any(n for _, n in pairs(h.get("inputs")))
            t = copy.deepcopy(tpl)
            t.set("uid", str(self.alloc()))
            t.find("dco").set("uid", loc.get("uid"))
            f = t.find("objFlags")
            if f is None:
                f = ET.Element("objFlags")
                t.insert(0, f)
            f.text = str(0x428000 if writes else 0x400000)
            fd.srn_terms.append(t)
            ET.SubElement(tl, "SL__arrayElement", {"uid": t.get("uid")})
            if h is not None:
                self.ends[(h.get("uid"), "in" if writes else "out")] = (t.get("uid"), fd)
                for _, n in pairs(h.get("outputs")):
                    if n:
                        self.net_type[n] = tree
        tl.set("elements", str(len(tl)))
        node.find("seqLocDCOList").append(loc)
        self.report.append("Sequence local %s" % syn.get("_id"))

    def add_flatseq(self, el):
        """A Flat Sequence: a flatSequence object (defined in the parent's z list) holding one
        sequenceFrame structure per frame, side by side; the PARENT's nodeList names each
        frame. A frame is a one-diagram structure with seqTun tunnels ([inner, outer], 2048 in,
        2049 out); data between frames runs through a wire in the parent diagram. Measured on an
        AIXML-generated VI."""
        frames_el = [c for c in el if isinstance(c.tag, str) and c.tag == "Diagram"] or [el]
        parent = self.diag_of(el)
        got = self.instantiate("struct/flatSequence", own_uid=el.get("uid"))
        if got is None:
            raise Unsupported("no flat sequence part harvested")
        seq, donor_types, src = got
        sl = seq.find("sequenceList")
        proto = copy.deepcopy(sl[0])
        for c in list(sl):
            sl.remove(c)
        for c in list(proto.find("termList")):
            proto.find("termList").remove(c)
        for c in list(proto.find("tunnelList")):
            proto.find("tunnelList").remove(c)
        pd = Diagram(proto.find("diagramList")[0])
        for c in list(pd.srn_terms):
            pd.srn_terms.remove(c)
        for c in list(pd.nodes):
            if c.get("class") != "sRN":
                pd.nodes.remove(c)
        for lst in (pd.z, pd.signals):
            for c in list(lst):
                lst.remove(c)
        self.seqs = getattr(self, "seqs", [])
        frames = []
        for f in frames_el:
            fr = copy.deepcopy(proto)
            lvheap.renumber(fr, self.alloc)
            sl.append(fr)
            fd = Diagram(fr.find("diagramList")[0], owner=f)
            self.diagrams[f.get("uid")] = fd
            ET.SubElement(parent.nodes, "SL__arrayElement", {"uid": fr.get("uid")})
            frames.append((fr, fd, f))
        sl.set("elements", str(len(sl)))
        parent.z.insert(0, seq)
        parent.placed.append((seq, el))
        self.seqs.append((seq, frames, parent))
        self.report.append("Structure 'Flat Sequence' (%d frames) <- %s" % (len(frames), src))

    INPLACE_PAIRS = ("In Place In / Out Element",)

    def add_inplace(self, el):
        """An In Place Element Structure: a decomposeRecomposeStructure with ONE diagram. Each
        in/out element pair is two decomposeMatchNodes defined in that diagram's nodeList, the
        left one on the left border (outer input -> inner output), the right one on the right
        border (inner input -> outer output), joined by a matchPoserInterface in the
        structure's multiSegPipeFlange2Size; the structure's own termList holds only the two
        OUTER terminals, each named by the matching decomposeDCO's termList [own, outer].
        Read off an AIXML-generated VI (probes/ptypes.xml). Only the In / Out Element pair is
        composed; array, cluster, variant and reference pairs are refused by name."""
        parent = self.diag_of(el)
        got = self.instantiate("struct/inplace", own_uid=el.get("uid"))
        if got is None:
            raise Unsupported("no In Place Element Structure part harvested")
        node, _, src = got
        d = Diagram(node.find("diagramList")[0], owner=el)
        match = sorted([n for n in d.nodes if n.get("class") == "decomposeMatchNode"],
                       key=lambda n: lvheap.parse_bounds(n.find("bounds").text)[1])
        mspf = node.find("multiSegPipeFlange2Size")
        if len(match) != 2 or mspf is None or len(mspf) != 1 or len(node.find("termList")) != 2:
            raise Unsupported("the In Place part does not hold exactly one in/out pair")
        proto = ET.Element("proto")
        for x in match + [mspf[0]] + list(node.find("termList")):
            proto.append(copy.deepcopy(x))
        for c in list(d.nodes):
            if c.get("class") != "sRN":
                d.nodes.remove(c)
        for lst in (d.z, d.signals, d.srn_terms, node.find("termList"), mspf):
            for c in list(lst):
                lst.remove(c)
        self.diagrams[el.get("uid")] = d
        parent.z.insert(0, node)
        ET.SubElement(parent.nodes, "SL__arrayElement", {"uid": node.get("uid")})
        parent.placed.append((node, el))
        self.inplaces = getattr(self, "inplaces", [])
        self.inplaces.append({"node": node, "diag": d, "parent": parent, "proto": proto, "pairs": []})
        self.report.append("Structure 'In Place Element Structure' <- %s" % src)

    def add_inplace_tunnel(self, el, st_el):
        """A plain tunnel on an In Place Element Structure: ONE AIXML <Tunnel> with both sides,
        as on a flat sequence frame. In the heap a decomposeRecomposeTunnel DCO (2048 in, 2049
        out, termList [inner, outer]) in the structure's termList and
        tunnelList, its inner terminal in the diagram's sRN. Flags as LabVIEW wrote them in
        NI's Buffered Stream to Tab-Delimited Text File.vi: outer 0x8040 / inner 0x20000 going
        in, outer 0x40 / inner 0x28000 going out."""
        d = "in" if el.get("_id", "").startswith("In") else "out"
        ip = next((x for x in getattr(self, "inplaces", []) if x["diag"].owner is st_el), None)
        if ip is None:
            raise Unsupported("Tunnel %s: no In Place Element Structure %s" % (el.get("uid"), st_el.get("uid")))
        node, inner, parent = ip["node"], ip["diag"], ip["parent"]
        src_net = pairs(el.get("inputs"))[0][1] if pairs(el.get("inputs")) else None
        tree = self.net_type.get(src_net)
        if tree is None:
            raise Unsupported("Tunnel %s: the type of %r is not known" % (el.get("uid"), src_net))
        dco_uid, in_uid = self.alloc(), self.alloc()
        out_uid = self.claim(el.get("uid"))
        outer = ET.Element("SL__arrayElement", {"class": "term", "uid": str(out_uid)})
        ET.SubElement(outer, "objFlags").text = str(0x8040 if d == "in" else 0x40)
        dco = ET.SubElement(outer, "dco", {"class": "decomposeRecomposeTunnel", "uid": str(dco_uid)})
        ET.SubElement(dco, "objFlags").text = "2048" if d == "in" else "2049"
        tl = ET.SubElement(dco, "termList", {"elements": "2"})
        ET.SubElement(tl, "SL__arrayElement", {"uid": str(in_uid)})
        ET.SubElement(tl, "SL__arrayElement", {"uid": str(out_uid)})
        ET.SubElement(dco, "typeDesc").text = "TypeID(%d)" % self.heap_tid(tree)   # labelled, as LabVIEW types it
        ET.SubElement(dco, "termBounds").text = lvheap.fmt_bounds((20, 0, 29, 9))
        node.find("termList").append(outer)
        ET.SubElement(node.find("tunnelList"), "SL__arrayElement", {"uid": str(dco_uid)})
        it = ET.SubElement(inner.srn_terms, "SL__arrayElement", {"class": "term", "uid": str(in_uid)})
        ET.SubElement(it, "objFlags").text = str(0x20000 if d == "in" else 0x28000)
        ET.SubElement(it, "dco", {"uid": str(dco_uid)})
        ip.setdefault("tunnels", []).append((dco, d))
        for _, net in pairs(el.get("outputs")):
            if net:
                self.net_type[net] = tree
        outer_end, inner_end = (str(out_uid), parent), (str(in_uid), inner)
        self.ends[(el.get("uid"), "in")] = outer_end if d == "in" else inner_end
        self.ends[(el.get("uid"), "out")] = inner_end if d == "in" else outer_end
        self.report.append("In Place tunnel %s (%s)" % (el.get("_id"), d))

    def _claim_into(self, obj, aixml_uid, *refs):
        """Give a heap object the AIXML uid (claim() falls back to a fresh one when it is
        taken or reserved) and point the bare references to it at the new number."""
        old = obj.get("uid")
        new = str(self.claim(aixml_uid))
        obj.set("uid", new)
        for r in refs:
            if r is not None and r.get("uid") == old:
                r.set("uid", new)
        if new != old:
            self.used_uids.discard(int(old))

    # the In Place pairs with NAMED terminals, each composed from its own part (harvest_parts.py
    # inplacepair/<poser class>, cut from NI's Channel Probe_Background Updater.vi)
    INPLACE_MULTI = {"Array Index / Replace Elements": "arrayPoserInterface",
                     "Unbundle / Bundle Elements": "clusterPoserInterface",
                     # the same heap pair on an analog waveform's fields (2026-12-10)
                     "Waveform Unbundle / Bundle Elements": "clusterPoserInterface"}

    def add_inplace_multi(self, el):
        """One half of an Array Index / Replace Elements or Unbundle / Bundle Elements pair, as
        NI's export writes them: the left half (no _id) `inputs="array:..,index:.."
        outputs="element:.."` or `fields="a,b" inputs="input cluster:.." outputs="a:..,b:.."`,
        the right half naming it in _id with the reverse. In the heap two decompose nodes joined
        by a poser in the structure's multiSegPipeFlange2Size; the dcoAgg is the element (array)
        or the cluster (cluster), the array and index terms - or the cluster - reach outside
        through structure terms naming their DCO. A cluster field's DCO carries <index>,
        counted as a Bundle By Name's <i> (field_paths, NI's Increase Count.vi); one is cloned
        per field."""
        name = unescape(el.get("_name"))
        cls = self.INPLACE_MULTI[name]
        st_el = self._by_uid.get(el.get("uid_parent"))
        ip = next((x for x in getattr(self, "inplaces", []) if x["diag"].owner is st_el), None)
        if ip is None:
            raise Unsupported("Node %s: %r sits outside an In Place Element Structure" % (el.get("uid"), name))
        node, d, parent = ip["node"], ip["diag"], ip["parent"]
        self.inplace_multi = getattr(self, "inplace_multi", {})
        diag_of_key = {}
        if not el.get("_id"):
            ins = dict(pairs(el.get("inputs")))
            src = ins.get("array" if cls == "arrayPoserInterface" else "input cluster")
            tree = self.net_type.get(src)
            if tree is None:
                raise Unsupported("Node %s: the type of %r is not known" % (el.get("uid"), src))
            got = self.instantiate("inplacepair/%s" % cls)
            if got is None:
                raise Unsupported("Node %s: no %s part harvested" % (el.get("uid"), name))
            wrap, _, srcpart = got
            kids = list(wrap)
            left, right, poser, outers = kids[0], kids[1], kids[2], kids[3:]
            self._claim_into(left, el.get("uid"), poser.find("multiSegPipeFlange1Depth"))
            # a class wire's In Place pair works on its private data, as By Name does (Blob's
            # Drag.vi, 27 Design Patterns / Channels members, 2026-11-07)
            inner = self._class_data(typedef_inner(tree)) if cls == "clusterPoserInterface" else typedef_inner(tree)
            int32 = type_tree("int32")
            if cls == "arrayPoserInterface":
                dims = len(inner.findall("Dimension")) if inner.get("Type") == "Array" else 0
                if dims not in (1, 2) or (dims == 2 and "index (row)" not in ins):
                    raise Unsupported("Node %s: %s on a %s is not composable yet" % (el.get("uid"), name, inner.get("Type")))
                elem = unlabel(elem_of(inner))
                fields = []
            else:
                paths = waveform_paths(inner) if name.startswith("Waveform ") else None
                if paths is None and (name.startswith("Waveform ") or inner.get("Type") != "Cluster"):
                    raise Unsupported("Node %s: %s on a %s%s" % (el.get("uid"), name, inner.get("Type"),
                                      " (an analog waveform only)" if name.startswith("Waveform ") else ""))
                if paths is None:
                    paths = field_paths(inner)
                else:
                    # a WAVEFORM pair is the cluster pair with node flag 0x80000 on both halves,
                    # as Build Waveform's nMux: NI's 0xD0000 / 0xC0000 against the cluster
                    # part's 0x50000 / 0x40000 (Waveform - Common Mathematical Operations.vi);
                    # without it LabVIEW reads "Cluster is invalid or empty" (2026-12-10)
                    for half in (left, right):
                        of = half.find("objFlags")
                        of.text = str(int(of.text or "0") | 0x80000)
                labels = [p for p, _ in paths]
                fields = [unescape(x) for x in split_top(el.get("fields") or "") if x]
                for f in fields:
                    if f not in labels:
                        raise Unsupported("Node %s: no field %r (has %s)" % (el.get("uid"), f, ", ".join(labels)))
            outer_by_dco = {o.find("dco").get("uid"): o for o in outers}
            roles = {}          # (half, role) -> term
            for half in (left, right):
                agg = half.find("dcoAgg").get("uid")
                terms = list(half.find("termList"))
                for t in terms:
                    dco = t.find("dco")
                    f = int(dco.findtext("objFlags") or 0)
                    if cls == "arrayPoserInterface":
                        role = "element" if dco.get("uid") == agg else ("index" if f & 0x600000 == 0x600000 else "array")
                        typ = {"element": elem, "index": int32, "array": tree}[role]
                    else:
                        role = "cluster" if dco.get("uid") == agg else "field"
                        typ = tree if role == "cluster" else None
                    if typ is not None:
                        dco.find("typeDesc").text = "TypeID(%d)" % self.heap_tid(unlabel(typ) if role != "array" and role != "cluster" else typ)
                    roles[(half is right, role)] = t
            if cls == "arrayPoserInterface" and dims == 2:
                # a 2D array: the left half indexes by `index (row)` (0xA00000) and `index (col)`
                # (0xC00000), the right half gives back the row index only (0xA00001) - NI's
                # Queue Stack Maze Solver.vi. The part's 1D index becomes the row, a clone of it
                # (with its own outer terminal) the column.
                # both halves carry both: the right one gives back row (0xA00001) and column
                # (0xC00001), each with its own outer terminal - NI's 3947; a right half with the
                # row alone was a FATAL insanity, "Out of bounds TypedObjList access (index: 1,
                # nObj: 1)" (t177, 2026-10-22)
                for is_r, half in ((False, left), (True, right)):
                    row = roles.pop((is_r, "index"))
                    row.find("dco/objFlags").text = str(0xA00000 | is_r)
                    col = copy.deepcopy(row)
                    lvheap.renumber(col, self.alloc)
                    col.find("dco/objFlags").text = str(0xC00000 | is_r)
                    tb = col.find("dco/termBounds")
                    if tb is not None:
                        b = lvheap.parse_bounds(tb.text)
                        tb.text = lvheap.fmt_bounds((b[0] + 8, b[1], b[2] + 8, b[3]))
                    o_col = copy.deepcopy(outer_by_dco[row.find("dco").get("uid")])
                    lvheap.renumber(o_col, self.alloc)
                    o_col.find("dco").set("uid", col.find("dco").get("uid"))
                    refs = col.find("dco/termList")
                    if refs is not None and len(refs) == 2:
                        refs[0].set("uid", col.get("uid"))
                        refs[1].set("uid", o_col.get("uid"))
                    half.find("termList").append(col)
                    half.find("termList").set("elements", str(len(half.find("termList"))))
                    dl = half.find("dcoList")
                    ET.SubElement(dl, "SL__arrayElement", {"uid": col.find("dco").get("uid")})
                    dl.set("elements", str(len(dl)))
                    outers.append(o_col)
                    outer_by_dco[col.find("dco").get("uid")] = o_col
                    roles[(is_r, "index (row)")], roles[(is_r, "index (col)")] = row, col
            if cls == "clusterPoserInterface":
                # one field DCO per field, each a clone of the part's with its <i> and type
                for half in (left, right):
                    tpl = roles[(half is right, "field")]
                    tl, dl = half.find("termList"), half.find("dcoList")
                    tl.remove(tpl)
                    for c in list(dl):
                        dl.remove(c)
                    for k, fname in enumerate(fields):
                        idx = labels.index(fname)
                        t = copy.deepcopy(tpl)
                        lvheap.renumber(t, self.alloc)
                        dco = t.find("dco")
                        ie = dco.find("index")
                        if ie is None:
                            ie = ET.SubElement(dco, "index")
                        ie.text = str(idx)
                        if idx == 0:
                            dco.remove(ie)
                        dco.find("typeDesc").text = "TypeID(%d)" % self.heap_tid(unlabel(paths[idx][1]))
                        tb = dco.find("termBounds")
                        if tb is not None and k:
                            b = lvheap.parse_bounds(tb.text)
                            tb.text = lvheap.fmt_bounds((b[0] + 16 * k, b[1], b[2] + 16 * k, b[3]))
                        tl.append(t)
                        ET.SubElement(dl, "SL__arrayElement", {"uid": dco.get("uid")})
                        roles[(half is right, "field:" + fname)] = t
                    dl.set("elements", str(len(dl)))
                    tl.set("elements", str(len(tl)))
                    # the cluster's own terminal spans every field row (33 px for two in NI's
                    # Increase Count.vi)
                    atb = roles[(half is right, "cluster")].find("dco/termBounds")
                    if atb is not None:
                        b = lvheap.parse_bounds(atb.text)
                        atb.text = lvheap.fmt_bounds((b[0], b[1], b[0] + 16 * len(fields) + 1, b[3]))
                    if len(fields) > 1 and half.find("bounds") is not None:
                        b = lvheap.parse_bounds(half.find("bounds").text)
                        half.find("bounds").text = lvheap.fmt_bounds((b[0], b[1], b[2] + 16 * (len(fields) - 1), b[3]))
            k = 1 + 2 * len(ip["pairs"])
            d.nodes.insert(k, left)
            d.nodes.insert(k + 1, right)
            node.find("termList").extend(outers)
            node.find("multiSegPipeFlange2Size").append(poser)
            ip["pairs"].append((left, right))
            self.inplace_multi[el.get("uid")] = {"cls": cls, "left": left, "right": right, "poser": poser,
                                                 "roles": roles, "outer": outer_by_dco, "tree": tree,
                                                 "fields": fields}
            info, is_right = self.inplace_multi[el.get("uid")], False
            self.report.append("In Place %s <- %s" % (name, srcpart))
        else:
            info = self.inplace_multi.get(el.get("_id"))
            if info is None:
                raise Unsupported("Node %s: no left %s %s" % (el.get("uid"), name, el.get("_id")))
            self._claim_into(info["right"], el.get("uid"), info["poser"].find("multiSegPipeFlange2Depth"))
            is_right = True
        roles, outer = info["roles"], info["outer"]

        def outer_of(term):
            return outer[term.find("dco").get("uid")]
        if info["cls"] == "arrayPoserInterface":
            keys = {"array": (outer_of(roles[(is_right, "array")]), parent),
                    "element": (roles[(is_right, "element")], d)}
            for idx in ("index", "index (row)", "index (col)"):
                if (is_right, idx) in roles:
                    keys[idx] = (outer_of(roles[(is_right, idx)]), parent)
            elem_t = unlabel(elem_of(typedef_inner(info["tree"])))
            out_types = {"element": elem_t, "array": info["tree"], "index": type_tree("int32"),
                         "index (row)": type_tree("int32")}
        else:
            keys = {("output cluster" if is_right else "input cluster"): (outer_of(roles[(is_right, "cluster")]), parent)}
            out_types = {"output cluster": info["tree"]}
            wp = waveform_paths(typedef_inner(info["tree"]))
            paths = dict(wp if wp is not None else field_paths(self._class_data(typedef_inner(info["tree"]))))
            for f in info["fields"]:
                keys[f] = (roles[(is_right, "field:" + f)], d)
                out_types[f] = unlabel(paths[f])
        for key, (term, diag) in keys.items():
            self.ends[(el.get("uid"), key)] = (term.get("uid"), diag)
        for key, net in pairs(el.get("outputs")):
            if net:
                if key not in out_types:
                    raise Unsupported("Node %s: %s has no output %r" % (el.get("uid"), name, key))
                self.net_type[net] = out_types[key]

    @staticmethod
    def _pair_box(half):
        """(height, width) of an In Place pair half: the extent of its terminals' termBounds."""
        h = w = 0
        for t in half.find("termList"):
            tb = t.findtext("dco/termBounds")
            if tb:
                b = lvheap.parse_bounds(tb)
                h, w = max(h, b[2]), max(w, b[3])
        return max(h, 12), max(w, 16)

    def add_inplace_node(self, el):
        """One half of an In Place pair. The LEFT half is the element without _id - it creates
        the pair, typed by its outer input; the RIGHT half names the left one in _id."""
        st_el = self._by_uid.get(el.get("uid_parent"))
        ip = next((x for x in getattr(self, "inplaces", []) if x["diag"].owner is st_el), None)
        if ip is None:
            raise Unsupported("Node %s: %r sits outside an In Place Element Structure"
                              % (el.get("uid"), el.get("_name")))
        node, d, parent = ip["node"], ip["diag"], ip["parent"]
        self.inplace_pair = getattr(self, "inplace_pair", {})
        if not el.get("_id"):
            src_net = pairs(el.get("inputs"))[0][1] if pairs(el.get("inputs")) else None
            tree = self.net_type.get(src_net)
            if tree is None:
                raise Unsupported("Node %s: the type of %r is not known" % (el.get("uid"), src_net))
            pair = copy.deepcopy(ip["proto"])
            lvheap.renumber(pair, self.alloc)
            left, right, poser, outer_in, outer_out = list(pair)
            # the left match node keeps the AIXML uid, as LabVIEW's converter keeps it
            self._claim_into(left, el.get("uid"), poser.find("multiSegPipeFlange1Depth"))
            tid = self.heap_tid(unlabel(tree))
            lvheap.set_typeids(left, [tid] * len(lvheap.typeid_elements(left)))
            lvheap.set_typeids(right, [tid] * len(lvheap.typeid_elements(right)))
            # match nodes sit right behind the sRN, before every ordinary node, as LabVIEW lists them
            k = 1 + 2 * len(ip["pairs"])
            d.nodes.insert(k, left)
            d.nodes.insert(k + 1, right)
            node.find("termList").extend([outer_in, outer_out])
            node.find("multiSegPipeFlange2Size").append(poser)
            ip["pairs"].append((left, right))
            self.inplace_pair[el.get("uid")] = (left, right, outer_out, tree, poser)
            self.ends[(el.get("uid"), "in")] = (outer_in.get("uid"), parent)
            self.ends[(el.get("uid"), "out")] = (left.find("termList")[1].get("uid"), d)
        else:
            got = self.inplace_pair.get(el.get("_id"))
            if got is None:
                raise Unsupported("Node %s: no left In Place element %s" % (el.get("uid"), el.get("_id")))
            left, right, outer_out, tree, poser = got
            self._claim_into(right, el.get("uid"), poser.find("multiSegPipeFlange2Depth"))
            self.ends[(el.get("uid"), "in")] = (right.find("termList")[0].get("uid"), d)
            self.ends[(el.get("uid"), "out")] = (outer_out.get("uid"), parent)
        for _, net in pairs(el.get("outputs")):
            if net:
                self.net_type[net] = tree
        self.report.append("In Place element %s (%s)" % (el.get("uid"), "out" if el.get("_id") else "in"))

    INPLACE_DVR = "Data Value Reference Read / Write Element"
    INPLACE_MAP = "Map Get / Replace Value"
    # its terminals BY POSITION in each half's termList, as the reader names them (INPLACE_NAMED)
    MAP_ROLES = (("map", "value", "key", "key not found?", "default value"),
                 ("map", "value", "key", "key not found?", "action"))

    # In Place pairs whose terms go BY POSITION, each half its own role list (the reader's
    # INPLACE_NAMED): part, left roles, right roles. Both cut from NI's Lookup Or Add Variant
    # Attribute.vi (Variant Attribute Lookup Table example), measured 2026-12-10 (t277)
    INPLACE_POSITIONAL = {
        "Variant Attribute Get / Replace": ("inplacepair/Class0180",
                                            ("variant", "attribute", "attribute name", "found?"),
                                            ("variant", "attribute", "attribute name", "found?")),
        "Variant To / From Element": ("inplacepair/variantPoserInterface",
                                      ("Variant", "type", "data", "error out"),
                                      ("data", "Variant", "error out")),
    }

    def _positional_types(self, el, name):
        """role -> type for a positional pair, from its left half's wires."""
        err = type_tree(self.ERROR_CLUSTER_TYPE)
        if name == "Variant Attribute Get / Replace":
            # the attribute comes out as a VARIANT - the pair has no type input
            return {"variant": type_tree("variant"), "attribute": type_tree("variant"),
                    "attribute name": type_tree("string"), "found?": type_tree("bool")}
        t = self.net_type.get(dict(pairs(el.get("inputs"))).get("type") or "")
        if t is None:
            raise Unsupported("Node %s: %s needs a constant of the element's type wired into `type`"
                              % (el.get("uid"), name))
        return {"Variant": type_tree("variant"), "type": unlabel(t), "data": unlabel(t), "error out": err}

    def add_inplace_positional(self, el):
        """One half of a pair of INPLACE_POSITIONAL: the left half (no _id) and the right naming
        it in _id; each half's terms typed by role, an end on the structure's edge where the part
        has its outer term, else on the node."""
        name = unescape(el.get("_name") or "")
        part, lroles, rroles = self.INPLACE_POSITIONAL[name]
        st_el = self._by_uid.get(el.get("uid_parent"))
        ip = next((x for x in getattr(self, "inplaces", []) if x["diag"].owner is st_el), None)
        if ip is None:
            raise Unsupported("Node %s: %r sits outside an In Place Element Structure" % (el.get("uid"), name))
        node, d, parent = ip["node"], ip["diag"], ip["parent"]
        self.inplace_pos = getattr(self, "inplace_pos", {})
        if not el.get("_id"):
            types = self._positional_types(el, name)
            got = self.instantiate(part)
            if got is None:
                raise Unsupported("Node %s: no %s part harvested" % (el.get("uid"), name))
            wrap, _, srcpart = got
            kids = list(wrap)
            left, right, poser, outers = kids[0], kids[1], kids[2], kids[3:]
            self._claim_into(left, el.get("uid"), poser.find("multiSegPipeFlange1Depth"))
            outer_by_dco = {o.find("dco").get("uid"): o for o in outers}
            roles = {}
            for half, names in ((left, lroles), (right, rroles)):
                terms = list(half.find("termList"))
                if len(terms) != len(names):
                    raise Unsupported("Node %s: the %s part has %d terms in a half, not %d"
                                      % (el.get("uid"), name, len(terms), len(names)))
                for t, role in zip(terms, names):
                    t.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(types[role])
                    roles[(half is right, role)] = t
            k_ = 1 + 2 * len(ip["pairs"])
            d.nodes.insert(k_, left)
            d.nodes.insert(k_ + 1, right)
            node.find("termList").extend(outers)
            node.find("multiSegPipeFlange2Size").append(poser)
            ip["pairs"].append((left, right))
            info = {"right": right, "poser": poser, "roles": roles, "outer": outer_by_dco, "types": types}
            self.inplace_pos[el.get("uid")] = info
            is_right = False
            self.report.append("In Place %s <- %s" % (name, srcpart))
        else:
            info = self.inplace_pos.get(el.get("_id"))
            if info is None:
                raise Unsupported("Node %s: no left %s %s" % (el.get("uid"), name, el.get("_id")))
            self._claim_into(info["right"], el.get("uid"), info["poser"].find("multiSegPipeFlange2Depth"))
            is_right = True
        names = rroles if is_right else lroles
        for role in names:
            t = info["roles"][(is_right, role)]
            o = info["outer"].get(t.find("dco").get("uid"))
            self.ends[(el.get("uid"), role)] = (o.get("uid"), parent) if o is not None else (t.get("uid"), d)
        for t, _ in pairs(el.get("inputs")) + pairs(el.get("outputs")):
            if t not in names:
                raise Unsupported("Node %s: %s has no terminal %r here (has %s)" % (el.get("uid"), name, t, ", ".join(names)))
        for t, net in pairs(el.get("outputs")):
            if net:
                self.net_type[net] = info["types"][t]

    INPLACE_SPLIT = "Array Split / Replace Subarrays"
    # each half's terms by position, as the reader names them: one split point
    SPLIT_ROLES = ("array", "element", "split length", "element#1")

    def _clone_split_rows(self, half, edge_tpl, inner_tpl, outers, dy):
        """One more split point on an Array Split half: its `split length` term (a DCO on the
        structure's edge, listing its own term and the structure's outer term) and its subarray
        term, both dy px below the part's, renumbered; the half's dcoList and height grow with
        them. Returns the new outer term."""
        outer_tpl = next(o for o in outers if o.find("dco").get("uid") == edge_tpl.find("dco").get("uid"))
        e, i, o = copy.deepcopy(edge_tpl), copy.deepcopy(inner_tpl), copy.deepcopy(outer_tpl)
        old_e, old_o = e.get("uid"), o.get("uid")
        lvheap.renumber(e, self.alloc)
        lvheap.renumber(i, self.alloc)
        o.set("uid", str(self.alloc()))
        o.find("dco").set("uid", e.find("dco").get("uid"))
        for r in e.find("dco/termList"):
            r.set("uid", {old_e: e.get("uid"), old_o: o.get("uid")}.get(r.get("uid"), r.get("uid")))
        for t in (e, i):
            tb = t.find("dco/termBounds")
            b = lvheap.parse_bounds(tb.text)
            tb.text = lvheap.fmt_bounds((b[0] + dy, b[1], b[2] + dy, b[3]))
        tl, dl = half.find("termList"), half.find("dcoList")
        tl.extend([e, i])
        tl.set("elements", str(len(tl)))
        for t in (e, i):
            ET.SubElement(dl, "SL__arrayElement", {"uid": t.find("dco").get("uid")})
        dl.set("elements", str(len(dl)))
        hb = lvheap.parse_bounds(half.find("bounds").text)
        half.find("bounds").text = lvheap.fmt_bounds((hb[0], hb[1], hb[2] + 8, hb[3]))
        return [o]

    def add_inplace_split(self, el):
        """One half of an Array Split / Replace Subarrays pair, as the reader writes it: the left
        half `inputs="array:,split length:" outputs="element:,element:"`, the right naming it in
        _id, `inputs="element:,element:" outputs="array:,split length:"` - the subarrays in heap
        order. In the heap two decomposeArraySplitNodes joined by an arraySplitPoserInterface, four
        terms each: the array and the split length on the structure's edge, the two subarrays
        (SubArray of the array) inside. ONE split point; a further one is refused. Part cut from
        NI's Buffered Stream to Tab-Delimited Text File.vi (harvest_parts.py
        inplacepair/arraySplitPoserInterface). Measured 2026-12-10 (t271)."""
        name = self.INPLACE_SPLIT
        st_el = self._by_uid.get(el.get("uid_parent"))
        ip = next((x for x in getattr(self, "inplaces", []) if x["diag"].owner is st_el), None)
        if ip is None:
            raise Unsupported("Node %s: %r sits outside an In Place Element Structure" % (el.get("uid"), name))
        node, d, parent = ip["node"], ip["diag"], ip["parent"]
        self.inplace_split = getattr(self, "inplace_split", {})
        names = [k for k, _ in keyed(pairs(el.get("inputs")))] + [k for k, _ in keyed(pairs(el.get("outputs")))]
        # every further split point is one more `split length` (edge) and subarray (inside): the
        # half's terms are array, element, then (split length, element) per split point, keyed
        # as the composer keys repeated names - measured on NI's Colored Gaussian Noise
        # Generation.vi (two split points, 8 px a row, 2026-12-10)
        if not el.get("_id"):
            splits = max(1, sum(1 for k in names if k.split("#")[0] == "split length"))
        else:
            splits = self.inplace_split.get(el.get("_id"), {}).get("splits", 1)
        roles_all = ["array", "element"]
        for k in range(splits):
            roles_all += [rep_key("split length", k), rep_key("element", k + 1)]
        bad = [k for k in names if k not in roles_all]
        if bad:
            raise Unsupported("Node %s: %s has no terminal %s (has %s)"
                              % (el.get("uid"), name, ", ".join(map(repr, bad)), ", ".join(roles_all)))
        if not el.get("_id"):
            src = dict(pairs(el.get("inputs"))).get("array")
            tree = self.net_type.get(src)
            inner = typedef_inner(tree) if tree is not None else None
            if inner is not None and inner.get("Type") == "SubArray":
                inner = copy.deepcopy(inner)
                inner.set("Type", "Array")
            if inner is None or inner.get("Type") != "Array" or len(inner.findall("Dimension")) != 1:
                raise Unsupported("Node %s: %s needs a 1D array wired into the left half's `array`" % (el.get("uid"), name))
            arr = unlabel(inner)
            sub = copy.deepcopy(arr)
            sub.set("Type", "SubArray")
            got = self.instantiate("inplacepair/arraySplitPoserInterface")
            if got is None:
                raise Unsupported("Node %s: no %s part harvested" % (el.get("uid"), name))
            wrap, _, srcpart = got
            kids = list(wrap)
            left, right, poser, outers = kids[0], kids[1], kids[2], kids[3:]
            self._claim_into(left, el.get("uid"), poser.find("multiSegPipeFlange1Depth"))
            want = {r: (arr if r == "array" else type_tree("int32") if r.startswith("split length") else sub)
                    for r in roles_all}
            outer_by_dco = {o.find("dco").get("uid"): o for o in outers}
            roles = {}
            for half in (left, right):
                terms = list(half.find("termList"))
                if len(terms) != len(self.SPLIT_ROLES):
                    raise Unsupported("Node %s: the %s part has %d terms, not %d" % (el.get("uid"), name, len(terms), len(self.SPLIT_ROLES)))
                for k in range(1, splits):
                    outers += self._clone_split_rows(half, terms[2], terms[3], outers, 8 * k)
                terms = list(half.find("termList"))
                for t, role in zip(terms, roles_all):
                    t.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(want[role])
                    roles[(half is right, role)] = t
            k_ = 1 + 2 * len(ip["pairs"])
            d.nodes.insert(k_, left)
            d.nodes.insert(k_ + 1, right)
            node.find("termList").extend(outers)
            node.find("multiSegPipeFlange2Size").append(poser)
            ip["pairs"].append((left, right))
            outer_by_dco = {o.find("dco").get("uid"): o for o in outers}
            info = {"right": right, "poser": poser, "roles": roles, "outer": outer_by_dco, "types": want,
                    "splits": splits}
            self.inplace_split[el.get("uid")] = info
            is_right = False
            self.report.append("In Place %s <- %s" % (name, srcpart))
        else:
            info = self.inplace_split.get(el.get("_id"))
            if info is None:
                raise Unsupported("Node %s: no left %s %s" % (el.get("uid"), name, el.get("_id")))
            self._claim_into(info["right"], el.get("uid"), info["poser"].find("multiSegPipeFlange2Depth"))
            is_right = True
        roles, outer = info["roles"], info["outer"]
        for role in roles_all:
            t = roles[(is_right, role)]
            o = outer.get(t.find("dco").get("uid"))
            self.ends[(el.get("uid"), role)] = (o.get("uid"), parent) if o is not None else (t.get("uid"), d)
        for t, net in keyed(pairs(el.get("outputs"))):
            if net:
                self.net_type[net] = info["types"][t]

    def add_inplace_map(self, el):
        """One half of a Map Get / Replace Value pair, as the reader writes it: the left half
        `inputs="map:,key:,default value:" outputs="value:,key not found?:"`, the right naming it in
        _id, `inputs="value:,action:" outputs="map:,key:,key not found?:"`. In the heap two
        Class018D nodes joined by a Class018F poser; each half's five terms in the order of
        MAP_ROLES, map/key/default value (left) and map/key/key not found? (right) on the
        structure's edge, the rest inside. Part cut from NI's Map Collection - Word Counting.vi
        (harvest_parts.py inplacepair/Class018F); its ten types follow the terms, the action an enum
        kept as the donor's. Measured 2026-12-10 (t269)."""
        name = self.INPLACE_MAP
        st_el = self._by_uid.get(el.get("uid_parent"))
        ip = next((x for x in getattr(self, "inplaces", []) if x["diag"].owner is st_el), None)
        if ip is None:
            raise Unsupported("Node %s: %r sits outside an In Place Element Structure" % (el.get("uid"), name))
        node, d, parent = ip["node"], ip["diag"], ip["parent"]
        self.inplace_map = getattr(self, "inplace_map", {})
        boolean = type_tree("bool")
        if not el.get("_id"):
            src = dict(pairs(el.get("inputs"))).get("map")
            tree = self.net_type.get(src)
            inner = typedef_inner(tree) if tree is not None else None
            if inner is None or inner.get("Type") != "Map":
                raise Unsupported("Node %s: %s needs a map wired into the left half's `map`" % (el.get("uid"), name))
            k, v = [unlabel(c) for c in inner if c.tag == "TypeDesc"][:2]
            got = self.instantiate("inplacepair/Class018F")
            if got is None:
                raise Unsupported("Node %s: no %s part harvested" % (el.get("uid"), name))
            wrap, donor_types, srcpart = got
            kids = list(wrap)
            left, right, poser, outers = kids[0], kids[1], kids[2], kids[3:]
            self._claim_into(left, el.get("uid"), poser.find("multiSegPipeFlange1Depth"))
            action = list(donor_types)[9] if len(list(donor_types)) == 10 else None
            if action is None:
                raise Unsupported("Node %s: the %s part does not carry its ten terminal types" % (el.get("uid"), name))
            want = {"map": unlabel(tree), "value": v, "key": k, "key not found?": boolean,
                    "default value": v, "action": action}
            outer_by_dco = {o.find("dco").get("uid"): o for o in outers}
            roles = {}
            for half, names in zip((left, right), self.MAP_ROLES):
                for t, role in zip(list(half.find("termList")), names):
                    t.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(want[role])
                    roles[(half is right, role)] = t
            k_ = 1 + 2 * len(ip["pairs"])
            d.nodes.insert(k_, left)
            d.nodes.insert(k_ + 1, right)
            node.find("termList").extend(outers)
            node.find("multiSegPipeFlange2Size").append(poser)
            ip["pairs"].append((left, right))
            info = {"right": right, "poser": poser, "roles": roles, "outer": outer_by_dco,
                    "tree": tree, "k": k, "v": v}
            self.inplace_map[el.get("uid")] = info
            is_right = False
            self.report.append("In Place %s <- %s" % (name, srcpart))
        else:
            info = self.inplace_map.get(el.get("_id"))
            if info is None:
                raise Unsupported("Node %s: no left %s %s" % (el.get("uid"), name, el.get("_id")))
            self._claim_into(info["right"], el.get("uid"), info["poser"].find("multiSegPipeFlange2Depth"))
            is_right = True
        roles, outer = info["roles"], info["outer"]
        for role in self.MAP_ROLES[1 if is_right else 0]:
            t = roles[(is_right, role)]
            o = outer.get(t.find("dco").get("uid"))
            self.ends[(el.get("uid"), role)] = (o.get("uid"), parent) if o is not None else (t.get("uid"), d)
        known = set(self.MAP_ROLES[1 if is_right else 0])
        for t, _ in pairs(el.get("inputs")) + pairs(el.get("outputs")):
            if t not in known:
                raise Unsupported("Node %s: %s has no terminal %r (known: %s)" % (el.get("uid"), name, t, ", ".join(sorted(known))))
        types = {"map": info["tree"], "value": info["v"], "key": info["k"], "key not found?": boolean}
        for t, net in pairs(el.get("outputs")):
            if net:
                self.net_type[net] = types[t]


    def add_inplace_dvr(self, el):
        """One half of a Data Value Reference Read / Write Element pair, as NI's export writes it
        (vi.lib\\net\\SFTP\\Low Level Connection\\Read Packet.vi): every terminal is called
        `value`, so they go by POSITION - the left half (no _id) `inputs="value:<dvr>"
        outputs="value:<element>,value:<error>"`, the right half naming it in _id,
        `inputs="value:<element>" outputs="value:<dvr>,value:<error>"`. In the heap two
        decomposeDataValRefNodes joined by a dataValRefPoserInterface, each naming its DCOs by
        role: dataValRefDCO (the reference, on the structure's edge), funcName (the element,
        inside) and errOut - INSIDE on the left half, on the EDGE on the right one. Part cut from
        that VI (harvest_parts.py inplacepair/dataValRefPoserInterface), measured 2026-12-02."""
        name = self.INPLACE_DVR
        st_el = self._by_uid.get(el.get("uid_parent"))
        ip = next((x for x in getattr(self, "inplaces", []) if x["diag"].owner is st_el), None)
        if ip is None:
            raise Unsupported("Node %s: %r sits outside an In Place Element Structure" % (el.get("uid"), name))
        node, d, parent = ip["node"], ip["diag"], ip["parent"]
        self.inplace_dvr = getattr(self, "inplace_dvr", {})
        err = type_tree(self.ERROR_CLUSTER_TYPE)
        if not el.get("_id"):
            src = pairs(el.get("inputs"))[0][1] if pairs(el.get("inputs")) else None
            tree = self.net_type.get(src)
            if tree is None:
                raise Unsupported("Node %s: the type of %r is not known - wire the data value reference "
                                  "into the left half's `value`" % (el.get("uid"), src))
            ref = typedef_inner(tree)
            if ref is None or ref.get("Type") != "Refnum" or ref.get("RefType") != "DataValueRef" or not fields(ref):
                raise Unsupported("Node %s: %s needs a data value reference (ref{DataValue}{T}), not %s"
                                  % (el.get("uid"), name, ref.get("Type") if ref is not None else "nothing"))
            elem = unlabel(fields(ref)[0])
            got = self.instantiate("inplacepair/dataValRefPoserInterface")
            if got is None:
                raise Unsupported("Node %s: no %s part harvested" % (el.get("uid"), name))
            wrap, _, srcpart = got
            kids = list(wrap)
            left, right, poser, outers = kids[0], kids[1], kids[2], kids[3:]
            self._claim_into(left, el.get("uid"), poser.find("multiSegPipeFlange1Depth"))
            outer_by_dco = {o.find("dco").get("uid"): o for o in outers}
            roles = {}
            for half in (left, right):
                by_dco = {t.find("dco").get("uid"): t for t in half.find("termList")}
                for role, ref_tag, typ in (("dvr", "dataValRefDCO", unlabel(tree)), ("element", "funcName", elem),
                                           ("error", "errOut", err)):
                    t = by_dco[half.find(ref_tag).get("uid")]
                    t.find("dco/typeDesc").text = "TypeID(%d)" % self.heap_tid(typ)
                    roles[(half is right, role)] = t
            k = 1 + 2 * len(ip["pairs"])
            d.nodes.insert(k, left)
            d.nodes.insert(k + 1, right)
            node.find("termList").extend(outers)
            node.find("multiSegPipeFlange2Size").append(poser)
            ip["pairs"].append((left, right))
            info = {"right": right, "poser": poser, "roles": roles, "outer": outer_by_dco,
                    "tree": tree, "elem": elem}
            self.inplace_dvr[el.get("uid")] = info
            is_right = False
            self.report.append("In Place %s <- %s" % (name, srcpart))
        else:
            info = self.inplace_dvr.get(el.get("_id"))
            if info is None:
                raise Unsupported("Node %s: no left %s %s" % (el.get("uid"), name, el.get("_id")))
            self._claim_into(info["right"], el.get("uid"), info["poser"].find("multiSegPipeFlange2Depth"))
            is_right = True
        roles, outer = info["roles"], info["outer"]

        def end(role):
            t = roles[(is_right, role)]
            o = outer.get(t.find("dco").get("uid"))
            return (o.get("uid"), parent) if o is not None else (t.get("uid"), d)
        if is_right:
            ends = {"in": end("element"), "out": end("dvr"), "out#1": end("error")}
            types = {"out": info["tree"], "out#1": err}
        else:
            ends = {"in": end("dvr"), "out": end("element"), "out#1": end("error")}
            types = {"out": info["elem"], "out#1": err}
        for key, e in ends.items():
            self.ends[(el.get("uid"), key)] = e
        outs = pairs(el.get("outputs"))
        if len(outs) > 2 or len(pairs(el.get("inputs"))) > 1:
            raise Unsupported("Node %s: %s has one input and two outputs, all called `value`" % (el.get("uid"), name))
        for i, (_, net) in enumerate(outs):
            if net:
                self.net_type[net] = types["out" if i == 0 else "out#1"]

    def add_seq_tunnel(self, el, frame_el):
        """A Flat Sequence frame's tunnel: one AIXML <Tunnel> with both sides, outer half on the
        frame (in the parent diagram), inner half in the frame's diagram."""
        d = "in" if el.get("_id", "").startswith("In") else "out"
        seq, frames, parent = next((s for s in self.seqs if any(f is frame_el for _, _, f in s[1])), (None, None, None))
        if seq is None:
            raise Unsupported("Tunnel %s: no flat sequence frame %s" % (el.get("uid"), frame_el.get("uid")))
        fr, fd, _ = next(x for x in frames if x[2] is frame_el)
        got = self.instantiate("seqtun/%s" % d)
        if got is None:
            raise Unsupported("no %s sequence tunnel part harvested" % d)
        wrap = got[0]
        outer, inner = list(wrap)
        src_net = pairs(el.get("inputs"))[0][1] if pairs(el.get("inputs")) else None
        tree = self.net_type.get(src_net)
        if tree is None:
            raise Unsupported("Tunnel %s: the type of %r is not known" % (el.get("uid"), src_net))
        lvheap.set_typeids(wrap, [self.heap_tid(tree) for _ in lvheap.typeid_elements(wrap)])
        fr.find("termList").append(outer)
        ET.SubElement(fr.find("tunnelList"), "SL__arrayElement", {"uid": outer.find("dco").get("uid")})
        fd.srn_terms.append(inner)
        for _, net in pairs(el.get("outputs")):
            if net:
                self.net_type[net] = tree
        outer_end, inner_end = (outer.get("uid"), parent), (inner.get("uid"), fd)
        self.ends[(el.get("uid"), "in")] = outer_end if d == "in" else inner_end
        self.ends[(el.get("uid"), "out")] = inner_end if d == "in" else outer_end
        self.seq_tuns = getattr(self, "seq_tuns", [])
        self.seq_tuns.append({"seq": seq, "k": next(i for i, x in enumerate(frames) if x[2] is frame_el),
                              "d": d, "dco": outer.find("dco"), "src": src_net,
                              "nets": [n for _, n in pairs(el.get("outputs")) if n]})
        self.report.append("Sequence tunnel %s (%s)" % (el.get("_id"), d))

    @staticmethod
    def thread_flat_seq_skips(vi):
        """A value from frame i of a Flat Sequence to frame j > i + 1 is threaded through every
        frame in between, as LabVIEW draws it when a wire is dragged across them: an In and an Out
        tunnel per middle frame, joined inside it. AIXML may write it as one Out tunnel on frame
        i feeding an In tunnel on frame j directly; composed that way the wire ran UNDER the
        middle frames. Rewritten here, every hop is a frame-to-frame tunnel
        (pair_flat_seq_tunnels).
        A value a frame before the LAST hands to the OUTSIDE is threaded the same way to the last
        frame and leaves through its right edge, where LabVIEW's own outputs leave: as a tunnel on
        the middle frame it sat on the bottom edge and the wire ran under every later frame (the
        test project of 2026-11-12, Mean and Max out of the third of four frames)."""
        uids = [int(u) for u in (e.get("uid") for e in vi.iter()) if u and u.isdigit()]
        nxt = [max(uids + [4199]) + 1]

        def new_uid():
            nxt[0] += 1
            return str(nxt[0] - 1)

        def src_of(t):
            return [n for _, n in pairs(t.get("inputs"))][:1]
        for st in [s for s in vi.iter("Structure") if s.get("_name") == "Flat Sequence Frame"]:
            frames = [d for d in st if d.tag == "Diagram"]
            if len(frames) < 2:
                continue
            tun = lambda f, p: [t for t in f if t.tag == "Tunnel" and t.get("_id", "").startswith(p)]
            for i, fr in enumerate(frames[:-1]):
                for out in tun(fr, "Out"):
                    nets = [n for _, n in pairs(out.get("outputs")) if n]
                    if not nets:
                        continue
                    net = nets[0]
                    far = [(j, t) for j in range(i + 2, len(frames)) for t in tun(frames[j], "In")
                           if src_of(t) == [net]]
                    pat = re.compile(r"(?<=:)%s(?=,|$)" % re.escape(net))
                    inside = set(st.iter())      # afresh: threading adds tunnels to it
                    outside = [e for e in vi.iter() if e not in inside and e.get("inputs")
                               and pat.search(e.get("inputs"))]
                    if not far and not outside:
                        continue
                    last = len(frames) - 1 if outside else max(j for j, _ in far)
                    hop = net        # the net leaving frame k-1
                    for k in range(i + 1, last + 1):
                        mid = frames[k]
                        if k == last and not outside:
                            break
                        # the next frame's own In tunnel of this value, if the document has one,
                        # is the in half: a second one beside it would be a second pair
                        own = next((t for t in tun(mid, "In") if src_of(t) == [hop]), None) if k == i + 1 else None
                        if own is not None:
                            inner = [n for _, n in pairs(own.get("outputs")) if n][0]
                        else:
                            ui = new_uid()
                            ET.SubElement(mid, "Tunnel", {"_id": "In%d" % (1 + len(tun(mid, "In"))),
                                                          "inputs": "value:%s" % hop,
                                                          "outputs": "value:%s.value" % ui, "uid": ui,
                                                          "uid_parent": mid.get("uid")})
                            inner = "%s.value" % ui
                        uo = new_uid()
                        ET.SubElement(mid, "Tunnel", {"_id": "Out%d" % (1 + len(tun(mid, "Out"))),
                                                      "inputs": "value:%s" % inner,
                                                      "outputs": "value:%s.value" % uo, "uid": uo,
                                                      "uid_parent": mid.get("uid")})
                        hop = "%s.value" % uo
                        for j, t in far:
                            if j == k + 1:
                                t.set("inputs", "value:%s" % hop)
                    for e in outside:
                        e.set("inputs", pat.sub(hop, e.get("inputs")))

    def pair_flat_seq_tunnels(self):
        """Data from frame k to frame k+1 of a Flat Sequence runs through a FRAME-TO-FRAME
        tunnel, `flatSeqTun`, not through two tunnels to the outside: its out half on frame k
        (objFlags 2049), its in half on frame k+1 (0x200800), each naming the other as `mate`,
        both on the border the two frames share and joined by a wire of no length on the parent
        diagram (NI's VI Execution Properties.vi). NI's export writes it exactly as two `seqTun`s
        - an Out tunnel on frame k whose net feeds an In tunnel on frame k+1 - so the pair is
        recognised here. Composed as two `seqTun`s it had to sit on the BOTTOM edge (a seqTun on a
        shared border is "Insane Sequence Tunnel {graphics}") and the wire ran out under frame k
        and back in under frame k+1 (user feedback, 2026-11-12). A net that skips a frame keeps
        the two outside tunnels: LabVIEW would thread it through the frames in between."""
        self.flat_pairs = getattr(self, "flat_pairs", {})
        tuns = getattr(self, "seq_tuns", [])
        taken = set()
        for o in [t for t in tuns if t["d"] == "out"]:
            mate = next((i for i in tuns if i["d"] == "in" and i["seq"] is o["seq"] and i["k"] == o["k"] + 1
                         and i["src"] in o["nets"] and i["dco"].get("uid") not in taken), None)
            if mate is None:
                continue
            taken.add(mate["dco"].get("uid"))
            for half, other in ((o, mate), (mate, o)):
                dco = half["dco"]
                dco.set("class", "flatSeqTun")
                for tag in ("dsw", "dcoFiller"):     # NI's flatSeqTun carries neither
                    x = dco.find(tag)
                    if x is not None:
                        dco.remove(x)
                if half is mate:
                    dco.find("objFlags").text = str(0x200800)
                ET.SubElement(dco, "mate", {"uid": other["dco"].get("uid")})
            # the pair's slot on the shared border, counted per border so both halves get one y
            border = (id(o["seq"]), o["k"])
            n = sum(1 for b in self.flat_pairs.values() if b[0] == border and b[2] == "out")
            self.flat_pairs[o["dco"].get("uid")] = (border, n, "out")
            self.flat_pairs[mate["dco"].get("uid")] = (border, n, "in")
            self.report.append("Frame-to-frame tunnel, frame %d -> %d" % (o["k"], mate["k"]))

    def add_tunnel(self, el, loop_el):
        d = "in" if el.get("_id", "").startswith("In") else "out"
        mode = el.get("mode")
        if mode not in (None, "", "index", "concat") or (mode == "concat" and d != "out"):
            raise Unsupported("Tunnel %s: mode=%r is not composable yet" % (el.get("uid"), mode))
        cond_net = el.get("cond")
        if cond_net and (d != "out" or mode != "index"):
            # only a collecting OUTPUT tunnel filters - never silently dropped otherwise
            raise Unsupported("Tunnel %s: cond=%r on a %s%s tunnel is not composable yet"
                              % (el.get("uid"), cond_net, d, " indexing" if mode else ""))
        if mode == "index" and d == "in":
            src = pairs(el.get("inputs"))[0][1] if pairs(el.get("inputs")) else None
            st = self.net_type.get(src)
            if st is not None and st.get("Type") == "SubArray":
                # a sub-array (Transpose 2D Array, Reverse 1D Array ...) indexes like the array
                # it is a view of - read as a scalar it lost NI's mode="index" in ODE-PredatorPrey
                st = copy.deepcopy(st)
                st.set("Type", "Array")
                self.net_type[src] = st
            if st is not None and typedef_inner(st).get("Type") not in ("Array", "Map", "Set"):
                # (a map or set indexes too - one entry per iteration, 2026-12-10)
                # (an array inside a TYPEDEF indexes like any array - All Types[] is
                # ASC_ArrayOfUniqueIDStringParentIDStringName.ctl, lvai_class_names.xml)
                # NI's exports mark some input tunnels `index` that a string or a scalar feeds -
                # which LabVIEW cannot index (Database Delete.vi: a string constant); the
                # tunnel in the VI is a plain one
                mode = None
        loop, inner, parent = next(x for x in self.loops if x[1].owner is loop_el)
        kind = loop.get("class")
        suffix = "-index" if mode == "index" else ""
        got = None
        for k in (kind, "whileLoop", "forLoop"):   # an lpTun is the same on both loops
            got = self.instantiate("tunnel/%s/%s%s" % (k, d, suffix))
            if got is not None:
                break
        if got is None:
            raise Unsupported("no %s%s tunnel part harvested" % (d, suffix))
        wrap = got[0]
        outer, innert = list(wrap)
        dco = outer.find("dco")
        if mode == "concat":
            # A CONCATENATING output: a plain lpTun - no innerLpTunDCO - typed with the array on
            # both sides, TunnelType and DefaultTunnelType 02. Exactly the For Loop part's donor,
            # NI's TDMS Advanced Finite Asynchronous Read.vi (a 1D U32 array, 2026-10-10).
            for tag in ("TunnelType", "DefaultTunnelType"):
                tt = dco.find(tag)
                if tt is None:
                    tt = ET.Element(tag)
                    tb_ = dco.find("termBounds")
                    dco.insert(list(dco).index(tb_) + 1 if tb_ is not None else len(dco), tt)
                tt.text = "02"
            # (the order typeDesc, termBounds, TunnelType, DefaultTunnelType is the donor's)
            tts = [dco.find("TunnelType"), dco.find("DefaultTunnelType")]
            for tt in tts:
                dco.remove(tt)
            tb_ = dco.find("termBounds")
            at = list(dco).index(tb_) + 1 if tb_ is not None else len(dco)
            for i, tt in enumerate(tts):
                dco.insert(at + i, tt)
        elif mode != "index":
            # a PLAIN tunnel carries no TunnelType: the For Loop part (cut from an NI TDMS
            # example) had TunnelType 02, a CONCATENATING tunnel, and every plain For Loop
            # output composed from it was broken (t31, measured 2026-10-10)
            for tag in ("TunnelType", "DefaultTunnelType"):
                for tt in dco.findall(tag):
                    dco.remove(tt)
        src_net = pairs(el.get("inputs"))[0][1] if pairs(el.get("inputs")) else None
        tree = self.net_type.get(src_net)
        if tree is None:
            raise Unsupported("Tunnel %s: the type of %r is not known" % (el.get("uid"), src_net))
        if mode == "concat" and typedef_inner(tree).get("Type") != "Array":
            raise Unsupported("Tunnel %s: a concatenating output needs an array inside" % el.get("uid"))
        if mode == "index":
            # An INDEXING tunnel is the lpTun typed with the ARRAY plus an innerLpTunDCO typed
            # with the ELEMENT (measured on an AIXML-generated For Loop): going in, the wire
            # outside is the array; going out, the wire inside is the element.
            if d == "in":
                # A typedef'd array keeps its typedef OUTSIDE and hands out its element inside -
                # itself a typedef there: NI's converter's build of lvai_class_names.xml types the
                # lpTun TypeDef{Array{TypeDef{Cluster}}} and the inner DCO TypeDef{Cluster}.
                base = typedef_inner(tree)
                if base.get("Type") in ("Map", "Set"):
                    # a For Loop indexes a MAP into one cluster{key,value} per entry, labelled as
                    # the map's fields, and a SET into its elements - NI's Map Collection - Word
                    # Counting.vi unbundles `word,count` from it (2026-12-10)
                    kv = [c for c in base if c.tag == "TypeDesc"]
                    if base.get("Type") == "Set":
                        elem = unlabel(kv[0])
                    else:
                        elem = ET.Element("TypeDesc", {"Type": "Cluster", "Format": "inline"})
                        for c in kv[:2]:
                            elem.append(copy.deepcopy(c))
                    arr, n = tree, 1
                elif base.get("Type") != "Array":
                    raise Unsupported("Tunnel %s: an indexing input needs an array" % el.get("uid"))
                else:
                    arr, elem = tree, unlabel(elem_of(base))
                    n = len(base.findall("Dimension"))
                if n > 1:
                    # indexing an N-D array yields its (N-1)-D rows
                    elem = ET.Element("TypeDesc", {"Type": "Array", "Format": "inline"})
                    for _ in range(n - 1):
                        ET.SubElement(elem, "Dimension", {"Flags": "0x00FF", "FixedSize": "0xFFFFFF"})
                    elem.append(copy.deepcopy(unlabel(elem_of(base))))
            else:
                elem = tree
                # collecting arrays builds ONE array of one more dimension, never an array of
                # arrays (LabVIEW has none)
                base = elem_of(elem) if elem.get("Type") == "Array" else elem
                n = len(elem.findall("Dimension")) + 1 if elem.get("Type") == "Array" else 1
                arr = ET.Element("TypeDesc", {"Type": "Array", "Format": "inline"})
                for _ in range(n):
                    ET.SubElement(arr, "Dimension", {"Flags": "0x00FF", "FixedSize": "0xFFFFFF"})
                arr.append(copy.deepcopy(unlabel(base)))
            dco.find("typeDesc").text = "TypeID(%d)" % self.heap_tid(arr)
            dco.find("innerLpTunDCO/typeDesc").text = "TypeID(%d)" % self.heap_tid(elem)
            out_tree = elem if d == "in" else arr
        else:
            lvheap.set_typeids(outer, [self.heap_tid(tree) for _ in lvheap.typeid_elements(outer)])
            out_tree = tree
        for e in wrap.iter():
            e.attrib.pop("_t", None)   # the shell's bookkeeping travelled with the template
        for _, net in pairs(el.get("outputs")):
            if net:
                self.net_type[net] = out_tree
        n = len(loop.find("tunnelList"))
        tb = dco.find("termBounds")
        if tb is not None:
            t, l, b, r = lvheap.parse_bounds(tb.text)
            tb.text = lvheap.fmt_bounds((20 + 16 * n, l, 20 + 16 * n + (b - t), r))
        loop.find("termList").append(outer)
        ET.SubElement(loop.find("tunnelList"), "SL__arrayElement", {"uid": dco.get("uid")})
        inner.srn_terms.append(innert)
        if cond_net:
            self._add_tunnel_condition(el, loop, inner, dco)
        outer_end, inner_end = (outer.get("uid"), parent), (innert.get("uid"), inner)
        self.ends[(el.get("uid"), "in")] = outer_end if d == "in" else inner_end
        self.ends[(el.get("uid"), "out")] = inner_end if d == "in" else outer_end
        self.report.append("Tunnel %s (%s)" % (el.get("_id"), d))

    def _add_tunnel_condition(self, el, loop, inner, dco):
        """A CONDITIONAL output tunnel (AIXML cond="<net>"): the lpTun and its innerLpTunDCO
        carry 0x1000000, the lpTun ends in IsConditional True and LpTunConditionDCO, and the
        condition is a terminal of its own - an lpTunConditionDCO on the loop border (termList
        [inner, outer], back-reference lpTunDCO, NOT in the tunnelList) with its boolean input
        inside, in the inner sRN. Read off NI's Separate Array Values.vi."""
        for d_ in (dco, dco.find("innerLpTunDCO")):
            f = d_.find("objFlags")
            if f is None:
                f = ET.Element("objFlags")
                d_.insert(0, f)
            f.text = str(int(f.text or 0) | 0x1000000)
        cd_uid, ot_uid, it_uid = self.alloc(), self.alloc(), self.alloc()
        ET.SubElement(dco, "IsConditional").text = "True"
        ET.SubElement(dco, "LpTunConditionDCO", {"uid": str(cd_uid)})
        ot = ET.SubElement(loop.find("termList"), "SL__arrayElement", {"class": "term", "uid": str(ot_uid)})
        ET.SubElement(ot, "objFlags").text = "256"
        cd = ET.SubElement(ot, "dco", {"class": "lpTunConditionDCO", "uid": str(cd_uid)})
        ET.SubElement(cd, "objFlags").text = "1"
        tl = ET.SubElement(cd, "termList", {"elements": "2"})
        ET.SubElement(tl, "SL__arrayElement", {"uid": str(it_uid)})
        ET.SubElement(tl, "SL__arrayElement", {"uid": str(ot_uid)})
        ET.SubElement(cd, "typeDesc").text = "TypeID(%d)" % self.heap_tid(type_tree("bool"))
        tb = dco.find("termBounds")
        t, l, b, r = lvheap.parse_bounds(tb.text) if tb is not None else (20, 0, 29, 9)
        ET.SubElement(cd, "termBounds").text = lvheap.fmt_bounds((b, l, b + 9, r))
        ET.SubElement(cd, "lpTunDCO", {"uid": dco.get("uid")})
        it = ET.SubElement(inner.srn_terms, "SL__arrayElement", {"class": "term", "uid": str(it_uid)})
        ET.SubElement(it, "objFlags").text = "164161"
        ET.SubElement(it, "dco", {"uid": str(cd_uid)})
        self.ends[(el.get("uid"), "cond")] = (str(it_uid), inner)
        self.cond_tunnels = getattr(self, "cond_tunnels", [])
        self.cond_tunnels.append((dco, cd))

    def add_shiftreg(self, el, loop_el):
        """AIXML <ShiftReg><Left/><Right/></ShiftReg> onto the harvested four-terminal group:
        Left takes the initializer OUTSIDE and supplies the previous value INSIDE; Right
        collects the next value INSIDE and delivers the final one OUTSIDE. An UNINITIALIZED
        register (the functional-global pattern) is composed too: typed by an `srtype` hint
        after </VI>, or - a single one - by the net wired into its Right side. A field report of
        2026-11-28 still read this docstring's old "only an initialized register" as the rule."""
        left = next((c for c in el if isinstance(c.tag, str) and c.tag == "Left"), None)
        right = next((c for c in el if isinstance(c.tag, str) and c.tag == "Right"), None)
        init = [n for _, n in pairs(left.get("inputs"))] if left is not None else []
        # a STACKED register has one Left with several elements (value, value2, value3 - the
        # k-th input initializes, the k-th output reads, element k): each element is an lSR of
        # its own, all named in the rSR's lsrDCOList top to bottom (NI's Running Average with
        # Shift Registers.vi). Mapped onto ONE left terminal it put that terminal into three
        # signals - "Insane List {dupe}" and a fatal DAbort that killed LabVIEW.
        stack = max(len(init), len(pairs(left.get("outputs") if left is not None else "")), 1)
        given = getattr(self, "sr_given", {}).get(el.get("uid"))
        if (not init or init[0] is None) and given:
            # an UNINITIALIZED register, typed by the reader after </VI> (`srtype`) - it keeps
            # its value between calls, as the 2D Math Plots' facades keep their state
            tree = type_tree(given)
        elif (not init or init[0] is None) and stack == 1 and right is not None and \
                any(n in self.net_type for _, n in pairs(right.get("inputs")) if n):
            # an UNINITIALIZED register with no hint - NI's export writes none - takes the type of
            # the value it is GIVEN each iteration, as a Feedback Node with no initializer takes
            # its next value's (the scheduler waits for that net); measured on niRFSA's
            # Synchronization examples, which keep a property read in one (2026-10-30)
            tree = unlabel(next(self.net_type[n] for _, n in pairs(right.get("inputs")) if n in self.net_type))
        elif not init or init[0] is None or init[0] not in self.net_type:
            raise Unsupported("ShiftReg %s: an uninitialized register needs a type - wire the value it "
                              "is given each iteration into its Right side (one register), or write "
                              "<?lvmcp srtype uid=\"%s\" type=\"...\"?> after </VI> (a stacked one)"
                              % (el.get("uid"), el.get("uid")))
        else:
            tree = self.net_type[init[0]]
        loop, inner, parent = next(x for x in self.loops if x[1].owner is loop_el)
        kind = loop.get("class")
        got = self.instantiate("srpair/%s" % kind)
        if got is None:
            raise Unsupported("no shift register template harvested for %s" % kind)
        wrap, _, src = got
        r_out, l_out, r_in, l_in = list(wrap)
        lvheap.set_typeids(wrap, [self.heap_tid(tree) for _ in lvheap.typeid_elements(wrap)])
        loop.find("termList").append(r_out)
        loop.find("termList").append(l_out)
        ET.SubElement(loop.find("srDCOList"), "SL__arrayElement", {"uid": r_out.find("dco").get("uid")})
        inner.srn_terms.append(r_in)
        inner.srn_terms.append(l_in)
        n = len(loop.find("srDCOList"))
        for t in (r_out, l_out):
            tb = t.find("dco/termBounds")
            if tb is not None:
                a, l, b, r = lvheap.parse_bounds(tb.text)
                tb.text = lvheap.fmt_bounds((60 + 20 * n, l, 60 + 20 * n + (b - a), r))
        self.ends[(left.get("uid"), "in")] = (l_out.get("uid"), parent)
        self.ends[(left.get("uid"), "out")] = (l_in.get("uid"), inner)
        if (not init or init[0] is None) and l_out.find("objFlags") is not None:
            # nothing wired into an uninitialized register: its outer terminal is no sink
            l_out.find("objFlags").text = str(int(l_out.findtext("objFlags") or 0) & ~0x8000)
        r_dco = r_out.find("dco")
        lsr_list = r_dco.find("lsrDCOList")
        for k in range(1, stack):
            lo, li = copy.deepcopy(l_out), copy.deepcopy(l_in)
            lo.set("uid", str(self.alloc()))
            li.set("uid", str(self.alloc()))
            lod = lo.find("dco")
            lod.set("uid", str(self.alloc()))
            tl = lod.find("termList")
            for c in list(tl):
                tl.remove(c)
            ET.SubElement(tl, "SL__arrayElement", {"uid": li.get("uid")})
            ET.SubElement(tl, "SL__arrayElement", {"uid": lo.get("uid")})
            li.find("dco").set("uid", lod.get("uid"))
            if k >= len(init) or init[k] is None:
                lo.find("objFlags").text = str(int(lo.findtext("objFlags") or 0) & ~0x8000)
            ET.SubElement(lsr_list, "SL__arrayElement", {"uid": lod.get("uid")})
            loop.find("termList").append(lo)
            inner.srn_terms.append(li)
            self.ends[(left.get("uid"), "in#%d" % k)] = (lo.get("uid"), parent)
            self.ends[(left.get("uid"), "out#%d" % k)] = (li.get("uid"), inner)
        lsr_list.set("elements", str(len(lsr_list)))
        self.ends[(right.get("uid"), "in")] = (r_in.get("uid"), inner)
        self.ends[(right.get("uid"), "out")] = (r_out.get("uid"), parent)
        for side in (left, right):
            for _, net in pairs(side.get("outputs")):
                if net:
                    self.net_type[net] = tree
        self.report.append("ShiftReg %s <- %s" % (el.get("uid"), src))

    def pick(self, prefix, want, other, t):
        """The best part for a control/constant of type t: (key, flipped).

        Order, each rank measured or reasoned in the docs: a CLEAN part (cut from an
        AIXML-generated VI) beats an exact type match from an NI example, because two example
        parts broke even a pass-through VI (denylist.json). A numeric part of another
        representation is adapted (adapt_numeric), and a part of the other direction is flipped
        - an LED indicator flipped to a control was measured working."""
        best = None
        for k in self._keys(prefix):
            parts = k.split("/")
            direction = parts[2] if want else None
            kt = parts[-1].replace("_", ".")
            if want and direction not in (want, other):
                continue
            exact = kt == t
            # an enum part serves every enum width: its items and maximum are rewritten anyway,
            # and the NI-example UnitUInt32 ring was measured breaking a VI on its own where the
            # clean UnitUInt16 one, re-typed, works
            # numeric parts adapt between integer and float representations only: a complex
            # part re-typed int32 kept its complex limits and pylabview refused it
            plain_num = set(INT_RANGE) | set(FLOAT_RANGE)
            adaptable = exact or (kt in plain_num and t in plain_num) or \
                (kt.startswith("UnitUInt") and t.startswith("UnitUInt"))
            if not adaptable:
                continue
            clean = self.parts.clean(k)
            rank = (0 if clean else 4) + (0 if exact else 1) + (0 if direction == want else 2)
            if best is None or rank < best[0]:
                best = (rank, k, direction != want)
        return (best[1], best[2]) if best else (None, False)

    def _keys(self, prefix):
        pre = prefix.replace("/", "__").replace(".", "_")
        return sorted(f[:-4].replace("__", "/") for f in os.listdir(self.parts.d)
                      if f.startswith(pre) and f.endswith(".xml"))

    # A FRONT-PANEL label is as wide as LabVIEW draws its text plus 3-4 px - 296 labels of NI's
    # examples, the panel font being the diagram's (LabVIEW.ini FPFont "0" 13, Segoe UI). The donor's
    # box was kept until 2026-10-12, so `sample count` showed as `sample` and `source` as `sourc`.
    FP_LABEL_PAD = 4

    @staticmethod
    def _set_unit_label(ddo, tree):
        """The UNIT LABEL (part 65) of a numeric with a unit: the part keeps its donor's - "ft" on
        the parts cut from NI's Numeric with Units.vi, which showed a composed metre control in
        feet. Written as the AIXML unit, the SI base units the value is held in."""
        import vi2aixml
        text = unit_label_text(tree)
        for part in ddo.find("partsList"):
            if part.get("class") == "label" and part.findtext("partID") == "65":
                txt = part.find("textRec/text")
                if txt is not None and text:
                    txt.text = '"%s"' % text
                    b = part.find("bounds")
                    if b is not None:
                        t, l, bt, _ = lvheap.parse_bounds(b.text)
                        b.text = lvheap.fmt_bounds((t, l, bt, l + int(-(-text_width(text) // 1)) + 4))

    @staticmethod
    def _set_label(ddo, name):
        for part in ddo.find("partsList"):
            if part.get("class") == "label" and part.findtext("partID") == "16":
                tr = part.find("textRec")
                txt = tr.find("text")
                if txt is None:
                    txt = ET.Element("text")
                    tr.insert(1, txt)
                # RAW between the quotes: pylabview takes everything inside them as the text and
                # escapes nothing (LVheap's string node) - a \" written here was shown as \" by
                # LabVIEW, measured on a subdiagram label the same day
                txt.text = '"%s"' % lv_text(name)
                b = part.find("bounds")
                if name and b is not None:
                    t, l, bt, _ = lvheap.parse_bounds(b.text)
                    w = int(-(-text_width(name) // 1)) + Composer.FP_LABEL_PAD
                    b.text = lvheap.fmt_bounds((t, l, bt, l + w))
                    # and the OBJECT's box takes a visible label in: NI's converter writes an
                    # indicator 74 px wide for a 54 px numeric whose label is 74 (t161), and what
                    # lies outside the box is cut - in the panel print and in a cluster's pane,
                    # which is sized from its fields' boxes. A hidden label (objFlags bit 8, an
                    # array element's) stays out: an element must fit its cell.
                    ob = ddo.find("bounds")
                    if ob is not None and not int(part.findtext("objFlags") or 0) & 8:
                        o = lvheap.parse_bounds(ob.text)
                        ob.text = lvheap.fmt_bounds((o[0], o[1], o[2], max(o[3], o[1] + l + w)))
                return

    # ---- wiring, layout, pane -------------------------------------------------------------
    def endpoints(self, el):
        """(sources, sinks) of one AIXML element, as [(net, endpoint key)]."""
        uid = el.get("uid")
        if el.tag in ("Control", "Indicator", "Constant", "FixedConst"):
            return ([(n, (uid, "value")) for _, n in pairs(el.get("outputs")) if n],
                    [(n, (uid, "value")) for _, n in pairs(el.get("inputs")) if n])
        if el.tag == "Node" and unescape(el.get("_name") or "") == self.INPLACE_DVR:
            # every terminal is called `value`: by position, the second output out#1 (the error)
            return ([(n, (uid, "out" if i == 0 else "out#1")) for i, (_, n) in enumerate(pairs(el.get("outputs"))) if n],
                    [(n, (uid, "in")) for _, n in pairs(el.get("inputs")) if n])
        if el.tag == "Node" and unescape(el.get("_name") or "") in self.INPLACE_PAIRS:
            # both of its terminals are called `value`; one is outside, one inside
            return ([(n, (uid, "out")) for _, n in pairs(el.get("outputs")) if n],
                    [(n, (uid, "in")) for _, n in pairs(el.get("inputs")) if n])
        if el.tag in ("Node", "Call"):
            # a name used twice (Build Array's `element`) is numbered: element, element#1, ...
            return ([(n, (uid, out_key(el, t))) for t, n in keyed(pairs(el.get("outputs"))) if n],
                    [(n, (uid, t)) for t, n in keyed(pairs(el.get("inputs"))) if n])
        if el.tag == "Left":
            # a stacked register's elements in order: out, out#1, out#2 / in, in#1, in#2
            k = lambda base, i: base if i == 0 else "%s#%d" % (base, i)
            return ([(n, (uid, k("out", i))) for i, (_, n) in enumerate(pairs(el.get("outputs"))) if n],
                    [(n, (uid, k("in", i))) for i, (_, n) in enumerate(pairs(el.get("inputs"))) if n])
        if el.tag in ("Tunnel", "Right"):
            # cond="true" is a CASE tunnel's use-default flag; on a loop tunnel cond names the
            # net that decides which elements are collected
            cond = el.get("cond")
            return ([(n, (uid, "out")) for _, n in pairs(el.get("outputs")) if n],
                    [(n, (uid, "in")) for _, n in pairs(el.get("inputs")) if n]
                    + ([(cond, (uid, "cond"))] if cond and cond not in ("true", "false") else []))
        if el.tag == "Condition":
            return [], [(n, (el.get("_loop"), "stop")) for _, n in pairs(el.get("inputs")) if n]
        if el.tag == "CaseFrame":
            return ([(el.get("selectout"), (uid, "selectout"))] if el.get("selectout") else []), []
        if el.tag == "Structure" and el.get("_name") == "Event Structure":
            net = getattr(self, "dyn_reg", {}).get(uid)
            out = getattr(self, "dyn_out_given", {}).get(uid) if net else None
            return ([(out, (uid, "dynout"))] if out else []), (([(net, (uid, "dyn"))] if net else [])
                        + ([(el.get("timeoutin"), (uid, "timeout"))] if el.get("timeoutin") else []))
        if el.tag == "Structure" and el.get("_name") == "Case Structure":
            return [], ([(el.get("selectin"), (uid, "sel"))] if el.get("selectin") else [])
        if el.tag == "Structure":
            srcs = [(el.get("count"), (uid, "count"))] if el.get("count") else []
            if el.get("maxout"):
                srcs.append((el.get("maxout"), (uid, "maxout")))
            sinks = [(el.get("maxin"), (uid, "N"))] if el.get("maxin") else []
            return srcs, sinks
        return [], []

    def wire(self, elements):
        nets = {}
        for el in elements:
            srcs, sinks = self.endpoints(el)
            for net, key in srcs:
                nets.setdefault(net, {"src": None, "sinks": []})["src"] = (el, key)
            for net, key in sinks:
                nets.setdefault(net, {"src": None, "sinks": []})["sinks"].append((el, key))
        for net, ends in nets.items():
            if ends["src"] is None:
                raise Unsupported("net %r has no source" % net)
            if not ends["sinks"]:
                continue
            kind0 = self.net_type.get(net)
            bad = unverified_wire_type(kind0)
            if bad and bad not in os.environ.get("AIXML2VI_TRY_WIRES", "").split(","):
                # AIXML2VI_TRY_WIRES=Tag.DAQmxTerminal,... lets ONE measurement carry a type
                # before it joins the verified set
                # a FATAL "Insane Wire {sub}" with a DataLog refnum from a subVI's pane
                # (NI's Monitoring Keyboard and Mouse Activity.vi): a wire may only carry a type
                # this composer has carried on a measured wire
                raise Unsupported("net %r carries a %s, which no composed wire has carried yet" % (net, bad))
            missing = [key for _, key in [ends["src"]] + ends["sinks"] if key not in self.ends]
            if missing:
                # an end nothing composed - a For Loop's conditional terminal (a <Condition> in a
                # For Loop; the part has no stop terminal) crashed seven of NI's VIs as a KeyError
                el0 = self._by_uid.get(missing[0][0])
                if missing[0][0] is None:
                    # an element WITHOUT a uid - NI's schema requires one (-2628, measured
                    # 2026-11-01 on a <Tunnel>); this said "not composable yet" until then, which
                    # an agent of the pump-station cold build read as a composer gap
                    raise Unsupported("net %r ends at a %s that has no uid - every element carrying "
                                      "inputs or outputs needs uid and uid_parent (NI's converter "
                                      "refuses it too, Error -2628)" % (net, missing[0][1]))
                raise Unsupported("net %r ends at %s %s of %s, which is not composable yet"
                                  % (net, missing[0][1], missing[0][0],
                                     (el0.get("_name") or el0.tag) if el0 is not None else "an element"))
            resolved = [self.ends[key] for _, key in [ends["src"]] + ends["sinks"]]
            diags = {id(d) for _, d in resolved}
            if len(diags) != 1:
                raise Unsupported("net %r crosses a diagram boundary without a tunnel" % net)
            diag = resolved[0][1]
            uids = [u for u, _ in resolved]
            sig = ET.SubElement(diag.signals, "SL__arrayElement", {"class": "signal", "uid": str(self.alloc())})
            tl = ET.SubElement(sig, "termList", {"elements": str(len(uids))})
            for u in uids:
                ET.SubElement(tl, "SL__arrayElement", {"uid": u})
            ET.SubElement(sig, "state").text = "1"
            # The table's SHAPE must match the end count - LabVIEW repairs foreign geometry
            # but a two-ended table on a fan-out is a broken VI, and no table crashes LabVIEW.
            table = self.wiretables.get(str(len(uids)))
            if table is None and len(uids) > 2:
                # any end count: a comb in the decoded tree format (wire_tree.py) - its geometry
                # is replaced by the router's or repaired by LabVIEW like a harvested table's.
                # Only these shapes had been harvested, so a runner listing ten tests flat was
                # refused (the ATM build, 2026-10-11)
                table = wire_route.wire_tree.encode([(16 * i, 100) for i in range(1, len(uids))], 50)
            if table is None:
                raise Unsupported("net %r fans out to %d ends; no wire table of that shape harvested"
                                  % (net, len(uids)))
            ET.SubElement(sig, "compressedWireTable").text = table
            kind = self.net_type.get(net)
            if kind is not None and kind.get("Type") == "TypeDef":
                # the kind of the type a typedef wraps: 0x108 on an ItemRef.ctl (uint64) wire in
                # NI's converter's build of Get Item Info.vi's export, where this wrote 266 -
                # LabVIEW recomputes the kind (signal_kind's note), but the file now says what NI's does
                kind = typedef_inner(kind)
            code = TYPE_CODE.get(kind.get("Type")) if kind is not None else None
            ET.SubElement(sig, "lastSignalKind").text = str(0x100 | code) if code else "266"
        return nets

    def layout(self, nets):
        """Left to right by dependency depth, inner diagrams first so a loop can be sized
        around what it holds. LabVIEW does not need it (FINDINGS 3.7) - but the wire routes are
        computed from it (wire_route.py), so a node placed behind its source is a wire LabVIEW
        has to repair."""
        # A wire through a structure's BORDER counts, on its OUTER side, as a wire of the
        # structure itself: a loop depends on what feeds its input tunnels and shift registers,
        # and what an output tunnel feeds comes after the loop. Keyed on the tunnel element alone,
        # the loop had no source, took column 0 beside its own controls, and every wire into it
        # ran backwards - the generic table LabVIEW repaired (2026-10-11). Inside, the tunnel
        # stays the source, so the contents start at the structure's left edge.
        def border_of(el):
            # an In Place Element Structure's element pairs sit on its border as tunnels do
            pair = el.tag == "Node" and unescape(el.get("_name") or "") in (self.INPLACE_PAIRS + tuple(self.INPLACE_MULTI) + (self.INPLACE_DVR, self.INPLACE_MAP, self.INPLACE_SPLIT) + tuple(self.INPLACE_POSITIONAL))
            if el.tag not in ("Tunnel", "Left", "Right") and not pair:
                return None
            p = el.get("uid_parent")
            pe = self._by_uid.get(p)
            if el.tag in ("Left", "Right") and pe is not None and pe.tag == "ShiftReg":
                p = pe.get("uid_parent")
                pe = self._by_uid.get(p)
            return p if pe is not None and pe.tag == "Structure" else None

        def inside(uid, s):
            for _ in range(64):
                if uid is None or uid == "root":
                    return False
                if uid == s:
                    return True
                e = self._by_uid.get(uid)
                uid = e.get("uid_parent") if e is not None else None
            return False

        src_of = {}
        for net, ends in nets.items():
            src = ends["src"][0]
            s_struct = border_of(src)
            for sink, _ in ends["sinks"]:
                src_rep, sink_rep = src.get("uid"), sink.get("uid")
                if s_struct and not inside(sink.get("uid"), s_struct):
                    src_rep = s_struct
                k_struct = border_of(sink)
                if k_struct and not inside(src.get("uid"), k_struct):
                    sink_rep = k_struct
                if src_rep != sink_rep:
                    src_of.setdefault(sink_rep, []).append(src_rep)
        level = {}

        def dep_lv(uid, stack=()):
            if uid in level:
                return level[uid]
            if uid in stack:
                return 0
            level[uid] = 1 + max([dep_lv(s, stack + (uid,)) for s in src_of.get(uid, [])] or [-1])
            return level[uid]

        # A CONSTANT goes one column before its earliest consumer, not into column 0 with every
        # other source: a test VI of 25 constants stacked them all at the left, 62 px each, and
        # came out 2994 px tall with a chain of 6 (the ATM build, 2026-10-11). A wire from it
        # still runs forward, and the columns it joins are there anyway.
        consumers = {}
        for sink, srcs in src_of.items():
            for s_ in srcs:
                consumers.setdefault(s_, []).append(sink)
        constants = {e.get("uid") for e in self._elements if e.tag == "Constant"}

        def place_lv(uid, stack=()):
            if uid in constants and consumers.get(uid):
                return max(dep_lv(uid), min(dep_lv(k) for k in consumers[uid]) - 1)
            return dep_lv(uid, stack)
        lv = place_lv
        sizes = {}
        frame_dims = {}       # (an Element takes no Python attributes)
        # Each kind of structure is sized around what it holds, one kind after the other - so a
        # structure inside one of an EARLIER kind was placed at the 120 x 200 default before its
        # own size existed: an Event Structure in a While Loop, whose fourth output tunnel then
        # sat across its bottom border, "Insane Tunnel {graphics} (0x80): owner=Event
        # Structure", in a fresh LabVIEW every time (2026-10-11, t130). Sizing is repeated until
        # nothing changes, one round per level of nesting at most.
        for _ in range(16):
            before = dict(sizes)
            self._size_structures(lv, sizes, frame_dims)
            if sizes == before:
                break
        self._place(self.root, lv, sizes, 40, 40)
        for seq, frames, parent in getattr(self, "seqs", []):
            st, sl_, _, _ = lvheap.parse_bounds(seq.find("bounds").text)
            x = 0
            for (fr, fd, _), (h, w) in zip(frames, frame_dims[id(seq)]):
                lh = fd.sublabel["h"] if fd.sublabel else 0
                H = lvheap.size_of(seq)[0]
                fr.find("bounds").text = lvheap.fmt_bounds((0, x, H, x + w))
                cr = fr.find("contRect")
                if cr is not None:
                    cr.text = lvheap.fmt_bounds((10, x + 6, H - 10, x + w - 6))
                sb = fd.srn.find("bounds")
                if sb is not None:
                    sb.text = lvheap.fmt_bounds((-st, -(sl_ + x), -st, -(sl_ + x)))
                # A frame's tunnels are placed in the FRAME's coordinates; on a border it shares
                # with a neighbour LabVIEW puts them on the bottom edge instead (an AIXML-generated
                # VI: first frame's output at (81, 87) of 90 x 112; on the shared side it was
                # "Insane Sequence Tunnel {graphics}")
                first, last = fr is frames[0][0], fr is frames[-1][0]
                slot = {0: 0, 1: 0, "b0": 0, "b1": 0}
                fk = next(i for i, x in enumerate(frames) if x[0] is fr)
                for t in fr.find("termList"):
                    tb = t.find("dco/termBounds")
                    if tb is None:
                        continue
                    out = int(t.find("dco").findtext("objFlags") or 0) & 1
                    tt, tl_, tbb, tr = lvheap.parse_bounds(tb.text)
                    th, tw = tbb - tt, tr - tl_
                    shared = (out and not last) or (not out and not first)
                    pair = getattr(self, "flat_pairs", {}).get(t.find("dco").get("uid"))
                    if pair is not None:
                        # a frame-to-frame tunnel ACROSS the shared border, both halves on one
                        # spot: NI's out half (161, 49, 170, 58) on a frame 56 wide, its in half
                        # (161, -2, 170, 7) on the next, which starts 5 px before the first ends
                        _, n, d_ = pair
                        kk = fk if d_ == "out" else fk - 1
                        lab = max((fd_.sublabel["h"] if fd_.sublabel else 0) for _, fd_, _ in frames[kk:kk + 2])
                        y = 20 + lab + 24 * n
                        xx = w - tw + 2 if d_ == "out" else -2
                        tb.text = lvheap.fmt_bounds((y, xx, y + th, xx + tw))
                        continue
                    if shared:
                        k = slot["b%d" % out]
                        slot["b%d" % out] += 1
                        y = H - th
                        xx = w - 25 - 12 * k if out else 10 + 12 * k
                    else:
                        y = 20 + lh + 24 * slot[out]
                        slot[out] += 1
                        xx = w - tw if out else 0
                    tb.text = lvheap.fmt_bounds((y, xx, y + th, xx + tw))
                x += w - 5
        for ip in getattr(self, "inplaces", []):
            # contRect 4 px inside, the pairs down the borders from y 23 - as LabVIEW wrote a
            # 101 px structure: left node (23, 0, 35, 16), right node (23, 85, 35, 101)
            node, d = ip["node"], ip["diag"]
            t, l, b, r = lvheap.parse_bounds(node.find("bounds").text)
            cr = node.find("contRect")
            if cr is not None:
                cr.text = lvheap.fmt_bounds((t + 4, l + 4, b - 4, r - 4))
            sb = d.srn.find("bounds")
            if sb is not None:
                sb.text = lvheap.fmt_bounds((-t, -l, -t, -l))
            lh = d.sublabel["h"] if d.sublabel else 0
            y = 23 + lh
            for k, (left, right) in enumerate(ip["pairs"]):
                if left.get("class") == "decomposeMatchNode":
                    h, wl, wr = 12, 16, 16
                else:
                    # an ARRAY or CLUSTER pair is as big as its terminals: NI's Increase Count.vi
                    # has its two-field halves at (35, 0, 68, 113) and (35, 226, 68, 339) in a
                    # 339 px structure - a 12 x 16 box round them was `Insane {graphics}` on every
                    # term (t175, 2026-10-22)
                    (h, wl), (h2, wr) = self._pair_box(left), self._pair_box(right)
                    h = max(h, h2)
                left.find("bounds").text = lvheap.fmt_bounds((y, 0, y + h, wl))
                right.find("bounds").text = lvheap.fmt_bounds((y, r - l - wr, y + h, r - l))
                y += max(h, 12) + 12
            # tunnels below the pairs: inputs down the left border, outputs down the right
            slot = {"in": 0, "out": 0}
            for tdco, d_ in ip.get("tunnels", []):
                y_t = y + 24 * slot[d_]
                slot[d_] += 1
                x = 0 if d_ == "in" else r - l - 9
                tdco.find("termBounds").text = lvheap.fmt_bounds((y_t, x, y_t + 9, x + 9))
            # firstNodeIdx is NOT an index into the node list: LabVIEW wrote 3 for an In Place
            # structure with no pairs and two tunnels, 42 and 69 in NI's examples; written as
            # 1 + 2 x pairs it was 1 there and the VI went "good to bad after compiling". The
            # part's value (3, from an AIXML-generated VI) is kept.
            node.find("termList").set("elements", str(len(node.find("termList"))))
            mspf = node.find("multiSegPipeFlange2Size")
            mspf.set("elements", str(len(mspf)))
        for case, frame_diags, parent in getattr(self, "cases", []):
            t, l, b, r = lvheap.parse_bounds(case.find("bounds").text)
            cr = case.find("contRect")
            if cr is not None:
                it, il, ib, ir = getattr(self, "_cont_insets", {}).get(id(case), (6, 6, 6, 6))
                cr.text = lvheap.fmt_bounds((t + it, l + il, b - ib, r - ir))
            for fd in frame_diags:
                sb = fd.srn.find("bounds")
                if sb is not None:
                    sb.text = lvheap.fmt_bounds((-t, -l, -t, -l))
            event = case.get("class") == "eventStruct"
            lh = getattr(self, "case_label_h", {}).get(case.get("uid"), 0)
            slot = {0: 0, 1: 0}
            w_ = r - l
            for c in case.find("termList"):
                dco = c.find("dco")
                tb = dco.find("termBounds")
                if tb is not None and dco.get("class") in ("eventDynDCO", "eventTimeOut"):
                    # the timeout terminal at the top-left corner, the dynamic-event terminals
                    # at the top of the left and right borders (NI's Radio Buttons.vi)
                    tt, tl, tbb, tr = lvheap.parse_bounds(tb.text)
                    if dco.get("class") == "eventTimeOut":
                        tb.text = lvheap.fmt_bounds((0, 0, tbb - tt, tr - tl))
                    else:
                        out = int(dco.findtext("objFlags") or 0) & 1
                        x = w_ - (tr - tl) if out else 0
                        tb.text = lvheap.fmt_bounds((20, x, 20 + tbb - tt, x + tr - tl))
                    continue
                if tb is None or dco.get("class") == "caseSel":
                    continue
                out = int(dco.findtext("objFlags") or 0) & 1
                tt, tl, tbb, tr = lvheap.parse_bounds(tb.text)
                y = (45 if event else 30) + lh + 24 * slot[out]
                slot[out] += 1
                x = (r - l) - (tr - tl) if out else 0
                tb.text = lvheap.fmt_bounds((y, x, y + (tbb - tt), x + (tr - tl)))
            # a stacked sequence's LOCALS: down the right border below the output tunnels (LabVIEW's
            # own sat on a border too, Serial Port Break.vi)
            for loc in (case.find("seqLocDCOList") if case.find("seqLocDCOList") is not None else []):
                tb = loc.find("termBounds")
                if tb is None:
                    continue
                tt, tl, tbb, tr = lvheap.parse_bounds(tb.text)
                y = 30 + lh + 24 * slot[1]
                slot[1] += 1
                tb.text = lvheap.fmt_bounds((y, w_ - (tr - tl), y + (tbb - tt), w_))
            # The selector terminal keeps the donor's coordinates otherwise - y 230 in a donor
            # 273 px tall - and outside a smaller case LabVIEW logs it insane ({graphics} 0x80).
            # It goes on the left edge below the input tunnels.
            sel = next((c for c in case.find("termList") if c.find("dco").get("class") == "caseSel"), None)
            stb = sel.find("dco/termBounds") if sel is not None else None   # a disable has none
            if stb is not None:
                tt, tl, tbb, tr = lvheap.parse_bounds(stb.text)
                y = 30 + lh + 24 * slot[0] + 6
                stb.text = lvheap.fmt_bounds((y, 0, y + (tbb - tt), tr - tl))
        for loop, inner, parent in self.loops:
            for c in loop.find("termList"):
                if c.find("dco") is not None and c.find("dco").get("class") == "lpTunConditionDCO":
                    loop.find("termList").remove(c)
                    loop.find("termList").append(c)    # out of the border slots below
            t, l, b, r = lvheap.parse_bounds(loop.find("bounds").text)
            cr = loop.find("contRect")
            # The diagram rect inside the border, as LabVIEW writes it per class (measured on
            # NI's labelled loops, 8 For and 63 While): a For Loop's border is ONE pixel on top
            # and left with its page stack bottom-right, a While Loop's six all round. Written
            # 6 for a For Loop, its subdiagram label - which sits on the contRect - floated
            # 5 px inside the frame instead of filling its top edge.
            ins = (1, 1, 5, 5) if loop.get("class") == "forLoop" else (6, 6, 6, 6)
            if cr is not None:
                cr.text = lvheap.fmt_bounds((t + ins[0], l + ins[1], b - ins[2], r - ins[3]))
            sb = inner.srn.find("bounds")
            if sb is not None:
                sb.text = lvheap.fmt_bounds((-t, -l, -t, -l))
            # Border terminals must not OVERLAP: measured, a shift register placed on the
            # donor's y of the counter `i` gave a broken VI exactly when `i` was wired (t26),
            # while either alone worked. So `i` and the stop terminal go to the bottom corners
            # and every border terminal gets its own slot - inputs down the left edge, outputs
            # down the right.
            h, w = b - t, r - l
            lh = inner.sublabel["h"] if inner.sublabel else 0
            for dco, x in ((loop.find("loopIndexDCO"), 11), (loop.find("loopTestDCO"), w - 27)):
                if dco is None:
                    continue
                tb = dco.find("termBounds")
                if tb is not None:
                    tb.text = lvheap.fmt_bounds((h - 26, x, h - 10, x + 16))
            # A For Loop's N sits in the top-left corner - BELOW a subdiagram label, overlapping
            # its last pixel row: measured on 22 of 25 labelled NI loops, N's top is the label's
            # bottom - 1 (label 1..18 -> N 17..33); left where it is, N covers the label.
            for c in loop.find("termList") if lh else ():
                if c.find("dco") is not None and c.find("dco").get("class") == "lMax":
                    tb = c.find("dco/termBounds")
                    ny = ins[0] + lh - 1         # the label starts at the contRect
                    if tb is not None:
                        tb.text = lvheap.fmt_bounds((ny, 0, ny + 16, 16))
            # a parallel loop's P terminal sits right below N, as LabVIEW draws it; the input
            # tunnels then start one slot lower
            n_tb = next((c.find("dco/termBounds") for c in loop.find("termList")
                         if c.find("dco") is not None and c.find("dco").get("class") == "lMax"), None)
            par = [c for c in loop.find("termList")
                   if c.find("dco") is not None and c.find("dco").get("class") == "parForWorkers"]
            for c in par:
                nb = lvheap.parse_bounds(n_tb.text)[2] if n_tb is not None else 34 - 1
                c.find("dco/termBounds").text = lvheap.fmt_bounds((nb + 1, 0, nb + 17, 16))
            slot = {0: (1 if loop.find("loopLimitDCO") is not None else 0) + len(par), 1: 0}
            for c in loop.find("termList"):
                tb = c.find("dco/termBounds")
                if tb is None or c.find("dco").get("class") in ("lMax", "lpTunConditionDCO", "parForWorkers"):
                    continue
                out = int(c.find("dco").findtext("objFlags") or 0) & 1
                tt, tl, tbb, tr = lvheap.parse_bounds(tb.text)
                y = 20 + lh + 24 * slot[out]
                slot[out] += 1
                x = w - (tr - tl) if out else 0
                tb.text = lvheap.fmt_bounds((y, x, y + (tbb - tt), x + (tr - tl)))
                for tdco, cdco in getattr(self, "cond_tunnels", []):
                    if tdco is c.find("dco"):
                        # the condition sits right below its tunnel, as LabVIEW draws it
                        cdco.find("termBounds").text = lvheap.fmt_bounds((y + (tbb - tt), x, y + (tbb - tt) + 9, x + (tr - tl)))
        self.place_sublabels()

    # ---- subdiagram labels -----------------------------------------------------------------
    # A structure's SUBDIAGRAM LABEL (right-click > Visible Items > Subdiagram Label) is AIXML's
    # `label=` on the element that holds the subdiagram - a While/For Loop, an In Place Element
    # Structure or a one-frame Flat Sequence on its <Structure>, a Case or Event frame on its
    # <CaseFrame>, a Flat Sequence or Disable frame on its <Diagram> - as NI's exporter writes it
    # and NI's converter reads it (2026-10-12). In the heap it is a `label` (partID 8024) LAST in
    # that diagram's zPlaneList, at the content rectangle's top-left and as wide as it: pale
    # yellow, and on a While Loop grey with white bold text, as LabVIEW draws both (NI's examples
    # and LabVIEW's own Visible Items alike). LabVIEW wraps the text inside that width and does
    # not grow the box, so the composer widens the structure to the longest line (up to
    # SUBLABEL_MAX_W) and gives the box one line per wrapped line - NI's converter does neither
    # and clips the text.
    SUBLABEL_FLAGS, SUBLABEL_PART, SUBLABEL_MODE = "1048914", "8024", "82980"
    SUBLABEL_MAX_W = 600
    SUBLABEL_LINE = 16
    SUBLABEL_TAGS = ("Structure", "CaseFrame", "Diagram")

    def collect_sublabels(self, elements):
        for el in elements:
            if el.get("label") is None or el.tag not in self.SUBLABEL_TAGS:
                continue
            d = self.diagrams.get(el.get("uid"))
            if d is None:
                raise Unsupported("label= on %s %s: a subdiagram label belongs to a subdiagram - write it "
                                  "on each <CaseFrame> of a Case or Event Structure and on each <Diagram> "
                                  "of a Flat Sequence or Disable Structure" % (el.tag, el.get("uid")))
            grey = el.tag == "Structure" and el.get("_name") == "While Loop"
            # a frame of a structure with a SELECTOR on its top border keeps its text below it:
            # LabVIEW makes the box taller and scrolls the text down by `view` - 8 px under a
            # Case or Disable selector, 10 under an Event Structure's (its own labels, 2026-10-12)
            owner = self._by_uid.get(el.get("uid_parent"))
            offset = 0
            if el.tag == "CaseFrame":
                offset = 10 if owner is not None and owner.get("_name") == "Event Structure" else 8
            elif el.tag == "Diagram" and owner is not None and owner.tag == "Node":
                offset = 8
            d.sublabel = {"text": unescape(el.get("label")).replace("\r\n", "\n").replace("\r", "\n"),
                          "grey": grey, "h": 0, "offset": offset}

    def _sublabel_box(self, d):
        """(height, width) a diagram's subdiagram label needs, (0, 0) without one. A line wider than
        SUBLABEL_MAX_W counts as the lines LabVIEW wraps it into."""
        sl = d.sublabel
        if sl is None:
            return 0, 0
        scale = 1.15 if sl["grey"] else 1.0      # the While Loop's label is bold
        widths = [text_width(line) * scale + 10 for line in sl["text"].split("\n")]
        n = sum(max(1, -(-int(w) // self.SUBLABEL_MAX_W)) for w in widths)
        sl["h"] = self.SUBLABEL_LINE * n + 1 + sl["offset"]
        return sl["h"], int(min(max(widths), self.SUBLABEL_MAX_W))

    def _ftab_fontid(self, name, style):
        """The fontid of FTAB's font `name` ("0" application, "2" dialog) in `style` (Prop4: 32768
        plain, 1000 bold): a fontRun counts from the first named font, past the section's Prop3
        leading entries - LabVIEW rewrites the table on save and every fontid with it."""
        sec = self.main.find("FTAB/Section")
        fonts = [f for f in sec if f.tag == "Font"]
        lead = int(sec.get("Prop3") or 0)
        for i, f in enumerate(fonts):
            if i >= lead and f.findtext("Name") == name and f.get("Prop4") == style:
                return i - lead
        plain = next(f for f in fonts[lead:] if f.get("Prop4") == "32768")
        new = copy.deepcopy(plain)
        new.find("Name").text = name
        if style == "1000":
            new.set("Prop4", "1000")
            new.set("Prop7", "216")
            new.set("Prop8", "207")
        sec.append(new)
        return len(fonts) - lead

    def place_sublabels(self):
        """Write each subdiagram label once every structure has its final bounds and contRect."""
        owners = [(inner, loop, loop) for loop, inner, _ in self.loops]
        owners += [(fd, case, case) for case, fds, _ in getattr(self, "cases", []) for fd in fds]
        owners += [(ip["diag"], ip["node"], ip["node"]) for ip in getattr(self, "inplaces", [])]
        owners += [(fd, fr, fr) for _, frames, _ in getattr(self, "seqs", []) for fr, fd, _ in frames]
        for d, b_el, c_el in owners:
            sl = d.sublabel
            if sl is None or c_el.find("contRect") is None:
                continue
            bt, bl, _, _ = lvheap.parse_bounds(b_el.find("bounds").text)
            ct, cl, _, cr = lvheap.parse_bounds(c_el.find("contRect").text)
            lab = ET.Element("SL__arrayElement", {"class": "label", "uid": str(self.alloc())})
            ET.SubElement(lab, "objFlags").text = self.SUBLABEL_FLAGS
            ET.SubElement(lab, "partID").text = self.SUBLABEL_PART
            ET.SubElement(lab, "howGrow").text = "4096"
            ET.SubElement(lab, "bounds").text = lvheap.fmt_bounds((ct - bt, cl - bl, ct - bt + sl["h"], cr - bl))
            img = ET.SubElement(lab, "image", {"class": "Image"})
            ET.SubElement(img, "ImageResID").text = "-619"
            if sl["grey"]:
                ET.SubElement(lab, "fgColor").text = "007F7F7F"
            ET.SubElement(lab, "bgColor").text = "007F7F7F" if sl["grey"] else self.LABEL_COLOUR
            rec = ET.SubElement(lab, "textRec", {"class": "textHair"})
            ET.SubElement(rec, "mode").text = self.SUBLABEL_MODE
            ET.SubElement(rec, "text").text = '"%s"' % lv_text(sl["text"])     # pylabview escapes nothing
            if sl["offset"]:
                ET.SubElement(rec, "view").text = "(%d, 0, 0, 0)" % sl["offset"]
            ET.SubElement(rec, "bgColor").text = "01000000"
            fr = ET.SubElement(rec, "fr", {"elements": "1"})
            run = ET.SubElement(fr, "SL__arrayElement", {"class": "fontRun"})
            if sl["grey"]:
                ET.SubElement(run, "fontid").text = str(self._ftab_fontid("0", "1000"))
                ET.SubElement(run, "fontcolor").text = "00FFFFFF"
            else:
                ET.SubElement(run, "fontid").text = str(self._ftab_fontid("2", "32768"))
            d.z.append(lab)                      # LabVIEW keeps it LAST in the z list
            d.z.set("elements", str(len(d.z)))

    def _size_structures(self, lv, sizes, frame_dims):
        """One round of sizing every structure around its placed contents (layout())."""
        # A SUBDIAGRAM LABEL takes the top of its diagram (lh px) and widens its structure to its
        # text (lw px): the contents and the border terminals start below it.
        for loop, inner, parent in reversed(self.loops):
            lh, lw = self._sublabel_box(inner)
            w, h = self._place(inner, lv, sizes, 30 + lh, 40)
            side = {0: 0, 1: 0}
            for c in loop.find("termList"):
                side[int(c.find("dco").findtext("objFlags") or 0) & 1] += 1
            border = 20 + lh + 24 * max(side.values()) + 40     # room for the stacked terminals
            sizes[loop.get("uid")] = (max(h + 40, border, 120), max(w + 40, 200, lw + 12))
        for case, frame_diags, parent in reversed(getattr(self, "cases", [])):
            boxes = [self._sublabel_box(fd) for fd in frame_diags]
            lh, lw = max(b[0] for b in boxes), max(b[1] for b in boxes)
            self.case_label_h = getattr(self, "case_label_h", {})
            self.case_label_h[case.get("uid")] = lh
            dims = [self._place(fd, lv, sizes, 30 + lh, 30) for fd in frame_diags]
            w = max(x for x, _ in dims)
            h = max(y for _, y in dims)
            n = max(1, len(case.find("tunnelList")) + len(case.find("seqLocDCOList") if case.find("seqLocDCOList") is not None else []))
            # room for every tunnel slot plus the selector terminal below them
            sizes[case.get("uid")] = (max(h + 40, 30 + lh + 24 * (n + 1) + 30, 120), max(w + 40, 200, lw + 12))
        for ip in reversed(getattr(self, "inplaces", [])):
            lh, lw = self._sublabel_box(ip["diag"])
            # the border pairs' real boxes: an array or cluster half is wider and taller than an
            # in/out element's 12 x 16, so the contents start right of the widest left half and
            # the structure is tall enough for every pair (t175, 2026-10-22)
            boxes = [(12, 16, 16) if lft.get("class") == "decomposeMatchNode" else
                     (max(self._pair_box(lft)[0], self._pair_box(rgt)[0]), self._pair_box(lft)[1], self._pair_box(rgt)[1])
                     for lft, rgt in ip["pairs"]]
            left0 = max([30] + [wl + 14 for _, wl, _ in boxes])
            w, h = self._place(ip["diag"], lv, sizes, 30 + lh, left0)
            n_t = {d_: sum(1 for _, x in ip.get("tunnels", []) if x == d_) for d_ in ("in", "out")}
            pairs_h = sum(bh + 12 for bh, _, _ in boxes)
            right_w = max([16] + [wr for _, _, wr in boxes])
            sizes[ip["node"].get("uid")] = (max(h + 40, 23 + lh + pairs_h + 24 * max(1, max(n_t.values())) + 20, 90),
                                           max(w + 40 + right_w - 16, 100, lw + 8))
        for seq, frames, parent in reversed(getattr(self, "seqs", [])):
            dims = []
            for fr, fd, _ in frames:
                lh, lw = self._sublabel_box(fd)
                w, h = self._place(fd, lv, sizes, 30 + lh, 30)
                n_in = sum(1 for t in fr.find("termList") if not int(t.find("dco").findtext("objFlags") or 0) & 1)
                n_out = len(fr.find("termList")) - n_in
                dims.append((max(h + 40, 30 + lh + 24 * max(n_in, n_out, 1) + 20, 90), max(w + 40, 112, lw + 12)))
            H = max(d[0] for d in dims)
            W = sum(d[1] for d in dims) - 5 * (len(dims) - 1)   # neighbours share 5 px of border
            sizes[seq.get("uid")] = (H, W)
            frame_dims[id(seq)] = dims

    COLUMN_GAP = 60
    DATA_NODE_LEFT = 8
    ROW_MAX = 30000       # px a diagram's row may reach before its columns wrap below
    COLUMN_MAX = 860      # px a column of one level may grow before it wraps

    def _place(self, diag, lv, sizes, top0, left0):
        # Columns by dependency level, each as wide as its widest object - a fixed 160 px put
        # what follows a wide loop INSIDE the loop's width, and its wires ran backwards (the
        # generic table LabVIEW repaired). Only the levels this diagram holds get a column.
        items = []
        notes = [obj for obj, el in diag.placed if el.tag == "FreeLabel"]
        for obj, el in diag.placed:
            if el.tag == "FreeLabel":
                continue
            if el.tag == "Structure":
                h, w = sizes.get(obj.get("uid"), (120, 200))
            else:
                h, w = lvheap.size_of(obj)
            items.append((obj, el, lv(el.get("uid")), h, w))
        # A LEVEL TALLER THAN COLUMN_MAX WRAPS into a further column of its own: nothing in one
        # level feeds anything else in it, so its objects may stand side by side and every wire
        # still runs forward. A test VI asserting eleven values stacked 22 constants in one column
        # and came out 1598 px tall with 604 px of width (the ATM build, 2026-10-11).
        # AN EVENT DATA NODE sits on its frame's left border, 8 px in from the structure's edge,
        # at the top - where LabVIEW keeps it and NI's converter writes it. In the first column at
        # 30 px it floated in the frame, and LabVIEW kept it there through every move (LayoutCheck,
        # 2026-10-16); the frame's code starts right of it
        edn = [it for it in items if it[1].tag == "Node" and unescape(it[1].get("_name") or "") == "Event Data Node"]
        y_edn, right_edn = top0, 0
        for obj, el, _, h, w in edn:
            place_obj(obj, y_edn, self.DATA_NODE_LEFT)
            y_edn += h + 10
            right_edn = max(right_edn, self.DATA_NODE_LEFT + w)
        if edn:
            items = [it for it in items if it not in edn]
            left0 = max(left0, right_edn + self.COLUMN_GAP // 2)
        by_level = {}
        for it in items:
            by_level.setdefault(it[2], []).append(it)
        x, right, bottom = left0, right_edn, (y_edn - 10 if edn else 0)
        for L in sorted(by_level):
            cols, col, y = [], [], 0
            for it in by_level[L]:
                if col and y + it[3] > self.COLUMN_MAX:
                    cols.append(col)
                    col, y = [], 0
                col.append((it, y))
                y += max(it[3], 32) + 30
            cols.append(col)
            for col in cols:
                # A ROW WIDER THAN ROW_MAX WRAPS into a band below: a bounds coordinate is a
                # signed 16-bit number in the heap, and lvbd_layout_apply - ten passes, each a
                # loop in a column of its own because each waits for the one before - reached
                # 34 254 px and failed to compose, "int too big to convert" (2026-10-16)
                cw = max(it[4] for it, _ in col)
                if x + cw > self.ROW_MAX and x > left0:
                    x, top0 = left0, bottom + self.COLUMN_GAP
                for (obj, el, _, h, w), dy in col:
                    yy = top0 + dy
                    if el.tag == "Structure":
                        obj.find("bounds").text = lvheap.fmt_bounds((yy, x, yy + h, x + w))
                    else:
                        place_obj(obj, yy, x)
                    right, bottom = max(right, x + w), max(bottom, yy + h)
                x += max(it[4] for it, _ in col) + self.COLUMN_GAP
        y = (bottom + 20) if items or edn else top0
        for obj in notes:
            h, w = lvheap.size_of(obj)
            place_obj(obj, y, left0)
            y += h + 10
            right, bottom = max(right, left0 + w), max(bottom, y - 10)
        return right, bottom

    # a diagram comment as LabVIEW's own free labels are written (State Machine Fundamentals.vi):
    # class label, the yellow comment colour, a textHair record holding the quoted text
    LABEL_FLAGS, LABEL_MODE, LABEL_COLOUR = "1114114", "8471556", "00FFFFD7"

    def add_label(self, el):
        """A <FreeLabel> as a free label in the diagram it names - placed by the layout BELOW
        what that diagram holds, so a loop or case frame grows around its own comment. Sized
        from the text (6 px a character, 16 a line): LabVIEW does not grow a label box, and a
        box too small for its caption is clipped in silence."""
        text = unescape(el.get("comment") or "")
        if not text.strip():
            return
        diag = self.diag_of(el)
        lines = text.split("\n")
        h = 16 * len(lines) + 2
        w = 6 * max(len(l) for l in lines) + 10
        lab = ET.Element("SL__arrayElement", {"class": "label", "uid": str(self.alloc())})
        ET.SubElement(lab, "objFlags").text = self.LABEL_FLAGS
        ET.SubElement(lab, "howGrow").text = "240"
        ET.SubElement(lab, "bounds").text = lvheap.fmt_bounds((0, 0, h, w))
        img = ET.SubElement(lab, "image", {"class": "Image"})
        ET.SubElement(img, "ImageResID").text = "-619"
        ET.SubElement(lab, "bgColor").text = self.LABEL_COLOUR
        rec = ET.SubElement(lab, "textRec", {"class": "textHair"})
        ET.SubElement(rec, "mode").text = self.LABEL_MODE
        ET.SubElement(rec, "text").text = '"%s"' % lv_text(text)
        ET.SubElement(rec, "bgColor").text = self.LABEL_COLOUR
        diag.z.insert(0, lab)                   # z-order runs newest first
        diag.placed.append((lab, el))

    def use_default_pane(self, pattern):
        """The pattern a NEW VI gets: the DefaultConPane of the LabVIEW in use, else LabVIEW's own
        4815 - what NI's converter and LabVIEW's File>New give it. The skeleton's 4833 only came
        from the station the parts were cut on; with no such INI key, `lvai_connector_pane` said
        4815 and the composer wrote 4833, so a pane authored by the tool's numbers came back with
        three violations (LabVIEW 2020, 2026-11-03). A pane the document names (<?lvmcp pane?>)
        still wins, and so does a conIdx past this pattern's slots."""
        if pattern not in self.pane_codes:
            self.report.append("WARNING: default connector pane %d is not a known pattern - kept %d"
                               % (pattern, self.con_id))
            return
        self.con_id = pattern
        self.fp.find("root/conPane/conId").text = str(pattern)

    def connector_pane(self):
        top = max([con for con, _, _, _ in self.pane_terms] or [-1])
        if top >= self.pane_codes.get(self.con_id, (0x108, 16))[1]:
            # a conIdx past the default pattern's slots: NI's converter then picks a larger
            # pattern by itself (4834, 20 slots, for conIdx up to 19 - CLAUDE.md); the same
            # family up to 4835's 28, refused beyond. Indexed past the list it was an IndexError.
            # 4833 first: under a 4815 default (no DefaultConPane) a document authored against
            # 4833 - every helper, error out at 15 - keeps the pane it always had. What NI's
            # converter picks there is not measured.
            bigger = [p for p in (4833, 4834, 4835) if self.pane_codes.get(p, (0, 0))[1] > top]
            if not bigger:
                raise Unsupported("conIdx %d needs a connector pane of more than 28 terminals" % top)
            self.con_id = bigger[0]
            self.fp.find("root/conPane/conId").text = str(self.con_id)
        code, slots = self.pane_codes.get(self.con_id, (0x108, 16))
        void = 0
        for func_flags, idx in ((0x200, 0), (0x0, 1)):
            f = ET.Element("TypeDesc", {"Type": "Function", "FuncFlags": "0x%X" % func_flags,
                                        "Pattern": "0x%X" % code, "HasThrall": "0", "Format": "inline"})
            children = [(void, 0)] * slots
            for con, tree, is_ind, need in self.pane_terms:
                # a DYNAMIC DISPATCH terminal is 0x9000 on NI's class members (dispatch 0x8000 and
                # required); written 0 it was "Only VIs owned by a LabVIEW class may use dynamic
                # terminals" / "dynamic outputs without a dynamic input" (MGI's Path Selector)
                flags = {"required": 0x1000, "recommended": 0x0800, "dynamic": 0x9000}.get(need, 0)
                if is_ind:
                    flags |= 0x0100
                if con in self.pane_flags_given:
                    # the reader's own reading of the slot, after </VI>: dispatch and an
                    # output's in-place partner (0x0400 | partner slot), which AIXML lacks
                    flags = self.pane_flags_given[con]
                children[con] = (self.types.register(tree), flags)
            for fid, flags in children:
                ET.SubElement(f, "TypeDesc", {"TypeID": str(fid), "Flags": "0x%04X" % flags})
            self.types.toplevel[idx] = self.types.add_flat(f)

    # ---- the whole thing -----------------------------------------------------------------
    def flatten(self, parent_el):
        """Every element below parent_el, structures' children included. A Condition is
        tagged with its loop's uid; a Left/Right inside a ShiftReg is refused for now."""
        out = []
        for el in parent_el:
            if not isinstance(el.tag, str):
                continue
            if el.tag in ("Structure", "CaseFrame", "Diagram") or                     (el.tag == "Node" and any(isinstance(c.tag, str) and c.tag == "Diagram" for c in el)):
                out.append(el)
                for c in self.flatten(el):
                    if c.tag == "Condition" and not c.get("_loop"):
                        # the INNERMOST structure is the loop; every enclosing one used to
                        # overwrite it, and a While Loop inside a Case Structure lost its stop
                        # terminal's wire (seven of NI's VIs: KeyError ('<case uid>', 'stop'))
                        c.set("_loop", el.get("uid"))
                    out.append(c)
            elif el.tag == "ShiftReg":
                out.append(el)
                for side in el:
                    if isinstance(side.tag, str) and side.tag in ("Left", "Right"):
                        side.set("_sr", el.get("uid"))
                        out.append(side)
            else:
                out.append(el)
        return out

    # the terminals LabVIEW hands every XControl method; the others are the method's own
    XCTL_METHOD_TERMS = ("Display State In", "Display State Out", "Container State",
                         "error in", "error in (no error)", "error out")

    def _write_vims(self, m, out_dir, base):
        """An XControl METHOD's signature, the VIMS block only a Method VI carries - without it
        LabVIEW refuses the file, "Resource not found" (the XControl sweep, 2026-10-22). Read off
        the six methods of the installation: u16 the return value's conIdx (FFFF none), u16 0,
        u16 the number of parameters, then per parameter u16 its conIdx and u16 FFFF. NI's
        Convert C to F.vi: 0001 0000 0001 000A FFFF - `Degrees Fahrenheit` at 1 returned,
        `Degrees Celsius` at 10 the parameter; Export Image.vi's five parameters ascend by conIdx
        (one method, Sort.vi, lists 7 before 5 - an order the pane does not carry)."""
        own = [(con, is_ind) for con, tree, is_ind, _ in self.pane_terms
               if (tree.get("Label") or "") not in self.XCTL_METHOD_TERMS]
        outs = sorted(c for c, ind in own if ind)
        ret = outs[0] if len(outs) == 1 else 0xFFFF
        params = sorted(c for c, ind in own if not ind or (ind and len(outs) > 1))
        data = struct.pack(">HHH", ret, 0, len(params)) + b"".join(struct.pack(">HH", c, 0xFFFF) for c in params)
        fname = base + "_VIMS.bin"
        with open(os.path.join(out_dir, fname), "wb") as f:
            f.write(data)
        vims = ET.Element("VIMS")
        ET.SubElement(vims, "Section", {"Index": "0", "Format": "bin", "File": fname})
        rtsg = m.find("RTSG")
        m.insert(list(m).index(rtsg) + 1 if rtsg is not None else 1, vims)

    def _xctl_role(self, xctl, member):
        """Facade, Method or Standard: the instrument type LabVIEW gives `member` of `xctl`, from
        the item the .xctl lists it under - an Ability VI named Facade, a Method VI, anything else."""
        if self.resolver is None:
            self.resolver = resolve.Resolver()
        for owner in self.resolver._owner_files(xctl, self.search_dirs):
            try:
                item = self.resolver.member_item(owner, member)
            except (OSError, ET.ParseError):
                item = None
            if item is None:
                continue
            if item.get("Type") == "Method VI":
                return "Method"
            names = [p.text for p in item.findall("Property") if p.get("Name") == "NI.XItem.Name"]
            return "Facade" if item.get("Type") == "Ability VI" and "Facade" in names else "Standard"
        return "Facade" if "facade" in member.lower() else "Standard"

    def _inline_xnodes(self, vi, tail):
        """Put the code an XNODE generated in the place of its Call: vi2aixml.py writes it after
        </VI> as a one-frame Flat Sequence (`<?lvmcp xnodeinline?>`), each tunnel naming the Call
        terminal it stands for (`xterm`). An input tunnel takes the net the Call's terminal takes,
        an output tunnel becomes the source of the net the Call's terminal fed - so every wire
        outside stays as the document wrote it. The xNode itself cannot be composed (it was broken
        without its image and killed LabVIEW with it), and its generated code runs the same: NI's
        Check Color Table Size.vi, three Error Rings set to error 1, answered exactly as the
        original for five inputs (palette sweep, 2026-11-19). Skipped under AIXML2VI_TRY_XNODE=1,
        which composes the xNode itself."""
        if os.environ.get("AIXML2VI_TRY_XNODE") == "1":
            return
        frames = {m.group(1): html.unescape(m.group(2)) for m in re.finditer(
            r'<\?lvmcp\s+xnodeinline\s+uid="([^"]*)"\s+frame="([^"]*)"\s*\?>', tail)}
        if not frames:
            return
        parent = {c: p for p in vi.iter() for c in p}
        for call in [e for e in vi.iter("Call") if e.get("uid") in frames]:
            frame = ET.fromstring(frames[call.get("uid")])
            ins, outs = dict(pairs(call.get("inputs"))), dict(pairs(call.get("outputs")))
            for tun in frame.findall("Tunnel"):
                term = unescape(tun.attrib.pop("xterm", "") or "")
                if (tun.get("_id") or "").startswith("Out"):
                    net = next((n for t, n in outs.items() if unescape(t) == term), "")
                    tun.set("outputs", "value:%s" % net)
                else:
                    net = next((n for t, n in ins.items() if unescape(t) == term), "")
                    tun.set("inputs", "value:%s" % net)
            frame.set("uid_parent", call.get("uid_parent") or "root")
            p = parent[call]
            p.insert(list(p).index(call), frame)
            p.remove(call)
            self.report.append("XNode %s (uid %s) composed as the code it generated" % (call.get("target"), call.get("uid")))

    def compose(self, aixml_path):
        vi = ET.parse(aixml_path).getroot()
        self.doc = vi
        normalise_property_access(vi)
        refuse_bad_tunnel_ids(vi)
        self.vi_name = unescape(vi.get("_name") or "Composed.vi")
        # the reader's connector pane PATTERN, after </VI> where NI's service ignores it: a
        # recomposed subVI keeps the pattern its callers were linked against (vi2aixml.py)
        with open(aixml_path, encoding="utf-8", errors="replace") as f:
            tail = f.read().rsplit("</VI>", 1)
        refuse_lossy_reader_export(tail[0])
        refuse_newer_than_target(vi, self.target_major)
        mp = re.search(r'<\?lvmcp\s+pane="(\d+)"\s*\?>', tail[1]) if len(tail) == 2 else None
        # and the class of each ref{UDClassInst}, per element, in its type's order
        self.pane_flags_given = {}
        # the terminals the reader read as dynamic dispatch (fPDCO objFlags 0x1000)
        self.dynamic_terms = set()
        md = re.search(r'<\?lvmcp\s+dynamic\s+uids="([^"]*)"\s*\?>', tail[1]) if len(tail) == 2 else None
        if md:
            self.dynamic_terms = {u for u in md.group(1).split(",") if u}
        mf = re.search(r'<\?lvmcp\s+paneflags="([^"]*)"\s*\?>', tail[1]) if len(tail) == 2 else None
        for item in (mf.group(1).split(",") if mf else []):
            k, _, v = item.partition(":")
            if k.strip().isdigit() and v:
                self.pane_flags_given[int(k)] = int(v, 16)
        # the reader's EXECUTION settings (reentrancy, priority, subroutine) - AIXML has none
        self.exec_given = {}
        me = re.search(r'<\?lvmcp\s+exec\s+([^?]*)\?>', tail[1]) if len(tail) == 2 else None
        if me:
            self.exec_given = dict(re.findall(r'(\w+)="([^"]*)"', me.group(1)))
        # the front panel WINDOW BEHAVIOR (`<?lvmcp window behavior="modal"?>`) - AIXML has none
        # and the panel WINDOW's place, size and scroll bars in the same trailer (left= top= width=
        # height= scrollBars=, VI Server's Panel Bounds; set_panel_window)
        self.window_behavior, self.window_geometry = None, {}
        for mw in re.finditer(r'<\?lvmcp\s+window\s+([^?]*)\?>', tail[1] if len(tail) == 2 else ""):
            body = mw.group(1)
            attrs = dict(re.findall(r'(\w+)="([^"]*)"', body))
            if re.sub(r'\w+="[^"]*"', "", body).strip():
                raise Unsupported("<?lvmcp window %s?>: write every setting as key=\"value\"" % body.strip())
            wb, geo = parse_window_trailer(attrs)
            self.window_behavior = wb or self.window_behavior
            self.window_geometry.update(geo)
        self._inline_xnodes(vi, tail[1] if len(tail) == 2 else "")
        self.class_names = {}
        for mc in re.finditer(r'<\?lvmcp\s+classes\s+uid="([^"]*)"\s+names="([^"]*)"\s*\?>', tail[1] if len(tail) == 2 else ""):
            self.class_names[mc.group(1)] = html.unescape(mc.group(2)).split("|")
        self.xctl_items = {}
        self.script_types = {}
        self.dyn_given = {}
        self.call_links = {}
        self.xcontrol_given, self.fpclass_given = {}, {}
        for mc in re.finditer(r'<[?]lvmcp\s+xcontrol\s+uid="([^"]*)"\s+xctl="([^"]*)"\s*[?]>', tail[1] if len(tail) == 2 else ""):
            self.xcontrol_given[mc.group(1)] = html.unescape(mc.group(2))
        self.subpanels_given = [(html.unescape(m.group(1)), m.group(2)) for m in re.finditer(
            r'<[?]lvmcp\s+subpanel\s+name="([^"]*)"\s+bounds="([^"]*)"\s*[?]>', tail[1] if len(tail) == 2 else "")]
        self.listbox_strings, self.fpclass_rsrc = {}, {}
        for mc in re.finditer(r'<[?]lvmcp\s+fpclass\s+uid="([^"]*)"\s+class="([^"]*)"(?:\s+rsrc="([^"]*)")?'
                              r'(?:\s+strings="([^"]*)")?\s*[?]>', tail[1] if len(tail) == 2 else ""):
            self.fpclass_given[mc.group(1)] = mc.group(2)
            if mc.group(3):
                self.fpclass_rsrc[mc.group(1)] = mc.group(3)
            if mc.group(4):
                self.listbox_strings[mc.group(1)] = json.loads(html.unescape(mc.group(4)))
        self.sr_given = {}
        for mc in re.finditer(r'<[?]lvmcp\s+srtype\s+uid="([^"]*)"\s+type="([^"]*)"\s*[?]>', tail[1] if len(tail) == 2 else ""):
            self.sr_given[mc.group(1)] = html.unescape(mc.group(2))
        for mc in re.finditer(r'<[?]lvmcp\s+calllink\s+uid="([^"]*)"\s+tp="([^"]*)"\s+path="([^"]*)"\s*[?]>', tail[1] if len(tail) == 2 else ""):
            self.call_links[mc.group(1)] = (mc.group(2), html.unescape(mc.group(3)).split("|"))
        for mc in re.finditer(r'<[?]lvmcp\s+dynreg\s+uid="([^"]*)"\s+net="([^"]*)"\s*[?]>', tail[1] if len(tail) == 2 else ""):
            self.dyn_given[mc.group(1)] = html.unescape(mc.group(2))
        self.dyn_out_given = {}
        for mc in re.finditer(r'<[?]lvmcp\s+dynout\s+uid="([^"]*)"\s+net="([^"]*)"\s*[?]>', tail[1] if len(tail) == 2 else ""):
            self.dyn_out_given[mc.group(1)] = html.unescape(mc.group(2))
        self._fold_unread_registration_tunnels(vi)
        for mc in re.finditer(r'<\?lvmcp\s+scripttypes\s+uid="([^"]*)"\s+types="([^"]*)"\s*\?>', tail[1] if len(tail) == 2 else ""):
            self.script_types[mc.group(1)] = [(unescape(k), v) for k, _, v in
                                              (x.partition(":") for x in split_top(html.unescape(mc.group(2)).replace("|", ",")))]
        for mc in re.finditer(r'<\?lvmcp\s+xctlrefs\s+uid="([^"]*)"\s+items="([^"]*)"\s*\?>', tail[1] if len(tail) == 2 else ""):
            self.xctl_items[mc.group(1)] = html.unescape(mc.group(2)).split("|")
        # a For Loop's iteration parallelism, which NI's AIXML cannot say (its export drops it):
        # after </VI>, so NI's service ignores it rather than refusing the document
        # a Call Library Function Node's configuration, which AIXML has no attribute for
        self.xnode_given = {}
        for mc in re.finditer(r'<\?lvmcp\s+xnode\s+uid="([^"]*)"\s+node="([^"]*)"\s*\?>', tail[1] if len(tail) == 2 else ""):
            self.xnode_given[mc.group(1)] = html.unescape(mc.group(2))
        self.clfn_given = {}
        for mc in re.finditer(r'<\?lvmcp\s+clfn\s+uid="([^"]*)"\s+node="([^"]*)"\s*\?>', tail[1] if len(tail) == 2 else ""):
            self.clfn_given[mc.group(1)] = html.unescape(mc.group(2))
        self.parallel_loops = {}
        for mc in re.finditer(r'<\?lvmcp\s+parallel\s+uid="([^"]*)"\s+workers="([^"]*)"\s*\?>', tail[1] if len(tail) == 2 else ""):
            self.parallel_loops[mc.group(1)] = mc.group(2)
        if mp and int(mp.group(1)) in self.pane_codes and self.fp.find("root/conPane/conId") is not None:
            self.con_id = int(mp.group(1))
            self.fp.find("root/conPane/conId").text = str(self.con_id)
        # an XControl's FACADE is named as NI's exporter writes a library member,
        # "NISAST Include Paths.xctl:Facade.vi"; it is written as a member of that library (LIBN)
        # with the instrument type Facade, as LabVIEW saves NI's facades, and only there are the
        # XControl events (Data Change, Display State Change, ...) valid (2026-10-11)
        quals = self.vi_name.split(":")
        # ...but NOT every member of an XControl is its facade: NI's own carry instrument type
        # Facade only for the Ability VI the .xctl names Facade, Method for a Method VI, Standard
        # for the rest (Init, the property VIs, subVIs) - all with LIBN. Writing every member as a
        # facade gave Init.vi and the property VIs a facade's window and events (the XControl
        # sweep, 2026-10-22). The role is read from the .xctl; without one, a name holding
        # "Facade" is the facade, as before.
        self.xctl_lib = quals[-2] if len(quals) > 1 and quals[-2].lower().endswith(".xctl") else None
        self.xctl_role = self._xctl_role(self.xctl_lib, quals[-1]) if self.xctl_lib else None
        self.facade_lib = self.xctl_lib if self.xctl_role == "Facade" else None
        # a CLASS member is named as NI's exporter writes one, "MGI Path Selector.lvclass:Get
        # Directory.vi" (a class in a library "Lib.lvlib:X.lvclass:M.vi"); it is written as a
        # member of that class - the file name bare, the class in LIBN, as NI's own - or LabVIEW
        # refuses its dynamic-dispatch terminals ("Only VIs owned by a LabVIEW class may use
        # dynamic terminals", the XControl sweep 2026-10-22)
        # ...and a LIBRARY member ("Lib.lvlib:VI.vi") the same way: written loose, a member that
        # calls a PRIVATE sibling was "cannot access the referenced item in private scope" (81 of
        # 156 broken members in the in-place census, 2026-11-07)
        self.class_member_of = quals[:-1] if len(quals) > 1 and quals[-2].lower().endswith((".lvclass", ".lvlib")) else None
        # ...but a LIBRARY only when its file is in the VI's folder or above: written elsewhere,
        # the member named a library that does not list it there and went broken - 70 VIs that
        # composed loose and ran (full17 -> full18, 2026-11-07)
        if self.class_member_of and quals[-2].lower().endswith(".lvlib") and getattr(self, "caller_file", None):
            if self.resolver is None:
                self.resolver = resolve.Resolver()
            here = os.path.normcase(os.path.dirname(os.path.abspath(self.caller_file)))
            owners = self.resolver._owner_files(quals[-2], self.search_dirs)
            if not any(here == d or here.startswith(d + os.sep)
                       for d in (os.path.normcase(os.path.dirname(os.path.abspath(o))) for o in owners)):
                self.report.append("NOTE: %s is not beside the VI - written as a loose VI" % quals[-2])
                self.class_member_of = None
        self.pane_terms = []
        self.typedef_binds = []
        self.bound_type_ids = set()    # flat ids of typedefs bound in the file (retarget_version)
        self.con_taken = {}
        self.term_label = {}
        self.thread_flat_seq_skips(vi)
        elements = []
        labels = []
        for el in self.flatten(vi):
            if el.tag in ("Control", "Indicator", "Constant", "Node", "Structure", "Tunnel", "Condition",
                          "ShiftReg", "Left", "Right", "CaseFrame", "Call", "FixedConst", "Diagram"):
                elements.append(el)
            elif el.tag == "FreeLabel":
                labels.append(el)
            else:
                raise Unsupported("element <%s> is not composable yet" % el.tag)
        # A uid two elements share AND something names as its uid_parent is ambiguous: this map
        # keeps the LAST twin, so the children went into the later structure in silence (session-7
        # report M9, 2026-11-03 - a new loop reused a later Case Structure's uids and the VI failed
        # elsewhere). lvai_check_aixml calls it duplicateParentUid, an error. A shared uid nothing
        # is nested in harmed nothing here and is renumbered by the C# side's repair; uid="0" asks
        # for no number. None of 526 shipped AIXML documents nor 2169 cached NI exports has one.
        seen, twins = set(), set()
        for e in elements:
            u = e.get("uid")
            if u and u != "0":
                (twins if u in seen else seen).add(u)
        nested_twins = sorted(twins & {e.get("uid_parent") for e in elements + labels})
        if nested_twins:
            raise Unsupported("uid %s is used by more than one element and something is nested "
                              "inside it (a uid_parent names it), so which one is the parent cannot "
                              "be told - give each element its own uid" % ", ".join(nested_twins))
        by_uid = {e.get("uid"): e for e in elements}
        self._by_uid = by_uid
        self._elements = elements
        # structures first, outermost first, so every diagram exists before anything lands in it -
        # a Diagram Disable (a <Node>) in the same pass: a loop inside its frame was refused while
        # the disables came after every structure (the 3D Graph's Facade.vi, 2026-10-23)
        for el in [e for e in elements if e.tag == "Structure" or
                   (e.tag == "Node" and unescape(e.get("_name") or "") in self.DISABLES)]:
            if el.tag == "Node":
                self.add_disable(el)
            elif el.get("_name") == "Case Structure":
                self.add_case(el)
            elif el.get("_name") == "Event Structure":
                self.add_event(el)
            elif el.get("_name") == "Flat Sequence Frame":
                self.add_flatseq(el)
            elif el.get("_name") == "Stacked Sequence Structure":
                self.add_stacked(el)
            elif el.get("_name") == "In Place Element Structure":
                self.add_inplace(el)
            else:
                self.add_loop(el)
        self.collect_sublabels(elements)

        def seq_frame(uid):
            """The flat-sequence frame a tunnel sits on: a <Diagram> of one, or the structure."""
            p = by_uid.get(uid)
            if p is not None and p.tag == "Diagram":
                gp = by_uid.get(p.get("uid_parent"))
                return p if gp is not None and gp.get("_name") == "Flat Sequence Frame" else None
            return p if p is not None and p.get("_name") == "Flat Sequence Frame" else None
        # a case tunnel is written as one outside half on the structure and one inside half
        # per frame, sharing an _id; it is scheduled as one item, by its outside half
        case_halves = {}
        for e in elements:
            if e.tag == "Tunnel":
                p = by_uid.get(e.get("uid_parent"))
                gp = by_uid.get(p.get("uid_parent")) if p is not None else None
                if p is not None and (p.tag == "CaseFrame" or (p.tag == "Diagram" and gp is not None and (
                        gp.tag == "Node" or gp.get("_name") == "Stacked Sequence Structure"))):
                    case_halves.setdefault((p.get("uid_parent"), e.get("_id")), {})[p.get("uid")] = e
        row = {"Control": 0, "Indicator": 0}
        for el in [e for e in elements if e.tag in ("Control", "Indicator")]:
            _CLASS_CTX["names"] = self.class_names.get(el.get("uid")) or self._explicit_class_names(el)
            _XCTL_CTX["items"] = self.xctl_items.get(el.get("uid"), [])
            self.add_fp(el, row[el.tag])
            row[el.tag] += 1
        for name, bounds in getattr(self, "subpanels_given", []):
            self.add_subpanel(name, bounds)
        for el in [e for e in elements if e.tag in ("Constant", "FixedConst")]:
            _CLASS_CTX["names"] = self.class_names.get(el.get("uid"), [])
            _XCTL_CTX["items"] = self.xctl_items.get(el.get("uid"), [])
            self.add_const(el) if el.tag == "Constant" else self.add_fixed(el)
        _CLASS_CTX["names"] = []
        _XCTL_CTX["items"] = []
        # nodes and tunnels in dependency order, so every input type is known when it is placed
        def is_case(uid):
            """A case structure, or a disable structure - tunnels with one inner half per frame."""
            p = by_uid.get(uid)
            return p is not None and ((p.tag == "Structure" and p.get("_name") in ("Case Structure", "Event Structure",
                                                                                 "Stacked Sequence Structure"))
                                      or (p.tag == "Node" and unescape(p.get("_name") or "") in self.DISABLES))
        pending = [e for e in elements if (e.tag in ("Node", "ShiftReg", "Call")
                                           and unescape(e.get("_name") or "") not in self.DISABLES)
                   or (e.tag == "Tunnel" and by_uid.get(e.get("uid_parent")) is not None
                       and (by_uid[e.get("uid_parent")].tag == "Structure" or is_case(e.get("uid_parent"))
                            or seq_frame(e.get("uid_parent")) is not None))]

        # a stacked sequence's LOCALS have no outer element: one synthetic item each, scheduled by
        # the wire its writing frame feeds in
        local_halves = {}
        for (st_uid, tid), hs in case_halves.items():
            if tid and tid.startswith("Local") and by_uid.get(st_uid) is not None \
                    and by_uid[st_uid].get("_name") == "Stacked Sequence Structure":
                writer = next((h for h in hs.values() if any(n for _, n in pairs(h.get("inputs")))), None)
                syn = ET.Element("Tunnel", {"_id": tid, "uid": "_sloc_%s_%s" % (st_uid, tid), "uid_parent": st_uid,
                                            "_sloc": "1", "inputs": writer.get("inputs") if writer is not None else ""})
                local_halves[syn.get("uid")] = hs
                pending.append(syn)

        def inputs_of(e):
            if e.tag == "Node" and unescape(e.get("_name") or "") == "Feedback Node":
                # its next value comes from downstream - only the initializer orders it; with
                # NO initializer the node waits for its next value instead, which 16 of the 19
                # such nodes in NI's exports take from something that does not read the node's
                # own output (a control, a constant, a call) - the rest stay refused
                ins = pairs(e.get("inputs"))
                init = [(k, n) for k, n in ins if k == "initializer"]
                return init if any(n for _, n in init) else [(k, n) for k, n in ins if k == "next value"]
            if e.tag == "Node" and unescape(e.get("_name") or "") == "Event Data Node":
                # a USER EVENT's data cluster is read off the registration wired into the
                # structure, so its node waits until every input tunnel of the structure is typed
                frame = by_uid.get(e.get("uid_parent"))
                st = by_uid.get(frame.get("uid_parent")) if frame is not None else None
                if frame is not None and st is not None and (self._is_user_event_frame(frame) or self._is_dyn_frame(frame)):
                    # ...and the net the reader saw on the dynamic event terminal (`dynreg`)
                    given = getattr(self, "dyn_given", {}).get(st.get("uid"))
                    return [("reg", n) for t in st if isinstance(t.tag, str) and t.tag == "Tunnel"
                            for _, n in pairs(t.get("inputs")) if n] + ([("reg", given)] if given else [])
            if e.tag == "ShiftReg":   # a register's type comes from its initializer
                left = next(c for c in e if isinstance(c.tag, str) and c.tag == "Left")
                init = [(k, n) for k, n in pairs(left.get("inputs")) if n]
                right = next((c for c in e if isinstance(c.tag, str) and c.tag == "Right"), None)
                if not init and right is not None and e.get("uid") not in getattr(self, "sr_given", {}):
                    # ...or, uninitialized and with no hint, from the value given each iteration
                    return [(k, n) for k, n in pairs(right.get("inputs")) if n]
                return pairs(left.get("inputs"))
            if e.tag == "Tunnel" and is_case(e.get("uid_parent")) and e.get("_id", "").startswith("Out"):
                halves = case_halves.get((e.get("uid_parent"), e.get("_id")), {}).values()
                ins = [x for h in halves for x in pairs(h.get("inputs")) if x[1]]
                return ins[:1] if any(n in self.net_type for _, n in ins) else ins
            return pairs(e.get("inputs"))
        while pending:
            # a frame's selector value (selectout) is typed as soon as the selector's wire is
            for case, cel, kind, items, dr, frames_el in getattr(self, "pending_cases", []):
                if cel.get("selectin") in self.net_type:
                    for f in frames_el:
                        if f.get("selectout"):
                            self.net_type[f.get("selectout")] = unlabel(self.net_type[cel.get("selectin")])
            # the registration off the RIGHT dynamic terminal has the type of the one going in
            for o, r in getattr(self, "dyn_out_alias", {}).items():
                if r in self.net_type and o not in self.net_type:
                    self.net_type[o] = self.net_type[r]
            ready = [e for e in pending if all(net in self.net_type or net is None
                                               for _, net in inputs_of(e))]
            if not ready:
                ready = pending[:1]
            for e in ready:
                nm = unescape(e.get("_name") or "")
                if e.tag == "Node" and nm in self.AGG_NODES:
                    self.add_agg_node(e)
                elif e.tag == "Node" and nm in ("Build Waveform", "Get Waveform Components"):
                    self.add_waveform_node(e)
                elif e.tag == "Node" and nm == "Event Data Node":
                    self.add_event_data(e)
                elif e.tag == "Node" and nm == "Event Filter Node":
                    self.add_event_filter(e)
                elif e.tag == "Node" and nm == "Register For Events":
                    self.add_event_reg(e)
                elif e.tag == "Node" and nm == "Local Variable":
                    self.add_local(e)
                elif e.tag == "Node" and nm == "Feedback Node":
                    self.add_feedback(e)
                elif e.tag == "Node" and nm in ("Property Node", "Invoke Node") and \
                        (e.get("type") or "").startswith("{DotNet}"):
                    self.add_dotnet_node(e)
                elif e.tag == "Node" and nm in ("Property Node", "Invoke Node") and \
                        (e.get("type") or "") == "{ActiveX}":
                    self.add_activex_node(e)
                elif e.tag == "Node" and nm in ("Property Node", "Invoke Node") and self._xctl_instance_of(e):
                    self.add_xctl_node(e, *self._xctl_instance_of(e))
                elif e.tag == "Node" and nm == "Property Node" and self._class_prop_type(e) is not None:
                    self.add_class_property_node(e)
                elif e.tag == "Node" and nm == "Property Node":
                    self.add_property_node(e)
                elif e.tag == "Node" and nm == "VI Server Reference":
                    self.add_vi_server_ref(e)
                elif e.tag == "Node" and nm == "Static VI Reference":
                    self.add_static_ref(e)
                elif e.tag == "Node" and nm == "Expression Node":
                    self.add_expr_node(e)
                elif e.tag == "Node" and nm == "Formula Node":
                    self.add_formula_node(e)
                elif e.tag == "Node" and nm == "Call Library Function Node":
                    self.add_clfn(e)
                elif e.tag == "Node" and nm == "MATLAB script":
                    self.add_script_node(e)
                elif e.tag == "Node" and nm in self.SESSION_CALL_NODES:
                    self.add_python_node(e)
                elif e.tag == "Node" and nm == "Constructor Node":
                    self.add_constructor(e)
                elif e.tag == "Node" and nm == "Register Event Callback":
                    self.add_event_callback(e)
                elif e.tag == "Node" and nm == "Decimate 1D Array":
                    self.add_decimate(e)
                elif e.tag == "Node" and nm in ("Call By Reference", "Start Asynchronous Call", "Wait On Asynchronous Call"):
                    self.add_call_by_ref(e)
                elif e.tag == "Node" and nm == "Global Variable":
                    self.add_global(e)
                elif e.tag == "Node" and nm in self.INPLACE_PAIRS:
                    self.add_inplace_node(e)
                elif e.tag == "Node" and nm in self.INPLACE_MULTI:
                    self.add_inplace_multi(e)
                elif e.tag == "Node" and nm == self.INPLACE_DVR:
                    self.add_inplace_dvr(e)
                elif e.tag == "Node" and nm == self.INPLACE_MAP:
                    self.add_inplace_map(e)
                elif e.tag == "Node" and nm == self.INPLACE_SPLIT:
                    self.add_inplace_split(e)
                elif e.tag == "Node" and nm in self.INPLACE_POSITIONAL:
                    self.add_inplace_positional(e)
                elif e.tag == "Node" and nm.startswith("In Place "):
                    raise Unsupported("Node %s: %r is not composable yet" % (e.get("uid"), nm))
                elif e.tag == "Node" and nm == "Call Parent Class Method":
                    self.add_call_parent(e)
                elif e.tag == "Node" and nm == "Invoke Node":
                    self.add_invoke_node(e)
                elif e.tag == "Node" and nm not in self.prim_by_name and self._templates(nm):
                    self.add_template_node(e)
                elif e.tag == "Node":
                    self.add_node(e)
                elif e.tag == "Call":
                    self.add_call(e)
                elif e.tag == "Tunnel" and seq_frame(e.get("uid_parent")) is not None:
                    self.add_seq_tunnel(e, seq_frame(e.get("uid_parent")))
                elif e.tag == "Tunnel" and e.get("_sloc"):
                    self.add_stacked_local(e, local_halves[e.get("uid")])
                elif e.tag == "Tunnel" and is_case(e.get("uid_parent")):
                    self.add_case_tunnel(e, by_uid[e.get("uid_parent")],
                                         case_halves.get((e.get("uid_parent"), e.get("_id")), {}))
                elif e.tag == "Tunnel" and by_uid[e.get("uid_parent")].get("_name") == "In Place Element Structure":
                    self.add_inplace_tunnel(e, by_uid[e.get("uid_parent")])
                elif e.tag == "Tunnel":
                    self.add_tunnel(e, by_uid[e.get("uid_parent")])
                else:
                    self.add_shiftreg(e, by_uid[e.get("uid_parent")])
                pending.remove(e)
        for e in getattr(self, "_synth_event_data", []):
            self.add_event_data(e)
        for e in getattr(self, "_synth_event_filter", []):
            self.add_event_filter(e)
        self.finish_cases()
        self.finish_events()
        self.pair_flat_seq_tunnels()
        nets = self.wire(elements)
        self.check_wiring(elements)
        for el in labels:
            self.add_label(el)
        self.tidy_constants()
        self.layout(nets)
        self.place_case_labels()
        for hidden, slave in getattr(self, "fb_pairs", []):
            slave.find("bounds").text = hidden.find("bounds").text   # one node on the diagram
            # the hidden node's terminals sit in DIAGRAM coordinates (LabVIEW's: termBounds equal
            # to the node's own top-left), so they move with it
            t0, l0 = self.fb_origin[id(hidden)]
            t1, l1 = lvheap.parse_bounds(hidden.find("bounds").text)[:2]
            for t in hidden.find("termList"):
                _shift_bounds(t.find("dco/termBounds"), t1 - t0, l1 - l0)
        self.set_array_anchors()
        self._place_map_documents()
        if os.environ.get("AIXML2VI_GENERIC_WIRES") != "1":
            # REAL wire geometry, now every position is final: each two-ended wire whose ends the
            # heap locates gets the route between their hotpoints, where it used to get the
            # generic table LabVIEW then repaired on load ("Wiring insanity found and fixed") -
            # 90 repairs down to 30 over seven suite VIs, every table LabVIEW kept on its save
            # being one it did not have to repair (validate_routes.py, 2026-10-11). A FAN-OUT is
            # routed as a comb where every end's hotpoint is known exactly (wire_tree.py,
            # parts/hotpoints_exact.json) - 96 repairs down to 28 over 20, and to 12 with each
            # DCO's own <termHotPoint>, In Place pairs and the Feedback Node. Wires whose sink lies
            # LEFT of their source, and fan-outs with an inexact end, keep the generic table.
            routed, left = wire_route.route_heap(
                self.bd, self.hotpoints,
                absolute_owners=[h.get("uid") for h, _ in getattr(self, "fb_pairs", [])])
            self.report.append("wires routed: %d, left generic: %d" % (routed, left))
        self.flat_pair_wires()
        self.bind_typedef_instances()
        self.connector_pane()
        # escaped as NI escapes it (\2C, \3A, \0A, a doubled backslash), like a control's below
        self.description = unescape(vi.get("description") or "")

    def check_wiring(self, elements):
        """Refuse what NI's ValidateAIXML refuses and LabVIEW would load broken: an unwired
        REQUIRED subVI input, and a wire with no coercion into a sink of FIXED type (an
        indicator, a subVI input). The pylabview backend has no NI validation, so these used
        to compose, write a VI and surface only as execState 0. Primitives are not judged -
        they are polymorphic, and the donor's type says nothing about what they accept.

        Only a wire whose SOURCE has an exact type is judged: a Control, a Constant, a subVI
        Call's output. A primitive's output is typed from its donor part, which can be in
        another mode - an Equal? comparing aggregates gives one boolean where its donor gave an
        array of them, and judging that refused six working VIs of the suite and of scripts.

        Only a VALIDATION refuses (--validate), as NI's split is: ValidateAIXML refuses these and
        ConvertAIXMLToVI writes the broken VI, which some routes depend on - a call authored
        with its inputs open to test linking, a method converted unvalidated and repaired
        afterwards. A conversion writes the VI and names each fault in its report (2026-10-30:
        refusing on convert failed PylabviewLlbContainerTests' unwired DAQmx Clear Task.vi)."""
        exact = {net for el in elements if el.tag in ("Control", "Constant", "Call")
                 for _, net in pairs(el.get("outputs")) if net}
        for el in elements:
            if el.tag != "Indicator" or not el.get("type"):
                continue
            ins = pairs(el.get("inputs"))
            if not ins or not ins[0][1]:
                continue
            try:
                want = type_tree(el.get("type"))
            except Exception:
                continue        # a type the check cannot build is not judged
            self.sink_checks.append(("Indicator %r" % unescape(el.get("_name") or ""), ins[0][1], want))
        for what, net, want in self.sink_checks:
            src = self.net_type.get(net) if net in exact else None
            if src is not None and wire_mismatch(src, want):
                self.wiring_faults.append("%s: a %s wire (net %r) cannot feed a %s terminal"
                                          % (what, class_text(wire_class(src)), net,
                                             class_text(wire_class(want))))
        if self.wiring_faults and self.validating:
            raise Unsupported("wiring: " + "; ".join(self.wiring_faults))
        for fault in self.wiring_faults:
            self.report.append("WARNING: wiring: %s - LabVIEW will load this VI broken" % fault)

    def flat_pair_wires(self):
        """The wire joining the two halves of a frame-to-frame tunnel has no length: NI writes its
        table as `01` (VI Execution Properties.vi). Any routed or generic table between the two
        coincident ends was "Wiring insanity found and fixed" on every load (t86: 4 lines)."""
        if not getattr(self, "flat_pairs", None):
            return
        terms = {t.get("uid"): t for t in self.bd.iter("SL__arrayElement") if t.get("class") == "term"}
        for s in self.bd.iter("SL__arrayElement"):
            tl = s.find("termList") if s.get("class") == "signal" else None
            if tl is None or len(tl) != 2:
                continue
            dcos = [terms.get(x.get("uid")) for x in tl]
            dcos = [t.find("dco") if t is not None else None for t in dcos]
            # the OUTER halves only (they carry the full dco); an inner term names its dco by uid,
            # and two inner ones are a pass-through INSIDE a middle frame, a real wire
            if all(d is not None and d.get("class") == "flatSeqTun" for d in dcos):
                s.find("compressedWireTable").text = "01"

    def _map_frame(self, mapo, parent, heap):
        """Where a MAP object sits in the frame that draws it, (v, h): at the top of a diagram its
        own top-left plus every structure's around it (a panel adds none); as a FIELD of a cluster
        its place in that cluster's document - own top-left minus the pane's docBounds plus the
        pane's top-left, the rule a cluster's array field is anchored by (set_array_anchors)."""
        v, h = lvheap.parse_bounds(mapo.findtext("bounds"))[:2]
        e = mapo
        while e in parent:
            e = parent[e]
            if e.get("class") == "stdClust":
                doc = e.find("paneHierarchy/docBounds")
                if doc is None:
                    return None
                dt, dl = lvheap.parse_bounds(doc.text)[:2]
                pt, pl = lvheap.parse_bounds(e.findtext("paneHierarchy/bounds") or "(0, 0, 0, 0)")[:2]
                if heap is self.fp:
                    # ON A PANEL the cluster's docBounds is -(its own place) in LabVIEW's files
                    # (NI's converter: a cluster at (469, 400) carries (-469, -400), its map field
                    # at (-446, -400) has the key/value fields at -(76, 7) = -(23 + 19 + 34, 0 + 4
                    # + 3)). The composer's own panel clusters do not keep that equality, so their
                    # PLACE stands in for it - with their docBounds the rows were not drawn
                    dt, dl = (-x for x in lvheap.parse_bounds(e.findtext("bounds"))[:2])
                return (v - dt + pt, h - dl + pl)
            if e.get("class") in ("indArr",) + COLLECTION_CLASSES:
                return None         # a map inside an array or a map: not measured
            if heap is self.bd and e.find("diagramList") is not None and e.find("bounds") is not None:
                st, sl = lvheap.parse_bounds(e.findtext("bounds"))[:2]
                v, h = v + st, h + sl
        return (v, h)

    def _place_map_documents(self):
        """A MAP's key/value cluster keeps its fields in DOCUMENT coordinates tied to where the
        map sits - the negated absolute place, as a cluster constant's docBounds is: NI's front-
        panel map at (41, 640) with its array at (38, 3) has fields at (-79, -643), its "empty
        map" constant at (342, 708) with the array at (38, 4) has them at (-380, -712). Left at
        the donor's values, LabVIEW drew the key/value row off-screen - an empty white box in the
        constant (issue #140 demo, 2026-11-19). So docBounds, savedSize and the pane's own
        objects move by the negated distance the array moved from the donor's place, and on a
        diagram constant also the pane origin and minPaneSize, which carry the same tie there
        ((-751, -395)); a front-panel map's origin is a plain (-4, -4) and stays. The new place is
        absolute (_map_frame): the map's top-left, the array's, and every structure around on a
        diagram - or, for a map that is a cluster's FIELD, its place in that cluster's document."""
        for heap in (self.bd, self.fp):
            if heap is None:
                continue
            parent = {c: p for p in heap.iter() for c in p}
            for clust in [e for e in heap.iter() if e.get(MAP_DOC_K) is not None]:
                v0, h0, const = (int(x) for x in clust.attrib.pop(MAP_DOC_K).split(","))
                arr = parent.get(clust)
                mapo = parent.get(parent.get(arr)) if arr is not None else None
                if arr is None or mapo is None or mapo.get("class") not in COLLECTION_CLASSES:
                    continue
                frame = self._map_frame(mapo, parent, heap)
                if frame is None:
                    continue
                at, al = lvheap.parse_bounds(arr.findtext("bounds"))[:2]
                v, h = frame[0] + at, frame[1] + al
                dv, dh = -(v - v0), -(h - h0)
                if not (dv or dh):
                    continue
                pane = clust.find("paneHierarchy")
                for o in [pane.find("docBounds"), clust.find("savedSize")] + \
                        [c.find("bounds") for c in (pane.find("zPlaneList") if pane is not None else [])]:
                    if o is not None and o.text:
                        _shift_bounds(o, dv, dh)
                if const and pane is not None:
                    for tag in ("origin", "minPaneSize"):       # (h, v) pairs
                        o = pane.find(tag)
                        if o is not None and o.text:
                            ph, pv = (int(x) for x in o.text.strip("() ").split(",")[:2])
                            o.text = "(%d, %d)" % (ph + dh, pv + dv)

    def set_array_anchors(self):
        """Give every array constant its nRC/oRC anchor now that every position is final (see
        ANCHOR_K): on the diagram, -(absolute top-left + k), the absolute place summing the
        top-left of each structure around it; in a cluster, -(place in the pane's document + k).
        An array inside any other data object (a waveform's) keeps no pair, as before."""
        for heap in (self.bd, self.fp):
            parent = {c: p for p in heap.iter() for c in p}
            self._set_cluster_frames(heap, parent)
            for arr in [e for e in heap.iter() if e.get(ANCHOR_K) is not None]:
                arr.attrib.pop(ANCHOR_K)
                shown = int(arr.attrib.pop(SHOWN_K, "1"))
                if heap is self.fp:
                    continue
                t, l, b, r = lvheap.parse_bounds(arr.findtext("bounds"))
                # k IS THE CENTRE OF THE ARRAY'S FINAL BOUNDS, (w div 2, h div 2). Read off NI's
                # build of one probe with seven array constants, 2026-11-01: top level (83, 11) for
                # 166 x 23, (83, 10) for 166 x 20, (56, 23) for 112 x 46, (64, 23) for 129 x 46; in
                # a cluster (25, 11), (27, 10), (29, 23) - and the older measured (25, 11) of a
                # 51 x 23 field is the same rule. The donor's offset (or index + 23, 11) left the
                # pump station's constants drawn with rows of greyed elements beside them.
                k = ((r - l) // 2, (b - t) // 2)
                k_old = k               # oRC's offset - nRC's, except in a map (below)
                # HOW MANY ELEMENTS LabVIEW DRAWS is nRC - oRC + 1, not the box: a 1D constant
                # sized to six cells with nRC = oRC drew ONE element and five empty cells; with
                # nRC one pixel right of oRC, two; with five, six (rendered 2026-12-04, probe
                # C:\Temp\LVMCP_Tidy). LabVIEW's own Number of Visible Elements write leaves the
                # same pair: oRC at the centre, nRC (shown - 1) px right of it.
                if shown > 1:
                    k = (k[0] - (shown - 1), k[1])
                frame, e = None, arr
                while e in parent:
                    e = parent[e]
                    cls = e.get("class") or ""
                    if cls == "stdClust":
                        # a field's place in its cluster: own minus the pane's docBounds plus the
                        # pane's own top-left - NI's array field (-243, -253) under docBounds
                        # (-243, -231) and a pane at (3, 25) carries nRC (-28, -14), k (25, 11)
                        # exactly as at the top level (2026-10-12)
                        doc = e.find("paneHierarchy/docBounds")
                        if doc is None:
                            break
                        dt, dl = lvheap.parse_bounds(doc.text)[:2]
                        pt, pl = lvheap.parse_bounds(e.findtext("paneHierarchy/bounds") or "(0, 0, 0, 0)")[:2]
                        frame = (t - dt + pt, l - dl + pl)
                        break
                    if cls in COLLECTION_CLASSES and heap is self.bd:
                        # THE KEY/VALUE ARRAY OF A MAP CONSTANT: anchored at its ABSOLUTE place,
                        # the map object's top-left plus its own, plus every structure around -
                        # with k one pixel above the centre. NI's "empty map" (Map Collection -
                        # Comparing Test Results.vi): map at (342, 708), array at (38, 4), 87 x 44,
                        # nRC (-755, -401) = -(712 + 43, 380 + 21). Without a pair LabVIEW drew
                        # the constant as a large greyed grid over the diagram (issue #140 demo,
                        # 2026-11-19)
                        mframe = self._map_frame(e, parent, heap)
                        if mframe is None:
                            break
                        frame = (mframe[0] + t, mframe[1] + l)
                        # nRC one pixel ABOVE the centre, oRC AT it: NI's pair is (-755, -401)
                        # and (-755, -402). Both at nRC's value drew the key/value rows one row
                        # too high, over the "Size" header - the one difference left between
                        # NI's constant and ours placed at its spot (2026-11-19)
                        # A SET's pair is both AT the centre: NI's set constant at (249, 414),
                        # array at (21, 3), 21 x 40, carries (-427, -290) twice = -(417 + 10,
                        # 270 + 20)
                        if cls == "Class0186":
                            k = (k[0], max(0, k[1] - 1))
                        break
                    if e.tag == "ddo" or cls in ("stdMeasureData", "indArr"):
                        break               # inside another data object: no measured frame
                    if cls == "bDConstDCO":
                        at, al = t, l
                        while e in parent:
                            e = parent[e]
                            if e.find("diagramList") is not None and e.find("bounds") is not None:
                                st, sl = lvheap.parse_bounds(e.findtext("bounds"))[:2]
                                at, al = at + st, al + sl
                        frame = (at, al)
                        break
                if frame is None:
                    continue
                pos = arr.find("FpgaImplementation")
                at = list(arr).index(pos) if pos is not None else len(arr)
                for i, (tag, kk) in enumerate((("nRC", k), ("oRC", k_old))):
                    c = ET.Element(tag)
                    c.text = "(%d, %d)" % (-(frame[1] + kk[0]), -(frame[0] + kk[1]))
                    arr.insert(at + i, c)

    def _set_cluster_frames(self, heap, parent):
        """A cluster CONSTANT's docBounds and pane origin, now that every position is final.
        docBounds is the NEGATED place of the cluster in the frame that draws it - its absolute
        place on the diagram (own top-left plus every enclosing structure's: NI's cluster at
        (20, 41) in a loop at (315, 260) carries (-335, -301)), or, for a cluster inside a
        cluster, its place in the parent's box (own - parent docBounds + parent pane top-left:
        NI's nested (-20, -3)); the fields move with it. Composed relative to the loop, the
        constant drew empty. Then the origin, (h, v): docBounds + -(pane top-left + (pane size
        + 6) div 2), and minPaneSize = origin + 4 - exact on all four of NI's clusters, nested and
        in a loop included (2026-10-12)."""
        marked = [e for e in heap.iter() if e.get(self.CLUSTER_ORIGIN) is not None]
        for clus in marked:
            clus.attrib.pop(self.CLUSTER_ORIGIN)
            pane = clus.find("paneHierarchy")
            if heap is self.fp or pane is None or pane.find("origin") is None:
                continue
            t, l = lvheap.parse_bounds(clus.findtext("bounds"))[:2]
            frame, e = None, clus
            while e in parent:
                e = parent[e]
                if e.get("class") == "indArr" and e.find("bounds") is not None:
                    # a cluster that is an ARRAY's element sits in the array's frame: NI's t74
                    # element at (3, 54) in an array at (159, 287) carries docBounds (-162, -341)
                    at_, al_ = lvheap.parse_bounds(e.findtext("bounds"))[:2]
                    t, l = t + at_, l + al_
                    continue
                if e.get("class") == "stdMeasureData" and e.find("bounds") is not None:
                    # the cluster inside a WAVEFORM element sits at the waveform's place in the
                    # array: NI's build of a one-constant probe, element (3, 63) in an array at
                    # (190, 294), carries docBounds (-193, -357) (2026-10-30)
                    wt, wl = lvheap.parse_bounds(e.findtext("bounds"))[:2]
                    t, l = t + wt, l + wl
                    continue
                if e.get("class") == "stdClust":
                    pp = e.find("paneHierarchy")
                    pdt, pdl = lvheap.parse_bounds(pp.findtext("docBounds"))[:2]
                    ppt, ppl = lvheap.parse_bounds(pp.findtext("bounds"))[:2]
                    frame = (t - pdt + ppt, l - pdl + ppl)
                    break
                if e.get("class") == "bDConstDCO":
                    at, al = t, l
                    while e in parent:
                        e = parent[e]
                        if e.find("diagramList") is not None and e.find("bounds") is not None:
                            st, sl = lvheap.parse_bounds(e.findtext("bounds"))[:2]
                            at, al = at + st, al + sl
                    frame = (at, al)
                    break
            if frame is None:
                continue
            doc = pane.find("docBounds")
            dt, dl = lvheap.parse_bounds(doc.text)[:2]
            dy, dx = -frame[0] - dt, -frame[1] - dl
            _shift_bounds(doc, dy, dx)
            for f in pane.find("zPlaneList"):
                _shift_bounds(f.find("bounds"), dy, dx)
                # a field's own savedSize is in the same frame - the waveform cluster's Y array
                # carried its donor's (-4528, -118) where NI writes docBounds less 3 (2026-10-30)
                for s in f.iter("savedSize"):
                    _shift_bounds(s, dy, dx)
            for s in clus.findall("savedSize"):
                # ...and so is the cluster's own, which NI writes equal to docBounds
                _shift_bounds(s, dy, dx)
            dt, dl = dt + dy, dl + dx
            pt, pl, pbt, pr = lvheap.parse_bounds(pane.findtext("bounds"))
            oh = dl - pl - (pr - pl + 6) // 2
            ov = dt - pt - (pbt - pt + 6) // 2
            pane.find("origin").text = "(%d, %d)" % (oh, ov)
            if pane.find("minPaneSize") is not None:
                pane.find("minPaneSize").text = "(%d, %d)" % (oh + 4, ov + 4)

    DIAGRAM_VIEW_MARGIN = 20

    def fit_diagram_view(self):
        """The block diagram window's dBounds over the diagram's top-left corner, its size kept.
        dBounds is the region of the diagram the window shows, in diagram coordinates - NI's
        converter and every LabVIEW save put it where the objects are - and the skeleton's
        (143, 162, 419, 677) stayed put while the composer lays out from (40, 40). Print.VI To HTML
        draws NOTHING of a diagram outside that region: every composed diagram ending above y 143
        rendered as an empty image in LabVIEW 2026 (t07, t77, t85, t86, t94 - all under 103 px
        tall), the same VI drew once dBounds covered it, and NI's own 40 px diagrams draw. LabVIEW
        2025 aborted that render, `bad image in ValidateImage` (the user's bug report, 2026-10-12)
        while the IDE - which recomputes the view when it shows the diagram - printed the same
        file. Overlap is what decides: t157, 779 x 234 and only partly inside, drew whole."""
        view = self.bd.find("dBounds")
        root = self.bd.find("root")
        if view is None or root is None:
            return
        tops, lefts = [], []

        def add(text):
            t, l, b, r = lvheap.parse_bounds(text)
            if b > t or r > l:
                tops.append(t)
                lefts.append(l)

        nodes = root.find("nodeList")
        for node in (nodes if nodes is not None else []):
            if node.get("class") == "sRN":
                terms = node.find("termList")
                for term in (terms if terms is not None else []):
                    if term.find("bounds") is not None:
                        add(term.findtext("bounds"))
            elif node.find("bounds") is not None:
                add(node.findtext("bounds"))
        z = root.find("zPlaneList")
        for deco in (z if z is not None else []):
            if deco.get("class") and deco.find("bounds") is not None:
                add(deco.findtext("bounds"))
        if not tops:
            return
        t, l, b, r = lvheap.parse_bounds(view.text)
        top, left = min(tops) - self.DIAGRAM_VIEW_MARGIN, min(lefts) - self.DIAGRAM_VIEW_MARGIN
        view.text = "(%d, %d, %d, %d)" % (top, left, top + b - t, left + r - l)
        # and the WINDOW's view, pBounds - a different field: the region the window shows when
        # the VI opens. NI's examples put it round their code (Build Array: code 281/301, pBounds
        # (270, 271, ...)); the skeleton's (243, 336, ...) stayed put, so a composed VI opened on
        # an EMPTY diagram (the user's screenshot, 2026-10-31). lvai_layout_diagram fits it again
        # after it moves the code (scripts/lvbd_fit_view.py).
        lvheap.fit_window_view(self.bd)

    def count_bound_nodes(self):
        """A front-panel object's annex counts the IMPLICIT property and invoke nodes bound to it
        (hGrowNodeListLength: Exporting VIs.vi's listbox 1 for its one node, Add Actor.vi's combo
        box 4 for its four). A part keeps its DONOR's count, and LabVIEW's load then finds the
        list one short: `prop/invokeNodeList (607): n=1: null`, a FATAL insanity that killed it
        on NI's 3D Graph prop_axes_main.vi, 2026-10-23. 28 parts carried a count; this sets
        every annex to the nodes the composed diagram really binds."""
        bound = {}
        for e in self.bd.iter("SL__arrayElement"):
            d = e.find("ddo")
            if e.get("class") in ("propNode", "invokeNode") and d is not None and d.get("uid"):
                bound[d.get("uid")] = bound.get(d.get("uid"), 0) + 1
        for obj in self.fp.iter():
            pl = obj.find("partsList")
            if pl is None or not obj.get("uid"):
                continue
            for annex in pl:
                if annex.get("class") != "annex":
                    continue
                n = bound.get(obj.get("uid"), 0)
                h = annex.find("hGrowNodeListLength")
                if h is not None:
                    h.text = str(n)
                elif n:
                    h = ET.Element("hGrowNodeListLength")
                    h.text = str(n)
                    pid = annex.find("partID")
                    annex.insert(list(annex).index(pid) + 1 if pid is not None else 0, h)

    def write(self, out_dir, base):
        os.makedirs(out_dir, exist_ok=True)
        for f in os.listdir(self.skel):
            if f.endswith(".bin") or f.endswith(".png"):
                shutil.copy(os.path.join(self.skel, f), os.path.join(out_dir, f.replace("skeleton", base)))
        # Only the lists this composer grows get a fresh count. `elements` is NOT always a child
        # count: the connector pane's `cons` is a sparse array whose `elements` is the SLOT count
        # (16 on 4833) with one child per wired slot, each carrying its own `index`. Recounting
        # it to its children gave LabVIEW "Con pane not pre-sized correctly" and a broken VI.
        grown = [self.ddo_list, self.pane_z]
        for d in self.diagrams.values():
            grown += list(d.lists())
        for loop, _, _ in self.loops:
            grown += [loop.find("termList"), loop.find("tunnelList"), loop.find("srDCOList")]
        for case, _, _ in getattr(self, "cases", []):
            grown += [case.find("termList"), case.find("tunnelList")]
            if case.find("seqLocDCOList") is not None:
                grown.append(case.find("seqLocDCOList"))
        for seq, frames, _ in getattr(self, "seqs", []):
            grown.append(seq.find("sequenceList"))
            for fr, _, _ in frames:
                grown += [fr.find("termList"), fr.find("tunnelList")]
        # an In Place structure's tunnelList left at the part's 0 dropped both tunnels from the
        # file and broke the VI (t105) - pylabview writes as many entries as the count says
        for ip in getattr(self, "inplaces", []):
            n = ip["node"]
            grown += [n.find("termList"), n.find("tunnelList"), n.find("multiSegPipeFlange2Size")]
        for lst in grown:
            lst.set("elements", str(len([c for c in lst if c.tag == "SL__arrayElement"])))
        self.cons.set("elements", str(self.pane_codes.get(self.con_id, (0x108, 16))[1]))
        if self.pane_terms:
            # the panel root's objFlags 0x10000 means NO TERMINAL ON THE PANE: every
            # AIXML-generated VI without a pane carries it, NI's own t01 (three terminals) does
            # not. Left in by the skeleton, a VI with a pane logged "Nonfatal insanity (0x1000)"
            # on the first control - on a FRESHLY started LabVIEW only, which is why it hid for
            # weeks behind tests that ran after other VIs (A/B 2026-10-10)
            f = self.fp.find("root/objFlags")
            if f is not None:
                v = int(f.text or 0) & ~0x10000
                if v:
                    f.text = str(v)
                else:
                    self.fp.find("root").remove(f)
        # a ConpaneConnection without an index attribute means 'previous + 1' - so the list
        # must be in slot order (out of order: Connector Pane insane {index})
        conns = sorted(list(self.cons), key=lambda c: int(c.get("index", "0")))
        for c in list(self.cons):
            self.cons.remove(c)
        for c in conns:
            self.cons.append(c)
        self.renumber_piccs()
        self.fit_diagram_view()
        self.count_bound_nodes()
        pane = next((e for e in self.fp.iter() if e.get("class") == "pane"), None)
        if getattr(self, "facade_lib", None) and pane is not None and pane.find("paneFlags") is not None:
            # a facade's panel pane as LabVIEW's template for a new facade has it - paneFlags
            # 0x40D5D against a plain VI's 0x50D51, pane objFlags without 0x4 - or every XControl
            # instance showed the pane's scroll bars (2026-10-11)
            pf = pane.find("paneFlags")
            pf.text = str((int(pf.text) & ~0x10000) | 0xC)
            of = pane.find("objFlags")
            if of is not None:
                of.text = str(int(of.text) & ~0x4)
        if getattr(self, "window_geometry", None):
            # the panel window as the trailer asks - after the facade's pane, which it may override
            win = set_panel_window(self.fp, self.main, self.window_geometry)
            self.report.append("panel window left %(left)d top %(top)d width %(width)d height %(height)d "
                               "scrollBars %(scrollBars)s" % win)
        fit_heap_text(self.fp)
        fit_heap_text(self.bd)
        escape_heap_control_chars(self.fp)
        escape_heap_control_chars(self.bd)
        ET.ElementTree(self.fp).write(os.path.join(out_dir, base + "_FPHb.xml"),
                                      encoding="utf-8", xml_declaration=True)
        ET.ElementTree(self.bd).write(os.path.join(out_dir, base + "_BDHb.xml"),
                                      encoding="utf-8", xml_declaration=True)
        m = self.main
        for sec in m.iter():
            if sec.get("File"):
                sec.set("File", sec.get("File").replace("skeleton", base))
        if getattr(self, "icon_png", None):
            write_icon(self.icon_png, out_dir, base, m)
            self.report.append("icon written from %s" % os.path.basename(self.icon_png))
        m.find("LVSR/Section").set("Name", self.vi_name)
        exe = m.find("LVSR/Section/Execution")
        ins = m.find("LVSR/Section/Instrument")
        for k, v in getattr(self, "exec_given", {}).items():
            if not re.fullmatch(r"-?\d+", v):
                continue
            if exe is not None and k in ("IsReentrant", "PooledReentrancy", "IsSubroutine", "Priority",
                                         "PrefExecSyst", "SaveParallel"):
                exe.set(k, v)
            elif ins is not None and k == "InStBit4":
                ins.set(k, v)
        w12 = m.find("LVSR/Section/Flags12")
        if getattr(self, "window_behavior", None) and w12 is not None:
            for k, v in WINDOW_BEHAVIORS[self.window_behavior].items():
                w12.set(k, v)
        m.find("RTSG/Section/Guid").text = "%032x" % random.getrandbits(128)
        m.find("LVSR/Section/Instrument").set("Signature", "%032x" % random.getrandbits(128))
        if getattr(self, "class_member_of", None):
            m.find("LVSR/Section").set("Name", self.vi_name.split(":")[-1])
            libn = ET.Element("LIBN")
            sec = ET.SubElement(libn, "Section", {"Index": "0", "Format": "inline"})
            for q in self.class_member_of:
                ET.SubElement(sec, "Library").text = q
            m.insert(0, libn)
        if getattr(self, "xctl_lib", None):
            # the file name bare, the library in LIBN - NI's Simple Dual Mode Thermometer Facade.vi,
            # and its Init.vi, Convert C to F.vi and property VIs alike
            quals = self.vi_name.split(":")
            m.find("LVSR/Section").set("Name", quals[-1])
            libn = ET.Element("LIBN")
            sec = ET.SubElement(libn, "Section", {"Index": "0", "Format": "inline"})
            for q in quals[:-1]:
                ET.SubElement(sec, "Library").text = q
            m.insert(0, libn)
            m.find("LVSR/Section/Instrument").set("Type", self.xctl_role)
            if self.xctl_role == "Method":
                self._write_vims(m, out_dir, base)
        if getattr(self, "facade_lib", None):
            lvsr = m.find("LVSR/Section")
            # and the WINDOW of a facade, which the XControl shows: no title bar, menu bar or
            # scroll bars, transparent - the flags on which LabVIEW's own template for a new facade
            # (resource\Framework\Providers\xi\xctl.llb\Facade.vit) and NI's Simple Dual Mode
            # Thermometer Facade.vi agree; a plain VI's showed its scroll bar inside every
            # XControl instance on a host's panel (2026-10-11). NOT LoadFP, on which both agree too:
            # set alone it made LabVIEW refuse the file, "Another user tampered with the VI
            # password" (0x59), measured flag by flag on fresh LabVIEWs - LabVIEW sets it itself
            for path, at, v in (("Instrument", "InStBit4", "1"), ("Execution2", "InlinableDiagram", "0"),
                                ("Flags0C", "AutoHndlMenus", "0"), ("Flags12", "WndTransparent", "1"),
                                ("FrontPanel", "ShowMenuBar", "0"), ("FrontPanel", "ShowScrollBar", "0"),
                                ("FrontPanel", "ShowTitleBar", "0"),
                                # REENTRANT, as LabVIEW's template has it (NI's example reads 0):
                                # without it the instances on one host shared ONE facade - the
                                # indicator showed the control's slide and Fahrenheit mode and the
                                # control stayed blank; with it each showed its own, as NI's does
                                # (2026-10-11, an A/B on the host's rendered panel)
                                ("Execution", "IsReentrant", "1")):
                e = lvsr.find(path)
                if e is not None:
                    e.set(at, v)
            if any(e.tag == "Structure" and e.get("_name") == "Event Structure" and not e.get("timeoutin")
                   for e in self._by_uid.values()):
                # NI's facades return through a Timeout frame with the timeout wired to 0, which
                # AIXML cannot express - its export of one keeps the 0 as a loose constant. Composed
                # as written, the facade waited for ever and the XControl's method answered 0
                # where NI's answers 212 (t140's control arm, 2026-10-11)
                print("NOTE: a facade's Event Structure without `timeoutin` keeps its timeout at -1: "
                      "wire one (timeoutin=\"<net>\") or end the loop in every XControl event's "
                      "frame, or the facade never returns", file=sys.stderr)
        m.find("STRG/Section/String").text = lv_text(self.description)
        # The heap slice is fixed BEFORE the link types are added: a callee's pane type is a
        # consolidated type of the VI, not a heap type - LabVIEW's own callers keep it outside
        # the DTHP slice (consolidated index 1 in an AIXML-generated caller).
        heap_count = len(self.types.toplevel) - (INDEX_SHIFT - 1)
        self.write_links()
        m.find("CONP/Section/TypeDesc").set("TypeID", "1")
        m.find("CPC2/Section/TypeDesc").set("TypeID", "2")
        vctp = m.find("VCTP")
        vctp.remove(vctp.find("Section"))
        vctp.append(self.types.vctp_section(out_dir, base))
        # The password hash is salted with the terminal counts of the CPC2 interface, which BDPW
        # names by its FLAT type id - the skeleton's 2 named whatever landed there. LabVIEW 2026
        # let that pass on its own 26 files; a 25-stamped VI with a pane was "Another user tampered
        # with the VI password" (t01). A VI LabVIEW 2025 saved has CPC2 -> consolidated 2 -> flat 5,
        # and SaltFlatTypeID 5 (2026-10-12).
        flat = {t.get("Index"): t.get("FlatTypeID") for t in vctp.find("Section/TopLevel")}
        pw = m.find("BDPW/Section/Password")
        if pw is not None and flat.get("2") is not None:
            pw.set("SaltFlatTypeID", flat["2"])
        sl = m.find("DTHP/Section/TypeDescSlice")
        sl.set("IndexShift", str(INDEX_SHIFT))
        sl.set("Count", str(heap_count))
        m.find("MUID/Section").set("Value", str(max(self.used_uids)))
        if getattr(self, "piccs", None):
            # the PICC block sits right before the front-panel heap, as in LabVIEW's own files
            blk = ET.Element("PICC")
            m.insert(list(m).index(m.find("FPHb")), blk)
            for i, hx in sorted(self.piccs.items()):
                fn = "%s_PICC%d.bin" % (base, i)
                with open(os.path.join(out_dir, fn), "wb") as f:
                    f.write(bytes.fromhex(hx))
                ET.SubElement(blk, "Section", {"Index": str(i), "Format": "bin", "File": fn})
        if getattr(self, "strs", None):
            # the STR block sits between FPEx and DSIM, as in LabVIEW's own files
            blk = m.find("STR")
            if blk is None:
                blk = ET.Element("STR")
                m.insert(list(m).index(m.find("FPEx")) + 1, blk)
            for i, sec in sorted(self.strs.items()):
                blk.append(sec)
        if getattr(self, "images", None):
            # the DSIM block ("Dynamic Size Image") sits before the front-panel heap, as in
            # LabVIEW's own files; one binary section per image. An image harvested from an MNGI
            # block (a PNG, `MNGI:` + hex - LabVIEW 2023 and later) goes back into one, after
            # FPEx as in NI's files: NI-IMAQdx's session control holds such an image, and
            # without it the panel did not load (2026-11-13)
            for kind in ("DSIM", "MNGI"):
                items = [(i, hx) for i, hx in sorted(self.images.items())
                         if hx.startswith("MNGI:") == (kind == "MNGI")]
                if not items:
                    continue
                blk = m.find(kind)
                if blk is None:
                    blk = ET.Element(kind)
                    at = list(m).index(m.find("FPEx")) + 1 if kind == "MNGI" and m.find("FPEx") is not None \
                        else list(m).index(m.find("FPHb"))
                    m.insert(at, blk)
                for i, hx in items:
                    data = bytes.fromhex(hx[len("MNGI:"):] if kind == "MNGI" else hx)
                    # an MNGI section is a PNG where pylabview could read it, else the raw bytes it
                    # kept (`Parsing failed for block b'MNGI' ... switched to raw`): written back in
                    # the form it came in, as PIL refuses the raw ones (the Image Display's toolbar,
                    # 2026-11-17)
                    png = kind == "MNGI" and data[:8] == b"\x89PNG\r\n\x1a\n"
                    fn = "%s_%s%d.%s" % (base, kind, i, "png" if png else "bin")
                    with open(os.path.join(out_dir, fn), "wb") as f:
                        f.write(data)
                    attrs = {"Index": str(i), "PaddingLength": "0", "Format": "png", "File": fn} if png \
                        else {"Index": str(i), "Format": "bin", "File": fn}
                    ET.SubElement(blk, "Section", attrs)
        # NO COMPILED CODE, EVER - the user's rule of 2026-10-09: a composed VI is source-only,
        # so it carries less data and LabVIEW compiles it in memory on load. Asserted rather
        # than assumed, because a part or skeleton cut from a compiled VI could bring it in.
        compiled = [b for b in ("VICD", "TM80", "DFDS", "CCST", "LIds", "BNID", "NUID", "SUID",
                                "GCDI", "CNST") if m.find(b) is not None]
        if compiled or m.find("LVSR/Section/Execution2").get("SourceOnly") != "1":
            raise RuntimeError("composed VI would carry compiled code: %s" % (compiled or "SourceOnly != 1"))
        main_xml = os.path.join(out_dir, base + ".xml")
        ET.ElementTree(m).write(main_xml, encoding="utf-8", xml_declaration=True)
        return main_xml


# The first LabVIEW major of a feature the composer can write, for a target OLDER than the parts
# (--lv-version): such a file would carry something its LabVIEW cannot read, so the composition
# is refused instead. Release years from NI's release notes: channel wires 2016, malleable VIs
# 2017, maps and sets 2019. Added with the LabVIEW 2015 target, 2026-12-07.
NEWER_THAN_TARGET = {"channel wire": 16, "malleable VI": 17, "map or set": 19}


def refuse_newer_than_target(vi, major):
    """Refuse a map or set type for a target older than 2019 (Calls of malleable VIs and channel
    instances are refused where they are resolved)."""
    if major is None or major >= NEWER_THAN_TARGET["map or set"]:
        return
    for el in vi.iter():
        t = (el.get("type") or "").replace(" ", "")
        if re.search(r"(^|[{,.])(map|set)\{", t):
            raise Unsupported("%s %s: a map or set type is LabVIEW 20%02d and later, and this VI is "
                              "written for LabVIEW 20%02d" % (el.tag, el.get("uid") or unescape(el.get("_name") or ""),
                                                              NEWER_THAN_TARGET["map or set"], major))


# Items of vi.lib's `lveventtype.ctl` - the "Event Type" enum of every event data cluster, the
# event specs of the Event Structure's GetHandledEvents/SetHandledEvents and the `Event Type` of
# Flush Event Queue (prim 2135) - by the first LabVIEW major that has them. The parts carry the
# LabVIEW 2026 list (68 items). LabVIEW 2025 Q3's has no `URL Change?` (index 65): its own
# harvest of the Event Structure scripting example differed from our parts by that one item in
# each copy, and LabVIEW 2025 reported a SetHandledEvents/GetHandledEvents Invoke Node composed
# with the 2026 list as `Bad linkage to method information`, with the 2025 list not (issue #212,
# 2026-12-13). Older releases are not measured: they get the 2025 list.
# A PLAIN enum with the same items (Flush Event Queue's terminal, a constant) and its VALUE are
# left alone on purpose: LabVIEW 2026's own Save for Previous 2025 keeps both, and a renumbered
# constant ran wrong in LabVIEW 2026 (docs/aixml-backends.md, issue #212).
EVENT_TYPE_ITEMS_SINCE = {"URL Change?": 26}


def drop_newer_event_types(root, major, keep=()):
    """Remove from every `lveventtype.ctl` enum in the consolidated types the items LabVIEW
    20`major` does not have (EVENT_TYPE_ITEMS_SINCE). The typedef is matched by its label, the
    items by their names, so a list already without them is left as it is. `keep`: the flat ids
    of typedefs the composer BOUND to their .ctl (a ctl= constant or control, TDCC-linked) - they
    keep the list LabVIEW's own Save for Previous keeps, which their value indexes; only the
    unlinked copies the parts carry are shortened. Answers how many items went."""
    flat = {}
    for sec in root.findall("Section"):
        for i, td in enumerate(c for c in sec if c.tag == "TypeDesc"):
            flat[id(td)] = i
    dropped = 0
    for td in root.iter("TypeDesc"):
        if td.get("Type") != "TypeDef" or flat.get(id(td)) in keep:
            continue
        label = td.find("Label")
        if label is None or label.get("Text") != "lveventtype.ctl":
            continue
        for enum in td.findall("TypeDesc"):
            for item in enum.findall("EnumLabel"):
                since = EVENT_TYPE_ITEMS_SINCE.get(item.text)
                if since is not None and major < since:
                    enum.remove(item)
                    dropped += 1
    return dropped


def retarget_version(bdir, base, major, bound_types=()):
    """Stamp a composed bundle as a LabVIEW `major` file (25 for LabVIEW 2025).

    LabVIEW 2025 refuses a composed VI with Error 1125, "File version is later than the current
    LabVIEW version" - measured on a user's station 2026-10-12 - because every VI inherits the
    skeleton's LabVIEW 2026 stamps. Three places carry the version:
      - LVSR's Version (the FILE FORMAT, 26.0) - pylabview reads it too and writes the
        version-dependent records to match (the 8 extra class-link bytes from 20 on);
      - vers (the application, 26.3.1);
      - the version word a flattened variant starts with, 0x26008000 - the VITS block's
        NI.LV.All.SourceOnly tag, an empty variant constant, a waveform's attribute variant.
    The class links get the older LAYOUT in write_class_links (target_major). What else LabVIEW
    2026 writes differently is not known: the parts are heap fragments cut from 2026 VIs, and
    whether an older LabVIEW reads every one of them needs that LabVIEW.
    LVSR's Field90 is 16 ZERO bytes in a LabVIEW 2015 file - ten VIs LabVIEW 2026 saved for
    previous as 2015, 2026-12-07 - where 2019 and later write the MD5 of nothing (d41d8cd9...).
    2016 to 2018 are not measured and keep the later value.
    The event type enum, `lveventtype.ctl`, loses the items the target does not have
    (drop_newer_event_types, issue #212)."""
    word_old, word_new = "26008000", "%02d008000" % major
    main_xml = os.path.join(bdir, base + ".xml")
    m = ET.parse(main_xml)
    vctp = m.getroot().find("VCTP")
    if vctp is not None:
        drop_newer_event_types(vctp, major, keep=bound_types)
    if major <= 15:
        f90 = m.getroot().find("LVSR/Section/Field90")
        if f90 is not None and f90.get("File"):
            p90 = os.path.join(bdir, f90.get("File"))
            if os.path.isfile(p90):
                size = os.path.getsize(p90)
                with open(p90, "wb") as f:
                    f.write(bytes(size))
    for path in ("LVSR/Section/Version", "vers/Section/Version"):
        v = m.getroot().find(path)
        if v is not None:
            v.set("Major", str(major))
            v.set("Minor", "0")
            v.set("Bugfix", "0")
            v.set("Build", "0")
            if v.get("Info") is not None:
                v.set("Info", "%d.0" % major)
    m.write(main_xml, encoding="utf-8", xml_declaration=True)
    for f in os.listdir(bdir):
        p = os.path.join(bdir, f)
        if f.endswith("Hb.xml"):
            text = open(p, encoding="utf-8").read()
            # only a variant's header: the version word, then its flags word
            new = re.sub(word_old + "(0000000)", word_new + r"\1", text)
            if new != text:
                open(p, "w", encoding="utf-8").write(new)
        elif f.endswith("_VITS.bin"):
            data = open(p, "rb").read()
            open(p, "wb").write(data.replace(bytes.fromhex(word_old + "0000"), bytes.fromhex(word_new + "0000")))


def replace_file(src, dst, attempts=40, pause=0.05):
    """os.replace, retried while another process (LabVIEW loading the old file) has dst open
    without delete sharing - Windows refuses the rename for that moment (PermissionError)."""
    for n in range(attempts):
        try:
            os.replace(src, dst)
            return
        except PermissionError:
            if n == attempts - 1:
                raise
            time.sleep(pause)


def main(argv):
    # --labview-root / --addon-locations: the LabVIEW the server works for (issue #99). Set per
    # call, as this runs once per request in the resident worker
    argv = resolve.parse_args(argv)
    parts = OWN_PARTS
    keep = None
    search = []
    args = []
    target = None
    default_pane = None
    validating = False
    icon = None
    rebuild_timeout = 120
    i = 0
    while i < len(argv):
        if argv[i] == "--rebuild-timeout":
            # seconds for pylabview's rebuild: the server's budget for the call, minus a margin
            rebuild_timeout = max(30, int(argv[i + 1])); i += 2
        elif argv[i] == "--parts":
            parts = argv[i + 1]; i += 2
        elif argv[i] == "--lv-version":
            # the LabVIEW major version to write for (25 for 2025); the skeleton's own otherwise
            target = int(argv[i + 1]); i += 2
        elif argv[i] == "--default-pane":
            # the pattern a NEW VI gets - the server passes the DefaultConPane of the LabVIEW in
            # use, else LabVIEW's own 4815. Without it the skeleton's (4833, the station it was
            # cut on), which no LabVIEW without that INI key would give a new VI (2026-11-03)
            default_pane = int(argv[i + 1]); i += 2
        elif argv[i] == "--validate":
            validating = True; i += 1
        elif argv[i] == "--keep":
            keep = argv[i + 1]; i += 2
        elif argv[i] == "--icon":
            # a 32x32 image written as the VI's icon (write_icon) - no LabVIEW save afterwards
            icon = argv[i + 1]; i += 2
        elif argv[i] == "--search":
            # more folders to resolve a Call in, after the output VI's own (an NI export is
            # composed with its callees beside the ORIGINAL VI)
            search.append(argv[i + 1]); i += 2
        else:
            args.append(argv[i]); i += 1
    src, out_vi = args
    c = Composer(parts)
    if default_pane is not None:
        c.use_default_pane(default_pane)
    c.target_major = target
    c.validating = validating
    c.icon_png = icon
    c.search_dirs = [os.path.dirname(os.path.abspath(out_vi))] + search
    c.caller_file = os.path.abspath(out_vi)   # relative links are computed from the caller FILE
    try:
        c.compose(src)
    except Unsupported as ex:
        print("UNSUPPORTED: %s" % ex, file=sys.stderr)
        return 2
    base = os.path.splitext(os.path.basename(out_vi))[0]
    # the bundle is an implementation detail unless --keep names a place for it: 719 left
    # behind in %TEMP% (50 MB) before this was cleaned up, 2026-10-10
    bdir = keep or tempfile.mkdtemp(prefix="aixml2vi_")
    try:
        main_xml = c.write(bdir, base)
        if target is not None:
            retarget_version(bdir, base, target, bound_types=c.bound_type_ids)
        # ATOMIC: rebuilt beside the target, then renamed over it. Written in place, a parallel
        # agent's lvai_exec_state of a CALLER could load this file half-written (a contract stub
        # replaced by its builder while another builder checks its VI against it, 2026-12-07);
        # a rename hands LabVIEW either the old file or the new one
        part = out_vi + ".part~"
        try:
            lvheap.rebuild(main_xml, part, timeout=rebuild_timeout)
            replace_file(part, out_vi)
        finally:
            if os.path.exists(part):
                os.remove(part)
    finally:
        if not keep:
            shutil.rmtree(bdir, ignore_errors=True)
    for r in c.report:
        print(r)
    print("wrote %s (%d bytes)%s" % (out_vi, os.path.getsize(out_vi), ", bundle %s" % bdir if keep else ""))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
