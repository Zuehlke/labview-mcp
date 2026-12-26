"""Set the FONT, the text colour and the alignment of front-panel controls and indicators in an
EXTRACTED bundle (pylabview readRSRC -x), in place - with no LabVIEW, so the file keeps its version.

    python -I pylv-set-control-fonts.py [--list|--check] <main.xml> <spec.json> [<vi path>]

spec.json: {"fonts": [{"control": "<label>", "part": "text"|"label"|"caption", "size": 14, "bold":
true, "italic": ..., "underline": ..., "strikeout": ..., "name": "Courier New", "color": "#RRGGBB",
"align": "left"|"center"|"right"}]}. "part" is the control's own text (value, item or button text)
by default. "control" is a top-level label or `Cluster.Element`; an array's text is its element's.
What an entry leaves out stays as it is.

--list with no fonts: the fonts of every top-level control; with fonts: the plan, nothing written.
--check: <spec.json> is the edit's answer and <main.xml> the REBUILT file's bundle; prints
{"verified", "missing"}. Prints one JSON object. Refusals exit 2 with `CANNOT SET (<kind>): ...`
(controlNotFound, controlAmbiguous, noSuchText, noFontTable), nothing written.

HOW LabVIEW HOLDS A FONT (measured 2026-12-26 on LabVIEW 2026 from its own saves after VI Server
writes of Text.Font / Label.Font / Boolean Text.Font / Numeric Text.Font, docs/control-fonts.md):
a text's `fr` holds one `fontRun` whose `fontid` counts the VI's FTAB entries behind the section's
Prop3 leading ones; no run is entry 0, the application font. An entry is
- Name: "0" application, "1" system, "2" dialog font, or a font's own name;
- Prop2 the size, 32768 for the station's own;
- Prop3 0x400, plus 1 strikeout, 2 italic, 4 underline; 0x8000 marks a plain style left to the station;
- Prop4 the weight: 1000 bold, 32768 the station's (plain), 0 plain in a font named by its own name;
- Prop6..8 the line height and two widths of the font on the screen (METRICS).
`fontcolor` sits in the run. The alignment is two bits of the text's `mode`: 0x20 centre, 0x10 right.

A text taller than its box makes the box grow DOWNWARDS as LabVIEW does it: text, frame and lower
arrow by the same pixels; a button grows about its middle. A label keeps its lower edge, so the control's top moves up.
"""
import importlib.util
import json
import math
import os
import sys
import xml.etree.ElementTree as ET

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "aixml-pylabview"))
import lvheap  # noqa: E402

_spec = importlib.util.spec_from_file_location("pylv_set_control_help", os.path.join(HERE, "pylv-set-control-help.py"))
_help = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(_help)

INHERIT = 32768
BOLD = 1000
STYLES = {"strikeout": 1, "italic": 2, "underline": 4}
ALIGN = {"left": 0, "right": 0x10, "center": 0x20}
SPECIAL = {"application": "0", "system": "1", "dialog": "2"}
# the value text: a string's or path's (11), a numeric's (10), an enum's or ring's item (12), a Boolean's (22)
VALUE_PARTS = ("12", "11", "10", "22")
PARTS = {"text": VALUE_PARTS, "label": ("16",), "caption": ("82",)}
# size -> (line height, two widths plain, two widths bold) of the application font, as LabVIEW wrote them
METRICS = {8: (8, 108, 104, 118, 115), 9: (9, 131, 123, 138, 132), 10: (10, 131, 123, 138, 132),
           11: (11, 149, 141, 162, 149), 12: (12, 163, 158, 180, 170), 13: (13, 212, 196, 216, 207),
           14: (13, 212, 196, 216, 207), 15: (15, 216, 213, 237, 223), 16: (15, 216, 213, 237, 223),
           18: (17, 239, 228, 256, 243), 20: (20, 273, 263, 300, 282), 22: (21, 292, 281, 320, 299),
           24: (23, 312, 302, 344, 319), 28: (28, 367, 350, 403, 372), 32: (32, 442, 420, 486, 450),
           36: (36, 475, 457, 517, 489), 48: (48, 654, 634, 719, 674), 72: (72, 990, 947, 1075, 1013)}


