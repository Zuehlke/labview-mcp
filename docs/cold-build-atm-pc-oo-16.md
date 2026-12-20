# Cold build: ATM Producer/Consumer with classes and a user event, run 16 (2026-12-20)

This repeats run 15 (`docs/cold-build-atm-pc-oo-15.md`) in `C:\Temp\ATM_20_12_2026_PC_OO_4`, on branch
`feat/aixml-expansion` at commit d4de0321. The client was restarted after that commit, so the
`labview-vi-generator` roster now holds `lvai_set_vi_descriptions` and graft step 5c names it.
LabVIEW was not running and was started COLD (19 s to ready).

The inputs, contract, the seven agent prompts, GRAFT NOW, the two drive scenarios and the final
steps were run 15's, byte for byte apart from the folder name. ONE difference in procedure: the
six agents were spawned in ONE message (runs 12 to 15: one per message, a few seconds apart). ONE
run.

## 1. Result

| item | run 15 | run 16 |
|---|---|---|
| stubs | 17/17 | 17/17 |
| exec state | 27/27 | 26/26 (one test helper fewer) |
| verify | 17 match | 17 match |
| Caraya | 8 + 12 tests, 0 failures | 9 + 12 tests, 0 failures, after the library |
| drive | 24/24 and 4/4 | 24/24 and 4/4, same scenarios |
| audit | clean | clean |
| main VI description | set by the orchestrator | **set by the main agent** (step 5c) |
| orchestrator fix to any VI | the description | none |

The main agent set the grafted VI's description itself, through the file route. That was the
change from run 15. Its scaffold ended errors in an `error out` indicator that the graft added to
the supplied panel. Run 15's ended them in Simple Error Handler and kept the panel exact. Both
satisfy the builder rules. Which one an agent picks is not fixed.

## 2. Time

| phase | run 14 (min) | run 15 (min) | run 16 (min) |
|---|---|---|---|
| request to six agents spawned | 1.5 | 2.9 (cold start 0.9, compaction) | 2.1 (cold start 0.5) |
| builders and test agents, parallel (first spawn to last report before the graft) | 6.2 | 5.4 | **7.5** |
| graft, bind, description | 1.4 | 0.9 | 0.6 |
| drive | 0.8 | 0.8 | 0.8 |
| project list, library, folders, final checks | 1.3 | 1.5 | 1.3 |
| **request to delivered** | **11.0** | **11.4** (10.5 without the LabVIEW start) | **12.1** (11.6 without the LabVIEW start) |

Request 13:08:21, six agents spawned by 13:10:29, session builder done 13:15:53, GRAFT NOW
13:17:30, delivered 13:20:28.

Per agent, start to report:

| agent | run 14 | run 15 | run 16 |
|---|---|---|---|
| ui | 1.8 | 2.4 | 2.6 |
| store | 2.4 | 2.7 | 3.0 |
| tests-store | 3.0 | 3.9 | 4.3 |
| main phase 1 | 4.6 | 4.3 | 3.7 |
| session | 5.9 | 5.1 | 5.3 |
| tests-session | 5.7 | 4.8 | **7.0** |

The class agent took 34 s.

## 3. Tokens and the AIXML the agents wrote

| all seven agents | run 14 | run 15 | run 16 |
|---|---|---|---|
| requests | 143 | 140 | 149 |
| output tokens | 168 k | 155 k | 154 k |
| cache read | 19.8 M | 19.0 M | 19.8 M |
| cache write | 0.77 M | 0.78 M | **1.15 M** |
| tool calls (failed) | 185 (1) | 195 (0) | 199 (0) |
| characters sent through Write | 130 k | 137 k | 118 k |
| AIXML per element | 117 chars | 116 chars | 112 chars |
| `outputs` attributes written | 20 (6 self-named) | 16 (8 self-named) | 28 (8 self-named) |

Per agent, run 16:

| agent | requests | output k | cache write M | cache read M |
|---|---|---|---|---|
| class | 8 | 2.7 | 0.16 | 1.07 |
| ui | 21 | 17.9 | 0.15 | 2.74 |
| store | 22 | 20.3 | 0.17 | 2.93 |
| tests-store | 24 | 25.2 | 0.14 | 2.72 |
| main (both phases) | 27 | 30.0 | 0.19 | 4.11 |
| session | 23 | 40.4 | 0.19 | 3.57 |
| tests-session | 24 | 17.8 | 0.14 | 2.70 |

In run 15 the three smaller builders wrote 0.05 to 0.09 M of cache each. Here each wrote 0.14 to
0.19 M.

## 4. Findings

1. **The test agent's wait set the critical path, not the builders.** The session builder was
   done at 13:15:53, as fast as in run 15. But tests-session had its suite ready at 13:13:04 and
   then watched the subject files with a background job. It waited until the methods had been
   unchanged for 90 s, ran at 13:17, and reported at 13:17:30. GRAFT NOW waits for every agent, so
   the graft started 1.6 min after the last builder. Run 15's test agent polled and ran 14 s after
   the session builder. Without that 1.6 min, run 16 is 10.0 min without the LabVIEW start, the
   best so far. The quiet window is the agent's own choice; nothing in its prompt asks for it.
2. **Spawning six agents in one message cost cache writes and gained no time.** Cache write rose
   from 0.78 M to 1.15 M (+47 %), with the same prompts and agents. When the agents are spawned
   seconds apart, the first one writes the cached prefix and the later ones read it. Spawned
   together, every agent writes its own. The agents started at 13:10:00 to 13:10:35, so the spawn
   did not get earlier. Keep one spawn per message, as in runs 12 to 15.
3. **The description fix works.** The main agent set the grafted VI's description itself
   (`lvai_set_vi_descriptions`, file route, verified). Graft, bind and description took 0.6 min,
   the shortest of all runs.
4. **The short form holds for the third run.** 112 characters per AIXML element. Of the 28
   `outputs` the agents wrote, 8 are self-named; no `uid_parent` was written. Output tokens
   154 k: on the level of run 15.
5. **Key focus.** The ui builder could not confirm in its harness that `Update ATM Panel.vi`
   gives `User Input` the key focus: the harness ended before the read. In the running main VI
   it does (`User Input@Key Focus` TRUE in the drive).

## 5. What follows

- Done after this run: `labview-caraya-unit-test` checks its subjects ONCE when its suite is
  written. It runs at once if all are real and reports NOT RUN at once otherwise, with no watcher,
  polling or quiet window. The rule before only said to report NOT RUN "if it still does when your
  suite is written"; it did not forbid waiting, and the agent waited.
- Spawn the builders one per message.
