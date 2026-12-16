"""Stress sweep for lvai_delete_node / lvai_insert_node on REAL VIs, with no LabVIEW.

    python -I sweep.py <repo> <corpus dir> <out dir> [--max-per-vi N] [--shard i/n] [--only delete|insert|risky]

The bundled Python has no multiprocessing: run several shards as separate processes.

For every VI under <corpus dir> it runs the tool's own sequence - extract, edit, strip compiled
code, rebuild, read back, check() - once per candidate node (delete, bypass "auto", falling back to
no bypass) and once per error wire (insert `Clear Errors.vi`). Each edited VI is written BESIDE
its original as `<name> __del<uid>.vi` / `<name> __ins<uid>.vi`, with `<name> __base.vi` as the
unedited baseline, so a LabVIEW load test (load.json) compares like with like - same folder, same
relative links, same (absent) library membership.

Writes <out dir>/results.jsonl, one line per edit:
  {vi, op, uid, outcome: ok|refused|checkFailed|crash, kind, detail, out}
Built 2026-12-15 after PCTests found three defects the fixtures had not (docs/in-place-edits.md).
"""
import contextlib
import io
import json
import os
import runpy
import shutil
import sys
import tempfile
import traceback

REPO = None


def setup(repo):
    global REPO, heap_edit, lvheap
    REPO = repo
    for p in (os.path.join(repo, "scripts", "aixml-pylabview"), os.path.join(repo, "scripts")):
        if p not in sys.path:
            sys.path.insert(0, p)
    import heap_edit as he  # noqa
    import lvheap as lh  # noqa
    heap_edit, lvheap = he, lh


def quiet():
    return contextlib.ExitStack()


def extract(vi, tmp, name):
    with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
        return lvheap.extract(vi, os.path.join(tmp, name))


def rebuild(edit, out_vi):
    edit.save()
    main = edit.main_xml
    with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
        argv = sys.argv
        sys.argv = ["pylv-strip-compiled.py", os.path.dirname(main), os.path.splitext(os.path.basename(main))[0]]
        try:
            runpy.run_path(os.path.join(REPO, "scripts", "pylv-strip-compiled.py"), run_name="__main__")
        except SystemExit:
            pass
        finally:
            sys.argv = argv
        lvheap.rebuild(main, out_vi)


def one(vi, op, spec, out_vi, tmp, n):
    rec = {"vi": vi, "op": op, "uid": spec.get("uid") or spec.get("wire", {}).get("from"), "out": out_vi}
    try:
        e = heap_edit.DiagramEdit(extract(vi, tmp, "e%d" % n), vi)
        try:
            if op == "delete":
                try:
                    r = e.delete(dict(spec, bypass="auto"))
                    rec["bypass"] = "auto"
                except heap_edit.Refusal as x:
                    if x.kind not in ("bypassNotFound", "bypassAmbiguous", "bypassTypesDiffer"):
                        raise
                    e = heap_edit.DiagramEdit(extract(vi, tmp, "f%d" % n), vi)
                    r = e.delete(spec)
                    rec["bypass"] = None
                    rec["bypassRefused"] = x.kind
            else:
                r = e.insert(spec, compose_args=())
        except heap_edit.Refusal as x:
            rec.update(outcome="refused", kind=x.kind, detail=str(x)[:300])
            return rec
        shutil.copyfile(vi, out_vi)
        rebuild(e, out_vi)
        back = heap_edit.DiagramEdit(extract(out_vi, tmp, "b%d" % n), out_vi)
        c = back.check(r)
        if c.get("verified"):
            rec.update(outcome="ok", links=[x["record"] for x in r.get("linksRemoved", r.get("linksAdded", []))])
        else:
            rec.update(outcome="checkFailed", detail=json.dumps(c)[:600])
            os.remove(out_vi)
    except Exception as x:  # noqa: BLE001 - every escape is a finding
        rec.update(outcome="crash", kind=type(x).__name__, detail=(str(x) + "\n" + traceback.format_exc())[-1500:])
        if os.path.exists(out_vi):
            os.remove(out_vi)
    return rec


