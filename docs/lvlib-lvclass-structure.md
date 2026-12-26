# The `.lvlib` and `.lvclass` file formats

Libraries and classes have no published schema either, so the rules below were derived by census
over **318 files — 129 `.lvlib` and 189 `.lvclass`, 5 283 `Item` elements** — drawn from a
production codebase, the examples shipped with LabVIEW 2026, and the DQMH module templates. All
318 parsed as well-formed XML with no failures. Names in the examples below are neutral
placeholders; the corpus is not part of this repository.

Counts are given throughout because they say how safe a rule is: `85/85` is a rule, `n=1` is an
anecdote.

This document exists because two things a documentation tool needs are **only** in these files and
nowhere in NI's gRPC interface (removed from the server 2026-12-21): **which members are public**, and **which class derives from which**.
`lvai_describe_project` reports `vis`, `libraries` and `classes` but has no field for either.

For the project file that references these, see [`lvproj-structure.md`](lvproj-structure.md).
Unlike `aixml-reference.md` and `dqmh-patterns.md` this document is **not** embedded in the
assembly and has no knowledge tool.

## 1. Grammar

Same three-element grammar as `.lvproj` — only the root differs:

| File | Root element | Count |
|---|---|---|
| `.lvlib` | `<Library LVVersion="…">` | 129 |
| `.lvclass` | `<LVClass LVVersion="…">` | 189 |

`Item` carries `Name`, `Type` and an optional `URL`; `Property` carries `Name`, `Type` and its
value as element text. `URL` resolves the same way as in a project: **relative to the library
file's path**, so `../Foo.vi` is the sibling of the `.lvlib`. `/<vilib>/…` and `/<resource>/…`
name LabVIEW's own directories.

### Item types

| `Type` | Count | Meaning |
|---|---|---|
| `VI` | 4 163 | a member file — **`.vi`, `.vim` AND `.ctl` all use this type**, split them by extension |
| `Folder` | 518 | a virtual folder; the scope carrier (§2) |
| `Class Private Data` | 185 | the class's private data control (`.ctl`), one per class |
| `Document` | 129 | a non-VI file owned by the library — `.dll`, `.png`, … |
| `Parent` | 90 | one ancestor class, plain text (§3) |
| `Parent Libraries` | 85 | the container holding the `Parent` entries |
| `LVClass` | 61 | a class nested inside a library |
| `Friends List` | 16 | container for `Friended Library` AND `Friended VI` entries — the *community* mechanism (§1a) |

### 1a. The Friends List (corrected 2026-12-14)

The table above said until 2026-12-14 that a `Friends List` holds `Friended Library` entries. It
holds `Friended VI` entries too - an outside report (LabVIEW 2025) said so, and LabVIEW 2026's own
files agree. Counted over the 1 090 `.lvlib` and `.lvclass` files under LabVIEW 2026's `vi.lib`
and `resource` (2026-12-14): 30 friends lists, 43 `Friended Library` and 9 `Friended VI` items, no
other item type, none with a property.

