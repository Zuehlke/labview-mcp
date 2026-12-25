# -*- coding: utf-8 -*-
"""What lies on a front panel BESIDE its controls, and where: free texts, lines and boxes, tab controls with
their pages. AIXML has no element for any of it, so an edit - export, change, compose - lost it, without a word
until 2026-12-25. The reader (vi2aixml) names every such object: carried in a trailer after </VI>, or in a note
`panel not carried: ...`; the composer (aixml2vi) builds what the trailers carry.
docs/aixml-reference.md, "What lies on the front panel beside the controls".

How LabVIEW stores it, over the 1607 VIs of NI's LabVIEW 2026 examples: a pane's zPlaneList holds the controls
(fPDCO) and, beside them, each free text as a `label` and each line, box or picture as a `cosm`, all without a
partID; a `grouper` holds the members of a group in its partsList, placed from the group's top left. A tab
control's ddo (class tabControl, a uint32 enum) has a pageList, one `page` per tab with a zPlaneList of its own,
whose objects are placed from the TAB CONTROL's top left. What is drawn from ABSOLUTE panel positions (the ends
of a scale, a cluster's document) stays absolute there too.
"""
import re

import lvheap

HIDDEN = 0x8


def bounds(e):
    text = e.findtext("bounds") if e is not None else None
    return lvheap.parse_bounds(text) if text else (0, 0, 0, 0)


def flags(e):
    try:
        return int(e.findtext("objFlags") or 0)
    except ValueError:
        return 0


def parts(e):
    pl = e.find("partsList") if e is not None else None
    return list(pl) if pl is not None else []


def part(e, part_id):
    return next((p for p in parts(e) if p.findtext("partID") == part_id), None)


def body_offset(ddo):
    """(down, right) from a control's top left to its BODY, the part its label belongs to. The body is what
    keeps its place: a label above it, beside it or hidden moves the top left of the whole."""
    label = part(ddo, "16")
    body = part(ddo, label.findtext("masterPart")) if label is not None else None
    if body is None or body.find("bounds") is None:
        return 0, 0
    t, l = bounds(body)[:2]
    if ddo.get("class") == "typeDef":
        dt, dl = body_offset(body)
        t, l = t + dt, l + dl
    return t, l


def raw_text(e):
    """The text of a `label` as LabVIEW shows it."""
    t = e.findtext("textRec/text")
    if t in (None, "[NULL]"):
        return ""
    if len(t) > 1 and t.startswith('"') and t.endswith('"'):
        t = t[1:-1]
    t = re.sub(r"&#x([0-9A-Fa-f]{2});", lambda m: chr(int(m.group(1), 16)), t)
    return lvheap.pylv_to_text(t)


class Item:
    """One object of the panel. `page` is None on the panel itself, else (tab control's ddo uid, page index);
    `at` the object's top left in that frame, as the panel shows it; `z` its place from the front."""

    def __init__(self, kind, el, page, at, z):
        self.kind, self.el, self.page, self.at, self.z = kind, el, page, at, z


KINDS = {"label": "text", "cosm": "shape", "multiCosm": "shape", "bigMultiCosm": "shape"}


class Panel:
    def __init__(self, fp):
        self.items, self.panes, self.groups = [], 0, 0
        root = fp.find("root/paneHierarchy") if fp is not None else None
        if root is not None:
            self._pane(root, 0, 0)

    def _pane(self, p, top, left):
        t, l = bounds(p)[:2]
        if p.get("class") == "splitter":
            for half in ("topOrLeft", "botOrRight"):
                if p.find(half) is not None:
                    self._pane(p.find(half), top + t, left + l)
        elif p.get("class") == "pane":
            self.panes += 1
            # `origin` is the negated scroll position, (h, v): what is composed is not scrolled, so each
            # object goes where the panel SHOWS it
            h, v = [int(x) for x in (p.findtext("origin") or "0, 0").strip("() ").split(",")[:2]]
            if self.panes == 1 and p.tag == "paneHierarchy":
                t, l = 0, 0         # the only pane: its bounds are the window's, whatever corner they name
            self._zlist(p.find("zPlaneList"), None, top + t + v, left + l + h)

    def _zlist(self, z, page, top, left, count=None):
        count = count if count is not None else [0]
        for o in z if z is not None else []:
            cls, ddo = o.get("class"), o.find("ddo")
            if cls == "grouper" and all(p.get("class") != "stdSubPanel" for p in parts(o)):
                self.groups += 1
                t, l = bounds(o)[:2]
                self._zlist(o.find("partsList"), page, top + t, left + l, count)
                continue
            t, l = bounds(ddo if ddo is not None else o)[:2]
            kind = "tab" if ddo is not None and ddo.get("class") == "tabControl" else \
                "control" if ddo is not None else "subpanel" if cls == "grouper" else KINDS.get(cls, cls)
            self.items.append(Item(kind, ddo if ddo is not None else o, page, (top + t, left + l), count[0]))
            count[0] += 1
            if kind == "tab":
                for i, p in enumerate(ddo.find("pageList") if ddo.find("pageList") is not None else []):
                    self._zlist(p.find("zPlaneList"), (ddo.get("uid"), i), 0, 0)


