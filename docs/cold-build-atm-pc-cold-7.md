# Cold build: ATM Producer/Consumer, run 7 (2026-12-30) - where 14 minutes go

The CLD ATM exam (100928D-01) as a Producer/Consumer without classes, built in
`C:\Temp\ATM_30_12_2026_PC` from the empty exam template, server `eca22744`, LabVIEW 2026 32-bit, not
restarted. Seven agents: accounts, session, panel, main and three test agents. The spec text was
copied from run 6, so reading the PDF is not in the time.

## 1. Result

| item | result |
|---|---|
| time | 10:02:06 to 10:16:10: 14:04 to the last check (run 6: about 16 minutes) |
| contract | 21 subVIs and the main VI; `mode=verify` 21 match after the library |
| exec state | main VI and 21 subVIs executable after the library; the 18 test VIs were run instead |
| Caraya | 470 assertions in 18 test VIs, 0 failures, after the library |
| drives of the delivered VI, after the library | a session 11/11; no `Accounts.txt` 3/3 (error 7 shown, session ended). Before the library, by the main agent: 28/28 and inactivity 5/5 |
| main diagram | 1398 x 456 px |
| audit | 56 files, 0 errors, 0 warnings |
| tokens | 211 k output, 22.0 M cache read, 1.09 M cache write, 128 requests |

Agents: panel 2:08, accounts 4:31, account tests 4:52, session tests 5:19, panel tests 6:49, main 7:08,
session 7:17.

Not checked: the exact 10 s, the 100 ms response, a second card in one run, a decimal-comma region, a
negative control. `Key Focus` of `User Input` read FALSE after the first card and TRUE after Deposit; run 6
section 2 explains the FALSE by the panel not being in front, which was not checked again here.

## 2. Where the time went

| phase | from - to | length |
|---|---|---|
| contract, typedefs, stubs, prompts | 10:02:06 - 10:06:29 | 4:23 |
| seven agents | 10:06:29 - 10:13:51 | 7:22 |
| library, folders, suites, exec state, drives | 10:13:51 - 10:16:10 | 2:19 |

**A Caraya run is almost all start-up.** `elapsedMs` split by the time stamp of the first suite:

| runner | test VIs | elapsed | before the first test | first to last suite |
|---|---|---|---|---|
| Accounts (5 passing runs) | 5 | 7.2 to 10.9 s | 6.9 to 10.3 s | 0.2 to 0.6 s |
| Session (2) | 8 | 16.1, 16.5 s | 15.0, 14.7 s | 1.0, 1.8 s |
| Panel (4) | 5 | 7.3 to 11.0 s | 6.9 to 10.5 s | 0.2 to 0.7 s |
| all in one runner (1) | 18 | 25.0 s | 23.7 s | 1.2 s |

It grows with the number of test VIs, about 1.3 s each. What LabVIEW or Caraya does in it was not
measured. One runner for all took 25.0 s against 38.4 s for the three, one run each.

**The session builder** held up the main VI: it called `mode=callees` before writing anything and waited 40 s
for VIs it did not need yet, and the main VI could graft only when the session VIs were real. Its own runs then took
3 minutes: 33 input sets were refused `viBusy` because a test suite held the VIs, then 11 more.

**Test diagrams came out too wide** in all three test agents and were generated again (23 + 19 s, 29 s, 52 s). Array
constants of clusters are drawn with every element shown, and long strings on one line.

**The orchestrator** wrote typedefs in three rounds because of the nesting, and started no agent before the stubs were
there. No agent generated anything in its first 80 s. It also took a finished program for the template first (about 25 s).

## 3. What could be saved (estimates, nothing here is built or measured)

| change | saves about |
|---|---|
| start the agents as soon as the contract is valid: prompts from the contract, typedefs and stubs in one call meanwhile | 60 to 85 s |
| builders do not wait for callees before generating; test width estimated by `lvai_check_aixml` before generating | 50 s together: main, session and panel tests end within 22 s of each other, so one alone saves little |
| one runner for all test VIs at the end | 30 s |

Together about 11.5 minutes. The start-up of a Caraya run is worth a measurement of its own: it is paid at least twice a suite.

## 4. Findings

- **A passing suite answered `ok: false` in one run and passed in the next** with nothing changed: the runner's `error out`
  was code 1, `Generate User Event in Caraya.lvlib:Basic Test Manager.lvclass:Send Test Event.vi`, and no report was
  written. Seen in 2 of 6 checked runs of the Accounts runner within 85 s (one through `lvai_run_vi_and_read_values`), never during the build.
  Two `Caraya Unit Test Framework` windows were open afterwards. Cause not found. `lvai_run_caraya_tests`
  did not take the old report for a pass (`reportFresh: false`).
- `Create Session.vi` has a namesake in the installation (`installationNamesake`); the warning stood among 21
  `ownerCreatedLater` warnings.
- `lvai_audit_files` took 53 s at the end and found nothing. It ran beside the suites and cost no wall time.
- `lvai_set_wire_labels` without `labelsJson` answered all 95 wires of the main VI, 26 k characters.
