# Removing NI's gRPC service from the server - plan

Status: stage 0 measured and stage 1 done (2026-12-21, results under each stage); stages 2 and 3 open. Background: the user's decisions of 2026-11-24
(pylabview first), 2026-11-27 (NI's service only on request) and 2026-12-04 (disabled unless
`"gRPC_enabled": true`). The question now is whether to drop it entirely.

## 1. Inventory (measured 2026-12-20 on `main` @ 87002b26)

### 1.1 Context cost

| Where | Size | gRPC share |
|---|---|---|
| Tool descriptions, 139 tools (`--describe-tool`, summed) | 386 KB | ~23 KB in the pure NI tools (§1.2 A); 99 further descriptions mention grpc/`backend`, estimated 10-15 KB |
| `CLAUDE.md` (main session only; agents carry `omitClaudeMd`) | 72 KB | 30 lines with a gRPC reference, estimated 4-6 KB |
| `.claude/agents/*.md` | 12-105 KB each | 4-23 mentions per file, estimated a few % |
| `docs/orchestrator-brief.md` | 3.8 KB | none |

Expected saving: 5-10 % of the tool list, 1-2 k tokens per subagent. The larger gain is
maintenance and fewer two-backend rules ("on grpc ... / on pylabview ...") in what agents read.

### 1.2 Tools

**A. NI's service and nothing else - remove (19):**
`lvai_build_from_build_specification` (the user's decision of 2026-12-21: no agent uses it - the
doc generator's file only forbids it - and nobody missed it while the gate was shut; a builder
over ActiveX only if builds from the server are ever wanted),
`lvai_apply_aixml_to_vi`, `lvai_monitor_project_changes`, `lvai_monitor_discuss_vi`,
`lvai_monitor_palette_searches`, `lvai_monitor_example_searches`, `lvai_monitor_code_completion`,
`lvai_monitor_front_panel_cleanup`, `lvai_discuss_file`, `lvai_search_info_cache`,
`lvai_lookup_info_cache_items`, `lvai_filter_palette_search_candidates`,
`lvai_filter_example_search_candidates`, `lvai_find_palette_item`, `lvai_drop_palette_item`,
`lvai_log_usage_data`, `lvai_get_application_configuration`, `lvai_dump_schema`; and
`lvai_status` becomes `pylv_status` only (it already redirects there on pylabview).

**B. To measure before deciding (§2, stage 0):**

| Tool | Question | Referenced by |
|---|---|---|
| `lvai_validate_aixml` | Does it have a pylabview route? `CLAUDE.md` says only NI's validator names a `-2628` with line and column - does `lvai_check_aixml` cover that? | 7 agents, 20 docs |
| `lvai_run_vi_as_top_level` | Is there a route besides RPC `RunVIAsTopLevel`? Otherwise drop in favour of `lvai_run_vi_and_read_values` | 8 agents, 9 docs |
| `lvai_convert_aixml_to_vi`, `lvai_convert_vi_to_aixml`, `lvai_open_file`, `lvai_describe_vi`, `lvai_describe_project`, `lvai_vi_terminals` | Keep; check that each has a complete route without the RPC | many |

**C. Mixed tools - keep, delete the gRPC branch:** NI RPCs are called directly from about 30
files, nearly always as the `else` after `OnPyLabview` (`BackendRoute.ConvertAsync`) or after a
COM route (`RunOverComAsync`, `SetIconOverComAsync`). Call sites per RPC:
`ConvertAIXMLToVI` 25 files, `ValidateAIXML` 26, `RunVIAsTopLevel` 7, `OpenFile` 8,
`ConvertVIToAIXML` 5, `GetApplicationConfiguration` 6. Several tools carry their own
`GenerateHelperAsync` with the RPC pair (RunTools, ExecStateTools, HousekeepingHelpers, ...):
each must be shown to be unreachable on pylabview, or routed through `BackendRoute`.

### 1.3 Infrastructure

- `src/LabVIEWMCP`: `Grpc.Net.Client`, `Google.Protobuf`, `Grpc.Tools`,
  `Protos/lvai_grpc_interface.proto`, `Protos/reflection_v1alpha.proto`, `Grpc/LvaiConnection.cs`
  (injected into almost every tool, also on pylabview routes), `Infra/GrpcGate.cs`,
  `AixmlBackend` (the backend choice), the `RpcException` half of `Rpc.GuardAsync`.
