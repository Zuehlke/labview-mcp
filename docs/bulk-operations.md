# Composed tools: `lvai_generate_vi`, `pylv_apply` and `lvai_create_class`

Two fixed-order sequences, each collapsed into one call. This document records **why they exist**,
**which sequences are and are not bulkable**, and **what was measured** — the last part because the
numbers are the whole argument and they are cheap to lose.

## The measurement that motivated them

One full generation session, 2026-08-25: a DAQ-to-TDMS VI plus a CSV subVI, generated from AIXML,
pane-repaired, retargeted, commented, run and verified.

| | |
|---|---|
| tool-call turns | **55** |
| wall clock | **810 s** |
| LabVIEW-side time the tools themselves reported, all writing steps | **~19 s** |

The 19 s breaks down as 4.2 s over three `lvai_validate_aixml`, 11.4 s over three
`lvai_convert_aixml_to_vi`, 1.0 s over two `pylv_extract` and 2.3 s over three `pylv_rebuild`. So
**LabVIEW was busy for about 2 % of the session.** The rest is turn latency, which `CLAUDE.md`
measures at about 7 s per turn.

That is the case for collapsing round trips — and also the case for *not* collapsing very much.
Removing a turn is worth ~7 s; making a step faster is worth milliseconds.

## Which sequences are bulkable

The test is not "are these steps related" but **is the order known before the first answer**.

| sequence | order known in advance? | |
|---|---|---|
| validate → convert → measure pane | yes | `lvai_generate_vi` |
| close project → extract → edit → rebuild → verify | yes | `pylv_apply` |
| AIXML a cluster → validate → generate → extract → patch → rebuild → wrap → write → load-check | yes | `lvai_create_class` |
| `--list` anchors → choose a comment-to-node mapping | **no** | stays interactive |
| measure pane → decide whether the *pattern* or the *assignment* is wrong | **no** | stays interactive |
| look up terminal names | already batched | `node=` takes a comma-separated list |

The two "no" rows were the larger share of that session. A composed tool cannot remove a step whose
input is the previous step's answer, and pretending otherwise would just move the reading somewhere
less visible. What `pylv_apply` does instead is make the *listing* half one call — see inspect mode
below.

Measured saving on that session's shape: about **14 of the 55 turns**, roughly 100 s of 810.

## Latency is the smaller half of the reason

Both sequences contain a step that is easy to skip and expensive to skip.

- `lvai_convert_aixml_to_vi` **cannot see a badly placed connector pane**, and neither can a run: a
  VI whose inputs sit on the output edge validates, generates and executes. That defect has shipped
  twice. `lvai_generate_vi` therefore answers `ok: false` when the pane breaches NI's style guide.
- **`lvai_create_class`'s load check is the same shape, and the sharpest example of it.** Every
  step of the class sequence answered `ok` for a class LabVIEW then refused: the private data
  blob's u32 length field sat two bytes late, `pylv_rebuild` reported success, the encoder's own
  round trip closed. LabVIEW's answer was three class entries with every field blank plus an
  error about invalid *paths* from inside NI's own `Get library info.vi` — nothing pointed at the
  blob, and finding it cost most of an afternoon. The only signal that means anything is a
  project describe coming back with a non-empty `libraryName`, so that is a step rather than a
  suggestion. Measured: 18 min 20 s by hand against **9.0 s** for the same three classes.
- `pylv_rebuild` answers with a `gatesNotChecked` list precisely because it cannot check those gates
  from where it stands. The first of them is the expensive one: LabVIEW does not lock a `.vi`, so a
  rebuild under a loaded VI succeeds and LabVIEW then keeps serving its stale in-memory copy — a
  verification run afterwards confirms the VI you **replaced**. `pylv_apply` closes the project
  first.

## `lvai_generate_vi`

```
lvai_generate_vi { aiXmlFilePath, viPath, openVI?, measurePane?, timeoutSeconds? }
```

