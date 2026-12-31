# -*- coding: utf-8 -*-
"""In-place edits of an EXISTING VI's block diagram heap: delete one node, insert one node into a
wire. Every other object keeps its uid, its place and its wires; nothing is regenerated.

What the heap looks like (pylabview's BDHb XML, measured on LabVIEW 2026's own saves,
docs/in-place-edits.md section 14):
- a diagram (`class="diag"`) holds zPlaneList, nodeList and signalList. An object is written in
  FULL where the serialiser meets it first and as a bare `<SL__arrayElement uid=.../>` reference
  everywhere after - LabVIEW's save writes a node in full in zPlaneList and references it from
  nodeList, the composer the other way round. Both forms are found by uid.
- a node's terminals are `term` objects in its termList; a WIRE is a `signal` whose termList names
  term uids, the SOURCE first, and whose compressedWireTable is its route (wire_route.py).
- a subVI node is named by uid in a link record's LinkOffsetList (IUVI in LIbd) - the record IS
  the call's target; LIvi holds one VIVI per callee VI. A DYNAMIC DISPATCH call of a class method
  is a DyOM record in LIbd that names its node in APILinkCacheList instead, and LIvi holds a VIPI
  per method and one for the class (qualified name ending in \x07\x00) - measured 2026-12-15 on
  PCTests Process Message.vi as LabVIEW saved it; a call written without its DyOM made LabVIEW
  vanish on load, with no dump and no log line.
- every terminal names its own heap type (`typeDesc TypeID(n)`), numbered in serialisation order.
"""
import os
import random
import re
import xml.etree.ElementTree as ET

import lvheap
import vi2aixml
import wire_route
import wire_tree

PARTS = os.path.join(os.path.dirname(os.path.abspath(__file__)), "parts")


# AIXML elements that hold subdiagrams (`<Structure _name="While Loop">`, its frames): never one node
STRUCTURES = ("Structure", "CaseFrame", "Frame")


class Refusal(Exception):
    def __init__(self, kind, message):
        super().__init__(message)
        self.kind = kind


def _set_count(lst):
    if lst is not None and lst.get("elements") is not None:
        lst.set("elements", str(len(lst)))


def stem_partner(name):
    """The output an input passes on, by LabVIEW's naming: `error in (no error)` and `error in`
    -> `error out`; `X in` -> `X out`."""
    n = re.sub(r"\s*\(.*\)$", "", name).strip()
    # a numbered input - Merge Errors' `error in 1 (no error)`, `error in 2` - passes on to the
    # one `error out` (PCTests, 2026-12-15: auto found no pair on a Merge Errors)
    n = re.sub(r" in \d+$", " in", n)
    if n.endswith(" in"):
        return n[:-3] + " out"
    return None



def closest_terminal(message, i_name, o_name):
    """From the composer's `has no input 'X' on its pane (has: a, b, ...)`, the (input, output) with
    X replaced by the ONE pane terminal that is X plus a parenthetical; None when there is no such
    single terminal."""
    m = re.search(r"has no (input|output) '([^']*)' on its pane \(has: (.*)\)\s*$", message, re.S)
    if not m:
        return None
    kind, asked, have = m.group(1), m.group(2), [h.strip() for h in m.group(3).split(", ")]
    hits = [h for h in have if h != asked and re.sub(r"\s*\(.*\)$", "", h).strip() == asked]
    if len(hits) != 1:
        return None
    return (hits[0], o_name) if kind == "input" else (i_name, hits[0])

