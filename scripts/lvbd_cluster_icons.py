"""Every expanded CLUSTER CONSTANT of a block-diagram heap viewed as an icon (View Cluster as Icon),
as the composer writes one since 2026-12-08 (aixml2vi.Composer._cluster_icon_look) - for a VI
generated before that day, or by hand, which the layout's file route meets (the user's review of
2026-12-08: the ATM AF main VI's `Display` constant stayed a full cluster after the layout).

    lvbd_cluster_icons.py <x_BDHb.xml> [--check]

Prints `clusters as icons N`. An error cluster (status, code, source) gets NI's brown icon. A
constant already viewed as an icon, a typedef instance and a cluster nested in another constant
are left as they are. The heap is patched as TEXT, line by line, like lvbd_layout_write.py does:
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
        self.tidy_icons = 0

    def apply(self, ddo, error):
        if error:
            self.C._error_constant_look(self, ddo)
        else:
            self.C._cluster_icon_look(self, ddo)

    def _cluster_icon_look(self, ddo, frame_color=None):
        self.C._cluster_icon_look(self, ddo, frame_color)


def main(argv):
    path = argv[1]
    check = "--check" in argv
    text = open(path, encoding="utf-8", newline="").read()
    root, lines_of = _parse(text)
    targets = []
    for dco in root.iter():
        if dco.get("class") != "bDConstDCO":
            continue
        ddo = dco.find("ddo")
        if ddo is None or ddo.get("class") != "stdClust":
            continue
        if int(ddo.findtext("objFlags") or "0") & ICON:
            continue
        targets.append(ddo)
    if not targets:
        print("clusters as icons 0")
        return 0
    look = _Look()
    rows = text.split("\n")
    for ddo in targets:
        before = {id(e): e.text for e in ddo.iter() if not len(e)}
        look.apply(ddo, _field_labels(ddo) == ERROR_FIELDS)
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
    if not check:
        open(path, "w", encoding="utf-8", newline="").write("\n".join(rows))
    print("clusters as icons %d" % len(targets))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
