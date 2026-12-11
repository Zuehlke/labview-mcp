# Cold build: ATM Producer/Consumer with classes and a user event, run 1 (2026-12-11)

The CLD ATM exam (100928D-01) built in `C:\Temp\ATM_11_12_2026` as a Producer/Consumer
application, this time with object-oriented state and a user event. The user asked for the build
and for the time of each stage.

Baseline: P/C run 3 (`docs/cold-build-atm-pc-cold-3.md`). The same:
- `spec.txt`, `panel.xml`, `Accounts.txt` taken from it;
- the supplied VI and `ATM accounts.txt` fresh from the template, with their hashes checked;
- the contract with a `messages` section;
- stubs, then every builder and the test agent spawned at once;
- the library after the build, and pylabview throughout.

What is new is the design, written by the orchestrator into `spec-notes.txt` and a new contract:
- **`Account Store.lvclass`**: private data `Accounts File`. Seven static methods: Initialize, Read
  Accounts, Write Accounts, Find Account, Apply Amount, Deposit, Withdraw.
- **`ATM Session.lvclass`**: private data is an Account Store OBJECT plus 12 scalars. It replaces
  run 3's 12-field state cluster and lives on the consumer's shift register. Five methods: Handle
  ATM Command, Handle Enter, Handle Menu Selection, Terminate Session, Get Display.
- **The "Display" user event.** The consumer generates it after every command, with Get Display's
  cluster. The producer's Event Structure handles it beside the panel events and writes the panel,
  so the consumer never touches the panel.
- **The contract**: 25 entries and 8 messages. The eighth, `Display`, is sent and handled by the
  main VI itself, and `mode=plan` accepted that.
- **Phase 0**: the classes, by `labview-class-generator` alone, before the stubs (§9f).

## 1. Result

| item | result |
|---|---|
| contract | `mode=plan` ok on the first try; 6 waves |
| phase 0 | both classes, 64 s; the object field first (added alone, then the scalars) |
| stubs | 17 of 17. The 12 class members were stubbed as members and listed in their class |
| verify at the end | 17 match, 8 exists-only, 0 differ |
| exec state after the library | 33 of 33, once the test VIs were regenerated (§3.2) |
| Caraya | 9 test VIs (two split off for the size budget), 51 tests, 0 failures on the FIRST run against real subjects. 51/51 again after the repair |
| drive on a copy (main, phase 2) | 17/17 and 6/6: typing keeps the session, the timeout ends it |
| drive of the DELIVERED VI | 10/10. Card Simulator FALSE in Idle inserts nothing; login 12345, $550.00, Return Card ends the VI by itself |
| corrections by the orchestrator | none for behaviour or contract |
| accounts files | SHA-256 unchanged |
| LabVIEW | one crash (§3.1), restarted with `lvai_ensure_labview` |

The main builder added four helpers outside the contract to keep the main diagram within budget:
`Start ATM Queue`, `Next ATM Command`, `Enqueue Button Command` and `Send Display`. The test agent
added `Start Test Session.vi`. `lvai_generate_test` was denied by the session's auto-mode
permission check, and the agent composed the same shape with `lvai_generate_vi`.

## 2. Timing (orchestrator clock, `C:\Temp\ATM_11_12_2026\TIMING.md`)

| stage | duration |
|---|---|
| setup: read the exam and earlier runs, design, contract, plan | 3.1 min |
| phase 0: two classes | 1.3 min |
| stubs | 0.2 min |
| ui / store / session (parallel) | 3.0 / 5.8 / 7.3 min |
| main phase 1 / tests (parallel) | 10.2 / 10.7 min |
| first Caraya run | 0.6 min |
| main phase 2, including the crash and the restart | 10.0 min |
| library, folders, listing, exec state | 2.5 min |
| test relink after the library | 4.8 min |
| verify and drive of the delivered VI | 0.4 min |
| **start to delivered** | **32.4 min** (run 3: 13.0 min with no classes) |

About 9 minutes were lost: 2.7 min of refused grafts, 1.8 min for the crash and restart, and
4.8 min for the relink. Without them the run would have been about 23 min. The OO design itself
cost phase 0 (1.5 min with the stubs) and a longer main phase 1, which had the user event to
build.

## 3. Findings

### 3.1 The crash was Windows' shell, and NI's log pointed elsewhere

Main phase 2 had its graft refused three times (`projectChangeWhileParallel`). Each time, the
ORCHESTRATOR's own `lvai_run_caraya_tests` was running beside it. The fourth try opened the
project and answered `0x800706BE`.

**What first looked like the cause, and was not.** The agent read NI's log. It ended at 14:10:10 in
a "Wiring insanity" DWarn with a native stack, and the agent reported that as the crash. Two facts
rule it out:
- the Caraya run completed until 14:12:07;
- WER wrote the real dump at 14:13:45.

**The real crash.** The dump: `0xC0000409` in `Windows.FileExplorer.Common.dll+0x12B45`. That is the
shell fail-fast of `docs/labview-crash-signatures.md` (2026-12-07), which a project open sets off by
starting NI MAX's `nimxsoffline.exe`.

Changed:
- `labviewHealth.lastCrash` now reads the newest WER dump (`WerCrashDumps`);
- CLAUDE.md sends a reader there first;
- the brief and CLAUDE.md say the orchestrator makes no LabVIEW call while an agent grafts.

### 3.2 A library holding a class leaves unlisted callers broken, and `ok: true` hid it

`lvai_create_library` took both classes and the nine plain VIs on LabVIEW's route. The test VIs
were not in the project yet. The answer was `ok: true`. The broken callers appeared only inside the
`addMembers` step, under `callers.notInProject`.

Afterwards:
- the 8 test VIs that call class members read eBad;
- the 2 that call only plain VIs loaded fine.

The test agent regenerated the 8 with library-qualified Call targets.

Changed:
- `callersLeftBroken` at the top of both tools' answers;
- the brief and CLAUDE.md list every VI, tests included, in the project before the library;
- details in `docs/library-creation.md`.

### 3.3 Smaller

- **A slow read caused a false timeout.** In the first drive on the copy, one `lvai_running_vi` read
  took 8.1 s, and the 10 s inactivity timeout correctly ended the session mid-scenario. The re-run
  signalled the typed input, which counts as activity.
- **The graft saved the supplied 17.0 VI as 26.0** (no pin), as in run 3.
- **Not covered by the tests**, per the test agent: Activity, Timeout with no card, the None button,
  and a non-numeric amount. The drives cover all but the last.
