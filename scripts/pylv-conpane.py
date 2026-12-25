"""Read and REPAIR a VI's connector pane in a pylabview-extracted bundle - no LabVIEW.

WHY THIS EXISTS. `lvai_connector_pane` states the rule and measures a VI, but the only way it
offers to act on the answer is "write these conIdx values into the AIXML and regenerate". That
is not always available: a VI reached through the pylabview route is being edited precisely
because regenerating it is not an option, and regenerating a subVI also re-links every caller.
So the rule could be checked but not applied. This applies it.

THE FINDING THAT MADE IT SMALL. A pane has TWO independent halves, and the repository only ever
thought about one of them:

  * WHICH TERMINAL sits at which `conIdx`  - the assignment, in the front-panel heap's
    `conPane/cons` array and mirrored in the pane's own Function type descriptor.
  * WHICH PATTERN the `conIdx` numbers refer to - `<conId>`, a single number, plus the two-byte
    `Pattern` code on that same Function type descriptor.

`WriteWaveformsToCSV.vi` was generated with an assignment cloned terminal-for-terminal from a
style-compliant NI VI, and `lvai_connector_pane` still reported five violations - because the
generator had stamped it `conId` 4833 (the station's `DefaultConPane`) while the assignment it
carried was a 4815 one. Nothing was wrong with the assignment. Changing 4833 -> 4815 and
touching no terminal turned "5 violations" into "Nothing to change", measured 2026-08-24.

That is the whole repair this script performs, and it leaves every `conIdx` untouched, so **no
caller has to change**.

MOVING TERMINALS (--move) WORKS when all three places a slot lives are rewritten: the
wrapper's `conNum`, conPane `cons`, and BOTH pane copies in VCTP (CONP's and CPC2's), the
outputs' in-place partner bits following their inputs. MEASURED 2026-12-02
(experiments/pane-move): A moved 11 -> 7 on 4815 gave LabVIEW's own save of the same VI with A on
7 - front-panel heap byte for byte, and after LabVIEW's resave the whole file but signature and
GUID; two moves LabVIEW never made (three terminals at once, a swap across slot 0) loaded,
ran, and survived LabVIEW's resave unchanged. The earlier `--reindex`/`--follow` (killed
LabVIEW twice on 2026-08-24) never rewrote `conNum`. A CALLER binds a subVI's terminals by slot:
one built before the move still wires the old slots and is BROKEN ("the sink is void"), so every
caller has to be rewired - this script does not follow callers.

usage:
  pylv-conpane.py <bundle|main.xml> --show
  pylv-conpane.py <bundle|main.xml> --pattern <conId>      change pattern, keep every conIdx
  pylv-conpane.py <bundle|main.xml> --connection=<required|recommended|optional>=<label> [...]
                                                           change a terminal's connection in place
  pylv-conpane.py <bundle|main.xml> --move=<conIdx>=<label> [...]
                                                           move terminals on the same pattern

--connection, MEASURED on LabVIEW 2026, 2026-12-01 (experiments/pane-measure/). A pane terminal's
Required / Recommended / Optional is held in THREE places, which agree in every file LabVIEW saved -
2638 pane terminals in 477 NI VIs (vi.lib Utility, AdvancedString, Analysis and the Design Patterns
examples): 2157 recommended, 365 required, 116 optional, all three places identical:
  1. the control's fPDCO wrapper `objFlags` on the front-panel heap: 0x80 required, 0x200
     recommended, neither optional (other bits kept: 0x10000 on the pane, 0x1 indicator, 0x1000
     dynamic dispatch, ...);
  2. the slot `Flags` of the Function TypeDesc CONP names (CONP -> consolidated TypeID -> VCTP
     TopLevel -> FlatTypeID): 0x1000 required, 0x0800 recommended (other bits kept: 0x0100 output,
     0x0200, 0x0400, ...);
  3. the same slot of the Function TypeDesc CPC2 names - a DIFFERENT flat type in 2636 of 2638.
LabVIEW READS ONLY THE WRAPPER: a caller wiring only A went broken ("required input 'B' is not
wired") with B required in all three places AND with only the wrapper changed, stayed executable
with only the two slot words changed, and an output made required broke it with "required output
'X' is not wired". LabVIEW's own save makes the slot words follow the wrapper. The caller's copy of
the callee's flags plays no part. All three are written anyway, so the file reads as LabVIEW saves
it. BDPW's password salt uses the CPC2 type's terminal COUNTS, not flags - but a password-protected
VI is refused all the same. Only on an explicit request: an existing VI keeps its flags otherwise.

`--show` is read-only. `--pattern` rewrites the bundle in place; run `pylv_rebuild` afterwards,
and remember that `pylv_rebuild` reporting `ok` verifies nothing - measure the result with
`lvai_connector_pane` once LabVIEW has loaded it.

HOW FAR EACH MODE IS VERIFIED, 2026-08-24:

  --show     PROVEN on two panes. It returns `lvai_connector_pane`'s findings and its corrected
             assignment, terminal for terminal, on a failing pane and on a clean one.
  --pattern  PROVEN end to end, twice. 4833 -> 4815 on `WriteWaveformsToCSV.vi`, rebuilt, loaded
             by LabVIEW, measured "Nothing to change" - and the VI then ran and wrote its CSV.
"""

import argparse
import html
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
GEOMETRY_TSV = os.path.join(HERE, "..", "docs", "connector-pane-patterns.tsv")
PATTERN_TSV = os.path.join(HERE, "..", "docs", "connector-pane-typecodes.tsv")

