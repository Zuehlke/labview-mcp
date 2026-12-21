# Cold build: ATM Producer/Consumer with classes and a user event, run 19 (2026-12-21)

This repeats run 18 (`docs/cold-build-atm-pc-oo-18.md`) in `C:\Temp\ATM_21_12_2026_PC_OO_2`. It
used the same branch and server (`feat/remove-grpc-tools`, 51d7d8ad, no NI gRPC service). It had
ONE intended difference: before the request, `pylv_status` answered `exportCache` `warm` (1013/1013)
and `readerPrewarm` `finished`. The run tests run 18's suspicion that the background re-read of
the examples slowed the tool calls.

LabVIEW held nothing of run 18, so `restart: "ifNeeded"` did not restart it. The restart was
forced with `"always"`: the house rule asks for it between two builds of one application, and
it keeps the run comparable to the cold starts before. The quit took 6.7 s, and the start took
about 47 s over two `lvai_ensure_labview` calls.

The inputs, contract, the seven agent prompts, GRAFT NOW, the two drive scenarios and the final
steps were run 18's, apart from the folder name. The six agents were spawned one per message. This
session already had the prompts, so there was no orientation phase. ONE run.

## 1. Result

| item | run 18 | run 19 |
|---|---|---|
| stubs | 17/17 | 17/17 |
| exec state | 26/26 | 27/27 (one test helper more) |
| verify | 17 match | 17 match |
| Caraya | 19 + 24 tests, 0 failures | 11 + 24 tests, 0 failures, after the library |
| drive | 24/24 and 4/4 | 24/24 and 4/4, same scenarios; `User Input@Key Focus` TRUE |
| audit | clean | clean |
| graft refused | no | no |
| main VI ends errors in | a new `error out` indicator | Simple Error Handler (panel kept exact) |
| orchestrator fix to any VI | none | none |

tests-session reported NOT RUN again: all seven session methods were still stubs at its single
check. The orchestrator ran its suite with the final checks, and it passed 24/24.

## 2. Time

| phase | run 17 (min) | run 18 (min) | run 19 (min) |
|---|---|---|---|
| request to six agents spawned | 2.2 (cold start 0.5) | 3.9 (orientation 1.7, cold start 0.75) | 3.2 (restart 0.9, class agent 1.0) |
| builders and test agents, parallel (first spawn to last report before the graft) | 4.9 | 6.1 | **5.5** |
| graft, bind, description | 0.8 | 0.7 | 0.7 |
| drive | 0.8 | 0.9 | 0.8 |
| project list, library, folders, final checks | 1.1 | 1.1 | 1.1 |
| **request to delivered** | **9.9** (9.4) | **12.7** (12.0) | **11.4** (**10.5** without the LabVIEW restart) |

Request 13:06:51, six agents spawned by 13:10:01, session builder done 13:15:04, GRAFT NOW
13:15:18, delivered 13:18:15.

Per agent, start to report:

| agent | run 17 | run 18 | run 19 |
|---|---|---|---|
| ui | 2.2 | 2.9 | 2.5 |
| store | 2.5 | 3.0 | 2.85 |
| tests-store | 3.3 | 3.3 | 3.2 |
| tests-session | 3.4 (NOT RUN) | 3.7 (NOT RUN) | ~4 (NOT RUN) |
| main phase 1 | 4.5 | 5.2 | 4.1 |
| session (the critical path) | 4.6 | 5.75 | **5.2** |

## 3. Tokens and tool time

| all seven agents | run 17 | run 18 | run 19 |
|---|---|---|---|
| requests | 144 | 141 | **125** |
| output tokens | 155 k | 161 k | 155 k |
| cache read | 19.4 M | 17.9 M | 15.6 M |
| cache write | 0.77 M | 0.75 M | 0.72 M |
| tool calls (failed) | 186 (1) | 183 (1) | 163 (1) |

Here is the time from each `mcp__labview__*` call to its result, summed per agent. It includes
waiting for the one LabVIEW and composer the agents share.

| agent | run 17 (s) | run 18 (s) | run 19 (s) | `lvai_generate_vis`, 17 / 18 / 19 (s) |
|---|---|---|---|---|
| class | 25 | 47 | 45 | - |
| ui | 17 | 69 | 44 | 6 / 18 / 29 (7 VIs in run 19, harnesses included) |
| store | 18 | 54 | 50 | **13 / 43 / 42** (the same five class methods) |
| tests-store | 25 | 41 | 26 | 9 / 24 / 9 |
| main (both phases) | 38 | 51 | 40 | - |
| session | 25 | 59 | 40 | 20 / 39 + 11 / 27 |
| tests-session | 16 | 28 | 19 | 8 / 8 / 10 |
| **sum** | **164** | **349** | **264** | |

## 4. Findings

1. **A warm cache did not bring back run 17's tool times. The background re-read is NOT the
   cause.** The store builder generates the same five class methods in every run. With the cache
   warm and the prewarm finished, that call still took 42 s (run 18: 43 s, run 17: 13 s). The summed
   LabVIEW tool time fell from 349 s to 264 s, but it is still 1.6 times run 17's 164 s.
2. **The rest of run 19's gain over run 18 came from fewer turns, not from faster tools.** Run 19 made 125
   requests (run 18: 141), and the session builder needed one generation round instead of two.
   Without the LabVIEW restart, run 19 took 10.5 min, against 9.4 min for run 17.
3. **The server did not get slower. Its class-member generation is serial, and in the build it
   competes with the other agents and with a freshly started LabVIEW** (measured afterwards, §6).
   This point first said the class-member generation had slowed between the two commits.
   Generated alone, the same five store methods took 11.9 to 14.9 s on 51d7d8ad, as in run 17
   (12.6 s).
