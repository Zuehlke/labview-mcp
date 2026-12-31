"""Turn a COMPOSED one-control VI (a pylabview bundle, readRSRC -x, of what aixml2vi.py wrote for
`<VI><Control .../></VI>`) into a TYPEDEF .ctl, in place, as LabVIEW saves one - with no LabVIEW.

    python -I pylv-compose-ctl.py <main.xml> <file name of the .ctl>
    python -I pylv-compose-ctl.py <main.xml> <X.ctl> --private-data <X.lvclass> [--empty]

The bundle is then rebuilt to the .ctl path (pylabview readRSRC -c).

What a typedef .ctl is, read off LabVIEW 2026's own saves of lvai_create_typedef (Gain.ctl a DBL,
Mode.ctl a U16 enum, Limits.ctl a cluster of two DBL) against the composer's VI of the same
control, 2026-12-06 (docs/typedef-disconnect.md §14):

- RSRC type LVCC (a VI is LVIN); LVSR named after the file, `TypeDefVI` 1, `InlinableDiagram` 0,
  the toolbar's run/abort buttons hidden (ViBhBit2-4, FreeRunButton, AbortButton), Instrument type
  `Control` without InStBit23; no BDPW and no STRG block; LIvi holds an empty <LVCC/>;
- the TYPE TABLE starts with the typedef: consolidated type 1 is TypeDef{the control's type,
  Nested, + Label "<file>.ctl"}, and CONP and CPC2 name it; the panel's heap types follow it
  (DTHP IndexShift 2). LabVIEW also lists data-space types (DSInit tables, the FP DCO table);
  a composed VI carries none either, and LabVIEW loads both;
- the front panel's control is a PLAIN control typed with its heap type (no typedef holder - that
  is what an INSTANCE carries), with no `termListLength`: it has no diagram terminal;
- the block diagram is empty: one root node with no terminals, nothing else (BD_HEAP below,
  LabVIEW's own, byte for byte as the reader writes it).

Not composed (the caller lets LabVIEW do these): a STRICT typedef - LabVIEW writes the TypeDef's
Flag1 as a value of unknown derivation (0xE73B0149 for a DBL); element typedefs inside it; a
refnum whose element is a typedef. Where LabVIEW places the control on the .ctl's panel depends on
how it was pasted; the composer's place is kept.

--private-data makes it a class's PRIVATE DATA CONTROL as LabVIEW 2026 writes a new one (read off
Empty, Prop, Child and Impl.lvclass, 2026-12-24, docs/lvclass-creation.md §11): besides the above a
STRICT typedef, `IsPrivateDataForUDClass` 1, the class in LIBN, a VILB link with an empty path in
LIvi, and the TypeDef named by the class AND the control, its Flag1 the time of the change in
LabVIEW seconds since 1904 UTC. --empty takes the cluster's one element out again: the composer
builds no empty cluster, and a class without fields has one. The cluster gets the SHELL LabVIEW draws
round private data (labview_shell) and the type table only the types the panel uses (used_types):
issue #333, an EXE of LabVIEW 2025 that ended at startup on a class whose control had neither.

Prints one JSON object: {"typedef": "<file>.ctl", "heapTypes": n}. Refuses (exit 2,
`CANNOT SET (<kind>): ...`) a bundle that is not one front-panel control.
"""
import copy
import datetime
import json
import os
import sys
import xml.etree.ElementTree as ET

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "aixml-pylabview"))
import class_stamps  # noqa: E402
import lvheap  # noqa: E402

HIDDEN_BUTTONS = ("ViBhBit2", "ViBhBit3", "ViBhBit4", "FreeRunButton", "AbortButton")

BD_HEAP = """<?xml version='1.0' encoding='utf-8'?>
<SL__rootObject class="oHExt" uid="2">
  <root class="diag" uid="3">
    <zPlaneList elements="0" />
    <nodeList elements="1">
      <SL__arrayElement class="sRN" uid="7">
        <termList elements="0" />
        <bounds>(0, 0, 0, 0)</bounds>
        <shortCount>1</shortCount>
        </SL__arrayElement>
      </nodeList>
    <signalList elements="0" />
    <bgColor>00FFFFFF</bgColor>
    </root>
  <pBounds>(0, 0, 0, 0)</pBounds>
  <dBounds>(0, 0, 0, 0)</dBounds>
  <instrStyle>31</instrStyle>
  </SL__rootObject>
"""


class Refusal(Exception):
    def __init__(self, kind, message):
        super().__init__(message)
        self.kind = kind


def modified_now():
    """The time now as LabVIEW stamps a type's change: seconds since 1904 UTC."""
    return int((datetime.datetime.now(datetime.timezone.utc) -
                datetime.datetime(1904, 1, 1, tzinfo=datetime.timezone.utc)).total_seconds()) & 0xFFFFFFFF


