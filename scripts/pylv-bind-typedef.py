"""Bind block diagram CONSTANTS wired into a subVI call to the TYPEDEF the call's terminal
carries, or a VI's own FRONT-PANEL controls to a .ctl, in an EXTRACTED bundle (pylabview readRSRC
-x), as LabVIEW's {LV.Constant} / {LV.Control} Replace from the .ctl saves it - with no LabVIEW.

    python -I pylv-bind-typedef.py <main.xml> <spec.json>

spec.json, constants (lvai_bind_typedef_constants):
           {"viPath": "<the VI's own path>", "subVi": "Sub.vi",
            "pairs": [{"terminal": "Config in", "constant": "Config in"}, ...]}
- subVi: the call's VI name, bare or qualified (a library or class member);
- each terminal's .ctl is read off the CALLEE: its pane control of that label and the TDCC link
  binding it; each constant is found by its LABEL.

spec.json, pane controls (lvai_bind_pane_typedef, docs/typedef-constants.md §3d):
           {"viPath": "...", "mode": "pane",
            "pairs": [{"terminal": "Config in", "ctlPath": "C:\\p\\Types\\Config.ctl"}, ...]}
- the holder on the panel, TDCC in LIfp (no VICC), FPEx grown per new record, the connector
  pane's type at the terminal's slot, the dots on the control's wire (a typedef meeting a plain
  type, either way); the controls keep their descriptions, which LabVIEW's Replace drops. A
  case structure's input tunnel on the wire takes the instance and its inner wires are followed;
  a Bundle By Name element is a sink like a subVI input (a class accessor, 2026-12-06).

spec.json, a class's private data fields (lvai_bind_class_fields, docs/lvclass-creation.md §10h):
           {"viPath": "<class>.lvclass\\<class>.ctl", "mode": "classFields",
            "pairs": [{"field": "Gain", "ctlPath": "C:\\p\\Gain.ctl"}, ...]}
- main.xml is the private data control, unwrapped from the .lvclass; viPath is where LabVIEW
  counts its links from (the class as a folder: ..\\..\\Gain.ctl beside the class's folder);
- each field: a holder in the cluster's zPlaneList, the cluster's heap types and the pane's
  TypeDef carrying the instance, TDCC in LIfp and VICC in LIvi (LVCC) per .ctl, its type first
  in the consolidated list; the data space and compiled code are DROPPED (DATA_SPACE), which
  LabVIEW derives on load and writes back on its next save of the class.

spec.json, the elements of a TYPEDEF's cluster (lvai_create_typedef elementTypedefsJson,
docs/typedef-disconnect.md §14a):
           {"viPath": "C:\\p\\Outer.ctl", "mode": "typedefElements", "pairs": [{"field": ..., "ctlPath": ...}]}
- main.xml is the typedef pylv-compose-ctl.py made. Bound as a class's fields are, but as LabVIEW
  2026 saves such a .ctl: TDCC in LIfp only, no VICC (LIvi's LVCC stays empty).

What LabVIEW changes, measured 2026-12-06 on LabVIEW 2026 by a diff of a caller it had saved
plain against the same caller after lvai_bind_typedef_constants (docs/typedef-constants.md §3c):

- the constant's record becomes a typedef HOLDER, exactly as the composer writes a ctl= constant
  (aixml2vi.Composer.bind_typedef_instances, read off LabVIEW's own binding on 2026-12-05): holder
  ddo class typeDef, the old label (masterPart 8010), a glyph cosm, the BODY - the old record,
  partID 8010, typed with the inner type unlabelled - and the old annex; the dco is typed with the
  TypeDef;
- TDCC in LIbd naming the .ctl and the holder's uid, after the existing records; VICC in LIvi,
  before the first VIVI, ONLY for a .ctl whose TypeDef no instance equals (Config.ctl, whose own
  cluster is labelled `Config` while the instance is `Config in`, got one; Gain.ctl, labelled as
  its instance, none);
- the coercion dot on the call's input goes (term objFlags 0x40000, the iUseDCO's dsw 1024);
- the type table: the VICC type before the callee's pane type, the holders' types at the end of
  the heap types; LabVIEW also renumbers every heap type in walk order and the replaced objects'
  uids, neither of which this script reproduces (the content is the same);
- BDEx (a big-endian count, one 4-byte entry per LIbd record) gains one zero entry per new TDCC: 1 -> 3
  for two binds. A stale count was "VI has an error of type 200" on load, with everything else
  equal to LabVIEW's file;
- InStBit13, a new Signature and RTSG Guid. Not reproduced: Field50Hash and Field78Hash.

What it REFUSES (exit 2, `CANNOT BIND (<kind>): ...`), so the server can let LabVIEW do it: a call
or a constant it cannot find or that is ambiguous, a terminal that is no typedef, a typedef owned
by a library, holding a typedef, or an array, a constant that is not of the terminal's type, a
constant already bound.

Prints one JSON object: {"bound": [{terminal, constant, typedefPath, dots}]}.
"""
import copy
import importlib.util
import json
import os
import re
import shutil
import sys
import tempfile
import xml.etree.ElementTree as ET

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "aixml-pylabview"))
import aixml2vi  # noqa: E402
import class_stamps  # noqa: E402
import lvheap  # noqa: E402
import resolve  # noqa: E402
import vi2aixml  # noqa: E402

_spec = importlib.util.spec_from_file_location("pylv_set_representation", os.path.join(HERE, "pylv-set-representation.py"))
rep = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(rep)

