"""lvbd_file_dump.py <BDHb.xml> [<out.txt>]

A block diagram as the layout engine reads it, taken from the FILE: the lines lvbd_layout_dump
writes through VI Server (D|, O| and W| as DiagramModel.Parse reads them), built from the
block-diagram heap of a pylabview extract. No LabVIEW is involved.

    D|id|left|top|width|height
    O|id|index|class|left|top|width|height|frames|terminals|tunnels|own|frame|shiftregs|total|text|selw
    W|id|index|ends

The heap is <name>_BDHb.xml; <name>.xml (the type table: terminal names) and <name>_FPHb.xml (the
controls' names and direction) are read from beside it when they are there.

What the heap says and how it is read (measured against VI Server dumps of the same VIs):
- a diagram's zPlaneList is its All Objects[] in order; an entry is the object or a uid naming
  it (a front-panel terminal, a constant's or a loop terminal's term). An attachment is an
  object only when it carries an attachedObject (a comment's arrow): class Decoration. A
  Feedback Node is two entries (its two halves) and one object, at the first of them.
- every position is relative to the nearest enclosing object that has bounds; a frame's diagram
  counts from its structure's top-left. A structure's root node (sRN) has bounds of its own that
  are no offset, a flat sequence's frame and a Feedback Node's hidden half none either.
- a terminal is a term in the node's termList, its rectangle the DCO's termBounds; a term whose
  dco only names a uid stands for that DCO (a tunnel's inner side, a loop's i and stop). SOURCE
  (1 = it drives its wire) is bit 0 of the DCO's objFlags.
- a primitive smaller than its 32 x 32 bounds is drawn centred in them, terminals included.
- a constant is its frame part (partID 9); Bounds leaves one pixel off above and below a
  numeric, ring or string.
- a label is shown unless bit 3 of its objFlags is set. A shown label makes the object's box the
  SIZE of object and label together at the object's own place, as Bounds does in the dump; Total
  is that rectangle where it lies. The heap keeps the label's box as saved; LabVIEW measures the
  text again, so a labelled object's width can differ by a few pixels.
- terminal NAMES are not in the heap. What is: the label of the terminal's type - taken as the
  name where VI Server's name is that label too (a subVI's connector, a tunnel, a cluster
  element). A primitive's or a property node's own names (x, y, reference) cannot be derived
  and stay empty, with two exceptions the engine asks for: an error cluster is named "error in"
  or "error out" by its direction, and a bundler's cluster input "cluster" / "input cluster".
- a flat sequence is one object with no frames and an Error Ring one with no diagram, as in the
  VI Server dump; wires still end on their tunnels.
"""
import os
import re
import sys
import xml.etree.ElementTree as ET

