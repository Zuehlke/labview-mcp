"""Insert ONE subVI or primitive into an existing WIRE of a VI's block diagram, in an EXTRACTED
bundle (pylabview readRSRC -x), in place - every other object keeps its uid, its place and its
wires - with no LabVIEW.

    python -I pylv-insert-node.py [--list|--check] <main.xml> <spec.json> [<vi path> [composer args...]]

spec.json:
  "wire": {"from": {"uid": "4210", "terminal": "error out"},
           "to":   {"uid": "4211", "terminal": "error in"}}
                    the wire by its SOURCE and one SINK (AIXML uids and terminal names, as the
                    reader's export writes them); `to` may be left out on a wire with one sink,
                    `terminal` where the element has one wired terminal of that direction
  "call": "C.vi"    a subVI, named as an AIXML Call target - or "node": "Increment", a primitive
  "input": "error in", "output": "error out"
                    the inserted node's terminals the wire runs through (these are the defaults)

The node is COMPOSED (aixml2vi.py, the composer args passed through) into a scratch VI beside
the edited one - so its link records are relative to the same folder - between a Control and an
Indicator of the wire's types, and moved over: its uids renumbered past MUID, its types appended
to VCTP and the heap's slice (DTHP), its IUVI record (and a VIVI when the VI calls that subVI
nowhere else) appended, BDEx grown. It is placed on the wire, input level with the source.

--list: the plan, nothing composed or written. --check: <spec.json> is the edit's answer and
<main.xml> the REBUILT file's bundle; prints {"verified", "missing"}.

Prints one JSON object. Refusals exit 2 with `CANNOT SET (<kind>): ...`.
"""
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "aixml-pylabview"))
import heap_edit  # noqa: E402


def main(argv):
    mode = argv[1] if len(argv) > 1 and argv[1] in ("--list", "--check") else None
    listing = mode == "--list"
    args = argv[2:] if mode else argv[1:]
    main_xml, spec_file = args[0], args[1]
    vi_path = args[2] if len(args) > 2 else None
    extra = args[3:]
    with open(spec_file, encoding="utf-8") as f:
        spec = json.load(f)
    try:
        edit = heap_edit.DiagramEdit(main_xml, vi_path)
        if mode == "--check":
            # spec_file is the edit's own answer; main_xml the REBUILT file's bundle
            print(json.dumps(edit.check(spec)))
            return 0
        result = edit.insert(spec, compose_args=extra, dry_run=listing)
        if not listing:
            edit.save()
    except heap_edit.Refusal as r:
        print("CANNOT SET (%s): %s" % (r.kind, r), file=sys.stderr)
        return 2
    print(json.dumps(result))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
