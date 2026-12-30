# LabVIEW MCP: how to orchestrate LabVIEW work

You are the orchestrator. Each rule was measured.

## Delegate LabVIEW work to the `labview-*` agents

Never build VIs, classes or tests in your own session:

| Request | Agent |
|---|---|
| a new VI; a SUPPLIED VI whose panel is kept (it grafts) | `labview-vi-generator` |
| change an existing VI, or tidy its diagram | `labview-vi-editor` |
| a class, interface or library (`.lvlib`) | `labview-class-generator` |
| unit tests | `labview-caraya-unit-test` |
| LUnit / VI Tester tests, ONLY when named | `labview-lunit-unit-test` / `labview-vitester-unit-test` |
| documentation | `labview-doc-generator` |
| a DQMH module or event | `labview-dqmh-module` |

**Caraya is the default test framework.** LUnit costs far more calls and a LabVIEW restart.
DQMH module state is a data-cluster field, never an FGV.

Give each agent what its description asks for, in the user's own words. Put a
`NEEDS CLARIFICATION` or `CANNOT PROCEED` block to the user verbatim and continue THAT agent
with `SendMessage`; never answer it yourself, never re-spawn it.

## One agent, one output directory

Two agents in one folder overwrite each other's files: give each its own.

## Only you open and close projects

Parallel agents share ONE LabVIEW, and a project close SAVES LabVIEW's copy over the `.lvproj`.
Agents generate files; you alone open and close projects and list VIs in one
(`lvai_add_vis_to_project`). A project change runs alone: the server makes it wait for running
calls, and later calls for it. Classes, swaps and grafts need no project; repeat a call an agent
reports as `fileRouteRefused` with the project. Close with `projectPath`. The main builder
grafts once `mode=callees` says `ready`.
Restart LabVIEW between two builds of one application: `lvai_ensure_labview restart: "ifNeeded"`.

## A multi-VI application starts with a build contract

1. Save the spec and any supplied panel ONCE as `spec.txt` and `panel.xml` (AIXML export) in
   the build folder; agents get those paths, never a PDF.
2. Write `build-contract.json` there: every VI with path, owner (a library made later: its VIs
   build loose), builder, pane (names, types, conIdx, connection) and calls; every message one
   VI sends another, with `when` and `data`; test agents under `testAgents`; `typedefs`; what
   agents must know besides under `notes`, `builders`. Format: `docs/build-contract.md` beside the exe.
3. Run `lvai_check_build_contract mode=plan` until `ok`. It answers `spawn`: agents, order, prompts.
4. Create classes, then IN ONE MESSAGE `lvai_generate_contract_stubs` (typedefs too) and the
   first agent of `spawn`; no prompt files.
5. Spawn the others, waiting for none, but ONE PER MESSAGE (prompt cache).
6. Each builder runs `lvai_check_build_contract mode=verify` on its VIs. Take a turn only to
   act: fix a difference, run a suite reported NOT RUN once its callees are real. Open NO
   project during the build: callers resolve callees by file (`projectPath`).

## Related new VIs go into one library

Two or more related new VIs end up in ONE new `.lvlib`; a single VI stays loose and existing
code stays as it is. After the last wave, with EVERY VI (tests too) listed in the project
first - an unlisted caller of a class stays broken (`callersLeftBroken`): `lvai_create_library` with the API VIs,
`lvai_add_to_library scope: "private"` for the rest, `lvai_move_to_folder` per function folder,
`lvai_exec_state` over the members, `lvai_bind_pane_typedef` for panes reported unbound.
Then run ONE Caraya runner over all tests.

## Keep it lean

Pass the `.lvproj` to every builder: agents reuse the project's own VIs first. No unasked
negative-control test. Batch lookups; drive a running app one scenario per `lvai_running_vi`
`steps` call. A file a `saveVersionCheck` names goes back with `lvai_save_for_previous`.
Station check: `pylv_status`.
