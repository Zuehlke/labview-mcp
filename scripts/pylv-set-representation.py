"""Change the REPRESENTATION of labelled numerics of a VI in an EXTRACTED bundle (pylabview
readRSRC -x), in place, as LabVIEW's VI Server `Representation` write saves it - with no LabVIEW.

    python -I pylv-set-representation.py <main.xml> <spec.json>

spec.json: {"controls": {"<label>": "NumInt32", ...}, "constants": {"<label>": "NumFloat64", ...}}
- controls are front-panel controls and indicators, constants block diagram constants; the
representation is pylabview's type name (NumInt8 ... NumUInt64, NumFloat32, NumFloat64).

What LabVIEW changes, measured 2026-12-06 on LabVIEW 2026 by a diff of a VI before and after its
own write (docs/in-place-edits.md §12), and what this script therefore writes:

- the TYPE TABLE (VCTP) as LabVIEW rebuilds it on every save: the used types walked in consolidated
  order, each registered children first, identical types merged. A type the edited object SHARED
  with another (a subVI's terminal of the same label and type) is split, a type that now equals
  another is merged, and the flat ids renumber - the BDPW salt (`SaltFlatTypeID`) follows its type;
- a control's StdNumMin/Max/Inc and its number format (%.0f integer, %#_g floating point);
  a constant's format (%.0f, SGL %#_6g, DBL %#_13g) and colour (integer 000000FF, floating point
  00FF7F00);
- the value: a control's DefaultData, a constant's ConstValue, the same number in the new type;
- every COERCION DOT on the wire: term objFlags 0x40000 and the dco's dsw (2048 into an indicator
  or a number input of a subVI, call_input_dot's rule), set where the types now differ and cleared
  where they agree; the wire's state bit 0x10 (a coerced sink) and its lastSignalKind (the low byte
  is the source's type code);
- the VI's Instrument bit 13 and a new Signature and RTSG Guid. Not reproduced: Field50Hash and
  Field78Hash, two MD5s of unknown input that the composer never writes either;
- the pane type's in-place hint of an output wired straight from a pane control (0x0400 | input
  slot), as LabVIEW's compile at load computed it - from the state BEFORE the edit (inplace_pairs).

What it REFUSES (exit 2, `CANNOT SET (<kind>): ...`), so the server can let LabVIEW do it: a wire
into anything but an indicator or a subVI input (a primitive, a structure, a node whose output
type follows its input - LabVIEW propagates types there); an enum, a ring, a typedef, a cluster
element, a custom format or data range; EXT and complex; a value the new type cannot hold
exactly; a type the object shares at heap level; a VI carrying a data space (DFDS).

Prints one JSON object: {"changed": [{kind, label, from, to, dots: [...]}]}.
"""
import json
import os
import random
import re
import struct
import sys
import xml.etree.ElementTree as ET

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "aixml-pylabview"))
import aixml2vi  # noqa: E402
import lvheap  # noqa: E402

SUPPORTED = ["NumInt8", "NumInt16", "NumInt32", "NumInt64", "NumUInt8", "NumUInt16", "NumUInt32",
             "NumUInt64", "NumFloat32", "NumFloat64"]
FLOAT_FMT = {"NumFloat32": ">f", "NumFloat64": ">d"}
CONST_FORMAT = {"NumFloat32": '"%#_6g"', "NumFloat64": '"%#_13g"'}
# a floating-point number's formats as LabVIEW and the composer write them by default
FLOAT_DEFAULTS = ('"%#_g"', '"%#_13g"', '"%#_6g"')
INT_COLOUR, FLOAT_COLOUR = "000000FF", "00FF7F00"
DOT_FLAG, CORE_DSW, COERCED_SIGNAL = 0x40000, 0xC00, 0x10
TID = re.compile(r"TypeID\((\d+)\)")


class Refusal(Exception):
    def __init__(self, kind, message):
        super().__init__(message)
        self.kind = kind


def is_float(t):
    return t in FLOAT_FMT


def tid(el):
    m = TID.fullmatch((el.findtext("typeDesc") or "").strip()) if el is not None else None
    return int(m.group(1)) if m else None


# ---------------------------------------------------------------- values

def decode(t, data):
    if is_float(t):
        size = struct.calcsize(FLOAT_FMT[t])
        return struct.unpack(FLOAT_FMT[t], data[:size].rjust(size, b"\0"))[0]
    fmt = aixml2vi.INT_FMT[t]
    size = struct.calcsize(fmt)
    return struct.unpack(fmt, data[:size].rjust(size, b"\0"))[0]


