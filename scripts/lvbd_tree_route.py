#!/usr/bin/env python3
"""lvbd_tree_route.py - our own geometry for FAN-OUT wires (three ends or more).

Imported by lvbd_fan_route.py, which runs after lvai_layout_diagram has saved a VI. Until
2026-12-01 every fan-out kept the tree LabVIEW's Clean Up Wire drew, and 46 % of those in our
generated builds came out with a dead stub past their ends or a detour, against 8 % in NI's
hand-drawn examples (docs/diagram-layout.md section 7).

**Where the ends are.** The saved table itself says it: walked (wire_tree.walk), it gives every
end's offset from the source hotpoint to the pixel, because LabVIEW wrote it for the positions the
objects have now. So the tree is planned in those offsets and needs no hotpoint model; the
model (wire_route.Hotpoints) only places the whole tree in the diagram, to keep it off objects,
and matches each end to its terminal.

**What is drawn.** Every sink is entered from the west, every tree leaves its source east, and of
these candidates the shortest free one wins (length plus BEND_COST per bend):
- a COMB: east to a spine, the spine through every sink's row, east from it into each sink
  (wire_tree.encode's shape, built here so other shapes share the encoder);
- a BUS: a trunk at one height, a tap down or up to each sink just west of it, the trunk ending
  in the farthest sink - the shape for sinks in successive columns, such as one cluster into
  three subVIs along the error rail.
A candidate is free when none of its segments passes within MARGIN of an object other than the
ones holding the segment's own ends; crossing another wire is allowed (the user's rule of
2026-10-19). LabVIEW's tree is replaced only where the chosen one is cheaper by at least GAIN.

Format (wire_tree.py): [n joints] 00 08 [n-2 codes] [n-1 lengths]; a bend is 00 (right/down) or
01 (left/up) relative to the heading, 03 ends a branch at a terminal, 04-07 are branch points
whose leaving directions depend on the heading (wire_tree.leaving). Every table built here is
walked again and must reproduce the sinks exactly, or it is dropped.
"""
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "aixml-pylabview"))
import wire_tree as wt  # noqa: E402

E, S, W, N = wt.E, wt.S, wt.W, wt.N
MARGIN = 3          # how far a segment keeps off every object but its own ends'
BEND_COST = 12      # px a bend is worth when candidates are compared
GAIN = 10           # LabVIEW's tree is replaced only when ours is cheaper by this much
TAP_IN = (8, 12, 16, 24)   # how far west of its sink a bus tap or a comb arm may come down
MATCH_TOL = 8       # px an end may sit from its terminal's estimated hotpoint when matched
# A run ALONGSIDE a structure keeps this far off its border, the structure holding one of the
# tree's ends included: a tunnel sits ON the border, so the spine of a comb into two loops came
# to stand MARGIN px beside both of them, over their whole height, and read as drawn on the
# border (the user's review of 2026-12-04, Producer Consumer.vi; docs/diagram-layout.md 7am).
# Only the arm that ends in the tunnel comes nearer.
STRUCT_CLEAR = 10
# ... as long as the tree off the border costs at most this much more than the one beside it: in
# Find Account.vi the only free tree off the For Loop's bottom ran under the error rail, 108 px
# longer, and read worse than the run along the border (measured 2026-12-04)
STRUCT_EXTRA = 60


# ---------------------------------------------------------------- the tree and its encoding

def _dir(a, b):
    dy, dx = b[0] - a[0], b[1] - a[1]
    if dy == 0 and dx > 0:
        return E
    if dy == 0 and dx < 0:
        return W
    if dx == 0 and dy > 0:
        return S
    if dx == 0 and dy < 0:
        return N
    raise ValueError("segment %r -> %r is not axis-aligned" % (a, b))


def _split(segments):
    """Split every segment at each point of the tree lying on it - a branch point on another
    segment's run. -> [(a, b)] of zero-free pieces."""
    pts = {p for s in segments for p in s}
    out = []
    for a, b in segments:
        if a == b:
            continue
        lo_y, hi_y, lo_x, hi_x = min(a[0], b[0]), max(a[0], b[0]), min(a[1], b[1]), max(a[1], b[1])
        on = sorted((p for p in pts if lo_y <= p[0] <= hi_y and lo_x <= p[1] <= hi_x
                     and (p[0] == a[0] == b[0] or p[1] == a[1] == b[1])),
                    key=lambda p: abs(p[0] - a[0]) + abs(p[1] - a[1]))
        for p, q in zip(on, on[1:]):
            if p != q:
                out.append((p, q))
    return out


