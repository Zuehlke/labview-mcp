# Acceptance of branch `feat/composer-tidy-icon` (2026-12-07)

The branch holds 27 commits (`0a0d33b0` .. `743013d4`). Most of them move a tool from a save through
LabVIEW to a FILE route, which writes without LabVIEW and keeps a project's pinned save version.
The acceptance ran every one of those routes on one project. That project had several kinds of
class, a library and outside callers. It ended with a COLD run: LabVIEW was killed and restarted,
then every caller was run and checked against the expected values.

- Project: `C:\Temp\LVMCP_Branch_Accept\Accept.lvproj`, pinned to `NI.LV.All.SaveVersion` 25.0 and
  `SourceOnly`. LabVIEW 2026 (26.0) was running. A second project, `Unpinned\Unpinned.lvproj`
  (26.0), tests the routes a pin refuses.
- Driver: the built server, `src\LabVIEWMCP\bin\Debug\net8.0\LabVIEWMCP.exe`, run through
  `scripts/mcp_drive.py`. The calls and full answers are in `calls\p0..p14.json/.out`.
- Backend: pylabview, the default. gRPC was not used.

## 1. What the project contains

| kind | artefacts |
|---|---|
| typedefs (file route of `create_typedef`) | `Types\Mode.ctl` (uint16 enum), `Limit.ctl` (double), `Reading.ctl` (cluster) |
| library | `Station.lvlib`: folder API (Average, Difference, Format Reading, Scale Value), folder Helpers (Mode Name, private), `Logger.lvclass`, Lib Offset, Lib Calibrate |
| interface | `Measurable.lvclass` with `Describe.vi` |
| class implementing it | `Sensor.lvclass`: fields Gain=1, Name, typedef field Mode; Describe override, Read Scaled, Set Mode (folder Methods), Calibrate and Offset Helper added by `add_to_class` |
| child class | `Thermo Sensor.lvclass`, Read Scaled override |
| class with bound and object fields | `Logger.lvclass`: Limit bound to `Limit.ctl`, Unit, Count, object field Source:Sensor |
| AF actor and message | `Station Actor.lvclass` (child of Actor) with Log Value; `Log Value Msg.lvclass` with Do.vi and Send Log Value.vi |
| class with a field added later | `Config.lvclass` (pinned, provider route), `Unpinned\Plain\Plain.lvclass` (file route) |
| outside callers | `Tests\Use Station.vi`, `Use Classes.vi`, `Use Lib Pair.vi`, `Use Config.vi`, `Unpinned\Use Plain.vi` |

## 2. Coverage per commit

Each row shows the route the tool's answer reported and whether the 25.0 pin held. "Pin" means the
file read back as 25.0 with `tools\versions.py`, which uses pylabview to read the saved version.

