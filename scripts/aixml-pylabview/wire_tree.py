# -*- coding: utf-8 -*-
"""The FAN-OUT wire table: a tree, walked depth first from the source.

    [n joints] 00 08 [n-2 codes] [n-1 lengths]

decoded with fanout_calibrate.py on LabVIEW's own saves (2026-10-11): `08` starts east from the
source's hotpoint; each later joint but the last carries a code - a BEND gives the direction of
its next segment, perpendicular to the last (00 right/down, 01 left/up, as the two-ended format's
direction bytes), a BRANCH POINT the absolute directions leaving it (04 up+down+right, 05
down+right, 06 up+right, 07 up+down), explored in the order up, down, right; 03 ends a branch at a
terminal and the walk returns to the last branch point with a direction left. The lengths are the
segments in walk order, >= 255 written FF + 16 bit; the last joint is the last terminal's.

A branch never runs straight back along the segment that reached its branch point: a direction
that is the exact reverse of the heading the walk arrives with is taken NORTH off a horizontal
segment and WEST off a vertical one (`leaving`). Measured 2026-11-21 over NI's examples and a
quarter of vi.lib: the two readings place the ends differently on 10 fan-outs of about 6 500, 9
fit only with the turn, none only without. It is how a tree carries a branch west.
"""

E, S, W, N = (0, 1), (1, 0), (0, -1), (-1, 0)      # (dy, dx)
BRANCH = {0x04: [N, S, E], 0x05: [S, E], 0x06: [N, E], 0x07: [N, S]}
CODE_OF = {tuple(v): k for k, v in BRANCH.items()}
REVERSE = {E: W, W: E, N: S, S: N}


def leaving(code, heading):
    """The directions leaving a branch point with this code, in walk order, for a walk that
    arrives with `heading`: the code's absolute directions, the one that would double back turned
    north (horizontal arrival) or west (vertical arrival)."""
    turned = N if heading in (E, W) else W
    return [turned if d == REVERSE[heading] else d for d in BRANCH[code]]
# the direction of the FIRST segment: east almost always; a Feedback Node's output leaves west
# (02, as in a two-ended table) or north (01)
START = {0x08: E, 0x02: W, 0x01: N, 0x04: S}


def starting(mask):
    """The directions leaving the SOURCE, in walk order, or None. The start byte is a bit mask
    (01 north, 02 west, 04 south, 08 east); with several bits the source is itself a branch point,
    and the walk takes its directions in rising bit order. Measured 2026-11-21: 163 fan-outs of
    LabVIEW's own saves start with 03, 05, 06, 09, 0A, 0C or 0D, and that reading puts every end of
    the 93 of them whose ends are all exact where the hotpoints are - the only order that does."""
    dirs = [START[bit] for bit in (0x01, 0x02, 0x04, 0x08) if mask & bit]
    return dirs if dirs and not mask & ~0x0F else None


def parse(hexs):
    """-> (n joints, codes, lengths, start mask, marked joints) or None.

    [n] [k] [k marks] [start mask] [n-2 codes] [n-1 lengths]: k is 0 in the common table. With
    k = 1 the mark is the index of a joint (0 = the first after the source) where a terminal sits
    ON the wire - a sink it passes on a straight run (code 02, straight on) or at a bend - besides
    the ends the walk reaches. Measured 2026-11-21: 223 of the 223 such tables of LabVIEW's own saves
    whose ends are all exact read that way.

    With k > 1 the FIRST mark is a joint index and each later one the number of joints BETWEEN
    its tap and the one before (2026-12-02, from an outside report checked against LabVIEW's
    `Wire.Joints` on LabVIEW 2025 saves: `05 03 00 00 00 04 02 02 02 33 31 31 31` taps joints 0,
    1 and 2 of a straight wire south). Until then k > 1 was refused because its marks were read
    as absolute indices. A table whose last tap lies PAST the last joint stores n-2 lengths - the
    segment to that sink is not stored - and still answers None for the lengths here."""
    b = bytes.fromhex(hexs)
    if len(b) < 3:
        return None
    n, k = b[0], b[1]
    if n < 3 or len(b) < 3 + k or starting(b[2 + k]) is None:
        return None
    marks = []
    for m in b[2:2 + k]:
        marks.append(m if not marks else marks[-1] + 1 + m)
    if marks and marks[-1] > n - 2:
        return None             # a tap past every joint: not a tree table (a two-ended one?)
    o = 3 + k
    codes = list(b[o:o + n - 2])
    rest = b[o + n - 2:]
    lens, i = [], 0
    while i < len(rest):
        if rest[i] == 0xFF:
            lens.append(int.from_bytes(rest[i + 1:i + 3], "big"))
            i += 3
        else:
            lens.append(rest[i])
            i += 1
    if k > 1 and marks[-1] >= n - 2:
        # a tap past the last joint goes with n-2 lengths (unread here); with n-1 the reading does
        # not hold - `05 02 02 00 08 ...` would put a sink twice on one branch end
        lens = None
    return n, codes, lens if lens is not None and len(lens) == n - 1 else None, b[2 + k], marks


