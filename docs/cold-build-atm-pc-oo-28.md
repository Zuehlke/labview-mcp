# Cold build: ATM Producer/Consumer with classes and a user event, run 28 (2026-12-22)

This repeats run 27 (`docs/cold-build-atm-pc-oo-27.md`) in `C:\Temp\ATM_22_12_2026_PC_OO_3`: same contract,
prompts, drive scenarios, model (Opus 5.6), server build and LabVIEW process, not restarted (nothing of run 27
in memory). One thing differed: the main builder was spawned FIRST, not third. ONE run. Section 4 says what
could be made faster or cheaper; measure B was implemented the same day (`docs/build-contract.md` §8b), not
yet measured in a build.

## 1. Result

Stubs 17/17, verify 17 match (by the builders), exec state 30/30, Caraya 40 + 41 assertions with 0 failures
(before and after the library), audit clean, panel image identical to the supplied VI (compared after the graft,
before the library). Drive 24 of 24 and 4 of 4 at the first attempt; a short one after the library 3 of 3.

- **Three VIs outside the contract**: `Start ATM Session.vi`, `Run ATM Command.vi`, `Enqueue Button Command.vi`.
  The main builder has added VIs in runs 26, 27 and 28, other ones each time: the contract's main diagram is
  over the 10-stage budget without them.
- Both suites were RUN by their agents, because their subjects were real by then.
- `callersLeftBroken`: two harnesses in Scratch. No negative control was run.

## 2. Time

Request 10:02:48, delivered 10:10:15.

| phase | run 24 | run 25 | run 26 | run 27 | run 28 |
|---|---|---|---|---|---|
| orientation | 0:37 | 0:22 | 0:45 | 0:19 | 0:11 |
| folder, inputs, LabVIEW start (runs 24, 25) | 0:43 | 0:39 | 0:03 | 0:07 | 0:07 |
| two classes, contract check | 0:58 | 1:12 | 0:48 | 0:43 | 0:44 |
| stubs, six agents spawned | 0:31 | 0:17 | 0:19 | 0:19 | 0:18 |
| builders and test agents, parallel | 3:20 | 4:45 | 3:23 | 3:04 | 3:16 |
| graft, bind, description | 0:44 | 1:24 | 1:23 | 1:01 | 0:48 |
| drive | 0:50 | 0:49 | 0:53 | 0:51 | 0:52 |
| looking into the failed drive | - | - | - | 1:38 | - |
| project list, library, folders | 1:05 | 1:10 | 0:50 | 0:46 | 0:51 |
| final checks | 0:17 | 0:26 | 0:25 | 0:30 | 0:20 |
| **request to delivered** | **9:05** | **11:04** | **8:49** | **9:18** | **7:27** |

- The shortest of the five. Run 27 without its disturbed drive was 7:40 by subtraction, so 13 s are within
  what two runs differ by anyway.
- Spawning main first moved the critical path, it did not shorten it: main's scaffold was ready at 10:06:50,
  and the graft then waited until 10:07:25 for the reports of `store` and `session`.

## 3. Tokens

| seven agents | run 24 | run 25 | run 26 | run 27 | run 28 |
|---|---|---|---|---|---|
| first request read the prompt cache | 0 of 7 | 4 of 7 | 4 of 7 | 4 of 7 | 4 of 7 |
| cache write | 1.09 M | 0.77 M | 0.76 M | 0.77 M | 0.73 M |
| cache read | 7.9 M | 11.0 M | 9.6 M | 8.3 M | 9.0 M |
| requests | 67 | 89 | 79 | 69 | 75 |
| output | 105 k | 108 k | 109 k | 111 k | 106 k |
| weighted (input 1, read 0.1, write 1.25, output 5) | 2.68 M | 2.61 M | 2.45 M | 2.35 M | **2.34 M** |

Orchestrator: 21 requests, 1.09 M weighted. Both together 3.42 M (run 24: 3.68 M, run 27: 3.78 M with a context
summary in it).

Where the 3.42 M went:

| item | weighted | share |
|---|---|---|
| fixed prefix of the agents (definition, tool schemas), written 3 times and read again by every request | 0.98 M | 29 % |
| output of the agents | 0.53 M | 16 % |
| everything else of the agents (what they read and wrote, read again by later requests) | 0.83 M | 24 % |
| orchestrator reading its own context again: 21 requests of about 316 k | 0.66 M | 19 % |
| orchestrator, cache writes and output | 0.43 M | 12 % |