- A `Friended VI` is named by the VI's QUALIFIED name (`Actor Framework.lvlib:Actor.lvclass:Launch
  Actor.vi`, `IconMaker.lvlib:lv_icon.vi`); a `Friended Library` by the library's file name, or a
  class by its qualified name (`Actor Framework.lvlib:Stop Msg.lvclass`). Each carries a `URL`.
- The list is the FIRST item of its file in all 30 (the item order, `library-creation.md` §8c).
- It is NEVER empty: no file holds an empty one. The report says the last friend out takes the
  list with it (not measured here).
- Friends are NOT sorted: of the 8 lists holding several, 2 are in name order. The report says a
  new friend most likely goes last (not measured there or here).
- `lvai_set_member_scope` `friends` / `removeFriends` write it (2026-12-26, `docs/lvclass-creation.md` §10l).
- WRITTEN BY HAND it is accepted (2026-12-26, LabVIEW 2026): a list as the first `<Item>`, project closed, no
  `NI.Lib.FriendGUID`, in a `.lvlib` and in a `.lvclass`. A caller in the friended library was executable, one outside it
  broken with "cannot access the referenced item in community scope" (`cold-build-atm-pc-oo-45.md` §5). Without a
  list, community locks out every caller outside the owner.
- A friend is not a member: it confers the Community scope (`NI.LibItem.Scope` `4`, §2).

## 2. Access scope

Scope is written as an integer property. Two different property names carry it:

| Property | Where | Count |
|---|---|---|
| `NI.LibItem.Scope` (`Int`) | folders, and some items | 507 |
| `NI.ClassItem.MethodScope` (`UInt`) | class member VIs | 1 339 |

### The enum

| Value | Meaning | Evidence |
|---|---|---|
| `1` | **Public** | folders literally named `Public API` / `Public`; 1 142 class members |
| `2` | **Private** | folders named `Private`; the DQMH `Main.vi`; 366 + 38 occurrences |
| `3` | **Protected** (class) | 82 members sit in folders named `protected` and carry `MethodScope 3`; no `.lvlib` of the LabVIEW 2026 installation carries `NI.LibItem.Scope 3` (searched 2026-12-02) |
| `4` | **Community** (library) | see below |
| *absent* | inherit from the containing folder; at root level → **Public** | — |

**`4` IS COMMUNITY - corrected 2026-12-02.** This table said until then "`3` Community in a
library (one folder found), `4` not public, flavour unverified". An outside report on LabVIEW 2025
said setting a library VI's scope to Community wrote `4`, and the installation agrees: the seven
`NI.LibItem.Scope 4` entries in LabVIEW 2026's own `.lvlib` files (vi.lib, resource, user.lib)
all sit in libraries with a friends list - Community is the scope only friends can call - and one
is a folder named `Community` (`vi.lib\LabVIEW Icon API\Set Text Icon\Text-Based VI Icon.lvlib`).
The same report says a folder set Public writes `1`, and that scoping a folder REMOVES its items'
own `NI.LibItem.Scope` - not re-measured here. `FileDescriptions.ScopeName` (`lvai_describe_project`)
read `3` as community and `4` as "scope 4" until the same day.

The correlation between the two property names is exact: every class member in a folder scoped `2`
carries `MethodScope 2`, every member in a folder scoped `3` carries `MethodScope 3`. LabVIEW
writes the *effective* scope onto each class member.

### The two propagation rules

- **`.lvlib`: the scope usually sits on the folder and the children inherit it.** In the DQMH
  module template every VI under the `Public API` folder (`Scope = 1`) carries no scope property of
  its own. A reader must propagate downward. **60 non-folder items in the corpus carry their own
  `NI.LibItem.Scope`** (where they sit in that corpus was not recorded). Until 2026-12-14 this line added
  "an item's own value wins over the folder's"; no saved file shows the two together. Counted
  that day over LabVIEW 2026's `vi.lib`, `resource` and `examples` (1 298 libraries and classes):
  3 077 items sit under a folder or Property Definition that carries a scope, and NONE of them
  carries its own; 916 items carry their own scope (`2` 424, `3` 465, `4` 27), every one outside a
  scoped folder. So read an item's own scope where it has one, and the folder's otherwise; which
  would win if a file held both is not measured.
- **`.lvclass`: every member VI carries its own effective scope** in `NI.ClassItem.MethodScope`.
  No propagation needed — read it per item.
- **WRITING A SCOPE: `NI.LibItem.Scope` IS WHAT LabVIEW ENFORCES, `MethodScope` ALONE IS NOT**
  (2026-12-24). `lvai_set_member_scope` writes both into the file, and a caller outside the class is then
  broken (*"This VI cannot access the referenced item in private scope"*) as after LabVIEW's own
  `Set Source Scope` and `Save`; `docs/lvclass-creation.md` §10l has the six variants. This entry said
  until then that a private member is made through LabVIEW, never by a file edit: the measurement of
  2026-10-17 had changed `MethodScope` from 1 to 2 and nothing else. LabVIEW's save writes THREE
  things: `MethodScope`, `NI.LibItem.Scope` and a different `NI.ClassItem.State`; the third is not needed.
  A PRIVATE DYNAMIC-DISPATCH member is broken (*"Dynamic dispatch VIs cannot be in private scope"*,
  linker text `error of type 2000000`) while a private static member stays executable.

### Never read the folder name

A folder's name is documentation, not data. The corpus contains folders named `private` carrying
`NI.LibItem.Scope = 1` (12 members, all effectively **public**) and folders named `public` with no
scope property at all. Trust the property; the name is what someone typed years ago.

### Dynamic dispatch

Class members also carry `NI.ClassItem.IsStaticMethod` — `false` means the VI is **dynamic
dispatch**, i.e. overridable. Measured: 604 dynamic, 410 static.

**BUT THE ATTRIBUTE IS OFTEN ABSENT, AND ABSENT DOES NOT MEAN STATIC.** Every member NI's accessor
wizard writes omits it — so a class built with `lvai_create_accessors` carries it on nothing, and a
reader that treats "missing" as `true` reports a fully dynamic class as fully static. Measured twice:
`docs/lvclass-creation.md` records `dynamicDispatch: null` for all ten accessors of one class, and
2026-09-04 a documentation run over a two-class hierarchy found it on **none** of ten members whose
terminals were all dynamic. The 604/410 tally above counts only the members that HAVE it.

**The certain source is the AIXML export**: a dispatch terminal carries `connection="dynamic"`, and
that is present whenever the terminal is. `docs/aixml-reference.md`, "`connection="dynamic"` is the
fourth value". The same items carry
`NI.ClassItem.ConnectorPane` as an opaque `Bin` blob; it is not the connector pane in any readable
form (use `lvai_describe_vi` for that, see `aixml-reference.md`).

## 3. Inheritance

**LabVIEW writes the parent class in one of two mutually exclusive ways, and which one depends
purely on the version that last saved the file.** Measured over 189 classes:

| Representation | Classes | LVVersion |
|---|---|---|
| `Parent Libraries` / `Parent` items, plain text | 85 | 26xxxxxx in this census - but see below |
| `NI.LVClass.ParentClassLinkInfo`, encoded blob | 33 | older versions (incl. one 8.2) |
| neither → derives from `LabVIEW Object` | 71 | any |

Not one file carried both. A reader must therefore check both, in that order.

**The boundary is format 20.0, not 26** (recounted 2026-12-14 over the 1 298 `.lvclass` and
`.lvlib` files of LabVIEW 2026's `vi.lib`, `resource` and `examples`; this table said "26xxxxxx
only" and "every version ≤ 20xxxxxx" until then). The item is in classes saved as `20008000` (80),
`21008000` (9) and `26008000` (518); the blob only in classes saved as 8.2 to `17008000` (40). No
file holds both, and no class at 20.0 or later holds the blob. A class saved by 19.0 had no
parent in that set, so the boundary lies between 17.0 and 20.0; an outside census over LabVIEW
2025's `vi.lib` puts it at 20.0 (blob up to `19008000`).

### The plain-text form (LabVIEW 2026)

```xml
<Item Name="Parent Libraries" Type="Parent Libraries">
    <Item Name="Abstraction.lvlib:Abstraction.lvclass" Type="Parent"
          URL="../../../Abstraction/Abstraction/Abstraction.lvclass"/>
    <Item Name="Actor Framework.lvlib:Actor.lvclass" Type="Parent"
          URL="/&lt;vilib&gt;/ActorFramework/Actor/Actor.lvclass"/>