IS_OUTPUT = 0x0100          # the only bit in a pane terminal's Flags that names its direction
REQUIRED = 0x1000
RECOMMENDED = 0x0800


# --------------------------------------------------------------------------- tables

def load_geometry():
    """conId -> {conIdx: (left, top, right, bottom)}, from the harvested pane table.

    The geometry is the authority, never the pattern id: a pane can be rotated, and a written-down
    map of "which conIdx is where" has been wrong three times in this repository.
    """
    if not os.path.exists(GEOMETRY_TSV):
        raise SystemExit(
            "cannot find %s.\n"
            "This table is DATA, not documentation - it is read at run time and there is no "
            "fallback, because a guessed slot map is what put two inputs on the output edge in the "
            "first place. It must sit at <this script>\\..\\docs, which is where both the repository "
            "and the plugin staging tree put it." % GEOMETRY_TSV)

    out = {}
    with open(GEOMETRY_TSV, encoding="utf-8") as f:
        for line in f:
            if line.startswith("#") or not line.strip():
                continue
            cols = line.rstrip("\n").split("\t")
            # the table carries a bare column-name row, not commented out
            if len(cols) < 9 or not cols[0].isdigit() or cols[8] in ("", "-"):
                continue
            slots = {}
            for field in cols[8].split(";"):
                idx, rect = field.split(":", 1)
                slots[int(idx)] = tuple(int(v) for v in rect.split(","))
            out[int(cols[0])] = slots
    return out


def load_pattern_codes():
    """conId -> the two-byte `Pattern` code that the pane's Function TypeDesc carries.

    Upright codes, ((conId - 4800) << 3); the low three bits are the pane's orientation, kept
    in step with conPane `permutation` (docs/connector-pane-typecodes.tsv). The table's rows are
    the patterns whose geometry is measured; a conId missing from it is refused.
    """
    out = {}
    if not os.path.exists(PATTERN_TSV):
        return out
    with open(PATTERN_TSV, encoding="utf-8") as f:
        for line in f:
            if line.startswith("#") or not line.strip():
                continue
            cols = line.rstrip("\n").split("\t")
            if len(cols) < 2:
                continue
            out[int(cols[0])] = int(cols[1], 0)
    return out


# --------------------------------------------------------------------------- bundle

class Bundle:
    """The two files a connector pane is spread across, held as TEXT.

    Deliberately not an XML tree. pylabview's XML round trip is byte-exact only if it writes the
    file itself; editing through a parser reflows attributes and line endings, and the LF endings
    matter (see CLAUDE.md). Every edit here is an anchored substring replacement.
    """

    def __init__(self, path):
        if os.path.isdir(path):
            mains = [n for n in os.listdir(path)
                     if n.endswith(".xml") and not re.search(r"_(BDHb|FPHb)\.xml$", n)]
            if len(mains) != 1:
                raise SystemExit("cannot tell which is the main XML in %s: %s" % (path, mains))
            self.main_path = os.path.join(path, mains[0])
        else:
            self.main_path = path
        self.stem = os.path.splitext(os.path.basename(self.main_path))[0]
        self.dir = os.path.dirname(os.path.abspath(self.main_path))
        self.fp_path = os.path.join(self.dir, self.stem + "_FPHb.xml")
        self.bd_path = os.path.join(self.dir, self.stem + "_BDHb.xml")
        self.main = read(self.main_path)
        self.fp = read(self.fp_path) if os.path.exists(self.fp_path) else None
        self.bd = read(self.bd_path) if os.path.exists(self.bd_path) else None

    def save(self):
        write(self.main_path, self.main)
        if self.fp is not None:
            write(self.fp_path, self.fp)
        if self.bd is not None:
            write(self.bd_path, self.bd)


def read(path):
    with open(path, encoding="utf-8", newline="") as f:
        return f.read()


def write(path, text):
    # newline="" keeps the LF endings pylabview wrote. Text mode would turn them into CRLF on
    # Windows and every line of a 20 000-line heap would then differ, hiding the one that changed.
    with open(path, "w", encoding="utf-8", newline="") as f:
        f.write(text)


# --------------------------------------------------------------------------- reading the pane

CONS_RE = re.compile(
    r'(?P<head><cons elements="(?P<count>\d+)">)(?P<body>.*?)(?P<tail></cons>)', re.S)
CONS_ELEM_RE = re.compile(
    r'<SL__arrayElement class="ConpaneConnection"(?: index="(?P<index>\d+)")?>\s*'
    r'<ConnectionDCO uid="(?P<uid>\d+)" />\s*</SL__arrayElement>', re.S)


def read_conpane(fp_text):
    """(conId, {conIdx: dcoUid}, slotCount) out of the front-panel heap.

    The array is SPARSE in pylabview's rendering: an element carries `index=` only when it jumps,
    otherwise it continues from the previous one. An unlisted index is an unconnected slot.
    """
    con_id = int(re.search(r"<conId>(\d+)</conId>", fp_text).group(1))
    block = CONS_RE.search(fp_text)
    if not block:
        raise SystemExit("no <cons> array in the front-panel heap")
    cursor, cons = 0, {}
    for m in CONS_ELEM_RE.finditer(block.group("body")):
        if m.group("index") is not None:
            cursor = int(m.group("index"))
        cons[cursor] = int(m.group("uid"))
        cursor += 1
    return con_id, cons, int(block.group("count"))


