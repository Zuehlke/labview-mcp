"""Give a class's PRIVATE DATA CONTROL new fields, in an EXTRACTED bundle (pylabview readRSRC -x),
with no LabVIEW - lvai_add_class_field's file route (docs/lvclass-creation.md §10i).

    python -I pylv-class-add-fields.py <old main.xml> <composed main.xml> <class file name>

- <old main.xml>: the private data control as the .lvclass holds it, extracted;
- <composed main.xml>: the same cluster with the new fields appended, composed by aixml2vi.py from
  the reader's export of the old control and turned into a typedef by pylv-compose-ctl.py,
  extracted;
- <class file name>: e.g. `Pump.lvclass`.

The OLD control is the base and keeps what makes it the class's: its LIBN and the VILB link to the
class (LIvi), LVSR, the icon, the version block, the empty diagram. From the COMPOSED control it
takes everything the new fields change: the panel heap (FPHb, FPEx, FPSE, LIfp - the typedef links
of fields point at holder uids of that heap), the type tables (VCTP, DTHP, CONP, CPC2) and the font
table the panel's text refers to (FTAB). The TypeDef gets the class's two names, as LabVIEW writes
them (`Pump.lvclass`, `Pump.ctl`), and a new Flag1 - the type's modification time in LabVIEW
seconds since 1904 UTC (modified_stamp), which the VITS tag of class_stamps.py repeats. The data space is DROPPED
(LabVIEW derives it on load), a new Signature and RTSG Guid written - LabVIEW's add changed
nothing else in the head of the control.

Prints one JSON object: {"dataSpaceDropped": [...]} - the caller reads the fields back from the
rebuilt control. Refuses (exit 2, `CANNOT ADD (<kind>): ...`).
"""
import datetime
import json
import os
import re
import shutil
import sys
import uuid
import xml.etree.ElementTree as ET

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "aixml-pylabview"))
import class_stamps  # noqa: E402

TAKE = ("FPHb", "FPEx", "FPSE", "LIfp", "VCTP", "DTHP", "CONP", "CPC2", "FTAB")
DATA_SPACE = ("VICD", "TM80", "DFDS", "CCST", "LIds", "GCDI", "BNID", "NUID", "SUID", "CNST", "LPIN")


class Refusal(Exception):
    def __init__(self, kind, message):
        super().__init__(message)
        self.kind = kind


def typedef_of(main, names):
    """The VCTP TypeDef whose labels are `names`."""
    for td in main.iter("TypeDesc"):
        if td.get("Type") == "TypeDef" and [l.get("Text") for l in td.findall("Label")] == names:
            return td
    return None


def private_typedef(main):
    hits = [td for td in main.findall("VCTP/Section/TypeDesc") if td.get("Type") == "TypeDef"]
    # the class and its control; a class in a library has the library's name first
    # (PCTests 2026-12-15: refused as notPrivateData until then)
    hits = [td for td in hits if len(td.findall("Label")) >= 2 and
            (td.findall("Label")[-2].get("Text") or "").lower().endswith(".lvclass")]
    if len(hits) != 1:
        raise Refusal("notPrivateData", "the old control carries %d class TypeDefs" % len(hits))
    return hits[0]


def modified_stamp(old):
    """The TypeDef's Flag1: when the type was last changed, in LabVIEW seconds since 1904 UTC -
    0xE73B2179, 0xE73B36A9, 0xE73B3B0F were LabVIEW's three adds of 2026-12-06 at 14:28:09,
    15:58:33 and 16:17:19 UTC. Kept unchanged, LabVIEW took the grown type for the old one: the
    accessor wizard's Unbundle By Name stayed on the first field for a new string field."""
    now = int((datetime.datetime.now(datetime.timezone.utc) -
               datetime.datetime(1904, 1, 1, tzinfo=datetime.timezone.utc)).total_seconds())
    before = int(old, 0) if old else 0
    return max(now, before + 1) & 0xFFFFFFFF


def section_files(el):
    return [s for s in el.iter() if s.get("File")]


def merge(old_xml, new_xml, class_file):
    old_dir, new_dir = os.path.dirname(os.path.abspath(old_xml)), os.path.dirname(os.path.abspath(new_xml))
    old_base = os.path.splitext(os.path.basename(old_xml))[0]
    new_base = os.path.splitext(os.path.basename(new_xml))[0]
    old_tree, new_tree = ET.parse(old_xml), ET.parse(new_xml)
    old, new = old_tree.getroot(), new_tree.getroot()

    old_td = private_typedef(old)
    names = [l.get("Text") for l in old_td.findall("Label")]
    if names[-2].lower() != class_file.lower():
        raise Refusal("notPrivateData", "the control's TypeDef names %s, not %s" % (names[-2], class_file))
    ctl_name = names[-1]
    new_td = typedef_of(new, [ctl_name])
    if new_td is None:
        raise Refusal("composedNotTypedef", "the composed control has no TypeDef named %s" % ctl_name)
    for lab in new_td.findall("Label"):
        new_td.remove(lab)
    for text in names:
        ET.SubElement(new_td, "Label", {"Text": text})
    new_td.set("Flag1", "0x%08X" % modified_stamp(old_td.get("Flag1")))

    kids = list(old)
    for tag in TAKE:
        src = new.find(tag)
        dst = old.find(tag)
        if src is None:
            if dst is not None:
                old.remove(dst)
            continue
        for s in section_files(src):
            name = s.get("File")
            target = old_base + name[len(new_base):] if name.startswith(new_base) else name
            shutil.copyfile(os.path.join(new_dir, name), os.path.join(old_dir, target))
            s.set("File", target)
        if dst is not None:
            at = list(old).index(dst)
            old.remove(dst)
            old.insert(at, src)
        else:
            old.append(src)

    # uids: the composed panel's heap next to the old diagram's - the larger high-water mark
    mo, mn = old.find("MUID/Section"), new.find("MUID/Section")
    if mo is not None and mn is not None:
        mo.set("Value", str(max(int(mo.get("Value")), int(mn.get("Value")))))

    dropped = [b for b in DATA_SPACE if old.find(b) is not None]
    for b in dropped:
        old.remove(old.find(b))

    ins = old.find("LVSR/Section/Instrument")
    if ins is not None and ins.get("Signature"):
        ins.set("Signature", uuid.uuid4().hex)
    guid = old.find("RTSG/Section/Guid")
    if guid is not None:
        guid.text = uuid.uuid4().hex

    class_stamps.stamp(old, old_dir, int(new_td.get("Flag1"), 0))
    old_tree.write(old_xml, encoding="utf-8", xml_declaration=True)
    return {"dataSpaceDropped": dropped}


def main(argv):
    if len(argv) != 4:
        sys.exit(__doc__)
    try:
        print(json.dumps(merge(argv[1], argv[2], argv[3])))
    except Refusal as r:
        print("CANNOT ADD (%s): %s" % (r.kind, r), file=sys.stderr)
        sys.exit(2)


if __name__ == "__main__":
    main(sys.argv)
