"""lvbd_refine.py - the wires of a laid-out diagram looked at TOGETHER, last of the wire steps.

    refine(heap_text) -> (heap_text, {"rerouted": n, ...})

Every step before this one draws a wire by itself: round the objects, off the other wires, and
ACROSS them without a thought - a crossing cost nothing. The user's review of the Car Wash main VI
(2026-12-22) named what that leaves: wires that run back, crossings nobody needs, bends that could
go. Here each wire is taken out and drawn again where that makes the whole diagram cheaper:

    cost = length + BEND a bend + CROSS a crossing + BACK a run to the left + ON a px on another wire
           + EDGE a run along the border of its frame

A route is taken only when its cost FALLS, so the passes end and nothing gets worse by this
measure. No route runs through an object. The ends are read off the table the wire has, so a wire
keeps meeting its terminals to the pixel; a table that cannot be read is left alone. The tunnels of flat
sequences are set level first (lvbd_sequence_tunnels.py).
Switch: LVBD_REFINE=0. docs/diagram-layout.md 8z.
"""
import os
import re
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
for extra in (os.path.join(HERE, "aixml-pylabview"), HERE):
    if extra not in sys.path:
        sys.path.insert(0, extra)
import xml.etree.ElementTree as ET  # noqa: E402
import lvbd_fan_route as fan  # noqa: E402
import lvbd_layout_write as lw  # noqa: E402
import lvbd_maze as maze  # noqa: E402
import lvbd_sequence_tunnels  # noqa: E402
import lvbd_tree_route as tr  # noqa: E402
import wire_route  # noqa: E402

BEND = maze.BEND
CROSS = 20          # px a crossing is worth: less than a bend, so none is bought with two of them
BACK = 300          # px a run to the left is worth beside its length: at 60 the ATM project had 31 such
                    # wires for the 20 before, each bought with two or three crossings; at 300 it has 18
NAME = 90       # a wire through a terminal's name
ON = 10             # px for every px drawn on another wire, and TOUCH for doing it at all: NO WIRE LIES ON
TOUCH = 400         # ANOTHER (the user's rule, 2026-12-22) - no detour and no crossing costs as much
BEHIND = 1000       # right across a node, its own or another: dearer than the terminals hidden on the way round it
TOUCH_RUN = 4       # px of shared run that counts
OVER = 300          # the LOWEST wire of a frame that only passes through it, drawn up and over the code: an error wire
                    # that finds the code in its row goes under it, where it crosses nothing
EDGE = 60           # a run along the inside of the frame's border, closer than maze.EDGE
NEAR = 1            # px for every px closer to a parallel wire than maze.WIRE_GAP
PASSES = 4
SECONDS = float(os.environ.get("LVBD_REFINE_SECONDS", "6"))   # a diagram of 500 wires ends in time


def _across(p, q, u, v):
    """True where the two segments cross; a wire that ends on the other's line does not."""
    if (p[0] == q[0]) == (u[0] == v[0]):
        return False
    h, w = ((p, q), (u, v)) if p[0] == q[0] else ((u, v), (p, q))
    return (min(h[0][1], h[1][1]) < w[0][1] < max(h[0][1], h[1][1])
            and min(w[0][0], w[1][0]) < h[0][0] < max(w[0][0], w[1][0]))


def _beside(p, q, u, v):
    """(px run on the other segment, px run closer to it than two wires should be)"""
    for i in (0, 1):
        if p[i] == q[i] and u[i] == v[i]:
            d = abs(p[i] - u[i])
            if d >= maze.WIRE_GAP - 1:
                return 0, 0
            j = 1 - i
            n = min(max(p[j], q[j]), max(u[j], v[j])) - max(min(p[j], q[j]), min(u[j], v[j]))
            if n < TOUCH_RUN:
                return 0, 0
            return (n, 0) if d <= lw.ON_GAP else (0, n)
    return 0, 0


def over(segs, names):
    """How many of the names the wire runs through: the text looks struck out."""
    return sum(1 for t, l, b, r in names if any(
        min(p[0], q[0]) < b and max(p[0], q[0]) > t and min(p[1], q[1]) < r and max(p[1], q[1]) > l for p, q in segs))