def empty_cluster(dco, trees, wanted):
    """The cluster control with its elements taken out: off its pane, and out of its types."""
    ddo = dco.find("ddo")
    pane = ddo.find("paneHierarchy/zPlaneList") if ddo is not None else None
    if pane is None or ddo.get("class") != "stdClust":
        raise Refusal("notACluster", "the control to empty is no cluster")
    # the elements stand on the cluster's pane, and its ddoList names them again: LabVIEW 2026 DIED
    # loading a class whose list still named one that was gone ("Unswizzle record", 2026-12-24)
    for held in (pane, ddo.find("ddoList")):
        if held is not None:
            for child in list(held):
                held.remove(child)
            held.set("elements", "0")
    for tree in trees:
        if tree.get("Type") == "Cluster" and tree.get("Label") == wanted:
            for child in [c for c in tree if c.tag == "TypeDesc"]:
                tree.remove(child)


# The shell LabVIEW 2026 draws round private data - the same in all ten reference classes of
# tests/.../Fixtures/new-class whatever their fields, but for bounds: per part (partID) what the
# composer's ordinary cluster has otherwise. An empty string removes the element.
WINDOW_PARTS = {"39": {"objFlags": "3442"}, "38": {"objFlags": "3442"}, "44": {"objFlags": "3443"}}
CLUSTER_PARTS = {"28": {"objFlags": "2355", "fgColor": "00A6A6A6", "bgColor": "00A6A6A6"},
                 "66": {"refListLength": "", "hGrowNodeListLength": "", "rsrcID": "21607"}}
PANE_PARTS = {"16": {"howGrow": "5"},
              "44": {"howGrow": "10", "image/ImageResID": "-365", "fgColor": "00B3B3B3", "bgColor": "00B3B3B3"},
              "28": {"fgColor": "00969696"},
              "66": {"refListLength": "", "hGrowNodeListLength": ""}}
PRIVATE_DATA_FLAGS = "39845892"     # 0x2600004: bit 0x2000000 set and 0x2000 clear against a panel's cluster


def labview_shell(root, dco):
    """The window and the cluster of a private data control as LabVIEW writes them (issue #333)."""
    def put(element, path, value):
        parent_path, _, tag = path.rpartition("/")
        parent = element.find(parent_path) if parent_path else element
        child = parent.find(tag) if parent is not None else None
        if value == "":
            if child is not None:
                parent.remove(child)
        elif child is not None:
            child.text = value
        elif parent is not None:
            ET.SubElement(parent, tag).text = value

    def parts(holder, wanted):
        for part in holder.find("partsList"):
            for path, value in wanted.get(part.findtext("partID"), {}).items():
                put(part, path, value)

    ddo = dco.find("ddo")
    inner = ddo.find("paneHierarchy") if ddo is not None else None
    window = root.find("root/paneHierarchy")
    if ddo is None or ddo.get("class") != "stdClust" or inner is None or window is None:
        raise Refusal("notACluster", "the private data control is no cluster")
    put(window, "objFlags", "2492464")
    parts(window, WINDOW_PARTS)
    put(dco, "objFlags", "")
    put(ddo, "objFlags", PRIVATE_DATA_FLAGS)
    put(ddo, "description", "")
    parts(ddo, CLUSTER_PARTS)
    label = next((p for p in ddo.find("partsList") if p.findtext("partID") == "16"), None)
    if label is not None:
        put(label, "textRec/flags", "")
    parts(inner, PANE_PARTS)
    put(root, "blinkList", "")


def used_types(root):
    """The panel's heap types in the order its objects name them, renumbered from 1. The composer lists
    the types of the PARTS a control was built from as well: every private data control carried an error
    cluster none of its fields has. Returns the old numbers."""
    order = {}
    for e in root.iter():
        text = (e.text or "").strip()
        if text.startswith("TypeID(") and text.endswith(")") and text[7:-1].isdigit():
            e.text = "TypeID(%d)" % order.setdefault(int(text[7:-1]), len(order) + 1)
    return list(order)


def dangling(root):
    """The uids a panel heap REFERS to (an element with a uid and no class) and does not hold."""
    held = {e.get("uid") for e in root.iter() if e.get("class")}
    return sorted({e.get("uid") for e in root.iter() if e.get("uid") and not e.get("class")} - held)


