"""Replace PRIMITIVE nodes of a VI in an EXTRACTED bundle (pylabview readRSRC -x), in place, as
LabVIEW's right-click > Replace saves it - with no LabVIEW.

    python -I pylv-replace-primitive.py <main.xml> <spec.json>
    python -I pylv-replace-primitive.py --list <main.xml> <spec.json>

spec.json: {"from": "Add", "to": "Subtract", "occurrences": [0, 2]}  (occurrences optional: all)

What LabVIEW changes, measured 2026-12-06 on LabVIEW 2026 by a diff of a VI before and after its
own Replace (Add -> Subtract, Less? -> Greater Or Equal?, To Unsigned Word Integer -> To Long
Integer; docs/in-place-edits.md §13): it inserts a NEW node with fresh uids at the front of the
diagram's node list, carrying the new primResID and the new primIndex on the node AND on every
terminal's dco, with the terminals' termBounds and the node's bounds unchanged. Everything else in
the diff follows from the new node's position (the type table renumbered by node order, the
z-order) or is compile output (shortCount, clumpNum) and the VI's Instrument Signature and RTSG
Guid. So this script patches primResID and primIndex IN PLACE - uids, node order and types kept,
which LabVIEW reads as the same diagram - and writes a new Signature and Guid.

It takes a pair only where the result is KNOWN to keep every wire and every type:
- both primitives are in one FAMILY whose output type follows its inputs by the same rule
  (FAMILIES below), and
- the two harvested parts (aixml-pylabview/parts/prim__<rid>.xml) have the same terminal layout:
  count, dco class, parmIndex and termBounds per terminal (And -> Or is refused: Or's terminals
  are 10 pixels high, And's 12), and the node being replaced has that layout too, and
- every terminal of the node carries a type the family takes alike (TERM_TYPES).

What it REFUSES (exit 2, `CANNOT SET (<kind>): ...`), so the server lets LabVIEW do it:
unknownPrimitive, primitiveNotFound, notOneFamily, shapeDiffers, termTypes, occurrenceRange, occurrenceOrder
(`occurrences` picking some of several matches: LabVIEW's Traverse order is NOT heap order -
two Add nodes listed by LabVIEW as (159,100), (104,120) stand in the heap the other way round,
2026-12-06), noDonor.

Prints one JSON object: {"from": rid, "to": rid, "fromBefore", "toBefore", "matches": [{"left",
"top"}...], "replaced": n}
(--list: {"fromCount", "toCount", "matches"} and nothing written).
"""
import json
import os
import random
import sys
import xml.etree.ElementTree as ET

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "aixml-pylabview"))
import aixml2vi  # noqa: E402
import lvheap  # noqa: E402

PARTS = os.path.join(HERE, "aixml-pylabview", "parts")

# Families of primitives that take the same inputs and give the same output type for them.
# Equal?/Not Equal? are apart from the ordering comparisons: they take refnums and more, which
# Greater? does not. Add/Subtract/Multiply take numerics alike - not timestamps (ts - ts is DBL)
# nor units (Multiply combines them), which TERM_TYPES keeps out.
FAMILIES = {
    "arithmetic": {"1050", "1051", "1052"},                      # Add, Subtract, Multiply
    "incrementDecrement": {"1057", "1058"},
    "ordering": {"1103", "1104", "1110", "1111"},                # >=, <=, >, <
    "equality": {"1102", "1105"},                                # Equal?, Not Equal?
    "compareToZero": {"1113", "1114", "1115", "1116", "1117", "1118"},
    "logic": {"1061", "1062", "1063", "1071", "1072", "1073"},   # And Or Xor Nand Nor Nxor
}
NUMERIC = {"NumInt8", "NumInt16", "NumInt32", "NumInt64", "NumUInt8", "NumUInt16", "NumUInt32",
           "NumUInt64", "NumFloat32", "NumFloat64", "NumFloatExt"}
TERM_TYPES = {
    "arithmetic": NUMERIC,
    "incrementDecrement": NUMERIC,
    "ordering": NUMERIC | {"Boolean", "String"},
    "equality": NUMERIC | {"Boolean", "String"},
    "compareToZero": NUMERIC | {"Boolean"},
    "logic": {"Boolean", "NumInt8", "NumInt16", "NumInt32", "NumInt64", "NumUInt8", "NumUInt16",
              "NumUInt32", "NumUInt64"},
}


class Refusal(Exception):
    def __init__(self, kind, message):
        super().__init__(message)
        self.kind = kind


def family_of(rid):
    return next((f for f, rids in FAMILIES.items() if rid in rids), None)


def layout(prim):
    """A prim node's terminal layout: (dco class, parmIndex, termBounds) per terminal, in order."""
    out = []
    tl = prim.find("termList")
    for term in (tl if tl is not None else []):
        dco = term.find("dco")
        if dco is None:
            out.append(None)
            continue
        out.append((dco.get("class"), dco.findtext("parmIndex") or "0", (dco.findtext("termBounds") or "").strip()))
    return out


def donor(rid):
    path = os.path.join(PARTS, "prim__%s.xml" % rid)
    if not os.path.exists(path):
        raise Refusal("noDonor", "no harvested part for primitive %s" % rid)
    node = ET.parse(path).getroot().find("heap/SL__arrayElement")
    if node is None or node.get("class") != "prim":
        raise Refusal("noDonor", "the part for primitive %s holds no prim node" % rid)
    return node


def prim_index(node):
    return node.findtext("primIndex")


