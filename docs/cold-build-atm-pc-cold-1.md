# Cold build: ATM Producer/Consumer, run 1 (2026-12-06) - contract, waves, library, tests, drive

The CLD ATM exam (100928D-01), built COLD as a Producer/Consumer application (no DQMH) in
`C:\Temp\ATM_PC_Cold_1`, with the whole process CLAUDE.md prescribes since November: `spec.txt` and
`panel.xml` once, a build contract checked with `mode=plan`, waves verified with `mode=verify`, the
related VIs in one library, Caraya tests, and the main VI driven with `lvai_running_vi`. The
supplied front panel was kept (graft). Compared with the last Producer/Consumer agent build
(`docs/cold-build-atm-agents-8.md`, 2026-09-26) and the last cold DQMH build
(`docs/cold-build-atm-dqmh-cold-10.md`, 2026-11-07).

Cold, as in run 10 of the DQMH series:
- LabVIEW was not running and was started by `lvai_ensure_labview` (33.7 s, auto-save store empty).
- No old AIXML and no VI of another project. Every brief opened with the read restriction: the
  build folder, `docs\`, generic `scripts\` and the LabVIEW installation; earlier `C:\Temp\ATM*`
  and `CLD-ATM*` builds, any `Exam` folder and - stricter than run 10 - the `docs\cold-build-atm-*`
  documents were off limits.
- The contract was written fresh for this architecture, not carried over.
- Backend pylabview throughout; NI's service was not used.

## 1. Result

| item | result |
|---|---|
| contract | 13 VIs (12 at the start, 1 added in wave 4), `mode=plan` ok on the FIRST try, 0 errors, 0 warnings, 5 waves |
| verify | every wave `ok`; final `mode=verify` 12 match, 1 exists-only (the supplied VI), 0 differ |
| exec state | 13/13 executable after the library (`lvai_exec_state` over all members and the main VI) |
| library | `SubVIs\ATM.lvlib`: 8 public, 4 private members, folders Account / UI / Controller |
| project | `ATM PC.lvproj`: main VI, `ATM.lvlib`, `Accounts.txt`, Tests folder; no loose or stray entries |
| Caraya | 7 test VIs, 30 assertions, 30 passed, 0 failed (first full run; one expectation corrected before) |
| drive, scenario 1 | 27/27 expectations: start-up state, card in, wrong account, login 23456, balance $1000.00, deposit $200, withdraw $300, withdraw $5000 refused, Fast Cash $50, balance $850.00, None leaves the message, Return Card ends the VI by itself with the card released |
| drive, scenario 2 | 5/5: card in, typing after 6 s keeps the session (still Welcome after 12 s), terminated 10 s after the typing, card released, User Input disabled, VI ended by itself |
| accounts files | template `ATM accounts.txt`, the supplied VI and the root `Accounts.txt`: SHA-256 unchanged |
| agent questions | none (`NEEDS CLARIFICATION` 0); no LabVIEW crash, no dialog |

The application: 12 subVIs plus the grafted main VI.

| folder (library folder) | VIs | builder |
|---|---|---|
| `SubVIs\Account` (Account) | Read Accounts, Write Accounts (private), Find Account, Update Balance | account |
| `SubVIs\UI` (UI) | Build ATM Message, Get Menu, Set Controls Disabled (generic: control references + one boolean) | ui |
| `SubVIs\Controller` (Controller) | Terminate Session, Handle Enter, Handle Menu Selection (all private), Handle ATM Command | controller |
| `SubVIs\Main` (UI) | Update ATM Panel | main |
| root | `Automatic Teller Machine (ATM).vi` (supplied, grafted) | main |

Design, decided in the contract by the orchestrator: a queue of `ATM Command`
(`cluster{Command,Data}`); the producer's event structure sends `Enter` WITH the User Input text,
the button INDEX as text, `Activity` on typing (Update Value While Typing), and checks the queue in a
100 ms timeout frame; the consumer dequeues with a 10 000 ms timeout while a card is in (a timeout
becomes `Timeout`), calls `Handle ATM Command` with a flat 12-field `ATM State` on a shift register,
and writes the panel from the state. The menu buttons are dispatched by the TEXT of the menu item
`Get Menu` returns, so a new menu is a new case in one VI. The consumer releases the queue when it
stops; the producer notices in its timeout frame.

## 2. Timing

Orchestrator clock (`C:\Temp\ATM_PC_Cold_1\TIMING.md`).

| phase | wall clock | span |
|---|---|---|
| LabVIEW start and setup (ensure 33.7 s, build folder, `spec.txt` by pdftotext, `panel.xml` 0.3 s) | 2.1 min | 21:37:34-21:39:40 |
| contract (`Accounts.txt`, minimal project, contract, `mode=plan`, `spec-notes.txt` with the exact texts) | 2.8 min | 21:39:40-21:42:30 |
| wave 0 (ui 1.9 min, account 3.6 min incl. its wave-1 `Update Balance`), orchestrator verify 7/7 | 4.3 min | 21:42:30-21:46:50 |
| waves 1-3 (controller, authored from 21:43, generated as its callees verified), verify 4/4 | 6.9 min agent | 21:43:16-21:50:40 |
| main scaffold (authored in parallel from 21:42:50) | 10.1 min agent | 21:42:50-21:52:54 |
| wave 4: contract amended, 11 VIs listed, main phase 2 (generate `Update ATM Panel`, graft, bind, smoke drive) | 3.6 min | 21:52:54-21:56:31 |
| library and verify (create, private members, 3 folders, exec state 13/13, VI description of the main VI) | 2.2 min | 21:56:31-21:58:45 |
| Caraya tests | 5.0 min | 21:58:45-22:03:42 |
| drive, 2 scenarios | 1.4 min | 22:03:42-22:05:06 |
| **start to delivered** | **27.5 min** | 21:37:34-22:05:06 |

**The main scaffold was the critical path again.** Every subVI was built and verified by 21:50:40;
the scaffold came at 21:52:54, 2.2 min later. Its phase 2 (generate, graft, bind, drive) then took
only 2.4 min.

**Library and tests ran AFTER the main VI, in series** (7.2 min together), because tests call the
members by their qualified names, which exist only once the library does. Run 10 of the DQMH
series ran Caraya in PARALLEL with the main VI and had no library step.

Agent effort (subagent tokens and tool uses, as the harness reported them):

| agent | duration | tool uses | tokens |
|---|---|---|---|
| ui | 1.9 min | 17 | 168 k |
| account | 3.6 min | 38 | 194 k |
| controller | 6.9 min | 38 | 239 k |
| main, phase 1 + 2 | 10.1 + 2.4 min | 54 + 17 | 276 k |
| caraya | 4.4 min | 25 | 197 k |

### Against the earlier runs

| | agents-8 (P/C, 2026-09-26) | DQMH cold 10 (2026-11-07) | **P/C cold 1 (today)** |
|---|---|---|---|
| start to delivered | 1:37:54, about 1 h without the 38 min waiting for two `.lvproj` approvals | 17.7 min | **27.5 min** |
| setup + contract | no contract | 0.9 min (contract of run 8/9 reused) | 4.9 min (contract new, 12 VIs) |
| leaf agents | - | 3.7-7.5 min | 1.9-6.9 min |
| main VI agent | - | 14 min (incl. a second graft) | 10.1 min scaffold + 2.4 min phase 2 |
| library | none | none (DQMH module) | 2.2 min |
| tests | 126 Caraya tests, 0 failures | 36 assertions, in parallel | 30 assertions, 5.0 min, after the library |
| drive | `signalsJson` on the main VI | on a TEST COPY with Enter switched to Switch When Pressed | on a self-contained copy, latches pressed by key (`lvai_running_vi`), VI unchanged |
| user waits | 38 min | 0 | 0 |

Against run 10 the extra 9.8 min are: the contract written from scratch for a new architecture
(about 2 min more), the library (2.2 min) and the tests in series instead of in parallel (5 min).
The build itself - first agent to verified main VI - took 14.0 min (21:42:30-21:56:31), against
15.1 min "agents, start to last report" in run 10, which included the tests.

## 3. Findings

### 3.1 The contract held; one VI was added for the diagram budget

`mode=plan` answered `ok` on the first try, and no builder deviated from a pane. The only change
was a VI the contract did not have: the main agent's first scaffold wrote the panel updates inline
in the consumer loop and measured **15 stages** (`diagramChain`, budget 10). Moving them into
`Update ATM Panel.vi` brought it to exactly 10. The agent asked before generating it; the
orchestrator added it to the contract (builder `main`, wave 1) and it verified as `match`.
**A Producer/Consumer contract should plan a panel-update subVI from the start**: writing the
panel from the state (menus, enables, focus, card release, next timeout) is a chain of its own.

### 3.2 Control references in a scaffold: stand-ins, then bind

A Local Variable or a bound `VI Server Reference` in a scaffold binds to the SCAFFOLD's own copy
of the control, which the graft deletes. The main agent therefore used ten refnum stand-in
controls, grafted with `allowNewControls`, and `lvai_bind_control_references` replaced all ten
(two stand-ins point at one control each for User Input and Card Simulator - that worked). The
card release is a `{LV.Boolean}` Value write, not a Local Variable.

### 3.3 `lvai_set_vi_descriptions`: the file route fails on a VI without a description section

The graft carries no VI description (as in run 10). Setting it on the grafted main VI answered
`writeFailed`, `NO STRG: the bundle has no description section 0` - the supplied VI never had a
description, so it has no `STRG` resource and the file route did not create one. `route: "labview"`
(project closed) wrote it. **Fixed the same evening:** `scripts/pylv-set-description.py` creates
the block where LabVIEW's save puts it (after `BDPW`, before `ICON`); the original call repeated on
a fresh copy of the template answered `verified`, and LabVIEW kept the text through a save of its
own (`docs/lvclass-creation.md` §10c).

### 3.4 Composer: Cluster To Array on a cluster of strings came out untyped

The controller agent reported that the pylabview composer refused `Handle Menu Selection` with
"Case Structure: string selectors on a NumFloat64 wire" when the menu item was picked with
`Cluster To Array` from the Menu cluster (three strings): the array's element type was not
propagated. It used Unbundle By Name + Build Array instead. The main VI's producer uses
`Cluster To Array` on the BOOLEAN button clusters without trouble. Not reproduced in isolation
here; it belongs on `docs/pylabview-palette-coverage.md`'s list once it is.

**Reproduced and fixed 2026-12-08:** the composer typed the output as its part donor's array of
double; it is now an array of the cluster's field type (`docs/pylabview-palette-coverage.md`,
"Closed after the sweep"). This section said until then that it was not reproduced in isolation.

### 3.5 What the CLD documentation asks and AIXML cannot carry

- **Wire labels** ("labels on appropriate wires") - not authorable in AIXML; the delivered VIs have
  none. Since 2026-12-22 `lvai_set_wire_labels` writes them into the file (`docs/diagram-comments.md`). Constant labels, structure labels, free comments, VI and terminal descriptions are there.
- **ATM Messages 14 pt bold centred** is set at start-up through a Property Node; no step read it
  back.

### 3.6 Smaller

- **The producer's stop.** The queue released by the consumer ends the producer through its
  100 ms timeout frame (Get Queue Status). The agent inferred error code 1 for the released queue
  (cleared before Merge Errors, so no dialog) from the clean end of the VI; it was not read.
- **Button index -1** (a cluster signalled all-false) gives an empty menu text, which the
  controller treats as "None": no guard was needed, confirmed in the smoke drive.
- **The main VI was saved as 26.0** (the supplied file is 17.0). The project pins no save version.
- **The template's accounts file differs from the spec** (`ATM accounts.txt`: 2000 / 1500 / 800 /
  900; the spec: 550 / 1000 / 750 / 900). The application reads `Accounts.txt` beside the main VI,
  written with the spec's records; the template file stays as supplied.
- **Driving without touching the deliverable's data.** The main VI computes `Accounts.txt` from
  its own folder, so the drive ran on a self-contained COPY (`Scratch\drive`: main VI, `SubVIs`
  with `ATM.lvlib`, its own `Accounts.txt`) with nothing of the build tree in memory
  (`lvai_vis_in_memory` showed only the helper) - no second library of the same name was loaded.
  The copy's file ended at 23456 = 850.00, as the scenario computes.
- **`add_to_library`'s and `move_to_folder`'s file routes** (no LabVIEW, no project) did the
  private members and the three folders in four calls; exec state stayed 1 on every member.

## 4. Audit: nothing borrowed

- **Identical files.** The 38 `.vi`/`.xml`/`.ctl` files of the build (the drive copy excluded) were
  hashed against 4 805 such files in every other `C:\Temp\ATM*` and `CLD-ATM*` build. One matched:
  `Scratch\main\Automatic Teller Machine (ATM).vi`, the main agent's copy of the supplied TEMPLATE,
  which equals the template in `CLD-ATM-4`.
- **Paths to other builds.** No `.vi`, `.lvlib`, `.xml` or `.lvproj` in the build names another
  build, `cld-sample-exams` or an `Exam` folder.
- **What the agents read.** Every agent worked from its contract slice, `spec.txt`,
  `spec-notes.txt` and `panel.xml`; none reported reading outside the restriction.