Refusal = rep.Refusal
TID = re.compile(r"TypeID\((\d+)\)")
# panel classes whose look the bind keeps as the composer does (a styled control is LabVIEW's)
PLAIN_CLASSES = {"stdNum", "stdClust", "stdString", "stdBool", "stdPath", "stdRing", "stdEnum"}
LINK_ATTRS = {"LinkSaveFlag": "0", "VILinkLibVersion": "1", "VILinkFieldA": "0", "VILinkField4": "1",
              "VILinkFieldB": "", "VILinkFieldC": "", "VILinkFieldD": "0", "TypedLinkFlags": "0"}


def heap_refs(root):
    """Every element of a heap whose text is a heap type reference, TypeID(n)."""
    return [e for e in root.iter() if e.text and TID.fullmatch(e.text.strip())]


def qual_of(rec):
    return [s.text or "" for s in rec.findall("LinkSaveQualName/String")]


def path_of(rec, vi_file):
    pref = rec.find("LinkSavePathRef")
    comps = [s.text or "" for s in pref.findall("String")]
    kind = int(pref.get("TpVal") or 0)
    path = vi2aixml.link_target_text((kind, comps), vi_file)
    if kind == 0 and len(comps) > 1 and len(comps[0]) == 1:
        path = comps[0] + ":\\" + "\\".join(comps[1:])
    return os.path.normpath(path)


class HeapTypes:
    """Composer.tid_trees for a Bind: the type of a heap id, the bundle's own or one just appended."""
    def __init__(self, bind):
        self.bind = bind

    def __getitem__(self, heap_tid):
        old = len(self.bind.trees) - self.bind.bundle.index_shift + 1
        return self.bind.new_heap[heap_tid - old - 1] if heap_tid > old else self.bind.bundle.heap_type_tree(heap_tid)


