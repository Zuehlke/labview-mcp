# Working in this repository

Rules that came out of building this server. Each one exists because ignoring it cost real work.
This file holds the RULES; the measurements, the history and the wrong turns behind them are in
`docs/` (the pointer after each rule) and, verbatim as of 2026-11-01, in
`docs/claude-md-archive.md`. Read those when a rule's reason matters. Rules are stated as
measured: if a measurement contradicts one, fix the rule here and say what it claimed before.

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
implements against it, and `mode=verify` gates each VI before its callers rely on it. Since
2026-12-07 `lvai_generate_contract_stubs` writes a stub with the contract's pane for every
called VI first, so EVERY builder starts at once: a caller composed against a stub keeps its
link when the real VI replaces it (measured; until then the waves ran one after another and the
main-VI agent only authored its scaffold in parallel). A caller's run waits for real callees.
A terminal's `ctl` makes its stub BOUND: create the typedefs before the stubs (§9a). A CLASS
MEMBER is stubbed as the member and listed in its class since 2026-12-08: create the classes
before the stubs too, with no project open (§9f). So is a member of an EXISTING library, or of a
class inside one, the same day (§9g); a nested library is still skipped.
Test agents are spawned WITH the builders: a test VI generated against a stub keeps its link
(measured), expectations come from the spec, and the suite runs once its subject is real (§9c).
`docs/build-contract.md` §9.

**TWO OR MORE RELATED NEW VIs GO INTO ONE NEW LIBRARY** (the user's rule of 2026-11-11). A single
standalone VI stays loose; existing code is never moved into or out of a library unasked. The
orchestrator does it after the last wave (a contract `owner` naming that library before it exists
builds the VI LOOSE - stubbed, called by bare name, `ownerCreatedLater`; refused a stub until
2026-12-07): `lvai_create_library` with the API VIs,
`lvai_add_to_library scope=private` for subVIs only the library calls, `lvai_move_to_folder` per
function folder (never flat), then `lvai_exec_state` over the members. EVERY VI that must keep
working - tests included - is listed in the project BEFORE the library: LabVIEW's route (any class
item) relinks only listed callers, and an unlisted caller of a class member stays broken
(`callersLeftBroken`, measured 2026-12-11: 8 Caraya test VIs, `docs/cold-build-atm-pc-oo-1.md`) and `lvai_bind_pane_typedef`
only for a typedef pane a builder reported unbound. A builder binds its own VI's pane in the file,
with no project, since 2026-12-06; until then this rule said "a builder cannot: it needs the
project", and the orchestrator bound every such pane. One whose bind answered `route: "labview"`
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
orchestrator opens projects, SWAPS and lists VIs (`lvai_add_vis_to_project`, never by hand).
Build by DEPENDENCY with NO project open, between waves too: on pylabview a caller resolves its
callees BY FILE (`projectPath`/`searchDirs` on the generating call, nothing opened; issue #163),
so a builder starts as soon as ITS callees exist and are verified - until 2026-12-07 this said
"then one agent for the callers", and the brief had the orchestrator open the project after each
wave, which the gRPC converter needed (a callee LOADED) and the composer does not.
The server ENFORCES it: `lvai_open_file` with a project and `lvai_close_active_project` are
refused (`projectChangeWhileParallel`) while top-level tool calls overlap or overlapped in the last
60 s (`ParallelCalls`; an agent's project open crashed LabVIEW on 2026-11-11). A tool's INTERNAL close
obeys it too (`ProjectChangeRefusalFromInside`): `lvai_graft_diagram` is refused, and
`lvai_dqmh_place_handler` and the AF hook tools defer their source-only strip to the next
`lvai_close_active_project` with `projectPath` (`deferredSourceOnly`) - place_handler's close under
four other agents raised a modal dialog that stalled them all on 2026-11-18. A tool's INTERNAL
open through `projectPath` (the housekeeping tools, `lvai_set_representation`) obeys it unless
that project is ACTIVE already; an overlap made only of READ calls (`ParallelCalls.ReadOnly`:
exec_state, coercion_dots, describe_*) does not arm the window (both since 2026-11-27).
The ORCHESTRATOR's own calls count too: its Caraya run beside a builder's graft got the graft
refused three times (2026-12-11) - run a suite before a graft phase or after it.
Restart LabVIEW between two builds of the same application: a same-named VI of the earlier build,
still in memory, captures a bare-name `Call` in silence, and the earlier build's project left open
in the IDE - not active, so `lvai_vis_in_memory` and `lvai_close_active_project` do not see it,
only `lvai_labview_state` - made the class add of the new same-named library answer 56003
(2026-12-11, `docs/cold-build-atm-pc-oo-2.md`). A clean `lvai_vis_in_memory` is no reason to skip it.
The restart is `lvai_ensure_labview restart: "ifNeeded"` (since 2026-12-11; nothing could do it
before - ActiveX Quit is ignored): it quits only when LabVIEW holds something of an earlier build,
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
rebuilds itself once when a folder under its trees moves - an install or update, since 2026-12-07
(until then it needed `refresh=true` after every install); a file replaced in place still needs
`refresh=true`. A hit may be a `.lvproj` - use
`lvai_describe_project` then. `docs/example-corpus.md`.

**Exports of installation VIs are cached** under `%USERPROFILE%\.labviewmcp\cache\aixml` (not
`%LOCALAPPDATA%`; `CacheDirectory.Root` is the authority). Your own code is never cached, because
an export depends on its subVIs too. So browsing examples is cheap - browse. On the pylabview
backend the server reads the examples into the cache in the background after a start and deletes
reader entries of older reader code (`ReaderPrewarm`; progress in `pylv_status readerPrewarm`,
coverage - warm, partial, cold - in `exportCache`). Triage several
candidates in ONE `lvai_convert_vis_to_aixml`; LabVIEW serialises the work, so fanning out
`lvai_*` calls gains nothing - except GENERATING on pylabview: `lvai_generate_vis` runs independent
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
  refused as `Unsupported SubVI` is still a library member - get the qualifier from an export of a
  VI that calls it, or settle both spellings in one throwaway validate. Never rebuild it.
- NI Vision's `.llb` members carry NO extension: `target="IMAQ Create"`. An IMAQ Image
  (`ref{GenClassTagFlatten.IMAQImage.IMAQImage}`) composes only on the pylabview backend - NI's
  converter builds it as `Generic Tag Thing` and breaks the VI. `style="Image Display"` on it
  gives NI Vision's Image Display, placed by `lvai_generate_vi` (`{LV.Control} Replace` with NI's
  `.ctl` - composing the plug-in object directly does not load). `docs/imaq-support.md`.
- **A VI inside an `.llb` is not a reason to give up** - search for it and try the call.
- **A path never resolves**, in any spelling.
- **Project-local code resolves BY FILE on pylabview**: near the caller, or anywhere the project
  lists with `projectPath` on the generating call - nothing is opened (`docs/aixml-backends.md`,
  issue #163). On grpc it resolves by bare name once it is LOADED (`lvai_open_file`, through its
  project when one is active). `ValidateAIXML` still refuses it, so use `lvai_generate_vi`, which
  converts past an `Unsupported SubVI` refusal and gates on executability. A `.ctl` is never a
  `Call` target. `docs/aixml-call-loaded-vi.md`.
- **A miss in the index is not proof that a call is illegal.**

Every validation leaves a scratch `LVMCP Validate.vi` (numbered `…2`, `…3`) in memory that cannot
be closed; "Don't Save - All" at exit is always safe. `docs/scratch-vis-in-memory.md`.

**A SKELETON BEFORE A LOOKUP**: `scripts/aixml-skeletons/README.md` indexes whole VIs that were
generated on both backends and run - clusters in a loop, a text file read and written, a search by
key, a record changed in place, a control group, a queue with a string case, a log appended through
a refnum, an error case, a path beside the VI. A VI agent that read the index made no lookup at all
(2026-11-18). One read replaces the lookups for every node in
it. A new one is added only after it was generated on BOTH backends and RUN (a `Release Queue`
wired from `Obtain Queue` passed validation and execState and released the queue first).

**Look terminal names up, never guess them** (`lvai_vi_terminals`, or the contract's
`callSkeletonsFor`). They are literal and surprising (`x > y?`). Batch every lookup into ONE call:
`lvai_aixml_reference node=` and `lvai_vi_server_reference query=` take comma-separated lists.
**Optimise the number of calls, not the cost of one** - a round trip is a model turn of about 7 s,
and model latency is several times the time spent in tools. `docs/workflow-economics.md`,
`docs/token-economy.md`. A step that is cheap for LabVIEW and expensive in turns is a tool waiting
to be written.

**DRAW WHAT A LABVIEW DEVELOPER WOULD** (user-forum feedback, 2026-11-11): a compare against 0 is
`Less Than 0?` and kin, +1/-1 is `Increment`/`Decrement` (`primitiveForConstant`); an error cluster
goes straight into `Not`/`And`/`Or` and a `stop` terminal, never via `Unbundle By Name status`
(`errorStatusUnbundled`). `lvai_generate_vi` hides every constant's LABEL (`tidyConstants`; the
text stays, so binding by label works; `labelVisible="true"` keeps one shown on pylabview since
2026-12-15, `label=` on a Constant is no attribute and was dropped in silence), shows white-space strings as codes and array constants at
full size, and since 2026-12-08 EVERY CLUSTER CONSTANT AS AN ICON (the user's wish; written as
LabVIEW 2026 saves View Cluster as Icon, frame colour kept; a typedef-bound one too, 38 x 38 with the `.ctl`'s icon, since 2026-12-17 - it
stayed expanded from 2026-12-13; arrays not - the flag did nothing on them) - on pylabview the COMPOSER does it, and writes the icon too (`--icon`, pixel-identical
to LabVIEW's Set VI Icon), so neither saves through LabVIEW (2026-12-04; both were LabVIEW saves
until then). The composer writes an error constant as NI's brown icon. `docs/aixml-reference.md` §9.

