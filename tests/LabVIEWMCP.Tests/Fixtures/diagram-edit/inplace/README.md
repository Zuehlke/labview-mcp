# inplace

`InPlace.vi` was composed from `InPlace.xml` by the pylabview composer on 2026-12-15. It is an In
Place Element Structure with two In / Out Element pairs.

The element nodes on the border share their dco with the structure's own terminals. The stress
sweep deleted such a node from an Actor Framework `Add Customer.vi`, and LabVIEW then ended while
loading it. Its log said `Unswizzle record ... tagName "dco"`. The delete is now refused
(`partOfStructure`).
