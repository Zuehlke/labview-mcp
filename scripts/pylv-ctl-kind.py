"""Change a .ctl's KIND - Control, Type Def or Strict Type Def - in an extracted pylabview bundle
(readRSRC -x), in place, as LabVIEW's own kind change writes it - with no LabVIEW.

    python -I pylv-ctl-kind.py <main.xml> <control|typedef|strict> <file name of the .ctl> [--flag1 0x...]

The bundle is then rebuilt to the .ctl path (pylabview readRSRC -c).

What a kind change is, read off LabVIEW 2026's own (VI Server `Control VI Type` written, then
Save.Instrument) on a DBL, a U16 enum and a cluster, every direction, 2026-12-14
(docs/typedef-disconnect.md §15). LabVIEW's file differs from the one before in three places and
nothing else (beyond what every save rewrites: Signature, the two LVSR hashes, InStBit13/23, HIST):

- LVSR Execution `TypeDefVI` and `StrictTypeDefVI`: 0/0 a Control, 1/0 a Type Def, 1/1 a Strict
  Type Def;
- consolidated type 1 (VCTP TopLevel Index 1): the control's own type in a Control; in the other
  two a TypeDef wrapper nesting that type, labelled with the owning libraries (LIBN, outermost
  first) and then the file name;
- the wrapper's Flag1: 0 in a Type Def; in a Strict one the time of the change, whole seconds
  since 1904-01-01 UTC. Strict back to Type Def writes 0 again.

The flat type list is then rebuilt as LabVIEW writes it: each TopLevel entry in order, its
referenced types first (post-order), a type equal to one already listed not listed again. So a
Control's own type and the panel's copy of it are ONE flat entry, and a Type Def's are two.

Refuses (exit 2, `CANNOT SET (<kind>): ...`): a file that is not a control, a class's private
data, a type table with a type pylabview keeps raw (its bytes name flat ids), a typedef whose
consolidated type 1 is no TypeDef wrapper, a flag-patched .ctl whose type 1 is still a connector
pane, and a table holding a second wrapper of the file's own name (a shape an outside hand-over
reports in CPC2 and that was not measured here). Prints one JSON object:
{"from": kind, "to": kind, "flag1": "0x..."|null, "flatTypes": [before, after]}.
"""
import copy
import json
import sys
import time
import xml.etree.ElementTree as ET

LABVIEW_EPOCH_OFFSET = 2082844800      # seconds from 1904-01-01 to 1970-01-01, both UTC
KINDS = ("control", "typedef", "strict")


class Refusal(Exception):
    def __init__(self, kind, message):
        super().__init__(message)
        self.kind = kind


def is_type(el):
    return el.tag == "TypeDesc" and el.get("Type") is not None


def kind_of(execution):
    if execution.get("StrictTypeDefVI") == "1":
        return "strict"
    return "typedef" if execution.get("TypeDefVI") == "1" else "control"


def canonical(el):
    """A key for 'the same type': attributes sorted, children in order."""
    parts = [el.tag, sorted(el.attrib.items()), (el.text or "").strip()]
    parts.extend(canonical(c) for c in el)
    return repr(parts)


class FlatTable:
    """The flat list rebuilt from the old one: post-order, de-duplicated."""

    def __init__(self, old_flats):
        self.old = old_flats
        self.flat = []
        self.index = {}

    def add(self, el):
        key = canonical(el)
        if key not in self.index:
            self.flat.append(el)
            self.index[key] = len(self.flat) - 1
        return self.index[key]

    def from_old(self, fid):
        return self.add(self.rewrite(self.old[fid]))

    def rewrite(self, el):
        """A copy of `el` whose references name the NEW flat ids."""
        out = ET.Element(el.tag, dict(el.attrib))
        out.text, out.tail = el.text, None
        for child in el:
            if child.tag == "TypeDesc" and child.get("TypeID") is not None and child.get("Type") is None:
                ref = copy.deepcopy(child)
                ref.set("TypeID", str(self.from_old(int(child.get("TypeID")))))
                out.append(ref)
            elif is_type(child):
                out.append(self.rewrite(child))     # a nested (inline) type: its references too
            else:
                out.append(copy.deepcopy(child))
        return out


def nested_attrs(attrib, nested):
    """The attributes with `Nested="True"` placed second, as LabVIEW lists it, or taken out."""
    items = [(k, v) for k, v in attrib.items() if k != "Nested"]
    if nested:
        items.insert(1, ("Nested", "True"))
    return dict(items)


