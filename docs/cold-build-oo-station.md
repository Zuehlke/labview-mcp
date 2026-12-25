# A fully object-oriented build, and classes created in parallel (2026-12-25)

A cold build to put load on the class tools: three interfaces, seven classes on three levels, every access scope, one
library around all of it. Server at commit 5b45a351 plus the run 42 fixes, LabVIEW 2026 32-bit.

## 1. What was built

| | |
|---|---|
| Interfaces | `Describable`; `Measurable` (extends it); `Switchable` |
| Classes | `Device` <- `Sensor` <- `Temperature Sensor`, `Pressure Sensor`; `Device` <- `Relay` <- `Heizlüfter`; `Station` (an array of `Device` objects) |
| Scopes | public, protected (`Get Kind`, `Convert`, ...), private (`Format Serial`, `Find Index`, ...), community (`Clear Cycles`) |
| Interface added later | `Measurable` to `Heizlüfter`, with `lvai_set_class_interfaces` |
| Library | all ten in one `.lvlib`, folders `Interfaces`, `Classes`, `SubVIs`, `Typedefs` |

Result: 86 VIs executable, 60 Caraya assertions in 16 suites passed before AND after the library step, the demo VI
answered the values of the spec. No negative control was run. Moving ten classes into a library through LabVIEW
relinked all 22 callers and kept every member and its scope (compared with a copy of the state before).

LabVIEW enforces the scopes: a caller outside of a private, a protected and a community member is broken with exactly
that reason; the control calling a public member runs.

## 2. Classes in parallel: yes

Measured with ONE raw client that sends its calls without waiting:

| | one after another | at once |
|---|---|---|
| 12 classes | 7.07 s, 6.63 s | 1.18 s, 1.05 s |
| 12 child classes | - | 1.67 s |
| accessors of 12 classes | - | 13.6 s |
| 8 scope changes | - | 5.1 s |
| 11 folder moves | - | 2.4 s |

- **Claude's client does not do this.** Mutating calls of one session go out one after another, also when they stand in
  one message (read from the transcript: the gap between two answers is the run time of each call). Parallel work needs
  several agents - or a tool that takes a list, as `lvai_generate_vis` does for VIs. There is none for classes.
- **A parent goes before its children.** Sent together, the child is refused cleanly (no parent class) and nothing is written.

## 3. Six defects, fixed the same day

Each was measured again on the new build, with the files of this project (the state before the library step).

1. **Creations at once into a project that did not exist yet lost entries**: every call answered `ok`, 10 or 11 of 12
   classes were listed (2 of 10 rounds). `ClassTools` looked for the `.lvproj` first and wrote it with no `OwnerTurn`.
   Now look and write are one turn (`CreateProjectIfMissing`). After: 12 of 12 in 8 of 8 rounds, 0.7 to 1.0 s each.
2. **The same class created twice at once**: both answered `ok` and one overwrote the other (4 of 4). The two creating
   tools take the turn of the class they create (`OwnerTurn.Creating`). After: one `ok`, one `alreadyExists`, 6 of 6.
3. **`lvai_generate_vi` listed a new override of a protected method as public**, and it loaded broken. The listing takes
   the scope of the nearest ancestor that has the method (`ClassLineage`), when it is protected or community. After:
   `Pressure Sensor.lvclass:Get Unit.vi` listed anew is protected and executable.
4. **`lvai_add_to_library scope: private` did not look at callers outside the library.** It answered `ok`, listed three
   test VIs under `callersRewritten`, and all three were broken. Now `hasCallers`, before anything is written, on both
   routes. A caller that is in the library, or joins it in the same call, does not count. So add the API first.
5. **`lvai_generate_vis` answered `written: false` for a VI it wrote** that was not executable. `written` is the file
   now, `ok` the verdict, and the note counts both. `notLaidOut` said `skipped` and pointed to a `savingStepsSkipped`
   that was not there: a call that ended before its layout says `endedEarlier` and names the step.
6. **`mode=callees` said `ready` too early for dynamic dispatch.** Overrides in child classes and the method an override
   passes on to with `Call Parent Class Method` are waited for too, and `reachedAs` says why
   (`docs/build-contract.md` §8b). After, with two overrides taken away: both named; put back: `ready`, 36 VIs.

Smaller ones, NOT fixed:

- `lvai_run_vi_and_read_values` calls a protected member PRIVATE.
- `lvai_describe_class` answers "not public (flavour unverified)" for community.
- The `connectorPane` step prints `Heizl¸fter`; file and panel are right.
- `lvai_coercion_dots` counts an object going from child to parent class as a finding and offers typedef repairs for it.
- `callSkeletons` for accessors marked `existing` name no terminals; a test agent's slice lacks the purpose of protected
  and private members its subject uses.
- `lvai_create_override` copies a stub's description.
- `lvai_exec_state` over 86 VIs runs past the 50 s answer; 12 at a time took 2.6 to 12 s each, 52 s in all.
- Layout: many crossing wires in `Build Demo Station.vi`; a comment over a class constant in `Test Measure Dispatch.vi`.

Not tested: a private ACCESSOR called from outside. The composer refused that caller because it named the accessor's
terminal `error in`; the accessor wizard's label is `error in (no error)`.
