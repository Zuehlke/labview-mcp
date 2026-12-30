# -*- coding: utf-8 -*-
"""Cut reusable heap PARTS out of existing VIs, so a VI can later be composed with no LabVIEW.

    harvest_parts.py <parts-dir> <vi-or-main.xml> [...]

A part is one heap subtree - a front-panel control, a diagram terminal, a constant, a
primitive - with every type it references resolved into a self-contained tree, so it can be
dropped into a different VI with a different type table. The first sighting of a key wins
unless --replace is given; keys are printed so a run says what it found.

Part files are plain XML:

    <part kind="prim" key="prim/1050" source="...">
      <types><TypeDesc .../> ...</types>     one per <typeDesc>TypeID(n)</typeDesc>, in order
      <heap> ...the subtree... </heap>
    </part>
"""
import copy
import json
import os
import shutil
import sys
import tempfile
import xml.etree.ElementTree as ET

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))  # the bundle's ._pth leaves it off
import aixml2vi  # noqa: E402
import lvheap  # noqa: E402
import panel_objects  # noqa: E402


def image_ids(el):
    """Positive ImageResIDs: images EMBEDDED in the donor VI's DSIM block (negative ones are
    LabVIEW's built-in images). Measured: a waveform control without them is "Could not load
    the image" (fpinit.cpp) and a broken VI."""
    out = set()
    for e in el.iter("ImageResID"):
        try:
            v = int(e.text)
        except (TypeError, ValueError):
            continue
        if v > 0:
            out.add(v)
    return sorted(out)


MNGI_PREFIX = "MNGI:"


def dsim_images(bundle, ids):
    """{index: hex} for the embedded images a part needs, read from the donor bundle: a DSIM
    section as its bytes, an MNGI section (a PNG - where a VI saved by LabVIEW 2023 and later
    keeps them) as MNGI_PREFIX + its bytes, so the composer writes it back into an MNGI block.
    Only DSIM was read until 2026-11-13: NI-IMAQdx's session control (ImageResID 35, an MNGI
    PNG in Acquire Every Image as Raw Data.vi) came without its image and every composed VI
    holding one answered `Cannot load front panel` (1013)."""
    out = {}
    for tag, prefix in (("DSIM", ""), ("MNGI", MNGI_PREFIX)):
        blk = bundle.main.find(tag)
        if blk is None:
            continue
        for sec in blk.findall("Section"):
            i = int(sec.get("Index"))
            if i in ids and i not in out and sec.get("File"):
                with open(os.path.join(bundle.dir, sec.get("File")), "rb") as f:
                    out[i] = prefix + f.read().hex().upper()
    return out


def picc_ids(el):
    """The PICC sections a part needs: a graph's plot pictures live in the VI's PICC block, one
    binary section per picture, named by <ImageInternalsResID> (NI's AIXML-generated graph
    probe: 42 such ids, 42 sections). Without them the graph VI was broken - "without a
    BDHeap" and "good to bad after compiling" - for every graph kind."""
    out = set()
    for e in el.iter("ImageInternalsResID"):
        if (e.text or "").strip().lstrip("-").isdigit() and int(e.text) > 0:
            out.add(int(e.text))
    return sorted(out)


def picc_sections(bundle, ids):
    """{index: hex} for the PICC sections a part needs, read from the donor bundle."""
    out = {}
    blk = bundle.main.find("PICC")
    if blk is None:
        return out
    for sec in blk.findall("Section"):
        i = int(sec.get("Index"))
        if i in ids and sec.get("File"):
            with open(os.path.join(bundle.dir, sec.get("File")), "rb") as f:
                out[i] = f.read().hex().upper()
    return out


def graph_class(ddo):
    """A graph or chart is ONE ddo class, stdGraph, for every kind; the kind is the rsrcID of
    the annex in its partsList - 21703 waveform graph, 21717 waveform chart, 21716 XY graph,
    21720 intensity graph - which is also the number NI's exports write as style="graphNNNNN".
    Its parts are keyed stdGraphNNNNN so the composer can ask for the kind."""
    if ddo.get("class") != "stdGraph":
        return ddo.get("class")
    for part in (ddo.find("partsList") if ddo.find("partsList") is not None else []):
        if part.get("class") == "annex" and part.findtext("rsrcID"):
            return "stdGraph" + part.findtext("rsrcID")
    return "stdGraph"


def look_class(ddo):
    """`stdBool@21230` for a Boolean, ring, slide or knob whose annex style id is one of aixml2vi.CONTROL_LOOKS
    (issue #186), else None. The look's id is the class's annex rsrcID, as a graph's kind is."""
    if ddo is None or ddo.get("class") not in ("stdBool", "stdRing", "stdSlide", "stdKnob", "scrollbar"):
        return None
    pl = ddo.find("partsList")
    rid = next((p.findtext("rsrcID") for p in (pl if pl is not None else []) if p.get("class") == "annex"), None)
    ids = {(c, i) for c, i in aixml2vi.CONTROL_LOOKS.values()}
    if rid and rid.isdigit() and (ddo.get("class"), int(rid)) in ids:
        return "%s@%s" % (ddo.get("class"), rid)
    return None


def empty_tab(fpdco):
    """A TAB CONTROL's part without its donor's panel: one page, empty, one tab, the enum of one item - the
    composer makes it as many as the document has (panel_objects.shape_tab). (copy, its look): the annex's
    rsrcID, 3332 (53 of the 62 in NI's LabVIEW 2026 examples), 3331 or 3330."""
    fpdco = copy.deepcopy(fpdco)
    ddo = fpdco.find("ddo")
    look = next(p.findtext("rsrcID") for p in ddo.find("partsList") if p.get("class") == "annex")
    row = next(p for p in ddo.find("partsList") if p.get("class") == "tabArray")
    # of the picture tables only part 99 has one entry a page. The enum's two arrow buttons have two each, and
    # cut to one they were wrong, but LabVIEW ended on a copy with both as well (2026-12-25, panel_objects
    # .tabs_on)
    marks = next(p for p in row.find("partsList") if p.findtext("partID") == "99").find("table")
    for lst in (ddo.find("pageList"), marks, row.find("tabArrayTabInfoArray"), ddo.find("tabControlPageInfoArray")):
        for x in list(lst)[1:]:
            lst.remove(x)
        lst.set("elements", "1")
    page = ddo.find("pageList")[0]
    page.find("bounds").text = "(0, 0, 0, 0)"
    for x in list(page.find("zPlaneList")):
        page.find("zPlaneList").remove(x)
    page.find("zPlaneList").set("elements", "0")
    for caption in ddo.iter("caption"):
        caption.text = "506167652031"
    for e in ddo.iter():
        if e.tag == "buf":
            e.text = '(1)"Page 1"'
        elif e.get("class") == "label" and e.findtext("partID") == "92":
            e.find("textRec/text").text = '"Page 1"'
    if row.find("tabWidth") is not None:
        row.remove(row.find("tabWidth"))
    return fpdco, look


