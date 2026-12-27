# Class methods, typedef binding, and the five tools that came out of one run

Measured 2026-09-02 building a two-class DAQmx hardware abstraction layer end to end — a base class
with five fields, a child class with four more plus four DAQmx methods, and Caraya suites over both.
**57 minutes of wall clock against 353 s inside LabVIEW: a ratio of 9.7 : 1.** Ninety percent of the
cost was model latency, not LabVIEW, and this document records where it went and what was built to
remove it.

The measurement matters more than the arithmetic. `docs/workflow-economics.md` already established
that a round trip is a model turn at a median of 7.1 s; this run confirmed it on a third workload
and, more usefully, produced **four defects that every file-level check reported as success**.

## 1. The four findings

Each of these cost a diagnosis, and each looks like success from the calling side.

### 1a. A `.ctl` that is not a typedef binds with `error out = 0` and binds nothing

The base class asked for two typedef fields: a DAQmx task reference and an error cluster. The
sources chosen were NI's own controls:

| source | `TypeDefVI` | `StrictTypeDefVI` | bound? |
|---|---|---|---|
| `vi.lib\silver_ctls\IO\DAQmx Task Name NI_Silver.ctl` | `0` | `0` | **no** |
| `vi.lib\errclust.llb\Error Cluster.ctl` | `0` | `0` | **no** |

Both `{LV.Control}` `Replace` calls answered `error out = 0`. Both installed the correct type. Neither
produced a typedef link, because **neither file is a typedef** — NI ships them as ordinary controls.
Nothing in the binding chain reports this: a successful bind and a bind against a non-typedef are
indistinguishable unless the source is checked first.

The check is three attributes in the saved file and needs no LabVIEW. It took **≈ 90 s of wall clock
against 1.1 s of work** to establish by hand — two `pylv_extract` calls and four greps — which is
why `lvai_describe_ctl` exists.

**And the fallback is fine.** A field bound to the *wrapped* type carries the real
`Refnum RefType="UsrDefndTag" Ident="Task" TypeName="NIDAQ"` — an intrinsic LabVIEW type — not a
de-linked copy. Report it as information, not as a failure.

### 1b. `Control VI Type` is one enum with four values, reconstructable from the file

`Is Typedef?` is `uint32{not a typedef, typedef, strict typedef, class private data}`. Three
independent flags in the saved file reconstruct it:

| value | name | how it is recognised |
|---|---|---|
| 0 | not a typedef | neither flag set |
| 1 | typedef | `Execution/@TypeDefVI="1"` |
| 2 | strict typedef | `Execution/@StrictTypeDefVI="1"` |
| 3 | class private data | `Execution2/@IsPrivateDataForUDClass="1"` |

**Order the checks with private data FIRST.** A private data control carries `StrictTypeDefVI` as
well, so checking the typedef flags first calls it a strict typedef and sends a caller to `Replace`
— which answers `Error 1073` on one. `scripts/lvctl_kind.xml` reads the same number through VI
Server; the file already knows it.

### 1c. `Save.Instrument` alone does not persist a `Replace` on a class member

The four DAQmx method VIs were retyped, saved, and read back as healthy. They were not. The owning
class must be saved **in the same run** — `{LV.LVClassLibrary}` `Save` after the VI's own
`Save.Instrument`. A run that saved only the VI reported success and left the on-disk file
unretyped.

This compounds with the older finding that **`{LV.Control}` `Replace` is a silent no-op outside the
IDE's own application instance**: from the addon's local instance it reports `terminals retyped: 2`
with every error cluster zero, and changes nothing. Both must be right or the repair silently does
not happen.

### 1d. `Execution:State = 1` is not evidence that a repair reached disk

This is the general lesson and the expensive one. All four methods were reported working on the
strength of `Execution:State = 1`, a describe answering `errorCode 0`, and an AIXML export that
looked right. Every one of those readings was of a **correctly retyped in-memory copy that had never
been written**. The unit-test agent found it by trying to run the methods.

The only check that saw it reads the saved file and costs no LabVIEW time at all:

```
pylv_extract <method>.vi   →   <name>_FPHb.xml
    class="udClassDDO"   once per class-typed terminal   (2 for obj in + obj out)
    class="stdPath"      must be 0 — a leftover is an unretyped stand-in
```

A repaired method also gains an `LIfp` block carrying `LinkObjUDClassDDOToUDClassAPILink` and an
`LIbd` block carrying `LinkObjDynInfoToUDClassAPILink`; both are absent before the repair.

This is the **third** time this repository has been caught by a check that passes while the compiler
disagrees — see `docs/lvclass-creation.md` §2a and the coercion-dot finding in
`docs/typedef-constants.md`. The pattern is always the same: *ask the file, not the session.*

## 2. Where the time went

| step | wall (s) | in LabVIEW (s) | ratio |
|---|---|---|---|
| Vetting two `.ctl` files by hand | ~90 | 1.1 | **82 : 1** |
| Typedef binding: export → bind ×2 → verify → import | 116 | 0.8 | **145 : 1** |
| Retype + membership + wire rules, four methods | ~105 | 3.3 | **32 : 1** |
| Misdiagnosis of the above (wrong hypothesis) | ~70 | ~1 | **70 : 1** |
| Authoring a method suite's AIXML | ~80 | 0 | **∞** |
| Rebuilding two accessor suites by hand around a tool bug | ~240 | 24 | 10 : 1 |
| `lvai_create_accessors`, 24 accessors | 239 | 45 | 5 : 1 — **healthy, nothing to win** |
| `lvai_create_class` ×2 | ~35 | 19.5 | 2 : 1 — **healthy** |

The two healthy rows are the point of the table: `Save All This Library` re-checks the whole library
per field, so the accessor phase is LabVIEW-bound and optimising it is wasted effort. Everything
above them is latency.

## 3. The five tools

| tool | replaces | measured saving |
|---|---|---|
| `lvai_describe_ctl` | two `pylv_extract` calls and four greps | ~90 s, and it catches 1a |
| `lvai_bind_class_fields` | five round trips through `lvpdc_*.xml` | ~90 s |
| `lvai_add_class_method` | the retype/membership/dispatch sequence | ~105 s, and it catches 1c and 1d |
| `lvai_generate_method_test` | hand-authored method-suite AIXML | ~80 s per suite |
| `lvai_generate_class_test`, fixed | two hand-built accessor suites | ~240 s |

### 3a. `lvai_describe_ctl` — read-only, no LabVIEW

Answers `controlVIType` (§1b), the wrapped type with its distinguishing attributes, and a
`bindable` verdict with `whyNotBindable` in one sentence. Point it at any `.ctl` before binding it.
A `.vi` is accepted and reported as `isControl: false`, because pointing it at the wrong file is a
likelier mistake than wanting to.

### 3b. `lvai_bind_class_fields`

One call for export → N `Replace`s → import → verify. Fields are named or numbered:

```
lvai_bind_class_fields(
  lvclassPath = "C:\hal\AnalogInput\AnalogInput.lvclass",
  bindingsJson = '[{"field":"Task Reference","ctlPath":"C:\\ctl\\Task.ctl"}]',
  projectPath = "C:\hal\HAL.lvproj")
```

Three rules it enforces rather than documents:

- **Every source is vetted first** and a non-typedef is refused by name with nothing touched.
  `force: true` installs the type anyway, knowing it will not bind.
- **The project is opened and LEFT open.** Both helpers wire the IDE's application instance into
  `LVClass.Open`. Unwired + project open is `Error 1073` on `Move`; wired + project closed is
  `Error 1055`; and a close/reopen cycle around a class rewritten through an unwired open **killed
  LabVIEW** (`bad mlabel length`, `MultiLabel.cpp`).
- **`accessorsAlreadyPresent` is a warning, not a statistic.** An accessor generated before the
  binding keeps the bare type for ever — nothing refreshes it, not a save and not a project cycle.
  Bind before generating accessors, or regenerate them afterwards.

Each field reports `typedefBefore`, `typedefAfter` from the helper AND `boundInFile` read back off
the saved class. `ok` is false unless the file agrees.

### 3c. `lvai_add_class_method`

The one tool here that does something previously written up as impossible. `scripts/lvai_add_class_method.xml`
composes the whole sequence in one VI Server run, in the only order that works:

```
Replace the class terminals (BY NAME)  →  AddItemFromMemory  →  SetWireRule(rule 4)
    →  Save.Instrument  →  {LV.LVClassLibrary} Save  →  close every refnum
```

- **Terminals by name, never by index.** `Controls[]` order is front-panel creation order for a
  generated VI and error-clusters-first for a template-built one. The helper's Case Structure guards
  against `Search 1D Array` answering `-1`, which `Index Array` would clamp to element 0 — silently
  retyping the error cluster. `terminals retyped` must equal the number of names asked for — and
  since 2026-10-12 it counts only Replace calls that answered no error, each terminal's control is
  looked up afresh for its own Replace, and the order above is ENFORCED by dataflow: until then the
  diagram only described it, and the membership-and-save chain ran in parallel with the Replaces
  (§4r).
- **Membership before the saves.** Saving a VI before it is a member writes it with no
  owning-library link; LabVIEW marks the LIBRARY broken and it then blocks every VI it owns as
  `Error 1003`, healthy ones included.
- **`Rule = 4` is dynamic dispatch** on `{LV.ConnectorPane}` `SetWireRule`. Omit the dispatch
  terminals for a static member — an LUnit test method is one, and so is a concrete method an
  interface ships. That omission was **refused until 2026-09-07**; see §4o.
- **A terminal may carry a class other than the method's own**, written as an object rather than a
  name: `{"terminal":"Engine in","class":"…\Engine.lvclass"}`. That is NI's own interface shape —
  `Lever.lvclass:Pry.vi` takes a `Pryable`. Added 2026-09-07, §4o.
- **It works on an INTERFACE**, unchanged: it does not look at `NI.LVClass.IsInterface` and has no
  reason to. `docs/lvclass-interfaces.md` §3 claimed for five days that no tool did this.
- **Convert WITHOUT validating.** The tool does this for you when given `aixml`. `ValidateAIXML`
  type-checks subVI wiring and refuses a class wire fed from a `path` stand-in while
  `ConvertAIXMLToVI` writes the same file with `errorCode 0`, so `lvai_generate_vi` — which
  validates first — cannot be used here.
- **The pane pattern is stamped before the repair**, 4815 by default, because `ConvertAIXMLToVI`
  takes no pattern and the VI otherwise carries the station default from `LabVIEW.ini`.

The project is closed for the conversions and opened for the repairs; getting that backwards is
`Error 56002` on one side and a silent no-op on the other. Verification is §1d's file check.

### 3d. `lvai_generate_method_test`

A method test is one of two shapes, and both came out of the run rather than out of a design:

```json
[{"method":"Initialize","expectErrorCode":-200099},
 {"method":"Start","writeField":"Timeout","value":"10.0"}]
```

- **`expectErrorCode`** asserts the `code` the method's own error cluster carries. Observed, never
  guessed: with no device present a DAQmx `Initialize` on an empty physical channel answered
  **`-200099`** (source `DAQmx Create Channel (AI-Voltage-Basic).vi`) and a `Close` on an object
  that never had a task answered **`-200088`** (source `DAQmx Stop Task.vi`) and returned in 305 ms.
- **`writeField` + `value`** writes a field, calls the method, and reads it back **off the object the
  METHOD returned** — which is what proves the class wire threads the method instead of being
  dropped and rebuilt, and is the assertion a dispatch mistake fails.

**The method's `error in` is fed a constant and its `error out` is never chained into Caraya's
chain.** A method under test is expected to fail without hardware; chaining it would fail every
assertion after it and report failures the test itself caused.

An error-code case **fails by design the day the hardware appears**. That is the correct signal, and
it has to be written into the report or a red suite six months later is a mystery.

#### Two routes since 2026-09-25 - the methods are called DIRECTLY by default

Everything above was built on sockets: one per method call and two per wire-survival case, generated
into `user.lib\LV_MCP`, then a `{LV.SubVI}` `Replace` per node. None of that is needed once one
member of the class is open through its project, because every member is then a legal `Call` target
by its qualified name (`docs/aixml-call-loaded-vi.md` §4). The tool now finds the `.lvproj` that
lists the class (or takes `projectPath`), opens the first case's method there, authors the suite
against `IMC Counter.lvclass\3AScale.vi` and the real accessors, turns each seed `path` constant
into the class with `{LV.Constant}` `Replace` - that one step stays, because AIXML has no class
constant - reads `execState`, and closes the project. `route` in the answer says which ran and why;
`directCall: false` forces the sockets.

**The method's shape is read off the export the tool already makes for the required inputs**, so the
route choice costs no extra LabVIEW round trip. Class terminals are found by TYPE
(`ref{UDClassInst}`), error terminals by the error-cluster type, and only among PANE terminals - an
error indicator kept off the pane would otherwise make the pair look ambiguous. Of several
class-typed inputs the one marked `dynamic` is the dispatch input; several and none dynamic falls
back rather than guessing.

**A case the method cannot serve is refused before anything is written**
(`caseNeedsATerminalTheMethodLacks`): a wire-survival case on a method that returns no object, or an
error-code case on a method with no `error out`. The socket route never checked this - its swap
dropped the wire the real method lacked and the suite came out unable to run.

Accepted 2026-09-25 against LabVIEW over raw stdio, on two fixture methods added to `IMC Counter`
with `lvai_add_class_method` - `Describe.vi` (returns a string) and `Scale.vi` (a `required`
`factor`, returns `2 x factor`) - and one Caraya runner over all three suites:

| arm | answer |
|---|---|
| direct, project discovered, four cases (two returned values, one wire survival, one error code) | `route: direct`, `execState 1`, no socket generated, **4 / 4 pass** |
| direct, two deliberately wrong expectations (`scaled` = 6, `expectFieldValue` 43) | **2 / 2 fail** - both assertion shapes fire on this route |
| sockets (`directCall: false`), the same four cases | 4 / 4 pass |
| direct with `projectPath` given | `route.projectFrom: argument`, `execState 1`, project closed - but see below |

**Here, unlike the one-field class test, the direct route is FASTER**: 15.8 s including its own
project open, against **15.7 s for the sockets plus the 10.6 s open they need first**, because
their swap refuses to run without an active project. That is 26.2 s against 15.8 s for four cases
and six sockets. Inside the direct call, generating took 2.7 s, the seed `Replace` 5.0 s and the
close 1.0 s.

**The first version did NOT put the test under `testFolderName`, and that is fixed the same day.**
The test is generated while the project is open, so LabVIEW's own save during the close adopted it
at TARGET level and the listing step declined to list the file a second time -
`inRequestedFolder: false` on every direct-route run, where the socket route had put the same suite
under `Tests`. The listing step reads the project BEFORE the close, so "not listed before, at target
level after" identifies exactly the entry this save made; that entry is now MOVED
(`movedIntoFolder`), and D2 below has the rule. The direct route also lists through that step when
the project was only DISCOVERED, because LabVIEW writes the test into the project either way.
Accepted against LabVIEW: a new method test with `projectPath`, one with the project discovered and
a new class test all landed in `Tests`, a new runner too, and the three suites ran green from there;
the CONTROL, regenerating a test that was already at target level before the call, stayed there
with `listedElsewhere` naming it.

### 3e. The `lvai_generate_class_test` bug