def encode(segments, sinks):
    """The table of a tree given as axis-aligned segments from the source at (0, 0), or None
    where it is no tree, a sink is not a leaf, the source does not leave east, or a branch point
    needs directions the format has no code for."""
    adj = {}
    for a, b in _split(segments):
        adj.setdefault(a, set()).add(b)
        adj.setdefault(b, set()).add(a)
    if (0, 0) not in adj or len(adj[(0, 0)]) != 1:
        return None
    if sum(len(v) for v in adj.values()) // 2 != len(adj) - 1:
        return None                                   # a cycle or a second piece
    sinks = set(sinks)
    leaves = {p for p, v in adj.items() if len(v) == 1 and p != (0, 0)}
    if leaves != sinks:
        return None
    joints = []                                       # (length into it, code)

    def run(prev, p, heading):
        """follow straight on to the next point where something happens"""
        L = abs(p[0] - prev[0]) + abs(p[1] - prev[1])
        while True:
            nxt = [q for q in adj[p] if q != prev]
            if len(nxt) == 1 and _dir(p, nxt[0]) == heading and p not in sinks:
                L += abs(nxt[0][0] - p[0]) + abs(nxt[0][1] - p[1])
                prev, p = p, nxt[0]
                continue
            return p, prev, L, nxt

    def visit(prev, p, heading):
        p, prev, L, nxt = run(prev, p, heading)
        if not nxt:
            joints.append((L, 0x03))
            return True
        dirs = {_dir(p, q): q for q in nxt}
        if len(dirs) != len(nxt):
            return False
        if len(nxt) == 1:
            d = next(iter(dirs))
            if heading in (E, W):
                code = 0x00 if d == S else 0x01 if d == N else None
            else:
                code = 0x00 if d == E else 0x01 if d == W else None
            if code is None:
                return False
            joints.append((L, code))
            return visit(p, dirs[d], d)
        code = next((c for c in wt.BRANCH if set(wt.leaving(c, heading)) == set(dirs)), None)
        if code is None:
            return False
        joints.append((L, code))
        for d in wt.leaving(code, heading):
            if not visit(p, dirs[d], d):
                return False
        return True

    first = next(iter(adj[(0, 0)]))
    if _dir((0, 0), first) != E or not visit((0, 0), first, E):
        return None
    joints[-1] = (joints[-1][0], None)
    lens = [L for L, _ in joints]
    codes = [c for _, c in joints[:-1]]
    if any(v <= 0 for v in lens) or len(codes) + 2 > 0xFF:
        return None
    table = "%02X0008%s%s" % (len(codes) + 2, "".join("%02X" % c for c in codes),
                              "".join("%02X" % v if v < 255 else "FF%04X" % v for v in lens))
    back = wt.walk(table)
    if back is None or sorted(back) != sorted(sinks):
        return None
    return table


def length(segments):
    return sum(abs(a[0] - b[0]) + abs(a[1] - b[1]) for a, b in segments)


def bends(table):
    p = wt.parse(table)
    return sum(1 for c in p[1] if c in (0x00, 0x01)) if p else 0


def cost(segments, table):
    return length(segments) + BEND_COST * bends(table)


# ---------------------------------------------------------------- candidate trees

def comb(sinks, xs):
    """east to spine x, the spine through every sink row, east into each sink"""
    if any(dx <= xs for _, dx in sinks):
        return None
    rows = sorted({dy for dy, _ in sinks} | {0})
    if len({dy for dy, _ in sinks}) != len(sinks):
        return None                                   # two sinks on one row: not a comb
    segs = [((0, 0), (0, xs))]
    segs += [((a, xs), (b, xs)) for a, b in zip(rows, rows[1:])]
    segs += [((dy, xs), (dy, dx)) for dy, dx in sinks]
    return segs


