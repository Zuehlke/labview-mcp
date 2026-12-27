# Cold build: ATM with an interface, classes and all four access scopes, run 47 (2026-12-26)

Built in `C:\Temp\ATM_26_12_2026_Kalt_2` with the state of f7508616, Opus 5.6 and LabVIEW 2026 32-bit. ONE run. "Cold" is limited:
the orchestrating session had read run 46's report (its design table included) and reused its text copy of the spec; no contract, note,
prompt or code of an earlier build was opened. The supplied VI is the exam's own template. The agents were told to use no other build.

## 1. Design

| owner | members and scope |
|---|---|
| interface `Account Store` | `Find Account`, `Update Balance` |
| `File Store` | creator and overrides public; `Read Accounts`, `Write Accounts` PRIVATE |
| `Memory Store` (under `Tests\`) | test double of the same interface, for the action and session suites |
| `ATM Action` (also the item "None") | `Set Label`, `Get Label`, `On Selected`, `On Amount` |
| `Balance Inquiry`, `Return Card`, `Deposit`, `Withdraw` | only the overrides they need; `Withdraw:Pay Out` PROTECTED |
| `Fast Cash`, child of `Withdraw` | `On Selected`, calling the parent's `Pay Out` with 50 |
| `ATM Session` | `Create Session`, `Handle Command` public; `Read State` COMMUNITY (friends: the four session test VIs); 7 PRIVATE |
| `ATM Helpers.lvlib` (10 VIs, three folders) | 9 public, `Set Controls Enabled` PRIVATE |

The main VI has ONE loop with one event structure; every frame builds a command, `Handle Command` answers the next screen, and the
event timeout is a field of that screen. A new menu item is one class and one line in `Build Main Menu`.

## 2. Result

After library, scopes and friends: exec state 64 of 64, `mode=verify` 42 match, Caraya 182 + 117 + 102 + 60 = 461 assertions with 0
failures, audit 0 errors. The nine typedefs had no description (9 warnings); it was added, the audit not repeated.

Panel drive: 39 expectations in one session (repeated after the scopes were set), 5 for the 10 s timeout (none in idle, restarted by
typing), 2 for the close box, 4 for a missing `Accounts.txt` ("Out of service", error 7, controls disabled, card released). All passed.
A screenshot of the running panel was looked at.

A caller outside is refused in LabVIEW's words for the private, the community and the PROTECTED member; the same probe of a public
member is executable. Protected was not exercised in run 46.

The project opens and becomes active; closing it changed only the order of the entries.

**Not checked**: real mouse clicks on the menu buttons, a suite that has to fail, a decimal-comma locale, the files in a freshly
started LabVIEW, the diagrams by eye, whether the 14 point font arrived (it is set by a Property Node at start; the saved panel
keeps the template's 20). `Parse Accounts` reads a balance that is no number as 0 without an error; a later booking would write that 0
back. The session drive nets to zero; that bookings reach the file is shown by the suites and by the balance it reads back.

**One error of the contract**, found in the session builder's report: "None" pressed at an amount prompt left the prompt on the screen
and moved the state to the menu, so the typed amount was ignored. Corrected in `Select Action` during the build, asserted by the
session suite and by the drive.

## 3. Time

Request 12:48:20, folder 12:48:53, last suite 13:04:28, scope probes and project check until 13:06:11.

| phase | run 46 | run 47 |
|---|---|---|
| inputs, contract, typedefs, classes, stubs, prompts, agents spawned | about 3:05 | about 5:50 |
| builders, test agents, graft and drive | about 8:20 | about 8:10 |
| library, folders, scopes, friends, final checks | about 3:50 | about 1:35, and 1:45 for the extra probes |
| **total from the folder** | **15:19** | **15:35** to the last suite, **17:18** with the probes |

43 contract VIs instead of 38. The first phase lost about a minute to finding 1. Library, folders, scopes, friends and descriptions
were 23 calls in 31 s, all of them that have a file route on that route.

| agent | duration |
|---|---|
| store | 4:17 |
| tests-store | 4:52 |
| tests-units | 5:02 |
| actions | 5:20 |
| helpers | 5:28 |
| tests-actions | 5:38 |
| session | 5:53, and 1:19 for the correction |
| main | 6:49 |
| tests-session | 7:55 |

## 4. The fixes of run 46, in use

All nine typedefs (one nested) and the class with three typedef fields took the file route. `mode=verify` accepted the test VIs named in
`writes`. The slice's escaped `ctl` paths work; one test agent read the JSON spelling `\\5C` as a double escape and wrote the plain path.

## 5. Findings

1. **`mode=plan` passes a type the composer cannot read.** The contract wrote arrays as `string[]`; `plan` answered `ok`, and
   `lvai_create_typedef` and the stubs refused it as `unreadable type 'string[].Left Menu'` (the literal is `array{string}`).
   Cost about a minute. `plan` could read every literal with the composer's grammar.
2. **A caller generated while its callee is being rewritten comes back broken** ("Dependency is broken"), in four agents (session,
   main, tests-actions, tests-session), 25 to 90 s each. Once the answer had `errors: []`, once its note blamed a later step.
   `callees` holds callers back only when it is asked. The first broken version of five action VIs caused most of it.
3. **`expectJson` calls an array of clusters failed when a cluster is written as a list**, although inputs take that form (reported
   by the helpers agent, not reproduced).
4. **`lvai_running_vi` `steps`: `start` on a VI that ends within about 300 ms counts as a failed step** and the rest is skipped
   (same source, not reproduced).
5. **Caraya's variant compare fails on equal values in two more places**: an empty cluster array, and an array of `Screen.ctl`
   against the same plain clusters. The agents compared text instead. Run 46 had seen the first; the cause is still open.
6. **No tool sets a control's font** in the file.

## 6. What became of them (same day)

| finding | now |
|---|---|
| 1 | `plan` reads every type literal: `unreadableType`, with the literal to write. No false alarm over the 134 contracts of earlier builds |
| 2 | the read waits for a callee another call is writing, 25 s at most; what stays broken only through a callee says so (`docs/build-contract.md` 9e) |
| 3 | reproduced and fixed: a cluster may be expected as a list, in element order. "Not on the panel" for a control off the connector pane did not happen again: such a control was set and read |
| 4 | reproduced and fixed: `endedAlready`, a success unless a later step must drive the VI |
| 5 | the cause is in Caraya: its element loop answers FALSE for zero elements when the types differ. The way round is in `docs/labview-unit-testing.md` and the Caraya agent |
| 6 | `lvai_set_control_fonts`, in the file (`docs/control-fonts.md`) |
