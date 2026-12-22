# Cold build: ATM Producer/Consumer with classes and a user event, run 24 (2026-12-21)

This repeats run 22 (`docs/cold-build-atm-pc-oo-22.md`) in `C:\Temp\ATM_21_12_2026_PC_OO_7` on
`main` (0aaae1d4; the server says b12096b4, with no difference under `src`, `scripts` or `.claude`).
Run 23 (`ATM_21_12_2026_PC_OO_6`) has no document, only the `TIMING.md` in its folder.

Inputs, contract, agent prompts and drive scenarios were run 23's, apart from the folder name.
Three things differed:
- **The model:** all seven agents ran on Opus 5.6. Run 23's ran on Opus 5.5 (read from the transcripts).
- **The spawn:** the six agents were spawned in ONE message, not one per message.
- **The start:** LabVIEW was not running and was started cold (34 s). The export cache was warm.

This was ONE run.

## 1. Result

| item | run 22 | run 24 |
|---|---|---|
| stubs | 17/17 | 17/17 |
| exec state | 26/26 | 29/29 |
| verify | 17 match | 17 match |
| Caraya, after the library | 7 + 12 tests, 0 failures | 55 + 75 assertions, 0 failures |
| drive | 24/24 and 4/4 | 24/24 and 4/4, same scenarios |
| audit | clean | clean |
| graft refused | no | no |
| orchestrator fix to any VI | none | none |

- **Main VI:** it was driven before the library was made, as in earlier runs. A short drive after
  it (login, balance, terminate; outside the measured time) passed 3/3.
- **Panel:** the main VI ends in Simple Error Handler, with no new `error out` indicator.
- **One VI outside the contract:** the main builder wrote `Send Button Command.vi` for the code its
  Left and Right Buttons frames share. It asked for `private` in ATM.lvlib. That was not done: the main VI
  calls it from outside the library. `Get Pressed Button Row.vi` became private instead, because
  only `Send Button Command.vi` calls it now.
- **tests-session:** it reported NOT RUN again (stubs at its single check). The suite passed in the final checks.
- **`callersLeftBroken`:** two Scratch harnesses and the scaffold.

## 2. Time

Request 21:19:48, delivered 21:28:53.

| phase | from - to | min:s |
|---|---|---|
| orientation (finding run 23's prompts and scripts) | 21:19:48 - 21:20:25 | 0:37 |
| folder, inputs, LabVIEW cold start | 21:20:25 - 21:21:08 | 0:43 |
| two classes, contract check | 21:21:08 - 21:22:06 | 0:58 |
| 17 stubs, six agents spawned | 21:22:06 - 21:22:37 | 0:31 |
| builders and test agents, parallel | 21:22:37 - 21:25:57 | 3:20 |
| graft, bind, description | 21:25:57 - 21:26:41 | 0:44 |
| drive | 21:26:41 - 21:27:31 | 0:50 |
| project list, library, folders | 21:27:31 - 21:28:36 | 1:05 |
| final checks | 21:28:36 - 21:28:53 | 0:17 |
| **request to delivered** | | **9:05** |

Run 22 took 9.9 min and left about 4 min of orientation out. Without orientation this run took 8:28.

Per agent, spawn to report (harness duration), min:

| agent | run 22 | run 24 |
|---|---|---|
| class | 0.9 | 0.8 |
| ui | 2.3 | 1.8 |
| store | 2.1 | 2.3 |
| tests-store | 2.8 | 2.5 |
| tests-session | 2.6 (NOT RUN) | 2.2 (NOT RUN) |
| session | 4.3 | **3.0** |
| main phase 1 (now the critical path) | 4.0 | **3.3** |

## 3. Tokens and tool time

| all seven agents | run 23 (Opus 5.5) | run 24 (Opus 5.6) |
|---|---|---|
| requests | 144 | **67** |
| output | 155 k | **105 k** |
| tool calls (failed) | 192 (1) | 144 (0) |
| LabVIEW tool time | 184 s | 241 s |

## 4. What it says

- The parallel phase fell from 4.65 min (run 22) to 3.3 min. LabVIEW tool time did not fall, so the
  gain is model time: fewer than half the requests and a third less output than run 23.
- The model and the spawn both changed, so one run cannot divide the gain between them.
- The critical path moved from the session builder to the main scaffold.
- The orchestrator's own serial steps (everything outside the parallel phase and the graft) are now
  5 of the 9 minutes. That is where the next gain is, not in splitting a builder.
