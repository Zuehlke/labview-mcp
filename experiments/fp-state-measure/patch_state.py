"""Write Visible/Disabled bits into a COPY of a VI, by control label, through pylabview.
usage: python -I patch_state.py <repo> <vi in> <vi out> <spec> [<spec> ...]
spec: `<label>=<hex bits>`          ORs the bits into the control's ddo objFlags
      `<label>@body=<hex bits>`     for a typedef holder (typeDef): into the body control inside it
The objFlags field is created as the record's FIRST child when the record has none. The VI must be
source only (no VICD) - a composed VI is."""
import os
import shutil
import sys
import tempfile
import xml.etree.ElementTree as ET

repo, vi_in, vi_out, specs = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4:]
sys.path.insert(0, os.path.join(repo, "scripts", "aixml-pylabview"))
import lvheap  # noqa: E402
from vi2aixml import label_text  # noqa: E402



def body_of(holder):
    """The body of a typedef holder (as scan_control_flags.body_of): the element of the holder's
    own partsList that is neither its label nor its annex - a DBL typedef's stdNum, partID 8010."""
    parts = holder.find("partsList")
    for el in (parts if parts is not None else []):
        if el.get("class") not in ("label", "annex", None):
            return el
    return None


work = tempfile.mkdtemp(prefix="statepatch_")
main = lvheap.extract(vi_in, work)
root = ET.parse(main).getroot()
heap_file = os.path.join(work, root.find("FPHb/Section").get("File"))
heap_tree = ET.parse(heap_file)

want = {}
for s in specs:
    key, bits = s.split("=", 1)
    label, _, target = key.partition("@")
    want[(label, target or "ddo")] = int(bits, 16)

done = set()
for fp in heap_tree.getroot().iter():
    if fp.get("class") != "fPDCO" or fp.find("ddo") is None:
        continue
    ddo = fp.find("ddo")
    lab = label_text(ddo)
    for (label, target), bits in want.items():
        if label != lab:
            continue
        rec = ddo if target == "ddo" else body_of(ddo)
        if rec is None:
            sys.exit("no %s in %r" % (target, label))
        f = rec.find("objFlags")
        if f is None:
            f = ET.Element("objFlags")
            rec.insert(0, f)
        f.text = str(int(f.text or 0) | bits)
        done.add((label, target))
        print("%s@%s objFlags -> %s" % (label, target, hex(int(f.text))))

missing = set(want) - done
if missing:
    sys.exit("not found: %s" % sorted(missing))
heap_tree.write(heap_file, encoding="utf-8", xml_declaration=True)
tmp_vi = os.path.join(work, os.path.basename(vi_out))
lvheap.rebuild(main, tmp_vi)
shutil.copyfile(tmp_vi, vi_out)
print("written", vi_out)
