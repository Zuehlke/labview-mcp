#!/usr/bin/env python3
"""aixml_lint.py - offline linter for AIXML documents.

Finds the faults that are decidable WITHOUT LabVIEW, so that a document can be
released for generation without spending a round trip to learn it was wrong.
No LabVIEW, no MCP, no network, Python 3 standard library only.

    python aixml_lint.py <file.xml> [...]     human readable
    python aixml_lint.py --json <file.xml>    machine readable

Exit code 1 when at least one finding is an error, 0 otherwise.

WHY THESE CHECKS. Measured on one session: ~24 of ~80 tool calls were corrective,
and three fault classes were offline-decidable while neither lvai_validate_aixml
nor lvai_check_aixml reported them:

  A  uid_parent naming an element that EXISTS but is the wrong one. Nothing
     reports it - LabVIEW silently puts the element on the diagram it names, so a
     CaseFrame ends up in a different Case Structure and validate answers
     errorCode 0. lvai_check_aixml only asks whether uid_parent names *some*
     element, which it does.
  B  a net that is consumed but never produced. LabVIEW says
     "<Element>: Contains unwired or bad terminal" and names the CONSUMER, which
     sends you to the wrong end of the wire.
  C  a net that is produced but never consumed. Legitimate on its own, so a
     warning - but a mistyped net name shows up as a B and a C together, and that
     pair is reported as one finding with the likely intended name.

THE PARSING TRAP, and it must be solved before anything else works. In
inputs/outputs/fields, ":" separates a terminal name from a net name and "," the
entries, so those characters are escaped inside names: \\3A colon, \\2C comma,
\\0A newline, \\5C backslash. Real examples: the Select primitive's output is
"s? t\\3Af"; a Property Node carries fields="write+Front Panel Window\\3AState";
terminal names read "error in (no error)" and "max queue size (-1\\2C unlimited)".

Note what the trap actually is: the escape REPLACES the character, so the raw
attribute value holds no literal colon for those names and a plain split is
already correct. What breaks is the ORDER - unescape first and "s? t\\3Af" becomes
"s? t:f", which then splits into two phantom entries. So: split, THEN unescape.
The splitter below is escape-aware anyway, which costs three lines and makes the
intent legible instead of load-bearing on that argument.

A net name is an OPAQUE TOKEN. The uid.terminal convention is only a convention -
"dec.Do_Write" and "banana.value" are both valid - so net names are never
decomposed here, only compared.
"""

from __future__ import annotations

import argparse
import collections
import difflib
import json
import os
import re
import sys
import xml.etree.ElementTree as ET

# --------------------------------------------------------------------------
# Vocabulary
# --------------------------------------------------------------------------

#: Elements that can lexically contain other elements. A uid_parent may only name
#: one of these (or "root"). "Node" is in the list because a disable structure is
#: a Node whose children are Diagram elements.
CONTAINER_TAGS = frozenset({"VI", "Structure", "CaseFrame", "Diagram", "ShiftReg", "Node"})

#: Attributes holding a "terminal:net,terminal:net" list. The direction is taken
#: from the ATTRIBUTE and not from the element kind, which is what makes one rule
#: cover every shape: Control/Constant carry outputs only, Indicator inputs only,
#: Node/Call both, and a Tunnel carries whichever of the two its position implies
#: - inputs at structure level for an In tunnel, outputs inside the frame, the
#: mirror image for an Out tunnel, and BOTH in the single element a loop tunnel
#: is written as. Same for a shift register: Left feeds the loop (outputs) and is
#: fed by the initialiser (inputs); Right is fed from inside (inputs) and its
#: output net leaves the loop on its own (outputs).
LIST_ATTR_DIRECTION = {"outputs": "produce", "inputs": "consume"}

#: Attributes holding ONE bare net name rather than a terminal:net list.
#: count names the loop's own "i" output net - it does NOT wire N, maxin does.
#: maxout is the mirror of maxin and is empty in every document measured here;
#: it is treated as a producer so that an unknown direction cannot manufacture a
#: false "consumed but never produced".
BARE_NET_ATTRS = {
    ("Structure", "count"): "produce",
    ("Structure", "maxin"): "consume",
    ("Structure", "maxout"): "produce",
    ("Structure", "selectin"): "consume",
    # An Event Structure's TIMEOUT input - our attribute, composed on pylabview only (2026-11-19)
    ("Structure", "timeoutin"): "consume",
    # P of a parallel For Loop - ours as well (2026-12-25)
    ("Structure", "workersin"): "consume",
    ("Structure", "workersout"): "produce",
    ("CaseFrame", "selectout"): "produce",
    # A CONDITIONAL output tunnel READS its condition net - `cond="4414.hit"` on an indexing
    # Out tunnel. Without this row an Equal? feeding only a cond was reported net-unconsumed,
    # a false positive lvai_af_remove_hook has carried since it was written.
    ("Tunnel", "cond"): "consume",
}

#: uid values below this are inside the range LabVIEW reserves for its own panel heap, and
#: generating one logs `HeapObjMapImpl.cpp(226) : DWarn 0xBB613420: trying to override with
#: non-reserved UID` - one event per element, at VALIDATE time, before anything is written.
#:
#: THE CEILING IS NOT 42, AND IT MOVES. This was 42 until 2026-09-09, taken from the first
#: DWarn anyone looked at. The warning names the live ceiling as `max: N sat: N`, and N GROWS
#: with the panel heap as a session runs. Counted over the 132 blocks of one full build:
#:
#:     max: 42  32x     max: 55  30x     max: 71  22x     max: 81  20x
#:     max: 69   8x     max: 95   6x     max: 87/88/91/79/77  2x each
#:     max: 129  2x     max: 163  2x
#:
#: Range 42 to 163, and **100 of 132 blocks - 76 % - had a ceiling above 42**. A document with
#: uids between 50 and 160 therefore passed this check and warned anyway, the more likely the
#: longer LabVIEW had been up. That also explains why the shipped helpers "log nothing": they
#: are generated early, when the ceiling is still low.
#:
#: THE CEILING IS 4200, NOT 5000, AND THIS SAID 5000 UNTIL 2026-09-14 - which made the lint
#: disagree with `AixmlCheck.SafeUidBase` and flag every file the generators themselves emit.
#: The reasoning above is sound and the number drawn from it was not: the observed ceilings run
#: 42 to 163, and 4200 is TWENTY-SIX TIMES the top of that range, so 5000 was a round number
#: above the data rather than a threshold the data supports.
#:
#: Settled by measurement on a LabVIEW that had been up ~50 minutes, with a CONTROL - because a
#: probe that detects nothing proves nothing:
#:
#:     four elements at uids 4200-4230    dwarnCount 7 -> 7     (no events)
#:     four elements at uids 10-13        dwarnCount 7 -> 11    (one per element)
#:
#: and the control's own message named the live ceiling: `max: 69 sat: 67`. So 4200 is clear with
#: room to spare, and warning about it only trained readers to ignore the check.
#:
#: KEEP THIS EQUAL TO AixmlCheck.SafeUidBase. Two implementations of one rule that disagree are
#: worse than either alone - this one spent days telling people their compliant files were wrong.
LOW_UID_CEILING = 4200

#: uid="0" is a SENTINEL, not a number: it may be reused within one document and
#: LabVIEW assigns the element an id of its own. Excluded from the duplicate and
#: low-uid checks.
SENTINEL_UID = "0"

_ESCAPE_RE = re.compile(r"\\([0-9A-Fa-f]{2})")
_INT_RE = re.compile(r"^-?\d+$")
_HEX2_RE = re.compile(r"[0-9A-Fa-f]{2}")
BACKSLASH = chr(92)

#: How AIXML actually spells an enum: an integer type carrying its item list, e.g.
#: uint8{Init,Wait Card,Main Menu}. Measured over 52 proven documents - `enum{...}` does NOT
#: occur and was this module's own bug: the check below tested `type.startswith("enum")` and
#: was therefore DEAD CODE on real files, firing only for the hand-written fixture that had
#: agreed with it. The repository's own rule, learned three times: a tool tested against a
#: plausible fixture is not tested.
_ENUM_TYPE_RE = re.compile(r"^u?int(?:8|16|32|64)\{(.*)\}$", re.DOTALL)


def unescape(text: str) -> str:
    """Turn AIXML's \\XX hex escapes back into the characters they stand for."""
    return _ESCAPE_RE.sub(lambda m: chr(int(m.group(1), 16)), text)


def split_unescaped(text: str, sep: str, maxsplit: int = -1) -> list[str]:
    """Split on separators that are not inside a \\XX escape sequence.

    Walks the string treating a backslash plus two hex digits as one atomic unit,
    so a separator can never be taken from inside an escape. Call this on the RAW
    attribute value and unescape the pieces afterwards - never the other way
    round, which is the trap this module's docstring describes.
    """
    parts: list[str] = []
    buf: list[str] = []
    i = 0
    n = len(text)
    while i < n:
        ch = text[i]
        if ch == "\\" and _ESCAPE_RE.match(text, i):
            buf.append(text[i : i + 3])
            i += 3
            continue
        if ch == sep and (maxsplit < 0 or len(parts) < maxsplit):
            parts.append("".join(buf))
            buf = []
            i += 1
            continue
        buf.append(ch)
        i += 1
    parts.append("".join(buf))
    return parts


def split_top_level(text: str, sep: str) -> list[str]:
    """Split on separators that are OUTSIDE every {...} group, and outside escapes.

    A type string nests: `cluster{uint16{Dark Roast,Decaf}.Kind,string.Name}` has commas at
    two depths and only the outer one separates fields. Splitting without counting braces
    tore the enum labels apart and reported the fragments as unknown base types - 1166
    findings over 668 of LabVIEW's own exports, nearly all of them this one bug.
    """
    parts: list[str] = []
    buf: list[str] = []
    depth = 0
    i = 0
    while i < len(text):
        ch = text[i]
        if ch == "\\" and _ESCAPE_RE.match(text, i):
            buf.append(text[i : i + 3])
            i += 3
            continue
        if ch == "{":
            depth += 1
        elif ch == "}":
            depth -= 1
        elif ch == sep and depth == 0:
            parts.append("".join(buf))
            buf = []
            i += 1
            continue
        buf.append(ch)
        i += 1
    parts.append("".join(buf))
    return parts


def parse_terminal_list(value: str) -> list[tuple[str, str]]:
    """Parse a "terminal:net,terminal:net" attribute into (terminal, net) pairs.

    The net may be empty, which means the terminal is deliberately unwired.
    Splitting on the FIRST unescaped colon is what keeps a terminal name whose own
    colon is escaped - "s? t\\3Af" - in one piece.
    """
    pairs: list[tuple[str, str]] = []
    for entry in split_unescaped(value, ","):
        if not entry.strip():
            continue
        halves = split_unescaped(entry, ":")
        if len(halves) == 1:
            pairs.append((unescape(halves[0]), ""))
        else:
            # a RAW colon inside the terminal name (`s? t:f:4220.out`, Select's output written
            # without its \\3A): the net is after the LAST colon, or the net comes out as
            # `t:f:4220.out` and is reported as a typo of the real one. check_raw_colons
            # names the spelling itself.
            pairs.append((unescape(":".join(halves[:-1])), unescape(halves[-1])))
    return pairs


def check_raw_colons(elements) -> list:
    """A terminal name with an UNESCAPED colon - NI writes Select's output as `s? t\\3Af`. The
    composer happens to accept `s? t:f`; a stricter reader splits it at the wrong colon."""
    findings = []
    for e in elements:
        for attr in ("inputs", "outputs"):
            raw = e.el.get(attr)
            if not raw:
                continue
            for entry in split_unescaped(raw, ","):
                if len(split_unescaped(entry, ":")) > 2:
                    term = ":".join(split_unescaped(entry, ":")[:-1])
                    findings.append(Finding(
                        "warning", "terminal-raw-colon", e.uid, e.label(), e.path,
                        f'{attr} names the terminal "{term}" with a raw colon - write it as '
                        f'NI exports it, with \\3A for the colon (`s? t\\3Af` for Select).'))
    return findings


# --------------------------------------------------------------------------
# Findings
# --------------------------------------------------------------------------

SEVERITY_ORDER = {"error": 0, "warning": 1, "info": 2}


class Finding:
    __slots__ = ("severity", "code", "uid", "element", "path", "message")

    def __init__(self, severity, code, uid, element, path, message):
        self.severity = severity
        self.code = code
        self.uid = uid
        self.element = element
        self.path = path
        self.message = message

    def as_dict(self) -> dict:
        return {
            "severity": self.severity,
            "check": self.code,
            "uid": self.uid,
            "element": self.element,
            "path": self.path,
            "message": self.message,
        }


class _El:
    """One element plus the lexical facts the checks need."""

    __slots__ = ("el", "tag", "uid", "uid_parent", "name", "lexical_parent", "path")

    def __init__(self, el, lexical_parent, path):
        self.el = el
        self.tag = el.tag
        self.uid = el.get("uid")
        self.uid_parent = el.get("uid_parent")
        self.name = el.get("_name") or el.get("target") or el.get("_id") or ""
        self.lexical_parent = lexical_parent
        self.path = path

    def label(self) -> str:
        bits = [self.tag]
        if self.name:
            bits.append(repr(self.name))
        return " ".join(bits)


def _walk(root) -> list[_El]:
    """Flatten the document, recording each element's LEXICAL parent and path."""
    out: list[_El] = []
    counter: dict[int, collections.Counter] = {}

    def rec(el, parent, path):
        out.append(_El(el, parent, path))
        me = out[-1]
        counter[id(el)] = collections.Counter()
        for child in el:
            counter[id(el)][child.tag] += 1
            idx = counter[id(el)][child.tag]
            uid = child.get("uid")
            step = child.tag
            if uid is not None:
                step += f"[uid={uid}]"
            else:
                step += f"[{idx}]"
            rec(child, me, f"{path}/{step}")

    rec(root, None, root.tag)
    return out