</Item>
```

**The entries are the DIRECT parents: the parent class and every interface the class implements,
never an ancestor further up.** Until 2026-12-14 this said "the whole ancestor chain, nearest
first". Counted that day over LabVIEW 2026's installation: 599 classes list one entry, 8 list two,
and each of the 8 lists one class and one interface (`Mock Log.lvclass`, `Flathead.lvclass`,
`Caller A.lvclass`, ...). Of 119 parent links followed to a class that itself has parents, none
repeated a grandparent class. The entries are in NAME order, not parent first: `Mock Log.lvclass`
lists the interface `Log.lvclass` before its parent class `Mock.lvclass`. So the kind of each entry
is read by opening it (`NI.LVClass.IsInterface`), as `lvai_describe_class` does (`parentLinks`), and
the chain by following the parent class's own file. `Name` is the qualified name
(`<owning library>:<class>`), `URL` resolves like any other.

### The encoded form (older files)

`NI.LVClass.ParentClassLinkInfo` and `NI.LVClass.Geneology` are LabVIEW **flattened strings**: a
plain 6-bit encoding, one character per 6 bits, offset `0x21`. Decoding them is 10 lines and yields
length-prefixed, readable names:

```python
def lv_decode(t):
    out, bits, n = bytearray(), 0, 0
    for ch in t:
        if ch in "\r\n\t ":
            continue
        bits = (bits << 6) | ((ord(ch) - 0x21) & 0x3F)
        n += 6
        if n >= 8:
            n -= 8
            out.append((bits >> n) & 0xFF)
    return bytes(out)
