"""Per VI: every top-level numeric front-panel object (fPDCO ddo with a numLabel part) with its
label, class, format string (the numLabel part's <format>) and whether it is a typedef instance
(holder class typeDef; strict or not from the flat type).
usage: python -I scan_formats.py <repo> <out.jsonl> <vi> [<vi> ...]"""
import json
import os
import sys
import tempfile

repo, out_path, vis = sys.argv[1], sys.argv[2], sys.argv[3:]
sys.path.insert(0, os.path.join(repo, "scripts", "aixml-pylabview"))
import lvheap  # noqa: E402
from vi2aixml import label_text  # noqa: E402


def fmt_of(part):
    t = part.findtext("format")
    if t and len(t) > 1 and t.startswith('"') and t.endswith('"'):
        t = t[1:-1]
    return t


with open(out_path, "a", encoding="utf-8") as out:
    for vi in vis:
        try:
            b = lvheap.Bundle(lvheap.extract(vi, tempfile.mkdtemp(prefix="fmtscan_")), collections=False)
        except Exception as e:  # noqa: BLE001
            out.write(json.dumps({"vi": vi, "error": str(e)[:300]}) + "\n")
            continue
        for fp in b.fp.iter():
            if fp.get("class") != "fPDCO" or fp.find("ddo") is None:
                continue
            ddo = fp.find("ddo")
            parts = ddo.find("partsList")
            # the control's OWN number label: in its partsList, or (typedef) its body's
            owner = ddo
            if ddo.get("class") == "typeDef" and parts is not None:
                owner = next((p for p in parts if p.get("class") not in ("label", "annex", None)), ddo)
            plist = owner.find("partsList")
            nl = next((p for p in (plist if plist is not None else []) if p.get("class") == "numLabel"), None)
            if nl is None:
                continue
            f = fmt_of(nl)
            out.write(json.dumps({"vi": vi, "label": label_text(ddo), "class": ddo.get("class"),
                                  "bodyClass": owner.get("class") if owner is not ddo else None,
                                  "format": f, "formatLen": len(f) if f is not None else None}) + "\n")
        out.flush()
