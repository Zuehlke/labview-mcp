# Second acceptance of branch `feat/composer-tidy-icon`, with several class types (2026-12-07)

This is the second acceptance of the branch, run after `4c37af93`. It covers every change on the
branch, from `0a0d33b0` up to and including `4c37af93`, with the focus on class TYPES. The first
acceptance (`acceptance-branch-composer-tidy-icon-2026-12-07.md`) built a 25.0 project. This one
builds a fresh project pinned to 21.0. The build was done with the tools' own calls, and nothing
in the project was hand-written except one project entry (G4). The run ended COLD: LabVIEW was
killed and restarted, `exec_state` was run over all 33 VIs, and every caller was run and checked
against its expected values.

- Project: `C:\Temp\LVMCP_Accept2\Accept2.lvproj`, with `NI.LV.All.SaveVersion` 21.0 and
  `SourceOnly`. The running LabVIEW was 2026 (26.0).
- Driver: the built server, through `scripts/mcp_drive.py` (`tools\run.sh pN`). Calls and full
  answers are in `calls\p1..p11.json/.out`.
- AIXML sources: `src\*.xml`.
- Backend: pylabview, the default. gRPC was not used.

## 1. What the project contains

| kind | artefacts |
|---|---|
| typedefs (`create_typedef`, file route) | `Types\Unit.ctl` (uint16 enum V/A/W), `Range.ctl` (cluster Min/Max), `Scale.ctl` (double) |
| interfaces | `Nameable` (Name.vi), `Measurable` (Measure.vi), `Calibratable` (inherits Measurable; Apply Offset.vi) |
| class implementing two interfaces | `Instrument`: fields Label, Reading, Enabled, Config, and Unit as a typedef field; overrides of Name and Measure; Set Unit; accessors in folder Accessors |
| two levels of inheritance | `Power Supply` (Gain=2; Measure is Call Parent × Gain) and its child `Dual Supply` (Second=10; Measure is Call Parent + Second) |
| interface added after creation | `Probe` (Offset, plus Tag from the field file route) gained Calibratable through `set_class_interfaces`; overrides of Apply Offset and Measure |
| class inside a library, with object and bound fields | `Rack` in `Lab.lvlib`: Name, Limit bound to `Scale.ctl`, Slots added by the file route, an array of Instrument, a Probe object; Add Instrument, Total, Rack Helper (added by `add_to_class`) |
| AF actor and message | `Lab Actor` (child of Actor, Total, Record.vi, Actor Core override); `Record Msg` (Do.vi, Send Record.vi) |
| library | `Lab.lvlib`: folder API (Range Check, Format Value, Scale), folder Helpers (Unit Name, private), `Rack.lvclass`; `Spare.vi` left it through `remove_from_library` |
| outside callers | `Tests\Use Rack.vi`, `Use Probe.vi`, `Use Lab.vi` |

## 2. What ran, and through which route

