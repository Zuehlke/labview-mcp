# -*- coding: utf-8 -*-
"""heap_edit.py - lvai_delete_node and lvai_insert_node's file route (2026-12-15), on VIs LabVIEW
2026 saved itself (Fixtures/diagram-edit): Chain.vi (error in -> A -> B -> error out), ChainC.vi
(A -> C -> B), Num.vi (x fanned out to y and z) and a DQMH Main.vi of the ATM cold build.

    python test_diagram_edit.py <repo root>

Run by DiagramEditToolsTests through the bundled interpreter. The reference for each edit is the
OTHER file LabVIEW saved: C deleted from ChainC with its error chain bypassed must wire what Chain
wires, and C inserted into Chain's A -> B wire what ChainC wires - compared by element name and
terminal, uids aside. Each edit is rebuilt and read back (DiagramEdit.check) as the tool does.
"""
import contextlib
import io
import json
import os
import shutil
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET

REPO = sys.argv.pop(1) if len(sys.argv) > 1 else os.getcwd()
ONLY = sys.argv[1:]      # class names: DiagramEditToolsTests runs each class in a process of its own
sys.path.insert(0, os.path.join(REPO, "scripts", "aixml-pylabview"))
import aixml2vi  # noqa: E402
import heap_edit  # noqa: E402
import lvheap  # noqa: E402
import wire_tree  # noqa: E402
import resolve  # noqa: E402

FIX = os.path.join(REPO, "tests", "LabVIEWMCP.Tests", "Fixtures", "diagram-edit")
PARTS = os.path.join(REPO, "scripts", "aixml-pylabview", "parts")


class Base(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="diagedit_")

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def copy(self, rel, folder="vis"):
        """The fixture and its callees, copied together (a subVI links relative to its caller)."""
        dst = os.path.join(self.tmp, folder)
        if not os.path.exists(dst):
            shutil.copytree(os.path.dirname(os.path.join(FIX, rel)), dst)
        return os.path.join(dst, os.path.basename(rel))

    def extract(self, vi, name="x"):
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            return lvheap.extract(vi, os.path.join(self.tmp, name + "_" + os.path.basename(vi)[:-3]))

    def edit(self, vi, name="x"):
        return heap_edit.DiagramEdit(self.extract(vi, name), vi)

    def rebuilt(self, edit, vi):
        """Save, strip, rebuild over the VI and read it back - the tool's own sequence."""
        edit.save()
        main = edit.main_xml
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            import runpy
            argv = sys.argv
            sys.argv = ["pylv-strip-compiled.py", os.path.dirname(main), os.path.splitext(os.path.basename(main))[0]]
            try:
                runpy.run_path(os.path.join(REPO, "scripts", "pylv-strip-compiled.py"), run_name="__main__")
            except SystemExit:
                pass
            finally:
                sys.argv = argv
            lvheap.rebuild(main, vi)
        return self.edit(vi, "back")

    @staticmethod
    def wiring(edit):
        """Every wire as (source, sink) by element NAME and terminal - uids aside."""
        out = set()
        for s in edit.signals():
            ts = edit.sig_terms(s)
            for k in ts[1:]:
                out.add((Base.end(edit, ts[0]), Base.end(edit, k)))
        return out

    @staticmethod
    def end(edit, term):
        own = edit.reader.term_owner.get(term)
        if not isinstance(own, tuple):
            return "?"
        el, name, _ = own
        return "%s.%s" % (heap_edit.vi2aixml_unescape(el.get("target") or el.get("_name") or el.tag), name)

    @staticmethod
    def bounds(edit):
        return {el.get("uid"): node.findtext("bounds") for el, node in edit.candidates()}


