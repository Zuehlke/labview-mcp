# The font of a front-panel control, in the file - `lvai_set_control_fonts`

Measured 2026-12-26 on LabVIEW 2026 (32-bit), with VIs LabVIEW saved itself after VI Server had written the same
font (`Text.Font:Size`, `Label.Font`, `Boolean Text.Font`, `Numeric Text.Font`, `Named Numeric Font`, `Justification`).

**Symptom.** ATM run 47: the task's panel wanted a large, bold message line, and no tool set a font. AIXML has no
attribute for one either, so the agents left it.

## The tool

`lvai_set_control_fonts viPath` lists the panel's fonts; with `fontsJson` it writes them
(`scripts/pylv-set-control-fonts.py`, the route of `lvai_set_wire_labels`: extract, edit, strip, rebuild, read back,
backup, replace, `execState`). No LabVIEW, the pinned save version stays.

```json
[{"control":"Message","size":20,"bold":true,"align":"center"},
 {"control":"Status.Text","part":"label","color":"#FF0000"}]
```

Run it LAST: an AIXML regeneration carries no fonts.

## How LabVIEW holds a font

The main XML's `FTAB` lists the VI's fonts; a text's `textRec/fr` holds one `fontRun` with a `fontid`.

| what | where |
|---|---|
| which entry | `fontid` counts the entries BEHIND the section's `Prop3` leading ones; no run is entry 0, the application font |
| name | `Name` "0" application, "1" system, "2" dialog font, else the font's own name |
| size | `Prop2`; 32768 is the station's own |
| weight | `Prop4`: 1000 bold; plain is 32768, or 0 in a font named by its own name |
| style | `Prop3`: 0x400 plus 1 strikeout, 2 italic, 4 underline. 0x8000 stands on some plain entries and not on others of the same kind (size 14 has it, 15 not); we write it only where size, weight and style are the station's |
| screen metrics | `Prop6` line height, `Prop7`/`Prop8` widths; 18 sizes measured, plain and bold (`METRICS`) |
| colour | `fontcolor` "00RRGGBB" in the run |
| alignment | two bits of `textRec/mode`: 0x20 centre, 0x10 right |

The text part is partID 11 (string, path), 10 (numeric), 12 (enum, ring), 22 (Boolean); 16 the label, 82 the caption.

## What a larger font moves

- **String, path, numeric, enum**: the text needs line height + 2. What is missing is added DOWNWARDS to the text, the
  frame, the scroll bar and the control; the lower increment button moves by as much.
- **Button**: the text keeps 2 px to the button's top; a button too small grows about its middle, with its four state
  pictures (`SubCosm/Bounds`) and `MinButSize`. With the outline alone grown, LabVIEW drew the old small button.
- **Label**: keeps its lower edge, so the control's top moves up and everything in it down.

**Compared with LabVIEW's own file**, the control's whole XML: of 21 cases 11 differ in nothing, 6 by one pixel
of a text's width or place, and the other 4 as follows.

## Limits

- A label whose size and centring are set together stays at the left where LabVIEW moved it by
  10 px; an array's hidden scroll bars differ by a pixel.
- At 36 a button is one pixel smaller than LabVIEW's.
- An array's own frame is not made taller around its grown element (`containerNotResized`).
- One font per text; a text with several runs gets one.
- Neighbours are not moved, as in LabVIEW.
- Widths between the measured sizes are scaled from the next smaller size.
