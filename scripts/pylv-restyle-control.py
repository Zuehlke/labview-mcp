"""GIVE A FRONT-PANEL CONTROL OF AN EXISTING VI THE OBJECT OF A CUSTOM CONTROL (.ctl) - the Fuse
Design System's vi.lib\\NXG_controls, Silver, a vendor's or your own palette - in an EXTRACTED
bundle (pylabview readRSRC -x), in place, with no LabVIEW. lvai_replace_controls' FILE route for
`ctl` entries and controlStyle (issue #259).

    python -I pylv-restyle-control.py <main.xml> <spec.json>

spec.json: {"replacements": [{"control": "<label>", "ctl": "<absolute path to .ctl>"}, ...]}.

WHY NOT LabVIEW's {LV.Control} Replace: it keeps the replaced control's colours, sizes, text modes
and a cluster's field layout - an NXG indicator stayed classic grey, a numeric left-aligned, a
string 100 px wide, error out's `code` ran past the frame - and on LabVIEW 2020 it lost the label
(issue #259). Measured 2026-12-18 on the issue's probe: Replace's ddo against a palette drop's
differed in fill colours (D2D2D2 for E8EBED), widths, label and text modes.

WHAT THIS WRITES: the control's DATA OBJECT (ddo) is built anew from the .ctl's own front-panel
object, by the composer's own route (aixml2vi.custom_control_parts + build_ddo, the route
lvai_generate_vi takes for ctl= and controlStyle): its parts, colours, sizes, text modes and a
cluster's fields as the .ctl holds them, as a palette drop builds them. KEPT from the control:
- the WRAPPER (fPDCO): uid, flags, pane slot, default data - the block diagram is not touched;
- the TYPE: every typeDesc of the new object names a heap type the old object already named, by
  its labelled tree - the type table is unchanged; a type the file does not hold refuses the
  control (`typeNotInFile`), never adds one;
- the ddo's uid, its top-left corner on the panel, its label text, its description and caption.
IMAGES the .ctl embeds (Silver's PNGs) come along under indices free in the VI, an image the VI
holds already shared, in DSIM/MNGI as the composer writes them; an object needing graph pictures
(PICC) or STR sections is refused (`notComposable`).

REFUSES, per control (listed under `refused`, the others still replaced): no top-level control by that label, or two
(`noSuchControl`, `ambiguousLabel`); a typedef instance (`typedefInstance` - its binding is the
typedef tools'); a .ctl that is itself a typedef (`ctlIsTypedef`), cannot be read, or whose object
cannot hold the control's type (`notComposable`, the composer's reason).

Prints one JSON object: {"replaced": [{"control", "ctl", "classFrom", "classTo"}],
"refused": [{"control", "ctl", "kind", "detail"}]}; the heap is written only when one was replaced.
"""
import copy
import json
import os
import sys
import xml.etree.ElementTree as ET

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "aixml-pylabview"))
import aixml2vi  # noqa: E402
import harvest_parts  # noqa: E402
import lvheap  # noqa: E402

INDICATOR = 0x1
LABEL, CAPTION = "16", "82"
SENTINEL = 7000000          # heap type ids handed out while composing, mapped to the file's after


class Refusal(Exception):
    def __init__(self, kind, message):
        super().__init__(message)
        self.kind = kind


def canon(tree):
    t = copy.deepcopy(tree)
    for e in t.iter():
        for k in [k for k in e.attrib if k.startswith("ref.") or k.startswith("_")]:
            del e.attrib[k]
        e.attrib = dict(sorted(e.attrib.items()))
    return ET.tostring(t, encoding="unicode")


def parts_of(ddo):
    pl = ddo.find("partsList")
    return list(pl) if pl is not None else []


