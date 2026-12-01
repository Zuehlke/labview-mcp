"""Set a connector-pane terminal's Required/Recommended/Optional in a COPY of a VI, in any of the
three places that carry it, separately - to measure which one LabVIEW reads and which its save keeps.
usage: python -I patch_pane.py <repo> <vi in> <vi out> <spec> [<spec> ...]
spec: `<label>=<required|recommended|optional>[@<places>]`, places a comma list of
      wrapper (fPDCO objFlags: 0x80 required, 0x200 recommended),
      conp (slot Flags of the Function type CONP names: 0x1000 required, 0x0800 recommended),
      cpc2 (the same on the Function type CPC2 names); default all three."""
import importlib.util
import os
import re
import shutil
import sys
import tempfile

repo, vi_in, vi_out, specs = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4:]
sys.path.insert(0, os.path.join(repo, "scripts", "aixml-pylabview"))
import lvheap  # noqa: E402

spec = importlib.util.spec_from_file_location("conpane", os.path.join(repo, "scripts", "pylv-conpane.py"))
conpane = importlib.util.module_from_spec(spec)
spec.loader.exec_module(conpane)

WRAP = {"required": 0x80, "recommended": 0x200, "optional": 0}
SLOT = {"required": 0x1000, "recommended": 0x0800, "optional": 0}

work = tempfile.mkdtemp(prefix="panepatch_")
main = lvheap.extract(vi_in, work)
main_text = open(main, encoding="utf-8").read()
fp_path = os.path.join(work, re.search(r'<FPHb>.*?File="([^"]+)"', main_text, re.S).group(1))
fp_text = open(fp_path, encoding="utf-8").read()
_, cons, _ = conpane.read_conpane(fp_text)
names = conpane.read_dco_names(fp_text)
by_label = {names[uid]: (idx, uid) for idx, uid in cons.items()}


def flat_of(block):
    m = re.search(r"<%s>.*?<TypeDesc TypeID=\"(\d+)\"" % block, main_text, re.S)
    top = re.search(r'<TypeDesc Index="%s" FlatTypeID="(\d+)" />' % m.group(1), main_text)
    return int(top.group(1))


def set_slot(text, flat_id, idx, need):
    """Rewrite slot idx's Flags of flat Function type flat_id; every other bit kept."""
    start, _, _, _ = conpane.locate_flat_function(text, flat_id)
    func = conpane.FUNC_OPEN_RE.search(text, start)
    pos = func.end()
    for _ in range(idx):
        pos = conpane.CHILD_RE.match(text, pos).end()
    child = conpane.CHILD_RE.match(text, pos)
    old = int(child.group("flags"), 0)
    new = (old & ~0x1800) | SLOT[need]
    a, b = child.span("flags")
    print("  slot %d of flat %d: %s -> %s" % (idx, flat_id, hex(old), hex(new)))
    return text[:a] + "0x%04X" % new + text[b:]


for s in specs:
    key, _, places = s.partition("@")
    label, need = key.split("=")
    places = places.split(",") if places else ["wrapper", "conp", "cpc2"]
    idx, uid = by_label[label]
    print("%s (conIdx %d) -> %s in %s" % (label, idx, need, places))
    if "wrapper" in places:
        m = re.search(r'(<SL__arrayElement class="fPDCO" uid="%d">\s*<objFlags>)(\d+)(</objFlags>)' % uid, fp_text)
        old = int(m.group(2))
        new = (old & ~0x280) | WRAP[need]
        print("  wrapper objFlags: %s -> %s" % (hex(old), hex(new)))
        fp_text = fp_text[:m.start(2)] + str(new) + fp_text[m.end(2):]
    for block in ("conp", "cpc2"):
        if block in places:
            main_text = set_slot(main_text, flat_of(block.upper()), idx, need)

open(fp_path, "w", encoding="utf-8", newline="").write(fp_text)
open(main, "w", encoding="utf-8", newline="").write(main_text)
tmp_vi = os.path.join(work, os.path.basename(vi_out))
lvheap.rebuild(main, tmp_vi)
shutil.copyfile(tmp_vi, vi_out)
print("written", vi_out)
