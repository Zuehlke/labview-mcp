"""Show, change or remove the LABELS ON WIRES of a VI's block diagram, in an EXTRACTED bundle
(pylabview readRSRC -x), in place, with no LabVIEW: every object, uid, place and wire is kept.

    python -I pylv-set-wire-labels.py [--list|--check] <main.xml> <spec.json> [<vi path>]

spec.json:
  "labels": [{"from": {"uid": "4210", "terminal": "error out"}, "text": "Boiler Data"}, ...]
                    a wire by its SOURCE (AIXML uid and terminal name, as the reader's export
                    writes them; `terminal` may be left out where the element has one wired
                    output). An empty text removes the wire's label.
  "overlap": true   write a label also where it covers a node, a label or another wire; without it
                    such a label is left out and its row answers `noRoom`. Likewise a label that
                    repeats what the diagram shows at the wire's end, or a label the diagram
                    already has (`needless`)

--list with no labels: every wire of the VI - its source and sinks, the label it shows, the length
of its longest horizontal run; with labels: the plan, nothing written. --check: <spec.json> is the
edit's answer and <main.xml> the REBUILT file's bundle; prints {"verified", "missing"}.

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
    args = argv[2:] if mode else argv[1:]
    main_xml, spec_file = args[0], args[1]
    vi_path = args[2] if len(args) > 2 else None
    with open(spec_file, encoding="utf-8") as f:
        spec = json.load(f)
    try:
        edit = heap_edit.DiagramEdit(main_xml, vi_path)
        if mode == "--check":
            print(json.dumps(edit.check_wire_labels(spec)))
            return 0
        if mode == "--list" and not spec.get("labels"):
            print(json.dumps({"wires": edit.list_wires()}))
            return 0
        result = edit.set_wire_labels(spec, dry_run=mode == "--list")
        if mode != "--list":
            edit.save()
    except heap_edit.Refusal as r:
        print("CANNOT SET (%s): %s" % (r.kind, r), file=sys.stderr)
        return 2
    print(json.dumps(result))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
