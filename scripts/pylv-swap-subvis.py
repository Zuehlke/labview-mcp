"""Repoint subVI nodes and replace constants on a VI's block diagram, in an EXTRACTED bundle
(pylabview readRSRC -x), in place - what LabVIEW's {LV.SubVI}/{LV.Constant} Replace do - with no
LabVIEW. aixml-pylabview/heap_swap.py says how, and what it refuses.

    python -I pylv-swap-subvis.py [--list|--check] <main.xml> <spec.json> <vi path> [composer args...]

spec.json:
  "swaps":     [{"socket": "S.vi", "target": "C:\\\\c\\\\X.vi", "uid": "4400"}]
                every node of that name, or the one `uid` names
  "constants": [{"label": "Seed", "path": "C:\\\\c\\\\C.lvclass"}]   a .lvclass or a .ctl

--list: the plan, nothing composed or written. --check: <spec.json> is the edit's answer and
<main.xml> the REBUILT file's bundle; prints {"verified", "missing", "callTargets"}.

Prints one JSON object. Refusals exit 2 with `CANNOT SET (<kind>): ...`.
"""
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "aixml-pylabview"))
import heap_edit  # noqa: E402
import heap_swap  # noqa: E402


def main(argv):
    mode = argv[1] if len(argv) > 1 and argv[1] in ("--list", "--check") else None
    args = argv[2:] if mode else argv[1:]
    main_xml, spec_file, vi_path, extra = args[0], args[1], args[2], args[3:]
    with open(spec_file, encoding="utf-8") as f:
        spec = json.load(f)
    try:
        edit = heap_swap.SwapEdit(main_xml, vi_path)
        if mode == "--check":
            print(json.dumps(edit.check_swap(spec)))
            return 0
        targets = [r["target"] for r in spec.get("swaps") or []]
        edit.class_paths = [r["path"] for r in spec.get("constants") or [] if r["path"].lower().endswith(".lvclass")]
        edit.search = [os.path.dirname(os.path.abspath(vi_path))] + \
                      [extra[i + 1] for i, a in enumerate(extra[:-1]) if a == "--search"]
        # a target's own folder first: its namesake elsewhere is not what was asked for
        near = []
        for p in targets + edit.class_paths:
            for d in (os.path.dirname(p), os.path.dirname(os.path.dirname(p))):
                if d and d not in near:
                    near.append(d)
        extra = extra + [x for d in near for x in ("--search", d)]
        result = edit.swap(spec, compose_args=extra, dry_run=mode == "--list")
        if mode != "--list" and not result.get("nothingWritten"):
            edit.save()
    except heap_edit.Refusal as r:
        print("CANNOT SET (%s): %s" % (r.kind, r), file=sys.stderr)
        return 2
    print(json.dumps(result))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