class Bind(rep.Edit):
    def __init__(self, main_xml, vi_file):
        super().__init__(main_xml)
        self.vi_file = vi_file
        self.bound = []
        self.binds = []            # (where, dco, ddo, inst, ctl path, .ctl TypeDef)
        self.new_heap = []         # trees appended after the heap slice, in order
        self.new_links = {"fp": 0, "bd": 0}   # TDCC records written, per link block
        self.uids = {int(e.get("uid")) for r in (self.fp, self.bd) for e in r.iter() if (e.get("uid") or "").isdigit()}
        muid = self.bundle.main.find("MUID/Section")
        self.next_uid = max(self.uids | {int(muid.get("Value")) if muid is not None else 0}) + 1

    # ---- the call and its callee
    def call(self, sub_vi):
        bdhp = self.bundle.main.find("LIbd/Section/BDHP")
        recs = [r for r in (bdhp if bdhp is not None else []) if r.tag == "IUVI"]
        want = sub_vi.lower()
        hits = [r for r in recs if ":".join(qual_of(r)).lower() == want
                or (qual_of(r) and qual_of(r)[-1].lower() == want)]
        names = sorted({":".join(qual_of(r)) for r in recs})
        if not hits:
            raise Refusal("subViNotOnDiagram", "no call of %r on the diagram (%s)" % (sub_vi, ", ".join(names) or "none"))
        if len({":".join(qual_of(r)) for r in hits}) > 1:
            raise Refusal("subViNameAmbiguous", "%r matches %s" % (sub_vi, ", ".join(sorted({":".join(qual_of(r)) for r in hits}))))
        rec = hits[0]
        nodes = [int(o.text, 16) for r in hits for o in r.findall("LinkOffsetList/Offset")]
        return path_of(rec, self.vi_file), nodes, ":".join(qual_of(rec))

    def callee_typedefs(self, callee):
        """{terminal label: .ctl path} of the callee's pane controls bound to a typedef."""
        if not os.path.isfile(callee):
            raise Refusal("calleeMissing", "the callee %s is not on disk" % callee)
        tmp = tempfile.mkdtemp(prefix="bindc_")
        try:
            b = lvheap.Bundle(lvheap.extract(callee, tmp))
            links = vi2aixml.typedef_links_by_uid(b.main, callee)
            out = {}
            for dco in b.fp.iter():
                if dco.get("class") != "fPDCO" or dco.find("ddo") is None:
                    continue
                if not int(dco.findtext("objFlags") or 0) & 0x10000:
                    continue
                ddo = dco.find("ddo")
                path = links.get(ddo.get("uid"))
                out[aixml2vi.vi_label(ddo)] = path
            return out
        finally:
            shutil.rmtree(tmp, ignore_errors=True)

    # ---- the adapter the composer's holder code runs on
    def alloc(self):
        while self.next_uid in self.uids:
            self.next_uid += 1
        self.uids.add(self.next_uid)
        return self.next_uid

    def heap_tid(self, tree):
        self.new_heap.append(copy.deepcopy(tree))
        return len(self.trees) - self.bundle.index_shift + 1 + len(self.new_heap)

    # ---- one pair
    def prepare(self, terminal, label, ctl, nodes):
        if ctl is None:
            raise Refusal("terminalNotTypedef", "the callee's %r is bound to no typedef" % terminal)
        dco = self.find_constant(label)
        ddo = dco.find("ddo")
        if ddo.get("class") == "typeDef":
            raise Refusal("alreadyBound", "%r is a typedef instance already" % label)
        tree = self.bundle.heap_type_tree(rep.tid(dco), snapshot=True)
        td, inst = self.instance(label, tree, ctl)
        term = self.parent.get(dco)
        sig = self.signal_of(term)
        sinks = [self.by_uid.get(e.get("uid")) for e in sig.find("termList")][1:] if sig is not None else []
        if not any(self.parent.get(self.parent.get(t)) is not None
                   and int(self.parent.get(self.parent.get(t)).get("uid") or -1) in nodes for t in sinks if t is not None):
            raise Refusal("constantNotWired", "%r is not wired into a call of the subVI" % label)
        self.binds.append(("bd", dco, ddo, inst, ctl, td))
        self.bound.append({"terminal": terminal, "constant": label, "typedefPath": ctl, "_sig": sig})

    def prepare_control(self, label, ctl):
        """A FRONT-PANEL control or indicator, bound as LabVIEW's {LV.Control} Replace saves it
        (lvai_bind_pane_typedef): the holder on the panel, TDCC in LIfp, the pane's type."""
        if not os.path.isfile(ctl):
            raise Refusal("ctlMissing", "no .ctl at %s" % ctl)
        fpdco = self.find_control(label)
        ddo = fpdco.find("ddo")
        if ddo.get("class") == "typeDef":
            raise Refusal("alreadyBound", "%r is a typedef instance already" % label)
        if ddo.get("class") not in PLAIN_CLASSES:
            raise Refusal("styledControl", "%r is a %s, whose look LabVIEW's Replace takes from the .ctl" % (label, ddo.get("class")))
        tree = self.bundle.heap_type_tree(rep.tid(fpdco), snapshot=True)
        td, inst = self.instance(label, tree, ctl)
        if set(rep.tid(e) for e in (fpdco, ddo) if rep.tid(e) is not None) & self.heap_tids_shared([fpdco, ddo]):
            raise Refusal("typeShared", "%r shares its heap type with another object" % label)
        conn = int(fpdco.findtext("conNum") or 0) if int(fpdco.findtext("objFlags") or 0) & 0x10000 else None
        self.binds.append(("fp", fpdco, ddo, inst, ctl, td))
        self.bound.append({"terminal": label, "typedefPath": ctl, "paneSlot": conn,
                           "_indicator": bool(int(fpdco.findtext("objFlags") or 0) & 1)})

    def prepare_field(self, label, ctl):
        """A field of a CLASS's private data control (lvai_bind_class_fields' file route): an
        element of the control's one cluster, bound as LabVIEW's {LV.Control} Replace inside the
        exported cluster saves it - the element's holder in the cluster's zPlaneList (ddoList
        keeps the uid), the cluster's types and the pane's TypeDef carrying the instance."""
        if not os.path.isfile(ctl):
            raise Refusal("ctlMissing", "no .ctl at %s" % ctl)
        dcos = [d for d in self.fp.iter() if d.get("class") == "fPDCO" and d.find("ddo") is not None]
        if len(dcos) != 1 or dcos[0].find("ddo").get("class") != "stdClust":
            raise Refusal("notPrivateData", "the control is not one cluster (%d panel objects)" % len(dcos))
        fpdco = dcos[0]
        cluster = fpdco.find("ddo")
        z = cluster.find("paneHierarchy/zPlaneList")
        hits = [e for e in (z if z is not None else []) if aixml2vi.vi_label(e) == label]
        if len(hits) != 1:
            raise Refusal("fieldNotFound" if not hits else "fieldAmbiguous",
                          "%d private data fields are labelled %r" % (len(hits), label))
        el = hits[0]
        if el.get("class") == "typeDef":
            raise Refusal("alreadyBound", "%r is a typedef instance already" % label)
        if el.get("class") not in PLAIN_CLASSES:
            raise Refusal("styledControl", "%r is a %s, whose look LabVIEW's Replace takes from the .ctl" % (label, el.get("class")))
        tree = self.bundle.heap_type_tree(rep.tid(el), snapshot=True)
        td, inst = self.instance(label, tree, ctl, nested=True)
        self.binds.append(("cf", (fpdco, cluster, z), el, inst, ctl, td))
        self.bound.append({"field": label, "typedefPath": ctl})

    def apply_fields(self, vicc=True):
        before = {int(TID.fullmatch(e.text.strip()).group(1)) for r in (self.fp, self.bd) for e in heap_refs(r)}
        holders = {}
        inner_links = {}
        for (where, (fpdco, cluster, z), el, inst, ctl, td), bound in zip(self.binds, self.bound):
            label = bound["field"]
            # the composer replaces a record inside its dco; an element has none, so it runs on a
            # stand-in whose typeDesc is dropped (its heap type is never allocated)
            outer = ET.Element("dco")
            ET.SubElement(outer, "typeDesc").text = "TypeID(0)"
            at = list(z).index(el)
            z.remove(el)
            outer.append(el)
            composer = aixml2vi.Composer.__new__(aixml2vi.Composer)
            composer.typedef_binds = [("fp", outer, el, inst, ctl.replace("\\", "\\5C"))]
            first = [True]

            def heap_tid(tree, first=first):
                if first[0]:
                    first[0] = False
                    return 0
                return self.heap_tid(tree)
            composer.heap_tid = heap_tid
            composer.alloc = self.alloc
            composer.bd = self.bd
            composer.tid_trees = HeapTypes(self)
            aixml2vi.Composer.bind_typedef_instances(composer)
            for key in composer.typedef_nested:
                path, own, uids, _ = composer.typedef_links[key]
                inner_links.setdefault(key, (path, []))[1].extend(uids)
            holder = outer.find("ddo")
            holder.tag = "SL__arrayElement"
            z.insert(at, holder)
            h = holders.setdefault(os.path.normcase(ctl), ("fp", ctl, td, [], []))
            h[3].append(int(holder.get("uid")))
            h[4].append(inst)
            seen = set()
            for owner in (fpdco, cluster):
                tree = self.trees[self.cons(rep.tid(owner))]
                if id(tree) not in seen:
                    seen.add(id(tree))
                    self.retype_element(tree, label, inst, "the cluster's type")
            seen = set()
            for block in ("CONP", "CPC2"):
                ref = self.bundle.main.find(block + "/Section/TypeDesc")
                top = self.trees.get(int(ref.get("TypeID"))) if ref is not None else None
                if top is None or id(top) in seen:
                    continue
                seen.add(id(top))
                body = next((c for c in top if c.tag == "TypeDesc" and c.get("Type") == "Cluster"), None)
                if top.get("Type") != "TypeDef" or body is None:
                    raise Refusal("paneMismatch", "%s does not carry the private data TypeDef" % block)
                self.retype_element(body, label, inst, block)
        self.drop_unused(before)
        only_nested = set()
        for key, (path, uids) in inner_links.items():
            if key in holders:              # a field's own typedef too: one link, a direct one
                holders[key][3].extend(uids)
            else:
                holders[key] = ("fp", path, aixml2vi.ctl_typedef(path)[0], uids, [])
                only_nested.add(key)
        self.write_links(holders, vicc_always=vicc, nested=only_nested)

    @staticmethod
    def retype_element(cluster, label, inst, where):
        kids = [c for c in cluster if c.tag == "TypeDesc" and c.get("Label") == label]
        if len(kids) != 1:
            raise Refusal("typeMismatch", "%s has %d elements labelled %r" % (where, len(kids), label))
        at = list(cluster).index(kids[0])
        cluster.remove(kids[0])
        cluster.insert(at, copy.deepcopy(inst))

    def instance(self, label, tree, ctl, nested=False):
        """(the .ctl's TypeDef, the instance's TypeDef: the old type labelled as before, Nested).
        `nested`: a .ctl holding typedefs of its own is bound with them, as LabVIEW binds a class's
        field (ATM Session.lvclass and Ref.lvclass, 2026-12-26); a VI's pane and constants are not
        measured and stay refused."""
        td, libs, why = aixml2vi.ctl_typedef(ctl)
        if td is None:
            raise Refusal("notTypedef", "%s: %s" % (ctl, why))
        if libs:
            raise Refusal("libraryTypedef", "%s is a member of %s: its link names the library" % (ctl, ":".join(libs)))
        inner = next((c for c in td if c.tag == "TypeDesc"), None)
        holds = inner is not None and aixml2vi.holds_typedef(inner)
        if inner is None or holds and not nested:
            raise Refusal("nestedTypedef", "%s holds a typedef of its own" % ctl)
        body_tree = tree
        if holds:
            inside = next((aixml2vi.typedef_qualified_name(e) for e in inner.iter("TypeDesc")
                           if ":" in (aixml2vi.typedef_qualified_name(e) or "")), None)
            if inside:
                raise Refusal("nestedTypedef", "%s: it holds %s: its link names the library" % (ctl, inside))
            try:
                body_tree = aixml2vi.with_typedefs_inside(tree, inner, ctl)
            except aixml2vi.NotBindable as ex:
                if str(ex) == "its type is not the terminal's":
                    raise Refusal("typeMismatch", "%r is not of the type %s defines" % (label, os.path.basename(ctl)))
                raise Refusal("nestedTypedef", "%s: %s" % (ctl, ex))
        if inner.get("Type") == "Array" or tree.get("Type") == "Array":
            raise Refusal("arrayTypedef", "%r: an array typedef is not bound in the file" % label)
        if not holds and aixml2vi._type_shape(inner) != aixml2vi._type_shape(tree):
            raise Refusal("typeMismatch", "%r is not of the type %s defines" % (label, os.path.basename(ctl)))
        inst = ET.Element("TypeDesc", {k: v for k, v in td.attrib.items() if k != "Format"})
        # Nested right after Type, as LabVIEW's own TypeDefs have it: the type table merges
        # identical types by their XML text, and with Nested last the TypeDef came out a second
        # flat type beside the callee's identical one (2026-12-06)
        body = ET.Element("TypeDesc", {"Type": tree.get("Type"), "Nested": "True"})
        for k, v in tree.attrib.items():
            if k not in ("Type", "Nested"):
                body.set(k, v)
        body.extend(copy.deepcopy(list(body_tree)))
        inst.append(body)
        for lab in td.findall("Label"):
            inst.append(copy.deepcopy(lab))
        return td, inst

    # ---- all of them
    def apply(self):
        before = {int(TID.fullmatch(e.text.strip()).group(1)) for r in (self.fp, self.bd) for e in heap_refs(r)}
        composer = aixml2vi.Composer.__new__(aixml2vi.Composer)
        composer.typedef_binds = [(where, dco, ddo, inst, ctl.replace("\\", "\\5C"))
                                  for where, dco, ddo, inst, ctl, _ in self.binds]
        composer.heap_tid = self.heap_tid
        composer.alloc = self.alloc
        composer.bd = self.bd
        aixml2vi.Composer.bind_typedef_instances(composer)
        holders = {}
        for (where, dco, ddo, inst, ctl, td), b in zip(self.binds, self.bound):
            holder = dco.find("ddo")
            h = holders.setdefault((where, os.path.normcase(ctl)), (where, ctl, td, [], []))
            h[3].append(int(holder.get("uid")))
            h[4].append(inst)
            if where == "bd":
                b["dots"] = self.clear_dots(b.pop("_sig"), inst)
            else:
                # LabVIEW's pane bind saved the holder as 36, 37 on an indicator (PaneSub,
                # 2026-12-06); the composer's 524324 was read off a VI bound otherwise
                f = holder.find("objFlags")
                f.text = str(36 | (int(f.text) & aixml2vi.FP_HIDDEN_BIT) | (int(dco.findtext("objFlags") or 0) & 1))
                b["dots"] = self.control_dots(dco, inst, b.pop("_indicator"), b["terminal"])
                self.retype_pane(b["paneSlot"], b["terminal"], inst)
        self.drop_unused(before)
        self.write_links(holders)

    def control_dots(self, fpdco, inst, indicator, label):
        """The dots on a bound control's wire: LabVIEW draws one where a typedef meets a plain
        type - Gain (Gain.ctl) into the plain DBL `Gain out` got one, Config in into Config out,
        both Config.ctl, none (2026-12-06). A SOURCE may feed indicators and subVI inputs only;
        a primitive derives its types from its inputs, which is LabVIEW's to do."""
        term = self.term_of(fpdco)
        sig = self.signal_of(term)
        if sig is None:
            return []
        terms = [self.by_uid.get(e.get("uid")) for e in sig.find("termList")]
        if any(t is None for t in terms):
            raise Refusal("untypedTerm", "a terminal on %r's wire could not be found" % label)
        dots = []
        if indicator:
            if terms[0] is term:
                raise Refusal("typePropagates", "%r is the first terminal of its wire" % label)
            src, _ = self.typed(terms[0])
            dsw = aixml2vi.call_input_dot(src, inst)
            self.set_dot(term, fpdco, dsw)
            dots.append({"terminal": label, "dot": bool(dsw)})
        else:
            if terms[0] is not term:
                raise Refusal("typePropagates", "%r is not the source of its wire" % label)
            self.judge_sinks(sig, terms, inst, dots, label)
            return dots
        self.mark_coerced(sig, terms)
        return dots

    def judge_sinks(self, sig, terms, inst, dots, label, depth=0):
        """The sinks of a wire the bound control is the source of: an indicator, a subVI input or
        a Bundle By Name element (types fixed by the callee or the cluster) get the dot a typedef
        meeting their type draws; a CASE STRUCTURE's input tunnel takes the instance as its own
        type and its wires inside are judged the same way - LabVIEW's bind of an accessor's Gain
        retyped the tunnel and dotted the element inside (2026-12-06). Anything else derives its
        types from its inputs and is LabVIEW's to do."""
        if depth > 16:
            raise Refusal("typePropagates", "%r's wire nests deeper than this script follows" % label)
        for t in terms[1:]:
            tunnel = self.case_input_tunnel(t)
            if tunnel is not None:
                tunnel.find("typeDesc").text = "TypeID(%d)" % self.heap_tid(inst)
                for e in tunnel.find("termList"):
                    inner = self.by_uid.get(e.get("uid"))
                    if inner is None or inner is t:
                        continue
                    isig = self.signal_of(inner)
                    if isig is None:
                        continue
                    iterms = [self.by_uid.get(x.get("uid")) for x in isig.find("termList")]
                    if any(x is None for x in iterms):
                        raise Refusal("untypedTerm", "a terminal on %r's wire could not be found" % label)
                    if iterms[0] is not inner:
                        raise Refusal("typePropagates", "a tunnel on %r's wire is not the source inside" % label)
                    self.judge_sinks(isig, iterms, inst, dots, label, depth + 1)
                dots.append({"sink": "caseTunnel", "uid": t.get("uid"), "dot": False})
                continue
            kind = "bundleElement" if self.bundle_element(t) else self.sink_kind(t)
            want, sdco = self.typed(t)
            dsw = aixml2vi.call_input_dot(inst, want)
            self.set_dot(t, sdco, dsw)
            dots.append({"sink": kind, "uid": t.get("uid"), "dot": bool(dsw)})
        # a wire INSIDE the case keeps its state: LabVIEW left it 1 with the element dotted
        if depth == 0:
            self.mark_coerced(sig, terms)

    def mark_coerced(self, sig, terms):
        state = sig.find("state")
        if state is not None:
            coerced = any(int(t.findtext("objFlags") or 0) & rep.DOT_FLAG for t in terms)
            s = int(state.text)
            state.text = str(s | rep.COERCED_SIGNAL if coerced else s & ~rep.COERCED_SIGNAL)

    def case_input_tunnel(self, term):
        """The selTun dco when `term` is the OUTSIDE terminal of a case structure's tunnel."""
        dco = term.find("dco")
        if dco is None or dco.get("class") != "selTun" or dco.find("typeDesc") is None:
            return None
        node = self.parent.get(self.parent.get(term))
        return dco if node is not None and node.get("class") == "select" else None

    def bundle_element(self, term):
        """True for an element input of a Bundle By Name: its type is the cluster's element."""
        dco = term.find("dco")
        node = self.parent.get(self.parent.get(term))
        return (node is not None and node.get("class") == "nMux" and dco is not None
                and dco.get("class") == "nmxDCO" and dco.find("termList") is None
                and dco.find("typeDesc") is not None)

    def typed(self, term):
        """(type, dco) of a terminal as this bind leaves it: a control bound in the same run
        carries its instance - the composer has retyped its dco to a heap type not in the table yet."""
        if term.get("class") == "fPTerm":
            uid = term.find("dco").get("uid")
            for where, dco, _, inst, _, _ in self.binds:
                if where == "fp" and dco.get("uid") == uid:
                    return inst, dco
        return self.term_type(term)

    def retype_pane(self, conn, label, inst):
        """The VI's own connector pane (CONP, CPC2) carries the TypeDef at the terminal's slot,
        its pane flags kept."""
        if conn is None:
            return
        for block in ("CONP", "CPC2"):
            ref = self.bundle.main.find(block + "/Section/TypeDesc")
            fn = self.trees.get(int(ref.get("TypeID"))) if ref is not None else None
            kids = [c for c in fn if c.tag == "TypeDesc"] if fn is not None else []
            if conn >= len(kids) or kids[conn].get("Label") != label:
                raise Refusal("paneMismatch", "%s slot %d is not %r" % (block, conn, label))
            new = copy.deepcopy(inst)
            for k, v in kids[conn].attrib.items():
                if k.startswith("ref."):
                    new.set(k, v)
            at = list(fn).index(kids[conn])
            fn.remove(kids[conn])
            fn.insert(at, new)

    def clear_dots(self, sig, inst):
        if sig is None:
            return []
        terms = [self.by_uid.get(e.get("uid")) for e in sig.find("termList")]
        dots = []
        for t in terms[1:]:
            node = self.parent.get(self.parent.get(t)) if t is not None else None
            if node is None or node.get("class") != "iUse" or t.find("dco") is None:
                continue
            want = self.bundle.heap_type_tree(rep.tid(t.find("dco")), snapshot=True)
            dsw = aixml2vi.call_input_dot(inst, want)
            self.set_dot(t, t.find("dco"), dsw)
            dots.append({"uid": t.get("uid"), "dot": bool(dsw)})
        state = sig.find("state")
        if state is not None:
            coerced = any(int(t.findtext("objFlags") or 0) & rep.DOT_FLAG for t in terms if t is not None)
            s = int(state.text)
            state.text = str(s | rep.COERCED_SIGNAL if coerced else s & ~rep.COERCED_SIGNAL)
        return dots

    def drop_unused(self, before):
        """Heap types only the replaced records used go, the rest close up - as LabVIEW's save
        leaves no type behind that nothing references."""
        shift = self.bundle.index_shift
        for i, tree in enumerate(self.new_heap):
            self.trees[len(self.trees) + 1] = tree
        refs = [e for r in (self.fp, self.bd) for e in heap_refs(r)]
        after = {int(TID.fullmatch(e.text.strip()).group(1)) for e in refs}
        # a property node's class is named by oMId, not by TypeID: moved up or dropped with the rest, the
        # VI came out eBad, "Property Node: Invalid property" (2026-12-24)
        held = {id(t) for _, t in self.class_ids}
        after |= {i - shift + 1 for i, t in self.trees.items() if id(t) in held}
        gone = sorted(before - after)
        if not gone:
            return
        heap_ids = sorted(i - shift + 1 for i in self.trees if i >= shift)
        keep = [h for h in heap_ids if h not in gone]
        renum = {old: new for new, old in enumerate(keep, 1)}
        for e in refs:
            e.text = "TypeID(%d)" % renum[int(TID.fullmatch(e.text.strip()).group(1))]
        top = {i: t for i, t in self.trees.items() if i < shift}
        for old in keep:
            top[shift + renum[old] - 1] = self.trees[shift + old - 1]
        self.trees = top

    def write_links(self, holders, vicc_always=False, nested=()):
        main = self.bundle.main
        lvin = main.find("LIvi/Section/LVIN")
        if lvin is None:
            lvin = main.find("LIvi/Section/LVCC")      # a .ctl's, the private data control's
        res = resolve.Resolver()
        vicc = []
        for key, (where, ctl, td, uids, insts) in holders.items():
            attrs = dict(LINK_ATTRS, TypedLinkFlags="2048") if key in nested else dict(LINK_ATTRS)
            hp = main.find("LIbd/Section/BDHP" if where == "bd" else "LIfp/Section/FPHP")
            if hp is None:
                raise Refusal("noLinkBlock", "the VI has no %s link block" % ("LIbd" if where == "bd" else "LIfp"))
            ref = res.ref(ctl, self.vi_file)
            qual = [l.get("Text") or "" for l in td.findall("Label")]
            old = next((r for r in hp if r.tag == "TDCC" and qual_of(r) == qual), None)
            if old is not None:
                ol = old.find("LinkOffsetList")
                offs = sorted({int(o.text, 16) for o in ol} | set(uids))
                for o in list(ol):
                    ol.remove(o)
                for u in offs:
                    ET.SubElement(ol, "Offset").text = "0x%04X" % u
            else:
                rec = ET.SubElement(hp, "TDCC", attrs)
                self.new_links[where] += 1
                self.qual_path(rec, qual, ref)
                ET.SubElement(rec, "TypeDesc", {"TypeID": "0"})
                ol = ET.SubElement(rec, "LinkOffsetList")
                for u in sorted(uids):
                    ET.SubElement(ol, "Offset").text = "0x%04X" % u
                ET.SubElement(rec, "VILSPathRef", {"Ident": "PTH0", "TpVal": "0", "ZeroFill": "True"})
            if where == "fp" and not vicc_always:
                continue        # LabVIEW's pane bind wrote no VICC (PaneSub, 2026-12-06)
            exists = lvin is not None and any(r.tag == "VICC" and qual_of(r) == qual for r in lvin)
            equal = any(aixml2vi._type_shape(i, top=False) == aixml2vi._type_shape(td, top=False) for i in insts)
            if lvin is not None and not exists and (vicc_always or not equal):
                vicc.append((qual, ref, copy.deepcopy(td), attrs))
        if vicc:
            self.insert_vicc(lvin, vicc, first=vicc_always)

    @staticmethod
    def qual_path(rec, qual, ref):
        q = ET.SubElement(rec, "LinkSaveQualName")
        for x in qual:
            ET.SubElement(q, "String").text = x
        pr = ET.SubElement(rec, "LinkSavePathRef", {"Ident": "PTH0", "TpVal": ref[0]})
        for c in ref[1]:
            ET.SubElement(pr, "String").text = c or None

    def insert_vicc(self, lvin, vicc, first=False):
        """VICC records before the first VIVI, their types before that VIVI's - every
        consolidated id from there on, and the heap slice, move up."""
        kids = list(lvin)
        first_vivi = next((r for r in kids if r.tag == "VIVI"), None)
        at_cons = int(first_vivi.find("TypeDesc").get("TypeID")) if first_vivi is not None else self.bundle.index_shift
        if first:
            at_cons = 1         # a private data control: LabVIEW put the VICC types first, before CONP's
        k = len(vicc)
        refs = [e for e in self.bundle.main.iter("TypeDesc")
                if e.get("TypeID") is not None and self.bundle.main.find("VCTP") is not None]
        vctp = self.bundle.main.find("VCTP")
        inside = set(id(e) for e in vctp.iter()) if vctp is not None else set()
        for e in refs:
            if id(e) in inside:
                continue
            t = int(e.get("TypeID"))
            if t >= at_cons and e.get("TypeID") != "0":
                e.set("TypeID", str(t + k))
        self.trees = {(i + k if i >= at_cons else i): t for i, t in self.trees.items()}
        pos = kids.index(first_vivi) if first_vivi is not None else len(kids)
        for n, (qual, ref, td, attrs) in enumerate(vicc):
            self.trees[at_cons + n] = td
            rec = ET.Element("VICC", attrs)
            self.qual_path(rec, qual, ref)
            ET.SubElement(rec, "TypeDesc", {"TypeID": str(at_cons + n)})
            lvin.insert(pos + n, rec)
        dthp = self.bundle.main.find("DTHP/Section/TypeDescSlice")
        if dthp is not None and int(dthp.get("IndexShift")) >= at_cons:
            dthp.set("IndexShift", str(int(dthp.get("IndexShift")) + k))
        self.bundle.index_shift += k

    def write_types(self):
        """The type table as the representation script rebuilds it, then the BDPW salt: the
        flat id of CPC2's type, which the VICC insertion may have moved."""
        super().write_types()
        pw = self.bundle.main.find("BDPW/Section/Password")
        cpc2 = self.bundle.main.find("CPC2/Section/TypeDesc")
        top = self.bundle.main.find("VCTP/Section/TopLevel")
        if pw is not None and pw.get("SaltSource") == "CPC2" and cpc2 is not None and top is not None:
            want = cpc2.get("TypeID")
            hit = next((t for t in top if t.get("Index") == want), None)
            if hit is not None:
                pw.set("SaltFlatTypeID", hit.get("FlatTypeID"))

    def save(self):
        shift = self.bundle.index_shift
        dthp = self.bundle.main.find("DTHP/Section/TypeDescSlice")
        if dthp is not None:
            dthp.set("Count", str(sum(1 for i in self.trees if i >= shift)))
        muid = self.bundle.main.find("MUID/Section")
        if muid is not None:
            muid.set("Value", str(max(self.uids)))
        self.grow_extra("BDEx", self.new_links["bd"])
        self.grow_extra("FPEx", self.new_links["fp"])
        super().save()

    def grow_extra(self, block, k):
        """BDEx / FPEx: a big-endian count and one 4-byte entry per record of the matching link
        block (LIbd / LIfp), every entry zero in LabVIEW's saves - BDEx 1 -> 3 for two constants
        bound (one IUVI before), FPEx 0 -> 2 for three pane controls bound to two .ctl files
        (2026-12-06), BDEx 0 -> 4 for one constant bound beside three IUVIs (2026-12-07).
        The composer writes the block EMPTY (count 0, whatever the records), which LabVIEW loads;
        a count that is neither 0 nor the record count is stale and breaks the load: "error of
        type 200" (2026-12-06), Error 74 with load error 6 "Could not load block diagram" /
        3 "Could not load front panel" (2026-12-07 - 0 grown to 1 beside three IUVIs). So the
        count is set to the block's records, as LabVIEW writes it, and never grown blindly."""
        sec = self.bundle.main.find(block + "/Section")
        if not k or sec is None or not sec.get("File"):
            return
        hp = self.bundle.main.find(("LIbd/Section/BDHP" if block == "BDEx" else "LIfp/Section/FPHP"))
        records = len([r for r in hp if isinstance(r.tag, str)]) if hp is not None else 0
        path = os.path.join(self.dir, sec.get("File"))
        with open(path, "rb") as f:
            data = f.read()
        n = int.from_bytes(data[:4], "big") if len(data) >= 4 else -1
        if n >= 0 and len(data) == 4 + 4 * n and n == records - k:
            data = records.to_bytes(4, "big") + data[4:] + b"\0" * (4 * k)
        elif n >= 0 and len(data) == 4 + 4 * n and not any(data[4:]):
            data = records.to_bytes(4, "big") + b"\0" * (4 * records)
        else:
            data = b"\0" * 4
        with open(path, "wb") as f:
            f.write(data)

