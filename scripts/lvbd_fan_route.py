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
            dco = t.find("dco")
            ddo = dco.find("ddo") if dco is not None and dco.get("class") == "bDConstDCO" else None
            b = ddo.findtext("bounds") if ddo is not None else None
            if b and all(ddo is not o for o, _ in objects):
                objects.append((ddo, wire_route._bounds(b)))
    return objects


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
ON_WIRE = 1     # px: an EXISTING route this close to another wire, over ON_WIRE_RUN px, lies ON it
ON_WIRE_RUN = 20
# what an EXISTING route may not run through: a constant, a node, a subVI. Not an Event Data Node
# (LabVIEW takes border wires over it), a structure (a wire across a sequence) or a label - on
# ATM_20261118_kalt2 those were 32 of 60 hits and their reroutes only added bends (2026-12-01)
SOLID = ("bDConstDCO", "stdString", "stdNum", "stdBool", "stdClust", "indArr", "stdPath", "prim",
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


WHY = collections.Counter()      # why the detour pass rewrote each wire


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
        for sig in sl:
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

            def on_box(x1, y1, x2, y2, margin=MARGIN):
                lo_x, hi_x, lo_y, hi_y = min(x1, x2), max(x1, x2), min(y1, y2), max(y1, y2)
                return any(t - margin < hi_y and lo_y < bb + margin and l - margin < hi_x and lo_x < r + margin
                           for t, l, bb, r in boxes)

            def blocked(x1, y1, x2, y2):
                # a NEW segment keeps off objects and off the run of other wires
                return on_box(x1, y1, x2, y2) or along((y1, x1), (y2, x2), lines, uid)
            solid = [b for x, b in objects if (x.get("class") or x.tag) in SOLID
                     and not any(holds(b, e[0]) for e in ends)]

            def in_solid(a, b):
                (y1, x1), (y2, x2) = a, b
                lo_x, hi_x, lo_y, hi_y = min(x1, x2), max(x1, x2), min(y1, y2), max(y1, y2)
                return any(t + 1 < hi_y and lo_y < bb - 1 and l + 1 < hi_x and lo_x < r - 1 for t, l, bb, r in solid)
            on_obj = crosses(segs, (sy, sx), (ky, kx), in_solid)
            on_wire = crosses(segs, (sy, sx), (ky, kx),
                              lambda a, b: along(a, b, lines, uid, tol=ON_WIRE, run=ON_WIRE_RUN))
            through = on_obj or on_wire
            reason = "through an object" if on_obj else "on a wire" if on_wire else "the long way"

            def accept(table):
                tables[uid] = table
                WHY[reason] += 1
                pts = _path(_segments(table), (sy, sx), (ky, kx))
                lines[uid] = list(zip(pts, pts[1:]))
            long_way = west or known - (abs(kx - sx) + abs(ky - sy)) >= DETOUR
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
            for vx in (sorted(range(sx + MARGIN + 3, kx - MARGIN - 2), key=lambda v: abs(v - mid))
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
                v1 = next((v for v in range(sx + MARGIN + 3, kx - MARGIN - 6)
                           if not blocked(sx + 1, sy, v, sy) and not blocked(v, sy, v, ym)), None)
                if v1 is None:
                    continue
                v2 = next((v for v in range(kx - MARGIN - 2, v1 + 3, -1)
                           if not blocked(v1, ym, v, ym) and not blocked(v, ym, v, ky) and not blocked(v, ky, kx - 1, ky)), None)
                if v2 is None:
                    continue
                found = (v1, ym, v2)
                break
            if found is None:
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
    return tables


def _holds(b, r):
    return b[0] - 2 <= r[0] and b[1] - 2 <= r[1] and r[2] <= b[2] + 2 and r[3] <= b[3] + 2


def trees(root, geo, hot, skip):
    """{signal uid: table} for every FAN-OUT wire (three ends or more) lvbd_tree_route draws
    better than LabVIEW did: no stub past its ends, no detour (docs/diagram-layout.md 7d)."""
    import lvbd_tree_route as tr
    tables, why = {}, collections.Counter()
    for diag in root.iter():
        if diag.get("class") != "diag":
            continue
        sl = diag.find("signalList")
        if sl is None:
            continue
        objects = diag_objects(diag)
        boxes = [b for _, b in objects]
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
            table, reason = tr.route(current, anchor, boxes, own,
                                     extra=lambda a, b, u=uid: along(a, b, lines, u))
            why[reason.split(" ")[0] if table is None else "rewritten"] += 1
            if table is not None:
                tables[uid] = table
                placed = tree_lines(table, [hot.of(*r) for r in rects])
                if placed:
                    lines[uid] = placed
    return tables, why


def main(argv):
    if len(argv) < 2:
        print(__doc__)
        return 2
    heap_path = argv[1]
    parts = argv[2] if len(argv) > 2 else os.path.join(HERE, "aixml-pylabview", "parts")
    root = ET.parse(heap_path).getroot()
    geo = wire_route.Geometry(root)
    hot = wire_route.Hotpoints(parts)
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
    detoured = detours(root, geo, hot, set(tables))
    tables.update(detoured)
    if os.environ.get("LVBD_ONLY_TREES") == "1":
        # measurement switch: the tree pass alone, on a VI the older passes already went over
        # once (docs/diagram-layout.md 7d) - run again they rewrite tables LabVIEW then repairs
        tables, detoured = {}, {}
    routed, why = (({}, collections.Counter()) if os.environ.get("LVBD_NO_TREES") == "1"
                   else trees(root, geo, hot, set(tables)))
    tables.update(routed)
    if not tables:
        print("fans %d, wires rewritten 0" % sum(1 for w in fans.values() if len(w) >= 2))
        print("detours 0")
        print("trees 0 (%s)" % ", ".join("%s %d" % kv for kv in sorted(why.items())))
        return 0
    text = open(heap_path, encoding="utf-8", newline="").read()
    for uid, table in tables.items():
        text, n = re.subn(r'(<SL__arrayElement class="signal" uid="%s">.*?<compressedWireTable>)[0-9A-Fa-f]*(</compressedWireTable>)' % uid,
                          lambda m: m.group(1) + table + m.group(2), text, count=1, flags=re.S)
        if n != 1:
            raise SystemExit("signal %s: table not found" % uid)
    open(heap_path, "w", encoding="utf-8", newline="").write(text)
    print("fans %d, wires rewritten %d" % (sum(1 for w in fans.values() if len(w) >= 2), len(tables)))
    print("detours %d (%s)" % (len(detoured), ", ".join("%s %d" % kv for kv in sorted(WHY.items()))))
    print("trees %d (%s)" % (len(routed), ", ".join("%s %d" % kv for kv in sorted(why.items()))))
    for uid, table in tables.items():
        print("  signal %s -> %s" % (uid, table))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
