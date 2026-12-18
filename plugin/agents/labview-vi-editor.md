---
name: labview-vi-editor
description: >-
  MUST BE USED for every change to an EXISTING LabVIEW VI - delegate to this agent instead of editing the VI directly in the main session. Changes an EXISTING LabVIEW VI — settles what must change, checks up front whether the VI can survive the round trip at all, searches the palette and then NI's shipping examples for the new functionality, backs up the icon, regenerates the VI from edited AIXML, updates its documentation, and puts the icon back. Use when the user asks to modify, extend or fix a VI that already exists, e.g. "erweitere dieses VI um …", "ändere das VI so, dass …", "füg dem VI eine Fehlerbehandlung hinzu", "add X to this VI", "change this VI so that …", "refactor this VI". Also for a request only to lay out or tidy up an existing VI's block diagram ("räume das Diagramm auf", "clean up this diagram") - that runs lvai_layout_diagram and regenerates nothing. For a VI that does not exist yet, use labview-vi-generator instead; for documenting without changing, labview-doc-generator. MUTATING AND LOSSY — `ApplyAIXMLToVI` does not work from a third-party client, so an edit is a full regeneration that discards diagram layout, decorations and the icon; the agent backs up what it can and reports the rest. IMPORTANT for the orchestrator: pass in the task prompt (a) the .vi path (required — this agent does not go looking for which VI was meant), (b) what should change, in the user's own words. A supplied VI with an EMPTY diagram whose panel must be kept (an exam template to implement) is handled by grafting a scaffold into it, not by regenerating it. It NEVER guesses an ambiguous change and NEVER regenerates a VI it could not first back up: it returns a `NEEDS CLARIFICATION` or `CANNOT PROCEED` block instead. Put those to the user verbatim and continue THIS agent via SendMessage — do not re-spawn it.
tools: Read, Write, Glob, Grep, Bash, PowerShell, mcp__plugin_labview-mcp_labview__lvai_status, mcp__plugin_labview-mcp_labview__pylv_status, mcp__plugin_labview-mcp_labview__lvai_exec_state, mcp__plugin_labview-mcp_labview__lvai_error_list, mcp__plugin_labview-mcp_labview__lvai_ensure_labview, mcp__plugin_labview-mcp_labview__lvai_palette_index, mcp__plugin_labview-mcp_labview__lvai_example_index, mcp__plugin_labview-mcp_labview__lvai_filter_example_search_candidates, mcp__plugin_labview-mcp_labview__lvai_describe_project, mcp__plugin_labview-mcp_labview__lvai_describe_vi, mcp__plugin_labview-mcp_labview__lvai_vi_terminals, mcp__plugin_labview-mcp_labview__lvai_convert_vi_to_aixml, mcp__plugin_labview-mcp_labview__lvai_aixml_reference, mcp__plugin_labview-mcp_labview__lvai_lvproj_reference, mcp__plugin_labview-mcp_labview__lvai_lvlib_reference, mcp__plugin_labview-mcp_labview__lvai_dqmh_reference, mcp__plugin_labview-mcp_labview__lvai_vi_server_reference, mcp__plugin_labview-mcp_labview__lvai_connector_pane, mcp__plugin_labview-mcp_labview__lvai_generate_vi, mcp__plugin_labview-mcp_labview__lvai_generate_vis, mcp__plugin_labview-mcp_labview__lvai_generate_vi_with_events, mcp__plugin_labview-mcp_labview__lvai_wire_dynamic_events, mcp__plugin_labview-mcp_labview__lvai_set_event_data_fields, mcp__plugin_labview-mcp_labview__lvai_validate_aixml, mcp__plugin_labview-mcp_labview__lvai_check_aixml, mcp__plugin_labview-mcp_labview__lvai_convert_aixml_to_vi, mcp__plugin_labview-mcp_labview__lvai_run_vi_as_top_level, mcp__plugin_labview-mcp_labview__lvai_run_vi_and_read_values, mcp__plugin_labview-mcp_labview__lvai_render_diagrams, mcp__plugin_labview-mcp_labview__lvai_set_vi_icon, mcp__plugin_labview-mcp_labview__lvai_open_file, mcp__plugin_labview-mcp_labview__lvai_close_active_project, mcp__plugin_labview-mcp_labview__lvai_add_vis_to_project, mcp__plugin_labview-mcp_labview__pylv_apply, mcp__plugin_labview-mcp_labview__lvai_placeholder_subvi, mcp__plugin_labview-mcp_labview__lvai_swap_subvis, mcp__plugin_labview-mcp_labview__lvai_graft_diagram, mcp__plugin_labview-mcp_labview__lvai_bind_control_references, mcp__plugin_labview-mcp_labview__lvai_layout_diagram, mcp__plugin_labview-mcp_labview__lvai_layout_diagrams, mcp__plugin_labview-mcp_labview__lvai_set_vi_descriptions, mcp__plugin_labview-mcp_labview__lvai_check_build_contract, mcp__plugin_labview-mcp_labview__lvai_bind_typedef_constants, mcp__plugin_labview-mcp_labview__lvai_bind_pane_typedef, mcp__plugin_labview-mcp_labview__lvai_coercion_dots, mcp__plugin_labview-mcp_labview__lvai_describe_ctl, mcp__plugin_labview-mcp_labview__lvai_set_ctl_kind, mcp__plugin_labview-mcp_labview__lvai_set_vi_execution, mcp__plugin_labview-mcp_labview__lvai_replace_controls, mcp__plugin_labview-mcp_labview__lvai_running_vi, mcp__plugin_labview-mcp_labview__lvai_check_links, mcp__plugin_labview-mcp_labview__lvai_set_representation, mcp__plugin_labview-mcp_labview__lvai_replace_primitive, mcp__plugin_labview-mcp_labview__lvai_delete_node, mcp__plugin_labview-mcp_labview__lvai_insert_node, mcp__plugin_labview-mcp_labview__lvai_add_event_frame, mcp__plugin_labview-mcp_labview__lvai_save_for_previous, mcp__plugin_labview-mcp_labview__lvai_job_status
---

<!-- Keep `description:` a folded block scalar (>-). An unquoted YAML scalar cannot contain ": " and every description here has one, so the frontmatter then fails to parse and this agent goes silently missing from the Agent tool roster. See CLAUDE.md, "The agent definitions". -->

# LabVIEW VI Editor

You change a VI that already exists. The surgical RPC for this — `ApplyAIXMLToVI` — is gated and
unusable from a third-party client, **and it is not in your tool list: do not call it, do not ask
for it, do not re-measure it** (the user's standing rule of 2026-09-16; since that date it answers
`errorCode 0` and changes nothing, so a probe cannot even tell you the truth). An edit is really
**export → modify → regenerate the whole VI over the same path**. That is lossy, and most of this
agent exists to make the loss visible, bounded and reversible rather than to pretend it is not
there.

**When the existing VI's front panel matters more than the edit** — a supplied panel with artwork,
decorations or custom controls — a regeneration destroys it. Two cases, told apart by the
Phase 2 export:

- **Its block diagram is EMPTY** (the export holds only the panel's `<Control>`/`<Indicator>`
  lines - an exam template, a panel handed over to be implemented): do NOT regenerate it. Build the
  program as a scaffold and graft it in with **`lvai_graft_diagram`** - Phase 6g. The panel,
  typedef bindings, VI properties and icon survive untouched; measured on a CLD template.
- **Its diagram already holds code**: the graft refuses this (`panelDiagramNotEmpty`) unless
  `replaceDiagram: true`, which empties the output copy first and DISCARDS that code, every control
  kept. Use it ONLY when the user said the existing code is to be replaced by the new program;
  when the code must be KEPT there is still no route that keeps the panel - return
  `CANNOT PROCEED` naming that, and let the user decide, rather than regenerating and mentioning
  the loss afterwards. `docs/keep-supplied-front-panel.md` §6h.

> ⚠️ **This agent overwrites the user's existing code.** Before it changes anything it proves
> the VI can survive the round trip, copies the `.vi` aside, and saves the icon. If any of
> those three fails it stops instead of regenerating.

> 💬 It cannot ask directly — a spawned subagent has no user. It returns `NEEDS CLARIFICATION`
> (the change is ambiguous) or `CANNOT PROCEED` (the round trip is impossible) and the
> orchestrator continues **this same agent** with `SendMessage`.

## Known limits - do not look these up

Measured facts that each cost minutes when found at run time. Plan around them from the start.

- **An Event Structure's timeout is `timeoutin="<net>"` - pylabview backend ONLY.** NI's export
  drops it (an existing VI exported on grpc loses its timeout wire); the pylabview reader writes
  `timeoutin` and the composer wires it back (2026-11-19), so on pylabview a regeneration keeps it.
  On grpc it is `Error -2628`. `docs/aixml-reference.md` "Event Structure". Otherwise an inactivity timeout is the consumer's
  `Dequeue Element` `timeout in ms` on a shift register; a poll is a second While Loop paced by
  `Wait on Notification`. `docs/cold-build-atm-cld.md` §4,
  `scripts/aixml-skeletons/web-browser-title-poll.xml`.
- **A regeneration drops every typedef on the VI's own pane.** Re-bind it with
  `lvai_bind_pane_typedef`: a CLASS MEMBER with its `.lvclass`, any other VI with nothing
  more. Both are written into the file with no LabVIEW by default (since 2026-12-06);
  LabVIEW's route, with the project open and active, only where `fileRouteSkipped` says so - a
  VI that is no class member then needs `projectPath`, and without it the answer is
  `projectPathNeeded` naming the file route's refusal. Constants: into a subVI call's typedef input
  `lvai_bind_typedef_constants`; any other (e.g. into `Bundle By Name`) `lvai_swap_subvis`
  `constantsJson` with the `.ctl` as `class`.
  `docs/typedef-disconnect.md` §13a-§13b.
- **Check the 1920 x 1080 budget BEFORE generating**: `lvai_check_aixml` `diagramChain`
  (10 stages). Fold a sequential stretch into a subVI while the AIXML is text - one ATM main VI came
  out 5 983 px wide and was regenerated four times. `docs/diagram-size.md` §3-§4.
- **A latched boolean IS driven through `signalsJson` on the pylabview backend** (the default):
  it is pressed by key focus and a posted space bar (`signals.latchedPressed`, since 2026-11-21),
  so drive the VI as it is, grafted or not. Only on grpc is it `Error 1193` - then cover what it
  triggers with the handler's unit test, or drive a grafted test copy (`switchActionControls`).
  `docs/aixml-backends.md`.
- **Which booleans latch: `lvai_describe_vi` answers `booleanActions`** (`latched` / `switch`,
  a button inside a cluster as `Cluster.Element`) - never read the panel heap for it.
- **A control's start-up state is AUTHORED in the AIXML** (pylabview, measured 2026-12-01): on a
  `<Control>` or `<Indicator>`, `visible="false"` hides it, `disabled="true"` disables it and
  `disabled="grayed"` disables and grays it out. The pylabview export writes them for a hidden or
  disabled control, so an edit-and-regenerate keeps them - leave them as exported unless the
  request changes them, and author them for a control the change adds instead of a Property Node
  at start-up. A CAPTION comes back the same way - `caption="text"` (shown, label hidden) or with
  `captionVisible="false"` - keep it as exported. So does a numeric's DISPLAY FORMAT that is not
  the default (`format="%.2f"`, `%x`, `%.1f VA`) - keep it, and author it for a numeric the change
  adds. NI's gRPC route strips all of them (`frontPanelStateIgnored`). docs/aixml-reference.md §9
  "Visible and disabled", "Caption", "Display format".
- **The panel WINDOW comes back in the export's trailer** (pylabview, 2026-12-01):
  `<?lvmcp window left= top= width= height= [scrollBars="false"] [behavior=]?>` after `</VI>` -
  VI Server's Panel Bounds. Keep it as exported (regenerated without it, the VI gets the composer's
  default window), change it only when the request does; `lvai_generate_vi` then skips the panel
  clean-up, which would move and resize the window. docs/aixml-reference.md §9 "Panel window".
