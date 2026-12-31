# In-place edits of an existing VI: a numeric's representation, a primitive

Two edits of code that ALREADY EXISTS, made through VI Server so that nothing else changes:

| tool | what it does | helper |
|---|---|---|
| `lvai_set_representation` | changes the representation of numerics - front-panel controls and indicators, cluster elements, the fields of a typedef `.ctl`, block diagram constants - and saves the file | `scripts/lvai_set_representation.xml` |
| `lvai_replace_primitive` | replaces primitive nodes by another primitive, the IDE's right-click > Replace, and saves the VI | `scripts/lvai_replace_primitive.xml` |
| `lvai_delete_node` | deletes ONE node from a diagram, its chain bypassed on request, in the FILE (section 14) | `scripts/pylv-delete-node.py` |
| `lvai_insert_node` | puts ONE subVI or primitive into an existing wire, in the FILE (section 15) | `scripts/pylv-insert-node.py` |
| `lvai_edit_vi` | writes a whole AIXML edit into the original file and regenerates only where that is refused (section 17) | `scripts/pylv-edit-vi.py`, `scripts/aixml-pylabview/patch_edit.py` |

## 1. Why these are tools

The symptom came from a field project: a refactor of existing code on LabVIEW 2020 in which an
integer was widened from U16 to I32 across a typedef, constants, indicators and conversion
primitives. Nothing could do any of the four steps. An AIXML edit is a full regeneration - it
discards the front panel, the diagram layout and every typedef link of the VI
(`docs/keep-supplied-front-panel.md`, `docs/typedef-disconnect.md`) - `lvai_add_typedef_elements`
only appends, `lvai_set_constant` changes a value and not a type, and `lvai_swap_subvis` replaces
subVI calls and constants, not primitives. `docs/non-grpc-gaps.md` §6 listed the gap on 2026-11-20
with "nothing below is measured yet". This document is that measurement and what was built on it.

## 2. What was measured (LabVIEW 2026 32-bit, 2026-11-20)

Fixtures: a VI with `Raw` (I32) -> `To Unsigned Word Integer` -> `Add` with a constant `Offset`
(U16, 5) -> `Result` (U16); the same with the conversion inside a Case frame; a typedef cluster
`Limits.ctl` (`Max` U16, `Gain` DBL) with a VI whose panel carries a control bound to it; an enum
typedef. Every result is read from the SAVED FILE unless it says "in session".

### 2a. The `Representation` property is writable

`docs/vi-server-properties.tsv` lists `Representation` as `read`, like nearly everything - the
`access` column is not a capability (`docs/vi-server-reference.md`). In edit mode the property is
writable on `{LV.Numeric}` (a panel control or indicator) and on `{LV.NumericConstant}` (a diagram
constant; its own Class Name is `DigitalNumericConstant`).

It is an **enum of uint32**; a plain integer wired in coerces:

| representation | number | | representation | number |
|---|---|---|---|---|
| EXT | 0 | | U32 | 6 |
| DBL | 1 | | U16 | 7 |
| SGL | 2 | | U8 | 8 |
| I32 | 3 | | I64 | 12 |
| I16 | 4 | | U64 | 13 |
| I8 | 5 | | complex 9-11, fixed-point 14 | not measured, not offered |

- **Value and default survive** (`Raw` default 7: I32 -> I16 and -> DBL both kept 7; `Offset` 5
  kept 5), the wires stay, and the VI stays executable.
- **A sink of the old type gets a coercion dot, not a broken wire**: `Result` made I32 while `Add`
  still delivers U16 reads `Coercion Dot?` true on its terminal (in session).
- **`Traverse for GObjects.vi` reaches every numeric at any depth.** Class name `Numeric` on the
  front panel returns the elements inside clusters too - on the fixture `code, Result, code, Raw`,
  the `code` of both error clusters included - so a typedef's field is reached on the `.ctl`
  without walking `Controls[]`. On the diagram, `NumericConstant` finds a constant inside a Case
  frame, by its label, although `lvai_generate_vi` hides constant labels.
- **An out-of-range number is CLAMPED, not refused.** Writing 99 answered error 0, read back 14,
  and the saved control was `type="fixed" value=""` - fixed-point, default gone. The tool sends only
  the eleven numbers of the table.
- **An enum refuses a float**: error 1077 on the Property Node, representation unchanged. U8, U16
  and U32 are accepted and the items are kept.