`DefaultFor` ended `_ => "0"`, so a socket for any **non-scalar** field was authored as
`type="cluster{bool.status,int32.code,string.source}" value="0"` — refused with `Error 53`,
*Unrecognized or unsupported attribute set in Constant*. The catch-all was right for the types it
was written against (every int width, single, double, extended) and silently wrong for everything
else, so the tool that replaces about forty calls refused every class with a cluster, array or
refnum field. Two suites were rebuilt by hand as a result.

It is now recursive:

| type | literal |
|---|---|
| `cluster{bool.status,int32.code,string.source}` | `[false,0,]` |
| `cluster{bool.enabled,cluster{double.min,double.max}.Range,string.name}` | `[false,[0,0],]` |
| `array{double}`, `array.2{double.Numeric}` | `[]` |
| `ref{...}`, `tag{14}`, `{LV.VI}`, `variant`, `string`, `path` | *(empty)* |
| `uint8{Differential,RSE,NRSE}` — an enum, braces are item strings | `0` |

Two parsing rules that are easy to get wrong and are covered by tests: a cluster's member list
splits only on commas at **brace depth zero**, and a member's type ends at the **first dot after
its last closing brace** — a field name may contain a dot (`double.Max. Spannung`) and
`array.2{double}` carries one in the type.

**Commas in a `value` literal are structure and are never escaped as `\2C`.** `docs/aixml-reference.md`
§5 counted 51 raw separators against one escaped byte, and that one was inside a picture payload
where `0x2C` was data. A cluster whose last field is a string ends in a trailing comma: `[false,0,]`
is what NI's own exports carry and is not a typo.

## 3f. One pass on pylabview: a method composed as its member (2026-11-29)

The route above exists because AIXML on NI's converter cannot write a class-typed terminal. The
pylabview composer can, and it writes a VI named `X.lvclass\3AM.vi` as that class's member (LIBN),
so the stand-in, the retype and the membership helper are not needed there. An Actor Framework
build (request of 2026-11-28) needed five agent passes per actor on the stand-in route and wrote
its logic as plain VIs on clusters instead.

What one `lvai_generate_vi` composes, measured on `Root Actor.lvclass` / `Special Actor.lvclass`
(child): `ref{UDClassInst}` terminals with `class=` (name, `Lib.lvlib\3AX.lvclass` or the escaped
path - on a Control and Indicator since that day, on a Constant since 2026-11-27) or the
`<?lvmcp classes?>` trailer; `connection="dynamic"`; Unbundle/Bundle By Name on the class wire; a
`Call` of a sibling method (`Root Actor.lvclass\3ARead Enqueuer.vi`); `Call Parent Class Method`
in an override. Three things were missing, each found by measuring:

1. **The class did not list the method** - "This VI claims to be part of a library, but that
   library does not claim to own this VI", the only error. `ClassMemberListing` now writes the
   `<Item>` into the `.lvclass` right after the compose and before LabVIEW reads the VI (the answer's
   `classMembership`: listed / alreadyListed / classNotFound). LabVIEW's next save of the class kept
   the hand-written item and filled in its properties. The class is a file we write: no project may
   hold it open.
2. **The pane came back on 4833** although `panePattern` 4815 was asked and repaired: the execState
   read loaded the member on 4833, its class kept that copy, and the next LabVIEW save (tidy,
   clean-up) wrote it back over the repair - `connectorPane` then reported two violations.
   `panePattern` is now handed to the composer (`--default-pane`, `AixmlComposer.DefaultPane`), so
   the VI is written on the pattern.
3. **`class=` worked only on constants**; a terminal needed the trailer.

Result: method and override `execState 1` on 4815; `Check Three.vi` calling
`Root Actor.lvclass:Add Three.vi` on a `Special Actor` object read Count 2 and Extra 1 - dispatched
to the override, which called the parent. `lvai_add_class_method` stays for making an EXISTING VI a
member (it also served the grpc backend, removed 2026-12-21).

