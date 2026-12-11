# -*- coding: utf-8 -*-
"""Which LabVIEW PRIMITIVES the pylabview composer cannot build yet - from LabVIEW's own lists,
not from what NI's code happens to use.

    python -I unsupported_primitives.py <out.md> [--labview "C:\\Program Files (x86)\\...\\LabVIEW 2026"]

Three sources, each read from the installation:
  * the PALETTES: every menus\\**\\*.mnu holds one record per primitive item - the primResID u16,
    `00 04 00 00 00 00`, then the Pascal string `Function` (tls.mnu: 0x06C2 = 1730 = New TLS
    Configuration). Measured 2026-12-10: 507 distinct primResIDs.
  * LabVIEW's NAME table: resource\\labview.rsc, block DNm#, one section per primResID named as the
    palette shows it (Index="1732" Name="Accept TLS"); 900 entries, every palette primResID named.
  * the COMPOSER: a primitive is built from its harvested part (parts\\prim__<primResID>.xml) under
    the name its tables map to that primResID (aixml2vi.load_names).

Nodes that are no `Function` item - Format Into File, Build Map, Start Asynchronous Call ... -
have a primResID in DNm# but no palette record of this shape; they are listed from
node-names.txt (names NI's exports use), each composed alone to see what the composer says.
Usage counts come from census.json (in how many NI example VIs the name occurs).
"""
import collections
import glob
import html
import json
import os
import re
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
COMPOSER = os.path.join(REPO, "scripts", "aixml-pylabview")
sys.path.insert(0, COMPOSER)
sys.path.insert(0, HERE)
sys.path.insert(0, os.path.join(REPO, "experiments", "aixml-without-grpc"))
import aixml2vi  # noqa: E402
import lvheap  # noqa: E402

RECORD = re.compile(rb"(..)\x00\x04\x00\x00\x00\x00\x08Function", re.S)


def palette_prims(menus):
    """primResID -> set of palette files (relative to menus\\Categories where they live there)."""
    out = collections.defaultdict(set)
    for mnu in glob.glob(os.path.join(menus, "**", "*.mnu"), recursive=True):
        b = open(mnu, "rb").read()
        if b[:4] != b"RSRC":
            continue
        for m in RECORD.finditer(b):
            out[int.from_bytes(m.group(1), "big")].add(os.path.relpath(mnu, menus).replace("Categories\\", ""))
    return out


def lv_names(labview, work):
    """primResID -> name, from labview.rsc's DNm# block (pylabview extract)."""
    shutil_dir = os.path.join(work, "rsc")
    os.makedirs(os.path.join(shutil_dir, "x"), exist_ok=True)
    src = os.path.join(shutil_dir, "labview.rsc")
    with open(os.path.join(labview, "resource", "labview.rsc"), "rb") as f, open(src, "wb") as g:
        g.write(f.read())
    code, out = lvheap.run_pylabview(["-x", "-i", src, "-m", os.path.join(shutil_dir, "x", "labview.xml")], timeout=600)
    root = ET.parse(os.path.join(shutil_dir, "x", "labview.xml")).getroot()
    for blk in root.iter():
        secs = blk.findall("Section")
        if any(s.get("Name") == "Accept TLS" for s in secs):
            return {int(s.get("Index")): s.get("Name") or s.findtext("String") for s in secs}
    raise SystemExit("labview.rsc: no block names the primitives (pylabview: %s)" % out[-300:])


# primitives whose wired probe of the part's own types fails but which RAN in a suite test with the
# types real code wires (experiments/aixml-without-grpc/tests): the part was cut with one class
# object (Flatten To String, the DVR pair, Preserve Run-Time Class) or one reference class, or it
# was probed with a refnum control no code holds (Flush Event Queue: the registration comes from
# Register For Events)
USED_IN_TESTS = {1164: "t265", 2408: "t265", 2409: "t265", 8011: "t265", 8017: "t265", 8018: "t265", 2135: "t266", 1087: "t265", 8075: "t267", 8016: "t265", 8000: "t279"}