- **The instance does not matter.** The same saved result with no project open, with a project
  active and a plain `Open VI Reference`, through `Project:Active Project` -> `Application`, and on
  the gRPC backend of the time (the AI add-on's instance; removed 2026-12-21).
- **No window opens and nothing is left unsaved**; the edited VI leaves memory on `Close Reference`.

### 2b. A typedef field, and its callers

Written on the `.ctl` exactly like a control (2a). `lvai_describe_ctl` afterwards: `Max: NumInt32`,
still a typedef.

| step | the caller `Uses Limits.vi` |
|---|---|
| `.ctl` saved, caller not loaded | byte-identical to before, still `cluster{uint16.Max,double.Gain}` |
| caller loaded (in session) | still bound (`Is Typedef?` 1, `Typedef:Path` the `.ctl`), `Max` reads I32, coercion dot at its U16 indicator, executable. **Both modification bitsets read 0** |
| caller loaded and `Save.Instrument` | file shows `cluster{int32.Max,double.Gain}`, the TypeDef record still names `Limits.ctl`, executable |

So a caller follows IN MEMORY ONLY, and nothing LabVIEW reports tells which callers need the save:
save every file that links the typedef. No project is needed for either step.

### 2c. `Replace` on a primitive

**`Style` is two different things.** The `Style` PROPERTY of `{LV.Node}` is a **string**, the
primitive's name (`To Long Integer`, `Add`, `Equal?`; a Case Structure answers `Case Structure`).
The `Style` INPUT of the `Replace` method is a **uint32** and takes the primitive's resource number
(1142 for To Long Integer - the composer's primResID). Wiring a donor node's `Style` property into
`Replace` does not compile: "the type of the source is string, the type of the sink is unsigned
long".

**`PaletteString` takes the name.** `{LV.Node}` `Replace` with `PaletteString` = `To Long Integer`,
`Style` and `Path` unwired, the `Replace` output unwired: the saved file shows `To Long Integer`
with both wires connected, executable - at the top level and inside a Case frame, over ActiveX with
and without a project, and on gRPC (removed 2026-12-21). An unknown name (or number) is **error 1054** and leaves the VI
untouched. The two traps of `Replace` on a subVI or constant hold here too: the reference is dead
afterwards (1055), so every reference is collected before the first `Replace` and nothing is read
from a node after it.

Class Names seen: `Function` for most, `Comparison` for Equal? / Not Equal? / Greater?, and
`IndexArray`, `BuildArray`, `Bundler` for those three - all reached through `{LV.Node}`.

**What survives depends on the shape:**

| replace | wires | result |
|---|---|---|
| To Unsigned Word Integer -> To Long Integer | both kept | executable |
| Add -> Subtract | all kept | executable |
| Increment -> Add | the input lands on `y`, `x` stays open | broken: "Add: Contains unwired or bad terminal" |
| Add -> Increment | the `y` wire survives, the `x` wire is left loose | broken: "Wire has loose ends". With `BD.Remove Bad Wires` it is executable and increments the CONSTANT instead of the input |

The last row is why neither tool removes bad wires: the repair turns a visible break into a VI that
runs and computes something else.

## 3. `lvai_set_representation`

```
lvai_set_representation filePath=<.vi or .ctl>
    controlsJson={"Result":"I32","Max":"I32"}   constantsJson={"Offset":"I32"}
    [projectPath=<.lvproj>] [saveCallers=true]
```

1. **Lists first** - a helper run with nothing to write and `save` false, which returns the label of
   every numeric. A label on no numeric is refused as `labelNotFound`, one on several (`code`
   exists in both error clusters) as `labelAmbiguous`, with the labels there are, before anything
   is written.
2. Reads the executability, copies the file to `%TEMP%\LabVIEWMCP\inplace-backup\` (`backupPath`).
3. **Writes** every request in ONE helper run, on ONE error chain (controls, then constants), then
   `Save.Instrument`: a write LabVIEW refuses stops the later writes and the save, so the file is
   as it was.
4. **One row per request** under `results`, and its `outcome` says what the chain allows it to
   claim: `written` (saved; `labviewReads` is LabVIEW's read-back, `fileType` what the saved file
   says - the AIXML export for a VI, with a cluster element read from its owner's type string, and
   `lvai_describe_ctl`'s reading for a `.ctl`), `refused` (the write LabVIEW rejected, with its
   `errorCode`), `notSaved` (written in memory before a refusal, dropped with it), `skipped` (after
   a refusal, never ran).
5. **A `.ctl` with `projectPath`**: every `.vi`/`.ctl`/`.vit`/`.vim` under the project's folder
   whose link records name the typedef's file is loaded and saved (`callersSaved`), `.ctl` files
   first - a typedef nested in another must be on disk before the VIs using that one.
6. Reads the executability again. A VI that was executable and is not now answers `ok: false` with
   LabVIEW's Error List.

Codes LabVIEW answered: **1077** an enum asked to become a float; **1082** a numeric inside a
control that is an INSTANCE of a typedef (its type is the typedef's - edit the `.ctl`; the file
stays unchanged and bound). The note names each.

What it gives up, and what is not measured:

- **Two helper runs instead of one** (list, then write): about a second, for a refusal that names
  what exists and for a call that is all or nothing.
- **The caller search is a heuristic by FILE NAME** (`ViFile.Links`): two typedefs of the same name
  in different folders are not told apart, so a caller of the other one is re-saved too - harmless
  but a file changed for nothing. A caller OUTSIDE the project's folder is not found.
- **A save by a newer LabVIEW than the project's pin rewrites the file in the newer version** -
  the target and every caller saved (`saveVersionCheck` appears on the answer then;
  `docs/save-version.md`).
- **With `projectPath` the project is left open and active**, as `lvai_add_typedef_elements` leaves
  it. The `.lvproj` was byte-identical after the call and after a close.
- **One backup folder per call that reaches the write step**, a call LabVIEW then refuses included.
  Nothing removes them.
- Measured since (§7, 2026-11-23): a strict typedef, a member VI of a class, several callers and a
  nested typedef in one `callersSaved`, a 20.0 file edited by 2026.
- Not measured: a typedef-bound constant, a class's private data control (`Replace` on its fields
  is refused with 1073, `docs/vi-server-reference.md`; use `lvai_add_class_field`), callers of a VI
  whose PANE control changed type, a file open in the IDE with unsaved edits of its own, complex and
  fixed-point representations, a map key.

## 4. `lvai_replace_primitive`

```
lvai_replace_primitive viPath=<.vi> from="To Unsigned Word Integer" to="To Long Integer"
    [occurrences="0,2"] [dryRun=true] [projectPath=<.lvproj>]
```

1. **Lists** the diagram's nodes by their `Style` (a helper run with `save` false). A `from` that no
   node carries is `primitiveNotFound`, with the names the diagram has. The names are the ones an
   AIXML export shows as `_name`, letter for letter (measured on eight primitives; the file escapes
   `&` as XML does, the tool takes the plain character: `Quotient & Remainder`).
2. `dryRun` stops here and answers `matches`: each node named `from` with its `index` and its
   `left`/`top` on its own diagram. `occurrences` takes those indices; omitted, every match is
   replaced. The order is the one `Traverse for GObjects.vi` returns - stable across runs, and NOT
   reading order: three `Add` nodes stacked at top 40, 79 and 118 were indices 2, 1 and 0.
   **Indices are valid for one call**: after a replace the remaining matches renumber.
3. Reads the executability, copies the file to `backupPath`, then one helper run replaces the chosen
   matches (`PaletteString` = `to`) on one error chain and saves.
4. **Verifies by listing the saved VI again**: `fromAfter` and `toAfter` must show the counts asked
   for. Reads the executability again; a VI this call broke answers `ok: false` with LabVIEW's
   errors, and `backupPath` holds the file as it was. Nothing is rolled back.

What it gives up, and what is not measured:

- **Three helper runs and two executability reads** per call instead of trusting the helper's own
  word, because nothing can be read from a node after `Replace`. Measured: 0.4 s warm, 2.7 s for
  the first call of a server (helper composed); a dry run 0.1-0.2 s.
- **A match is addressed by index and position, not by its uid in an AIXML export**: VI Server
  exposes nothing an export carries. Picking one of several needs the dry run and a look at
  `lvai_render_diagrams`.
- **A different shape breaks the VI and the tool saves it broken** (reported, backed up, not
  repaired) - see 2c for why bad wires are not removed.
- **`ok` means "as executable as before", not "same shape"**: `Multiply` -> `Quotient & Remainder`
  is ok true with the new second output unwired, and `Multiply` -> `Divide` on int32 leaves a
  coercion dot at an int32 sink.
- **With `projectPath` the project is left open**; one backup folder per call that reaches the
  replace step.
- Growable nodes and a structure, measured 2026-11-23 (§7): `Add` <-> `Compound Arithmetic` works;
  `Build Array`/`Bundle` swaps are saved broken like any other shape change; a While Loop -> For
  Loop is refused by LabVIEW (1154), file unchanged. Not measured: names in a non-English LabVIEW.
  The tool refuses none of these - it reports what LabVIEW answered.

## 5. Live check of the tools (LabVIEW 2026, branch build, 2026-11-20)

Driven over raw stdio (`scripts/mcp_drive.py`) against copies of the fixtures; every result checked
against the saved file by an independent read (export, `lvai_describe_ctl`, executability, md5).

| case | result |
|---|---|
| `Result` -> I32 and `Offset` -> I32 in one call | PASS: both in the file, value 5 kept, executable, backup holds the old file |
| a constant inside a Case frame -> DBL | PASS, the other constant untouched |
| refusals: missing label, `code` (twice), `FXP`, `constantsJson` on a `.ctl`, missing file, a good label beside a missing one | PASS: md5 and modification time of every file unchanged |
| typedef field without a project | PASS: `Max: NumInt32`, still a typedef, the caller byte-identical |
| typedef field with `projectPath` | PASS: `callersSaved` exactly the one caller; only it and the `.ctl` changed in the folder; caller still bound, coercion dot at its U16 indicator, executable |
| enum typedef -> U32; -> DBL | PASS: `UnitUInt32`, items kept; 1077, md5 unchanged |
| a good and a refused write in one call, both orders | PASS: file unchanged, the VI not in memory afterwards, a fresh load reads the old type |
| a numeric in a typedef INSTANCE | refused by LabVIEW, error 1082, file unchanged and still bound |
| dry run | PASS: one match with index and position; md5 and modification time unchanged |
| To Unsigned Word Integer -> To Long Integer, top level, in a Case frame, with `projectPath` | PASS: both wires, executable |
| three `Add`, `occurrences` "1", then the other two | PASS: exactly the node the dry run printed for that index |
| Increment -> Add | PASS as designed: ok false, executable 1 -> 0, "Add: Contains unwired or bad terminal"; the backup reads executable |
| unknown `from`; unknown `to`; `from` = `to`; `occurrences` out of range | PASS: `primitiveNotFound` with the node names; 1054; `badArguments`; files unchanged |
| Equal? -> Not Equal?, Multiply -> Divide, And -> Or | PASS, all wired, executable |

Wall clock: representation 3.5 s warm (10.8 s for the first call of a server, helper composed), a
typedef with one caller 3.4 s warm. No VI window, no unsaved VI, no dialog, nothing in LVAutoSave,
no helper blocking a later call (13 calls in one process).

**What the first build answered wrongly, and the fix** (each pinned by a test on the measured
values):

- A refused write read `labviewReads: "EXT"`: the helper's read-back takes its error in from the
  write, so after a refusal it answers 0, which is also EXT. The numeric was still U16. The
  read-back is served only for a chain that saved.
- A request AFTER a refused one carried that refusal's code as its own. It is `skipped` now, with
  no code.
- A request BEFORE a refused one read `"I32"` beside `saved: false` - true in memory for that
  instant only. It is `notSaved` now and claims nothing.
- A missing label was named `labelNotUnique`; the note after a clean replace said "same shape" for
  a primitive with an extra output; with `saveCallers: false` the note still advised `projectPath`.

The note after a clean replace named `Quotient & Remainder` on EVERY success in the second build;
it is general now.

## 6. LabVIEW 2020 (32-bit, branch build, 2026-11-20)

The version the report came from. Fixtures regenerated with LabVIEW 2020 running (the composer
writes 20.0), both helpers composed as 20.0 files and ran first try, pylabview backend over ActiveX
(2020 has no NI service).

| case | against 2026 |
|---|---|
| `Result` -> I32 and `Offset` -> I32 | same: both in the file, value 5 kept, executable |
| typedef field with `projectPath` | same: `callersSaved` exactly the caller, still bound, coercion dot, `.lvproj` unchanged |
| enum typedef -> U32; -> DBL | same: `UnitUInt32`; error 1077, file unchanged |
| a numeric in a typedef instance | same: error 1082 |
| dry run; To Unsigned Word Integer -> To Long Integer, top level and in a Case frame | same - **`PaletteString` takes the name in 2020 too**; the dry run printed the same positions |
| Increment -> Add | same verdict; LabVIEW 2020 words the error "Contains unwired or bad terminal" without the node's name in front |
| three `Add` with `occurrences` | same order and same node per index as on 2026 |
| unknown `to` | same: error 1054, file unchanged |

After every saving call the file still read 20.0.x: edited by LabVIEW 2020, a 2020 file stays one.
Wall clock: representation 0.4 s warm (9.0 s for the first call of a server), a replace 0.3 s, a
typedef with one caller 3.7 s. Also measured there, in a scratch helper: `Replace` with `Style` =
1142 as a uint32 works on 2020 as on 2026 - the route the tool does not need.

Not measured: a 2020 file edited through these tools by a NEWER LabVIEW (the save then writes the
newer version - `saveVersionCheck`, `docs/save-version.md`).

## 7. The cases §3 and §4 left open (LabVIEW 2026, main build, 2026-11-23)

Driven over raw stdio, every result checked against the saved file (export, `lvai_describe_ctl`,
`lvai_vi_terminals`, exec state, md5 of the files that should not change).

| case | result |
|---|---|
| a STRICT typedef field U16 -> I32 with `projectPath` | PASS: still a strict typedef, `Count: NumInt32`; `callersSaved` the one caller, still bound, pane `cluster{int32.Count,double.Gain}`, executable; nothing else changed |
| a CLASS member: two pane controls and a diagram constant U16 -> I32 | PASS in ONE call, with and without `projectPath` (without: `instance: own`); exec state 1 -> 1, the class terminals still dynamic, the `.lvclass` byte-identical |
| two callers and a NESTED typedef in one call | PASS: `Limits.ctl` with `projectPath` -> `callersSaved [Outer.ctl, Uses Limits B.vi, Uses Limits.vi, Uses Outer.vi]`, the outer typedef first; it keeps its `Limits` element as `TypeDef Limits.ctl` with `Max NumInt32`, all callers executable |
| the numeric written on the OUTER typedef's nested instance | error 1082, file unchanged (a backup folder is still made) |
| `Add` <-> `Compound Arithmetic` | `ok`, executable 1 -> 1, both inputs wired (`operation="Add"`) |
| `Build Array` -> `Bundle`; `Add` -> `Build Array` | replaced and SAVED BROKEN, `ok: false`, 1 -> 0: the inputs stay wired, the new output type no longer fits its sink - the documented verdict for a different shape |
| `While Loop` -> `For Loop` | the dry run lists the loop; the replace is refused by LabVIEW, error 1154, `saved: false`, file unchanged |
| a 20.0 VI / `.ctl` edited by LabVIEW 2026 | every saved file is 26.0 afterwards, executable; `saveVersionCheck` names the VI or `.ctl` with `was 20.0` |

Found by the last row: the CALLER the typedef call re-saved (20.0 -> 26.0) was missing from
`saveVersionCheck` - the check reads versions only of the files a call NAMES. Fixed the same day:
the tool reads each caller's version before it saves it and hands it to the check
(`SaveVersions.VersionsBeforeKey`), which reports it and takes the hand-over out of the answer.
Closing that unpinned 20.0 project in 2026 rewrote the `.lvproj` as 26.0 (`projectRewrite`,
`docs/save-version.md` §3). Wall clock: a VI about 1 s, a typedef with callers 4-7 s, a replace
0.5 s.

## 8. A field report: broken before, and a map constant emptied (LabVIEW 2020, 2026-11-24)

A maintenance edit of existing code on LabVIEW 2020 32-bit (U16 -> I32 conversions and indicators,
seven `lvai_replace_primitive` and four `lvai_set_representation` calls) reported three things the
tools did not see:

- **A typedef field changed on the `.ctl` EMPTIED a caller's map constant** whose value type is that
  typedef's cluster. The call answered `ok: true`, saved the callers, and every caller stayed
  executable - the code then returned default values everywhere, and only the project's own golden
  tests caught it. The same loss had happened to a manual IDE edit the day before. **Read from the
  saved files** (pylabview, the caller before and right after the call): the map constant's
  `ConstValue` went from 6 entries (`00000006 0064 000A 4054...`) to `0000000000`; an ARRAY
  constant of the same typedef cluster in the same VI kept its 6 rows, the changed field widened
  (`000A` -> `0000000A`). So it is the map, not typedef constants in general.
- **`lvai_replace_primitive` saved into a VI that was already broken** and answered
  `execStateBefore: 0, execStateAfter: 0, ok: true`: the verdict compared only executable-before
  with broken-after.
- The broken state there was LabVIEW 2020's "LabVIEW cannot update from type definition without
  incorrectly preserving default values", on a VI whose callers all broke with it. The IDE's
  right-click > **Review and Update from Type Def** repaired it and kept the data. The cause was not
  found; whether it is the load-time form of the first item is not measured.

What changed (pinned by tests on those shapes):

1. **Both tools refuse a VI that is NOT EXECUTABLE before the call** (`brokenBefore`, with
   LabVIEW's errors per file; nothing written, no backup made) unless `allowBroken` is true. With
   `allowBroken` the answer carries `brokenBefore: true` and the errors after the edit. When an
   error is the "update from type definition" text, the refusal names the IDE command.
2. **`lvai_set_representation` on a `.ctl` with `projectPath`** finds the callers BEFORE the write,
   reads each caller VI's executability, and refuses the same way when one is broken already. Each
   caller is copied to `callerBackups` (its path under the project's folder kept, so two
   same-named callers do not collide) before anything is written.
3. The description says that a typedef change empties a caller's map constant, and that a map's
   key and value types are not reached.

What this gives up: one executability read per caller VI (about 0.3-1 s each), and a broken VI can
no longer be edited without saying so.

Live check of the branch build (LabVIEW 2020, 2026-11-24, copies of the field project):

| case | result |
|---|---|
| the commit that loaded broken in the morning | loads EXECUTABLE now (state 1, no linker errors) - the morning's break was LabVIEW's state, not the files |
| a VI broken on purpose (`To Long Integer` -> `Add`), then another replace | `brokenBefore` with LabVIEW's error, file unchanged (md5 and mtime), 0.5 s |
| the same with `allowBroken` | saved, `brokenBefore: true`, `execStateBefore/After` 0/0, errors listed |
| the typedef field U16 -> I32 with `projectPath` | ok, the same 4 callers saved, each in `callerBackups` at its project-relative path and byte-identical to the caller before the call |
| the map constant after it (pylabview) | emptied again: `000000060064000A...` -> `0000000000`; the array constant beside it kept 6 rows, widened |
| `lvai_vis_in_memory` | `labview: {release 2020, bits 32, pid, chosenBy running}` |

The live run showed the map warning only in the description; the success note of a typedef change
now says it too.

**Deliberately NOT built: a check of the constants' data before and after.** It would catch the
wipe directly, but needs a pylabview read of every caller twice and a parser for flattened map
data - a lot of tool for one LabVIEW defect. Callers are NOT re-read for executability after the
save either: it would not have seen this wipe (the callers stayed executable). The backups make
the loss recoverable; the description tells the agent to run the callers' tests.

## 9. Several files, and a VI's callers (2026-11-27, DosingLine)

An agent widened `Flow` from U16 to I32 in four VIs of one library (three private subVIs and the
GUI that calls them), in a project pinned to 20.0. Every file kept 20.0, and the run showed three
gaps, closed that day:

- **One call per file.** Four VIs cost four model turns, each re-opening the project. `editsJson`
  takes them in one call: `[{"filePath":..,"controls":{"Flow":"I32"}},..]`; the first failure
  stops the batch, the files before it stay written, `edits` holds each file's full answer.
- **A VI's callers were left unsaved.** A changed pane numeric changes the call nodes of the VI's
  callers in memory; only a `.ctl`'s callers were saved. The agent was safe only because it
  edited the caller as well - an unsaved VI is what raises the modal "Save changes?" on a close.
  With `projectPath`, a `.vi` whose FRONT-PANEL numerics change now has its callers saved the same
  way (`callersSaved`, backed up first); a change of constants only touches no caller.
- **No version on a clean answer.** Both tools now answer `savedAs`, the saved file's version, so
  an agent in a pinned project needs no `lvai_save_for_previous dryRun` to see the pin was kept.

Not measured yet against LabVIEW: the batch and the caller save of a `.vi` (unit tests cover the
argument parsing; the caller save takes the `.ctl` route measured in §3).

## 10. A regeneration keeps the icon, the typedef bindings and the descriptions (2026-11-29)

An Actor Framework build (request of 2026-11-28, point 9) reported that every edit is a full
regeneration that "loses diagram layout and the icon, drops typedef bindings on panes". Three
things change that, all measured on LabVIEW 2026 with `Use Config.vi` (a `Config.ctl` control,
indicator and constant, all bound) and `Use Jobs.vi` (a queue-refnum typedef on its pane):

- **The icon.** `lvai_generate_vi` over an EXISTING VI, with no `icon` given, reads the old 32x32
  icon out of the file with pylabview before it is overwritten and puts it back with
  `lvai_set_vi_icon`'s image route (`keptFromPreviousVi`). pylabview paints icl8 index 0 as
  `F1F1F1` where LabVIEW means white; set back as it was, LabVIEW stored `DDDDDD` and 626 background
  pixels came back darker, so `F1F1F1` is written as white (`IconImage.WritePylabviewIcl8AsLabview`).
  After that the icon came back pixel-identical in icl8, icl4 and the 1-bit ICON. LabVIEW's blank
  default (the composer skeleton's icon) is not kept: such a VI gets a derived one as before.
  With `measureDiagram: false` too since 2026-12-16 (issue #244): until then the old icon was read
  only when the diagram was measured, and a library member regenerated that way came back blank with
  no word about it. No NEW icon is drawn there. An icon that could not be read is `iconNotKept`.
- **The bindings.** The reader writes `ctl="<.ctl>"` on every exported Control, Indicator and
  labelled Constant that is a typedef instance in the file (constants SHARING a label too since 2026-12-25; until
  then those were left out and an edit de-linked them in silence): a TDCC link's
  `LinkOffsetList` names the uids of the objects bound to it (0x78 = 120, the uid the export
  writes), its `LinkSavePathRef` the file, relative to the VI. Export, edit, generate: all three
  instances were TDCC-linked to `Config.ctl` again, and a second export wrote the same `ctl=`.
- **The descriptions.** `{LV.Control} Replace` - the step that binds - dropped the control's
  description; the replace helper (`scripts/lvai_replace_image_display.xml`) now reads it before and
  writes it onto the new control (cast with To More Specific Class - the Replace output is not
  typed Control, and writing on it broke the helper). Measured: the description an edit gave
  `Config in` survived the regeneration.
- **The connector pane PATTERN, since 2026-12-17 (issue #251).** AIXML has no attribute for it; the
  reader names it after `</VI>` (`<?lvmcp pane="4815"?>`), so an exported document kept it, and one
  written by hand came out on the station's `DefaultConPane`. The report's case, repeated on
  LabVIEW 2026: `Pass Through.vi` on 4815 (x 11, error in 8, x out 3, error out 0), its caller
  executable; generated again from the SAME document without `panePattern`, it became 4833 and the
  caller "Bad linkage to subVI", while the answer advised re-indexing the terminals - which would
  have broken the caller a second time. Now the old pattern is read from the file in the same
  extraction as the icon and composed in (`panePatternKept: 4815`): the caller stayed at state 1 and
  ran, 2.5 in, 2.5 out. A pattern the document or the call names wins. A pattern that changes all
  the same - asked for, or a conIdx past the old pattern's slots - is `panePatternChanged` with
  `from`, `to` and `possibleCallers` (measured: 4815 -> 4833 on request, the caller at state 0 and
  named), and an unreadable one `panePatternNotRead`. A pane that was TURNED is composed upright and
  reported as changed (`wasRotated`; measured the same day on a copy of NI's `Color to RGB.vi`, 4808
  flipped: its caller went to state 0, and ran again once regenerated). For an
  overwritten VI the failed `connectorPane` step no longer says to write the corrected conIdx
  values; `paneCallers` names who would break. (The grpc route, removed 2026-12-21, only reported the
  change.)

**Not kept: the diagram layout.** The nodes are new objects; our layout engine lays them out
again, and since 2026-11-29 a layout that loses a wire is rolled back (`wiresLost`).

## 11. `lvai_set_constant` writes the FILE (2026-12-05)

**The default route writes the constant into the VI with no LabVIEW** (`route: "file"`); `route:
"labview"` is VI Server's `Value` write, unchanged (`docs/cold-build-typedef-gdevcon.md` §7). The
tool still finds the constant and its type in an export (the pylabview reader, no LabVIEW) and
verifies from a fresh export after the write.

What a constant IS in the file, measured that day on `Const Probe.vi` - seven labelled constants
(int32, double, bool, string, enum `uint16{Off,On,Auto}`, `array{string}`,
`cluster{int32.id,string.tag}`), composed into a project pinned to 20.0
(`C:\Temp\LVMCP_SetConst_20261205`) - by a diff of the VI before and after the LabVIEW route set
all seven: each constant's `ConstValue` in the diagram heap (big-endian flattened data) and DISPLAY
CACHES only - the box grown to the new text, a boolean's image index (`multiCosm` `index`), an
enum's shown item (`index` of the ring text part). Everything else in the diff was the resave
(TypeIDs renumbered, `objFlags`, `fontid` of the panel terminals). LabVIEW draws a constant from its
data: the composed enum carries no shown-item index and is drawn `On`.

So `scripts/pylv-set-constant.py` writes the composer's bytes for the AIXML literal (`const_value`)
and refits a numeric or string box as the composer sizes a new constant (label shown for the fit,
hidden again, left edge kept); compiled code is stripped, the VI rebuilt beside itself and copied
over it. Measured against the LabVIEW route on the same values:

| | file route | LabVIEW route |
|---|---|---|
| `ConstValue` of all seven | byte-identical to the LabVIEW route's | - |
| save version | 20.0 kept, no `saveVersionCheck` | the running version |
| run afterwards | `12345`, `2.25`, `True`, `longer text here`, `Auto`, `[x,y,z]`, `{42, hello}` | the same |
| drawn | like the LabVIEW route's (rendered by LabVIEW) | - |
| time per constant | 0.6 s | 0.4 s with LabVIEW running and the helper cached |

`ConstValue` ALONE also runs, but LabVIEW autosizes such a box on load to the LEFT (the right edge
kept) - hence the refit. An array or cluster box is not refitted by the script; LabVIEW sized both
on load as its own write had.

Two differences of the composer's literal reading are bridged in the tool: a fraction into an
integer constant is ROUNDED to even (VI Server coerces so - the composer truncates), reported as
`roundedTo` (`2.5` -> `2`); and a plain string is passed as it stands (the composer would undo
AIXML's `\XX` escapes in it). A VI LabVIEW holds in memory is refused (`viInMemory`): its next save
would write the old value back.

The verdict compared an exported string wrongly on BOTH routes until that day: an export doubles a
backslash in a value (`C:\\5C` is `C:\5C`, NI's spelling), and the comparison undid only `\XX` - a
string with a backslash never verified. Fixed in `ConstantTools.Unescape`.

Fixtures and tests: `tests/LabVIEWMCP.Tests/Fixtures/constants/` (the probe and LabVIEW's write of
it), `Tools/ConstantFileRouteTests.cs`.

## 12. `lvai_set_representation` writes the FILE (2026-12-06)

**The default route writes the representation into the VI with no LabVIEW** (`route: "file"` in
the answer) wherever it can judge the edit, and hands everything else to the VI Server route of §2
(`route: "labview"`, `fileRouteSkipped` naming why). `route: "file"` refuses instead of handing
over (`fileRouteRefused`); `route: "labview"` is §2 alone. Until that day every call went through
LabVIEW and saved the running version.

**How it was measured.** A probe (`Rep Probe.vi`: U16 `a` -> U16 indicator `r`, unwired U16 `u`,
I32 `p` -> `Add` with a constant -> `s`, U16 constant `k` -> U16 indicator `kk`) and the subVI
caller of §4a of `docs/typedef-constants.md` (`Caller2.vi`/`Sub2.vi`) were resaved by LabVIEW 2026
unchanged and then edited by LabVIEW's own route, one edit per copy; each result was extracted and
diffed against the resave. 17 edits: controls to I32, DBL, SGL, I64, U8; indicators to I32 (dot
set; dot cleared); constants to I32, DBL, SGL, I64, U8, DBL then back to U16 (identical to the
start); DBL to SGL on a constant and a control; a constant into a subVI's double input made DBL; a
caller's indicator whose type the callee's terminal shared; and `p` into `Add`.

**What LabVIEW changes**, and `scripts/pylv-set-representation.py` therefore writes:

| what | where | rule as measured |
|---|---|---|
| the type | VCTP | LabVIEW REBUILDS the table on every save: the consolidated types walked in index order, each registered children first, identical types merged. A rebuild by that rule reproduced the flat list of all 17 saved files. So a type the object shared with another (the caller's `y` and Sub2's `y`, both `NumFloat64 "y"`) is SPLIT - a new flat type, every later flat id renumbered - and one that now equals another is MERGED (`x` made DBL folded into Sub2's `x`). The consolidated (heap) ids do not move |
| the BDPW salt | `Password SaltFlatTypeID` | follows its flat type through the renumbering (12 -> 13) |
| the pane | the VI's own CONP and CPC2 Function types | the slot of a pane control carries the new type; slot 0 has no `conNum` in the file, the wrapper's `0x10000` says it is on the pane |
| range | a control's `StdNumMin/Max/Inc` | the new type's full range (`-inf`/`inf` for floating point) - what `adapt_numeric` writes |
| format | a control's number format | changed only between integer and floating point: `%.0f` <-> `%#_g`; U16 -> I32 and DBL -> SGL keep it |
| format, colour | a constant's number format and its `multiCosm`/`cosm` colour | only between integer and floating point: `%.0f`/`000000FF` <-> DBL `%#_13g`, SGL `%#_6g`/`00FF7F00`; DBL -> SGL kept `%#_13g`, and a composed `%#_g` too |
| value | a control's `DefaultData`, a constant's `ConstValue` | the same number in the new type, encoded as the composer encodes a new one (7 as SGL is `40E00000`; 0 writes no DefaultData) |
| coercion dot | each sink's term `objFlags` 0x40000 and its dco's `dsw` 2048 | set where the source's and the sink's types now differ, cleared where they agree - an indicator's fPDCO and a subVI input's iUseDCO alike |
| the wire | `signal` `state` 0x10, `lastSignalKind` | 0x10 while any sink on it is coerced; the low byte of the kind is the SOURCE's type code (0x103 I32, 0x10A DBL; a constant's wire 0x41..) |
| in-place hint | CONP slot `Flags` 0x0400 \| partner slot | for an output wired straight from a pane control: the hint LabVIEW's compile AT LOAD computed, i.e. from the state BEFORE the edit - `Rep A.vi` (a I32 -> r U16) kept 0x0D00 from the U16 state it was loaded in; making `r` I32 then saved 0x0900 |
| the VI | `Instrument` | `InStBit13` 1, a new `Signature`; a new RTSG `Guid` |

**Not reproduced:** `Field50Hash` and `Field78Hash` of the LVSR `Unknown` record change with every
edit; they are MD5s of input we do not know, and the composer never wrote them either (LabVIEW
loads its files). The tests and the measurement leave these, the random Signature and Guid, and the
section name out of the comparison.

**Measured result:** for all 16 edits the file route takes, the main catalogue, front-panel heap
and diagram heap of the file route's VI were IDENTICAL to LabVIEW's save but for those fields; the
file route's VIs load executable and run (`a` 7 -> `r` 7, `k` 5 as SGL -> `kk` 5). On a project
pinned to 20.0 (`Const Probe.vi`) the file came out at 20.0 with no `saveVersionCheck`, where
LabVIEW's route wrote 26.0 (and rewrote all of a composer-written file - no byte comparison is
possible there).

