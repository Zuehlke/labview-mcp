# Cold build: ATM Producer/Consumer with classes and a user event, run 9 (2026-12-17)

Run 8 repeated in `C:\Temp\ATM_17_12_2026_PC3` with the server of commit `6aead15b` (parallel
`lvai_generate_vis`, `ToolkitHold`, key press by window handle). Same spec, template, agents and
prompts. ONE run each, so small differences mean nothing.

NOT comparable: the contract and `BUILDER-RULES.md` were COPIED from run 8 with the paths replaced,
and the orchestrator knew the call sequence. So the preparation (3.2 to 1.4 min) is no gain of the
server. In run 8 the contract was written beside the class agent.

## 1. Result

| phase | run 8 | run 9 |
|---|---|---|
| request to folder created | 3.2 min | 1.4 min (see above) |
| classes and stubs, to the first builder | 2.2 | 1.7 |
| builders and test agents, parallel | 6.7 | 5.7 |
| graft and bind, with hand-over | 1.5 | 1.8 |
| runner, Caraya, drive of a copy | 2.2 | 1.7 |
| library and folders | 1.0 | 1.0 |
| final checks | 2.0 | 1.3 |
| **folder to delivered** | **16.0** | **13.2** |
| request to delivered | 19.3 | 14.6 |

| agents only | run 8 | run 9 |
|---|---|---|
| requests | 78 | 67 |
| output tokens | 132 k | 126 k |
| cache write | 1.06 M | 1.04 M |
| cache read | 13.3 M | 10.9 M |
| tool time, sum over the agents | 13.5 min | 8.8 min |

Checks: stubs 21/21, exec state 51/51, verify 21 match and 0 differ, Caraya 23 test VIs and 116
assertions with 0 failures before and after the library, drive of a copy 39/39, audit of 55 files
without a finding, data files unchanged by hash. The suite has fewer assertions than run 8's 213
because the session tests compare the whole Display cluster at once.

## 2. What the server changes did

- `lvai_generate_vis`: the session test agent generated 15 test VIs and their helper in one call,
  31 s; in run 8 its few VIs took 46 s. That agent went from 7.1 to 4.4 min. Class methods gained
  nothing (40-46 s for 5-7 and a harness): members still run alone.
- The delivered VI was driven with its project OPEN, 6/6. In run 8 the key went to the wrong window
  and the project had to be closed.
- `lvai_job_status` was not needed; run 8 spent 75 s on it.

## 3. Where the time goes now

About 70 % of a builder's time is the MODEL WRITING: tools took 8.8 of 29.8 agent minutes, and each
builder writes 18-24 k output tokens, 2.5-3.3 min at the model's speed. A faster LabVIEW tool
hardly shortens this phase any more; less text to write does.

Long waits that remain:

- Shell searches: single calls of 24-36 s in four agents. Those of run 8 that were looked at went
  through `experiments/` (41 000 files; even `du` over it had not ended after 2 min, a search was
  not timed). A repeated search of the AIXML cache (2 260 files) takes 0.5 s; the first was not timed.
- `tests-store` was the last to finish (5.4 min) because it has two deliverables, and it spent its
  last minute on line ends of two fixtures. Meanwhile `main` was idle for 3.2 min.
- `lvai_run_caraya_tests`: 33 s and 20 s, of which the tests themselves ran 1.4 s and 1.8 s. The
  rest is loading.

## 4. Ideas, by expected effect

Estimates from the numbers above, not measured.

| idea | saves | risk |
|---|---|---|
| tool that builds table-driven Caraya tests from a JSON case list | 1-1.5 min, 15-20 k output tokens | less freedom in unusual tests |
| drive scenarios written by `main` while it waits | about 0.5-1 min | none known |
| agents never search `experiments/`; a lookup for one node or call from the cache | about 0.5 min per agent that searches | a shape only `experiments/` holds is missed |
| `forBuilder` slice with `purpose`, types and messages | one or two requests per test agent | larger slice |
| one tool for project list, library, folders and final checks | 1 min, about 10 k output tokens | a failure in the middle is harder to see |
| shorter answers: `lvai_exec_state` lists 51 VIs twice, passing drive steps in full | about 25 k tokens read | detail needs `verbose` |
| shorter `CLAUDE.md` and agent definitions (an agent starts at 113-138 k) | cache read, little time | a dropped rule returns as a defect |
| graft while test agents still run | about 1.2 min | a modal dialog or crash stops every agent |

## 5. Smaller findings

- `lvai_graft_diagram` answered `ok: false` although the graft was right: LabVIEW names the user
  event frame `<Display Event>`, the scaffold had `<Display>`.
- The layout of the grafted main VI reports `tangled: true` (19 planned crossings).
- `lvai_create_library` lists harnesses in `Scratch` under `callersLeftBroken`; harmless here.
