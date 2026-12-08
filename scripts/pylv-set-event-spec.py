# -*- coding: utf-8 -*-
"""Repoint one EventSpec of an Event Structure at a front-panel control's
Value Change - in a pylabview bundle, no LabVIEW running.

WHY THIS EXISTS. AIXML can author an Event Structure shell, but ONLY with a
Timeout frame: a non-Timeout frame needs an event registration, which AIXML
cannot express (measured - `Register For Events: No event selected`, and the
template's own export is refused with "no event cases have no events defined").
A Timeout frame needs no registration, so it comes through intact.

That makes the whole division of labour work: AIXML authors the entire VI -
controls, numerics, queue, both loops, the subVI call - with ONE Timeout frame,
and pylabview then turns that frame into a real front-panel event and clones it
for the rest. Nothing has to be composed from nothing.

MEASURED shapes on LabVIEW 2026:

    Timeout        source 4   type 1073741825   eFlags 1   ddoUID 0
    Value Change   source 3   type 1073741826   eFlags 4   ddoUID <the DDO>

`ddoUID` is the ddo, NOT the fPDCO, and the binding is by id - so renaming the
control afterwards cannot break the event.

**`selString` MUST be written too, and assuming LabVIEW regenerates it was
wrong.** It caches the DISPLAYED frame's label as text, and a frame whose spec
was written after conversion carries `" [2]  "` - the index with an EMPTY
selector. `Print.VI To HTML` redraws it correctly, so an AIXML export, a render
and `execState` are ALL GREEN while the IDE shows a frame with no event
assigned - which looks exactly like the work not having been done. Measured
2026-09-10 against NI's own file, which carries
`" [1] "Button 1": Value Change "`.

So pass the control's `label` and this writes that cached text and points `dIdx`
at the frame. Call the frames in order; the last one becomes the displayed one.

usage:
  pylv-set-event-spec.py <bundle> <base> <diagramIdx> <controlLabel-or-ddoUid> [label]
  pylv-set-event-spec.py <bundle> <base> <diagramIdx> --user-event <Name> [dynIndex]

A CONTROL LABEL is the normal argument - it is what the event selector spells,
and this resolves it to the ddoUID itself, so no caller has to read the heap.

**A USER EVENT FRAME IS WRITABLE TOO, and this file used to say it was not.**
Measured 2026-09-11 on a from-scratch producer/consumer whose registration
refnum reached the structure as an AIXML `<Tunnel>` branched onto the dynamic
terminal by `lvai_wire_dynamic_events`:

    User Event     source 1   regFlags 1   eSource 25   type 1000
                   eFlags 0   ddoUID 0     dynIndex 1

took the VI from `execState 0` to **1**, LabVIEW's own AIXML export then read
the frame as ` <Data Event>A User Event `, and a LabVIEW save left all of it
untouched - so the spec is LabVIEW's INPUT here, not only its output.

TWO PRECONDITIONS, both outside this script. The dynamic event terminal must be
WIRED - `type 1000` alone on an unwired structure is what earlier measurements
recorded as inert - and `ddoUID` stays 0 because a user event has no front-panel
ddo to bind to.

WHAT IS NOT ISOLATED: which of `regFlags`, `type` and `dynIndex` is decisive.
They were changed together from `0 / 0 / 2`. `type 1000` is `0x03E8` and equals
the `eventRegItem`'s own `code`, so it is the candidate; this writes the whole
row rather than guessing.

`dynIndex` IS THE USER EVENT'S 1-BASED POSITION AMONG ALL THE REGISTRATION'S
ITEMS - measured 2026-10-10: MGI's Special Monitor Actor Core.vi registers two
user events as 1 and 2, the icon editor's Buffer for lossless tracking.vi its
user event as the sixth item and `dynIndex 6`, and VIs composed that way ran
right. So this RESOLVES it, from the VI's own registration - VCTP's EventReg
refnum, whose children point at the items' types in item order - the way a
control label is resolved to its ddoUID. An explicit `[dynIndex]` still wins;
a bundle carrying no registration falls back to 1, the value measured first.
"""
import io, re, sys
import xml.etree.ElementTree as ET


