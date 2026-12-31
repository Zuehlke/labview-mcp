# -*- coding: utf-8 -*-
"""An AIXML EDIT written into the ORIGINAL file: only what differs between the export and the edited document is changed.

    python -I patch_edit.py <vi> <export.xml> <edited.xml> <out.vi> [composer args...]

A regeneration loses whatever the export does not carry. Here every object the edit does not name keeps its uid, place,
look and wires, and a VI the composer refuses is edited all the same as long as the CHANGED part composes.

- the two documents are compared by uid: elements added, removed, replaced, and nets whose ends differ;
- the added and replaced elements are composed into a scratch VI (the donor) beside the edited one, a Control of the
  wire's type standing in for each source that stays where it is;
- their heap objects move over: uids renumbered, types and link records appended (heap_edit.py, docs/in-place-edits.md);
- the wires whose ends differ are written anew, and routed.

Frames, selectors, tunnels that go and references to controls that are there: patch_cases.py.

Refuses (exit 2, `CANNOT PATCH (<kind>): ...`) what it cannot carry; nothing is written then. The caller may regenerate."""
import collections
import json
import os
import re
import shutil
import sys
import tempfile
import xml.etree.ElementTree as ET

HERE = os.path.dirname(os.path.abspath(__file__))
if HERE not in sys.path:
    sys.path.insert(0, HERE)
import aixml2vi  # noqa: E402
import heap_edit  # noqa: E402
import patch_cases  # noqa: E402
import lvheap  # noqa: E402
import vi2aixml  # noqa: E402
import wire_route  # noqa: E402
from heap_edit import Refusal, _set_count, copy_el  # noqa: E402

PARTS = heap_edit.PARTS
un = aixml2vi.unescape
# attributes that name nets beside inputs/outputs: attribute -> (the reader's terminal name, is it a sink)
NETS = {"count": ("#count", False), "maxin": ("#maxin", True), "maxout": ("#maxout", False), "selectin": ("#selectin", True),
        "selectout": ("#selectout", False), "cond": ("#cond", True), "timeoutin": ("#timeoutin", True),
        "workersin": ("#workersin", True), "workersout": ("#workersout", False)}
BORDER = ("Tunnel", "ShiftReg", "Left", "Right", "CaseFrame", "Condition")      # parts of a structure, no objects of a diagram
SHELLS = ("While Loop", "For Loop", "Case Structure", "Event Structure")      # the structures whose border this writes to
GAP = 16
# a pane terminal's kind: the bit on its control, the bit in the two pane types (pylv-conpane.py says where from)
WRAPPER = {"required": 0x80, "recommended": 0x200, "optional": 0}
SLOT = {"required": 0x1000, "recommended": 0x800, "optional": 0}


def ports(el, attr):
    """[(terminal, net)] of an inputs/outputs attribute, names unescaped."""
    out = []
    for p in (el.get(attr) or "").split(","):
        n, c, net = p.partition(":")
        if c:
            out.append((un(n), net))
    return out


class Doc:
    """One AIXML document: elements by uid, and its nets as (source end, sink ends); an end is (uid, terminal, k-th of it)."""

    def __init__(self, source):
        """source: a file, or the root element of a document read already (which has no trailers)."""
        if isinstance(source, ET.Element):
            self.text, self.root = "", source
        else:
            with open(source, encoding="utf-8") as f:
                self.text = f.read()
            self.root = ET.fromstring(self.text)
        self.tail = re.findall(r"<\?lvmcp .*?\?>", self.text[self.text.rindex("</VI>") if "</VI>" in self.text else 0:], re.S)
        self.el, self.up = {}, {}
        self.nets = {}
        self.owner = {c: p for p in self.root.iter() for c in p}
        for e in self.root.iter():
            u = e.get("uid")
            if u is None or not isinstance(e.tag, str):
                continue
            if u in self.el:
                raise Refusal("duplicateUid", "uid %s is there twice" % u)
            self.el[u] = e
            self.up[u] = self.owner[e].get("uid") or "root"
            for attr, sink in (("inputs", True), ("outputs", False)):
                seen = collections.Counter()
                for n, net in ports(e, attr):
                    self._end(net, (u, n, seen[n]), sink)
                    seen[n] += 1
            for attr, (n, sink) in NETS.items():
                if e.get(attr) and not (e.tag == "Tunnel" and attr == "cond" and e.get(attr) == "true"):
                    self._end(e.get(attr), (u, n, 0), sink)

    def _end(self, net, end, sink):
        if net:
            s = self.nets.setdefault(net, [None, []])
            if sink:
                s[1].append(end)
            elif s[0] is None:
                s[0] = end
            else:
                raise Refusal("netTwoSources", "net %s has two sources" % net)

    def wires(self):
        """{source end: [sink ends]}"""
        out = {}
        for net, (src, sinks) in self.nets.items():
            if sinks and src is not None:
                out[src] = sinks
        return out

    def loose(self):
        """{net: sinks} of the nets the export names no source of (a Dynamic event output into a tunnel): left as they are."""
        return {net: sorted(k) for net, (src, k) in self.nets.items() if src is None and k}

    def cut(self, gone):
        """Takes the inputs off the nets whose source (`gone`: {net: source end}) went with this edit: wires left loose. -> the inputs"""
        out = []
        for net in [n for n in self.loose() if n in gone]:
            for u, name, _ in self.nets.pop(net)[1]:
                e = self.el[u]
                out.append("%s of %s %s" % (name, e.get("_name") or e.tag, u))
                if e.get("inputs"):
                    e.set("inputs", ",".join(p.partition(":")[0] + ":" if p.partition(":")[2] == net else p for p in e.get("inputs").split(",")))
                for a in NETS:
                    if e.get(a) == net:
                        e.set(a, "")
        return out

    def names(self, u):
        """The terminals an element lists, net or not."""
        e = self.el[u]
        return [[n for n, _ in ports(e, a)] for a in ("inputs", "outputs")] + sorted(a for a in NETS if e.get(a) is not None)

    def rest(self, u):
        """Every attribute that is neither a net nor the element's place."""
        out = {k: v for k, v in self.el[u].attrib.items() if k not in NETS and k not in ("inputs", "outputs", "uid", "uid_parent")}
        for k in ("target", "instance", "comment"):      # `X.lvclass:Y.vi` and `X.lvclass\3AY.vi` are one callee: the server writes the second
            if k in out:
                out[k] = un(out[k])
        if "_id" in out:      # In2 is the second input: a number that moves when a tunnel before it goes
            out["_id"] = re.sub(r"\d+$", "", out["_id"])
        if "selector" in out and self.el[u].tag == "CaseFrame":
            out["selector"] = patch_cases.selector_key(out["selector"], self.el[self.up[u]].get("_name") == "Event Structure")
        return out