**The class OUTPUT is `connection="dynamic"` too** (2026-12-07). Every VI of a method must have
the same pane, flags included, and the parent, `lvai_create_override` and NI's providers write the
class out as a dynamic-dispatch output. `Instrument.lvclass:Name.vi`, an override of an interface
method, composed with its class output `recommended`, loaded as "This VI does not match other VIs in
the method; connector pane terminal(s) are different" - naming neither terminal nor flag. With
`dynamic` it was executable. `lvai_check_aixml` (and so `lvai_generate_vi`'s `preCheck`) now warns
`classOutputNotDynamic` for a pane output of the class a dynamic input dispatches on (G1 of
`acceptance-branch-composer-tidy-icon-2026-12-07b.md`).

**A child object wired into a parent's method** (2026-11-30): the reader names such a call by the
class that OWNS the method, not by the wired object's class, which LabVIEW's link record carries
and which named a method that does not exist and crashed LabVIEW on regeneration. A class
constant keeps the class `class=` or the `<?lvmcp classes?>` trailer names, even where the Call it
feeds takes the parent - it silently became the parent until then. The test generators name a
`seedClassPath` the same way. `docs/integration-test-af-branch.md` F3, F4, F6.

**A class file older than the `Parent` item** (issue #177, 2026-12-07). The composer found the
parent of a `Call Parent Class Method` only in the class file's plain-text `Parent` item. The issue
found that item in the 2021 and 2025 `Coffee Shop.lvclass` and not in 2019's; the census of
`docs/lvlib-lvclass-structure.md` §3 found it in no file older than its 2026 ones. An older file
names its one parent in the encoded `NI.LVClass.ParentClassLinkInfo`. Such a class's override
was refused: "Node 6: <class> names no parent class". The issue reported it on LabVIEW 2019's
`Coffee Shop.lvclass`; reproduced here on LabVIEW 2026's own `Pane Relief Main UI.lvclass`
(LVVersion 15008000, a QuickDrop plugin), whose `Stop Core.vi` failed the read-then-compose round
trip with exactly that message.

The composer now falls back to that property and takes the last `.lvclass` it names, as
`LvClass.Ancestors` does (`lvheap.parent_link_info`). The round-tripped `Stop Core.vi` calls
`Panel Actor.lvclass:Stop Core.vi` and is executable in LabVIEW 2026.

The reader's `dispatch_owner` had the same blind spot: for a call on a child object it walks up to
the class that owns the method, and it stopped at an old file. It now follows the PTH0 path in the
same record. On the installed classes: `Pane Relief Main UI` -> `Panel Actor` owns
`Pre Launch Init.vi` (a `<vilib>` path), and `Special Monitor` -> `Actor Monitor` -> AF's `Actor`
owns `Launch Nested Actor.vi` (relative paths, two old levels). Both answered None before.

Tests: `ComposerSingleCaseTests.An_override_in_a_class_with_no_Parent_item_calls_its_parent` and
`ReaderDispatchOwnerTests.The_walk_follows_a_parent_named_only_in_ParentClassLinkInfo`. Both run on
the classes LabVIEW installs, and both fail without the fix.

## 4. The orchestration rule

**One agent, one output directory.** Two agents were given `C:\temp\HAL_Daq\Tests\` and overwrote
each other's `Test DAQmxAnalogInput Methods.vi` inside two minutes. One then ran the suite and
reported **`4/4 failed`** — which was not a defect in the code under test at all, it was the other
agent's file caught half-written.

A failure report that names the wrong culprit is worse than no report, so:

- an orchestrator hands each test agent `<project>\Tests\<ClassName>\`, created before the spawn,
  and says in the prompt that the directory is theirs;
- an agent writes only inside the directory it was given, does not overwrite a file it did not
  create in that run, and names every path it holds in its report;
- a suite an agent did not build is re-run once on its own before being reported as failing.

Both agent definitions carry this now — `labview-class-generator` Phase 6 and
`labview-caraya-unit-test`'s inputs section.

## 4a. The second run: what the tools actually bought

The same build was repeated cold on **2026-09-03**, same task, same prompts, with the folder emptied
and the 150 accumulated socket VIs moved out of `user.lib\LV_MCP` so it was genuinely cold.

| | run 1, 2026-09-02 | run 2, 2026-09-03 |
|---|---|---|
| base class + tests | 1 214 s | **593 s** |
| child class + methods + tests | 2 220 s | **1 194 s** |
| **wall clock** | **3 434 s** | **1 787 s** (−48 %) |
| inside LabVIEW | 353 s | 362 s |
| **ratio** | **9.7 : 1** | **4.9 : 1** |

LabVIEW's own time did not move, which is the point: what was removed is round trips. The largest
single gain was the §3e fix — the base class's test phase went from **761 s to 162 s**, because two
suites no longer had to be hand-built around a socket the tool refused to author.

And that is with two of the five tools broken on first use. Both defects are below; without the
~250 s they cost, the saving would be nearer 55 %.

## 4b. Two tools were wrong on their first real use

Neither had ever been run end to end when it shipped. Both failures were found by the agents using
them, and both are the same species of mistake: **a tool tested against a plausible fixture rather
than against the one artefact it exists for.**

### `lvai_bind_class_fields` read the private data control one level too high

Every binding was refused with `'Task Reference' is not a field of this class's private data` and a
field list of exactly one entry, `Cluster of class private data`. That reads like a name-matching
problem and is not one.

Measured by unwrapping `NI.LVClass.FlattenedPrivateDataCTL` out of a real class and extracting it:

```
VCTP/TopLevel index 1 -> flat 9:  <TypeDesc Type="TypeDef">          <- the wrapper
                                    <TypeDesc Type="Cluster" Label="Cluster of class private data">
                                      Refnum      "Task Reference"
                                      Cluster     "Error Cluster"
                                      String      "Physical Channel"
                                      NumFloat64  "Sample Rate"
                                      NumInt32    "Samples Per Channel"
```

So index 1 is a **`TypeDef` wrapper**, and the fields are one level inside it. An *exported* `.ctl`
has no wrapper — there index 1 IS the field cluster — which is why `lvai_describe_ctl` read the same
bytes correctly and the binding tool did not, and why the unit tests passed: they were written
against the exported shape.

**The descent is through `TypeDef` and nothing else.** "Descend while there is a single child that is
a Cluster" looks equivalent and breaks a class whose one field happens to be a cluster — an error
cluster, say — by reporting `status`, `code` and `source` as the class's three fields. The `TypeDef`
wrapper is what makes this a class private data control (`Control VI Type` = 3) and is
language-independent. Both readings are covered by tests now.

Cost while broken: **153 s of that run for 3.3 s of LabVIEW** — the failed attempt plus hand-driving
the very `lvpdc_*` helpers the tool wraps. Those helpers ran first time, in the documented order,
with `error out = 0` throughout; only the C# field resolution was wrong.

### `lvai_generate_method_test` answered `ok: true` for a suite LabVIEW refuses to run

The generated suite came out `7101, At least one test is not in a executable state`, and the tool
reported success. The cause: it wired only the class terminal and the error cluster, leaving the
method's **`required` inputs empty**.

`lvai_vi_terminals` on the subject makes it plain — and corrects the guess that the class input is
what is required:

```
obj in                  [ref{UDClassInst}]  conIdx 0,  dynamic
Physical Channel        [tag{14}]           conIdx 5,  required     <- unwired, and fatal
Terminal Configuration  [int32]             conIdx 7,  recommended
error in                [cluster{...}]      conIdx 11, recommended
```

Nothing upstream can see this. AIXML enforces `required` against what the **callee declares**, and
the socket declared no such terminal — so validation passed, the swap verified, and the defect only
appeared when Caraya tried to run the VI.

The fix is in the tool: read the method's own export, give the socket a terminal for each `required`
input, and wire a constant into every one. **And where the type has no default that means anything —
a refnum, an IO-name tag, a variant — refuse the case by name** rather than inventing one:

```json
[{"method":"Initialize","expectErrorCode":-200099,
  "inputs":{"Physical Channel":"Dev1/ai0"}}]
```

A "no task" refnum constant is a decision about what the test asserts, not a detail, and guessing it
is how a green suite comes to pin nothing. The answer now lists every wired input with its value and
whether it came from the caller or from the tool.

**And `inputs` reaches a terminal that is NOT required as well - it did not until 2026-09-25.** Only
`required` inputs were wired, so a value for a `recommended` one was dropped in silence: on the
agent-driven ATM build `"amount":"800"` never reached `Apply Transaction.vi`, the method ran a
withdrawal of 0, and the case "800 is refused" failed against a correct method. A non-required input
is now wired exactly when the case names it - an unnamed one keeps the method's own default - and a
name the method does not declare is refused (`inputTerminalNotFound`), as is the class or error input
(`inputNotSettable`). `docs/cold-build-atm-agents-pc.md` §3.

Note the panes need NOT otherwise match: `{LV.SubVI}` `Replace` **re-types the wires**, which is how
a four-terminal socket swapped cleanly onto an eleven-terminal method in that same run. So the socket
mirrors what the test must *wire*, not the method's whole pane.

## 4c. Two findings about existing tools, from the same run

**`lvai_open_file` can answer `No Error` and leave no project active.** Three opens in a row all
reported success; `lvai_close_active_project` answered `Error 1055, nothing to close` after each, and
`lvai_create_accessors` answered 1055 with `classPathsSeen: []`. What fixed it was **bringing the
LabVIEW window to the foreground** — Chrome had focus. Cost: **270 s of wall clock for 2.9 s inside
LabVIEW**, the worst row of that run.

The tool now checks for itself: after opening a project it reads `Project:Active Project` back and
reports `projectBecameActive`, with `errorKind: projectDidNotBecomeActive` and the foreground cause
named when it did not. Its old hint sent the reader to check the path spelling, which is never the
problem here.

**LabVIEW's save-on-close wrote a stale in-memory project over the file.** Once a project *was*
active, `classPathsSeen` did not list a class created ten minutes earlier — LabVIEW had held the
`.lvproj` since before the edit. `lvai_close_active_project` then saved that stale copy and the
class's entry vanished from the file on disk. This is the `classEntriesRestored` behaviour
`lvai_create_class` already guards against, seen from the other side. **Read the `.lvproj` after
every close.**

## 4d. A generated method cannot read its own fields

Measured 2026-09-03, and it decides a method's whole signature:

```
<Call target="AnalogInput.lvclass\3ARead Physical Channel.vi" .../>
-> Error 53 ... Unsupported SubVI: AnalogInput.lvclass:Read Physical Channel.vi
```

So a generated method either takes its parameters **on the connector pane**, or reaches its accessors
through the socket route (`lvai_placeholder_subvi` + `lvai_swap_subvis`).

**And the socket route WORKS for accessors — this section claimed it collapsed, and that was wrong.**
The claim was written 2026-09-03 from an agent's reasoning, not from a measurement: placeholders are
cached "by signature", so four fields of type class + double were said to give one indistinguishable
socket. Measured the same day, and the code agrees:

```csharp
// PlaceholderTools.Signature
subject.Inputs.Select(t => $"i:{t.Name}:{t.Type}:{t.ConIdx}:{t.Connection}")
```

The terminal **NAME** is in the hash — `o:Minimum Value:double:2:recommended` versus
`o:Timeout:double:2:recommended` — so `Minimum Value`, `Maximum Value`, `Timeout` and an inherited
`Sample Rate` produced four *distinct* stubs, and nine accessors produced nine distinct names.
**Field names are unique within a class by construction, so accessor sockets cannot collide.** The
collapse is real only for panes identical NAME INCLUDED: two methods sharing terminal names, not two
fields sharing a type.

So a generated method *can* read its own fields, and the result is a real HAL rather than parameters
on a pane. Measured over four DAQmx methods that take nothing but the class wire and the error
cluster — `Initialize` alone with six read sockets, two DAQmx polymorphic calls and one write —
`socketsLeft: 0` on all four, and the suite over them runs.

Decide the signature deliberately and say which was chosen. Never report that a method stores a value
in the object when it returns it on a terminal instead.

### The lesson, which is the older one this repository keeps relearning

Three of the wrong rules in this document were written from an agent's *reasoning* about a tool rather
than from a run of it: the socket collapse, `Error 1073` meaning project state (§4e), and the
original claim that class methods were not scriptable at all. Each was plausible, each was written
down as measured, and each cost a session. **A rule about a tool's behaviour needs a run or a reading
of its source, not an inference from its description.**

## 4e. The verification run, 2026-09-03: what held and what did not

Both fixes were exercised cold on a third build of the same task.

| tool | verdict |
|---|---|
| `lvai_bind_class_fields`, field reader | **confirmed fixed.** All five field names resolved in cluster order with correct `fieldIndex`; no `Cluster of class private data`. With `force` both chains ran `export`/`bind`/`import` at `errorCode 0`, and the tool correctly answered `ok: false` because no typedef link resulted |
| `lvai_generate_method_test` | **confirmed fixed for the defect that shipped.** The suite is executable and RAN first try — 5 tests, 0 failures, runner `error out = 0`, no `7101` anywhere |
| `lvai_describe_ctl` | confirmed again, 0.5 s for two verdicts, both borne out downstream |
| `lvai_add_class_method` | second clean outing: four methods, `terminalsRetyped: 2` each, `pathStandInsLeft: 0`, and `Close.vi` proved executable by running it |
| `lvai_open_file`'s `projectBecameActive` | **positive branch only.** `true` on every call across three runs; the `false` branch has never fired |

Two partial verifications worth naming rather than glossing:

- The new `requiredInputs` step ran and reported `wired: []` for all five cases — correct, because
  those panes carry only `error in` (recommended) and the dynamic-dispatch class input. So **neither
  interesting branch was exercised**: not "wire a constant", not "refuse a case by name". Closing
  that out needs a method with a required scalar and a required IO-name tag on its pane.
- `projectBecameActive` has only ever answered `true`. And one assumption is already weaker than it
  was: LabVIEW never had the foreground during that run and the check passed every time, so
  foreground focus is not a blanket precondition — it was the trigger of the original failure, not a
  general requirement.

### `Error 1073` from `lvpdc_export` is a degraded instance, not project state

The tool's own note said `Error 1073` on `Move` means "the class is held by a project the helper did
not reach". Measured 2026-09-03, three configurations, all before a LabVIEW restart:

| project state | result |
|---|---|
| the project open, active, listing the class | `Error 1073` at `Move` |
| no project open | `Error 1055` at the first property node |
| a DECOY project open that does not list the class | `Error 1073` at `Move` |

The third row falsifies the note: no project held the class. After restarting LabVIEW the identical
call succeeded. That instance was already unhealthy — NI's own log carried **200 `DWarn` entries**
timestamped before the session, all `RTSetCleanupProc: leaf and root VIs in different contexts` under
`CLSUIP_InitializeClassIcon.vi` -> `AddVIToClass.vi`. The same run also hit `Error 1562` from the
accessor wizard and needed the restart.

So `1073` here is a symptom of a sick LabVIEW as often as of project state, and the note now says so.

### Two smaller findings

**Re-spawning the SAME test agent collides with itself.** The "one agent, one output directory" rule
covers two *different* agents; it did not cover a class generator that re-spawned its own test agent
after the directory looked empty while the first was still working. Two suites then covered the same
fields and each reported the other's files as foreign. The rule now says: spawn it once, and wait or
resume rather than starting a second.

**`lvai_generate_class_test` wrote GERMAN constant labels** into the user's VIs — `objekt 1`, `wert 1`
— against this repository's English-by-default rule. Pre-existing, spotted by a test agent, fixed.

## 4f. Closing the two unverified branches, 2026-09-03

Both were closed with a purpose-built fixture rather than by waiting for a real class to happen to
have the right pane: `C:	emp\lvmcp_fixture\Probe.lvclass` with one method, `Configure.vi`, whose
pane carries `Rate` [double, required] and `Channel Name` [tag{14}, required].

| branch | result |
|---|---|
| refuse a case by name | `errorKind: requiredInputNeedsAValue`, naming the terminal, its type, and the JSON to add. **Nothing was generated.** |
| wire a constant | `Rate` wired as `0`, `source: "this tool's default"`; `Channel Name` wired as `Dev1/ai0`, `source: "the case's inputs"` |
| the suite runs | 1 test, 0 failures, runner `error out = 0`, **no `7101`** |

So `lvai_generate_method_test` is now verified on all three paths. The fixture cost about 90 s end to
end, most of it authoring one AIXML file, and it is worth keeping for the next change to that tool.

Two things fell out of building it:

**`ConvertAIXMLToVI` does not create the target directory**, and its failure lies about why:
`Error 7, File not found ... Method Name: Save:Instrument`, whose accompanying note then discusses
`Error 1357` and `Error 1051` — a memory conflict — for a folder that simply is not there. Found by
passing a `testViPath` into a `Tests\` folder that did not exist yet. `lvai_generate_method_test`
now creates it.

**The class terminals are `dynamic`, not `required`.** `lvai_vi_terminals` on the fixture reads
`obj in [ref{UDClassInst}] conIdx 0, dynamic` while `error in` is only `recommended`. That is why the
required-input list is usually empty on an accessor-style method, and why the branch went unexercised
for so long: it takes a method with real parameters on its pane.

## 4g. The fourth run, 2026-09-03: three changes verified, two defects in them found

The batch parameters and the health prior were exercised on a cold base-class build.

**`lvai_status`'s `labviewHealth` read correctly** — `dwarnCount: 200`, `looksDegraded: true` — and
then the linkage it exists for **was never exercised**, because nothing failed in a way its arguments
did not explain. A 200-DWarn instance completed a full cold class build, a typedef binding, ten
accessors and five suite runs without incident. That is worth recording as it stands: the prior is
read, its consequence is not yet demonstrated, and a high count is evidently NOT sufficient for the
failures of §4e.

One anomaly: `logWrittenUtc` moved by an hour DURING the run while `dwarnCount` stayed at exactly 200
and the last signature was byte-identical. Whether LabVIEW rotates, caps or rewrites in place is
unknown. `labviewHealth` now also reports `logBytes`, so the next occurrence is one number away from
being settled instead of reconstructed afterwards.

**`lvai_placeholder_subvi`'s `viPaths` was unusable as documented.** `viPath` was still declared
required, so the documented call — `viPaths` alone — was refused by the CLIENT before the server saw
it:

```
MCP error -32602: Invalid arguments ... path: ["viPath"],
  message: "Invalid input: expected string, received undefined"
```

The tool's own "given this, `viPath` is ignored" was unreachable text. With both passed it worked
well: ten placeholders, `failed: 0`, one call, 3.9 s, all ten stubs distinct. `viPath` is optional
now and the pair is checked server-side.

**`lvai_swap_subvis`'s `editsJson` works — and exposed a real defect in its VERIFY step.** Two VIs per
call, twice, `stoppedAt: null`, `socketsLeft: 0` throughout. But a swap between accessors of
DIFFERENT types left the diagram silently broken and was still reported as a correct restore:

```xml
<Call inputs="AnalogInput in:265.AnalogInput out,error in (no error):"
      outputs="AnalogInput out:796.AnalogInput out,Sample Rate:,error out:"
      target="AnalogInput.lvclass\3ARead Sample Rate.vi" uid="796"/>
```

`Sample Rate` is unwired and the assertion's `Actual` is bound to the CLASS wire — LabVIEW's
`Replace` re-attached the value wire to `AnalogInput out` because both are refnums. **`verify`
re-reads CALL TARGETS, not wiring**, so it saw nothing. The parallel swap between `string` and
`int32` restored correctly.

This is §1d's shape again: a check that passes while the diagram disagrees. The tool's note now says
what `verify` does and does not cover, and names the condition — panes differing in type — under
which the export has to be read by hand.

With `verify: true`, the post-save export must succeed and contain a complete AIXML VI document.
If the export is unavailable, the swap reports `ok: false` and `swapExportUnavailable`. The
`verify` step keeps the export reply, `socketsLeft` remains unknown, and the saved swap and
constant counts still describe the edits already written.

**And the largest single row of that run was a missing reader.** 154 s of wall clock for 4.2 s of
LabVIEW went on establishing what types the class's fields carry, because nothing reported them:
`lvai_describe_class` gave names and byte counts but not types, and `lvai_describe_ctl` on the
unwrapped private data stops one level up at `Cluster of class private data`. It took reading
`LvClass.cs` for the 6-bit codec and hand-writing the unwrap. `lvai_describe_class` now reports
`fields` — label, type descriptor, distinguishing attributes, and whether the field is a bound
typedef — from the saved file with no LabVIEW. Verified against the class that run produced:

```json
{"label": "Task Reference", "type": "Refnum",
 "detail": "RefType=UsrDefndTag Ident=Task TypeName=NIDAQ", "isTypedef": false}
```

That is also the check that separates a successful typedef bind from one that installed the type and
no link, which is why it belongs in the describe tool rather than only inside the binding one.

## 4h. The fifth run: the batch paths under load, and what the health prior is actually worth

The child class was built with the socket route — nine placeholders, four swaps — which is the load
the batch parameters were added for.

| change | verdict |
|---|---|
| `lvai_placeholder_subvi` with `viPaths` ALONE | **works.** Nine accessors, nine distinct stubs, `failed: 0`, 6.1 s wall against 3.4 s of summed per-VI time — against nine round trips at ~7 s that is about a minute |
| `lvai_swap_subvis` with `editsJson` | **works.** Four method VIs in one call, 13 nodes, `socketsLeft: 0` each, 5.5 s |
| `lvai_describe_class` `fields` | **works and was sufficient** — it supplied the parent's `Task Reference` type, which is what let the child's `Write Task Reference` be wired without guessing |
| directory creation | **incomplete — see below** |

**The wiring hazard did NOT recur.** An independent read of the export confirmed per method that each
value comes from its own terminal: `physical channels <- Physical Channel`, `rate <- Sample Rate`,
`task/channels in <- Task Reference`, and `Write Task Reference <- task out` rather than the class
wire. So the §4g defect is real but not universal; on this shape `Replace` got it right. The check
still has to be made by hand, because `verify` does not look.

**A method-socket collision was observed, which confirms the corrected §4d rule.** `Initialize`,
`Start` and `Close` have panes identical NAME FOR NAME — class wire plus error cluster — and
collapsed onto one stub, `f7c12667e7`. Harmless here because they never share a diagram, and it is
exactly what the rule now predicts: field names cannot collide, method panes can.

**And a swap target must be CLASS-QUALIFIED once the VI is a member.** `"Start.vi"` came back
`socketsNotOnDiagram` with `errorCode 1055` and the VI unsaved; `"DAQmxAnalogInput.lvclass:Start.vi"`
worked.

### The directory fix was incomplete, and the incompleteness hid itself

`lvai_generate_method_test` created its folder, so the parent agent reported the change verified. The
TEST agent had hit `Error 7 ... Save:Instrument` minutes earlier with **`lvai_generate_class_test`**
and created the directory by hand to get past it — after which the method tool's own creation had
nothing left to do. THREE tools write a VI to a caller-named path; fixing one just moves which one
bites. All three create it now.

### What `labviewHealth` is worth: less than its first wording claimed

It has now been **wrong in both directions**:

| reading | what followed |
|---|---|
| `dwarnCount: 200`, `looksDegraded: true` | a flawless cold build — class, binding, ten accessors, five suite runs |
| `dwarnCount: 0`, `looksDegraded: false` | LabVIEW **crashed** inside `ConvertAIXMLToVI` minutes later, `HeapObjMapImpl.cpp(226)` |

So the count records trouble that HAS happened and does not predict trouble that WILL. Its use is
retrospective — *a call failed for no reason the project state explains; did the count move, and does
a restart cure it?* — and the tool now says exactly that instead of implying a gate.

**One inference to avoid, because it was drawn here and is wrong.** An agent compared the log's size
before a restart (1 553 107) with a reading after it (1 662 552), concluded the file is appended
across sessions, and reported the counter as cumulative. It is not: the file carries exactly ONE
`#Date:` header and is reset at start. The second reading was of a different, fast-growing file — the
new session reached 1.8 MB within half an hour, most of it `UpdateHierarchy: In the middle of out of
order close : Skip`. **Count the headers, do not difference the sizes.**

### The orchestration rule was half a rule

"Spawn the test agent exactly once, an empty directory is not evidence of failure" prevented the
collision of §4c and then caused a new failure: three of five runs ended with the class agent
**waiting** for a child, twice reporting nothing but that it was waiting. The missing half is that
the absence of a result is equally not evidence the agent is alive. The definition now says: read the
filesystem, act on timestamps, and finish the test work yourself when nothing new appears — for which
the class agent has been given `lvai_generate_class_test`, `lvai_generate_method_test`,
`lvai_generate_caraya_test_runner` and `lvai_run_vi_and_read_values`, which it did not have.

### The largest row was a tool that cannot read the files in question

**`lvai_vi_terminals` cannot see inside an `.llb`**, and every DAQmx VI lives in one. Both
`...\create\channels.llb\DAQmx Create Virtual Channel.vi` and the `timing.llb` equivalent answered
`FileNotFoundException`. Hunting for a spelling the tool can never produce cost **240 s of wall clock
against 10 s inside LabVIEW** — the worst row of the run, and it was spent on a question that has a
cheap answer.

The cheap answer is the one this repository already knows: **export an NI example that calls the VI
and copy its `Call` element.** `Voltage - Finite Input.vi` yielded every terminal name and both
polymorphic instance names at once. `lvai_vi_terminals` now says this in its own description, which
is where it is read at the moment it is needed.

**CORRECTED 2026-10-15: the tool reads inside an `.llb` FILE now, on both backends.** The
`FileNotFoundException` was the SERVER's own `File.Exists` check, not a limit of either converter:
NI's `ConvertVIToAIXML` takes `...\configure\task.llb\DAQmx Clear Task.vi` as it is (`errorCode 0`,
the full export), and the pylabview reader extracts the container through `resolve.py` and reads
the member. `docs/aixml-backends.md`, "Reading a VI inside an `.llb` FILE".

### Result

22 tests green across both classes — 4 + 2 on the parent, 4 + 4 + 8 on the child — 12 members all
dynamic dispatch, parent link `Parent Libraries items (plain text)`. The four method error codes
(`-200099`, `-200088` ×3) were OBSERVED by running each VI before any case was written. **No negative
control was run on the child suites**, so their ability to fail is undemonstrated; and one LabVIEW
crash occurred, expected zero.

## 4i. The orchestration defect, and the four changes it produced

The sixth run's base class was the first clean measurement — **592 s at 3.3 : 1**, against 1214 s at
11 : 1 for the same work in run 1, with more delivered (five assertions and a working negative
control, against four and none). The child class was not clean, and the reason was mine.

**"Empty" and "dead" are indistinguishable from outside, and I confused them.** I read a test agent's
output directory, found it empty, concluded the agent had died, and told the class agent to finish
the work itself. The agent was alive — its first file appeared five minutes later. That produced two
writers in one directory, which is the exact hazard this document already warns about, and it cost:

- a **false defect report** against `lvai_generate_method_test`, claiming it discards
  `expectErrorCode` when a case also carries `writeField`. Checked directly afterwards against the
  real class: one `Unbundle By Name`, the `-200088` constant, two `Assert` calls, both labels the
  caller's. The tool is correct; the agent had inspected the OTHER writer's file, which is precisely
  what "cases against fields I never named, with my labels replaced" describes.
- a plausible contribution to three LabVIEW deaths.

The rule this repository already carried — *an empty directory is not evidence that an agent has
failed* — was right and unusable, because it named no way to tell. So:

**The test agent now writes `.agent-heartbeat.md` as its first action** and appends a line per
phase. The class generator reads it and has a table: no heartbeat under two minutes means wait; a
line within five minutes means alive; `FINISHED` means read the files; stale by more than five
minutes means resume once and then finish the work yourself. And **do not poll** — the same run
over-corrected into a filesystem poll loop.

**The class generator can now finish test work unaided.** `lvai_generate_class_test`,
`lvai_generate_method_test` and `lvai_generate_caraya_test_runner` are in its toolset; before this
it could watch a handoff fail and do nothing about it.

**`lvai_generate_class_test` slims its answer by default.** It returned **72 818 characters** for a
five-field class — over the MCP output limit, so it spilled to a file and cost two extra reads to
reach three numbers. It nests a complete `lvai_generate_vi` answer per socket, ten of them. `verbose:
true` restores the old output; a step that FAILED is reported whole either way.

**`lvai_generate_method_test` warms the driver hierarchy first.** Three LabVIEW deaths in one
session, every one while it pulled a DAQmx class member's dependencies in for the first time, with
hundreds of `DSToExtFuncLinkRef::UnFlatten` lines in the log tail. Exporting one method beforehand
made the call succeed, so the tool now does that as its own named step. **It is a mitigation, not a
fix** — the crash is in NI's code, and the honest advice remains: restart LabVIEW and call again.

## 4j. The seventh run: the heartbeat works, and a parser was correct only until it worked

**The handoff completed without intervention for the first time in seven runs.** The heartbeat
appeared about 60 s after the spawn, carried a line per phase, ended `FINISHED`, and the class agent
read it four times over seven minutes and then blocked on the marker. No re-spawn, no second writer,
no poll loop — both failures it was built to prevent stayed away. One gap: the lines carried the
DATE only, so the table's decisive row (*stale by more than five minutes?*) was answerable only from
the file's mtime, which is the thing the file exists to replace. Fixed — every line now carries
`%H:%M:%S`.

**`lvai_generate_class_test`'s slimmed answer: 5.6 kB against 72 818 characters**, nothing missing,
`verbose: true` never needed.

### The defect: a positional anchor that agreed with the right answer while every bind failed

This run was the first in which a typedef bind actually SUCCEEDED — `XNodeErrorCluster.ctl` is a
strict typedef, where NI's obvious `errclust.llb\Error Cluster.ctl` is not. That success broke both
readers:

```
TopLevel[1] -> flat 3  TypeDef ['NI_XNodeSupport.lvlib','XNodeErrorCluster.ctl']  3 children
TopLevel[2] -> flat 9  TypeDef ['AnalogInput.lvclass','AnalogInput.ctl']          5 children
```

Binding re-emits the type pool. `lvai_bind_class_fields` reported `boundInFile: false` for a field
that HAD bound, and `lvai_describe_class` reported the class as having three fields called `status`,
`code` and `source` — the members of the typedef it had just installed.

**The tool could not verify its own success.** `TopLevel` index 1 was never the right anchor; it
merely agreed with the right answer for as long as every bind was failing. The anchors now, in
order: the flat `TypeDef` whose `Label` children name the class's own `.ctl` (exact and
language-independent), then a cluster labelled `Cluster of class private data`, then the old
positional route for an exported `.ctl`, which has neither.