class Delete(Base):
    def test_a_bypassed_delete_wires_what_LabVIEW_wires_without_the_node(self):
        vi = self.copy("ChainC.vi")
        e = self.edit(vi)
        before = self.bounds(e)
        r = e.delete({"name": "C.vi", "bypass": "auto"})
        self.assertEqual(["error in"], [b["input"] for b in r["bypassed"]])
        self.assertEqual(sorted(x["record"] for x in r["linksRemoved"]), ["IUVI", "VIVI"])
        back = self.rebuilt(e, vi)
        self.assertTrue(back.check(r)["verified"], back.check(r))
        ref = self.edit(self.copy("Chain.vi"), "ref")
        self.assertEqual(self.wiring(ref), self.wiring(back))
        # nothing else moved
        after = self.bounds(back)
        self.assertEqual({u: b for u, b in before.items() if u != r["node"]["uid"]}, after)
        self.assertEqual(0, len([r_ for r_ in back.main_raw.iter("IUVI") if back._qual(r_) == "C.vi"]))

    def test_BDEx_keeps_one_entry_per_link_record(self):
        vi = self.copy("ChainC.vi")
        e = self.edit(vi)
        e.delete({"uid": e.find({"name": "C.vi"})[0].get("uid"), "bypass": "auto"})
        e.save()
        hp = e.main_raw.find("LIbd/Section/BDHP")
        data = heap_edit._read(os.path.join(e.dir, e.main_raw.find("BDEx/Section").get("File")))
        self.assertEqual(len([r for r in hp if isinstance(r.tag, str)]), int.from_bytes(data[:4], "big"))

    def test_without_bypass_the_sinks_are_named_unwired(self):
        e = self.edit(self.copy("ChainC.vi"))
        r = e.delete({"name": "C.vi"}, dry_run=True)
        self.assertEqual(["Call %s:B.vi.error in" % e.find({"name": "B.vi"})[0].get("uid")], r["sinksLeftUnwired"])

    def test_refusals(self):
        e = self.edit(self.copy("ChainC.vi"))
        for spec, kind in (({"name": "Nope.vi"}, "nodeNotFound"),
                           ({"name": "C.vi", "bypass": [["error out", "error in"]]}, "terminalDirection"),
                           ({"name": "C.vi", "bypass": [["x", "error out"]]}, "terminalNotWired"),
                           ({}, "badSpec")):
            with self.assertRaises(heap_edit.Refusal) as c:
                e.delete(spec, dry_run=True)
            self.assertEqual(kind, c.exception.kind, spec)

    def test_a_call_inside_a_DQMH_case_frame(self):
        vi = self.copy("dqmh/Main.vi", "dqmh")
        e = self.edit(vi)
        before = self.bounds(e)
        r = e.delete({"name": "Module Did Init.vi", "bypass": "auto", "deleteConstants": True})
        self.assertEqual("error out", r["bypassed"][0]["output"])
        self.assertEqual(1, len(r["constantsDeleted"]))
        back = self.rebuilt(e, vi)
        self.assertTrue(back.check(r)["verified"], back.check(r))
        self.assertEqual({u: b for u, b in before.items() if u != r["node"]["uid"]}, self.bounds(back))

    def test_a_structure_is_refused(self):
        e = self.edit(self.copy("dqmh/Main.vi", "dqmh"))
        loop = next(el.get("uid") for el in e.aixml.iter() if el.tag == "Structure")
        with self.assertRaises(heap_edit.Refusal) as c:
            e.delete({"uid": loop}, dry_run=True)
        # nodeNotFound until 2026-12-15, which read as a wrong uid (PCTests)
        self.assertEqual("structureNotSupported", c.exception.kind)
        self.assertIn(loop, str(c.exception))
        term = next(el.get("uid") for el in e.aixml.iter() if el.tag == "Control")
        with self.assertRaises(heap_edit.Refusal) as c:
            e.delete({"uid": term}, dry_run=True)
        self.assertEqual("notANode", c.exception.kind)


    def test_auto_pairs_a_numbered_input_and_refuses_two_onto_one_output(self):
        # PCTests, 2026-12-15: auto found no pair on Merge Errors' `error in 1 (no error)`
        self.assertEqual("error out", heap_edit.stem_partner("error in 1 (no error)"))
        self.assertEqual("error out", heap_edit.stem_partner("error in 3"))
        self.assertEqual("error out", heap_edit.stem_partner("error in (no error)"))
        self.assertIsNone(heap_edit.stem_partner("x"))
        e = self.edit(self.copy("dqmh/Main.vi", "dqmh"))
        merges = [el.get("uid") for el, _ in e.candidates() if e.el_name(el) == "Merge Errors"]
        self.assertTrue(merges)
        kinds = set()
        for uid in merges:
            try:
                r = e.delete({"uid": uid, "bypass": "auto"}, dry_run=True)
                self.assertEqual("error out", r["bypassed"][0]["output"])
                kinds.add("paired")
            except heap_edit.Refusal as x:
                self.assertIn(x.kind, ("bypassAmbiguous", "bypassNotFound"), str(x))
                kinds.add(x.kind)
        self.assertIn("paired", kinds)

    def test_a_bypass_over_inputs_that_share_one_name_is_refused(self):
        # PCTests' PC Main, 2026-12-15: its Merge Errors primitive has four wired inputs, each
        # named `error in`; auto bypassed one and dropped the three other sources
        e = self.edit(self.copy("pcmain/PC Main.vi", "pcmain"))
        merge = next(el.get("uid") for el, _ in e.candidates() if e.el_name(el) == "Merge Errors")
        with self.assertRaises(heap_edit.Refusal) as c:
            e.delete({"uid": merge, "bypass": "auto"}, dry_run=True)
        self.assertEqual("bypassAmbiguous", c.exception.kind)
        with self.assertRaises(heap_edit.Refusal) as c:
            e.delete({"uid": merge, "bypass": [["error in", "error out"]]}, dry_run=True)
        self.assertEqual("bypassAmbiguous", c.exception.kind)
        r = e.delete({"uid": merge}, dry_run=True)       # without bypass the sinks are named
        self.assertTrue(r["sinksLeftUnwired"])


