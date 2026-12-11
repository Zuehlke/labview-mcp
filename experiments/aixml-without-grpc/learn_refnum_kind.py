# -*- coding: utf-8 -*-
"""LEARN a bare refnum kind (parts/refnum-kinds.json) instead of hand-measuring it: find the
primitives that create, pass and close it in the harvested parts, compose a wire probe and a type
probe, measure both in LabVIEW over COM, harvest the control, indicator and constant parts from
LabVIEW's OWN save, and - with --write - record the guard test and the measurement.

    learn_refnum_kind.py <literal> [--write] [--out DIR] [--no-restart]

<literal> is the kind's AIXML name, ref{<literal>} (TLSNetworkConfig, TCPNetConn ...).

What it measures, each a gate - a kind is admitted only when all pass:
  1. WIRE PROBE: the creating primitive with the fewest terminals -> every pass-through primitive
     whose other inputs are all optional ... -> the closing primitive, error chain through, the
     closer's error code read. Composed with AIXML2VI_ADMIT_REFNUM, loaded (ExecState 1), RUN,
     no `Insane` line and no DWarn outside selftest.EXPECTED_DWARNS - as a 2026 AND a 2025 file.
     Only the TRANSPORT is judged; the run's error code is recorded as measured, not as a verdict.
  2. TYPE PROBE: the kind as an indicator (from the creator), a control and a constant (each into
     a closer). With no part of its own, LabVIEW CREATES them: the creator and the closer are each
     composed alone, a generated VI Server helper calls {LV.Terminal} Create Indicator, Create
     Control and Create Constant on the kind's terminal and saves, and harvest_parts.py cuts the
     parts from that save - with LabVIEW's own glyph for the kind. A part of another kind,
     retyped, kept THAT kind's glyph through a LabVIEW save (TCP's -7094 on a TLS control,
     2026-12-10). The type probe is then composed from the harvested parts and must pass gate 1.

--write copies the harvested parts into parts/, writes the wire probe and the type probe as the next
two tests/tNNN_*.xml (the wire's measured outputs in expect.json, the type probe load-only), and
sets `wire`, `type` and `evidence` in refnum-kinds.json.
Without it nothing in the repository changes. docs/aixml-backends.md, "Refnum kinds".
"""
import datetime
import html
import glob
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import selftest  # noqa: E402  (puts the composer's folder on sys.path)

COMPOSER = selftest.COMPOSER
import aixml2vi
import vi2aixml  # noqa: E402

PARTS = os.path.join(COMPOSER, "parts")
KINDS = os.path.join(PARTS, "refnum-kinds.json")
TESTS = os.path.join(HERE, "tests")
PY = sys.executable


def prim_terminals(part_path, names, terms):
    """(rid, node name, [(terminal name, RefType or None, is output)]) of one prim part, or None
    when the primitive or one of its terminals has no learned name."""
    root = ET.parse(part_path).getroot()
    rid = root.get("key").split("/")[1]
    name = names.get(rid)
    if not name:
        return None
    types = list(root.find("types"))
    heap = root.find("heap")
    tid_type = {}
    for i, e in enumerate(heap.iter("typeDesc")):
        if i < len(types):
            tid_type.setdefault(e.text, types[i])
    out = []
    for t in heap.iter("SL__arrayElement"):
        if t.get("class") != "term":
            continue
        dco = t.find("dco")
        if dco is None or dco.get("class") != "parm":
            continue
        slot = dco.findtext("parmIndex") or "out"
        tname = terms.get((rid, slot))
        if not tname:
            return None
        ty = tid_type.get(dco.findtext("typeDesc"))
        rt = ty.get("RefType") if ty is not None and ty.get("Type") == "Refnum" else None
        try:
            at = vi2aixml.aixml_type(ty) if ty is not None else None
        except Exception:
            at = None
        out.append((tname, rt, bool(int(dco.findtext("objFlags") or 0) & 1), at))
    return rid, name, out


def families(ref_type):
    """creators, pass-throughs and closers of a RefType among the harvested prim parts."""
    by_name, terms = aixml2vi.load_names()
    names = {}
    for n, r in by_name.items():
        names.setdefault(r, n)
    creators, passes, closers = [], [], []
    for p in sorted(glob.glob(os.path.join(PARTS, "prim__*.xml"))):
        got = prim_terminals(p, names, terms)
        if not got:
            continue
        ins = [t for t in got[2] if t[1] == ref_type and not t[2]]
        outs = [t for t in got[2] if t[1] == ref_type and t[2]]
        if outs and not ins:
            creators.append(got)
        elif ins and outs:
            passes.append(got)
        elif ins:
            closers.append(got)
    key = lambda g: len(g[2])
    return sorted(creators, key=key), sorted(passes, key=key), sorted(closers, key=key)


