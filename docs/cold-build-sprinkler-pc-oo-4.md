# Cold build: Sprinkler Controller, Producer/Consumer with classes and a user event, run 4 (2026-12-23)

The CLD sample exam 100927G-01 in `C:\Temp\Sprinkler_23_12_2026`, server 72172f4b, Opus 5.6. Runs 1 and 2 are in
`docs/cold-build-sprinkler-pc-oo-1.md`; run 3 (2026-12-19) has only its `TIMING.md`. The contract and the design notes are
those of run 3, so this is NOT a cold design; all code was built new. ONE run.

Changed against run 3: typedefs and classes by the class agent, prompts as files, the main builder grafts by itself
(`mode=callees`), and three documentation points of the exam that the notes had left out: tip strips and descriptions on the
panel, visible labels on constants, wire labels.

## 1. Result

Stubs 11/11, contract VIs match (controller 4, ui 7), exec state 22/22, Caraya 63 tests with 0 failures before and after the
library, drive 20 of 20 and 10 of 10 at the first attempt, 5 of 5 after the library. The main VI's panel image is identical
to the template's (md5). `Sprinkler configuration.txt` unchanged. Audit: one error, automatic error handling ON in the
SUPPLIED `SprinklerTemplate.vi`, which is left as it came; `Sprinkler.vi` has none.

- **The suite's first run after the library gave no report**: Error 1 at `Generate User Event` in Caraya's
  `Send Test Event.vi`. The next three runs were green. The known case of `docs/labview-unit-testing.md`, here after the
  library step re-saved two test VIs. `lvai_run_caraya_tests` answers `ok: false` and does not repeat the run.
- **Tip strips had no tool** (since 2026-12-24 `lvai_set_vi_descriptions` `controls` writes them). The ui builder wrote a helper (`Scratch\ui\Set Control Help.vi`: `Tip Strip` and
  `Description` through VI Server, saved in place) and proved it on a copy; the orchestrator ran it after the graft (120 ms).
  All nine controls read back after the library step.
- **Two VIs outside the contract**: `Start Sprinkler`, `Shut Down Sprinkler` (private, called by the main VI only).
- **A typedef enum and a typedef array as class fields still go through LabVIEW** in `lvai_create_class`
  (`fileRouteSkipped: typeMismatch`): 6.6 of 13.3 s for that class.
- **Wire label `Sprinkler Controller` not written** (`noRoom`); `Command Queue` and `Display Event` are.

Not checked: a missing configuration file in the running application (the error dialog would block the drive), malformed
lines in it, an incoming error in the methods by unit test (the builder's harness covered one).

## 2. Time

Folder created 14:59:34, accepted 15:07:09.

| phase | run 3 | run 4 |
|---|---|---|
| folder, typedefs, classes, stubs, agents spawned | 0:34 | 1:07 |
| builders, tests, graft, (run 4: tip strips,) drive | 8:04 | 4:47 |
| project list, library, folders, checks | 1:39 | 1:18 |
| suite repeated after the Caraya error | - | 0:23 |
| **total** | **10:17** | **7:35** |

Before the clock, 1:47 went into reading the exam text and the old inputs and writing the prompts. In run 3 the controller
builder needed 6:45; here it needed 3:20, and all four agents reported within 38 s of each other, so no builder alone is the critical path.
Which change caused what was not isolated.

## 3. Tokens

| | run 4 |
|---|---|
| agents: requests | 55 |
| agents: cache write / read | 0.69 / 7.2 M |
| agents: output | 93 k |
| agents: weighted (input 1, read 0.1, write 1.25, output 5) | 2.05 M |
| orchestrator, weighted | 0.59 M |
| **both** | **2.64 M** |
