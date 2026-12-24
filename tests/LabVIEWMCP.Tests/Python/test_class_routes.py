# -*- coding: utf-8 -*-
"""heap_swap.py and heap_graft.py - the file routes of lvai_swap_subvis and lvai_graft_diagram
(2026-12-24), on Fixtures/class-routes.

    python test_class_routes.py <repo root> [class name...]

Run by ClassRouteTests through the bundled interpreter. SWAP: base/C1..C9.vi before the swap, and
labview/ the same VIs after LabVIEW 2026's own {LV.SubVI}/{LV.Constant} Replace: the edit must wire
what LabVIEW wires - compared by element name and terminal, uids aside. GRAFT: a supplied panel, a
scaffold and the wiring the scaffold has.
"""
import contextlib
import importlib.util
import io
import json
import os
import re
import runpy
import shutil
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET

REPO = sys.argv.pop(1) if len(sys.argv) > 1 else os.getcwd()
ONLY = sys.argv[1:]
sys.path.insert(0, os.path.join(REPO, "scripts", "aixml-pylabview"))
import aixml2vi  # noqa: E402
import heap_edit  # noqa: E402
import heap_graft  # noqa: E402
import heap_swap  # noqa: E402
import lvheap  # noqa: E402
import vi2aixml  # noqa: E402

FIX = os.path.join(REPO, "tests", "LabVIEWMCP.Tests", "Fixtures", "class-routes")
PARTS = os.path.join(REPO, "scripts", "aixml-pylabview", "parts")
quiet = lambda: (contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()))


def wiring(text):
    """What feeds what, by name: [(element, terminal, the source's name and terminal)]. A constant,
    a control and a call are named; a structure's tunnel is its kind and `_id`."""
    root = ET.fromstring(re.sub(r"^<\?xml[^>]*>", "", text[:text.rindex("</VI>") + 5]))
    name = {e.get("uid"): "%s %s" % (e.tag, e.get("target") or e.get("selector") or e.get("_name") or e.get("_id"))
            for e in root.iter() if e.get("uid")}
    out = []
    for e in root.iter():
        for key in ("inputs", "selectin", "count"):
            for part in re.split(r",(?=(?:[^,\\]|\\.)*?:\d+\.|[^,:]*:(?:,|$))", e.get(key) or ""):
                m = re.search(r"^(.*?):?(\d+)\.(.*)$", part)
                if m:
                    out.append((name.get(e.get("uid")), key + " " + m.group(1), name.get(m.group(2)), m.group(3)))
    return sorted(map(str, out))


class Base(unittest.TestCase):
    maxDiff = None

    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="classroutes_")
        self.dir = os.path.join(self.tmp, "w")

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def extract(self, vi, name):
        a, b = quiet()
        with a, b:
            return lvheap.extract(vi, os.path.join(self.tmp, name))

    def export(self, vi):
        out = os.path.join(self.tmp, "export.xml")
        a, b = quiet()
        with a, b:
            vi2aixml.main([vi, out])
        with open(out, encoding="utf-8") as f:
            return f.read()

    def write(self, edit, vi):
        """Save, strip, rebuild over the VI: the tool's own sequence."""
        edit.save()
        main = edit.main_xml
        a, b = quiet()
        with a, b:
            argv, sys.argv = sys.argv, ["pylv-strip-compiled.py", os.path.dirname(main), os.path.splitext(os.path.basename(main))[0]]
            try:
                runpy.run_path(os.path.join(REPO, "scripts", "pylv-strip-compiled.py"), run_name="__main__")
            except SystemExit:
                pass
            finally:
                sys.argv = argv
            lvheap.rebuild(main, vi)


