# Cold build: ATM Producer/Consumer, run 9 (2026-12-30) - no dialog, 8:54

The same exam as runs 7 and 8 (`docs/cold-build-atm-pc-cold-8.md`), built in `C:\Temp\ATM_30_12_2026_PC_3` on commit
`543f0d89`: the three savings of run 7 and the fix of run 8's dialog (no time change under a loaded VI). LabVIEW 2026
32-bit, the same seven agents and the same contract.

## 1. Result

| item | run 7 | run 8 | run 9 |
|---|---|---|---|
| time to the last check | 14:04 | 16:19 | **8:54** (18:40:41 to 18:49:35) |
| from the first agent to the last check | 9:41 | 15:13 | **8:50** |
| Caraya | 470 assertions, 18 test VIs | 571 assertions, 20 test VIs | 433 assertions, 18 test VIs |
| failures | 0 | 0 | 0 |
| contract | 21 match | 21 match | 21 match |
| exec state after the library | main VI and 21 subVIs | main VI and 21 subVIs | main VI and 21 subVIs |
| drives after the library | 11/11 and 3/3 | 11/11 and 3/3 | 11/11 and 3/3 |
| main diagram | 1398 x 456 px | about 1418 x 495 px | 1615 x 563 px |
| tokens: output / cache read / cache write | 211 k / 22.0 M / 1.09 M | 210 k / 24.0 M / 0.99 M | 207 k / 17.5 M / 1.15 M |
| requests | 128 | 137 | 110 |

Audit: 0 errors; 11 warnings, the typedefs without a description, given one after the last check, as in run 8.

**COMPARE THE SECOND ROW, NOT THE FIRST.** The contract was not written in run 9: run 8's script was taken with the folder
name changed, so 4 s passed to the first agent (1:06 in run 8, 4:23 in run 7). Every VI, typedef and test was made anew,
and no agent read an earlier ATM folder (checked in their transcripts). LabVIEW was not restarted: `restart: "ifNeeded"`
found nothing of an earlier build in memory. One run each, so no spread is known; the test agents also decide for
themselves how many assertions they write (433 to 571).

## 2. Where the time went

| phase | run 7 | run 8 | run 9 |
|---|---|---|---|
| to the first agent | 4:23 | 1:06 | 0:04 (contract taken over) |
| seven agents | 7:22 | 13:12 | 6:51 |
| library, tests, exec state, drives | 2:19 | 2:01 | 1:59 |

Agents, first to last message: panel 2:14, accounts 3:56, account tests 4:57, session tests 5:54, session 6:09, panel
tests 6:13, main 6:50. Run 8's estimate without its dialog was 10:25 with 1:06 of preparation, so 9:19 from the first agent;
run 9 took 8:50.

The one runner over all tests was generated while main made its last drive, so it cost the end phase nothing.

## 3. The dialog

It did not appear: a watch over LabVIEW's windows for the whole build saw none, and none stood at the end.

**That does not prove the fix.** What raised it in run 8 - a builder writing a callee again while main runs - did not occur:
the session agent generated its ten VIs once. The one VI that was written again while LabVIEW held it (`Test Update
Panel.vi`, twice) was refused with `staleInMemory`, nothing written, as intended.

## 4. What still costs time

| what | cost | idea |
|---|---|---|
| main waited for the ten session VIs, 18:42:55 to 18:44:32 | up to 1:37, on the longest path | give the session VIs to two builders, or generate first what main reaches |
| main's inactivity drive failed and was repeated | 0:28 | a `read` took 6.4 s while other agents used LabVIEW, so a 10 s time-out had run out before the value was read. A drive that measures time belongs after the other agents, or the read should answer when it was really taken |
| the session agent ran five VIs while main's drive held them | five calls, all `viBusy`, about a minute for that agent | wait in the server for the running caller, as `mode=callees` does |
| test VIs over the width budget again: 2535, 2557 and 2725 px, and `Read Accounts.vi` 2005 px | one more generation for each of four agents | the check before generating should name the width, not only the chain |

None of the four was changed or measured with a change.

## 5. Left open, reported by the agents

- `Parse Amount.vi` rounds an exact half to the even number (12.345 gives 12.34), `Format Amount.vi` and `Change
  Balance.vi` away from zero. The contract does not say which.
- Balance Inquiry shows 0 if the account disappears from the file during a session (as in run 8).
- The main VI's error chain ends in `Simple Error Handler.vi`, a modal dialog on an error (as in run 8).
- Not checked: a decimal-comma region, a negative control, a read-only accounts file, the 100 ms response.
