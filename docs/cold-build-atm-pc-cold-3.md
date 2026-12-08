# Cold build: ATM Producer/Consumer, run 3 (2026-12-08) - the contract names its messages

The CLD ATM exam (100928D-01) as a Producer/Consumer application, built in `C:\Temp\ATM_PC_Cold_3`
to measure the contract's `messages` section (`docs/build-contract.md` §10) in a real build. Run
2 (`docs/cold-build-atm-pc-cold-2.md` §3.3) had a gap no check saw: the producer sent
`Card Inserted` on every Card Simulator change, the handler ignored Data, and the orchestrator
had to correct the main builder before its phase 2.

Baseline: run 2 of the evening before. The same:
- the five agents;
- the read restriction;
- pylabview throughout;
- stubs, with every builder and the test agent spawned at once;
- the library after the build, and the drive.

The inputs were taken from run 2: `spec.txt`, `panel.xml`, `spec-notes.txt` and the contract. The
supplied VI and `ATM accounts.txt` came fresh from the exam's template folder (hashes checked).

Not the same:
- **The contract has a `messages` section.** It has seven entries, Initialize, Card Inserted,
  Enter, Left Button, Right Button, Activity and Timeout, each with `sentBy`, `handledBy`, `when`,
  `data` and `effect`. Timeout is marked as "NOT enqueued: the consumer's Dequeue timed out".
- **The main builder's prompt** no longer spells out the producer's events. It says that its
  slice's `messages` name which command is sent on which event, under what condition and with what
  Data, "implement the producer exactly as they say". The controller and test prompts each got one
  sentence pointing at the messages.
- **The server includes the morning's fixes:** relative fixture paths (`FixturePaths`), and
  `Cluster To Array` typed by the cluster's field.
- LabVIEW was not restarted. The only VI in memory was the helper, and no ATM VI.

## 1. Result

| item | result |
|---|---|
| contract | 19 entries and 7 messages; `mode=plan` ok on the first try; 12 `ownerCreatedLater` warnings, 5 waves |
| stubs | 12 of 12 called VIs stubbed; the supplied VI and the tests `skipped` |
| verify | each builder's VIs `match` as it finished; at the end 12 match, 7 exists-only, 0 differ |
| exec state | 22 of 22 executable after the library (13 application VIs, the runner, 8 test VIs) |
| library | `SubVIs\ATM.lvlib`: 8 public, 4 private, folders Account / UI / Controller (as run 2) |
| Caraya | 8 test VIs, 30 tests, 0 failures on the FIRST run (generated against stubs, never regenerated); 30/30 again after the library |
| drive of a self-contained copy (main agent) | scenario 1 36/36: login, wrong account, balance, None, deposit, refused withdrawal, Fast Cash, Return Card ends the VI. Scenario 2 6/6: typing keeps the session, the timeout ends it |
| drive of the DELIVERED VI after the library | 13/13. Card Simulator FALSE signalled in Idle inserts nothing. Then card in, login 12345, Balance $550.00, and Return Card ends the VI by itself |
| corrections by the orchestrator | **none** (run 2: one, the `Card Inserted` condition) |
| accounts files | `ATM accounts.txt` and the root `Accounts.txt`: SHA-256 unchanged |
| agent questions | one, from main: back up the accounts file or drive a copy? (a copy, as in run 2). No crash, no dialog |

## 2. Timing

Orchestrator clock (`C:\Temp\ATM_PC_Cold_3\TIMING.md`).

| phase | run 3 | run 2 |
|---|---|---|
| setup (folder, inputs, messages written into the contract) | 1.0 min | 0.7 min |
| plan, stubs, spawn | in the above | in the above |
| ui | 2.3 min | 2.5 min |
| account | 3.3 min | 3.9 min |
| tests (against stubs) | 5.8 min | 5.1 min |
| controller (ran against REAL callees) | 6.5 min | 7.1 min |
| main phase 1 | 7.3 min | 6.3 min |
| first Caraya run | 10 s, 30/30 | 10 s, 31/31 |
| main phase 2 (graft, bind, render, drive 42) | 2.5 min | 3.5 min |
| library, listing, exec state, Caraya again, verify | 1.8 min | 1.4 min |
| drive of the delivered VI | 0.4 min | 0.5 min |
| **start to delivered** | **13.0 min** (08:56:11-09:09:12) | 14.6 min |
| first agent spawned to delivered | **12.0 min** | 13.9 min |

Main phase 1 is now the longest agent, ahead of the controller, and the critical path runs
through it: main phase 1 (7.3 min), then phase 2 (2.5 min), then the library (1.8 min). The
other builders finished in 2.3-6.5 min. Phase 2 started at once, with no correction to pass
on, and drove 42 expectations instead of 33.

Agent effort (harness numbers):

| agent | duration | tool uses | tokens |
|---|---|---|---|
| ui | 2.3 min | 21 | 166 k |
| account | 3.3 min | 28 | 191 k |
| tests | 5.8 min | 34 | 206 k |
| controller | 6.5 min | 39 | 231 k |
| main, phase 1 + 2 | 7.3 + 2.5 min | 28 + 13 | 228 k, then 256 k cumulative |

## 3. Findings

### 3.1 The messages closed run 2's gap with no orchestrator in between

The main builder read its slice's seven entries. Its phase-1 report gave, per message, the event
and the condition it implemented:
- Card Inserted only when the terminal reads TRUE ("FALSE sends nothing");
- Enter with the User Input read in the same frame;
- Left/Right Button as the index of the TRUE element, enqueued only for an index >= 0;
- Activity on typing;
- Initialize at the front of the queue;
- Timeout never enqueued, the dequeue's timeout taking its place.

The controller handled the same entries: Card Inserted only in Idle, Timeout only with a card,
Activity unchanged. Nothing had to be passed from one builder's report to the other. The delivered
VI was driven on exactly run 2's failure: Card Simulator signalled FALSE in Idle left the Welcome
message and the disabled input as they were.

One entry was shaped by the orchestrator's knowledge of the design, not by the spec: Timeout is
"sent" by the main VI only in the sense that its consumer makes it. A `when` that says "NOT
enqueued" was enough for both sides; the format needed no extra key.

### 3.2 Smaller

- **`Cluster To Array` on the string menus composed.** Runs 1 and 2 refused it (run 2 §3.4,
  fixed the same morning). Handle Menu Selection used it directly.
- **Fixture paths are relative.** The test agent's report says so unprompted. The path field of
  the 12-field state cluster is bundled in.
- **The test agent split `Test Handle ATM Command` into three VIs.** With three cases it was
  1405 x 1667 px, with two still 1319 x 1091, because each case carries two 12-field state
  clusters. There is one case per VI now, two of them outside the contract (listed in the project
  and the runner). Run 2 kept them in one VI, and those three cases counted 4 tests there against
  3 here, hence 30 against 31.
- **The graft saved the supplied VI as 26.0** (17.0 file, no pin), as settled in run 2 §3.5.
- **The main VI's layout reported `tangled: true`** with 38 planned crossings, within the size
  budget. The render reads cleanly, so this is cosmetic.
- **What the tests do not cover** (the agent's list): a missing accounts file; what Update Balance
  writes; 7 of 10 message types; Initialize, Card Inserted, the buttons and Activity through Handle
  ATM Command; Timeout with no card. That is the scope of run 2, and the drives cover the commands.