class SwapBase(Base):
    def setUp(self):
        super().setUp()
        shutil.copytree(os.path.join(FIX, "base"), self.dir)

    def at(self, *rel):
        return os.path.join(self.dir, *rel)

    def swap(self, vi, nodes, consts=(), dry_run=False):
        """nodes: [(socket, target)], consts: [(label, path)]; -> the edit's answer, VI written."""
        vi = self.at(vi)
        edit = heap_swap.SwapEdit(self.extract(vi, "e"), vi)
        edit.class_paths = [p for _, p in consts if p.endswith(".lvclass")]
        edit.search = [self.dir, self.at("Dev"), self.at("Mid")]
        args = ["--parts", PARTS] + [x for d in edit.search for x in ("--search", d)]
        r = edit.swap({"swaps": [{"socket": s, "target": t} for s, t in nodes],
                       "constants": [{"label": l, "path": p} for l, p in consts]}, compose_args=args, dry_run=dry_run)
        if dry_run or r.get("nothingWritten"):
            return r
        self.write(edit, vi)
        back = heap_swap.SwapEdit(self.extract(vi, "back"), vi)
        self.assertEqual({"verified": True, "missing": []},
                         {k: v for k, v in back.check_swap(json.loads(json.dumps(r))).items() if k in ("verified", "missing")})
        return r

    def like_labview(self, vi):
        """Our VI wires what LabVIEW's own Replace left; both read by the same reader."""
        other = os.path.join(self.tmp, "lv")
        shutil.copytree(self.dir, other)
        shutil.copy(os.path.join(FIX, "labview", vi), other)
        ours, theirs = self.export(self.at(vi)), self.export(os.path.join(other, vi))
        self.assertEqual(wiring(theirs), wiring(ours))
        kinds = lambda t: sorted(re.findall(r'<Constant [^>]*?type="([^"]*)"', t))
        self.assertEqual(kinds(theirs), kinds(ours))
        return ours


class SwapPlain(SwapBase):
    def test_two_sockets_whose_targets_are_each_others_names(self):
        r = self.swap("C1.vi", [("SockA.vi", self.at("Dbl.vi")), ("Inc.vi", self.at("SockA.vi"))])
        self.like_labview("C1.vi")
        self.assertNotIn("Inc.vi", self.export(self.at("C1.vi")))
        self.assertGreaterEqual(len(r["swapped"]), 2)

    def test_a_socket_on_several_nodes_is_swapped_everywhere(self):
        r = self.swap("C2.vi", [("SockA.vi", self.at("Inc.vi"))])
        self.assertGreaterEqual(len(r["swapped"]), 2)
        self.like_labview("C2.vi")

    def test_one_uid_swaps_that_node_alone(self):
        vi = self.at("C2.vi")
        edit = heap_swap.SwapEdit(self.extract(vi, "u"), vi)
        hits = edit.calls_named("SockA.vi")
        nodes, _, answer = edit.plan({"swaps": [{"socket": "SockA.vi", "target": self.at("Inc.vi"),
                                                 "uid": hits[1][0].get("uid")}]})
        self.assertEqual([hits[1][1]], [n["old"] for n in nodes])

    def test_every_other_object_stays_where_it_was(self):
        places = lambda n: {e.get("uid"): e.findtext("bounds") for e in heap_swap.SwapEdit(self.extract(self.at("C1.vi"), n), self.at("C1.vi")).bd.iter("SL__arrayElement") if e.get("class") in ("sRN", "iUse", "node", "prim")}
        was = places("p0")
        self.swap("C1.vi", [("SockA.vi", self.at("Dbl.vi"))])
        now = places("p1")
        self.assertEqual({k: v.split(",")[:2] for k, v in was.items() if v}, {k: now[k].split(",")[:2] for k, v in was.items() if v})


class SwapClass(SwapBase):
    def test_accessors_and_the_class_constant_that_feeds_them(self):
        d = self.at("Dev", "Dev.lvclass")
        self.swap("C4.vi", [("S Write.vi", self.at("Dev", "Write Gain.vi")), ("S Read.vi", self.at("Dev", "Read Gain.vi"))], [("Seed1", d)])
        text = self.like_labview("C4.vi")
        self.assertIn("Dev.lvclass:Write Gain.vi", text)
        self.assertIn('type="ref{UDClassInst}"', text)

    def test_three_calls_and_the_methods_beside_the_accessors(self):
        d = self.at("Dev", "Dev.lvclass")
        self.swap("C3.vi", [("S Write.vi", self.at("Dev", "Write Gain.vi")), ("S Compute.vi", self.at("Dev", "Compute.vi")),
                            ("S Read.vi", self.at("Dev", "Read Gain.vi"))], [("Seed1", d)])
        self.like_labview("C3.vi")

    def test_a_loop_or_case_between_the_calls_takes_the_new_type(self):
        for vi in ("C8.vi", "C9.vi"):
            with self.subTest(vi):
                shutil.rmtree(os.path.join(self.tmp, "e"), ignore_errors=True)
                shutil.rmtree(os.path.join(self.tmp, "back"), ignore_errors=True)
                shutil.rmtree(os.path.join(self.tmp, "lv"), ignore_errors=True)
                r = self.swap(vi, [("S Write.vi", self.at("Dev", "Write Gain.vi")), ("S Read.vi", self.at("Dev", "Read Gain.vi"))],
                              [("Seed1", self.at("Dev", "Dev.lvclass"))])
                self.assertGreater(r["passThroughRetyped"], 0)
                self.like_labview(vi)

    def test_a_dispatch_output_that_would_carry_the_child_on_is_labviews(self):
        with self.assertRaises(heap_edit.Refusal) as c:
            self.swap("C7.vi", [("Dev.lvclass:Plain.vi", self.at("Dev", "Stat.vi"))], [("Obj", self.at("Mid", "Mid.lvclass"))])
        self.assertEqual("typePropagates", c.exception.kind)


