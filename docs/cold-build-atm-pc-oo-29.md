# Cold build: ATM Producer/Consumer with classes and a user event, run 29 (2026-12-22)

This repeats run 28 (`docs/cold-build-atm-pc-oo-28.md`) in `C:\Temp\ATM_22_12_2026_PC_OO_4`: same contract, specs,
drive scenarios, model (Opus 5.6) and LabVIEW process. What differed: the main builder GRAFTS BY ITSELF once
`mode=callees` answers `ready` (`docs/build-contract.md` §8b) - the first whole build with it - so its prompt has one
phase instead of two. ONE run. Section 4 says what could be faster or cheaper; nothing of it is implemented.

## 1. Result

Stubs 17/17, verify 17 match (by the builders), exec state 31/31, Caraya 34 + 27 tests with 0 failures (before and
after the library), audit clean, panel image identical to the supplied VI (compared after the library). Drive 24 of 24
and 4 of 4 at the first attempt, a short one after the library 3 of 3.

- **Three VIs outside the contract** again, other ones again: `Start ATM.vi`, `Publish Display.vi`,
  `Enqueue Pressed Button.vi`.
- **A gap in `spec-notes.txt`**: it does not say whether `Balance Inquiry` and `Fast Cash` clear the input field.
  The session builder clears it, the test agent expected FALSE: 4 red tests in the first run. The test agent then
  changed ITS cases (an `Activity` command follows), so the flag directly after those two is not checked.
- **Not fully cold**: the main builder read about 100 lines of the reports on two earlier ATM builds
  (`cold-build-atm-pc-cold-1.md`, `-2.md`) for the user event's syntax. No agent did that in run 28.
- `callersLeftBroken`: three VIs in Scratch. No negative control was run.

## 2. Time

Request 10:39:23, delivered 10:46:34.

| phase | run 24 | run 25 | run 26 | run 27 | run 28 | run 29 |
|---|---|---|---|---|---|---|
| orientation | 0:37 | 0:22 | 0:45 | 0:19 | 0:11 | 0:24 |
| folder, inputs, LabVIEW start (runs 24, 25) | 0:43 | 0:39 | 0:03 | 0:07 | 0:07 | 0:06 |
| two classes, contract check | 0:58 | 1:12 | 0:48 | 0:43 | 0:44 | 0:39 |
| stubs, six agents spawned | 0:31 | 0:17 | 0:19 | 0:19 | 0:18 | 0:20 |
| builders and test agents, parallel | 3:20 | 4:45 | 3:23 | 3:04 | 3:16 | 3:42 with the graft |
| graft, bind, description | 0:44 | 1:24 | 1:23 | 1:01 | 0:48 | - |
| *builders and graft together* | *4:04* | *6:09* | *4:46* | *4:05* | *4:04* | ***3:42*** |
| drive | 0:50 | 0:49 | 0:53 | 0:51 | 0:52 | 0:52 |
| looking into the failed drive | - | - | - | 1:38 | - | - |
| project list, library, folders | 1:05 | 1:10 | 0:50 | 0:46 | 0:51 | 0:48 |
| final checks | 0:17 | 0:26 | 0:25 | 0:30 | 0:20 | 0:20 |
| **request to delivered** | **9:05** | **11:04** | **8:49** | **9:18** | **7:27** | **7:11** |

