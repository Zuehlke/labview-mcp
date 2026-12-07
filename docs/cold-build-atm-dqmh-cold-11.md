# Cold build: ATM DQMH, run 11 (2026-12-06) - contract, waves, library, tests, drive

The CLD ATM exam (100928D-01), built COLD as a DQMH application in `C:\Temp\ATM_DQMH_Cold_11`,
right after the Producer/Consumer run of the same evening (`docs/cold-build-atm-pc-cold-1.md`) and
with the same process:
- `spec.txt` and `panel.xml` written once;
- a fresh build contract, checked with `mode=plan`;
- waves verified with `mode=verify`;
- the application VIs in one library;
- Caraya tests;
- the main VI driven with `lvai_running_vi`.

The supplied front panel was kept by grafting. The run is compared with that P/C run, with the last
cold DQMH run (`docs/cold-build-atm-dqmh-cold-10.md`, 2026-11-07) and with the last P/C agent build
(`docs/cold-build-atm-agents-8.md`).

What "cold" meant here:
- **LabVIEW** was killed and started by `lvai_ensure_labview`.
- **Nothing old:** no old AIXML and no VI of another project.
- **Read restriction**, opening every brief: the agents read only the build folder, `docs\`,
  generic `scripts\` and the LabVIEW installation.
- **Off limits:** every other `C:\Temp\ATM*` build (the P/C run of an hour earlier included),
  `CLD-ATM*`, any `Exam` folder and the `docs\cold-build-atm-*` documents.
- **The orchestrator was held to it as well.** Copying the project file and `spec-notes.txt` from
  the P/C build was refused by the auto-mode classifier, so both were written fresh.
- **Backend:** pylabview throughout; NI's service was not used.

## 1. Result

| item | result |
|---|---|
| contract | 16 VIs at the start, `mode=plan` ok on the FIRST try; 4 added by the main builder in phase 2 (§3.1); 20 VIs, waves 0-4 |
| verify | every wave `ok`, 0 differ; the handlers re-verified by the orchestrator before placing |
| DQMH module | `Libraries\ATM Controller\ATM Controller.lvlib`, Singleton, no Do Something; 2 Request-and-Wait-for-Reply events; module data field `ATM State`; `lvai_dqmh_validate_module` PASS |
| exec state | 21/21 executable after the library: the main VI, the module's `Main.vi` and the 19 library members |
| library | `SubVIs\ATM.lvlib`: 14 public, 5 private; folders Main UI / Handlers / Controller / Account / UI Texts |
| project | `ATM DQMH.lvproj`: main VI, `ATM.lvlib`, the module under Modules, its tester, `Accounts.txt`, Tests folder; the closing sweep found no strays |
| Caraya | 17 test VIs, 65 assertions, 65 passed, 0 failed, on the first full run; the suite ran in 22 s |
| drive, scenario 1 | 16 checks, 15 pass; the one miss was the orchestrator's own expectation, not a spec requirement (§3.5). Covered: start-up state, card in, wrong account, login 23456 with the menus, deposit $200, balance $1200.00, Fast Cash $50, withdraw $5000 refused, Return Card ends the VI by itself with the card released |
| drive, scenario 2 | 4/4: card in, typing after 6 s keeps the session (still Welcome 12 s after the card), terminated 18 s after the card, card released, VI ended by itself; the module's `Main.vi` idle afterwards |
| accounts files | the template's `ATM accounts.txt`, the supplied VI and the root `Accounts.txt` are unchanged (SHA-256); the drive copy's file ended at 23456 = 1150.00, as the scenario computes |
| agent questions | none (`NEEDS CLARIFICATION` 0); no LabVIEW crash, no dialog |

The application: 19 library VIs, the grafted main VI, and the DQMH module.

| folder (library folder) | VIs | builder |
|---|---|---|
| `SubVIs\Account` (Account) | Read Accounts, Write Accounts, Find Account, Update Balance | account |
| `SubVIs\UI` (UI Texts) | Build ATM Message, Get Menu, Set Controls Disabled (private) | ui |
| `SubVIs\Controller` (Controller) | Handle ATM Command, State To Display, Terminate Session, Handle Enter, Handle Menu Selection (the last three private) | controller |
| `SubVIs\Handlers` (Handlers) | Configure Core, Process Command Core - the module's handler bodies, public because the module's `Main.vi` calls them | controller |
| `SubVIs\Main` (Main UI) | Start ATM UI, Pressed Button, Run ATM Command, Stop ATM Controller, Update ATM Panel (private) | main |
| `Libraries\ATM Controller` | the DQMH module: 68 files from Delacor's scripting | dqmh |
| root | `Automatic Teller Machine (ATM).vi` (supplied, grafted) | main |

**The design was decided in the contract and `spec-notes.txt` by the orchestrator.** The session
logic is the same as in the P/C run: `Handle ATM Command` on a flat 12-field `ATM State`, with the
same commands and texts. What changes is where the state lives and who calls the logic:
- **State:** it lives in the module's data cluster (field `ATM State`), never in an FGV
  (dqmh-patterns §12).
- **Events:** two Request-and-Wait-for-Reply events.
  - `Configure` takes `Accounts File` and replies with `Display`.
  - `Process Command` takes `Command` and `Data` and replies with `Display`.
- **Handlers:** each event's handler is a plain subVI. Its terminals are named after the event's
  arguments, the reply field, and `ATM State in`/`ATM State out`. `lvai_dqmh_place_handler` wires
  them by name.
- **Main VI:** an event UI with NO queue of its own and one event loop.
  - Every user action is one `Process Command`, and the panel is written from each reply's
    `Display`.
  - The event structure's timeout is 10 000 ms while a card is in and sends `Timeout`.
  - Typing has its own frame, so it restarts the timeout.
  - `Error Reported` is registered and stops the loop.

## 2. Timing

Orchestrator clock (`C:\Temp\ATM_DQMH_Cold_11\TIMING.md`). The five agents started together at
about 22:44:30.

| phase | wall clock | span |
|---|---|---|
| LabVIEW restart and setup (ensure 2 calls, build folder, `spec.txt`, `panel.xml`, `Accounts.txt`), contract and `mode=plan`, `spec-notes.txt`, minimal project, project opened | 2.9 min | 22:40:44-22:43:39 |
| ui (3 VIs, wave 0) | 3.2 min agent | 22:44:47-22:47:58 |
| account (3 VIs wave 0 + `Update Balance` wave 1) | 4.5 min agent | 22:44:44-22:49:11 |
| DQMH: module (`new_module` 144 s), 2 events in one call, module data field | 4.1 min agent | 22:44:42-22:48:45 |
| controller (5 controller VIs + 2 handlers, generated as their callees verified) | 9.3 min agent | 22:44:46-22:54:02 |
| handlers placed (`place_handler`, both in one call; validate, run of Configure) | 1.6 min agent | 22:54:41-22:56:18 |
| main phase 1: `Update ATM Panel`, scaffold authored - **20 stages** | 10.7 min agent | 22:44:47-22:55:27 |
| main phase 2: 4 fold subVIs, contract entries, scaffold (12 stages), graft, bind | 6.8 min agent | 22:56:35-23:03:22 |
| library (project closed, create with 14, 5 private, 5 folders, exec state 21/21, close) | 1.8 min | 23:03:22-23:05:11 |
| Caraya tests | 9.2 min | 23:05:31-23:14:44 |
| drive, 2 scenarios, file checks | 2.0 min | 23:14:44-23:16:47 |
| **start to delivered** | **36.0 min** | 22:40:44-23:16:47 |

**The main VI was the critical path, and by more than in the P/C run.**
- Every subVI and the module were ready at 22:56:18.
- The main builder's first phase ended at 22:55:27 with a scaffold of twice the size budget.
- Folding it cost a second phase of 6.8 min.
- First agent to a verified, grafted main VI took **18.9 min** (22:44:30-23:03:22), against
  14.0 min in the P/C run.

**Library and tests again ran in SERIES after the main VI** (11.0 min together), because the tests
call the members by their qualified names.

Agent effort (subagent tokens and tool uses, as the harness reported them; durations are the
harness's):

| agent | duration | tool uses | tokens |
|---|---|---|---|
| ui | 3.6 min | 18 | 166 k |
| account | 4.9 min | 30 | 187 k |
| controller (incl. handlers) | 9.8 min | 53 | 255 k |
| dqmh, phase 1 + 2 | 4.5 + 1.9 min | 18 + 14 | 133 k |
| main, phase 1 + 2 | 11.4 + 7.8 min | 49 + 39 | 349 k |
| caraya | 9.7 min | 45 | 246 k |
| **sum** | | **266** | **1.34 M** (P/C cold 1: 1.07 M) |

### Against the earlier runs

| | agents-8 (P/C, 2026-09-26) | DQMH cold 10 (2026-11-07) | P/C cold 1 (today) | **DQMH cold 11 (today)** |
|---|---|---|---|---|
| start to delivered | 1:37:54 (about 1 h without 38 min of waiting) | 17.7 min | 27.5 min | **36.0 min** |
| setup + contract | no contract | 0.9 min (contract of run 8/9 reused) | 4.9 min (new, 12 VIs) | 2.9 min (new, 16 VIs) |
| leaf agents | - | 3.7-7.5 min | 1.9-6.9 min | 3.2-9.3 min |
| DQMH module | - | 6.5 min (about 3 waiting for handlers) | - | 4.1 + 1.6 min |
| main VI agent | - | 14 min (incl. a second graft) | 10.1 + 2.4 min | 10.7 + 6.8 min |
| first agent to grafted main VI | - | (inside the 15.1 min agent span) | 14.0 min | 18.9 min |
| library | none | none | 2.2 min | 1.8 min |
| tests | 126 Caraya tests, 0 failures | 36 assertions, in parallel | 30 assertions, 5.0 min, after the library | 65 assertions, 9.2 min, after the library |
| drive | `signalsJson` on the main VI | test copy with Enter switched to Switch When Pressed | self-contained copy, latches pressed by key | the same, 20 checks |
| user waits | 38 min | 0 | 0 | 0 |

**Against P/C cold 1 the extra 8.5 min come from two things:**
- **The main VI's fold:** a second agent phase of 6.8 min, against 2.4 min for the P/C main VI's
  phase 2.
- **A test suite twice the size:** 9.2 min against 5.0. The handler cores and `Pressed Button` are
  subjects of their own, and four Handle ATM Command chains were hand-authored.

The DQMH module itself cost no time on the critical path. It was ready, handlers placed, at
22:56:18, while the main builder was still in its first phase.

**Against DQMH cold 10 the gap is 18.3 min.** The items below add up to more, because run 10 lost
time of its own: a second graft and drive, about 2.5 min.

| difference | cost |
|---|---|
| tests in series instead of in parallel | 9.2 min |
| the main VI's fold (absent in run 10) | about 6.8 min |
| the library step (run 10 had none) | 1.8 min |
| a contract written from scratch instead of reused | about 2 min |
| a separate drive step (run 10's main agent drove the VI itself) | 2.0 min |

## 3. Findings

### 3.1 The main VI of a DQMH UI needs start-up and shut-down subVIs in the contract

The main builder's scaffold measured **20 stages** against the budget of 10:
- 6 before the loop: path, Start Module, Synchronize, Configure, panel update, merge;
- 9 in the loop: a button frame 3 deep, then Process Command and the panel update;
- 5 after the loop: Unregister, Clear Errors, Stop Module, Merge Errors, Simple Error Handler.

The P/C main VI had come to 15 with the same panel-update subVI. The builder stopped before
generating and proposed four subVIs. The orchestrator approved them and let the builder add them
to the contract itself: its own builder, its own entries, a backup kept, and `mode=plan` ok. That
deviates from "the orchestrator writes the contract" and saved a round trip.
- `Start ATM UI`: Start Module, Synchronize, Configure, the panel update and the start-up property
  writes. Its output is the `Error Reported` event refnum.
- `Pressed Button`: a cluster of booleans in, the index of the TRUE element out.
- `Run ATM Command`: Process Command, then the panel update.
- `Stop ATM Controller`: Clear Errors, Stop Module (wait), merge, Simple Error Handler.

The scaffold then came to 12 stages, rendered at 1431 x 498 px, well inside 1920 x 1080.

**A DQMH UI contract should plan these from the start.** The module's life cycle adds about 8 stages
to the main VI that a queue-based UI does not have.

### 3.2 Handlers as separate subVIs, placed by name: first try

The controller agent built `Configure Core` and `Process Command Core` against the contract and
never touched DQMH. The DQMH agent placed both in ONE `lvai_dqmh_place_handler` call:
- `Variant To Data`'s error went to the handler's `error in`;
- `Display` went to the reply, and the handler's `error out` to the reply's error only;
- `ATM State in` and `ATM State out` went on the module data field. Configure Core has no
  `ATM State in`, so its handler only writes the field.

After placing:
- `Main.vi` was laid out whole: 185 moves, 1851 x 1019 px.
- The module validated, PASS.
- A scratch VI ran Start Module, Configure and Stop Module and returned the exact Welcome
  `Display`.

The split kept the DQMH agent's own time to 5.7 min, against 6.5 in run 10, which waited for the
handlers inside one agent.

**`place_handler` stripped the compiled code inside the call:** it closed and reopened the project
itself. It did not answer `deferredSourceOnly`. No overlap was detected, because at 22:54-22:56 the
only other agent working was the main builder, between tool calls. The project file came out
unchanged.

### 3.3 Error Reported: the frame is named after the payload type's label

The main builder's first selector, `<Error Reported>`, followed the module's tester. The composer
refused it: a user event registered from the UNBUNDLED element takes its name from the payload
type's label, so the selector that worked is `<Error Reported Argument>: User Event`. The
`Error` field of the Event Data Node was wired as in the tester.

### 3.4 The minimal project left "Separate compiled code" off

The DQMH agent's `audit` flagged `Module Data--cluster.ctl` as saved WITH compiled code.
`lvai_dqmh_add_module_data` saves the `.ctl` through LabVIEW, and the orchestrator's minimal
`.lvproj` (§2 of `lvai_lvproj_reference`) does not set `NI.LV.All.SourceOnly`, so new project
items keep their compiled code. Delacor's own files were source-only. The same minimal project
served the P/C run, where no tool saved a new item through LabVIEW. **Open:** the minimal project
should carry `SourceOnly` true, or the tools that save through LabVIEW should strip afterwards. Not
changed tonight.

### 3.5 The drive: one wrong expectation, the rest as the spec says

- **User Input in the main menu.** The orchestrator expected User Input to be disabled there; the
  VI leaves it enabled. The spec disables it at start-up and on Return Card only. Its Deposit and
  Withdraw steps focus the cursor in it, so enabled is a legitimate reading. Not a defect.
- **Release.** Return Card and the timeout both released Card Simulator and ended the VI by
  itself. The module's `Main.vi` was idle afterwards, so `Stop ATM Controller` stopped the module.
- **Timeout.** Typing counted as activity: 12 s after the card, 6 s after the typing, the session
  was still on, and it was terminated 6 s later.

### 3.6 Choices the builders made where the contract was silent

Each one was reported, and the tests assert it as such:
- `Update Balance` on an unknown account answers New Balance 0 and Success false. A write error
  appears only on `error out`, not in Success.
- `Read Accounts` trims every field, not only skipping empty lines.
- A failed DEPOSIT shows "Withdrawal Failed", because the contract names no deposit-failure
  message. It cannot happen through the UI, since the account was verified at login.
- `Handle Menu Selection` reads the accounts file before its case structure. That keeps the chain
  at 10, and a read error counts only in the Balance Inquiry branch.

### 3.7 Smaller

- **Save version.** The graft saved the main VI as 26.0; the supplied file is 17.0. The project
  pins no save version.
- **`new_module` took 144 s.** It answered `stillRunning` and was collected three times with
  `lvai_job_status`, without trouble.
- **Library file routes.** Five private members and five folders took five calls with no LabVIEW.
  `create_library` itself goes through LabVIEW, which is why the project was closed first. Exec
  state stayed 1 on all 21 VIs.
- **Library scope and tests.** The tests call public members only. Of the 19, the five private ones
  were exactly those no test needs. Their behaviour is covered through `Handle ATM Command` and the
  drive.
- **Contract fields.** The builders' panes matched the contract throughout. The `owner` field the
  CLAUDE.md wording names is absent from these entries, as in the P/C contract;
  `lvai_check_build_contract` does not ask for it.

## 4. Audit: nothing borrowed

- **Identical files.** 67 `.vi`/`.xml`/`.ctl` files of the build, without the drive copy and the
  Delacor-generated module, were hashed against 3 032 such files in 53 other `C:\Temp\ATM*` and
  `CLD-ATM*` folders. Two matched, both the supplied template:
  - `Scratch\main\ATM Supplied Copy.vi`, the main builder's copy of the template, equals the
    template in `CLD-ATM-4`;
  - `panel.xml`, the reader's export of that same template, equals the P/C run's `panel.xml`.
- **Paths to other builds.** No `.vi`, `.lvlib`, `.ctl`, `.xml`, `.json` or `.lvproj` in the build
  names another build, `CLD-ATM*` or an `Exam` folder.
- **What the agents read.** Every agent worked from its contract slice, `spec.txt`,
  `spec-notes.txt` and `panel.xml`. The main builder exported the module's own tester for the event
  spellings, which is inside the build folder. None reported reading outside the restriction.
