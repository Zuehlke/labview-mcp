# pcmain

`PC Main.vi` is PCTests' producer/consumer main VI as the pylabview composer wrote it on
2026-12-15. Its subVIs are not included; the reader needs only the diagram.

Its `Merge Errors` primitives have several wired inputs, all named `error in`.
`test_diagram_edit.py` checks that a bypass over them is refused (`bypassAmbiguous`). Before that
fix, `bypass: "auto"` kept one source and silently dropped the other three
(`docs/in-place-edits.md` §14).