def read_ddo_order(fp_text):
    """The panel's `ddoList`, which is the order the controls were CREATED.

    That matters because NI's style guide places terminals in the author's order, and the pane
    itself cannot supply it - reading the slots top to bottom re-sorts a wrong pane by its own
    wrongness. Checked against the AIXML this VI was generated from: the ten `ddoList` uids come
    out in exactly the order the ten `Control`/`Indicator` elements were written.
    """
    block = re.search(r'<ddoList elements="\d+">(.*?)</ddoList>', fp_text, re.S)
    if not block:
        return []
    return [int(m) for m in re.findall(r'<SL__arrayElement uid="(\d+)" />', block.group(1))]


def shown(text):
    """A heap label as LabVIEW shows it: pylabview hands the CP1252 bytes over as MacRoman characters,
    so `Heizl\u00fcfter` came out as `Heizl\u00b8fter` and was not found by its name (2026-12-25)."""
    try:
        return text.encode("mac_roman").decode("cp1252")
    except UnicodeError:
        return text


def read_dco_names(fp_text):
    """fPDCO uid -> the terminal's label.

    The label wanted is the one on the DCO's OWN parts list. A cluster carries its fields' labels
    further down, so the search stops at the first `partID` 16 after the fPDCO opens.
    """
    names = {}
    for m in re.finditer(r'<SL__arrayElement class="fPDCO" uid="(\d+)">', fp_text):
        uid = int(m.group(1))
        window = fp_text[m.end():m.end() + 4000]
        label = re.search(r"<partID>16</partID>.*?<text>\"(.*?)\"</text>", window, re.S)
        names[uid] = shown(label.group(1)) if label else "?"
    return names


FUNC_OPEN_RE = re.compile(
    r'<TypeDesc Type="Function"[^>]*Pattern="(?P<pattern>0x[0-9A-Fa-f]+)"[^>]*>')
# A slot is either self-closing or carries content of its own - an output tied to an input (a
# class out to its class in) holds `<ThrallSources>` naming that input's conIdx. Matching only the
# self-closing form, and ending the Function at the FIRST `</TypeDesc>`, counted 3 slots of 12 on
# a class-typed pane and refused it as "pane disagrees with itself" (2026-10-13).
CHILD_RE = re.compile(
    r'\s*<TypeDesc TypeID="(?P<tid>\d+)" Flags="(?P<flags>0x[0-9A-Fa-f]+)"'
    r'(?: />|>(?P<inner>(?:(?!</?TypeDesc[\s>]).)*?)</TypeDesc>)', re.S)
FUNC_CLOSE_RE = re.compile(r'\s*</TypeDesc>')


def find_pane_type(main_text):
    """The VI's own pane Function TypeDesc: (start, end, pattern, [(typeId, flags), ...]).

    Reached the way LabVIEW reaches it - CONP names a consolidated TypeID, VCTP's TopLevel maps
    that to a FlatTypeID, and the flat entry is the function type whose children ARE the slots, in
    conIdx order. Guessing "the Function type with the most children" would pick a subVI's pane
    just as often.
    """
    conp = re.search(r"<CONP>.*?<TypeDesc TypeID=\"(\d+)\"", main_text, re.S)
    if not conp:
        raise SystemExit("no CONP block - this VI has no connector pane type")
    top = re.search(r'<TypeDesc Index="%s" FlatTypeID="(\d+)" />' % conp.group(1), main_text)
    if not top:
        raise SystemExit("CONP names consolidated type %s, which VCTP's TopLevel does not list"
                         % conp.group(1))
    return locate_flat_function(main_text, int(top.group(1)))


def locate_flat_function(main_text, flat_id):
    marker = re.search(r"<!-- FlatTypeID %d:[^>]*-->" % flat_id, main_text)
    if not marker:
        raise SystemExit("VCTP has no FlatTypeID %d" % flat_id)
    func = FUNC_OPEN_RE.search(main_text, marker.end())
    if not func or func.start() > marker.end() + 200:
        raise SystemExit("FlatTypeID %d is not a Function type" % flat_id)
    children, pos = [], func.end()
    while True:
        child = CHILD_RE.match(main_text, pos)
        if not child:
            break
        children.append((int(child.group("tid")), int(child.group("flags"), 0),
                         child.group("inner")))
        pos = child.end()
    close = FUNC_CLOSE_RE.match(main_text, pos)
    if not close:
        raise SystemExit("FlatTypeID %d: unexpected content after slot %d of its Function type"
                         % (flat_id, len(children)))
    return func.start(), close.end(), int(func.group("pattern"), 0), children


def void_type_id(main_text):
    m = re.search(r'<!-- FlatTypeID (\d+): [^>]*-->\s*<TypeDesc Type="Void"', main_text)
    if not m:
        raise SystemExit("no Void type in VCTP - cannot describe an empty pane slot")
    return int(m.group(1))


class Pane:
    def __init__(self, bundle):
        self.bundle = bundle
        self.con_id, self.cons, self.slot_count = read_conpane(bundle.fp)
        self.names = read_dco_names(bundle.fp)
        self.ddo_order = read_ddo_order(bundle.fp)
        self.start, self.end, self.pattern, self.children = find_pane_type(bundle.main)
        if len(self.children) != self.slot_count:
            raise SystemExit("pane disagrees with itself: %d heap slots, %d type slots"
                             % (self.slot_count, len(self.children)))

    def terminals(self):
        """[(conIdx, name, isOutput, typeId, flags)] for the ASSIGNED slots, in AUTHOR order.

        Author order is `ddoList` order; a control that is somehow not in it falls to the back by
        conIdx, so a hand-edited heap still produces an answer rather than an exception.
        """
        rank = {uid: n for n, uid in enumerate(self.ddo_order)}
        out = []
        for idx in sorted(self.cons, key=lambda i: (rank.get(self.cons[i], 10_000), i)):
            tid, flags, _ = self.children[idx]
            out.append((idx, self.names.get(self.cons[idx], "?"),
                        bool(flags & IS_OUTPUT), tid, flags))
        return out


