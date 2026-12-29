"""REPLACE A FRONT-PANEL BOOLEAN WITH ANOTHER PALETTE BOOLEAN (Push Button -> Vertical Slide Switch,
Round LED -> Square LED, ...) in an EXTRACTED bundle (pylabview readRSRC -x), in place - with no
LabVIEW, so the file keeps its save version. lvai_replace_controls' FILE route for `look` entries.

    python -I pylv-replace-control.py <main.xml> <spec.json>
    python -I pylv-replace-control.py --list <main.xml>

spec.json: {"replacements": [{"control": "<label>", "styleId": 21741}, ...]}.

What LabVIEW 2026's own Replace writes (scripting {LV.Control} Replace by Style, 2026-12-14,
docs/custom-controls.md "Palette looks in the file"), compared with LabVIEW's saves of the same
fixtures - and what this does:

- the WRAPPER (fPDCO) is untouched: uid, flags, pane slot (conNum), default data. The block
  diagram and the type table (VCTP) are byte-identical before and after: a Boolean stays a Boolean
  (one object class, stdBool), so nothing on the diagram changes;
- only the DDO inside the wrapper is rebuilt from the new style's parts (parts\\fpdco__stdBool@<id>__*,
  objects LabVIEW itself drew with New VI Object, make_look_donor.py);
- the BODY (partID 21, the part the label's masterPart names) keeps the old body's TOP-LEFT corner
  on the panel; every other new part keeps its offset from the body as the style draws it.
  NOT centred: the hand-over that suggested this route had `old + old//2 - new//2` on LabVIEW 2025;
  2026 kept the corner in all twelve Replaces measured;
- the LABEL and the CAPTION are the old parts (text, font, mode, place on the panel), in front,
  in their old order, with `masterPart` the new body's;
- a Boolean TEXT part (multiLabel, partID 22) present in both is the OLD one at its old place (OK
  Button -> Stop Button kept "OK"); one only the new style has comes from the style; one only the
  old had is dropped (Stop Button -> Push Button);
- COLOURS: every part of the same partID in both, except the body 21, takes the old part's
  fgColor/bgColor and its states' FGColor/BGColor in order, as many as both have (a Push Button's
  green light made a Vertical Slide Switch's handle green); the body and the parts only the new
  style has keep the style's, the part's own fg/bg being the state of the current value;
- the ANNEX keeps its element (uid, fields) and takes the new `rsrcID` (the style id);
- `howGrow` 240 on the ddo, the style's `MinButSize`, an empty `description` where there was none,
  the ddo's bounds the union of its visible parts - all as LabVIEW wrote them.

Kept where LabVIEW renumbered: the ddo's uid (nothing in the files names it - the diagram terminal
and the pane name the wrapper - but keeping it costs nothing); new parts get fresh uids. LabVIEW
also re-measured the label's width (one pixel less on composed labels); this keeps the old box.

REFUSES (exit 2, `CANNOT REPLACE (<kind>): ...`): no top-level control by that label, or two
(`noSuchControl`, `ambiguousLabel`); a control that is not a plain Boolean - a typedef instance, a
cluster's member, a ring, a numeric (`notBoolean`); a style id that is not a Boolean look the
composer has parts for (`noPart`).

--list prints {"controls": [{"control", "class", "styleId"}]} for every top-level control.
Prints one JSON object: {"replaced": [{"control", "styleFrom", "styleTo", "bodyTopLeft"}]}.
"""
import copy
import glob
import json
import os
import re
import sys
import xml.etree.ElementTree as ET

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "aixml-pylabview"))
import aixml2vi  # noqa: E402
import lvheap  # noqa: E402
import panel_objects  # noqa: E402

HIDDEN = 0x8                 # objFlags: a hidden part (FP_HIDDEN_BIT)
INDICATOR = 0x1              # ddo objFlags: an indicator
BODY, LABEL, CAPTION, BOOL_TEXT, ANNEX = "21", "16", "82", "22", "66"
LABEL_PARTS = (LABEL, CAPTION)