def shape_cost(segs):
    """What a wire costs by itself: length, bends, runs to the left."""
    at, c = {}, 0
    for p, q in segs:
        c += abs(p[0] - q[0]) + abs(p[1] - q[1])
        if p[0] == q[0] and p[1] - q[1] >= 8:
            c += BACK
        for z in (p, q):
            at.setdefault(z, []).append(p[0] == q[0])
    return c + BEND * sum(1 for v in at.values() if len(v) == 2 and v[0] != v[1])


def through(segs, boxes):
    """How many of the boxes the wire runs right across: a node it is wired to hides it, and what comes
    out behind looks like the node's own output."""
    return sum(1 for t, l, b, r in boxes for p, q in segs
               if (p[0] == q[0] and t + 1 < p[0] < b - 1 and min(p[1], q[1]) < l and max(p[1], q[1]) > r)
               or (p[1] == q[1] and l + 1 < p[1] < r - 1 and min(p[0], q[0]) < t and max(p[0], q[0]) > b))


def own_cost(segs, limit, boxes=(), names=()):
    """shape_cost, and the runs that touch the inside of the frame's border."""
    c = shape_cost(segs) + BEHIND * through(segs, boxes) + NAME * over(segs, names)
    if limit is not None:
        t, l, b, r = limit[0] + maze.EDGE, limit[1] + maze.EDGE, limit[2] - maze.EDGE, limit[3] - maze.EDGE
        for p, q in segs:
            if abs(p[0] - q[0]) + abs(p[1] - q[1]) >= 8 and (not l <= p[1] <= r if p[1] == q[1] else not t <= p[0] <= b):
                c += EDGE
                if not limit[1] <= p[1] <= limit[3] if p[1] == q[1] else not limit[0] <= p[0] <= limit[2]:
                    c += BACK                              # on the border itself
    return c


def _covered(p, q, u, v, pins, mine):
    """How many wires' ends the crossing hides: it stands within maze.PIN of a terminal of the wire that lies."""
    lie, stand, ends = ((p, q), (u, v), mine) if p[0] == q[0] else ((u, v), (p, q), pins)
    return sum(1 for y, x in ends if y == lie[0][0] and abs(x - stand[0][1]) <= maze.PIN
               and min(lie[0][1], lie[1][1]) <= x <= max(lie[0][1], lie[1][1]))


def meet_cost(segs, rest, pins=(), mine=()):
    """What it costs against the other wires' segments. pins: their ends; mine: this wire's."""
    c = 0
    for p, q in segs:
        ly, hy, lx, hx = min(p[0], q[0]) - 6, max(p[0], q[0]) + 6, min(p[1], q[1]) - 6, max(p[1], q[1]) + 6
        for u, v in rest:
            if (u[0] < ly and v[0] < ly) or (u[0] > hy and v[0] > hy) or (u[1] < lx and v[1] < lx) or (u[1] > hx and v[1] > hx):
                continue
            if _across(p, q, u, v):
                c += CROSS + (maze.COVER * _covered(p, q, u, v, pins, mine) if pins or mine else 0)
            else:
                on, near = _beside(p, q, u, v)
                c += (TOUCH + ON * on if on else 0) + NEAR * near
    return c


def _box(segs, by=20):
    ys, xs = [p[0] for s in segs for p in s], [p[1] for s in segs for p in s]
    return min(ys) - by, min(xs) - by, max(ys) + by, max(xs) + by


def _meet(a, b):
    return a[0] <= b[2] and b[0] <= a[2] and a[1] <= b[3] and b[1] <= a[3]


class Wire:
    def __init__(self, sig, src, sinks, segs, others, mine, limit):
        self.sig, self.src, self.sinks, self.segs = sig, src, sinks, segs
        self.others, self.mine, self.limit = others, mine, limit
        self.table = None
        self.names = []         # the names of terminals and control references on its diagram
        self.low = None         # for the lowest wire from border to border: the y it should not rise above
        self.pins = ()          # the ends of the other wires: a crossing right beside one hides that it arrives
        self.inner = []         # its sinks in the MIDDLE of a node: (y, x)

    def cost(self, segs):
        """own_cost, and OVER."""
        over_code = self.low is not None and any(min(p[0], q[0]) < self.low for p, q in segs)
        return own_cost(segs, self.limit, self.mine, self.names) + (OVER if over_code else 0)

    def meet(self, segs, rest):
        """meet_cost, with the crossings beside a terminal."""
        return meet_cost(segs, rest, self.pins, [self.src] + self.sinks)


