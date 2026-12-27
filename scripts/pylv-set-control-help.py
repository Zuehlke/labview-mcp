"""Set the TIP STRIP and the DESCRIPTION of front-panel controls and indicators in an EXTRACTED
bundle (pylabview readRSRC -x), in place.

    python -I pylv-set-control-help.py <main.xml> <controls.json>
    python -I pylv-set-control-help.py <main.xml> <controls.json> --check

controls.json (UTF-8, a file so that no shell touches the text) is a list of
{"control": "<label>", "tipStrip": "...", "description": "..."}; either text may be left out, which
leaves it as it is, and "" clears it. "control" is a top-level label, or `Cluster.Element` for a
field of a cluster at any depth. A label that is not there, or there twice, refuses the whole list
and nothing is written.

Both texts sit in ONE object of the control's record (lvheap.set_help says how, measured
2026-12-24). --check writes nothing and compares: run on the REBUILT file's extract it is the proof
that the texts arrived.

Prints one JSON object. Exit 0 done or equal, 1 --check found a difference, 3 refused (`errorKind`
controlNotFound / controlAmbiguous, with `controls` naming what the panel has).
"""
import json
import os
import sys
import xml.etree.ElementTree as ET

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "aixml-pylabview"))
import lvheap  # noqa: E402


def label_of(obj):
    parts = obj.find("partsList")
    for part in (parts if parts is not None else []):
        if part.get("class") == "label" and part.findtext("partID") == "16":
            return lvheap.heap_string(part.findtext("textRec/text")).replace("\x00", "")
    return ""


def members(obj):
    """The labelled data objects directly inside a cluster: the nearest ones below it that carry a
    label and are no PART of another object (a typedef's body and a control's own buttons are).
    The cluster's PANE is labelled too ("Pane") and is walked through."""
    out = []
    for child in obj:
        if child.get("class") not in (None, "pane") and child.find("partID") is None and label_of(child):
            out.append((label_of(child), child))
        else:
            out += members(child)
    return out


def top_level(fp):
    return [(label_of(w.find("ddo")), w.find("ddo")) for w in fp.iter("SL__arrayElement")
            if w.get("class") == "fPDCO" and w.find("ddo") is not None]


def find(objects, name):
    """Every object `name` reaches: the label itself, or a label and a path below it. Tried at
    each dot, because a label may hold one."""
    hits = [o for label, o in objects if label == name]
    if hits:
        return hits
    for i, c in enumerate(name):
        if c == ".":
            for label, o in objects:
                if label == name[:i]:
                    hits += find(members(o), name[i + 1:])
    return hits


def normal(text):
    return text.replace("\r\n", "\n").replace("\r", "\n")


def main(argv):
    main_xml, wanted_file = argv[1], argv[2]
    check = "--check" in argv[3:]
    with open(wanted_file, encoding="utf-8") as f:
        wanted = json.load(f)
    base = os.path.splitext(os.path.basename(main_xml))[0]
    folder = os.path.dirname(os.path.abspath(main_xml))
    fp_path = os.path.join(folder, base + "_FPHb.xml")
    tree = ET.parse(fp_path)
    fp = tree.getroot()
    controls = top_level(fp)

    found = []
    for w in wanted:
        hits = find(controls, w["control"])
        if len(hits) != 1:
            print(json.dumps({
                "ok": False, "errorKind": "controlAmbiguous" if hits else "controlNotFound",
                "control": w["control"], "count": len(hits), "controls": [label for label, _ in controls]}))
            return 3
        found.append((w, hits[0]))

    if not check:
        uids = [int(e.get("uid")) for e in fp.iter() if (e.get("uid") or "").isdigit()]
        bd_path = os.path.join(folder, base + "_BDHb.xml")
        if os.path.exists(bd_path):          # one uid space over both heaps
            uids += [int(e.get("uid")) for e in ET.parse(bd_path).getroot().iter()
                     if (e.get("uid") or "").isdigit()]
        last = [max(uids + [0])]

        def new_uid():
            last[0] += 1
            return last[0]

    results, equal = [], True
    for w, obj in found:
        before = lvheap.read_help(obj)
        result = {"control": w["control"]}
        if check:
            for key, have in zip(("description", "tipStrip"), before):
                if w.get(key) is not None and normal(have) != normal(w[key]):
                    equal = False
                    result.setdefault("differs", {})[key] = have
        else:
            result["descriptionBefore"], result["tipStripBefore"] = before
            texts = [None if w.get(k) is None else normal(w[k]) for k in ("description", "tipStrip")]
            lvheap.set_help(obj, texts[0], texts[1], new_uid)
        results.append(result)
    if not check:
        tree.write(fp_path, encoding="utf-8", xml_declaration=True)
    print(json.dumps({"ok": equal, "controls": results}))
    return 0 if equal else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv))