def comb_bus(sinks, xs, drop, tin):
    """a comb whose rows with SEVERAL sinks are buses: east to the spine at xs; a sink alone on
    its row is reached straight along it, the sinks sharing a row by a bus `drop` px under or over
    it with a tap `tin` px west of each. Build ATM Message's Amount fed Round, = and two Format
    Into Strings on one row: the plain comb refuses a shared row, and the bus found room only
    under the error rail, four branches across it (the user's review of 2026-12-02, 7w)."""
    rows = {}
    for i, (dy, dx) in enumerate(sinks):
        rows.setdefault(dy, []).append(i)
    if all(len(v) == 1 for v in rows.values()) or any(dx <= xs for _, dx in sinks):
        return None
    segs = [((0, 0), (0, xs))]
    stops = {0}
    for dy, idx in rows.items():
        if len(idx) == 1:
            stops.add(dy)
            segs.append(((dy, xs), (dy, sinks[idx[0]][1])))
            continue
        y = dy + drop
        if any(r == y for r in rows) or y == 0:
            return None
        taps = sorted(sinks[i][1] - tin for i in idx)
        if taps[0] <= xs:
            return None
        stops.add(y)
        segs.append(((y, xs), (y, taps[-1])))
        for i in idx:
            tx = sinks[i][1] - tin
            segs.append(((y, tx), (dy, tx)))
            segs.append(((dy, tx), (dy, sinks[i][1])))
    ys = sorted(stops)
    segs += [((a, xs), (b, xs)) for a, b in zip(ys, ys[1:])]
    return segs


def bus(sinks, y, taps):
    """a trunk at height y: east from the source (stepping to y first, where y != 0), a tap at
    taps[i] down or up to sink i, the trunk ending in the farthest sink"""
    order = sorted(range(len(sinks)), key=lambda i: sinks[i][1])
    last = order[-1]
    segs = []
    x0 = min(taps[i] for i in order)
    if y != 0:
        step = x0 - TAP_IN[0] if x0 - TAP_IN[0] > 0 else x0 // 2
        if step <= 0:
            return None
        segs += [((0, 0), (0, step)), ((0, step), (y, step))]
        start = (y, step)
    else:
        start = (0, 0)
    xt = taps[last]
    if start[1] >= xt:
        return None
    segs.append((start, (y, xt)))
    for i in order:
        dy, dx = sinks[i]
        tx = taps[i]
        if tx >= dx or tx <= start[1] and i != last:
            return None
        if dy != y:
            segs.append(((y, tx), (dy, tx)))
        segs.append(((dy, tx), (dy, dx)))
    xs_ = [taps[i] for i in order]
    if len(set(xs_)) != len(xs_):
        return None
    return segs


def candidates(sinks):
    """every comb spine and bus height worth trying, nearest the default first"""
    min_dx = min(dx for _, dx in sinks)
    for xs in sorted(range(4, min_dx - 3), key=lambda v: abs(v - wt_junction(min_dx))):
        segs = comb(sinks, xs)
        if segs:
            yield segs
    for xs in (sorted(range(4, min_dx - 3), key=lambda v: abs(v - wt_junction(min_dx)))
               if os.environ.get("LVBD_NO_COMB_BUS") != "1" else []):
        for drop in (8, -8, 12, -12):
            for tin in TAP_IN:
                segs = comb_bus(sinks, xs, drop, tin)
                if segs:
                    yield segs
    ys = sorted({dy for dy, _ in sinks})
    lo, hi = min(ys + [0]) - 60, max(ys + [0]) + 60
    for y in sorted(range(lo, hi + 1, 2), key=lambda v: abs(v)):
        for tin in TAP_IN:
            taps = [dx - tin for _, dx in sinks]
            segs = bus(sinks, y, taps)
            if segs:
                yield segs


def wt_junction(min_dx):
    return min_dx - 22 if min_dx > 30 else min_dx // 2


# ---------------------------------------------------------------- placing a tree in its diagram

def match(src_est, sink_offsets, term_ests):
    """Which terminal is which end. -> (source index, [terminal index per sink], anchor) or None.
    The anchor is the source hotpoint that fits the estimates best; the ends' offsets stay exact."""
    best = None
    for s, (sy, sx) in enumerate(term_ests):
        rest = [i for i in range(len(term_ests)) if i != s]
        used, assign, err = set(), [], 0
        for dy, dx in sink_offsets:
            k = min((i for i in rest if i not in used),
                    key=lambda i: abs(term_ests[i][0] - sy - dy) + abs(term_ests[i][1] - sx - dx), default=None)
            if k is None:
                break
            e = abs(term_ests[k][0] - sy - dy) + abs(term_ests[k][1] - sx - dx)
            if e > 2 * MATCH_TOL:
                break
            used.add(k)
            assign.append(k)
            err += e
        else:
            if best is None or err < best[0]:
                best = (err, s, assign)
    if best is None:
        return None
    _, s, assign = best
    # the anchor: the mean of what each matched end says the source is
    pts = [term_ests[s]] + [(term_ests[k][0] - dy, term_ests[k][1] - dx)
                            for k, (dy, dx) in zip(assign, sink_offsets)]
    return s, assign, (round(sum(p[0] for p in pts) / len(pts)), round(sum(p[1] for p in pts) / len(pts)))


