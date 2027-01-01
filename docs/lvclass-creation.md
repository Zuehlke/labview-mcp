# Creating a `.lvclass` from outside LabVIEW

How a class hierarchy was built on 2026-08-26 with no IDE interaction, what worked, and the three
places where the route runs out. `lvlib-lvclass-structure.md` is the census of what a `.lvclass`
*is*; this is the recipe for making one, and the measured boundary of it.

NI puts `.lvclass` and `.ctl` on the AIXML generator's unsupported list independently, so nothing
below is a supported interface. Everything here was measured against LabVIEW 2026 Q3.

## 0. Use `lvai_create_class`

**It calls LabVIEW's own project provider.** Since 2026-08-27 the tool does not build a private
data control at all — it hands the job to the two VIs the IDE itself uses, and only the fields are
authored here:

| step | who does it |
|---|---|
| the carrier: one front-panel control per field | AIXML — the one part it is good at |
| the class, and its parent link | `Add Class.lvlib:Add Class to Project (path).vi` |
| the private data control | `Message Maker.lvlib:Add Member Data to Private Data Control.vi` |
| the `.lvproj` entry, and clearing the VIs LabVIEW adopts | this tool |

The helper that drives them is `scripts/lvai_create_class.xml`. **A project must be open**, because
the helper reaches LabVIEW through `Project:Active Project` and finds a parent class only among the
classes that project has loaded; the tool opens one for you. pylabview is no longer involved.

**A parent from the LabVIEW installation is not listed in the project**, measured 2026-10-17 on a
grpc build. The tool used to list every parent class beside the new class, for the reader. That put
`Actor.lvclass` at target level, with a URL running into `Program Files`, where LabVIEW keeps it
under Dependencies and drops the entry on its next save. A parent under any folder that holds
`LabVIEW.exe` (vi.lib, user.lib, instr.lib, LVAddons) is left to LabVIEW now; a parent of your own
is still listed.

Section 1 below is the route this replaced — a private data control built from a converted VI. It
is kept because every step of it is a thing that does *not* work, and §2a says exactly why.

### The field types are an ALLOWLIST, and a missing entry reads as "AIXML cannot do this"

A field is `<type>.<name>`, and the type has to be one the tool holds a `value` literal for —
AIXML requires `value` on every Control and the literal is per-type, so an unknown type would need
a guessed one and a wrong literal generates without complaint.

**Twice now the allowlist has been mistaken for a limit of the format.** `timestamp` was missing
first, and `timestamp.When` came back as a type "this tool has no default literal for", which reads
as though AIXML could not express one; it always could. `path` was missing until 2026-09-04, and
that one reached a user: a HAL class meant to hold a file path was built with a **`string` field
and a `String To Path` in every method that touched it**, because `path.File Path` was refused and
the refusal looked like a property of the format.

Both were one table entry. The literal for `path` is the **empty** one, same as a string and a
timestamp — counted across the cached example exports, where every `type="path"` control and
indicator carries `value=""` — and a carrier VI holding a `path` control validated and generated in
165 ms.

The lesson for the next one: **when the tool refuses a field type, check whether AIXML refuses it
too before designing around it.** A three-line probe answers that. The whitelist is
`LvClass.Literals`, and NI's provider makes a field out of whatever front-panel control it is
handed.

### A LEAKED CLASS REFERENCE is why a parent went missing — not a stale project

**A parent created moments ago was invisible to its child's run.** Measured 2026-08-28 building
`Haus` and then `Hochhaus` into one fresh project: `Haus` came out perfect, `Hochhaus` came out a
**root class** — `parent index = -1` — from a `.lvproj` whose text plainly listed `Haus.lvclass`.

The cause is one unclosed refnum. `Add Class to Project (path).vi` hands back a `Class` reference,
and the helper closed the application, the project and the carrier VI but not that one. **While it
is open LabVIEW keeps the new class in memory, and that survives the project being closed.** The
next run opens a `.lvproj` listing the class, LabVIEW will not bind the item to the copy already in
memory, `CLSUIP_GetAllClassesInProject.vi` does not report it, and the parent search answers −1 —
silently, because NI's VI treats "not found" as "no parent wanted".

One `Close Reference` node (uid 89 in `scripts/lvai_create_class.xml`) fixes it. Measured on the
same pair, everything else identical:

| | `parent index` | restarts needed for a two-class, twelve-accessor run |
|---|---|---|
| reference leaked | **−1** | **three** |
| reference closed | **0** | **none** |

`ClassToolsHelperAixmlTests` pins both halves of the wiring so a rename cannot quietly reintroduce
it.

**This section previously said the opposite, and the wrong answer was expensive.** It claimed
LabVIEW served a *stale cached copy* of the project — that closing did not release it, that only a
restart cleared it, and that a full run therefore needed three restarts (before the child, before
the accessors, and once at the end). Every symptom fitted. The reasoning did not survive a direct
test:

- **A fresh open re-read the file in that test.** With the project closed, adding an item to the
  `.lvproj` on disk and re-opening showed that item.

  **"There is no cache" is how this line first read, and it is too strong — a later cold run
  refuted it.** Building `Haus` and then `Hochhaus` on a freshly started LabVIEW, the child came
  back `parent index = -1`, and the reason was visible in the project file afterwards: LabVIEW's
  copy held **both carrier VIs and no class at all**, including the carrier from the *previous*
  run, so that copy had survived a `closeProject` that reported success. The `.lvproj` on disk
  listed `Haus.lvclass` the whole time. So LabVIEW sometimes re-reads and sometimes serves a stale
  copy; **what decides it is not known**, and neither observation may be generalised. A restart
  clears it, and the tool's own guard catches the case rather than shipping a parentless class.
- **What is real is that `lvai_close_active_project` SAVES before it closes** — the helper runs
  `Save` then `Close`, deliberately, because `Close` carries no save parameter and an unsaved
  project would risk a modal prompt. So an edit made to a `.lvproj` *while LabVIEW holds it open* is
  destroyed by the close. Measured with a marker item: it was gone afterwards, and LabVIEW had added
  a property of its own. That is a genuine constraint — **edit a project file only while it is
  closed** — but it was never the missing-parent bug.

The lesson worth carrying: *"only a restart fixes it"* is a description of a symptom, not a
diagnosis. A restart clears every kind of leaked state at once, so it proves nothing about which
one. Ask what is still holding a reference before accepting it.

### `New Class Owner` CAN be wired — `{LV.Project}` → `Targets` is the missing link

Measured 2026-08-28, and it removes the reason for the whole open/edit/close dance below.

The helper leaves `New Class Owner` unwired because it needs a `{LV.ProjectItem}` and the VI Server
catalogue lists **no** `{LV.Project}` or `{LV.ProjectItem}` members at all. That is true of the
catalogue and false of LabVIEW. Reading NI's own `Add Actor.vi` — which takes its target as a plain
string cluster and must resolve it internally — turned up the route:

```
{LV.Application} → Project:Active Project → {LV.Project}
{LV.Project}     → Targets                → array of target items
                 → Index Array [0]        → "My Computer"
```

**`Targets`, not `Targets[]`.** The bracketed spelling answers `Property Node: Invalid property`;
the bare one validates. Run against an open project it returns `target count 1`, and the element's
`Type String` and `Name` both read `My Computer`.

Wired into `New Class Owner`, NI's provider does the listing itself. Verified end to end on a bare
project with `Owner1.lvclass`:

| after the provider ran | |
|---|---|
| `error out` | clean |
| `lvai_describe_project` | `classes: [Owner1.lvclass]` — **already a project member** |
| the `.lvproj` file on disk | still **0** classes — nothing was written by us |
| after `lvai_close_active_project` | LabVIEW wrote `<Item Name="Owner1.lvclass" Type="LVClass" URL="../Owner1.lvclass"/>` itself |

So the `projectEntry` file edit is redundant in principle, and with it the close that has to precede
it.

### It is NOT shipped — and the reason is an open question, not a verdict on the wiring

The route above is real, and the standalone probe proves it end to end. Wiring the same three nodes
into `scripts/lvai_create_class.xml` was tried on 2026-08-28 and **reverted**. What was measured:

| helper | what happened |
|---|---|
| owner wired, target refnum closed | first class fine; the **next** call never created its class, gRPC `DeadlineExceeded` on every port while LabVIEW still answered the OS |
| owner wired, target refnum left open | class created, `projectEntry` reported `alreadyListed` — LabVIEW had written the entry itself — then the service died **during `closeProject`** |
| **owner UNWIRED again** (the shipped helper) | first class fine; second class created correctly with `parent index 0` — and the service died **during `closeProject`, exactly as before** |

**That third row is the important one, and it was measured only because the revert was verified
instead of assumed.** The wedge happens with the wiring and without it, so blaming the wiring — which
is what the first two rows invited, and what this section said for about ten minutes — is not
supported by the evidence.

**Two follow-up tests then cleared the close as well**, on a freshly started LabVIEW:

| test | result |
|---|---|
| `lvai_open_file` + `lvai_close_active_project`, three cycles, no classes at all | **no wedge** |
| two `lvai_create_class` calls back to back, parent then child, in that same instance | **no wedge** — `parent index 0`, both classes correct |

That produced a third hypothesis — every wedging run so far had just had its helper cache cleared,
so `lvai_create_class.vi` was **regenerated** inside the session, and helper regeneration is a
documented crash site here. It was tested by wiring the owner back in and running four pairs: the
first regenerated the helper and was **clean**, the second and third were clean on a cached helper,
and the fourth **wedged on a cached helper** — LabVIEW itself hung, `Responding: False`. So that
hypothesis is refuted too.

### Cold versus warm LabVIEW: a fourth hypothesis, also refuted

**Tested deliberately 2026-08-28** after three clean runs in a warm instance were followed by two
failed cold ones. A *cold* trial is a parent-then-child pair issued as the first thing a freshly
started LabVIEW does; a *warm* trial is the same pair after that instance has already created at
least one class.

| | trials | failed |
|---|---|---|
| **cold** | 4 | **4** — two hangs, one `parent index -1`, one death during the first class's `closeProject` |
| **warm** | 6 | **1** — a hang, on the *first* class of the trial |

So a cold start is much worse, and it is **not** the explanation: a warm instance hung too, three
pairs into its life. Nothing distinguishes the runs that fail from the runs that do not. That makes
four hypotheses proposed and refuted in one day — stale project cache, the `New Class Owner`
wiring, helper regeneration, and now cold start.

**What every failure has in common is only this: no result was ever wrong.** Each one either
returned `ok: false` naming the problem, or aborted before writing anything, and every class that
did get written was correct — right fields, right parent, right private data. The instability costs
time and restarts; it has not yet produced a bad artefact.

### The tally, and why the owner stays unwired

Nine two-class runs (a parent, then its child, in one LabVIEW session), 2026-08-28:

| helper | runs | wedges |
|---|---|---|
| owner **unwired** (shipped) | 4 | **1** |
| owner **wired** | 5 | **3** |

A wedge is always the same shape: it hits the **second** class, LabVIEW hangs or its gRPC service
goes silent, and **no result is ever wrong** — every class that got created was correct, with the
right fields and the right parent. Three explanations have now been proposed and each refuted by the
next measurement:

| blamed | refuted by |
|---|---|
| a stale cached project copy | an edit to a closed `.lvproj` **is** picked up on the next open |
| the owner wiring | the reverted, unwired helper wedged the same way |
| helper regeneration | a wedge on a cached helper |

**The cause is open.** The owner stays unwired — not because it is guilty, but because it is not
shown to be harmless and the sample points the wrong way. That is a judgement under uncertainty, and
it should be revisited with more runs on a machine that has not spent a day being killed; this one
had been killed roughly ten times by the end.

What the wired runs did establish, and it is not in doubt: `projectEntry` reported **`alreadyListed`
every time**, so NI's provider really does list the class in the live project and LabVIEW really
does write the `.lvproj` entry itself. The capability is real. Only its cost is unsettled.

What the second row does establish is the mechanism: `alreadyListed` means LabVIEW wrote
`<Item Name="…lvclass" Type="LVClass" URL="../…"/>` on its own, without the file edit.

Two process points worth more than the bug:

- **Verify a revert.** A revert justified by a hypothesis is another experiment, and this one refuted
  its own justification on the first run.
- **A capability proven in a standalone probe is not proven in the helper**, and the converse trap is
  worse: a failure seen after a change is not necessarily caused by it. The session that produced
  this had killed LabVIEW eight times already, which is its own variable.

### `LVClass.Open` — SHIPPED: the parent now comes from its path

**This is what the helper does since 2026-08-28, and it does not touch `New Class Owner` at all.** Probed first
2026-08-28 with a standalone probe, against a class that is **not a member of the active project**
(the project open at the time listed nothing):

```
LVClass.Open  on {LV.Application},  Path = C:\temp\haus\Haus.lvclass
  -> class name           Haus.lvclass
  -> class path read back C:\Temp\haus\Haus.lvclass
  -> error out            clean
```

Why that matters is the chain it breaks. Today every constraint in this section follows from one
design choice — the helper finds the parent class with `CLSUIP_GetAllClassesInProject.vi`, i.e. by
searching the **active project**:

| because | therefore |
|---|---|
| the parent must be in the active project | the `.lvproj` must list it |
| the `.lvproj` must list it | the file must be written |
| the file must be written | the project must be CLOSED first, or LabVIEW's save clobbers the edit |

`LVClass.Open` removes the first row: the parent comes from its path, and **the whole table above
is now history rather than constraint**. Five nodes went out of the helper — `Build Array`,
`CLSUIP_GetAllClassesInProject.vi`, a For Loop reading each class's `Path`, `To Upper Case`,
`Search 1D Array`, `Index Array` — all of which existed only to turn a path the caller already knew
into a refnum.

Two things the implementation had to solve, and how:

- **The empty-parent case.** A root class passes no parent path, so `LVClass.Open` fails. Rather
  than a Case Structure, its **error terminals are left unwired**: the failure then produces exactly
  what is wanted, an invalid refnum meaning "no parent", and never reaches the error chain.
- **The guard moved rather than disappearing.** `parent index` is gone; `Not A Number/Path/Refnum?`
  plus `Not` report a boolean **`parent opened`**, and `ClassTools` gates `ok` on it. A parent that
  was asked for and did not open is still caught — which matters, because NI's provider makes a root
  class silently when the refnum is invalid.
- **Closing the parent refnum needs the same care.** It is ours, so it is closed — but *out of the
  error chain*, ordering wired through `error in` only. Closing the legitimately-invalid refnum of a
  root class answers `Error 1055`, and wired into the chain that turned **every** root class into a
  failed run. Measured, and fixed the same day.

**Verified end to end on a cold LabVIEW**: root class `parent opened 0`, child `parent opened 1`
with `inheritsFrom` reading back from the file, then all twelve accessors — no restart anywhere.
That is one cold run, not a stability claim: the intermittent wedges described above are a separate,
still-unexplained problem, and this change removes a *cause of wrong parents*, not the wedges.

Two other useful finds from the same reading, both used by NI and both closed afterwards:

- **`LVClass.Open`** — an invoke method on `{LV.Application}` taking a `Path` and returning a class
  reference. It opens a class **without the project**, which is another way to reach a parent.
- **`{LV.ProjectItem}` has a `Target` property**, so any project item yields its target; and
  `{LV.ProjectItem}` has an `AddItem` method.

Dead ends, so they are not tried again: the `mxLv*` API (`mxLvGetTarget.vi`, `mxLvGetProjectRef.vi`)
is keyed by a `uint64` handle the IDE passes to a provider, unavailable headless;
`AFPP Shared.lvlib:Get Project Item from ID.vi` needs an Item ID with no headless source; and
`lvai_open_file` cannot open a `.lvclass` at all — its VI path goes through `Open VI Reference`,
which answers `Error 1059, Unexpected file type`.

### `Error 1614` means LabVIEW still holds a class whose file you deleted

Wiping a class directory to force a cold run leaves the class **in LabVIEW's memory**, and the next
`Add Class to Project (path).vi` then fails:

```
Invoke Node in Add Class.lvlib:Add Class to Project (path).vi -> lvai_create_class.vi
Method Name: LabVIEW Class:Create        code 1614
```

Deleting the file is what creates this state, so it is easy to walk into while resetting for a
measurement. **It is the same leaked `Class` reference as the section above** — that is what held
the class in memory after its file was gone — so the fix that removed the restarts removes most of
these too. What remains genuinely unavoidable: a class LabVIEW has loaded for any *other* reason (a
project you opened, an accessor run) is still in memory when you delete its file. Close the project
first, or delete before LabVIEW ever sees the class.

```
lvai_create_class  className=Bus  directory=…\Bus  parentClassPath=…\Auto\Auto.lvclass
                   fields="uint32.Passenger Capacity,string.Route Number,bool.Has Ramp"
```

`lvai_describe_class` reads one back — ancestry, members, scope, private data size — with no LabVIEW
running. Both have CLI forms, `--create-class` and `--describe-class`, for CI and for timing without
a client in the way.

**Measured 2026-08-26, the same three classes both ways:**

| | by hand | through the tool |
|---|---|---|
| wall clock | **18 min 20 s** | **9.4 s** (3.7 s + 2.9 s + 2.8 s) |
| round trips | ~12 | 3 |
| silent failures survived | 1, costing most of the time | 0 — the load check is a step |

The first call carries process start-up and gRPC port discovery; the two after it are the honest
per-class cost.

**That last row used to read "the load check is a step", and the check it named is gone.** `ok` was
gated on `lvai_describe_project` reporting a non-empty `libraryName` — and on a cold run that
answered `ok: false` for a class that was entirely sound, because LabVIEW still had the project
loaded from step 1 and served its cached copy rather than the `.lvproj` just written (the same
staleness the section below is about). The verify step now reads the **finished `.lvclass` file**:
field count, private data size, parent link. It needs no LabVIEW and cannot be lied to by one.

**Those 9.4 s are a COLD run** — LabVIEW freshly started (35.7 s to the gRPC service on its own),
the AIXML export cache moved out of the way, and every scratch directory under
`%TEMP%\LabVIEWMCP` deleted. Against a warm run of the same three classes at 9.0 s, so the caches
buy **about 4 %**, and that is the expected answer rather than a surprising one: nothing on this
path reads the export cache. `lvai_convert_vi_to_aixml` is the only reader, and creating a class
never reads a VI — it writes AIXML, validates it and generates. Worth knowing before wiping 1 168
exports to make a measurement honest; the measurement was already honest.

## 1. THE ABANDONED ROUTE — kept because every step is a thing that does not work

**Do not follow this recipe.** It builds a private data control by converting an AIXML-generated
cluster VI, and the result is a class LabVIEW *reports* and its compiler *refuses*: "Front panel
control contains a data type with a type definition", with every accessor built against it broken.
§2a has the diagnosis and the measurements. It is written down because the failure is silent — the
class file exists, `lvai_describe_project` answers `errorCode 0`, and only the IDE's Error list
disagrees — so recognising it matters, and because §2a's derivation of what a real control carries
is only readable next to what this route produced.

The paragraph below was written when the route was believed to work. Its numbers are real; its
conclusion was not.

Three classes — a base plus two derived — went from nothing to `errorCode 0` out of
`lvai_describe_project`, each with a private data cluster carrying its own named, typed fields, in
**18 minutes** including the research.

1. **Author the private data cluster as a VI, with AIXML.** A `Control` whose `type` is
   `cluster{string.Manufacturer,int32.Year Of Manufacture,…}` generates without complaint —
   `lvai_generate_vi`, 163 ms. This is the step that matters: it means the cluster's types and its
   front-panel heap are built by LabVIEW itself, so nothing downstream has to add a type to `VCTP`
   from scratch (the case `pylabview-controls.md` §5 flags as untested).
   Name the control **`Cluster of class private data`** — that is what LabVIEW calls it.
2. **`pylv_extract` that VI and turn it into a class private data control.** Eight attribute edits
   and one in-place wrap, all in the bundle's main XML:

   | element | attribute | VI | class private data control |
   |---|---|---|---|
   | `<Instrument>` | `Type` | `Standard` | `Control` |
   | `<Instrument>` | `InStBit13` / `InStBit23` | `0` / `1` | `1` / `0` |
   | `<Execution>` | `TypeDefVI` / `StrictTypeDefVI` | `0` / `0` | `1` / `1` |
   | `<Execution2>` | `IsPrivateDataForUDClass` | `0` | **`1`** |
   | `<Execution2>` | `InlinableDiagram` | `1` | `0` |
   | `<Execution2>` | `DefaultErrorHandling` | `0` | `1` |

   `IsPrivateDataForUDClass` is the flag that makes it private data rather than an ordinary strict
   typedef. The `InStBit13`/`InStBit23`/`StrictTypeDefVI` trio is the strictness recipe already
   verified in `pylabview-controls.md` §2 — a class private data control reads `3`, strict.

   Then wrap the cluster's `TypeDesc` **in place**:

   ```xml
   <TypeDesc Type="TypeDef" Flag1="0x0" Format="inline">
     <TypeDesc Type="Cluster" Nested="True" Format="inline" Label="Cluster of class private data">
       …the field TypeID references, unchanged…
       </TypeDesc>
     <Label Text="Bus.lvclass" />
     <Label Text="Bus.ctl" />
     </TypeDesc>
   ```

   **In place is the point.** The `TypeDef` takes over the cluster's own `FlatTypeID`, and the
   nested cluster carries `Nested="True"` with no id of its own, so no `TypeID` anywhere else moves
   and the `TopLevel` mapping stays valid. Adding a type would have moved all of them.

   A class owned by a `.lvlib` carries **three** labels — library, class, file — as
   `Circle Message.ctl` does. A standalone class needs the last two.