# --------------------------------------------------------------------------- the style guide

def edges(slots, indices):
    """Left edge, right edge and middles for a pattern, each top to bottom.

    Same classification as `ConnectorPane.cs`: a slot touching x=0 is on the input edge, one
    touching the pane's width is on the output edge, and a slot touching both (the single-column
    patterns) belongs to neither - the guide has nowhere to land there.
    """
    width = max(slots[i][2] for i in indices)
    left, right, middle = [], [], []
    for i in indices:
        l, t, r, _ = slots[i]
        if l == 0 and r >= width:
            middle.append((t, l, i))
        elif l == 0:
            left.append((t, i))
        elif r >= width:
            right.append((t, i))
        else:
            middle.append((t, l, i))
    return ([i for _, i in sorted(left)],
            [i for _, i in sorted(right)],
            [i for _, _, i in sorted(middle)])


def is_error_in(name):
    return "error in" in name.lower()


def is_error_out(name):
    return "error out" in name.lower()


def suggest(slots, terminals):
    """name -> conIdx, as NI's style guide asks for on exactly this pattern.

    Mirrors `ConnectorPane.Suggest`: inputs down the left edge, outputs down the right, the error
    terminals reserved into the bottom corners FIRST so a VI with as many inputs as edge slots
    cannot push `error in` off the pane, and the overflow into the middle columns.
    """
    left, right, middle = edges(slots, sorted(slots))
    # `terminals` already arrives in author order - do not re-sort it by the pane, or a wrong pane
    # gets tidied into a different wrong order.
    inputs = [t for t in terminals if not t[2] and not is_error_in(t[1])]
    outputs = [t for t in terminals if t[2] and not is_error_out(t[1])]
    err_in = next((t for t in terminals if not t[2] and is_error_in(t[1])), None)
    err_out = next((t for t in terminals if t[2] and is_error_out(t[1])), None)

    left, right = list(left), list(right)
    in_slot = out_slot = None
    if err_in is not None and left:
        in_slot = left.pop()
    if err_out is not None and right:
        out_slot = right.pop()

    spare = list(middle)
    assignment = {}

    def place(items, edge):
        for n, t in enumerate(items):
            if n < len(edge):
                assignment[t[1]] = edge[n]
            elif spare:
                assignment[t[1]] = spare.pop(0)
            # else: more terminals than slots - left unassigned, and reported as such.

    place(inputs, left)
    place(outputs, right)
    if in_slot is not None:
        assignment[err_in[1]] = in_slot
    if out_slot is not None:
        assignment[err_out[1]] = out_slot
    return assignment


def review(slots, terminals, assignment):
    """Everything wrong with the pane, in the same cases and the same order as `ConnectorPane.cs`.

    The middle-column case is the one that is easy to get subtly wrong, and did: a terminal in a
    middle column is only a WARNING when its own edge still has a FREE slot. Warning whenever the
    suggestion differs from where it sits instead turns "the four secondary inputs are in the
    middle columns in a different order than the guide would have chosen" into four findings on a
    pane NI itself would call correct. Measured against the C# tool on two panes.
    """
    findings = []
    left, right, middle = edges(slots, sorted(slots))
    occupied = {idx for idx, *_ in terminals}
    err_in_slot = left[-1] if left else None
    err_out_slot = right[-1] if right else None

    seen = {}
    for idx, name, *_ in terminals:
        seen.setdefault(idx, []).append(name)
    for idx, names in seen.items():
        if len(names) > 1:
            findings.append(("violation", " + ".join(names), idx,
                             "%d terminals share conIdx %d; a slot holds one terminal"
                             % (len(names), idx), None))

    for idx, name, is_out, _, _ in terminals:
        want = assignment.get(name)
        if idx not in slots:
            findings.append(("violation", name, idx,
                             "conIdx %d is not a slot on this pattern" % idx, want))
        elif not is_out and idx in right:
            findings.append(("violation", name, idx,
                             "an INPUT sitting on the output edge", want))
        elif is_out and idx in left:
            findings.append(("violation", name, idx,
                             "an OUTPUT sitting on the input edge", want))
        elif not is_out and is_error_in(name) and err_in_slot is not None and idx != err_in_slot:
            findings.append(("violation", name, idx,
                             "`error in` is not in the bottom-left corner, which is conIdx %d"
                             % err_in_slot, err_in_slot))
        elif is_out and is_error_out(name) and err_out_slot is not None and idx != err_out_slot:
            findings.append(("violation", name, idx,
                             "`error out` is not in the bottom-right corner, which is conIdx %d"
                             % err_out_slot, err_out_slot))
        elif idx in middle:
            own = right if is_out else left
            if any(s not in occupied for s in own):
                findings.append(("warning", name, idx,
                                 "in a middle column while its own edge still has a free slot",
                                 want))

    return sorted(findings, key=lambda f: 0 if f[0] == "violation" else 1)


# --------------------------------------------------------------------------- writing

def render_cons(cons, slot_count):
    lines = ['<cons elements="%d">' % slot_count]
    cursor = 0
    for idx in sorted(cons):
        attr = "" if idx == cursor else ' index="%d"' % idx
        lines.append('        <SL__arrayElement class="ConpaneConnection"%s>' % attr)
        lines.append('          <ConnectionDCO uid="%d" />' % cons[idx])
        lines.append("          </SL__arrayElement>")
        cursor = idx + 1
    lines.append("        </cons>")
    return "\n      ".join([lines[0]]) + "\n" + "\n".join(lines[1:])


