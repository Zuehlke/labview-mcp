# remove-class-field-dyncaller

Saved by LabVIEW 2026 (26.3) on 2026-12-15 in the GapTests project. `Motor.lvclass` has the fields
Speed, Mode and Label with dynamic-dispatch accessors (lvai_create_accessors' default);
`Describe.vi` is a member that unbundles Label and Speed. `ModeCaller.vi` (ModeCaller2.vi there)
lies OUTSIDE the class and calls `Motor.lvclass:Read Mode.vi` by dynamic dispatch.

Its link record to the accessor is a DyOM: the PTH0 points at `Motor/Motor.lvclass` and the method is
named only in the qualified name (`Motor.lvclass`, `Read Mode.vi`). A path-only caller scan missed it
and lvai_remove_class_field removed Mode with its accessors, leaving the caller eBad
("The wired class does not support a method of this VI's name").
