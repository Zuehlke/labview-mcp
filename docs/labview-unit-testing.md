# Unit testing LabVIEW code that this server generated

Measured 2026-08-27 on LabVIEW 2026 (32-bit), Caraya 1.4.4.148, in `C:\temp\UnitTest\`. Everything
below was run end to end; where a route failed, the failure is recorded rather than the workaround
alone.

## 0. THE RULE: the test calls its subject as a STATIC SUBVI

**Always. Including class code. The VI Server variant is the fallback and needs a reason.**

| | route | section |
|---|---|---|
| **default** | the subject dropped on the test diagram as an ordinary subVI | §3a for plain VIs, **§3d for class accessors** |
| fallback | `Open VI Reference` → `Ctrl Val.Set` → `Run VI` → `Ctrl Val.Get` | §3b, §3c |

This is not a style preference. The VI Server version was built first for a class hierarchy on
2026-08-29 and the correction was explicit — *"Du musst die statischen VIs einsetzen bei den
tests!"*. What it costs:

- the diagram stops being LabVIEW code a developer can read — a path string and three Invoke Nodes
  per case instead of one icon;
- the assertion compares a **formatted string** rather than the field's real type, so the expected
  value has to be spelled the way OpenG happens to render it (`30` → `30.000000`);
- a renamed field or a moved folder breaks the test at **run time**, not at edit time — the static
  version simply refuses to compile, which is the whole point of a static link.

**Class code does not exempt you.** It looks like it does: AIXML refuses a class-typed terminal, so
no generated `Call` can name an accessor and `lvai_placeholder_subvi` answers `stubRefused`. The way
through is LabVIEW's own `{LV.SubVI}` `Replace`, which **re-types the wires** where a pylabview link
retarget cannot — §3d, measured over twelve properties of a three-class hierarchy with
`failures="0"` and a negative control.

Use the fallback only where the subject genuinely cannot be linked statically, and say in the report
which route you took and why the static one was not available.

## 0a. What a cold end-to-end run cost, measured 2026-08-29

The whole route — three classes, 24 accessors, five test VIs, 18 assertions — run against a freshly
started LabVIEW with `lvai_generate_class_test`. It works, and **two LabVIEW restarts were needed**,
both for reasons worth recognising rather than working around blindly.

| what | symptom | what it actually was |
|---|---|---|
| **`Error 1562`** at `AddVIToClass.vi`, first accessor slice | `membersAfter: 0`, nothing written, `classIndex` correct | *"The specified project or library is locked"* — the class LabVIEW holds after `lvai_create_class` is locked for editing. **A project close and re-open does NOT clear it**; only a restart did. The `.lvclass` on disk is not read-only and carries no lock property, so the file tells you nothing |

**`Error 1562` REPRODUCED IN A SECOND CONTEXT, 2026-09-01**, which promotes the row above from one
observation to two and narrows what it blames. Building an LUnit test case, `{LV.LVClassLibrary}`
`AddItemFromMemory` — a different method, on a class made minutes earlier by `lvai_create_class` —
answered 1562 with every earlier stage of the same helper reporting `0`. `Stop-Process LabVIEW` plus
`lvai_ensure_labview` plus reopening the project made the **identical call return all zeros**, and
adding a *second* member later in that same session also returned all zeros. So the lock is created
by **class creation**, not by adding members, and it survives everything short of a restart. The
working rule is therefore: **do not create a class and add member VIs to it in one LabVIEW session.**
Per `CLAUDE.md`, "only a restart fixes it" is a symptom rather than a diagnosis — the analogous fault
in `lvai_create_class` was a leaked refnum — so the leak is worth finding. It is not found yet.
Details in `docs/labview-lunit-testing.md` §5.
| **`Error 1051`** at the socket's `Save:Instrument` | validation passes, generation does not | the socket name is **poisoned by its own earlier failed validation** and stays so until LabVIEW restarts. A retry after fixing the authoring bug therefore still fails, on the same names, for a different reason |

Three authoring facts came out of the same run, each of which validated for one type and not another —
which is what makes them expensive to find:

- **`outputs` is required on a `Control` and a `Constant`**, even when nothing consumes the net.
  Omitting it answers `Error -2628 ... missing required attribute 'outputs'` with a line and column,
  which reads like malformed XML and is a missing attribute.
- **`type="double" value=""` is refused**; `type="string" value=""` is fine. The message is
  `Error 53 - Unrecognized or unsupported attribute set in Constant with UID 11`, naming the object
  and not the attribute. In one batch the three string-typed sockets generated and the two
  double-typed ones did not.
- **`type="bool" value="TRUE"` is accepted and silently becomes `false`** — the format wants lower
  case. Nothing reports it: validation passes, the run is green, and only LabVIEW's own export shows
  it. The round trip it produced wrote FALSE onto a default-FALSE object and **passed while testing
  nothing**. Found by the negative control, not by the run.

And one about the accessor budget: **one slice of two fields took 25 s on this station**, so a
`budgetSeconds` of 45 lets a second slice START at 25 s and finish past 50 — beyond the client's
patience, losing the answer to a call that had done the work. The budget is checked BETWEEN slices,
so it bounds how many are started, not how long one takes; set it below one slice's cost when the
class is large.

## 0b. Listing the suite in the project — two ways it went missing in silence

Measured 2026-08-29 on a five-suite run over a three-class hierarchy: every VI generated, every
assertion green, and the user's Project Explorer showed **one** test. The other five had to be
listed by hand. `lvai_generate_class_test` had answered `ok: true` each time.

Two independent defects, both now fixed in `ListInProjectAsync`, and both worth recognising because
the same shape can occur wherever a `.lvproj` is edited around a LabVIEW close:

| defect | what happened | fix |
|---|---|---|
| **written, then swept out again** | `alsoListInProject` named the suite runner before the runner had been generated. The entry was written, counted in `added`, and then removed by `StripHelperItems`' dangling pass — which deletes any self-closing item whose URL resolves to no file. Both halves are individually correct; together they lose a VI without a word | the tidy pass now runs **after** the add rather than before it, a path with no file on disk is **refused by name** and reported in `notOnDisk`, and the answer is **verified by re-reading the `.lvproj`** instead of trusting `added` |
| **clobbered by the next call's close** | each call closes the project first, and LabVIEW's close SAVES its own copy over the file, dropping VI items it never had in memory — so call *n+1* deleted call *n*'s entry. `AddClassToProject` has re-asserted class entries for exactly this reason since 2026-08-28; the test route never did | the VI items are read **before** the close and re-asserted after it, reported as `restored` |

The general rule this leaves: **`added` is what was written, not what survived.** Any step that edits
a `.lvproj` and then runs a tidy pass has to read the file back before it may claim success — the
count is computed too early to be evidence. `ok` on the `projectEntry` step now means *verified from
the file*, and `notOnDisk` / `notListed` name what did not make it.

### A third defect, found by the fix on its first live run

The cold rebuild that exercised the two fixes above turned up a third, and it is the reason
`notOnDisk` earns its place: the path it named was
`C:\Windows\system32\["C:\temp\NetzteilACDC\Run NetzteilACDC Tests.vi"]`.

`alsoListInProject` is a **newline-separated list of absolute paths**. The caller had sent it as a
**JSON array**, which arrives as one ordinary string — and nothing checked. `Path.GetFullPath`
treated the array literal as a *relative* path and resolved it against the **server's** working
directory, which on this station is `C:\Windows\system32`. The nonsense path was then written into
the user's `.lvproj` and swept out again by the tidy pass.

**A relative path is the same trap without the JSON**, and so is a quoted one — a leading `"` is an
ordinary path character, so `"C:\temp\x.vi"` is relative. There is no directory the tool could
sensibly resolve any of them against, so all three are now **refused by name before anything is
generated**, the way `pylv_apply` refuses a malformed operation before the extract: nothing has been
built yet, so a bad argument costs a message instead of a half-finished suite. `testViPath` gets the
same check, having had the identical flaw.

The lesson that generalises past this tool: **a path parameter that reaches `Path.GetFullPath`
without a rooted-ness check will silently accept anything at all**, because `GetFullPath` never
fails on a syntactically legal relative path — it invents an answer from the process's working
directory, and that directory belongs to the server rather than to the caller.

