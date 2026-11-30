# Integration test of the AF-request branch (2026-11-30)

The 16 points of the Actor Framework request of 2026-11-28, fixed on
`feat/af-build-requests-2026-11-28`, were tested together in one project built the way a plugin
user builds one: `C:\Temp\af-branch-test` (not in the repository).
- Controller and Worker actors, plus a Fast Worker child.
- A Progress Listener interface and its message.
- Typedefs with a timestamp, a class object and queue/DVR refnums.
- A shared library outside the folder tree.
- A Shared Variable client, an FGV, a modal dialog, a Caraya suite of 31 tests.
- Export, edit, regenerate.

LabVIEW 2026 (26.3.3f3, 32-bit), pylabview backend. All 16 points passed in their core; 40 VIs
were cold `execState 1`. Nine findings came out of it. Each is fixed below, with the symptom that
showed it.

## F3 - the reader named a dispatch call after the WIRED object's class (LabVIEW crashed)

**Symptom.** `Check Dispatch.vi` calls `Worker.lvclass:Run Job.vi` twice: once on a Worker
constant, once on a Fast Worker constant. Fast Worker inherits Run Job and does not override it.
The export wrote the second call as `target="Fast Worker.lvclass:Run Job.vi"`, which is a method
that does not exist. Regenerating that export composed a VI whose load **killed LabVIEW** (RPC
0x800706BE). The log shows `Wiring insanity found and fixed` (UID 79 and 123) just before the
crash.

**Cause.** LabVIEW's link record for a dynamic dispatch call (DyOM) names the class of the object
wired to it, plus the method by name. Its path points to that class's `.lvclass`:
`Fast Worker.lvclass` + `Run Job.vi`. The reader took that name as the target.

**Fix.** `vi2aixml.dispatch_owner` walks the `.lvclass` files' `Parent` items up to the class
that lists the VI, and writes that class's qualified name. The export says so in a comment.
Test: `ReaderDispatchOwnerTests`, with the test's own files as the fixture
(`Fixtures\dispatch-child`).

## F4 / F6 - a class constant took the class of the Call it feeds, over the class it was given

**Symptom.** In the regenerated Check Dispatch the Fast Worker constant came out as a **Worker**.
"Done Fast" read 3 instead of 6, with no warning.

The same thing happened in `lvai_generate_method_test` with `seedClassPath` naming
`Fast Worker.lvclass`. Its composer report said `(class Worker.lvclass)` for every seed, and the
three dispatch cases failed until the agent swapped the constants by hand.

**Cause.** `aixml2vi.add_class_const` looked for a Call terminal first and skipped that search
only for `class=`. A class named by the reader's `<?lvmcp classes?>` trailer lost to the
terminal's class, which is the PARENT whenever a child object feeds a parent's method. The test
generators wrote the seed as `ref{UDClassInst}` with no class at all.

**Fix.**
- A class named by `class=` or by the trailer wins.
- The Call names the class only when nothing else does, or when the trailer's class is nowhere to
  be found.
- `TestTools.SeedConstant` writes `class="<seed .lvclass>"` on the class-constant route.

Tests: `ComposerClassConstantTests` (trailer wins; a missing trailer class falls back to the
Call) and `SeedConstantTests`. Measured live: the export, regenerated, reads Done Fast 6 and
loads without a crash.

## F1 - a class object in a cluster: "not composable yet"

**Symptom.** A `Legacy State` cluster typedef holds a Worker object. Without a class named for
it, the composer refused it with `type 'ref{UDClassInst}' is not composable yet`. That reads as a
missing feature.

**What works.** The `<?lvmcp classes uid=... names=...?>` trailer, with one name per
`ref{UDClassInst}` in the type. With it, a control, a constant and an indicator of that type
composed. Each carries its TDCC link to the `.ctl`, and the VI is executable.

**Fix.** The refusal now says how to name the class (`class=`, or the trailer for a class inside
a cluster).

## F2 - the run tool refused its own XML for a string holding ESC