class SwapTypedef(SwapBase):
    def test_a_typedef_a_queue_hands_on_is_labviews(self):
        with self.assertRaises(heap_edit.Refusal) as c:
            self.swap("C6.vi", [], [("M", self.at("Types", "Mode.ctl"))])
        self.assertEqual("typePropagates", c.exception.kind)

    def test_a_typed_call_with_its_constants(self):
        self.swap("C5.vi", [("S Typed.vi", self.at("Dev", "Typed.vi"))],
                  [("Seed1", self.at("Dev", "Dev.lvclass")), ("Mode0", self.at("Types", "Mode.ctl"))])
        self.assertIn("Mode.ctl", re.search(r'<Constant [^>]*_name="Mode0"[^>]*>', self.like_labview("C5.vi")).group(0))


class SwapRefused(SwapBase):
    def test_what_is_not_there_is_answered_and_nothing_is_written(self):
        r = self.swap("C1.vi", [("SockA.vi", self.at("Dbl.vi")), ("Nope.vi", self.at("Dbl.vi"))])
        self.assertTrue(r["nothingWritten"])
        self.assertEqual(["Nope.vi"], r["socketsNotOnDiagram"])
        r = self.swap("C6.vi", [], [("Nobody", self.at("Types", "Mode.ctl"))])
        self.assertTrue(r["nothingWritten"])
        self.assertEqual({"Nobody": 0}, r["constantMatches"])

    def test_another_pane_a_node_named_twice_and_a_ctl_target(self):
        for nodes, kinds in (([("SockA.vi", self.at("Dev", "Compute.vi"))], None),
                             ([("SockA.vi", self.at("Dbl.vi")), ("SockA.vi", self.at("Inc.vi"))], ("nodeNamedTwice",)),
                             ([("SockA.vi", self.at("Types", "Mode.ctl"))], ("targetKindNotSupported",))):
            shutil.rmtree(os.path.join(self.tmp, "e"), ignore_errors=True)
            with open(self.at("C1.vi"), "rb") as f:
                was = f.read()
            with self.assertRaises(heap_edit.Refusal) as c:
                self.swap("C1.vi", nodes)
            if kinds:
                self.assertIn(c.exception.kind, kinds)
            with open(self.at("C1.vi"), "rb") as f:
                self.assertEqual(was, f.read())


class GraftBase(Base):
    def setUp(self):
        super().setUp()
        shutil.copytree(os.path.join(FIX, "graft"), self.dir)

    def graft(self, out="Out.vi", scaffold="Scaffold.vi", panel="Panel.vi", **spec):
        panel, scaffold, out = (os.path.join(self.dir, x) for x in (panel, scaffold, out))
        os.makedirs(os.path.dirname(out), exist_ok=True)
        shutil.copy(panel, out)
        shutil.rmtree(os.path.join(self.tmp, "g"), ignore_errors=True)
        shutil.rmtree(os.path.join(self.tmp, "gb"), ignore_errors=True)
        edit = heap_graft.GraftEdit(self.extract(out, "g"), out)
        spec = dict({"scaffoldViPath": scaffold, "panelViPath": panel}, **spec)
        edit.spec_scaffold = scaffold
        edit._move_panel_links(panel)
        r = edit.graft(spec, compose_args=["--parts", PARTS, "--search", self.dir])
        self.write(edit, out)
        back = heap_graft.GraftEdit(self.extract(out, "gb"), out)
        c = back.check_graft(json.loads(json.dumps(r)))
        self.assertTrue(c["verified"], c)
        return r, self.export(out)