# --------------------------------------------------------------------------
# The checks
# --------------------------------------------------------------------------


def check_parents(elements: list[_El]) -> list[Finding]:
    """A - uid_parent must be the element it is lexically nested in."""
    findings: list[Finding] = []
    by_uid: dict[str, _El] = {}
    for e in elements:
        if e.uid is not None and e.uid != SENTINEL_UID and e.uid not in by_uid:
            by_uid[e.uid] = e

    for e in elements:
        if e.uid_parent is None:
            continue
        parent = e.lexical_parent
        if parent is None:
            continue
        expected = "root" if parent.tag == "VI" else parent.uid
        if expected is None:
            continue
        if e.uid_parent == expected:
            continue

        named = by_uid.get(e.uid_parent)
        if e.uid_parent != "root" and named is None:
            findings.append(
                Finding(
                    "error",
                    "parent-dangling",
                    e.uid,
                    e.label(),
                    e.path,
                    f'uid_parent="{e.uid_parent}" names no element in this document; '
                    f"LabVIEW puts the element on the TOP-LEVEL diagram and reports "
                    f'nothing. It is nested in {parent.label()}, so it must say "{expected}".',
                )
            )
        elif named is not None and named.tag not in CONTAINER_TAGS:
            findings.append(
                Finding(
                    "error",
                    "parent-not-a-container",
                    e.uid,
                    e.label(),
                    e.path,
                    f'uid_parent="{e.uid_parent}" names a {named.tag}, which cannot hold '
                    f"children. It is nested in {parent.label()}, so it must say "
                    f'"{expected}".',
                )
            )
        else:
            target = f"{named.label()}" if named else "the top-level diagram"
            # WHICH ONE LabVIEW FOLLOWS depends on the direction, and this message said
            # "uid_parent" for both until 2026-09-25. Measured that day as a clean A/B: a seed
            # constant NESTED in a While Loop with uid_parent="root" landed INSIDE the loop
            # (ValidateAIXML: "While Loop: Is a member of a cycle"), the same constant written at
            # top level validated and converted. So a nested element follows its NESTING. The
            # other direction - top level, uid_parent naming a structure - reached the structure
            # for Node/Control/Indicator/Constant and NOT for FreeLabel (CLAUDE.md, 2026-09-08).
            follows = (
                "follows the NESTING, not uid_parent - measured 2026-09-25, a seed constant "
                'nested in a While Loop with uid_parent="root" landed inside the loop and '
                "made the diagram a cycle"
                if parent.tag != "VI"
                else "honours uid_parent for a Node, Control, Indicator or Constant written at "
                "top level, and IGNORES it for a FreeLabel, which then lands on root"
            )
            findings.append(
                Finding(
                    "error",
                    "parent-mismatch",
                    e.uid,
                    e.label(),
                    e.path,
                    f'uid_parent="{e.uid_parent}" points at {target}, but the element is '
                    f'lexically nested in {parent.label()} (uid="{expected}"). LabVIEW '
                    f"{follows}. Make the two agree.",
                )
            )
    return findings


def collect_nets(elements: list[_El]):
    """Build the document-wide producer and consumer maps.

    Document-wide and NOT per scope, on purpose: an input tunnel is implicit, so a
    node inside a Case frame may read a root net directly and LabVIEW creates the
    tunnel itself (measured, and executed). A scope-by-scope analysis reports
    those as unproduced and is wrong.
    """
    produced: dict[str, list[tuple[_El, str, str]]] = collections.defaultdict(list)
    consumed: dict[str, list[tuple[_El, str, str]]] = collections.defaultdict(list)

    for e in elements:
        for attr, direction in LIST_ATTR_DIRECTION.items():
            raw = e.el.get(attr)
            if raw is None:
                continue
            for terminal, net in parse_terminal_list(raw):
                if not net:
                    continue  # deliberately unwired
                bucket = produced if direction == "produce" else consumed
                bucket[net].append((e, attr, terminal))

        for (tag, attr), direction in BARE_NET_ATTRS.items():
            if e.tag != tag:
                continue
            raw = e.el.get(attr)
            if raw is None:
                continue
            net = unescape(raw).strip()
            if not net or attr == "cond" and net in ("true", "false"):
                continue        # cond="true" on a frame's tunnel is a flag (use default if unwired), no net
            bucket = produced if direction == "produce" else consumed
            bucket[net].append((e, attr, attr))

    return produced, consumed


def check_nets(produced, consumed) -> list[Finding]:
    """B and C - and the typo pair the two of them make together."""
    findings: list[Finding] = []
    def _self_named(net: str) -> bool:
        """LabVIEW's exporter spells an UNWIRED terminal as a net named after the consuming
        element's own uid - `<Indicator uid="121" inputs="value:121.value"/>` in a document
        that has no diagram content at all. Authoring spells the same thing as an empty net,
        `value:`. Measured over 668 cached exports: this convention alone accounted for 42 of
        the 73 remaining net errors, every one of them a VI LabVIEW itself wrote. A net that
        names its own consumer and has no producer feeds nothing and means nothing, so it is
        dropped rather than reported in either dialect."""
        return any(
            e.uid and net.startswith(e.uid + ".") for e, _attr, _term in consumed[net]
        )

    unproduced = sorted(
        net for net in consumed if net not in produced and not _self_named(net)
    )
    unconsumed = sorted(net for net in produced if net not in consumed)
    paired: set[str] = set()

    for net in unproduced:
        readers = consumed[net]
        where = ", ".join(f"{e.label()} {attr}:{term}" for e, attr, term in readers[:3])
        suggestions = difflib.get_close_matches(net, unconsumed, n=1, cutoff=0.8)
        if suggestions:
            other = suggestions[0]
            paired.add(other)
            writers = produced[other]
            wsrc = ", ".join(f"{e.label()} {attr}" for e, attr, _ in writers[:3])
            e0 = readers[0][0]
            findings.append(
                Finding(
                    "error",
                    "net-typo",
                    e0.uid,
                    e0.label(),
                    e0.path,
                    f'net "{net}" is read by {where} but nothing writes it, while '
                    f'"{other}" is written by {wsrc} and nothing reads it. One name is '
                    f"mistyped - the two differ by very little.",
                )
            )
        else:
            e0 = readers[0][0]
            findings.append(
                Finding(
                    "error",
                    "net-unproduced",
                    e0.uid,
                    e0.label(),
                    e0.path,
                    f'net "{net}" is read by {where} but no element writes it. LabVIEW '
                    f'reports this as "Contains unwired or bad terminal" against the '
                    f"reader, which points away from the cause.",
                )
            )

    def _mandatory_frame_input(net: str) -> bool:
        """An `In` tunnel inside a CaseFrame is REQUIRED to be declared in every frame,
        used or not - so its net going unread carries no information. Measured on a
        verified ten-VI build: 62 of 78 net-unconsumed warnings were exactly this, all on
        working code. The rule elsewhere says an unused one may be written with an empty
        net; naming it uniformly instead is just as valid and must not be punished."""
        for e, attr, _term in produced[net]:
            if not (
                e.tag == "Tunnel"
                and (e.el.get("_id") or "").startswith("In")
                and e.lexical_parent is not None
                and e.lexical_parent.tag == "CaseFrame"
            ):
                return False
        return True

    for net in unconsumed:
        if net in paired or _mandatory_frame_input(net):
            continue
        writers = produced[net]
        e0 = writers[0][0]
        where = ", ".join(f"{e.label()} {attr}:{term}" for e, attr, term in writers[:3])
        # A Control is a different story from a node output: an unread node output is an
        # everyday convenience, whereas an unread Control means the VI takes an input on its
        # front panel and ignores it. Same severity, sharper sentence.
        if all(e.tag == "Control" for e, _, _ in writers):
            reason = (
                "so the VI accepts this input and never uses it. Deliberate for a panel-only "
                "control; otherwise a wire is missing."
            )
        else:
            reason = (
                "Legitimate for an output nobody needs; suspicious if you meant to wire it "
                "somewhere."
            )
        findings.append(
            Finding(
                "warning",
                "net-unconsumed",
                e0.uid,
                e0.label(),
                e0.path,
                f'net "{net}" is written by {where} but nothing reads it. {reason}',
            )
        )
    return findings


def check_uids(elements: list[_El]) -> list[Finding]:
    """Duplicate uids, and uids inside LabVIEW's reserved range."""
    findings: list[Finding] = []
    seen: dict[str, list[_El]] = collections.defaultdict(list)
    for e in elements:
        if e.uid is None or e.uid == SENTINEL_UID:
            continue
        seen[e.uid].append(e)

    for uid, group in sorted(seen.items()):
        if len(group) > 1:
            where = ", ".join(g.path for g in group)
            findings.append(
                Finding(
                    "error",
                    "uid-duplicate",
                    uid,
                    group[0].label(),
                    group[0].path,
                    f'uid="{uid}" is used by {len(group)} elements ({where}). LabVIEW '
                    f"silently renumbers the duplicates, so a later export stops matching "
                    f"this file and any net or uid_parent naming it becomes ambiguous.",
                )
            )
    # ONE finding per document, not per element. The remedy - renumber - is a property of
    # the document, and reporting it per element buried everything else: 32 772 warnings over
    # 664 of 668 cached exports, 1237 over our own 39 helpers. It is also mostly not the
    # author's business, because in an EXPORT the uids are LabVIEW's own.
    low = sorted(
        (int(e.uid), e) for uid, group in seen.items()
        for e in group[:1] if _INT_RE.match(uid) and int(uid) < LOW_UID_CEILING
    )
    if low:
        nums = [n for n, _ in low]
        first = low[0][1]
        findings.append(
            Finding(
                "warning",
                "uid-low",
                str(nums[0]),
                f"{len(low)} element(s), first {first.label()}",
                first.path,
                f"{len(low)} uid(s) between {nums[0]} and {nums[-1]} are inside the range "
                f"LabVIEW reserves for its own panel heap. If you AUTHORED this, each one logs "
                f'"trying to override with non-reserved UID" at VALIDATE time, before anything '
                f"is written, and LabVIEW assigns its own id anyway - number from "
                f"{LOW_UID_CEILING}, which a whole ten-VI build measured silent. It matters "
                f"because that log saturates at 100 events and pylv_status reports the count as "
                f"a health signal. If this is an EXPORT, the uids are LabVIEW's own and there "
                f"is nothing to do.",
            )
        )

    return findings


def check_required_input(elements: list[_El]) -> list[Finding]:
    """A NEW VI with pane inputs, no `error in` and no required input - the twin of the C#
    `noRequiredInput`. Never repaired, because only the author knows which input is the most
    important; a warning since issue #294 (what the AIXML states is kept); an input with no `connection` counts as required, as LabVIEW reads it."""
    inputs = [e for e in elements if e.tag == "Control" and e.el.get("conIdx") is not None]
    if not inputs or any(e.name == "error in" for e in inputs):
        return []
    if any(e.el.get("connection") in (None, "required") for e in inputs):
        return []
    names = ", ".join('"%s"' % e.name for e in inputs)
    return [
        Finding(
            "warning",
            "no-required-input",
            None,
            "VI",
            "VI",
            "a VI generated completely new needs one REQUIRED input: `error in`, or without one its "
            "most important input. None of %s is required - set connection=\"required\" on the "
            "one that matters (the user's rule of 2026-10-31)." % names,
        )
    ]


def check_terminal_flags(elements: list[_El], new_vi: bool = False) -> list[Finding]:
    """conIdx without connection - LabVIEW reads the omission as required."""
    findings: list[Finding] = []
    for e in elements:
        if e.tag not in ("Control", "Indicator"):
            continue
        # An explicitly required OUTPUT does exactly the same damage as an omitted
        # connection=, and the omission check alone was an arbitrary gap. Measured over 52
        # proven documents: 88 Indicators carry conIdx and every one says "recommended",
        # none says "required" - so flagging it costs no false positive.
        if e.tag == "Indicator" and e.el.get("connection") == "required":
            findings.append(
                Finding(
                    "error",
                    "conn-required-output",
                    e.uid,
                    e.label(),
                    e.path,
                    'connection="required" on an Indicator makes every CALLER that leaves the '
                    "terminal unwired non-executable with Error 1003, while this VI itself "
                    'validates, compiles, runs and exports perfectly. Write "recommended". On a '
                    "VI that already exists the fix is {LV.ConnectorPane} SetWireRule(conIdx, 2), "
                    "not a regeneration - that moves no terminal, so no caller changes.",
                )
            )
            continue

        # A NEW VI's `error in` IS `required` - the user's rule of 2026-10-31, which REPLACED the
        # 2026-09-16 rule this check enforced before ("recommended"): a required error input makes
        # every caller put the VI into the data flow. Only with --new-vi, the twin of
        # lvai_check_aixml's newVi: the AIXML of a VI that already exists keeps its flags, and the
        # shipped helpers are not deliverables. Narrow on purpose: only the exact house label,
        # because `error in (no error)` belongs to a callee we do not own. `e.name`, NOT
        # `e.label()` - the latter renders as "Control 'error in'" and matched nothing for one
        # revision of the old rule.
        if (
            new_vi
            and e.tag == "Control"
            and e.name == "error in"
            and e.el.get("conIdx") is not None
            and e.el.get("connection") not in (None, "required")
        ):
            findings.append(
                Finding(
                    "warning",
                    "conn-error-in-not-required",
                    e.uid,
                    e.label(),
                    e.path,
                    'error in carries connection="%s"; a VI generated completely new makes it '
                    '"required", so no caller can drop the VI on a diagram and forget it. '
                    "It is kept as written (issue #294): right only where it was asked for." % e.el.get("connection"),
                )
            )
            continue

        if e.el.get("conIdx") is None or e.el.get("connection") is not None:
            continue
        if e.tag == "Indicator":
            findings.append(
                Finding(
                    "error",
                    "conn-missing-output",
                    e.uid,
                    e.label(),
                    e.path,
                    "an Indicator with conIdx and no connection= is read as REQUIRED, "
                    "which is never right for an output: every caller that leaves the "
                    "terminal unwired becomes non-executable with Error 1003, while this "
                    "VI itself validates, compiles, runs and exports perfectly. Write "
                    'connection="recommended".',
                )
            )
        else:
            findings.append(
                Finding(
                    "info",
                    "conn-missing-input",
                    e.uid,
                    e.label(),
                    e.path,
                    "a Control with conIdx and no connection= is read as REQUIRED. That "
                    "is a legitimate choice for an input, but say so explicitly rather "
                    "than inheriting it.",
                )
            )
    return findings


