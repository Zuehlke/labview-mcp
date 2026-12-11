# -*- coding: utf-8 -*-
"""LEARN primitives the composer has no part or no name for - from LabVIEW itself, not from what
NI's examples happen to use.

    python -I learn_primitives.py tables                    names from labview.rsc -> the two tables
    python -I learn_primitives.py harvest [--out DIR] [--write] [--only 1740,2453]
    python -I learn_primitives.py verify  [--out DIR] [--only ...]

tables   LabVIEW's DNm# block (resource\\labview.rsc) holds, per primResID, the palette name and
         then one string per parmIndex - entry 0 is the output that carries no parmIndex (`out`),
         entry k the terminal of parmIndex k (Start TLS: `error out`, '', `server certificate
         chain`, `TLS connection` ...). Measured 2026-12-10 against the tables learned from NI's
         exports: 1 507 of 1 531 names agree; most of the 24 others were learned for primitives
         with NO part, where the slot was never checked. Writes primitive-names-labview.tsv and
         terminal-names-labview.tsv beside the composer; aixml2vi.load_names reads them LAST, so
         an earlier table wins wherever it names a primitive.
harvest  For every palette primitive with no part (and the growable nodes NI's code uses): a donor
         VI of N unwired Add nodes is composed, a generated VI Server helper turns node i into
         primitive i with {LV.Node} Replace, PaletteString = its NAME (docs/in-place-edits.md),
         saves, and harvest_parts.py cuts the parts from LabVIEW's save. --write copies the new
         prim__*.xml into parts/.
verify   Every learned primitive WIRED - a Control of the terminal's own type on each input, an
         Indicator on each output - composed and loaded in LabVIEW: ExecState 1, no `Insane` line,
         no DWarn outside selftest.EXPECTED_DWARNS. Composed ALONE and unwired, Add and Sine are
         broken too (`Going from good to bad after compiling`), so that says nothing.
"""
import collections
import glob
import html
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
COMPOSER = os.path.join(REPO, "scripts", "aixml-pylabview")
SELFTEST = os.path.join(REPO, "experiments", "aixml-without-grpc")
sys.path.insert(0, COMPOSER)
sys.path.insert(0, SELFTEST)
sys.path.insert(0, HERE)
import aixml2vi  # noqa: E402
import lvheap  # noqa: E402
import unsupported_primitives as up  # noqa: E402

LABVIEW = r"C:\Program Files (x86)\National Instruments\LabVIEW 2026"
PARTS = os.path.join(COMPOSER, "parts")
BATCH = 20


def dnm(work):
    """primResID -> [name, terminal of parmIndex 0 ('out'), 1, 2 ...] from labview.rsc."""
    d = os.path.join(work, "rsc")
    os.makedirs(os.path.join(d, "x"), exist_ok=True)
    shutil.copy(os.path.join(LABVIEW, "resource", "labview.rsc"), d)
    xml = os.path.join(d, "x", "labview.xml")
    if not os.path.exists(xml):
        lvheap.run_pylabview(["-x", "-i", os.path.join(d, "labview.rsc"), "-m", xml], timeout=600)
    blk = ET.parse(xml).getroot().find("DNmsh")
    return {int(s.get("Index")): [x.text or "" for x in s.findall("String")] for s in blk.findall("Section")}


def esc(s):
    return s.replace("\\", "\\5C").replace("\t", " ")


