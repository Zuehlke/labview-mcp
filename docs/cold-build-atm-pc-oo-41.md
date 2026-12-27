# Cold build: ATM Producer/Consumer with classes and a user event, run 41 (2026-12-25)

Built in `C:\Temp\ATM_25_12_2026_Kalt_2` with the fixes of run 40 (c5b54e6b), Opus 5.6 and LabVIEW 2026 32-bit. Contract,
notes, prompts, scenarios and all code were written anew, but by the SAME SESSION that had built run 40 and knew its
design: colder than run 39, not as cold as a new session. ONE run.

## 1. Result

Exec state 35/35, Caraya 28 (store) + 22 (session) tests with 0 failures before and after the library, audit without errors
(warnings: 8 typedefs without a description). Drive 29 of 29 and 3 of 3, 13 of 13 after the library. The close box was
driven after the clock stopped: goodbye text, card released, ended by itself. No project was opened during the build.

`mode=verify` says 11 match and 3 differ. The three are correct in the files (§4, 1).

- **One coercion dot is left**, at `Handle Command.vi`, terminal `ATM Message` (§4, 2).
- **Array constants in the session tests are not bound** to their typedefs (§4, 3).
- **Not checked**: the error dialog, real key-by-key typing, a negative control; the message font (the main builder reads bold and
  about 15 pt from the file where the task says 14 pt; the supplied panel was not changed).

## 2. Time

Folder created 10:29:45, delivered 10:42:15.

| phase | run 40 | run 41 |
|---|---|---|
| inputs, contract, classes, stubs, prompts, six agents spawned | 4:08 | 3:02 |
| builders, test agents, graft and drive | 9:48 | 8:09 |
| project list, library, folders | 0:42 | 0:24 |
| final checks | 1:38 | 0:55 |
| **total** | **16:16** | **12:30** |

- **Not all of it is speed**: run 41 has 35 VIs and 50 tests, run 40 had 54 and 199. The final checks above all are
  shorter for that reason.
- **The main builder decides the length again**: 8.0 min against 9.9. It drew its scaffold once and ran no test nobody
  asked for. The others needed 1.7 to 6.4 min.
- **Two waits in it are tool problems**: `mode=callees` ran 54 s and could not answer `ready` (§4, 1), and the refused
  graft cost about a minute, 10:38:12 to 10:39:10 (§4, 2). How much of the 54 s was a real wait was not separated.

## 3. Tokens

| | run 40 | run 41 |
|---|---|---|
| agents: requests | 93 | 94 |
| agents: cache write / read | 1.02 / 14.8 M | 0.94 / 14.6 M |
| agents: output | 155 k | 136 k |
| agents: weighted (input 1, read 0.1, write 1.25, output 5) | 3.53 M | 3.32 M |
| orchestrator, weighted | 1.00 M | 1.09 M |
| **both** | **4.54 M** | **4.41 M** |

## 4. Tool problems found, fixed the same day (2026-12-25)

The build above ran WITHOUT these fixes; it has not been repeated with them. Each was checked on a copy of
this build's own files.

1. **`lvai_check_build_contract` does not see a typedef bound on an ARRAY's element.** `verify` and `callees` answer
   `'Actions' is not bound to a typedef` for `Get Menu`, `Read Accounts` and `Write Accounts`, whose files carry the link.
   `ready` therefore never comes, and two agents waited until the orchestrator had read the files and released them. *The reader writes `ctl=` for arrays now: `verify` matches all 15 VIs, `callees`
   answers `ready` at once.*
2. **The graft's file route refuses a constant whose typedef holds another typedef**: `typedefNotBound constant|ATM Message|it
   holds a typedef of its own`. The builder moved the queue and the message into helper VIs, whose panes cannot name the
   queue's element typedef; hence the coercion dot. *The composer binds nested typedefs in the file; the scaffold with the constant put back
   grafts by file. A pane's queue terminal still cannot name its element's typedef.*
3. **`ctl=` on an ARRAY constant is refused.** Three agents worked around it. *Bound in the file, `docs/typedef-constants.md` §3e.*
4. **`ctl=` with an unescaped path** answers `names no .ctl file` and does not say that the path needs `\5C` (a raw colon is fine). *It names the
   corrected attribute now.*
5. **`labview-class-generator` has no `lvai_set_wire_labels`** in its roster. *Granted, with a paragraph on when to use it.*
6. **`forBuilder` answers `noSuchBuilder` for a test agent**, because the contract lists no test VIs. The agents asked for the
   slices of the builders they test. *The contract names them in `testAgents`; `docs/build-contract.md` §2.*

The four problems of run 40 did not come back: the class agents generated in batches, no enum lost its item names in a
`Select`, no callee was read half written, and the accounts file was written with CR LF at once.