- `tests`: `Grpc.AspNetCore` and `Grpc.AspNetCore.Server.Reflection` for the fake service
  (`Fakes/LvaiTestServer.cs`); 50 of 467 test files use it. The server itself does not use
  ASP.NET Core.
- CLI modes on the RPC: `--selftest`, `--dump-schema`, `--watch`, `--corpus`, `--diagram`,
  `--pane`, `--validate`, the `Classes` commands, `EnsureLabView`. The help text opens with
  "exposes LabVIEW's private lvai.LVAI gRPC interface".
- Settings: `gRPC_enabled` in `%USERPROFILE%\.labviewmcp\settings.json`.
- Docs: 65 of 138 files under `docs/` mention gRPC.

## 2. Stages

Each stage is one PR, gated by `.githooks/run-tests.ps1` (with and without `-AsOnGitHub`) and,
from stage 2, by a cold build on pylabview (`C:\Temp\ATM_DQMH_Cold_10` for layout, an ATM build
for the rest).

### Stage 0 - measure and decide (no code change)

1. Drive every tool in §1.2 B and C once on a fixture with the gate shut (as today), through
   `scripts/mcp_drive.py`: answered on pylabview, or `grpcDisabled`/`rpc`? The result is the
   list for stage 2.
2. Run the test suite with `GrpcGate.ProcessOverride = false`: which tests depend on the fake,
   and which of those test SHARED logic (they move to pylabview fixtures, not into the bin).
3. Does the ActiveX route need NI's AI addon installed? (`CLAUDE.md`: helpers run "in the AI
   addon's application instance".) Measure with the addon disabled.
4. Decide `lvai_validate_aixml`, `lvai_run_vi_as_top_level`.
5. Settle ADR-002 (the shared extension model with NI) before the cut, then tag the last
   release with gRPC so it stays reachable.

Write what was measured into `docs/aixml-backends.md`.

#### Stage 0 results (2026-12-21, dev build 12141faf, gate shut, LabVIEW 2026 running)

**Tools driven without NI's service** (`scripts/mcp_drive.py`, a copy of the `add-to-library`
fixture): `lvai_convert_vi_to_aixml`, `lvai_validate_aixml`, `lvai_convert_aixml_to_vi`,
`lvai_vi_terminals`, `lvai_describe_vi`, `lvai_describe_project`, `lvai_exec_state`,
`lvai_connector_pane`, `lvai_run_vi_as_top_level`, `lvai_run_vi_and_read_values`,
`lvai_render_diagrams`, `lvai_set_vi_icon`, `lvai_error_list`, `lvai_open_file`, `lvai_close_vi`,
`lvai_close_active_project`, `lvai_status` - every one answered on pylabview, over ActiveX or
from the files. `lvai_run_vi_as_top_level` already IS `lvai_run_vi_and_read_values` there
(`ranAs`), so it can go as an alias or stay. Only `lvai_build_from_build_specification`
answered `grpcDisabled` (decided above: removed).

**`lvai_validate_aixml` on pylabview** composes into a scratch folder (`validatedBy: composer`).
The `-2628` question is moot there: the composer TOLERATES what NI's parser refused - an
undeclared attribute (`bogusAttr="1"` on an Indicator) is ignored in silence, and an Indicator
without `value` is composed anyway. `lvai_check_aixml` flags the missing `value`
(`indicatorWithoutValue`) but NOT the undeclared attribute. Keep the tool; in stage 2 teach
`lvai_check_aixml` to warn on an attribute the schema does not declare, since a misspelt
attribute (`lable=`) is now dropped in silence. The `CLAUDE.md` rule "The schema is CLOSED ...
Error -2628" is NI's parser only and goes to the archive in stage 3.

**The gRPC branches**: 78 direct RPC call sites. Those without a guard in their own method
(the per-tool `GenerateHelperAsync` copies in ActorFramework, Library, Mock, Pane, Run, Icon,
Render, WireEvent, Exec state, ...) are reached either as the fallback lambda handed to
`BackendRoute.HelperAsync`, which composes on pylabview, or behind an earlier pylabview return.
Static reading only; with the gate shut a reached one answers `grpcDisabled`, so stage 2 proves
each by deleting it and running the suite.

