# Cold build: ATM Producer/Consumer with classes and a user event, run 35 (2026-12-23)

This repeats run 34 (`docs/cold-build-atm-pc-oo-34.md`) in `C:\Temp\ATM_23_12_2026_PC_OO`: same contract, spec notes,
prompts, drive scenarios, model (Opus 5.6) and LabVIEW process (not restarted: nothing of an earlier build in memory).
What differed: server build b4c3fc91 (faster layout search and wire router, same output). ONE run.

## 1. Result

Stubs 17/17, the 17 contract VIs match, exec state 33/33, Caraya 25 + 16 tests with 0 failures after the library, audit
clean over 37 files, the main VI's panel image identical to run 34's (md5). Drive 24 of 24 and 4 of 4 at the first
attempt, a short one after the library 3 of 3. Nothing unsaved, no dialog open.

- **Four VIs outside the contract**, all called by the main VI: `Start ATM Session`, `Send Button Command`,
  `Publish Display`, `Close ATM`. Private in the library: `Set Controls Disabled.vi`, `Get Pressed Button Row.vi`.
- The session agent found and fixed a fault of its own: "Inf" was accepted as a deposit amount.
- Not covered: no negative control, a successful typed withdrawal is not in the Caraya tests, a missing or malformed
  account file is not tested on the session level. The wires were not checked from the heap as in run 34; two diagrams
  were looked at.

## 2. Time

Folder created 10:58:59, delivered 11:07:42.

| phase | run 34 | run 35 |
|---|---|---|
| orientation, folder, inputs | 0:32 | 0:02 (orientation was done before the clock started) |
| classes, contract check, stubs, six agents spawned | 1:08 | 1:28 |
| builders, test agents, graft and drive | 5:17 | 5:45 |
| project list, library, folders | 0:52 | 0:59 |
| final checks | 0:40 | 0:29 |
| **total** | **8:29** | **8:43** |
| **from the folder being ready** | **7:57** | **8:41** |

About 44 s slower on the same work. What is known of it:

- `session` reported last (11:05:44; `main` 11:05:10). Its first generate failed on `Get Display.vi` with
  `Errno 22 Invalid argument` while writing the file, then `staleInMemory`; the second attempt was clean. About 40 s. That
  LabVIEW had the file loaded for another agent at that moment is inferred, not measured.
- `lvai_create_library` took 48.2 s against 18.7 s. Cause not found.

## 3. Tokens

| | run 34 | run 35 |
|---|---|---|
| agents: requests | 75 | 86 |
| agents: cache write / read | 0.75 / 9.2 M | 0.85 / 11.2 M |
| agents: output | 107 k | 119 k |
| agents: weighted (input 1, read 0.1, write 1.25, output 5) | 2.39 M | 2.77 M |
| orchestrator, weighted | 0.99 M | 0.72 M (counted to 11:06:44, not to the end) |
| **both** | **3.38 M** | **3.49 M** |

## 4. Found in the tools, not repaired

- `lvai_create_library` named `Publish Display.vi` and `Start ATM Session.vi` in `callersLeftBroken`, although both were
  items of the same call, were saved and are execState 1. The other three named are scratch files and really are broken.
- The first Caraya run of the store tests gave no report (Error 1 at Generate User Event in Caraya's `Send Test Event.vi`);
  the second was green with no VI changed.