NODE_CLASS = {
    "aBuild": "BuildArray", "aIndx": "IndexArray", "aDelete": "GrowableFunction",
    "aInit": "GrowableFunction", "aReplace": "GrowableFunction", "subset": "GrowableFunction",
    "callByRefNode": "CallByRef", "commentNode": "DisableStructure", "concat": "Bundler",
    "mux": "Bundler", "mergeErrors": "Bundler", "cpdArith": "CompoundArithmetic",
    "ctlRefConst": "ControlReferenceConstant", "decomposeRecomposeStructure": "InPlaceElementStructure",
    "dynIUse": "DynamicDispatchSubVI", "polyIUse": "PolymorphicSubVI", "iUse": "SubVI",
    "eventRegCallback": "GrowableFunction", "eventRegNode": "RegisterForEvents",
    "eventStruct": "EventStructure", "flatSequence": "FlatSequence", "forLoop": "ForLoop",
    "whileLoop": "WhileLoop", "gRef": "Local", "invokeNode": "Invoke", "propNode": "Property",
    "printf": "FormatScanString", "scanf": "FormatScanString", "select": "CaseStructure",
    "statVIRef": "StaticVIReference", "prim": "Function", "condDisableNode": "DisableStructure",
    "timedLoop": "TimedLoop", "stackSequence": "StackedSequence", "demux": "Unbundler",
    "xNode": "Error Ring", "cosm": "Decoration", "hiddenFBNode": "FeedbackNode",
    "slaveFBInputNode": "FeedbackNode", "nMux": "NamedUnbundler", "eventDataNode": "NamedUnbundler",
}
CONST_CLASS = {
    "bDFixed": "FixedConstant", "indArr": "ArrayConstant", "stdBool": "BooleanConstant",
    "stdClust": "ClusterConstant", "stdColorNum": "ColorBoxConstant",
    "stdNum": "DigitalNumericConstant", "stdRefNum": "Constant", "stdRing": "EnumConstant",
    "stdString": "StringConstant", "stdPath": "PathConstant", "udClassDDO": "LabVIEWClassConstant",
    "stdVar": "VariantConstant", "stdTimeStamp": "TimeStampConstant", "stdComboBox": "ComboBoxConstant",
}
# what Bounds leaves off a constant's frame: (left, top, width, height)
CONST_INSET = {"DigitalNumericConstant": (0, 1, 0, -2), "EnumConstant": (0, 1, 0, -2),
               "StringConstant": (0, 1, 0, -2), "MapConstant": (0, 1, 0, -2),
               "ClassSpecifierConstant": (1, 1, -2, -2)}
# primitives VI Server names by a class of their own (primResID)
PRIM_CLASS = {"1102": "Comparison", "1103": "Comparison", "1104": "Comparison", "1105": "Comparison",
              "1108": "Comparison", "1110": "Comparison", "1111": "Comparison",
              "1127": "InRangeAndCoerce", "1165": "FlattenUnflattenString", "1166": "TypeCast"}
# a small icon's place in its 32 x 32 bounds where it is not the middle rounded up
ICON_AT = {(27, 27): (2, 2), (29, 13): (1, 10), (32, 21): (0, 5), (32, 17): (0, 7), (14, 14): (10, 8),
           (32, 16): (0, 0), (22, 16): (6, 8), (16, 21): (6, 6)}
# node classes whose terminals VI Server names by their type's label
LABEL_NAMED = ("iUse", "dynIUse", "polyIUse", "callByRefNode", "nMux", "eventDataNode", "mux", "demux",
               "gRef", "ctlRefConst", "statVIRef")
BUNDLERS = {"nMux": ("input cluster", 9), "eventDataNode": ("input cluster", 9), "mux": ("cluster", 8)}
FEEDBACK_SOURCE = {"leftFeedback": True, "rightFeedback": False, "initFeedback": False}
NO_OFFSET = ("sRN", "sequenceFrame", "hiddenFBNode")
FRAMED = ("stdNum", "stdRing", "stdString", "indArr", "stdBool")      # constants whose place is their frame part
ERROR_SHAPE = ("Boolean", "NumInt32", "String")


def _rect(text):
    t, l, b, r = (int(v) for v in text.strip("() ").split(","))
    return l, t, r - l, b - t


def _clean(s):
    return (s or "").replace("|", "/").replace("^", " ").replace("~", " ").replace("\r", "").replace("\n", " ")


def _flags(e):
    return int(e.findtext("objFlags") or 0) if e is not None else 0


def _union(boxes):
    l, t = min(b[0] for b in boxes), min(b[1] for b in boxes)
    r, b = max(b[0] + b[2] for b in boxes), max(b[1] + b[3] for b in boxes)
    return l, t, r - l, b - t


