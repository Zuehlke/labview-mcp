"""Every expanded CLUSTER CONSTANT of a block-diagram heap viewed as an icon (View Cluster as Icon),
as the composer writes one since 2026-12-08 (aixml2vi.Composer._cluster_icon_look) - for a VI
generated before that day, or by hand, which the layout's file route meets (the user's review of
2026-12-08: the ATM AF main VI's `Display` constant stayed a full cluster after the layout).

    lvbd_cluster_icons.py <x_BDHb.xml> [--check]

Prints `clusters as icons N`. An error cluster (status, code, source) gets NI's brown icon. A
constant already viewed as an icon and a cluster nested in another constant are left as they are.
A typedef instance with a hidden label becomes an icon too (2026-12-17; an expanded one was left as
it was until then). It, and one already viewed as an icon, gets LabVIEW's box for one, 38 x 38 px - the .ctl's 32 px icon and its frame (11 of 11 in 485 of LabVIEW's own VIs,
2026-12-16): {LV.Constant} Replace keeps the view and leaves the frame of the open cluster, so
PCTests3's `Start State` stood as an icon in the corner of a 74 x 46 px box. The heap is patched as TEXT, line by line, like lvbd_layout_write.py does:
written back through ElementTree a CDATA string came out escaped."""
import os
import re
import sys
import xml.etree.ElementTree as ET
from xml.parsers import expat

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "aixml-pylabview"))

ICON = 0x10000000
ERROR_FIELDS = ["status", "code", "source"]


def _parse(text):
    stack, roots, lines_of = [], [], {}

    def start(tag, attrs):
        e = ET.Element(tag, attrs) if not stack else ET.SubElement(stack[-1], tag, attrs)
        e.text = ""
        lines_of[id(e)] = parser.CurrentLineNumber
        if not stack:
            roots.append(e)
        stack.append(e)

    def data(chars):
        if stack and not len(stack[-1]):
            stack[-1].text += chars

    parser = expat.ParserCreate()
    parser.StartElementHandler = start
    parser.EndElementHandler = lambda tag: stack.pop()
    parser.CharacterDataHandler = data
    parser.Parse(text.encode("utf-8"), True)
    return roots[0], lines_of


def _field_labels(ddo):
    """The labels of the cluster's own fields, in order: the objects of its ddoList."""
    objs = ddo.find("ddoList")
    labels = []
    for obj in (list(objs) if objs is not None else []):
        text = None
        parts = obj.find("partsList")
        for part in (list(parts) if parts is not None else []):
            if part.findtext("partID") == "16":
                text = (part.findtext("textRec/text") or "").strip('"')
        labels.append(text)
    return labels


class _Look:
    """The composer's two methods, with the state they touch."""

    def __init__(self):
        import aixml2vi
        self.C = aixml2vi.Composer
        self.ICON_PANE_PARTS = self.C.ICON_PANE_PARTS
        self.TYPEDEF_ICON_PANE_PARTS = self.C.TYPEDEF_ICON_PANE_PARTS
        self.tidy_icons = 0

    def apply(self, ddo, error):
        if error:
            self.C._error_constant_look(self, ddo)
        else:
            self.C._cluster_icon_look(self, ddo)

    def _cluster_icon_look(self, ddo, frame_color=None, typedef=False):
        self.C._cluster_icon_look(self, ddo, frame_color, typedef)


TYPEDEF_ICON = 38


def _typedef_icon_box(holder, look):
    """A typedef cluster constant viewed as an icon, in its 38 x 38 box; True when it changed. Only
    where the label is hidden and the body stands at the holder's corner, as Replace leaves it."""
    parts = list(holder.find("partsList")) if holder.find("partsList") is not None else []
    body = next((p for p in parts if p.get("class") == "stdClust"), None)
    label = next((p for p in parts if p.get("class") == "label" and p.findtext("partID") == "16"), None)
    if body is None:
        return False
    if label is None or not int(label.findtext("objFlags") or "0") & 8:
        return False
    if not (body.findtext("bounds") or "").replace(" ", "").startswith("(0,0,"):
        return False
    if not int(body.findtext("objFlags") or "0") & ICON:
        look._cluster_icon_look(body, typedef=True)
        t, l = [int(v) for v in holder.findtext("bounds").strip("()").split(",")][:2]
        holder.find("bounds").text = "(%d, %d, %d, %d)" % (t, l, t + TYPEDEF_ICON, l + TYPEDEF_ICON)
        return True
    n = TYPEDEF_ICON
    frame, inside = "(0, 0, %d, %d)" % (n, n), "(3, 3, %d, %d)" % (n - 3, n - 3)
    t, l = [int(v) for v in holder.findtext("bounds").strip("()").split(",")][:2]
    wanted = [(holder.find("bounds"), "(%d, %d, %d, %d)" % (t, l, t + n, l + n)), (body.find("bounds"), frame),
              (body.find("paneHierarchy/bounds"), inside)]
    for part in body.find("partsList"):
        pid = part.findtext("partID")
        if pid in ("9", "28"):
            wanted.append((part.find("bounds"), frame if pid == "9" else inside))
    changed = False
    for e, text in wanted:
        if e is not None and e.text != text:
            e.text, changed = text, True
    return changed


def main(argv):
    path = argv[1]
    check = "--check" in argv
    text = open(path, encoding="utf-8", newline="").read()
    root, lines_of = _parse(text)
    targets, typedefs = [], []
    for dco in root.iter():
        if dco.get("class") != "bDConstDCO":
            continue
        ddo = dco.find("ddo")
        if ddo is not None and ddo.get("class") == "typeDef":
            typedefs.append(ddo)
        if ddo is None or ddo.get("class") != "stdClust":
            continue
        if int(ddo.findtext("objFlags") or "0") & ICON:
            continue
        targets.append(ddo)
    look = _Look()
    rows = text.split("\n")
    done = 0
    for ddo in targets + typedefs:
        before = {id(e): e.text for e in ddo.iter() if not len(e)}
        if ddo.get("class") == "typeDef":
            if not _typedef_icon_box(ddo, look):
                continue
        else:
            look.apply(ddo, _field_labels(ddo) == ERROR_FIELDS)
        done += 1
        for e in ddo.iter():
            if len(e) or before.get(id(e)) == e.text:
                continue
            k = lines_of[id(e)] - 1
            pattern = re.compile(r"(<%s>)[^<]*(</%s>)" % (re.escape(e.tag), re.escape(e.tag)))
            if not pattern.search(rows[k]):
                print("clusters as icons 0")
                sys.stderr.write("line %d does not hold <%s>%s" % (k + 1, e.tag, os.linesep))
                return 3
            rows[k] = pattern.sub(lambda m: m.group(1) + e.text + m.group(2), rows[k], count=1)
    if done and not check:
        open(path, "w", encoding="utf-8", newline="").write("\n".join(rows))
    print("clusters as icons %d" % done)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
