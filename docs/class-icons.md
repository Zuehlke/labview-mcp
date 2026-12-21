# Class and library icons, and reading icons back

Three tools: `lvai_set_owner_icon` sets the icon of a `.lvclass` or plain `.lvlib` and pushes it onto
the members, `lvai_read_icons` reads VI, class and library icons back out to PNG and compares them
pixel by pixel, and `lvai_set_vi_icon keepOwnLayer` re-applies only the class or library template to
one VI instead of flattening its icon. They exist because the route under them has **four silent
failures**: four ways to get `errorCode 0` and no change on disk.

**Both backends and an owner-icon cache since 2026-10-17** (§7): the three tools took a `backend`
until the grpc route was removed on 2026-12-21, and a class's or library's icon is read through LabVIEW once and kept - the user's wish.

The route was measured in a pilot project before the tools existed. The tools carry its helpers over
(`scripts\lvai_icon_*.xml`, each naming the run that measured it). What the tools themselves add,
which is the file checks, the read-back verdicts and `keepOwnLayer`, was measured through the tools
on 2026-10-10 (§6). Two cases are still open, and §6 lists them.

## 1. A class icon is not a VI icon

A `.lvclass`/`.lvlib` icon is one property, `<Property Name="NI.Lib.Icon" Type="Bin">`. VI Server
sets it with `{LV.LVClassLibrary}` (or `{LV.Library}`) `Set Icon`, which takes **image data**, not a
file. So the PNG goes through a **carrier VI** first: `Set VI Icon from File` on an empty VI held in
memory, `VI Icon.Get as Image Data`, then `Set Icon` on the owner and `Save`. The carrier is never
saved. The spellings come from NI's own code (`LIBUIP_SetLibIconAndApplyToVIs.vi`,
`vi.lib\LabVIEW Icon API\`); `{LV.Library}` is missing from `lvai_vi_server_reference`, and
ValidateAIXML rejecting `Set Iconx` and `Library.Openx` as "Invalid method" is what confirmed them.

The owner's icon then reaches the members through `ApplyIconToVIs`. It lays the owner's icon over
each member's own icon, and **white is transparent**, so a member keeps its own glyph wherever the
template is white. The result is stored as a separate **`NI_Library` layer** in the icon editor's
data. A member added later is **not** updated automatically; it shows LabVIEW's default icon until
the template is applied again.

Measured 2026-09-25 (LabVIEW 2026 Q3, labview-mcp 1.7.2):

| step | reading |
|---|---|
| `Set Icon` + `Save` on a class | only the `NI.Lib.Icon` line changed; read back, 0 px different from the PNG |
| `ApplyIconToVIs` + class `Save` | **no member file changed** |
| `ApplyIconToVIs` + `Open VI Reference` + `Save.Instrument` per member | 4/4 members changed, template over the VI's own icon, `VITS` 157 → 6 791 bytes (an `NI_IconEditor` tag holding an `NI_Library` layer), all `execState 1` |
| `lvai_set_vi_icon` on such a member | pixel-identical, but **flattened**: `VITS` back to 157 bytes, the layers gone |
| plain `.lvlib`: `Library.Open` + `{LV.Library}` `Set Icon` + `Save` | only its `NI.Lib.Icon` line changed, 4/4, read-back 0 px |
| plain `.lvlib`: `ApplyIconToVIs` | **changed nothing, no error**, until the members were opened first. Then 41/41 members over classes and libraries |

Measured again 2026-10-08 (labview-mcp 1.8.5) on a class with six members in a project last saved
in LabVIEW 2020: every open and save code 0, all six members and the class read back 0 px against
the composites, and **all six members and the `.lvclass` were re-saved in LabVIEW 2026 format**.

## 2. The four silent failures, and what the tools do about each

| failure | measured | the tool |
|---|---|---|
| `ApplyIconToVIs` saves no member | 2026-09-25 | the apply helper saves each member with `Save.Instrument`, then the owner, and reports `open codes` and `save codes` per member |
| on a plain `.lvlib` it changes nothing unless the members are opened first | 2026-09-25 | the helper opens every listed member before applying |
| with the project open, `Set Icon` and `ApplyIconToVIs` answer **1562** and write nothing | in a pilot project | `Project:Active Project` is read first; an active project is refused with `projectOpen` |
| `Save VI Icon to File` writes **nothing** into a missing folder, or to a path over MAX_PATH (~260 characters), and answers **code 0** | 146 codes 0 for 145 files | every output folder is created first, every PNG path over 259 characters is refused before LabVIEW (`pngPathTooLong`), and every PNG must exist and be newer than the call (`written`) |

Two more traps in the list format, both measured:

- **The runner cannot set an array**, so a list crosses as one `;`-separated string, and from about
  100 paths the string and its answer pass the size limit. The read-back always goes through the
  **list-file** helper, 100 VIs per call. The apply helper uses a list file above 100 members; that
  twin is the one unmeasured helper.
- **The apply helper splits with Spreadsheet String To Array**, so a trailing `;` is an empty last
  path and Error 7. The read-back helper loops on Match Pattern and expects one `;` per entry. The
  two joins are pinned by a unit test. A path that itself contains `;` is refused
  (`pathHasSemicolon`).
- **The list files are Latin-1.** A path with a character above U+00FF reached LabVIEW changed and
  answered Error 7 with no PNG (measured 2026-10-10, U+0141; U+00F8 worked), so such a path is
  refused before LabVIEW (`pathNotLatin1`).

**1562 with nothing visibly locked.** `Set Icon` answered 1562 on one class with no project open and
nothing of it in memory, four times over two sessions. Run as the **first call after a LabVIEW
restart**, the same class, files and helper answered 0. The class was probably held by an earlier
`LVClass.Open` in the same instance; that is supported, not proven. The tools put this in `hint`.
They never restart LabVIEW themselves. A restart needs the user's go-ahead.

**Save version.** The helpers run with the project closed, so they save in the version of the
LabVIEW that runs them, and a project kept in an older version is upgraded file by file. A
`.lvversion` file or a class/library Save version may prevent it; NI documents that, and it is not
measured here. `lvai_set_owner_icon` reports `ownerLvVersionBefore`/`After` and warns when they
differ. Restoring the files and asking the user is the caller's job. Since 2026-12-06 the owner's
icon alone is written into the FILE by default and keeps the version (§9c); only `applyToMembers`
and an owner LabVIEW holds still go through these helpers.

## 3. `lvai_set_owner_icon`

```
lvai_set_owner_icon  ownerPath=<abs .lvclass|.lvlib>  pngPath=<abs 32x32 .png>
                     [applyToMembers=true  memberPaths=<one abs .vi per line>]  [readBackDir=<short abs>]
