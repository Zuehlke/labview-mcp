"""Does a panel object's annex `refListLength` equal the number of control reference constants
(ctlRefConst) linked to it with <ddo uid=...>? The companion of hgrow_rule.py (2026-12-15: a
deleted reference constant left the count, and LabVIEW ended loading the VI).

    python -I reflist_rule.py <repo> <corpus dir>
"""
import collections, contextlib, io, os, sys, tempfile
import xml.etree.ElementTree as ET


def main(argv):
    repo, corpus = argv[1], argv[2]
    sys.path.insert(0, os.path.join(repo, "scripts", "aixml-pylabview"))
    import lvheap
    tmp = tempfile.mkdtemp(); n = ok = bad = 0; other = collections.Counter()
    for root, _, fs in os.walk(corpus):
        for f in fs:
            if not f.endswith(".vi") or " __" in f:
                continue
            vi = os.path.join(root, f)
            try:
                with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
                    m = lvheap.extract(vi, os.path.join(tmp, "v%d" % n))
            except Exception:
                continue
            n += 1
            base = os.path.splitext(m)[0]
            if not os.path.exists(base + "_FPHb.xml"):
                continue
            bd, fp = ET.parse(base + "_BDHb.xml").getroot(), ET.parse(base + "_FPHb.xml").getroot()
            refs = collections.Counter()
            for el in bd.iter():
                d = el.find("ddo")
                if d is not None and d.get("uid") and len(d) == 0 and el.get("class"):
                    if el.get("class") == "ctlRefConst":
                        refs[d.get("uid")] += 1
                    elif el.get("class") not in ("propNode", "invokeNode"):
                        other[el.get("class")] += 1
            have = {}
            for el in fp.iter():
                parts = el.find("partsList") if el.get("uid") else None
                for a in (parts if parts is not None else []):
                    if a.get("class") == "annex" and a.find("refListLength") is not None:
                        have[el.get("uid")] = int(a.findtext("refListLength")); break
            for uid in set(refs) | {u for u, v in have.items() if v}:
                if refs.get(uid, 0) != have.get(uid, 0):
                    bad += 1; print("MISMATCH %s ddo %s: diagram %d, annex %s" % (vi, uid, refs.get(uid, 0), have.get(uid)))
                else:
                    ok += 1
    print("VIs %d, agreeing %d, mismatching %d; other ddo-linked node classes %s" % (n, ok, bad, dict(other)))


if __name__ == "__main__":
    main(sys.argv)
