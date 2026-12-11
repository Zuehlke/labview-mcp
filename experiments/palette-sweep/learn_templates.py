# -*- coding: utf-8 -*-
"""LEARN node TEMPLATES (parts/tnode__*) for nodes NI's code uses that are no `prim` - Format Into
File, Start Asynchronous Call, Register Event Callback ... - from LabVIEW itself.

    python -I learn_templates.py <out-dir> "<node name>" [...] [--write]

harvest_templates.py --corpus cuts a template where an NI example WIRES the node: it joins each
heap terminal to the AIXML terminal sharing its net, and names an unwired one only by elimination.
Format Into File in NI's only example has two inputs unwired, so it never came out. Here LabVIEW
makes a fully wired instance:
  1. a donor VI with one Add; {LV.Node} Replace with PaletteString = the node's name (or Style =
     its primResID from labview.rsc, DNm#) turns it into the node and saves (learn_primitives);
  2. a generated helper walks the node's Terminals[] and, by {LV.Terminal} `Is Source?`, calls
     Create Indicator on an output and Create Control on an input, then saves;
  3. the reader exports that VI and harvest_templates.py --probe cuts the template by the join.
--write copies the new tnode parts into parts/. Verify with a composed probe (see the doc).

--panel does steps 1 and 2 for a PRIMITIVE whose terminal type has no panel part (an extended
complex, an IrDA or Bluetooth refnum, a network-stream endpoint): harvest_parts.py cuts the
controls and indicators LabVIEW created, and --write copies only part files parts/ lacks - an
existing part is never replaced (2026-12-10).
"""
import glob
import os
import shutil
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
COMPOSER = os.path.join(REPO, "scripts", "aixml-pylabview")
SELFTEST = os.path.join(REPO, "experiments", "aixml-without-grpc")
sys.path[:0] = [COMPOSER, SELFTEST, HERE]
import learn_primitives as lp  # noqa: E402
import selftest  # noqa: E402

WIRE_ALL = """<VI _name="lt_wire_all.vi" description="Create a control on every input and an indicator on every output of the only node of a VI, then save it.">
  <Constant _name="vi path" type="path" value="{path}" outputs="value:4201.value" uid="4201" uid_parent="root"/>
  <Node _name="Open VI Reference" inputs="vi path:4201.value" outputs="vi reference:4210.ref,error out:4210.err" uid="4210" uid_parent="root"/>
  <Node _name="Property Node" fields="read+Block Diagram" type="{{LV.VI}}" inputs="reference:4210.ref,error in (no error):4210.err" outputs="Block Diagram:4220.bd,reference out:4220.vi,error out:4220.err" uid="4220" uid_parent="root"/>
  <Node _name="Property Node" fields="read+Nodes[]" type="{{LV.Diagram}}" inputs="reference:4220.bd,error in (no error):4220.err" outputs="Nodes[]:4230.nodes,reference out:,error out:4230.err" uid="4230" uid_parent="root"/>
  <Constant _name="first" type="int32" value="0" outputs="value:4240.v" uid="4240" uid_parent="root"/>
  <Node _name="Index Array" inputs="array:4230.nodes,index:4240.v" outputs="element:4250.node" uid="4250" uid_parent="root"/>
  <Node _name="Property Node" fields="read+Terminals[]" type="{{LV.Node}}" inputs="reference:4250.node,error in (no error):4230.err" outputs="Terminals[]:4260.terms,reference out:,error out:4260.err" uid="4260" uid_parent="root"/>
  <Structure _name="For Loop" count="" maxin="" maxout="" uid="4300" uid_parent="root" label="One terminal per iteration">
    <Tunnel _id="In1" inputs="value:4260.terms" mode="index" outputs="value:4301.t" uid="4301" uid_parent="4300"/>
    <ShiftReg uid="4305" uid_parent="4300">
      <Left inputs="value:4260.err" outputs="value:4306.e" uid="4306" uid_parent="4305"/>
      <Right inputs="value:4400.e" outputs="value:4307.e" uid="4307" uid_parent="4305"/>
    </ShiftReg>
    <Node _name="Property Node" fields="read+Is Source?" type="{{LV.Terminal}}" inputs="reference:4301.t,error in (no error):4306.e" outputs="Is Source?:4310.src,reference out:,error out:4310.err" uid="4310" uid_parent="4300"/>
    <Structure _name="Case Structure" selectin="4310.src" uid="4320" uid_parent="4300">
      <Tunnel _id="In1" inputs="value:4301.t" uid="4321" uid_parent="4320"/>
      <Tunnel _id="In2" inputs="value:4310.err" uid="4322" uid_parent="4320"/>
      <CaseFrame selector="True" selectout="" uid="4330" uid_parent="4320">
        <Tunnel _id="In1" outputs="value:4331.t" uid="4331" uid_parent="4330"/>
        <Tunnel _id="In2" outputs="value:4332.e" uid="4332" uid_parent="4330"/>
        <Node _name="Invoke Node" target="Create Indicator" type="{{LV.Terminal}}" inputs="reference:4331.t,error in (no error):4332.e" outputs="Create Indicator:,reference out:,error out:4333.e" uid="4333" uid_parent="4330"/>
        <Tunnel _id="Out1" inputs="value:4333.e" uid="4334" uid_parent="4330"/>
      </CaseFrame>
      <CaseFrame selector="False" selectout="" uid="4340" uid_parent="4320">
        <Tunnel _id="In1" outputs="value:4341.t" uid="4341" uid_parent="4340"/>
        <Tunnel _id="In2" outputs="value:4342.e" uid="4342" uid_parent="4340"/>
        <Node _name="Invoke Node" target="Create Control" type="{{LV.Terminal}}" inputs="reference:4341.t,error in (no error):4342.e" outputs="Create Control:,reference out:,error out:4343.e" uid="4343" uid_parent="4340"/>
        <Tunnel _id="Out1" inputs="value:4343.e" uid="4344" uid_parent="4340"/>
      </CaseFrame>
      <Tunnel _id="Out1" outputs="value:4400.e" uid="4400" uid_parent="4320"/>
    </Structure>
  </Structure>
  <Node _name="Invoke Node" target="Save.Instrument" type="{{LV.VI}}" inputs="reference:4220.vi,error in (no error):4307.e,Path to saved file:,Save a Copy:,Without Diagram:" outputs="reference out:4500.vi,error out:4500.err" uid="4500" uid_parent="root"/>
  <Node _name="Close Reference" inputs="reference:4500.vi,error in (no error):4500.err" outputs="error out:4510.err" uid="4510" uid_parent="root"/>
  <Node _name="Unbundle By Name" fields="code,source" inputs="input cluster:4510.err" outputs="code:4520.code,source:4520.source" uid="4520" uid_parent="root"/>
  <Indicator _name="code" inputs="value:4520.code" type="int32" uid="4530" uid_parent="root" value="0"/>
  <Indicator _name="source" inputs="value:4520.source" type="string" uid="4540" uid_parent="root" value=""/>
</VI>
"""