def compose(main_xml, ctl_name, class_file=None, empty=False):
    folder = os.path.dirname(os.path.abspath(main_xml))
    base = os.path.splitext(os.path.basename(main_xml))[0]
    fp_path = os.path.join(folder, base + "_FPHb.xml")
    bundle = lvheap.Bundle(main_xml)
    main = bundle.main

    fp = ET.parse(fp_path)
    dcos = [e for e in fp.getroot().iter() if e.get("class") == "fPDCO"]
    if len(dcos) != 1:
        raise Refusal("notOneControl", "the panel holds %d controls, a typedef one" % len(dcos))
    dco = dcos[0]
    t = dco.findtext("typeDesc") or ""
    if not t.startswith("TypeID("):
        raise Refusal("untypedControl", "the control carries no type")
    slice_ = main.find("DTHP/Section/TypeDescSlice")
    count = int(slice_.get("Count"))
    inner = bundle.heap_type_tree(int(t[7:-1]), snapshot=True)
    heap = [bundle.heap_type_tree(i, snapshot=True) for i in range(1, count + 1)]

    if empty:
        empty_cluster(dco, [inner] + heap, inner.get("Label"))
    if class_file:
        labview_shell(fp.getroot(), dco)
        heap = [heap[i - 1] for i in used_types(fp.getroot())]
        count = len(heap)
        slice_.set("Count", str(count))

    # ---- the catalogue
    main.set("Type", "LVCC")
    sec = main.find("LVSR/Section")
    sec.set("Name", ctl_name)
    sec.find("Execution").set("TypeDefVI", "1")
    sec.find("Execution").set("StrictTypeDefVI", "0")
    sec.find("Execution2").set("InlinableDiagram", "0")
    buttons = sec.find("ButtonsHidden")
    for bit in HIDDEN_BUTTONS:
        buttons.set(bit, "1")
    instrument = sec.find("Instrument")
    instrument.set("Type", "Control")
    instrument.set("InStBit23", "0")
    for tag in ("BDPW", "STRG"):
        block = main.find(tag)
        if block is not None:
            main.remove(block)
    livi = main.find("LIvi/Section")
    for child in list(livi):
        livi.remove(child)
    link = ET.SubElement(livi, "LVCC")
    if class_file:
        sec.find("Execution").set("StrictTypeDefVI", "1")
        sec.find("Execution2").set("IsPrivateDataForUDClass", "1")
        vilb = ET.SubElement(link, "VILB", {"LinkSaveFlag": "2"})
        ET.SubElement(vilb, "LinkSaveQualName")
        ET.SubElement(ET.SubElement(vilb, "LinkSavePathRef", {"Ident": "PTH0", "TpVal": "1"}), "String")
        libn = ET.Element("LIBN")
        ET.SubElement(ET.SubElement(libn, "Section", {"Index": "0", "Format": "inline"}), "Library").text = class_file
        main.insert(0, libn)

    # ---- the type table: the typedef first, then the panel's heap types
    typedef = ET.Element("TypeDesc", {
        "Type": "TypeDef", "Flag1": "0x%08X" % modified_now() if class_file else "0x0", "Format": "inline"})
    nested = copy.deepcopy(inner)
    nested.set("Nested", "True")
    typedef.append(nested)
    if class_file:
        ET.SubElement(typedef, "Label", {"Text": class_file})
    ET.SubElement(typedef, "Label", {"Text": ctl_name})
    table = lvheap.TypeTable()
    table.toplevel.append(table.register(typedef))
    for tree in heap:
        table.toplevel.append(table.register(tree))
    vctp = main.find("VCTP")
    vctp.remove(vctp.find("Section"))
    vctp.append(table.vctp_section(folder, base))
    slice_.set("IndexShift", "2")
    for tag in ("CONP", "CPC2"):
        main.find(tag + "/Section/TypeDesc").set("TypeID", "1")

    # ---- the panel: the control has no diagram terminal; the diagram is empty
    stale = dco.find("termListLength")
    if stale is not None:
        dco.remove(stale)
    lost = dangling(fp.getroot())
    if lost:
        raise Refusal("danglingReference", "the panel refers to objects it does not hold: uid " + ", ".join(lost))
    fp.write(fp_path, encoding="utf-8", xml_declaration=True)
    if class_file and not class_stamps.stamp(main, folder, int(typedef.get("Flag1"), 0)):
        raise Refusal("noVits", "the composed control has no readable VITS block for the class's stamp")
    with open(os.path.join(folder, base + "_BDHb.xml"), "w", encoding="utf-8", newline="\n") as f:
        f.write(BD_HEAP)
    ET.ElementTree(main).write(main_xml, encoding="utf-8", xml_declaration=True)
    return {"typedef": ctl_name, "heapTypes": count}


def main(argv):
    args, empty = [a for a in argv[1:] if a != "--empty"], "--empty" in argv
    if len(args) not in (2, 4) or (len(args) == 4 and args[2] != "--private-data") or (empty and len(args) != 4):
        sys.exit(__doc__)
    try:
        result = compose(args[0], args[1], args[3] if len(args) == 4 else None, empty)
    except Refusal as r:
        print("CANNOT SET (%s): %s" % (r.kind, r), file=sys.stderr)
        return 2
    except lvheap.RawTypeError as e:
        print("CANNOT SET (typeTable): %s" % e, file=sys.stderr)
        return 2
    print(json.dumps(result))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
