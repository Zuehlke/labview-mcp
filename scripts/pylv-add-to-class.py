"""Make an extracted VI or .ctl (a pylabview bundle, readRSRC -x) follow files that JOIN A CLASS
(or a library) - in place, with no LabVIEW. One file per call: an added file itself, a member of
the owner that links to one, or a caller outside the owner.

    python -I pylv-add-to-class.py <main.xml> <the file's own path> <spec.json>

spec.json: {"owner": "Pump.lvclass", "ownerPath": "C:\\p\\Pump\\Pump.lvclass",
            "items": ["C:\\p\\Mode.ctl", "C:\\p\\Helper.vi"], "members": ["C:\\p\\Pump\\Run.vi"],
            "insideOwner": true, "addLibn": true}

`insideOwner`: the file is (or becomes) a member of the owner, so its links to the items keep bare
names; `addLibn`: the file is one of the items and gets its LIBN.
`ownerChain` (optional): the owner's full name, outermost library first, for an owner that is
itself inside a library (`["Lab.lvlib", "Rack.lvclass"]`); without it the owner alone.

THE OTHER DIRECTION, a file LEAVING a library (lvai_remove_from_library, docs/library-creation.md
§9): `removeLibn` drops its LIBN block and VILB link and, for a .ctl, the owner's label on its own
typedef; `items` are then the members that STAY, whose links get the owner prefixed - with
`"libraryPath": false`, because LabVIEW's disconnect left those records' library path ZeroFill.

What LabVIEW 2026 changes when lvai_add_to_class adds Mode.ctl and Helper.vi to Pump.lvclass and
saves the caller Use.vi, read off its saves of 2026-12-06 (docs/lvclass-creation.md §10g):

- an added file names its owner: a LIBN block (`<Library>Pump.lvclass</Library>`) at the head;
- every TYPEDEF of an added .ctl is labelled with its qualified name, in every file that holds it
  (the .ctl itself, the members, the callers): TypeDef Label "Mode.ctl" becomes the two labels
  "Pump.lvclass", "Mode.ctl";
- a link record from a file OUTSIDE the owner to an added file gets the owner in its qualified
  name ([Pump.lvclass, Helper.vi]) and, where the record carries one (TDCC, IUVI), a library path
  pointing at the owner file; a link between two members keeps the bare name, and LabVIEW saves it
  with LinkSaveFlag 2 - the bare name RELATIVE to the file's own qualified name. The script does the
  same for every record of a member (`insideOwner`) that points at an item or at one of `members`
  (the owner's members before the add) - counted as `siblingLinks`. Left at 0 the bare name is
  ABSOLUTE: a project load relinks it in silence, a caller loaded from outside the project answered
  Error 7, Bad Linkage (ATM AF cold 1, 2026-12-07; docs/library-creation.md §8a). A QUALIFIED name
  goes back to 0 (a removal, a caller outside), since 2 would read it relative too.

A library gets the same edits, with its name in place of the class's (Lib.lvlib, measured the same
day, docs/library-creation.md §8); lvai_add_to_library's file route runs this script too.

- an added file links to its owner FILE: a VILB record (LinkSaveFlag 2, no qualified name, the
  owner relative to the file), the last of its link list. Written since 2026-12-07: until then it
  was left to LabVIEW's next save, and until that save LabVIEW did not enforce the owner's access
  scope - a private member stayed callable from outside (issue #184).

Not written (LabVIEW writes it on its next save; a composed class method carries none and loads,
2026-11-29): a member VI's VICC to the class's private data control.

Prints {"file", "libn", "vilb", "links", "labels", "siblingLinks"}. Refuses (exit 2, `CANNOT SET (<kind>): ...`) a member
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


def add_vilb(main, own_path, owner_path):
    """The added file's link to its owner FILE, as LabVIEW's save writes it: VILB, LinkSaveFlag 2,
    an empty qualified name, the owner's path relative to the file ("" leaves the file), the FIRST
    record of the file's own link list (LVIN for a VI, LVCC for a .ctl): in LabVIEW 2026's vi.lib
    it is first in 399 of 425 lists that hold other records too, last in 20 (2026-12-14; this
    wrote it last until then, which equals first in a list holding nothing else). Without it LabVIEW does
    not enforce the owner's access scope: a caller outside the library called a PRIVATE member and
    stayed executable, where LabVIEW's route gave "This VI cannot access the referenced item in
    private scope" (issue #184, 2026-12-07). Returns whether the record was written."""
    lst = main.find("LIvi/Section")
    lst = lst[0] if lst is not None and len(lst) else None
    if lst is None or any(rec.tag == "VILB" for rec in lst):
        return False
    kind, comps = resolve.link_ref(own_path, owner_path)
    rec = ET.Element("VILB", {"LinkSaveFlag": "2"})
    lst.insert(0, rec)
    ET.SubElement(rec, "LinkSaveQualName")
    ref = ET.SubElement(rec, "LinkSavePathRef", {"Ident": "PTH0", "TpVal": kind})
    for c in comps:
        ET.SubElement(ref, "String").text = c or None
    return True


