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
import os
import re
import struct
import xml.etree.ElementTree as ET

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


# ---- LabVIEW's Visible Items ----------------------------------------------------------------------------------------
#
# What the menu of that name shows and hides on a control, under LabVIEW's names: the hidden bit of one part or of
# several (2026-12-29, issue #325). show= and hide= say what differs from VISIBLE_DEFAULT; until then a graph came back
# with an empty legend above it (75 of 97), a slide without its digital display, an array without its scroll bar.

VISIBLE_ITEMS = {
    "stdGraph": {"Plot Legend": ("8023",), "Digital Display": ("8001",), "Graph Palette": ("33", "74", "75", "76"),
                 "X Scrollbar": ("38",), "X Scale": ("18",), "Y Scale": ("19",)},
    "stdSlide": {"Digital Display": ("8001",), "Scale": ("17",)},
    "stdKnob": {"Digital Display": ("8001",), "Scale": ("17",)},
    "indArr": {"Index Display": ("8002", "30"), "Vertical Scrollbar": ("39",), "Horizontal Scrollbar": ("38",)},
    "tableControl": {"Vertical Scrollbar": ("39",), "Horizontal Scrollbar": ("38",)},
    "listbox": {"Vertical Scrollbar": ("39",), "Horizontal Scrollbar": ("38",)},
    "treeControl": {"Vertical Scrollbar": ("39",), "Horizontal Scrollbar": ("38",)},
    "stdNum": {"Radix": ("15",)},
    "stdString": {"Display Style": ("15", "118")},
}
VISIBLE_DEFAULT = {"stdGraph": {"Plot Legend", "X Scale", "Y Scale"}, "stdSlide": {"Scale"}, "stdKnob": {"Scale"},
                   "indArr": {"Index Display"}}


def shown_items(ddo):
    """{item: shown} of a control, for the items it has a part of."""
    out = {}
    for item, ids in VISIBLE_ITEMS.get(ddo.get("class"), {}).items():
        own = [p for p in parts(ddo) if p.findtext("partID") in ids]
        if own:
            out[item] = any(not flags(p) & HIDDEN for p in own)
    return out


# a bar has no scale; the palettes' own arrays, lists and tables show scroll bars (read off their .ctl)
BARE_LOOKS = {21102, 21104, 21106, 21107, 21909, 21910}
PALETTE_BARS = {"Array - Numeric": "V", "Array - String": "V", "Complex Matrix": "VH", "Real Matrix": "VH", "Listbox": "V",
                "Multicolumn Listbox": "VH", "Table": "VH", "Tree": "VH"}


def usual_items(ddo, palette, look):
    """The items a control shows with neither show= nor hide=, for its class, its palette= name and its look's style id."""
    if look in BARE_LOOKS:
        return set()
    family, _, name = (palette or "").partition(" ")
    if name in PALETTE_BARS:
        return {i for i, k in (("Vertical Scrollbar", "V"), ("Horizontal Scrollbar", "H")) if k in PALETTE_BARS[name]}
    if family == "Silver" and name.startswith("Mixed Signal Graph"):
        return {"X Scale", "Y Scale", "X Scrollbar"}
    if name.startswith("Digital Waveform Graph"):
        return {"X Scale", "Y Scale"}
    return VISIBLE_DEFAULT.get(ddo.get("class"), set())


def show_item(ddo, item, shown):
    """One of LabVIEW's Visible Items shown or hidden. A hidden scroll bar lies INSIDE the cells' last 17 px and the frame
    ends round the cells; a shown one lies beside them and the frame reaches round it: 190 arrays, lists and tables of NI's
    examples, without exception (2026-12-29)."""
    ids = VISIBLE_ITEMS.get(ddo.get("class"), {}).get(item, ())
    own = [p for p in parts(ddo) if p.findtext("partID") in ids]
    if not own:
        raise ValueError("%r is none of its visible items (%s)" % (item, ", ".join(shown_items(ddo)) or "it has none"))
    was = shown_items(ddo)[item]
    for p in own:
        f = p.find("objFlags")
        if f is None:
            f = ET.Element("objFlags")
            p.insert(0, f)
        f.text = str(flags(p) & ~HIDDEN | (0 if shown else HIDDEN))
    cells = part(ddo, "100") if part(ddo, "100") is not None else part(ddo, "28")
    if was == shown or not item.endswith("tal Scrollbar") and item != "Vertical Scrollbar" or cells is None:
        return
    low, high, by = (1, 3, 17) if item == "Vertical Scrollbar" else (0, 2, 17)
    edge, by = bounds(cells)[high], by if shown else -by
    for p in parts(ddo):
        if p is cells or p.find("bounds") is None or p.findtext("partID") in ("16", "82", "8002", "30"):
            continue
        b = list(bounds(p))
        if b[high] >= edge and p.findtext("partID") != ("38" if low == 1 else "39"):
            b[high] += by
            if b[low] >= edge - 17:
                b[low] += by
            p.find("bounds").text = lvheap.fmt_bounds(tuple(b))
    b = list(bounds(ddo))
    b[high] += by
    ddo.find("bounds").text = lvheap.fmt_bounds(tuple(b))
    corner = part(ddo, "44")
    if corner is not None and corner.find("objFlags") is not None:
        both = all(shown_items(ddo).get(i) for i in ("Vertical Scrollbar", "Horizontal Scrollbar"))
        corner.find("objFlags").text = str(flags(corner) & ~HIDDEN | (0 if both else HIDDEN))


# ---- a control's size, its label's place, its fields ---------------------------------------------------------------
#
# howGrow is a bit mask, read off every fifth of NI's examples (7 854 objects, 2026-12-28): how a part follows the one
# its masterPart names. 0x30 stretches across, 0xC0 down; 0x2 hangs on the right edge, 0x8 on the lower one; held on both
# sides (0x3, 0xC, and 0x300, 0xC00) it stays in the middle, as a button's text does; else it stays.

SIZED = ("stdNum", "stdString", "stdPath", "stdBool", "stdRing", "stdComboBox", "stdClust", "indArr", "stdPict", "typeDef",
         "listbox", "tableControl", "stdTag", "stdLvVariant", "stdGraph", "stdSlide")


def body_of(ddo):
    """The part a control's label belongs to; inside a typedef's holder, the instance's."""
    label = part(ddo, "16")
    body = part(ddo, label.findtext("masterPart")) if label is not None else None
    if body is None and ddo.get("class") not in (None, "typeDef"):
        body = next((p for p in parts(ddo) if p.findtext("partID") == "9"), None)
    if body is not None and ddo.get("class") == "typeDef":
        return body_of(body)
    return body if body is not None and body.find("bounds") is not None else None


def size_of(ddo):
    """(height, width) of the body, or None for a class whose parts this does not know how to stretch."""
    inner = ddo
    while inner is not None and inner.get("class") == "typeDef":
        label = part(inner, "16")
        inner = part(inner, label.findtext("masterPart")) if label is not None else None
    if inner is None or inner.get("class") not in SIZED:
        return None
    body = body_of(inner)
    if body is None:
        return None
    t, l, b, r = bounds(body)
    return b - t, r - l


def field_objs(ddo):
    """[(step, the object)] inside a cluster, an array or a typedef's holder of one: a cluster's fields by their number,
    an array's element as `e`."""
    while ddo is not None and ddo.get("class") == "typeDef":
        return []                       # its .ctl brings them
    if ddo.get("class") == "indArr":
        e = ddo.find("ddo")
        return [("e", e)] if e is not None else []
    pane = ddo.find("paneHierarchy")
    if ddo.get("class") != "stdClust" or pane is None or pane.find("zPlaneList") is None:
        return []
    by_uid = {o.get("uid"): o for o in pane.find("zPlaneList")}
    return [(str(i), by_uid[r.get("uid")]) for i, r in enumerate(ddo.find("ddoList") if ddo.find("ddoList") is not None else [])
            if r.get("uid") in by_uid]


def label_spot(ddo):
    """(top, left) of the label from the body's top left, or None: hidden, or none."""
    label = part(ddo, "16")
    if label is None or flags(label) & HIDDEN or label.find("bounds") is None:
        return None
    dy, dx = body_offset(ddo)
    t, l = bounds(label)[:2]
    return t - dy, l - dx


def loose_items(ddo):
    """What the user drags about by itself on a control that shows it: (letter, part) of its first digital display (d) and
    a graph's plot legend (g)."""
    if ddo.get("class") not in ("stdGraph", "stdSlide", "stdKnob"):
        return []
    found = [(k, part(ddo, i)) for k, i in (("d", "8001"), ("g", "8023"))]
    return [(k, p) for k, p in found if p is not None and not flags(p) & HIDDEN and p.find("bounds") is not None]


def loose_text(ddo):
    """`,d25,30s20x60,g-40,200`: their places from the body's top left, a display's with its number's size."""
    dy, dx = body_offset(ddo)
    out = ""
    for k, p in loose_items(ddo):
        t, l = bounds(p)[:2]
        size = size_of(p) if k == "d" else None
        out += ",%s%d,%d%s" % (k, t - dy, l - dx, "s%dx%d" % size if size else "")
    return out


def put_loose(ddo, m):
    """The display and the legend to the places a GEOMETRY entry gives; a chart's other displays go with its first."""
    for k, p in loose_items(ddo):
        at = {"d": (11, 12), "g": (15, 16)}[k]
        if m.group(at[0]) is None:
            continue
        dy, dx = body_offset(ddo)
        t, l = bounds(p)[:2]
        y, x = int(m.group(at[0])) + dy - t, int(m.group(at[1])) + dx - l
        for q in [q for q in parts(ddo) if q.findtext("partID") == p.findtext("partID")]:
            if k == "d" and m.group(13):
                stretch(q, int(m.group(13)), int(m.group(14)))
            t, l, b, r = bounds(q)
            q.find("bounds").text = lvheap.fmt_bounds((t + y, l + x, b + y, r + x))


