# linked

- `Linked.vi` was composed from `Linked.xml` by `lvai_generate_vi` on 2026-12-15. It has two
  Property Nodes linked to the `Numeric` control.
- `LinkedLV.vi` is a copy of it after LabVIEW 2026 deleted one of the two nodes itself, with VI
  Scripting `Delete` and `Save.Instrument`.

The control's annex part counts the nodes linked to it in `hGrowNodeListLength`. LabVIEW's delete
lowered that count from 2 to 1. `lvai_delete_node` did not, and LabVIEW then died while loading
the VI (`fpsane.cpp ... Fatal insanity`, no crash dump). The stress sweep found this on an Actor
Framework `Actor Core.vi` (`docs/in-place-edits.md` §14).