def check_value_escapes(elements: list[_El]) -> list[Finding]:
    """A backslash in a `value` is an escape INTRODUCER and must be a \\XX pair.

    A raw one is `Error 42, values in the input are not escaped correctly` - and it is a
    WHOLE-FILE refusal, so one unescaped separator loses every VI in that document. It has
    shipped inside a tool once, with a unit test that asserted the raw separator.

    SCOPE IS `value` ONLY, and that is measured rather than cautious. Across 52 proven
    documents every backslash in a `value` is a valid \\XX pair (26 of them) - but
    `description` carries three RAW ones in `scripts/lvai_class_names.xml`, a shipped helper
    that generates and runs, where the text quotes a Windows path in prose
    (`vi.lib\\Utility\\traverseref.llb\\...`). So `description` tolerates a raw backslash and
    flagging it there would be a false positive on working code. `outputs`, `inputs`, `fields`
    and `target` carry only valid pairs, but none was ever measured REFUSING a raw one, so they
    stay out too.
    """
    findings: list[Finding] = []
    for e in elements:
        raw = e.el.get("value")
        if not raw:
            continue
        i = 0
        while True:
            i = raw.find(BACKSLASH, i)
            if i < 0:
                break
            if raw[i + 1 : i + 2] == BACKSLASH:
                i += 2
                continue
            if not _HEX2_RE.fullmatch(raw[i + 1 : i + 3]):
                findings.append(
                    Finding(
                        "error",
                        "value-raw-backslash",
                        e.uid,
                        e.label(),
                        e.path,
                        f'value="{raw[:60]}" contains a backslash that is not a \\XX escape. '
                        f"A path separator must be written \\5C. LabVIEW refuses the WHOLE "
                        f"FILE with Error 42, so this one character loses every VI in this "
                        f"document.",
                    )
                )
                break  # one finding per element is enough to send you to the attribute
            i += 1
    return findings


def check_case_tunnels(elements: list[_El]) -> list[Finding]:
    """Every OUT tunnel of a case structure must appear in every frame.

    An output tunnel a frame does not assign leaves that case's output unwired, which breaks
    the VI. An orphan `_id` inside a frame - one the structure does not declare - dangles.

    THE IN DIRECTION IS DELIBERATELY NOT CHECKED, and that is a correction. The rule as
    written elsewhere is "every frame must declare every tunnel", and measured over 52 proven
    documents that is too strong: `scripts/lvai_add_class_method.xml` and
    `scripts/lvlu_add_test_method.xml` both have a frame that declares only `Out1` and omits
    `In1`-`In3`, and both are shipped helpers that run. So an unused IN tunnel may be left out
    of a frame; an OUT one may not - UNLESS the structure's tunnel carries cond="true", "use
    default if unwired", which NI's own exports omit from frames routinely.

    THE DEFAULT FRAME IS NOT CHECKED EITHER, for the same reason. "Always add a Default frame"
    would fire on all 8 case structures in those documents - none has one, including two whose
    selectors are plain strings - because a fully covered enum needs no Default. A rule that is
    wrong on every proven instance is not a rule.
    """
    findings: list[Finding] = []
    for e in elements:
        if e.tag != "Structure":
            continue
        frames = [c for c in e.el if c.tag == "CaseFrame"]
        if not frames:
            continue

        declared = {c.get("_id") for c in e.el if c.tag == "Tunnel" and c.get("_id")}
        # an output tunnel with cond="true" ("use default if unwired") MAY be left out of a
        # frame - that frame then gives the type's default. 143 of 600 of NI's cached exports
        # carry one; the composer builds it (t89), and the ATM build's agent was told it was an
        # error and rewired its frames with FALSE constants (2026-10-11)
        defaulted = {c.get("_id") for c in e.el if c.tag == "Tunnel" and c.get("cond") == "true"}
        required_out = {i for i in declared if i.startswith("Out") and i not in defaulted}

        for frame in frames:
            inner = {c.get("_id") for c in frame if c.tag == "Tunnel" and c.get("_id")}
            uid = frame.get("uid")
            path = f"{e.path}/CaseFrame[uid={uid}]"
            label = f"CaseFrame {frame.get('selector')!r}"

            missing = sorted(required_out - inner)
            if missing:
                findings.append(
                    Finding(
                        "error",
                        "case-frame-missing-out-tunnel",
                        uid,
                        label,
                        path,
                        f"this frame does not assign {', '.join(missing)}, which the structure "
                        f"declares. An output tunnel left unassigned in one case leaves that "
                        f"case's output unwired and breaks the VI - the other frames assigning "
                        f"it is not enough.",
                    )
                )

            orphan = sorted(i for i in inner if i not in declared)
            if orphan:
                findings.append(
                    Finding(
                        "error",
                        "case-frame-orphan-tunnel",
                        uid,
                        label,
                        path,
                        f"this frame declares {', '.join(orphan)}, which the structure itself "
                        f"does not. A case tunnel exists at both levels or at neither; the "
                        f"inner half alone connects to nothing outside.",
                    )
                )
    return findings


TUNNEL_ID_RE = re.compile(r"(In|Out|Local)[1-9][0-9]*")


def check_tunnel_ids(elements: list[_El]) -> list[Finding]:
    """A Tunnel's `_id` IS its direction: NI's schema allows only `(In|Out)[1-9][0-9]*`
    (stacked-sequence locals add `LocalN`), and the composer reads an `In` prefix as input and
    anything else as output. A CLD benchmark build (2026-11-18) wrote `_id="iFD"`; the composer
    failed a regeneration later with "case tunnel iFD: no typed wire reaches it". The C# check
    (`tunnelIdNotDirection`) and aixml2vi.py's `refuse_bad_tunnel_ids` say the same."""
    findings: list[Finding] = []
    for e in elements:
        if e.tag != "Tunnel" or TUNNEL_ID_RE.fullmatch(e.el.get("_id") or ""):
            continue
        findings.append(Finding(
            "error", "tunnel-id", e.uid, e.label(), e.path,
            f"_id={e.el.get('_id')!r}: a tunnel's _id must be In<n> (input) or Out<n> (output), "
            f"n from 1 - the prefix IS the direction (NI's schema: (In|Out)[1-9][0-9]*)."))
    return findings


def _load_catalogue() -> tuple[set[tuple[str, str]], set[str]]:
    """The VI Server property catalogue, for the ONE lookup that is safe against its gaps.

    THE CATALOGUE CANNOT VALIDATE AIXML VOCABULARY, measured 2026-09-09 over the 39 shipped
    helpers - all of which generate and run. Of the 240 Property/Invoke references in them,
    **94 are absent from the catalogue**: 55 of 162 properties and 39 of 78 methods, exactly
    half. The cause is that it is keyed by DISPLAY NAME while AIXML wants the scripting
    identifier - `{LV.VI} Set Control Value [Variant]` is listed, `Ctrl Val.Set` is what a
    Call must say and is listed nowhere. Even the class column is short: `{LV.Project}` and
    `{LV.LVClassLibrary}` are used by shipped helpers and missing. So a membership check
    would accuse working code, which is worse than no check at all.
    What IS sound is a POSITIVE lookup, used by check_property_nodes below.
    """
    here = os.path.dirname(os.path.abspath(__file__))
    path = os.path.join(here, os.pardir, "docs", "vi-server-properties.tsv")
    props: set[tuple[str, str]] = set()
    classes: set[str] = set()
    try:
        with open(path, encoding="utf-8") as fh:
            for line in fh:
                parts = line.rstrip("\n").split("\t")
                if len(parts) >= 2 and parts[0].startswith("{"):
                    classes.add(parts[0])
                    props.add((parts[0], parts[1]))
    except OSError:
        return set(), set()  # shipped beside the exe; absent is not an error
    return props, classes


_CATALOGUE_PROPS, _CATALOGUE_CLASSES = _load_catalogue()


def check_property_nodes(elements: list[_El]) -> list[Finding]:
    """Property and Invoke Node vocabulary, limited to what is measurably decidable.

    Measured 2026-09-09 against the real ValidateAIXML:
      link="User Input" on a Property Node  ->  Error 53, "Unrecognized or unsupported
          attribute set in Node "Property Node" with UID 4300". `link` is in the generated
          attribute list but an implicit/linked property node is not authorable.
      fields="read+Label\\3AText" on {LV.Control}  ->  "Property Node: Invalid property",
          PLUS a cascade onto innocent nodes ("the type of the source is void").
      fields="read+Label.Text" on {LV.Control}  ->  errorCode 0.
    So a nested property IS authorable and the separator is a DOT. The report this was built
    from concluded "two nodes, no nested property"; the two-node chain also validates, but it
    is not required.
    """
    findings: list[Finding] = []
    for e in elements:
        if e.tag != "Node" or e.name not in ("Property Node", "Invoke Node"):
            continue

        # NO CHECK ON link=. It was a warning until 2026-09-09 and it was simply wrong:
        # link= is the WORKING way to bind an implicit Property Node to a front-panel
        # control, and a verified ten-VI build uses it 28 times -
        # `link="Card Simulator" type="{LV.Boolean}" fields="write+Strings[4]"` with the
        # error wire threaded through. Two probes of mine failed with it, but both had
        # invented a control name and class that did not match anything on the pane, so
        # they measured my fixture and not the attribute. LabVIEW's own exporter writes it
        # on 275 nodes besides. A check that flags the documented, working form is worse
        # than no check.

        cls = e.el.get("type")
        for entry in split_unescaped(e.el.get("fields") or "", ","):
            entry = unescape(entry).strip()
            if not entry:
                continue
            if "+" not in entry:
                findings.append(
                    Finding(
                        "error",
                        "propnode-field-format",
                        e.uid,
                        e.label(),
                        e.path,
                        f'fields entry "{entry}" has no direction. LabVIEW requires '
                        f'"direction+Name" - write read+{entry} or write+{entry}.',
                    )
                )
                continue

            name = entry.split("+", 1)[1]
            if not cls or ":" not in name or not _CATALOGUE_PROPS:
                continue
            head = name.split(":", 1)[0]
            # POSITIVE lookups only: the head IS a property, the whole name is NOT. Every
            # legitimate colon name in the shipped helpers has a category prefix for a head -
            # Project, Connector Pane, Front Panel Window, Application, Typedef - and none of
            # those is a property in its own right, so this fired 0 times on 33 real names.
            if (cls, head) in _CATALOGUE_PROPS and (cls, name) not in _CATALOGUE_PROPS:
                findings.append(
                    Finding(
                        "warning",
                        "propnode-nested-colon",
                        e.uid,
                        e.label(),
                        e.path,
                        f'"{name}" on {cls} looks like a nested property written with a '
                        f'COLON. "{head}" is a property of that class in its own right, so '
                        f'the nesting separator is a DOT: write "{head}.{name.split(":", 1)[1]}". '
                        f'The colon form answers "Property Node: Invalid property" and drags '
                        f"innocent nodes into the message with it.",
                    )
                )
    return findings


def _load_vocabulary():
    """The names a Property or Invoke Node may use - the SAME four tables AixmlCheck.cs embeds:
    LabVIEW's catalogue (vi-server-properties.tsv, vi-server-methods.tsv), its class list
    (vi-server-classes.tsv) and the names WORKING AIXML uses (vi-server-aixml-names.tsv, from
    scripts/harvest_aixml_vi_server_names.py). A name in either source is known - the catalogue
    alone misses half of our own helpers' names (see _load_catalogue above). Absent tables leave
    the vocabulary empty, and an empty vocabulary judges nothing."""
    docs = os.path.join(os.path.dirname(os.path.abspath(__file__)), os.pardir, "docs")
    props: dict[str, set[str]] = {}
    methods: dict[str, set[str]] = {}
    classes: set[str] = set()

    def rows(name):
        try:
            with open(os.path.join(docs, name), encoding="utf-8") as fh:
                next(fh, None)
                for line in fh:
                    if line.strip():
                        yield line.rstrip("\r\n").split("\t")
        except OSError:
            return

    for r in rows("vi-server-properties.tsv"):
        if len(r) >= 2:
            props.setdefault(r[0], set()).add(r[1])
    for r in rows("vi-server-methods.tsv"):
        if len(r) >= 2:
            methods.setdefault(r[0], set()).add(_fold_method(r[1]))
    for r in rows("vi-server-aixml-names.tsv"):
        if len(r) >= 3 and r[1] == "property":
            props.setdefault(r[0], set()).add(r[2])
        elif len(r) >= 3 and r[1] == "method":
            methods.setdefault(r[0], set()).add(_fold_method(r[2]))
    for r in rows("vi-server-classes.tsv"):
        if r and r[0]:
            classes.add(r[0])
    return props, methods, classes