**The AI addon**: no helper on the pylabview/ActiveX route calls into
`%ProgramFiles%\NI\LVAddons\lvai` (Nigel plug-ins and `LV AI Core.lvlibp`,
`LV AI gRPC Service.lvlibp`). The C# code knows the addon only for the export-cache key
(`LvaiVersion`, `aiAddonFingerprint`), the process list in `LabViewState` (Nigel service and
chat) and a filter in `VisInMemory` - all three can be simplified. NOT measured: a run with the
addon uninstalled, which changes the NI installation.

**The test suite with the gate shut** (a clone of HEAD, `GrpcGate.ProcessOverride = false`,
LabVIEW hidden): 208 of 5 829 tests fail, 5 621 pass.

| Group | Tests | Stage |
|---|---|---|
| Tests of tools and plumbing that go: monitors (16), Discuss (10), `lvai_dump_schema` (6), palette (4), log usage (3), build (3), apply (5), application configuration (3), status on grpc (4), `LvaiConnection` (13), reconnect (6), `--selftest` (2), grpc backend naming (2) | ~77 | delete in 1/2 |
| Tests of tools that STAY, using the fake service as their LabVIEW stand-in: `IconToolsTests` (25), `RunToolsTests` (14), `InspectToolsTests` (13), `BulkGenerateViTests` (13), AIXML export/batch/cache (23), convert/validate (9), open file (7), `ActionRunViTests` (6), `PyApplyVerifyExportTests` (6), `DiagramSizeTests` (5), `ViServerNameCheckTests` (3), and 7 single ones | ~131 | port in 2 |

The second group is the real cost of stage 2. Many of those tests check logic of our own that
does not depend on NI (line breaks in run inputs, value parsing, icon drawing and colour
warnings, the diagram-size report, the crashing-property-name refusal, export verification),
but they reach it through the fake gRPC service, and there is NO other seam: the only LabVIEW
fake besides it is `FakeLabViewMachine` (processes and windows). Stage 2 therefore starts with a
test seam for the ActiveX/composer route (an interface the run, convert and helper routes go
through, with a fake), then ports those tests onto it; tests that assert only the grpc route
(`APathThroughAnLlbFileReachesNIsConverterUnchanged`,
`The_validated_grpc_route_reads_the_execution_state_too`, ...) are deleted.

**Still open, the user's to settle**: ADR-002 with NI, and the tag of the last release with
gRPC.

### Stage 1 - the pure NI tools (largest context gain, lowest risk)

- Delete the 19 tools of §1.2 A, their tests and `MonitorTools.cs`, `DiscussTools.cs`.
- Remove the `backend` parameter from every tool and the grpc sentences from the descriptions;
  measure the description bytes before and after.
- Agent rosters: drop the removed tools (`lvai_filter_example_search_candidates` in 2 agents,
  `lvai_apply_aixml_to_vi` in 2), then `scripts/Sync-PluginAgents.ps1`.
- `--describe-tool` on a removed name: answer which tool replaces it, if any.

#### Stage 1 done (2026-12-21, branch `feat/remove-grpc-tools`)

- Removed: the 19 tools of §1.2 A with `MonitorTools.cs`, `DiscussTools.cs`, the CLI modes that
  only mirrored them (`--selftest`, `--watch`, `--dump-schema`; `SelfTest.cs`, `Watch.cs`) and
  their tests. `lvai_get_application_configuration`'s method stays INTERNAL for `--corpus` until
  stage 2.
- Measured with `--describe-tool` over every served tool: **139 tools, 386 088 bytes -> 120 tools,
  366 855 bytes** (-19 233 bytes, -5.0 %).
