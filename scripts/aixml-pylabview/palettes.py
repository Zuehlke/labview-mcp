# -*- coding: utf-8 -*-
"""Which object of NI's Silver or Fuse palette a front-panel control is, and that object's .ctl (issue #325).

A control dropped from a palette keeps nothing that names it: a Silver numeric is a stdNum of the same style id as the
modern one. What tells them apart are its PARTS - which there are, and which picture each draws, the embedded ones by
their content. `palettes.tsv` holds that print for every .ctl of the two palettes, so the reader writes
`palette="Silver Stop Button"` and the composer builds the control from NI's own file (aixml2vi.custom_control_parts).

    palettes.py <vi.lib>      writes palettes.tsv anew from an installation (LabVIEW 2026 made the one here)
"""
import glob
import hashlib
import os
import shutil
import sys
import tempfile

FAMILIES = {"Silver": ("silver_ctls", "NI_Silver"), "Fuse": ("NXG_controls", "NI_NXG")}
TABLE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "palettes.tsv")
# parts that say nothing about the palette: the label and caption, and what holds content of its own
_LABELS = ("16", "82", "8019")
_CONTENT = ("scale", "stdNum", "indArr", "treeControl")
_rows = None


def fingerprint(ddo, bundle, cache):
    """The control's print; `cache` keeps the hash of each embedded picture of one VI."""
    import harvest_parts
    plist, out = ddo.find("partsList"), []
    for p in plist if plist is not None else []:
        pid = p.findtext("partID")
        if p.get("class") == "annex":
            out.append("a" + (p.findtext("rsrcID") or ""))
            continue
        if pid in _LABELS or p.get("class") in _CONTENT:
            continue
        images = []
        for e in p.iter("ImageResID"):
            t = (e.text or "").strip()
            if t.isdigit() and int(t) > 0:
                if t not in cache:
                    found = harvest_parts.dsim_images(bundle, {int(t)})
                    cache[t] = hashlib.sha1(str(sorted(found.values())).encode()).hexdigest()[:8]
                t = cache[t]
            images.append(t)
        out.append("%s:%s" % (pid, ",".join(dict.fromkeys(images))))
    return hashlib.sha1("|".join([ddo.get("class") or ""] + sorted(out)).encode()).hexdigest()[:12]


def rows():
    """[(print, name, path below vi.lib)], the name as palette= spells it."""
    global _rows
    if _rows is None:
        with open(TABLE, encoding="utf-8") as f:
            _rows = [tuple(line.rstrip("\r\n").split("\t")) for line in f if line.strip() and line[0] != "#"]
    return _rows


def named(ddo, bundle, cache, indicator):
    """The palette name of a control, or None. A palette's control and indicator are often one picture: the name
    follows the direction; of the arrays and clusters, which differ in content only, it is the empty one."""
    mark = fingerprint(ddo, bundle, cache)
    names = [n for m, n, _ in rows() if m == mark]
    if not names:
        return None
    plain = [n for n in names if n.split(" ", 1)[1] in ("Array", "Cluster")]
    ways = [n for n in names if n.endswith(" Indicator" if indicator else " Control")]
    return (plain or ways or names)[0]


def path_of(name, lv_root):
    """The .ctl of a palette name in this installation, or None."""
    rel = next((r for _, n, r in rows() if n.lower() == name.strip().lower()), None)
    path = os.path.join(lv_root, "vi.lib", rel) if rel and lv_root else None
    return path if path and os.path.exists(path) else None


def roles_of(name, lv_root, indicator):
    """{role: .ctl} for the fields of a palette's cluster or array - ControlLook.PaletteRoles in the server."""
    family, way = name.split(" ", 1)[0], "Indicator" if indicator else "Control"
    wanted = {"cluster": ["Cluster"], "array": ["Array"], "numericArray": ["Array - Numeric"], "stringArray": ["Array - String"],
              "error": ["Error Out" if indicator else "Error In"], "numeric": ["Numeric " + way, "Numeric Control"], "enum": ["Enum"],
              "bool": ["LED"] if indicator else ["Push Button"], "stop": ["LED"] if indicator else ["Stop Button", "Push Button"],
              "string": ["String " + way, "String Control"], "path": ["File Path " + way, "File Path Control"],
              "timestamp": ["Time Stamp " + way, "Time Stamp Control"]}
    out = {}
    for role, names in wanted.items():
        path = next((p for p in (path_of("%s %s" % (family, n), lv_root) for n in names) if p), None)
        if path:
            out[role] = path
    return out


def main(vilib):
    import lvheap
    out = []
    for family, (folder, suffix) in FAMILIES.items():
        for f in sorted(glob.glob(os.path.join(vilib, folder, "**", "*.ctl"), recursive=True)):
            tmp = tempfile.mkdtemp(prefix="pal_")
            try:
                b = lvheap.Bundle(lvheap.extract(f, tmp))
                dco = next((e for e in b.fp.iter("SL__arrayElement") if e.get("class") == "fPDCO"), None)
                if dco is not None:
                    name = " ".join(os.path.basename(f)[:-4].replace(suffix, "").split())
                    out.append((fingerprint(dco.find("ddo"), b, {}), "%s %s" % (family, name), os.path.relpath(f, vilib)))
            finally:
                shutil.rmtree(tmp, ignore_errors=True)
    with open(TABLE, "w", encoding="utf-8", newline="\n") as f:
        f.write("# print\tpalette name\tfile below vi.lib - written by palettes.py\n")
        f.writelines("\t".join(r) + "\n" for r in out)
    names = [n.lower() for _, n, _ in out]
    print("%d controls, %d prints, twice: %s" % (len(out), len({r[0] for r in out}), sorted({n for n in names if names.count(n) > 1})))


if __name__ == "__main__":
    sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
    main(sys.argv[1])