def _load_subobjects():
    """class -> [(property, object class)] from vi-server-subobjects.tsv - the properties that
    lead into a sub-object (a graph's Plot, X Scale, Cursor; a Label), as AixmlCheck.cs embeds it."""
    path = os.path.join(os.path.dirname(os.path.abspath(__file__)), os.pardir, "docs", "vi-server-subobjects.tsv")
    subs: dict[str, list[tuple[str, str]]] = {}
    try:
        with open(path, encoding="utf-8") as fh:
            next(fh, None)
            for line in fh:
                r = line.rstrip("\r\n").split("\t")
                if len(r) >= 3:
                    subs.setdefault(r[0], []).append((r[1], r[2]))
    except OSError:
        pass
    return subs


def _fold_method(name: str) -> str:
    """A method's dotted and spaced spellings are one name; LabVIEW accepts either."""
    return " ".join(name.replace(".", " ").split())


_VOCAB_PROPS, _VOCAB_METHODS, _VOCAB_CLASSES = _load_vocabulary()
_VOCAB_SUBOBJECTS = _load_subobjects()


def _nested_spellings(cls: str, name: str) -> list[str]:
    """`Plot Name` on {LV.WaveformGraph} -> ['Plot.Plot Name']: the dotted fields of the class
    whose sub-object has that property (AixmlCheck: ViServerVocabulary.NestedSpellings)."""
    return [p + "." + name for p, obj in _VOCAB_SUBOBJECTS.get(cls, ()) if name in _VOCAB_PROPS.get(obj, ())]