def geometry(ddo, at, top=True):
    """`40,60,s25x100,l-17,0,h`: the entry of one object, `at` its body's place."""
    size, spot = size_of(ddo), label_spot(ddo)
    label = part(ddo, "16")
    return "%d,%d%s%s%s" % (at[0], at[1], ",s%dx%d" % size if size else "", ",l%d,%d" % spot if spot else "",
                            ",h" if label is not None and flags(label) & HIDDEN else "") + loose_text(ddo)


def is_error_cluster(ddo):
    kids = [o for _, o in field_objs(ddo)]
    return ddo.get("class") == "stdClust" and [k.get("class") for k in kids] == ["stdBool", "stdNum", "stdString"] \
        and [raw_text(part(k, "16")) if part(k, "16") is not None else "" for k in kids] == ["status", "code", "source"]


def inner_geometry(ddo, uid, frame):
    """The entries of what lies in a cluster or array: `87.0:5,5,s23x100`, places from the pane's top left. A field is
    SHOWN at its own place + the cluster's on the panel (`frame`) + the pane's in the cluster + `origin` (h, v): true
    to the pixel wherever a cluster lies on the panel itself. The palette's error cluster needs none."""
    out = []
    if is_error_cluster(ddo):
        return out
    pane = ddo.find("paneHierarchy") if ddo.get("class") == "stdClust" else None
    add = corner = (0, 0)
    if pane is not None:
        pt, pl, pb, pr = bounds(pane)
        h, v = [int(x) for x in (pane.findtext("origin") or "0, 0").strip("() ").split(",")[:2]]
        add, corner = (frame[0] + pt + v, frame[1] + pl + h), (pt, pl)      # a cluster in this one counts without the origin
    kids = field_objs(ddo)
    if pane is not None:
        spots = [bounds(o) for _, o in kids]
        if any(b[2] + add[0] < 0 or b[3] + add[1] < 0 or b[0] + add[0] > pb - pt or b[1] + add[1] > pr - pl for b in spots):
            return out                  # scrolled, or a frame this does not know (a page, a group)
    for step, o in kids:
        t, l = bounds(o)[:2]
        dy, dx = body_offset(o)
        at = (0, 0) if step == "e" else (t + dy + add[0], l + dx + add[1])
        text = geometry(o, at, False)
        if step == "e":
            text = text.replace("0,0,", "", 1).replace(",h", "")
            if size_of(o) is None:
                text = ""
        if text:
            out.append("%s.%s:%s" % (uid, step, text))
        # an array's element, and what is in it, lies from the array's top left
        out += inner_geometry(o, "%s.%s" % (uid, step), (frame[0] + corner[0] + t, frame[1] + corner[1] + l))
    return out


