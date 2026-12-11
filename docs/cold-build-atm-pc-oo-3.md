# Cold build: ATM Producer/Consumer with classes and a user event, run 3 (2026-12-11)

The CLD ATM exam (100928D-01) built a third time on the same day, in
`C:\temp\ATM_11_12_2026_new2`, with the design of runs 1 and 2 (`docs/cold-build-atm-pc-oo-1.md`,
`docs/cold-build-atm-pc-oo-2.md`). The user asked for the build and the time of each stage.

Taken from run 2 unchanged:
- `spec.txt`, `panel.xml`, `spec-notes.txt` and `Accounts.txt`;
- the contract (25 entries, 8 messages); only the project name changed, to `ATM PC OO 3`.

The supplied VI and `ATM accounts.txt` came fresh from the template, hash-checked against run 2.

Run 2's lessons were applied:
- `lvai_ensure_labview restart: "ifNeeded"` before the build. No LabVIEW was running, so a fresh one started.
- The same call again before the library. It found nothing of the drive copy in memory, so no restart.
- The first Caraya run went BEFORE the graft. The orchestrator made no LabVIEW call while main grafted.
- Every VI, tests included, was listed in the project before the library.

## 1. Result

| item | result |
|---|---|
| contract | `mode=plan` ok on the first try; 6 waves |
| phase 0 | both classes, 38 s agent time; the object field added alone, then the scalars |
| stubs | 17 of 17 |
| builders (agent clocks, all from 16:40:40) | ui 1.7 min, store 4.0, session 5.4, main phase 1 6.9, tests 13.2 |
| Caraya | 12 test VIs, 64 tests, 0 failures on the FIRST run; 64/64 again after the library |
| graft | first try, no `projectChangeWhileParallel`, no crash |
| drive on a copy | 20/20 and the timeout scenario 4/4 (typing counts as activity) |
| library | `ATM.lvlib`: 2 classes, 7 public and 2 private VIs, folders Classes/UI/Main |
| relinked by the library | 13 callers (main and 12 tests) |
| exec state after the library | 36 of 36; no test relink |
| verify at the end | 17 match, 8 exists-only, 0 differ |
| drive of the DELIVERED VI | 6/6: Welcome with input disabled, card in enables it, login 12345, $550.00, Return Card ends the VI by itself |
| corrections by the orchestrator | none for behaviour or contract |
| accounts files | SHA-256 unchanged |
| **start to delivered** | **23.1 min** (run 2: 20.6, run 1: 32.4) |

Things added outside the contract:
- Main: four helpers for the diagram budget (Enqueue ATM Command, Enqueue Button Command, Enqueue
  Initialize, Dequeue ATM Command). Main calls Pressed Button Index through Enqueue Button Command.
- Tests: 5 split test VIs and `Write Accounts Fixture.vi`.

## 2. Timing (orchestrator clock, `C:\temp\ATM_11_12_2026_new2\TIMING.md`)

| stage | duration |
|---|---|
| setup (inputs reused, LabVIEW fresh, plan) | 1.0 min |
| phase 0: two classes | 0.9 min |
| stubs | 0.2 min |
| ui / store / session / main phase 1 / tests (parallel) | 2.5 / 4.9 / 6.3 / 7.9 / 14.3 min |
| first Caraya run | 0.5 min |
| main phase 2: graft, bind, drive | 2.9 min |
| listing, library, private VIs, folders | 1.8 min |
| exec state 36 VIs | 0.9 min |
| Caraya, verify, drive of the delivered VI | 0.6 min |

There was no blocker this time. The critical path was the TEST agent, at 13.2 min against run 2's
8.1:
- **What took the time.** `lvai_generate_method_test` cannot set the Account Store's `Accounts
  File` without accessors, and the classes have none by design. So the agent wrote the class tests
  as AIXML by hand and generated them with `lvai_generate_vis`.
- **The cost.** Main phase 1 was done 6.4 min before the tests. The graft must not run beside
  another agent, so it waited for them.

## 3. Findings

### 3.1 The file route of `lvai_add_to_library` leaves the project folder it empties

After the library, the `.lvproj` had an empty `SubVIs` folder, as in run 2. Run 2's report says
this was fixed the same day. The fix covers LabVIEW's route only (`foldersLeftEmpty`).

What happened here:
1. `lvai_create_library` took 7 of the 9 SubVIs on LabVIEW's route.
2. `lvai_add_to_library scope=private` took the last 2 on the FILE route.
3. `OwnerMembershipFileRoute.DropProjectEntries` removes only the VI lines. It leaves the folder
   those lines emptied (`projectEntriesDropped` named both VIs; the answer said nothing about the
   folder).

The orchestrator removed the folder by hand, with the project closed.

Fixed the same day: the file route removes a project folder its own drop emptied and names it
under `projectFoldersRemoved`; a folder that was already empty stays. The regression test is built
from this run's real `.lvproj` (`AddToClassFileRouteTests`, `docs/library-creation.md` §10).

### 3.2 Smaller

- **Session builder's assumption.** A deposit the store refuses (account missing) shows the
  Deposit prompt again and stays in Mode Deposit. The contract does not say.
- **Store builder's format choice.** Write Accounts writes the balance with `%.;%.2f`, not the
  contract's `%.2f`, so a comma-locale station still writes `550.00`.
- **Main's drive.** It ran on a copy of the WHOLE hierarchy (`Scratch\main\drive`), because a copy
  of the VI alone loses its relative subVI links. The copy has the same names as the delivered VI
  and classes. `restart: "ifNeeded"` found none of them in memory afterwards, and the library went
  through with no 56003.
- **Save version.** The graft saved the supplied 17.0 VI as 26.0 (no pin), as in runs 1 and 2.
- **By-products.** Three scratch harnesses (store, session, main scaffold) are not listed and are
  now broken (`callersLeftBroken`), by design.
- **Not covered by the tests**, per the test agent:
  - Write Accounts, Apply Amount and the UI helpers on their own;
  - Activity;
  - Card Inserted outside Idle;
  - the None, Withdraw and Fast Cash buttons;
  - a non-numeric or <= 0 amount at Enter;
  - buttons while menus are disabled.

  The session builder's scenarios cover the non-numeric amount and the buttons. The main drive
  covers Withdraw, Fast Cash and the timeout.
