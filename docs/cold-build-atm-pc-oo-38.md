# Cold build: ATM Producer/Consumer with classes and a user event, run 38 (2026-12-23)

This repeats run 37 (`docs/cold-build-atm-pc-oo-37.md`) in `C:\Temp\ATM_23_12_2026_PC_OO_4`: same contract, spec notes,
prompts, drive scenarios, model (Opus 5.6) and LabVIEW process (nothing of an earlier build in memory). What differed: the
server is b3238609, with the repair of `callersLeftBroken`. ONE run.

## 1. Result

Stubs 17/17, the 17 contract VIs match, exec state 32/32, Caraya 28 (session) + 22 (store) tests with 0 failures before and
after the library, audit clean over 36 files, the main VI's panel image identical to run 37's (md5). Drive 24 of 24 and 4 of
4 at the first attempt, a short one after the library 3 of 3.

- **Four VIs outside the contract**: `Start ATM`, `Publish Display`, `Send Button Command`, `Close ATM`, all called by the
  main VI and so public. Private: `Set Controls Disabled`, `Get Pressed Button Row`.
- **The false alarm is gone**: `callersLeftBroken` named three files under `Scratch` and nothing else, although
  `Start ATM.vi`, an item of the same call, calls a class of it. Runs 36 and 37 named such items.
- **A new one**: `lvai_graft_diagram` answered `ok: false` on the correct main VI, because LabVIEW had named the user
  event `<Display Event>` where the scaffold said `<Display>`. Fixed after the run, `docs/keep-supplied-front-panel.md` §6k.

## 2. Three gaps against the exam text

The first two come from the inputs, not from the builders, so every run with this contract is exposed to them.

- **The card switch can be released by hand.** A second click on `Card Simulator` while the card is in sends nothing, so no
  Display puts it back: measured, it reads FALSE while `User Input` stays enabled. The exam wants it to stay pressed.
  The contract sends a message only when the card is put IN. The drive never clicked twice, so it passed in every run.
- **No tip strips** on the panel's controls and indicators; the exam asks for them, the spec notes and prompts do not.
- **No visible constant labels.** The exam asks for "labels for constants"; `lvai_generate_vi` hides them (`tidyConstants`)
  unless the AIXML says `labelVisible="true"`, and no builder wrote it.

## 3. Time

Folder created 14:17:09, delivered 14:24:44.

| phase | run 36 | run 37 | run 38 |
|---|---|---|---|
| folder, inputs | 0:01 | 0:01 | 0:01 |
| classes, contract check, stubs, six agents spawned | 1:16 | 1:11 | 1:04 |
| builders, test agents, graft and drive | 4:59 | 4:40 | 5:12 |
| project list, library, folders | 0:48 | 1:00 | 0:53 |
| final checks | 0:43 | 0:27 | 0:25 |
| **total** | **7:47** | **7:19** | **7:35** |

The main builder decides the third row: 18 requests and 4:29 here, 13 requests and 3:56 in run 37. The three totals lie
within 28 s of each other, which is the spread between runs, not an effect of a change.

## 4. Tokens

| | run 37 | run 38 |
|---|---|---|
| agents: requests | 68 | 84 |
| agents: cache write / read | 0.77 / 8.2 M | 0.81 / 10.7 M |
| agents: output | 103 k | 115 k |
| agents: weighted (input 1, read 0.1, write 1.25, output 5) | 2.30 M | 2.66 M |
| orchestrator, weighted | 0.71 M | 0.54 M |
| **both** | **3.01 M** | **3.20 M** |
