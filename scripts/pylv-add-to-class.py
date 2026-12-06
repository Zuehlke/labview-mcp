"""Make an extracted VI or .ctl (a pylabview bundle, readRSRC -x) follow files that JOIN A CLASS
(or a library) - in place, with no LabVIEW. One file per call: an added file itself, a member of
the owner that links to one, or a caller outside the owner.

    python -I pylv-add-to-class.py <main.xml> <the file's own path> <spec.json>

spec.json: {"owner": "Pump.lvclass", "ownerPath": "C:\\p\\Pump\\Pump.lvclass",
            "items": ["C:\\p\\Mode.ctl", "C:\\p\\Helper.vi"], "insideOwner": true, "addLibn": true}

`insideOwner`: the file is (or becomes) a member of the owner, so its links to the items keep bare
names; `addLibn`: the file is one of the items and gets its LIBN.

What LabVIEW 2026 changes when lvai_add_to_class adds Mode.ctl and Helper.vi to Pump.lvclass and
saves the caller Use.vi, read off its saves of 2026-12-06 (docs/lvclass-creation.md §10g):

- an added file names its owner: a LIBN block (`<Library>Pump.lvclass</Library>`) at the head;
- every TYPEDEF of an added .ctl is labelled with its qualified name, in every file that holds it
  (the .ctl itself, the members, the callers): TypeDef Label "Mode.ctl" becomes the two labels
  "Pump.lvclass", "Mode.ctl";
- a link record from a file OUTSIDE the owner to an added file gets the owner in its qualified
  name ([Pump.lvclass, Helper.vi]) and, where the record carries one (TDCC, IUVI), a library path
  pointing at the owner file; a link between two members keeps the bare name.

A library gets the same edits, with its name in place of the class's (Lib.lvlib, measured the same
day, docs/library-creation.md §8); lvai_add_to_library's file route runs this script too.

Not written (LabVIEW writes them on its next save; a composed class method carries none of them
and loads, 2026-11-29): the VILB link to the owner and a member VI's VICC to the class's private
data control.

Prints {"file", "libn", "links", "labels"}. Refuses (exit 2, `CANNOT SET (<kind>): ...`) a member
that already names an owner.
"""
import json
import os
import sys
import xml.etree.ElementTree as ET

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "aixml-pylabview"))
import resolve  # noqa: E402


class Refusal(Exception):
    def __init__(self, kind, message):
        super().__init__(message)
        self.kind = kind


def norm(p):
    return os.path.normcase(os.path.abspath(p))


def link_target(ref, own_path):
    """A LinkSavePathRef -> the file it names, for a RELATIVE path; None otherwise."""
    if ref is None or ref.get("TpVal") != "1":
        return None
    p = own_path
    for s in ref.findall("String"):
        c = s.text or ""
        p = os.path.dirname(p) if c == "" else os.path.join(p, c)
    return p


def patch(main_xml, own_path, spec):
    owner = spec["owner"]
    items = {norm(p): os.path.basename(p) for p in spec["items"]}
    inside = bool(spec.get("insideOwner"))
    add_libn = bool(spec.get("addLibn"))
    tree = ET.parse(main_xml)
    main = tree.getroot()
    result = {"file": os.path.basename(own_path), "libn": False, "links": 0, "labels": 0}

    if add_libn:
        if main.find("LIBN") is not None:
            raise Refusal("alreadyOwned", "the file already names an owner in its LIBN block")
        libn = ET.Element("LIBN")
        sec = ET.SubElement(libn, "Section", {"Index": "0", "Format": "inline"})
        ET.SubElement(sec, "Library").text = owner
        main.insert(0, libn)
        result["libn"] = True

    for block in ("LIvi", "LIfp", "LIbd"):
        for rec in main.findall(block + "/Section/*/*"):
            target = link_target(rec.find("LinkSavePathRef"), own_path)
            if target is None or norm(target) not in items:
                continue
            if inside:
                continue            # a link between two members keeps the bare name
            qual = rec.find("LinkSaveQualName")
            names = [s.text or "" for s in qual.findall("String")] if qual is not None else []
            if names[:1] == [owner]:
                continue
            for s in list(qual):
                qual.remove(s)
            for n in [owner] + names:
                ET.SubElement(qual, "String").text = n
            lib = rec.find("VILSPathRef")
            if lib is not None:
                kind, comps = resolve.link_ref(own_path, spec["ownerPath"])
                for k in list(lib.attrib):
                    del lib.attrib[k]
                for s in list(lib):
                    lib.remove(s)
                lib.set("Ident", "PTH0")
                lib.set("TpVal", kind)
                for c in comps:     # relative to the FILE: "" is one level up, as LabVIEW writes it
                    ET.SubElement(lib, "String").text = c
            result["links"] += 1

    ctl_names = {n for n in items.values() if n.lower().endswith(".ctl")}
    for td in main.iter("TypeDesc"):
        if td.get("Type") != "TypeDef":
            continue
        labels = td.findall("Label")
        if [l.get("Text") for l in labels] in ([n] for n in ctl_names):
            td.insert(list(td).index(labels[0]), ET.Element("Label", {"Text": owner}))
            result["labels"] += 1

    tree.write(main_xml, encoding="utf-8", xml_declaration=True)
    return result


def main(argv):
    with open(argv[3], encoding="utf-8") as f:
        spec = json.load(f)
    try:
        result = patch(argv[1], argv[2], spec)
    except Refusal as r:
        print("CANNOT SET (%s): %s" % (r.kind, r), file=sys.stderr)
        return 2
    print(json.dumps(result))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