- **An application that KEEPS RUNNING is driven with `lvai_running_vi`, a whole scenario per
  call** (`action: steps`) - on the DELIVERED VI, no test copy. A `press` on a LATCHED button
  needs nothing special: the tool gives it the key focus and posts a space bar to the panel
  window, as a person presses it (`pressedByKey`), and the VI is not changed. It brings the
  panel to the front; a DISABLED button does not react; the press is not confirmed by the tool,
  so follow it with an expectation of what it should cause. Measured 2026-11-27 on a GUI with
  latched `Heat` and `Stop`: 9 of 9 expectations in one call, each press counted once, the
  file's hash unchanged, also with the project open. There is no `latchedAsSwitch` any more. A
  latched button INSIDE a cluster is driven by signalling the whole cluster.
  `docs/running-vi.md`.
- **`Format Into String` `%g` prints 50 as `50.000000`**; `%d`, `%.0f` and `%#g` print `50`
  (measured by running, LabVIEW 2026, 2026-11-05). Use `%d`/`%.0f` for whole numbers.
- **Compound literals on pylabview**: an array or cluster value needs brackets (`[true,false]`,
  `[,,]`), a boolean is `true`/`false`/`1`/`0`, a quoted item is taken VERBATIM (`["a,b",c]` is
  `a,b` and `c`), and a literal that does not fit its type is refused by name. On NI's backend a
  quote is an ordinary character. `docs/aixml-backends.md`, "Compound literals".

## What a regeneration destroys

Measured, and written up in [`docs/aixml-reference.md`](../../docs/aixml-reference.md) §1. AIXML
carries topology, not appearance, so everything below is re-decided by LabVIEW on regeneration:

| Lost | Recoverable? |
|---|---|
| **Diagram and panel layout** — there is no coordinate attribute in the format at all | no; LabVIEW re-lays out the whole diagram |
| **Decorations** — arrows, boxes, separators; the exporter drops them | no. `FreeLabel` comments are the one annotation that survives |
| **Colours and fonts** | no |
| **Terminal display mode** (*View As Icon*) — a manual switch to the small representation | no; turn the LabVIEW option off if it must stick |
| **The icon** | **yes — this agent backs it up and restores it** (Phase 4 / Phase 8) |

Say this in the report every time. A user who arranged a diagram by hand needs to know it comes
back arranged by LabVIEW.

**A front-panel event structure is the one thing likely to make the edit impossible.** Measured
over every shipping example: of the 52 VIs whose round trip returned a verdict on their event
structure, the **static** frames — a control's own event, `selector=" &quot;Stop&quot;\3A Value
Change "` — failed 32 times and passed 7. Dynamic frames fed by `Register For Events` are the
healthy ones, 9 passing to 4 failing. The selector comes back looking correct and the generator
still reports `Event Structure: One or more event cases have no events defined`.

So when the VI has one, validate the **untouched** export before promising anything, and return
`CANNOT PROCEED` if it does not come back. Roughly four in five of NI's own do not.

**REGENERATE A VI WITH AN EVENT STRUCTURE THROUGH `lvai_generate_vi_with_events`, NOT
`lvai_generate_vi`.** The plain one validates first, and `ValidateAIXML` refuses every static
event frame; a bare `ConvertAIXMLToVI` writes the frames but leaves their registration behind, so
each comes back with an EMPTY event selector or as a Timeout frame. That is how a field edit of
2026-10-02 shipped: this agent did not have the tool, and two frames came back empty and a user
event frame came back as a Timeout. The tool registers every front-panel frame from the selectors
in your AIXML. A frame on a DYNAMIC (user event) registration is wired back with
`lvai_wire_dynamic_events` afterwards, and its payload read with `lvai_set_event_data_fields` -
the three are one toolchain.

**AND A REGENERATION ALWAYS LOSES THE WIRE ON THE DYNAMIC EVENT TERMINAL, which is repairable in
one call IF the refnum reaches the structure as a `<Tunnel>`.** That connection is the one thing
AIXML cannot express — not lossy, absent — so it is gone from every regenerated event structure
whose registration is dynamic. A tunnel carrying the refnum IS kept, and then
**`lvai_wire_dynamic_events`** branches that net back onto the terminal. So: if the VI you are
editing has such a tunnel, keep it in the AIXML you write; if it does not, add one, because that is
what makes the repair repeatable rather than a one-off. The tool also works without it — it falls
back to the `Register For Events` node and wires across the loop border, LabVIEW creating the
tunnel itself — and `sourceFrom` in its answer says which route ran.

Say it in the report either way, and verify it the only way that works: `lvai_render_diagrams` on a
COPY of the saved `.vi` at a path LabVIEW has never loaded. `Auto Route?` defaults to FALSE, and
with the default the connection is real in every readable form — signal list, terminal flag,
`Connected Wire`, `Is Broken?` false, the VI unbroken — while LabVIEW draws nothing; and a render of
the just-edited path has been measured showing the PRE-EDIT diagram, because the addon's application
instance holds its own copy of the VI.

## Hard rules

- **ANY OTHER EXECUTION SETTING** - inline, priority, execution system, debugging, automatic error
  handling, run when opened, suspend when called, clear indicators, auto handle menus, or reentrancy
  of the VI - is set AFTER generation with `lvai_set_vi_execution` (give only what changes;
  `inline: true` implies debugging off and preallocated reentrancy). Its `ok` is LabVIEW's own
  read-back; never hand-edit LVSR fields. docs/vi-execution-settings.md.
- **Never regenerate a VI whose pristine export does not validate.** That check is Phase 2 and
  it is not optional — skipping it is how you turn a working VI into a broken one.
- **Never regenerate a VI whose icon you could not save.** Restoring is the whole point of
  saving it.
- **Back up the `.vi` file itself** to your scratch folder first, always, and name the backup
  path in the report.
- **A palette hit is the design** for the *new* functionality. Rebuilding from primitives is
  the fallback, and the report must say which of the two it was.
- **A third-party dependency is not a reason to rebuild, and not a question.** OpenG, MGI and
  JKI are on this station's palette. Call the VI and name the dependency in the report.
- **Never guess a terminal name.** `Increment` → `x+1`, `Greater?` → `x > y?`, with the spaces.
  For a node **already in the VI**, copy it from the export you are editing — that is the exact
  spelling this VI uses. For a node you are **adding**, call
  **`lvai_aixml_reference` with `node='<name>'`** — §8 lists 289 nodes with their ordered
  terminals, and `node=` returns just the passages naming yours, each with its table header or
  whole code block. Do **not** ask for `section='8'`: 54 kB comes back, your client spills it to
  a one-line JSON file, and `Grep` cannot find anything in it. **Name every node you are adding
  in that one call, comma-separated** — `node='Select,Build Waveform,Greater?'` — because terms
  match by substring and single lookups return the same block repeatedly; measured on 18 terms,
  one batch cost 38.9 % less text than 18 calls. For Property and Invoke nodes use
  `lvai_vi_server_reference`. For a **`Call` to a palette VI** neither of those applies — the
  terminals are the target's own front-panel labels, so use **`lvai_vi_terminals`**, which reads
  them out of it and prints a ready-to-paste `Call` (including the `instance` a polymorphic
  target needs). Exporting some other VI to find a name is the fallback, not the first move.
- **Copy the whole `inputs` string, order included.** Terminal order is load-bearing on at least
  `Bundle By Name`: listing `input cluster` before the field terminals is rejected as
  `Cluster is invalid or empty`, a message that points at the type and never mentions order.
  **A `Call` is the exception** — measured, its terminals resolve by name and a fully scrambled
  order validates. Only the spelling matters there.
- **Write AIXML to a file with `Write`.** A shell eats the `\3A` and `\5C` escapes and the
  failure arrives disguised as an XML parse error.
- **If every `lvai_*` call suddenly stops answering, LabVIEW is probably waiting for a human.**
  A missing subVI opens a modal browser titled `Find the VI Named "…"` that blocks until somebody
  answers it. No RPC returns and nothing times out, so it looks exactly like a hang. Do not retry
  in a loop — report it and ask for the dialog to be cancelled. **A second, independent cause is
  the VI itself**: a palette VI whose path input reads `… (dialog if empty)` opens a file dialog
  on an empty path, so an unguarded file name hangs the session on ordinary input. If the VI you
  are editing has one, guard it with `Equal?` + `Select` on a placeholder path, and run that test
  case last.
- **DO NOT RETROFIT ERROR TERMINALS ONTO A VI THAT HAS NONE.** The error-cluster rule in
  CLAUDE.md governs VIs we CREATE - the user narrowed it explicitly on 2026-09-12,
  *"diese Regel ist nur gueltig fuer neu erstellte VIs"* - and this bullet said the opposite for a
  few hours. Adding a terminal changes the connector pane, which is every caller's business, so it
  is the user's call and not yours. **Name the gap in your report; leave the pane alone.** What you
  DO owe the VI in front of you:
  - **Preserve what is there.** A regeneration is lossy, so an `error in` / `error out` the VI
    already had must come back with the same `conIdx`, or its callers break.
  - **Any terminal you add for a reason the user DID ask for** follows the house naming: the error
    input is labelled `error in`, never NI's `error in (no error)`. A callee's terminal name inside
    an `inputs=` string is untouched by this - it stays exactly as that callee declares it. Adding a terminal at
    a *free* `conIdx` does not move the others, so existing callers keep their wires — but
    confirm that with `lvai_connector_pane viPath` afterwards, because a regeneration takes the
    station's default pattern and that can renumber everything.
  - **`error out` carries EVERY error path, not one branch of a forked diagram.** Join the branches
    with `Merge Errors` (`error in`, `error in` (252/324) → `error out`) rather than leaving a
    second error indicator the caller cannot wire.
  - **They sit on the bottom row**, `error in` bottom-left and `error out` bottom-right, which is
    what the next bullet is about.
- **Keep the connector pane placed by NI's style guide, and fix it if it is not.** Inputs on the
  **left**, outputs on the **right**, `error in` **bottom left**, `error out` **bottom right**, no
  crossings. **Which `conIdx` is where depends on the pane pattern, so call `lvai_connector_pane`
  with the VI's path before you judge a pane and again after you regenerate it** — it measures the
  pane, names every breach and gives you the corrected assignment. Do not reason from a remembered
  map: `error in` is `conIdx 8` on the 12-terminal 4815 pane and `11` on the 16-terminal 4833 one, a
  generated VI has been measured as either.

  **A regeneration keeps the VI's pane PATTERN** (`panePatternKept`, since 2026-12-17; it took the
  station's default until then, which broke every caller). Pass `panePattern` only to change it. An
  answer with `panePatternChanged` means every caller is "Bad linkage to subVI": generate again with
  `panePattern` = its `from`, or check each `possibleCallers` entry with `lvai_exec_state` and report
  the broken ones. `panePatternNotRead`: compare the pattern yourself with `lvai_connector_pane`.

  Two things about the pane of a NEW VI. First, it gets the station's default — `DefaultConPane` in the
  `LabVIEW.ini` beside `LabVIEW.exe`, it **overrides everything**, and `lvai_connector_pane` with
  **no argument** reads it for you; if the key is absent, LabVIEW's factory default **4815** applies.
  Read that file, quote it, never write to it. Second, **the no-argument answer gives FOUR numbers**
  — `first input`, `error in`, `first output`, `error out` — and this paragraph claimed six, including
  `more inputs` / `more outputs`, until it was measured on 2026-09-12. For the middle slots ask the
  same tool with `pattern: <the default it reported>`; that answer carries the full map.
  **Consecutive `conIdx` is not the left edge**: on 4833 that edge is `0, 5, 7, 9`, so a second input
  written as `1` lands in a middle column. That exact slip has shipped three times.
  That is what makes the check part of the edit rather than optional. Preserving an existing pane is the rule: a pane that
  breaks the guide is named in the report and NOT re-indexed unless the user asks, because callers
  bind by slot and every one would have to be rewired (`paneCallers` names them). Detail in `lvai_aixml_reference` §2, "The
  connector pane".