**Symptom.** The run tool was given a cluster input as LabVIEW XML whose string held ESC, written
raw or as `&#x1B;` (which is how the tool's own `xml` output writes it). It was refused with "not
well-formed XML". The AIXML literal `[e\1Bsc, two ]` worked.

**Fix.** `ComValues.FromLabviewXml` reads with `CheckCharacters = false`. Test:
`ComValuesTests.A_cluster_in_LabVIEW_XML_may_carry_a_control_character`.

## F5 - a builder's slice lacked the named types its named types use

**Symptom.** In the contract, `Job Batch` = `cluster{string.Batch,array{@Job}.Jobs}`.
`forBuilder` answered `types` with `Job Batch` but without `Job`, so a builder that reads only its
slice cannot resolve the type. `mode=verify` expanded the type correctly.

**Fix.** `BuildContractSlice.Collect` gathers every `@Name` anywhere in a type, and the names
those types use in turn, by the same longest-name rule as `ExpandNamed`. Test:
`BatchCallTests.TheSliceCarriesTheNamedTypesItsNamedTypesUse`.

## F7 - generated test constants for a typedef terminal kept their coercion dots

**Symptom.** `lvai_generate_test` over `Mode Check.vi`, whose `Mode` terminal is
`Shared.lvlib:Mode.ctl`, wrote three bare-enum constants that all carried the label `Mode`.
`lvai_bind_typedef_constants` finds a constant by its label, so it reached only one of them. Its
before/after counts jumped between calls (1/2, 1/1, 2/2) and a dot stayed.

**Fix.** When the subject's terminal is a typedef, the case constant is written with
`ctl="<.ctl>"`, and `lvai_generate_vi`'s `controlLook` step binds it from the file, with no
project needed. Test: `SeedConstantTests.A_case_constant_for_a_typedef_terminal_names_the_ctl`.

**The live re-check showed that this was not enough.** `controlLook` also finds a constant by its
label, and its helper replaces one constant per label, so 2 of the 3 `Mode` constants kept their
dots.
- The generator now labels them `Mode`, `Mode 2`, `Mode 3`.
- `controlLook` refuses two `ctl=` constants that share a label, by name, instead of binding one
  of them in silence.

Measured afterwards: every `Mode` terminal is free of dots (`coerced: 0`). The only dots left are
the six on Caraya's Variant inputs, which every assertion has. The suite passes: Test Fast Seed 1
of 1 (the F6 re-check), Test Mode Live 3 of 3.

## F8 - a project close reported "REWROTE" for a save that only sorted

**Symptom.** A close reported `projectRewrite.changed: true` with 0 items, 0 properties and the
same byte count, plus the advice "copy it back". The backups showed why: LabVIEW's save SORTS the
entries.

**Fix.** When items, properties, build specifications, Dependencies and the version stamps are
all unchanged, the answer is `reorderedOnly: true`, with a note and no warning. Test:
`ProjectRewriteTests.A_save_that_only_sorted_the_entries_raises_no_warning`.

## F9 - a synchronous tool got around the 50 s answer

**Symptom.** A `lvai_run_vi_and_read_values` run of a 58 s VI answered after 58 s, not with
`stillRunning` at 50 s. `lvai_exec_state` answered `stillRunning` correctly in the same session.

**Cause.** `LateCalls.RunAsync` called `work(ct)` on the request's own thread. A tool that blocks
before its first await, such as the ActiveX run, did not return its Task until it was done.

**Fix.** The work starts through `Task.Run`, which carries the execution context, so
`CallProgress` and the backend choice still flow into it. Test:
`CallProgressTests.A_call_that_blocks_its_thread_still_answers_in_time`.

## Re-test: the runner's For Loop, and the weak spots in one suite

**What the first run missed.** The first run's suite had 31 Caraya tests but only 7 test VIs. The
runner switches to its For Loop shape at 16 test VIs (`LoopRunnerFrom`), so that shape was never
built - point 11 was green without exercising its fix.

**The re-test.** 14 new test VIs were written by the branch build, through `mcp_drive.py`, each
aimed at a weak spot of the first run:
- ESC/ETB, leading and trailing spaces, ±inf and a cluster of strings in case constants;
- a nested cluster with timestamps, given as ISO and as seconds;
- three cases on a library's typedef in one VI;
- a library member as the subject;
- the regenerated `Check Dispatch.vi` (Done Fast 6 and 10);
- the AF hooks;
- method tests seeded with the child class (`Run Job` through `Add Done`: 7 -> 14).

**Result.** One runner over all 22 test VIs. Its export shows the loop: a For Loop with N
unwired (`count=""`), the names array on an indexing input tunnel, Build Path inside, the paths
on an indexing output tunnel, and only two Build Path nodes on the diagram. The report holds 22
suites and 59 test cases, 0 failures. All 23 VIs are cold `execState 1`.

**Two more findings, fixed.**
- **G1.** A control character in a case value was written raw into the test's AIXML, so the
  document was not XML ("hexadecimal value 0x1B, is an invalid character") and no test VI was
  written. `EscapeValue` now writes it as `\1B`, and the ESC/ETB case passes.
- **G2.** A case that left a REQUIRED input of the subject unwired got a test VI written BROKEN
  ("required input 'Text' is not wired"), seen only after LabVIEW read it. It is now refused
  before anything is written, naming the case and the terminal: `TestTools.RequiredInputFault`.

## Measured on the way, no change needed

- **The type-definition link of a library member.** A `TDCC` link to `Shared.lvlib:Mode.ctl`
  carries the qualified name `Mode.ctl` and the path `Shared\Mode.ctl`. LabVIEW writes it that way
  itself: `Is Running.vi`, saved by LabVIEW as a member of the library, has the same record.
- **`stop actor?` in Handle Error.** It reads TRUE even with no error, because
  `Actor.lvclass:Handle Error.vi` returns a TRUE constant ("this method always returns TRUE"). A
  hook ORing an error into it passes that value through.
