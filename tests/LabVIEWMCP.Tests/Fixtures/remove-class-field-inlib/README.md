# remove-class-field-inlib

`Message/` is PCTests' `Message.lvclass` with its accessors, as LabVIEW 2026 saved them on
2026-12-15. At that point the class was a member of `PC Framework.lvlib`, which is not included
here. The class still names that library (`NI.Lib.ContainingLib`).

Its private data TypeDef names the library before the class and the control. Until 2026-12-15
`ClassGeneology.EntryTypes` read only a TypeDef with two names, so `lvai_remove_class_field` and
`lvai_add_class_field` refused the file route as `notPrivateData` (`docs/lvclass-creation.md` §10j).

It is the backup the LabVIEW route wrote during that removal of `Note`. LabVIEW had already
deleted `Note` from the private data, so the control holds Command, Value and Priority. The Note
accessors were still listed and are in the folder.
