# Cold build: ATM Actor Framework, run 1 (2026-12-07) - contract, waves, library, tests, drive

The CLD ATM exam (100928D-01), built COLD as an Actor Framework application in
`C:\Temp\ATM_AF_Cold_1`. It followed the P/C run (`docs/cold-build-atm-pc-cold-1.md`) and DQMH
run 11 (`docs/cold-build-atm-dqmh-cold-11.md`) and used the same process:
- `spec.txt` and `panel.xml` written once;
- a fresh build contract, checked with `mode=plan`;
- waves verified with `mode=verify`;
- the application VIs in one library;
- Caraya tests;
- the main VI driven with `lvai_running_vi`.

The supplied front panel was kept by grafting.

What "cold" meant here:
- **LabVIEW** was killed and started by `lvai_ensure_labview`.
- **Nothing old:** no old AIXML and no VI of another project.
- **Read restriction**, opening every brief: the agents read only the build folder, `docs\`,
  generic `scripts\` and the LabVIEW installation.
- **Off limits:** every other `C:\Temp\ATM*` build, `CLD-ATM*`, any `Exam` folder and the
  `docs\cold-build-atm-*` documents.
- **Backend:** pylabview throughout; NI's service was not used.

## 1. Result

| item | result |
|---|---|
| contract | 19 VIs at the start, `mode=plan` ok on the FIRST try (waves 0-6); the main builder added 4 helpers at its start (§3.6); 23 VIs |
| verify | 16 match; the 2 actor methods differ only by `dynamic` on the class terminals (§3.1) |
| actor | `ATM Controller.lvclass` (child of `Actor.lvclass`) in `Libraries\ATM Controller\ATM Controller.lvlib`; private data `ATM State` and `Display Event`, both typedefs; dynamic methods `Initialize ATM` and `Process Command`; message `Process Command Msg.lvclass` from NI's Message Maker; no overrides |
| exec state | 24/24 executable after the library: the main VI, 19 library members, the 2 methods, `Do.vi` and `Send Process Command.vi` |
| library | `SubVIs\ATM.lvlib`: 15 public, 4 private; folders Account / UI Texts / Controller / Main UI |
| project | `ATM AF.lvproj` (SourceOnly, 26.0): main VI, both libraries, `Accounts.txt`, Tests folder |
| Caraya | 19 test VIs, 59 assertions. The first full run failed with `Error 7, Bad Linkage` (§3.3). After LabVIEW re-saved the members, 59/59 passed in 38 s |
| drive, scenario 1 | 24/24. Covered: start-up state, card in, wrong account, login 23456 with the menus, deposit $200, balance $1200.00, Fast Cash $50, withdraw $5000 refused, None, Return Card. The VI ended by itself and the card was released |
| drive, scenario 2 | 4/4. Typing after 6 s kept the session. It was terminated 18 s after the card, the card was released and the VI ended by itself |
| accounts files | the template's `ATM accounts.txt`, the supplied VI and the root `Accounts.txt` are unchanged (SHA-256). The drive copy ended at 23456 = 1150.00, as the scenario computes |
| agent questions | none (`NEEDS CLARIFICATION` 0) |
| LabVIEW | ONE crash, in `lvai_layout_diagrams` `route: "labview"` with `parallel` 4 (§3.4) |

The application: 19 library VIs, the grafted main VI, the actor class and its message.

| folder (library folder) | VIs | builder |
|---|---|---|
| `SubVIs\Account` (Account) | Read Accounts, Write Accounts, Find Account, Update Balance | account |
| `SubVIs\UI` (UI Texts) | Build ATM Message, Get Menu | ui |
| `SubVIs\Controller` (Controller) | Handle ATM Command, State To Display, Configure ATM, Terminate Session, Handle Enter and Handle Menu Selection (the last three private) | controller |
| `SubVIs\Main` (Main UI) | Application File Path, Start ATM UI, Stop ATM UI, Update ATM Panel, Send ATM Command, Send Button Command, Pressed Button (private) | main |
| `Libraries\ATM Controller` | `ATM Controller.lvclass`, `ATM State.ctl`, `Display Event.ctl`, Initialize ATM, Process Command, `Process Command Msg\` (class, `Do.vi`, `Send Process Command.vi`) | actor (class-generator) |
| root | `Automatic Teller Machine (ATM).vi` (supplied, grafted) | main |

**The orchestrator decided the design in the contract and `spec-notes.txt`.** The session logic
is the one from the P/C and DQMH runs: `Handle ATM Command` on an `ATM State` cluster, with the
same commands and texts. Only where the state lives and who calls the logic are different:
- **State:** the actor's private data holds it. There is no FGV, no global and no queue of its own.
- **Commands:** the UI sends `Send Process Command` (Command, Data) to the actor's enqueuer. The
  actor's `Process Command` runs `Handle ATM Command`, stores the state and GENERATES the
  `Display Event` user event with the new Display.
- **The UI is not an actor.** It is an event loop:
  - Start ATM UI: Create User Event, `Initialize ATM` on the class constant, Launch Root Actor.
  - Register For Events, then the event loop. The loop has the button frames, `User Input` as
    activity, a timeout of 10 000 ms while a card is in, and the Display Event frame.
  - Stop ATM UI: Send Normal Stop, Destroy User Event, Simple Error Handler.
- **The first Display:** `Initialize ATM` returns it before launch, so the panel needs no round
  trip to start.

## 2. Timing

| clock | step |
|---|---|
| 07:32:58 | request; AF documents read for the design (~2 min) |
| 07:35:09-07:35:36 | LabVIEW killed, `lvai_ensure_labview` 19.3 s |
| -07:37:50 | template, `spec.txt`, `Accounts.txt`, `panel.xml`, `spec-notes.txt`, contract, project; `mode=plan` ok |
| 07:38:56 | 5 builders spawned in parallel: account, ui, controller, actor, main |
| 07:40:36 / 07:41:54 / 07:45:05 | ui, account, controller done, each verified |
| 07:45:40 | actor done (class, fields, library, methods, message; exec 4/4; Initialize run ok) |
| 07:49:18 | main done (graft, 8 references bound, exec 1, 10 stages) |
| 07:49:26-07:50:48 | library step (create, private, folders, exec 24/24, close) |
| 07:51:09-08:07:39 | Caraya agent: 19 test VIs, 59 assertions, full runner `Error 7` |
| 08:07:39-08:17:28 | link diagnosis, LabVIEW crash and restart, re-save, 59/59 |
| 08:17:28-08:19:38 | drive, file checks |
| **07:32:58-08:19:38** | **46.7 min** |

| agent | tokens | tool uses | duration |
|---|---|---|---|
| ui | 162 k | 14 | 1.7 min |
| account | 185 k | 32 | 3.0 min |
| controller | 219 k | 32 | 6.2 min |
| actor (class-generator) | 247 k | 47 | 6.7 min |
| main | 271 k | 61 | 10.3 min |
| caraya | 329 k | 93 | 16.5 min, most of it on the Bad Linkage |
| **sum** | **≈1.41 M** | **279** | |

The sum is the sum of the agents' own runs, not wall time. The builders ran in parallel.

### Compared

| run | architecture | total | spawn to grafted main VI | tests | drive |
|---|---|---|---|---|---|
| agents-8 | P/C | 1:37:54 | - | - | - |
| DQMH cold 10 (2026-11-07) | DQMH | 17.7 min | - | - | - |
| P/C cold 1 (2026-12-06) | P/C | 27.5 min | - | first run green | pass |
| DQMH cold 11 (2026-12-06) | DQMH | 36.0 min | - | 65/65 first run | 15/16 (own expectation) |
| **AF cold 1 (this run)** | **AF** | **46.7 min** | **10.4 min** | **59/59 after the repair** | **28/28** |

Where the extra time against P/C and DQMH 11 went:
- **The build itself was not slower.** The contract was ready 4.9 min after the request, and the
  grafted main VI 10.4 min after the spawn. The library was done 17.8 min after the request, all
  24 VIs executable.
- **The tests were slower** (16.5 min). Most of it was one tool defect (§3.3), which the Caraya
  agent had to find by itself.
- **The repair** took ~10 min: a diagnosis, then a LabVIEW crash in the repair attempt (§3.4) and
  a restart.
- Without §3.3 and §3.4 the run would have taken about 30 min. That is the same range as P/C cold 1
  and DQMH cold 11.
- **The AF design itself** cost about 2 min of reading (`docs/labview-actor-framework.md`) and one
  extra builder. The actor builder finished in 6.7 min, sooner than the main VI.

## 3. Findings

### 3.1 `mode=plan` refuses `connection: "dynamic"`, `mode=verify` asks for it

The contract named the class terminals of the two methods `required`/`recommended`. `mode=verify`
answered `'ATM Controller in' is dynamic, promised required`. When the contract said `dynamic`,
`mode=plan` refused it (`badConnection`: not one of required, recommended, optional). Either way
one of the two modes fails, so a class method cannot match its contract. The orchestrator put the
contract back and accepted the methods as built.

**Fix:** `plan` should accept `dynamic` for a `ref{UDClassInst}` terminal of a class member, or
`verify` should treat `dynamic` as satisfying `required`.

### 3.2 The vi-generator cannot set a description on a grafted VI

The graft kept the supplied VI's empty description. The vi-generator agent's roster has no
`lvai_set_vi_descriptions`, so the main builder could not write one. The orchestrator set it
afterwards (file route, `iconUnchanged`).

**Fix:** add `lvai_set_vi_descriptions` to the vi-generator roster, with a graft phase that uses it.

### 3.3 Sibling links written with `LinkSaveFlag 0` break a caller outside the library

The library was built with these tools, all on their file routes:
- `lvai_create_library`;
- `lvai_add_to_library` `scope: "private"`;
- `lvai_move_to_folder`.

The library was 24/24 executable in the project. The Caraya runner, which calls the members from
outside the library, failed with `Error 7, Bad Linkage`.

The diff of `Handle ATM Command.vi` before and after a LabVIEW save (`pylv_extract`):

```
before: <VIVI LinkSaveFlag="0" ... VILinkField4="1" ...><LinkSaveQualName><String>Handle Enter.vi</String>
after:  <VIVI LinkSaveFlag="2" ... VILinkField4="2" ...><LinkSaveQualName><String>Handle Enter.vi</String>
```

The name stays BARE in both. Only the flag and field 4 change, and some TypeDesc ids are
renumbered. The composer writes 0/1 for a call to a loose VI. When `add_to_library` makes caller
and callee members of the same library, LabVIEW writes 2/2, and the file route does not. A load
through the project resolves the link anyway. A load from the test runner's context does not.

The repair was a LabVIEW-route re-save of the 15 members (`lvai_layout_diagrams`
`route: "labview"`, `parallel` 1). After it the full suite passed 59/59.

The Caraya agent spent most of its 16.5 min on this. It reported "bare links to
sibling members". That was the right lead but the wrong cause: the names were bare before and
after the save.

**Fixed the same morning** (`docs/library-creation.md` §8a): the membership file route sets
`LinkSaveFlag 2` on a member's bare links to another member, as LabVIEW's add writes them, and the
file-route tests compare the flag. The fix was proven on a copy of this build: with the flags set
back, the runner failed with `Error 7`; after the corrected script, with no LabVIEW save, 59/59.

### 3.4 `lvai_layout_diagrams` `route: "labview"` with `parallel` 4 crashed LabVIEW

The first repair attempt ran over the `SubVIs` folders with `parallel` 4. LabVIEW died in the
`loadCheck` while loading `ATM.lvlib:Read Accounts.vi`:
- `DAbort 0xC8211D41`, "FPDCO not initialized";
- lane 2, 08:08:27.851;
- NI's log is copied to `Scratch\crash\`.

The tool kept answering `stillRunning` for minutes after that. Three Caraya result windows were
still open and were closed by WM_CLOSE. In hindsight LabVIEW was already dying. After a restart
the four account VIs were intact (exec 1). The rerun with `parallel` 1 was fine, 15/15.

**Fix:** on the LabVIEW route, `parallel` above 1 should be serialised, or at least refused for
members of one library. `lvai_job_status` should report a LabVIEW that has gone away instead of
`stillRunning`.

### 3.5 Class fields bound on LabVIEW's route

Both private-data fields are typedefs, one of them a user-event refnum of a cluster.
`lvai_bind_class_fields` skipped the file route (`fileRouteSkipped`, `typeMismatch`) and bound
through LabVIEW. The result was correct. The file route covers scalars only, and this is the
measured edge of it.

### 3.6 The main builder planned its helpers up front

The DQMH 11 main VI needed a second phase to fold 20 stages to 12. This time the main builder
added its four helpers to the contract BEFORE generating (a backup of the contract is kept as
`build-contract.json.bak-main`):
- Application File Path;
- Update ATM Panel;
- Send ATM Command;
- Send Button Command.

The grafted VI came out at exactly 10 stages on the first generation.

### 3.7 Smaller observations

- **User-event payload:** a cluster arrives in the Event Data Node as separate fields, one per
  element. The main builder bundled them back for `Update ATM Panel`.
- **`lvai_create_class` closed the user project** (`releaseUserProject`) and the actor builder
  reopened it. It is by design, but it is easy to miss in a parallel build: the other builders
  were not using the project at that moment.
- **The minimal project had `NI.LV.All.SourceOnly` set** from the start, so no tool answered
  `deferredSourceOnly`.
- **No overrides were needed.** The actor has no helper loop and owns no resource, and the UI
  creates and destroys the user event. The message class came from `lvai_create_message_class`
  in one call. No `Do.vi` was hand-authored.

## 4. Audit

- **Own files:** 93, hashed against 5 111 files in 54 other folders under `C:\Temp`.
- **Matches:** only the supplied template.
  - `panel.xml` equals the `panel.xml` of DQMH cold 11 and P/C cold 1, because all three are the
    same export of the same supplied VI.
  - `Scratch\main\ATM Supplied Copy.vi` equals the template copies in other builds.
- **References:** no `.json`, `.lvproj`, `.lvlib`, `.lvclass` or `.xml` of the build names
  another build's folder.
- **Accounts files:** the root `Accounts.txt` (ad4798a4…), the template's `ATM accounts.txt`
  (941d5757…) and the supplied VI (46ba3197…) are unchanged.