def default_bytes(fpdco):
    """A control's DefaultData as bytes - pylabview's heap string: MacRoman in quotes, control
    characters as literal &#xNN; text. No DefaultData is the type's default, zero."""
    e = fpdco.find("DefaultData")
    if e is None or not e.text:
        return b""
    s = e.text
    s = s[1:-1] if s.startswith('"') and s.endswith('"') else s
    s = re.sub(r"&#x([0-9A-Fa-f]{2});", lambda m: chr(int(m.group(1), 16)), s)
    return s.encode("mac_roman")


def literal(old_t, value, new_t, label):
    """The value as the new type's literal, or a refusal when the new type cannot hold it exactly
    (VI Server coerces such a value; how is not measured here, so LabVIEW does it)."""
    if is_float(old_t) and value != value or value in (float("inf"), float("-inf")):
        raise Refusal("valueNotRepresentable", "%r holds %r, which is no finite number" % (label, value))
    if is_float(new_t):
        f = float(value)
        if f != value or (new_t == "NumFloat32" and struct.unpack(">f", struct.pack(">f", f))[0] != f):
            raise Refusal("valueNotRepresentable", "%r holds %r, which %s cannot hold exactly" % (label, value, new_t))
        return repr(f)
    if isinstance(value, float) and not value.is_integer():
        raise Refusal("valueNotRepresentable", "%r holds %r, a fraction an integer cannot hold" % (label, value))
    lo, hi = aixml2vi.INT_RANGE[new_t]
    if not lo <= int(value) <= hi:
        raise Refusal("valueNotRepresentable", "%r holds %r, outside %s" % (label, value, new_t))
    return str(int(value))


# ---------------------------------------------------------------- the edit