class Edit:
    def __init__(self, main_xml, spec):
        self.main_xml = main_xml
        self.dir = os.path.dirname(os.path.abspath(main_xml))
        base = os.path.splitext(os.path.basename(main_xml))[0]
        self.bd_path = os.path.join(self.dir, base + "_BDHb.xml")
        self.bd_tree = ET.parse(self.bd_path)
        self.bd = self.bd_tree.getroot()
        self.bundle = lvheap.Bundle(main_xml)
        # the main XML as pylabview wrote it, for WRITING: lvheap.Bundle is a read-only view that
        # rewrites raw types for reading (a TLS configuration refnum, RefType 36, inline; sets and
        # maps; labels decoded) - saved back, pylabview lost their bytes and LabVIEW refused to load
        # the VI (load error 1, t243/t250/t252 of the branch acceptance project, 2026-12-10)
        self.main_raw = ET.parse(main_xml).getroot()
        names, _ = aixml2vi.load_names()
        self.from_name, self.to_name = spec.get("from") or "", spec.get("to") or ""
        self.from_rid, self.to_rid = names.get(self.from_name), names.get(self.to_name)
        self.occurrences = spec.get("occurrences")

    def nodes(self, rid):
        return [e for e in self.bd.iter() if e.get("class") == "prim" and aixml2vi.prim_res_id(e) == rid]

    @staticmethod
    def position(node):
        b = [int(x) for x in (node.findtext("bounds") or "(0, 0, 0, 0)").strip("() ").split(",")]
        return {"left": b[1], "top": b[0]}

    def listing(self):
        if self.from_rid is None:
            raise Refusal("unknownPrimitive", "the name tables know no primitive %r" % self.from_name)
        found = self.nodes(self.from_rid)
        return {"fromCount": len(found),
                "toCount": len(self.nodes(self.to_rid)) if self.to_rid else None,
                "matches": [self.position(n) for n in found]}

    def term_type(self, dco):
        t = dco.findtext("typeDesc")
        if not t or not t.startswith("TypeID("):
            return None
        tree = self.bundle.heap_type_tree(int(t[7:-1]), snapshot=True)
        if tree.find(".//PhysUnit") is not None:
            return "unit"
        return tree.get("Type")

    def replace(self):
        for name, rid in ((self.from_name, self.from_rid), (self.to_name, self.to_rid)):
            if rid is None:
                raise Refusal("unknownPrimitive", "the name tables know no primitive %r" % name)
        fam = family_of(self.from_rid)
        if fam is None or self.to_rid not in FAMILIES[fam]:
            raise Refusal("notOneFamily", "%r and %r are not of one family whose wires and types carry over"
                          % (self.from_name, self.to_name))
        src, dst = donor(self.from_rid), donor(self.to_rid)
        if layout(src) != layout(dst):
            raise Refusal("shapeDiffers", "%r and %r have different terminal layouts" % (self.from_name, self.to_name))
        src_index, dst_index = prim_index(src), prim_index(dst)
        if (src_index is None) != (dst_index is None):
            raise Refusal("shapeDiffers", "%r and %r differ in whether they carry a primIndex"
                          % (self.from_name, self.to_name))
        found = self.nodes(self.from_rid)
        if not found:
            raise Refusal("primitiveNotFound", "no node is %r" % self.from_name)
        if self.occurrences is not None:
            if any(i >= len(found) for i in self.occurrences):
                raise Refusal("occurrenceRange", "`occurrences` names an index past the %d match(es)" % len(found))
            if sorted(self.occurrences) != list(range(len(found))):
                raise Refusal("occurrenceOrder", "`occurrences` picks some of %d matches, counted in LabVIEW's "
                              "traversal order" % len(found))
        targets = found
        to_before = len(self.nodes(self.to_rid))
        for node in targets:
            if layout(node) != layout(src):
                raise Refusal("shapeDiffers", "a %r node's terminals differ from the harvested part" % self.from_name)
            if prim_index(node) != src_index:
                raise Refusal("shapeDiffers", "a %r node carries primIndex %s, the part %s"
                              % (self.from_name, prim_index(node), src_index))
            for term in node.find("termList"):
                t = self.term_type(term.find("dco"))
                if t not in TERM_TYPES[fam]:
                    raise Refusal("termTypes", "a %r terminal carries %s, which %r may not take alike"
                                  % (self.from_name, t, self.to_name))
        for node in targets:
            node.find("primResID").text = self.to_rid
            for el in node.iter("primIndex"):
                el.text = dst_index
        self.stamp()
        self.bd_tree.write(self.bd_path, encoding="utf-8", xml_declaration=True)
        ET.ElementTree(self.main_raw).write(self.main_xml, encoding="utf-8", xml_declaration=True)
        return {"from": self.from_rid, "to": self.to_rid, "fromBefore": len(found), "toBefore": to_before,
                "matches": [self.position(n) for n in found], "replaced": len(targets)}

    def stamp(self):
        ins = self.main_raw.find("LVSR/Section/Instrument")
        if ins is not None:
            ins.set("InStBit13", "1")
            ins.set("Signature", "%032x" % random.getrandbits(128))
        guid = self.main_raw.find("RTSG/Section/Guid")
        if guid is not None:
            guid.text = "%032x" % random.getrandbits(128)


def main(argv):
    listing = len(argv) > 1 and argv[1] == "--list"
    args = argv[2:] if listing else argv[1:]
    main_xml, spec_file = args[0], args[1]
    with open(spec_file, encoding="utf-8") as f:
        spec = json.load(f)
    try:
        edit = Edit(main_xml, spec)
        result = edit.listing() if listing else edit.replace()
    except Refusal as r:
        print("CANNOT SET (%s): %s" % (r.kind, r), file=sys.stderr)
        return 2
    print(json.dumps(result))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