# a private data control's DATA SPACE and compiled code: LabVIEW derives them on load and its next
# save writes them back (measured 2026-12-06: the bound control with these dropped loaded, its
# accessors were executable, and the class's save restored every one with the bindings kept)
DATA_SPACE = ("VICD", "TM80", "DFDS", "CCST", "LIds", "GCDI", "BNID", "NUID", "SUID", "CNST", "LPIN")


def strip_data_space(main_xml):
    tree = ET.parse(main_xml)
    root = tree.getroot()
    dropped = [b for b in DATA_SPACE if root.find(b) is not None]
    for b in dropped:
        root.remove(root.find(b))
    tree.write(main_xml, encoding="utf-8", xml_declaration=True)
    return dropped


def restamp_private_typedef(main_xml):
    """The private data TypeDef's Flag1: the type's modification time in LabVIEW seconds since 1904
    UTC (docs/lvclass-creation.md §10i). LabVIEW's bind moved it (0xE73B2179 -> 0xE73B21A0, 39 s
    after the class was made) and wrote the same value into the class's last Geneology entry, which
    the caller rewrites from this control. Returns (old, new)."""
    import datetime
    tree = ET.parse(main_xml)
    hits = [td for td in tree.getroot().findall("VCTP/Section/TypeDesc") if td.get("Type") == "TypeDef"
            and len(td.findall("Label")) >= 2
            and (td.findall("Label")[-2].get("Text") or "").lower().endswith(".lvclass")]
    if len(hits) != 1:
        raise Refusal("notPrivateData", "the control carries %d class TypeDefs" % len(hits))
    old = int(hits[0].get("Flag1") or "0", 0)
    now = int((datetime.datetime.now(datetime.timezone.utc) -
               datetime.datetime(1904, 1, 1, tzinfo=datetime.timezone.utc)).total_seconds())
    new = max(now, old + 1) & 0xFFFFFFFF
    hits[0].set("Flag1", "0x%08X" % new)
    class_stamps.stamp(tree.getroot(), os.path.dirname(os.path.abspath(main_xml)), new)
    tree.write(main_xml, encoding="utf-8", xml_declaration=True)
    return old, new


