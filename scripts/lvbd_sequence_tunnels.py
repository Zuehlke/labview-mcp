"""lvbd_sequence_tunnels.py - the tunnels of a FLAT SEQUENCE at the heights that suit their wires.

    align(root, geo, hot, scopes, stats) -> {tunnel uid: termBounds text}, {signal uid: table}

To the layout's plan a flat sequence is one closed object, so its tunnels stayed where the VI had
them while everything round them moved: the error wire of the Car Wash main VI stepped down inside
`Read the clock after the wait` and up again behind it (the user's review, 2026-12-22).

A tunnel has ONE rectangle for both of its sides. Per border the orders and heights that make a
tunnel level with something it is wired to are ranked by an estimate, the best few are DRAWN, inside and
outside, and the cheapest is taken where it costs less than what is there - lvbd_refine's cost, so a
crossing counts too. The sequence, its frames and what stands in them keep size and place; a tunnel
whose wires cannot be read, and one from frame to frame (flatSeqTun), stays.
The heap's tree is changed as well, for the steps that read it next. docs/diagram-layout.md 8z.
"""
import itertools

GAP = 1             # px between two tunnels of one border
TOP = 12            # px under the frame's top edge, where no label is shown
BOTTOM = 12         # px over its bottom edge
DRAWN = 5           # assignments drawn per border
ORDERS = 4          # tunnels of a border tried in every order; more keep the one they have
GAIN = 6


def _nums(text):
    return [int(v) for v in text.strip("() ").split(",")]


class _Tunnel:
    def __init__(self, dco, box):
        self.dco, self.uid, self.box = dco, dco.get("uid"), box
        self.ends = []          # (scene, wire, "src" or the sink's index)
        self.fixed = False


class _Scene:
    """One diagram: its wires, as lvbd_refine reads them."""

    def __init__(self, rf, diag, geo, hot, limit):
        self.wires, fixed, self.structures = rf.read(diag, geo, hot, limit)
        self.still = [s for _, segs in fixed for s in segs]


def _others(end):
    """The ys the tunnel would have to be on for this wire to run straight, as steps from here."""
    _, w, k = end
    if k == "src":
        return [y - w.src[0] for y, _ in w.sinks]
    return [w.src[0] - w.sinks[k][0]]


