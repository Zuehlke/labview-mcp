# Cold build: ATM Producer/Consumer with classes and a user event, run 18 (2026-12-21)

This repeats run 17 (`docs/cold-build-atm-pc-oo-17.md`) in `C:\Temp\ATM_21_12_2026_PC_OO`. It is the
first run on branch `feat/remove-grpc-tools` at commit 51d7d8ad, with NI's gRPC service removed:
every AIXML call ran on the pylabview composer and reader, and LabVIEW was reached only over
ActiveX. LabVIEW was not running and was started COLD. It answered after about 45 s, where
run 17 took 27 s. The first `lvai_ensure_labview` answered `starting` after 40 s, and the second
answered `ready`.

The inputs, contract, the seven agent prompts, GRAFT NOW, the two drive scenarios and the final
steps were run 17's, byte for byte apart from the folder name. The six agents were spawned one per
message. ONE run.

One difference in the orchestration: this session started with no context of run 17. The
procedure (prompts, GRAFT NOW, drive steps) was taken from run 17's transcript, and that took
1.7 min before the first build step. Runs 12 to 17 had the prompts at hand.

## 1. Result

| item | run 17 | run 18 |
|---|---|---|
| stubs | 17/17 | 17/17 |
| exec state | 27/27 | 26/26 |
| verify | 17 match | 17 match |
| Caraya | 7 + 12 tests, 0 failures | **19 + 24 tests**, 0 failures, after the library |
| drive | 24/24 and 4/4 | 24/24 and 4/4, same scenarios; `User Input@Key Focus` TRUE |
| audit | clean | clean |
| main VI description | set by the main agent | set by the main agent |
| graft refused (`projectChangeWhileParallel`) | once | **not at all** |
| orchestrator fix to any VI | none | none |

The session test agent again reported its suite NOT RUN: three session methods were still stubs at
its single check. The orchestrator ran it with the final checks, and it passed 24/24 on the first run.
The test agents counted each assertion as a test this time (two or three per case), so the
counts are higher than in run 17 for about the same cases.

## 2. Time

| phase | run 16 (min) | run 17 (min) | run 18 (min) |
|---|---|---|---|
| request to six agents spawned | 2.1 (cold start 0.5) | 2.2 (cold start 0.5) | 3.9 (orientation 1.7, cold start 0.75) |
| builders and test agents, parallel (first spawn to last report before the graft) | 7.5 | 4.9 | **6.1** |
| graft, bind, description | 0.6 | 0.8 (graft refused once) | 0.7 |
| drive | 0.8 | 0.8 | 0.9 |
| project list, library, folders, final checks (incl. the NOT RUN suite) | 1.3 | 1.1 | 1.1 |
| **request to delivered** | **12.1** (11.6) | **9.9** (9.4) | **12.7** (12.0 without the LabVIEW start, **10.3** without the orientation as well) |

Request 12:49:22, setup started 12:51:04, six agents spawned by 12:53:16, session builder done
12:58:54, GRAFT NOW 12:59:07, delivered 13:02:06.

Per agent, start to report:

| agent | run 16 | run 17 | run 18 |
|---|---|---|---|
| ui | 2.6 | 2.2 | 2.9 |
| store | 3.0 | 2.5 | 3.0 |
| tests-store | 4.3 | 3.3 | 3.3 |
| tests-session | 7.0 (waited) | 3.4 (NOT RUN) | 3.7 (NOT RUN) |
| main phase 1 | 3.7 | 4.5 | 5.2 |
| session (the critical path) | 5.3 | 4.6 | **5.75** |

The class agent took 57 s (run 17: 37 s).

## 3. Tokens, and where the extra time went

| all seven agents | run 16 | run 17 | run 18 |
|---|---|---|---|
| requests | 149 | 144 | 141 |
| output tokens | 154 k | 155 k | 161 k |
| cache read | 19.8 M | 19.4 M | 17.9 M |
| cache write | 1.15 M | 0.77 M | 0.75 M |
| tool calls (failed) | 199 (0) | 186 (1) | 183 (1) |

The model did about the same work. The LabVIEW tools did not. Here is the time from each
`mcp__labview__*` call to its result, summed per agent and read from the agent transcripts. The
time includes waiting for the one LabVIEW and composer that all agents share.

| agent | run 17 (s) | run 18 (s) | slowest call, run 17 -> run 18 |
|---|---|---|---|
| class | 25 | 47 | `lvai_create_class` 7 -> 12 |
| ui | 17 | 69 | `lvai_generate_vis` 6 -> 18; `lvai_run_vi_and_read_values` up to 17 |
| store | 18 | 54 | `lvai_generate_vis` 13 -> 43 |
| tests-store | 25 | 41 | `lvai_generate_vis` 9 -> 24 |
| main (both phases) | 38 | 51 | `lvai_generate_vi` 5 -> 17, `lvai_graft_diagram` 12 -> 18 |
| session | 25 | 59 | `lvai_generate_vis` 20 -> 39, plus a second one of 11 |
| tests-session | 16 | 28 | `lvai_generate_vis` 8 -> 8 |
| **sum** | **164** | **349** | |

## 4. Findings

1. **The build is as correct as run 17's, and the graft was not refused.** All checks are green,
   the drive passed 28/28, and no orchestrator fix was needed.
2. **The LabVIEW tool calls took about twice as long (164 s -> 349 s summed), and this explains most
   of the slower parallel phase.** The batch generations (`lvai_generate_vis`) took about three times
   as long. The session builder, the critical path, spent 34 s more in tools and made one more
   generation round (two `lvai_generate_vis` calls instead of one).
3. **The cause is NOT the background re-read of the examples. Run 19 refuted this** (see
   `docs/cold-build-atm-pc-oo-19.md`). This point first suspected the re-read: after this run,
   `pylv_status` answered `readerPrewarm` `finished` with 942 examples read and 697 stale entries
   removed, on the Python workers the composer also uses. Run 19 started with `exportCache` `warm`
   and `readerPrewarm` `finished` before the request. The store builder's `lvai_generate_vis` of the
   same five methods still took 42 s (run 18: 43 s, run 17: 13 s).
4. **The cold start took longer**: about 45 s instead of 27 s, and two `lvai_ensure_labview` calls.
5. **Run-or-report held for the third time.** tests-store found its subjects real and ran. tests-session
   found three stubs and reported NOT RUN at once, and the suite passed 24/24 in the final checks.
6. **Orientation costs 1.7 min when the prompts are not at hand.** The prompts, GRAFT NOW and the
   drive steps of run 17 exist only in its transcript and in a scratchpad copy. A file with them
   in the build folder would let a fresh session start at once.

## 5. What follows

- Done in run 19: the repeat with a warm cache. It ruled out point 3's suspect. The open
  question is now what made `lvai_generate_vis` slower between 500c1d55 and 51d7d8ad.
- Keep the run's prompts, GRAFT NOW and drive steps beside the contract (for example
  `Scratch\orchestration.json`) so the next run needs no orientation.
