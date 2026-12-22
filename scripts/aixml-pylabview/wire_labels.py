# -*- coding: utf-8 -*-
"""Labels ON WIRES (`<wire> - Visible Items - Label` in LabVIEW), written into a block diagram heap
with no LabVIEW. lvai_set_wire_labels (pylv-set-wire-labels.py) sets them, lvbd_post_layout.py
puts them back on their wires after a layout.

What LabVIEW saves, measured 2026-12-22 on 1 400 of NI's example VIs (docs/diagram-comments.md
section "Wire labels"): the label is a `<label class="label">` INSIDE the `signal`, right after its
termList - in no zPlaneList, attached to nothing. 1 329 wires had one, 95 of them shown.
- objFlags 1507586 shown, 1507594 hidden (bit 0x8, as on every label); partID 16; howGrow 4096;
  a transparent background (01000037);
- bounds in the coordinates of the wire's DIAGRAM, 17 px tall, the top 8 px above the wire's line:
  the text sits centred ON a horizontal run.
"""
import os
import re
import sys
import xml.etree.ElementTree as ET

HERE = os.path.dirname(os.path.abspath(__file__))
for _p in (os.path.dirname(HERE), HERE):
    if _p not in sys.path:
        sys.path.insert(0, _p)
import lvheap  # noqa: E402
import wire_route  # noqa: E402
import lvbd_fan_route as fan  # noqa: E402

SHOWN, HIDDEN_BIT = "1507586", 0x8
HEIGHT, ABOVE_LINE = 17, 8
LONGEST = 24        # characters: one to three words (the user's rule of 2026-12-22; it was 60)
MARGIN = 3              # px kept from an object beside the label
ROOM = 0.06             # the share of a label's box that may be covered: a wire crossing its rim
RIM = 3                 # px at each edge of a label that its text leaves free
TOUCH = 12              # px: a label nearer than this to its wire still reads as the wire's


def width(text):
    """The label's width for its text. LabVIEW's font is proportional: fitted to the 95 labels of
    NI's examples as an upper estimate (0 to 18 px too wide, never too narrow)."""
    w = 0.0
    for c in text:
        w += (3.6 if c in "iljI.,:;'|![]() " else 4.6 if c in "frt-\"*/" else
              9.6 if c in "mwMW%@&+=" or ord(c) > 0x2000 else 8.0 if c.isupper() else 6.4)
    return int(w + 0.5) + 10


def text_of(sig):
    """The label a wire SHOWS, or None."""
    lab = sig.find("label")
    if lab is None or int(lab.findtext("objFlags") or 0) & HIDDEN_BIT:
        return None
    t = lab.findtext("textRec/text") or ""
    return lvheap.pylv_to_text(t.removeprefix('"').removesuffix('"'))


def _overlap(a, b):
    h, w = min(a[2], b[2]) - max(a[0], b[0]), min(a[3], b[3]) - max(a[1], b[1])
    return h * w if h > 0 and w > 0 else 0


def _seg_box(p, q, pad=2):
    return (min(p[0], q[0]) - pad, min(p[1], q[1]) - pad, max(p[0], q[0]) + pad, max(p[1], q[1]) + pad)


