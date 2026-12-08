# Cold build: ATM Actor Framework, run 2 (2026-12-08) - classes first, stubs, messages

The CLD ATM exam (100928D-01) built as an Actor Framework application in `C:\Temp\ATM_AF_Cold_2`.
This run measures the same morning's workflow on the AF design:
- the classes are created before the stubs;
- class members are stubbed as members (`docs/build-contract.md` §9f/§9g);
- every builder and the test agent are spawned at once;
- the contract has a `messages` section (§10).

Run 1 (`docs/cold-build-atm-af-cold-1.md`, 2026-12-06) built in waves with no stubs and took
46.7 min, most of it spent on a Bad Linkage after the library (its §3.3) and a crash during the
repair.

The inputs came from run 1: `spec.txt`, `panel.xml`, `spec-notes.txt`, the root `Accounts.txt`
and the final contract. The supplied VI and `ATM accounts.txt` came fresh from the exam's template
folder, with their hashes checked. The orchestrator changed four things in the contract:
- the `SubVIs` owner became `ATM.lvlib`, a library created after the build;
- the class terminals of the two methods became `connection: "dynamic"`, which `mode=plan`
  accepts since run 1's §3.1;
- six test entries (`kind: test`, builder `tests`);
- six messages: Card Inserted, Enter, Left Button, Right Button, Timeout from the main VI to
  `Process Command.vi` and `Handle ATM Command.vi`, and Display from `Process Command.vi` back to
  the main VI.

LabVIEW was NOT restarted: the harness refused to kill the process. The only VI in memory was
the exec-state helper, and no ATM VI.

## 1. Result

| item | result |
|---|---|
| contract | 29 entries (23 VIs, 6 tests), 6 messages; `mode=plan` ok on the first try, waves 0-8 |
| phase 0 (actor builder, alone) | typedefs `ATM State.ctl`, `Display Event.ctl`; `ATM Controller.lvlib`; `ATM Controller.lvclass` (child of `Actor`, both fields bound to their typedefs): 2.0 min |
| stubs | 17 of 21 at the first call; 4 skipped (§3.2), then 4 of 4 after the contract named their class. The two methods were stubbed AS CLASS MEMBERS and listed in the `.lvclass` |
| phase 0b (actor, alone) | `Process Command Msg` from the method STUB through Message Maker, joined to `ATM Controller.lvlib`: 1.7 min. `Do.vi` and `Send Process Command.vi` `execState 1` |
| spawn | account, ui, controller, actor (methods), main (phase 1) and tests all at once |
| verify | each builder's VIs `match` as it finished; at the end 21 match, 8 exists-only (main VI, message VI, tests), 0 differ |
| exec state | 31 of 31 executable after the library (24 application VIs, the runner, 6 test VIs) |
| library | `SubVIs\ATM.lvlib`: 15 public, 4 private (Terminate Session, Handle Enter, Handle Menu Selection, Pressed Button), folders Account / UI Texts / Controller / Main UI; all on the file route |
| Caraya | 6 test VIs, 23 tests, 0 failures on the FIRST run (generated against stubs, never regenerated); 23/23 again after the library, so run 1's Bad Linkage did not come back |
| drive of a self-contained copy (main agent, phase 2) | 29/29 + 13/13 + 6/6; card out in Idle sends nothing |
| drive of the DELIVERED VI after the library | 7/7. Card Simulator FALSE signalled in Idle: Welcome kept, input disabled. Then card in, login 12345 ("John Doe"), Balance "$550.00", and Return Card ("terminated", Card Simulator FALSE) ends the VI by itself |
| corrections by the orchestrator | one, a house rule: the main scaffold had no `error out`, so phase 2 was asked to add one. None for behaviour |
| accounts files | `ATM accounts.txt` and the root `Accounts.txt`: SHA-256 unchanged |
| agent questions | none. No crash, no dialog |

## 2. Timing

Orchestrator clock (`C:\Temp\ATM_AF_Cold_2\TIMING.md`).

| phase | clock | duration |
|---|---|---|
| setup (folder, inputs, contract edits), `mode=plan` | 09:13:03-09:13:25 | 0.4 min |
| actor phase 0: typedefs, library, class | -09:16:01 | 2.6 min |
| stubs (with the `class` fix of §3.2), actor phase 0b: message class | -09:17:42 | 1.7 min |
| actor methods (over the stubs) | -09:19:17 | 1.6 min |
| ui | -09:19:32 | 1.8 min |
| account | -09:20:18 | 2.6 min |
| tests (against stubs, NOT RUN) | -09:21:52 | 4.2 min |
| controller (against REAL callees; 34 tool uses, 6.2 min) | -09:24:20 | 6.6 min |
| first Caraya run | 09:24:20 | 23/23 |
| main phase 1 (43 tool uses, 8.3 min) | -09:26:13 | 8.5 min |
| main phase 2 (graft, error out, 8 references bound, drive) | -09:29:43 | 3.5 min |
| library, listing, exec state, Caraya again, verify, drive of the delivered VI | -09:33:19 | 3.6 min |
| **start to delivered** | **09:13:03-09:33:19** | **20.3 min** (run 1: 46.7 min) |

