# Typedefs on a generated call: the coercion dot nobody reports

Measured 2026-08-29. Everything here is about one gap, and the gap is structural rather than a
bug: the only route by which a **generated** VI can call **project-local** code loses typedef
identity on the way, and no step in that route says so.

## 1. The route, and where it leaks

AIXML refuses a `Call` to project-local code — `Error 53, Unsupported SubVI`, for a bare name, a
relative path and an absolute path alike. So a generated caller is built like this:

1. `lvai_placeholder_subvi` clones the subject's connector pane into a stub under `user.lib\LV_MCP\`
2. the AIXML calls the **stub**, which AIXML is allowed to create
3. `pylv_apply {"op":"retarget"}` points that call node at the real VI

That works. It also silently drops every typedef on the subject's pane, because **AIXML cannot
express that a control is an instance of a `.ctl`** — the export renders a typedef as the bare type
it wraps and names neither the `.ctl` nor its owning library, at any depth. The stub is therefore
cloned with `bool` where the subject has a typedef'd boolean.

The consequence is a **coercion dot** on every input you then wire a constant to. What passes
anyway:

| step | verdict |
|---|---|
| `lvai_validate_aixml` | `errorCode 0` |
| `pylv_apply` retarget + verify | `ok`, `callTargets` names the right VI |
| `lvai_run_vi_and_read_values` | runs, `error out` clean |
| `{LV.SubVI} Bad SubVI Linkage` | `false` |

Only `{LV.Terminal} Coercion Dot?` — and a human looking at the diagram — sees it. That is the same
defect class as a misplaced connector pane, which is why `lvai_generate_vi` refuses to call itself
`ok` for one.

**`pylv_route` does not catch it either**, and cannot: its Check A validates the untouched export,
which validates *precisely because* the typedef is already gone, and its Check B scans for
unsupported node families, which a typedef is not.

## 2. Strict typedefs are what make it visible

A **non-strict** typedef of a `bool` is a `bool`; wiring a plain boolean constant to it produces no
dot. A **strict** typedef requires the exact type, and that is when the dot appears.

Read a `.ctl`'s kind with `{LV.VI}` `Control VI Type` (`scripts/lvctl_kind.xml`):

| value | meaning |
|---|---|
| 0 | ordinary control |
| 1 | type definition |
| 2 | **strict** type definition |

Measured on a pair of strict typedefs (a boolean and a colour box): both `2`, both produced a dot.

## 3. Reading the pane's typedefs — `scripts/lvbd_pane_typedefs.xml`

The helper was deleted on 2026-12-21; the pane's typedefs are read from the FILE now (§3a). This
section records what it read through VI Server.

`{LV.Control}` carries `Label`, `Is Typedef?`, `Typedef:Path` and `Typedef:VI`. Loop over
`{LV.VI}` → `Front Panel` → `{LV.Panel}` `Controls[]` and read them.

`Is Typedef?` is `uint32{not a typedef, typedef, strict typedef, class private data}`.

Measured on a five-terminal subject: **three** of five carried typedefs — and one of the three was
an **output**. That matters for what you repair: an output terminal gets no coercion dot, because
nothing is wired *into* it; the bare type travels into whatever consumes the wire instead.

`lvai_placeholder_subvi` reports this as `typedefTerminals` plus a per-terminal `typedef` /
`typedefPath`, so the caller learns it before authoring rather than after.

### 3a. On pylabview the pane's typedefs are read from the FILE (2026-12-05)

`TypedefTools.PaneTypedefsAsync`, which feeds `lvai_placeholder_subvi`, `lvai_generate_test` and
the typedef binding after a generated test, no longer runs this helper on the pylabview backend. It
reads the reader's export instead: the reader writes `ctl=` on every Control and Indicator bound to
a typedef, from the file's TDCC links (`docs/aixml-reference.md`, since 2026-11-29). No LabVIEW is
needed. The helper stayed for grpc, removed 2026-12-21. This section and the method's comment said until that day that
the export names neither the `.ctl` nor its library. That was NI's export only.

Measured against the helper on eight VIs (the af branch test's Mode Check, Job Refs, Check
Dispatch, Run Job, Add Done and Is Running, and the housekeeping fixtures Write Drink Type and Get
Cost):

| | helper (VI Server) | file |
|---|---|---|
| typedef controls and indicators, incl. a queue and a DVR refnum of a typedef | named, with `Typedef:Path` | the same names, the same paths |
| a CLASS terminal (`Is Typedef?` = class private data) | reported as `X.lvclass\X.ctl` | absent, because it is no TDCC link |
| a link whose target MOVED (Write Drink Type links `..\..\TypeDefs\Drink Type.ctl`, which is not there) | the same-named `.ctl` beside the VI | the same, once the reader learned it: it resolved nothing until that day |

The placeholder already removed class terminals from the helper's answer (`suppressedTypedefs`).
On the file route that count is 0, and a generated test's `typedefTerminals` no longer counts class
terminals.

### 3b. On pylabview a `ctl=` instance is COMPOSED bound (2026-12-05)

A generated test or placeholder that names its typedef constants with `ctl=` no longer needs
`{LV.Constant} Replace` on pylabview. The composer writes the typedef holder and its TDCC link
itself, and nothing is saved through LabVIEW. Measured on Use Config.vi's control, indicator and
constant, and (2026-12-05, §4a) on a cluster constant with `ctl=` feeding a subVI's typedef input:
LabVIEW's sweep drew no dot there, where the same constant without `ctl=` had one. This paragraph said
"not yet measured: a generated test's constant feeding a subVI call" until then. The heap layout, what is
left to Replace (`typedefNotBound`) and the measurements are in `docs/aixml-reference.md`, "On
pylabview the composer binds it in the file". `lvai_bind_typedef_constants` stays the route for an
EXISTING VI.