### A fourth: the listing step closed the build's own project (`leaveProjectOpen`)

The listing is a file edit, so it closes the active project first. On pylabview the generators
open nothing, and since 2026-10-12 they close the active project only when it IS the one named in
`projectPath` (`KeepActiveProjectReason`). In a parallel build that is precisely the wrong one: the
build's own project, opened by the orchestrator and needed by the other agents. Measured 2026-11-05
(ATM DQMH cold build 5, `docs/cold-build-atm-dqmh-cold-5.md`): the Caraya agent kept the
orchestrator's project open only by passing a scratch `.lvproj` that LabVIEW had never opened.

`leaveProjectOpen: true` on `lvai_generate_test`, `lvai_generate_class_test`,
`lvai_generate_method_test` and `lvai_generate_caraya_test_runner` closes no project and lists
nothing: every `projectEntry` comes back `deferred` with the VIs and the `lvai_add_vis_to_project`
call to make once the build is done, and the closing message says so instead of "THE PROJECT IS
LEFT CLOSED". (On grpc, removed 2026-12-21, the direct route opened the subject through its
project and left it loaded, and the placeholder route was refused before anything was written.)
Tests: `LeaveProjectOpenTests`.

## 1. The blocker: a generated test cannot call its subject statically *by AIXML alone*

A unit test calls the VI under test. AIXML cannot express that call. Measured with one throwaway
`ValidateAIXML` carrying three spellings of the same target:

```
Unsupported SubVI: Celsius To Fahrenheit.vi
Unsupported SubVI: C:\temp\UnitTest\Celsius To Fahrenheit.vi
Unsupported SubVI: ..\Celsius To Fahrenheit.vi
```

`Error 53 … Manager call not supported`. Bare name, absolute path and relative path are refused
alike — consistent with `docs/aixml-gap-census.md` §57, and worth re-measuring here because it is
the single fact that decides how a generated test has to be built.

**So the generator route cannot produce a conventional Caraya test**, in which the test VI drops
the subject on the diagram as a subVI. Two things follow, and they are independent:

- the **test** needs another way to invoke its subject (§3);
- the **suite** does not, because Caraya's runner takes a path (§4).

## 2. Caraya is installed but invisible to `lvai_palette_index`

`vi.lib\addons\_JKI Toolkits\Caraya` and `…\VI Tester` are both present. Querying the index for
`Caraya` returns **no match**, and querying for `Assert` returns only NI's 16 `typeassert.mnu`
malleables.

