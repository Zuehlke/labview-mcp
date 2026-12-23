# Cold build: ATM Producer/Consumer with classes and a user event, run 36 (2026-12-23)

This repeats run 35 (`docs/cold-build-atm-pc-oo-35.md`) in `C:\Temp\ATM_23_12_2026_PC_OO_2`: same contract, spec notes,
prompts, drive scenarios, model (Opus 5.6) and LabVIEW process (not restarted: nothing of an earlier build in memory).
What differed: the server was built from b4c3fc91 plus the uncommitted changes of `docs/test-suite-time.md`. ONE run.
The clock started only after the server's background read of the examples had ended (its cache was stale after the
reader's change).

## 1. Result

Stubs 17/17, the 17 contract VIs match, exec state 32/32, Caraya 28 + 42 tests with 0 failures before and after the
library, audit clean over 36 files, the main VI's panel image identical to run 35's (md5). Drive 24 of 24 and 4 of 4 at the
first attempt, a short one after the library 3 of 3.

- **Four VIs outside the contract**, all called by the main VI: `Start ATM Session`, `Send ATM Command`,
  `Publish Display`, `Shut Down ATM`. The main builder proposed them as library-private; the main VI is outside the
  library, so they must be public. Private: `Set Controls Disabled.vi`, `Enqueue ATM Command.vi`.
- Not covered: no negative control; a missing or malformed account file is not in the Caraya tests.

## 2. Time

Folder created 12:40:13, delivered 12:48:00.

| phase | run 35 | run 36 |
|---|---|---|
| folder, inputs | 0:02 | 0:01 |
| classes, contract check, stubs, six agents spawned | 1:28 | 1:16 |
| builders, test agents, graft and drive | 5:45 | 4:59 |
| project list, library, folders | 0:59 | 0:48 |
| final checks | 0:29 | 0:43 |
| **total** | **8:43** | **7:47** |

56 s faster on the same work. In run 35 `session` lost about 40 s to an `Errno 22` while writing a file; that did not
happen here. The rest is not explained, and one run each does not show that the server changes made the build faster.

## 3. Tokens

| | run 35 | run 36 |
|---|---|---|
| agents: requests | 86 | 85 |
| agents: cache write / read | 0.85 / 11.2 M | 0.81 / 10.8 M |
| agents: output | 119 k | 112 k |
| agents: weighted (input 1, read 0.1, write 1.25, output 5) | 2.77 M | 2.64 M |
| orchestrator, weighted | 0.72 M | 0.50 M |
| **both** | **3.49 M** | **3.14 M** |

## 4. Found in the tools, repaired afterwards

`lvai_create_library` again named an item of its own call in `callersLeftBroken`: `Start ATM Session.vi`, which the same
answer lists as saved and which is execState 1. The other three named are scratch files. Repaired the same day:
`docs/library-creation.md`, "A VI ITEM that calls a class item of the same call is a caller too".