**A binding travels with the value (2026-12-15).** The composer wrote a dot LabVIEW does not draw where
a bound constant reached the call through a shift register or a tunnel (PCTests2's and PCTests3's main
VIs; `lvai_coercion_dots` answered 1 on the file route and 0 on `route: "labview"`). It remembered the
binding for the constant's own wire only. Tunnels, shift registers, Feedback Nodes, sequence locals and
the cluster through `Bundle By Name` now pass it on; an indexing tunnel does not, its type changes.
A VI composed before keeps the false dot in its file until it is generated again or LabVIEW saves it.

### 3c. An EXISTING VI's constants are bound IN THE FILE (2026-12-06)

`lvai_bind_typedef_constants` writes the bind into the file by default, with no LabVIEW and no
project (`route: "file"`): `scripts/pylv-bind-typedef.py` over an extract, compiled code
stripped, the VI rebuilt over itself with a backup. Until that day the tool was LabVIEW's helper
only and needed an active project.

What LabVIEW's Replace changes was read from a diff (fixtures in
`tests/LabVIEWMCP.Tests/Fixtures/bind-typedef`): `Caller plain LV.vi` saved by LabVIEW, and
`Caller bound LV.vi`, the same caller after the LabVIEW route bound `Config in` (a cluster
typedef) and `Gain` (a DBL typedef):

- each constant becomes a typedef holder exactly as the composer writes a `ctl=` constant (§3b),
  so the script calls the composer's own `bind_typedef_instances`. The holder sits at the old
  record's position. LabVIEW writes no `savedSize` on a scalar body;
- one TDCC per `.ctl` in `LIbd`, naming the holder uids. In THIS save `Config.ctl` (own cluster
  labelled `Config`, instance `Config in`) got a VICC in `LIvi` and `Gain.ctl` none, and this line
  read a rule off it: "a VICC only where no instance equals the `.ctl`'s TypeDef". That rule rests
  on this one save. Counted 2026-12-14 over 600 randomly drawn VIs of LabVIEW 2026's `vi.lib`:
  1 020 of 1 021 `.ctl` files a VI names in a TDCC also have a VICC (the one without:
  `Registration Mode.ctl` in `Actor Core.vi`, not looked into), and 121 VICCs have no TDCC beside
  them. An outside
  report on LabVIEW 2025 has a VICC for every typedef with a running use, scalars included, and
  none only where every use sits in a disabled frame or the VI was saved broken. Why `Gain.ctl` got
  none here is open. `pylv-bind-typedef.py` reproduces this save (no VICC for `Gain.ctl`), and the
  bound caller loads and runs either way;
- the call's coercion dot goes;
- **BDEx grows by one zero entry per new LIbd link record** (count 1 -> 3: one IUVI before, two
  TDCC added). The first attempt kept the old count. Everything else matched LabVIEW's file after
  normalising, and LabVIEW still refused the VI as "VI has an error of type 200". With the count
  fixed it loads, runs (`[3.5,hello]`, `2`) and has no dots. This line said "one entry per
  holder" until the pane bind (§3d) showed FPEx 0 -> 2 for three holders over two `.ctl` files;
- **the count is the number of records in the link block, not the old count plus the new ones**
  (2026-12-07). The paragraph above said "grows by one zero entry per new record", and the script
  did exactly that. That holds only where the old count already matched the records. The COMPOSER
  writes BDEx and FPEx EMPTY (count 0, whatever the records), and LabVIEW loads that form. On a
  composed caller with three IUVI records, one bound constant grew 0 to 1 beside four records.
  LabVIEW refused the file with Error 74, load error 6 "Could not load block diagram". The answer
  was `ok`; in the branch acceptance it was `ok: false` only for unrelated coercion dots (F1,
  `docs/acceptance-branch-composer-tidy-icon-2026-12-07.md`). LabVIEW's own bind of the same
  caller wrote 4: one zero entry per LIbd record (fixture `bind-typedef/composed`). An empty
  block and a full count both loaded; a count in between is what breaks. The script now writes
  the record count. It appends to the existing entries where the old count matched, and writes
  all zero entries where the old block was all zero. Any other block is written empty;
- LabVIEW also renumbers uids and heap types in walk order. The script does not, and the content
  is the same.

A LabVIEW save of the script's output keeps both links (the reader writes `ctl=` for both
constants afterwards).

The file route REFUSES by name, and the tool then runs LabVIEW's route with `fileRouteSkipped`;
with `route: "file"` it answers `fileRouteRefused` and writes nothing. Refused:

- a VI LabVIEW holds in memory (`viInMemory`);
- a subVI that is not on the diagram, or an ambiguous one;
- a terminal that is no typedef;
- a typedef that a library owns, that holds a typedef, or that is an array;
- a constant of another type, or one already bound (`alreadyBound`).

The verdict is `coercedAtBoundTerminals`, read from the file (§4a): no dot left on the terminals
asked for, on any node of that call. Until 2026-12-07 the verdict was `coercedAfter`, every dot on
the diagram. A bind that had bound every constant answered `ok: false` for dots on other calls (F7
of the branch acceptance). Those dots are still listed in `stillCoerced` and `coercedAfter`, and
LabVIEW's route judges the same way. Executability is not read: use `lvai_exec_state` for it.

**`projectPath` for LabVIEW's route (2026-12-07).** Where the file route refuses (a VI LabVIEW
saved in a pinned project's instance carries a data space, `dataSpace`), LabVIEW's route runs, and
it needs the project open and active. Until that day this tool had no `projectPath`, unlike
`lvai_bind_pane_typedef` and `lvai_set_representation`, so it answered Error 1055 until
`lvai_open_file` had been called by hand (G2 of
`acceptance-branch-composer-tidy-icon-2026-12-07b.md`). Now it opens the project itself, closes
it again if it opened it (`projectLeftOpen: false`), and answers `openProject`. Measured on a copy
of that project, pinned to 21.0: bound, `coercedAtBoundTerminals: 0`, file still 21.0.

