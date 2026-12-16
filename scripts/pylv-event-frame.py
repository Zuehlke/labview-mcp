# -*- coding: utf-8 -*-
"""The FILE side of lvai_add_event_frame: plan a new Event Structure frame for registered user
events, and set Use Default if Unwired on its output tunnels - no LabVIEW.

    pylv-event-frame.py plan <vi> <events-json> [--after N] [--structure UID]
    pylv-event-frame.py usedefault <bundle> <base> <uid>[,<uid>...]

PLAN reads the VI through the reader (vi2aixml) and prints ONE JSON object on stdout:
  structures   every Event Structure: uid, frame count, selectors (as LabVIEW's EventSelectors
               property gives them, untrimmed), and the user events its registration carries
  structure    the one chosen: the only structure whose registration carries every event named,
               or --structure
  events       [{name, path, registrationIndex}] - registrationIndex is the EventSpec dynIndex, the
               index SetHandledEvents takes as `Event Registration Index`: the PREORDER position in
               the registration (aixml2vi.Composer._event_sources), measured 2026-12-15 -
               GetHandledEvents answered 3 for DQMH Main.vi's Show Panel frame, whose heap
               dynIndex is 3, and SetHandledEvents with 2 on Caraya's Test Properties Report
               (Events).vi registered `<Test Suite Public Events.Test Suite Result Event>`, the
               first element after the cluster's own 1
  after        the frame the new one goes after (default the last)
  tunnels      the structure's frame tunnels in the order VI Server's Tunnels[] lists them (= the
               heap's, measured on both VIs above): direction, useDefault, and passFrom - the input
               tunnel an existing frame wires straight into this output, when one does
  passThrough  [[in, out]] to wire in the new frame: an output WITHOUT Use Default if Unwired
               that some frame passes an input through to (Caraya's error and refnum pair)
  useDefault   output tunnels without the flag and with no pass-through - the new frame leaves
               them unwired, which breaks the VI ("Missing assignment to tunnel", measured), so
               the flag goes on them in the file afterwards
  error        a refusal, by name, with what was found
Leaves an output WITH the flag unwired, as DQMH's own request frames do.

USEDEFAULT sets objFlags 0x200000 on the named OUTPUT selTun dcos of an Event Structure in an
extracted bundle (pylv-set-use-default.py does the same for Case Structures and refuses an Event
Structure's). Prints `USE_DEFAULT_SET: uid,...` and `RESULT: changed|nothing-to-do`.
"""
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
import lvheap  # noqa: E402
import vi2aixml  # noqa: E402

USE_DEFAULT = 0x200000


def fail(kind, note, **extra):
    out = {"ok": False, "error": kind, "note": note}
    out.update(extra)
    print(json.dumps(out))
    sys.exit(0)


def event_name(text):
    """'<A.B>: User Event', '<A.B>', 'A.B' -> 'A.B'."""
    s = (text or "").strip()
    m = re.fullmatch(r"<(.*)>\s*(:\s*User Event)?", s)
    return (m.group(1) if m else s).strip()


def registration_of(reader, node):
    for t in node.find("termList"):
        d = t.find("dco")
        if d is not None and d.get("class") == "eventDynDCO":
            tree = reader.tid_tree(t)
            if tree is not None and tree.get("RefType") == "EventReg":
                return tree
    return None


def resolve(name, sources):
    """(path, index, how) of a user event named by its path - exactly, ignoring case, or by its
    last segment when that is unique - else None."""
    users = [(p, i) for p, i, _, inner in sources
             if inner.get("Type") == "Refnum" and inner.get("RefType") == "UserEvent"]
    for how, test in (("exact", lambda p: p == name),
                      ("ignoringCase", lambda p: p.lower() == name.lower()),
                      ("lastSegment", lambda p: p.rsplit(".", 1)[-1].lower() == name.lower())):
        hits = [(p, i) for p, i in users if test(p)]
        if len(hits) == 1:
            return hits[0][0], hits[0][1], how
        if len(hits) > 1:
            return None
    return None


