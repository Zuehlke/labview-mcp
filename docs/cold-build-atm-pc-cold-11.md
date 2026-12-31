# Cold build: ATM Producer/Consumer, run 11 (2026-12-30) - six agents done in 6:00, the seventh in 8:25, 10:06

The same exam, contract and seven agents as run 10 (`docs/cold-build-atm-pc-cold-10.md`), built in `C:\Temp\ATM_30_12_2026_PC_5`
with the two changes that run had led to: a too wide TEST VI is told to move whole cases to another test VI, and a batch of
runs leaves what it waited out of its time estimate. LabVIEW 2026 32-bit, not restarted (`ifNeeded` found nothing).

## 1. Result

| item | run 8 | run 9 | run 10 | run 11 |
|---|---|---|---|---|
| time to the last check | 16:19 | 8:54 | 10:14 | **10:06** (21:09:36 to 21:19:42) |
| to the first agent | 1:06 | 0:04 | 0:12 | 0:16 |
| seven agents | 13:12 | 6:51 | 8:43 | **8:25** |
| library, tests, exec state, drives | 2:01 | 1:59 | 1:19 | 1:25 |
| Caraya assertions in the closing suite | 571 | 433 | 547 | 616, and 24 left out (see 3) |
| failures | 0 | 0 | 0 | 0 |
| tokens: output / cache read / cache write | 210 k / 24.0 M / 0.99 M | 207 k / 17.5 M / 1.15 M | 213 k / 20.3 M / 0.97 M | 202 k / 17.5 M / 1.06 M |
| requests | 137 | 110 | 120 | 114 |

22 of 22 executable, 21 panes match, drives 11/11 and 3/3, main's own drives 28/28, 5/5 and 1/1, no dialog. One run each: 8 s
between runs 10 and 11 is no difference.

Agents, first to last message: panel 1:54, accounts 4:19, account tests 5:26, session tests 5:28, session 5:56, main 6:00,
panel tests **8:11**.

## 2. The two changes

| change | run 10 | run 11 |
|---|---|---|
| generations that came out over the budget | 10 | 5 (panel tests 3, account tests 1, accounts 1) |
| `Test Accounts Errors.vi` | six too wide, then 1807 px | one (2639 px), then 2107 px, inside the 10 % allowance |
| account tests, whole agent | 8:41 | 5:26 |
| batches stopped early because of waiting | 2 | 0 |

The agent of the account tests put the repeated call into a helper VI rather than moving cases; the panel agent moved cases,
at its fourth generation (2507, 2420, 2224, then two VIs of about 1870 px).

## 3. What made it slow

**A focus test, 2:25 after everybody else.** Six agents were done at 21:15:52. The panel tests had run at 21:14:08 with three
failures, all `Key Focus`: one a wrong expectation, two read FALSE. The agent then wrote five probe VIs and one that closes the
test's panel, because an open panel blocked the regeneration, and was green at 21:18:06. It now opens the panel after Caraya's
`Define Test`, not beside it; it moved rows in the same step, so that proved nothing: measured afterwards, both
orders pass, and a panel of another VI in front gives this symptom (`docs/labview-unit-testing.md`, "A test of the key focus").
Which window it was is not known; no other agent drove a panel at 21:14:08 (main's first drive began at 21:14:38). The same test had failed twice in a copy of run 9.
Without it the build would have ended after about 7:40 - an estimate: the end of the other six plus the closing phase.

**A test VI the agent added is not in the closing suite.** `Test Update Panel Focus.vi`, made by moving cases as the note now
asks, is not in the contract's `writes`, so `lvai_finish_build` listed it in the project, named it in `notInSuite` and did not
run it. Its 24 assertions were green in the agent's own runner.

Smaller: two session VIs generated again for diagram comments over 45 characters (30 s); one run of the panel suite right after
its regeneration ended with error 1 in Caraya's `Send Test Event` and no report, the repeat was green.

## 4. Next

Done the same evening, measured in run 12 (`docs/cold-build-atm-pc-cold-12.md`):

- A tested skeleton of a focus test, `scripts/aixml-skeletons/caraya-focus-test.xml`, so that no agent works it out again.
- `lvai_finish_build` also runs every `Test *.vi` in the test folders that no `writes` names, and answers them in
  `addedToSuite` (`notInSuite` is gone).

Open, as in run 10:

- the generator stops before writing a test VI whose estimated width is far over.
