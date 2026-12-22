#!/usr/bin/env python3
"""lvbd_post_layout.py - everything lvai_layout_diagram does to a saved VI's block-diagram heap,
in one process on one extracted heap: the wire router, the window's view, the wire metrics.

    python -I lvbd_post_layout.py <BDHb.xml> [--comments <json>] [--no-route]

Each step was a process of its own with an extraction of its own - the router extracted and
rebuilt the VI, the view step extracted and rebuilt it again, the metrics extracted it a third
time (2026-12-02: two extractions and a rebuild of 0.6 s and 1 s each, per VI, for nothing).
The caller extracts once and rebuilds once, when the router or the view changed something.

Prints what the steps print - lvbd_fan_route.py's lines and, where a shown wire
label had to be put back on its wire, "wire labels N" (both unless --no-route), lvbd_fit_view.py's
"view fitted (...)" or "view unchanged" - and last "metrics {json}" for the heap as it is now.
"""
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
sys.path.insert(0, os.path.join(HERE, "aixml-pylabview"))
import xml.etree.ElementTree as ET  # noqa: E402
import lvbd_fan_route  # noqa: E402
import lvbd_fit_view  # noqa: E402
import lvbd_refine  # noqa: E402
import lvbd_wire_metrics  # noqa: E402
import wire_labels  # noqa: E402


def main(argv):
    argv = list(argv)
    route = "--no-route" not in argv
    if not route:
        argv.remove("--no-route")
    if len(argv) < 2:
        print(__doc__)
        return 2
    heap = argv[1]
    if route:
        rc = lvbd_fan_route.main(["lvbd_fan_route.py"] + argv[1:])
        if rc:
            return rc
        # the wires of each diagram once more, together: crossings, runs back, bends (8z)
        if os.environ.get("LVBD_REFINE", "1") == "1":
            with open(heap, encoding="utf-8", newline="") as f:
                text = f.read()
            new, stats = lvbd_refine.refine(text)
            if new != text:
                with open(heap, "w", encoding="utf-8", newline="") as f:
                    f.write(new)
                print("refined %s" % json.dumps(stats))
        # a label on a wire goes back onto its wire, which the router may have drawn elsewhere
        with open(heap, encoding="utf-8", newline="") as f:
            text = f.read()
        text, moved = wire_labels.reseat_text(text)
        if moved:
            with open(heap, "w", encoding="utf-8", newline="") as f:
                f.write(text)
            print("wire labels %d" % moved)
    rc = lvbd_fit_view.main(["lvbd_fit_view.py", heap])
    if rc:
        return rc
    print("metrics " + json.dumps(lvbd_wire_metrics.measure_root(ET.parse(heap).getroot())))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
