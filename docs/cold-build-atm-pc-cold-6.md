# Cold build: ATM Producer/Consumer, run 6 (2026-12-27) - a queue typedef on the pane, Windows locked

The CLD ATM exam (100928D-01) as a classic Producer/Consumer without classes, built in
`C:\Temp\ATM_27_12_2026_PC` from the exam template, with the server that binds a queue typedef whose
element is a typedef (`docs/typedef-constants.md` §3e). Seven agents: account, panel, session, main,
and three test agents. LabVIEW 2026 32-bit, not restarted (`restart: "ifNeeded"` found no need).
The Windows session was LOCKED during the drives of the build; the drives with Enter were made in the
morning, unlocked (section 2).

## 1. Result

| item | result |
|---|---|
| contract | 18 subVIs and the main VI; `mode=plan` 0 errors at the first try; `mode=verify` 18 match after the library |
| exec state | 40 of 40 executable after the library (main VI, 18 subVIs, 21 test VIs) |
| library | `ATM.lvlib`: 18 VIs (1 private) and 10 typedefs, folders Accounts / Messaging / Panel / Session / Typedefs, all in the file |
| Caraya | 963 assertions in 18 test VIs, 0 failures; run again after the library |
| drive of the delivered VI, after the library | start state, card, a value change at 6 s keeping the session past 10 s, inactivity: 9/9; panel close three times, ended within about 0.4 s |
| a whole session with the latched Enter, on the delivered VI, unlocked | wrong and right number, None, deposit, withdraw, fast cash, insufficient funds, balance, return card: 20 of 21, `Accounts.txt` 529.5 as expected; the one miss is the drive's (section 2) |
| account number typed as key messages, then Enter | text and account name right |
| main diagram | 1142 x 491 px, one coercion dot (section 3) |
| audit | 0 errors; 10 warnings (a `.ctl` with no description), descriptions written afterwards |
| `Accounts.txt` | byte-identical to the fixture |

About 16 minutes from the request to the last check. Agents: panel tests 3:56, session 4:03, account
5:00, account tests 5:32, panel 7:36, session tests 7:41, main 8:33.

Not checked: real mouse clicks on the cluster buttons, no `Accounts.txt` in the main VI, a
decimal-comma region, the 100 ms response and the CPU load. The suites had no negative control.

## 2. A locked Windows session: `press` answers ok and presses nothing

`lvai_running_vi` presses a latched boolean with a key, which needs the panel in front. With the
session locked (`LogonUI.exe` running) the press answered `ok: true`, `pressedByKey: ["Enter"]`,
`panelInFront: false`, and the event frame did not run; seen by the main agent and again by the
orchestrator. `Key Focus` read back FALSE in the same state, also when written directly. Only the
`expect` after the press showed it. Fixed the same day: a press whose panel is not in front sends no key
and fails (`docs/running-vi.md`, "Latched booleans are pressed by key"). Unlocked, the same press answered `panelInFront: true` and Enter worked every time.

`Key Focus` of `User Input` reads FALSE while the panel window is not in front, also unlocked: the first
`press` of the card is a Value (Signaling) write and fronts nothing. With the panel fronted before the
card it read TRUE. So a scenario that expects a key focus needs the window in front first, and `start`
does not see to that.

## 3. Findings

- **The queue typedef of a typedef element went onto the panes** of Send Message and Close References
  with `ctl=`, no TypeError; the fix of the day before held in a build. `Obtain Queue` wired into that
  terminal leaves one coercion dot, and `lvai_coercion_dots` names no repair for it.
- An array constant of typedef enums is drawn with every element shown. Two test VIs came out 2330
  and 2350 px wide, a third design about 3570 px; tables with the enum as a number fit.
- The first panel close the main agent drove took 11 s while other agents used LabVIEW; three closes
  afterwards took about 0.4 s. Cause not found, seen once.
- The `stop` step of `lvai_running_vi` closes the panel, so a `read` after it returns the panel's
  defaults. Read the end state before the `stop`.
- The builders of the subVIs set no wire labels, although the exam asks for them. The orchestrator
  added ten in three VIs; both asked for in Handle Command were refused (`noRoom`).