The reason is where the palette files live: Caraya's `.mnu` files are in
`vi.lib\addons\_JKI Toolkits\dynamic_palette\`, while the index scans `LabVIEW 2026\menus` plus
`%ProgramFiles%\NI\LVAddons`. Neither covers the dynamic palette.

**A miss in the index is therefore not proof that a Call is illegal.** Every Caraya target below
validated and ran. The reliable spelling came from exporting NI's own example
(`Caraya\examples\tests\Test Addition.vi`) and copying its `target=` verbatim — the technique the
palette index's own answer recommends, and here the only one that works:

| what | target |
|---|---|
| define the test | `Caraya.lvlib\3ATest.lvclass\3ADefine Test.vi` |
| assert | `Caraya.lvlib\3AAssert.lvclass\3AAssert Equal Value_Variant.vi` |
| run tests by path | `Caraya.lvlib\3ARun Tests.vi`, `instance="Caraya.lvlib\3ARun Test (Scalar Path).vi"`, `adapt="true"` |

Note the nested `lvlib` + `lvclass` qualifier. `lvai_vi_terminals` prints the polymorphic wrapper's
target with a **literal colon** (`Caraya.lvlib:Run Tests.vi`) while escaping the instance; the
escaped form `Caraya.lvlib\3ARun Tests.vi` is what was validated and used.

## 3. Two ways for the test to reach its subject, and the static one is better

Both were built and both run. §3a is what a LabVIEW developer expects to see; §3b is what a
generator can produce unaided.

|  | static subVI call (§3a) | VI Server (§3b) |
|---|---|---|
| diagram per test case | **1 node** | 3 nodes plus two wires |
| readable as LabVIEW code | yes | no — a sprawl of `Ctrl Val.Set` / `Run VI` / `Ctrl Val.Get` |
| AIXML alone | **no** — needs a pylabview retarget | yes |
| subject's connector pane | **must match the placeholder's, forever** | irrelevant |
| regenerating the subject | breaks the test unless the pane is reproduced | free |

**Prefer the static call.** The VI Server version was written first and the diagram is the argument
against it: three Invoke Nodes and a threaded error wire per case, spread across the screen, where
the static version is one icon with a constant on the left and an assertion on the right.

## 3. One call: `lvai_generate_test`

The whole of §3a in one tool. Hand it the subject and a list of cases:

```json
[{"label":"boiling point","inputs":{"celsius":"100"},"expect":{"fahrenheit":"212"}}]
```

and it runs `lvai_placeholder_subvi`, authors the AIXML, generates, and retargets the call onto the
subject. Each sub-answer comes back whole under `steps`, so a failure reads the same as calling the
three by hand. `inputs` and `expect` are keyed by the subject's **own terminal names**, and each
value is written verbatim into a constant of that terminal's type.

**SINCE 2026-09-25 IT CALLS THE SUBJECT DIRECTLY WHEN IT CAN, and the placeholder route below is
the fallback.** A project VI that is open in LabVIEW is a legal `Call` target
(`docs/aixml-call-loaded-vi.md`), so the tool finds the `.lvproj` that LISTS the subject (or takes
`projectPath`), opens the subject through it, authors the test's `Call` against the subject's own
name, generates, and closes the project - which releases the subject and lists the test in the
project. The answer's `route` says which ran and, for the placeholder one, why the direct one did
not. Accepted 2026-09-25 against LabVIEW: two cases on the direct route both `pass` through a
generated Caraya runner, a deliberately wrong expectation beside them `FAIL`, and the test VI listed
in the project afterwards.

**The direct route FIXED a placeholder-route failure on the way, and the fallback still has it.**
With the test VI in a DIFFERENT folder from its subject - `Tests\` beside `Loose\` - the pylabview
retarget writes a link LabVIEW cannot follow: `ok: false`, `failedAtStep: retarget`, `execState 0`,
`Missing subVI IMC Multiply.vi in VI Test IMC Multiply B2.vi`, with an exact stub and correct
`callTargets`. The same forced placeholder route with the test BESIDE the subject answered
`execState 1`. The direct route passed the cross-folder case (`Sub\` against `Tests\`). So a subject
that no project lists, tested into its own test folder, still fails - keep such a test beside its
subject until the retarget is fixed.

**It is not faster inside the call**, and that is worth saying because the route was expected to
save time: 15.7 s direct against 13.6-15.9 s placeholder on the same VI, the first direct call 28 s
while its helpers were built. What it removes is moving parts - the stub in `user.lib`, the
typedef flatten, the pylabview extract and rebuild - and the cross-folder failure above. Every case
constant is now named after the terminal it feeds, because on the direct route that terminal is the
subject's own, typedef included, and `lvai_bind_typedef_constants` finds constants by that label.

Two limits worth knowing before writing cases:

- **every assertion is `Assert Equal Value_Variant`, and float equality is exact.** Caraya's
  `Assert Almost Equal_Float.vi` is not wired up. The three cases used throughout this document
  (100, 0, -40) are exact in IEEE754 after `C * 1.8 + 32`, checked before they were chosen.
- **CARAYA CALLS TWO EQUAL EMPTY ARRAYS DIFFERENT WHEN THEIR TYPES DIFFER** (measured 2026-12-26; seen in ATM runs 46 and
  47). `Assert Equal Value_Variant` drops a typedef at the TOP level only and compares with `Equal?`. Where the types still
  differ - an array of `Account.ctl` against an array of the same plain cluster - it goes to `Equal Value Comparison.vi`,
  which loops over the elements; with ZERO elements the loop's result tunnel gives FALSE. An array filled with clusters
  that hold an empty array inside fails the same way. Equal types pass empty, and filled arrays pass whatever their
  typedefs. **Instead**: compare on the typed wires, `<Node _name="Equal?" aggregate="true" .../>`, and assert that boolean
  against TRUE (true in every case above), or bind the expected constant to the same typedef (`ctl=`). The defect is
  Caraya's, not ours.
- **read the JUnit report, not `error out`.** The VI's error cluster carries the first failed
  assertion only — §4.

**A GENERATED CALL LISTS THE SUBJECT'S CONNECTOR PANE AND NOTHING ELSE - until 2026-10-12 it listed
every front-panel object.** Measured that day: `lvai_generate_test` on `Sensor Event Demo.vi` (grpc,
direct route) answered `failedAtStep: generate` with `Error 1 occurred at LV AI Core.lvlibp:VI
generator.vi ... An input parameter is invalid`. Its AIXML called the subject with
`inputs="Count:…,error in:,Stop:"`, and `Stop` is a latched button inside an Event Structure frame -
on the panel, read by the subject's own diagram, on NO pane slot. `lvai_vi_terminals` printed it as
"not on the connector pane" while the generator wired it anyway. The same AIXML without `,Stop:`
generated and ran green. Nothing in LabVIEW's message names the terminal or the case.

The cause was one list read in many places: `ViTerminals.Result.Inputs`/`Outputs` are EVERY control
and indicator in the export (which is right for `lvai_vi_terminals` and `lvai_connector_pane`), and
everything that authors a Call read them as if they were the pane. Where it bit:

| tool | what was wrong |
|---|---|
| `lvai_generate_test`, direct route | the subject Call named the off-pane `Stop` - the measured failure |
| `lvai_generate_test`, placeholder route / `lvai_placeholder_subvi` | `terminals`, the `call` element and the cache `signature` listed off-pane objects; the stub cloned top-level ones, and MISSED a real pane terminal whose element sits inside a structure (the opposite fault: a stub a terminal short) |
| `lvai_generate_test` `setup` | a setup input was checked against every panel object |
| `lvai_generate_method_test` | an `inputs` or `expectOutput` naming an off-pane object was accepted and wired; its method and Write-accessor shapes already read the pane |
| `lvai_generate_class_test` | accessor recognition counted off-pane objects, so one would have refused a sound pair - no bad Call, a false refusal |
| `lvai_vi_terminals` | the paste-ready Call skeleton listed them |

**The fix is one list and one rule.** `Result.PaneInputs`/`PaneOutputs` (a `conIdx` in the export)
feed every Call; `ViTerminals.CheckCallNames` decides every name a caller hands in, for all three
generators and the setup calls. A refused name is sorted by why - **not on the pane**, **on the other
side of the pane**, or **no such terminal** - and the answer lists the pane it does have: `refusal`
with `notOnPane`, `wrongDirection`, `unknown`, `paneInputs` and `paneOutputs` on `lvai_generate_test`,
`errorKind: terminalNotOnPane` on `lvai_generate_method_test`. The placeholder answer carries
`notOnPane` beside `terminals`, and `lvai_vi_terminals` lists such objects in their own section. The
wrong-side case closes a second silence: an `inputs` key naming an OUTPUT was never read, because the
test is authored by walking the subject's inputs, so that case ran on the default.

**Accepted 2026-10-12 on the pylabview backend**, driving the built exe over raw stdio, against a copy
of the real subject in a scratch folder: two cases (Count 5 gives 5 and 10, Count 3 gives 3 and 3)
answered `ok: true`, `route: direct`, a subject Call of `inputs="Count:4203.value,error in:"` - byte
for byte the hand-fixed one - `execState 1` over ActiveX, and a generated runner reported 4 tests, 0
failures. The refusal arm, a case naming `Stop`, answered `failedAtStep: cases` with nothing written
and `refusal.notOnPane: ["Stop"]`. `PaneOnlyCallTests` pins the authored Call to the hand-fixed one
that ran on grpc (a grpc run of the tool itself was never made before that route was removed on
2026-12-21).

**AND ON PYLABVIEW THE TEST GENERATORS CLOSED SOMEBODY ELSE'S PROJECT** - found preparing that run.
The direct routes end by closing "the active project", which on grpc (removed 2026-12-21) was the
one they opened. On pylabview they open nothing (the composer finds its targets by file), so the same close, over ActiveX,
closed whatever LabVIEW had active. On the acceptance run that was another agent's
`Sensor-loadcheck.lvproj`. Since then the listing step and every failure-path close of
`lvai_generate_test`, `lvai_generate_class_test` and `lvai_generate_method_test` close the active
project ONLY when it is the project the test is listed in; otherwise the step says
`closeSkipped` with the active path, and the listing is a file edit.

**One more thing the acceptance run found, not fixed here:** the pylabview reader takes a VI's
`_name` from the name stored INSIDE the file (`LVSR`), not from its file name - so a VI copied or
renamed outside LabVIEW exports under its OLD name, and the direct route then writes a Call target
no file in the search folders carries. NI's exporter names the loaded VI, which is the file name.
Copy a subject under its own name, or rename it with LabVIEW's own Save As, until the reader is
changed. (The acceptance copy was renamed to keep it apart from the original in a shared LabVIEW,
and its stored name was rewritten with `pylv_extract`/`pylv_rebuild` - one `LVSR` `Section Name`.)

**A retry under the same `testViPath` can fail with `Error 1051` even though the first attempt wrote
nothing.** Measured twice in a row 2026-08-27: a failed *validation* leaves a phantom under the
document's `_name`, and this tool derives that `_name` from the test file name, so the next attempt
at the same path is refused with "a LabVIEW file **of that name** already exists in memory". The
first attempt's error is the one to fix; then generate under a **fresh** name, because the old one
stays poisoned until LabVIEW restarts. Neither closing the active project nor evicting the VI
through a throwaway project cleared it — both were tried, and `Application:All VIs In Memory`
listed nothing of that name in either application instance.

The sections below are what it does and why. Worth reading when it reports something unexpected,
and when the subject needs something the tool does not cover.

## 3a. Static subVI call, via the slot pattern

AIXML cannot author the call (§1), so the test is generated against a **placeholder** — a node the
generator IS allowed to create — and the link is then repointed at the subject with pylabview. The
placeholder is never executed; it exists only so that there is something to repoint.

### Generate the placeholder, do not hunt for one

**`lvai_placeholder_subvi` does all of this in one call.** Hand it the subject; it exports the
subject's pane, hashes the subject's IDENTITY together with the signature, generates the stub into
`user.lib\LV_MCP\` only if that target has none yet, and answers with the bare name, a
ready-to-paste `Call` element carrying the subject's own terminal names, and the `retarget`
operation to hand `pylv_apply`.

**ONE STUB PER TARGET, since 2026-10-11.** The cache key used to be the pane alone - names, types,
`conIdx`, connection - so two subjects with identical panes shared one stub. For accessors that
never bit (field names differ), but two Actor Framework methods with `ROOT in`, `error in`,
`ROOT out`, `error out`, or methods of two different classes - an export writes every class as bare
`ref{UDClassInst}` - got ONE socket, and `lvai_swap_subvis`, which matches nodes by VI name, could
not tell them apart. The identity is the export's qualified name (`Channel.lvclass:Write Config.vi`)
when it has one, else the subject's full path (case-normalised), else its bare name. The same
subject with an unchanged pane still reuses its stub; stubs made under the old key are left in the
folder and no longer chosen. NOT YET MEASURED against LabVIEW - the change is to the cache key, which
LabVIEW never sees, but the two-method swap is the acceptance to run.

**A class inside a cluster stays inside its cluster** - `cluster{path.hardware,uint32.intervalMs}`,
listed under `classElementsInClusters` - where the whole terminal used to collapse to `path`. The
caller's own cluster still needs binding after the swap: `docs/typedef-constants.md` §5a. Verified end
to end 2026-08-27: first call `installed: true`, second `reused: true` with nothing written, and
the resulting test ran `tests="3" failures="0"`. The rest of this section is what it does and why,
which is worth knowing when it reports something unexpected.

**Put a generated stub in `user.lib` and call it by its bare name.** Measured 2026-08-27: a loose VI
in a plain folder under a LabVIEW symbolic root resolves as a `Call` target with **no `.lvlib`, no
`.mnu`, no palette entry and no LabVIEW restart** — `errorCode 0`, checked with a file name that
existed nowhere else on the machine. See §9 of `lvai_aixml_reference` for the whole resolution rule;
it is not the one this repository believed.

The stub is a **pane clone of the subject**: same terminal count, same names, same types, same
`conIdx`. All of that is readable from the subject with `lvai_vi_terminals` and
`lvai_connector_pane`, so it can be generated on demand and cached — create it only if
`user.lib\LV_MCP\` has no stub for that signature yet.

Cloning the pane is not optional, and a *generic* stub does not work. Measured on a controlled pair,
identical in every respect but the terminal type:

| stub terminal type | after retargeting onto the `double` subject |
|---|---|
| `Variant` | **`Error 7 — Bad Linkage`** |
| `double` | `tests="3" failures="0"` |

The connector pane's **type descriptor** is part of the link binding, not just the terminal
positions. So one placeholder cannot serve every signature — which is why generating one per
signature beats installing a catalogue of shapes.

Two things fall out of the stub being ours rather than NI's, and both were real costs before:

- **The pane pattern matches for free.** Stub and subject are both generated on the same station, so
  both get its `DefaultConPane` (4833 here). Nothing has to be repaired.
- **Regenerating the subject no longer breaks the test.** With a borrowed placeholder it did, every
  time — see "The maintenance cost" below, kept because the symptom is worth recognising.

Two blind alleys, so they are not walked again:

- **A hand-written `.lvlib` does not make a generated VI a library member.** `Unsupported SubVI`,
  and still so with the library loaded in an open project. A real member carries `LIvi`/`LIbd`
  ownership blocks that only LabVIEW writes when it saves the library.
- **The dynamic palette needs `.mnu` files**, which are binary LabVIEW resources and cannot be
  authored from nothing. Neither route is needed: loose in a plain folder already resolves.

### The placeholder cannot bridge a CLASS, and that is the one gap worth knowing up front

**The stub is itself generated through AIXML, so it inherits every AIXML refusal.** Measured
2026-08-28 against `Read Name.vi`, an accessor of `Haus.lvclass`:

```
Error 53 occurred at LV AI Core.lvlibp:VI generator.vi
  Control with type=UDClassInst is not supported
  Indicator with type=UDClassInst is not supported