**And a bound field's NAME is not where a plain field's is.** Measured on the same file: a bound
field resolves to a `TypeDef` with no `Label` attribute, and its name sits on that typedef's inner
descriptor. Without that third lookup the field came back as `field 1` — worse than it sounds,
because the name is what `lvai_bind_class_fields` matches a request against, so a field would become
unaddressable by name the moment it was bound.

Both are covered by tests whose fixture is now the MEASURED bound shape. That matters: the previous
fixture put the label on the typedef itself, which is the shape that is easy to write and does not
occur. **This is the third time this parser has been fixed and the third time the fixture was the
reason it shipped broken.**

### A regex over an export, replaced

`lvai_generate_class_test` refused the bound field with `fieldTypeUnknown` for a Control that was
plainly in the export under exactly that name. The lookup was a regex requiring `type=` to follow
`_name=` with no `>` between them — attribute order is not promised and a `description` may contain
`>`. It parses the XML now, and names every terminal it did find when it fails.

## 4k. The same parser, a fourth time — and why the fixture keeps being the reason

The eighth run found a third defect in this reader, and it is the smallest and most instructive of
them. `lvai_describe_class` reported the bound field correctly as `isTypedef: true` and gave its
name as the **empty string**. One attribute away:

```csharp
names.Add(resolved.Elements("Label").LastOrDefault()?.Value      // shipped - always ""
var names = descriptor.Elements("Label").Select(l => (string?)l.Attribute("Text"));   // correct
```

pylabview writes `<Label Text="XNodeErrorCluster.ctl" />` — an EMPTY element — so `.Value` is the
empty string, always. **Two readers in the same file disagreed and the wrong one was the shipped
path.** It also emptied `typedefNameInFile` in `lvai_bind_class_fields`' verify, so a successful
bind reported a name of nothing.

**The unit tests missed it for a NEW reason, and the distinction matters.** The fixture was right
this time; the assertion was incomplete — it checked that the field appeared in `BoundTypedefs` and
never checked the name. Asserting the flag and not the value.

**Then fixing that exposed the fixture problem a fourth time.** The new assertion failed with
`null`, because the fixture modelled the bound field as an INLINE `TypeDef`. In the real file it is
a `TypeID` REFERENCE to the flat typedef, which is where both names live:

```
class cluster child[1] = <TypeDesc TypeID="3"/>
   -> flat[3] = TypeDef, <Label Text="NI_XNodeSupport.lvlib"/>, <Label Text="XNodeErrorCluster.ctl"/>
                inner Cluster Label="Error Cluster"    <- the FIELD's name
```

So the tally on this one parser is: **three defects, and four fixtures that did not match the
artefact.** Every fixture was the shape that is easy to write. The rule is not "write better
fixtures" — it is narrower and cheaper than that:

> **Build the fixture by unwrapping the real artefact and copying its shape, and assert the VALUE
> and not only the flag.** Unwrapping `NI.LVClass.FlattenedPrivateDataCTL` and extracting it costs
> about 20 seconds and needs no LabVIEW. Every one of these four would have been caught by it.

And one of my own: the empty `typedef` column was in an output I had already printed and read past.
The agent found it in the same data. A check whose result you do not actually look at is not a check.

## 4l. Three loose ends, and one rule that turned out to be false

### A socket created MID-SESSION resolves immediately — the search-cache rule is refuted

A run-5 agent reported `Error 53, Unsupported SubVI` on eight freshly written sockets and explained
it as *"LabVIEW's VI search cache is built at startup, so sockets created mid-session are unfindable
until a restart."* That explanation was about to be written down as a rule. It is false.

Measured directly, 2026-09-03, on a running instance with no restart:

```
lvai_placeholder_subvi  ->  LVMCP Stub cf71a012dc.vi, reused: false, 161 ms
lvai_validate_aixml on a VI whose only Call targets that stub  ->  errorCode 0
```

The stub was 161 ms old and resolved by bare name. Three earlier runs agree: runs 6, 7 and 8 all
created sockets mid-session and reported `socketsLeft: 0` with green suites.

