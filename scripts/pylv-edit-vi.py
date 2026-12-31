"""An AIXML EDIT written into the ORIGINAL VI, in an EXTRACTED bundle (pylabview readRSRC -x), in place, with no LabVIEW:
only what differs between the VI's export and the edited document is changed (aixml-pylabview/patch_edit.py).

    python -I pylv-edit-vi.py [--list|--check] <main.xml> <spec.json> <vi path> [composer args...]

spec.json: {"was": <the VI's export>, "now": <the edited document>}, two files.
--list: everything worked out, nothing written. --check: <spec.json> is the edit's answer, the spec of the edit lies beside
it, <main.xml> is the REBUILT file's bundle; prints {"verified", "missing"}.

Prints one JSON object. Refusals exit 2 with `CANNOT SET (<kind>): ...`. docs/in-place-edits.md section 17."""
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "aixml-pylabview"))
import patch_edit  # noqa: E402


def main(argv):
    mode = argv[1] if len(argv) > 1 and argv[1] in ("--list", "--check") else None
    main_xml, spec_file, vi = argv[2 if mode else 1:][:3]
    args = argv[(2 if mode else 1) + 3:]

    def load(path):
        with open(path, encoding="utf-8") as f:
            return json.load(f)
    try:
        spec = load(os.path.join(os.path.dirname(spec_file), "spec.json") if mode == "--check" else spec_file)
        was, now = patch_edit.Doc(spec["was"]), patch_edit.Doc(spec["now"])
        if mode == "--check":
            bad = patch_edit.differences(was, now, patch_edit.read_back(main_xml, vi), load(spec_file)["fresh"])
            print(json.dumps({"verified": not bad, "missing": bad[:20]}))
            return 0
        p = patch_edit.Patch(main_xml, vi)
        res = p.apply(was, now, args)
        if not mode and not res["unchanged"]:
            p.save()
    except patch_edit.Refusal as r:
        print("CANNOT SET (%s): %s" % (r.kind, " ".join(str(r).split())), file=sys.stderr)
        return 2
    except (LookupError, AttributeError, TypeError, ValueError) as e:
        print("CANNOT SET (internalError): %s" % " ".join(str(patch_edit.patch_cases.crashed(e)).split()), file=sys.stderr)
        return 2
    print(json.dumps(res))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