```

`lvai_placeholder_subvi` reports this as `errorKind: stubRefused` with the validate answer attached,
so the cause is readable rather than mysterious — but there is no way around it. A dynamic dispatch
accessor carries the class **in and out**, so both halves fail; a static one still has the class
input. **Every class member VI has a class terminal on its pane**, so:

- no generated VI can call an accessor, a constructor or a method, and
- the slot pattern does not lift it either — the plug swapped into the socket would need that same
  pane.

So the **static** route reaches ordinary VIs and **not** class code, until AIXML accepts
`UDClassInst`. This is why `labview-class-generator`'s toolset omits `lvai_placeholder_subvi`: it
would look like an escape and is not one. `docs/lvclass-creation.md` §3 has the same limit from the
other side, including the donor route that is blocked for a different reason.

**This paragraph used to end "generated unit tests reach ordinary VIs and not class code", full
stop, and that is too strong — §3c is a measured counter-example.** The refusal is about a
class-typed *terminal*. Nothing stops a generated VI from driving an accessor through **VI Server**,
where the class object crosses as a Variant and never becomes a wire.

### 3c. A generated test CAN reach class code — the VI Server route (SUPERSEDED by §3d)

**Read §3d first.** This section was written earlier the same day and presented the VI Server helper
as *the* way to test class code. It works and it is measured, but it is the **fallback**: the test
never calls the accessor, it drives it by path, so the diagram is not what a LabVIEW developer
expects and a renamed field breaks it silently at run time rather than at edit time. §3d does the
thing properly — the accessors as ordinary static subVI calls — and is also measured end to end.
Keep this section for the three probe results in the table below, which §3d relies on too.

Measured 2026-08-29 on a three-class hierarchy in `C:\temp\NetzteilACDC` (`Netzteil` with 6 fields,
`ACNetzteil` and `DCNetzteil` with 3 more each, 24 dynamic dispatch accessors). 24 Caraya assertions
over 12 properties, `failures="0"`, green on two consecutive runs.

Three facts make it work, and each was probed before anything was built:

| probe | result |
|---|---|
| Can a **dynamic dispatch** accessor be run top-level by `Run VI`? | **yes** — `errorCode 0` |
| Does `Ctrl Val.Get` return a class-typed indicator? | **yes** — a full `<Object>` with `<Class>Netzteil.lvclass</Class>` and every field |
| Does `Ctrl Val.Set` accept that Variant on the next accessor's class input? | **yes** — the object round-trips |

So the shape is a **non-class helper VI** whose own pane is plain strings and numbers:

```
Open VI Reference (Write <field>.vi)
  Ctrl Val.Get  <field>          -> the control's default, i.e. the field's TYPE
  Scan the value string into that type
  Ctrl Val.Set  <field>
  Run VI
  Ctrl Val.Get  "<class> out"    -> the object, as a Variant
Close Reference
Open VI Reference (Read <field>.vi)
  Ctrl Val.Set  "<class> in"     <- that same Variant
  Run VI
  Ctrl Val.Get  <field>          -> what came back