def _text(lab):
    s = (lab.findtext("textRec/text") or "").strip() if lab is not None else ""
    if len(s) >= 2 and s[0] == '"' and s[-1] == '"':
        s = s[1:-1]
    s = re.sub("&#x([0-9A-Fa-f]{2});", lambda m: chr(int(m.group(1), 16)) if int(m.group(1), 16) >= 32 else "", s)
    try:
        # the extract reads the heap's bytes as MacRoman; a VI saved on Windows wrote them in the
        # ANSI code page
        s = s.encode("mac_roman").decode("cp1252")
    except (UnicodeError, LookupError):
        pass
    s = s.replace("\\n", "\n").replace('\\"', '"').replace("\\\\", "\\")
    return s.replace("\r\n", "\n").replace("\r", "\n").replace("|", "/").replace("\n", "\\n")


class Heap:
    def __init__(self, path):
        self.root = ET.parse(path).getroot()
        self.parent = {c: p for p in self.root.iter() for c in p}
        self.defs = {}
        for e in self.root.iter():
            if e.get("uid") is not None and (e.get("class") is not None or len(e)):
                self.defs.setdefault(e.get("uid"), e)
        self.origins = {}
        self.label_of = {}                   # an attachment's uid -> the label that owns it
        for a in self.root.iter("attachment"):
            if a.get("class") is None and not len(a):
                self.label_of[a.get("uid")] = self.parent.get(a)
        self.controls = {}                   # a front-panel DCO's uid -> (name, is an indicator)
        fp = re.sub(r"_BDHb\.xml$", "_FPHb.xml", path)
        if fp != path and os.path.exists(fp):
            for d in ET.parse(fp).getroot().iter():
                if d.get("class") == "fPDCO" and d.get("uid"):
                    name = ""
                    for p in d.findall("ddo/partsList/SL__arrayElement"):
                        if p.get("class") == "label" and p.findtext("partID") == "16":
                            name = _text(p)
                            break
                    self.controls[d.get("uid")] = (name, bool(_flags(d) & 1))
        self.types = None
        main = re.sub(r"_BDHb\.xml$", ".xml", path)
        if main != path and os.path.exists(main):
            here = os.path.dirname(os.path.abspath(__file__))
            sys.path.insert(0, os.path.join(here, "aixml-pylabview"))
            try:
                import lvheap
                self.types = lvheap.Bundle(main)
            except Exception as ex:                                  # names are an extra
                sys.stderr.write("types not read: %r\n" % (ex,))
        self.type_cache = {}

    def res(self, e):
        """The definition an element stands for: itself, or the object its uid names."""
        if e is not None and e.get("class") is None and not len(e) and e.get("uid") is not None:
            return self.defs.get(e.get("uid"), e)
        return e

    def origin(self, e):
        """Top-left of the coordinate system e's own rectangle counts from."""
        if e in self.origins:
            return self.origins[e]
        x = y = 0
        a = self.parent.get(e)
        while a is not None:
            b = a.find("bounds")
            if b is not None and b.text and a.get("class") not in NO_OFFSET and a.tag != "root":
                l, t, _, _ = _rect(b.text)
                x, y = x + l, y + t
            a = self.parent.get(a)
        self.origins[e] = (x, y)
        return x, y

    def box(self, e, tag="bounds"):
        b = e.find(tag)
        if b is None or not b.text:
            return None
        l, t, w, h = _rect(b.text)
        ox, oy = self.origin(e)
        return ox + l, oy + t, w, h

    # ---- types -------------------------------------------------------------------------
    def type_of(self, dco):
        td = dco.findtext("typeDesc") if dco is not None else None
        m = re.match(r"TypeID\((\d+)\)", td or "")
        if not m or self.types is None:
            return None
        tid = int(m.group(1))
        if tid not in self.type_cache:
            try:
                self.type_cache[tid] = self.types.heap_type_tree(tid)
            except Exception:
                self.type_cache[tid] = None
        return self.type_cache[tid]

    @staticmethod
    def bare(t):
        while t is not None and t.get("Type") == "TypeDef":
            t = next((c for c in t if c.tag == "TypeDesc"), None)
        return t

    @staticmethod
    def type_label(t):
        while t is not None:
            if t.get("Label"):
                return t.get("Label")
            if t.get("Type") != "TypeDef":
                return ""
            t = next((c for c in t if c.tag == "TypeDesc"), None)
        return ""

    def is_error(self, t):
        t = self.bare(t)
        if t is None or t.get("Type") != "Cluster":
            return False
        return tuple(k.get("Type") for k in t if k.tag == "TypeDesc") == ERROR_SHAPE


