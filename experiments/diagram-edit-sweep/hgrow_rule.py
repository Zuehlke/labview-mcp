"""Does a panel object's annex `hGrowNodeListLength` equal the number of block-diagram nodes that
reference it with <ddo uid=...>? Checked on unedited VIs before a delete relies on it.

    python -I hgrow_rule.py <repo> <corpus dir>

Prints one line per mismatch and a summary. Found 2026-12-15: LabVIEW's own delete of a
panel-linked Property Node decremented it 2 -> 1; ours did not and LabVIEW died on load
(`fpsane.cpp ... Fatal insanity`).
"""
import collections
import contextlib
import io
import os
import re
import sys
import tempfile
import xml.etree.ElementTree as ET


# the nodes an annex counts; a control reference constant (ctlRefConst) is not one of them
HGROW_NODES = ("propNode", "invokeNode")


def counts(bd_xml, fp_xml):
    bd, fp = ET.parse(bd_xml).getroot(), ET.parse(fp_xml).getroot()
    refs = collections.Counter()
    kinds = collections.defaultdict(collections.Counter)
    for el in bd.iter():
        d = el.find("ddo")
        if d is not None and d.get("uid") and len(d) == 0 and el.get("class") in HGROW_NODES:
            refs[d.get("uid")] += 1
            kinds[d.get("uid")][el.get("class")] += 1
    have = {}
    for el in fp.iter():
        # the object a node is linked to: a control's ddo, or the pane (paneHierarchy) itself
        if el.get("uid") and el.find("partsList") is not None:
            parts = el.find("partsList")
            for a in (parts if parts is not None else []):
                if a.get("class") == "annex" and a.find("hGrowNodeListLength") is not None:
                    have[el.get("uid")] = int(a.findtext("hGrowNodeListLength"))
                    break
    return refs, have, kinds


def main(argv):
    repo, corpus = argv[1], argv[2]
    sys.path.insert(0, os.path.join(repo, "scripts", "aixml-pylabview"))
    import lvheap
    tmp = tempfile.mkdtemp()
    n = ok = bad = 0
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
            if not (os.path.exists(base + "_BDHb.xml") and os.path.exists(base + "_FPHb.xml")):
                continue
            refs, have, kinds = counts(base + "_BDHb.xml", base + "_FPHb.xml")
            for uid in set(refs) | {u for u, v in have.items() if v}:
                if refs.get(uid, 0) != have.get(uid, 0):
                    bad += 1
                    print("MISMATCH %s ddo %s: diagram %d, annex %s, kinds %s"
                          % (vi, uid, refs.get(uid, 0), have.get(uid), dict(kinds.get(uid, {}))))
                else:
                    ok += 1
    print("VIs %d, panel objects agreeing %d, mismatching %d" % (n, ok, bad))


if __name__ == "__main__":
    main(sys.argv)