def write_pane(bundle, pane, cons, children, con_id, pattern_code):
    block = CONS_RE.search(bundle.fp)
    body = render_cons(cons, len(children))
    bundle.fp = bundle.fp[:block.start()] + body + bundle.fp[block.end():]
    bundle.fp = re.sub(r"<conId>\d+</conId>", "<conId>%d</conId>" % con_id, bundle.fp, count=1)
    if pattern_code & 7 == 0:
        # the orientation is stored twice - the code's low bits and conPane `permutation`, absent
        # when 0 - and the two must agree; an upright code drops a turned pane's permutation
        bundle.fp = re.sub(r"\n[ \t]*<permutation>[0-9A-Fa-f]*</permutation>", "", bundle.fp, count=1)

    old = bundle.main[pane.start:pane.end]
    head = old.split("\n", 1)[0]
    head = re.sub(r'Pattern="0x[0-9A-Fa-f]+"', 'Pattern="0x%X"' % pattern_code, head)
    rendered = [head]
    for tid, flags, inner in children:
        if inner is None:
            rendered.append('        <TypeDesc TypeID="%d" Flags="0x%04X" />' % (tid, flags))
        else:
            # Kept verbatim: a slot's own content (ThrallSources) names conIdx values, and the
            # assignment is the identity, so it stays true.
            rendered.append('        <TypeDesc TypeID="%d" Flags="0x%04X">%s</TypeDesc>'
                            % (tid, flags, inner))
    rendered.append("        </TypeDesc>")
    bundle.main = bundle.main[:pane.start] + "\n".join(rendered) + bundle.main[pane.end:]

    # the pane's SECOND copy, the Function CPC2 names (a different flat type in almost every
    # file LabVIEW saves): same pattern code, same slot count, its own slot words kept. Until
    # 2026-12-02 only CONP's copy was rewritten, and a pattern change left CPC2 on the old code.
    if "<CPC2>" in bundle.main:
        conp, cpc2 = pane_flat_id(bundle.main, "CONP"), pane_flat_id(bundle.main, "CPC2")
        if cpc2 != conp:
            old2 = locate_flat_function(bundle.main, cpc2)[3]
            void = void_type_id(bundle.main)
            new2 = [(void, 0x0000, None)] * len(children)
            for idx in cons:
                if idx < len(old2):
                    new2[idx] = old2[idx]
            bundle.main = render_function(bundle.main, cpc2, new2, pattern_code)


# --------------------------------------------------------------------------- reporting

def show(pane, slots):
    terms = pane.terminals()
    assignment = suggest(slots, terms)
    findings = review(slots, terms, assignment)

    print("%s - connector pane pattern %d, %d slots, %d assigned."
          % (pane.bundle.stem, pane.con_id, pane.slot_count, len(terms)))
    left, right, middle = edges(slots, sorted(slots))
    print("  input edge  (top to bottom): %s" % ", ".join(str(i) for i in left))
    print("  output edge (top to bottom): %s" % ", ".join(str(i) for i in right))
    print("  middle columns:              %s" % (", ".join(str(i) for i in middle) or "-"))
    print()
    for idx, name, is_out, _, flags in terms:
        where = "left" if idx in left else "right" if idx in right else "middle"
        need = "required" if flags & REQUIRED else \
               "recommended" if flags & RECOMMENDED else "optional"
        print("  conIdx %-3d %-8s %-11s %-9s %s"
              % (idx, "output" if is_out else "input", where, need, name))
    print()
    if not findings:
        print("VERDICT: the pane follows NI's style guide. Nothing to change.")
        return assignment, findings
    print("VERDICT: %d finding(s)." % len(findings))
    for severity, name, idx, problem, want in findings:
        fix = "move it to conIdx %s" % want if want is not None else "no free slot for it"
        print("  [%s] %s (conIdx %d): %s - %s" % (severity, name, idx, problem, fix))
    print()
    print("CORRECTED ASSIGNMENT")
    for idx, name, _, _, _ in terms:
        want = assignment.get(name)
        mark = "" if want == idx else "   (was %d)" % idx
        print("  conIdx %-3s %s%s" % (want if want is not None else "-", name, mark))
    return assignment, findings


# --------------------------------------------------------------------------- main

# --------------------------------------------------------------------------- connection

# wrapper objFlags (front-panel heap) and slot Flags (both Function types), per connection
WRAPPER_BITS = {"required": 0x80, "recommended": 0x200, "optional": 0}
WRAPPER_MASK = 0x80 | 0x200
SLOT_BITS = {"required": REQUIRED, "recommended": RECOMMENDED, "optional": 0}
SLOT_MASK = REQUIRED | RECOMMENDED
WRAPPER_DYNAMIC = 0x1000    # a dynamic dispatch terminal: its connection is fixed by dispatch


def wrapper_word(value):
    return "required" if value & 0x80 else "recommended" if value & 0x200 else "optional"


def slot_word(value):
    return "required" if value & REQUIRED else "recommended" if value & RECOMMENDED else "optional"


def password_state(main_text):
    """None when the block diagram carries no password, else what the BDPW block says.

    pylabview writes `Text=` when it recognised the password (an empty one is `Text=""`) and
    `Hash=` when it did not."""
    m = re.search(r"<BDPW>.*?<Password([^>]*)/>", main_text, re.S)
    if not m:
        return None
    attrs = m.group(1)
    if re.search(r'\sText=""', attrs):
        return None
    return "a password is set (%s)" % attrs.strip()


