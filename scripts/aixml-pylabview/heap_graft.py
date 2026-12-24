# -*- coding: utf-8 -*-
"""lvai_graft_diagram in the FILE: a generated SCAFFOLD's block diagram put into a copy of a SUPPLIED
VI whose front panel stays, with no LabVIEW, no project and no clipboard.

A VI's file holds the panel and the diagram as two heaps, and the diagram names the panel by uid in
few places only (a supplied exam panel, its scaffold and LabVIEW's own graft of the two compared,
2026-12-24):
- `fPTerm` dco            a control's terminal -> its fPDCO
- `ctlRefConst` ddo       a control reference -> the control, or an element of its cluster
- `propNode`/`invokeNode` ddo   a linked property or invoke node -> the control or the pane
- `EventSpec` ddoUID      a front-panel event -> the control, an element, or the pane
- `gRef` paramIdx         a local variable -> the control's place in the panel's ddoList
So the scaffold's diagram heap takes the place of the supplied one and these are pointed at the
supplied controls BY LABEL. The panel heap keeps every object; what LabVIEW counts there follows:
locals (termListLength, objFlags 64), references (refListLength) and linked nodes
(hGrowNodeListLength) - a wrong count ends LabVIEW on load. The type, link and font tables get what
the diagram names, the links are rewritten for the output's folder, and the supplied file's compiled
code and data space go.

The output keeps the SUPPLIED VI's save version: a scaffold of another version is exported and
composed again for it, which is also how an older LabVIEW's class links come out in its own layout.
"""
import contextlib
import hashlib
import html
import io
import os
import re
import shutil
import tempfile
import xml.etree.ElementTree as ET

import aixml2vi
import heap_edit
import heap_swap
import lvheap
import vi2aixml
from heap_edit import Refusal, copy_el

# what a source-only save of LabVIEW leaves out of a supplied file: its data space and compiled code
COMPILED = ("VICD", "TM80", "DFDS", "CCST", "LIds", "GCDI", "BNID", "NUID", "SUID", "CNST", "LPIN",
            "DLDR", "FPTD", "CPMp", "BFAL", "GCPR")
# the scaffold's blocks the graft knows: carried over, or its panel's or its own business
KNOWN = COMPILED + ("LVSR", "RTSG", "vers", "CONP", "LIvi", "BDPW", "STRG", "ICON", "icl8", "icl4", "CPC2",
                    "LIfp", "FPEx", "FPHb", "FPSE", "VPDP", "LIbd", "BDEx", "BDHb", "BDSE", "VITS", "DTHP",
                    "MUID", "HIST", "VCTP", "FTAB", "LIBN", "TITL", "DSIM", "MNGI", "PICC", "STR", "HLPP", "HLPT")
LINK_BLOCKS = ("LIvi", "LIfp", "LIbd", "LIds")
PATH_REFS = ("LinkSavePathRef", "VILSPathRef", "PathRef")
LATCH_BITS = 0x70000


class Control:
    """One front-panel object of an edit: its fPDCO, its ddo and its terminal on the diagram."""

    def __init__(self, edit, dco):
        self.dco, self.ddo, self.uid = dco, dco.find("ddo"), dco.get("uid")
        self.label = vi2aixml.label_text(self.ddo)
        self.kind = "Indicator" if int(dco.findtext("objFlags") or 0) & 1 else "Control"
        self.term = next((t for t in edit.bd.iter() if t.get("class") == "fPTerm"
                          and t.find("dco") is not None and t.find("dco").get("uid") == self.uid), None)
        self.tree = edit.reader.b.heap_type_tree(int(dco.findtext("typeDesc")[7:-1]), snapshot=True)

    def objects(self):
        """{path of labels: uid or None where two share it} of the control and its elements. A
        typedef's holder and the body in it are one path, the body under `#` as well."""
        out = {}

        def add(path, uid):
            out[path] = None if path in out else uid

        def walk(ddo, path, name=True):
            if name:
                add(path, ddo.get("uid"))
            parts = ddo.find("partsList")
            if ddo.get("class") == "typeDef" and parts is not None:
                for p in parts:
                    if p.find("typeDesc") is not None and p.find("partsList") is not None:
                        add(path + ("#",), p.get("uid"))
                        walk(p, path, False)
                        return
            inner = ddo.find("ddoList")
            for ref in (inner if inner is not None else []):
                el = next((e for e in ddo.iter() if e.get("uid") == ref.get("uid") and e.get("class")), None)
                if el is not None:
                    walk(el, path + (vi2aixml.label_text(el),))
        walk(self.ddo, ())
        return out


def controls(edit):
    return [Control(edit, e) for e in edit.fp.iter("SL__arrayElement") if e.get("class") == "fPDCO"]