- `lvai_status` -> `pylv_status` in every agent roster and start-up step, in every server message
  that pointed at it (`scriptsDirectory`), in the plugin's read-only hook and the project's
  allow-list (18 entries -> 12; `pylv_status` takes `lvai_status`'s place), and in the user guides
  (`docs/guide/`, catalogue and README count 120). `ParallelCalls`' read-only list lost it.
- `CallProgressTests.Dispose` retries its scratch-folder delete: a job still writing its `.tmp`
  failed it in two full-suite runs of this branch (never alone).
- MOVED TO STAGE 2: dropping the `backend` parameter and the `--describe-tool` replacement hint.
  Both belong with the backend choice itself (`AixmlBackend`), which stage 2 removes.
- Historical measurement documents (`docs/cold-build-*`, the archives, the crash-signature log)
  still name removed tools as they stood; stage 3 decides what stays as history.

### Stage 2 - the gRPC branches and the plumbing

#### Triage of the tests on the fake service (2026-12-21)

The 125 tests of KEPT tools that failed with the gate shut, each read with the code it drives:
31 test the gRPC route only (request mapping, RPC answers), 21 test logic that exists only on
that route (NI-helper generation, the loaded-subVI route, line-paired helper inputs), 15 test a
rule an existing non-gRPC test already covers - those 67 go with the route. **58 test our own
logic that survives on pylabview and nothing else covers**: 11 refuse before any LabVIEW,
composer or reader call and need no seam, 11 run on the real composer or reader (they skip where
the bundled interpreter is missing, like `AixmlBackendTests`), and 36 need one of three seams -
the READER (24: `CachedReader` / `AixmlComposer.ReadAsync`), `BulkTools`' CONVERT step (8) and
`IconTools`' COM run (4). Found on the way: on pylabview `lvai_open_file` prechecks only
`projectPath`, so a `.lvproj` in `viPath` is not refused as `badArguments` (`ActionTools.cs`,
`OpenProjectOverComAsync`); fixed in stage 2.

Order, one commit each, the suite green after every one: (2a) the three seams and the 58 tests
moved onto them, the other 67 deleted; (2b) the gRPC branches, the backend choice and the
`backend` parameter; (2c) `LvaiConnection`, `PortDiscovery`, `GrpcGate`, the protos and packages,
the fake service and the gRPC-only CLI modes. `Grpc/LabViewLauncher.cs` and
`Grpc/LabViewLocator.cs` stay: they start and find LabVIEW for `lvai_ensure_labview`.

- Delete each `else` branch of §1.2 C; a tool whose stage-0 result was `grpcDisabled` on a
  path that matters gets a pylabview/COM route first, or the path goes.
- Remove `AixmlBackend`'s choice (pylabview only, keep `InEffect` as a constant until the
  callers are gone), `GrpcGate`, `LvaiConnection`, the protos and the three packages; the
  `RpcException` handling in `Rpc.GuardAsync`.
- CLI: rebuild `--selftest` on ActiveX/pylabview, drop `--dump-schema` and `--watch`, keep
  the others on their pylabview routes; rewrite the help text.
- Tests: fake-service tests of shared logic onto pylabview fixtures, the rest deleted; then
  remove `Grpc.AspNetCore*` from the test project.
- Settings: strip `gRPC_enabled` at start like the retired keys (`.bak` kept).
- Release-relevant: check `.csproj` and `release.yml` staging for named files (protos).

#### Stage 2 done (2026-12-21, branch `feat/remove-grpc-tools`, commits bd12691d and 192a88b1)

- 2a (bd12691d): the seams `AixmlComposer.StandIn`, `LabViewCom.StandIn` and the test helper
  `PyLabviewStandIn`; the 58 PORT tests moved onto them, 7 new route-refusal tests; one real gap
  found and closed (`lvai_open_file` over COM accepted a path in the wrong parameter). Suite
  5 702 / 5 702.
- 2b and 2c in ONE commit (192a88b1), because the backend parameter and the connection run through
  the same signatures: every `LvaiConnection` constructor parameter, every `backend` parameter and
  its `TryResolve`/`Refusal`, every NI branch, `LvaiConnection`, `PortDiscovery`, `GrpcGate`,
  `SchemaRenderer`, the protobuf half of `Json`, `Rpc.Deadline`/`CollectAsync`/`ParseJson`, the
  protos and the packages `Grpc.Net.Client`, `Google.Protobuf`, `Grpc.Tools` (server) and
  `Grpc.AspNetCore*` (tests), the CLI modes `--validate`, `--diagram`, `--corpus`, `--port`, and
  the fake service. `LabViewLauncher`/`LabViewLocator` moved to `Infra`. `FrontPanelState.Strip`
  went too: it stripped attributes for NI's converter and had no caller left.
  247 files, +2 320 / -12 458 lines. Suite 5 468 / 5 468 (LabVIEW hidden, scratch clone).