The prefix is 94 k tokens for the vi-generator, 69 k for Caraya and 117 k for the class generator.

## 4. What could be better

MEASURED is what the "seen" column says; every gain is an ESTIMATE from it. Gains overlap and must not be
added. Base: 7:27 and 3.42 M. Numbers in brackets are those of `docs/ideen-atm24-opus56.md`.

| | measure | seen in run 28 | time | tokens | risk | generic |
|---|---|---|---|---|---|---|
| A | **Build in a fresh session** | context per orchestrator request 316 k; run 24, in a new session, 196 k | ~0 | ~0.25 M (7 %) | none; no code | yes |
| B | **Graft as soon as the scaffold is ready and no callee is a stub**, not after the last report | callees real 10:06:33, scaffold 10:06:50, graft 10:07:25 | 0:35 here, 0 in run 27 | ~0 | small: the lock keeps the graft alone; a callee changed after its own test would be found by the drive | yes |
| C | **Classes from the contract by one tool**, no agent [3] | agent 0.26 M for 7 LabVIEW calls; 44 s, of it 20 s model | 0:15-0:20 | ~0.25 M (7 %) | small to medium: fields, defaults and order must be in the contract | yes, OO builds |
| D | **Spawn the builders before classes and stubs** [2] | first generate 69 s after the spawn; classes and stubs take about 50 s | up to 0:50 | ~0 | medium: `tests-store` read stub terminals 18 s after its start, so it needs a "stubs ready" signal | yes |
| E | **A class joins a library in the FILE**, as a plain VI does | `lvai_create_library` 39 s; 16 to 29 s in fifteen earlier calls; the VI route 1 to 2 s | 0:15-0:35 | ~0 | medium to high: every caller, member and class constant must be renamed, or it is eBad | yes, OO builds |
| F | **Finish in one call** [4] | see below | 0:10-0:15 | ~0.08 M (2 %) | medium | yes |
| G | **Slim builder variant** for contract builds: short definition, small roster [6] | prefix 29 % of all tokens | small | up to ~0.45 M (13 %) if halved | medium to high: a missing tool leads to hand-made substitutes | yes |
| H | **Skeletons** for the main scaffold and a table-driven Caraya test [8, 9] | main thought 75 s before its AIXML, session 37 s; tests-store read server source for the assert form | 0:15-0:30 | 0.05-0.1 M (2-3 %) | small | partly |
| I | **Shorter answers**: stubs, `lvai_create_library`, `lvai_exec_state`, `steps` | about 55 k characters, much of it the same note or path list repeated | ~0 | ~0.04 M (1 %) | small, `verbose` stays | yes |
| J | **Look into parallel generates** | five overlapped and took 22 to 33 s; `ui` made 7 VIs alone in 7 s | unknown, perhaps 0:10-0:20 | 0 | none to measure; the VIs differ in size, so contention is not proven | yes |

**The old estimate for F was too high.** `ideen-atm24-opus56.md` expected 0:35 from closing the build in one
call. In this run the calls were already sent in one message, and 39 of the 51 s were
`lvai_create_library` itself, relinking and saving ten callers in LabVIEW. One call saves the turns, not that
time; E does. Why it took 39 s and not the usual 16 to 29 s is not known.

**Not worth it:** splitting a builder (more tokens, main and session finish within half a minute of each
other), and dropping the second suite run after the library (10 s; it is the only proof that the tests
survive the relink).

**Order proposed:** A at once, then B, then C with D, then E. G has the largest token saving and needs an A/B
measurement of its own. A to E together would bring the build to somewhere around 5:30 to 6 minutes; the
floor is main's scaffold (2:50), the graft (0:40) and the drive (0:45, of it 18.5 s the timeout the exam
asks for).

## 5. Open

- One run each: a difference below about 0:40 between two runs says nothing (runs 19 to 21 spread by 0.7 min).
- `pylv_status` answered after 16 s while others generated; the prompts already say not to call it.
- `store` lost about 15 s because path inputs do not persist between the input sets of one
  `lvai_run_vi_and_read_values` call; 10 of 11 sets were run again with the paths written out.