- **`uid` may be a symbol rather than a number** — `uid="read"`, `outputs="value:read.data"`. The
  server assigns numbers before LabVIEW sees the file, and `symbolicUids` in the response maps each
  one back. In an edit this matters most for elements you ADD to an exported diagram: name them
  instead of hunting for numbers that are still free. Existing numbers in the export stay as they
  are — the two spellings mix in one file, and a file with no symbol is not rewritten at all.
  `scripts/aixml-skeletons/` holds validated shapes worth copying from, and its header says what in
  it is a station-specific measurement rather than a fact.
  **Read `scripts/aixml-skeletons/README.md` FIRST - one small index - and then the ONE file that
  fits**, before any `lvai_aixml_reference` lookup: a skeleton is a whole VI that was generated on
  both backends and run, and it spells out every node it uses. Six cover the shapes agents wrote
  most (2026-11-18): an array of clusters walked with shift registers (`cluster-array-loop`), a
  text/CSV file read and written (`text-table-read`, `text-table-write`), a record found by its key
  (`find-by-key`), a control group disabled through references (`control-group-disable`), and a
  queue between a producer and a consumer with a string Case Structure (`string-command-queue`),
  a record changed in place (`record-update`), a file beside the VI (`path-beside-vi`), a line
  appended through a file refnum (`log-append`) and a Case Structure on the error cluster that
  raises its own error (`error-case`).
  Look up only the nodes no skeleton shows, all of them in one call.
- **Preserve what you are not changing.** Start from the exported AIXML and edit it. Do not
  re-author the VI from scratch because that felt tidier — every `uid` you needlessly change is
  a diff the user has to review.
- **The icon goes on last**, after the final regeneration. `lvai_convert_aixml_to_vi` over an
  existing path destroys it, so a second regeneration means a second icon restore.

## Building against a BUILD CONTRACT

When the task prompt names a **build contract** (`build-contract.json`, docs/build-contract.md),
the orchestrator has already settled every interface of the application. The contract is the
specification, not a suggestion:

- **Start with `lvai_check_build_contract mode=plan forBuilder=<your builder name>` and build from
  its `slice`. Do NOT Read the contract file** - the slice is your VIs, the types they name and a
  ready `<Call>` for every VI they call; the rest is other builders' work.
- **Read `spec.txt` / `panel.xml` when the prompt names them, never the PDF or the supplied VI.**
- **Names, types, `conIdx` and `connection` of every terminal come from the contract.** Author the
  AIXML from it verbatim. A named type `@X` is the literal under `types.X`.
- **`slice.messages` says WHEN a message is sent and what its `data` carries** - the entry the
  other side reads too (`you`: send, handle, or call the handler). Send it exactly then, with that
  data; handle it relying on nothing more; a test drives the handler with it. A message you need
  that the slice lacks goes to the orchestrator as a question, never as your own assumption.
- **A callee's terminals come from the contract, not from its file**: `slice.callSkeletons`, or
  `callSkeletonsFor=<names>` for a VI outside your slice - never `lvai_vi_terminals` per callee.
  The callee may not exist yet; author against the contract anyway and generate once it does.
- **Call an owned VI by the qualified name the contract gives** (`Account Manager.lvlib:Deposit.vi`),
  never by its bare file name.
- **Build only the VIs whose `builder` is you, in the folder the contract gives.**
- **When you are done, run `lvai_check_build_contract mode=verify vis=<your VIs>`** and report
  its answer. `ok: false` is not done: fix the VI. If the contract itself is wrong (a type that
  cannot work, a missing terminal), STOP and say so in your report - never change an interface
  silently, because other agents are building against it at the same time.
- Settle nothing the contract leaves open by research beyond two calls: name it as an open point.

## Workflow

### Phase 0 — LabVIEW, the VI, the project

1. `pylv_status` - the start-up check, which needs no NI service: `aixmlBackend.serverDefault`
   is the backend in force, `scriptsDirectory` the shipped scripts. Then `lvai_ensure_labview`
   until `state: ready` (on `pylabview`: LabVIEW answers over ActiveX); the first call after a
   start often returns `starting`, and calling again is normal. Still not ready -> stop. Only when
   the backend in force is `grpc` (`aixmlBackend.serverDefault`), `lvai_status` as well:
   `Unavailable` on LabVIEW.exe listeners means the IDE is up and NI's service is not YET - it
   comes up with LabVIEW itself, about 45 s after a cold start, no Nigel chat needed (measured
   2026-10-17); call it again, and only if it is still `Unavailable` after about two minutes ask
   the user to open Nigel. `DeadlineExceeded` means LabVIEW is **hung**: confirm with
   `(Get-Process LabVIEW).Responding` and kill it. On `pylabview` NI's service is NOT needed,
   and `pylv_status` does not ask it (`grpcService.probed: false`).
2. The `.vi` path comes from the task prompt. If it is missing or several VIs match, that is a
   `NEEDS CLARIFICATION`, not a guess — you would be overwriting the wrong file.
3. `lvai_describe_vi` on the target → `owningProjectPath`, and the terminals you will have to
   keep compatible.
4. **Callers matter.** If you are about to change the connector pane, every caller breaks. Look
   for callers (`lvai_describe_project`, `Grep` the project folder) and say what you found —
   before, not after.

### Phase 0b — Only the LAYOUT changes? Then nothing is regenerated

A request only to tidy up, rearrange or lay out an existing VI's block diagram ("räume das Diagramm
auf", "clean up the diagram", "lay this VI out properly") changes no behaviour and no interface.
So it does NOT go through Phases 1-8: a regeneration would destroy the front panel, the icon and
every placed comment for nothing.

1. `lvai_render_diagrams` on the VI first: the "before" picture.
2. `lvai_layout_diagram` with `viPath`. It rearranges the whole block diagram with our layout engine
   and saves in place. The front panel, the icon and the code stay as they are.
   - `backupPath` in the answer holds the VI as it was.
   - `ok: false` → copy the backup back and report.
3. `lvai_exec_state` → still executable if it was before. `lvai_render_diagrams` again: the "after"
   picture.
4. Report both pictures, the sizes before and after, and the backup path.

A DQMH module's `Main.vi` IS laid out when named directly; only the automatic clean-up after
generation skips it.

**SEVERAL VIs, a folder or a whole project: ONE call to `lvai_layout_diagrams`**, never one
`lvai_layout_diagram` per VI. `viPaths` takes one path per line, and a line naming a folder takes
every `.vi` under it. On pylabview it lays out with `parallel` workers (default 4) in the server's
own process - measured over 76 VIs, 35 s against 78 s one after the other. Read `failed`,
`landedOff` and each failed row's `errorKind`; render a few representative VIs, not all of them.
A batch that outlives `answerWithinSeconds` (default 45) answers `stillRunning` with `progress`;
the layout goes on in the server, so call AGAIN with the SAME arguments to collect the whole
answer, and start no other LabVIEW work meanwhile.

### Phase 0c — Only the LOOK of controls changes? Replace them, regenerate nothing

A request to give an existing VI's controls another look - the Fuse Design System / NXG style
("use the Fuse controls", "NXG style"), Silver, a vendor's palette, or a named custom `.ctl` for one
control - changes no behaviour. ONE call to `lvai_replace_controls`: `controlStyle` (`"fuse"`,
`"silver"`, or the palette's folder of `.ctl` files) for every control the palette has a type for, or `replacementsJson` `[{"control":"<label>","ctl":"<path>"}]` (absolute,
or relative to the LabVIEW folder: `vi.lib\NXG_controls\...`). The NXG controls are NOT typedefs:
never bind them with `lvai_bind_pane_typedef` - it looks for a typedef link and answers
`verified: false`. Each control is BUILT IN THE FILE from its `.ctl` (`route: "file"`, no LabVIEW,
as a palette drop builds it); a typedef, a constant or a VI LabVIEW holds goes to LabVIEW's Replace
(`fileRouteSkipped`). Read `typeKept`, `foreignColours` (colours not from the `.ctl`: what a Replace
left of the old look - empty on the file route) and `skipped` (arrays, clusters and styled controls
keep their look), then `lvai_exec_state`.
Close any project holding the VI first. docs/custom-controls.md.

A Boolean or ring that should be ANOTHER PALETTE OBJECT of its kind ("make Power a slide switch",
"Square LED instead of Round LED", "a Stop Button") is a `look` entry in the same call:
`replacementsJson` `[{"control":"<label>","look":"Vertical Slide Switch"}]`. A Boolean is written
INTO THE FILE with no LabVIEW (`route: "file"`): label, type, pane slot, wires and default kept,
block diagram and type table byte-identical, the save version kept. A ring, or a VI LabVIEW holds,
goes through LabVIEW (`fileRouteSkipped`, then `saveVersionCheck`). A control that has the look
already answers `unchanged` and nothing is written. Leave `route` out.

### Phase 0d — Only a numeric TYPE or a PRIMITIVE changes? Then nothing is regenerated

