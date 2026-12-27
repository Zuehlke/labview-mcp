# -*- coding: utf-8 -*-
"""lvai_swap_subvis in the FILE: subVI nodes repointed and constants replaced on a VI's diagram, in
place - what LabVIEW's {LV.SubVI} and {LV.Constant} Replace do - on heap_edit.DiagramEdit.

The new nodes are COMPOSED (one scratch VI beside the edited one, so its links are relative to the
same folder) and take the PLACE of the old ones: the node, each of its terminals and each terminal's
dco keep their uids by SLOT, so every wire, comment and list of the diagram still names them and
nothing else is touched. Types, dots, link records and the class a dispatch output adapts to come
from the composed node.

LabVIEW re-types the wires afterwards. A tunnel that hands on what it gets and a shift register hold
ONE type each, and get the new one here too (_propagate). Whatever else a new type would have to pass -
an auto-indexing tunnel, a primitive, an indicator, a call that stays - refuses the whole edit
(`typePropagates`), and LabVIEW's Replace gets it; so does a target with another pane (`paneDiffers`). Measured against
LabVIEW 2026's own Replace, 2026-12-24 (docs/class-method-tooling.md §6).
"""
import contextlib
import hashlib
import io
import os
import re
import shutil
import tempfile
import xml.etree.ElementTree as ET

import aixml2vi
import heap_edit
import lvheap
import resolve
import vi2aixml
from heap_edit import Refusal, aixml2vi_attr, copy_el

CALLS = ("iUse", "dynIUse")
DOT = 0x40000            # term objFlags: a coercion dot
# tunnels whose terminals all carry the dco's one typeDesc - unless one of these says otherwise
TUNNELS = ("lpTun", "selTun", "seqTun", "flatSeqTun")
OTHER_INSIDE = ("innerLpTunDCO", "LpTunConditionDCO", "TunnelType")
# the eight ways round a 32 x 32 pane: (top, left, bottom, right) -> where it is then
TURNS = [lambda b, x=x, y=y, z=z: _turned(b, x, y, z) for x in (0, 1) for y in (0, 1) for z in (0, 1)]
# the uids of the scratch VI's own elements
FIRST_NODE, FIRST_CONST, FIRST_CONTROL = 4200, 5200, 6200


def _turned(b, flip_v, flip_h, transpose):
    t, l, bt, r = b
    if transpose:
        t, l, bt, r = l, t, r, bt
    if flip_v:
        t, bt = 32 - bt, 32 - t
    if flip_h:
        l, r = 32 - r, 32 - l
    return (t, l, bt, r)


def _slot(term):
    return int(term.findtext("dco/paramIdx") or 0)


def _is_output(term):
    return bool(int(term.findtext("dco/objFlags") or 0) & 1)


def _plain(tree):
    """A type with no typedef and no label of its own, as text: what must agree along a wire."""
    t = aixml2vi.typedef_inner(tree)
    t = lvheap.strip_label(t if t is not None else tree)

    def walk(e):
        for i, c in enumerate(list(e)):
            if c.tag == "TypeDesc":
                inner = aixml2vi.typedef_inner(c)
                if inner is not None and inner is not c:
                    inner = copy_el(inner)
                    if c.get("Label"):
                        inner.set("Label", c.get("Label"))
                    e.remove(c)
                    e.insert(i, inner)
                    c = inner
                walk(c)
    walk(t)
    for e in t.iter():
        kept = {k: v for k, v in sorted(e.attrib.items()) if k != "Nested" and not k.startswith("ref.")}
        e.attrib.clear()
        e.attrib.update(kept)
        e.text = (e.text or "").strip() or None
        e.tail = None
    return ET.tostring(t, encoding="unicode")


