#!/usr/bin/env python3
"""lvbd_fan_route.py - give the wires of a CONSTANT FAN their own non-crossing geometry.

    python -I lvbd_fan_route.py <BDHb.xml> [<parts dir>]

A constant fan is two or more two-ended wires from constants into one node - the column
constants of an Index Array, an assert's Expected and Label. Constants stand 17 px and more
apart while the terminals they feed are 8 px apart, so every wire needs a vertical of its own,
and LabVIEW's Clean Up Wire lays each one out alone and may put them in an order that crosses
(Find Account's column 2 and column 3, 2026-10-18). This writes each wire's compressedWireTable
as east, vertical, east, the verticals staggered across the gap: where the fan rises the lower
constant turns farther right, where it falls the upper one does.

A second pass takes every other two-ended wire LabVIEW's router drew the long way - a segment
west, or at least DETOUR px longer than the plain step between its ends - and gives it the plain
step where one exists: out, one vertical, in, past no object of its diagram, crossing other wires
if it must. The user's rule of 2026-10-19: rather a crossing than a wire running back. In DQMH's
Bank Main.vi the `wait for reply` wires ran down to the frame's bottom border and back up, the
passed-through refnums jumped over a node, and the Message Queue went round a Bundle By Name.

Run it AFTER lvai_layout_diagram has saved the VI - the layout's own Clean Up Wire replaces every
table - on a heap extracted from a VI LabVIEW does not hold, then rebuild. Hotpoints and the
table format are the composer's (wire_route.py, FINDINGS section 4). Edits table text only.
"""
import collections
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "aixml-pylabview"))
sys.path.insert(0, HERE)            # lvbd_tree_route: python -I leaves the script's folder out
import xml.etree.ElementTree as ET  # noqa: E402
import wire_route  # noqa: E402

MIN_STEP = 4
# the first vertical stands this far right of the constants' hotpoints (7 px in from their edge):
# at the hotpoint itself column 1's wire turned up against its constant's border
CLEAR = 6
# a wire this much longer than the plain step between its ends went round something
DETOUR = 40
# how far a rerouted wire keeps off every object of its diagram
MARGIN = 3
SINK_CLEAR = 10  # px a vertical keeps from the node it runs into, where the gap has the room


