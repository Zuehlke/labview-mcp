"""Per VI: the front panel window as saved - the panel root's origin, pBounds, dBounds and the
top-level pane's bounds, origin, docBounds, paneFlags and objFlags (scroll bars are suspected in the
flags). Measures a front-panel recipe's window rules against VI Server.
usage: python -I scan_panel_window.py <repo> <out.jsonl> <vi> [<vi> ...]"""
import json
import os
import sys
import tempfile

repo, out_path, vis = sys.argv[1], sys.argv[2], sys.argv[3:]
sys.path.insert(0, os.path.join(repo, "scripts", "aixml-pylabview"))
import lvheap  # noqa: E402

with open(out_path, "a", encoding="utf-8") as out:
    for vi in vis:
        try:
            b = lvheap.Bundle(lvheap.extract(vi, tempfile.mkdtemp(prefix="winscan_")), collections=False)
        except Exception as e:  # noqa: BLE001
            out.write(json.dumps({"vi": vi, "error": str(e)[:300]}) + "\n")
            continue
        r = b.fp
        pane = r.find("root/paneHierarchy")
        row = {"vi": vi,
               "origin": r.findtext("origin"), "pBounds": r.findtext("pBounds"),
               "dBounds": r.findtext("dBounds"), "rootBounds": r.findtext("root/bounds"),
               "savedSize": r.findtext("root/savedSize")}
        if pane is not None:
            row.update(paneBounds=pane.findtext("bounds"), paneOrigin=pane.findtext("origin"),
                       paneDocBounds=pane.findtext("docBounds"),
                       paneFlags=hex(int(pane.findtext("paneFlags") or 0)),
                       paneObjFlags=hex(int(pane.findtext("objFlags") or 0)),
                       paneParts=len(list(pane.find("partsList") or [])),
                       subPanes=len(pane.findall(".//paneHierarchy")))
        out.write(json.dumps(row) + "\n")
        out.flush()