4. **The main agent chose Simple Error Handler this time** and kept the supplied panel exact. Run 18's
   main agent chose an `error out` indicator. The choice is the agent's own; both meet the builder rules.
5. **Run-or-report held for the fourth time.** No agent waited for another.

## 5. What follows

- Done, §6: the measurement. It found no slower server, and it found the next lever, generating
  class members in parallel.

## 6. Measured afterwards: where the 42 s came from (2026-12-21, 51d7d8ad)

The bench was `C:\Temp\ATM_bench_gen`: a fresh `Account Store.lvclass` (`lvai_create_class`, field
`Accounts File`) in a project of its own, and the AIXML the store and ui builders of run 19 wrote,
unchanged. No other agent ran. A copy of the run 19 folder was no bench: its class sits in
`ATM.lvlib`, and members composed as `Account Store.lvclass:...` came out broken ("owning library
is missing").

| `lvai_generate_vis` | LabVIEW | total |
|---|---|---|
| 5 store methods, members not yet listed | warm | 11.9 s |
| 5 store methods, already listed (as in the build), `verbose` | warm | 14.9 s |
| 5 ui subVIs (no class) alone | warm | 5.0 s |
| 5 store methods and 5 ui subVIs, two calls issued together | warm | 17.5 s and 4.8 s |
| 5 store methods, already listed | **just restarted** | **22.6 s** |
| (run 17 in the build) | just started | 12.6 s |
| (run 18 / 19 in the build, overlapping the ui builder's batch) | just started | 43 s / 42 s |

Per store method, warm: total 2.0 to 3.5 s, of which `convert` (composing, then reading the
execution state through LabVIEW) 0.7 to 1.3 s. Just restarted: 3.8 to 5.2 s, `convert` 1.2 to
1.6 s. Every other step is a FILE route with no LabVIEW: pane pattern, tidy constants, panel
clean-up, diagram layout, diagram size, pane check, icon.

What follows from it:

1. **The commit is not the cause.** Alone and warm, 51d7d8ad generates the five methods as fast as
   run 17 did.
2. **The build's 42 s are a freshly started LabVIEW (about +8 s) plus overlap with the other
   agents' LabVIEW calls.** In run 19 the store batch ran 108-151 s after the first spawn. For the
   first 24 s it was alone, and still slower than warm. Then the ui builder's batch overlapped it
   for 19 s. In run 17 the two batches happened to run one after the other (store 117-130, ui
   130-136). The two calls issued together on the bench added up (17.5 s instead of 14.9 s). They
   did not multiply. So in the build the overlap costs more than the bench shows, and whether two
   agents overlap is timing.
3. **The members of one batch run ONE AFTER ANOTHER (`GenerationSchedule`: "a class member runs
   alone").** Five methods are five times 2 to 5 s. That is the lever, see §7.

## 7. Could class members be generated in parallel?

The rule exists because a member WRITES ITS CLASS FILE (`ClassMemberListing.Ensure` adds one
`<Item>` to the `.lvclass`). LabVIEW, reading that class for another entry's execution state at
the same time, would load it without the new member. In a contract build this write does not
happen: the stub generator lists every member first, and the builder's batch answers
`alreadyListed` for all of them.

What still forbids naive parallelism is LabVIEW, not the class file. Reading a member's execution
state loads its class. NOT MEASURED HERE: LabVIEW is understood to load a class's member VIs with
it. A sibling being written at that moment could then load half-written or old. LabVIEW keeps a
same-size VI it loaded within about 15 s as it is (`StaleLoads`, `docs/labview-state.md` §6), so
the sibling's own check would read that copy.

A design that keeps both safe:

1. List every new member in its class BEFORE the batch starts, one write per class
   (`ClassMemberListing.Ensure` for all of them; in a contract build already done).
2. Run the FILE work of every entry at once: compose, pane, panel, layout, size, icon. None of it
   touches LabVIEW, and the composer has 7 Python workers.
3. Read the execution state of all members of one class in ONE pass at the end, after the last
   file is written. `lvai_exec_state` `viPaths` does this already (12 test VIs: 25 s one by one,
   5 s at once, `docs/bulk-operations.md`).

Expected, not measured: the five store methods warm about 4 to 6 s instead of 12 to 15 s, and the
session builder's seven methods correspondingly less. The session builder is the build's critical
path.

Implemented the same day on `feat/remove-grpc-tools` (`GenerationSchedule.LabviewLast`,
`BulkTools.CompleteDeferredAsync`, `docs/bulk-operations.md`). Step 3 reads one member after another
at the batch's end, not through `lvai_exec_state` `viPaths`. Members that call a sibling still wait
for it. Find Account calls Read Accounts, and Apply Amount calls Read Accounts and Write Accounts,
so the store batch still runs in two waves before the LabVIEW pass.

Measured on the same bench after a client restart (the new server), five store methods already
listed, all five executable, sizes as before:

| `lvai_generate_vis` | one after another (§6) | together, LabVIEW last |
|---|---|---|
| LabVIEW just restarted | 22.6 s | **8.6 s** |
| LabVIEW warm | 11.9 / 14.9 s | 11.6 / 9.8 s |
| first call of a freshly started server | - | 19.3 s |

The gain is largest where it matters in a build: a freshly started LabVIEW. Why is not measured.
The likely reason: one after another, LabVIEW's reads sat between file steps, and together they
come in one pass. Warm, the gain is smaller (about 15 to 30 %). The per-member file
work slows down when five run at once (convert 0.7-1.0 s warm alone, about the same together, but
the whole entry 4-5.7 s instead of 2-3.5 s). The first call after the server started paid for
starting the Python workers.