Runs `lvai_validate_aixml`, then `lvai_convert_aixml_to_vi`, then `lvai_connector_pane` on the
result. Stops at the first failure and names it in `failedAtStep`. A failed step's sub-answer is
returned whole under `steps`, so a failure reads the same as it would from calling the three tools
by hand. **Since 2026-11-01 a SUCCESS is compact**: each step keeps its name, `skipped` and
`errorCode`, its answer is slimmed (`Json.Slim`), and `execState`, `executable`, `preCheck` and
`repairs` are lifted to the top; `verbose: true` returns every step whole. `lvai_generate_vis`
drops a successful entry's `steps` entirely and states a note shared by every entry once under
`common` - since 2026-12-15 also a `versionWarning` (or `warning`) every entry shares, which a
pinned project's batch repeated in each of its 17 entries until then; multi-VI `lvai_exec_state` does the same for executable VIs. A broken or failed entry is
never reduced. In-process callers get the full answer (the compaction is in the MCP wrappers).

**`ok: false` with `failedAtStep: "connectorPane"` still means the `.vi` was written.** The
generation succeeded; the pane needs another pass. The corrected `conIdx` values come back in the
`connectorPane` step, ready to paste into the AIXML.

**In `lvai_generate_vis` such an entry is `written`, not `ok`** (2026-12-15). It counts under
`generated` and `paneFailed`, its entry reads `ok: false` with `written: true`, its AIXML is kept,
and the batch is `ok: false`. Until that day the entry read `ok: true` over its own answer's
`ok: false`, and the batch `ok: true` with it - although `measurePane` says it gates `ok`. Found
in the branch test (`C:\Temp\LVMCP_Branch_20261215`, a ring indicator at a pane violation) and
checked there with the branch build: `ok: false`, `generated: 1`, `paneFailed: 1`; a clean entry
alone `ok: true`.

Verified against LabVIEW 2026 on 2026-08-25, driving the built exe over raw stdio:

| case | result |
|---|---|
| 4815 index set on this station's 4833 default | `ok false`, `failedAtStep connectorPane`, 3 violations / 1 warning, VI written (12 436 bytes), **1 228 ms** |
| the same AIXML with the corrected 4833 set | `ok true`, pattern 4833, 0 violations, **1 135 ms** |
| a `Call` to a project-local subVI | `ok true` never reached: `failedAtStep validate`, `Unsupported SubVI: …`, **no VI written**, 796 ms |

**A VI LabVIEW holds in memory is not regenerated: `staleInMemory`** (2026-11-28, issue #163,
finding 5). On the pylabview backend the composer writes the file WITHOUT LabVIEW, and every later
step - executability, layout, panel clean-up, icon - opens the VI BY PATH through LabVIEW. With the
old VI of that path still loaded, LabVIEW hands out that copy and the saving steps write it over the
file just regenerated: twice in one driver build, repaired with a hand-built `Revert VI` helper or a
LabVIEW restart. NI's converter refuses the same case itself (`Error 1357`), so only the composer
route needed a guard. `lvai_generate_vi`, `lvai_generate_vis` and `lvai_convert_aixml_to_vi`
called by the CLIENT now read, before writing, which paths LabVIEW holds in its main instance and in
the active project's (the `lvai_vis_in_memory` helpers, which only list) and refuse a target among
them with `staleInMemory`, `nothingWritten`, the instance and whether the copy has unsaved changes.
A batch is read once, before its first entry: what is loaded before anything is written is what can
be stale. A new file, no running LabVIEW, or a reading that fails passes; server tools that
regenerate inside their own close-and-reopen sequence are not checked (`StaleInMemoryGuard`).

Reproduced live against LabVIEW 2026 (`C:\temp\issue163-live`, 2026-11-28): `_Write Double.vi`
opened through its project; a new version (description `VERSION TWO`) copied over the file, as the
composer writes it; then `lvai_layout_diagram` - a step that opens the VI by path and saves: the
file came back with the OLD description and `VERSION TWO` gone. With the guard, `lvai_generate_vi`,
`lvai_convert_aixml_to_vi` and `lvai_generate_vis` (a new entry beside the held one) were refused in
0.2-0.3 s with `context: project`, the file's SHA-256 unchanged; a VI nobody held and the same VI
after `lvai_close_active_project` generated normally.

