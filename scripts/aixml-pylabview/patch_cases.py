# -*- coding: utf-8 -*-
"""The part of patch_edit.py that changes STRUCTURES in place (issue #336): a frame's selector, frames and tunnels that go,
frames that join an Event Structure, Event Data Nodes, and the front-panel controls an edited part names.

What a Case or Event Structure keeps per frame, and what therefore moves when one goes or joins (read off LabVIEW's own
files, 2026-12-31): `diagramList`; in the termList of every border dco one inner terminal per frame, then the outer one;
`dataNodeList` and `filterNodeList` one uid per frame (0 for none); `diagramIdx` of each EventSpec or SelectorRange;
`SelectDefaultCase`; `dIdx`, the frame on display (absent for 0), whose name stands in `selString`."""
import os
import re
import traceback
import xml.etree.ElementTree as ET

import aixml2vi
import heap_edit
import lvheap
import vi2aixml
from heap_edit import Refusal, _set_count, copy_el

un = aixml2vi.unescape
CASED = ("Case Structure", "Event Structure")
EVENT_NODES = ("Event Data Node", "Event Filter Node")
SELECT_TAGS = ("SelectDefaultCase", "SelectNRightType", "SelectRangeArray32", "SelectRangeArray64", "SelectStringArray", "SelectRangeArray",
               "SelectSelLabFlags")
# nodes that name a panel object, and the attribute they name it in
NAMING = {"Local Variable": "element", "VI Server Reference": "element", "Property Node": "link", "Invoke Node": "link"}
STUB = " Timeout "      # the selector of a donor's frame that is there for its tunnels alone
# how a control looks: nothing a reference, an event or a local variable of it depends on
LOOKS = ("conIdx", "connection", "description", "tipStrip", "caption", "captionVisible", "visible", "disabled", "format", "limits", "scale",
         "show", "hide", "buttonText")


def selector_key(text, event):
    """A frame's selector in one spelling: what a client writes and what the reader writes for the same frame are equal."""
    s = un(text or "")
    if event:
        return "; ".join(aixml2vi.event_items(s))
    items = []
    for x in aixml2vi.Composer._selector_items(s):
        m = re.fullmatch(r"(-?\d+)\.\.(-?\d+)", x)
        items += [m[1], m[2]] if m and int(m[2]) == int(m[1]) + 1 else ["Error" if x == "Error .." else x]
    return ", ".join(items if any(x.startswith("Error ") for x in items) else sorted(items))


def crashed(e):
    """A bug of ours named as a refusal, with the place: a bare KeyError told a client nothing (issue #336)."""
    at = traceback.extract_tb(e.__traceback__)[-1]
    return Refusal("internalError", "%s %s at %s:%d - please report it" % (type(e).__name__, e, os.path.basename(at.filename), at.lineno))


def together(problems):
    """One refusal that names every problem found."""
    if len(problems) == 1:
        return Refusal(*problems[0])
    return Refusal(problems[0][0], "%d parts of the edit cannot be written: %s"
                   % (len(problems), "; ".join("(%s) %s" % p for p in problems)))


def body_of(ddo):
    """The object an EVENT names for a control: a typedef's holder keeps the control proper as its part 8010."""
    for p in ddo.find("partsList") if ddo.find("partsList") is not None else []:
        if p.findtext("partID") == "8010" and p.get("uid"):
            return p
    return ddo