class Refusal(Exception):
    def __init__(self, kind, message):
        super().__init__(message)
        self.kind = kind


def bounds(e):
    return lvheap.parse_bounds(e.findtext("bounds"))


def parts_of(ddo):
    pl = ddo.find("partsList")
    return list(pl) if pl is not None else []


def pid(p):
    return p.findtext("partID")


def style_of(ddo):
    for p in parts_of(ddo):
        if p.get("class") == "annex":
            r = p.findtext("rsrcID")
            return int(r) if r and r.lstrip("-").isdigit() else None
    return None


def bool_looks():
    return {rid: name for name, (cls, rid) in aixml2vi.CONTROL_LOOKS.items() if cls == "stdBool"}


def donor_ddo(style_id, indicator):
    """The ddo of a part LabVIEW drew for this style and the fonts its numbers mean: the same direction first,
    then the other."""
    d = lvheap.own_parts()
    want, other = ("ind", "ctl") if indicator else ("ctl", "ind")
    for direction in (want, other):
        for f in sorted(glob.glob(os.path.join(d, "fpdco__stdBool@%d__%s__*.xml" % (style_id, direction)))):
            root = ET.parse(f).getroot()
            heap = root.find("heap")
            w = heap.find("SL__arrayElement") if heap is not None else None
            ddo = w.find("ddo") if w is not None else None
            if ddo is not None and style_of(ddo) == style_id:
                return ddo, root.get("fonts")
    return None, None


def is_true(wrapper):
    """The Boolean's default value, from the wrapper's DefaultData ("&#x01;" is true)."""
    t = wrapper.findtext("DefaultData") or ""
    t = t.strip()
    t = t[1:-1] if t.startswith('"') and t.endswith('"') else t
    raw = re.sub(r"&#x([0-9A-Fa-f]{2});", lambda m: chr(int(m.group(1), 16)), t)
    return any(ord(c) for c in raw)


def states(p):
    return p.findall("table/SL__arrayElement")


