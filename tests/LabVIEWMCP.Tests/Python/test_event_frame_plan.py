# -*- coding: utf-8 -*-
"""scripts/pylv-event-frame.py - the file side of lvai_add_event_frame (gap report 2026-12-14, item 3.2).

    python test_event_frame_plan.py <repo root>

Run by EventFrameToolTests through the bundled interpreter, no LabVIEW. `plan` resolves the user
events a new frame handles to their SetHandledEvents `Event Registration Index` - the EventSpec
dynIndex, PREORDER over the registration (measured 2026-12-15: GetHandledEvents answered 3 for
the Show Panel frame of Fixtures/dqmh-main/Main.vi, whose heap dynIndex is 3) - and finds the
tunnels the new frame must wire or flag. `usedefault` sets the flag in an extracted bundle.
"""
import json
import os
import shutil
import subprocess
import sys
import tempfile
import unittest
import contextlib
import io

REPO = sys.argv.pop(1) if len(sys.argv) > 1 else os.getcwd()
sys.path.insert(0, os.path.join(REPO, "scripts", "aixml-pylabview"))
import aixml2vi  # noqa: E402
import lvheap  # noqa: E402

SCRIPT = os.path.join(REPO, "scripts", "pylv-event-frame.py")
MAIN = os.path.join(REPO, "tests", "LabVIEWMCP.Tests", "Fixtures", "dqmh-main", "Main.vi")

# a cluster of THREE user events, frames for two of them: Reset is registered and unhandled
PROBE = """<VI _name="FramePlanProbe.vi" description="Two of three cluster events handled.">
  <FreeLabel comment="Reset is registered, not handled." uid="4200" uid_parent="root"/>
  <Control _name="Module Events" outputs="value:4201.value" type="cluster{ref{UserEvent}{cluster{bool.Stop?}}.Stop,ref{UserEvent}{cluster{int32.N}}.Count,ref{UserEvent}{cluster{bool.Hard}}.Reset}" uid="4201" uid_parent="root" value=""/>
  <Node _name="Register For Events" inputs="event registration refnum:,error in (no error):,event source:4201.value" outputs="event registration refnum:4204.event registration refnum,error out:4204.error out" uid="4204" uid_parent="root"/>
  <Structure _name="While Loop" count="4220.value" label="Handler" uid="4220" uid_parent="root">
    <Tunnel _id="In1" inputs="value:4204.event registration refnum" outputs="value:4221.value" uid="4221" uid_parent="4220"/>
    <Structure _name="Event Structure" uid="4230" uid_parent="4220">
      <Tunnel _id="In1" inputs="value:4221.value" uid="4231" uid_parent="4230"/>
      <CaseFrame selector=" &lt;Module Events.Count&gt;\\3A User Event " uid="4240" uid_parent="4230">
        <Tunnel _id="In1" outputs="value:" uid="4241" uid_parent="4240"/>
        <Node _name="Event Data Node" fields="N" outputs="N:4244.N" uid="4244" uid_parent="4240"/>
        <Indicator _name="Count Seen" inputs="value:4244.N" type="int32" uid="4245" uid_parent="4240" value="0"/>
        <Constant outputs="value:4246.value" type="bool" uid="4246" uid_parent="4240" value="false"/>
        <Tunnel _id="Out1" inputs="value:4246.value" uid="4247" uid_parent="4240"/>
      </CaseFrame>
      <CaseFrame selector=" &lt;Module Events.Stop&gt;\\3A User Event " uid="4260" uid_parent="4230">
        <Tunnel _id="In1" outputs="value:" uid="4261" uid_parent="4260"/>
        <Node _name="Event Data Node" fields="Stop?" outputs="Stop?:4264.Stop?" uid="4264" uid_parent="4260"/>
        <Tunnel _id="Out1" inputs="value:4264.Stop?" uid="4267" uid_parent="4260"/>
      </CaseFrame>
      <Tunnel _id="Out1" outputs="value:4270.value" uid="4270" uid_parent="4230"/>
    </Structure>
    <Condition inputs="value:4270.value" uid="4271" uid_parent="4220" value="stop"/>
  </Structure>
  <Indicator _name="error out" inputs="value:4204.error out" type="cluster{bool.status,int32.code,string.source}" uid="4280" uid_parent="root" value="[false,0,]"/>
</VI>
"""


def run(*args):
    """The script's JSON answer (plan) or its stdout (usedefault)."""
    p = subprocess.run([sys.executable, "-I", SCRIPT] + list(args), capture_output=True, text=True,
                       encoding="utf-8")
    if p.returncode != 0:
        raise AssertionError("exit %d: %s%s" % (p.returncode, p.stdout, p.stderr))
    return p.stdout


def plan(vi, events, *extra):
    return json.loads(run("plan", vi, json.dumps(events), *extra).strip().splitlines()[-1])


