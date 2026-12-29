# Custom controls and the Fuse Design System (issue #139)

**The request.** Every front-panel control of generated code should come from the Fuse Design
System palette (LabVIEW 2026: `vi.lib\NXG_controls`, palette `menus\Controls\NXG Style`), not
from the default Modern/Silver controls - starting with `error in` / `error out` as
`Error In NI_NXG.ctl` / `Error Out NI_NXG.ctl`.

**Why the existing tools could not.** AIXML carries a data type, never a control file. The NXG
controls are plain custom controls (`lvai_describe_ctl`: `TypeDefVI=0`), and the binding tools
(`lvai_bind_pane_typedef`, `lvai_bind_typedef_constants`, `lvai_bind_class_fields`) verify a
TYPEDEF LINK in the saved file - a custom control leaves none, so `verified: false` was the only
answer they could give.

## What was measured (2026-11-19, LabVIEW 2026 32-bit, 26.3.1f1)

`{LV.Control} Replace` with the `.ctl` path, then `Save.Instrument` - the helper
`scripts\lvai_replace_image_display.xml`, which already placed NI Vision's Image Display - on two
composed probe VIs, read back with the pylabview reader and run:

| terminal | .ctl | kept |
|---|---|---|
| int32 control / indicator | Numeric Control / Indicator NI_NXG | type I32 (the NXG numeric is a DBL), slot, value |
| double control | Numeric Control NI_NXG | yes |
| bool control / indicator | Push Button / LED NI_NXG | yes |
| latched bool `stop` | Stop Button NI_NXG | yes, still latched |
| string | String Control NI_NXG | yes |
| path control / indicator | File Path Control / Indicator NI_NXG | yes |
| timestamp control / indicator | Time Stamp Control NI_NXG | yes, the indicator stays one |
| enum control / indicator | Enum NI_NXG | yes, items Off/On/Auto kept |
| error cluster in / out | Error In / Error Out NI_NXG | yes |
| **array{int32}** | Array - Numeric NI_NXG | **NO: became array{double}** |
| **array{string}** | Array - String NI_NXG | element gained the label `String` |

