"""Which frame each diagram image of LabVIEW's Print VI To HTML shows - read from the VI's file.

Print.VI To HTML writes `<base>d.png` for the top-level diagram and `<base>d<N>.png` for the
N-th HIDDEN frame of the VI (issue 195, measured 2026-12-10). The frames are numbered across the
whole VI, depth first over the heap: for each structure in its diagram's node order, its frames
in the HEAP's frame order (a Case structure keeps them sorted by selector value - False before
True - not as they were made), a hidden frame getting the next image and then its own structures,
the frame shown when the VI was saved (the structure's `dIdx`) getting none - it is drawn inside
the image of the frame or diagram around it - but its structures still visited in turn. A Flat
Sequence draws every frame and gets no image.

    python frame_images.py <vi> [<vi> ...]

prints one JSON object: {"<vi>": {"images": [...], "shown": [...]}} - `images[0]` is the top
level, `images[N]` the frame of `<base>d<N>.png`; each frame entry names its structure (kind,
label when it has one, uid), the frame's index in the heap, its selector or number, and the path
of structures around it. `shown` lists the frame shown of every multi-frame structure with the
image it is drawn in.
"""
import json
import os
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
if HERE not in sys.path:
    sys.path.insert(0, HERE)

import lvheap  # noqa: E402
import vi2aixml  # noqa: E402

KINDS = {
    "select": "Case Structure",
    "eventStruct": "Event Structure",
    "sequence": "Stacked Sequence Structure",
    "flatSequence": "Flat Sequence Structure",
    "commentNode": "Disable Structure",
    "whileLoop": "While Loop",
    "forLoop": "For Loop",
    "timeLoop": "Timed Loop",
    "decomposeRecomposeStructure": "In Place Element Structure",
}
ALL_FRAMES_DRAWN = {"flatSequence"}


class ShownFrameUnknown(Exception):
    """The file does not say which frame of a structure is shown."""


def frame_names(root):
    """frame uid -> selector text (Case, Event, Disable frames) from the reader's AIXML."""
    names = {}
    for fr in root.iter("CaseFrame"):
        sel = fr.get("selector")
        if sel is not None and fr.get("uid"):
            # as the frame's header shows it: `"Flash"`, `"_Quit_", Default`, `"Stop": Value Change`
            names[fr.get("uid")] = sel.replace("\\3A", ":").replace("\\2C", ",").strip()
    return names


def structure_labels(root):
    out = {}
    for st in root.iter("Structure"):
        if st.get("uid") and st.get("label"):
            out[st.get("uid")] = st.get("label")
    return out


def walk(bd_root, names, labels):
    images = [{"image": 0, "path": []}]
    shown = []

    # A diagram's nodeList gives the ORDER; an element there may be only a reference (a bare
    # uid) to its definition in the zPlaneList - as LabVIEW saves it, where the composer writes
    # the definition into the nodeList itself.
    defs = {el.get("uid"): el for el in bd_root.iter() if el.get("class") and el.get("uid")}

    def nodes_of(diagram):
        nl = diagram.find("nodeList")
        return [defs.get(n.get("uid"), n) if n.get("class") is None else n for n in nl] if nl is not None else []

    def visit(diagram, image, path):
        for node in nodes_of(diagram):
            dl = node.find("diagramList")
            if dl is None:
                continue
            frames = list(dl)
            cls = node.get("class")
            kind = KINDS.get(cls, cls)
            multi = len(frames) > 1 and cls not in ALL_FRAMES_DRAWN
            d_idx = int(node.findtext("dIdx") or 0) if multi else None
            if multi and not 0 <= d_idx < len(frames):
                # an OLD file (LabVIEW 9.0, OpenG's Dictionary Example.vi): dIdx is no frame index
                # there (32, 36, 39 on structures of 2 to 15 frames) and no frame flag tells the
                # shown frame, so every later image number would be a guess
                raise ShownFrameUnknown("%s %s: dIdx %d with %d frames" % (kind, node.get("uid"), d_idx, len(frames)))
            for i, fr in enumerate(frames):
                desc = {"structure": kind, "structureUid": node.get("uid"), "frameIndex": i,
                        "bounds": node.findtext("bounds")}
                if node.get("uid") in labels:
                    desc["structureLabel"] = labels[node.get("uid")]
                if fr.get("uid") in names:
                    desc["selector"] = names[fr.get("uid")]
                here = path + ["%s %s" % (kind, desc.get("selector", "frame %d" % i))] if multi else path + [kind]
                if multi and i != d_idx:
                    n = len(images)
                    images.append(dict(desc, image=n, path=path))
                    visit(fr, n, here)
                else:
                    if multi:
                        shown.append(dict(desc, drawnInImage=image, path=path))
                    visit(fr, image, here)

    top = bd_root
    # the top-level diagram: the root object's diagram (class "diag") holding the nodeList
    for el in bd_root.iter():
        if el.get("class") == "diag" or (el.tag == "root" and el.find("nodeList") is not None):
            top = el
            break
    visit(top, 0, [])
    return images, shown


def read(vi):
    with tempfile.TemporaryDirectory() as tmp:
        main_xml = lvheap.extract(vi, tmp)
        reader = vi2aixml.Reader(main_xml, vi_path=os.path.abspath(vi))
        root = reader.read()
        bd = os.path.join(tmp, os.path.splitext(os.path.basename(main_xml))[0] + "_BDHb.xml")
        import xml.etree.ElementTree as ET
        bd_root = ET.parse(bd).getroot()
        images, shown = walk(bd_root, frame_names(root), structure_labels(root))
        return {"images": images, "shown": shown}


def main(argv):
    out = {}
    for vi in argv:
        try:
            out[vi] = read(vi)
        except ShownFrameUnknown as ex:
            out[vi] = {"shownFrameUnknown": str(ex)}
        except Exception as ex:  # one VI's failure must not cost the others their labels
            out[vi] = {"error": "%s: %s" % (type(ex).__name__, ex)}
    sys.stdout.write(json.dumps(out, ensure_ascii=False))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
