# Cold build: ATM Producer/Consumer with classes and a user event, run 44 (2026-12-25)

Built in `C:\Temp\ATM_25_12_2026_Kalt_5` with 4e1c24c8, Opus 5.6 and LabVIEW 2026 32-bit. Contract, notes, prompts and all
code were written anew, but by the SAME SESSION that had built runs 40 to 43 and knew their reports. ONE run.

## 1. Result

`mode=verify` 16 match and 0 differ, exec state 20/20 for the program's VIs (the 39 test VIs were proven by running, not
read), Caraya 110 assertions (store and helpers) and 148 (session) with 0 failures after the library, audit without errors
(9 warnings: 8 typedefs without a description, the project file without the source-only default). Drive through the project 26
of 26 in two scenarios, after 34 of 34 by the main builder. The accounts file holds the expected balance.

After the clock stopped: a missing `Accounts.txt` gives one error dialog (error 7, call chain, path), then the goodbye text and
the VI ends. The close box keeps the panel open, shows the goodbye text and ends the VI.

- **Not checked**: real mouse clicks on the menu buttons (the clusters are signalled whole), typing key by key, a negative
  control, error 5002 while the application runs.
- Two builders added VIs the contract did not have: `Withdraw Amount.vi` (one withdrawal for Withdraw and Fast Cash; the
  prompt asked for one step and the contract had no place for it) and three SubVIs of the main builder that keep its diagram
  at about 1240 x 500 px.

## 2. Time

Folder created 21:49:37, delivered 22:02:09.

| phase | run 41 | run 42 | run 43 | run 44 |
|---|---|---|---|---|
| inputs, contract, classes, stubs, prompts, six agents spawned | 3:02 | 4:08 | 3:21 | 3:20 |
| builders, test agents, graft and drive | 8:09 | 8:45 | 10:23 | 6:51 |
| project list, library, folders, final checks, drive | 1:19 | 1:48 | 1:59 | 2:21 |
| **total** | **12:30** | **14:41** | **15:43** | **12:32** |

The store builder, which had set the length of run 43, had its first VI on disk 2:03 after its start
(6:34 then) and made no search beyond the skeletons and one folder of `vi.lib`. Nobody waited more than 36 s in
`mode=callees`. The main builder set the length this time.

## 3. Tokens

| | run 41 | run 42 | run 43 | run 44 |
|---|---|---|---|---|
| agents: requests | 94 | 93 | 108 | 82 |
| agents: cache write / read | 0.94 / 14.6 M | 0.98 / 14.6 M | 1.07 / 17.8 M | 0.95 / 12.3 M |
| agents: output | 136 k | 149 k | 143 k | 153 k |
| agents: weighted (input 1, read 0.1, write 1.25, output 5) | 3.32 M | 3.43 M | 3.82 M | 3.19 M |
| orchestrator, weighted | 1.09 M | 1.07 M | 1.13 M | 1.19 M |
| **both** | **4.41 M** | **4.50 M** | **4.95 M** | **4.38 M** |

## 4. The fixes of run 43

1. `mode=callees`: four calls, four times `ready` at the first answer, and no caller met a broken VI. The store builder
   rewrote two of its VIs while others waited; they were released after the last write. Whether `generating` or `broken`
   was the reason of a wait does not show in the answers.
2. Lookups: all six agents read the skeletons first. The main builder and the session's test agent still searched the
   repository (section 5).
3. `lvai_set_class_description` twice and `lvai_set_vi_descriptions` once, while other agents worked: `ok`. Whether they met
   a passing hold or another agent's files is not known.

## 5. New findings, 1 to 4 fixed the same day (section 6)

1. **Two events in one frame are described nowhere.** The main builder wanted one frame for `Left Buttons` and `Right
   Buttons`, and the type of an event registration refnum on a SubVI's pane. No skeleton and no line of
   `aixml-reference.md` shows the selector, so it searched `docs`, `scripts`, `experiments`, `tests` and the export cache (8.7
   and 25 s) and read the composer's source. A plugin user has neither `experiments` nor `tests`.
2. **The session's test agent read `TestTools.cs`** to learn how `lvai_generate_test` writes a case. A skeleton of a Caraya
   test VI would answer it; `aixml-skeletons` has none.
3. **Two constants of one typedef are refused for their label.** `N constants with ctl= share the label 'Message Type'`
   refused all five VIs of the session builder at once. A state machine names the same enum in every case, so every author
   runs into it. The reason given is that a constant is found by its label; since the composer binds a typedef in the file, that
   may only hold for LabVIEW's route - not checked.
4. **The close box is tested wrongly every second run** (runs 40, 42 and 44): `WM_CLOSE` closes a panel past the
   `Panel Close?` event, `SC_CLOSE` is what the box sends. `docs/running-vi.md` says so, and it was not read beforehand.
   An action of `lvai_running_vi` would end it.
5. The store builder wrote `ctl=` paths without `\5C` in a generator script; three VIs were refused by name and repaired in
   one round (12 s).

## 6. What was done about them (2026-12-25, after the run)

1. Skeletons `two-controls-one-frame.xml` (selector with two events, both latches read in the frame) and
   `user-event-cleanup.xml` (user event, registration and queue on a pane), and both spellings in `aixml-reference.md`.
   Run: Add 1, Add 10, Add 1 gave 12; the cleanup answered no error and the queue was gone afterwards (error 1).
2. Skeleton `caraya-test.xml` with `error-case.xml` as its subject: 4 of 4 tests in a real suite.
3. The refusal is gone where the composer binds. The guess was right: it binds each constant on its own element, only
   LabVIEW's Replace looks for the label. Three constants of one label ran with their three values. The READER had the
   same rule and named no `ctl=` for them, so an export, edit and generate would have lost the bindings in silence; fixed too.
   What the composer cannot bind (a library's typedef) and shares its label is named by the step `controlLook` with
   `ok` false, and Replace is not started; the VI is written with that constant unbound.
4. `lvai_running_vi` has `closeBox` (`docs/running-vi.md`).

Finding 5 was left as it is: the refusal names the constant and the right spelling. Whether agents use the new skeletons
shows only in the next cold build.