class WireTableShape(Base):
    """Issue #254, 2026-12-17: the router declines some fan-outs and leaves the table they had. A
    two-ended wire that became a fan-out then kept the two-ended format, and LabVIEW could not load
    the diagram ("load error code 6") while the answer said verified. On composed/Monitor
    Main.vi `Unregister For Events` hangs on a four-ended error wire. The router declined it until it
    learned the sequence tunnel's place (2026-12-24), so the declining is staged here."""

    def unrouted(self, spec, ends):
        vi = self.copy("composed/Monitor Main.vi", "composed")
        e = self.edit(vi)
        router, heap_edit.wire_route.route_heap = heap_edit.wire_route.route_heap, lambda *a, **k: None
        try:
            r = e.delete(dict(spec, uid="4469"))
        finally:
            heap_edit.wire_route.route_heap = router
        wire = next(w for w in r["wiresWritten"] if w["uid"] == "22232")
        self.assertEqual({"uid": "22232", "ends": ends, "routed": False}, wire)
        back = self.rebuilt(e, vi)
        sig = next(s for s in back.signals() if s.get("uid") == "22232")
        self.assertEqual(ends, len(back.sig_terms(sig)))
        self.assertEqual(ends, wire_tree.ends(sig.findtext("compressedWireTable")))
        self.assertTrue(back.check(r)["verified"], back.check(r))
        return back, r, sig

    def test_a_bypass_onto_a_fan_out_the_router_declines_gets_a_table_of_its_new_shape(self):
        back, r, sig = self.unrouted({"bypass": "auto"}, 5)
        # the check names what the issue's file held: more ends than its table has
        sig.find("compressedWireTable").text = "0208"
        verdict = back.check(r)
        self.assertFalse(verdict["verified"])
        self.assertIn("wire 22232 has 5 ends and a wire table for 2 (0208)", verdict["missing"])

    def test_a_fan_out_that_loses_a_sink_gets_a_table_of_its_new_shape(self):
        self.unrouted({}, 3)

    def test_that_fan_out_is_routed_now(self):
        e = self.edit(self.copy("composed/Monitor Main.vi", "composed"))
        r = e.delete({"uid": "4469", "bypass": "auto"})
        self.assertIn({"uid": "22232", "ends": 5, "routed": True}, r["wiresWritten"])
        sig = next(s for s in e.signals() if s.get("uid") == "22232")
        table = sig.findtext("compressedWireTable")
        self.assertEqual(5, wire_tree.ends(table))
        self.assertNotEqual(wire_tree.generic(5), table)

    def test_the_ends_of_a_table(self):
        # every table here is one LabVIEW saved
        for table, n in (("01", 2), ("0208", 2), ("0201", 2), ("03010014", 2), ("03080034", 2),
                         ("040801000E08", 2), ("02010008", 2), ("040102080000130D", 2),
                         ("05000805000311300C10", 3), ("", None), ("0", None), ("09", None)):
            self.assertEqual(n, wire_tree.ends(table), table)
        # two sinks on one spot: a tree with fewer ends than the wire has terminals
        for table in ("02000816", "0400080100501E30"):
            self.assertEqual(2, wire_tree.ends(table), table)
            self.assertTrue(wire_tree.fits(table, 3), table)
        self.assertFalse(wire_tree.fits("0208", 3))
        self.assertFalse(wire_tree.fits("05000805000311300C10", 2))
        for n in range(2, 60):
            self.assertEqual(n, wire_tree.ends(wire_tree.generic(n)), n)

    def test_the_composer_gives_every_unrouted_wire_a_table_with_its_number_of_ends(self):
        """Issue #254's other half: a composed wire the router leaves alone keeps a placeholder, and
        the harvested one for THREE ends was one spot (`0200087F`). Composed with the router off."""
        sinks = "".join('<Node _name="Increment" uid="%d" uid_parent="root" inputs="x:%d.value" outputs="x+1:"/>'
                        % (4300 + 20 * n + k, 4200 + n) for n in range(2, 12) for k in range(n - 1))
        sources = "".join('<Constant _name="c%d" type="int32" uid="%d" uid_parent="root" value="1" outputs="value:%d.value"/>'
                          % (n, 4200 + n, 4200 + n) for n in range(2, 12))
        xml, vi = os.path.join(self.tmp, "fans.xml"), os.path.join(self.tmp, "fans.vi")
        with open(xml, "w", encoding="utf-8") as f:
            f.write('<VI _name="fans.vi" description="Fan-outs of 2 to 11 ends.">%s%s</VI>' % (sources, sinks))
        out = io.StringIO()
        os.environ["AIXML2VI_GENERIC_WIRES"] = "1"
        try:
            with contextlib.redirect_stdout(out), contextlib.redirect_stderr(out):
                failed = aixml2vi.main(["--parts", PARTS, xml, vi])
        finally:
            del os.environ["AIXML2VI_GENERIC_WIRES"]
        self.assertFalse(failed, out.getvalue())
        seen = {}
        for sig in self.edit(vi).bd.iter("SL__arrayElement"):
            if sig.get("class") == "signal":
                seen[len(sig.find("termList"))] = sig.findtext("compressedWireTable").strip()
        self.assertEqual(list(range(2, 12)), sorted(seen))
        for n, table in seen.items():
            self.assertEqual(n, wire_tree.ends(table), "%d ends: %s" % (n, table))

    def test_sinks_on_one_spot_are_routed_as_LabVIEW_routes_them(self):
        # the issue's wire: two flat-sequence tunnels with one hotpoint, 53 px right of the source
        self.assertEqual("02000835", wire_tree.encode([(0, 53), (0, 53)], 31))
        # vi.lib's CreateArraytoCluster.vi, wire 574
        self.assertEqual("0400080100501E30", wire_tree.encode([(-30, 128), (-30, 128)], 80))
        # a spot shared by two of three sinks is one arm
        self.assertEqual(wire_tree.encode([(-10, 60), (10, 60)], 30),
                         wire_tree.encode([(-10, 60), (10, 60), (10, 60)], 30))

    def test_every_wire_of_the_fixtures_fits_its_table(self):
        for rel in ("Num.vi", "ChainC.vi", "dqmh/Main.vi", "pcmain/PC Main.vi", "composed/Monitor Main.vi"):
            e = self.edit(self.copy(rel, "all_" + os.path.basename(os.path.dirname(rel))), "all")
            for s in e.signals():
                self.assertTrue(wire_tree.fits(s.findtext("compressedWireTable"), len(e.sig_terms(s))),
                                "%s %s" % (rel, s.get("uid")))