```

For a class `Message Queue.lvclass` owned by `BaseLib.lvlib` the first bytes come out as
`…\x0dBaseLib.lvlib\x15Message Queue.lvclassPTH0` — a `PTH0` path record with one
length-prefixed component per path element (`0x0d` = 13 = `len("BaseLib.lvlib")`). **Pull the names out with a regex over the decoded
bytes rather than parsing the binary record layout**; the layout was not worth reverse-engineering
and a regex over `[\w \-.()]{2,}\.lv(class|lib)` recovers every name.

- `ParentClassLinkInfo` → the **immediate parent**; take the last `.lvclass` name, the `.lvlib`
  before it is its owning library. **The `PTH0` record after the names is the path to the parent's
  file** (measured 2026-12-07, issue #177): `PTH0`, a uint32 length, a uint16 type and a uint16
  count, then that many length-prefixed components.
  - Type 0 is anchored: `<vilib>`, `MGI`, `Panel Manager`, ..., `Panel Actor.lvclass` in LabVIEW
    2026's `Pane Relief Main UI.lvclass`.
  - Type 1 is relative to the class FILE, with an empty component per level up (the file counts as
    one level): six empties, then `vi.lib`, `MGI`, ..., `Actor Monitor.lvclass` in MGI's
    `Special Monitor.lvclass`.

  The reader's `dispatch_owner` follows it with the same resolver as a link path (`link_file`).
- `Geneology` (`Xml` type, value inside `<String><Val>`) → the **whole ancestry**, present in 178
  of 189 classes. Useful as a cross-check, and as the only source when a parent is outside the
  documented scope.

## 4. Library-level properties

The ones worth reading, with their frequency over all 318 files:

| Property | Count | Meaning |
|---|---|---|
| `NI.Lib.Icon` (`Bin`) | 318 | the library icon, two LabVIEW image clusters zlib-compressed in a `Bin` envelope; decoded since 2026-12-06 (`class-icons.md`, `OwnerIconProperty`; "not decoded here" until 2026-12-14). A new library's is a 12-row banner (`library-creation.md` §11) |
| `NI.Lib.Version` (`Str`) | 318 | `1.0.0.0`-style version |
| `NI.LV.All.SourceOnly` (`Bool`) | 309 | source-only library |
| `NI.Lib.SourceVersion` (`Int`) | 304 | the file's `LVVersion` in decimal (`0x26008000` is `637566976`), written only when LabVIEW saves in its OWN version: LabVIEW 2026 left it out of every library it saved for 25.0 or 20.0 (`library-creation.md` §11; "LabVIEW's internal source version" until 2026-12-14) |
| `NI.Lib.HelpPath` (`Str`) | 113 | help file |
| `NI.Lib.ContainingLib` / `ContainingLibPath` | 66 | this library/class is nested inside another one |
| `NI.Lib.Description` (`Str`) | 12 | the library description — **usually absent**, so a generated document has to derive its summary |
| `NI.Lib.Locked` (`Bool`) | 14 | the library is locked |
| `NI.Lib.FriendGUID*` | 11+ | the friend/community mechanism, paired with the `Friends List` item |

Class-only properties: `NI.LVClass.FlattenedPrivateDataCTL` (185, the private data cluster as a
flattened blob), `NI.LVClass.Geneology` (178), `NI.LVClass.LowestCompatibleVersion` (147),
`NI.LVClass.ClassNameVisibleInProbe` (189).

## 5. Verified vs. assumed

**Verified by census or by a direct read:** the grammar and item types; the scope enum values 1–3
and both propagation rules; the folder-name warning; `IsStaticMethod`; both inheritance
representations, their version split and their mutual exclusivity; the 6-bit decoder; the property
frequencies.

**Assumed / open:** scope value `4` — non-public, but which of Community/Protected it means was not
established (13 occurrences, nearly all in one pre-2015 library). The `NI.Lib.Icon` and
`FlattenedPrivateDataCTL` blobs decode with the same 6-bit scheme but their inner structure
(compressed pixmap, flattened cluster) was not decoded. `Type="Document"` items were sampled, not
censused.