def plan(vi, events, after, structure_uid):
    tmp = tempfile.mkdtemp(prefix="evframe_")
    try:
        reader = vi2aixml.Reader(lvheap.extract(vi, tmp), vi_path=os.path.abspath(vi))
        root = reader.read()
        nodes = {n.get("uid"): n for n in reader.b.bd.iter() if n.find("EventNodeEvents") is not None}
        found = []
        for st in root.iter("Structure"):
            if st.get("_name") != "Event Structure" or st.get("uid") not in nodes:
                continue
            node = nodes[st.get("uid")]
            reg = registration_of(reader, node)
            sources = aixml2vi.Composer._event_sources(reg) if reg is not None else []
            frames = [f for f in st if f.tag == "CaseFrame"]
            handled = {}
            for sp in node.findall("EventNodeEvents/SL__arrayElement"):
                k = int(sp.findtext("dynIndex") or 0)
                if k:
                    handled.setdefault(k, int(sp.findtext("diagramIdx") or 0))
            found.append({"st": st, "node": node, "sources": sources, "frames": frames, "handled": handled})
        if not found:
            fail("noEventStructure", "The VI has no Event Structure.")
        summary = [{"uid": f["st"].get("uid"), "frames": len(f["frames"]),
                    "selectors": [aixml2vi.unescape(fr.get("selector") or "") for fr in f["frames"]],
                    "userEvents": [p for p, _, _, inner in f["sources"]
                                   if inner.get("Type") == "Refnum" and inner.get("RefType") == "UserEvent"]}
                   for f in found]
        names = [event_name(e) for e in events]
        if not names or not all(names):
            fail("noEvents", "Name at least one user event, as `Cluster.Event` or `Event`.", structures=summary)
        if structure_uid:
            pick = [f for f in found if f["st"].get("uid") == structure_uid]
            if not pick:
                fail("noSuchStructure", "No Event Structure with uid %s." % structure_uid, structures=summary)
        else:
            pick = [f for f in found if all(resolve(n, f["sources"]) for n in names)]
            if len(pick) > 1:
                fail("ambiguousStructure", "%d Event Structures register every event named: pass `structure` "
                     "(a uid from `structures`)." % len(pick), structures=summary)
            if not pick and any(re.search(r'^\s*"|:\s*[A-Z][\w ]+\??\s*$', n) for n in names):
                # `"Sample": Value Change` got the advice to register its source (2026-12-15)
                fail("frontPanelEvent", "This tool adds frames for USER EVENTS only, and %s reads as a "
                     "front-panel event. Those need no registration: author the frame in the VI's AIXML "
                     "(selector `\"<control>\"\\3A Value Change`) and regenerate with lvai_generate_vi, or add "
                     "it by hand in the IDE, which keeps the layout." % ", ".join(names), structures=summary)
            if not pick:
                fail("eventNotRegistered", "No Event Structure's registration carries every event named "
                     "(%s). Register the source first - its user events are named `Cluster.Event` by the "
                     "registration's PREORDER, as `structures` lists them." % ", ".join(names),
                     structures=summary)
        f = pick[0]
        resolved = []
        for n in names:
            r = resolve(n, f["sources"])
            if r is None:
                fail("eventNotRegistered", "The registration of Event Structure %s carries no user event %r "
                     "(or several match it)." % (f["st"].get("uid"), n), structures=summary)
            path, idx, how = r
            if idx in f["handled"]:
                frame = f["handled"][idx]
                fail("alreadyHandled", "%r is handled already, in frame %d (%s) - LabVIEW lets one event have "
                     "one frame." % (path, frame, summary[found.index(f)]["selectors"][frame].strip()),
                     structures=summary)
            resolved.append({"name": n, "path": path, "registrationIndex": idx, "matched": how})
        if len({r["registrationIndex"] for r in resolved}) != len(resolved):
            fail("duplicateEvents", "An event is named twice.", events=resolved)
        nframes = len(f["frames"])
        if after is None:
            after = nframes - 1
        if not 0 <= after < nframes:
            fail("badAfter", "afterFrame must be 0..%d." % (nframes - 1), structures=summary)

        # the frame tunnels in Tunnels[] order, and which input each frame passes to an output
        outer = {t.get("_id"): t for t in f["st"] if t.tag == "Tunnel"}
        order = [t.get("_id") for t in f["frames"][0] if t.tag == "Tunnel"]
        votes = {}
        for fr in f["frames"]:
            ins = {}
            for t in fr:
                if t.tag == "Tunnel" and t.get("_id", "").startswith("In"):
                    for _, net in aixml2vi.pairs(t.get("outputs")):
                        if net:
                            ins[net] = t.get("_id")
            for t in fr:
                if t.tag == "Tunnel" and t.get("_id", "").startswith("Out"):
                    for _, net in aixml2vi.pairs(t.get("inputs")):
                        if net in ins:
                            votes.setdefault(t.get("_id"), {}).setdefault(ins[net], 0)
                            votes[t.get("_id")][ins[net]] += 1
        tunnels, pass_through, use_default = [], [], []
        for pos, tid in enumerate(order):
            o = outer.get(tid)
            out = tid.startswith("Out")
            ud = o is not None and o.get("cond") == "true"
            src = None
            if out and votes.get(tid):
                src = max(votes[tid].items(), key=lambda kv: kv[1])[0]
            tunnels.append({"index": pos, "id": tid, "direction": "out" if out else "in",
                            "uid": o.get("uid") if o is not None else None, "useDefault": ud,
                            "passFrom": src})
            if out and not ud:
                if src is not None and src in order:
                    pass_through.append([order.index(src), pos])
                else:
                    use_default.append(o.get("uid") if o is not None else None)
        print(json.dumps({"ok": True, "structures": summary, "structure": f["st"].get("uid"),
                          "frames": nframes, "after": after, "newFrame": after + 1,
                          "selectorsBefore": summary[found.index(f)]["selectors"],
                          "events": resolved, "tunnels": tunnels, "passThrough": pass_through,
                          "useDefault": use_default}))
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