- The shortest of the six, but only 0:16 below run 28: within what two runs differ by anyway.
- **The early graft worked.** Scaffold and last callee were ready within a second of each other (10:43:44 and
  10:43:43), `ready` came on the first call after 3.3 s, the graft ran 10:43:51 to 10:44:05, the project was closed at
  10:44:19. The other agents reported at 10:44:31, main at 10:44:33. Grafting after the last report would have
  added about 0:45 (run 28's graft phase was 0:48; an estimate).
- **What the graft cost the others**: `session` and `tests-session` were in LabVIEW calls when it ran, and calls that
  take 1 to 5 s took 11 to 21 s: about 10 s each. Nobody was refused and nobody met `staleInMemory`.
- The gain is hardly visible in the total because the other builders took longer than in run 28 (last one 3:39
  after the spawns against 3:16) and the orientation 0:13 more.
- **main, session and tests-session now end within 4 s of each other.** Shortening one alone gains nothing.

## 3. Tokens

| seven agents | run 24 | run 25 | run 26 | run 27 | run 28 | run 29 |
|---|---|---|---|---|---|---|
| first request read the prompt cache | 0 of 7 | 4 of 7 | 4 of 7 | 4 of 7 | 4 of 7 | 4 of 7 |
| cache write | 1.09 M | 0.77 M | 0.76 M | 0.77 M | 0.73 M | 0.78 M |
| cache read | 7.9 M | 11.0 M | 9.6 M | 8.3 M | 9.0 M | 9.3 M |
| requests | 67 | 89 | 79 | 69 | 75 | 76 |
| output | 105 k | 108 k | 109 k | 111 k | 106 k | 112 k |
| weighted (input 1, read 0.1, write 1.25, output 5) | 2.68 M | 2.61 M | 2.45 M | 2.35 M | 2.34 M | 2.46 M |

Orchestrator: 19 requests, 0.86 M (run 28: 21 and 1.09 M). Both together **3.32 M** (run 28: 3.42 M). The agents
cost 5 % MORE; the saving is the orchestrator's: its context was summarised automatically while the class agent
ran, from 374 k to 166 k a request. The summary itself is not in the transcript's usage, so it is not counted here.
This is measure A seen by accident: a small context costs less.

The fixed agent prefixes are again about 0.98 M, 30 % of everything.

## 4. What could be better

The "seen" column is MEASURED, every gain an ESTIMATE from it. Gains overlap and must not be added. Base: 7:11 and
3.32 M. Letters as in run 28; B is done.

| | measure | seen in run 29 | time | tokens | risk | code |
|---|---|---|---|---|---|---|
| D1 | **Spawn main and session WITH the class agent**, the rest after the stubs | main first needs a stub 62 s after its start, session 57 s; classes and stubs take about 47 s | 0:30-0:45 | ~0 | small to medium: about 10 to 15 s of slack; a builder too early sees no callee and must wait, not rebuild it | none, brief and prompts |
| K | **Close gaps in the message contract before the spawn**: every one-shot flag of every command | 4 red tests, 39 s of rework in `tests-session` | 0 alone, needed for D1 | ~0.05 M (1-2 %) | none | none |
| A | **Build in a fresh session** | 374 k a request before the summary, 166 k after it | ~0 | 0.1-0.25 M (3-7 %) | none | none |
| E | **A class joins a library in the FILE** | `lvai_create_library` 37 s (run 28: 39; run 27: 18) | 0:15-0:35 | ~0 | medium to high: every caller, member and class constant must be renamed, or it is eBad | large |
| C | **Classes from the contract by one tool**, no agent | agent 0.27 M; 39 s, of it 21 s model | 0:15-0:20, mostly gone after D1 | ~0.25 M (8 %) | small to medium | medium |
| G | **Slim builder variant** for contract builds | prefix 30 % of all tokens | small | up to ~0.45 M (13 %) if halved | medium to high: a missing tool leads to hand-made substitutes | medium, plus an A/B run |
| H | **Skeletons** for the main scaffold (user event with a cluster, graft-ready) and a table-driven Caraya test | main: 191 of 230 s are model time, two thoughts of 54 and 90 s; it searched old reports for the syntax | 0:20-0:40 with D1 | 0.05-0.1 M (2-3 %) | small | small |
| I | **Shorter answers**, first a FAILED `lvai_generate_vis` | two failed ones of 25 k and 31 k characters in `tests-session`; a good one is 1 to 7 k | ~0 | ~0.05 M (1-2 %) | small, `verbose` stays | small |
| F | **Finish in one call** | the calls already go out in one message; 37 of 48 s are `lvai_create_library` | 0:10-0:15 | ~0.05 M (2 %) | medium | medium |
| J | **Look into parallel generates** | three overlapped at 10:42:31 and took 19 to 25 s; `ui` alone 8 s for five VIs | unknown | 0 | none to measure | - |

**Order proposed:** D1 with K first - no code, and the largest gain in time - then H, since main is on the critical
path; then E. For tokens A at once, then C, then G. D1, H and E together might bring the build to about 5:30 to 6:00.
The drive (0:52, of it 18.5 s the timeout the exam asks for) stays.

**What run 28 said and run 29 changes:** D was rated medium because `tests-store` needs stubs 18 s after its start.
Only the TEST agents need them that early; D1 leaves them where they are.

## 5. Open

- One run each: a difference below about 0:40 between two runs says nothing.
- Why `lvai_create_library` took 37 and 39 s in the last two runs and 18 to 23 s in the two before is not known; the
  LabVIEW process has been up since the evening before.
- Whether `Clear Input` should be TRUE after `Balance Inquiry` and `Fast Cash` is for the spec to say.