def lowest_through(wires, drawn, limit):
    """The wire that comes in at the left border of a frame and leaves at the right one, with no other
    wire's end on either border below it; None where there is none."""
    left, right = limit[1], limit[3]            # what lies outside is on the border; a corner just inside is no end
    through = [w for w in wires if len(w.sinks) == 1 and w.src[1] < left and w.sinks[0][1] > right]
    if not through:
        return None
    w = max(through, key=lambda v: max(v.src[0], v.sinks[0][0]))
    y = max(w.src[0], w.sinks[0][0])
    own = w.sig.get("uid")
    return None if any(z[0] > y and not left <= z[1] <= right for u, segs in drawn.items() if u != own for s in segs for z in s) else w


def read(diag, geo, hot, limit):
    """The wires of one diagram that can be drawn again, and the segments of those that cannot."""
    boxes, structures, names = [], set(), []
    for o, b in fan.diag_objects(diag):
        # a terminal's name, and a control reference's: a wire ran through "Card Simulator" (2026-12-22)
        name = o.find("label") if o.get("class") in ("fPTerm", "ctlRefConst") else None
        if name is not None and name.findtext("bounds") and not int(name.findtext("objFlags") or "0") & 8:
            t, l, bb, rr = [int(v) for v in name.findtext("bounds").strip("()").split(",")]
            names.append((b[0] + t + 1, b[1] + l + 1, b[0] + bb - 1, b[1] + rr - 1))
        if (o.get("class") or o.tag) in lw.SOFT:
            continue
        boxes.append(b)
        if o.find("diagramList") is not None:
            structures.add(b)
    odd = wire_route.EXIT_WEST + wire_route.ENTER_FROM_BELOW
    drawn = fan.wire_lines(diag, geo, hot)
    wires, fixed = [], []
    for sig in diag.find("signalList"):
        uid, tl = sig.get("uid"), sig.find("termList")
        cw = (sig.findtext("compressedWireTable") or "").strip()
        if uid not in drawn:
            continue
        rects = [geo.rect(x.get("uid")) for x in tl]
        ends = [hot.of(*r) for r in rects]
        src = sinks = segs = None
        if not any(r[3] in odd for r in rects):
            if len(ends) == 2:
                s = fan._segments(cw)
                tries = []
                for a, b in ((0, 1), (1, 0)) if s else ():
                    pts = fan._path(s, ends[a], ends[b])
                    tries.append((abs(pts[-1][0] - ends[b][0]) + abs(pts[-1][1] - ends[b][1]), a, pts))
                if tries and min(tries)[0] <= lw.MISS:
                    _, a, pts = min(tries)
                    src, sinks, segs = ends[a], [pts[-1]], [z for z in zip(pts, pts[1:]) if z[0] != z[1]]
            elif not wire_route.wire_tree.is_generic(cw, len(ends)):
                walked = wire_route.wire_tree.walk(cw)
                m = tr.match(None, walked, ends) if walked and len(walked) == len(ends) - 1 else None
                if m is not None:
                    ay, ax = m[2]
                    src, segs = (ay, ax), drawn[uid]
                    sinks = [(ay + dy, ax + dx) for dy, dx in walked]
        if src is None:
            fixed.append((uid, drawn[uid]))
            continue
        c = lw.STRUCT_CLEAR
        others = [((b[0] - c, b[1] - c, b[2] + c, b[3] + c) if b in structures else b)
                  for b in boxes if not any(fan._holds(b, r[0]) for r in rects)]
        mine = [b for b in boxes if any(fan._holds(b, r[0]) for r in rects)]
        w = Wire(sig, src, sinks, segs, others, mine, limit)
        w.names = names
        for r, e in zip(rects, ends):
            kind = str(r[3] or "")
            k = min(sinks, key=lambda z: abs(z[0] - e[0]) + abs(z[1] - e[1]))
            if not kind.startswith("node:") or abs(k[0] - e[0]) + abs(k[1] - e[1]) > 3:
                continue
            for t, l, b, r2 in mine:
                # of a Bundle By Name the cluster alone, at its right end: a field is entered from the left
                if t <= k[0] <= b and l <= k[1] <= r2 and (k[1] >= r2 - 16 if "nMux" in kind else l + 5 <= k[1] <= r2 - 5):
                    w.inner.append(k)
                    break
        wires.append(w)
    for w in wires:
        w.pins = {z for v in wires if v is not w for z in [v.src] + v.sinks}
    low = lowest_through(wires, drawn, limit) if limit is not None else None
    if low is not None:
        low.low = min(low.src[0], low.sinks[0][0]) - maze.LANE
    return wires, fixed, structures