def _nearest_name(name: str, known) -> str | None:
    best, best_d = None, None
    for cand in known:
        d = _edit_distance(name.lower(), cand.lower())
        if best_d is None or d < best_d:
            best, best_d = cand, d
    return best if best is not None and best_d <= max(2, len(name) // 3) else None


def _edit_distance(a: str, b: str) -> int:
    prev = list(range(len(b) + 1))
    for i in range(1, len(a) + 1):
        cur = [i] + [0] * len(b)
        for j in range(1, len(b) + 1):
            cur[j] = min(cur[j - 1] + 1, prev[j] + 1, prev[j - 1] + (a[i - 1] != b[j - 1]))
        prev = cur
    return prev[len(b)]


def check_vi_server_names(elements: list[_El]) -> list[Finding]:
    """Property fields and Invoke targets no source knows - AixmlCheck.CheckViServerNames.

    MEASURED 2026-10-10, LabVIEW 2026 32-bit: fields="read+Version Number" on {LV.Application}
    KILLED LabVIEW inside ConvertAIXMLToVI, 4 of 4 runs (`Fatal insanities ... in
    ReportInsanities`); `Application\\3AVersion Number` converted and ran. Only that class and
    that shape were measured. So:
      error   property-name-unknown     unknown, and a known name of the class is `Category:` +
                                        it - the crash shape; lvai_convert_aixml_to_vi and
                                        lvai_validate_aixml refuse such a document
      warning property-name-not-known   unknown otherwise (both lists are incomplete)
      warning method-name-not-known     an Invoke target nobody lists
      warning vi-server-class-unknown   an {LV.*} type that is not one of the 296 classes
      warning property-on-sub-object    a sub-object's property written bare (`Plot Name` for
                                        `Plot.Plot Name`; docs/vi-server-subobjects.tsv)
    A dotted nested property (`Label.Text`) is accepted when its head is a known property.
    """
    findings: list[Finding] = []
    if not _VOCAB_PROPS:
        return findings
    for e in elements:
        if e.tag != "Node" or e.name not in ("Property Node", "Invoke Node"):
            continue
        cls = e.el.get("type") or ""
        if not cls.startswith("{") or _is_class_node_type(cls):
            # a node on a LabVIEW CLASS names the class's own accessors - no list knows them
            continue
        if cls.startswith("{LV.") and cls[4:-1] not in _VOCAB_CLASSES \
                and cls not in _VOCAB_PROPS and cls not in _VOCAB_METHODS:
            findings.append(Finding("warning", "vi-server-class-unknown", e.uid, e.label(), e.path,
                                    f"{cls} is not one of LabVIEW's VI Server classes "
                                    f"(docs/vi-server-classes.tsv lists all 296)."))
            continue
        if e.name == "Property Node":
            known = _VOCAB_PROPS.get(cls)
            if not known:
                continue
            for entry in (e.el.get("fields") or "").split(","):
                if "+" not in entry:
                    continue
                name = unescape(entry.split("+", 1)[1])
                if not name or name in known or ("." in name and name.split(".", 1)[0] in known):
                    continue
                nested = _nested_spellings(cls, name)
                if nested:
                    findings.append(Finding(
                        "warning", "property-on-sub-object", e.uid, e.label(), e.path,
                        f'"{name}" is a property of a sub-object of {cls}; write '
                        + " or ".join(f'"{n}"' for n in nested)
                        + " (field and terminal). A plot's or cursor's field acts on the active "
                          "one: write Active Plot / Active Cursor first in the same node."))
                    continue
                full = sorted((k for k in known if k.lower().endswith(":" + name.lower())), key=len)
                if full:
                    # Several matches are several DIFFERENT properties (Version Number on
                    # {LV.Application}: Application:... and Operating System:...) - name them all.
                    names = " or ".join(f'"{k}"' for k in full)
                    findings.append(Finding(
                        "error", "property-name-unknown", e.uid, e.label(), e.path,
                        f'"{name}" on {cls} is not a property name; {names} '
                        f'{"is" if len(full) == 1 else "are"}. The short form was measured KILLING '
                        f"LabVIEW inside ConvertAIXMLToVI - write the full name."))
                    continue
                near = _nearest_name(name, known)
                findings.append(Finding(
                    "warning", "property-name-not-known", e.uid, e.label(), e.path,
                    f'"{name}" on {cls} is in neither the catalogue nor any AIXML known to work'
                    + (f'; nearest: "{near}"' if near else "")
                    + ". Verify it by exporting a VI that uses it."))
        else:
            target = e.el.get("target")
            known = _VOCAB_METHODS.get(cls)
            if not target or not known:
                continue
            name = unescape(target)
            if _fold_method(name) in known:
                continue
            near = _nearest_name(_fold_method(name), known)
            findings.append(Finding(
                "warning", "method-name-not-known", e.uid, e.label(), e.path,
                f'method "{name}" on {cls} is in neither the catalogue nor any AIXML known to work'
                + (f'; nearest: "{near}"' if near else "")
                + ". ValidateAIXML answers `Invalid method` for an invented one."))
    return findings


# the composer's CLASS_PROP_TYPE: an author's {Auto.lvclass}, library-qualified or not (#153)
_NAMED_CLASS_NODE_TYPE = re.compile(r"\{\s*((?:[^{}:]+\.lvlib:)*[^{}:]+\.lvclass)\s*\}", re.I)


def _class_node_name(cls: str):
    """"" for {UDClassInst}, the class for the named spelling {Auto.lvclass}, None otherwise."""
    if cls.replace(" ", "") == "{UDClassInst}":
        return ""
    m = _NAMED_CLASS_NODE_TYPE.fullmatch(unescape(cls).strip())
    return m.group(1) if m else None


def _is_class_node_type(cls: str) -> bool:
    return _class_node_name(cls) is not None


def check_class_property_node(elements: list[_El]) -> list[Finding]:
    """A Property Node on a LabVIEW CLASS (type="{UDClassInst}", NI's export spelling, or
    type="{Auto.lvclass}", which names the class) - AixmlCheck.CheckClassPropertyNode. The pylabview composer, the default backend, composes it
    for LabVIEW 2026 (upstream #154) and refuses it for an older LabVIEW. Each field IS one accessor
    call, so the route there is a Call of the accessor per field. A WARNING: grpc was never measured on it."""
    findings: list[Finding] = []
    for e in elements:
        if e.tag != "Node" or e.name != "Property Node":
            continue
        named = _class_node_name(e.el.get("type") or "")
        if named is None:
            continue
        owner = named or "<Class>.lvclass"
        calls = []
        for entry in (e.el.get("fields") or "").split(","):
            mode, plus, name = entry.partition("+")
            if plus and name.strip():
                calls.append("`%s:%s %s.vi`"
                             % (owner, "Write" if mode.strip() == "write" else "Read", unescape(name.strip())))
        findings.append(Finding(
            "warning", "class-property-node-not-composable", e.uid, e.label(), e.path,
            "A Property Node on a LabVIEW class (%s) is composed by the pylabview composer, "
            % unescape(e.el.get("type") or "").strip()
            + "the default backend, for LabVIEW 2026 only, and refused for an older LabVIEW. There, "
            "call the class's accessor instead, one Call per field"
            + (" (%s by NI's default naming)" % ", ".join(calls) if calls else "")
            + ", with the class wire and the error wire chained through them; lvai_describe_class "
            "lists the accessors the class really has."))
    return findings


def _load_primitive_terminals() -> dict[str, set[str]]:
    """Primitive name -> every terminal name the composer's tables know for it - the SAME
    tables aixml2vi.load_names reads: primitive-names.tsv / terminal-names.tsv (a checkout's
    experiments/pylabview, else the pylabview bundle's app folder beside the server) plus the
    supplements in scripts/aixml-pylabview. Absent tables give an empty map, which judges nothing."""
    here = os.path.dirname(os.path.abspath(__file__))
    tables = next((d for d in (os.path.join(here, os.pardir, "experiments", "pylabview"),
                               os.path.join(here, os.pardir, "pylabview", "app"))
                   if os.path.exists(os.path.join(d, "primitive-names.tsv"))), None)
    if tables is None:
        return {}

    def rows(path):
        try:
            with open(path, encoding="utf-8") as fh:
                for line in fh:
                    if line.strip() and not line.startswith("#"):
                        yield line.rstrip("\r\n").split("\t")
        except OSError:
            return

    import html
    rid_of: dict[str, tuple[str, int]] = {}
    for path in (os.path.join(tables, "primitive-names.tsv"),
                 os.path.join(here, "aixml-pylabview", "primitive-names-extra.tsv")):
        for r in rows(path):
            if len(r) < 2 or not r[0].isdigit():
                continue
            name = unescape(html.unescape(r[1]))
            seen = int(r[2]) if len(r) > 2 and r[2].isdigit() else 0
            if name not in rid_of or seen > rid_of[name][1]:
                rid_of[name] = (r[0], seen)
    by_rid: dict[str, set[str]] = {}
    for path in (os.path.join(tables, "terminal-names.tsv"),
                 os.path.join(here, "aixml-pylabview", "terminal-names-learned.tsv"),
                 os.path.join(here, "aixml-pylabview", "terminal-names-extra.tsv")):
        for r in rows(path):
            if len(r) >= 4 and r[0].isdigit():
                by_rid.setdefault(r[0], set()).add(unescape(html.unescape(r[3])))
    return {name: by_rid[rid] for name, (rid, _) in rid_of.items() if rid in by_rid}


_PRIM_TERMS = _load_primitive_terminals()


def _squash_term(name: str) -> str:
    return re.sub(r"[\s?.()]", "", name).lower()


def check_primitive_terminal_names(elements: list[_El]) -> list[Finding]:
    """A WIRED terminal of a primitive Node that is a near miss of a name the composer's tables
    know - `.not. x` for Not's `.not. x?` (field report, 2026-11-14: the lint passed it, the
    composer refused it, one round trip). Only the same name with `?`, `.`, brackets, spaces or
    case changed is reported, because the tables are harvested and incomplete. Measured over 1 500
    cached NI exports: that rule fires 0 times; an edit-distance rule (<= 2) fired 7 times, every
    one a REAL terminal the tables lack (TDMS Get Properties' `property names`, Swap Values' `x`).
    `?parmN` placeholders are the composer's own spelling and pass."""
    findings: list[Finding] = []
    if not _PRIM_TERMS:
        return findings
    for e in elements:
        if e.tag != "Node" or e.el.get("type") or e.name not in _PRIM_TERMS:
            continue
        known = _PRIM_TERMS[e.name]
        folded = {k.lower() for k in known}
        for attr in ("inputs", "outputs"):
            for term, net in parse_terminal_list(e.el.get(attr) or ""):
                if not net or term.lower() in folded or term.startswith("?parm"):
                    continue
                near = sorted(k for k in known if _squash_term(k) == _squash_term(term))
                if near:
                    findings.append(Finding(
                        "warning", "primitive-terminal-near-miss", e.uid, e.label(), e.path,
                        f'"{term}" is not a terminal of {e.name}; did you mean "{near[0]}"? '
                        f'Terminal names are literal (known: {", ".join(sorted(known))}). The '
                        f"pylabview composer refuses the node, NI's converter answers "
                        f"`Object terminal not found`."))
    return findings


def check_net_attributes(elements: list[_El]) -> list[Finding]:
    """A Control or Constant must carry `outputs`, an Indicator `inputs` - WIRED OR NOT.

    The same -2628 family as a missing `value`, one attribute over. Measured as one-element
    documents differing in nothing else (docs/cold-build-shakerrig.md section 2 for Control and
    Indicator, docs/cold-build-conveyorrig.md section 2 widening it to Constant):

        Control   no outputs   Error -2628, 0 bytes    Control  outputs=...  errorCode 0, 3792 bytes
        Indicator no inputs    Error -2628, 0 bytes
        Constant  no outputs   Error -2628, 0 bytes    Constant outputs=...  errorCode 0, 3584 bytes

    An UNWIRED terminal is the normal case - an interface declaration passes its class wire
    through and leaves the payload alone - and its spelling is the attribute present with an
    EMPTY net, `outputs="value:"`, measured on all three kinds in one document at 4216 bytes.
    That spelling is deliberately not flagged by check_terminal_lists, which counts empty
    ENTRIES and sees one non-empty entry here; the two rules were read together rather than
    assumed compatible.

    ValidateAIXML names this fault with a line and a column, which the missing-`value` case
    does not get - so the round trip is cheap. It is here because a real route converts WITHOUT
    validating: lvai_add_class_method does it on purpose, the validator being genuinely
    stricter for a class wire.
    """
    required = {"Control": "outputs", "Constant": "outputs", "Indicator": "inputs"}
    #: Every net the document mentions, by the uid it names, so an unwired terminal can be told
    #: apart from one whose net something already reads.
    by_uid: dict[str, set[str]] = {}
    for e in elements:
        for attr in ("inputs", "outputs"):
            raw = e.el.get(attr)
            if not raw:
                continue
            for entry in split_unescaped(raw, ","):
                _, _, net = entry.partition(":")
                if "." in net:
                    by_uid.setdefault(net.split(".", 1)[0], set()).add(net)

    findings: list[Finding] = []
    for e in elements:
        attr = required.get(e.tag)
        if attr is None or e.el.get(attr) is not None:
            continue
        nets = sorted(by_uid.get(e.uid or "", set()))
        if not nets:
            spelling = f'{attr}="value:"  (the attribute must be there, the net behind it need not)'
        elif len(nets) == 1:
            spelling = f'{attr}="value:{nets[0]}"  ({nets[0]} is already read elsewhere here)'
        else:
            spelling = f'{attr}="value:<one of {", ".join(nets)}>"'
        findings.append(
            Finding(
                "error",
                "terminal-no-net-attribute",
                e.uid,
                e.label(),
                e.path,
                f"{e.tag} has no `{attr}` attribute. ConvertAIXMLToVI refuses the WHOLE "
                f"document for this - Error -2628, nothing written - even when the terminal "
                f"is deliberately unwired. Write {spelling}.",
            )
        )
    return findings


def check_terminal_lists(elements: list[_El]) -> list[Finding]:
    """An inputs=/outputs= attribute must be absent rather than empty or ragged.

    Measured 2026-09-09: <Node _name="Current VI's Path" inputs="" .../> answers
    `Object terminal not found for input: : on Current VI's Path`, while the same node with
    the attribute simply left off answers errorCode 0.

    THE OTHER THREE SHAPES THE SPECIFICATION LISTED ARE ACCEPTED, and two of them were about
    to be shipped as false positives - `scripts/lvai_add_class_method.xml` and
    `scripts/lvlu_add_test_method.xml` both carry `outputs="reference out:,error out:,"` and
    both run. Probed one shape per file the same day:

        outputs="path:4200.path,"    trailing comma   errorCode 0
        outputs=",path:4200.path"    leading comma    errorCode 0
        outputs="path:4200.path,,"   doubled comma    Error 1, "Only 1 output object
                                                      terminals named ''; cannot connect :"
        outputs="path"               no colon at all  errorCode 0

    So a SINGLE empty entry is tolerated and only a second one is refused - which is why the
    rule below counts them instead of looking for a comma in the wrong place.
    """
    findings: list[Finding] = []
    for e in elements:
        for attr in ("inputs", "outputs"):
            raw = e.el.get(attr)
            if raw is None:
                continue
            if not raw.strip():
                findings.append(
                    Finding(
                        "error",
                        "terminal-list-empty",
                        e.uid,
                        e.label(),
                        e.path,
                        f'{attr}="" is not the same as leaving the attribute off. LabVIEW '
                        f'reads it as one nameless terminal and answers "Object terminal not '
                        f'found for input: :". Delete the attribute.',
                    )
                )
                continue
            blanks = [i for i, x in enumerate(split_unescaped(raw, ",")) if not x.strip()]
            if len(blanks) > 1:
                findings.append(
                    Finding(
                        "error",
                        "terminal-list-malformed",
                        e.uid,
                        e.label(),
                        e.path,
                        f'{attr}="{raw}" has {len(blanks)} empty entries (positions '
                        f"{', '.join(str(i + 1) for i in blanks)}) - a doubled comma. LabVIEW "
                        f"answers Error 1, \"Only 1 output object terminals named ''; cannot "
                        f'connect :". A single leading or trailing comma is tolerated; a '
                        f"second empty entry is not.",
                    )
                )
    return findings


#: Base type tokens, MEASURED 2026-09-09: one Constant of each in a single probe answered
#: errorCode 0 from the real ValidateAIXML. The set is an allowlist, so a base type LabVIEW
#: accepts but this list omits would be a false positive - add it rather than weakening the
#: check. Nothing outside this set appears as a base token anywhere in the shipped helpers.
BASE_TYPES = frozenset({
    "bool", "string", "path", "double", "single",
    "int8", "int16", "int32", "int64",
    "uint8", "uint16", "uint32", "uint64",
    "variant", "timestamp",
    # Seen only in LabVIEW's OWN exports, never authored: an unwired pane slot is
    # `void`, and a VI refnum carries its pane as `function{...}`.
    "void", "extended", "single", "complexsingle", "complexdouble", "complexextended",
    "picture", "dynamicdata", "doublewaveform", "digitalwaveform", "digitaltable",
    "set", "map", "fixed",
})

_IDENT_RE = re.compile(r"[A-Za-z][A-Za-z0-9_]*")


class _TypeParser:
    """Recursive descent over the type grammar of aixml-reference.md section 5.

    Enum label lists, ref kinds and {LV.Class} bodies are OPAQUE: their contents are names,
    not type tokens, and treating them as tokens is how a naive scan "finds" 30 unknown types
    in a corpus that works.
    """

    def __init__(self, text: str):
        self.s = text
        self.i = 0
        self.errors: list[str] = []
        #: Problems that cannot be errors because a NAME may contain a brace. Measured over
        #: 668 of LabVIEW's own exports: `Generalized Fourier Spectrum.vi` has a cluster field
        #: called `Power Spectrum FFT {X}` and `Continuous Serial Write and Read.vi` an ASCII
        #: enum whose labels include `{` and `}`. Only `}` is escaped, as D - `{` is written
        #: raw - so no brace counter can tell a name from a nesting level.
        self.soft: list[str] = []

    def parse(self) -> list[str]:
        self.term()
        if not self.errors and self.i < len(self.s):
            self.errors.append(f"unexpected trailing text {self.s[self.i:]!r}")
        return self.errors

    # -- helpers
    def _at(self, ch: str) -> bool:
        return self.i < len(self.s) and self.s[self.i] == ch

    def _brace_body(self, what: str) -> str | None:
        """Consume a {...} group and return its body, or record an imbalance."""
        if not self._at("{"):
            self.errors.append(f"expected '{{' after {what}")
            return None
        depth = 0
        start = self.i + 1
        while self.i < len(self.s):
            if self.s[self.i] == "{":
                depth += 1
            elif self.s[self.i] == "}":
                depth -= 1
                if depth == 0:
                    body = self.s[start : self.i]
                    self.i += 1
                    return body
            self.i += 1
        self.soft.append(f"unbalanced braces after {what}")
        self.i = len(self.s)  # the rest is unparseable; do not manufacture follow-on errors
        return None

    def _instance_suffix(self) -> None:
        """A trailing .Name after a term names the INSTANCE, not the type."""
        if self._at("."):
            self.i += 1
            while self.i < len(self.s) and self.s[self.i] not in ",}":
                self.i += 1

    # -- grammar
    def term(self) -> None:
        if self.i >= len(self.s):
            self.errors.append("empty type")
            return

        if self._at("{"):  # a bare class reference, {LV.Control}
            body = self._brace_body("'{'")
            if body is not None and not body.strip():
                self.errors.append("empty class reference {}")
            self._instance_suffix()
            return

        m = _IDENT_RE.match(self.s, self.i)
        if not m:
            self.errors.append(f"expected a type name at {self.s[self.i:][:20]!r}")
            self.i = len(self.s)
            return
        head = m.group(0)
        self.i = m.end()

        if head == "array":
            if self._at(".") and _IDENT_RE.match(self.s, self.i + 1) is None:
                j = self.i + 1  # array.N - the rank is an infix, not an instance name
                while j < len(self.s) and self.s[j].isdigit():
                    j += 1
                if j > self.i + 1:
                    self.i = j
            body = self._brace_body("'array'")
            if body is not None:
                self._sub(body, "array element")
        elif head == "cluster":
            body = self._brace_body("'cluster'")
            if body is not None:
                for field in split_top_level(body, ","):
                    if field.strip():
                        self._sub(field, "cluster field")
        elif head == "ref":
            kind = self._brace_body("'ref'")
            if kind is not None and self._at("{"):
                payload = self._brace_body("'ref' payload")
                if payload is not None and kind not in ("ActiveX", "DotNet", "DotNetCore"):
                    self._sub(payload, "ref payload")       # theirs are a type library's ids, an assembly's class
        elif head in ("tag", "function"):
            # tag{14} is an IO name; function{...} is an exported pane signature - both
            # carry numbers and nested type lists that are not ours to validate.
            self._brace_body(f"'{head}'")
        elif head in BASE_TYPES:
            if self._at("{"):
                self._brace_body(f"enum {head}")  # labels are opaque
        else:
            self.errors.append(
                f"unknown base type {head!r}"
                + (f" - did you mean {_nearest(head)!r}?" if _nearest(head) else "")
            )
            # do not try to parse further: everything after is suspect
            self.i = len(self.s)
            return

        self._instance_suffix()

    def _sub(self, text: str, what: str) -> None:
        inner = _TypeParser(text).parse()
        for e in inner:
            self.errors.append(f"in {what} {text!r}: {e}")


def _nearest(token: str) -> str | None:
    hit = difflib.get_close_matches(token, sorted(BASE_TYPES), n=1, cutoff=0.7)
    return hit[0] if hit else None


def check_type_grammar(elements: list[_El]) -> list[Finding]:
    """Parse every type= against the grammar, naming the SUBSTRING that is wrong.

    Measured 2026-09-09 against the real ValidateAIXML:
      cluster{int82.Record Index,string.Name}  ->  Error 53, "Unrecognized or unsupported
          attribute set in Constant with UID 4200" - the element, not the attribute, and
          nothing about where in the type string. Finding it cost a bisection probe.
      cluster{int32.Record Index,string.Name}  ->  errorCode 0. The control isolates the
          one token as the cause.
      array{array{double}}                     ->  Error 53, same shapeless message.
      array{string                             ->  Error 53.
    NOT flagged, because it was measured VALID: cluster{bool,int32}, a field with no .Name,
    answers errorCode 0. The specification this was built from called it an error.
    """
    findings: list[Finding] = []
    for e in elements:
        raw = e.el.get("type")
        if not raw:
            continue

        if "array{array{" in raw.replace(" ", ""):
            findings.append(
                Finding(
                    "error",
                    "array-nested",
                    e.uid,
                    e.label(),
                    e.path,
                    f'type="{raw}" nests one array inside another. A multidimensional array '
                    f"is written array.N{{...}} with the rank as an infix; the nested form is "
                    f"refused with an Error 53 that names only the element.",
                )
            )
            continue

        parser = _TypeParser(raw)
        hard = parser.parse()
        for problem in parser.soft:
            findings.append(
                Finding(
                    "warning", "type-braces", e.uid, e.label(), e.path,
                    f'type="{raw}" does not brace-balance: {problem}. A warning, not an error: '
                    f"a field name or enum label may contain a raw '{{' while '}}' is escaped "
                    f"as \7D, so this is unprovable from the text - but an authored type that "
                    f"really is unbalanced is refused with Error 53.",
                )
            )
        for problem in hard:
            findings.append(
                Finding(
                    "error",
                    "type-grammar",
                    e.uid,
                    e.label(),
                    e.path,
                    f'type="{raw}" does not parse: {problem}. LabVIEW answers Error 53, '
                    f'"Unrecognized or unsupported attribute set in {e.tag} with UID {e.uid}" '
                    f"- naming the element but neither the attribute nor the place in the "
                    f"string.",
                )
            )
    return findings


def check_types(elements: list[_El]) -> list[Finding]:
    """Enum defaults given as labels, and the nested multidimensional array form."""
    findings: list[Finding] = []
    for e in elements:
        type_ = e.el.get("type")
        if not type_:
            continue

        enum_match = _ENUM_TYPE_RE.match(type_)
        if enum_match:
            value = (e.el.get("value") or "").strip()
            if not value:
                continue
            items = [unescape(x) for x in split_unescaped(enum_match.group(1), ",")]
            if not _INT_RE.match(value):
                hint = ""
                if value in items:
                    hint = f' Its index is {items.index(value)}.'
                findings.append(
                    Finding(
                        "error",
                        "enum-label",
                        e.uid,
                        e.label(),
                        e.path,
                        f'value="{value}" is an enum LABEL, not an index. LabVIEW '
                        f"DISCARDS it and writes 0, with no message at validate, convert "
                        f"or run - so the VI silently runs the wrong case.{hint}",
                    )
                )
            elif items and int(value) >= len(items):
                findings.append(
                    Finding(
                        "warning",
                        "enum-out-of-range",
                        e.uid,
                        e.label(),
                        e.path,
                        f'value="{value}" is past the last of {len(items)} items. LabVIEW '
                        f"CLAMPS an enum to {len(items) - 1} and reports nothing. A warning "
                        f"rather than an error because a RING may legitimately hold a value "
                        f"outside its item list, and no Ring occurs in the 52 documents this "
                        f"was measured against - so whether the two share this spelling is "
                        f"unknown.",
                    )
                )
    return findings


# --------------------------------------------------------------------------
# Driver
# --------------------------------------------------------------------------


def check_indicator_values(elements: list[_El]) -> list[Finding]:
    """An <Indicator> with no `value` - which loses the WHOLE document at convert time.

    MEASURED 2026-09-14 on two interface-method documents in one cold build:
    ConvertAIXMLToVI answers `Error -2628, An error occurred while parsing the document`
    and writes NOTHING (viBytes 0). Adding `value` to each Indicator and changing nothing
    else converts clean, 6331 bytes. The file is well-formed XML with no BOM, so -2628
    there is about the SCHEMA, not about quoting - and both this linter and
    lvai_check_aixml answered clean, which is why it cost a whole diagnosis.

    SCOPED TO Indicator UNTIL 2026-09-15, AND THE SCOPE WAS WRONG. The failing documents
    happened to carry a `value` on every Control, so this said the Control case was untested
    and told readers to widen it only when someone probed it. Probed, with a control arm
    because a probe that detects nothing proves nothing - three one-element documents
    differing in nothing but the attribute:

        Control  no value   Error -2628, 0 bytes     Control value="0"  errorCode 0, 3968 bytes
        Constant no value   Error -2628, 0 bytes

    So all three element kinds that carry `value` require it. The narrow rule was letting two
    thirds of the fault through, and what was missing was not honesty about the measurement -
    that part was right - but the three-minute probe that would have settled it.

    Kept equal to AixmlCheck.CheckIndicatorValues on the C# side - CLAUDE.md's rule about two
    implementations of one rule applies here exactly as it does to the uid base. The REPAIR
    differs by kind on that side and there is none here, so nothing to mirror.
    """
    findings: list[Finding] = []
    for e in elements:
        if e.tag not in ("Indicator", "Control", "Constant") or e.el.get("value") is not None:
            continue
        findings.append(
            Finding(
                "error",
                "indicator-no-value",
                e.uid,
                e.label(),
                e.path,
                f"this {e.tag} has no `value` attribute. ConvertAIXMLToVI refuses the WHOLE "
                "document for it - Error -2628, 'An error occurred while parsing the document' - "
                "and writes nothing. That message is about the schema, not about your quoting: "
                "the file parses as XML. Give every Control, Indicator and Constant a value "
                "literal for its type - "
                'an empty one for string and path, "0" for a number, "false" for a bool, '
                '"[]" for an array, and a cluster takes the literals of its own fields.',
            )
        )
    return findings


COMMENT_CLIP_LENGTH = 120  # kept equal to AixmlCheck.CommentClipLength


def check_comment_length(elements: list[_El]) -> list[Finding]:
    """A diagram comment longer than the longest one measured rendering whole, 120 characters.

    The composer sizes the box from the text and the layout wraps it (2026-12-31); the limit was 45
    while NI's converter placed the labels. Counted with every \\XX escape as one character. Kept equal to
    AixmlCheck.CheckCommentLength on the C# side.
    """
    findings: list[Finding] = []
    for e in elements:
        if e.tag != "FreeLabel":
            continue
        comment = e.el.get("comment") or ""
        length = len(re.sub(r"\\[0-9A-Fa-f]{2}", "x", comment))
        if length <= COMMENT_CLIP_LENGTH:
            continue
        findings.append(
            Finding(
                "warning",
                "comment-may-be-clipped",
                e.uid,
                e.label(),
                e.path,
                f"this diagram comment is {length} characters. Up to {COMMENT_CLIP_LENGTH} are measured "
                "rendering whole; a longer one takes the room of the code. Put the long explanation "
                "in the VI description.",
            )
        )
    return findings


def _timestamp_literal(value: str) -> bool:
    """True for what the composer reads as a timestamp literal: LabVIEW seconds since 1904, or
    ISO 8601 (a trailing Z allowed) - as ComValues.Timestamp on the C# side."""
    text = value.replace("\\2C", ",").replace("\\3A", ":").strip()
    try:
        float(text)
        return True
    except ValueError:
        pass
    try:
        import datetime
        datetime.datetime.fromisoformat(text[:-1] + "+00:00" if text.endswith("Z") else text)
        return True
    except ValueError:
        return False


def check_timestamp_values(elements: list[_El]) -> list[Finding]:
    """A `timestamp` carrying a `value` that is no timestamp literal.

    SINCE 2026-11-29 the composer WRITES a timestamp literal - ISO 8601 or LabVIEW seconds since
    1904 - read back exactly by LabVIEW. NI's converter (removed 2026-12-21) discarded every
    value, measured 2026-09-15, and a generated round-trip test then compared empty with empty
    and PASSED; this check warned on every value until then. A value the composer cannot read
    is refused by name. Kept equal to AixmlCheck.CheckTimestampValues on the C# side.
    """
    findings: list[Finding] = []
    for e in elements:
        if e.tag not in ("Control", "Indicator", "Constant"):
            continue
        if not (e.el.get("type") or "").strip().startswith("timestamp"):
            continue
        value = e.el.get("value") or ""
        if not value or _timestamp_literal(value):
            continue
        findings.append(
            Finding(
                "warning",
                "timestamp-value-discarded",
                e.uid,
                e.label(),
                e.path,
                f'this timestamp carries value="{value}", which is no timestamp literal: the '
                "composer refuses it. Write ISO 8601 (2026-11-29T12:34:56.789Z) or LabVIEW "
                "seconds since 1904 (3847000000.5).",
            )
        )
    return findings


def check_quoted_strings(elements: list[_El]) -> list[Finding]:
    """A SCALAR string whose whole value stands in double quotes: they become part of the text.

    Only an array item is quoted. Kept equal to AixmlCheck.CheckQuotedStrings on the C# side.
    """
    findings: list[Finding] = []
    for e in elements:
        if e.tag not in ("Control", "Indicator", "Constant"):
            continue
        if (e.el.get("type") or "").strip() != "string":
            continue
        value = e.el.get("value") or ""
        if len(value) < 2 or value[0] != '"' or value.find('"', 1) != len(value) - 1:
            continue
        findings.append(
            Finding(
                "warning",
                "string-value-quoted",
                e.uid,
                e.label(),
                e.path,
                f"this scalar string's value stands in quotes, and the quotes are part of the text: "
                f'[{value}]. Only an ARRAY item is quoted. Write value="{value[1:-1]}" unless the '
                "text is to hold the quotes.",
            )
        )
    return findings


#: visible= / disabled= / captionVisible= on a Control or Indicator - the pylabview composer's
#: extension (measured 2026-12-01, docs/aixml-reference.md "Visible and disabled", "Caption"); kept
#: equal to FrontPanelState.Values on the C# side and aixml2vi.FP_VISIBLE / FP_DISABLED /
#: CAPTION_VISIBLE. caption= itself is free text.
FRONT_PANEL_STATE_VALUES = {"visible": ("true", "false"), "disabled": ("false", "true", "grayed"),
                            "captionVisible": ("true", "false")}


#: format= on a Control or Indicator - a numeric's display format string (measured 2026-12-01,
#: docs/aixml-reference.md "Display format"); kept equal to FrontPanelState.FormatTypes /
#: FormatConversion on the C# side and aixml2vi.FORMAT_INT_TYPES / FORMAT_FLOAT_TYPES /
#: FORMAT_CONVERSION. A floating-point type may carry a unit (double{m}); an integer with braces is
#: an enum.
FORMAT_TYPES = ("int8", "int16", "int32", "int64", "uint8", "uint16", "uint32", "uint64",
                "single", "double", "extended")
FORMAT_CONVERSION = re.compile(r"%(?:<|[-+#0 ^_]*\d*(?:[._]\d+)?[fegdxobup])", re.IGNORECASE)


def format_problem(fmt: str) -> str | None:
    """Why an (unescaped) format string is refused; None when the composer takes it."""
    if fmt == "":
        return 'format="" - a display format needs a conversion such as %.2f; omit format= for the default'
    if not FORMAT_CONVERSION.search(fmt):
        return (f'format="{fmt}" has no numeric conversion - it needs % plus one of f e g d x o b u p '
                "(%.2f, %#.3g, %x, %.2p ...) or a time format %<...>")
    return None


def takes_format(type_: str | None) -> bool:
    t = (type_ or "").strip()
    bare = t.split("{", 1)[0]
    if bare not in FORMAT_TYPES:
        return False
    return "{" not in t or bare in ("single", "double", "extended")


#: look= on a Control or Indicator - the palette object of a Boolean or ring (issue #186,
#: 2026-12-08): name -> (class, style id). Kept equal to aixml2vi.CONTROL_LOOKS and
#: ControlLooks.Names on the C# side.
CONTROL_LOOKS = {
    "Push Button": ("stdBool", 21001), "Rocker": ("stdBool", 21002), "Vert Rocker": ("stdBool", 21740),
    "Round LED (modern)": ("stdBool", 21012), "Square LED (modern)": ("stdBool", 21013),
    "Horizontal Toggle Switch (modern)": ("stdBool", 21700),
    "Vertical Toggle Switch (modern)": ("stdBool", 21005), "Slide Switch": ("stdBool", 21011),
    "Vertical Slide Switch (modern)": ("stdBool", 21741), "OK Button (modern)": ("stdBool", 21738),
    "Cancel Button (modern)": ("stdBool", 21739), "Stop Button": ("stdBool", 21230),
    "Text Ring (modern)": ("stdRing", 21601), "Menu Ring (modern)": ("stdRing", 21600),
    "Round Button": ("stdBool", 3100), "Square Button": ("stdBool", 3101),
    "Flat Round Button": ("stdBool", 3102), "Flat Square Button": ("stdBool", 3103),
    "Round Light": ("stdBool", 3104), "Square Light": ("stdBool", 3105),
    "Round Radio Button": ("stdBool", 3106), "Square Radio Button": ("stdBool", 3107),
    "Horizontal Switch": ("stdBool", 3108), "Vertical Switch": ("stdBool", 3109),
    "Horizontal Toggle Switch (classic)": ("stdBool", 3110),
    "Vertical Toggle Switch (classic)": ("stdBool", 3111), "Round Push Button (profile)": ("stdBool", 3112),
    "Square Push Button (profile)": ("stdBool", 3113), "Horizontal Slide Switch": ("stdBool", 3114),
    "Vertical Slide Switch (classic)": ("stdBool", 3115), "LED Button": ("stdBool", 3116),
    "Checkbox (classic)": ("stdBool", 3117), "Round Push Button": ("stdBool", 3118),
    "Square Push Button": ("stdBool", 3119), "Round LED (classic)": ("stdBool", 3120),
    "Square LED (classic)": ("stdBool", 3121), "Labeled Round Button": ("stdBool", 3122),
    "Labeled Square Button": ("stdBool", 3123), "Labeled Rectangular Button": ("stdBool", 3124),
    "Labeled Oblong Button": ("stdBool", 3125), "Round Stop Button": ("stdBool", 3127),
    "Rectangular Stop Button": ("stdBool", 3128), "OK Button (system)": ("stdBool", 3130),
    "Cancel Button (system)": ("stdBool", 3131), "Checkbox (system)": ("stdBool", 3132),
    "Radio Button (system)": ("stdBool", 3133), "Platform Flat Square Button": ("stdBool", 3134),
    "Text Button": ("stdBool", 21015), "CheckBox (modern)": ("stdBool", 21924),
    "Text Ring (classic)": ("stdRing", 3014), "Menu Ring (classic)": ("stdRing", 3018),
 "Recessed Menu Ring": ("stdRing", 3019),
    "Text Ring (system)": ("stdRing", 3060), "Pulldown Menu Ring": ("stdRing", 3061),
    "Simple Vertical Slide": ("stdSlide", 3002), "Simple Horizontal Slide": ("stdSlide", 3003),
    "Vertical Slide": ("stdSlide", 3004), "Knob (classic)": ("stdKnob", 3005),
    "Vertical Pointer Slide (classic)": ("stdSlide", 3007),
    "Vertical Fill Slide (classic)": ("stdSlide", 3009), "Horizontal Slide (classic)": ("stdSlide", 3010),
    "Horizontal Pointer Slide (classic)": ("stdSlide", 3011),
    "Horizontal Fill Slide (classic)": ("stdSlide", 3012), "Tank (classic)": ("stdSlide", 3020),
    "Thermometer (classic)": ("stdSlide", 3021), "Meter (classic)": ("stdKnob", 3030),
    "Gauge (classic)": ("stdKnob", 3040), "Dial (classic)": ("stdKnob", 3050),
    "Atmospheric Tank (classic)": ("stdSlide", 3070), "Horizontal Tank": ("stdSlide", 3071),
    "Open Tank (shaded classic)": ("stdSlide", 3074), "Pressure Tank (flat)": ("stdSlide", 3075),
    "Knob (modern)": ("stdKnob", 21000), "Tank (modern)": ("stdSlide", 21006),
    "Thermometer (modern)": ("stdSlide", 21007), "Meter (modern)": ("stdKnob", 21008),
    "Gauge (modern)": ("stdKnob", 21009), "Vertical Fill Slide (modern)": ("stdSlide", 21014),
    "Vertical Pointer Slide (modern)": ("stdSlide", 21017),
    "Horizontal Fill Slide (modern)": ("stdSlide", 21100),
    "Horizontal Pointer Slide (modern)": ("stdSlide", 21101),
    "Horizontal Progress Bar (modern)": ("stdSlide", 21102),
    "Vertical Progress Bar (modern)": ("stdSlide", 21104), "Horizontal Graduated Bar": ("stdSlide", 21106),
    "Vertical Graduated Bar": ("stdSlide", 21107), "Dial (modern)": ("stdKnob", 21732),
    "Atmospheric Tank (modern)": ("stdSlide", 21751), "Open Tank (flat classic)": ("stdSlide", 21752),
    "Pressure Tank (shaded)": ("stdSlide", 21753), "Vertical Pointer Slide (system)": ("stdSlide", 21901),
    "Horizontal Pointer Slide (system)": ("stdSlide", 21902), "Vertical Slide (system)": ("stdSlide", 21903),
    "Horizontal Slide (system)": ("stdSlide", 21904), "Vertical Progress Bar (system)": ("stdSlide", 21909),
    "Horizontal Progress Bar (system)": ("stdSlide", 21910),
    "Horizontal Scrollbar": ("scrollbar", 21110), "Vertical Scrollbar": ("scrollbar", 21111),
}


def resolve_look(value: str | None) -> str | None:
    """The look a value names - full name or without `(modern)`, case ignored - or None."""
    if not value or not value.strip():
        return None
    k = value.strip().lower()
    return next((n for n in CONTROL_LOOKS if k in (n.lower(), n.lower().replace(" (modern)", ""))), None)


VISIBLE_ITEMS = ("Digital Display", "Display Style", "Graph Palette", "Horizontal Scrollbar", "Index Display", "Plot Legend",
                 "Radix", "Scale", "Vertical Scrollbar", "X Scale", "X Scrollbar", "Y Scale")


def _number(text: str) -> float:
    try:
        return float(text)
    except ValueError:
        return float("nan")


def _limits_problem(el) -> str | None:
    if not re.match(r"(u?int(8|16|32|64)|single|double)(\{|$)", (el.get("type") or "").strip()):
        return "it is for an integer, single or double"
    given = [x.strip() for x in el.get("limits").split(",")]
    if len(given) in (2, 3) and all(not x or _number(x) == _number(x) for x in given):
        return None
    return "write least,greatest or least,greatest,increment; an empty place is the type's own"


def _scale_problem(el) -> str | None:
    look = resolve_look(unescape(el.get("look") or ""))
    if look is not None and CONTROL_LOOKS[look][0] not in ("stdSlide", "stdKnob"):
        return "it is for a number with the look= of a slide, tank, progress bar, knob or meter"
    given = [x.strip() for x in el.get("scale").split(",")]
    log = given[-1].lower() == "log"
    v = [_number(x) for x in (given[:-1] if log else given)]
    if len(v) in (2, 4) and all(abs(x) < float("inf") for x in v) and v[0] != v[1] and all(x > 0 for x in v[2:]) \
            and not (log and min(v[:2]) <= 0):
        return None
    return "write least,greatest or least,greatest,marks,small marks, `log` behind them for a logarithmic scale above 0"


def check_look(elements: list[_El]) -> list[Finding]:
    """look= the composer refuses: unknown, a Boolean's look on another type, a ring's look on no
    ring; on a Constant ignored (a warning). Kept equal to AixmlCheck.CheckLook."""
    findings: list[Finding] = []
    for e in elements:
        if e.tag not in ("Control", "Indicator", "Constant") or e.el.get("look") is None:
            continue
        raw = e.el.get("look")
        if e.tag == "Constant":
            findings.append(Finding(
                "warning", "look-on-constant", e.uid, e.label(), e.path,
                f'look="{raw}" on a Constant: the composer builds a look on a front-panel Control or '
                "Indicator only and ignores it here. Remove it."))
            continue
        look = resolve_look(unescape(raw))
        if look is None:
            findings.append(Finding(
                "error", "look-unknown", e.uid, e.label(), e.path,
                f'look="{raw}" is not a look the composer knows - it refuses the whole document. '
                "Known looks: " + ", ".join(sorted(CONTROL_LOOKS)) + ". Omit look= for the default."))
            continue
        cls = CONTROL_LOOKS[look][0]
        t = (e.el.get("type") or "").strip()
        if cls == "stdBool" and t != "bool":
            findings.append(Finding(
                "error", "look-wrong-type", e.uid, e.label(), e.path,
                f'look="{look}" is a Boolean look, on type {t} - the composer refuses the whole document.'))
        elif cls in ("stdSlide", "stdKnob", "scrollbar") and not re.fullmatch(r"u?int(8|16|32|64)|single|double|extended", t.split("{")[0]):
            findings.append(Finding(
                "error", "look-wrong-type", e.uid, e.label(), e.path,
                f'look="{look}" is the look of a number, on type {t} - the composer refuses the whole document.'))
        elif cls == "stdRing" and e.el.get("style") != "Ring" and (e.el.get("items") is None or "{" in t):
            findings.append(Finding(
                "error", "look-wrong-type", e.uid, e.label(), e.path,
                f'look="{look}" is a ring look and needs style="Ring" with items= - the composer '
                "refuses the whole document."))
    return findings


def check_front_panel_state(elements: list[_El]) -> list[Finding]:
    """An unknown `visible=` / `disabled=` / `captionVisible=` value on a Control or Indicator - the
    composer refuses the whole document for it - an empty `caption=` or a `captionVisible=` without
    one (refused too), and any of them on a Constant, where the composer ignores it.
    Kept equal to AixmlCheck.CheckFrontPanelState."""
    findings: list[Finding] = []
    for e in elements:
        # nodeLabel= (aixml2vi.take_node_labels): the name a node shows
        name = e.el.get("nodeLabel")
        if name is not None and (not name and e.el.get("link") is None or e.tag not in ("Call", "Node", "Structure")):
            findings.append(Finding(
                "error", "node-label-invalid", e.uid, e.label(), e.path,
                f'nodeLabel="{name}": the name a Call, Node or Structure SHOWS on the diagram; omit it for none '
                "(empty only on a node with link=, whose own name is then hidden). "
                "The composer refuses the whole document."))
        if e.tag not in ("Control", "Indicator", "Constant"):
            continue
        for attr, allowed in FRONT_PANEL_STATE_VALUES.items():
            value = e.el.get(attr)
            if value is None:
                continue
            if e.tag == "Constant":
                findings.append(Finding(
                    "warning", "front-panel-state-on-constant", e.uid, e.label(), e.path,
                    f'{attr}="{value}" on a Constant: a diagram constant has no front-panel state, '
                    "and the composer ignores it. Remove it."))
            elif value not in allowed:
                findings.append(Finding(
                    "error", "front-panel-state-unknown", e.uid, e.label(), e.path,
                    f'{attr}="{value}" is not one of ' + ", ".join(f'"{a}"' for a in allowed)
                    + " - the composer refuses the whole document. "
                    + ('captionVisible="false" keeps the caption hidden; omit it for a shown caption.'
                       if attr == "captionVisible" else
                       'disabled="true" is Disabled, disabled="grayed" Disabled and Grayed Out, '
                       'visible="false" hidden; omit either for the default (visible, enabled).')))
        # caption= is free TEXT (aixml2vi.caption_wanted): none on a Constant, never empty, and
        # captionVisible= only beside it - kept equal to AixmlCheck.CheckFrontPanelState
        caption = e.el.get("caption")
        if e.tag == "Constant":
            if caption is not None:
                findings.append(Finding(
                    "warning", "front-panel-state-on-constant", e.uid, e.label(), e.path,
                    f'caption="{caption}" on a Constant: a diagram constant has no caption, and the '
                    "composer ignores it. Remove it."))
            if e.el.get("tipStrip") is not None:
                findings.append(Finding(
                    "warning", "front-panel-state-on-constant", e.uid, e.label(), e.path,
                    f'tipStrip="{e.el.get("tipStrip")}" on a Constant: a diagram constant has no tip strip, '
                    "and the composer ignores it. Remove it."))
            if e.el.get("format") is not None:
                findings.append(Finding(
                    "warning", "front-panel-state-on-constant", e.uid, e.label(), e.path,
                    f'format="{e.el.get("format")}" on a Constant: the composer writes a display format on a '
                    "front-panel Control or Indicator only and ignores it here. Remove it."))
            # labelVisible= (aixml2vi.label_shown, 2026-12-15) - kept equal to AixmlCheck.CheckConstantLabel
            shown = e.el.get("labelVisible")
            if shown is not None and shown not in ("true", "false"):
                findings.append(Finding(
                    "error", "label-visible-unknown", e.uid, e.label(), e.path,
                    f'labelVisible="{shown}" is not "true" or "false" - the composer refuses the whole '
                    'document. labelVisible="true" keeps the label shown; omit it for the default (hidden).'))
            if e.el.get("label") is not None:
                findings.append(Finding(
                    "warning", "label-on-constant", e.uid, e.label(), e.path,
                    f'label="{e.el.get("label")}" on a Constant is no attribute of a Constant: the composer '
                    'ignores it. The label\'s TEXT is _name; labelVisible="true" keeps it shown.'))
            continue
        # buttonText= (aixml2vi.set_button_text) - kept equal to AixmlCheck.CheckFrontPanelState
        button = e.el.get("buttonText")
        if button is not None and (e.el.get("type") != "bool" or button.count(",") not in (0, 1, 3)):
            findings.append(Finding(
                "error", "button-text-invalid", e.uid, e.label(), e.path,
                f'buttonText="{button}": the text on a BOOLEAN - one, two (off,on) or four, a comma inside a text '
                "as \\2C. The composer refuses the whole document."))
        # show= / hide= (panel_objects.VISIBLE_ITEMS), limits=, scale= - kept equal to FrontPanelState
        for way in ("show", "hide"):
            strange = [i for i in (x.strip() for x in (e.el.get(way) or "").split(","))
                       if i and re.sub(r"^(Digital Display) \d+$", r"\1", i) not in VISIBLE_ITEMS]
            if strange:
                findings.append(Finding(
                    "error", "visible-item-unknown", e.uid, e.label(), e.path,
                    f'{way}="{",".join(strange)}" is none of the visible items - the composer refuses the whole document. '
                    f'Known: {", ".join(VISIBLE_ITEMS)}.'))
        for key, wrong in (("limits", _limits_problem), ("scale", _scale_problem)):
            why = wrong(e.el) if e.el.get(key) is not None else None
            if why:
                findings.append(Finding(
                    "error", key + "-invalid", e.uid, e.label(), e.path,
                    f'{key}="{e.el.get(key)}": {why}. The composer refuses the whole document.'))
        shown = e.el.get("labelVisible")
        if shown is not None and shown not in ("true", "false"):
            findings.append(Finding(
                "error", "label-visible-unknown", e.uid, e.label(), e.path,
                f'labelVisible="{shown}" is not "true" or "false" - the composer refuses the whole document. '
                'labelVisible="false" hides the label; omit it for the default (shown).'))
        # format= (aixml2vi.format_wanted): a conversion in it, and a numeric type - kept equal to
        # AixmlCheck.CheckDisplayFormat
        fmt = e.el.get("format")
        if fmt is not None:
            problem = format_problem(unescape(fmt))
            if problem:
                findings.append(Finding(
                    "error", "format-invalid", e.uid, e.label(), e.path,
                    problem + " - the composer refuses the whole document."))
            elif not takes_format(e.el.get("type")):
                findings.append(Finding(
                    "error", "format-not-numeric", e.uid, e.label(), e.path,
                    f'format= on type "{e.el.get("type")}" - a display format is written on a numeric '
                    "control only (int8 ... uint64, single, double, extended, a floating-point number "
                    "with a unit); enums, complex and fixed-point are not measured. The composer refuses "
                    "the whole document. Remove it."))
        if caption == "":
            findings.append(Finding(
                "error", "caption-empty", e.uid, e.label(), e.path,
                'caption="" - the composer refuses the whole document. A caption needs text; omit '
                "caption= for none (the label is shown)."))
        elif caption is None and e.el.get("captionVisible") is not None:
            findings.append(Finding(
                "error", "caption-visible-without-caption", e.uid, e.label(), e.path,
                'captionVisible= without caption= - the composer refuses the whole document. '
                'caption="text" is a shown caption (label hidden); add captionVisible="false" for a '
                "hidden caption with its own text."))
    return findings


# The front panel window trailer, `<?lvmcp window ...?>` after </VI> (aixml2vi.WINDOW_KEYS):
# left/top/width/height are VI Server's Panel Bounds (the content area a user sees), scrollBars
# true|false, behavior one of WINDOW_BEHAVIORS. The composer REFUSES any other key or value - kept
# equal to AixmlCheck.CheckWindowTrailer (measured 2026-12-01, docs/aixml-reference.md "Panel window").
WINDOW_TRAILER_KEYS = ("left", "top", "width", "height", "scrollBars", "behavior")
WINDOW_BEHAVIORS = ("default", "floating", "floating/auto-hide", "modal")
WINDOW_MAX_SIZE = 16384
WINDOW_MAX_POS = 16384


def check_window_trailer(text: str) -> list[Finding]:
    """An unknown key or a value the composer cannot write in the window trailer."""
    findings: list[Finding] = []
    end = text.rfind("</VI>")
    if end < 0:
        return findings
    squash = lambda s: re.sub("[^a-z]", "", s.lower())  # noqa: E731
    for m in re.finditer(r'<\?lvmcp\s+window\s+([^?]*)\?>', text[end:]):
        for key, value in re.findall(r'(\w+)="([^"]*)"', m.group(1)):
            problem = None
            if key not in WINDOW_TRAILER_KEYS:
                findings.append(Finding(
                    "error", "window-trailer-unknown-key", None, key, "<?lvmcp window?>",
                    f"`{key}` in <?lvmcp window?> is not a window setting the composer writes, and it "
                    "refuses the whole document. Known: " + ", ".join(WINDOW_TRAILER_KEYS)
                    + " - left/top/width/height are VI Server's Panel Bounds (the content area, without "
                    "the window frame)."))
                continue
            if key in ("left", "top", "width", "height"):
                if not re.fullmatch(r"-?\d+", value):
                    problem = "is not an integer (pixels)"
                elif key in ("width", "height") and not 1 <= int(value) <= WINDOW_MAX_SIZE:
                    problem = f"must be 1..{WINDOW_MAX_SIZE} px - the panel's visible content area"
                elif key in ("left", "top") and abs(int(value)) > WINDOW_MAX_POS:
                    problem = f"lies beyond +-{WINDOW_MAX_POS} px"
            elif key == "scrollBars" and value not in ("true", "false"):
                problem = 'is not "true" or "false"'
            elif key == "behavior" and squash(value) not in {squash(b) for b in WINDOW_BEHAVIORS}:
                problem = "is not one of " + ", ".join(WINDOW_BEHAVIORS)
            if problem:
                findings.append(Finding(
                    "error", "window-trailer-value-invalid", None, key, "<?lvmcp window?>",
                    f'{key}="{value}" in <?lvmcp window?> {problem}; the composer refuses the document.'))
    return findings


BLOCKING_NODES = {
    "Dequeue Element", "Preview Queue Element", "Wait on Notification",
    "Wait on Notification from Multiple", "Wait for Occurrence",
}


def check_control_read_before_wait(elements: list[_El]) -> list[Finding]:
    """A front-panel Control placed directly in a loop whose iteration WAITS.

    A control terminal has no inputs, so it is read when the iteration STARTS, in parallel
    with the Dequeue Element / notifier / occurrence / Event Structure that then blocks - the
    handler gets the value from BEFORE the event. Found 2026-09-26 in the seventh ATM build:
    the consumer read `User Input` beside its dequeue, so Enter verified the previous input,
    with every unit test, validation, execState and a runForMs snapshot green.

    Kept equal to AixmlCheck.CheckControlReadBeforeWait on the C# side. A control inside a
    Case frame is not flagged: its read waits for the selector.
    """
    findings: list[Finding] = []
    for e in elements:
        if e.tag != "Control":
            continue
        loop = e.lexical_parent
        while loop is not None and loop.tag != "Structure":
            loop = loop.lexical_parent
        if loop is None or loop.el.get("_name") not in ("While Loop", "For Loop"):
            continue
        blocker = None
        for d in loop.el.iter():
            if (d.tag == "Node" and d.get("_name") in BLOCKING_NODES) or (
                d.tag == "Structure" and d.get("_name") == "Event Structure"
            ):
                blocker = d.get("_name")
                break
        if blocker is None:
            continue
        findings.append(
            Finding(
                "warning",
                "control-read-before-wait",
                e.uid,
                e.label(),
                e.path,
                f"this control sits directly in a {loop.el.get('_name')} that waits on {blocker}. "
                "A control terminal is read when the iteration STARTS, before the wait returns, "
                "so the handler gets the value from before the event. Read it where the event is "
                "(in the producer's event frame, sent with the command), or through a property "
                "node chained after the wait by its error wire. Harmless for a setting POLLED once "
                "per iteration, such as a stop button or a delay - 5 of 739 NI examples do that "
                "on purpose; wrong for data a command acts on.",
            )
        )
    return findings


def check_web_browser_reference(elements: list[_El]) -> list[Finding]:
    """A {LV.WebBrowser} Property or Invoke Node BOUND to a front-panel control.

    Bound through `link=`, or through a `VI Server Reference` node on its `reference` input.
    AIXML has no Web Browser control - NI's own export writes one as type="string" - so the
    document makes a string and binds the node to it. MEASURED 2026-10-02 for both spellings:
    ValidateAIXML answers `Invalid method`, ConvertAIXMLToVI writes an eBad VI with the node
    retyped to {LV.String}. A {LV.WebBrowser} node fed by a refnum control is fine.

    Kept equal to AixmlCheck.CheckWebBrowserReference on the C# side.
    """
    references = set()
    for e in elements:
        if e.tag == "Node" and e.el.get("_name") == "VI Server Reference":
            for part in (e.el.get("outputs") or "").split(","):
                net = part[part.rfind(":") + 1:]
                if net:
                    references.add(net)
    findings: list[Finding] = []
    for e in elements:
        if e.tag != "Node" or e.el.get("type") != "{LV.WebBrowser}":
            continue
        link = e.el.get("link") or ""
        feed = next((p[len("reference:"):] for p in (e.el.get("inputs") or "").split(",")
                     if p.startswith("reference:")), "")
        bound = f'link="{link}"' if link else ("a VI Server Reference" if feed and feed in references else None)
        if bound is None:
            continue
        findings.append(
            Finding(
                "warning",
                "web-browser-reference-not-authorable",
                e.uid,
                e.label(),
                e.path,
                f"this {{LV.WebBrowser}} node is bound to a front-panel control through {bound}, and "
                "AIXML cannot create a Web Browser control - it writes one as a string, so the node "
                "is bound to a string: ValidateAIXML answers `Invalid method` and ConvertAIXMLToVI "
                "writes an eBad VI. Author a refnum stand-in control of type ref{LV.WebBrowser} "
                "instead, graft into a panel that holds the real control, then run "
                "lvai_bind_control_references.",
            )
        )
    return findings


def _dqmh_call(el) -> tuple[str, str, bool] | None:
    """A Call into a library, `Lib.lvlib\\3AVI.vi`, split; None for any other target."""
    target = re.sub(r"\\3[Aa]", ":", el.get("target") or "")
    at = target.lower().find(".lvlib:")
    if at < 0:
        return None
    library, vi = target[: at + len(".lvlib")], target[at + len(".lvlib:"):]
    return library, vi, vi.lower() == "stop module.vi"


def _nets_of(value: str | None) -> list[str]:
    out = []
    for entry in (value or "").split(","):
        colon = entry.rfind(":")
        if colon >= 0 and entry[colon + 1:].strip():
            out.append(entry[colon + 1:].strip())
    return out


def check_stop_module_not_last(elements: list[_El]) -> list[Finding]:
    """A call into a DQMH module's library that is not wired BEFORE that library's Stop
    Module.vi on the same diagram.

    No wire orders the two, so Stop Module runs in parallel and the module may stop before it
    answers. Session-7 report M7, 2026-11-03: every Request and Wait for Reply of a headless
    caller timed out (403686 after the module's 5 s), Delacor's untouched template included,
    because Stop Module took its error in from Synchronize Module Events. Measured on LabVIEW
    2026: 403686 after 5.4 s wired that way, the reply in 1.2 s with Stop Module after the
    request. Each structure on the diagram is one node; a call in another diagram is not judged.

    Kept equal to AixmlCheck.CheckStopModuleNotLast on the C# side.
    """
    findings: list[Finding] = []
    for stop in elements:
        if stop.tag != "Call" or stop.lexical_parent is None:
            continue
        parsed = _dqmh_call(stop.el)
        if parsed is None or not parsed[2]:
            continue
        diagram = stop.lexical_parent

        def on(e, diagram=diagram):
            x = e
            while x.lexical_parent is not None and x.lexical_parent is not diagram:
                x = x.lexical_parent
            return x if x.lexical_parent is diagram else None

        under = [(e, on(e)) for e in elements if e is not diagram]
        under = [(e, rep) for e, rep in under if rep is not None]
        producer = {}
        for e, rep in under:
            for net in _nets_of(e.el.get("outputs")):
                producer[net] = rep
        nxt: dict[int, list] = collections.defaultdict(list)
        for e, rep in under:
            for net in _nets_of(e.el.get("inputs")):
                src = producer.get(net)
                if src is not None and src is not rep:
                    nxt[id(src)].append(rep)

        def reaches(a, b, nxt=nxt) -> bool:
            seen, todo = {id(a)}, [a]
            while todo:
                for y in nxt.get(id(todo.pop()), ()):
                    if y is b:
                        return True
                    if id(y) not in seen:
                        seen.add(id(y))
                        todo.append(y)
            return False

        for call, rep in under:
            if call.tag != "Call" or call is stop:
                continue
            other = _dqmh_call(call.el)
            if other is None or other[2] or other[0].lower() != parsed[0].lower() or reaches(rep, stop):
                continue
            after = reaches(stop, rep)
            findings.append(
                Finding(
                    "warning",
                    "stop-module-not-last",
                    call.uid,
                    call.label(),
                    call.path,
                    f"{other[1]} of {other[0]} is not wired before its Stop Module.vi (uid {stop.uid}): "
                    + ("it runs AFTER the module was stopped. " if after else
                       "no wire orders the two, so they run in parallel and the module may stop "
                       "before it answers - a Request and Wait for Reply then times out (403686) "
                       "after the module's timeout. ")
                    + "Wire Stop Module's error in from the last call's error out.",
                )
            )
    return findings


def lint_file(path: str, new_vi: bool = False) -> list[Finding]:
    try:
        root = ET.parse(path).getroot()
    except ET.ParseError as exc:
        return [Finding("error", "not-well-formed", None, "", "", f"{path} is not well-formed XML: {exc}")]

    elements = _walk(root)

    # An empty <VI/> is not a clean document, it is an unexamined one - and answering "clean"
    # for it is the same false bill of health this tool exists to prevent elsewhere.
    # Measured 2026-09-09 on one of NI's own shipped controls, so anyone can repeat it:
    # ConvertVIToAIXML on `vi.lib\silver_ctls\IO\DAQmx Task Name NI_Silver.ctl` returns 58
    # bytes, `<VI _name="DAQmx Task Name NI_Silver.ctl" description=""/>`, with
    # errorCode 0 - no cluster, no field, no name. NI lists .ctl as unsupported for authoring
    # and reading one is equally empty. It is not only controls: 4 of 668 cached exports are
    # empty too, all of them Tools-menu VIs (DQMH's Add New DQMH Module.vi and friends).
    if len(elements) <= 1:
        return [
            Finding(
                "warning",
                "empty-document",
                None,
                root.get("_name") or root.tag,
                root.tag,
                "this document has no diagram content, so NOTHING below was checked - a clean "
                "result here means nothing. A .ctl exports to AIXML as an empty <VI/> with "
                "errorCode 0, and so does a Tools-menu VI. Read a .ctl with pylv_extract or "
                "lvai_describe_ctl, which carry the whole heap; AIXML cannot express one.",
            )
        ]

    findings: list[Finding] = []
    findings += check_parents(elements)
    produced, consumed = collect_nets(elements)
    findings += check_nets(produced, consumed)
    findings += check_uids(elements)
    findings += check_terminal_flags(elements, new_vi)
    if new_vi:
        findings += check_required_input(elements)
    findings += check_indicator_values(elements)
    findings += check_timestamp_values(elements)
    findings += check_quoted_strings(elements)
    findings += check_front_panel_state(elements)
    findings += check_look(elements)
    try:
        with open(path, encoding="utf-8", errors="replace") as f:
            findings += check_window_trailer(f.read())
    except OSError:
        pass
    findings += check_comment_length(elements)
    findings += check_control_read_before_wait(elements)
    findings += check_web_browser_reference(elements)
    findings += check_stop_module_not_last(elements)
    findings += check_value_escapes(elements)
    findings += check_case_tunnels(elements)
    findings += check_tunnel_ids(elements)
    findings += check_raw_colons(elements)
    findings += check_type_grammar(elements)
    findings += check_property_nodes(elements)
    findings += check_vi_server_names(elements)
    findings += check_class_property_node(elements)
    findings += check_primitive_terminal_names(elements)
    findings += check_terminal_lists(elements)
    findings += check_net_attributes(elements)
    findings += check_types(elements)
    findings.sort(key=lambda f: (SEVERITY_ORDER[f.severity], f.code, f.uid or ""))
    return findings


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(
        description="Lint AIXML documents offline, before any LabVIEW or MCP call."
    )
    ap.add_argument("files", nargs="+", help="AIXML .xml files to check")
    ap.add_argument("--json", action="store_true", dest="as_json", help="machine-readable output")
    ap.add_argument(
        "--min-severity",
        choices=("error", "warning", "info"),
        default="warning",
        help="hide findings below this severity. Default WARNING, so the info-level "
        "uid-low is off unless asked for: it fires 392 times on the shipped helpers, and "
        "acting on it is what one session measured as harmful - renumbering 12 uids to "
        "silence it introduced a type typo that cost a bisection probe to find. Pass "
        "--min-severity info to see it.",
    )
    ap.add_argument(
        "--new-vi",
        action="store_true",
        dest="new_vi",
        help="the documents are VIs generated COMPLETELY NEW: `error in` must be required, or "
        "without one another input (the user's rule of 2026-10-31). Leave it off for the AIXML of "
        "a VI that already exists - its flags stay as they are - and for the shipped helpers.",
    )
    args = ap.parse_args(argv)

    floor = SEVERITY_ORDER[args.min_severity]
    results = {
        path: [f for f in lint_file(path, args.new_vi) if SEVERITY_ORDER[f.severity] <= floor]
        for path in args.files
    }
    errors = sum(1 for fs in results.values() for f in fs if f.severity == "error")

    if args.as_json:
        payload = {
            "ok": errors == 0,
            "errors": errors,
            "files": [
                {"file": path, "findings": [f.as_dict() for f in fs]}
                for path, fs in results.items()
            ],
        }
        print(json.dumps(payload, indent=2))
        return 1 if errors else 0

    total = collections.Counter()
    for path, findings in results.items():
        counts = collections.Counter(f.severity for f in findings)
        total.update(counts)
        summary = ", ".join(f"{n} {sev}" for sev, n in sorted(counts.items())) or "clean"
        print(f"\n{path}  [{summary}]")
        for f in findings:
            uid = f"uid={f.uid}" if f.uid else "uid=-"
            print(f"  {f.severity.upper():7} {f.code:24} {uid:12} {f.element}")
            print(f"          {f.message}")
            print(f"          at {f.path}")

    print(
        f"\n{len(results)} file(s): "
        f"{total['error']} error(s), {total['warning']} warning(s), {total['info']} info"
    )
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main())