class GraftWires(GraftBase):
    def test_the_program_of_the_scaffold_stands_on_the_supplied_panel(self):
        r, text = self.graft()
        self.assertEqual(wiring(self.export(os.path.join(self.dir, "Scaffold.vi"))), wiring(text))
        self.assertEqual(["Spare"], r["unused"])
        self.assertEqual([], r["newControls"])
        for part in ("Panel Close?", 'element="B"', "Go adds A and B", 'caption="The A"', 'format="%.3f"', "Mode.ctl"):
            self.assertIn(part, text)

    def test_descriptions_come_along_only_when_asked(self):
        self.assertIn("New text of A", self.graft()[1])
        text = self.graft(copyDescriptions=False)[1]
        self.assertIn("Supplied text of A", text)
        self.assertNotIn("New text of A", text)

    def test_a_latched_button_changes_its_action_only_by_name(self):
        latched = lambda t: re.findall(r'<Control [^>]*_name="(\w+)"[^>]*style="latched"', t)
        both = lambda t: set(re.findall(r'_name="(Go|Stop)"(?=[^>]*style="latched")', t))
        self.assertEqual({"Go", "Stop"}, both(self.graft()[1]), latched)
        self.assertEqual({"Stop"}, both(self.graft(switchControls=["Go"])[1]))

    def test_another_folder_keeps_the_panels_typedef(self):
        _, text = self.graft(out=os.path.join("far", "deep", "Out.vi"))
        self.assertIn("Mode.ctl", text)
        main = ET.parse(self.extract(os.path.join(self.dir, "far", "deep", "Out.vi"), "far")).getroot()
        paths = {tuple(c.text or "" for c in p.findall("String")) for p in main.iter("LinkSavePathRef")
                 if (p.findall("String") or [None])[-1] is not None and p.findall("String")[-1].text == "Mode.ctl"}
        self.assertTrue(paths)
        self.assertEqual({3}, {len([c for c in p if not c]) for p in paths}, paths)


class GraftEvents(GraftBase):
    """AN EVENT NAMES THE CONTROL IN A TYPEDEF'S HOLDER (its part 8010), a bound reference the holder,
    as in NI's own VIs. With the holder a Value Change never fired and nothing said so (2026-12-24)."""

    def targets(self, vi, name):
        """{label: "body" | "holder" | "control"} of what the events of a VI name."""
        main = self.extract(vi, name)
        fp, bd = (ET.parse(main[:-4] + x).getroot() for x in ("_FPHb.xml", "_BDHb.xml"))
        wanted = {e.text for e in bd.iter("ddoUID")} - {"0"}
        out = {}
        for dco in fp.iter():
            ddo = dco.find("ddo") if dco.get("class") == "fPDCO" else None
            if ddo is None:
                continue
            if ddo.get("uid") in wanted:
                out[vi2aixml.label_text(ddo)] = "holder" if ddo.get("class") == "typeDef" else "control"
            for part in ddo.findall("partsList/SL__arrayElement"):
                if part.findtext("partID") == "8010" and part.get("uid") in wanted:
                    out[vi2aixml.label_text(ddo)] = "body"
        return out

    def compose(self, text, name, *extra):
        src, vi = (os.path.join(self.dir, name + x) for x in (".xml", ".vi"))
        with open(src, "w", encoding="utf-8") as f:
            f.write(text)
        a, b = quiet()
        with a, b:
            rc = aixml2vi.main([src, vi, "--parts", PARTS, "--search", self.dir])
        self.assertEqual(0, rc)
        return vi

    def test_a_scaffold_composed_before_the_fix_is_put_right(self):
        old = self.targets(os.path.join(self.dir, "Scaffold.vi"), "old")
        self.assertEqual("holder", old["Mode"], "the fixture is the scaffold of before the fix")
        self.graft()
        self.assertEqual(dict(old, Mode="body"), self.targets(os.path.join(self.dir, "Out.vi"), "new"))

    def test_the_composer_names_the_control_in_the_holder(self):
        text = self.export(os.path.join(self.dir, "Scaffold.vi"))
        self.assertIn("Mode.ctl", text)
        got = self.targets(self.compose(text, "Again"), "again")
        self.assertEqual("body", got["Mode"])
        self.assertEqual("control", got["Go"])

    def test_a_typedef_bound_later_takes_the_event_and_keeps_the_property_nodes(self):
        """lvai_bind_pane_typedef on a VI that has both: the event stayed on the holder, and a property
        node's class index (oMId) stood still while the type list moved - eBad, "Invalid property"."""
        text = self.export(os.path.join(self.dir, "Scaffold.vi"))
        text = re.sub(r'(<Control [^>]*_name="Mode"[^>]*?) ctl="[^"]*"', r'\1 conIdx="0" connection="recommended"', text)
        self.assertNotIn("Mode.ctl", text)
        vi = self.compose(text, "Late")
        self.assertEqual("control", self.targets(vi, "late")["Mode"])
        spec = importlib.util.spec_from_file_location("bind_typedef", os.path.join(REPO, "scripts", "pylv-bind-typedef.py"))
        bind = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(bind)

        def classes(main):
            b = lvheap.Bundle(main)
            return [ET.tostring(b.tree(b.toplevel[int(o.text, 16)])) for o in ET.parse(main[:-4] + "_BDHb.xml").getroot().iter("oMId")
                    if int(o.text or "0", 16)]
        main = self.extract(vi, "bind")
        before = classes(main)
        self.assertTrue(before)
        b = bind.Bind(main, vi)
        b.prepare_control("Mode", os.path.join(self.dir, "Mode.ctl"))
        b.apply()
        b.save()
        self.assertEqual(before, classes(main))
        with contextlib.redirect_stdout(io.StringIO()):
            lvheap.rebuild(main, vi)
        self.assertEqual("body", self.targets(vi, "bound")["Mode"])

    def test_the_reader_names_the_control_either_way(self):
        self.graft()
        frames = lambda vi: sorted(re.findall(r'selector="([^"]*)"', self.export(os.path.join(self.dir, vi))))
        self.assertEqual(frames("Scaffold.vi"), frames("Out.vi"))
        self.assertTrue(any("Mode" in f for f in frames("Out.vi")), frames("Out.vi"))


