"""Delete ONE node from an EXISTING VI's block diagram, in an EXTRACTED bundle (pylabview readRSRC
-x), in place - every other object keeps its uid, its place and its wires - with no LabVIEW.

    python -I pylv-delete-node.py [--list|--check] <main.xml> <spec.json> [<vi path>]

spec.json:
  {"uid": "4212"}                        the node by its uid (the AIXML export's uid of a Call/Node)
  {"name": "C.vi", "occurrence": 0}      a Call by its target (qualified, or the file name alone)
                                         or a Node by its _name; `occurrence` picks one of several
  "bypass": "auto" | [["error in", "error out"], ...]
                                         the SOURCE wired into the input is wired to every SINK
                                         the output fed, so the chain stays closed; "auto" pairs
                                         `X in` with `X out` (`error in (no error)` with `error out`)
  "deleteConstants": true                constants whose only wire fed the node go with it

--list: the plan, nothing written. --check: <spec.json> is the edit's answer and <main.xml> the
REBUILT file's bundle; prints {"verified", "missing"}.

Measured on LabVIEW 2026's own saves (docs/in-place-edits.md section 14): the node, its wires and
its link records go (an IUVI whose LinkOffsetList named it; the VIVI too when no other call names
that VI), BDEx loses the entries of the removed records ("error of type 200" otherwise), the
node's heap types stay as orphans - LabVIEW compacts them on its next save.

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
    with open(spec_file, encoding="utf-8") as f:
        spec = json.load(f)
    try:
        edit = heap_edit.DiagramEdit(main_xml, vi_path)
        if mode == "--check":
            # spec_file is the edit's own answer; main_xml the REBUILT file's bundle
            print(json.dumps(edit.check(spec)))
            return 0
        result = edit.delete(spec, dry_run=listing)
        if not listing:
            edit.save()
    except heap_edit.Refusal as r:
        print("CANNOT SET (%s): %s" % (r.kind, r), file=sys.stderr)
        return 2
    print(json.dumps(result))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