Close Reference
```

Because that helper has **no class terminal**, `lvai_placeholder_subvi` clones its pane happily
(`typedefTerminals: 0`) and `lvai_generate_test` produces an ordinary static-call Caraya test
against it. The class stays entirely inside the helper. Working source:
`C:\temp\NetzteilACDC\aixml\Netzteil Roundtrip.xml`.

Two things the helper gets for free, both worth having:

- **the field's type never has to be declared.** `Ctrl Val.Get` on the Write accessor's own data
  control *before* running returns its default, which carries the type; the value then crosses the
  test's pane as a string and is scanned into it. One helper serves `string`, `double`, `int32` and
  `bool` alike.
- **which class actually dispatched is observable.** `Flatten To XML` on the object Variant and pull
  `<Class>` out with two `Match Pattern`s. An `ACNetzteil` accessor answers `ACNetzteil.lvclass`, so
  a test can assert that a child accessor really produced a child object — which no file-level check
  can show.

**`Scan Variant from String__ogtk.vi` TRUNCATES A STRING AT THE FIRST WHITESPACE**, and it does so
with `errorCode 0`. Measured: `PS 3010 DF` came back `PS`. It scans `%s`. The fix is not a Case
structure — flatten the type Variant, `Match Pattern` for `<String>`, and `Select` between the scan
and a plain `To Variant`, because neither branch has a side effect. With that, `PS 3010 DF` survives
and the numeric path is unchanged.

**Read-back formatting, measured**, so an expected value can be written by hand rather than copied
out of a run: `string` verbatim, `double` `%f` with six decimals (`30` → `30.000000`), `int32` plain
(`3`), `bool` `TRUE`/`FALSE`.

**An all-green first run proves nothing here either.** A throwaway case expecting
`THIS SHOULD NOT MATCH` was generated and run: `ASSERTATION FAILED`, from
`Caraya.lvlib:Assert.lvclass:Assert_Core.vi`. Do that once before believing a green suite.

**The `VICD` rule from `CLAUDE.md` bites this route hard, and the symptom names the wrong thing.**
The first of the three test VIs was generated while the user's project was still open from the
accessor phase, so LabVIEW had compiled it and its pylabview bundle carried `VICD0`/`VICD1` where the
other two carried none. It retargeted, `verify` reported the right `callTargets` — and the suite then
died with `Error 7, Bad Linkage`, naming that VI, writing no report at all. Regenerating the same VI
with **no project active** produced an 11-file bundle with no `VICD` and a green run. So: generate
tests *after* the project is closed, and read the extract step's file list — `VICD` in it is the
warning.

**Caraya's own test manager can fail once after the test VIs are re-saved.** After
`lvai_set_vi_icon` re-saved all five VIs, the next suite run returned `Error 1` at
`Generate User Event` in `Caraya.lvlib:Basic Test Manager.lvclass:Send Test Event.vi` and wrote no
report. The run after that was green, and so was the one after it. It is a stale refnum in Caraya,
not a failing test — but a CI job that runs the suite exactly once after a rebuild would report it
as a failure.

### 3d. THE STATIC ROUTE: class accessors as ordinary subVI calls, via `{LV.SubVI}` `Replace`

**SINCE 2026-09-25 `lvai_generate_class_test` CALLS THE ACCESSORS DIRECTLY, and this section's
socket route is its fallback.** The paragraph below says a direct `Call` to a class accessor is
refused "even with the owning project open"; that was true of what it measured - the project OPEN,
no member LOADED, and validation, which refuses such a call in every state. With ONE member opened
through the project, `ConvertAIXMLToVI` resolves `Class.lvclass\3AWrite X.vi` for every member of
the class (`docs/aixml-call-loaded-vi.md` §4). The tool now finds the project that lists the class
(or takes `projectPath`), reads each accessor pair's REAL terminal names off its export - the
class terminals by type, because a typedef-bound field's data terminal is named after the typedef,
not the field - opens one accessor through the project, generates the test against the real
accessors, and closes the project. **The seed stays**: AIXML has no class constant, so each chain
still starts at a `path` constant; the converter writes it into the class input as a broken wire
(`eBad`), and the same `{LV.Constant}` `Replace` as before makes it the class (`execState 1`). What
goes is both sockets and both node swaps per field. `route` in the answer says which route ran.

Accepted 2026-09-25 through a real Caraya run: an `int32` field (`42`) and a typedef-bound cluster
field (`1.5 / 0.25`, accessors `Write Profile.vi`/`Read Profile.vi`, data terminal `IMC Setpoint`),
both `pass`, both with the project found by itself. A round trip cannot pass vacuously there: the
written value differs from the field's default. **It is not faster for ONE field** - 18.0 s direct
against 11.9 s of socket route plus the 7.4 s project open that route needs first - and it should
pull ahead per extra field, since each one costs two exports instead of two socket generations and
two node swaps; that scaling is NOT measured yet.

The rest of this section is the socket route, measured 2026-08-29 in `C:\temp\NetzteilACDC`. Four
Caraya test VIs, twelve properties over three classes, every accessor a **static subVI call on the
test diagram**, `failures="0"` on two consecutive runs, and a negative control that fails on
demand.

**The blocker is narrower than the documents said.** Three spellings of a direct `Call` to a class
accessor are refused even with the owning project open —

```
Unsupported SubVI: Write Hersteller.vi
Unsupported SubVI: Netzteil.lvclass:Write Hersteller.vi
Unsupported SubVI: C:\temp\NetzteilACDC\Write Hersteller.vi
```

— and `lvai_placeholder_subvi` still answers `stubRefused` / `UDClassInst`. What is NOT blocked is
LabVIEW's own **"Replace with a VI from disk"**, exposed as `{LV.SubVI}` → `Replace (Style; Path;
PaletteString)`. Unlike a pylabview link retarget, which only rewrites the link record and therefore
demands two type-identical panes, `Replace` **re-types the wires**. So a socket whose class terminals
are stand-ins can be swapped for the real accessor and the wires survive.

The recipe, all four parts measured:

1. **Author a socket VI per node**, on the accessor's own pane pattern (`4815` here — measure it,
   do not assume). Class terminals become **`path`**, the data terminal becomes **`variant`**.
   `path` because no private data field is a path, so the class-source constant is findable by class
   name; `variant` because any constant coerces into it, so one socket serves `string`, `double`,
   `int32` and `bool` alike.
2. **Author the test against those sockets** with ordinary AIXML — constants, Caraya's `Define Test`
   and `Assert Equal Value_Variant`, and the socket chain write → read.
3. **Swap the nodes**: `{LV.SubVI}` `Replace` with the accessor's path.
4. **Swap the class source LAST**: `{LV.Constant}` `Replace` on the path constant with the
   `.lvclass` path.

LabVIEW's own export of the result:

```xml
<Call target="Netzteil.lvclass\3AWrite Hersteller.vi"
      inputs="Netzteil in:,Hersteller:20.value,error in (no error):"
      outputs="Netzteil out:88.Netzteil out,error out:"/>
<Call target="Netzteil.lvclass\3ARead Hersteller.vi"
      inputs="Netzteil in:88.Netzteil out,error in (no error):" .../>
```

**Five traps, each of which cost a run:**

- **A DYNAMIC DISPATCH INPUT IS A REQUIRED TERMINAL.** Leaving the first accessor's class input
  unwired gives `Error 1003, VI is not executable` at `Run VI` — and nothing before that says so:
  the file generates, the Replace succeeds, the export looks right. That is the whole reason for the
  path constant in step 4.
- **Order matters.** Nodes first, constant last. The other way round the wire has a class source and
  a path sink and breaks.
- **The node reference does NOT survive `Replace`.** Reading `VI Name` off the Invoke Node's
  `reference out` — or off its `Replace` output — answers `Error 1055, object reference invalid`,
  and because that error travels down the wire it also **stops `Save.Instrument`**, so the edit is
  silently not written. Read nothing back; verify with an AIXML export.
- **`{LV.Diagram}` `SubVIs[]` re-orders after every `Replace`**, and the old references die. A helper
  that swaps several nodes must re-read the array on every iteration, and each socket must have a
  **unique VI name** — two nodes calling the same socket cannot be told apart, and the wrong accessor
  lands in the wrong test case with no error at all.
- **A half-applied `Replace` leaves the in-memory VI unusable**: after the `1055` run, `VI Name`
  came back empty for *both* nodes, including the one never touched. The file on disk was untouched;
  generate under a fresh name and start over.

What this buys over §3c: the test reads as LabVIEW code, the assertion compares the field's **real
type** rather than a formatted string, and a renamed field breaks the test at edit time.

Working sources under `C:\temp\NetzteilACDC\aixml\`: `stub-W-template.xml` / `stub-R-template.xml`
for the sockets, `lvmcp_replace_subvis_by_name.xml` and `lvmcp_replace_path_constants.xml` for the
two swap helpers, `lvmcp_list_subvis.xml` / `lvmcp_list_objects.xml` for reading the orders back.

**Write those AIXML files with a file tool.** Generating them from a Python heredoc turned every
`\2C` into an octal escape — `chr(2)` followed by `C` — and `ValidateAIXML` reported it as
`Error -2628, an error occurred while parsing the document`, which reads like malformed XML. That is
exactly the trap `CLAUDE.md` §6 documents, met in the wild.

**And the list arguments cannot be newline-separated.** `lvai_run_vi_and_read_values` rejects a
newline inside a value, because its own helper separates name/value pairs that way. Use another
delimiter — `|` is safe, being illegal in a Windows path.

### The original route, for the record

The first working version borrowed `NI_Gmath.lvlib:Error Function.vi` from the palette — `x`
[double] at conIdx 3, `erf(x)` [double] at conIdx 1, pattern 4805 — because it is the smallest
palette VI with one double in and one double out, and then **shaped the subject to fit it**
(`conIdx` 3 and 1 in the AIXML, then `pylv_apply {"op":"conpane","pattern":4805}`). It works, and it
is what the measurements below were taken on. It is superseded because it needs a lucky palette hit
per signature and it makes every regeneration of the subject a two-step operation.

### The retarget, in one call

```json
[{"op":"retarget","from":"LVMCP Stub 527c392b89.vi","to":"Celsius To Fahrenheit.vi",
  "path":"C:\\temp\\UnitTest\\Celsius To Fahrenheit.vi"}]
```

`lvai_placeholder_subvi` returns exactly this under `retarget`, so it does not have to be written
by hand. The stub name is a hash of the signature — here `i:celsius:double:0|o:fahrenheit:double:4`
— which is what makes two subjects with the same pane share one stub.

`pylv_apply` closes the project, extracts, retargets, rebuilds and AIXML-exports the result in
**4.7 s**, and the `verify` step's `callTargets` name `Celsius To Fahrenheit.vi`.

**This took ten calls of hand surgery the first time**, and it is worth recording why, because the
symptom pointed at the wrong thing. `pylv-retarget-subvi.py --list` reported

```
  NI_Gmath.lvlib   (2 references)
  Caraya.lvlib   (4 references)
```

— no VI names at all. `LinkSaveQualName` is **itself a segment list**; for a library-owned VI it
reads `NI_Gmath.lvlib` / `Error Function.vi`, and the script captured only the first `<String>`.
Passing `Error Function.vi` as `from` was then rejected as "not a subVI link in this bundle", which
reads as though the VI were not called at all.

A library-owned link record also carries a third element the plain case has not:

```xml
<VILSPathRef Ident="PTH0" TpVal="0">
  <String>&lt;vilib&gt;</String><String>gmath</String><String>NI_Gmath.lvlib</String>
  </VILSPathRef>
