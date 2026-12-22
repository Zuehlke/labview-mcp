"""lvbd_maze.py - an orthogonal route for one wire round the objects of its diagram.

    route(src, snk, boxes, own) -> [(y, x), ...] or None
    encode(points) -> compressedWireTable text of a two-ended wire

The plain shapes of lvbd_fan_route.routes - straight, one vertical, two verticals - reach most
wires; this is for the rest: a sink left of its source, a row of nodes between the ends. A* over
the grid the objects span: a line MARGIN + 1 px off every box edge, the rows of both ends. The
wire leaves its source eastwards and enters its sink eastwards, as LabVIEW draws it; a bend costs
BEND px, so the route with fewer bends wins over a slightly shorter one.
"""
import bisect
import heapq

MARGIN = 3      # px a route keeps off every object
STUB = 6        # px straight out of the source and into the sink
BEND = 24       # px a bend is worth
WIDE = 10       # px a route keeps off the border of a structure it starts or ends on
WIRE_GAP = 6    # px between two wires running side by side
LANE = 12       # px above or below an end where a wire may turn back
FAR = 600       # px for the second try
EDGE = 6        # px a run keeps off the inside of its frame's border: only a wire's own row goes up to it
EDGES = (EDGE, 0, None)     # else up to the frame's limit, else, where nothing else is left, on the border itself
PIN = 14        # px from a terminal within which a wire across its wire hides that the wire arrives: the hotpoint
                # is 8 px inside a subVI, so that is 6 px of wire
COVER = 140     # px such a crossing is worth beside CROSS
REACH = 160     # px round both ends that the route may use

E, S, W, N = 0, 1, 2, 3
STEP = ((0, 1), (1, 0), (0, -1), (-1, 0))          # (dy, dx)


def route(src, snk, boxes, own=(), tree=None, wide=(), lines=(), limit=None, cross=0, back=0, gap=None, most=None,
          edges=EDGES, end=None, pins=()):
    """The route within REACH of the ends, else within FAR: round a whole structure that stands
    between them (a wire behind an event structure goes under it - the user's review, 2026-12-04).
    cross and back: px a crossing of one of lines, and a run to the left, are worth; 0 as before. most: a route that costs more is not looked for.
    edges: px to keep off the inside of the frame's border, the first that has a route.
    end: the y a wire comes down (or up) from to a sink INSIDE its node's box, just outside it; None
    for the usual way in, from the left.
    pins: the ends (y, x) of the other wires; a crossing within PIN of one costs COVER more."""
    for edge in edges if limit is not None else (None,):
        for reach in (REACH, FAR):
            pts = _route(src, snk, boxes, own, tree, wide, lines, reach, limit, cross, back, WIRE_GAP if gap is None else gap, most, edge, end, pins)
            if pts:
                return pts
            if pts is False:
                break
    return None


