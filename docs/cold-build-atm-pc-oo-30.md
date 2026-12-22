# Cold build: ATM Producer/Consumer with classes and a user event, run 30 (2026-12-22)

This repeats run 29 (`docs/cold-build-atm-pc-oo-29.md`) in `C:\Temp\ATM_22_12_2026_PC_OO_5`: same contract, prompts,
drive scenarios, model (Opus 5.6) and LabVIEW process. What differed: server build 707521f8 (the new layout: terminal
names beside the terminals, no wire on another), a freshly started Claude client, and one gap closed in
`spec-notes.txt` (measure K of run 29: which commands set `Focus Input` and `Clear Input`). ONE run.

## 1. Result

Stubs 17/17, the 17 contract VIs match (verified by the builders), exec state 32/32, Caraya 57 + 48 tests with 0
failures before and after the library, audit clean over 36 files, panel image identical to the supplied VI (md5,
compared after the library). Drive 24 of 24 and 4 of 4 at the first attempt, a short one after the library 3 of 3.

- **Measure K worked**: no red test in the first run of `tests-session` (run 29: 4, from the gap now closed).
- **Four VIs outside the contract**, other ones again: `Open ATM.vi`, `Run ATM Command.vi`,
  `Send Button Command.vi`, `Report ATM Errors.vi`. None was run on its own, only through the main VI.
- `session` swapped the inputs of two Selects, saw it in its own run and generated four of its VIs a second time.
- `callersLeftBroken`: two harnesses in Scratch. No negative control was run.
- Not run: a store file that cannot be written, and an invalid amount in the Caraya suites (the session harness has it).

## 2. Time

Request 17:21:40 (the message; the clock file's T0 is 9 s later), delivered 17:30:57. Phases are from the transcript's
call times: two marks in `clock.txt` waited behind a LabVIEW call sent in the same message.

| phase | run 28 | run 29 | run 30 |
|---|---|---|---|
| orientation, folder, inputs | 0:18 | 0:30 | 0:44 |
| two classes, contract check | 0:44 | 0:39 | 1:08 |
| stubs, six agents spawned | 0:18 | 0:20 | 0:34 |
| builders, test agents and graft | 4:04 | 3:42 | 4:27 |
| drive | 0:52 | 0:52 | 0:54 |
| project list, library, folders | 0:51 | 0:48 | 0:49 |
| final checks | 0:20 | 0:20 | 0:41 |
| **request to delivered** | **7:27** | **7:11** | **9:17** |

- **2:06 slower than run 29**, spread over every phase but the drive and the library. The cause was not isolated.
- **main was last** (17:28:33), 32 s after `tests-store` (17:28:01) and `session` (17:27:58). It waited for nobody:
  `ready` came on the first call. Two stretches without a call, 52 and 57 s, are its thinking about the scaffold; it
  searched the docs for the user event's syntax once more (measure H of run 29).
- After the graft, main spent 17:27:59 to 17:28:33 on description, layout, wire labels, verify and renders.

## 3. Tokens

| | run 28 | run 29 | run 30 |
|---|---|---|---|
| first request read the prompt cache | 4 of 7 | 4 of 7 | 4 of 7 |
| agents: requests | 75 | 76 | 87 |
| agents: cache write / read | 0.73 / 9.0 M | 0.78 / 9.3 M | 0.81 / 11.0 M |
| agents: output | 106 k | 112 k | 114 k |
| agents: weighted (input 1, read 0.1, write 1.25, output 5) | 2.34 M | 2.46 M | 2.69 M |
| orchestrator, weighted | 1.09 M | 0.86 M | 1.07 M |
| **both** | **3.42 M** | **3.32 M** | **3.76 M** |

The orchestrator's context was summarised once, while the builders ran; the summary is not counted.

## 4. The new layout in a first cold build

Looked at: the top-level images of the main VI, `Handle Enter`, `Handle ATM Command` and `Apply Amount`. Names stand beside the
terminals. What still reads badly:

- Main VI: wires cross the name "Card Simulator" (a control reference); the wire label "ATM Session" has its first
  letters under a wire; the error wire at `Merge Errors` in the consumer makes a small loop back to the `Or`.
- `Handle ATM Command`: the class wire runs along the lower edge of the message constant.
- The layout tool calls the main diagram `tangled`.

Nothing of this was repaired in the build. All but the last were fixed in the layout tool afterwards, the same day
(`docs/diagram-layout.md` 8z, "Four faults of a cold build"), and the project was laid out again with it.