def ddo_list(fp):
    return next(fp.iter("ddoList"), None)


def panes(fp):
    """The panel's own panes - not the one every cluster keeps its elements in."""
    out = []

    def walk(e):
        if e.get("class") == "pane":
            out.append(e)
        for c in e:
            if c.get("class") != "fPDCO":
                walk(c)
    walk(fp)
    return out


def rect(el):
    return lvheap.parse_bounds(el.findtext("bounds") or "(0, 0, 0, 0)")


class GraftEdit(heap_swap.SwapEdit):
    """The bundle of the OUTPUT, a copy of the supplied VI."""

    def graft(self, spec, compose_args=()):
        scratch = tempfile.mkdtemp(prefix="lvmcp_graft_")
        try:
            return self._graft(spec, list(compose_args), scratch)
        except lvheap.RawTypeError as ex:
            raise Refusal("typeNotCarried", str(ex))
        finally:
            shutil.rmtree(scratch, ignore_errors=True)

    def _graft(self, spec, compose_args, scratch):
        if self.fp is None:
            raise Refusal("noPanel", "the supplied VI's file holds no front panel")
        scaffold = spec["scaffoldViPath"]
        src = heap_swap.SwapEdit(lvheap.extract(scaffold, os.path.join(scratch, "in")), scaffold)
        recomposed = src.file_major() != self.file_major()
        if recomposed:
            src = self._recompose(scaffold, compose_args, scratch)
        src.search = [os.path.dirname(os.path.abspath(scaffold))]
        unknown = sorted({b.tag for b in src.main_raw} - set(KNOWN))
        if unknown:
            raise Refusal("blockNotMeasured", "the scaffold's file holds %s" % ", ".join(unknown))
        self.src, self.donor_bundle = src, src.reader.b
        self._next = max([0] + heap_edit.all_uids(self.fp) + heap_edit.all_uids(src.bd) + heap_edit.all_uids(src.fp))
        mine, theirs = controls(self), controls(src)
        pairs, new = self._pair(mine, theirs, spec.get("allowNewControls"))
        before_panel = self.panel_digest()
        self._emptied = bool(self._bd_link_records())

        self._retype(pairs)
        types = self.TypeAppender(self)
        fonts = self._fonts()
        fp_map = self._panel_map(pairs, new, theirs)
        if new:
            self._add_controls(new, fp_map, types, fonts)
        self._local_indices(pairs, new, theirs)
        moved = self._carry_diagram(fp_map, types, fonts)
        unused = [c for c in mine if c not in [p for p, _ in pairs]]
        self._keep_terminals(unused)
        self._carry_links(moved, fp_map, types, new)
        counted = self._count_links()
        described = self._descriptions(pairs) if spec.get("copyDescriptions", True) else []
        switched = self._switches(mine, spec.get("switchControls") or [])
        types.write()
        self._finish(spec)
        self.fp_dirty = True
        new_uids = [fp_map[c.uid] for c in new]
        return {"controls": [p.label for p, _ in pairs], "unused": [c.label for c in unused],
                "newControls": [c.label for c in new], "newUids": new_uids, "linkedObjects": counted,
                "described": described, "switched": switched, "typesAdded": types.added,
                "recomposedForVersion": self.file_major() if recomposed else None,
                "panelDigest": before_panel, "diagramDigest": self.diagram_digest()}

    # ---- the scaffold ----------------------------------------------------------------------------
    def _recompose(self, scaffold, compose_args, scratch):
        """The scaffold, exported and composed as if it were the output, in the output's version."""
        text_file = os.path.join(scratch, "scaffold.xml")
        out, err = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            vi2aixml.main([scaffold, text_file])
        self._name_classes(text_file, scaffold)
        base = "lvmcp graft donor %d" % os.getpid()
        donor_vi = os.path.join(os.path.dirname(os.path.abspath(self.vi_path)), base + ".vi")
        bdir = os.path.join(scratch, "bundle")
        args = list(compose_args) + ["--search", os.path.dirname(os.path.abspath(scaffold))]
        if "--lv-version" in args:
            i = args.index("--lv-version")
            del args[i:i + 2]
        major, parts = self.file_major(), heap_edit.parts_release(args)
        if major and parts and major > parts:
            raise Refusal("versionTooNew", "the supplied VI is LabVIEW 20%02d, the parts are 20%02d" % (major, parts))
        if major and parts and major < parts:
            args += ["--lv-version", str(major)]
        try:
            with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
                code = aixml2vi.main(args + ["--keep", bdir, text_file, donor_vi])
            if code != 0:
                raise Refusal("composerRefused", "the scaffold for LabVIEW 20%02d: %s"
                              % (major or 0, (err.getvalue() or out.getvalue()).strip()))
            for l in out.getvalue().splitlines():
                if l.startswith(aixml2vi.TYPEDEF_NOT_BOUND_REPORT):
                    raise Refusal("typedefNotBound", l)
        finally:
            if os.path.exists(donor_vi):
                os.remove(donor_vi)
        return heap_swap.SwapEdit(os.path.join(bdir, base + ".xml"), self.vi_path)

    def _name_classes(self, text_file, scaffold):
        """The export names a class by the name its link carried when the scaffold was saved. The link
        also says WHERE the class is, and that file knows its library now."""
        with open(text_file, encoding="utf-8") as f:
            text = f.read()
        main = lvheap.extract(scaffold, os.path.join(os.path.dirname(text_file), "links"))
        now = {}
        for path in ("LIvi/Section/LVIN", "LIbd/Section/BDHP", "LIfp/Section/FPHP"):
            for r in ET.parse(main).getroot().find(path) or []:
                ref = r.find("LinkSavePathRef")
                comps = [c.text or "" for c in ref.findall("String")] if ref is not None else []
                if comps and comps[-1].lower().endswith(".lvclass"):
                    f = self._resolver().linked_file(ref.get("TpVal"), comps, [scaffold])
                    if f:
                        qual = aixml2vi.Composer._file_class_qual(None, f)
                        now[comps[-1].lower()] = ":".join(qual)

        def rename(m):
            names = html.unescape(m.group(2)).split("|")
            new = [n if ":" in n else now.get(n.lower(), n) for n in names]
            return m.group(1) + html.escape("|".join(new), quote=True) + m.group(3)
        with open(text_file, "w", encoding="utf-8") as f:
            f.write(re.sub(r'(<[?]lvmcp\s+classes\s+uid="[^"]*"\s+names=")([^"]*)(")', rename, text))

    # ---- controls --------------------------------------------------------------------------------
    def _pair(self, mine, theirs, allow_new):
        for what, cs in (("the supplied panel", mine), ("the scaffold", theirs)):
            twice = sorted({c.label for c in cs if [d.label for d in cs].count(c.label) > 1})
            if twice:
                raise Refusal("labelsNotUnique", "%s has more than one %s" % (what, ", ".join(map(repr, twice))))
        by = {c.label: c for c in mine}
        pairs, new = [], []
        for c in theirs:
            if c.term is None:
                raise Refusal("terminalNotFound", "the scaffold's %r has no terminal on its diagram" % c.label)
            p = by.get(c.label)
            if p is None:
                if not allow_new:
                    raise Refusal("scaffoldControlsNotOnPanel", "%r is not on the supplied panel" % c.label)
                new.append(c)
            elif p.kind != c.kind or heap_swap._plain(p.tree) != heap_swap._plain(c.tree):
                raise Refusal("controlTypeMismatch", "%r: %s %s on the scaffold, %s %s on the supplied panel"
                              % (c.label, c.kind, heap_swap.type_text(c.tree), p.kind, heap_swap.type_text(p.tree)))
            else:
                pairs.append((p, c))
        return pairs, new

    def _retype(self, pairs):
        """A supplied control that is a TYPEDEF instance where the scaffold's is not (or the other
        way round): its wire carries the supplied type, as LabVIEW's own graft re-types it."""
        s = self.src
        before = {c.term.get("uid"): c.tree for _, c in pairs}
        trees = {c.term.get("uid"): p.tree for p, c in pairs}
        changed = [c for p, c in pairs if not heap_swap.same_type(p.tree, c.tree)]
        self._new_types = {}
        if not changed:
            return
        changed_uids = {u for c in changed for u in c.objects().values()} | {c.uid for c in changed}
        for el in s.bd.iter():
            refs = [x.get("uid") for x in el if x.tag in ("ddo", "dco") and len(x) == 0 and x.get("class") is None]
            if el.get("class") != "fPTerm" and changed_uids & set(refs) or \
                    el.tag == "ddoUID" and (el.text or "").strip() in changed_uids:
                raise Refusal("typePropagates", "%s: on the supplied panel bound to a typedef the scaffold's control "
                              "does not name, and an event or a reference reads it. Name that typedef in the "
                              "scaffold (ctl=\"<path of the .ctl>\" on the control), regenerate it and graft again"
                              % ", ".join(repr(c.label) for c in changed))
        for g in s.bd.iter("SL__arrayElement"):
            f = s._local_target(g) if g.get("class") == "gRef" else None
            if f is not None and f.get("uid") in {c.uid for c in changed}:
                raise Refusal("typePropagates", "a local variable of a control the supplied panel binds to a typedef "
                              "the scaffold's control does not name: name it there (ctl=\"<path of the .ctl>\") and "
                              "graft again")
        before = {u: t for u, t in before.items() if u in {c.term.get("uid") for c in changed}}
        trees = {u: trees[u] for u in before}
        self._new_types = s._propagate(before, trees)
        for uid, dsw in s._fit(before, trees, set()).items():
            heap_swap.set_dot(s.defs[uid], dsw)

    def _panel_map(self, pairs, new, theirs):
        """{uid of an object of the scaffold's panel: the output's uid} - for what the diagram may
        name; one that has no counterpart maps to None and is refused only when it is named."""
        out = {}
        for p, c in pairs:
            out[c.uid] = p.uid
            here = p.objects()
            for path, uid in c.objects().items():
                if uid is not None:
                    out[uid] = here.get(path) or (here.get(path[:-1]) if path[-1:] == ("#",) else None)
        for c in new:
            for u in heap_edit.all_uids(c.dco):
                out[str(u)] = str(self._alloc())
        a, b = panes(self.fp), panes(self.src.fp)
        if len(a) == 1 and len(b) == 1:
            out[b[0].get("uid")] = a[0].get("uid")
        return out

    def _add_controls(self, new, fp_map, types, fonts):
        """The scaffold's controls the panel lacks, below everything the supplied panel shows."""
        pane, lst = panes(self.fp), ddo_list(self.fp)
        if len(pane) != 1 or pane[0].find("zPlaneList") is None or lst is None:
            raise Refusal("panelLayoutNotMeasured", "a new control on a panel with splitters")
        z = pane[0].find("zPlaneList")
        boxes = [rect(e.find("ddo") if e.find("ddo") is not None else e) for e in z]
        doc = pane[0].find("docBounds")
        area = lvheap.parse_bounds(doc.text) if doc is not None else [0, 0, 0, 0]
        top = max([area[2]] + [b[2] for b in boxes]) + 20
        left = min([b[1] for b in boxes] or [area[1] + 10])
        for c in new:
            el = copy_el(c.dco)
            for e in el.iter():
                if e.get("uid") is not None:
                    if e.get("uid") not in fp_map:
                        raise Refusal("referenceNotMapped", "%r names panel object %s" % (c.label, e.get("uid")))
                    e.set("uid", fp_map[e.get("uid")])
                if e.tag == "ImageResID" and int(e.text or 0) > 0:
                    raise Refusal("imageNotCarried", "%r carries a picture of its own" % c.label)
            self._carry_types(el, types)
            self._carry_fonts(el, fonts)
            el.attrib.pop("index", None)
            num = el.find("conNum")         # the pane is the supplied VI's: no slot for a new one
            if num is None:
                num = ET.Element("conNum")
                el.insert(list(el).index(el.find("ddo")) + 1, num)
            num.text = "-1"
            b = rect(el.find("ddo"))
            h, w = b[2] - b[0], b[3] - b[1]
            el.find("ddo/bounds").text = lvheap.fmt_bounds((top, left, top + h, left + w))
            z.append(el)
            ET.SubElement(lst, "SL__arrayElement", {"uid": el.get("uid")})
            if doc is not None:
                area = [area[0], area[1], max(area[2], top + h), max(area[3], left + w)]
                doc.text = lvheap.fmt_bounds(area)
            top += h + 10
        heap_edit._set_count(z)
        heap_edit._set_count(lst)
        self._links_of_new = {fp_map[str(u)] for c in new for u in heap_edit.all_uids(c.dco)}

    def _local_indices(self, pairs, new, theirs):
        """A local variable names its control by the place in the panel's ddoList."""
        here = [e.get("uid") for e in ddo_list(self.fp)] if ddo_list(self.fp) is not None else []
        there = [e.get("uid") for e in ddo_list(self.src.fp)] if ddo_list(self.src.fp) is not None else []
        to = {c.uid: p.uid for p, c in pairs}
        last = len(here) - len(new)
        to.update({c.uid: here[last + i] for i, c in enumerate(new)})
        for g in list(self.src.bd.iter("SL__arrayElement")):
            if g.get("class") != "gRef" or g.find("connectorTM") is not None:
                continue
            dco = g.find("termList/SL__arrayElement/dco")
            f = self.src._local_target(g)
            if f is None or to.get(f.get("uid")) not in here:
                raise Refusal("referenceNotMapped", "a local variable of a control that is not top level")
            i, at = here.index(to[f.get("uid")]), dco.find("paramIdx")
            if at is None:
                if there.index(f.get("uid")) == i:
                    continue
                other = next((d.find("paramIdx") for d in self.src.bd.iter("dco") if d.find("paramIdx") is not None), None)
                if other is None:
                    raise Refusal("referenceNotMapped", "a local variable that names its control by default")
                at = ET.Element("paramIdx")
                td = dco.find("typeDesc")
                dco.insert(list(dco).index(td) if td is not None else len(dco), at)
            at.text = str(i)

    # ---- the diagram -----------------------------------------------------------------------------
    def _carry_types(self, el, types):
        done = self.__dict__.setdefault("_type_ids", {})
        for e in el.iter():
            m = lvheap.TYPEID_RE.fullmatch((e.text or "").strip())
            if m:
                i = int(m.group(1))
                if i not in done:
                    done[i] = types.heap_id(self.donor_bundle.heap_type_tree(i, snapshot=True))
                e.text = "TypeID(%d)" % done[i]
            elif e.tag == "oMId" and int(e.text or "0", 16):
                # a property or invoke node's class: the CONSOLIDATED index, in hex (aixml2vi._om_id).
                # Left as the scaffold's it named another type here: "Invalid property" (2026-12-24)
                c = int(e.text, 16)
                if -c not in done:
                    flat = self.donor_bundle.flat_of_consolidated(c)
                    done[-c] = types.consolidated(types.heap_id(self.donor_bundle.tree(flat, True)))
                if done[-c] > 0x7FFF:
                    raise Refusal("typeNotCarried", "class index %d is not encodable" % done[-c])
                e.text = "%04X" % done[-c]

    def _fonts(self):
        """{fontid of the scaffold: fontid here}. A fontid counts from the first NAMED font, past the
        section's Prop3 leading ones; a font this file lacks is added."""
        a, b = self.main_raw.find("FTAB/Section"), self.src.main_raw.find("FTAB/Section")
        if a is None or b is None:
            return {}
        key = lambda f: (f.findtext("Name"), f.get("Prop2"), f.get("Prop3"), f.get("Prop4"))
        la, lb = int(a.get("Prop3") or 0), int(b.get("Prop3") or 0)
        here, out = [f for f in a if f.tag == "Font"][la:], {}
        used = {(e.text or "").strip() for h in (self.src.bd, self.src.fp) for e in h.iter("fontid")}
        for i, f in enumerate([f for f in b if f.tag == "Font"][lb:]):
            if str(i) not in used:
                continue
            at = next((k for k, g in enumerate(here) if key(g) == key(f)), None)
            if at is None:
                new = copy_el(f)
                a.append(new)
                here.append(new)
                at = len(here) - 1
            out[str(i)] = str(at)
        return out

    @staticmethod
    def _carry_fonts(el, fonts):
        for e in el.iter("fontid"):
            e.text = fonts.get((e.text or "").strip(), e.text)

    def _carry_diagram(self, fp_map, types, fonts):
        """The scaffold's diagram heap in place of this one. -> {old uid: uid here}."""
        s = self.src
        for uid, tree in self._new_types.items():
            s.defs[uid].find("typeDesc").text = "NEW(%s)" % uid
        root = copy_el(s.bd)
        self._carry_types(root, types)
        for uid, tree in self._new_types.items():
            for e in root.iter("typeDesc"):
                if e.text == "NEW(%s)" % uid:
                    e.text = "TypeID(%d)" % types.heap_id(lvheap.strip_label(copy_el(tree)))
        self._carry_fonts(root, fonts)
        for e in root.iter("ImageResID"):
            if int(e.text or 0) > 0:
                raise Refusal("imageNotCarried", "the scaffold's diagram carries a picture of its own")
        own = {e.get("uid") for e in root.iter() if e.get("uid") is not None and (e.get("class") or len(e))}
        panel = {str(u) for u in heap_edit.all_uids(s.fp)}
        taken = {str(u) for u in heap_edit.all_uids(self.fp)}
        moved = {u: str(self._alloc()) if u in taken else u for u in own}

        def to(u, what):
            if u in own:
                return moved[u]
            if u in panel:
                if fp_map.get(u) is None:
                    raise Refusal("referenceNotMapped", "%s names the scaffold's panel object %s, which has no "
                                  "counterpart on the supplied panel" % (what, u))
                return fp_map[u]
            return u
        # an event names the control IN a typedef's holder; a scaffold composed before 2026-12-24 names
        # the holder, and its Value Change never fired
        bodies = {}
        for h in self.fp.iter():
            if h.get("class") == "typeDef":
                body = next((p for p in h.findall("partsList/SL__arrayElement") if p.findtext("partID") == "8010"), None)
                if body is not None:
                    bodies[h.get("uid")] = body.get("uid")
        for e in root.iter():
            if e.get("uid") is not None:
                e.set("uid", to(e.get("uid"), e.tag))
            elif e.tag in ("ddoUID", "ThralledTunnelUID") and (e.text or "").strip() not in ("", "0"):
                e.text = to(e.text.strip(), e.tag)
                if e.tag == "ddoUID":
                    e.text = bodies.get(e.text, e.text)
        # the supplied diagram, for the terminals nothing in the scaffold names
        self._old_bd = self.bd
        self.bd_tree = ET.ElementTree(root)
        self.bd = root
        self._index()
        return moved

    def _keep_terminals(self, unused):
        """The terminal of a supplied control the scaffold leaves out: on the top level, below."""
        if not unused:
            return
        diag = self.bd.find("root")
        srn = next((n for n in diag.find("nodeList") if n.get("class") == "sRN"), None)
        z = diag.find("zPlaneList")
        if srn is None or srn.find("termList") is None or z is None:
            raise Refusal("diagramLayoutNotMeasured", "the scaffold's top level diagram has no terminal list")
        boxes = [rect(e) for e in (self.defs.get(x.get("uid")) for x in z) if e is not None and e.find("bounds") is not None]
        top = max([b[2] for b in boxes] or [0]) + 60
        left = min([b[1] for b in boxes] or [40])
        for c in unused:
            if c.term is None:
                continue
            el = copy_el(c.term)
            for e in el.iter():
                if e.get("uid") is not None and e.tag != "dco":
                    e.set("uid", str(self._alloc()))
            b = rect(el)
            el.find("bounds").text = lvheap.fmt_bounds((top, left, top + b[2] - b[0], left + b[3] - b[1]))
            left += max(b[3] - b[1], 90) + 40
            srn.find("termList").append(el)
            ET.SubElement(z, "SL__arrayElement", {"uid": el.get("uid")})
        heap_edit._set_count(srn.find("termList"))
        heap_edit._set_count(z)
        self._index()

    # ---- links -----------------------------------------------------------------------------------
    def _move_panel_links(self, panel):
        """The supplied VI's own links, as the OUTPUT's folder sees them: a plain copy into another
        folder loses its typedefs (measured 2026-12-24, "Missing typedef Mode.ctl"). A file that is
        not there for the supplied VI either stays as it is written."""
        if not panel or heap_swap.same_file(os.path.dirname(panel), os.path.dirname(os.path.abspath(self.vi_path))):
            return
        for block in LINK_BLOCKS:
            for section in self.main_raw.iter(block):
                self._relink(section, panel, strict=False)

    def _relink(self, rec, base=None, strict=True):
        """A record's relative paths, as the output's folder sees them."""
        base = base or self.src.vi_path
        for tag in PATH_REFS:
            for ref in rec.iter(tag):
                comps = ref.findall("String")
                if ref.get("TpVal") != "1" or not comps:
                    continue
                path = self._resolver().linked_file("1", [c.text or "" for c in comps], [base])
                if path is None:
                    if not strict or heap_swap.same_file(os.path.dirname(base), os.path.dirname(self.vi_path)):
                        continue
                    raise Refusal("linkNotResolved", "%s: no file at %s, seen from the scaffold"
                                  % (self._qual(rec), "\\".join(c.text or ".." for c in comps)))
                if strict and heap_swap.same_file(path, self.spec_scaffold):
                    raise Refusal("linkNotResolved", "the scaffold's diagram names the scaffold itself")
                tp, parts = self._resolver().ref(path, self.vi_path)
                ref.set("TpVal", str(tp))
                for c in comps:
                    ref.remove(c)
                for p in parts:
                    ET.SubElement(ref, "String").text = p

    def _carry_links(self, moved, fp_map, types, new):
        s = self.src
        for td in [td for t in ("LIvi", "LIbd", "LIfp") for td in s.main_raw.iter(t)]:
            for x in td.iter("TypeDesc"):
                if (x.get("TypeID") or "0") not in ("0", ""):
                    tree = self.donor_bundle.tree(self.donor_bundle.flat_of_consolidated(int(x.get("TypeID"))), True)
                    x.set("TypeID", str(types.consolidated(types.heap_id(tree))))
        there = lambda path: list(s.main_raw.find(path)) if s.main_raw.find(path) is not None else []
        lvin, bdhp, fphp = there("LIvi/Section/LVIN"), there("LIbd/Section/BDHP"), there("LIfp/Section/FPHP")
        # a record that says where in LIvi its callee stands
        counted = [(r, lvin[heap_swap.content_of(r)]) for r in lvin + bdhp
                   if r.tag in ("VIPI", "DyOM", "PNOM") and self._counts_in_livi(r, lvin)]
        # what the supplied diagram linked goes with it; the panel's own links stay
        mine_vi, mine_bd = self.main_raw.find("LIvi/Section/LVIN"), self.main_raw.find("LIbd/Section/BDHP")
        panel_names = {self._qual(r) for r in (self.main_raw.find("LIfp/Section/FPHP") or [])}
        for r in list(mine_bd) if mine_bd is not None else []:
            mine_bd.remove(r)
        for r in list(mine_vi) if mine_vi is not None and self._emptied else []:
            if self._qual(r) not in panel_names:
                mine_vi.remove(r)
        have = {(r.tag, self._qual(r), heap_swap.path_of(r)): r for r in (mine_vi if mine_vi is not None else [])}
        place = {}
        for r in lvin:
            self._relink(r)
            key = (r.tag, self._qual(r), heap_swap.path_of(r))
            if key not in have:
                self.append_link("LIvi", "LVIN", r)
                have[key] = r
            place[id(r)] = have[key]
        for r in bdhp:
            self._relink(r)
            for o in heap_edit._offsets(r):
                o.text = "0x%04X" % int(moved[str(heap_edit._hex(o.text))])
            self.append_link("LIbd", "BDHP", r)
        wanted = getattr(self, "_links_of_new", set())
        for r in fphp if new else []:
            keep = 0
            for lst in heap_edit._offset_lists(r):
                for o in list(lst):
                    u = fp_map.get(str(heap_edit._hex(o.text)))
                    if u in wanted:
                        o.text, keep = "0x%04X" % int(u), keep + 1
                    else:
                        lst.remove(o)
                heap_edit._set_count(lst)
            if keep:
                self._relink(r)
                self.append_link("LIfp", "FPHP", r)
        order = list(self.main_raw.find("LIvi/Section/LVIN") or [])
        for r, target in counted:
            at = next(i for i, x in enumerate(order) if x is place[id(target)])
            r.find("APILinkContent").text = aixml2vi.Composer._lit(at.to_bytes(2, "big"))

    def _counts_in_livi(self, rec, lvin):
        n = heap_swap.content_of(rec)
        if n is None or n >= len(lvin):
            return False
        if rec.tag == "VIPI":
            return n > 0 and lvin[n] is rec
        # the older layout has no VIPI, and a DyOM's number is its place among the DyOMs
        return (lvin[n].tag, self._qual(lvin[n])) == ("VIPI", self._qual(rec)) or \
            rec.tag == "PNOM" and lvin[n].tag == "VIVI"

    # ---- what the panel counts -------------------------------------------------------------------
    def _count_links(self):
        counted = {}
        for uid, (n, said, bit) in self.local_counts().items():
            f = next(e for e in self.fp.iter("SL__arrayElement") if e.get("class") == "fPDCO" and e.get("uid") == uid)
            if n == said and bit == (n > 0):
                continue
            tl = f.find("termListLength")
            if tl is None:
                raise Refusal("panelLinkUnknown", "control %s counts no terminals" % uid)
            tl.text = str(1 + n)
            fl = f.find("objFlags")
            v = int(fl.text or 0) if fl is not None else 0
            v = v | 64 if n else v & ~64
            if fl is None and v:
                fl = ET.Element("objFlags")
                f.insert(0, fl)
            if v:
                fl.text = str(v)
            elif fl is not None:
                f.remove(fl)
            counted[uid] = {"locals": n}
        for field in heap_edit.PANEL_COUNTS:
            for uid, (n, said) in self.panel_link_counts(field).items():
                if n == said:
                    continue
                el = next((e for e in self.fp.iter() if e.get("uid") == uid and e.find("partsList") is not None), None)
                annex = next((a for a in (el.find("partsList") if el is not None else []) if a.get("class") == "annex"), None)
                if annex is None:
                    if field == "refListLength":
                        continue            # kept without a count: LabVIEW loads such a VI (heap_edit._unlink_panel)
                    raise Refusal("panelLinkUnknown", "panel object %s has nowhere to count a linked node" % uid)
                h = annex.find(field)
                if h is None:
                    h = ET.Element(field)
                    after = [t for t in ("partID", "refListLength") if annex.find(t) is not None]
                    if field == "refListLength":
                        after = after[:1]
                    annex.insert(list(annex).index(annex.find(after[-1])) + 1 if after else 0, h)
                h.text = str(n)
                counted.setdefault(uid, {})[field] = n
        return counted

    # ---- the panel's own settings ----------------------------------------------------------------
    def _descriptions(self, pairs):
        out = []
        for p, c in pairs:
            text, tip = lvheap.read_help(c.ddo)
            old = lvheap.read_help(p.ddo)
            text, tip = text if text.strip() else None, tip if tip.strip() else None
            if (text or old[0]) == old[0] and (tip or old[1]) == old[1]:
                continue
            lvheap.set_help(p.ddo, text, tip, self._alloc)
            out.append(p.label)
        return out

    def _switches(self, mine, labels):
        out = []
        for label in labels:
            c = next((c for c in mine if c.label == label), None)
            ddo = c.ddo if c is not None else None
            if ddo is not None and ddo.get("class") == "typeDef":
                ddo = next((p for p in ddo.find("partsList") if p.get("class") == "stdBool"), None)
            if ddo is None or ddo.get("class") != "stdBool" or c.kind != "Control":
                raise Refusal("switchActionNotABooleanControl", "%r" % label)
            f = ddo.find("objFlags")
            if f is not None:
                f.text = str(int(f.text or 0) & ~LATCH_BITS)
            out.append(label)
        return out

    def _finish(self, spec):
        for tag in COMPILED:
            b = self.main_raw.find(tag)
            if b is not None:
                self.main_raw.remove(b)
        ex = self.main_raw.find("LVSR/Section/Execution2")
        if ex is not None:
            ex.set("SourceOnly", "1")
            if not spec.get("keepAutomaticErrorHandling"):
                ex.set("DefaultErrorHandling", "0")
        for tag in ("BDEx", "FPEx") if getattr(self, "_links_of_new", None) else ("BDEx",):
            sec = self.main_raw.find(tag + "/Section")
            if sec is not None and sec.get("File"):     # the composer's empty form
                heap_edit._write(os.path.join(self.dir, sec.get("File")), b"\0" * 4)
        for tag in ("BDSE",):
            a, b = self.main_raw.find(tag + "/Section"), self.src.main_raw.find(tag + "/Section")
            if a is not None and b is not None and b.get("Value"):
                a.set("Value", b.get("Value"))
        m = self.main_raw.find("MUID/Section")
        if m is not None:
            m.set("Value", str(max([int(m.get("Value") or 0)] + heap_edit.all_uids(self.fp) + heap_edit.all_uids(self.bd))))
        self.stamp()

    # ---- the verdict -----------------------------------------------------------------------------
    def panel_digest(self, without=()):
        """The panel heap without what the graft is meant to change: the counts, a description, a
        boolean's mechanical action, and the new controls `without`."""
        root = copy_el(self.fp)
        for p in list(root.iter()):
            for e in list(p):
                if e.get("uid") in without or e.tag in ("termListLength", "refListLength", "hGrowNodeListLength",
                                                          "description", "docBounds"):
                    p.remove(e)
        rows = []
        for e in root.iter():
            text = (e.text or "").strip().replace("[NULL]", '""')
            if e.tag == "objFlags":
                text = str(int(text or 0) & ~(64 | LATCH_BITS))
                if text == "0":
                    continue
            rows.append("%s|%s|%s" % (e.tag, ",".join("%s=%s" % kv for kv in sorted(e.attrib.items())
                                                            if kv[0] != "elements"), text))
        return hashlib.sha256("\n".join(rows).encode("utf-8")).hexdigest()

    def diagram_digest(self):
        # an empty text reads back as [NULL]
        rows = ["%s|%s|%s" % (e.tag, ",".join("%s=%s" % kv for kv in sorted(e.attrib.items())),
                              (e.text or "").strip().replace("[NULL]", '""')) for e in self.bd.iter()]
        return hashlib.sha256("\n".join(rows).encode("utf-8")).hexdigest()

    def check_graft(self, result):
        """What the REBUILT file holds, against what the edit answered."""
        missing = []
        if self.panel_digest(set(result["newUids"])) != result["panelDigest"]:
            missing.append("the front panel is not the supplied one")
        if self.diagram_digest() != result["diagramDigest"]:
            missing.append("the diagram is not the scaffold's")
        labels = {c.label: c for c in controls(self)}
        for l in result["controls"] + result["unused"] + result["newControls"]:
            if l not in labels:
                missing.append("no control %r" % l)
            elif labels[l].term is None:
                missing.append("control %r has no terminal" % l)
        for uid, (n, said, bit) in self.local_counts().items():
            if n != said or bit != (n > 0):
                missing.append("control %s counts %d local variables, the diagram holds %d" % (uid, said, n))
        for field in heap_edit.PANEL_COUNTS:
            for uid, (n, said) in self.panel_link_counts(field).items():
                if said is not None and n != said:
                    missing.append("panel object %s: %s is %d, the diagram holds %d" % (uid, field, said, n))
        return {"verified": not missing, "missing": missing}