class GraftTypes(GraftBase):
    def test_a_property_nodes_class_follows_the_type_table(self):
        """oMId is an index into the type list as hex text: types put in before it move it."""
        edit = heap_edit.DiagramEdit(self.extract(os.path.join(self.dir, "Scaffold.vi"), "om"))
        top = lambda root: [e.get("FlatTypeID") for e in root.find("VCTP/Section/TopLevel")]
        named = lambda e: [top(ET.parse(e.main_xml).getroot())[int(o.text, 16) - 1] for o in e.bd.iter("oMId") if int(o.text or "0", 16)]
        before = named(edit)
        self.assertTrue(before, "the scaffold has a property node")
        types = edit.TypeAppender(edit)
        for n in ("Brand", "New"):
            types.heap_id(ET.fromstring('<TypeDesc Type="NumFloat64" Format="inline" Label="%s" />' % n))
        types.write()
        raw = types.sec.find("TopLevel")
        after = [list(raw)[int(o.text, 16) - 1].get("FlatTypeID") for o in edit.bd.iter("oMId") if int(o.text or "0", 16)]
        self.assertEqual(before, after)


class SwapComposer(SwapBase):
    """What the composer and the reader learned for the class routes."""

    def compose(self, body, name="New.vi"):
        src = os.path.join(self.dir, "new.xml")
        with open(src, "w", encoding="utf-8") as f:
            f.write('<VI _name="%s" description="t">%s</VI>' % (name, body))
        err = io.StringIO()
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(err):
            rc = aixml2vi.main([src, os.path.join(self.dir, name), "--parts", PARTS, "--search", self.dir])
        return rc, err.getvalue()

    def control(self, uid, label, cls):
        return '<Control _name="%s" type="ref{UDClassInst}" class="%s" uid="%d" value="" outputs="value:%d.value"/>' % (label, cls, uid, uid)

    def test_one_class_name_at_two_paths_is_refused(self):
        other = os.path.join(self.dir, "copy", "Dev")
        shutil.copytree(os.path.join(self.dir, "Dev"), other)
        here, there = (os.path.join(d, "Dev.lvclass").replace("\\", "\\5C") for d in (os.path.join(self.dir, "Dev"), other))
        call = '<Call target="Dev.lvclass\\3ARead Gain.vi" uid="4210" inputs="%s:4201.value"/>'
        name = next(t for t, _ in [(x.get("_name"), 0) for x in ET.fromstring(re.sub(r"^<\?xml[^>]*>", "", self.pane_of("Read Gain.vi")))
                                   .iter("Control") if "UDClassInst" in (x.get("type") or "")])
        answers = [self.compose(self.control(4201, "A", c) + call % name) for c in (here, there)]
        self.assertEqual([0, 2], sorted(rc for rc, _ in answers), answers)
        err = next(e for rc, e in answers if rc)
        self.assertIn("two classes of one name, Dev.lvclass", err)
        self.assertIn(other, err)

    def pane_of(self, member):
        text = self.export(os.path.join(self.dir, "Dev", member))
        return text[:text.rindex("</VI>") + 5]

    def test_the_root_class_needs_no_file(self):
        rc, err = self.compose(self.control(4201, "Any", "LabVIEW Object"))
        self.assertEqual(0, rc, err)
        self.assertNotIn(".lvclass", self.export(os.path.join(self.dir, "New.vi")))

    def test_a_class_a_library_took_in_since_is_named_with_it(self):
        c = aixml2vi.Composer.__new__(aixml2vi.Composer)
        c.search_dirs, c.resolver = [os.path.join(self.dir, "Dev")], None
        self.assertEqual("Dev.lvclass", c._class_name_now("Dev.lvclass"))
        path = os.path.join(self.dir, "Dev", "Dev.lvclass")
        with open(path, encoding="utf-8", errors="surrogateescape", newline="") as f:
            text = f.read()
        i = text.index("<Property ")
        with open(path, "w", encoding="utf-8", errors="surrogateescape", newline="") as f:
            f.write(text[:i] + '<Property Name="NI.Lib.ContainingLib" Type="Str">App.lvlib</Property>' + text[i:])
        c.resolver = None
        self.assertEqual("App.lvlib:Dev.lvclass", c._class_name_now("Dev.lvclass"))
        self.assertEqual("Other.lvlib:Dev.lvclass", c._class_name_now("Other.lvlib:Dev.lvclass"))
        self.assertEqual("Nowhere.lvclass", c._class_name_now("Nowhere.lvclass"))

    def test_a_callee_written_again_is_read_again(self):
        vi = os.path.join(self.dir, "Probe.vi")
        read = lambda: sorted(str(v) for v in vi2aixml.callee_slots(vi).items())
        shutil.copy(os.path.join(self.dir, "Inc.vi"), vi)
        first = read()
        self.assertTrue(first)
        shutil.copy(os.path.join(self.dir, "S Typed.vi"), vi)
        os.utime(vi, (1, 1))
        self.assertNotEqual(first, read())