- Behaviour that changed for a user: `lvai_vis_in_memory` `context: "addon"` is always refused
  (only NI's service reached that instance; `all` is now main plus project); `pylv_status` no
  longer answers `grpcService`; `pylv_route` had no route without NI and was rebuilt on the reader
  and the composer; when several LabVIEW releases run, the "connected" instance can no longer be
  told by its gRPC port, so the version stamp asks for `--lvversion` instead.
- Measured with `--describe-tool` over every served tool: **120 tools, 366 855 bytes -> 336 405
  bytes** (-30 450, -8.3 %; -12.9 % against the 386 088 before stage 1).
- `gRPC_enabled` is stripped from the settings file at start like `aixmlBackend` (`.bak` kept);
  `--aixml-backend` and `LABVIEWMCP_AIXML_BACKEND` are accepted and ignored with a warning.
- No protos were named in `release.yml`'s staging step; one comment there mentions protobuf
  trimming and is history.

### Stage 3 - documents

- `CLAUDE.md`: gRPC rules into `docs/claude-md-archive.md`, verbatim, dated; rules that only
  distinguish backends become single-route rules.
- Served documents (`aixml-reference.md` and kin): drop the "on grpc" branches; NI-converter
  findings that explain a rule stay, marked as history.
- `docs/aixml-backends.md` rewritten as "pylabview, and what NI's service used to do".
- Release notes, MAJOR version (`docs/release-versioning.md`).

#### Stage 3 done (2026-12-21, branch `feat/remove-grpc-tools`)

- `CLAUDE.md`: every passage the removal made untrue is archived VERBATIM in
  `docs/claude-md-archive.md` ("CLAUDE.md passages before the removal of NI's gRPC service") and
  replaced by a single-route rule; the three pylabview-first/gate/two-backends rules became one,
  "NI's gRPC SERVICE IS GONE".
- `docs/aixml-backends.md` rewritten: current state first, the pylabview material, then one
  section "History: NI's gRPC service, removed 2026-12-21" holding every NI measurement. Every
  heading another file points at is still there.
- Served documents (`aixml-reference.md`, `vi-server-reference.md`, `dqmh-patterns.md`,
  `lvlib-lvclass-structure.md`), the user guides, 30 topic documents and `CONTRIBUTING.md`:
  two-backend rules made single-route, NI findings that explain a rule kept and marked as history.
  Historical documents (cold builds, archives, crash signatures, proposals) unchanged.
- The eight agent definitions and `plugin/agents/` (regenerated). The `labview-vi-editor`'s
  Phase 2 feasibility gate now proves a round trip with `lvai_generate_vi` and `projectPath` into a
  scratch path, because `lvai_validate_aixml` resolves callees only beside the AIXML file.
- Code: the tool parameters only NI's route read are gone (`viName`/`projectName` on
  `lvai_open_file`, `includeRawXml`/`closePanelAfterRun` and the helper paths on
  `lvai_run_vi_and_read_values`, the helper paths on `lvai_exec_state`, `lvai_close_active_project`,
  `lvai_create_accessors`, `lvai_add_class_method`, `lvai_set_vi_icon`, `helperDirectory`/
  `regenerateHelpers` on the icon tools, `regenerateHelper` where only NI's helper read it,
  `getNodesInfo`, `preserveName`, `verify`/`bundleDirectory`); descriptions and answer notes that
  described NI's route corrected; `lvai_check_aixml` lost `timestampValueGrpcOnly`,
  `eventTimeoutPylabviewOnly` and `nonFiniteConstantRefusedByNi`, which warned about NI only; four
  helper scripts nothing referenced deleted. Descriptions measured again: **336 405 -> 328 154
  bytes** (-8 251); 386 088 -> 328 154 over the whole removal (-15.0 %). Suite 5 462 / 5 462.
- Left (no wrong advice, only dead weight): `openVI` (the composer never opens the VI, but the
  flag still skips layout and clean-up), `maxMessages` on the describe tools, the diagrams in
  `docs/diagrams/` and the NI addon inventory `docs/lvai-internal-vis.tsv`.

#### Reviews after stage 3 (2026-12-21)

Two rounds of independent reviews (code, lost tests, docs against code, shipping; then behaviour,
run-time text, dead code) and a run of the built exe against LabVIEW found what the stages had
missed. Fixed:

