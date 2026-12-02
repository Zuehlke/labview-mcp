# Moving a connector-pane terminal in the heap - measured 2026-12-02, LabVIEW 2026

Write-up: `docs/connector-pane-repair.md`, "Moving terminals: three places, or LabVIEW dies".

| folder / file | what it is |
|---|---|
| `subject-11.xml`, `subject-7.xml` | one VI, A at conIdx 11 or 7 on 4815; nothing else differs |
| `gen11/`, `gen7/` | composed with `lvai_generate_vi panePattern=4815` |
| `lv11/`, `lv7/` | LabVIEW's saves of those (`..\aixml-without-grpc\lv-save.ps1`, `SaveInstrument` as a copy) - the GROUND TRUTH; they differ only in conNum, cons and the two pane copies (plus flat type numbering) |
| `mv7/` | `lv11` with `pylv-conpane.py --move=7=A`, compiled code stripped, rebuilt - loaded executable, ran X = 5.5 |
| `mv7-saved/` | LabVIEW's resave of `mv7`: equals `lv7` but for signature and GUID |
| `mvMulti/`, `mvZero/` (+ `-saved`) | moves LabVIEW never made: X 2->3, B 10->9, A 11->6; error out 0->1 with X 2->0 - executable, kept unchanged by LabVIEW's resave |
| `pat4833/` (+ `-saved`) | `lv11` with `--pattern 4833`, both pane copies rewritten - executable, kept by the resave |
| `caller.xml`, `caller/` | a caller built against the slot-11 subject (ran X = 5.5), then the subject swapped for `mv7`: BROKEN, "the sink is void" - a caller binds by slot. `caller/Pane Move.vi` is the moved subject now |
| `rebuild_move.py` | copy a bundle, run `pylv-conpane.py` with the given arguments, strip compiled code, rebuild |
| `pane_semantics.py` | print both pane copies as slot -> type label / flags, so files that only number flat types differently compare equal |

Extract with the bundled pylabview (`readRSRC.py -x`) to compare; the extracts are not kept.