A caller saved before its callee's pane was bound has a stale picture of that pane, and the
file route then leaves a dot on the bound terminal. It says so (`ok: false`, `stillCoerced`)
rather than claiming the bind; LabVIEW's route, which reads the loaded callee, binds it.

### 3d. A VI's own PANE controls are bound IN THE FILE (2026-12-06)

`lvai_bind_pane_typedef` binds a VI's pane in the file by default, with no LabVIEW and no project:
the same script in pane mode (`"mode": "pane"`, pairs of `terminal` and `ctlPath`). Until that day
the tool was LabVIEW's helper only and needed an active project.

**A class member is bound in the file too** (later on 2026-12-06). Until then this section said
that a class member still went to LabVIEW's route (`fileRouteSkipped: classMember`), "which saves
the owning class with it", and that no class member had been measured. Measured on a wizard Write
accessor (`Write Gain.vi` of `Pump.lvclass`, Gain bound to a plain DBL `Gain.ctl`), LabVIEW's route
changed two files:

- the member VI, as for any other VI below;
- in the `.lvclass`, ONLY that member's `NI.ClassItem.State` (`0x42880200` -> `0x50A02200`). That
  word is LabVIEW's cached copy of the member's own flags (`docs/lvclass-creation.md`, "WHAT THE
  WORD IS"), which nothing reads back.

The file route leaves the `.lvclass` alone. The member bound that way loaded executable in
LabVIEW, and so did its siblings (`lvai_exec_state`). The accessor's Gain wire goes through the
error case structure's input tunnel into a Bundle By Name element. LabVIEW retyped the TUNNEL to
the typedef and dotted the ELEMENT (term objFlags 0x40000, dsw 1024). It left the state of the
wire inside the case at 1, with no coerced bit. The script does the same (`caseTunnel` and
`bundleElement` in `bound[].dots`). Before, any sink other than an indicator or a subVI input was
refused as `typePropagates`, and it still is. Fixtures:
`tests/LabVIEWMCP.Tests/Fixtures/bind-typedef/class`.

What LabVIEW's Replace changes, from a diff of `PaneSub plain LV.vi` (Sub.vi's pane with no
typedefs, saved by LabVIEW) against `PaneSub bound LV.vi` (LabVIEW's route bound `Config in` and
`Config out` to Config.ctl, `Gain` to Gain.ctl). Both are in
`tests/LabVIEWMCP.Tests/Fixtures/bind-typedef`:

- each fPDCO's record becomes a typedef holder, written by the composer's code as for a `ctl=`
  control. LabVIEW saved the holder's objFlags as 36, or 37 on an indicator. The composer writes
  524324 for a `ctl=` control (read off Use Config.vi) and, since 2026-12-22, 524325 for an indicator
  (without that bit a graft lost its wire, `docs/keep-supplied-front-panel.md` §6j); the script writes LabVIEW's pane value;
- one TDCC per `.ctl` in LIfp naming the holders. LabVIEW wrote **no VICC**, unlike the constants
  bind;
- **FPEx counts every LIfp record** (0 -> 2 here), as BDEx does for LIbd (§3c). Until 2026-12-07
  this line said it "grows by one zero entry per new LIfp record", which is false where the count
  did not match the records before. A class member's panel holds an FPPI record, the class
  control's link, with FPEx 0. The pane bind of `Sensor.lvclass:Set Mode.vi` grew that 0 to 1
  beside FPPI and the new TDCC. LabVIEW refused the file with Error 74, load error 3 "Could not
  load front panel", and the whole class went eBad, while the answer said `ok` and `verified`
  (F2 of the branch acceptance). The count 2 loads, and the reproduction ran as an A/B (fixture
  `bind-typedef/member`);
- the VI's own connector pane (CONP and CPC2 functions) carries the TypeDef at each bound
  terminal's slot, with the pane flags kept. The in-place hints are those LabVIEW computed at
  load, as `pylv-set-representation.py` writes them;
- the wire gets a coercion dot where a typedef meets a plain type, **in either direction**:
  `Gain` (now Gain.ctl) into the plain DBL `Gain out` got objFlags 0x40000 and dsw 1024 on the
  indicator. `Config in` into `Config out` (both Config.ctl) got none. `aixml2vi.call_input_dot`
  knew only the plain-into-typedef direction until then;
- **LabVIEW's Replace DROPPED the descriptions** of all three controls ("In.", "In.", "Out." became
  empty). The file route keeps them: a description is part of the VI's documentation, and losing
  it is not part of the binding.

The output loads executable, runs (`[1.5,abc]`, `2.5`), and the reader writes `ctl=` for all three
terminals. A LabVIEW save keeps them.

Refused by name, with LabVIEW's route running instead (`fileRouteSkipped`), or `fileRouteRefused`
with `route: "file"`:

- a VI LabVIEW holds;
- a label that is not found, is ambiguous or is a cluster element;
- a control already bound;
- a control whose class is not a plain one (`styledControl`: its look would come from the `.ctl`);
- a library-owned, nested or array typedef, or a type that is not the `.ctl`'s (a NEW VI's nested
  and array instances are composed bound, §3e, and a CLASS FIELD's nested typedef since 2026-12-26,
  `docs/lvclass-creation.md` §11; this route for an existing VI's pane is not extended);
- a heap type the control shares with another object;
- a wire from the control into anything but indicators and subVI inputs (`typePropagates`: a
  primitive derives its types from its inputs).

LabVIEW's route needs an open, active project for a VI that is no class member. Without
`projectPath` such a refusal answers `projectPathNeeded`, with the file route's reason in the text
and in `detail.fileRouteSkipped`, and writes nothing. Until 2026-12-07 the answer was
`badArguments` "needs projectPath" with the reason dropped, which read as if the file route needed
the project (F3 of the branch acceptance: `Mode Name.vi`, whose enum feeds `Format Into String`).