class Cases:
    # ---- what differs ------------------------------------------------------------------------
    def is_event(self, u):
        return self.now.el[u].get("_name") == "Event Structure"

    def frames_of(self, doc, u):
        return [c.get("uid") for c in doc.el[u] if c.tag == "CaseFrame"]

    def plan_cases(self, no):
        """self.shells and self.framed for frames whose selector changed and Event Data Nodes that are new or exchanged;
        self.gone_frames and self.gone_border for what leaves a structure that stays."""
        was, now = self.was, self.now
        self.framed, self.truly = {}, set()      # event structure -> its frames the donor holds; the frames that need their real selector
        self.gone_frames, self.gone_border = {}, []
        for u in list(self.relabelled):
            for c in now.el[u]:      # the data of its events may differ: composed anew for them
                if c.tag == "Node" and c.get("_name") in EVENT_NODES and c.get("uid") in was.el and c.get("uid") not in self.replaced:
                    self.replaced.append(c.get("uid"))
                    self.tops.append(c.get("uid"))
        for u in self.relabelled + [now.up[u] for u in self.tops if now.el[u].get("_name") in EVENT_NODES] + self.sublabels:
            if u not in now.el or now.el[u].tag != "CaseFrame" or u not in was.el:
                no("borderChanged", "an Event Data Node stands in a frame, not on %s" % u)
                continue
            if u in self.relabelled or any(self.now.up[t] == u for t in self.tops):      # a new subdiagram label needs no event
                self.truly.add(u)
            self.shells.setdefault(now.up[u], False)
        for u in [u for u in self.lost if was.el[u].tag in self.BORDER]:
            e, p = was.el[u], was.up[u]
            if e.tag == "CaseFrame" and was.el[p].get("_name") in CASED:
                self.gone_frames.setdefault(p, []).append(u)
                if not self.frames_of(now, p):
                    no("lastFrame", "%s %s keeps no frame" % (was.el[p].get("_name"), p))
                elif not self.is_event(p):
                    self.shells.setdefault(p, False)      # the values the others handle are written anew
            elif e.tag in ("Tunnel", "ShiftReg"):
                self.gone_border.append(u)
                s = was.up[p] if was.el[p].tag == "CaseFrame" else p
                halves = {c.get("uid") for f in [was.el[s]] + [x for x in was.el[s] if x.tag == "CaseFrame"] for c in f
                          if c.tag == "Tunnel" and c.get("_id") == e.get("_id")} if e.tag == "Tunnel" else set()
                left = sorted(h for h in halves if h in now.el)
                if left:
                    no("borderChanged", "tunnel %s of %s %s is gone and its other half %s is not: a tunnel goes with its element on the "
                       "structure and the one in every frame" % (u, was.el[s].get("_name"), s, ", ".join(left)))
            else:
                no("borderChanged", "%s %s is gone, which is not patched yet" % (e.tag, u))
        self.lost = [u for u in self.lost if was.el[u].tag not in self.BORDER]
        for u in self.lost:
            if was.el[u].get("_name") in EVENT_NODES and was.up[u] in now.el and was.up[u] not in self.relabelled and not any(
                    c.get("_name") == was.el[u].get("_name") for c in now.el[was.up[u]]):
                no("borderChanged", "%s %s is gone: LabVIEW keeps one in every such frame" % (was.el[u].get("_name"), u))
        for p in self.shells:
            if now.el[p].get("_name") != "Event Structure":
                continue
            fs = self.frames_of(now, p)
            tunnel = any(now.el[u].tag == "Tunnel" and p in (now.up[u], now.up.get(now.up[u])) for u in self.border)
            self.framed[p] = fs if tunnel else [f for f in fs if f not in was.el or f in self.truly or f in self.sublabels]
        # what is known already of a control that shall go: asked here so that all of it is said at once
        named = self.named_in([now.root])
        for u in self.removed:
            e = was.el[u]
            if e.tag not in ("Control", "Indicator"):
                continue
            name, what = un(e.get("_name") or ""), "%s %r" % (e.tag, un(e.get("_name") or ""))
            if e.get("conIdx") is not None:
                no("panelRemoved", "%s is a terminal of the connector pane: every caller that wires it would break" % what)
            twin = any(x.tag in ("Control", "Indicator") and un(x.get("_name") or "") == name for x in now.el.values())
            for by in named.get(name.strip(), []) if not twin else []:
                no("panelRemoved", "an event frame still handles %s (%s)" % (what, by.get("uid")) if by.tag == "CaseFrame"
                   else "%s still has a local variable (%s)" % (what, by.get("uid")) if by.get("_name") == "Local Variable"
                   else "%s still has a reference or a linked Property or Invoke Node (%s)" % (what, by.get("uid")))

    # ---- the controls an edited part names -----------------------------------------------------
    @staticmethod
    def named_in(roots):
        """{the name of a front-panel object: the elements that name it}: bound nodes, locals and event selectors."""
        out = {}
        for r in roots:
            for e in r.iter():
                if not isinstance(e.tag, str):
                    continue
                if e.tag == "CaseFrame":
                    names = [m[1] for m in (re.match(r'"(.*)"\s*:', x) for x in aixml2vi.event_items(un(e.get("selector") or ""))) if m]
                else:
                    k = NAMING.get(e.get("_name")) if e.tag == "Node" else None
                    names = [un(e.get(k))] if k and e.get(k) else []
                for n in names:
                    out.setdefault(n.strip(), []).append(e)
        return out

    def lend_controls(self, root):
        """The existing controls the donor's elements name, as bare objects on its panel. -> their uids"""
        have = {e.get("uid") for e in root.iter()}
        names, lent = self.named_in([root]), set()
        for u, e in self.now.el.items():
            if e.tag not in ("Control", "Indicator") or u in have or u not in self.was.el:
                continue
            own = un(e.get("_name") or "").strip()
            if not any(n == own or n.startswith(own + ".") for n in names):
                continue
            x = ET.Element(e.tag, {k: v for k, v in e.attrib.items() if k not in LOOKS})
            x.set("uid_parent", "root")
            for k in ("inputs", "outputs"):
                if x.get(k):
                    x.set(k, ",".join(p.partition(":")[0] + ":" for p in x.get(k).split(",")))
            root.insert(0, x)
            lent.add(u)
        return lent

    @staticmethod
    def panel_object(fp, ddo):
        return next((x for x in fp.iter("SL__arrayElement") if x.get("class") == "fPDCO" and x.find("ddo") is not None
                     and x.find("ddo").get("uid") == ddo), None)

    def lend(self):
        """{uid of a panel object in the donor: the uid of the same object here} for every existing control the donor holds."""
        d, out = self.donor, {}

        def labelled(ddo):
            by = {}
            for e in ddo.iter():
                pl = e.find("partsList")
                if e is ddo or not e.get("class") or not e.get("uid") or pl is None:
                    continue
                for p in pl:
                    if p.get("class") == "label" and p.findtext("partID") == "16" and p.findtext("textRec/text"):
                        by.setdefault((e.get("class"), p.findtext("textRec/text")), []).append(e.get("uid"))
                        break
            return by
        for u, e in self.now.el.items():
            if e.tag not in ("Control", "Indicator") or u not in self.was.el:
                continue
            a = self.panel_object(d.fp, u)
            if a is None:
                continue
            b = self.panel_object(self.fp, u)
            if b is None:
                raise Refusal("objectNotFound", "control %s is no object of its own on the panel" % u)
            x, y = a.find("ddo"), b.find("ddo")
            out[int(a.get("uid"))] = b.get("uid")
            there = labelled(y)
            for k, l in labelled(x).items():
                if len(l) == 1 and len(there.get(k, [])) == 1:
                    out[int(l[0])] = there[k][0]
            out[int(body_of(x).get("uid"))] = body_of(y).get("uid")
            out[int(x.get("uid"))] = y.get("uid")
        mine, theirs = ([e for e in fp.iter() if e.get("class") == "pane" and e.get("uid")] for fp in (self.fp, d.fp))
        if len(mine) == len(theirs) == 1:
            out[int(theirs[0].get("uid"))] = mine[0].get("uid")
        return out

    def here(self, uid):
        """The uid here of a donor's uid, or None."""
        k = int(uid)
        return str(self.map[k]) if k in self.map else self.lent.get(k)

    def name_events(self, tree):
        """`ddoUID` of each EventSpec in a copied object: a uid written as text."""
        for x in tree.iter("ddoUID"):
            v = (x.text or "0").strip()
            if v == "0":
                continue
            to = self.here(v)
            if to is None:
                raise Refusal("outsideReference", "an event names the panel object %s, which was not found here" % v)
            f = self.panel_object(self.fp, to)
            x.text = body_of(f.find("ddo")).get("uid") if f is not None else to

    def join_links(self):
        """What a new node adds to the control it names: LabVIEW counts linked nodes and references in the control's annex and
        its local variables on the fPDCO, and does not survive a count that is wrong."""
        lent = set(self.lent.values())
        order = [e.get("uid") for e in self.fp.find("root/ddoList")] if self.fp is not None and self.fp.find("root/ddoList") is not None else []
        for c in self.copies:
            for x in c.iter():
                field = next((f for f, cl in heap_edit.PANEL_COUNTS.items() if x.get("class") in cl), None)
                d = x.find("ddo") if field else None
                if d is not None and not len(d) and d.get("uid") in lent:
                    self.count_link(d.get("uid"), field)
                if x.get("class") == "gRef" and x.get("uid") in self.locals_to:
                    to = self.locals_to[x.get("uid")]
                    if to not in order:
                        raise Refusal("panelLinkUnknown", "a local variable's control was not found on the panel")
                    i, dco = order.index(to), x.find("termList/SL__arrayElement/dco")
                    at = dco.find("paramIdx")
                    if at is None and i:
                        at = ET.SubElement(dco, "paramIdx")
                    if i:
                        at.text = str(i)
                    elif at is not None:
                        dco.remove(at)
                    if x.find("label/textRec/text") is not None:      # it names the VI the control is in
                        x.find("label/textRec/text").text = '"%s"' % lvheap.lv_text(self.vi_name())
                    if to in lent:
                        f = next(e for e in self.fp.iter("SL__arrayElement") if e.get("class") == "fPDCO" and e.get("uid") == to)
                        tl, fl = f.find("termListLength"), f.find("objFlags")
                        if tl is None:
                            raise Refusal("panelLinkUnknown", "control %s counts no terminal" % to)
                        tl.text = str(int(tl.text or 1) + 1)
                        if fl is None:
                            fl = ET.Element("objFlags")
                            f.insert(0, fl)
                        fl.text = str(int(fl.text or 0) | 64)
                        self.fp_dirty = True

    def vi_name(self):
        import os
        return os.path.basename(self.vi_path)

    def count_link(self, uid, field):
        n = self.hgrow_annex(uid, field)
        if n is None:
            obj = next((e for e in self.fp.iter() if e.get("uid") == uid and e.find("partsList") is not None), None)
            annex = next((a for a in obj.find("partsList") if a.get("class") == "annex"), None) if obj is not None else None
            if annex is None:
                if field == "refListLength":
                    return      # LabVIEW keeps no such count on these
                raise Refusal("panelLinkUnknown", "panel object %s has no place that counts the nodes linked to it" % uid)
            n, pid = ET.Element(field), annex.find("partID")
            n.text = "0"
            annex.insert(list(annex).index(pid) + 1 if pid is not None else 0, n)
        n.text = str(int(n.text or 0) + 1)
        self.fp_dirty = True

    # ---- what goes -----------------------------------------------------------------------------
    def unlink(self, obj):
        for x in obj.iter():
            if x.get("class") in heap_edit.HGROW_NODES + ("ctlRefConst",):
                self._unlink_panel(x)
            elif x.get("class") == "gRef":
                self._unlink_local(x)

    def note_frames(self):
        """What a structure says of its frames by their place, read before any frame or node goes."""
        self.old_frames, self.old_nodes, self.shown = {}, {}, {}
        for u in set(self.gone_frames) | set(self.shells):
            s = self.defs.get(u)
            if s is None or s.get("class") not in ("select", "eventStruct"):
                continue
            fs = self.old_frames[u] = [f.get("uid") for f in s.find("diagramList")]
            for tag in ("dataNodeList", "filterNodeList"):
                if s.find(tag) is not None:
                    self.old_nodes[u, tag] = {f: e.get("uid") for f, e in zip(fs, s.find(tag))}
            self.shown[u] = min(int(s.findtext("dIdx") or 0), len(fs) - 1)

    def take_frames(self):
        for u, frames in self.gone_frames.items():
            s = self.defs[u]
            for f in frames:
                d = self.defs.get(f)
                if d is None or d.get("class") != "diag":
                    raise Refusal("objectNotFound", "frame %s is not in the file" % f)
                self.unlink(d)
                own = {x.get("uid") for x in d.iter() if x.get("uid") and x.get("class")}
                for t in self.srn(d).find("termList"):
                    q = t.find("dco")
                    if q is not None and not q.get("class") and q.get("uid") in self.defs and q.get("uid") not in own:
                        l = self.defs[q.get("uid")].find("termList")
                        for e in [e for e in l if e.get("uid") == t.get("uid")]:
                            l.remove(e)
                        _set_count(l)
                self._remove_object(f)
                self._remove_links(own)
            if s.find("diagramList") is not None:
                _set_count(s.find("diagramList"))
        if self.gone_frames:
            self.reindex()

    def take_border(self):
        """Tunnels and shift registers off the structures that stay: the outer terminal with its dco, one inner terminal per
        frame, and the structure's lists."""
        if not self.gone_border:
            return
        mine = {e.get("uid") for u in self.gone_border for e in self.was.el[u].iter()}
        terms = {t for t, v in self.reader.term_owner.items() if isinstance(v, tuple) and v[0].get("uid") in mine and t in self.defs}
        dcos = {y.get("uid") for t in terms for q in [self.defs[t].find("dco")] if q is not None and q.get("class") for y in q.iter()
                if y.get("class") and y.tag in ("dco", "rsrDCO")}
        for t, e in self.defs.items():      # a condition terminal hangs on its tunnel, an inner terminal names the dco
            q = e.find("dco") if e.get("class") == "term" else None
            if q is not None and (not q.get("class") and q.get("uid") in dcos or q.find("lpTunDCO") is not None and q.find("lpTunDCO").get("uid") in dcos):
                terms.add(t)
                if q.get("class"):
                    dcos.add(q.get("uid"))
        for t in terms:
            self._remove_object(t)
        for q in dcos:
            self._remove_object(q)
        self.reindex()

    # ---- what stands in for a source that stays --------------------------------------------------
    def type_tunnels(self, root, home, n, tail):
        """An output tunnel that is there and that no frame of the donor wires has no type there: a stand-in feeds it in a frame
        that is not copied - one that exists, else a spare one at the end (self.spare). -> the last uid used"""
        self.spare = {}
        for u in self.shells:
            x = home.get(u)
            frames = [f for f in x if f.tag == "CaseFrame"] if x is not None else []
            if not frames:
                continue
            for t in [t for t in x if t.tag == "Tunnel" and t.get("outputs") and t.get("uid") in self.was.el]:
                halves = {f.get("uid"): h for f in frames for h in f if h.tag == "Tunnel" and h.get("_id") == t.get("_id")}
                if any((h.get("inputs") or "").partition(":")[2] for h in halves.values()):
                    continue
                at = next((f for f in halves if f in self.was.el), self.spare.get(u))
                if at is None:
                    if x.get("_name") != "Event Structure" or any(self.now.el[b].tag == "Tunnel" for b in self.border):
                        continue
                    n += 1
                    at = self.spare[u] = str(n)
                    home[at] = ET.SubElement(x, "CaseFrame", {"uid": at, "uid_parent": u, "selector": STUB})
                    for h in [h for h in frames[0] if h.tag == "Tunnel"]:
                        n += 1
                        k = "outputs" if h.get("outputs") is not None else "inputs"
                        ET.SubElement(home[at], "Tunnel", {"_id": h.get("_id"), "uid": str(n), "uid_parent": at, k: "value:"})
                tree = self.term_tree(self.term((t.get("uid"), "value", 0), False))
                kind = vi2aixml.aixml_type(tree)
                if not kind:
                    continue
                n += 1
                net = "lvmcp.type.%d" % n
                if any(vi2aixml.class_names(tree)):
                    tail.append('<?lvmcp classes uid="%d" names="%s"?>' % (n, aixml2vi.html.escape("|".join(vi2aixml.class_names(tree)))))
                next(h for h in home[at] if h.tag == "Tunnel" and h.get("_id") == t.get("_id")).set("inputs", "value:" + net)
                e = {"_name": "lvmcp in %d" % n, "type": kind, "uid": str(n), "value": vi2aixml.empty_value(tree), "outputs": "value:" + net}
                if kind.startswith("ref{"):
                    n = self.carry(root, home, at, e, net, n)
                else:
                    home[at].append(ET.Element("Constant", dict(e, uid_parent=at)))
        return n

    def carry(self, root, home, at, kind, net, n):
        """A wire no constant can stand in for (a refnum) into the donor's frame or loop `at`: a control on the top level and an
        input tunnel through every structure on the way. -> the last uid used"""
        up = {c: p for p in root.iter() for c in p}
        way, e = [], home[at]
        while e is not root:
            if e.tag == "Structure":
                way.insert(0, e)
            e = up[e]
        inside = lambda s: next((f for f in way_frames if up[f] is s), None)
        way_frames, e = [], home[at]
        while e is not root:
            if e.tag == "CaseFrame":
                way_frames.append(e)
            e = up[e]
        last = "lvmcp%d.0" % n
        root.insert(0, ET.Element("Control", dict(kind, uid_parent="root", outputs="value:" + last)))
        for i, s in enumerate(way):
            to = net if s is way[-1] else "lvmcp%d.%d" % (kind_uid(kind), i + 1)
            n += 1
            tid = "In%d" % n      # behind the document's own, whatever their numbers
            t = ET.Element("Tunnel", {"_id": tid, "uid": str(n), "uid_parent": s.get("uid"), "inputs": "value:" + last})
            s.insert(0, t)
            if inside(s) is None:
                t.set("outputs", "value:" + to)
            else:
                for f in [f for f in s if f.tag == "CaseFrame"]:
                    n += 1
                    f.insert(0, ET.Element("Tunnel", {"_id": tid, "uid": str(n), "uid_parent": f.get("uid"),
                                                      "outputs": "value:" + (to if f is inside(s) else "")}))
            last = to
        return n

    # ---- what a structure says of its frames -----------------------------------------------------
    def write_cases(self):
        """Selectors, by the frames' final places. Before a control goes: a changed selector may have named it."""
        for u in self.old_frames:
            now = self.frames_of(self.now, u)
            if now == self.old_frames[u] and not any(f in self.truly for f in now):
                continue
            s, x = self.defs[u], self.donor.defs.get(u) if self.donor is not None and u in self.shells else None
            mine = {self.donor.called.get(f.get("uid"), f.get("uid")): i for i, f in enumerate(x.find("diagramList"))} if x is not None else {}
            if s.get("class") == "eventStruct":
                self.write_events(u, s, x, now, mine)
            else:
                self.write_select(u, s, x, now, mine)
            self.show(u, s, now)

    def write_events(self, u, s, x, now, mine):
        specs = s.find("EventNodeEvents")
        if specs is None:
            raise Refusal("borderChanged", "Event Structure %s keeps its events in compiled code (a file of an old LabVIEW)" % u)
        at = lambda e: int(e.findtext("diagramIdx") or 0)
        rows = []
        for i, f in enumerate(now):
            if f in self.truly or f not in self.was.el:
                got = [copy_el(e) for e in x.find("EventNodeEvents") if at(e) == mine[f]]
                for e in got:
                    self.name_events(e)
            else:
                got = [e for e in specs if at(e) == self.old_frames[u].index(f)]
            rows += [(i, e) for e in got]
        for e in list(specs):
            specs.remove(e)
        for i, e in rows:
            k = e.find("diagramIdx")
            if k is None:
                k = ET.Element("diagramIdx")
                e.insert(0, k)
            k.text = str(i)
            specs.append(e)
        _set_count(specs)

    def write_select(self, u, s, x, now, mine):
        if x is None:
            raise Refusal("objectNotFound", "structure %s was not composed" % u)
        to = {i: now.index(f) for f, i in mine.items()}
        for tag in SELECT_TAGS:
            old, new = s.find(tag), x.find(tag)
            if new is not None:
                new = copy_el(new)
                for r in new.iter("diagramIdx"):
                    r.text = str(to[int(r.text or 0)])
                if tag == "SelectDefaultCase" and int(new.text or "0", 16) != 0xFF:
                    new.text = "%02X" % to[int(new.text or "0", 16)]
            if old is not None and new is not None:
                s[list(s).index(old)] = new
            elif new is not None and tag != "SelectSelLabFlags":
                at = next((i for i, c in enumerate(s) if c.tag in ("SelectNRightType", "SelectRangeArray32", "SelectRangeArray64")), len(s))
                s.insert(at, new)
            elif old is not None and tag != "SelectSelLabFlags":
                s.remove(old)
        a, b = (next(t for t in y.find("termList") if t.find("dco").get("class") == "caseSel") for y in (s, x))
        ta, tb = self.term_tree(a.get("uid")), self.donor.term_tree(b.get("uid"))
        if vi2aixml.aixml_type(ta) != vi2aixml.aixml_type(tb):      # another type is wired to it now
            a.find("dco/typeDesc").text = "TypeID(%d)" % self.types.heap_id(tb)

    def show(self, u, s, now):
        """The frame on display stays, or its neighbour takes its place; the selector's label names it."""
        old = self.old_frames[u]
        was = old[self.shown[u]]
        i = now.index(was) if was in now else min(self.shown[u], len(now) - 1)
        d = s.find("dIdx")
        if d is None and i:
            d = ET.Element("dIdx")
            s.insert(list(s).index(s.find("diagramList")), d)
        if d is not None:
            d.text = str(i)
        text = s.find("selString/textRec/text")
        if text is None or was in now and i == self.shown[u] and was not in self.truly:
            return
        sel, comp = un(self.now.el[now[i]].get("selector") or ""), aixml2vi.Composer
        if s.get("class") == "eventStruct":
            kind, name = "event", "[%d] %s" % (i, sel.strip())
        else:
            tree = aixml2vi.typedef_inner(self.donor.term_tree(next(
                t.get("uid") for t in self.donor.defs[u].find("termList") if t.find("dco").get("class") == "caseSel")))
            kind = "enum" if aixml2vi.is_enum(tree) else "error" if tree.get("Type") == "Cluster" else None
            its = comp._selector_items(sel)
            name = comp._case_label_text(kind, [comp._case_item(y) for y in its] if kind == "enum" else ["Error" if y == "Error .." else y for y in its])
        text.text = '" %s "' % lvheap.lv_text(name)
        b, q = s.find("bounds"), s.find("selString/bounds")
        if b is not None and q is not None:
            t, l, bt, r = lvheap.parse_bounds(b.text)
            o = lvheap.parse_bounds(q.text)
            q.text = lvheap.fmt_bounds(comp.case_label_bounds(name, r - l, kind, o[2] - o[0]))

    def write_event_nodes(self):
        """dataNodeList and filterNodeList, once every node stands where it belongs."""
        for (u, tag), old in self.old_nodes.items():
            s, now = self.defs[u], self.frames_of(self.now, u)
            name = EVENT_NODES[tag == "filterNodeList"]
            x = self.donor.defs.get(u) if self.donor is not None and u in self.shells else None
            theirs = {self.donor.called.get(f.get("uid"), f.get("uid")): e.get("uid")
                      for f, e in zip(x.find("diagramList"), x.find(tag))} if x is not None else {}
            uids = []
            for f in now:
                new = next((self.made[c.get("uid")].get("uid") for c in self.now.el[f] if c.get("_name") == name and c.get("uid") in self.made), None)
                if f not in self.was.el:
                    v = theirs.get(f, "0")
                    new = "0" if v == "0" else self.here(v)
                elif new is None:
                    new = self.extra_nodes.get((f, tag), old.get(f, "0"))
                    if new not in self.defs:
                        new = "0"      # the filter node of a frame that filters nothing any more
                uids.append(new)
            l = s.find(tag)
            for e in list(l):
                l.remove(e)
            for v in uids:
                ET.SubElement(l, "SL__arrayElement", {"uid": v})
            _set_count(l)

    def write_sublabels(self):
        """The label of a frame's subdiagram (`label=` of a CaseFrame): the text exchanged, the label gone, or a new one."""
        for u in self.sublabels:
            d, new = self.defs[u], self.now.el[u].get("label")
            z = d.find("zPlaneList")
            old = next((o for o in z if o.get("class") == "label" and o.findtext("partID") == "8024"), None)
            if new is None:
                if old is not None:
                    z.remove(old)
            elif old is not None:
                old.find("textRec/text").text = '"%s"' % lvheap.lv_text(un(new).replace("\r\n", "\n"))
                runs = old.find("textRec/fr")
                for r in list(runs)[1:] if runs is not None else []:      # they count the old text's characters
                    runs.remove(r)
                if runs is not None:
                    _set_count(runs)
            else:
                lab = self.new_sublabels[u]
                s = self.parent[self.parent[d]]
                (bt, bl, _, _), (ct, cl, _, cr) = (lvheap.parse_bounds(s.findtext(k)) for k in ("bounds", "contRect"))
                h = lvheap.parse_bounds(lab.findtext("bounds"))
                lab.find("bounds").text = lvheap.fmt_bounds((ct - bt, cl - bl, ct - bt + h[2] - h[0], cr - bl))
                z.append(lab)
            _set_count(z)


def kind_uid(kind):
    return int(kind["uid"])