| commit | tool or route exercised | result |
|---|---|---|
| 0a0d33b0 | composer tidy + icon (`generate_vis`, 8 VIs, methods, callers) | ok, pin held |
| 85b710eb, 1a9918ea | `set_vi_descriptions` file route, including a VI that had no description | ok, pin held |
| a4b42700, b8735fd8 | `set_vi_icon` (a class member as well), `read_icons` (VI, class, library) | ok, pin held |
| 9cdbb637 | `set_constant` (Scale Value's Offset) | ok, pin held, value read back at run time |
| 05d8982b, 4b145198 | pane typedefs and `coercion_dots` read from the file | ok |
| c121d484 | composer `ctl=` (`typedefsBound`): Format Reading and Set Mode regenerated | ok, executable, pin held |
| ab60ab3f | `set_class_description` (class and library), `move_to_folder` (API, Helpers, Methods) | ok, pin held |
| 70973e66 | `layout_diagram` file route | ok, pin held |
| ae37738f | `set_representation`: Spare on the file route; Gain on LabVIEW's route (type propagates) | file route ok, pin held. The LabVIEW route wrote 26.0 and `saveVersionCheck` flagged it, as documented |
| 93da04d4 | panel clean-up inside `generate_vi(s)` | ok |
| 4c625edc | `bind_typedef_constants` file route | **F1** |
| ddee1436, 0d9172b7 | `bind_pane_typedef` on a class member (file) and on a non-member | **F2**, **F3** |
| f907cb00 | `set_owner_icon` (library and class) | ok, pin held |
| a3f975e7 | `replace_primitive` same-family swap | ok, pin held |
| 08dd2e7c | `create_typedef` file route ×3 | ok, 25.0 |
| 5ba9b16a | `add_to_class` file route (Calibrate + Offset Helper) | ok, `siblingLinks` 2 |
| ff583b12 | `add_to_library`: private Helpers, the Lib pair on the file route; `Logger.lvclass` on LabVIEW's route (`itemType`) | ok, `siblingLinks` 2 |
| e128edf5 | `remove_from_library` Spare; refused for Average (`hasCallers`) | ok; the refusal is correct |
| f4de4898, 7179c4c3 | `bind_class_fields` (Logger.Limit → Limit.ctl) into the `.lvclass` | ok |
| 936365fd | `add_class_field` file route | **F4** in the pinned project; ok in the unpinned one |
| 4e28d0df | agent text only | not run |
| (uncommitted) | LinkSaveFlag 2 for sibling links (§8a of `docs/library-creation.md`) | `siblingLinks` 2 for class and library; outside callers run |
| also | `create_interface`, `create_class`, `create_override`, composed class methods, `create_message_class`, `save_for_previous` (Do.vi and Send Log Value.vi from 26.0 back to 25.0) | ok; see **F5** |

## 3. Cold run

LabVIEW was killed. `ensure_labview` then answered `starting` after 40 s, which is the documented
cold answer, and the run continued.

| VI | inputs | read | expected |
|---|---|---|---|
| Use Station | Values [1,2,3], Gain 2, x 5, y 3 | Text "5.50", Mode Text "Voltage", Calibrated 11, Difference 2 | the same |
| Use Station (earlier cold run, set 2) | [10], 0.5, 1, 4 | "6.50", Calibrated 3, Difference −3 | the same |
| Use Classes | Raw 3 | Scaled 3, Logged 3, Logger of class `Station.lvlib:Logger.lvclass` | the same |
| Use Lib Pair (`Station.lvlib:Lib Calibrate.vi` → sibling Lib Offset) | Value 5 | Calibrated 11 = (5+0.5)·2 | the same |
| Use Config (field Retries added through the provider, pinned) | — | Rate 10, Retries 3 | the same |
| Use Plain (field Retries added on the FILE route, unpinned) | — | Rate 10, Retries 3 | the same |

`exec_state` read all 23 VIs of the pinned project as executable. Every `.vi` and `.ctl` of the
pinned project is at 25.0. The two Unpinned VIs are at 26.0, as they should be. The `.lvclass` files
written by NI's providers are at 26.0 by design (`docs/save-version.md`).

## 4. Findings

**F1 (severe, FIXED the same day): `bind_typedef_constants` file route wrote a VI LabVIEW cannot load.**
- Cause: BDEx count 0, the composer's empty form, grown to 1 beside four LIbd records. LabVIEW
  writes one entry per record (`docs/typedef-constants.md` §3c). Reproduced in
  `C:\Temp\LVMCP_F12`; after the fix the file loads, BDEx matches LabVIEW's own bind byte for
  byte, and the VI runs.
- `Station\Format Reading.vi`: load error 6 "Could not load block diagram", Error 74.
- The answer was `ok: false`, but only because coercion dots remained. Nothing in it said the file
  was broken, and the route has no load check.
- Evidence: `evidence\bind_typedef_constants\before|after Format Reading.vi`.
- Repaired by regenerating with `ctl=` through the composer.

**F2 (severe, FIXED the same day): `bind_pane_typedef` file route on a class member wrote a VI with a broken front panel.**
- Cause: the same rule on FPEx. The member's FPPI record already stood with count 0, and the
  route grew it to 1 beside two records (§3d). A/B: the old script gives Error 74, the fixed one
  gives an executable member, and Use Classes runs (Scaled 3, Logged 3).
- `Sensor.lvclass:Set Mode.vi`, enum typedef `Mode.ctl`: load error 3 "Could not load front panel".
- The answer said `ok` and `verified`.
- The broken member made the whole Sensor class eBad, and every caller with it.
- Evidence: `evidence\bind_pane_typedef_member\` (before, after, and the `.lvclass`).
- Repaired by regenerating with `ctl=`.

**F3 (FIXED the same day): `bind_pane_typedef` on a non-member asks for `projectPath`, then routes to LabVIEW.**
- Cause: the file route refused correctly, because Mode Name's enum feeds `Format Into String` (`typePropagates`, documented). The answer dropped that reason and said only "needs projectPath". It now answers `projectPathNeeded` with the refusal.
- Without `projectPath`, a VI outside any class is refused with `badArguments`.
- With `projectPath`, the call took LabVIEW's route (`typePropagates`).
- CLAUDE.md says the bind needs "no LabVIEW and no project by default". Either the rule or the tool
  is wrong.

**F4 (FIXED the same day): the `add_class_field` file route is unreachable in a pinned project.**
- Fix: the route composes in the private data control's own version (`AixmlComposer.WriteRelease`), not at the pin (`docs/lvclass-creation.md` §10i).
- The call answers `versionMismatch`: NI's provider wrote the private data control at 26.0, and the
  composer writes 25.0.
- So every class created in a pinned project falls back to the provider. That route works and keeps
  the project usable.
- The file route itself works: in the unpinned project Retries=3 was added and read back.

**F5 (FIXED the same day): misleading `saveVersionCheck` text.** Files the call created are now `created: true` and counted as such (`docs/save-version.md` §5). It says the files "were that new before the call
already" for files the call CREATED: `create_interface`, `create_class`, `create_library`.

**F6 (minor, FIXED the same day): an `exec_state` batch hides the reason a VI did not open.** Its `failed` entry now carries `errorKind: "couldNotOpen"`, `code` and LabVIEW's load-error line (`docs/error-list.md` §7). Its `couldNotOpenVis`
entries show `errorKind` and `error` as null. The load error (74, load error 3 or 6) appears only
with `verbose` or a single-VI call.

**F7 (minor, FIXED the same day): `bind_typedef_constants` answers `ok: false` when the only dots left are unrelated to
the bind.** The verdict is now `coercedAtBoundTerminals`, on both routes (`docs/typedef-constants.md` §3c).

**Not defects:**
- LabVIEW-route saves that write 26.0 are flagged by `saveVersionCheck` and repaired by
  `save_for_previous`.
- One `add_to_library` left a duplicate project-level `Logger.lvclass` entry
  (`projectEntriesToRemove`, documented). It was removed by hand with the project closed.

## 5. Verdict

The file routes keep the pin and produce working code, with two exceptions: **F1 and F2 wrote files
LabVIEW cannot load while the answer looked healthy (F2) or blamed something else (F1)**. Both had
one cause, the BDEx/FPEx count, which is now fixed in `pylv-bind-typedef.py` with regression
tests built from the real artefacts. Each route should also get a load check of the written file, as the
layout tool has with `verify`.