def patch(main_xml, own_path, spec):
    owner = spec["owner"]
    # a class or library inside a library is named by the WHOLE chain, outermost first
    # (`Lab.lvlib`, `Rack.lvclass`): LIBN lists every level, a qualified name and a typedef's labels
    # start with all of them. With only the owner, every member of a class in a library broke as
    # "Missing subVI" (Accept2, 2026-12-07)
    chain = list(spec.get("ownerChain") or [owner])
    items = {norm(p): os.path.basename(p) for p in spec["items"]}
    inside = bool(spec.get("insideOwner"))
    add_libn = bool(spec.get("addLibn"))
    remove_libn = bool(spec.get("removeLibn"))
    library_path = spec.get("libraryPath", True)
    tree = ET.parse(main_xml)
    main = tree.getroot()
    result = {"file": os.path.basename(own_path), "libn": False, "vilb": False, "links": 0, "labels": 0, "siblingLinks": 0}

    if remove_libn:
        libn = main.find("LIBN")
        names = [l.text for l in main.findall("LIBN/Section/Library")]
        if libn is None or names != chain:
            raise Refusal("notOwned", "the file's LIBN block names %s, not only %s" % (names, ":".join(chain)))
        main.remove(libn)
        for lst in main.findall("LIvi/Section/*"):
            for rec in list(lst):
                if rec.tag == "VILB":
                    lst.remove(rec)
        result["libn"] = True
        # its own typedef, when the file is a .ctl, is no longer the owner's
        own = os.path.basename(own_path)
        for td in main.iter("TypeDesc"):
            labels = td.findall("Label")
            if td.get("Type") == "TypeDef" and [l.get("Text") for l in labels] == chain + [own]:
                for l in labels[:len(chain)]:
                    td.remove(l)
                result["labels"] += 1

    if add_libn:
        if main.find("LIBN") is not None:
            raise Refusal("alreadyOwned", "the file already names an owner in its LIBN block")
        libn = ET.Element("LIBN")
        sec = ET.SubElement(libn, "Section", {"Index": "0", "Format": "inline"})
        for n in chain:
            ET.SubElement(sec, "Library").text = n
        main.insert(0, libn)
        result["libn"] = True
        result["vilb"] = add_vilb(main, own_path, spec["ownerPath"])

    # the owner's members once the add is done: a member's link to any of them is a SIBLING link
    siblings = set(items) | {norm(p) for p in spec.get("members", [])}
    for block in ("LIvi", "LIfp", "LIbd"):
        for rec in main.findall(block + "/Section/*/*"):
            target = link_target(rec.find("LinkSavePathRef"), own_path)
            if target is None:
                continue
            if inside and not remove_libn:
                # a link between two members keeps the bare name, which LabVIEW saves RELATIVE to
                # the caller's own qualified name: LinkSaveFlag 2 on every record (VIVI, IUVI, VICC,
                # TDCC). Left at 0 the bare name is ABSOLUTE and names a loose VI that no longer
                # exists: a project load relinked it, a caller loaded from outside the project
                # (a Caraya runner) answered Error 7, Bad Linkage (ATM AF cold 1, 2026-12-07)
                if norm(target) in siblings and rec.get("LinkSaveFlag") == "0" and rec.tag != "VILB":
                    qual = rec.find("LinkSaveQualName")
                    names = [s.text or "" for s in qual.findall("String")] if qual is not None else []
                    if len(names) == 1:
                        rec.set("LinkSaveFlag", "2")
                        result["siblingLinks"] += 1
                continue
            if norm(target) not in items:
                continue
            qual = rec.find("LinkSaveQualName")
            names = [s.text or "" for s in qual.findall("String")] if qual is not None else []
            # a qualified name is ABSOLUTE: LinkSaveFlag 0 (2 would read it relative to the file's
            # own name, and LabVIEW died loading a loose caller that way, t50_call 2026-10-11)
            if rec.get("LinkSaveFlag") == "2" and rec.tag != "VILB":
                rec.set("LinkSaveFlag", "0")
            if names[:len(chain)] == chain:
                # already qualified (a caller written against the owner as it is): it still links
                # to the item, and the route's check counts it
                result["links"] += 1
                continue
            for s in list(qual):
                qual.remove(s)
            for n in chain + names:
                ET.SubElement(qual, "String").text = n
            lib = rec.find("VILSPathRef")
            if lib is not None and library_path:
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

    ctl_names = {n for n in items.values() if n.lower().endswith(".ctl")} if not remove_libn else set()
    for td in main.iter("TypeDesc"):
        if td.get("Type") != "TypeDef":
            continue
        labels = td.findall("Label")
        if [l.get("Text") for l in labels] in ([n] for n in ctl_names):
            at = list(td).index(labels[0])
            for k, n in enumerate(chain):
                td.insert(at + k, ET.Element("Label", {"Text": n}))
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