Agent durations are measured from the spawn at 09:17:42, except for the actor's phases 0 and 0b.

Before any builder could start, the AF design needs a phase the P/C design does not: the class,
its typedefs, its library and the message class, 4.6 min with the actor builder alone. P/C run 3
took 13.0 min. The difference is this phase plus main phase 1, which was longer than in P/C (8.5
against 7.3 min) because of the actor's launch and the Display user event. The critical path ran
phase 0 → 0b → main phase 1 → phase 2 → library. Every other builder finished while main phase 1
was still running.

## 3. Findings

### 3.1 Classes first, then stubs: the whole AF build ran in parallel

Run 1 built the AF design in waves, and the class builder and the main VI waited for their
callees. This time:
- the class existed before the stubs;
- the two methods were stubbed as class members (`classMembership: listed`);
- the message class was made by Message Maker from the method STUB.

So the actor's methods, the controller, the account and UI VIs, the main VI and the tests were
all built at once. When the real dynamic methods replaced the stubs, `Do.vi` and
`Send Process Command.vi` stayed `execState 1`, and the message class was not touched. That is
§9f's result (a caller keeps its link when the real member replaces the stub), here on a caller
that Message Maker generated.

Message Maker needs the project open, so phase 0b ran while no other agent was running. It is
the one step in the run that had to wait.

### 3.2 A vi.lib class on a pane needs the contract's `class` key, and `plan` did not say so

Four loose VIs carry a `Message Enqueuer` terminal:
- `Start ATM UI.vi`;
- `Stop ATM UI.vi`;
- `Send ATM Command.vi`;
- `Send Button Command.vi`.

`mode=plan` passed them. `lvai_generate_contract_stubs` skipped them with "terminal 'Enqueuer' is a
class object of no named class". The orchestrator added
`"class": "C:\\Program Files (x86)\\National Instruments\\LabVIEW 2026\\vi.lib\\ActorFramework\\Message Enqueuer\\Message Enqueuer.lvclass"`
to the four terminals, and the stubs were written: 4 of 4, about one minute lost.

Two gaps:
- **`plan` checked less than the stub tool.** A `ref{UDClassInst}` terminal of a VI that is no
  class member, with no `class` key, passed `plan`, and the first sign was a skipped stub. Fixed the
  same day: `plan` answers `classUnnamed` for it (`docs/build-contract.md` section 3).
- **The `class` key takes an ABSOLUTE path.** §9f says the key is "relative to `root`", but the
  stub tool also accepts a rooted path (`Path.IsPathRooted`). An installation class such as
  `Message Enqueuer.lvclass` has no sensible path relative to the build folder. §9f now says so.

### 3.3 The messages held across three builders

The main VI, `Process Command.vi` and `Handle ATM Command.vi` read the same six entries:
- Card Inserted is sent only for a TRUE value;
- Enter carries the User Input read in its own event frame;
- each button message carries its index;
- Timeout is the UI event structure's timeout frame, 10 s while a card is in;
- Display goes back as a user event after every command.

There was no orchestrator correction to behaviour. The delivered VI was driven on exactly P/C run
2's failure (card out in Idle), and nothing was inserted. The Display message runs the other way,
actor to UI, and needed no extra key in the format.

### 3.4 Smaller

- **The main scaffold had no `error out`.** This is a house rule, not behaviour, and phase 2 added
  it with the graft. The contract lists the main VI as `kind: supplied`, and a supplied VI's pane
  is not checked by `mode=verify` (`exists`). So the rule was caught only by reading the report.
- **`Initialize ATM.vi`'s `Display Event` output is not bound to `Display Event.ctl`.** The pane
  bind's file route refuses a user-event refnum (`styledControl`). LabVIEW's route was not
  tried during the build, because it needs the project, so the output is the bare refnum type. It
  works, but a later edit of the typedef will not reach this pane.
- **One coercion dot:** `Process Command.vi` feeds its `ATM State.ctl` field into
  `Handle ATM Command.vi`, whose pane is the bare cluster. The cosmetic cause is a pane that is not
  bound.
- **The ui builder left its two AIXML sources in `SubVIs\UI`.** The orchestrator moved them to
  `Scratch\ui` before the library was made, so that `lvai_create_library` would not see them.
- **`Build ATM Message.vi` formats with `$%.2f`** without forcing the period (`%.;`). On a
  station with a decimal comma it would print `$550,00`. The P/C ui builder forced it. Nothing
  checks for this.
- **An orchestrator slip in the second Caraya run:** the fixture reset copied the master file
  over `Fixtures\RA2\Accounts.txt` as well, although that fixture is different (a padded field
  and an empty line). `Empty line skipped and fields trimmed` failed. Restoring the fixture from
  the test agent's report, and keeping it as `RA2.master.txt`, gave 23/23. The test was right,
  and the reset list was wrong. A test agent that names every fixture's master file in its
  report would prevent this.
- **The graft saved the supplied VI as 26.0** (17.0 file, no pin), as settled in
  `docs/cold-build-atm-pc-cold-2.md` §3.5.