def change(main_xml, target, ctl_name, flag1=None):
    if target not in KINDS:
        raise Refusal("badKind", "kind must be one of %s" % ", ".join(KINDS))
    tree = ET.parse(main_xml)
    main = tree.getroot()
    sec = main.find("LVSR/Section")
    if sec is None:
        raise Refusal("noLvsr", "the bundle has no LVSR block")
    instrument = sec.find("Instrument")
    if instrument is None or instrument.get("Type") != "Control":
        raise Refusal("notAControl", "only a .ctl has a kind (Instrument Type %r)"
                      % (instrument.get("Type") if instrument is not None else None))
    ex2 = sec.find("Execution2")
    if ex2 is not None and ex2.get("IsPrivateDataForUDClass") == "1":
        raise Refusal("classPrivateData", "a class's private data control has no kind to change")
    execution = sec.find("Execution")
    source = kind_of(execution)

    vctp = main.find("VCTP/Section")
    flats = [c for c in vctp if is_type(c)]
    toplevel = vctp.find("TopLevel")
    entries = toplevel.findall("TypeDesc")
    for f in flats:
        if f.get("Format") == "bin":
            raise Refusal("rawType", "the type table holds a type pylabview keeps raw (%s)" % f.get("Type"))
    first = [e for e in entries if e.get("Index") == "1"]
    if len(first) != 1:
        raise Refusal("noTypeOne", "the type table has no consolidated type 1")
    item1 = flats[int(first[0].get("FlatTypeID"))]

    if item1.get("Type") == "Function":
        raise Refusal("needsLabviewSave", "type 1 is a connector pane (a flag-patched .ctl LabVIEW never "
                      "saved) - lvai_resave_ctl first")
    for e in entries:
        t = flats[int(e.get("FlatTypeID"))]
        if e.get("Index") != "1" and t.get("Type") == "TypeDef" and \
                any(l.get("Text") == ctl_name for l in t.findall("Label")):
            raise Refusal("ownWrapperElsewhere", "consolidated type %s is a second wrapper of this file's "
                          "own name - a shape not measured" % e.get("Index"))
    if source == "control":
        own = item1
    else:
        if item1.get("Type") != "TypeDef":
            raise Refusal("noWrapper", "a %s whose type 1 is %s, not a TypeDef wrapper" % (source, item1.get("Type")))
        inner = [c for c in item1 if is_type(c)]
        if len(inner) != 1:
            raise Refusal("noWrapper", "the TypeDef wrapper nests %d types" % len(inner))
        own = ET.Element(inner[0].tag, nested_attrs(inner[0].attrib, False))
        own.extend(copy.deepcopy(c) for c in inner[0])

    if target == "control":
        new1 = copy.deepcopy(own)
        stamp = None
    else:
        if source == target:
            stamp = item1.get("Flag1")
        elif target == "strict":
            stamp = flag1 or "0x%X" % (int(time.time()) + LABVIEW_EPOCH_OFFSET)
        else:
            stamp = "0x0"
        if source == "control":
            new1 = ET.Element("TypeDesc", {"Type": "TypeDef", "Flag1": stamp, "Format": "inline"})
            nested = ET.Element(own.tag, nested_attrs(own.attrib, True))
            nested.extend(copy.deepcopy(c) for c in own)
            new1.append(nested)
            libn = main.find("LIBN/Section")
            names = [l.text or "" for l in libn.findall("Library")] if libn is not None else []
            for name in names + [ctl_name]:
                ET.SubElement(new1, "Label", {"Text": name})
        else:
            new1 = copy.deepcopy(item1)
            new1.set("Flag1", stamp)

    # ---- the flat table, rebuilt in LabVIEW's order
    old = list(flats)
    item1_fid = len(old)
    old.append(new1)                         # type 1's new form, rewritten against the OLD ids
    table = FlatTable(old)
    new_ids = []
    for e in entries:
        fid = item1_fid if e.get("Index") == "1" else int(e.get("FlatTypeID"))
        new_ids.append(table.from_old(fid))
    for f in flats:
        vctp.remove(f)
    for i, el in enumerate(table.flat):
        vctp.insert(i, el)
    for e, fid in zip(entries, new_ids):
        e.set("FlatTypeID", str(fid))

    execution.set("TypeDefVI", "0" if target == "control" else "1")
    execution.set("StrictTypeDefVI", "1" if target == "strict" else "0")
    tree.write(main_xml, encoding="utf-8", xml_declaration=True)
    return {"from": source, "to": target, "flag1": stamp if target != "control" else None,
            "flatTypes": [len(flats), len(table.flat)]}


def main(argv):
    args = argv[1:]
    flag1 = None
    if "--flag1" in args:
        i = args.index("--flag1")
        flag1 = args[i + 1]
        del args[i:i + 2]
    try:
        result = change(args[0], args[1], args[2], flag1)
    except Refusal as r:
        print("CANNOT SET (%s): %s" % (r.kind, r), file=sys.stderr)
        return 2
    print(json.dumps(result))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
