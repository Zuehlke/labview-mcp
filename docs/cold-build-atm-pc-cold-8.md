# Cold build: ATM Producer/Consumer, run 8 (2026-12-30) - the three savings, and a dialog that cost more

The same exam as run 7 (`docs/cold-build-atm-pc-cold-7.md`), built in `C:\Temp\ATM_30_12_2026_PC_2` with the three savings
of run 7 section 3 in place: agents start with the stubs, constants no longer decide a diagram's width, one runner at
the end. Branch `feat/cold-build-savings-and-roundtrip`, LabVIEW 2026 32-bit, the same seven agents.

## 1. Result

| item | run 7 | run 8 |
|---|---|---|
| time to the last check | 14:04 | **16:19** (16:37:17 to 16:53:36) |
| Caraya | 470 assertions, 18 test VIs, 0 failures | 571 assertions, 20 test VIs, 0 failures |
| contract | 21 match | 21 match |
| exec state after the library | main VI and 21 subVIs | main VI and 21 subVIs |
| drives after the library | 11/11 and 3/3 | 11/11 and 3/3 |
| main diagram | 1398 x 456 px | about 1418 x 495 px |
| tokens: output / cache read / cache write | 211 k / 22.0 M / 1.09 M | 210 k / 24.0 M / 0.99 M |
| requests | 128 | 137 |

Audit: 0 errors; 11 warnings, the typedefs without a description. They were given one after the last check, outside the time.

**The runs are not equal.** LabVIEW was restarted before run 8 and not before run 7. Run 7's time holds 1:43 of reading
(documents, spec, template) before the contract was begun; in run 8 that was done before the clock, and the orchestrator
knew run 7's contract. From the first line of the contract run 7 took 12:21. One run each, so no spread is known.

## 2. Where the time went

| phase | run 7 | run 8 |
|---|---|---|
| to the first agent | 4:23 (2:40 without the reading) | 1:06 |
| seven agents | 7:22 | 13:12 |
| library, tests, exec state, drives | 2:19 | 2:01 |

Agents, first to last message: panel 2:04, accounts 4:01, account tests 4:01, panel tests 4:27, session 10:06, session
tests 10:45, main 13:11 (with its pause).

- **Agents earlier.** Stubs and 11 typedefs took 10.9 s in one call, beside the first agent; the other six started
  13 to 24 s after it.
- **Widths.** Not gone: `Test Accounts Errors` came out 2785 px wide and was generated again (1974 px). The session tests
  were split into ten VIs, two of them not in the contract's `writes`.
- **One runner.** 34.0 s for all 20 test VIs, 3.4 s of it from the first suite to the last. Run 7 spent 25.0 s on its one
  runner and 38.4 s on three.
- **Contract.** `notes` written as an array was refused (`badContract`; it is a string): about 5 s.

## 3. The dialog

LabVIEW stood with "The VI Parse Amount.vi has changed on disk since last saved or loaded", Revert / Cancel. It stopped
three agents:

| time | what |
|---|---|
| 16:41:46 | main asks `mode=callees`; it answers `ready` at 16:41:55, and main grafts |
| 16:42:53 | session finds a rounding error in `Parse Amount.vi`, one of those callees, and generates it again (from 16:42:55) |
| 16:42:55 | main calls its first drive; the server starts it at 16:43:03 |
| 16:42:57, 16:43:05 | `Parse Amount.vi` is composed, and its folder changes for the last time (a rename) |
| 16:43:18 | the write time the file carries, 21 s after 16:42:57: moved by the server, not a write |
| 16:46:30 | main gives up and reports `BLOCKED` |
| 16:47:05 | the orchestrator has answered the dialog (Revert, then Discard) |
| 16:48:51 | main goes on |

At most 3:47 of dialog, and 1:46 more until main went on. The main VI ended the agents' phase, and it lost 5:56 from its first
drive to its resumption.

**Without it: about 10:25, an estimate.** Main needed 2:44 after it was resumed, the session tests 2:08 after the dialog.
Put directly behind 16:42:55 and 16:43:30, both end at about 16:45:40; with the 2:01 of the end phase that is 10:25.
Taking off only the 3:47 gives 12:32. Neither was measured.

**Two gaps:**

1. `mode=callees` `ready` says the callees are real, not that their builder has finished with them. A builder that tests its
   VI after that and corrects it writes under the caller's run.
2. The check at the write (`docs/labview-state.md` section 9) covered the write, but the server also moved the file's TIME
   afterwards, at the end of any tool call and without asking whether LabVIEW held the VI. A moved time alone makes LabVIEW
   refuse the VI's front panel (error 1013, the error this run ended with). Fixed the same day: the time is final before the
   file is in place. That this raised the dialog follows from the times above; the dialog itself was not reproduced.
   Still open: a write that goes through because the memory could not be read is not named in the answer.

Afterwards the VI stayed in memory: two more generates were refused `staleInMemory`, and its panel was not tidied (error 1013).

## 4. What could be saved next (estimates)

| change | saves about |
|---|---|
| no write under a running caller: `ready` only once the callee's builder has verified it (the moved time of section 3 is fixed) | 4 to 6 minutes when it happens |
| the server names an open LabVIEW dialog in `stillRunning`, so nobody has to look for it | up to 3 minutes when it happens |
| the main builder waited 1:34 in `mode=callees` | part of it, if the session VIs are ordered by what main calls |

## 5. Left open, reported by the agents

- Balance Inquiry shows 0 if the account disappears from the file during a session.
- The main VI's error chain ends in `Simple Error Handler.vi`, a modal dialog on an error; the contract does not ask for it.
- In one inactivity run the state still read "running" about 11.8 s after the last input.
- Formula Node terminals cover the first characters in `Read Accounts.vi` and `Change Balance.vi`.
- Not checked: a decimal-comma region, a negative control, the 100 ms response.
