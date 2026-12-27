# Cold build: ATM with interfaces, classes and all four access scopes, run 45 (2026-12-26)

Built in `C:\Temp\ATM_26_12_2026_OO` with the build of fc0c1f2f, Opus 5.6 and LabVIEW 2026 32-bit. ONE run. "Cold" is limited:
the orchestrating session had read run 44's contract, notes and prompts and reused their wording for messages, amounts and
file rules. The class design and all code are new, and the agents were not given another build's folder.

## 1. Design

| owner | members and scope |
|---|---|
| interface `Account Store` | `Find Account`, `Change Balance` |
| `CSV Account Store` | the two overrides and `Set Accounts File` public, `Read Accounts` and `Write Accounts` COMMUNITY, `Parse Record` PRIVATE |
| interface `Menu Action` | `Execute` |
| `Transaction` (implements it), children `Deposit` and `Withdrawal` | `Execute`, `Set Amount` public, `Describe` PROTECTED and overridden by both children |
| `Balance Inquiry`, `Return Card` | `Execute` |
| `ATM Session` | `Process Command` public, `Get State` COMMUNITY, four state methods PRIVATE |
| `ATM.lvlib` (13 VIs, three folders) | 7 public, 5 COMMUNITY, `Update Controls` PRIVATE |
| `Memory Account Store` (tests) | test double of `Account Store` |

Friends: `ATM.lvlib` names `ATM Session.lvclass`, `ATM Unit Tests.lvlib` and `ATM Action Tests.lvlib`; `ATM Session` names
`ATM Session Tests.lvlib`; `CSV Account Store` names `ATM Unit Tests.lvlib`.

## 2. Result

Exec state 76 of 76 through the project; Caraya 273 + 68 + 303 = 644 assertions, 0 failures, run again AFTER libraries, scopes
and friends; audit 0 errors (warnings: 9 typedefs without a description). Panel drive in the final state 20 of 20: a whole
session, the close box, the 10 s timeout; the file held 525.5 as expected and was reset.

The scopes were proven by callers that must fail. Four VIs outside every friend were broken, each with LabVIEW's own text:
community in a library, community in a class, private, protected.

- **Not checked**: the error dialog of the delivered main VI for a missing `Accounts.txt` (only on a copy without the dialog),
  real mouse clicks on the menu buttons, a Caraya suite that has to fail, the files in a freshly started LabVIEW.
- **Open in the application**: a balance that is no number reads as 0 without an error, and the next booking on any account
  writes that 0 to the file. The spec notes made only the field count an error.

## 3. Time

Request 10:01:51, folder 10:03:43, delivered and checked 10:18:19. As in the earlier runs the clock starts at the folder; from
the request it is 16:28.

| phase | run 43 | run 44 | run 45 |
|---|---|---|---|
| inputs, contract, typedefs, classes, stubs, prompts, agents spawned | 3:21 | 3:20 | 3:43 |
| builders, test agents, graft and drive | 10:23 | 6:51 | 7:19 |
| libraries, folders, scopes, friends, final checks, drive | 1:59 | 2:21 | 3:34 |
| **total** | **15:43** | **12:32** | **14:36** |

33 contract VIs instead of 17, eight agents instead of six: two minutes more than run 44, over half of them in the closing phase
(four libraries, seven scope and folder calls, the negative controls, three suites run again).

| agent | from spawn to report |
|---|---|
| helpers | 2:27 |
| tests-actions | 4:03 |
| actions | 4:46 |
| tests-units | 5:06 |
| store | 5:20 |
| session | 5:59 |
| tests-session | 6:35 |
| main | 7:32 |

Seven of the eight classes were written in the file in 0.5 to 1.8 s each. `ATM Session` took 12.1 s through LabVIEW (section 5).

## 4. Tokens

| | run 44 | run 45 |
|---|---|---|
| agents: requests | 82 | 109 |
| agents: cache write / read | 0.95 / 12.3 M | 1.18 / 16.9 M |
| agents: output | 153 k | 203 k |
| agents: weighted | 3.19 M | 4.17 M |
| orchestrator, weighted | 1.19 M | 2.04 M |
| **both** | **4.38 M** | **6.21 M** |

The orchestrator's window runs from the request to the last check, with a context summary in the middle of it.

## 5. Findings (1 to 4 fixed the same day, §6)

1. **No tool writes a friends list.** `lvai_set_member_scope scope=community` works, but without friends it locks out everyone
   outside the owner. The list was written by a script in the form of `lvlib-lvclass-structure.md` §1a, project closed. Measured
   on a separate probe: with community and no list both callers broken, with the list the friend executable and the stranger
   still broken.
2. **A class with a typedef field that holds another typedef goes to LabVIEW** (`nestedTypedef`; before that `fieldType`, "an
   array field is not written in the file"). The composer binds such typedefs on a VI's panel already.
3. **Two test agents chose the same names** (`Test Deposit.vi`, `Test Withdrawal.vi`), so one test library was impossible and three
   were made. The contract check sees no test VI names.
4. **No tool sets a `.ctl`'s description** (`lvai_set_vi_descriptions` takes `.vi` only), and the audit warns about it.
5. `Event Data Node ...: no registration carries the user event 'Session Ended' (it has user event)`: the composer refused one VI
   of the main builder by name; repaired in one round.
6. `lvai_set_wire_labels` found no room for two of four labels on the main diagram.

All eight agents read the skeletons first.

## 6. Fixed on 2026-12-26

1. `lvai_set_member_scope` writes the friends list (`friends`, `removeFriends`), `lvclass-creation.md` §10l. The measurement
   also found that a community dynamic-dispatch method is broken by LabVIEW, now refused, and that callers of a
   dynamic-dispatch method were not found.
2. A class whose typedef fields hold typedefs or arrays is written in the file, `lvclass-creation.md` §11: 3.5 s against 12 s.
3. The contract takes the test VI names (`writes`) and refuses one used twice, `build-contract.md` §3.
4. `lvai_set_vi_descriptions` takes a `.ctl` (file route only).
5. The application: `Parse Record.vi` refuses a line whose balance is empty or no number (5002), so nothing is written back.
   Four cases were added first and failed (14 of 287 assertions), then 287 + 68 + 303 = 658, 0 failures.

Points 5 and 6 of §5 are as they were.