def round_names(w, structures, rest):
    """The ways that go round the names it runs through, each name a wall."""
    names = [n for n in w.names if over(w.segs, [n])]
    if not names:
        return []
    was = w.others
    try:
        # all of them first: round one name into the next is no gain
        for walls in (w.names, names):
            w.others = was + [n for n in walls if not any(n[0] <= y <= n[2] and n[1] <= x <= n[3] for y, x in [w.src] + w.sinks)]
            ways = draw(w, structures, rest, None)
            if ways:
                return ways
        return []
    finally:
        w.others = was


def draw(w, structures, rest, most, inner=False):
    """[(segments, table)] - other ways to draw the wire, against the other wires as they are."""
    # off the border of its frame, and up to it: what it costs decides
    if inner:
        return _inner(w, structures, rest)
    if w.low is not None:
        # under the code first; where there is no way, as any other wire
        was, w.others = w.others, w.others + [(-10 ** 6, -10 ** 6, w.low, 10 ** 6)]
        try:
            under = [way for edge in (maze.EDGE, 0) for way in _draw(w, structures, rest, None, (edge,))]
        finally:
            w.others = was
        if under:
            return under
    ways = [way for edge in ((maze.EDGE, 0) if w.limit is not None else (None,)) for way in _draw(w, structures, rest, most, (edge,))]
    # a tree with no way at the usual distance to the others: closer to them
    return ways or _draw(w, structures, rest, most, (None,)) or (_draw(w, structures, rest, most, (None,), lw.GAPS[1:]) if len(w.sinks) > 1 else [])


def _inner(w, structures, rest):
    """The ways into a terminal in the MIDDLE of its node - the cluster of a Bundle By Name, a pin on a
    subVI's upper edge - from above and from below: from the left it lies on the wire of the field in its row."""
    out = []
    ends = [{}, {}]
    for k in w.inner:
        for t, l, b, r in w.mine:
            if t <= k[0] <= b and l <= k[1] <= r and (t, l, b, r) not in structures:
                ends[0][k], ends[1][k] = t - maze.MARGIN - 1, b + maze.MARGIN + 1
                break
    if not ends[0]:
        return out
    offs = [(y - w.src[0], x - w.src[1]) for y, x in w.sinks]
    # of a tree also one such sink alone, the others entered as before
    ways = ends + ([{k: e[k]} for e in ends for k in e] if len(ends[0]) > 1 else [])
    for way in ways:
        for gap in lw.GAPS:
            if len(w.sinks) == 1:
                pts = maze.route(w.src, w.sinks[0], w.others, w.mine, wide=structures, lines=rest, limit=w.limit,
                                 cross=CROSS, back=BACK, gap=gap, end=way[w.sinks[0]], pins=w.pins)
                table = maze.encode(pts) if pts else None
                if table:
                    out.append((lw.pairs(pts), table))
                    break
            else:
                segs = maze.route_tree(w.src, w.sinks, w.others, w.mine, structures, rest, w.limit, cross=CROSS, back=BACK, ends=way, pins=w.pins)
                table = tr.encode([((p[0] - w.src[0], p[1] - w.src[1]), (q[0] - w.src[0], q[1] - w.src[1])) for p, q in segs], offs) if segs else None
                if table:
                    out.append((segs, table))
                break
    return out