class GraftRefused(GraftBase):
    def refused(self, kind, **k):
        with self.assertRaises(heap_edit.Refusal) as c:
            self.graft(**k)
        self.assertEqual(kind, c.exception.kind, str(c.exception))
        return str(c.exception)

    def test_a_scaffold_that_does_not_fit(self):
        self.assertIn("ctl=", self.refused("typePropagates", scaffold="SPlain.vi"))
        self.refused("controlTypeMismatch", scaffold="SType.vi")
        self.assertIn("Extra", self.refused("scaffoldControlsNotOnPanel", scaffold="SNew.vi"))

    def test_a_new_control_is_added_when_allowed(self):
        r, text = self.graft(scaffold="SNew.vi", allowNewControls=True)
        self.assertEqual(["Extra"], r["newControls"])
        self.assertRegex(text, r'<Indicator [^>]*_name="Extra"')


class NamesOutsideAscii(SwapBase):
    """One name, two encodings (2026-12-24): umlaut/caller.vi was saved by LabVIEW 2026 and calls
    `Erhöhe.vi` and two accessors of `Gerät.lvclass` - the names in Windows-1252, their paths as
    PTH2 in UTF-8."""
    CALLER = os.path.join(FIX, "umlaut", "caller.vi")

    def test_a_path_is_read_in_both_forms(self):
        pth2 = b"PTH2" + bytes([0, 0, 0, 16]) + b"rel " + b"\0\0" + b"\0\x08" + "Öä.vi".encode("utf-8") + b"!"
        self.assertEqual((1, ["", "Öä.vi!"]), lvheap.path_parts(pth2))
        pth0 = b"PTH0" + bytes([0, 0, 0, 11, 0, 1, 0, 2, 0, 5]) + "Öä.vi".encode("cp1252")
        self.assertEqual((1, ["", "Öä.vi"]), lvheap.path_parts(pth0))
        self.assertEqual(3, lvheap.find_path(b"abc" + pth2))
        self.assertEqual(-1, lvheap.find_path(b"nothing"))
        self.assertIsNone(lvheap.path_parts(b"PTH9" + pth0[4:]))

    def test_LabVIEWs_own_file_reads_with_its_names(self):
        text = self.export(self.CALLER)
        for name in ('target="Erhöhe.vi"', "Gerät.lvclass:Read Länge.vi", "Gerät.lvclass:Write Länge.vi",
                     'value="C:\\\\Temp\\\\Meßwerte\\\\Übersicht.txt"'):
            self.assertIn(name, text)

    def test_the_link_records_hold_real_text_and_come_back_byte_for_byte(self):
        main = self.extract(self.CALLER, "e")
        root = ET.parse(main).getroot()
        paths = [p for p in root.iter("LinkSavePathRef") if p.get("Ident") == "PTH2"]
        self.assertTrue(any([c.text or "" for c in p] == ["", "Erhöhe.vi"] for p in paths))
        self.assertEqual({"1"}, {p.get("TpVal") for p in paths})
        self.assertIn("Erhöhe.vi", [s.text for q in root.iter("LinkSaveQualName") for s in q.iter("String")])
        out = os.path.join(self.tmp, "again.vi")
        a, b = quiet()
        with a, b:
            lvheap.rebuild(main, out)
        again = ET.parse(self.extract(out, "f")).getroot()
        links = lambda r: [ET.tostring(x) for t in ("LIvi", "LIbd", "LIfp") for x in r.iter(t)]
        self.assertEqual(links(root), links(again))

    def compose(self, name, body):
        src, vi = os.path.join(self.tmp, "a.xml"), os.path.join(self.dir, name)
        with open(src, "w", encoding="utf-8") as f:
            f.write(body)
        err = io.StringIO()
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(err):
            code = aixml2vi.main([src, vi, "--parts", PARTS])
        return code, err.getvalue(), vi

    def test_a_VI_with_such_names_is_composed_called_and_read_back(self):
        ctl = lambda kind, n, c, u, w: ('<%s _name="%s" conIdx="%d" connection="recommended" type="double" uid="%d" '
                                        'uid_parent="root" value="0" %s/>' % (kind, n, c, u, w))
        code, err, _ = self.compose("Erhöhe.vi", '<VI _name="Erhöhe.vi" description="Erhöht um €1">' +
            ctl("Control", "Länge", 0, 4201, 'outputs="value:4201.value"') +
            ctl("Indicator", "Größe", 4, 4202, 'inputs="value:4201.value"') + "</VI>")
        self.assertEqual((0, True), (code or 0, "UNSUPPORTED" not in err), err)
        code, err, caller = self.compose("Prüfe.vi", '<VI _name="Prüfe.vi" description="t">' +
            ctl("Control", "Länge", 0, 4201, 'outputs="value:4201.value"') +
            ctl("Indicator", "Größe", 4, 4202, 'inputs="value:4210.Größe"') +
            '<Call uid="4210" uid_parent="root" target="Erhöhe.vi" inputs="Länge:4201.value" outputs="Größe:4210.Größe"/></VI>')
        self.assertEqual((0, True), (code or 0, "UNSUPPORTED" not in err), err)
        text = self.export(caller)
        self.assertRegex(text, r'<Call [^>]*target="Erhöhe.vi"')
        self.assertIn("Länge:4201.value", text)
        with open(caller, "rb") as f:
            self.assertIn(bytes([9]) + "Erhöhe.vi".encode("cp1252"), f.read())

    def test_a_name_Windows_1252_lacks_is_refused_and_nothing_is_written(self):
        code, err, vi = self.compose("Ωmega.vi", '<VI _name="Ωmega.vi" description="t"></VI>')
        self.assertEqual(2, code)
        self.assertIn("UNSUPPORTED: nameNotCp1252", err)
        self.assertIn("U+03A9", err)
        self.assertFalse(os.path.exists(vi))


if __name__ == "__main__":
    # by name, not unittest.main(): the server's resident worker runs a script through exec
    suite = unittest.TestSuite(unittest.TestLoader().loadTestsFromTestCase(c)
                               for c in (SwapPlain, SwapClass, SwapTypedef, SwapRefused, SwapComposer, GraftWires,
                                         GraftEvents, GraftTypes, GraftRefused, NamesOutsideAscii)
                               if not ONLY or c.__name__ in ONLY)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
