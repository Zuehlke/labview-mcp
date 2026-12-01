"""Per VI: every top-level front-panel control (fPDCO) with its label, the ddo's class and objFlags,
and - for a typedef holder (typeDef) - the objFlags of the body control inside it. Measures the
Visible/Disabled bits (0x8, 0x200, 0x80) of a front-panel recipe against VI Server.
usage: python -I scan_control_flags.py <repo> <out.jsonl> <vi> [<vi> ...]"""
import json
import os
import sys
import tempfile

repo, out_path, vis = sys.argv[1], sys.argv[2], sys.argv[3:]
sys.path.insert(0, os.path.join(repo, "scripts", "aixml-pylabview"))
import lvheap  # noqa: E402
from vi2aixml import label_text  # noqa: E402


def body_of(holder):
    """The body of a typedef holder: the element of the holder's own partsList that is neither its
    label nor its annex - a DBL typedef's stdNum, partID 8010 (State Fixture.vi, 2026-12-01)."""
    parts = holder.find("partsList")
    for el in (parts if parts is not None else []):
        if el.get("class") not in ("label", "annex", None):
            return el
    return None


with open(out_path, "a", encoding="utf-8") as out:
    for vi in vis:
        try:
            work = tempfile.mkdtemp(prefix="ctlscan_")
            b = lvheap.Bundle(lvheap.extract(vi, work), collections=False)
        except Exception as e:  # noqa: BLE001
            out.write(json.dumps({"vi": vi, "error": str(e)[:300]}) + "\n")
            continue
        for fp in b.fp.iter():
            if fp.get("class") != "fPDCO":
                continue
            ddo = fp.find("ddo")
            if ddo is None:
                continue
            flags = int(ddo.findtext("objFlags") or 0)
            row = {"vi": vi, "label": label_text(ddo), "class": ddo.get("class"),
                   "objFlags": hex(flags), "state": hex(flags & 0x288),
                   "wrapper": hex(int(fp.findtext("objFlags") or 0))}
            if ddo.get("class") == "typeDef":
                body = body_of(ddo)
                if body is not None:
                    bf = int(body.findtext("objFlags") or 0)
                    row.update(body_class=body.get("class"), body_objFlags=hex(bf),
                               body_state=hex(bf & 0x288))
            out.write(json.dumps(row) + "\n")
        out.flush()