def _draw(w, structures, rest, most, edges, gaps=lw.GAPS):
    out = []
    if len(w.sinks) == 1:
        for gap in gaps:
            pts = maze.route(w.src, w.sinks[0], w.others, w.mine, wide=structures, lines=rest,
                             limit=w.limit, cross=CROSS, back=BACK, gap=gap, most=most, edges=edges, pins=w.pins)
            table = maze.encode(pts) if pts else None
            if table:
                out.append((lw.pairs(pts), table))
                if len(pts) <= 4:
                    break
        return out
    sy, sx = w.src
    offs = [(y - sy, x - sx) for y, x in w.sinks]
    near = sorted(w.sinks, key=lambda k: abs(k[0] - sy) + abs(k[1] - sx))
    row = sorted(w.sinks, key=lambda k: (abs(k[0] - sy), abs(k[1] - sx)))
    orders = [near] + [o for o in (near[::-1], row) if o != near][:2]
    seen = set()
    for order in orders:
        if tuple(order) in seen:
            continue
        seen.add(tuple(order))
        segs = maze.route_tree(w.src, w.sinks, w.others, w.mine, structures, rest, w.limit,
                               order=order, cross=CROSS, back=BACK, most=most, edges=edges, pins=w.pins, gap=gaps[0])
        if not segs:
            continue
        table = tr.encode([((p[0] - sy, p[1] - sx), (q[0] - sy, q[1] - sx)) for p, q in segs], offs)
        if table:
            out.append((segs, table))
    return out


def refine_diagram(diag, geo, hot, limit, until, stats):
    wires, fixed, structures = read(diag, geo, hot, limit)
    if not wires:
        return []
    still = [s for _, segs in fixed for s in segs]
    log, seen = [], {}      # the boxes changes happened in; how many of them a wire has seen
    for _ in range(PASSES):
        changed = False
        # the dearest against the others first: it has the most to gain
        now = []
        for w in wires:
            rest = still + [s for v in wires if v is not w for s in v.segs]
            meet = w.meet(w.segs, rest)
            # behind an object first of all: a big diagram may run out of time
            now.append((meet + (BEHIND if any(lw._hit([p, q], w.others, 0) for p, q in w.segs) else 0), w))
        for _, w in sorted(now, key=lambda z: -z[0]):
            if time.time() > until:
                stats["outOfTime"] = stats.get("outOfTime", 0) + 1
                return [v for v in wires if v.table]
            box = _box(w.segs)
            if id(w) in seen and not any(_meet(box, b) for b in log[seen[id(w)]:]):
                continue                                   # nothing near it changed since it was tried
            seen[id(w)] = len(log)
            rest = still + [s for v in wires if v is not w for s in v.segs]
            blocked = any(lw._hit([p, q], w.others, 0) for p, q in w.segs)
            meet = w.meet(w.segs, rest)
            have = w.cost(w.segs) + meet + (BEHIND if blocked else 0)
            least = min(abs(w.src[0] - y) + abs(w.src[1] - x) + (0 if y == w.src[0] and x > w.src[1] else 2 * BEND)
                        for y, x in w.sinks)
            if len(w.sinks) == 1 and have <= least:
                continue                                   # nothing is cheaper than this
            best = None
            for segs, table in draw(w, structures, rest, have) + (draw(w, structures, rest, None, True) if meet >= TOUCH else []) + round_names(w, structures, rest):
                c = w.cost(segs) + w.meet(segs, rest)
                if c < have - 1 and (best is None or c < best[0]):
                    best = (c, segs, table)
            if best is None:
                continue
            log.append(box)
            w.segs, w.table = best[1], best[2]
            log.append(_box(w.segs))
            stats["rerouted"] = stats.get("rerouted", 0) + 1
            stats["saved"] = stats.get("saved", 0) + have - best[0]
            changed = True
        if not changed and not _together(wires, still, structures, limit, until, stats):
            break
    return [v for v in wires if v.table]