The verdict is `verified`: each terminal's type on the saved pane is its `.ctl`, read from the
file as on LabVIEW's route. Callers relink when LabVIEW loads them; `lvai_coercion_dots` on a caller
shows what the binding changed there.

### 3e. A nested typedef and an array of a typedef are COMPOSED bound (2026-12-25)

Symptom, ATM run 41: `typedefNotBound constant|ATM Message|it holds a typedef of its own` stopped a graft
by file, `ctl=` on an array constant was refused, and arrays went to LabVIEW's Replace. Agents built
helper VIs around the first and left coercion dots with the second.

What LabVIEW 2026 writes, read off a control, an indicator and constants it bound itself:

- the HOLDER of §3b is the same at every depth: a cluster's field that is a typedef gets one inside the
  outer holder's body, and an array's ELEMENT gets one with a blank label;
- `ctl=` on an array names the ELEMENT's typedef: the type is `Array{TypeDef{...}}`;
- the link of a `.ctl` that is only nested in another one carries `TypedLinkFlags="2048"`, a direct one `0`;
- a wire from a plain array into a typedef'd array terminal wears a coercion dot, as a scalar's does.

Measured on VIs composed with no LabVIEW: executable, no linker error, values right through a For Loop
and an `Unbundle By Name`. **LabVIEW treats them as bound:** `Prop.vi` holds `Job.ctl` (with `Mode.ctl` in
it), `array{Mode}` and `array{Job}`, each as a control and a constant with an indicator behind each. An
item added to `Mode.ctl` and `lvai_resave_callers` reached all 12 instances, and the constants kept their
values. The scaffold of run 41 with its `ATM Message` constant put back grafts by file (`execState 1`), and
`Test Deposit.vi` with `ctl=` on its six array constants has no dot left to repair; its suite is green (22 of 22).

The READER writes `ctl=` for arrays since the same day. Before, a bound array looked unbound in every
export, and `lvai_check_build_contract` answered `'Actions' is not bound to a typedef` for a bound one.

**A typedef of a REFNUM whose element is a typedef** (queue, notifier, user event, DVR; `Job Queue.ctl` of
`docs/typedef-disconnect.md` §7a0) is composed bound since 2026-12-26. Until then the composer took the
refnum for a cluster and ended in `TypeError: 'NoneType' object is not iterable` in `_bind_inside` (cold
build 5). A refnum keeps its element in a `ddo` of its own, as an array does. What LabVIEW 2026's Replace
wrote there, and the composer now writes:

| element of the refnum | holder `objFlags` | body `objFlags` |
|---|---|---|
| control / indicator | 60 / 61: the element's 0x18 moves to the holder | without 0x38 |
| constant | 60, its hidden label holding the element's name | without 0x38 |

Loaded executable: control and constant of all four kinds, an array of the queue typedef, and a cluster
typedef holding it. A job enqueued in a caller came out of the subVI with the bound pane, and a field added
to `Job.ctl` was in the subVI's queue type at the next load. The `type=` must carry the element's label as
the `.ctl` has it (`ref{Queue}{cluster{...}.Job}`); without it the answer is "its type is not the terminal's".

Not bound: the list in `docs/aixml-reference.md`, "THE COMPOSER BINDS IT IN THE FILE".

The typedef AROUND a changed one is saved by `lvai_resave_callers` too, since the same day
(`docs/typedef-disconnect.md` §16).

### 3f. A LIBRARY'S typedef is composed bound (issue #301, 2026-12-27)

Until then the composer left every typedef a library owns to LabVIEW's Replace ("its link names the
library"). Every typedef of a DQMH module is one, so a module exported and composed again lost them all in
the file: of the two DQMH examples Template Example and Thermal Chamber (226 VIs), 1 instance was bound and
237 were not. Taken over from Matthias Müller's fork and merged with §3e:

- the link carries the qualified name, `Lib.lvlib` and `Config.ctl` as two strings, as a member VI's does;
- a `.ctl`'s own link to a typedef of ITS library is saved relative (`LinkSaveFlag` 2) and is completed with
  the library before the two are matched;
