# Cold build: ATM Producer/Consumer with classes and a user event, run 2 (2026-12-11)

The CLD ATM exam (100928D-01) built again in `C:\temp\ATM_11_12_2026_new`, with the same design as
run 1 (`docs/cold-build-atm-pc-oo-1.md`) and the same day. The user asked for the build and the
time of each stage.

Taken from run 1 unchanged: `spec.txt`, `panel.xml`, `spec-notes.txt`, `Accounts.txt`, and the
contract (25 entries, 8 messages; only the project name changed to `ATM PC OO 2`). The supplied VI
and `ATM accounts.txt` came fresh from the template, hash-checked. Run 1's lessons were applied:
- no LabVIEW call by the orchestrator while main grafted; the first Caraya run waited for it;
- every VI, the tests included, was listed in the project BEFORE the library.

## 1. Result

| item | result |
|---|---|
| contract | `mode=plan` ok on the first try; 6 waves |
| phase 0 | both classes, 31 s of tool time; the object field added alone, then the scalars |
| stubs | 17 of 17 |
| builders | ui 1.9 min, store 4.1, session 5.8, main phase 1 7.9, tests 8.1 (agent clocks, all from 15:26:09) |
| graft | first try, no `projectChangeWhileParallel`, no crash |
| drive on a grafted copy | 44/44 (login, transactions, the 10 s inactivity timeout with typing as activity) |
| Caraya | 12 test VIs, 60 tests, 0 failures on the FIRST run; 60/60 again after the library |
| library | `ATM.lvlib`: 2 classes, 8 public and 2 private VIs, folders Classes/UI/Main |
| exec state after the library | 37 of 37, NO test relink (run 1: 8 test VIs regenerated, 4.8 min) |
| verify at the end | 17 match, 8 exists-only, 0 differ |
| drive of the DELIVERED VI | 9/9: card out in Idle sends nothing, login 12345, $550.00, Return Card ends the VI |
| corrections by the orchestrator | none for behaviour or contract |
| accounts files | SHA-256 unchanged |
| **start to delivered** | **20.6 min** (run 1: 32.4 min); about 18 min without the blocker below |

Main added five helpers outside the contract for the diagram budget (Send ATM Command, Send Button
Command, Send Initialize Command, Dequeue ATM Command, Prepare Display Event); the test agent added
two split test VIs per area and `Fixture Path.vi`.

## 2. Timing (orchestrator clock, `C:\temp\ATM_11_12_2026_new\TIMING.md`)

| stage | duration |
|---|---|
| setup (inputs reused, plan) | 0.7 min |
| phase 0: two classes | 1.5 min |
| stubs | <0.1 min |
| ui / store / session / main phase 1 / tests (parallel) | 2.2 / 4.5 / 6.2 / 8.6 / 8.7 min |
| main phase 2: graft, bind, drive | 3.3 min |
| first Caraya run | 0.4 min |
| listing and library, incl. the 56003 blocker | 4.2 min (about 2.6 lost) |
| exec state 37 VIs | 1.2 min |
| Caraya, verify, drive of the delivered VI | 0.6 min |

## 3. Findings

### 3.1 A project of the earlier build, open in the IDE, makes the class add answer 56003

CLAUDE.md says to restart LabVIEW between two builds of the same application. The orchestrator
skipped it because `lvai_vis_in_memory` (context main) listed only helpers. That check was not
enough. LabVIEW (up since run 1's crash restart) still had run 1's `ATM PC OO.lvproj` open:
- its window was titled `ATM PC OO.lvproj * - Project Explorer`, with unsaved changes;
- it was not the ACTIVE project, so `lvai_vis_in_memory` (context project) read
  `noActiveProject` and `lvai_close_active_project` answered 1055;
- it held run 1's `ATM.lvlib` with its classes.

`lvai_create_library` for the new `ATM.lvlib` then created the empty library, but `AddItem` of
`Account Store.lvclass` answered **Error 56003** (`Invoke Node in lvai_add_one_to_library.vi`).
`Application.Quit` over ActiveX did not end LabVIEW. After the user closed run 1's project by hand,
the same `lvai_add_to_library` call went through with no other change. 56003 is the same-name clash
the DQMH template case shows (`docs/dqmh-scripting.md`).

What does show it: `lvai_labview_state` lists the window under `unsaved`. Restart, or at least
read `lvai_labview_state`, before the second build of an application.

Changed the same day: `lvai_create_library` and `lvai_add_to_library` refuse such a call before
anything is created (`sameNamedLibraryOpen`), and a 56003 answer names the other open projects
(`docs/library-creation.md` §10).

### 3.2 The close's `projectRewrite` names classes that joined a library as "missing"

After the library, `lvai_close_active_project` reported "2 project entries outside Dependencies
went missing" - `Account Store.lvclass` and `ATM Session.lvclass`. Both were in `ATM.lvlib`, which
the project lists. The 10 VIs were correctly counted under `movedIntoLibraryOrClass`; classes are
not. A false alarm. Fixed the same day: library `LVClass` items count as members (`docs/library-creation.md` §10).

### 3.3 Smaller

- An empty `SubVIs` folder stayed in the `.lvproj` after LabVIEW dropped the members' loose
  entries; removed by hand with the project closed. Cause: the API and the private VIs were added
  in two calls, and the folder ledger counted per call. Fixed the same day (`docs/library-creation.md` §10).
- The four scratch harnesses (`Scratch\`) were not listed and are now broken
  (`callersLeftBroken`): by design, they are by-products.
- The graft saved the supplied 17.0 VI as 26.0 (no pin), as in run 1.
- Not covered by the tests, per the test agent: Write Accounts on its own, a negative or
  non-numeric amount, Withdraw with a typed amount, Card Inserted outside Idle, CRLF files. The
  session builder's scenario covers the non-numeric re-prompt ("abc"), the main drive the
  timeout.
