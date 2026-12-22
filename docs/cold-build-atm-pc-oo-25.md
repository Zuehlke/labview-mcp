# Cold build: ATM Producer/Consumer with classes and a user event, run 25 (2026-12-21)

This repeats run 24 (`docs/cold-build-atm-pc-oo-24.md`) in `C:\Temp\ATM_21_12_2026_PC_OO_8` to measure
package A of `docs/ideen-atm24-opus56.md` (branch `docs/atm-build-economy`, 5edec26c): one agent per
message, prompts as files, no turns for clean reports. Contract, prompts, drive scenarios and model
(Opus 5.6) were run 24's; the four builder prompts also ask for `mode=verify`. LabVIEW was started cold,
the export cache was warm.

**ONE run, and a stall of about 73 s in the parallel phase hides the effect on time (§3).** The
orchestrator was a long, compacted session; run 24's was a fresh one.

## 1. Result

Stubs 17/17, verify 17 match (by the builders), exec state 28/28, Caraya 28 + 52 assertions with 0
failures (before and after the library), drive 24/24 and 4/4 (3/3 after the library, outside the
measured time), audit clean, panel render identical to the
supplied VI. No VI was fixed by the orchestrator.

- `Get Pressed Button Row.vi` is PUBLIC in ATM.lvlib: the main VI calls it directly (run 24 had a
  helper in between). Copying run 24's `private` would have broken the main VI.
- tests-session reported NOT RUN again; the orchestrator ran the suite (28/28).

## 2. Time

Request 22:46:33, delivered 22:57:37.

| phase | run 24 | run 25 |
|---|---|---|
| orientation | 0:37 | 0:22 |
| folder, inputs, LabVIEW cold start | 0:43 | 0:39 |
| two classes, contract check | 0:58 | 1:12 |
| stubs, six agents spawned | 0:31 | **0:17** |
| builders and test agents, parallel | 3:20 | **4:45** |
| graft, bind, description | 0:44 | **1:24** |
| drive | 0:50 | 0:49 |
| project list, library, folders | 1:05 | 1:10 |
| final checks | 0:17 | 0:26 |
| **request to delivered** | **9:05** | **11:04** |

Six messages instead of one cost nothing: the spawns took 9 s (22:48:54 - 22:49:03).

## 3. Why it was slower

- **A stall, about 73 s: LabVIEW was still loading its palettes.** All six generate calls started
  22:50:19 - 22:51:04 and came back 22:52:14 - 22:52:19, after 77 - 118 s; run 24's took 8 - 18 s. LabVIEW
  had been started at 22:46:58, and the stall ended 316 s after that. Replayed the same evening,
  `docs/labview-state.md` §7: the same six calls take 12 - 209 s on a LabVIEW just started and 7 - 14 s on
  the same LabVIEW once the palette walk is over. (This entry said CAUSE NOT ESTABLISHED before.)
  Still open: run 24 also started LabVIEW cold and met no stall.
- **The class agent was slower before that**, alone on LabVIEW (`lvai_create_class` 15 and 16 s against 10
  and 7 s). The replays show the same: 6 - 14 s beside the palette walk, 4 s after it.
- **31 s of the graft were a `projectChangeWhileParallel` wait.** The orchestrator ran the session suite
  (22:53:29) while the ui agent still called LabVIEW, which armed the 60 s window. Run a suite reported
  NOT RUN after the LAST agent has reported, or after the graft.
  (Run 26 waited 31 s with no suite of the orchestrator's: any two overlapping agent calls in the last 60 s do it.)

Without the stall and that wait it would have been about 9:20 (an estimate): no sign of a gain in time.

## 4. Tokens

| seven agents | run 23 | run 24 | run 25 |
|---|---|---|---|
| first request read the prompt cache | 4 of 7 | 0 of 7 | **4 of 7** |
| cache write | 0.75 M | 1.09 M | **0.77 M** |
| cache read | 18.1 M | 7.9 M | 11.0 M |
| requests | 144 | 67 | 89 |
| output | 155 k | 105 k | 108 k |
| weighted (input 1, read 0.1, write 1.25, output 5) | 3.52 M | 2.68 M | 2.61 M |

- **The staggered spawn works**: 29 % less cache write, with starts only 1 - 2 s apart, because the two
  types alternated. The second agent of a type started 3 s after the first.
- **Most of that was eaten by 22 more requests** (each re-reads the context): the `stillRunning` answers
  and their `lvai_job_status` calls of the stall are part of it. Net 2.5 % less.
- **Orchestrator:** 32 requests, 1.16 M weighted (run 24: 27 and 1.01 M). Not comparable: this session
  carried an older context of 170 - 237 k tokens.
- **"No turn for a clean report" saves nothing here**: the client wakes the orchestrator for every report.
