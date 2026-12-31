# Cold build: ATM Producer/Consumer, run 16 (2026-12-31) - no failure, no test table too high, 9:10

The same exam, contract and seven agents as run 15 (`docs/cold-build-atm-pc-cold-15.md`), built in `C:\Temp\ATM_30_12_2026_PC_10` with its
two "Next" points done: the composer puts a tall row's fields into columns, and a builder's slice carries the types of what it calls.
LabVIEW 2026 32-bit, not restarted (`ifNeeded` found nothing). The server had finished reading the examples into its cache first (3 min
after the build; an earlier start would have measured that too).

## 1. Result

| item | run 13 | run 14 | run 15 | run 16 |
|---|---|---|---|---|
| time to the last check | 9:16 | 8:54 | **8:12** | 9:10 (13:57:12 to 14:06:22) |
| to the first agent | 0:20 | 0:14 | 0:15 | 0:16 |
| seven agents | 6:44 | 7:23 | **6:40** | 7:48 |
| library, tests, exec state, drives | 2:12 | 1:17 | 1:17 | **1:06** |
| Caraya assertions in the closing suite | 490 | 571 | 471 | 358 |
| failures | 0 | 0 | 0 | 0 |
| tokens: output / cache read / cache write | 189 k / 16.2 M / 1.04 M | 176 k / 19.3 M / 0.89 M | 183 k / 17.8 M / 0.90 M | 211 k / 17.5 M / 0.95 M |
| requests | 109 | 112 | 104 | 108 |

22 of 22 executable, 21 panes match, drives 11/11 and 3/3, no dialog, audit 0 errors and 11 warnings (typedefs without a
description), `Accounts.txt` restored byte for byte.

Agents, first to last message: panel 2:08, tests-accounts 4:37, accounts 4:54, main 6:07, session 6:08, tests-panel 7:05, tests-session **7:37**.

## 2. What the two changes did

- **No table of cases was too high.** All eight session tests were within the budget at their first generation (run 15: three of four too
  high, three more passes). What was generated again for its size was a HELPER, `Check Session Step.vi` (1895 x 1161, parallel nodes, no
  table), and `Test Update Panel.vi` for its WIDTH (2567, 2251, then 2041 px).
- **The main builder's slice had its 12 types and 8 typedefs** in 11.8 kB. It read six entries out of `build-contract.json` with a script all
  the same, in parallel with other calls: 2 s, no turn of its own.

## 3. Why it was slower all the same

- **The session tests started late.** Their first generation began 5:23 after the start, against 3:34 in run 15: the agent designed three helper VIs and
  wrote one generator script (34 kB) first. That is model time, 5.4 of its 7.6 min, and no tool caused it. It is one run each.
- **The main builder's three drives hold LabVIEW, and everybody waits.** From 14:02:29 to 14:03:22 the session builder's seven runs, the first
  generation of the session tests (4 VIs, 54 s), one of the panel tests (47 s) and a runner (51 s) stood behind them. Run 15 had the same
  minute (10:13:20 to 10:14:20). A scenario keeps LabVIEW to itself since run 13, on purpose: a read that came late was a false failure. Drive 2
  waits more than 10 s for the inactivity timeout, inside that hold.

## 4. Next

- A scenario's own long `wait` (the inactivity timeout) needs no exclusive LabVIEW: let the calls waiting go first during a wait of some
  seconds, and take LabVIEW back before the next step. Not done, not measured.