def _route(src, snk, boxes, own, tree, wide, lines, reach, limit, cross=0, back=0, gap=WIRE_GAP, most=None, edge=None, end=None, pins=()):
    """Points (y, x) from src to snk; False where every way ended before the edge of the reach, so a larger
    one finds none either. boxes are (top, left, bottom, right) of the objects to keep
    off; own are those holding an end, which the route may touch but not cross."""
    (sy, sx), (ky, kx) = src, snk
    # a wire's end may lie INSIDE its node's box (the hotpoint of a subVI terminal is 8 px in):
    # the stub ends outside it, and the box is a wall up to the end
    ax, bx, own_walls, round_it = sx + STUB, kx - STUB, [], []
    for box in own:
        t, l, bb, r = box
        if box in wide and t <= sy <= bb and abs(sx - r) <= 3:
            # out of a structure's tunnel: straight out to WIDE px off its border, and no nearer
            # to the border anywhere else
            ax = max(ax, r + WIDE)
            own_walls += [(t - WIDE + 1, l, sy - 2, r + WIDE - 1), (sy + 2, l, bb + WIDE - 1, r + WIDE - 1)]
        elif box in wide and t <= ky <= bb and abs(kx - l) <= 3:
            bx = min(bx, l - WIDE)
            own_walls += [(t - WIDE + 1, l - WIDE + 1, ky - 2, r), (ky + 2, l - WIDE + 1, bb + WIDE - 1, r)]
        elif t <= sy <= bb and l <= sx <= r + 2:
            ax = max(ax, r + MARGIN + 1)
            own_walls.append((t, l, bb, sx - 1))
        elif end is not None and t <= ky <= bb and l <= kx <= r:
            own_walls.append((t, l, bb, r))
        elif t <= ky <= bb and l - 2 <= kx <= r:
            bx = min(bx, l - MARGIN - 1)
            own_walls.append((t, kx + 1, bb, r))
            if box not in wide and kx > l:
                # in along its own row alone: up through the node to the pin was a way too
                own_walls += [(t, l, ky - 1, r), (ky + 1, l, bb, r)]
        elif box in wide:
            # a structure another branch of the tree ends on: round it, not behind it
            round_it.append((t - WIDE + 1, l - WIDE + 1, bb + WIDE - 1, r + WIDE - 1))
            own_walls.append(round_it[-1])
        elif r - l > 6:
            round_it.append(box)
            own_walls.append(box)
    if edge is not None and limit is not None:
        # off the inside of the border: a tunnel's wire goes straight out to there before it turns (the
        # user's review, 2026-12-22: a wire came down 3 px beside an Event Structure's border)
        T, L, B, R = limit[0] + edge, limit[1] + edge, limit[2] - edge, limit[3] - edge
        if sx < L:
            ax = max(ax, L + 1)
        if kx > R:
            bx = min(bx, R - 1)
        big = 10 ** 6
        for x0, x1, rows in ((-big, L, [y for y, x in (src, snk) if x <= L]), (R, big, [y for y, x in (src, snk) if x >= R])):
            top = -big
            for y in sorted(set(rows)):
                if y - 1 > top:
                    own_walls.append((top, x0, y - 1, x1))
                top = y + 1
            own_walls.append((top, x0, big, x1))
        if T < min(sy, ky):
            own_walls.append((-big, -big, T, big))
        if B > max(sy, ky):
            own_walls.append((B, -big, big, big))
    # another object within the stub: turn before it. It was no wall at all then, and a wire ran behind a whole
    # For Loop whose border stood 9 px off its node (2026-12-22)
    src_edge = max([r for t, l, bb, r in own if t <= sy <= bb and l <= sx <= r + 2] or [sx])
    snk_edge = min([l for t, l, bb, r in own if t <= ky <= bb and l - 2 <= kx <= r] or [kx])
    for t, l, bb, r in list(boxes) + round_it:
        if t < sy < bb and src_edge < l - 1 and l <= ax < r:
            ax = l - 1
        if end is None and t < ky < bb and snk_edge > r + 1 and l < bx <= r:
            bx = r + 1
    a, b = (sy, ax), ((ky, bx) if end is None else (end, kx))
    if limit is not None:
        # the inside of the structure this diagram is a frame of: nothing is drawn past it
        T, L, B, R = limit
        # the ends themselves stand on the border: tunnels
        T, L = min(T, sy - 1, ky - 1), min(L, sx - 1, kx - 1)
        B, R = max(B, sy + 1, ky + 1), max(R, sx + 1, kx + 1)
        big = 10 ** 6
        own_walls += [(-big, -big, T, big), (B, -big, big, big), (-big, -big, big, L), (-big, R, big, big)]
    lo_y, hi_y = min(sy, ky) - reach, max(sy, ky) + reach
    lo_x, hi_x = min(sx, kx) - reach, max(sx, kx) + reach
    walls = []
    for t, l, bb, r in boxes:
        if bb < lo_y or t > hi_y or r < lo_x or l > hi_x:
            continue
        m = MARGIN
        mt = ml = mb = mr = m
        # an object standing on an end's stub is passed as closely as it must be, on the side the stub is at:
        # on all four, a wire that started 3 px left of a constant ran on 1 px under it (2026-12-22)
        close = [(y, x) for y, x in (a, b, src, snk) if t - m < y < bb + m and l - m < x < r + m]
        if close:
            if any(t < y < bb and l < x < r for y, x in (a, b)):
                continue
            for y, x in close:
                ml, mr = 0 if x <= l else ml, 0 if x >= r else mr
                mt, mb = 0 if y <= t else mt, 0 if y >= bb else mb
                if t < y < bb and l < x < r:
                    mt = ml = mb = mr = 0
        walls.append((t - mt, l - ml, bb + mb, r + mr))
    walls += own_walls
    xs = {a[1], b[1]}
    if pins:
        xs.update((a[1] + PIN, b[1] - PIN))
    # a lane above and below each end, for the turn of a wire that runs back
    ys = {a[0], b[0], sy - LANE, sy + LANE, ky - LANE, ky + LANE}
    for t, l, bb, r in walls:
        xs.update((l - 1, r + 1))
        ys.update((t - 1, bb + 1))
    # the wires drawn before: a lane beside each of their runs
    near = [(p, q) for p, q in lines
            if max(p[0], q[0]) >= lo_y and min(p[0], q[0]) <= hi_y and max(p[1], q[1]) >= lo_x and min(p[1], q[1]) <= hi_x]
    for p, q in near:
        if p[0] == q[0]:
            ys.update((p[0] - gap, p[0] + gap))
        else:
            xs.update((p[1] - gap, p[1] + gap))
    # a branch of a tree starts on the tree: at a corner, or where a run passes the sink's row
    # or the column of its stub, and leaves it sideways
    seeds = {}
    if tree is not None:
        segs, leaves = tree
        cand = set()
        for p, q in segs:
            cand.update((p, q))
            if p[0] == q[0] and min(p[1], q[1]) < b[1] < max(p[1], q[1]):
                cand.add((p[0], b[1]))
            if p[1] == q[1] and min(p[0], q[0]) < b[0] < max(p[0], q[0]):
                cand.add((b[0], p[1]))
            # and on a run: just out of the source, just before the border of a structure
            if p[0] == q[0] and abs(p[1] - q[1]) >= STUB + WIDE:
                cand.update(((p[0], min(p[1], q[1]) + STUB), (p[0], max(p[1], q[1]) - WIDE)))
        # and where the stub ends: with a structure close behind the node nothing else is left of it
        if any(p[0] == q[0] == sy and min(p[1], q[1]) <= a[1] <= max(p[1], q[1]) for p, q in segs):
            cand.add(a)
        for c in cand:
            if c in leaves or c == src or (c[0] == sy and c[1] < a[1]):
                continue
            along = set()
            for p, q in segs:
                if p[0] == q[0] == c[0] and min(p[1], q[1]) <= c[1] <= max(p[1], q[1]):
                    if c[1] < max(p[1], q[1]):
                        along.add(E)
                    if c[1] > min(p[1], q[1]):
                        along.add(W)
                if p[1] == q[1] == c[1] and min(p[0], q[0]) <= c[0] <= max(p[0], q[0]):
                    if c[0] < max(p[0], q[0]):
                        along.add(S)
                    if c[0] > min(p[0], q[0]):
                        along.add(N)
            seeds[c] = [d for d in (E, S, W, N) if d not in along]
    xs = sorted({x for x in xs if lo_x <= x <= hi_x} | {a[1], b[1]} | {c[1] for c in seeds})
    ys = sorted({y for y in ys if lo_y <= y <= hi_y} | {a[0], b[0]} | {c[0] for c in seeds})

    # what lies on one grid line is looked up once: 137 000 steps of the Car Wash main VI each went
    # over every wall and wire (2026-12-22)
    lying = [(p[0], min(p[1], q[1]), max(p[1], q[1])) for p, q in near if p[0] == q[0]]
    standing = [(p[1], min(p[0], q[0]), max(p[0], q[0])) for p, q in near if p[1] == q[1]]
    rows, cols = {}, {}

    def on_row(y):
        """(walls across the row, wires along it, wires that cross it), as x spans and columns"""
        got = rows.get(y)
        if got is None:
            got = rows[y] = ([(l, r) for t, l, bb, r in walls if t < y + 1 and y - 1 < bb],
                             [(lo, hi) for v, lo, hi in lying if abs(v - y) < gap],
                             [v for v, lo, hi in standing if lo < y < hi])
        return got

    def on_col(x):
        got = cols.get(x)
        if got is None:
            got = cols[x] = ([(t, bb) for t, l, bb, r in walls if l < x + 1 and x - 1 < r],
                             [(lo, hi) for v, lo, hi in standing if abs(v - x) < gap],
                             [v for v, lo, hi in lying if lo < x < hi])
            got[2].extend([v for v in got[2] if covers(v, x)] * (COVER // cross) if cross else [])
        return got

    def covers(y, x):
        return any(py == y and abs(px - x) <= PIN for py, px in pins)

    def blocked(y1, x1, y2, x2, wires=True):
        """not through a wall, not ALONG another wire; across one is fine"""
        if y1 == y2 and x1 == x2:
            return any(l < x1 + 1 and x1 - 1 < r for l, r in on_row(y1)[0])
        if y1 == y2:
            spans, beside, _ = on_row(y1)
            lo, hi = (x1, x2) if x1 < x2 else (x2, x1)
        else:
            spans, beside, _ = on_col(x1)
            lo, hi = (y1, y2) if y1 < y2 else (y2, y1)
        for a0, a1 in spans:
            if a0 < hi and lo < a1:
                return True
        if wires:
            for a0, a1 in beside:
                if a0 < hi and lo < a1:
                    return True
        return False

    def crossed(y1, x1, y2, x2):
        """crossings of the step with the wires drawn; one on a grid line counts once"""
        lo, hi = (min(x1, x2), max(x1, x2)) if y1 == y2 else (min(y1, y2), max(y1, y2))
        return sum(1 for v in (on_row(y1) if y1 == y2 else on_col(x1))[2] if lo < v <= hi)

    if (end is None and blocked(b[0], b[1], ky, kx - 1, False)) or (tree is None and blocked(sy, sx + 1, a[0], a[1], False)):
        return None
    goal = (ys.index(b[0]), xs.index(b[1]))
    best, came, heap = {}, {}, []
    if tree is None:
        start = (ys.index(a[0]), xs.index(a[1]), E)
        best[start] = 0
        heap.append((0, 0, start))
    else:
        for c, dirs in seeds.items():
            iy, ix = ys.index(c[0]), xs.index(c[1])
            for d in dirs:
                # the state BEFORE the first step: heading d, so the step goes on straight
                best[(iy, ix, d + 4)] = 0
                heap.append((abs(c[0] - b[0]) + abs(c[1] - b[1]), 0, (iy, ix, d + 4)))
        heapq.heapify(heap)
    free = {}

    def step_cost(iy, ix, ny, nx):
        """0 where the step is blocked, else 1 and what it crosses"""
        key = (iy, ix, ny, nx) if (iy, ix) < (ny, nx) else (ny, nx, iy, ix)
        ok = free.get(key)
        if ok is None:
            ok = 0 if blocked(ys[iy], xs[ix], ys[ny], xs[nx]) else 1
            if ok and cross:
                ok += cross * crossed(ys[iy], xs[ix], ys[ny], xs[nx])
            free[key] = ok
        return ok

    inside = True
    while heap:
        _, g, node = heapq.heappop(heap)
        if g > best.get(node, 1 << 30):
            continue
        iy, ix, d = node
        if not (0 < iy < len(ys) - 1 and 0 < ix < len(xs) - 1):
            inside = False
        first = d >= 4
        d %= 4
        if (iy, ix) == goal and (d != W and not (first and d != E) if end is None else d != (N if end < ky else S) and not first):
            pts = [(ky, kx), (ys[iy], xs[ix])]
            while node in came:
                node = came[node]
                pts.append((ys[node[0]], xs[node[1]]))
            if tree is None:
                pts.append((sy, sx))
            return tidy(pts[::-1])
        for nd in ((d,) if first else (E, S, W, N)):
            if (nd + 2) % 4 == d:
                continue
            ny, nx = iy + STEP[nd][0], ix + STEP[nd][1]
            if not (0 <= ny < len(ys) and 0 <= nx < len(xs)):
                continue
            ok = step_cost(iy, ix, ny, nx)
            if not ok:
                continue
            step = abs(ys[ny] - ys[iy]) + abs(xs[nx] - xs[ix])
            ng = g + step + (BEND if nd != d or first else 0) + ok - 1
            if back and nd == W and (d != W or first):
                ng += back
            nxt = (ny, nx, nd)
            if ng < best.get(nxt, 1 << 30):
                best[nxt] = ng
                came[nxt] = node
                h = abs(ys[ny] - b[0]) + abs(xs[nx] - b[1])
                if end is None:
                    # the bends still to come: it enters the sink eastwards, in the sink's row
                    h += (BEND if nd in (S, N) else 2 * BEND if ys[ny] != b[0] or nd == W else 0)
                if most is not None and ng + h > most:
                    continue
                heapq.heappush(heap, (ng + h, ng, nxt))
    return False if inside else None


def tidy(pts):
    """The points with repeated and collinear ones taken out."""
    out = []
    for p in pts:
        if out and p == out[-1]:
            continue
        if len(out) >= 2 and ((out[-2][0] == out[-1][0] == p[0]) or (out[-2][1] == out[-1][1] == p[1])):
            out[-1] = p
        else:
            out.append(p)
    return out


def _len(v):
    return "%02X" % v if v < 255 else "FF%04X" % v


def encode(pts):
    """The table of a route that starts eastwards and alternates horizontal and vertical runs, or
    None where it does not."""
    n = len(pts)
    if n < 2 or n > 250:
        return None
    segs = []
    for k, (p, q) in enumerate(zip(pts, pts[1:])):
        dy, dx = q[0] - p[0], q[1] - p[1]
        if (dy != 0) == (dx != 0) or (dx != 0) != (k % 2 == 0):
            return None
        segs.append((dy, dx))
    if segs[0][1] <= 0:
        return None
    dirs = "".join("%02X" % (1 if dy + dx < 0 else 0) for dy, dx in segs[1:])
    lens = "".join(_len(abs(dy + dx)) for dy, dx in segs[:-1])
    return "%02X08%s%s" % (n, dirs, lens)


def route_tree(src, sinks, boxes, own=(), wide=(), lines=(), limit=None, order=None, cross=0, back=0, most=None,
               edges=EDGES, ends=None, pins=(), gap=None):
    """Segments ((y, x), (y, x)) of a tree from src to every sink, or None: the nearest sink
    first, each further one branching off what is drawn."""
    order = order or sorted(sinks, key=lambda k: abs(k[0] - src[0]) + abs(k[1] - src[1]))
    segs, leaves, spent = [], set(), 0
    for k in order:
        pts = route(src, k, boxes, own, tree=(segs, leaves) if segs else None, wide=wide, lines=lines, limit=limit,
                    cross=cross, back=back, most=None if most is None else most - spent, edges=edges, end=(ends or {}).get(k), pins=pins, gap=gap)
        if not pts or len(pts) < 2:
            return None
        segs += list(zip(pts, pts[1:]))
        # what the branch costs at least, off what the next may cost
        spent += sum(abs(p[0] - q[0]) + abs(p[1] - q[1]) for p, q in zip(pts, pts[1:])) + BEND * (len(pts) - 2)
        leaves.add(k)
    return segs