class PanelLinked(Base):
    """linked/Linked.vi (composed): two Property Nodes LINKED to the Numeric control; its panel
    object counts them in its annex's hGrowNodeListLength. LinkedLV.vi is the same VI after
    LabVIEW's own scripting Delete of one of them, saved by LabVIEW 2026: the count went 2 -> 1.
    Stress sweep 2026-12-15: our delete left the count, and LabVIEW died loading the VI
    (`fpsane.cpp: Fatal insanity`, no dump) - first on an Actor Framework Actor Core.vi."""

    @staticmethod
    def count(edit):
        return {u: c for u, c in edit.panel_link_counts().items()}

    def test_a_deleted_linked_node_is_counted_down_as_LabVIEW_does(self):
        vi = self.copy("linked/Linked.vi", "linked")
        e = self.edit(vi)
        (fp_uid, (linked, counted)), = self.count(e).items()
        self.assertEqual((2, 2), (linked, counted))
        node = next(el.get("uid") for el, _ in e.candidates() if e.el_name(el) == "Property Node")
        r = e.delete({"uid": node, "bypass": "auto"})
        self.assertEqual(fp_uid, r["panelLinkCounted"])
        back = self.rebuilt(e, vi)
        self.assertTrue(back.check(r)["verified"], back.check(r))
        lv = self.edit(self.copy("linked/LinkedLV.vi", "linked"), "lv")
        self.assertEqual([(1, 1)], list(self.count(lv).values()))     # LabVIEW's own delete
        self.assertEqual([(1, 1)], list(self.count(back).values()))

    def test_check_names_a_count_that_does_not_match(self):
        vi = self.copy("linked/Linked.vi", "linked")
        e = self.edit(vi)
        node = next(el.get("uid") for el, _ in e.candidates() if e.el_name(el) == "Property Node")
        r = e.delete({"uid": node, "bypass": "auto"})
        e.hgrow_annex(r["panelLinkCounted"]).text = "2"                # as the tool wrote it before
        back = self.rebuilt(e, vi)
        c = back.check(r)
        self.assertFalse(c["verified"])
        self.assertTrue(any("counts 2 linked nodes in hGrowNodeListLength, the diagram has 1" in m for m in c["missing"]), c)


class BareDcoReference(Base):
    """A tunnel's terminal, or a case frame's selector, written by LabVIEW names its dco by a BARE
    reference (`<dco uid="N"/>`) whose type is held where N is defined on the diagram. term_tree
    looked only at the terminal and at the panel: stress sweep 2026-12-15 refused 34 inserts as
    `typeUnknown`, and this fixture had 242 such terminals."""

    def test_every_wired_terminal_of_a_LabVIEW_saved_VI_has_a_type(self):
        for rel in ("dyncall/Message/Write Value.vi", "dyncall/Core/Process Message.vi", "pcmain/PC Main.vi"):
            vi = self.copy(rel, rel.replace("/", "_"))
            e = self.edit(vi, os.path.basename(vi)[:4])
            for sig in e.signals():
                for t in e.sig_terms(sig):
                    e.term_tree(t)        # raises Refusal("typeUnknown") on a bare reference

    def test_a_primitive_goes_into_a_wire_that_ends_in_a_tunnel(self):
        vi = self.copy("dyncall/Message/Write Value.vi", "dyncall")
        e = self.edit(vi)
        wire = None
        for sig in e.signals():
            ts = e.sig_terms(sig)
            src = e.reader.term_owner.get(ts[0])
            for k in ts[1:]:
                snk = e.reader.term_owner.get(k)
                if (isinstance(src, tuple) and isinstance(snk, tuple) and snk[0].tag == "Tunnel"
                        and src[0].get("uid") and len(e.defs[k].find("dco")) == 0
                        and not heap_edit.vi2aixml.aixml_type(e.term_tree(ts[0])).startswith("ref")):
                    wire = {"from": {"uid": src[0].get("uid"), "terminal": src[1]},
                            "to": {"uid": snk[0].get("uid"), "terminal": snk[1]}}
                    break
            if wire:
                break
        self.assertIsNotNone(wire)
        r = e.insert({"wire": wire, "node": "Always Copy", "input": "Input", "output": "Output"})
        back = self.rebuilt(e, vi)
        self.assertTrue(back.check(r)["verified"], back.check(r))


class PartOfStructure(Base):
    """Nodes a structure owns, refused by name (stress sweep 2026-12-15, each named in LabVIEW's
    log after the load): an Event Structure lists its Event Data Nodes in dataNodeList (`Insane
    Event Data Node ... list order`), and an In Place Element Structure's border terminals share
    their element nodes' dcos (`Unswizzle record ... tagName "dco"`, then LabVIEW ended)."""

    def refused(self, rel, folder, uid):
        e = self.edit(self.copy(rel, folder))
        with self.assertRaises(heap_edit.Refusal) as r:
            e.delete({"uid": uid})
        self.assertEqual("partOfStructure", r.exception.kind)
        return str(r.exception)

    def test_an_event_data_node_is_refused(self):
        msg = self.refused("pcmain/PC Main.vi", "pcmain", "20941")
        self.assertIn("dataNodeList", msg)

    def test_an_in_place_border_node_is_refused_and_a_node_inside_is_not(self):
        msg = self.refused("inplace/InPlace.vi", "inplace", "4310")
        self.assertIn("decomposeRecomposeStructure", msg)
        e = self.edit(self.copy("inplace/InPlace.vi", "inplace2"), "in2")
        e.find({"uid": "4320"})        # the Increment inside the structure stays deletable