class DiagramEdit:
    def __init__(self, main_xml, vi_path=None):
        self.main_xml = main_xml
        self.vi_path = vi_path
        self.dir = os.path.dirname(os.path.abspath(main_xml))
        base = os.path.splitext(os.path.basename(main_xml))[0]
        self.bd_path = os.path.join(self.dir, base + "_BDHb.xml")
        self.bd_tree = ET.parse(self.bd_path)
        self.bd = self.bd_tree.getroot()
        self.fp_path = os.path.join(self.dir, base + "_FPHb.xml")
        self._fp_tree = None
        self.fp_dirty = False
        # the main XML as pylabview wrote it - written back; lvheap.Bundle is read-only
        self.main_raw = ET.parse(main_xml).getroot()
        self.reader = vi2aixml.Reader(main_xml, vi_path)
        self.aixml = self.reader.read()
        self._index()

    # ---- indexing ----------------------------------------------------------------------------
    def _index(self):
        self.parent = {c: p for p in self.bd.iter() for c in p}
        self.defs = {}
        for e in self.bd.iter():
            if e.get("uid") is not None and e.get("class") is not None:
                self.defs.setdefault(e.get("uid"), e)
        self.diags = [e for e in self.bd.iter() if e.get("class") == "diag"]

    def diag_of(self, uid):
        """The diagram whose nodeList names this node."""
        for d in self.diags:
            nl = d.find("nodeList")
            if nl is not None and any(c.get("uid") == uid for c in nl):
                return d
        return None

    def signals(self):
        return [s for s in self.bd.iter("SL__arrayElement") if s.get("class") == "signal"]

    @staticmethod
    def sig_terms(sig):
        return [t.get("uid") for t in sig.find("termList")]

    @staticmethod
    def set_sig_terms(sig, uids):
        tl = sig.find("termList")
        for c in list(tl):
            tl.remove(c)
        for u in uids:
            ET.SubElement(tl, "SL__arrayElement", {"uid": u})
        tl.set("elements", str(len(uids)))

    def owners(self):
        """(term uid, AIXML element, terminal name, is sink) of every terminal the reader named."""
        for tu, v in self.reader.term_owner.items():
            if isinstance(v, tuple):
                yield (tu,) + v

    # ---- naming --------------------------------------------------------------------------------
    def candidates(self):
        """(AIXML element, heap node) of every deletable node, in the export's order."""
        out = []
        for el in self.aixml.iter():
            if el.tag not in ("Call", "Node") or el.get("uid") is None:
                continue
            node = self.defs.get(el.get("uid"))
            if node is None or node.find("termList") is None:
                continue
            out.append((el, node))
        return out

    @staticmethod
    def el_name(el):
        return vi2aixml_unescape(el.get("target") or el.get("_name") or "")

    def find(self, spec):
        cands = self.candidates()
        if spec.get("uid") is not None:
            hits = [c for c in cands if c[0].get("uid") == str(spec["uid"])]
            if not hits:
                other = next((el for el in self.aixml.iter() if el.get("uid") == str(spec["uid"])), None)
                if other is not None and other.tag in STRUCTURES:
                    # PCTests, 2026-12-15: a loop's uid answered nodeNotFound, which reads as a
                    # wrong uid; the uid was right and a structure is simply not this tool's
                    raise Refusal("structureNotSupported",
                                  "uid %s is a %s: only one Call or Node is deleted or inserted, never a "
                                  "structure with its subdiagrams - regenerate the VI for that"
                                  % (spec["uid"], other.get("_name") or other.tag))
                if other is not None:
                    raise Refusal("notANode", "uid %s is a %s, not a Call or Node" % (spec["uid"], other.tag))
                raise Refusal("nodeNotFound", "no Call or Node has uid %s" % spec["uid"])
        elif spec.get("name"):
            want = spec["name"]
            hits = [c for c in cands if self.el_name(c[0]) == want or
                    self.el_name(c[0]).rsplit(":", 1)[-1] == want]
            if not hits:
                raise Refusal("nodeNotFound", "no Call or Node is named %r; the diagram has %s"
                              % (want, sorted({self.el_name(c[0]) for c in cands})))
            occ = spec.get("occurrence")
            if len(hits) > 1 and occ is None:
                raise Refusal("nodeAmbiguous", "%d nodes are named %r (uids %s): pass `occurrence` or `uid`"
                              % (len(hits), want, [c[0].get("uid") for c in hits]))
            if occ is not None:
                if not 0 <= int(occ) < len(hits):
                    raise Refusal("occurrenceRange", "`occurrence` %s past the %d match(es)" % (occ, len(hits)))
                hits = [hits[int(occ)]]
        else:
            raise Refusal("badSpec", "name the node by `uid` or `name`")
        el, node = hits[0]
        if any(e.get("class") == "diag" for e in node.iter()):
            raise Refusal("structureNotSupported", "%s %s holds diagrams of its own (a structure)"
                          % (el.tag, self.el_name(el)))
        owner = self.structure_owner(node)
        if owner:
            raise Refusal("partOfStructure", "%s %s belongs to %s - it goes with the structure, "
                          "not on its own" % (el.tag, self.el_name(el), owner))
        kind = node.get("class")
        if kind not in DELETABLE or (kind == "ctlRefConst" and node.find("ddo") is None):
            raise Refusal("nodeKindNotMeasured", "%s %s is a %s node, which this tool has not been "
                          "measured to delete safely (docs/in-place-edits.md §14b)"
                          % (el.tag, self.el_name(el), kind))
        return el, node

    def structure_owner(self, node):
        """What makes `node` part of a structure, or None. Stress sweep 2026-12-15 (LabVIEW's log
        named each): an Event Structure lists its Event Data and Event Filter Nodes in
        dataNodeList/filterNodeList (`Insane Event Data Node ... list order`), and an In Place
        Element Structure's border terminal shares its element node's dco (`Unswizzle record ...
        tagName "dco"`, then LabVIEW ended). Deleting either left the structure naming a uid that
        was gone. A Feedback Node is two nodes (its hidden half lists it in lsrDCOList) and is
        refused the same way."""
        inside = {id(x) for x in node.iter()}
        mine = {x.get("uid") for x in node.iter() if x.get("uid") and x.get("class")}
        for x in self.bd.iter():
            if id(x) in inside or len(x) or x.get("class") or x.get("uid") not in mine:
                continue
            if x.tag == "attachedObject":
                continue      # a comment attached to the node: the delete detaches it
            lst = self.parent.get(x)
            holder = self.parent.get(lst) if lst is not None else None
            if x.tag == "dco":
                # x's parent is a term, in the termList of the structure that borders the node
                st = self.parent.get(holder) if holder is not None else None
                return "a border terminal of %s %s" % (st.get("class") if st is not None else "?",
                                                       st.get("uid") if st is not None else "?")
            if (lst is not None and holder is not None and lst.tag not in ("nodeList", "termList", "zPlaneList")
                    and holder.get("class") not in ("diag", "signal")):
                return "%s %s (its %s)" % (holder.get("class"), holder.get("uid"), lst.tag)
        return None

    def terminals(self, node):
        """name -> (term uid, is sink) for the node's WIRED terminals, as the reader names them."""
        mine = {t.get("uid") for t in node.find("termList")}
        wired = {t for s in self.signals() for t in self.sig_terms(s)}
        out = {}
        # names that several wired terminals share - Merge Errors' growable `error in` (PCTests,
        # 2026-12-15): the dict keeps one of them, so a bypass would drop the others' sources
        self.shared_names = set()
        for tu, el, name, sink in self.owners():
            if tu in mine and tu in wired:
                if name in out:
                    self.shared_names.add(name)
                out[name] = (tu, sink)
        return out

    # ---- delete --------------------------------------------------------------------------------
    def delete(self, spec, dry_run=False):
        el, node = self.find(spec)
        uid = node.get("uid")
        diag = self.diag_of(uid)
        if diag is None:
            raise Refusal("nodeNotFound", "node %s is in no diagram's nodeList" % uid)
        self._refuse_generated(diag)
        terms = {t.get("uid") for t in node.find("termList")}
        named = self.terminals(node)
        sigs = [s for s in self.signals() if terms & set(self.sig_terms(s))]
        src_of = {}      # our input term -> signal it sinks in
        out_of = {}      # our output term -> signal it sources
        for s in sigs:
            ts = self.sig_terms(s)
            if ts[0] in terms:
                out_of[ts[0]] = s
            for t in ts[1:]:
                if t in terms:
                    src_of[t] = s
        pairs = self._bypass_pairs(spec.get("bypass"), named)
        plan, touched, removed, new_terms = [], set(), set(), {}
        for i_name, o_name in pairs:
            i_term, o_term = named[i_name][0], named[o_name][0]
            s_in, s_out = src_of.get(i_term), out_of.get(o_term)
            if s_in is None or s_out is None:
                raise Refusal("bypassNotWired", "%r or %r is not wired" % (i_name, o_name))
            if self.type_key(i_term) != self.type_key(o_term):
                raise Refusal("bypassTypesDiffer", "%r and %r carry different types" % (i_name, o_name))
            ins = [t for t in self.sig_terms(s_in) if t != i_term]
            sinks = self.sig_terms(s_out)[1:]
            plan.append({"input": i_name, "output": o_name,
                         "source": self._end_text(ins[0]), "sinks": [self._end_text(k) for k in sinks]})
            new_terms[s_in.get("uid")] = ins + [k for k in sinks if k not in ins]
            touched.add(s_in.get("uid"))
            removed.add(s_out.get("uid"))
        left_unwired = []
        for s in sigs:
            if s.get("uid") in removed or s.get("uid") in new_terms:
                continue
            ts = self.sig_terms(s)
            if ts[0] in terms:
                if s.get("uid") not in touched:
                    left_unwired += [self._end_text(k) for k in ts[1:]]
                    removed.add(s.get("uid"))
                continue
            rest = [t for t in ts if t not in terms]
            if len(rest) < 2:
                removed.add(s.get("uid"))
            elif rest != ts:
                new_terms.setdefault(s.get("uid"), rest)
                touched.add(s.get("uid"))
        feeders = []
        for s in sigs:
            ts = self.sig_terms(s)
            if s.get("uid") in removed and ts[0] not in terms and self.is_constant(ts[0]) \
                    and sum(ts[0] in self.sig_terms(x) for x in self.signals()) == 1:
                feeders.append(ts[0])
        feeders_gone = feeders if spec.get("deleteConstants") else []
        result = {"node": {"uid": uid, "kind": el.tag, "name": self.el_name(el),
                           "bounds": node.findtext("bounds")},
                  "bypassed": plan, "sinksLeftUnwired": left_unwired,
                  "wiresRemoved": len(removed), "wiresChanged": len(touched - removed),
                  "constantsDeleted" if spec.get("deleteConstants") else "constantsLeftUnwired":
                      [self._end_text(t) for t in feeders]}
        if dry_run:
            return result
        for s in sigs:
            if s.get("uid") in new_terms and s.get("uid") not in removed:
                self.set_sig_terms(s, new_terms[s.get("uid")])
        for s in [s for s in sigs if s.get("uid") in removed]:
            lst = self.parent[s]
            lst.remove(s)
            _set_count(lst)
        result["panelLinkCounted"] = self._unlink_panel(node) or self._unlink_local(node)
        self._remove_object(uid)
        result["commentsDetached"] = self._detach_comments(uid)
        gone = set(all_uids(node))
        for t in feeders_gone:
            gone |= set(all_uids(self.defs[t]))
            self._remove_object(t)
        result["linksRemoved"] = self._remove_links(gone)
        result.update(self.route({u for u in touched - removed}))
        self.stamp()
        return result

    def _refuse_generated(self, el):
        """A diagram inside an XNode is the XNode's GENERATED code: no export shows it, LabVIEW
        regenerates it, and a node written there is one no reader sees (stress sweep 2026-12-15:
        Increment into `Error Ring.xnode`'s inner wire, `no node ... on the diagram`)."""
        p = self.parent.get(el)
        while p is not None:
            if p.get("class") == "xNode":
                raise Refusal("insideXNode", "the wire is inside XNode %s - its diagram is generated "
                              "code; edit the wire outside it" % p.get("uid"))
            p = self.parent.get(p)

    # ---- panel links ----------------------------------------------------------------------------
    @property
    def fp(self):
        if self._fp_tree is None:
            self._fp_tree = ET.parse(self.fp_path) if os.path.exists(self.fp_path) else None
        return self._fp_tree.getroot() if self._fp_tree is not None else None

    def hgrow_annex(self, fp_uid, field="hGrowNodeListLength"):
        """The annex `field` of panel object `fp_uid` (a control's ddo, or the pane) that counts
        the diagram nodes linked to it, or None. hGrowNodeListLength counts Property and Invoke
        Nodes, refListLength control reference constants (PANEL_COUNTS)."""
        fp = self.fp
        if fp is None:
            return None
        for el in fp.iter():
            if el.get("uid") == fp_uid and el.find("partsList") is not None:
                for a in el.find("partsList"):
                    if a.get("class") == "annex" and a.find(field) is not None:
                        return a.find(field)
                return None
        return None

    def panel_link_counts(self, field="hGrowNodeListLength"):
        """{panel uid: (nodes on the diagram linked to it, its annex count or None)} for every panel
        object a node is linked to or whose count is not 0, for one counter `field`."""
        classes = PANEL_COUNTS[field]
        refs = {}
        for el in self.bd.iter():
            d = el.find("ddo")
            if d is not None and d.get("uid") and len(d) == 0 and el.get("class") in classes:
                refs[d.get("uid")] = refs.get(d.get("uid"), 0) + 1
        out = {u: (n, None) for u, n in refs.items()}
        fp = self.fp
        for el in (fp.iter() if fp is not None else []):
            parts = el.find("partsList") if el.get("uid") else None
            for a in (parts if parts is not None else []):
                n = a.find(field) if a.get("class") == "annex" else None
                if n is not None:
                    if el.get("uid") in refs or int(n.text or "0"):
                        out[el.get("uid")] = (refs.get(el.get("uid"), 0), int(n.text or "0"))
                    break
        return out

    def _unlink_panel(self, node):
        """A node LINKED to a control (or the pane) is counted on the panel object, in its annex:
        a Property or Invoke Node in hGrowNodeListLength, a control reference constant in
        refListLength. LabVIEW's own delete counts it down (measured 2026-12-15, 2 -> 1); a delete
        that leaves it makes LabVIEW die on load - `fpsane.cpp: Fatal insanity` - with no dump.
        -> the panel uid counted down, or None."""
        d = node.find("ddo")
        if d is None or not d.get("uid") or len(d):
            return None
        field = next((f for f, cl in PANEL_COUNTS.items() if node.get("class") in cl), None)
        if field is None:
            return None
        a = self.hgrow_annex(d.get("uid"), field)
        if a is None and field == "refListLength":
            # a panel object whose annex has no refListLength keeps no such count: the pylabview
            # composer writes none, and LabVIEW loads its VIs (2 of 19 in the stress corpus) -
            # nothing to count down
            return None
        if a is None or int(a.text or "0") < 1:
            raise Refusal("panelLinkUnknown", "the node is linked to panel object %s, whose count of "
                          "linked nodes was not found - LabVIEW would not load the VI" % d.get("uid"))
        a.text = str(int(a.text) - 1)
        self.fp_dirty = True
        return d.get("uid")

    def _local_target(self, node):
        """The fPDCO a LOCAL variable (a gRef with no connectorTM - a global has one) belongs to:
        its terminal's dco paramIdx indexes the panel's ddoList (the reader's own mapping)."""
        if node.get("class") != "gRef" or node.find("connectorTM") is not None or self.fp is None:
            return None
        t = node.find("termList/SL__arrayElement")
        i = int(t.findtext("dco/paramIdx") or 0) if t is not None else 0
        dl = next(self.fp.iter("ddoList"), None)
        order = [e.get("uid") for e in dl] if dl is not None else []
        if i >= len(order):
            return None
        return next((e for e in self.fp.iter("SL__arrayElement")
                     if e.get("class") == "fPDCO" and e.get("uid") == order[i]), None)

    def local_counts(self):
        """{fPDCO uid: (locals on the diagram, termListLength - 1, objFlags bit 64 set)}."""
        n = {}
        for g in self.bd.iter("SL__arrayElement"):
            f = self._local_target(g) if g.get("class") == "gRef" else None
            if f is not None:
                n[f.get("uid")] = n.get(f.get("uid"), 0) + 1
        out = {}
        for f in (self.fp.iter("SL__arrayElement") if self.fp is not None else []):
            if f.get("class") == "fPDCO":
                tl = int(f.findtext("termListLength") or 1)
                out[f.get("uid")] = (n.get(f.get("uid"), 0), tl - 1,
                                     bool(int(f.findtext("objFlags") or 0) & 64))
        return out

    def _unlink_local(self, node):
        """A control's fPDCO counts its LOCAL variables: termListLength is 1 + their number, and
        objFlags bit 64 is set while there is one (41 locals in 512 VIs, 2026-12-15). LabVIEW's
        own delete of a local counts it down and clears the bit with the last one; a delete that
        left both made LabVIEW end on load, with no dump and no log line. -> the fPDCO uid."""
        f = self._local_target(node)
        if f is None:
            if node.get("class") == "gRef" and node.find("connectorTM") is None:
                raise Refusal("panelLinkUnknown", "the local variable's control was not found on the "
                              "panel - LabVIEW would not load the VI")
            return None
        tl = f.find("termListLength")
        if tl is None or int(tl.text or "1") < 2:
            raise Refusal("panelLinkUnknown", "control %s counts no local variable - LabVIEW would "
                          "not load the VI" % f.get("uid"))
        tl.text = str(int(tl.text) - 1)
        if tl.text == "1":
            fl = f.find("objFlags")
            if fl is not None:
                v = int(fl.text or "0") & ~64
                if v:
                    fl.text = str(v)
                else:
                    f.remove(fl)          # LabVIEW drops an objFlags of 0 (measured)
        self.fp_dirty = True
        return f.get("uid")

    def _has_annex(self, fp_uid):
        for el in (self.fp.iter() if self.fp is not None else []):
            if el.get("uid") == fp_uid and el.find("partsList") is not None:
                return any(a.get("class") == "annex" for a in el.find("partsList"))
        return False

    def is_constant(self, term_uid):
        t = self.defs.get(term_uid)
        return t is not None and t.find("dco") is not None and t.find("dco").get("class") == "bDConstDCO"

    def _bypass_pairs(self, bypass, named):
        if not bypass:
            return []
        pairs = self._bypass_pairs_raw(bypass, named)
        shared = sorted({i for i, _ in pairs} & getattr(self, "shared_names", set()))
        if shared:
            raise Refusal("bypassAmbiguous", "several wired inputs are named %s (a growable node such as "
                          "Merge Errors): a bypass would keep one source and drop the others' - "
                          "delete it without bypass and rewire, or regenerate" % shared)
        return pairs

    def _bypass_pairs_raw(self, bypass, named):
        if bypass == "auto":
            pairs = []
            for n, (_, sink) in named.items():
                partner = stem_partner(n) if sink else None
                if partner and partner in named and not named[partner][1]:
                    pairs.append((n, partner))
            outs = [o for _, o in pairs]
            twice = sorted({o for o in outs if outs.count(o) > 1})
            if twice:
                # two wired inputs onto one output: a bypass would give its sinks two sources
                raise Refusal("bypassAmbiguous", "%s would take more than one input (%s); name the pair "
                              "with bypass [[input, output]]" % (twice, sorted(i for i, o in pairs if o in twice)))
            if not pairs:
                raise Refusal("bypassNotFound", "no wired `X in`/`X out` pair on the node; its wired "
                              "terminals are %s" % sorted(named))
            return pairs
        pairs = []
        for p in bypass:
            if not isinstance(p, (list, tuple)) or len(p) != 2:
                raise Refusal("badSpec", "each bypass entry is [input, output]")
            for n, want_sink in ((p[0], True), (p[1], False)):
                if n not in named:
                    raise Refusal("terminalNotWired", "%r is no wired terminal of the node; its wired "
                                  "terminals are %s" % (n, sorted(named)))
                if named[n][1] != want_sink:
                    raise Refusal("terminalDirection", "%r is an %s" % (n, "input" if named[n][1] else "output"))
            pairs.append((p[0], p[1]))
        return pairs

    def _end_text(self, term_uid):
        own = self.reader.term_owner.get(term_uid)
        if not isinstance(own, tuple):
            return term_uid
        el, name, _ = own
        return "%s %s:%s" % (el.tag, el.get("uid"), self.el_name(el) + "." + name if el.tag in ("Call", "Node") else
                             vi2aixml_unescape(el.get("_name") or ""))

    def type_key(self, term_uid):
        term = self.defs.get(term_uid)
        dco = term.find("dco") if term is not None else None
        t = dco.findtext("typeDesc") if dco is not None else None
        if not t or not t.startswith("TypeID("):
            return None
        return lvheap.type_key(self.reader.b.heap_type_tree(int(t[7:-1]), snapshot=True))

    def _remove_object(self, uid):
        """Every occurrence of the object - its full definition and each bare reference."""
        for e in [e for e in self.bd.iter() if e.get("uid") == uid]:
            p = self.parent.get(e)
            if p is None:
                continue
            p.remove(e)
            _set_count(p)

    def _detach_comments(self, uid):
        out = []
        for att in self.bd.iter("SL__arrayElement"):
            if att.get("class") != "attachment":
                continue
            ao = att.find("attachedObject")
            if ao is not None and ao.get("uid") == uid:
                att.remove(ao)
                out.append(att.get("uid"))
        return out

    def _remove_links(self, uids):
        """Drop the node's uid from every link record; a record left naming nothing goes, and a
        VI-level VIVI whose callee no diagram record names any more goes with it."""
        uids = {int(u) for u in uids}
        self.bdex_drop = getattr(self, "bdex_drop", [])
        removed = []
        lbd = self.main_raw.find("LIbd")
        # only the DIAGRAM's records: a front-panel record (LIfp) counts the panel heap's uids
        for sec in (lbd.iter() if lbd is not None else []):
            for rec in list(sec):
                lists = _offset_lists(rec)
                if not lists:
                    continue
                hit = False
                for ol in lists:
                    for o in [o for o in ol if _hex(o.text) in uids]:
                        ol.remove(o)
                        hit = True
                if not hit:
                    continue
                if all(len(ol) == 0 for ol in lists):
                    if sec.tag == "BDHP":
                        self.bdex_drop.append([r for r in sec if isinstance(r.tag, str)].index(rec))
                    sec.remove(rec)
                    removed.append({"record": rec.tag, "name": self._qual(rec)})
        linked = [r for r in self.main_raw.iter() if _offset_lists(r)]
        still = {self._qual(r) for r in linked}
        lvi = self.main_raw.find("LIvi/Section")
        for rec_info in list(removed):
            q = rec_info["name"]
            if q in still:
                continue
            for holder in (lvi.iter() if lvi is not None else []):
                for r in list(holder):
                    if r.tag in ("VIVI", "PUPV", "VIPI") and self._qual(r) == q:
                        holder.remove(r)
                        removed.append({"record": r.tag, "name": q})
        # a class's own VIPI goes with the last method of it the VI names
        for holder in (lvi.iter() if lvi is not None else []):
            for r in list(holder):
                q = self._qual(r)
                if r.tag != "VIPI" or not q.endswith(CLASS_SUFFIX):
                    continue
                prefix = q[:-len(CLASS_SUFFIX)]
                if any(rec_info["name"].startswith(prefix) for rec_info in removed) and not any(
                        self._qual(x).startswith(prefix) for x in linked) and not any(
                        x is not r and x.tag == "VIPI" and self._qual(x).startswith(prefix) for x in holder):
                    holder.remove(r)
                    removed.append({"record": r.tag, "name": q})
        return removed

    @staticmethod
    def _qual(rec):
        return ":".join(s.text or "" for s in rec.findall("LinkSaveQualName/String"))

    # ---- insert --------------------------------------------------------------------------------
    def wire_end(self, end, want_sink, among=None):
        """{"uid": AIXML uid, "terminal": name} -> heap term uid (the terminal may be left out when
        the element has one wired terminal of that direction)."""
        if not isinstance(end, dict) or end.get("uid") is None:
            raise Refusal("badSpec", "a wire end is {\"uid\": ..., \"terminal\": ...}")
        uid, name = str(end["uid"]), end.get("terminal")
        hits = [(tu, n) for tu, el, n, sink in self.owners()
                if el.get("uid") == uid and sink == want_sink and (name is None or n == name)
                and (among is None or tu in among)]
        if len(hits) != 1:
            have = sorted({n for tu, el, n, sink in self.owners()
                           if el.get("uid") == uid and sink == want_sink})
            raise Refusal("terminalNotFound" if not hits else "terminalAmbiguous",
                          "element %s has %s wired %s %s; it has %s" % (
                              uid, "no" if not hits else "several", "input" if want_sink else "output",
                              repr(name) if name else "terminal", have))
        return hits[0][0]

    def term_tree(self, term_uid):
        """The type a terminal carries. A front-panel terminal's dco is a bare reference into the
        panel heap (the fPDCO), which names the type there."""
        term = self.defs.get(term_uid)
        dco = term.find("dco") if term is not None else None
        t = dco.findtext("typeDesc") if dco is not None else None
        if not t and dco is not None and len(dco) == 0 and dco.get("uid") in self.defs:
            # a bare reference to a dco defined elsewhere on the diagram (a tunnel's inner
            # terminal names its outer dco; stress sweep 2026-12-15, `typeUnknown` on 34 wires)
            t = self.defs[dco.get("uid")].findtext("typeDesc")
        if not t and dco is not None and self.reader.b.fp is not None:
            fp = next((e for e in self.reader.b.fp.iter() if e.get("uid") == dco.get("uid") and e.get("class")), None)
            t = fp.findtext("typeDesc") if fp is not None else None
        if not t or not t.startswith("TypeID("):
            raise Refusal("typeUnknown", "terminal %s names no type" % term_uid)
        return self.reader.b.heap_type_tree(int(t[7:-1]), snapshot=True)

    def insert(self, spec, compose_args=(), dry_run=False):
        wire = spec.get("wire") or {}
        src = self.wire_end(wire.get("from"), False)
        sig = next((s for s in self.signals() if self.sig_terms(s)[0] == src), None)
        if sig is None:
            raise Refusal("wireNotFound", "the source terminal feeds no wire")
        if wire.get("to") is not None:
            # a growable node repeats a name (Merge Errors' `error in`): the one on THIS wire
            snk = self.wire_end(wire.get("to"), True, among=set(self.sig_terms(sig)[1:]))
        else:
            sinks = self.sig_terms(sig)[1:]
            if len(sinks) != 1:
                raise Refusal("sinkAmbiguous", "the wire has %d sinks - name one as `wire.to`: %s"
                              % (len(sinks), [self._end_text(k) for k in sinks]))
            snk = sinks[0]
        diag = next(d for d in self.diags if sig in list(d.find("signalList") if d.find("signalList") is not None else []))
        self._refuse_generated(diag)
        what = {k: spec[k] for k in ("call", "node") if spec.get(k)}
        if len(what) != 1:
            raise Refusal("badSpec", "name what to insert: `call` (a subVI) or `node` (a primitive)")
        i_name, o_name = spec.get("input") or "error in", spec.get("output") or "error out"
        plan = {"wire": {"from": self._end_text(src), "to": self._end_text(snk)},
                "insert": what, "input": i_name, "output": o_name}
        if dry_run:
            return plan
        for _ in range(2):
            try:
                donor = self.compose_donor(what, i_name, o_name, self.term_tree(src), self.term_tree(snk),
                                           compose_args)
                break
            except Refusal as x:
                # `error in` asked, the callee says `error in (no error)` (NI's own VIs): take the ONE
                # terminal whose name is the asked one plus a parenthetical (stress sweep 2026-12-15:
                # every Clear Errors.vi insert with the default input was refused)
                fixed = closest_terminal(str(x), i_name, o_name) if x.kind == "composerRefused" else None
                if fixed is None:
                    raise
                i_name, o_name = fixed
                plan["input"], plan["output"] = i_name, o_name
        node, links, vivis = donor
        # --- types: every TypeID(n) inside the node, the donor's heap ids -> new heap ids here
        types = self.TypeAppender(self)
        for e in node.iter():
            m = lvheap.TYPEID_RE.fullmatch((e.text or "").strip())
            if m:
                e.text = "TypeID(%d)" % types.heap_id(self.donor_bundle.heap_type_tree(int(m.group(1)), snapshot=True))
        # --- uids
        top = max(int(e.get("uid")) for e in self.bd.iter() if (e.get("uid") or "").isdigit())
        muid = self.main_raw.find("MUID/Section")
        if muid is not None and (muid.get("Value") or "").isdigit():
            top = max(top, int(muid.get("Value")))
        nxt = [top]

        def alloc():
            nxt[0] += 1
            return nxt[0]
        old_uid = node.get("uid")
        mapping = lvheap.renumber(node, alloc)
        in_term = self.donor_terms[i_name]
        out_term = self.donor_terms[o_name]
        in_term, out_term = str(mapping[int(in_term)]), str(mapping[int(out_term)])
        new_uid = node.get("uid")
        # --- place: on the wire, its input terminal level with the source
        place = self.place(node, src, snk, in_term, out_term, diag)
        # --- diagram lists
        diag.find("nodeList").append(node)
        _set_count(diag.find("nodeList"))
        z = diag.find("zPlaneList")
        if z is not None:
            z.insert(0, ET.Element("SL__arrayElement", {"uid": new_uid}))
            _set_count(z)
        # --- wires: the old one now ends at the new input, a new one runs from the output on
        ts = self.sig_terms(sig)
        self.set_sig_terms(sig, [in_term if t == snk else t for t in ts])
        new_sig = ET.Element("SL__arrayElement", {"class": "signal", "uid": str(alloc())})
        tl = ET.SubElement(new_sig, "termList", {"elements": "2"})
        ET.SubElement(tl, "SL__arrayElement", {"uid": out_term})
        ET.SubElement(tl, "SL__arrayElement", {"uid": snk})
        ET.SubElement(new_sig, "state").text = "1"
        ET.SubElement(new_sig, "compressedWireTable").text = "0208"
        ET.SubElement(new_sig, "lastSignalKind").text = sig.findtext("lastSignalKind") or "266"
        sl = diag.find("signalList")
        sl.insert(list(sl).index(sig) + 1, new_sig)
        _set_count(sl)
        self.parent = {c: p for p in self.bd.iter() for c in p}
        self.defs.update({e.get("uid"): e for e in node.iter() if e.get("uid") and e.get("class")})
        # --- links
        added = []
        for rec in links:
            for o in _offsets(rec):
                o.text = "0x%04X" % mapping.get(_hex(o.text), _hex(o.text))
            self.append_link("LIbd", "BDHP", rec)
            added.append({"record": rec.tag, "name": self._qual(rec)})
        have = {(r.tag, self._qual(r)) for r in self.main_raw.iter()
                if r.find("LinkSaveQualName") is not None and not _offset_lists(r)}
        for vivi in vivis:
            if (vivi.tag, self._qual(vivi)) in have:
                continue
            td = vivi.find("TypeDesc")
            if td is not None:
                ctm = node.findtext("connectorTM")
                m = lvheap.TYPEID_RE.fullmatch((ctm or "").strip())
                td.set("TypeID", str(types.consolidated(int(m.group(1))) if m else td.get("TypeID")))
            self.append_link("LIvi", "LVIN", vivi)
            have.add((vivi.tag, self._qual(vivi)))
            added.append({"record": vivi.tag, "name": self._qual(vivi)})
        types.write()
        if muid is not None:
            muid.set("Value", str(nxt[0]))
        routes = self.route({sig.get("uid"), new_sig.get("uid")})
        self.stamp()
        plan.update({"node": {"uid": new_uid, "donorUid": old_uid, "bounds": node.findtext("bounds")},
                     "placed": place, "linksAdded": added, "typesAdded": types.added,
                     **routes, "newWire": new_sig.get("uid")})
        return plan

    def append_link(self, block, holder_tag, rec):
        sec = self.main_raw.find(block + "/Section")
        if sec is None:
            raise Refusal("noLinkBlock", "the VI has no %s block to name the new node in" % block)
        holder = sec.find(holder_tag) if sec.find(holder_tag) is not None else (sec[0] if len(sec) else None)
        if holder is None:
            raise Refusal("noLinkBlock", "the VI's %s block holds no record list" % block)
        if block == "LIbd":
            self.bdex_add = getattr(self, "bdex_add", 0) + 1
        holder.append(rec)

    def compose_donor(self, what, i_name, o_name, src_tree, snk_tree, compose_args):
        """The node to insert, composed by the composer into a scratch VI beside this one (so its
        link records are relative to the same folder): a Control of the wire's type into the node,
        the node into an Indicator. -> (node element, its LIbd records, its LIvi record or None)."""
        import contextlib, io, shutil, tempfile
        import aixml2vi
        t_in, t_out = vi2aixml.aixml_type(src_tree), vi2aixml.aixml_type(snk_tree)
        if not t_in or not t_out:
            raise Refusal("typeUnknown", "the wire's type has no AIXML spelling")
        esc = vi2aixml.escape
        if "call" in what:
            tag = '<Call target="%s"' % aixml2vi_attr(what["call"])
        else:
            tag = '<Node _name="%s"' % aixml2vi_attr(what["node"])
        doc = ('<?xml version="1.0" encoding="UTF-8"?>\n<VI _name="lvmcp_insert_donor.vi" description="donor">\n'
               '<Control _name="donor in" outputs="value:4200.value" type="%s" uid="4200" uid_parent="root" value="%s"/>\n'
               '%s inputs="%s:4200.value" outputs="%s:4201.%s" uid="4201" uid_parent="root"/>\n'
               '<Indicator _name="donor out" inputs="value:4201.%s" type="%s" uid="4202" uid_parent="root" value="%s"/>\n'
               '</VI>\n') % (aixml2vi_attr(t_in), aixml2vi_attr(vi2aixml.empty_value(src_tree)), tag,
                             aixml2vi_attr(esc(i_name)), aixml2vi_attr(esc(o_name)), aixml2vi_attr(esc(o_name)),
                             aixml2vi_attr(esc(o_name)), aixml2vi_attr(t_out), aixml2vi_attr(vi2aixml.empty_value(snk_tree)))
        # a wire of objects: the composer needs each ref{UDClassInst}'s class named, as an export
        # names it (measured 2026-12-15: an accessor into a Dequeue's object wire was refused)
        for uid, tree in (("4200", src_tree), ("4202", snk_tree)):
            names = vi2aixml.class_names(tree)
            if any(names):
                doc += '<?lvmcp classes uid="%s" names="%s"?>\n' % (uid, aixml2vi_attr("|".join(names)))
        folder = os.path.dirname(os.path.abspath(self.vi_path)) if self.vi_path else self.dir
        scratch = tempfile.mkdtemp(prefix="lvmcp_insert_")
        donor_vi = os.path.join(folder, "lvmcp insert donor %d.vi" % os.getpid())
        src_xml = os.path.join(scratch, "donor.xml")
        with open(src_xml, "w", encoding="utf-8") as f:
            f.write(doc)
        bdir = os.path.join(scratch, "bundle")
        out, err = io.StringIO(), io.StringIO()
        args = list(compose_args)
        major = self.file_major()
        parts_major = parts_release(args)
        if major and parts_major and major < parts_major and "--lv-version" not in args:
            # the node is written as this VI's own LabVIEW writes it (a VI kept for an older one)
            args += ["--lv-version", str(major)]
        try:
            with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
                code = aixml2vi.main(args + ["--keep", bdir, src_xml, donor_vi])
            if code != 0:
                raise Refusal("composerRefused", (err.getvalue() or out.getvalue()).strip())
            main = os.path.join(bdir, os.path.splitext(os.path.basename(donor_vi))[0] + ".xml")
            self.donor_bundle = lvheap.Bundle(main)
            dmain = ET.parse(main).getroot()
            dbd = ET.parse(os.path.join(bdir, os.path.splitext(os.path.basename(donor_vi))[0] + "_BDHb.xml")).getroot()
            node = next((e for e in dbd.iter() if e.get("uid") == "4201" and e.get("class")), None)
            if node is None:
                raise Refusal("composerRefused", "the donor VI holds no node 4201")
            # its terminals by name: the donor's own wires, the Control's and the Indicator's
            sigs = [s for s in dbd.iter("SL__arrayElement") if s.get("class") == "signal"]
            mine = {t.get("uid") for t in node.find("termList")}
            self.donor_terms = {}
            for s in sigs:
                ts = [t.get("uid") for t in s.find("termList")]
                if ts[0] in mine:
                    self.donor_terms[o_name] = ts[0]
                for t in ts[1:]:
                    if t in mine:
                        self.donor_terms[i_name] = t
            if set(self.donor_terms) != {i_name, o_name}:
                raise Refusal("composerRefused", "the donor's node is not wired at %r and %r" % (i_name, o_name))
            node = copy_el(node)
            mine_uids = set(all_uids(node))
            dbd_links = dmain.find("LIbd")
            links = [copy_el(r) for r in (dbd_links.iter() if dbd_links is not None else [])
                     if any(_hex(o.text) in mine_uids for o in _offsets(r))]
            names = {self._qual(r) for r in links}
            classes = {n.rsplit(":", 1)[0] + ":" for n in names if ":" in n}
            vivis = [copy_el(r) for r in dmain.findall("LIvi/Section/*/*") if not _offset_lists(r)
                     and (self._qual(r) in names or (r.tag == "VIPI" and self._qual(r).endswith(CLASS_SUFFIX)
                                                       and self._qual(r)[:-len(CLASS_SUFFIX)] in classes))]
            self.compose_report = [l for l in out.getvalue().splitlines() if l.strip()]
            return node, links, vivis
        finally:
            for p in (donor_vi,):
                if os.path.exists(p):
                    os.remove(p)
            shutil.rmtree(scratch, ignore_errors=True)

    def file_major(self):
        v = self.main_raw.find("vers/Section/Version")
        try:
            return int(v.get("Major")) if v is not None else None
        except (TypeError, ValueError):
            return None

    def object_rects(self, diag):
        """The boxes of what sits on this diagram - nodes, structures, constants, comments."""
        out = []
        for c in diag.find("zPlaneList") if diag.find("zPlaneList") is not None else []:
            e = self.defs.get(c.get("uid"))
            if e is None:
                continue
            b = e.find("bounds") if e.find("bounds") is not None else e.find("ddo/bounds")
            if b is not None and b.text:
                out.append(lvheap.parse_bounds(b.text))
        return out

    def place(self, node, src, snk, in_term, out_term, diag):
        """Put the node on the wire: its input terminal's hotpoint level with the source's, as near
        the middle between source and sink as nothing else is in the way - or, with no room, right
        of the source. Nothing else moves. `room` says whether it stands free."""
        g = wire_route.Geometry(self.bd)
        hot = wire_route.Hotpoints(PARTS)
        s_rect, k_rect = g.rect(src), g.rect(snk)
        b = lvheap.parse_bounds(node.findtext("bounds"))
        h, w = b[2] - b[0], b[3] - b[1]
        tb = None
        for t in node.find("termList"):
            if t.get("uid") == in_term:
                tb = lvheap.parse_bounds(t.findtext("dco/termBounds"))
        dy = (tb[0] + tb[2]) // 2 if tb else h // 2
        if s_rect is None or k_rect is None:
            raise Refusal("wireGeometry", "the wire's ends are not located on the diagram")
        sy, sx = hot.of(*s_rect)
        ky, kx = hot.of(*k_rect)
        gap = kx - sx
        left = sx + (gap - w) // 2 if gap >= w + 16 else sx + 16
        top = sy - dy
        others = self.object_rects(diag)

        def free(x):
            return not any(x < r and l < x + w and top < b and t < top + h for t, l, b, r in others)
        room = gap >= w + 16
        if room and not free(left):
            # beside what stands there: Clear Errors.vi covered a constant and the answer said
            # `room: true`, the gap between the ends being all it had measured (2026-12-15)
            spots = [x for x in range(sx + 8, kx - w - 7) if free(x)]
            if spots:
                left = min(spots, key=lambda x: abs(x - left))
            else:
                room = False
        lvheap.move_to(node, top, left)
        return {"top": top, "left": left, "width": w, "height": h, "room": room}

    class TypeAppender:
        """Appends types to VCTP and the heap's slice of it (DTHP), a new heap id being the next one.

        In a file LabVIEW saved the heap slice ENDS the consolidated list. In one the composer
        wrote it does not: the link types (a callee's pane in its VIVI) follow it (measured
        2026-12-15, GapTests Chain.vi: 31 consolidated types, the slice 3..30, the VIVI of
        Clear Errors.vi on 31) - and every insert into a VI we generated was refused. The new
        types go in right after the slice; the trailing ones move up by as many, and every
        reference to them outside VCTP with them (read here, before anything is added)."""

        def __init__(self, edit):
            self.e = edit
            raw = edit.main_raw
            self.sec = raw.find("VCTP/Section")
            self.top = self.sec.find("TopLevel")
            self.slice = raw.find("DTHP/Section/TypeDescSlice")
            self.shift, self.count = int(self.slice.get("IndexShift")), int(self.slice.get("Count"))
            self.end = self.shift + self.count - 1
            if self.end > len(self.top) or self.count < 0:
                raise Refusal("typeTableLayout", "the heap's types lie outside the type list")
            # references to the types after the slice, outside VCTP - each moves up on write()
            self.trailing_refs = [] if self.end == len(self.top) else [
                td for blk in raw if blk.tag != "VCTP" for td in blk.iter("TypeDesc")
                if (td.get("TypeID") or "").isdigit() and int(td.get("TypeID")) > self.end]
            # a property or invoke node names its class by that index too, as hex text (aixml2vi._om_id)
            self.trailing_om = [] if self.end == len(self.top) else [
                om for heap in (edit.bd, edit.fp) if heap is not None for om in heap.iter("oMId")
                if int(om.text or "0", 16) > self.end]
            self.table = lvheap.TypeTable.__new__(lvheap.TypeTable)
            self.table.flat = [td for td in self.sec if td.tag == "TypeDesc"]
            self.table.canon = {ET.tostring(td, encoding="unicode"): i for i, td in enumerate(self.table.flat)}
            self.table.toplevel = []
            self.first_new = len(self.table.flat)
            self.new_top = []
            self.added = 0

        def heap_id(self, tree):
            fid = self.table.register(tree)
            self.new_top.append(fid)
            return self.count + len(self.new_top)

        def consolidated(self, heap_id):
            return self.shift + heap_id - 1

        def carry_om(self, copies, bundle):
            """A property or invoke node names its class by the CONSOLIDATED index of its refnum type, as hex text (oMId): in a
            copy out of another file (`bundle`) that number is another type here, and LabVIEW answers "Invalid property"."""
            known = {}
            for om in [om for c in copies for om in c.iter("oMId")]:
                k = int((om.text or "0").strip() or "0", 16)
                if k:
                    if k not in known:
                        known[k] = self.consolidated(self.heap_id(bundle.tree(bundle.flat_of_consolidated(k), snapshot=True)))
                    om.text = "%04X" % known[k]

        def write(self):
            new_flat = self.table.flat[self.first_new:]
            base = os.path.splitext(os.path.basename(self.e.main_xml))[0]
            idx = list(self.sec).index(self.top)
            for i, el in enumerate(new_flat):
                fid = self.first_new + i
                el = copy_el(el)
                raw = el.attrib.pop("_raw", None)
                if raw is not None:
                    fn = "%s_VCTP_td%04d_%04d.bin" % (base, fid, fid)
                    with open(os.path.join(self.e.dir, fn), "wb") as f:
                        f.write(bytes.fromhex(raw))
                    el.set("File", fn)
                    if el.attrib.pop("HasLabel", None):
                        el.set("HasLabel", "1")
                else:
                    for x in el.iter():
                        if x.get("Label"):
                            x.set("Label", lvheap.lv_text(x.get("Label")))
                        if x.tag == "EnumLabel" and x.text:
                            x.text = lvheap.lv_text(x.text)
                self.sec.insert(idx + i, el)
            entries = list(self.top)
            for el in entries[self.end:]:
                self.top.remove(el)
            for fid in self.new_top:
                ET.SubElement(self.top, "TypeDesc", {"Index": "0", "FlatTypeID": str(fid)})
            for el in entries[self.end:]:
                self.top.append(el)
            for i, el in enumerate(self.top, 1):
                el.set("Index", str(i))
            n = len(self.new_top)
            for td in self.trailing_refs:
                td.set("TypeID", str(int(td.get("TypeID")) + n))
            for om in self.trailing_om:
                om.text = "%04X" % (int(om.text, 16) + n)
            self.slice.set("Count", str(self.count + n))
            self.added = n

    # ---- the verdict, read back from a rebuilt file ------------------------------------------
    def wired_pairs(self):
        """Every (source, sink) a wire joins, as _end_text names them."""
        out = set()
        for s in self.signals():
            ts = self.sig_terms(s)
            for k in ts[1:]:
                out.add((self._end_text(ts[0]), self._end_text(k)))
        return out

    def check(self, result):
        """What the edit's answer says the file now holds, read from THIS (rebuilt) bundle:
        -> {"verified": bool, "missing": [...]}"""
        missing = []
        pairs = self.wired_pairs()
        uids = {el.get("uid") for el in self.aixml.iter() if el.get("uid")}
        if "bypassed" in result:          # a delete
            if result["node"]["uid"] in uids:
                missing.append("node %s is still on the diagram" % result["node"]["uid"])
            for b in result["bypassed"]:
                for k in b["sinks"]:
                    if (b["source"], k) not in pairs:
                        missing.append("no wire %s -> %s" % (b["source"], k))
        else:                             # an insert
            new = result["node"]["uid"]
            el = next((e for e in self.aixml.iter() if e.get("uid") == new and e.tag in ("Call", "Node")), None)
            if el is None:
                missing.append("no node %s on the diagram" % new)
            else:
                me = "%s %s:%s" % (el.tag, new, self.el_name(el))
                want = [(result["wire"]["from"], me + "." + result["input"]),
                        (me + "." + result["output"], result["wire"]["to"])]
                for w in want:
                    if w not in pairs:
                        missing.append("no wire %s -> %s" % w)
                if (result["wire"]["from"], result["wire"]["to"]) in pairs:
                    missing.append("the old wire %s -> %s is still there" % (result["wire"]["from"], result["wire"]["to"]))
                if el.tag == "Call":
                    # a call with no link record loads as nothing LabVIEW survives (a DyOM left
                    # out made it vanish, 2026-12-15)
                    heap = self.defs.get(new)
                    mine = set(all_uids(heap)) if heap is not None else {int(new)}
                    if not any(_hex(o.text) in mine for r in self._bd_link_records() for o in _offsets(r)):
                        missing.append("no link record names the call %s" % new)
        # every wire the edit changed has a table for its number of ends (LabVIEW cannot load the
        # diagram otherwise, issue #254) - only those: a shape wire_tree.ends does not know on
        # another wire is LabVIEW's own
        sigs = {s.get("uid"): s for s in self.signals()}
        for w in result.get("wiresWritten", []):
            s = sigs.get(w["uid"])
            if s is None:
                missing.append("wire %s is not on the diagram" % w["uid"])
                continue
            n, table = len(self.sig_terms(s)), s.findtext("compressedWireTable")
            if n != w["ends"] or not wire_tree.fits(table, n):
                missing.append("wire %s has %d ends and a wire table for %s (%s)"
                               % (w["uid"], n, wire_tree.ends(table), table))
        # every panel object counts the nodes linked to it (LabVIEW dies on load otherwise)
        for field in PANEL_COUNTS:
            for fp_uid, (linked, counted) in sorted(self.panel_link_counts(field).items()):
                if linked != counted and not (counted is None and field == "refListLength"):
                    missing.append("panel object %s counts %s linked nodes in %s, the diagram has %d"
                                   % (fp_uid, counted, field, linked))
        for fp_uid, (locs, counted, flag) in sorted(self.local_counts().items()):
            # a VI our composer wrote before 2026-12-15 counts its locals and leaves the flag out,
            # and LabVIEW loads it - only a flag with no local left is the delete's fault
            if locs != counted or (flag and not locs):
                missing.append("control %s counts %d local variables (flag %s), the diagram has %d"
                               % (fp_uid, counted, flag, locs))
        # every diagram link record names objects that exist
        present = set(all_uids(self.bd))
        for r in self._bd_link_records():
            for o in _offsets(r):
                if _hex(o.text) not in present:
                    missing.append("%s %s names uid %s, which is on no diagram" % (r.tag, self._qual(r), o.text))
        return {"verified": not missing, "missing": missing}

    def _bd_link_records(self):
        lbd = self.main_raw.find("LIbd")
        return [r for r in (lbd.iter() if lbd is not None else []) if _offset_lists(r)]

    # ---- wires ---------------------------------------------------------------------------------
    def route(self, sig_uids):
        """The composer's routes (wire_route.py) for the wires this edit changed - every other
        wire's table stays as LabVIEW saved it. -> the answer's `wiresRouted` and `wiresWritten`.

        The router declines a wire (a fan-out with an end it cannot place to the pixel, a sink left
        of its source) and leaves its table. A wire whose NUMBER OF ENDS changed therefore gets
        a generic table for them first, which LabVIEW repairs: with the two-ended table it had, a
        wire that became a fan-out was a diagram LabVIEW could not load (issue #254, 2026-12-17)."""
        if not sig_uids:
            return {"wiresRouted": 0, "wiresWritten": []}
        sigs = [s for s in self.signals() if s.get("uid") in sig_uids]
        for s in sigs:
            n, cw = len(self.sig_terms(s)), s.find("compressedWireTable")
            if wire_tree.ends(cw.text) != n:
                cw.text = wire_tree.generic(n)
                if cw.text is None:
                    raise Refusal("wireTableUnknown", "wire %s would have %d ends, and no wire table of "
                                  "that shape is known" % (s.get("uid"), n))
        done = set()
        wire_route.route_heap(self.bd, wire_route.Hotpoints(PARTS), only=sig_uids, routed=done)
        return {"wiresRouted": len(done),
                "wiresWritten": [{"uid": s.get("uid"), "ends": len(self.sig_terms(s)),
                                  "routed": s.get("uid") in done} for s in sigs]}

    # ---- wire labels ---------------------------------------------------------------------------
    def list_wires(self):
        """Every wire the reader names the source of: source and sinks, the shown label, and the
        px of its longest horizontal run (where a label would stand)."""
        import wire_labels
        out = []
        for diag, make in wire_labels.diagrams(self.bd, PARTS):
            sigs = [s for s in diag.find("signalList") if s.get("class") == "signal"]
            dia = make() if sigs else None
            for s in sigs:
                ts = self.sig_terms(s)
                own = self.reader.term_owner.get(ts[0])
                if not isinstance(own, tuple) or own[0].get("uid") is None:
                    continue
                runs = dia.runs(s.get("uid"))
                out.append({"fromUid": own[0].get("uid"), "fromTerminal": own[1],
                            "from": self._end_text(ts[0]), "to": [self._end_text(t) for t in ts[1:]],
                            "label": wire_labels.text_of(s),
                            "straightRun": runs[0][2] - runs[0][1] if runs else 0})
        return out

    def _needless(self, sig, text, texts):
        """Why a label on this wire says nothing new, or None (the user's rule of 2026-12-22: a wire
        label is short and only where it is needed): the control, constant or by-name row at an end
        of the wire shows the same words, or another wire of the diagram carries them already."""
        same = text.casefold()
        for t in self.sig_terms(sig):
            end = self._end_text(t)
            kind, _, name = end.partition(":")
            if kind.split(" ")[0] in ("Control", "Indicator", "Constant"):
                shown = name
            elif "By Name." in name or name.startswith("Event Data Node."):
                shown = name.split(".", 1)[1]
            else:
                continue
            if shown.strip().casefold() == same:
                return "%s shows the same words at the end of the wire" % end
        return "another wire of this diagram is labelled so" if same in texts else None

    def set_wire_labels(self, spec, dry_run=False):
        """`labels`: [{"from": {"uid", "terminal"}, "text"}] - an empty text removes the label.
        All of them are resolved before the first is written. A label that finds no free spot at
        its wire is answered with `noRoom` and left out, unless `overlap` is set; so is one that
        repeats what the diagram shows there anyway (`needless`)."""
        import wire_labels
        plan, seen = [], {}
        by_source = {}
        for s in self.signals():
            by_source.setdefault(self.sig_terms(s)[0], s)
        for i, row in enumerate(spec.get("labels") or []):
            text = row.get("text")
            if not isinstance(text, str) or any(ord(c) < 0x20 for c in text):
                raise Refusal("badSpec", "labels[%d]: `text` is one line of text (empty removes the label)" % i)
            if len(text.strip()) > wire_labels.LONGEST:
                raise Refusal("textTooLong", "labels[%d]: %d characters, a wire label holds %d at most - a longer "
                              "text belongs in a diagram comment" % (i, len(text.strip()), wire_labels.LONGEST))
            src = self.wire_end(row.get("from"), False)
            sig = by_source.get(src)
            if sig is None:
                raise Refusal("wireNotFound", "labels[%d]: %s feeds no wire" % (i, self._end_text(src)))
            if sig.get("uid") in seen:
                raise Refusal("wireNamedTwice", "labels[%d] and labels[%d] name the same wire (%s)"
                              % (seen[sig.get("uid")], i, self._end_text(src)))
            seen[sig.get("uid")] = i
            plan.append((sig, src, text.strip()))
        if not plan:
            raise Refusal("badSpec", "`labels` names no wire")
        top = max(int(e.get("uid")) for e in self.bd.iter() if (e.get("uid") or "").isdigit())
        muid = self.main_raw.find("MUID/Section")
        if muid is not None and (muid.get("Value") or "").isdigit():
            top = max(top, int(muid.get("Value")))
        first = top
        makers = {id(d): make for d, make in wire_labels.diagrams(self.bd, PARTS)}
        made, answers = {}, []
        asked = {id(sig) for sig, _, _ in plan}
        texts = {}      # diagram -> the labels it keeps, those of the wires not named here included
        for s in self.signals():
            have = wire_labels.text_of(s)
            if have and id(s) not in asked:
                texts.setdefault(id(self.parent[self.parent[s]]), set()).add(have.strip().casefold())
        # a wire that gets a new text gives up the spot of its old label first
        for sig, src, text in plan:
            diag = self.parent[self.parent[sig]]
            self._refuse_generated(diag)
            dia = made.get(id(diag))
            if dia is None:
                dia = made[id(diag)] = makers[id(diag)]()
            row = {"wire": sig.get("uid"), "from": self._end_text(src),
                   "sinks": len(self.sig_terms(sig)) - 1, "before": wire_labels.text_of(sig), "text": text}
            dia.labels.pop(sig.get("uid"), None)
            if not text:
                lab = sig.find("label")
                if lab is not None and not dry_run:
                    sig.remove(lab)
                answers.append(row)
                continue
            why = None if spec.get("overlap") else self._needless(sig, text, texts.setdefault(id(diag), set()))
            if why:
                row.update({"text": row["before"] or "", "asked": text, "needless": why})
                if row["before"] is not None:
                    dia.labels[sig.get("uid")] = dia.start[sig.get("uid")]
                answers.append(row)
                continue
            spot = dia.seat(sig.get("uid"), wire_labels.width(text))
            if spot is None:
                raise Refusal("wireNotLocated", "%s: where this wire is drawn cannot be read from the file "
                              "- lay the diagram out with lvai_layout_diagram first" % row["from"])
            bounds, on_wire, room = spot
            if not room and not spec.get("overlap"):
                # a label on a node or across other wires is worse than none: named, not written
                row.update({"text": row["before"] or "", "asked": text, "noRoom": list(bounds)})
                if row["before"] is not None:
                    dia.labels[sig.get("uid")] = dia.start[sig.get("uid")]
                answers.append(row)
                continue
            texts.setdefault(id(diag), set()).add(text.casefold())
            dia.labels[sig.get("uid")] = bounds
            row.update({"bounds": list(bounds), "onWire": on_wire, "room": room})
            if not dry_run:
                new = sig.find("label") is None
                wire_labels.put(sig, text, bounds, top + 1)
                top += new
            answers.append(row)
        if not dry_run:
            if muid is not None and top > first:
                muid.set("Value", str(top))
            self.stamp()
        out = {"wireLabels": answers, "wires": len(self.signals())}
        left = sum(1 for r in answers if "noRoom" in r)
        if left:
            out["noRoom"] = left
        needless = sum(1 for r in answers if "needless" in r)
        if needless:
            out["needless"] = needless
        if all("noRoom" in r or "needless" in r for r in answers):
            out["unchanged"] = True
        return out

    def check_wire_labels(self, result):
        """The answer's labels, read from THIS (rebuilt) bundle, and no wire gone."""
        import wire_labels
        sigs = {s.get("uid"): s for s in self.signals()}
        missing = []
        if len(sigs) != result["wires"]:
            missing.append("the diagram has %d wires, %d before" % (len(sigs), result["wires"]))
        for row in result["wireLabels"]:
            s = sigs.get(row["wire"])
            have = wire_labels.text_of(s) if s is not None else None
            if s is None or (have or "") != row["text"]:
                missing.append("wire %s (%s) shows %r, not %r" % (row["wire"], row["from"], have, row["text"]))
        return {"verified": not missing, "missing": missing}

    # ---- save ----------------------------------------------------------------------------------
    def stamp(self):
        ins = self.main_raw.find("LVSR/Section/Instrument")
        if ins is not None:
            ins.set("InStBit13", "1")
            ins.set("Signature", "%032x" % random.getrandbits(128))
        guid = self.main_raw.find("RTSG/Section/Guid")
        if guid is not None:
            guid.text = "%032x" % random.getrandbits(128)

    def fix_bdex_added(self):
        add = getattr(self, "bdex_add", 0)
        sec = self.main_raw.find("BDEx/Section")
        if not add or sec is None or not sec.get("File"):
            return
        path = os.path.join(self.dir, sec.get("File"))
        data = _read(path)
        n = int.from_bytes(data[:4], "big") if len(data) >= 4 else -1
        holder = self.main_raw.find("LIbd/Section/*")
        # against the records as they are now: an edit that also REMOVES one (a call exchanged) found the count of
        # before the append and left the entry out, "error of type 200" on load (2026-12-27)
        if n <= 0 or len(data) != 4 + 4 * n or holder is None or n + add != len([r for r in holder if isinstance(r.tag, str)]):
            return      # the composer's empty form loads whatever the records
        _write(path, (n + add).to_bytes(4, "big") + data[4:] + b"\0" * (4 * add))

    def fix_bdex(self):
        """BDEx: a big-endian count and one 4-byte entry per LIbd record, in record order
        (docs/typedef-constants.md section 3c) - a count that matches neither 0 nor the records is
        "VI has an error of type 200" on load. The removed records' entries go with them."""
        drop = getattr(self, "bdex_drop", [])
        sec = self.main_raw.find("BDEx/Section")
        if not drop or sec is None or not sec.get("File"):
            return
        path = os.path.join(self.dir, sec.get("File"))
        data = _read(path)
        n = int.from_bytes(data[:4], "big") if len(data) >= 4 else -1
        if n <= 0 or len(data) != 4 + 4 * n:
            return      # the composer's empty form (count 0) loads whatever the records
        entries = [data[4 + 4 * i: 8 + 4 * i] for i in range(n)]
        # each index was taken as its record went, the ones before it gone already
        for i in drop:
            if i < len(entries):
                del entries[i]
        _write(path, len(entries).to_bytes(4, "big") + b"".join(entries))

    def save(self):
        self.fix_bdex()
        self.fix_bdex_added()
        self.bd_tree.write(self.bd_path, encoding="utf-8", xml_declaration=True)
        if self.fp_dirty:
            self._fp_tree.write(self.fp_path, encoding="utf-8", xml_declaration=True)
        ET.ElementTree(self.main_raw).write(self.main_xml, encoding="utf-8", xml_declaration=True)