Every Replace answered error 0, the VI ran with the same outputs, and its front-panel heap
carried five colours only the NXG controls hold (`001FB25B`, `002B3033`, `00A8ABAE`, `00DBDFE2`,
`00FFFFFF`). So Replace keeps the terminal and changes the look - except where the `.ctl` holds
CONTENT of its own (an array's element, a cluster's fields, a graph's plots).

## The route

- **AIXML `ctl="<path>"`** on a Control or Indicator: any custom control, absolute or relative
  to the LabVIEW folder (`vi.lib\5CNXG_controls\5C...`). `lvai_generate_vi` strips it before
  either backend (NI's schema is closed), composes the plain control and replaces it.
- **`controlStyle: "fuse"`** (alias `nxg`) on `lvai_generate_vi` / `lvai_generate_vis`: every
  terminal mapped by type and direction (`ControlLook.FuseCtl`) - the rows above that keep their
  type, `Stop Button` for a Boolean control labelled `stop`. Arrays, clusters, refnums and
  terminals with a `style` other than `latched` are left alone and listed under `skipped`. An
  explicit `ctl` wins.
- **`lvai_replace_controls`** for a VI that exists: `replacementsJson` and/or `controlStyle` - built
  in the file from each `.ctl` since 2026-12-18 ("Existing VIs: the .ctl built into the file" below);
  `{LV.Control} Replace` only for what that route does not take.

**Verification - what CAN be checked for a custom control** (step `controlLook`, and the tool's
answer): the helper's error per control; `typeKept` - the type of every replaced control read by
the pylabview reader before and after, a change refused; `lookColoursArrived` - the `.ctl`'s
colours that the VI did not have before, counted in the saved panel
(`scripts\aixml-pylabview\panel_colours.py`). Compiled code a LabVIEW save brought in is stripped.
Since 2026-12-18 also `foreignColours` per control (`panel_colours.py --controls`): the colours the
replaced control is drawn in that its `.ctl` does not carry - what Replace left of the old look.
`lookColoursArrived` alone passed an NXG indicator left classic grey (issue #259).

**A label wider than its text keeps its width** (issue #330, 2026-12-28): built from the `.ctl`, a label drawn 136 px wide
came back 36 px wide, its text's width. More than 16 px beyond the new text counts as drawn by hand.

## Checked live through the server (2026-11-19, after the client restart)

- `lvai_generate_vi controlStyle=fuse` on a probe of eleven terminals: ten replaced, every
  `typeKept: true`, every `.ctl` colour present (`5/5`, `6/6` ...), the two `array{int32}`
  terminals under `skipped`; the VI executable and run with unchanged outputs.
- `lvai_replace_controls` on an existing VI, style plus `replacementsJson`: a Combo Box on a
  string control kept `string`; `Array - Numeric NI_NXG.ctl` named explicitly on `array{int32}`
  was caught as `typeKept: false`, `typeBefore: array{int32}`; a label the panel lacks answered
  Error 1055 per control and `ok: false`.
- **The issue's case, a CLASS MEMBER's `error in`/`error out`** (the fixture class `Gauge`,
  `Write Gain.vi`, no project open): both replaced with the NXG error controls, types kept, the
  colours read from the SAVED file (4 of 5 and 5 of 6), the member executable.
- The live check found the `ctl=`-only path dead: the regex that detects a `ctl` attribute before
  any `controlStyle` carried a BACKSPACE where `\b` belonged (an edit made through a shell
  heredoc), so such a document composed with no replacement and no `controlLook` step. Fixed,
  and pinned by `Generate_detects_a_ctl_attribute_without_any_controlStyle`.

**Not measured:** the graph, chart, listbox, table and IO controls of the palette; LabVIEW
2020-2025's NXG folders.

## Palette looks in the file: a Boolean made another Boolean (2026-12-14)

**The request.** An outside hand-over (`replace-panel-controls.md`, measured on LabVIEW 2025 files)
proposed writing LabVIEW's *Replace* of a panel control by a palette item into the file, with no
LabVIEW. Its claims were re-measured on LabVIEW 2026 (26.3.3f3, 32-bit) before anything was built.

**How it was measured.** A throwaway helper ran `{LV.Control} Replace` with the `Style` input (the
palette object's style id, `ControlLooks.Names`) on copies of two composed fixture VIs that LabVIEW
had saved once already, so the comparison is LabVIEW save against LabVIEW save. Twelve Boolean
Replaces - Push Button to Vertical Slide Switch, Slide Switch, Round LED, Stop Button; Vertical Slide
Switch to Push Button; Round LED to Square LED and to Rocker; OK Button to Stop Button; Stop Button to
Push Button; a Boolean with a caption to Vertical Slide Switch - and two ring Replaces (Text Ring to
Menu Ring, control and indicator). The pylabview bundles before and after were compared element for
element. The fixtures are `tests/LabVIEWMCP.Tests/Fixtures/replace-look`.

**What LabVIEW 2026 writes** (`scripts/pylv-replace-control.py` writes the same):

- the BLOCK DIAGRAM heap and the TYPE TABLE (`VCTP`) are byte-identical before and after: a Boolean
  stays a Boolean (one object class, `stdBool`), so the terminal, its wires, the pane slot and the
  default value are untouched, and the wrapper (`fPDCO`) keeps its uid, flags and `conNum`. Only the
  `ddo` inside the wrapper is rebuilt; LabVIEW gives it and its new parts fresh uids;
- the BODY (part 21, the one the label's `masterPart` names) keeps the old body's **top-left corner**
  on the panel, in all twelve Boolean and both ring Replaces. **The hand-over's centring rule
  (`old + old//2 - new//2` per axis) did NOT hold on 2026** - e.g. a 21 x 50 Push Button made a
  44 x 14 Vertical Slide Switch stayed at (48, 36). Every other new part keeps its offset from the
  body as the style draws it;
- the LABEL and the CAPTION are the old parts at their old place on the panel, in front, in their old
  order (caption first where it was), with `masterPart` the new body's. LabVIEW re-measures the
  label's WIDTH on Replace: one pixel less on every composed label of the fixtures (the composer's
  labels come out one pixel wide). This is the one difference left between the file route and
  LabVIEW, and it moves the ddo's right edge where the label is the widest part;
- a Boolean TEXT part (`multiLabel`, part 22) in both is the OLD one (OK Button to Stop Button kept
  "OK" - the two styles differ only in the style id); one only the new style has comes from the style;
  one only the old had is dropped (Stop Button to Push Button);
- COLOURS (the hand-over's rule, confirmed): every part of the same part id in both, except the body
  21, takes the old part's `fgColor`/`bgColor` and its states' `FGColor`/`BGColor` in order, as many
  as both have - a Push Button's green light (part 86) became a Vertical Slide Switch's handle in
  `001E4B00`/`0064FF00`, and a one-state frame (88) gave its one colour to the first of the new
  frame's four states. The body and the parts only the new style has keep the style's;
- `index`: on a Boolean whose default is TRUE, every part with more than one state gets
  `<index>1</index>` after `bgColor`, and its own fg/bg is that state's;
- the ANNEX keeps its element (uid, `refListLength`, ...) and takes the new `rsrcID` (the style id).
  The hand-over's line agrees;
- the ddo gets `howGrow` 240, the style's `MinButSize`, an empty `description` where it had none, and
  its bounds are the union of its visible parts.

The file route keeps the ddo's uid (nothing in the files names it - the diagram terminal and the
pane name the wrapper) and its kept parts' uids; new parts get the next free ones.

**Checked by loading.** The twelve results written by the script were rebuilt and opened in LabVIEW
2026: all executable, two run with the replaced controls feeding their outputs. Three were then saved
by LabVIEW (a Replace of ANOTHER control forces the save): LabVIEW wrote our ddo back unchanged. The
tool itself was driven end to end with `scripts/mcp_drive.py`, including a VI pinned to 20.0 that
stayed 20.0 and loaded executable in 2026 (LabVIEW 2020 itself is not installed: not measured there).

**Re-measured 2026-12-15 on six more pairs, both routes on copies of one VI**
(`C:\Temp\LVMCP_NewRoutes_20261215\P26\Part89`): Push Button to Vertical Toggle Switch, Horizontal
Toggle Switch, Vert Rocker and Rocker (twice, default FALSE and TRUE), and Rocker to Push Button.
Every part agreed - colours, states, the body corner - but two things:

- **Push Button to Rocker, the part 89 (the body's shadow).** LabVIEW wrote it 55 wide (the old
  Push Button's width), the file route 61 (the Rocker's own, as LabVIEW draws a NEW Rocker and as
  LabVIEW's Replace of a Round LED - which has no part 89 - wrote it on 2026-12-14). LabVIEW's ddo
  bounds still reach the 61 (right edge 97 in both files), so LabVIEW's own save is not consistent
  with itself here. Every other pair with a part 89 on both sides (Push Button to the toggles and the
  Vert Rocker, Rocker to Push Button) matched. Two samples give no rule: a 6-pixel cosmetic
  difference, KNOWN and left as it is;
- the ddo's bounds of a Horizontal Toggle Switch: LabVIEW 4 pixels lower than the union of its
  visible parts, which the file route writes (LabVIEW recomputes them on load).

A control that HAS the look asked for is no Replace: the file route answers `unchanged` and writes
nothing (until that day it rebuilt the ddo, added `howGrow`, and answered `replaced`).

**Rings are NOT on the file route.** The two ring Replaces showed the same corner rule and kept the
items (`multiLabel` `buf`), but the Menu Ring's body came out 67 wide from a 61-wide Text Ring, and
the numeric and text parts took positions of the new style's own - one sample, no rule. A ring look
goes through LabVIEW (`fileRouteSkipped` kind `ring`).

**Not measured:** a Boolean with non-default colours set by the user (the colour rule rests on the
styles' different defaults); a Boolean typedef instance (refused by the file route as `notBoolean`
and sent to LabVIEW); a cluster's member (not a top-level control: `noSuchControl`); the hand-over's
claims for numerics, strings and paths replaced across classes (a type change - the tool only offers
looks of the control's own class).

### The route

`lvai_replace_controls` takes `{"control": "<label>", "look": "<palette look>"}` in
`replacementsJson` beside the `.ctl` entries, and a `route` parameter for those entries:

- `look` is a Boolean's or a ring's. The slides and knobs the composer has since 2026-12-29 are refused here: replacing one was
  not measured. The 35 Boolean looks added that day (classic, system) were replaced in one call from Push Buttons and LabVIEW
  drew them right; their texts' fonts are looked up in the VI (`panel_objects.own_fonts`), as the composer does;
- omitted: a Boolean goes to the FILE route (`pylv-replace-control.py`, then compiled code stripped,
  the VI rebuilt, the REBUILT file checked - the style asked for, block diagram and type table
  byte-identical - and only then copied over the VI, a backup first). A ring, a control that is not a
  plain Boolean, or a VI LabVIEW holds goes to LabVIEW's Replace (`lvai_replace_style.xml`) and
  `fileRouteSkipped` says why per control; the style is read back from the saved file (`verified`);
- `"file"`: that route only - what it does not take is refused by name, the file untouched;
- `"labview"`: LabVIEW's Replace for every look entry, as a VI saved by LabVIEW (its own version).

The answer lists each control under `looks` with `route`, `lookBefore`/`styleBefore`, `typeKept`
and `diagramUnchanged`; a call that also replaces `.ctl` controls carries the looks under
`paletteLooks`. Tests: `ReplaceLookFileRouteTests` (the file route against LabVIEW's six saved
results, a 20.0 file, the refusals, the argument checks).

## Built from the .ctl, and any palette (issue #259, 2026-12-18)

**The report.** With `controlStyle: "fuse"` the panel did not look like the same controls dropped
from the Fuse palette (LabVIEW 2020 SP1 and 2026): indicators kept the classic grey fill, numerics
stayed left-aligned, strings kept 100 px instead of the `.ctl`'s 72, `error in`/`error out` kept the
classic field layout (`code` past the frame), and on 2020 two labels came back as the `.ctl`'s own.
`lookColoursArrived` passed every control: it counted the `.ctl`'s colours, never the classic ones
that stayed. The cause is the measurement above for palette looks: on Replace every part of the same
part id except the body keeps the old part's colours - and its geometry.

**What changed.** On pylabview the composer no longer writes a classic control to be replaced. A
`ctl=` naming a PLAIN custom control is cut off its file - the `.ctl`'s one fPDCO with its types,
embedded images and STR sections, by `harvest_parts` in the composer's process, no LabVIEW, cached
under `%TEMP%\LabVIEWMCP\ctlparts` - and the control is built from that part as any control is built
from a part (`aixml2vi.custom_control_parts`, `_custom_control`): retyped (an int32 on the NXG DBL
numeric, an enum's items), flipped where the palette has only the other direction, labelled,
valued and wired from the AIXML. A cluster or array is taken only from a `.ctl` of exactly its type
and labels. The report line `customControl control|<label>|<path>` removes it from the Replace list
(step `customControlsComposed`); `customControlNotComposed control|<label>|<why>` leaves it to the
Replace as before (`leftToReplace`). A typedef `.ctl` keeps its own route (bound in the file).

**Measured** (LabVIEW 2026, 26.3.3f3): the issue's probe with `controlStyle` `fuse`, `silver` and
the folder `vi.lib\silver_ctls` - all twelve terminals built from the `.ctl` (`leftToReplace` empty),
every VI executable, run with the inputs coming out unchanged (int32 and double, enum by name, path,
error cluster). Read from the saved files: String 72 x 42, File Path Control 153 x 43, Enum 72 x 42,
Error Out 180 x 162 - each exactly its `.ctl`'s object; the panel's colours are the `.ctl` files'
plus the panel background (`ControlStyleTests`).

**Side by side with a palette drop, as the issue's screenshots** (2026-12-18, project
`C:\Temp\ControlStyles259`): the same `.ctl` files dropped by LabVIEW itself (`New VI Object` with
`path`, then `Save.Instrument`) and both panels written with `FP.Get Image`. Fuse, Silver and the
folder style each matched the drop control for control - indicator fill, right-aligned numerics,
string and path widths, the error clusters' field layout with `code` inside the frame, the Push
Button's `Button` text - with the AIXML's labels kept (`Boolean`, `Path`). Corrected 2026-12-25: the
claim did not hold for the ENUM INDICATOR, which was white and kept its arrows (the issue's comment
of 2026-12-23), and Silver's `Path Out` kept its browse button. The drop had one enum, as a control,
so there was nothing to compare the indicator with.

**A palette with no indicator of its own** (2026-12-25). Fuse and Silver have ONE enum, ring and time
stamp `.ctl`, a control, and Silver one path. The composer flipped it by the direction bit alone. What
LabVIEW 2026 does was measured by dropping ten such `.ctl` files, writing `{LV.Control}` `Indicator`
and comparing the saved heaps:

- the arrows (parts 2 and 3) and the browse button (8019) get objFlags 0x8, hidden;
- the field takes the palette's indicator colour: Fuse part 9 `FFFFFF` -> `E8EBED`, Silver's text
  (parts 10, 11, 12, with `textRec`) `FAFAFA` -> `D2D2D2`;
- on Silver the frame (three parts 119) and the text grow over the hidden parts' place;
- a Pict Ring only loses its arrows; a Menu Ring and a Combo Box change nothing but the direction.

`_palette_indicator` writes exactly that, in clusters and arrays too; a path's `annexDDOFlag` goes as
well. Compared with LabVIEW's flip, Silver's enum and time stamp are identical. One deliberate
difference: LabVIEW 2026 leaves the arrows' gap at the left of a FUSE field; ours starts at the
label's edge, as in the issue's picture of the wanted panel and as Fuse's other indicators do.
Another palette's `.ctl` gets the parts hidden and its colours kept. `lvai_replace_controls` builds
the same in the file; its `foreignColours` check knows the two colours (`IndicatorColour`) - without
that it called the right result foreign and fell back to LabVIEW's Replace.

**Several composers cutting one `.ctl` at once** (2026-12-25). The cut was written in place into the
shared `ctlparts` cache. Found when three servers generated styled VIs together and one VI came back
without its composer report; six processes on `Error In NI_NXG.ctl` then read an empty file in 31 of
150 tries ("no element found: line 1, column 0"). `_publish` moves the first finished cut in and leaves
an equal one alone: 0 of 150.

**Not checked:** LabVIEW 2020's own load of such a VI (only 2026 is installed here).

### Arrays and clusters of Fuse and Silver (issue #295, 2026-12-24)

"A cluster or array is taken only from a `.ctl` of exactly its type" left every array and cluster of a
styled panel classic, because a palette's own are EMPTY shells. For `"fuse"` and `"silver"` the server
now writes `ctl=<Array or Cluster shell>` and `paletteParts=` - the palette's control per role - and
the composer fills the shell: each field and element is built from the palette's control, nested
clusters, arrays in clusters, clusters in arrays and error clusters included.

- A 1D numeric or string array comes from the palette's own `Array - Numeric` / `Array - String`, which
  hide the index display; other elements go into the plain `Array` shell, which shows it.
- A field's place on the panel is its bounds plus the cluster's top-left, the inner pane's top-left and
  the pane's origin, which is stored (h, v) - swapped, the contents sat outside the frame.
- LabVIEW's look stays, and is listed under `skipped`: a 2D array, and inside a container an extended
  numeric, a refnum and a variant. A vendor's FOLDER still needs a `.ctl` of exactly the type.
- Checked on six VIs (Fuse and Silver; plain, nested, odd types): executable, run, values unchanged,
  and the panels looked at. `lvai_replace_controls` on an EXISTING VI does not build them yet.

## Existing VIs: the .ctl built into the file (issue #259, 2026-12-18)

**Measured first, with `route: "labview"`** - `{LV.Control} Replace` over the same probe composed
classic, `controlStyle: "fuse"`, LabVIEW 2026: the panel looked like the issue's left column, and
the replaced ddo against the `.ctl`-built one differed in the fills (`D2D2D2`/`FAFAFA` kept for
`E8EBED`/`FFFFFF`), the widths (String Out 100 px for 72), the label's and the number's text modes
(left-aligned) and the part sizes. Nine of twelve controls kept colours their `.ctl` does not carry
(`foreignColours`, `7586A0`, `D2D2D2`, `FAFAFA`), and Replace RENAMED two controls on 2026 too:
`Boolean` came back as `Button`, `Path` as `File Path` (`typeKept: false`, the type read by label) -
the label loss the issue reported for 2020.

**The file route** (`scripts\pylv-restyle-control.py`, `CtlFileReplace`, the default of
`lvai_replace_controls` for `.ctl` entries and `controlStyle`): the control's ddo is built anew by
the composer's own route for `ctl=` (`custom_control_parts` + `build_ddo` with the `.ctl`'s part
as the class), in the extracted VI, with no LabVIEW. Kept: the wrapper (uid, flags, pane slot,
default data - the block diagram is not touched), the ddo's uid, its top-left corner on the panel
(moved with `place_obj`, which moves a cluster's pane and fields with it - its bounds alone moved,
LabVIEW drew error in/out's fields outside the frame), the label text, description and caption.
Every type the new object names is mapped onto a heap type the OLD object named, by its labelled
tree: the type table is unchanged, and a type the file does not hold refuses the control
(`typeNotInFile`) rather than adding one. Images the `.ctl` embeds come along under free indices
in DSIM/MNGI, as the composer writes them: without them every Silver numeric, path, enum and error
cluster made the panel unloadable (`1013`, "front panel could not be loaded"). PICC and STR needs
are refused. The rebuilt file is checked before it replaces the VI: block diagram and type table
byte-identical, every replaced control's `foreignColours` empty; a backup is kept.

Refused to LabVIEW's Replace (`fileRouteSkipped`, `route: "mixed"`): a typedef instance, a typedef
`.ctl` (its binding is `lvai_bind_pane_typedef`'s), a constant, an array element, an object the
composer cannot build for the type, a VI LabVIEW holds. `route: "file"` refuses them instead,
`route: "labview"` takes Replace for every control.

**Measured** (LabVIEW 2026, `C:\Temp\ControlStyles259`): the classic probe with `controlStyle`
`fuse` and `silver` through the built exe - twelve of twelve controls on the file route, 2.4 s and
2.6 s, `foreignColours` empty everywhere, both VIs executable; the panels, written with
`FP.Get Image`, match the palette drop control for control, labels `Boolean` and `Path` kept.
Tests: `CtlFileRouteTests` (Fuse and Silver over the fixture `restyle-ctl\Classic Probe.vi`: file
route, diagram and save version unchanged, no foreign colour, Silver's images carried; the answer
merged from both routes). Not checked: LabVIEW 2020 (not installed).

**Re-checked after a client restart** (2026-12-18, `C:\Temp\Issue259`, the issue's probe): two
projects, one pinned to save version 20.0 as the reporter's files were. Fuse and Silver each built
by `lvai_generate_vis controlStyle` and restyled from a classic copy by `lvai_replace_controls
controlStyle`: 8 VIs, all executable, every control on the file route with `foreignColours` empty,
the pinned VIs still 20.0 files and the others 26.3 (read from the `vers` resource), and a run
passed every value through unchanged (error cluster `[true,7,probe]`, DBL 42.5, Boolean, string,
path, enum `Fast`). The panels side by side with the palette drop (`Images\Overview.png` there)
match in colours, alignment, sizes, the error clusters' layout and the labels.

**The styles.** `controlStyle` names a PALETTE - a folder of `.ctl` files:

- `"fuse"` (`nxg`): `vi.lib\NXG_controls`; `"silver"`: `vi.lib\silver_ctls` - the same sub-folders and
  names with the suffix `NI_NXG` / `NI_Silver`, mapped by role (`ControlLook.RoleCtl`); an indicator
  the palette has no file for takes the control's (Silver has no File Path Indicator);
- ANY OTHER FOLDER, absolute or relative to the LabVIEW folder, `vi.lib` or `user.lib`: its `.ctl`
  files are read for data type, object class and direction (`scripts/aixml-pylabview/ctl_catalogue.py`,
  about 30 s for Silver's 120 files, then cached under the cache folder by the files' sizes and times)
  and each terminal takes the best one (`ControlLook.PickFromCatalogue`): an object of the type's own
  class first (a numeric field is a `stdNum`, never a knob, slide or listbox), then the direction, then
  a name saying the role (Numeric Control, LED, Stop Button, Error Out), then the shortest. Over the
  NXG folder it picks what the Fuse role table picks;
- `"modern"`/`"default"`: LabVIEW's own controls, as omitted;
- `"system"`, `"classic"`: refused by name. Those palettes, like Modern, are objects built into
  LabVIEW (style ids, `menus\Controls\System`, `Low Color`), with no `.ctl` to build from; `look=`
  carries a few Modern ones. Making them composable means donors drawn by LabVIEW
  (`make_look_donor.py`) for every class, not only Booleans and rings - not done.
