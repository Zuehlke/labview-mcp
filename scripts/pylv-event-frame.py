# -*- coding: utf-8 -*-
"""The FILE side of lvai_add_event_frame: plan a new Event Structure frame for registered user
events, and set Use Default if Unwired on its output tunnels - no LabVIEW.

    pylv-event-frame.py plan <vi> <events-json> [--after N] [--structure UID]
    pylv-event-frame.py usedefault <bundle> <base> <uid>[,<uid>...]

An event is a registered USER event (`Cluster.Event`) or, since 2026-12-16, a STATIC one as a frame
selector names it: `"Sample": Value Change` (a control on the panel) or `<This VI>: Panel Close?`.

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
  controlEvents [{name, control, event}] and viEvents [{name, event}] - the static events, which need
               no registration: SetHandledEvents takes them as StaticControlEvents (a reference to
               the control) and StaticAppVIEvents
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


def event_types():
    """LabVIEW's `Event Type` item names, off the SetHandledEvents part (68 in LabVIEW 2026). The
    helper finds an item by NAME in the running LabVIEW's own list, so no number leaves here."""
    part = os.path.join(lvheap.own_parts(), "invoke__LV_EventStructure__SetHandledEvents.xml")
    for enum in ET.parse(part).getroot().iter("TypeDesc"):
        if enum.get("Label") == "Event Type" and enum.find("EnumLabel") is not None:
            return [e.text for e in enum.findall("EnumLabel")]
    return []


def static_event(text, types):
    """`"Sample": Value Change` -> ("control", "Sample", "Value Change"), `<This VI>: Panel Close?`
    -> ("vi", None, "Panel Close?"), else None: a user event. A control may be named without its
    quotes when what follows the last colon is an event type."""
    s = (text or "").strip()
    m = re.fullmatch(r'(".*"|<This VI>|[^<"].*?)\s*:\s*([^:]+)', s, re.S)
    if not m:
        return None
    source, event = m.group(1).strip(), m.group(2).strip()
    hit = next((t for t in types if t.lower() == event.lower()), None)
    if source == "<This VI>":
        return "vi", None, hit or event
    if hit is None and not source.startswith('"'):
        return None
    if hit == "User Event":
        return None
    return "control", source[1:-1] if source.startswith('"') else source, hit or event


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
        types = event_types()
        statics = [static_event(e, types) for e in events]
        names = [event_name(e) for e, s in zip(events, statics) if s is None]
        if not events or not all(names):
            fail("noEvents", "Name at least one event: `Cluster.Event` or `Event` for a user event, "
                 "`\"<control>\": Value Change` for a front-panel one, `<This VI>: Panel Close?`.",
                 structures=summary)
        control_events, vi_events = [], []
        labels = [aixml2vi.unescape(c.get("_name") or "") for c in root.iter()
                  if c.tag in ("Control", "Indicator")]
        for text, s in zip(events, statics):
            if s is None:
                continue
            kind, control, event = s
            if event not in types or event in ("Null", "Timeout", "User Event"):
                fail("unknownEvent", "LabVIEW has no event %r to register%s." %
                     (event, " - a Timeout frame comes from the palette" if event == "Timeout" else ""),
                     eventTypes=types)
            if kind == "vi":
                vi_events.append({"name": text.strip(), "event": event})
                continue
            hits = [x for x in labels if x == control] or [x for x in labels if x.strip() == control.strip()]
            if len(hits) != 1:
                fail("controlNotFound" if not hits else "ambiguousControl",
                     "%d controls or indicators of the panel are labelled %r." % (len(hits), control),
                     controls=labels)
            control_events.append({"name": text.strip(), "control": hits[0], "event": event})
        if structure_uid:
            pick = [f for f in found if f["st"].get("uid") == structure_uid]
            if not pick:
                fail("noSuchStructure", "No Event Structure with uid %s." % structure_uid, structures=summary)
        else:
            pick = [f for f in found if all(resolve(n, f["sources"]) for n in names)]
            if len(pick) > 1:
                fail("ambiguousStructure", "%d Event Structures %s: pass `structure` (a uid from `structures`)."
                     % (len(pick), "register every event named" if names else "could take the frame"),
                     structures=summary)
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
        handled_static = {}
        for i, text in enumerate(summary[found.index(f)]["selectors"]):
            for item in aixml2vi.event_items(text):
                s = static_event(item, types)
                if s is not None and s[0] == "control":
                    handled_static[(s[1].strip(), s[2])] = i
                elif s is None or s[0] == "vi":
                    handled_static[(None, item.split(":")[-1].strip())] = i
        for e in control_events + vi_events:
            key = (e["control"].strip() if "control" in e else None, e["event"])
            if key in handled_static:
                fail("alreadyHandled", "%s is handled already, in frame %d (%s) - LabVIEW lets one event have "
                     "one frame." % (e["name"], handled_static[key],
                                     summary[found.index(f)]["selectors"][handled_static[key]].strip()),
                     structures=summary)
        every = [(e.get("control"), e["event"]) for e in control_events + vi_events]
        if len({r["registrationIndex"] for r in resolved}) != len(resolved) or len(set(every)) != len(every):
            fail("duplicateEvents", "An event is named twice.", events=resolved)
        # LabVIEW: "Filter Events and Notify Events cannot share the same event handling case". Such a
        # frame was added and saved, and left the VI broken (2026-12-16)
        static = control_events + vi_events
        filters = [e["name"] for e in static if e["event"].endswith("?")]
        notify = [e["name"] for e in static if not e["event"].endswith("?")] + [r["name"] for r in resolved]
        if filters and notify:
            fail("filterWithNotify", "LabVIEW lets no frame handle a filter event (its name ends with `?`) "
                 "beside a notify event: add one frame for %s and another, in its own call, for %s."
                 % (", ".join(filters), ", ".join(notify)), filterEvents=filters, notifyEvents=notify)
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
                          "events": resolved, "controlEvents": control_events, "viEvents": vi_events,
                          "tunnels": tunnels, "passThrough": pass_through,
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
