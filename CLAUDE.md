# Working in this repository

Rules that came out of building this server. Each one exists because ignoring it cost real work.
This file holds the RULES; the measurements, the history and the wrong turns behind them are in
`docs/` (the pointer after each rule) and, verbatim as of 2026-11-01 and 2026-12-19 (and the
passages the removal of NI's gRPC service changed, 2026-12-21), in `docs/claude-md-archive.md`. Read those when a rule's reason matters. Rules are stated as
measured: if a measurement contradicts one, fix the rule here, and write what it claimed before
into the topic's document in `docs/` - never here.

## Agents first

**LabVIEW work is DELEGATED to the matching `labview-*` agent, not done in the main session.**
The user's standing rule of 2026-09-27. Work directly only when the user asks for it.

| Request | Agent |
|---|---|
| a new VI | `labview-vi-generator` |
| implement a SUPPLIED VI whose front panel must be kept (exam template) | `labview-vi-generator` - pass the supplied VI; it grafts (Phase 6g) |
| change an existing VI | `labview-vi-editor` |
| a class, class hierarchy or interface | `labview-class-generator` |
| a library (`.lvlib`), its members, description and icon | `labview-class-generator` |
| unit tests (default framework) | `labview-caraya-unit-test` |
| LUnit / VI Tester tests, only when named | `labview-lunit-unit-test` / `labview-vitester-unit-test` |
| documentation | `labview-doc-generator` |
| a DQMH module or event | `labview-dqmh-module` |

The agent definitions carry rules a session working directly never reads. Relay an agent's
`NEEDS CLARIFICATION` block to the user verbatim and continue THAT agent via `SendMessage`; never
answer it on the user's behalf.

**A plugin user's main session never sees this file**: it reads `docs/orchestrator-brief.md`, the
server's MCP `instructions`. Keep that brief in step with every change to this section - and
under 3 900 characters: Claude Code keeps only the first 4096 (measured 2026-12-08).
`docs/server-instructions.md`.

**A MULTI-VI APPLICATION STARTS WITH A BUILD CONTRACT, written by the orchestrator BEFORE the first
agent** (the user's decision of 2026-11-01). `build-contract.json` in the build folder names every
VI with its path, owner, builder, connector pane and callees; `lvai_check_build_contract mode=plan`
checks it without LabVIEW and answers the build WAVES. Every builder gets the contract path and
its `builder` name, asks for its own part with `forBuilder` (never reads the whole file) and
implements against it, and `mode=verify` gates each VI before its callers rely on it.
`lvai_generate_contract_stubs` writes a stub with the contract's pane for every
called VI first, so no builder waits for another: a caller composed against a stub keeps its
link when the real VI replaces it (measured).
SPAWN ONE AGENT PER MESSAGE, one of each type first, whatever the client says about parallel agents:
in one message none reads another's prompt cache (0 of 7 against 4 of 7, +0.35 M cache write).
NO PROMPT FILES, AND NO WAIT FOR TYPEDEFS (2026-12-30): `typedefs`, `notes` and `builders` stand in the contract,
`mode=plan` answers `spawn` (agent, order, whole prompt), and ONE message starts `lvai_generate_contract_stubs` -
typedefs and stubs - with the first agent. A clean report gets no turn of its own. `docs/build-contract.md` §5a. A caller's run waits for real callees.
THE MAIN BUILDER GRAFTS BY ITSELF when `lvai_check_build_contract mode=callees` answers `ready` (its
callees real, waited for in the server), not after the last report (35 s of ATM run 28); §8b.
A type named in `typedefs` makes its terminals BOUND, in the stub too (§9a). A CLASS
MEMBER is stubbed as the member and listed in its class: name the classes in the contract's `classes` and
the same call creates them, with no project open (§9f). So is a member of an EXISTING library, or of a
class inside one (§9g); a nested library is still skipped.
Test agents are spawned WITH the builders and named, with the VIs they test, in the contract's
`testAgents` (else `forBuilder` refuses them; `writes` names their test VIs, one name once): a test VI generated against a stub keeps its link
(measured), expectations come from the spec, and the suite runs once its subject is real (§9c). The CLOSING check runs ONE
runner over all tests, not suite by suite (3.2 s against 7.4 s, 2027-01-01).
`docs/build-contract.md` §9.

**TWO OR MORE RELATED NEW VIs GO INTO ONE NEW LIBRARY** (the user's rule of 2026-11-11). A single
standalone VI stays loose; existing code is never moved into or out of a library unasked. The
orchestrator does it after the last wave (a contract `owner` naming that library before it exists
builds the VI LOOSE - stubbed, called by bare name, `ownerCreatedLater`): ONE call, `lvai_finish_build` with the contract
(2026-12-30, eleven calls and 2:15 min before; `docs/build-contract.md` §11) - project, library, folders, typedefs, runner, suite,
states, panes; classes through `alsoInLibrary`, which alone go through LabVIEW. Without a contract, by hand: `lvai_create_library` with the API VIs,
`lvai_add_to_library scope=private` for subVIs only the library calls, `lvai_move_to_folder` per
function folder (never flat), then `lvai_exec_state` over the members. EVERY VI that must keep
working - tests included - is listed in the project BEFORE the library: LabVIEW's route (any class
item) relinks only listed callers, and an unlisted caller of a class member stays broken
(`callersLeftBroken`, measured 2026-12-11: 8 Caraya test VIs, `docs/cold-build-atm-pc-oo-1.md`) and `lvai_bind_pane_typedef`
only for a typedef pane a builder reported unbound. A builder binds its own VI's pane in the file,
with no project. One whose bind answered `route: "labview"`
needed the project, so in a parallel build the builder reports it instead. The VI agents search the
PROJECT's own VIs before the palette. `docs/orchestrator-brief.md`.

**THE HOUSE RULES OF SAVED FILES ARE CHECKED WHERE A FILE IS WRITTEN, NOT AT THE END OF A BUILD**
(the user's decision of 2026-11-23). Every WRITING tool's answer gets an `audit` field when a file
it wrote breaks an ERROR rule - compiled code, automatic error handling, orphaned file (2026-11-22):
REPORT-ONLY - `ok` is never changed, a clean answer is unchanged, and a deliberately unfinished VI
is no finding (runnability is `lvai_exec_state`'s). It must help more than it disturbs; if it
disturbs, narrow it (`InlineAudit`). `lvai_audit_files` (no LabVIEW, ported from wirelint, upstream
pinned in `docs/offline-audit-evaluation.md`) is ON DEMAND - existing or foreign code, a review -
and no longer a build's closing step: what it found (3 grafted main VIs with automatic error
handling, 54 DQMH files with compiled code) is fixed at the source, and its warnings changed no
result. A build whose tools answered `deferredSourceOnly` ends with `lvai_close_active_project`
with `projectPath`, which does those strips.

**LOGIC INSIDE A DQMH MODULE KEEPS ITS STATE IN THE MODULE'S DATA CLUSTER, NEVER IN AN FGV**
(user feedback of 2026-11-12, the Hampel Soft DQMH conventions). Fields are added with
`lvai_dqmh_add_module_data` (in place - an overwritten `.ctl` leaves the library and breaks
Main.vi); a handler reads `<field> in` and writes `<field> out`, and `lvai_dqmh_place_handler`
wires both on the shift-register wire. A reply's error goes to the requester only.
`docs/dqmh-patterns.md` §12.

**THE SPEC AND A SUPPLIED PANEL ARE PREPARED ONCE, BY THE ORCHESTRATOR**: `spec.txt` and `panel.xml`
(the panel's AIXML export) in the build folder, and agents get those paths. Agents read a PDF 40
times in 94 runs (2026-11-18), about 139 k characters each time. `docs/build-contract.md` §5.

**ONE AGENT, ONE OUTPUT DIRECTORY.** Two agents in one folder overwrite each other's files. Give
each its own folder (`<project>\Tests\<ClassName>\`) and say so in its prompt.

**PARALLEL AGENTS SHARE ONE LabVIEW, SO NO AGENT MAY OPEN OR CLOSE A PROJECT OR SWAP.** A project
is global to the instance, and a close SAVES LabVIEW's copy over the `.lvproj`. Agents GENERATE; the
orchestrator opens projects and lists VIs (`lvai_add_vis_to_project`, never by hand). An agent SWAPS and
GRAFTS with `route: "file"` only (no project, 2026-12-24) and reports a `fileRouteRefused`.
Build by DEPENDENCY with NO project open, between waves too: a caller resolves its
callees BY FILE (`projectPath`/`searchDirs` on the generating call, nothing opened; issue #163),
so a builder starts as soon as ITS callees exist and are verified.
The server LOCKS each change, for as long as it takes and no longer (`ParallelCalls`, 2026-12-22):
`lvai_open_file` with a project, `lvai_close_active_project` and a graft through LabVIEW run ALONE - they wait
for the calls running, calls that arrive meanwhile wait for them, and nothing is timed. Only a wait of
45 s is refused (`projectChangeWhileParallel`, nothing done: call again). A tool's INTERNAL open or
listing takes the same lock for that moment. It cannot tell an agent from the orchestrator, so WHO may
change a project stays a rule, not a refusal. Two calls that edit ONE class or library queue for it, and so do
edits of one `.lvproj` (`OwnerTurn`, 2026-12-24: four `lvai_set_class_interfaces` at once all said `ok` and one of
four was listed). `lvai_dqmh_place_handler` and the AF hook tools still PUT OFF
their source-only strip to the next `lvai_close_active_project` with `projectPath`
(`deferredSourceOnly`) while agents are at work (an overlap in the last 60 s) - place_handler's close
under four other agents raised a modal dialog that stalled them all on 2026-11-18.
`docs/build-contract.md` §8.
Restart LabVIEW between two builds of the same application: a same-named VI of the earlier build,
still in memory, captures a bare-name `Call` in silence, and the earlier build's project left open
in the IDE - not active, so `lvai_vis_in_memory` and `lvai_close_active_project` do not see it,
only `lvai_labview_state` - made the class add of the new same-named library answer 56003
(2026-12-11, `docs/cold-build-atm-pc-oo-2.md`). A clean `lvai_vis_in_memory` is no reason to skip it.
The restart is `lvai_ensure_labview restart: "ifNeeded"` (ActiveX Quit is ignored): it quits only when LabVIEW holds something of an earlier build,
by WM_CLOSE to its frame, never a kill, refuses unsaved changes and dialogs, and starts the same
LabVIEW again. `docs/labview-state.md` §5.

## Generating LabVIEW code

**First decide what kind of thing you are looking for:**

| What you want | Construct | Where to look |
|---|---|---|
| a **whole working diagram** - state machine, producer/consumer, TDMS streaming | a shipping example to read and adapt | `lvai_example_index` |
| a computation on **data** - read a file, sort, parse, compare | primitive `Node`, or a subVI `Call` | `lvai_palette_index`; terminal names from an export |
| a **property or action of a LabVIEW object** - a VI, control, panel, project, the application | `Property Node` / `Invoke Node` | `lvai_vi_server_reference` |
| a **whole application skeleton** | an NI `.vit` template, copied to a `.vi` | `templates\Frameworks\DesignPatterns\`; `docs/labview-vit-templates.md` |
| a **VI's icon** | neither - AIXML cannot carry one | `lvai_set_vi_icon` |

"Get this VI's icon", "list a project's items", "is this VI broken" are properties and methods,
never palette functions.

**Check whether NI already built it** with `lvai_example_index`, and read the hit with
`lvai_convert_vi_to_aixml`. Do this first for anything pattern-shaped. Toolkit-only examples
(FPGA, RT) are held back unless `includeSpecialised`; the index is cached per installation and
rebuilds itself once when a folder under its trees moves - an install or update; a file replaced in place still needs
`refresh=true`. A hit may be a `.lvproj` - use
`lvai_describe_project` then. `docs/example-corpus.md`.

**Exports of installation VIs are cached** under `%USERPROFILE%\.labviewmcp\cache\aixml` (not
`%LOCALAPPDATA%`; `CacheDirectory.Root` is the authority). Your own code is never cached, because
an export depends on its subVIs too. So browsing examples is cheap - browse. The server reads
the examples into the cache in the background after a start and deletes
reader entries of older reader code (`ReaderPrewarm`; progress in `pylv_status readerPrewarm`,
coverage - warm, partial, cold - in `exportCache`). Triage several
candidates in ONE `lvai_convert_vis_to_aixml`; LabVIEW serialises the work, so fanning out
`lvai_*` calls gains nothing - except GENERATING: `lvai_generate_vis` runs independent
entries at once (12 test VIs 144 s before, 29 s now, 2026-12-17), callee listed before caller, a
class member alone. `docs/bulk-operations.md`.

**Reuse a palette VI before rebuilding anything.** Query `lvai_palette_index` first; a hit is the
design. Rebuild from primitives only when there is no hit AND the target fails to resolve, and
say which. A third-party package (OpenG, JKI, MGI) is not a reason to rebuild: name it in the
report as information and call it.

**How a `Call` target resolves - by NAME against what the installation can find:**
- A plain VI in `vi.lib`, `user.lib`, `instr.lib` or an LVAddon resolves by its bare name, with
  or without a palette entry.
- A library member needs its qualifier, `openg_picture.lvlib\3ADraw Image from File__ogtk.vi`.
  The qualifier is FLAT (no library folders). `lvai_palette_index` prints it where the `.mnu`'s
  containers or a library name the owner (`NI_AALPro.lvlib:FFT.vi`, since 2026-11-13); a BARE hit
  refused as `... is neither near the caller nor in the installation` is still a library member - get the qualifier from an export of a
  VI that calls it, or settle both spellings in one throwaway validate. Never rebuild it.
- NI Vision's `.llb` members carry NO extension: `target="IMAQ Create"`. An IMAQ Image
  (`ref{GenClassTagFlatten.IMAQImage.IMAQImage}`) is composed by the pylabview composer (NI's
  converter, removed 2026-12-21, built it as `Generic Tag Thing`). `style="Image Display"` on it
  gives NI Vision's Image Display, placed by `lvai_generate_vi` (`{LV.Control} Replace` with NI's
  `.ctl` - composing the plug-in object directly does not load). `docs/imaq-support.md`.
- **A VI inside an `.llb` is not a reason to give up** - search for it and try the call.
- **A path never resolves**, in any spelling.
- **Project-local code resolves BY FILE**: near the caller, or anywhere the project lists with
  `projectPath` on the generating call - nothing is opened (`docs/aixml-backends.md`, issue #163).
  Generate with `lvai_generate_vi`, which gates on executability. A `.ctl` is never a `Call`
  target. `docs/aixml-call-loaded-vi.md`.
- **A miss in the index is not proof that a call is illegal.**

NI's validation (removed 2026-12-21) left a scratch `LVMCP Validate.vi` (numbered `…2`, `…3`) in
memory that could not be closed; "Don't Save - All" at exit is always safe.
`docs/scratch-vis-in-memory.md`.

**A SKELETON BEFORE A LOOKUP**: `scripts/aixml-skeletons/README.md` indexes whole VIs that were
generated and run - clusters in a loop, a text file read and written, a search by
key, a record changed in place, a control group, a queue with a string case, a log appended through
a refnum, an error case, a path beside the VI. A VI agent that read the index made no lookup at all
(2026-11-18). One read replaces the lookups for every node in
it. A new one is added only after it was generated and RUN (a `Release Queue`
wired from `Obtain Queue` passed validation and execState and released the queue first).

**Look terminal names up, never guess them** (`lvai_vi_terminals`, which takes an installed VI's NAME since
2027-01-01, so nobody searches `vi.lib` for its file; or the contract's `callSkeletonsFor`). They are literal and surprising (`x > y?`). Batch every lookup into ONE call:
`lvai_aixml_reference node=` and `lvai_vi_server_reference query=` take comma-separated lists.
**Optimise the number of calls, not the cost of one** - a round trip is a model turn of about 7 s,
and model latency is several times the time spent in tools. `docs/workflow-economics.md`,
`docs/token-economy.md`. A step that is cheap for LabVIEW and expensive in turns is a tool waiting
to be written.

**DRAW WHAT A LABVIEW DEVELOPER WOULD** (user-forum feedback, 2026-11-11): a compare against 0 is
`Less Than 0?` and kin, +1/-1 is `Increment`/`Decrement` (`primitiveForConstant`); an error cluster
goes straight into `Not`/`And`/`Or` and a `stop` terminal, never via `Unbundle By Name status`
(`errorStatusUnbundled`). `lvai_generate_vi` hides every constant's LABEL (`tidyConstants`; the
text stays, so binding by label works; `labelVisible="true"` keeps one shown;
`label=` on a Constant is no attribute and is dropped in silence), shows white-space strings as codes and array constants at
full size, and EVERY CLUSTER CONSTANT AS AN ICON (the user's wish; written as
LabVIEW 2026 saves View Cluster as Icon, frame colour kept; a typedef-bound one too, 38 x 38 with the `.ctl`'s icon;
arrays not - the flag does nothing on them) - the COMPOSER does it, and writes the icon too (`--icon`, pixel-identical
to LabVIEW's Set VI Icon), so neither saves through LabVIEW. The composer writes an error constant as NI's brown icon. `docs/aixml-reference.md` §9.

**Wire a constant only where the callee marks the input `required`.** Validation enforces
`required` and says nothing about the rest. **Write `connection=` on every terminal that has a
`conIdx`: an omitted one means REQUIRED**, and a required OUTPUT breaks every caller that leaves it
unwired. `lvai_check_aixml` repairs the output case.

**AIXML values:** a backslash in `value=` is `\5C` (a raw one refuses the whole file, `Error 42`);
a line break is `&#10;`; commas inside a `value` are structure. TEXT attributes - `description`,
a `FreeLabel`'s `comment`, a structure's `label` - take a RAW comma and colon
(measured 2026-11-18); `\2C` there is only how an export spells them, not something to write. A mode attribute can change a
node's output type only together with its wiring (`Read from Text File` `readLines` needs `count`)
- copy a variant already in the state you want.

**`uid_parent` and self-named `outputs` may be left out of authored AIXML** (2026-12-20): every
tool that reads it writes `uid_parent` back from the nesting and, for an element with NO `outputs`,
the ones others read (`AixmlShorthand`, before the check and the composer). A written
attribute wins; a repeating `element` is refused (`outputsNotDerivable`). A document that leaves
nothing out is not touched. `docs/aixml-reference.md` §3, "What the server writes back".
WHAT AGENTS COPY IS WRITTEN SHORT, or the rule loses (ATM run 13: no `uid_parent` left, but 88 %
of the `outputs` still self-named, `docs/cold-build-atm-pc-oo-13.md`): skeletons, the reference's
authoring examples, agent examples, and every `<Call>` skeleton - which carries no `outputs`; the
names come apart (`outputTerminals`). Exports stay full. A test composing a skeleton directly
expands it first.

**Author AIXML by writing the file directly** - a shell eats `\3A` and `\5C`. Put NO XML comment
and no processing instruction before or inside `<VI>`: before it, the VI comes out EMPTY with
`errorCode 0` (a VI of ~3 170 bytes is empty); inside it, `Error 42`. Only after `</VI>` is ignored.
`docs/aixml-frontpanel-extension.md`.

**What validation does NOT catch - `lvai_check_aixml` does, without LabVIEW, and `lvai_generate_vi`
runs it:** a `uid_parent` naming no element (silently placed on the top-level diagram); a duplicate
`uid` (silently renumbered); a Ring or enum value outside its items, or an enum value written as a
LABEL (discarded to `0`); a `timestamp` value that is no literal - ISO 8601 or LabVIEW seconds
since 1904, which the composer writes (NI's removed converter discarded it, 2026-11-29,
`docs/aixml-reference.md` "Timestamp literals"); `uid_parent` contradicting the nesting (the NESTING
decides, in both directions); a `FreeLabel` that must be written INSIDE its loop or frame; a
class output beside a dynamic class input that is not `connection="dynamic"` itself
(`classOutputNotDynamic`: an override loads as "does not match other VIs in the method").
`uid="0"` is a sentinel LabVIEW renumbers. **Number uids from 4200**: low uids fall in LabVIEW's
reserved range and each costs a DWarn. `AixmlCheck.SafeUidBase` and `scripts/aixml_lint.py` must
agree. `docs/aixml-reference.md`, `docs/aixml-lint.md`.

**The schema is CLOSED.** `<Control>`, `<Indicator>` and `<Constant>` require `value`; a Control
needs `outputs`, an Indicator `inputs`, even unwired (`outputs="value:"`); `<VI>` requires
`description`. Write every required attribute and no undeclared one: NI's converter (removed
2026-12-21) refused the whole document for either as `Error -2628`, and agents still copy that
schema. `docs/cold-build-conveyorrig.md`.

**A property name with its category dropped KILLED LabVIEW in NI's `ConvertAIXMLToVI`**
(`read+Version Number` for `Application\3AVersion Number`). Convert and validate still refuse such
a document (`propertyNameWouldCrashLabview`). `docs/aixml-reference.md`.

**Always generate a VI into a project.** If none exists, write a minimal `.lvproj` (§2 of
`lvai_lvproj_reference`) and list the VI in it. `ConvertAIXMLToVI` cannot overwrite a VI LabVIEW
has loaded (`Error 1357`), and only `lvai_close_vi` releases it - which needs the project ACTIVE
and the VI opened THROUGH it. A generated helper runs over ActiveX in LabVIEW's MAIN instance,
not in a project's (through NI's service, removed 2026-12-21, it ran in the addon's own instance).
`docs/vi-server-reference.md`.

**Generate with `lvai_generate_vi` (or `lvai_generate_vis`), not validate-then-convert by hand.**
It validates, converts, measures the pane and the diagram size, lays out the diagram with our own
engine (`cleanUpDiagram`; never on a DQMH Main.vi) and cleans up the panel of every VI that is not
the main GUI (`cleanUpPanel` false for the main VI) - NI's Arrange FP PORTED and written into the
file (columns and rows from the connector pane, `error in`/`error out` on the
bottom row; LabVIEW's route for a VI it holds, `fileRouteSkipped`; `docs/panel-layout.md`). `ok: false` with `failedAtStep: connectorPane`
still wrote the VI. **Every answer that wrote a VI says `laidOut` at the TOP**: `false`
carries `notLaidOut.reason` - `layoutFailed`, `notAsked`, `skipped`, `openVI`, `dqmhMain`, `endedEarlier` (failed before the layout), and
`convertOnly` on a client's own `lvai_convert_aixml_to_vi` - while `ok` stays as it was. A user's
diagram with the composer's tidy and none of our layout showed why: a failed layout and a skipped
one were visible only inside a step. `docs/diagram-layout.md` §8n. `docs/bulk-operations.md`, `docs/diagram-layout.md`.

**A VI another run holds is waited for** by a run, up to 35 s (`viBusy` after that, once per call), and a scenario step says when
its value was read (`atMs`, `queuedMs`): a failed expectation READ LATE is repeated before the VI is changed
(`docs/vi-server-reference.md` "A VI in use", `docs/running-vi.md`). A `steps` scenario keeps LabVIEW to itself, 30 s at a stretch
(2026-12-30): other calls wait for it, never between two of its steps - only a BRIEF one (a state, a print, a look at the
memory, a file written) goes into a `wait` it is sure to fit in, measured, never tuned to an application (`letIn`, 2026-12-31).

**Validate, then verify by RUNNING.** Validation says nothing about behaviour. Run with
`lvai_run_vi_and_read_values`: inputs go in as text and land as the control's type (numeric,
boolean, path, string, a timestamp as ISO 8601 or LabVIEW seconds - answered as ISO UTC; an enum
by name or index; an array as a JSON array, a cluster as one in element order, or either as
LabVIEW's XML; a JSON object is refused); a value must not contain a line break. Several input sets go into ONE call (`inputSetsJson`), never one
call per set. Their expected outputs go beside them (`expectJson`, written from the spec): the server
compares, answers `ok` false and names `firstFailure` - a run that completes is not a right one.
A wiring regression that runs clean (two exchanged operands) is found by `lvai_check_wiring`
against the earlier export or the plan. `docs/wiring-check.md`. A VI that does not end runs only with `runForMs`. An event-driven VI is verified by DRIVING its events
(`signalsJson`), not by a start-up snapshot. Never report success from an empty answer.

**AN APPLICATION THAT KEEPS RUNNING IS DRIVEN WITH `lvai_running_vi`, ONE SCENARIO PER CALL**
(taken from the JorgenSteen fork, measured here 2026-11-27): `action: steps` runs start, set,
press, signal, wait, read with `expect`, and stop in one call and checks the expectations itself
(`expectations`, `firstFailure`); a failed action ends the scenario and a later `stop` still runs.
A `press` on a TOP-LEVEL LATCHED boolean is a key press - key focus, then a space bar posted to
the panel window (`pressedByKey`) - so the VI is never changed and no test copy is built; a
disabled button does not react, and a latch inside a cluster is driven by signalling the whole
cluster. The X of the panel is the step `closeBox` - never a `WM_CLOSE`, which skips `Panel Close?`. A read name may be
`Cluster.Element` or `Control@Disabled` / `@Blinking` / `@Visible` / `@Key Focus`. It works over
ActiveX in LabVIEW's main instance. `lvai_describe_vi` `booleanActions` names which booleans
latch. `docs/running-vi.md`.

**EVERY VI WE CREATE CARRIES `error in` AND `error out`, on the BOTTOM ROW of the pane** (the user's
rule of 2026-09-12):
- the input is labelled `error in`, not NI's `error in (no error)` - but a CALLEE's terminal name
  stays as that callee declares it;
- the type is `cluster{bool.status,int32.code,string.source}` on both;
- on the panel both are NI's palette objects, `vi.lib\errclust.llb\Error In 3D.ctl` and
  `Error Out 3D.ctl` (the user's rule of 2026-12-07): the pylabview composer builds every
  error-cluster Control and Indicator from them with no `ctl=` or `style` (`errClust` parts),
  `docs/aixml-reference.md` "Error clusters on the panel";
- `error out` is ONE output carrying every error path - join forks with `Merge Errors`, carry the
  chain through a loop in a SHIFT REGISTER (a For Loop tunnel indexes);
- a VI generated NEW has `error in` `required` (without `error in`: its most important input);
  `error out` and every other output `recommended` (the user's rule of 2026-10-31) - the DEFAULT:
  a `connection=` the AIXML states is kept, with a warning (issue #294, `docs/required-input-rule.md`);
- an EXTENDED or revised VI keeps every flag as it was, and the rule does not retrofit existing
  VIs unasked;
- a top-level VI with no callers is not an exception.

**Ask `lvai_connector_pane` where terminals go; never carry a map in your head.** `conIdx` is a
POSITION and its meaning depends on the pattern. A new VI gets the station's `DefaultConPane` from
`LabVIEW.ini` (4833 here) - **that file is read-only to us**. A VI naming a conIdx the default
lacks is put on a larger pattern by the generator (4834 for up to 19). **An OVERWRITTEN VI keeps its own pattern** when no `panePattern` is given
(`panePatternKept`, pylabview; the station default broke every caller with no conIdx moved,
issue #251); a change all the same is `panePatternChanged` with
`possibleCallers`. Never re-index an existing VI's terminals for the style guide: callers bind by
slot. **A class member is
authored against 4815** (class in 11, more inputs 10/9, `error in` 8, class out 3, more outputs
2/1, `error out` 0), because the class tools re-pane it. A wrong-looking pane is often the PATTERN,
not the assignment - fixing the pattern moves no terminal, but every caller is "Bad linkage to
subVI" until it is regenerated (measured 2026-12-02). A wrong assignment is fixed by
regenerating, or IN PLACE on an explicit request with `pylv_apply` `{"op":"move"}` - wrapper
`conNum`, `cons` and both pane copies, as LabVIEW's own save writes them (measured 2026-12-02).
Every caller wiring a moved terminal is BROKEN until rewired - it binds by slot. A pane code is
`((conId - 4800) << 3) | orientation`, the orientation mirrored by conPane `permutation`.
`docs/connector-pane-repair.md`.

**Every generated VI carries at least one diagram comment, POSITION-INDEPENDENT and one short sentence, 120
characters at most** ("One iteration per element of Values", never "Scale by 9/5"): the composer sizes the box
from the text (2026-12-31). What one loop iteration or one frame does goes into
the structure's `label=` (its subdiagram label). Placing comments on nodes is OPTIONAL and costs
about 30 s each (`scripts/pylv-place-labels.py`; a comment about a subVI call goes BELOW it). On
the default path, do not touch pylabview. `docs/diagram-comments.md`.

**A BLOCK DIAGRAM STAYS AROUND 1920 x 1080, AND A REPEATED OPERATION BECOMES ONE GENERIC SUBVI**
(the user's rule). It is measured: `lvai_check_aixml` answers `diagramChain` (budget 10 stages)
before generating, `lvai_generate_vi` answers `diagramSize`/`withinBudget` after. An over-budget VI
is not done; up to 3 % over (1977 x 1112) is within it for every VI (2026-12-31). Width follows the longest dependency chain - fold a SEQUENTIAL stretch into one subVI;
height follows what sits in parallel (loops with no wire between them are stacked where the diagram would be too wide).
`estimatedWidth` there reads the width from the text, within about 15 % (`docs/diagram-size.md` §7). A helper that repeats one operation takes an ARRAY and knows
nothing about the application (`Set Controls Disabled.vi`: references plus one boolean). A generated
test VI has the same budget, 10 % over allowed: about three cases per test VI. No constant decides a width: the composer
wraps a string at 400 px, breaks a formula's line at 240 px and shows of an array what fits into 480 px, and the layout sets a
too wide test's table of cases over the code before its loop (2027-01-01). `docs/diagram-size.md`.

**Control references:** a bound reference is authorable -
`<Node _name="VI Server Reference" element="<label>"/>` - so a GROUP is an array of REFERENCES,
never of names. A VI reads its own panel with `{LV.VI}` `Front Panel` -> `{LV.Panel}` `Controls[]`
and an unwired `reference`. `docs/control-reference-binding.md`.

**A producer/consumer that passes every check can still not work:** a value the consumer needs
travels WITH the command, read in the producer's event frame - never a control terminal read
beside a `Dequeue` (`controlReadBeforeWait`). Typing counts as activity where a spec has an
inactivity timeout (`Value Change` + `Update While Typing?`). `docs/cold-build-atm-agents-7.md`.

**SCRIPTED WIRES ARE ALWAYS FOLLOWED BY A LAYOUT** (the user's rule of 2026-11-12): a tool that
connects wires by VI Server scripting ends with `lvai_layout_diagram` over the VI it wired
(`cleanUpDiagram` in its answer) - `lvai_dqmh_place_handler` lays out the WHOLE Main.vi, the one
exception to the automatic clean-up leaving a DQMH Main.vi alone; a broadcast's API tester frame gets
only its own wires tidied (2026-12-16: a layout of Delacor's tester template made it worse,
`docs/dqmh-scripting.md` §10); the AF hook tools, graft,
bind-references, swap, dynamic events and class methods likewise. `docs/diagram-layout.md` §6s.
`place_handler` and the AF hook tools then make the VI SOURCE ONLY (`sourceOnly`: Delacor's and
NI's providers write compiled code; the project is closed for the pylabview strip and reopened).

**A regeneration costs the whole swap cycle** (sockets back, icon gone), so batch documentation
changes into a regeneration you make anyway.

**Everything written INTO a VI is English by default** - descriptions, terminal descriptions,
comments. A German request does not imply German text. Control NAMES stay as the caller specified.

## Calls into your own code and unit tests

**A UNIT TEST CALLS ITS SUBJECT AS A STATIC SUBVI. ALWAYS. Never through VI Server** (the user's
correction). `lvai_generate_test`, `lvai_generate_class_test` and `lvai_generate_method_test` call
the subject DIRECTLY by default - they open its project, name it in the `Call`, and fall back to
the placeholder route (`route` says which). The VI Server variant (§3c of
`docs/labview-unit-testing.md`) is a named fallback only. Cases of ONE test VI run in PARALLEL, so
a fixture a case writes cannot be shared.

**When a direct call cannot be used, `lvai_placeholder_subvi` generates the socket** - never hunt
the palette for a stand-in and never hand-write one. The clone must be EXACT (a type difference is
`Error 7, Bad Linkage`). A placeholder loses every typedef on the pane, silently: check
`typedefTerminals`/`coercionDots` and repair with `lvai_bind_typedef_constants` - so **name every
constant you wire into a generated call after the terminal it feeds**. A class inside a cluster
becomes a `path` element; bind the caller's cluster afterwards (`lvai_bind_pane_typedef`, or
`lvai_swap_subvis` with the `.ctl` as the constant's class). `docs/typedef-constants.md`.

**A DYNAMIC DISPATCH INPUT IS A REQUIRED TERMINAL**: leave it unwired and the test is `Error 1003`.
Feed it a class constant: `<Constant type="ref{UDClassInst}">`, its class taken from the Call it
feeds (also behind a `To More Specific Class`) or named with `class=`. In an EXISTING VI a `path`
constant is converted with `{LV.Constant}` `Replace` (`lvai_swap_subvis constantsJson`).
`docs/labview-unit-testing.md` §3d.

**`lvai_swap_subvis`:**
- WRITTEN INTO THE FILE by default, no LabVIEW and no project (2026-12-24): every node a socket names, wires,
  tunnels and shift registers re-typed, the pin kept. ALL swaps and constants of a VI in ONE call.
- What a type would have to pass otherwise (`typePropagates`), another pane, a held VI go to LabVIEW's Replace
  (`fileRouteSkipped`), which needs an ACTIVE project - a silent no-op outside the IDE's instance - and swaps
  ONE node per socket and call. `lvai_run_lunit_tests` leaves NO active project.
- It reaches calls and constants at ANY depth. `socketsLeft` counts swap ENTRIES still present;
  `diagramSubVis` lists nodes with repetition.
- A node already swapped carries its QUALIFIED name.
- A constant label that occurs more than once is refused - name seeds `_name`-uniquely.
- `wiringLost` is REPORTING ONLY.
- LabVIEW's route ends with `BD.Remove Bad Wires`, and `inputsLeftUnwired` names any connection that was lost.
- `pylv_apply` retarget is not a generation route (it leaves `Missing subVI`).

`docs/class-method-tooling.md`.

**A VI AT STATE 0 WITH A BROKEN-WIRE TEXT GETS REMOVE BAD WIRES BEFORE ANY REBUILD** (the user's rule).

**A tool tested against a plausible fixture is not tested** - build fixtures by unwrapping the
real artefact, and verify a fix by reproducing the original failure, not by the test written with
it.

**Caraya calls two EMPTY arrays different when one is of a typedef and the other is not**: compare with `Equal?`
(`aggregate="true"`) and assert the boolean (`docs/labview-unit-testing.md`, measured 2026-12-26).

**A Caraya failure names the case and nothing else** (`"FAIL"`); LUnit reports Expected/Actual.
The runner's `error out` 7002 means a failed suite. Write and run suites with
`lvai_generate_caraya_test_runner` and `lvai_run_caraya_tests`.

## Classes, libraries, typedefs

**Ask whether LabVIEW COMPILES the thing before writing it.** A class, its private data control,
its accessors, an interface, a library, an Actor Framework message, a typedef: each is created
through NI's own providers or VI Server, never by writing the file - `lvai_create_class`,
`lvai_create_interface`, `lvai_set_class_interfaces`, `lvai_create_accessors`,
`lvai_add_class_field`, `lvai_add_class_method`,
`lvai_create_library`, `lvai_add_to_library`, `lvai_create_message_class`, `lvai_create_typedef`.
The exceptions are measured ones: the tools' own file routes write exactly what LabVIEW's save was seen
to write (a plain typedef, a .vi/.ctl joining a class or library, and since 2026-12-24 a new class or
interface, its accessors, an override, a class's interfaces - `docs/lvclass-creation.md` §11), and nothing is
hand-written.
`docs/lvclass-creation.md`.

**Who writes the file decides whether the project may be open.** WE write `.lvproj`, `.lvclass` or
`.lvlib` directly -> the project must be CLOSED (otherwise LabVIEW's save undoes it, or crashes).
NI's API writes it -> open is fine, and the providers REQUIRE it open and active (`Error 1055`
otherwise). Keep the project CLOSED for `lvai_create_class`, `lvai_create_interface`, `lvai_create_accessors`,
`lvai_create_override` and `lvai_set_class_interfaces`; read the
`.lvproj` after every close - a close SAVES LabVIEW's in-memory copy over the file, and LabVIEW
adopts every open VI when it saves (the close's `projectPath` sweep removes ours). Every close
answers `projectRewrite`: what the save changed in the `.lvproj` (a newer LabVIEW rewrites an
older project with nothing edited) and where the file as it was is kept; `restoreProjectFile`
puts it back byte for byte, for a session that changed nothing in the project on purpose.
`docs/save-version.md` §3.

**Order:** an interface and EVERY method it declares, before the first class that implements it
(a declared method breaks every implementer until its override exists - a missing override makes
EVERY member of the class eBad, which only `lvai_exec_state` sees). An EXISTING class takes or
loses an interface with `lvai_set_class_interfaces` - never delete and recreate it for that.
An override of ANY inherited method - a parent's, an interface's, `Message.lvclass:Do.vi` - comes
from `lvai_create_override` by name. A message for an INTERFACE method comes from
`lvai_create_message_class` with the interface as `actorClassPath`.
Class -> methods -> LIBRARY -> messages: adding a class to a library after its messages
leaves every `Do.vi` eBad. Remove a library's `<Item>` BEFORE deleting its files. A VI leaves a
library with `lvai_remove_from_library`; one that another file of the project CALLS is refused
(`hasCallers`), also with the caller leaving in the same call (it left broken), and so is one that
calls a private member staying behind (`callsPrivateMembers`) - disconnecting it raised a modal save
dialog that stopped every call for 601 s (2026-11-27, `docs/library-creation.md` §7). Never write
`NI.Lib.ContainingLib` by hand. `docs/labview-actor-framework.md`.

**`lvai_add_class_method`** converts with `path` stand-ins, retypes the class terminals, adds the
member, sets wire rules and saves VI and class. It VALIDATES first and converts through only the
documented class-wire strictness. A re-run drops the class entry first and needs `projectPath`.
**A CLASS METHOD IS COMPOSED IN ONE PASS** (measured 2026-11-29): `_name="X.lvclass\3AM.vi"`,
`ref{UDClassInst}` terminals with `class="X.lvclass"` (or the `.lvclass` path) and
`connection="dynamic"`, Unbundle/Bundle By Name on the class wire, `Call`s of sibling methods, and
`<Node _name="Call Parent Class Method">` in an override - one `lvai_generate_vi` with `panePattern`
4815, into the class's folder. It writes the member's `<Item>` into the `.lvclass` itself
(`classMembership`), so no project may hold the class open. AF lifecycle overrides still come from
`lvai_create_override` + `lvai_af_add_hook`. `docs/class-method-tooling.md` §3f,
`docs/af-override-tools.md`.

**ONE CLASS NAME, ONE FILE**: a VI linking a class of one name at two paths ENDS LabVIEW on load (4 of 4,
2026-12-24); the composer refuses it. Never leave a copy of a class folder beside the original.

**A private or COMMUNITY class member must be STATIC** (LabVIEW breaks a dynamic one, 2026-12-26), and scope is set
with `lvai_set_member_scope` - community together with its `friends`, or nobody outside may call it - in the file by
default, LabVIEW enforcing `NI.LibItem.Scope`; `NI.ClassItem.MethodScope` alone does nothing
(`docs/lvclass-creation.md` §10l). Do not read `NI.ClassItem.Flags` to tell dispatch from static - read
`connection=` from `lvai_vi_terminals`. `lvai_describe_class` tells interface from class parents
by opening each link's URL.

**`Execution:State = 1` IS NOT EVIDENCE THAT A REPAIR REACHED DISK - ask the FILE, not the
session** (`pylv_extract`, the saved `.lvclass`). A `Replace` on a class member persists only with
the owning class saved in the same run, and is a silent no-op outside the IDE's instance.

**Close every refnum a provider hands back** - a leaked class refnum keeps the class in memory past
the project close, and the next child is created with NO parent and no error. Read `parent index`.
"Only a restart fixes it" is a symptom, not a diagnosis.

**Typedefs:** a NEW VI names its typedef instances in the AIXML: `ctl="<.ctl path>"` on a
`Control`, `Indicator` or `Constant` (`\5C` for backslashes), and `lvai_generate_vi` replaces each
from the `.ctl` after composing (step `controlLook`) - a BOUND instance, `TDCC` link in the file,
value and wiring kept; a typedef another library owns as well (measured 2026-11-29: a
`Shared.lvlib:Mode.ctl` control and indicator, a `Config.ctl` constant as a queue's element type,
the value through the queue). THE COMPOSER BINDS a typedef IN THE
FILE - a library's, one holding another typedef and an ARRAY of one too, constants included
(`docs/typedef-constants.md` §3e, §3f) - (holder, TDCC and VICC as LabVIEW writes them; step
`typedefsBound`), with no LabVIEW save, so a PINNED project keeps it. An ARRAY
typedef or a non-typedef `.ctl` still goes to LabVIEW's Replace (`typedefNotBound`).
`docs/aixml-reference.md`, "THE COMPOSER BINDS IT IN THE FILE". An AIXML EDIT - export, edit, `lvai_generate_vi` - keeps
them: the reader writes `ctl=` for every bound instance (from the file's TDCC
links), the replace keeps each control's description, and the VI's icon is carried over
(`keptFromPreviousVi`; `docs/in-place-edits.md` §10). An AIXML written by hand without `ctl=`
still de-links in silence - check with `pylv_extract` first. On an ARRAY
`ctl=` names the ELEMENT's typedef; a replace that changes a terminal's type now
fails the call (`failedAtStep: controlLook`). For EXISTING code,
bind with `{LV.Control}` `Replace`:
- class fields: `lvai_bind_class_fields`, after `lvai_describe_ctl` says the source IS a typedef -
  a bind against an ordinary control succeeds and binds nothing; written INTO THE `.lvclass` with
  no LabVIEW and no project by default (the private data control's data space is
  dropped, and LabVIEW derives it on load; the last Geneology entry is rewritten and `Flag1`
  moved as LabVIEW's bind does; LabVIEW's route where it holds the class, `fileRouteSkipped`,
  `docs/lvclass-creation.md` §10h);
- constants: `lvai_bind_typedef_constants` for one feeding a subVI call - written INTO THE FILE
  with no LabVIEW and no project by default (LabVIEW's helper with an active project
  where the file route refuses, `fileRouteSkipped`; a BDEx count left
  stale broke the load as "error of type 200", `docs/typedef-constants.md` §3c); any other (into
  `Bundle By Name`, a queue's element type) `lvai_swap_subvis constantsJson` with the `.ctl`;
- a VI's own pane: `lvai_bind_pane_typedef` - with the `.lvclass` for a class member - bound
  INTO THE FILE with no LabVIEW and no project by default, a class member included and its
  `.lvclass` untouched (LabVIEW's route with `projectPath` where the file route refuses;
  LabVIEW's Replace drops the
  controls' descriptions, the file route keeps them, `docs/typedef-constants.md` §3d). A
  control whose wire feeds a primitive is refused by the file route (`typePropagates`); a VI
  that is no class member then needs `projectPath`, and without one the answer is
  `projectPathNeeded` with the refusal. A BOUND pane follows its typedef: one edit of the `.ctl` then
  reaches every caller, where an unbound copy keeps the old type in silence.

A `.ctl`'s KIND - Control, Type Def, Strict Type Def - changes IN THE FILE with `lvai_set_ctl_kind`
(as LabVIEW 2026's own kind change writes it; users update on their next load;
`docs/typedef-disconnect.md` §15). Create a typedef with `lvai_create_typedef` (a plain one COMPOSED IN THE FILE with no LabVIEW, in
the project's pinned version, `docs/typedef-disconnect.md` §14; NESTED typedefs too since
2026-12-26, §14a; VI Server for a strict one and the rest, `fileRouteSkipped`; a queue,
notifier, user-event or DVR REFNUM whose element is a typedef, `docs/typedef-disconnect.md` §7a0; a class
object inside it names its `.lvclass` in `classesJson` - measured 2026-11-29 with control refnums
beside it, placed by `ctl=` and nested with no 1154, `docs/typedef-disconnect.md` §7a1). A class field
can carry a default (`double.Gain=1`) and may be a `path`, or an OBJECT - a class or an array
of it - with `lvai_add_class_field` `classFieldsJson`. `docs/typedef-disconnect.md`.
`lvai_add_class_field` writes SCALAR fields on a class of scalar fields INTO THE `.lvclass` with no
LabVIEW and no project: control, `NI.Lib.Version` and a `Geneology` entry as LabVIEW's add
writes them, and the TypeDef's `Flag1` - the type's MODIFICATION TIME, kept unchanged LabVIEW took the
grown type for the old one and built a new string field's accessor on the first field. Object fields
and the rest go to the provider (`fileRouteSkipped`). `docs/lvclass-creation.md` §10i.
A field LEAVES with `lvai_remove_class_field` (the file route writes LabVIEW's delete -
version up, a history entry mapping kept fields to their old indices - and takes the field's
accessors and Property Definition with it; a member still using the field is `fieldInUse`) and is
RENAMED with `lvai_rename_class_field` - LabVIEW's route only: LabVIEW renames the members'
Bundle/Unbundle By Name IN MEMORY, so the tool loads and SAVES them, or they load broken. A CLASS
leaves a library with `lvai_remove_from_library` (`.lvclass` items alone, through LabVIEW, members
and listed callers saved). Callers of a changed typedef keep the old type on disk (`drift`) until
`lvai_resave_callers`. `docs/lvclass-creation.md` §10j/§10k, `docs/library-creation.md` §12.

## Which interface to reach for

| what you are doing | route |
|---|---|
| create a NEW VI | AIXML (`lvai_generate_vi`) |
| edit an EXISTING VI | `lvai_edit_vi` with the edited AIXML export: the difference is written into the ORIGINAL file, everything else stays; only what it refuses (`notPatched`) is a FULL REGENERATION (`docs/in-place-edits.md` §17) |
| widen or change a numeric's type, or swap a primitive of the same shape, in EXISTING code | `lvai_set_representation`, `lvai_replace_primitive` - in place, nothing regenerated; a representation is written into the FILE by default where its wire reaches only indicators and subVI inputs - byte for byte LabVIEW's save, the pin kept - and goes to LabVIEW otherwise (`fileRouteSkipped`, `docs/in-place-edits.md` §12); a primitive likewise for a same-family pair replacing every match (Add/Subtract, Greater?/Less?, And/Exclusive Or, ...; §13) |
| a Boolean's palette look in EXISTING code (Push Button -> Vertical Slide Switch, Round LED -> Square LED) | `lvai_replace_controls` `{"control","look"}` - written into the FILE by default, as LabVIEW 2026's Replace saves it: diagram and type table byte-identical, the body's top-left kept (NOT centred, as a 2025 hand-over said), same-part colours carried; a ring or a held VI goes to LabVIEW (`fileRouteSkipped`), `docs/custom-controls.md` "Palette looks in the file" |
| a custom `.ctl`'s or a palette's look (Fuse, Silver, a folder) for EXISTING controls | `lvai_replace_controls` `ctl`/`controlStyle` - each control BUILT IN THE FILE from its `.ctl`'s object by default (issue #259), as a palette drop builds it; LabVIEW's Replace kept classic colours, widths and text modes and renamed labels, so it is the fallback only (a typedef, a constant, a held VI: `fileRouteSkipped`), `docs/custom-controls.md` "Existing VIs" |
| a terminal's required/recommended/optional in EXISTING code - ONLY when the user asks for exactly that | `pylv_apply` `{"op":"connection"}` - in place; LabVIEW reads the wrapper flag; callers named (`docs/connector-pane-repair.md`) |
| a terminal's SLOT in EXISTING code - ONLY when the user asks for exactly that | `pylv_apply` `{"op":"move"}` - in place; callers that wire a moved terminal break and are named (`docs/connector-pane-repair.md`) |
| delete ONE node of EXISTING code (a loose call, a DQMH `#CodeNeeded` leftover), or put ONE subVI or primitive into an existing wire (an error chain) | `lvai_delete_node` (`bypass` keeps the chain closed) / `lvai_insert_node` - in the FILE, every other uid, place and wire kept, the pin kept, verified from the rebuilt file and by `execState` (`docs/in-place-edits.md` §14, §15) |
| LABELS ON WIRES ("Boiler Data") - FEW AND SHORT, only where the spec or the user asks or the data cannot be told from the wire's ends (the user's rule, 2026-12-22) | `lvai_set_wire_labels` - in the FILE, all labels of a VI in one call, LAST: an AIXML regeneration loses them, a file-route layout keeps them; without `labelsJson` it lists the wires (`docs/diagram-comments.md`, "Wire labels") |
| a control's FONT - size, bold, italic, name, colour, alignment of its text, label or caption | `lvai_set_control_fonts` - in the FILE, all controls of a VI in one call, LAST (an AIXML regeneration carries no fonts); the control grows with its text as in LabVIEW; without `fontsJson` it lists the fonts (`docs/control-fonts.md`) |
| lay out an EXISTING VI or a whole project with LabVIEW taking no part (pinned save version kept, no LabVIEW needed, 82 VIs in 9 s) | `lvai_layout_diagram(s)` - the FILE route is the default; a VI LabVIEW holds goes to LabVIEW's route (`fileRouteSkipped`), `route: "file"` refuses it instead (`viInMemory`); `verify` is the load check in a RUNNING LabVIEW (`loadCheck`). A tool that scripted into the loaded VI lays it out on `route: "labview"` (`docs/diagram-layout.md` 8l) |
| handle one MORE event in an existing Event Structure - a front-panel one (`"Send": Value Change`, `<This VI>: Panel Close?`, 2026-12-16) or a user event already registered | `lvai_add_event_frame` - in place through VI Server, nothing regenerated, `docs/labview-vit-templates.md` §5 |
| coercion dots on subVI calls | `lvai_coercion_dots` reads the dots LabVIEW SAVED from the FILE by default (the composer writes them as LabVIEW does) and names each one's repair; LabVIEW's sweep where a callee changed since the save or the VI has unsaved changes (`fileRouteSkipped`), `docs/typedef-constants.md` §4a |
| a class, its private data, an accessor | NI's provider VIs through the class tools |
| a DQMH module, or a vendor toolkit under `project\` | the `lvai_dqmh_*` tools (VI Server by path, generated wrappers over LOADED scripters) |
| a property or method no tool exposes | a generated VI Server helper - the exception; say which route and why |
| `.ctl`, icon, layout, decorations, read with no LabVIEW | pylabview (`pylv_*`) |

**NI's gRPC SERVICE IS GONE** (the user's decision; removed 2026-12-21, `docs/grpc-removal-plan.md`).
Every AIXML call runs on our pylabview composer and reader; what needs a running LabVIEW goes over
ActiveX, which only ATTACHES, never starts LabVIEW. The composer writes the file version of the
LabVIEW in use. A `composerRefused` is reported with its `UNSUPPORTED` line and the step stops -
there is no other route to fall back to. `--aixml-backend` and `LABVIEWMCP_AIXML_BACKEND` are
accepted and ignored (a warning at start); `aixmlBackend`, `setDefaultDone` and `gRPC_enabled` are
stripped from an old settings file at start (`.bak` kept). That file is optional and holds only
`labviewExe`/`labviewPref` and `allowedNetworkHosts`. NI's old exports stay in the export cache
under the `grpc` key and are still served. `docs/aixml-backends.md`.
Tests put the reader, composer and ActiveX run in their hands with `PyLabviewStandIn.Use()`; no
test reaches a real LabVIEW through it.

**AN EDIT GOES INTO THE ORIGINAL FILE WITH `lvai_edit_vi`** (2026-12-27; this rule said "there is no surgical edit" until
then - NI's `lvai_apply_aixml_to_vi` changed nothing and was removed on 2026-12-21). It keeps panel, layout, icon and wires of
all that was not edited, reads the file back, and regenerates only what it refuses, saying so (`route`,
`notPatched`). **For a VI whose existing front panel must survive pass `regenerate: false`**; refused there, say so and let the
user choose. `docs/in-place-edits.md` §17. Two smaller edits are made in place through VI Server, which keep panel, layout, icon and typedef links: a numeric's representation (`lvai_set_representation`, on a
VI or a typedef `.ctl`, whose callers are backed up and saved with `projectPath`) and a primitive
of the SAME SHAPE (`lvai_replace_primitive`). Both refuse a VI that is broken before the edit; a
primitive of another shape is saved BROKEN and reported, with a backup - never repaired by
removing bad wires. `docs/in-place-edits.md`. For a SUPPLIED panel
with an empty diagram, `lvai_graft_diagram` puts a generated scaffold's diagram into it IN THE FILE - no
project, no clipboard, several at once; bound references and local variables come along, and a control an
event or reference reads names the panel's typedef (`ctl=`) in the scaffold; LabVIEW's clipboard is the
fallback (`fileRouteSkipped`; `replaceDiagram` discards existing code; `docs/keep-supplied-front-panel.md` §6m). **Graft only the main GUI**; subVIs
are regenerated. A latched button stays latched in the delivered VI. A control AIXML cannot create
(Web Browser) is reached through a `ref{LV.…}` stand-in plus `lvai_bind_control_references`.
`docs/keep-supplied-front-panel.md`.

**`lvai_convert_aixml_to_vi` answers `executable`**; an `eBad` VI is a blocker, never a caveat.

**pylabview:**
- Run the whole edit through `pylv_apply` (call it with no operations first to inspect).
- **CLOSE THE PROJECT, not the VI**, before an edit: `lvai_close_vi` leaves the project loaded and
  LabVIEW compiles it.
- `pylv_apply` strips compiled code, because stale `VICD` returns wrong results or crashes 64-bit
  LabVIEW.
- LabVIEW takes a rewritten VI of the SAME SIZE, written within about 15 s of the version it loaded,
  for that version - not in memory, no error, the OLD code runs (2026-12-15). The server moves the
  file's time on BEFORE the file is in place, never under a loaded VI (`StaleLoads`); a script of your own must do it too. `docs/labview-state.md` §6.
- `pylv_rebuild` succeeding is not verification: read the value back after LabVIEW loaded AND
  saved the VI.
- Heap text keeps LF line endings; `DefaultData` is MacRoman.
- NAMES may hold umlauts: LabVIEW stores a name in Windows-1252 and a non-ASCII path as `PTH2` in UTF-8;
  the bundle's XML holds real text for both (`name-text-*` patches), heap texts and type `Label`s stay
  MacRoman-form (`lvheap.lv_text`). Outside Windows-1252 is `nameNotCp1252`. `docs/lvclass-creation.md` §11.

`docs/pylabview-stale-compiled-code.md`.

**A BOOLEAN'S MECHANICAL ACTION AND A VI'S WINDOW BEHAVIOR ARE AUTHORED** (measured 2026-11-29): `style` names all six actions
(`switchWhenReleased`, `latchWhenReleased`, ...; `latched` is NI's Latch When Pressed), and
`<?lvmcp window behavior="modal"?>` after `</VI>` makes a dialog. An existing VI:
`lvai_set_vi_execution windowBehavior` - VI Server's write of the behavior changes nothing.
A control's state is authored too: `visible="false"`, `disabled="true"|"grayed"` on
Control/Indicator, the ddo's own objFlags (a typedef: 0x8 on the holder, disable bits on its body);
so is a CAPTION: `caption="text"` shows it and hides the label, `captionVisible="false"` keeps it
hidden - a caption part (partID 82) before the label part, a typedef holder grown to contain it;
so is a numeric's DISPLAY FORMAT: `format="%.2f"` (`%x`, `%.2p`, `%.1f VA`) is the number label's
format string, from which LabVIEW derives Format and Precision - a STRICT `ctl=` typedef takes its
`.ctl`'s on Replace (`formatKept: false`), a plain one keeps it;
so is a Boolean's, ring's, slide's or knob's PALETTE LOOK (issues #186, #325): `look="Stop Button"`,
`"Menu Ring"`, `"Tank"`, `"Knob"`, ... - the annex part's style id, from parts LabVIEW drew; a look
outside the catalogue is named by the reader (`lookNotCarried`), never dropped in silence;
so are a number's limits and scale (`limits="0,100,5"`, `scale="0,100,20,5"`) and LabVIEW's Visible Items
(`show="Digital Display"`, `hide="Plot Legend"`), `docs/aixml-reference.md` "What a control shows".
The panel WINDOW too:
`<?lvmcp window left= top= width= height= scrollBars="false"?>` beside `behavior=`, VI Server's
Panel Bounds (the content area) - the composer writes origin, pBounds, the pane's bounds, flags and
four parts (with hidden scroll bars LabVIEW sizes from part 28); `lvai_generate_vi` skips the panel
clean-up for it (Arrange FP moves and resizes the window). `docs/aixml-reference.md` §9.

**Event structures:**
- **A user event carries data and the handler reads it** - that is the DEFAULT (the user's rule);
  never a Local Variable as a substitute.
- The composer writes the event data in one go; `lvai_set_event_data_fields` sets it on a VI it
  did not write.
- **Route the registration refnum into the structure as a `<Tunnel>`**: the composer
  then wires the dynamic terminal itself, SHOWS both dynamic terminals, drops a tunnel no frame
  reads, and feeds what reads the registration after the structure from the RIGHT terminal, as
  LabVIEW code passes it on (`dynout` after `</VI>` in an export); `lvai_wire_dynamic_events` does it
  for a VI it did not write.
- A front-panel event can read the control terminal inside its own frame instead of an Event Data
  Node; a user event cannot.
- `lvai_generate_vi_with_events` registers front-panel events.
- A Timed Loop's timing is not in its export; it is set through a WIRED constant
  (`scripts/pylv-set-timedloop.py`).
- Logic inside a construct AIXML refuses goes through a subVI `Call` used as a slot.

`docs/labview-vit-templates.md`, `scripts/templates/README.md`.

**Not every working measurement becomes a tool.** A repeatable operation on the user's code is
productised (script, tool, tests, docs); a one-shot investigation of NI internals is written down.

## Projects and LabVIEW state

**`lvai_open_file`:**
- `Error 1025` means the `.lvproj` path does not exist (or uses forward slashes).
- **Check that the file exists before concluding anything about the machine.**
- `No Error` does not mean the project became active - read `projectBecameActive`. The cause is
  LabVIEW lacking the foreground; the tool retries with it fronted.
- A project with two same-named sibling folders, a file listed twice, or an item listed after a
  target's `Dependencies`/`Build Specifications` is `Error 74` on open (`projectItemOrder`, #267).
  Write a minimal project with no empty folders.

**Delacor's scripters save the project as they go;** an unsaved VI in the project folder raises a
modal `Save changes before closing?` that stops every scripted call. The DQMH tools refuse while
anything there is unsaved and answer that dialog themselves. During test runs, dismiss popping
LabVIEW dialogs yourself with the least-change button and report it.

**A modal dialog stops every scripted call into LabVIEW.** Anything that can raise one - a missing file in a
`.lvlib`, LMock's refusals, the auto-save recovery - is checked from the files first.

**A PROJECT KEPT FOR AN OLDER LabVIEW PINS ITS SAVE VERSION** (`NI.LV.All.SaveVersion`;
`lvai_describe_project` answers `saveVersion`). The composer writes the pinned version (LabVIEW
2015 at the oldest; below 2019 checked against LabVIEW's own save, not loaded) - for a VI no project lists yet the pin of the `projectPath` the call names,
else of the NEAREST folder holding a project, and `lvai_generate_vi` then skips the steps that would save through the
running LabVIEW (`savingStepsSkipped`: the clean-ups). Every tool answer gets
`saveVersionCheck` when the call saved a file NEWER than it was or than its pin - report-only,
read from the files. `lvai_save_for_previous` saves such files back in place (project CLOSED;
it does not cover `.lvlib`, `.lvclass` and `.lvproj`), and `lvai_check_links` names the
`vi.lib` links an installed target release lacks. ASSUME EVERY SAVE THROUGH LabVIEW WRITES THE
RUNNING VERSION and end such work with `lvai_save_for_previous`: `lvai_set_vi_icon` and
`lvai_layout_diagram` wrote 26.0 into a 20.0 project with the project active (2026-11-27), and
so did `lvai_set_vi_descriptions`, `lvai_swap_subvis` (LabVIEW's route) and `lvai_create_typedef` (the default
routes of `lvai_set_vi_icon`, `lvai_set_vi_descriptions` and `lvai_set_constant` write the file
and keep the pin, `lvai_set_representation`'s, `lvai_replace_primitive`'s and `lvai_create_typedef`'s file routes too, and so do `lvai_set_class_description` and `lvai_move_to_folder`
and `lvai_set_member_scope` when LabVIEW does not hold the owner, `lvai_set_owner_icon` without `applyToMembers`, `lvai_add_to_class`, `lvai_add_class_field`, `lvai_add_to_library` and `lvai_remove_from_library` likewise
(LabVIEW's route upgraded a 20.0 library to 26.0, `docs/class-icons.md` §9c), and `lvai_layout_diagram(s)` and `lvai_generate_vi`'s
`cleanUpDiagram` when LabVIEW does not hold the VI); kept the pin:
`lvai_set_representation` with `projectPath`, `lvai_bind_pane_typedef`, `lvai_create_library`,
`lvai_add_to_library`, `lvai_remove_from_library`, and `lvai_create_class` and `lvai_create_interface`
(their scratch project carries the pin). The route does not tell - `saveVersionCheck`
does, and NO `saveVersionCheck` means every file the call named or wrote is at or below its pin.
An open project does NOT keep the pin. Not measured: such files
loaded by the older LabVIEW itself - only 2026 is installed here. `docs/save-version.md`.

## When a tool call fails

`An error occurred invoking 'lvai_…'` is OUR argument-binding message; the detail is on the
server's stderr. Argument problems come back as `badArguments` data; a near-miss name is folded,
an undeclared one refused - but the Claude client DROPS undeclared keys before sending, so a tool
whose parameters are all optional guards "these arguments ask for nothing" itself. Unknown keys
inside any `casesJson`/`*Json` are refused by name. A schema `default` key makes the client demand
the argument, so defaults are folded into descriptions. **A new parameter cannot be accepted in the
session that added it**: the client fetched the tool list at session start.
`docs/tool-argument-errors.md`.

**NO CALL MAY REACH THE CLIENT'S 60 s**: past it the client drops the connection, every call in
flight fails with `Connection closed`, and a NEW server process takes over (measured 2026-11-22).
So every tool answers `stillRunning` after 50 s (`LateCalls`) with a `jobId`, and
`lvai_job_status jobId` collects it (the same call again does too - a field build of 2026-11
re-sent whole argument sets because it knew only that way; a job whose process died with no
answer is `outcomeUnknown` and is NOT run again, issue #276); jobs
go to disk (`JobStore`) so the next process can hand them out, and a server waits for its jobs
before it exits. `docs/dqmh-scripting.md` §9g.

**Write down what was measured and leave the "cannot" out** - an impossibility stated as fact stops
anyone looking again. When a description explains a mechanism, check the mechanism.

**A NETWORK PATH OUT OF A FILE IS NOT OPENED** (2026-12-16): asking whether `\\server\share\X.vi` exists
signs the user in to that server, and a project or class can name any. Open are the shares the call's
own arguments name, the active project's, and `allowedNetworkHosts` in the user's settings file - never
write that entry for them. The rest counts as missing and is listed in `networkPathsNotOpened`: show it
to the user. New code uses `File`, `Directory` and `XmlFile.Load` as they are (they are guarded), never
`System.IO.File`, `new FileInfo` or `XDocument.Load(path)`. `docs/network-paths.md`.

## When LabVIEW disappears

- Starting LabVIEW through our tools empties `LVAutoSave` first, because a recovery dialog would
  stop the service (`keepAutoSave` opts out).
- Read `labviewHealth.lastCrash` (`pylv_status`) FIRST: the newest Windows crash dump,
  `%LOCALAPPDATA%\CrashDumps\LabVIEW.exe.<pid>.dmp`, with exception, faulting module and a known
  signature. NI's log holds no crash in Windows code, and its last DWarn then passes for the cause
  (2026-12-11: a harmless "Wiring insanity" four minutes before a shell fail-fast).
- Then NI's own log, `%TEMP%\LabVIEW_32_<ver>_interactive_<user>_cur.txt` - copy it before
  restarting. Windows' Application log records such a crash only as module and offset.
- `dwarnCount` counts events. The `[Executing: …]` tag names where a warning was emitted, not what
  caused it.
- Composed helpers are cached under `%TEMP%\LabVIEWMCP\helpers-pylabview\` - do not clear that
  cache without cause.

`docs/labview-crash-signatures.md`.

## Writing things down

**Empirically derived `lvai` behaviour belongs in `docs/`, not only in the conversation.** Record
the measurement AND the symptom that led to it. Correct a document when a measurement contradicts
it, and say what the old text claimed. When a measurement contradicts a number, fix the thing that
PRODUCES the number. A rule that has to survive into a shipped build belongs here or in a served
document; `experiments/` does not ship.

## Where the knowledge lives

| Question | Document | Tool |
|---|---|---|
| Read or write AIXML | `docs/aixml-reference.md` | `lvai_aixml_reference` |
| Whole VIs to copy shapes from | `scripts/aixml-skeletons/README.md` | — |
| What validation does NOT catch; lint with no LabVIEW | `docs/aixml-reference.md`, `docs/aixml-lint.md` | `lvai_check_aixml`, `scripts/aixml_lint.py` |
| What the pylabview composer cannot build yet, ranked by use | `docs/pylabview-palette-coverage.md` | `experiments/palette-sweep/` |
| The pylabview composer and reader; which LabVIEW and INI the server uses; what NI's removed service did | `docs/aixml-backends.md` | `lvai_list_labview_installations` |
| A multi-VI build by several agents; its closing step in one call | `docs/build-contract.md` (§11) | `lvai_check_build_contract`, `lvai_finish_build` |
| Where tokens and time go | `docs/token-economy.md`, `docs/workflow-economics.md`, `docs/ideen-schneller-und-weniger-tokens.md` | — |
| Tool descriptions before shortening; this file before the rewrite | `docs/tool-descriptions-archive.md`, `docs/claude-md-archive.md` | — |
| VI Server properties and methods | `docs/vi-server-reference.md` | `lvai_vi_server_reference` |
| A graph's plots, scales, cursors (`Plot.Plot Name`, sub-object fields) | `docs/aixml-reference.md` §8, `scripts/aixml-skeletons/graph-plot-names.xml` | `lvai_vi_server_reference query=`, `lvai_check_aixml` |
| Call targets; NI examples | `docs/example-corpus.md` | `lvai_palette_index`, `lvai_example_index` |
| Terminal names; pane positions | `docs/aixml-reference.md` §2/§8 | `lvai_vi_terminals`, `lvai_connector_pane` |
| Calling loaded project code | `docs/aixml-call-loaded-vi.md` | `lvai_generate_vi` |
| Generate one or many VIs | `docs/bulk-operations.md` | `lvai_generate_vi`, `lvai_generate_vis` |
| Run a VI and read every value; drive events | `docs/vi-server-reference.md` | `lvai_run_vi_and_read_values` |
| Start a VI, drive it while it runs (press, set, read), stop it | `docs/running-vi.md` | `lvai_running_vi` |
| Is a VI broken, and why | `docs/error-list.md` | `lvai_exec_state`, `lvai_error_list` |
| Does a VI carry its plan's wiring; repair an AIXML's input wires; expected run values | `docs/wiring-check.md` | `lvai_check_wiring`, `expectJson` on `lvai_run_vi_and_read_values` |
| House rules of SAVED files, no LabVIEW; wirelint upstream version | `docs/offline-audit-evaluation.md` | `lvai_audit_files` |
| LabVIEW's outside state; VIs in memory | `docs/labview-state.md` | `lvai_labview_state`, `lvai_vis_in_memory` |
| Diagram size; layout | `docs/diagram-size.md`, `docs/diagram-layout.md` | `lvai_layout_diagram` |
| Front-panel arrangement (Clean Up Panel) in the file | `docs/panel-layout.md` | `lvai_generate_vi` `cleanUpPanel` |
| Diagram comments; labels on wires; rendering | `docs/diagram-comments.md` | `lvai_set_wire_labels`, `lvai_render_diagrams` |
| Keep a supplied front panel | `docs/keep-supplied-front-panel.md` | `lvai_graft_diagram`, `lvai_bind_control_references` |
| Custom controls; control palettes (Fuse/NXG, Silver, any folder of `.ctl`) | `docs/custom-controls.md` | `controlStyle`, AIXML `ctl=`, `lvai_replace_controls` |
| A control's font | `docs/control-fonts.md` | `lvai_set_control_fonts` |
| Control references | `docs/control-reference-binding.md` | — |
| Event structures, user events, `.vit` templates | `docs/labview-vit-templates.md`, `scripts/aixml-skeletons/user-event-two-loops.md` | `lvai_generate_vi_with_events`, `lvai_wire_dynamic_events`, `lvai_set_event_data_fields` |
| Malleable VIs | `docs/malleable-vis.md` | `lvai_make_malleable` |
| VI execution settings: reentrancy, inline, priority, ... | `docs/vi-execution-settings.md` | `lvai_set_vi_execution` |
| Icons of VIs, classes, libraries | `docs/class-icons.md` | `lvai_set_vi_icon`, `lvai_set_owner_icon`, `lvai_read_icons` |
| Classes and their private data | `docs/lvclass-creation.md` | `lvai_create_class`, `lvai_add_class_field`, `lvai_create_accessors`, `lvai_describe_class` |
| Class housekeeping: description, folders, members, access scope, VI descriptions; a control's TIP STRIP and description (`controls`; new VI: AIXML `tipStrip=`) | `docs/lvclass-creation.md` §10, §10f/§10g/§10l (file routes) | `lvai_set_class_description`, `lvai_move_to_folder`, `lvai_set_member_scope`, `lvai_add_to_class`, `lvai_set_vi_descriptions` |
| Interfaces | `docs/lvclass-interfaces.md` | `lvai_create_interface`, `lvai_set_class_interfaces` |
| Class methods | `docs/class-method-tooling.md` | `lvai_add_class_method` |
| Libraries | `docs/library-creation.md` (§8, §9, §11 file routes) | `lvai_create_library`, `lvai_add_to_library`, `lvai_remove_from_library` |
| Actor Framework; overrides | `docs/labview-actor-framework.md`, `docs/af-override-tools.md` | `lvai_create_message_class`, `lvai_create_override`, `lvai_af_add_hook` |
| Typedefs; a `.ctl`'s kind (Control, Type Def, Strict) | `docs/typedef-constants.md`, `docs/typedef-disconnect.md` (§15) | `lvai_create_typedef`, `lvai_set_ctl_kind`, `lvai_describe_ctl`, `lvai_bind_*`, `lvai_coercion_dots` |
| DQMH | `docs/dqmh-patterns.md`, `docs/dqmh-scripting.md` | `lvai_dqmh_reference`, `lvai_dqmh_*` |
| `.lvproj`, `.lvlib`, `.lvclass` structure | `docs/lvproj-structure.md`, `docs/lvlib-lvclass-structure.md` | `lvai_lvproj_reference`, `lvai_lvlib_reference` |
| Unit tests (Caraya) | `docs/labview-unit-testing.md` | `lvai_generate_test`, `lvai_generate_class_test`, `lvai_generate_method_test`, `lvai_run_caraya_tests` |
| LUnit; mocks | `docs/labview-lunit-testing.md`, `docs/labview-lmock-mocking.md` | `lvai_lunit_*`, `lvai_generate_mock_class` |
| Placeholders and swaps | `docs/labview-unit-testing.md` §3a | `lvai_placeholder_subvi`, `lvai_swap_subvis` |
| Change one constant | `docs/in-place-edits.md` §11, `docs/cold-build-typedef-gdevcon.md` §7 | `lvai_set_constant` |
| Edit an existing VI from its AIXML, the original kept | `docs/in-place-edits.md` §17 | `lvai_edit_vi` |
| Change a numeric's representation, replace a primitive, delete a node or insert one into a wire, in place | `docs/in-place-edits.md` | `lvai_set_representation`, `lvai_replace_primitive`, `lvai_delete_node`, `lvai_insert_node` |
| pylabview route and edits | `docs/pylabview-controls.md`, `docs/connector-pane-repair.md` | `pylv_route`, `pylv_apply` |
| Stale compiled code | `docs/pylabview-stale-compiled-code.md` | `pylv_apply` |
| Network streams; tag refnums; IVI in the composer | `docs/network-streams.md`, `docs/aixml-backends.md` | — |
| NI-IMAQdx and NI Vision (IMAQ) | `docs/imaq-support.md` | — |
| What cold builds found | `docs/cold-build-*.md` | — |
| Why a tool call failed with no detail | `docs/tool-argument-errors.md` | — |
| Network paths: what is opened, `allowedNetworkHosts`, `networkPathsNotOpened` | `docs/network-paths.md` | — |
| Station check; crashes | `docs/aixml-backends.md`, `docs/labview-crash-signatures.md` | `pylv_status` (`labviewHealth`) |
| The tools from a shell, one process per call (`--call`); what a later call needs goes through `SharedState`, never a static alone | `docs/cli-mode.md` | `LabVIEWMCP --call`, `--tools`, `--describe-tool`, `--brief` |
| Releases and versions | `docs/release-versioning.md` | `LabVIEWMCP --version` |
| A decimal-comma region: server, tests, helpers; the whole suite in another culture | `docs/culture-and-decimal-point.md` | `LABVIEWMCP_TEST_CULTURE` |
| Files for an older LabVIEW: a project's pinned save version; `vi.lib` links the target lacks | `docs/save-version.md` | `saveVersionCheck` on every answer, `lvai_save_for_previous`, `lvai_describe_project`, `lvai_check_links` |
| Test a branch build against LabVIEW before a client restart | `scripts/mcp_drive.py` (its header) | `python -I scripts/mcp_drive.py <exe> <calls.json>` |

The served documents are embedded in the assembly and byte-verified on every build; all of `docs\`
is copied beside the exe as well.

## The agent definitions

The `labview-*` agents in `.claude/agents/` are read at SESSION START: a change needs a client
restart. **Every agent carries `omitClaudeMd: true`** (2026-12-19; Claude Code v2.1.271 or later):
it starts WITHOUT this file - about 20 k tokens a subagent - exactly as a plugin user's agent
always has. So a rule an agent must follow belongs in its agent file or a served document, never
only here. `docs/cold-build-atm-pc-oo-10.md` §6. AN AGENT NAMES ONLY WHAT SHIPS - the exe, `scripts`, `docs`, the tools -
never `experiments`, `src` or `tests` (2026-12-25, `PluginAgentTests`; a class agent searched them for four minutes): a
shape agents lack becomes a skeleton. `docs/cold-build-atm-pc-oo-43.md` §4. `plugin/agents/` is GENERATED - run `scripts/Sync-PluginAgents.ps1`, never edit it by
hand (`PluginAgentTests` fails on drift). Keep `description:` a folded block scalar
(`description: >-`): an unquoted `: ` in it makes the agent vanish with "Agent type not found". A
tool a phase needs must be in the agent's roster, AND a phase must say when to use it. LUnit is
installed in the 32-bit tree; resolve the install root from the running process.

## Build and test

```bash
powershell -ExecutionPolicy Bypass -File build.ps1
powershell -ExecutionPolicy Bypass -File .githooks/run-tests.ps1
```

Use the second rather than a bare `dotnet test`: it stops a server running from THIS tree (which
locks the exe), and after either command the `lvai_*` tools are gone until the client restarts.

- The gate leaves out `[Trait("Category", "Interactive")]` tests - they press keys and need the
  focus, so the user's own work fails them. `-IncludeInteractive` runs them, hands off the keyboard.
- THE PRE-PUSH HOOK TESTS AS GITHUB DOES (`run-tests.ps1 -AsOnGitHub`, the user's decision of
  2026-12-16): a fresh clone of HEAD, LabVIEW hidden - only `release.yml` tests on GitHub, no pull
  request does, and v3.8.6 failed there. Tests needing LabVIEW skip in it: run the command above too.
  It ends with five calls of the built exe (`.githooks/smoke-cli.ps1`), which GitHub does not run.
- A TEST THAT ACTS ON A CLOCK (writes in steps, lets go of a file) does it on a THREAD OF ITS OWN, never after `await Task.Delay`:
  a busy GitHub runner keeps the thread pool for over a second, and three releases failed on it (v4.2.2, v4.2.4, v4.3.0).
- `dotnet` needs the per-user SDK (`%USERPROFILE%\.dotnet`) first on `PATH`; the gate finds it.
- **Never run `dotnet msbuild -t:Compile`** and never build to a redirected output path: both
  produce a DLL without embedded resources. Recovery: delete `obj`/`bin` of both projects and
  build normally, then read `build.ps1`'s whole tail.
- Never identify this repository by `.git` (a worktree's is a file); a test that shells out to
  `git` strips `GIT_*` first.
- On a dev build, `serverCommit` is the HEAD at build time: ask the DLL (`grep -a`), not the id.
- **A release tag is `vX.Y.Z`**, checked with `scripts/Assert-ReleaseTag.ps1`. **Never publish
  `build.ps1`'s output** - only the release workflow's archive. The plugin IS that archive
  unpacked. Two lists decide what ships, the `.csproj` and `release.yml`'s staging step: a file
  named individually must be added to both. `docs/release-versioning.md`.