```

Before LabVIEW, from the files: the owner exists and its root element matches its extension; the
owner and every member to be saved are writable; the PNG is a decodable 32×32 PNG (`notAPng`,
`pngNot32x32`, since only 32×32 has been measured); every `memberPaths` entry is a member the owner
lists (`notAMember` names the real members) and is a `.vi` (`memberNotAVi`: `.ctl` and `.vim`
members have icons too, but whether `ApplyIconToVIs` reaches them is unmeasured); every member file
exists (`memberFileMissing`, rather than a per-member Error 7 and a half-applied class). Members come
from `LvClass.Read` for a class and from the `.lvlib`'s `Item` tree for a library, URLs resolved
against the owner file treated as a directory. A class nested in a library is the library's item,
not one of its VIs.

Then the stages, each with its own error indicator, so `failedAtStep` names the stage:
`loadPngIntoCarrier`, `openOwner`, `setIcon`, `saveOwner`, then the owner's icon read back
(`ownerIcon`, compared with your PNG), then with `applyToMembers` `openMembers` / `applyIconToVIs` /
`saveMembers`, then every member read back.

**The verdict is the read-back**, not the codes:

- `ownerIcon.pixelsDifferent` is 0 when every colour of the PNG is in the web-safe cube (each
  channel `00 33 66 99 CC FF`). LabVIEW shifts any other colour (vi-server-reference.md, "Writing
  back: setting a VI's icon"), so an off-cube PNG is warned about up front and its difference count
  is reported, not failed.
- `members[].templateMissing` counts the owner's **non-white** pixels that the member's read-back
  does not show. 0 means the template landed. Both images are LabVIEW read-backs, so both went through
  the same colour quantisation. Measured 2026-10-10: 0 of 378 template pixels missing on each of
  nine class members and two library members.
- `members[].iconLayersAfter` reads the member's `VITS` block from the file: `hasLayerData`,
  `layerObjects`, `hasTemplateLayer`. See §5.

`memberPaths` exists so that a task touches only the VIs it added. The other members are not
saved and keep their old template. Measured 2026-10-10 with one member of nine named: only the
`.lvclass` (its `NI.Lib.Icon` line) and that member changed on disk, and right after the call
`All VIs In Memory` listed none of the class's members and no modified VI, so LabVIEW holds no
change to the others and has nothing to offer to save later. The answer still says how many
members were left out.

## 4. `lvai_read_icons`

```
lvai_read_icons  paths=<abs .vi | .lvclass | .lvlib | folder, one per line>  outDir=<short abs>
                 [expectedDir=<abs>]  [baseDir=<abs>]  [tolerance=0]  [ignoreAlpha=false]
