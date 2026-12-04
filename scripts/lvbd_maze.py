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
REACH = 160     # px round both ends that the route may use

E, S, W, N = 0, 1, 2, 3
STEP = ((0, 1), (1, 0), (0, -1), (-1, 0))          # (dy, dx)


def route(src, snk, boxes, own=(), tree=None, wide=(), lines=(), limit=None):
    """The route within REACH of the ends, else within FAR: round a whole structure that stands
    between them (a wire behind an event structure goes under it - the user's review, 2026-12-04)."""
    for reach in (REACH, FAR):
        pts = _route(src, snk, boxes, own, tree, wide, lines, reach, limit)
        if pts:
            return pts
    return None


def _route(src, snk, boxes, own, tree, wide, lines, reach, limit):
    """Points (y, x) from src to snk. boxes are (top, left, bottom, right) of the objects to keep
    off; own are those holding an end, which the route may touch but not cross."""
    (sy, sx), (ky, kx) = src, snk
    # a wire's end may lie INSIDE its node's box (the hotpoint of a subVI terminal is 8 px in):
    # the stub ends outside it, and the box is a wall up to the end
    ax, bx, own_walls = sx + STUB, kx - STUB, []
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
        elif t <= ky <= bb and l - 2 <= kx <= r:
            bx = min(bx, l - MARGIN - 1)
            own_walls.append((t, kx + 1, bb, r))
        elif box in wide:
            # a structure another branch of the tree ends on: round it, not behind it
            own_walls.append((t - WIDE + 1, l - WIDE + 1, bb + WIDE - 1, r + WIDE - 1))
        elif r - l > 6:
            own_walls.append((t, l + 3, bb, r - 3))
    a, b = (sy, ax), (ky, bx)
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
        # an object standing on an end's stub is passed as closely as it must be
        if any(t - m < y < bb + m and l - m < x < r + m for y, x in (a, b, src, snk)):
            m = 0
            if any(t < y < bb and l < x < r for y, x in (a, b)):
                continue
        walls.append((t - m, l - m, bb + m, r + m))
    walls += own_walls
    xs = {a[1], b[1]}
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
            ys.update((p[0] - WIRE_GAP, p[0] + WIRE_GAP))
        else:
            xs.update((p[1] - WIRE_GAP, p[1] + WIRE_GAP))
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
    by_row = sorted(walls)

    def blocked(y1, x1, y2, x2, wires=True):
        ly, hy, lx, hx = min(y1, y2), max(y1, y2), min(x1, x2), max(x1, x2)
        if wires:
            # not ALONG another wire; across it is fine
            for p, q in near:
                if ly == hy and p[0] == q[0] and abs(p[0] - ly) < WIRE_GAP and min(p[1], q[1]) < hx and lx < max(p[1], q[1]):
                    return True
                if lx == hx and p[1] == q[1] and abs(p[1] - lx) < WIRE_GAP and min(p[0], q[0]) < hy and ly < max(p[0], q[0]):
                    return True
        for t, l, bb, r in by_row:
            if t < hy + (ly == hy) and ly - (ly == hy) < bb and l < hx + (lx == hx) and lx - (lx == hx) < r:
                return True
        return False

    if blocked(b[0], b[1], ky, kx - 1, False) or (tree is None and blocked(sy, sx + 1, a[0], a[1], False)):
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
    while heap:
        _, g, node = heapq.heappop(heap)
        if g > best.get(node, 1 << 30):
            continue
        iy, ix, d = node
        first = d >= 4
        d %= 4
        if (iy, ix) == goal and d != W and not (first and d != E):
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
            key = (iy, ix, ny, nx) if (iy, ix) < (ny, nx) else (ny, nx, iy, ix)
            ok = free.get(key)
            if ok is None:
                ok = free[key] = not blocked(ys[iy], xs[ix], ys[ny], xs[nx])
            if not ok:
                continue
            step = abs(ys[ny] - ys[iy]) + abs(xs[nx] - xs[ix])
            ng = g + step + (BEND if nd != d or first else 0)
            nxt = (ny, nx, nd)
            if ng < best.get(nxt, 1 << 30):
                best[nxt] = ng
                came[nxt] = node
                h = abs(ys[ny] - b[0]) + abs(xs[nx] - b[1])
                heapq.heappush(heap, (ng + h, ng, nxt))
    return None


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


def route_tree(src, sinks, boxes, own=(), wide=(), lines=(), limit=None):
    """Segments ((y, x), (y, x)) of a tree from src to every sink, or None: the nearest sink
    first, each further one branching off what is drawn."""
    order = sorted(sinks, key=lambda k: abs(k[0] - src[0]) + abs(k[1] - src[1]))
    segs, leaves = [], set()
    for k in order:
        pts = route(src, k, boxes, own, tree=(segs, leaves) if segs else None, wide=wide, lines=lines, limit=limit)
        if not pts or len(pts) < 2:
            return None
        segs += list(zip(pts, pts[1:]))
        leaves.add(k)
    return segs