```

the path of the **owning library**. Retargeting onto a project-local VI that belongs to no library
has to dispose of it, and the script now replaces it with the empty `ZeroFill` form — **scoped to
the one record**, because two subVIs of the same library each carry their own and a global edit
strips the library from the record that was not retargeted. Caraya's `Define Test.vi` and
`Assert Equal Value_Variant.vi` in this very bundle are that pair.

What the tool rewrites, per matched record:

| element | from | to |
|---|---|---|
| `LinkSaveQualName` | `NI_Gmath.lvlib` / `Error Function.vi` | `Celsius To Fahrenheit.vi` (one segment) |
| `LinkSavePathRef` | `<vilib>` / `gmath` / `SpecialFunctions.llb` / `Error Function.vi` | `C` / `temp` / `UnitTest` / `Celsius To Fahrenheit.vi` |
| `VILSPathRef` | the `NI_Gmath.lvlib` path above | `<VILSPathRef Ident="PTH0" TpVal="0" ZeroFill="True" />` |
| `_BDHb.xml` `<text>` | `"Error Function.vi"` ×3 | `"Celsius To Fahrenheit.vi"` ×3 |

`TpVal="0"` is written for the absolute path, and the drive is its own segment WITHOUT the
colon (`C`, as every LabVIEW-saved path spells it). Until 2026-12-13 the script wrote `C:` and kept
the old record's `TpVal`: a caller the COMPOSER had linked relatively (`TpVal="1"`, `..`/`Shared`/
`Double.vi`) came out "Missing subVI" after a retarget into another folder, `execState 0`; with both
fixed it ran (5 -> 15 through the new target). The table above said `C:` until then. The
`ZeroFill` form for the now-absent library was taken from the empty `LinkSavePathRef` shape the
script's own comments document; it is a **reasoned guess that LabVIEW accepted**, not something
measured from a reference file.

Verified the only way that counts, by LabVIEW's own export of the rebuilt VI:

```xml
<Call inputs="celsius:110.value" outputs="fahrenheit:210.fahrenheit" target="Celsius To Fahrenheit.vi" …/>
```

The wires rebound to the subject's own terminal names. `StdViGUID` in the `VIVI` record was left
holding the placeholder's GUID and LabVIEW did not object.

### The maintenance cost — of the BORROWED placeholder only

This is what the generated stub removes. It is kept because the **symptom is worth recognising**:
any pane mismatch between caller and subject, however it arises, surfaces exactly like this.

**Regenerating the subject breaks the test, and the error does not say why.** After
`lvai_generate_vi` rewrote `Celsius To Fahrenheit.vi`, Caraya answered

```
7101  At least one test is not in a executable state.
ASSERTATION FAILED: VI not in an executable state (C:\temp\UnitTest\Test Celsius To Fahrenheit.vi)
```

The cause is not stale memory — closing the project changed nothing. It is the pane: generation had
stamped 4833 again, so the terminals moved and the caller's wires dangled. Re-applying
`{"op":"conpane","pattern":4805}` fixed it with no other change. With a *borrowed* placeholder,
every regeneration of the subject needs that repair repeated — and until it is, the failure reads
as a broken test rather than a mismatched pane. With a generated stub the question never arises,
because both sides carry the station default.

The same message is what a wrong-typed placeholder produces at a different moment: `Error 7 — Bad
Linkage` if LabVIEW rejects the link outright, `7101 not in an executable state` if it accepts the
link and the diagram will not compile. Neither mentions the pane.

## 3b. VI Server invocation

Since a static Call is impossible, the test opens a reference to the subject and drives it. All of
this is ordinary AIXML — the shapes were copied from the helper `scripts/lvai_run_and_read.xml`
(deleted 2026-12-21; the run goes over ActiveX now, with no helper):

```
String To Path -> Open VI Reference
  Invoke Node {LV.VI} "Ctrl Val.Set"  (Control Name, Value)
  Invoke Node {LV.VI} "Run VI"        (Wait until done = true)
  Invoke Node {LV.VI} "Ctrl Val.Get"  (Control Name) -> Value
  Call Assert Equal Value_Variant     (Expected, Actual = that Value, Label)
Close Reference
```

`Ctrl Val.Get` is **not in `docs/vi-server-methods.tsv`** — the catalogue lists only the display
name `Get Control Value [Variant]` and its scripting sibling `Ctrl Val.Get All`. The scripting name
`Ctrl Val.Get` with output terminal `Value` was settled by a throwaway `ValidateAIXML`
(`errorCode 0`), the same way `lvai_close_active_project`'s methods were found.

Two side effects of this route that are worth having:

- the test is **not statically linked** to its subject, so regenerating the subject does not hit
  `Error 1357`. Measured: the subject was overwritten twice between test runs with no close and no
  project handling at all.
- the subject's connector pane does not constrain the test, so the subject can be regenerated at
  will — the one thing the static route of §3a cannot survive.

### The trap: do not chain the subject's invocation on the assertion's error wire

First version wired each case's `Ctrl Val.Set` from the previous case's **assert** `error out`. With
a deliberately broken subject the run reported one failure and looked correct. It was not: an
`Invoke Node` does not execute with an incoming error, so **cases 2 and 3 never ran** and their
absence was invisible — the error cluster reports the first error only, so a partial run and a
single failure are indistinguishable.

The fix is to give the VI Server chain its own clean error path (Set → Run → Get → next Set), hang
each assertion off its own `Ctrl Val.Get`, and `Merge Errors` the assertions at the end. Data
dependency on each `Value` still orders every assertion after its own case. Re-measured with the
same broken subject: **3 tests, 2 failures**, which is the arithmetically correct answer.

**An all-green first run proves very little.** This defect was only visible because the subject was
deliberately broken and the expected failure count was known in advance.

### 3e. An incoming error through a class method: `errorIn` (2026-11-22)

**Symptom.** The Tree demo (`C:	emp\Demo-Anpassungen`, a class with one method and no accessors,
since the class agent creates none unasked) needed the case "an incoming error passes through". No
generator could build it: `lvai_generate_method_test` refused the error input in `inputs`
(`inputNotSettable`), and `lvai_generate_test` could not feed a class constant into a dispatch
input ("required input 'Tree in' is not wired"). The test agent hand-edited the kept AIXML and
generated it with `lvai_generate_vi`.

**Now** a case takes `errorIn`, the cluster the METHOD's error input gets instead of `no error`:

```json
{"method":"Increment Fruits","errorIn":"[true,5000,upstream]","expectErrorCode":5000}
```

The literal is `[status,code,source]`; a comma in the source is written `C` for the AIXML value.
Refused: a value that is not that literal, `errorIn` beside `setup` (the setup chain is what feeds
the method's error input), and a method with no error input. `MethodTestErrorInTests` pins the
parsing, the refusals and the wiring - the constant named `error in <slot>` feeds the method's
error input, a case without the key keeps `no error <slot>`.

Measured live the same day against the Tree demo (no accessors, direct route, pylabview): three
cases generated in one call (22.9 s, `execState 1`) - `errorIn [true,5000,upstream]` expecting
5000, no `errorIn` expecting 0, and a negative control expecting the incoming error to vanish. The
suite ran 3 tests, 1 failure: exactly the negative control, named by its label.
`C:	emp\Demo-Anpassungen\Tests\ErrorIn\`.

## 4. Running the tests and getting a report

`Caraya.lvlib:Run Tests.vi` / instance `Run Test (Scalar Path)` takes the test as a **path** and
loads it dynamically, so the harness VI needs no static link either — `Error 53` never arises at
this level. Wire `Interactive (T)` to **false**: true opens a modal report dialog, and a modal
dialog stops every scripted call until a human dismisses it.

**The report format is chosen by the file extension of `Report Path`, and `.txt` writes nothing.**
`AutoSelect Test Report.vi` switches on the lowercased extension with cases `""`, `"xml"` and
`Default`. `.txt` falls into `Default` → `Create DefaultReport.vi`, and **no file appeared** —
measured twice, with `error out` reporting `7002 Caraya Test Manager: Test Suite failed`, i.e. the
run itself had completed. `.xml` selects the JUnit writer and produces the file immediately:

```xml
<testsuite name="Test Celsius To Fahrenheit" errors="0" skipped="0" tests="3" failures="2" …>
    <testcase classname="…" name="boiling point - 100 C should be 212 F">
        <failure message="{Expected value: 212.000000, Asserted value: 192.000000}">"FAIL"</failure>
    </testcase>
