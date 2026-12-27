# Cold build: ATM Producer/Consumer, run 4 (2026-12-26) - a rewritten VI under a loaded caller, and a key focus that needs the window

The CLD ATM exam (100928D-01) as a classic Producer/Consumer without classes, built in
`C:\Temp\ATM_26_12_2026_PC` from the exam template. Seven agents: account, ui, session, main, and
three test agents. LabVIEW 2026 32-bit, not restarted (`restart: "ifNeeded"` found no need).

## 1. Result

| item | result |
|---|---|
| contract | 17 called VIs and the main VI; `mode=plan` 0 errors; 17 of 17 stubs; `mode=verify` 17 match at the end |
| exec state | 36 of 36 executable after the library (main VI, 17 subVIs, 18 test VIs) |
| library | `SubVIs\ATM.lvlib`: 16 public, 1 private, folders Account / Session / UI, all in the file |
| Caraya | 832 assertions in 15 test VIs, 0 failures; run again after the library and the rounding change |
| drive of the delivered VI | session 40 of 41 (the one is §3), inactivity 9/9, close box 5/5 |
| main diagram | 1359 x 468, no coercion dots |
| audit | 0 errors, 1 warning (`source-only-default` on the `.lvproj`) |
| `Accounts.txt` | booked to 500.00 by the session, then restored byte for byte |

About 18 minutes from the request to the last check. Agents: ui tests 3:37, account 5:36, ui 5:58,
session 5:58, account tests 6:07, main 7:02, session tests 7:11.

Not checked: a missing or read-only `Accounts.txt` through the main VI, real mouse clicks on the
cluster buttons, key-by-key typing, a decimal-comma region, the 100 ms response and the CPU load.

## 2. A dialog: "The VI Update Panel.vi has changed on disk"

The user sent a screenshot of LabVIEW's Revert/Cancel dialog. The ui agent had regenerated
`Update Panel.vi` for cosmetics (`lvai_generate_vis`, started 14:15:22) while the main agent drove the
main VI, which holds it. The call was not refused with `staleInMemory`; its later steps reported
`viInMemory` and error 1013. **Revert** was pressed (it replaces the copy in memory and writes nothing
to disk) and LabVIEW answered again.

Cause, reproduced the same day: the memory check ran before the VI was composed, the main VI was started
while it was, and the file was then replaced under the loaded subVI. The server now checks again in the
same step as the write (`docs/labview-state.md` §9). (The file's time, 14:15:44, was first read here as
the time of the write; most likely it is that time moved on by `StaleLoads`, §6 there.)

Consequence for a build: once a builder has reported its VI and a caller is being driven, that VI
is not rewritten. Cosmetics go before the report or to the orchestrator after the drives. The two VIs
whose rounding was corrected were refused with `staleInMemory` three times during the drives and
written without trouble after all agents had finished.

## 3. `Key Focus` reads FALSE while another program is in front

The specification wants the cursor in `User Input` after the card is inserted. The drive read
`User Input@Key Focus` FALSE there, and TRUE later in the same session. The diagram was right: the
control is enabled first, then `KeyFocus` is written, on one error chain.

| panel | runs | `Key Focus` after the card |
|---|---|---|
| another program in front (logged every 20 ms) | 5 | FALSE each time, also 1.5 s later |
| panel fronted first by a `press` on the still disabled `Enter` | 3 | TRUE each time |

`start` and `signal` do not bring the panel to the front; `press` on a latched boolean does. So a
scenario that expects `@Key Focus` puts a `press` before the step that sets it. A press on a disabled
button fronts the panel and does nothing else.

## 4. Smaller findings

- `lvai_add_to_library scope=private` counts a throwaway caller in `Scratch\` as an outside caller
  and refuses (`hasCallers`). Right, but the scratch callers have to go first.
- Half cents: `Round To Nearest` rounds 12.345 to 12.34 (half to even). `Parse Amount.vi` and
  `Change Balance.vi` now round half up: 12.345 gives 12.35, 0.005 gives 0.01. 1.005 still gives 1.00,
  because the nearest double lies below 1.005.