def _two_ended(b):
    """`01`, or [n joints] [start 01|02|04|08] [n-2 directions] [n-2 lengths]."""
    if b == b"\x01":
        return True
    if len(b) < 2 or b[0] < 2 or b[1] not in START or any(d not in (0, 1) for d in b[2:b[0]]):
        return False
    i, lens = b[0], 0
    while i < len(b):
        i += 3 if b[i] == 0xFF else 1
        lens += 1
    return i == len(b) and lens == b[0] - 2


def ends(hexs):
    """How many SPOTS a compressedWireTable joins, the source's included, or None where this does
    not know its shape: 2 for the two-ended format, a tree's source, branch ends and taps."""
    try:
        b = bytes.fromhex(hexs or "")
    except ValueError:
        return None
    if _two_ended(b):
        return 2
    if b[:1] == b"\x02":
        # no joint between: a straight wire in the tree format (02 00 08 L), or its end as a tap
        return 2 if len(b) >= 4 and (b[1] == 0 and b[2] in START
                                     or len(b) == 4 and b[1:3] == b"\x01\x00" and b[3] in START) else None
    p = parse(hexs or "")
    if not p:
        return None
    _, codes, lens, _, marks = p
    # a tap ON the last joint, its segment not stored (n-2 lengths, see parse), IS the last end
    last = 0 if marks and marks[-1] == p[0] - 2 and lens is None else 1
    return 1 + codes.count(0x03) + len(marks) + last


def fits(hexs, n):
    """True where LabVIEW loads a wire of `n` terminals with this table. The two-ended format is
    for two terminals only: on a wire of three LabVIEW could not load the diagram (issue #254, load
    error code 6). A tree joins up to `n` spots - fewer where terminals lie ON each other, as two
    flat-sequence tunnels do. Checked 2026-12-17 against the termList of every signal in NI's
    vi.lib and examples (docs/in-place-edits.md section 14d)."""
    k = ends(hexs)
    if k is None or _two_ended(bytes.fromhex(hexs)):
        return k == n
    return k == n or 3 <= n and k < n


def generic(n):
    """A table that fits a wire of `n` terminals, its geometry left to LabVIEW's repair, or None.
    A comb with one spot per terminal. NOT parts/wiretables.json's `0200087F` for three: that is
    ONE spot 127 px off, and LabVIEW took the source off a wire whose two sinks share a spot
    (measured 2026-12-17: "This wire connects one or more data sinks but has no source")."""
    return "0208" if n == 2 else encode([(16 * i, 100) for i in range(1, n)], 50)


def is_generic(hexs, n):
    """True for the table `generic` gives a wire of `n` terminals: it walks like a real one, and
    still says nothing about where the ends are - a layout plans such a wire anew."""
    return n > 2 and (hexs or "").strip().upper() == generic(n)


def walk(hexs):
    """-> the terminal ends' offsets (dy, dx) from the source hotpoint, in walk order, or None."""
    p = parse(hexs)
    if not p or p[2] is None:
        return None
    n, codes, lens, mask, marks = p
    first = starting(mask)
    pos, d = (0, 0), first[0]
    stack = [((0, 0), first[1:])] if len(first) > 1 else []   # (position, remaining directions) of branch points
    ends = []
    li = 0
    for joint, code in enumerate(codes + [None]):
        # the segment into this joint
        if li >= len(lens):
            return None
        L = lens[li]
        li += 1
        pos = (pos[0] + d[0] * L, pos[1] + d[1] * L)
        if code is not None and joint in marks:
            ends.append(pos)                # a terminal the wire passes through
        if code == 0x02:
            continue                        # straight on
        if code is None or code == 0x03:
            ends.append(pos)
            if code is None:
                break
            while stack and not stack[-1][1]:
                stack.pop()
            if not stack:
                return None
            pos, dirs = stack[-1]
            d = dirs.pop(0)
        elif code in BRANCH:
            dirs = leaving(code, d)
            d = dirs.pop(0)
            stack.append((pos, dirs))
        elif code in (0x00, 0x01):
            if d in (E, W):
                d = S if code == 0 else N
            else:
                d = E if code == 0 else W
        else:
            return None
    return ends if li == len(lens) else None


