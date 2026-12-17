# Cold build: ATM Producer/Consumer with classes and a user event, run 8 (2026-12-17)

The CLD ATM exam (100928D-01) in `C:\Temp\ATM_17_12_2026_PC2`, design, spec and template of runs
1-7. The user asked where the build could run more in parallel and where time and tokens go. So
this run changed the workflow, and the server was benchmarked afterwards. Compared with run 7 of
the same morning (`C:\Temp\ATM_17_12_2026`, 26.8 min). ONE run each: the difference between two
runs is not all the workflow's (runs 5 and 6 took about 18.4 min).

## 1. What was changed

1. The class agent worked while the orchestrator wrote the contract.
2. The helpers every earlier main agent had invented on the way (Enqueue Command, Enqueue Button
   Command, Dequeue Command, Publish Display) were in the contract from the start and built by `ui`.
3. The tests were split over two agents (Tests\Store, Tests\Session); the runner was the
   orchestrator's.
4. The rules all builders share were one file (`BUILDER-RULES.md`), each prompt only its own part.
5. Spawning was STAGGERED: one agent of a type first, the others a message later.
6. The drive scenarios were written by a test agent in parallel and run by the orchestrator.

## 2. Result

| item | result |
|---|---|
| builders (agent wall) | session 4.1 min, store 4.4, main phase 1 about 4.5, ui 5.0, tests-store 5.2, tests-session 7.1 |
| graft and bind | 1.0 min, first try |
| Caraya | 12 test VIs, 213 assertions, 0 failures, on the first run and after the library |
| drive of a copy | 36/36 on the first run, both scenarios end by themselves |
| library | 2 classes, 9 public and 2 private VIs, folders Classes/UI/Queue/Main |
| exec state / verify / audit | 41 of 41, 21 match and 0 differ, 0 findings |
| drive of the delivered VI | failed with its project open (§4.1), 6/6 with it closed |
| **start (folder) to delivered** | **16.0 min** (run 7: 26.8); 19.2 min from the user's request |

| agents only, without the orchestrator | run 7 | run 8 |
|---|---|---|
| requests | 91 | 78 |
| output tokens | 150 k | 132 k |
| cache write | 1.67 M | 1.06 M |
| cache read | 17.6 M | 13.3 M |

Read with `scripts/token-economy/build_profile.py <session.jsonl> <from-UTC> <to-UTC>`.

## 3. Measured levers

### 3.1 Staggered spawning shares the prompt cache

Agents of one type that start together each write the whole prefix again (run 7: five times
113-139 k, `cache_read` 0). With one agent first, the next three vi-generators read 103 k of 138 k
from the cache and the second test agent 77 k of 113 k. Agents spawned in ONE message start
together, however the calls are ordered.

### 3.2 `lvai_generate_vis` runs its entries one after another for a reason that no longer holds

`BulkTools` says "LabVIEW serialises the work". That was measured on NI's gRPC converter. On
pylabview composing, layout, panel clean-up, render and icon are Python, and `PythonWorkers` runs
eight at once. Seven leaf VIs of this build, a separate server process, warm, twice:

| route | wall |
|---|---|
| one `lvai_generate_vi` after another | 10.8 / 10.8 s |
| `lvai_generate_vis` | 10.0 / 9.9 s |
| seven `lvai_generate_vi` at once | 3.4 / 3.7 s |
| one after another, `measureDiagram: false` | 3.7 s |

DONE the same day: independent entries run at once, callers wait for their callees, class members run
alone. The 12 test VIs of this build: 144.0 s before, 28.6 s now (`docs/bulk-operations.md`).

### 3.3 The executability check reloads Caraya and the classes for every VI

Four test VIs through `lvai_exec_state`, no project open: 15.5 s, about 4 s each, again and again.
With ONE of them open in LabVIEW: 2.2 s. Nothing else holds the hierarchy between two checks. Every
`lvai_generate_vi(s)` of a test VI pays this: five test VIs took 46 s with no other agent running.

DONE the same day for the batches: `ToolkitHold` keeps the toolkit VIs they link to loaded - Caraya,
not the user's VIs, which a hold would make `staleInMemory` for a parallel builder. 12 test VIs
through `lvai_exec_state`: 25 s before, 5 s now. A single `lvai_generate_vi` still pays the load.

### 3.4 Agents search the repository for AIXML shapes

45 shell calls with `grep` or `find`, 455 s in total as the client logs them (run 7: 34 calls,
253 s). That sum is too high: the client logs a message's results only once the whole message is
written, so a search followed by a large `Write` counts the writing too. `build_profile.py` counts
a call from the last tool_use of its message since run 9. The session test agent's two long ones
(58 s and 97 s) were real: they searched `experiments/`, 41 000 files. They looked for a Caraya
`Define Test`/`Assert Equal` pair, `Clear Errors`, `Create Folder`, `Unbundle By Name` of a nested
field, a class constant. A skeleton of a table-driven Caraya test would answer all of them.
Four agents also read `build-contract.json` by script: `forBuilder` gives
a test builder its subjects' Calls but not their `purpose`, and no `messages`.

### 3.5 A table-driven test is cheaper than split test VIs

One For Loop over an array of case clusters: 31 session cases in two VIs, 155 assertions. Run 7
needed eight VIs for its session cases.

## 4. Defects found

### 4.1 `lvai_running_vi` `press` misses when the VI's panel is also open in its project

`PanelKeys.PanelWindows` matches every visible panel with the file name, so
`X.vi Front Panel` (main instance, running) and `X.vi Front Panel on P.lvproj/My Computer` both
got the key, each brought to the front first. Fronting resets the key focus (its own comment), so
Enter did nothing - and the answer said `pressedByKey`, `panelInFront: true`. Closing the project
and repeating the same scenario passed. FIXED the same day (`PanelKeys.Targets`,
`docs/running-vi.md`): the running copy's window alone gets the key, found
by its handle. Leaving out titles in ` on <project>` did NOT work: a running VI's title has no such
suffix.

### 4.2 Smaller

- The main VI was logged as driven before the answer was in; `TIMING.md` was corrected.
- The orchestrator's prompt described the user event's payload as a one-element cluster, the
  contract as the Display cluster itself. The `ui` agent followed the contract and said so.
- `lvai_set_vi_descriptions` is not in the vi-generator's roster, so the grafted main VI came back
  without a description.
- `lvai_close_vi` answered 1055 for a VI opened loose, and left it open.