```

Use `.xml`. It is also what CI wants, and it is the only output that carries **every** assertion —
the error cluster carries one, because `Merge Errors` keeps the first.

`7002` is the pass/fail signal, not a fault: `resource\errors\Caraya-errors.txt` defines it as
`Caraya Test Manager: Test Suite failed`. A green run returns `errorCode 0`.

### 4a. The runner is generated, not hand-authored — `lvai_generate_caraya_test_runner`

A suite of several tests uses the **`Run Test (VIRefnum Array)`** instance instead: one call, an
array of VI references, one report. That runner's shape never varies - `Current VI's Path` ->
`Strip Path`, one array constant of names, a For Loop that builds each path and opens the VI, the
call, a For Loop that closes the references - and only the file names differ between runs.

**References, not paths** (since 2027-01-01). This section said `Run Test (Array Path)` until then.
That instance calls Caraya's `Discover Tests` once per PATH, and each of those has LabVIEW read the
linker info of the test's whole hierarchy from the files (`Linker.Old Read Info From File`, recursive
by a constant on Caraya's diagram); then it does the same once more over all tests. The VIRefnum
Array instance takes the paths from the references and does the last pass only - the one that finds
the tests, drops tests other tests call and reports a broken one. What it cost, same tests, same
report:

| ATM of 2027-01-01 | test VIs | tests | paths | references |
|---|---|---|---|---|
| the run alone, LabVIEW warm | 18 | 456 | 24.1 s (first test at 23.4 s) | 1.9 s (first test at 1.3 s) |
| `lvai_run_caraya_tests` | 18 | 456 | 23.6 s | 3.2 s |

How it was found: the run burnt one core for 23 s before the first test although all 18 test VIs
were already open, so neither loading nor the server was the cause. `Inspect Recursively` FALSE
changed nothing (24.0 s): a path that is a file does not use it.

Compared on a broken test VI, a test that calls another test, a name with brackets and a comma, and
a suite of one: the same cases and the same failures from both. **A test that cannot be opened stops
the run** - the errors of `Open VI Reference` are merged into the call's `error in`, because Caraya's
instance drops an invalid refnum without a word. `error out` then names the file (`Error 7`, `VI
Path: ...`); the paths instance said `7105`, `Invalid or non-existent path`, and not which one.
A runner generated before keeps the slow route until it is generated again.

**The paths are built in ONE For Loop over ONE array constant of names**, whatever the size (from 16
tests on since 2026-11-29, one constant and one `Build Path` per test below that until 2027-01-01).
The per-test shape broke at size: the `Strip Path` output fanned out to every
`Build Path` is one wire whose fan table the composer holds in 255 joints (150 tests needed 577:
`composerFailed`, odd hex, then `fans out to 152 ends`), its uids collided from the 100th test,
and 39 tests already laid out 618 x 2324 px. An Actor Framework build with more than 100 tests
wrote its runner by hand for that reason. The loop runner of 150 tests: 1102 x 178 px, executable,
150 of 150 passed; with the references 1400 x 199 px, 18 tests.

**Which is why hand-authoring it was the single most expensive step of a test build.** Measured
2026-08-30 on a cold three-class, five-suite run: writing, generating and debugging the runner cost
**186 s of wall clock against 6.1 s inside LabVIEW**, out of 920 s for the whole build. Nearly all
of it was the model re-deriving AIXML it had produced twice before. The tool does it in one call.

Two rules it enforces, both learned the expensive way:

- **Paths are relative to the runner's own location**, never absolute. That is what lets the folder
  be copied or renamed with the suite still working. A test VI that does not live under the runner's
  folder is refused by name rather than written as an absolute constant — that failure would arrive
  at run time as `Error 7`, with nothing in the report to say which path was wrong.
- **`Interactive (T)` is FALSE and stays false**, for the modal-dialog reason above.

The pane is not measured: a runner has no inputs and its two indicators are read from the front
panel, so there is no connector pane to get wrong.

**Why only this one carries the framework in its name.** `lvai_generate_test` and
`lvai_generate_class_test` are just as Caraya-specific — both hard-wire
`Caraya.lvlib\3ATest.lvclass\3ADefine Test.vi` and `Assert Equal Value_Variant.vi` — and they are
*not* called `lvai_generate_caraya_*`. That is a decision, taken 2026-08-30, not an oversight: those
two are released, and an MCP tool name is quoted literally in agent frontmatter `tools:` lists and in
users' permission allow-lists, where a rename fails **silently** — the agent registers and simply
cannot call the tool, which is the same failure the plugin tool-prefix drift produced that morning.
The runner was unreleased, so it cost nothing to name properly. Rename the other two only as a
deliberate, announced change.

`lvai_run_caraya_tests` snapshots the explicit report path or the XML files beside the runner
before running it. A passing JUnit report must be created or observably changed during execution.
A recent report left untouched has `reportFresh: false`, even within the two-second tolerance
for filesystem timestamps. If runner execution fails, `ok` is false and `note` includes the
execution diagnostic. The Caraya suite error cluster is available separately under `runnerErrorOut`.

### 4b. The FIRST run after a rebuild answers `Error 1` and writes no report

Measured 2026-09-04 on a four-suite run: immediately after the test VIs were rebuilt, the runner
returned `Error 1` at `Generate User Event` inside
`Caraya.lvlib:Basic Test Manager.lvclass:Send Test Event.vi` and produced no report file. Running it
a second time, changing nothing, was clean — four suites, `failures="0"`.

`Error 1` from `Generate User Event` is an invalid refnum: Caraya's test manager is holding a user
event that belonged to the copies of the test VIs LabVIEW had in memory before the rebuild replaced
them on disk.

Two practical consequences:

- **`lvai_run_caraya_tests` repeats such a run once by itself** (2026-12-30), and `lvai_finish_build` with it: a run
  that ENDED without a new report is made again, fixtures put back first, and `repeated` holds the first run's
  `error out`. Two runs without a report are `ok: false` with `runnerErrorOut` - measured with a report file that could
  not be written (error 7230 in Caraya's `Export.vi`, both runs). Not repeated: a run that never ended, a report
  written beside the `reportPath` the caller named, and a first run that took more than half the budget. The
  stale refnum itself could not be provoked for the test (two rounds of saving three test VIs through LabVIEW, both green),
  but it came by itself in ATM run 14, right after a test VI was regenerated: error 1, no report, the repeat 97 of 97 in the same call.
- **A CI job that runs the runner VI itself still reports a failure that is not one.** Run the suite twice
  and take the second, or close the project between the rebuild and the run.
- **Do not diagnose it as a broken test.** It names Caraya's own VI, not yours, and no report is
  written at all — which looks like the suite never executed, because it did not.

Related, same cause, and the reason a green suite should not be tidied afterwards: `lvai_set_vi_icon`
re-saves every VI it touches, which re-arms this on the next run.

## 5. JKI VI Tester - measured 2026-11-11

Caraya stays the default: a Caraya test is a plain VI. VI Tester was "not tried" until 2026-11-11,
and this section said a VI Tester test needs "dynamic-dispatch overrides" - **it does not**. A user
then reported VI Tester test methods that held only `TestCase in`/`out` and the error cluster: the
template with no body, which is what the unmeasured agent produced. Measured since, end to end on
LabVIEW 2026 (`experiments\vitester-2026-11-11`):

- **The test case class** derives from `TestCase.lvclass`, which sits INSIDE
  `vi.lib\addons\_JKI Toolkits\VI Tester\TestCase.llb`. `lvai_create_class` refused that parent
  ("No parent class at ...", a `File.Exists` guard); it now accepts a path through an existing `.llb`
  (`ClassTools.ExistsOrInsideLlb`), and NI's provider opened the parent from it (`parent opened`
  true, `inheritsFrom: TestCase.lvclass` read back from the class file).