def pane_flat_id(main_text, block):
    """The flat type id of the Function TypeDesc that CONP or CPC2 names."""
    m = re.search(r"<%s>.*?<TypeDesc TypeID=\"(\d+)\"" % block, main_text, re.S)
    if not m:
        raise SystemExit("no %s block - this VI has no connector pane type" % block)
    top = re.search(r'<TypeDesc Index="%s" FlatTypeID="(\d+)" />' % m.group(1), main_text)
    if not top:
        raise SystemExit("%s names consolidated type %s, which VCTP's TopLevel does not list"
                         % (block, m.group(1)))
    return int(top.group(1))


def slot_span(main_text, flat_id, idx):
    """(start, end, flags) of slot idx's Flags value in flat Function type flat_id."""
    start, _, _, children = locate_flat_function(main_text, flat_id)
    if idx >= len(children):
        raise SystemExit("FlatTypeID %d has %d slots; conIdx %d is not one of them"
                         % (flat_id, len(children), idx))
    pos = FUNC_OPEN_RE.search(main_text, start).end()
    for _ in range(idx):
        pos = CHILD_RE.match(main_text, pos).end()
    child = CHILD_RE.match(main_text, pos)
    a, b = child.span("flags")
    return a, b, int(child.group("flags"), 0)


def set_connections(bundle, requests):
    """Write each (label, connection) into all three places; every other bit kept."""
    state = password_state(bundle.main)
    if state:
        raise SystemExit("REFUSED: the block diagram is password-protected - %s. This tool does "
                         "not edit a password-protected VI." % state)
    if bundle.fp is None:
        raise SystemExit("no front-panel heap in the bundle - nothing carries a connector pane")

    _, cons, _ = read_conpane(bundle.fp)
    names = {uid: html.unescape(n) for uid, n in read_dco_names(bundle.fp).items()}
    by_label = {}
    for idx, uid in sorted(cons.items()):
        by_label.setdefault(names.get(uid, "?"), []).append((idx, uid))
    on_pane = ", ".join("'%s'" % n for n in sorted(by_label))

    plan = []
    for label, need in requests:
        if need not in WRAPPER_BITS:
            raise SystemExit("'%s' is not a connection - it is required, recommended or optional"
                             % need)
        hits = by_label.get(label)
        if not hits:
            raise SystemExit("no terminal labelled '%s' on the connector pane. The pane carries: %s"
                             % (label, on_pane))
        if len(hits) > 1:
            raise SystemExit("'%s' is ambiguous: %d pane terminals carry that label (conIdx %s). "
                             "Nothing was changed." % (label, len(hits),
                                                      ", ".join(str(i) for i, _ in hits)))
        idx, uid = hits[0]
        m = re.search(r'<SL__arrayElement class="fPDCO" uid="%d">\s*<objFlags>(\d+)</objFlags>'
                      % uid, bundle.fp)
        if not m:
            raise SystemExit("terminal '%s' (fPDCO uid %d) carries no objFlags - not a pane "
                             "terminal as LabVIEW writes one; nothing was changed" % (label, uid))
        if int(m.group(1)) & WRAPPER_DYNAMIC:
            raise SystemExit("REFUSED: '%s' is a DYNAMIC DISPATCH terminal - its connection is "
                             "fixed by dispatch and is not changed here. Nothing was changed."
                             % label)
        plan.append((label, need, idx, uid))

    flats = {"CONP": pane_flat_id(bundle.main, "CONP"), "CPC2": pane_flat_id(bundle.main, "CPC2")}
    for label, need, idx, uid in plan:
        m = re.search(r'<SL__arrayElement class="fPDCO" uid="%d">\s*<objFlags>(\d+)</objFlags>'
                      % uid, bundle.fp)
        old = int(m.group(1))
        new = (old & ~WRAPPER_MASK) | WRAPPER_BITS[need]
        bundle.fp = bundle.fp[:m.start(1)] + str(new) + bundle.fp[m.end(1):]
        parts = ["wrapper objFlags 0x%X -> 0x%X" % (old, new)]
        was = wrapper_word(old)
        done = set()
        for block in ("CONP", "CPC2"):
            flat = flats[block]
            a, b, old_slot = slot_span(bundle.main, flat, idx)
            new_slot = (old_slot & ~SLOT_MASK) | SLOT_BITS[need]
            if flat not in done:
                bundle.main = bundle.main[:a] + "0x%04X" % new_slot + bundle.main[b:]
                done.add(flat)
            parts.append("%s slot (flat %d) 0x%04X -> 0x%04X%s"
                         % (block, flat, old_slot, new_slot,
                            "" if slot_word(old_slot) == was else
                            " (was %s here, %s in the wrapper)" % (slot_word(old_slot), was)))
        kind = "output" if slot_span(bundle.main, flats["CONP"], idx)[2] & IS_OUTPUT else "input"
        print("%s (conIdx %d, %s): %s -> %s%s; %s"
              % (label, idx, kind, was, need, " (unchanged)" if was == need else "",
                 "; ".join(parts)))
    bundle.save()
    if any(need == "required" for _, need, _, _ in plan):
        print("WARNING: a caller that leaves a now-REQUIRED terminal unwired is BROKEN after this "
              "(LabVIEW: \"required input/output '<label>' is not wired\"). Check every caller with "
              "lvai_exec_state.")