def stretch(ddo, height, width):
    """The control with a body of this size: every part follows by its howGrow, a part of a part likewise."""
    if ddo.get("class") == "typeDef":
        label = part(ddo, "16")
        inner = part(ddo, label.findtext("masterPart")) if label is not None else None
        if inner is None or size_of(inner) is None:
            return
        old = bounds(inner)
        stretch(inner, height, width)
        new = bounds(inner)
        t, l, b, r = bounds(ddo)
        ddo.find("bounds").text = lvheap.fmt_bounds((t, l, b + new[2] - old[2], r + new[3] - old[3]))
        return
    body = body_of(ddo)
    t, l, b, r = bounds(body)
    dh, dw = height - (b - t), width - (r - l)
    if not dh and not dw:
        return
    circle = next((p for p in parts(ddo) if p.get("class") == "scale" and p.find("scaleCenter") is not None), None)
    if circle is not None and b > t and r > l:
        # a knob's scale: its centre and radius go with the body (the radius is 0.61 of a knob's, 0.55 of a meter's width)
        import aixml2vi
        (ct, cl), c = bounds(ddo)[:2], circle.find("scaleCenter")
        y, x = (v - 65536 * (v > 32767) for v in (int(c.text[:4], 16), int(c.text[4:], 16)))
        y0, x0 = y - ct - t, x - cl - l
        c.text = aixml2vi.move_center(c.text, round(y0 * height / (b - t)) - y0, round(x0 * width / (r - l)) - x0)
        radius = circle.find("scaleRadius")
        size = round(int(radius.text, 16) * width / (r - l))
        radius.text = "%0*X" % (2 if size < 128 else 4, size)
    delta = {id(body): (0, 0, dh, dw)}              # part -> how its top, left, bottom, right move
    every = [p for p in parts(ddo) if p.find("bounds") is not None]
    by_id = {}
    for p in every:
        by_id.setdefault(p.findtext("partID"), p)

    def moved(p, seen=()):
        if id(p) in delta:
            return delta[id(p)]
        m = by_id.get(p.findtext("masterPart"))
        mt, ml, mb, mr = moved(m, seen + (id(p),)) if m is not None and m is not p and id(m) not in seen else (0, 0, dh, dw)
        how = int(p.findtext("howGrow") or 0)
        def follow(low, high, both, mid, wide_mid, end):
            if how & both == both:
                return low, high
            if how & mid == mid or how & wide_mid == wide_mid:
                return ((low + high) // 2,) * 2
            return (high, high) if how & end else (low, low)
        down = follow(mt, mb, 0xC0, 0xC, 0xC00, 0x8)
        across = follow(ml, mr, 0x30, 0x3, 0x300, 0x2)
        if p.get("class") == "scale" and m is not None and m is not p:
            # an axis keeps to the side of the plot it lies on, though howGrow says only that it stretches along it
            (st, sl, sb, sr), (bt, bl, bb, br) = bounds(p), bounds(m)
            if how & 0xF0 == 0x30 and st + sb > bt + bb:
                down = (mb, mb)
            elif how & 0xF0 == 0xC0 and sl + sr > bl + br:
                across = (mr, mr)
        if how == 0x1000 and ddo.get("class") == "stdGraph" and p.findtext("partID") not in ("16", "82") and m is body:
            # a graph's legends and palettes say nothing: they keep to the side of the frame they hang on
            pt, pl, pb, pr = bounds(p)
            down = (dh, dh) if pt + pb > t + b else (0, 0)
            across = (dw, dw) if pr >= r - 2 and pl > l + 40 else (0, 0)
        delta[id(p)] = (down[0], across[0], down[1], across[1])
        return delta[id(p)]
    for p in every:                         # a button's faces carry its size of their own
        for face in p.iter("SL__arrayElement"):
            f = face.find("Bounds") if face.get("class") == "SubCosm" else None
            (pt, pl, pb, pr), d = bounds(p), moved(p)
            if f is not None and all(abs(a - b) <= 8 for a, b in zip(lvheap.parse_bounds(f.text), (0, 0, pb - pt, pr - pl))):
                f.text = lvheap.fmt_bounds((0, 0, pb - pt + d[2] - d[0], pr - pl + d[3] - d[1]))
    rects = {s.findtext("partID"): s.find("scaleRect") for s in ddo.iter("SL__arrayElement") if s.get("class") == "ScaleData"}
    for p in every:
        d = moved(p)
        p.find("bounds").text = lvheap.fmt_bounds(tuple(v + x for v, x in zip(bounds(p), d)))
        if p.get("class") == "scale":
            stretch_scale(p, d, rects.get(p.findtext("partID")))
    pane = ddo.find("paneHierarchy")
    if ddo.get("class") == "stdClust" and pane is not None:
        t, l, b, r = bounds(pane)
        pane.find("bounds").text = lvheap.fmt_bounds((t, l, b + dh, r + dw))
        for p in parts(pane):           # its own frame, scroll bars and their corner
            if p.find("bounds") is not None and p.findtext("partID") in ("28", "39", "38", "44"):
                n, (t, l, b, r) = p.findtext("partID"), bounds(p)
                p.find("bounds").text = lvheap.fmt_bounds((t + (dh if n in ("38", "44") else 0), l + (dw if n in ("39", "44") else 0),
                                                           b + dh, r + dw))
        doc = pane.find("docBounds")
        if doc is not None:
            t, l, b, r = lvheap.parse_bounds(doc.text)
            doc.text = lvheap.fmt_bounds((t, l, max(b, b + dh), max(r, r + dw)))
    fit_box(ddo)


def stretch_scale(scale, d, rect):
    """A scale's ends and its rectangle are ABSOLUTE panel places (aixml2vi.shift_scale_ends): they go with its edges. The
    lower end is the left one across and the bottom one down; its name stands in the middle."""
    dyn = scale.find("dynBounds")
    for e in (dyn, rect):
        if e is not None and e.text:
            e.text = lvheap.fmt_bounds(tuple(v + x for v, x in zip(lvheap.parse_bounds(e.text), d)))
    t, l, b, r = lvheap.parse_bounds(dyn.text) if dyn is not None and dyn.text else bounds(scale)
    across = d[3] != d[1] if (d[3] != d[1]) != (d[2] != d[0]) else r - l > b - t
    for tag, x in (("scaleRMin32", d[1] if across else d[2]), ("scaleRMax32", d[3] if across else d[0])):
        e = scale.find(tag)
        if e is not None and re.fullmatch(r"-?\d+", (e.text or "").strip()):
            e.text = str(int(e.text) + x)
    name = part(scale, "94")
    if name is not None and name.find("bounds") is not None:
        t, l, b, r = bounds(name)
        half = ((d[3] - d[1]) if across else (d[2] - d[0])) // 2
        name.find("bounds").text = lvheap.fmt_bounds((t, l + half, b, r + half) if across else (t + half, l, b + half, r))


def extent(ddo):
    """What a control's visible parts cover."""
    seen = [b for b in (bounds(p) for p in parts(ddo) if p.findtext("partID") and not flags(p) & HIDDEN) if b[2] > b[0] or b[3] > b[1]]
    return tuple(f(b[i] for b in seen) for i, f in enumerate((min, min, max, max))) if seen else None


def fit_box(ddo):
    """A control's own bounds go exactly round its visible parts, everything in it placed from their top left: all of
    5 000 controls of NI's examples but the Silver Booleans, whose glow reaches past them (2026-12-28). What moves here
    moves nothing on the panel."""
    now = extent(ddo)
    if now is None:
        return
    t, l, b, r = bounds(ddo)
    if ddo.get("class") == "stdBool" and now[0] == 7 and now[1] == 5:
        now = (0, 0, now[2] + 7, now[3] + 5)
    up, left, low, right = now
    ddo.find("bounds").text = lvheap.fmt_bounds((t + up, l + left, t + low, l + right))
    if up or left:
        for p in [p for p in parts(ddo) if p.findtext("partID") and p.find("bounds") is not None] + [
                x for x in (ddo.find("paneHierarchy"), ddo.find("ddo")) if x is not None and x.find("bounds") is not None]:
            b = bounds(p)
            p.find("bounds").text = lvheap.fmt_bounds((b[0] - up, b[1] - left, b[2] - up, b[3] - left))
            dyn = p.find("dynBounds")
            if dyn is not None and dyn.text:
                b = lvheap.parse_bounds(dyn.text)
                dyn.text = lvheap.fmt_bounds((b[0] - up, b[1] - left, b[2] - up, b[3] - left))
        if ddo.get("class") == "stdClust":
            # the pane went up and left in the cluster: its document, set anew for one inside another, follows
            import aixml2vi
            key = aixml2vi.Composer.PANEL_DOC
            oy, ox = (int(x) for x in ddo.get(key, "0,0").split(","))
            ddo.set(key, "%d,%d" % (oy + up, ox + left))


def show_elements(arr):
    """nRC, the LAST element an array on a panel shows as (across, down), from the sizes: absent, LabVIEW draws one."""
    elem, body = arr.find("ddo"), part(arr, "28")
    if arr.get("class") != "indArr" or elem is None or body is None:
        return
    (t, l, b, r), (et, el, eb, er) = bounds(body), bounds(elem)
    across, down = (max(1, (n + 2) // max(1, m)) for n, m in ((r - l, er - el), (b - t, eb - et)))
    for tag in ("nRC", "oRC"):
        if arr.find(tag) is not None:
            arr.remove(arr.find(tag))
    if across > 1 or down > 1:
        import xml.etree.ElementTree as ET
        n = ET.Element("nRC")
        n.text = "(%d, %d)" % (across - 1, down - 1)
        arr.insert(list(arr).index(elem) + 1, n)


def put_label(ddo, spot):
    """The label at this place from the body. The body stays where the panel has it: a label higher or further left
    than the control's top left moves that corner, and every part in it the other way."""
    label = part(ddo, "16")
    if label is None or label.find("bounds") is None:
        return
    dy, dx = body_offset(ddo)
    t, l, b, r = bounds(label)
    up, left = dy + spot[0], dx + spot[1]
    label.find("bounds").text = lvheap.fmt_bounds((up, left, up + b - t, left + r - l))


GEOMETRY = re.compile(r"(s?)(\d+)((?:\.(?:\d+|e))*):(?:(-?\d+),(-?\d+)(?=,|$))?(?:,?s(\d+)x(\d+))?(?:,l(-?\d+),(-?\d+))?(,h)?"
                      r"(?:,d(-?\d+),(-?\d+)(?:s(\d+)x(\d+))?)?(?:,g(-?\d+),(-?\d+))?")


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
        self.pane, self.token = 0, None         # the pane it lies in; what the trailers call it, once carried


class Group:
    """A `grouper`: its members are Items and Groups, its box fits them exactly (all 114 of NI's examples)."""

    def __init__(self, el, page):
        self.el, self.page, self.members, self.token = el, page, [], None


KINDS = {"label": "text", "cosm": "shape", "multiCosm": "shape", "bigMultiCosm": "shape"}


class Panel:
    def __init__(self, fp):
        self.items, self.panes, self.groups, self.root = [], 0, [], None
        root = fp.find("root/paneHierarchy") if fp is not None else None
        self.split = root is not None and root.get("class") == "splitter"
        if root is not None:
            self.root = root
            self._pane(root, 0, 0)

    def _pane(self, p, top, left):
        t, l = bounds(p)[:2]
        if p.get("class") == "splitter":
            for half in ("topOrLeft", "botOrRight"):
                if p.find(half) is not None:
                    self._pane(p.find(half), top + t, left + l)
        elif p.get("class") == "pane":
            self.panes += 1
            # `origin` is the negated scroll position, (h, v), and a pane's bounds start at (46, 0) under a
            # tool bar. What is composed starts at (0, 0), not scrolled, so each object goes where the panel
            # SHOWS it: a text at -35 is shown at 11, but a CONTROL's bounds are the shown ones already. Over
            # the examples whose pane starts elsewhere 437 of 442 texts then lie inside their window, without
            # the corner 136; with it added to the controls too 88 texts lay on a control, without 23
            h, v = [int(x) for x in (p.findtext("origin") or "0, 0").strip("() ").split(",")[:2]]
            corner = (0, 0)
            if not (top or left or self.split):
                corner, t, l = (t, l), 0, 0
            self._zlist(p.find("zPlaneList"), None, top + t + v, left + l + h, corner=corner)

    def _zlist(self, z, page, top, left, count=None, corner=(0, 0), group=None):
        count = count if count is not None else [0]
        for o in z if z is not None else []:
            cls, ddo = o.get("class"), o.find("ddo")
            if cls == "grouper" and all(p.get("class") != "stdSubPanel" for p in parts(o)):
                inner = Group(o, page)
                t, l = bounds(o)[:2]
                self._zlist(o.find("partsList"), page, top + t + corner[0], left + l + corner[1], count, group=inner)
                self.groups.append(inner)       # inner ones first
                if group is not None:
                    group.members.append(inner)
                continue
            t, l = bounds(ddo if ddo is not None else o)[:2]
            kind = "tab" if ddo is not None and ddo.get("class") == "tabControl" else \
                "control" if ddo is not None else "subpanel" if cls == "grouper" else KINDS.get(cls, cls)
            self.items.append(Item(kind, ddo if ddo is not None else o, page,
                                   (top + t, left + l) if ddo is not None else (top + t + corner[0], left + l + corner[1]),
                                   count[0]))
            self.items[-1].pane = self.panes - 1
            if group is not None:
                group.members.append(self.items[-1])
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
            deco = [o for o in inside_clusters(it.el) if id(o) not in getattr(panel, "drawn_inside", ())]
            texts = [shown(raw_text(o)) for o in deco if o.get("class") == "label"]
            if deco:
                out.append("inside %r: %s" % (names.get(it.el.get("uid"), "?"), ", ".join(
                    ["free text " + t for t in texts] +
                    (["%d drawn object(s)" % (len(deco) - len(texts))] if len(deco) > len(texts) else []))))
    lost = sum(g.token is None for g in panel.groups)
    if lost:
        out.append("%d group(s) of objects: composed again their members are single objects" % lost)
    return out


def raw_caption(info):
    """A page's caption: TabInfoItem and PageInfoItem hold it as hex bytes in the station's code page."""
    hx = (info.findtext("caption") or "").strip()
    try:
        return lvheap.value_text(bytes.fromhex(hx))
    except ValueError:
        return ""


# ---- the trailers -----------------------------------------------------------------------------------------------
#
#   <?lvmcp place [page="49:0"] at="87:16,40 91:60,40,h s0:120,8"?>     where the controls sit, front to back
#   <?lvmcp paneltext [page=] z="0" bounds="t,l,b,r" text="..." [style="bold size:18"]?>
#   <?lvmcp panelshape [page=] z="1" bounds="t,l,b,r" image="-303" [colours="fg,bg"]?>
#   <?lvmcp panelshape [page=] z="2" bounds="t,l,b,r" picture="DSIM:<16 hex digits>"?>    a picture, by its content
#   <?lvmcp picturesource from="C:\...\Main.vi"?>                    the VI that holds the pictures
#   <?lvmcp tab uid="49" size="438,918" look="3332"?>
#   <?lvmcp group [page=] members="87 z1 s0 g0"?>                   uids, drawn objects by z, sub panels, earlier groups
#   <?lvmcp panes objects="87 z0;91 s0" fits="1:s0" tree="..."?>    splitter bars: the panes, first to last, what lies in each
#                                                                      and which object fits its pane (alone: a panel of one pane)
#
# A position is the top left of a control's BODY (body_offset), in the panel or, with page=, in the tab control.

TEXT_REC = "1114119,,17412,,-9"         # objFlags, textRec flags, mode, howGrow, image: the commonest free text
CLEAR = "01000000"
GROUP_FLAGS = "2048"
TAB_FLAGS = "134283268,70778932"        # the tab control's own and its tab row's objFlags, 46 of 62
TAB_PART = "fpdco/tabControl@%s/ctl/UnitUInt32"
TAB_CLASS = "tabControl"
# A TAB CONTROL IS COMPOSED since 2026-12-29 (AIXML2VI_TABS=0: its enum, as before). LabVIEW 2026 ended while it loaded
# two copies on 2026-12-25, which counted the objects moved onto the pages as still on the panel (44 for 2), and hung on
# those whose part named a page past their last (shape_tab). With both put right NI's examples load, their pages in place.


def tabs_on():
    return os.environ.get("AIXML2VI_TABS") != "0"     # asked each time: the server's worker keeps this module


def attr(text):
    """A text as a trailer's attribute: a control character as \\XX, as in description=."""
    import html
    esc = "".join("\\\\" if c == "\\" else "\\%02X" % ord(c) if ord(c) < 0x20 else c for c in text)
    return html.escape(esc, quote=True)


def numbers(t):
    return ",".join(str(int(x)) for x in t)


def style_of(fonts, lead, run):
    """`bold size:18 color:001600C8` for a fontRun: its font's row in FTAB, against the application font."""
    out = []
    i = lead + int(run.findtext("fontid") or "0") if run is not None else lead
    f = fonts[i] if i < len(fonts) else None
    if f is not None:
        name, size, kind, weight = f.findtext("Name"), f.get("Prop2"), f.get("Prop3"), f.get("Prop4")
        out += ["bold"] if weight == "1000" else []
        out += ["size:" + size] if size not in (None, "32768") else []
        out += ["font:" + re.sub(r"\s", "_", name)] if name not in (None, "0") else []
        out += ["kind:" + kind] if kind not in (None, "33792") else []
        out += ["weight:" + weight] if weight not in (None, "32768", "1000") else []
    color = run.findtext("fontcolor") if run is not None else None
    return " ".join(out + (["color:" + color] if color else []))


def font_styles(bundle, el):
    """`1=font:2;2=bold`: what the donor's font table holds under the numbers this part names. The number alone means
    another font in the VI the part goes into (2026-12-29: the labels of the classic Booleans came bold and cut off)."""
    ids = {int(e.text) for e in el.iter("fontid") if (e.text or "0").isdigit()} - {0}
    sec = bundle.main.find("FTAB/Section") if ids else None
    if sec is None:
        return ""
    fonts, lead = [f for f in sec if f.tag == "Font"], int(sec.get("Prop3") or 0)
    out = []
    for i in sorted(ids):
        run = ET.Element("fontRun")
        ET.SubElement(run, "fontid").text = str(i)
        out.append("%d=%s" % (i, style_of(fonts, lead, run)))
    return ";".join(out)


def line_pictures(bundle):
    """{index: 12 bytes} of the LINES a front panel draws, read while the extracted bundle is still there. 254
    lines in 45 of NI's examples; one composed without its section makes the VI broken (Weather Simulator.vi,
    2026-12-25)."""
    out = {}
    for s in bundle.main.findall("PICC/Section"):
        if s.get("File"):
            with open(os.path.join(bundle.dir, s.get("File")), "rb") as f:
                out[s.get("Index")] = f.read()
    return {n: raw for n, raw in out.items() if len(raw) == 12}


PICTURE_KINDS = ("DSIM", "MNGI")


def panel_pictures(bundle):
    """{ImageResID: (kind, bytes)} of the PICTURES pasted on a front panel, read while the extracted bundle is still
    there: a section of DSIM, or of MNGI (a PNG), under the number the object names. 130 on NI's examples."""
    want = {int(e.text) for z in bundle.fp.iter("SL__arrayElement") if z.get("class") == "cosm" and z.find("partID") is None
            for e in z.findall("image/ImageResID") if (e.text or "").strip().isdigit() and int(e.text) > 0} \
        if bundle.fp is not None else set()
    out = {}
    for kind in PICTURE_KINDS:
        for s in bundle.main.findall(kind + "/Section"):
            if s.get("Index") and int(s.get("Index")) in want and s.get("File"):
                with open(os.path.join(bundle.dir, s.get("File")), "rb") as f:
                    out.setdefault(int(s.get("Index")), (kind, f.read()))
    return out


def digest_of(data):
    import hashlib
    return hashlib.sha1(data).hexdigest()[:16]


def picture_file(digest):
    import tempfile
    return os.path.join(tempfile.gettempdir(), "LabVIEWMCP", "panelpics", digest + ".bin")


def keep_picture(data):
    """A picture in the temp folder under the hash of its content, so a VI may be composed over the file that held it."""
    out = picture_file(digest_of(data))
    if not os.path.isfile(out) or os.path.getsize(out) != len(data):
        os.makedirs(os.path.dirname(out), exist_ok=True)
        part = "%s.%d" % (out, os.getpid())
        with open(part, "wb") as f:
            f.write(data)
        os.replace(part, out)
    return digest_of(data)


def find_picture(digest, source, extract):
    """The bytes of a picture: kept in the temp folder, else from the VI that held it, under whatever number. None: gone."""
    kept = picture_file(digest)
    if os.path.isfile(kept):
        with open(kept, "rb") as f:
            data = f.read()
        if digest_of(data) == digest:
            return data
    if source and os.path.isfile(source):
        for _, data in panel_pictures(extract(source)).values():
            if keep_picture(data) == digest:
                return data
    return None


def bare_tree(root):
    """The panes and splitter bars alone, as text for a trailer: the heap's own elements without the objects, packed."""
    import base64
    import copy
    import zlib
    root = copy.deepcopy(root)
    for p in [root] + list(root.iter()):
        for fit in p.findall("growObj"):
            p.remove(fit)               # names an object by its uid: fits= says which
        z = p.find("zPlaneList")
        if z is not None:
            for o in list(z):
                z.remove(o)
        im = p.find("image/ImageResID")
        if im is not None and (im.text or "").strip().isdigit() and int(im.text) > 0:
            im.text = "0"               # a pane's own background picture stays behind
        p.tail = None
    for n, e in enumerate((e for e in root.iter() if e.get("uid")), start=1):
        e.set("uid", str(n))            # they get numbers of their own (finish): the same panes give the same text
    return base64.b64encode(zlib.compress(ET.tostring(root), 9)).decode("ascii")


def pane_offsets(root):
    """[(the pane, down, right)] in the order Panel reads them: what is added to an object's place to get the shown one."""
    out = []

    def walk(p, top, left):
        t, l = bounds(p)[:2]
        if p.get("class") == "splitter":
            for half in ("topOrLeft", "botOrRight"):
                if p.find(half) is not None:
                    walk(p.find(half), top + t, left + l)
        else:
            h, v = [int(x) for x in (p.findtext("origin") or "0, 0").strip("() ").split(",")[:2]]
            out.append((p, top + t + v, left + l + h))
    walk(root, 0, 0)
    return out


def into_box(ends, height, width):
    """A line's ends (y, x, y, x) from its box's top left. LabVIEW leaves them behind when the object is moved on a
    page or in a group (the length still fits the box): then they go into the box, at the margins the others have
    (0 or 1 px before and 1 or 2 behind, 3 and 6 beside an arrow head)."""
    out = list(ends)
    for k, size in ((0, height), (1, width)):
        low, high = sorted((ends[k], ends[k + 2]))
        if low < 0 or high > size:
            d = max(size - (high - low), 0) // 3 - low
            out[k], out[k + 2] = ends[k] + d, ends[k + 2] + d
    return out


def trailers(panel, main, pictures, uids, subpanels, looks, images=None, source=""):
    """(the lines after </VI>, the items they carry). `uids`: the ddo uids the export has an element for;
    `subpanels`: the uids of its sub panels in trailer order; `looks`: the tab control looks with a part."""
    import json
    lines, carried, images = [], set(), images or {}
    sec = main.find("FTAB/Section") if main is not None else None
    fonts = [f for f in sec if f.tag == "Font"] if sec is not None else []
    lead = int(sec.get("Prop3") or 0) if sec is not None else 0
    tabs = set()
    tab_at = {it.el.get("uid"): it.at for it in panel.items if it.kind == "tab"}
    for it in panel.items:
        if it.kind != "tab" or it.page is not None or it.el.get("uid") not in uids:
            continue
        row = next((p for p in parts(it.el) if p.get("class") == "tabArray"), None)
        look = next((p.findtext("rsrcID") for p in parts(it.el) if p.get("class") == "annex"), None)
        if row is None or look not in looks:
            continue
        t, l, b, r = bounds(row)
        line = '<?lvmcp tab uid="%s" size="%d,%d" look="%s"' % (it.el.get("uid"), b - t, r - l, look)
        own = "%s,%s" % (it.el.findtext("objFlags"), row.findtext("objFlags"))
        if own != TAB_FLAGS:
            line += ' flags="%s"' % own + (' width="%s"' % row.findtext("tabWidth") if row.findtext("tabWidth") else "")
        top = bounds(part(it.el, "28"))[0]
        if top != 25:
            line += ' top="%d"' % top
        info = list(it.el.find("tabControlPageInfoArray"))
        buf = next((p.findtext("buf") for p in it.el.iter("SL__arrayElement")
                    if p.get("class") == "multiLabel" and p.find("buf") is not None), "") or ""
        captions = [raw_caption(p) for p in info]
        if lvheap.pylv_to_text(buf) != "(%d)%s" % (len(info), "".join('"%s"' % c for c in captions)):
            line += ' captions="%s"' % attr(json.dumps(captions, ensure_ascii=False))
        colours = [",".join([row.findtext("tabArrayFg") or "", row.findtext("tabArrayBg") or ""])] + [
            ",".join((p.findtext("fg") or "", p.findtext("bg") or "") +
                     ((p.findtext("itemFlags"),) if p.findtext("itemFlags") not in (None, "00") else ())) for p in info]
        lines.append(line + ' colours="%s"?>' % ";".join(colours))
        tabs.add(it.el.get("uid"))
        carried.add(it)
        it.token = it.el.get("uid")
    def draw(it, where_, z, page):
        """The line for a free text or a drawn object, True where one was written."""
        t, l, b, r = bounds(it.el)
        box = numbers((it.at[0], it.at[1], it.at[0] + b - t, it.at[1] + r - l))
        if it.kind == "text" and it.el.find("textRec") is not None:
            rec = it.el.find("textRec")
            raw = raw_text(it.el)
            runs = [x for x in (rec.find("fr") if rec.find("fr") is not None else [])]
            line = '<?lvmcp paneltext%s z="%d" bounds="%s"' % (where_, z, box)
            if len(runs) < 2 and (not runs or not runs[0].findtext("fontofst")
                                  or not int(runs[0].findtext("fontofst"), 16)):
                line += ' text="%s"' % attr(raw)
                style = style_of(fonts, lead, runs[0] if runs else None)
                line += ' style="%s"' % attr(style) if style else ""
            else:
                starts = [int(x.findtext("fontofst") or "0", 16) for x in runs]
                segs = [[raw[:starts[0]], ""]] if starts[0] else []
                for i, x in enumerate(runs):
                    segs.append([raw[starts[i]:starts[i + 1] if i + 1 < len(runs) else None],
                                 style_of(fonts, lead, x)])
                line += ' segments="%s"' % attr(json.dumps(segs, ensure_ascii=False))
            own = ",".join(x or "" for x in (it.el.findtext("objFlags"), rec.findtext("flags"), rec.findtext("mode"),
                                             it.el.findtext("howGrow"), it.el.findtext("image/ImageResID")))
            line += ' record="%s"' % own if own != TEXT_REC else ""
            fill = "%s,%s" % (it.el.findtext("fgColor") or "", it.el.findtext("bgColor") or "")
            lines.append(line + (' colours="%s"' % fill if fill != "%s,%s" % (CLEAR, CLEAR) else "") + "?>")
            carried.add(it)
            it.token = "z%d" % z
            return True
        elif it.kind == "shape" and it.el.get("class") == "cosm" and int(it.el.findtext("image/ImageResID") or 0) in images:
            kind, data = images[int(it.el.findtext("image/ImageResID"))]
            fill = "%s,%s" % (it.el.findtext("fgColor") or "", it.el.findtext("bgColor") or "")
            lines.append('<?lvmcp panelshape%s z="%d" bounds="%s" picture="%s:%s" flags="%s"%s%s?>' % (
                where_, z, box, kind, keep_picture(data), it.el.findtext("objFlags") or "0",
                ' grow="%s"' % it.el.findtext("howGrow") if it.el.findtext("howGrow") else "",
                ' colours="%s"' % fill if fill != "," else ""))
            carried.add(it)
            it.token = "z%d" % z
            return True
        elif it.kind == "shape" and it.el.get("class") == "cosm" \
                and int(it.el.findtext("image/ImageResID") or 1) < 0:
            # LabVIEW's own drawing, by its number; an embedded picture stays a note
            line = pictures.get(it.el.findtext("image/ImageInternalsResID"))
            if it.el.find("image/ImageInternalsResID") is not None and (line is None or " inside=" in where_):
                return False
            if line:
                oy, ox = tab_at.get(page[0], (0, 0)) if page else (0, 0)
                oy, ox = oy + it.at[0], ox + it.at[1]
                ends = [v - (ox if i % 2 else oy) for i, v in enumerate(struct.unpack(">4h", line[4:]))]
                line = ' line="%s:%s"' % (line[:4].hex(), numbers(into_box(ends, b - t, r - l)))
            fill = "%s,%s" % (it.el.findtext("fgColor") or "", it.el.findtext("bgColor") or "")
            lines.append('<?lvmcp panelshape%s z="%d" bounds="%s" image="%s" flags="%s"%s%s%s?>' % (
                where_, z, box, it.el.findtext("image/ImageResID"), it.el.findtext("objFlags") or "0",
                ' grow="%s"' % it.el.findtext("howGrow") if it.el.findtext("howGrow") else "",
                ' colours="%s"' % fill if fill != "," else "", line or ""))
            carried.add(it)
            it.token = "z%d" % z
            return True
        return False

    frames = {}
    for it in panel.items:
        if it.page is None or it.page[0] in tabs:
            frames.setdefault(it.page, []).append(it)
    placed, drawn_inside = [], set()
    for page, items in frames.items():
        where_ = "" if page is None else ' page="%s:%d"' % page
        at, inside, z = [], [], -1
        for it in items:
            before, z = len(carried) + len(at), z + 1       # its place among what is carried
            if it.kind in ("text", "shape") and draw(it, where_, z, page):
                pass
            elif it.kind == "shape" and it.el.get("class") == "cosm" and int(it.el.findtext("image/ImageResID") or 1) < 0:
                z = before - 1
                continue
            elif it.kind in ("control", "tab") and it.el.get("uid") in uids:
                dy, dx = body_offset(it.el)
                at.append("%s:%s" % (it.el.get("uid"), geometry(it.el, (it.at[0] + dy, it.at[1] + dx))))
                # a cluster's fields count from the PANEL, also where it lies on a page: without the tab's own place each
                # round trip moved them by it (2026-12-30, every such cluster of NI's examples)
                oy, ox = tab_at.get(page[0], (0, 0)) if page else (0, 0)
                t, l = bounds(it.el)[:2]
                inside += inner_geometry(it.el, it.el.get("uid"), (t + oy, l + ox))
                it.token = it.el.get("uid")
                radio = any(p.get("class") == "radioClust" for p in [it.el] + parts(it.el))     # an enum in AIXML: nothing to put it into
                for k, own in enumerate(it.el.iter("zPlaneList") if it.kind == "control" and not radio else ()):
                    for n, o in enumerate(own):     # a free text or a box INSIDE a cluster, at its own place in there
                        if o.get("class") in KINDS and o.find("partID") is None:
                            x = Item(KINDS[o.get("class")], o, None, bounds(o)[:2], n)
                            if draw(x, ' inside="%s:%d"' % (it.el.get("uid"), k), n, None):
                                drawn_inside.add(id(o))
            elif it.kind == "subpanel":
                uid = next((p.get("uid") for p in parts(it.el) if p.get("class") == "stdSubPanel"), None)
                if uid in subpanels:
                    it.token = "s%d" % subpanels.index(uid)
                    at.append("%s:%d,%d" % (it.token, it.at[0], it.at[1]))
                    carried.add(it)
            z -= len(carried) + len(at) == before
        if at:
            placed.append('<?lvmcp place%s at="%s"?>' % (where_, " ".join(at + inside)))
    panel.drawn_inside = drawn_inside
    # the places matter where something else on the panel refers to them; without, a document stays as it was
    if not tabs_on():
        carried = {it for it in carried if it.page is None and it.kind != "tab"}
    if any(' picture="' in line for line in lines) and source:
        lines.append('<?lvmcp picturesource from="%s"?>' % attr(source))
    n = 0
    for g in panel.groups:
        own = [m.token for m in g.members if m.token]
        if len(own) > 1 and (g.page is None or tabs_on() and g.page[0] in tabs):
            g.token, n = "g%d" % n, n + 1
            grow = g.el.findtext("howGrow")
            lines.append('<?lvmcp group%s members="%s"%s%s?>' % (
                "" if g.page is None else ' page="%s:%d"' % g.page, " ".join(own),
                ' flags="%s"' % g.el.findtext("objFlags") if g.el.findtext("objFlags") != GROUP_FLAGS else "",
                ' grow="%s"' % grow if grow else ""))
    fits = []
    for i, (p, _, _) in enumerate(pane_offsets(panel.root) if panel.root is not None else []):
        big = p.find("growObj")         # LabVIEW's Fit Control to Pane: the control's ddo, or the sub panel itself
        it = next((it for it in panel.items if big is not None and it.token and it.page is None and (
            it.el.get("uid") == big.get("uid") or any(x.get("uid") == big.get("uid") for x in parts(it.el)))), None)
        if it is not None:
            fits.append("%d:%s" % (i, it.token))
    fits = ' fits="%s"' % " ".join(fits) if fits else ""
    if panel.panes > 1:
        lines.append('<?lvmcp panes objects="%s"%s tree="%s"?>' % (";".join(
            " ".join(it.token for it in panel.items if it.page is None and it.pane == i and it.token)
            for i in range(panel.panes)), fits, bare_tree(panel.root)))
    elif fits:
        lines.append("<?lvmcp panes%s?>" % fits)
    return placed + lines, carried


# ---- the composer's side ---------------------------------------------------------------------------------------

def read_trailers(tail):
    """What the trailers after </VI> say: {"place": [...], "paneltext": [...], ...}, one dict of attributes each."""
    import html
    out = {"place": [], "paneltext": [], "panelshape": [], "tab": [], "picturesource": [], "group": [], "panes": []}
    for m in re.finditer(r"<[?]lvmcp\s+(place|paneltext|panelshape|tab|picturesource|group|panes)\s+(.*?)\s*[?]>", tail, re.S):
        body = m.group(2)
        if re.sub(r'\w+="[^"]*"', "", body).strip():
            raise ValueError("<?lvmcp %s %s?>: write every setting as key=\"value\"" % (m.group(1), body[:80]))
        out[m.group(1)].append({k: html.unescape(v) for k, v in re.findall(r'(\w+)="([^"]*)"', body)})
    if not tabs_on():
        # an enum in the tab control's stead: it and what lay on its pages take the composer's own places
        enums = {a.get("uid") for a in out["tab"]}
        out = {k: [a for a in v if not a.get("page")] for k, v in out.items()}
        out["tab"], out["left"] = [], sorted(enums)
        for a in out["place"]:
            a["at"] = " ".join(x for x in a.get("at", "").split() if x.partition(":")[0] not in enums)
    return out


def ints(text, n, what):
    try:
        v = [int(x) for x in (text or "").split(",")]
    except ValueError:
        v = []
    if len(v) != n:
        raise ValueError("%s=%r is not %d numbers" % (what, text, n))
    return v


def page_of(attrs):
    if not attrs.get("page"):
        return None
    uid, _, i = attrs["page"].partition(":")
    if not i.isdigit():
        raise ValueError("page=%r is not \"<uid of the tab control>:<page from 0>\"" % attrs["page"])
    return uid, int(i)


def sub(parent, tag, text=None, **kw):
    import xml.etree.ElementTree as ET
    e = ET.SubElement(parent, tag, kw)
    e.text = text
    return e


def signed_hex(v):
    """A heap integer in hex: as few bytes as hold it SIGNED (188 is 00BC)."""
    n = 1
    while v >= 1 << (8 * n - 1):
        n += 1
    return "%0*X" % (2 * n, v)


def font_id(c, style):
    """The fontid of the FTAB row for a style, added where the skeleton has none like it."""
    import copy
    want = {"Name": "0", "Prop2": "32768", "Prop3": "33792", "Prop4": "32768"}
    for tok in style.split():
        k, _, v = tok.partition(":")
        if tok == "bold":
            want["Prop4"] = "1000"
        elif k in ("size", "kind", "weight") and v.isdigit():
            want[{"size": "Prop2", "kind": "Prop3", "weight": "Prop4"}[k]] = v
        elif k == "font" and v:
            want["Name"] = v.replace("_", " ")
        elif not (k == "color" and re.fullmatch("[0-9A-Fa-f]{8}", v)):
            raise ValueError("style %r: %r is none of bold, size:<n>, font:<name>, color:<8 hex digits>" % (style, tok))
    sec = c.main.find("FTAB/Section")
    fonts = [f for f in sec if f.tag == "Font"]
    lead = int(sec.get("Prop3") or 0)
    for i, f in enumerate(fonts[lead:]):
        if f.findtext("Name") == want["Name"] and all(f.get(k) == v for k, v in want.items() if k != "Name"):
            return i
    new = copy.deepcopy(next((f for f in fonts[lead:] if f.get("Prop4") == "32768"), fonts[lead]))
    new.find("Name").text = want["Name"]
    for k in ("Prop2", "Prop3", "Prop4"):
        new.set(k, want[k])
    if want["Prop2"] != "32768":
        size = int(want["Prop2"])       # its measured heights: LabVIEW measures again on load
        new.set("Prop6", str(size)), new.set("Prop7", str(size * 16)), new.set("Prop8", str(size * 15))
    elif want["Prop4"] == "1000":
        new.set("Prop7", "216"), new.set("Prop8", "207")
    sec.append(new)
    return len(fonts) - lead


def own_fonts(c, el, fonts):
    """The fonts of a part's texts as numbers of THIS VI. A font is a number into the DONOR's table; `fonts`,
    the part's attribute, says which font each one was."""
    styles = dict(x.split("=", 1) for x in fonts.split(";"))
    for run in el.iter("SL__arrayElement"):
        e = run.find("fontid") if run.get("class") == "fontRun" else None
        if e is None or e.text not in styles:
            continue
        new = font_id(c, styles[e.text])
        if new:
            e.text = str(new)
        else:
            run.remove(e)
            if not len(run):        # an empty run without it: "Could not load front panel"
                run.set("ScopeInfo", "0")


def text_label(c, a):
    import json
    import xml.etree.ElementTree as ET
    given = "segments" in a
    segs = [(str(t), str(s)) for t, s in json.loads(unesc(a["segments"]))] if given else \
        [(unesc(a.get("text", "")), a.get("style", ""))]
    obj, rflags, mode, grow, image = (a.get("record", TEXT_REC).split(",") + [""] * 5)[:5]
    fg, bg = (a.get("colours", "%s,%s" % (CLEAR, CLEAR)).split(",") + [""])[:2]
    lab = ET.Element("SL__arrayElement", {"class": "label", "uid": str(c.alloc())})
    sub(lab, "objFlags", obj or "0")
    if grow:
        sub(lab, "howGrow", grow)
    sub(lab, "bounds", lvheap.fmt_bounds(ints(a.get("bounds"), 4, "bounds")))
    sub(sub(lab, "image", **{"class": "Image"}), "ImageResID", image or "-9")
    if fg:
        sub(lab, "fgColor", fg)
    if bg:
        sub(lab, "bgColor", bg)
    rec = sub(lab, "textRec", **{"class": "textHair"})
    if rflags:
        sub(rec, "flags", rflags)
    if mode:
        sub(rec, "mode", mode)
    sub(rec, "text", '"%s"' % lvheap.lv_text("".join(t for t, _ in segs)))
    sub(rec, "bgColor", CLEAR)
    if len(segs) > 1 or segs[0][1]:
        fr, at = sub(rec, "fr", elements=str(len(segs))), 0
        for t, style in segs:
            run = sub(fr, "SL__arrayElement", **{"class": "fontRun"})
            if at:
                sub(run, "fontofst", signed_hex(at))
            fid = font_id(c, style)
            if fid:
                sub(run, "fontid", str(fid))
            color = next((x[6:] for x in style.split() if x.startswith("color:")), None)
            if color:
                sub(run, "fontcolor", color)
            if not len(run):
                run.set("ScopeInfo", "0")       # an empty one is a scope all the same (NI's 105 of 105), not a leaf
            at += len(lvheap.value_bytes(t))
    return lab


def unesc(s):
    return re.sub(r"\\(\\|[0-9A-Fa-f]{2})", lambda m: "\\" if m.group(1) == "\\" else chr(int(m.group(1), 16)), s)


def shift(picc, dy, dx):
    raw = bytes.fromhex(picc)
    ends = struct.unpack(">4h", raw[4:])
    return (raw[:4] + struct.pack(">4h", *(v + (dx if i % 2 else dy) for i, v in enumerate(ends)))).hex().upper()


LINES = ("-233", "-235", "-501", "-502", "-503", "-504")


def shape(c, a):
    import xml.etree.ElementTree as ET
    if a.get("picture"):
        a = dict(a, image=picture_number(c, a["picture"]))
    elif not re.fullmatch(r"-\d+", a.get("image", "")):
        raise ValueError("image=%r is none of LabVIEW's own drawings (a negative number)" % a.get("image"))
    e = ET.Element("SL__arrayElement", {"class": "cosm", "uid": str(c.alloc())})
    sub(e, "objFlags", a.get("flags") or "1")
    if a.get("grow"):
        sub(e, "howGrow", a["grow"])
    sub(e, "bounds", lvheap.fmt_bounds(ints(a.get("bounds"), 4, "bounds")))
    img = sub(e, "image", **{"class": "Image"})
    sub(img, "ImageResID", a["image"])
    if a.get("line"):
        m = re.fullmatch(r"([0-9A-Fa-f]{8}):(.*)", a["line"])
        if not m:
            raise ValueError("line=%r is not \"<8 hex digits>:<y>,<x>,<y>,<x>\"" % a["line"])
        t, l = bounds(e)[:2]
        ends = [v + (l if i % 2 else t) for i, v in enumerate(ints(m.group(2), 4, "line"))]
        c.piccs = getattr(c, "piccs", None) or {}
        n = max([1] + list(c.piccs)) + 1
        c.piccs[n] = (bytes.fromhex(m.group(1)) + struct.pack(">4h", *ends)).hex().upper()
        sub(img, "ImageInternalsResID", str(n))
    elif a["image"] in LINES:
        raise ValueError("image=%s is a line and needs line=\"<header>:<y>,<x>,<y>,<x>\"" % a["image"])
    for tag, v in zip(("fgColor", "bgColor"), a.get("colours", "").split(",")):
        if v:
            sub(e, tag, v)
    return e


def picture_number(c, ref):
    """The section number in this VI of a picture named `DSIM:<hash>`; "0", an empty box, where it is found nowhere."""
    import aixml2vi
    kind, _, digest = ref.partition(":")
    if kind not in PICTURE_KINDS or not re.fullmatch("[0-9a-f]{16}", digest):
        raise ValueError("picture=%r is not \"DSIM:\" or \"MNGI:\" and 16 hex digits" % ref)
    source = next((unesc(a.get("from", "")) for a in c.panel_given.get("picturesource", [])), None)
    data = find_picture(digest, source, lambda p: lvheap.Bundle(aixml2vi._extract_callee(p)))
    if data is None:
        c.report.append("NOTE: a picture of the front panel (%s) is left out: %s does not hold it any more" % (ref, source or "no file"))
        return "0"
    hx = ("MNGI:" if kind == "MNGI" else "") + data.hex().upper()
    c.images = getattr(c, "images", {})
    n = next((i for i, h in c.images.items() if h == hx), None)
    if n is None:
        n = max([1] + list(c.images)) + 1
        c.images[n] = hx
    return str(n)


def shape_tab(c, ddo, a, labels, selected, text_width):
    """The part's tab control made `labels` pages wide: its size, its row of tabs, one empty page each. The row's
    geometry is LabVIEW's own over the 62 tab controls of NI's examples: a tab is its text + 24 px wide and
    starts 4 px inside the one before; the row ends 2 px behind the last."""
    import copy
    import json
    h, w = ints(a.get("size"), 2, "size")
    top = int(a.get("top", "25"))
    captions = json.loads(unesc(a["captions"])) if a.get("captions") else labels
    if len(captions) != len(labels):
        captions = labels
    own, rowflags = (a.get("flags", TAB_FLAGS).split(",") + [""])[:2]
    colours = [x.split(",") for x in a.get("colours", "").split(";")] if a.get("colours") else []
    selected = selected if 0 <= selected < len(labels) else 0
    row = next(p for p in parts(ddo) if p.get("class") == "tabArray")
    widths = [int(round(text_width(x) * 1.04)) + 1 for x in captions]
    start = sum(x + 20 for x in widths[:selected])
    front = (start, start + widths[selected] + 24)

    def put(e, t, l, b, r):
        e.find("bounds").text = lvheap.fmt_bounds((t, l, b, r))
    ddo.find("objFlags").text = own
    t0, l0 = bounds(ddo)[:2]
    put(ddo, t0, l0, t0 + h, l0 + w)
    row_top = bounds(part(ddo, "28"))[0]     # of the part itself, whose tabs may stand in two rows
    put(part(ddo, "28"), top, 0, h, w)
    put(row, 0, 0, h, w)
    row.find("objFlags").text = rowflags or row.findtext("objFlags")
    pt = {p.findtext("partID"): p for p in parts(row)}
    low = bounds(pt["93"])[2] - row_top      # the look's own overlap of tab and page
    at = pt["99"].find("index")
    if at is not None:
        # the donor's own page, 3 or 7: past the last page LabVIEW 2026 never finished loading the VI (NI's Channel
        # Basics Lesson 3.vi, 2 pages, 2026-12-29). None is the first; NI's 59 are all below the number of pages
        pt["99"].remove(at)
    put(pt["92"], top - 25, front[0], top + low, front[1])
    pt["92"].find("textRec/text").text = '"%s"' % lvheap.lv_text(captions[selected])
    put(pt["90"], top - 25, front[0], top + low, front[1])
    put(pt["93"], top - 25, 0, top + low, sum(x + 20 for x in widths) + 2)
    put(pt["9"], top, 0, h, w)
    put(pt["2"], top - 23, w - 18, top, w)
    put(pt["3"], top - 23, w - 36, top, w - 18)
    put(pt["99"], top, 0, top, 0)
    fr = row.find("frontRow")
    fr.text = "".join("%04X" % (v & 0xFFFF) for v in (top - 23, 0, top, w))
    tw = row.find("tabWidth")
    if tw is not None:
        row.remove(tw)
    if a.get("width"):
        import xml.etree.ElementTree as ET
        tw = ET.Element("tabWidth")
        tw.text = a["width"]
        row.insert(list(row).index(fr), tw)
    if colours and len(colours[0]) == 2:
        for tag, v in zip(("tabArrayFg", "tabArrayBg"), colours[0]):
            if v:
                row.find(tag).text = v

    def rows(lst, fill):
        first = lst[0]
        for x in list(lst):
            lst.remove(x)
        for i in range(len(labels)):
            x = copy.deepcopy(first)
            fill(i, x)
            lst.append(x)
        lst.set("elements", str(len(labels)))

    def info(i, x):
        x.find("caption").text = lvheap.value_bytes(captions[i]).hex().upper()
        if x.find("textWidth") is not None:
            x.find("textWidth").text = signed_hex(widths[i])
        if i + 1 < len(colours):
            # the third is the PAGE's flags; a tab's own are 00 on all 215
            for tag, v in zip(("fg", "bg", "itemFlags")[:3 if x.find("textWidth") is None else 2], colours[i + 1]):
                if v:
                    x.find(tag).text = v
    rows(pt["99"].find("table"), lambda i, x: None)
    rows(row.find("tabArrayTabInfoArray"), info)
    rows(ddo.find("tabControlPageInfoArray"), info)
    rows(ddo.find("pageList"), lambda i, x: x.set("uid", str(c.alloc())))


def absolute(e):
    b = e.find("ddo") if e.find("ddo") is not None else e
    return bounds(b)


def shape_controls(c, given, fps, move):
    """Sizes, the labels' places and the fields of clusters and arrays, innermost first: a field stands in its pane
    before the cluster around it takes its own size."""
    items, c.sized = [], set()
    for a in given["place"]:
        for item in a.get("at", "").split():
            m = GEOMETRY.fullmatch(item)
            if m and not m.group(1) and m.group(2) in fps:
                items.append((m.group(3).split(".")[1:], m))
    for path, m in sorted(items, key=lambda x: -len(x[0])):
        holder, obj = None, fps[m.group(2)].find("ddo")
        for step in path:
            holder, obj = obj, dict(field_objs(obj)).get(step) if obj is not None else None
        if obj is None or obj.get("class") == TAB_CLASS:
            continue                    # another type since
        shape_one(c, obj, m)
        if path and path[-1] != "e" and m.group(4) is not None:
            pane = holder.find("paneHierarchy")
            pt, pl = bounds(pane)[:2]
            h, v = [int(x) for x in (pane.findtext("origin") or "0, 0").strip("() ").split(",")[:2]]
            off = holder.get(c.PANEL_DOC)
            oy, ox = (int(x) for x in off.split(",")) if off else (0, 0)
            dt, dl = lvheap.parse_bounds(pane.findtext("docBounds"))[:2]
            dy, dx = body_offset(obj)
            t, l = bounds(obj)[:2]
            # shown = its place - docBounds + where the document sits (PANEL_DOC) + the pane's corner + origin
            move(obj, int(m.group(4)) - (t + dy - dt + oy + pt + v), int(m.group(5)) - (l + dx - dl + ox + pl + h))


def shape_one(c, obj, m):
    if m.group(6) and size_of(obj) is not None:
        height, width = int(m.group(6)), int(m.group(7))
        scale = next((p for p in parts(obj) if p.get("class") == "scale"), None) if obj.get("class") == "stdSlide" else None
        elem = obj.find("ddo") if obj.get("class") == "indArr" else None
        if elem is not None and id(elem) not in c.sized:
            # an element of another look than the original's: the frame takes whole ones only, an array that ends in a part
            # of one was "Insane {graphics}" (2026-12-28)
            (ft, fl, fb, fr), (t, l, b, r) = bounds(part(obj, "28")), bounds(elem)
            own_h, own_w = size_of(obj)
            edge_h, edge_w = own_h - (fb - ft), own_w - (fr - fl)
            height = max(1, (height - edge_h + 2) // max(1, b - t)) * (b - t) + edge_h
            width = max(1, (width - edge_w + 2) // max(1, r - l)) * (r - l) + edge_w
        if scale is None or (lambda b: b[3] - b[1] > b[2] - b[0])(bounds(scale)) == (width > height):   # else the other way round
            stretch(obj, height, width)
            c.sized.add(id(obj))
        smallest = obj.find("MinButSize")
        if smallest is not None:        # (across, down): the button is DRAWN at this size, whatever its body says
            smallest.text = "(%d, %d)" % (width, height)
    label, inner = part(obj, "16"), obj
    while inner is not None and inner.get("class") == "typeDef":    # the object a typedef holds is boxed as tightly
        at = part(inner, "16")
        inner = part(inner, at.findtext("masterPart")) if at is not None else None
        if inner is not None and inner.get("class") != "typeDef":
            fit_box(inner)
    if m.group(8) is not None:
        put_label(obj, (int(m.group(8)), int(m.group(9))))
    put_loose(obj, m)
    if label is not None and "." in (m.group(3) or "") and id(obj) not in getattr(c, "hidden_labels", ()) and not m.group(3).endswith("e"):
        f = flags(label)
        label.find("objFlags").text = str(f | HIDDEN if m.group(10) else f & ~HIDDEN)
    fit_box(obj)
    show_elements(obj)


def arrange(c, given, move):
    """Everything to its place, all still on the panel itself: what belongs on a page goes there in to_pages,
    once every absolute coordinate inside the objects is final."""
    fps, subs = getattr(c, "fp_by_uid", {}), getattr(c, "subpanel_list", [])
    c.on_page = {}
    c.tokens, c.pane_tree, c.panel_corner = {}, None, (0, 0)
    if not (given["place"] or given["paneltext"] or given["panelshape"]):
        return
    # the places are as SHOWN (Panel._pane); an authored window makes the pane start at (0, 0), the skeleton's
    # own starts under a tool bar, and what is no control counts from there
    pane = c.fp.find("root/paneHierarchy")
    corner = (0, 0) if c.window_geometry else tuple(-x for x in bounds(pane)[:2])
    lies, offsets = {}, []              # what lies in which pane; a pane is a frame of its own
    for a in [a for a in given["panes"][:1] if a.get("tree")]:
        c.pane_tree = tree_of(a.get("tree", ""))
        offsets = pane_offsets(c.pane_tree)
        lies = {t: i for i, own in enumerate(a.get("objects", "").split(";")[:len(offsets)]) for t in own.split()}
        corner = (0, 0)
    c.panel_corner = corner
    tabs = {a.get("uid"): fps[a.get("uid")] for a in given["tab"]
            if a.get("uid") in fps and fps[a.get("uid")].find("ddo").get("class") == TAB_CLASS}

    def frame(page, what, control=True, token=None):
        """(top, left) of the page's tab control, or None where the document has the page no more."""
        if page is None and offsets:
            return tuple(-x for x in offsets[lies.get(token, 0)][1:])
        if page is None:
            return (0, 0) if control else corner
        tab = tabs.get(page[0])
        if tab is None or page[1] >= len(tab.find("ddo/pageList")):
            c.report.append("NOTE: %s was on page %d of the tab control %s, which is gone" % (what, page[1] + 1, page[0]))
            return None
        return bounds(tab.find("ddo"))[:2]
    shape_controls(c, given, fps, move)
    order = {}
    for a in sorted(given["place"], key=lambda a: bool(a.get("page"))):    # the tab controls before their pages
        page = page_of(a)
        for item in a.get("at", "").split():
            m = GEOMETRY.fullmatch(item)
            if not m or (m.group(4) is None and not m.group(3)):
                raise ValueError("place %r is not \"<uid>[.<field>]:<top>,<left>[,s<height>x<width>][,l<top>,<left>][,h][,d<top>,<left>][,g<top>,<left>]\"" % item)
            if m.group(3):
                continue                # done above
            o = (subs[int(m.group(2))] if int(m.group(2)) < len(subs) else None) if m.group(1) else fps.get(m.group(2))
            if o is None:
                continue                # deleted by the edit
            at = frame(page, "a control", o.find("ddo") is not None, m.group(1) + m.group(2))
            if at is None:
                continue
            obj = o.find("ddo") if o.find("ddo") is not None else o
            label = part(obj, "16")
            if label is not None and o.find("ddo") is not None:
                caption = part(obj, "82")
                if m.group(10):
                    label.find("objFlags").text = str(flags(label) | HIDDEN)
                elif id(obj) in getattr(c, "hidden_labels", ()):
                    pass                    # labelVisible="false" on the element says so too
                elif caption is None or flags(caption) & HIDDEN:     # a knob's or a tab control's part hides its label
                    label.find("objFlags").text = str(flags(label) & ~HIDDEN)
                if size_of(obj) is not None:
                    fit_box(obj)
            dy, dx = body_offset(obj) if not m.group(1) else (0, 0)
            t, l = bounds(obj)[:2]
            move(obj, at[0] + int(m.group(4)) - dy - t, at[1] + int(m.group(5)) - dx - l)
            order.setdefault(page, []).append(o)
            c.tokens[page, m.group(1) + m.group(2)] = o
    drawn = []
    for kind, make in (("paneltext", text_label), ("panelshape", shape)):
        for a in given[kind]:
            if a.get("inside"):
                continue                    # into its cluster, once that is laid out (finish)
            page = page_of(a)
            at = frame(page, "a text" if kind == "paneltext" else "a line or box", False, "z" + (a.get("z") or "0"))
            if at is None:
                continue
            e = make(c, a)
            t, l, b, r = bounds(e)
            e.find("bounds").text = lvheap.fmt_bounds((t + at[0], l + at[1], b + at[0], r + at[1]))
            n = e.findtext("image/ImageInternalsResID")
            if page is not None and n:              # a line's ends are the panel's, on a page too
                c.piccs[int(n)] = shift(c.piccs[int(n)], *at)
            order.setdefault(page, [])
            drawn.append((page, int(a.get("z") or 0), e))
            c.tokens[page, "z" + (a.get("z") or "0")] = e
    for page, z, e in sorted(drawn, key=lambda d: d[1]):
        order[page].insert(z, e)
    # controls the edit ADDED go below everything, in the composer's two columns, and in front
    known = {id(o) for objs in order.values() for o in objs}
    c.pane_of = {id(o): lies.get(t, 0) for (p, t), o in c.tokens.items() if p is None}
    new = [o for o in c.pane_z if id(o) not in known]
    low = max([absolute(o)[2] - (0 if o.find("ddo") is not None or p is not None else corner[0])
               for p, objs in order.items() for o in objs if p is not None or not c.pane_of.get(id(o), 0)] or [0])
    y = {}
    for o in reversed(new):
        obj = o.find("ddo") if o.find("ddo") is not None else o
        t, l, b, r = bounds(obj)
        move(obj, y.get(l, low + 16) - t, 0)
        y[l] = y.get(l, low + 16) + max(b - t, 24) + 32
    for o in list(c.pane_z):
        c.pane_z.remove(o)
    for o in new + order.pop(None, []):
        c.pane_z.append(o)
    c.on_page = {(tabs[p[0]].get("uid"), p[1]): objs for p, objs in order.items() if p[0] in tabs}
    for objs in c.on_page.values():
        c.pane_z.extend(objs)           # until to_pages


def to_pages(c):
    """Each page's objects from the panel into the page, placed from the tab control's top left; what is drawn from
    absolute positions inside them stays as it is. A page's own bounds are what its objects cover."""
    holders = {o.get("uid"): o for o in c.pane_z}
    for (uid, i), objs in getattr(c, "on_page", {}).items():
        ddo = holders[uid].find("ddo")
        t, l = bounds(ddo)[:2]
        page = ddo.find("pageList")[i]
        z = page.find("zPlaneList")
        boxes = []
        for o in objs:
            c.pane_z.remove(o)
            z.append(o)
            obj = o.find("ddo") if o.find("ddo") is not None else o
            b = bounds(obj)
            boxes.append((b[0] - t, b[1] - l, b[2] - t, b[3] - l))
            obj.find("bounds").text = lvheap.fmt_bounds(boxes[-1])
        z.set("elements", str(len(z)))
        if boxes:
            page.find("bounds").text = lvheap.fmt_bounds((min(b[0] for b in boxes), min(b[1] for b in boxes),
                                                          max(b[2] for b in boxes), max(b[3] for b in boxes)))
    if getattr(c, "on_page", None):
        c.pane_z.set("elements", str(len(c.pane_z)))    # it counted what is on the pages now: 44 for the 2 left
    if getattr(c, "on_page", None):
        renumber(c)


def renumber(c):
    """The pictures are numbered in HEAP ORDER (renumber_piccs says what happened otherwise), which has just changed."""
    piccs = getattr(c, "piccs", None)
    if piccs:
        refs = [e for heap in (c.fp, c.bd) for e in heap.iter("ImageInternalsResID") if (e.text or "").strip().isdigit()
                and int(e.text) in piccs]
        fresh = {n: piccs[int(e.text)] for n, e in enumerate(refs, start=2)}
        for n, e in enumerate(refs, start=2):
            e.text = str(n)
        c.piccs = fresh


def tree_of(text):
    """What bare_tree packed."""
    import base64
    import zlib
    try:
        root = ET.fromstring(zlib.decompress(base64.b64decode(text)))
        assert root.tag == "paneHierarchy" and pane_offsets(root)
    except Exception:
        raise ValueError("<?lvmcp panes?>: tree= is not the one an export wrote - copy it as it is, or leave the line out")
    return root


def finish(c):
    """The panel's panes and its groups, once every object is in its place and the window has its size."""
    for kind, make in (("paneltext", text_label), ("panelshape", shape)):
        for a in sorted((a for a in c.panel_given.get(kind, []) if a.get("inside")), key=lambda a: int(a.get("z") or 0)):
            uid, _, k = a["inside"].partition(":")
            ddo = next((d for d in c.fp.iter("ddo") if d.get("uid") == uid), None)
            within = list(ddo.iter("zPlaneList")) if ddo is not None else []
            if k.isdigit() and int(k) < len(within):        # fewer: the edit took the cluster or its fields away
                own = within[int(k)]
                own.insert(min(int(a.get("z") or 0), len(own)), make(c, a))
                own.set("elements", str(len(own)))
    tree = getattr(c, "pane_tree", None)
    lists = [c.pane_z] + [p.find("zPlaneList") for o in c.pane_z if o.find("ddo") is not None for p in o.iter("SL__arrayElement")
                          if p.find("zPlaneList") is not None and p.get("class") == "page"]
    if tree is not None:
        for e in [tree] + list(tree.iter()):
            if e.get("uid"):
                e.set("uid", str(c.alloc()))
        root = c.fp.find("root")
        old = root.find("paneHierarchy")
        objs = list(c.pane_z)
        root.insert(list(root).index(old), tree)
        root.remove(old)
        panes = [p for p, _, _ in pane_offsets(tree)]
        lists = lists[1:]
        for i, p in enumerate(panes):
            own = [o for o in objs if c.pane_of.get(id(o), 0) == i]
            z = p.find("zPlaneList")
            if z is None and own:
                z = ET.Element("zPlaneList")
                p.insert(next((k for k, x in enumerate(p) if x.tag in ("image", "paneFlags", "minPaneSize", "origin", "docBounds")),
                              len(p)), z)
            if z is not None:
                z.extend(own)
                z.set("elements", str(len(z)))
                lists.append(z)
        c.pane_z = lists[-1] if lists else c.pane_z
    panes = [p for p, _, _ in pane_offsets(c.fp.find("root/paneHierarchy"))]
    for item in (c.panel_given["panes"][0].get("fits", "") if c.panel_given.get("panes") and getattr(c, "tokens", None) else "").split():
        i, _, token = item.partition(":")
        o = c.tokens.get((None, token))
        if o is None or not i.isdigit() or int(i) >= len(panes):
            continue                    # deleted by the edit
        big = o.find("ddo") if o.find("ddo") is not None else next((p for p in parts(o) if p.get("class") == "stdSubPanel"), o)
        p = panes[int(i)]
        e = ET.Element("growObj", {"uid": big.get("uid")})
        p.insert(list(p).index(p.find("zPlaneList")) + 1, e)
    made = {}
    for i, a in enumerate(c.panel_given.get("group", []) if getattr(c, "tokens", None) else []):
        page = page_of(a)
        objs = {id(o): o for o in (made.get(t) if t[:1] == "g" else c.tokens.get((page, t)) for t in a.get("members", "").split())
                if o is not None}
        home = next((z for z in lists if any(id(o) in objs for o in z)), None)
        own = [o for o in home if id(o) in objs] if home is not None else []
        if len(own) < 2:
            continue                    # the edit took the others away
        # a control's bounds are the shown ones, what is no control counts from the pane's corner (arrange)
        corner = c.panel_corner if page is None else (0, 0)

        def box(o):
            obj = o.find("ddo") if o.find("ddo") is not None else o
            dy, dx = (0, 0) if obj is not o else corner
            t, l, b, r = bounds(obj)
            return obj, (t - dy, l - dx, b - dy, r - dx)
        boxes = [box(o) for o in own]
        t, l, b, r = (f(x[1][k] for x in boxes) for k, f in enumerate((min, min, max, max)))
        g = ET.Element("SL__arrayElement", {"class": "grouper", "uid": str(c.alloc())})
        sub(g, "objFlags", a.get("flags") or GROUP_FLAGS)
        if a.get("grow"):
            sub(g, "howGrow", a["grow"])
        sub(g, "bounds", lvheap.fmt_bounds((t + corner[0], l + corner[1], b + corner[0], r + corner[1])))
        members = sub(g, "partsList", elements=str(len(own)))
        home.insert(list(home).index(own[0]), g)
        for o, (obj, (ot, ol, ob, or_)) in zip(own, boxes):
            home.remove(o)
            obj.find("bounds").text = lvheap.fmt_bounds((ot - t, ol - l, ob - t, or_ - l))
            members.append(o)
        home.set("elements", str(len(home)))
        made["g%d" % i] = g
    if tree is not None or made:
        renumber(c)