def write_tables(table):
    with open(os.path.join(COMPOSER, "primitive-names-labview.tsv"), "w", encoding="utf-8", newline="\n") as f:
        f.write("# primResID -> name, as LabVIEW names the primitive: resource\\labview.rsc, block DNm#.\n"
                "# Written by experiments/palette-sweep/learn_primitives.py tables; do not edit. Read LAST\n"
                "# by aixml2vi.load_names - a name another table maps keeps that primResID.\n")
        f.write("primResID\tname\n")
        for rid in sorted(table):
            if table[rid] and table[rid][0]:
                f.write("%d\t%s\n" % (rid, esc(table[rid][0])))
    n = 0
    with open(os.path.join(COMPOSER, "terminal-names-labview.tsv"), "w", encoding="utf-8", newline="\n") as f:
        f.write("# (primResID, parmIndex) -> terminal name from labview.rsc, block DNm#: entry 0 is the\n"
                "# output without a parmIndex ('out'), entry k parmIndex k. 1 507 of 1 531 agreed with the\n"
                "# names learned from NI's exports (2026-12-10). Written by learn_primitives.py; read LAST.\n")
        f.write("primResID\tnode\tparmIndex\tterminal\n")
        for rid in sorted(table):
            for k, t in enumerate(table[rid][1:]):
                if t:
                    f.write("%d\t%s\t%s\t%s\n" % (rid, esc(table[rid][0]), "out" if k == 0 else k, esc(t)))
                    n += 1
    return n


def targets(table, only):
    """primResIDs to harvest: palette primitives with no part, and the named nodes NI's code uses
    that have no part (Format Into File, Build Map ...)."""
    if only:
        return only
    pal = up.palette_prims(os.path.join(LABVIEW, "menus"))
    have = {int(os.path.basename(f)[6:-4]) for f in glob.glob(os.path.join(PARTS, "prim__*.xml"))
            if os.path.basename(f)[6:-4].isdigit()}
    inv = {}
    for r, v in sorted(table.items()):
        if v:
            inv.setdefault(v[0], r)
    nodes = [html.unescape(l.strip()) for l in open(os.path.join(HERE, "node-names.txt"), encoding="utf-8") if l.strip()]
    # a name the composer already builds under ANOTHER primResID is no gap (TDMS Write is 1735-ish
    # in NI's code and also 24110 in DNm#): only names it has no part for count
    # a node outside the palette's Function items counts only where the composer refuses it as an
    # unknown or part-less primitive: Build Array, Bundle, Format Into String ... are built by node
    # classes of their own and were swept up as 57 false targets by a first run (2026-12-10)
    work = tempfile.mkdtemp(prefix="alone-")
    extra = set()
    for n in nodes:
        m = re.fullmatch(r"\?primResID (\d+)", n)
        rid = int(m.group(1)) if m else inv.get(n)
        if rid is None or rid in pal or rid in have:
            continue
        msg = up.compose_alone(n, work)
        if "not a primitive this prototype knows" in msg or "has no harvested part" in msg:
            extra.add(rid)
    return sorted(r for r in set(pal) | extra if r not in have and r in table)


def compose(src, vi):
    r = subprocess.run([sys.executable, os.path.join(COMPOSER, "aixml2vi.py"), src, vi],
                       capture_output=True, text=True, stdin=subprocess.DEVNULL)
    return r.returncode, (r.stdout + r.stderr).strip()


