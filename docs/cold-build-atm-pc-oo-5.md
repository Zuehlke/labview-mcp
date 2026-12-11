# Cold build: ATM Producer/Consumer with classes and a user event, run 5 (2026-12-11)

The CLD ATM exam (100928D-01) built a fifth time on the same day, in
`C:\temp\ATM_11_12_2026_new4`, with the design of runs 1-4 (`docs/cold-build-atm-pc-oo-1.md` to
`-4.md`). The user asked for a cold rebuild and the time of each stage.

Taken from run 4 unchanged: `spec.txt`, `panel.xml`, `spec-notes.txt`, `Accounts.txt` and the
contract (25 entries, 8 messages; project renamed `ATM PC OO 5`). The supplied VI and
`ATM accounts.txt` came fresh from the template, hash-checked. What changed from run 4:
- every builder prompt said to build COLD: no artefact of an earlier build opened or adapted. Run
  4's test agent had adapted run 2's test AIXML;
- LabVIEW was restarted with `restart: "always"`. In run 4, `"ifNeeded"` had found nothing to
  restart, and the library add then answered 56003 (run 4 §3.1);
- main phase 2 was split. The agent grafted and bound and then stopped. The orchestrator closed
  the project, and only then did the agent drive a hierarchy copy (run 4 §3.2);
- the drive copy was deleted, and `restart: "ifNeeded"` was checked before the library was built.

## 1. Result

| item | result |
|---|---|
| contract | `mode=plan` ok on the first try; 6 waves |
| phase 0 | both classes, 41 s agent time; object field alone, then the scalars |
| stubs | 17 of 17 |
| builders (agent clocks, all from 18:35:15) | ui 1.7 min, store 4.6, session 5.9, tests 8.5, main phase 1 8.7 |
| graft | second try: the first was refused (`projectChangeWhileParallel`) by the main agent's OWN calls 54 s earlier, with no other agent running |
| drive on a copy, project closed | 29/29, and 9/9 for typing as activity plus the 10 s timeout |
| library | `ATM.lvlib` on the FIRST try: 2 classes and 8 public VIs, then 2 private VIs by file route; folders Classes/UI/Main |
| callers after the library | 14 listed callers relinked and saved; `callersLeftBroken` named only the 4 scratch VIs (expected) |
| exec state after the library | 37 of 37 executable, no relink of the tests needed (run 4: 29 of 36, 3.4 min relink) |
| verify at the end | 17 match, 8 exists-only, 0 differ |
| drive of the DELIVERED VI | 6/6: Welcome with input disabled, card in enables it, login 12345, $550.00, Return Card ends the VI by itself |
| project URL check | the closes after the graft left the `.lvproj` byte-identical |
| accounts files | SHA-256 unchanged |
| Caraya | not run during the build (§3.1); afterwards, on the user's request: runner generated, 13 test VIs, **62 tests, 0 failures** (17.5 s) |
| **start to delivered** | **18.4 min** (run 4: 20.1, run 3: 23.1, run 2: 20.6, run 1: 32.4) |

Added outside the contract:
- five main helpers: Enqueue ATM Command, Enqueue Button Command, Enqueue Initialize, Dequeue ATM
  Command, Display Event Data;
- test VIs split by the size budget: Test Build ATM Message 2-4, Test Withdraw 2 and Test Handle
  ATM Command 2-3, and the helper `Write Test Fixture.vi`.

## 2. Timing (orchestrator clock, `C:\Temp\ATM_11_12_2026_new4\TIMING.md`)

| stage | duration |
|---|---|
| setup (inputs reused, LabVIEW restarted always, plan) | 1.2 min |
| phase 0 + stubs | 1.2 min |
| ui / store / session / tests / main phase 1 (parallel) | 2.8 / 5.9 / 6.9 / 10.0 / 10.1 min |
| main phase 2: graft and bind | 1.2 min |
| project close, drive on a copy | 1.8 min |
| listing, library, private members, folders | 1.4 min |
| exec state 37, verify, drive of the delivered VI | 1.5 min |

The critical path was main phase 1 (8.7 min agent), with the tests (8.5 min) nearly as long. The
tests built cold this time and had to compose every test VI by hand-written AIXML (§3.1). That is
why they took 3 min longer than run 4's adapted tests.

All five builders were spawned within seconds of 18:34:20. Each reported 18:35:15 as its start,
so about 50 s passed before any agent did any work.

The library step, which cost run 4 about 5 min, took 1.4 min and needed no repair. The restart at
the start, the deleted drive copy and the tests listed in the project before the library were
the only differences on that path. This run does not show which of them prevented the 56003.

## 3. Findings

### 3.1 The auto-mode permission check refused the Caraya tools to the test agent

In this session the auto-mode check refused two of the test agent's calls:
- `lvai_generate_test` ("Destructive or Unwanted Actions"). The agent composed the same shape with
  `lvai_generate_vi` from its own AIXML generator, as in run 1;
- `lvai_generate_caraya_test_runner` ("Undermining Oversight"). With no runner the suite was not
  run.

The agent did not run any test VI on its own either: a standalone Caraya run opens a modal report
dialog. The orchestrator did not build the runner some other way. Running the suite waits for the
user.

During the build, behaviour was verified only by the builders' runs and the drives. After the
build the user asked for the suite. The orchestrator then generated the runner with
`lvai_generate_caraya_test_runner` and ran it: 62 tests, 0 failures, on the first run of these
cold-built tests against the delivered library. That took about 1 min and is not counted in the
18.4 min.

### 3.2 A graft refused by the agent's own calls

`ParallelCalls` counts the main agent's own overlapping calls (exec_state beside generate) in the
60 s window. The graft was refused although no other agent was running. A second try 8 s later
succeeded. This cost seconds here, but the window does not tell one caller's overlaps from
several agents' overlaps.

### 3.3 Smaller

- **Store builder.**
  - Apply Amount also calls Find Account, which is not among its contract callees. Without it the
    chain was 13 stages against the budget of 10. The file is read twice per transaction.
  - Write Accounts writes `%.;%.2f`, which is locale-proof.
  - Deposit and Withdraw answer New Balance 0 for an amount <= 0. The contract does not say.
- **Session builder.**
  - A deposit the store refuses shows the Deposit prompt again and goes back to Menu.
  - Card Inserted leaves the Welcome text as it is.
- **Main builder.**
  - The Display user event carries the one-element cluster `{Display}`, as in run 4.
  - An error in the consumer forces Display.Stop, so both loops end.
  - The producer stops on Display.Stop from the event data. Update ATM Panel's `Continue?` is left
    unwired.
- **Save version.** The graft saved the supplied 17.0 VI as 26.0 (no pin), as in runs 1-4. The
  `error out` indicator the graft adds sits on the panel in LabVIEW's default style.
- **Not covered by the tests**, per the test agent:
  - Card Inserted outside Idle, buttons while the menus are disabled, Activity, and an unknown
    command;
  - None, Withdraw through the menu, Fast Cash with too little money, and a non-numeric amount;
  - Timeout without a card;
  - the remaining class methods and Get Display on their own.

  The session builder's scenarios and the drives cover None, Fast Cash, Activity (typing), the
  non-numeric amount and the timeout.