3. **`pylv_rebuild` to a `.ctl` path.**
4. **Encode the `.ctl` into the class file** as `NI.LVClass.FlattenedPrivateDataCTL` (§2).
5. **Write the `.lvclass` XML** — the grammar in `lvlib-lvclass-structure.md`. The minimum that
   loads clean:

   ```xml
   <?xml version='1.0' encoding='UTF-8'?>
   <LVClass LVVersion="26008000">
       <Property Name="NI.Lib.SourceVersion" Type="Int">637566976</Property>
       <Property Name="NI.Lib.Version" Type="Str">1.0.0.0</Property>
       <Property Name="NI.LV.All.SourceOnly" Type="Bool">true</Property>
       <Property Name="NI.LVClass.ClassNameVisibleInProbe" Type="Bool">true</Property>
       <Property Name="NI.LVClass.FlattenedPrivateDataCTL" Type="Bin">…</Property>
       <Property Name="NI.LVClass.IsTransferClass" Type="Bool">false</Property>
       <Property Name="NI.LVClass.LowestCompatibleVersion" Type="Str">1.0.0.0</Property>
       <Item Name="Parent Libraries" Type="Parent Libraries">
           <Item Name="Auto.lvclass" Type="Parent" URL="../Auto/Auto.lvclass"/>
       </Item>
       <Item Name="Bus.ctl" Type="Class Private Data" URL="Bus.ctl">
           <Property Name="NI.LibItem.Scope" Type="Int">2</Property>
       </Item>
   </LVClass>
   ```

   No `NI.Lib.Icon` and no `NI.LVClass.Geneology` are needed; LabVIEW does not add them on save
   either, and it did not rewrite one byte of the three files it had just loaded.

   **Loads is not what LabVIEW writes** (2026-12-14). Until that day this block had
   `ClassNameVisibleInProbe` `false` and no `IsTransferClass`. It loaded, but it is not LabVIEW's
   form: in LabVIEW 2026's `vi.lib` all 522 classes hold `ClassNameVisibleInProbe` `true` (with
   `false` a probe hides the class name), 508 hold `IsTransferClass` (`false` on 506, `true` on the
   2 transfer classes), and every one holds an `NI.Lib.Icon`. The icon stays out of the minimum.
   `LvClass.Document` writes this block and has no caller: `lvai_create_class` lets NI's
   provider write the class.
6. **The `.ctl` named in that `URL` must NOT exist on disk.** LabVIEW keeps the private data control
   inside the class file and materialises the path only in memory — `Circle Message.lvclass` ships
   with no `.ctl` beside it, and `describe_project` reports the item at the synthetic path
   `…\Bus.lvclass\Bus.ctl`.

### `../` pops the referencing FILE NAME — and this shipped wrong

A `URL` resolves against the file that carries it, treated as a directory. So the leading `..`
removes the *file name*, not a directory:

| in | pointing at | correct `URL` |
|---|---|---|
| `…\fahrzeuge\Fahrzeuge.lvproj` | `…\fahrzeuge\Auto\Auto.lvclass` | `../Auto/Auto.lvclass` |
| `…\fahrzeuge\Bus\Bus.lvclass` | `…\fahrzeuge\Auto\Auto.lvclass` | `../../Auto/Auto.lvclass` |
| any `.lvclass` | its own private data | `Bus.ctl` — bare, it lives *inside* the file |

`lvproj-structure.md` §5 says this, and NI's own `Circle Message.lvclass` writes
`URL="../../Draw Message/Draw Message.lvclass"` for a parent in the sibling folder. The first
version of `lvai_create_class` computed the path from a *directory* and emitted
`Auto/Auto.lvclass` with no `../` at all — one level too deep, inside the `.lvproj` treated as a
folder.

**Nothing caught it.** LabVIEW is lenient enough to find the class anyway, so the load check
returned `loaded: true` with the correct `libraryName`, and `lvai_describe_class` reads the parent
out of the file rather than resolving it. The person who opened the project file saw it. The check
that *would* have caught it is three lines — resolve every `URL` against `os.path.join(str(file),
url)` and assert the target exists — and it is now what `RelativeUrl`'s tests pin.

The formatting went the same way and for the same reason: `AddToProject` round-tripped the project
through `XDocument.Save`, so the *second* class written into a project reformatted what the first
one wrote — a BOM appeared, `<?xml version='1.0'` became `"1.0"`, tabs became two spaces and every
self-closing tag gained a space. It loads fine; §8 of `lvproj-structure.md` keeps those rules so a
diff against a LabVIEW-saved file is signal rather than noise. It parses to decide and edits as
text to write now.

## 2. The `FlattenedPrivateDataCTL` blob is a whole `.ctl` file with a 37-byte wrapper

Decoded with the 6-bit scheme in `lvlib-lvclass-structure.md` §3, the property is:

| bytes | content |
|---|---|
| 0–28 | a 29-byte header, opaque; starts with the `LVVersion` (`26 00 80 00`) |
| 29–32 | **`u32` big-endian: the length of the `.ctl` that follows** |
| 33 … | the `.ctl`, a complete `RSRC` container, byte for byte |
| last 4 | `00 00 00 00` |

Reusing the 29-byte header verbatim from a LabVIEW-authored class works. The encoder is the decoder
run backwards, padding the final group with zero bits; the text is then XML-escaped for `&`, `<`
and `>`.

**Verify an encoder by round-tripping NI's own blob to a byte-identical string** — 7 364 characters
in, 7 364 identical characters out. That check is worth the two minutes it costs, because the way
this goes wrong is silent: a first attempt took the header as 31 bytes rather than 29, which put the
length field two bytes late. Nothing complained. `lvai_describe_project` returned three class
entries with **every field blank** and `errorCode 1` from a `Property Node` in NI's own
`Get library info.vi`, whose text — *"An input parameter is invalid. For example if the input is a
path…"* — points at paths and says nothing about the blob.

**Bisect a class that will not load by swapping in NI's own blob.** A hand-written skeleton carrying
`Circle Message.lvclass`'s blob verbatim loaded with `errorCode 0`, which separated "my XML skeleton
is wrong" from "my blob is wrong" in one call. LabVIEW even renamed the private data control to the
new class's name, so a donor blob is a legitimate way to get an empty-cluster class.

## 2a. WHY A GENERATED PRIVATE DATA CONTROL DOES NOT LOAD — and why the load check missed it

**Measured 2026-08-27.** This is the diagnosis that ended the §1 route. `lvai_create_class` no
longer produces any of what follows; it is here so the failure is recognisable, and because the
derivation at the end is the specification anyone would need to lift the limit after all.

*Added 2026-12-06:* this section is about a control BUILT from a source VI. An EXISTING private
data control edited with its data space dropped is another case: it loads, and LabVIEW derives the
data space on load and writes it back on its next save. `lvai_bind_class_fields`' file route
depends on that (§10h).

Every class the old route produced carried a private data control that LabVIEW reported normally
and refused to compile:

```
Error list -> neillClass.lvclass:neillClass.ctl
  Front Panel Errors
    Panel: Front panel control contains a data type with a type definition.
  Details: The front panel control contains a datatype with a typedef and you
           cannot create a typedef from this control.
```

Every accessor generated against it then breaks too, with `ROOT CAUSE: Dependency is broken`.

**The load check cannot see this and never could.** It asks `lvai_describe_project` whether LabVIEW
reports the class, and LabVIEW reports a class whose private data does not compile perfectly
happily — right name, `privateDataItem: neillClass.ctl`, `missingItems: []`, `errorCode 0`. The
file itself says otherwise and nobody was reading it: after LabVIEW saves such a class,
`Execution.State` is `0` and `Execution.BadDDO` is `1`. **Those two are the check that should have
been there** — and the lesson generalises past this bug: a describe answering `errorCode 0` says
LabVIEW *parsed* something, never that it can *run* it.

### Two causes, and the first one is fixed

**Flags.** `pylv-class-privatedata.py` set three attributes to the opposite of what a
LabVIEW-authored control carries — `InStBit23`, `PropTypesIssues` and `DefaultErrorHandling`. The
strictness recipe it borrowed from `pylabview-controls.md` §2 is a **strict typedef** recipe, and a
class private data control differs. Fixed, and the script now checks the whole flag set against
measured values instead of trusting its own edit list.

Take that reference from a class **you build in the IDE with the same fields**, not from a shipped
example: NI's `Circle Message.lvclass` disagrees on `InStBit23`, and following it produced a second
wrong answer.

**The type space, which is NOT fixed.** With the flags corrected the control still does not load,
and the reason is structural. A private data control's `VCTP` (VI Consolidated Type Pool) and
`TM80` (Data Space Type Map) describe a *control*; the AIXML-generated VI's describe a *VI*, and
the patch leaves them alone.

Counted on two controls holding the identical five fields — one built by LabVIEW, one generated:

| | LabVIEW's | generated |
|---|---|---|
| `VCTP` flat entries | 28 | 12 |
| `TM80` sections | 2 (`IndexShift` 2 and 8) | 1 |
| `TopLevel` entries | 19 | 12 |

### The layout, derived — everything below is a function of the field list

`VCTP` flat entries, for fields `f0..fn-1`:

```
0 .. n-1   the field types, each Labelled with the field name
n          TypeDef  { Cluster "Cluster of class private data" { 0 .. n-1 } }
n+1        NumUInt8
n+2        RepeatedBlock
n+3        NumInt32
n+4        RepeatedBlock
n+5        NumUInt32  Label="flg"
n+6        Ptr        Label="oRt"
n+7        NumUInt32  Label="eof"
n+8        Cluster    Label="udf"  { flg, oRt, eof }
n+9 ..     the DISTINCT field types, UNLABELLED, in order of first appearance
k          Cluster    Label="txd"  { one distinct-type id PER FIELD, in field order }
k+1        Cluster                 { udf, txd }
k+2        Cluster "Cluster of class private data"  { 0 .. n-1 }      <- a SECOND copy
k+3..k+5   NumInt16, NumUInt16, NumInt8
k+6        Block BlockSize="0x4"
k+7        Cluster                 (the front-panel DCO definition, 32 members)
k+8        RepeatedBlock NumRepeats="1" { k+7 }
k+9        Void
k+10       Boolean
```

Measured on five fields (timestamp, string, double, double, string): `txd` came out
`{14,15,16,16,15}` — the field sequence mapped onto the three distinct types. The same skeleton in
the same order appears in NI's `Circle Message` private data, which is the second, independent
sighting that says it is a skeleton rather than one class's accident.

`TopLevel` maps the TypeIDs everything else uses onto those flat ids. LabVIEW's, for five fields:

```
1->TypeDef  2->RepeatedBlock(n+2)  3->RepeatedBlock(n+4)  4->Cluster{udf,txd}
5->private-data cluster  6->DCO table  7->Void  8,9,10->field types 0,1,2
11->Void  12,13->private-data cluster  14->Boolean  15..19->field types 0..4
```

`TM80` then needs its second section, `Index="2" IndexShift="8"`, one `<Client>` per TypeID from 8
up — `TMFBit3="1"` for each field type, an empty `<Client />` for the `Void`.

The data-space numbers in that DCO record are derivable too, and two references pin them:

| | five fields | NI's, empty |
|---|---|---|
| `flagDSO` / `flagTMI` / `defaultDataTMI` | 700 / 2 / 3 | 700 / 2 / 3 |
| `transferDataOffset` | 712 | 712 |
| `defaultDataOffset` | 752 | 712 |
| `dsSz` | 40 | 0 |

So four constants, `defaultDataOffset = 712 + dsSz`, and `dsSz` = the plain sum of the field sizes
— 16 for a timestamp, 4 for a string (it is a handle), 8 for a double: 16+4+8+8+4 = 40. **No
alignment padding**: that control's second double sits at offset 20.

### What is left to do — and the trap that stopped a first attempt

Write the layout out for an arbitrary field list. Every entry above is derivable, so this is
mechanical, but **the numbering above is the POST-SAVE one.** It was measured by decoding controls
out of finished `.lvclass` files, and LabVIEW renumbers the type space when it saves. What
`pylv-class-privatedata.py` actually receives is the freshly generated VI's bundle, whose flat list
begins `Void, Function, Function, <fields>, Cluster, Boolean` — a different order with no
connector-pane entries at all. A generator written against the post-save numbering aborts on the
real input, which is how this was caught; one written to *emit* it would produce a control whose
indices mean nothing.

So the next step is to measure the same layout **before** LabVIEW has touched it: build a class in
the IDE, extract its `.ctl` without ever letting LabVIEW re-save it, and derive the numbering from
that. Then verify with `Execution.State`/`BadDDO` in the saved file, never with the project
describe.

**Until it exists, the honest split is: the class shell from this tool, the private data control
from the IDE.** Transplanting a LabVIEW-authored control into a generated class works and is worth
knowing: decode it with `pylv-class-privatedata.py decode`, rewrite the four places that carry the
class name — `<Library>`, `<Section Name>` and the two `<Label>` in the TypeDef — rebuild, and
`encode` it back into the class file. Verified 2026-08-27: the class loaded clean with its ten
accessors intact. **The class name is not the problem** — it sits in exactly those four places in
both a working and a broken control.

## 3. Where the route ends

### `lvai_describe_project` does not report class inheritance

Its `parent` field is the **owning library**, not the base class. Measured on NI's own hierarchy:
`Circle Message.lvclass`, which derives from `Draw Message.lvclass`, reports
`"parent": "Draw Messages.lvlib"`. So a class with no owning library reports `""` whatever it
inherits from, and nothing in the gRPC interface confirms that a `Parent Libraries` item resolved.
The `.lvclass` file stays the only source, as `lvlib-lvclass-structure.md` says.

### AIXML cannot author a class-typed terminal — so it cannot author a member VI

Both spellings are refused by name, `Error 53`:

| `type=` | message |
|---|---|
| `Auto.lvclass` | `Unrecognized or unsupported attribute set in Control with UID 10` |
| `ref{UDClassInst}` | **`Control with type=UDClassInst is not supported`** |

The type grammar in `aixml-reference.md` §5 lists `ref{UDClassInst}` as *a reference to a user-defined
class instance*, which reads as though it were available. It is not, for a `Control` or an
`Indicator`. Every class member VI — accessor, constructor, dynamic dispatch method, override — has
a class terminal on its connector pane, so **no class member VI can be generated through AIXML.**

**And the PLACEHOLDER route does not lift this** — which is the first thing a reader who knows
`lvai_placeholder_subvi` will reach for, because that tool exists precisely to give AIXML a call
target it is otherwise refused. It cannot help here: the stub is a **pane clone**, generated through
AIXML, so cloning a class member's pane hits the same `UDClassInst` refusal. Measured 2026-08-28 on
`Read Name.vi`:

```
errorKind: stubRefused
  Control with type=UDClassInst is not supported
  Indicator with type=UDClassInst is not supported
```

So no generated VI can call a class member **as a static subVI**, and the slot pattern is no escape —
the plug it swaps in needs the same pane. `docs/labview-unit-testing.md` §3a has the consequence for
tests.

**This sentence used to read "no generated VI can call a class member either", without the
qualifier, and that is wrong.** The refusal is about a class-typed *terminal*, so it binds the static
call and nothing else. Measured 2026-08-29: a generated VI drove twelve accessors of a three-class
hierarchy through **VI Server** — `Run VI` runs a dynamic dispatch accessor top-level, `Ctrl Val.Get`
hands its class output back as a Variant, and `Ctrl Val.Set` puts that Variant into the next
accessor's class input. The object is never a wire, so no terminal is ever class-typed and the whole
helper is plain strings. `docs/labview-unit-testing.md` §3c has the diagram, the four traps and the
green Caraya run.

**And the static call is reachable too — `{LV.SubVI}` `Replace` re-types the wires.** AIXML cannot
author the `Call`, but LabVIEW's own "Replace with a VI from disk" can put the accessor into a node
that AIXML *was* allowed to create, and unlike a pylabview link retarget it does not need the two
panes to be type-identical. Measured 2026-08-29: twelve properties over three classes, every accessor
an ordinary static subVI call, `failures="0"`. The catch that makes it non-obvious is that a **dynamic
dispatch input is a required terminal**, so each chain also needs a class constant — authored as a
path constant, converted with `{LV.Constant}` `Replace`. `docs/labview-unit-testing.md` §3d.

### The donor route for a member VI is blocked by two blocks pylabview cannot parse

Copying an existing class member VI and renaming the class looks like a string edit, and in the main
XML it is — three occurrences, one of them the readable type descriptor:

```xml
<Library>Circle Message.lvclass</Library>
<TypeDesc Type="Refnum" RefType="UDClassInst" MultiItem="1" Label="Circle Message">
  <Item Text="Circle Message.lvclass" />
```

But the class link also lives in `LIfp` and `LIvi`, and pylabview parses **neither**:

```
Block b'LIfp' section 0 parse exception:
  LinkObjUDClassDDOToUDClassAPILink b'FPPI' Offset List length 16711680 exceeds limit
Block b'LIvi' section 0 parse exception:
  List of LinkObjects incorrectly ended with 0 after b'VIPI'
```

Both are copied through verbatim — which is what makes the round trip lossless, and what makes the
rename impossible here. The two blocks hold four more copies of the name, in length-prefixed `PTH0`
path records inside offset lists that pylabview never decoded:

```
LIfp 194 B -> ['FPHP', 'FPPI', 'PTH0', 'Circle Message.lvclass', 'DDPI', 'PTH0', 'Circle Message.lvclass']
LIvi 144 B -> ['LVIN', 'VILB', 'PTH0', 'Circle Message.lvclass', 'VIPI', 'PTH0', 'Circle Message.lvclass']
```

A same-length name would swap byte for byte. Any other name means rewriting length prefixes and the
offsets that point past them, by hand, in a block nothing here can validate. That is the wall.

**So a class can be created with its data, and its methods cannot** — but the scripting route is no
longer untested. §5 records what it can and cannot reach.

### A TYPEDEF FIELD loses its binding — NI's own provider de-links it

**Measured 2026-08-28.** `lvai_create_class` refuses an enum, cluster or array field by name, so a
field whose type is a `.ctl` has no supported route. NI's provider can still be driven directly, and
it half works — which is worse than failing, because the half that is missing is invisible.

A `.ctl` is a VI whose front panel holds exactly one control: the typedef's own. So
`Message Maker.lvlib:Add Member Data to Private Data Control.vi` can be handed that control's
reference the same way it is handed a carrier's, by opening the `.ctl` with `Open VI Reference` and
reading `Front Panel` → `Controls[]`. Every node needed is already in `scripts/lvai_create_class.xml`;
drop `Add Class to Project` from it and the rest is the sequence unchanged.

**The result compiles.** The field lands with the typedef's control label as its name and the wrapped
type as its type. Reproduced on two typedefs of different shape: a U16 enum, and a `double` - so the
de-linking is not specific to enums. The private data control passes
the §2a check that matters: `Execution State="1"`, `BadDDO="0"`, `BadCompile="0"`, and an accessor
generated against it comes out on exactly the flags of a known-good one.

**And it is not the typedef.** The private data control carries no `Type="TypeDef"` wrapper and no
mention of the `.ctl` anywhere — not in `VCTP`, not in the front-panel heap, not in any sidecar of
the extracted bundle. The provider took the *type* and dropped the *identity*. Editing the `.ctl`
afterwards does not reach the class.

**VI Server cannot put it back.** The catalogue offers exactly two typedef methods, on every control
class — `Discon Typedef` and `Update Typedef`, disconnect and refresh — and every `Typedef:*`
property (`Is Typedef?`, `Typedef:Path`, `Typedef:VI`, `Auto-Update From Typedef`) is read. There is
no *connect*. Binding a control to a typedef is an IDE gesture with no scripting equivalent, so a
route that starts from an unbound control cannot finish.

Which leaves two honest answers to "add a typedef field":

- **the IDE** — open the class's private data control and drag the `.ctl` into the cluster, or
  right-click the member and replace it with the `.ctl`. Then regenerate that field's accessors, so
  they carry the typedef instead of the copy.
- **the provider route above**, when a correctly *typed* field is enough and the binding is not
  wanted. Say which one was done: the two are indistinguishable from `lvai_describe_class`, whose
  `privateDataBytes` moves either way.

`docs/aixml-reference.md` §5 has the general form of this — no route through AIXML carries a typedef
in either direction, and `pylv_route` does not warn about it.
#### The transplant, settled by a controlled pair — 2026-08-28

The IDE gesture was performed on a class that had the de-linked field, with nothing else touched, so
the before and after differ in exactly one thing. Both private data controls were unwrapped out of
the `.lvclass` and extracted. This supersedes an earlier revision of this section, which reasoned
about the blocker instead of measuring it and got the size of it wrong.

**Every heap detail derived beforehand was right.** LabVIEW's own wrapper is the structure lifted
from `Bounds.vi`, down to the boilerplate:

```xml
<SL__arrayElement class="typeDef" uid="152">
  <objFlags>32</objFlags>
  <bounds>(99, 0, 136, 61)</bounds>          <!-- the bounds the plain control had -->
  <partsList elements="3">
    <SL__arrayElement class="label"   uid="154"> … </SL__arrayElement>
    <SL__arrayElement class="stdRing" uid="156"> … </SL__arrayElement>   <!-- the real control -->
    <SL__arrayElement class="annex"   …><rsrcID>3403</rsrcID></SL__arrayElement>
  </partsList>
  <typeDesc>TypeID(4)</typeDesc>
  <MouseWheelSupport>0</MouseWheelSupport>
  <kSLHDefaultValueMatchesCtlVI>True</kSLHDefaultValueMatchesCtlVI>
</SL__arrayElement>
```

`rsrcID 3403` is the same value the donor's annex carries in `Bounds.vi` — the annex is boilerplate
for a `typeDef` object, not something to derive. Three further guesses held:

| guess | outcome |
|---|---|
| the stamp of a consumer of a typedef whose own `Flag1` is `0x0` is also `0x0` | **right** — `Flag1="0x0"`, and the heap object carries no `<stamp>` element at all |
| a loose `.ctl` with no owning library binds by bare name | **right** — one `<Label Text="PFState.ctl"/>`, no library label |
| the heap needs the plain type *and* the `TypeDef`, adjacent | **right** — `Heap 3 = UnitUInt16`, `Heap 4 = TypeDef` |

**What was wrong is the type space, and it is worse than "an insertion renumbers what is above it".**
LabVIEW did not edit the consolidated pool. It **re-emitted** it:

| | before | after |
|---|---|---|
| `VCTP` entries | 45 | 52 |
| heap slice | `IndexShift="14" Count="6"` | `IndexShift="16" Count="7"` |
| `FlatTypeID 0` | `String` | `TypeDef` |

Index 0 changes meaning. Nothing in the numbering is stable across the edit, so there is no local
insertion to script — a transplant would have to reproduce LabVIEW's own consolidation *ordering*,
and the control's three `VICD` sections, which pylabview copies through unparsed, would still
describe the pool from before. That is the wall, and it is the one §2a names.