def inside_clusters(ddo):
    """The free texts, lines and boxes INSIDE a cluster control, which no field list names."""
    out = []
    for z in ddo.iter("zPlaneList"):
        out += [o for o in z if o.get("class") in KINDS and o.find("partID") is None]
    return out


def shown(text, limit=60):
    text = " ".join(text.split())
    return repr(text if len(text) <= limit else text[:limit - 3] + "...")


def where(page, names):
    return "" if page is None else " on page %d of %r" % (page[1] + 1, names.get(page[0], "?"))


def not_carried(panel, names, carried=()):
    """The notes for what no trailer carries, one line per object or kind: `names` is {ddo uid: label}."""
    out, shapes = [], {}
    for it in panel.items:
        if it in carried:
            continue
        if it.kind == "text":
            out.append("free text %s%s" % (shown(raw_text(it.el)), where(it.page, names)))
        elif it.kind == "shape":
            embedded = int(it.el.findtext("image/ImageResID") or 0) > 0
            key = ("picture" if embedded else "line or box", it.page)
            shapes[key] = shapes.get(key, 0) + 1
        elif it.kind == "tab":
            pages = [raw_caption(p) for p in it.el.find("tabControlPageInfoArray")]
            on = {}
            for x in panel.items:
                if x.page is not None and x.page[0] == it.el.get("uid"):
                    on[x.page[1]] = on.get(x.page[1], 0) + (x.kind in ("control", "tab"))
            out.append("tab control %r%s: its pages %s - composed again it is a plain enum, and the controls lie "
                       "loose on the panel" % (names.get(it.el.get("uid"), "?"), where(it.page, names), ", ".join(
                           "%r (%d controls)" % (c, on.get(i, 0)) for i, c in enumerate(pages))))
        elif it.kind == "subpanel" and it.page is not None:
            out.append("the place of a sub panel%s" % where(it.page, names))
        elif it.kind not in ("control", "subpanel"):
            out.append("object of class %s%s" % (it.kind, where(it.page, names)))
    for (kind, page), n in shapes.items():
        out.append("%d %s%s" % (n, {1: kind}.get(n, "pictures" if kind == "picture" else "lines or boxes"),
                                where(page, names)))
    for it in panel.items:
        if it.kind == "control":
            deco = inside_clusters(it.el)
            texts = [shown(raw_text(o)) for o in deco if o.get("class") == "label"]
            if deco:
                out.append("inside %r: %s" % (names.get(it.el.get("uid"), "?"), ", ".join(
                    ["free text " + t for t in texts] +
                    (["%d drawn object(s)" % (len(deco) - len(texts))] if len(deco) > len(texts) else []))))
    if panel.panes > 1:
        out.append("%d panes with splitter bars: composed again the panel is one pane" % panel.panes)
    if panel.groups:
        out.append("%d group(s) of objects: composed again their members are single objects" % panel.groups)
    return out


def raw_caption(info):
    """A page's caption: TabInfoItem and PageInfoItem hold it as hex bytes in the station's code page."""
    hx = (info.findtext("caption") or "").strip()
    try:
        return lvheap.value_text(bytes.fromhex(hx))
    except ValueError:
        return ""
