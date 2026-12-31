# Cold build: ATM Producer/Consumer, run 14 (2026-12-31) - the closing step in one go, 8:54

The same exam, contract and seven agents as run 13 (`docs/cold-build-atm-pc-cold-13.md`), built in `C:\Temp\ATM_30_12_2026_PC_8`
with the one change that run had led to: a suite that ends without a report is run once more by the tool itself.
LabVIEW 2026 32-bit, not restarted (`ifNeeded` found nothing).

## 1. Result

| item | run 11 | run 12 | run 13 | run 14 |
|---|---|---|---|---|
| time to the last check | 10:06 | 9:06 | 9:16 | **8:54** (00:19:37 to 00:28:31) |
| to the first agent | 0:16 | 0:13 | 0:20 | 0:14 |
| seven agents | 8:25 | 7:27 | 6:44 | **7:23** |
| library, tests, exec state, drives | 1:25 | 1:26 | 2:12 | **1:17** |
| Caraya assertions in the closing suite | 616 | 499 | 490 | 571 |
| failures | 0 | 0 | 0 | 0 |
| tokens: output / cache read / cache write | 202 k / 17.5 M / 1.06 M | 196 k / 20.1 M / 0.92 M | 189 k / 16.2 M / 1.04 M | 176 k / 19.3 M / 0.89 M |
| requests | 114 | 113 | 109 | 112 |

22 of 22 executable, 21 panes match, drives 11/11 and 3/3, no dialog, audit 0 errors and 11 warnings (typedefs without a
description), `Accounts.txt` restored byte for byte. One run each.

Agents, first to last message: panel 2:35, accounts 4:17, account tests 4:38, session tests 4:55, main 6:24, session 6:35,
panel tests **7:10**.

## 2. What the changes of this branch did here

- **The repeat was needed and worked**, in the panel tests: error 1 in Caraya's `Send Test Event.vi`, no report, the second run in the
  same call 97 of 97. The agent spent no turn on it. The closing suite wrote its report at the first attempt.
- **`addedToSuite` was exercised for the first time**: `Test Update Panel Focus.vi`, split off for width and not in the contract's
  `writes`, was listed and run by `lvai_finish_build`.
- **The scenario lock**: the main builder's three drives were green at the first attempt again (28, 6 and 1 of as many).
- **Tests beside builders found a real defect**: `Read Accounts.vi` dropped error 7 for a missing file. The account tests failed on it
  at 00:23:52, the builder found it itself and had regenerated the VI by 00:24:05.

## 3. What was slow

**The key focus, again in the agent that ended last.** The first panel suite failed on the two rows that expect `Key Focus`, the same
suite unchanged passed at its second run. The agent built three probe VIs, generated the test again with a wait of 300 ms and ran the suite twice more:
from 00:25:12 to 00:27:14. Without it the session builder would have ended last, at 00:26:31, so the build lost about 0:43.
The likely cause is the one measured the evening before: another Windows program in front of LabVIEW
(`docs/labview-unit-testing.md`, "A test of the key focus"). It fits that the failed run lay before the main builder's first drive, whose key
press brings LabVIEW to the front, and the green ones after it. NOT proven: which window was in front was not recorded, and one of the
agent's probes failed once, in its first run, after the drives. The agent's own reading was a window that comes to the front late.

Smaller: the panel test was too wide twice (2590 and 2217 px), the account errors once (2412 px), a session test once too high
(1454 px): four VIs generated again. The main builder waited 2:19 in `mode=callees` for the session builder.

## 4. Next

- DONE 2026-12-31, in a build since run 15 (`docs/cold-build-atm-pc-cold-15.md`): `lvai_run_caraya_tests` brings LabVIEW to the front for the run and puts the other window back.
  Behind a foreign window this build's panel suite failed 3 of 3 without it and passed 3 of 3 with it, so section 3's cause is possible;
  that it WAS the one in this build stays unproven.
- The generator stops before writing a test VI whose estimated width is far over (as in runs 10, 12 and 13).
