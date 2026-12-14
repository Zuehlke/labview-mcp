# ctl-kind fixtures

LabVIEW 2026 (26.3) saves of its OWN kind change, made 2026-12-14: each `.ctl` opened by path, VI
Server `{LV.VI} Control VI Type` written, `Save.Instrument` in place.

- `control/`, `strict/`: the Type Defs of `../typedef-file` (Gain, Mode, Limits) changed to a plain
  Control (VI Server 1) and to a Strict Type Def (3).
- `library/typedef/Mode.ctl`: `../typedef-file/Mode.ctl` made a member of `Kinds.lvlib` (not kept
  here; the `.ctl` names it in `LIBN`); `library/control`, `library/strict`: LabVIEW's change of it.

The reference of `CtlKindFileRouteTests` (`lvai_set_ctl_kind`), `docs/typedef-disconnect.md` §15.
The file names are the files' own: a typedef's wrapper is labelled with it.