def variant_ids(el):
    """The STR sections a part needs: a tag control or a refnum (DAQmx terminal, VISA, NI
    System Configuration ...) keeps its I/O-name attributes - displayFilter, typeClass - in the
    VI's STR block, one section per object, named by <variantIndex>. Without it LabVIEW logs
    "GetTagVariant: variant has value of null" on every load (measured 2026-10-10: 16 events
    for 8 such objects, against 0 for LabVIEW's own VI of the same objects)."""
    out = set()
    for e in el.iter("variantIndex"):
        if (e.text or "").strip().isdigit():
            out.add(int(e.text))
    return sorted(out)


def str_sections(bundle, ids):
    """{index: section XML} for the STR sections a part needs, read from the donor bundle."""
    out = {}
    blk = bundle.main.find("STR")
    if blk is None:
        return out
    for sec in blk.findall("Section"):
        i = int(sec.get("Index"))
        if i in ids:
            out[i] = ET.tostring(sec, encoding="unicode")
    return out


def part_xml(kind, key, source, el, types, extra=None, images=None, strs=None, piccs=None):
    # provenance only, through the normaliser: harvest_templates' corpus route wrote the example's
    # absolute path into six node templates on 2026-12-10, which the shipped-parts test caught
    p = ET.Element("part", {"kind": kind, "key": key, "source": lvheap.portable_source(source)})
    # A CLEAN part comes from a VI LabVIEW generated from AIXML: default style, no captions,
    # no default data. Parts cut from NI's examples carry the example's styling and were
    # measured breaking a VI on their own (denylist.json), so the composer prefers clean ones.
    if extra:
        for k, v in extra.items():
            p.set(k, str(v))
    t = ET.SubElement(p, "types")
    for tree in types:
        t.append(tree)
    h = ET.SubElement(p, "heap")
    h.append(copy.deepcopy(el))
    if images:
        im = ET.SubElement(p, "images")
        for i, hx in sorted(images.items()):
            ET.SubElement(im, "image", {"index": str(i)}).text = hx
    if strs:
        st = ET.SubElement(p, "strs")
        for i, sx in sorted(strs.items()):
            st.append(ET.fromstring(sx))
    if piccs:
        pc = ET.SubElement(p, "piccs")
        for i, hx in sorted(piccs.items()):
            ET.SubElement(pc, "picc", {"index": str(i)}).text = hx
    return p


def resolve_types(bundle, el):
    out = []
    for e in lvheap.typeid_elements(el):
        tid = int(lvheap.TYPEID_RE.fullmatch(e.text.strip()).group(1))
        out.append(bundle.heap_type_tree(tid))
    return out


def shift_register_pair(loop):
    """One shift register as FOUR terminals in a <wrap>: right outer, left outer, right inner,
    left inner. Measured on Get ID.vi: the rSR DCO's termList names [inner, outer] and its
    lsrDCOList the matching lSR, whose rsrDCO points back; the inner terminals sit in the
    inner diagram's sRN with a bare <dco uid=..> reference, outside its zPlaneList."""
    outer = {t.find("dco").get("uid"): t for t in loop.find("termList")
             if t.find("dco") is not None and t.find("dco").get("class") in ("rSR", "lSR")}
    rsr = next((t for t in outer.values() if t.find("dco").get("class") == "rSR"), None)
    if rsr is None:
        return None
    lsr_uid = rsr.find("dco/lsrDCOList/SL__arrayElement").get("uid")
    lsr = outer.get(lsr_uid)
    inner = loop.find("diagramList/SL__arrayElement[@class='diag']/nodeList/SL__arrayElement[@class='sRN']/termList")
    ins = {t.find("dco").get("uid"): t for t in inner if t.find("dco") is not None and len(t.find("dco")) == 0}
    r_in, l_in = ins.get(rsr.find("dco").get("uid")), ins.get(lsr_uid)
    if lsr is None or r_in is None or l_in is None:
        return None
    wrap = ET.Element("wrap")
    for t in (rsr, lsr, r_in, l_in):
        wrap.append(copy.deepcopy(t))
    return wrap


def case_tunnels(case, dco_class="selTun"):
    """Each tunnel of a Case Structure as a <wrap> of [outer, inner per frame...]. A selTun
    DCO's termList names the inner terminal of every frame, in frame order, then the outer
    one (measured on Multiply Force.vi). An input tunnel's DCO has objFlags 2048, an output's
    has bit 0 set."""
    frames = case.find("diagramList")
    inner = {}
    for f in frames:
        for t in f.find("nodeList/SL__arrayElement[@class='sRN']/termList"):
            d = t.find("dco")
            if d is not None and len(d) == 0:
                inner[t.get("uid")] = t
    out = []
    for t in case.find("termList"):
        dco = t.find("dco")
        if dco is None or dco.get("class") != dco_class:
            continue
        uids = [x.get("uid") for x in dco.find("termList")]
        if len(uids) != len(frames) + 1 or uids[-1] != t.get("uid") or not all(u in inner for u in uids[:-1]):
            continue
        wrap = ET.Element("wrap")
        wrap.append(copy.deepcopy(t))
        for u in uids[:-1]:
            wrap.append(copy.deepcopy(inner[u]))
        out.append(("out" if int(dco.findtext("objFlags") or 0) & 1 else "in", wrap))
    return out