So the `Error 53` was real and its CAUSE IS UNKNOWN. What is established is only that a restart is
not the remedy and the search cache is not the mechanism. When it happens, check that the file is
actually in `user.lib\LV_MCP\` under the name the Call uses — do not restart LabVIEW on the strength
of a refuted rule.

This is the fourth rule this document has had to retract, and the pattern is identical every time:
**an agent's explanation of a failure was recorded as if it were the measurement of one.** The
observation (`Error 53` on those eight sockets) is worth keeping. The mechanism was invented.

### `dwarnCount` saturates at 200, so it is a floor and not a magnitude

Measured across four captures of the same log: **three read exactly 200 at three different file
sizes** — 1.94, 1.98 and 2.00 MB — while others read 16 and 146. A count that stops dead on a round
number while the file keeps growing is a cap. NI documents no such limit, so this is inference from
four readings and is labelled as such.

The consequence matters more than the number: **two saturated logs cannot be compared to each
other**, and a count that is not rising is no evidence that nothing new went wrong. `lvai_status`
now reports `dwarnCountSaturated` and phrases the note as *at least 200*; `lastDwarn` is the field
to read past that point.

### A client timeout is not evidence that the work failed

Twice in one run the MCP client answered `Request timed out` / `Connection closed` while the server
kept going and finished correctly — the `.vi` on disk, its mtime and a fresh export all confirmed
the generate, the swaps and the project entry had landed. **Verify before retrying**, or the second
attempt fights the first for the same sockets. Both `lvai_generate_class_test` and
`lvai_generate_method_test` say so in their own descriptions now, which is where it is read at the
moment it is needed.

## 4m. The verify defect from 4g, fixed — and what a wiring check must NOT do

`verify` compared CALL TARGETS only, which is why §4g's broken diagram was reported as a correct
restore. It now also compares **wiring**: one AIXML export before the swap, one after, and any
`Call` node that came out with fewer wired terminals than it went in with is named in `wiringLost`.
`ok` is false when that list is non-empty, because the measured failure produced a diagram that
linked, compiled, ran and asserted against the wrong terminal — worse than a hard error, since the
suite went green.

**THE UID IS THE IDENTITY AND THE NAMES ARE NOT.** `{LV.SubVI}` `Replace` swaps which VI sits in an
existing node, so the uid survives while every terminal may be renamed — a socket's `value` becomes
the accessor's `Sample Rate`. A terminal is wired when its entry carries a net: `obj in:265.X` is
wired, `Sample Rate:` is not. That single distinction is what §4g turned on.

**The design constraint is the FALSE POSITIVE, and it is not hypothetical.** Two shapes in real
export text look like defects and are not:

- **A renamed terminal.** Measured 2026-09-03 on a controlled pair: `Probe Caller.vi` called a
  socket whose output was `result`; retargeted onto a subject whose output is `other` and sits on a
  different pane slot (conIdx 6 instead of 4), LabVIEW **renamed the terminal and kept the net** —
  `outputs="other:83.other"`, two wired terminals before and after. A check comparing names would
  have fired here, on a correct swap. Counting nets stayed silent, correctly.
- **A legitimately unwired output.** A read accessor's class output is unwired because the chain
  ends at that node — verbatim from a working suite:
  `outputs="DAQmxAnalogInput out:,Minimum Value:240.Minimum Value,error out:"`. A check treating an
  unwired output as suspicious would fire on every correct read accessor.

Both are fixtures in `SwapWiringTests`, the second one copied out of a suite that runs.

**What is measured, and what is not.** On a real successful swap: `wiringChecked: true`,
`wiringLost: []`, `socketsLeft: 0`, 140 ms including the extra export — so the check costs one RPC,
not a model turn. The renamed-terminal case above is measured end to end. **A real LOSS has not been
reproduced in LabVIEW** — the refnum collision needs two class panes of the same type, and the
comparison is unit-tested against the verbatim export text that carried it rather than against a
live repeat. Said plainly because §1d's lesson is that a session-level reading is not a file, and a
unit test is not a run.

**A node absent from the AFTER snapshot is not a loss.** Only nodes present in both are compared; a
regeneration that drops a node is a different event, and reporting it here would blame the swap.
`WiringByUid` also returns empty rather than throwing on malformed XML, because it runs after the VI
has already been SAVED — throwing would turn a reporting problem into a lost answer about a
completed edit.

### RETRACTED, 2026-09-04: the wiring check may NOT gate `ok`, and the reason is not a bug

Section 4m above says a lost net makes `ok` false. **It did, for one day, and it was wrong on three
separate runs.** Both agents of run 11 hit it, and between them they established two independent
reasons that together make the comparison *undecidable* rather than merely buggy:

1. **A uid is NOT stable across `Replace` when several nodes move.** Measured on a ten-node class
   suite: the five Write nodes came back as 1070 / 273 / 269 / 230 / 124. Pairing before and after BY
   UID therefore compares unrelated nodes, and the finding printed its own refutation -
   `targetBefore: "LVMCP ClsW5.vi"`, `targetAfter: "AnalogInput.lvclass:Read Error Cluster.vi"`. Those
   are two different nodes. The controlled pair this was designed against kept its uid, which is
   exactly why one measurement was not enough.
2. **A drop in wired terminals is the INTENDED shape.** A socket carries `obj in` / `value` /
   `obj out`; the real accessor carries a class wire plus error terminals that
   `lvai_generate_method_test` deliberately leaves unwired, feeding each method a fresh `no error`
   constant. So a correct swap ends with fewer wired nets than the socket had - which kills the
   aggregate comparison as well, not just the per-node one. There is no counting scheme that
   separates the measured defect from the tool's own output.

**The damage was not cosmetic.** `ok: false` suppressed the caller's `projectEntry` step, so both
agents had to list their test VIs in the `.lvproj` by hand - about 135 s of wall clock each, for a
diagram that was correct.

`wiringLost` stays in the answer, because reading it against an export is occasionally useful. It is
reporting only; `callTargets` and `socketsLeft` are the verdict.

**The process lesson, and it is the one this file keeps writing down.** The check was built from ONE
controlled pair, where the uid happened to survive. That measurement was real and did not generalise
- the same shape as "always 4815" for connector panes and "the export is faithful" for structures. A
property observed once on one instance is a hypothesis; a gate built on it fails on the third run,
in production, on someone else's time.

## 4n. The ninth run: four changes under load, and three defects they did not cover

Cold, 2026-09-03, `C:\temp\HAL_Daq.run9` — LabVIEW stopped beforehand and started by the tool in
**39.4 s**. Two classes, 18 dynamic-dispatch accessors, two Caraya suites, 11 assertions, all green.

| | run 1 | run 2 | **run 9** |
|---|---|---|---|
| wall clock, productive | 3 434 s | 1 787 s | **1 091 s** |
| inside LabVIEW | 353 s | 362 s | **429 s** |
| ratio | 9.7 : 1 | 4.9 : 1 | **2.5 : 1** |
| tool calls | — | — | 67 (19 + 19 + 29) |

**Not the same scope, and the totals must not be quoted as if they were.** Runs 1 and 2 also built
the child class's METHODS; run 9's brief asked for classes, accessors and tests only. What IS
comparable is the ratio, and it moved the right way for the right reason: **LabVIEW's own share went
UP** — 362 s to 429 s — while wall clock fell. The work removed was round trips, not computation.

**The two test suites ran in PARALLEL** in their own directories and neither wrote into the other's.
That is the run-6 orchestration fix holding for the third time.

### What the four new changes did under load

- **The wiring check held, and did not fire falsely.** Two suites, `wiringChecked: true`,
  `wiringLost: []`, 8 nodes and 4 constants swapped each. Every one of those 8 terminals is renamed
  by the swap — socket `value` becomes `Minimum Value` and so on — so a check comparing NAMES would
  have reported 8 losses on correct code. **A real net loss is still not reproduced live**; §4m's
  statement stands unchanged.
- **`dwarnCountSaturated` fired for real**: 36 → 200 across one failing call, `lastDwarn`
  `HeapObjMapImpl.cpp(226): trying to override with non-reserved UID`. It also read `false` at
  `dwarnCount: 0`, so it distinguishes a true zero from a floor.
- **`lvai_bind_class_fields`'s parser, corrected a fourth time, worked on the real artefact** — six
  fields named, `Task Reference` resolved to index 0 and `Error Cluster` to index 1 BY NAME.
- **The timeout note was followed and paid for itself.** `lvai_generate_class_test` timed out at the
  client on a three-field class; the agent checked the file, found the whole call had completed, and
  did not retry. A blind retry would have put two runs on the same numbered sockets.

### Neither source `.ctl` is a typedef, and the tool said so first

`DAQmx Task Name NI_Silver.ctl` and `errclust.llb\Error Cluster.ctl` are both `TypeDefVI="0"`, so
`lvai_bind_class_fields` correctly answered `ok: false`, `boundInFile: false`. **That is the tool
being right.** What matters is that the TYPE took, and the saved file agrees: `Task Reference` is
`Refnum RefType=UsrDefndTag Ident=Task TypeName=NIDAQ` — a genuine DAQmx task refnum.

### D1 — a swap answer that contradicts itself, and costs 100 s to disbelieve — FIXED 2026-09-15

```
"failedAtStep": "swap", "errorCode": "1055",
"nodesSwapped": 8, "constantsSwapped": 4,
"socketsNotOnDiagram": ["LVMCP ClsR1.vi","LVMCP ClsW2.vi", ...]
```

Eight nodes swapped AND five sockets absent cannot both be true, and the export showed all eight
present. This is the half-applied-`Replace` signature — `VI Name` reads back empty, so a node that IS
there looks absent. **~100 s of wall clock for ~3 s of LabVIEW** went on proving the tool wrong about
its own diagram. The file was correctly not saved.

**The cause was one line: `nodesSwapped` was `swaps.Count` — THE REQUEST, echoed back under an
outcome's name.** So it could never disagree with the caller, and every contradiction it produced
was the answer arguing with itself rather than with the diagram.

**THIS PARAGRAPH SAID SO AND NOTHING CHANGED FOR TWELVE DAYS.** It ended *"`socketsNotOnDiagram`
should not be populated when `nodesSwapped > 0` and the call errored; the honest answer is 'the
Replace was half applied'"* — a correct remedy, written as a recommendation, in a document nothing
reads at the moment the field is computed. The identical contradiction then turned up in a cold
build on 2026-09-15, `nodesSwapped: 1` for a swap that matched nothing at all
(`docs/cold-build-pumpstand.md` §4), and was written up there as a NEW finding because nobody
connected the two. **Third occurrence of one defect, and the fix is four lines.**

`SwapTools.NodesThatLanded` decides it now, and the rule is what the measurement always implied:
**an errored helper landed NOTHING**, because a `Replace` that fails leaves its error on the wire
and that stops `Save.Instrument`, so the file on disk is untouched whatever happened in memory.
Otherwise the count is the sockets the helper actually FOUND. `nodesAsked` keeps the request
visible beside it, so nothing is lost — only the two are no longer confused. A reply carrying no
name list at all falls back to the request rather than inventing a zero.

**The process lesson is the one this repository keeps paying for, and it is about where a fix is
written.** `CLAUDE.md` already says it for a different field: *"When a measurement contradicts a
number, fix the thing that PRODUCES the number, not just the paragraph you happen to be writing."*
That was written after `dwarnCount` was corrected by hand in prose while the counter kept lying.
This is the same shape with a twelve-day fuse. **A remedy recorded as a recommendation is not a
fix; it is a note for someone who will not read it.**

### D2 — the runner lands at project ROOT and the tool calls it "already listed" — FIXED 2026-09-15

Reproduced identically by both agents, so it is systematic and not a collision:

```
"added": 0, "folder": "Tests DAQmxAnalogInput",
"listed": ["Run DAQmxAnalogInput Tests.vi"], "note": "Already listed; nothing added."
```

The `.lvproj` has both test VIs correctly inside their folders and **both runners at target level**.
LabVIEW adopts the open runner during the save, and the tool's "already listed" test searches the
WHOLE project rather than `testFolderName`, so it never moves it in. Cosmetic — the runner is
findable and runs — but `added: 0` reads as "the folder is correct" when it is not.

**FIXED as reporting, not as a move.** The answer now carries `listedElsewhere` —
`[{name, folder}]`, the folder being the chain of `<Item>` names from the target down, or
`the target itself` for one at root — and the note says where it went and why it stayed there.
`LvClass.ListedViPlaces` is that read; `TestTools.ListedElsewhere` decides, and a folder chain
ENDING in the wanted name counts as the right place, because `AddVisToProject` finds the folder by
name at any depth.

**Nothing moves, and `ok` does not turn on it — both deliberate.** The search that finds a VI at
any depth is RIGHT: two items for one file is the worse outcome, and an item inside a class or a
library is owned by that item, so moving it would be a change to the user's project nobody asked
for. And the runner is findable and it runs, so this is information rather than a verdict — the
same rule `wiringLost` earned the hard way, having gated `ok` for one day and been wrong every
time it fired. **What was defective was the sentence, not the placement.**

Four tests in `ProjectTestEntryTests` pin it, and the first reproduces the measured case without
LabVIEW: a runner planted at target level beside the folder, `AddVisToProject` correctly answering
`0`, and `listedElsewhere` naming it. This finding sat here as a description for twelve days beside
D1, which is the fuse that entry is about — so it is closed in the code, not in the prose.

**AND SINCE 2026-09-25 THE ADOPTED CASE IS MOVED after all — the objection above was about a place
someone CHOSE, and the adopted entry is not one.** What changed is a discriminator, not the rule:
the step reads the project before the close, so a requested VI that was NOT listed before and sits
at TARGET level afterwards was put there by this call's own save. `TestTools.JustAdopted` picks
exactly those, `LvClass.RemoveTargetLevelVis` takes their line out (line-precise, a line that does
not read as one self-closing item is left alone), and the ordinary add puts them in the folder;
the answer names them in `movedIntoFolder`. Everything else is still report-only, for the reasons
above: a VI listed ANYWHERE before the call - target level included - stays, and so does one
inside a class or library. The trigger was the direct test routes, which generate with the project
open and so hit this on every run; the runner case recorded here and in
`docs/cold-build-torquebench.md` §5 is the same entry and is moved the same way. The control arm is
a unit test and was run against LabVIEW too: a test at target level before the call stays there.

### The socket slot names are FIXED and the folder is GLOBAL

`lvai_generate_class_test` writes `LVMCP ClsW1..N` / `ClsR1..N` into
`user.lib\LV_MCP\`, one installation-wide set. Two agents generating suites at the same time use the
same files. Measured here: the count stayed 31 before and after, and **8 of them carry mtime 17:14**
— they were overwritten in place, not reused.

**A COUNT IS NOT EVIDENCE OF REUSE, and one agent concluded it was.** Both agents saw 31 in and 31
out; one checked mtimes and reported "not reused", the other inferred "everything reused" from the
count alone. The mtimes settle it. The two runs happened not to collide; nothing prevents it.

## 4o. Interface members, 2026-09-07: two gaps in `lvai_add_class_method`

Found building `IVehicle.lvclass` with the two shapes NI's `Basic Interfaces` uses — one dynamic
contract, one concrete member whose pane carries a *different* class. Both gaps are ordinary class
bugs; an interface is simply where they cannot be avoided.

### A static member was refused, and a passing test said otherwise

`dispatchTerminals` has always been documented as omittable, and `MethodRequest.ParseAll` accepted
the omission — the unit test `AStaticMemberIsExpressedByNamingNoDispatchTerminals` asserted exactly
that and passed. One function later the call site did:

```csharp
["dispatch terminal indices"] = string.Join("|", indices ?? []),
```

which sends `""`. `lvai_run_vi_and_read_values` **refuses an empty value** — names and values are
paired by position, an empty one does not survive the helper's `Spreadsheet String To Array`, and
every later input would land on the wrong control. So a static member answered
`badArguments … has an empty value` and stopped at `member`, **after** the conversion and the pane
rebuild had already run.

The input is now omitted entirely when there is nothing to dispatch; the helper's control keeps its
own default and the wire-rule loop runs zero times.

**The lesson is `CLAUDE.md`'s fixture rule from a new side.** The feature was covered by a test that
could not fail, because the test stopped at the parse and the defect was in the code that consumed
it. The regression test now asserts on the input map itself, which is why `HelperInputs` was
extracted from the call site — an untestable expression inside an async method is where this hid.

### A terminal could not be typed on another class

`classTerminals` retyped every named terminal to `lvclassPath`. NI's interfaces do the opposite:

| `Lever.lvclass` member | `Lever in` | the interesting terminal |
|---|---|---|
| `Multiply Force.vi` | `dynamic` | — the contract |
| `Pry.vi` | `required` | **`Pryable in`**, an object of a different interface |

An entry may now be an object instead of a name, and the helper takes a second pipe-separated array
of one path per terminal, indexed alongside the names:

```json
"classTerminals": ["IVehicle in",
                   {"terminal": "Engine in", "class": "C:\Vehicle\Engine\Engine.lvclass"}]