class SwapEdit(heap_edit.DiagramEdit):

    # ---- naming --------------------------------------------------------------------------------
    def calls_named(self, socket):
        want = socket.casefold()
        return [(el, n) for el, n in self.candidates() if el.tag == "Call" and self.el_name(el).casefold() == want]

    def constants_named(self, label):
        want = label.casefold()
        out = []
        for tu, el, _, sink in self.owners():
            if el.tag == "Constant" and not sink and vi2aixml_name(el).casefold() == want and self.is_constant(tu):
                out.append((el, self.defs[tu]))
        return out

    def plan(self, spec):
        """-> (nodes, constants, answer). `nodes`: [{old, el, row}], every node a socket names, or
        the one its `uid` does; what is not there is ANSWERED, as LabVIEW's route answers it."""
        nodes, consts, seen = [], [], {}
        missing = []
        for i, row in enumerate(spec.get("swaps") or []):
            hits = self.calls_named(row["socket"])
            if row.get("uid") is not None:
                hits = [h for h in hits if h[0].get("uid") == str(row["uid"])]
            if not hits:
                missing.append(row["socket"])
            for el, node in hits:
                if node.get("uid") in seen:
                    raise Refusal("nodeNamedTwice", "node %s is named by two entries" % node.get("uid"))
                seen[node.get("uid")] = i
                if node.get("class") not in CALLS:
                    raise Refusal("nodeKindNotMeasured", "%s is a %s node, not a plain or dispatching call"
                                  % (row["socket"], node.get("class")))
                diag = self.diag_of(node.get("uid"))
                if diag is None:
                    raise Refusal("nodeNotFound", "node %s is in no diagram's nodeList" % node.get("uid"))
                self._refuse_generated(diag)
                nodes.append({"old": node, "el": el, "row": row})
        matches = {}
        for row in spec.get("constants") or []:
            hits = self.constants_named(row["label"])
            matches[row["label"]] = len(hits)
            if len(hits) == 1:
                consts.append({"old": hits[0][1], "el": hits[0][0], "row": row})
        names = [self.el_name(el) for el, _ in self.candidates() if el.tag == "Call"]
        return nodes, consts, {
            "socketsNotOnDiagram": missing, "constantMatches": matches, "diagramSubVisBefore": names,
            "constantsSeen": sum(1 for e in self.aixml.iter("Constant"))}

    # ---- the donor -------------------------------------------------------------------------------
    def donor_text(self, nodes, consts):
        """The scratch VI: every new call and constant, and of the wires only those between them and
        the OBJECTS that come from elsewhere (a Control of that class) - a dispatch output takes the
        class wired in. Every other input stays unwired: its dot is set by _fit()."""
        source_of = {k: self.sig_terms(s)[0] for s in self.signals() for k in self.sig_terms(s)[1:]}
        maker = {}        # term uid -> "uid.terminal" of the new element that sources it
        for i, n in enumerate(nodes):
            n["uid"] = str(FIRST_NODE + 10 * i)
            target = n["row"]["target"]
            if not target.lower().endswith(".vi"):
                raise Refusal("targetKindNotSupported", "%s is no .vi" % os.path.basename(target))
            n["names"] = vi2aixml.callee_slots(target)
            n["row"]["call"] = vi2aixml.callee_name(target).replace("\\", "\\5C").replace(":", "\\3A").replace(",", "\\2C")
            n["terms"] = {_slot(t): t for t in n["old"].find("termList")}
            for k, t in n["terms"].items():
                if _is_output(t) and k in n["names"]:
                    maker[t.get("uid")] = (n, "%s.%s" % (n["uid"], vi2aixml.escape(n["names"][k])))
        for i, c in enumerate(consts):
            c["uid"] = str(FIRST_CONST + i)
            maker[c["old"].get("uid")] = (None, "%s.value" % c["uid"])
        body, tail, controls = [], [], {}
        for c in consts:
            a = {k: v for k, v in c["el"].attrib.items() if k not in ("uid", "uid_parent", "outputs", "class", "ctl", "path")}
            what = c["row"]["path"]
            if what.lower().endswith(".lvclass"):
                a.update({"type": "ref{UDClassInst}", "value": "", "class": vi2aixml.escape(what)})
                a.pop("style", None)
            else:
                a["ctl"] = vi2aixml.escape(what)
            a.update({"uid": c["uid"], "outputs": "value:%s.value" % c["uid"]})
            body.append("<Constant %s/>" % " ".join('%s="%s"' % (k, aixml2vi_attr(v)) for k, v in a.items()))
        order, state = [], {}

        def visit(n):
            if state.get(id(n)):
                return            # a cycle runs through a node that is not swapped: its ends are Controls
            state[id(n)] = 1
            n["feeds"] = []
            for k, t in sorted(n["terms"].items()):
                src = source_of.get(t.get("uid"))
                if src is None or k not in n["names"] or _is_output(t):
                    continue
                src = self._origin(src, source_of, maker)
                name = vi2aixml.escape(n["names"][k])
                if src in maker:
                    m, net = maker[src]
                    if m is not None:
                        if m is n or state.get(id(m)) == 1 and m not in order:
                            raise Refusal("typePropagates", "the swapped calls feed each other in a cycle")
                        visit(m)
                    n["feeds"].append("%s:%s" % (name, net))
                    continue
                tree = self.term_tree(src)
                if aixml2vi.typedef_inner(tree).get("RefType") != "UDClassInst":
                    continue
                if src not in controls:
                    uid = str(FIRST_CONTROL + len(controls))
                    controls[src] = uid
                    body.append('<Control _name="c%s" type="ref{UDClassInst}" value="" uid="%s" outputs="value:%s.value"/>'
                                % (uid, uid, uid))
                    tail.append('<?lvmcp classes uid="%s" names="%s"?>' % (uid, aixml2vi_attr("|".join(vi2aixml.class_names(tree)))))
                n["feeds"].append("%s:%s.value" % (name, controls[src]))
            order.append(n)
        for n in nodes:
            visit(n)
        for n in order:
            outs = ",".join("%s:%s" % (name.split(".", 1)[1], name)
                            for name in (maker[t.get("uid")][1] for _, t in sorted(n["terms"].items())
                                         if t.get("uid") in maker and self._wired(t.get("uid"))))
            body.append('<Call target="%s" uid="%s" inputs="%s" outputs="%s"/>'
                        % (aixml2vi_attr(n["row"]["call"]), n["uid"], aixml2vi_attr(",".join(n["feeds"])), aixml2vi_attr(outs)))
        return ('<?xml version="1.0" encoding="UTF-8"?>\n<VI _name="lvmcp_swap_donor.vi" description="donor">\n%s\n</VI>\n%s\n'
                % ("\n".join(body), "\n".join(tail)))

    def compose(self, text, compose_args):
        folder = os.path.dirname(os.path.abspath(self.vi_path))
        scratch = tempfile.mkdtemp(prefix="lvmcp_swap_")
        base = "lvmcp swap donor %d" % os.getpid()
        donor_vi, bdir = os.path.join(folder, base + ".vi"), os.path.join(scratch, "bundle")
        src = os.path.join(scratch, "donor.xml")
        with open(src, "w", encoding="utf-8") as f:
            f.write(text)
        args, major = list(compose_args), self.file_major()
        parts = heap_edit.parts_release(args)
        if major and parts and major < parts and "--lv-version" not in args:
            args += ["--lv-version", str(major)]
        out, err = io.StringIO(), io.StringIO()
        try:
            with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
                code = aixml2vi.main(args + ["--keep", bdir, src, donor_vi])
            if code != 0:
                raise Refusal("composerRefused", (err.getvalue() or out.getvalue()).strip())
            self.compose_report = [l for l in out.getvalue().splitlines() if l.strip()]
            for l in self.compose_report:
                if l.startswith(aixml2vi.TYPEDEF_NOT_BOUND_REPORT):
                    raise Refusal("typedefNotBound", l)
            main = os.path.join(bdir, base + ".xml")
            self.donor_bundle = lvheap.Bundle(main)
            self.donor_main = ET.parse(main).getroot()
            self.donor_bd = ET.parse(os.path.join(bdir, base + "_BDHb.xml")).getroot()
            return donor_vi
        finally:
            if os.path.exists(donor_vi):
                os.remove(donor_vi)
            shutil.rmtree(scratch, ignore_errors=True)

    def donor_tree(self, term):
        m = lvheap.TYPEID_RE.fullmatch((term.findtext("dco/typeDesc") or "").strip())
        if not m:
            raise Refusal("typeUnknown", "a composed terminal names no type")
        return self.donor_bundle.heap_type_tree(int(m.group(1)), snapshot=True)

    # ---- the edit ------------------------------------------------------------------------------
    def swap(self, spec, compose_args=(), dry_run=False):
        nodes, consts, answer = self.plan(spec)
        answer.update({"swapped": [{"uid": n["el"].get("uid"), "from": n["row"]["socket"], "target": n["row"]["target"]} for n in nodes],
                       "constantsSwapped": [{"uid": c["el"].get("uid"), "label": c["row"]["label"], "to": c["row"]["path"]}
                                            for c in consts]})
        # what LabVIEW's route refuses to do in part is not done here in part either
        blocked = answer["socketsNotOnDiagram"] or any(v != 1 for v in answer["constantMatches"].values())
        if blocked or dry_run or not (nodes or consts):
            answer["nothingWritten"] = bool(blocked) or not (nodes or consts)
            return answer
        donor_vi = self.compose(self.donor_text(nodes, consts), compose_args)
        for row, n in zip(answer["swapped"], nodes):
            row["to"] = heap_edit.vi2aixml_unescape(n["row"]["call"])
        by_uid = {e.get("uid"): e for e in self.donor_bd.iter() if e.get("uid") and e.get("class")}
        parent = {c: p for p in self.donor_bd.iter() for c in p}
        trees = {}            # term uid -> its type once swapped
        before = {}           # ... and as it is
        for n in nodes:
            new = by_uid.get(n["uid"])
            if new is None:
                raise Refusal("composerRefused", "the scratch VI holds no node for %s" % n["row"]["call"])
            if new.get("class") not in CALLS:
                raise Refusal("nodeKindNotMeasured", "%s is a %s node, not a plain or dispatching call"
                              % (n["row"]["call"], new.get("class")))
            n["new"] = new
            n["at"] = {_slot(t): t for t in new.find("termList")}
            self._same_pane(n)
            for k, t in n["terms"].items():
                if self._wired(t.get("uid")):
                    before[t.get("uid")], trees[t.get("uid")] = self.term_tree(t.get("uid")), self.donor_tree(n["at"][k])
        for c in consts:
            ddo = by_uid.get(c["uid"])
            term = parent.get(parent.get(ddo)) if ddo is not None else None
            if term is None or term.get("class") != "term":
                raise Refusal("composerRefused", "the scratch VI holds no constant for %s" % c["row"]["label"])
            c["new"] = term
            u = c["old"].get("uid")
            before[u], trees[u] = self.term_tree(u), self.donor_tree(term)
        retyped = self._propagate(before, trees)
        dots = self._fit(before, trees, {t.get("uid") for n in nodes for t in n["terms"].values()})

        swapped_uids = [u for n in nodes for u in heap_edit.all_uids(n["old"])] + \
                       [u for c in consts for u in heap_edit.all_uids(c["old"])]
        links = self._donor_links(nodes, consts, donor_vi)
        places = self._link_places()
        answer["linksRemoved"] = self._remove_links(swapped_uids)

        types = self.TypeAppender(self)
        top = max([int(e.get("uid")) for e in self.bd.iter() if (e.get("uid") or "").isdigit()])
        muid = self.main_raw.find("MUID/Section")
        if muid is not None and (muid.get("Value") or "").isdigit():
            top = max(top, int(muid.get("Value")))
        self._next = top
        moved = {}            # the scratch VI's uid -> the one here
        for n in nodes:
            keep = {n["new"].get("uid"): n["old"].get("uid")}
            for k, t in n["at"].items():
                old = n["terms"][k]
                keep[t.get("uid")] = old.get("uid")
                if old.find("dco") is not None and old.find("dco").get("uid"):
                    keep[t.find("dco").get("uid")] = old.find("dco").get("uid")
            new = self._adopt(n["new"], keep, types, moved)
            b = lvheap.parse_bounds(n["old"].findtext("bounds"))
            lvheap.move_to(new, b[0], b[1])
            self._put(n["old"], new)
        for c in consts:
            old, ddo = c["old"], c["old"].find("dco/ddo")
            keep = {c["new"].get("uid"): old.get("uid"), c["new"].find("dco").get("uid"): old.find("dco").get("uid"),
                    c["new"].find("dco/ddo").get("uid"): ddo.get("uid")}
            new = self._adopt(c["new"], keep, types, moved)
            a, b = lvheap.parse_bounds(ddo.findtext("bounds")), lvheap.parse_bounds(new.findtext("dco/ddo/bounds"))
            # its right edge stays where the wire starts, level with it
            lvheap.move_to(new.find("dco/ddo"), (a[0] + a[2]) // 2 - (b[2] - b[0]) // 2, a[3] - (b[3] - b[1]))
            self._put(old, new)
        for uid, tree in retyped.items():
            self.defs[uid].find("typeDesc").text = "TypeID(%d)" % types.heap_id(lvheap.strip_label(tree))
        answer["passThroughRetyped"] = len(retyped)
        self.parent = {c: p for p in self.bd.iter() for c in p}
        self.defs = {}
        for e in self.bd.iter():
            if e.get("uid") is not None and e.get("class") is not None:
                self.defs.setdefault(e.get("uid"), e)
        for u, dsw in dots.items():
            set_dot(self.defs[u], dsw)
        answer["linksAdded"] = self._add_links(links, moved, types, places)
        types.write()
        answer["typesAdded"] = types.added
        if muid is not None:
            muid.set("Value", str(self._next))
        touched = {s.get("uid") for s in self.signals() if set(self.sig_terms(s)) & {c["old"].get("uid") for c in consts}}
        answer.update(self.route(touched))
        self.stamp()
        answer["wireDigest"], answer["restDigest"] = self.digests({x["uid"] for x in answer["swapped"] + answer["constantsSwapped"]})
        return answer

    def _wired(self, uid):
        if not hasattr(self, "_wired_terms"):
            self._wired_terms = {t for s in self.signals() for t in self.sig_terms(s)}
        return uid in self._wired_terms

    def _same_pane(self, n):
        """Every wired slot of the old node is there on the new one, the same way round, and the
        node has the same size and number of slots - LabVIEW's Replace keeps a wire by its slot."""
        what = "%s -> %s" % (n["row"]["socket"], os.path.basename(n["row"]["target"]))
        if len(n["at"]) != len(n["terms"]) or lvheap.size_of(n["new"]) != lvheap.size_of(n["old"]):
            raise Refusal("paneDiffers", "%s: another connector pane pattern (%d slots, not %d), or the call is not "
                          "shown as an icon" % (what, len(n["at"]), len(n["terms"])))
        for k, t in sorted(n["terms"].items()):
            if not self._wired(t.get("uid")):
                continue
            own = self.reader.term_owner.get(t.get("uid"))
            if k not in n["names"] or _is_output(t) != _is_output(n["at"][k]):
                raise Refusal("paneDiffers", "%s: the new subVI has no such terminal where %r is wired"
                              % (what, own[1] if isinstance(own, tuple) else k))
        # The composer draws every pane unrotated; LabVIEW's file has it as the callee turns it (Simple
        # Error Handler.vi, 2026-12-24). The same pattern some way round keeps the old places, so
        # each wire still ends where it is drawn; another pattern of as many slots does not fit.
        old, new = ({k: tuple(lvheap.parse_bounds(t.findtext("dco/termBounds") or "(0, 0, 0, 0)")) for k, t in x.items()}
                    for x in (n["terms"], n["at"]))
        if not any({k: turn(b) for k, b in new.items()} == old for turn in TURNS):
            raise Refusal("paneDiffers", "%s: the new pane has another pattern" % what)
        for k, t in n["at"].items():
            if t.find("dco/termBounds") is not None:
                t.find("dco/termBounds").text = n["terms"][k].findtext("dco/termBounds")

    # ---- what hands a type on --------------------------------------------------------------------
    def _groups(self):
        """{term uid: (terms, dcos)} of every tunnel and shift register that carries one type: all
        its terminals, and the dcos whose typeDesc says it."""
        if not hasattr(self, "_group_of"):
            self._group_of = {}
            for d in self.bd.iter("dco"):
                cls = d.get("class")
                if cls in TUNNELS and all(d.find(t) is None for t in OTHER_INSIDE):
                    dcos = [d]
                elif cls == "rSR":
                    dcos = [d] + [self.defs[x.get("uid")] for x in d.findall("lsrDCOList/SL__arrayElement")
                                  if x.get("uid") in self.defs]
                else:
                    continue
                terms = [t.get("uid") for x in dcos for t in x.findall("termList/SL__arrayElement")]
                if d.find("typeDesc") is not None and all(t in self.defs for t in terms):
                    for t in terms:
                        self._group_of[t] = (terms, dcos)
        return self._group_of

    def _origin(self, src, source_of, maker):
        """The terminal whose value arrives at source `src` through tunnels and shift registers: a
        new element's where one is among them. An initialized register: its initial value alone,
        what the loop writes back comes from it."""
        def ends(t, seen):
            g = self._groups().get(t)
            if g is None or t in maker:
                return [t]
            if id(g[0]) in seen:
                return []
            left = [x for d in g[1][1:] for x in (e.get("uid") for e in d.findall("termList/SL__arrayElement"))]
            into = [x for x in left if x in source_of] or [x for x in g[0] if x in source_of]
            return [e for x in into for e in ends(source_of[x], seen | {id(g[0])})]
        found = ends(src, frozenset())
        return next((e for e in found if e in maker), found[0] if found else src)

    def _propagate(self, before, trees):
        """Gives every tunnel and shift register behind a source with a new type that type, on into
        its other wires; `before` and `trees` gain their terminals. -> {dco uid: type}."""
        out, again = {}, True
        while again:
            again = False
            for s in self.signals():
                src, *sinks = self.sig_terms(s)
                if src not in trees or same_type(before[src], trees[src]):
                    continue
                for k in sinks:
                    g = self._groups().get(k)
                    if g is None or k in trees:
                        continue            # a second source of another type: _fit refuses it
                    for t in g[0]:
                        before[t], trees[t] = self.term_tree(t), trees[src]
                    out.update({d.get("uid"): trees[src] for d in g[1]})
                    again = True
        return out

    def _fit(self, before, trees, of_nodes):
        """The coercion dots {sink term uid: dsw or None} of every wire a swapped terminal is on.
        Refuses a wire whose ends no longer fit, and one LabVIEW would carry the new type through."""
        dots = {}
        for s in self.signals():
            ts = self.sig_terms(s)
            if not any(t in trees for t in ts):
                continue
            src = ts[0]
            a = trees.get(src) if src in trees else self.term_tree(src)
            for k in ts[1:]:
                if all(t not in trees or same_type(before[t], trees[t]) for t in (src, k)):
                    if k in of_nodes:       # the composed node knows nothing of its wires
                        dots[k] = aixml2vi.call_input_dot(a, trees[k])
                    continue
                b = trees.get(k) if k in trees else self.term_tree(k)
                where = "%s -> %s" % (self._end_text(src), self._end_text(k))
                own = self.reader.term_owner.get(k)
                fixed = k in of_nodes or self.is_call_term(k) or isinstance(own, tuple) and own[0].tag == "Indicator"
                if _plain(a) != _plain(b):
                    if not (k in of_nodes or self.is_call_term(k)) or not self._coerces(a, b, k in of_nodes):
                        raise Refusal("typePropagates", "%s: the wire would carry %s into %s"
                                      % (where, type_text(a), type_text(b)))
                elif not fixed and not same_type(a, b):
                    raise Refusal("typePropagates", "%s: a typedef that this node hands on" % where)
                if fixed:
                    dots[k] = aixml2vi.call_input_dot(a, b)
        return dots

    def is_call_term(self, uid):
        t = self.defs.get(uid)
        p = self.parent.get(self.parent.get(t)) if t is not None else None
        return p is not None and p.get("class") in CALLS

    def _coerces(self, a, b, swapped):
        """A wire of `a` into a subVI input of `b` that LabVIEW takes with no more than a dot: a
        number into a number, anything into a variant, a class into one of its ancestors - that
        last only on a SWAPPED call, which the composer adapted to the class wired in. A call that
        stays would keep its old class where LabVIEW re-types it (Dev:Compute became Mid:Compute
        when the constant upstream did, 2026-12-24)."""
        x, y = aixml2vi.typedef_inner(a), aixml2vi.typedef_inner(b)
        if aixml2vi.call_input_dot(x, y) == 2048:
            return True
        if not swapped or x.get("RefType") != "UDClassInst" or y.get("RefType") != "UDClassInst":
            return False
        want = vi2aixml.class_names(y)[0].casefold()
        own = vi2aixml.class_names(x)[0]
        for f in self._class_files(own):
            if any(aixml2vi_qualified(p).casefold() == want for p in self._resolver().class_parents(f)):
                return True
        return False

    def _resolver(self):
        if not hasattr(self, "_res"):
            self._res = resolve.Resolver()
        return self._res

    def _class_files(self, qualified):
        """The files of that class: the one a constant of this call names, else near the VI."""
        named = [p for p in getattr(self, "class_paths", []) if aixml2vi_qualified(p).casefold() == qualified.casefold()]
        return named or self._resolver()._owner_files(qualified.split(":")[-1], self.search)

    # ---- moving a composed element over ----------------------------------------------------------
    def _alloc(self):
        self._next += 1
        return self._next

    def _adopt(self, el, keep, types, moved):
        el = copy_el(el)
        for e in el.iter():
            m = lvheap.TYPEID_RE.fullmatch((e.text or "").strip())
            if m:
                e.text = "TypeID(%d)" % types.heap_id(self.donor_bundle.heap_type_tree(int(m.group(1)), snapshot=True))
        mapping = lvheap.renumber(el, self._alloc)
        final = {str(new): keep.get(str(old), str(new)) for old, new in mapping.items()}
        for e in el.iter():
            if e.get("uid") in final:
                e.set("uid", final[e.get("uid")])
        moved.update({old: int(final[str(new)]) for old, new in mapping.items()})
        return el

    def _put(self, old, new):
        holder = self.parent[old]
        i = list(holder).index(old)
        new.tail = old.tail
        if old.get("index") is not None:
            new.set("index", old.get("index"))
        holder.remove(old)
        holder.insert(i, new)

    # ---- link records ----------------------------------------------------------------------------
    def _donor_links(self, nodes, consts, donor_vi):
        """(LIbd records of the new elements, LIvi records of what they name), and the proof that
        each call is linked to the file asked for and not to a namesake."""
        mine = {u for x in nodes + consts for u in heap_edit.all_uids(x["new"])}
        bd = [copy_el(r) for r in self.donor_main.find("LIbd").iter()
              if any(heap_edit._hex(o.text) in mine for o in heap_edit._offsets(r))]
        for r in bd:
            for lst in heap_edit._offset_lists(r):
                for o in [o for o in lst if heap_edit._hex(o.text) not in mine]:
                    lst.remove(o)
        for n in nodes:
            uids = set(heap_edit.all_uids(n["new"]))
            rec = next((r for r in bd if r.tag in ("IUVI", "DyOM")
                        and any(heap_edit._hex(o.text) in uids for o in heap_edit._offsets(r))), None)
            if rec is None:
                raise Refusal("composerRefused", "the call of %s came with no link record" % n["row"]["call"])
            ref = rec.find("LinkSavePathRef")
            path = self._resolver().linked_file(ref.get("TpVal"), [c.text or "" for c in ref.findall("String")], [donor_vi])
            if path and rec.tag == "DyOM":
                name = os.path.basename(n["row"]["target"])
                path = self._resolver().member(path, name) or next(
                    filter(None, (self._resolver().member(p, name) for p in self._resolver().class_parents(path))), None)
            if not path or not same_file(path, n["row"]["target"]):
                raise Refusal("targetResolvesElsewhere", "%s names %s, not %s" % (n["row"]["call"], path, n["row"]["target"]))
        lvi = self.donor_main.find("LIvi/Section")
        vi = [copy_el(r) for holder in (lvi if lvi is not None else []) for r in holder
              if r.tag in ("VIVI", "VIPI", "VICC")]
        names = {self._qual(r) for r in bd}
        classes = {q.rsplit(":", 1)[0] + ":" + heap_edit.CLASS_SUFFIX for q in names if ":" in q}
        return bd, [r for r in vi if r.tag == "VICC" or self._qual(r) in names | classes]

    def _link_places(self):
        """The dispatch records that say where in their list they stand (APILinkContent, 2 bytes),
        so they still do when records have gone and come. -> [(record, record it counts)]"""
        out = []
        lvin = self.main_raw.find("LIvi/Section/LVIN")
        recs = list(lvin) if lvin is not None else []
        for r in recs:
            if r.tag == "VIPI" and content_of(r) not in (None, 0) and content_of(r) < len(recs) and recs[content_of(r)] is r:
                out.append((r, r))
        by_name = {self._qual(r): r for r, _ in out}
        for r in self._bd_link_records():
            t = by_name.get(self._qual(r)) if r.tag == "DyOM" else None
            if t is not None and content_of(r) == content_of(t):
                out.append((r, t))
        return out

    def _add_links(self, links, moved, types, places):
        bd, vi = links
        added = []
        for rec in vi + bd:
            for td in rec.iter("TypeDesc"):
                if (td.get("TypeID") or "0") not in ("0", ""):
                    tree = self.donor_bundle.tree(self.donor_bundle.flat_of_consolidated(int(td.get("TypeID"))), True)
                    td.set("TypeID", str(types.consolidated(types.heap_id(tree))))
        lvin = self.main_raw.find("LIvi/Section/LVIN")
        here = {(r.tag, self._qual(r), path_of(r)): r for r in (lvin if lvin is not None else [])}
        for rec in vi:
            key = (rec.tag, self._qual(rec), path_of(rec))
            if key not in here:
                self.append_link("LIvi", "LVIN", rec)
                here[key] = rec
                added.append({"record": rec.tag, "name": self._qual(rec)})
                if rec.tag == "VIPI" and content_of(rec):
                    places.append((rec, rec))
        there = {(r.tag, self._qual(r), path_of(r)): r for r in self._bd_link_records()}
        for rec in bd:
            for o in heap_edit._offsets(rec):
                o.text = "0x%04X" % moved[heap_edit._hex(o.text)]
            key = (rec.tag, self._qual(rec), path_of(rec))
            have = there.get(key)
            if have is not None and have.get("APILinkCallParentNodes") == rec.get("APILinkCallParentNodes"):
                for mine, new in zip(heap_edit._offset_lists(have), heap_edit._offset_lists(rec)):
                    for o in list(new):
                        o.tail = None
                        mine.append(o)
                    heap_edit._set_count(mine)
                continue
            self.append_link("LIbd", "BDHP", rec)
            there[key] = rec
            added.append({"record": rec.tag, "name": self._qual(rec)})
            t = here.get(("VIPI",) + key[1:])
            if rec.tag == "DyOM" and t is not None:
                places.append((rec, t))
        order = {id(r): i for i, r in enumerate(lvin if lvin is not None else [])}
        for rec, counted in places:
            if id(counted) in order:
                rec.find("APILinkContent").text = aixml2vi.Composer._lit(order[id(counted)].to_bytes(2, "big"))
        return added

    # ---- the verdict -----------------------------------------------------------------------------
    def digests(self, swapped):
        """(every wire with its ends, every element that was not swapped) as this bundle holds them."""
        wires = sorted("%s:%s" % (s.get("uid"), ",".join(self.sig_terms(s))) for s in self.signals())
        rest = ["ctl|%s=%s" % kv for kv in vi2aixml.typedef_links_by_uid(self.main_raw, self.vi_path).items()
                if kv[0] not in swapped]
        for el in self.aixml.iter():
            if el.get("uid") in swapped or not isinstance(el.tag, str):
                continue
            rest.append(el.tag + "|" + "|".join("%s=%s" % kv for kv in sorted(el.attrib.items()) if kv[0] not in ("inputs", "outputs")))
        return tuple(hashlib.sha256("\n".join(x).encode("utf-8")).hexdigest() for x in (wires, sorted(rest)))

    def check_swap(self, result):
        """What the edit's answer says the file now holds, read from THIS (rebuilt) bundle."""
        missing = self.check(dict(result, bypassed=[], node={"uid": None}))["missing"]
        calls = {el.get("uid"): self.el_name(el) for el in self.aixml.iter("Call")}
        for n in result["swapped"]:
            want = n["to"]
            if calls.get(n["uid"], "").casefold() != want.casefold() and \
                    calls.get(n["uid"], "").rsplit(":", 1)[-1].casefold() != want.rsplit(":", 1)[-1].casefold():
                missing.append("node %s calls %r, not %r" % (n["uid"], calls.get(n["uid"]), want))
        consts = {el.get("uid"): el for el in self.aixml.iter("Constant")}
        ctls = vi2aixml.typedef_links_by_uid(self.main_raw, self.vi_path)
        for c in result["constantsSwapped"]:
            el = consts.get(c["uid"])
            if el is None or (c["to"].lower().endswith(".lvclass") and el.get("type") != "ref{UDClassInst}") or \
                    (c["to"].lower().endswith(".ctl") and not same_file(ctls.get(c["uid"]) or "", c["to"])):
                missing.append("constant %s is not an instance of %s" % (c["label"], c["to"]))
        wires, rest = self.digests({x["uid"] for x in result["swapped"] + result["constantsSwapped"]})
        if wires != result["wireDigest"]:
            missing.append("the wires do not join the same ends")
        if rest != result["restDigest"]:
            missing.append("an element that was not swapped changed")
        return {"verified": not missing, "missing": missing, "callTargets": sorted(set(calls.values())),
                "diagramSubVis": [self.el_name(el) for el in self.aixml.iter("Call")]}


def set_dot(term, dsw):
    """A subVI input's or indicator's coercion dot: term objFlags 0x40000 and the dco's dsw."""
    f, dco = term.find("objFlags"), term.find("dco")
    v = int(f.text or 0) if f is not None else 0
    v = v | DOT if dsw else v & ~DOT
    if f is None and v:
        f = ET.Element("objFlags")
        term.insert(0, f)
    if f is not None:
        if v:
            f.text = str(v)
        else:
            term.remove(f)
    if dco is None or dco.find("typeDesc") is None:
        return
    e = dco.find("dsw")
    if e is not None and (e.text or "") in ("1024", "2048") and not dsw:
        dco.remove(e)
    elif dsw:
        if e is None:
            e = ET.Element("dsw")
            dco.insert(list(dco).index(dco.find("typeDesc")) + 1, e)
        e.text = str(dsw)


def content_of(rec):
    """APILinkContent as a number, or None when it is not two bytes."""
    t = rec.findtext("APILinkContent")
    if t is None:
        return None
    raw = re.sub(r"&#x([0-9A-Fa-f]{2});", lambda m: chr(int(m.group(1), 16)), t)
    b = raw.encode("mac_roman", "replace")
    return int.from_bytes(b, "big") if len(b) == 2 else None


def path_of(rec):
    ref = rec.find("LinkSavePathRef")
    return (ref.get("TpVal"),) + tuple(c.text or "" for c in ref.findall("String")) if ref is not None else ()


def same_file(a, b):
    return os.path.normcase(os.path.abspath(a)) == os.path.normcase(os.path.abspath(b))


def same_type(a, b):
    """Nothing a wire carries on differs: the plain type and the typedefs in it."""
    names = lambda t: [aixml2vi.typedef_qualified_name(e) for e in t.iter() if e.get("Type") == "TypeDef"]
    return _plain(a) == _plain(b) and names(a) == names(b)


def type_text(tree):
    names = [n for n in vi2aixml.class_names(tree) if n]
    return names[0] if names else vi2aixml.aixml_type(tree) or tree.get("Type")


def vi2aixml_name(el):
    return heap_edit.vi2aixml_unescape(el.get("_name") or "")


def aixml2vi_qualified(class_path):
    """A class file's qualified name: the library its NI.Lib.ContainingLib names, then its own."""
    try:
        root = ET.parse(class_path).getroot()
    except (OSError, ET.ParseError):
        return os.path.basename(class_path)
    lib = next((p.text for p in root.iter("Property") if p.get("Name") == "NI.Lib.ContainingLib" and (p.text or "").strip()), None)
    return (lib.strip() + ":" if lib else "") + os.path.basename(class_path)
