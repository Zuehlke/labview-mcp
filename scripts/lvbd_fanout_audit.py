#!/usr/bin/env python3
"""lvbd_fanout_audit.py - how well a block diagram's FAN-OUT wires (three ends or more) are drawn.

    python -I lvbd_fanout_audit.py <file.vi> ...

Run with the bundled pylabview's own interpreter (as lvbd_wire_metrics.py). Reads each saved
fan-out table (wire_tree.py format) and reports per VI how many fan-outs there are and how many
look wrong: a branch reaching more than 6 px past the box its ends span (`overshootPx`, a dead
stub), or a drawn length more than 1.4 times a Manhattan spanning tree of its ends (`ratio`, a
detour or a junction in the wrong place). The spanning tree over-states the minimum (a Steiner
tree is shorter), so `ratio` is conservative. docs/diagram-layout.md section 7.
"""
import glob, os, subprocess, sys, tempfile, json
import xml.etree.ElementTree as ET
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "aixml-pylabview"))
import lvbd_backward_wires as bw
import wire_tree as wt


def tree_points(hexs):
    """-> (segments as ((y0,x0),(y1,x1)), branch point count, ends) or None, offsets from source"""
    p = wt.parse(hexs)
    if not p or p[2] is None:
        return None
    n, codes, lens, mask, marks = p
    first = wt.starting(mask)
    pos, d = (0, 0), first[0]
    stack = [((0, 0), first[1:])] if len(first) > 1 else []
    segs, ends, br, li = [], [], (1 if len(first) > 1 else 0), 0
    for joint, code in enumerate(codes + [None]):
        L = lens[li]; li += 1
        np_ = (pos[0] + d[0] * L, pos[1] + d[1] * L)
        segs.append((pos, np_)); pos = np_
        if code == 0x02:
            continue
        if code is None or code == 0x03:
            ends.append(pos)
            if code is None:
                break
            while stack and not stack[-1][1]:
                stack.pop()
            pos, dirs = stack[-1]; d = dirs.pop(0)
        elif code in wt.BRANCH:
            br += 1
            dirs = wt.leaving(code, d); d = dirs.pop(0); stack.append((pos, dirs))
        elif code in (0, 1):
            d = (wt.S if code == 0 else wt.N) if d in (wt.E, wt.W) else (wt.E if code == 0 else wt.W)
    return segs, br, [(0, 0)] + ends


def mst(pts):
    if len(pts) < 2:
        return 0
    inT, tot = {0}, 0
    dist = {i: abs(pts[i][0]-pts[0][0]) + abs(pts[i][1]-pts[0][1]) for i in range(1, len(pts))}
    while dist:
        j = min(dist, key=dist.get); tot += dist.pop(j)
        for i in dist:
            dist[i] = min(dist[i], abs(pts[i][0]-pts[j][0]) + abs(pts[i][1]-pts[j][1]))
    return tot


def run(vi, rd):
    with tempfile.TemporaryDirectory() as tmp:
        subprocess.run([sys.executable, "-I", rd, "-x", "-i", vi, "-m", os.path.join(tmp, "x.xml")],
                       capture_output=True)
        h = glob.glob(os.path.join(tmp, "*_BDHb.xml"))
        root = ET.parse(h[0]).getroot()
    fans = []
    for e in root.iter("compressedWireTable"):
        t = (e.text or "").strip()
        r = tree_points(t) if t else None
        if not r:
            continue
        segs, br, ends = r
        ys = [p[0] for p in ends]; xs = [p[1] for p in ends]
        over = 0
        for (a, b) in segs:
            for (y, x) in (a, b):
                over = max(over, min(y, max(ys)) - y if y < min(ys) else y - max(ys) if y > max(ys) else 0,
                           min(xs) - x if x < min(xs) else x - max(xs) if x > max(xs) else 0)
        length = sum(abs(a[0]-b[0]) + abs(a[1]-b[1]) for a, b in segs)
        fans.append({"ends": len(ends), "branchPts": br, "overshootPx": over,
                     "len": length, "mst": mst(ends), "ratio": round(length / max(1, mst(ends)), 2)})
    return fans


if __name__ == "__main__":
    rd = bw.readrsrc()
    for vi in sys.argv[1:]:
        f = run(vi, rd)
        bad = [x for x in f if x["overshootPx"] > 6 or x["ratio"] > 1.4 or x["branchPts"] > x["ends"] - 1]
        print(os.path.basename(vi), "fanouts", len(f), "suspicious", len(bad))
        for x in bad:
            print("   ", json.dumps(x))
