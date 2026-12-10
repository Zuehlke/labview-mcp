# -*- coding: utf-8 -*-
"""Give a primitive no corpus ever showed in a fan-out the hotpoint offset of its SPAN CLASS.

    learn_prim_span_classes.py [<fanouts.jsonl> ...] [--write]

learn_prim_origins.py learns ONE offset per primitive (the centre rule's correction, the same for
every terminal of it) from LabVIEW-saved fan-outs - 172 of the 395 primitives the composer has
parts for. The offset follows from where the primitive's terminals sit in its 32 x 32 cell: the
SPAN of their termBounds in the part. Over the 172 measured ones (2026-12-10):

    span (bottom, right)   primitives   offset
    32 x 32                86 of 86     (0, 0)
    21 x 21                33 of 34     (6, 6)
    11 x 25                10 of 11     (11, 4)
    11 x 26                 5 of 5      (11, 3)
    22 x 22, 25 x 25        4 of 4      (5, 5), (4, 4)
    16 x 32                 4 of 4      (0, 0)

Not a formula: centring the span in the cell predicts most classes and misses 16 x 32 by 8 px, so
only a class is used, and only where its measured primitives agree - at least MIN_PRIMS of them,
SHARE or more on one offset, as the other learners decide. A primitive of such a class with no
key of its own gets the class's offset and is EXACT (a one-axis per-terminal key of the
two-ended learner it had goes); a primitive in no such class (Generate
Occurrence, 16 x 16) stays where it was. Nothing measured is overwritten. Given LabVIEW's own
fan-outs (wire_corpus.py --fanout over the examples and vi.lib), a primitive whose class offset
routes more of them wrong than right is left out (a single wrong one does not: Scale By Power Of
2, 1074, is right in 2 and wrong in 1, and LabVIEW's own save of t209 measures it at the class's
(6, 6), 2026-12-10).

Why it matters: the router routes a FAN-OUT only where every end is exact (wire_route.route_heap);
otherwise the wire keeps the generic table, which LabVIEW 2026 repairs in silence on a current-
version VI ("Wiring insanity found and fixed") but NOT in a VI composed for an older LabVIEW
(--lv-version 25): its load path logs "CheckAndRepairSignal: can't find terminal for interm
joint" and "Can't repair lost terminal hotpoint joint" (t226 and t234, 2026-12-10).
"""
import collections
import json
import os
import re
import sys
import xml.etree.ElementTree as ET

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
sys.path.insert(1, os.path.normpath(os.path.join(HERE, "..", "..", "scripts", "aixml-pylabview")))
PARTS = os.path.normpath(os.path.join(HERE, "..", "..", "scripts", "aixml-pylabview", "parts"))
MIN_PRIMS, SHARE = 3, 0.9


def span(path):
    """(top, left, bottom, right) over a primitive part's termBounds, or None."""
    root = ET.parse(path).getroot()
    prim = next((e for e in root.find("heap").iter("SL__arrayElement") if e.find("primResID") is not None), None)
    if prim is None or prim.find("termList") is None:
        return None
    tbs = [tuple(int(x) for x in re.findall(r"-?\d+", t.findtext("dco/termBounds")))
           for t in prim.find("termList") if t.findtext("dco/termBounds")]
    if not tbs:
        return None
    return (min(t[0] for t in tbs), min(t[1] for t in tbs), max(t[2] for t in tbs), max(t[3] for t in tbs))


def learn(parts=PARTS):
    """-> ({primResID: offset} to add, {span: (offset, agreeing, measured)} of the classes used)"""
    corr = json.load(open(os.path.join(parts, "hotpoints.json"), encoding="utf-8"))
    exact = set(json.load(open(os.path.join(parts, "hotpoints_exact.json"), encoding="utf-8")))
    spans = {}
    for f in os.listdir(parts):
        m = re.match(r"prim__(\d+)\.xml$", f)
        if m:
            s = span(os.path.join(parts, f))
            if s:
                spans[m.group(1)] = s
    by_class = collections.defaultdict(list)
    for rid, s in spans.items():
        if rid in exact and rid in corr:
            by_class[s].append(tuple(corr[rid]))
    classes = {}
    for s, offs in by_class.items():
        off, n = collections.Counter(offs).most_common(1)[0]
        if len(offs) >= MIN_PRIMS and n >= SHARE * len(offs):
            classes[s] = (off, n, len(offs))
    # a primitive is MEASURED where it has its own key, or an exact key for any terminal of it; a
    # one-axis key of the two-ended learner (`1723/7`: (-9, 0)) is not, and goes as
    # learn_prim_origins.prune drops it once the primitive has a key of its own
    measured = {k for k in corr if k.isdigit()} | {k.split("/")[0] for k in exact}
    add = {rid: classes[s][0] for rid, s in spans.items() if rid not in measured and s in classes}
    return add, classes


def veto(add, corpora, parts=PARTS):
    """The primitives of `add` whose class offset routes MORE of LabVIEW's own fan-outs (corpora:
    wire_corpus.py --fanout) wrong than right - LabVIEW's tables outvote the class. A single wrong
    fan-out does not: its other ends may be the ones off. Repeated until none is outvoted.
    -> {primResID: (right, wrong, a VI routed wrong)}"""
    import collections
    import eval_fanout_routes as ev
    import wire_route
    wires = ev.load(corpora)
    vetoed = {}
    while True:
        hp = wire_route.Hotpoints(parts)
        for rid, off in add.items():
            if rid not in vetoed:
                hp.corr[rid] = tuple(off)
                hp.exact_keys.add(rid)
                for k in [k for k in hp.corr if k.startswith(rid + "/")]:
                    del hp.corr[k]
        votes, where = collections.defaultdict(collections.Counter), {}
        for vi, s, sinks, got in wires:
            mine = {str(ev.args(e)[1]) for e in [s] + sinks} & (set(add) - set(vetoed))
            if mine:
                v = ev.verdict(hp, s, sinks, got)
                for rid in mine:
                    votes[rid][v] += 1
                    if v == "wrong":
                        where[rid] = os.path.basename(vi)
        out = {rid: (c["right"], c["wrong"], where[rid]) for rid, c in votes.items() if c["wrong"] > c["right"]}
        if not out:
            return vetoed
        vetoed.update(out)


def main(argv):
    add, classes = learn()
    for s, (off, n, m) in sorted(classes.items(), key=lambda x: -x[1][2]):
        print("span %s: %d of %d measured at %s" % (s, n, m, off))
    corpora = [a for a in argv if not a.startswith("--")]
    if corpora:
        for rid, (right, wrong, vi) in sorted(veto(add, corpora).items()):
            print("vetoed %s: its class offset routes %d fan-outs right, %d wrong (%s)" % (rid, right, wrong, vi))
            del add[rid]
    print("primitives given their class's offset: %d" % len(add))
    if "--write" in argv:
        p, ex = os.path.join(PARTS, "hotpoints.json"), os.path.join(PARTS, "hotpoints_exact.json")
        corr = json.load(open(p, encoding="utf-8"))
        exact = set(json.load(open(ex, encoding="utf-8")))
        for rid, off in add.items():
            corr[rid] = list(off)
            exact.add(rid)
            for k in [k for k in corr if k.startswith(rid + "/")]:
                del corr[k]
        json.dump(corr, open(p, "w", encoding="utf-8", newline="\n"), indent=1, sort_keys=True)
        json.dump(sorted(exact), open(ex, "w", encoding="utf-8", newline="\n"), indent=1)
        print("wrote %d keys" % len(add))


if __name__ == "__main__":
    main(sys.argv[1:])
