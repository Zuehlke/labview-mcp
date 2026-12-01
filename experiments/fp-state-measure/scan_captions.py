"""Per VI: every top-level front-panel control with its label part (partID 16) and caption part
(partID 82 = 0x52) as LabVIEW saved them - text, objFlags, bounds, position in the partsList and the
fields the two parts share or differ in. Measures a front-panel recipe's caption rules.
usage: python -I scan_captions.py <repo> <out.jsonl> <vi> [<vi> ...]"""
import json
import os
import sys
import tempfile

repo, out_path, vis = sys.argv[1], sys.argv[2], sys.argv[3:]
sys.path.insert(0, os.path.join(repo, "scripts", "aixml-pylabview"))
import lvheap  # noqa: E402
from vi2aixml import label_text  # noqa: E402

LABEL, CAPTION = "16", "82"


def text_of(part):
    t = part.findtext("textRec/text")
    if t and len(t) > 1 and t.startswith('"') and t.endswith('"'):
        t = t[1:-1]
    return None if t in (None, "[NULL]") else lvheap.pylv_to_text(t.replace("&#x00;", ""))


def fields(part):
    """Every child of the part except textRec's text, as tag -> serialised XML."""
    out = {}
    for c in part:
        if c.tag == "textRec":
            for t in c:
                if t.tag != "text":
                    out["textRec/" + t.tag] = lvheap.ET.tostring(t, encoding="unicode").strip() \
                        if hasattr(lvheap, "ET") else (t.text or "")
        else:
            out[c.tag] = (c.text or "").strip() if not len(c) else "<%d children>" % len(c)
    return out


with open(out_path, "a", encoding="utf-8") as out:
    for vi in vis:
        try:
            b = lvheap.Bundle(lvheap.extract(vi, tempfile.mkdtemp(prefix="capscan_")), collections=False)
        except Exception as e:  # noqa: BLE001
            out.write(json.dumps({"vi": vi, "error": str(e)[:300]}) + "\n")
            continue
        for fp in b.fp.iter():
            if fp.get("class") != "fPDCO" or fp.find("ddo") is None:
                continue
            ddo = fp.find("ddo")
            parts = ddo.find("partsList")
            if parts is None:
                continue
            plist = list(parts)
            lab = next((p for p in plist if p.findtext("partID") == LABEL), None)
            cap = next((p for p in plist if p.findtext("partID") == CAPTION), None)
            row = {"vi": vi, "label": label_text(ddo), "class": ddo.get("class"),
                   "hasCaption": cap is not None}
            if lab is not None:
                row.update(labelFlags=hex(int(lab.findtext("objFlags") or 0)),
                           labelBounds=lab.findtext("bounds"), labelIndex=plist.index(lab))
            if cap is not None:
                lf, cf = fields(lab) if lab is not None else {}, fields(cap)
                row.update(caption=text_of(cap), captionFlags=hex(int(cap.findtext("objFlags") or 0)),
                           captionBounds=cap.findtext("bounds"), captionIndex=plist.index(cap),
                           captionClass=cap.get("class"),
                           flagsXor=hex(int(cap.findtext("objFlags") or 0) ^ int(lab.findtext("objFlags") or 0))
                           if lab is not None else None,
                           differs=sorted(k for k in set(lf) | set(cf)
                                          if lf.get(k) != cf.get(k) and k not in ("objFlags", "partID", "bounds")),
                           captionMode=cap.findtext("textRec/mode"),
                           captionRuns=cap.find("textRec/fontRuns") is not None
                           or any(c.tag.lower().startswith("run") for c in cap.find("textRec") or []))
            out.write(json.dumps(row) + "\n")
        out.flush()