- an outer `.ctl` can hold an OLDER copy of an inner typedef (DQMH's event clusters do). The inner `.ctl`
  itself then says what is a typedef in it;
- `TypedLinkFlags` is 2048 per heap: on a `TDCC` whose holders are all nested, and on the `VICC` when either
  `TDCC` has it. The composer decided it per `.ctl` before;
- a control carries the `stamp` of its typedef, and `kSLHDefaultValueMatchesCtlVI` only where its value is the
  `.ctl`'s: without them LabVIEW replaced the control's own default on load.

Afterwards: 238 of 238 bound (32 and 206), and all 226 VIs executable in LabVIEW 2026 - two of them, which the
composer still refuses, are the originals. The files alone had looked right one step earlier, with 53 VIs broken:

**A user event of a bound typedef.** `Create User Event` put the event's label on the TypeDef instead of on the
type inside it. With a flat cluster LabVIEW read that; with a typedef INSIDE the cluster it answered `LabVIEW
load error code 1` for the VI and nothing more, its log `Could not find space in ReferenceList`. Three VIs did
not open and 50 callers were broken. Found by binding one constant at a time.

**A SHOWN label of a bound constant** lies inside the holder, above the body: label (0, 0, 15, 64), body from 15
down, holder 53 x 64. It was drawn over the 38 x 38 icon and past the holder, `Insane Type Definition {graphics}`
at each load. The holder grows upwards now, so the body and its wires stay where the layout put them.

The binds of an EXISTING VI's pane or constant and of a class field still refuse a library's typedef.

## 4. Finding the dots — `scripts/lvbd_coercion_dots.xml`, `lvai_coercion_dots`

`{LV.Terminal}` carries `Name`, `Coercion Dot?`, `Connected Wire` and `Type Descriptor`.

Three things about addressing, all learned the expensive way:

**A CALL NODE IS ADDRESSED BY ITS INDEX IN `All Objects[]`, NOT BY VI NAME.** A diagram may call one
subVI several times, and each call is wired separately. Matching on `VI Name` collapses them to a
single node: measured on a caller with **four** coerced terminals across two nodes, the check
reported **two** — and the same shape can report `clean` while a second node still wears dots, which
is a check tool handing out a green light it has not earned.

**A HARD-CODED index is still wrong**, and that is not a contradiction. One hard-coded to 1 read the
wanted subVI in one VI and `error 1099` in another built from the same AIXML. What is safe is an
index **enumerated and used in the same call** — the helper fills `subvis seen` with one entry per
`All Objects[]` element (empty for anything that is not a call), so the position is known in the same
pass that uses it and is never persisted. Pass node index `-1` to enumerate without addressing
anything.

The terminal is still found by `Name`.

**THE CALLS COME FROM `TRAVERSE for GObjects.vi` (class `SubVI`), NOT FROM `All Objects[]`** (since
2026-11-30). `All Objects[]` holds the TOP diagram's objects only (§ below): the week test's
`Process Samples.vi`, whose two subVI calls sit in a For Loop, answered `subViCalls: 0` and "No
subVI call was examined" on every run. The index is now a position in the traverse's `References`,
enumerated and used in the same pass as before.

**CLOSE REFERENCE WAITS FOR BOTH LOOPS, AND A CUT SWEEP IS NO CLEAN ONE** (2026-12-13, issue #228).
The helper's `Close Reference` took its error from the traversal alone, so nothing ordered it after
the two loops that read the calls and their terminals: 20 serial runs on an unchanged caller with
12 assigned terminals answered 12 (13 times), 7, 6 and 0 - every one `clean`, the last with one call
and no terminal. Close Reference now takes `Merge Errors` of the traversal and both loops' last
errors. The helper also reports `call count` (Traverse's `# of Refs`) and `terminal count` (the size
of `Terminals[]`), and `SweepCoverage` compares them with what the loops returned: a cut run is
retried like an empty one, a call still cut after every retry fails (`coverage: "incomplete"`,
`ok`/`clean` false), and a cut enumeration answers `sweepIncomplete`. Not a slot count from the
names: a sparse pane has unassigned slots, which come back nameless and still count. The issue's
reporter measured a private variant with the close ordered after both loops at 12/12 coverage; the
scheduling mechanism is not confirmed. A helper built before these indicators is checked as before.
MEASURED here on LabVIEW 2026 the same day, a composed caller with two calls (Sub.vi 6 terminals,
AddBias.vi 4), ten serial `route: "labview"` sweeps each with a fresh LabVIEW: the old helper read
all 10 terminals every time but needed 10 retried runs (empty reads) over the ten sweeps; the new
helper 0 retries, about 1 s a sweep - and 0 again on the same caller loaded BROKEN (a required
`error in` unwired). One earlier run on that broken caller left LabVIEW deadlocked (no dialog, no
CPU) on the fifth sweep, after LabVIEW logged the caller "going from good to bad after compiling";
it did not recur in those 30 sweeps, and its cause is not known.

**`{LV.SubVI} Terminals[]` is indexed by connector pane SLOT, not by terminal.** On pattern 4833 it
is sixteen entries; a measured five-terminal call occupied slots **0, 4, 9, 11, 15** and left eleven
nameless. Counting the nameless ones reports a five-terminal call as sixteen clean terminals.

`error 1099` on the `{LV.SubVI}` read is not "no such subVI": it is the subVI's **file** failing to
resolve from the caller's folder, which is exactly what a caller copied to a scratch directory looks
like. Put the test subject beside its subVI.

### 4a. By default the dots are read from the FILE (2026-12-05)

LabVIEW SAVES the dot. A coerced call terminal carries `objFlags` bit `0x40000` on its `term` and a
`dsw` on its `dco`: 2048 where LabVIEW saved an int32 constant into a subVI's double input and into
its variant input, 1024 where NI's converter wrote a plain value into a typedef input. The composer
writes the bit as LabVIEW does (`call_input_dot` in `aixml2vi.py`: plain into typedef, a number into
another representation - arrays element-wise - and anything into a variant). Until that day it wrote
only the typedef case and a primitive's adapted input, so a file it composed showed none of the
other dots LabVIEW draws (`objFlags` 32768, no `dsw`, on both probe terminals).

The reader reads them with `vi2aixml.py <vi> <out.xml> --coercion-dots <json>`: every call node by
`uid`, its terminals in pane-slot order with the dot, `intoVariant`, and for a coerced input what feeds
it (`source`: Constant, Control or another node). `lvai_coercion_dots` answers from that by default,
`route: "file"`, with no LabVIEW, and names the `repair` per terminal - the choice LabVIEW's sweep
leaves to the reader (§5, `Repairs()`).

MEASURED on LabVIEW 2026: Caller2.vi (int32 constants into Sub2.vi's double `x` and variant `v`),
as LabVIEW saved it and as the composer alone wrote it, Caller_plain.vi (a plain cluster constant
into Sub.vi's typedef `Config in`) and Caller_bound.vi (the same with `ctl=`): file route and
LabVIEW's sweep answered the same terminals, slots, dots and `intoVariant`, all four.

The file says what LabVIEW drew AT THE LAST SAVE. The default steps aside for LabVIEW's sweep
(`fileRouteSkipped`) where that may not be what LabVIEW draws now; `route: "file"` refuses instead:
- `calleeChanged` - a callee's pane differs from the copy the caller saved (the reader's drift
  check). Measured: Sub2.vi recomposed with `x` int32 after Caller2.vi was saved - the file still
  held the dot on `x`, LabVIEW's sweep answered none. A slot BOUND to a typedef (or unbound) since
  the save counts too, the type underneath unchanged (2026-12-07): a caller saved against a contract
  stub's plain double `factor`, the callee then regenerated with `factor` bound to `Gain.ctl` -
  LabVIEW drew a dot the file did not hold, and until that day the check compared `double` with
  `double` and the file route answered `clean` (`docs/build-contract.md` §9a);
- `viModifiedInMemory` - LabVIEW holds the VI with unsaved changes (one held unchanged is the file);
- `readerFailed`, `readerMissing`.
`route: "labview"` is the sweep of §4; `LABVIEWMCP_COERCION_READ=labview` makes it the default again.

**The composer compares typedef IDENTITY, and a `ctl=` source is the typedef it is bound to**
(2026-12-13, issues #230 and #231). `call_input_dot` compared only typedef-ness, and read a
Constant or Control composed BOUND by `ctl=` as its plain type - the binding happens after the
wiring. So a constant bound to exactly the typedef its callee terminal expects carried a dot LabVIEW
does not draw, and a Gain.ctl wire into a Bias.ctl input, or a bound constant into a plain DBL
input, carried none where LabVIEW draws one - an extra dot on one call hid a missing one on the
next. Now the wire of a bound source carries its TypeDef (`net_bound`, read only by the dot), and
two typedefs with different qualified names coerce (`dsw` 1024 as for plain-into-typedef; that case's
`dsw` was not measured apart - the file route reads the bit). The issue's LabVIEW columns, as the
regression tests assert them, and LabVIEW's sweep answered the same slots as the file route on all
seven composed callers before any LabVIEW save (measured here 2026-12-13): bind-typedef's Sub.vi (`Config in` slot 0, `Gain` slot 5) - plain 0
and 5, Config bound 5, Gain bound 0, both bound none; a Gain.ctl constant into a Bias.ctl input a
dot, into a Gain.ctl input none, into a plain double a dot. A source composed plain because its
binding went to LabVIEW's Replace (`typedefNotBound`) is still read as plain; that Replace saves
the VI through LabVIEW, which writes the dots again.

**A `repair` only where the terminal IS a typedef** (2026-12-13, issue #232). Every coerced input
with a Constant or Control source named a binding repair, so an I32 control into a plain DBL input
- a real conversion - sent an agent at `lvai_bind_pane_typedef`, which replaces the control and
saves the VI. The reader now writes the terminal's typedef (`sinkTypedef`, the callee's file first)
and a bound source's `ctl`; the repair is named only for a typedef terminal whose source is not
bound to that `.ctl` already, and every other dot says `conversion` instead. The dot and its
`source` stay. `CoercionDotsFileRouteTests` asserted the constant repair for an int32 into a plain
double until that day.
The file route treats a diagram with no call as LabVIEW's does: `ok`, not `clean`.

**A child object on a parent class's input is no finding** (2026-12-25). LabVIEW saves the ordinary dot there when the
terminal is static, none when it is dynamic. The file route reports it as `intoParentClass`, counts it under
`coercedIntoParentClass` and keeps `clean` true; it was counted as coerced, with typedef repairs offered, until then.

## 5. Repairing them — `lvai_bind_typedef_constants`

Two VI Server operations, and the obvious one is not the fix.

| operation | what it does |
|---|---|
| `{LV.Terminal}` `Create Constant` | creates a constant carrying the terminal's **exact** type, typedef and all, deriving the `.ctl` with nothing passed in — but it does **not rewire**. Measured: the diagram gained an object (6 → 7), the old bare constant stayed wired, the dot stayed `true` |
| `{LV.Constant}` `Replace`, `Path` = that `.ctl` | re-points the **wired** constant, which is what preserves the wire. Measured dot before `true`, after `false` |

So the sequence is: `Create Constant` to learn the type → read `Typedef:Path` off it → `Delete` the
throwaway → `Replace` the real one. **The caller never supplies a `.ctl` path.**

`Replace` exists on `{LV.GObject}`, so no narrowing cast is needed to call it; `{LV.Constant}` is
the right class for everything else, carrying `Is Typedef?`, `Typedef:Path`, `Label`, `Terminal`,
`Value`, `Discon Typedef` and `Update Typedef` generically instead of per constant class.

### Two traps around `Replace`

**It invalidates the reference it was called on.** The next Property Node on that reference answers
`error 1055`, and a label written afterwards is silently lost — the write simply never runs.

**Its return value cannot be consumed.** Capturing the Invoke Node's `Replace` output made
generation fail with *"the type of the source is void"* at three unrelated nodes, including one
twenty lines earlier; the identical shape on `Create Constant` works. So read nothing from the
constant after the replace. The proof that the bind landed is the **terminal's** `Coercion Dot?`,
whose reference does survive.

### The verdict is a sweep, not the repair helper's own reading

The repair helper matches its subVI by `VI Name`, and that is sound — it uses the node only to
derive the terminal's **type**, which is a property of the callee's pane rather than of the call
node, so every node of that name yields the same typedef. What one node cannot speak for is
**coercion**, which is per node and per wire.

So `lvai_bind_typedef_constants` runs the coercion sweep before and after the whole batch and
reports `coercedBefore` / `coercedAfter` / `stillCoerced`. Its per-terminal rows say what was found
and which `.ctl` was derived; they are not the verdict. Measured: with the verdict taken from a
single node, binding a second call's constants reported them as *already clean* although the
`Replace` had just landed — the reading described the wrong node. `coercedAfter: null` means the
sweep could not run, and then nothing at all should be concluded.

### The constant must carry a label

The repair finds each constant by its own `Label` → `{LV.Text}` `Text`, because two boolean
constants on one diagram are otherwise indistinguishable and index order is not stable.

**AIXML's `_name` on a `Constant` becomes that constant's block diagram label** — measured. So the
authoring rule is: *name every constant you wire into a subVI call after the terminal it feeds.*

```xml
<Constant _name="Borkenkaefer" type="bool" value="false" outputs="value:60.value" uid="60" uid_parent="root"/>
```

A constant created by hand in the IDE usually has no label at all, and cannot be found this way.

## 5a. A class INSIDE a cluster - the caller's cluster after the swap (2026-10-11, not yet measured)

`lvai_placeholder_subvi` writes a class that is a cluster ELEMENT as a `path` element of the same
cluster - `cluster{ref{UDClassInst}.hardware,uint32.intervalMs}` becomes
`cluster{path.hardware,uint32.intervalMs}`, through nested clusters and arrays of clusters - and
lists each under `classElementsInClusters` as `{terminal, element}` (`inner.hw`, `devices[].hw`).
Until that day the whole terminal became a scalar `path`, because the class test looked for
`UDClassInst` anywhere in the type string, so a caller authored against the socket had no cluster to
wire. A class inside a refnum payload, or an array of classes outside any cluster, still collapses
the whole terminal as before.

The swap re-types the wires; it does NOT re-type the CALLER's own cluster source, which still
carries the `path` element where the real subVI wants the class - the same leak §1 describes for a
typedef, one level down. Two follow-ups, by where the cluster comes from:

| caller's source | follow-up |
|---|---|
| a front-panel control | `lvai_bind_pane_typedef` - the constant-label route of §5 cannot reach a control |
| a cluster constant | `lvai_swap_subvis` with `constantsJson` `[{"label":"<constant label>","class":"<path to the typedef .ctl>"}]` |

The second row is `{LV.Constant}` `Replace` pointed at a `.ctl` rather than a `.lvclass`, which turns
a bare cluster constant into an instance of that typedef. **It was observed in a field run and is
not measured in this repository** - in particular it is not established what happens to the
constant's value, or to a cluster the `.ctl` does not match. Check the result with
`lvai_coercion_dots` and `lvai_exec_state` rather than trusting `constantsSwapped`.

## 6. Where the check belongs

In `pylv_apply`'s **verify** step, not in `lvai_generate_vi`. At generation time the call still
targets the stub, so no dot can exist yet; the dot is created by the retarget. `pylv_apply` now
reports `coercionDots` and, when non-zero, `coercedTerminals`.

The probe opens the VI **without** an application instance, deliberately — `pylv_apply` has just
closed the project, so anything reached through `Project:Active Project` would answer `error 1055`.
The repair is the opposite: it edits the copy the project holds and therefore *needs* the project
open and active.

## 7. What pylabview cannot do here

A diagram constant wired into a subVI call IS bound in an existing VI since 2026-12-06 (§3c); this
section said "repair nothing in an EXISTING VI" until then. A NEW VI's `ctl=` constant is composed
bound (§3b); this section said "pylabview composes nothing from scratch" until 2026-12-05. Re-pointing one that already exists is not
the cheap label substitution it looks like either — the typedef's file name sits twelve times in
`VCTP` and three more in `VITS`, a block pylabview copies through unparsed. With `Replace` available
there is no reason to try.

## 8. Authoring notes that cost time

**`Error 1051` on generation is about the destination FILENAME, not the AIXML's `_name`.** The
tool's own hint says "generate under a fresh name"; changing `_name` alone was measured to give the
identical error, and only a different *file name* went through. A failed validation occupies the
name for the rest of the LabVIEW session. Workaround without restarting: generate to a scratch file
name in the same folder and copy it over the target — LabVIEW derives a VI's name from its file
name, and no name is stored in the file.

**AIXML rejects XML comments** with `Error 42, Generic error`. Notes belong in the `description`
attribute.

**Do not accumulate across nested For loops with shift registers.** A nested pair, each accumulating
a string, was measured to keep only the **last** outer iteration — which reads as a plausible report
of one subVI while silently dropping the rest. Use two *sequential* loops with indexed output
tunnels instead; that shape is what both helpers here use.

**Do not check this repo's C# with `dotnet build -t:Compile`.** It produces an assembly **without**
the embedded documents, and the next incremental test run trusts it — about ninety embedded-resource
tests then fail for reasons unrelated to the change under test. Delete
`src/LabVIEWMCP/obj/<config>/<tfm>/LabVIEWMCP.dll` to recover. Build to a scratch output path
instead when the exe is locked by a running server:

```
dotnet test tests/LabVIEWMCP.Tests/LabVIEWMCP.Tests.csproj -p:BaseOutputPath=<scratch>\
```

## The sweep does not descend into structures — and a PARTIAL sweep passes as clean

Measured 2026-09-09. `lvai_coercion_dots` enumerates through exactly one property chain:

```
{LV.VI} read+Block Diagram  ->  {LV.Diagram} read+All Objects[]
```

That is the TOP diagram only. A Case Structure appears in `All Objects[]` as one object, and
every call inside its frames is invisible.

**The damaging part is not the blindness, it is the verdict.** On a fixture with three calls to
the same stub — one at top level, two inside a Case frame inside a While loop — the tool answered

```
subViCalls: 1, terminalsChecked: 3, coerced: 0, clean: TRUE
note: "No coercion dot on any subVI call terminal. Nothing to repair."
```

A clean bill of health for a VI where two of three calls were never looked at. The
`examinedNothing` guard only fires when the sweep finds *nothing at all*; a partial sweep is
indistinguishable from a complete one. For the placeholder-plus-retarget route this is the
dangerous direction: "nothing to repair" is exactly the answer that makes a caller skip
`lvai_bind_typedef_constants` while dots sit in the frames.

### The invariant any fix must keep: REPORT, never GATE

A coercion dot is a deliberate intermediate state. The route inserts stub VIs and `.ctl`s whose
panes carry the bare underlying type, swaps them with pylabview, and only then repairs the dots.
So `coerced > 0` is the EXPECTED reading between those steps, and anything that refuses to
proceed on it breaks the only route by which a generated VI can call project-local code.

Today nothing gates: `pylv_apply`'s verify records `coercionDots` as a count plus
`coercedTerminals` and leaves `ok` alone. **Keep it that way.** Note the temptation grows once
the sweep descends — a tool answering `subViCalls: 0` invites nobody to gate on it, one
answering "40 calls, 12 coerced" does. `docs/class-method-tooling.md` §4m records what happened
the one time a check on this route gated `ok`: `wiringLost` was wrong every time it fired and
was retracted to reporting-only inside a day.

### The acceptance fixture

Calls to one stub at top level and inside a Case frame inside a While loop — the same stub three
times, because the tool's contract is one entry per call NODE, not per VI name. Any
`user.lib\LV_MCP\LVMCP *.vi` stub works as the target; take its terminals from
`lvai_vi_terminals` first, because the stubs are hashed by signature and two of them do not
share one. Generate with `measurePane: false` — it is a probe with no pane worth checking.

### Why the descent is not a two-node addition

The obvious change — a second `To More Specific Class` to `{LV.Structure}` plus a
`read+Diagrams[]` in the existing enumeration loop — was tried and **broke the enumeration that
already worked**: `subvis seen` came back as N empty strings, so even the top-level call was
lost, while the untouched AIXML regenerated to the same path still found it. Bisected: with only
the new `ref{LV.Structure}` constant added and no new nodes, the helper works
(`subViCalls: 1, terminalsChecked: 3`). So the constant is innocent and the fault is in the added
nodes — the fan-out of the object reference to a second downcast, or the second indexed output
tunnel. Cause not established; the helper was reverted rather than left in that state.

And a true recursion cannot simply be nested loops: this helper's own description records that
"a nested pair accumulating through shift registers was measured to keep only the LAST outer
iteration". The two designs that respect it:

- **One While loop, two worklists** — one of diagrams, one of objects — with a Case inside
  choosing which to pop. No nesting, arbitrary depth, everything stays in the helper.
- **Recursion in C#**, with the helper taking a diagram ADDRESS (`"3.0"` = object 3, diagram 0)
  instead of only a node index. Costs one helper run per diagram.

Either way `nodeIndex` stops being unique — an index into `All Objects[]` is per diagram — so the
address becomes compound or a flat ordinal over a traversal both passes must walk identically.
That contract, not the descent, is the bulk of the work.

## The sweep read NOTHING while a project held the VI (2026-10-13)

**Symptom.** With the caller's project open, `lvai_coercion_dots` answered `subViCalls: 0` on a
caller that has one call, and so did both sweeps inside `lvai_bind_typedef_constants` - which
NEEDS the project. Its name resolution then had nothing to resolve against (a misspelt
`subViName` was not refused but passed on as given), and its verify step said it could not run
while the bind had worked. Measured on one caller: with no project, three sweeps in a row read the
call; with the project open, one did and two read nothing.

**Two causes, one after the other.** The helper opened the VI with no application reference - a
SECOND copy in the helper's own instance - while the IDE held the real one in the project's. It now
opens the VI in `Project:Active Project` -> `Application` when a project is active (the route
`lvbd_bind_constant.xml` always took) and in its own instance only when none is, which keeps the
`pylv_apply` case, project closed, working. That made reads correct but not reliable: eight sweeps
read `1 0 0 1 0 1 0 1` calls, every failure EMPTY and never wrong, and with the caller held open in
the IDE the same eight read 1 each time. The VI is loaded and unloaded on each helper run and a run
that catches it in between reads nothing - the "first open reads empty" trap CLAUDE.md records. So
an empty run is retried, up to three tries (`TypedefTools.SweepAttempts`), and
`lvai_coercion_dots` reports `retriedRuns`. Measured after both: sixteen sweeps with the project
open all correct, at most one retry each; `Gibtsnicht.vi` refused as `subViNotOnDiagram`; the bind
`ok: true` with `coercedBefore: 1`, `coercedAfter: 0`.

`lvai_exec_state` opens its VI without an application reference too, and has not been measured
against this.

## A bound control that has an event, or a property node on the diagram (2026-12-24)

`lvai_bind_pane_typedef` answered `ok` for a VI that afterwards was eBad ("Property Node: Invalid property"), and an
event on the bound control no longer fired. Both are fixed in `pylv-bind-typedef.py`: the property node's class index
follows the type list (`docs/class-method-tooling.md` §6), the event names the control inside the typedef's holder
(`docs/keep-supplied-front-panel.md` §6m).

## What a Select answers (2026-12-25)

Symptom (ATM run 40): a `Select` between an enum typedef and a plain enum of the same items, with a Case Structure
behind it, was refused as `enum selectors on a NumUInt8 wire`; two typedef values chosen by a `Select` reached a typedef
terminal with a coercion dot. The composer knew only operands of ONE type or numbers of several, and otherwise left the
donor part's U8. The rules below were read from 41 probe VIs after LabVIEW 2026 had saved them; the composer now writes
the same types and dots on all 41 (`adapt_operands` in `aixml2vi.py`, `ComposerOperandTypeTests`).

| operands | `Select` answers | dots |
|---|---|---|
| enums, one item list the beginning of the other | the enum with the longer list; at equal length the typedef, then the wider number, then the `f` operand | on the other one, unless it is the same type |
| enums with other items | a plain number, the wider base | on both |
| enum and number | a plain number, wide enough for both | on the enum, and on a number of another representation |
| typedef number and plain number | the wider; at equal width the typedef | on the other |
| typedef cluster and the same plain cluster | the typedef | on the plain one |

- **Arithmetic** (`Add`, ...) makes a plain number of EVERY enum, with a dot on each; `Increment` of one enum keeps it.
- **A comparison** answers a Boolean, as deep an array as its deepest operand, a cluster of Booleans for clusters, and one
  Boolean with `aggregate="true"`. A typedef beside its plain type wears no dot there. `Equal?` had always been composed
  with an ARRAY of Booleans on its output, whatever its operands; LabVIEW corrected that on load, so nothing showed it.
