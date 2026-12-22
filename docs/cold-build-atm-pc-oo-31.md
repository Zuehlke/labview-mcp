# Cold build: ATM Producer/Consumer with classes and a user event, run 31 (2026-12-22)

This repeats run 30 (`docs/cold-build-atm-pc-oo-30.md`) in `C:\Temp\ATM_22_12_2026_PC_OO_6`: same contract, spec notes,
prompts, drive scenarios, model (Opus 5.6) and LabVIEW process (not restarted: no project open, nothing of an earlier
build in memory). What differed: server build d6c8d86c (`docs/diagram-layout.md` 8z) and a freshly started client. ONE run.

## 1. Result

Stubs 17/17, the 17 contract VIs match (verified by the builders), exec state 33/33, Caraya 54 + 46 tests with 0
failures before and after the library, audit clean over 37 files, the main VI's panel image identical to run 30's (md5).
Drive 24 of 24 and 4 of 4 at the first attempt, a short one after the library 3 of 3.

- `session` found in its own run that "Inf" was booked as a deposit, and generated `Handle Enter` a second time.
- `tests-store` built Read and Write as one test VI, found it 2530 px wide, and split it.
- **Four VIs outside the contract**, other names again: `Start ATM.vi`, `Publish Display.vi`, `Enqueue Menu Button.vi`,
  `Close ATM.vi`. None was run on its own, only through the main VI.
- `callersLeftBroken` named three harnesses in Scratch and `Start ATM.vi`. The latter was wrong: it is an item of the
  same call, was saved by it (`callers.amongItems`, `callers.saved`) and read execState 1.
- The graft wrote descriptions onto the eight supplied controls, which had none.
- No negative control was run. Not run: a store file that cannot be written, through the whole program.

## 2. Time

Request 18:20:56, delivered 18:29:25.

| phase | run 29 | run 30 | run 31 |
|---|---|---|---|
| orientation, folder, inputs | 0:30 | 0:44 | 0:43 |
| two classes, contract check | 0:39 | 1:08 | 0:54 |
| stubs, six agents spawned | 0:20 | 0:34 | 0:12 |
| builders, test agents, graft and drive | 4:34 | 5:21 | 5:11 |
| project list, library, folders | 0:48 | 0:49 | 0:55 |
| final checks | 0:20 | 0:41 | 0:34 |
| **request to delivered** | **7:11** | **9:17** | **8:29** |

`main` reported at 18:26:39; the drive (18:26:50 to about 18:27:35) ran while `tests-store` was still at work, which
reported last, at 18:27:47. So the drive cost no time of its own here, and `tests-store` held up the library.

## 3. Tokens

| | run 29 | run 30 | run 31 |
|---|---|---|---|
| agents: requests | 76 | 87 | 80 |
| agents: cache write / read | 0.78 / 9.3 M | 0.81 / 11.0 M | 0.78 / 9.9 M |
| agents: output | 112 k | 114 k | 107 k |
| agents: weighted (input 1, read 0.1, write 1.25, output 5) | 2.46 M | 2.69 M | 2.50 M |
| orchestrator, weighted | 0.86 M | 1.07 M | 1.04 M |
| **both** | **3.32 M** | **3.76 M** | **3.54 M** |

## 4. The layout

Looked at: the top-level images of the main VI, `Handle Enter` and `Handle ATM Command`.

- **A wire runs behind a node.** Main VI, producer loop: the queue refnum's wire from the Event Structure to the loop's
  tunnel passes straight behind the `Or` beside the stop. It reads as if the queue were wired into the `Or`. The
  cause was the height of the `Or`: it stood in the row of the queue's tunnel, and its own wire shut the way round
  (repaired the same evening, `FeederOffTheRows`, `docs/diagram-layout.md` 8z). `FeederBesideStop`, suspected
  first, never reaches this loop: it holds two objects only.
- `Handle ATM Command`: the class wire still runs close along the left and lower edge of the message constant.
- The names no longer have wires through them in the three images, and the wire labels stand free.
