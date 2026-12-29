# Front-panel arrangement in the file (`cleanUpPanel`, 2026-12-06)

`lvai_generate_vi`'s step `cleanUpPanel` arranges a VI's front panel as LabVIEW's **Edit - Clean Up
Panel** does - NI's `VIWin - Arrange FP.vi` and its subVIs, ported to
`scripts/pylv-arrange-panel.py` - and writes the result into the VI with pylabview. No LabVIEW
takes part and nothing is saved through it.

**What this text said until 2026-12-06:** the step was "LabVIEW's own algorithm", a generated helper
(`scripts/lvai_cleanup_panel.xml`) that called Arrange FP and SAVED the VI through LabVIEW - the
last generate step that did (`docs/diagram-layout.md` §5, `docs/save-version.md` §3, which said
on 2026-12-05 that the panel clean-up "stays LabVIEW's Arrange FP").

**WHEN the step runs did not change** (the user's word): not for the main VI (`cleanUpPanel` false),
not when the window trailer names the window (`windowAuthored`) or a `place` trailer the controls' places
(`placesAuthored`, 2026-12-28, unless the call says `cleanUpPanel: true`), not on a tab control or a splitter
(skipped, `ok`), not on a DQMH `Main.vi`, and - like every saving step - not in a project pinned to
an older save version (`savingStepsSkipped`), although the file route would now keep the pin.

## 1. Routes

| situation | route | answer |
|---|---|---|
| the default | the FILE: extract, arrange, rebuild, copy over the VI | `route: "file"`, `engine`, `arranged` (controls on the pane), `moved` (objects that moved), `panelBounds` |
| LabVIEW holds the VI in memory | LabVIEW's helper, as before | `route: "labview"`, `fileRouteSkipped {reason: viInMemory, detail}` |
| a turned pane (`permutation` not 0), a pane pattern missing from `docs/connector-pane-patterns.tsv`, pylabview missing, a script failure | LabVIEW's helper | `fileRouteSkipped` with `paneTurned`, `paneGeometry`, `notProvisioned`, `scriptFailed`, ... |
| a tab control or a splitter on the panel | none | `skipped: true` - LabVIEW's arrangement answers it with a modal dialog |

The script refuses with one stderr line, `CANNOT ARRANGE (<kind>): <detail>`, exit code 2
(`DiagramCleanup.PanelScriptRefusal`).

## 2. The algorithm, as measured

Constants: the VI's FP align grid, **12 px**; horizontal margin 2 grid units, horizontal spacing 3,
vertical margin 2, vertical spacing 3. `LabVIEW.ini` keys `ArrangeVIW.FPObj.*` could override them;
none is set on this station and the port uses NI's defaults.

**Which objects take part.** Only controls ON THE CONNECTOR PANE (fPDCO objFlags `0x10000`; the
slot is `conNum`, absent meaning slot 0) are arranged; invisible objects (ddo objFlags `0x8`) are
left out. Every other visible object (a control off the pane, a decoration, a free label) is moved
as ONE BLOCK with its own layout kept: left edge to 24, top to the arranged controls' bottom + 36
(24 when nothing was arranged).

**Each object's two rectangles.** *Total* is the union of its visible parts, relative to the ddo's
top-left; *Master* is the part whose partID is the label's `masterPart` (the body). The position is
Total's top-left; the alignment uses Master.

**Columns - the terminal's LEFT edge on the pane decides.** Controls sorted by their terminal
rectangle (left, top, right, bottom, from `docs/connector-pane-patterns.tsv`); a new terminal left
edge starts a new column. The first column's bound is 24. In a column, every master left is
`bound + roundup12(max master offset)` (master left minus total left). The first control of a
column takes master top `ceil12(24 + D)`, D the largest master-top offset among the top-row
controls. The next column's bound is `bound(maxRight, 3)` with
`bound(x, f) = 12 * (floor(x / 12) + (x % 12 == 0 ? f : f + 1))`.

**Rows - the terminal's TOP and BOTTOM decide.** Sorted by terminal (top, left):
- the TOP row: terminal top 0;
- the BOTTOM row: terminal bottom 32 - the pane's bottom edge. **So `error in` and `error out` are
  always on one height, at the bottom**, and so is any terminal that reaches the pane's bottom
  (on 4833 a lower-middle terminal, probe P5);
- every other distinct top edge is a middle row of its own.

Each row starts at `T = bound(previous max bottom, 3)`; without a top row the first is `bound(0) =
36`. In a row every master top becomes `T + roundup12(max master-top offset in the row)` (NI's
`Align 1 Row`). Every master top is snapped up to the grid.

**The window.** Content = (max right + 24, max bottom + 24) over all objects. Window right =
`max(width + 15 + 37, 715)`, bottom = `max(height + 15 + 106, 200)`; Panel Bounds = left 25, top 94,
width = window right - 52, height = window bottom - 121. So the panel is at least 663 wide and
exactly as high as its content. `pBounds`' top-left stays as LabVIEW writes it; the pane's bounds
follow.

**Not measured, not applied:** the display's right and bottom limit, an object's Minimum Size,
Locked objects, `HiddenControlsVisibleWhileEditing` (taken as false), the minimum window height
(the 106 of vertical margins is NI's constant, not a measurement).

## 3. The measurement

Ten probe VIs (`P1` ... `P10`: two to six controls and indicators on 4833, one off the pane,
middle-column slots, no top-row terminal, long labels, a class member on 4815, numerics, strings,
booleans, paths, arrays, clusters, each with `error in`/`error out`) were composed on pylabview,
then arranged by LabVIEW 2026 through the old helper and by the port. **All ten came out
identical**, every `<bounds>`, `<pBounds>`, `<origin>` and `<docBounds>` of the panel heap. Live
through `lvai_generate_vi` (a branch build over stdio) the same: `route: "file"`, the VIs
executable and source-only, the save version unchanged. A panel LabVIEW had arranged is not moved
again (`moved: 0`).

Four of the probes are the fixtures of `PanelArrangeFileRouteTests`
(`tests/LabVIEWMCP.Tests/Fixtures/panel-layout`: `Composed X.vi` as the composer wrote it,
`LabVIEW X.vi` after LabVIEW's Clean Up Panel that day).

## 4. The composer sized front-panel clusters too large (fixed the same day)

The first comparison differed in every column right of an error cluster. The composer gave a
front-panel cluster's pane a padded size (an `error in` control 194 px wide); LabVIEW, when it
LOADS the VI, sizes the pane exactly around its fields (108 px), and the arrangement starts from
those sizes. `aixml2vi.py` now writes a front-panel cluster's pane as the union of its fields'
bounds - (19, 4, 144, 104) for `error in`, (19, 4, 137, 104) for `error out`, as LabVIEW draws
them. A cluster inside an array keeps the old sizing.

Since 2026-12-07 an error cluster is no longer built field by field. It is NI's palette object,
`Error In 3D.ctl` or `Error Out 3D.ctl` (`aixml-reference.md` "Error clusters on the panel"), and
keeps that control's own frame, (18, 0, 139, 155) for both. LabVIEW loads it at that size, so the
pane sizing above now applies only to the other front-panel clusters.

Left alone: the composer's array scroll parts (39, 38, 44) differ by 1 px from what LabVIEW
normalises them to; the arrangement does not depend on them.

## 5. The file route lost raw types (fixed 2026-12-10)

The branch acceptance project (`C:\Temp\LVMCP_BranchTest`, every composer test of the branch
feat/tls-primitives-generic-refnums generated through `lvai_generate_vi`) had three VIs that
generated `executable` and then would not load: `lvai_exec_state` answered -1, "LabVIEW load error
code 1" - the TLS configuration (t243), Python session (t250) and MATLAB session (t252) refnum
VIs. Generated with `cleanUpPanel: false` they loaded; with only the panel step they did not.

`pylv-arrange-panel.py` read the bundle through `lvheap.Bundle`, a READ-ONLY view that rewrites
raw types for reading - a refnum kind pylabview keeps as bytes (RefType 36 and up) becomes an
inline `RefType="36"`, sets and maps become containers, labels are decoded - and saved that view
back as the main XML to change only the window. pylabview then wrote those types without their
bytes. The script now edits a fresh parse of the main XML; so does `pylv-replace-primitive.py`,
which saved the view the same way to stamp the signature. `pylv-set-representation.py` was not
affected: it writes the whole type table anew through `TypeTable.vctp_section`. Test:
`PanelArrangeFileRouteTests.Arranging_keeps_a_raw_refnum_type_as_pylabview_wrote_it`, on the
composed t243 VI, fails on the old script.

## 6. A typedef cluster came out empty (fixed 2026-12-15)

Third producer/consumer round, `C:\Temp\PCTests3`. After the clean-up the typedef cluster `State` of
`Monitor Main.vi` was a grey box with nothing in it, and in `Core\Update State.vi`, a plain generated
subVI, `State out` was as good as empty and `State in` displaced. The values were right, so no run and
no test showed it; only a render of the PANEL did.

A typedef instance is a HOLDER (ddo class `typeDef`) whose body is the cluster. A cluster's fields and
`docBounds` live in a frame tied to where the cluster sits, and `aixml2vi.internal_shift` moved that
frame for a `stdClust` and an array, not for a holder. The four probes of section 3 hold no typedef
cluster. **Every VI with a bound typedef cluster on its panel that `lvai_generate_vi` arranged before
this fix carries the fault; generating it again repairs it.**

In the same render the button `Send` lay on top of `error in`. Booleans are composed from a part cut
from a control that was ON a pane, and its fPDCO flag 0x10000 came along with `conNum` -1. The
clean-up took such a button for a pane control, found no slot for it and left it where it was. The
composer now clears the flag off the pane, and the clean-up reads a negative `conNum` as "off the
pane", for files composed before.

Tests: `test_panel_typedef.py` on `Fixtures/panel-layout/Composed Monitor.vi`.