def _measured(lab, box):
    """A label that sizes to its text, as LabVIEW draws it now: the saved box was measured with a
    15-pixel line, the dumps with a 13-pixel one, and the width shrinks by about a fiftieth. A
    label attached to an object keeps its bottom edge, a free one its top."""
    l, t, w, hh = box
    if _flags(lab) & 0x70000 != 0x70000 or hh < 17 or (hh - 2) % 15:
        return box
    n = (hh - 2) // 15
    w2, h2 = w - (w + 25) // 50, 13 * n + 2
    return l, t + (hh - h2 if lab.findtext("partID") == "16" else 0), w2, h2


def _label(h, node, shift=(0, 0)):
    """The object's own label where it is shown: its drawn rectangle."""
    lab = node.find("label")
    if lab is None:
        for p in node.findall("partsList/SL__arrayElement"):
            if p.get("class") == "label" and p.findtext("partID") == "16":
                lab = p
                break
    if lab is None or lab.find("bounds") is None or _flags(lab) & 8:
        return None
    l, t, w, hh = _measured(lab, h.box(lab))
    return l + shift[0], t + shift[1], w, hh


def _with_label(box, lab):
    """(Bounds as the dump gives them, Total) of an object and its shown label."""
    if lab is None:
        return box, (box[0], box[1], box[0] + box[2], box[1] + box[3])
    l, t, w, hh = _union([box, lab])
    return (box[0], box[1], w, hh), (l, t, l + w, t + hh)


def _fmt_terms(ts):
    return "".join("%s^%d^%d^%d^%d^%d~" % (_clean(n), 1 if s else 0, b[0], b[1], b[2], b[3]) for n, s, b in ts)


def _fmt_boxes(bs):
    return "".join("%d^%d^%d^%d~" % b for b in bs)


