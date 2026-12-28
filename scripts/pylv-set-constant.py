"""Set ONE labelled block diagram constant in an EXTRACTED bundle (pylabview readRSRC -x), in
place, as LabVIEW's VI Server `Value` write stores it - with no LabVIEW.

    python -I pylv-set-constant.py <main.xml> <label:the label | uid:its uid> <aixml type> <value file>

The value file holds the new value as the AIXML literal (UTF-8, so no shell touches it): a number,
true/false, a string, an enum INDEX, or `[...]` for an array or cluster - the literal the composer
writes from, so the bytes are the composer's (`const_value`: big-endian flattened data, one extra
zero byte when it is all zero).

What LabVIEW changes on such a write, measured 2026-12-05 on a probe of seven constants (int32,
double, bool, string, enum, string array, cluster) by a diff of the VI before and after
lvai_set_constant's VI Server route: the constant's `ConstValue`, and display caches only - the box
grown to the new text, a boolean's image index, an enum's shown item. LabVIEW draws a constant
from its data (a composed enum with no shown-item index is drawn with its value), so this script
writes the value and refits the box the way the composer sizes a new constant
(`--refit` off: value only).

Prints `constant set` and the old and new ConstValue; exit 2 when the label or uid names no
constant or more than one.
"""
import os
import sys
import xml.etree.ElementTree as ET

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "aixml-pylabview"))
import aixml2vi  # noqa: E402
import lvheap  # noqa: E402


def constants(root):
    """Every bDConstDCO of the diagram heap, at any depth, with its ddo."""
    for dco in root.iter("dco"):
        if dco.get("class") == "bDConstDCO" and dco.find("ddo") is not None:
            yield dco, dco.find("ddo")


def main(argv):
    args = [a for a in argv[1:] if not a.startswith("--")]
    refit = "--no-refit" not in argv
    main_xml, label, aixml_type, value_file = args
    with open(value_file, encoding="utf-8") as f:
        value = f.read()
    bundle = os.path.dirname(os.path.abspath(main_xml))
    base = os.path.splitext(os.path.basename(main_xml))[0]
    heap = os.path.join(bundle, base + "_BDHb.xml")
    tree = ET.parse(heap)
    kind, _, name = label.partition(":")
    if kind == "uid":        # the export's uid of a constant is its ddo's
        hits = [(dco, ddo) for dco, ddo in constants(tree.getroot()) if ddo.get("uid") == name]
        label = aixml2vi.vi_label(hits[0][1]) if hits else ""
    else:
        label = name
        hits = [(dco, ddo) for dco, ddo in constants(tree.getroot()) if aixml2vi.vi_label(ddo) == label]
    if len(hits) != 1:
        print("CANNOT SET: %d constants have the %s %r" % (len(hits), kind, name), file=sys.stderr)
        return 2
    dco, ddo = hits[0]
    t = aixml2vi.type_tree(aixml_type, label=label or None, constant=True)
    if aixml_type.strip() == "string":
        # the caller's characters as they stand: AIXML's \XX escapes are not undone in a plain string
        value = aixml2vi.Verbatim(value)
    try:
        new = aixml2vi.const_value(t, value)
    except Exception as e:  # noqa: BLE001 - one line for the server, exit 2
        print("CANNOT SET: %s" % e, file=sys.stderr)
        return 2
    cv = dco.find("ConstValue")
    if cv is None:
        print("CANNOT SET: the constant carries no ConstValue", file=sys.stderr)
        return 2
    old = cv.text
    cv.text = new
    if refit:
        refit_box(ddo, label, t, value)
    tree.write(heap, encoding="utf-8", xml_declaration=True)
    print("constant set")
    print("ConstValue %s -> %s" % (old, new))
    return 0


def refit_box(ddo, label, t, value):
    """A scalar numeric or string constant's box sized to the new text, as the composer sizes a
    new one; the label is shown for the fit and hidden again (the composer's tidy), and the box
    keeps its visible left edge."""
    if ddo.get("class") not in aixml2vi.Composer.FIT_PARTS:
        return
    composer = aixml2vi.Composer.__new__(aixml2vi.Composer)
    composer.tidy_codes = 0
    parts = ddo.find("partsList")
    lab = next((p for p in parts if p.get("class") == "label" and p.findtext("partID") == "16"), None)
    hidden = lab is not None and int(lab.findtext("objFlags") or 0) & 8
    left = lvheap.parse_bounds(ddo.findtext("bounds"))[1]
    if hidden:
        lab.find("objFlags").text = str(int(lab.findtext("objFlags")) & ~8)
    composer._fit_const(ddo, label, t, value)
    if hidden:
        composer._tidy_label(ddo)
    b = list(lvheap.parse_bounds(ddo.findtext("bounds")))
    dx = left - b[1]
    ddo.find("bounds").text = lvheap.fmt_bounds((b[0], b[1] + dx, b[2], b[3] + dx))


if __name__ == "__main__":
    sys.exit(main(sys.argv))