def _err_in(terms):
    return next((t[0] for t in terms if not t[2] and t[0].startswith("error in")), None)


def wire_probe(lit, ref_type, creator, passes, closer, vi_name, feed=False):
    """AIXML: creator -> pass-throughs -> closer on the kind's wire, the error chain beside it,
    the closer's error code into an indicator. Pass-throughs take nothing else: every other input
    stays unwired, so one that REQUIRES an input breaks the probe - callers pass only the ones the
    first run left executable."""
    uid = 4210
    lines = ['<VI _name="%s" description="A %s refnum on a wire, learned by learn_refnum_kind.py: %s.">'
             % (vi_name, lit, " -> ".join([creator[1]] + [p[1] for p in passes] + [closer[1]]))]
    prev_ref = prev_err = None
    feeds = 6000
    for node in [creator] + passes + [closer]:
        ins, outs = [], []
        for tname, rt, is_out, at in node[2]:
            if is_out:
                if rt == ref_type or tname == "error out":
                    outs.append("%s:%d.%s" % (tname, uid, tname))
                else:
                    outs.append("%s:" % tname)
            else:
                src = prev_ref if rt == ref_type else prev_err if tname == _err_in(node[2]) else None
                if src is None and feed and at and not at.startswith("?") and rt != ref_type \
                        and tname != _err_in(node[2]):
                    # a primitive that REQUIRES an input (DataSocket Open's URL) is broken
                    # unwired; a control of the terminal's own type, its default value, feeds it
                    lines.append('  <Control _name="%s %d" outputs="value:%d.v" type="%s" uid="%d" uid_parent="root"/>'
                                 % (html.escape(tname, quote=True), feeds, feeds, html.escape(at, quote=True), feeds))
                    src = "%d.v" % feeds
                    feeds += 1
                ins.append("%s:%s" % (tname, src or ""))
        lines.append('  <Node _name="%s" uid="%d" uid_parent="root" inputs="%s" outputs="%s"/>'
                     % (node[1], uid, ",".join(ins), ",".join(outs)))
        prev_ref = next(("%d.%s" % (uid, t[0]) for t in node[2] if t[2] and t[1] == ref_type), None)
        prev_err = "%d.error out" % uid if any(t[0] == "error out" for t in node[2]) else prev_err
        uid += 10
    if prev_err:
        lines.append('  <Node _name="Unbundle By Name" uid="%d" uid_parent="root" fields="code" inputs="input cluster:%s" '
                     'outputs="code:%d.code"/>' % (uid, prev_err, uid))
        lines.append('  <Indicator _name="code" inputs="value:%d.code" type="int32" uid="%d" uid_parent="root" value="0"/>'
                     % (uid, uid + 10))
    # a family with no error cluster at all (Occurrence) is judged by load, run and log alone
    lines.append("</VI>")
    return "\n".join(lines) + "\n"