def usedefault(bundle, base, uids):
    """The flag on each named output tunnel - the selTun dco of an Event Structure's term, named
    by the dco's uid or its term's - patched in the heap TEXT, as pylv-set-use-default.py does,
    so nothing else of the file changes."""
    p = os.path.join(bundle, "%s_BDHb.xml" % base)
    with open(p, encoding="utf-8", newline="") as fh:
        text = fh.read()
    root = ET.fromstring(text.encode("utf-8"))
    want = set(uids)
    patches, seen = [], set()
    for st in root.iter("SL__arrayElement"):
        if st.get("class") != "eventStruct":
            continue
        for t in st.find("termList"):
            d = t.find("dco")
            if d is None or d.get("class") != "selTun":
                continue
            hit = t.get("uid") if t.get("uid") in want else d.get("uid") if d.get("uid") in want else None
            if hit is None:
                continue
            seen.add(hit)
            flags = int(d.findtext("objFlags") or 0)
            if (flags & 0xFFF) != 0x801:
                sys.exit("tunnel %s is not an OUTPUT tunnel (objFlags 0x%X)" % (hit, flags))
            if not flags & USE_DEFAULT:
                patches.append((d.get("uid"), flags | USE_DEFAULT, hit))
    missing = want - seen
    if missing:
        sys.exit("no Event Structure output tunnel %s" % ", ".join(sorted(missing)))
    for uid, flags, _ in patches:
        pattern = re.compile(r'(<dco class="selTun" uid="%s">\s*<objFlags>)(\d+)(</objFlags>)' % re.escape(uid))
        text, n = pattern.subn(lambda m: m.group(1) + str(flags) + m.group(3), text, count=1)
        if n != 1:
            sys.exit("could not locate selTun %s's objFlags in the heap text" % uid)
    if patches:
        with open(p, "w", encoding="utf-8", newline="") as fh:
            fh.write(text)
    print("USE_DEFAULT_SET: %s" % ",".join(h for _, _, h in patches))
    print("RESULT: %s" % ("changed" if patches else "nothing-to-do"))


def main(argv):
    if len(argv) >= 3 and argv[0] == "plan":
        after = structure = None
        rest = argv[3:]
        while rest:
            k = rest.pop(0)
            if k == "--after":
                after = int(rest.pop(0))
            elif k == "--structure":
                structure = rest.pop(0)
            else:
                sys.exit("unknown argument %r" % k)
        events = json.loads(argv[2])
        if isinstance(events, str):
            events = [events]
        plan(argv[1], events, after, structure)
        return 0
    if len(argv) == 4 and argv[0] == "usedefault":
        usedefault(argv[1], argv[2], [u for u in argv[3].split(",") if u])
        return 0
    sys.exit(__doc__)


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
