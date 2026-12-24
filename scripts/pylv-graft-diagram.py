"""Put a scaffold VI's block diagram into an EXTRACTED bundle of a copy of a SUPPLIED VI, whose front
panel stays - what lvai_graft_diagram does through LabVIEW's clipboard - with no LabVIEW.
aixml-pylabview/heap_graft.py says how, and what it refuses.

    python -I pylv-graft-diagram.py [--check] <main.xml> <spec.json> <output vi path> [composer args...]

spec.json: {"scaffoldViPath", "panelViPath" (the supplied VI, where the output stands elsewhere), "allowNewControls", "copyDescriptions", "switchControls": [labels],
            "keepAutomaticErrorHandling"}

--check: <spec.json> is the edit's answer and <main.xml> the REBUILT file's bundle; prints
{"verified", "missing"}. Prints one JSON object. Refusals exit 2 with `CANNOT SET (<kind>): ...`.
"""
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "aixml-pylabview"))
import heap_edit  # noqa: E402
import heap_graft  # noqa: E402


def main(argv):
    check = len(argv) > 1 and argv[1] == "--check"
    args = argv[2:] if check else argv[1:]
    main_xml, spec_file, vi_path, extra = args[0], args[1], args[2], args[3:]
    with open(spec_file, encoding="utf-8") as f:
        spec = json.load(f)
    try:
        edit = heap_graft.GraftEdit(main_xml, vi_path)
        if check:
            print(json.dumps(edit.check_graft(spec)))
            return 0
        edit.spec_scaffold = spec["scaffoldViPath"]
        edit._move_panel_links(spec.get("panelViPath"))
        result = edit.graft(spec, compose_args=extra)
        edit.save()
    except heap_edit.Refusal as r:
        print("CANNOT SET (%s): %s" % (r.kind, r), file=sys.stderr)
        return 2
    print(json.dumps(result))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
