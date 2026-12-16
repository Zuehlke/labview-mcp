"""Does a control's fPDCO count its local variables? termListLength = 1 + the gRef nodes (locals,
not globals) whose dco paramIdx names it - an index into the panel's ddoList - and objFlags bit
64 is set exactly when there is one. Found 2026-12-15: LabVIEW's own delete of a local took
termListLength 2 -> 1 and cleared bit 64; ours did not, and LabVIEW ended loading the VI with no
dump and no log line.

    python -I locals_rule.py <repo> <corpus dir>
"""
import collections, contextlib, io, os, sys, tempfile
import xml.etree.ElementTree as ET


def check(bd, fp):
    dl = next(fp.iter("ddoList"), None)
    order = [e.get("uid") for e in dl] if dl is not None else []
    fps = {e.get("uid"): e for e in fp.iter("SL__arrayElement") if e.get("class") == "fPDCO"}
    n = collections.Counter()
    for g in bd.iter("SL__arrayElement"):
        if g.get("class") != "gRef" or g.find("connectorTM") is not None:
            continue
        t = g.find("termList/SL__arrayElement")
        i = int(t.findtext("dco/paramIdx") or 0) if t is not None else 0
        n[order[i] if i < len(order) else None] += 1
    out = []
    for uid, f in fps.items():
        tl = int(f.findtext("termListLength") or 1)
        fl = int(f.findtext("objFlags") or 0)
        want = 1 + n.get(uid, 0)
        if tl != want or bool(fl & 64) != bool(n.get(uid, 0)):
            out.append((uid, tl, fl, n.get(uid, 0)))
    return out, sum(n.values())


def main(argv):
    repo, corpus = argv[1], argv[2]
    sys.path.insert(0, os.path.join(repo, "scripts", "aixml-pylabview"))
    import lvheap
    tmp = tempfile.mkdtemp(); vis = locs = bad = 0
    for root, _, fs in os.walk(corpus):
        for f in fs:
            if not f.endswith(".vi") or " __" in f:
                continue
            vi = os.path.join(root, f)
            try:
                with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
                    m = lvheap.extract(vi, os.path.join(tmp, "v%d" % vis))
            except Exception:
                continue
            vis += 1
            base = os.path.splitext(m)[0]
            if not os.path.exists(base + "_FPHb.xml"):
                continue
            mism, k = check(ET.parse(base + "_BDHb.xml").getroot(), ET.parse(base + "_FPHb.xml").getroot())
            locs += k
            for x in mism:
                bad += 1; print("MISMATCH %s fPDCO %s: termListLength %d, objFlags %d, locals %d" % ((vi,) + x))
    print("VIs %d, locals %d, mismatching controls %d" % (vis, locs, bad))


if __name__ == "__main__":
    main(sys.argv)