**An entry takes `aixml`, `vi`, `panePattern` and `icon`; any other key is refused by name** (2026-12-24). Until
then an unknown key was dropped: an agent gave every entry an `icon`, the batch answered ok, and the
VIs carried derived icons. A `panePattern` that is no number is refused too, where it was ignored.

**`lvai_generate_vis` runs independent entries AT ONCE on pylabview** (2026-12-17, at most eight).
The composer, the layout and the render are Python processes; only the executability read waits for
LabVIEW. Measured on the ATM build's own VIs, the old and the new server on fresh copies of it:

| batch | one after another | at once |
|---|---|---|
| 7 leaf VIs | 15.3 s | 4.8 s |
| 12 Caraya test VIs | 144.0 s | 28.6 s |
| 5 methods of one class | 19.1 s | 18.6 s |
| 3 callees and 2 of their callers, three times | - | 7.3-8.5 s, all linked to the new callee |

Every VI of every run was executable. Part of the test VIs' gain is the toolkit hold: `ToolkitHold` keeps the vi.lib\addons, user.lib and
instr.lib VIs the batch links to loaded, so Caraya loads once and not once per VI. It holds no VI of
yours. `lvai_exec_state` `viPaths` does the same: 12 test VIs 25 s before, 5 s now, with the
project open.

What waits (`GenerationSchedule`): an entry naming another entry's VI waits for the one given first,
so **list a callee before its caller**. A CLASS MEMBER and an ordinary VI wait for each other in
the order given: a member writes itself into its `.lvclass`, and LabVIEW could be reading that class
for the other entry.

**CLASS MEMBERS RUN TOGETHER, THEIR LabVIEW WORK LAST** (2026-12-21). Two or more members of a batch
compose at once. Every step of theirs that needs no LabVIEW runs at once too: pane pattern, panel
and diagram layout, pane measurement, the composer's icon. The convert step answers
`execStateDeferred` instead of reading the execution state, and the diagram's size is not rendered.
Both run once every entry has ended. LabVIEW loading the class then sees each sibling as written,
never half written. The convert answer then carries `execStateReadAtBatchEnd`. A broken member
gets the answer `lvai_generate_vi` gives for one: `failedAtStep: convert`, its AIXML kept. The
class file is written by one member at a time (`ClassMemberListing`). A member that needs LabVIEW
earlier still runs alone: a `ctl=` Replace, `controlStyle`, NI Vision's Image Display, or an XNode.
So does a member that is the only one in its batch. Why: five store methods took 12-15 s one
after another, about 2-5 s each, of which composing is 0.7-1.3 s
(`docs/cold-build-atm-pc-oo-19.md` §6). With `openVI` the entries run one
by one (and so they did on grpc, removed 2026-12-21). Separate `lvai_generate_vi` calls issued together have no such order.

**On grpc (removed 2026-12-21), entries with a `panePattern` ran LAST** from 2026-09-26 (on pylabview too until
2026-12-17; there the pattern is composed in and no project is closed). The pane repair
is a pylabview rebuild that closes the active project first, and a closed project is an unloaded
one: in the sixth ATM build one pattern entry early in a batch left every later entry that called
project code with `Error 53`, and cost a reopen and a second batch. The entries without a pattern
now run first, each group in the order given; `results` keeps the order asked for, and `ranLast`
names the entries that moved. Nothing depended on the old order: generating a VI does not load it,
so a later entry could never call an earlier one without an open in between anyway.

### The execution state is that of the file you get (2026-12-24)

LabVIEW's verdict used to be read once, right after composing, and pane, panel, diagram and icon steps
wrote the file after it. A VI with a map typedef was answered `ok: true`, `executable: true`, and the
layout's rebuild had left a file LabVIEW refused with load error code 1 (issue #293). Where a later step
changed the file (its SHA-256 differs from the composed one), the state is now read again: step
`finalState`, whose verdict replaces the first. A VI broken on the way answers `ok: false`,
`failedAtStep: finalState`. A batch entry deferred to the batch's end was always read last.

## `pylv_apply`

```
pylv_apply { viPath, operationsJson?, closeProject?, verify?, bundleDirectory?, timeoutSeconds? }
```