# --------------------------------------------------------------------------- moving terminals

INPLACE = 0x0400            # on an output slot: low four bits name the input slot it shares memory with


def render_function(main_text, flat_id, children, pattern_code=None):
    """main_text with flat Function type flat_id's slots (and optionally its Pattern) replaced."""
    start, end, _, _ = locate_flat_function(main_text, flat_id)
    head = main_text[start:end].split("\n", 1)[0]
    if pattern_code is not None:
        head = re.sub(r'Pattern="0x[0-9A-Fa-f]+"', 'Pattern="0x%X"' % pattern_code, head)
    rendered = [head]
    for tid, flags, inner in children:
        if inner is None:
            rendered.append('        <TypeDesc TypeID="%d" Flags="0x%04X" />' % (tid, flags))
        else:
            rendered.append('        <TypeDesc TypeID="%d" Flags="0x%04X">%s</TypeDesc>'
                            % (tid, flags, inner))
    rendered.append("        </TypeDesc>")
    return main_text[:start] + "\n".join(rendered) + main_text[end:]


def permute_slots(children, mapping, slot_count, void):
    """The slots of one pane copy moved by mapping {old conIdx: new conIdx}; an output's in-place
    partner (INPLACE + input slot in the low four bits) follows its input, as LabVIEW's save
    writes it (experiments/pane-move: X 0x0D0B -> 0x0D07 when A moved from 11 to 7)."""
    out = [(void, 0x0000, None)] * slot_count
    for old, child in enumerate(children):
        tid, flags, inner = child
        if tid == void and flags == 0 and inner is None:
            continue
        if old not in mapping:
            raise SystemExit("slot %d carries a type but no terminal in the heap's cons list - "
                             "the pane disagrees with itself; nothing was changed" % old)
        if flags & INPLACE and (flags & 0xF) in mapping:
            flags = (flags & ~0xF) | mapping[flags & 0xF]
        out[mapping[old]] = (tid, flags, inner)
    return out


def set_con_num(fp_text, uid, slot):
    """The fPDCO wrapper's `conNum` set to slot - left out for slot 0, as LabVIEW writes it."""
    m = re.search(r'<SL__arrayElement class="fPDCO" uid="%d">' % uid, fp_text)
    if not m:
        raise SystemExit("no fPDCO wrapper with uid %d" % uid)
    t = re.compile(r'(?P<close>\n[ \t]*</ddo>)(?P<num>\n[ \t]*<conNum>\d+</conNum>)?'
                   r'(?P<tll>\n(?P<ind>[ \t]*)<termListLength>)').search(fp_text, m.end())
    if not t:
        raise SystemExit("fPDCO %d: no `</ddo>` followed by `termListLength` - not a pane "
                         "terminal as LabVIEW writes one; nothing was changed" % uid)
    num = "" if slot == 0 else "\n%s<conNum>%d</conNum>" % (t.group("ind"), slot)
    return fp_text[:t.end("close")] + num + fp_text[t.start("tll"):]


def move_terminals(bundle, moves):
    """Move terminals to other slots of the SAME pattern, in all three places LabVIEW keeps a
    slot: the wrapper's `conNum`, conPane `cons`, and both pane copies in VCTP (CONP's, CPC2's).
    MEASURED 2026-12-02 (experiments/pane-move): A moved 11 -> 7 on 4815 gives LabVIEW's own save
    of the same VI with A on 7 in all three places. A caller binds a subVI's terminals by slot, so
    every caller must be re-checked."""
    state = password_state(bundle.main)
    if state:
        raise SystemExit("REFUSED: the block diagram is password-protected - %s." % state)
    if bundle.fp is None:
        raise SystemExit("no front-panel heap in the bundle - nothing carries a connector pane")
    _, cons, slot_count = read_conpane(bundle.fp)
    names = {uid: html.unescape(n) for uid, n in read_dco_names(bundle.fp).items()}
    by_label = {}
    for idx, uid in sorted(cons.items()):
        by_label.setdefault(names.get(uid, "?"), []).append(idx)
    mapping = {idx: idx for idx in cons}
    for label, slot in moves:
        hits = by_label.get(label)
        if not hits:
            raise SystemExit("no terminal labelled '%s' on the connector pane. The pane carries: %s"
                             % (label, ", ".join("'%s'" % n for n in sorted(by_label))))
        if len(hits) > 1:
            raise SystemExit("'%s' is ambiguous: %d pane terminals carry that label; nothing was "
                             "changed" % (label, len(hits)))
        if not 0 <= slot < slot_count:
            raise SystemExit("slot %d is not on this pattern (%d slots)" % (slot, slot_count))
        mapping[hits[0]] = slot
    taken = {}
    for old, new in mapping.items():
        if new in taken:
            raise SystemExit("REFUSED: slot %d would hold both '%s' and '%s'; nothing was changed"
                             % (new, names.get(cons[taken[new]]), names.get(cons[old])))
        taken[new] = old
    flats = {"CONP": pane_flat_id(bundle.main, "CONP"), "CPC2": pane_flat_id(bundle.main, "CPC2")}
    for block, flat in flats.items():
        if any(inner for _, _, inner in locate_flat_function(bundle.main, flat)[3]):
            raise SystemExit("REFUSED: a slot of the %s pane carries content of its own "
                             "(ThrallSources names conIdx values); moving such a pane is not "
                             "measured. Nothing was changed." % block)
    void = void_type_id(bundle.main)
    for flat in dict.fromkeys(flats.values()):
        children = locate_flat_function(bundle.main, flat)[3]
        bundle.main = render_function(bundle.main, flat,
                                      permute_slots(children, mapping, slot_count, void))
    block = CONS_RE.search(bundle.fp)
    bundle.fp = (bundle.fp[:block.start()]
                 + render_cons({mapping[i]: uid for i, uid in cons.items()}, slot_count)
                 + bundle.fp[block.end():])
    for old, new in mapping.items():
        if old != new:
            bundle.fp = set_con_num(bundle.fp, cons[old], new)
            print("%s: conIdx %d -> %d" % (names.get(cons[old], "?"), old, new))
    bundle.save()
    print("WARNING: a caller binds this VI's terminals by slot - every caller wires the OLD slots "
          "until it is relinked; check each with lvai_exec_state.")


