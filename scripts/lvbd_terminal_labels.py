"""The NAME of a control or indicator terminal BESIDE its terminal instead of over it: left of a control's,
right of an indicator's, where the composer puts one (aixml2vi._fit_term_label) - the user's wish of
2026-12-22. Over the terminal it stood in the rows of the wires that pass there: three wires ran
through three names of the Car Wash main VI's consumer. Run by lvbd_cluster_icons.py, before the dump
reads the heap, so the plan gives the name its room. A hidden name, and one beside or under its
terminal already, is left as it is."""
import os
import re
import xml.etree.ElementTree as ET


def _box(e):
    return [int(v) for v in e.findtext("bounds").strip("()").split(",")]


def directions(path):
    """{a front-panel DCO's uid: it is an indicator}, from the panel's heap beside the diagram's."""
    panel = re.sub(r"_BDHb\.xml$", "_FPHb.xml", path)
    if panel == path or not os.path.exists(panel):
        return {}
    return {d.get("uid"): bool(int(d.findtext("objFlags") or "0") & 1) for d in ET.parse(panel).getroot().iter()
            if d.get("class") == "fPDCO" and d.get("uid")}


def beside(root, indicators):
    """[(the label's bounds element, its new text)] of the terminals whose name stands over them; one whose
    direction the panel does not tell is left out."""
    out = []
    for term in root.iter():
        if term.get("class") != "fPTerm":
            continue
        label = term.find("label")
        if label is None or not label.findtext("bounds") or not term.findtext("bounds") \
                or int(label.findtext("objFlags") or "0") & 8:
            continue
        dco = term.find("dco")
        indicator = indicators.get(dco.get("uid")) if dco is not None else None
        if indicator is None:
            continue
        (t, l, b, r), (top, left, bottom, right) = _box(label), _box(term)
        if b > 0:
            continue                                        # beside it or under it
        w, h = right - left, bottom - top
        y = (h - (b - t)) // 2
        x = w if indicator else l - r
        out.append((label.find("bounds"), "(%d, %d, %d, %d)" % (y, x, y + b - t, x + r - l)))
    return out


def move(text, root, lines_of, indicators):
    """(the heap's text with those names moved, how many). lines_of: id(element) -> its line."""
    rows, todo = text.split("\n"), beside(root, indicators)
    for e, new in todo:
        k = lines_of[id(e)] - 1
        rows[k], n = re.subn(r"(<bounds>)[^<]*(</bounds>)", lambda m: m.group(1) + new + m.group(2), rows[k], count=1)
        if n != 1:
            raise ValueError("line %d does not hold <bounds>" % (k + 1))
        e.text = new
    return "\n".join(rows), len(todo)
