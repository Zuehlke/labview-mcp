# Cold build: ATM Producer/Consumer with classes and a user event, run 33 (2026-12-22)

This repeats run 32 (`docs/cold-build-atm-pc-oo-32.md`) in `C:\Temp\ATM_22_12_2026_PC_OO_8`: same contract, spec notes,
prompts, drive scenarios, model (Opus 5.6) and LabVIEW process (not restarted: no project open, nothing of an earlier
build in memory). What differed: server build 4d588603 with the assertion column (`AssertColumn`, `docs/diagram-layout.md`)
and the wire repairs of 69b223b7, and a restarted client. ONE run.

## 1. Result

Stubs 17/17, the 17 contract VIs match (verified by the builders), exec state 31/31, Caraya 112 + 54 tests with 0
failures before and after the library, audit clean over 35 files, the main VI's panel image identical to run 32's (md5).
Drive 24 of 24 and 4 of 4 at the first attempt, a short one after the library 3 of 3. Nothing unsaved, no dialog open.

- **Three VIs outside the contract**: `Start ATM Session.vi`, `Send Button Command.vi`, `Publish Display.vi`; none was run
  on its own. `main` asked for them to be private: wrong, the main VI calls them from outside the library. Private are only
  `Get Pressed Button Row.vi` and `Set Controls Disabled.vi`.
- `tests-session` finished before `session` and reported its suite NOT RUN; the orchestrator ran it.
- `callersLeftBroken` again named an item of the same call (`Start ATM Session.vi`), which read execState 1.
- No negative control was run. Not run: a store file that cannot be written, through the whole program.

## 2. Time

Request 21:36:46, delivered 21:45:14.

| phase | run 30 | run 31 | run 32 | run 33 |
|---|---|---|---|---|
| orientation, folder, inputs | 0:44 | 0:43 | 0:35 | 0:32 |
| two classes, contract check | 1:08 | 0:54 | 0:57 | 0:55 |
| stubs, six agents spawned | 0:34 | 0:12 | 0:14 | 0:13 |
| builders, test agents, graft and drive | 5:21 | 5:11 | 4:58 | 5:13 |
| project list, library, folders | 0:49 | 0:55 | 0:43 | 0:54 |
| final checks | 0:41 | 0:34 | 0:52 | 0:41 |
| **request to delivered** | **9:17** | **8:29** | **8:19** | **8:28** |

`main` reported last (21:42:42) and stood on the critical path, as in run 32.

## 3. Tokens

| | run 30 | run 31 | run 32 | run 33 |
|---|---|---|---|---|
| agents: requests | 87 | 80 | 77 | 77 |
| agents: cache write / read | 0.81 / 11.0 M | 0.78 / 9.9 M | 0.76 / 9.5 M | 0.78 / 9.6 M |
| agents: output | 114 k | 107 k | 107 k | 108 k |
| agents: weighted (input 1, read 0.1, write 1.25, output 5) | 2.69 M | 2.50 M | 2.44 M | 2.47 M |
| orchestrator, weighted | 1.07 M | 1.04 M | 1.02 M | 0.93 M |
| **both** | **3.76 M** | **3.54 M** | **3.45 M** | **3.40 M** |

## 4. The layout

All 31 diagrams were checked from the heap; six top-level images were looked at. The assertions inside the loops of the
four test VIs looked at stand one under another. Found, and repaired after the build (`docs/diagram-layout.md` 8z):

- **`Find Account.vi`: two wires run behind the For Loop** (the trimmed account number and the record array), with no
  tunnel. Not the router's fault: the layout never reached the file, and `laidOut: true` was answered all the same.
- **`Test Read Accounts.vi`: the two assertions beside the loop are 60 px apart sideways**; the column rule did not hold on
  the top-level diagram there: the step that moves code up to a loop moved each by itself.
- `Test Session Login.vi`: the label "- message" and its Concatenate Strings stayed far up and left of their assertion:
  another node stood in their place.

Not repaired:

- Parallel wires 4 px apart remain, most in the test VIs, where the wires come down between the labels and the assertions.
