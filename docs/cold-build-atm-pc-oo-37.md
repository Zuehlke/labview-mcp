# Cold build: ATM Producer/Consumer with classes and a user event, run 37 (2026-12-23)

This repeats run 36 (`docs/cold-build-atm-pc-oo-36.md`) in `C:\Temp\ATM_23_12_2026_PC_OO_3`: same contract, spec notes,
prompts, drive scenarios and model (Opus 5.6). The client had been restarted; LabVIEW held nothing of an earlier build, so
it was not. The server was a build made before the repair of `callersLeftBroken` (`docs/library-creation.md`). ONE run.

## 1. Result

Stubs 17/17, the 17 contract VIs match, exec state 32/32, Caraya 42 (session) + 17 (store) tests with 0 failures before and
after the library, audit clean over 36 files, the main VI's panel image identical to run 36's (md5). Drive 24 of 24 and 4 of
4 at the first attempt, a short one after the library 3 of 3.

- **Fewer store tests than in run 36** (59 assertions in all against 70), from the same prompt: the number is the agent's
  choice. Not covered: a missing or malformed account file, invalid amounts, an incoming error, no negative control.
- **The session suite ran only once its subject was real**: its agent finished about a minute before the session builder,
  reported NOT RUN, and the orchestrator ran it.
- **Four VIs outside the contract**: `Start ATM`, `Process ATM Command`, `Send Pressed Button`, `Shut Down ATM`, all called
  by the main VI and so public. Private: `Set Controls Disabled`, `Get Pressed Button Row`, `Dequeue ATM Command`.
- Two points the main builder left open, not tested: a stop caused by an error ends in a modal error dialog; and if creating
  or registering the user event itself fails, the producer would wait forever.

## 2. Time

Folder created 14:03:18, delivered 14:10:37.

| phase | run 35 | run 36 | run 37 |
|---|---|---|---|
| folder, inputs | 0:02 | 0:01 | 0:01 |
| classes, contract check, stubs, six agents spawned | 1:28 | 1:16 | 1:11 |
| builders, test agents, graft and drive | 5:45 | 4:59 | 4:40 |
| project list, library, folders | 0:59 | 0:48 | 1:00 |
| final checks | 0:29 | 0:43 | 0:27 |
| **total** | **8:43** | **7:47** | **7:19** |

The agents needed fewer requests; nothing in the server explains the gain, and one run each does not prove a trend.

## 3. Tokens

| | run 36 | run 37 |
|---|---|---|
| agents: requests | 85 | 68 |
| agents: cache write / read | 0.81 / 10.8 M | 0.77 / 8.2 M |
| agents: output | 112 k | 103 k |
| agents: weighted (input 1, read 0.1, write 1.25, output 5) | 2.64 M | 2.30 M |
| orchestrator, weighted | 0.50 M | 0.71 M |
| **both** | **3.14 M** | **3.01 M** |

The orchestrator cost more because its session was already long: 313 k tokens in the first request against 194 k.

## 4. Seen again

`callersLeftBroken` named `Start ATM.vi` and `Process ATM Command.vi`, items of the same call, saved and execState 1. That is
the false alarm repaired after run 36, expected from this older server build.