```

A bare name still means the method's own class, so every existing call is unchanged. A path that
does not exist is refused up front, because `Replace` against a missing file is refused by LabVIEW
rather than reported.

### And the helper cache had to be fixed first

Adding a control to `lvai_add_class_method.xml` would have changed nothing at run time: this site
still keyed on `!File.Exists(helperVi)`, so the cached VI from before the edit would have kept
running — with no error, because a control that is absent simply keeps its default. Same bug as
2026-08-31 in `ClassTools`, and it recurred because that fix was a `private static` method the other
file could not reach. The check now lives in `Infra/HelperCache.NeedsRebuild`;
`docs/lvclass-interfaces.md` §5 lists the ~13 sites that still key on existence alone.

### Verified against LabVIEW the same day

Both changes were run for real on a throwaway copy of the interface, building a **new static member
with three class-typed terminals across two classes** — NI's `Pry.vi` shape exactly:

- `ok: true`, every stage `error out = 0`, `terminalsRetyped: 3`, `dynamicDispatchTerminals: []`,
  `verifiedOnDisk: true` with `pathStandInsLeft: 0`. 7.1 s end to end.
- **`inputsSent: 5`, not 6** — the `dispatch terminal indices` input really was omitted, which is
  the static-member fix seen from the run's own answer.
- The helper VI was **rebuilt** (`step: helper` in the prologue) from the edited AIXML, which is the
  cache fix firing live; the cached copy on disk was four days old.
- `lvai_vi_terminals` reads the result as `IVehicle.lvclass:Probe Engine Power.vi` with `IVehicle in`
  `required` — a member, and static.

### The verify step counts terminals; it does not check WHICH class

Worth knowing before trusting `verifiedOnDisk`. `classTypedTerminals: 3` would read exactly the same
if all three terminals had been retyped to the method's own class — which is precisely what the old
code did and the new code must not. So the per-terminal fix was confirmed one level lower, in the
saved file's `VCTP`, where each type descriptor names its class:

```xml
<TypeDesc Type="Refnum" RefType="UDClassInst" Label="IVehicle in"><Item Text="IVehicle.lvclass"/>
<TypeDesc Type="Refnum" RefType="UDClassInst" Label="Engine in">  <Item Text="Engine.lvclass"/>
<TypeDesc Type="Refnum" RefType="UDClassInst" Label="Engine out"> <Item Text="Engine.lvclass"/>
```

`pylv_extract` reads that with no LabVIEW. **The front-panel heap does NOT carry the class name** —
`udClassDDO` objects have no label and no `.lvclass` string in them at all, so the heap can only ever
answer "class-typed" and never "typed on what". Extending the tool's verify to compare `VCTP` labels
against the requested classes is the obvious next change and is not done.

### Re-running on a member that already exists is Error 1004, and the hint names the wrong cause

Measured in passing, because it was the first thing tried. Repairing an existing member in place —
`vi` with no `aixml`, `panePattern: 0` — retyped all three terminals correctly in memory and then
answered **`add member error`, code 1004** at `AddItemFromMemory`. §3.0 records 1004 for wiring the
VI's full *path* where its bare name belongs; here the bare name was right, and the likely cause is
that a VI already owned by a library is known to LabVIEW by its **qualified** name. Not established.

Two things follow, and the second is the useful one:

- The tool's `Hint` for that stage names **Error 56002** ("already a loose project item"), which is
  a different cause and sends you to the project. The hint should distinguish the two codes.
- **Nothing was written.** `wire rule`, `save vi` and `save class` all inherited the 1004 through the
  error chain and did not run, so the on-disk VI and `.lvclass` were byte-identical afterwards
  (md5 unchanged). That is §1c and §1d working as designed: a retype that does not reach both saves
  reaches nothing, and the in-memory `terminals retyped: 3` was not evidence of anything.

### A pre-existing defect the verification run walked into

`lvai_add_class_method` threw `InvalidOperationException: The node already has a parent` instead of
reporting a failed verify. The evidence object is attached to the method's `steps`, and the same
instance was then passed as the failure `detail`; System.Text.Json refuses a node that already has a
parent. So the ONE branch that exists to report a repair which never reached disk - §1d's whole
reason for being - produced an exception with no method list, no steps and no hint.

It had never fired because every previous call retyped every `path` stand-in on the pane. The call
that took it asked to retype **one of three**, so two stand-ins were legitimately left, `verify`
failed as designed, and the report died on the way out. Fixed by building a fresh detail object,
which also reads better: it names the counts and says which of the two causes it is - a terminal
left out of `classTerminals` (or spelled differently there than on the pane), or a retype that
stayed in memory.

### Cost

The run that found all this: **~14.5 min of wall clock against ~35 s inside tools over 36 calls, a
ratio near 25 : 1.** LabVIEW's share was 5.1 s per `lvai_add_class_method` call and never varied.
Practically all of it was the model re-deriving AIXML of a shape that does not change — the same
signature that justified this tool in the first place.

## 4p. Two fixes to `lvai_add_class_method`, 2026-09-07 — validation and idempotency

Both came out of one four-class build (`IVehicle` + `Bicycle` + `Car` + `Offroad Bicycle`), and both
are cases where the tool reported success or a misleading failure over a real defect.

### The tool skipped validation on purpose, and that also skipped ORDINARY wiring faults

`lvai_add_class_method` converted without validating, because for a class-typed wire the validator is
genuinely stricter than the converter — §3 of `docs/labview-lunit-testing.md` and the `Error 53`
measurement of 2026-09-01. That reasoning is sound and the conclusion drawn from it was too broad.

Measured: three `Describe.vi` overrides came back

```
ok: true, terminalsRetyped: 2, verifiedOnDisk: true, pathStandInsLeft: 0
```

and then answered **`Error 1003`** when run. Every file-level check passed — the describe, the AIXML
export, the `udClassDDO` count of §1d. What discriminated a broken *diagram* from a broken *class*
was two controls: the static interface member returned its constant, and a wizard-made accessor ran
clean, so the owning libraries were not blocked. Running the skipped `lvai_validate_aixml` on the
author's own source then named the fault **in 75 ms**.

So the validator's strictness is a property of ONE case, not a reason to never call it. Since NI's
validator was removed (2026-12-21) the tool puts each method's AIXML through the COMPOSER first and
STOPS on any verdict but `clean`:

| verdict | what happens |
|---|---|
| `clean` | the composer builds the AIXML; convert. The composer does NOT type-check wiring, so read the method with `lvai_exec_state` |
| `composerRefused` — the composer cannot build the document (its `UNSUPPORTED` line) | **STOP**: nothing of this member is converted, the class entry is left as it was |
| `realFault` — any other non-zero answer | **STOP**, with the message |

History - while NI's validator ran, its refusals were CLASSIFIED: `validatorFailed` (NI's validator
failed inside its own `Get Errors` call) and `classWireStrictness` (the message named a `.lvclass`,
`UDClassInst` or `LabVIEW Object` outside its `occurred at` call chain) converted anyway, and only
`realFault`, anything else, stopped. Both classifications went with the validator on 2026-12-21.

**The call chain does not count, measured 2026-10-17 on a grpc build.** The validator answered
`Error 1018 occurred at Invoke Node in LV AI gRPC Service.lvlibp:...ValidateAIXML.vi->...LVAI.lvclass:Start Sync.vi ... Method Name: Get Errors`.
The `.lvclass` was NI's own service class in the call chain, and the classifier took it for a class
wire. Nothing in the message was about the document, and the convert wrote a correct, executable
method. It was `validatorFailed` from then on, and a class named only in the `occurred at` line was
not a class-wire complaint.

The classifier was deliberately conservative: an unrecognised message counted as a real fault,
because waving one through was the failure being fixed. `validateFirst: false` skips the step
altogether.

The step appears in each method's `steps` as `preValidate` with its `verdict`, so a refusal is
visible rather than silently tolerated.

### Re-running over an existing member left it WORSE than before the call

§4o records `Error 1004` for one shape of this. The other shape is `Error 56002`, and it is worse
than a failed call:

`AddItemFromMemory` answers 56002 when the VI is already a member. That error travelled down the
error chain, so `SetWireRule`, the VI's `Save.Instrument` and the class `Save` were **all skipped** —
while the freshly converted diagram had **already been written to disk** by the convert step. So the
member ended up with the new (stand-in-typed) diagram and none of the repair: not a no-op, a
regression. Recovery was the documented rebuild — close the project, delete the `.vi` *and* its
`<Item>` block from the `.lvclass`, re-add.

**AND THE FIRST FIX FOR THIS WAS WRONG, caught by testing it.** It filtered `56002` alone, and a
plain re-run does not answer 56002 — measured the same day on `Bicycle.lvclass:Describe.vi`,
`vi` with no `aixml` and `panePattern: 0`:

```
terminalsRetyped: 2, failedStage: "add member error", stageErrorCode: 1004
member already existed: 0        <- the filter never fired
wire rule / save vi / save class: all 1004, inherited
```

So there are **two** codes, from two different states, and §4o had already recorded one of them
without the connection being made:

| code | state | what it means for a re-run |
|---|---|---|
| `56002` | the VI is already a **loose project item** — the project was open when the VI was converted | no-op |
| `1004` | the VI is already a **member** — LabVIEW knows it by its qualified name | no-op |
| `1004` | the `Name` input got a full **path** where a bare name belongs (§3.0) | a real bug |

The last row is why `1004` may not simply be tolerated: two of its causes are opposite verdicts.
The discriminator is the class file itself — plain XML, no LabVIEW — so `ClassMethodTools`
reads it before the helper runs and passes a `member exists` flag, and the helper's condition is
**`(56002 or 1004) and memberExists`**. Tolerance therefore applies exactly where re-adding is a
no-op and nowhere else; a wrong-`Name` 1004 against a class that does not list the VI still stops
the chain, and its hint now says so instead of blaming the project.

Nothing was damaged by the failed re-run, and the reason is worth keeping: with no `aixml` there
is no convert, so there was no new diagram on disk to be left behind. `md5sum` on the `.vi` and
the `.lvclass` was unchanged. **The dangerous combination is convert + a skipped save**, which is
the shape the fix is really for.

Fixed in the helper rather than in C#, because the decision belongs where the error is raised:

```xml
<Node _name="Unbundle By Name" fields="code" inputs="input cluster:90.error out" .../>
<Constant _name="loose project item code" type="int32" value="56002" uid="111" .../>
<Constant _name="already a member code"   type="int32" value="1004"  uid="118" .../>
<Node _name="Equal?" inputs="x:110.code,y:111.value" outputs="x = y?:112.eq" .../>
<Node _name="Equal?" inputs="x:110.code,y:118.value" outputs="x = y?:119.eq" .../>
<Node _name="Or"  inputs="x:112.eq,y:119.eq"  outputs="x .or. y?:120.or"   .../>
<Node _name="Equal?" inputs="x:16.value,y:116.value" outputs="x = y?:117.eq" .../>
<Node _name="And" inputs="x:120.or,y:117.eq" outputs="x .and. y?:121.and"  .../>
<Constant _name="no error" type="cluster{bool.status,int32.code,string.source}" value="[false,0,]" .../>
<Node _name="Select" inputs="t:113.value,s:121.and,f:90.error out" outputs="s? t\3Af:114.sel" .../>
```

Everything downstream takes `114.sel` instead of `90.error out`, and the boolean surfaces as a new
indicator `member already existed` → `memberAlreadyExisted` in the answer. Every code other than
those two still stops the chain, and so does either of those two on a class that does not list the
VI. A second run therefore retypes, rewires and saves exactly as the first did.

The helper was validated against LabVIEW at each step: `lvai_check_aixml` clean, `lvai_validate_aixml`
`errorCode 0` — 427 ms for the 56002-only version, 495 ms with the gate added.

### The lesson both share

Neither defect was reachable through the tool's own reporting. One reported `ok: true` over an
`Error 1003`; the other reported a failure whose stated cause pointed at the project. In both cases
the evidence that settled it came from **outside** the tool — a run, and a byte comparison of the
saved file. That is the third and fourth time in this document that a session-level reading passed
while the artefact disagreed. Ask the file, or run it.

**And the same lesson caught the FIX.** The 56002-only filter passed its unit test, validated
against LabVIEW, and did nothing at all for the case it was written for — because the code it
watched for was not the code that case raises. What found it was running the tool against a member
that really existed. A fix is not verified by the test that was written alongside it; it is
verified by reproducing the original failure.

### Verified against LabVIEW, 2026-09-07

| what | result |
|---|---|
| `preValidate` on an ordinary wiring fault (`Increment` with an input named `y`) | `verdict: realFault`, stopped in **104 ms**, message names the terminal; no `.vi` written, no class member added |
| `preValidate` on a clean method AIXML | `verdict: clean`, converts as before |
| re-run over an existing member, 56002-only filter | **`1004`, filter never fired** — the measurement that corrected the fix |
| `.lvclass` and `.vi` after that failed re-run | `md5sum` unchanged — no `aixml`, so no convert, so nothing to leave behind |

## 4q. Run 3 of the same build, and the gap it exposed by closing another one

The third cold rebuild of the same four-class hierarchy, after the uid, project-state, layout and
measured-values changes. Everything asked of it held, and the run cost MORE than run 2 for a reason
worth recording.

| | run 1 | run 2 | run 3 |
|---|---|---|---|
| wall clock | 1966 s | 1168 s | 1543 s |
| class build alone | ~755 s | ~431 s | 431 s (118 s inside LabVIEW) |
| test phase | ~900 s | 634 s | **890 s** |
| low-uid DWarns | 0 | 24 | **0** |
| `DestroyPlatformEvent` | 15 | 14 | 26 |
| `bad parent in MoveItem` | 3 | 2 | 3 |
| unrequested project closes | — | 4 | **0** |
| methods tested | yes | **no** | yes |

### What the fixes did

- **uids from `AixmlCheck.SafeUidBase`**: 24 → 0, exactly as the controlled pair predicted.
- **`lvai_generate_class_test` leaving the project closed**: `projectLeftOpen: false` on all five
  calls, and the agent inserted none of run 2's four compensating closes.
- **One folder per class**: nothing at the project root but the `.lvproj` and LabVIEW's own
  `.aliases`/`.lvlps`. It was load-bearing here — four VIs are called `Describe.vi`.
- **Handing the test agent the MEASURED method outputs**: three `Describe` suites plus
  `Get Type Name`, where run 2 left all five methods untested.

`DestroyPlatformEvent` went UP, and that is not a regression of anything changed: it tracks the
number of close and helper operations, and run 3's test phase ran far more of them. The agent split
it 2 → 14 across the class build and 14 → 60 across the test run.

### THE GAP THAT CLOSING A GAP EXPOSED

`lvai_generate_method_test` had two case shapes — `expectErrorCode` and `writeField`+`value` — and
**neither can assert a value the method RETURNS**. A `Describe.vi` is exactly that, so the moment
the class agent started handing over measured method strings (which is what fix 4 was *for*), the
test agent had somewhere to aim and no tool to aim with. It hand-authored four tests, and the test
phase went 634 s → 890 s.

So fix 4 created the demand without the supply. The lesson generalises past this instance: **when a
change makes an agent attempt something new, check that the tool it will reach for can express
it** — otherwise the measured saving lands as a measured cost one phase later.

The third shape is now `expectOutput` + `expectValue`:

```json
[{"method":"Describe","expectOutput":"description",
  "expectValue":"Bicycle - a human-powered two-wheeled vehicle."}]
```

Three things about it are deliberate, and each is a failure mode this document already records:

- **The terminal's TYPE is read off the method's own export**, from the parse
  `RequiredInputsAsync` already does — no second round trip, and no `outputType` to get wrong
  (it exists as an override).
- **A name the method does not declare is REFUSED, with the available names listed.** `{LV.SubVI}`
  `Replace` re-attaches wires BY NAME (§4m), so a misspelling would leave the real terminal
  unwired, the socket's wire in place, and the suite green having asserted a default. Nothing
  downstream can see that — the swap reports `ok`, `socketsLeft: 0` and a clean export.
- **The socket's stand-in value is the type's DEFAULT, never the expectation.** Seeding it with the
  expected value would make a socket that never got swapped pass anyway, which is the precise shape
  of the vacuous green run in §4b and §4o.

### Two more from the same run

**`lvai_swap_subvis`' documented batch mode was unreachable.** `editsJson` promised that `viPath`
"is ignored", but `viPath` was a required positional parameter, so the CLIENT refused the call
against the schema (`-32602 Invalid arguments`) before the server could honour its own contract.
The caller worked around it with a dummy path. **Identical to the defect fixed on
`lvai_placeholder_subvi` on 2026-09-03** — a parameter one mode ignores must not be mandatory in
the schema. `viPath` is optional now and its absence is refused by name.

**An interface's STATIC member runs as a top-level VI.** `IVehicle.lvclass:Get Type Name.vi`
returned `Vehicle`, `error out.code = 0`, with an `IVehicle.lvclass` object on its out terminal.
The class-generator definition said an interface "cannot be instantiated, so no object exists to
feed it" — false; the interface-typed control has a usable default. The rule it justified still
stands, with the right reason: a **dynamic** member cannot be tested because any object you could
wire in belongs to an implementing class and dispatches to that class's override. A static one is
ordinary code.

## 5. What is NOT measured yet

Honest limits, so nobody reads this document as a warranty:

- **Three of the five tools are now proven end to end; two were proven wrong and fixed.** The
  2026-09-03 run exercised `lvai_describe_ctl` (worked), `lvai_add_class_method` (worked, first use,
  four methods, no retry) and `lvai_generate_class_test` (worked, non-scalar field included).
  `lvai_bind_class_fields` and `lvai_generate_method_test` failed as §4b describes, were fixed, and
  **both fixes are now verified against LabVIEW** — §4e for the field reader, §4f for all three
  required-input paths.
- **The recursive default's refnum branch is still unproven.** The one field that would have
  exercised it — a DAQmx task reference — was legitimately skipped by the test agent, which declined
  to invent a literal for a hardware handle. That was the right call and it leaves the branch
  untested.
- **`lvai_add_class_method`'s combined order** was composed from two helpers that were each measured
  separately — `scripts/lvlu_add_test_method.xml` (retype + membership) and the DAQmx run's
  `daq_member.vi` (membership + wire rules). Observed since, repeatedly: five VIs on 2026-09-07 with
  `error out = 0` at every stage, including on an interface.
- **The two 2026-09-07 changes are verified against LabVIEW**, on a new static member with three
  class-typed terminals across two classes — §4o. What is *not* covered: a per-terminal class on a
  **dynamic** terminal (every measured case put the foreign class on a static one), and the verify
  step still cannot tell a right class from a wrong one.
- **No polymorphic dispatch through the base class.** The DAQmx methods are dynamic dispatch on the
  child; the base carries no matching stubs, so a caller holding a base-class wire cannot dispatch
  to them. Creating those stubs is now a `lvai_add_class_method` call away and was out of scope.
- **Nothing here has run against real DAQmx hardware.** Every DAQmx assertion is a no-device error
  code.

---

## 4q. `lvai_swap_subvis` could not see a call inside a loop or a case frame

**Measured 2026-09-16, and fixed the same day.** The helper collected its candidates from
`{LV.Diagram}` `SubVIs[]` on the block diagram. That property lists the nodes of the diagram it is
*asked about* and does not descend into structures, so every call nested inside a `While Loop` or a
`Case Structure` was invisible to it.

The failure did not look like a missing traversal. It looked like a wrong name. Measured on a VI
with five subVI calls, three on the top-level diagram and two inside the True frame of a Case
Structure:

```
nodesAsked: 5        nodesSwapped: 0
socketsNotOnDiagram: ["LVMCP Stub ef4e460823.vi", "LVMCP Stub 21f035556d.vi"]
diagramSubVis:       [the three top-level names only]
```

(`nodesSwapped: 0` because that same run also hit `Error 1055`, no active project. The number that
matters here is the LISTING, not the count.)

`socketsNotOnDiagram` says the name is not on the diagram. Both nodes were plainly there, one case
frame down. A caller reading that field does what its text tells them to do — check the spelling
against `diagramSubVis` — and finds the two names genuinely absent from the listing, because the
listing has the same blind spot.

### Why it had not been noticed

Every call the toolchain places in a real application is nested, because a generated top-level VI is
a loop. The tool therefore worked on unit-test suites, whose sockets sit on the top-level diagram,
and failed on the first application — a generated ATM main VI holding its whole controller in one
`While Loop`, six subVI calls, two of them additionally inside frames of the state Case Structure.

### Why the documented fallback did not help

`pylv_apply {"op":"retarget"}` reaches a nested node without trouble: it edits link records and
never walks a diagram. It also produces a VI that LabVIEW will not load.

| what the retarget reported | what LabVIEW said |
|---|---|
| `callTargets` naming all five real subVIs | |
| AIXML export clean, `errorCode 0` | |
| | `execState 0` — eBad |
| | `Missing subVI Get Accounts File Path.vi in VI PT Probe.vi` (and four more) |

Measured twice, the second time on a caller sitting in the **same folder** as every target, so
LabVIEW's usual search beside the caller does not rescue it. Whatever the rewritten path record
lacks, it is not something the file layout supplies.

So before the fix there was **no route at all** from a generated main VI to its own subVIs, and the
symptom on each route pointed somewhere else: at a misspelt socket on one, at a missing file on the
other.

### The fix

`Traverse for GObjects.vi` walks the whole block diagram:

```xml
<Constant _name="SubVI Class Name" type="string" value="SubVI" .../>
<Constant _name="Block Diagram"    type="uint16{FP,BD,Other}" value="1" .../>
<Call target="VI Scripting - Traverse.lvlib\3ATraverse for GObjects.vi"
      inputs="VI Refnum:22.vi reference,Class Name:27.value,error in (no error):26.error out,
              Traverse Target:28.value,Other Refnum:,Traverse Generated Code (F):"
      outputs="dup VI Refnum:29.dup,References:29.subvis,# of Refs:,error out:29.error out" .../>
