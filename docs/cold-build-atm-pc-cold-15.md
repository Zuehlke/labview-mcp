# Cold build: ATM Producer/Consumer, run 15 (2026-12-31) - no suite failed, 8:12

The same exam, contract and seven agents as run 14 (`docs/cold-build-atm-pc-cold-14.md`), built in `C:\Temp\ATM_30_12_2026_PC_9` with
one change: `lvai_run_caraya_tests` brings LabVIEW in front of the other programs for the run. LabVIEW 2026 32-bit, not restarted
(`ifNeeded` found nothing).

## 1. Result

| item | run 12 | run 13 | run 14 | run 15 |
|---|---|---|---|---|
| time to the last check | 9:06 | 9:16 | 8:54 | **8:12** (10:08:33 to 10:16:45) |
| to the first agent | 0:13 | 0:20 | 0:14 | 0:15 |
| seven agents | 7:27 | 6:44 | 7:23 | **6:40** |
| library, tests, exec state, drives | 1:26 | 2:12 | 1:17 | **1:17** |
| Caraya assertions in the closing suite | 499 | 490 | 571 | 471 |
| failures | 0 | 0 | 0 | 0 |
| tokens: output / cache read / cache write | 196 k / 20.1 M / 0.92 M | 189 k / 16.2 M / 1.04 M | 176 k / 19.3 M / 0.89 M | 183 k / 17.8 M / 0.90 M |
| requests | 113 | 109 | 112 | 104 |

22 of 22 executable, 21 panes match, drives 11/11 and 3/3, no dialog, audit 0 errors and 11 warnings (typedefs without a
description), `Accounts.txt` restored byte for byte. One run each, and the agents wrote fewer assertions than in run 14: part of
the difference is chance.

Agents, first to last message: panel 2:00, accounts 3:53, account tests 4:10, main 5:37, panel tests 5:43, session 5:56, session tests **6:29**.

## 2. What was different

- **Every suite was green at its first run** (139, 256, 76 and 471 assertions), and no run lacked its report. In run 14 the panel tests ran five
  suites and three probe VIs; here one suite.
- **The foreground change ran, but was not needed for the focus rows.** The account suite took the foreground from `claude`
  (`takenFrom`). When the panel suite, the one with `Key Focus` rows, ran at 10:14, LabVIEW was in front already (no `foreground` in its answer), after the
  main builder's drives. So this build does not show that the change saved the time; the measurement with a window in front does
  (`docs/labview-unit-testing.md`, "A test of the key focus").
- The main builder's three drives were green at the first attempt again (28, 5 and 1 of as many). The builders generated their VIs once.

## 3. What was slow

**Test VIs over the size budget, in the agent that ended last.** The session tests generated 2809 x 833, 1612 x 1454, 1350 x 1416 and
1544 x 1257 px, and needed three more passes. Their callees were real at 10:14:16, the suite started at 10:14:59: about 0:40 of the build. The
agent's own reason: two `Session` clusters in a table constant are about 550 px high. The panel test was once 2155 px wide.

**The main builder's slice has no types.** `forBuilder=main` answered `types: {}`: the slice collects the types its own VIs' terminals
name, and a supplied VI has no pane in the contract. The builder read them out of `build-contract.json` with a script, which the
slice is there to avoid. Its callees' terminals name the types it needs.

## 4. Next

- `BuildContractSlice`: collect the types of the callees' terminals too, for a VI without a pane of its own.
- The generator stops before writing a test VI whose estimated size is far over the budget (runs 10 and 12 to 15). The estimate covers the WIDTH only; three
  of the four here were too high.

BOTH DONE, 2026-12-31, the second at its source: the composer puts a tall row's fields into columns, and the eight test VIs of
this run come out within the budget the first time (`docs/diagram-size.md` §7, `docs/build-contract.md`).
