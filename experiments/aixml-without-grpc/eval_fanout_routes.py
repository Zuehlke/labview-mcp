# -*- coding: utf-8 -*-
"""What the router does with LabVIEW's own fan-outs under two hotpoint models.

    eval_fanout_routes.py <parts dir A> <parts dir B> <fanouts.jsonl> [...]

Per model: of the fan-outs (wire_corpus.py --fanout; one source, a walkable table, no constant
end - NI sizes its constants to their text), how many it ROUTES (every end exact, as
wire_route.route_heap requires) and gets RIGHT (every end where LabVIEW's table puts it), routes
WRONG, or leaves GENERIC. Then the same for the fan-outs whose routing differs between the two,
with each wrong one named. The table in docs/aixml-backends.md ("One offset per primitive") is
this count. No LabVIEW.
"""
import collections
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
COMPOSER = os.path.normpath(os.path.join(HERE, "..", "..", "scripts", "aixml-pylabview"))
sys.path.insert(1, COMPOSER)
import learn_hotpoints_fanout as lf  # noqa: E402
import wire_decode as wd  # noqa: E402
import wire_fit as wf  # noqa: E402
import wire_route  # noqa: E402
import wire_tree as wt  # noqa: E402


def args(e):
    prim = e.get("prim") if e["owner"] == "prim" else None
    return wf.rect(e), prim, e.get("pos"), lf.kind(e), tuple(e["hot"]) if e.get("hot") else None


def verdict(hp, s, sinks, got):
    ends = [s] + sinks
    if not all(hp.exact(*args(e)) for e in ends):
        return "generic"
    sy, sx = hp.of(*args(s))
    pts = sorted((y - sy, x - sx) for y, x in (hp.of(*args(k)) for k in sinks))
    return "right" if pts == sorted(got) else "wrong"


def load(files):
    """[(vi, source end, sink ends, walked offsets)] of the usable fan-outs in the corpus files."""
    wires = []
    for f in files:
        for l in open(f, encoding="utf-8"):
            try:
                w = json.loads(l)
            except ValueError:
                continue
            ends = w["ends"]
            srcs = [i for i, e in enumerate(ends) if wd.is_source(e)]
            got = wt.walk(w["table"]) if w.get("table") else None
            if len(srcs) != 1 or not got or len(got) != len(ends) - 1 or any(e["kind"] == "const" for e in ends):
                continue
            s = ends[srcs[0]]
            wires.append((w.get("vi", "?"), s, [e for e in ends if e is not s], got))
    return wires


def main(argv):
    a, b = (wire_route.Hotpoints(d) for d in argv[:2])
    wires = load(argv[2:])
    print("%d fan-outs with one source, a walkable table and no constant end" % len(wires))
    total = {"A": collections.Counter(), "B": collections.Counter()}
    moved = collections.Counter()
    for vi, s, sinks, got in wires:
        va, vb = verdict(a, s, sinks, got), verdict(b, s, sinks, got)
        total["A"][va] += 1
        total["B"][vb] += 1
        if va != vb:
            moved[(va, vb)] += 1
            if vb == "wrong":
                prims = sorted({str(args(e)[1]) for e in [s] + sinks if args(e)[1] is not None})
                print("  wrong under B: %s (primitives %s)" % (os.path.basename(vi), ", ".join(prims)))
    for m in "AB":
        print("%s: right %d, wrong %d, generic %d" % (m, total[m]["right"], total[m]["wrong"], total[m]["generic"]))
    for (va, vb), n in sorted(moved.items()):
        print("  %s -> %s: %d" % (va, vb, n))


if __name__ == "__main__":
    main(sys.argv[1:])