class LocalVariable(Base):
    """dqmh/Main.vi as LabVIEW saved it has local variables. A control's fPDCO counts them:
    termListLength = 1 + its locals, objFlags bit 64 while there is one (41 locals in 512 VIs).
    LabVIEW's own scripting Delete of a local counted 2 -> 1 and cleared the bit; our delete left
    both, and LabVIEW ended loading the VI with no dump and no log line (stress sweep 2026-12-15,
    `Handling Common User Interface Events.vi`)."""

    def test_a_deleted_local_is_counted_down_on_its_control(self):
        vi = self.copy("dqmh/Main.vi", "dqmh")
        e = self.edit(vi)
        before = e.local_counts()
        r = e.delete({"uid": "5365"})
        fp_uid = r["panelLinkCounted"]
        locs, counted, flag = before[fp_uid]
        self.assertEqual((locs, locs), (locs, counted))
        back = self.rebuilt(e, vi)
        self.assertTrue(back.check(r)["verified"], back.check(r))
        self.assertEqual((locs - 1, locs - 1, locs > 1), back.local_counts()[fp_uid])

    def test_check_names_a_local_count_that_does_not_match(self):
        vi = self.copy("dqmh/Main.vi", "dqmh")
        e = self.edit(vi)
        r = e.delete({"uid": "5365"})
        f = next(x for x in e.fp.iter("SL__arrayElement") if x.get("class") == "fPDCO" and x.get("uid") == r["panelLinkCounted"])
        f.find("termListLength").text = str(int(f.findtext("termListLength")) + 1)   # as before
        back = self.rebuilt(e, vi)
        c = back.check(r)
        self.assertFalse(c["verified"])
        self.assertTrue(any("local variables" in m for m in c["missing"]), c)

    def test_a_VI_the_composer_wrote_without_the_flag_takes_an_edit(self):
        """composed/Pipeline Main.vi is lvai_generate_vi's output of 2026-12-15 (PCTests2): the
        composer counted its local and left objFlags bit 64 out. LabVIEW loads it, and check()
        refused EVERY edit of the VI as notVerified, the deleted node nowhere near the local."""
        vi = self.copy("composed/Pipeline Main.vi", "pipeline")
        e = self.edit(vi)
        local = [v for v in e.local_counts().values() if v[0]]
        self.assertEqual([(1, 1, False)], local)
        r = e.delete({"uid": "4205", "bypass": "auto"})
        back = self.rebuilt(e, vi)
        self.assertTrue(back.check(r)["verified"], back.check(r))
        r = back.delete({"uid": "20829"})                       # and the local itself
        again = self.rebuilt(back, vi)
        self.assertTrue(again.check(r)["verified"], again.check(r))
        self.assertEqual([], [v for v in again.local_counts().values() if v != (0, 0, False)])

    def test_the_composer_flags_a_control_that_has_a_local(self):
        import aixml2vi
        src, vi = os.path.join(self.tmp, "l.xml"), os.path.join(self.tmp, "Local.vi")
        with open(src, "w", encoding="utf-8") as f:
            f.write('<VI _name="Local.vi" description="local">\n'
                    '<Constant _name="c" type="string" value="Done" uid="4200" uid_parent="root" outputs="value:4200.value"/>\n'
                    '<Indicator _name="Status" type="string" value="" uid="4201" uid_parent="root" inputs="value:"/>\n'
                    '<Node _name="Local Variable" element="Status" uid="4202" uid_parent="root" inputs="Status:4200.value"/>\n'
                    '</VI>\n')
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(0, aixml2vi.main(["--parts", PARTS, src, vi]))
        self.assertEqual([(1, 1, True)], list(self.edit(vi).local_counts().values()))


class Whitelist(Base):
    """delete() takes only node kinds the stress sweep of 2026-12-15 deleted and LabVIEW then
    loaded; any other kind is refused by name before anything is written."""

    def test_a_kind_no_sweep_loaded_is_refused(self):
        vi = self.copy("dqmh/Main.vi", "dqmh")
        e = self.edit(vi)
        el, node = e.candidates()[0]
        node.set("class", "scanf")          # one the sweep never loaded a delete of
        with self.assertRaises(heap_edit.Refusal) as r:
            e.delete({"uid": el.get("uid")})
        self.assertEqual("nodeKindNotMeasured", r.exception.kind)
        self.assertIn("scanf", str(r.exception))

    def test_every_kind_in_the_dqmh_main_is_either_taken_or_refused_by_name(self):
        e = self.edit(self.copy("dqmh/Main.vi", "dqmh"))
        for el, node in e.candidates():
            try:
                e.find({"uid": el.get("uid")})
            except heap_edit.Refusal as x:
                self.assertIn(x.kind, ("partOfStructure", "nodeKindNotMeasured", "structureNotSupported"))