def replace_batch(rids, table, out, tag, by_style=False):
    """One donor VI per primitive, each a single unwired Add; one helper opens each donor, Replaces
    its only node by the primitive (PaletteString = name) and saves it. One node per VI because a
    Replace by a primitive of ANOTHER class invalidated every other reference read from the same
    Nodes[] (error 1055 on 137 of 224 in a batched first run, 2026-12-10). {rid: donor vi},
    {rid: Replace error code}."""
    vis = {}
    for rid in rids:
        donor = os.path.join(out, "donor_%d%s.xml" % (rid, "s" if by_style else ""))
        open(donor, "w", encoding="utf-8").write('<VI _name="%s.vi" description="An Add for LabVIEW to replace.">\n'
                                                '  <Node _name="Add" uid="4300" uid_parent="root" inputs="x:,y:" outputs="x+y:"/>\n</VI>\n'
                                                % os.path.basename(donor)[:-4])
        code, log = compose(donor, donor[:-4] + ".vi")
        if code:
            raise SystemExit("donor did not compose: " + log.splitlines()[-1])
        vis[rid] = donor[:-4] + ".vi"
    h = ['<VI _name="lp_replace_%s.vi" description="Replace the only node of each donor VI by a primitive, then save it.">' % tag]
    codes = []
    for i, rid in enumerate(rids):
        u = 5000 + 20 * i
        name = html.escape(table[rid][0], quote=True).replace("\\", "\\5C").replace(",", "\\2C").replace(":", "\\3A")
        path = vis[rid].replace("\\", "\\5C")
        h += ['  <Constant _name="vi path %d" type="path" value="%s" outputs="value:%d.value" uid="%d" uid_parent="root"/>' % (i, path, u, u),
              '  <Node _name="Open VI Reference" inputs="vi path:%d.value" outputs="vi reference:%d.ref,error out:%d.err" uid="%d" uid_parent="root"/>' % (u, u + 1, u + 1, u + 1),
              '  <Node _name="Property Node" fields="read+Block Diagram" type="{LV.VI}" inputs="reference:%d.ref,error in (no error):%d.err" outputs="Block Diagram:%d.bd,reference out:%d.vi,error out:%d.err" uid="%d" uid_parent="root"/>' % (u + 1, u + 1, u + 2, u + 2, u + 2, u + 2),
              '  <Node _name="Property Node" fields="read+Nodes[]" type="{LV.Diagram}" inputs="reference:%d.bd,error in (no error):%d.err" outputs="Nodes[]:%d.nodes,reference out:,error out:%d.err" uid="%d" uid_parent="root"/>' % (u + 2, u + 2, u + 3, u + 3, u + 3),
              '  <Constant _name="first %d" type="int32" value="0" outputs="value:%d.value" uid="%d" uid_parent="root"/>' % (i, u + 4, u + 4),
              '  <Node _name="Index Array" inputs="array:%d.nodes,index:%d.value" outputs="element:%d.element" uid="%d" uid_parent="root"/>' % (u + 3, u + 4, u + 5, u + 5),
              ('  <Constant _name="style %d" type="uint32" value="%d" outputs="value:%d.value" uid="%d" uid_parent="root"/>' % (i, rid, u + 6, u + 6)
               if by_style else
               '  <Constant _name="name %d" type="string" value="%s" outputs="value:%d.value" uid="%d" uid_parent="root"/>' % (i, name, u + 6, u + 6)),
              '  <Node _name="Invoke Node" target="Replace" type="{LV.Node}" inputs="reference:%d.element,error in (no error):%d.err,%s" '
              'outputs="reference out:,error out:%d.err,Replace:" uid="%d" uid_parent="root"/>'
              % (u + 5, u + 3, ("Style:%d.value,Path:,PaletteString:" if by_style else "Style:,Path:,PaletteString:%d.value") % (u + 6), u + 7, u + 7),
              '  <Node _name="Invoke Node" target="Save.Instrument" type="{LV.VI}" inputs="reference:%d.vi,error in (no error):%d.err,Path to saved file:,Save a Copy:,Without Diagram:" outputs="reference out:%d.vi,error out:%d.err" uid="%d" uid_parent="root"/>' % (u + 2, u + 7, u + 8, u + 8, u + 8),
              '  <Node _name="Close Reference" inputs="reference:%d.vi,error in (no error):%d.err" outputs="error out:%d.err" uid="%d" uid_parent="root"/>' % (u + 8, u + 8, u + 9, u + 9),
              '  <Node _name="Unbundle By Name" fields="code" inputs="input cluster:%d.err" outputs="code:%d.code" uid="%d" uid_parent="root"/>' % (u + 9, u + 10, u + 10)]
        codes.append("%d.code" % (u + 10))
    h += ['  <Node _name="Build Array" inputs="%s" outputs="appended array:4900.arr" uid="4900" uid_parent="root"/>'
          % ",".join("element:%s" % c for c in codes),
          '  <Indicator _name="codes" inputs="value:4900.arr" type="array{int32}" uid="4910" uid_parent="root" value="[]"/>',
          "</VI>"]
    hs = os.path.join(out, "lp_replace_%s.xml" % tag)
    open(hs, "w", encoding="utf-8").write("\n".join(h) + "\n")
    code, log = compose(hs, hs[:-4] + ".vi")
    if code:
        raise SystemExit("helper did not compose: " + log.splitlines()[-1])
    import selftest
    state, got, raw = selftest.lvcom(hs[:-4] + ".vi", "", ["codes"], run=True, timeout=300)
    arr = [int(x) for x in re.findall(r"-?\d+", got.get("codes", ""))]
    print("  batch %s: ExecState %s, codes %s" % (tag, state, arr))
    return vis, dict(zip(rids, arr))


