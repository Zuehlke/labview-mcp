# -*- coding: utf-8 -*-
"""A CLUSTER of user events as a Register For Events source (gap report 2026-12-14, item 3).

    python test_event_cluster_sources.py <repo root>

Run by EventClusterSourceTests through the bundled interpreter. LabVIEW numbers an EventSpec's
dynIndex in PREORDER over the registration: each source takes the next index, and a cluster of
user events is followed by its elements. Measured 2026-12-15 on three saved files: DQMH's Main.vi
(Fixtures/dqmh-main, ATM_DQMH_Cold_10's Account Manager) registers one cluster and handles its
nine events as 2..10; NI's AF Customer Actor Core.vi registers two clusters and handles 2, 4, 5, 6;
Caraya's Test Properties Report (Events).vi a cluster of five and then `report`, which is 7. The
composer refused the cluster source and counted top-level items only until that day; the
composed probe below was RUN in LabVIEW 2026 the same day (its events reached the right frames).
"""
import contextlib
import io
import os
import shutil
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET

REPO = sys.argv.pop(1) if len(sys.argv) > 1 else os.getcwd()
sys.path.insert(0, os.path.join(REPO, "scripts", "aixml-pylabview"))
import aixml2vi  # noqa: E402
import lvheap  # noqa: E402
import vi2aixml  # noqa: E402

MAIN = os.path.join(REPO, "tests", "LabVIEWMCP.Tests", "Fixtures", "dqmh-main", "Main.vi")

EVENTS = "cluster{ref{UserEvent}{cluster{bool.Stop?}}.Stop,ref{UserEvent}{cluster{int32.N}}.Count}"

PROBE = """<VI _name="ClusterSourceProbe.vi" description="A cluster of user events and one user event, one node.">
  <FreeLabel comment="Cluster and single user event, one node." uid="4200" uid_parent="root"/>
  <Control _name="Module Events" outputs="value:4201.value" type="%s" uid="4201" uid_parent="root" value=""/>
  <Constant _name="report" outputs="value:4202.value" type="string" uid="4202" uid_parent="root" value=""/>
  <Node _name="Create User Event" inputs="user event datatype:4202.value,error in:" outputs="user event:4203.user event,error out:4203.error out" uid="4203" uid_parent="root"/>
  <Node _name="Register For Events" inputs="event registration refnum:,error in (no error):4203.error out,event source:4201.value,event source:4203.user event" outputs="event registration refnum:4204.event registration refnum,error out:4204.error out" uid="4204" uid_parent="root"/>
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
      <CaseFrame selector=" &lt;report&gt;\\3A User Event " uid="4250" uid_parent="4230">
        <Tunnel _id="In1" outputs="value:" uid="4251" uid_parent="4250"/>
        <Node _name="Event Data Node" fields="report" outputs="report:4254.report" uid="4254" uid_parent="4250"/>
        <Indicator _name="Report Seen" inputs="value:4254.report" type="string" uid="4255" uid_parent="4250" value=""/>
        <Constant outputs="value:4256.value" type="bool" uid="4256" uid_parent="4250" value="false"/>
        <Tunnel _id="Out1" inputs="value:4256.value" uid="4257" uid_parent="4250"/>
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


def read_vi(path):
    """(Reader, its tmp dir) over a VI's extracted heap; the caller removes the dir."""
    tmp = tempfile.mkdtemp(prefix="evclu_read_")
    main_xml = lvheap.extract(path, tmp)
    reader = vi2aixml.Reader(main_xml, vi_path=os.path.abspath(path))
    reader.read()
    return reader, tmp


def specs_by_selector(reader):
    """{selector text of a frame -> [dynIndex of its EventSpecs]} and the registration item types."""
    out, items = {}, []
    for n in reader.b.bd.iter():
        if n.find("EventNodeEvents") is not None:
            sel = reader.event_selectors(n, len(list(n.find("diagramList"))))
            for sp in n.findall("EventNodeEvents/SL__arrayElement"):
                text = aixml2vi.unescape(sel[int(sp.findtext("diagramIdx"))]).strip()
                out.setdefault(text, []).append(int(sp.findtext("dynIndex")))
        if n.get("class") == "eventRegNode":
            for t in n.find("termList"):
                d = t.find("dco")
                if d is not None and d.get("class") == "hGrowCItem":
                    tt = reader.tid_tree(d, snapshot=True)
                    if tt is not None and tt.get("RefType") == "EventReg":
                        items = aixml2vi.fields(tt)
    return out, items


def compose(aixml):
    """(exit code, log, path of the composed VI in a tmp dir)."""
    work = tempfile.mkdtemp(prefix="evclu_")
    src = os.path.join(work, "probe.xml")
    with open(src, "w", encoding="utf-8") as f:
        f.write(aixml)
    vi = os.path.join(work, "ClusterSourceProbe.vi")
    out = io.StringIO()
    with contextlib.redirect_stdout(out), contextlib.redirect_stderr(out):
        code = aixml2vi.main([src, vi])
    return code, out.getvalue(), work, vi


