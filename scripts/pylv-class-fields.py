#!/usr/bin/env python
"""The private data fields of a `.lvclass` as AIXML spells them, without LabVIEW.

    pylv-class-fields.py <class.lvclass> [--labview-root ...]

Prints one JSON document: {"fields": [{"name", "nameAttribute", "escaped", "type", "value", "ctl",
"classes", "nestedTypedef"}]}, in field order. `type`, `value` and `nameAttribute` (as `_name`) go
into an AIXML control as they are, `escaped` into `fields=` and as a terminal name; `ctl` is the absolute path of the typedef the field is bound to (null for none),
`typedefMissing` the path of one that is not there; `classes` the class of each
`ref{UDClassInst}` in the type; `nestedTypedef` says that a typedef sits INSIDE an unbound field
(an array of a typedef, a cluster holding one), which a control composed from `type` would lose.

What lvai_create_accessors' file route composes an accessor's pane from
(docs/lvclass-creation.md 11). The control lives at the synthetic path <class>.lvclass\\<name>.ctl,
and its typedef links are relative to THAT - one level deeper than the class file.
"""

import importlib.util
import json
import os
import pathlib
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "aixml-pylabview"))

import aixml2vi    # noqa: E402
import lvheap      # noqa: E402
import resolve     # noqa: E402
import vi2aixml    # noqa: E402


def decoder():
    spec = importlib.util.spec_from_file_location("pylv_class_privatedata",
                                                  os.path.join(HERE, "pylv-class-privatedata.py"))
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def field_objects(fp):
    """The controls inside the private data cluster, in FIELD order (the pane lists them last
    first)."""
    for ddo in fp.iter("ddo"):
        if ddo.get("class") in ("stdClust", "typeDef"):
            cluster = ddo if ddo.get("class") == "stdClust" else ddo.find(".//*[@class='stdClust']")
            pane = cluster.find("paneHierarchy/zPlaneList") if cluster is not None else None
            if pane is None:
                return []
            return [c for c in pane if c.get("class") not in ("label", "cosm", "annex", None)][::-1]
    return []


def main(argv):
    argv = resolve.parse_args(argv)
    path = os.path.abspath(argv[0])
    name = os.path.splitext(os.path.basename(path))[0]
    with tempfile.TemporaryDirectory(prefix="classfields_") as work:
        ctl = os.path.join(work, "pdc.ctl")
        import contextlib
        import io
        with contextlib.redirect_stdout(io.StringIO()):
            decoder().decode(pathlib.Path(path), pathlib.Path(ctl))
        main_xml = lvheap.extract(ctl, work)
        # where its relative links start from; .vi, because the reader exports no panel control of a .ctl
        inside = os.path.join(path, name + ".vi")
        reader = vi2aixml.Reader(main_xml, vi_path=inside)
        root = reader.read()
        controls = [e for e in root if e.tag == "Control"]
        if len(controls) != 1 or not (controls[0].get("type") or "").startswith("cluster"):
            sys.exit("CANNOT READ (privateDataUnread): the private data did not read as one cluster control")
        cluster = controls[0]
        if not cluster.get("type").startswith("cluster{"):
            print(json.dumps({"fields": []}))
            return 0
        elements = [e for e in aixml2vi.split_top(cluster.get("type")[len("cluster{"):-1]) if e]
        values = aixml2vi.split_top((cluster.get("value") or "[]")[1:-1])
        objects = field_objects(reader.b.fp)
        links = vi2aixml.typedef_links_by_uid(reader.b.main, inside)
    if len(objects) != len(elements):
        sys.exit("CANNOT READ (privateDataUnread): %d fields in the type, %d controls in the cluster"
                 % (len(elements), len(objects)))
    names = next((list(n) for e, n in getattr(reader, "class_refs", []) if e is cluster), [])
    out = []
    for i, (element, obj) in enumerate(zip(elements, objects)):
        typ, label = aixml2vi.split_field(element)
        bound = links.get(obj.get("uid")) if obj.get("class") == "typeDef" else None
        refs = typ.count("ref{UDClassInst}")
        own, names = names[:refs], names[refs:]
        inner = [o for o in obj.iter() if o is not obj and o.get("class") == "typeDef"]
        out.append({
            "name": label or "",
            "nameAttribute": vi2aixml.name_attr(label or ""),
            "escaped": vi2aixml.escape(label or ""),
            "type": typ,
            "value": values[i] if len(values) == len(elements) else None,
            "ctl": bound if bound and os.path.isfile(bound) else None,
            "typedefMissing": (bound or "unlinked") if obj.get("class") == "typeDef"
                              and not (bound and os.path.isfile(bound)) else None,
            "classes": own,
            "nestedTypedef": bool(inner) and obj.get("class") != "typeDef",
        })
    print(json.dumps({"fields": out}))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