def type_probe(lit, ref_type, creator, closer, vi_name):
    """AIXML: the kind as an indicator (the creator's output), a control and a constant (each into
    a closer of its own) - the three objects whose parts the kind needs. Every other input that
    is no error in gets a control of its own type, as the fed wire probe does."""
    out_t = next(t[0] for t in creator[2] if t[2] and t[1] == ref_type)
    in_t = next(t[0] for t in closer[2] if not t[2] and t[1] == ref_type)
    extra = []

    def feed_of(t, uid):
        if t[1] == ref_type or t[0] == _err_in_any(t[0]) or not t[3] or t[3].startswith("?"):
            return ""
        u = 6000 + len(extra)
        extra.append('  <Control _name="%s %d" outputs="value:%d.v" type="%s" uid="%d" uid_parent="root"/>'
                     % (html.escape(t[0], quote=True), u, u, html.escape(t[3], quote=True), u))
        return "%d.v" % u

    def node(uid, n, ref):
        ins = ",".join("%s:%s" % (t[0], ref if t[1] == ref_type else feed_of(t, uid)) for t in n[2] if not t[2])
        outs = ",".join("%s:" % t[0] for t in n[2] if t[2])
        return '  <Node _name="%s" uid="%d" uid_parent="root" inputs="%s" outputs="%s"/>' % (n[1], uid, ins, outs)

    outs = ",".join(("%s:4210.%s" % (t[0], t[0])) if t[0] == out_t else "%s:" % t[0] for t in creator[2] if t[2])
    ins = ",".join("%s:%s" % (t[0], feed_of(t, 4210)) for t in creator[2] if not t[2])
    body = [
        '  <Node _name="%s" uid="4210" uid_parent="root" inputs="%s" outputs="%s"/>' % (creator[1], ins, outs),
        '  <Indicator _name="%s out" inputs="value:4210.%s" type="ref{%s}" uid="4220" uid_parent="root"/>' % (lit, out_t, lit),
        '  <Control _name="%s in" outputs="value:4230.value" type="ref{%s}" uid="4230" uid_parent="root"/>' % (lit, lit),
        node(4240, closer, "4230.value"),
        '  <Constant _name="%s" outputs="value:4250.value" type="ref{%s}" uid="4250" uid_parent="root"/>' % (in_t, lit),
        node(4260, closer, "4250.value")]
    return "\n".join(['<VI _name="%s" description="A %s refnum as an indicator, a control and a constant.">' % (vi_name, lit)]
                     + body + extra + ["</VI>"]) + "\n"


def _err_in_any(name):
    return name if name.startswith("error in") else None


def compose(src, vi, env, lv_version=None):
    env = dict(env)
    parts = env.pop("PARTS", None)
    cmd = [PY, os.path.join(COMPOSER, "aixml2vi.py"), src, vi] + (["--lv-version", str(lv_version)] if lv_version else []) \
        + (["--parts", parts] if parts else [])
    r = subprocess.run(cmd, capture_output=True, text=True, stdin=subprocess.DEVNULL, env=dict(os.environ, **env))
    return r.returncode, (r.stdout + r.stderr).strip()


def measure(src, vi, env, outputs, lv_version=None):
    """{ok, state, got, unexpected DWarns, insane} of one composed probe, loaded and run."""
    before = len(selftest.dwarn_lines())
    code, log = compose(src, vi, env, lv_version)
    if code:
        return {"ok": False, "why": "compose: " + (log.splitlines()[-1] if log else "")}
    state, got, raw = selftest.lvcom(vi, "", outputs, run=bool(outputs))
    new = [l for l in selftest.dwarn_lines()[before:] if not any(e in l for e in selftest.EXPECTED_DWARNS)]
    insane = selftest.insanities(vi)
    ok = state == "1" and not new and not insane
    return {"ok": ok, "state": state, "got": got, "dwarns": new, "insane": insane,
            "why": None if ok else "ExecState %s, %d unexpected DWarn, %d insane" % (state, len(new), insane)}


def harvest(saved_vi, ref_type, into):
    """Run harvest_parts.py over LabVIEW's save into a fresh folder; the kind's control, indicator
    and constant part files found there."""
    tmp = tempfile.mkdtemp(prefix="refnum-parts-", dir=into)
    subprocess.run([PY, os.path.join(COMPOSER, "harvest_parts.py"), tmp, saved_vi],
                   capture_output=True, text=True, stdin=subprocess.DEVNULL)
    want = re.compile(r"^(const|fpdco)__stdRefNum__(ctl__|ind__)?Refnum_%s\.xml$" % re.escape(ref_type))
    return [os.path.join(tmp, f) for f in sorted(os.listdir(tmp)) if want.match(f)]


def solo_probe(node, vi_name):
    """AIXML: one primitive and nothing else, every terminal open - Nodes[] then holds it alone."""
    ins = ",".join("%s:" % t[0] for t in node[2] if not t[2])
    outs = ",".join("%s:" % t[0] for t in node[2] if t[2])
    return '<VI _name="%s" description="%s alone, for VI Server scripting.">\n' \
           '  <Node _name="%s" uid="4210" uid_parent="root" inputs="%s" outputs="%s"/>\n</VI>\n' % (vi_name, node[1], node[1], ins, outs)