def plain_tunnels(loop, indexing=False):
    """Each PLAIN (non-indexing) tunnel of a loop as a <wrap> of [outer, inner] terminal.
    A plain input tunnel's lpTun DCO has objFlags 2048, a plain output's 2049 (bit 0 = output);
    an indexing one carries an innerLpTunDCO (its inner terminal's own DCO, typed with the
    ELEMENT) and is returned instead when indexing=True."""
    inner = loop.find("diagramList/SL__arrayElement[@class='diag']/nodeList/SL__arrayElement[@class='sRN']/termList")
    by_uid = {t.get("uid"): t for t in inner}
    out = []
    for t in loop.find("termList"):
        dco = t.find("dco")
        if dco is None or dco.get("class") != "lpTun":
            continue
        ilt = dco.find("innerLpTunDCO")
        if (ilt is not None) != indexing:
            continue
        # the inner terminal is the first entry of the tunnel DCO's termList
        uids = [x.get("uid") for x in dco.find("termList")] if dco.find("termList") is not None else []
        it = by_uid.get(uids[0]) if uids else None
        if it is None:
            continue
        wrap = ET.Element("wrap")
        wrap.append(copy.deepcopy(t))
        wrap.append(copy.deepcopy(it))
        out.append(("out" if int(dco.findtext("objFlags") or 0) & 1 else "in", wrap))
    return out


def safe(key):
    return key.replace("/", "__").replace(".", "_")


_REF_CLASS_BY_FLAGS = None


def ref_class(tree):
    """A VI Server refnum type -> its class name (LV.VI ...) from parts/refnum-classes.tsv, or
    None for any other refnum."""
    global _REF_CLASS_BY_FLAGS
    if tree is None or tree.get("Type") != "Refnum" or tree.get("RefType") != "LVObjCtl":
        return None
    if _REF_CLASS_BY_FLAGS is None:
        _REF_CLASS_BY_FLAGS = {}
        tsv = os.path.join(lvheap.own_parts(), "refnum-classes.tsv")
        for line in open(tsv, encoding="utf-8"):
            row = line.rstrip("\r\n").split("\t")
            if line.startswith("#") or row[0] == "class" or len(row) < 2:
                continue
            _REF_CLASS_BY_FLAGS.setdefault(row[1].upper(), row[0])
        # and the classes learn_node_classes.py read off NI's exports (LV.Pane, LV.SceneMesh,
        # LV.SceneGraphDisplay ...): their nodes were skipped, so the composer had no row for
        # them (the XControl sweep, 2026-10-22)
        learned = os.path.join(lvheap.own_parts(), "class-ids-learned.json")
        if os.path.exists(learned):
            for flags, cls in json.load(open(learned, encoding="utf-8")).get("classes", {}).items():
                _REF_CLASS_BY_FLAGS.setdefault(("0x%04X" % int(flags, 16)).upper(), cls)
    return _REF_CLASS_BY_FLAGS.get((tree.get("CtlFlags") or "").upper())


def meth_key(name):
    """A method name as a part-file-safe key component: anything but letters, digits, space,
    _ and - becomes %XX (method names carry dots, colons, brackets)."""
    import re
    return re.sub(r"[^A-Za-z0-9 _-]", lambda m: "%%%02X" % ord(m.group()), name)


def fields_of(tree):
    return [c for c in tree if c.tag == "TypeDesc"]


def type_xml(tree):
    return ET.tostring(lvheap.strip_label(tree), encoding="unicode")


def freed_invoke(node):
    """An IMPLICIT invoke node - linked to a front-panel object - as the explicit one LabVIEW draws of the same method:
    no ddo, no label, its two reference terminals shown (objFlags 0x800000 off, one row further down) and nodeName
    `Instr`. ExecuteJavaScript is saved both ways in NI's examples and differs in nothing else (2026-12-30)."""
    node = copy.deepcopy(node)
    for tag in ("ddo", "label"):
        for e in node.findall(tag):
            node.remove(e)
    node.find("objFlags").text = "640"
    node.find("nodeName").text = '"Instr"'
    down = -min(lvheap.parse_bounds(t.findtext("dco/termBounds"))[0] for t in node.find("termList"))
    for t in node.find("termList"):
        flags = t.find("objFlags")
        if flags is not None:
            flags.text = str(int(flags.text) & ~0x800000)
            if flags.text == "0":
                t.remove(flags)
        tb = t.find("dco/termBounds")
        top, left, bottom, right = lvheap.parse_bounds(tb.text)
        tb.text = lvheap.fmt_bounds((top + down, left, bottom + down, right))
    top, left, bottom, right = lvheap.parse_bounds(node.findtext("bounds"))
    node.find("bounds").text = lvheap.fmt_bounds((top, left, bottom + down, right))
    return node


