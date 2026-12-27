"""Write a layout plan straight into a block-diagram heap (pylabview's <name>_BDHb.xml).

    lvbd_layout_write.py <BDHb.xml> <plan.json> [--check]

The plan names every object of the dump by diagram id and index in All Objects[], with the box it
had and the box it gets, both in the top-level diagram's coordinates. The heap keeps an object's
bounds relative to the structure that owns its diagram, so the script walks both side by side:
a diagram's zPlaneList is All Objects[] in the same order, and each pair is checked by position
before anything is written. One object that cannot be paired, and nothing is written (exit 2).

A cluster constant's pane holds the constant's absolute place and moves with it.

The wires whose ends moved against each other get tables of their own (rewire): the plain shapes
of lvbd_fan_route, a vertical centred in the gap where the wire passes a node, lvbd_maze round
what stands between, a lane under both nodes for a wire that runs backwards; then the wires of a
gap are spread over its columns (channels) and no wire is left lying on another (unstack). A wire
none of them can draw keeps its table, and LabVIEW bends it to its terminals on load. The heap is
patched as TEXT, line by line: only rectangles and wire tables change.

Environment: LVBD_WRITE_KEEP=<folder> keeps heap and plan of every VI written, LVBD_WIRE_DEBUG=1
says on stderr how each wire was drawn, LVBD_CHANNELS=0 and LVBD_UNSTACK=0 switch those passes off.
docs/diagram-layout.md section 8.
"""
import json
import os
import re
import sys
import xml.etree.ElementTree as ET
from xml.parsers import expat

NEAR = 8          # a primitive's bounds are up to 6 px larger than what VI Server answers


def rect(e, tag):
    c = e.find(tag)
    return [int(x) for x in c.text.strip("() ").split(",")]     # top, left, bottom, right


def put(e, tag, r):
    e.find(tag).text = "(%d, %d, %d, %d)" % tuple(r)


class Heap:
    def __init__(self, root):
        self.root = root
        self.defs = {}
        for e in root.iter():
            if e.get("uid") is not None and (e.get("class") is not None or len(e)):
                self.defs.setdefault(e.get("uid"), e)

    def resolve(self, e):
        if e is not None and e.get("class") is None and not len(e):
            return self.defs.get(e.get("uid"), e)
        return e

    def geometry(self, e):
        """The element that holds an object's rectangle, and the tag it is in."""
        e = self.resolve(e)
        if e is None:
            return None
        if e.find("bounds") is not None:
            return e, "bounds"
        if e.find("termBounds") is not None:
            return e, "termBounds"
        for holder in (e, self.resolve(e.find("dco"))):
            if holder is None:
                continue
            ddo = holder.find("ddo")
            if ddo is not None and ddo.find("bounds") is not None:
                return ddo, "bounds"
            if holder.find("termBounds") is not None:
                return holder, "termBounds"
        return None