def script_terminal(vi, index, methods, out, stamp):
    """Compose and run a VI Server helper: open `vi`, take Terminals[index] of its only node, call
    each {LV.Terminal} method in `methods` on it (Create Indicator / Control / Constant - LabVIEW
    builds the object with the kind's OWN glyph), save the VI in place. None, or what failed.
    Terminals[] follows the part's termList order (measured on New TLS Configuration, 2026-12-10)."""
    path = vi.replace("\\", "\\5C")
    rows = ['<VI _name="lrk_script_%s.vi" description="Create objects on one terminal of the only node of a VI, then save it.">' % stamp,
            '  <Constant _name="vi path" type="path" value="%s" outputs="value:4201.value" uid="4201" uid_parent="root"/>' % path,
            '  <Node _name="Open VI Reference" inputs="vi path:4201.value" outputs="vi reference:4210.vi reference,error out:4210.error out" uid="4210" uid_parent="root"/>',
            '  <Node _name="Property Node" fields="read+Block Diagram" type="{LV.VI}" inputs="reference:4210.vi reference,error in (no error):4210.error out" outputs="Block Diagram:4220.bd,reference out:4220.reference out,error out:4220.error out" uid="4220" uid_parent="root"/>',
            '  <Node _name="Property Node" fields="read+Nodes[]" type="{LV.Diagram}" inputs="reference:4220.bd,error in (no error):4220.error out" outputs="Nodes[]:4230.nodes,reference out:,error out:4230.error out" uid="4230" uid_parent="root"/>',
            '  <Constant _name="node index" type="int32" value="0" outputs="value:4240.value" uid="4240" uid_parent="root"/>',
            '  <Node _name="Index Array" inputs="array:4230.nodes,index:4240.value" outputs="element:4250.element" uid="4250" uid_parent="root"/>',
            '  <Node _name="Property Node" fields="read+Terminals[]" type="{LV.Node}" inputs="reference:4250.element,error in (no error):4230.error out" outputs="Terminals[]:4260.terms,reference out:,error out:4260.error out" uid="4260" uid_parent="root"/>',
            '  <Constant _name="terminal index" type="int32" value="%d" outputs="value:4270.value" uid="4270" uid_parent="root"/>' % index,
            '  <Node _name="Index Array" inputs="array:4260.terms,index:4270.value" outputs="element:4280.element" uid="4280" uid_parent="root"/>']
    err = "4260.error out"
    uid = 4290
    for m in methods:
        rows.append('  <Node _name="Invoke Node" target="%s" type="{LV.Terminal}" inputs="reference:4280.element,error in (no error):%s" '
                    'outputs="%s:,reference out:,error out:%d.error out" uid="%d" uid_parent="root"/>' % (m, err, m, uid, uid))
        err = "%d.error out" % uid
        uid += 10
    rows += ['  <Node _name="Invoke Node" target="Save.Instrument" type="{LV.VI}" inputs="reference:4220.reference out,error in (no error):%s,Path to saved file:,Save a Copy:,Without Diagram:" outputs="reference out:4500.reference out,error out:4500.error out" uid="4500" uid_parent="root"/>' % err,
             '  <Node _name="Close Reference" inputs="reference:4500.reference out,error in (no error):4500.error out" outputs="error out:4510.error out" uid="4510" uid_parent="root"/>',
             '  <Node _name="Unbundle By Name" fields="code,source" inputs="input cluster:4510.error out" outputs="code:4520.code,source:4520.source" uid="4520" uid_parent="root"/>',
             '  <Indicator _name="code" inputs="value:4520.code" type="int32" uid="4530" uid_parent="root" value="0"/>',
             '  <Indicator _name="source" inputs="value:4520.source" type="string" uid="4540" uid_parent="root" value=""/>',
             '</VI>']
    src = os.path.join(out, "lrk_script_%s_%d.xml" % (stamp, index))
    open(src, "w", encoding="utf-8").write("\n".join(rows) + "\n")
    code, log = compose(src, src[:-4] + ".vi", {})
    if code:
        return "helper did not compose: " + (log.splitlines()[-1] if log else "")
    state, got, raw = selftest.lvcom(src[:-4] + ".vi", "", ["code", "source"], run=True)
    if state != "1" or got.get("code") not in ("0", 0):
        return "helper ExecState %s, error %s %s" % (state, got.get("code"), got.get("source"))
    return None


def glyphs(part):
    return sorted({e.text for e in ET.parse(part).getroot().iter("ImageResID")})


def next_test_number():
    nums = [int(m.group(1)) for f in os.listdir(TESTS) for m in [re.match(r"t(\d+)_", f)] if m]
    return max(nums) + 1