def compose_alone(name, work):
    """The composer's last line for a single unwired Node of this name."""
    src = os.path.join(work, "alone.xml")
    with open(src, "w", encoding="utf-8") as f:
        f.write('<VI _name="alone.vi" description="one node">\n  <Node _name="%s" uid="4200" uid_parent="root" '
                'inputs="" outputs=""/>\n</VI>\n' % html.escape(name, quote=True))
    r = subprocess.run([sys.executable, os.path.join(COMPOSER, "aixml2vi.py"), src, os.path.join(work, "alone.vi")],
                       capture_output=True, text=True, stdin=subprocess.DEVNULL)
    lines = (r.stdout + r.stderr).strip().splitlines()
    return lines[-1] if lines else ""


def main(argv):
    out_md = argv[0]
    labview = argv[argv.index("--labview") + 1] if "--labview" in argv else \
        r"C:\Program Files (x86)\National Instruments\LabVIEW 2026"
    work = tempfile.mkdtemp(prefix="unsupported-prims-")
    pal = palette_prims(os.path.join(labview, "menus"))
    names = lv_names(labview, work)
    by_name, _ = aixml2vi.load_names()
    known = {int(r) for r in by_name.values()}
    parts = {int(os.path.basename(f)[6:-4]) for f in glob.glob(os.path.join(COMPOSER, "parts", "prim__*.xml"))
             if os.path.basename(f)[6:-4].isdigit()}
    census = json.load(open(os.path.join(HERE, "census.json"), encoding="utf-8"))
    used = {r["key"][5:]: r["vis"] for r in census["rows"] if r["key"].startswith("node:")}

    def uses(name):
        return used.get(html.escape(name, quote=False), used.get(name, 0))

    no_part = sorted((r for r in pal if r not in parts), key=lambda r: (sorted(pal[r])[0], r))
    no_name = sorted(r for r in pal if r in parts and r not in known)
    candidates = [r for r in pal if r in parts and r in known]
    # WIRED: a Control of its own type on every input, an Indicator on every output - composed
    # only, no LabVIEW (learn_primitives.verify loads them too). A primitive whose terminal types
    # the composer cannot put on a panel or a wire is no gap of the primitive but of the TYPE
    import concurrent.futures
    import learn_primitives as lp
    _, terms = aixml2vi.load_names()
    inv_known = {int(r): n for n, r in by_name.items()}

    def wired(r):
        probe, why = lp.wired_probe(r, inv_known[r], lp.part_terminals(r, terms), "w_%d.vi" % r)
        if probe is None:
            return r, why
        src = os.path.join(work, "w_%d.xml" % r)
        with open(src, "w", encoding="utf-8") as f:
            f.write(probe)
        code, log = lp.compose(src, src[:-4] + ".vi")
        return r, (log.splitlines()[-1].replace("UNSUPPORTED: ", "") if code else None)

    with concurrent.futures.ThreadPoolExecutor(8) as ex:
        probed = dict(ex.map(wired, candidates))
    # a terminal with NO type in the part is polymorphic - typed by what is wired to it (Add,
    # Index Array ...); a probe of the part's own types cannot test it, so it is not counted
    # - but a terminal whose part DOES hold a type the reader cannot name (IrDA's IrdaNetConn,
    # Bluetooth's BluetoothCon, Refnum to Path's refnum) is a type gap, not polymorphism
    def untyped(r):
        root = ET.parse(os.path.join(COMPOSER, "parts", "prim__%d.xml" % r)).getroot()
        return all(t.get("Type") != "Refnum" for t in root.find("types"))
    poly = {r for r, why in probed.items() if why and "type None not carried" in why and untyped(r)}
    # a probe of the PART's own types can fail where the primitive works with the types code
    # really wires: the part was cut with one class object or one refnum class. These ran in a
    # suite test with other types and are counted composable, with the test named (2026-12-10)
    in_use = {r: t for r, t in USED_IN_TESTS.items() if probed.get(r)}
    type_gap = {r: why for r, why in probed.items() if why and r not in poly and r not in in_use}
    ok = [r for r in candidates if r not in type_gap]

    # nodes NI's code uses that are no palette Function record, and the composer refuses alone
    nodes = [html.unescape(l.strip()) for l in open(os.path.join(HERE, "node-names.txt"), encoding="utf-8") if l.strip()]
    inv = collections.defaultdict(list)
    for r, n in names.items():
        inv[n].append(r)
    other = []
    for n in nodes:
        rids = inv.get(n, [])
        mq = re.fullmatch(r"\?primResID (\d+)", n)
        if mq:
            # the reader's name for a node NI's export did not name: LabVIEW's own is in DNm#
            rids = [int(mq.group(1))]
        if any(r in pal for r in rids):
            continue
        msg = compose_alone(n, work)
        if "not a primitive this prototype knows" in msg or "has no harvested part" in msg or "CRASH" in msg \
                or "stored raw" in msg or "cannot write yet" in msg or "loads FATALLY insane" in msg:
            other.append((n, rids, msg.replace("UNSUPPORTED: ", "")))

    L = ["# Primitives the pylabview composer cannot build yet", "",
         "Generated by `experiments/palette-sweep/unsupported_primitives.py` from the installation's",
         "palettes (`menus\\**\\*.mnu`), LabVIEW's own name table (`resource\\labview.rsc`, block `DNm#`)",
         "and the composer's parts and name tables. Re-run it after a composer change; do not edit by hand.", "",
         "| | primResIDs |", "|---|---:|",
         "| primitives on LabVIEW's palettes | %d |" % len(pal),
         "| composable (part and name) | %d |" % len(ok),
         "| **no part** (never harvested) | %d |" % len(no_part),
         "| **part, but the composer knows no name for it** | %d |" % len(no_name),
         "| **part and name, but a terminal TYPE does not compose** | %d |" % len(type_gap),
         "| of the composable: polymorphic, typed only by wiring (not probed) | %d |" % len(poly),
         "| of the composable: the part's own types fail, proven with others in a suite test (%s) | %d |"
         % (", ".join("%d %s" % (r, t) for r, t in sorted(in_use.items())) or "-", len(in_use)), "",
         "\"NI examples\" is the number of NI example VIs that use the node (census.json). Parts and",
         "names of primitives no example uses come from LabVIEW itself (`learn_primitives.py`).", ""]
    L += ["## Part harvested, name missing - the cheapest to close", "",
          "The part is in `parts/`, but no name table maps a name to the primResID, so a `<Node _name=...>`",
          "is refused as \"not a primitive this prototype knows\". A name row (and its terminal names)",
          "would make them composable.", "", "| primResID | name | palette | NI examples |", "|---:|---|---|---:|"]
    L += ["| %d | %s | %s | %d |" % (r, names.get(r, "?"), sorted(pal[r])[0], uses(names.get(r, ""))) for r in no_name]
    L += ["", "## Part and name, but a terminal type does not compose", "",
          "Composed WIRED - a Control of its own type on each input, an Indicator on each output. The",
          "primitive is not the gap: its terminal type is, on a panel or a wire.", "",
          "| primResID | name | palette | composer |", "|---:|---|---|---|"]
    L += ["| %d | %s | %s | %s |" % (r, names.get(r, "?"), sorted(pal[r])[0], type_gap[r].replace("|", "/"))
          for r in sorted(type_gap)]
    L += ["", "## No part", "", "Grouped by palette; the part has to be harvested from a VI that holds the primitive.", "",
          "| palette | primitives (primResID) | NI examples |", "|---|---|---:|"]
    groups = collections.defaultdict(list)
    for r in no_part:
        groups[sorted(pal[r])[0]].append(r)
    for g in sorted(groups):
        L.append("| %s | %s | %d |" % (g.replace("\\", "/"), "; ".join("%s (%d)" % (names.get(r, "?"), r) for r in groups[g]),
                                        sum(uses(names.get(r, "")) for r in groups[g])))
    L += ["", "## Nodes NI's code uses that are no palette `Function` item", "",
          "Their palette entry has another shape (a growable node, a structure-like node, an Express or",
          "script node), so the table above does not see them. Each was composed ALONE; nodes that only",
          "need a wire to be typed are left out.", "", "| node | primResID | NI examples | composer |", "|---|---|---:|---|"]
    L += ["| %s | %s | %d | %s |" % (n if not n.startswith("?") else "%s (`%s`)" % (names.get(r[0], "?"), n),
                                     ", ".join(map(str, r)) or "-", uses(n), m.replace("|", "/")) for n, r, m in
          sorted(other, key=lambda x: -uses(x[0]))]
    with open(out_md, "w", encoding="utf-8") as f:
        f.write("\n".join(L) + "\n")
    print("palette %d, ok %d, no part %d, part without name %d, type gap %d, other nodes %d -> %s" % (
        len(pal), len(ok), len(no_part), len(no_name), len(type_gap), len(other), out_md))


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