class Harvester:
    def __init__(self, parts_dir, replace=False, clean=False, only_props=False, implicit=False):
        # --implicit: a method no VI at hand calls through a wired reference is cut from a node linked to a control
        self.implicit = implicit
        self.dir = parts_dir
        self.replace = replace
        self.clean = clean
        # --props: a corpus sweep for property and invoke nodes only, so no other part an NI
        # example happens to carry slips into the set the composer picks from
        self.only_props = only_props
        self.props_path = os.path.join(parts_dir, "vi-server-props.json")
        self.props = json.load(open(self.props_path, encoding="utf-8")) if os.path.exists(self.props_path) \
            else {"classes": {}, "props": {}, "methods": {}}
        self.props_new = 0
        os.makedirs(parts_dir, exist_ok=True)
        self.found = []
        # Wire tables by number of ends. A signal's compressedWireTable is its routing, and
        # LabVIEW repairs the GEOMETRY of a foreign table ("Wiring insanity found and fixed")
        # but not its SHAPE: a two-ended table on a three-ended signal is a broken VI, and no
        # table at all crashes LabVIEW. So the composer needs one table per end count.
        self.wt_path = os.path.join(parts_dir, "wiretables.json")
        self.wiretables = json.load(open(self.wt_path)) if os.path.exists(self.wt_path) else {}
        self.wt_new = 0
        dl = os.path.join(parts_dir, "denylist.json")
        self.deny = set(k for k in (json.load(open(dl)) if os.path.exists(dl) else {}) if not k.startswith("$"))

    def save(self, kind, key, source, el, types, extra=None):
        path = os.path.join(self.dir, safe(key) + ".xml")
        if key in self.deny or (os.path.exists(path) and not self.replace):
            return
        if self.clean:
            extra = dict(extra or {}, clean="1")
        b = getattr(self, "bundle", None)
        images = dsim_images(b, image_ids(el)) if b is not None else None
        strs = str_sections(b, variant_ids(el)) if b is not None else None
        piccs = picc_sections(b, picc_ids(el)) if b is not None else None
        root = part_xml(kind, key, source, el, types, extra, images, strs, piccs)
        fonts = panel_objects.font_styles(b, el) if b is not None else ""
        if fonts:
            root.set("fonts", fonts)
        ET.ElementTree(root).write(path, encoding="utf-8", xml_declaration=True)
        self.found.append(key)

    def array_elements(self, b, holder, where, source):
        """The element of an array object as a part of its own, arrelem/<where>/<class>, and the
        fields of a cluster element likewise: inside an array CONSTANT these are frameless
        objects with no label (objFlags 0x20000) that no standalone part can stand in for -
        measured as `Insane Array Constant {graphics}`."""
        for arr in holder.iter("ddo"):
            if arr.get("class") != "indArr":
                continue
            el = arr.find("ddo")
            if el is None:
                continue
            self.save("arrelem", "arrelem/%s/%s" % (where, el.get("class")), source, el, resolve_types(b, el))
            if el.get("class") == "stdClust":
                for f in el.find("paneHierarchy/zPlaneList"):
                    if f.get("class") == "indArr":
                        continue    # an array in there is an ordinary array (build_ddo, issue #257)
                    self.save("arrelem", "arrelem/%s/%s" % (where, f.get("class")), source, f,
                              resolve_types(b, f))

    def nested_levels(self, b, cname, plist, dco, source):
        """A multi-level item (`Label.Text`): every level is a row of its own, under the class
        that level is read on - the node's class first, then the class the previous level's
        refnum names. Each level carries its own code and data type (propItemInfo's
        dataTypeDesc): Label on a Control is 104013829 and returns a Text refnum, where the
        only Label row there was - the Constant's, 104115202 - borrowed onto a Control gave a
        VI LabVIEW called bad (the ATM build, 2026-10-11). Inner levels are read; the last
        one is read or written as the item is."""
        owner = cname
        for i, info in enumerate(plist):
            m = lvheap.TYPEID_RE.fullmatch((info.findtext("dataTypeDesc") or "").strip())
            dt = b.heap_type_tree(int(m.group(1))) if m else None
            name = (info.findtext("PropItemName") or "").strip('"')
            if dt is None or not name or owner is None:
                return
            om = lvheap.TYPEID_RE.fullmatch((info.findtext("omidTypeDesc") or "").strip())
            omid = b.heap_type_tree(int(om.group(1))) if om else None
            decl = ref_class(fields_of(omid)[0]) if omid is not None and fields_of(omid) else None
            last = i == len(plist) - 1
            access = ("r" if int(dco.findtext("objFlags") or 0) & 1 else "w") if last else "r"
            table = self.props["props"].setdefault(owner, {})
            row = table.get(name)
            if row is None:
                table[name] = row = {"code": int(info.findtext("PropItemCode") or 0), "label": dt.get("Label") or name,
                                     "type": type_xml(dt), "declaredBy": decl, "access": "", "source": source}
                self.props_new += 1
            if access not in row["access"]:
                row["access"] = "".join(sorted(row["access"] + access))
            owner = ref_class(dt) if not last else None

    def tag_props(self, b, node, cname, terms, source):
        """A Property Node on a user-defined TAG refnum - a Network Stream endpoint, an NI System
        Configuration session, a DAQmx task - as rows of the same table (issue #96, 2026-10-21).
        Three things differ from a VI Server class, all read off NI's Simple Network Streams
        example: the row is keyed by the name NI's EXPORT writes (`Available Elements for
        Reading`, learned into property-export-names.json by code) with the heap's own
        `AvallableElementsForReading` as heapName; the terminal's type (I32, labelled with the
        short name) and the propItemInfo's dataTypeDesc (U32) are different types, so the latter
        is kept as dataType; and propItemInfo carries objFlags 4096, kept as infoFlags. No part
        is cut: the composer builds the node on the VI Server template and types its reference
        with the refnum WIRED into it, which carries the stream's data type."""
        cl = self.props["classes"].setdefault(cname, {})
        if not cl:
            cl.update({"oMId": node.findtext("oMId"), "nodeName": (node.findtext("nodeName") or "").strip('"')})
            if cname.startswith(("Visa.", "GenClass.")):
                # a VISA or user-defined session node's own flags (0x10280 on a VISA Instr node,
                # Set Serial Break Event.vi) - the composer writes them as read
                cl["objFlags"] = int(node.findtext("objFlags") or 0)
            self.props_new += 1
        names = getattr(self, "_export_names", None)
        if names is None:
            p = os.path.join(aixml2vi.OWN_PARTS, "property-export-names.json")
            names = self._export_names = json.load(open(p, encoding="utf-8")).get("names", {}) if os.path.exists(p) else {}
        table = self.props["props"].setdefault(cname, {})
        for t in terms:
            dco = t.find("dco")
            if dco is None or dco.get("class") != "propItem":
                continue
            plist = dco.find("propList")
            if plist is None or len(plist) != 1:
                continue
            info = plist[0]
            heap = (info.findtext("PropItemName") or "").strip('"')
            code = int(info.findtext("PropItemCode") or 0)
            name = names.get("%s|%d" % (cname, code)) or names.get(str(code)) or heap
            dt = resolve_types(b, dco)[0]
            m = lvheap.TYPEID_RE.fullmatch((info.findtext("dataTypeDesc") or "").strip())
            data = b.heap_type_tree(int(m.group(1))) if m else None
            access = "r" if int(dco.findtext("objFlags") or 0) & 1 else "w"
            row = table.get(name)
            if row is None:
                table[name] = row = {"code": code, "label": dt.get("Label") or "", "type": type_xml(dt),
                                     "declaredBy": cname, "access": "", "source": source}
                if heap != name:
                    row["heapName"] = heap
                if data is not None and type_xml(data) != type_xml(dt):
                    row["dataType"] = type_xml(data)
                if info.findtext("objFlags"):
                    row["infoFlags"] = int(info.findtext("objFlags"))
                self.props_new += 1
            if access not in row["access"]:
                row["access"] = "".join(sorted(row["access"] + access))

    def vi_server_node(self, b, node, source):
        """A Property Node or an Invoke Node on a VI Server class. A property node is composed
        item by item, so what is kept is a TABLE: per class its oMId and nodeName, per property
        its PropItemCode (absent = 0), the short label its terminal type carries, the data type,
        the class that declares it (omidTypeDesc) and whether it was seen read or written.
        An invoke node's parameter rows are kept whole, as a part per class and method."""
        terms = list(node.find("termList"))
        ref = next((t for t in terms if t.find("dco") is not None and t.find("dco").get("class") == "hGrowCItem"
                    and int(t.find("dco").findtext("objFlags") or 0) == 0x10000), None)
        if ref is None:
            return
        rt = resolve_types(b, ref)
        kind = {"DotNet": "dotnet", "AutoRef": "ax"}.get(rt[0].get("RefType") if rt else None)
        if kind and node.find("ddo") is None:
            # a .NET or ActiveX node: its rows are the CLASS's members, typed from the .NET type
            # or the type library, not from a VI Server table - one template part per kind and
            # node class, kept with a parameter row (an invoke node) or one property row
            # (2026-12-11)
            rows = [t for t in terms if t.find("dco") is not None and t.find("dco").get("class") in ("propItem", "invokeItem")]
            if node.get("class") == "propNode" and len(rows) == 1:
                self.save("node", "node/%sPropNode" % kind, source, node, resolve_types(b, node))
            elif node.get("class") == "invokeNode" and len(rows) >= 4:
                self.save("node", "node/%sInvokeNode" % kind, source, node, resolve_types(b, node))
            return
        cname = ref_class(rt[0] if rt else None)
        if cname is None and rt and node.get("class") == "propNode":
            cname = aixml2vi.tag_class(rt[0], node.findtext("nodeName")) or aixml2vi.session_class(rt[0])
            if cname is not None and cname.startswith("IVI."):
                # an IVI session's rows are keyed by every name NI uses for a code and carry no
                # item flags, as NI's converter writes them - learn_ivi_props.py learns them
                return
            if cname is not None:
                self.tag_props(b, node, cname, terms, source)
            return
        if cname is None and rt and node.get("class") == "invokeNode":
            # a method of a TAG class - NI's XML parser, `{GenClass.XML_Node.DOMUserDefRef}` DUXGetXML
            cname = aixml2vi.tag_class(rt[0], node.findtext("nodeName")) or aixml2vi.session_class(rt[0])
            meth = (node.findtext("methName") or "").strip('"')
            if cname is not None and meth and node.find("ddo") is None:
                self.save("invoke", "invoke/%s/%s" % (cname, meth_key(meth)), source, node, resolve_types(b, node))
            return
        if cname is None:
            return
        if node.get("class") == "propNode":
            # nodeName is the PROPERTY node's caption ("VI"); an invoke node on the same class
            # carries another ("Instr"), so the class row is read off property nodes only
            cl = self.props["classes"].setdefault(cname, {})
            if not cl:
                cl.update({"oMId": node.findtext("oMId"), "nodeName": (node.findtext("nodeName") or "").strip('"')})
                self.props_new += 1
            # an IMPLICIT node (linked to a front-panel object) names that object's ddo and
            # carries a label; its reference terminals are hidden (term objFlags 0x800000)
            implicit = node.find("ddo") is not None
            self.save("node", "node/propNode/implicit" if implicit else "node/propNode", source, node,
                      resolve_types(b, node))
            table = self.props["props"].setdefault(cname, {})
            for t in terms:
                dco = t.find("dco")
                if dco is None or dco.get("class") != "propItem":
                    continue
                plist = dco.find("propList")
                if plist is None or not len(plist):
                    continue
                if len(plist) > 1:
                    self.nested_levels(b, cname, plist, dco, source)
                    continue
                info = plist[0]
                name = (info.findtext("PropItemName") or "").strip('"')
                dt = resolve_types(b, dco)[0]
                m = lvheap.TYPEID_RE.fullmatch((info.findtext("omidTypeDesc") or "").strip())
                omid = b.heap_type_tree(int(m.group(1))) if m else None
                decl = ref_class(fields_of(omid)[0]) if omid is not None and fields_of(omid) else None
                access = "r" if int(dco.findtext("objFlags") or 0) & 1 else "w"
                row = table.get(name)
                if row is None:
                    table[name] = row = {"code": int(info.findtext("PropItemCode") or 0), "label": dt.get("Label") or "",
                                         "type": type_xml(dt), "declaredBy": decl, "access": "", "source": source}
                    self.props_new += 1
                if access not in row["access"]:
                    row["access"] = "".join(sorted(row["access"] + access))
        else:
            meth = (node.findtext("methName") or "").strip('"')
            if not meth:
                return
            # an IMPLICIT invoke node (linked to a front-panel object) names that object's ddo:
            # the composer builds explicit nodes, and that dangling ddo made LabVIEW die on load
            # ("Unswizzled references remain after loading heap", 2026-10-13). Its method row is
            # still good - the code is the code - but no part is cut from it.
            if node.find("ddo") is None:
                self.save("invoke", "invoke/%s/%s" % (cname, meth_key(meth)), source, node, resolve_types(b, node))
            elif self.implicit and cname.startswith("LV."):
                freed = freed_invoke(node)
                types = resolve_types(b, freed)
                for tree in types[:2]:              # the two reference terminals
                    for c in list(tree):
                        tree.remove(c)              # the STRICT type of the control it was linked to
                self.save("invoke", "invoke/%s/%s" % (cname, meth_key(meth)), source, freed, types)
            mt = self.props["methods"].setdefault(cname, {})
            if meth not in mt:
                mt[meth] = {"code": int(node.findtext("methCode") or 0), "source": source}
                self.props_new += 1

    def harvest(self, main_xml, source):
        source = lvheap.portable_source(source)   # the parts ship: no local path in them
        b = lvheap.Bundle(main_xml)
        self.bundle = b     # save() reads the donor's embedded images (DSIM) from it
        fpdco_ind = {}
        if b.fp is not None and not self.only_props:
            for fpdco in b.fp.iter("SL__arrayElement"):
                if fpdco.get("class") != "fPDCO":
                    continue
                ddo = fpdco.find("ddo")
                flags = int(fpdco.findtext("objFlags") or 0)
                ind = "ind" if flags & 1 else "ctl"
                fpdco_ind[fpdco.get("uid")] = ind
                types = resolve_types(b, fpdco)
                if not types:
                    continue
                tk = lvheap.type_key(types[0])
                self.save("fpdco", "fpdco/%s/%s/%s" % (graph_class(ddo), ind, tk),
                          source, fpdco, types)
                if ddo is not None and ddo.get("class") == "tabControl":
                    tab, look = empty_tab(fpdco)
                    kinds = resolve_types(b, tab)
                    for t in kinds:
                        for lab in t.findall("EnumLabel")[1:]:
                            t.remove(lab)
                        if t.find("EnumLabel") is not None:
                            t.find("EnumLabel").text = "Page 1"
                    self.save("fpdco", "fpdco/tabControl@%s/ctl/%s" % (look, tk), source, tab, kinds)
                look = look_class(ddo)
                if look:
                    # a Boolean or ring of a palette LOOK the composer builds on look= (aixml2vi.
                    # CONTROL_LOOKS): filed by its style id beside the plain key, which the class's
                    # default look keeps
                    self.save("fpdco", "fpdco/%s/%s/%s" % (look, ind, tk), source, fpdco, types)
                inner = ddo.find("ddo") if ddo is not None else None
                if tk == "Refnum.LVObjCtl" and inner is not None:
                    # a CONTROL refnum control (ref{LV.String}) holds an object of the control's
                    # own class (a stdString) while its type is the plain class refnum - NI's
                    # converter's build of probes/pref2.xml - so it is also filed by its CLASS
                    # (CtlFlags): Ring and Enum both hold a stdRing, of different types
                    self.save("fpdco", "fpdco/stdRefNum/%s/%s.%s" % (ind, tk, types[0].get("CtlFlags")),
                              source, fpdco, types)
                if tk in ("Refnum.UsrDefndTag", "Refnum.UsrDefTagFlt") and lvheap.tag_refnum_class(types[0]):
                    # a user-defined TAG refnum is class-specific inside too (its tag ddo names
                    # the class's DLL, its STR section the typeClass), so one class's part cannot
                    # serve another: a DAQmx task against the nisyscfg part was `no part for a
                    # NIDAQ refnum (the harvested one is nisyscfg)` (measured 2026-10-27). Filed
                    # by its class BESIDE the generic key, exactly as Refnum.LVObjCtl is.
                    self.save("fpdco", "fpdco/%s/%s/%s.%s" % (graph_class(ddo), ind, tk, lvheap.tag_refnum_class(types[0])),
                              source, fpdco, types)
                self.array_elements(b, fpdco, "fpdco", source)
        if b.bd is None:
            return
        for e in b.bd.iter("SL__arrayElement"):
            cls = e.get("class")
            if cls in ("propNode", "invokeNode"):
                self.vi_server_node(b, e, source)
                continue
            if cls == "ctlRefConst":
                # a control reference (bound to a front-panel object: names its ddo) or This VI
                self.save("node", "node/ctlRefConst/%s" % ("control" if e.find("ddo") is not None else "thisvi"),
                          source, e, resolve_types(b, e))
                continue
            if cls == "exprNode" and not self.only_props:
                # an Expression Node: input and output bDDCO, the formula in a textNodeLabel
                self.save("node", "node/exprNode", source, e, resolve_types(b, e))
                continue
            if cls == "decimate" and not self.only_props:
                # Decimate 1D Array: its array input and one decimateDCO output per element
                self.save("node", "node/decimate", source, e, resolve_types(b, e))
                continue
            if cls == "callByRefNode" and not self.only_props:
                # Call By Reference: four own terminals (hGrowCItem) and one iUseDCO per pane slot
                # Start / Wait On Asynchronous Call are the same class, told apart by CBRSaveStyle
                # 01 / 02, each kept as its own part (2026-12-10)
                style = (e.findtext("CBRSaveStyle") or "").strip()
                key = {"01": "node/callByRefNode/start", "02": "node/callByRefNode/wait"}.get(style, "node/callByRefNode")
                self.save("node", key, source, e, resolve_types(b, e))
                continue
            if cls == "Class0193" and not self.only_props:
                # a Call MATLAB Function node: the Python Node's layout with the source file path
                # as its one named input; kept only with an argument besides the return value
                args = [t for t in e.find("termList") if t.find("dco") is not None
                        and t.find("dco").get("class") not in (None, "hGrowCItem")]
                if len(args) >= 2:
                    self.save("node", "node/matlabNode", source, e, resolve_types(b, e))
                continue
            if cls == "Class0183" and not self.only_props:
                # a Python Node: session, error, module path and function name (hGrowCItems), then
                # the return type and one argument per parameter, each a Class0184 term followed by
                # its dco-less output term (2026-12-10)
                self.save("node", "node/pythonNode", source, e, resolve_types(b, e))
                continue
            if cls == "constructorNode" and not self.only_props:
                # a .NET Constructor Node: four own terminals, then the constructor's item pair
                # and one item pair per parameter, each item naming its .NET type in a
                # dnetItemInfo - kept only with a parameter, the composer's template (2026-12-10)
                if len(e.find("termList")) > 6:
                    self.save("node", "node/constructorNode", source, e, resolve_types(b, e))
                continue
            if cls == "eventRegCallback" and not self.only_props:
                # Register Event Callback: the callback refnum pair and the error pair
                # (hGrowCItems), then one eventRegCBItem row each for the event source (labelled
                # with the EVENT's name), the callback VI's strict reference and the user
                # parameter - kept only with all three rows, the composer's template (2026-12-11)
                if len(e.find("termList")) >= 7:
                    self.save("node", "node/eventRegCallback", source, e, resolve_types(b, e))
                continue
            if cls == "scriptNode" and not self.only_props:
                # a script node (MATLAB script): a Formula Node's shape plus an error in and out
                self.save("node", "node/scriptNode", source, e, resolve_types(b, e))
                continue
            if cls == "fBox" and not self.only_props:
                # a Formula Node: one fBoxDCO per variable, the code in its formula textHair
                self.save("node", "node/fBox", source, e, resolve_types(b, e))
                continue
            if cls == "statVIRef":
                self.save("node", "node/statVIRef", source, e, resolve_types(b, e))
                continue
            if self.only_props:
                continue
            if cls == "fPTerm":
                ind = fpdco_ind.get(e.find("dco").get("uid"))
                if ind:
                    self.save("fpterm", "fpterm/%s" % ind, source, e, [])
            elif cls == "term":
                dco = e.find("dco")
                if dco is not None and dco.get("class") == "bDConstDCO" and dco.find("ddo").get("class") == "bDFixed":
                    # a palette FIXED constant (Empty String, Pi, End of Line ...): which one is
                    # the ddo's `cnst` code, absent for 0 (Carriage Return)
                    ddo = dco.find("ddo")
                    self.save("fixed", "fixed/%s" % (ddo.findtext("cnst") or "00"), source, e, resolve_types(b, e))
                elif dco is not None and dco.get("class") == "bDConstDCO":
                    ddo = dco.find("ddo")
                    types = resolve_types(b, e)
                    tk = lvheap.type_key(types[0])
                    self.save("const", "const/%s/%s" % (ddo.get("class"), tk), source, e, types)
                    if tk in ("Refnum.UsrDefndTag", "Refnum.UsrDefTagFlt") and lvheap.tag_refnum_class(types[0]):
                        # class-specific as on the pane, above - the generic const donor is a
                        # `Variable` refnum, which refused a NIDAQ one
                        self.save("const", "const/%s/%s.%s" % (ddo.get("class"), tk, lvheap.tag_refnum_class(types[0])),
                                  source, e, types)
                    self.array_elements(b, e, "const", source)
            elif cls == "signal":
                n = str(len(e.find("termList")))
                wt = e.findtext("compressedWireTable")
                if wt and (n not in self.wiretables or len(wt) < len(self.wiretables[n])):
                    self.wiretables[n] = wt
                    self.wt_new += 1
            elif cls == "iUse":
                # a subVI call node; the composer keeps the node and one terminal of each kind
                # (input, output, unused) and rebuilds the termList from the callee's own pane
                self.save("iuse", "iuse/node", source, e, resolve_types(b, e))
            elif cls == "select":
                # a Case Structure. A TWO-frame BOOLEAN one keeps its own key, so frame order and
                # selector type are known: SelectorRange start 0 is False, 1 is True. Any other
                # selector is cut as select/<kind>; the composer rebuilds its frames and ranges.
                frames = e.find("diagramList")
                sel = next((t for t in e.find("termList") if t.find("dco") is not None
                            and t.find("dco").get("class") == "caseSel"), None)
                if frames is not None and sel is not None:
                    st = resolve_types(b, sel)
                    kind = {"Boolean": "bool", "String": "string", "Cluster": "error"}.get(
                        st[0].get("Type") if st else None, "int")
                    if kind == "bool" and len(frames) != 2:
                        kind = None
                    if kind:
                        self.save("struct", "struct/select/%s" % kind, source, e, resolve_types(b, e))
                        for direction, tun in case_tunnels(e):
                            self.save("seltun", "seltun/%s/%s" % ("bool" if kind == "bool" else "n", direction),
                                      source, tun, resolve_types(b, tun))
            elif cls in ("whileLoop", "forLoop"):
                # a whole loop with its tunnels, shift registers and inner diagram; the
                # composer keeps the shell and one template of each terminal kind
                # a For Loop with a conditional terminal carries a loopTestDCO (lTst) beside its N
                # (NI's build of tests/t198_for_loop_conditional.xml) - a shell of its own
                cond = cls == "forLoop" and e.find("loopTestDCO") is not None
                self.save("struct", "struct/%s%s" % (cls, "/conditional" if cond else ""), source, e,
                          resolve_types(b, e))
                pair = shift_register_pair(e)
                if pair is not None:
                    self.save("srpair", "srpair/%s" % cls, source, pair, resolve_types(b, pair))
                for direction, tun in plain_tunnels(e):
                    self.save("tunnel", "tunnel/%s/%s" % (cls, direction), source, tun,
                              resolve_types(b, tun))
                for direction, tun in plain_tunnels(e, indexing=True):
                    self.save("tunnel", "tunnel/%s/%s-index" % (cls, direction), source, tun,
                              resolve_types(b, tun))
            elif cls in ("mux", "demux", "aIndx", "aBuild"):
                # Bundle, Unbundle, Index Array, Build Array: nodes of their own class, not prims;
                # the composer rebuilds their terminal lists from the wired types
                self.save("node", "node/%s" % cls, source, e, resolve_types(b, e))
            elif cls == "eventStruct":
                # an Event Structure: dynamic-event and timeout terminals, selTun tunnels,
                # EventNodeEvents (one EventSpec per registration), dataNodeList per frame
                self.save("struct", "struct/event", source, e, resolve_types(b, e))
                for direction, tun in case_tunnels(e):
                    self.save("seltun", "seltun/event/%s" % direction, source, tun, resolve_types(b, tun))
            elif cls == "eventDataNode":
                # the left-hand node of an event frame: an Unbundle By Name over "Event Data"
                self.save("node", "node/eventData", source, e, resolve_types(b, e))
            elif cls == "decomposeRecomposeStructure":
                # an In Place Element Structure: one diagram whose border pairs are
                # decomposeMatchNodes INSIDE it, joined by a matchPoserInterface; the
                # structure's own termList holds only the outer terminals
                self.save("struct", "struct/inplace", source, e, resolve_types(b, e))
                # and each ARRAY or CLUSTER pair on its own - Array Index / Replace Elements,
                # Unbundle / Bundle Elements: its two decompose nodes, the poser joining them and
                # the structure's outer terms that name their DCOs (the XControl sweep, 2026-10-22)
                diag = e.find("diagramList/SL__arrayElement")
                nodes = {n.get("uid"): n for n in (diag.find("nodeList") if diag is not None else [])}
                for poser in (e.find("multiSegPipeFlange2Size") if e.find("multiSegPipeFlange2Size") is not None else []):
                    if poser.get("class") not in ("arrayPoserInterface", "clusterPoserInterface", "dataValRefPoserInterface",
                                                   "Class018F",     # Map Get / Replace Value, 2026-12-10
                                                   "arraySplitPoserInterface", "Class0180", "variantPoserInterface"):
                        continue
                    halves = [nodes.get(poser.find(t).get("uid")) for t in
                              ("multiSegPipeFlange1Depth", "multiSegPipeFlange2Depth") if poser.find(t) is not None]
                    if len(halves) != 2 or None in halves:
                        continue
                    dcos = {d.get("uid") for h in halves for d in h.iter("dco")}
                    wrap = ET.Element("pair")
                    for x in halves + [poser] + [t for t in e.find("termList")
                                                 if t.find("dco") is not None and t.find("dco").get("uid") in dcos]:
                        wrap.append(copy.deepcopy(x))
                    self.save("inplacepair", "inplacepair/%s" % poser.get("class"), source, wrap, resolve_types(b, wrap))
            elif cls == "flatSequence":
                # a Flat Sequence: sequenceFrame structures side by side, each with seqTun
                # tunnels whose DCO termList is [inner, outer] - as a loop's
                self.save("struct", "struct/flatSequence", source, e, resolve_types(b, e))
                for fr in e.find("sequenceList"):
                    srn = fr.find("diagramList/SL__arrayElement/nodeList/SL__arrayElement[@class='sRN']/termList")
                    by_uid = {t.get("uid"): t for t in srn} if srn is not None else {}
                    for t in fr.find("termList"):
                        dco = t.find("dco")
                        if dco is None or dco.get("class") != "seqTun":
                            continue
                        uids = [x.get("uid") for x in dco.find("termList")]
                        inner = by_uid.get(uids[0])
                        if inner is None:
                            continue
                        wrap = ET.Element("wrap")
                        wrap.append(copy.deepcopy(t))
                        wrap.append(copy.deepcopy(inner))
                        d = "out" if int(dco.findtext("objFlags") or 0) & 1 else "in"
                        self.save("seqtun", "seqtun/%s" % d, source, wrap, resolve_types(b, wrap))
            elif cls == "sequence":
                # a STACKED Sequence: frames stacked in one diagramList (no selector), seqTun
                # tunnels shaped like a case's [inner per frame..., outer], and the sequence locals
                # in seqLocDCOList - an sLoc DCO whose termList names one terminal per frame
                # (Serial Port Break.vi, 2026-11-08)
                self.save("struct", "struct/sequence", source, e, resolve_types(b, e))
                for direction, tun in case_tunnels(e, "seqTun"):
                    self.save("stackseqtun", "stackseqtun/%s" % direction, source, tun, resolve_types(b, tun))
                inner = {}
                for f in e.find("diagramList"):
                    for t in f.find("nodeList/SL__arrayElement[@class='sRN']/termList"):
                        inner[t.get("uid")] = t
                for loc in (e.find("seqLocDCOList") if e.find("seqLocDCOList") is not None else []):
                    uids = [x.get("uid") for x in loc.find("termList")]
                    if not uids or not all(u in inner for u in uids):
                        continue
                    wrap = ET.Element("wrap")
                    wrap.append(copy.deepcopy(loc))
                    for u in uids:
                        wrap.append(copy.deepcopy(inner[u]))
                    self.save("seqlocal", "seqlocal/sloc", source, wrap, resolve_types(b, wrap))
            elif cls == "commentNode":
                # Diagram Disable (commentMode) and Conditional Disable structures
                kind = "diagram" if e.find("commentMode") is not None else "conditional"
                self.save("struct", "struct/disable/%s" % kind, source, e, resolve_types(b, e))
                for direction, tun in case_tunnels(e, "commentTun"):
                    self.save("commenttun", "commenttun/%s" % direction, source, tun, resolve_types(b, tun))
            elif cls == "gRef":
                # a Local Variable: one terminal, an input when it writes (term objFlags 0x8000)
                t = e.find("termList/SL__arrayElement")
                rw = "write" if int(t.findtext("objFlags") or 0) & 0x8000 else "read"
                # a GLOBAL variable is the same gRef plus connectorTM - the global VI's pane -
                # and an IUVI link record naming the node, as a subVI call has
                kind = "global/" if e.find("connectorTM") is not None else ""
                self.save("node", "node/gRef/%s%s" % (kind, rw), source, e, resolve_types(b, e))
            elif cls == "hiddenFBNode":
                # a Feedback Node is TWO heap nodes naming each other, saved as one <wrap>
                su = e.find("SlaveFBInputNode").get("uid") if e.find("SlaveFBInputNode") is not None else None
                slave = next((x for x in b.bd.iter("SL__arrayElement") if x.get("uid") == su
                              and x.get("class") == "slaveFBInputNode"), None)
                if slave is not None:
                    wrap = ET.Element("wrap")
                    wrap.append(copy.deepcopy(e))
                    wrap.append(copy.deepcopy(slave))
                    self.save("node", "node/feedback", source, wrap, resolve_types(b, wrap))
            elif cls == "nMux":
                # Bundle By Name and Unbundle By Name share a class; objFlags 0x10000 marks the
                # unbundling one (measured: 0x50000 against 0x40000 on an AIXML-generated pair)
                kind = "unbundle" if int(e.findtext("objFlags") or 0) & 0x10000 else "bundle"
                self.save("node", "node/nMux/%s" % kind, source, e, resolve_types(b, e))
            elif cls in aixml2vi.PRIM_CLASSES:
                rid = aixml2vi.prim_res_id(e)
                if rid is None:
                    continue
                types = resolve_types(b, e)
                self.save("prim", "prim/%s" % rid, source, e, types)