def main(argv):
    if not argv or argv[0].startswith("-"):
        print(__doc__)
        return 2
    lit = argv[0]
    write = "--write" in argv
    # LabVIEW's COM server refuses a path with forward slashes (File not found, 0x7)
    out = os.path.normpath(argv[argv.index("--out") + 1] if "--out" in argv else tempfile.mkdtemp(prefix="learn-refnum-"))
    os.makedirs(out, exist_ok=True)
    doc = json.load(open(KINDS, encoding="utf-8"))
    kind = next((k for k in doc["kinds"] if k["literal"] == lit), None)
    if kind is None:
        print("no kind %r in %s - add its literal, refType and lvName first" % (lit, KINDS))
        return 2
    rt = kind["refType"]
    creators, passes, closers = families(rt)
    print("RefType %s: creators %s; pass-throughs %s; closers %s" % (
        rt, [c[1] for c in creators], [p[1] for p in passes], [c[1] for c in closers]))
    if not creators or not (closers or passes):
        print("NOT LEARNED: a probe needs a creating and a closing primitive with harvested parts")
        return 1
    if "--no-restart" not in argv and selftest.dwarn_events() > selftest.RESTART_AT:
        selftest.restart_labview()
    stamp = datetime.datetime.now().strftime("%H%M%S")
    admit = {"AIXML2VI_ADMIT_REFNUM": rt}
    if not closers:
        # TCP and UDP close with a pass-through: TCP Close Connection hands `connection ID out` on
        closers = [p for p in passes if {"Close", "Release"} & set(p[1].split())][:1] or passes[:1]
        passes = [p for p in passes if p not in closers]
    # a closer that carries the error chain out first: Refnum to Path and Set Occurrence close a
    # ByteStream and an Occurrence wire with no `error out`, and the probe reads the closer's code
    closers = sorted(closers, key=lambda c: not any(t[0] == "error out" for t in c[2]))
    creator, closer = creators[0], closers[0]

    # 1. the wire: every pass-through that keeps the chain executable joins it, one at a time
    chain = []
    for p in passes:
        src = os.path.join(out, "wire_try_%s_%s.xml" % (re.sub(r"\W", "", p[1]), stamp))
        open(src, "w", encoding="utf-8").write(wire_probe(lit, rt, creator, chain + [p], closer, os.path.basename(src)[:-4] + ".vi", True))
        r = measure(src, src[:-4] + ".vi", admit, [])
        print("  pass-through %-45s %s" % (p[1], "joins" if r["ok"] else "left out (%s)" % r["why"]))
        if r["ok"]:
            chain.append(p)
    test_name = "t%d_%s_refnum_kind" % (next_test_number(), re.sub(r"(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", "_", lit).lower())
    vi_name = "%s.vi" % test_name.replace("_", " ").title()
    src = os.path.join(out, "%s_%s.xml" % (test_name, stamp))
    for feed in (False, True):
        probe = wire_probe(lit, rt, creator, chain, closer, vi_name, feed)
        open(src, "w", encoding="utf-8").write(probe)
        wire = measure(src, src[:-4] + ".vi", admit, ["code"] if '_name="code"' in probe else [])
        if wire["ok"]:
            break
        print("WIRE 2026 %s: %s" % ("fed" if feed else "bare", wire["why"]))
    old = measure(src, src[:-4] + "_25.vi", admit, [], lv_version=25)
    print("WIRE 2026: %s  got %s" % ("ok" if wire["ok"] else "FAILED - " + wire["why"], wire.get("got")))
    print("WIRE 2025: %s" % ("ok" if old["ok"] else "FAILED - " + old["why"]))
    for r in (wire, old):
        for l in r.get("dwarns", [])[:6]:
            print("    " + l)
    if not (wire["ok"] and old["ok"]):
        print("NOT LEARNED: the wire did not pass")
        return 1

    # 2. the type: LabVIEW CREATES the kind's indicator, control and constant on the primitives'
    # own terminals (VI Server scripting), saves, and the parts are harvested from that save
    type_name = "t%d_%s_refnum_type" % (int(test_name[1:].split("_")[0]) + 1, test_name.split("_", 1)[1][:-len("_refnum_kind")])
    tprobe = type_probe(lit, rt, creator, closer, "%s.vi" % type_name.replace("_", " ").title())
    tsrc = os.path.join(out, "%s_%s.xml" % (type_name, stamp))
    open(tsrc, "w", encoding="utf-8").write(tprobe)
    have = [f for f in os.listdir(PARTS) if re.match(r"^(const|fpdco)__stdRefNum__(ctl__|ind__)?Refnum_%s\.xml$" % re.escape(rt), f)]
    harvested, stage = [], None
    if len(have) < 3:
        for node, is_out, methods in ((creator, True, ["Create Indicator"]),
                                      (closer, False, ["Create Control", "Create Constant"])):
            solo = os.path.join(out, "solo_%s_%s.xml" % (re.sub(r"\W", "", node[1]), stamp))
            open(solo, "w", encoding="utf-8").write(solo_probe(node, os.path.basename(solo)[:-4] + ".vi"))
            code, log = compose(solo, solo[:-4] + ".vi", admit)
            if code:
                print("NOT LEARNED: %s alone did not compose: %s" % (node[1], log.splitlines()[-1]))
                return 1
            index = next(i for i, t in enumerate(node[2]) if t[1] == rt and t[2] == is_out)
            err = script_terminal(solo[:-4] + ".vi", index, methods, out, stamp)
            print("  %s on %s terminal %d: %s" % (" + ".join(methods), node[1], index, err or "done"))
            if err:
                return 1
            harvested += harvest(solo[:-4] + ".vi", rt, out)
        donor = {g for k in doc["kinds"] if k["refType"] != rt
                 for f in glob.glob(os.path.join(PARTS, "*Refnum_%s.xml" % k["refType"])) for g in glyphs(f)}
        for f in harvested:
            mine = glyphs(f)
            # its OWN glyph is one no other kind's part carries (labels and frames are shared)
            print("  harvested %-45s glyphs %s%s" % (os.path.basename(f), mine,
                                                    "" if set(mine) - donor - {None} else "  (NO glyph of its own)"))
        if len({os.path.basename(f) for f in harvested}) < 3:
            print("NOT LEARNED: LabVIEW's saves gave %d of the 3 parts" % len(harvested))
            return 1
        stage = tempfile.mkdtemp(prefix="parts-", dir=out)
        shutil.copytree(PARTS, stage, dirs_exist_ok=True)
        for f in harvested:
            shutil.copy(f, stage)
    env = dict(admit)
    if stage:
        env["PARTS"] = stage
    typed = measure(tsrc, tsrc[:-4] + "_typed.vi", env, [])
    print("TYPE from %s parts: %s" % ("harvested" if stage else "existing", "ok" if typed["ok"] else "FAILED - " + typed["why"]))
    if not typed["ok"]:
        return 1

    print("LEARNED %s (RefType %s)" % (lit, rt))
    if not write:
        print("nothing written (--write records it); probes in %s" % out)
        return 0
    for f in harvested:
        shutil.copy(f, PARTS)
    with open(os.path.join(TESTS, test_name + ".xml"), "w", encoding="utf-8") as f:
        f.write(probe)
    with open(os.path.join(TESTS, type_name + ".xml"), "w", encoding="utf-8") as f:
        f.write(tprobe)
    expect_path = os.path.join(TESTS, "expect.json")
    expect = json.load(open(expect_path, encoding="utf-8"))
    # a probe with no error chain (Occurrence) reads nothing: it LOADS and runs, judged by the log
    expect[test_name] = {"cases": [{"inputs": "", "outputs": {"code": wire["got"]["code"]}}]} \
        if "code" in wire["got"] else {"cases": []}
    # the type probe runs nothing worth reading (an unwired creator, closers fed empty refnums):
    # no case, so selftest loads it and judges ExecState and the log - LOADS
    expect[type_name] = {"cases": []}
    with open(expect_path, "w", encoding="utf-8") as f:
        f.write(json.dumps(expect, indent=1, ensure_ascii=False) + "\n")
    kind["wire"] = test_name.split("_")[0]
    kind["type"] = type_name.split("_")[0]
    kind["evidence"] = "%s, error code %s, loaded executable as a 2026 and a 2025 file with no unexpected DWarn; " \
                       "indicator, control and constant from LabVIEW's own save (learn_refnum_kind.py, %s)" % (
                           " -> ".join([creator[1]] + [p[1] for p in chain] + [closer[1]]),
                           wire["got"].get("code"), datetime.date.today().isoformat())
    with open(KINDS, "w", encoding="utf-8") as f:
        f.write(json.dumps(doc, indent=1, ensure_ascii=False) + "\n")
    print("written: %s, %s, expect.json, %d parts, refnum-kinds.json" % (test_name, type_name, len(harvested)))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