class Replacer:
    def __init__(self, main_xml):
        self.main_xml = main_xml
        base = os.path.splitext(os.path.basename(main_xml))[0]
        folder = os.path.dirname(os.path.abspath(main_xml))
        self.fp_path = os.path.join(folder, base + "_FPHb.xml")
        self.bd_path = os.path.join(folder, base + "_BDHb.xml")
        self.fp_tree = ET.parse(self.fp_path)
        self.fp = self.fp_tree.getroot()
        self.main_tree = ET.parse(main_xml)
        self.main, self.fonts_added = self.main_tree.getroot(), False
        uids = [int(e.get("uid")) for e in self.fp.iter() if (e.get("uid") or "").isdigit()]
        if os.path.exists(self.bd_path):
            uids += [int(e.get("uid")) for e in ET.parse(self.bd_path).getroot().iter()
                     if (e.get("uid") or "").isdigit()]
        self.next_uid = max(uids + [0]) + 1

    def controls(self):
        """Every TOP-LEVEL control: (label, wrapper, ddo). A cluster's member is no fPDCO."""
        out = []
        for w in self.fp.iter("SL__arrayElement"):
            if w.get("class") == "fPDCO" and w.find("ddo") is not None:
                ddo = w.find("ddo")
                out.append((aixml2vi.vi_label(ddo), w, ddo))
        return out

    def find(self, label):
        hits = [(w, d) for l, w, d in self.controls() if l == label]
        if not hits:
            raise Refusal("noSuchControl", "no top-level front-panel control is labelled %r "
                                           "(a cluster's member cannot be replaced on its own)" % label)
        if len(hits) > 1:
            raise Refusal("ambiguousLabel", "%d front-panel controls are labelled %r" % (len(hits), label))
        return hits[0]

    def uid(self):
        u = self.next_uid
        self.next_uid += 1
        return str(u)

    def replace(self, label, style_id):
        looks = bool_looks()
        wrapper, old = self.find(label)
        if old.get("class") != "stdBool":
            raise Refusal("notBoolean", "%r is a %s, not a plain Boolean - the file route replaces a Boolean "
                                        "with another Boolean look only" % (label, old.get("class")))
        if style_id not in looks:
            raise Refusal("noPart", "style %d is not a Boolean look the composer knows (%s)"
                          % (style_id, ", ".join("%s %d" % (n, r) for r, n in sorted(looks.items()))))
        indicator = bool(int(old.findtext("objFlags") or 0) & INDICATOR)
        donor, fonts = donor_ddo(style_id, indicator)
        if donor is None:
            raise Refusal("noPart", "no part was harvested for %s (%d)" % (looks[style_id], style_id))
        style_from = style_of(old)

        old_parts = parts_of(old)
        old_by = {pid(p): p for p in old_parts}
        old_body = old_by.get(BODY)
        if old_body is None or old_by.get(ANNEX) is None:
            raise Refusal("notBoolean", "%r has no Boolean body or annex part" % label)
        otop, oleft = bounds(old)[:2]
        ob = bounds(old_body)
        body_abs = (otop + ob[0], oleft + ob[1])      # the old body's top-left on the panel

        new_parts = [copy.deepcopy(p) for p in parts_of(donor)
                     if pid(p) not in LABEL_PARTS and p.get("class") != "annex"]
        new_body = next((p for p in new_parts if pid(p) == BODY), None)
        if new_body is None:
            raise Refusal("noPart", "the part for style %d has no body (partID 21)" % style_id)
        dtop, dleft = bounds(donor)[:2]
        nb = bounds(new_body)
        # absolute = donor-relative part + this shift
        sy, sx = body_abs[0] - (dtop + nb[0]), body_abs[1] - (dleft + nb[1])
        value = 1 if is_true(wrapper) else 0

        built = []
        for p in old_parts:                            # label and caption: the old ones, in front
            if pid(p) in LABEL_PARTS:
                b = bounds(p)
                built.append((p, (otop + b[0], oleft + b[1], otop + b[2], oleft + b[3])))
                mp = p.find("masterPart")
                if mp is not None:
                    mp.text = BODY
        for p in new_parts:
            keep = old_by.get(pid(p))
            if pid(p) == BOOL_TEXT and keep is not None:
                b = bounds(keep)                       # the old Boolean text, at its old place
                built.append((keep, (otop + b[0], oleft + b[1], otop + b[2], oleft + b[3])))
                continue
            b = bounds(p)
            built.append((p, (dtop + b[0] + sy, dleft + b[1] + sx, dtop + b[2] + sy, dleft + b[3] + sx)))
            p.set("uid", self.uid())
            if fonts and self.main.find("FTAB/Section") is not None:
                rows = len(self.main.find("FTAB/Section"))
                panel_objects.own_fonts(self, p, fonts)
                self.fonts_added |= len(self.main.find("FTAB/Section")) != rows
            if keep is not None and pid(p) != BODY:
                self._take_colours(p, keep)
            else:
                st = states(p)
                if len(st) > value and p.find("fgColor") is not None:
                    p.find("fgColor").text = st[value].findtext("FGColor")
                    p.find("bgColor").text = st[value].findtext("BGColor")
            self._set_state_index(p, value)
        annex = old_by[ANNEX]
        annex.find("rsrcID").text = str(style_id)

        visible = [a for p, a in built if not int(p.findtext("objFlags") or 0) & HIDDEN] or [a for _, a in built]
        top, left = min(a[0] for a in visible), min(a[1] for a in visible)
        bottom, right = max(a[2] for a in visible), max(a[3] for a in visible)
        for p, a in built:
            p.find("bounds").text = lvheap.fmt_bounds((a[0] - top, a[1] - left, a[2] - top, a[3] - left))

        pl = old.find("partsList")
        for p in list(pl):
            pl.remove(p)
        for p, _ in built:
            pl.append(p)
        pl.append(annex)
        pl.set("elements", str(len(pl)))
        old.find("bounds").text = lvheap.fmt_bounds((top, left, bottom, right))
        if old.find("howGrow") is None:
            hg = ET.Element("howGrow")
            hg.text = "240"
            hg.tail = old.find("bounds").tail
            old.insert(list(old).index(old.find("bounds")), hg)
        else:
            old.find("howGrow").text = "240"
        if old.find("description") is None:
            self._add_description(old, pl)
        mbs, dmbs = old.find("MinButSize"), donor.find("MinButSize")
        if dmbs is not None:
            if mbs is None:
                old.append(copy.deepcopy(dmbs))
            else:
                mbs.text = dmbs.text
        return {"control": label, "styleFrom": style_from, "styleTo": style_id,
                "lookFrom": looks.get(style_from), "lookTo": looks[style_id],
                "bodyTopLeft": [body_abs[0], body_abs[1]]}

    @staticmethod
    def _take_colours(p, old):
        """The old part's colours onto the new part of the same partID: its own, and its states'
        in order, as many as both have (measured on twelve Boolean Replaces)."""
        for tag in ("fgColor", "bgColor"):
            if p.find(tag) is not None and old.find(tag) is not None:
                p.find(tag).text = old.findtext(tag)
        for s, o in zip(states(p), states(old)):
            for tag in ("FGColor", "BGColor"):
                if s.find(tag) is not None and o.find(tag) is not None:
                    s.find(tag).text = o.findtext(tag)

    @staticmethod
    def _set_state_index(p, value):
        """`index`: the state a multi-state part shows, the current value's - written after
        bgColor when it is not 0 and the part has that state (LabVIEW's Replace of a Boolean whose
        default is TRUE wrote it on the three-and-four-state parts, not on a one-state frame)."""
        if p.find("table") is None:
            return
        for i in p.findall("index"):
            p.remove(i)
        if 0 < value < len(states(p)):
            idx = ET.Element("index")
            idx.text = str(value)
            idx.tail = p.find("table").tail if p.find("bgColor") is None else p.find("bgColor").tail
            anchor = p.find("bgColor") if p.find("bgColor") is not None else None
            p.insert(list(p).index(anchor) + 1 if anchor is not None else list(p).index(p.find("table")), idx)

    def _add_description(self, ddo, pl):
        """An empty description after the parts list, as LabVIEW's Replace writes one."""
        ind = (pl.tail or "\n").split("\n")[-1]       # the ddo's children's indent
        d = ET.Element("description", {"class": "cLStrObj", "uid": self.uid()})
        d.text = "\n" + ind + "  "
        strings = ET.SubElement(d, "strings", {"elements": "1"})
        strings.text = "\n" + ind + "    "
        item = ET.SubElement(strings, "SL__arrayElement")
        item.text = "[NULL]"
        item.tail = "\n" + ind + "    "
        strings.tail = "\n" + ind + "  "
        d.tail = pl.tail
        ddo.insert(list(ddo).index(pl) + 1, d)

    def write(self):
        self.fp_tree.write(self.fp_path, encoding="utf-8", xml_declaration=True)
        if self.fonts_added:
            self.main_tree.write(self.main_xml, encoding="utf-8", xml_declaration=True)


def main(argv):
    try:
        if argv[:1] == ["--list"]:
            r = Replacer(argv[1])
            print(json.dumps({"controls": [{"control": l, "class": d.get("class"), "styleId": style_of(d)}
                                           for l, _, d in r.controls()]}))
            return 0
        main_xml, spec_path = argv
        with open(spec_path, encoding="utf-8") as f:
            spec = json.load(f)
        r = Replacer(main_xml)
        done = [r.replace(e["control"], int(e["styleId"])) for e in spec["replacements"]]
        r.write()
        print(json.dumps({"replaced": done}))
        return 0
    except Refusal as e:
        sys.stderr.write("CANNOT REPLACE (%s): %s\n" % (e.kind, e))
        return 2


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