def vi2aixml_unescape(s):
    import aixml2vi
    return aixml2vi.unescape(s)


def aixml2vi_attr(s):
    return (s or "").replace("&", "&amp;").replace('"', "&quot;").replace("<", "&lt;").replace(">", "&gt;")


def copy_el(e):
    import copy
    return copy.deepcopy(e)


# The heap classes delete() takes: each was deleted in the stress sweep of 2026-12-15 (512 VIs) and
# the result LOADED in LabVIEW 2026 with no crash, or - the linked ones and locals - is counted down
# as LabVIEW's own delete does and was loaded after that fix. Anything else is refused
# (nodeKindNotMeasured): a node kind no sweep has loaded may be referenced from somewhere the edit
# does not know, and LabVIEW then ends on load with no dump (docs/in-place-edits.md §14b).
DELETABLE = frozenset((
    "prim", "iUse", "dynIUse", "polyIUse", "callParentDynIUse", "callByRefNode", "statVIRef",
    "nMux", "mux", "demux", "mergeErrors", "printf", "concat", "subset", "cpdArith",
    "aBuild", "aIndx", "aReplace", "aDelete", "aInsert", "aInit",
    "propNode", "invokeNode", "eventRegNode",
    "gRef",            # a local (counted on its control) or a global variable
    "ctlRefConst",     # only a LINKED one (counted on its control); see find()
))