```

It reads the current icons without changing any LabVIEW file. A VI's icon is read from its FILE
with no LabVIEW since 2026-12-05 (`route: "file"`, the default; §9b) - what is on disk, not an
edit LabVIEW has not saved. A class's or library's icon is read from its `NI.Lib.Icon` the same
way since 2026-12-06 (§9c, `ownersFromFile`); an owner whose file carries no `NI.Lib.Icon`, and
`route: "labview"`, go through LabVIEW, and then the project must be closed. A folder adds every `.vi` under it. The layout follows the measured route, so a tree compare pairs files by
relative path:

| item | PNG |
|---|---|
| `<baseDir>\Sub\Read.vi` | `<outDir>\Sub\Read.png` |
| `<baseDir>\Foo\Foo.lvclass` | `<outDir>\Foo\Foo.lvclass.png`: the whole file name, so it cannot collide with a `Foo.vi` beside it |

With `expectedDir`, each read-back is compared with the PNG at the same relative path there, or else
with the **one** PNG of that file name anywhere under it (`AMBIGUOUS` when there are several,
`NO REFERENCE` when there is none). Statuses are the measured script's: `OK`, `DIFF` (with the
count and the first eight pixels as `(x, y) actual expected`), `SIZE`, `ERROR`.

**Compare pixels, never bytes.** LabVIEW writes a read-back as an 8-bit **palette** PNG, while a
design tool, and `lvai_set_vi_icon`'s own renderer, write truecolour. Two files holding one image
differ in nearly every byte. `Infra\PngPixels.cs` decodes colour types 0, 2, 3, 4 and 6, bit depths
1/2/4/8, all five row filters and `tRNS`, the scope of the Python script it ports. 16-bit and
interlaced files are reported as `ERROR`, not guessed at.

Up to 100 items the answer lists them all; above that, only the ones not `ok`.

## 5. `keepOwnLayer`: refresh the template, keep the VI's own layer

`lvai_set_vi_icon` sets a VI's pixels and **flattens** the icon. On one production application's
hand-made icons, where each VI carried the class banner as an `NI_Library` layer plus an own layer
of editable text, a flattening pass changed **27–36 % of every icon's pixels** and dropped the
editable text items. The next edit in LabVIEW's icon editor started from pixels.

`lvai_set_vi_icon viPath=<vi> keepOwnLayer=true [ownerPath=<.lvclass|.lvlib>]` sets no pixels. It
runs the member route of §3 for this one VI: open the owner, open the VI, `ApplyIconToVIs`, save the
VI (and the owner, which the helper always saves). An image or `line1`..`line3` together with
`keepOwnLayer` is refused (`conflictingArguments`), because they would flatten the layer it keeps.
Without `ownerPath`, the owner is the one `.lvclass`/`.lvlib` in the VI's folder or up to three above
that **lists** the VI. `noOwner` and `ownerAmbiguous` refuse rather than guess.

**Measured 2026-10-10** on the case it exists for: a class member with an `NI_Library` layer and
an own pixel layer (two layer objects, `VITS` 6 780 bytes), after the class icon was changed with
`applyToMembers` off. `ApplyIconToVIs` **replaced** the template layer and did not stack a second
one: two layer objects and 6 780 bytes after, `templateMissing` 0, 304 pixels changed (exactly the
recoloured banner), 0 pixels outside the template, codes 0, the VI executable, and no other member
in memory afterwards. A flat VI (`VITS` 146 bytes after a plain `lvai_set_vi_icon`) gets the layers
added, with a warning that there was no own layer to keep. An own layer of editable **text**, made
by hand in the icon editor, has not been run, so the answer keeps reporting the evidence on every
call:

| field | read from | expected if the layer is kept |
|---|---|---|
| `iconLayersBefore` / `iconLayersAfter` | the VI file's `VITS` block, offline | layer data present after if present before |
| `templateMissing` | the read-back against the owner's read-back | 0 |
| `pixelsChangedOutsideTemplate` | before/after read-backs, pixels where the owner's icon is white | 0, unless the template's footprint itself shrank |
| `readBackBefore`, `readBackPath` | PNGs | look at them |

`ok` needs the codes at 0, the after read-back written, `templateMissing` 0 and the layer data not
lost. `ownLayerUnchanged` is reported beside the verdict, not inside it, because a template that
covered more pixels before than now uncovers own-layer pixels and changes them legitimately.

**The layer probe** (`Infra\ViIconLayers.cs`) reads the `RSRC` block table and the `VITS` sections,
which hold tagged data uncompressed, and looks for three ASCII markers: `NI_IconEditor` (the tag),
one `Layer.lvclass` per flattened layer object, and `NI_Library` (the template layer's name). The
markers come from an offline decoder run over some 4 000 VIs of a production application without
decode errors; the flat state is 157 bytes in §1 and was 146 bytes on another VI on 2026-10-10,
so the probe looks for the markers, not for a size. It is a probe, not a parser, and it reports;
it does not decide.

## 6. Measured through the tools, and what is still open

Measured 2026-10-10 on LabVIEW 2026 Q3 (32-bit), every helper generated by the tools on first use
and run through `lvai_run_and_read_typed`, project closed:

| what | reading |
|---|---|
| `lvai_set_owner_icon` on a class, nine members, `applyToMembers` | `ok`, every open and save code 0, owner read-back 0 px, `templateMissing` 0 of 378 on every member, two layer objects and `hasTemplateLayer` on each, all members executable, 6.9 s; `git status` = the class and its members. In the `.lvclass` this first run also rewrote the `NI.LVClass.FlattenedPrivateDataCTL` line; the later runs changed only `NI.Lib.Icon` |
| the same with the project open | `projectOpen`, nothing changed |
| the same with `memberPaths` = one member | only the `.lvclass` and that member changed on disk; the others not in memory afterwards (§3) |
| a plain `.lvlib`, two member VIs | `ok`, codes 0, owner 0 px, `templateMissing` 0; only the `NI.Lib.Icon` line of the `.lvlib` changed, its nested classes and `.ctl` files untouched, 4.7 s |
| `lvai_read_icons`, nine VIs + a VI + a class + a library | 12 of 12 written, codes 0, 2.7 s; again with `expectedDir` = that output: 12 `OK`; with one expected PNG altered in 3 pixels: `DIFF` 3 px naming exactly those pixels |
| `lvai_read_icons`, 114 VIs | two helper calls (100 + 14), 114 PNGs, 20.9 s |
| missing nested `outDir` / a 292-character PNG path | created and written / `pngPathTooLong` with no LabVIEW call and no folder made |
| `keepOwnLayer` | §5 |
| a list-file path with U+00F8 / with U+0141 | read back / Error 7 and no PNG, the report line naming another path: now refused up front as `pathNotLatin1` |

Still open:

1. The apply list-file twin (`lvai_icon_apply_and_save_n_file.xml`), used above 100 members.
2. `keepOwnLayer` on an own layer of editable text made in the icon editor.

## 7. Both backends, and the owner-icon cache (2026-10-17)

**The owner's icon is read once and kept.** Reading a class's or library's icon as a PNG takes
LabVIEW - the carrier VI, `LVClass.Open` / `Library.Open`, `Get Icon`, `Save VI Icon to File` - and
the tools needed it on every call: `keepOwnLayer` once per VI, `lvai_read_icons` once per owner,
`lvai_set_owner_icon` for its own check. The user asked for it to be cached, and the fork had no
cache. `Infra/OwnerIconCache.cs` keeps the read-back PNG under
`%USERPROFILE%\.labviewmcp\cache\owner-icons\<key>.png`, where the KEY is a SHA-256 over the owner
file's own `NI.Lib.Icon` line. So:

- whether a cached PNG still describes the owner is one XML read, no LabVIEW;
- an icon changed by anyone - the IDE, `lvai_set_owner_icon`, a merge - has another key, so nothing
  stale is ever served and nothing has to be invalidated;
- two owners with identical icon data share an entry (measured: a library set to the icon a class
  already had was answered from the class's read-back);
- an owner with no `NI.Lib.Icon` line, LabVIEW's default, is not cached;
- a fresh LabVIEW read is stored, filed under the key taken AFTER the read, so the read that checks a
  `Set Icon` lands under the icon it actually read.

Every owner read reports `fromCache` and `cacheKey`; `lvai_read_icons` adds `ownersFromCache` and
takes `refreshOwnerIcons` to read through LabVIEW anyway.

**The tools on `pylabview`.** Each helper is COMPOSED and run over ActiveX; `keepOwnLayer` in
`lvai_set_vi_icon` follows the backend that call resolved. The composer lacked one invoke part,
`{LV.LVClassLibrary}` `Set Icon`, harvested from the NI-built `lvai_icon_set_class_icon.vi` (code
1292952586). The fork's resource-block reader is `RsrcMap.Blocks` now, which `ViIconLayers`
delegates to.

Measured on two fixtures, one per backend (a class with two methods, a library with one VI), the
cache emptied first, two 32x32 web-safe PNGs (A: blue banner, B: red banner):

| call | pylabview | grpc |
|---|---|---|
| class icon A, applied to two members | `ok`, owner 0 px off, `templateMissing` 0 on both | same |
| read class + library + a member, first | `ok`, 488 ms (both owners already cached: the class by the call above, the library's icon data matching it) | `ok`, 593 ms, the library read through LabVIEW |
| the same, second | `ownersFromCache: 2`, 155 ms | `ownersFromCache: 2`, 65 ms |
| the same with `refreshOwnerIcons`, compared with the cached run | 3 of 3 pixel-identical | same |
| class icon B, not applied | `ok`, owner 0 px off | same |
| `keepOwnLayer` on each member | `ok`, owner icon from the cache, `templateMissing` 0, 0 px changed outside the template | same |
| library icon A, applied to its VI | `ok`, owner check answered from the cache, `templateMissing` 0 | same |
| the members afterwards, cold | state 1, no `VICD` | state 1 |

Before the `Set Icon` part was harvested, the class icon calls answered `helperNotComposable` on
pylabview and everything else above already held - the cache included (first read 2046 ms, second
168 ms).

## 8. The default icon step (2026-10-17)

Every agent definition had an icon phase marked "do not skip", and on 2026-10-17 a class build
still shipped fifteen VIs and its Caraya suite with LabVIEW's blank icon - the report listed it
under "Not done". A step that does not change whether a VI works is the first one an agent drops.
So the producing tools draw the icon themselves now (`Tools/DefaultIcon.cs`):

| tool | parameter | derived lines |
|---|---|---|
| `lvai_generate_vi` (and every tool built on it: tests, runner, events) | `icon` | first word of the VI name, then the next two |
| `lvai_add_class_method` | `icon` key per method | class's first word, then the method name |
| `lvai_create_accessors` | `setIcons` | class's first word, READ/WRITE, the field |

`"L1|L2|L3"` sets the text, `"none"` leaves the blank icon. Words longer than five characters lose
their vowels after the first letter (`SAMPLE` -> `SMPL`). The step runs last, never gates `ok`,
strips the compiled code the icon save brings in, and ALWAYS draws: the first version skipped a
member whose class had `NI.Lib.Icon` and drew no method or accessor icon at all in the next cold
build, because NI's providers write that property into EVERY new class and the accessor wizard lays
its default as a three-layer template on each accessor - a default and a chosen class icon cannot be
told apart from the file. A flattened template is reported (`templateLayerReplaced`); a class icon is
set afterwards with `lvai_set_owner_icon applyToMembers`.
Helpers and carriers (`measureDiagram: false`) get no icon. Measured only in unit tests so far; a
live build is the acceptance test.

## 9. On pylabview the COMPOSER writes the icon (2026-12-04)

`lvai_generate_vi` on the pylabview backend no longer sets the icon through LabVIEW. It draws the
PNG BEFORE the VI exists (the same lines and colours as `lvai_set_vi_icon`, or the icon kept from
the VI being overwritten) and hands it to the composer (`aixml2vi.py --icon`), which writes it
into the file. The `icon` step then reads `composed: true`. No LabVIEW save is involved, so:

- a project PINNED to an older LabVIEW keeps its version - the icon is no longer among
  `savingStepsSkipped`, and such a VI no longer comes out with LabVIEW's blank icon;
- no compiled code comes in, and nothing has to strip it.

Measured against LabVIEW 2026's own Set VI Icon on the same 32x32 PNG: LabVIEW writes exactly
three resources - `ICON` (1 bit), `icl4` (4 bit, a resource the composer's skeleton lacks, so it is
added) and `icl8` (8 bit) - plus a new signature, and NO icon layers. Each pixel is the NEAREST
colour of LabVIEW's palette: `icl8` from the image, `icl4` and `ICON` from the `icl8` colour (not
from the image). The composer's three resources matched LabVIEW's with 0 differing pixels, and
`lvai_read_icons` read the composed icon back identical to the PNG. A transparent pixel is
written white. The composer takes a 32x32 image only.

Only the VI the icon was drawn for gets it: a helper composed in the same call under another path
does not. `openVI: true` and the class tools keep LabVIEW's route (and so did gRPC, removed
2026-12-21); `"none"` still leaves the
blank icon. A composer that does not report `icon written from ...` falls back to LabVIEW's route.
Tests: `tests/LabVIEWMCP.Tests/Infra/ComposerTidyAndIconTests.cs`.

## 9b. `lvai_set_vi_icon` and `lvai_read_icons` write and read the FILE (2026-12-05)

**`lvai_set_vi_icon` with lines or an image writes the icon into the VI with no LabVIEW** (`route:
"file"`, the default): `scripts/pylv-set-icon.py` runs the composer's `write_icon` on the extracted
VI, compiled code is stripped, the VI is rebuilt beside itself and copied over it only when its
`icl8` indices read back as written. `route: "labview"` is the helper route of §1-§8, unchanged;
`keepOwnLayer` is always LabVIEW. Measured that day on `Scale And Join.vi`, a VI kept for LabVIEW
20.0 (`C:\Temp\LVMCP_IconSet_20261205`), the same lines on two copies, one per route:

| | file route | LabVIEW route |
|---|---|---|
| `ICON`, `icl4`, `icl8` | byte-identical to the LabVIEW route's | - |
| save version | 20.0 kept, no `saveVersionCheck` | 26.0, `saveVersionCheck` `was 20.0` |
| VITS | unchanged | the `SourceOnly` tag's variant re-flattened as 26 (byte `0x20` -> `0x26`), nothing else |
| time | 0.5 s | 0.2 s with LabVIEW running and the helper cached |
| `lvai_exec_state` afterwards | `execState 1` | - |

**The icon editor's layers go, as LabVIEW removes them.** Set VI Icon REMOVES the `NI_IconEditor`
tag from the VI's `VITS` resource and keeps every other tag: measured on a probe carrying
`NI.LV.All.SourceOnly` and an injected `NI_IconEditor` (9 976 bytes, cut from DQMH's `Deposit.vi`) -
afterwards only `SourceOnly` was left. The script drops that one entry too (`iconLayersRemoved`),
so the icon editor cannot open the old layers and save them over the new icon. On `Deposit.vi`
itself: `iconLayersBefore: true`, `iconLayersAfter: false`, `user.DQMH_Event_Type` kept, the file
28 179 -> 18 307 bytes. pylabview cannot parse `VITS` on any VI read that day and extracts it raw
(u32 count, then per tag u32 length + name, u32 length + flattened variant), which is what the
script edits.

A VI LabVIEW holds in memory goes to LabVIEW's route by default (`route: "labview"`,
`fileRouteSkipped: {reason: "viInMemory"}`), because LabVIEW's next save of it would write the old
icon back over a file-route edit. `route: "file"` refuses it instead (`viInMemory`, nothing written).
Until 2026-12-06 the default refused it too. Every generator that sets a default icon while its
project holds the VI (`DefaultIcon`) then left the icon unset in silence. `lvai_create_accessors`
with the project open answered `viInMemory` for all six accessors of a probe class that day; after
the change all four icons of the rerun were set and the accessors stayed executable. A non-32x32 image is refused (`badIconImage`); the LabVIEW route
takes it and does what LabVIEW does.

**LabVIEW reads an icon in other colours than it writes.** Index 0-214 of `icl8` is the 6x6x6 cube
of FF/CC/99/66/33/00 and 255 is black, in LabVIEW and in pylabview alike (pylabview paints index 0
`F1F1F1`, LabVIEW means white). The 40 entries between are the Mac OS ramps `EE DD BB AA 88 77 55
44 22 11` of red, green, blue and grey - in pylabview, and in LabVIEW's WRITER (the composer's
nearest-colour pixels matched Set VI Icon byte for byte, §9). LabVIEW's READER - Get VI Icon,
which `lvai_read_icons` route `"labview"` and the LabVIEW route's read-back use - answers them as
web-safe pairs: `FF CC CC 99 99 66 66 33 33 00` per primary, `DD DD AA AA 77 77 44 44 11 11` for
grey. Measured with `Palette.vi`, whose `icl8` holds every index four times: 140 of 1 024 pixels
differed from the Mac table, every one in those 40 entries. The first sign was DQMH's
`Increment.vi`, 98 pixels off in greys and dark greens. So:

- `lvai_read_icons` reads a VI's icon from the file (`Infra/ViIconFile.cs`) with LabVIEW's READING
  table; the most detailed resource wins (`iconSource`: `icl8`, else `icl4`, else `ICON` - the
  last two with pylabview's tables, unmeasured: every VI read carried an `icl8`). Against LabVIEW's
  own read: 61 of 61 icons identical - 9 DQMH and layout fixtures, the 51 VIs of
  `vi.lib\Utility` (top level and `AggHandler`), `Palette.vi` - in 0.1 s against 28 s.
- the file route checks a write by its INDICES, not its colours, and writes `readBackPath` in the
  colours LabVIEW's reader shows. `quantisedPixels` counts the pixels that read back in another
  colour than the image's (nearest palette colour on writing, the web-safe pair on reading).

Fixtures and tests: `tests/LabVIEWMCP.Tests/Fixtures/icons/` (`Palette.vi`, LabVIEW's read of it
and of `Increment.vi` and `Deposit.vi`, and the VI LabVIEW set the reference icon on),
`Infra/ViIconFileTests.cs`, `Tools/ViIconFileRouteTests.cs`.

## 9c. `lvai_set_owner_icon` writes the owner FILE (2026-12-06)

**The owner's icon is written into the `.lvclass`/`.lvlib` with no LabVIEW and no project**
(`route: "file"`, the default, `Infra/OwnerIconProperty.cs`): the PNG is encoded into the
`NI.Lib.Icon` property and only that line of the file changes - so the LVVersion, a pinned save
version and everything else stay as they were. LabVIEW's route (§3) is taken when LabVIEW holds the
owner (a member VI in memory, or the active project lists it: `fileRouteSkipped: "ownerInMemory"`;
`route: "file"` refuses instead) and always with `applyToMembers`, which lays the template onto each
member as an icon-editor layer (`fileRouteSkipped: "applyToMembers"`). Until that day this tool always
re-saved the owner through LabVIEW, which upgraded a 20.0 library to 26.0 (`ownerLvVersionBefore
20008000`, `After 26008000`) and added `NI.Lib.SourceVersion`; a class also got its private data
control re-flattened.

**The property, decoded from LabVIEW's own writes** (the same PNG set through LabVIEW's route on a
class and a library, LabVIEW 2026, plus seven fixtures written by 2020 and 2026):

- the text is LabVIEW's 6-bit binary encoding - each character 0x21 + six bits, most significant
  first, the last one padded with zero bits, XML-escaped (`&amp; &lt; &gt;`), on one line. Every
  decoded fixture re-encoded to its own text, character for character;
- the bytes: the owner's LVVersion as a big-endian u32 (`20008000` -> `0x20008000`), 25 constant
  bytes (`000000020005000500000C00400001FFFFFFFF000000010001`), a u32 block length (4 + the zlib
  stream), the u32 2496, the zlib stream, four zero bytes;
- the 2496 bytes are two LabVIEW Image Data clusters: the 8-bit image (1024 indices, a 128-byte
  mask, 256 colours: the Mac OS table with index 0 WHITE, not pylabview's `F1F1F1`) and the 1-bit
  image (128 bytes, the same mask, colours `00FFFFFF 00000000`); rectangle 0 0 32 32 each.

**What is LabVIEW's and what is ours**, measured on four PNGs on LabVIEW's route
(`C:\Temp\LVMCP_OwnerIcon_20261206`: web-safe blocks with an off-cube ramp, two of 1 024 random
colours, an alpha ramp):

| | LabVIEW's Set Icon | the file route |
|---|---|---|
| web-safe colour | its cube index | the same |
| off-cube colour | NOT the nearest colour for 3-4 % of random colours | the nearest colour of the table (Euclidean), as `write_icon` does for a VI |
| mask | alpha >= 14 AND not white (alpha 13 out, an opaque `FFFFFF` out: white is a template's transparent colour) | the same - identical masks on all four PNGs |
| partly transparent pixel | laid over white | the same |
| 1-bit image | a rule not found | luminance (0.299 R + 0.587 G + 0.114 B) of the stored colour below 128 is black |
| zlib stream | its own | .NET's - LabVIEW reads either |

No metric reproduced LabVIEW's off-cube choice: Euclidean, Manhattan, Chebyshev, weighted, the
reading table of §9b, 3- to 5-bit inverse tables, and Floyd-Steinberg, Atkinson, Sierra and ordered
dithers all left 38 to 1 300 of 3 072 pixels different. The 1-bit image is no function of the 8-bit
index (39 indices carried both values) and no threshold of the source colour. Both are written down
here so nobody looks for them in the encoder; neither matters to what LabVIEW shows, which is the
8-bit image.

**Verified through LabVIEW** on copies of the class and the library: `lvai_read_icons` (LabVIEW's
Get Icon, `refreshOwnerIcons`) answered every one of the four file-route icons pixel-identical to
the route's own read-back PNG; the 20.0 library stayed 20008000; the class member `Read Purchase
Price.vi` loaded executable; with that member opened, `route: "file"` refused with `ownerInMemory`.
The file route checks its write by decoding the property back (indices and mask as encoded) and
writes `ownerIcon.readBackPng` in the colours of LabVIEW's reader.

Fixtures and tests: `tests/LabVIEWMCP.Tests/Fixtures/owner-icon/` (`Tool before.lvclass`, LabVIEW's
writes of `test.png` and `alpha.png` into it, the 20.0 `GH_Render 20.lvlib`),
`Infra/OwnerIconPropertyTests.cs`.

**`lvai_read_icons` reads an owner's icon from the file too** (`route: "file"`, the default;
`ownersFromFile` counts them): the property is decoded and drawn with LabVIEW's reading table, a
pixel outside the mask white. Against LabVIEW's own Get Icon (`route: "labview"`,
`refreshOwnerIcons`) on 11 owners - nine classes and libraries from the fixtures, most of them
drawn in the icon editor with white inside their masks, and two written by LabVIEW from a PNG -
10 were pixel-identical. The eleventh, the fixture `Tool.lvclass`, came back from LabVIEW with the
icon of ANOTHER `Tool.lvclass`, a probe copy LabVIEW held in memory: LabVIEW's read answers the
class of that name in memory, not the file named, and the file route read the file. A class or
library with no `NI.Lib.Icon` still goes to LabVIEW (a warning names it). Fixtures:
`owner-icon/Flathead-labview.png`, `owner-icon/Weather Monitor Views-labview.png`.