**What the file route refuses** (`fileRouteSkipped.reason`; LabVIEW's route then runs):

| reason | why |
|---|---|
| `typePropagates` | the wire reaches anything but an indicator or a subVI input - `p` into `Add` made Add's output DBL, its other input coerced (`dsw` 4096 -> 5120 on a prim input) and its indicator dotted: types LabVIEW derives through the node |
| `notPlainNumeric`, `clusterElement`, `representationNotSupported`, `typedefFile` | an enum or ring, a cluster element, a typedef instance, EXT or complex, a `.ctl` |
| `customFormat`, `customRange` | a format or data range of the object's own where LabVIEW's change was measured on defaults only (a kind change), or any custom range |
| `valueNotRepresentable` | a value the new type cannot hold exactly (VI Server coerces it; how, is not measured) |
| `typeShared` | the object shares a heap type id with another object |
| `callersToSave` | `projectPath` with `saveCallers` and files that link this one - they are saved through LabVIEW |
| `viInMemory` | LabVIEW holds the VI; its next save would write the old type back |
| `dataSpace` | the VI carries a DFDS block |

The file route does not read executability (no LabVIEW) - `lvai_exec_state` does; `brokenBefore`
and `allowBroken` apply to LabVIEW's route. A backup is kept (`backupPath`).

Fixtures and tests: `tests/LabVIEWMCP.Tests/Fixtures/representation/` (LabVIEW's saves: the probe,
`a` to I32, `k` to DBL, `r` to I32 after that, the caller's `y` to I32),
`Tools/RepresentationFileRouteTests.cs` - removing the dots from the script fails all four
comparisons.

## 13. `lvai_replace_primitive` writes the FILE (2026-12-06)

**The default route replaces a primitive inside the VI with no LabVIEW** (`route: "file"` in the
answer) for a pair whose result it knows, and hands everything else to the VI Server route of §4
(`route: "labview"`, `fileRouteSkipped` naming why). `route: "file"` refuses instead of handing
over (`fileRouteRefused`); `route: "labview"` is §4 alone. Until that day every call went through
LabVIEW and saved the running version - a VI of a project pinned to 20.0 came out 26.0.

**How it was measured.** A probe (`x`, `y` DBL into `Add`, `Greater?` and `To Unsigned Word
Integer`, each into an indicator) was composed, its `Greater?` replaced by LabVIEW (`Base.vi`), and
three copies of Base edited by LabVIEW's route: `Add` -> `Subtract`, `Less?` -> `Greater Or Equal?`,
`To Unsigned Word Integer` -> `To Long Integer`. Each was extracted and diffed against Base.

**What LabVIEW changes.** It inserts a NEW prim node with fresh uids at the FRONT of the diagram's
node list and the z-order, and drops the old one. The new node differs from the old in two fields
only: `primResID` (1050 -> 1051, 1111 -> 1103) and `primIndex`, on the node AND on every terminal's
dco (103 -> 104, 114 -> 110). Bounds, termBounds, dco classes and their other fields (an
`overridableParm`'s `dcoFiller`, `inplace`, ...) stay as they were. The rest of the diff follows
from the node's new place - the type table renumbered by node order - or is compile output
(`shortCount`, `clumpNum`) and the VI's `Instrument` Signature and RTSG Guid. The conversion also
changed the output's type and dotted its U16 indicator (`state` 1 -> 17): a type LabVIEW derives.

So `scripts/pylv-replace-primitive.py` patches `primResID` and every `primIndex` of the matched
nodes IN PLACE - uids, node order and types kept - and writes `InStBit13`, a new Signature and
Guid; compiled code is stripped and the VI rebuilt over itself, after a listing of the REBUILT file
shows the counts asked for (`fromAfter`, `toAfter`; otherwise nothing is written). The new
`primIndex` comes from the harvested part of the target (`aixml-pylabview/parts/prim__<rid>.xml`).

**Which pairs it takes**: both primitives in one FAMILY, the two parts with the same terminal layout
(count, dco class, parmIndex, termBounds) and the node with that layout too, and every terminal of
a type the family takes alike:

| family | primitives | terminal types |
|---|---|---|
| arithmetic | Add, Subtract, Multiply | plain numerics - no timestamp (ts - ts is DBL), no unit (Multiply combines units) |
| incrementDecrement | Increment, Decrement | plain numerics |
| ordering | Greater?, Less?, Greater Or Equal?, Less Or Equal? | numeric, boolean, string |
| equality | Equal?, Not Equal? | numeric, boolean, string - apart from ordering, since they also take refnums |
| compareToZero | Greater Than 0? ... Not Equal To 0? | numeric, boolean (Equal To 0? carries no primIndex and pairs with none) |
| logic | And, Or, Exclusive Or, Not And, Not Or, Not Exclusive Or | boolean, integers. And, Exclusive Or, Not And and Not Exclusive Or pair; Or (10-pixel terminals) and Not Or (one 25 high) pair with none |

**What the file route refuses** (`fileRouteSkipped.reason`): `dryRun`; `fileKind` (a `.vim`);
`occurrences` (unreadable); `unknownPrimitive`; `primitiveNotFound`; `notOneFamily` (a conversion,
Add -> Divide); `shapeDiffers`; `termTypes`; `occurrenceRange`; `occurrenceOrder` - `occurrences`
picking SOME of several matches, because LabVIEW's traversal order is not heap order: the dry run
listed two `Add` nodes as (159, 100), (104, 120) that stand in the heap the other way round (and 6
pixels up and left: LabVIEW's position is not the node's `bounds`); `viInMemory`; `noDonor`.

**Measured result** (branch build, LabVIEW 2026, 2026-12-06): on Base, `Add` -> `Subtract` and
`Less?` -> `Greater Or Equal?` gave, node by node, the same primitives, primIndex, dco classes,
termBounds and wires as LabVIEW's saves. On a probe composed into a project pinned to 20.0
(`Prim File.vi`: two Add in a chain, Greater?, two And in a chain) three file-route calls replaced
2 Add, 1 Greater? and 2 And, each 0.4-0.5 s with no LabVIEW; the VI stayed 20.0, `lvai_exec_state`
read 1, and a run gave the new answers (x 5, y 3: sum (5-3)-3 = -1, `Less?` false; a false, b true:
Exclusive Or chain true where And gave false). Exclusive Or -> Or and `occurrences` "1" of two
were refused with `route: "file"`, the file unchanged.

The file route does not read executability (no LabVIEW); a pair it takes keeps every wire and type,
so a VI executable before is executable after - `lvai_exec_state` confirms it. `brokenBefore` and
`allowBroken` apply to LabVIEW's route. A backup is kept (`backupPath`).

Fixtures and tests: `tests/LabVIEWMCP.Tests/Fixtures/replace-primitive/` (`Base.vi`, LabVIEW's
`Swap1.vi` and `Swap3.vi`, the 20.0 `Prim File 20.vi`), `Tools/ReplacePrimitiveFileRouteTests.cs`.

## 14. `lvai_delete_node`: one node out, in the FILE (2026-12-15)

**The gap** (report of 2026-12-14, items 1 and 2): nothing deleted a single node of an existing VI
- `lvai_swap_subvis` with an empty target is `badArguments`, `lvai_af_remove_hook` takes AF
overrides only - and nothing put a subVI into an error chain: `lvai_graft_diagram replaceDiagram`
did it by rebuilding the whole diagram, every uid new and everything laid out again, which a DQMH
`Main.vi` cannot afford. Both edits are now written into the file by pylabview, with no LabVIEW,
in `scripts/aixml-pylabview/heap_edit.py`.

**What the heap holds** (pylabview's BDHb XML, read off LabVIEW 2026's own saves):

- a diagram (`class="diag"`) has a `zPlaneList`, a `nodeList` and a `signalList`. An object is
  written IN FULL where the serialiser meets it first and as a bare `<SL__arrayElement uid=".."/>`
  everywhere after. LabVIEW's save writes a node in full in `zPlaneList` and refers to it from
  `nodeList`; the composer does it the other way round. Both load. An edit finds both by uid.
- a node's terminals are `term` objects in its `termList`, each with a `dco` naming its own heap
  type (`typeDesc TypeID(n)`); a subVI node also names its pane type (`connectorTM`).
- a WIRE is a `signal`: a `termList` of term uids, the SOURCE first, a `compressedWireTable` (its
  route, `wire_route.py`), `state` and `lastSignalKind`. A fan-out is one signal with several sinks.
- a CONSTANT is a `term` in the diagram's own `sRN` (self-reference node) termList with a
  `bDConstDCO`, referred to from `zPlaneList`.
- a subVI node is named BY UID in its link record: `IUVI` in `LIbd/BDHP`, `<LinkOffsetList>` holding
  `0x035C` (uid 860; written zero-padded to four digits). The record IS the call's target. `LIvi`
  holds one `VIVI` per callee VI, with no offsets.
- `BDEx` is a big-endian count and one 4-byte entry per `LIbd` record (`docs/typedef-constants.md`
  §3c). A count that is neither 0 nor the record count is "VI has an error of type 200" on load -
  measured again here: the first delete kept 3 entries beside 2 records and LabVIEW refused the
  VI with exactly that text.
- heap type ids are numbered in serialisation order and map to the consolidated list through
  `DTHP`'s `TypeDescSlice` (`IndexShift`, `Count`); the heap's slice ENDS the consolidated list in
  every file read. `MUID` holds the largest uid.

**The delete** removes the node's definition and every reference to it; each wire it sourced; the
node's sinks from the wires that fed it (a wire left with one end goes); its link records and the
`VIVI` of a callee no other call names; the removed records' `BDEx` entries. A comment anchored to
the node is detached (`commentsDetached`). Its heap types are LEFT as orphans.

`bypass` keeps a chain closed. For each pair (input, output), the wire into the input keeps its
source and its other sinks, and gains every sink of the output's wire, which goes. Both terminals
must carry one type (`bypassTypesDiffer`). With "auto" the tool finds the pairs itself:

- `X in` pairs with `X out`, and `error in (no error)` with `error out`.
- A NUMBERED input pairs too: Merge Errors' `error in 1 (no error)` with `error out` (2026-12-15).
  Until then "auto" found no pair on a Merge Errors (PCTests, GapTests2).
- Two wired inputs onto one output are refused (`bypassAmbiguous`): the output's sinks would get
  two sources. Name the pair with `bypass: [[input, output]]`.
- So are wired inputs that SHARE one name, also when named explicitly (`bypassAmbiguous`). The
  Merge Errors PRIMITIVE grows by `error in`, `error in`, ... On PCTests' PC Main (four wired)
  "auto" bypassed one of them in a dry run and would have dropped the other three sources
  (`wiresRemoved: 4`), because the terminals were collected by name. Measured live on
  2026-12-15. The Merge Errors SUBVI (`error in 1 (no error)`) with one wired input pairs, and
  was inserted, then deleted with "auto", `execState` 1 after each.

`deleteConstants` also removes a constant whose only wire fed the node.

Refused:
- A structure (`structureNotSupported`, naming its kind). Until 2026-12-15 a structure's uid
  answered `nodeNotFound`, which reads as a wrong uid.
- Any other element that is not a node: a control, indicator, constant or tunnel (`notANode`).
- A node that belongs to a structure (`partOfStructure`, §14c): an Event Data Node or Event
  Filter Node, an In Place Element Structure's border node, a Feedback Node. Until 2026-12-15
  this list said an Event Data Node is in no `nodeList`. It is in one, and the stress sweep
  deleted 142 of them; LabVIEW logged `Insane Event Data Node`.
- A node kind the stress sweep has not loaded (`nodeKindNotMeasured`, §14b).
- A terminal not wired, or named in the wrong direction.
- An ambiguous name.

**Measured** (LabVIEW 2026, 2026-12-15; probe VIs composed, then saved by LabVIEW over ActiveX):

| VI | edit | result |
|---|---|---|
| `ChainC.vi` (error in -> A -> C -> B -> error out), LabVIEW's save | delete C, bypass auto | `execState` 1. LabVIEW's resave of the edited file differs from it ONLY in the heap type ids (the 17 orphans compacted), `shortCount`, `BDSE`'s size estimate and `InStBit13` - every signal, table and position identical, so LabVIEW repaired no wire. Its wiring equals LabVIEW's own `Chain.vi` |
| DQMH `Main.vi` (ATM cold build 10), 79 KB | delete `Module Did Init.vi` in a case frame, bypass auto, deleteConstants | `execState` 1; `Synchronize Caller Events.vi`'s error out now feeds the frame's tunnel; the `Initialized?` constant gone; IUVI and VIVI gone, BDEx 39 -> 38; every other node's bounds unchanged |
| the same | delete `Status Updated.vi` (error in/out unwired there) with bypass | refused `bypassNotWired` - the reader names unwired pane terminals too, so `terminals()` keeps only wired ones |

What was NOT measured: LabVIEW's OWN delete (Edit > Delete) of the same node, to compare files -
no VI Server route was driven for it (`lvai_af_remove_hook`'s helper needs an AF class). The
reference is LabVIEW's load and resave of the edited file, plus LabVIEW's save of the VI without
the node. Unmeasured: deleting a node whose output feeds a tunnel that other frames also feed (the
tunnel keeps its other frames' wires; this frame's is left unwired, `sinksLeftUnwired`).

### 14a. A node LINKED to a control: the panel counts it (measured 2026-12-15)

A Property or Invoke Node LINKED to a front-panel object carries `<ddo uid="N"/>`. Such a node is
created with Create > Property Node on a control, and an export writes it as `link="Numeric"`.
`N` is a uid in the PANEL heap: the control's ddo, or the pane (`paneHierarchy`).

That panel object COUNTS its linked nodes, in the `hGrowNodeListLength` of the annex part in
its `partsList`.

- **Measured on 512 VIs:** the stress corpus (NI examples, the ATM DQMH build, GapTests,
  PCTests) has 21 linked objects, and every count equals the number of `propNode`/`invokeNode`
  linked to it. A control reference constant (`ctlRefConst`) also names its control by `ddo`,
  but it is NOT counted (Caller B's `event log`: 4 Invoke Nodes, 1 reference constant, count 4).
- **LabVIEW's own delete** counts it down. Measured with VI Scripting `Delete` and
  `Save.Instrument` on `Handling Mouse Wheel Events.vi`: the Picture control's count went 2 -> 1,
  and the rest of the panel changed only in font metrics.
- **`lvai_delete_node` did not count it down** until that day. The stress sweep deleted
  `Append String` from Caller B's `Actor Core.vi`. Loading the result hung LabVIEW for 326 s and
  then ended the process. Loaded alone, the same file ended LabVIEW within 2 s. There was no
  crash dump; NI's log has `fpsane.cpp(1140) : DWarn ... Fatal insanity (0x00000004)` naming the
  VI.

Now:

- The delete counts the linked object down (`panelLinkCounted`, the panel uid).
- A count it cannot find is refused (`panelLinkUnknown`).
- The check after the rebuild compares every panel object's count with the diagram, for every
  edit.

Fixture: `Fixtures/diagram-edit/linked` holds a composed VI and LabVIEW's own delete of it. Test:
`test_diagram_edit.py` `PanelLinked`. The rule and the sweep are in
`experiments/diagram-edit-sweep/` (`hgrow_rule.py`, `sweep.py`, `load.ps1`, `analyze.py`).

**Two more counts on the panel**, found the same day by the same sweep. Each ended LabVIEW on load
until the delete counted it down:

- **A control reference constant** linked to a control (`ctlRefConst` with `<ddo uid=.../>`) is
  counted in the annex's `refListLength`, not in `hGrowNodeListLength`. In the corpus 17 of 19
  agree (`reflist_rule.py`). The other 2 are VIs our composer wrote: their annex has no
  `refListLength`, and LabVIEW loads them. A delete there counts nothing down.
- **A local variable** (a `gRef` with no `connectorTM`; a global has one) is counted on its
  control's `fPDCO`:
  - `termListLength` is 1 plus the number of locals, and `objFlags` bit 64 is set while there is
    at least one. All 41 locals in 512 VIs agree (`locals_rule.py`).
  - A local names its control by `paramIdx`, an index into the panel's `ddoList`.
  - LabVIEW's own scripting `Delete` of a local took 2 -> 1 and dropped the flag. Our result is
    identical to it apart from font metrics.
  - Before this fix, LabVIEW ended while loading such a VI, with no dump and no line in its log.

Both answer `panelLinkCounted`. The check after the rebuild compares all three counts. Tests:
`LocalVariable`, `PanelLinked`.

**A VI the composer wrote counts its locals without the flag** (measured later the same day,
PCTests2 `Pipeline Main.vi`): `termListLength` 2, objFlags bit 64 not set. LabVIEW loads and runs
it, but the check after the rebuild demanded the flag and refused EVERY edit of such a VI as
`notVerified`, the edited node nowhere near the local. The composer writes the flag now, and the
check refuses only a wrong count or a flag with no local left. Deleted afterwards and loaded and
run: the local, the linked Property Node, the reference constant.

### 14b. Only measured node kinds are deleted (2026-12-15)

`delete` takes a node only if its heap class is in `DELETABLE`. A class gets on that list after
the stress sweep has deleted it and the result LOADED in LabVIEW 2026 with no crash:

- `prim`, `iUse`, `dynIUse`, `polyIUse`, `callParentDynIUse`, `callByRefNode`, `statVIRef`;
- `nMux`, `mux`, `demux`, `mergeErrors`, `printf`, `concat`, `subset`, `cpdArith`;
- the array nodes `aBuild`, `aIndx`, `aReplace`, `aDelete`, `aInsert`, `aInit`;
- `propNode`, `invokeNode`, `eventRegNode`;
- a local or global variable (`gRef`);
- a linked control reference constant.

Every other kind is refused with `nodeKindNotMeasured` before anything is written, for example
`scanf`, `decimate`, a comment node or an unlinked reference constant. A node kind no sweep has
loaded may be referenced from somewhere the edit does not know, and then LabVIEW ends on load
with no dump. Extend the list only after a sweep (`sweep.py`, `load-all.ps1`) has loaded such
deletes.

The sweep on 512 VIs, including 3 251 deletable nodes, found:

| what was deleted | loaded | LabVIEW ended |
|---|---|---|
| prim, subVI calls, unlinked Property/Invoke Nodes, array and string nodes | about 1 100 | never |
| linked Property/Invoke Node, linked reference constant, local | after the fix: all of them (§14a) | before the fix: 5 times |
| Event Data Node, In Place border node | refused now (§14c) | once, and the files LabVIEW logged as insane |

### 14c. A node a structure owns is refused (2026-12-15)

A node belongs to its structure, and is refused with `partOfStructure`, in two cases:

- **An object outside the node lists it.** An Event Structure lists its Event Data and Event
  Filter Nodes in `dataNodeList` and `filterNodeList`. A Feedback Node's hidden half lists it in
  `lsrDCOList`.
- **A terminal outside the node names the node's dco by a bare reference.** An In Place Element
  Structure's border terminal shares its element node's dco.

Deleting such a node left the structure naming a uid that was gone. LabVIEW then logged
`Insane Event Data Node ... list order` or `Unswizzle record ... tagName "dco"`, and in one case
it ended. A comment attached to the node (`attachedObject`) does not count, because the delete
detaches it. Tests: `PartOfStructure`, with the fixture `inplace`.

### 14d. A wire whose number of ends changed gets a table that fits it (2026-12-17)

**Symptom** (issue #254, LabVIEW 2025 Q3 64-bit): a `Decrement` whose output fanned out to two
flat-sequence tunnels was deleted with `bypass`. The answer said `ok`, `verified` and
`executable: true`, beside `wiresRouted: 0` and `execState: -1`. LabVIEW could not open the VI:
"LabVIEW load error code 6: Could not load block diagram." Reproduced on LabVIEW 2026 32-bit.

**Cause.** The bypass gave a two-ended wire three ends. `wire_route.route_heap` declined it and left
its table, `0208`, which is the two-ended format. The edit never read that a wire was declined.
It was declined because the two tunnels lie ON each other: one hotpoint, 53 px right of the source,
and the comb `wire_tree.encode` draws has no place for a second sink there. (The issue names
inexact hotpoints; all three were exact.) LabVIEW writes such a wire as a tree with FEWER ends than
the wire has terminals: `02 00 08 16` straight, `04 00 08 01 00 50 1E 30` round a corner (vi.lib's
`CreateArraytoCluster.vi`).

**Which tables LabVIEW 2026 takes on a wire of three terminals** (measured):

| table | the issue's VI (two sinks on one spot) | `Num.vi` (two spots) |
|---|---|---|
| `0208`, two-ended | does not load, `execState` -1 | loads, `execState` 0 |
| `0200087F`, the composer's harvested table for 3 | loads, the wire has LOST ITS SOURCE ("This wire connects one or more data sinks but has no source") | 1 |
| a comb of three spots, foreign geometry | no new error | 1 |
| a tree for four ends | not tried | 1 |
| `02000835`, the real route | no new error | - |

So LabVIEW repairs a tree whose geometry or number of ends is off, and not a two-ended table on a
fan-out. `0200087F`, which the issue proposes, is ONE spot 127 px off.

Now:

- `wire_tree.encode` takes terminals on one spot as one end of the tree. The composer's router
  uses the same function.
- A changed wire whose table is not for its number of terminals gets a comb of that many spots
  (`wire_tree.generic`) BEFORE it is routed, so a wire the router still declines loads. This also
  covers a fan-out that LOSES a sink without `bypass` (`composed/Monitor Main.vi`, node 4469: 4
  terminals to 5 with bypass, to 3 without). `wiresWritten` lists each changed wire with its `ends`
  and whether it was `routed`. `lvai_insert_node` takes the same way.
- The check after the rebuild refuses a changed wire whose table does not fit it
  (`wire_tree.fits`, `notVerified`, nothing written). Read over NI's `examples` and the `Utility`,
  `Analysis` and `picture` folders of `vi.lib` - 145 878 signals - and apart from `02 00 08 L`,
  always on three terminals, four tables read as another number than the wire has: the two of `CreateArraytoCluster.vi` above, which fit,
  and two `05 02 02 00 08 ...`, whose marks `wire_tree.parse` says it does not read. 166 wires have
  no table at all. Only the wires an edit changed are checked.
- `execState: -1` after the write is a failure: `ok: false`, `errorKind: viDoesNotLoad`, `openError`
  with LabVIEW's text, `executable: null` - and the file as it was is put back (`restored: true`,
  byte-identical, measured by running the old edit under the new tool). Until then -1 counted as
  executable, because only 0 means broken. A VI that does not open UNEDITED either (saved by a newer
  LabVIEW than the running one) is edited with `verify: false`.

After the fix the issue's VI loads with the 74 errors of its input (the subVIs the sample leaves
out) and no other. Not measured: the VI complete and running, and LabVIEW 2025.

**The composer writes the comb too** (later the same day; this section said it still gave an unrouted
wire of three `0200087F`). A harvested table is used only where it has as many spots as the wire has
ends; only the one for three had not. Preventive: LabVIEW 2026 loads and runs the old table as well
with the two sinks on different spots AND with two Increment nodes stacked on one spot. The lost
source is measured on the issue's two flat-sequence tunnels only, and no composed VI has it. The layout
writer has to know the comb for a placeholder: `docs/diagram-layout.md` section 8m.

Tests: `WireTableShape` in `test_diagram_edit.py`; `test_layout_write.py`; `DiagramEditToolsTests`.

### 14e. `execState` -1 after a write, in the other edit tools (2026-12-17)

-1 means LabVIEW could not OPEN the VI. It is not 0, so a verdict that asks only for "broken" lets it
pass. `lvai_delete_node` did (14d), and so did `lvai_set_vi_execution`, `lvai_set_representation` and
`lvai_replace_primitive`: found by reading the code, not by a failed edit. All of them answer
`ok: false`, `errorKind: viDoesNotLoad` and `openError` now (`ExecStateReading.StoppedLoading`: -1
after the write and not before it; a VI nobody read before the write gets no excuse).

| tool | the file |
|---|---|
| `lvai_delete_node`, `lvai_insert_node` | put back (`restored`); `verify: false` edits a VI that never opens |
| `lvai_set_vi_execution` | put back and read as well: when the original does not open either, the edit is kept, `ok: true`, and the note says the file is the only evidence (`originalExecState` -1) |
| `lvai_set_representation`, `lvai_replace_primitive` on LabVIEW's route | NOT put back: LabVIEW may hold the VI and its next save would undo it. The note says to close the project and copy `backupPath` back |

The FILE routes of the last two do not read executability at all, as before. Tests:
`ExecutionSettingsToolsTests`. Not measured: a real edit by these three that ends in -1 - none is known.

## 15. `lvai_insert_node`: one node into a wire, in the FILE (2026-12-15)

The node is not drawn by hand: the COMPOSER (`aixml2vi.py`) composes a scratch VI BESIDE the edited
one - `lvmcp insert donor <pid>.vi`, deleted again - holding a Control of the wire's source type
into the node's `input`, the node's `output` into an Indicator of the sink's type. Beside it, so
its link records are relative to the same folder; in the edited file's own LabVIEW version
(`--lv-version`, read from its `vers` block, when older than the parts). Then:

- the node is copied over and every uid in it renumbered past `MUID` (which is raised);
- every `TypeID(n)` in it - terminals, `connectorTM` - names the donor's type; each is appended to
  `VCTP` (flat list and `TopLevel`) and the heap slice grows (`DTHP Count`), so the new heap ids are
  the next ones. In a file LabVIEW saved the slice ends the list. In one the COMPOSER wrote it
  does not: a callee's pane type (its `VIVI`) follows the slice. The new types then go in right
  after the slice, and the trailing types move up together with every reference to them outside
  `VCTP`. CORRECTED 2026-12-15: until then such a file was refused (`typeTableLayout`), which meant
  every insert into a VI that `lvai_generate_vi` wrote (GapTests `Chain.vi`: 31 types, slice 3..30,
  `Clear Errors.vi`'s `VIVI` on 31). Two inserts into that file loaded and ran in LabVIEW 2026
  ((4+1)×2 = 10, the error cleared). Only a slice that reaches past the list is still refused;
- its `IUVI` record is copied with its offset set to the new uid; a `VIVI` too when the VI calls
  that subVI nowhere else, its `TypeDesc` pointing at the node's pane type; `BDEx` grows by one
  zero entry per record (where its count matched the records; the composer's empty form stays);
- the wire's sink moves to the node's input and a NEW signal runs from its output to the sink -
  other sinks of a fan-out stay on the old wire;
- the node is placed on the wire, its input terminal level with the source's hotpoint, centred
  between source and sink - or 16 px right of the source when there is no room (`placed.room`
  false, it overlaps); the two changed wires get the composer's routes, every other table is left.

**Measured** (LabVIEW 2026, 2026-12-15):

| VI | edit | result |
|---|---|---|
| `Chain.vi` (A -> B), LabVIEW's save | C into A.error out -> B.error in | `execState` 1; its wiring equals LabVIEW's own `ChainC.vi`. LabVIEW's resave moved the node's definition to `zPlaneList`, deduplicated the appended flat types, set the VIVI's TypeID to 1 (as for its other VIVIs), renumbered heap types - and changed no signal or table |
| `Num.vi` (x fanned out to y and z) | `Increment` into x -> y only | run with x 5: y 6, z 5 |
| DQMH `Main.vi` | `Clear Errors.vi` into `Verify Account In File.vi` error out -> `Merge Errors` error in, inside the Verify Account case | `execState` 1; placed between the two (room), rendered by LabVIEW in place; no VIVI added (Main calls Clear Errors elsewhere); BDEx 39 -> 40. `Merge Errors` repeats `error in`: the sink is matched among the wire's own sinks |

Each tool rebuilds the file into a scratch folder and reads it BACK before it replaces the VI
(`--check`: the node gone and each bypassed source wired to each former sink, or the node there
and wired in and out, the old wire gone); `notVerified` writes nothing. Then executability is read
over ActiveX (`execState`), ok false when broken, with the backup named. A VI LabVIEW holds is
refused (`viInMemory`): its next save would undo the edit.

Fixtures and tests: `tests/LabVIEWMCP.Tests/Fixtures/diagram-edit/` (`A.vi`, `B.vi`, `C.vi`,
`Chain.vi`, `ChainC.vi`, `Num.vi` as LabVIEW 2026 saved them, `dqmh/Main.vi` of the ATM cold build),
`Python/test_diagram_edit.py`, `Tools/DiagramEditToolsTests.cs`.

**The default input finds its parenthesised pane name** (2026-12-15). In the stress sweep, every
insert of `Clear Errors.vi` with the default input `error in` was refused: the composer refused
the call, because the callee's pane says `error in (no error)`. When the composer names the
callee's terminals, the insert now takes the ONE terminal whose name is the asked name plus a
parenthetical. It does the same for the output. The answer's `input` and `output` say which
terminals were taken. With two such candidates it still refuses rather than guess.

**Two more insert defects from the stress sweep** (2026-12-15; 663 inserts, 70 of them Increment on a
numeric wire):

- **A terminal LabVIEW wrote with a BARE dco reference had no type.** A tunnel's inner side and a
  case frame's selector carry `<dco uid="N"/>`, and the type is where `N` is defined. The insert
  looked only at the terminal and at the panel, so 34 inserts were refused as `typeUnknown`. The
  dyncall and PC Main fixtures alone had 242 such terminals. Test: `BareDcoReference`.
- **A wire inside an XNode is the XNode's generated code.** No export shows it, and an Increment
  inserted there was a node no reader saw (`no node ... on the diagram`). Both delete and insert
  now refuse it (`insideXNode`).

**A wire of OBJECTS names its class to the composer** (same day, PCTests2): the scratch VI the
node is composed in gets a Control and an Indicator of the wire's type, and `ref{UDClassInst}`
needs a class named. Until then every insert into a class wire was `composerRefused`; now
`Job.lvclass:Read Name.vi` goes between `Dequeue Element` and the dispatched `Execute.vi`, runs,
and comes out again.

### 15a. A DYNAMIC DISPATCH call: `DyOM` and `VIPI` (measured 2026-12-15)

A class method called by dynamic dispatch (our accessors' default) has no `IUVI`. Measured on
PCTests `Process Message.vi` as LabVIEW 2026 saved it, which calls `Message.lvclass:Read
Command/Value/Priority.vi`:

- `LIbd` holds one **`DyOM`** per call. It names its node in **`APILinkCacheList`**, not in
  `LinkOffsetList`. Its `LinkSavePathRef` is the CLASS, and the method appears only in the
  qualified name (`Message.lvclass`, `\x01\x0FRead Command.vi`).
- `LIvi` holds a **`VIPI`** per method, plus one for the class itself, whose last name part is
  `\x07\x00`. A class control on the panel adds `FPPI` and `DDPI` records in `LIfp`, under the class's
  qualified name.

**Until that day both tools knew only `LinkOffsetList`, and both got this wrong.**
- `lvai_insert_node` of `Read Note.vi` wrote the call with NO `DyOM`, and answered `linksAdded: []`
  and `ok: true` with `execState: null`. Loading the VI to check it made LabVIEW VANISH: no crash
  dump, no line in NI's log, nothing in Windows' Application log.
- `lvai_delete_node` of `Read Priority.vi` left its `DyOM` naming a uid that was on no diagram
  (`linksRemoved: []`).

Now:

- both tools read either list;
- an insert copies the donor's `DyOM`, plus its `VIPI` and the class `VIPI` where the VI has none of
  either yet;
- a delete removes the `DyOM`, then the method's `VIPI` when no call of that method remains, then the
  class `VIPI` when nothing names the class any more. The panel's `FPPI` keeps it;
- a delete looks at `LIbd` only. A panel record counts the panel heap's uids, which are another
  numbering, so `LIfp` is not searched.

The check made after the rebuild now refuses the edit in two cases: a link record in `LIbd` that names a uid on no
diagram, and an inserted `Call` that no link record names. If LabVIEW was running when the
executability check began and is gone after it, the answer is `ok: false` with
`errorKind: labviewVanished`, `labviewPidsGone`, and a note to put `backupPath` back.

Live in PCTests on 2026-12-15, with LabVIEW 2026:

| Edit | Answer | LabVIEW's verdict |
|---|---|---|
| Second `Read Command.vi` call inserted | `DyOM` added, no `VIPI` (the method was called already) | VI loaded; eBad, naming its unwired `Message in`, as expected |
| That call deleted again | the `DyOM` it had added removed | `execState` 1 |
| `Write Priority.vi` inserted, a method the VI did not call | `DyOM` and `VIPI` added | VI loaded |
| `Write Priority.vi` deleted again | both removed | `execState` 1 |

After those edits the Caraya suite still passed 10 of 10, and `PC Main.vi` still gave 6.5.
Tests: `Fixtures/diagram-edit/dyncall/`, the real `Process Message.vi` with its `Message` class,
`test_diagram_edit.py` `DynamicDispatch`. All three of its tests fail on the old `heap_edit.py`.

### 15b. In Place structures, XNodes and free space (PCTests3, 2026-12-15)

Measured on the project's own VIs, every edited copy run afterwards:

| Edit | Answer |
|---|---|
| delete an In Place border node (`Unbundle / Bundle Elements`, either half) | `partOfStructure`, nothing written |
| delete `Increment`, insert `Decrement` and `Negate` INSIDE the structure | `execState` 1; `[1,4,10]` with 6 gives Count 9, Peak -6 |
| delete the XNode `Match Regular Expression.xnode` | `structureNotSupported` |
| insert that XNode | `composerRefused` |
| delete a `Select` with its constant in front of the XNode, insert `Trim Whitespace (string).vi` into the XNode's input wire | `execState` 1, the XNode still matches |
| delete an Event Data Node | `partOfStructure` |

**`placed.room` was only the gap between the wire's ends.** `Clear Errors.vi` went on top of a constant
and the answer said `room: true`. The node now takes the free spot nearest the middle of the wire, at
the source's height, and `room` is false when there is none.

## 16. Labels on wires - `lvai_set_wire_labels`, 2026-12-22

On the same route as §14 and §15 (memory guard, extract, edit, strip, rebuild, check, backup, `execState`).
Format, placement and measurements: `docs/diagram-comments.md`, "Wire labels".

## 17. A whole AIXML edit written into the ORIGINAL file: `lvai_edit_vi`, 2026-12-27 (an experiment without a tool on 2026-12-26)

A regeneration loses what the export does not carry (sizes, tab
controls, pictures; a button's text until 2026-12-28), the diagram is laid out anew, and a VI with ONE construct the composer has no part for cannot be edited
at all. `scripts/aixml-pylabview/patch_edit.py` keeps the original and writes only the difference:

    python patch_edit.py <vi> <export.xml> <edited.xml> <out.vi> [composer args...]

1. The two documents are compared by uid: elements added, removed, replaced, and nets whose ends differ.
2. The added and replaced elements are composed into a scratch VI beside the edited one (the donor), as `lvai_insert_node`
   does for one node (section 15). A Control of the wire's type stands in for each source that stays where it is. For a new
   tunnel, shift register or case frame the donor holds the structure as an empty shell, with constants as stand-ins inside.
3. The donor's heap objects move over: uids renumbered past `MUID`, types appended, link records copied (`LIbd`, `LIfp`,
   `LIvi`), a new control into the pane's list and on request onto a free slot of the connector pane.
4. Only wires whose ends differ are written and routed. A new object stands right of what feeds it, on a free spot, clear of
   names; a structure without room grows, and what stood right of it or below gives way.
5. `sound` compares the result with the edited document before anything is written: every changed wire has the document's
   ends, no terminal is on two wires, no reference names an object that is gone.

What it cannot carry it refuses by name (exit 2, `CANNOT PATCH (<kind>)`) and writes nothing: a control taken off the panel that
something still names - a pane slot, a local variable, a reference, a linked node, an event frame, a typedef link - (`panelRemoved`), half a tunnel or the last
frame of a structure taken away (`borderChanged`, `lastFrame`), another
attribute of a structure or control (`elementChanged`), a split panel (`panelLayout`), generated and locked code
(`lockedCode`), a line after `</VI>` added or changed (`trailerChanged`; one left out changes nothing and is a warning), a
typedef `ctl=` it cannot bind (`typedefNotBound`), an attribute of `<VI>` other than the description (`viAttribute`).
Comments and the descriptions of the VI and of its controls are written too, and a new terminal's `connection`. Everything the
documents alone show is refused TOGETHER, each part with its kind, and the first kind names the refusal.

**The tool.** `lvai_edit_vi viPath aiXmlFilePath` exports the VI afresh, compares, writes, rebuilds, reads the REBUILT file
back and compares it with the edited document (`notVerified` and the original kept, if they differ), makes a backup and asks
LabVIEW for `execState`. `route` says what happened:

- `patched`: the edit is in the original. `ok: false` beside it means the VI holds the edit and is not executable.
- `regenerated`: the edit was refused (`notPatched`: kind and reason) and the whole VI was generated through
  `lvai_generate_vi`, with a backup. `regenerate: false` stops at the refusal, for a VI whose panel or diagram must survive.
- `none`: nothing was written.

A VI in LabVIEW's memory (`viInMemory`) and a document with new check errors stop the call; neither is regenerated.

**Measured** (LabVIEW 2026 64-bit, on commit 0d012f2e where nothing else is said):

| | patched | regenerated |
|---|---|---|
| 23 edits of NI's examples, run in LabVIEW | 22 right, 1 refused (`no constant encoding for MeasureData`); with `claude/codegen-integration` 23 right | 19 right, 4 refused; with `claude/codegen-integration` 23 right |
| 136 of the 147 examples the composer refuses even with `claude/codegen-integration`, a small edit in each | 125 written, everything else exports as before | 0 |
| 400 random examples, the same small edit (with `claude/codegen-integration`) | 396 written, everything else exports as before | not measured |

The small edit: a new constant, `Increment` and an indicator on the top level, and one existing constant changed.

Loaded in LabVIEW, not run: 55 of the 125 and 364 of the 396. Each is as executable as its original, but for 10 whose edit
itself breaks them: it put a text without placeholders in place of a format string. The 68 examples with channel wires were
not loaded.

**What went wrong on the way.** The first draft dropped a replaced constant and left its wire behind without a source. LabVIEW
ended while loading that file: `DAbort 0x1A7102DF: Fatal insanities(0x00000010)`, `Insane Wire`. `sound` exists since then, and
`A_changed_constant_keeps_its_wire` tests it.

**Through the tool, 2026-12-27** (a server process of this branch, LabVIEW 2026 64-bit): the same 23 edits, 22 patched and 1
regenerated (`no constant encoding for MeasureData`), all 23 right when run; 1 to 5 s each. The first run through the tool had 19
right; the script alone had not shown why:

- The server writes a call's `X.lvclass:Y.vi` as `X.lvclass\3AY.vi` before it compares, so every call of a class or library
  member counted as exchanged. The two spellings are one callee now.
- An exchanged call takes one link record off and puts one on. BDEx, which counts them, stayed one short: "VI has an error of
  type 200" on load. `fix_bdex_added` goes by the records as they are now.
- The check refused right files: a primitive the composer knows by name and the reader by number only, and a polymorphic call,
  of which this composer writes the instance. Its very first version also read the file back without the typedef links.

The examples the composer refuses are 147, not 136: a time limit had left 11 out unnoticed. With the reading back 134 are written, 13
refused (8 `lockedCode`, 3 `netTwoSources`, 1 `panelLayout`, 1 `notWritable`), none by the reading back. Merged with `claude/codegen-integration`: all 23 edits patched and
right, 137 of the 147 written.

**Merged with main at 0429d1a8, 2026-12-27.** The reader names the typedef of an array's element on the array since 2026-12-25; the
reading back did not and refused two right files as `notVerified`. It passes the heaps now: 134 of the 147 written again, the same
13 refused. The 3 `netTwoSources` were the reader's (a For Loop whose `count` and `maxout` nets got one name); with main at d9f1b177,
which names them apart, 137 are written and 10 refused: 8 `lockedCode`, 1 `panelLayout`, 1 `notWritable`.

**By real agents, 2026-12-27.** 23 agents, one task each in the user's words, up to 13 at a time on one server and one LabVIEW,
with `labview-vi-editor.md` as their instructions. All 23 edits went into the original, none was regenerated. Run against
expectations written before: 22 right; the 23rd counted "how often the value changed" without the first call (2, expected 3), which
the task leaves open. 17 of the 23 reworked the file by hand after the tool's answer (`pylv_extract`/`pylv_rebuild`, one with a script of its own),
mostly to move or widen what the tool had placed badly. So the values are right and the look is not yet.

Found by it and FIXED (each with a test that fails without the fix):

- A comment made in LabVIEW owns an arrow (`attachment`). Changed or removed without it, or put before the arrows in the z order,
  LabVIEW ended while loading the file (`Fatal insanities`), for every agent on it. The scripted runs above had no edit of such a comment.
- An array constant names its place twice, in `bounds` and in `nRC`/`oRC` (minus its absolute place). Exchanged or moved with the
  old pair, LabVIEW drew a grid of elements over a third of the diagram, with every value right (3 agents). The pair moves along
  now, and a changed VALUE is written into the constant's `ConstValue`: object, size and look stay. More elements than the constant shows are
  hidden, as in LabVIEW.
- A changed comment in a Boolean case's frame beside a new tunnel was `objectNotFound`: the composer puts the False frame first.
- The server's rewritten copy of a document went by its file name alone (`LabVIEWMCP\symbolic`, `\repaired`), so two agents with an
  `edited.xml` each shared one: one was refused over the other's text (`claude/same-named-sources`).

Found and OPEN:

- New controls have the classic look on a Silver panel. A grown structure can leave a foreign wire behind another one.
- A changed comment loses bold runs. Panel texts (`paneltext`) cannot be changed.
- `typeUnknown` for a wire from `Index Array`'s subarray output (Financial Forecasting.vi, uid 441).
- `labviewVanished` leaves the file in place. The answer names no new uids: export afresh before the next edit.
- `lvai_replace_controls` was said to narrow a widened label again; not reproduced.

Other tools, fixed 2026-12-28 (issues #329, #330): `lvai_set_constant` takes `constantUid` for a constant without a label;
`lvai_run_vi_and_read_values` takes a JSON array for `array{double.Numeric}` and compares a CONTROL `expectJson` names;
`lvai_render_diagrams` names the panel's picture (`panel`); the inline `audit` leaves out faults a file the call names had
before it; `labviewHealth.lastAbort` reads LabVIEW's own reports (`docs/labview-crash-signatures.md`).

**2026-12-28, LabVIEW 2026 32-bit** (merged with the fixes for issues #302 to #328):

- The small edit above in 130 random examples: 129 written, all 129 executable in LabVIEW, DQMH members and libraries included; the
  130th (`JKI\VI Tester\...\test error in 2.vi`) cannot be exported.
- FONTS: a new object's `fontid` counted the composed file's font table. It is looked up in this VI's by name, size and style
  (`heap_edit.font_map`, shared with the graft): the labels are the panel's own size again.
- PLACE of a new control: the free place in VIEW nearest to under the others at the left, a decoration being no obstacle where it holds the
  whole control. The view is the pane's part 28, moved by `origin`. With no room it goes under everything, and `warnings` says so.
- PLACE of a new node: level with the middle of ALL its sources and right of the last, off existing wires where it can (the first
  source alone decided, wires counted for nothing).
- A CONTROL TAKEN OFF THE PANEL is written now. Over 690 controls of those examples only these name one: `ddoList`, the terminal's `dco`,
  a pane slot, linked nodes and references, an event's `ddoUID`, and a local variable by its PLACE in `ddoList` (`paramIdx`), which moves
  up. 37 indicators taken off 37 examples: all 37 executable; 12 refused by name (5 typedefs, 4 references, 3 locals).
- A document that does not exist is `aixmlNotFound`, and `note` begins with NOT CHECKED IN LabVIEW where `execState` could not be read.

**Not done:** two DQMH `Init Module.vi` are refused (`objectNotFound`, a changed constant), cause not looked for; the new wires take the composer's plain routes, not the layout engine's; a new control
does not take the panel's style. Not measured: classes and libraries saved by another LabVIEW version.

### 17a. Structures: frames, selectors, tunnels, and controls that are there (issue #336, 2026-12-31)

Until then a changed selector was `elementChanged`, a removed case or tunnel `borderChanged`, an event frame could not join, and
new code could not name an old control ("no control 'txt' to link to"). `scripts/aixml-pylabview/patch_cases.py` writes them:

- **A selector or subdiagram label**, of a Case and an Event Structure. The frame, its code and its wires stay.
- **A frame that goes**, with its code, its share of every tunnel and the controls inside it. At least one frame stays.
- **A tunnel or shift register that goes** - the element on the structure AND the one in every frame. What it fed is left
  unwired, and `warnings` names those inputs. An input the document still wires to something gone is treated the same.
- **An event frame that joins, anywhere in the order.** Its Event Data Node is composed inside the event case, so its fields
  and `CtlRef` have that event's types. A node of a frame whose events change is composed anew: a field the new event lacks is
  refused by name (`no field 'NewVal' for Mouse Down`).
- **References to controls that are there**: Property and Invoke Node (`link=`), VI Server Reference and Local Variable
  (`element=`), an event selector. The scratch VI gets a stand-in of the control, and the link is written to the real one.
- **Only the final state counts**: a control and the event frame, local or reference that names it go in ONE edit.

What each of these moves in the file. A structure keeps one entry per frame in `diagramList`, `dataNodeList` and `filterNodeList`
(0 for none), one inner terminal per frame in every border dco, then the outer one; `diagramIdx` of each EventSpec or
SelectorRange, `SelectDefaultCase` and `dIdx` (absent for 0) count by it. Read off 101 structures LabVIEW saved.

**Found on the way.** A Property Node names its class by an index into its OWN file's type list (`oMId`, hex). Copied as it was, it named
another type: "Property Node: Invalid property", VI not executable. That held for every property node an edit had ever
added whose type list differed. `TypeAppender.carry_om` moves it.

**Measured** (LabVIEW 2026 32-bit; no edit moved an old object or changed a wire it did not name):

- The issue's example - nine string indicators to one 2D array, nine Mouse Down cases to one - goes in one call and is executable.
- 37 edits of composed VIs: 35 are executable, and the two others (an output tunnel left unwired, a loop left without its source) are
  broken by the document itself. The case edits, five of the event
  edits and two of the user-event edits were RUN: right values.
- 123 NI examples copied out of their folders, a label, a removed frame, a removed tunnel and a new event frame in each that
  has the structure: 138 written. In the first 64, ten new event frames failed for an output tunnel nobody wired ("no typed wire reaches
  it"), and the donor now gets a stand-in for it (9 of the 12 pass now); in the second 64, 66 written and 6 refused: a control still named,
  a class that was not beside the copy, an event registration on control references.
- LabVIEW loaded 37 of them, those whose original is executable as a copy. 11 are not executable: in each, the edit itself took away what
  a required input or an output tunnel needs.

**The issue's KeyError** (a Property Node's cluster into an Unbundle) was NOT reproduced: a dozen spellings, on the code before too. The
lookups it can have come from are refusals now (`terminalNotFound`), and any other slip of ours is `internalError` with its place.

Not measured: files LabVIEW 2024 saved, which the issue was seen with. Not written: a VI with channel wires (`netTwoSources`).

Tests: `PatchEditTests`, `PatchCasesTests`, `EditViToolTests`.
