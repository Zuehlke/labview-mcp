# Cold build: ATM Producer/Consumer, run 13 (2026-12-30) - the scenario lock in a build, 9:16

The same exam, contract and seven agents as run 12 (`docs/cold-build-atm-pc-cold-12.md`), built in `C:\Temp\ATM_30_12_2026_PC_7`
with the one change that run had led to: a `steps` scenario of `lvai_running_vi` keeps LabVIEW to itself, 30 s at a stretch.
LabVIEW 2026 32-bit, not restarted (`ifNeeded` found nothing).

## 1. Result

| item | run 10 | run 11 | run 12 | run 13 |
|---|---|---|---|---|
| time to the last check | 10:14 | 10:06 | 9:06 | **9:16** (23:40:40 to 23:49:56) |
| to the first agent | 0:12 | 0:16 | 0:13 | 0:20 |
| seven agents | 8:43 | 8:25 | 7:27 | **6:44** |
| library, tests, exec state, drives | 1:19 | 1:25 | 1:26 | **2:12** (a test run without a report, §3) |
| Caraya assertions in the closing suite | 547 | 616 | 499 | 490 |
| failures | 0 | 0 | 0 | 0 |
| tokens: output / cache read / cache write | 213 k / 20.3 M / 0.97 M | 202 k / 17.5 M / 1.06 M | 196 k / 20.1 M / 0.92 M | 189 k / 16.2 M / 1.04 M |
| requests | 120 | 114 | 113 | 109 |

22 of 22 executable, 21 panes match, drives 11/11 and 3/3, no dialog, audit 0 errors and 11 warnings (typedefs without a
description), `Accounts.txt` restored byte for byte. One run each.

Agents, first to last message: panel 2:05, accounts 3:51, account tests 4:24, main **5:57** (run 12: 7:27), session 6:05,
session tests 6:14, panel tests 6:29.

## 2. The scenario lock

**All three drives of the main builder were green at the first attempt**: 28 of 28, 4 of 4 and 1 of 1, `queuedMs` only before a
first step (4.7 s and 0.6 s), never between two. In run 12 the first two drives had failed on presses that came 13 s and 22 s late.
From the first drive (23:45:46) to the last answer took 0:58, against 1:46.

**What it cost the others.** The three scenarios held LabVIEW for 14.0 s, 19.8 s and 2.5 s, and the calls beside them waited:
five runs of the session builder took 18 to 48 s each at 1 to 5 s of work of their own. The 19.8 s are the inactivity drive,
most of it a `wait` in which the ATM is meant to do nothing and LabVIEW stands idle. How much of it reached the end of
the build is not known: the last agent (panel tests, 23:47:44) had a generation of 39 s beside the drives, made for a diagram that was too wide.

## 3. The closing suite wrote no report

`lvai_finish_build` answered `ok: false`, `failedAtStep: tests`, "The run wrote no JUnit report". Caraya's own window showed
490 passed, 0 failed at that moment; only the file was missing. The same runner, called again with nothing changed, wrote it: 490 tests, 0 failures.
This is the sporadic case of `docs/labview-unit-testing.md` (error 1 at `Generate User Event` in Caraya's `Send Test Event.vi`),
probably: `lvai_finish_build` copies the note "Read runnerErrorOut" but NOT `runnerErrorOut`, so this run's code is not known.
Looking into it and running the suite again took about 0:50 of the 2:12.

## 4. What else was slow

`Test Update Panel` was generated three times for its width (2456, 2588, 2013 px), about 1:10 of generating in the agent that
ended last; three VIs of the session tests were over the budget and generated again.

## 5. Next

- DONE the same night, in a build since run 14 (`docs/cold-build-atm-pc-cold-14.md`): `lvai_run_caraya_tests`, and with it `lvai_finish_build`, repeats a run that ended
  without a new report ONCE and says so (`repeated`); `lvai_finish_build` passes `runnerErrorOut` on.
  `docs/labview-unit-testing.md` §4b.
- The generator stops before writing a test VI whose estimated width is far over (as in runs 10 and 12).
- A scenario could give LabVIEW away during a long `wait`. Its next step may then come late, which is what the lock is there to prevent:
  not without a measurement.