class Writer:
    def __init__(self, heap, plan):
        self.heap = heap
        self.by_diagram = {}
        for o in plan["objects"]:
            self.by_diagram.setdefault(o["d"], []).append(o)
        for objects in self.by_diagram.values():
            objects.sort(key=lambda o: o["i"])
        self.edits = []            # (element, tag, rectangle)
        self.unmatched = []
        self.ports_unmatched = []
        self.matched = 0
        self.ports = 0
        self.seen = set()

    # ---- one diagram: old and new absolute position of its coordinate origin
    def diagram(self, diag, did, old_o, new_o, owner_dw=0):
        self.seen.add(did)
        plane = diag.find("zPlaneList")
        entries = [] if plane is None else [self.heap.geometry(c) for c in plane]
        used = [False] * len(entries)
        at = 0
        for o in self.by_diagram.get(did, []):
            if o["c"] == "Decoration":
                continue        # a comment's arrow: an attachment of its comment, drawn from it
            ol, ot = o["o"][0], o["o"][1]

            def fits(k):
                if used[k] or entries[k] is None:
                    return False
                e, tag = entries[k]
                if e.get("class") == "attachment":
                    return False
                r = rect(e, tag)
                dl, dt = ol - old_o[0] - r[1], ot - old_o[1] - r[0]
                if abs(dl) <= NEAR and abs(dt) <= NEAR:
                    return True
                # a constant drawn as an ICON - a static VI reference: the dump answers the icon,
                # a part of the constant that stands out of its bounds (the tester VI of every DQMH
                # module was refused for it: "unmatched FixedConstant", measured 2026-12-04)
                parts = e.find("partsList")
                for part in parts if parts is not None else []:
                    pb = part.findtext("bounds")
                    if pb and part.get("class") == "cosm":
                        v = [int(x) for x in pb.strip("() ").split(",")]
                        if (abs(ol - old_o[0] - r[1] - v[1]) <= NEAR and abs(ot - old_o[1] - r[0] - v[0]) <= NEAR
                                and v[3] - v[1] == o["o"][2] and v[2] - v[0] == o["o"][3]):
                            return True
                # an array constant: VI Server answers the element, the heap the index display too
                return (-2 <= dl and -2 <= dt and ol + o["o"][2] <= old_o[0] + r[3] + 2
                        and ot + o["o"][3] <= old_o[1] + r[2] + 2 and e.get("class") != "label"
                        and e.find("diagramList") is None)

            k = next((k for k in range(at, len(entries)) if fits(k)), None)
            if k is None:
                k = next((k for k in range(len(entries)) if fits(k)), None)
            if k is None:
                self.unmatched.append("%s#%d %s" % (did, o["i"], o["c"]))
                continue
            used[k] = True
            at = k + 1
            self.matched += 1
            self.object(o, entries[k][0], entries[k][1], did, old_o, new_o, owner_dw)
        # the terminal node of the diagram carries the origin, negated
        nodes = diag.find("nodeList")
        if nodes is not None and new_o != old_o:
            for n in nodes:
                if n.get("class") == "sRN" and n.find("bounds") is not None and did != "0":
                    self.edits.append((n, "bounds", [-new_o[1], -new_o[0], -new_o[1], -new_o[0]]))

    def object(self, o, e, tag, did, old_o, new_o, owner_dw):
        r = rect(e, tag)
        w, h = r[3] - r[1], r[2] - r[0]
        old_abs = (old_o[0] + r[1], old_o[1] + r[0])
        if o.get("sub"):
            # a frame's subdiagram label keeps its place in the frame and is as wide as it
            self.edits.append((e, tag, [r[0], r[1], r[2], r[3] + owner_dw]))
            return
        if o.get("n"):
            new_abs = (old_abs[0] + o["n"][0] - o["o"][0], old_abs[1] + o["n"][1] - o["o"][1])
        else:
            new_abs = (new_o[0] + r[1], new_o[1] + r[0])           # carried along by its owner
        structure = e.find("diagramList") is not None
        nw, nh = w, h
        if structure and o.get("n"):
            nw, nh = w + o["n"][2] - o["o"][2], h + o["n"][3] - o["o"][3]
        elif o.get("fit") and o.get("n"):
            # a comment the plan counts as fitted to its text gets that box: left as wide as it was
            # (the composer's is an estimate), it reached 13 px over a class constant (2026-12-25)
            nw, nh = o["n"][2], o["n"][3]
        left, top = new_abs[0] - new_o[0], new_abs[1] - new_o[1]
        new = [top, left, top + nh, left + nw]
        if new != r:
            self.edits.append((e, tag, new))
        # a Feedback Node is two nodes with the same bounds: the one drawn and a hidden one, whose
        # terminals are kept in the DIAGRAM's coordinates. Moved alone, the node landed 69 px off
        # (the one object of 1052 in a customer's GUI Main.vi, measured 2026-12-03)
        twin = e.find("HiddenFBNode")
        twin = self.heap.defs.get(twin.get("uid")) if twin is not None else None
        if twin is not None and new != r and twin.find("bounds") is not None:
            dy, dx = new[0] - r[0], new[1] - r[1]
            b = rect(twin, "bounds")
            self.edits.append((twin, "bounds", [b[0] + dy, b[1] + dx, b[2] + dy, b[3] + dx]))
            for t in (twin.find("termList") if twin.find("termList") is not None else []):
                d = self.heap.resolve(self.heap.resolve(t).find("dco"))
                if d is not None and d.find("termBounds") is not None:
                    b = rect(d, "termBounds")
                    self.edits.append((d, "termBounds", [b[0] + dy, b[1] + dx, b[2] + dy, b[3] + dx]))
        # an array constant keeps two more points, in the top-level diagram's coordinates and
        # negated: left where they were, LabVIEW drew the constant 5000 px away (measured
        # 2026-12-03). One that is a FIELD of a cluster counts them from the cluster and keeps them:
        # moved along, as this did until 2026-12-17, LabVIEW drew no inner array of a cluster-array
        # constant at all (NI's 1D Explorer.vi carries (-28, -15) there whatever its constant's place)
        ax, ay = new_abs[0] - old_abs[0], new_abs[1] - old_abs[1]
        if (ax or ay) and not structure:
            def on_diagram(x):
                yield x
                for c in x:
                    if c.tag != "paneHierarchy":
                        yield from on_diagram(c)
            for sub in on_diagram(e):
                for extra in ("nRC", "oRC"):
                    if sub.find(extra) is not None:
                        v = rect(sub, extra)
                        self.edits.append((sub, extra, [v[0] - ax, v[1] - ay]))
        # a cluster constant draws its elements in a pane whose coordinates follow the constant's
        # place on the diagram, negated: origin and minPaneSize as (h, v), docBounds and the
        # elements as (top, left, ...). Left where they were, the constant came out as an empty
        # frame (the user's review of 2026-12-04, Queue Element of the ATM main VI). Measured on
        # one constant at two places: 40 down and 55 left gave origin (+55, -40), elements (-40, +55)
        if (ax or ay) and not structure:
            def panes(x):
                for c in x:
                    if c.tag == "paneHierarchy":
                        yield c
                    else:
                        yield from panes(c)      # the OUTER pane only: one inside it is its own
            for pane in panes(e):
                for extra in ("origin", "minPaneSize"):
                    if pane.find(extra) is not None:
                        v = rect(pane, extra)
                        self.edits.append((pane, extra, [v[0] - ax, v[1] - ay]))
                if pane.find("docBounds") is not None:
                    v = rect(pane, "docBounds")
                    self.edits.append((pane, "docBounds", [v[0] - ay, v[1] - ax, v[2] - ay, v[3] - ax]))
                zl = pane.find("zPlaneList")
                for kid in (zl if zl is not None else []):
                    if kid.find("bounds") is not None:
                        v = rect(kid, "bounds")
                        self.edits.append((kid, "bounds", [v[0] - ay, v[1] - ax, v[2] - ay, v[3] - ax]))
        if not structure:
            return
        if e.find("contRect") is not None:
            c = rect(e, "contRect")
            self.edits.append((e, "contRect", [new[0] + c[0] - r[0], new[1] + c[1] - r[1],
                                               new[2] + c[2] - r[2], new[3] + c[3] - r[3]]))
        dw, dh = nw - w, nh - h
        # the selector label of a case or event structure stays in the middle of the top border
        for label in ("selString",):
            s = e.find(label)
            if s is not None and s.find("bounds") is not None and dw:
                b = rect(s, "bounds")
                # as LabVIEW centres it on a resize (issue #238): left edge ceil((W - w) / 2) - 6,
                # at least 8 - on Case (136 of 141 vi.lib, 103 of 106 example structures), Event
                # (10 of 11) and Disable Structures (6 of 6). Shifted by half the growth, a
                # composer's off-centre label stayed off centre; an Event Structure's, cut from a
                # 543 px template at 171, ended up right of a structure the layout had narrowed
                lw = b[3] - b[1]
                left = max(8, -(-(nw - lw) // 2) - 6)
                self.edits.append((s, "bounds", [b[0], left, b[2], left + lw]))
        self.border(o, e, old_abs, new_abs, (w, h), (nw, nh))
        frames = e.find("diagramList")
        for k, f in enumerate(frames):
            f = self.heap.resolve(f)
            fid = "%s.%d.%d" % (did, o["i"], k)
            self.diagram(f, fid, old_abs, new_abs, dw)

    def border(self, o, e, old_abs, new_abs, old_size, new_size):
        """Tunnels, selector, shift registers: termBounds relative to the structure."""
        items = []
        terms = e.find("termList")
        for t in ([] if terms is None else terms):
            d = self.heap.resolve(self.heap.resolve(t).find("dco"))
            if d is not None and d.find("termBounds") is not None and all(d is not x for x in items):
                items.append(d)
        taken = set()
        for p in o.get("ports", []):
            best = None
            for k, d in enumerate(items):
                if k in taken:
                    continue
                b = rect(d, "termBounds")
                off = abs(old_abs[0] + b[1] - p["o"][0]) + abs(old_abs[1] + b[0] - p["o"][1])
                if off <= 2 and (best is None or off < best[0]):
                    best = (off, k)
            if best is None:
                self.ports_unmatched.append("%s#%d %s %s" % (o["d"], o["i"], p["k"], p["o"]))
                continue
            taken.add(best[1])
            self.ports += 1
            d = items[best[1]]
            b = rect(d, "termBounds")
            left, top = p["n"][0] - new_abs[0], p["n"][1] - new_abs[1]
            self.edits.append((d, "termBounds", [top, left, top + b[2] - b[0], left + b[3] - b[1]]))
        # a conditional tunnel's condition terminal hangs under its tunnel
        moved = {}
        for e2, tag2, r2 in self.edits:
            if tag2 == "termBounds":
                moved[e2.get("uid")] = r2
        for k, d in enumerate(items):
            ref = d.find("lpTunDCO")
            if k in taken or ref is None or ref.get("uid") not in moved:
                continue
            owner = self.heap.defs.get(ref.get("uid"))
            was, now, b = rect(owner, "termBounds"), moved[ref.get("uid")], rect(d, "termBounds")
            dy, dx = now[0] - was[0], now[1] - was[1]
            self.edits.append((d, "termBounds", [b[0] + dy, b[1] + dx, b[2] + dy, b[3] + dx]))
            taken.add(k)
        # a shift register's left terminal stands at the height of its right one: the plan names
        # the right one only (LabVIEW moves both together), and written alone the left one
        # stayed 85 px lower (the user's review, 2026-12-04)
        # and the further ones of a STACKED register one under the other in the order of its
        # lsrDCOList, as LabVIEW draws them: all at the first one's height only one was seen (2026-12-27)
        stacked = {}
        for d in items:
            for n, x in enumerate(d.findall("lsrDCOList/SL__arrayElement") if d.get("class") == "rSR" else ()):
                stacked[x.get("uid")] = n
        for k, d in enumerate(items):
            ref = d.find("rsrDCO")
            if k in taken or d.get("class") != "lSR" or ref is None or ref.get("uid") not in moved:
                continue
            b, top = rect(d, "termBounds"), moved[ref.get("uid")][0]
            top += stacked.get(d.get("uid"), 0) * (b[2] - b[0])
            self.edits.append((d, "termBounds", [top, b[1], top + b[2] - b[0], b[3]]))
            taken.add(k)
        # what the plan does not name keeps its place on its border
        dw, dh = new_size[0] - old_size[0], new_size[1] - old_size[1]
        for k, d in enumerate(items):
            if k in taken or not (dw or dh):
                continue
            b = rect(d, "termBounds")
            mx = dw if b[3] >= old_size[0] - 2 else 0
            my = dh if b[2] >= old_size[1] - 2 else 0
            if mx or my:
                self.edits.append((d, "termBounds", [b[0] + my, b[1] + mx, b[2] + my, b[3] + mx]))


BACK_OUT = 12     # px a backward wire runs out of its source and into its sink
BACK_CLEAR = 8    # px its lane keeps from the two nodes it passes


# labels and comment arrows: a wire may cross them
SOFT = ("label", "multiLabel", "attachment", "textHair")
# px a table's drawn end may miss the estimated hotpoint of its last terminal
MISS = 12


def table_back(src, snk, boxes):
    """A wire to a sink that is not right of its source: out east, to a lane above or below both
    nodes, back west, to the sink's row, in east - six joints, as LabVIEW draws it."""
    (sy, sx), (ky, kx) = src, snk
    mine = [b for b in boxes if (b[0] <= sy <= b[2] and b[1] <= sx <= b[3] + 2) or (b[0] <= ky <= b[2] and b[1] - 2 <= kx <= b[3])]
    top = min([b[0] for b in mine] + [sy, ky]) - BACK_CLEAR
    bottom = max([b[2] for b in mine] + [sy, ky]) + BACK_CLEAR
    lane = bottom if (bottom - sy) + (bottom - ky) <= (sy - top) + (ky - top) else top
    run = (sx + BACK_OUT) - (kx - BACK_OUT)
    if run <= 0 or lane == sy or lane == ky:
        return None
    ln = lambda v: "%02X" % v if v < 255 else "FF%04X" % v
    return "0608%02X01%02X00%s%s%s%s" % (1 if lane < sy else 0, 1 if ky < lane else 0,
                                         ln(BACK_OUT), ln(abs(lane - sy)), ln(run), ln(abs(ky - lane)))


STATS = {}
LIMITS = {}
INSET = 8           # px inside a structure's bounds where its frame's wires may run
LABELS = {}
STRUCTURES = set()
STRUCT_CLEAR = 6    # px more than MARGIN that a routed wire keeps off a structure


def _hit(pts, boxes, margin):
    """True when the route through pts (y, x) comes within margin of a box (inside it at 0)."""
    for (y1, x1), (y2, x2) in zip(pts, pts[1:]):
        lo_x, hi_x, lo_y, hi_y = min(x1, x2), max(x1, x2), min(y1, y2), max(y1, y2)
        for t, l, bb, r in boxes:
            if t - margin < hi_y and lo_y < bb + margin and l - margin < hi_x and lo_x < r + margin:
                return True
    return False


CENTRED = {}


def around(fan, src, snk, others, plain):
    """The table of a two-ended wire that keeps off every object that is none of its ends':
    the plain step where it is free, else the shortest of the router's routes with the fewest
    bends - one vertical at another column, or two with a run above or below. None: keep plain."""
    (sy, sx), (ky, kx) = src, snk
    if plain is not None:
        segs = fan._segments(plain)
        if segs and not _hit(fan._path(segs, src, snk), others, 1):
            return plain
    if kx - sx < 2 * fan.MARGIN + 6:
        return None

    def blocked(x1, y1, x2, y2):
        return _hit([(y1, x1), (y2, x2)], others, fan.MARGIN)
    best = None
    for table, pts in fan.routes(sx, sy, kx, ky, blocked, None):
        length = sum(abs(a[0] - b[0]) + abs(a[1] - b[1]) for a, b in zip(pts, pts[1:]))
        mid = abs(pts[1][1] - (sx + kx) // 2) if len(pts) > 2 else 0
        key = (len(pts), length, mid)
        if best is None or key < best[0]:
            best = (key, table, pts)
        if len(pts) == 2:
            break
    if best is None:
        return None
    # ONE VERTICAL STANDS IN THE MIDDLE OF THE GAP IT IS IN: the column nearest the wire's own
    # middle is the first free one beside the object in the way, and Account Number's wire came
    # down 4 px off Read File's edge with 30 px of room to Find (the user's review of 2026-12-04)
    pts = best[2]
    if len(pts) == 4 and pts[0][0] == pts[1][0] and pts[1][1] == pts[2][1] and pts[2][0] == pts[3][0]:
        import lvbd_maze
        x = pts[1][1]

        def free(c):
            return (sx + lvbd_maze.STUB <= c <= kx - lvbd_maze.STUB and not blocked(sx, sy, c, sy)
                    and not blocked(c, sy, c, ky) and not blocked(c, ky, kx, ky))
        if free(x):
            lo = hi = x
            while free(lo - 1):
                lo -= 1
            while free(hi + 1):
                hi += 1
            c = (lo + hi) // 2
            if c != x:
                table = lvbd_maze.encode([(sy, sx), (sy, c), (ky, c), (ky, kx)])
                if table:
                    CENTRED[table] = (best[1], pts)     # taken back where it lands on a wire
                    return table
    return best[1]


def hugs(segs, mine):
    """True when a vertical run of the route stands closer than the maze's WIDE to the border of
    a structure the wire starts or ends on."""
    import lvbd_maze
    # or runs BEHIND such a structure: a branch to a node past the event structure another
    # branch enters (the user's review, 2026-12-04)
    inner = [(b[0] + 14, b[1] + 14, b[2] - 14, b[3] - 14) for b in mine if b in STRUCTURES and b[2] - b[0] > 40 and b[3] - b[1] > 40]
    if any(_hit([p, q], inner, 0) for p, q in segs):
        return True
    for (y1, x1), (y2, x2) in segs:
        if x1 != x2 or abs(y1 - y2) < 12:
            continue
        for b in mine:
            if (b in STRUCTURES and min(y1, y2) < b[2] and b[0] < max(y1, y2)
                    and (0 < b[1] - x1 < lvbd_maze.WIDE or 0 < x1 - b[3] < lvbd_maze.WIDE)):
                return True
    return False


def pairs(pts):
    return list(zip(pts, pts[1:]))


DRAWN = {}


def maze_table(src, snk, others, mine, key=None):
    """A route round the objects for a wire the plain shapes do not reach, or None."""
    import lvbd_maze
    drawn = DRAWN.setdefault(key, [])
    pts = lvbd_maze.route(src, snk, others, mine, wide=STRUCTURES, lines=drawn, limit=LIMITS.get(key))
    # a route that runs BACK - left, with its sink to the right - is tried again with half the
    # room beside other wires: 5 px under the queue wire, the error output of an Obtain Queue was
    # shut in, and its wire went back under the node and round the left of the diagram (the
    # user's ATM main VI, 2026-12-04)
    if pts and snk[1] > src[1] and any(q[1] < p[1] for p, q in pairs(pts)):
        gap, lvbd_maze.WIRE_GAP = lvbd_maze.WIRE_GAP, GAPS[1]
        try:
            again = lvbd_maze.route(src, snk, others, mine, wide=STRUCTURES, lines=drawn, limit=LIMITS.get(key))
        finally:
            lvbd_maze.WIRE_GAP = gap
        if again and not any(q[1] < p[1] for p, q in pairs(again)):
            pts = again
    if pts:
        drawn += pairs(pts)
    if pts is None and os.environ.get("LVBD_WIRE_DEBUG") == "1":
        sys.stderr.write("maze none: %r %r others=%r mine=%r" % (src, snk, [b for b in others if abs(b[0]-src[0])<200 and abs(b[1]-src[1])<300], mine) + os.linesep)
    return lvbd_maze.encode(pts) if pts else None


GAPS = (6, 4)   # px a redrawn wire keeps beside the others: the usual distance, else close (3 until
                # 2026-12-22: an array's wire is drawn 3 px wide, and the two touched)
ON_GAP = 3      # px: two parallel runs this close are one wire drawn on another
ON_RUN = 6      # px of shared run that counts


def shared(a, b):
    """px that segment a runs ON segment b."""
    (y1, x1), (y2, x2) = a
    (y3, x3), (y4, x4) = b
    if y1 == y2 and y3 == y4 and abs(y1 - y3) <= ON_GAP:
        return min(max(x1, x2), max(x3, x4)) - max(min(x1, x2), min(x3, x4))
    if x1 == x2 and x3 == x4 and abs(x1 - x3) <= ON_GAP:
        return min(max(y1, y2), max(y3, y4)) - max(min(y1, y2), min(y3, y4))
    return 0


def stacked(mine, lines, skip):
    """px of the wire's segments that lie on a wire of lines (uid -> segments) other than skip."""
    n = 0
    for u, segs in lines.items():
        if u == skip:
            continue
        for a in mine:
            for b in segs:
                d = shared(a, b)
                if d >= ON_RUN:
                    n += d
    return n


CH_STUB = 6     # px straight out of a terminal before a wire of a channel may turn
CH_PITCH = 10   # px between two columns of a channel where the gap has the room
CH_MIN = 5      # px: a gap that gives less per column is left to the single-wire router


def _ch_cost(routes):
    """Crossings among the routes of a channel (each [(y, x)] * 4), a shared run counted 50."""
    n = 0
    for i, a in enumerate(routes):
        for b in routes[i + 1:]:
            for p, q in zip(a, a[1:]):
                for u, v in zip(b, b[1:]):
                    if p == q or u == v:
                        continue
                    if shared((p, q), (u, v)) > 0:
                        n += 50
                    elif (p[0] == q[0]) != (u[0] == v[0]):
                        h, w = ((p, q), (u, v)) if p[0] == q[0] else ((u, v), (p, q))
                        if (min(h[0][1], h[1][1]) < w[0][1] < max(h[0][1], h[1][1])
                                and min(w[0][0], w[1][0]) < h[0][0] < max(w[0][0], w[1][0])):
                            n += 1
    return n


def channels(new_root, tables, info, fan, note):
    """THE WIRES BETWEEN THE SAME TWO NODES ARE DRAWN TOGETHER (the user's review of 2026-12-04:
    five wires from an event data node to a bundle, each routed alone, turned in two columns and
    crossed each other). Each takes its own column of the gap between the two nodes, in the order
    that crosses least - tried out for up to six wires, else by the height of their sources -
    and so they nest. Left alone: a group with no wire that moved, a gap too narrow for the
    columns, and a group in which a column would stand on a foreign object."""
    import itertools
    import lvbd_maze
    sigs = {x.get("uid"): x for x in new_root.iter("SL__arrayElement") if x.get("class") == "signal"}
    groups = {}
    for uid, (rn, hn, others, mine, limit, same, boxes) in info.items():
        if len(hn) != 2:
            continue
        cur = tables.get(uid) or (sigs[uid].findtext("compressedWireTable") or "").strip()
        segs = fan._segments(cur)
        if not segs:
            continue
        miss = []
        for a, b in ((0, 1), (1, 0)):
            end = fan._path(segs, hn[a], hn[b])[-1]
            miss.append((abs(end[0] - hn[b][0]) + abs(end[1] - hn[b][1]), a, b, end))
        d, a, b, end = min(miss)
        if d > MISS:
            continue
        ba = [x for x in boxes if fan._holds(x, rn[a][0])]
        bb = [x for x in boxes if fan._holds(x, rn[b][0])]
        if len(ba) != 1 or len(bb) != 1 or ba[0] in STRUCTURES or bb[0] in STRUCTURES or ba[0] == bb[0]:
            continue
        groups.setdefault((id(boxes), ba[0], bb[0]), []).append((uid, hn[a], end, others, same))
    for (_, ba, bb), g in groups.items():
        bent = [w for w in g if w[1][0] != w[2][0]]
        if len(g) < 2 or not bent or all(w[4] for w in g):
            continue
        lo = max(max(w[1][1] for w in g), ba[3]) + CH_STUB
        hi = min(min(w[2][1] for w in g), bb[1]) - CH_STUB
        # an object standing in the gap - a constant hung over the sink - ends the channel
        top = min(min(w[1][0], w[2][0]) for w in g)
        bottom = max(max(w[1][0], w[2][0]) for w in g)
        for o in {o for w in g for o in w[3]}:
            if o[0] <= bottom and top <= o[2] and lo < o[1] <= hi + CH_STUB and o[3] > lo:
                hi = min(hi, o[1] - 4)
        n = len(bent)
        pitch = min(CH_PITCH, (hi - lo) // (n - 1)) if n > 1 else 0
        if hi < lo or (n > 1 and pitch < CH_MIN):
            note(sigs[g[0][0]], "channel: gap too narrow", n, hi - lo)
            continue
        first = (lo + hi - pitch * (n - 1)) // 2
        cols = [first + i * pitch for i in range(n)]

        def routes(order):
            out = [[w[1], w[2]] for w in g if w[1][0] == w[2][0]]
            for w, x in zip(order, cols):
                out.append([w[1], (w[1][0], x), (w[2][0], x), w[2]])
            return out
        if n <= 6:
            best = min(itertools.permutations(bent), key=lambda o: _ch_cost(routes(o)))
        else:
            # going down: the highest source turns last; going up: the lowest
            down = sorted((w for w in bent if w[2][0] > w[1][0]), key=lambda w: -w[1][0])
            up = sorted((w for w in bent if w[2][0] < w[1][0]), key=lambda w: w[1][0])
            best = up + down if sum(w[1][0] for w in up) < sum(w[1][0] for w in down) else down + up
        if any(_hit([w[1], (w[1][0], x), (w[2][0], x), w[2]], w[3], 1) for w, x in zip(best, cols)):
            note(sigs[g[0][0]], "channel: an object in the gap", n, [(w[1], x, w[2], [o for o in w[3] if _hit([w[1], (w[1][0], x), (w[2][0], x), w[2]], [o], 1)]) for w, x in zip(best, cols)], ba, bb)
            continue
        for w, x in zip(best, cols):
            table = lvbd_maze.encode([w[1], (w[1][0], x), (w[2][0], x), w[2]])
            if table:
                tables[w[0]] = table
        note(sigs[g[0][0]], "channel", n, pitch)


def unstack(new_root, gn, hot, tables, info, fan, tr, note):
    """WIRE ON WIRE IS NOT DRAWN (the user's rule of 2026-12-04: a class wire lay behind a boolean
    wire out of the neighbouring terminal and was not to be seen). Where two wires of one diagram
    run along each other, one of them - the one with fewer ends first - is drawn again round the
    objects AND beside every other wire; crossings stay. A wire with no such route keeps its."""
    import lvbd_maze
    sigs = {x.get("uid"): x for x in new_root.iter("SL__arrayElement") if x.get("class") == "signal"}
    for uid, t in tables.items():
        e = sigs[uid].find("compressedWireTable")
        if e is not None:
            e.text = t
    for diag in new_root.iter():
        if diag.get("class") != "diag" or diag.find("signalList") is None:
            continue
        lines = fan.wire_lines(diag, gn, hot)
        for _ in range(3):
            bad = sorted((u for u in lines if u in info and stacked(lines[u], lines, u)),
                         key=lambda u: (len(info[u][0]), -stacked(lines[u], lines, u)))
            if not bad:
                break
            changed = False
            for u in bad:
                before = stacked(lines[u], lines, u)
                if not before:
                    continue
                rn, hn, others, mine, limit = info[u][:5]
                rest = [seg for v, segs in lines.items() if v != u for seg in segs]
                cur = (sigs[u].findtext("compressedWireTable") or "").strip()
                if cur in CENTRED:
                    # the vertical set in the middle of its gap stands on another wire there
                    was, was_pts = CENTRED[cur]
                    trial = dict(lines)
                    trial[u] = pairs(was_pts)
                    if stacked(trial[u], trial, u) < before:
                        lines[u] = trial[u]
                        tables[u] = was
                        sigs[u].find("compressedWireTable").text = was
                        note(sigs[u], "vertical back beside the object: on a wire in the middle")
                        changed = True
                        continue
                table = new = None
                if len(hn) == 2:
                    segs = fan._segments(cur)
                    if not segs:
                        continue
                    miss = []
                    for a, b in ((0, 1), (1, 0)):
                        end = fan._path(segs, hn[a], hn[b])[-1]
                        miss.append((abs(end[0] - hn[b][0]) + abs(end[1] - hn[b][1]), a, end))
                    d, a, end = min(miss)
                    if d > MISS:
                        continue
                    pts = None
                    for gap in GAPS:
                        # beside the other wires at the usual distance, else close beside them
                        lvbd_maze.WIRE_GAP = gap
                        pts = pts or lvbd_maze.route(hn[a], end, others, mine, wide=STRUCTURES, lines=rest, limit=limit)
                    lvbd_maze.WIRE_GAP = GAPS[0]
                    if pts:
                        table, new = lvbd_maze.encode(pts), pairs(pts)
                else:
                    sinks = wire_route_tree_walk(cur)
                    m = tr.match(None, sinks, hn) if sinks and len(sinks) == len(hn) - 1 else None
                    if m is None:
                        continue
                    src, assign, _ = m
                    sy0, sx0 = hn[src]
                    offs = [(hn[k][0] - sy0, hn[k][1] - sx0) for k in assign]
                    new = None
                    for gap in GAPS:
                        lvbd_maze.WIRE_GAP = gap
                        new = new or lvbd_maze.route_tree(hn[src], [hn[k] for k in assign], others, mine, STRUCTURES, rest, limit)
                    lvbd_maze.WIRE_GAP = GAPS[0]
                    table = tr.encode([((p[0] - sy0, p[1] - sx0), (q[0] - sy0, q[1] - sx0)) for p, q in new], offs) if new else None
                if not table or table == cur:
                    note(sigs[u], "on a wire: no other route")
                    continue
                trial = dict(lines)
                trial[u] = new
                if stacked(new, trial, u) >= before:
                    note(sigs[u], "on a wire: no better route")
                    continue
                lines[u] = new
                tables[u] = table
                sigs[u].find("compressedWireTable").text = table
                note(sigs[u], "off another wire", before, stacked(new, trial, u))
                changed = True
            if not changed:
                break


def source_end(root, uids):
    """Which of a wire's terminals drives it, by the heap alone, or None: the one whose DCO has
    bit 0 of its objFlags set (lvbd_file_dump.py's SOURCE), a constant always. None unless
    exactly one end says so - a Feedback Node or a bundler's second term is not guessed."""
    terms = {t.get("uid"): t for t in root.iter("SL__arrayElement") if t.get("uid") in uids
             and t.get("class") in ("term", "fPTerm")}
    found = []
    for i, u in enumerate(uids):
        t = terms.get(u)
        if t is None:
            return None
        dco = t.find("dco")
        if dco is None or dco.get("class") is None:
            return None
        if dco.get("class") == "bDConstDCO" or int(dco.findtext("objFlags") or 0) & 1:
            found.append(i)
    return found[0] if len(found) == 1 else None


def wire_route_tree_walk(table):
    import wire_route
    return wire_route.wire_tree.walk(table)


def rewire(old_text, new_text):
    """Fresh tables for the wires whose ends moved against each other, where the composer's router
    can draw them: a stale table is repaired by LabVIEW on load, and one whose ends came to lie on
    ONE line was dropped with its wire instead (a three-ended wire of a customer VI, measured
    2026-12-03: 1 px off the line it stayed). What cannot be drawn keeps its table."""
    here = os.path.dirname(os.path.abspath(__file__))
    for extra in (os.path.join(here, "aixml-pylabview"), here):
        if extra not in sys.path:
            sys.path.insert(0, extra)
    import wire_route
    import lvbd_fan_route as fan
    import lvbd_tree_route as tr
    old_root, new_root = ET.fromstring(old_text.encode("utf-8")), ET.fromstring(new_text.encode("utf-8"))
    go, gn = wire_route.Geometry(old_root), wire_route.Geometry(new_root)
    hot = wire_route.Hotpoints(os.path.join(here, "aixml-pylabview", "parts"))
    odd = wire_route.EXIT_WEST + wire_route.ENTER_FROM_BELOW
    tables, kept, why = {}, 0, {}
    info = {}
    debug = os.environ.get("LVBD_WIRE_DEBUG") == "1"

    def note(sig, what, *more):
        STATS[what] = STATS.get(what, 0) + 1
        if debug:
            sys.stderr.write("%s %s %s" % (sig.get("uid"), what, " ".join(str(m) for m in more)) + os.linesep)
    boxes_of = {}
    parent = {c: q for q in new_root.iter() for c in q}
    for diag in new_root.iter():
        if diag.get("class") == "diag" and diag.find("signalList") is not None:
            boxes = None
            owner = parent.get(parent.get(diag))
            ob = owner.findtext("bounds") if owner is not None and parent.get(diag).tag == "diagramList" else None
            for x in diag.find("signalList"):
                if boxes is None:
                    boxes = []
                    for o, b in fan.diag_objects(diag):
                        if (o.get("class") or o.tag) in SOFT:
                            continue
                        boxes.append(b)
                        if o.find("diagramList") is not None:
                            STRUCTURES.add(b)
                    if ob:
                        v = [int(x) for x in ob.strip("() ").split(",")]
                        LIMITS[id(boxes)] = (INSET, INSET, v[2] - v[0] - INSET, v[3] - v[1] - INSET)
                boxes_of[x.get("uid")] = boxes
    for sig in old_root.iter("SL__arrayElement"):
        tl = sig.find("termList")
        cw = (sig.findtext("compressedWireTable") or "").strip()
        if sig.get("class") != "signal" or tl is None or len(tl) < 2 or not cw:
            continue
        uids = [x.get("uid") for x in tl]
        ro, rn = [go.rect(u) for u in uids], [gn.rect(u) for u in uids]
        if None in ro or None in rn:
            continue
        ho, hn = [hot.of(*r) for r in ro], [hot.of(*r) for r in rn]
        boxes = boxes_of.get(sig.get("uid")) or []
        # a wire keeps further off a structure's border than off a node: 3 px beside a loop it
        # read as part of the border (the user's review, 2026-12-04)
        others = [((b[0] - STRUCT_CLEAR, b[1] - STRUCT_CLEAR, b[2] + STRUCT_CLEAR, b[3] + STRUCT_CLEAR) if b in STRUCTURES else b)
                  for b in boxes if not any(fan._holds(b, r[0]) for r in rn)]
        mine = [b for b in boxes if any(fan._holds(b, r[0]) for r in rn)]
        same = all((b[0] - hn[0][0], b[1] - hn[0][1]) == (a[0] - ho[0][0], a[1] - ho[0][1]) for a, b in zip(ho, hn))
        if not any(r[3] in odd for r in rn):
            info[sig.get("uid")] = (rn, hn, others, mine, LIMITS.get(id(boxes)), same, boxes)
        lab = sig.find("label")
        if lab is not None and lab.get("uid") and hn[0] != ho[0]:
            LABELS[lab.get("uid")] = (hn[0][0] - ho[0][0], hn[0][1] - ho[0][1])
        # a placeholder comb walks, and its ends are nobody's: not a route to keep or to match
        spots = None if wire_route.wire_tree.is_generic(cw, len(uids)) else wire_route.wire_tree.walk(cw)
        table, reason = None, "odd terminal"
        if not any(r[3] in odd for r in rn):
            if len(uids) == 2:
                segs = fan._segments(cw)
                reason = "two ends: table not plain"
                if segs:
                    # which end the table starts from, and how far its drawn end misses the
                    # estimated hotpoint: the estimate's error, the same after the move
                    reason = "two ends: source not found"
                    miss = []
                    for a, b in ((0, 1), (1, 0)):
                        end = fan._path(segs, ho[a], ho[b])[-1]
                        miss.append((abs(end[0] - ho[b][0]) + abs(end[1] - ho[b][1]), a, b,
                                     (end[0] - ho[b][0], end[1] - ho[b][1])))
                    d, a, b, off = min(miss)
                    if d <= MISS:
                        src, snk = hn[a], (hn[b][0] + off[0], hn[b][1] + off[1])
                        if same:
                            # moved as one: the table fits; redrawn only where an object now
                            # stands on it and a free route exists
                            if hugs(pairs(fan._path(segs, src, snk)), mine):
                                table = maze_table(src, snk, others, mine, id(boxes))
                                if table is not None:
                                    note(sig, "unmoved, off the border of its structure", src, snk)
                                else:
                                    continue
                            elif _hit(fan._path(segs, src, snk), others, 0):
                                table = around(fan, src, snk, others, None) or maze_table(src, snk, others, mine, id(boxes))
                                note(sig, "unmoved, on an object: " + ("rerouted" if table else "no route"), src, snk)
                            if table is None:
                                continue
                        else:
                            plain = wire_route.table(src, snk)
                            table = around(fan, src, snk, others, plain)
                            if table is not None and hugs(pairs(fan._path(fan._segments(table), src, snk)), mine):
                                t3 = maze_table(src, snk, others, mine, id(boxes))
                                if t3 is not None:
                                    table = plain = t3
                                    note(sig, "maze, off the border of its structure", src, snk)
                            if table is None:
                                table = maze_table(src, snk, others, mine, id(boxes))
                                if table is not None:
                                    note(sig, "maze", src, snk)
                                    plain = table
                            if table is None and plain is not None:
                                note(sig, "plain step on an object, no route", src, snk)
                            elif table != plain:
                                note(sig, "routed round", src, snk)
                            table = table or plain
                            if table is None:
                                table = table_back(src, snk, boxes)
                                note(sig, "backward", src, snk)
                            reason = "two ends: no backward route"
            elif same and spots and not hugs(fan.tree_lines(cw, hn) or [], mine) and not any(
                    _hit([p, q], others, 0) for p, q in fan.tree_lines(cw, hn) or []):
                continue
            else:
                sinks = spots
                m = tr.match(None, sinks, ho) if sinks and len(sinks) == len(uids) - 1 else None
                reason = "tree: ends not matched" if sinks else "tree: table not read"
                if m is None and not (sinks and same):
                    # a table that says nothing about where its ends are - the composer's
                    # placeholder for a fan-out whose hotpoints it does not know exactly (a class
                    # constant into two dynamic-dispatch calls, #177's demo, 2026-12-07) - is
                    # planned from the estimates, as a two-ended wire is; LabVIEW bends the ends
                    # to their terminals on load. Kept, LabVIEW drew it through the first call.
                    # A tree that names ends the wire no longer has goes the same way: kept over moved
                    # objects, LabVIEW 2026 repaired it in a 26.0 file and DROPPED it in a 17.0 one -
                    # eBad, 13 loose ends (an error wire into two loop tunnels, 2026-12-24)
                    s = source_end(new_root, uids)
                    if s is not None:
                        m = (s, [i for i in range(len(uids)) if i != s], None)
                        note(sig, "tree: planned from the estimates (" + reason[6:] + ")")
                if m is not None:
                    src, assign, _ = m
                    offs = [(hn[k][0] - hn[src][0], hn[k][1] - hn[src][1]) for k in assign]
                    least = min(dx for _, dx in offs)
                    reason = "tree: a sink left of the source"
                    if least >= 3:
                        table = wire_route.wire_tree.encode(offs, wire_route.junction_for(least))
                        reason = "tree: no comb"
                    if least > 6:
                        # the cheapest tree shape that keeps off the objects, where there is one
                        own = {(0, 0): {i for i, bx in enumerate(boxes) if fan._holds(bx, rn[src][0])}}
                        for off, k in zip(offs, assign):
                            own[off] = {i for i, bx in enumerate(boxes) if fan._holds(bx, rn[k][0])}
                        best = None
                        for cand in tr.candidates(offs):
                            if best is not None and tr.length(cand) >= best[0]:
                                continue
                            if not tr.free(cand, hn[src], boxes, own):
                                continue
                            t2 = tr.encode(cand, offs)
                            if t2 is None:
                                continue
                            c = tr.cost(cand, t2)
                            if best is None or c < best[0]:
                                best = (c, t2)
                        if best is not None:
                            table = best[1]
                            placed = fan.tree_lines(table, hn) if table else None
                            if placed and hugs(placed, mine):
                                import lvbd_maze
                                sy0, sx0 = hn[src]
                                segs2 = lvbd_maze.route_tree(hn[src], [hn[k] for k in assign], others, mine, STRUCTURES, DRAWN.setdefault(id(boxes), []), LIMITS.get(id(boxes)))
                                t2 = tr.encode([((p[0] - sy0, p[1] - sx0), (q[0] - sy0, q[1] - sx0)) for p, q in segs2], offs) if segs2 else None
                                if t2 is not None:
                                    table = t2
                                    DRAWN[id(boxes)] += segs2
                                    note(sig, "tree: maze, off the border of its structure", hn[src], offs)
                                    best = (0, t2)
                        else:
                            import lvbd_maze
                            sy0, sx0 = hn[src]
                            segs2 = lvbd_maze.route_tree(hn[src], [hn[k] for k in assign], others, mine, STRUCTURES, DRAWN.setdefault(id(boxes), []), LIMITS.get(id(boxes)))
                            t2 = tr.encode([((p[0] - sy0, p[1] - sx0), (q[0] - sy0, q[1] - sx0)) for p, q in segs2], offs) if segs2 else None
                            if t2 is not None:
                                table = t2
                                DRAWN[id(boxes)] += segs2
                                note(sig, "tree: maze", hn[src], offs)
                            else:
                                note(sig, "tree: no free shape" + ("" if segs2 else ", no maze"), hn[src], offs)
        if table is None and reason == "tree: a sink left of the source":
            import lvbd_maze
            sy0, sx0 = hn[src]
            segs2 = lvbd_maze.route_tree(hn[src], [hn[k] for k in assign], others, mine, STRUCTURES, [], LIMITS.get(id(boxes)))
            table = tr.encode([((p[0] - sy0, p[1] - sx0), (q[0] - sy0, q[1] - sx0)) for p, q in segs2], offs) if segs2 else None
            if table is not None:
                note(sig, "tree: maze, a sink left", hn[src], offs)
        if table is None:
            why[reason] = why.get(reason, 0) + 1
        if table is None or table == cw:
            kept += 1
            continue
        tables[sig.get("uid")] = table
    if os.environ.get("LVBD_CHANNELS", "1") == "1":
        channels(new_root, tables, info, fan, note)
    if os.environ.get("LVBD_UNSTACK", "1") == "1":
        unstack(new_root, gn, hot, tables, info, fan, tr, note)
    done = set()

    def swap(m):
        if m.group(2) not in tables:
            return m.group(0)
        done.add(m.group(2))
        return m.group(1) + tables[m.group(2)]

    new_text = re.sub(r'(<SL__arrayElement class="signal" uid="(\d+)">(?:(?!<SL__arrayElement class="signal").)*?<compressedWireTable>)[0-9A-Fa-f]*',
                      swap, new_text, flags=re.S)
    # a wire's label keeps its place beside the wire's first end ("Data" on a shift register's
    # wire stayed 80 px below it, the user's review of 2026-12-04)
    for uid, (dy, dx) in LABELS.items():
        def shift(m):
            v = [int(x) for x in m.group(2).split(",")]
            return m.group(1) + "(%d, %d, %d, %d)" % (v[0] + dy, v[1] + dx, v[2] + dy, v[3] + dx)
        new_text = re.sub(r'(<label class="label" uid="%s">(?:(?!</label>).)*?<bounds>)\(([-0-9, ]+)\)' % uid,
                          shift, new_text, count=1, flags=re.S)
    if len(done) != len(tables):
        raise SystemExit("wire tables not found: %s" % sorted(set(tables) - done)[:5])
    return new_text, len(tables), why


def main(argv):
    heap_path, plan_path = argv[1], argv[2]
    check = "--check" in argv
    # the file is patched as TEXT, line by line, so nothing but the rectangles changes: written
    # back through ElementTree a CDATA string came out escaped
    text = open(heap_path, encoding="utf-8", newline="").read()
    keep = os.environ.get("LVBD_WRITE_KEEP")
    if keep:
        # measurement: the heap as it was and the plan, to run the writer again offline
        import hashlib
        import shutil
        d = os.path.join(keep, os.path.basename(heap_path)[:-9] + "_" + hashlib.md5(text.encode("utf-8")).hexdigest()[:6])
        os.makedirs(d, exist_ok=True)
        shutil.copyfile(heap_path, os.path.join(d, "x_BDHb.xml"))
        shutil.copyfile(plan_path, os.path.join(d, "plan.json"))
    lines_of = {}

    stack, roots = [], []

    def start(tag, attrs):
        e = ET.Element(tag, attrs) if not stack else ET.SubElement(stack[-1], tag, attrs)
        e.text = ""
        lines_of[id(e)] = parser.CurrentLineNumber
        if not stack:
            roots.append(e)
        stack.append(e)

    def data(chars):
        if stack and not len(stack[-1]):
            stack[-1].text += chars

    parser = expat.ParserCreate()
    parser.StartElementHandler = start
    parser.EndElementHandler = lambda tag: stack.pop()
    parser.CharacterDataHandler = data
    parser.Parse(text.encode("utf-8"), True)
    heap = Heap(roots[0])
    plan = json.load(open(plan_path, encoding="utf-8"))
    w = Writer(heap, plan)
    top = heap.root.find("root")
    w.diagram(top, "0", (0, 0), (0, 0))
    missing = [d for d in w.by_diagram if d not in w.seen]
    result = {"matched": w.matched, "unmatched": w.unmatched, "ports": w.ports,
              "portsUnmatched": w.ports_unmatched, "diagramsMissing": missing, "edits": len(w.edits)}
    if w.unmatched or missing:
        result["written"] = False
        print(json.dumps(result))
        return 2
    final = {}
    for e, tag, r in w.edits:
        final[(id(e), tag)] = (e, tag, r)
    rows = text.split("\n")
    shape = re.compile(r"\(-?\d+(, -?\d+)+\)")
    for e, tag, r in final.values():
        k = lines_of[id(e.find(tag))] - 1
        if "<%s>" % tag not in rows[k] or not shape.search(rows[k]):
            print(json.dumps({"written": False, "error": "line %d does not hold <%s>" % (k + 1, tag)}))
            return 3
        rows[k] = shape.sub("(" + ", ".join(str(v) for v in r) + ")", rows[k], count=1)
    out = "\n".join(rows)
    if "--no-wires" not in argv:
        out, result["wiresRewritten"], result["wiresLeft"] = rewire(text, out)
        result["wireStats"] = STATS
    if not check:
        open(heap_path, "w", encoding="utf-8", newline="").write(out)
    result["written"] = not check
    print(json.dumps(result))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
