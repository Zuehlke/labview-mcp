# -*- coding: utf-8 -*-
"""Measure a primitive's hotpoint offset from LabVIEW's OWN repair of a composed fan-out.

    measure_prim_offsets.py <work dir> <probe.xml> [<probe.xml> ...] [--write]

For a primitive no corpus showed in a fan-out and whose terminal span fits no measured class
(learn_prim_span_classes.py) - Generate, Set and Wait on Occurrence on 2026-12-10. A PROBE is a
small AIXML whose fan-outs each have ONE end of that primitive and every other end already exact
(a control, an indicator, a primitive measured before); probes/prim-offsets/ holds them.

Each probe is composed with the generic wire tables (AIXML2VI_GENERIC_WIRES=1), loaded by a fresh
LabVIEW - which routes every wire between the terminals' real hotpoints - and saved as a copy
(lv-save.ps1). A fan-out's saved table gives each end's position relative to the source exactly
(wire_tree.walk), so the one unknown end's hotpoint, less the centre of its terminal, is the
primitive's offset. Ends are matched by position, every way round, and a wire counts only where
exactly one assignment fits; a primitive measured in one wire is known for the next (bootstrap).
A primitive's offsets must all agree.

--write adds each to parts/hotpoints.json and parts/hotpoints_exact.json under "<primResID>".
"""
import glob
import json
import os
import subprocess
import sys
import xml.etree.ElementTree as ET

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
COMPOSER = os.path.normpath(os.path.join(HERE, "..", "..", "scripts", "aixml-pylabview"))
sys.path.insert(1, COMPOSER)
import lvheap  # noqa: E402
import selftest as stt  # noqa: E402
import wire_route  # noqa: E402
import wire_tree  # noqa: E402

PY = sys.executable
PARTS = os.path.join(COMPOSER, "parts")


def save_probes(work, probes):
    """-> the BDHb.xml of LabVIEW's saved copy of each probe that composed and saved."""
    stt.restart_labview()
    out = []
    for src in probes:
        name = os.path.splitext(os.path.basename(src))[0]
        vi = os.path.join(work, name + ".vi")
        saved = os.path.join(work, name + " saved.vi")
        r = subprocess.run([PY, os.path.join(COMPOSER, "aixml2vi.py"), src, vi], capture_output=True, text=True,
                           env=dict(os.environ, AIXML2VI_GENERIC_WIRES="1"), stdin=subprocess.DEVNULL)
        if not os.path.exists(vi):
            print("%-28s NOT COMPOSED %s" % (name, (r.stdout + r.stderr).strip().splitlines()[-1:]))
            continue
        r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                            os.path.join(HERE, "lv-save.ps1"), "-ViPath", vi, "-CopyPath", saved],
                           capture_output=True, text=True, stdin=subprocess.DEVNULL)
        if "saved" not in r.stdout:
            print("%-28s SAVE FAILED %s" % (name, (r.stdout + r.stderr).strip()[:160]))
            continue
        main = lvheap.extract(saved, os.path.join(work, name + " saved.bundle"))
        out.append(glob.glob(os.path.join(os.path.dirname(main), "*_BDHb.xml"))[0])
    return out


def measure(bd_files, hp):
    """-> {primResID: (dy, dx)} for the primitives each fan-out pins down, and the evidence."""
    wires = []
    for f in bd_files:
        bd = ET.parse(f).getroot()
        g = wire_route.Geometry(bd, ())
        for s in bd.iter("SL__arrayElement"):
            tl = s.find("termList") if s.get("class") == "signal" else None
            if tl is None or len(tl) < 3:
                continue
            ends = [g.rect(x.get("uid")) for x in tl]
            walked = wire_tree.walk(s.findtext("compressedWireTable") or "")
            if None in ends or not walked:
                continue
            wires.append((os.path.basename(f), ends, walked))
    learned, evidence = {}, {}

    def centre(e):
        t, l, b, r = e[0]
        return (t + b) // 2, (l + r) // 2

    def known(e):
        if e[1] is not None and str(e[1]) in learned:
            dy, dx = learned[str(e[1])]
            y, x = centre(e)
            return y + dy, x + dx
        return hp.of(*e) if hp.exact(*e) else None

    def fit(ends, walked, u):
        """The offsets of end u that make the walked ends agree with every other (known) end."""
        fits = set()
        cy, cx = centre(ends[u])
        for s in range(len(ends)):
            others = [i for i in range(len(ends)) if i not in (s, u)]
            if s != u:
                hs, rest = known(ends[s]), list(walked)
                for i in others:
                    hk = known(ends[i])
                    d = (hk[0] - hs[0], hk[1] - hs[1])
                    if d not in rest:
                        break
                    rest.remove(d)
                else:
                    if len(rest) == 1:
                        fits.add((hs[0] + rest[0][0] - cy, hs[1] + rest[0][1] - cx))
            else:
                h0 = known(ends[others[0]])
                for w in walked:
                    hs = (h0[0] - w[0], h0[1] - w[1])
                    if sorted((known(ends[i])[0] - hs[0], known(ends[i])[1] - hs[1]) for i in others) == sorted(walked):
                        fits.add((hs[0] - cy, hs[1] - cx))
        return fits

    # bootstrap: a wire with ONE unknown end teaches that primitive's offset
    progress = True
    while progress:
        progress = False
        for name, ends, walked in wires:
            unknown = [i for i, e in enumerate(ends) if known(e) is None]
            if len(unknown) == 1 and ends[unknown[0]][1] is not None:
                fits = fit(ends, walked, unknown[0])
                if len(fits) == 1:
                    learned[str(ends[unknown[0]][1])] = fits.pop()
                    progress = True
    # evidence: every end of a learned primitive, measured again in every wire with the others known
    for name, ends, walked in wires:
        for u, e in enumerate(ends):
            rid = str(e[1]) if e[1] is not None else None
            if rid not in learned:
                continue
            saved = learned.pop(rid)
            if all(known(x) is not None for i, x in enumerate(ends) if i != u):
                fits = fit(ends, walked, u)
                evidence.setdefault(rid, []).append((name, fits.pop() if len(fits) == 1 else ("ambiguous", len(fits))))
            learned[rid] = saved
    return learned, evidence


def main(argv):
    work = os.path.normpath(os.path.abspath(argv[0]))
    probes = [a for a in argv[1:] if not a.startswith("--")]
    os.makedirs(work, exist_ok=True)
    hp = wire_route.Hotpoints(PARTS)
    learned, evidence = measure(save_probes(work, probes), hp)
    agreed = {}
    for rid, ev in sorted(evidence.items()):
        offs = {o for _, o in ev}
        print("%s: %s from %s" % (rid, " / ".join(map(str, sorted(offs))), ", ".join(n for n, _ in ev)))
        if len(offs) == 1:
            agreed[rid] = offs.pop()
    if "--write" in argv and agreed:
        p, ex = os.path.join(PARTS, "hotpoints.json"), os.path.join(PARTS, "hotpoints_exact.json")
        corr = json.load(open(p, encoding="utf-8"))
        exact = set(json.load(open(ex, encoding="utf-8")))
        for rid, off in agreed.items():
            corr[rid] = list(off)
            exact.add(rid)
            for k in [k for k in corr if k.startswith(rid + "/")]:
                del corr[k]
        json.dump(corr, open(p, "w", encoding="utf-8", newline="\n"), indent=1, sort_keys=True)
        json.dump(sorted(exact), open(ex, "w", encoding="utf-8", newline="\n"), indent=1)
        print("wrote %d primitives" % len(agreed))


if __name__ == "__main__":
    main(sys.argv[1:])
