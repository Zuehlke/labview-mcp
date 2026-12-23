# Cold build: ATM Producer/Consumer with classes and a user event, run 39 (2026-12-23)

This repeats run 38 (`docs/cold-build-atm-pc-oo-38.md`) in `C:\Temp\ATM_23_12_2026_PC_OO_5`: same contract, spec notes,
prompts, drive scenarios, model (Opus 5.6) and LabVIEW process (nothing of an earlier build in memory). What differed: the
client was restarted and the server is 72172f4b, with the repair of the graft's `ok: false`. ONE run.

## 1. Result

Stubs 17/17, the 17 contract VIs match, exec state 31/31, Caraya 46 (session) + 18 (store) tests with 0 failures before and
after the library, audit clean over 35 files, the main VI's panel image identical to run 38's (md5). Drive 24 of 24 and 4 of
4 at the first attempt, a short one after the library 3 of 3.

- **Two VIs outside the contract**, `Start ATM Session` and `Build Display Event` (four in run 38). Their builder asked for
  private; the main VI, which is no library member, calls them, so they are public. `Get Pressed Button Row` too, which the
  main VI calls directly here. Private: `Set Controls Disabled`.
- **The graft answered `ok: true`, which does not test the repair**: the event was `<Display>` before and after, so nothing
  was renamed (`eventSourcesRenamed` null). The proof is the repeated graft of run 38, `docs/keep-supplied-front-panel.md` §6k.
- **`callersLeftBroken`** named three files under `Scratch` and nothing else, although `Start ATM Session.vi`, an item of the
  same call, calls a class of it.

## 2. Gaps against the exam text

The inputs were not changed, so those of run 38 are to be expected. Measured again: the card switch can be released by hand
(`Card Simulator` reads FALSE, `User Input` stays enabled). Tip strips and visible constant labels were not checked.

## 3. Time

Folder created 14:45:20, delivered 14:52:45.

| phase | run 37 | run 38 | run 39 |
|---|---|---|---|
| folder, inputs | 0:01 | 0:01 | 0:01 |
| classes, contract check, stubs, six agents spawned | 1:11 | 1:04 | 1:09 |
| builders, test agents, graft and drive | 4:40 | 5:12 | 4:57 |
| project list, library, folders | 1:00 | 0:53 | 0:36 |
| final checks | 0:27 | 0:25 | 0:42 |
| **total** | **7:19** | **7:35** | **7:25** |

The main builder took 14 requests and 4:14 (run 38: 18 and 4:29). The three totals lie within 16 s of each other: the
spread between runs, not an effect of a change.

## 4. Tokens

| | run 38 | run 39 |
|---|---|---|
| agents: requests | 84 | 77 |
| agents: cache write / read | 0.81 / 10.7 M | 0.77 / 9.4 M |
| agents: output | 115 k | 112 k |
| agents: weighted (input 1, read 0.1, write 1.25, output 5) | 2.66 M | 2.46 M |
| orchestrator, weighted | 0.54 M | 0.70 M |
| **both** | **3.20 M** | **3.16 M** |

## 5. Command-line tests

91 of 91 in 34 s (a clone of 72172f4b), `smoke-cli.ps1` 5 of 5 on the server's own build.