```

Three things about it are not optional:

- **It returns `GObject` references, not `{LV.SubVI}` ones.** Each must go through
  `To More Specific Class` with a `ref{LV.SubVI}` constant before `VI Name` is read or `Replace` is
  invoked. A helper that traversed without the cast fails on the first node.
- **`Traverse Target` is `1`, the block diagram.** Index 0 is the front panel and finds no subVI
  node at all — an empty candidate list, which reads exactly like the bug being replaced.
- **Do not close `dup VI Refnum` separately.** It duplicates the refnum the helper already holds;
  closing both gives `Error 1026` after the save has happened, which looks like a failure and is
  not.

The VI lives in an `.llb` (`vi.lib\Utility\traverseref.llb`), so `lvai_vi_terminals` cannot read it
and a bare name does not resolve. (Corrected 2026-10-15: the bare name fails because the VI is a
LIBRARY member - `traverseref.llb` is a folder, and the `.llb` itself does not stop a `Call`;
`docs/aixml-reference.md` §9, "`.llb` targets on the two backends".) The qualifier and every terminal name above came from exporting
NI's own `Obtaining Unknown Object References.vi`, which is the documented route for any
library-owned VI.

### What it changed

The two columns are DIFFERENT VIs, and saying so matters: the blind spot was found on the
five-call `Perform Transaction.vi` above, and the fix was verified on the six-call main VI, which
had never been swapped by this tool at all because no route to it existed.

| | before the fix, 5-call VI | after the fix, 6-call main VI |
|---|---|---|
| calls nested in a structure | 2 of 5 | 6 of 6 |
| names in `diagramSubVis` | 3 | **6** |
| entries swapped in one call | 0 of 5 (also `Error 1055`) | **5 of 5** |
| `socketsNotOnDiagram` | two nodes that were on the diagram | none |

The remaining `socketsLeft: 1` after the fix is the documented duplicate-name case — the main VI
calls `Verify Account.vi` twice and `swapsJson` cannot say which node gets which target — and it
costs a second call, exactly as `docs/cold-build-kilnrig.md` §2 records.

The end-to-end check is the one that counts: the main VI was regenerated to sockets, linked by one
swap call plus the duplicate's second, and its scripted customer session then ran green through all
six steps.

### The regression guard

`SwapTraversalTests` asserts against the shipped `scripts/lvai_swap_subvis.xml`, not a fixture copy:
the claim is about what the helper does, and a fixture would keep passing while the helper drifted
back. **Its control arm matches `read+SubVIs[]`, the property-node spelling, not the bare name** —
the first version matched the bare name, failed, and was right to: the helper's own description
contains `SubVIs[]` where it explains why that property is not used. A whole-file substring check
was asserting against prose.

## 4r. The retype raced the membership step, and a `vi`-only re-run orphaned the method — 2026-10-12

**The report.** `C:\Temp\BackendCompare` built the same `Sensor` class on both backends. On
`pylabview`, `lvai_add_class_method` answered `failedAtStep: verify`, `classTypedTerminals: 1`,
`pathStandInsLeft: 1`, `expected: 2` — while the member step said `terminals retyped: 2` and every
stage `error 0`. `pylv_extract` showed `Sensor out` still `stdPath`, `Sensor in` `udClassDDO`. The
failing AIXML wires `Sensor out` from `Read Gain.vi`'s `Sensor out` — a CLASS wire, because the
composer resolves the accessors by file — and `Scaled Value v2.xml`, wiring it from the `Sensor in`
control, succeeded. A repair re-run with `{"vi": …}` only then hit `add member error 1004`.

### The stated hypotheses did not reproduce

Both suggested causes were tested first and neither holds in a clean LabVIEW:

| run | state | result |
|---|---|---|
| copy of the Pylab class, the failing AIXML | project closed, nothing loaded | **ok**, 2 of 2 retyped on disk |
| fresh class, `create_class` → `create_accessors` → the failing shape | as the original: accessors just made by the wizard, project open | **ok** |
| the same, `classTerminals` reversed (`out` first) | — | **ok** |
| a gRPC arm with a same-named `Sensor` class built and closed first, then the Pylab arm | — | **ok** |
| the same, after a gRPC export loaded the other `Sensor` into the add-on's instance | — | **ok** |

And the composed file is not the variable: `Scaled Value.xml` and `v2.xml`, composed side by side,
give byte-identical front-panel heaps; the block diagrams differ only in the one wire. So the
"composer writes that indicator in a way the helper misses" hypothesis is refuted, and "Replace on a
path indicator fed by a class wire is not persisted" is refuted in a clean state, both orders.

### What the instrumented helper showed

The helper discarded the Replace's own `error out` and counted names FOUND as `terminals retyped`.
Wiring the code out per terminal and re-reading the panel after the loop was the first change, and
the first run with it, on a `vi`-only re-run whose VI was orphaned (below), answered
`replace error codes [0, 1055]` — **the second Replace got an invalid reference, and the old
helper would have called it retyped** — with the read-back of the panel EMPTY: the panel reference
itself was dead by then.

**The cause is in the helper's dataflow.** `LVClass.Open` took its `error in` from the `Controls[]`
read BEFORE the Replace loop, and nothing downstream of it — `AddItemFromMemory`, `SetWireRule`,
`Save.Instrument`, the class `Save` — depended on the loop at all. The order the helper's own
description insists on ("Replace, then AddItemFromMemory, then …") was prose; LabVIEW was free to run
the membership step between two Replaces, which invalidates the VI's panel references, or to save
the VI before the last Replace. Measured on the same orphaned VI, one variable:

| helper | panel read back after the loop | Replace codes |
|---|---|---|
| unsequenced (as shipped) | **empty, 2 of 2** | `[0, 1055]`, `[0, 0]` |
| class chain sequenced after the loop | **complete, 2 of 2** | `[0, 0]`, `[0, 0]` |

That explains every observation of the report without a state nobody could name: two Replaces
counted, every stage clean, the file holding the state of whichever branch LabVIEW scheduled first —
and `v2` succeeding the next time round. **The clean-state runs above passing is consistent with it,
not evidence against it**: a race is decided by scheduling, and the original first-run state was not
reproduced, so this is the mechanism measured on the orphan state and read off the diagram, not a
replay of the original run.

**The fix, `scripts/lvai_add_class_method.xml`**: the error cluster and the VI reference travel
through the Replace loop on shift registers, `LVClass.Open` takes its `error in` from the far end of
the read-back loop, so the whole class chain waits for every Replace and the read-back; each Replace
reads `Front Panel → Controls[]` afresh from the VI reference; `terminals retyped` counts Replace
calls that answered 0, `replace error codes` reports each one (`-1` = not on the panel), and
`classes after replace` / `names after replace` read the panel back (`LabVIEWClassControl` for a
retyped terminal). The tool turns those into a `retype` step and stops at `member`, naming the code
or the in-memory no-op, before the verify ever runs. `ClassMethodRetypeSequenceTests` asserts the
dataflow on the shipped helper — every save downstream of the Replace loop, the Replace error wired,
`Controls[]` read inside the loop — and **fails 4 of its 4 helper assertions against the old file**.

### The `vi`-only re-run: Error 1004, and a class left without its member

Reproduced on a fresh class: `{"vi": "…\Scaled Value.vi"}` with no `aixml`, over a healthy member,
answered `failedStage: add member error`, `1004` — and LEFT THE CLASS FILE WITHOUT THE ENTRY, the VI
`eBad`; a project close did not write it back. The re-run path drops the class's entry so that the
run takes the first-run path, which is right for an `aixml` method — the convert writes the VI
afresh, naming no owner. A `vi` keeps its `LIBN` block naming the class, so LabVIEW loads it as a
member again, and AddItemFromMemory refuses to add a member it already has against a class file that
no longer lists it. "LabVIEW still held the member in memory" was the reading at the time; the file
is what holds it.

**Fixed**: a method passed as an existing `vi` whose `LIBN` (read with pylabview) names this class
keeps its entry and takes the tolerated already-a-member path (`keepExistingMembers`). Measured on two
classes: `ok`, both terminals `udClassDDO`, **`privateDataBytes` unchanged (6278, 6299), every
member `execState 1`, the accessor files not rewritten** — so not the 2026-09-14 destruction, whose
shape was a freshly converted file with no owner under an entry the class still listed. An ORPHAN — the
VI names the class, the class file does not list it — cannot be repaired by AddItemFromMemory
(measured twice: 1004 tolerated, every save 0, still no entry, still `eBad`), so it is refused up
front, `memberOrphaned`, naming the remedy: call again with the `aixml`, which repaired it on the
first try. And the verify now also requires the class file to list the VI (`listedInClassFile`):
the orphan runs had answered `ok: true` with both terminals class-typed on disk.

### Smaller, same day

- **A composer refusal was waved through as class-wire strictness.** `Sensor.lvclass lists no member
  'Read Value.vi'` contains `.lvclass`, which is all `IsClassTypeComplaint` looks for; the convert
  then refused the same document again. `errorKind: composerRefused` is excluded now — the composer
  does not type-check wiring, it refuses what it cannot build.
- **An empty array read as one blank element**: LabVIEW's flattened XML writes a template element
  into an empty array, and `Names()` returned `[""]`. It honours `Dimsize` now.
- **Each method's `sourceOnly`** is reported from the saved file (no `VICD`, `TM80`, `DFDS`,
  `CCST`). Measured source-only on both backends; reported, not gated.
- **`scripts/lvlu_add_test_method.xml` has the same unsequenced shape** — `LVClass.Open` off the
  pre-loop `Controls[]` error, the Replace error unwired. Not changed here.

### Accepted, 2026-10-12, through the built server over raw stdio

| | answer |
|---|---|
| the ORIGINAL `Scaled Value.xml` on a copy of the Pylab `Sensor` class, `pylabview` | `ok: true`, `verifiedOnDisk`, `listedInClassFile`, `replaceErrorCodes [0,0]`, both read back `LabVIEWClassControl`, `sourceOnly` |
| `lvai_exec_state` on it, project closed | `1` |
| a composed caller, `Write Value 3` → `Write Gain 2.5` → `Scaled Value` | **`7.5`**, `error out` clean |
| `{"vi"}`-only re-run on the same class | `keepExistingMembers`, `ok`, `privateDataBytes` 6299 → 6299, all 7 members `execState 1` |
| the helper built by NI's converter, a method on a `grpc` class | `ok`, `replaceErrorCodes [0,0]`, read back both, `sourceOnly` |

## 4s. NI's accessor wizard saved every accessor WITH compiled code — 2026-10-12

All six accessors of the BackendCompare class carried `VICD`, `TM80`, `DFDS` and `CCST`, on both
backends — the user's standing rule is that every VI this server writes is source-only. Three
routes were candidates: `pylv-strip-compiled.py` after the wizard (a pylabview rebuild of six class
members, with the project closed first), a `{LV.VI}` "separate compiled code" property (not in the
VI Server catalogue at all), and LabVIEW's own project setting. **Measured as a clean A/B in one
LabVIEW**: the same class built twice through `lvai_create_class` + `lvai_create_accessors`, one
variable — the project's `NI.LV.All.SourceOnly`, "Separate compiled code from new project items":

| project flag | the six accessors | `execState` |
|---|---|---|
| `false` | `VICD`, `TM80`, `DFDS`, `CCST` in every one | 1 |
| `true` | **none** | 1 |

`LvClass.Project` — the writer behind every project `lvai_create_class` and `lvai_create_interface`
create — wrote `false`. It writes `true` now, so the wizard's own files are what ships, with no edit
and no extra save. For a project that already exists without it, `lvai_create_accessors` sets it
first, as a FILE edit: the project is saved and closed if it is the active one, otherwise saved and
closed BY PATH (`lvai_close_project`, over ActiveX — a project loaded but not active is out of reach
of the ordinary close, and LabVIEW's next save would undo the edit). Reported as `projectSourceOnly`
(`before`, `action`, `after`), because it changes a setting the user owns for every new item in that
project. Then each accessor's file is read: `sourceOnly` per VI with its `compiledBlocks`,
`accessorsSourceOnly` overall, and compiled code after the call set the project up is `ok: false`.
Without `projectPath` nothing can be set and `sourceOnlyNote` says so.

**`lvai_create_class` writes no VI** into the class folder — the private data lives inside the
`.lvclass`, which carries `NI.LV.All.SourceOnly` `true` itself (it did before, and it did not help
the accessors: the PROJECT's flag decides). **`lvai_add_class_method`'s methods were already
source-only on both backends** (§4r).

Accepted the same day through the built server: a fresh class on `pylabview` and one on `grpc` —
`projectSourceOnly: alreadyTrue`, six of six accessors `sourceOnly`, `execState 1`, and a composed
round trip (`Write Value 3`, `Write Gain 2.5`, read back) answering `3` and `2.5`; an existing
project at `false` and OPEN — `closedActiveProject`, `flippedFalseToTrue`, four of four source-only,
the flag still `true` after LabVIEW's own save on close; an existing project WITHOUT the property
and not loaded, on `grpc` — `closedByPath`, `inserted`, four of four source-only.

### Constants at any depth, and a label two constants carry - 2026-10-11, measured 2026-10-17

**Measured 2026-10-17 on BOTH backends** (the helper composed by our composer on `pylabview`,
generated by NI's converter on `grpc`), on one probe VI: a `path` constant at the top level, one
inside a Case frame inside a While Loop, and two sharing the label `dup`. Both arms answered
`constantsSeen: 5` - so `Class Name` = `Constant` DOES match every constant kind, path and bool
alike, and point 1 below is settled - `constantMatches` 1, 1, 2, `constantsSwapped: 2`,
`errorKind: constantLabelAmbiguous`; NI's export of the result reads `ref{UDClassInst}` for the
top-level and the nested seed and `path` for both `dup` constants.

The node half was fixed above; the CONSTANT half kept the old blind spot. `constantsJson` was
matched against `{LV.Diagram}` `All Objects[]` of the top-level diagram, which does not descend
either, so a `path` seed constant inside a Case frame inside a While Loop was invisible - the
shape a generated method test takes as soon as a case needs its own seed. The helper now:

1. collects the constants with a SECOND `Traverse for GObjects.vi` call, `Class Name` taken from
   the one labelled constant `Constant Class Name` (value `Constant`). **Whether the traversal
   answers that name for a path or class constant is not measured**: `All Objects[]` reports a
   string constant as `StringConstant` and a class constant as `LabVIEWClassConstant`, so it holds
   only if the traversal matches descendant classes. The helper reports `constants seen`, and the
   answer's `constantsSeen: 0` with labels requested is the tell - a one-line change to that
   constant is the remedy;
2. counts, per requested label, how many collected constants carry it (an inner loop over the
   labels collected ONCE before any Replace - the "do not nest" rule in the helper's description is
   about re-reading `SubVIs[]` per swap, which this does not do);
3. replaces a label only when the count is exactly 1, inside the True frame of a Case selected by
   `count = 1`. A label with none or several is skipped and the error chain passes through.

The answer carries `constantMatches` (every label with its count), `constantsAmbiguous`
(`[{label, matches}]` for a count above 1), `constantsNotOnDiagram`, `constantsSeen`, and
`constantsSwapped` counted from the matches rather than echoed from the request. **A label several
constants carry is REFUSED, the user's decision of 2026-10-11 (option A)**: matching is by label, so
two constants with one label cannot say which one is meant, and guessing would put a class into the
wrong wire with no error. `ok` is false (`errorKind: constantLabelAmbiguous`, or
`constantLabelNotOnDiagram` for a label nothing carries) while every label that matched once is
still replaced and the VI saved. The swap's cached helper VI is rebuilt when its AIXML is newer
(`HelperCache`), because this site used to key on existence alone and would otherwise keep running
a helper with neither new output.

### Clearing broken wires after a swap, a bind or a method add - 2026-10-11, swap measured 2026-10-17

**THE CLEANUP WAITS WHILE THE VI STILL CALLS A PLACEHOLDER SOCKET - fixed 2026-10-17.** Found by the
AFDemo build on pylabview: `lvai_add_class_method`, default `removeBadWires`, over a method calling
`LVMCP Stub 7ff4fe0e81.vi` answered `badWireCleanupLostConnection` with `Heater in @ SubVI` and
`Heater out @ TopLevelDiagram` unwired and the method eBad. A socket's class terminals are `path`
stand-ins, so the class wires into it READ as broken until `lvai_swap_subvis` puts the real member
there, and Remove Bad Wires cut exactly those. `BadWireCleanup` now reads the VI's bytes for our
socket names (`LVMCP Stub …`, `LVMCP Mth…`, `LVMCP Cls…`) first and, finding one, answers
`skipped: true` with `pendingSockets` and removes nothing; the swap's own cleanup runs once the
socket is gone. Re-measured the same day: the same method added with the default answered `ok`,
`pendingSockets: ["LVMCP Stub 7ff4fe0e81.vi"]`; the swap onto `Write Setpoint.vi` answered
`socketsLeft: 0`, its cleanup `brokenWires: 0`; `execState 1`.

**Measured 2026-10-17 through `lvai_swap_subvis` on BOTH backends.** The cleanup helper was built by
NI's converter on every route in the fork it came from; on merging it is COMPOSED and run over
ActiveX on `pylabview`, like `DiagramCleanup`'s. Probe: a `path` constant `seed` wired to a `path`
indicator `where`, beside an untouched `int32` pair, `seed` swapped to a class constant. Both arms
answered `brokenWires: 1` (`seed @ LabVIEWClassConstant -> where @ TopLevelDiagram`),
`inputsLeftUnwired: ["where @ TopLevelDiagram"]`, `ok: false` with
`errorKind: badWireCleanupLostConnection`, `saved: true`, `execStateAfter: 1`, and the untouched
pair still wired. The control arm - a swap over a diagram with no broken wire - answered
`brokenWires: 0`, `saved: false`, `ok: true`. `lvai_bind_typedef_constants` and
`lvai_add_class_method` share the step and were not run through it.

The user's rule: **a VI at state 0 with a broken-wire text gets Remove Bad Wires before any
rebuild.** Every `Replace` these tools make re-types the wires it can; one it cannot is left
broken, the VI reads `execState 0`, and the answer was green. A regeneration to fix it throws away
the swaps, the binds and the icon. `lvai_af_remove_hook` and `lvai_graft_diagram` already ran
`BD.Remove Bad Wires` inside their own helpers; the three Replace-based tools now end with it as one
shared step, `Tools/BadWireCleanup.cs` driving `scripts/lvbd_remove_bad_wires.xml`, behind the
parameter `removeBadWires` (default true, the user's decision).

The helper opens the VI in the IDE's instance (`Project:Active Project` -> `Application` ->
`Open VI Reference`) and:

1. traverses every `Wire` (as `lvbd_broken_wires.xml` does) and keeps the broken ones. **None: the
   VI is neither changed nor saved.**
2. records each broken wire's END TERMINALS - `Name`, owner `Class Name`, `Is Source?` - then runs
   `BD.Remove Bad Wires` and `Save.Instrument`.
3. reads `Connected Wire` back on every recorded SINK of a broken wire that had at least one
   SOURCE, each read on its own error path. Not A Refnum afterwards is a **lost connection**; a
   read that errors goes to `Inputs Unchecked` instead, because a failed read is no evidence.

| answer field (`badWireCleanup`) | meaning |
|---|---|
| `brokenWires`, `brokenWiresRemoved` | how many, and each as `src @ owner -> sink @ owner, sink @ owner`; `(no source)` marks a loose fragment |
| `inputsLeftUnwired` | sinks that had a wire from a source and none afterwards - **non-empty fails the calling tool's `ok`**, `errorKind: badWireCleanupLostConnection` |
| `inputsUnchecked` | sinks whose read errored |
| `saved`, `execStateAfter` | the save, and `lvai_exec_state` read after a removal (not read when nothing was removed) |
| `errorKind: noActiveProject` | Error 1055 - nothing removed; a warning on the calling tool, never a verdict |

Where it runs: in `lvai_swap_subvis` after a SAVED swap and before the verify export, so
`callTargets` describe the diagram as left; in `lvai_bind_typedef_constants` after the binds and
before the verifying sweep; in `lvai_add_class_method` per method after the on-disk verify, in the
phase-two window where the project is still open and active (`methodsWithLostConnections` names the
methods). **Unmeasured on a class member**: `Save.Instrument` alone does not commit a `Replace` there
(section 1d), and whether it commits a Remove Bad Wires is not established - read the member cold
with `lvai_exec_state` after a run that removed something. Also unmeasured: that a terminal
reference recorded before `BD.Remove Bad Wires` still answers `Connected Wire` after it - if it does
not, the sinks land in `inputsUnchecked`, which gates nothing.

## 4t. A method on its own fields needs no accessors - In Place Element, 2026-11-22

**Symptom** (a user report): "create a .lvclass named Tree with field Fruits of U64 and a member VI
that increments Fruits using an In Place Element Structure" took minutes, filled the caller's
context, and produced public Read/Write accessors nobody asked for. Two causes, both in what we
wrote, not in a tool:

1. `labview-class-generator` ran its accessor phase unconditionally and, for a method reading its
   own fields, preferred the SOCKET route - which clones an accessor's pane and therefore needs one.
2. Its test hand-off is unconditional, and `lvai_generate_method_test` observes a field only through
   `Write <field>.vi` / `Read <field>.vi` (`accessorMissing` otherwise), so the tests needed them too.

**Measurement** (`C:\temp\TreeIPE`, pylabview backend, LabVIEW 2026 32-bit): `lvai_create_class`
`fields=uint64.Fruits` (9.5 s); one AIXML with `Tree in`/`Tree out` typed `cluster{uint64.Fruits}`
on 4815 (11/3), an In Place Element Structure with the `Unbundle / Bundle Elements` pair around
`Increment`; `lvai_check_aixml` clean; ONE `lvai_add_class_method` with both terminals as class and
dispatch terminals: `ok`, 20.5 s, `terminalsRetyped 2`, `classTypedTerminals 2`, `pathStandInsLeft
0`, member listed. `lvai_exec_state`: 1. The reader's export shows both terminals
`ref{UDClassInst}` `connection="dynamic"` and the class wire going straight into the border node -
the cluster stand-in's `Replace` rebinds the In Place pair to the private data, as it was measured to
do for `Unbundle By Name` (`docs/lvclass-interfaces.md`). The class has no accessor at all.

**Not measured**: the incremented value at run time. `lvai_run_vi_and_read_values` reads a class
indicator as `E_INVALIDARG` over ActiveX, and a Caraya method test cannot observe the field without
accessors - which is exactly the gap a class without accessors leaves for its tests.

**Consequence**: the agent creates accessors only when asked, authors such a method itself through
the direct route, and hands off to tests saying which fields have no accessors.

### 4t.1 The run-time value, measured (2026-11-22, `C:\temp\IPE-Tests`, pylabview backend)

The gap §4t left open is closed. Plain VIs, generated in one `lvai_generate_vis` call (9.6 s, all
`execState 1`) and run with `lvai_run_vi_and_read_values`:

| VI | In Place border node | runs |
|---|---|---|
| `IPE Increment Field` | `Unbundle / Bundle Elements`, one field | 0 -> 1, 41 -> 42, Name kept |
| `IPE Two Fields` | one pair, `Count` and `Weight` | Increment + Multiply in one pass; int32 max wraps to min; Label kept |
| `IPE Array Element` | `Array Index / Replace Elements` | index 0 and 2 change; index 5 and -1 leave the array unchanged, no error |
| `IPE In Loop` | the pair inside a For Loop on a shift register | N = 0, 1, 5, 1000 give start + N |

Class `Orchard` (`uint64.Fruits,double.Weight,string.Name`), five methods authored against the
private data cluster and added in ONE `lvai_add_class_method` call (15.8 s): `Increment Fruits`,
`Harvest` (two fields, two pane inputs), `Append Name` (string), `Increment Fruits N Times` (the
class wire on a shift register, the IPE inside the loop), `Get Fruits` (`Unbundle By Name`, a
returned value). R/W accessors were added for the TESTS only, since a test outside the class
cannot reach a field otherwise. Three Caraya suites by `lvai_generate_method_test`, all on the
direct route: 9 assertions on the changed and the untouched fields all pass (41 -> 42 with Weight
and Name kept, 10 + 5, N = 0 keeps 7, 4 + 3 and 1.5 x 2, "Apple" + " tree", Get Fruits 9), and a
negative-control suite with two deliberately wrong expectations fails 2 of 2.

Two findings on the way, neither in the In Place Element itself:

- **`lvai_run_vi_and_read_values` on pylabview loses large `uint64`/`int64` inputs.**
  `ComValues.Integer` sends anything past int32 as `VT_R8`, which is exact only to 2^53: inputs
  9223372036854775806, ...807 and ...808 all reached the VI as 2^63, and 18446744073709551614 and
  ...615 dropped the WHOLE cluster input silently (the VI ran on its defaults, `ok: true`).
  FIXED the same day (`ComValues.IntegerVariant`): an integer past int32 crosses as `VT_I8`
  (long), past long as `VT_UI8` (ulong), and an array of `int64`/`uint32` as `long[]`/`long[,]`,
  of `uint64` as `ulong[]`/`ulong[,]` - a 1D or 2D integer array was `int[]`, which threw an
  overflow past int32. Measured over COM against the same VI first: `VT_I8` and `VT_UI8`
  arrive exactly (18446744073709551614 + 1 = 18446744073709551615, u64 max + 1 wraps to 0), only
  `VT_R8` rounded. `ComValuesTests` pins the conversion.
  Reproduced through the tool afterwards (`C:	emp\Demo-Anpassungen\BigNumbers`, a VI adding one
  to a U64, an I64, a U64 array and a U64 record field): 18446744073709551614 came back as
  ...615 in every shape, the array `[..614, ..615]` as `[..615, 0]` - the typed `ulong[]` is
  accepted by LabVIEW - and I64 min + 1 exactly.
- **`lvai_add_class_method` answered 102 130 characters for five methods** (about 13 k per method):
  it returned every step's full answer on success too - a large share of the context a class
  request cost. FIXED the same day (`ClassMethodTools.CompactMethods`): a successful method now
  carries its decision fields (`terminalsRetyped`, `dynamicDispatchTerminals`, `verifiedOnDisk`,
  `classTypedTerminals`, `pathStandInsLeft`, `listedInClassFile`, `sourceOnly`, a short
  `badWireCleanup`) and `stepsRun`, the step names; a failed method, or one whose cleanup lost a
  connection, keeps every step. `verbose: true` returns everything, as before.
  `ClassMethodCompactAnswerTests` pins it.

## 4u. Two faults a real build found in `lvai_add_class_method` - 2026-11-27

Both showed while an agent built the Actor Framework interface example
(`labview-actor-framework.md` section 20) and both are fixed.

### A class terminal authored as a CLUSTER stand-in failed verify

`Parent Actor.lvclass:Store Value.vi` reads and writes its own fields, so its class terminals were
authored as the private data cluster, `cluster{double.Last Value,path.Report File}`
(`lvclass-interfaces.md` 3.0.2). The tool answered `ok: false, failedAtStep: verify` for a correct
member: both terminals class-typed on disk, the VI listed. Bad-wire clean-up, layout and icon were
skipped.

Cause: the count of `stdPath` objects expected to REMAIN included the path elements of every
cluster control - the class terminals' stand-ins too. The retype replaces a class terminal whole,
so 2 were expected and 0 were left. `ExpectedPathObjects` now leaves the class terminals out.
Reproduced after the fix with the same AIXML as a new member of a copy of the class: `ok: true`,
`pathStandInsLeft 0`, every step run.

### A refused re-run had already dropped the member

A re-run over `Parent Actor.lvclass:RX Value.vi` (an interface override) dropped the class entry
in the project-closed window and THEN validated the AIXML. The validation refused it, and the
class stood without its override - every member broken - until the next call.

Two causes, two changes:

- **The pane check and the validation now run before anything changes** - before the loaded-callers
  check, the project close and the drop. A method refused there keeps its entry and its file
  (`classEntry: left as it was`), and when every method is refused no project is closed at all.
- **The refusal itself was wrong.** On pylabview the validation composes into a scratch folder, and
  a `Call` to a member of the method's own class resolved to nothing: "no Parent Actor.lvclass in
  the installation or near the caller". The class's folder and the project's folder are now given
  to the composer as search folders for that step. The agent had gone round it with
  `validateFirst: false`; the same re-run with validation ON now answers `ok: true` with
  `preValidate` among its steps, and the application still returned 42.5 afterwards.

Not changed: a re-run over a member that a LOADED VI calls is still refused
(`memberHasLoadedCallers`), which is why the first fault was reproduced on a copy.

## 6. The file route of `lvai_swap_subvis` (2026-12-24)

`lvai_swap_subvis` writes the FILE by default: no LabVIEW, no project. `scripts/aixml-pylabview/heap_swap.py`
composes the new nodes in a scratch VI beside the edited one and puts them in the place of the old ones, terminal by
terminal, so that every wire, comment and list still names them. LabVIEW re-types the wires on load; a tunnel that
hands on what it gets and a shift register hold one type each and get the new one in the file.

**Measured against LabVIEW's own Replace**: nine VIs (`Fixtures/class-routes/base` and `labview`) wire the same and
gave the same values; 856 shipping examples whose calls were swapped for themselves, none newly broken.
Repeated with the final code over 856 examples, a DQMH and a class application (972 VIs, 622 written, 1930 nodes):
none newly broken in LabVIEW. A library's PRIVATE member as target is written and answers `notExecutableAfterSwap`
(the VI is broken, as LabVIEW has it); a polymorphic VI is `paneDiffers`; a 20.0 VI stays 20.0.

**What differs from LabVIEW's route:** every node a socket names is swapped, not one per call; `uid` in an entry
means one node; the save version is kept; nothing is laid out, because nothing moved.

**What goes to LabVIEW** (`fileRouteSkipped`; `route: "file"` refuses):

| reason | when |
|---|---|
| `typePropagates` | the new type would have to pass something else: an auto-indexing tunnel, a primitive, an indicator, a call that stays; a queue that hands a typedef on; a dispatch output that would carry the child class on |
| `paneDiffers` | the target has another connector pane |
| `viInMemory` | LabVIEW holds the VI |
| `viDoesNotLoad` | the VI was broken before |

**Name the swaps and constants of one VI in ONE call**: a class constant that arrives without the calls it feeds
fits nowhere.

**The type list moved under the property nodes.** A property or invoke node names its class by an index into the
file's type list (`oMId`, hex text). Types put in before that index moved the list and not the number, and LabVIEW
said "Property Node: Invalid property". `heap_edit.TypeAppender` moves it since this route; `pylv-bind-typedef.py`
had the same fault from the start: `lvai_bind_pane_typedef` on a VI with a property node answered `ok` and left it
eBad. It holds the type itself now and writes its index at the end.