def jobs_for(vi, max_per_vi, only):
    tmp = tempfile.mkdtemp(prefix="sweep-")
    out = []
    try:
        e = heap_edit.DiagramEdit(extract(vi, tmp, "l"), vi)
        cands = [el.get("uid") for el, _ in e.candidates()]
        if only == "risky":
            # every node the panel counts: linked Property/Invoke Nodes and reference constants,
            # and local variables (2026-12-15: each kind ended LabVIEW on load until counted)
            cands = [el.get("uid") for el, n in e.candidates()
                     if (n.find("ddo") is not None and len(n.find("ddo")) == 0)
                     or (n.get("class") == "gRef" and n.find("connectorTM") is None)]
            return [("delete", {"uid": u}) for u in cands], None
        if len(cands) > max_per_vi:
            step = len(cands) / float(max_per_vi)
            cands = [cands[int(i * step)] for i in range(max_per_vi)]
        if only in (None, "delete"):
            out += [("delete", {"uid": u}) for u in cands]
        if only in (None, "insert"):
            wires = []
            for s in e.signals():
                ts = e.sig_terms(s)
                src = e.reader.term_owner.get(ts[0])
                if not isinstance(src, tuple) or not src[1].startswith("error out"):
                    continue
                for k in ts[1:]:
                    snk = e.reader.term_owner.get(k)
                    if isinstance(snk, tuple) and snk[1].startswith("error in") and snk[0].get("uid"):
                        wires.append({"wire": {"from": {"uid": src[0].get("uid"), "terminal": src[1]},
                                               "to": {"uid": snk[0].get("uid"), "terminal": snk[1]}},
                                      "call": "Clear Errors.vi", "input": "error in (no error)"})
                        break
            out += [("insert", w) for w in wires[:max(1, max_per_vi // 3)]]
            # a primitive into a numeric wire: Increment (x -> x+1) on a scalar double or int32
            nums = []
            for s in e.signals():
                ts = e.sig_terms(s)
                src = e.reader.term_owner.get(ts[0])
                if not isinstance(src, tuple) or not src[0].get("uid"):
                    continue
                try:
                    t = heap_edit.vi2aixml.aixml_type(e.term_tree(ts[0]))
                except Exception:  # noqa: BLE001
                    continue
                if t not in ("double", "int32"):
                    continue
                snk = e.reader.term_owner.get(ts[1]) if len(ts) > 1 else None
                if isinstance(snk, tuple) and snk[0].get("uid"):
                    nums.append({"wire": {"from": {"uid": src[0].get("uid"), "terminal": src[1]},
                                          "to": {"uid": snk[0].get("uid"), "terminal": snk[1]}},
                                 "node": "Increment", "input": "x", "output": "x+1"})
            out += [("insert", w) for w in nums[:max(1, max_per_vi // 3)]]
    except Exception as x:  # noqa: BLE001
        return [], {"vi": vi, "op": "list", "outcome": "crash", "kind": type(x).__name__,
                    "detail": (str(x) + traceback.format_exc())[-1200:]}
    finally:
        shutil.rmtree(tmp, ignore_errors=True)
    return out, None


def work(args):
    repo, vi, max_per_vi, only = args
    setup(repo)
    recs = []
    jobs, err = jobs_for(vi, max_per_vi, only)
    if err:
        return [err]
    if not jobs:
        return []
    base = os.path.splitext(vi)[0]
    shutil.copyfile(vi, base + " __base.vi")
    tmp = tempfile.mkdtemp(prefix="sweep-")
    try:
        for n, (op, spec) in enumerate(jobs):
            tag = ("del%s" % spec["uid"]) if op == "delete" else ("ins%d" % n)
            recs.append(one(vi, op, spec, "%s __%s.vi" % (base, tag), tmp, n))
    finally:
        shutil.rmtree(tmp, ignore_errors=True)
    return recs


def main(argv):
    repo, corpus, outdir = argv[1], argv[2], argv[3]
    max_per_vi = int(argv[argv.index("--max-per-vi") + 1]) if "--max-per-vi" in argv else 8
    shard = argv[argv.index("--shard") + 1] if "--shard" in argv else "0/1"
    si, sn = (int(x) for x in shard.split("/"))
    only = argv[argv.index("--only") + 1] if "--only" in argv else None
    os.makedirs(outdir, exist_ok=True)
    vis = []
    for root, _, files in os.walk(corpus):
        for f in files:
            if f.lower().endswith(".vi") and " __" not in f:
                vis.append(os.path.join(root, f))
    vis.sort()
    vis = vis[si::sn]
    res = os.path.join(outdir, "results-%d.jsonl" % si)
    counts = {}
    with open(res, "w", encoding="utf-8") as fo:
        for v in vis:
            for r in work((repo, v, max_per_vi, only)):
                fo.write(json.dumps(r) + "\n")
                k = (r["op"], r["outcome"])
                counts[k] = counts.get(k, 0) + 1
            fo.flush()
    print(json.dumps({"%s/%s" % k: v for k, v in sorted(counts.items())}))


if __name__ == "__main__":
    main(sys.argv)