# a sink that shares its row with a NEARER sink is reached over a detour track this far out
# (above for rows above or at the source, below for rows below), and enters from JOG_IN px west
JOG, JOG_IN = 12, 8


def _single(dy, dx, junction_x):
    """One spot that several terminals share, in the tree format as LabVIEW writes it: straight
    `02 00 08 16`, round a corner `04 00 08 01 00 50 1E 30` (east 80, up 30, east 48)."""
    def ln(v):
        return "%02X" % v if v < 255 else "FF%04X" % v
    if dy == 0:
        return "020008" + ln(dx)
    return "040008%s00%s%s%s" % ("01" if dy < 0 else "00", ln(junction_x), ln(abs(dy)), ln(dx - junction_x))


def encode(sinks, junction_x):
    """A comb from the source hotpoint (0, 0): east to junction_x, a vertical spine through every
    sink's row, and from the spine east into each sink - (dy, dx) offsets, each sink right of the
    spine. Two sinks on ONE row: the nearer is reached straight, every farther one over a detour
    track JOG px further out, east to JOG_IN px before it, back to its row and in.
    Written in walk order: up, then down, then straight on; along a spine the walk goes on to the
    farthest track first and takes each track's arm on its way back.
    -> the table's hex, or None where that shape does not fit (a sink left of the spine)."""
    if junction_x <= 0 or any(dx <= junction_x for _, dx in sinks):
        return None
    # terminals that lie ON each other are one spot of the tree: two flat-sequence tunnels on one
    # place (issue #254) were a wire with no route until 2026-12-17
    sinks = list(dict.fromkeys(sinks))
    if len(sinks) == 1:
        return _single(*sinks[0], junction_x)
    rows = {}
    for dy, dx in sinks:
        rows.setdefault(dy, []).append(dx)
    used = set(rows)
    tracks = {}                                 # track y -> (sink y, sink x)
    for y in sorted(rows):
        xs = sorted(rows[y])
        tracks[y] = (y, xs[0])
        step = -JOG if y <= 0 else JOG
        t = y
        for prev, x in zip(xs, xs[1:]):
            if x - JOG_IN <= max(prev, junction_x):
                return None                     # the jog would come down on the nearer sink
            t += step
            while t in used:
                t += step
            used.add(t)
            tracks[t] = (y, x)
    ys = sorted(tracks)
    up = [y for y in ys if y < 0][::-1]       # nearest first
    down = [y for y in ys if y > 0]
    at0 = 0 in ys
    dirs = ([N] if up else []) + ([S] if down else []) + ([E] if at0 else [])
    if dirs == [E]:
        return None        # a single sink straight on is a two-ended wire
    if len(dirs) == 1:
        trunk = 0x01 if dirs[0] == N else 0x00     # a bend, not a branch point
    else:
        trunk = CODE_OF[tuple(dirs)]
    joints = [(junction_x, trunk)]             # (length of the segment into it, its code)

    def arm(t):
        """east from the spine at track t into its sink, over the detour where t is one"""
        ky, kx = tracks[t]
        if ky == t:
            joints.append((kx - junction_x, 0x03))
        else:
            joints.append((kx - JOG_IN - junction_x, 0x00 if ky > t else 0x01))   # turn to the row
            joints.append((abs(ky - t), 0x00))                                   # turn east
            joints.append((JOG_IN, 0x03))

    def spine(levels, direction, prev):
        y = levels[0]
        if len(levels) == 1:
            joints.append((abs(y - prev), 0x00))                  # bend east
        else:
            joints.append((abs(y - prev), 0x05 if direction == S else 0x06))   # on + east
            spine(levels[1:], direction, y)
        arm(y)                                                  # taken on the way back

    if up:
        spine(up, N, 0)
    if down:
        spine(down, S, 0)
    if at0:
        arm(0)
    joints[-1] = (joints[-1][0], None)          # the last terminal's end is implied
    lens = [L for L, _ in joints]
    codes = [c for _, c in joints[:-1]]
    if any(v <= 0 for v in lens):
        return None
    if len(codes) + 2 > 0xFF:
        # the joint count is ONE byte: a fan to 150 Build Paths (a Caraya runner of 150 tests,
        # 2026-11-29) has 577 joints, `%02X` wrote 241 and pylabview refused the odd hex
        return None

    def ln(v):
        return "%02X" % v if v < 255 else "FF%04X" % v
    return "%02X0008%s%s" % (len(codes) + 2, "".join("%02X" % c for c in codes), "".join(ln(v) for v in lens))


