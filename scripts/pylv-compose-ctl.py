"""Turn a COMPOSED one-control VI (a pylabview bundle, readRSRC -x, of what aixml2vi.py wrote for
`<VI><Control .../></VI>`) into a TYPEDEF .ctl, in place, as LabVIEW saves one - with no LabVIEW.

    python -I pylv-compose-ctl.py <main.xml> <file name of the .ctl>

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

Prints one JSON object: {"typedef": "<file>.ctl", "heapTypes": n}. Refuses (exit 2,
`CANNOT SET (<kind>): ...`) a bundle that is not one front-panel control.
"""
import copy
import json
import os
import sys
import xml.etree.ElementTree as ET

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "aixml-pylabview"))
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


def compose(main_xml, ctl_name):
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
    ET.SubElement(livi, "LVCC")

    # ---- the type table: the typedef first, then the panel's heap types
    typedef = ET.Element("TypeDesc", {"Type": "TypeDef", "Flag1": "0x0", "Format": "inline"})
    nested = copy.deepcopy(inner)
    nested.set("Nested", "True")
    typedef.append(nested)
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
    fp.write(fp_path, encoding="utf-8", xml_declaration=True)
    with open(os.path.join(folder, base + "_BDHb.xml"), "w", encoding="utf-8", newline="\n") as f:
        f.write(BD_HEAP)
    ET.ElementTree(main).write(main_xml, encoding="utf-8", xml_declaration=True)
    return {"typedef": ctl_name, "heapTypes": count}


def main(argv):
    try:
        result = compose(argv[1], argv[2])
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
