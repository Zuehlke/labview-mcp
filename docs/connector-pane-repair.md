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

## The pattern code has to be measured, not derived

`conId` and `Pattern` are different encodings of the same choice and the file relates them
nowhere. `docs/connector-pane-typecodes.tsv` holds the measured pairs — 25 of the 36 patterns,
harvested from 400 random `vi.lib` VIs. A `conId` missing from it is refused rather than guessed.

Across all 25 rows the codes have a shape: `Pattern == (conId - 4800) * 8 + k`, with `k` ∈ {0, 1, 2}.
The high bits are the pattern id shifted three places; what the low field means is **not
established**.

**It is not the pane's orientation, and that wrong reading is worth recording.** It looked like
one — `connector-pane-patterns.tsv` marks eight patterns as having turned up in more than one
orientation, and the first non-zero codes glanced at were among them. Over the whole table it fails
in both directions: 4804, 4808, 4809, 4821 and 4831 carry a non-zero `k` on a pattern the sweep saw
in exactly **one** orientation, and 4802, 4807, 4811, 4815 and 4817 were seen in **two** with `k`
zero. One row, 4829, has both — which is what a coincidence of two 5-row sets inside 25 looks like.
`ConnectorPaneTypeCodeTests` asserts the disagreement, so the claim cannot quietly come back.

The shape is recorded and deliberately **not** used to synthesise a missing row. A code is only
trustworthy paired with the geometry harvested beside it.

## Usage

```bash
python scripts/pylv-conpane.py <bundle> --show
python scripts/pylv-conpane.py <bundle> --pattern 4815
python scripts/pylv-conpane.py <bundle> --connection=required=B     # only on an explicit request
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
content is written back verbatim: `ThrallSources` names a conIdx, and the script never moves one.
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

## Moving terminals kills LabVIEW, so the script does not offer it

An earlier version had two more modes: `--reindex`, which permuted the assignment into NI's order,
and `--follow`, which permuted a caller's `paramIdx` and `termBounds` to match so its wires kept
their terminals. Both were built, both produced files that re-extracted cleanly and read back
exactly as intended — and both **killed LabVIEW on load**. `LabVIEW.exe` gone from the process
table, twice on 2026-08-24:

| # | what was re-indexed | when it died |
|---|---|---|
| 1 | a standalone VI, pattern 4833, no caller involved | the probe that measured its pane |
| 2 | a subVI on 4815 with its caller followed (5 terminals moved, all in range, `--follow` rewrote 12) | the first probe again |

The first was written off as circumstantial. The second settled it — and occurrence 1 rules out the
caller side, because there was no caller. **In between, dozens of `--pattern` changes, subVI
retargets, comment placements and full runs went through untouched**, so the correlation is with the
permutation and nothing else.

What LabVIEW cannot survive in a permuted `cons` array is **not established**. Both modes went
through the same renderer; the only difference is that the mapping is not the identity. Finding the
real cause means more crashes on a working station, and the payoff would be a capability that has a
proven alternative — so it was removed instead. The code now *refuses* a non-identity mapping rather
than merely not offering one, in case a later edit reintroduces one.

**The proven route for a genuinely wrong assignment is to regenerate from AIXML** with the `conIdx`
values `lvai_connector_pane` prints ready to paste. That costs a regeneration and re-links callers,
which is exactly why this script exists for the *other* half — but it works.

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
