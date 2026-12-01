"""Write the front panel window into a COPY of a VI: the panel root's origin (pylabview writes it
(left, top)), pBounds and the top-level pane's bounds as (0, 0, height, width), and optionally the
pane's scroll-bar bits.
usage: python -I patch_window.py <repo> <vi in> <vi out> <left> <top> <width> <height> [noscroll]
width/height are the panel area INCLUDING scroll bars when they are shown."""
import os
import shutil
import sys
import tempfile
import xml.etree.ElementTree as ET

repo, vi_in, vi_out = sys.argv[1:4]
left, top, width, height = (int(x) for x in sys.argv[4:8])
noscroll = len(sys.argv) > 8 and sys.argv[8] == "noscroll"
sys.path.insert(0, os.path.join(repo, "scripts", "aixml-pylabview"))
import lvheap  # noqa: E402

SCROLL_HIDDEN = 0xC   # paneFlags 0x40d51 shown, 0x40d5d hidden in NI's examples (VI Server Show Scroll Bars)

work = tempfile.mkdtemp(prefix="winpatch_")
main = lvheap.extract(vi_in, work)
root = ET.parse(main).getroot()
heap_file = os.path.join(work, root.find("FPHb/Section").get("File"))
tree = ET.parse(heap_file)
r = tree.getroot()
pane = r.find("root/paneHierarchy")
print("before: origin %s pBounds %s pane %s paneFlags %s" % (r.findtext("origin"), r.findtext("pBounds"),
                                                             pane.findtext("bounds"), hex(int(pane.findtext("paneFlags")))))
r.find("origin").text = "(%d, %d)" % (left, top)
rect = "(0, 0, %d, %d)" % (height, width)
r.find("pBounds").text = rect
pane.find("bounds").text = rect
if noscroll:
    pf = pane.find("paneFlags")
    pf.text = str(int(pf.text) | SCROLL_HIDDEN)
# The pane's own parts, laid out as NI's saved VIs have them (Simple Error Handler.vi shown, Three
# Button Dialog CORE.vi hidden): content 28 = the panel minus the scroll bars that show; vertical bar
# 39 right of it, horizontal 38 below, corner 44; hidden bars carry 0x8. LabVIEW takes a panel WITHOUT
# scroll bars from part 28 as it stands - patching only pBounds left the old size (2026-12-01).
SB = 17
w, h = (width, height) if noscroll else (width - SB, height - SB)
layout = {"28": (0, 0, h, w), "39": (0, w, h, w + SB), "38": (h, 0, h + SB, w), "44": (h, w, h + SB, w + SB)}
for p in pane.find("partsList"):
    pid = p.findtext("partID")
    if pid in layout:
        p.find("bounds").text = lvheap.fmt_bounds(layout[pid])
        if pid != "28":
            of = p.find("objFlags")
            of.text = str((int(of.text) | 0x8) if noscroll else (int(of.text) & ~0x8))
print("after:  origin %s pBounds %s pane %s paneFlags %s" % (r.findtext("origin"), r.findtext("pBounds"),
                                                             pane.findtext("bounds"), hex(int(pane.findtext("paneFlags")))))
tree.write(heap_file, encoding="utf-8", xml_declaration=True)
tmp_vi = os.path.join(work, os.path.basename(vi_out))
lvheap.rebuild(main, tmp_vi)
shutil.copyfile(tmp_vi, vi_out)
print("written", vi_out)
