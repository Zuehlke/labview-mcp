# Cold build: ATM Producer/Consumer, run 12 (2026-12-30) - the focus test no longer last, 9:06

The same exam, contract and seven agents as run 11 (`docs/cold-build-atm-pc-cold-11.md`), built in `C:\Temp\ATM_30_12_2026_PC_6`
with the two changes that run had led to: the focus-test skeleton with its pointer in the Caraya agent, and a closing suite that
takes in test VIs an agent added. LabVIEW 2026 32-bit, not restarted (`ifNeeded` found nothing).

## 1. Result

| item | run 9 | run 10 | run 11 | run 12 |
|---|---|---|---|---|
| time to the last check | 8:54 | 10:14 | 10:06 | **9:06** (22:49:08 to 22:58:14) |
| to the first agent | 0:04 | 0:12 | 0:16 | 0:13 |
| seven agents | 6:51 | 8:43 | 8:25 | **7:27** |
| library, tests, exec state, drives | 1:59 | 1:19 | 1:25 | 1:26 |
| Caraya assertions in the closing suite | 433 | 547 | 616 | 499 |
| failures | 0 | 0 | 0 | 0 |
| tokens: output / cache read / cache write | 207 k / 17.5 M / 1.15 M | 213 k / 20.3 M / 0.97 M | 202 k / 17.5 M / 1.06 M | 196 k / 20.1 M / 0.92 M |
| requests | 110 | 120 | 114 | 113 |

22 of 22 executable, 21 panes match, drives 11/11 and 3/3, no dialog, audit 0 errors and 11 warnings (typedefs without a
description), `Accounts.txt` restored byte for byte. One run each: runs 9 to 11 already differed by up to 1:20, so the
minute alone proves little; only the agents' own times below say something about the changes.

Agents, first to last message: panel 2:01, account tests 3:40, accounts 4:38, session tests 6:17, panel tests **6:20**
(run 11: 8:11), session 6:53, main **7:27** (run 11: 6:00).

## 2. The two changes

**The focus test: green in its first run.** The agent read `caraya-focus-test.xml`, activated its panel in every row and put
`PANEL NOT IN FRONT` into the label. No probe VI, no search. Its one repeated generation (31 s) was for a width of 2262 px and
a terminal on the wrong pane edge.

**`addedToSuite` was not exercised**: no agent added a `Test *.vi` this time. The three helpers in the panel test folder are not named
`Test ...` and were rightly not run as tests. The unit tests cover the case; a build has not yet.

## 3. What was slow

**The main builder's drive failed twice while the VI was right.** `lvai_running_vi` runs a scenario step by step, and between two
steps a call of another agent may take LabVIEW. A press of `Enter` waited 13.2 s in the first drive and 21.9 s in the second
(`queuedMs`); the ATM ends a session after 10 s without input, so 14 and 3 expectations failed. The third drive was green, 28 of 28.
From the first drive (22:54:20) to the third one's answer took 1:46; one drive alone is about 0:30. `queuedMs` did its work: the agent saw the cause at once
and did not touch the VI. The build itself would have gained about 0:30 at most, because the session builder ended at 22:56:18.

Smaller: the main builder waited about 1:50 for its callees; three VIs came out over the budget and were generated again (2262 px,
2002 px, and one 1544 px high; five in run 11); a round of session runs was wasted because `inputSetsJson` does not carry a
value over from the set before.

The main builder feared that a missing `Accounts.txt` ends in a modal error dialog. It does not: the second closing drive read
"Out of service", 3 of 3.

## 4. Next

- DONE the same evening, in a build since run 13 (`docs/cold-build-atm-pc-cold-13.md`): a `steps` scenario keeps LabVIEW from its first step to its last, 30 s at a stretch.
  This run's failure was reproduced with the older server (19 and 16 of 28) and is gone with the new one (28 of 28, twice);
  the calls beside it come about 13 s later. `docs/running-vi.md`, "A scenario keeps LabVIEW to itself".
- `lvai_run_vi_and_read_values` says in the answer which controls a set left at their defaults.
- As in run 10: the generator stops before writing a test VI whose estimated width is far over.
