# Cold build: ATM Producer/Consumer, run 2 (2026-12-07) - every agent at once, against stubs

The CLD ATM exam (100928D-01) as a Producer/Consumer application, built in `C:\Temp\ATM_PC_Cold_2`
to measure the workflow of 2026-12-07 as a whole (`docs/build-contract.md` §9-§9e):
- `lvai_generate_contract_stubs` writes every called VI with its contract pane first;
- EVERY builder and the test agent start at once, callers composed against stubs;
- no project is opened during the build;
- a library named as `owner` before it exists builds its VIs loose (`ownerCreatedLater`);
- the test agent generates against stubs and its suite runs once the subjects are real.

Baseline: run 1 of the same evening before (`docs/cold-build-atm-pc-cold-1.md`), same exam, same
architecture, same process except the five points above.

What was the same and what was not:
- **The same:** pylabview throughout; read restriction in every brief (the build folder, `docs\`,
  generic `scripts\`, the LabVIEW installation; every other `C:\Temp\ATM*`/`CLD-ATM*` build,
  `cld-sample-exams` and `docs\cold-build-atm-*` off limits); five agents (account, ui,
  controller, main, tests); the library after the build; the drive with `lvai_running_vi`.
- **Not the same, and in run 2's favour:** the contract, `spec.txt`, `panel.xml` and
  `spec-notes.txt` were TAKEN FROM RUN 1 (run 1 spent 2.8 min writing the contract and 2.1 min on
  setup), including `Update ATM Panel.vi`, which run 1 added mid-build at the main agent's request
  (run 1 §3.1). Six `kind: test` entries were added for the test agent. LabVIEW had been started
  fresh by the user's restart 1.7 min before (run 1 started it, 33.7 s).

## 1. Result

| item | result |
|---|---|
| contract | 19 entries (12 new subVIs, the supplied main VI, 6 tests); `mode=plan` ok first try, 12 `ownerCreatedLater` warnings, 5 waves |
| stubs | 12 of 12 called VIs stubbed in 0.4 s; the supplied VI and the tests `skipped` |
| verify | each builder's VIs `match` as it finished; final 12 match, 7 exists-only (supplied + tests), 0 differ |
| exec state | 20 of 20 executable after the library (13 application VIs, runner, 6 test VIs) |
| library | `SubVIs\ATM.lvlib`: 8 public, 4 private, folders Account / UI / Controller (as run 1) |
| Caraya | 6 test VIs, 31 tests, 0 failures on the FIRST run - test VIs generated against stubs, never regenerated; 31/31 again after the library |
| drive, on a self-contained copy (main agent) | scenario A 27/27 (login, balance, Fast Cash, deposit, refused withdrawal, None, Return Card ends the VI), scenario B 6/6 (typing keeps the session, timeout 10 s after it ends it) |
| drive, the DELIVERED VI after the library | 8/8: Welcome, card in enables User Input, login 12345, Balance $550.00, Return Card ends the VI by itself with the card released |
| accounts files | `ATM accounts.txt` and the root `Accounts.txt`: SHA-256 unchanged |
| agent questions | none; no LabVIEW crash, no dialog, no `staleInMemory` |

## 2. Timing

Orchestrator clock (`C:\Temp\ATM_PC_Cold_2\TIMING.md`).

| phase | run 2 | span | run 1 |
|---|---|---|---|
| setup (folder, inputs copied; run 1: LabVIEW start, `spec.txt`, `panel.xml`) | 0.7 min | 22:28:55-22:29:35 | 2.1 min |
| contract and plan (run 2: reused, test entries added) | in the above | | 2.8 min |
| stubs | 0.4 s | 22:29:35 | - |
| ui | 2.5 min | 22:29:35-22:32:55 (report) | 1.9 min |
| account | 3.9 min | -22:34:21 | 3.6 min |
| tests (generated against stubs) | 5.1 min | -22:35:30 | 4.4 min, AFTER the library |
| main phase 1 (Update ATM Panel, scaffold against stubs) | 6.3 min | -22:36:40 | 10.1 min |
| controller (ran its VIs against REAL callees) | 7.1 min | -22:37:34 | 6.9 min, from 21:43 |
| first Caraya run | 10 s | 22:37:53, 31/31 | after the library |
| main phase 2 (scaffold regenerated, graft, bind, render, drive 33/33) | 3.5 min | 22:38:06-22:41:36 | 3.6 min (incl. listing) |
| library, listing, exec state, Caraya again, verify | 1.4 min | -22:43:02 | 2.2 min + 5.0 min tests |
| drive of the delivered VI | 0.5 min | -22:43:29 | 1.4 min |
| **start to delivered** | **14.6 min** | 22:28:55-22:43:29 | **27.5 min** |
| first agent spawned to delivered | **13.9 min** | 22:29:35-22:43:29 | 22.6 min (21:42:30-22:05:06) |

**All subVIs were real and verified 8.0 min after the spawn** (22:37:34); run 1 got there after
8.2 min of agents too (21:50:40), but its controller had waited for callees the whole time and
only generated as each verified. The gain is not in the subVI agents - each took about as long as
in run 1 - but in what used to wait:
- **the tests** ran in parallel with the builders and finished before the last builder; the first
  suite run was 19 s after the last subVI. Run 1 started them after the library: 7.2 min in series.
- **the main scaffold** was composed against stubs from the start and was done before the
  controller (6.3 min); run 1's was the critical path at 10.1 min (its budget detour, run 1 §3.1,
  is avoided here because the contract already had `Update ATM Panel.vi` - part of this gain is
  the reused contract, not the workflow).
- **the library** became a 1.4-minute step: file routes for the private members and the folders,
  and the callers relinked in the files.

The critical path is now: the slowest subVI builder (controller, 7.1 min) -> main phase 2
(3.5 min, serial because the graft's internal project close is refused while other agents call)
-> library (1.4 min). With the contract reused, 0.7 min of setup is in front.

Agent effort (harness numbers):

| agent | duration | tool uses | tokens |
|---|---|---|---|
| ui | 2.5 min | 16 | 166 k |
| account | 3.9 min | 30 | 191 k |
| tests | 5.1 min | 29 | 183 k |
| main, phase 1 + 2 | 6.3 + 3.4 min | 29 + 19 | 217 k + 249 k (cumulative) |
| controller | 7.1 min | 46 | 235 k |

## 3. Findings

### 3.1 The stub workflow held in a real build

Nothing was measured here that §9-§9e had not measured on fixtures, but all of it at once, with
five agents in one server:
- every caller and test VI composed against stubs kept its link when the stub was replaced -
  no caller or test VI was regenerated for that (main's scaffold was, for the correction in 3.3);
- no `staleInMemory` during the parallel phase (§9e);
- `ownerCreatedLater`: the VIs were built and called by bare name and became `ATM.lvlib` members
  afterwards; `add_to_library`'s file route rewrote the callers (`siblingLinks` 10), and the test
  VIs outside the library ran 31/31 after it;
- the controller found its callees real by the time it ran (leaves take 2.5-3.9 min), so its 21
  input sets were real behaviour - "run once the callees are real" cost it no wait.

### 3.2 `mode=plan`'s note still said "build wave by wave"

The plan answer ended "Build wave by wave; after each, run mode=verify on that wave before
building the next" - the workflow before stubs, and the opposite of the brief. Changed the same
evening: it now says to run `lvai_generate_contract_stubs` and spawn every builder and test agent
at once, the waves ordering only what was not stubbed and when a caller may be run.

### 3.3 A design gap between two builders that no check sees

The main agent's producer sent `Card Inserted` on every Card Simulator Value Change, with Data
"TRUE"/"FALSE"; the controller's `Handle ATM Command` ignores Data and inserts a card in Mode Idle.
Taking the card OUT in Idle would have inserted one. Both VIs matched the contract (the contract
says what a command does, not when the producer sends it); the orchestrator caught it by reading
both reports and told the main agent before phase 2 (enqueue only when the new value is TRUE).
With every agent starting at once, such an assumption is made against a stub and surfaces only in
the reports: **the contract should name each command's sender condition and Data**, as run 1's
contract did for Enter and the buttons.

**Productised 2026-12-08:** the contract's `messages` section (`docs/build-contract.md` §10) names
each message's sender, handler, `when` and `data`, and `forBuilder` hands the entry to both sides.

### 3.4 Composer: `Cluster To Array` on a cluster of strings, again

The controller agent hit the same refusal as in run 1 §3.4 - "Case Structure: string selectors on
a NumFloat64 wire" when the menu item came from `Cluster To Array` on a `Select` of the two menu
clusters - and used Unbundle By Name + Build Array. Two cold builds in a row; still not reproduced
in isolation and not on `docs/pylabview-palette-coverage.md`.

**Reproduced and fixed 2026-12-08:** the composer typed the output as its part donor's array of
double; it is now an array of the cluster's field type (`docs/pylabview-palette-coverage.md`,
"Closed after the sweep"). This section said until then that it was not reproduced in isolation.

### 3.5 Smaller

- **The supplied VI was saved as 26.0** by the graft (17.0 file); the project pins nothing (as run 1).
- **The graft placed the 9 reference stand-ins and `error out` in the default style** on the panel;
  `panelIdentical` false because of them, the supplied controls unchanged. Left as in run 1.
- **The test agent's fixture paths are absolute**; a copied build folder breaks three test VIs.

**Settled 2026-12-08:**
- **Fixture paths - fixed.** `lvai_generate_test` builds every fixture path inside the test VI's
  folder as `Current VI's Path` -> `Strip Path` -> `Build Path` (`FixturePaths`): a path input or
  expectation, a setup input, and a top-level `path` field of a cluster, written in with `Bundle By
  Name` (the cluster constant keeps the other fields, the path empty). A path outside that folder
  stays an absolute constant. Measured on `C:\Temp\FixtureRel_1` (two subject VIs, one with the
  accounts file inside a state cluster, six cases): suite 6/6, the folder moved, 6/6 again with no
  file regenerated; the test VIs' exports hold no drive letter.
- **Graft style - nothing to fix.** `error out` on the grafted VI is NI's Error Out 3D, and the
  reference stand-ins disappear when `lvai_bind_control_references` replaces them; the
  `panelIdentical` false is the stand-ins' interim state.
- **26.0 save - as designed.** A project with no pin gets the running version from every route,
  the composer's included; a pinned project is covered by `saveVersionCheck` and
  `lvai_save_for_previous` (`docs/save-version.md`).
- **What the tests do not cover** (the agent's list): a missing accounts file, what Update Balance
  leaves in the file, seven of ten message types directly, and most commands of Handle ATM
  Command. Run 1's suite (30 assertions) had a similar scope.
