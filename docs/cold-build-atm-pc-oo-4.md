# Cold build: ATM Producer/Consumer with classes and a user event, run 4 (2026-12-11)

The CLD ATM exam (100928D-01) built a fourth time on the same day, in
`C:\temp\ATM_11_12_2026_new3`, with the design of runs 1-3 (`docs/cold-build-atm-pc-oo-1.md` to
`-3.md`). The user asked for the build and the time of each stage.

Taken from run 3 unchanged: `spec.txt`, `panel.xml`, `spec-notes.txt`, `Accounts.txt` and the
contract (25 entries, 8 messages; project renamed `ATM PC OO 4`). The supplied VI and
`ATM accounts.txt` came fresh from the template, hash-checked.

## 1. Result

| item | result |
|---|---|
| contract | `mode=plan` ok on the first try; 6 waves |
| phase 0 | both classes, 41 s agent time; object field alone, then the scalars |
| stubs | 17 of 17 |
| builders (agent clocks, all from about 18:07) | ui 1.9 min, store 4.5, tests 5.5, session 5.6, main phase 1 7.0 |
| Caraya | 12 test VIs, 64 tests, 0 failures (test agent, then orchestrator); 64/64 after the relink |
| graft | first try, no `projectChangeWhileParallel` |
| drive on a copy | 29/29, and 7/7 for typing as activity plus the timeout |
| library | `ATM.lvlib`: 2 classes, 7 public and 2 private VIs, folders Classes/UI/Main |
| exec state after the library | 29 of 36, then 36 of 36 after 7 class tests were regenerated (§3.1) |
| verify at the end | 17 match, 8 exists-only, 0 differ |
| drive of the DELIVERED VI | 6/6: Welcome with input disabled, card in enables it, login 12345, $550.00, Return Card ends the VI by itself |
| accounts files | SHA-256 unchanged |
| **start to delivered** | **20.1 min** (run 3: 23.1, run 2: 20.6, run 1: 32.4) |

Things added outside the contract: four main helpers (Enqueue ATM Command, Enqueue Pressed Button,
Publish Display, Initialize ATM Queue); 5 split test VIs and `Write Accounts Fixture.vi`.

## 2. Timing (orchestrator clock, `C:\temp\ATM_11_12_2026_new3\TIMING.md`)

| stage | duration |
|---|---|
| setup (inputs reused, LabVIEW reused, plan) | 0.6 min |
| phase 0 + stubs | 1.2 min |
| ui / store / tests / session / main phase 1 (parallel) | 2.8 / 5.5 / 6.6 / 6.7 / 8.1 min |
| Caraya | 0.2 min |
| main phase 2: graft, bind, drive | 2.4 min |
| listing, library with the 56003 detour, folders | 2.2 min |
| exec state 36 VIs | 2.0 min |
| test relink (7 regenerated) | 3.4 min |
| verify, drive of the delivered VI | 0.3 min |

The critical path was main phase 1 this time, not the tests (run 3: 13.2 min). The test agent
did not build cold: it ADAPTED run 2's test AIXML to this contract and generated all 12 test VIs
in one batch. The prompt also told it that `Initialize.vi` sets the Accounts File, the gap that
cost run 3 its hand-written class tests. Without the 56003 detour the build would have ended
about 5 min earlier.

## 3. Findings

### 3.1 `lvai_create_library` stopped after 4 items with 56003 and left the tests unrelinked

`lvai_create_library` with 9 items added the two classes, Build ATM Message and Get Menu, then
answered 56003 on `Update ATM Panel.vi`. Its `openCallers` step had opened the 12 test VIs, but
the caller save after the adds never ran. The 7 test VIs that call class methods kept the
unqualified links (`Missing subVI Account Store.lvclass:Initialize.vi`, "Refers to a missing
LabVIEW class"). The answer named nothing of that: no `callersLeftBroken`, `ok: false` and a note
about another open project only.

Two causes are possible; this run did not separate them:
- LabVIEW had been running since 16:38 and had built run 3 (same names, `ATM.lvlib` in
  `C:\Temp\ATM_11_12_2026_new2`). `restart: "ifNeeded"` found no project, no VI window and no user
  VI in memory, and did not restart.
- The project's main VI entry pointed at the drive COPY at that moment (§3.2), and that copy
  calls a same-named `Update ATM Panel.vi` in `Scratch\main\Hier`.

Recovery: `restart: "always"`, the remaining 7 items by the file route (5 public, 2 private), the
project entry repaired by hand, and the test agent regenerated the 7 tests with qualified names
(3.1 min).

Fixed the same day: a stop inside the add loop saves the opened callers and names any it could
not save as `callersLeftUnrelinked` (`docs/library-creation.md`, after the `callersLeftBroken`
paragraph). Not measured against a live 56003.

### 3.2 A project close re-pointed the main VI to the drive copy; `projectRewrite` said "reorderedOnly"

Main phase 2 grafted (the graft closes and REOPENS the project) and then drove a copy of the whole
hierarchy in `Scratch\main\Hier`, with the project active. The next project close (by
`lvai_add_vis_to_project`, 18:16:49) saved LabVIEW's copy of the `.lvproj`. In it the main VI's
item had `URL="../Scratch/main/Hier/Automatic Teller Machine (ATM).vi"`. The backups show the
change: the file before that save had `../Automatic Teller Machine (ATM).vi`.

That close answered `projectRewrite.reorderedOnly: true`, "every item ... is as it was". The diff
compares items by name, so a changed URL passes for a reorder. Repaired by hand with the project
closed.

Fixed the same day: `items.urlChanged` names such an entry and the close answers a `warning`
(`docs/save-version.md` §3, regression test from this run's real pair).

Consequence for the build: a hierarchy-copy drive must not run while the project is active. Or
the orchestrator must close the project after the graft and before the drive. Run 3 drove the
same way and no URL change was noticed; its project was not checked for it.

### 3.3 Smaller

- **Store builder's format.** Write Accounts writes the balance with `%.2f`. Run 3's builder chose
  `%.;%.2f`, which writes `550.00` on a station with a comma locale too. This station writes
  `550.00` either way.
- **Store builder's assumption.** Deposit and Withdraw answer New Balance 0 for an amount <= 0.
  The contract does not say.
- **Session builder's assumption.** A deposit the store refuses (account missing) shows Verification
  Failed and goes back to Menu.
- **Main builder.** The Display user event carries a one-element cluster `{Display}`, so the Event
  Data Node gives the whole Display. The `error out` indicator the graft adds sits on the panel in
  LabVIEW's default style.
- **Save version.** The graft saved the supplied 17.0 VI as 26.0 (no pin), as in runs 1-3.
- **Not covered by the tests**, per the test agent: Fast Cash and Withdraw through the menu, None,
  Activity, unknown commands, a non-numeric deposit amount, Write Accounts and Apply Amount on their
  own, and the UI and main helpers. The session builder's scenarios and the main drives cover
  Fast Cash, Withdraw, None, Activity, the non-numeric amount and the timeout.