def metrics(size, bold, own=False):
    """(line height, width, width) at a size: LabVIEW's own numbers, in between scaled from the next
    smaller. A font named by its own name is as high as its size (Courier New 24: 24, the application font 23)."""
    size = 13 if size == INHERIT else size
    base = max((s for s in METRICS if s <= size), default=min(METRICS))
    h, a, b, ab, bb = METRICS[base]
    k = 1 if base == size else size / base
    return size if own else round(h * k), round((ab if bold else a) * k), round((bb if bold else b) * k)


def fonts_of(section):
    """The entries a fontid counts."""
    return section.findall("Font")[int(section.get("Prop3") or 0):]


def text_part(obj, part):
    """(object that owns the parts, the part) of a control's text; an array's and a typedef instance's
    text is that of the object they hold."""
    for pid in PARTS[part]:
        for p in obj.find("partsList") if obj.find("partsList") is not None else ():
            if p.findtext("partID") == pid and p.find("textRec") is not None:
                return obj, p
    if part == "text" and obj.get("class") in ("indArr", "typeDef"):
        for holder in (c for c in obj.iter() if c is not obj and c.find("partsList") is not None):
            if holder.find("partID") is None:
                hit = text_part(holder, part)
                if hit is not None:
                    return hit
    return None


def read(rec, section):
    """The font of a text as the entries spell it."""
    run = rec.find("fr/SL__arrayElement")
    index = int((run.findtext("fontid") if run is not None else None) or 0)
    entries = fonts_of(section)
    font = entries[index] if index < len(entries) else entries[0]
    flags = int(font.get("Prop3"))
    size = int(font.get("Prop2"))
    color = run.findtext("fontcolor") if run is not None else None
    mode = int(rec.findtext("mode") or 0)
    named = {v: k for k, v in SPECIAL.items()}
    out = {"name": named.get(font.findtext("Name"), font.findtext("Name")),
           "size": None if size == INHERIT else size, "bold": font.get("Prop4") == str(BOLD)}
    out.update({k: bool(flags & bit) for k, bit in STYLES.items()})
    out["color"] = "#" + color[-6:].upper() if color else None
    out["align"] = "center" if mode & 0x20 else "right" if mode & 0x10 else "left"
    return out


def height(rec, section):
    font = read(rec, section)
    return metrics(font["size"] or INHERIT, font["bold"], font["name"] not in SPECIAL)


def entry(section, font):
    """The fontid of the entry that says `font`, added when the table has none."""
    style = sum(bit for k, bit in STYLES.items() if font[k])
    name = SPECIAL.get(font["name"], font["name"])
    own = name not in SPECIAL.values()
    weight = BOLD if font["bold"] else 0 if own else INHERIT
    size = font["size"] or INHERIT
    for i, f in enumerate(fonts_of(section)):
        if (f.findtext("Name"), int(f.get("Prop2")), int(f.get("Prop4")), int(f.get("Prop3")) & 7) == (name, size, weight, style):
            return i
    line, w1, w2 = metrics(size, font["bold"], own)
    plain = size == INHERIT and style == 0 and not own
    new = ET.SubElement(section, "Font", {
        "Prop2": str(size), "Prop3": str(0x400 | style | (0x8000 if plain else 0)), "Prop4": str(weight),
        "Prop6": str(line), "Prop7": str(w1), "Prop8": str(w2)})
    ET.SubElement(new, "Name").text = name
    return len(fonts_of(section)) - 1


def put(parent, tag, text):
    el = parent.find(tag)
    if el is None:
        el = ET.SubElement(parent, tag)
    el.text = text


def move(el, top=0, bottom=0):
    b = lvheap.parse_bounds(el.findtext("bounds"))
    el.find("bounds").text = lvheap.fmt_bounds((b[0] + top, b[1], b[2] + bottom, b[3]))