def _together(wires, still, structures, limit, until, stats):
    """A wire that lies on others, or on its frame's border, and has no way of its own: it and those beside it
    are taken out and drawn anew, it first and it last. True when that was cheaper anywhere."""
    better = False
    for w in wires:
        if time.time() > until:
            break
        on = [v for v in wires if v is not w and meet_cost(w.segs, v.segs) >= TOUCH]
        if not on and own_cost(w.segs, limit) - shape_cost(w.segs) < BACK:
            continue
        box = _box(w.segs, maze.WIRE_GAP)
        near = [v for v in wires if v is not w and v not in on and any(_meet(box, _box([s], 0)) for s in v.segs)
                and any(sum(_beside(p, q, a, b)) for p, q in w.segs for a, b in v.segs)]
        for group in ([w] + on, [w] + on + near):
            if len(group) > 6 or (group == [w] and near):
                continue
            others = still + [s for v in wires if v not in group for s in v.segs]
            was = [(v, v.segs, v.table) for v in group]
            have = _sum(group, others, limit)
            best = None
            for order in (group, group[::-1], group[1:] + group[:1]):
                done = []
                for v in order:
                    rest = others + [s for u in done for s in u.segs]
                    ways = draw(v, structures, rest, None) + draw(v, structures, rest, None, True)
                    if not ways:
                        break
                    v.segs, v.table = min(ways, key=lambda z: v.cost(z[0]) + v.meet(z[0], rest))
                    done.append(v)
                if len(done) == len(group):
                    c = _sum(group, others, limit)
                    if c < have - 1 and (best is None or c < best[0]):
                        best = (c, [(v, v.segs, v.table) for v in group])
                for v, segs, table in was:
                    v.segs, v.table = segs, table
            if best is not None:
                for v, segs, table in best[1]:
                    v.segs, v.table = segs, table
                stats["together"] = stats.get("together", 0) + 1
                better = True
                break
    return better


def _sum(group, others, limit):
    c = 0
    for i, v in enumerate(group):
        c += v.cost(v.segs) + v.meet(v.segs, others + [s for u in group[i + 1:] for s in u.segs])
    return c


def refine(text):
    root = ET.fromstring(text.encode("utf-8"))
    geo = wire_route.Geometry(root)
    hot = wire_route.Hotpoints(os.path.join(HERE, "aixml-pylabview", "parts"))
    parent = {c: q for q in root.iter() for c in q}
    stats, scopes = {}, {}
    for diag in root.iter():
        if diag.get("class") != "diag" or diag.find("signalList") is None:
            continue
        p = diag
        while p is not None and p.get("class") != "xNode":
            p = parent.get(p)
        if p is not None:
            continue                                       # an XNode's own diagram is never shown
        holder = parent.get(diag)
        owner = parent.get(holder) if holder is not None else None
        ob = owner.findtext("bounds") if owner is not None and holder.tag == "diagramList" else None
        limit = None
        if ob:
            v = [int(x) for x in ob.strip("() ").split(",")]
            limit = (lw.INSET, lw.INSET, v[2] - v[0] - lw.INSET, v[3] - v[1] - lw.INSET)
        scopes[diag] = limit
    # a flat sequence's tunnels first: the plan knows nothing of them
    moved, tables = lvbd_sequence_tunnels.align(sys.modules[__name__], root, geo, hot, scopes, stats)
    until = time.time() + SECONDS
    for diag, limit in scopes.items():
        for w in refine_diagram(diag, geo, hot, limit, until, stats):
            tables[w.sig.get("uid")] = w.table
    if not tables:
        return text, stats

    def swap(m):
        return m.group(1) + tables[m.group(2)] if m.group(2) in tables else m.group(0)
    text = re.sub(r'(<SL__arrayElement class="signal" uid="(\d+)">(?:(?!<SL__arrayElement class="signal").)*?<compressedWireTable>)[0-9A-Fa-f]*',
                  swap, text, flags=re.S)
    for uid, bounds in moved.items():
        text = re.sub(r'(class="seqTun" uid="%s">.*?<termBounds>)[^<]*' % uid, lambda m: m.group(1) + bounds, text, count=1, flags=re.S)
    return text, stats