**So the verdict stands and the reason is now measured, not inferred: the heap half of a typedef
binding is graftable and fully specified above; the type-space half is compiler output that LabVIEW
regenerates wholesale.** Do the gesture in the IDE. The result is healthy — `Execution State="1"`,
`BadDDO="0"`, `BadCompile="0"`, `CtlChanged="0"`.

**But a binding done in the IDE can leave the ACCESSORS STALE ON DISK, and nothing says so.**
Measured on the second of two bindings in one session: the `.lvclass` was written — timestamp moved,
`privateDataBytes` grew, the `TypeDef` in place — while `Read <field>.vi` and `Write <field>.vi`
still carried the field as its bare type with no mention of the `.ctl`. The class and its own
accessors disagreed on the file system. The *first* binding of the same session rewrote every
accessor along with the class, so this depends on what the IDE was asked to save, not on the edit.

A save cycle repairs it: `lvai_close_active_project` saves before closing, and that rewrote exactly
the four accessors carrying a typedef while leaving the three scalar ones untouched. **Read an
accessor back after an IDE binding rather than assuming it followed.** A stale one is not broken, so
it reports nothing — it simply carries the old type until something saves it.

Three bindings' worth of numbers, the third confirmation that the pool is re-emitted rather than
patched: `VCTP` holds 45 entries with no binding, 52 with one, 58 with two, and the heap slice's
`IndexShift` moves 14 → 16 → 17. Each bound field costs an **adjacent pair** in the heap — the plain
type and the `TypeDef` — never a single entry.

## 5. Accessors: the scripting route, measured 2026-08-26

The question is narrow: **an accessor needs a front-panel control whose type is the class.** AIXML
refuses to author one (§3), so the only remaining door is VI scripting from a generated helper. It
is open further than expected and still not far enough.

### VI scripting IS authorable in AIXML

NI's own `vi.lib\Utility\traverseref.llb\Get Class Hierarchy from Class Name.vi` does it, and its
export gives the pattern away: a `Constant` of type `ref{LV.ClassSpecifierConstant}`, a
`Property Node` on `{LV.VI}` reading `Block Diagram`, then

| node | inputs | outputs |
|---|---|---|
| `Open VI Object Reference` | `owner refnum`, `name/order`, `error in (no error)`, `vi object class` | `object refnum`, `error out` |
| `New VI Object` | `owner refnum`, `style`, `position/next to`, `error in (no error)`, `vi object class`, `auto wire? (F)`, **`path`**, `bounds` | `object refnum`, `error out` |

`New VI Object`'s `path` input is the documented way to create a control from a file, which is how
the IDE drops a class control — so this is the shape a solution would take.

### The class list is 296, not 153

`{LV.ClassSpecifierConstant}` carries an `All Types[]` property returning **every VI Server class
name on the station with its parent id**. Read through `scripts\lvai_class_names.xml` it answers
296 classes, of which **143 are absent from `vi-server-methods.tsv`** — that catalogue is harvested
from the AI add-on's own usage, so it only ever contained what the add-on happened to call. The full
list is `vi-server-classes.tsv`; re-harvest it after a LabVIEW upgrade by generating that helper and
running it with `lvai_run_vi_and_read_values`.

Three of the 143 are the ones that matter here:

| class | parent id | what it is |
|---|---|---|
| `LVClassLibrary` | 80 (`Library`) | a `.lvclass` itself |
| **`LabVIEWClassControl`** | 6 | **a front-panel control whose type is a LabVIEW class** |
| `LabVIEWClassConstant` | 16386 | the diagram constant for a class |

### What validates, and what does not

The oracle is `ValidateAIXML` against a negative control, and it is sharp: an invented class answers
`Property Node: Invalid property` with *"The type of the source is void"*, while a real one
complains only about the unwired `reference`. An invented method answers `Invoke Node: Invalid
method`. **The message does not name the offending node, so batch N candidates in one file and
COUNT the lines** — N failures rules out N names in one round trip.

| probed | result |
|---|---|
| `{LV.LVClassLibrary}` → `Name` | **accepted** |
| `{LV.LabVIEWClassControl}` → `Label` | **accepted** — returns a `Label Refnum`, so the class is real |
| `{LV.LVClassLibrary}` → `Add Item`, `Save` | **both real methods** |
| `{LV.LVClassLibrary}` → `Create Accessor VIs`, `Create Accessors`, `New Accessor VI`, `Add Accessor VI`, `Create Data Member Access VIs`, `Generate Accessors`, `New Member VI`, `Create Data Accessors` | **all 8 refused** |
| `{LV.LVClassLibrary}` → `Remove Item`, `Apply Changes`, `New VI`, `Create VI`, `Add VI`, `Get Items` | all 6 refused |

So **LabVIEW's "VI for Data Member Access" wizard is not exposed as a scripting method** under any
plausible name — it is IDE dialog code, not VI Server. A class can be *modified and saved* through
VI Server (`Add Item`, `Save`), which is more than was known, but the accessor VI itself still has
to come from somewhere.

### The link that is still missing

A `Class Specifier Constant`'s **class is not expressible in AIXML**. NI's own export writes it as
`<Constant _name="csc" type="ref{LV.ClassSpecifierConstant}" value=""/>` — the value is empty, and
which class it specifies was configured in the IDE. Every scripting call that needs a
`vi object class` therefore needs a constant AIXML cannot configure. That is the same shape as the
Timed Loop problem in `CLAUDE.md`: the construct can be created, not configured, and the escape
there was one IDE action per socket.

**Two untried routes remain, in order of promise:**

1. **`New VI Object` with `path`** pointing at the `.lvclass`, if `vi object class` can be satisfied
   another way — `To More Specific Class` takes a `target class` input, and `Open VI Object
   Reference` resolves a constant that already exists on the helper's own diagram, which is how NI's
   VI sidesteps it. A helper generated *once* with a correctly-configured constant would then be
   reusable for every class.
2. **Teaching pylabview to parse `LinkObjUDClassDDOToUDClassAPILink`** (§3), which would make the
   donor-clone route work.

## 5.1 `lvai_create_accessors` - verified against the wizard's own output

**It works, end to end, and the output is indistinguishable from the IDE's.** Ten accessors for
`Rennauto` (five fields, Read and Write each) on 2026-08-26: `ok: true`, `errorCode: 0`, all ten
saved beside the class and all ten registered as members. 74.8 s for the run.

The acceptance test was a pylabview diff of a tool-made accessor against a hand-made one of the same
field type - `Read Team Name.vi` against `Read Manufacturer.vi`:

| | hand-made by the wizard | made by the tool |
|---|---|---|
| front-panel heap DDOs | 2 `stdClust`, 1 `stdString`, **2 `udClassDDO`** | identical |
| connector pane pattern | `0x78` | `0x78` |
| `UDClassInst` refnums | 2 | 2 |
| `LIfp` / `LIvi` | present | present |
| `<Library>` | `Auto.lvclass` | `Rennauto.lvclass` |

Only the library name differs. Note also that `dynamicDispatch` reads `null` for all of them: neither
class file carries `NI.ClassItem.IsStaticMethod` at all, including the fourteen the user made by
hand, so that is the wizard's own behaviour and not a gap in the tool.

`Has Halo` is worth naming: a Boolean field, and `Auto` has no Boolean, so the clone route of the
previous section could never have produced it for want of a type-matched donor. The wizard does not
care.

Confirmed a second time on `Bus` the same afternoon: `ok: true`, ten accessors for
`Passenger Capacity`, `Standing Places`, `Route Number`, `Has Wheelchair Ramp` and
`Vehicle Length m`, all registered. The whole hierarchy then reads

| class | inherits | members | private data |
|---|---|---|---|
| `Auto` | `LabVIEW Object` | 14 (made in the IDE by hand) | 5 329 B |
| `Bus` | `Auto.lvclass` | **10 (this tool)** | 5 376 B |
| `Rennauto` | `Auto.lvclass` | **10 (this tool)** | 5 361 B |

`Read Has Wheelchair Ramp.vi` is the sharpest single piece of evidence that the wizard route was
necessary. Its front-panel heap is `1 stdBool, 2 stdClust, 2 udClassDDO` where the String accessor
carries `1 stdString` in that slot - the DDO class follows the FIELD TYPE. So a clone-and-patch route
would have to both create a `udClassDDO` and swap a `stdString` DDO for a `stdBool` one, and
pylabview does neither.

### Which dispatch an accessor got: read the CLASS file, not the VI

Measured 2026-08-28 by building the same five-field class both ways. The tool's `dynamicDispatch`
becomes the wizard's `vi type` - **0 for dynamic, 1 for static** - and the difference lands in the
`.lvclass`, one line per member:

| `NI.ClassItem.Flags` | dispatch |
|---|---|
| `0` | dynamic |
| `16777216` (`0x1000000`) | static |

> **RETRACTED AS A DISPATCH TABLE, 2026-09-15.** Both rows above were really measured on wizard
> accessors built both ways, and they do not generalise one step past that fixture. The word is not
> a dispatch field: a generated override reads **`33554432`** (`0x2000000`), a genuinely static
> interface member **`1073741832`** (`0x40000008`) with the `0x1000000` bit CLEAR, an interface
> declaration `1073741824`, and hand-built dynamic members `8` and `11`. LabVIEW wrote every one of
> them. Read **`connection=`** out of the VI's export instead — `dynamic` against `required` —
> through `lvai_vi_terminals` for one VI or `lvai_convert_vis_to_aixml` for a whole class in one
> call. The table is kept because it is what was measured; it is fenced because four sessions have
> now tried to make this word answer a question it does not answer.
> `docs/cold-build-weighbridge.md` §3.

**WHAT THE WORD IS - an outside report of 2026-12-02, not re-measured here.** `NI.ClassItem.Flags`
has the layout of the member VI's own `LVSR` +4 execution-flags word (and `NI.ClassItem.State` of
its +24 word), as LabVIEW held them when it last recorded that member - a bit census over 19 430
members of vi.lib and the rest of LabVIEW 2025, formats 8.2 to 25.0. Established bits: `0x20` or
`0x1000000` reentrant (both are used), `0x80` with reentrant shared clones, `0x20000` subroutine
priority, `0xF` the VI's broken reasons when it was recorded. Not established: `0x2000000` and
`0x40000000` among others. Saving the class does not rewrite the word; saving or adding the MEMBER
with the class does. That reads every value above without a dispatch meaning: NI's override
`16777344` is `0x1000080`, reentrant with shared clones; `8`, `11` and `0x40000008` carry
broken-reason bits - members recorded while broken, which is what hand-built members mid-build
were; the wizard's "static" `0x1000000` is a reentrant accessor. It stays a word NOT to read for
dispatch or override questions - now with a reason. If a check ever needs a member's reentrancy,
read the VI's own execution settings, not this cached copy.

**The obvious place to look is the wrong one.** A dynamic dispatch accessor's own
`Execution.DynamicDispatch` reads `"0"` in its extracted bundle - checked on a confirmed-correct
one - so that attribute means something else and taking it for the dispatch marker would report
every accessor as static.

**Dynamic dispatch is the default and should stay it.** `lvai_create_accessors` already defaults
`dynamicDispatch: true`; passing `false` because static is the commoner style for plain data
accessors is a judgement the caller has not asked for, and it cost a full rebuild of twelve
accessors here.

### Rebuilding accessors: strip the members too, or LabVIEW hunts

Deleting the accessor `.vi` files is not enough. Their `<Item>` entries stay in the `.lvclass`, and
the next open sends LabVIEW looking for twelve missing files - a modal search dialog, which stops
every scripted call until somebody dismisses it. Remove the `<Item Name="Read …vi">…</Item>`
blocks as well, then regenerate.

And **`.lvclass` files are CRLF**. A removal pattern anchored on `\n` matches nothing, reports
success and leaves every member in place; it was caught only by counting afterwards.

### LabVIEW GOES DOWN a few minutes after a run, and that is expected

**Predicted by the user before it was measured** - "I suspect that at the end, once everything is
generated, LabVIEW closes itself" - and the process watcher confirms it: a successful run at 13:34
was followed by `GONE` at 13:38:58, with no interaction in between.

The session log for that run carries **14 minidumps** and exactly one repeated signature:

```
source\ThEvent.cpp(213) : DWarn 0xECE53844: DestroyPlatformEvent failed with MgErr 42.   (x15)
```

No `OMAutoClasses` fault this time, so this is a different mechanism from the validation crash in
`labview-crash-signatures.md`: an accumulating failure to destroy platform event objects, one
minidump each, and the process leaves a few minutes later. The three faulting sites seen across
sessions are all NI's - `VI generator.vi`, `Open project application ref.vi`, `ThEvent.cpp` - but the
run is what triggers them.

**Operationally: treat a restart of LabVIEW as part of the operation.** Verify the result
IMMEDIATELY after the call - `lvai_describe_class` reads the file and needs no LabVIEW, so the check
survives the shutdown - and expect to bring LabVIEW back before doing anything else. For a
once-per-class operation that is tolerable; it is not something to run in a loop over a large
hierarchy without restarting between classes.

### Are the helpers actually IN MEMORY? Measured, and the answer is no

The user pushed back on the restart: taking the VIs out of the project should be enough, and *you can
check what is still in memory*. That last part was the useful half - `{LV.Application}` carries
`Application:All VIs In Memory`, and `scripts/lvai_vis_in_memory.xml` reads it in both instances.

| instance | VIs held | what they are |
|---|---|---|
| the addon's (default, no application reference) | 404 | **every one** from `LV AI gRPC Service.lvlibp`; not a single loose VI |
| the IDE's (`Project:Active Project` then `Application`) | 37 | **all loose, and all class members** - `Auto.lvclass:Read …`, the `.ctl`s, nothing else |

**Neither helper is in the IDE's instance** - the instance the Project Explorer belongs to. So the
project item is a stale entry rather than a loaded VI, which is what the user suspected, and
`Close Reference` in the runner does release the target after all.

**One caveat that stops this being a complete answer.** The probe VI itself was running while it
measured and appears in *neither* list, so there is a third application instance neither query
reached. For the addon list that means absence proves nothing. For the IDE list it changes nothing:
that list is complete, readable, and contains no helper.

**And the class needed to act on it is real.** `{LV.ProjectItem}` is absent from all 154 catalogued
classes, but NI's own `CLSUIP_GetProjItemOfMemberVI.vi` exports as
`type="{LV.ProjectItem}"` with `fields="read+Name"` and a `target="Get All Descendents"`. So the
spelling is settled without guessing; what is still unknown is the method that takes an item out of
its project.

**Could the helper skip the project entirely? No - `Open VI Reference` refuses a `.lvclass`.** Worth
testing, because the project is what attaches the helper as an item AND what forces the
"project must be active" precondition: if the class reference came from the path, both problems
would vanish together. Measured 2026-08-26 with `scratchpad/probe_classref.xml`, which opens the
path and casts to `{LV.LVClassLibrary}`:

```
Error 1059 at Open VI Reference     VI Path: C:	emp\demoahrzeuge\Auto\Auto.lvclass
```

So a class reference is only reachable through `Project:Active Project` and
`CLSUIP_GetAllClassesInProject.vi`, the helper cannot avoid touching the project, and the adoption
follows from that rather than from anything avoidable.

**The NI forum confirms the approach; the installed code does not name the method.** The user
supplied
`forums.ni.com/t5/Example-Code/Programmatically-Delete-Item-from-Project-or-LVLIB-in-LabVIEW/ta-p/3498653`,
which describes exactly this - find the item by name in the project or library, then delete it
through Invoke and Property nodes - but the names live in an attached VI rather than in the page,
and a VI from a forum is not something to download onto this machine.

The installed provider tree was the better source and is now exhausted:

| VI | what it gave |
|---|---|
| `CLSUIP_CopyVIProjectItemHierarchy.vi` | `{LV.ProjectItem}` `target="AddItem"`, `read+Owned Items[]` |
| `CLSUIP_GetProjItemOfMemberVI.vi` | `{LV.ProjectItem}` `read+Name`; `{LV.LVClassLibrary}` `Get All Descendents` |
| `lvdesktop.llb/CDP_DeleteItems.vi` | interface only: `Project Ref` is `ref{LV.Project}`, items arrive as `array{string}` |
| `ZBUIP_Remove_Include_Item_Full.vi` | interface only |

**Provider diagrams do not export** - both delete-related VIs came back with a connector pane and no
nodes at all - so the method name cannot be read out of them. `CDP_DeleteItems.vi` taking a
`ref{LV.Project}` rather than an item reference is still a useful hint about where the method sits.

**A warning about aggregating exports.** Grepping every `target=` in the scratch directory produced a
list of twenty-odd methods on `{LV.LVClassLibrary}` and `{LV.ProjectItem}` that looked like a
discovery and was mostly this session's own discarded guesses sitting in probe files. Only two
entries in that list are NI's, and only because they were read from a named export. Attribute a
harvested name to the file it came from, or it is worth nothing.

**And it is now a one-liner, because a client round trip is too slow for this station.** The probe
needs one second of live service and could not get it: an MCP call after `--ensure-labview` was too
late, chaining `--validate` in the same shell run was too late, and pinning the port with `--port` was
too late as well. The service reports ready and is gone before the next process starts.

So `LabVIEWMCP --validate <file.xml>` exists now - it prints `errorCode 0` or `1`, reports an
unreachable service as `-1` instead of throwing, and loops over a directory of probe files. When the
addon behaves, the whole sweep is:

```
for f in cand/c*.xml; do LabVIEWMCP --validate "$f"; done
```

`c0` must answer `1`. Any candidate answering `0` is the method.

**The experiment is written and ready to run in seconds** - `scratchpad/cand/c0..c4.xml`, one
candidate per file so `errorCode` alone decides, `c0` being a nonsense method that proves the check
is live. Candidates: `RemoveItem`, `Remove From Project` and `Destroy` on `{LV.ProjectItem}`, and
`Remove Item` on `{LV.Project}`.

**Every probe of an uncatalogued class has cost a LabVIEW life.** Four attempts at the `RemoveItem`
question, four disappearances with the `OMAutoClasses` signature - including this one, which died
right after the `{LV.LVClassLibrary}` cast above ran successfully enough to return its error. The
probe file is written and waiting (`scratchpad/probe_removeitem.xml`, one candidate and one negative
control) but it has never reached LabVIEW alive.

**The method vocabulary is harvestable from NI's exports, and that needs no probing.** Exporting
provider VIs that touch project items and reading their `target=` and `fields=` attributes gives the
names verbatim:

| on | what NI uses | from |
|---|---|---|
| `{LV.ProjectItem}` | `target="AddItem"` - **no space** | `CLSUIP_CopyVIProjectItemHierarchy.vi` |
| `{LV.ProjectItem}` | `fields="read+Name"`, `fields="read+Owned Items[]"` | same, and `CLSUIP_GetProjItemOfMemberVI.vi` |
| `{LV.LVClassLibrary}` | `target="Get All Descendents"` | `CLSUIP_GetProjItemOfMemberVI.vi` |

`AddItem` settles the naming convention, so the removal counterpart is almost certainly `RemoveItem`
in the same style rather than `Remove From Project`. **That last step is still unverified** - the
probe for it needs a live LabVIEW and had not run when this was written.

**Finding that method costs a crash, and the crash happened while finding this out.** Probing means
validating AIXML that names uncatalogued VI Server classes, which is precisely the `OMAutoClasses`
trigger in `labview-crash-signatures.md` - and LabVIEW left again minutes after this measurement,
with that signature twice in the log. So the restart route stays the shipped one until someone is
willing to spend a few deliberate crashes on the probe.

### `--finish-project`: the end-of-job step that actually removes them

The user pressed the point twice, and rightly: BOTH helpers get adopted -
`lvai_create_accessors.vi` and `lvai_run_and_read.vi`, the runner too, since `Run VI` is called on
it. Leaving them in the project means leaving them in memory, which is the state every other
problem on this page grows out of.

```
LabVIEWMCP --finish-project <path.lvproj>
```

does the whole sequence and reports the resulting item list:

1. strip helper items from the `.lvproj` (idempotent; anchored on the URL pointing into the helpers
   directory, never on the name)
2. close LabVIEW - **this is the "Close"**, and the only one available
3. start it again and wait for the service
4. reopen the project, whose tree is now rebuilt from the stripped file

Measured end to end: 26 s, and the answer came back with `Auto.lvclass`, `Bus.lvclass`,
`Rennauto.lvclass`, `Dependencies`, `Build Specifications` and nothing else.

**It deliberately does not save the project**, which is the one part of the user's proposal that was
not implemented as asked. Saving it right after an accessor run killed LabVIEW once, and there is
nothing legitimate pending anyway: the classes are written by `Save All This Library` and the
`.lvproj` by `lvai_create_class`. The only thing a save would persist is the helper items - the very
thing being removed.

**A restart rather than a close, because a close is not reachable.** `lvai_close_vi` writes a
front-panel window's `State`, and a helper run through a VI reference has no window - Error 1149.
The catalogue has no unload method across 3 078 entries and no project-item class at all, so there
is nothing to invoke. What makes the restart sufficient is that the items live only in memory: the
file never carries them unless something saves it.

### LabVIEW adds every VI it generates to the active project, and that is the real mess

The helper item was only the visible half. Measured 2026-08-27 while running an additive load test -
forty rounds, each creating a new class - the Project Explorer filled up with

```
Load1-privatedata.vi   [Warning: has been deleted, renamed...]
Load2-privatedata.vi   [Warning: has been deleted, renamed...]
...
```

**Nothing in this repository listed those VIs.** `lvai_create_class` generates its scratch cluster VI
into `%TEMP%\LabVIEWMCP\classes\...` and deletes it straight after; it never touches the project
with it. LabVIEW puts every VI that `ConvertAIXMLToVI` produces while a project is ACTIVE into that
project's tree, and when the file then goes away the entry dangles.

So the rule is general and worth knowing before generating anything in bulk: **a generation is a
project modification.** Forty classes produced eighty stray rows - forty dangling `-privatedata.vi`
VIs and forty `Load<n>.lvclass` items whose directories had been removed.

`StripHelperItems` now handles both, and the second kind cannot be caught by name:

