# remove-class-field-inlib

`Message/` is PCTests' `Message.lvclass` with its accessors, as LabVIEW 2026 saved them on
2026-12-15. It is a member of `PC Framework.lvlib`, which is not included here. The class still
names that library (`NI.Lib.ContainingLib`).

The class had left the library and joined it again, and LabVIEW's provider had then added the
string field `Tag`. Its fields are Command, Amount, Priority and Tag.

Two things a class outside a library lacks:

- The private data TypeDef names the library before the class and the control.
- The history's tail lists the class's earlier qualified names: `Message.lvclass`,
  `PC Framework.lvlib:Message.lvclass` and `Message.lvclass`. That is a count of 3 and 103 bytes;
  an unrenamed class has a count of 0.

Until 2026-12-15 the file route read neither, so the add and the remove refused such a class
(`notPrivateData`, then `geneologyUnread`). See `docs/lvclass-creation.md` §10j.
`InLib.lvproj` lists only the class.