class Patch(patch_cases.Cases, heap_edit.DiagramEdit):
    called = {}      # of a donor: its element uids -> the document's
    BORDER = BORDER

    def ends(self):
        """(uid, terminal, k) -> heap term uid, as the reader names them."""
        if not hasattr(self, "_ends"):
            self._ends = {}
            order = {}
            twins = self.reader.clfn_dropped()      # a Call Library Function Node's return value has two terminals, one listed
            for tu in self.reader.term_owner.order:
                v = self.reader.term_owner.get(tu)
                if isinstance(v, tuple) and v[0].get("uid") and tu not in twins:
                    lst = order.setdefault((self.called.get(v[0].get("uid"), v[0].get("uid")), v[1], bool(v[2])), [])
                    if tu not in lst:
                        lst.append(tu)
            for el, given in list(self.reader.ordered_inputs.values()):
                by = {}
                for tu, n in given:
                    by.setdefault(n, []).append(tu)
                for n, l in by.items():
                    order[(self.called.get(el.get("uid"), el.get("uid")), n, True)] = l
            for (u, n, sink), l in order.items():
                for k, tu in enumerate(l):
                    self._ends[(u, n, k, sink)] = tu
        return self._ends

    def term(self, end, sink):
        t = self.ends().get(end + (sink,))
        if t is None:
            raise Refusal("terminalNotFound", "%s %r of element %s is not in the file"
                          % ("input" if sink else "output", end[1], end[0]))
        return t

    def term_tree(self, term_uid):
        """The type on the wire: INSIDE an indexing tunnel it is the element's (innerLpTunDCO), not the array's."""
        t = self.defs.get(term_uid)
        q = t.find("dco") if t is not None else None
        if q is not None and not q.get("class") and q.get("uid") in self.defs:
            inner = self.defs[q.get("uid")].findtext("innerLpTunDCO/typeDesc")
            if inner:
                return self.reader.b.heap_type_tree(int(lvheap.TYPEID_RE.fullmatch(inner.strip()).group(1)), snapshot=True)
        return super().term_tree(term_uid)

    def diag_around(self, uid):
        e = self.defs.get(uid)
        while e is not None and e.get("class") != "diag":
            e = self.parent.get(e)
        if e is None:
            raise Refusal("diagramNotFound", "object %s lies on no diagram" % uid)
        return e

    def reindex(self):
        self.parent = {c: p for p in self.bd.iter() for c in p}
        self.defs = {}
        for e in self.bd.iter():
            if e.get("uid") is not None and (e.get("class") is not None):
                self.defs.setdefault(e.get("uid"), e)
        self.diags = [e for e in self.bd.iter() if e.get("class") == "diag"]

    # ---- what differs ------------------------------------------------------------------------
    def plan(self, was, now):
        """What differs, by uid. Everything that cannot be written is collected and refused TOGETHER: one refusal per call
        cost a client one round per problem (issue #336)."""
        self.was, self.now = was, now
        problems = []

        def no(kind, message):
            if (kind, message) not in problems:
                problems.append((kind, message))
        # what the reader says about the linked files changes with THEIR dates: no part of the document
        said = lambda t: re.match(r"<\?lvmcp (linkcheck|typedef|subvi)\b", t)
        lone = [t for t in now.tail if t not in was.tail and not said(t)]
        gone = [t for t in was.tail if t not in now.tail and not said(t)]
        if lone:
            no("trailerChanged", "a trailer after </VI> differs: %s" % lone[0][:120])
        self.notes = ["the document lacks %d of the export's lines after </VI>; the VI keeps what they say" % len(gone)] if gone else []
        a, b = dict(was.root.attrib), dict(now.root.attrib)
        self.description = None if a.get("description") == b.get("description") else un(b.get("description") or "")
        diff = sorted(k for k in set(a) | set(b) if a.get(k) != b.get(k) and k not in ("description", "_name"))
        if diff:
            no("viAttribute", "%s of <VI> differs, which is not patched yet" % ", ".join(diff))
        self.added = [u for u in now.el if u not in was.el]
        self.removed = [u for u in was.el if u not in now.el]
        cut = now.cut({n: s[0] for n, s in was.nets.items() if s[0] is not None and s[0][0] in set(self.removed)})
        if cut:
            self.notes.append("what fed these is gone, so they are unwired now: " + ", ".join(cut))
        kept = lambda doc, other: {n: [k for k in l if k[0] in other.el] for n, l in doc.loose().items() if any(k[0] in other.el for k in l)}
        if kept(was, now) != kept(now, was) or any(k[0] not in was.el for l in now.loose().values() for k in l):
            no("netNoSource", "a net without a source differs: %s" % sorted(set(map(str, now.loose())) ^ set(map(str, was.loose())))[:3])
        self.replaced, self.values, self.named, self.relabelled, self.sublabels = [], [], [], [], []
        for u in now.el:
            if u not in was.el:
                continue
            a, b = was.el[u], now.el[u]
            if was.up[u] != now.up[u]:
                no("moved", "%s %s has another parent" % (b.tag, u))
                continue
            ra, rb = was.rest(u), now.rest(u)
            diff = sorted(k for k in set(ra) | set(rb) if ra.get(k) != rb.get(k))
            if "nodeLabel" in diff:      # the name it shows, not what it is
                diff.remove("nodeLabel")
                self.named.append(u)
            if a.tag == b.tag == "CaseFrame" and now.el[now.up[u]].get("_name") in patch_cases.CASED:
                if "label" in diff:
                    diff.remove("label")
                    self.sublabels.append(u)
                if "selector" in diff:
                    diff.remove("selector")
                    self.relabelled.append(u)
            same = a.tag == b.tag and not diff and self.grown(was.names(u), now.names(u)) is None
            if same:
                continue
            if a.tag == b.tag == "Constant" and diff == ["value"] and self.grown(was.names(u), now.names(u)) is None and self.array_dco(u) is not None:
                self.values.append(u)
            elif b.tag == "Constant" or (b.tag in ("Node", "Call", "FixedConst", "FreeLabel") and a.tag == b.tag):
                self.replaced.append(u)
            elif b.tag in ("Control", "Indicator") and diff and set(diff) <= {"value", "items", "description", "buttonText"} and self.grown(was.names(u), now.names(u)) is None:
                self.values.append(u)
            elif b.tag in ("Control", "Indicator") and not diff:
                continue
            else:
                no("elementChanged", "%s %s (%s): %s differs, which is not patched yet"
                   % (b.tag, u, b.get("_name") or b.get("_id") or "", ", ".join(diff) or "its terminals"))
        # only the outermost of new elements: what lies inside a new structure comes with it
        new = set(self.added)
        self.tops = [u for u in self.added if now.up[u] not in new] + self.replaced
        self.border = [u for u in self.tops if now.el[u].tag in BORDER]
        self.tops = [u for u in self.tops if u not in self.border]
        self.shells = {}      # existing structure whose border or frames change -> does it get a frame
        for u in self.border:
            e, p = now.el[u], now.up[u]
            if now.el[p].tag == "CaseFrame":
                p = now.up[p]
            if e.tag not in ("Tunnel", "ShiftReg", "CaseFrame") or p not in was.el or now.el[p].get("_name") not in SHELLS:
                no("borderChanged", "%s %s joins %s %s, which is not patched yet"
                   % (e.tag, u, now.el[p].get("_name") or now.el[p].tag, p))
                continue
            self.shells[p] = self.shells.get(p, False) or e.tag == "CaseFrame"
        old = set(self.removed)
        self.lost = [u for u in self.removed if was.up[u] not in old]
        self.plan_cases(no)
        if problems:
            raise patch_cases.together(problems)

    def array_dco(self, u):
        """The data object of a plain array constant, or None. Its value is one field, so a new value is written there and the
        constant keeps its look; exchanged, a vertical one lay flat and its index display was gone."""
        t = next((self.defs.get(t) for (x, n, k, s), t in self.ends().items() if x == u), None)
        dco = t.find("dco") if t is not None else None
        return dco if dco is not None and dco.find("ConstValue") is not None and dco.find("ddo") is not None and dco.find("ddo").get("class") == "indArr" else None

    @staticmethod
    def grown(a, b):
        """None when the terminals are the same; a terminal that is only listed now, unwired before, counts as the same."""
        if a[2:] != b[2:]:
            return "nets"
        for x, y in zip(a[:2], b[:2]):
            if collections.Counter(x) != collections.Counter(y):
                return "terminals"
        return None

    def within(self, u):
        """u and everything inside it in the edited document."""
        return {e.get("uid") for e in self.now.el[u].iter() if e.get("uid")}

    # ---- the donor ---------------------------------------------------------------------------
    def compose(self, args):
        """The tops composed into a scratch VI beside this one -> self.donor, its reader included."""
        outer = self.tops + self.border + self.values
        inner = set().union(*[self.within(u) for u in outer]) if outer else set()
        self.inner = inner
        now, tail, n = self.now, [], 900000
        root = ET.Element("VI")
        home = {"root": root}      # where the donor holds an existing diagram: a shell's frame, else its top level
        self.new_panel = [u for u in now.el if u in inner and u not in self.was.el and now.el[u].tag in ("Control", "Indicator")]

        def bare(e):
            return ET.Element(e.tag, dict(e.attrib))

        def shell(u):
            if u in home:
                return
            e, p = now.el[u], now.up[u]
            if p != "root" and now.el[p].tag == "CaseFrame" and now.up[p] in self.shells:
                shell(now.up[p])
            elif p in self.shells:
                shell(p)
            x = home[u] = bare(e)
            home.get(p, root).append(x)
            x.set("uid_parent", p if p in home else "root")
            every = self.shells[u]
            if u in self.framed:      # an Event Structure waits here without its timeout; only the frames asked for
                x.attrib.pop("timeoutin", None)
            for c in e:
                if not isinstance(c.tag, str) or c.tag == "CaseFrame" and c.get("uid") not in self.framed.get(u, [c.get("uid")]):
                    continue
                if c.tag == "CaseFrame" and c.get("uid") not in inner:
                    f = home[c.get("uid")] = bare(c)
                    if u in self.framed and c.get("uid") not in self.truly:
                        f.set("selector", patch_cases.STUB)
                    x.append(f)
                    for t in c:
                        if isinstance(t.tag, str) and t.tag == "Tunnel" and (every or t.get("uid") in inner):
                            f.append(copy_el(t))
                elif c.get("uid") in inner and c.tag in BORDER or every and c.tag == "Tunnel" or c.tag == "Condition":
                    x.append(copy_el(c))
        for u in self.shells:
            shell(u)
        for u in self.tops + self.values:
            e = copy_el(now.el[u])
            p = now.up[u]
            if u in self.replaced and e.get("comment") == self.was.el[u].get("comment"):
                e.attrib.pop("comment", None)      # the old one stays and is tied to the new object
            home.get(p, root).append(e)
            e.set("uid_parent", p if p in home else "root")
            if e.tag in ("Control", "Indicator") and e.get("conIdx") is not None:
                del e.attrib["conIdx"]
                e.attrib.pop("connection", None)
        lent = self.lend_controls(root)
        # a stand-in for each source that stays: a Control on the top level, a constant inside a shell
        have = {e.get("uid") for e in root.iter() if e.get("uid")} - lent
        asked = {}
        said = list(dict.fromkeys(self.now.tail + self.was.tail))      # a document often comes back without its trailers
        given = set()
        for t in said:      # a registration an event frame of the donor takes its events from
            m = re.fullmatch(r'<\?lvmcp dynreg uid="(\d+)" net="([^"]*)"\?>', t.strip())
            if m and m[1] not in given and m[1] in self.framed and m[1] in home and any(re.search(r"(^|;)\s*<|User Event", un(f.get("selector") or "")) for f in home[m[1]].iter("CaseFrame")):
                src = now.nets.get(un(m[2]), [None])[0]
                if src is not None:
                    given.add(m[1])
                    tail.append(t)
                    asked[un(m[2])] = src
        for e in root.iter():
            for net in [x for _, x in ports(e, "inputs")] + [e.get(k) for k, (_, sink) in NETS.items() if sink and e.get(k) and e.get(k) != "true"]:
                src = now.nets[net][0] if net in now.nets else None
                if src is not None and src[0] not in have:
                    asked[net] = src
        for net, src in asked.items():
            term = self.term(src, False)
            tree = self.term_tree(term)
            t = vi2aixml.aixml_type(tree)
            if not t:
                raise Refusal("typeUnknown", "the wire from %s %r carries a type without a spelling" % src[:2])
            d = self.diag_around(term)
            at = d.get("uid") if d.get("uid") in home else self.parent.get(self.parent.get(d))
            at = at if isinstance(at, str) else at.get("uid") if at is not None else "root"
            n += 1
            names = vi2aixml.class_names(tree)
            if any(names):
                tail.append('<?lvmcp classes uid="%d" names="%s"?>' % (n, esc("|".join(names))))
            kind = {"_name": "lvmcp in %d" % n, "type": t, "uid": str(n), "value": vi2aixml.empty_value(tree), "outputs": "value:" + net}
            if at in home and at != "root":
                if t.startswith("ref{"):
                    n = self.carry(root, home, at, kind, net, n)
                    continue
                home[at].append(ET.Element("Constant", dict(kind, uid_parent=at)))
            else:
                root.insert(0, ET.Element("Control", dict(kind, uid_parent="root")))
        n = self.type_tunnels(root, home, n, tail)
        lines = [ET.tostring(e, encoding="unicode").strip() for e in root]
        for t in said:
            m = re.search(r'\buid="(\d+)"', t)
            if m and (m[1] in inner and t in self.now.tail or m[1] in lent):
                tail.append(t)
        doc = '<VI _name="lvmcp_patch_donor.vi" description="donor">\n%s\n</VI>\n%s' % ("\n".join(lines), "\n".join(tail))
        folder = os.path.dirname(os.path.abspath(self.vi_path))
        self.scratch = tempfile.mkdtemp(prefix="lvmcp_patch_")
        vi = os.path.join(folder, "lvmcp patch donor %d.vi" % os.getpid())
        xml = os.path.join(self.scratch, "donor.xml")
        with open(xml, "w", encoding="utf-8") as f:
            f.write(doc)
        import contextlib, io
        out, err = io.StringIO(), io.StringIO()
        args = list(args)
        major, parts = self.file_major(), heap_edit.parts_release(args)
        if major and parts and major < parts and "--lv-version" not in args:
            args += ["--lv-version", str(major)]
        bundle = os.path.join(self.scratch, "bundle")
        try:
            with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
                code = aixml2vi.main(args + ["--keep", bundle, xml, vi])
            if code:
                raise Refusal("composerRefused", (err.getvalue() or out.getvalue()).strip()[-1500:])
            self.notes += [l for l in out.getvalue().splitlines() if l.startswith("WARNING")]
            own = {un(now.el[u].get("_name") or "") for u in lent}      # these stay as they are here
            loose = next((l for l in out.getvalue().splitlines() if l.startswith(aixml2vi.TYPEDEF_NOT_BOUND_REPORT)
                          and l[len(aixml2vi.TYPEDEF_NOT_BOUND_REPORT):].split("|")[1] not in own), None)
            if loose:      # lvai_generate_vi binds these with LabVIEW's Replace; here the binding would be lost in silence
                raise Refusal("typedefNotBound", loose[len(aixml2vi.TYPEDEF_NOT_BOUND_REPORT):].replace("|", ": "))
            main = os.path.join(bundle, os.path.splitext(os.path.basename(vi))[0] + ".xml")
            self.donor = Patch(main, vi)
            self.donor.called = self.names_of(root, self.donor.aixml)
        finally:
            if os.path.exists(vi):
                os.remove(vi)

    @staticmethod
    def names_of(doc, back):
        """{uid the composed file gives an element: its uid in the document}. A node keeps its uid; a tunnel, a shift
        register and a frame get new ones and are told by their place: the n-th In or Out, the n-th frame."""
        out = {}

        def pair(a, b):
            if a.get("uid") and b.get("uid"):
                out[b.get("uid")] = a.get("uid")
            by = {}
            both = {c.get("uid") for c in a} & {c.get("uid") for c in b}
            for side, e in ((0, a), (1, b)):
                for c in e:
                    if isinstance(c.tag, str) and c.get("uid"):
                        kind = (c.tag, c.get("_name")) if c.get("_name") in patch_cases.EVENT_NODES \
                            else (c.tag, re.sub(r"\d+", "", c.get("_id") or "")) if c.tag in BORDER \
                            else (c.tag, un(c.get("comment") or "")) if c.tag == "FreeLabel" \
                            else (c.tag, c.get("uid")) if c.get("uid") in both \
                            else (c.tag, c.get("_name"), un(c.get("element") or c.get("link") or ""), bool(c.get("outputs")))      # a local variable gets a uid of its own
                        by.setdefault(kind, ([], []))[side].append(c)
            for (tag, *_), (x, y) in by.items():
                if tag == "Tunnel":
                    for l in (x, y):
                        l.sort(key=lambda c: int(re.sub(r"\D", "", c.get("_id")) or 0))
                if tag == "CaseFrame" and sorted(c.get("selector") or "" for c in x) == ["False", "True"]:
                    for l in (x, y):      # the composer puts False first whatever the document's order
                        l.sort(key=lambda c: c.get("selector") or "")
                if len(x) == len(y):
                    for c, d in zip(x, y):
                        pair(c, d)
        pair(doc, back)
        # the composer puts a Boolean case's False frame first whatever the document's order: what is left of the comments goes by text
        rest = [e for e in back.iter("FreeLabel") if e.get("uid") not in out]
        for a in doc.iter("FreeLabel"):
            b = next((e for e in rest if un(e.get("comment") or "") == un(a.get("comment") or "")), None) if a.get("uid") not in out.values() else None
            if b is not None:
                rest.remove(b)
                out[b.get("uid")] = a.get("uid")
        return out

    # ---- moving over -------------------------------------------------------------------------
    def alloc(self):
        if not hasattr(self, "_top"):
            roots = [self.bd] + ([self.fp] if self.fp is not None else [])
            self._top = max(int(e.get("uid")) for r in roots for e in r.iter() if (e.get("uid") or "").isdigit())
            m = self.main_raw.find("MUID/Section")
            if m is not None and (m.get("Value") or "").isdigit():
                self._top = max(self._top, int(m.get("Value")))
        self._top += 1
        return self._top

    def object_of(self, u):
        """The donor's heap object of element u: a node, a constant's or a panel terminal's term."""
        d = self.donor
        e = d.defs.get(next((k for k, v in d.called.items() if v == u), u))
        hit = [t for (x, n, k, s), t in d.ends().items() if x == u]
        if e is not None and self.now.el[u].tag not in ("Constant", "FixedConst", "Control", "Indicator"):
            return e
        if len(hit) == 1:
            return d.defs[hit[0]]
        raise Refusal("objectNotFound", "%s %s was not found in the composed part" % (self.now.el[u].tag, u))

    def move(self):
        """Copies of the donor's objects with uids and types of this file; self.made: element -> its heap object here."""
        d = self.donor
        self.note_arrays(d.bd)
        self.made, self.map = {}, {}      # self.map: a donor uid -> the uid here
        objs = {u: self.object_of(u) for u in self.tops}
        self.lent = self.lend()
        edge = self.edge()      # [(copy of a heap object, where it goes)] of the borders
        self.locals_to = {}      # a new local variable -> the donor's panel object it stands for
        for g in d.bd.iter("SL__arrayElement"):
            if g.get("class") == "gRef" and g.find("connectorTM") is None and d._local_target(g) is not None:
                self.locals_to[g.get("uid")] = d._local_target(g).get("uid")
        panel = {}
        for u in self.new_panel:
            fp = next((x for x in d.fp.iter("SL__arrayElement") if x.get("class") == "fPDCO"
                       and x.get("uid") == self.object_of(u).find("dco").get("uid")), None)
            if fp is None:
                raise Refusal("objectNotFound", "the composed panel lacks %s" % u)
            panel[u] = fp
        copies = [copy_el(o) for o in objs.values()] + [copy_el(p) for p in panel.values()]
        # what belongs to a copied object but lies beside it: a Feedback Node's other half, a comment and its anchor
        root = d.bd.find("root")
        have = {x.get("uid") for c in copies for x in c.iter() if x.get("uid") and x.get("class")}
        self.beside = []
        for z in root.find("zPlaneList") if root.find("zPlaneList") is not None else []:
            if z.get("class") == "attachment" and z.find("attachedObject") is not None and z.find("attachedObject").get("uid") in have:
                lab = next((l for l in root.find("zPlaneList") if l.get("class") == "label" and l.find("attachment") is not None
                            and l.find("attachment").get("uid") == z.get("uid")), None)
                if lab is not None:
                    owner = next(u for u, c in zip(objs, copies) if any(x.get("uid") == z.find("attachedObject").get("uid") for x in c.iter()))
                    self.beside.append((owner, copy_el(z), copy_el(lab)))
        copies += [c for b in self.beside for c in b[1:]] + [c for c, _ in edge]
        defined = {x.get("uid") for c in copies for x in c.iter() if x.get("uid") and (x.get("class") or len(x) or x.text and x.text.strip())}
        for c in copies:
            for x in c.iter():
                if x.get("uid") and x.get("uid") not in defined and int(x.get("uid")) not in self.map and int(x.get("uid")) not in self.lent:
                    raise Refusal("outsideReference", "the new part names object %s (<%s>), which lies outside of it" % (x.get("uid"), x.tag))
        for u in sorted(defined, key=int):
            self.map[int(u)] = self.alloc()
        for c in copies:
            for x in c.iter():
                if x.get("uid"):
                    x.set("uid", self.here(x.get("uid")))
            self.name_events(c)
        self.locals_to = {self.here(g): self.here(f) for g, f in self.locals_to.items() if int(g) in self.map}
        self.copies = copies
        self.types = self.TypeAppender(self)
        if not self.types.count:      # an empty diagram and panel have no types: their list begins at the end of the others
            self.types.shift, self.types.end = len(self.types.top) + 1, len(self.types.top)
            self.types.slice.set("IndexShift", str(self.types.shift))
            self.types.trailing_refs = []
        known = {}
        for c in copies:
            for x in c.iter():
                m = lvheap.TYPEID_RE.fullmatch((x.text or "").strip())
                if m:
                    k = int(m.group(1))
                    if k not in known:
                        known[k] = self.types.heap_id(d.reader.b.heap_type_tree(k, snapshot=True))
                    x.text = "TypeID(%d)" % known[k]
        self.types.carry_om(copies, d.reader.b)
        fonts = heap_edit.font_map(self.main_raw, d.main_raw, {(x.text or "").strip() for c in copies for x in c.iter("fontid")})
        for c in copies:      # a fontid counts the rows of its own file's table: another number is another font here
            for x in c.iter("fontid"):
                x.text = fonts.get((x.text or "").strip(), x.text)
        n = len(objs)
        self.edges = edge
        self.made = dict(zip(objs, copies[:n]))
        self.panel = dict(zip(panel, copies[n:n + len(panel)]))
        self.links(d)

    def edge(self):
        """The new parts of the borders, out of the donor's shells: terms with their dco for the structure, bare terms and
        whole diagrams for its frames. -> [(copy, place)], a place being (kind, structure here, detail)"""
        d, out = self.donor, []
        kin = {t: d.called.get(v[0].get("uid"), v[0].get("uid")) for t, v in d.reader.term_owner.items() if isinstance(v, tuple)}
        for u, framed in self.shells.items():
            s, x = self.defs.get(u), d.defs.get(u)
            if s is None or x is None:
                raise Refusal("objectNotFound", "structure %s was not found" % u)
            order = self.frames_of(self.now, u)
            if order:
                mine = {d.called.get(f.get("uid"), f.get("uid")): f for f in x.find("diagramList") if f.get("class") == "diag"}
                mine.pop(self.spare.get(u), None)
                held = self.framed.get(u, order)
                stay = [f.get("uid") for f in s.find("diagramList") if f.get("class") == "diag" and f.get("uid") not in self.gone_frames.get(u, [])]
                if set(mine) != set(held) or stay != [c for c in order if c not in self.inner]:
                    raise Refusal("frameOrder", "the frames of %s do not lie in the file as in the document" % u)
            else:
                order = held = [None]
                mine = {None: next(f for f in x.find("diagramList") if f.get("class") == "diag")}
            at_home = lambda c: self.defs[c] if c is not None else next(f for f in s.find("diagramList") if f.get("class") == "diag")
            fresh = [c for c in order if c is not None and c in self.inner]
            moved = set()
            for t in x.find("termList"):
                dco = t.find("dco")
                if kin.get(t.get("uid")) in self.inner or dco is not None and dco.find("lpTunDCO") is not None and dco.find("lpTunDCO").get("uid") in moved:
                    moved |= {y.get("uid") for y in t.iter() if y.get("class")}
                    out.append((copy_el(t), ("border", s, x)))
            for c in held:
                if c in fresh:
                    continue
                for n in mine[c].find("nodeList"):
                    for t in (n.find("termList") if n.get("class") == "sRN" else []):
                        if kin.get(t.get("uid")) in self.inner and t.find("dco") is not None and not t.find("dco").get("class") and t.find("dco").get("uid") in moved:
                            out.append((copy_el(t), ("inner", s, at_home(c))))
            for c in held:      # the event nodes the composer adds to a frame with other events, and the label of a frame that had none
                if c is None or c in fresh:
                    continue
                if c in self.relabelled and x.get("class") == "eventStruct":
                    at = [f.get("uid") for f in x.find("diagramList")].index(mine[c].get("uid"))
                    for name, tag in zip(patch_cases.EVENT_NODES, ("dataNodeList", "filterNodeList")):
                        k = x.find(tag)[at].get("uid")
                        if k != "0" and not any(e.get("_name") == name for e in self.now.el[c]):
                            out.append((copy_el(d.defs[k]), (tag, s, c)))
                if c in self.sublabels and self.now.el[c].get("label") is not None and self.was.el[c].get("label") is None:
                    lab = next(o for o in mine[c].find("zPlaneList") if o.get("class") == "label" and o.findtext("partID") == "8024")
                    out.append((copy_el(lab), ("sublabel", s, c)))
            if not fresh:
                continue
            # the donor's old tunnels stand for this file's: same document element, hence same dco
            back = {}
            for t, e in kin.items():
                if e in self.inner or t not in d.defs or d.defs[t].find("dco") is None:
                    continue
                v = d.reader.term_owner.get(t)
                try:
                    back.setdefault(d.defs[t].find("dco").get("uid"), self.defs[self.term((e, v[1], 0), bool(v[2]))].find("dco").get("uid"))
                except Refusal:
                    pass
            sel = x.find("caseSelDCO")
            back[sel.get("uid")] = s.find("caseSelDCO").get("uid")
            for k in ("eventDynDCO", "eventTimeOut"):      # the dynamic event terminals, left and right, and the timeout
                a, b = ([q.get("uid") for t in y.find("termList") for q in [t.find("dco")] if q.get("class") == k] for y in (x, s))
                if len(a) == len(b):
                    back.update(zip(a, b))
            stand_ins = {t.find("dco").get("uid") for t in x.find("termList") if t.find("dco") is not None and t.get("uid") in kin
                         and kin[t.get("uid")] not in self.now.el}
            for i in fresh:
                f = copy_el(mine[i])
                for n in f.find("nodeList"):
                    for t in (list(n.find("termList")) if n.get("class") == "sRN" else []):
                        q = t.find("dco")
                        if q is not None and not q.get("class") and q.get("uid") in stand_ins:
                            n.find("termList").remove(t)      # the donor's own tunnel for a refnum
                            _set_count(n.find("termList"))
                        elif q is not None and not q.get("class") and q.get("uid") not in moved:
                            if q.get("uid") not in back:
                                raise Refusal("objectNotFound", "a tunnel of the new frame has no counterpart here")
                            self.map[int(q.get("uid"))] = int(back[q.get("uid")])
                out.append((f, ("frame", s, (x, order.index(i)))))
        return out

    def put_edges(self):
        for o, (kind, s, x) in self.edges:
            if kind == "border":
                s.find("termList").append(o)
                _set_count(s.find("termList"))
                self.lists(s, o.find("dco"))
            elif kind == "inner":
                self.srn(x).find("termList").append(o)
                _set_count(self.srn(x).find("termList"))
            elif kind in ("dataNodeList", "filterNodeList"):
                self.put(self.defs[x], o)
                self.extra_nodes[x, kind] = o.get("uid")
            elif kind == "sublabel":
                self.new_sublabels[x] = o
            else:
                x, i = x
                s.find("diagramList").insert(i, o)
                _set_count(s.find("diagramList"))
                n = next(n for n in o.find("nodeList") if n.get("class") == "sRN")
                for t in n.find("termList"):      # an old tunnel gets a terminal in the new frame, by the frame's place
                    q = t.find("dco")
                    if q is not None and not q.get("class") and q.get("uid") in self.defs:
                        l = self.defs[q.get("uid")].find("termList")
                        if len(l) != len(s.find("diagramList")):
                            raise Refusal("frameOrder", "a tunnel of %s has not one terminal per frame" % s.get("uid"))
                        l.insert(i, ET.Element("SL__arrayElement", {"uid": t.get("uid")}))
                        _set_count(l)

    @staticmethod
    def lists(s, dco):
        """The structure's own lists of what sits on its border."""
        def add(tag, uid):
            l = s.find(tag)
            if l is None:
                l = ET.Element(tag, {"elements": "0"})
                s.insert(list(s).index(s.find("diagramList")) + (tag != "tunnelList"), l)
            ET.SubElement(l, "SL__arrayElement", {"uid": uid})
            _set_count(l)
        k = dco.get("class")
        if k in ("lpTun", "selTun"):
            add("tunnelList", dco.get("uid"))
        elif k == "lpTunConditionDCO":
            add("ConditionDCOList", dco.get("uid"))
        for r in [dco] + list(dco.iter("rsrDCO")):
            if r.get("class") == "rSR":
                add("srDCOList", r.get("uid"))

    def seat_edges(self):
        """The new tunnels on the border, level with what they are wired to, clear of the ones that are there."""
        for o, (kind, s, x) in self.edges:
            if kind == "frame":
                inside = [q for e, q in self.rects(o)]
                room = self.room(o)
                if inside:
                    self.grow(o, max(q[2] for q in inside) + GAP - room[0], max(q[3] for q in inside) + GAP - room[1])
        for o, (kind, s, x) in self.edges:
            if kind != "border":
                continue
            dcos = [q for q in o.iter() if q.tag in ("dco", "rsrDCO") and q.get("class") and q.find("termBounds") is not None]
            t, l, b, r = lvheap.parse_bounds(s.findtext("bounds"))
            wide, high = r - l, b - t
            dt, dl, db, dr = lvheap.parse_bounds(x.findtext("bounds"))
            others = [(q, lvheap.parse_bounds(q.findtext("termBounds"))) for e in s.find("termList") for q in e.iter()
                      if q.tag in ("dco", "rsrDCO") and q.get("class") and q.find("termBounds") is not None and all(q is not m for m in dcos)]
            if dcos and dcos[0].get("class") == "lpTunConditionDCO":      # hangs under its tunnel
                at = next(v for q, v in others if q.get("uid") == dcos[0].find("lpTunDCO").get("uid"))
                dcos[0].find("termBounds").text = lvheap.fmt_bounds((at[2], at[1], at[2] + 9, at[3]))
                continue
            g = wire_route.Geometry(self.bd)
            want = []
            terms = {y.get("uid") for q in dcos for y in q.iter("SL__arrayElement")}
            for sig in self.signals():
                ts = self.sig_terms(sig)
                if terms & set(ts):
                    for y in ts:
                        if y not in terms and g.rect(y):
                            q = g.rect(y)[0]
                            outer = self.diag_around(y) is self.parent_diag(s)
                            want.append((q[0] + q[2]) // 2 - (t if outer else 0))
            y0 = want[0] if want else high // 2
            right = [lvheap.parse_bounds(q.findtext("termBounds"))[1] > 0 for q in dcos]
            size = max(lvheap.parse_bounds(q.findtext("termBounds"))[2] - lvheap.parse_bounds(q.findtext("termBounds"))[0] for q in dcos)
            size += 9 * any(q.find("LpTunConditionDCO") is not None for q in dcos)

            def free(y):
                return all(not (y < v[2] + 3 and v[0] < y + size + 3) for q, v in others if (v[1] > 0) in right)
            spots = [y for y in range(10, max(11, high - size - 10)) if free(y)]
            y = min(spots, key=lambda y: abs(y + size // 2 - y0)) if spots else 10
            for q in dcos:
                v = lvheap.parse_bounds(q.findtext("termBounds"))
                left = v[1] if v[1] == 0 else wide - (dr - dl - v[1])
                q.find("termBounds").text = lvheap.fmt_bounds((y, left, y + v[2] - v[0], left + v[3] - v[1]))

    def links(self, d):
        """The link records of what moved: which file each new call, typedef and class is."""
        mapped = set(self.map)
        self.linked = []
        self.whole = {x.get("uid") for x in d.bd.iter() if x.get("class") == "diag" and int(x.get("uid")) in mapped}
        for block, holder in (("LIbd", "BDHP"), ("LIfp", "FPHP")):
            src = d.main_raw.find(block)
            for r in list(src.iter() if src is not None else []):
                offs = heap_edit._offsets(r)
                if not any(heap_edit._hex(o.text) in mapped for o in offs):
                    continue
                r = copy_el(r)
                for ol in heap_edit._offset_lists(r):
                    for o in list(ol):
                        if heap_edit._hex(o.text) in mapped:
                            o.text = "0x%04X" % self.map[heap_edit._hex(o.text)]
                        else:
                            ol.remove(o)
                if block == "LIbd":
                    self.append_link(block, holder, r)
                else:
                    self.panel_link(r)
                self.linked.append(r)
        names = {self._qual(r) for r in self.linked}
        classes = {n.rsplit(":", 1)[0] + ":" for n in names if ":" in n}
        have = {(r.tag, self._qual(r)) for r in self.main_raw.iter()
                if r.find("LinkSaveQualName") is not None and not heap_edit._offset_lists(r)}
        for r in d.main_raw.findall("LIvi/Section/*/*"):
            q = self._qual(r)
            if heap_edit._offset_lists(r) or (r.tag, q) in have or not (q in names or r.tag == "VIPI" and q.endswith(heap_edit.CLASS_SUFFIX)
                                                                       and q[:-len(heap_edit.CLASS_SUFFIX)] in classes):
                continue
            r = copy_el(r)
            td = r.find("TypeDesc")
            if td is not None and td.get("TypeID"):
                hid = self.types.heap_id(d.reader.b.tree(d.reader.b.flat_of_consolidated(int(td.get("TypeID"))), snapshot=True))
                td.set("TypeID", str(self.types.consolidated(hid)))
            self.append_link("LIvi", "LVIN", r)
            have.add((r.tag, q))

    def panel_link(self, rec):
        sec = self.main_raw.find("LIfp/Section")
        holder = sec[0] if sec is not None and len(sec) else None
        if holder is None:
            raise Refusal("noLinkBlock", "the VI has no LIfp block to name the new control's type in")
        self.fpex_add = getattr(self, "fpex_add", 0) + 1
        self.fpex_before = getattr(self, "fpex_before", len(holder))
        holder.append(rec)

    # ---- writing -----------------------------------------------------------------------------
    def srn(self, diag):
        s = next((n for n in diag.find("nodeList") if n.get("class") == "sRN"), None)
        if s is None:
            raise Refusal("noTerminalNode", "diagram %s has no node for constants and terminals" % diag.get("uid"))
        return s

    def diag_for(self, u):
        """This file's diagram of a new element: the one of its parent, or root."""
        p = self.now.up[u]
        if p == "root":
            return self.bd.find("root")
        e = self.defs.get(p)
        ds = [x for x in (e.find("diagramList") if e is not None and e.find("diagramList") is not None else []) if x.get("class") == "diag"]
        if len(ds) == 1:
            return ds[0]
        if e is not None and e.get("class") == "diag":
            return e
        for c in self.now.el[p]:      # a frame: the diagram another of its elements lies on
            cu = c.get("uid")
            if cu in self.was.el:
                for (x, n, k, s), t in self.ends().items():
                    if x == cu and not (c.tag == "Tunnel" and self.owner_class(t) != "sRN"):
                        return self.diag_around(t)
                if self.defs.get(cu) is not None and self.defs[cu].get("class") != "diag":
                    return self.diag_around(cu)
        raise Refusal("diagramNotFound", "the diagram of element %s was not found" % p)

    def owner_class(self, t):
        e = self.defs.get(t)
        p = self.parent.get(self.parent.get(e)) if e is not None else None
        return p.get("class") if p is not None else None

    def put(self, diag, obj, at=0):
        """obj into diag: a node into nodeList, a term into the self-reference node, and in front of the z order -
        behind the arrows of comments: LabVIEW wants every `attachment` first, and a comment read before its arrow ended it
        (2026-12-27)."""
        z = diag.find("zPlaneList")
        if obj.get("class") != "attachment":
            while at < len(z) and (z[at].get("class") or self.defs.get(z[at].get("uid"), {}).get("class")) == "attachment":
                at += 1
        if obj.get("class") in ("attachment", "label"):
            diag.find("zPlaneList").insert(at, obj)
        elif obj.get("class") in ("term", "fPTerm"):
            tl = self.srn(diag).find("termList")
            if tl is None:
                tl = ET.Element("termList", {"elements": "0"})
                self.srn(diag).insert(1, tl)
            tl.append(obj)
            _set_count(tl)
            diag.find("zPlaneList").insert(at, ET.Element("SL__arrayElement", {"uid": obj.get("uid")}))
        else:
            diag.find("nodeList").append(obj)
            _set_count(diag.find("nodeList"))
            diag.find("zPlaneList").insert(at, ET.Element("SL__arrayElement", {"uid": obj.get("uid")}))
        _set_count(diag.find("zPlaneList"))

    @staticmethod
    def box_el(obj):
        """The <bounds> that places an object of a diagram."""
        if obj.get("class") == "term":
            return obj.find("dco/ddo/bounds")
        return obj.find("bounds")

    def shift(self, obj, dy, dx):
        b = self.box_el(obj)
        t, l, bt, r = lvheap.parse_bounds(b.text)
        b.text = lvheap.fmt_bounds((t + dy, l + dx, bt + dy, r + dx))
        c = obj.find("contRect")
        if c is not None:
            t, l, bt, r = lvheap.parse_bounds(c.text)
            c.text = lvheap.fmt_bounds((t + dy, l + dx, bt + dy, r + dx))

    # An array constant names its place a second time, in nRC and oRC: minus its ABSOLUTE place on the diagram, minus an offset
    # (aixml2vi.set_array_anchors). Left behind when the constant moves, LabVIEW drew a grid of elements over a third of the
    # diagram, and every value was still right (2026-12-27).
    @staticmethod
    def array_places(bd):
        """[(array, (top, left) on the diagram)] of the array constants with such a pair."""
        up, out = {c: q for q in bd.iter() for c in q}, []
        for a in bd.iter():
            if a.get("class") != "indArr" or not aixml2vi._position_pair(a) or a.find("bounds") is None:
                continue
            at, al = lvheap.parse_bounds(a.findtext("bounds"))[:2]
            e, dco = a, False
            while e in up:
                e = up[e]
                if e.get("class") == "stdClust":      # a cluster's field: its pair is relative to the cluster
                    break
                dco = dco or e.get("class") == "bDConstDCO"
                if e.find("bounds") is not None and (e.find("diagramList") is not None or e.get("class") in aixml2vi.COLLECTION_CLASSES):
                    t, l = lvheap.parse_bounds(e.findtext("bounds"))[:2]
                    at, al = at + t, al + l
            else:
                if dco:
                    out.append((a, (at, al)))
        return out

    @classmethod
    def note_arrays(cls, bd):
        for a, at in cls.array_places(bd):
            a.set("_at", "%d,%d" % at)

    def move_anchors(self):
        for a, (t, l) in self.array_places(self.bd):
            if a.get("_at"):
                t0, l0 = map(int, a.get("_at").split(","))
                for c in aixml2vi._position_pair(a):
                    h, v = aixml2vi._pair_values(c)
                    c.text = "(%d, %d)" % (h - (l - l0), v - (t - t0))
        for a in self.bd.iter():
            a.attrib.pop("_at", None)

    def box(self, obj):
        b = self.box_el(obj)
        return lvheap.parse_bounds(b.text) if b is not None and b.text else None

    def rects(self, diag, but=()):
        out = []
        for c in diag.find("zPlaneList"):
            e = c if c.get("class") else self.defs.get(c.get("uid"))
            if e is not None and e.get("uid") not in but:
                b = self.box(e)
                if b:
                    out.append((e, b))
        return out

    def label_box(self, obj):
        """The box of an object's shown name, which stands beside it and outside of its bounds, or None."""
        lab, b = obj.find("label"), self.box(obj)
        if lab is None or b is None or not lab.findtext("bounds") or int(lab.findtext("objFlags") or 0) & 8:
            return None
        q = lvheap.parse_bounds(lab.findtext("bounds"))
        return [b[0] + q[0], b[1] + q[1], b[0] + q[2], b[1] + q[3]]

    def drop(self, u):
        """An element's heap object and its link records out of the file. -> its old top-left"""
        el = self.was.el[u]
        if el.tag in ("Control", "Indicator"):
            return self.take_panel(u)
        if el.tag in ("Constant", "FixedConst"):
            t = next(t for (x, n, k, s), t in self.ends().items() if x == u)
            obj = self.defs[t]
        else:
            obj = self.defs.get(u)
            if obj is None:
                raise Refusal("objectNotFound", "%s %s is not in the file" % (el.tag, u))
            if not any(e.get("class") == "diag" for e in obj.iter()) and el.get("_name") not in patch_cases.EVENT_NODES:
                owner = self.structure_owner(obj)
                if owner:
                    raise Refusal("partOfStructure", "%s %s belongs to %s" % (el.tag, u, owner))
        self.unlink(obj)
        gone = set(heap_edit.all_uids(obj))
        here = self.box(obj)
        if el.tag == "FreeLabel" and obj in list(self.parent[obj]):
            self.label_at[u] = list(self.parent[obj]).index(obj)
        self.old_ids = getattr(self, "old_ids", {})
        self.old_ids[u] = (obj.get("uid"), [x.get("uid") for x in obj.iter() if x.get("uid") and x.get("class")])
        self._remove_object(obj.get("uid"))
        if el.tag == "FreeLabel":
            self.old_labels = dict(getattr(self, "old_labels", {}), **{u: obj})
            if u in self.lost and obj.find("attachment") is not None:
                self._remove_object(obj.find("attachment").get("uid"))
        self._remove_links(gone)
        return here

    def orphans(self):
        """The arrows no comment owns. One is enough to end LabVIEW when it loads the VI ("Fatal insanities", 2026-12-27)."""
        used = {x.get("uid") for x in self.bd.iter("attachment")}
        return {x.get("uid") for x in self.bd.iter("SL__arrayElement") if x.get("class") == "attachment" and x.get("uid") not in used}

    def keep_comment(self, u):
        """An exchanged comment keeps the arrow object, colours and width of the old one. Every comment made in LabVIEW owns
        an `attachment`, tied to an object or not; those the composer writes have none."""
        old, new = self.old_labels[u], self.made[u]
        for k in ("objFlags", "howGrow", "image", "bgColor"):
            a, b = old.find(k), new.find(k)
            if a is not None and b is not None:
                new[list(new).index(b)] = copy_el(a)
            elif a is not None and k != "objFlags":
                new.insert(list(new).index(new.find("textRec")), copy_el(a))
        ta, tb = old.find("textRec"), new.find("textRec")
        text = "".join(tb.find("text").itertext())
        whole = copy_el(ta)
        whole.find("text").text = tb.findtext("text")
        for f in whole.findall("fr"):      # the runs count the old text's characters
            whole.remove(f)
        new[list(new).index(tb)] = whole
        o, b = lvheap.parse_bounds(old.findtext("bounds")), new.find("bounds")
        wide = max(o[3] - o[1], 40)
        lines = sum(max(1, -(-len(l) * 13 // (2 * (wide - 8)))) for l in text.strip('"').splitlines() or [""])
        b.text = lvheap.fmt_bounds((o[0], o[1], o[0] + max(o[2] - o[0], 15 * lines + 4), o[3]))
        if old.find("attachment") is not None and new.find("attachment") is None:
            new.append(copy_el(old.find("attachment")))

    def seat(self, u, obj, diag):
        """Where a new object stands: as near as it gets to right of what feeds it, on nothing."""
        b = self.box(obj)
        h, w = b[2] - b[0], b[3] - b[1]
        own = self.label_box(obj) or b
        own = [own[i] - b[i % 2] for i in range(4)]      # its own name, from its top-left
        g = wire_route.Geometry(self.bd)
        near = []
        for net, (src, sinks) in self.now.nets.items():
            if src and any(k[0] == u for k in sinks) and src[0] != u:
                r = self.end_rect(g, src, False)
                near += [(r, 1)] if r else []
            if src and src[0] == u:
                near += [(r, -1) for r in (self.end_rect(g, k, True) for k in sinks) if r]
        others = []
        for e, r in self.rects(diag, {obj.get("uid")}):
            others += [r] + [q for q in [self.label_box(e)] if q]
        room = self.room(diag)
        if near:
            side = near[0][1]      # 1: what feeds it, all of them; else what it feeds
            near = [r for r, s in near if s == side]
            mid = sorted((r[0] + r[2]) // 2 for r in near)
            want = ((mid[(len(mid) - 1) // 2] + mid[len(mid) // 2]) // 2 - h // 2,
                    max(r[3] for r in near) + 2 * GAP if side == 1 else min(r[1] for r in near) - 2 * GAP - w)
        elif others:
            want = (min(r[0] for r in others), max(r[3] for r in others) + 2 * GAP)
        else:
            want = (GAP, GAP)

        def free(t, l):
            if room and not (t >= GAP // 2 and l >= GAP // 2 and t + h <= room[0] - GAP // 2 and l + w <= room[1] - GAP // 2):
                return False
            return not any(l < r[3] + 6 and r[1] < l + w + 6 and t < r[2] + 6 and r[0] < t + h + 6
                           or l + own[1] < r[3] and r[1] < l + own[3] and t + own[0] < r[2] and r[0] < t + own[2] for r in others)
        wires = self.wire_boxes(diag)

        def crossed(t, l):
            return 60 * sum(1 for r in wires if l < r[3] and r[1] < l + w and t < r[2] and r[0] < t + h)
        best = None
        for dy in range(-600, 601, 8):
            for dx in range(-160, 801, 8):
                cost = abs(dy) * 2 + (abs(dx) if dx >= 0 else 4 * abs(dx))
                if (best is None or cost < best[0]) and free(want[0] + dy, want[1] + dx):
                    cost += crossed(want[0] + dy, want[1] + dx)
                    if best is None or cost < best[0]:
                        best = (cost, want[0] + dy, want[1] + dx)
        if best is None:      # no room: under everything, and the structure grows
            low = max([r[2] for r in others] + [GAP])
            best = (0, low + GAP, max(GAP, min(want[1], room[1] - w - GAP) if room and room[1] - w > 2 * GAP else GAP))
            self.grow(diag, best[1] + h + GAP - room[0], best[2] + w + GAP - room[1])
        self.shift(obj, best[1] - b[0], best[2] - b[1])

    def wire_boxes(self, diag):
        """The straight pieces of the wires that were there on a diagram: a new object keeps off them where it can."""
        uid = diag.get("uid")
        if not hasattr(self, "_lines"):
            self._lines = {}
        if uid not in self._lines:
            import wire_labels
            make = next((m for d, m in wire_labels.diagrams(self.bd, PARTS) if d is diag), None)
            lines = make().lines if make is not None else {}
            self._lines[uid] = [(min(p[0], q[0]) - 3, min(p[1], q[1]) - 3, max(p[0], q[0]) + 3, max(p[1], q[1]) + 3)
                                for s, seg in lines.items() if s not in self.written for p, q in seg]
        return self._lines[uid]

    def end_rect(self, g, end, sink):
        t = self.new_term(end, sink)
        return g.rect(t)[0] if t in g.terms and g.rect(t) else None

    def room(self, diag):
        """(height, width) of the frame a diagram fills, None on the top level."""
        s = self.parent.get(self.parent.get(diag))
        c = s.findtext("contRect") if s is not None else None
        if c:
            t, l, b, r = lvheap.parse_bounds(c)
            return b - t, r - l
        return None

    def grow(self, diag, dy, dx):
        """The structure around diag by dy down and dx to the right; what stands below or right of it gives way."""
        dy, dx = max(0, dy), max(0, dx)
        s = self.parent.get(self.parent.get(diag))
        if s is None or not (dy or dx):
            return
        if s.get("class") == "sequenceFrame" and self.parent[self.parent[s]].get("class") == "flatSequence":
            seq = self.parent[self.parent[s]]
            t, l, b, r = lvheap.parse_bounds(seq.findtext("bounds"))
            on = False
            for f in seq.find("sequenceList"):      # one row of frames: all as high, the later ones further right
                for tag in ("bounds", "contRect"):
                    q = lvheap.parse_bounds(f.findtext(tag))
                    f.find(tag).text = lvheap.fmt_bounds((q[0], q[1] + dx * on, q[2] + dy, q[3] + dx * (on or f is s)))
                for q in f.iter("dco"):
                    if f is s and q.find("termBounds") is not None and self.structure_of(q) is f and dx:
                        v = lvheap.parse_bounds(q.findtext("termBounds"))
                        if v[1] > 9:
                            q.find("termBounds").text = lvheap.fmt_bounds((v[0], v[1] + dx, v[2], v[3] + dx))
                on = on or f is s
            seq.find("bounds").text = lvheap.fmt_bounds((t, l, b + dy, r + dx))
            return self.give_way(seq, (t, l, b, r), dy, dx)
        if s.find("contRect") is None or s.get("class") not in ("whileLoop", "forLoop", "select", "eventStruct", "commentNode"):
            raise Refusal("noRoom", "no room on diagram %s, and a %s is not grown yet" % (diag.get("uid"), s.get("class")))
        t, l, b, r = lvheap.parse_bounds(s.findtext("bounds"))
        s.find("bounds").text = lvheap.fmt_bounds((t, l, b + dy, r + dx))
        c = lvheap.parse_bounds(s.findtext("contRect"))
        s.find("contRect").text = lvheap.fmt_bounds((c[0], c[1], c[2] + dy, c[3] + dx))
        for e in s.iter():      # what sits on the right border or hangs at the bottom
            tb = e.find("termBounds")
            if tb is None or self.structure_of(e) is not s:
                continue
            q = lvheap.parse_bounds(tb.text)
            if dx and q[1] >= r - l - 24 and e.tag != "loopTestDCO" or dx and e.tag == "loopTestDCO":
                q[1] += dx; q[3] += dx
            if dy and e.tag in ("loopIndexDCO", "loopTestDCO"):
                q[0] += dy; q[2] += dy
            tb.text = lvheap.fmt_bounds(q)
        self.give_way(s, (t, l, b, r), dy, dx)

    def give_way(self, s, was, dy, dx):
        """What stood right of or below the grown structure s moves on by as much, and the diagram around grows if it must."""
        t, l, b, r = was
        out = self.parent_diag(s)
        if out is None:
            return
        need = [0, 0]
        room = self.room(out)
        for e, q in self.rects(out, {s.get("uid")}):
            if q[1] >= r and q[0] < b + dy and dx:
                self.shift(e, 0, dx); self.pushed.add(e.get("uid"))
            elif q[0] >= b and dy:
                self.shift(e, dy, 0); self.pushed.add(e.get("uid"))
        if room:
            for e, q in self.rects(out):
                need = [max(need[0], q[2] + GAP // 2 - room[0]), max(need[1], q[3] + GAP // 2 - room[1])]
            if max(need) > 0:
                self.grow(out, need[0], need[1])

    def structure_of(self, e):
        p = self.parent.get(e)
        while p is not None and p.find("diagramList") is None:
            if p.get("class") in ("diag",) or p.tag == "SL__arrayElement" and p.get("class") not in ("term", None):
                return None
            p = self.parent.get(p)
        return p

    def parent_diag(self, s):
        p = self.parent.get(s)
        while p is not None and p.get("class") != "diag":
            p = self.parent.get(p)
        return p

    def new_term(self, end, sink):
        """The heap term of an end of the EDITED document."""
        if end[0] in self.inner:
            t = self.donor.ends().get(end + (sink,))
            if t is None:
                raise Refusal("terminalNotFound", "the composed part has no terminal %r on element %s" % (end[1], end[0]))
            return str(self.map[int(t)])
        return self.term(end, sink)

    def rewire(self):
        """Every wire whose ends differ between the two documents. -> uids of the signals written"""
        was, now = self.was.wires(), self.now.wires()
        touched = set()
        sig_at = self.sig_at
        fresh = (set(self.replaced) | set(self.added)) - set(self.values)
        for src, sinks in was.items():
            if src in now:
                continue      # the wire object stays, a comment may point at it
            s = sig_at.get(self.term(src, False))
            if s is not None and s in self.parent:
                lst = self.parent[s]
                lst.remove(s)
                _set_count(lst)
        for src, sinks in now.items():
            if src[0] in self.inner and self.donor.diag_around(self.donor.term(src, False)).get("uid") in self.whole:
                continue      # inside a new structure or frame: it came with it
            if src in was and src[0] not in fresh and sorted(was[src]) == sorted(sinks) and not any(k[0] in fresh for k in sinks):
                continue
            st = self.new_term(src, False)
            ts = [self.new_term(k, True) for k in sinks]
            s = sig_at.get(self.term(src, False)) if src in was else None
            if s is None:
                d = self.diag_around(st)
                sl = d.find("signalList")
                if sl is None:
                    sl = ET.Element("signalList", {"elements": "0"})
                    d.insert(list(d).index(d.find("nodeList")) + 1, sl)
                s = ET.SubElement(sl, "SL__arrayElement", {"class": "signal", "uid": str(self.alloc())})
                ET.SubElement(s, "termList", {"elements": "0"})
                ET.SubElement(s, "state").text = "1"
                ET.SubElement(s, "compressedWireTable").text = "0208"
                ET.SubElement(s, "lastSignalKind").text = self.kind_of(src) or "266"
                _set_count(sl)
            old = self.sig_terms(s)
            keep = [t for t in old if t in ts]
            self.set_sig_terms(s, [st] + keep + [t for t in ts if t not in keep])
            touched.add(s.get("uid"))
        return touched

    def kind_of(self, src):
        if src[0] not in self.inner:
            return None
        t = self.donor.term(src, False)
        s = next((s for s in self.donor.signals() if self.donor.sig_terms(s)[0] == t), None)
        return s.findtext("lastSignalKind") if s is not None else None

    def apply(self, was, now, args=()):
        self.plan(was, now)
        self.pushed = set()
        self.note_arrays(self.bd)
        self.before = collections.Counter(t for s in self.signals() for t in self.sig_terms(s))
        known = set(self.defs) | {e.get("uid") for e in (self.fp.iter() if self.fp is not None else []) if e.get("class")}
        self.loose = {e.get("uid") for e in self.bd.iter() if e.get("uid") and not e.get("class") and e.get("uid") not in known}
        self.beside, self.edges, self.panel, self.whole = [], [], {}, set()
        self.copies, self.locals_to, self.lent, self.extra_nodes, self.new_sublabels, self.donor = [], {}, {}, {}, {}, None
        self.made = {}
        self.ends()      # read off the file before anything goes
        cased = bool(self.gone_frames or self.gone_border or self.relabelled or self.sublabels)
        work = bool(self.tops or self.border or self.values or self.shells)
        if work:
            self.compose(args)
        else:
            self.inner = set()
        try:
            if work:
                self.move()
                self.inner -= set(self.values)
            self.sig_at = {}      # read before anything goes: a dropped object takes its bare references with it
            for s in self.signals():
                self.sig_at.setdefault(self.sig_terms(s)[0], s)
            self.orphans_before, self.label_at = self.orphans(), {}
            self.note_frames()
            self.take_frames()
            self.take_border()
            self.write_cases()
            # controls last: what refers to one may go in the same edit
            panel = ("Control", "Indicator")
            places = {u: self.drop(u) for u in self.lost + self.replaced if was.el[u].tag not in panel}
            stuck = []
            for u in [u for u in self.removed + self.replaced if was.el[u].tag in panel]:      # those inside a frame or structure that went, too
                try:
                    places[u] = self.drop(u)
                except Refusal as r:
                    stuck.append((r.kind, str(r)))
            if stuck:
                raise patch_cases.together(stuck)
            self.reindex()
            for u in sorted(self.tops, key=lambda u: self.now.el[u].tag in BORDER):
                self.put(self.diag_for(u), self.made[u], self.label_at.get(u, 0))
            self.put_edges()
            self.reindex()
            for owner, att, lab in self.beside:
                d = self.diag_for(owner)
                self.put(d, lab)
                self.put(d, att)
            self.put_panel()
            self.reindex()
            self.join_links()
            self.write_event_nodes()
            self.write_sublabels()
            for u in self.replaced:      # an exchanged object stands where the old one stood, and keeps its comments
                b, c = places[u], self.box(self.made[u])
                self.shift(self.made[u], b[0] - c[0], b[1] - c[1])
                if self.now.el[u].tag == "FreeLabel":
                    self.keep_comment(u)
                old, _ = self.old_ids[u]
                for x in self.bd.iter("attachedObject"):
                    if x.get("uid") in self.old_ids[u][1]:
                        x.set("uid", self.made[u].get("uid"))
            for u in self.values:
                self.set_default(u)
            for u in self.named:
                if u not in self.replaced:
                    self.set_name(u)
            touched = self.written = self.rewire()
            self.reindex()
            self.seat_edges()
            for u in self.order():
                self.seat(u, self.made[u], self.diag_for(u))
            for owner, att, lab in self.beside:
                self.by(lab, att, self.made[owner])
            if self.pushed:
                g = wire_route.Geometry(self.bd)
                mine = {t for u in self.pushed for t in g.terms if any(p.get("uid") == u for p in self.up_from(t))}
                touched |= {s.get("uid") for s in self.signals() if len(set(self.sig_terms(s)) & mine) not in (0, len(self.sig_terms(s)))}
            if work:
                self.types.write()
            m = self.main_raw.find("MUID/Section")
            if m is not None and hasattr(self, "_top"):
                m.set("Value", str(self._top))
            res = self.route(touched)
            self.move_anchors()
            self.sound()
            self.stamp()
            return {"unchanged": not (work or cased or self.lost or self.named or touched or self.description is not None),
                    "fresh": sorted(self.replaced), "warnings": self.notes, "description": self.description is not None,
                    "added": len(self.added), "replaced": len(self.replaced), "removed": len(self.removed), "values": len(self.values), "named": len(self.named),
                    "wiresWritten": len(touched), "wiresRouted": res["wiresRouted"], "objectsMoved": len(self.pushed)}
        finally:
            if hasattr(self, "scratch"):
                shutil.rmtree(self.scratch, ignore_errors=True)

    def sound(self):
        """Refuses a diagram LabVIEW would not survive (a wire left without its source ended it, 2026-12-26): the wires are
        those of the edited document, no terminal is on two, no reference names an object that is gone."""
        self.reindex()
        if self.orphans() - self.orphans_before:
            raise Refusal("notSound", "an arrow is left without its comment: %s" % ", ".join(sorted(self.orphans() - self.orphans_before)))
        for a in list(self.bd.iter("attachedObject")):      # a comment whose object went stays as a free one
            if a.get("uid") not in self.defs and a.get("uid") not in self.loose:
                self.parent[a].remove(a)
        sigs = [self.sig_terms(s) for s in self.signals()]
        count = collections.Counter(t for s in sigs for t in s)
        bad = ["terminal %s is on %d wires" % (t, n) for t, n in count.items() if n > 1 and self.before.get(t, 0) < n]
        have = {s[0]: set(s[1:]) for s in sigs}
        was, fresh = self.was.wires(), set(self.replaced) | set(self.added)
        for src, sinks in self.now.wires().items():
            if sorted(was.get(src, [])) == sorted(sinks) and src[0] not in fresh and not any(k[0] in fresh for k in sinks):
                continue      # not this edit's (the reader joins two wires of a Timed Loop into one)
            if have.get(self.new_term(src, False)) != {self.new_term(k, True) for k in sinks}:
                bad.append("the wire from %s %r is not the document's" % src[:2])
        known = set(self.defs) | {e.get("uid") for e in (self.fp.iter() if self.fp is not None else []) if e.get("class")}
        locked = {e.get("uid") for l in self.bd.iter("lockedObjectList") for e in l if e.get("uid") not in known} - self.loose
        if locked:
            raise Refusal("lockedCode", "the edit takes away code a State Diagram or another wizard generates and locks")
        bad += ["<%s> names object %s, which is gone" % (e.tag, e.get("uid")) for e in self.bd.iter()
                if e.get("uid") and not e.get("class") and e.get("uid") not in known and e.get("uid") not in self.loose]
        shown = {e.get("uid") for e in (self.fp.iter() if self.fp is not None else [])}
        bad += ["an event names panel object %s, which is gone" % e.text for e in self.bd.iter("ddoUID")
                if (e.text or "0").strip() not in shown | {"0", "", "-1"}]
        if bad:
            raise Refusal("notSound", "; ".join(bad[:5]))

    def up_from(self, t):
        e = self.defs.get(t)
        while e is not None and e.get("class") != "diag":
            yield e
            e = self.parent.get(e)

    def order(self):
        """New objects in the order of the data flow: what feeds stands before what is fed."""
        left = [u for u in self.tops if u not in self.replaced]
        feeds = {(s[0], k[0]) for s, ks in self.now.wires().items() for k in ks}
        out = []
        while left:
            u = next((u for u in left if not any((v, u) in feeds for v in left if v != u)), left[0])
            left.remove(u)
            out.append(u)
        return out

    def by(self, lab, att, obj):
        b, c = self.box(obj), lvheap.parse_bounds(lab.findtext("bounds"))
        dy, dx = b[2] + 8 - c[0], b[1] - c[1]
        for e in (lab, att):
            t, l, bt, r = lvheap.parse_bounds(e.findtext("bounds"))
            e.find("bounds").text = lvheap.fmt_bounds((t + dy, l + dx, bt + dy, r + dx))

    # ---- the panel ---------------------------------------------------------------------------
    def put_panel(self):
        if not self.panel:
            return
        pane = self.fp.find("root/paneHierarchy")
        z, dl = pane.find("zPlaneList") if pane is not None else None, self.fp.find("root/ddoList")
        if z is None or dl is None or pane.get("class") != "pane":
            raise Refusal("panelLayout", "the panel is split or has no object list: a control is not added there yet")
        boxes = []
        for e in z:
            b = e.findtext("ddo/bounds") or e.findtext("bounds")
            if b:
                boxes.append((lvheap.parse_bounds(b), (e.get("class") or "").lower().endswith("cosm")))
        for u, f in self.panel.items():
            f.find("conNum").text = "-1"
            b = lvheap.parse_bounds(f.findtext("ddo/bounds"))
            h, w = b[2] - b[0], b[3] - b[1]
            top, left, seen = self.panel_spot(boxes, self.view(pane), h, w)
            if not seen:
                self.notes.append("%s %r stands outside of the visible panel at (%d, %d), left and top: no free place of %d x %d px is in view"
                                  % (self.now.el[u].tag, un(self.now.el[u].get("_name") or ""), left, top, w, h))
            f.find("ddo/bounds").text = lvheap.fmt_bounds((top, left, top + h, left + w))
            boxes.append(([top, left, top + h, left + w], False))
            z.insert(0, f)
            ET.SubElement(dl, "SL__arrayElement", {"uid": f.get("uid")})
            con = self.now.el[u].get("conIdx")
            if con is not None:
                self.connect(f, int(con), self.now.el[u])
        _set_count(z)
        _set_count(dl)
        self.fp_dirty = True

    @staticmethod
    def view(pane):
        """The part of the panel its window shows, as (top, left, bottom, right), or None. The pane's part 28 is its
        content without scroll bars; `origin` is (x, y) of the scroll position with the sign turned."""
        part = next((q for q in (pane.find("partsList") if pane.find("partsList") is not None else []) if q.findtext("partID") == "28"), None)
        if part is None or not part.findtext("bounds"):
            return None
        t, l, b, r = lvheap.parse_bounds(part.findtext("bounds"))
        m = re.fullmatch(r"\((-?\d+), (-?\d+)\)", (pane.findtext("origin") or "").strip())
        x, y = (-int(m[1]), -int(m[2])) if m else (0, 0)
        return (y, x, y + b - t, x + r - l) if b > t and r > l else None

    @staticmethod
    def panel_spot(boxes, view, h, w):
        """(top, left, is it in view) of a new control: the free place in view that is nearest to under the others at the
        left, else under everything. A decoration is no obstacle where it holds the whole control."""
        gap = GAP // 2
        low = max([b[2] for b, _ in boxes] or [view[0] if view else 0])
        left = min([b[1] for b, _ in boxes] or [(view[1] if view else 0) + GAP])
        if view:
            left = max(left, view[1] + gap)

            def free(t, l):
                for b, deco in boxes:
                    if l < b[3] + gap and b[1] < l + w + gap and t < b[2] + gap and b[0] < t + h + gap \
                            and not (deco and b[0] <= t and b[1] <= l and t + h <= b[2] and l + w <= b[3]):
                        return False
                return True
            want = max((b[2] for b, _ in boxes if b[2] < view[2]), default=view[0]) + GAP
            spots = [(abs(t - want) * 2 + abs(l - left), t, l) for t in range(view[0] + gap, view[2] - h - gap + 1, 8)
                     for l in range(left, view[3] - w - gap + 1, 8) if free(t, l)]
            if spots:
                return min(spots)[1:] + (True,)
        top = low + 2 * GAP + 8
        return top, left, view is None

    def take_panel(self, u):
        """A control off the panel. What names one, counted over 130 of NI's examples (690 controls, 2026-12-28): its terminal,
        the panel's ddoList, a pane slot, and linked nodes, references, events and locals - refused as long as one is left."""
        el = self.was.el[u]
        what = "%s %r" % (el.tag, un(el.get("_name") or ""))
        f = next((x for x in self.fp.iter("SL__arrayElement") if x.get("class") == "fPDCO" and x.find("ddo") is not None and x.find("ddo").get("uid") == u), None)
        home = next((p for p in self.fp.iter() if f in list(p)), None) if f is not None else None
        order = self.fp.find("root/ddoList")
        if home is None or home.tag != "zPlaneList" or order is None or f.get("uid") not in [e.get("uid") for e in order]:
            raise Refusal("panelRemoved", "%s is no object of its own on the panel" % what)
        own = {x.get("uid") for x in f.iter() if x.get("uid") and x.get("class")}
        if any(c.get("uid") == f.get("uid") for c in self.fp.iter("ConnectionDCO")):
            raise Refusal("panelRemoved", "%s is a terminal of the connector pane: every caller that wires it would break" % what)
        if int(f.findtext("termListLength") or 1) > 1:
            raise Refusal("panelRemoved", "%s still has a local variable" % what)
        if any(x.find("ddo") is not None and not len(x.find("ddo")) and x.find("ddo").get("uid") in own for x in self.bd.iter("SL__arrayElement")
               if x.get("class") in heap_edit.HGROW_NODES + ("ctlRefConst",)):
            raise Refusal("panelRemoved", "%s still has a reference or a linked Property or Invoke Node" % what)
        if any((x.text or "").strip() in own for x in self.bd.iter("ddoUID")):
            raise Refusal("panelRemoved", "an event frame still handles %s" % what)
        links = self.main_raw.find("LIfp")
        if any(heap_edit._hex(o.text) in {int(x) for x in own} for r in (links.iter() if links is not None else [])
               for l in heap_edit._offset_lists(r) or [] for o in l):
            raise Refusal("panelRemoved", "%s is linked to a file (a typedef or a class)" % what)
        # a local names its control by the place in ddoList: those behind the one that goes move up
        locals_ = [(g, self._local_target(g)) for g in self.bd.iter("SL__arrayElement") if g.get("class") == "gRef" and g.find("connectorTM") is None]
        if any(t is None for _, t in locals_):
            raise Refusal("panelLinkUnknown", "a local variable's control was not found on the panel")
        t = next(t for (x, n, k, s), t in self.ends().items() if x == u)
        b = None
        if t in self.defs:      # not when it went with the frame it stood in
            b = lvheap.parse_bounds(self.defs[t].findtext("bounds"))
            self.old_ids = getattr(self, "old_ids", {})
            self.old_ids[u] = (t, [x.get("uid") for x in self.defs[t].iter() if x.get("uid") and x.get("class")])
            self._remove_object(t)
        home.remove(f)
        _set_count(home)
        for e in [e for e in order if e.get("uid") == f.get("uid")]:
            order.remove(e)
        _set_count(order)
        uids = [e.get("uid") for e in order]
        for g, c in locals_:
            dco, i = g.find("termList/SL__arrayElement/dco"), uids.index(c.get("uid"))
            at = dco.find("paramIdx")
            if at is not None and i:
                at.text = str(i)
            elif at is not None:
                dco.remove(at)      # LabVIEW leaves a place of 0 out
        self.fp_dirty = True
        return b

    def connect(self, f, slot, el):
        """The control on a free slot of the connector pane: its conNum, the pane's list and both pane types."""
        cons = self.fp.find("root/conPane/cons")
        at, i = {}, -1
        for c in cons:
            i = int(c.get("index")) if c.get("index") else i + 1
            at[i] = c
        if slot in at or slot >= int(cons.get("elements")):
            raise Refusal("slotTaken", "terminal %d of the connector pane is not free" % slot)
        new = ET.Element("SL__arrayElement", {"class": "ConpaneConnection"})
        ET.SubElement(new, "ConnectionDCO", {"uid": f.get("uid")})
        at[slot] = new
        n = cons.get("elements")
        for c in list(cons):
            cons.remove(c)
        for k in sorted(at):
            at[k].set("index", str(k)) if k else at[k].attrib.pop("index", None)
            cons.append(at[k])
        cons.set("elements", n)
        num = f.find("conNum")
        if slot:
            num.text = str(slot)
        else:
            f.remove(num)
        fl = f.find("objFlags")
        out = el.tag == "Indicator"
        kind = el.get("connection") or "required"      # as the composer reads one left out
        if kind not in WRAPPER:
            raise Refusal("connectionKind", "a new terminal that is `%s` is not written yet" % kind)
        if fl is None:
            fl = ET.Element("objFlags")
            f.insert(0, fl)
        fl.text = str(int(fl.text or 0) & ~0x280 | 0x10000 | WRAPPER[kind] | (1 if out else 0))
        self.slots = getattr(self, "slots", []) + [(slot, f, out, kind)]

    def set_name(self, u):
        """The name a call, function or structure shows on the diagram (`nodeLabel`)."""
        n = next((x for x in self.bd.iter("SL__arrayElement") if x.get("uid") == u and x.find("bounds") is not None
                  and x.get("class") not in ("signal", "label")), None)
        if n is None:
            raise Refusal("objectNotFound", "%s %s has no box of its own on the diagram" % (self.now.el[u].tag, u))
        text = self.now.el[u].get("nodeLabel")
        if text:
            aixml2vi.put_node_label(n, un(text), self.alloc)
        elif n.find("label") is not None:
            aixml2vi._set_flag(n.find("label"), aixml2vi.FP_HIDDEN_BIT, True)

    def set_default(self, u):
        """A control's default value, or a ring's or enum's items: out of the composed twin, the control itself stays."""
        if self.now.el[u].tag == "Constant":
            new = self.donor.array_dco(u)
            if new is None:
                raise Refusal("objectNotFound", "the composed constant %s holds no value" % u)
            self.array_dco(u).find("ConstValue").text = new.findtext("ConstValue")
            return

        def of(fp, ddo):
            f = next((x for x in fp.iter("SL__arrayElement") if x.get("class") == "fPDCO" and x.find("ddo") is not None and x.find("ddo").get("uid") == ddo), None)
            if f is None:
                raise Refusal("objectNotFound", "control %s is no object of its own on the panel" % u)
            return f
        old, new = of(self.fp, u), of(self.donor.fp, u)
        tid = lambda e: int(lvheap.TYPEID_RE.fullmatch(e.findtext("typeDesc").strip()).group(1))
        was, now = self.was.el[u], self.now.el[u]
        if was.get("description") != now.get("description"):
            a, b = old.find("ddo"), new.find("ddo").find("description")
            c = a.find("description")
            if c is not None:
                a.remove(c)
            if b is not None:
                b = copy_el(b)
                if b.get("uid"):
                    b.set("uid", str(self.alloc()))
                td = a.find("typeDesc")
                a.insert(list(a).index(td) if td is not None else len(a), b)
            self.fp_dirty = True
        if was.get("buttonText") != now.get("buttonText"):
            a, b = old.find("ddo"), new.find("ddo")
            if a.get("class") != "stdBool" or b.get("class") != "stdBool":
                raise Refusal("elementChanged", "%s %s is no Boolean of its own on the panel: its text stays" % (now.tag, u))
            wanted = now.get("buttonText")
            aixml2vi.set_button_text(a, ",".join(aixml2vi.BUTTON_TEXT.get(aixml2vi._style_id(a), [])) if wanted is None else wanted,
                                     self.alloc, aixml2vi._button_text_part(b))
            self.fp_dirty = True
        if was.get("value") == now.get("value") and was.get("items") == now.get("items"):
            return
        if was.get("items") != now.get("items"):
            if old.find("ddo").get("class") != new.find("ddo").get("class") or old.find("ddo").get("class") != "stdRing":
                raise Refusal("elementChanged", "the items of %s %s cannot be changed: it is a %s" % (now.tag, u, old.find("ddo").get("class")))
            a, b = (next((p for p in x.iter("SL__arrayElement") if p.get("class") == "multiLabel" and p.find("buf") is not None), None) for x in (old, new))
            if a is None or b is None or old.find("ddo/ringSparseValues") is not None:
                raise Refusal("elementChanged", "the items of %s %s are not stored as a plain list" % (now.tag, u))
            a.find("buf").text = b.findtext("buf")
            for x, y in ((old, new), (old.find("ddo"), new.find("ddo"))):
                x.find("typeDesc").text = "TypeID(%d)" % self.types.heap_id(self.donor.reader.b.heap_type_tree(tid(y), snapshot=True))
        a, b = old.find("DefaultData"), new.find("DefaultData")
        if a is not None:
            old.remove(a)
        if b is not None:
            old.append(copy_el(b))
        self.fp_dirty = True

    def save(self):
        if getattr(self, "slots", None):
            self.write_slots()
        if getattr(self, "fpex_add", 0):
            sec = self.main_raw.find("FPEx/Section")
            if sec is not None and sec.get("File"):
                p = os.path.join(self.dir, sec.get("File"))
                data = heap_edit._read(p)
                n = int.from_bytes(data[:4], "big") if len(data) >= 4 else -1
                if n > 0 and len(data) == 4 + 4 * n and n == self.fpex_before:
                    heap_edit._write(p, (n + self.fpex_add).to_bytes(4, "big") + data[4:] + b"\0" * (4 * self.fpex_add))
        super().save()
        if self.description is not None:
            text = os.path.join(self.dir, "lvmcp-description.txt")
            heap_edit._write(text, self.description.encode("utf-8"))
            import contextlib, io, runpy
            with contextlib.redirect_stdout(io.StringIO()):
                code = runpy.run_path(os.path.join(HERE, "..", "pylv-set-description.py"))["main"](["", self.main_xml, text])
            os.remove(text)
            if code:
                raise Refusal("notWritable", "the VI's description could not be written")

    def write_slots(self):
        """The two pane types (CONP, CPC2) name each slot's type by flat id: both rewritten at the end of the list."""
        sec = self.main_raw.find("VCTP/Section")
        top = sec.find("TopLevel")
        flat = [t for t in sec if t.tag == "TypeDesc"]
        shift = int(self.main_raw.find("DTHP/Section/TypeDescSlice").get("IndexShift"))
        entry = {int(t.get("Index")): t for t in top}
        ids = {int(self.main_raw.find("%s/Section/TypeDesc" % b).get("TypeID")) for b in ("CONP", "CPC2") if self.main_raw.find(b) is not None}
        for cid in sorted(ids):
            fn = copy_el(flat[int(entry[cid].get("FlatTypeID"))])
            kids = [c for c in fn if c.tag == "TypeDesc"]
            for slot, f, out, conn in self.slots:
                hid = int(lvheap.TYPEID_RE.fullmatch(f.findtext("typeDesc").strip()).group(1))
                kids[slot].set("TypeID", entry[shift + hid - 1].get("FlatTypeID"))
                kids[slot].set("Flags", "0x%04X" % (SLOT[conn] | (0x100 if out else 0)))
            sec.insert(list(sec).index(top), fn)
            entry[cid].set("FlatTypeID", str(len(flat)))
            flat.append(fn)


def differences(was, now, is_, fresh=()):
    """What the written file (`is_`, read back) holds that the edited document does not, and the other way round: [] when
    they are the same. An element of the original goes by its uid, a new or exchanged one (`fresh`) by its kind and name."""
    fresh = set(fresh)

    def key(doc, u, back):
        if u in was.el and (back or u not in fresh):
            return u
        e = doc.el[u]
        # a polymorphic call goes by the instance: the one composed may name nothing else
        name = un(e.get("_name") or e.get("instance") or e.get("target") or "") if e.tag not in BORDER + ("Constant", "FreeLabel") else ""
        return "new %s %s" % (e.tag, re.split(r"[:\\\\/]", name)[-1])

    def facts(doc, back):
        out = collections.Counter()
        for u, e in doc.el.items():
            k = key(doc, u, back)
            p = doc.up[u]
            out["%s stands on %s" % (k, "root" if p == "root" else key(doc, p, back))] += 1
            if k == u:
                for a, v in doc.rest(u).items():
                    out["%s %s %s has %s=%s" % (e.tag, u, un(e.get("_name") or ""), a, plain(v) if a == "value" else v)] += 1
        for src, sinks in doc.wires().items():
            out["a wire from %s %s to %s" % (key(doc, src[0], back), src[1], "; ".join(
                sorted("%s %s" % (key(doc, x[0], back), x[1]) for x in sinks)))] += 1
        out["the VI's description: " + un(doc.root.get("description") or "").replace("\r\n", "\n")] += 1
        return out

    def plain(v):
        try:
            return repr(float(v))
        except ValueError:
            return v
    a, b = facts(now, False), facts(is_, True)
    # every event frame has its data node, a filter event's its filter node: one the document leaves out is the composer's
    own = tuple("new Node %s stands on" % n for n in patch_cases.EVENT_NODES)
    return ["not in the file: " + x for x in a - b] + ["only in the file: " + x for x in b - a if not x.startswith(own)]


def read_back(main_xml, vi):
    """The document of a written file, as vi2aixml.py exports it; vi is the path it stands at, for its links."""
    p = heap_edit.DiagramEdit(main_xml, os.path.abspath(vi))
    # the bundle where the reader takes it whole (claude/codegen-integration), its main tree where it does not
    code, b = vi2aixml.set_typedef_ctls.__code__, p.reader.b
    takes = code.co_varnames[:code.co_argcount]
    heaps = {"heaps": (b.fp, b.bd)} if "heaps" in takes else {}       # without them an array's typedef element is not read back
    vi2aixml.set_typedef_ctls(p.aixml, b if "bundle" in takes else b.main, os.path.abspath(vi), **heaps)
    vi2aixml.escape_illegal_xml_chars(p.aixml)
    for e in p.aixml.iter("Node"):      # the composer knows more primitives by name than the reader
        if (e.get("_name") or "").startswith("?primResID "):
            e.set("_name", labview_names().get(e.get("_name").split()[1], e.get("_name")))
    return Doc(p.aixml)


def labview_names():
    with open(os.path.join(HERE, "primitive-names-labview.tsv"), encoding="utf-8") as f:
        return dict(l.rstrip("\n").split("\t")[:2] for l in f if l.strip() and not l.startswith("#"))


def esc(s):
    return (s or "").replace("&", "&amp;").replace('"', "&quot;").replace("<", "&lt;").replace(">", "&gt;")


def main(argv):
    vi, x0, x1, out = argv[:4]
    args = argv[4:]
    d = tempfile.mkdtemp(prefix="lvmcp_patch_")
    try:
        main_xml = lvheap.extract(vi, d)
        p = Patch(main_xml, os.path.abspath(vi))
        was, now = Doc(x0), Doc(x1)
        res = p.apply(was, now, args)
        p.save()
        base = os.path.splitext(os.path.basename(main_xml))[0]
        import contextlib, io, runpy
        with contextlib.redirect_stdout(io.StringIO()):
            runpy.run_path(os.path.join(HERE, "..", "pylv-strip-compiled.py"))["main"](d, base)
        tmp = os.path.join(d, "out.vi")
        try:
            lvheap.rebuild(main_xml, tmp)
        except Exception as e:
            raise Refusal("notWritable", str(e)[-300:])
        back = os.path.join(d, "back")
        os.mkdir(back)
        bad = differences(was, now, read_back(lvheap.extract(tmp, back), vi), res["fresh"])
        if bad:
            raise Refusal("notVerified", "; ".join(bad[:5]))
        shutil.copyfile(tmp, out)
        print(json.dumps(res))
        return 0
    except Refusal as r:
        print("CANNOT PATCH (%s): %s" % (r.kind, r), file=sys.stderr)
        return 2
    except (LookupError, AttributeError, TypeError, ValueError) as e:
        print("CANNOT PATCH (internalError): %s" % patch_cases.crashed(e), file=sys.stderr)
        return 2
    finally:
        shutil.rmtree(d, ignore_errors=True)


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