def beside(segments, anchor, boxes, wide, own):
    """True when a segment runs alongside the border of a structure (the boxes named by `wide`),
    outside it and nearer than STRUCT_CLEAR - the arm that ends in that structure excepted."""
    ay, ax = anchor
    for a, b in segments:
        if a == b:
            continue
        lo_y, hi_y = min(a[0], b[0]) + ay, max(a[0], b[0]) + ay
        lo_x, hi_x = min(a[1], b[1]) + ax, max(a[1], b[1]) + ax
        allowed = own.get(a, set()) | own.get(b, set())
        for i in wide:
            if i in allowed:
                continue
            t, l, bb, r = boxes[i]
            if lo_x == hi_x:
                if lo_y < bb and t < hi_y and (l - STRUCT_CLEAR < lo_x <= l or r <= lo_x < r + STRUCT_CLEAR):
                    return True
            elif lo_x < r and l < hi_x and (t - STRUCT_CLEAR < lo_y <= t or bb <= lo_y < bb + STRUCT_CLEAR):
                return True
    return False


def free(segments, anchor, boxes, own, extra=None):
    """True when no segment runs within MARGIN of a box, a box holding the segment's own end
    excepted: own maps a tree point (a source or sink offset) to the boxes allowed there; and
    when extra(a, b), given a segment in DIAGRAM coordinates, does not refuse it (a run along
    another wire, lvbd_fan_route.along)."""
    ay, ax = anchor
    for a, b in segments:
        if extra is not None and extra((a[0] + ay, a[1] + ax), (b[0] + ay, b[1] + ax)):
            return False
        lo_y, hi_y = min(a[0], b[0]) + ay, max(a[0], b[0]) + ay
        lo_x, hi_x = min(a[1], b[1]) + ax, max(a[1], b[1]) + ax
        allowed = own.get(a, set()) | own.get(b, set())
        for i, (t, l, bb, r) in enumerate(boxes):
            if i in allowed:
                continue
            if t - MARGIN < hi_y and lo_y < bb + MARGIN and l - MARGIN < hi_x and lo_x < r + MARGIN:
                return False
    return True


def route(current, anchor, boxes, own, extra=None, wide=(), drawn=None):
    """-> (table, why) for a better tree than `current`, or (None, why). `drawn`: the current
    tree's segments from its source. A tree that would run alongside a structure (`wide`) gives
    way to the cheapest free one that does not, if that costs at most STRUCT_EXTRA more."""
    p = wt.parse(current)
    if not p or p[2] is None:
        return None, "undecoded"
    if p[3] != 0x08 or p[4]:
        return None, "not east or passes a terminal"
    sinks = wt.walk(current)
    if not sinks or any(dx <= 6 for _, dx in sinks):
        return None, "a sink left of the source"
    cur_len = sum(p[2])
    cur_cost = cur_len + BEND_COST * sum(1 for c in p[1] if c in (0x00, 0x01))
    best = clear = None          # the cheapest free tree, and the cheapest one off every border
    for segs in candidates(sinks):
        c0 = length(segs)
        if best is not None and c0 >= best[0] and (not wide or clear is not None and c0 >= clear[0]):
            continue
        if not free(segs, anchor, boxes, own, extra):
            continue
        hugs = bool(wide) and beside(segs, anchor, boxes, wide, own)
        table = encode(segs, sinks)
        if table is None:
            # encode() walks every table back and refuses one that does not reach the same ENDS;
            # their ORDER may differ from LabVIEW's - its save kept 64 of 64 such tables unchanged
            # on ATM_20261118_kalt2, 20 of them reordered, with no repair in its log (2026-12-01)
            continue
        c = cost(segs, table)
        if best is None or c < best[0]:
            best = (c, table, hugs)
        if not hugs and (clear is None or c < clear[0]):
            clear = (c, table)
    if best is None:
        return None, "no free tree"
    ours = best[0] <= cur_cost - GAIN
    # what the wire would be without the border rule: our cheapest tree, or the one drawn
    ref_cost, ref_hugs = ((best[0], best[2]) if ours
                          else (cur_cost, bool(wide and drawn) and beside(drawn, anchor, boxes, wide, own)))
    if ref_hugs and clear is not None and clear[0] <= ref_cost + STRUCT_EXTRA:
        return clear[1], "off the border, cost %d -> %d" % (cur_cost, clear[0])
    if not ours:
        return None, "LabVIEW's is as good"
    return best[1], "cost %d -> %d" % (cur_cost, best[0])