def _guess(tunnels, at, bend):
    c = 0
    for t in tunnels:
        for e in t.ends:
            for d in _others(e):
                off = abs(at[t] - t.box[0] - d)
                c += off + (0 if off == 0 else bend // 2 if off == 1 else 2 * bend)
    return c


def _assignments(tunnels, fixed, lo, hi):
    """{tunnel: top} for every order of the border and every tunnel in it put level with one of its ends."""
    rows = sorted(tunnels, key=lambda t: t.box[0])
    want = {t: sorted({t.box[0] + d for e in t.ends for d in _others(e)}) for t in rows}
    size = {t: t.box[2] - t.box[0] for t in rows}
    seen = set()
    for order in (itertools.permutations(rows) if len(rows) <= ORDERS else [tuple(rows)]):
        for n, anchor in enumerate(order):
            for y in want[anchor]:
                at = {anchor: y}
                edge = y
                for t in reversed(order[:n]):               # upwards: level where it can be, else pushed on
                    room = edge - GAP - size[t]
                    at[t] = max([w for w in want[t] if w <= room], default=room)
                    edge = at[t]
                edge = y + size[anchor]
                for t in order[n + 1:]:
                    room = edge + GAP
                    at[t] = min([w for w in want[t] if w >= room], default=room)
                    edge = at[t] + size[t]
                key = tuple(at[t] for t in rows)
                if key in seen or min(key) < lo or edge > hi:
                    continue
                seen.add(key)
                if any(at[t] < f.box[2] + GAP and f.box[0] < at[t] + size[t] + GAP for t in rows for f in fixed):
                    continue
                yield at


def _cost(rf, scene, wires):
    c = 0
    for w in wires:
        rest = scene.still + [s for v in scene.wires if v is not w for s in v.segs]
        c += rf.own_cost(w.segs, w.limit) + rf.meet_cost(w.segs, rest)
    return c


def _draw(rf, touched, tunnels, at):
    """The touched wires drawn with the tunnels at `at`: their cost, or None and everything as it was."""
    was = [(w, w.src, list(w.sinks), w.segs, w.table) for _, ws in touched for w in ws]
    for t in tunnels:
        dy = at[t] - t.box[0]
        for _, w, k in t.ends:
            if k == "src":
                w.src = (w.src[0] + dy, w.src[1])
            else:
                w.sinks[k] = (w.sinks[k][0] + dy, w.sinks[k][1])
    cost = 0
    for scene, ws in touched:
        for w in ws:
            w.segs = []
        for w in ws:
            rest = scene.still + [s for v in scene.wires if v is not w for s in v.segs]
            ways = rf.draw(w, scene.structures, rest, None)
            if not ways:
                _undo(was)
                return None, was
            _, w.segs, w.table = min(((rf.own_cost(s, w.limit) + rf.meet_cost(s, rest), s, table) for s, table in ways), key=lambda z: z[0])
        cost += _cost(rf, scene, ws)
    return cost, was


def _undo(was):
    for w, src, sinks, segs, table in was:
        w.src, w.sinks, w.segs, w.table = src, sinks, segs, table


def _border(rf, tunnels, lo, hi):
    """The tunnels of one border, moved where that is cheaper; True when they were."""
    free, fixed = [t for t in tunnels if not t.fixed], [t for t in tunnels if t.fixed]
    if not free:
        return False
    touched = []
    for t in free:
        for scene, w, _ in t.ends:
            entry = next((x for x in touched if x[0] is scene), None)
            if entry is None:
                touched.append((scene, [w]))
            elif all(w is not v for v in entry[1]):
                entry[1].append(w)
    now = {t: t.box[0] for t in free}
    have, guess = sum(_cost(rf, s, ws) for s, ws in touched), _guess(free, now, rf.BEND)
    ranked = sorted(((_guess(free, at, rf.BEND), n, at) for n, at in enumerate(_assignments(free, fixed, lo, hi)) if at != now),
                    key=lambda z: z[:2])
    best = None
    for g, _, at in ranked[:DRAWN]:
        if g >= guess + rf.CROSS:
            break
        cost, was = _draw(rf, touched, free, at)
        if cost is None:
            continue
        _undo(was)
        if cost < have - GAIN and (best is None or cost < best[0]):
            best = (cost, at)
    if best is None:
        return False
    _draw(rf, touched, free, best[1])
    for t in free:
        dy = best[1][t] - t.box[0]
        t.box = [t.box[0] + dy, t.box[1], t.box[2] + dy, t.box[3]]
    return True


def align(rf, root, geo, hot, scopes, stats):
    """scopes: {diagram element: the limit its wires keep}."""
    parent = geo.parent
    scenes, moved, touched = {}, {}, set()

    def scene(diag):
        if diag not in scenes:
            scenes[diag] = _Scene(rf, diag, geo, hot, scopes[diag])
        return scenes[diag]

    for seq in root.iter("SL__arrayElement"):
        if seq.get("class") != "flatSequence" or not seq.findtext("bounds"):
            continue
        outer = parent.get(seq)
        while outer is not None and outer.get("class") != "diag":
            outer = parent.get(outer)
        if outer not in scopes:
            continue
        for frame in seq.iter("SL__arrayElement"):
            if frame.get("class") != "sequenceFrame" or geo.owner(frame) is not seq or frame.find("termList") is None:
                continue
            inner = next((d for d in frame.findall("diagramList/SL__arrayElement") if d.get("class") == "diag"), None)
            if inner not in scopes or not frame.findtext("bounds"):
                continue
            ft, fl, fb, fr = _nums(frame.findtext("bounds"))
            tunnels = []
            for term in frame.find("termList"):
                dco = term.find("dco")
                if dco is not None and dco.get("class") in ("seqTun", "flatSeqTun") and dco.findtext("termBounds"):
                    t = _Tunnel(dco, _nums(dco.findtext("termBounds")))
                    t.fixed = dco.get("class") != "seqTun"
                    tunnels.append(t)
            by_uid = {t.uid: t for t in tunnels}
            if not any(not t.fixed for t in tunnels):
                continue
            for diag in (outer, inner):
                s = scene(diag)
                known = {w.sig.get("uid"): w for w in s.wires}
                for sig in diag.find("signalList"):
                    for x in sig.find("termList") if sig.find("termList") is not None else []:
                        term = geo.terms.get(x.get("uid"))
                        dco = term.find("dco") if term is not None else None
                        t = by_uid.get(dco.get("uid")) if dco is not None else None
                        if t is None:
                            continue
                        w, rect = known.get(sig.get("uid")), geo.rect(x.get("uid"))
                        if w is None or rect is None:
                            t.fixed = True
                            continue
                        hy, hx = hot.of(*rect)
                        ends = [("src", w.src)] + list(enumerate(w.sinks))
                        k, p = min(ends, key=lambda e: abs(e[1][0] - hy) + abs(e[1][1] - hx))
                        if abs(p[0] - hy) + abs(p[1] - hx) > 3:
                            t.fixed = True
                            continue
                        t.ends.append((s, w, k))
            lo = TOP
            for part in (inner.find("zPlaneList") if inner.find("zPlaneList") is not None else []):
                if part.get("class") == "label" and part.findtext("bounds"):
                    lt, ll, lb, lr = _nums(part.findtext("bounds"))
                    if lt <= TOP and lr - ll >= (fr - fl) - 24 and not int(part.findtext("objFlags") or "0") & 8:
                        lo = max(lo, lb)                    # the subdiagram label across the frame
            sides = [[t for t in tunnels if t.box[1] <= 2], [t for t in tunnels if t.box[3] >= fr - fl - 2]]
            for t in tunnels:
                if not t.ends:
                    t.fixed = True
            for _ in range(2):
                if not any([_border(rf, side, lo, fb - ft - BOTTOM) for side in sides]):
                    break
            for t in tunnels:
                text = "(%d, %d, %d, %d)" % tuple(t.box)
                if _nums(t.dco.findtext("termBounds")) != t.box:
                    t.dco.find("termBounds").text = text
                    moved[t.uid] = text
                    touched.update((s, w) for s, w, _ in t.ends)
    tables = {}
    for s, w in touched:
        w.sig.find("compressedWireTable").text = w.table
        tables[w.sig.get("uid")] = w.table
    if moved:
        stats["sequenceTunnels"] = len(moved)
    return moved, tables
