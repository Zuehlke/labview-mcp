# Cold build: ATM Producer/Consumer with classes and a user event, run 32 (2026-12-22)

This repeats run 31 (`docs/cold-build-atm-pc-oo-31.md`) in `C:\Temp\ATM_22_12_2026_PC_OO_7`: same contract, spec notes,
prompts, drive scenarios, model (Opus 5.6) and LabVIEW process (not restarted: no project open, nothing of an earlier
build in memory). What differed: the server build with a helper folder per version (`docs/labview-state.md` 8) and
`FeederOffTheRows` (`docs/diagram-layout.md` 8z), and a restarted client. ONE run.

## 1. Result

Stubs 17/17, the 17 contract VIs match (verified by the builders), exec state 31/31, Caraya 56 + 55 tests with 0
failures before and after the library, audit clean over 35 files, the main VI's panel image identical to run 31's (md5).
Drive 24 of 24 and 4 of 4 at the first attempt, a short one after the library 3 of 3. No LabVIEW dialog was reported by
any call, and none stood open afterwards.

- **Three VIs outside the contract**: `Start ATM Session.vi`, `Process Next ATM Command.vi`, `Send ATM Command.vi`. None
  was run on its own. The main VI now calls `Get Pressed Button Row.vi` itself, so that one is PUBLIC here and the two
  queue VIs are private: the scopes follow the calls of the run, not those of the last one.
- `tests-session` finished before `session` and reported its suite NOT RUN; the orchestrator ran it.
- `callersLeftBroken` named two harnesses in Scratch and, wrongly again, the two items `Start ATM Session.vi` and
  `Process Next ATM Command.vi`: both were saved by the same call and read execState 1.
- No negative control was run. Not run: a store file that cannot be written, through the whole program.

## 2. Time

Request 20:17:52, delivered 20:26:11.

| phase | run 29 | run 30 | run 31 | run 32 |
|---|---|---|---|---|
| orientation, folder, inputs | 0:30 | 0:44 | 0:43 | 0:35 |
| two classes, contract check | 0:39 | 1:08 | 0:54 | 0:57 |
| stubs, six agents spawned | 0:20 | 0:34 | 0:12 | 0:14 |
| builders, test agents, graft and drive | 4:34 | 5:21 | 5:11 | 4:58 |
| project list, library, folders | 0:48 | 0:49 | 0:55 | 0:43 |
| final checks | 0:20 | 0:41 | 0:34 | 0:52 |
| **request to delivered** | **7:11** | **9:17** | **8:29** | **8:19** |

`main` reported last, at 20:23:35, so the drive (to 20:24:28) stood on the critical path this time. The split between the
last two rows is read from the calls (20:25:19), not from `clock.txt`, whose entry waited for the running calls.

## 3. Tokens

| | run 29 | run 30 | run 31 | run 32 |
|---|---|---|---|---|
| agents: requests | 76 | 87 | 80 | 77 |
| agents: cache write / read | 0.78 / 9.3 M | 0.81 / 11.0 M | 0.78 / 9.9 M | 0.76 / 9.5 M |
| agents: output | 112 k | 114 k | 107 k | 107 k |
| agents: weighted (input 1, read 0.1, write 1.25, output 5) | 2.46 M | 2.69 M | 2.50 M | 2.44 M |
| orchestrator, weighted | 0.86 M | 1.07 M | 1.04 M | 1.02 M |
| **both** | **3.32 M** | **3.76 M** | **3.54 M** | **3.45 M** |

## 4. The layout

All 31 diagrams were checked from the heap for wires behind an object and for parallel wires less than 5 px apart; five
top-level images were looked at. What was wrong in the build as delivered (the first three were repaired in the layout
afterwards, `docs/diagram-layout.md` 8z "Three faults of cold build 32"):

- **`Write Accounts.vi`: a wire runs behind a whole For Loop.** `Accounts File` goes in at the loop's left edge and comes out
  at its right, with no tunnel: it reads as if it entered the loop.
- **`Test Read Write Accounts.vi`**: the `Expected` wire runs behind the constant " - records written and read back" and
  two other nodes.
- **Main VI, `Send ATM Command`**: the queue wire comes up 4 px left of the node, across its four other inputs, whose last
  stretch is then covered: they look unconnected. The heap check does not see this (no object is hit, the wires cross).
- 4 px apart, 4 to 144 px long: 12 of the 31 VIs, the test VIs most. Longest in the application: 80 px, `ATM Session`
  `Initialize.vi`.
- The wire behind the `Or` of run 31 did not come back, but this diagram has another shape (the queue goes through a
  subVI), so it is no proof of that repair.