def _sink_end(sx, kx):
    """The last column a vertical may take before the sink at kx: SINK_CLEAR px off it, less
    where the gap is short (a third of it), never nearer than MARGIN + 2 (the user's review,
    2026-12-03: the error fan ran 5 px beside the VIs it feeds)."""
    return kx - max(MARGIN + 2, min(SINK_CLEAR, (kx - sx) // 3))
# and how much farther off a control terminal (7s)
TERM_CLEAR = 6

E, S, W, N = (0, 1), (1, 0), (0, -1), (-1, 0)          # (dy, dx), as lvbd_backward_wires.py
START = {0x08: E, 0x02: W, 0x01: N, 0x04: S}


def _segments(hexs):
    """[(direction, length or None)] of a TWO-ended table, or None."""
    try:
        b = bytes.fromhex(hexs)
    except ValueError:
        return None
    if len(b) < 2 or b[1] not in START:
        return None
    n, d = b[0], START[b[1]]
    dirs = list(b[2:2 + n - 2])
    rest, lens, i = b[2 + n - 2:], [], 0
    while i < len(rest):
        if rest[i] == 0xFF:
            lens.append(int.from_bytes(rest[i + 1:i + 3], "big"))
            i += 3
        else:
            lens.append(rest[i])
            i += 1
    if len(lens) != n - 2:
        return None
    segs = []
    for k in range(n - 1):
        if k > 0 and k - 1 < len(dirs):
            if d in (E, W):
                d = S if dirs[k - 1] == 0 else N
            else:
                d = E if dirs[k - 1] == 0 else W
        segs.append((d, lens[k] if k < len(lens) else None))
    return segs


def _bounds_of(x):
    b = x.findtext("bounds")
    if not b and x.find("ddo") is not None:
        b = x.find("ddo").findtext("bounds")
    return wire_route._bounds(b) if b else None


def diag_objects(diag):
    """[(element, bounds)] of everything a wire must keep off in one diagram: its objects, and
    its CONSTANTS. LabVIEW keeps a diagram's objects in zPlaneList (the composer in nodeList), but
    a constant in a file LabVIEW saved is no object there: it is a term of the diagram's own sRN
    node, its ddo carrying the bounds. Left out until 2026-12-01, a rewritten wire ran straight
    through the message constant in Main.vi's Error frame (ATM_20261118_kalt2)."""
    objects = []
    for lst in (diag.find("zPlaneList"), diag.find("nodeList")):
        for x in lst if lst is not None else []:
            b = _bounds_of(x) if x.get("class") not in (None, "signal") else None
            if b is not None and all(x is not o for o, _ in objects):
                objects.append((x, b))
    nl = diag.find("nodeList")
    for srn in nl if nl is not None else []:
        if srn.get("class") != "sRN" or srn.find("termList") is None:
            continue
        for t in srn.find("termList"):
            # a control terminal is a term of the diagram's sRN too, with bounds of its own: left
            # out until 2026-12-01, Start Session's error in wire climbed straight through Session
            # in (the user's review, docs/diagram-layout.md 7s)
            if t.get("class") == "fPTerm" and t.findtext("bounds") and all(t is not o for o, _ in objects):
                objects.append((t, wire_route._bounds(t.findtext("bounds"))))
                continue
            dco = t.find("dco")
            ddo = dco.find("ddo") if dco is not None and dco.get("class") == "bDConstDCO" else None
            b = ddo.findtext("bounds") if ddo is not None else None
            if b and all(ddo is not o for o, _ in objects):
                objects.append((ddo, wire_route._bounds(b)))
    return objects


def clear_of(x, b):
    """The box the SPREAD step keeps a wire off: a control terminal's counts TERM_CLEAR px
    wider, since a wire 3 px beside one still read as touching it. The detour pass uses the
    terminal's body, for "through" and for new routes alike: terminals of one column share a
    right edge and the wire from one climbs past the next on it. Widened there, Test Account
    Manager API's four terminal wires into a column of subVIs found no lanes, and LabVIEW
    repaired one rewritten route into a backward wire (2026-12-01)."""
    if (x.get("class") or x.tag) != "fPTerm":
        return b
    return (b[0] - TERM_CLEAR, b[1] - TERM_CLEAR, b[2] + TERM_CLEAR, b[3] + TERM_CLEAR)


def label_boxes(diag):
    """Bounds of the VISIBLE labels of a diagram's objects - a terminal's name, a subVI's label.
    A label's bounds are relative to its owner's corner; objFlags bit 0x8 hides it. The spread
    pass ran the ATM consumer loop's Right Menu wire through its indicator's label (2026-12-01)."""
    out = []
    items = [x for lst in (diag.find("zPlaneList"), diag.find("nodeList")) for x in (lst if lst is not None else [])]
    # a terminal is a term of the diagram's own sRN node, as a constant is (diag_objects)
    items += [t for srn in items if srn.get("class") == "sRN" and srn.find("termList") is not None
              for t in srn.find("termList") if t.get("class") == "fPTerm"]
    for x in items:
        lab, b = x.find("label"), _bounds_of(x)
        if lab is None or b is None or not lab.findtext("bounds"):
            continue
        if int(lab.findtext("objFlags") or "0") & 0x8:
            continue
        t, l, bb, r = wire_route._bounds(lab.findtext("bounds"))
        box = (b[0] + t, b[1] + l, b[0] + bb, b[1] + r)
        if box not in out:
            out.append(box)
    return out


def crosses(segs, src, snk, blocked):
    """True when the drawn two-ended route runs THROUGH an object (blocked(a, b) on a segment
    from point a to point b, (y, x)). The last segment's length is implied by the sink. Found on
    ATM_20261118_kalt2's Main.vi, 2026-12-01: a plain step this pass had written while it did not
    see constants ran straight through the Error frame's message constant."""
    y, x = src
    pts = [(y, x)]
    for k, (d, L) in enumerate(segs):
        if L is None:
            L = abs(snk[1] - x) if d in (E, W) else abs(snk[0] - y)
        y, x = y + d[0] * L, x + d[1] * L
        pts.append((y, x))
    return any(blocked(a, b) for a, b in zip(pts, pts[1:]))


ALONG = 5       # px: two parallel centre lines this close read as one (an error cluster wire is ~5 px wide)
ALONG_MIN = 4   # px of shared run that counts as one wire drawn ON another


def _path(segs, src, snk):
    """The points of a two-ended route from src, the last length implied by the sink."""
    y, x = src
    pts = [(y, x)]
    for d, L in segs:
        if L is None:
            L = abs(snk[1] - x) if d in (E, W) else abs(snk[0] - y)
        y, x = y + d[0] * L, x + d[1] * L
        pts.append((y, x))
    return pts


def wire_lines(diag, geo, hot):
    """{signal uid: [((y1, x1), (y2, x2))]} - where every wire of the diagram is drawn, read
    from its table: a two-ended wire from its first end's hotpoint, a fan-out placed by matching
    its ends to their terminals (lvbd_tree_route.match). Wires whose ends are unknown are left out."""
    import lvbd_tree_route as tr
    out = {}
    sl = diag.find("signalList")
    for sig in sl if sl is not None else []:
        tl, t = sig.find("termList"), (sig.findtext("compressedWireTable") or "").strip()
        if tl is None or not t:
            continue
        rects = [geo.rect(x.get("uid")) for x in tl]
        if None in rects:
            continue
        lines = None
        if len(tl) == 2:
            segs = _segments(t)
            if segs:
                pts = _path(segs, hot.of(*rects[0]), hot.of(*rects[1]))
                lines = list(zip(pts, pts[1:]))
        else:
            found = tree_lines(t, [hot.of(*r) for r in rects])
            lines = found
        if lines:
            out[sig.get("uid")] = lines
    return out


def tree_lines(table, ests):
    """Absolute segments of a fan-out table, placed by its ends' estimated hotpoints, or None."""
    import lvbd_tree_route as tr
    import lvbd_fanout_audit as audit
    found = audit.tree_points(table)
    sinks = wire_route.wire_tree.walk(table)
    if not found or not sinks:
        return None
    m = tr.match(None, sinks, ests)
    if m is None:
        return None
    ay, ax = m[2]
    return [((a[0] + ay, a[1] + ax), (b[0] + ay, b[1] + ax)) for a, b in found[0] if a != b]


EXTRA_MAX = 30  # px: how much longer than the plain step a route round an object may be
# A wire's run closer than BORDER px to the bottom of its frame, over more than BORDER_RUN px, runs
# along the border: the user's rule of 2026-12-02 (7u). The ATM producer's queue and error wires
# dropped beside the Event Data Node and ran 450 px along the event structure's bottom
BORDER = 18
BORDER_RUN = 40
ON_WIRE = 1     # px: an EXISTING route this close to another wire, over ON_WIRE_RUN px, lies ON it
ON_WIRE_RUN = 20
# what an EXISTING route may not run through: a constant, a node, a subVI. Not an Event Data Node
# (LabVIEW takes border wires over it), a structure (a wire across a sequence) or a label - on
# ATM_20261118_kalt2 those were 32 of 60 hits and their reroutes only added bends (2026-12-01)
SOLID = ("bDConstDCO", "fPTerm", "stdString", "stdNum", "stdBool", "stdClust", "indArr", "stdPath", "prim",
         "iUse", "polyIUse", "propNode", "invokeNode", "typeDef", "nMux", "mux", "dynIUse")


def along(a, b, lines, own, tol=ALONG, run=ALONG_MIN):
    """True when the segment a-b runs ON a segment of another wire: parallel, within ALONG px,
    sharing more than ALONG_MIN px. Crossings are allowed (the rule of 2026-10-19); a wire laid
    on another reads as one wire - a purple refnum on Main.vi's error wire, 2026-12-01."""
    (y1, x1), (y2, x2) = a, b
    horiz = y1 == y2
    lo, hi = (min(x1, x2), max(x1, x2)) if horiz else (min(y1, y2), max(y1, y2))
    for uid, segs in lines.items():
        if uid == own:
            continue
        for (p, q) in segs:
            if horiz and p[0] == q[0] and abs(p[0] - y1) <= tol:
                if min(hi, max(p[1], q[1])) - max(lo, min(p[1], q[1])) > run:
                    return True
            if not horiz and p[1] == q[1] and abs(p[1] - x1) <= tol:
                if min(hi, max(p[0], q[0])) - max(lo, min(p[0], q[0])) > run:
                    return True
    return False


def seg_index(lines, own):
    """The segments of every wire but `own`, by their line: horizontals by y, verticals by x, each
    (lo, hi). along() over this index answers what along() over `lines` answers, looking only at
    the few lines within its tolerance instead of every segment of the diagram (2026-12-02: 933 000
    calls of along() took 30 of 60 s on Cold_10's ATM Scaffold.vi)."""
    h, v = collections.defaultdict(list), collections.defaultdict(list)
    for uid, segs in lines.items():
        if uid == own:
            continue
        for p, q in segs:
            if p[0] == q[0]:
                h[p[0]].append((min(p[1], q[1]), max(p[1], q[1])))
            if p[1] == q[1]:
                v[p[1]].append((min(p[0], q[0]), max(p[0], q[0])))
    return h, v


def along_ix(a, b, ix, tol=ALONG, run=ALONG_MIN):
    """along() over a seg_index."""
    (y1, x1), (y2, x2) = a, b
    if y1 == y2:
        lo, hi = (x1, x2) if x1 <= x2 else (x2, x1)
        table, at = ix[0], y1
    else:
        lo, hi = (y1, y2) if y1 <= y2 else (y2, y1)
        table, at = ix[1], x1
    for k in range(at - tol, at + tol + 1):
        for l, h in table.get(k, ()):
            if (hi if hi < h else h) - (lo if lo > l else l) > run:
                return True
    return False


def line_test(boxes, ix, margin=MARGIN, tol=ALONG, run=ALONG_MIN):
    """blocked(x1, y1, x2, y2) for an upright or level segment: within margin of a box, or along a wire of a
    seg_index. What lies on a line is gathered once, with the first segment on it: the passes try a column
    or a row at many lengths, and 5.6 million such tests over all boxes were half of this step's time over the
    ATM project (2026-12-23)."""
    rows, cols = {}, {}

    def blocked(x1, y1, x2, y2):
        if y1 == y2:
            got = rows.get(y1)
            if got is None:
                got = rows[y1] = ([(l - margin, r + margin) for t, l, bb, r in boxes if t - margin < y1 < bb + margin],
                                  [s for k in range(y1 - tol, y1 + tol + 1) for s in ix[0].get(k, ()) if s[1] - s[0] > run])
            lo, hi = (x1, x2) if x1 <= x2 else (x2, x1)
        else:
            got = cols.get(x1)
            if got is None:
                got = cols[x1] = ([(t - margin, bb + margin) for t, l, bb, r in boxes if l - margin < x1 < r + margin],
                                  [s for k in range(x1 - tol, x1 + tol + 1) for s in ix[1].get(k, ()) if s[1] - s[0] > run])
            lo, hi = (y1, y2) if y1 <= y2 else (y2, y1)
        for a, b in got[0]:
            if a < hi and lo < b:
                return True
        if hi - lo > run:
            for a, b in got[1]:
                if (hi if hi < b else b) - (lo if lo > a else a) > run:
                    return True
        return False
    return blocked


WHY = collections.Counter()      # why the detour pass rewrote each wire

# Two wires drawn closer than CLOSE px side by side over more than CLOSE_RUN px read as a doubled
# wire (the user's rule of 2026-12-01, Error Reported's Error frame: Broadcast's error out dropped
# to Merge Errors' second input right after its node and ran 6 px over the error rail across the
# whole frame, and LabVIEW took the rail down beside it). A straight wire is never moved for it:
# terminals stacked at the 8 px terminal pitch give straight wires 8 px apart, a bus on purpose.
CLOSE = 12
CLOSE_RUN = 20
CLOSE_GAIN = 40     # px of close run a reroute has to remove
CLOSE_EXTRA = 60    # px a wire may grow for it


def close_run(pts, lines, skip):
    """px of the route through pts that runs beside another wire, closer than CLOSE px, counting
    only side-by-side stretches longer than CLOSE_RUN. skip: wire uids left out."""
    total = 0
    for (y1, x1), (y2, x2) in zip(pts, pts[1:]):
        horiz = y1 == y2
        if (y1, x1) == (y2, x2):
            continue
        lo, hi = (min(x1, x2), max(x1, x2)) if horiz else (min(y1, y2), max(y1, y2))
        for uid, segs in lines.items():
            if uid in skip:
                continue
            for p, q in segs:
                if horiz and p[0] == q[0] and abs(p[0] - y1) < CLOSE:
                    run = min(hi, max(p[1], q[1])) - max(lo, min(p[1], q[1]))
                elif not horiz and p[1] == q[1] and p[0] != q[0] and abs(p[1] - x1) < CLOSE:
                    run = min(hi, max(p[0], q[0])) - max(lo, min(p[0], q[0]))
                else:
                    continue
                if run > CLOSE_RUN:
                    total += run
    return total


def frame_bottom(diag, parent, objects):
    """The bottom of a frame's content area in the frame's own coordinates, which start at the
    structure's top: contRect's bottom less the structure's top. Measured 2026-12-02 on the ATM
    producer's event frame (179; its Event Data Node ends at 172, 7 px over the border) and on
    Error Reported's case (270; a wire at 269). None for the top level, or where an object
    reaches below it."""
    owner = parent.get(parent.get(diag)) if parent.get(diag) is not None else None
    if owner is None or not owner.findtext("contRect") or not owner.findtext("bounds"):
        return None
    bottom = wire_route._bounds(owner.findtext("contRect"))[2] - wire_route._bounds(owner.findtext("bounds"))[0]
    if any(b[2] > bottom + 2 for _, b in objects):
        return None
    return bottom


def interior(objects, lines):
    """(top, bottom) a rerouted wire stays between: what the diagram already holds, objects and
    wires. A frame's contRect does not give it - wires of ATM's Error frame ran 5 px below its
    height - and past what is there a run may leave the frame."""
    ys = [b[0] for _, b in objects] + [b[2] for _, b in objects]
    ys += [p[0] for segs in lines.values() for s in segs for p in s]
    return (min(ys), max(ys)) if ys else None


def _last_true(lo, hi, ok):
    """The last v in [lo, hi) with ok(v), where ok holds up to some v and fails from there on;
    lo - 1 when it holds nowhere. A segment that grows with v is blocked from where it first is."""
    if lo >= hi or not ok(lo):
        return lo - 1
    a, b = lo, hi - 1                  # ok(a); find the last
    while a < b:
        m = (a + b + 1) // 2
        if ok(m):
            a = m
        else:
            b = m - 1
    return a


def routes(sx, sy, kx, ky, blocked, limits):
    """Every plain route from (sy, sx) to (ky, kx) that blocked() lets through, as (table, points):
    straight, one vertical at any column, or two verticals with a run at another height between,
    each vertical as near its own end as it may stand.
    blocked() of a longer segment holds wherever it holds for a part of it, so the first run is
    free up to some column and the last from some column on: both are found once, by halving, and
    only the columns between are tried - the same routes in the same order as trying each column
    (2026-12-02: three blocked() calls a column made the spread step 91 % of the router's time)."""
    if ky == sy and not blocked(sx + 1, sy, kx - 1, sy):
        yield "0208", [(sy, sx), (ky, kx)]
    dy = ky - sy
    start, end = sx + MARGIN + 3, _sink_end(sx, kx)
    first_max = _last_true(start, end, lambda v: not blocked(sx + 1, sy, v, sy))
    # the last run is free from some column ON, up to the last column `end` itself, which the
    # second vertical of a two-vertical route may take: the mirrored test, counted from `end`
    last_min = end - _last_true(0, end - start + 1, lambda k: not blocked(end - k, ky, kx - 1, ky))
    if ky != sy:
        for vx in range(max(start, last_min), min(end, first_max + 1)):
            if not blocked(vx, sy, vx, ky):
                yield ("0408%02X00%s%s" % (1 if dy < 0 else 0, wire_route._len(vx - sx), wire_route._len(abs(dy))),
                       [(sy, sx), (sy, vx), (ky, vx), (ky, kx)])
    lo, hi = min(sy, ky) - 80, max(sy, ky) + 80
    if limits:
        lo, hi = max(lo, limits[0]), min(hi, limits[1])
    end1 = _sink_end(sx, kx) - 4
    for ym in range(lo, hi + 1, 2):
        if ym in (sy, ky):
            continue
        v1 = next((v for v in range(start, min(end1, first_max + 1)) if not blocked(v, sy, v, ym)), None)
        if v1 is None:
            continue
        # the run at ym grows to the right: free up to some column
        mid_max = _last_true(v1 + 4, end + 1, lambda v: not blocked(v1, ym, v, ym))
        v2 = next((v for v in range(min(end, mid_max), max(v1 + 4, last_min) - 1, -1)
                   if not blocked(v, ym, v, ky)), None)
        if v2 is None:
            continue
        yield ("0608%02X00%02X00%s%s%s%s" % (1 if ym < sy else 0, 1 if ky < ym else 0,
                                            wire_route._len(v1 - sx), wire_route._len(abs(ym - sy)),
                                            wire_route._len(v2 - v1), wire_route._len(abs(ky - ym))),
               [(sy, sx), (sy, v1), (ym, v1), (ym, v2), (ky, v2), (ky, kx)])


def _cross(pa, pb):
    """True when the routes through pa and pb cross: a horizontal of one passes through a
    vertical of the other, away from both segments' ends."""
    def segs(p):
        return [(a, b) for a, b in zip(p, p[1:]) if a != b]
    for s, t in ((segs(pa), segs(pb)), (segs(pb), segs(pa))):
        for (h1, h2) in s:
            if h1[0] != h2[0]:
                continue
            for (v1, v2) in t:
                if v1[1] != v2[1]:
                    continue
                if (min(h1[1], h2[1]) < v1[1] < max(h1[1], h2[1])
                        and min(v1[0], v2[0]) < h1[0] < max(v1[0], v2[0])):
                    return True
    return False


def level_and_upright(lines, skip):
    """The segments of every wire but those of skip, as ([(y, lo, hi)], [(x, lo, hi)])."""
    h, v = [], []
    for uid, segs in lines.items():
        if uid in skip:
            continue
        for p, q in segs:
            if p[0] == q[0]:
                h.append((p[0], min(p[1], q[1]), max(p[1], q[1])))
            elif p[1] == q[1]:
                v.append((p[1], min(p[0], q[0]), max(p[0], q[0])))
    return h, v


def close_run_of(pts, h, v):
    """close_run() over level_and_upright()."""
    total = 0
    for (y1, x1), (y2, x2) in zip(pts, pts[1:]):
        if y1 == y2:
            if x1 == x2:
                continue
            at, table, lo, hi = y1, h, min(x1, x2), max(x1, x2)
        else:
            at, table, lo, hi = x1, v, min(y1, y2), max(y1, y2)
        if hi - lo <= CLOSE_RUN:
            continue
        for k, a, b in table:
            if -CLOSE < k - at < CLOSE:
                run = (hi if hi < b else b) - (lo if lo > a else a)
                if run > CLOSE_RUN:
                    total += run
    return total


def _length(pts):
    return sum(abs(a[0] - b[0]) + abs(a[1] - b[1]) for a, b in zip(pts, pts[1:]))


def spread(diag, parent, objects, lines, wires, tables):
    """Move apart two two-ended wires that run closer than CLOSE px side by side. wires: {uid:
    (ends, source point, sink point)}. Each close pair is rerouted in both orders - the first
    wire with the second out of the way, then the second round it - and the order that leaves
    the least close run is taken, when it removes CLOSE_GAIN px, adds no bend to the pair and
    lets neither wire grow by more than CLOSE_EXTRA px. Bends count as in a table."""
    limits = interior(objects, lines)
    labels = label_boxes(diag)

    def blocker(uid, others):
        ends = wires[uid][0]
        boxes = [clear_of(x, b) for x, b in objects if not any(_holds(b, e[0]) for e in ends)] + labels
        taken = line_test(boxes, seg_index(others, uid))
        # the node the wire runs into: its hotpoint is the middle of the terminal, 50 px inside a
        # Bundle By Name, and a vertical short of it stood IN the node (the ATM's references,
        # 2026-12-17)
        into = [b for x, b in objects if _holds(b, ends[1][0])] if len(ends) > 1 else []

        def blocked(x1, y1, x2, y2):
            if x1 == x2 and any(l - MARGIN < x1 < r for t, l, bb, r in into):
                return True
            return taken(x1, y1, x2, y2)
        return blocked

    def best(uid, others):
        (sy, sx), (ky, kx) = wires[uid][1], wires[uid][2]
        if kx - sx < 2 * MARGIN + 6:
            return None
        found = None
        beside = level_and_upright(others, {uid})
        # each other wire as _cross reads it: from its first point through every segment's end
        across = [level_and_upright({u: list(zip(p, p[1:]))}, ()) for u, p in
                  ((u, [sg[0][0]] + [q for _, q in sg]) for u, sg in others.items() if u != uid)]

        def crossed(pts):
            own_h, own_v = level_and_upright({None: list(zip(pts, pts[1:]))}, ())
            return sum(1 for h, v in across
                       if any(lo < x < hi and a < y < b for y, lo, hi in own_h for x, a, b in v)
                       or any(lo < x < hi and a < y < b for x, a, b in own_v for y, lo, hi in h))
        for table, pts in routes(sx, sy, kx, ky, blocker(uid, others), limits):
            # then the fewest crossings: spread apart, the two outputs of the fan probe's Index
            # Array crossed, the lower one's vertical turning right of the upper one's
            run = close_run_of(pts, *beside)
            if found is not None and run > found[0][0]:
                continue
            key = (run, crossed(pts), len(pts), _length(pts))
            if found is None or key < found[0]:
                found = (key, table, pts)
        return found

    done = set()
    current = {u: [s[0] for s in lines[u]] + [lines[u][-1][1]] for u in wires if lines.get(u)}

    def cost(uid, _=None):
        return close_run(current[uid], lines, {uid})

    for _ in range(2):
        moved = False
        order = sorted(current, key=lambda u: -cost(u))
        for a in order:
            if a in done or cost(a, current) < CLOSE_GAIN:
                continue
            # the wires a runs beside AND crosses: two wires that keep their order side by side
            # are a bus - the staircase of nine error wires into Destroy Request Events' Merge
            # Errors came apart into a knot when it was spread
            partners = [b for b in current if b != a and b not in done
                        and close_run(current[a], {b: lines[b]}, set()) > 0
                        and _cross(current[a], current[b])]
            options = []
            for b in partners:
                if len(current[a]) == 2 and len(current[b]) == 2:
                    continue                                    # two straight wires: a bus
                before = cost(a, current) + cost(b, current)
                bends = len(current[a]) + len(current[b])
                for first, second in ((a, b), (b, a)):
                    if len(current[first]) == 2:
                        continue                                # a straight wire stays
                    rest = {u: s for u, s in lines.items() if u not in (first, second)}
                    f = best(first, rest)
                    if f is None:
                        continue
                    with_first = dict(rest)
                    with_first[first] = list(zip(f[2], f[2][1:]))
                    s = best(second, with_first)
                    if s is None:
                        continue
                    after_lines = dict(with_first)
                    after_lines[second] = list(zip(s[2], s[2][1:]))
                    after = close_run(f[2], after_lines, {first}) + close_run(s[2], after_lines, {second})
                    grown = max(_length(f[2]) - _length(current[first]), _length(s[2]) - _length(current[second]))
                    if before - after >= CLOSE_GAIN and len(f[2]) + len(s[2]) <= bends + 2 and grown <= CLOSE_EXTRA:
                        options.append((after, _cross(f[2], s[2]), len(f[2]) + len(s[2]), {first: f, second: s}))
            if not options:
                continue
            # the least close run, then a pair that no longer crosses: in the fan probe both
            # orders parted the Index Array's outputs, and only the one with the lower output's
            # vertical first kept them from crossing
            _, _, _, chosen = min(options, key=lambda o: (o[0], o[1], o[2]))
            for u, (_, table, pts) in chosen.items():
                if table != tables.get(u, wires[u][3]):
                    tables[u] = table
                    WHY["beside a wire"] += 1
                lines[u] = list(zip(pts, pts[1:]))
                current[u] = pts
                done.add(u)
            moved = True
        if not moved:
            break


def detours(root, geo, hot, skip):
    """{signal uid: table} for every two-ended wire drawn the long way that a plain step reaches."""
    parent = {c: p for p in root.iter() for c in p}
    tables = {}
    # by class: the top-level diagram is no SL__arrayElement in a composed heap
    for diag in root.iter():
        if diag.get("class") != "diag":
            continue
        sl = diag.find("signalList")
        if sl is None:
            continue
        objects = diag_objects(diag)
        lines = wire_lines(diag, geo, hot)
        bottom = frame_bottom(diag, parent, objects)

        def border_run(pts):
            if bottom is None:
                return 0
            return sum(abs(b[1] - a[1]) for a, b in zip(pts, pts[1:]) if a[0] == b[0] and bottom - a[0] < BORDER)

        def attempt(order, lines):
            """Route the wires in this order; returns its tables, the reasons, and the wires
            running back that found no route."""
            tables, why, failed = {}, collections.Counter(), []
            for sig in order:
                uid = sig.get("uid")
                tl = sig.find("termList")
                cw = sig.find("compressedWireTable")
                if uid in skip or tl is None or len(tl) != 2 or cw is None or not (cw.text or "").strip():
                    continue
                segs = _segments(cw.text.strip())
                ends = [geo.rect(x.get("uid")) for x in tl]
                if not segs or None in ends:
                    continue
                (sy, sx), (ky, kx) = hot.of(*ends[0]), hot.of(*ends[1])
                known = sum(L for _, L in segs if L is not None)
                west = any(d == W for d, _ in segs)
                # the ends' own objects - a wire leaves its source and enters its sink there - are
                # the ones holding an end's terminal
                def holds(b, r):
                    return b[0] - 2 <= r[0] and b[1] - 2 <= r[1] and r[2] <= b[2] + 2 and r[3] <= b[3] + 2
                boxes = [b for x, b in objects if not any(holds(b, e[0]) for e in ends)]

                ix = seg_index(lines, uid)

                # a NEW segment keeps off objects and off the run of other wires
                blocked = line_test(boxes, ix)
                solid = [b for x, b in objects if (x.get("class") or x.tag) in SOLID
                         and not any(holds(b, e[0]) for e in ends)]

                def in_solid(a, b):
                    (y1, x1), (y2, x2) = a, b
                    lo_x, hi_x, lo_y, hi_y = min(x1, x2), max(x1, x2), min(y1, y2), max(y1, y2)
                    return any(t + 1 < hi_y and lo_y < bb - 1 and l + 1 < hi_x and lo_x < r - 1 for t, l, bb, r in solid)
                on_obj = crosses(segs, (sy, sx), (ky, kx), in_solid)
                on_wire = crosses(segs, (sy, sx), (ky, kx),
                                  lambda a, b: along_ix(a, b, ix, tol=ON_WIRE, run=ON_WIRE_RUN))
                through = on_obj or on_wire
                reason = "through an object" if on_obj else "on a wire" if on_wire else "the long way"

                def accept(table):
                    tables[uid] = table
                    why[reason] += 1
                    pts = _path(_segments(table), (sy, sx), (ky, kx))
                    lines[uid] = list(zip(pts, pts[1:]))
                long_way = west or known - (abs(kx - sx) + abs(ky - sy)) >= DETOUR
                drawn = _path(segs, (sy, sx), (ky, kx))
                if (not long_way and not through and border_run(drawn) > BORDER_RUN and kx - sx >= 2 * MARGIN + 6
                        and os.environ.get("LVBD_NO_BORDER") != "1"):
                    # along the frame's bottom: the route that runs there least, its runs kept
                    # BORDER over it - the drop to a terminal down there as late as it may be
                    options = [(border_run(p), len(p), _length(p), t)
                               for t, p in routes(sx, sy, kx, ky, blocked, (-10 ** 6, bottom - BORDER))]
                    if options:
                        run, _, length, table = min(options)
                        # a longer way for a long gain: up to a quarter of the run taken off the
                        # border - the producer's second frame went over its nodes, 104 px longer
                        # for 427 px off the border
                        gain = border_run(drawn) - run
                        if gain >= BORDER_RUN and length - _length(drawn) <= max(CLOSE_EXTRA, gain // 4):
                            reason = "along the border"
                            accept(table)
                    continue
                if not long_way and not through:
                    continue
                if kx - sx < 2 * MARGIN + 6:
                    continue
                if ky == sy:
                    if not blocked(sx + 1, sy, kx - 1, sy):
                        accept("0208")
                        continue
                    if not through:
                        continue
                mid = (sx + kx) // 2
                best = None
                for vx in (sorted(range(sx + MARGIN + 3, _sink_end(sx, kx)), key=lambda v: abs(v - mid))
                           if ky != sy else []):
                    if not blocked(sx + 1, sy, vx, sy) and not blocked(vx, sy, vx, ky) and not blocked(vx, ky, kx - 1, ky):
                        best = vx
                        break
                dy = ky - sy
                if best is not None:
                    accept("0408%02X00%s%s" % (1 if dy < 0 else 0, wire_route._len(best - sx), wire_route._len(abs(dy))))
                    continue
                # two verticals: out, to a height between, along it, to the sink's height, in - the
                # least vertical travel first
                lo, hi = min(sy, ky) - 80, max(sy, ky) + 80
                found = None
                for ym in sorted(range(lo, hi + 1, 2), key=lambda y: (abs(sy - y) + abs(y - ky), abs(y - (sy + ky) // 2))):
                    if ym in (sy, ky):
                        continue
                    v1 = next((v for v in range(sx + MARGIN + 3, _sink_end(sx, kx) - 4)
                               if not blocked(sx + 1, sy, v, sy) and not blocked(v, sy, v, ym)), None)
                    if v1 is None:
                        continue
                    v2 = next((v for v in range(_sink_end(sx, kx), v1 + 3, -1)
                               if not blocked(v1, ym, v, ym) and not blocked(v, ym, v, ky) and not blocked(v, ky, kx - 1, ky)), None)
                    if v2 is None:
                        continue
                    found = (v1, ym, v2)
                    break
                if found is None:
                    if west:
                        failed.append(sig)
                    continue
                v1, ym, v2 = found
                # only where it is shorter than what LabVIEW drew: over a column of nodes LabVIEW's
                # own route is the short way (Apply ATM UI State, 2026-10-20)
                if not through and (kx - sx) + abs(ym - sy) + abs(ky - ym) > known - DETOUR:
                    continue
                # a wire rerouted only because it ran through an object or on a wire takes a short way
                # round or none: a loop round a constant laid on its run is the PLACEMENT's to fix
                # (Handle Menu Button's message constants, 2026-12-01)
                if through and not long_way and abs(ym - sy) + abs(ky - ym) - abs(ky - sy) > EXTRA_MAX:
                    continue
                accept("0608%02X00%02X00%s%s%s%s" % (1 if ym < sy else 0, 1 if ky < ym else 0,
                                                    wire_route._len(v1 - sx), wire_route._len(abs(ym - sy)),
                                                    wire_route._len(v2 - v1), wire_route._len(abs(ky - ym))))
            return tables, why, failed

        # the wires that found no lane first, once more: in Test Account Manager API three
        # wires from a column of terminals into a column of subVIs share 30 px, the first ones
        # took the middle, and the last kept LabVIEW's route back (2026-12-02, 7t)
        base = {u: list(v) for u, v in lines.items()}
        got, why, failed = attempt(list(sl), lines)
        if failed and os.environ.get("LVBD_NO_RETRY") != "1":
            first = [x for x in failed] + [x for x in sl if all(x is not f for f in failed)]
            again = {u: list(v) for u, v in base.items()}
            got2, why2, failed2 = attempt(first, again)
            if len(failed2) < len(failed):
                got, why, lines = got2, why2, again
        tables.update(got)
        WHY.update(why)
        if os.environ.get("LVBD_NO_SPREAD") == "1":
            continue
        wires = {}
        for sig in sl:
            uid, tl = sig.get("uid"), sig.find("termList")
            table = tables.get(uid) or (sig.findtext("compressedWireTable") or "").strip()
            if uid in skip or tl is None or len(tl) != 2 or not table or not _segments(table):
                continue
            ends = [geo.rect(x.get("uid")) for x in tl]
            if None in ends:
                continue
            src, snk = hot.of(*ends[0]), hot.of(*ends[1])
            if snk[1] > src[1]:
                wires[uid] = (ends, src, snk, table)
        spread(diag, parent, objects, lines, wires, tables)
    return tables


def _holds(b, r):
    return b[0] - 2 <= r[0] and b[1] - 2 <= r[1] and r[2] <= b[2] + 2 and r[3] <= b[3] + 2


def trees(root, geo, hot, skip):
    """{signal uid: table} for every FAN-OUT wire (three ends or more) lvbd_tree_route draws
    better than LabVIEW did: no stub past its ends, no detour (docs/diagram-layout.md 7d)."""
    import lvbd_tree_route as tr
    import lvbd_fanout_audit as audit
    tables, why = {}, collections.Counter()
    for diag in root.iter():
        if diag.get("class") != "diag":
            continue
        sl = diag.find("signalList")
        if sl is None:
            continue
        objects = diag_objects(diag)
        # without the control terminals, as before 7s: with them Oven Main's Limits tree found
        # no shape and kept its 49 px stub past the rail
        kept = [(x, b) for x, b in objects if (x.get("class") or x.tag) != "fPTerm"]
        boxes = [b for _, b in kept]
        # a structure: an object with diagrams of its own
        wide = ([] if os.environ.get("LVBD_NO_STRUCT_CLEAR") == "1"
                else [i for i, (x, _) in enumerate(kept) if x.find("diagramList") is not None])
        lines = wire_lines(diag, geo, hot)
        for sig in sl:
            uid = sig.get("uid")
            tl = sig.find("termList")
            cw = sig.find("compressedWireTable")
            if uid in skip or tl is None or len(tl) < 3 or cw is None or not (cw.text or "").strip():
                continue
            current = cw.text.strip()
            sinks = wire_route.wire_tree.walk(current)
            rects = [geo.rect(x.get("uid")) for x in tl]
            if not sinks or None in rects or len(sinks) != len(rects) - 1:
                why["ends unknown"] += 1
                continue
            if any(r[3] in wire_route.EXIT_WEST + wire_route.ENTER_FROM_BELOW for r in rects):
                why["feedback node"] += 1
                continue
            m = tr.match(None, sinks, [hot.of(*r) for r in rects])
            if m is None:
                why["ends not matched"] += 1
                continue
            s, assign, anchor = m
            own = {(0, 0): {i for i, b in enumerate(boxes) if _holds(b, rects[s][0])}}
            for off, k in zip(sinks, assign):
                own[off] = {i for i, b in enumerate(boxes) if _holds(b, rects[k][0])}
            ix = seg_index(lines, uid)
            found = audit.tree_points(current)
            table, reason = tr.route(current, anchor, boxes, own,
                                     extra=lambda a, b: along_ix(a, b, ix), wide=wide,
                                     drawn=found[0] if found else None)
            why[reason.split(" ")[0] if table is None
                else "off-the-border" if reason.startswith("off") else "rewritten"] += 1
            if table is not None:
                tables[uid] = table
                placed = tree_lines(table, [hot.of(*r) for r in rects])
                if placed:
                    lines[uid] = placed
    return tables, why


def comment_text(raw):
    """A heap comment's text as the planner reads it: its quotes off, white space as one blank."""
    t = (raw or "").strip()
    if len(t) >= 2 and t[0] == '"' and t[-1] == '"':
        t = t[1:-1]
    # XML entities (DQMH's banner reads "Tools &gt; DQMH Consortium" in the file), an escaped
    # quote or line break as pylabview writes it, and a real one
    import html
    t = html.unescape(t)
    t = t.replace('\\"', '"').replace("\\n", " ").replace("\\r", " ")
    return " ".join(t.split())


def comment_sizes(text, sizes):
    """Give the top-level comments the planner wrapped anew their size: the bounds of each free
    label whose text matches, its top-left corner kept. LabVIEW wraps a comment's text to its
    box on load (measured 2026-12-02: Status Updated's 164 x 72 comment set to 340 x 32 came up
    in two lines). -> (text, count)"""
    count = 0
    for size in sizes:
        want = " ".join(size["text"].split())
        def bounds(m):
            t, l, _, _ = (int(v) for v in m.group(2).split(","))
            return "%s(%d, %d, %d, %d)" % (m.group(1), t, l, t + size["h"], l + size["w"])
        pattern = (r'(<SL__arrayElement class="label" uid="\d+">\s*<objFlags>\d+</objFlags>\s*'
                   r'(?:<howGrow>\d+</howGrow>\s*)?<bounds>)\(([-\d, ]+)\)(?=</bounds>(?:(?!</SL__arrayElement>).)*?'
                   r'<text>(?P<txt>(?:(?!</text>).)*)</text>)')
        for m in re.finditer(pattern, text, flags=re.S):
            if comment_text(m.group("txt")) != want:
                continue
            text = text[:m.start()] + bounds(m) + text[m.end():]
            count += 1
            break
    return text, count


REF = "node:ctlRefConst"
PRIM_PAD = 6      # a primitive's cell in the heap is up to this much larger than what is drawn


def reference_fans(root, geo, hot):
    """{signal uid: table} for the wires of three or more CONTROL REFERENCES in one column into one
    node (the Bundle By Name of a main VI): a lane each between the column and the node, where the
    fan falls the upper reference farther right, where it rises the lower one, so that none crosses
    another. A reference that branches into a second node takes part as a comb whose spine is its
    lane. All or nothing per node: a lane too narrow, a branching wire that is not the uppermost of
    its side, or an object in the way, and the wires stay as they are (the user's review of
    2026-12-17, docs/diagram-layout.md 8x)."""
    import lvbd_tree_route as tr
    out = {}
    for diag in root.iter():
        if diag.get("class") != "diag" or diag.find("signalList") is None:
            continue
        fans = collections.defaultdict(list)
        for s in diag.find("signalList"):
            tl = s.find("termList")
            if tl is None or len(tl) < 2:
                continue
            rects = [geo.rect(x.get("uid")) for x in tl]
            if None in rects or sum(1 for r in rects if (r[3] or "").startswith(REF)) != 1:
                continue
            src = next(i for i, r in enumerate(rects) if (r[3] or "").startswith(REF))
            owners = [geo.owner(geo.terms[x.get("uid")]) for x in tl]
            for o in {o.get("uid") for i, o in enumerate(owners) if i != src and o is not None}:
                fans[o].append((s, rects, src, [x is not None and x.get("uid") == o for x in owners]))
        if not any(len(v) >= 3 for v in fans.values()):
            continue
        objects = [(b[0] + PRIM_PAD, b[1] + PRIM_PAD, b[2] - PRIM_PAD, b[3] - PRIM_PAD) if x.get("class") == "prim" else b
                   for x, b in diag_objects(diag)]
        for fan in fans.values():
            tables = _reference_fan(fan, objects, label_boxes(diag), hot, tr) if len(fan) >= 3 else None
            if tables:
                out.update(tables)
    return out


def _reference_fan(fan, objects, labels, hot, tr):
    sources = [rects[src][0] for _, rects, src, _ in fan]
    node = next((b for b in objects if _holds(b, next(r[0] for r, m in zip(fan[0][1], fan[0][3]) if m))), None)
    left = max(b[3] for b in sources)
    left = max([left] + [l[3] for l in labels if l[1] < left]) + 2
    if node is None or node[1] <= left:
        return None
    wires = []                      # (source y, source x, rows into the node, every sink's offset, signal)
    for s, rects, src, mine in fan:
        hp = [hot.of(*r) for r in rects]
        sy, sx = hp[src]
        offs = [(y - sy, x - sx) for i, (y, x) in enumerate(hp) if i != src]
        if len(hp) > 2:
            # the ends as the table has them: to the pixel, where the estimate may be one off
            walked = wire_route.wire_tree.walk((s.findtext("compressedWireTable") or "").strip())
            m = tr.match(None, walked, hp) if walked and len(walked) == len(hp) - 1 else None
            if m is None or m[0] != src:
                return None
            offs = walked
        wires.append((sy, sx, [hp[i][0] for i, x in enumerate(mine) if x], offs, s.get("uid")))
    tables = {}
    for side in (1, -1):
        group = sorted((w for w in wires if side * (max(w[2], key=lambda y: side * y) - w[0]) > 0), key=lambda w: -side * w[0])
        if not group:
            continue
        if any(len(w[3]) > 1 for w in group[:-1]):
            return None
        ys = [w[0] for w in group] + [y for w in group for y in w[2]]
        own = [b for b in objects if any(_holds(b, q) for q in sources)] + [node]
        right = min([node[1]] + [b[1] for b in objects if b not in own and b[0] < max(ys) and b[2] > min(ys) and b[3] > left])
        step = (right - left) // (len(group) + 1)
        if step < MIN_STEP:
            return None
        for k, (sy, sx, _, offs, uid) in enumerate(group):
            xs = left + step * (k + 1) - sx
            segs = tr.comb(offs, xs)
            if segs is None or any(
                    b not in own and b[0] < max(p[0], q[0]) + sy + 1 and min(p[0], q[0]) + sy < b[2]
                    and b[1] < max(p[1], q[1]) + sx + 1 and min(p[1], q[1]) + sx < b[3] and not _holds(b, (sy + o[0], sx + o[1]) * 2)
                    for p, q in segs for b in objects for o in [max((p, q), key=lambda v: v[1])]):
                return None
            table = (tr.encode(segs, offs) if len(offs) > 1 else
                     "0408%02X00%s%s" % (1 if side < 0 else 0, wire_route._len(xs), wire_route._len(abs(offs[0][0]))))
            if table is None:
                return None
            tables[uid] = table
    for sy, _, _, offs, uid in wires:
        if len(offs) == 1 and offs[0][0] == 0:
            tables[uid] = "0208"
    return tables


def main(argv):
    argv = list(argv)
    comments = []
    if "--comments" in argv:
        i = argv.index("--comments")
        import json
        comments = json.load(open(argv[i + 1], encoding="utf-8"))
        del argv[i:i + 2]
    if len(argv) < 2:
        print(__doc__)
        return 2
    heap_path = argv[1]
    parts = argv[2] if len(argv) > 2 else None
    with open(heap_path, encoding="utf-8", newline="") as f:
        text = f.read()
    new, said = route_text(text, comments, parts)
    if new != text:
        with open(heap_path, "w", encoding="utf-8", newline="") as f:
            f.write(new)
    print("\n".join(said))
    return 0


def route_text(text, comments=(), parts=None):
    """(the heap's text with its wires routed, the lines main prints)"""
    said = []
    root = ET.fromstring(text.encode("utf-8"))
    geo = wire_route.Geometry(root)
    hot = wire_route.Hotpoints(parts or os.path.join(HERE, "aixml-pylabview", "parts"))
    fans = collections.defaultdict(list)          # sink owner uid -> [(signal uid, src hp, snk hp)]
    for s in root.iter("SL__arrayElement"):
        if s.get("class") != "signal" or s.find("termList") is None or len(s.find("termList")) != 2:
            continue
        ends = [x.get("uid") for x in s.find("termList")]
        rects = [geo.rect(u) for u in ends]
        if None in rects:
            continue
        # which end is the constant: its kind says const:
        kinds = [r[3] for r in rects]
        if not any(k.startswith("const:") for k in kinds):
            continue
        ci = 0 if kinds[0].startswith("const:") else 1
        si = 1 - ci
        # only a wire LabVIEW saved as a plain two-ended table, drawn from the constant: one it
        # saved in the tree format with a tap (`04 01 02 08 ...`, a process VI of a customer
        # project, 2026-12-03) cannot be written two-ended - the VI then fails to load with
        # LabVIEW load error code 6, whatever the geometry; the detour pass skips such tables too
        if ci != 0 or not _segments((s.findtext("compressedWireTable") or "").strip()):
            continue
        sink_owner = geo.owner(geo.terms[ends[si]])
        if sink_owner is None:
            continue
        fans[sink_owner.get("uid")].append((s.get("uid"), hot.of(*rects[ci]), hot.of(*rects[si])))
    tables = {}
    for owner, wires in fans.items():
        if len(wires) < 2:
            continue
        for rising in (True, False):
            group = [w for w in wires if (w[2][0] < w[1][0]) == rising and w[2][0] != w[1][0]]
            if not group:
                continue
            # the lower constant turns farther right where the fan rises, the upper where it falls
            group.sort(key=lambda w: w[1][0], reverse=not rising)
            left = max(w[1][1] for w in group) + CLEAR
            right = min(w[2][1] for w in group)
            step = (right - left) // (len(group) + 1)
            if step < MIN_STEP:
                continue
            for k, (uid, src, snk) in enumerate(group):
                xj = left + step * (k + 1)
                first = xj - src[1]
                dy = snk[0] - src[0]
                tables[uid] = "0408%02X00%s%s" % (1 if dy < 0 else 0, wire_route._len(first), wire_route._len(abs(dy)))
        for uid, src, snk in wires:
            if snk[0] == src[0] and snk[1] > src[1]:
                tables[uid] = "0208"
    refs = reference_fans(root, geo, hot)
    tables.update(refs)
    detoured = detours(root, geo, hot, set(tables))
    tables.update(detoured)
    if os.environ.get("LVBD_ONLY_TREES") == "1":
        # measurement switch: the tree pass alone, on a VI the older passes already went over
        # once (docs/diagram-layout.md 7d) - run again they rewrite tables LabVIEW then repairs
        tables, detoured, refs = {}, {}, {}
    routed, why = (({}, collections.Counter()) if os.environ.get("LVBD_NO_TREES") == "1"
                   else trees(root, geo, hot, set(tables)))
    tables.update(routed)
    resized = 0
    if comments:
        text, resized = comment_sizes(text, comments)
    said.append("comments %d" % resized)
    if not tables:
        said.append("fans %d, wires rewritten 0" % sum(1 for w in fans.values() if len(w) >= 2))
        said.append("detours 0")
        said.append("trees 0 (%s)" % ", ".join("%s %d" % kv for kv in sorted(why.items())))
        return text, said
    for uid, table in tables.items():
        text, n = re.subn(r'(<SL__arrayElement class="signal" uid="%s">.*?<compressedWireTable>)[0-9A-Fa-f]*(</compressedWireTable>)' % uid,
                          lambda m: m.group(1) + table + m.group(2), text, count=1, flags=re.S)
        if n != 1:
            raise SystemExit("signal %s: table not found" % uid)
    said.append("fans %d, wires rewritten %d" % (sum(1 for w in fans.values() if len(w) >= 2), len(tables)))
    if refs:
        said.append("reference wires %d" % len(refs))
    said.append("detours %d (%s)" % (len(detoured), ", ".join("%s %d" % kv for kv in sorted(WHY.items()))))
    said.append("trees %d (%s)" % (len(routed), ", ".join("%s %d" % kv for kv in sorted(why.items()))))
    for uid, table in tables.items():
        said.append("  signal %s -> %s" % (uid, table))
    return text, said


if __name__ == "__main__":
    sys.exit(main(sys.argv))
