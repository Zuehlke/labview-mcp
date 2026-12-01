"""Give controls of a COPY of a VI a caption, the way a front-panel recipe describes it: a second
label part, partID 82, a copy of the label part placed just before it in the partsList, with its
own text and bounds. Shown: the caption part without 0x8 and the label part with 0x8 (hidden).
Hidden: the caption part with 0x8, the label as it was.
usage: python -I patch_caption.py <repo> <vi in> <vi out> <spec> [<spec> ...]
spec: `<label>=<caption text>`          shown caption, label hidden
      `<label>=<caption text>@hidden`   caption present but hidden
The caption box: at the label's top-left, 17 high, width CHAR_W per character + 3 (an estimate -
LabVIEW's own save shows what it makes of it)."""
import copy
import os
import shutil
import sys
import tempfile
import xml.etree.ElementTree as ET

repo, vi_in, vi_out, specs = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4:]
sys.path.insert(0, os.path.join(repo, "scripts", "aixml-pylabview"))
import lvheap  # noqa: E402
from vi2aixml import label_text  # noqa: E402

HIDDEN = 0x8
CHAR_W = 7

work = tempfile.mkdtemp(prefix="cappatch_")
main = lvheap.extract(vi_in, work)
root = ET.parse(main).getroot()
heap_file = os.path.join(work, root.find("FPHb/Section").get("File"))
tree = ET.parse(heap_file)
# A NEW part's uid must be unique over BOTH heaps: taken from the front-panel heap alone, the
# first attempt (2026-12-01) gave captions 20278-20282 while the diagram held a signal 20280 and a
# zPlane object 20281 - LabVIEW died on load, "Insane Diagram(3) in BDHP ... {sub}", DAbort.
bd_file = os.path.join(work, root.find("BDHb/Section").get("File"))
next_uid = max(int(e.get("uid")) for h in (tree.getroot(), ET.parse(bd_file).getroot())
               for e in h.iter() if (e.get("uid") or "").isdigit()) + 1

want = {}
for s in specs:
    label, text = s.split("=", 1)
    labelbox = text.endswith("@labelbox")
    if labelbox:
        text = text[:-len("@labelbox")]
    hidden = text.endswith("@hidden")
    want[label] = (text[:-len("@hidden")] if hidden else text, hidden, labelbox)

done = set()
for fp in tree.getroot().iter():
    if fp.get("class") != "fPDCO" or fp.find("ddo") is None:
        continue
    ddo = fp.find("ddo")
    lab_text = label_text(ddo)
    if lab_text not in want:
        continue
    text, hidden, labelbox = want[lab_text]
    parts = ddo.find("partsList")
    lab = next(p for p in parts if p.findtext("partID") == "16")
    cap = copy.deepcopy(lab)
    cap.set("uid", str(next_uid))
    next_uid += 1
    cap.find("partID").text = "82"
    cap.find("textRec/text").text = '"%s"' % text
    top, left, _, _ = lvheap.parse_bounds(lab.findtext("bounds"))
    if not labelbox:
        cap.find("bounds").text = lvheap.fmt_bounds((top, left, top + 17, left + 3 + CHAR_W * len(text)))
    lflags = int(lab.findtext("objFlags") or 0)
    if hidden:
        cap.find("objFlags").text = str(lflags | HIDDEN)
    else:
        cap.find("objFlags").text = str(lflags & ~HIDDEN)
        lab.find("objFlags").text = str(lflags | HIDDEN)
    parts.insert(list(parts).index(lab), cap)
    parts.set("elements", str(len(list(parts))))
    done.add(lab_text)
    print("%s: caption %r %s, uid %s, bounds %s" % (lab_text, text, "hidden" if hidden else "shown",
                                                   cap.get("uid"), cap.findtext("bounds")))

missing = set(want) - done
if missing:
    sys.exit("not found: %s" % sorted(missing))
tree.write(heap_file, encoding="utf-8", xml_declaration=True)
tmp_vi = os.path.join(work, os.path.basename(vi_out))
lvheap.rebuild(main, tmp_vi)
shutil.copyfile(tmp_vi, vi_out)
print("written", vi_out)
