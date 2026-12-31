# Cold build: ATM Producer/Consumer, run 10 (2026-12-30) - the end faster, the agents slower, 10:14

The same exam, contract and seven agents as run 9 (`docs/cold-build-atm-pc-cold-9.md`), built in `C:\Temp\ATM_30_12_2026_PC_4`
with the four changes run 9 had asked for: `lvai_finish_build` (`docs/build-contract.md` §11), parallel structures of a too
wide diagram stacked and the width named (`docs/diagram-layout.md` 8zd, `docs/diagram-size.md` §7), a run that waits for a
VI in use (`docs/vi-server-reference.md`), and the moment a value was read (`docs/running-vi.md`). LabVIEW 2026 32-bit.

## 1. Result

| item | run 7 | run 8 | run 9 | run 10 |
|---|---|---|---|---|
| time to the last check | 14:04 | 16:19 | 8:54 | **10:14** (20:52:49 to 21:03:03) |
| from the first agent to the last check | 9:41 | 15:13 | 8:50 | **10:02** |
| Caraya | 470 assertions, 18 test VIs | 571, 20 | 433, 18 | 547, 18 |
| failures | 0 | 0 | 0 | 0 |
| contract | 21 match | 21 match | 21 match | 21 match |
| drives after the library | 11/11 and 3/3 | 11/11 and 3/3 | 11/11 and 3/3 | 11/11 and 3/3 |
| tokens: output / cache read / cache write | 211 k / 22.0 M / 1.09 M | 210 k / 24.0 M / 0.99 M | 207 k / 17.5 M / 1.15 M | 213 k / 20.3 M / 0.97 M |
| requests | 128 | 137 | 110 | 120 |

All 22 contract VIs executable; audit 0 errors, 11 warnings (the typedefs without a description, left as they are this time).
No dialog. The contract was taken over from run 9, as run 9 had taken run 8's, so 12 s passed to the first agent.
LabVIEW was not restarted (`restart: "ifNeeded"` found nothing). One run each: no spread is known.

| phase | run 7 | run 8 | run 9 | run 10 |
|---|---|---|---|---|
| to the first agent | 4:23 | 1:06 | 0:04 | 0:12 |
| seven agents | 7:22 | 13:12 | 6:51 | **8:43** |
| library, tests, exec state, drives | 2:19 | 2:01 | 1:59 | **1:19** |

Agents, first to last message: panel 2:30, accounts 4:15, session tests 5:56, main 6:35, session 6:49, panel tests 8:01, account
tests 8:41.

## 2. The four changes

| change | what it did here |
|---|---|
| closing step in one call | 51 s in the server (suite 26, library 17, runner 10 beside it, states 6), nothing by hand; the phase 1:19 against 1:59, although 114 more assertions ran |
| a run waits for a VI in use | no `viBusy` (run 9: five calls, 36 sets). While main drove, the session agent's five calls waited and ran. Two of them stopped early, see 3 |
| the moment a value was read | main's three drives passed at the first try; run 9 repeated one (28 s). No expectation failed, so READ LATE was not needed |
| too wide diagrams | NOT better: 10 extra generations in four agents (account tests 6, panel tests 2, accounts and session tests 1), against one each in four agents of run 9 |

## 3. What made it slower

**Test VIs over the width budget.** `Test Accounts Errors.vi` came out too wide six times (2514, 2476, 2325, 2132, 2178, 2277 px)
before its cases were moved to other test VIs (1807 px, the seventh); the suite had first run against the real VIs at 20:57:40. `Test Update Panel.vi` took
three (3503, 2778, 2066 px). These two agents ended 1:50 and 1:22 after the last builder. Without that the build would have
ended after about 8:10 from the first agent - an estimate, from the session agent's end plus the closing phase.
The stacking did not apply: the width stood in ONE chain, not in loops side by side. And the note told a test agent to fold
into a subVI, naming texts to shorten, which is what it did, a few pixels at a time.

**A batch took its waiting for run time**: a set that waited 24 s for main's drive let two calls stop "before the client's time
limit" after one and three sets. Two more calls, about 15 s with their turn.

`Read Accounts.vi` was generated again for 16 px (1936 of 1920): the 10 % allowance is for test VIs only.

## 4. Changed after the run, measured in run 11 (`docs/cold-build-atm-pc-cold-11.md`)

- The note of a too wide TEST VI says to move whole cases to another test VI in one step; the Caraya agent's file too.
- A batch leaves its waiting out of the estimate and answers it as `waitedMs`.

## 5. Left open

- No agent calls `lvai_check_aixml` before generating, so the estimated width reaches it only with the render. A generator that
  stops BEFORE writing a test VI whose estimate is far over (2514 and 3503 px were) would save the first pass too.
- main waited about 1:05 for the session VIs (run 9: up to 1:37).
- As in run 9: an exact half cent, a balance inquiry on a missing account, `Simple Error Handler.vi` at the end of main.
