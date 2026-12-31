# Cold build: ATM Producer/Consumer, run 18 (2026-12-31) - no failure, 9:05

The same exam, contract and seven agents as run 17 (`docs/cold-build-atm-pc-cold-17.md`), built in `C:\Temp\ATM_31_12_2026_PC_1` with
server `5768c8ef`: brief calls go into a scenario's waits, every VI may be 3 % over the size budget. LabVIEW 2026 32-bit, not restarted
(`ifNeeded` found nothing). The start waited until the server had read the examples into its cache: 1013 of 1013, none failed (three before).

## 1. Result

| item | run 14 | run 15 | run 16 | run 17 | run 18 |
|---|---|---|---|---|---|
| time to the last check | 8:54 | 8:12 | 9:10 | **8:10** | 9:05 (17:57:33 to 18:06:38) |
| to the first agent | 0:14 | 0:15 | 0:16 | 0:16 | 0:21 |
| seven agents | 7:23 | **6:40** | 7:48 | 6:48 | 7:31 |
| library, tests, exec state, drives | 1:17 | 1:17 | 1:06 | 1:06 | 1:13 |
| Caraya assertions in the closing suite | 571 | 471 | 358 | 606 | 553 |
| failures | 0 | 0 | 0 | 0 | 0 |
| tokens: output / cache read / cache write | 176 k / 19.3 M / 0.89 M | 183 k / 17.8 M / 0.90 M | 211 k / 17.5 M / 0.95 M | 188 k / 18.0 M / 0.91 M | 215 k / 17.6 M / 1.07 M |
| requests | 112 | 104 | 108 | 113 | 113 |

22 of 22 executable, 21 panes match, drives 11/11 and 3/3, no dialog, audit 0 errors and 11 warnings (typedefs without a
description), `Accounts.txt` restored byte for byte.

Agents, first to last message: panel 2:09, accounts 3:24, tests-accounts 5:07, tests-panel 5:17, main 6:56, session 6:57, tests-session **7:19**.

## 2. Waiting for LabVIEW went down, thinking went up

Time an agent spent in tools (overlapping calls counted once), and when it first generated, from the start of the build:

| agent | in tools, run 17 | run 18 | first generation, run 17 | run 18 |
|---|---|---|---|---|
| tests-session (last to finish here) | 150 s | 135 s | 4:04 | **5:20** |
| session | 202 s | 169 s | 3:48 | 4:22 |
| accounts | 196 s | 54 s | 2:59 | 2:48 |
| tests-panel | 102 s | 72 s | 3:23 | 4:33 |
| tests-accounts | 63 s | 69 s | 2:37 | 4:03 |
| main (its waits for callees included) | 243 s | 256 s | 2:15 | 2:21 |

- **The 55 s are the agents' writing.** Four builders, three of them for tests, began to generate 34 to 86 s later than in run 17, before LabVIEW
  had anything to do with them, and they wrote more (output 215 k tokens against 188 k). One run each: a spread of a minute between two runs
  of the same tools was measured before (runs 16 and 17).
- **The longest path was the session tests**, with one repair round of about 45 s: `Flatten To JSON` refuses a cluster that holds an enum
  (LabVIEW: "Flatten To JSON type is invalid"). `docs/aixml-reference.md` says so now.

## 3. What the two changes did

- **Brief calls in a scenario's wait: it works, and it is not enough.** The second drive (waits of 6, 6 and 5 s) let 26 brief calls in
  (`letIn` 16, 8 and 2); the scenario's expectations held. The longest wait of a run fell from 61 s to 32 s, the session builder's ten
  runs from 399 s to 258 s in sum. What still waited is a RUN (never let in, on purpose) and what arrives during the first drive, whose waits are all below 1 s:
  the runner of the session tests took 61 s (57 s in run 17) and its test VIs 53 s.
- **The 3 % were not needed.** No VI came out between 1920 and 1977 px. `Read Accounts.vi` was 1891 px at the first attempt, so nothing was generated
  again for its width, but that is the agent's layout and no proof of the rule.

## 4. Seen beside it

- `Test References Invalid.vi`, a HELPER of the panel tests, was taken into the closing suite because of its name (`addedToSuite`). It asserts
  nothing: 19 test VIs, 18 suites, 553 assertions, the sum of the three agents' own runs. Harmless here; a helper that needs its inputs would not be.