def grow_text(owner, part, need):
    """The box of a value text `need` px high, and what surrounds it; the pixels it grew."""
    t, _, b, _ = lvheap.parse_bounds(part.findtext("bounds"))
    by = need - (b - t)
    if by <= 0:
        return 0
    for p in owner.find("partsList"):
        if p.findtext("bounds") is None or p.findtext("partID") in ("16", "82"):
            continue
        pt, _, pb, _ = lvheap.parse_bounds(p.findtext("bounds"))
        how = p.findtext("howGrow")
        if p is part or how in ("240", "4288") and pb >= b:
            move(p, 0, by)                        # text, frame, scroll bar: taller
        elif how == "12288" and pb > b:
            move(p, by, by)                       # the lower increment button: down
        elif how == "4104":
            move(p, by // 2, by // 2)
    move(owner, 0, by)
    return by


def resize_line(owner, part, old, new):
    """A label's or button text's box for the new font. A label above its control keeps its lower edge
    by moving the control's own box up; a button's text stays centred,
    and is a pixel wider rather than clipped."""
    t, l, b, r = lvheap.parse_bounds(part.findtext("bounds"))
    lines = max(1, round((b - t - 2) / old[0]))
    h, w = lines * new[0] + 2, (r - l - 4) * new[2] / old[2] + 4
    w = math.ceil(w) if part.findtext("partID") == "22" else int(w)
    if part.findtext("partID") == "22":
        body = next((p for p in owner.find("partsList") if p.findtext("partID") == "21" and p.findtext("howGrow") == "240"), None)
        top, left = t + (b - t - h) // 2, l + (r - l - w + 1) // 2
        if body is not None:       # 2 px below the button's top; a button too small for it grows about its middle
            bt, bl, bb, br = lvheap.parse_bounds(body.findtext("bounds"))
            top = max(top, bt + 2)
            tall, wide = max(0, top + h + 1 - bb), max(0, w + 7 - (br - bl))
            left = bl + 3 if wide else left
            body.find("bounds").text = lvheap.fmt_bounds((bt, bl, bb + tall, br + wide))
            if tall or wide:       # the button's four state pictures, and the size LabVIEW notes beside them
                old_size, size = (0, 0, bb - bt, br - bl), (0, 0, bb - bt + tall, br - bl + wide)
                for state in body.iter("Bounds"):
                    if tuple(lvheap.parse_bounds(state.text)) == old_size:
                        state.text = lvheap.fmt_bounds(size)
                if owner.find("MinButSize") is not None:
                    owner.find("MinButSize").text = "(%d, %d)" % (size[3], size[2])
            ot, ol, ob, right = lvheap.parse_bounds(owner.findtext("bounds"))
            owner.find("bounds").text = lvheap.fmt_bounds(
                (ot - tall // 2, ol - wide // 2, ob + tall - tall // 2, right + wide - wide // 2))
        part.find("bounds").text = lvheap.fmt_bounds((top, left, top + h, left + w))
        return
    part.find("bounds").text = lvheap.fmt_bounds((t, l, t + h, l + w))
    others = [p for p in owner.find("partsList") if p is not part and p.findtext("bounds") is not None]
    above = t == 0 and all(lvheap.parse_bounds(p.findtext("bounds"))[0] >= b - 2 for p in others
                           if p.findtext("howGrow") in ("240", "15"))
    if above and h != b - t:
        by = h - (b - t)
        for p in others:
            move(p, by, by)
        for held in owner.findall("paneHierarchy") + owner.findall("ddo"):   # a cluster's pane, an array's element
            if held.findtext("bounds") is not None:
                move(held, by, by)
            if held.findtext("docBounds") is not None:
                t2, l2, b2, r2 = lvheap.parse_bounds(held.findtext("docBounds"))
                held.find("docBounds").text = lvheap.fmt_bounds((t2 + by, l2, b2 + by, r2))
        move(owner, -by, 0)


def set_font(owner, part, wanted, section):
    """One entry's work; the pixels the control grew."""
    rec = part.find("textRec")
    before = height(rec, section)
    font = read(rec, section)
    font.update({k: wanted[k] for k in ("name", "size", "bold", "color") + tuple(STYLES) if wanted.get(k) is not None})
    if wanted.get("align") is not None:
        put(rec, "mode", str(int(rec.findtext("mode") or 0) & ~0x30 | ALIGN[wanted["align"]]))
    if all(wanted.get(k) is None for k in ("name", "size", "bold", "color") + tuple(STYLES)):
        return 0
    index = entry(section, font)
    runs = rec.find("fr")
    if runs is not None:
        rec.remove(runs)
    runs = ET.SubElement(rec, "fr", {"elements": "1"})
    run = ET.SubElement(runs, "SL__arrayElement", {"class": "fontRun"})
    if index:
        ET.SubElement(run, "fontid").text = str(index)
    if font["color"]:
        ET.SubElement(run, "fontcolor").text = "00" + font["color"].lstrip("#").upper()
    if index == 0 and not font["color"]:
        rec.remove(runs)
    after = height(rec, section)
    if after == before:
        return 0
    if part.findtext("partID") in ("16", "82", "22"):
        resize_line(owner, part, before, after)
        return 0
    return grow_text(owner, part, after[0] + 2)


class Refusal(Exception):
    def __init__(self, kind, message):
        super().__init__(message)
        self.kind = kind


def locate(controls, entry):
    """(owner of the parts, the text part, the control's object) an entry names."""
    hits = _help.find(controls, entry["control"])
    if len(hits) != 1:
        raise Refusal("controlAmbiguous" if hits else "controlNotFound",
                      "%d controls are named '%s'. The panel has: %s." % (
                          len(hits), entry["control"], ", ".join(label for label, _ in controls)))
    part = entry.get("part") or "text"
    hit = text_part(hits[0], part)
    if hit is None:
        raise Refusal("noSuchText", "'%s' (%s) has no %s to set a font on." % (entry["control"], hits[0].get("class"), part))
    return hit[0], hit[1], hits[0]


def main(argv):
    mode = argv[1] if len(argv) > 1 and argv[1] in ("--list", "--check") else None
    main_xml, spec_file = (argv[2:] if mode else argv[1:])[:2]
    with open(spec_file, encoding="utf-8") as f:
        spec = json.load(f)
    fp_path = os.path.splitext(os.path.abspath(main_xml))[0] + "_FPHb.xml"
    main_tree, tree = ET.parse(main_xml), ET.parse(fp_path)
    section = main_tree.getroot().find("FTAB/Section")
    controls = _help.top_level(tree.getroot())
    try:
        if section is None or not fonts_of(section):
            raise Refusal("noFontTable", "The VI has no font table.")
        if mode == "--check":
            missing = []
            for row in spec["fonts"]:
                have = read(locate(controls, row)[1].find("textRec"), section)
                if have != row["after"]:
                    missing.append({"control": row["control"], "part": row["part"], "wanted": row["after"], "found": have})
            print(json.dumps({"verified": not missing, "missing": missing}))
            return 0
        if not spec.get("fonts"):
            out = []
            for label, obj in controls:
                fonts = {p: read(hit[1].find("textRec"), section) for p in PARTS if (hit := text_part(obj, p)) is not None}
                out.append({"control": label, **fonts})
            print(json.dumps({"controls": out}))
            return 0
        rows = []
        for w, (owner, part, obj) in [(w, locate(controls, w)) for w in spec["fonts"]]:
            rec = part.find("textRec")
            row = {"control": w["control"], "part": w.get("part") or "text", "before": read(rec, section)}
            grew = set_font(owner, part, w, section)
            row["after"] = read(rec, section)
            if grew:
                row["grewBy"] = grew
                if owner is not obj:      # the frame of an array or typedef instance around the grown element
                    row["containerNotResized"] = True
            rows.append(row)
    except Refusal as r:
        print("CANNOT SET (%s): %s" % (r.kind, r), file=sys.stderr)
        return 2
    if mode != "--list":
        tree.write(fp_path, encoding="utf-8", xml_declaration=True)
        main_tree.write(main_xml, encoding="utf-8", xml_declaration=True)
    print(json.dumps({"fonts": rows}))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