| kind | how it is recognised |
|---|---|
| our helper VIs | URL under `LabVIEWMCP/helpers` - the path, never the name, so a user VI called `lvai_something.vi` survives |
| anything dangling | the URL resolves to a file that is not there, whatever the item's Type |

The dangling check needs the project's own path, because a `URL` resolves against the FILE that
carries it treated as a directory - the leading `..` pops the `.lvproj`'s name rather than a
directory. Resolving it wrong would delete live items, so the check is skipped entirely when no
project path is passed.

**And a process lesson from the same run, which was worse than the mess it made.** The load test
reported `cls=false acc=false ec=1055` on round ONE - no active project - and then carried on for
forty more rounds doing nothing useful while polluting the tree. A loop that measures something must
stop when its own precondition fails; this one had no such check, and forty wasted rounds is the
cheap version of that mistake.

### Why the helper sticks in the project, and what cannot be done about it

The user saw `lvai_create_accessors.vi` as a top-level item in the Project Explorer and asked for it
to be gone at the end. Chasing it produced two measurements worth keeping.

**The item is real but in memory only.** A check of the `.lvproj` on disk called the project clean,
and that was true at the time: LabVIEW holds the item unsaved. Forcing a save wrote it out as
`URL="../../../../Users/…/Temp/LabVIEWMCP/helpers/lvai_create_accessors.vi"` - a path that dangles
on any other machine. So the on-disk strip is worth doing, and `lvai_create_accessors` does it.

**Evicting the helper from memory is NOT reachable through this interface.** That is the root cause
rather than the symptom, so it was worth an attempt, and the attempt failed for an instructive
reason. `lvai_run_and_read.vi` opens the helper by path and runs it through a VI reference; a VI run
that way never gets a front-panel WINDOW. `lvai_close_vi` works by writing
`Front Panel Window:State` = `Closed`, so it answers **Error 1149** - no window to close.

Measured on a helper the project HAD adopted, so the usual suspect is ruled out: this is not the
membership precondition failing. And the VI Server catalogue carries no unload method across its
3 078 entries. What remains is closing the project **discarding changes**, or restarting LabVIEW.

`lvai_close_vi`'s hint used to fold 1149 into the membership failure and now reports its own cause.

**`Run VI` takes TWO parameters and the runner was wiring one.** The user asked whether the method's
own documentation had been taken into account; it had not. The harvested catalogue is unambiguous and
needed no web page:

```
{LV.VI}  |  Run VI  |  Wait until done; Auto Dispose Ref
```

`Auto Dispose Ref` was left at its default. It **must** be false here, because `Ctrl Val.Get All`
reads through the same reference AFTER the run and a disposed reference would take the values with
it - so the default happened to be right. It is now wired explicitly anyway, with a diagram comment
saying why, because relying on an unstated default is the same shape of mistake as setting
`readLines` without `count`.

**It is not the leak.** Measured immediately after: one accessor run plus two helper generations
produced **9** `DestroyPlatformEvent` failures, against roughly 12.7 per run before the change. The
operation mixes differ too much for that to be a real reduction, and the failures are still there.
Worth recording as a ruled-out hypothesis rather than a fix.

**The `Open VI Reference` in the runner takes no `options`, and that is the open question.** Opening
by path with default options returns a reference to whatever is already in memory, so the run uses
the loaded copy rather than the file - which is also the "two versions in memory" trap. Whether an
options bit avoids the association is unmeasured, and the value was NOT guessed: `0x08`
("prepare for reentrant run") was proposed and rejected by the user, the NI page for the function
renders as a navigation shell with no content, and `glang.chm`'s pages are compressed beyond a
`grep`. It needs the value read off Context Help.

### Building a big class in slices, and four traps on the way there

`lvai_create_accessors` takes `fromField` and `fieldCount`, because one call for a 7-field class
does not fit an MCP client's patience. The
`field count` answer is the WHOLE cluster and `fields in this call` is the slice, so a caller can see
how many calls are still needed.

**The per-field cost is not constant, and the first measurement of it was misleading.** 11.1 s per
field was measured on an empty class and read as a flat rate - "so 4 fields is already marginal and 3
is comfortable", which this section said until 2026-08-27. It grows, because `Save All This Library`
checks the whole library on every field:

| members in the class when the field is built | cost of that field |
|---|---|
| 0 | ~11.5 s |
| 6 | ~20 s |
| 12 | >30 s |

So against a client that gives up near 60 s, **three fields fit the FIRST call and two fit any of
them** - which is why `fieldCount` defaults to 2 rather than 3. A 7-field class is `fromField` 0 with
3, then 3 and 5 with 2. `Array Subset` clamps a length past the end, so a bigger number is harmless
in itself; it may just not come back in time.

**Do not compute the next offset by hand.** Every answer carries `membersBefore`, `membersAfter` and
`nextFromField`, all read off the `.lvclass` FILE rather than from the run - so they are true whether
or not the answer arrived, and `nextFromField == fieldCount` is how a caller knows the class is
finished. On a timeout the recovery is the same call with `fromField` = `memberCount / 2` from
`lvai_describe_class`, never a retry of the slice that timed out.

**A METHOD NAMED `Read <X>.vi` IS NOT HALF AN ACCESSOR PAIR - fixed 2026-10-26.** The resume
(`fromField -1`) grouped members by name alone, so an interface override `Read Value.vi` built
before the accessors of a class with no field `Value` read as a field whose `Write` was missing, and
every resume was refused: `errorKind: halfBuiltAccessors`, `halfBuiltFields: ["Value"]` - measured on
the verification build's `TemperatureSensor.lvclass` (fields Raw Value, Gain, Offset), worked around
there with an explicit `fromField`. A Read-only run had the same fault as an OFFSET: the method
counted as a finished field, so the resume would have skipped the first real one. The tool now reads
the private data's field labels off the file first (`PrivateDataFields`, pylabview, no LabVIEW) and
counts `Read/Write <X>.vi` only where `<X>` is a field; a real orphan beside the method is still
refused. `accessorsCountedBy` in the answer says which rule ran - names alone when the labels could
not be read. The real class file is the test fixture
(`tests/LabVIEWMCP.Tests/Fixtures/accessor-resume`), not a list written to match the fix.

**The client's ceiling is EXACTLY 60 s, and it is not raisable from `.claude/settings.json`.**
This was written as "a client that gives up near 60 s" for weeks, from inference. Measured 2026-08-27
off the client's own MCP log at
`%LOCALAPPDATA%\claude-cli-nodejs\Cache\<project>\mcp-logs-labview\*.jsonl`:

```
Tool 'lvai_create_accessors' failed after 60s: Error: Request timed out
```

**28 aborts in that log, every one of them at 60 s** - 26 reading `60s`, 2 reading `61s`, which is
rounding - across nine different tools. No other value ever appears, so it is a fixed ceiling rather
than a load-dependent one. Three things follow, and each rules out a suspect:

- **It is not ours.** `lvai_create_accessors` carries `timeoutSeconds = 600`, and a deadline of ours
  surfaces as JSON with `errorKind: "rpc"`, `DeadlineExceeded` and a hint. The bare
  `Error: Request timed out` is the client's wording, in the client's log.
- **Raising it in project settings does not work.** `"env": {"MCP_TOOL_TIMEOUT": "600000"}` in
  `.claude/settings.json` reaches the process - it is visible in the environment of a tool subprocess -
  and aborts still land at 60 s in the same session afterwards. The likely mechanism, stated as a
  hypothesis rather than a finding: the `env` block is applied to tool subprocesses while the client's
  own timeout logic never reads it. The client's bundle is not readable from here, so this is where
  the evidence stops.
- **Server start-up is a separate timer** and also unmoved: the log opens each connection with
  `Starting connection with timeout of 30000ms`.

So slicing is the fix, not a workaround for a mistake of ours: the ceiling cannot be lifted from this
side, therefore a call has to fit under it. That is what `fieldCount = 2` buys.

**While a timed-out call may still be running, poll the CLASS FILE, not LabVIEW.** Firing the next
slice into a helper that has not finished is the concurrent-access case that returns
`errorCode -1 unreachable`, and the class file settles at the true count within seconds of the helper
finishing - six samples ten seconds apart is enough to see it stop moving. Two readings that look
alarming during that window are not:

- **`Get-Process LabVIEW` reporting `Responding = False`.** The UI thread is not pumping messages,
  which a long scripting operation does routinely. `lvai_status` answering normally at the same moment
  is what says LabVIEW is working rather than wedged - measured on round 4, where `Responding` was
  back to `True` thirty seconds later and the next slice ran in full.
- **A member count lower than the slice asked for.** Read it again. Round 4's timeout showed 4
  members immediately and 6 a few seconds later; the helper had finished all three fields.

**Verified end to end over MCP alone: five cold rounds, 7 slices each, 34 of 35 answered** - one
timeout in round 4, recovered from `memberCount / 2` with no duplicate and no gap, and every round
ending on the same numbers -
`Auto` 14 VIs and 14 members, `Bus` and `Rennauto` 10 and 10, zero `" 2"` duplicates, zero VI items
left in the `.lvproj`, zero dangling members, LabVIEW up after every round. `docs/labview-crash-signatures.md` has the run
table and, more usefully, why round 3's single minidump and two `DestroyPlatformEvent` warnings are
the helper's own cross-context refnum cleanup rather than a fault.

**The library is saved after every field**, not once at the end. Before that, two client timeouts
each left 12 of 14 accessor VIs on disk with **0** registered in the `.lvclass` - files no class file
mentioned. After it, the same interruption left 12 on disk and **12 registered**: a smaller class,
not a broken one.

Getting there cost four mistakes worth writing down, because each one looked like the feature not
working:

| what happened | actual cause |
|---|---|
| asked for 4 fields, got 6 | the new CONTROL was called `field count` and an INDICATOR already had that name. `Ctrl Val.Set` reached the indicator, the control kept its default. **A control and an indicator may not share a name.** Renamed to `take fields` |
| asked for 2 fields, got 4 | `virtual folder` was empty and sat BEFORE the new inputs. The runner joins names and values with newlines and pairs them BY POSITION, and an empty value does not survive the helper's split - so every later input landed on the wrong control. Latent for as long as the empty value happened to be LAST |
| asked for 4 fields, got 14 | the MCP tool SCHEMA in the session predated the new parameters, so `fieldCount` was dropped before it reached the server and the default 1000000 applied. A new parameter needs a client restart, exactly like a new tool |
| a reset class produced `Read Manufacturer 2.vi` | deleting the VIs on disk does not remove them from LabVIEW's memory. The wizard still saw the name taken. **Stop LabVIEW before resetting**, or the next run suffixes everything |

The one that took longest was the third, and the discriminator was worth the trouble: the same inputs
passed straight to `lvai_run_vi_and_read_values` honoured the slice (`fields in this call` = 1) while
the tool call ignored it. Same helper, same names - so the fault had to be above the helper, in the
argument binding.

### Round 6: two traps a green run never shows

Six cold rounds in, the procedure was believed settled. Round 6 produced the same 34 VIs and 34
members as the five before it - and exposed two faults that every earlier round had been quietly
walking past, because a passing result hides them.

**`classPathsSeen: []` means NO ACTIVE PROJECT, and that is a different fault from a misspelled
path.** After the timeout in round 6 the next call answered:

```
classIndex: -1,  classPathsSeen: [],  membersBefore: 6,  nextFromField: 3
```

`classPathsSeen` is the diagnosis, not `classIndex`. An EMPTY list means
`CLSUIP_GetAllClassesInProject.vi` found no classes at all - so no project is active - while a
POPULATED list means the path is misspelled. The two need opposite fixes, and the hint used to give
the path advice for both, which sends the reader hunting a spelling that is correct.

**It is NOT the timeout that causes it, and round 6's conclusion that it was is withdrawn here.**
That round reasoned: the client aborts at 60 s, LabVIEW kills the helper mid-run, the helper's three
reference closes sit at the END of the diagram, so the project reference is never released and the
project stops being active. Plausible, structural, and wrong - **round 7 timed out too and the next
call went straight through**, `classIndex: 2`, no re-open needed.

What actually differed is the round, not the timeout. **In round 6 the project had never been properly
opened at all**: every `lvai_open_file` call that round was malformed (see below), so the only thing
that ever loaded the project was `lvai_describe_project`, a READ tool. That is enough to read a
project and not enough to leave one active - so when the aborted helper let go, nothing held it. In
round 7 the project was opened through `lvai_open_file(projectPath, projectName)` and it survived the
abort untouched.

So the rule is about how the project was opened, not about what went wrong afterwards:

| how the project got into LabVIEW | survives an aborted helper run? |
|---|---|
| `lvai_open_file` with `projectPath` **and** `projectName` | **yes** - measured, round 7 |
| loaded incidentally by a read tool such as `lvai_describe_project` | no - measured, round 6 |

And the recovery is the same either way, because it is cheap and idempotent: **re-open the .lvproj,
then resume from `nextFromField`.** What changed is that re-opening is a fix for a project that was
never open, not a ritual to perform after every timeout.

This is the fifth time in this repository that one measurement has been generalised into a mechanism
and the next measurement has refused it. The tell was available and ignored: round 6 had a second,
unrelated fault running at the same time, so nothing that round should have been attributed to a
single cause.

**And the first slice after a LabVIEW restart is the slow one.** The 60 s abort in round 6 hit
`fromField 0, fieldCount 3` on an EMPTY class - the cheapest slice by the cost curve above, about
35 s warm. Cold it exceeded 60 s, because `MemberVICreation.lvlib` and `lv_icon.lvlibp` load on first
touch. So the cost curve has a second variable: **`fieldCount` 3 is safe only when the wizard is
already warm.** After a restart, make the first call a 2, or accept that the first one may time out
and be resumed. Its work is not lost - the poll showed 6 VIs and 6 members ten seconds later.

**`lvai_open_file` has no `filePath` parameter, and the failure lies about it.** Three calls of
`lvai_open_file(filePath: "…\Fahrzeuge.lvproj")` returned:

```
Error 7 occurred at ... OpenFile.vi
LabVIEW: (Hex 0x7) File not found.
```

for a file that exists, while `lvai_describe_project` read the very same path string with
`errorCode 0`. The cause is the server's own near-miss argument folding, which is a help for
`vi_path` -> `viPath` and a trap here: `filePath` folds onto **`viPath`**, so LabVIEW was asked to
open a `.lvproj` as a VI and correctly reported no VI there. `projectPath` **with** `projectName`
returned `No Error` immediately.

The diagnosis went to the disk, then the XML, then `.lvproj` URL resolution, before reaching the
argument name - so the tool now refuses a `.lvproj` in `viPath` (and a `.vi` in `projectPath`) before
the call leaves, and names the parameter to use. Both guards are tested.

### Descriptions yes, icons already correct

**The accessors get a VI description, written inside the loop.** `write+VI Description` on the same
property node that reads the name - the reference is in hand there, which is the cheap moment. Read
and Write get different text. Worth noting because the catalogue disagrees:
`docs/vi-server-properties.tsv` lists `{LV.VI}  VI Description` as **read**, and the write validates
and works. The TSV's access column is not authoritative.

**The icon is NOT missing, and this was nearly "fixed" on a false premise.** A tool-made
`Read Manufacturer.vi` and a wizard-made one have byte-identical `ICON.png` - md5 `2a24083b5bdc1226`,
915 bytes both. The wizard already draws it: `CLSUIP_OverlayRWOnIcon.vi`,
`CLSUIP_InitializeClassIcon.vi` and `CLSUIP_AddIconBorderIfNeccessary.vi` are all in the provider.

It *looks* empty because the R/W overlay sits on an **empty class icon**: this document's own recipe
says "No `NI.Lib.Icon` ... is needed" for a class to load, and `lvai_create_class` writes none. So the
gap is one level up - give the CLASS an icon and every accessor inherits it - and it belongs to
`lvai_create_class`, not here. Neither the hand-made accessors nor the generated ones carry a
description either, so that gap was real and is now closed; the icon gap was misattributed.

### Four traps, each of which cost a run

**1. The path match must be case-insensitive.** LabVIEW reported
`C:\Temp\demoahrzeuge\Rennauto\Rennauto.lvclass` while its two siblings came back as
`C:	emp\...`, and `Search 1D Array` is case-sensitive, so the lookup missed a class that was
plainly there. Both sides are upper-cased before the search now. The answer reports
`classPathsSeen` whenever the lookup fails, which is what made this visible at all - a bare
`classIndex: -1` is undiagnosable.

**2. `VI Path` on a freshly created VI is `<Not A Path>`.** So the save path cannot come from it.
It comes from `VI Name` instead - `Rennauto.lvclass:Read Power hp.vi` - with `Match Pattern` on a
greedy `.*A` taking everything after the LAST colon, which also handles a library-owned class
(`Lib.lvlib:Class.lvclass:Read X.vi`). Deriving it from `Strip Path` of `VI Path` gave
`Save:Instrument` an invalid path and it cancelled with error 43.

**3. Save each accessor INSIDE the loop, while its reference is still held.** The wizard leaves a
new VI in memory with no path; once the reference is gone nothing can place it, and
`Save All This Library` then fails with 43 while a project save gives 1019.

**4. Never run it twice without clearing memory.** An earlier failed run leaves accessors in memory
unsaved and unnamed. The next run then produces `Read Power hp 2.vi` - LabVIEW disambiguating
against the orphan - and `Save All This Library` trips over the orphan with error 43, so the class
file never gets its member list even though all ten VIs reached disk. Restart LabVIEW or close the
project, delete the half-made VIs, run once. This is the general rule the user stated: **close a VI
you created before creating or editing it again**, or two versions compete in memory.

### The accessor wizard IS callable - it is provider code, not IDE-only

Asked on 2026-08-26 whether the project provider carries the function, which is the right question
and turns out to be yes. The wizard behind "New >> VI for Data Member Access" is ordinary G code
under

```
resource/Framework/Providers/LVClassLibrary/NewAccessors/
```

**The entry point is `CLSUIP_CreateNewAccessor.vi`.** Its bundle names exactly four callees -
`Can Script Property Accessor.vi`, `CreateBaseScripter.vi`, `ScriptAccessorVIs.vi`, `GetVIRefs.vi` -
which are the four PUBLIC members of `AccessorCreation.lvlib:BaseAccessorScripter.lvclass`. So that
one VI is the whole wizard body, and it reads `Protected="0"`: not password protected, therefore
callable.

Calling the entry point rather than `ScriptAccessorVIs.vi` directly is the better move, and the
reason is structural: the scripter class object (`BaseAccessorScripter in`/`out`) is wired INSIDE
`CLSUIP_CreateNewAccessor.vi`. A caller never touches a class wire, so a helper VI is a single
`Call` node - which matters because AIXML cannot author a class terminal at all.

Its inputs, read out of the VCTP with pylabview (no LabVIEW needed):

| terminal | type | note |
|---|---|---|
| `LVClassLibrary Ref` | Refnum `LVObjCtl` `0x0055` | the `.lvclass` |
| `PDC Item Refnum` | Refnum `LVObjCtl` | the private data control's project item |
| `Ctl Refnum` | Refnum `LVObjCtl` `0x0006` | the field to accessorise |
| `VI Type` | enum `UnitUInt32` | **`Dynamic` = 0, `Static` = 1** |
| `Virtual Folder Name` | String | |
| `Create as Properties` | Boolean | |
| `Make available through Property Nodes` | Boolean | |
| `Include error terminals` | Boolean | |
| `Make Class Terminals Dynamic` | Boolean | |

and it returns `Read VI` and `Write VI` as VI refnums plus `error out`.

