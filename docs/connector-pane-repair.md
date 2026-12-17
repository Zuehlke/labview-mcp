# Repairing a connector pane through pylabview

`lvai_connector_pane` states NI's style guide and measures a VI against it. Until now the only
way to *act* on its answer was "write these `conIdx` values into the AIXML and regenerate" — and
that is unavailable exactly when it is most needed:

- a VI reached through the pylabview route is being edited *because* regenerating it is not an
  option (§ "Which interface to reach for" in `CLAUDE.md`);
- regenerating a **subVI** re-links every caller, because a caller's wires bind to a subVI by
  terminal index, not by name;
- and `.ctl` files and hand-built VIs never had an AIXML source to edit in the first place.

`scripts/pylv-conpane.py` closes that gap. It reads a pane out of a pylabview-extracted bundle,
applies the same rule the C# `ConnectorPane` implements, and can write the corrected pane back —
all with no LabVIEW running.

## A pane is TWO numbers, and only one of them was ever thought about

| half | where it lives | what it means |
|---|---|---|
| the **assignment** | `conPane/cons` in `*_FPHb.xml`, mirrored slot for slot in the pane's own `Function` type descriptor in `VCTP` | which terminal sits at which `conIdx` |
| the **pattern** | `<conId>` in `*_FPHb.xml`, plus the two-byte `Pattern` attribute on that same `Function` type descriptor | what those `conIdx` numbers *mean* — which slot is top-left |

Everything written in this repository about panes so far has been about the first half. The second
half is what actually went wrong on `WriteWaveformsToCSV.vi`, and the diagnosis is worth keeping
because it looks nothing like its cause:

> The VI was generated with an assignment cloned terminal-for-terminal from a style-compliant NI VI
> (`Export Waveforms To Spreadsheet File (1D).vi`, pattern 4815). `lvai_connector_pane` reported
> **five violations** — four inputs on the output edge and `error out` on the input edge. Nothing
> was wrong with the assignment. The generator had stamped the VI `conId` **4833**, this station's
> `DefaultConPane`, and on 4833 those same numbers mean the opposite edges.
>
> Changing 4833 → 4815 and moving **no terminal at all** turned that into "the pane follows NI's
> style guide — Nothing to change". Measured 2026-08-24 through a rebuild and a LabVIEW load.

So: **before re-indexing anything, check whether the assignment is right and the pattern is
wrong.** That repair touches no `conIdx`, which means no caller has to change — and re-pointing
callers is the whole cost of the other repair.

## The pattern code follows from the conId; its low three bits are the ORIENTATION

`Pattern == ((conId - 4800) << 3) | orientation`. The low bits: `1` Rotate 90, `2` Flip
Horizontal, `4` mirrors the slots top to bottom after the turns. The heap says the same thing a
second time: conPane `permutation` (`0x0E5`), absent when 0. Flip Vertical stores nothing.

**Corrected 2026-12-02.** This section was titled "has to be measured, not derived" and said the
low field `k` was "not the pane's orientation". The argument compared the wrong things: `k` is a
field of ONE VI (the table held the code of one harvested VI per pattern), and it was set against
how many orientations the geometry sweep saw per PATTERN. An outside report on LabVIEW 2025 saves
named the bits (37 839 of 37 839 vi.lib panes); re-measured here on LabVIEW 2026 with
`pane_census.py` over 244 random vi.lib VIs: low bits == `permutation` on 244 of 244
(`permutation` 0 on 234, 1 on 4, 2 on 5, 3 on 1). `SharedVariableXMutation.vi`: conId 4825,
`permutation 06`, Pattern `0xCE`.