def main(argv):
    replace = "--replace" in argv
    clean = "--clean" in argv
    only_props = "--props" in argv
    implicit = "--implicit" in argv
    args = [a for a in argv if a not in ("--replace", "--clean", "--props", "--implicit")]
    parts_dir, inputs = args[0], args[1:]
    if len(inputs) == 1 and inputs[0].startswith("@"):
        inputs = [l.strip() for l in open(inputs[0][1:], encoding="utf-8") if l.strip()]   # a list file
    h = Harvester(parts_dir, replace, clean, only_props, implicit)
    tmp = tempfile.mkdtemp(prefix="harvest_")
    for i, src in enumerate(inputs):
        try:
            main_xml = src if src.lower().endswith(".xml") else \
                lvheap.extract(src, os.path.join(tmp, "b%d" % i))
            h.harvest(main_xml, src)
        except Exception as ex:  # one bad VI must not stop a sweep
            print("SKIP %s: %s" % (src, ex), file=sys.stderr)
        finally:
            shutil.rmtree(os.path.join(tmp, "b%d" % i), ignore_errors=True)
    shutil.rmtree(tmp, ignore_errors=True)
    json.dump(dict(sorted(h.wiretables.items(), key=lambda kv: int(kv[0]))),
              open(h.wt_path, "w"), indent=1)
    if h.props_new:
        json.dump(h.props, open(h.props_path, "w", encoding="utf-8", newline="\n"), indent=1, sort_keys=True,
                  ensure_ascii=False)
        print("vi-server-props.json: %d new entries" % h.props_new)
    for k in sorted(h.found):
        print(k)
    print("wire tables for %d end counts (%d improved)" % (len(h.wiretables), h.wt_new), file=sys.stderr)
    print("%d new part(s) in %s" % (len(h.found), parts_dir), file=sys.stderr)


if __name__ == "__main__":
    main(sys.argv[1:])