# the diagram nodes a panel object's annex counts (hGrowNodeListLength): linked Property and Invoke
# Nodes; a control reference constant is not counted (512 VIs, 21 linked objects, 2026-12-15)
HGROW_NODES = ("propNode", "invokeNode")
# the annex counter for each kind of linked node; a control reference constant is counted in
# refListLength (512 VIs: 17 of 19 agree, the 2 others have no annex at all; 2026-12-15)
PANEL_COUNTS = {"hGrowNodeListLength": HGROW_NODES, "refListLength": ("ctlRefConst",)}
CLASS_SUFFIX = "&#x07;&#x00;"   # a class's own VIPI, as the qualified name's last String reads
LINK_LISTS = ("LinkOffsetList", "APILinkCacheList")


def _offset_lists(rec):
    """The lists in which a link record names diagram objects by uid: LinkOffsetList (a static
    subVI, a typedef) or APILinkCacheList (a dynamic dispatch call, DyOM)."""
    return [x for x in (rec.find(t) for t in LINK_LISTS) if x is not None]


def _offsets(rec):
    return [o for x in _offset_lists(rec) for o in x.findall("Offset")]


def font_map(here_raw, there_raw, used):
    """{fontid of the other file: fontid here}. A fontid counts from the first NAMED font, past the
    section's Prop3 leading ones; a font this file lacks is added."""
    a, b = here_raw.find("FTAB/Section"), there_raw.find("FTAB/Section")
    if a is None or b is None:
        return {}
    key = lambda f: (f.findtext("Name"), f.get("Prop2"), f.get("Prop3"), f.get("Prop4"))
    la, lb = int(a.get("Prop3") or 0), int(b.get("Prop3") or 0)
    here, out = [f for f in a if f.tag == "Font"][la:], {}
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


def all_uids(el):
    return [int(e.get("uid")) for e in el.iter() if (e.get("uid") or "").isdigit()]


def _hex(t):
    try:
        return int((t or "").strip(), 16)
    except ValueError:
        return None


def parts_release(args):
    """The major version the composer's parts were cut from (--parts, else its own)."""
    parts = PARTS
    if "--parts" in args:
        parts = args[args.index("--parts") + 1]
    try:
        v = ET.parse(os.path.join(parts, "skeleton", "skeleton.xml")).getroot().find(".//vers//Version")
        return int(v.get("Major"))
    except (OSError, ET.ParseError, TypeError, ValueError, AttributeError):
        return None


def _read(path):
    with open(path, "rb") as f:
        return f.read()


def _write(path, data):
    with open(path, "wb") as f:
        f.write(data)