def harvest(rids, table, out, write):
    os.makedirs(out, exist_ok=True)
    got, failed = {}, {}
    for b in range(0, len(rids), BATCH):
        batch = rids[b:b + BATCH]
        vis, codes = replace_batch(batch, table, out, "%03d" % (b // BATCH))
        tmp = tempfile.mkdtemp(prefix="hv-", dir=out)
        subprocess.run([sys.executable, os.path.join(COMPOSER, "harvest_parts.py"), tmp] + [vis[r] for r in batch if codes.get(r) == 0],
                       capture_output=True, text=True, stdin=subprocess.DEVNULL)
        retry = [r for r in batch if codes.get(r) == 1054]
        if retry:
            # an unknown PaletteString (error 1054): Replace's Style input takes the primResID itself
            vis2, codes2 = replace_batch(retry, table, out, "%03ds" % (b // BATCH), by_style=True)
            vis.update(vis2)
            codes.update(codes2)
            subprocess.run([sys.executable, os.path.join(COMPOSER, "harvest_parts.py"), tmp] + [vis2[r] for r in retry if codes2.get(r) == 0],
                           capture_output=True, text=True, stdin=subprocess.DEVNULL)
        for rid in batch:
            f = os.path.join(tmp, "prim__%d.xml" % rid)
            if os.path.exists(f):
                got[rid] = f
            else:
                failed[rid] = codes.get(rid)
    print("harvested %d, not harvested %d" % (len(got), len(failed)))
    for rid, c in sorted(failed.items()):
        print("  NOT %d %s (Replace error %s)" % (rid, table[rid][0], c))
    if write:
        for rid, f in got.items():
            shutil.copy(f, PARTS)
        print("copied %d parts into %s" % (len(got), PARTS))
    json.dump({"harvested": sorted(got), "failed": {str(k): v for k, v in failed.items()}},
              open(os.path.join(out, "harvest.json"), "w"), indent=1)
    return got


def part_terminals(rid, terms):
    """[(terminal name, AIXML type or None, is output)] of a prim part, in termList order."""
    import vi2aixml
    root = ET.parse(os.path.join(PARTS, "prim__%d.xml" % rid)).getroot()
    types = list(root.find("types"))
    heap = root.find("heap")
    tid_type = {}
    for i, e in enumerate(heap.iter("typeDesc")):
        if i < len(types):
            tid_type.setdefault(e.text, types[i])
    out = []
    for t in heap.iter("SL__arrayElement"):
        dco = t.find("dco")
        if t.get("class") != "term" or dco is None or dco.get("class") != "parm":
            continue
        slot = dco.findtext("parmIndex") or "out"
        ty = tid_type.get(dco.findtext("typeDesc"))
        out.append((terms.get((str(rid), slot)), vi2aixml.aixml_type(ty) if ty is not None else None,
                    bool(int(dco.findtext("objFlags") or 0) & 1)))
    return out


def aesc(s):
    return html.escape(s, quote=True).replace("\\", "\\5C").replace(",", "\\2C").replace(":", "\\3A")


def wired_probe(rid, name, tl, vi_name):
    """AIXML: the primitive with a Control on every input and an Indicator on every output, each of
    the terminal's own type - a primitive unwired is broken in LabVIEW's hands too (Add, Sine:
    ExecState 0 and `Going from good to bad after compiling`, 2026-12-10), so only a WIRED one says
    whether the part composes executable. None and the reason where a terminal has no name or type."""
    bad = [t for t in tl if not t[0] or not t[1] or t[1].startswith("?")]
    if bad:
        return None, "terminal %r type %r not carried" % (bad[0][0], bad[0][1])
    rows = ['<VI _name="%s" description="%s, every terminal wired.">' % (vi_name, aesc(name))]
    ins, outs = [], []
    for i, (tn, ty, is_out) in enumerate(tl):
        u = 4300 + 10 * i
        label = aesc("%s %d" % (tn, i))
        if is_out:
            outs.append("%s:4200.o%d" % (aesc(tn), i))
            rows.append('  <Indicator _name="%s" inputs="value:4200.o%d" type="%s" uid="%d" uid_parent="root"/>' % (label, i, html.escape(ty, quote=True), u))
        else:
            ins.append("%s:%d.value" % (aesc(tn), u))
            rows.append('  <Control _name="%s" outputs="value:%d.value" type="%s" uid="%d" uid_parent="root"/>' % (label, u, html.escape(ty, quote=True), u))
    rows.insert(1, '  <Node _name="%s" uid="4200" uid_parent="root" inputs="%s" outputs="%s"/>' % (aesc(name), ",".join(ins), ",".join(outs)))
    rows.append("</VI>")
    return "\n".join(rows) + "\n", None


def verify(rids, table, out):
    """Each primitive WIRED (wired_probe), composed from the parts and the tables, loaded: ExecState
    1, no `Insane` line, no DWarn outside selftest.EXPECTED_DWARNS."""
    import selftest
    by_name, terms = aixml2vi.load_names()
    res = {}
    for rid in rids:
        name = table[rid][0]
        if by_name.get(name) != str(rid):
            res[rid] = ("NAMED ELSEWHERE", "the tables map %r to %s" % (name, by_name.get(name)))
            continue
        probe, why = wired_probe(rid, name, part_terminals(rid, terms), "v_%d.vi" % rid)
        if probe is None:
            res[rid] = ("TYPE", why)
            continue
        src = os.path.join(out, "v_%d.xml" % rid)
        open(src, "w", encoding="utf-8").write(probe)
        before = len(selftest.dwarn_lines())
        code, log = compose(src, src[:-4] + ".vi")
        if code:
            res[rid] = ("COMPOSE", log.splitlines()[-1] if log else "")
            continue
        state, _, _ = selftest.lvcom(src[:-4] + ".vi", "", [], run=False)
        new = [l for l in selftest.dwarn_lines()[before:] if not any(e in l for e in selftest.EXPECTED_DWARNS)]
        ins = selftest.insanities(src[:-4] + ".vi")
        res[rid] = ("OK" if state == "1" and not new and not ins else "FAILED",
                    "ExecState %s, %d unexpected DWarn, %d insane%s" % (state, len(new), ins, (" - " + new[0][:120]) if new else ""))
        if selftest.dwarn_events() >= selftest.RESTART_AT:
            selftest.restart_labview()
    for rid in rids:
        print("%-6d %-45s %-15s %s" % (rid, table[rid][0][:45], *res[rid]))
    json.dump({str(k): v for k, v in res.items()}, open(os.path.join(out, "verify.json"), "w"), indent=1)
    return res


def main(argv):
    mode = argv[0] if argv else ""
    out = os.path.normpath(argv[argv.index("--out") + 1]) if "--out" in argv else tempfile.mkdtemp(prefix="learn-prims-")
    only = [int(x) for x in argv[argv.index("--only") + 1].split(",")] if "--only" in argv else None
    os.makedirs(out, exist_ok=True)
    table = dnm(out)
    if mode == "tables":
        print("%d primitives, %d terminal names written" % (len(table), write_tables(table)))
    elif mode == "harvest":
        rids = targets(table, only)
        print("%d primitives to harvest" % len(rids))
        harvest(rids, table, out, "--write" in argv)
    elif mode == "verify":
        rids = only or json.load(open(os.path.join(out, "harvest.json")))["harvested"]
        verify(rids, table, out)
    else:
        print(__doc__)
        return 2
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