- **A test method** is a STATIC member VI named `test ...` - NI's own `Merge Errors TestCase`
  example has `NI.ClassItem.IsStaticMethod` true on every one - on pane 4815: `TestCase in` 11
  (required), `TestCase out` 3, `error in (no error)` 8, `error out` 0. That is LUnit's shape, so
  `lvai_lunit_add_test_method` with `classTerminalNames: "TestCase in|TestCase out"` makes it a
  class member with both class terminals retyped (`ref{UDClassInst}`), unchanged.
- **Assertions** are `TestCase.lvclass` methods; NI's example calls
  `TestCase.lvclass\3ApassIfEqual.vi` (`TestCase in`, `x`, `y`, `error in (no error)`,
  `custom report message ("")`, `delta (optional)`).
- **The run** goes through `VI Tester API.lvlib:Run Tests (Path).vi` (`Test Path` -> `successful?`,
  `test details`), headless - `lvai_run_vitester_tests` (`scripts/lvvt_run_tests.xml`). Its report
  is Python unittest's shape: one `name (Class):description ... ok|FAIL` line per test, a
  `FAIL: name (Class)` block per failure, `Ran N tests`, `OK` / `FAILED (failures=n)`.
- **Result:** `test scale by two` (21 doubled, expected 42) `ok`; a negative control expecting 43
  `FAIL ... 42.000000 != 43.000000`, `Ran 2 tests ... FAILED (failures=1)`, `successful?` false.

The agent `labview-vitester-unit-test` follows this route.

**The practice build of the same day** (`C:\temp\Praxistest_2026_11_11`, a four-VI application with
a library) added four facts, all from a VI Tester suite of 4 methods that passed (`lvai_run_vitester_tests`:
`tests 4, failures 0`):
- **No LabVIEW restart** between `lvai_create_class` and `lvai_lunit_add_test_method` - the four
  methods became members in the same session, no Error 1562. The agent instruction to restart made
  the agent try to KILL LabVIEW (auto mode refused); it now continues, and only an actual 1562
  ends in a report asking the orchestrator for the restart.
- `failIf.vi`: `fail`, `message ("")`, `custom report message ("")`. `failUnless.vi`: `pass`,
  `message ("")` - no custom message input.
- `passIfEqual.vi` compares a `double` array with an array constant exactly.
- A NaN is checked with `Not A Number/Path/Refnum?` into `failUnless.vi`; an equality against NaN
  never passes.
- A method calls a library member by its qualified name (`Sensor Monitor.lvlib:Parse Sensor Line.vi`),
  so the subject must be PUBLIC - a library-private VI is not testable from a class outside the library.

## 6. What the spike did not settle

- **Float comparison.** `Assert Equal Value_Variant` is exact equality. The three cases used here
  (100, 0, -40) are exact in IEEE754 after `C * 1.8 + 32`, checked before choosing them. Real code
  wants `Assert Almost Equal_Float.vi`; it was not exercised.
- **Discovery by folder.** The harness names one test VI. `Run Test (Scalar Path)` accepts a folder
  with `Inspect Recursively`, which is the realistic CI shape, and was not measured.
- **Inputs other than one scalar.** `Ctrl Val.Set` takes a Variant, so a cluster or array subject
  should work, but only a `double` was measured.
- **Placeholders beyond one double in, one double out.** The route is settled (§3a: generate a pane
  clone into `user.lib`), but only the 1×1 `double` case has been generated and run. Two inputs, a
  cluster, an array and an error cluster are untried, and the stub generator that would produce
  them on demand is not built yet.
- **Whether `VILSPathRef` `ZeroFill` is the right empty form** (§3a). LabVIEW accepted it; no
  reference file was found that stores a library-less call in a parsed block, so it rests on one
  working measurement.
- **`{LV.SubVI}` → `Replace`** (`Style; Path; PaletteString`, `docs/vi-server-methods.tsv`). This is
  LabVIEW's own "Replace with…", so it would handle library ownership and relinking without any
  heap surgery, and would make §3a a supported operation rather than a hand edit. Not tried.

## A test of the key focus, 2026-12-30

`Key Focus` of a control reads TRUE only while its front panel is OPEN and the FRONTMOST LabVIEW window. One VI,
eight states, two runs with the same values:

| state | `Is Frontmost` | `Key Focus` |
|---|---|---|
| focus set, panel closed | F | F |
| panel opened afterwards | T | F - the earlier write is lost |
| focus set, panel open in front | T | **T** |
| another VI opens its panel | F | F, at once |
| 300 ms later | F | F |
| focus set again behind the other panel | F | F |
| 300 ms later | F | F |
| the other panel closed | T | F - the focus does not come back |

No node reports an error in any of them. So a test opens and ACTIVATES its own panel in every row, directly before the
subject: `FP.Open` with `Activate` TRUE. `Front Panel Window:Open` once before the loop is not enough: it does not bring the
panel back when another one opens meanwhile, and in a build other agents open panels in the same LabVIEW. Put
`Front Panel Window:Is Frontmost` into the assertion label, since Caraya's failure says only `"FAIL"`. Close the panel after
the loop, also after an error: an open panel holds the VI and blocks its regeneration. Skeleton:
`scripts/aixml-skeletons/caraya-focus-test.xml`.

What led to it: in ATM run 11 the rows of a panel test that expect the focus read FALSE while its other rows passed, and the
agent spent 2:25 on it (`docs/cold-build-atm-pc-cold-11.md` §3). It then opened the panel after Caraya's `Define Test` instead
of beside it. That order is NOT the cause: both passed 6 of 6, twice. The same test source, run again on the finished
application, failed only in the row whose expectation was wrong - alone, inside its suite, and beside renders, VI runs
and state reads. A panel opened in front by a second VI gives exactly the symptom; WHICH window it was in run 11 is not known.

**ANOTHER WINDOWS PROGRAM IN FRONT OF LabVIEW GIVES THE SAME SYMPTOM, AND `Is Frontmost` DOES NOT SHOW IT** (measured 2026-12-31;
this line said "not measured"). With Outlook as the foreground window the panel suite of ATM run 13 failed on the two rows that
expect `Key Focus` TRUE, five times of five, from two builds of the server and from a shell - 490 of 490 had passed twelve minutes before.
Every row of that test compares `Is Frontmost` with TRUE too, and the five rows without the focus passed: it speaks of LabVIEW's own
windows only, so the skeleton's `PANEL NOT IN FRONT` stays silent in this case. `FP.Open` with
`Activate` does not take the foreground from another program. After an `lvai_running_vi` press, which brings LabVIEW to the front,
the same suite was green twice of two.

**`lvai_run_caraya_tests` THEREFORE BRINGS LabVIEW TO THE FRONT FOR THE RUN** (2026-12-31; `lvai_finish_build` runs the same code),
only when another program is in front, and puts that program's window back afterwards. Measured with a window of our own in front of
LabVIEW and the panel suite of ATM run 14, alternating: without it 3 runs of 3 failed on the two `Key Focus` rows, with it 3 of 3
passed 97 of 97, and our window was in front again after each. So another program in front IS enough to cause it. It is taken and given back
inside the run's own turn (`LabViewForeground`, `LabViewCom.RunAsync`), so no other call's panel moves meanwhile. A window
somebody clicked during the run stays in front. The answer names the program under `foreground`: `takenFrom` (fine),
`stayedInFront` (Windows refused, a locked screen) or `inFrontAtTheEnd` (somebody clicked elsewhere). With one of the last two and only
`Key Focus` rows red, run the suite again before touching the VI. Not covered: a test VI run on its own with
`lvai_run_vi_and_read_values`, LUnit and VI Tester, and two LabVIEWs running at once (the first with a window is taken).

## A test VI that is replaced is kept, 2026-12-16

`lvai_generate_test`, `lvai_generate_class_test` and `lvai_generate_method_test` write the test .vi to
the path the caller names. One already there is now copied first, and the answer names the copy as
`previousTestVi`; a file that cannot be copied is not replaced (`previousTestNotKept`). Until that day
the three said "WILL BE OVERWRITTEN" and carried the destructive hint. Claude Code's auto mode had
refused a `lvai_generate_method_test` call that created a new file as "Destructive or Unwanted
Actions" (2026-12-15). Which part of the call caused that is not known: the refusal names only the
category. The hint is gone because it no longer applies; the client still decides for itself.