**What the wrong reading broke.** Six rows of `connector-pane-typecodes.tsv` (4804, 4808, 4809,
4821, 4829, 4831) carried their sample VI's turn. `pylv-conpane.py --pattern` and the composer
stamped that code onto a pane whose heap had no `permutation` - heap and type disagreeing. The
composer's Call By Reference looked a callee's pane up by its EXACT code, so a turned callee
(Gaussian surface data.vi's 4811 on its side) matched no row and got no geometry. Since
2026-12-02: every code in the table is upright and the table lists every pattern with measured
geometry (32); the composer computes the code from the conId and takes a callee's pattern from
the high bits; `--pattern` writes the upright code and removes the heap's `permutation`.

**The pane's second copy, since 2026-12-02.** `--pattern` rewrote only the pane CONP names;
CPC2's copy kept the old code (`SharedVariableXMutation` after `--pattern 4833`: one Function
`0x108`, the other still `0xCE`). It now rewrites both, CPC2's own slot words kept. Measured on
`experiments/pane-move`: 4815 -> 4833 loaded executable, and LabVIEW's resave kept both copies and
the front-panel heap unchanged. Still open: `lvai_connector_pane` on pylabview answers the upright
geometry; with the orientation bits known it could turn it.

**A pattern change breaks every CALLER, although no terminal moves** (measured 2026-12-02 in
`C:\temp\Gaps2Demo`): `Scale.vi` 4833 -> 4835 by `pylv_apply` `conpane`, both copies `0x118`, the VI
itself executable and right; its caller `Use Scale.vi`, wired before, was `SubVI 'Scale.vi': Bad
linkage to subVI` - it keeps its own copy of the callee's pane. Generated again from its AIXML it
ran (3 x 2.5 = 7.5). The script said "no conIdx changed - no caller has to be touched" until that
day; it now warns, and `pylv_apply` answers `callerCheck` with `patternChanged` and the
`possibleCallers` for a pattern change too, as for a move. `lvai_generate_vi` over an existing VI
made the same change in silence until 2026-12-17 (issue #251); it now keeps the VI's pattern, or
answers `panePatternChanged` - `docs/in-place-edits.md` §10.

## Usage

```bash
python scripts/pylv-conpane.py <bundle> --show
python scripts/pylv-conpane.py <bundle> --pattern 4815
python scripts/pylv-conpane.py <bundle> --connection=required=B     # only on an explicit request
python scripts/pylv-conpane.py <bundle> --move=7=A --move=11=B      # only on an explicit request
```

`<bundle>` is the directory `pylv_extract` wrote, or its main `.xml`. `--show` is read-only;
everything else edits the bundle in place, so `pylv_rebuild` afterwards — and remember that
`pylv_rebuild` answering `ok` verifies nothing. Measure the result with `lvai_connector_pane`
once LabVIEW has loaded the rebuilt VI.

**A SLOT CAN CARRY CONTENT OF ITS OWN, and until 2026-10-13 the script refused every such pane.**
A class-typed output tied to its class input - an LUnit test method's `Test Case Out`, a class
method's `obj out` - is written by pylabview as
`<TypeDesc TypeID="43" Flags="0x0D0B"><ThrallSources>  11</ThrallSources></TypeDesc>` rather than
self-closing, with `HasThrall` on the Function type. The script ended the Function at the FIRST
`</TypeDesc>` and counted self-closing slots only, so it read 3 slots of 12 and stopped with
`pane disagrees with itself: 12 heap slots, 3 type slots` - seen through `pylv_apply`'s `conpane`
op on an LUnit test method. The slots are now matched one by one, either shape, and a slot's
content is written back verbatim: `ThrallSources` names a conIdx, and `--move` refuses such a pane.
Measured on that method's real bundle: 4815 -> 4833 -> 4815 comes back byte-identical
(`ConpaneThrallTests`, whose fixture is that bundle).

## Required / recommended / optional, changed in place - measured 2026-12-01

**ONLY ON AN EXPLICIT REQUEST** (the user's rule of 2026-12-01): an existing VI keeps every flag
as it was (CLAUDE.md, error clusters), so no tool issues this edit on its own - not a generation,
not a swap, not a repair. It runs only as the `connection` operation of `pylv_apply`:

```json
[{"op":"connection","terminal":"B","connection":"required"}]
```

or by hand on a bundle: `python scripts/pylv-conpane.py <bundle> --connection=required=B`
(repeatable; the connection word first, so a label may hold `=` or start with `-`). It was put into
`pylv-conpane.py` rather than a script of its own because everything it needs is already there:
the bundle reader, the `cons` array, the labels, and the CONP -> flat Function type walk.

**WHERE THE FLAG LIVES.** In THREE places, which agree in every file LabVIEW saved: 2638 pane
terminals in 477 NI VIs (vi.lib Utility, AdvancedString, Analysis and the Design Patterns
examples) - 2157 recommended, 365 required, 116 optional, all three places identical:

| place | required | recommended | other bits kept |
|---|---|---|---|
| the control's fPDCO wrapper `objFlags` (front-panel heap) | `0x80` | `0x200` | `0x10000` on the pane, `0x1` indicator, `0x1000` dynamic dispatch |
| slot `Flags` of the Function TypeDesc CONP names (CONP -> consolidated TypeID -> VCTP TopLevel -> FlatTypeID) | `0x1000` | `0x0800` | `0x0100` output, `0x0200`, `0x0400` |
| the same slot of the Function TypeDesc CPC2 names | `0x1000` | `0x0800` | as above - a DIFFERENT flat type in 2636 of 2638 terminals, and its other bits differ (`0x0D00` in CONP, `0x0900` in CPC2 for the same output) |

Optional is neither bit.

**LabVIEW READS ONLY THE WRAPPER.** Fixture `experiments/pane-measure/`: `Pane Subject.vi` (A
required, B recommended, output X recommended) and `Pane Caller.vi`, which wires only A. Variants
patched by `experiments/fp-state-measure/patch_pane.py`, the caller read with `lvai_exec_state`:

| variant | caller |
|---|---|
| base | executable |
| v1: B required in all three places | broken, "required input 'B' is not wired" |
| v2: B required in the wrapper only | broken, the same |
| v3: B required in CONP + CPC2 only | executable |
| v4: output X required in all three | broken, "required output 'X' is not wired" |

LabVIEW's SAVE makes the slot words follow the wrapper: v2 after Save -> both slots `0x1000`; v3
after Save -> back to `0x0800` (the pre-save copies are the `.vi.bak` files in v2/v3). The
CALLER's own copy of the callee's flags plays no part: `Pane Caller.vi` was built against B
recommended and is broken against v1 and v2. BDPW's password salt uses the CPC2 type's terminal
COUNTS (`aixml2vi.py`, the `SaltFlatTypeID` comment), not its flags - v1 to v4 loaded fine.

**WHAT THE OPERATION DOES.** It writes all three places, every other bit kept, so the file reads as
LabVIEW's save writes it: applied to the base VI, B -> required gives exactly the wrapper and slot
words of v2 after LabVIEW's save, and on a file whose places disagree (the `.vi.bak` copies) it
gives those of the saved v2 and v3 (`PaneConnectionTests`). B -> optional with X -> required and
back is byte-identical. It answers per terminal `B (conIdx 5, input): recommended -> required;
wrapper objFlags 0x10200 -> 0x10080; CONP slot (flat 9) 0x0800 -> 0x1000; CPC2 slot (flat 10)
0x0800 -> 0x1000`, and names a disagreement it repaired (`was required here, recommended in the
wrapper`). It REFUSES, with nothing written: a label not on the pane (naming the labels that are),
a label two pane terminals share, a dynamic dispatch terminal (wrapper `0x1000` - its connection
follows dispatch), an unknown connection word, and a password-protected VI (BDPW with a
`Hash=`, or a non-empty `Text=`).

**CALLERS.** A caller that leaves a now-required terminal unwired is BROKEN, and nothing in the
edited VI's own verify shows it. `pylv_apply` adds a `callerCheck` step: `possibleCallers` are the
`.vi`/`.vim`/`.vit` files under the VI's folder whose bytes hold the VI's file name as link info
writes it (a length byte, then the name), `madeRequired` and a `warning` when something became
required. It is a byte search: a caller outside the folder is not seen, and a renamed COPY of the
VI matches too (a VI holds its own name). Check each with `lvai_exec_state`.

**END TO END, 2026-12-01.** `experiments/pane-measure/v5-op/` (base copied, the route of
`pylv_apply` run by hand with `run_op.py`: extract, `--connection`, strip compiled code, rebuild):
B -> required, `Pane Caller.vi` broken with "SubVI 'Pane Subject.vi': required input 'B' is not
wired"; then B -> optional, the caller executable, the subject executable.

## Moving terminals: three places, or LabVIEW dies - measured 2026-12-02

**`--move=<conIdx>=<label>` (repeatable) moves terminals to other slots of the same pattern**, and
`pylv_apply` runs it as `{"op":"move","moves":{"A":7,"B":11}}` - ONLY ON AN EXPLICIT REQUEST, like
`connection`. This section was titled "Moving terminals kills LabVIEW, so the script does not offer
it" until that day.

**WHAT A MOVE REWRITES** - read off LabVIEW's own saves (`experiments/pane-move/`): one VI generated
twice on 4815, A at conIdx 11 and at 7, each saved by LabVIEW (`SaveInstrument`). The two files
differ in exactly three places:

| place | what changes |
|---|---|
| the terminal's fPDCO wrapper, after `</ddo>` | `conNum` 11 -> 7; LabVIEW leaves it OUT for slot 0 |
| conPane `cons` | re-sorted into slot order; an entry carries `index=` only where its slot is not the previous entry's + 1 |
| both pane Function types (CONP's, CPC2's) | the slot's type and flag word move; an output's in-place partner (`0x0400` + the input slot in the low four bits) follows its input: X `0x0D0B` -> `0x0D07` |

and LabVIEW numbers its flat types in pane order (a renumbering, no other content).

**MEASURED, 2026-12-02, LabVIEW 2026:**
- A moved 11 -> 7 in the slot-11 save: the front-panel heap is BYTE-IDENTICAL to LabVIEW's slot-7
  save; rebuilt (compiled code stripped) it loaded executable and ran (A 2, B 3.5 -> X 5.5);
  LabVIEW's resave of it equals LabVIEW's own slot-7 save in everything but signature and GUID,
  flat type numbering included. 7 -> 11 gives the slot-11 file back byte for byte.
- Two moves LabVIEW never made - X 2->3, B 10->9, A 11->6 at once; error out 0->1 with X 2->0
  (`conNum` written and dropped) - loaded executable, and LabVIEW's resave kept the heap
  byte-identical and both pane copies unchanged in meaning (`pane_semantics.py`).
- A CALLER built against the slot-11 subject, run before the swap (X 5.5), was BROKEN once the
  moved subject replaced it: "You have connected two terminals of different types ... The type of
  the sink is void". A caller binds a subVI's terminals by SLOT. So every caller wiring a moved
  terminal must be rewired; `pylv_apply` names the possible callers in the VI's folder
  (`callerCheck.moved`). The script does not follow callers.

**WHY THE 2026-08-24 VERSION KILLED LabVIEW.** `--reindex` and `--follow` rewrote `cons` and
CONP's pane - never the wrappers' `conNum`, never CPC2's copy. LabVIEW died on load twice
(`LabVIEW.exe` gone; a standalone VI on 4833, then a subVI on 4815 with its caller followed). An
outside report on LabVIEW 2025 (2026-12-02) named `conNum` and said removing it crashed LabVIEW;
that is consistent with both crashes but was not reproduced here - no crash was provoked again.

**REFUSED, nothing written:** a slot off the pattern, two terminals on one slot (a swap goes in ONE
call), a label not on the pane or on two terminals, a pane slot with content (`ThrallSources`,
a class output tied to its input - moving those is not measured), a password-protected VI.

## THE PANE CHECKER UNDERCOUNTS A TERMINAL THAT SITS INSIDE A STRUCTURE - measured 2026-09-12

`lvai_connector_pane` answered *"3 of them assigned"* and *"Nothing to change"* for a VI
with **five** occupied terminals, and `lvai_vi_terminals` shares the fault. The two it
could not see were a `Stop` control inside a While Loop and a `Current Count` indicator
inside the other one. Three independent sources disagreed with the tool:

- the saved binary - `conPane class="conPane"` holds five `ConpaneConnection` entries at
  indices 0, 4, 5, 11, 15, each with a valid `fPDCO` uid;
- LabVIEW's own AIXML export - `<Control _name="Stop" conIdx="5" …>` and
  `<Indicator _name="Current Count" conIdx="4" …>`;
- a 6 kB controlled probe with four terminals and no pylabview anywhere: the two at root
  appear, the two whose terminals sit inside a While Loop do not, while the probe's own
  export carries both `conIdx` values.

**The cause is one word**, in `src/LabVIEWMCP/Infra/ViTerminals.cs`:

```csharp
root.Elements(element)     // direct children of <VI> only
```

`Elements`, not `Descendants`. `lvpane_probe.xml` reads only `Pattern`, `Number of
Connection Terminals` and `Terminal Bounds[]` off VI Server and never asks which control
is on which terminal, so the whole name-to-`conIdx` mapping comes from the AIXML export
parsed by `ViTerminals.Parse` - and nothing inside a `<Structure>` or `<CaseFrame>` is
ever collected.

**What this costs, and what it does not.** `ConvertAIXMLToVI` applies every `conIdx`
correctly, so a VI authored with nested terminals is built right; the defect is entirely
in the reporting. But a `paneViolations: 0` verdict on such a VI is **a verdict about a
subset**, and the style-guide check is the one thing standing between a generated VI and
the pane defect that this repository has now shipped three times. A `Call` element printed
by `lvai_vi_terminals` for such a VI would silently omit those terminals too.

**FIXED 2026-09-12** - `Descendants`, and the boundary question this paragraph raised turned
out not to exist: section 2 of the AIXML reference has the root element as `VI`, one per
document, with no nesting container, so there is nothing to cross into.

**Verified by reproducing the defect, not by the test passing.** The fixture is a real
LabVIEW export of the producer/consumer above, trimmed in length only, with `Stop` two
structures deep and `Current Count` one. Reverting the one word makes 2 of the 3 new facts
fail and restoring it returns 16/16; the third
(`AViWithNestedTerminalsIsNotMistakenForAWrapper`) passes either way by construction - it
guards the opposite regression, that reading descendants must not make a plain VI look like
a polymorphic wrapper - and is kept for that, not counted as a reproduction.

## How far each mode is verified — 2026-08-24

| mode | status |
|---|---|
| `--show` | **proven on two panes.** On `WriteWaveformsToCSV.vi` before the repair it returns `lvai_connector_pane`'s six findings — five violations then one warning, same wording, same target slots — and the same ten-line corrected assignment, terminal for terminal. On the repaired VI both say "Nothing to change". The second pane is the one that earned its place: a first cut warned about all four secondary inputs there, because it flagged any middle-column terminal the guide would have ordered differently. The C# only warns when that terminal's **own edge still has a free slot**, and on 4815 the left edge is full. |
| `--pattern` | **proven end to end, twice.** 4833 → 4815 on `WriteWaveformsToCSV.vi`, rebuilt, loaded by LabVIEW, measured "Nothing to change" — and the VI then ran as a subVI and wrote its CSV with the right delimiter and header. |
| `--move` | **proven end to end, 2026-12-02** (section above): LabVIEW's own move reproduced (heap byte for byte), two moves LabVIEW never made loaded, ran or stayed executable through LabVIEW's resave; an old caller breaks, as measured. |

## Why the rule is not re-derived here

The style guide itself lives once, in `src/LabVIEWMCP/Infra/ConnectorPane.cs`. The Python mirrors
it and is checked against it rather than trusted: on the same VI both produce the identical
corrected assignment, including the two things that are easy to get subtly different —

- **author order.** NI's guide places terminals in the order the author declared them, which the
  pane cannot supply (reading the slots top to bottom re-sorts a wrong pane by its own wrongness).
  Offline that order is the panel heap's `ddoList`, which is creation order; checked against the
  AIXML this VI was generated from, the ten uids come out in exactly the order the ten
  `Control`/`Indicator` elements were written.
- **corner reservation.** `error in` and `error out` claim the bottom corners *before* the edges
  are handed out, or a VI with as many inputs as edge slots pushes `error in` off the pane.

Both tables it reads — `connector-pane-patterns.tsv` for geometry, `connector-pane-typecodes.tsv`
for the pattern code — are the harvested ones, so there is no second copy of either to drift.
