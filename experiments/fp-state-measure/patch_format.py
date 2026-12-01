"""Write a numeric's display format string (its numLabel part's <format>) into a COPY of a VI, by
control label; a typedef instance's format is the one on its BODY's numLabel.
usage: python -I patch_format.py <repo> <vi in> <vi out> <label>=<format> [...]"""
import os
import shutil
import sys
import tempfile
import xml.etree.ElementTree as ET

repo, vi_in, vi_out, specs = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4:]
sys.path.insert(0, os.path.join(repo, "scripts", "aixml-pylabview"))
import lvheap  # noqa: E402
from vi2aixml import label_text  # noqa: E402

work = tempfile.mkdtemp(prefix="fmtpatch_")
main = lvheap.extract(vi_in, work)
root = ET.parse(main).getroot()
heap_file = os.path.join(work, root.find("FPHb/Section").get("File"))
tree = ET.parse(heap_file)
want = dict(s.split("=", 1) for s in specs)
done = set()
for fp in tree.getroot().iter():
    if fp.get("class") != "fPDCO" or fp.find("ddo") is None:
        continue
    ddo = fp.find("ddo")
    lab = label_text(ddo)
    if lab not in want:
        continue
    owner = ddo
    if ddo.get("class") == "typeDef":
        owner = next(p for p in ddo.find("partsList") if p.get("class") not in ("label", "annex", None))
    nl = next(p for p in owner.find("partsList") if p.get("class") == "numLabel")
    f = nl.find("format")
    old = f.text
    f.text = '"%s"' % want[lab]
    done.add(lab)
    print("%s: %s -> %s" % (lab, old, f.text))
missing = set(want) - done
if missing:
    sys.exit("not found: %s" % sorted(missing))
tree.write(heap_file, encoding="utf-8", xml_declaration=True)
tmp_vi = os.path.join(work, os.path.basename(vi_out))
lvheap.rebuild(main, tmp_vi)
shutil.copyfile(tmp_vi, vi_out)
print("written", vi_out)