class ClusterSources(unittest.TestCase):
    def test_the_composer_numbers_a_cluster_and_its_events_in_preorder(self):
        code, log, work, vi = compose(PROBE % EVENTS)
        try:
            self.assertEqual(0, code, log)
            reader, tmp = read_vi(vi)
            try:
                specs, items = specs_by_selector(reader)
            finally:
                shutil.rmtree(tmp, ignore_errors=True)
            # Module Events 1, Stop 2, Count 3, report 4
            self.assertEqual({"<Module Events.Count>: User Event": [3], "<report>: User Event": [4],
                              "<Module Events.Stop>: User Event": [2]}, specs, log)
            # ONE item for the cluster, carrying the user-event CFields as LabVIEW's save does
            self.assertEqual(2, len(items))
            self.assertEqual("Cluster", items[0].get("Type"))
            self.assertEqual("Module Events", items[0].get("Label"))
            self.assertEqual(("0x0001", "0x0000", "0x03E8"),
                             tuple(items[0].get(k) for k in ("ref.CField0", "ref.CField2", "ref.CField4")))
            self.assertTrue(all(c.get("ref.CField4") is None for c in aixml2vi.fields(items[0])))
        finally:
            shutil.rmtree(work, ignore_errors=True)

    def test_a_cluster_from_Bundle_By_Name_is_named_after_the_cluster_wired_in(self):
        """GapTests Handler.vi (2026-12-15): user events bundled into a constant `Module Events`
        and registered. LabVIEW draws the frame <Module Events.Count>; the composer named it
        #1.Count and refused the right selector."""
        bundled = PROBE.replace(
            '<Control _name="Module Events" outputs="value:4201.value" type="%s" uid="4201" uid_parent="root" value=""/>',
            '<Constant _name="Module Events" outputs="value:4290.value" type="%s" uid="4290" uid_parent="root" value=""/>\n'
            '  <Constant _name="Stop" outputs="value:4291.value" type="cluster{bool.Stop?}" uid="4291" uid_parent="root" value="[false]"/>\n'
            '  <Constant _name="Count" outputs="value:4292.value" type="cluster{int32.N}" uid="4292" uid_parent="root" value="[0]"/>\n'
            '  <Node _name="Create User Event" inputs="user event datatype:4291.value,error in:" outputs="user event:4293.user event,error out:" uid="4293" uid_parent="root"/>\n'
            '  <Node _name="Create User Event" inputs="user event datatype:4292.value,error in:" outputs="user event:4294.user event,error out:" uid="4294" uid_parent="root"/>\n'
            '  <Node _name="Bundle By Name" fields="Stop,Count" inputs="Stop:4293.user event,Count:4294.user event,input cluster:4290.value" outputs="output cluster:4201.value" uid="4295" uid_parent="root"/>')
        self.assertNotEqual(bundled, PROBE)
        code, log, work, vi = compose(bundled % "cluster{ref{UserEvent}{cluster{bool.Stop?}.Stop}.Stop,ref{UserEvent}{cluster{int32.N}.Count}.Count}")
        try:
            self.assertEqual(0, code, log)
            reader, tmp = read_vi(vi)
            try:
                specs, items = specs_by_selector(reader)
            finally:
                shutil.rmtree(tmp, ignore_errors=True)
            self.assertEqual("Module Events", items[0].get("Label"))
            self.assertIn("<Module Events.Count>: User Event", specs, log)
            self.assertIn("<Module Events.Stop>: User Event", specs, log)
        finally:
            shutil.rmtree(work, ignore_errors=True)

    def test_a_cluster_holding_something_else_is_refused_by_name(self):
        code, log, work, _ = compose(PROBE % "cluster{ref{UserEvent}{cluster{bool.Stop?}}.Stop,int32.Count}")
        shutil.rmtree(work, ignore_errors=True)
        self.assertEqual(2, code, log)
        self.assertIn("cluster of user events", log)

    def test_an_event_the_cluster_lacks_names_what_it_has(self):
        code, log, work, _ = compose((PROBE % EVENTS).replace("Module Events.Count", "Module Events.Reset"))
        shutil.rmtree(work, ignore_errors=True)
        self.assertEqual(2, code, log)
        self.assertIn("Module Events.Count", log)
        self.assertIn("Module Events.Stop", log)

    def test_the_preorder_matches_what_labview_saved_in_dqmh_main(self):
        """Composer._event_sources over the registration LabVIEW saved gives every EventSpec's
        dynIndex the path the reader names its frame by."""
        reader, tmp = read_vi(MAIN)
        try:
            specs, items = specs_by_selector(reader)
        finally:
            shutil.rmtree(tmp, ignore_errors=True)
        reg = ET.Element("TypeDesc", {"Type": "Refnum", "RefType": "EventReg"})
        reg.extend(items)
        by_index = {i: p for p, i, _, _ in aixml2vi.Composer._event_sources(reg)}
        self.assertEqual("Account Manager Request Events", by_index[1])
        user = {k: v for k, v in specs.items() if k.endswith("User Event")}
        self.assertEqual(9, len(user), specs)
        for selector, idx in user.items():
            self.assertEqual(selector, "<%s>: User Event" % by_index[idx[0]])
        self.assertEqual(list(range(2, 11)), sorted(i for v in user.values() for i in v))


if __name__ == "__main__":
    # the class by name, not unittest.main(): the server's resident worker runs a script through
    # exec, so sys.modules["__main__"] is the WORKER and main() finds no tests (as test_format.py)
    suite = unittest.TestLoader().loadTestsFromTestCase(ClusterSources)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() and result.testsRun else 1)
