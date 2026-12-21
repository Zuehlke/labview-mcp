# Cold build: ATM Producer/Consumer with classes and a user event, run 21 (2026-12-21)

This repeats run 20 (`docs/cold-build-atm-pc-oo-20.md`) in `C:\Temp\ATM_21_12_2026_PC_OO_4`, with
ONE intended difference: two new skeletons in the index, `class-method-state-step.xml` and
`class-method-set-fields.xml` (`scripts/aixml-skeletons/README.md`). They were written because run
20's critical path was the builder of the seven ATM Session methods, and its time went into model
turns, not into LabVIEW.

The skeletons are generic. They use a class `Machine.lvclass` with the fields `Mode`, `Count`
and `Message`. The step method shows these shapes:
- a string Case with two values in one frame;
- a Case on the mode nested inside a frame;
- `Bundle By Name` of several fields;
- a sibling method `Call`ed by its qualified name;
- the error chain through every frame.

Both were generated as class members and run through a harness before the build, six command
sequences after a fresh LabVIEW start. Nothing ATM-specific is in them.

Everything else was run 20's: server 881a7595 plus the skeletons, the inputs, the contract, the
seven agent prompts (folder name changed), GRAFT NOW, the two drive scenarios and the final steps.
LabVIEW was restarted with `restart: "always"`, and the six agents were spawned one per message.
This was ONE run.

## 1. Result

| item | run 20 | run 21 |
|---|---|---|
| stubs | 17/17 | 17/17 |
| exec state | 26/26 | 26/26 |
| verify | 17 match | 17 match |
| Caraya | 32 + 12 tests, 0 failures | 23 + 14 tests, 0 failures, after the library |
| drive | 24/24 and 4/4 | 24/24 and 4/4, same scenarios |
| audit | clean | clean |
| graft refused | no | no |
| orchestrator fix to any VI | none | none |

- **tests-session:** it reported NOT RUN again, because the session methods were still stubs at its single check. Its suite passed 14/14 with the final checks.
- **`callersLeftBroken`:** `lvai_create_library` named three Scratch harnesses and the scaffold, as in runs 19 and 20.
- **Main VI:** it again ends in a new `error out` indicator.

## 2. Time

| phase | run 20 (min) | run 21 (min) |
|---|---|---|
| request to six agents spawned | 2.55 | 2.55 |
| builders and test agents, parallel (first spawn to the session builder's report) | 5.55 | **5.25** |
| graft, bind, description | 0.7 | 0.6 |
| drive | 0.9 | 0.9 |
| project list, library, folders, final checks | 1.5 | 1.3 |
| **request to delivered** | **11.25** | **10.7** |

Request 14:15:14, six agents spawned 14:17:20-14:17:47, session builder done 14:22:44, GRAFT NOW
14:22:53, delivered 14:25:57.

Per agent, spawn to report, min:

| agent | run 20 | run 21 |
|---|---|---|
| ui | 1.85 | 2.5 |
| store | 3.1 | **2.5** |
| tests-store | 3.6 | 3.3 |
| tests-session | 2.6 (NOT RUN) | 3.5 (NOT RUN) |
| main phase 1 | 4.4 | 4.1 (scaffold file 14:21:27) |
| session (the critical path) | 5.3 | **5.15** |

The main builder's report said "finished at about 14:30". The scaffold file is from 14:21:27 and the
report arrived at 14:21:4x, so that time is a wrong statement by the model, not a measurement.

## 3. What the skeletons changed

**Both class builders read them.** Each one went to the index, and then to
`class-method-state-step.xml` as its third or fourth call:
- the session builder at +6 s;
- the store builder at +17 s.

Both wrote their members from that shape and generated them in ONE `lvai_generate_vis`, executable
first time. The session builder named both skeletons as its starting point.

**The search they replaced is gone.** In run 20 the session builder grepped the repository for a
string selector with two values (`selector=".., .."`) before its first method. In run 21 it made
no such search. It still grepped once for the spelling of a boolean selector (`True`/`False`).

**The session builder, run 20 against run 21:**

| | run 20 | run 21 |
|---|---|---|
| requests | 27 | 23 |
| output | 39.0 k | 38.0 k |
| first AIXML written, after spawn | 1.25 min | 1.2 min |
| seven files written | 2.9 min | 2.4 min |
| generate_vis (7 members) | 15 s | 16 s |
| report | 5.3 min | 5.15 min |

So the skeletons took off about 0.2-0.5 min and 4 requests, not the minute that splitting the
builder was estimated at. The seven methods are still about 38 k output tokens: the ATM logic itself
(mode handling, messages, menus) is what the builder writes, and no skeleton writes it.

**The store builder** also took the class shapes from it: 17 requests against 21, 2.5 min against 3.1. It noted that its contract
asks for static class terminals (`required`/`recommended`), and it followed the contract, not the
skeleton's `dynamic`.

## 4. Tokens and tool time

| | run 20 | run 21 |
|---|---|---|
| requests | 145 | 146 |
| output | 152 k | 154 k |
| cache write | 0.77 M | 0.73 M |
| cache read | 18.7 M | 18.1 M |
| tool calls (failed) | 187 (0) | 181 (1) |
| LabVIEW tool time, all agents | 221 s | 170 s |

Per agent (requests, output): class 8 / 2.6 k, ui 26 / 18.1 k, store 17 / 16.9 k, tests-store
29 / 20.8 k, main 23 / 32.6 k, session 23 / 38.0 k, tests-session 20 / 24.9 k.

## 5. What follows

- The skeletons are kept. They do what was intended: the class builders read them at once and
  search no longer for the shapes they show. The gain is small, because the time goes to the
  application logic.
- The build stays at about 10.7-11.4 min over runs 19-21. The parallel phase is about 5.3 min, set
  by the session builder, with the main scaffold (4.1 min) right behind it. Splitting the session
  builder would now gain at most the gap between the two, about one minute. Its cost is described in
  `docs/cold-build-atm-pc-oo-20.md` §5.
