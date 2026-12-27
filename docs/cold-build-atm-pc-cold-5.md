# Cold build: ATM Producer/Consumer, run 5 (2026-12-26) - with the second memory check, no dialog

The CLD ATM exam (100928D-01) as a classic Producer/Consumer without classes, built in
`C:\Temp\ATM_26_12_2026_PC_2` from the exam template, with the server that checks LabVIEW's memory
again in the step that writes a VI (`docs/labview-state.md` §9). Seven agents: account, ui, session,
main, and three test agents. LabVIEW 2026 32-bit, the
instance that ran the build before it, not restarted (`restart: "ifNeeded"` found no need).

## 1. Result

| item | result |
|---|---|
| contract | 17 called VIs and the main VI; `mode=plan` 0 errors; `mode=verify` 17 match after the library |
| exec state | 44 of 44 executable after the library (main VI, 20 subVIs, 23 test VIs) |
| library | `SubVIs\ATM.lvlib`: 19 public, 1 private, folders Account / Session / UI, all in the file |
| Caraya | 784 assertions in 16 test VIs, 0 failures; run again after the library |
| drive of the delivered VI, after the library | session 28/28, inactivity with typing at 7 s 3/3 |
| no `Accounts.txt` | error 7 with the call chain and the path in the error dialog, then the VI ends by itself |
| main diagram | about 1500 x 530, no coercion dots on subVI calls |
| audit | 0 errors; 9 warnings (a `.ctl` with no description), descriptions written afterwards |
| `Accounts.txt` | booked by the sessions, then restored byte for byte |

About 18 minutes from the request to the last check. Agents: ui tests 4:23, account 4:57, account
tests 5:01, session tests 5:13, session 5:16, ui 6:11, main 10:44.

Not checked: a read-only `Accounts.txt`, malformed lines, an error in the producer loop, real mouse
clicks on the cluster buttons, a decimal-comma region, the 100 ms response and the CPU load. The
suites had no negative control.

## 2. "has changed on disk" did not come up

No agent's log holds the dialog, `staleInMemory`, `viInMemory` or error 1013. That does not show that
the second check prevented it: nothing was refused, so no write met a loaded VI in this build. The
evidence for the check itself is the reproduction in `docs/labview-state.md` §9.

## 3. Findings

- **A typedef of a queue whose element is a typedef raised a TypeError in the composer** when placed
  with `ctl=`. The agent kept the queue off every pane. Reproduced and fixed the same day: `_bind_inside`
  took the refnum for a cluster (`docs/typedef-constants.md` §3e).
- The first run of a Caraya runner directly after its test VIs were saved wrote no report (error 1 at
  `Generate User Event`); the second run passed. Seen once.
- The main agent added three subVIs the contract did not name (Set Up Session, Stop Producer,
  Clean Up Session) to stay within the diagram budget. `mode=verify` does not mention them; they were
  found by listing the folder.
- The producer sends one `Quit` after its loop, so the consumer cannot wait for ever when the producer
  ends first.
