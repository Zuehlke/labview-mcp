# Cold build: ATM Producer/Consumer with classes and a user event, run 15 (2026-12-20)

This repeats run 14 (`docs/cold-build-atm-pc-oo-14.md`) in `C:\Temp\ATM_20_12_2026_PC_OO_3`, on branch
`feat/aixml-expansion` at commit 20f495a7. Since run 14 the only change is to the reader and to
`ViExecutionSettings`: reentrancy is now read from `SaveParallel` as well. Nothing an agent writes
or reads changed.

Everything else was run 14's, byte for byte apart from the folder name:
- inputs, contract, the seven agent prompts, GRAFT NOW, the two drive scenarios and the final
  steps;
- agents spawned one per message, a few seconds apart.

LabVIEW was not running and was started COLD by `lvai_ensure_labview restart: "ifNeeded"`
(about 0.9 min, request to ready). The orchestrator's context was compacted right after that
call. ONE run.

## 1. Result

| item | run 14 | run 15 |
|---|---|---|
| stubs | 17/17 | 17/17 |
| exec state | 27/27 | 27/27 |
| verify | 17 match | 17 match |
| Caraya | 7 + 14 tests, 0 failures | 8 + 12 tests, 0 failures, after the library |
| drive | 24/24 and 4/4 | 24/24 and 4/4, same scenarios |
| audit | 0 errors, 0 warnings | 0 errors, 0 warnings |
| orchestrator fix to any VI | none | the main VI's description (see 4.2) |
| refusal of a short document | none | none |

## 2. Time

| phase | run 13 (min) | run 14 (min) | run 15 (min) |
|---|---|---|---|
| request to six agents spawned | 3.1 (incl. LabVIEW cold start 0.7) | 1.5 | 2.9 (incl. LabVIEW cold start 0.9 and a context compaction) |
| builders and test agents, parallel (first spawn to last report before the graft) | 6.4 | 6.2 | **5.4** |
| graft, bind, description | 1.3 | 1.4 | 0.9 (description afterwards, one orchestrator call) |
| drive | 0.9 | 0.8 | 0.8 |
| project list, library, folders, final checks | 1.6 | 1.3 | 1.5 |
| **request to delivered** | **12.7** (12.0 without the LabVIEW start) | **11.0** | **11.4** (10.5 without the LabVIEW start) |

Request 12:40:33, LabVIEW ready about 12:41:25, six agents spawned by 12:43:29, GRAFT NOW
12:48:41, delivered 12:51:57.

Per agent, start to report (run 12 -> 13 -> 14 -> 15):

| agent | run 12 | run 13 | run 14 | run 15 |
|---|---|---|---|---|
| ui | 2.1 | 2.6 | 1.8 | 2.4 |
| store | 3.0 | 3.5 | 2.4 | 2.7 |
| tests-store | 3.9 | 4.2 | 3.0 | 3.9 |
| main phase 1 | 5.1 | 4.8 | 4.6 | 4.3 |
| session (the critical path) | 6.4 | 6.7 | 5.9 | 5.1 |
| tests-session | 6.6 | 7.0 | 5.7 | 4.8 |

The class agent took 53 s (8 to 9 requests in every run).

## 3. Tokens and the AIXML the agents wrote

| all seven agents | run 12 | run 13 | run 14 | run 15 |
|---|---|---|---|---|
| requests | 150 | 157 | 143 | 140 |
| output tokens | 172 k | 169 k | 168 k | **155 k** |
| cache read | 20.3 M | 22.1 M | 19.8 M | 19.0 M |
| cache write | 0.77 M | 0.81 M | 0.77 M | 0.78 M |
| tool calls (failed) | 177 (1) | 198 (0) | 185 (1) | 195 (0) |
| characters sent through Write | 149 k | 173 k | 130 k | 137 k |
| AIXML per element (Write content / elements) | 156 chars | 143 chars | 117 chars | 116 chars |
| `uid_parent` attributes written | 1 762 | 0 | 0 | 0 |
| `outputs` attributes written | 1 244 (1 012 self-named) | 1 620 (1 422 self-named) | 20 (6 self-named) | 16 (8 self-named) |

(Attribute counts are from the transcripts, which log each Write twice; the ratios hold. The
orchestrator's own tokens are not in these tables, as in the earlier runs.)

Per agent, run 15:

| agent | requests | output k | cache read M |
|---|---|---|---|
| class | 9 | 2.6 | 1.22 |
| ui | 15 | 16.0 | 1.97 |
| store | 19 | 17.5 | 2.53 |
| tests-store | 26 | 24.1 | 2.87 |
| main (both phases) | 27 | 35.1 | 4.43 |
| session | 24 | 39.1 | 3.72 |
| tests-session | 20 | 20.9 | 2.27 |

## 4. Findings

1. **The short form holds.** It is the second run on it, and the agents again wrote no
   `uid_parent` and almost no self-named `outputs`: 8, all in one test agent's harness. AIXML per
   element stayed at 116 characters. No document was refused and every VI generated first time.
2. **The grafting agent cannot set the main VI's description.** The main agent ended with an
   empty VI description and said why: `lvai_set_vi_descriptions` is not in the
   `labview-vi-generator` roster, and the graft keeps the supplied VI's empty description. The
   orchestrator set it with one file-route call (`route: "file"`, icon unchanged, verified). In
   runs 13 and 14 the description was reported as done in the graft phase. Whether it was really
   in the file then was not checked.
3. **The parallel phase was the shortest so far (5.4 min).** The session builder, the critical
   path, took 5.1 min, and tests-session took 4.8 min. Both are the best times of the four runs.
   ui and tests-store were slower than in run 14 (+0.6 and +0.9 min) but are not on the critical
   path.
4. **Output tokens -8 % (155 k against 168 k), requests 140.** This is within run-to-run noise:
   run 11 to run 12 moved output tokens by 10 % with nothing changed. Two runs on the short form,
   at 168 k and 155 k, put it at or below run 12's 172 k. They do not show a step change.
5. **Request to delivered: 10.5 min without the LabVIEW start**, against 11.0 (run 14) and 12.0
   (run 13). The cold start cost 0.9 min. An orchestrator context compaction in the first minutes
   delayed the spawn by about half a minute, which does not count against the server.
6. **Graft not refused.** GRAFT NOW went out 14 s after the session builder's report, and graft
   plus bind took 0.6 min.

## 5. What follows

- Done after this run: `lvai_set_vi_descriptions` is in the `labview-vi-generator` roster and
  named in the graft phase (6g, step 5c). A grafted main VI otherwise keeps the supplied VI's
  empty description.
- The critical path is still one agent writing seven methods. Splitting the session builder
  (`docs/ideen-atm12-sprinkler2.md` §3.5) remains the next lever on time.