def main(argv):
    ap = argparse.ArgumentParser(add_help=True, description=__doc__,
                                 formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("bundle")
    ap.add_argument("--show", action="store_true")
    ap.add_argument("--pattern", type=int)
    ap.add_argument("--connection", action="append", default=[],
                    metavar="CONNECTION=LABEL",
                    help="required|recommended|optional, '=', the terminal's label; repeatable. "
                         "Pass it as --connection=required=B so a label may start with '-'.")
    ap.add_argument("--move", action="append", default=[], metavar="SLOT=LABEL",
                    help="move the labelled terminal to conIdx SLOT on the same pattern; "
                         "repeatable. Pass it as --move=7=A so a label may start with '-'.")
    args = ap.parse_args(argv)

    if args.move:
        if args.show or args.pattern or args.connection:
            raise SystemExit("--move is a mode of its own; do not combine it with --show, "
                             "--pattern or --connection")
        moves = []
        for spec in args.move:
            slot, sep, label = spec.partition("=")
            if not sep or not label or not slot.strip().isdigit():
                raise SystemExit("--move takes SLOT=LABEL, e.g. --move=7=A; got '%s'" % spec)
            moves.append((label, int(slot)))
        move_terminals(Bundle(args.bundle), moves)
        return 0

    if args.connection:
        if args.show or args.pattern:
            raise SystemExit("--connection is a mode of its own; do not combine it with "
                             "--show or --pattern")
        requests = []
        for spec in args.connection:
            need, sep, label = spec.partition("=")
            if not sep or not label:
                raise SystemExit("--connection takes CONNECTION=LABEL, e.g. --connection=required=B;"
                                 " got '%s'" % spec)
            requests.append((label, need.strip().lower()))
        set_connections(Bundle(args.bundle), requests)
        return 0

    geometry = load_geometry()
    bundle = Bundle(args.bundle)

    pane = Pane(bundle)
    target = args.pattern or pane.con_id
    if target not in geometry:
        raise SystemExit("pattern %d has no measured geometry - see %s"
                         % (target, GEOMETRY_TSV))
    slots = geometry[target]

    if args.show or not args.pattern:
        show(pane, geometry.get(pane.con_id, slots))
        return 0

    codes = load_pattern_codes()
    pattern_code = pane.pattern
    if args.pattern and args.pattern != pane.con_id:
        if args.pattern not in codes:
            raise SystemExit("conId %d is not a pattern listed in %s" % (args.pattern, PATTERN_TSV))
        # UPRIGHT: ((conId - 4800) << 3), the orientation bits 0 - the geometry table the checks
        # use is the upright one, and write_pane drops the heap's `permutation` to match
        pattern_code = (args.pattern - 4800) << 3

    terms = pane.terminals()
    # The assignment is carried over UNCHANGED. Moving terminals is what `--reindex` used to do,
    # and it is gone - see the module docstring.
    assignment = {name: idx for idx, name, _, _, _ in terms}

    missing = [t[1] for t in terms if t[1] not in assignment]
    if missing:
        raise SystemExit("no slot on pattern %d for: %s" % (target, ", ".join(missing)))
    outside = sorted(i for i in assignment.values() if i not in slots)
    if outside:
        raise SystemExit("pattern %d has no slot %s" % (target, outside))

    void = void_type_id(bundle.main)
    slot_count = len(slots)
    children = [(void, 0x0000, None)] * slot_count
    cons, permutation = {}, {}
    for idx, name, _, tid, flags in terms:
        new = assignment[name]
        permutation[idx] = new
        cons[new] = pane.cons[idx]
        children[new] = (tid, flags, pane.children[idx][2])

    write_pane(bundle, pane, cons, children, target, pattern_code)
    bundle.save()

    # The assignment is the identity by construction, so this can only ever be zero. Asserted
    # rather than assumed: this path rewrites `cons` and the pane types but not the wrappers'
    # `conNum`, and a permutation written that way killed LabVIEW twice (2026-08-24). Moves go
    # through --move, which rewrites all three places.
    moved = {o: n for o, n in permutation.items() if o != n}
    if moved:
        raise SystemExit(
            "REFUSED: --pattern would move %d terminal(s) - %s. It changes only the PATTERN; move "
            "terminals with --move, which also rewrites each wrapper's conNum."
            % (len(moved), moved))

    # "no caller has to be touched" until 2026-12-02: a caller keeps its own copy of the pane and
    # was "Bad linkage to subVI" after 4833 -> 4835 although no conIdx moved
    print("pattern %d -> %d, %d slots, no conIdx changed. WARNING: every CALLER still holds the old "
          "pane and is 'Bad linkage to subVI' until relinked - regenerate it or Relink To SubVI."
          % (pane.con_id, target, slot_count))
    print("Now pylv_rebuild, then measure with lvai_connector_pane - a rebuild verifies nothing.")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
