# Cold build: ATM Producer/Consumer with classes and a user event, run 27 (2026-12-22)

This repeats run 26 (`docs/cold-build-atm-pc-oo-26.md`) in `C:\Temp\ATM_22_12_2026_PC_OO_2`: same contract,
prompts, drive scenarios, model (Opus 5.6) and the same LabVIEW process, not restarted (nothing of run 26 in
memory). Two things differed: the server had the project LOCK instead of the 60 s window
(`docs/build-contract.md` §8a), and GRAFT NOW was sent while the main builder still made its scaffold, because
the other five agents had finished first. ONE run.

## 1. Result

Stubs 17/17, verify 17 match (by the builders), exec state 32/32, Caraya 50 + 57 assertions with 0 failures
(after the library; the same counts before it), audit clean, panel image pixel-identical to the supplied VI.
No VI was changed by the orchestrator.

- **Two VIs outside the contract** again, others than in run 26: `Process ATM Command.vi` and
  `Enqueue Button Command.vi`. The builder asked for `private`; they are PUBLIC, because the main VI calls them
  from outside the library. `Set Controls Disabled.vi` and `Get Pressed Button Row.vi` are private.
- tests-session was NOT RUN by its agent (the methods were still stubs); the orchestrator ran it.
- `callersLeftBroken`: three VIs in Scratch.

**The drive failed first, 11 of 24.** The second account number did not arrive: after the press of Enter,
`User Input` held one blank instead of `12345`. The user was typing in another window at that moment. The
VI was not touched, and further runs gave:

| run | result |
|---|---|
| full session, user typing elsewhere | 11 of 24 |
| inactivity timeout | 4 of 4 |
| full session again | 23 of 24; `User Input@Key Focus` read FALSE before the first press |
| shorter session, focus checked at three places | 13 of 13 |
| after the library, outside the measured time | 3 of 3 |

So the disturbance fits what was seen, but which key landed where was not recorded. No single pass had all 24
right; the one expectation missing in the third run passed in the fourth.

## 2. Time

Request 09:48:12, delivered 09:57:30.

| phase | run 24 | run 25 | run 26 | run 27 |
|---|---|---|---|---|
| orientation | 0:37 | 0:22 | 0:45 | 0:19 |
| folder, inputs, LabVIEW start (runs 24, 25) | 0:43 | 0:39 | 0:03 | 0:07 |
| two classes, contract check | 0:58 | 1:12 | 0:48 | 0:43 |
| stubs, six agents spawned | 0:31 | 0:17 | 0:19 | 0:19 |
| builders and test agents, parallel | 3:20 | 4:45 | 3:23 | 3:04 |
| graft, bind, description | 0:44 | 1:24 | 1:23 | **1:01** |
| drive | 0:50 | 0:49 | 0:53 | 0:51 |
| looking into the failed drive, two more runs | - | - | - | **1:38** |
| project list, library, folders | 1:05 | 1:10 | 0:50 | 0:46 |
| final checks | 0:17 | 0:26 | 0:25 | 0:30 |
| **request to delivered** | **9:05** | **11:04** | **8:49** | **9:18** |

- **Without the disturbed drive: 7:40** (9:18 less the 1:38 row), the shortest of the four. That is a
  subtraction, not a measured build.
- **The graft did not wait.** It was sent 9 s after the scaffold was done and ran 21 s, not refused. The old
  window would have refused it: a suite and the scaffold's generate had overlapped 11 s before.
- **A suite during the build no longer costs the graft anything.** The orchestrator ran the session suite
  while the scaffold was generated.
- Orientation is shorter partly because run 26's files and call list were read from one stored dump. The
  orchestrator's context was summarised while the class agent worked; no phase waited for it.
- The agents spent 355 s in LabVIEW calls (run 26: 518 s, run 25: 978 s), nothing answered `stillRunning`.

## 3. Tokens

| seven agents | run 24 | run 25 | run 26 | run 27 |
|---|---|---|---|---|
| first request read the prompt cache | 0 of 7 | 4 of 7 | 4 of 7 | 4 of 7 |
| cache write | 1.09 M | 0.77 M | 0.76 M | 0.77 M |
| cache read | 7.9 M | 11.0 M | 9.6 M | 8.3 M |
| requests | 67 | 89 | 79 | 69 |
| output | 105 k | 108 k | 109 k | 111 k |
| weighted (input 1, read 0.1, write 1.25, output 5) | 2.68 M | 2.61 M | 2.45 M | **2.35 M** |

Orchestrator: 29 requests, 1.43 M weighted (run 26: 28 and 1.10 M; its cache writes are 1-hour ones, weighted
2). About 0.29 M of it is the context summary written anew, which belongs to this long session and not to the
build.

## 4. Open

- A drive takes the keyboard focus, so somebody typing can spoil it (`docs/running-vi.md`). The tool does not
  notice; it reports a failed expectation.
- The lock no longer refuses an agent that opens a project in mid-build. None did in this run.
