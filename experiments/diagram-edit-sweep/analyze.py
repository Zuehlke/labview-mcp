"""Join the sweep's results with LabVIEW's load states and name every SUSPECT edit.

    python -I analyze.py <repo> <out dir>

An edit is suspect when LabVIEW reads the edited copy broken (0) while the unedited baseline
(` __base.vi`) is executable (1), AND the tool would not have told the user why:
  - an insert (Clear Errors.vi into an error wire never breaks a VI on its own);
  - a delete whose dry run names no sink left unwired and no constant left behind.
A delete that leaves a sink unwired breaks the VI by design - the tool answers ok false then.
Also listed: any VI LabVIEW could not open (-1) whose baseline opened, and labviewGone.
Writes suspects.jsonl.
"""
import contextlib
import io
import json
import os
import shutil
import sys
import tempfile


def main(argv):
    repo, out = argv[1], argv[2]
    sys.path.insert(0, os.path.join(repo, "scripts", "aixml-pylabview"))
    import heap_edit
    import lvheap
    states = {}
    for line in open(os.path.join(out, "load.jsonl"), encoding="utf-8-sig"):
        line = line.strip().lstrip("﻿")
        if not line:
            continue
        r = json.loads(line)
        states[os.path.normcase(r["path"].replace("/", "\\"))] = r
    recs = [json.loads(l) for l in open(os.path.join(out, "all.jsonl"), encoding="utf-8")]
    suspects, counts = [], {}
    tmp = tempfile.mkdtemp(prefix="anl-")
    for r in recs:
        if r["outcome"] != "ok":
            continue
        key = os.path.normcase(r["out"].replace("/", "\\"))
        base = os.path.normcase((os.path.splitext(r["vi"])[0] + " __base.vi").replace("/", "\\"))
        s, b = states.get(key), states.get(base)
        if s is None or b is None:
            counts["notLoaded"] = counts.get("notLoaded", 0) + 1
            continue
        st, bs = s.get("state"), b.get("state")
        k = "%s base%s->%s" % (r["op"], bs, st)
        counts[k] = counts.get(k, 0) + 1
        if bs != 1 or st == 1:
            continue
        why = None
        if r["op"] == "delete":
            with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
                main_xml = lvheap.extract(r["vi"], os.path.join(tmp, "x%d" % len(suspects)))
            e = heap_edit.DiagramEdit(main_xml, r["vi"])
            spec = {"uid": r["uid"]}
            if r.get("bypass"):
                spec["bypass"] = r["bypass"]
            plan = e.delete(spec, dry_run=True)
            if plan.get("sinksLeftUnwired") or plan.get("constantsLeftUnwired"):
                counts["expectedBreak"] = counts.get("expectedBreak", 0) + 1
                continue
            why = {"node": plan.get("node"), "bypassed": plan.get("bypassed")}
        suspects.append(dict(r, state=st, baseState=bs, why=why, error=s.get("error")))
    shutil.rmtree(tmp, ignore_errors=True)
    with open(os.path.join(out, "suspects.jsonl"), "w", encoding="utf-8") as f:
        for x in suspects:
            f.write(json.dumps(x) + "\n")
    print(json.dumps({"counts": counts, "suspects": len(suspects)}, indent=1))


if __name__ == "__main__":
    main(sys.argv)