**Wire a constant only where the callee marks the input `required`.** Validation enforces
`required` and says nothing about the rest. **Write `connection=` on every terminal that has a
`conIdx`: an omitted one means REQUIRED**, and a required OUTPUT breaks every caller that leaves it
unwired. `lvai_check_aixml` repairs the output case.

**AIXML values:** a backslash in `value=` is `\5C` (a raw one refuses the whole file, `Error 42`);
a line break is `&#10;`; commas inside a `value` are structure. TEXT attributes - `description`,
a `FreeLabel`'s `comment`, a structure's `label` - take a RAW comma and colon on both backends
(measured 2026-11-18); `\2C` there is only how an export spells them, not something to write. A mode attribute can change a
node's output type only together with its wiring (`Read from Text File` `readLines` needs `count`)
- copy a variant already in the state you want.

**Author AIXML by writing the file directly** - a shell eats `\3A` and `\5C`. Put NO XML comment
and no processing instruction before or inside `<VI>`: before it, the VI comes out EMPTY with
`errorCode 0` (a VI of ~3 170 bytes is empty); inside it, `Error 42`. Only after `</VI>` is ignored.
`docs/aixml-frontpanel-extension.md`.

**What validation does NOT catch - `lvai_check_aixml` does, without LabVIEW, and `lvai_generate_vi`
runs it:** a `uid_parent` naming no element (silently placed on the top-level diagram); a duplicate
`uid` (silently renumbered); a Ring or enum value outside its items, or an enum value written as a
LABEL (discarded to `0`); a `timestamp` value that is no literal - ISO 8601 or LabVIEW seconds
since 1904, which the pylabview composer writes and NI's converter discards (2026-11-29,
`docs/aixml-reference.md` "Timestamp literals"); `uid_parent` contradicting the nesting (the NESTING
decides, in both directions); a `FreeLabel` that must be written INSIDE its loop or frame; a
class output beside a dynamic class input that is not `connection="dynamic"` itself
(`classOutputNotDynamic`: an override loads as "does not match other VIs in the method").
`uid="0"` is a sentinel LabVIEW renumbers. **Number uids from 4200**: low uids fall in LabVIEW's
reserved range and each costs a DWarn. `AixmlCheck.SafeUidBase` and `scripts/aixml_lint.py` must
agree. `docs/aixml-reference.md`, `docs/aixml-lint.md`.

