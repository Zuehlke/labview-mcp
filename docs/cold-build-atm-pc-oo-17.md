# Cold build: ATM Producer/Consumer with classes and a user event, run 17 (2026-12-20)

This repeats run 16 (`docs/cold-build-atm-pc-oo-16.md`) in `C:\Temp\ATM_20_12_2026_PC_OO_5`, on branch
`feat/aixml-expansion` at commit 500c1d55. The client was restarted after that commit, so
`labview-caraya-unit-test` carries the run-or-report-at-once rule: it checks its subjects ONCE
when its suite is written, and runs it or reports NOT RUN, with no waiting. LabVIEW was not running
and was started COLD (27 s to ready).

The inputs, contract, the seven agent prompts, GRAFT NOW, the two drive scenarios and the final
steps were run 16's, byte for byte apart from the folder name. The six agents were spawned one per
message again, as in runs 12 to 15. ONE run.

## 1. Result

| item | run 16 | run 17 |
|---|---|---|
| stubs | 17/17 | 17/17 |
| exec state | 26/26 | 27/27 |
| verify | 17 match | 17 match |
| Caraya | 9 + 12 tests, 0 failures | 7 + 12 tests, 0 failures, after the library |
| drive | 24/24 and 4/4 | 24/24 and 4/4, same scenarios |
| audit | clean | clean |
| main VI description | set by the main agent | set by the main agent |
| orchestrator fix to any VI | none | none |

The session test agent reported its suite NOT RUN (the session methods were still stubs when it
checked). The orchestrator ran it with the final checks: 12/12 green on the first run.

## 2. Time

| phase | run 15 (min) | run 16 (min) | run 17 (min) |
|---|---|---|---|
| request to six agents spawned | 2.9 (cold start 0.9, compaction) | 2.1 (cold start 0.5) | 2.2 (cold start 0.5) |
| builders and test agents, parallel (first spawn to last report before the graft) | 5.4 | 7.5 | **4.9** |
| graft, bind, description | 0.9 | 0.6 | 0.8 (graft refused once, see 4.3) |
| drive | 0.8 | 0.8 | 0.8 |
| project list, library, folders, final checks (incl. the NOT RUN suite) | 1.5 | 1.3 | 1.1 |
| **request to delivered** | **11.4** (10.5 without the LabVIEW start) | **12.1** (11.6) | **9.9** (**9.4**) |

Request 13:29:54, six agents spawned by 13:32:08, session builder done 13:36:37, GRAFT NOW
13:36:52, delivered 13:39:50.

Per agent, start to report:

| agent | run 15 | run 16 | run 17 |
|---|---|---|---|
| ui | 2.4 | 2.6 | 2.2 |
| store | 2.7 | 3.0 | 2.5 |
| tests-store | 3.9 | 4.3 | 3.3 |
| tests-session | 4.8 | 7.0 (waited) | 3.4 (NOT RUN) |
| main phase 1 | 4.3 | 3.7 | 4.5 |
| session (the critical path) | 5.1 | 5.3 | **4.6** |

The class agent took 37 s.

## 3. Tokens

| all seven agents | run 15 | run 16 | run 17 |
|---|---|---|---|
| requests | 140 | 149 | 144 |
| output tokens | 155 k | 154 k | 155 k |
| cache read | 19.0 M | 19.8 M | 19.4 M |
| cache write | 0.78 M | 1.15 M (one-message spawn) | **0.77 M** |
| tool calls (failed) | 195 (0) | 199 (0) | 186 (1) |
| AIXML per element | 116 chars | 112 chars | 119 chars |
| `outputs` attributes written | 16 (8 self-named) | 28 (8 self-named) | 24 (12 self-named) |

## 4. Findings

1. **The fastest run so far: 9.4 min without the LabVIEW start** (run 14: 11.0, run 15: 10.5).
   GRAFT NOW went out 15 s after the session builder's report. No agent held it back.
2. **The run-or-report rule worked as meant.** tests-store found its subjects real at its one
   check and ran (7/7). tests-session found the session methods still stubs and reported NOT RUN
   at 13:35:28, 3.4 min after its start. The orchestrator ran that suite after the library with
   the other final checks, and it passed 12/12 on the first run. That cost one tool call (5 s)
   instead of run 16's 1.6 min of waiting.
3. **The graft was refused once** (`projectChangeWhileParallel`). The session builder's last
   LabVIEW call ended within the 60 s window before the graft. The main agent waited 10 s and
   the second call went through. This cost about 15 s. The window protects a real hazard (a project
   close under other agents, `ParallelCalls`). The refusal names it, and the agent recovered by itself.
4. **One spawn per message keeps the cache write at its level.** Cache write was 0.77 M against
   run 16's 1.15 M, which confirms run 16's finding.
5. **Output tokens are flat at 155 k** for the third run in a row. The time gains came from
   the critical path (the session builder at 4.6 min) and from removing the wait. They did not
   come from writing less.

## 5. What follows

- Nothing new to fix from this run. The session builder is the critical path at 4.6 min.
  Splitting it remains the next lever on time (`docs/ideen-atm12-sprinkler2.md` §3.5).