class Restyler:
    def __init__(self, main_xml):
        self.main_xml = main_xml
        base = os.path.splitext(os.path.basename(main_xml))[0]
        folder = os.path.dirname(os.path.abspath(main_xml))
        self.fp_path = os.path.join(folder, base + "_FPHb.xml")
        self.fp_tree = ET.parse(self.fp_path)
        self.fp = self.fp_tree.getroot()
        self.bundle = lvheap.Bundle(main_xml)
        uids = set(lvheap.all_uids(self.fp)) | set(lvheap.all_uids(self.bundle.bd) if self.bundle.bd is not None else [])
        self.composer = aixml2vi.Composer(lvheap.own_parts())
        self.composer.used_uids = set(uids)
        self.composer.next_uid = max(uids | {0}) + 1
        self.issued = {}                      # sentinel id -> tree
        composer = self.composer
        # the images the VI embeds already (DSIM, MNGI): a .ctl's image takes a free index, and
        # one the VI holds already is shared - Silver's numerics, paths and enums draw from
        # embedded PNGs, and without them LabVIEW could not load the panel (1013, 2026-12-18)
        have = {int(sec.get("Index")) for tag in ("DSIM", "MNGI") for blk in self.bundle.main.findall(tag)
                for sec in blk.findall("Section")}
        composer.images = harvest_parts.dsim_images(self.bundle, have)
        self.images_before = set(composer.images)

        def heap_tid(tree):
            n = SENTINEL + len(self.issued)
            self.issued[n] = copy.deepcopy(tree)
            return n
        composer.heap_tid = heap_tid

    def controls(self):
        out = []
        for w in self.fp.iter("SL__arrayElement"):
            if w.get("class") == "fPDCO" and w.find("ddo") is not None:
                out.append((aixml2vi.vi_label(w.find("ddo")), w, w.find("ddo")))
        return out

    def find(self, label):
        hits = [(w, d) for l, w, d in self.controls() if l == label]
        if not hits:
            raise Refusal("noSuchControl", "no top-level front-panel control is labelled %r "
                                           "(a cluster's member cannot be replaced on its own)" % label)
        if len(hits) > 1:
            raise Refusal("ambiguousLabel", "%d front-panel controls are labelled %r" % (len(hits), label))
        return hits[0]

    def file_types(self, ddo):
        """canonical tree -> heap type id, for every type the old object names."""
        out = {}
        for e in ddo.iter("typeDesc"):
            m = lvheap.TYPEID_RE.fullmatch((e.text or "").strip())
            if m:
                tid = int(m.group(1))
                out.setdefault(canon(self.bundle.heap_type_tree(tid, snapshot=True)), tid)
        return out

    @staticmethod
    def keep_wide_label(old, new):
        """A label drawn wider than its text keeps that width: the .ctl's own came back at the text's (136 px became 36,
        issue #330)."""
        was, now = ([p for p in parts_of(d) if p.findtext("partID") == LABEL and p.find("bounds") is not None] for d in (old, new))
        if not was or not now:
            return
        (t, l, b, r), o = lvheap.parse_bounds(now[0].findtext("bounds")), lvheap.parse_bounds(was[0].findtext("bounds"))
        if o[3] - o[1] <= r - l + 16:          # another font's text, not a hand's width
            return
        now[0].find("bounds").text = lvheap.fmt_bounds((t, l, b, l + o[3] - o[1]))
        box = lvheap.parse_bounds(new.findtext("bounds"))
        if not int(now[0].findtext("objFlags") or 0) & 8:
            new.find("bounds").text = lvheap.fmt_bounds((box[0], box[1], box[2], max(box[3], box[1] + l + o[3] - o[1])))

    def replace(self, label, ctl):
        wrapper, old = self.find(label)
        if old.get("class") == "typeDef":
            raise Refusal("typedefInstance", "%r is a typedef instance - its look is its typedef's" % label)
        if not os.path.isabs(ctl) or not os.path.isfile(ctl):
            raise Refusal("ctlMissing", "no .ctl at %s" % ctl)
        td, _, _ = aixml2vi.ctl_typedef(ctl)
        if td is not None:
            raise Refusal("ctlIsTypedef", "%s is a typedef: bind it with lvai_bind_pane_typedef" % os.path.basename(ctl))
        m = lvheap.TYPEID_RE.fullmatch((old.findtext("typeDesc") or "").strip())
        if not m:
            raise Refusal("notComposable", "%r names no type" % label)
        tree = self.bundle.heap_type_tree(int(m.group(1)), snapshot=True)
        is_ind = bool(int(old.findtext("objFlags") or 0) & INDICATOR)

        c = self.composer
        c.report = []
        el = ET.Element("Control", {"ctl": ctl.replace("\\", "\\5C")})
        cls = c._custom_control(el, label, tree, is_ind)
        if cls is None:
            why = next((r.split("|", 2)[2] for r in c.report if r.startswith(aixml2vi.CUSTOM_NOT_COMPOSED_REPORT)),
                       "the composer cannot build it")
            raise Refusal("notComposable", "%r: %s" % (label, why))
        self.issued.clear()
        try:
            new, _, _, _ = c.build_ddo(tree, is_ind, tag="ddo", force_class=cls)
        except aixml2vi.Unsupported as ex:
            raise Refusal("notComposable", "%r: %s" % (label, ex))
        extra = [k for k in ("piccs", "strs") if getattr(c, k, None)]
        if extra:
            for k in extra:
                setattr(c, k, {})
            raise Refusal("notComposable", "%r: the .ctl's object needs %s sections, which this route does not "
                                           "write" % (label, " and ".join(x.upper()[:-1] for x in extra)))

        # ---- every type the new object names, as the file already holds it
        have = self.file_types(old)
        for e in new.iter():
            if e.tag in ("typeDesc",) and lvheap.TYPEID_RE.fullmatch((e.text or "").strip()):
                n = int(lvheap.TYPEID_RE.fullmatch(e.text.strip()).group(1))
                if n < SENTINEL:
                    continue
                tid = have.get(canon(self.issued[n]))
                if tid is None:
                    raise Refusal("typeNotInFile", "%r: the .ctl's object needs a type the VI does not hold "
                                                   "for this control (%s)" % (label, self.issued[n].get("Type")))
                e.text = "TypeID(%d)" % tid
        for e in new.iter():
            for k in [k for k in e.attrib if k.startswith("_")]:
                del e.attrib[k]

        # ---- what the control keeps: uid, place, description, caption
        new.set("uid", old.get("uid"))
        ob = lvheap.parse_bounds(old.findtext("bounds"))
        # moved as the composer places an object: a cluster's pane and fields move with it - its
        # bounds alone moved, LabVIEW drew error in/out's fields outside the frame (2026-12-18)
        aixml2vi.place_obj(new, ob[0], ob[1])
        self.keep_wide_label(old, new)
        for d in new.findall("description"):
            new.remove(d)
        od = old.find("description")
        if od is not None:
            pl = new.find("partsList")
            new.insert(list(new).index(pl) + 1, copy.deepcopy(od))
        cap = next((p for p in parts_of(old) if p.findtext("partID") == CAPTION), None)
        if cap is not None and not any(p.findtext("partID") == CAPTION for p in parts_of(new)):
            pl = new.find("partsList")
            lab = next((i for i, p in enumerate(pl) if p.findtext("partID") == LABEL), 0)
            cap = copy.deepcopy(cap)
            master = next((p.findtext("masterPart") for p in pl if p.findtext("partID") == LABEL), None)
            if master is not None and cap.find("masterPart") is not None:
                cap.find("masterPart").text = master
            pl.insert(lab, cap)
            pl.set("elements", str(len(pl)))
        new.tag = old.tag
        new.tail = old.tail
        at = list(wrapper).index(old)
        wrapper.remove(old)
        wrapper.insert(at, new)
        return {"control": label, "ctl": ctl, "classFrom": old.get("class"), "classTo": new.get("class")}

    def write(self):
        self.fp_tree.write(self.fp_path, encoding="utf-8", xml_declaration=True)
        new = {i: hx for i, hx in self.composer.images.items() if i not in self.images_before}
        if not new:
            return
        # the images the new objects brought, as the composer writes them (Composer.write_main):
        # DSIM before the front-panel heap, MNGI after FPEx, one section per image
        tree = ET.parse(self.main_xml)
        m = tree.getroot()
        base = os.path.splitext(os.path.basename(self.main_xml))[0]
        for kind in ("DSIM", "MNGI"):
            items = [(i, hx) for i, hx in sorted(new.items()) if hx.startswith("MNGI:") == (kind == "MNGI")]
            if not items:
                continue
            blk = m.find(kind)
            if blk is None:
                blk = ET.Element(kind)
                at = list(m).index(m.find("FPEx")) + 1 if kind == "MNGI" and m.find("FPEx") is not None \
                    else list(m).index(m.find("FPHb"))
                m.insert(at, blk)
            for i, hx in items:
                data = bytes.fromhex(hx[len("MNGI:"):] if kind == "MNGI" else hx)
                png = kind == "MNGI" and data[:8] == b"\x89PNG\r\n\x1a\n"
                fn = "%s_%s%d.%s" % (base, kind, i, "png" if png else "bin")
                with open(os.path.join(os.path.dirname(self.main_xml), fn), "wb") as f:
                    f.write(data)
                attrs = {"Index": str(i), "PaddingLength": "0", "Format": "png", "File": fn} if png \
                    else {"Index": str(i), "Format": "bin", "File": fn}
                ET.SubElement(blk, "Section", attrs)
        tree.write(self.main_xml, encoding="utf-8", xml_declaration=True)


def main(argv):
    try:
        main_xml, spec_path = argv
        with open(spec_path, encoding="utf-8") as f:
            spec = json.load(f)
        r = Restyler(main_xml)
        done, refused = [], []
        for e in spec["replacements"]:
            try:
                done.append(r.replace(e["control"], e["ctl"]))
            except Refusal as x:     # one control refused leaves the others to be replaced
                refused.append({"control": e["control"], "ctl": e["ctl"], "kind": x.kind, "detail": str(x)})
        if done:
            r.write()
        print(json.dumps({"replaced": done, "refused": refused}))
        return 0
    except Refusal as e:
        sys.stderr.write("CANNOT REPLACE (%s): %s\n" % (e.kind, e))
        return 2


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
