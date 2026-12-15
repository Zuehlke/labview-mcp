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
sys.path.insert(0, os.path.join(REPO, "scripts", "aixml-pylabview"))
import heap_edit  # noqa: E402
import lvheap  # noqa: E402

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
    result = unittest.main(exit=False, verbosity=2).result
    sys.exit(0 if result.wasSuccessful() else 1)
