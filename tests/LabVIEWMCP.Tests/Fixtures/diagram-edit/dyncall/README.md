# dyncall

`Core/Process Message.vi` and `Message/` (the class with its accessors) come from PCTests, as
LabVIEW 2026 saved them on 2026-12-15. Process Message calls `Message.lvclass:Read
Command/Value/Priority.vi` by dynamic dispatch.

Each call has a `DyOM` record in `LIbd`, which names the node in `APILinkCacheList`. `LIvi` holds a
`VIPI` for each method and one for the class.

`test_diagram_edit.py` `DynamicDispatch` deletes and inserts such calls
(`docs/in-place-edits.md` §15a).