class FieldBind(Bind):
    def stamp(self):
        """LabVIEW's bind set InStBit23 on the private data control, not the VI's InStBit13."""
        ins = self.bundle.main.find("LVSR/Section/Instrument")
        kept = ins.get("InStBit13") if ins is not None else None
        super().stamp()
        if ins is not None:
            ins.set("InStBit13", kept or "0")
            ins.set("InStBit23", "1")


def main(argv):
    main_xml, spec_file = argv[1], argv[2]
    with open(spec_file, encoding="utf-8") as f:
        spec = json.load(f)
    try:
        if spec.get("mode") == "classFields":
            dropped = strip_data_space(main_xml)
            bind = FieldBind(main_xml, spec["viPath"])
            for pair in spec["pairs"]:
                bind.prepare_field(pair["field"], os.path.normpath(pair["ctlPath"]))
            bind.apply_fields()
            bind.save()
            flag1 = None
            if spec.get("restamp", False):
                before, after = restamp_private_typedef(main_xml)
                flag1 = {"before": "0x%08X" % before, "after": "0x%08X" % after}
            print(json.dumps({"bound": bind.bound, "dataSpaceDropped": dropped, "flag1": flag1}))
            return 0
        bind = Bind(main_xml, spec["viPath"])
        if spec.get("mode") == "typedefElements":
            for pair in spec["pairs"]:
                bind.prepare_field(pair["field"], os.path.normpath(pair["ctlPath"]))
            bind.apply_fields(vicc=False)
            bind.save()
            stamped = ET.parse(main_xml)        # InStBit13 and 23 both, as LabVIEW's save of a nested one
            stamped.getroot().find("LVSR/Section/Instrument").set("InStBit23", "1")
            stamped.write(main_xml, encoding="utf-8", xml_declaration=True)
            print(json.dumps({"bound": bind.bound}))
            return 0
        if spec.get("mode") == "pane":
            for pair in spec["pairs"]:
                bind.prepare_control(pair["terminal"], os.path.normpath(pair["ctlPath"]))
            bind.apply()
            bind.save()
            print(json.dumps({"bound": bind.bound}))
            return 0
        callee, nodes, name = bind.call(spec["subVi"])
        typedefs = bind.callee_typedefs(callee)
        for pair in spec["pairs"]:
            term = pair["terminal"]
            if term not in typedefs:
                raise Refusal("terminalNotFound", "%s has no pane terminal %r (%s)" % (name, term, ", ".join(sorted(typedefs))))
            bind.prepare(term, pair.get("constant") or term, typedefs[term], nodes)
        bind.apply()
        bind.save()
    except Refusal as r:
        print("CANNOT BIND (%s): %s" % (r.kind, r), file=sys.stderr)
        return 2
    except lvheap.RawTypeError as e:
        print("CANNOT BIND (typeTable): %s" % e, file=sys.stderr)
        return 2
    print(json.dumps({"subVi": name, "callee": callee, "bound": bind.bound}))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
