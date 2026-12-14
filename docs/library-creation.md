# Creating a library, and listing a VI at target level

Two gaps the IconDemo build of 2026-10-17 had to close by hand: no tool created a `.lvlib` (the
library was written as XML and listed in the `.lvproj` by hand), and `lvai_add_vis_to_project`
could only put a VI into a folder, so a VI meant to sit directly under My Computer was listed by
hand too. Both are tools now. The colleague's fork had neither.

## 1. `lvai_create_library`

NI's route is two VI Server methods, the pair NI's own AddActor provider uses and
`scripts/lvai_create_actor_library.xml` already drove: `{LV.Application}` `Library.Create` in the
ACTIVE project's application instance, then `{LV.Library}` `Save` with the path. The helper is
`scripts/lvai_create_library.xml`; it reads the saved `Path` back and closes the library
reference, because a leaked provider refnum kept a new class in memory past the project close
(`lvclass-creation.md`).

The tool's order follows the open/closed rule in CLAUDE.md - NI's API writes with the project
open, our own file edits need it closed:

1. checks with no LabVIEW: an absolute `.lvlib` path that does NOT exist (an existing one is
   refused, never overwritten), the project file, the description's Windows-1252 text, the
   members' JSON;
2. opens the project and makes it active;
3. `Library.Create` + `Save`;
4. the description through `lvai_set_class_description` (`checkUnsaved=false` - a library made in
   this call has nobody's work in it);
5. closes the project and writes `<Item Type="Library">` at target level, once;
6. the members through `lvai_add_to_library` (NI's `AddItem`, which relinks the callers that are
   LOADED - and the tool loads and saves the others first, §6), then closes again and takes out
   any member entry left loose at target level;
7. verifies from the files: the `.lvlib` is a `<Library>`, its description and members read back,
   the project lists it.

The icon stays a separate call, `lvai_set_owner_icon` with the project closed (`class-icons.md`).

**A typedef `.ctl` is an item of type `VI`**, derived from the extension like `.vi` (since
2026-11-30). Until then `lvai_create_library` with `Mode.ctl` and `Sample.ctl` in `itemsJson`
created the library and answered `ok: false`, `typeNotDerivable`, with no member added; the same
items through `lvai_add_to_library` with `"type":"VI"` were added, the `.lvlib` read
`<Item Name="Mode.ctl" Type="VI" .../>`, and `Sample.ctl`'s nested Mode element relinked to
`Shared.lvlib:Mode.ctl` (the week test, `C:	emp\LVMCP_Wochentest_2026-11-30`).

## 2. `lvai_add_vis_to_project targetLevel=true`

Without it every VI goes into a folder, deliberately: an entry at target level is also what
LabVIEW's own save writes for a VI it adopts, so the tool moves a requested VI OUT of target level
into the folder. `targetLevel: true` is the caller saying target level is meant: the VIs are
inserted before `Dependencies`, nothing is moved, a VI already listed anywhere is not listed again,
and the answer says `targetLevel: true` and `Listed at target level.` An empty `folderName` is
still refused rather than read as target level.

## 3. Measured 2026-10-17, both backends

The same call list on pylabview and grpc, each in a fresh project with two generated VIs
(`Double It.vi`, `Triple It.vi`):

| step | pylabview | grpc |
|---|---|---|
| `lvai_add_vis_to_project targetLevel` | `added: 2`, both directly under My Computer | same |
| the same again | `added: 0`, nothing moved | same |
| `lvai_create_library` with description and both VIs | `ok`, library created over ActiveX, description and 2 members read back, project lists it | `ok`, the same through NI's service |
| the same library again | `libraryExists` | same |
| the members afterwards | `execState 1`, `Double It(21)` = 42, no `VICD` | same |

The loose VI entries were already gone after the members were added: LabVIEW's own save dropped
them once they belonged through the library, so `looseEntriesRemoved` was empty both times.

**A fixture difference found on the way, not a defect of these tools**: a `<FreeLabel _name="c">`
composed without complaint on pylabview and was refused by NI's schema on grpc (`attribute '_name'
is not declared for element 'FreeLabel'`). The composer is more lenient than `ValidateAIXML` about
undeclared attributes; an AIXML document meant for both backends is only proven by grpc.

## 4. Access scope and virtual folders (2026-11-11)

The user's rule of 2026-11-11: two or more related NEW VIs go into one new library, its VIs in
virtual folders named for their function, and a subVI that only the library's own VIs call is
PRIVATE. Existing code is not moved into or out of a library unasked.

- **Scope through NI's API, not the file.** `{LV.Library}` `Set Source Scope` takes the item as
  `SourceRef` and NI's `LibraryItemScopeEnum` as `Scope` (1 Public, 2 Private) - the spelling NI's
  own export writes; ValidateAIXML accepted three guessed method names and four guessed parameter
  names alike, by position, so only the export settles it. `lvai_add_to_library` `scope: "private"`
  sets it on each new item and verifies `NI.LibItem.Scope` 2 in the saved `.lvlib`
  (`verify.scopeWrong`). Measured on `experiments\library-2026-11-11`: `Internal Helper.vi` came out
  with the property, `Public Api.vi` (no scope asked) without.
- **Folders** come from `lvai_move_to_folder`, which handles a plain `.lvlib` and creates the folder
  at the root - `lvai_add_to_library`'s `folder` refuses one that does not exist yet.
- After both, `lvai_exec_state` over the members: membership changes every member's qualified name.

## 5. Regenerating a library member keeps it a member (2026-11-21)

**The symptom.** An agent regenerated `Sample Logger.vi`, the public member of
`Sample Logger.lvlib` that calls the library-private `Process Command.vi`, from AIXML whose
`<VI _name>` was the bare `Sample Logger.vi`. The composer wrote the file with NO `LIBN` block: it
was no longer a member, LabVIEW refused its call ("This VI cannot access the referenced item in
private scope") and it read execState 0. The agent put `Sample Logger.lvlib\3ASample Logger.vi` in
`_name` by hand. Reproduced on copies of the application folder with the composer alone: bare name,
no `LIBN`, execState 0; qualified name, `LIBN` written, execState 1.

**The rule, on the pylabview backend** (`LibraryMembership`, in the convert step every
`lvai_generate_vi` goes through): before composing onto an EXISTING file, the owners that file names
for itself (its `LIBN` block) decide the name -

- a bare `_name` is qualified with them, in a copy of the document - the caller's AIXML is not
  edited - and the answer says so under `libraryMembership` (`nameRewritten`, `composedAs`);
- a `_name` already qualified with the same owners is left alone;
- a `_name` qualified with OTHER owners is refused as `libraryOwnerMismatch`: moving a VI between
  libraries is `lvai_add_to_library`'s job;
- a loose file, a new path and a CLASS member (an owner chain with a `.lvclass` in it) change
  nothing - the class tools give their members their class themselves.

`LibraryMembershipTests`. The grpc route is unchanged and was not measured for this.

## 6. Callers outside the items relink only while loaded (2026-11-23)

**Symptom.** A cold build put `Sensor.lvclass` into `ChangeTests.lvlib` after its Caraya tests were
written. `lvai_create_library` answered `ok`, `Main.vi` (an item too) and every class member read
`execState 1` - and all four test VIs were eBad: `Missing subVI Sensor.lvclass:Add Reading.vi`, and
each class constant `Refers to a missing LabVIEW class`. The test VIs sat in the project's `Tests`
folder, not in the library, and were not loaded when the class was added.

**Measured on a two-file reproduction** (now the fixture `Fixtures/library-relink`):

| item added | caller outside it | caller loaded during the add | caller afterwards, read cold |
|---|---|---|---|
| `Cls.lvclass` (static member `Touch.vi`) | `C.vi`: class constant into `Cls.lvclass:Touch.vi` | no | eBad, the two errors above |
| `Cls.lvclass` | `C.vi` | yes, then saved | execState 1 |
| `A.vi` (plain VI) | `B.vi` calls `A.vi` | no | execState 1 |

So `Save All This Library.vi` relinks what LabVIEW holds in memory. A plain VI's caller found the
renamed `Lib.lvlib:A.vi` at its path anyway; a class's qualified name did not resolve. A relink
also sets no Mods bit, so the caller is saved because it is LISTED, not because it looks modified
(`lvai_save_modified_vis` saves every listed path).

**What the tool does now** (`relinkCallers`, default true): before the first `AddItem` it scans
every `.vi`/`.vim` under the project folder, and every one the project lists elsewhere, for link
records that POINT AT an item's path - for a class item also at each member VI's - leaving out the
items and the class's own members (`LibraryTools.OutsideCallers` over `CallerScan`). The path is
read from each link's `PTH0` record (`ViFile.LinkedPaths`): a relative path against the caller FILE
treated as a directory, so the fixture's `B.vi` links `['', 'A.vi']` and `C.vi`
`['', 'Cls', 'Touch.vi']`. A caller is then sorted three ways, and only the first is ever touched:

| `callers.` | what it is | what happens |
|---|---|---|
| `found` | listed by the project (outside Dependencies and Build Specifications; members of its own libraries and classes count) | opened through the active project, relinked by the add, saved: `saved` / `notSaved` |
| `notInProject` | calls an item, the project does not list it | reported, never opened or saved - it keeps the old link |
| `protected` | calls an item and lies in `vi.lib`, `instr.lib`, `user.lib` or `LVAddons` | reported, never opened or saved |

**A `notInProject` caller of a CLASS item is BROKEN after the add, and is named at the TOP of the
answer** as `callersLeftBroken` (since 2026-12-11; `lvai_create_library` lifts it out of its
`addMembers` step). Measured in the ATM build of that day (`docs/cold-build-atm-pc-oo-1.md`):
`lvai_create_library` put two classes and nine plain VIs into `ATM.lvlib` on LabVIEW's route, the
Caraya test VIs were not listed yet, and the answer was `ok: true` with them only under
`callers.notInProject`. Afterwards 8 test VIs calling class members read eBad ("Missing subVI
Account Store.lvclass:Initialize.vi", "Refers to a missing LabVIEW class"), while the 2 calling
only the plain VIs (`Build ATM Message.vi`, `Get Menu.vi`) loaded executable - LabVIEW finds a plain
VI by its path and relinks it on load, a class member it does not. They were repaired by
regenerating them with `ATM.lvlib:Account Store.lvclass:<M>.vi` (4.8 min). The field is
report-only: `ok` stays the add's own answer. The cure is the order: list every VI that must keep
working, tests included, BEFORE the add. Until 2026-12-11 the answer carried only
`notInProjectNote` inside `callers`, and the orchestrator read the top level.

**A stop part-way still saves the callers** (since 2026-12-11, ATM run 4,
`docs/cold-build-atm-pc-oo-4.md` §3.1). `lvai_create_library` with nine items added the two classes
and two VIs, then AddItem answered 56003 on the fifth, and the call returned before its caller
save: the 12 test VIs it had opened were never saved, and the 7 that call class methods read eBad,
with nothing in the answer to say so. Now a stop inside the add loop (a library error or a helper
refusal) saves the opened callers when at least one item went in, carries `callers` and
`callersLeftBroken` as a finished add does, and names any caller it could not save at the TOP as
`callersLeftUnrelinked` (`lvai_create_library` lifts it out of its `addMembers` step). NOT measured
against a live 56003: that the save after a stop relinks the callers of the items already added
rests on the per-item `Save All This Library` relinking loaded callers, as on the normal path.

A caller that does not open stops the call before anything is added (`callerOpenFailed`); one that
is not saved makes `ok` false. `listCallersOnly: true` (with `projectPath`) answers the three lists
from the files and stops: nothing added, LabVIEW not touched.

**Until 2026-11-28 the scan matched FILE NAMES** (`ViFile.Links`) over the whole folder tree, and
this section said "a same-named file elsewhere costs one load and one save, never a missed caller".
Issue #163 measured what that save is: a 51-VI driver whose API VIs carry the vendor driver's names
(`Initialize.vi`), with the vendor's copy under the project folder. Adding 41 VIs ran 6 minutes,
opening the vendor's VIs (and, through their links, the vendor's LVAddon) to SAVE them at the end -
about 2 000 vendor VIs rewritten in LabVIEW 2026; LabVIEW was killed first. Reproduced from the
fixture files as `ASameNamedVendorCopyIsNoCaller`: `A.vi` and `B.vi` copied into `Vendor\`, where
`Vendor\B.vi` links its OWN `A.vi` - the name scan returned both `B.vi`s, the path scan only the
project's.

## 7. `lvai_remove_from_library` (taken from the JorgenSteen fork, measured here 2026-11-27)

The opposite of `lvai_add_to_library`: each VI is disconnected through NI's `{LV.VI}`
`DisconnectFromLibrary` and saved with the project open and active, then the project is closed and
the VI's `<Item>` is taken out of the `.lvlib` file, because LabVIEW's own library save keeps
listing a disconnected VI. The verdict comes from the files: `verify.stillClaimsLibrary` (the VI's
own LIBN) and `verify.stillListed` (the `.lvlib`) must both be empty.

Measured on LabVIEW 2026 (26.3.1, 32-bit), pylabview backend, on a copy of a three-member library
(`Tank Main.vi` calling the private members `Scale Level.vi` and `Level Alarm.vi`):

| removed | result |
|---|---|
| `Tank Main.vi`, which nothing calls | `ok` true in 3.6 s; both verify lists empty; the project closed with `projectRewrite.changed` false; no dialog |
| `Level Alarm.vi`, which `Tank Main.vi` calls | the caller was left modified in memory and the helper's close raised the modal "Save changes before closing?" (`Tank Fill.lvlib:Tank Main.vi has unsaved changes`). The call waited 601 s behind it, `removed` was empty and the `.lvlib` unchanged. The dialog was answered by hand with Don't Save |

So a VI that another file under the project's folder calls is refused from the files, before
LabVIEW (`hasCallers`, each caller named, 0.1 s on the second case, nothing changed), unless the
caller leaves in the same call. The fork's description said such a caller "relinks to it as a
loose VI"; that was not what the second row showed. What it gives up: a called VI cannot be taken
out alone, and the caller search is by file name (`InPlaceEditTools.Callers`), so a same-named VI
elsewhere under the folder blocks too. Not measured: removing a caller and its callee in one call.

**Added 2026-11-27 after the DosingLine run**, where the class agent took `Litres To Gallons.vi` out
of `Dosing Line.lvlib` and was refused for `Format Flow.vi` (called by `Dosing Main.vi`):

- `hasCallers` names each caller's library or class (`callerOwners`, from its LIBN) and lists the
  callers in the SAME library (`callersInThisLibrary`): taking those out too changes the library's
  own API, which is the user's decision. The agent had read the membership from the `.lvlib` itself.
- `projectFolder` lists the removed VI in a project folder in the same call; it was listed at target
  level and moved with a second `lvai_add_vis_to_project`.
- A library FOLDER the removal leaves empty is removed with it (`emptyFoldersRemoved`, default on;
  a folder empty before is kept). The library kept an empty `API` folder, and no tool could remove
  one. The removal is a text edit of the `.lvlib` with the project closed, like the item's.
- **A VI that calls PRIVATE members is refused** (`callsPrivateMembers`, the private callees named per
  VI). Measured the same day on a copy of the project: `Dosing Main.vi`, which calls the three
  private helpers, left the library with `ok` true and then read eBad - "This VI cannot access the
  referenced item in private scope" for each helper. `hasCallers` looks at who calls the leaving VI;
  this looks at what the leaving VI calls.
- **A caller leaving WITH its callees is refused too** (`hasCallers` counts it since this day; the
  text above said "unless the caller leaves in the same call" and "Not measured: removing a caller
  and its callee in one call"). Measured on the copy, `Dosing Main.vi` with its three helpers:
  caller first, every step answered ok and the caller read eBad - "Missing subVI
  Dosing Line.lvlib:Scale Flow.vi", it kept the qualified names; callees first, the caller was
  modified in memory and LabVIEW raised the modal "Save changes before closing?" (answered by
  hand with Don't Save). No order is safe, so such a group stays in the library until a route
  that relinks the caller is measured.

## 8. `lvai_add_to_library` in the FILE (2026-12-06)

**`lvai_add_to_library` writes the membership into the files with no LabVIEW by default** when
every item is a `.vi` or `.ctl` and `projectPath` names the project. In three cases it takes the
route of §6 instead, answering `route: "labview"` and `fileRouteSkipped`:
- an item is a class (`itemType`): a class joining a library renames every member, and that is not
  measured in the files;
- there is no `projectPath` (`noProjectPath`): the callers are found under the project's folder;
- LabVIEW holds the library or any file the add changes (`ownerInMemory`, `viInMemory`).

**A library under an AUTO-POPULATING folder of the active project is held** (issue #199,
2026-12-11). Such a folder is one `<Item Type="Folder" URL="…">` with `NI.DISK` true and no
children in the file, and LabVIEW loads every library below it, subfolders included, without
loading its VIs. The guard compared only named items' URLs, so it took the file route; LabVIEW's
next save of the library - the next add on LabVIEW's route - wrote its own copy back and the
file-route member was gone, its VI broken ("claims to be part of a library, but that library does
not claim to own this VI"). Reported on LabVIEW 2025 Q3 with `Repro.lvproj` (folder) against
`Listed.lvproj` (the library named): only the second answered `ownerInMemory`. The guard
(`OwnerMemoryGuard.Lists`, shared by every owner file route) now counts such a folder. And
LabVIEW's route answers `verify.lostItems`: items the `.lvlib` had before the call and lacks after
it, with `ok: false` - the reading that would have named the loss.
Measured the same day on LabVIEW 2026 (`C:\Temp\LVMCP_Issue199_20261211`, `RESULTS.md`): with the
library directly in the folder and two levels below it, the default route went to LabVIEW and
kept every member through the close; `route: "file"` of set_class_description, move_to_folder,
set_owner_icon and remove_from_library refused it. The file route's output copied under a library
LabVIEW had loaded, then an add on LabVIEW's route, lost the item again - and answered
`lostItems: ["B.vi"]`, `ok: false`; adding it again repaired it. A CLASS in such a folder was never
affected: LabVIEW loads its private data control with the project, and the guard's first check
(the paths LabVIEW holds) names it.

`route: "file"` refuses those cases (`fileRouteRefused`); `route: "labview"` is the old route. Until
that day §6 was the only route: it needed the project active, opened every caller, saved in the
running version, and left the items' own `.lvproj` entries for the caller to remove.

**What LabVIEW writes on the add**, read off a probe that day (`C:\Temp\LVMCP_AddLib_20261206`,
before it in `…\LVMCP_AddLib_20261206.before`). `Lib.lvlib` was created by `lvai_create_library`
with `Inner.vi` as its member. Then `Mode.ctl` (a typedef enum) and `Helper.vi` were added through
LabVIEW's route, and the project was closed. `Inner.vi` and `Use.vi` both call `Helper.vi` and use
`Mode.ctl`; `Use.vi` stays outside the library. The edits are the ones a CLASS gets
(`docs/lvclass-creation.md` §10g), with the library's name in place of the class's:
- **The `.lvlib`** gets a bare `<Item Name="Helper.vi" Type="VI" URL="../../Helper.vi"/>` per file,
  in name order. A private item carries `NI.LibItem.Scope` 2 as its one property (§4).
- **Each added file** gets a `LIBN` block naming `Lib.lvlib`, plus a `VILB` link to the library
  file. The file route writes that link too since 2026-12-07; until then it did not, and a private
  scope was not enforced without it (§8b).
- **Every typedef of `Mode.ctl`** gets the labels `[Lib.lvlib, Mode.ctl]`, in all four files.
- **`Use.vi`, outside the library**, gets `[Lib.lvlib, Helper.vi]` / `[Lib.lvlib, Mode.ctl]` in its
  link records. Its `TDCC` and `IUVI` also get a library path `["", "Lib", "Lib.lvlib"]`.
- **`Inner.vi`, a member**, keeps the bare names. Only its typedef labels change.
- **The project close** drops the items' own entries.

**The route** is the class's, shared as `OwnerMembershipFileRoute`:
- The callers are the scan of §6, `found` and `notInProject` alike. In the files both can be
  rewritten, where LabVIEW's route relinks only what the project loads. A `protected` caller is
  never written, and `relinkCallers: false` rewrites no caller.
- The answer has `callersRewritten`, `membersRelabelled`, `projectEntriesDropped` and
  `projectFoldersRemoved` (a project folder the drop emptied, §10).
  `projectEntriesToRemove` names any item the project still lists on its own (one in a project
  folder, for example).

| | file route | LabVIEW route |
|---|---|---|
| owner, link names and paths, typedef labels in the four files | equal to LabVIEW's (`AddToLibraryFileRouteTests`) | - |
| `Lib.lvlib` and `P.lvproj` afterwards | byte for byte LabVIEW's | - |
| loaded afterwards | the four files executable; `Use.vi` ran (`Mode` = Voltage -> 1); members listed as `Lib.lvlib:Helper.vi`, `Lib.lvlib:Mode.ctl` | the three VIs executable |
| project closed afterwards | `projectRewrite.changed` false | drops the entries on close |
| time | 1.1 s | needs the project active and the callers opened |

Not measured: `lvai_create_library` with `itemsJson`. That call closes the project before the add,
so the add now takes the file route there too.
Fixtures: `tests/LabVIEWMCP.Tests/Fixtures/add-to-library/` (`before` and `labview`).

An owner that itself sits inside a library is named by the whole chain, outermost first, in `LIBN`
and in every qualified name (`Lab.lvlib`, `Rack.lvclass`). The route reads the chain from the
owner files (2026-12-07; it wrote the owner alone until then, `lvclass-creation.md` §10g).

### 8a. A link between two members is saved RELATIVE: `LinkSaveFlag 2` (2026-12-07)

**The symptom.** The ATM AF cold build (`docs/cold-build-atm-af-cold-1.md` §3.3) put 19 composed
VIs into `ATM.lvlib`: `lvai_create_library` with `itemsJson`, then `add_to_library`
`scope: "private"`, both on the file route. Every member read `execState 1`, through the project
and loaded alone. The Caraya runner, which calls the members from test VIs outside the library,
stopped with `Error 7, Bad Linkage "…\Test Update Balance.vi"`. It ran only after LabVIEW had
re-saved the members.

**What LabVIEW writes.** The flag of a link record was missing from what §8 listed:
- **A member's link to another member** keeps its bare name (`Helper.vi`), and its records (`VIVI`,
  `IUVI`, `VICC`, `TDCC`) get `LinkSaveFlag 2`. With 2 the name is RELATIVE to the file's own
  qualified name, so `Lib.lvlib:Inner.vi` reads `Helper.vi` as `Lib.lvlib:Helper.vi`.
- **This holds for a class as well.** In the fixture saves of that day, `Inner.vi` went from 0 to 2
  in `add-to-library/labview`, and `Helper.vi` reads 2 in both `add-to-library/labview` and
  `add-to-class/labview`.
- **The route wrote 0.** It left the bare name, so the name was ABSOLUTE and named a loose VI that
  no longer exists.
- **The comparison missed it.** The test compared names, library paths and labels, but not the flag.

**The route now:** `scripts/pylv-add-to-class.py` sets 2 on every record of a member that points at
an item or at a member the owner already had (`members` in its spec), where the name is bare and
the flag is 0, and answers `siblingLinks`. A QUALIFIED name keeps or gets 0: in a removal (§9) the
leaving VI's links to the members that stay get the owner prefixed and go back to 0, because 2
would read them relative to a loose file's name. That is the case in which LabVIEW died on load
(`aixml2vi.py`, the call composer, t50_call 2026-10-11). The tests compare the flag now
(`AddToLibraryFileRouteTests`, `AddToClassFileRouteTests`, `RemoveFromLibraryFileRouteTests`).

**A/B on a copy of the AF build** (`C:\Temp\LVMCP_LinkFlag_AF`, LabVIEW restarted before each run):

| state of the 44 sibling link records in the 19 members | Caraya runner |
|---|---|
| set back to 0, `VILinkField4` 1, as the route left them | `Error 7, Bad Linkage "…\Test Update Balance.vi"`, no report |
| then through the corrected script, with no LabVIEW save | 59/59 |

`VILinkField4` was 2 on the `VIVI` records after LabVIEW's re-save and 1 after its add (the fixture).
The script leaves it, and both runs above read 1.

### 8b. A private scope needs the member's `VILB` link (2026-12-07, issue #184)

**The symptom** (reported in issue #184 on LabVIEW 2025, reproduced here on 2026). A helper put into
a library with `scope: "private"` on the file route stayed callable from a VI outside the library:
the caller read `execState 1`. The same add on LabVIEW's route broke that caller with "This VI
cannot access the referenced item in private scope". The answer was `ok` and `verified`, and every
member was executable, so nothing showed it. A source-only member that nobody edits is never saved
again, so the scope stayed open for good.

**The cause.** The `.lvlib` (`NI.LibItem.Scope` 2) and the member's `LIBN` were LabVIEW's. Only the
member's `VILB` link to the library file was missing, and §8 had left it to LabVIEW's next save.
LabVIEW enforces the scope only when that link is there.

**What the route writes now.** `scripts/pylv-add-to-class.py` writes the record as LabVIEW saved it
in the fixtures: `VILB`, `LinkSaveFlag` 2, an empty `LinkSaveQualName`, a `LinkSavePathRef` with the
owner's path relative to the file (`["", "Lib", "Lib.lvlib"]`), as the FIRST record of the file's
own list (`LVIN` for a VI, `LVCC` for a `.ctl`). It is equal to LabVIEW's for `Helper.vi` and
`Mode.ctl` in both fixtures, library and class, and the file-route tests now compare it. The script
answers `vilb` per file.

**First, not last** (2026-12-14). Until that day the record went LAST. The fixtures could not tell
the two apart: their lists hold the `VILB` alone. Counted over 600 randomly drawn VIs of LabVIEW
2026's `vi.lib` (a pylabview extract of each), a list that holds the `VILB` beside other records
has it first in 399 of 425, last in 20 (after `VIVI`s, e.g. `PID Gain Schedule.vi`:
`VIVI VIVI VILB`) and in the middle in 6. An outside report on LabVIEW 2025 saw *Add > File...* write `VIPI VILB VICC` and the
next save `VILB VIPI VICC`, and a list in its order load unbroken; whether LabVIEW cares where the
record sits was not measured there or here. The route now writes LabVIEW's most frequent form.
Checked that day with the branch build (`scripts/mcp_drive.py`, probe
`C:\Temp\LVMCP_VilbFirst2_20261214`, a copy of §8b's): `HelperD.vi`, which calls `Inner.vi` and so
holds a `VIVI`, added to `FA.lvlib` with `scope: "private"` on the file route, came out with
`VILB` then `VIVI` in its list and stayed executable, and `CallerD.vi` outside the library was
broken with "This VI cannot access the referenced item in private scope" - the scope is enforced
with the record first.

| probe `C:\Temp\LVMCP_Issue184_20261207`, LabVIEW 2026 | caller outside the library |
|---|---|
| `HelperA.vi` private on the file route as it was, no `VILB` | executable (`execState 1`) - the bug |
| `HelperB.vi` the same, then given the `VILB` record above, nothing else changed | broken: "This VI cannot access the referenced item in private scope" |

Both members stayed executable. Not measured: a private CLASS member on the file route
(`lvai_add_to_class` runs the same script, so it gets the record too).

### 8c. LabVIEW's order of items: folders before files, digits as numbers (2026-12-14)

The file routes (`lvai_add_to_library`, `lvai_add_to_class`, `lvai_move_to_folder`;
`OwnerXmlEdit.InsertSorted`) put a new item where LabVIEW's save puts it. Until that day they
compared names case-insensitively and ordinally, which upper-cases, and ignored the kind of item.

**Measured** on the `.lvlib` and `.lvclass` files LabVIEW 2026 ships in `vi.lib` (1 382 containers
of two or more items and no `NI.SortType` 3; census script in that day's session, not shipped):
- a folder (an item with no `URL`) comes before every file in all 1 382;
- in 6 containers a case-insensitive ordinal order and "a run of digits as one number" disagree,
  and LabVIEW's file follows the second in all 6: `Assert 8-bit.vim` before `Assert 16-bit.vim`
  (`NI_Bit Manipulation.lvlib`), `Get I8.vi` before `Get I16.vi` (`JSONtext.lvlib`),
  `Async Write Ref I32.vi` before `Async Write Ref I64.vi` (`High Speed File Handle.lvclass`).
  The ordinal compare filed `Get I16.vi` first, and the item's place differed from LabVIEW's.

The rule (`LabViewNameOrder`): a `Friends List` first, then folders, then files; within each run,
character by character, LOWERCASED, so `_` comes before every letter, and a run of digits
compared as one number. Under `NI.SortType` 3 the author's order stands, and a new item goes
last. The rule came from an outside report made on LabVIEW 2025 (1 294 of 1 296 containers there);
the 2026 numbers above are our own. 443 of the 1 382 follow neither order; why was not read, so
neither rule is a check for a whole existing file.

## 9. `lvai_remove_from_library` in the FILE (2026-12-06)

**`lvai_remove_from_library` writes the removal into the files with no LabVIEW by default.** If
LabVIEW holds the library or a VI it removes (`ownerInMemory`, `viInMemory`), it takes the route of
§7 instead, answering `route: "labview"` and `fileRouteSkipped`. `route: "file"` refuses that case
instead (`fileRouteRefused`); `route: "labview"` is the old route. The refusals of §7 (`hasCallers`,
`callsPrivateMembers`, a VI the library does not list) stay where they were, before either route.
So a removal changes nothing but the leaving VIs, the `.lvlib` and the project listing.

**What LabVIEW's disconnect and save write**, read off a probe that day
(`C:\Temp\LVMCP_RmLib_20261206`, before it in `…\LVMCP_RmLib_20261206.before`). The library was
§8's after its file-route add: `Helper.vi`, `Inner.vi` and `Mode.ctl` in `Lib.lvlib`, and `Use.vi`
outside. `Inner.vi` was removed through LabVIEW's route. Only `Inner.vi` and the `.lvlib` changed;
`Helper.vi`, `Mode.ctl` and `Use.vi` kept every byte. In `Inner.vi`:
- **the `LIBN` block and the `VILB` link** are gone;
- **its links to the members that stay** get the library in their qualified name
  (`[Lib.lvlib, Helper.vi]`, `[Lib.lvlib, Mode.ctl]`), in `VIVI`/`VICC`/`TDCC`/`IUVI`. Their
  library path (`VILSPathRef`) stays `ZeroFill`. This differs from a caller relinked by an ADD
  (§8), which got the path to the library file;
- **its typedef labels** of `Mode.ctl` stay `[Lib.lvlib, Mode.ctl]`, because `Mode.ctl` stays;
- **`VILinkField4`** went from 1 to 2 on the two qualified `VIVI`/`VICC` records. What the field
  means is not known. The file route leaves it, and the VI loads and runs with 1.

**The route** (`LibraryTools.RemoveInFileAsync`): each leaving VI goes through
`scripts/pylv-add-to-class.py` in its removal mode (`removeLibn`, the members that stay as `items`,
`libraryPath: false`). A leaving `.ctl` also drops the library's label on its own typedef. Then:
- each VI is rebuilt with its compiled code stripped;
- the `.lvlib` gets the text edit of §7, emptied folders included;
- everything is verified from the files and put back on a mismatch;
- `keepInProject` lists the VIs as before.

| | file route | LabVIEW route |
|---|---|---|
| `Inner.vi`'s owner, link names and paths, VILB, typedef labels | equal to LabVIEW's (`RemoveFromLibraryFileRouteTests`) | - |
| `Lib.lvlib` afterwards | byte for byte LabVIEW's | - |
| loaded afterwards | the three VIs executable; `Inner.vi` loose, ran (`Mode` = Current -> 2); `Helper.vi`, `Mode.ctl` still `Lib.lvlib:` | the three VIs executable |
| time | 0.9 s, with the project listing | opens, disconnects, saves, closes |

The project listing is the same `lvai_add_vis_to_project` call on both routes. It appends
`Inner.vi` after the other entries, and LabVIEW's next close sorts it into name order
(`projectRewrite.changed` true, nothing else changed).
Fixtures: `tests/LabVIEWMCP.Tests/Fixtures/remove-from-library/`.

## 10. Three findings of the ATM P/C OO run 2 (2026-12-11, `docs/cold-build-atm-pc-oo-2.md` §3)

**A same-named library in ANOTHER open project: 56003, now refused before anything.** The second
build of an application ran in a LabVIEW that still had the first build's project open, unsaved and
not active. It held its own `ATM.lvlib`. `lvai_create_library` created the new, empty `ATM.lvlib`
and listed it; then AddItem of the first CLASS answered `Error 56003` with no cause, and the empty
library stayed behind. With that project closed by hand, the same call went through unchanged.
Neither `lvai_vis_in_memory` (`noActiveProject`) nor `lvai_close_active_project` (1055) reaches a
project that is not active.
- Since then `lvai_create_library` and LabVIEW's route of `lvai_add_to_library` read the open
  projects from OUTSIDE (`OpenProjects`): Project Explorer window titles, resolved to paths through
  `RecentFiles.projectPathList` in LabVIEW's INI (read only).
- Another open project listing a library of the same FILE NAME at another path is refused as
  `sameNamedLibraryOpen`, naming it, before LabVIEW is touched.
- An open project the recent list does not resolve is not refused; a 56003 answer still lists it
  under `otherOpenProjects` with the cause in its note.
- VI Server has no list of open projects (the catalogue has none), hence the window titles.

**A folder two library calls empty TOGETHER is removed by the close sweep.** The house rule adds
a library's API and its private subVIs in two calls. A `SubVIs` folder holding both was emptied
only by the pair, and `ProjectFolderLedger` recorded a folder only when ONE call took all its
entries - so the sweep left it. The ledger now counts every item the library calls of this server
took over in the project, until the next close sweep.

**...and the FILE route removes a folder it empties itself** (run 3, 2026-12-11). The ledger above
covers LabVIEW's route only: it records at the call and removes at the close sweep, and only
LabVIEW's self-closing `<Item ... Type="Folder"/>` form. In run 3 `lvai_create_library` took 7 of a
`SubVIs` folder's 9 VIs on LabVIEW's route, then `lvai_add_to_library scope=private` took the last 2
on the file route. `DropProjectEntries` removed their lines and left the folder as an empty
open/close pair. No close followed, so nothing swept it; the orchestrator removed it by hand.
Since then the file route removes a folder that is empty only BECAUSE of its own drop (and a parent
emptied with it), and names it under `projectFoldersRemoved`. A folder that was empty before the
call is a user's and stays. Run 2's report called the empty folder "fixed the same day"; that fix
was LabVIEW's route only.

**A class that joined a library is "moved", not "missing".** The close's `projectRewrite` read only
`Type="VI"` members of the project's libraries (`LvClass.OwnedMemberPaths`), so two classes added
to `ATM.lvlib` were reported as "went missing". `LVClass` items count now.
