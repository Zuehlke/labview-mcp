# Cold build: ATM Producer/Consumer with classes and a user event, run 12 (2026-12-19)

Run 11 again (`docs/cold-build-atm-pc-oo-11.md`), in `C:\Temp\ATM_19_12_2026_PC_OO_2`, on the
same branch with the issue #263 fix (signal helpers, ring input type) built in and the client
restarted. Everything the agents read was run 11's, byte for byte, apart from the folder name:
`spec.txt`, `panel.xml`, `spec-notes.txt`, `BUILDER-RULES.md`, the contract (run 10's generator),
the seven agent prompts, the GRAFT NOW message, the two drive scenarios and the final steps.
One difference in the orchestration: the six agents were spawned ONE PER MESSAGE, about 8 s
apart (run 11: about 4 s apart). ONE run each.

## 1. Result

| item | run 11 | run 12 |
|---|---|---|
| stubs | 17/17 | 17/17 |
| exec state | 27/27 | 26/26 (one test VI fewer) |
| verify | 17 match | 17 match |
| Caraya | 8 + 24 tests, 0 failures | 16 + 14 tests, 0 failures, before and after the library |
| drive | 24/24 and 4/4 | 24/24 and 4/4, same scenarios |
| audit | 0 errors, 0 warnings | 0 errors, 0 warnings |
| orchestrator fix to any VI | none | none |
| data files | unchanged | unchanged by hash |

## 2. Time

| phase | run 11 (min) | run 12 (min) |
|---|---|---|
| request to six agents spawned (inputs copied, contract, classes, stubs) | 2.6 | 2.4 |
| builders and test agents, parallel (first spawn to last report before the graft) | 6.4 | 5.9 |
| graft, bind, description | 0.6 | 1.7 (one refusal, see 4) |
| drive | 1.6 | 1.3 |
| project list, library, folders, final checks | 1.5 | 1.2 |
| **request to delivered** | **13.1** | **12.8** |
| **six agents spawned to delivered** | **10.5** | **10.4** |

Per agent, wall minutes (run 11 -> run 12): classes 0.9 -> 1.0, main phase 1 6.1 -> 5.1,
store 2.9 -> 3.0, session 6.6 -> 5.5, ui 2.6 -> 2.1, tests-store 4.5 -> 3.9, tests-session
6.3 -> 5.6. The critical path is still session, then tests-session.

## 3. Tokens and context

| all seven agents | run 11 | run 12 |
|---|---|---|
| requests | 140 | 150 |
| output tokens | 192 k | 172 k |
| cache read | 18.6 M | 20.3 M |
| cache write | 1.22 M | **0.77 M (-37 %)** |
| tool calls (failed) | 189 (3) | 177 (1) |
| context at the first request: vi-generator / caraya / class | 101 k / 75 k / 126 k | 101 k / 75 k / 125 k |

The cache write fell as run 11 predicted: spawned a few seconds apart, the second agent of each
type READ the ~100 k prefix the first wrote (store, session and ui wrote 0.05-0.09 M each, main
0.20 M). Output tokens vary as before (main 44 k, session 43 k); one run each.

## 4. Findings

1. **The graft was refused once (`projectChangeWhileParallel`)**: the two test agents had ended
   less than 60 s before GRAFT NOW, so `ParallelCalls` still counted their overlap. The main
   agent waited 25 s and the graft went through. The orchestrator's "you are alone on LabVIEW"
   was true for the calls in flight, not for the window. Cheap, but a GRAFT NOW sent the moment
   the last agent reports costs the rest of that window.
2. **The main agent set the VI description itself**, with a hand-written helper VI that opens
   the VI in the active project's instance (`lvai_set_vi_descriptions` is not in the
   vi-generator's roster - run 10 finding 4). Run 11 left it to the orchestrator. It worked, but
   it is a generated helper where a tool exists.
3. **A test VI broke once because its subject was being rewritten**: `tests-store` generated
   `Test Store Read Find.vi` while `store` regenerated `Find Account.vi`; the test VI read broken
   with an empty Error List, and was executable on the next check. Generating against a stub
   holds the link; generating at the SAME moment as the stub is replaced does not always.
4. The grafted main diagram is reported `tangled` (39 planned crossings) by our layout engine.
5. Issue #263's fix did not touch this build (no ring is signalled by name); the drive used the
   rebuilt signal helpers and passed unchanged.