class DynamicDispatch(Base):
    """dyncall/Core/Process Message.vi as LabVIEW 2026 saved it (PCTests, 2026-12-15): it calls
    Message.lvclass:Read Command/Value/Priority.vi by dynamic dispatch - DyOM records in LIbd naming
    their nodes in APILinkCacheList, a VIPI per method and one for the class in LIvi. The edit knew
    LinkOffsetList only: an inserted call went in with NO DyOM (LabVIEW vanished on load) and a
    deleted one left its DyOM naming a uid on no diagram."""
    ARGS = ["--parts", PARTS]

    def records(self, edit, tag):
        return sorted(edit._qual(r) for r in edit.main_raw.iter() if r.tag == tag)

    def test_a_deleted_dynamic_dispatch_call_takes_its_DyOM_and_VIPI(self):
        vi = self.copy("dyncall/Core/Process Message.vi", "dyncall")
        shutil.copytree(os.path.join(FIX, "dyncall", "Message"), os.path.join(self.tmp, "Message"))
        e = self.edit(vi)
        self.assertEqual(3, len(self.records(e, "DyOM")))
        pri = e.find({"name": "Read Priority.vi"})[0].get("uid")
        r = e.delete({"uid": pri, "bypass": "auto"})
        self.assertEqual({"DyOM", "VIPI"}, {x["record"] for x in r["linksRemoved"]}, r["linksRemoved"])
        back = self.rebuilt(e, vi)
        self.assertTrue(back.check(r)["verified"], back.check(r))
        self.assertEqual(2, len(self.records(back, "DyOM")))
        vipi = self.records(back, "VIPI")
        self.assertFalse(any("Read Priority.vi" in q for q in vipi), vipi)
        # the class keeps its VIPI: two methods and the panel's Message control still name it
        self.assertTrue(any(q.endswith(heap_edit.CLASS_SUFFIX) for q in vipi), vipi)

    def test_an_inserted_dynamic_dispatch_call_gets_its_DyOM_and_VIPI(self):
        vi = self.copy("dyncall/Core/Process Message.vi", "dyncall")
        shutil.copytree(os.path.join(FIX, "dyncall", "Message"), os.path.join(self.tmp, "Message"))
        e = self.edit(vi)
        pri = e.find({"name": "Read Priority.vi"})[0].get("uid")
        e.delete({"uid": pri, "bypass": "auto"})
        back = self.rebuilt(e, vi)
        out = next(el.get("uid") for el in back.aixml.iter() if el.tag == "Indicator" and el.get("_name") == "error out")
        last = next(el for el in back.aixml.iter() if el.get("uid") == out)
        src = last.get("inputs").split(":", 1)[1].split(".", 1)[0]
        args = self.ARGS + ["--search", os.path.join(self.tmp, "Message")]
        r = back.insert({"wire": {"from": {"uid": src, "terminal": "error out"}, "to": {"uid": out}},
                         "call": "Message.lvclass:Read Priority.vi", "input": "error in (no error)"},
                        compose_args=args)
        self.assertIn("DyOM", {x["record"] for x in r["linksAdded"]}, r["linksAdded"])
        self.assertIn("VIPI", {x["record"] for x in r["linksAdded"]}, r["linksAdded"])
        again = self.rebuilt(back, vi)
        self.assertTrue(again.check(r)["verified"], again.check(r))
        self.assertEqual(3, len(self.records(again, "DyOM")))
        # one class VIPI, never two
        self.assertEqual(1, sum(q.endswith(heap_edit.CLASS_SUFFIX) for q in self.records(again, "VIPI")))

    def test_a_dynamic_dispatch_call_goes_into_an_OBJECT_wire(self):
        """The donor's Control and Indicator carry the wire's class: without a class named the
        composer refused every insert into a wire of objects (2026-12-15, PCTests2: Read Name.vi
        between Dequeue Element and the dispatched Execute.vi)."""
        vi = self.copy("dyncall/Core/Process Message.vi", "dyncall")
        shutil.copytree(os.path.join(FIX, "dyncall", "Message"), os.path.join(self.tmp, "Message"))
        e = self.edit(vi)
        first = next(s for s in e.signals() if "Message" in e._end_text(e.sig_terms(s)[0])
                     and "Read" in e._end_text(e.sig_terms(s)[1]))
        src, snk = (e._end_text(t) for t in e.sig_terms(first)[:2])
        uid = lambda t: t.split(" ", 1)[1].split(":", 1)[0]
        r = e.insert({"wire": {"from": {"uid": uid(src)}, "to": {"uid": uid(snk)}},
                      "call": "Message.lvclass:Read Priority.vi", "input": "Message in", "output": "Message out"},
                     compose_args=self.ARGS + ["--search", os.path.join(self.tmp, "Message")])
        back = self.rebuilt(e, vi)
        self.assertTrue(back.check(r)["verified"], back.check(r))
        self.assertEqual(4, len(self.records(back, "DyOM")))

    def test_check_names_a_call_without_its_link(self):
        """What the old edit wrote: the call on the diagram, no DyOM - check() must not pass it."""
        vi = self.copy("dyncall/Core/Process Message.vi", "dyncall")
        e = self.edit(vi)
        val = e.find({"name": "Read Value.vi"})[0].get("uid")
        lbd = e.main_raw.find("LIbd")
        for sec in lbd.iter():
            for rec in list(sec):
                if rec.tag == "DyOM" and "Read Value.vi" in e._qual(rec):
                    rec.find("APILinkCacheList").find("Offset").text = "0x7FFF"
        res = e.check({"node": {"uid": val}, "wire": {"from": "x", "to": "y"}, "input": "a", "output": "b"})
        self.assertFalse(res["verified"])
        self.assertTrue(any("0x7FFF" in m for m in res["missing"]), res["missing"])