Closes the active project, extracts the VI with pylabview, runs the operations in the order given,
**strips the compiled code** (`stripCompiled`), rebuilds, checks the saved file for a leftover
`VICD` block, and AIXML-exports the result so LabVIEW gets a vote.

When verification is enabled, the verify step reports `ran: true` after a successful export
produces a fresh, well-formed AIXML document in a folder of its own under
`%TEMP%\LabVIEWMCP\verify`. Call targets are read from its `Call` elements. The execution-state
check runs independently of the export and can still report a broken VI.

The folder is removed again after a verified export and after one that wrote nothing; only a
FAILED export that left a file is kept, named in `exportPath`, and such folders go after a day
(`SweepVerifyFolders`). Until 2026-12-13 every `pylv_apply` left its folder behind (issue #215's
fix introduced one per call; before that one fixed file per VI name was overwritten).

**The strip is not optional and has no switch.** A VI converted while its callees were loaded
carries compiled code, and pylabview copies it through unparsed — so after any edit LabVIEW runs the
VI as it was BEFORE the edit. Measured 2026-09-29 on a `conpane`-only change: result `0` where the
unedited VI gives `8`, `error out` clean, `execState 1`; a 64-bit user saw the same route crash
LabVIEW. The VI comes back source-only and LabVIEW recompiles it on load.
`pylabview-stale-compiled-code.md` has the whole measurement. The bundle is an implementation
detail: deleted on success, **kept and named on failure**, so a failed operation leaves something to
look at.

### Inspect mode

With no operations it is **read-only**: it extracts and runs every helper script's listing at once —
the pane (`--show`), the subVI link table (`--list`) and the diagram comments with their placeable
anchors (`--list`). It does not rebuild, does not touch the `.vi`, and **does not close the active
project**; a read must not have side effects.

This is the call to make first, because the mapping you pass back in as operations is only knowable
from those listings. Measured: four listings in **1 358 ms**, against four separate calls before.

### The operations

`operationsJson` is a JSON **array**, applied in order.

| operation | what it does |
|---|---|
| `{"op":"conpane","pattern":4815}` | change the pane **pattern**, moving no terminal — so no caller has to change |
| `{"op":"retarget","from":"Old.vi","to":"New.vi","path":"C:\\dir\\New.vi"}` | point a subVI `Call` at a different subVI |
| `{"op":"placeLabels","place":"9001:130,9002:140","side":"auto","gap":20}` | move diagram comments onto the nodes they describe |

Three things the tool will not do for you, each of which is a real trap:

- **A wrong `conIdx` assignment is not repairable here.** `conpane` fixes the *pattern* half only.
  Moving terminals through the heap killed LabVIEW twice and the capability was removed rather than
  shipped; regenerate from AIXML instead. See `connector-pane-repair.md`.
- **A polymorphic retarget needs two entries**, one for the instance and one for the wrapper, or the
  diagram caption keeps naming NI's wrapper while the link points elsewhere.
- **The connector pane contract is yours to check.** A retarget binds the caller's existing wires to
  the new subVI's pane; check both with `lvai_connector_pane` first. `pylv_apply` reporting `ok`
  says nothing about whether the swap was sound — that is what the `verify` step's `callTargets`
  are for. **The symptom of a breach never mentions linking**: LabVIEW reports the *caller* as not
  executable, which reads as a broken caller rather than a mismatched pane.

### Naming the old and the new target

`from` takes the qualified name exactly as the inspect listing prints it. For a library-owned subVI
— which is most of a modern palette — that is a **path, not a name**:

```
NI_Gmath.lvlib:Error Function.vi
Caraya.lvlib:Assert.lvclass:Assert Equal Value_Variant.vi
Simple Error Handler.vi
```

The last segment alone is also accepted when only one link ends in it, so `Error Function.vi` works
and an ambiguous one is refused by name rather than guessed at.

Until 2026-08-27 the listing printed only the **first** segment — `NI_Gmath.lvlib` for a bundle that
called `Error Function.vi` three times — and then rejected the name off the diagram as "not a subVI
link in this bundle". Both halves of that misled: the listing named a library nobody had asked
about, and the rejection read as though the VI were not called at all.