class FramePlan(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.work = tempfile.mkdtemp(prefix="evplan_")
        src = os.path.join(cls.work, "probe.xml")
        with open(src, "w", encoding="utf-8") as f:
            f.write(PROBE)
        cls.probe = os.path.join(cls.work, "FramePlanProbe.vi")
        out = io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(out):
            code = aixml2vi.main([src, cls.probe])
        assert code == 0, out.getvalue()

    @classmethod
    def tearDownClass(cls):
        shutil.rmtree(cls.work, ignore_errors=True)

    def test_an_unhandled_cluster_event_gets_its_preorder_index(self):
        p = plan(self.probe, ["Module Events.Reset"])
        self.assertTrue(p["ok"], p)
        # Module Events 1, Stop 2, Count 3, Reset 4
        self.assertEqual([("Module Events.Reset", 4)], [(e["path"], e["registrationIndex"]) for e in p["events"]])
        self.assertEqual(1, p["after"])
        self.assertEqual(2, p["newFrame"])

    def test_an_output_with_no_pass_through_and_no_flag_is_flagged(self):
        p = plan(self.probe, ["<Module Events.Reset>: User Event"])
        outs = [t for t in p["tunnels"] if t["direction"] == "out"]
        self.assertEqual(1, len(outs))
        self.assertEqual([], p["passThrough"])
        self.assertEqual([outs[0]["uid"]], p["useDefault"])

    def test_the_flag_goes_into_the_file_and_only_there(self):
        p = plan(self.probe, ["Reset"])
        bundle = os.path.join(self.work, "bundle")
        main_xml = lvheap.extract(self.probe, bundle)
        base = os.path.splitext(os.path.basename(main_xml))[0]
        with open(os.path.join(bundle, base + "_BDHb.xml"), encoding="utf-8") as f:
            before = f.read()
        out = run("usedefault", bundle, base, ",".join(p["useDefault"]))
        self.assertIn("RESULT: changed", out)
        with open(os.path.join(bundle, base + "_BDHb.xml"), encoding="utf-8") as f:
            after = f.read()
        changed = [(a, b) for a, b in zip(before.splitlines(), after.splitlines()) if a != b]
        self.assertEqual(1, len(changed), changed)
        self.assertEqual(int(changed[0][0].strip()[10:-11]) | 0x200000, int(changed[0][1].strip()[10:-11]))
        self.assertIn("RESULT: nothing-to-do", run("usedefault", bundle, base, ",".join(p["useDefault"])))

    def test_refusals_name_what_is_there(self):
        p = plan(self.probe, ["Module Events.Count"])
        self.assertEqual("alreadyHandled", p["error"])
        self.assertIn("frame 0", p["note"])
        p = plan(self.probe, ["Module Events.Nope"])
        self.assertEqual("eventNotRegistered", p["error"])
        self.assertIn("Module Events.Reset", p["structures"][0]["userEvents"])
        self.assertEqual("badAfter", plan(self.probe, ["Reset"], "--after", "7")["error"])

    def test_a_front_panel_event_needs_no_registration(self):
        # refused as frontPanelEvent until 2026-12-16, told to register its source until 2026-12-15
        p = plan(self.probe, ['"Count Seen": value change', "<This VI>: Panel Resize"])
        self.assertTrue(p["ok"], p)
        self.assertEqual([("Count Seen", "Value Change")], [(e["control"], e["event"]) for e in p["controlEvents"]])
        self.assertEqual(["Panel Resize"], [e["event"] for e in p["viEvents"]])
        self.assertEqual([], p["events"])
        # its quotes are optional, as long as an event type follows
        p = plan(self.probe, ["Count Seen: Value Change"])
        self.assertEqual(1, len(p["controlEvents"]))

    def test_a_filter_event_shares_no_frame_with_a_notify_event(self):
        # this mix was planned as ok, saved, and broke the VI (2026-12-16)
        p = plan(self.probe, ['"Count Seen": Value Change', "<This VI>: Panel Close?"])
        self.assertEqual("filterWithNotify", p["error"])
        self.assertEqual((["<This VI>: Panel Close?"], ['"Count Seen": Value Change']),
                         (p["filterEvents"], p["notifyEvents"]))
        self.assertTrue(plan(self.probe, ["<This VI>: Panel Close?"])["ok"])

    def test_a_front_panel_event_is_refused_by_name(self):
        p = plan(self.probe, ['"Sample": Value Change'])
        self.assertEqual("controlNotFound", p["error"])
        self.assertIn("Count Seen", p["controls"])
        self.assertEqual("unknownEvent", plan(self.probe, ['"Count Seen": Value Changed'])["error"])
        self.assertEqual("duplicateEvents",
                         plan(self.probe, ['"Count Seen": Value Change', "Count Seen: Value Change"])["error"])

    def test_a_handled_front_panel_event_names_its_frame(self):
        monitor = os.path.join(REPO, "tests", "LabVIEWMCP.Tests", "Fixtures", "diagram-edit", "composed", "Monitor Main.vi")
        p = plan(monitor, ['"Reset": Value Change'])
        self.assertEqual("alreadyHandled", p["error"])
        self.assertIn('"Reset"', p["note"])
        self.assertTrue(plan(monitor, ['"Sample": Value Change'])["ok"])

    def test_dqmh_main_every_request_is_handled_and_the_outputs_keep_their_flag(self):
        p = plan(MAIN, ["Account Manager Request Events.Show Panel"])
        self.assertEqual("alreadyHandled", p["error"])
        self.assertIn("frame 2", p["note"])
        s = p["structures"][0]
        self.assertEqual(12, s["frames"])
        self.assertEqual(9, len(s["userEvents"]))
        self.assertEqual("Account Manager Request Events.Stop Module", s["userEvents"][0])


if __name__ == "__main__":
    suite = unittest.TestLoader().loadTestsFromTestCase(FramePlan)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
