# Cold build: ATM Producer/Consumer with classes and a user event, run 34 (2026-12-22)

This repeats run 33 (`docs/cold-build-atm-pc-oo-33.md`) in `C:\Temp\ATM_22_12_2026_PC_OO_9`: same contract, spec notes,
prompts, drive scenarios, model (Opus 5.6) and LabVIEW process (not restarted: nothing of an earlier build in memory).
What differed: server build 28095647 with the three layout repairs of run 33 (`docs/diagram-layout.md` 8z), and a
restarted client. ONE run.

## 1. Result

Stubs 17/17, the 17 contract VIs match (verified by the builders; the supplied main VI is only checked for existence),
exec state 31/31, Caraya 54 + 17 tests with 0 failures after the library, audit clean over 35 files, the main VI's panel
image identical to run 33's (md5). Drive 24 of 24 and 4 of 4 at the first attempt, a short one after the library 3 of 3.
Nothing unsaved, no dialog open.

- **Two VIs outside the contract**: `Publish Display.vi` and `Close ATM.vi`, both called by the main VI; neither was run on
  its own. Private in the library is only `Set Controls Disabled.vi`: this main VI calls `Get Pressed Button Row.vi` itself.
- Fewer assertions than run 33 (54 + 17 against 112 + 54): the session tests assert twice per case (27 cases), and three
  of the four store test VIs assert one result cluster per case (14 cases). The agents chose this; the prompts are the same.
- Three scratch harnesses are broken since the library (`callersLeftBroken`), as expected: the project does not list them.
- No negative control was run. Not covered: a missing or malformed account file, an incoming error on a session or store
  method, an amount of 0. A balance that is no number reads as 0 with no error; the contract does not say what is right.

## 2. Time

Request 22:33:48, delivered 22:42:17.

| phase | run 31 | run 32 | run 33 | run 34 |
|---|---|---|---|---|
| orientation, folder, inputs | 0:43 | 0:35 | 0:32 | 0:32 |
| two classes, contract check | 0:54 | 0:57 | 0:55 | 0:57 |
| stubs, six agents spawned | 0:12 | 0:14 | 0:13 | 0:11 |
| builders, test agents, graft and drive | 5:11 | 4:58 | 5:13 | 5:17 |
| project list, library, folders | 0:55 | 0:43 | 0:54 | 0:52 |
| final checks | 0:34 | 0:52 | 0:41 | 0:40 |
| **request to delivered** | **8:29** | **8:19** | **8:28** | **8:29** |

`main` reported last (22:39:48), about 1:27 after the last of the others, and stood on the critical path again.

## 3. Tokens

| | run 31 | run 32 | run 33 | run 34 |
|---|---|---|---|---|
| agents: requests | 80 | 77 | 77 | 75 |
| agents: cache write / read | 0.78 / 9.9 M | 0.76 / 9.5 M | 0.78 / 9.6 M | 0.75 / 9.2 M |
| agents: output | 107 k | 107 k | 108 k | 107 k |
| agents: weighted (input 1, read 0.1, write 1.25, output 5) | 2.50 M | 2.44 M | 2.47 M | 2.39 M |
| orchestrator, weighted | 1.04 M | 1.02 M | 0.93 M | 0.99 M |
| **both** | **3.54 M** | **3.45 M** | **3.40 M** | **3.38 M** |

## 4. The layout

All 31 diagrams were checked from the heap (no wire behind a node or structure); seven top-level images were looked at.

- **The layout is in the file** for the 30 VIs with a plan of this build to compare; the grafted main VI has none under its
  name and was judged by its image. `Find Account.vi` has its tunnels and no wire behind the loop.
- The three assertions of `Test Store Write Accounts.vi`, on the top-level diagram, stand one under another, their labels
  beside them.
- Comparing files with the plans in `%TEMP%\LabVIEWMCP\layout` must be limited to the build's own time: with plans of the
  hour before, two VIs read as "layout lost" against the plans of same-named VIs of an earlier build.

Not repaired:

- Parallel wires 4 px apart (one pair 1 px) remain in eight VIs, seven of them test VIs or runners.
