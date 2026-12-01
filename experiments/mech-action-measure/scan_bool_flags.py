"""Per VI: every top-level Boolean (fPDCO whose ddo is stdBool) with its label and ddo objFlags.
usage: python -I scan_bool_flags.py <repo> <out.jsonl> <vi> [<vi> ...]"""
import json
import os
import sys
import tempfile

repo, out_path, vis = sys.argv[1], sys.argv[2], sys.argv[3:]
sys.path.insert(0, os.path.join(repo, "scripts", "aixml-pylabview"))
import lvheap  # noqa: E402
from vi2aixml import label_text  # noqa: E402

with open(out_path, "a", encoding="utf-8") as out:
    for vi in vis:
        try:
            work = tempfile.mkdtemp(prefix="boolscan_")
            b = lvheap.Bundle(lvheap.extract(vi, work), collections=False)
        except Exception as e:  # noqa: BLE001
            out.write(json.dumps({"vi": vi, "error": str(e)[:300]}) + "\n")
            continue
        for fp in b.fp.iter():
            if fp.get("class") != "fPDCO":
                continue
            ddo = fp.find("ddo")
            if ddo is None or ddo.get("class") != "stdBool":
                continue
            flags = int(ddo.findtext("objFlags") or 0)
            out.write(json.dumps({"vi": vi, "label": label_text(ddo), "objFlags": hex(flags),
                                  "mech": hex(flags & 0x70000)}) + "\n")
        out.flush()