class Insert(Base):
    ARGS = ["--parts", PARTS]
    # vi.lib's Clear Errors.vi as far as an insert needs it: the pane, with its own terminal names
    CLEAR_ERRORS = """<VI _name="Clear Errors.vi" description="Stand-in for vi.lib's Clear Errors.vi.">
  <Control _name="error in (no error)" conIdx="8" connection="recommended" type="cluster{bool.status,int32.code,string.source}" value="[false,0,]" outputs="value:4201.v" uid="4201" uid_parent="root"/>
  <Constant _name="none" type="cluster{bool.status,int32.code,string.source}" value="[false,0,]" outputs="value:4202.v" uid="4202" uid_parent="root"/>
  <Indicator _name="error out" conIdx="0" connection="recommended" type="cluster{bool.status,int32.code,string.source}" value="[false,0,]" inputs="value:4202.v" uid="4203" uid_parent="root"/>
</VI>"""

    def setUp(self):
        """The GitHub runner has no LabVIEW, so no vi.lib: four inserts of Clear Errors.vi were
        refused there and passed on every developer's machine (2026-12-16). Without an installation
        a composed stand-in is found through --search; LABVIEW_ROOT, ProgramFiles and
        ProgramW6432 naming an empty folder reproduce the runner."""
        super().setUp()
        found = resolve.Resolver().resolve("Clear Errors.vi", [])
        if found and not found.get("error"):
            return
        folder = os.path.join(self.tmp, "vilib")
        os.makedirs(folder)
        source = os.path.join(folder, "Clear Errors.xml")
        with open(source, "w", encoding="utf-8") as f:
            f.write(self.CLEAR_ERRORS)
        log = io.StringIO()
        with contextlib.redirect_stdout(log), contextlib.redirect_stderr(log):
            code = aixml2vi.main(self.ARGS + [source, os.path.join(folder, "Clear Errors.vi")])
        self.assertFalse(code, log.getvalue())
        self.ARGS = self.ARGS + ["--search", folder]

    def test_an_inserted_call_wires_what_LabVIEW_wires_with_it(self):
        vi = self.copy("Chain.vi")
        e = self.edit(vi)
        before = self.bounds(e)
        a, b = (e.find({"name": n})[0].get("uid") for n in ("A.vi", "B.vi"))
        r = e.insert({"wire": {"from": {"uid": a, "terminal": "error out"}, "to": {"uid": b}},
                      "call": "C.vi"}, compose_args=self.ARGS)
        self.assertEqual(sorted(x["record"] for x in r["linksAdded"]), ["IUVI", "VIVI"])
        back = self.rebuilt(e, vi)
        self.assertTrue(back.check(r)["verified"], back.check(r))
        ref = self.edit(self.copy("ChainC.vi"), "ref")
        self.assertEqual(self.wiring(ref), self.wiring(back))
        after = self.bounds(back)
        self.assertEqual(before, {u: x for u, x in after.items() if u != r["node"]["uid"]})
        # the heap's type slice still ends the type list, grown by the node's types
        sl = back.main_raw.find("DTHP/Section/TypeDescSlice")
        self.assertEqual(int(sl.get("IndexShift")) + int(sl.get("Count")) - 1,
                         len(back.main_raw.find("VCTP/Section/TopLevel")))
        muid = int(back.main_raw.find("MUID/Section").get("Value"))
        self.assertGreaterEqual(muid, max(heap_edit.all_uids(back.bd)))

    def test_a_primitive_into_one_branch_of_a_fan_out(self):
        vi = self.copy("Num.vi")
        e = self.edit(vi)
        x = next(el.get("uid") for el in e.aixml.iter() if el.tag == "Control" and el.get("_name") == "x")
        y = next(el.get("uid") for el in e.aixml.iter() if el.tag == "Indicator" and el.get("_name") == "y")
        with self.assertRaises(heap_edit.Refusal) as c:
            e.insert({"wire": {"from": {"uid": x}}, "node": "Increment"}, dry_run=True)
        self.assertEqual("sinkAmbiguous", c.exception.kind)
        r = e.insert({"wire": {"from": {"uid": x}, "to": {"uid": y}}, "node": "Increment",
                      "input": "x", "output": "x+1"}, compose_args=self.ARGS)
        back = self.rebuilt(e, vi)
        self.assertTrue(back.check(r)["verified"], back.check(r))
        w = self.wiring(back)
        self.assertIn(("x.value", "z.value"), w)
        self.assertIn(("x.value", "Increment.x"), w)
        self.assertIn(("Increment.x+1", "y.value"), w)
        self.assertNotIn(("x.value", "y.value"), w)

    def test_a_growable_sink_is_matched_on_the_wire(self):
        vi = self.copy("dqmh/Main.vi", "dqmh")
        e = self.edit(vi)
        src = e.find({"name": "Verify Account In File.vi"})[0].get("uid")
        merge = next(x["uid"] for x in [{"uid": el.get("uid")} for el, n in e.candidates()
                                         if e.el_name(el) == "Merge Errors" and el.get("uid_parent") ==
                                         e.find({"uid": src})[0].get("uid_parent")])
        r = e.insert({"wire": {"from": {"uid": src, "terminal": "error out"},
                               "to": {"uid": merge, "terminal": "error in"}},
                      "call": "Clear Errors.vi", "input": "error in (no error)"}, compose_args=self.ARGS)
        self.assertTrue(r["placed"]["room"])
        records = len([x for x in e.main_raw.find("LIbd/Section/BDHP") if isinstance(x.tag, str)])
        back = self.rebuilt(e, vi)
        self.assertTrue(back.check(r)["verified"], back.check(r))
        data = heap_edit._read(os.path.join(back.dir, back.main_raw.find("BDEx/Section").get("File")))
        self.assertEqual(records, int.from_bytes(data[:4], "big"))

    def test_the_default_input_finds_its_parenthesised_pane_name(self):
        # stress sweep 2026-12-15: every `Clear Errors.vi` insert with the default input `error in`
        # was refused - its pane says `error in (no error)`
        vi = self.copy("dqmh/Main.vi", "dqmh")
        e = self.edit(vi)
        src = e.find({"name": "Verify Account In File.vi"})[0].get("uid")
        merge = next(el.get("uid") for el, n in e.candidates() if e.el_name(el) == "Merge Errors"
                     and el.get("uid_parent") == e.find({"uid": src})[0].get("uid_parent"))
        r = e.insert({"wire": {"from": {"uid": src, "terminal": "error out"},
                               "to": {"uid": merge, "terminal": "error in"}},
                      "call": "Clear Errors.vi"}, compose_args=self.ARGS)
        self.assertEqual("error in (no error)", r["input"])
        back = self.rebuilt(e, vi)
        self.assertTrue(back.check(r)["verified"], back.check(r))
        self.assertIsNone(heap_edit.closest_terminal(
            "has no input 'x' on its pane (has: x (a), x (b))", "x", "y"))     # two candidates: no guess

    def test_an_inserted_node_stands_beside_what_is_in_the_way(self):
        """composed/Monitor Main.vi (PCTests3): Clear Errors.vi between Parse Sample.vi and the
        case tunnel was put on the constant `go on`, and the answer said `room: true`."""
        vi = self.copy("composed/Monitor Main.vi", "composed")
        e = self.edit(vi)
        diag = e.diag_of("4340")
        before = e.object_rects(diag)
        self.assertGreater(len(before), 2)
        r = e.insert({"wire": {"from": {"uid": "4340", "terminal": "error out"}}, "call": "Clear Errors.vi",
                      "input": "error in (no error)"}, compose_args=self.ARGS)
        p = r["placed"]
        self.assertTrue(p["room"], p)
        for t, l, b, rr in before:
            self.assertFalse(p["left"] < rr and l < p["left"] + p["width"] and p["top"] < b
                             and t < p["top"] + p["height"], (p, (t, l, b, rr)))

    def test_a_VI_the_composer_wrote_takes_an_insert(self):
        """composed/Doubler.vi is lvai_generate_vi's own output (GapTests Chain.vi, 2026-12-15):
        Value x 2, error in -> Clear Errors.vi -> error out. Its heap slice does NOT end the type
        list - Clear Errors.vi's VIVI type follows it - and every insert was refused as
        typeTableLayout."""
        vi = self.copy("composed/Doubler.vi", "composed")
        e = self.edit(vi)
        sl = e.main_raw.find("DTHP/Section/TypeDescSlice")
        top = e.main_raw.find("VCTP/Section/TopLevel")
        end = int(sl.get("IndexShift")) + int(sl.get("Count")) - 1
        self.assertLess(end, len(top))                       # the layout that was refused

        def vivi_flat(edit):
            td = edit.main_raw.find("LIvi/Section/LVIN/VIVI/TypeDesc")
            tl = {t.get("Index"): t.get("FlatTypeID") for t in edit.main_raw.find("VCTP/Section/TopLevel")}
            return tl[td.get("TypeID")]
        flat_before = vivi_flat(e)
        value = next(el.get("uid") for el in e.aixml.iter() if el.tag == "Control" and el.get("_name") == "Value")
        mult = e.find({"name": "Multiply"})[0].get("uid")
        r = e.insert({"wire": {"from": {"uid": value}, "to": {"uid": mult, "terminal": "x"}}, "node": "Increment",
                      "input": "x", "output": "x+1"}, compose_args=self.ARGS)
        self.assertGreater(r["typesAdded"], 0)
        back = self.rebuilt(e, vi)
        self.assertTrue(back.check(r)["verified"], back.check(r))
        # the callee's link still names the same type, moved up past the grown slice
        self.assertEqual(flat_before, vivi_flat(back))
        top = back.main_raw.find("VCTP/Section/TopLevel")
        self.assertEqual([str(i) for i in range(1, len(top) + 1)], [t.get("Index") for t in top])
        # and a second insert into the rebuilt file, a subVI this time
        clear = back.find({"name": "Clear Errors.vi"})[0].get("uid")
        out = next(el.get("uid") for el in back.aixml.iter() if el.tag == "Indicator" and el.get("_name") == "error out")
        r2 = back.insert({"wire": {"from": {"uid": clear, "terminal": "error out"}, "to": {"uid": out}},
                          "call": "Clear Errors.vi", "input": "error in (no error)"}, compose_args=self.ARGS)
        again = self.rebuilt(back, vi)
        self.assertTrue(again.check(r2)["verified"], again.check(r2))

    def test_refusals(self):
        e = self.edit(self.copy("Chain.vi"))
        a = e.find({"name": "A.vi"})[0].get("uid")
        for spec, kind in (({"wire": {"from": {"uid": a, "terminal": "nope"}}, "call": "C.vi"}, "terminalNotFound"),
                           ({"wire": {"from": {"uid": a}}}, "badSpec"),
                           ({"wire": {}, "call": "C.vi"}, "badSpec")):
            with self.assertRaises(heap_edit.Refusal) as c:
                e.insert(spec, dry_run=True)
            self.assertEqual(kind, c.exception.kind, spec)


if __name__ == "__main__":
    # the classes by name, not unittest.main(): the server's resident worker (worker.py) runs a
    # script through exec, where `__main__` is the worker - it found no test and passed
    suite = unittest.TestSuite(unittest.TestLoader().loadTestsFromTestCase(c) for c in (Delete, WireTableShape, PanelLinked, BareDcoReference, PartOfStructure, LocalVariable, Whitelist, DynamicDispatch, Insert,)
                               if not ONLY or c.__name__ in ONLY)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