def registration_items(bundle, base):
    """The VI's event registration as a list in ITEM order - each user event's
    type label, None for an item that is not a user event (a control reference).

    Read off VCTP: a `Refnum RefType="EventReg"` TypeDesc lists one child per
    registration item, each pointing at the item's own type by FLAT type id
    (the position among VCTP's TypeDescs), and a user event's type carries its
    name as `Label`. Every terminal of one registration carries the same list,
    so duplicates collapse; two DIFFERENT lists are refused, because which one
    feeds the structure is not readable here. None when there is no
    registration with items at all (a VI that registers no event)."""
    root = ET.parse("%s/%s.xml" % (bundle, base)).getroot()
    sec = root.find("VCTP/Section")
    if sec is None:
        return None
    flat = [t for t in sec if t.tag == "TypeDesc"]
    lists = []
    for t in flat:
        if t.get("RefType") != "EventReg":
            continue
        kids = [c for c in t if c.tag == "TypeDesc"]
        if not kids:
            continue
        names = []
        for c in kids:
            tid = c.get("TypeID")
            target = flat[int(tid)] if tid is not None and int(tid) < len(flat) else c
            names.append(target.get("Label") if target.get("RefType") == "UserEvent" else None)
        if names not in lists:
            lists.append(names)
    if not lists:
        return None
    if len(lists) > 1:
        raise SystemExit(
            "REFUSED: the VI carries %d different event registrations (%s), and which one "
            "feeds this Event Structure is not readable from the type table - so no dynIndex "
            "is resolved. Pass it explicitly." % (len(lists), "; ".join(
                ", ".join(n or "(not a user event)" for n in l) for l in lists)))
    return lists[0]


def user_event_position(bundle, base, name):
    """`name`'s 1-based position in the registration, or None when the bundle
    carries none. Refuses a name the registration does not hold, listing what
    it does hold."""
    items = registration_items(bundle, base)
    if items is None:
        return None
    if name not in items:
        raise SystemExit(
            "REFUSED: no user event %r in the VI's event registration - it holds %s."
            % (name, ", ".join(n or "(not a user event)" for n in items)))
    if items.count(name) > 1:
        raise SystemExit("REFUSED: the registration holds user event %r %d times, so its "
                         "position is ambiguous." % (name, items.count(name)))
    return items.index(name) + 1

VALUE_CHANGE = (('source', '3'), ('type', '1073741826'), ('eFlags', '4'))
USER_EVENT = (('source', '1'), ('regFlags', '1'), ('eSource', '25'),
              ('type', '1000'), ('eFlags', '0'), ('ddoUID', '0'))


def xml_text(value):
    """Escape a string for an XML TEXT NODE.

    The cached frame label goes into `<text>...</text>`, so `&`, `<` and `>`
    have to be entities. A DOUBLE QUOTE must NOT be escaped - NI's own file
    stores the quotes around a control name raw
    (`<text>" [1] "Button 1": Value Change "</text>`), and pylabview reads the
    content up to `</text>`.

    MEASURED 2026-09-11, and it is why this function exists rather than being
    inlined: the user-event label ` <Data Event>: User Event ` was written with
    raw angle brackets, and `pylv_rebuild` then died with
    `not well-formed (invalid token): line 4662, column 43` - AFTER all three
    frames had registered successfully, so the failure named the rebuild and
    not the label. The static path had the same hole for any control label
    containing `&` or `<`; it was simply never exercised.
    """
    return value.replace('&', '&amp;').replace('<', '&lt;').replace('>', '&gt;')


def resolve_control(bundle, base, name):
    """A front-panel control's ddoUID, by its owned label.

    The name the caller has is the control's LABEL - it is what the event
    selector spells and what a person reads. The spec needs the `ddo` uid.
    Measured across three real bundles (stdBool, stdNum, stdString): the owned
    label is the `label` part with **partID 16** inside the ddo's `partsList`,
    and the ddo is the child of the `fPDCO`. Anchoring on partID is what makes
    this reliable - a boolean also carries a `multiLabel` (partID 22) holding
    its BUTTON FACE text, which is a different string and often equal to the
    name, so matching on "some label inside the control" picks the wrong one
    half the time.

    Returns (ddoUid, ddoClass) or raises with every label found, because a
    misspelling is the likely cause and the list is the useful answer.
    """
    p = "%s/%s_FPHb.xml" % (bundle, base)
    s = io.open(p, encoding='utf-8').read()
    found = []
    for m in re.finditer(r'class="fPDCO" uid="\d+">.*?<ddo class="(\w+)" uid="(\d+)">', s, re.S):
        nxt = s.find('class="fPDCO"', m.end())
        seg = s[m.end(): nxt if nxt != -1 else len(s)]
        lab = re.search(r'class="label" uid="\d+">.*?<partID>16</partID>.*?<text>"([^"]*)"</text>',
                        seg, re.S)
        if lab is None:
            continue
        found.append((lab.group(1), m.group(2), m.group(1)))
        if lab.group(1) == name:
            if m.group(1) == "typeDef":
                # a TYPEDEF instance: the event binds to the control INSIDE the holder (its part
                # with partID 8010), not to the holder. Measured 2026-12-08 on a composed probe:
                # with the holder's uid a Value (Signaling) on a typedef cluster fired NO event,
                # with the inner stdClust's uid it fired (Count A 0 -> 1); a plain cluster beside
                # it fired either way.
                inner = re.search(r'<SL__arrayElement class="(\w+)" uid="(\d+)">\s*<objFlags>-?\d+</objFlags>'
                                  r'\s*<partID>8010</partID>', seg)
                if inner is not None:
                    return inner.group(2), "typeDef->" + inner.group(1)
            return m.group(2), m.group(1)
    raise SystemExit(
        "no front-panel control labelled %r in %s.\n  labels present: %s"
        % (name, p, ", ".join("%s (%s)" % (n, c) for n, _, c in found) or "(none)"))


