# Cold build: ATM Producer/Consumer with classes and a user event, run 26 (2026-12-22)

This repeats run 25 (`docs/cold-build-atm-pc-oo-25.md`) in `C:\Temp\ATM_22_12_2026_PC_OO` with contract,
prompts, drive scenarios, model (Opus 5.6) and server unchanged. One thing differed on purpose: **LabVIEW was
NOT restarted.** It had been up for 9 hours, its palettes loaded (`docs/labview-state.md` §7), with no
project, window or user VI of an earlier build in memory. The export cache was warm. ONE run.

## 1. Result

Stubs 17/17, verify 17 match (by the builders), exec state 28/28, Caraya 48 + 49 assertions with 0
failures (before and after the library), drive 24/24 and 4/4 (3/3 after the library, outside the measured
time), audit clean, panel image identical to the supplied VI. No VI was fixed by the orchestrator.

- **Two VIs outside the contract:** the main builder folded two stretches of a 19-stage chain into
  `Start ATM.vi` and `Publish ATM Display.vi`. It asked for `private`; they are PUBLIC, because the main VI
  calls them from outside the library. `Set Controls Disabled.vi` is private.
- **One expectation was changed after a failure:** the session tests expected `Clear Input` FALSE after
  Fast Cash, the method answered TRUE. The spec does not say; the tester took over the observed value.
- tests-session RAN its suite itself this time (runs 24 and 25: NOT RUN).
- `callersLeftBroken`: three VIs in Scratch.

## 2. Time

Request 08:20:30, delivered 08:29:19.

| phase | run 24 | run 25 | run 26 |
|---|---|---|---|
| orientation | 0:37 | 0:22 | 0:45 |
| folder, inputs, LabVIEW start (runs 24, 25) | 0:43 | 0:39 | **0:03** |
| two classes, contract check | 0:58 | 1:12 | 0:48 |
| stubs, six agents spawned | 0:31 | 0:17 | 0:19 |
| builders and test agents, parallel | 3:20 | 4:45 | **3:23** |
| graft, bind, description | 0:44 | 1:24 | 1:23 |
| drive | 0:50 | 0:49 | 0:53 |
| project list, library, folders | 1:05 | 1:10 | 0:50 |
| final checks | 0:17 | 0:26 | 0:25 |
| **request to delivered** | **9:05** | **11:04** | **8:49** |

- **No stall.** The generate calls took 6 - 28 s (run 25: 77 - 118 s), no call answered `stillRunning`, and
  the agents spent 518 s in LabVIEW calls against 978 s. That fits the palette finding.
- **The 16 s against run 24 are not a gain of package A**: run 24 spent 34 s starting LabVIEW. Without
  that start it is 8:31 against 8:49.
- **31 s went to the graft guard again.** GRAFT NOW came 4 s after the last report, but the last OVERLAP of
  two agents' calls was 27 s old, and the guard holds for 60 s. No orchestrator call was involved. Run 25's
  advice (run no suite before the graft) therefore does not remove the wait. Without it: about 8:18 (an
  estimate).

## 3. Tokens

| seven agents | run 24 | run 25 | run 26 |
|---|---|---|---|
| first request read the prompt cache | 0 of 7 | 4 of 7 | 4 of 7 |
| cache write | 1.09 M | 0.77 M | **0.76 M** |
| cache read | 7.9 M | 11.0 M | 9.6 M |
| requests | 67 | 89 | 79 |
| output | 105 k | 108 k | 109 k |
| weighted (input 1, read 0.1, write 1.25, output 5) | 2.68 M | 2.61 M | **2.45 M** |

- **Package A: 8 % less than run 24**, with the 30 % smaller cache write of run 25 repeated. The request
  count varies from run to run (67 - 89) and moves the total as much as the spawn order does.
- **Orchestrator:** 28 requests, 1.10 M weighted (run 25: 32 and 1.16 M). It carried 200 - 250 k tokens of
  this session's context; run 24's fresh session took 1.01 M.

## 4. Open

- The guard wait: two runs in a row lost about 30 s. Fixed the same day: the 60 s window
  became a lock that lasts exactly as long as a project change (`docs/build-contract.md` §8a). Run 27
  measured it: the graft did not wait.
