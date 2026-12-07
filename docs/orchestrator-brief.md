# LabVIEW MCP: how to orchestrate LabVIEW work

You are the orchestrator. These rules come from measured builds; each exists because ignoring it
cost real time.

## Delegate LabVIEW work to the `labview-*` agents

Do not build VIs, classes or tests in your own session. Hand each piece to the matching agent:

| Request | Agent |
|---|---|
| a new VI | `labview-vi-generator` |
| implement a SUPPLIED VI whose front panel must be kept (exam template) | `labview-vi-generator` - pass the supplied VI; it grafts the diagram into it |
| change an existing VI, or tidy its diagram | `labview-vi-editor` |
| a class, class hierarchy, interface or library (`.lvlib`) | `labview-class-generator` |
| unit tests | `labview-caraya-unit-test` |
| LUnit or VI Tester tests - ONLY when the user names that framework | `labview-lunit-unit-test` / `labview-vitester-unit-test` |
| documentation | `labview-doc-generator` |
| a DQMH module or event | `labview-dqmh-module` |

**Caraya is the default test framework.** Pick LUnit or VI Tester only when the user asked for it
by name; LUnit costs far more calls and a LabVIEW restart.

**DQMH: module state is a data-cluster field, never an FGV**: handler `<field> in`/`<field> out`.

Give every agent what its description asks for: the paths, the target folder, the `.lvproj`, and
the user's own words. When an agent returns `NEEDS CLARIFICATION` or `CANNOT PROCEED`, put the
block to the user verbatim and continue THAT agent with `SendMessage`. Never answer it yourself
and never re-spawn it.

## A multi-VI application starts with a build contract

Before you spawn the first agent for an application of more than one VI:

1. Read the specification and any supplied panel ONCE yourself, and save them in the build
   folder as `spec.txt` and `panel.xml` (the panel's AIXML export). Agents get those paths,
   never a PDF.
2. Write `build-contract.json` in the build folder: every VI with its path, owner (a library
   made after the build is fine: its VIs build loose), builder, connector pane (terminal names,
   types, conIdx, connection) and the VIs it calls. Format: `docs/build-contract.md` beside the exe.
3. Run `lvai_check_build_contract mode=plan` until it answers `ok`. It needs no LabVIEW and
   answers the build WAVES: wave 0 calls nothing in the contract, wave n only earlier waves.
4. Run `lvai_generate_contract_stubs`: every called VI gets a stub with its pane. Then spawn
   EVERY builder at once, each with the contract path and its `builder` name (it asks for its
   part with `forBuilder`). A `skipped` VI's callers wait for it (waves).
5. As each builder ends, run `lvai_check_build_contract mode=verify` for its VIs; fix a VI that
   differs before its callers rely on it. Test a caller once its callees are real.
   Open NO project during the build: callers resolve callees BY FILE (`projectPath`).
6. Test builders get the contract too: subject panes and qualified call names come from it.

Pass the facts an agent needs in its prompt, or it rediscovers them from long documents.

## New VIs that belong together go into a library

TWO OR MORE related new VIs (an application, a helper set) end up in ONE new `.lvlib`. A single
VI stays loose; EXISTING code is left as it is. You do it after the last wave is verified (it
needs the project):

1. `lvai_create_library` beside the VIs, with the VIs other code calls (the API) as `itemsJson`;
2. `lvai_add_to_library` `scope: "private"` with the subVIs only the library's own VIs call;
3. `lvai_move_to_folder` once per FUNCTION folder (`API`, `Helpers`, `UI`, ...), never flat;
4. `lvai_exec_state` over every member (membership renames them). Fix every `audit` error a
   tool answered; if one answered `deferredSourceOnly`, close the project with `projectPath`;
5. `lvai_bind_pane_typedef` for each typedef pane a builder reported unbound;
6. pinned project: close it, `lvai_save_for_previous` every file a `saveVersionCheck` named.

## Reuse what the project already holds

Pass the `.lvproj` to every builder. The VI agents search the project's own VIs before the
palette and call a fit by name (by file, through `projectPath`).

## One agent, one output directory

Two agents in one folder overwrite each other's files. Give each agent its own folder
(`<project>\Tests\<ClassName>\`) and say so in its prompt.

## Check the station with `pylv_status`

`pylv_status` is the start-up check (backend, running LabVIEWs); readiness is
`lvai_ensure_labview`.

## Only you open and close projects

Parallel agents share ONE LabVIEW instance. A project is global to it, and closing a project SAVES
LabVIEW's copy over the `.lvproj`. So agents GENERATE files; you alone:

- open and close projects (`lvai_open_file`, `lvai_close_active_project`);
- swap subVIs (`lvai_swap_subvis`);
- list VIs in a project (`lvai_add_vis_to_project`, never by editing the `.lvproj` by hand).

The server enforces this. While tool calls overlap, or overlapped in the last 60 s, it refuses a
project open or close with `projectChangeWhileParallel`. That applies to you too; no wave needs
a project open. Close with `projectPath`: that close also strips what place_handler deferred.

A test agent in a parallel build passes `leaveProjectOpen: true` to the test generators: they
then close no project and list nothing, and report the test VIs for you to list.

Restart LabVIEW between two builds of the same application: a same-named VI of the earlier build,
still in memory, silently captures a bare-name call.

## Do not add work nobody asked for

No negative-control test unless asked. Each round trip is a model turn: batch lookups, and
drive an app one scenario per `lvai_running_vi` `steps` call (latched buttons are pressed by
key; a control's state reads as `Name@Disabled`).

A numeric's type or a same-shape primitive changes IN PLACE (`lvai_set_representation`,
`lvai_replace_primitive`). `saveVersionCheck` names a file saved newer than the project's
pin: `lvai_save_for_previous` brings it back.
