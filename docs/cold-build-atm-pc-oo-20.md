# Cold build: ATM Producer/Consumer with classes and a user event, run 20 (2026-12-21)

This repeats run 19 (`docs/cold-build-atm-pc-oo-19.md`) in `C:\Temp\ATM_21_12_2026_PC_OO_3`. It
had ONE intended difference: the server of 881a7595 on `feat/remove-grpc-tools`, which generates
the class members of one `lvai_generate_vis` batch together and leaves their LabVIEW reads to the
batch's end (run 19 §6-§7, `docs/bulk-operations.md`).

Everything else was run 19's, apart from the folder name: the inputs, the contract, the seven agent
prompts, GRAFT NOW, the two drive scenarios and the final steps. LabVIEW was restarted with
`restart: "always"` (quit 8 s, start 24 s). The six agents were spawned one per message. ONE run.

## 1. Result

| item | run 19 | run 20 |
|---|---|---|
| stubs | 17/17 | 17/17 |
| exec state | 27/27 | 26/26 (one test VI fewer) |
| verify | 17 match | 17 match |
| Caraya | 11 + 24 tests, 0 failures | 32 + 12 tests, 0 failures, after the library |
| drive | 24/24 and 4/4 | 24/24 and 4/4, same scenarios |
| audit | clean | clean |
| graft refused | no | no |
| main VI ends errors in | Simple Error Handler | a new `error out` indicator |
| orchestrator fix to any VI | none | none |

tests-session reported NOT RUN again: the seven session methods were still stubs at its single
check. Its suite ran with the final checks and passed 12/12. `lvai_create_library` named three
Scratch harnesses and the scaffold under `callersLeftBroken`; they are by-products and stay
unlisted.

## 2. Time

| phase | run 19 (min) | run 20 (min) |
|---|---|---|
| request to six agents spawned | 3.2 (restart 0.9, class agent 1.0) | **2.55** (restart 0.55, class agent 0.8) |
| builders and test agents, parallel (first spawn to the session builder's report) | 5.5 | 5.55 |
| graft, bind, description | 0.7 | 0.7 |
| drive | 0.8 | 0.9 |
| project list, library, folders, final checks | 1.1 | 1.5 |
| **request to delivered** | **11.4** | **11.25** |

Request 13:54:34, six agents spawned 13:56:37-13:57:05, session builder done 14:02:10, GRAFT NOW
14:02:26, delivered 14:05:49.

Per agent, start to report:

| agent | run 19 | run 20 |
|---|---|---|
| ui | 2.5 | 1.85 |
| store | 2.85 | 3.0 |
| tests-store | 3.2 | 3.6 (two of its own AIXML refused first) |
| tests-session | ~4 (NOT RUN) | 2.6 (NOT RUN) |
| main phase 1 | 4.1 | 4.4 |
| session (the critical path) | 5.2 | **5.3** |

## 3. What the parallel class members changed

The `lvai_generate_vis` calls of class members, seconds:

| batch | run 17 | run 19 | run 20 |
|---|---|---|---|
| store, 5 Account Store methods | 13 | 42 | **24** (16 s of it beside a tests-store batch) |
| session, 7 ATM Session methods | 20 | 27 | **15** |

LabVIEW tool time per agent, seconds (run 17 / 18 / 19 / 20): class 25/47/45/31, ui 17/69/44/16,
store 18/54/50/29, tests-store 25/41/26/53, main 38/51/40/53, session 25/59/40/24,
tests-session 16/28/19/15. Sums 164 / 349 / 264 / **221**.

The two batches got 18 s and 12 s faster. The build did not: the session builder, the critical
path, took 5.3 min as in run 19. Its tool calls were 35 s of those 5.3 min, and 24 s of them were
LabVIEW. The rest is model time: 27 requests and 39 k output tokens for seven methods. A
generation lever cannot shorten this path much further. What could is fewer turns or less output
for the session builder.

## 4. Tokens

| | run 19 | run 20 |
|---|---|---|
| requests | 125 | 145 |
| output | 155 k | 152 k |
| cache write | 0.72 M | 0.77 M |
| cache read | 15.6 M | 18.7 M |
| tool calls (failed) | 163 (1) | 187 (0) |

Per agent (requests, output): class 8 / 3.0 k, ui 17 / 14.4 k, store 21 / 20.4 k, tests-store
27 / 20.5 k, main 26 / 34.6 k, session 27 / 39.0 k, tests-session 19 / 20.3 k.

## 5. What follows

- The parallel class members do what was measured on the bench: the member batches are faster
  inside the build too, including after a fresh LabVIEW start.
- The build time is set by the session builder's model turns. The next lever is there: its
  27 requests, for example a skeleton for the session methods' state handling, or a split of the
  seven methods over two builders.
