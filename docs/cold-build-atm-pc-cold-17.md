# Cold build: ATM Producer/Consumer, run 17 (2026-12-31) - no failure, 8:10

The same exam, contract and seven agents as run 16 (`docs/cold-build-atm-pc-cold-16.md`), built in `C:\Temp\ATM_30_12_2026_PC_11`. The server
differs from run 16's only in the reader's and composer's Shared Variable links (issue #340), which the ATM does not use: the run measures
the spread between two runs of the same tools. LabVIEW 2026 32-bit, not restarted (`ifNeeded` found nothing). The start waited until
the server had read the examples into its cache.

## 1. Result

| item | run 14 | run 15 | run 16 | run 17 |
|---|---|---|---|---|
| time to the last check | 8:54 | 8:12 | 9:10 | **8:10** (15:49:39 to 15:57:49) |
| to the first agent | 0:14 | 0:15 | 0:16 | 0:16 |
| seven agents | 7:23 | **6:40** | 7:48 | 6:48 |
| library, tests, exec state, drives | 1:17 | 1:17 | 1:06 | 1:06 |
| Caraya assertions in the closing suite | 571 | 471 | 358 | 606 |
| failures | 0 | 0 | 0 | 0 |
| tokens: output / cache read / cache write | 176 k / 19.3 M / 0.89 M | 183 k / 17.8 M / 0.90 M | 211 k / 17.5 M / 0.95 M | 188 k / 18.0 M / 0.91 M |
| requests | 112 | 104 | 108 | 113 |

22 of 22 executable, 21 panes match, drives 11/11 and 3/3, no dialog, audit 0 errors and 11 warnings (typedefs without a
description), `Accounts.txt` restored byte for byte.

Agents, first to last message: panel 2:05, tests-accounts 3:32, tests-panel 4:51, main 6:18, accounts 6:24, tests-session 6:36, session **6:38**.

## 2. What it says

- **A minute between two runs is the agents' own.** The session tests began to generate 4:04 after the start (3:34 in run 15, 5:23 in
  run 16). The closing took 1:06 both times.
- **The main builder's drives held everybody up again**, the third run in a row: from 15:55:06 to 15:55:58 five runs of the session builder waited
  41 to 61 s, the runner of the session tests 57 s and the last session test 50 s. Both agents were the last to finish.
- **Two pixels cost two generations.** `Read Accounts.vi` was 2475 px wide, then 1922, 1922 and 1921 against 1920, and the agent went on
  until 1834: about two minutes, with the runs repeated each time. A test VI may be 10 % over, any other VI not one pixel.
  It was not on the longest path here (accounts ended 0:17 before the last agent).

## 3. Done after the run (2026-12-31), not measured in an ATM build yet

- Brief calls go into a scenario's own long `wait` (`docs/running-vi.md`, "What goes into a scenario's wait").
- Every VI may be 3 % over the size budget, a test VI 10 % as before (`docs/diagram-size.md`).

## 4. Found beside the run, fixed the same day

- Three examples of the Digital Filter Design add-on (`dfdt`, Adaptive Filters, fixed point) could not be exported: `aixml2vi.py`
  `fixed_text`, `OverflowError: integer division result too large for a float`. The cause was no huge number: their type is `<+/-, 16, -2>`,
  a NEGATIVE integer word length, which the bundle's XML holds unsigned as 4294967294. Read and written as -2 now.
- The reader's link memory left its temporary file behind: 89 files `reader-link-skips.json.*.tmp`, 208 MB. Behind it was worse: readers side by
  side emptied the memory itself (`docs/aixml-backends.md`, "That memory is APPENDED to").
- 145 `.tmp` in `cache\aixml`: a store onto an entry somebody read at that moment is refused, and its intermediate file stayed. It goes with the
  refusal now (`AixmlExportStore.Save`).