class Dump:
    def __init__(self, heap):
        self.h = heap
        self.lines = []
        self.unknown = {}
        self.source = {}       # (diagram id, index) -> the heap element, for whoever compares

    def run(self):
        self.diagram(self.h.root.find("root"), "0")
        return self.lines

    # ---- one diagram ---------------------------------------------------------------------
    def diagram(self, diag, did):
        h = self.h
        plane = diag.find("zPlaneList")
        objs = []          # (line fields, structure or None, box)
        placed = {}        # a term's uid -> where its wire ends
        done = set()       # the halves of Feedback Nodes already written
        for entry in ([] if plane is None else plane):
            e = h.res(entry)
            if e in done:
                continue
            row = self.obj(e, placed, done)
            if row is not None:
                self.source[(did, len(objs))] = e
                objs.append(row)
        box = _union([r[2] for r in objs]) if objs else (0, 0, 0, 0)
        self.lines.append("D|%s|%d|%d|%d|%d" % ((did,) + box))
        for i, (f, _, _) in enumerate(objs):
            self.lines.append("O|%s|%d|%s" % (did, i, "|".join(f)))
        sl = diag.find("signalList")
        k = 0
        for sig in ([] if sl is None else sl):
            tl = h.res(sig).find("termList")
            ends = [p for p in (self.end(t.get("uid"), placed) for t in ([] if tl is None else tl)) if p is not None]
            if len(ends) < 2:
                continue
            self.lines.append("W|%s|%d|%s" % (did, k, "".join("%d^%d~" % p for p in ends)))
            k += 1
        for i, (_, struct, _) in enumerate(objs):
            if struct is not None:
                for j, f in enumerate(struct.find("diagramList")):
                    self.diagram(h.res(f), "%s.%d.%d" % (did, i, j))

    def end(self, uid, placed):
        """Where a wire ends on a terminal: its top-left, an object's for a terminal that is one."""
        if uid in placed:
            return placed[uid]
        h = self.h
        t = h.defs.get(uid)
        if t is None:
            return None
        if t.get("class") == "fPTerm":
            b = h.box(t)
            return (b[0], b[1]) if b else None
        dco = h.res(t.find("dco"))
        if dco is None:
            return None
        if dco.get("class") == "bDConstDCO":
            b = self.constant(dco)[1]
            return (b[0], b[1]) if b else None
        b = h.box(dco, "termBounds")
        return (b[0], b[1]) if b else None

    def line(self, cls, box, frames=0, terms="", tunnels="", own="^0", frame=None, srs="", total=None, text="", selw=0, below=""):
        if total is None:
            total = (box[0], box[1], box[0] + box[2], box[1] + box[3])
        return ["%s" % cls, "%d" % box[0], "%d" % box[1], "%d" % box[2], "%d" % box[3], "%d" % frames,
                terms, tunnels, own, "%d^%d" % (frame or (0, 0)), srs, "%d^%d^%d^%d" % total, text, "%d" % selw] + ([below] if below else [])

    # ---- constants -----------------------------------------------------------------------
    def constant(self, dco):
        """(class, the constant's own rectangle, its ddo)."""
        h = self.h
        ddo = dco.find("ddo")
        if ddo is None or ddo.find("bounds") is None:
            return "Constant", None, ddo
        inner = ddo
        while inner.get("class") == "typeDef":            # a typedef constant wraps the constant it is
            nxt = next((p for p in inner.findall("partsList/SL__arrayElement") if p.findtext("partID", "").startswith("80")), None)
            if nxt is None or nxt.find("bounds") is None:
                break
            inner = nxt
        key = inner.get("class")
        cls = CONST_CLASS.get(key, "Constant")
        ty = h.bare(h.type_of(dco))
        kind = ty.get("Type") if ty is not None else ""
        if key == "stdRing" and kind and not kind.startswith("Unit"):
            cls = "RingConstant"
        elif key == "stdRefNum" and ty is not None and ty.get("RefType") == "LVObjCtl" and _flags(inner) & 4:
            cls = "ClassSpecifierConstant"
        elif kind in ("Map", "Set"):
            cls = kind + "Constant"
        frame = next((p for p in inner.findall("partsList/SL__arrayElement") if p.findtext("partID") == "9"
                      and p.find("bounds") is not None), None)
        if key == "stdBool":                              # a boolean is its button
            frame = next((p for p in inner.findall("partsList/SL__arrayElement") if p.findtext("partID") == "21"
                          and p.find("bounds") is not None), None)
        box = h.box(frame if frame is not None and (key in FRAMED or _label(h, ddo) is not None) else inner)
        d = CONST_INSET.get(cls, (0, 0, 0, 0))
        return cls, (box[0] + d[0], box[1] + d[1], box[2] + d[2], box[3] + d[3]), ddo

    # ---- terminals -----------------------------------------------------------------------
    def terms(self, node, placed, shift=(0, 0)):
        """A node's terminals: (name, source, box)."""
        h = self.h
        cls = node.get("class")
        out = []
        agg = node.find("dcoAgg").get("uid") if node.find("dcoAgg") is not None else None
        tl = node.find("termList")
        # an error cluster on a primitive is its error terminal only where the primitive passes
        # one on: Equal? or Or over two error clusters reads them as data
        kinds = set()
        if cls in ("prim", "cpdArith"):
            for t in ([] if tl is None else tl):
                d = h.res(h.res(t).find("dco"))
                if d is not None and h.is_error(h.type_of(d)):
                    kinds.add(bool(_flags(d) & 1))
        errors = cls not in ("prim", "cpdArith") or len(kinds) == 2
        for t in ([] if tl is None else tl):
            t = h.res(t)
            ref = t.find("dco")
            dco = h.res(ref)
            if dco is None:
                continue
            b = h.box(dco, "termBounds")
            if b is None:
                continue
            b = (b[0] + shift[0], b[1] + shift[1], b[2], b[3])
            src = bool(_flags(dco) & 1)
            if dco.get("class") in FEEDBACK_SOURCE:
                src = FEEDBACK_SOURCE[dco.get("class")]
            ty = h.type_of(dco)
            name = h.type_label(ty) if (cls in LABEL_NAMED or node.find("diagramList") is not None) else ""
            if cls in BUNDLERS and dco.get("uid") == agg:
                role, width = BUNDLERS[cls]
                if ref.get("class") is None and src:
                    # the cluster input of a bundler: a second term on the output's DCO, drawn left of it
                    name, src, b = role, False, (b[0] - width, b[1], width, b[3])
                else:
                    name = "output cluster" if src else "input cluster"
            elif cls == "scanf" and ref.get("class") is None:
                # Scan From String's output: a second term on its default's DCO, drawn right of it
                src, b = True, (b[0] + b[2], b[1], b[2], b[3])
            elif cls == "mergeErrors" or (not name and errors and h.is_error(ty)):
                name = "error out" if src else "error in"
            out.append((name, src, b))
            placed[t.get("uid")] = (b[0], b[1])
        return out

    # ---- one object ----------------------------------------------------------------------
    def obj(self, e, placed, done):
        h = self.h
        cls = e.get("class")
        if cls == "attachment":
            if e.find("attachedObject") is None:
                return None                       # a label's grip, no object of the diagram
            lab = h.label_of.get(e.get("uid"))
            l, t, w, hh = _rect(e.findtext("bounds"))
            if lab is not None:
                lb = h.box(lab)
                l, t = l + lb[0], t + lb[1]
            box = (l + 1, t, w, hh)
            return self.line("Decoration", box, total=(l, t, l + w, t + hh)), None, box
        if cls == "fPTerm":
            base = h.box(e)
            box, total = _with_label(base, _label(h, e))
            ref = e.find("dco")
            name, indicator = h.controls.get(ref.get("uid") if ref is not None else None, ("", None))
            if indicator is None:
                indicator = bool(_flags(e) & 1)
            placed[e.get("uid")] = (base[0], base[1])
            return self.line("ControlTerminal", box, own="%s^%d" % (_clean(name), 0 if indicator else 1), total=total), None, box
        if cls == "label":
            box = h.box(e)
            _, _, w, hh = _measured(e, box)
            box = (box[0], box[1], w, hh)
            return self.line("Text", box, text=_text(e)), None, box
        if cls == "term":
            dco = h.res(e.find("dco"))
            if dco is None:
                return None
            if dco.get("class") == "bDConstDCO":
                name, inner, ddo = self.constant(dco)
                if inner is None:
                    return None
                if name == "ArrayConstant":
                    total = h.box(ddo)
                    box, total = (inner[0], inner[1], total[2], total[3]), (total[0], total[1], total[0] + total[2], total[1] + total[3])
                else:
                    box, total = _with_label(inner, _label(h, ddo))
                placed[e.get("uid")] = (inner[0], inner[1])
                return self.line(name, box, total=total), None, box
            box = h.box(dco, "termBounds")
            if box is None:
                return None
            placed[e.get("uid")] = (box[0], box[1])
            return self.line("Terminal", box, own="^%d" % (1 if dco.get("class") == "lCnt" else 0)), None, box
        base = h.box(e)
        if base is None:
            self.unknown[cls or e.tag] = self.unknown.get(cls or e.tag, 0) + 1
            return None
        name = NODE_CLASS.get(cls)
        if name is None:
            self.unknown[cls] = self.unknown.get(cls, 0) + 1
            name = cls[:1].upper() + cls[1:] if cls else "Node"
        if cls in ("flatSequence", "cosm"):
            # the VI Server dump does not open a flat sequence: one object, no frames
            return self.line(name, base), None, base
        if cls in ("hiddenFBNode", "slaveFBInputNode"):
            other = h.res(e.find("SlaveFBInputNode" if cls == "hiddenFBNode" else "HiddenFBNode"))
            hidden, slave = (e, other) if cls == "hiddenFBNode" else (other, e)
            terms = (self.terms(hidden, placed) if hidden is not None else []) + (self.terms(slave, placed) if slave is not None else [])
            if other is not None:
                done.add(other)
            box, total = _with_label(base, _label(h, e))
            return self.line(name, box, terms=_fmt_terms(terms), total=total), None, box
        shift = (0, 0)
        tl = e.find("termList")
        if cls == "prim" and tl is not None and base[2:] == (32, 32):
            raw = [_rect(t.findtext("dco/termBounds")) for t in tl if t.findtext("dco/termBounds")]
            if raw:
                u = _union(raw)
                if u[:2] == (0, 0) and u[2:] != (32, 32):
                    shift = ICON_AT.get(u[2:], ((33 - u[2]) // 2, (33 - u[3]) // 2))
                    base = (base[0] + shift[0], base[1] + shift[1], u[2], u[3])
        terms = self.terms(e, placed, shift)
        if cls == "prim":
            name = PRIM_CLASS.get(e.findtext("primResID") or "", name)
        elif cls in ("nMux", "eventDataNode") and any(n == "output cluster" for n, _, _ in terms):
            name = "NamedBundler"
        struct = e if cls != "xNode" and e.find("diagramList") is not None and len(e.find("diagramList")) else None
        tunnels, srs, below = [], [], []
        if struct is not None:
            tun = e.find("tunnelList")
            for u in ([] if tun is None else tun):
                b = h.box(h.res(u), "termBounds")
                if b is not None:
                    tunnels.append(b)
            for t in ([] if tl is None else tl):
                dco = h.res(h.res(t).find("dco"))
                if dco is not None and dco.get("class") == "rSR":
                    srs.append(h.box(dco, "termBounds"))
                    # a STACKED register: what its further left terminals need under the first
                    below.append(max(0, len(dco.findall("lsrDCOList/SL__arrayElement")) - 1) * srs[-1][3])
        box, total = _with_label(base, _label(h, e, shift))
        frames = len(struct.find("diagramList")) if struct is not None else 0
        # selw: the width of a Case, Event or Disable Structure's selector label as saved - the
        # engine keeps the structure that much wider than it, as LabVIEW's own VIs are (no
        # structure of 264 measured was narrower than its label + 27, issue #238)
        sel = e.findtext("selString/bounds") if struct is not None else None
        selw = (lambda b: b[3] - b[1])([int(v) for v in sel.strip("() ").split(",")]) if sel else 0
        return (self.line(name, box, frames=frames, terms=_fmt_terms(terms), tunnels=_fmt_boxes(tunnels),
                          frame=(base[2], base[3]) if struct is not None else None, srs=_fmt_boxes(srs), total=total,
                          selw=selw, below="~".join(map(str, below)) if any(below) else ""),
                struct, box)


def main(argv):
    if len(argv) < 2:
        sys.stderr.write(__doc__)
        return 2
    d = Dump(Heap(argv[1]))
    text = "\n".join(d.run()) + "\n"
    if len(argv) > 2:
        with open(argv[2], "w", encoding="utf-8", newline="\n") as f:
            f.write(text)
    else:
        sys.stdout.reconfigure(encoding="utf-8")
        sys.stdout.write(text)
    if d.unknown:
        sys.stderr.write("classes with no VI Server name known: %s\n" % ", ".join("%s x%d" % kv for kv in sorted(d.unknown.items())))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