**`Make available through Property Nodes` (`makeAvailableThroughPropertyNodes`) - LVOOP
properties, measured 2026-11-24 (issue #153).** Run on `Motor` (`Speed`, `Name`) with no folder and
on `Pump` (`Flow`) with `virtualFolderName: "Properties"`. Each field becomes an item
`Type="Property Definition"` named after the field, carrying `NI.ClassItem.Property.LongName`,
`ShortName` (both the field name) and `SortKey -1`, with the Read and the Write VI listed INSIDE it
- at the class root without a folder, inside `<Item Name="Properties" Type="Folder">` with one. That
is exactly the shape of NI's `vi.lib\net\SFTP\File Attributes\File Attributes.lvclass`, whose
properties a caller reads as `Properties:Name`. The accessors are otherwise the same: dynamic
dispatch, source-only, members of the class (`lvai_describe_class` lists them as before - it walks
into the Property Definitions). A CALLER is generated on the pylabview backend:
`<Node _name="Property Node" type="{Motor.lvclass}" fields="write+Speed,read+Name">` on the class
wire, measured by writing and reading back through it (aixml-backends.md, "Class property nodes").

**What is still unmeasured is how to OBTAIN those three refnums.** The VI Server catalogue has no
library class and no project-item rows at all - `grep`ped both TSVs - which is the same hole
`{LV.Project}` sat in before it was probed. The technique that closed that one applies here:
`ValidateAIXML` accepts a real method name and rejects an invented one, so a throwaway AIXML file
settles a name for the cost of one call. That probe needed LabVIEW and NI's validator, which went
with NI's gRPC service on 2026-12-21, so it was never made.

This route is worth preferring over anything in this document that rebuilds an accessor by hand: the
VIs are produced by LabVIEW's own scripter, so they are correct by construction - no `VITS` writer,
no `PTH0` length arithmetic, no unverifiable heap edit.

### 5.0 Use `lvai_create_accessors`

Everything in 5.1 is what that tool does. Call it instead of following the steps by hand:

```
lvai_create_accessors  lvclassPath=…\Rennauto\Rennauto.lvclass
                       [dynamicDispatch=true] [accessUi=R/W] [includeErrorTerminals=true]
```

CLI form `--create-accessors <path.lvclass> [--static] [--access Read|Write|R/W]`, which needs an
active project in the IDE like the tool does - the class reference is found among
`Project:Active Project`'s classes, so a headless run against a closed project answers
`classIndex` -1 rather than working. Read the result back with `lvai_describe_class`.

### 5.1 The working recipe, end to end

Measured 2026-08-26 on `Rennauto.lvclass`: **ten accessors for five fields, created and saved from
generated helpers, structurally identical to ten the IDE wizard had made for the parent class.**
The acceptance test was a pylabview diff of one against the other:

| | IDE wizard, `Auto/Read Manufacturer.vi` | this recipe, `Rennauto/Read Power hp.vi` |
|---|---|---|
| FP heap DDOs | 2 `stdClust`, 2 `udClassDDO`, 1 `stdString` | 2 `stdClust`, 2 `udClassDDO`, 1 **`stdNum`** |
| class refnums | `Auto in` / `Auto out` | `Rennauto in` / `Rennauto out` |
| `<Library>` | `Auto.lvclass` | `Rennauto.lvclass` |
| conpane pattern | `0x78` | `0x78` |
| `.lvclass` item block | `ExecutionSystem`, `Flags`, `InvokeUsage`, `MethodScope` = 1 | identical |

`stdNum` against `stdString` is the only difference and it is the correct one - `Power hp` is a
Double where `Manufacturer` is a String. **Two `udClassDDO`s**, which is the heap object the
pylabview route cannot create.

**Step 1 - get the class reference.** The catalogue has no library class, so the route is NI's own
provider VI, called by bare name:

```xml
<Node _name="Property Node" fields="read+Project\3AActive Project" type="{LV.Application}"
      outputs="Project\3AActive Project:20.proj,reference out:20.reference out,error out:20.error out"
      uid="20" uid_parent="root"/>
<Node _name="Build Array" inputs="element:20.proj"
      outputs="appended array:50.appended array" uid="50" uid_parent="root"/>
<Call target="CLSUIP_GetAllClassesInProject.vi"
      inputs="Project Refs:50.appended array,error in (no error):20.error out"
      outputs="All Classes:52.All Classes,error out:52.error out" uid="52" uid_parent="root"/>
```

`All Classes` is `array{ref{LV.LVClassLibrary}}` in project order - on this project `Auto`, `Bus`,
`Rennauto`. Read each one's `Path` with a `{LV.LVClassLibrary}` property node to identify it.

**Step 2 - get a control reference for the field.** `CLSUIP_GetPDCCluster.vi` is the direct route
and is **`private` to `MemberVICreation.lvlib`** - an outside caller is refused at validation with
"This VI cannot access the referenced item in private scope". So open the private data control at
its **synthetic path** (`…\Rennauto.lvclass\Rennauto.ctl`, which does not exist on disk) through the
IDE's application instance, then `Front Panel` -> `{LV.Panel}` `Controls[]` -> element 0 is the
cluster -> `{LV.Cluster}` `Controls[]` -> element *i* is the field.

**A downcast is required in the middle and its absence reads as a wrong property name.**
`{LV.Panel}` `Controls[]` yields generic control refnums; a `{LV.Cluster}` property node on one
fails with `Property Node: Invalid property`, which sends you hunting through the catalogue for a
misspelling that is not there. The fix is `To More Specific Class` with a `ref{LV.Cluster}` constant:

```xml
<Constant type="ref{LV.Cluster}" value="" outputs="value:33.value" uid="33" uid_parent="root"/>
<Node _name="To More Specific Class"
      inputs="reference:36.element,error in:32.error out,target class:33.value"
      outputs="specific class reference:37.specific class reference,error out:37.error out"
      uid="37" uid_parent="root"/>
```

Note `error in`, not `error in (no error)`, on that node.

**`Controls[]` order equals the field order in the `.ctl`** - measured, all five: index 0 to 4 gave
`Power hp`, `Team Name`, `Start Number`, `Has Halo`, `Zero To Hundred s`, exactly as
`pylv_extract` of the decoded private data control listed them. So a field can be addressed by
literal index and the returned VI names verify it afterwards, which is cheaper than matching labels
on the diagram - and label matching is not available anyway, because `{LV.Control}`
`read+Label\3AText` is refused as an invalid property.

**Step 3 - call the wizard.** `Access UI` = `R/W` creates BOTH accessors in one call, so five calls
cover ten VIs:

```xml
<Constant _name="Dynamic" type="uint32{Dynamic,Static}" value="0" outputs="value:60.value" uid="60" uid_parent="root"/>
<Constant _name="R/W" type="uint16{Read,Write,R/W}" value="2" outputs="value:61.value" uid="61" uid_parent="root"/>
<Call target="MemberVICreation.lvlib\3ACLSUIP_CreateNewAccessor.vi"
      inputs="VI Type:60.value,Access UI:61.value,error in (no error):56.error out,
              Include error terminals:62.value,Virtual Folder Name:64.value,
              Make available through Property Nodes:63.value,
              PDC Item Refnum:43.element,LVClassLibrary Ref:55.element"
      outputs="error out:70.error out,Read VI:70.Read VI,Write VI:70.Write VI"
      uid="70" uid_parent="root"/>
```

Chain the calls through `error out` so they run in order, and read `VI Name` off each returned
reference - that is the verification that a field index meant what you thought.

**Step 4 - SAVE, and this is the step that costs a session if it is missed.** The wizard leaves the
new VIs **in memory with no path**, and it hands the caller references it expects to be saved
immediately. Once those references are gone:

| what you try | what you get |
|---|---|
| `Edit LVLibs.lvlib:Save All This Library.vi` | **error 43**, operation cancelled - `Save:Instrument` wants to prompt for a path and cannot |
| `lvai_close_active_project` (project `Save`) | **error 1019** on the Invoke Node |
| `Open VI Reference` by qualified name, no app reference | **error 1004**, "a path must be wired for the VI Path input" |

The way through is to reopen each VI **by its qualified name** - `Rennauto.lvclass\3ARead Power
hp.vi` - with the IDE's application reference wired to `application reference (local)`, then
`Save.Instrument` with a path built the way NI's own provider builds it: the class's `Path`,
`Strip Path` for the directory, `Build Path` with the file name. `Save All This Library.vi` then
succeeds and writes the member list into the `.lvclass`; its `Library in` is `ref{LV.Library}`, so
widen the class reference with `To More Generic Class` first.

**Three catalogue lessons worth carrying past this task.** `docs/vi-server-properties.tsv` is a
harvest of the VI Server class list, and presence there does not mean AIXML will bind it:

- `{LV.LVClassLibrary}` and `{LV.Project}` have **zero rows** and both work.
- `{LV.Cluster}` `Controls[]` **has** a row and fails - until the refnum is downcast.
- `{LV.Control}` `Label` has a row; `Label\3AText` is not a property, and there is no `{LV.Label}`
  class at all.

When a property node is refused, the cached AIXML exports under
`%USERPROFILE%\.labviewmcp\cache\aixml` are the better authority than the TSV: grep them for the
class and see what real NI code reads off it. That is how `All Objects[]` and the downcast were
found.

### Can pylabview generate them instead? No - and the reason is one heap object

Asked directly on 2026-08-26, because the earlier answer only covered the *donor rename* route.
The idea worth testing was a type substitution rather than a rename: let AIXML author the whole
accessor with the terminal typed as the private data CLUSTER - then `Unbundle By Name` validates and
wires correctly, and inside a member VI unbundling a class wire yields exactly those fields in
exactly that order - and afterwards rewrite the VCTP `TypeDesc` from `Cluster` to
`Refnum`/`UDClassInst`. In place, no composition.

**It fails on the front-panel heap.** Extracted from a real dynamic dispatch member
(`vi.lib/addons/_JKI.lib/.../Lexer/Write String.vi`), a class terminal is not a cluster wearing a
different type:

```
<ddo class="udClassDDO">      <- the class terminal, twice (in and out)
<ddo class="stdClust">        <- ordinary clusters, also twice
<ddo class="stdString">
```

`udClassDDO` is its own DDO class. An AIXML-generated VI only ever contains `stdClust`, `stdString`,
`stdNum` and friends, because AIXML refuses to author a class terminal at all - so turning one into
the other is not a field edit, it is inserting a heap object of a class pylabview never writes from
scratch. On top of that the DDO is bound to the class by `LIfp`/`LIvi`, the two blocks pylabview
cannot parse.

Two smaller facts from the same measurement, both worth keeping:

- **`<Execution DynamicDispatch="0">` is NOT the dynamic dispatch marker.** That VI reads `0` while
  its class records `NI.ClassItem.IsStaticMethod = false`. Dynamic dispatch lives in the `.lvclass`
  and in the terminal being a class type, not in a VI flag.
- The donor's diagram heap holds only `fPTerm` and `signal` objects - no `Bundle By Name` at all. So
  even a same-class clone of that VI is not an accessor: the node would have to be added, and adding
  a node is the one thing pylabview does not do.

**Seed-and-clone was then measured on a real seed, and it splits in two.** The user built all 14
accessors of `Auto` in the IDE on 2026-08-26, which is the donor the earlier note said was missing.

**Same class, different field: yes, and it is trivial.** `Read Manufacturer.vi` against
`Read Model.vi` - same class, same String type, differing only in which field - diff to *eleven
integers*. The field selection is nothing but a `TypeID` reference: `Manufacturer` is FlatTypeID 0,
`Model` is 1, and the VCTP is byte-identical between the two because it lists every field of the
class either way. Everything else that differs is two hash attributes (`Instrument/@Signature`,
`Unknown/@Field50Hash`, `@Field78Hash`).

One structural fact makes this safe, and it is the useful one: **the accessed field is the only slot
the front-panel heap references.** The other six field TypeDescs appear solely as cluster members, so
they can be relabelled and retyped freely - it is the accessed slot whose type must keep matching its
DDO (`stdString` for a String, `stdNum` for a numeric). So a donor must be picked BY TYPE, never by
convenience.

**Different class: no.** The class identity is not six text sites, it is four blocks:

| file | `Auto` | field name | editable? |
|---|---|---|---|
| main XML | 10x | 21x | yes, text |
| `_FPHb.xml` | 2x | 1x | yes, text |
| `_LIfp.bin` | 2x | - | `PTH0`, three length fields per site |
| `_LIvi.bin` | 4x | - | `PTH0`, same |
| `_VITS.bin` | 1x | 1x | **no** |

`PTH0` turned out readable from one sample - `u32` length, `u16` type, `u16` component count, then
`u8`-length-prefixed components, so `Auto.lvclass` (`0c`) to `Rennauto.lvclass` (`10`) is three
numbers. `VITS` is what stops it. Those 4 659 bytes carry a SECOND COMPLETE COPY of the type
definition - `000a "Mileage km"` under a `u16` length, `04 "Auto"` under a `u8`, then `0007` and the
field index list `0..6`. Retargeting to a class with five differently-typed fields means re-authoring
that structure and every enclosing length, in the one block pylabview fails to parse on nearly every
file and therefore copies verbatim. That is not a surgical edit; it is implementing a variant encoder
against no specification.

So the boundary is sharper than "pylabview cannot compose": **a same-class field change is eleven
integers, and a cross-class clone needs a `VITS` writer.** Accessors for a derived class's OWN fields
are always the cross-class case, because the parent's accessors are inherited already - which is
exactly the case that does not work.

**What remains is the seed-and-clone route.** Cloning WITHIN one class needs no edit to `LIfp`/`LIvi`
and no new DDO, because both are already correct and are copied through verbatim - the blocker was
only ever *changing* the class. So one real accessor per class, made once in the IDE, could be cloned
into the rest by changing three things: the file name, which field `Unbundle By Name` selects, and
the field terminal's type and label. Whether the field selection is editable is **not measured** -
it needs a genuine accessor donor, and no NI class on this station had one.

**Superseded 2026-08-26: the wizard is now driven from a generated helper, end to end.** The
recipe is in section 5.1 below; ten accessors for a five-field class came out structurally identical
to ten the IDE wizard had produced for its parent. Clicking is no longer the fastest correct route,
it is only the fallback when no project is active.

## 4. A JSON-valued argument was unreachable, and it was not a schema defect

`lvai_run_vi_and_read_values` declares `inputsJson` as a string, and its own description shows the
value as a JSON **object** — `{"file name":"C:\\data\\in.csv"}`. A client that sends what it was
shown is refused by the binder:

```
The JSON value could not be converted to System.String. Path: $ | LineNumber: 0
```

`lvai_aixml_reference`'s `section` fails identically when given a heading *number* rather than a
quoted one. This first read as a schema defect — the parameter looked untyped — and it is not: the
schema does say `string or null`, which `ToolArgumentsTests` has asserted since 2026-08-14. The
client simply does not validate against it, so the value arrives as an object and the binder is
strict about it. Nothing the schema could say would prevent that.

**Fixed 2026-08-26 in the diagnostics wrapper**, which is the only place that can: a failure whose
message names `System.String` is retried once with every non-string argument replaced by its own
JSON text. `inputsJson` then parses, `section: 14` reaches the lookup as `"14"`, and a value a tool
was happy to receive is never reshaped, because the fold only runs after a failure. The workaround
this replaces was to bake the value into the helper VI. See `tool-argument-errors.md` for the rest
of the machinery.

### `lvai_close_active_project` DESTROYS an on-disk edit made while LabVIEW held the project

Measured 2026-09-04, reproducibly, in four calls:

1. `lvai_open_file projectPath=AccProbe.lvproj` - LabVIEW now holds the project.
2. `lvai_create_class ... projectPath=AccProbe.lvproj` - its `projectEntry` step writes the new
   class into the **file** directly, with LabVIEW deliberately not involved, and reports
   `action: "added"`.
3. `lvai_close_active_project` - answers `closed: true`.
4. The entry is **gone from the file**, whose mtime is the close.

The close SAVES LabVIEW's in-memory copy, and that copy predates step 2. So one tool's documented,
correct behaviour silently destroys another's. `lvai_create_class` already guards the mirror image of
this with `classEntriesRestored`; nothing guards this direction.

**Two practical rules until it is fixed:**

- **Re-read a `.lvproj` after any close.** `lvai_describe_project` or a grep - the file is text.
- **Do not edit a `.lvproj` while LabVIEW holds it.** This is the rule `CLAUDE.md` already states as
  "Edit a project file only while it is closed"; what is new is that our OWN tools break it for each
  other when they are chained, without either of them doing anything wrong on its own.

It also explains the shared-`.lvproj` hazard between two concurrent test agents from a second angle:
it is not only that both write the file, it is that either one's close can roll the file back to
whatever LabVIEW was holding.


## 9. Adding a FIELD to a class that already has members - measured 2026-09-17

`lvai_create_class` is the only thing here that touches private data, and it CREATES. Its
`overwrite` is refused by default and says why: it would drop the class's members. So "add one
field to a finished class" looked unreachable, and the first instinct was to design around it -
a method that takes the value and does not store it.

**It is reachable, through the same provider `lvai_create_class` already drives.**
`Message Maker.lvlib:Add Member Data to Private Data Control.vi` takes a `Target Path`, an
`AppInst` and an array of front-panel CONTROL REFERENCES from a carrier VI - it does not care
whether the class was made one second or one week ago. `scripts/lvai_add_class_field.xml` is that
call plus the wiring to reach it, lifted from `scripts/lvai_create_class.xml`.

**THE QUESTION THAT DECIDED IT: does it APPEND or REPLACE?** Nothing says, and getting it wrong
costs the class. Measured on a throwaway fixture built to the same shape as the real thing - a
class with two fields AND their four wizard accessors:

| before | after adding one carrier control `Rechtslauf` |
|---|---|
| fields `Alpha` String, `Beta` I32 | **`Alpha`, `Beta`, `Rechtslauf`** - appended |
| 4 members | 4 members, unchanged |
| `Read Alpha.vi` execState 1 | **execState 1** |
| privateDataBytes 6078 | 6486 |

Then run for real on `Ventilator.lvclass`, 3 fields and 9 members: 4 fields, 9 members, and after a
project close every method, an accessor and a message's `Do.vi` still `execState 1`.

**Two traps, both hit before the fixture existed.**

- **The probe must not be a COPY OF THE SAME CLASS.** Copying `Ventilator` to a scratch folder and
  running against the copy answers `Error 1` from `LabVIEW Class:Open` inside the provider, because
  the real one is already in memory through the open project and two classes cannot share the
  qualified name `Ventilator.lvlib:Ventilator.lvclass`. Copying only the inner folder fails even
  earlier - `NI.Lib.ContainingLibPath` is `../../Ventilator.lvlib`, so the library has to come with
  it. A FRESH class under a different name avoids both and tests the same property.
- **The carrier's controls are the NEW fields, not the full list.** One control per field to add.

**It should be a tool.** The operation is repeatable, the guard set is obvious (class exists, is a
`.lvclass`, field name not already present, project active), and the `describe_class` before/after
is exactly the verify block `lvai_add_to_library` already has. Until then the helper ships under
`scripts/` and is driven with `lvai_run_vi_and_read_values`: `class path`, `carrier path`.

### 9a. OBJECT fields - a class, or an array of it (2026-11-29)

An Actor Framework build (request of 2026-11-28) could not put its child enqueuers into the root
actor's private data: "Class-typed fields cannot be authored by the tools", so the actor's state
lived in a helper loop and its message methods could not reach it. The provider never was the
limit - it copies whatever control the carrier holds. The CARRIER was: AIXML refuses
`Control with type=UDClassInst` on NI's converter. Our composer writes one, typed by the
`<?lvmcp classes uid="…" names="Lib.lvlib:X.lvclass"?>` trailer after `</VI>`, one name per
`ref{UDClassInst}` in the type, so `array{ref{UDClassInst}}` works the same way.

`lvai_add_class_field` `classFieldsJson`: `[{"name":"Enqueuer","class":"<absolute .lvclass>",
"array":false}]`. The qualified name (library first) is read from the class FILE, and its folder is
searched while the carrier is composed (the carrier sits in temp, near no class). Refused: the
class's own type (recursive), a relative or missing path.

Measured on `Root Actor.lvclass` (`int32.Count`) with `Actor Framework.lvlib:Message
Enqueuer.lvclass` from vi.lib and an ARRAY of a project class `Child.lvclass`: fields `Count`,
`Enqueuer`, `Children`, the old field kept, 0 members moved; then `lvai_create_accessors`
`fromField 0` made six accessors, all `execState 1`. The default of an object field is the class's
default object - LabVIEW has no literal for another.

**`lvai_describe_class` read those classes as ANCESTORS** until the same day: a class with no
parent item falls back to decoding `NI.LVClass.Geneology`, which also carries the private data's
type, so `inheritsFrom` answered `Message Enqueuer.lvclass`. Class names that the private data
control mentions are now removed from that decode; a parent never appears in it
(`Fixtures/object-fields/Root Actor.lvclass`).

## 10. Class housekeeping: description, virtual folders, membership - ported 2026-10-12

Four tools that change a class or library AFTER it exists, ported from a field run's helpers
(LabVIEW 2026 Q3 32-bit, 2026-10-11/12, 15 classes). Each goes through NI's own VI Server, never
through a hand edit of the `.lvclass`, and each verifies from the FILE LabVIEW saved. What was
measured in that run is said per tool; what the port adds is marked unmeasured until the
acceptance run. **§10e is that acceptance run, on BOTH backends (2026-10-17)**: it says which of
the "unmeasured" marks below it settles, and what the port had to change to get there.

### 9b. A CLUSTER of objects: a typedef field (2026-11-29)

The same request (point 2) asked for "an array or cluster of objects". A cluster is a typedef:
`lvai_create_typedef` builds one holding class objects (`classesJson`, `docs/typedef-disconnect.md`
§7a1) and `lvai_create_class` binds it as a field (`typedefFieldsJson`). Measured on `Holder.lvclass`
with `Legacy State.ctl` (a class object, two control refnums, an int32): `bindTypedefFields`
`typedefAfter: 1`, bound in the saved file; `lvai_create_accessors` then made `Read Legacy.vi` and
`Write Legacy.vi`, both state 1 cold. An EXISTING class takes the field with `lvai_add_class_field`
and `lvai_bind_class_fields` - not measured with an object-holding typedef.

### 10a. `lvai_set_class_description` - `NI.Lib.Description`

`LVClass.Open` on the ACTIVE PROJECT's application instance, write `{LV.LVClassLibrary}`
`Description`, read it back, `{LV.LVClassLibrary}` `Save`. Measured on 15 classes. A `.lvlib` goes
the twin route - `Library.Open`, `{LV.Library}` `Description`, `{LV.Library}` `Save` with no path -
which is NOT measured: `lvserver.rsc`'s ActiveX type library lists `Description` on the `Library`
interface, the open and the save are measured in other helpers, the write is not.

**The text is stored ANSI.** An arrow (U+2192) written through `Description` came back as `?` - no
error from the write, the read-back or the save. The tool therefore refuses any character outside
Windows-1252 before LabVIEW is touched (`textNotCp1252`), names each one with its position and an
ASCII replacement where one is obvious (`->` for the arrow), and returns `suggestedText` when every
offender has one. Control characters other than TAB, CR and LF are refused too: two of them carry a
line break to the typed run helper. Line breaks are written CRLF, which is how NI's own files store a
multi-line class description (`Last Ack.lvclass` in `vi.lib`, read 2026-10-12).

**The verdict is the saved file.** The `.lvclass` is re-read as XML after the save and its
`NI.Lib.Description` compared with the text, line breaks as LF because an XML reader normalises
CRLF. LabVIEW's own read-back is reported beside it (`labviewReadBackMatches`) and never decides:
it reads the class in MEMORY, which a save that did not reach the disk leaves just as correct.
`filesChanged` lists every file under the owner's folder whose write time or length moved, so
"saves only that file" is checked rather than assumed - `ok` is false when anything else changed.

**New in the port, unmeasured:** a class or library that already carries unsaved changes
(`{LV.Library}` `Modifications Bit Set` nonzero) is left alone, because its `Save` would write those
changes too (`ownerHasUnsavedChanges`). An empty text is refused - an empty value does not survive
the run helper's name/value pairing - so clearing a description is not supported.

### 10b. `lvai_move_to_folder` - members into a virtual folder

A virtual folder exists only in the `.lvclass` / `.lvlib` XML. Moving a member into one moves no
file, changes no qualified name and relinks nothing, which is why the user called it routine on
2026-10-12 ("can be done at will"). The route, measured on every member of 15 classes in the field
run: `{LV.Library}` `AddItem` with Type `Folder` (empty path) creates the folder, `Get All
Descendents` with Type `VI` lists the members, `{LV.ProjectItem}` `Name` names each, `{LV.ProjectItem}`
`Move` with the folder item as `New Parent` moves one, `{LV.LVClassLibrary}` `Save` writes the class.
The helpers are `scripts/lvai_move_to_folder_class.xml` and its `.lvlib` twin
`scripts/lvai_move_to_folder_library.xml` (`Library.Open`, `{LV.Library}` `Save` with no path) -
the twin is unmeasured.

**Refused from the file, before LabVIEW:** a name that is not a member (the answer lists the
members), the private data control, a `Property Definition`, an accessor INSIDE a property
definition (taking it out of the definition is not measured, so it is not offered), items of more
than one type in one call (the helper lists members with ONE `Get All Descendents` type), a folder
name that occurs twice in the owner (`folderAmbiguous`, naming each PATH), and a missing folder
with `createFolder: false`. An item already in the folder is skipped (`alreadyThere`); a call where
every item is already there answers `ok` without reaching LabVIEW.

**A folder PATH since 2026-12-15** (`OwnerFolderSpec`; refused as `folderPathNotSupported` until
then). `"Public API/Requests"` is walked from the owner's root, ignoring case, and a leading `/`
names the root's own folder (`"/Requests"`) where a nested one shares its name - the DQMH default
(`Requests` at the root and under `Public API`), which a bare name cannot single out. The FILE
route walks the path and creates each missing level in its parent, in name order, one tab deeper
(§10f). The helper still finds a folder only by NAME and creates a missing one at the ROOT, so
`A/B` would have become a root folder `B` - which is why the path was refused before: LabVIEW's
route now takes a path only when it names an EXISTING folder whose name is unique in the owner,
and answers `folderPathNeedsFileRoute` otherwise. `lvai_add_to_library` resolves `folder` by the
same rule (docs/library-creation.md §4); `lvai_add_to_class` still takes a bare name only.

**All or nothing, new in the port and unmeasured.** The helper looks every requested name up
first; if `Get All Descendents` did not list one (`itemsNotFoundByLabview`, e.g. if a `.ctl` member
is not listed under Type `VI` - that is not measured either way), or the owner already carries
unsaved changes (`ownerHasUnsavedChanges`), it creates no folder and moves nothing. A partial move
would have left a modified, unsaved class in memory for the next save to write.

**Verified from the saved owner:** each item's parent element in the re-read XML must be the
folder, every member listed before the call must still be listed (`membersLost`), and no other file
under the owner's folder may have changed (`otherFilesChanged`).

### 10c. `lvai_set_vi_descriptions` - VI descriptions without a regeneration

**Since 2026-12-05 the default route writes the FILE, with no LabVIEW** (`route: "file"`): the
description is the VI's `STRG` resource and nothing else, so the tool extracts the VI with
pylabview, sets `STRG` (`scripts/pylv-set-description.py`: CP1252, CRLF, through the composer's
MacRoman mapping, a CR carried as `&#13;` because XML element text turns it into LF), strips
compiled code, rebuilds beside the VI and copies over it. Measured that day on a VI kept for
LabVIEW 20.0: a two-line text with umlauts, a degree sign and an en dash landed byte for byte
(`Gr\xf6\xdfe in \xb0C \x96 first line\r\nSecond line`), the file stayed 20.0, and LabVIEW 2026
read the text back unchanged (`descriptionBefore` of a LabVIEW-route call on the same file). The
same LabVIEW-route call then saved the file as 26.0 (`saveVersionCheck`: was 20.0) - the reason
for the file route. It needs no closed project; a VI LabVIEW holds in memory is skipped
(`viInMemory`, nothing written), because LabVIEW's next save of it would write the old text back.
Over raw stdio with the branch build the same day: one VI in 1.0 s (`verified`, `iconUnchanged`, still 20.0), and LabVIEW then read it as executable. A VI `lvai_exec_state` had read was NOT held afterwards (its helper closes the reference), so the second write went through; the `viInMemory` refusal itself is covered by `ViDescriptionFileRouteTests` only. `route: "labview"` is the route below, unchanged. The layout measurements in
`docs/diagram-layout.md` that used this tool "to have LabVIEW load and save" a VI used the LabVIEW
route - with the default now the file, such a check needs `route: "labview"`.

**TIP STRIPS and control descriptions go through the same call** (2026-12-24). An entry may carry
`controls`, beside or instead of `description`:

```json
[{"viPath":"C:\\p\\Main.vi","controls":[
  {"control":"Enter","tipStrip":"Confirm your entry (E)","description":"Sends the text."},
  {"control":"Left Buttons.Func Button","tipStrip":"First choice"}]}]
```

A key left out keeps that text, `""` clears it, and `Cluster.Element` reaches a field.
`scripts/pylv-set-control-help.py` writes the front-panel heap (`docs/aixml-reference.md` "Tip
strip" says where); a label that is missing or occurs twice writes nothing (`controlNotFound`,
`controlAmbiguous`), and the texts are read back from the rebuilt file BEFORE it replaces the VI.
Only the file route has it; `route: "labview"` refuses `controls`. Two builds had written their own
VI Server helper for this (`docs/cold-build-sprinkler-pc-oo-4.md`).

**A VI that never had a description has NO `STRG` block** (measured 2026-12-06). The cold ATM
build (`docs/cold-build-atm-pc-cold-1.md` §3.3) set the description of the grafted CLD template
(saved by LabVIEW 17) and the file route answered `writeFailed`, "NO STRG: the bundle has no
description section 0" - the script only replaced an existing section; the LabVIEW route wrote it.
Such VIs are common: about 1 300 of 3 000 small `vi.lib` VIs carry no `STRG` tag in their block
map. Since that day the script creates the block where LabVIEW's own save puts it - after `BDPW`,
before `ICON`, read from the same VI after the LabVIEW route had set its description. Verified on a
fresh copy of the template: the file route answered `verified`, `iconUnchanged`, the VI stayed 17.0
and executable, and after a LabVIEW save of it (`lvai_layout_diagram route: "labview"`) the
re-extracted `STRG` still held the text - LabVIEW read the created block. Test:
`ViDescriptionFileRouteTests.A_VI_without_a_description_block_gets_one` (`Lever\Pry.vi`, a
fixture with no `STRG`).

**An OLD description with a line break could not be replaced** (issue #196, 2026-12-10). pylabview
extracts such a description as `<Chunk>` children of the `String` element under `EOLN="CRLF"`,
and its rebuild reads ONLY the chunks when there is one. The script set the element's text beside
them, so the rebuild wrote the old lines back: `"First line.\nSecond line."` then `"Replaced
text."` on one copy of `Get Cost.vi` answered `ok: false`, `verified: false`, "The written file
does not carry the text asked for", and the file kept the two lines. The verification caught it;
the route had no way to write. The script now removes the chunks and `EOLN` before it sets the
text, which leaves the chunk-less form with `&#13;` the first write already used. Test:
`ViDescriptionFileRouteTests.A_description_with_a_line_break_can_be_replaced` (two-line, one-line,
two-line on one file).

The LabVIEW route (the only one until 2026-12-05):

A description edit used to be a full regeneration, which costs `Error 1357`, the whole swap cycle
and an icon reset for one sentence (CLAUDE.md). `{LV.VI}` `VI Description` plus `Save.Instrument`
changes the description and nothing else. The route was measured by a field run on 2026-10-12 with
the project CLOSED: each VI opened by path in the DEFAULT application instance, the whole text
written, read back, saved, the reference closed - 62 descriptions rewritten over a production tree
and every one equal to the text asked for when the files were compared afterwards, none mismatched.

**The project must be closed, and the tool checks.** It asks `Project:Active Project` first and
refuses (`projectActive`, naming the project) when one is active: a VI the project holds lives in the
project's application instance, and saving a second copy of it from the default instance is not a
route anyone has measured. When the check itself cannot run, the call goes ahead and says so under
`projectCheck`.

**One helper run per VI, inside one call.** The field run read a record file of `path TAB text`
lines, which rules out a line break inside a description. Here each description travels as an
ordinary control value, and the typed run helper already carries a line break encoded (LF as 0x1E,
CR as 0x1D) and decodes it - so a multi-line description needs no separator of its own. Line breaks
are written CRLF, which is how NI's own VIs store them in `STRG`.

**Verified per VI from the saved file.** `STRG` holds the description as a big-endian length plus
CP1252 bytes (read off NI's examples - `Get Cost.vi`: 41 bytes, length 37); it is read back offline
and compared with the text, line breaks as LF. The icon PIXELS - the `icl8`, `icl4` and `ICON`
resources - are hashed before and after, and an entry whose icon changed is not `ok`, because this
call must never touch one. The CP1252 check refuses the whole batch for one bad entry, so entry 40
of a batch cannot be refused after 39 VIs were already changed. **New in the port, unmeasured:** a VI
that already carries unsaved changes (the Front Panel or Block Diagram Mods Bitset nonzero) is left alone,
because `Save.Instrument` would write those changes too.

### 10d. `lvai_add_to_class` - an existing `.ctl` or VI into a class

**Adding a typedef to a class RENAMES it.** `X.ctl` becomes `Class.lvclass:X.ctl`, and every caller
relinks - but only callers that are LOADED. A caller that is not loaded keeps the old link with no
dialog and no error (the field run's rename finding, the same mechanism). The field run's route,
measured on 11 typedefs added to classes with the project open and active (2026-10-11/12): open
every caller outside the class through the project first, `{LV.ProjectItem}` `AddItem` (Name, Path,
Type) on the folder item, `Edit LVLibs.lvlib:Save All This Library.vi` on the class - a `.ctl`
saves only through a library save, because `Open VI Reference` answers 1035 for one - then save the
callers LabVIEW marks modified. LabVIEW makes the added typedef public.

**Callers are an argument, not a guess.** No helper here can name the callers of a file that is not
in memory: `scripts/lvai_member_callers.xml` reads `Callers' Names` of VIs ALREADY loaded, which is
the question a re-run asks and not this one. So `callerPaths` lists them, and they are opened
through the project before the add. What the tool does offline is scan every `.vi`/`.ctl`/`.vim`
under the project folder for link records (`LIvi`, `LIfp`, `LIbd`) whose `PTH0` path points at an
item (`ViFile.LinkedPaths`), skipping the class's own members (their `LIBN` names the class, and
they relink with it). A hit that is not in `callerPaths` refuses the call (`callersNotLoaded`)
before LabVIEW is touched; `acceptUnlistedCallers` overrides it. Until 2026-11-28 it matched the
item's FILE NAME, so a same-named file in another folder (a vendor copy, issue #163) refused the
call as well; see `docs/library-creation.md` §6.

**Only listed callers are saved.** `scripts/lvai_save_modified_vis.xml` lists every VI in memory of
the project's instance with its Front Panel and Block Diagram Mods Bitsets and saves every one that
is in the list - modified or not, since the relink sets no bitset (§10e); the rest are reported
(`modifiedNotSaved`). The same helper runs first in read-only mode, and anything already modified
refuses the call (`unsavedChangesBefore`), because the class save and the caller saves would write
it. The kit helper it is ported from saved EVERY modified VI; the restriction is measured in §10e.

**Refused from the files, before LabVIEW:** a file whose own `LIBN` resource names an owner (a
class member or a library member - `LIBN` is a count plus length-prefixed names, read off NI's
examples: a member and a class-owned typedef carry one, a loose VI none), a file the class already
lists, anything but `.vi`/`.ctl`, a nested folder path, an ambiguous folder, a missing folder with
`createFolder: false`.

**Verified from the files:** the re-read `.lvclass` must list every item at the requested place, and
each item's own `LIBN` must now name the class - the second check is the one that catches a save
that never reached the item's file. `filesChanged` lists every file under the project folder (and
the class folder) whose write time or length moved: that is the "every file it re-saved" list.
**Unmeasured until acceptance:** the class-root route (AddItem on the class reference rather than a
folder item), `Type VI` for a `.vi` (the kit used it for typedefs), and every guard.

### 10e. Both backends, 2026-10-17

The four tools took a `backend` then, like every tool that reached LabVIEW (since 2026-12-21 there
is only the pylabview route). On `pylabview` each helper is COMPOSED (`ComposedHelpers`) and run
over ActiveX; the project and the callers are opened through `lvai_open_file`. Measured on two fresh fixtures, one per
backend (`C:\Temp\AfHouse\{P,G}`: a class with two dynamic-dispatch methods, a plain `.lvlib` with
one VI, a loose `Helper.vi` and a `Caller.vi` that calls it), every call driven over raw stdio:

| call | pylabview | grpc |
|---|---|---|
| class description with an arrow | `textNotCp1252`, nothing sent | same |
| class description, two lines | `verified`, on disk with its line break, only the `.lvclass` changed | same |
| **library** description | `verified`, only the `.lvlib` changed | same |
| two methods into a new class folder `Methods` | `verified`, `folderCreated`, only the `.lvclass` changed | same |
| **library** member into a new folder `Sub` | `verified`, `folderCreated`, only the `.lvlib` changed | same |
| move of a non-member | `itemNotInOwner` | same |
| `Helper.vi` into the class, caller NOT listed | `callersNotLoaded`, naming `Caller.vi` | same |
| `Helper.vi` into the class, `callerPaths: [Caller.vi]` | `verified`; the class and `Helper.vi` changed | same |
| `Caller.vi` afterwards, cold | state 1, runs (21 -> 42), its link names `HkP.lvclass` | state 1, 42, NI's export `target="HkG.lvclass\3AHelper.vi"` |
| two VI descriptions, project closed | both `verified`, `iconUnchanged`, state 1 cold, no `VICD` in either file | same |
| VI descriptions with a project active | `projectActive` | same |

So these marks are settled: the `.lvlib` routes of 10a and 10b, the class-ROOT route and `Type VI`
for a `.vi` in 10d, and the `callersNotLoaded` and `projectActive` guards.

**The open marks, measured the same day on the same fixtures:**

| what | result | backends |
|---|---|---|
| `ownerHasUnsavedChanges` | a probe wrote the class's description through VI Server WITHOUT saving: `{LV.Library}` `Modifications Bit Set` went 0 -> 512, and `lvai_set_class_description` and `lvai_move_to_folder` both refused, nothing written; the same on the `.lvlib`. After the probe saved, the next call went through | both, each call on each |
| a `.ctl` into the class | `lvai_create_typedef` made a loose `uint16{Off,On}` typedef; `lvai_add_to_class` added it, `verified`, its `LIBN` naming the class, still `isTypedef` afterwards | both |
| a `.ctl` moved into a folder | moved, `verified` - `Get All Descendents` with Type `VI` DOES list a `.ctl` member | both |
| `itemsNotFoundByLabview` | NOT REACHED. The case it was written for - a `.ctl` member not listed under Type `VI` - does not occur (row above), and no other fixture made `Get All Descendents` miss a member the file lists. The refusal stays, unit-tested only | - |
| `viHasUnsavedChanges`, `unsavedChangesBefore` by SCRIPT | not reachable: they read a VI's Front Panel and Block Diagram Mods Bitsets, and neither moved for a `VI Description` write nor for `Default Vals.Make Curr Default` - `VI Modifications Bitset Old` stayed 0 too. A VI changed only by another script's unsaved edit is not refused | - |
| `unsavedChangesBefore` with a HAND edit (a panel object of a class member moved in the IDE, not saved) | **first attempt: NOT refused, and the class save wrote the user's edit to disk.** Every line of the listing answered `Error 1025`: the helper closed its application reference on a wire that did not wait for its loop, and the C# side dropped every line with an error code as "not modified". Fixed in both halves (below); then refused, naming the VI, nothing written | both, after the fix |
| `viHasUnsavedChanges` with a HAND edit (a VI open with no project, panel object moved) | refused, nothing written, once the Front Panel bitset read `0x80001000` through both routes. **One earlier attempt was not refused** and wrote the VI; its bitsets at that moment were not read, and it did not recur | both |

**What the port changed to get there**, each one found by this run rather than by reading:

- **Two helper properties did not exist under the names the fork used.** `{LV.VI}`
  `Modifications:VI Modifications Bitset` is in neither the catalogue nor the composer's table
  (only `... Bitset Old` is), and `Path` on `{LV.VI}` is `VI Path`. Both are gone from
  `lvai_set_vi_description.xml` and `lvai_save_modified_vis.xml`: the unsaved check reads the
  Front Panel and Block Diagram Mods Bitsets - the two `lvai_af_modified_members.xml` reads, measured -
  and the third field of a listing line is always 0. A wrong property name is the shape that has
  killed LabVIEW in `ConvertAIXMLToVI` (CLAUDE.md), so they were not left to chance.
- **`{LV.Library}` `Modifications Bit Set` was missing from the composer's table**, which refused
  five of the seven helpers. Harvested from the NI-built helpers (`harvest_parts.py --props`):
  code 1292953627 on `LV.Library` and `LV.LVClassLibrary`, plus `Description` on
  `LV.LVClassLibrary` marked writable.
- **The composer wired `ProjectItem.Move`'s `New Parent` net to `Insert After`.** Two parameters of
  one type share ONE type descriptor, labelled after the first, and the composer's label map kept
  the LAST row - "Invoke Node: Contains unwired or bad terminal", the move helpers broken while
  every probe of the other four invoke nodes loaded executable. `aixml2vi.py` now keeps the first
  row, the one NI's converter wires. Checked as an A/B over every helper document in `scripts\`
  (`helper_coverage.py --skip-ni`): 99 composed, **97 executable before - the two move helpers
  not - and 99 after**, nothing else changed. **A first attempt at that A/B measured nothing**:
  the old composer was copied into `bin\`, and a server started from a checkout loads the
  composer and its parts from the CHECKOUT (`AixmlComposer.Locate` walks up from the exe first),
  so both arms ran the new code and agreed. To test a composer change, change the checkout's copy.
- **Two constants of `lvai_add_to_class.xml` sat on the root diagram** and were read inside a case
  frame; the composer refuses a net that crosses a diagram boundary without a tunnel. Moved into
  the frame that reads them.
- **The modified-VI listing closed its application reference before its loop ran.** The
  `Close Reference` hung on the error wire from BEFORE the loop, so it could run first; every
  `Open VI Reference` then answered 1025, and `lvai_add_to_class`'s unsaved check saw a clean
  instance whatever the user had open. It waits for the loop now (a pass-through shift
  register), and a listing line that could not be read REFUSES the call (`unsavedCheckFailed`) -
  except a `.ctl` answering 1035, which is what `Open VI Reference` answers for every control.
- **`lvai_add_to_class` never saved a caller.** It saved a listed caller only when its Front Panel
  or Block Diagram bitset was set, and the relink LabVIEW makes when an item joins the class sets
  neither - measured on both backends: `callersSaved: []`, the caller absent from `filesChanged`,
  the new link on disk only because the project close saved it later. Every listed caller is
  saved now (the before-check has already refused anything unsaved), and `verified` requires it
  (`callersNotSaved`). Re-measured on fresh fixtures: `callersSaved` names the caller, its file is
  in `filesChanged`, it runs (42) cold.
- **`lvai_set_vi_descriptions` on pylabview wrote a DIFFERENT file of the same name.** The helper
  runs over ActiveX in LabVIEW's main instance, where a `Caller.vi` and an `M1.vi` from another
  fixture were loaded; `Open VI Reference` by path handed those back, and the call wrote and saved
  THEM - its own check then reported the asked-for files unchanged. The helper reads the opened VI's
  `VI Path` now and writes nothing on a mismatch (`viPathMismatch`, with `openedPath`); measured
  live, the other file untouched. On grpc (removed 2026-12-21) the helper ran in the AI addon's
  instance, where the same call wrote the right file.
- **The unsaved checks can be switched off: `checkUnsaved`** (default true) on all four tools -
  the user's rule of 2026-10-17. The checks protect an EXISTING project where someone may have VIs
  open with edits of their own; in a project this session builds itself there is nobody else's
  work to protect, and a refusal only stops the build. Each helper gates its own verdict with a
  `check unsaved` input, and `lvai_add_to_class` skips its listing (`listModifiedBefore` answers
  `skipped`). Measured on both backends with a class left unsaved by a probe: `true` refused
  `lvai_set_class_description`, `lvai_move_to_folder` and `lvai_add_to_class`; `false` let all three
  write and save, verified from the files.
- **The fork read the resource blocks through `ViIconLayers`**, part of its icon tools. That reader
  is now `RsrcMap.Blocks`, beside the block-type reader this repository already had.

### 10f. Description and folders written into the FILE (2026-12-05)

**`lvai_set_class_description` and `lvai_move_to_folder` write the `.lvclass` / `.lvlib` with no
LabVIEW by default** - unless LabVIEW holds the owner, and then they take the VI Server route of
§10a/§10b as before, answering `route: "labview"` and `routeReason: "ownerInMemory"`. `route:
"file"` refuses a held owner (`ownerInMemory`, nothing written); `route: "labview"` is the old
route. The file route needs no project and no LabVIEW, and it keeps a pinned save version, because
it changes nothing but the description or the items moved.

**Held** means one of two things, both read before the write (`OwnerMemoryGuard`):
- LabVIEW holds the owner's path or a member's path in memory (loading a class loads every member);
- the ACTIVE project lists the owner (a project loads the libraries it lists, though not their
  VIs).

A held owner is saved again by LabVIEW later, for example when its project closes, and that save
would write the old state back. So the orchestrator's library step (`lvai_move_to_folder` with the
project open, `docs/orchestrator-brief.md`) still goes through VI Server, unchanged.

**What LabVIEW's save writes**, measured that day by a diff before and after the VI Server route.
The subjects were `Driver.lvclass` (an LMock evaluation project) and `Dosing Line.lvlib` (a cold
build), both kept for 20.0, saved by LabVIEW 2026 (`C:\Temp\LVMCP_Owner_20261205`):
- **The description** is the top-level `NI.Lib.Description` property, placed in name order among
  the properties (before `NI.Lib.Icon`). The file is UTF-8, as is everything else in it: `ö` is
  `C3 B6` on disk. The text is XML-escaped (`&amp; &lt; &gt;`) and a line break is CRLF. The
  CP1252 limit of §10a is LabVIEW's memory, not the file.
- **A moved member** lands in its folder in LabVIEW's name order (`docs/library-creation.md` §8c - case ignored, digits as numbers; "ignoring case" alone until 2026-12-14): `High Flow.vi` before
  `Scale Flow.vi`. A NEW folder lands in the root the same way: `Alpha` before `API`, `Format`
  before `Helpers`. The private data control stays first.
- **A folder left empty** is written self-closed, `<Item Name="UI" Type="Folder"/>`.
- **The class save also changed what nobody asked for.** It dropped `NI.Lib.SourceVersion`,
  re-flattened `NI.LVClass.FlattenedPrivateDataCTL` in LabVIEW 2026's form, and rewrote the
  Geneology's line breaks as CR CR LF. `LVVersion` stayed `20008000`. The library save changed
  only what was asked.

`OwnerXmlEdit` edits the TEXT, never a re-serialised XML document, so every byte it does not touch
stays as it was. Measured against LabVIEW's saves on fresh copies of the same two files:

| | file route | LabVIEW route |
|---|---|---|
| the library after a description and four moves (two of them into new folders) | byte-identical to LabVIEW's file | - |
| the class after a description and a move of two members into a new folder | exactly those changes, nothing else | plus the three unasked changes above |
| loaded by LabVIEW afterwards | description read back exactly (`descriptionBefore` of a LabVIEW-route call); Create.vi, Scale Flow.vi, Dosing Main.vi executable | - |
| time per call | 0.2 - 0.9 s | 1.3 - 12 s (the first call generates and opens) |
| with the project open | default route fell back to VI Server; `route: "file"` refused | - |

Each write is verified from the file re-read as XML, and on a mismatch the old bytes go back.
Tests: `Infra/OwnerXmlEditTests.cs`; fixtures `tests/LabVIEWMCP.Tests/Fixtures/owner-edit/` (the
library as it was, and as LabVIEW saved it after the first three and after all five edits).

**`lvai_set_owner_icon` without `applyToMembers` writes `NI.Lib.Icon` into the file too** since
2026-12-06 (`docs/class-icons.md` §9c). Until that day this paragraph said it stayed on LabVIEW
because neither format was written by our code. `applyToMembers` still goes to LabVIEW.

**A passing hold is waited out (2026-12-25).** In ATM run 43 `lvai_set_class_description` found the class in memory because
another agent's test was running, went to LabVIEW's route and answered `noActiveProject`; seven seconds later the file route
wrote it. With agents at work and no active project that lists the owner, `OwnerMemoryGuard` now looks again every second
for up to 10 s. If LabVIEW's route still ends without a project, it looks once more: free means the file is written, held
means `ownerInMemory`. It holds for the description, the folder moves and the access scope. Files that change
beside the owner while agents are at work are reported in `otherFilesChanged` and no longer make `ok` false.

### 10g. `lvai_add_to_class` in the FILE (2026-12-06)

**`lvai_add_to_class` writes the membership into the files with no LabVIEW by default.** If LabVIEW
holds the class or any file the add changes, it takes the route of §10d instead, answering
`route: "labview"` and `fileRouteSkipped`. `route: "file"` refuses that case instead; `route:
"labview"` is the old route. The file route needs no project open, no `callerPaths` (the offline
scan of §10d supplies the callers and the file route rewrites them) and no LabVIEW, and it keeps a
pinned save version. Until that day §10d was the only route: it needed the project active, every
caller named and opened, and it saved in the running version.

**What LabVIEW writes on the add**, read off a probe that day: `Mode.ctl` (a typedef enum) and
`Helper.vi` added to `Pump.lvclass` in a folder `Types`, with `Use.vi` outside the class calling
both and saved afterwards. The files were extracted with pylabview before and after
(`C:\Temp\LVMCP_AddCls_20261206`):
- **The `.lvclass`** gets an `<Item>` per file, with `NI.ClassItem.*` properties. A BARE item is
  enough: LabVIEW fills the properties in on its next save (measured on 2026-11-29 too, for
  composed class methods).
- **Each added file** gets a `LIBN` block naming the class.
- **Every typedef of an added `.ctl`** gets the labels `[Pump.lvclass, Mode.ctl]` instead of
  `[Mode.ctl]`, in EVERY file that holds it: the `.ctl` itself, the class's members and the
  callers.
- **A link record from a file OUTSIDE the class to an added file** (`VIVI`/`VICC` in `LIvi`, `TDCC`
  in `LIfp`, `IUVI` in `LIbd`) gets the class in its qualified name, `[Pump.lvclass, Helper.vi]`.
  Where the record carries a library path (`VILSPathRef`, `ZeroFill` before), that path becomes a
  path to the class file relative to the file: `["", "Pump", "Pump.lvclass"]`, where `""` is one
  level up.
- **A link between two members** keeps the bare name.
- **The project close** drops the items' own `.lvproj` entries, because they are listed through
  the class now (`movedIntoLibraryOrClass`).

LabVIEW ALSO wrote a `VILB` link to the class in each added file - written by the file route too
since 2026-12-07, equal to LabVIEW's in the fixture (`AddToClassFileRouteTests`) - and in a member VI
a `VICC` link to the class's private data control, which the file route does not write; LabVIEW
writes it on its next save of the member. Until 2026-12-07 this paragraph said the same of `VILB`,
and that cost the access scope: without it LabVIEW did not enforce a private scope (issue #184,
`docs/library-creation.md` §8b). Not measured: a private class member added on the file route.

**A caller left unpatched is not visible from the session.** LabVIEW relinks on load: in the probe
an unpatched `Use.vi` was executable and its Mods bitsets were clear. So `exec_state` cannot tell a
rewritten caller from a forgotten one, and the test compares the FILES with LabVIEW's.

**The route** (`OwnerMembershipFileRoute`, shared with `lvai_add_to_library` since the same day, `docs/library-creation.md` §8; `scripts/pylv-add-to-class.py`):
1. It refuses if LabVIEW holds the class (`OwnerMemoryGuard`, as in §10f) or any file it would
   change (`StaleInMemoryGuard`).
2. Each file it changes is extracted, patched by the script and rebuilt with its compiled code
   stripped. These are the items (`LIBN` plus their own links), the class members that link to an
   item, and the callers the scan found.
3. The `.lvclass` gets bare `<Item>`s in name order, moved into `folder`
   (`OwnerXmlEdit.AddItems`, the text edit of §10f).
4. Everything it touches is backed up first. Then it drops the items' entries from the `.lvproj`
   where that project lists the class, or a library that holds it (see the end of this section).
5. It verifies by re-reading the files: each item at its place, each item's `LIBN` naming only the
   class, no member lost, and each caller still linking. On a mismatch everything goes back.

| | file route | LabVIEW route (§10d) |
|---|---|---|
| owner, link names and paths, typedef labels in `Mode.ctl`, `Helper.vi`, `Use.vi` | equal to LabVIEW's files (`AddToClassFileRouteTests`) | - |
| loaded afterwards | members listed as `Pump.lvclass:Helper.vi`, `Pump.lvclass:Mode.ctl`; `Use.vi` ran (`Mode` = Voltage -> 1) | - |
| project closed afterwards | `movedIntoLibraryOrClassCount` 0, nothing left to drop | drops the entries on close |
| time | 1.5 s | needs the project active and the callers opened |

Fixtures: `tests/LabVIEWMCP.Tests/Fixtures/add-to-class/` (`before` as composed, `labview` as
LabVIEW's add and caller save left the three files).

**A class inside a library is named by the whole chain (2026-12-07).** Until that day, step 2
wrote `LIBN` with the class alone, `Rack.lvclass`, and the verify in step 5 checked exactly that. In
the second branch acceptance (`docs/acceptance-branch-composer-tidy-icon-2026-12-07b.md`, G3),
`Rack.lvclass` lived in `Lab.lvlib`. After `add_to_class` of `Rack Helper.vi`, the answer said `ok`
and `verified`, yet the class broke and so did every member and caller: "Missing subVI
Lab.lvlib:Rack.lvclass:Rack Helper.vi", "Owning library has blocked execution".

A member that LabVIEW saved (`Total.vi`) lists both levels, outermost first: `<Library>Lab.lvlib`,
`<Library>Rack.lvclass`. A caller's qualified name carries the same chain. The route now reads that
chain from `NI.Lib.ContainingLib`/`ContainingLibPath`, upward from the owner file
(`OwnerMembershipFileRoute.OwnerChain`). It passes the chain as `ownerChain` to
`scripts/pylv-add-to-class.py`, which uses it for `LIBN`, the qualified-name prefix and the typedef
labels. The verify compares `LIBN` with the whole chain.

A caller that already spells the full name counts as linking. Before this, it read "no link record
named an item", and the route undid the add. `lvai_remove_from_library` passes the chain too.

Fixture: `tests/LabVIEWMCP.Tests/Fixtures/add-to-nested-class/` holds the real pre-add files and
`labview/Total.vi` as the reference. Without the chain the test fails, and so does the route's own
verify.

**The project entry follows the chain too (2026-12-07, G5).** A project lists such a class through
its library, not by itself. Step 4 dropped the items' entries only where the project listed the
class, so after an `add_to_class` into `Demo.lvlib:Box.lvclass` (`C:\Temp\LVMCP_FixDemo`) the
project still listed `Box Helper.vi` loose, beside the class that now owned it
(`projectEntriesDropped: []`). LabVIEW's next save of the project dropped it
(`movedIntoLibraryOrClass`); until then the file was listed twice. Step 4 now drops the entries
where the project lists any owner in the chain (`OwnerMembershipFileRoute.OwnerChainPaths`).
Measured on a copy of that project, reset to before the add: `projectEntriesDropped` named the
helper, and the project opened with every VI executable. The test is
`A_class_inside_a_library_gets_the_whole_owner_chain` (the fixture's `P.lvproj` lists the library
and the helper, as Accept2's did), plus
`Project_entries_go_where_the_project_lists_a_library_that_holds_the_class`.

### 10h. `lvai_bind_class_fields` in the FILE (2026-12-06)

**`lvai_bind_class_fields` binds the typedefs into the `.lvclass` with no LabVIEW and no project by
default.** It answers `route: "file"`. It takes LabVIEW's route (export, `Replace`, import) where
LabVIEW holds the class: an active project that lists it counts, as in §10f. It does the same for a
field that is a styled control or not of the typedef's type, and for a `force` bind of a
non-typedef. Each of those answers `route: "labview"` with `fileRouteSkipped`. `route: "file"`
refuses those cases instead; `route: "labview"` is the old route. Until that day LabVIEW's route was
the only one: the project had to be open and active, and it stayed open.

**What LabVIEW writes on the bind**, read off a probe that day. `Pump.lvclass` had the fields
`Gain` (DBL), `Mode` (U16) and `Rate` (DBL). `Gain` was bound to `Gain.ctl` (DBL) and `Mode` to
`Mode.ctl` (U16). The private data control was decoded (`scripts/pylv-class-privatedata.py
decode`) and extracted before and after (`C:\Temp\LVMCP_BindFld2`):
- **On the panel**, each element of the cluster becomes a typedef HOLDER, in the same shape as a
  bound pane control (`docs/typedef-constants.md` §3d): the old label, the body with `partID` 8010,
  and an annex with `rsrcID` 3403. The holder keeps the element's place in `zPlaneList`, and
  `ddoList` names the holder's uid.
- **Links:** a `TDCC` per `.ctl` in `LIfp/FPHP` with the holder's uid as offset, and a `VICC` per
  `.ctl` in `LIvi` (a `.ctl` keeps them in `LVCC`). A VI's pane bind writes no `VICC`; this one
  does. Both paths count from the CLASS AS A FOLDER: `Pump.lvclass\Pump.ctl` to `..\..\Gain.ctl`,
  written as `["", "", "", "Gain.ctl"]`.
- **Types:** the cluster's heap types and the pane's `TypeDef(Pump.lvclass, Pump.ctl)` carry each
  bound element as `TypeDef(Gain.ctl)` around the old type, its label kept. The `VICC` types are
  first in the consolidated list, before `CONP`'s.
- **The data space** (`TM80`, `DFDS`) was recomputed, with a new cluster and TypeDef entries.
- **The class file:** `NI.Lib.Version` stayed at 1.0.0.1 and the entry count at 2, but the LAST
  `NI.LVClass.Geneology` entry was REWRITTEN (327 -> 371 bytes): each bound field's descriptor
  became a TypeDef of its `.ctl` around the old type, and the class TypeDef carries the new
  `Flag1`. The index map, the defaults and the parent section stayed. Until 2026-12-06 (evening)
  this said the version went to 1.0.0.2 and an entry was appended (327 -> 599, count 2 -> 3); the
  saved fixture (`bind-class-fields/labview`) shows the rewrite, and `ClassGeneology.ReplaceLast`
  reproduces it byte for byte from the class before and LabVIEW's control (`ClassGeneologyTests`).
- `InStBit23` was set on the control (a VI's edit sets `InStBit13`). The top TypeDef's `Flag1`
  changed (`0xE73B2179` -> `0xE73B21A0`): the type's modification time (§10i), in the control and
  in the rewritten history entry alike.

**What the file route does NOT reproduce, and why that is enough:**
- **The data space and compiled code** (`VICD`, `TM80`, `DFDS`, `CCST`, `LIds`, `GCDI`) are
  DROPPED. LabVIEW's control with exactly these dropped loaded. Accessors generated afterwards
  were executable, and LabVIEW's next save of the class wrote every block back with the bindings
  kept. §2a and `pylv-class-privatedata.py` call the type space "compiler output". They are still
  right that it cannot be synthesised from a source VI. Leaving it out of an existing control is
  a different case: LabVIEW derives it on load.
- Nothing else. **Version, Geneology and `Flag1` are written as LabVIEW's bind writes them** (since
  2026-12-06, evening): the version kept, the last history entry rewritten with the bound types,
  `Flag1` set to the time of the bind in the control and in that entry - the history equal to
  LabVIEW's but for those four bytes. Until then the route KEPT history and `Flag1`; that class
  loaded and its accessors were executable, but its control and history then disagreed with what
  LabVIEW writes, and an ADD that kept `Flag1` was seen to mislead LabVIEW (§10i).
- **Fallbacks.** Where the last entry cannot be found or read (`ClassGeneology.ReplaceLast`
  refuses - also when the entry for the class's fields is not the history's LAST), the bind keeps
  history and `Flag1` as the earlier route did (`historyKeptBecause` says why). Where the written
  class does not read back bound (`verifyFailed`), the backup goes back and LabVIEW's route does
  the bind (`fileRouteSkipped`; refused under `route: "file"`).

**The route** (`ClassBindTools.BindInFileAsync`; `scripts/pylv-bind-typedef.py`, mode
`classFields`):
1. It refuses if LabVIEW holds the class (`OwnerMemoryGuard`) or a source is no typedef.
2. It unwraps the control from `NI.LVClass.FlattenedPrivateDataCTL` and extracts it.
3. The script drops the data space and writes holders, types, `TDCC`, `VICC` and `FPEx`. It
   refuses a nested field, a styled control, a type mismatch, a library-owned typedef,
   and an array (`CANNOT BIND (<kind>)`). A typedef that HOLDS another one is bound since 2026-12-26 (§11).
4. It rebuilds the control and wraps it again under the CLASS'S OWN header (`LvClass.Rewrap`:
   the first 29 bytes kept and the length rewritten).
5. It writes the class text with that property and the history changed, after a backup. It reads
   the saved fields back: each asked field must be a TypeDef of its `.ctl` and every other field
   as before. Otherwise the backup goes back and LabVIEW's route takes over.

| | file route | LabVIEW route |
|---|---|---|
| fields, links, link paths, pane type | equal to LabVIEW's (`BindClassFieldsFileRouteTests`) | - |
| loaded afterwards | `lvai_describe_class` `isTypedef` true for both; all six accessors generated afterwards executable, with `TDCC` links to `Gain.ctl` / `Mode.ctl`. With the rewritten history (2026-12-06, evening): accessors for Gain and Mode, then LabVIEW's provider ADDED two fields (it appended 1.0.0.2 after our entry) and built their accessors - all eight executable | - |
| version, Geneology | version kept, last entry rewritten: LabVIEW's but for `Flag1` | the same |
| time | 1.3 s, no LabVIEW | project open and active, three helpers |

Fixtures: `tests/LabVIEWMCP.Tests/Fixtures/bind-class-fields/` (`before` as `lvai_create_class` and
`lvai_create_typedef` left it, `labview` as LabVIEW's bind left the class).

**A NEW class's typedef fields take the file route since 2026-12-24.** `lvai_create_class` created each
`typedefFieldsJson` field as a `string` placeholder. The file route binds only a field of the typedef's
own type, so every enum and cluster field was `typeMismatch` and went through LabVIEW. The placeholder
now has the `.ctl`'s type and its default, read by `ctl_catalogue.py`. Measured: an enum with default
item 2 and a cluster bound with `route: "file"`, 5.2 s for the class (8.5 - 12 s through LabVIEW), its 8
accessors executable, and `Read Mode.vi` returned `Fast`, the `.ctl`'s default. A `.ctl` holding a
refnum or an array keeps the `string` placeholder, and a library's typedef still goes to LabVIEW (this bind of an
EXISTING class only; a VI composed new binds one in the file, `docs/typedef-constants.md` §3f).
A `.ctl` renamed on disk still carries its old name inside: the bind reads back that name and
answers `verifyFailed`, now with the names it read; LabVIEW's route then binds it.

### 10i. `lvai_add_class_field` in the FILE (2026-12-06)

Scalar fields are added with no LabVIEW and no project by default. The private data control keeps
the save version it already has (see "In a pinned project" below). Anything the route does not take goes to LabVIEW's provider, and `fileRouteSkipped` says
why. `route: "file"` refuses instead (`fileRouteRefused`), and `route: "labview"` skips the file
route.

**What LabVIEW writes on an add**, read off two adds that day. `Pump.lvclass` had `Gain`, `Mode`
and `Rate`. LabVIEW added `string.Hersteller,int32.Baujahr` (1.0.0.2), then
`double.Faktor=1.5,string.Name=abc,bool.On=true,path.Datei` (1.0.0.3):
- **The private data control** gets the new elements. In its head only the Signature, the hashes
  and the `RTSG` Guid change. The class link (`LIvi`) stays as it was.
- **`NI.Lib.Version`** counts up its last part.
- **`NI.LVClass.Geneology`** gains one entry: the version, every field's type descriptor and the
  class TypeDef, a map from each field to its previous index (-1 for a new one), and the new
  defaults flattened. `ClassGeneology` writes that entry byte for byte as LabVIEW did on both adds
  (`ClassGeneologyTests`). The header rule was checked on 22 classes.
- **The TypeDef's `Flag1` is a TIMESTAMP**: the time the type last changed, in LabVIEW seconds since
  1904 UTC. LabVIEW's three values that day, `0xE73B2179`, `0xE73B36A9` and `0xE73B3B0F`, decode to
  14:28:09, 15:58:33 and 16:17:19 UTC, the times of the creation and the two adds. The bind of §10h
  moved it by 39 s (`0xE73B21A0`). Until that day this document called it "a rule not known here".

**`Flag1` must move on.** The first file route KEPT the old `Flag1`, as §10h's bind does. The class
loaded and its existing accessors stayed executable. LabVIEW's provider even built accessors for
the new fields. But for a new STRING field it built `Read Hersteller.vi` around an `Unbundle By
Name` of the FIRST field (`Gain`), and both Hersteller accessors were broken (double wired to
string). The integer field beside it was fine. This was reproduced with the string field alone,
and also with the two fields in reverse order. LabVIEW's own class at 1.0.0.2 gave executable
Hersteller accessors in the same run. With `Flag1` set to the time of the add, all six accessors
were executable. So the type was taken for the old one while its timestamp was unchanged. The
bind of §10h moves `Flag1` too, as LabVIEW's does, since the evening of that day.

**The route** (`ClassFieldTools.AddInFileAsync`; `scripts/pylv-class-add-fields.py`):
1. It refuses an object field, a default the history cannot flatten (a timestamp, a non-empty
   path, a non-ASCII string; `ClassGeneology.FlattenDefault`), a class LabVIEW holds
   (`OwnerMemoryGuard`), and a class whose existing fields are not all plain scalars (a typedef
   field, a cluster, an array).
2. It unwraps the private data control. The reader exports it as a VI, because a `.ctl` export
   omits the panel control. The new fields are appended to the cluster's type and value literals.
   The reader's notes are dropped: it notes a control with no diagram terminal as a loss.
3. That cluster is composed in the version the private data control is ALREADY saved in
   (`AixmlComposer.WriteRelease`), and made a typedef (`pylv-compose-ctl.py`).
4. `pylv-class-add-fields.py` grafts it onto the OLD control. The old control keeps its head, its
   class link and its diagram. It takes the panel heap, the type tables and the font table from
   the composed one. The TypeDef gets the class's two names and a new `Flag1`. The data space is
   dropped, as in §10h.
5. `NI.Lib.Version` is counted up and the Geneology entry appended. The class is written after a
   backup, with only those three properties changed. It is verified from the file: the fields must
   read as old + new, and the member count must be unchanged. Otherwise the backup goes back.

| | file route | LabVIEW route |
|---|---|---|
| version, fields | equal to LabVIEW's (`AddClassFieldFileRouteTests`) | - |
| Geneology | LabVIEW's byte for byte, but for `Flag1` (4 bytes) | - |
| loaded afterwards | existing accessors executable; accessors for both new fields created by LabVIEW's provider, all executable | - |
| time | about 1 s, no LabVIEW | project open and active, carrier and helper VIs |

Fixtures: `tests/LabVIEWMCP.Tests/Fixtures/add-class-field/` (`Pump-1.0.0.1` before, `-1.0.0.2`
and `-1.0.0.3` as LabVIEW's adds left the class).

**In a pinned project** (2026-12-07). Step 3 composed at the PROJECT's pin until that day, and the
route refused when the composed control's version differed from the old one (`versionMismatch`).
That refusal hit every class CREATED in a pinned project. NI's provider writes the private data
control in the running LabVIEW's version even there: 26.0 in a project pinned to 25.0 (branch
acceptance F4, `Config.lvclass`). So the file route never ran in such a project, and every add
went to the provider. The provider left the class at 26.0 too, and `lvai_save_for_previous` does
not cover `.lvclass` files. Since the evening of the same day, `lvai_create_class` and
`lvai_create_interface` pin their scratch project to the user project's version. A class they
create in a 25.0 project is now 25.0 throughout (`docs/save-version.md` §5). The route now composes in the control's own version. The class keeps
the version it has, and the file route takes the add.

Measured:
- `Probe.lvclass` was created by the provider in a copy of `Accept.lvproj` (pinned 25.0), with its
  control at 26.0. `int32.Retries=3` then went through the file route with no project: ok,
  `route: "file"`.
- A composed method and an outside caller were run and read Rate 10, Retries 3.
- In an unpinned project the route had already worked before the fix.

Test: `AddClassFieldFileRouteTests`, a class listed in a project pinned to 25.0.

**Seen on the way, fixed the same evening:** `lvai_create_accessors` with an explicit `fromField`
started every slice after the first at the number of fields WITH accessors. On a class with a
field that has none (`Rate` here), that landed on a field just built, and NI's wizard built it
again as `Read Baujahr 2.vi`. A slice now starts after the fields the one before was given
(`ClassTools.NextSliceStart`, `AccessorSliceStartTests`); the count still decides whether a slice
advanced, and `fromField` -1 still resumes from it. Measured after the fix: `fromField` 3,
`fieldCount` 1 on Gain/Mode/Rate/Hersteller/Baujahr with accessors for Gain and Mode built two
slices, `Read Hersteller.vi` and `Read Baujahr.vi`, no numbered copy.

**A default record that holds only the types' own values** (2026-12-14). A report from outside,
made on LabVIEW 2025, says a private data control whose default record (`DefaultData`, heap tag
`0x25A`) holds every field at its type's own value loads BROKEN, every member broken, and LabVIEW
refuses to resave it (1012). It was one sample: a class whose only defaulted field had been taken
out, leaving a record of zero bytes. The composer never writes such a record. `_set_default` drops
a default whose flattened bytes are all zero (numbers, Booleans, empty strings). An EMPTY PATH is
the one type the file route takes whose own value is not zero bytes (`PTH0` and a length).
Measured here on LabVIEW 2026: the `Motor` fixture (`classprop/`, no default record) given
`path.Log File` on the file route came out WITH a default record (`lvai_describe_class` read
defaults 0 and "" where it had read none before), and its members `Read Speed.vi` and
`Write Name.vi` were executable (state 1). So this record does not break a class in 2026, and
nothing was changed. The zero-byte case of the report was not reproduced; the composer does not
write it.

### 10j. `lvai_remove_class_field` - a field and its accessors taken out (2026-12-15)

Until this day a field once added stayed: `lvai_add_class_field` adds only (`fieldAlreadyPresent`),
and `lvai_create_class overwrite` writes a class with NO members (gap report 2026-12-14, item 6).

**What LabVIEW does, measured on LabVIEW 2026 (26.3)** on `Pump.lvclass` (Gain double, Mode int32,
Rate double = 2.5, six accessors made by `lvai_create_accessors` with Property Definitions under a
`Properties` folder): the private data control opened through VI Server, the cluster element
`Gain` deleted (`{LV.GObject}` Delete), the control saved and the class saved
(`scripts/lvai_delete_class_field.xml`). The class went from `1.0.0.1` to `1.0.0.2`, and the
mutation history got ONE new entry: the kept fields' types, an index map pointing each kept field
at its OLD index (`[1, 2]`), the kept defaults (Mode 0, Rate 2.5) and a new TypeDef `Flag1`. The
deleted field's accessors stayed, items and files, and were BROKEN; nothing else changed.
Reference: `tests/LabVIEWMCP.Tests/Fixtures/remove-class-field`.

**The file route** (default, a class of scalar fields, no LabVIEW, no project open) writes that:
the private data control recomposed from the kept fields (the same core as the add, §10i, in
`ClassFieldTools.ComposePrivateDataAsync`), `NI.Lib.Version` counted up, and the history entry
from `ClassGeneology.AppendRemoved` - byte for byte LabVIEW's but for the four `Flag1` bytes, the
moment of the change (`ClassFieldEditToolsTests`). It then does what LabVIEW leaves undone: each
removed field's accessors - the VIs of its Property Definition and the wizard's names
`Read <F>.vi`/`Write <F>.vi` - leave the `.lvclass` by a text edit, an emptied Property
Definition with them, and their files are deleted; everything is backed up first and put back
when the class does not read back as asked. LabVIEW's route (`route: "labview"`, or where the
file route refuses, `fileRouteSkipped`) deletes the elements through the helper, highest index
first, closes the project, then does the same accessor edit.

**Refused before anything is written:** a field the class lacks (`fieldNotFound`); a member
OTHER than the removed fields' accessors that bundles or unbundles a removed field
(`fieldInUse` - read from each member's reader export, `Bundle By Name`/`Unbundle By Name`
`fields`; measured: such a member loads with a bad terminal); `removeAccessors: false` while the
accessors still use the field (they are such members); an accessor another VI calls
(`hasCallers`, `CallerScan`). Measured with the tool on a copy of the fixture: `Gain` removed by
the file route in 4.6 s, the four remaining accessors executable in LabVIEW.

**A DYNAMIC DISPATCH call of an accessor is not a link to its file** (measured 2026-12-15, GapTests).
Our accessors are dynamic by default, and a caller's `DyOM` record points its `PTH0` at the CLASS and
names the method only in its qualified name (`Motor.lvclass`, `Read Mode.vi`). The check said "an
accessor another VI links by path" until that day, so it saw no caller: `Mode` was removed with
its accessors, and `ModeCaller.vi` outside the class loaded eBad ("The wired class does not support
a method of this VI's name"). A VI that links the class AND names the accessor's file name in its
link records now counts as a caller too, for the rename as well
(`Fixtures/remove-class-field-dyncaller`).

**A class inside a library takes the file route too** (since 2026-12-15).
- The TypeDef in its private data control names the library before the class and the control. The
  library here is `PC Framework.lvlib`, and the file is `Message.lvclass`.
- Until that day `ClassGeneology.EntryTypes` read only a TypeDef with exactly two names.
- So the remove (and the add, §10i) refused such a class as `notPrivateData` and went to LabVIEW's
  route.
- Now the class is matched as the second-last name, in C# and in the two Python scripts
  (`pylv-class-add-fields.py`, `pylv-bind-typedef.py`).
- The live check then hit a second refusal, `geneologyUnread` ("not the history's last").
  - After the parent's path the history lists the class's EARLIER qualified names: 15 bytes, a
    u32 count, then that many u32-length strings.
  - PCTests' class had left the library and joined it again, so it carries three:
    `Message.lvclass`, `PC Framework.lvlib:Message.lvclass` and `Message.lvclass` (103 bytes).
  - An unrenamed class has a count of 0 (19 bytes), and the old check allowed at most 32 bytes.
  - `ClassGeneology.IsHistoryTail` now parses the list. An append leaves it as it is, as
    LabVIEW's own add did.
- A class whose history was last written before it joined the library still goes to LabVIEW's
  route. Its last entry's TypeDef names no library, so it does not match the control byte for
  byte (`geneologyUnread`, nothing written). After one LabVIEW add or delete in the library, the
  file route takes it.
- Fixture: `Fixtures/remove-class-field-inlib`, PCTests' `Message.lvclass` with `Tag` added by
  LabVIEW in the library.

**After a rename the check for users found none, and a used field went (PCTests3, 2026-12-15).**
`Note` renamed to `Remark` (`renameAccessors` false), then `Remark` removed: `ok: true`, and
`Read Note.vi` and `Write Note.vi` at execState 0. The field names of a Bundle By Name on a class wire
come from the class file, and `aixml2vi.class_private_data` kept them by the class's PATH for as long
as the server's resident Python worker lived - so every reader and compose after a field change saw
the old fields. The key holds size and write time now, as the neighbouring caches' keys did already.
A member the reader cannot read (`*`) also passed the check, against what this code said of it; it now
blocks the removal, and a rename loads and saves it.

### 10k. `lvai_rename_class_field` - LabVIEW's route only (2026-12-15)

**What LabVIEW does**: relabelling the cluster element (`Label.Text`) and saving the class
changes NO version and appends NO history entry - the last entry's types are replaced (the label,
and `Flag1`). Every member's `Bundle By Name`/`Unbundle By Name` is renamed IN MEMORY only:
`lvai_vis_in_memory` showed `Read Mode.vi` and `Write Mode.vi` with diagram changes, and the
project close does not save them - loaded cold afterwards they were BROKEN, still naming `Mode`.
The field name in a member's file is not in a block we write, so there is no file route.

**The tool**: the project opened, every member that uses the field LOADED through it (read from
the reader exports, as for the removal), the field renamed and the class saved
(`scripts/lvai_rename_class_field.xml`), each accessor named after the field saved as the new
name with its control relabelled (`scripts/lvai_rename_accessor.xml`: `Save.Instrument` to the new
path, which moves the class item with it), the members saved (`lvai_save_modified_vis` with the
listed paths - a relink sets no modification bit), the class saved again, the project CLOSED.
After the close, in the file: the Property Definition's name, `LongName` and `ShortName` (LabVIEW
kept `Mode` there), and the old accessor files deleted after a backup. Refused before LabVIEW:
`fieldNotFound`, `fieldAlreadyPresent`, a new accessor file that exists (`accessorNameTaken`), and
an accessor another VI links (`hasCallers`; `renameAccessors: false` keeps the accessors' names).
Measured with the tool: `Mode` -> `Speed` in 11.6 s, `Read Speed.vi`, `Write Speed.vi` and the
`Rate` accessors executable cold.

### 10l. `lvai_set_member_scope` - public, private, protected, community (2026-12-24)

**The symptom.** In a cold ATM build the class agent had to make four methods private. No tool set a
class member's scope: `lvai_add_to_library` writes one at the add, for a library. The agent wrote its
own VI Server helper.

**The file route works, and `NI.LibItem.Scope` is what counts.** Six copies of one class with four static
methods, a caller outside it, each copy loaded cold by LabVIEW 2026 (`lvai_exec_state`):

| written into the member's `<Item>` | the outside caller |
|---|---|
| nothing | executable |
| `NI.ClassItem.MethodScope` 2 alone | executable - nothing is enforced |
| `NI.LibItem.Scope` 2 alone | broken, "This VI cannot access the referenced item in private scope" |
| both | broken, the same text |
| LabVIEW's own `Set Source Scope` 2 + `Save` | broken, the same text |

The class's own method that calls the private ones stayed executable in each. Protected (3) and
community (4) written the same way broke the outside caller too, public left it executable. The note of
2026-10-17 (`docs/lvlib-lvclass-structure.md`) said the scope is never set by a file edit; it had changed
`MethodScope` only.

**What the tool writes**: both properties, in name order, as LabVIEW does; for public `MethodScope` 1 and
no `LibItem.Scope` line. LabVIEW also changes `NI.ClassItem.State` on some members; without that the
scope is enforced all the same, so it is left alone. A `.lvlib` gets `LibItem.Scope` only.

**A caller LabVIEW checked before keeps the OLD scope** while its own file is unchanged, although
`lvai_vis_in_memory` lists neither it nor the class. A method made public left its outside caller at
state 0; moving the class file's time on changed nothing, moving the CALLER's gave 1. So the file route
moves the write time of every outside caller it finds (`callersTimeMoved`, content untouched). With
it one session answered 1, 0, 1, 0, 1 for public, protected, public, community, public. A caller outside
the project's folder is not found; it shows the old scope until LabVIEW restarts.

**Refused, nothing written**: a private or community dynamic-dispatch method (`dynamicCannotBePrivate`,
`dynamicCannotBeCommunity`, read from the member's own pane), private with callers outside the owner (`hasCallers`), an accessor inside a property
definition, the private data control, protected in a `.lvlib`. Where LabVIEW holds the class the scope
goes through VI Server (`scripts/lvai_set_member_scope.xml`, `fileRouteSkipped`); a held `.lvlib` is
`ownerInMemory`.

**Friends (2026-12-26).** `friends` and `removeFriends` write the owner's friends list in the same call
(`itemNames` `[]` for the list alone), in the file only: a held owner is `ownerInMemory`. The form is
`docs/lvlib-lvclass-structure.md` §1a. An entry carries the friend's qualified name, read from the friend's file,
so a class or VI is added after it joined its library; one listed before gets its new name by being added
again. Community with no friend answers `friendsMissing`. One LabVIEW 2026 session, a static method:

| state of the list | friend VI | member of the friend library | stranger |
|---|---|---|---|
| public | runs | runs | runs |
| community, no list | broken | broken | broken |
| the library and the VI | runs | runs | broken |
| the VI taken out | broken | runs | broken |
| the last friend taken out | broken | broken | broken |
| only the library's VI, as `Tests.lvlib:Member.vi` | broken | runs | broken |
| public again | runs | runs | runs |

**A DYNAMIC-DISPATCH METHOD CANNOT BE COMMUNITY.** LabVIEW breaks the method itself ("Dynamic dispatch VIs cannot be
in community scope"), friends included. The tool wrote it until that day.

**A caller of a dynamic-dispatch method was not found.** Its link (`DyOM`) carries the path of the CLASS and the
method's name, never the method's file, so `outsideCallers` was empty and LabVIEW went on serving the old scope.
`ViFile.LinksMember` reads the two names. A friend's file also counted as the owner's own until then.

**Not measured**: a scope on a member whose folder carries one too; a child class calling a member the
file route made protected; the `.lvlib` arm in LabVIEW (it writes the property §8b of
`docs/library-creation.md` measured, but not the member's `VILB` link, which a member added by our own
or LabVIEW's add has).

## 11. A new class, a new interface and the accessors written in the FILES (2026-12-24)

Twelve classes created at once took 1.1 s against 7 s one after another (`docs/cold-build-oo-station.md` §2).

`lvai_create_class`, `lvai_create_interface` and `lvai_create_accessors` need no LabVIEW and no project any
more. `route` omitted is the file route; what it does not fit goes to NI's provider and the answer says why
(`fileRouteSkipped`); `"file"` refuses instead (`fileRouteRefused`), `"labview"` is the provider only. §0 to §5
describe that provider route, which stays as it was.

**The class file**, read off 26 classes and interfaces LabVIEW 2026's providers made that day: UTF-8 with a BOM,
CRLF, one tab per level, properties in name order, the parents in name order under `Parent Libraries`, then the
private data.

- `NI.Lib.Version` counts steps: 1.0.0.0 as created, +1 for a parent CLASS, +1 for the fields (all in one step).
  An interface among the parents counts for nothing.
- `NI.LVClass.Geneology` has one entry per such step.
- An interface has `IsInterface`, no private data, no history, and stays at 1.0.0.0.
- `NI.Lib.SourceVersion` is written only in the running LabVIEW's version.

Composed from the same values and LabVIEW's own private data control, 18 reference classes are LabVIEW's byte for
byte but for the icon's colour (`NewClassFileTests`, `Fixtures/new-class`). The private data control is composed as
one cluster and turned into the class's typedef by `pylv-compose-ctl.py --private-data`.

**A TYPEDEF FIELD THAT HOLDS TYPEDEFS OR ARRAYS (2026-12-26).** Until then such a class went to LabVIEW
(`nestedTypedef`, `fieldType`; `docs/cold-build-atm-pc-oo-45.md`). LabVIEW's own class with `Row.ctl` (an enum
typedef and an array of strings), `Pair.ctl` (`Row.ctl` twice and a 2D array) and `Rows.ctl` (an array of
clusters) showed what was missing:

**Two gaps of that route, closed 2026-12-26** (`docs/cold-build-atm-pc-oo-46.md`). A typedef with an element
called `Card In?` was `typeMismatch`: the check for types the carrier cannot hold looked for `?`, `variant`
and `ref{` anywhere in the type literal, labels included, so the field got a string placeholder. It now
looks only where a type stands. And `route: "file"` did not reach the binding of the typedef fields, which could open the
project in LabVIEW. Now a field the binder refuses is `fileRouteRefused`, the `.lvclass` is taken
back (an overwritten one restored) and the project gets no entry. The default route is unchanged.

- a history entry lists its types depth first, elements before their container, and lists an IDENTICAL one ONCE:
  `Row.ctl` in `Pair.ctl` points at the entries it already has;
- an array's entry is its dimensions, `ffffffff` for each, and the index of its element;
- an empty array's default is one zero length per dimension;
- a `.ctl` bound only inside another one is linked with `TypedLinkFlags="2048"`, as on a panel.

The history is LabVIEW's byte for byte but for the time. 3.5 s against about 12 s through LabVIEW. Run in LabVIEW:
ten accessors executable, a `Pair` written and read back whole, the default 1.5 of a field beside it kept; an item
added to the innermost `.ctl` arrived through all three levels. An array default WITH elements is still refused, and
a typedef that IS an array still goes to LabVIEW.

**The accessors** follow the wizard's own: pane 4815, class in 11 and 3, value in 10 (Write) or 2 (Read), errors in
8 and 0, a case on the error around the Bundle or Unbundle By Name; a static one reentrant, a dynamic one not. All
fields go in one call - the slices of §5 are the provider's. All or nothing: if one VI cannot be composed the ones
already written are removed and the wizard gets the whole call. 86 accessors were executable in LabVIEW.

**A class WITHOUT FIELDS needs a real private data control as well**: the first attempt left the empty cluster out
and LabVIEW ended while loading it. `pylv-compose-ctl.py --empty` writes the one LabVIEW writes.

**AN EXE OF LabVIEW 2025 ENDED AT STARTUP ON SUCH A CLASS** (issue #333, reported with 25.3.7f7 64-bit: `Fatal Internal
Error 0x0F1903CE`, `OMUDClassLinker.cpp` 5528, once the class had a field; the provider's class ran). The reporter's
own experiments put the cause in the private data control: with LabVIEW's control in our class the EXE ran, and a save
through LabVIEW, which adds the compiled blocks, did not cure ours. So it was in what such a save leaves alone. Compared
with the ten classes LabVIEW made (`Fixtures/new-class`), the shell round the fields is one and the same there and was a
panel's ordinary cluster in ours:

| | ours until 2026-12-29 | LabVIEW |
|---|---|---|
| the cluster's `objFlags` | 0x602004 | 0x2600004 |
| types the panel lists | two error clusters of the composer's part as well | the used ones, the cluster first |
| `rsrcID` on the cluster's annex, `howGrow`, corner image, colours, an empty `description`, `blinkList` | a panel's | its own |

`pylv-compose-ctl.py` (`labview_shell`, `used_types`) now writes LabVIEW's; what still differs is places. `conId`/`cons`,
`DefaultErrorHandling` and `CtrlIndStyle` of the report are the station's settings (LabVIEW's own classes here have 4833,
0 and 0), and `FPSE` is counted from the heap.

THAT DID NOT CURE IT; the cause is ONE TAG (2026-12-31). The reporter added the control's `VITS` tags one at a time:
`LVClassPrivateDataLastAppliedTimestamp` alone makes the EXE run, the others alone do not, and with `..TypeDesc` alone LabVIEW ended
during the build. In all 45 controls LabVIEW wrote for our fixtures it equals the class TypeDef's `Flag1`, also after LabVIEW
added, removed or bound a field. Our file routes wrote none or left the old one. `scripts/aixml-pylabview/class_stamps.py`
writes it in every route that writes a private data control: create, add, remove and bind a field, and the icon. What an
edit makes untrue of the old fields (`..TabOrder`, `..Timestamp`, `..TypeDesc`, the default data) goes.

ITS VALUE IS 0, NOT THE `Flag1` (2027-01-01). v4.3.0 wrote the `Flag1`, as LabVIEW does, and the reporter's EXE still
ended in every case with a field. With the one value changed it ran: `Flag1` + 1, `Flag1` - 1, 0, another class's. With 0
all six of his cases ran (object only, accessor, parent and child, five fields, no default, a field added to a class of
v4.2.3). His guess, not verified: equal values tell LabVIEW that the other tags are there, which only its own controls have. LabVIEW 2026 (32-bit) builds and runs the
EXE with 0 as well: created, a field added, removed or bound, and an accessor that reads the default 1.

NOT REPRODUCED HERE: LabVIEW 2026 (32-bit, the only one installed) built and ran the EXE without the tag too, and builds and
runs it from all five routes with it. That it cures 2025 rests on the reporter's experiment. A class made before, v4.3.0
and v4.3.1 included, keeps the missing tag or the wrong value until a field of it is added, removed or bound, or it is made again.

**ONE QUALIFIED CLASS NAME IS ONE CLASS.** A VI linking `Bare.lvclass` at two paths was eBad and ended LabVIEW 2026
on load, four times out of four, with no dump. The composer refuses such a VI ("two classes of one name") and
names both files.

**NAMES WITH UMLAUTS: ONE NAME, TWO ENCODINGS** (measured 2026-12-24 on `Größe.lvclass`, fields `Länge`, `Maß`, made
by LabVIEW 2026's providers). Until that day such a class was refused by the accessor route's own check and went to
the provider, because pylabview decodes every string as MacRoman.

| where | encoding |
|---|---|
| owner (`LIBN`), VI name (`LVSR`), qualified names in link records, a typedef's and a class refnum's names, labels | Windows-1252 |
| the components of a path in a link record or a path constant, when one is not ASCII: `PTH2`, a four-letter kind (`rel `, `abs `, `unc `, `!pth`), two-byte lengths | UTF-8 |
| the same path when all of it is ASCII: `PTH0`, one-byte lengths | - |

- The names are decoded and encoded in pylabview itself (`patches.json`, the `name-text-*` entries), so the XML holds
  real text and no script converts a NAME. A heap text and a type's `Label` keep pylabview's MacRoman form and go
  through `lvheap.lv_text` / `pylv_to_text` (`FlatDefaults.FromPyLabview` in the server).
- We write such a path as `PTH0` in Windows-1252; LabVIEW 2026 loads it and turns it into `PTH2` when it saves.
- A name Windows-1252 lacks (`Ωmega`, `Прибор`) is `nameNotCp1252` on every route, before anything is written.
- The server's own scanners read both path forms (`FlatPath`): before, a caller LabVIEW had saved with a link to
  `Erhöhe.vi` was not seen as one, so `hasCallers` could miss it.
- A subVI's terminal `Länge` was read as `L‰nge`, so no composed `Call` could wire it (`aixml2vi.vi_label`).

Run in LabVIEW with umlauts in every name: class, child, interface, accessors, overrides (ours and the provider's), a
method composed in one pass, a typedef on a pane, a class constant, a path constant, swaps on both routes one after
the other, a graft, a library, a project pinned to 20.0. All VIs executable, all values right. For ASCII names
nothing changed: 250 of 250 files of the installation rebuild to the same bytes with and without the patches, and 100
read to the same AIXML.