def wire_all(vi, out):
    src = os.path.join(out, "lt_wire_all_%s.xml" % os.path.basename(vi)[:-3].replace(" ", "_"))
    open(src, "w", encoding="utf-8").write(WIRE_ALL.format(path=vi.replace("\\", "\\5C")))
    code, log = lp.compose(src, src[:-4] + ".vi")
    if code:
        return "helper did not compose: " + log.splitlines()[-1]
    state, got, _ = selftest.lvcom(src[:-4] + ".vi", "", ["code", "source"], run=True)
    if state != "1" or got.get("code") not in ("0", 0):
        return "helper ExecState %s, error %s %s" % (state, got.get("code"), got.get("source"))
    return None


def main(argv):
    out = os.path.normpath(argv[0])
    names = [a for a in argv[1:] if not a.startswith("--")]
    os.makedirs(out, exist_ok=True)
    table = lp.dnm(out)
    inv = {}
    for r, v in sorted(table.items()):
        if v:
            inv.setdefault(v[0], r)
    parts_out = os.path.join(out, "tparts")
    os.makedirs(parts_out, exist_ok=True)
    for name in names:
        rid = inv.get(name)
        if rid is None:
            print("%-40s no primResID in labview.rsc" % name)
            continue
        vis, codes = lp.replace_batch([rid], table, out, "t%d" % rid)
        if codes.get(rid) == 1054:
            vis, codes = lp.replace_batch([rid], table, out, "t%ds" % rid, by_style=True)
        if codes.get(rid) != 0:
            print("%-40s Replace error %s" % (name, codes.get(rid)))
            continue
        why = wire_all(vis[rid], out)
        if why:
            print("%-40s %s" % (name, why))
            continue
        if "--panel" in argv:
            pp = os.path.join(out, "pparts", str(rid))
            shutil.rmtree(pp, ignore_errors=True)
            os.makedirs(pp)
            subprocess.run([sys.executable, os.path.join(COMPOSER, "harvest_parts.py"), pp, vis[rid]],
                           capture_output=True, text=True, stdin=subprocess.DEVNULL)
            have = set(os.listdir(os.path.join(COMPOSER, "parts")))
            fresh = sorted(f for f in os.listdir(pp) if f.endswith(".xml") and f not in have
                           and not f.startswith("prim__"))
            print("%-40s new parts: %s" % (name, ", ".join(fresh) or "none"))
            if "--write" in argv:
                for f in fresh:
                    shutil.copy(os.path.join(pp, f), os.path.join(COMPOSER, "parts"))
            continue
        ax = vis[rid][:-3] + "aixml.xml"
        subprocess.run([sys.executable, os.path.join(COMPOSER, "vi2aixml.py"), vis[rid], ax],
                       capture_output=True, text=True, stdin=subprocess.DEVNULL)
        r = subprocess.run([sys.executable, os.path.join(SELFTEST, "harvest_templates.py"), parts_out,
                            "--probe", ax, vis[rid], "--names", name],
                           capture_output=True, text=True, stdin=subprocess.DEVNULL)
        got = [l for l in r.stdout.splitlines() if l.startswith("tnode/")]
        print("%-40s %s" % (name, ", ".join(got) or "no template: " + (r.stderr.strip().splitlines() or [""])[-1]))
    if "--write" in argv and "--panel" not in argv:
        new = glob.glob(os.path.join(parts_out, "tnode__*.xml"))
        for f in new:
            shutil.copy(f, os.path.join(COMPOSER, "parts"))
        print("copied %d template(s) into parts/" % len(new))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
