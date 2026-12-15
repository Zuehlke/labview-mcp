# remove-class-field

Measured on LabVIEW 2026 (26.3), 2026-12-15 (docs/lvclass-creation.md §10j).

- `Pump/` - `Pump.lvclass` at 1.0.0.1 with fields Gain (double), Speed (int32), Rate (double)
  and six accessors in Property Definitions. `Speed` was `Mode` until LabVIEW renamed it through
  the private data control; the accessors on disk were NOT saved after that rename, so
  `Read Mode.vi` and `Write Mode.vi` still name `Mode` - the state that showed a rename must load
  and save the members that use the field.
- `Pump-deleted-by-labview.lvclass` - the same class after LabVIEW deleted `Gain` through the
  private data control and saved the class: 1.0.0.2, a history entry whose index map points
  Speed and Rate at their old indices 1 and 2, and kept defaults (Speed 0, Rate 2.5).
- `RemoveField.lvproj` lists the class.