`to` is always a plain **file name**. A library-owned new target is refused rather than half-written,
because the record's owning-library path cannot be derived from the name. Retargeting *off* a
library-owned placeholder *onto* a library-less VI is the supported direction, and it clears the
record's `VILSPathRef` — scoped to that one record, because two subVIs of the same library each
carry their own and a global edit would strip the library from the one you did not touch.

A malformed or unknown operation is refused **before the extract runs**, by name
(`operationsJson[0] has op 'conpain', which this build does not know`), so a typo costs a message
rather than a half-applied bundle.

Verified against LabVIEW 2026 on 2026-08-25:

| case | result |
|---|---|
| inspect mode on a generated VI | `ok true`, 4 steps, project untouched, **1 358 ms** |
| `conpane 4815` + verify | `ok true`, close → extract → conpane → rebuild → verify, **1 926 ms**; `lvai_connector_pane` then measured the VI as pattern 4815, "Nothing to change" |
| `retarget` + two `placeLabels` in one call | `ok true`, 6 steps, **3 404 ms**; LabVIEW's own export read `target="WriteWaveformsToCSV2.vi"` |
| `conpane 4815` on a VI holding `conIdx 15` | `ok false` at `conpane`, `pattern 4815 has no slot [15]`, **rebuild not run, `.vi` untouched, bundle kept** |

That last row is the one worth keeping: the refusal is correct — pattern 4815 has twelve slots, so
an assignment using slot 15 cannot live there — and the pipeline stopped in the right place.

## What is deliberately not here

**Parallel fan-out on NI's service.** Six generate calls issued together took 559 ms against 543 ms
one after another: LabVIEW serialises that work. This paragraph ruled it out for every backend until
2026-12-17; on pylabview `lvai_generate_vis` does it, above.

**A general "run these N tool calls" endpoint.** The value of these tools' answers is per-step and
specific — `Unsupported SubVI: …` names the target, `gatesNotChecked` names the gate,
`pattern 4815 has no slot [15]` names the slot. A generic batch would collapse all of that into one
opaque failure, which is a step backwards from calling the tools by hand.

## Retargeting into a SUBDIRECTORY works — measured, after a report that it does not

A session report of 2026-09-09 concluded that `retarget` with an absolute `path` into any folder
other than the caller's produces a dead link — `Error 1003, jedes Mal` over nine runs — and
proposed refusing the cross-folder case outright. **It does not reproduce, and the refusal was not
built.** The user's own account was the opposite: subdirectories are usable, and a target LabVIEW
can *find* is linked correctly.

The controlled run, 2026-09-09. `Caller.vi` calls a placeholder stub by bare name; two
byte-identical `Leaf.vi` copies exist, one beside the caller and one in `SubVIs\`; the stub is
retargeted at the SUBDIRECTORY copy with an absolute `path`:

| step | answer |
|---|---|
| baseline, caller → stub | `Execution:State` **1** (eIdle) |
| `pylv_apply` retarget → `SubVIs\Leaf.vi` | `ok: true`, `callTargets ["Leaf.vi"]`, `coercionDots 0`, `link records 2 (2 name + 2 path)` |
| caller after the retarget | `Execution:State` **1**, no `VI Linker Errors` |
| running the caller | `hello` → `hello [leaf]` |

The retarget wrote exactly the record shape the report blames — `2 name + 2 path` — and the caller
stayed executable and ran.

**And the resolution is by SEARCH, not only by the stored path.** Copied to a path LabVIEW had never
seen, with the subdirectory target renamed away and only the sibling `Leaf.vi` left beside the
caller, the caller still read `Execution:State` **1**: LabVIEW found the other copy by name. That is
the mechanism behind "wenn die VIs gefunden werden wird das auch korrekt verlinkt", and it means a
missing target does not automatically show up as a broken caller — a same-named VI anywhere LabVIEW
searches will satisfy the link, possibly the wrong one.

What this does NOT establish is why the reported build failed. Its caller was 43 kB with eight
subVIs against one here, so the difference may be scale, pane contracts, or something else entirely;
the failure was simply not reproduced at this size. **Do not refuse cross-folder retargets** — and
when one does go wrong, read `Execution:State` rather than inferring from `callTargets`, which was
green in both the reported failure and this success.