class Edit:
    def __init__(self, main_xml):
        self.main_xml = main_xml
        self.bundle = lvheap.Bundle(main_xml)
        if self.bundle.main.find("DFDS") is not None:
            raise Refusal("dataSpace", "the VI carries a data space (DFDS), which the type change would have to follow")
        base = os.path.splitext(os.path.basename(main_xml))[0]
        self.dir = os.path.dirname(os.path.abspath(main_xml))
        self.fp_path = os.path.join(self.dir, base + "_FPHb.xml")
        self.bd_path = os.path.join(self.dir, base + "_BDHb.xml")
        self.fp_tree, self.bd_tree = ET.parse(self.fp_path), ET.parse(self.bd_path)
        self.fp, self.bd = self.fp_tree.getroot(), self.bd_tree.getroot()
        self.trees = {i: self.bundle.tree(f, snapshot=True) for i, f in self.bundle.toplevel.items()}
        # a property or invoke node names its class by the index in that list, as hex text: the type
        # is held here and its index written back once the list stands (write_types)
        self.class_ids = [(e, self.trees[int(e.text, 16)]) for r in (self.fp, self.bd) for e in r.iter("oMId")
                          if int(e.text or "0", 16) in self.trees]
        self.by_uid = {}
        self.parent = {}
        for root in (self.fp, self.bd):
            for p in root.iter():
                for c in p:
                    self.parent[c] = p
                if p.get("uid") and len(p):
                    self.by_uid.setdefault(p.get("uid"), p)
        self.signals = [s for s in self.bd.iter() if s.get("class") == "signal"]
        self.changed = []
        self.pairs = self.inplace_pairs()

    def cons(self, heap_tid):
        return self.bundle.index_shift + heap_tid - 1

    # ---- finding
    def find_control(self, label):
        hits, nested = [], 0
        for dco in self.fp.iter():
            if dco.get("class") != "fPDCO" or dco.find("ddo") is None:
                continue
            ddo = dco.find("ddo")
            if aixml2vi.vi_label(ddo) == label:
                hits.append(dco)
            elif any(aixml2vi.vi_label(d) == label for d in ddo.iter("ddo") if d is not ddo):
                nested += 1
        if len(hits) != 1:
            if not hits and nested:
                raise Refusal("clusterElement", "%r is an element of a cluster" % label)
            raise Refusal("labelNotFound" if not hits else "labelAmbiguous",
                          "%d front-panel numerics are labelled %r" % (len(hits), label))
        return hits[0]

    def find_constant(self, label):
        hits = [d for d in self.bd.iter() if d.get("class") == "bDConstDCO" and d.find("ddo") is not None
                and aixml2vi.vi_label(d.find("ddo")) == label]
        if len(hits) != 1:
            raise Refusal("labelNotFound" if not hits else "labelAmbiguous",
                          "%d diagram constants are labelled %r" % (len(hits), label))
        return hits[0]

    def term_of(self, dco):
        """The block diagram term of a front-panel dco (fPTerm) or of a diagram dco (its term)."""
        if dco.get("class") == "fPDCO":
            for t in self.bd.iter():
                if t.get("class") == "fPTerm" and t.find("dco") is not None and t.find("dco").get("uid") == dco.get("uid"):
                    return t
            return None
        return self.parent.get(dco)

    def signal_of(self, term):
        if term is None:
            return None
        hits = [s for s in self.signals if term.get("uid") in [e.get("uid") for e in s.find("termList")]]
        return hits[0] if hits else None

    def term_type(self, term):
        """(tree, dco) of what a term carries; the dco holds the dot's dsw."""
        if term.get("class") == "fPTerm":
            dco = self.by_uid.get(term.find("dco").get("uid"))
        else:
            dco = term.find("dco")
        t = tid(dco)
        if t is None:
            raise Refusal("untypedTerm", "a terminal on the wire carries no type of its own")
        return self.bundle.heap_type_tree(t, snapshot=True), dco

    def sink_kind(self, term):
        """'indicator' or 'call' for the sinks this script can judge; a refusal for any other."""
        if term.get("class") == "fPTerm":
            dco = self.by_uid.get(term.find("dco").get("uid"))
            if dco is not None and int(dco.findtext("objFlags") or 0) & 1:
                return "indicator"
        else:
            node = self.parent.get(self.parent.get(term))
            dco = term.find("dco")
            if node is not None and node.get("class") == "iUse" and dco is not None and dco.get("class") == "iUseDCO":
                return "call"
        node = self.parent.get(self.parent.get(term))
        raise Refusal("typePropagates", "the wire feeds a %s, whose types LabVIEW derives from its inputs"
                      % ((node.get("class") if node is not None else None) or "node"))

    # ---- writing
    @staticmethod
    def set_dot(term, dco, dsw):
        flags = term.find("objFlags")
        f = int(flags.text) if flags is not None else 0
        f = f | DOT_FLAG if dsw else f & ~DOT_FLAG
        if flags is None and f:
            flags = ET.Element("objFlags")
            term.insert(0, flags)
        if flags is not None:
            flags.text = str(f)
        old = dco.find("dsw")
        rest = (int(old.text) & ~CORE_DSW) if old is not None else 0
        value = rest | (dsw or 0)
        if value and old is None:
            old = ET.Element("dsw")
            td = dco.find("typeDesc")
            dco.insert(list(dco).index(td) + 1 if td is not None else 0, old)
        if value:
            old.text = str(value)
        elif old is not None:
            dco.remove(old)

    def retype(self, heap_tids, conn, old_t, new_t, label):
        for h in heap_tids:
            tree = self.trees.get(self.cons(h))
            if tree is None or tree.get("Type") != old_t:
                raise Refusal("typeShared", "%r: heap type %d is no %s of its own" % (label, h, old_t))
            tree.set("Type", new_t)
        if conn is None:
            return
        for block in ("CONP", "CPC2"):
            ref = self.bundle.main.find(block + "/Section/TypeDesc")
            fn = self.trees.get(int(ref.get("TypeID"))) if ref is not None else None
            kids = [c for c in fn if c.tag == "TypeDesc"] if fn is not None else []
            if conn < len(kids) and kids[conn].get("Type") == old_t and kids[conn].get("Label") == label:
                kids[conn].set("Type", new_t)

    def heap_tids_shared(self, mine):
        """Heap type ids the edited object uses that anything outside it references too."""
        own = set(id(e) for e in mine)
        shared = set()
        for root in (self.fp, self.bd):
            for e in root.iter():
                t = tid(e)
                if t is not None and id(e) not in own:
                    shared.add(t)
        return shared

    def set_control(self, label, new_t):
        fpdco = self.find_control(label)
        ddo = fpdco.find("ddo")
        old_t = self.bundle.heap_type_tree(tid(fpdco), snapshot=True).get("Type") if tid(fpdco) is not None else None
        self.check_types(label, old_t, new_t, ddo, "stdNum")
        kind_changes = is_float(old_t) != is_float(new_t)
        self.check_defaults_control(label, ddo, old_t, kind_changes)
        mine = [fpdco, ddo]
        tids = sorted({tid(e) for e in mine if tid(e) is not None})
        if set(tids) & self.heap_tids_shared(mine):
            raise Refusal("typeShared", "%r shares its heap type with another object" % label)
        indicator = bool(int(fpdco.findtext("objFlags") or 0) & 1)
        value = decode(old_t, default_bytes(fpdco))
        lit = literal(old_t, value, new_t, label)
        # on the pane: the wrapper's 0x10000; LabVIEW writes no conNum for slot 0
        conn = int(fpdco.findtext("conNum") or 0) if int(fpdco.findtext("objFlags") or 0) & 0x10000 else None
        dots = self.rewire(fpdco, label, new_t, sink=indicator)
        self.retype(tids, conn, old_t, new_t, label)
        fmt = next((p.find("format") for p in ddo.find("partsList")
                    if p.get("class") == "numLabel" and p.find("format") is not None), None)
        kept = fmt.text if fmt is not None else None
        aixml2vi.adapt_numeric(ddo, new_t)
        if fmt is not None and not kind_changes:
            fmt.text = kept     # within a kind LabVIEW keeps the format (U16 -> I32, DBL -> SGL)
        composer = aixml2vi.Composer.__new__(aixml2vi.Composer)
        composer.report = []
        new_tree = ET.Element("TypeDesc", {"Type": new_t, "Prop1": "0", "Format": "inline"})
        if not indicator:
            composer._set_default(fpdco, new_tree, lit, label)
        self.changed.append({"kind": "control", "label": label, "from": old_t, "to": new_t, "dots": dots})

    def set_constant(self, label, new_t):
        dco = self.find_constant(label)
        ddo = dco.find("ddo")
        old_t = self.bundle.heap_type_tree(tid(dco), snapshot=True).get("Type") if tid(dco) is not None else None
        self.check_types(label, old_t, new_t, ddo, "stdNum")
        num_label = next((p for p in ddo.find("partsList") if p.get("class") == "numLabel"), None)
        fmt = num_label.find("format") if num_label is not None else None
        kind_changes = is_float(old_t) != is_float(new_t)
        if kind_changes and (fmt is None or fmt.text not in (FLOAT_DEFAULTS if is_float(old_t) else ('"%.0f"',))):
            raise Refusal("customFormat", "%r carries a format of its own (%s), and LabVIEW's change between "
                          "integer and floating point is measured on default formats only"
                          % (label, fmt.text if fmt is not None else None))
        mine = [dco, ddo]
        tids = sorted({tid(e) for e in mine if tid(e) is not None})
        if set(tids) & self.heap_tids_shared(mine):
            raise Refusal("typeShared", "%r shares its heap type with another object" % label)
        cv = dco.find("ConstValue")
        value = decode(old_t, bytes.fromhex(cv.text or "")) if cv is not None else 0
        lit = literal(old_t, value, new_t, label)
        dots = self.rewire(dco, label, new_t, sink=False)
        self.retype(tids, None, old_t, new_t, label)
        new_tree = ET.Element("TypeDesc", {"Type": new_t, "Prop1": "0", "Format": "inline"})
        cv.text = aixml2vi.const_value(new_tree, lit)
        if kind_changes:
            # within a kind LabVIEW keeps format and colour (I32 -> I16 kept %.0f, DBL -> SGL kept
            # %#_13g and a composed %#_g alike)
            fmt.text = CONST_FORMAT.get(new_t, '"%.0f"')
            old_c, new_c = (FLOAT_COLOUR if is_float(old_t) else INT_COLOUR), (FLOAT_COLOUR if is_float(new_t) else INT_COLOUR)
            for part in ddo.find("partsList"):
                if part.get("class") in ("multiCosm", "cosm") and part.findtext("fgColor") == old_c:
                    part.find("fgColor").text = new_c
        self.changed.append({"kind": "constant", "label": label, "from": old_t, "to": new_t, "dots": dots})

    @staticmethod
    def check_types(label, old_t, new_t, ddo, cls):
        if ddo.get("class") != cls:
            raise Refusal("notPlainNumeric", "%r is a %s, not a plain numeric" % (label, ddo.get("class")))
        if old_t not in SUPPORTED:
            raise Refusal("representationNotSupported", "%r is %s; the file route changes %s only"
                          % (label, old_t, ", ".join(SUPPORTED)))
        if new_t not in SUPPORTED:
            raise Refusal("representationNotSupported", "%s is not written by the file route" % new_t)

    @staticmethod
    def check_defaults_control(label, ddo, old_t, kind_changes):
        want = ([str(v) for v in aixml2vi.INT_RANGE[old_t]] + ["0"]) if old_t in aixml2vi.INT_RANGE \
            else list(aixml2vi.FLOAT_RANGE[old_t])
        have = [ddo.findtext(t) for t in ("StdNumMin", "StdNumMax", "StdNumInc")]
        if have != want:
            raise Refusal("customRange", "%r carries a data range of its own (%s)" % (label, have))
        fmt = next((p.findtext("format") for p in ddo.find("partsList")
                    if p.get("class") == "numLabel" and p.find("format") is not None), None)
        if kind_changes and fmt is not None and fmt not in (FLOAT_DEFAULTS if is_float(old_t) else ('"%.0f"',)):
            raise Refusal("customFormat", "%r carries a format of its own (%s), and LabVIEW's change between "
                          "integer and floating point is measured on default formats only" % (label, fmt))

    def rewire(self, dco, label, new_t, sink):
        """The dots and the wire's state for the object's new type. A SOURCE's sinks must all be
        indicators or subVI inputs; a SINK keeps its source and only its own dot changes."""
        term = self.term_of(dco)
        sig = self.signal_of(term)
        if sig is None:
            return []
        terms = [self.by_uid.get(e.get("uid")) for e in sig.find("termList")]
        if any(t is None for t in terms):
            raise Refusal("untypedTerm", "a terminal on %r's wire could not be found" % label)
        new_tree = ET.Element("TypeDesc", {"Type": new_t})
        dots = []
        if sink:
            if terms[0] is term:
                raise Refusal("typePropagates", "%r is the first terminal of its wire" % label)
            src, _ = self.term_type(terms[0])
            dsw = aixml2vi.call_input_dot(src, new_tree)
            if dsw not in (None, 2048):
                raise Refusal("typePropagates", "the wire into %r is no plain number" % label)
            self.set_dot(term, self.term_type(term)[1], dsw)
            dots.append({"terminal": label, "dot": bool(dsw)})
        else:
            if terms[0] is not term:
                raise Refusal("typePropagates", "%r is not the source of its wire" % label)
            for t in terms[1:]:
                kind = self.sink_kind(t)
                want, sdco = self.term_type(t)
                dsw = aixml2vi.call_input_dot(new_tree, want)
                if kind == "indicator" and dsw not in (None, 2048):
                    raise Refusal("typePropagates", "an indicator on %r's wire is no plain number" % label)
                self.set_dot(t, sdco, dsw)
                dots.append({"sink": kind, "uid": t.get("uid"), "dot": bool(dsw)})
            kind_el = sig.find("lastSignalKind")
            if kind_el is not None:
                kind_el.text = str((int(kind_el.text) & ~0xFF) | aixml2vi.TYPE_CODE[new_t])
        state = sig.find("state")
        coerced = any(int(t.findtext("objFlags") or 0) & DOT_FLAG for t in terms)
        if state is not None:
            s = int(state.text)
            state.text = str(s | COERCED_SIGNAL if coerced else s & ~COERCED_SIGNAL)
        return dots

    # ---- the pane's in-place hints, as LabVIEW saves them
    def inplace_pairs(self):
        """Pane outputs wired straight from a pane control, read BEFORE the edit: (output slot,
        input slot, same type). LabVIEW saves the hint its compile at LOAD computed, so the state
        before the edit decides: an output in place with its control (0x0400 | input slot) when the
        two types agree, none when they differ - Rep A.vi, a I32 into r U16, kept 0x0D00 from the
        U16 state it was loaded in, and setting r to I32 then saved 0x0900 (2026-12-06). Hints
        through nodes (Add's output in place with an input) are the compiler's and left alone."""
        pairs = []
        for sig in self.signals:
            uids = [e.get("uid") for e in sig.find("termList")]
            if len(uids) != 2:
                continue
            src, dst = (self.by_uid.get(u) for u in uids)
            if src is None or dst is None or src.get("class") != "fPTerm" or dst.get("class") != "fPTerm":
                continue
            a, b = (self.by_uid.get(t.find("dco").get("uid")) for t in (src, dst))
            if a is None or b is None or tid(a) is None or tid(b) is None:
                continue
            fa, fb = (int(x.findtext("objFlags") or 0) for x in (a, b))
            if not (fa & 0x10000 and fb & 0x10000) or fa & 1 or not fb & 1:
                continue
            same = aixml2vi.type_sig(self.bundle.heap_type_tree(tid(a), snapshot=True)) == \
                aixml2vi.type_sig(self.bundle.heap_type_tree(tid(b), snapshot=True))
            pairs.append((int(b.findtext("conNum") or 0), int(a.findtext("conNum") or 0), same))
        return pairs

    def write_inplace(self):
        ref = self.bundle.main.find("CONP/Section/TypeDesc")
        fn = self.trees.get(int(ref.get("TypeID"))) if ref is not None else None
        kids = [c for c in fn if c.tag == "TypeDesc"] if fn is not None else []
        for out_slot, in_slot, same in self.pairs:
            if out_slot >= len(kids) or kids[out_slot].get("ref.Flags") is None:
                continue
            flags = int(kids[out_slot].get("ref.Flags"), 16) & ~0x040F
            if same:
                flags |= 0x0400 | in_slot
            kids[out_slot].set("ref.Flags", "0x%04X" % flags)

    # ---- the type table, as LabVIEW rebuilds it
    def write_types(self):
        old_top = dict(self.bundle.toplevel)
        table = lvheap.TypeTable.__new__(lvheap.TypeTable)
        table.flat, table.canon, table.toplevel = [], {}, []
        for i in sorted(self.trees):
            table.toplevel.append(table.register(self.trees[i]))
        new_top = {i: f for i, f in zip(sorted(self.trees), table.toplevel)}
        vctp = self.bundle.main.find("VCTP")
        vctp.remove(vctp.find("Section"))
        sec = table.vctp_section(self.dir, os.path.splitext(os.path.basename(self.main_xml))[0])
        if sorted(self.trees) != list(range(1, len(self.trees) + 1)):
            raise Refusal("typeTable", "the consolidated type list is not contiguous")
        vctp.append(sec)
        at = {id(t): i for i, t in self.trees.items()}
        for e, tree in self.class_ids:
            e.text = "%04X" % at[id(tree)]
        pw = self.bundle.main.find("BDPW/Section/Password")
        if pw is not None and pw.get("SaltFlatTypeID") is not None:
            old = int(pw.get("SaltFlatTypeID"))
            cpc2 = self.bundle.main.find("CPC2/Section/TypeDesc")
            cands = [int(cpc2.get("TypeID"))] if cpc2 is not None else []
            cands += [i for i, f in old_top.items() if f == old]
            hit = next((i for i in cands if old_top.get(i) == old), None)
            if hit is not None:
                pw.set("SaltFlatTypeID", str(new_top[hit]))

    def stamp(self):
        ins = self.bundle.main.find("LVSR/Section/Instrument")
        if ins is not None:
            ins.set("InStBit13", "1")
            ins.set("Signature", "%032x" % random.getrandbits(128))
        guid = self.bundle.main.find("RTSG/Section/Guid")
        if guid is not None:
            guid.text = "%032x" % random.getrandbits(128)

    def save(self):
        self.write_inplace()
        self.write_types()
        self.stamp()
        self.fp_tree.write(self.fp_path, encoding="utf-8", xml_declaration=True)
        self.bd_tree.write(self.bd_path, encoding="utf-8", xml_declaration=True)
        ET.ElementTree(self.bundle.main).write(self.main_xml, encoding="utf-8", xml_declaration=True)


def main(argv):
    main_xml, spec_file = argv[1], argv[2]
    with open(spec_file, encoding="utf-8") as f:
        spec = json.load(f)
    try:
        edit = Edit(main_xml)
        for label, t in (spec.get("controls") or {}).items():
            edit.set_control(label, t)
        for label, t in (spec.get("constants") or {}).items():
            edit.set_constant(label, t)
        edit.save()
    except Refusal as r:
        print("CANNOT SET (%s): %s" % (r.kind, r), file=sys.stderr)
        return 2
    except lvheap.RawTypeError as e:
        print("CANNOT SET (typeTable): %s" % e, file=sys.stderr)
        return 2
    print(json.dumps({"changed": edit.changed}))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