**The schema is CLOSED.** `<Control>`, `<Indicator>` and `<Constant>` require `value`; a Control
needs `outputs`, an Indicator `inputs`, even unwired (`outputs="value:"`); `<VI>` requires
`description`. A missing or undeclared attribute costs the whole document as `Error -2628` with
nothing written - and only `lvai_validate_aixml` names the cause (line and column); convert does
not. `docs/cold-build-conveyorrig.md`.

**A property name with its category dropped KILLS LabVIEW in `ConvertAIXMLToVI`**
(`read+Version Number` for `Application\3AVersion Number`). Convert and validate refuse such a
document before the RPC (`propertyNameWouldCrashLabview`). `docs/aixml-reference.md`.

**Always generate a VI into a project.** If none exists, write a minimal `.lvproj` (§2 of
`lvai_lvproj_reference`) and list the VI in it. `ConvertAIXMLToVI` cannot overwrite a VI LabVIEW
has loaded (`Error 1357`), and only `lvai_close_vi` releases it - which needs the project ACTIVE
and the VI opened THROUGH it. A generated helper runs in the AI addon's application instance: it
cannot see the IDE's windows, so a window measurement from it proves nothing.
`docs/vi-server-reference.md`.

**Generate with `lvai_generate_vi` (or `lvai_generate_vis`), not validate-then-convert by hand.**
It validates, converts, measures the pane and the diagram size, lays out the diagram with our own
engine (`cleanUpDiagram`; never on a DQMH Main.vi) and cleans up the panel of every VI that is not
the main GUI (`cleanUpPanel` false for the main VI) - NI's Arrange FP PORTED and written into the
file since 2026-12-06 (columns and rows from the connector pane, `error in`/`error out` on the
bottom row; LabVIEW's route for a VI it holds, `fileRouteSkipped`; `docs/panel-layout.md`). `ok: false` with `failedAtStep: connectorPane`
still wrote the VI. **Every answer that wrote a VI says `laidOut` at the TOP** (2026-12-08): `false`
carries `notLaidOut.reason` - `layoutFailed`, `notAsked`, `skipped`, `openVI`, `dqmhMain`, and
`convertOnly` on a client's own `lvai_convert_aixml_to_vi` - while `ok` stays as it was. A user's
diagram with the composer's tidy and none of our layout showed why: a failed layout and a skipped
one were visible only inside a step. `docs/diagram-layout.md` §8n. `docs/bulk-operations.md`, `docs/diagram-layout.md`.

**Validate, then verify by RUNNING.** Validation says nothing about behaviour, and for a class wire
it is STRICTER than conversion (convert writes, validate refuses). Run with
`lvai_run_vi_and_read_values`: inputs go in as text and land as the control's type (numeric,
boolean, path, string, a timestamp as ISO 8601 or LabVIEW seconds - answered as ISO UTC; an enum
by name or index; an array as a JSON array, a cluster as one in element order, or either as
LabVIEW's XML - until 2026-12-17 a JSON array of text arrived as garbage with `ok: true`, issue
#250; a JSON object is refused); a value must not contain a line break. Several input sets go into ONE call (`inputSetsJson`), never one
call per set. A VI that does not end runs only with `runForMs` - the untimed
helper blocks the whole gRPC service. An event-driven VI is verified by DRIVING its events
(`signalsJson`), not by a start-up snapshot. Never report success from an empty answer.

**AN APPLICATION THAT KEEPS RUNNING IS DRIVEN WITH `lvai_running_vi`, ONE SCENARIO PER CALL**
(taken from the JorgenSteen fork, measured here 2026-11-27): `action: steps` runs start, set,
press, signal, wait, read with `expect`, and stop in one call and checks the expectations itself
(`expectations`, `firstFailure`); a failed action ends the scenario and a later `stop` still runs.
A `press` on a TOP-LEVEL LATCHED boolean is a key press - key focus, then a space bar posted to
the panel window (`pressedByKey`) - so the VI is never changed and no test copy is built; a
disabled button does not react, and a latch inside a cluster is driven by signalling the whole
cluster. Until 2026-11-27 the tool switched the latches to switch actions in memory
(`latchedAsSwitch`, from the fork): run with the VI's project open, LabVIEW went on serving the
switched actions for that path, in silence. A read name may be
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
  error-cluster Control and Indicator from them with no `ctl=` or `style` (`errClust` parts; a
  slide switch and LED until then), `docs/aixml-reference.md` "Error clusters on the panel";
- `error out` is ONE output carrying every error path - join forks with `Merge Errors`, carry the
  chain through a loop in a SHIFT REGISTER (a For Loop tunnel indexes);
- a VI generated NEW has `error in` `required` (without `error in`: its most important input);
  `error out` and every other output `recommended` (the user's rule of 2026-10-31);
- an EXTENDED or revised VI keeps every flag as it was, and the rule does not retrofit existing
  VIs unasked;
- a top-level VI with no callers is not an exception.

**Ask `lvai_connector_pane` where terminals go; never carry a map in your head.** `conIdx` is a
POSITION and its meaning depends on the pattern. A new VI gets the station's `DefaultConPane` from
`LabVIEW.ini` (4833 here) - **that file is read-only to us**. A VI naming a conIdx the default
lacks is put on a larger pattern by the generator (4834 for up to 19). **An OVERWRITTEN VI keeps its own pattern** when no `panePattern` is given
(`panePatternKept`, pylabview, 2026-12-17; the station default until then, which broke every caller
with no conIdx moved, issue #251); a change all the same is `panePatternChanged` with
`possibleCallers`. Never re-index an existing VI's terminals for the style guide: callers bind by
slot. **A class member is
authored against 4815** (class in 11, more inputs 10/9, `error in` 8, class out 3, more outputs
2/1, `error out` 0), because the class tools re-pane it. A wrong-looking pane is often the PATTERN,
not the assignment - fixing the pattern moves no terminal, but every caller is "Bad linkage to
subVI" until it is regenerated (measured 2026-12-02). A wrong assignment is fixed by
regenerating, or IN PLACE on an explicit request with `pylv_apply` `{"op":"move"}` - wrapper
`conNum`, `cons` and both pane copies, as LabVIEW's own save writes them (measured 2026-12-02;
"moving terminals through the heap kills LabVIEW" until then: the old move never rewrote
`conNum`). Every caller wiring a moved terminal is BROKEN until rewired - it binds by slot. A pane code is
`((conId - 4800) << 3) | orientation`, the orientation mirrored by conPane `permutation` (since
2026-12-02; "the low field is not the orientation" until then). `docs/connector-pane-repair.md`.

**Every generated VI carries at least one diagram comment, POSITION-INDEPENDENT and under ~45
characters** ("One iteration per element of Values", never "Scale by 9/5"). A box does not grow,
and a longer comment is clipped in silence. What one loop iteration or one frame does goes into
the structure's `label=` (its subdiagram label). Placing comments on nodes is OPTIONAL and costs
about 30 s each (`scripts/pylv-place-labels.py`; a comment about a subVI call goes BELOW it). On
the default path, do not touch pylabview. `docs/diagram-comments.md`.

**A BLOCK DIAGRAM STAYS AROUND 1920 x 1080, AND A REPEATED OPERATION BECOMES ONE GENERIC SUBVI**
(the user's rule). It is measured: `lvai_check_aixml` answers `diagramChain` (budget 10 stages)
before generating, `lvai_generate_vi` answers `diagramSize`/`withinBudget` after. An over-budget VI
is not done. Width follows the longest dependency chain - fold a SEQUENTIAL stretch into one subVI;
height follows what sits in parallel. A helper that repeats one operation takes an ARRAY and knows
nothing about the application (`Set Controls Disabled.vi`: references plus one boolean). A generated
test VI has the same budget: about three cases per test VI. `docs/diagram-size.md`.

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
Feed it a class constant: on pylabview `<Constant type="ref{UDClassInst}">`, its class taken from
the Call it feeds (also behind a `To More Specific Class`) or named with `class=`; otherwise
authored as a `path` constant and converted with `{LV.Constant}` `Replace` AFTER the nodes
(`lvai_swap_subvis constantsJson`). `docs/labview-unit-testing.md` §3d.

**`lvai_swap_subvis`:**
- It needs an ACTIVE project - `{LV.SubVI}` `Replace` is a silent no-op outside the IDE's instance.
  `lvai_run_lunit_tests` leaves NO active project.
- It reaches calls and constants at ANY depth.
- A socket appearing on N nodes costs N calls. `socketsLeft` counts swap ENTRIES still present;
  `diagramSubVis` lists nodes with repetition.
- A node already swapped carries its QUALIFIED name.
- A constant label that occurs more than once is refused - name seeds `_name`-uniquely.
- `wiringLost` is REPORTING ONLY.
- It ends with `BD.Remove Bad Wires`, and `inputsLeftUnwired` names any connection that was lost.
- `pylv_apply` retarget is not a generation route (it leaves `Missing subVI`).

`docs/class-method-tooling.md`.

**A VI AT STATE 0 WITH A BROKEN-WIRE TEXT GETS REMOVE BAD WIRES BEFORE ANY REBUILD** (the user's rule).

**A tool tested against a plausible fixture is not tested** - build fixtures by unwrapping the
real artefact, and verify a fix by reproducing the original failure, not by the test written with
it.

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
to write (a plain typedef, a .vi/.ctl joining a class or library), and nothing is hand-written.
`docs/lvclass-creation.md`.

**Who writes the file decides whether the project may be open.** WE write `.lvproj`, `.lvclass` or
`.lvlib` directly -> the project must be CLOSED (otherwise LabVIEW's save undoes it, or crashes).
NI's API writes it -> open is fine, and the providers REQUIRE it open and active (`Error 1055`
otherwise). Close the project before any `lvai_create_class` or `lvai_create_interface`; read the
`.lvproj` after every close - a close SAVES LabVIEW's in-memory copy over the file, and LabVIEW
adopts every open VI when it saves (the close's `projectPath` sweep removes ours). Every close
answers `projectRewrite`: what the save changed in the `.lvproj` (a newer LabVIEW rewrites an
older project with nothing edited) and where the file as it was is kept; `restoreProjectFile`
puts it back byte for byte, for a session that changed nothing in the project on purpose.
`docs/save-version.md` §3.

**Order:** an interface and EVERY method it declares, before the first class that implements it
(a declared method breaks every implementer until its override exists - a missing override makes
EVERY member of the class eBad, which only `lvai_exec_state` sees). An EXISTING class takes or
loses an interface with `lvai_set_class_interfaces` (VI Server `Write Parent Interfaces`; this rule
said "the link is creation-time only" until 2026-11-27) - never delete and recreate it for that.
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
**ON pylabview A CLASS METHOD IS COMPOSED IN ONE PASS** (measured 2026-11-29; this paragraph said
`Call Parent Class Method` was not authorable until then): `_name="X.lvclass\3AM.vi"`,
`ref{UDClassInst}` terminals with `class="X.lvclass"` (or the `.lvclass` path) and
`connection="dynamic"`, Unbundle/Bundle By Name on the class wire, `Call`s of sibling methods, and
`<Node _name="Call Parent Class Method">` in an override - one `lvai_generate_vi` with `panePattern`
4815, into the class's folder. It writes the member's `<Item>` into the `.lvclass` itself
(`classMembership`), so no project may hold the class open. AF lifecycle overrides still come from
`lvai_create_override` + `lvai_af_add_hook`. `docs/class-method-tooling.md` §3f,
`docs/af-override-tools.md`.

**A private class member must be STATIC**, and scope is set through VI Server, never by editing
`NI.ClassItem.MethodScope`. Do not read `NI.ClassItem.Flags` to tell dispatch from static - read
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
the value through the queue). Until that day this rule said "AIXML cannot express a typedef
binding" and constants had no route. ON pylabview THE COMPOSER BINDS a scalar typedef outside any
library IN THE FILE (2026-12-05: holder, TDCC and VICC as LabVIEW writes them; step
`typedefsBound`), with no LabVIEW save, so a PINNED project keeps it. A library's typedef, an array,
a nested typedef or a non-typedef `.ctl` still goes to LabVIEW's Replace (`typedefNotBound`).
`docs/aixml-reference.md`, "On pylabview the composer binds it in the file". An AIXML EDIT - export, edit, `lvai_generate_vi` - keeps
them since 2026-11-29: the reader writes `ctl=` for every bound instance (from the file's TDCC
links), the replace keeps each control's description, and the VI's icon is carried over
(`keptFromPreviousVi`; `docs/in-place-edits.md` §10). An AIXML written by hand without `ctl=`
still de-links in silence - check with `pylv_extract` first. On an ARRAY control or indicator
`ctl=` names the ELEMENT's typedef (since 2026-11-30; it replaced the whole array with the scalar
typedef and answered ok on a broken VI until then); a replace that changes a terminal's type now
fails the call (`failedAtStep: controlLook`). For EXISTING code,
bind with `{LV.Control}` `Replace`:
- class fields: `lvai_bind_class_fields`, after `lvai_describe_ctl` says the source IS a typedef -
  a bind against an ordinary control succeeds and binds nothing; written INTO THE `.lvclass` with
  no LabVIEW and no project by default (2026-12-06; the private data control's data space is
  dropped, and LabVIEW derives it on load; the last Geneology entry is rewritten and `Flag1`
  moved as LabVIEW's bind does, the history kept where it cannot be read; the project open and
  active until then, and still where LabVIEW holds the class, `fileRouteSkipped`,
  `docs/lvclass-creation.md` §10h);
- constants: `lvai_bind_typedef_constants` for one feeding a subVI call - written INTO THE FILE
  with no LabVIEW and no project by default (2026-12-06; LabVIEW's helper with an active project
  until then, and still where the file route refuses, `fileRouteSkipped`; a BDEx count left
  stale broke the load as "error of type 200", `docs/typedef-constants.md` §3c); any other (into
  `Bundle By Name`, a queue's element type) `lvai_swap_subvis constantsJson` with the `.ctl`;
- a VI's own pane: `lvai_bind_pane_typedef` - with the `.lvclass` for a class member - bound
  INTO THE FILE with no LabVIEW and no project by default, a class member included and its
  `.lvclass` untouched (2026-12-06; LabVIEW's route with `projectPath` until then, and for class
  members until later that day; still where the file route refuses; LabVIEW's Replace drops the
  controls' descriptions, the file route keeps them, `docs/typedef-constants.md` §3d). A
  control whose wire feeds a primitive is refused by the file route (`typePropagates`); a VI
  that is no class member then needs `projectPath`, and without one the answer is
  `projectPathNeeded` with the refusal (2026-12-07; a bare "needs projectPath" until then). A BOUND pane follows its typedef: one edit of the `.ctl` then
  reaches every caller, where an unbound copy keeps the old type in silence.

A `.ctl`'s KIND - Control, Type Def, Strict Type Def - changes IN THE FILE with `lvai_set_ctl_kind`
(2026-12-14, as LabVIEW 2026's own kind change writes it; users update on their next load;
`docs/typedef-disconnect.md` §15). Create a typedef with `lvai_create_typedef` (a plain one COMPOSED IN THE FILE with no LabVIEW, in
the project's pinned version, since 2026-12-06, `docs/typedef-disconnect.md` §14; VI Server for a
strict one and the rest, `fileRouteSkipped`; nested typedefs in ONE run; a queue,
notifier, user-event or DVR REFNUM whose element is a typedef, `docs/typedef-disconnect.md` §7a0; a class
object inside it names its `.lvclass` in `classesJson` - measured 2026-11-29 with control refnums
beside it, placed by `ctl=` and nested with no 1154, `docs/typedef-disconnect.md` §7a1). A class field
can carry a default (`double.Gain=1`) and may be a `path`, or an OBJECT - a class or an array
of it - with `lvai_add_class_field` `classFieldsJson` (2026-11-29; it was "not authorable" until then). `docs/typedef-disconnect.md`.
`lvai_add_class_field` writes SCALAR fields on a class of scalar fields INTO THE `.lvclass` with no
LabVIEW and no project (2026-12-06): control, `NI.Lib.Version` and a `Geneology` entry as LabVIEW's add
writes them, and the TypeDef's `Flag1` - the type's MODIFICATION TIME, kept unchanged LabVIEW took the
grown type for the old one and built a new string field's accessor on the first field. Object fields
and the rest go to the provider (`fileRouteSkipped`). `docs/lvclass-creation.md` §10i.
A field LEAVES with `lvai_remove_class_field` (2026-12-15: the file route writes LabVIEW's delete -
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
| edit an EXISTING VI | `pylv_route` first; an AIXML edit is a FULL REGENERATION |
| widen or change a numeric's type, or swap a primitive of the same shape, in EXISTING code | `lvai_set_representation`, `lvai_replace_primitive` - in place, nothing regenerated; a representation is written into the FILE by default (2026-12-06; LabVIEW's route until then) where its wire reaches only indicators and subVI inputs - byte for byte LabVIEW's save, the pin kept - and goes to LabVIEW otherwise (`fileRouteSkipped`, `docs/in-place-edits.md` §12); a primitive likewise for a same-family pair replacing every match (Add/Subtract, Greater?/Less?, And/Exclusive Or, ...; §13) |
| a Boolean's palette look in EXISTING code (Push Button -> Vertical Slide Switch, Round LED -> Square LED) | `lvai_replace_controls` `{"control","look"}` - written into the FILE by default (2026-12-14), as LabVIEW 2026's Replace saves it: diagram and type table byte-identical, the body's top-left kept (NOT centred, as a 2025 hand-over said), same-part colours carried; a ring or a held VI goes to LabVIEW (`fileRouteSkipped`), `docs/custom-controls.md` "Palette looks in the file" |
| a custom `.ctl`'s or a palette's look (Fuse, Silver, a folder) for EXISTING controls | `lvai_replace_controls` `ctl`/`controlStyle` - each control BUILT IN THE FILE from its `.ctl`'s object by default (2026-12-18, issue #259), as a palette drop builds it; LabVIEW's Replace kept classic colours, widths and text modes and renamed labels, so it is the fallback only (a typedef, a constant, a held VI: `fileRouteSkipped`), `docs/custom-controls.md` "Existing VIs" |
| a terminal's required/recommended/optional in EXISTING code - ONLY when the user asks for exactly that | `pylv_apply` `{"op":"connection"}` - in place; LabVIEW reads the wrapper flag; callers named (`docs/connector-pane-repair.md`) |
| a terminal's SLOT in EXISTING code - ONLY when the user asks for exactly that | `pylv_apply` `{"op":"move"}` - in place; callers that wire a moved terminal break and are named (`docs/connector-pane-repair.md`) |
| delete ONE node of EXISTING code (a loose call, a DQMH `#CodeNeeded` leftover), or put ONE subVI or primitive into an existing wire (an error chain) | `lvai_delete_node` (`bypass` keeps the chain closed) / `lvai_insert_node` - in the FILE, every other uid, place and wire kept, the pin kept, verified from the rebuilt file and by `execState` (2026-12-15; until then only a whole-diagram graft did either, `docs/in-place-edits.md` §14, §15) |
| lay out an EXISTING VI or a whole project with LabVIEW taking no part (pinned save version kept, no LabVIEW needed, 82 VIs in 9 s) | `lvai_layout_diagram(s)` - the FILE route is the default since 2026-12-05 (it was LabVIEW's until then); a VI LabVIEW holds goes to LabVIEW's route (`fileRouteSkipped`), `route: "file"` refuses it instead (`viInMemory`); `verify` is the load check in a RUNNING LabVIEW (`loadCheck`). A tool that scripted into the loaded VI lays it out on `route: "labview"` (`docs/diagram-layout.md` 8l) |
| handle one MORE event in an existing Event Structure - a front-panel one (`"Send": Value Change`, `<This VI>: Panel Close?`, 2026-12-16) or a user event already registered | `lvai_add_event_frame` - in place through VI Server, nothing regenerated, `docs/labview-vit-templates.md` §5 |
| coercion dots on subVI calls | `lvai_coercion_dots` reads the dots LabVIEW SAVED from the FILE by default (the composer writes them as LabVIEW does, since 2026-12-05) and names each one's repair; LabVIEW's sweep where a callee changed since the save or the VI has unsaved changes (`fileRouteSkipped`), `docs/typedef-constants.md` §4a |
| a class, its private data, an accessor | NI's provider VIs through the class tools |
| a DQMH module, or a vendor toolkit under `project\` | the `lvai_dqmh_*` tools (VI Server by path, generated wrappers over LOADED scripters) |
| a property or method no RPC exposes | a generated VI Server helper - the exception; say which route and why |
| `.ctl`, icon, layout, decorations, read with no LabVIEW | pylabview (`pylv_*`) |

**PYLABVIEW FIRST; gRPC IS BEING PHASED OUT** (the user's decision of 2026-11-24). Work looks at
the pylabview backend; NI's gRPC service is not to be supported in the medium term. No compromise
for gRPC's sake: when an architecture or performance decision has to choose, pylabview wins, and a
feature is not held back because gRPC cannot do it (LVOOP class property nodes, issue #153, exist
only there). gRPC code is not removed unasked - it is no longer invested in.
**NI's SERVICE IS USED ONLY WHEN THE USER ASKS FOR IT** (the user's decision of 2026-11-27): no
tool, agent or message switches to `backend: "grpc"` on its own or advises it. A `composerRefused`
is reported with its `UNSUPPORTED` line and the step stops; until that day every agent repeated
such a call once on grpc and several tool messages advised it. `docs/aixml-backends.md`.
**AND IT IS DISABLED UNLESS THE USER'S SETTINGS FILE SAYS `"gRPC_enabled": true`** (the user's
decision of 2026-12-04; absent means false). The entry permits grpc and selects nothing: disabled,
`backend: "grpc"`, the flag and the variable are all refused (`grpcDisabled`), and so is every
tool that is NI's service (`GrpcGate`). Until that day a prompt could switch a call to grpc. Never
write the entry for the user.

**The AIXML tools have two backends**, NI's gRPC service and our pylabview composer, chosen by
the call's `backend`, `--aixml-backend` or `LABVIEWMCP_AIXML_BACKEND`; with none of them,
**pylabview** (the user's decision of 2026-11-05; it was grpc, pylabview only below LabVIEW 2026) -
ALWAYS, for a tool's internal calls too (the user's rule of 2026-11-22; they fell back to grpc
before). A test against the fake gRPC service says so with `FakeGrpcBackend.Use()`.
`"aixmlBackend"` in `%USERPROFILE%\.labviewmcp\settings.json` chooses NOTHING any more (removed
2026-11-17; the server strips both retired keys from an old file at start, `.bak` kept); that
file is optional and holds only `labviewExe`/`labviewPref`, `gRPC_enabled` and `allowedNetworkHosts`. The composer writes the file version of the LabVIEW in use. What needs a running LabVIEW goes over ActiveX there, which
only ATTACHES, never starts LabVIEW. Pass `backend` only when you mean it.
`docs/aixml-backends.md`.

**`lvai_apply_aixml_to_vi` IS NOT CALLED. EVER - unless the user asks for it by name.** It answers
`errorCode 0` and changes nothing. So an edit is a full regeneration, and **a VI whose existing
front panel must survive cannot be edited**: say so and let the user choose - EXCEPT two edits
made in place through VI Server, which keep panel, layout, icon and typedef links (this rule
named no exception until 2026-11-27): a numeric's representation (`lvai_set_representation`, on a
VI or a typedef `.ctl`, whose callers are backed up and saved with `projectPath`) and a primitive
of the SAME SHAPE (`lvai_replace_primitive`). Both refuse a VI that is broken before the edit; a
primitive of another shape is saved BROKEN and reported, with a backup - never repaired by
removing bad wires. `docs/in-place-edits.md`. For a SUPPLIED panel
with an empty diagram, `lvai_graft_diagram` grafts a generated scaffold into it (system clipboard:
one graft at a time; `replaceDiagram` discards existing code). **Graft only the main GUI**; subVIs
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
  file's time on (`StaleLoads`); a script of your own must do it too. `docs/labview-state.md` §6.
- `pylv_rebuild` succeeding is not verification: read the value back after LabVIEW loaded AND
  saved the VI.
- Heap text keeps LF line endings; `DefaultData` is MacRoman.

`docs/pylabview-stale-compiled-code.md`.

**A BOOLEAN'S MECHANICAL ACTION AND A VI'S WINDOW BEHAVIOR ARE AUTHORED** (measured 2026-11-29;
"AIXML cannot carry them" until then): `style` names all six actions on pylabview
(`switchWhenReleased`, `latchWhenReleased`, ...; `latched` is NI's Latch When Pressed), and
`<?lvmcp window behavior="modal"?>` after `</VI>` makes a dialog. An existing VI:
`lvai_set_vi_execution windowBehavior` - VI Server's write of the behavior changes nothing.
A control's state is authored too (2026-12-01): `visible="false"`, `disabled="true"|"grayed"` on
Control/Indicator, the ddo's own objFlags (a typedef: 0x8 on the holder, disable bits on its body);
so is a CAPTION: `caption="text"` shows it and hides the label, `captionVisible="false"` keeps it
hidden - a caption part (partID 82) before the label part, a typedef holder grown to contain it;
so is a numeric's DISPLAY FORMAT: `format="%.2f"` (`%x`, `%.2p`, `%.1f VA`) is the number label's
format string, from which LabVIEW derives Format and Precision - a STRICT `ctl=` typedef takes its
`.ctl`'s on Replace (`formatKept: false`), a plain one keeps it;
so is a Boolean's or ring's PALETTE LOOK (2026-12-08, issue #186): `look="Stop Button"`,
`"Menu Ring"`, `"Round LED"`, ... - the annex part's style id, from parts LabVIEW drew; a look
outside the catalogue is named by the reader (`lookNotCarried`), never dropped in silence;
stripped and reported on grpc (`frontPanelStateIgnored`). The panel WINDOW too (2026-12-01):
`<?lvmcp window left= top= width= height= scrollBars="false"?>` beside `behavior=`, VI Server's
Panel Bounds (the content area) - the composer writes origin, pBounds, the pane's bounds, flags and
four parts (with hidden scroll bars LabVIEW sizes from part 28); `lvai_generate_vi` skips the panel
clean-up for it (Arrange FP moves and resizes the window); ignored and reported on grpc
(`windowTrailerIgnored`). `docs/aixml-reference.md` §9.

**Event structures:**
- **A user event carries data and the handler reads it** - that is the DEFAULT (the user's rule);
  never a Local Variable as a substitute.
- On grpc: a labelled placeholder constant into a prim input, then `lvai_set_event_data_fields`.
  On pylabview the composer writes it in one go.
- **Route the registration refnum into the structure as a `<Tunnel>`**: on pylabview the composer
  then wires the dynamic terminal itself, SHOWS both dynamic terminals, drops a tunnel no frame
  reads, and feeds what reads the registration after the structure from the RIGHT terminal, as
  LabVIEW code passes it on (`dynout` after `</VI>` in an export); `lvai_wire_dynamic_events` does it
  for a VI it did not write (until 2026-12-13 this rule named only the tool).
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
- A project with two same-named sibling folders, or a file listed twice, is `Error 74` on open.
  Write a minimal project with no empty folders.

**Delacor's scripters save the project as they go;** an unsaved VI in the project folder raises a
modal `Save changes before closing?` that stops the gRPC service. The DQMH tools refuse while
anything there is unsaved and answer that dialog themselves. During test runs, dismiss popping
LabVIEW dialogs yourself with the least-change button and report it.

**A modal dialog stops the whole gRPC service.** Anything that can raise one - a missing file in a
`.lvlib`, LMock's refusals, the auto-save recovery - is checked from the files first.

**A PROJECT KEPT FOR AN OLDER LabVIEW PINS ITS SAVE VERSION** (`NI.LV.All.SaveVersion`;
`lvai_describe_project` answers `saveVersion`). The composer writes the pinned version (LabVIEW
2015 at the oldest, 2019 until 2026-12-07; below 2019 checked against LabVIEW's own save, not loaded) - for a VI no project lists yet the pin of the `projectPath` the call names,
else of the NEAREST folder holding a project (since 2026-11-30; a VI generated before the
orchestrator listed it came out in the running version until then) and `lvai_generate_vi` then skips the steps that would save through the
running LabVIEW (`savingStepsSkipped`: the clean-ups; on grpc also tidy and icon, which the
composer writes itself since 2026-12-04). Every tool answer gets
`saveVersionCheck` when the call saved a file NEWER than it was or than its pin - report-only,
read from the files. `lvai_save_for_previous` saves such files back in place (project CLOSED;
it does not cover `.lvlib`, `.lvclass` and `.lvproj`), and `lvai_check_links` names the
`vi.lib` links an installed target release lacks. ASSUME EVERY SAVE THROUGH LabVIEW WRITES THE
RUNNING VERSION and end such work with `lvai_save_for_previous`: `lvai_set_vi_icon` and
`lvai_layout_diagram` wrote 26.0 into a 20.0 project with the project active (2026-11-27), and
so did `lvai_set_vi_descriptions`, `lvai_swap_subvis` and `lvai_create_typedef` (the default
routes of `lvai_set_vi_icon`, `lvai_set_vi_descriptions` and `lvai_set_constant` write the file
since 2026-12-05 and keep the pin, `lvai_set_representation`'s, `lvai_replace_primitive`'s and `lvai_create_typedef`'s file routes since 2026-12-06, and so do `lvai_set_class_description` and `lvai_move_to_folder`
when LabVIEW does not hold the owner, `lvai_set_owner_icon` without `applyToMembers`, `lvai_add_to_class`, `lvai_add_class_field`, `lvai_add_to_library` and `lvai_remove_from_library` likewise
(2026-12-06; LabVIEW's route upgraded a 20.0 library to 26.0, `docs/class-icons.md` §9c), and `lvai_layout_diagram(s)` and `lvai_generate_vi`'s
`cleanUpDiagram` when LabVIEW does not hold the VI); kept the pin:
`lvai_set_representation` with `projectPath`, `lvai_bind_pane_typedef`, `lvai_create_library`,
`lvai_add_to_library`, `lvai_remove_from_library`, and `lvai_create_class` and `lvai_create_interface`
since 2026-12-07 (their scratch project carries the pin; a class created into a 25.0 project came
out 26.0 until then, and LabVIEW 2025 refused it with 0x465). The route does not tell - `saveVersionCheck`
does, and NO `saveVersionCheck` means every file the call named or wrote is at or below its pin.
This rule said until that day that a save in the project's instance keeps it, which an agent
read as "project open is enough". Not measured: such files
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
re-sent whole argument sets because it knew only that way); jobs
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
- The gRPC service logs separately, under `%ProgramData%\National Instruments\AIAssistants\Logs`
  (newest file).
- `dwarnCount` counts events. The `[Executing: …]` tag names where a warning was emitted, not what
  caused it.
- Validation is not risk-free: helpers are validated once and cached under
  `%TEMP%\LabVIEWMCP\helpers\` - do not clear that cache without cause.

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
| AIXML without NI's service; which LabVIEW and INI the server uses | `docs/aixml-backends.md` | `backend`, `lvai_list_labview_installations` |
| A multi-VI build by several agents | `docs/build-contract.md` | `lvai_check_build_contract` |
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
| House rules of SAVED files, no LabVIEW; wirelint upstream version | `docs/offline-audit-evaluation.md` | `lvai_audit_files` |
| LabVIEW's outside state; VIs in memory | `docs/labview-state.md` | `lvai_labview_state`, `lvai_vis_in_memory` |
| Diagram size; layout | `docs/diagram-size.md`, `docs/diagram-layout.md` | `lvai_layout_diagram` |
| Front-panel arrangement (Clean Up Panel) in the file | `docs/panel-layout.md` | `lvai_generate_vi` `cleanUpPanel` |
| Diagram comments; rendering | `docs/diagram-comments.md` | `lvai_render_diagrams` |
| Keep a supplied front panel | `docs/keep-supplied-front-panel.md` | `lvai_graft_diagram`, `lvai_bind_control_references` |
| Custom controls; control palettes (Fuse/NXG, Silver, any folder of `.ctl`) | `docs/custom-controls.md` | `controlStyle`, AIXML `ctl=`, `lvai_replace_controls` |
| Control references | `docs/control-reference-binding.md` | — |
| Event structures, user events, `.vit` templates | `docs/labview-vit-templates.md`, `scripts/aixml-skeletons/user-event-two-loops.md` | `lvai_generate_vi_with_events`, `lvai_wire_dynamic_events`, `lvai_set_event_data_fields` |
| Malleable VIs | `docs/malleable-vis.md` | `lvai_make_malleable` |
| VI execution settings: reentrancy, inline, priority, ... | `docs/vi-execution-settings.md` | `lvai_set_vi_execution` |
| Icons of VIs, classes, libraries | `docs/class-icons.md` | `lvai_set_vi_icon`, `lvai_set_owner_icon`, `lvai_read_icons` |
| Classes and their private data | `docs/lvclass-creation.md` | `lvai_create_class`, `lvai_add_class_field`, `lvai_create_accessors`, `lvai_describe_class` |
| Class housekeeping: description, folders, members, VI descriptions | `docs/lvclass-creation.md` §10, §10f/§10g (file routes) | `lvai_set_class_description`, `lvai_move_to_folder`, `lvai_add_to_class`, `lvai_set_vi_descriptions` |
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
| Change a numeric's representation, replace a primitive, delete a node or insert one into a wire, in place | `docs/in-place-edits.md` | `lvai_set_representation`, `lvai_replace_primitive`, `lvai_delete_node`, `lvai_insert_node` |
| pylabview route and edits | `docs/pylabview-controls.md`, `docs/connector-pane-repair.md` | `pylv_route`, `pylv_apply` |
| Stale compiled code | `docs/pylabview-stale-compiled-code.md` | `pylv_apply` |
| Network streams; tag refnums; IVI on pylabview | `docs/network-streams.md`, `docs/aixml-backends.md` | — |
| NI-IMAQdx and NI Vision (IMAQ) | `docs/imaq-support.md` | — |
| What cold builds found | `docs/cold-build-*.md` | — |
| Why a tool call failed with no detail | `docs/tool-argument-errors.md` | — |
| Network paths: what is opened, `allowedNetworkHosts`, `networkPathsNotOpened` | `docs/network-paths.md` | — |
| Station check; crashes | `docs/aixml-backends.md`, `docs/labview-crash-signatures.md` | `pylv_status` (`labviewHealth`), `lvai_status` (`backend: "grpc"` for NI's service) |
| The tools from a shell, one process per call (`--call`); what a later call needs goes through `SharedState`, never a static alone | `docs/cli-mode.md` | `LabVIEWMCP --call`, `--tools`, `--describe-tool`, `--brief` |
| Releases and versions | `docs/release-versioning.md` | `LabVIEWMCP --version` |
| A decimal-comma region: server, tests, helpers; the whole suite in another culture | `docs/culture-and-decimal-point.md` | `LABVIEWMCP_TEST_CULTURE` |
| Files for an older LabVIEW: a project's pinned save version; `vi.lib` links the target lacks | `docs/save-version.md` | `saveVersionCheck` on every answer, `lvai_save_for_previous`, `lvai_describe_project`, `lvai_check_links` |
| Test a branch build against LabVIEW before a client restart | `scripts/mcp_drive.py` (its header) | `python -I scripts/mcp_drive.py <exe> <calls.json>` |

The served documents are embedded in the assembly and byte-verified on every build; all of `docs\`
is copied beside the exe as well.

## The agent definitions

The `labview-*` agents in `.claude/agents/` are read at SESSION START: a change needs a client
restart. `plugin/agents/` is GENERATED - run `scripts/Sync-PluginAgents.ps1`, never edit it by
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
