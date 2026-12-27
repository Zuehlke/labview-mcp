# -*- coding: utf-8 -*-
"""List the custom controls of a control PALETTE folder - every .ctl under it - with the data type
its front-panel object holds (as AIXML writes it), its direction and whether it is a typedef. No
LabVIEW is needed.

    ctl_catalogue.py <folder or .ctl> [...]

Prints one JSON object per line on stdout: the last line is {"<folder>": [entries]}, an entry being
{"path", "name", "indicator", "type", "class", "typedef", "value"} - `value` the default the .ctl holds
as an AIXML literal (left out when it does not decode), `class` the
front-panel object's (stdNum, stdBool, stdString, stdKnob, listbox ...), so a Dial or a Listbox is not
taken for a numeric field. A file that cannot be read is listed with
"type": null and "problem". This is what `controlStyle` with a folder maps terminals by
(ControlLook.CatalogueAsync, issue #259): a palette of any vendor - Fuse, Silver, DMC, one's own -
needs no table of its file names.
"""
import json
import os
import shutil
import sys
import tempfile

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))  # the bundle's ._pth leaves it off
import lvheap  # noqa: E402
import vi2aixml  # noqa: E402


class _Values(vi2aixml.Reader):
    """The reader's value decoding alone, with no VI read."""

    def __init__(self):
        self.notes = []


def default(tree, data):
    """The control's default as AIXML writes it, None when it does not decode."""
    try:
        return _Values().default_value(tree, data)
    except Exception:
        return None


def entry(path):
    out = {"path": path, "name": os.path.splitext(os.path.basename(path))[0], "indicator": False,
           "type": None, "class": None, "typedef": False}
    tmp = tempfile.mkdtemp(prefix="ctlcat_")
    try:
        b = lvheap.Bundle(lvheap.extract(path, tmp))
        fpdco = next((e for e in (b.fp.iter("SL__arrayElement") if b.fp is not None else [])
                      if e.get("class") == "fPDCO"), None)
        if fpdco is None:
            out["problem"] = "no front-panel object"
            return out
        out["indicator"] = bool(int(fpdco.findtext("objFlags") or 0) & 1)
        ddo = fpdco.find("ddo")
        if ddo is not None and ddo.get("class") == "typeDef":
            ddo = next((p for p in (ddo.find("partsList") if ddo.find("partsList") is not None else [])
                        if p.get("class") not in (None, "label", "annex")), ddo)
        out["class"] = ddo.get("class") if ddo is not None else None
        cons = b.main.find("CONP/Section/TypeDesc")
        tree = b.tree(b.flat_of_consolidated(int(cons.get("TypeID")))) if cons is not None else None
        if tree is not None and tree.get("Type") == "TypeDef":
            out["typedef"] = True
            tree = next((c for c in tree if c.tag == "TypeDesc"), None)
        if tree is None:
            out["problem"] = "no data type"
            return out
        out["type"] = vi2aixml.aixml_type(tree)
        value = default(tree, fpdco.findtext("DefaultData"))
        if value is not None:
            out["value"] = value
    except Exception as ex:     # one unreadable file must not cost the palette
        out["problem"] = "%s: %s" % (type(ex).__name__, str(ex)[:200])
    finally:
        shutil.rmtree(tmp, ignore_errors=True)
    return out


def main(argv):
    answer = {}
    for folder in argv:
        if os.path.isfile(folder):
            answer[folder] = [entry(folder)]
            continue
        found = []
        for root, _, files in os.walk(folder):
            for f in sorted(files):
                if f.lower().endswith(".ctl"):
                    found.append(entry(os.path.join(root, f)))
        answer[folder] = found
    print(json.dumps(answer))


if __name__ == "__main__":
    main(sys.argv[1:])