def encode_spine(sinks):
    """A tree whose SPINE IS THE SOURCE'S OWN COLUMN: north and/or south from the source's hotpoint
    (start mask 01 / 04, with 02 / 08 for one sink on the source's row, west / east of it), and
    from the spine an arm east or west into each sink - one sink per row. Arriving on a vertical,
    a code's reversed direction reads WEST (`leaving`): going north, 06 is on + east and 07 on +
    west; going south, 05 is on + east and 07 west + on - the west arm walked first. For a
    terminal on a frame's RIGHT border whose sinks lie west of it, or on both sides (a Stacked
    Sequence's local). Measured 2026-12-10 on a local read by Square, Absolute Value and Negate
    (two sinks above, one below) in a LabVIEW 2025 file: this shape loaded with no repair, where
    the comb that STARTED WEST to a spine of its own (`encode_west` until that day) cost a
    "can't find terminal for interm joint" and a "can't find joint for terminal hotpoint" in
    every one of eight variants (spine 22, 32 and 72 px from the sinks, the lower sink entered
    from the east, from above and from below, the upper pair as a tap, the branches walked south
    first). LabVIEW's own route of a local read west and east starts the same way (`05 00 01 06 01
    03 ...`: north, then [N, E]). NI's examples hold no fan-out that reaches a branch point heading
    west. -> the table's hex, or None where the shape does not fit."""
    rows = {}
    for dy, dx in sinks:
        if dy in rows or dx == 0:
            return None
        rows[dy] = dx
    up = sorted((y for y in rows if y < 0), reverse=True)
    down = sorted(y for y in rows if y > 0)
    level = rows.get(0)
    mask = ((0x01 if up else 0) | (0x02 if level is not None and level < 0 else 0)
            | (0x04 if down else 0) | (0x08 if level is not None and level > 0 else 0))
    joints = []
    junction_x = 0

    def arm(y):
        joints.append((abs(rows[y] - junction_x), 0x03))

    def bend(y):
        return 0x00 if rows[y] > junction_x else 0x01     # off a vertical: 00 east, 01 west

    def spine(levels, direction, prev):
        y = levels[0]
        L = abs(y - prev)
        if len(levels) == 1:
            joints.append((L, bend(y)))
            arm(y)
            return
        east = rows[y] > junction_x
        if direction == N:
            joints.append((L, 0x06 if east else 0x07))     # [N, E] / [N, W]: on first
            spine(levels[1:], N, y)
            arm(y)
        elif east:
            joints.append((L, 0x05))                       # [S, E]: on first
            spine(levels[1:], S, y)
            arm(y)
        else:
            joints.append((L, 0x07))                       # [W, S]: the arm first
            arm(y)
            spine(levels[1:], S, y)

    # the start directions in the walk's order, rising bit order: north, west, south, east
    if up:
        spine(up, N, 0)
    if mask & 0x02:
        arm(0)
    if down:
        spine(down, S, 0)
    if mask & 0x08:
        arm(0)
    if len(joints) < 2:
        return None
    joints[-1] = (joints[-1][0], None)
    lens = [L for L, _ in joints]
    codes = [c for _, c in joints[:-1]]
    if any(v <= 0 for v in lens) or len(codes) + 2 > 0xFF:
        return None

    def ln(v):
        return "%02X" % v if v < 255 else "FF%04X" % v
    return "%02X00%02X%s%s" % (len(codes) + 2, mask, "".join("%02X" % c for c in codes), "".join(ln(v) for v in lens))