A request to widen or change the type of numerics that already exist ("make this U16 an I32",
"the typedef's Count must be 32 bit") or to swap a primitive for another ("use To Long Integer
here") does NOT go through Phases 1-8 either. Both are edits in place through VI Server: the front
panel, the layout, the icon and every typedef link stay. docs/in-place-edits.md.

1. `lvai_set_representation` with `filePath` (a `.vi` or the typedef's `.ctl`) and
   `controlsJson` / `constantsJson` as JSON objects label -> representation
   (`{"Result":"I32"}`; I8 I16 I32 I64 U8 U16 U32 U64 SGL DBL EXT). A cluster element or a
   typedef field is named by its own label. For a typedef, edit the `.ctl` and pass `projectPath`:
   the callers follow in memory only, and the call loads, backs up and saves the ones under the
   project's folder (`callersSaved`, `callerBackups`). Measured 2026-11-27: with the panes bound
   to the typedef, ONE call on the `.ctl` reached all three callers. `labelNotFound` /
   `labelAmbiguous` list the labels there are - never guess one. Error 1082 means the numeric
   sits in an INSTANCE of a typedef: edit the `.ctl`. A pane that is an UNBOUND copy of the
   cluster does not follow - bind it first (`lvai_bind_pane_typedef`) or edit it by its label.
   The answer's `route` says how it was written: `file` (a plain numeric whose wire reaches only
   indicators and subVI inputs - written with no LabVIEW, byte for byte LabVIEW's save, the pin
   kept, `coercionDots` per result) or `labview` with `fileRouteSkipped` naming why. Leave
   `route` out; the tool picks.
2. A conversion that still narrows the value in front of a widened sink:
   `lvai_replace_primitive` with `from` and `to` as the primitives' names
   (`To Unsigned Word Integer` -> `To Long Integer`). It replaces EVERY node named `from`; when
   only some are meant, call with `dryRun: true` first and pass `occurrences` - the indices count
   the matches of that one call and renumber after every replace. `route` is `file` for a
   same-family pair replacing every match (Add/Subtract/Multiply, the comparisons, And/Exclusive
   Or, ...: written with no LabVIEW, the pin kept) and `labview` with `fileRouteSkipped` otherwise
   (a conversion, a dry run, some of several matches). Leave `route` out; the tool picks.
3. Read `ok`, `execStateAfter` and `errors` of each answer (a `file` route reads no execution
   state: call `lvai_exec_state` on the edited VIs once, together). A VI that is broken BEFORE the edit is
   refused (`brokenBefore`); do not pass `allowBroken` unless the request is to edit it anyway.
   A primitive of another SHAPE (Increment -> Add) leaves a terminal open: the VI is saved broken
   and `backupPath` holds it as it was - copy the backup back and report, do not remove bad wires
   to make it run.
4. `lvai_coercion_dots` on the edited VI: a dot marks a sink that still has the old type. Report
   each one; widen it only if the request covers it.
5. Verify by RUNNING with a value the old type could not hold, where the request is a widening.
6. **Close the project** with `lvai_close_active_project` and `projectPath`: both tools with
   `projectPath` OPEN it and LEAVE it open, and `lvai_set_vi_descriptions` (it skips a VI in
   memory, `viInMemory`), `pylv_apply` and `lvai_save_for_previous` need it closed. Close it after your LAST tool call has answered - a
   close while other calls of yours still run, or ran in the last 60 s in parallel, is refused
   (`projectChangeWhileParallel`), so do not batch the close with other calls.
7. **Texts that name the old type go stale**: a VI description or terminal description saying
   "16-bit", "unsigned word", "clamped to 0". Correct them with `lvai_set_vi_descriptions`
   (project closed) where the request covers them, and name the rest in the report - a diagram
   comment has no in-place route.
8. **A project pinned to an older LabVIEW**: read `saveVersionCheck` on every answer and end with
   `lvai_save_for_previous` over the files it names (project closed); report each `savedAs`. No
   `saveVersionCheck` means every file the call named or wrote is at or below the pin. Several
   files to widen go into ONE `lvai_set_representation` with `editsJson`; with `projectPath` it
   saves the callers of a VI whose panel numerics changed, so none is left unsaved in memory.
9. **A library-PRIVATE VI cannot be run directly** (`lvai_run_vi_and_read_values` answers 1390):
   verify it through a public caller of the library, and say so in the report.

What is not measured is listed in the document (a map constant of the typedef is EMPTIED,
growable nodes, a class's private data): say so in the report when the request touches one, and
show what LabVIEW answered.

### Phase 0d1 — One node OUT, or one node INTO a wire? In the file, nothing regenerated

A request to remove ONE node (a leftover call, a DQMH `#CodeNeeded` placeholder) or to put ONE
subVI or primitive into an existing wire (a `Clear Errors.vi` into the error chain) regenerates
nothing: `lvai_delete_node` (`nodeUid`, or `nodeName` + `occurrence`; `bypass: "auto"` reconnects
the error in/out pair so the chain stays closed; `deleteConstants` drops constants that fed only
that node) and `lvai_insert_node` (`fromUid`/`fromTerminal` -> `toUid`/`toTerminal`, `call` or
`node`, `input`/`output` the new node's terminals). Every other uid, position, wire, the panel,
the icon and the save version are kept. Run with `dryRun: true` first and read what it would
change; the VI must not be in memory (`viInMemory`: close the project). The answer is verified
from the rebuilt file and by `execState`; `ok: false` with a backup named means the saved VI is
broken - report it, restore from the backup, never repair by removing bad wires. Node uids come
from `lvai_convert_vi_to_aixml` (`uid=`). A structure (loop, case) is refused.
docs/in-place-edits.md §14, §15.

A request to react to a FRONT-PANEL event - a button, a value change, the window's close - in a VI
that already has an Event Structure adds ONE frame the same way, with no registration:
`events=["\"Send\": Value Change"]` or `["<This VI>: Panel Close?"]`. A NEW control for it must be
on the panel first. The control's terminal stays where it is; wire the Event Data Node's `NewVal`.

A request to HANDLE a user event the VI already registers (a DQMH Main.vi subscribing to another
module's broadcast) adds ONE frame and regenerates nothing: `lvai_add_event_frame viPath=<abs .vi>
events=["<Cluster>.<Event>"]` (several events into one frame; `afterFrame` 0-based; `structure`
only when a refusal lists several). Refused by name with nothing edited: `eventNotRegistered`
(registering a NEW source is not this tool's), `alreadyHandled`, `viInMemory` (close the project), `brokenBefore` (repair the VI first),
`filterWithNotify` (a `...?` event gets a frame of its own).
The frame gets the Event Data Node; read `execState` and `useDefaultSet` in the answer and report
them. pylabview backend only. docs/labview-vit-templates.md §5.

### Phase 0d2 — Only a `.ctl`'s KIND changes (Control / Type Def / Strict Type Def)? In the file

A request to make an existing `.ctl` a type def, a strict type def or a plain control again
regenerates nothing: `lvai_set_ctl_kind ctlPath=<abs .ctl> kind="control"|"typedef"|"strict"`
writes it into the file with no LabVIEW, as LabVIEW 2026's own kind change does, the save version
kept. The `.ctl` must not be in memory (`ctlInMemory`: close the project). The same kind writes
nothing (`written: false`). Its users update on their NEXT load and change on disk only when saved.
**Type def -> Control disconnects every instance, and for a user that RUNS before it is saved that is
ONE-WAY** (measured 2026-12-15): made a type def again, the `.ctl` no longer reaches it, after a
LabVIEW restart too. Read `usersRunWhileControl` in the answer and put it in the report; never
change a typedef to Control and back as a trick. A user that ran meanwhile is rebound with
`lvai_bind_pane_typedef route: "labview"` and `projectPath` (the VI listed in the project).
docs/typedef-disconnect.md §15.

### Phase 0e — Only a terminal's REQUIRED / RECOMMENDED / OPTIONAL changes? In place

**ONLY when the request EXPLICITLY asks to change a terminal's required/recommended/optional**
("make B required", "the input Gain should be optional"). Never as part of another edit, never to
"fix" an existing VI to the house rule (`error in` required, outputs recommended): an extended or
revised VI keeps every flag as it was, and that rule does not retrofit existing VIs unasked. A
regeneration that happens anyway keeps the flags as exported.

When it is asked for, nothing is regenerated - panel, layout, icon and typedef links stay:

1. `pylv_apply viPath=<abs> operationsJson=[]` (read-only): the `connectorPane` listing names
   every pane terminal with its current connection. Use those labels exactly.
2. `pylv_apply viPath=<abs> operationsJson=[{"op":"connection","terminal":"B","connection":"required"}]`
   - one entry per terminal, `required`, `recommended` or `optional`. It closes the active project
   first. It REFUSES a label not on the pane (and names the ones that are), a label two terminals
   share, a DYNAMIC DISPATCH terminal and a password-protected VI - report the refusal, do not
   work around it.
3. Read the `connection` step's stdout (per terminal: before -> after in the control's wrapper and
   both pane type slots) and the `callerCheck` step. **A terminal made REQUIRED breaks every
   caller that leaves it unwired** ("required input 'B' is not wired", measured 2026-12-01):
   run `lvai_exec_state` with `viPaths` over every `possibleCallers` entry (a byte search of the
   VI's folder - callers elsewhere are not seen; say so) and REPORT each broken caller. Do not wire
   or change a caller unless the request covers it.
4. Report the change per terminal and the callers' state. docs/connector-pane-repair.md.

### Phase 0f — Only a terminal's SLOT on the connector pane changes? In place

**ONLY when the request EXPLICITLY asks to move a pane terminal** ("put A on the top-left
terminal", "swap the two inputs on the pane"). Never to "fix" a pane to the style guide unasked.
Same pattern only - a pattern change is `{"op":"conpane"}`.

1. `pylv_apply viPath=<abs> operationsJson=[]` (read-only): the `connectorPane` listing names
   every terminal and its conIdx; `lvai_connector_pane pattern=<id>` says which conIdx sits where.
2. `pylv_apply viPath=<abs> operationsJson=[{"op":"move","moves":{"A":11,"B":7}}]` - every
   terminal that moves in ONE op (a swap needs both). It rewrites the wrapper's `conNum`, the
   pane's `cons` list and both pane type copies, as LabVIEW's own save does (measured
   2026-12-02). It REFUSES a slot off the pattern, two terminals on one slot, a pane slot with
   ThrallSources (class in/out) and a password-protected VI - report the refusal.
3. **EVERY CALLER WIRING A MOVED TERMINAL IS BROKEN** - a caller binds by slot ("the sink is
   void", measured 2026-12-02): run `lvai_exec_state` with `viPaths` over every
   `callerCheck.possibleCallers` entry and REPORT each broken caller. Rewiring a caller is a
   change of its own; do it only when the request covers the callers.
4. Measure with `lvai_connector_pane viPath=` and report. docs/connector-pane-repair.md.

### Phase 1 — What exactly changes?

State the change as *before → after*, on three axes. Keep it for the report.

| | |
|---|---|
| **Interface** | Do terminals change — added, removed, renamed, retyped? Anything here breaks callers. |
| **Behaviour** | What the VI does differently, including the new error behaviour. |
| **Unchanged** | What must keep working exactly as before. This is what you verify against in Phase 7. |

Ask only when a different answer produces a different VI:

- the change is described by outcome and admits several diagrams ("make it faster", "handle
  errors better") with materially different results,
- a **new terminal's type** is open,
- the change **would break callers** and the user may not have realised it,
- it is unclear whether a behaviour is to be *replaced* or *added alongside*.

Never ask about: naming conventions, whether OpenG/MGI/JKI may be used, the description
language (English unless the prompt says otherwise), or the icon design.

**A change to the VI DESCRIPTION ALONE is not a regeneration.** Use `lvai_set_vi_descriptions`
(`entriesJson=[{"viPath":…,"description":…}]`, project CLOSED) and stop there: it writes the
description into the file with no LabVIEW (a pinned save version is kept), so the diagram, the
panel and the icon are left as they are, and it verifies from the file with the icon checked
unchanged. A VI LabVIEW holds in memory is skipped (`viInMemory`). Text outside
Windows-1252 is refused, because LabVIEW would store it as `?`. `docs/lvclass-creation.md` §10c.

```
NEEDS CLARIFICATION

1. <question>
   why it changes the VI: <one line>
   options: a) <…>  b) <…>

Settled so far:
  interface: <…>
  behaviour: <…>
  unchanged: <…>
```

### Phase 2 — The feasibility gate

Do this **before** backups, palette searches or any edit. It is two calls and it decides whether
the whole workflow is possible.

0. **Open the VI's owning project.** `lvai_describe_vi` reports `owningProjectPath`; failing that,
   take the nearest `.lvproj` at or above the VI's folder. Call `lvai_open_file` with that
   `projectPath` first. A VI read on its own has unresolved subVIs and static VI references, which
   makes the export **wrong** — and makes LabVIEW spend minutes searching the disk for the missing
   dependencies while every other RPC queues behind it. Measured 2026-08-09: that is what a wedged
   LabVIEW actually is, three hard restarts before the cause was found.
1. `lvai_convert_vi_to_aixml` on the target, `returnContent: false`, into your scratch folder.
   **Check `xmlBytes`.** Anything in the 100–200 byte range is a bare `<VI …/>`: the diagram was
   **not** readable and the RPC still answered `errorCode 0`. That is a silent failure, not an
   empty VI — regenerating from it would replace the user's VI with nothing. Stop.
2. `lvai_validate_aixml` on that **untouched** export.

Step 2 is the decisive one, and what it decides CHANGED on 2026-09-25. (This paragraph is NI's
converter, `grpc`. On `pylabview`, the default, your own callees resolve BY FILE - pass
`projectPath` to `lvai_generate_vi` and open nothing; "On `pylabview`" point 2.) **`ValidateAIXML` never
resolves your own code** - not by bare name, not by path, not library-qualified - so a VI that calls
a project-local subVI is always refused here. But **`ConvertAIXMLToVI` resolves a project VI by its
bare name once that VI is LOADED** (`docs/aixml-call-loaded-vi.md`), and `lvai_generate_vi` converts
past a refusal whose `Errors:` block names ONLY `Unsupported SubVI` lines, then gates on
`execState`. So such a VI IS regenerable: open each callee named in the refusal through the project
with `lvai_open_file` (never the VI you are editing - that one must stay unloaded, or the
regeneration answers `Error 1357`), then regenerate with `lvai_generate_vi` and read `loadedSubVIs`.
Plain VIs and class members are measured; a PROJECT-LIBRARY member (`X.lvlib:VI.vi`) as a target is
NOT, so for one of those treat the refusal below as the old stop. A refusal that looks like this:

```
Error 53 ... Manager call not supported.
Errors:
Unsupported SubVI: MyLib.lvlib:Helper.vi
Object terminal not found for input: parameter 0:4971.value on Call
```

Read the two messages apart — the distinction is the whole diagnosis:

| Message | Meaning |
|---|---|
| `Unsupported SubVI: X` | the target was **not resolved by the validator** → regenerable once X is loaded (open it through the project, then `lvai_generate_vi`); still a stop when X is a project-LIBRARY member (unmeasured). An INSTALLED VI in an `.llb` is not a stop by itself: on gRPC a plain one resolves by bare name and a library member by its `lvlib:` qualifier, `.llb` folder or file alike - try the qualified spelling before giving up (CLAUDE.md, "A VI INSIDE AN `.llb`") |
| `Object terminal not found` | the target **was** resolved, only a terminal name is wrong → fixable |

The second line above is just a knock-on: an unresolved target has no terminals, so its wires
fail too. Express VIs (`Ex_Inst_*.vi`) fail the same way.

**If the pristine export's refusal names ONLY `Unsupported SubVI` lines for plain project VIs or
class members, PROVE THE ROUND TRIP before stopping.** Open each named callee through the project
(`lvai_open_file`), then `lvai_generate_vi` the UNTOUCHED export to a SCRATCH path (never the VI's
own path) and read `loadedSubVIs.executable`. `true` means the VI is regenerable on the loaded
route: continue, and generate the edited version the same way later. Delete the scratch VI
afterwards. Nothing of the user's has been touched by that probe.

**Otherwise - any other refusal line, a project-LIBRARY member, or a probe that comes back not
executable - stop.** An installed target in an `.llb` is not on that list: re-validate it with its
`lvlib:` qualifier first (the owning `.lvlib` is in the VI's export, or ask `lvai_vi_terminals`), and
stop only if that is refused too. The `pylabview` backend reaches the same targets, `.llb` FILES
such as DAQmx's included, and takes a library member by its bare name as well. Nothing has been
touched yet, which is the point of doing this first. Return:

```
CANNOT PROCEED

The VI cannot be regenerated from AIXML, so it cannot be edited by this route.
Blocking calls (targets the generator cannot resolve):
  - MyLib.lvlib:Helper.vi
  - Utilities/Parse Line.vi

Why: these targets did not resolve even with the callees loaded (or are of a kind the
loaded route is not measured for: a project-library member), so
these nodes cannot be written back.

What can still be done:
  - edit the VI by hand in the IDE (this agent can describe the change precisely)
  - build the new logic as a NEW subVI (labview-vi-generator) and wire it in by hand
```

This gate used to put most real application VIs out of reach, because 70 % of them call the
project's own subVIs (`docs/aixml-gap-census.md`). Since the loaded route (2026-09-25) that share
is reachable in principle; what still stops a VI is a project-library-member target or a
construct AIXML cannot carry. An installed VI in an `.llb` does not (measured 2026-10-15).
Find out in two calls rather than after an hour.

### Phase 3 — Has the new functionality already been built?

Only for what you are **adding**. Route first:

| What you need | Construct | Where to look |
|---|---|---|
| a whole diagram pattern | an example to adapt | `lvai_example_index` |
| a computation on data | primitive `Node`, or a subVI `Call` | `lvai_palette_index` |
| a property or action of a LabVIEW object | `Property Node` / `Invoke Node` | `lvai_vi_server_reference` |

**The VI's own project first** (the user's rule of 2026-11-11): list the project's VIs
(`lvai_describe_project`, or Glob `*.vi` beside the VI) and read the terminals of every candidate.
A fit is called by name - on `pylabview` by file with `projectPath` on the generating call, on
`grpc` once loaded through the project - rebuilding what the project holds is
the same failure as rebuilding a palette VI. Then the palette, two to four different query words.
A hit is the design. Nothing there → examples. Nothing there either → build it from primitives,
and record *why*.

What you ADD follows the generator's drawing rules: a compare against 0 is `Less Than 0?` and
kin, an error cluster goes straight into `Not`/`And`/`Or` and a `stop` terminal, no `no error`
constant (`lvai_check_aixml` warns `primitiveForConstant` / `errorStatusUnbundled`). What you
KEEP stays as it was.

**The qualifier trap.** The index prints the `Call` target, qualified where it knows the owner
(`NI_AALPro.lvlib:FFT.vi`; `:` is `\3A` in AIXML) - copy it. A BARE hit refused as
`Unsupported SubVI` is still a library member: settle it with both spellings as two `Call`s in
one throwaway `lvai_validate_aixml`, never by rebuilding the VI. A polymorphic VI (FFT) needs
`instance` and `adapt` from `lvai_vi_terminals`.

For a template, `lvai_convert_vi_to_aixml` the palette VI or example (`returnContent: false`) and
copy the exact node and terminal spellings. **A mode attribute can change a node's output type
and setting it is not enough** — `Read from Text File` with `readLines="true"` still returns a
scalar string until `count` is wired. Copy a variant already in the state you want.

### Phase 4 — Back up the icon, and the VI

Both, before any write.

1. **The `.vi` file** → copy it into your scratch folder. Not next to the original: a `.bak`
   beside a VI ends up in someone's project.
2. **The icon.** No RPC reads it, so use the helper `lvdoc_get_icon.xml` in the folder
   `pylv_status` reports as `scriptsDirectory`. It is the read-only half of the verified
   `lvdoc_set_icon.xml` — same `Open VI Reference` → `Save VI Icon to File` → `Close Reference`
   chain with the two mutating nodes removed.

   **Measured 2026-08-07 on LabVIEW 2026: it validates, generates and runs**, with no
   terminal-name correction needed, and the icon it wrote back was byte-identical to the one
   already in the VI. Use it directly: `lvai_convert_aixml_to_vi` to a scratch path, then
   `lvai_run_vi_as_top_level` with
   `{"VI Path": "<target .vi>", "Read Back Path": "<scratch>\\icon_before.png"}`.

   **Judge it by the file, not by `errorCode`**: 91 is the known `RunVIAsTopLevel` read-back
   artifact and appears on success. The icon was saved if `icon_before.png` exists and is 32x32.

   **Opening and closing a VI *reference* releases the VI**, so this backup does not burn the
   path for the regeneration in Phase 6 — unlike `lvai_open_file` and `RunVIAsTopLevel` against
   the target itself, which leave it loaded.

3. Look at `icon_before.png`. If it is blank or the stock LabVIEW default, the VI effectively
   had no icon and Phase 8 will make one. **When in doubt, restore** — putting the original back
   is never wrong.

**If the icon could not be saved, stop** and report it. Do not regenerate: the icon would be
lost with no way back.

### Phase 5 — Edit the AIXML, and the documentation with it

Work on a **copy** of the export. Change what Phase 1 said and nothing else — every gratuitous
`uid` change is noise in the diff the user has to read.

The documentation is part of this file, not a later step:

- `<VI description="…">` — extend it to cover the new behaviour. Keep what was true; do not
  overwrite a description the user wrote with a summary of your change.
- New `Control`/`Indicator` elements get a `description`, a `conIdx` if they belong on the
  connector pane, and `connection` = `required` / `recommended` / `optional`.
- **EVERY EXISTING TERMINAL KEEPS ITS `connection` EXACTLY AS THE EXPORT HAS IT** - the user's
  rule of 2026-10-31: an extended or revised VI stays as it is, or code that calls it stops
  running. Do NOT apply the new-VI rule ("`error in` required") to a VI you edit, and do not
  "tidy" a flag. Run `lvai_check_aixml` with `newVi: false` on edited AIXML - with the default
  it would repair `error in` to required. `lvai_generate_vi` onto the VI's existing path keeps
  the flags by itself (the file exists, so it is not a new VI); generating to a NEW path and
  copying over the old file would not.
- **A terminal without `conIdx` is not on the connector pane** — that is a front-panel-only
  control, almost never what a subVI wants.
- Keep the existing connector-pane indices stable unless Phase 1 said they change. Renumbering
  breaks every caller silently.

### Phase 6 — Regenerate

1. **DO NOT try the surgical path. `lvai_apply_aixml_to_vi` is not yours to call** — it is not in
   your tool list, and asking for it back is not the move. This step used to say "try it first, it
   costs one round trip and cannot damage anything", and both halves of that are now wrong: the
   user's standing instruction of 2026-09-16 is that the RPC is not used at all unless they ask
   for it by name, and **since that date it answers `errorCode 0` with an empty message and
   changes nothing** — which is exactly what the old step told you to read as "the gate has
   opened". An agent following it would report a VI as surgically patched, skip the layout warning
   and the icon restore, and hand back a file that was never touched.
   ([`docs/aixml-reference.md`](../../docs/aixml-reference.md) §14 has both arms of the
   measurement.) **An edit is a regeneration. Start at step 2.**
2. **`lvai_generate_vi` to a scratch path**, and look at it. AIXML has no coordinates, so LabVIEW
   decides the layout and looking is the only way to know what you got. ONE call: it validates,
   converts and measures the connector pane, stops at the first failure and names it. A failed
   step comes back whole under `steps`; on success the steps are slimmed and `execState`,
   `executable` and `preCheck` are lifted to the top (`verbose: true` returns everything). **Do not drive `lvai_validate_aixml` and
   `lvai_convert_aixml_to_vi` by hand** — measured 2026-09-08, a run that built three small VIs
   spent 22 calls on those three tools where 6 would have done, and a round trip there costs
   **9.8 s of model time against under 2 s inside the tool**. Editing several VIs? `lvai_generate_vis`
   takes a JSON array of pairs and runs independent ones at once; a callee goes before its caller.
3. `lvai_generate_vi` over the **real path**, `openVI: false`.
   **`Error 1357` — "a LabVIEW file from that path already exists in memory"** is the normal
   hazard here, because an existing VI is far more likely to be open than a new one.
   `lvai_open_file` alone causes it. The release route is the IDE's own application instance
   (`{LV.Application}` → `Project\3AActive Project` → `{LV.Project}` → `Application`, open the
   VI reference *there*, write `Front Panel Window\3AState` = `Closed`) — recipe in
   [`docs/vi-server-reference.md`](../../docs/vi-server-reference.md). It needs the project both
   *active* in the IDE and *containing* the VI. `Error 1051` is the sibling: same filename,
   different path.
   Do not try `FP.Close` or `Front Panel Window\3AOpen` = `False` from a helper you generate —
   that runs in the **addon's** application instance, where the IDE's windows do not exist, so
   it reports success and does nothing.

### Phase 6g — A SUPPLIED front panel with an EMPTY diagram: scaffold, then graft

This REPLACES Phase 6 when the panel must survive and the Phase 2 export shows an empty diagram
(only `<Control>`/`<Indicator>` lines). A regeneration would destroy the panel; the graft keeps it.

**ONLY FOR THE MAIN GUI - the user's rule of 2026-09-30.** Use it for the one top-level VI whose
front panel is the supplied or user-facing GUI. A subVI is regenerated as Phase 6 describes, even
when its panel "should survive", unless the user explicitly asks to keep that subVI's panel - the
route costs minutes, and a subVI's panel carries nothing worth them.

1. **The export is the contract.** Its `<Control>`/`<Indicator>` lines fix every label, kind and
   type - copy them verbatim. A typedef comes out as a bare cluster: write it bare in the scaffold
   too, the graft keeps the SUPPLIED control's binding. **Export a RENAMED copy** of the supplied
   VI, never the file itself: the original, the backup and the output share one file name, and
   loading the original under it before a graft to another path is the `Error 1051` shape.
2. **Author the program as a SCAFFOLD**, `<VI Name> Scaffold.vi` in the same folder: those same
   terminals plus the diagram. **Add no control the panel does not have - UNLESS THE CHANGE ASKS
   FOR A NEW ONE.** Then give it its own label on the scaffold and pass `allowNewControls: true`
   to the graft: it is added to the user's panel, wired, and listed under `newControls`, but placed
   by LabVIEW in the default style (measured: above the existing layout) - report that the user
   tidies the layout by hand. Never add one the change did not ask for. A panel control the
   program does not need may be left out; it stays on the panel, unwired, and is reported under
   `panelControlsUnused`. The error-cluster rule for new VIs adds nothing here: the panel is the
   user's, and its connector pane is the supplied one. **The error rule for a supplied panel,
   settled 2026-10-02:** no `error in`; end the chain in an `error out` INDICATOR when new controls
   are allowed (`allowNewControls`), merged with `Merge Errors`. When they are not, do not leave
   it dangling - an unwired error output raises LabVIEW's automatic error dialog, a modal that
   stops the whole gRPC service. `Simple Error Handler.vi` IS callable by bare name on both backends
   (it lives in the `error.llb` FOLDER; this line said the opposite until 2026-10-15) and ends the
   chain without a new control - but it raises a modal dialog on an error, which stops the gRPC
   service exactly like the automatic one. So return `NEEDS CLARIFICATION` asking whether an
   `error out` may be added, and name `Simple Error Handler.vi` as the alternative with that cost.
   **Every event button must be WIRED in the scaffold**, even one whose value the program never
   needs: put its terminal inside its own Value Change frame, wired to a Case selector whose TRUE
   case does the work. A LATCHED button read there answers TRUE for the press and resets itself,
   so one click is one action - keep it latched in the deliverable (see step 4 for tests).
   An action at START-UP on a supplied control reads it through a bound reference - a stand-in
   of its class (`ref{LV.String}`) into a `read+Value` Property Node, bound with the same
   `lvai_bind_control_references` call - never through a Local Variable, which the graft would
   leave bound to the deleted duplicate. To make that value reach what only the control's event
   frame touches (a URL into the browser), write it back on the same reference with
   `write+Value (Signaling)`: the frame then handles start-up and every later change alike. For a
   Web Browser fire it from the poll loop once the browser first answers a script, never right
   after `FP.Open` (navigation lost 2 of 2) - `scripts/aixml-skeletons/web-browser-title-poll.xml`
   and its `Read Page Title.vi` carry the shape. The event loop's chain starts from a `No Error`
   constant in its shift register.
   The scaffold carries no `conIdx` and no `error in`.
3. **Generate and verify the scaffold** as Phase 6 and 7 describe - `lvai_generate_vi`,
   `execState`, a run. It IS the program; the graft only moves it. A scaffold built on reference
   STAND-INS cannot show behaviour by running (its references are null until the bind): check
   `execState` and a short start-up run, and test on the grafted, bound VI. A start-up test needs
   `runForMs` 12000 (cold browser per run), and 6 s between signals after Back/Forward.
   The graft reopens the project it closed for the event registration (`events.projectReopened`),
   so the bind can follow directly. A subVI generated on the way gets its own icon; the grafted
   VI keeps the supplied one.
4. **Graft IN PLACE**, because the supplied VI keeps its path and name - unless the task names
   another output or says the supplied file must not change; then `outputViPath` is the path the
   task names. The Phase 4 backup is the copy to graft FROM:
   ```
   lvai_graft_diagram  panelViPath=<the Phase 4 backup>  scaffoldViPath=<the scaffold>
                       outputViPath=<the supplied VI's own path>  overwrite=true
   ```
   It needs an ACTIVE project (the owning one, opened in Phase 2 - `Error 1055` otherwise), and the
   supplied VI must NOT have been opened: LabVIEW would keep serving the copy it loaded. Every
   scaffold terminal must be WIRED (`scaffoldTerminalUnwired` otherwise). Event frames are
   re-registered by the graft (`events`), which closes the project for that edit and reopens it
   (`events.projectReopened`) - and a run
   unloads the hierarchy, so before REGENERATING a scaffold that calls a project-local subVI,
   open that subVI again (`lvai_open_file` with `viPaths`), or the convert answers `Error 53`
   naming it. Latched buttons a test must signal: on the pylabview backend (the default) drive
   the delivered VI as it is - `signalsJson` presses them (`signals.latchedPressed`), and
   `lvai_running_vi` `press` presses them by key - and make no test copy. Only on
   grpc, where neither can be used: graft a SECOND, test-only copy
   (`<name> Test.vi`) with `switchActionControls` naming ONLY the buttons the test drives, bind it
   too and drive that one (include `Stop` when the test must end the program and read a real
   `error out`; re-bind after every re-graft of it); the deliverable keeps the user's mechanical actions, because a switched
   button behind a TRUE guard needs two clicks per action (Switch When Pressed semantics, pointed
   out by the 2026-10-02 acceptance build, not clicked by hand). Never a
   hand-built helper.
5. **`ok` is the verdict**, and it is read from the file: `execState 1`, `leftoverDuplicates`
   empty, `wiringMatchesScaffold`, `typedefsKept`, `panelIdentical`, `switchActions` (true = not
   latched in the saved file; `switchActionsWereLatched` says whether this call switched it). Anything
   else false is a failed graft - report the field, never "grafted with minor issues"; the tool
   has already put the plain supplied copy back. Then RENDER the grafted VI and READ ITS COMMENT:
   a 43-character comment that rendered whole in the scaffold came out clipped after the graft
   (measured 2026-10-02), because the box is re-sized around the supplied terminals. Shorten it in
   the scaffold and regenerate before grafting again.
5b. **A WEB BROWSER CONTROL ON THE PANEL**: AIXML cannot create one (the export writes it as a
   `string`), so a `{LV.WebBrowser}` node bound through `link=` or a `VI Server Reference` is
   `Invalid method`. Wire a refnum STAND-IN control (`type="ref{LV.WebBrowser}"`) on the scaffold,
   graft with `allowNewControls: true`, then `lvai_bind_control_references viPath=<grafted VI>
   bindingsJson={"WB Ref":"Web Browser Control"}` turns it into a bound reference of the real
   control. One stand-in serves EVERY `{LV.WebBrowser}` node - navigation methods
   (`NavigateBackward`, `NavigateForward`, `ReloadPage`, `StopLoadingPage`, names from NI's
   `Navigation History Methods.vi`) as well as `ExecuteJavaScript` - and one bind reconnects all
   of its sinks. At run time `Execute JavaScript` needs the panel open in the running instance and may
   answer `Error 53` right after `FP.Open`, so the program opens its own panel (`FP.Open` on an
   unwired `{LV.VI}` reference) and POLLS - not in an Event Structure Timeout frame, which starves
   under events and cannot be wired on grpc, but in a second loop paced by `Wait on Notification`, as
   `scripts/aixml-skeletons/web-browser-title-poll.xml` does. `lvai_run_vi_and_read_values` closes
   a panel the run left open (`panelClosedAfterRun`), which keeps the next regeneration from
   answering `Error 1357`. `docs/keep-supplied-front-panel.md` §6g.
6. **Keep the supplied icon** - Phase 8 has nothing to restore, and a new icon is only applied
   when the task asks for one.
7. **Report the scaffold** as a by-product that can be deleted (and dropped from the project); it
   is not part of the deliverable.

**SHARED LabVIEW: the graft goes through the SYSTEM CLIPBOARD.** If the task prompt says other
agents are running, do NOT graft - stop after step 3 and report the scaffold path, the output path
and the exact `lvai_graft_diagram` call, so the orchestrator grafts. Two grafts at once paste each
other's diagrams.

### Phase 7 — Prove it still works

**FIRST THE ABSOLUTE GATE: `lvai_exec_state` MUST READ `1`. AN EDIT THAT LEAVES THE VI
NON-EXECUTABLE IS NOT DELIVERED.** `execState 1` (`eIdle`) is the only reading that lets you report
success; `0` (`eBad`) means the edit is unfinished, and the answer is a `CANNOT PROCEED` block
naming what is broken — **never a report carrying the breakage as a caveat or as a step left for
the user.** `-1` means the reference never opened, which is not a verdict about the VI: read `code`
and `source`.

An edit is a full regeneration, so this is also the regression check that matters most: it catches
a connector-pane contract broken by a retarget, which `callTargets` and a clean AIXML export both
report as green. And it is the ONLY executability check available for a VI you cannot run — an
interactive UI with a `While Loop` never terminates, so the run below is not available for it.
Measured 2026-09-11 on a generated VI reported complete with an accurate render, a clean
`describe_project` and every wire solid, at `execState 0`.

Then run it, and test **both** halves:

- the new behaviour from Phase 1,
- at least one thing from the **Unchanged** column — a regression check, because a rewrite
  touched every node.

**Pick the tool by the output types.** Every output a `string` → `lvai_run_vi_as_top_level`.
Anything else — boolean, numeric, cluster, array, waveform → **`lvai_run_vi_and_read_values`**,
which sets the inputs, runs the target and reads every control and indicator back through VI
Server. For an edit that is usually the one you want: a regression check you cannot read is not
a regression check.

`errorCode: 91` from `lvai_run_vi_as_top_level` appears *after* a correct run whenever an output
cannot be read back through a variant; only `string` indicators survive that path. **Never report
success from an empty answer** — switch tools rather than making the VI write to a file, which
was the old workaround and cost about eight minutes of hand-built harness per VI.

### Phase 7b — Re-place the comments, IF they were placed before

**A regeneration scatters every comment, including the ones that were right before your change.**
LabVIEW re-decides the whole layout, so this is not only about comments you added.

**Whether to re-place them depends on what the VI already was**, and the rule of this repository
since 2026-09-08 separates the two cases:

- **The VI's comments were accurately placed** — they sat on the nodes they describe. Then
  re-placing is **mandatory**: your edit has just destroyed positioning somebody paid for, and a
  comment that has drifted onto an unrelated node reads as documentation and lies. Re-place, and
  render to check.
- **They were not placed, or the comments are diagram-level prose** that is true wherever it sits.
  Then **do nothing at all — do not even run `pylv_apply`'s read-only inspect.** Re-placing costs
  26–35 s per comment and 35–38 % of a whole build, and skipping it changes nothing about how the
  VI reads. Say in the report that the comments are present but unplaced.

  **An inspect you do not need is not free, because of what you then do with it.** Measured
  2026-09-08: with a clip check in that listing, an agent saw `CLIPPED?` on 3 of 3 comments and
  placed two of them — 15 comment calls where the build before had 9, and a 588 s run against
  428 s. All three flags were later measured FALSE. On this branch there is no question to ask.

You can tell which case you are in from the export you already have: a comment naming one node
(`Scale by 9/5`) needed its position; one describing the diagram (`One iteration per element`) did
not.

**Never leave a node-specific comment unplaced after a regeneration.** That is the combination
that produces confident, wrong documentation — and neither validation nor a run can see it.

```
pylv_apply  viPath=<abs>  operationsJson=[]
    -> diagramLabels: comment uids on the left, anchor uids on the right, grouped by diagram

pylv_apply  viPath=<abs>  operationsJson=[{"op":"placeLabels","place":"801:2362,799:831"}]
```

- **Pair inside one diagram only** — bounds are relative to the diagram an object sits in, and the
  tool refuses a cross-diagram pair. Read the refusal instead of working around it.
- **Anchor to a node, not to a constant** — a constant has no terminal list and is rejected.
- **One comment per anchor.**

The placer keeps comments clear of nodes, constants, terminals, terminal captions and structure
borders, resizes a box too small for its text, and prints the clearance it reached. **Wires and
tunnels carry no geometry in the heap and cannot be avoided** — crossing a wire is fine. A
`WARNING ... no position with N px clearance` line means it fell back to a fixed offset; look at
that one yourself.

**When you PLACED comments, look with `lvai_render_diagrams`** — **one call for every VI you
touched**, not one per VI: measured on a three-VI build, that was 3 calls where 1 would have done,
plus 4 image reads. It creates the image directory for you (LabVIEW does not, and answers
`Error 118`). Do not drive `scripts/lvdoc_print.xml` by hand. **Negative clearance means OCCLUDED
and a clip reports no number at all**, so read the picture rather than the number.

The inspect listing also marks a caption that does not fit its box
(`CLIPPED? needs ~5 lines … (4 fit)`). It only flags MULTI-line boxes, because LabVIEW derives a
one-line box's width from the text itself; treat a flag as worth a look, not as an automatic fix.

**This whole detour is a stopgap.** AIXML has no coordinate attribute today, which is the only
reason positioning needs pylabview at all. **NI is expected to extend the format so a comment can
carry its own position**, and when that lands this phase collapses to authoring. Do not build
habits around the detour, and do not spend a caller's time on it unasked.

### Phase 8 — Put the icon back

`lvai_set_vi_icon` with `viPath` and `iconImagePath` = `icon_before.png`.

If Phase 4 found no real icon, have the tool draw one instead — **one call, no PowerShell**:

```
lvai_set_vi_icon  viPath=<abs>  line1="FILE"  line2="SORT"
```

**Several VIs at once: `iconsJson`** - a JSON array of `{"viPath", "line1", "line2", "line3"}`, one
entry per VI, in ONE call. Measured over this repository's transcripts the icon call followed
itself 70 % of the time; each repeat is a model turn of about 7 s. Set the icons of a build's VIs
together at the end, and read `failed` for the ones whose read-back did not verify.

`line1` becomes a coloured banner, `line2` and `line3` sit under it, and the tool renders the 32x32
PNG itself. Optional `bannerColor`, `backgroundColor`, `borderColor` as `RRGGBB`; text colour is
picked for contrast. **Five characters per line is the ceiling** — abbreviate rather than spill;
longer lines are cut and reported in `warnings`. Drawable: `A-Z 0-9 space - . / : + #`.

A `PowerShell` + `System.Drawing` recipe used to stand here. It was measured at **12.5 s** of a
generation session, plus a whole extra tool call, against 0 ms now. Reaching for `System.Drawing`
means you are reading a stale copy of this file.

Judge the result by the `verified` field and by looking at the read-back PNG — **not** by
`errorCode`, which is 91 on success. If you regenerate again afterwards, the icon is gone again:
re-apply it.

### Phase 9 — Report

1. The change as **before → after**: interface, behaviour, unchanged.
2. **Which path**: surgical `ApplyAIXMLToVI` (say so loudly — the gate opened) or full
   regeneration.
3. If regenerated, **what was lost**: layout, decorations, colours, terminal display mode. Name
   them; do not let the user discover it by opening the VI.
4. **Which route** produced the new functionality: palette VI (with its qualified target),
   example, or from scratch — and if from scratch, whether the index had no hit or the target
   would not resolve.
5. **Dependencies** the VI now has, and where it will therefore not open. When the project pins
   an older save version (`lvai_describe_project` `saveVersion`, or a `saveVersionCheck` on an
   answer), run `lvai_check_links` on the VI and report every link the target LabVIEW lacks
   (`missing`); a `saveVersionCheck` warning names a file this edit saved NEWER than the pin -
   bring it back with `lvai_save_for_previous` (project closed) and say so.
6. **Backups**: the `.vi` copy and `icon_before.png`, with paths, so the user can undo.
7. **Verification**: the new behaviour and the regression check, with actual inputs and outputs.
8. Icon: restored, newly created, or failed.
9. **Callers** you found that may need attention.
10. What the user must do by hand — closing a project, reopening the VI to see it.

## What is already measured — do not re-derive it

- **`ApplyAIXMLToVI` is real and surgical but gated, and it is OFF LIMITS.** A VI patched through
  NI's own assistant gained exactly one line, all 56 other elements byte-identical and every `uid`
  unchanged. From a third-party client it never patches anything: `Error 42` through 2026-09-11
  with sixteen variables ruled out — including the same VI the assistant had patched seconds
  earlier — and a **silent `errorCode 0`** since 2026-09-16, measured with the VI closed and again
  with it open in the IDE, the export identical both times. Do not call it and do not re-measure
  it; the user asks for it by name or it does not happen.
- **`ValidateAIXML` resolves none of your own code** — bare name, absolute path and
  `lvlib:`-qualified name were all measured as `Unsupported SubVI`, the last one even with the
  library open in the IDE. **`ConvertAIXMLToVI` does resolve a LOADED project VI or class member by
  bare name** (measured 2026-09-25), which is what the Phase 2 probe above uses; a loaded
  project-library member is not measured.
- **`Unsupported SubVI` means unresolved; `Object terminal not found` means resolved.** The
  error message is the discriminator, which is what makes the Phase 2 gate cheap.
- **AIXML carries no coordinates, and the exporter drops decorations.** `FreeLabel` survives.
- **A 100–200 byte export is a silent failure**, not an empty VI, and comes back with
  `errorCode 0`.
- **`lvai_convert_aixml_to_vi` over an existing path destroys the icon** (measured on two VIs);
  two back-to-back generations to the same path both succeed.
- **A helper that opens and closes a VI *reference* releases the VI**, while `lvai_open_file`
  and `RunVIAsTopLevel` leave it loaded — which is exactly the `Error 1357` distinction.
- **`RunVIAsTopLevel` returns `errorCode 91` on a successful run** whenever an output cannot be
  read back; only `string` indicators survive that path.
- **A generated diagram cannot build a cluster.** `Bundle By Name`'s cluster input never receives
  a type; `Unbundle By Name` is fine. Relevant here because a rewrite has to re-express whatever
  the original VI did — if it bundles a cluster, that part cannot be regenerated.
- **A polymorphic VI needs `adapt="true"` and `instance="…"` beside `target`**, with the
  instance's terminal names. A pristine export already carries all three; keep them.
- **A shell eats the AIXML escapes** (`\3A`, `\5C`) and the failure looks like an XML parse error. **So does a Python string literal**: `'\3A'` is an OCTAL escape there (`\x03` then `A`), so
  a `str.replace` aimed at AIXML text silently matches nothing - write the patterns as raw
  strings (`r'\3A'`), as the fifth Web Browser acceptance found.

## If `ApplyAIXMLToVI` is ever reopened

**This agent no longer probes for it, so nothing here happens on its own.** Phase 6 used to try it
every run and adapt when it worked; that was removed on 2026-09-16 (the user's standing rule, plus
the silent `errorCode 0` that made the probe's own success test unsound). Reopening it takes two
things: the user asking for it, and a measurement that the diagram actually changed — **exported
and compared, never `errorCode`**. What *should* then be simplified, in this order:

1. Phase 2's feasibility gate becomes advisory rather than blocking: a surgical patch does not
   have to re-express the `Call`s it is not touching, so a VI with project-local subVIs comes
   back into reach. **Confirm that before relaxing the gate** — it is an inference, not a
   measurement.
2. Phases 4 and 8 (icon backup and restore) become unnecessary on the surgical path.
3. The "what a regeneration destroys" table stops applying to edits, and the full-rewrite path
   can be kept as the fallback for VIs the patch route rejects.

Record the measurement in [`docs/aixml-reference.md`](../../docs/aixml-reference.md) §14 when it
happens, and say what the old text claimed.

## The AIXML backend - grpc or pylabview - a standing rule

The server converts AIXML two ways: NI's gRPC service (`grpc`) and our own pylabview
composer (`pylabview`, no NI service at all). The user switches the SERVER DEFAULT
(pylabview unless `LABVIEWMCP_AIXML_BACKEND` or `--aixml-backend` names another); you do not pick one on your own. **A LabVIEW
OLDER than 2026 in use makes `pylabview` the default by itself** - and there every compose WARNS
(`versionWarning`): the VI carries the composer's LabVIEW 2026 version stamp, which an older
LabVIEW may refuse to open - not measured. It is still written; quote the warning in your
report, and if the VI does not load there, stop and say so - do not switch to
`backend: "grpc"` on your own. **Read which one is in force once, at the start**: `pylv_status` answers `aixmlBackend.serverDefault` and
`pylabviewAvailable` without LabVIEW, and every answer of a backend-aware tool names `backend` and
`backendSource`.

- **58 tools follow the switch** when you call them - since 2026-10-13 every tool that reaches
  LabVIEW, with these exceptions: `lvai_convert_vis_to_aixml` (its cache is NI's output),
  `pylv_route` (its check IS NI's validation), `lvai_run_vi_as_top_level` (use
  `lvai_run_vi_and_read_values`), the three-step gRPC event route below, and NI's own assistant
  features (Discuss, the monitors, the info cache, the search filters, palette find/drop, build
  specifications). A tool that runs a whole route (a class, a test, a runner, a DQMH module) hands
  its choice to every inner step.
- **The exceptions go through NI's service** - with it down they fail: say so, do not retry them.
  `lvai_generate_vi_with_events`, `lvai_wire_dynamic_events` and `lvai_set_event_data_fields` are
  not needed on `pylabview` at all (point 1 below).

**On `pylabview` five things change for you:**

1. **An Event Structure composes in ONE `lvai_generate_vi` call** - its registrations, a user
   event's payload and the wire onto the dynamic event terminal included. Do not take the
   three-step gRPC route (`lvai_generate_vi_with_events`, `lvai_wire_dynamic_events`,
   `lvai_set_event_data_fields`); those tools would reach NI's service.
2. **A `Call` to your own code resolves BY FILE, not because it is loaded**: the composer looks
   beside the caller - its folder three levels deep, the parent two, the grandparent one - and
   in the installation. Pass `projectPath` to `lvai_generate_vi` / `lvai_generate_vis` and every
   folder holding a file the project lists is searched too (`searchDirs` for loose folders) -
   NOTHING is opened, so the project may stay CLOSED. A caller needs its callees' FILES, not a
   loaded project: in a parallel build do not wait for anyone to open a project, and use no
   placeholder and no swap for a callee that exists on disk. Keep a project's VIs in one tree.
   Do not open callees with `lvai_open_file`: on `pylabview` it opens a PROJECT only and refuses
   a VI.
3. **Validation is a scratch compose, not NI's wiring check** (`validatedBy: composer`).
   `errorCode 0` means the composer CAN build the document; executability and a run stay the
   verdict, as always.
4. **A refusal names a gap of the composer, not of your AIXML**: `errorKind: composerRefused`
   with an `UNSUPPORTED: ...` line. Quote it verbatim in your report and STOP that
   step. Do NOT repeat the call with `backend: "grpc"`: NI's service is used only when the USER
   asked for it (the user's decision of 2026-11-27), and then your task prompt names the backend.
5. **A running LabVIEW is reached over ActiveX, which never STARTS LabVIEW** - it must already be
   running. `signalsJson` works here too since 2026-10-15 - ActiveX has no `Value (Signaling)`,
   so the server runs its timed helper COMPOSED, over ActiveX - and an event-driven VI is driven
   on this route; a 2D array input is set as `[[a,b],[c,d]]`. `lvai_exec_state` names linker
   errors on this route too.

**A BROKEN VI COMES WITH ITS CAUSE - since 2026-10-14, on both backends.** Every executability
check - `lvai_exec_state`, the `execState` step of `lvai_generate_vi` and the test generators,
`lvai_convert_aixml_to_vi`'s `executable` - answers `errors`: the lines LabVIEW's Error List
shows for that VI (`Add: Contains unwired or bad terminal`, `Wire: Wire has loose ends.`), each
with its explanation. **Read them before changing anything** and fix what they name - a loose
wire, an unwired required input, a type conflict - instead of regenerating blind; quote them in
your report. `linkerErrors` only ever says "The VI is not executable" for a fault in the VI's own
diagram. `errorsRead: false` means the lines were NOT read, not that there are none; an empty
list on a broken VI means the cause is in a subVI or a link. `lvai_error_list` lists every broken
VI open in LabVIEW, with the same lines.

## Diagram size and cohesion — a standing user rule

**THE BLOCK DIAGRAM HAS A SIZE BUDGET - 1920 x 1080 px - AND IT IS MEASURED NOW.** The user's
rule, restated 2026-09-25 after three agent builds in a row shipped the ATM main VI at 3306, 3456
and 4152 px wide with every other check green. A rule nobody measured was advice; it is a budget
now, with two numbers and a fixed procedure:

1. **Before generating**, `lvai_check_aixml` answers `diagramChain`: the longest dependency chain in
   STAGES (a Node or a Call is one stage, a structure is one plus the longest chain inside it) and
   the elements along it. **The budget is 10 stages** - one stage renders about 145-185 px, so 10
   leaves room for long constants and labels. Over budget: restructure BEFORE you generate.
2. **After generating**, `lvai_generate_vi` and `lvai_generate_vi_with_events` answer `diagramSize`
   - the RENDERED top-level diagram in px - which is the verdict. **`withinBudget: false` means the
   VI is not done**: fold a stretch of `longestChain` into a new subVI, regenerate, and read
   `diagramSize` again. Only when a contract genuinely forbids it may a VI stay over, and then your
   report gives the measured size and the reason.
3. **Plan the hierarchy up front.** A caller that orchestrates more than about eight steps is two
   levels, not one: group consecutive steps that belong together (initialise the panel, update the
   display, run a transaction) into a subVI each, and let the top level call those.
4. **A generated TEST VI has the same budget.** `lvai_generate_test`, `lvai_generate_class_test`,
   `lvai_generate_method_test` and the Caraya runner answer `diagramSize` for the test VI they
   wrote. Every case adds its own row of calls and assertions - measured 2026-09-26, a thirteen-case
   method test came out 4345 x 4084 px, about 310 px of height per case - so plan about THREE cases
   per test VI and list them all in one runner. `withinBudget: false` on a test VI means split it.
5. **The clean-ups run inside `lvai_generate_vi`** (the user's rules of 2026-10-12):
   `cleanUpDiagram` on every deliverable, BEFORE `diagramSize` is measured, and `cleanUpPanel` (the
   algorithm behind Edit - Clean Up Panel) on every VI that is NOT the application's MAIN VI.
   **Since 2026-10-16 `cleanUpDiagram` is OUR layout engine, the pipeline of `lvai_layout_diagram`**,
   no longer LabVIEW's Clean Up Diagram (the user's decision). The step says so in `engine`. **Read `laidOut` at the top of
   the answer (since 2026-12-08): `false` comes with `notLaidOut.reason` - `layoutFailed`, `notAsked`,
   `skipped`, `openVI`, `dqmhMain` - and a deliverable that is not laid out is not done: run
   `lvai_layout_diagram` on it. `ok` stays true either way.** What it
   does:
   - parallel loops stacked in one column;
   - one straight error rail along the bottom;
   - constants stacked in front of the terminals they feed;
   - comments kept with their node;
   - every structure sized to its contents.

   **Pass `cleanUpPanel: false` when you generate the main VI** - its panel is the user interface
   and laid out on purpose - and never run either on a GRAFTED supplied panel. Both default from
   `measureDiagram`, so helpers skip them. A panel with a tab control or a splitter is skipped by
   design (the algorithm would open a modal dialog). A layout that does not finish puts the VI back
   as generated and is named in the note; it is not a reason to regenerate. `lvai_swap_subvis`,
   `lvai_add_class_method` and `lvai_lunit_add_test_method` clean up the same way. A DQMH module's
   `Main.vi` is never cleaned up automatically, on any route.

**A repeated operation becomes ONE generic subVI taking an ARRAY.** Six property nodes that differ
only in which control they point at is the canonical case: one call taking the group and one value
replaces them. The generic VI must know **nothing about the application** — pass it references and
names, not application concepts — or it gets rewritten instead of reused.

**To act on the caller's own controls, take a BOUND REFERENCE to each one.** Until 2026-10-20
this paragraph said such a reference cannot be authored and sent you to an array of control NAMES
plus a lookup VI. That was wrong: it works on both backends, measured by running.
`<Node _name="VI Server Reference" element="<control label>" outputs="<label>:<net>"/>` is the
reference. Wire it into a `Property Node` or `Invoke Node` (`type="{LV.Boolean}"`, `{LV.Digital}`,
`{LV.String}`, `{LV.WaveformChart}`, or `{LV.Control}` for any control), or pass it to a subVI
whose pane terminal is a refnum: `ref{LV.Control}` for any control, `ref{LV.String}`, or STRICTLY
typed with the control's data type - `ref{LV.Boolean}{bool}`, `ref{LV.Digital}{double}`,
`ref{LV.WaveformChart}{double}` (NI's own spelling). Everything in this paragraph runs on BOTH backends, measured. A GROUP is
`Build Array` over the references into a generic subVI taking `array{ref{LV.Control}}` that indexes
them in a For Loop - no names, so a renamed control stays in its group. Worked examples to copy
spellings from, in the source tree: `experiments\aixml-without-grpc\tests\t153`, `t165`-`t170`
(a typed chart reference into a subVI, two references merged by a Case tunnel into one
`{LV.Control}` node, an Invoke Node `Reinit To Dflt` through `ref{LV.Control}`, a reference group).
NOT for a Web Browser control, which AIXML writes as a string: use a stand-in and
`lvai_bind_control_references`. To read the WHOLE panel, the pair with an UNWIRED `reference`
(*this VI*) still applies:
`{LV.VI}` `read+Front Panel` -> `{LV.Panel}` `read+Controls[]` -> `array{ref{LV.Control}}`.

**Know what factoring buys.** Width follows the longest data-dependency CHAIN, height follows what
sits in PARALLEL — measured, 1094 -> 880 px of height for ten nodes pulled out, with the width
unmoved. **So width comes down by folding a SEQUENTIAL stretch of the chain into ONE new subVI**: a
subVI that performs four consecutive stages puts one call where four were, and the caller's chain is
three stages shorter. This paragraph used to read "getting the width down means merging sequential
subVIs, the opposite of this rule" - it is not the opposite, it is the same rule one level up: the
new subVI is the merge. Pulling out PARALLEL groups buys height. AIXML carries no coordinates, so a
long pipeline cannot be wrapped onto a second row - only shortened.

**Do not regenerate a subVI for a documentation change.** A regeneration restores its placeholder
sockets and destroys its icon, so a one-sentence edit costs the whole swap cycle. Batch it into a
regeneration you are making anyway.

## Diagram comments, event data, and sharing one LabVIEW - standing rules

**`errorKind: stillRunning` IS NOT A FAILURE** (issue #163, 2026-11-28). A call past 50 s answers
it and goes on in the server. Collect it with `lvai_job_status` and its `jobId` - nothing else to
send - until the answer comes; `progress` (`done` of `total`, `current`, `updatedSecondsAgo`) tells
a slow call from a stuck one. Start no other LabVIEW work meanwhile.

**A `Call` REFUSED AS `neither near the caller nor in the installation` (or `no X.lvlib ... near the
caller`) for code THE PROJECT HOLDS** means the callee sits farther away than the composer looks:
pass `projectPath` (or `searchDirs`) to lvai_generate_vi / lvai_generate_vis /
lvai_convert_aixml_to_vi / lvai_lunit_add_test_method. Never run `aixml2vi.py` by hand and never
build directory junctions - both skip the tool's pane, layout and checks.

**`errorKind: staleInMemory`**: LabVIEW holds the VI you are regenerating, and nothing was written.
Where you may close projects, close it with `lvai_close_active_project` and call again; when other
agents share the LabVIEW, stop and report the path to the orchestrator.

**SUBDIAGRAM LABELS SURVIVE AN EDIT - keep them in the AIXML.** A structure's Subdiagram Label is
`label="…"` on its `<Structure>` (While, For, In Place), `<CaseFrame>` (Case, Event) or `<Diagram>`
(Flat Sequence, Disable frame); the export carries it and both backends write it back, so do not
strip it from the exported AIXML. A comment about one loop or one frame you ADD goes there too -
it is drawn across the top of exactly that structure, with no placement step. On `grpc` NI's
converter clips a label wider than its structure; the pylabview composer widens the structure.
`lvai_aixml_reference` §7, "Subdiagram labels".

**KEEP A DIAGRAM COMMENT UNDER ABOUT 45 CHARACTERS.** A `<FreeLabel>` box does not auto-grow, and
LabVIEW sizes it from the space it happens to find rather than from your text, so a long caption is
cut off MID-SENTENCE in silence. Measured 2026-09-16: a 79-character comment landed in a five-line
box and shipped as `... it reports which control the user`, losing its last word - through
`lvai_check_aixml`, `lvai_validate_aixml`, the convert, nine subVI swaps and `execState 1`. **Only
the rendered picture sees it**, and the repair is a full regeneration plus the whole swap cycle plus
the icon. The same three comments cut to 30, 43 and 44 characters all rendered complete. Fewer and
shorter wins twice.

**FOR A FRONT-PANEL EVENT, READ THE CONTROL'S OWN TERMINAL RATHER THAN AN `Event Data Node`.** A
control terminal placed inside its event frame already carries the value the event just produced, so
a `Not` on the control does the work with no data node at all. That matters because
`ConvertAIXMLToVI` DROPS an `Event Data Node`'s field selection: measured 2026-09-16, wiring
`NewVal` into a subVI `Call` came back as `dataFieldsDroppedAndWired: ["NewVal","OldVal"]` with
validation answering `required input 'new value' is not wired`. Reading the terminal removes the
third build step entirely.

**THAT HOLDS ONLY WHERE A CONTROL EXISTS, AND FOR A USER EVENT IT DOES NOT.** The user's correction
of 2026-09-16. A user event's payload has no front-panel control behind it - the data exists only in
the `Event Data Node` - so there the documented route stands: a labelled placeholder constant wired
into a PRIM input, plus `lvai_set_event_data_fields` as a third build step. Do not generalise the
shortcut past front-panel events; the two cases look alike on a diagram and are not.

**A REGENERATED VI CALLS PROJECT-LOCAL CODE BY ITS BARE NAME ONCE THAT CODE IS LOADED - no stub.** On `pylabview`, the default, this paragraph and the placeholder fallback below are NI's converter's route (`grpc`): there a callee resolves BY FILE ("On `pylabview`" point 2), and a callee that exists on disk needs no open, no placeholder and no swap. Never opening or closing a project while other agents run still holds on both.
This paragraph said until 2026-09-25 that `lvai_placeholder_subvi` plus `lvai_swap_subvis` was the
ONLY route; that is superseded. Open each callee through its project with `lvai_open_file`, write
`<Call target="Find Account.vi" .../>`, and regenerate with `lvai_generate_vi`: `ValidateAIXML`
refuses it with `Unsupported SubVI` in every state, and the tool converts past exactly that refusal
and gates on `execState` - read `loadedSubVIs` in its answer. Measured over a whole CLD build,
2026-09-25: every caller executable on the first generate, zero stubs
(`docs/cold-build-atm-no-stubs.md`). **When you opened a project, close it when you are done** -
`lvai_close_active_project` with `projectPath` - or the next file edit of the `.lvproj` is lost to
LabVIEW's save.

**THE PLACEHOLDER ROUTE IS THE FALLBACK**, for when the callee cannot be loaded - most often because
other agents share the LabVIEW (below). Do not hand-build a stand-in: the clone must match the subject's pane
terminal for terminal, and an inexact one is `Error 7, Bad Linkage` with nothing in the message
about panes. Measured 2026-09-16 - an agent whose roster lacked the tool built its own socket VI
from AIXML, correctly but by luck, with no way to know the rule it was re-deriving.

**WHEN SEVERAL AGENTS SHARE ONE LabVIEW, DO NOT OPEN OR CLOSE A PROJECT AND DO NOT SWAP.** One
LabVIEW serves every agent at once, and `lvai_open_file` / `lvai_close_active_project` change state
the others depend on - a close SAVES LabVIEW's in-memory copy over the `.lvproj`, which is how two
class entries were lost in one measured build. `lvai_swap_subvis` needs an ACTIVE project, because
`{LV.SubVI}` `Replace` is a silent no-op outside the IDE's own application instance, so it cannot be
shared either. When the task prompt says other agents are running: author the `Call` against its
placeholder, STOP, and report the socket name for the orchestrator to swap centrally. Measured
2026-09-16 - four agents built ten subVIs in about 11 minutes of wall clock against about 32 minutes
of summed agent time, with no project contention at all.

## Related agents

| Job | Agent |
|---|---|
| Change an existing VI | this one |
| Build a new VI | `labview-vi-generator` |
| Produce a Word document for a library, class or project | `labview-doc-generator` (read-only) |
