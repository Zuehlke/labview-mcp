# Cold build: Sprinkler Controller, Producer/Consumer with classes and a user event, run 1 (2026-12-17)

The CLD sample exam 100927G-01 in `C:\Temp\Sprinkler_17_12_2026`, server of commit `6aead15b`. First
build of this exam, so the contract was written from nothing (ATM runs 8 and 9 reused a design).
ONE run. Two classes, 11 called VIs, 4 typedefs, the grafted main VI, 45 Caraya cases in 4 test VIs.

## 1. Time

| phase | clock | min |
|---|---|---|
| spec, panel, LabVIEW start, design, contract | 13:23:23 - 13:27:46 | 4.4 |
| typedefs, classes, stubs | - 13:29:06 | 1.3 |
| four builders in parallel (composer defect found and fixed inside) | - 13:35:04 | 6.0 |
| graft and bind | - 13:36:30 | 1.4 |
| drive, 32/32 | - 13:37:22 | 0.9 |
| library, folders, suite | - 13:38:47 | 1.4 |
| **believed finished** | | **15.4** |
| main VI broken by the library step: repair, crashes, second graft, checks | - 14:05:59 | 27.2 |
| **delivered** | | **42.6** |

Tokens: 112 k output and 14.4 M cache read in 74 requests up to 13:38:50; 149 k, 29.9 M and 118 at the
end. In the first part 9.8 of 34.9 agent-and-orchestrator minutes were tools, the rest the model.

## 2. Defects

### 2.1 Event Data Node: a field after a cluster read that cluster's elements. FIXED

`aixml2vi.py` wrote a payload field's `<i>` by its position; LabVIEW counts depth-first. With
`Status, Zone Indicators{5}, Zones, Write Zones, ...` the handler got `North, East, ...`: execState 0
here, and silently the wrong value where the types agree. The reader names such a field by its type's
label, so its export looks right. Now `_depth_first_index`; checked by render and by the drive. NOT
changed: the Event Filter Node, which has the same `labels.index`. Test:
`ComposerEventPayloadClusterTests` (without the fix it reads field numbers 4 and 5 for 4 and 7).

### 2.2 `lvai_create_library`: an ITEM that calls a class added in the same call is not relinked. FIXED

`Sprinkler.vi` and both classes were in one `itemsJson`. `callers.found` named the other callers, not
`Sprinkler.vi`, the answer was `ok: true`, and the VI lost four class calls and two class constants
("Missing subVI Sprinkler Controller.lvclass:..."). Only a render and `lvai_exec_state` showed it.

Reproduced on the `library-relink` fixture and fixed the same day: such an item is now opened before
the add and saved after it (`callers.amongItems`, `docs/library-creation.md` §6). NOT repeated with
this application's main VI, so whether the library step had a part in 2.3 stays open.

### 2.3 The repaired VI passed every static check and crashed LabVIEW on stop

The qualified class names were written into the link records and types by hand (`pylv_rebuild`):
execState 1, no linker error, 11 drive checks right - then `DAbort 0xF50EFD7B`, `MemoryManager.cpp(1403)`,
every time the VI ended. LabVIEW's own re-save (`lvai_resave_callers`) did not cure it, nor did an empty
compiled object cache. The same diagram generated new, calling the same members, stopped cleanly twice.
So the defect sat in that one file. Which step put it there - the library's file route or the hand
repair - was NOT isolated. Cure: the supplied template grafted again with library-qualified calls.

**Rule:** do not repair such a VI by hand; graft or generate it again. And drive START to STOP after the
library step: exec state, linker errors and the unit tests were all green on the crashing VI.

### 2.4 Smaller

- A hung LabVIEW (after the abort, before its dialog) keeps calls at `stillRunning`;
  `lvai_labview_state` saw no dialog. NI's log names the abort at once: grep `DAbort`.
- `lvai_layout_diagram` on the grafted VI put the queue wire BEHIND the Event Structure ("tree: no free
  shape, no maze"); the first layout had it round the outside.
- The graft drops the VI description, and the vi-generator has no `lvai_set_vi_descriptions`.

## 3. What to change, by effect

| idea | would have saved |
|---|---|
| 2.2 fixed (done) | 27 min here |
| main VI outside the library, or added after the classes in a call of its own - not measured | the same |
| a start/stop drive as the fixed last step of every build | finds 2.3 in 10 s |
| `lvai_create_class` binds an enum and an array typedef in the file (LabVIEW's route: 22 of 33 s) | about 20 s |
| slim answers of `lvai_create_class` (30 k characters for two) and `lvai_layout_diagram` with render | about 10 k tokens |
| a contract generator from a short table, as the script used here | about 1 min of writing |
| four builders, not six, with table-driven tests: done here | 112 k output tokens against 126-132 k for the agents alone in ATM runs 8 and 9 (another application) |
