# Cold build: ATM Producer/Consumer with classes and a user event, run 22 (2026-12-21)

This repeats run 21 (`docs/cold-build-atm-pc-oo-21.md`) in `C:\Temp\ATM_21_12_2026_PC_OO_5` on
branch `fix/issue-batch-267-277`: commit b3579943 plus the uncommitted follow-ups (#269 content
memory of the reader's date shortcut, 19 more #270 round-trip cases, `strict` on lvai_generate_vi
and lvai_generate_vis). The build itself had ONE difference from run 21: the folder name. The
inputs, the contract (`make_contract.py`), the seven agent prompts, GRAFT NOW, the two drive
scenarios and the final steps were run 21's.

The server was rebuilt before the run. The reader changed, so the export cache dropped 690
entries of the older reader code and filled them again in the background (`readerPrewarm`). The
build started only once `exportCache` was `warm` (100 %), as in runs 19-21. LabVIEW was restarted
with `restart: "always"`, and the six agents were spawned one per message. This was ONE run.

The prompts, GRAFT NOW and the drive steps were taken from run 21's scratchpad files
(`run21_agents.json`, `run21_drive.json`, `setup21.sh`) and its transcript. Finding them took
about 4 minutes before the request time below, which is not counted. Run 18 §4 point 6 already
proposed keeping them in the build folder.

## 1. Result

| item | run 21 | run 22 |
|---|---|---|
| stubs | 17/17 | 17/17 |
| exec state | 26/26 | 26/26 |
| verify | 17 match | 17 match |
| Caraya | 23 + 14 tests, 0 failures | 7 + 12 tests, 0 failures, after the library |
| drive | 24/24 and 4/4 | 24/24 and 4/4, same scenarios |
| audit | clean | clean |
| graft refused | no | no |
| orchestrator fix to any VI | none | none |

- **Test counts:** they are the agents' own choice from the same prompts. tests-store wrote 7
  cases in 3 test VIs (run 21: 23), tests-session 12 in 3 (run 21: 14).
- **tests-session:** it reported NOT RUN again, because the session methods were still stubs at its single check.
  Its suite passed 12/12 in the final checks. It names its assumptions for the Focus Input and
  Clear Input flags, which spec-notes.txt does not settle.
- **`callersLeftBroken`:** `lvai_create_library` named the three Scratch harnesses and the scaffold, as in runs 19-21.
- **Main VI:** it again ends in a new `error out` indicator.
- **Session builder:** its first `lvai_generate_vis` wrote 3 methods and refused 4, because
  case tunnels had no uid. It added the uids and generated the 4 again.

## 2. Time

| phase | run 21 (min) | run 22 (min) |
|---|---|---|
| request to six agents spawned | 2.55 | **2.4** |
| builders and test agents, parallel (first spawn to the session builder's report) | 5.25 | **4.65** |
| graft, bind, description | 0.6 | 0.7 |
| drive | 0.9 | 0.85 |
| project list, library, folders, final checks | 1.3 | 1.45 |
| **request to delivered** | **10.7** | **9.9** |

Request 16:07:29, six agents spawned 16:09:22-16:09:52, session builder done 16:14:00, GRAFT NOW
16:14:17, delivered 16:17:25. The class agent took 54 s (run 21: 49 s). LabVIEW's restart took 17 s.

Per agent, spawn to report, min:

| agent | run 21 | run 22 |
|---|---|---|
| ui | 2.5 | 2.3 |
| store | 2.5 | **2.1** |
| tests-store | 3.3 | 2.8 |
| tests-session | 3.5 (NOT RUN) | 2.6 (NOT RUN) |
| main phase 1 | 4.1 | 4.0 |
| session (the critical path) | 5.15 | **4.3** |

## 3. Tokens and tool time

| | run 21 | run 22 |
|---|---|---|
| requests | 146 | 123 |
| output | 154 k | 135 k |
| cache write | 0.73 M | 0.71 M |
| cache read | 18.1 M | 15.5 M |
| tool calls (failed) | 181 (1) | 154 (2) |
| LabVIEW tool time, all agents | 170 s | 180 s |

Per agent (requests, output): class 10 / 3.2 k, ui 16 / 16.6 k, store 17 / 16.0 k, tests-store
17 / 15.9 k, main 25 / 32.4 k, session 22 / 33.3 k, tests-session 16 / 17.6 k. The slowest
LabVIEW calls: `lvai_graft_diagram` 18 s, the `lvai_generate_vis` of 5-7 members 7-11 s.

## 4. What it says

- The branch changes nothing in the build path that slows it. LabVIEW tool time is 180 s against
  170 s, within run-to-run spread, and every check matched run 21.
- The 0.8 min gain is almost all model time: fewer requests (123 against 146), most visibly in the
  session builder (22 requests, 4.3 min, against 23 and 5.15). One run does not separate that from
  run-to-run spread. Runs 19-21 spread 10.7-11.4 min.
- The reader's new skip memory (`reader-link-skips.json`) did not show in the times. The build reads
  its own VIs with the date shortcut as before. The memory adds one SHA-256 per linked file and
  read, a few milliseconds.