| area | tools | result |
|---|---|---|
| composer: tidy, icon, `ctl=` binding | `generate_vis`/`generate_vi` for 25 VIs, class methods with `Call Parent Class Method` | ok after G1 |
| creating classes and interfaces in a pinned project (`4c37af93`) | `create_interface` ×3, `create_class` ×6, `create_override` ×7, `create_message_class` | every class, interface and library at 21008000 |
| class fields | `add_class_field` file route (Rack.Slots, Probe.Tag), provider route for object fields (`objectField`), `create_class` with `typedefFieldsJson` (`typeMismatch`, so LabVIEW binds) | ok |
| typedef binds | `bind_class_fields` (file), `bind_pane_typedef` on a class member (file), on a library member (LabVIEW's route, G2), `bind_typedef_constants` (LabVIEW's route, G2) | ok |
| housekeeping | `set_vi_descriptions`, `set_vi_icon` (library member, and a class member inside a library), `read_icons`, `set_constant`, `layout_diagram` ×2, `coercion_dots`, `set_class_description`, `move_to_folder` ×3, library description | all on the file route, ok |
| in-place edits | `replace_primitive` Add→Subtract (file); `set_representation` (LabVIEW's route, G2) | ok; G2 |
| library membership | `create_library`, `add_to_library` `scope: "private"` (file), a `.lvclass` joining it (LabVIEW's route, `itemType`), `remove_from_library` refusing Unit Name (`hasCallers`) and removing Spare (file) | ok |
| class membership | `add_to_class` of Rack Helper into Rack, which sits inside a library | **G3**, fixed |
| pinned version | `saveVersionCheck` on each LabVIEW save, then `save_for_previous` | ok |

## 3. Findings

### G1. A class method composed with a `recommended` class output breaks every override (fixed)

If the class OUTPUT terminal of an interface method is `connection="recommended"` instead of
`dynamic`, the override is composed with a different pane type. LabVIEW then reports: "This VI does
not match other VIs in the method; connector pane terminal(s) are different". The message points
at the override, not at the declaration, and neither `check_aixml` nor validation catches the cause.

Repaired by authoring the output as `connection="dynamic"`, as `docs/class-method-tooling.md` §3f
shows.

**Fix:** `lvai_check_aixml`, and therefore `lvai_generate_vi`'s `preCheck`, now warns
`classOutputNotDynamic`. It names the output, its flag and the consequence. The check covers a pane
output of the same class as a dynamic input; a `Lib.lvlibAX.lvclass` qualifier counts as `X`.
Measured on a copy of the project: composing the failing AIXML again gave the warning beside
LabVIEW's error, and the `dynamic` version was executable. Tests: `AixmlCheckClassOutputTests`.
The composer does not change the flag itself, because a non-dispatch class output is legal.

### G2. Files LabVIEW saved in the pinned instance carry a data space, and three file routes refuse them (fixed where it failed)

LabVIEW saved several files in the pinned 21.0 instance: the members of `create_library`, the
members of a class that joined a library, Actor Core and Do.vi. Those files carry DFDS.
`set_representation`, `bind_pane_typedef` and `bind_typedef_constants` refuse such a file on the
file route (`dataSpace`, documented in `in-place-edits.md` §12) and fall back to LabVIEW's route:

- `set_representation` saved `Spare.vi` as 26.0. `saveVersionCheck` flagged it, and
  `save_for_previous` put it back.
- `bind_pane_typedef` without `projectPath` answered `projectPathNeeded` with the refusal. With the
  project path it bound and kept 21.0.
- `bind_typedef_constants` has no `projectPath` parameter, so it failed with 1055 until
  `lvai_open_file` had made the project active. Then it bound and kept 21.0.

The routes did what they document.

**Fix:** `bind_typedef_constants` now takes `projectPath`, like its two siblings. It opens the
project for LabVIEW's route and closes it again if it opened it (`projectLeftOpen`, `openProject`).
Measured on `C:\Temp\LVMCP_Accept2_G` (21.0): bound with `coercedAtBoundTerminals: 0`, project
closed afterwards, every file still 21.0.

That copy also showed a further case, which the route handled correctly. `Format Value.vi` was
taken from before `Unit Name.vi`'s pane was bound, so the caller held a stale picture of the
callee. The file route bound the constant and reported the remaining dot (`ok: false`,
`stillCoerced`) instead of claiming success; LabVIEW's route then bound it. Documented in
`typedef-constants.md` §3c.

That `set_representation` falls back to LabVIEW's route and saves as 26.0 is unchanged: it is
reported by `saveVersionCheck` and undone by `save_for_previous`.

### G3. `add_to_class` into a class inside a library wrote an incomplete owner (fixed)

The file route wrote `LIBN` as `Rack.lvclass` alone. LabVIEW expects the whole chain, `Lab.lvlib`
then `Rack.lvclass`, as in `Total.vi`, which LabVIEW saved. The route's own verify checked the same
wrong name, so the answer said `ok` and `verified`. Afterwards the class, its members and `Use
Rack.vi` were broken: "Missing subVI Lab.lvlib:Rack.lvclass:Rack Helper.vi", "Owning library has
blocked execution".

The fix:
- `OwnerMembershipFileRoute.OwnerChain` reads the chain upward through `NI.Lib.ContainingLib` and
  `ContainingLibPath`.
- `scripts/pylv-add-to-class.py` writes the chain (`ownerChain`) into `LIBN`, into the
  qualified-name prefix and into the typedef labels.
- The verify compares `LIBN` with the whole chain.
- A caller that already spells the full name counts as linking. Until then, the re-add in this run
  answered "no link record named an item" and was undone.
- `remove_from_library` passes the chain too.

Regression test: `AddToClassFileRouteTests.A_class_inside_a_library_gets_the_whole_owner_chain`,
built from the real pre-add files (`Fixtures/add-to-nested-class`). Without the chain it fails, and
so does the route's own verify. Repaired in the project by restoring the backup and running
`add_to_class` again with the fixed build. All VIs were then executable, and Use Rack gave the
expected values. The broken files are kept in `evidence\g3\`. Documented in `lvclass-creation.md`
§10g.

### G4. A class joining a library on LabVIEW's route leaves its project entry

`add_to_library` with a `.lvclass` took LabVIEW's route (`itemType`) and answered
`projectEntriesToRemove`. The duplicate `Rack.lvclass` entry was removed by hand with the project
closed, as the answer said. This is documented behaviour, not a defect.

### Observations

- `create_accessors` and `create_message_class` saved their files as 26.0 in the pinned project.
  `saveVersionCheck` named each one (`created: true`), and `save_for_previous` put them back to 21.0.
- `generate_vis` deletes AIXML sources unless `keepAixml` is set. `generate_vi` does not declare
  `keepAixml`, and passing it gives `badArguments`.
- `searchDirs` refuses a folder that does not exist yet (`badArguments`).

## 4. End state, measured cold

LabVIEW was killed, then `ensure_labview` was called twice: the first call gave the normal cold
answer, `starting` after 40 s, and the second answered ready. Then the project was opened.

| check | result |
|---|---|
| `exec_state` over 33 VIs | `allExecutable: true` |
| `.vi`/`.ctl` versions (`versions.py`) | 36 of 36 at 21.0 |
| classes, interfaces, library (LVVersion, private data blob) | 11 of 11 at 21008000 |
| closing the project | `projectRewrite.changed: false` |

| caller | inputs | values (all equal to the expectation; `error out` code 0) |
|---|---|---|
| Use Rack | Reading 5 | Total 15 (1 + 1×2 + (1×2+10), one dispatch per level), Count 3, Slots 4, Supply Value 10, Name "Instr", Label "Rack A1" |
| Use Probe | Offset 3 / −1.5 | Value 3 / −1.5, through Calibratable, then Measure through the interface Calibratable inherits |
| Use Lab | Value 2.5 | In Range true, Coerced 2.5, Text "2.50 A", Scaled 6.5, Spare Result 1.5, Recorded 2.5 |
| Use Lab | Value 12 | In Range false, Coerced 10, Text "12.00 A", Scaled 25.5, Spare Result 11, Recorded 12 |