- behaviour: the direct test route's placeholder fallback was dead (it waited for NI's
  `loadedSubVIs`) and fires now only when the composer refuses the SUBJECT itself;
  `pylv_route` check A searched neither the VI's folder nor its project, so every VI calling a
  sibling was routed to pylabview (reproduced, then fixed); `lvai_run_vi_as_top_level` answered
  values as text; `--ensure-labview` said READY at the splash screen; `--port` stopped the server
  (accepted and ignored now, with a warning); `lvai_add_class_method`'s pre-check kept NI's
  validator classifiers (`classWireStrictness`, `validatorFailed`) - it stops on any composer
  refusal now; a composer refusal advised `backend grpc`; `aixml_lint.py` warned on every timestamp
  and NaN; two stand-in paths carried raw control characters from a shell edit;
- dead code: `connectedPort` (LabViewContext, LabViewVersionStamp, StatusTools),
  `DataFieldNote`, `BackendRoute.OnPyLabview`, `WithBackendAsync`'s tool name, `AixmlBackend.InEffect`
  and `ServerDefault()`, `ServerSettings.ReadFlag`, `ValidationScratch`, `SearchDialog`,
  `DiagramCleanup.RunTidyConstantsAsync`, `Rpc.SplitList`/`ParseStringMap`,
  `BulkTools.UnsupportedSubVIs`, `EventFrames.Frame.NeedsRegistration`, `ExportTarget.NewFileRefusal`,
  and the scripts `lvai_run_and_read_typed.xml`, `lvbd_tidy_constants.xml`, `lvpane_probe.xml`,
  `pylv-show-dynamic-events.py`;
- text: agents, served documents, tool descriptions and answers that still advised removed
  parameters, NI's messages or NI's route; new tests for what the port had left uncovered
  (`pylv_status`, the timed helper's control names, `lvai_run_vi_as_top_level`, `pylv_route`'s
  search, the retired settings).
- Dead before this branch and left as it was: a handful of unused members (e.g.
  `LabViewContext.ForgetCurrent`, `TempTree.CopyFolder`) and scripts nothing references; the CLI
  reads `--no-tidy`, which `CommandLine` does not know (refused as an unknown flag).

#### Release notes for the next release (MAJOR: v5.0.0)

The last release with NI's gRPC service is **v4.0.2** (tag on `main` @ 87002b26); it stays
downloadable from the Releases page.

> **v5.0.0 - NI's gRPC service removed.** Every tool now runs on the bundled pylabview composer and
> reader, and reaches a running LabVIEW over ActiveX. NI's LabVIEW AI addon is no longer used.
>
> - **Removed tools (19 + `lvai_status`)**: the monitors, `lvai_discuss_file`,
>   `lvai_apply_aixml_to_vi`, `lvai_build_from_build_specification`,
>   `lvai_get_application_configuration`, `lvai_dump_schema`, the palette and info-cache search
>   tools, `lvai_log_usage_data`. Use `pylv_status` for the station check.
> - **No `backend` parameter** on any tool. `--aixml-backend` and `LABVIEWMCP_AIXML_BACKEND` are
>   accepted and ignored; `gRPC_enabled` and `aixmlBackend` are removed from the settings file at
>   start (a `.bak` is kept).
> - **Removed CLI modes**: `--selftest`, `--watch`, `--dump-schema`, `--validate`, `--diagram`,
>   `--corpus`, `--port`.
> - **Changed answers**: `lvai_vis_in_memory` refuses `context: "addon"`; `pylv_status` no longer
>   reports `grpcService`; parameters only NI's route read are gone (see the tool descriptions).
> - With several LabVIEW releases running at once, name the one to stamp with `--lvversion`.

## 3. Risks

1. **A feature with no replacement** - build specs, NI's validator diagnostics. Stage 0 decides.
2. **NI relationship** - ADR-002. A tag keeps the last gRPC release reachable.
3. **Lost coverage** - fake-service tests also exercise shared logic; move, do not delete.
4. **Plugin users with `gRPC_enabled: true`** lose tools: a MAJOR release with notes.
   The `lvai_` prefix stays; renaming tools would be the bigger break.
5. **Knowledge** - NI-converter findings explain many rules; archive them, do not delete.
6. **Hidden addon dependency** of the ActiveX route - stage 0, step 3.