def main(bundle, base, diagram_idx, control, label=None, dyn=None):
    # THREE argument forms, distinguished here so the rest of the function is
    # shared: a control LABEL (the normal one), a bare ddoUID, and the
    # --user-event flag, whose next argument is the USER EVENT's name and the
    # optional one after it the dynIndex (the usage promised it for a month and
    # main() took no such argument - a sixth one was a TypeError).
    user_event = None
    dyn_index = None
    if control == '--user-event':
        if label is None:
            raise SystemExit("--user-event needs the event's name")
        user_event, label = label, None
        dyn_index = dyn if dyn is not None else user_event_position(bundle, base, user_event)
        if dyn_index is None:
            print("   no event registration in this bundle - dynIndex 1, the value measured first")
        ddo = '0'
    elif re.fullmatch(r'\d+', control):
        ddo = control
    else:
        ddo, kind = resolve_control(bundle, base, control)
        label = control if label is None else label
        print("   %r -> ddo %s (%s)" % (control, ddo, kind))

    p = "%s/%s_BDHb.xml" % (bundle, base)
    s = io.open(p, encoding='utf-8').read()

    es = s.index('class="eventStruct"')
    en = s.index('<EventNodeEvents', es)
    # An Event Structure whose every static event was bound to a DELETED control has NO spec
    # left, and pylabview then writes the list self-closing: <EventNodeEvents elements="0" />.
    # Measured 2026-09-30 after lvai_graft_diagram deleted a scaffold's pasted duplicates. Open
    # it into a pair so the append path below has a closing tag to insert before.
    empty = re.compile(r'<EventNodeEvents elements="0"\s*/>').match(s, en)
    if empty:
        outer = s[s.rindex('\n', 0, en) + 1:en]
        s = (s[:en] + '<EventNodeEvents elements="0">\n' + outer + '  </EventNodeEvents>'
             + s[empty.end():])
    end = s.index('</EventNodeEvents>', en)

    # find the EventSpec whose diagramIdx matches
    target = None
    pos = en
    while True:
        m = re.compile(r'<SL__arrayElement class="EventSpec">').search(s, pos, end)
        if not m:
            break
        close = s.index('</SL__arrayElement>', m.end()) + len('</SL__arrayElement>')
        blk = s[m.start():close]
        if re.search(r'<diagramIdx>%s</diagramIdx>' % diagram_idx, blk):
            target = (m.start(), close, blk)
            break
        pos = close
    if not target:
        # No spec for this frame yet - APPEND one. This is the case after a
        # round trip through ConvertAIXMLToVI: the frames, their data nodes and
        # their filter entries all survive (diagramList / dataNodeList /
        # filterNodeList keep their count) but EventNodeEvents is collapsed to
        # the single Timeout spec, so the other frames have no event at all and
        # LabVIEW reports "An event specifier must be defined for each event
        # handling case". Adding the missing entries restores them - no frame
        # has to be cloned, because the frame is already there.
        proto = re.search(r'( *)<SL__arrayElement class="EventSpec">.*?</SL__arrayElement>',
                          s[en:end], re.S)
        # No spec left to copy the indentation from (the emptied list above): indent one step
        # inside the EventNodeEvents element, which is where every spec sits.
        ind = proto.group(1) if proto else s[s.rindex('\n', 0, en) + 1:en] + '  '
        rows = [u'<SL__arrayElement class="EventSpec">',
                u'  <diagramIdx>%s</diagramIdx>' % diagram_idx,
                u'  <source>0</source>',
                u'  <regFlags>0</regFlags>',
                u'  <eSource>0</eSource>',
                u'  <type>0</type>',
                u'  <eFlags>0</eFlags>',
                u'  <ddoUID>0</ddoUID>',
                u'  <menuTag />',
                u'  <dynIndex>0</dynIndex>',
                u'  </SL__arrayElement>']
        blk = u'\n'.join(ind + r for r in rows)
        # insert before the closing tag, keeping list order = diagramIdx order
        ins = s.rindex('\n', 0, end) + 1
        s = s[:ins] + blk + '\n' + s[ins:]
        m = re.compile(r'<EventNodeEvents elements="(\d+)">').search(s, es)
        s = s[:m.start()] + '<EventNodeEvents elements="%d">' % (int(m.group(1)) + 1) + s[m.end():]
        print("   appended an EventSpec for diagramIdx %s (%s -> %s entries)"
              % (diagram_idx, m.group(1), int(m.group(1)) + 1))
        start = s.index(blk)
        close = start + len(blk)
    else:
        start, close, blk = target
    before = dict(re.findall(r'<(source|type|eFlags|ddoUID)>(-?\d+)</\1>', blk))
    new = blk
    if user_event is not None:
        fields = USER_EVENT + (('dynIndex', str(dyn_index or 1)),)
    else:
        fields = VALUE_CHANGE + (('ddoUID', str(ddo)),)
    for tag, val in fields:
        new, n = re.subn(r'<%s>-?\d+</%s>' % (tag, tag), '<%s>%s</%s>' % (tag, val, tag), new)
        assert n == 1, "expected one <%s> in the EventSpec, got %d" % (tag, n)

    s = s[:start] + new + s[close:]

    # The CACHED frame label. Without this the IDE shows " [N]  " - an event
    # case with no event - however correct the EventSpec is.
    if user_event is not None:
        # The cached text for a user-event frame. LabVIEW's own AIXML export
        # spells the selector ` <Name>A User Event `, so the displayed form
        # puts the event NAME IN ANGLE BRACKETS where a control label carries
        # double quotes. Written for the same reason as the static case: the IDE
        # reads this text and not the spec, so without it the frame shows
        # " [N]  " however correct the spec is.
        want = xml_text('" [%s] <%s>: User Event "' % (diagram_idx, user_event))
        if not re.compile(r'<dIdx>(\d+)</dIdx>').search(s, es):
            # No dIdx: LabVIEW omits it while frame 0 is the visible one, and
            # the cached label then describes frame 0. Leave both alone - the
            # visible frame's label is still right, and rewriting it to this
            # frame would make the label disagree with the frame shown.
            print("   no dIdx (frame 0 is visible) - cached label left alone")
            want = None
        if want is not None:
            m = re.compile(r'(<selString class="selLabel".*?<text>)(.*?)(</text>)', re.S).search(s, es)
            assert m, "no selString on this event structure"
            s = s[:m.start(2)] + want + s[m.end(2):]
            m = re.compile(r'<dIdx>(\d+)</dIdx>').search(s, es)
            assert m, "no dIdx on this event structure"
            s = s[:m.start()] + '<dIdx>%s</dIdx>' % diagram_idx + s[m.end():]
            print("   selString -> %r, dIdx -> %s" % (want, diagram_idx))
    elif label is not None:
        # The stored text CONTAINS raw double quotes - NI's own reads
        #   <text>" [1] "Button 1": Value Change "</text>
        # so the content must be taken up to </text>, never "to the next quote".
        # Matching to the next quote stops inside the label and every further
        # call then APPENDS instead of replacing, which built up
        #   " [2] "Button 2": Value Change "Button 1": Value Change "stop": ... "
        want = xml_text('" [%s] "%s": Value Change "' % (diagram_idx, label))
        if not re.compile(r'<dIdx>(\d+)</dIdx>').search(s, es):
            # No dIdx: LabVIEW omits it while frame 0 is the visible one, and
            # the cached label then describes frame 0. Leave both alone - the
            # visible frame's label is still right, and rewriting it to this
            # frame would make the label disagree with the frame shown.
            print("   no dIdx (frame 0 is visible) - cached label left alone")
            want = None
        if want is not None:
            m = re.compile(r'(<selString class="selLabel".*?<text>)(.*?)(</text>)', re.S).search(s, es)
            assert m, "no selString on this event structure"
            s = s[:m.start(2)] + want + s[m.end(2):]
            m = re.compile(r'<dIdx>(\d+)</dIdx>').search(s, es)
            assert m, "no dIdx on this event structure"
            s = s[:m.start()] + '<dIdx>%s</dIdx>' % diagram_idx + s[m.end():]
            print("   selString -> %r, dIdx -> %s" % (want, diagram_idx))

    io.open(p, 'w', encoding='utf-8', newline='').write(s)
    was = ('Timeout' if before.get('type') == '1073741825'
           else 'type ' + before.get('type', '?'))
    if user_event is not None:
        print("OK diagramIdx %s: %s -> User Event <%s>, dynIndex %s"
              % (diagram_idx, was, user_event, dyn_index or 1))
    else:
        print("OK diagramIdx %s: %s -> Value Change on ddo %s" % (diagram_idx, was, ddo))


if __name__ == '__main__':
    main(*sys.argv[1:])
