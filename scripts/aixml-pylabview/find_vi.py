# -*- coding: utf-8 -*-
"""Which file is the VI of this NAME? The composer's own answer (resolve.py), for a caller that holds
a `Call` target and no path.

    python find_vi.py [--labview-root R] [--addon-locations L1;L2] <name>

<name> is what lvai_palette_index prints: `X.vi`, `Lib.lvlib:X.vi`, `IMAQ Create`. Answers one JSON
object on stdout: {"path", "target", "others"} - `target` with the owners the file names itself, `others`
the files of the same name that are NOT this target - or {"error", "similar"}, exit code 0 both times.

Its own file and not a function of resolve.py: that one is part of the reader's cache stamp, and every
cached export would be read again for it.
"""
import json
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import resolve  # noqa: E402

SHOWN = 8


def _callable(r):
    """{lower name: [files]} of the trees a user calls from by name, not LabVIEW's own resource\\."""
    r._index()
    out = {}
    for low, files in r._files.items():
        held = [f for f in files if (r.symbolic(f) or ("",))[0] in resolve.PALETTE_ANCHORS]
        if held:
            out[low] = held
    return out


def similar(r, name):
    """Names holding every word of `name`, the shortest first: a name spelled almost right."""
    words = re.findall(r"[a-z0-9]+", os.path.splitext(name.split(":")[-1])[0].lower())
    if sum(map(len, words)) < 3:        # `X` is in half of the installation's names
        return []
    hits = {os.path.basename(files[0]) for low, files in _callable(r).items() if all(w in low for w in words)}
    return sorted(hits, key=lambda n: (len(n), n.lower()))[:SHOWN]


def find(name):
    r = resolve.Resolver()
    got = r.resolve(name, [])
    if got.get("error") and not re.search(r"\.(vi|vim|vit|ctl)$", name, re.I):
        # extension-less is a name of NI Vision's .llb members only; else the `.vi` was left out
        again = r.resolve(name + ".vi", [])
        got = got if again.get("error") else again
    if got.get("error"):
        why = got["error"].split(" (searched:")[0].replace(" is neither near the caller nor in the installation",
                                                           " is not in the installation")
        return {"error": why.replace(" or near the caller", ""), "similar": similar(r, name)}
    path = got["path"]
    target = ":".join(got["qual"])
    if len(got["qual"]) == 1:
        real = resolve.materialize(path)
        owners = resolve.libraries_of(real) if real else []
        target = ":".join(owners + got["qual"])
    r._index()
    same = os.path.normcase(os.path.abspath(path))
    others = [f for f in r._files.get(os.path.basename(path).lower(), [])
              if os.path.normcase(os.path.abspath(f)) != same and (r.symbolic(f) or ("",))[0] in resolve.PALETTE_ANCHORS]
    return {"path": path, "target": target, "others": others[:SHOWN]}


def main(argv):
    names = resolve.parse_args(list(argv))
    if len(names) != 1:
        print("usage: find_vi.py [--labview-root R] [--addon-locations L1;L2] <name>", file=sys.stderr)
        return 2
    print(json.dumps(find(names[0])))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