class Diagram:
    """One diagram's obstacles and wire lines; labels are put one after the other, each a further
    obstacle for the next."""

    def __init__(self, diag, geo, hot, limit=None):
        self.lines = fan.wire_lines(diag, geo, hot)
        # a structure is an obstacle by its whole box: its frame is another diagram
        self.boxes = [b for o, b in fan.diag_objects(diag) if o.get("class") != "sRN"] + fan.label_boxes(diag)
        self.limit = limit
        self.labels = {}
        for s in diag.find("signalList"):
            if text_of(s) is not None and s.find("label/bounds") is not None:
                self.labels[s.get("uid")] = wire_route._bounds(s.findtext("label/bounds"))
        self.start = dict(self.labels)

    def runs(self, uid):
        """The wire's horizontal runs as (y, left, right), longest first."""
        out = [(p[0], min(p[1], q[1]), max(p[1], q[1])) for p, q in self.lines.get(uid, []) if p[0] == q[0]]
        return sorted(out, key=lambda r: r[1] - r[2])

    def _cost(self, uid, box):
        padded = (box[0], box[1] - MARGIN, box[2], box[3] + MARGIN)
        c = sum(_overlap(padded, b) for b in self.boxes)
        c += sum(_overlap(padded, b) for u, b in self.labels.items() if u != uid)
        text = (box[0] + RIM, box[1] + RIM, box[2] - RIM, box[3] - RIM)
        for u, segs in self.lines.items():
            if u != uid:
                c += sum(_overlap(box, _seg_box(p, q)) for p, q in segs)
                # ROOM is for the rim. A wire straight down through the text covers no more of a long label
                # than that, and strikes a letter out ("ATM Session" of the ATM main VI, 2026-12-22)
                c += sum(HEIGHT * (box[3] - box[1]) for p, q in segs if _overlap(text, _seg_box(p, q, 1)))
        if self.limit is not None:
            # outside the frame that clips the diagram
            t, l, b, r = self.limit
            inside = _overlap(box, self.limit)
            c += 4 * ((box[2] - box[0]) * (box[3] - box[1]) - inside)
        elif box[1] < -30000 or box[0] < -30000:
            c += 10 ** 6
        return c

    def seat(self, uid, w):
        """-> (bounds, on_wire, room) for a label w px wide, or None when the wire's lines are not
        known. ON the longest horizontal run that holds it clear of everything; else directly above
        or below a run, or beside a vertical one; else the spot that covers least (`room` False)."""
        segs = self.lines.get(uid)
        if not segs:
            return None
        spots = []                                      # (rank, run length, distance off the middle, y, x)
        for y, left, right in self.runs(uid):
            mid = (left + right - w) / 2.0
            lo, hi = left + MARGIN, right - MARGIN - w
            for x in range(lo, hi + 1, 4) if hi >= lo else [int(mid)]:
                spots.append((0 if hi >= lo else 1, right - left, abs(x - mid), y - ABOVE_LINE, x))
            for x in range(left - w + 12, right - 11, 4) if right - left > 12 else [int(mid)]:
                for rank, dy in ((2, -HEIGHT - 3), (3, 4)):
                    spots.append((rank, right - left, abs(x - mid), y + dy, x))
        for p, q in segs:
            if p[1] == q[1] and abs(p[0] - q[0]) >= HEIGHT:
                top, bottom = min(p[0], q[0]), max(p[0], q[0])
                mid = (top + bottom - HEIGHT) / 2.0
                for y in range(top, bottom - HEIGHT + 1, 4):
                    for rank, x in ((4, p[1] + 5), (5, p[1] - 5 - w)):
                        spots.append((rank, bottom - top, abs(y - mid), y, x))
        if not spots:
            p, q = max(segs, key=lambda s: abs(s[0][0] - s[1][0]))
            spots.append((2, 0, 0, (p[0] + q[0] - HEIGHT) // 2, p[1] + 5))
        best = None
        for rank, run, off, y, x in spots:
            box = (y, x, y + HEIGHT, x + w)
            cost = self._cost(uid, box)
            room = cost <= ROOM * HEIGHT * w
            key = (not room, rank if room else cost, -run if room else 0, off)
            if best is None or key < best[0]:
                best = (key, box, rank < 2, room)
        return best[1], best[2], best[3]

    def on_wire(self, uid, box):
        """Whether a label still lies at its wire: within TOUCH px of one of its lines."""
        near = (box[0] - TOUCH, box[1] - TOUCH, box[2] + TOUCH, box[3] + TOUCH)
        segs = self.lines.get(uid)
        return segs is None or any(_overlap(near, _seg_box(p, q)) for p, q in segs)


def diagrams(root, parts=None):
    """(diag element, Diagram) of every diagram that holds wires, made when asked for."""
    geo = wire_route.Geometry(root)
    hot = wire_route.Hotpoints(parts or os.path.join(HERE, "parts"))
    parent = {c: p for p in root.iter() for c in p}
    for d in root.iter():
        if d.get("class") != "diag" or d.find("signalList") is None:
            continue
        lst = parent.get(d)
        owner = parent.get(lst) if lst is not None and lst.tag == "diagramList" else None
        limit = None
        if owner is not None and owner.findtext("bounds"):
            t, l, b, r = wire_route._bounds(owner.findtext("bounds"))
            limit = (0, 0, b - t, r - l)
        yield d, (lambda d=d, limit=limit: Diagram(d, geo, hot, limit))


def put(sig, text, bounds, uid):
    """Give the signal a shown label, as LabVIEW writes one; an existing label - LabVIEW saves a
    hidden one for many wires - is shown and rewritten, its uid and font kept. -> its uid"""
    lab = sig.find("label")
    if lab is None:
        lab = ET.Element("label", {"class": "label", "uid": str(uid)})
        for tag, value in (("objFlags", SHOWN), ("partID", "16"), ("howGrow", "4096"), ("bounds", "")):
            ET.SubElement(lab, tag).text = value
        ET.SubElement(ET.SubElement(lab, "image", {"class": "Image"}), "ImageResID").text = "-619"
        ET.SubElement(lab, "fgColor").text = "01000000"
        ET.SubElement(lab, "bgColor").text = "01000037"
        rec = ET.SubElement(lab, "textRec", {"class": "textHair"})
        for tag, value in (("mode", "8471556"), ("text", ""), ("view", "(0, 2, 0, 0)"), ("bgColor", "01000000")):
            ET.SubElement(rec, tag).text = value
        sig.insert(list(sig).index(sig.find("termList")) + 1, lab)
    lab.find("objFlags").text = str(int(lab.findtext("objFlags") or 0) & ~HIDDEN_BIT)
    lab.find("bounds").text = lvheap.fmt_bounds(bounds)
    lab.find("textRec/text").text = '"%s"' % lvheap.lv_text(text)
    return lab.get("uid")


def reseat_text(text):
    """(heap text, labels moved): every shown wire label the layout left away from its wire, or on
    an object while a free spot exists, is seated again. Patched as TEXT - only <bounds> change."""
    if not re.search(r'class="signal"', text):
        return text, 0
    root = ET.fromstring(text.encode("utf-8"))
    moved = {}
    for d, make in diagrams(root):
        shown = [s for s in d.find("signalList") if text_of(s) is not None and s.findtext("label/bounds")]
        if not shown:
            continue
        dia = make()
        for s in shown:
            uid = s.get("uid")
            old = dia.labels[uid]
            if dia.on_wire(uid, old) and dia._cost(uid, old) <= ROOM * HEIGHT * (old[3] - old[1]):
                continue
            spot = dia.seat(uid, old[3] - old[1])
            if spot is None or (dia.on_wire(uid, old) and not spot[2]):
                continue
            new = spot[0][:2] + (spot[0][0] + old[2] - old[0], spot[0][3])
            if new != old:
                dia.labels[uid] = new
                moved[s.find("label").get("uid")] = new
    for uid, b in moved.items():
        text, n = re.subn(r'(<label class="label" uid="%s">(?:(?!</label>).)*?<bounds>)\([-0-9, ]+\)' % uid,
                          lambda m: m.group(1) + lvheap.fmt_bounds(b), text, count=1, flags=re.S)
        if n != 1:
            raise SystemExit("wire label %s: bounds not found" % uid)
    return text, len(moved)
