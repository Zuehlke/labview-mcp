# Scripting DQMH: creating modules and events from outside the IDE

DQMH (Delacor Queued Message Handler) ships a set of scripting VIs that build modules and events.
This note records **whether and how they can be driven through this server's interfaces**, measured
on 2026-08-31 against DQMH "Delacor QMH Event Scripter 5.0.0.112" under LabVIEW 2026 32-bit.

Read together with [dqmh-patterns.md](dqmh-patterns.md), which describes what a finished module
*looks like*; this note is about how to *make* one.

The short answer: **yes for modules, and yes for events** — both proven end to end. Modules go
through `Script New Module.vi` directly (§5). Events cannot: §6 shows why driving
`Script New Event.vi` from a helper is structurally impossible, and how the supported route is to
drive Delacor's own dialog — which works, at the cost of one synthesised keystroke, because its
OK button is a latched boolean that VI Server may not write.

## 1. The layout: menu VIs versus scripting VIs

Under `<LabVIEW>\project\Delacor\DQMH\` there are two kinds of directory, and only one of them is
callable:

| Directory | Contents | Callable? |
|---|---|---|
| `Event\`, `Module\`, `Testing Tools\`, `Real-Time Tools\` | the **Tools-menu entry points** — `Add New DQMH Module.vi`, `Create New DQMH Event.vi`, … | **No.** These are dialog launchers |
| `_DQMH New Module\`, `_DQMH New Event\`, … | the **implementation**, including `Script New Module.vi`, `Script New Event.vi`, `Parse Project for DQMH Modules.vi` | **Yes** |
| `_support\` | shared helpers | — |

The `.txt` file in each menu directory (`Module\Module.txt`) is the menu ordering, not an API.

**CORRECTED 2026-08-31. This section previously claimed the menu VIs "have no terminals at all",
citing 135–141 byte exports, and used that to conclude they were unscriptable. That was wrong, and
the way it was wrong is worth more than the claim.**

A first export of `Module\Add New DQMH Module.vi` returned 135 bytes — the `<VI>` element and a
description, no controls, no diagram — and `lvai_vi_terminals` duly reported
`errorKind: noTerminalsFound` with the message that such an export means the VI is
"password-protected or otherwise withheld". Re-exported later with `refresh=true`, the same file
gives a full polymorphic terminal listing, and `Event\Create New DQMH Event.vi` goes from 136 bytes
to **80 361 bytes** with its whole diagram and fourteen front-panel controls.

**An empty AIXML export is not proof that a VI is locked.** The likely cause here: those first
exports ran at the very start of a session, with no project open and none of the DQMH libraries in
memory, so LabVIEW could not resolve the hierarchy and returned the bare shell — and
`lvai_convert_vi_to_aixml` **cached that result**, freezing the wrong answer for every later read.

Two rules follow, and they generalise well past DQMH:

- **A suspiciously small export deserves one `refresh=true` before any conclusion is drawn from
  it**, especially for a VI belonging to a library that may not be loaded.
- **Open the project first.** Anything that reads a VI belonging to a framework reads it better
  once that framework is in memory.

The genuinely locked VIs are a different set — `Script New Module.vi` and its siblings under
`_DQMH *\` still export their controls with no `<Diagram>` even on a refresh (§2).

## 2. The source is locked, so connector panes are the whole contract

> **CORRECTED 2026-10-06 — the source is NOT locked.** Re-exported with LabVIEW freshly started,
> `Script New Module.vi` came back at **79 940 bytes with 130 diagram elements** (calls to
> `Script Tester VI.vi`, `Remove Do Something.vi`, `DQMH_Save All This Library.vi`, …), and every
> other `_DQMH *\` scripter exported its diagram too (§9). The 2 452-byte reading below is the same
> artefact as §1: an export taken before the DQMH libraries were in memory. Kept because it is the
> second time one export misled this file.

Every DQMH VI exports its **controls and indicators but no `<Diagram>`**. Measured on
`Script New Module.vi`: 2 452 bytes of AIXML, nine `<Control>`/`<Indicator>` elements, no diagram
node of any kind. All carry `Created using Delacor QMH Event Scripter 5.0.0.112`.

The practical consequence: **the usual move of "export a VI that already calls the target and copy
its exact shape" does not work here.** Delacor's own callers are locked too. Everything below was
derived from terminal names, types and `required` flags — which turned out to be enough, but it
means a wrong guess is not correctable by reading their code.

## 3. An AIXML `Call` cannot reach them — Error 53

> **TRUE ONLY WHILE THEY ARE NOT LOADED — corrected 2026-10-06, §9a.** With the target VIs opened
> loose first, the same `Call` validated, converted and ran. The text below is the not-loaded arm.

This was the first thing tried and it fails:

```
Unsupported SubVI: DQMH New Module.lvlib:Get Module Type Info.vi
Unsupported SubVI: DQMH New Module.lvlib:Script New Module.vi
```

Both spellings refused, qualified and bare alike. The reason is the rule in `CLAUDE.md`:
generation resolves a target **by name against what the installation can find**, and "what the
installation can find" is `vi.lib`, `user.lib` and `LVAddons`. The DQMH scripting VIs live under
`project\Delacor\`, which is none of those, so **no spelling of the qualifier reaches them.** This
is not the library-membership trap — a correct qualifier is not the missing piece, findability is.

## 4. VI Server by path is the route, and it works

`Open VI Reference` takes a **path** and carries no such restriction. The route is:

```
{LV.Application} → Project:Active Project → {LV.Project} → Application     ← the IDE's app ref
   ↓
Open VI Reference (application reference (local) = that app ref, vi path = the DQMH VI)
   ↓
Ctrl Val.Set × n   (values as variants)
   ↓
Run VI (Wait until done = true)
   ↓
Ctrl Val.Get × n   (results as variants)
```

Four things about this that each cost a measurement:

- **The application reference must be the IDE's, not the addon's.** A generated helper runs inside
  the AI addon's application instance, where the IDE's project and its DQMH VIs do not exist.
- **A project must be OPEN AND ACTIVE**, or the first property answers `Error 1055`. Measured: with
  no project open, the probe returned 1055 from the Property Node and nothing else. It is the first
  thing to check when a DQMH helper reports nothing useful.
- **`Ctrl Val.Get` is a real method** even though the VI Server catalogue served by
  `lvai_vi_server_reference` lists only `Ctrl Val.Get All`. Validation accepts a real method name
  and rejects an invented one, which is what settled it.
- **Values move as variants and never need naming.** `External Modules` is an array of six-field
  clusters; carrying it from one `Ctrl Val.Get` straight into one `Ctrl Val.Set` means the helper
  never spells that type out. This is the trick that makes the whole approach tractable.

Two helpers ship for this, and the split is not cosmetic: **`scripts/lvdqmh_module_types.xml`**
reads the catalogue (read-only) and **`scripts/lvdqmh_new_module.xml`** builds the module. The
index must be chosen *before* the build, so it cannot come from the builder's own output — the
builder returns `type strings` as well, but only as a record of the catalogue it used.

> **Superseded 2026-10-06 (§9f).** `lvdqmh_new_module.xml` is no longer this VI Server helper: it
> is a static wrapper calling the LOADED scripters, with a `Script?` input whose FALSE answer is the
> catalogue - so one helper does both halves - and `lvai_dqmh_new_module` drives it. Everything in
> this section and §5 about the three error outputs and `Error 1055` on cleanup describes the old
> helper.

## 5. Creating a module

### 5.1 The two calls are a pair

| Step | VI | Why |
|---|---|---|
| 1 | `DQMH New Module.lvlib:Get Module Type Info.vi` | discover the module-type catalogue |
| 2 | `DQMH New Module.lvlib:Script New Module.vi` | build the module |

`Script New Module.vi`'s terminals:

| Terminal | Type | Flag |
|---|---|---|
| `Module Name` | string | required |
| `Module Save Path` | path | recommended |
| `Module Type` | **uint16** | required |
| `Include Do Something` | bool | required |
| `External Modules` | array of `External Module Info` | required |
| `Library Icon` | `ref{UDClassInst}` | recommended |
| `Project` | `ref{LV.Project}` | required |
| `error in` / `error out` | cluster | recommended |

### 5.2 `Module Type` is an INDEX, not an enum — and that is the trap

The terminal is a **bare uint16 with no enum strings in its export**, so nothing in the pane says
what `0` or `1` means. The meaning is discovered at run time: `Get Module Type Info.vi` returns
`Type Strings` and `Descriptions` as parallel arrays, and `Module Type` indexes them.

Measured on this station:

| index | `Type Strings` | `Descriptions` |
|---|---|---|
| 0 | Singleton | A Singleton module only ever exists as a single instance. |
| 1 | Cloneable | A Cloneable module can have multiple reentrant instances running simultaneously. |
| 2 | Cloneable Panel | Creates a new Cloneable Module that uses the MGI Panel Manager Framework. |
| 3 | Singleton Panel | Creates a new Singleton Module that uses the MGI Panel Manager Framework. |

**Indices 2 and 3 are MGI Panel Manager types — an add-on.** That is the whole point: DQMH 7.x
makes module types *pluggable*, so a station with a add-on installed has more entries than one
without. The list therefore cannot be hardcoded, and **an index is only meaningful next to the
catalogue it came from.** Always read `Type Strings` on the same station and match by name.

### 5.3 `External Modules` is the catalogue, not an option

It is marked `required` and it is where those pluggable types come from — each element carries a
`Location Path`, `Library`, `Tester` and `Custom Scripting VI`. **Pass it through from
`Get Module Type Info.vi`; never pass an empty array.** An empty array would make every index past
the built-in types unreachable and would silently change what a given `Module Type` means.

### 5.4 What a run produces

Measured twice:

| | `Heater`, type 0, Do Something = 1 | `Pump`, type 1, Do Something = 0 |
|---|---|---|
| wall clock | 29.7 s | 42.6 s |
| Delacor `error out` | 0 | 0 |
| files | 58 in the folder, `Heater.lvlib` with 63 members | 83 `.vi`/`.ctl`/`.lvlib` |
| `Do Something*.vi` | present | **absent** |

Both flags demonstrably take effect. The output is the structure documented in
[dqmh-patterns.md](dqmh-patterns.md): `Main.vi`, `Start Module.vi`, `Stop Module.vi`,
`Obtain`/`Destroy Request`/`Broadcast Events.vi`, `Test <Module> API.vi`, and the
`--cluster.ctl` typedefs.

**A Cloneable module is structurally bigger, not just flagged differently.** Measured on
`FirstClone` (type 1, Do Something = 1, 28.2 s): 71 files against 56 for the same request as a
Singleton, and the extra 15 are all clone machinery — `Acquire`/`Obtain`/`Release`/
`Destroy Module Semaphore*.vi`, `Addressed to This Module.vi`, `Get Module Running State.vi` with
`Module Running State--enum.ctl`, `Module Running as Cloneable--error.vi` / `…as Singleton--error.vi`,
and `Init`/`Update Select Module Ring.vi` for the tester's clone selector. It also brings **two
nested libraries**, which `lvai_describe_project` reports in their own right:
`FirstClone.lvlib:Clone Registration.lvlib` and `FirstClone.lvlib:VI Reference Management.lvlib`.
So the module type is checkable after the fact from the file list alone — useful, because the
`.lvlib` mentions both words and grepping it proves nothing.

### 5.5 The directory layout: `Libraries\<ModuleName>\`

A module belongs in its own folder under a `Libraries` folder beside the `.lvproj`, never loose in
the project folder:

```
<project folder>    <project>.lvproj
    Libraries        <ModuleName>\      <- the .lvlib, ~50 VIs and .ctls, and the tester
```

**Pass that folder as `Module Save Path` and Delacor does the rest.** Measured 2026-08-31 with the
path pointing straight at `…\Libraries\Vent`: all 48 files landed there, the project folder stayed
clean, and the scripter wrote the relative URLs itself —

```xml
<Item Name="Vent Module" Type="Folder">
  <Item Name="Vent.lvlib" Type="Library" URL="../Libraries/Vent/Vent.lvlib"/>
</Item>
<Item Name="Test Vent API.vi" Type="VI" URL="../Libraries/Vent/Test Vent API.vi"/>
```

Note the asymmetry, which is Delacor's own and should not be "tidied": the `.lvlib` goes inside a
virtual folder named `<ModuleName> Module`, while the tester is listed at target top level — even
though the tester *file* sits in the module folder with everything else.

Getting this wrong is cheap to avoid and tedious to repair: a module written into the project
folder has to be moved file by file (~56 of them) and the `.lvproj` URLs hand-edited afterwards.
The `.lvlib` itself survives such a move untouched, because it references its members as
`../<name>` — relative to its own folder — so moving the library together with its members keeps
every path valid.

### 5.6 Two things the caller must clean up afterwards

**The scripter invalidates the `Project` reference it was handed.** The first run reported
`Error 1055` from a `Close Reference` while the module itself was built perfectly and Delacor's own
`error out` was 0. Chained into one indicator, that cleanup failure is indistinguishable from a
scripting failure and reads as "the module was not created". So the helper now reports **`error
out`** (everything up to and including the scripting) and **`cleanup error out`** separately —
verified on the second run: `0`, `0`, `1055`.

**LabVIEW MAY adopt the helper VI into the user's project.** After the first run the saved
`.lvproj` listed `lvdqmh_new_module.vi` alongside `Heater.lvlib` — the behaviour `CLAUDE.md`
records, that LabVIEW adopts every VI it has open when it saves a project.

**But it is not reliable, and that matters more than the adoption itself.** Measured over four
runs on 2026-08-31: adopted on three (`Heater`, `DQMHdemo`, `FirstClone` — the last adopting *both*
helpers of that run), **not** adopted on one (`Vent`), with no difference identified between them —
same helpers, same route, same session. So a tool must **always inspect the `.lvproj` afterwards**
rather than either assuming a cleanup is needed or assuming it is not. The condition is open, and
one clean run is not evidence that the next one will be.

Adoption also leaves the helper in memory: regenerating it to the same path then fails with
`Error 1357`, which is why later measurements had to be generated under fresh names.

## 6. Events: the dialog is the only supported route

> **History since 2026-10-06.** The dialog route described in this section - and every
> `scripts\lvdqmh_dlg_*.xml`, `lvdqmh_ring2.xml` and `lvdqmh_args_paste2.xml` helper it names -
> was REMOVED, together with `lvai_dqmh_new_event`'s `useDialog` option, once the headless wrapper
> of §9c covered all four event types: two routes to one result, one of them ending in a keystroke,
> is the duplication the user asked to be rid of. The measurements stay here because they explain
> why the dialog could not be driven reliably.

> **SUPERSEDED 2026-10-06 — §9c.** A generated wrapper scripts all four event types with no
> dialog and no keystroke, and `lvai_dqmh_new_event` uses it by default. This section is the
> dialog route, kept as `useDialog: true` and as the record of how the refnum problem was found.

**Creating an event headless does not work, and the reason is not a missing piece of wiring — it is
that Delacor never built one.** Measured 2026-08-31, in this order.

### 6.1 What does work

`Module Info` — the 19-field, mostly-refnum cluster `Script New Event.vi` wants — is obtainable.
`DQMH New Event.lvlib:Parse Project for DQMH Modules.vi` produces it over the same
VI-Server-by-path route: 506 ms, `error out` 0, every `ProjectItem` refnum resolved. Its `Project`
control is labelled `Project (unwired: Active Project)`, so leaving it unset selects the active
project.

**The carrier-VI pattern also works, and that was the genuinely uncertain part.** A VI whose front
panel holds one control per argument (`Name` as string, `Gewicht` as double), handed to
`Script New Event.vi` as `Arguments VI`, produced a real `SimpleEvent Argument--cluster.ctl` of
12 678 bytes in the module folder. So Delacor's `Script Arguments Cluster.vi` does read an ordinary
generated VI's panel — the same trick `lvai_create_class` uses for private data.

Two traps on the way there, both worth keeping:

- **`Library Owning App` dies with the parse.** `Parse Project…` is run as a top-level VI and then
  *ends*, and LabVIEW releases the refnums a VI opened when it finishes. By the time
  `Script New Event.vi` uses the cluster, that one field is dead — the failure is
  `Error 1025, Application Reference is invalid`, raised inside `Script Arguments Cluster.vi` while
  opening Delacor's own `Argument--cluster.ctt` template. The eleven `ProjectItem` references and
  the `Library` reference survive, being the live project's own objects. A `Bundle By Name` putting
  the helper's own IDE application reference into that field fixes it.
- **The carrier VI is CONSUMED.** After the first run it was gone from disk entirely — not moved,
  not renamed, absent from a filesystem-wide search. Generate a fresh one for every attempt.

### 6.2 Where it stops

With both traps fixed the run got as far as the argument cluster and then **stopped**: no
`SimpleEvent.vi`, `Main.vi` byte-identical to its backup, the `.lvlib` still at 63 members and not
listing the event. One orphaned `.ctl` on disk, nothing else. The module was rolled back from a
backup and `lvai_describe_project` confirmed `missingItems: []`, `missingFiles: []`.

The cause was not established, because the run outlived the MCP client's request timeout while
LabVIEW kept working — so the `error out` was never read.

### 6.2a The real obstacle, settled: EVERY refnum in `Module Info` dies with the parse

> **The "structural dead end" below is REFUTED for a wrapper — 2026-10-06, §9a.** A plain static
> `Call` to the loaded parse VI and the loaded scripter keeps every refnum alive; no
> `Call By Reference` is needed. The measurement here stands for what it tested: a helper that runs
> the parse as its OWN top-level VI.

Instrumenting the helper to write its `error out` to a **file** removed the blindness — the run
outlives the MCP request timeout, but the file does not. Two runs then bracket the problem exactly:

| `Library Owning App` set to | how far it got | error |
|---|---|---|
| the **IDE's** application reference (ours, still open) | past the template, argument cluster **written** | `1055` in `Save VI and Add to Library.vi` |
| **`My Computer`**, read from the parse VI's own output | not even the template | `1025` at `Open VI Reference` in `Script Arguments Cluster.vi` |

Read together these settle it. `My Computer` is *also* an output of the finished parse VI, so
substituting it made things **worse**, not better — and the 1055 in the first row is the `Library`
field failing for the same reason one step later. **`Parse Project for DQMH Modules.vi` is run as a
TOP-LEVEL VI and LabVIEW releases the refnums a VI opened when it stops.** All thirteen refnums in
`Module Info` are dead by the time `Script New Event.vi` touches them; the earlier note that the
`ProjectItem` and `Library` references survive was wrong.

Only **one** of the thirteen can be replaced — the application reference, because the helper holds
its own. The other twelve cannot:

- **`LVLibrary.Open` does not exist** - but `{LV.Application}` **`Library.Open` DOES** (corrected
  2026-10-06: `scripts/lvai_add_one_to_library.xml` and `scripts/lvdqmh_save_library.xml` use it),
  so a `Library` reference CAN be rebuilt; the eleven `ProjectItem`s still cannot. Probed 2026-08-31 on `{LV.Application}`, the way
  `LVClass.Open` was found: `Invoke Node: Invalid method`. (Safe to probe — a wrong *method* is
  rejected cleanly; it is a wrong *class* that provokes the `OMAutoClasses` crash.)
- The VI Server catalogue carries no library or project-item opener either.

**The only route that would work is running the parse as a SUBVI of the helper**, so its refnums
belong to a hierarchy that is still executing. That needs `Call By Reference Node`, which AIXML
does not document and whose strictly-typed VI refnum AIXML cannot express anyway.

So this is a structural dead end with the tools available, not a missing wire. That is a different
and much firmer statement than "it stops", which is all the earlier attempts could say.

**An earlier attempt, before the file logging was in place, killed LabVIEW.** Same partial result — the argument cluster written, nothing else — and no log
file, because the process died first. NI's `_cur.txt` puts the fault inside
`LV AI Core.lvlibp:VI generator.vi` under `ConvertAIXMLToVI.vi`, i.e. in **AIXML generation, not in
Delacor's code**, with `HeapObjMapImpl.cpp(226)` warnings naming our own low uids. That attempt was
also the one carrying a `Constant` whose `type` spelled out eleven `ref{LV.ProjectItem}` fields —
the same class of input as the settled `OMAutoClasses` crash. `docs/labview-crash-signatures.md`
has the analysis; the practical rule is that **a refnum-typed AIXML constant is risky input**, and
the module route never needs one because it moves such values as variants.

Three attempts, three different failure modes, one dead LabVIEW, and no event. The module was
restored from a backup each time and verified clean.

### 6.3 Why not to keep pushing

`Create New DQMH Event.vi` **is readable after all** (§1 — the 136-byte export was a cached
artefact), and reading it shows exactly why a helper cannot substitute for it. Its diagram calls,
in order:

```
Parse Project for DQMH Modules.vi      <- as a SUBVI
Preflight Main VI.vi
Show Arguments Window.vi
Determine Existing Argument Typedef Path.vi
Verify Event Names.vi
Script New Event.vi                    <- as a SUBVI, same hierarchy
Close Scripting References.vi
```

**Parse and Script are subVIs of one running VI.** That is precisely what keeps the thirteen
refnums alive across them, and precisely what a helper driving each as a separate top-level `Run VI`
cannot reproduce (§6.2a). It also runs `Preflight Main VI.vi` and `Verify Event Names.vi` first —
preparation steps a direct call skips entirely.

The dialog carries fourteen front-panel controls, including `Module`, `Event Type`, `Event Name`,
`Event Description`, `Add Tester Button`, `Custom Enqueue VI`, `Broadcast Argument Source`, and
`OK` / `Cancel`, behind an Event Structure.

The project provider under `resource\Framework\Providers\ZE_DQMH\` does no more than launch it:
`CreateEvent_Item_OnCommand.vi` calls `mxLvGetItemRef.vi`, **`FP.Open` with `Activate? = true`** and
**`Run VI` with `Wait Until Done = false`**, pre-selecting the `Module` ring.

**So the entry point Delacor supports is this dialog VI, not `Script New Event.vi`.** Whether it can
be driven headless — set the controls over VI Server, then fire `OK` through a `Value (Signaling)`
property so the Event Structure sees it — is **untested**, and `Show Arguments Window.vi` is a second
dialog that would have to be handled too. Modules are different: `Script New Module.vi` takes plain
values and works end to end (§5).

The route that works today: **Tools ▸ DQMH ▸ Create New DQMH Event**, or the project's right-click
menu, which the provider pre-fills with the module.

## 6.3 Driving the dialog headless: three of four steps work

Measured 2026-08-31 against a running `Create New DQMH Event.vi`. Each step succeeded on its own,
with `error out` 0 and a read-back proving it; the sequence as a whole did not produce an event.

| Step | How | Result |
|---|---|---|
| Set the text and numeric fields | `Ctrl Val.Set` by control **label** | **works** — `Event Name` and `Event Description` read back verbatim |
| Put controls in the Arguments Window | `Select All` + `Copy Selection` on a carrier panel, `Paste Selection` on the dialog's | **works** — the window's `Controls[]` then reported `Name`, `Gewicht` |
| Fire OK | `Value (Signaling)` on the button's reference | **write succeeds** — label read back as `OK` |
| The event itself | Delacor's scripting inside the dialog | **did not happen**; the module was byte-for-byte unchanged |

### The transferable finding: moving controls between panels

`{LV.Panel}` has **no** add-a-control method and `{LV.Application}` offers only
`New LabVIEW Document`, so creating a control on someone else's front panel looks impossible. It is
not: **`Select All` → `Copy Selection` on the source panel, then `Paste Selection` on the target**
moves controls with their labels and types intact, which is all that scripting reading a panel
needs. Combined with an AIXML-generated **carrier VI** — the pattern `lvai_create_class` already
uses for private data fields — that means an argument list can be *authored* as AIXML and then
placed into a dialog that otherwise only accepts hand-dragged controls. `Paste Selection`'s `Pos`
and `Pane` may be left unwired.

This is worth remembering well beyond DQMH.

### Reading a Ring's entries: the cast AIXML *can* express

`Strings []` on `{LV.Ring}` is refused for a reference taken out of `Controls[]` — those are
**generic** control references and the property does not exist on the generic class. The fix is
**`To More Specific Class`**, which is an ordinary AIXML node: its `target class` input takes a
refnum constant of the wanted class (`type="ref{LV.Ring}"`), and the downcast reference then carries
`Strings []` normally.

An earlier revision of this note concluded the entries "could not be read" and fell back on
deriving the index — which is how a run came one button press from scripting into the wrong module.
**Read the list.**

### THE RING ORDER IS NOT WHAT ANYONE WOULD GUESS

Measured on the same project, dialog launched programmatically:

| index | entry |
|---|---|
| 0 | `DQMHdemo.lvlib` |
| 1 | `FirstClone.lvlib` |
| 2 | `Korrekt.lvlib` |
| 3 | `<Select a Module>` |

**The placeholder is LAST, not first.** Two separate assumptions that index 0 was the placeholder —
and therefore that index 1 was the first module — were both wrong, and `Step 6` proved it: with the
ring set to 1 the dialog read *"The new event will be created in FirstClone.lvlib."* The order also
matches neither the project order nor `Parse Project for DQMH Modules.vi`'s output.

**`Step 6` is the verification, and it is free.** That indicator names the target module in words,
and the dialog rewrites it on a module change — so setting the ring through `Value (Signaling)` and
then reading `Step 6` turns an unverifiable index into a checkable fact. With index 0 it read
*"…created in DQMHdemo.lvlib."*

**The dialog needs a round trip to react.** Reading `Step 6` in the same helper run that wrote the
ring returns the OLD text — the write and the Event Structure's response are not synchronous. Read
it in a *separate* tool call.

### The Arguments Window on screen is a TEMPORARY COPY

`Show Arguments Window.vi` does not display `DQMH Arguments Window.vi`. It displays a copy, whose
window title reads:

```
DQMH Arguments Window [lvtemporary_95526.vi] Front Panel on firstDQMH.lvproj
```

The number changes per invocation and the copy has **no file on disk**. Pasting into the template on
disk therefore succeeds, reports the controls back, and changes nothing the dialog will ever read —
the window on screen stays empty. This wasted several rounds and produced a confident wrong
diagnosis (that `Paste Selection` had knocked the window out of its run, since the template read
back as `Idle` — of course it did, it was never the running window).

**Address it by NAME.** `Open VI Reference`'s `vi path` input is polymorphic and accepts a string VI
name for anything in memory. Do **not** run the name through `String To Path`: that makes it a
relative path and the call answers `Error 1445` naming a file beside the helper. Wiring the string
straight in works — pasted into `lvtemporary_95526.vi`, the window's `Controls[]` returned
`Name`, `Gewicht`, and the controls appeared on screen.

Finding the name at run time is the open piece; the title bar shows it, and
`{LV.Application}` `All VIs In Memory` is the obvious place to look.

### Where it stops, and this one is a hard wall: the OK button is LATCHED

With the module verified through `Step 6`, the name and description read back, and the argument
controls in the real window, `Value (Signaling)` on OK still answers **`Error 1193`**.

The cause is not sequencing, timing or state. Measured on the button itself:

```
Label.Text        = "OK"
Mechanical Action = 4   -> Latch When Released
```

**LabVIEW refuses `Value` and `Value (Signaling)` on a latched boolean.** A latch's value belongs to
the run-time between reads, so a property write has nowhere to put it. `Error 1193` is exactly that
refusal. The same call succeeds on the `Module` **ring** in the same dialog and the same execution
state, which is what isolates the cause to the control's mechanical action rather than to anything
about the dialog.

So **VI Server cannot press this button**, and no amount of ordering will change it.

### The synthesised click — and with it the route works end to end

An OS-level click does press it, and the coordinates need not be guessed: **VI Server supplies
them.** Three properties are enough, and the arithmetic is the only subtle part —

```
{LV.VI}      Front Panel Window:Panel Bounds   -> panel area in SCREEN coordinates
{LV.VI}      Front Panel Window:Origin         -> how far the panel is scrolled
{LV.Control} Position:Left / :Top              -> control position within the panel
{LV.Control} Bounds:Area Width / :Area Height  -> to aim at the middle

x = PanelBounds.Left + (Position.Left - Origin.Horizontal) + Width  / 2
y = PanelBounds.Top  + (Position.Top  - Origin.Vertical  ) + Height / 2
```

**The Origin term is not optional.** This dialog is taller than its window and scrolls; measured
here, `Origin` was `(40, -10)` — dropping it would have missed by 40 px horizontally.

Measured 2026-08-31: `PanelBounds = (172, 148, 782, 687)`, `Origin = (40, -10)`, OK at
`(373, 496)` sized `75 x 23` → click at **(542, 665)**, which falls inside the panel bounds as a
sanity check. `SetForegroundWindow` on the dialog, `SetCursorPos`, then `mouse_event` down/up.

> **SUPERSEDED — see §6.7.** This is how the button was first pressed, and it works, but the
> coordinates are unnecessary: `Key Focus` plus one SPACE does the same thing with three fewer
> properties and no arithmetic to get wrong. The helper that computed these coordinates has been
> deleted. The paragraph is kept because the geometry, and the `Origin` term in particular, is the
> reason the shortcut was not obvious.

**And that completed it.** `SimpleEvent`, a Request on `DQMHdemo` with arguments `Name` (string) and
`Gewicht` (double), was created with no human interaction beyond the initial instruction:

| check | result |
|---|---|
| new files | `SimpleEvent.vi`, `SimpleEvent Argument--cluster.ctl` |
| library members | 63 → **65**, both registered |
| `Main.vi` | changed, +3 496 bytes — the MHL frame |
| `Test DQMHdemo API.vi` | changed — the tester button |
| `Request Events--cluster.ctl` | changed — the new event refnum |
| terminals | `Name` [string], `Gewicht` [double], both `required` |
| argument cluster | `cluster{string.Name,double.Gewicht}` |
| VI description | `"Liebe Welt das ist ein Text"` |
| `lvai_describe_project` | `errorCode 0`, `missingItems []`, `missingFiles []` |

**So events ARE scriptable — through the dialog, not through `Script New Event.vi`.** The honest
caveat: one step of the chain is synthesised input, which depends on the dialog being frontmost.
Everything before it is ordinary VI Server and verifies itself. (That step became a keystroke
rather than a click — §6.7.)

### Why it still did not finish

`error out` 0 from the `Value (Signaling)` write means the property was written, **not** that the
Event Structure ran its case. The module never changed, and NI's log for that window carries three
minidumps whose VI call stacks all sit in **our** `VI generator.vi` under `ConvertAIXMLToVI` /
`ValidateAIXML` — the `HeapObjMapImpl.cpp(226)` signature of §  in
`docs/labview-crash-signatures.md`, not anything of Delacor's. Whether the dialog was killed
mid-scripting or never received the event is **not established**.

What is established: the three mechanical steps are available and measured, so the remaining
unknown is narrow. What is not: that this route works end to end. Do not present it as one.

### 6.6 Reproduced, and what the second run added

`SecondEvent` was created the same way on the same module immediately afterwards, following the
written procedure rather than the session that produced it. All seven steps ran clean, and three
documented traps reproduced exactly: the ring order with the placeholder LAST (`0` DQMHdemo,
`1` FirstClone, `2` Korrekt, `3` `<Select a Module>`), `Step 6` still stale inside the writing call
and correct on the next one, and `Origin` again `(40, -10)`.

Two things the second run established that the first could not:

- **The `lvtemporary_*` name can be found without a human.** It was read out of the window title by
  enumerating LabVIEW's visible windows — `DQMH Arguments Window [lvtemporary_961995.vi]` — where
  the first run had it from a screenshot. So no step of the chain needs a person to read the screen.
- **Before the project is closed, the `.lvproj` file is not evidence of what was adopted.**
  `lvai_describe_project` reported ten helper VIs in the project while the file on disk listed none;
  `lvai_close_active_project` then wrote six of them into it. The order must be **close, then read
  the file, then strip** — reading first and finding nothing is a false clean bill.

Result: `SecondEvent.vi` with `Name` [string] and `Gewicht` [double], the `.lvlib` from 65 to 67
members, `Main.vi`'s export from 72 512 to 75 654 bytes carrying both the EHL case and an MHL frame
labelled with the description, and `missingItems`/`missingFiles` empty.

### 6.7 The click was unnecessary: Key Focus plus SPACE

The OK button being Latch When Released was read as "VI Server cannot press it, so compute its
screen position and click". The first half is right and the second was a detour. Measured
2026-09-01 while creating `ThirdEvent`:

| attempt | result |
|---|---|
| write `Mechanical Action` = 0 to disarm the latch, then signal | **`Error 1073`** — not allowed while the VI is running. `MechAction` is U32 and reads 4 |
| write `Key Focus` = true with the dialog behind other windows | `error 0`, and the read-back says **false**. A silent no-op |
| `SetForegroundWindow`, then `Key Focus` = true | read-back **true** |
| focus in one call, SPACE from a *separate* PowerShell invocation | nothing happens — starting the process moved the foreground away |
| foreground **and** SPACE in one invocation | **the event is scripted** |

So the press is: `lvdqmh_dlg_keyfocus.xml` sets `Key Focus` on control index 10 and reads it back,
then one PowerShell script foregrounds the window and sends `keybd_event` VK_SPACE down/up.

**Two rules, both of which cost a failed attempt:**

- **Always read `Key Focus` back.** It returns `error 0` when it did nothing, and a keystroke then
  goes wherever the focus actually is.
- **Foreground and keystroke belong in the same OS-level step.** Splitting them across two tool
  calls loses the foreground to the new process.

The coordinate route — `PanelBounds.Left + (Position.Left - Origin.Horizontal) + Width/2` and the
same for y — is gone from `scripts/`. It worked, and it read three more properties, broke silently
on a scrolled panel, and moved the user's mouse cursor. `lvdqmh_btnpos.xml` was deleted rather than
kept as a fallback, because a fallback nobody exercises is a fallback nobody can trust.

The keystroke is still synthesised input: the dialog must be frontmost, so this is no more
unattended-safe than the click was. It is simply smaller and cannot be thrown off by scrolling.

### 6.8 `Value (Signaling)` re-tested properly — and why the first test was inconclusive

The claim "VI Server cannot press the button" rested on a run that wrote `Value (Signaling)` on
**`{LV.Control}`**, whose value terminal is a variant. That returned `error 0` and the dialog did
nothing — a silent no-op, which is weak evidence: it looks the same as a value that was accepted and
ignored. Re-tested 2026-09-01 on `{LV.Boolean}` via `To More Specific Class`, with a real boolean:

| class written | value | result |
|---|---|---|
| `{LV.Control}` | variant | `error 0`, no effect — **silent no-op** |
| `{LV.Boolean}` | boolean | **`Error 1193`** on the write node, `Property Name: Value (Signaling)` |

The cast itself succeeds (`cast error` 0), so this is LabVIEW refusing the property on a latched
control, not a class mismatch. **The refusal is now measured rather than inferred**, and the generic
route is exposed as the misleading one: a variant handed to `{LV.Control}` is dropped without
complaint. When probing whether a property works, use the SPECIFIC class — a generic write that
reports success may have done nothing.

**Enter does not work either.** `VK_RETURN` to the focused dialog changed nothing; OK is not the
panel's default button. Only SPACE on the focused control presses it.

**And `Key Focus` is flakier than §6.7 suggested.** Across this run it took three attempts:
foreground → focus wrote `false`; foreground again → `false`; foreground again → `true`. Nothing
about the sequence differed. So the rule is not "foreground once, then focus" but:

> Set `Key Focus`, **read it back, and if it is false, foreground the window and try again.** Only
> send the keystroke once the read-back says true.

Without that loop the keystroke goes to whatever else holds focus, silently.

### 6.9 Productised as `lvai_dqmh_new_event` — and what only in-process code hits

The sequence above is fixed, so it became one tool: `lvai_dqmh_new_event` takes a module name, an
event name, a JSON list of typed arguments, and runs the whole chain. Measured 2026-09-01 creating
`FifthEvent` with three arguments: **3.0 s against roughly two minutes by hand**, and the saving is
almost all model latency rather than LabVIEW time.

**Three things broke that had never broken in the hand-driven route**, and each is worth knowing
before automating anything else that drives a GUI:

- **The waits that were free are gone.** The dialog parses the whole project before its module ring
  has entries. Driven by hand that took no code, because a tool call's round trip is seconds — and
  `lvdqmh_dlg_start.xml` says in its own description that it therefore needs no Wait node. In-process
  the first read came back `[""]` and the tool reported the module missing. It now POLLS the ring,
  because the parse takes as long as the project is big.
- **An empty `value` is not a universal default.** The carrier generator emitted
  `<Control type="double" … value=""/>` and got `Error 53, Unrecognized or unsupported attribute set
  in Control with UID 11` — which names the control, not the attribute, and reads like a bad type.
  Numerics need `0`, booleans `false`, only strings and paths take empty. The hand-written carriers
  had `value="0"` all along; the rule was in the examples and did not survive the move into C#.
- **`SetForegroundWindow` does nothing from a background process.** Windows grants the foreground
  only to a process that already has it, and an MCP server never does. From PowerShell it had always
  worked, because the terminal itself was frontmost. The tool's first run logged
  `windowWasFrontmost: false`, sent SPACE anyway, **returned `ok: true` and created nothing**. Two
  fixes: `AttachThreadInput` to the current foreground thread for the duration of the call, which is
  the documented way around the restriction; and no keystroke at all unless the window is confirmed
  frontmost — otherwise it types into whatever the user has in front of them.

That third one is the important one, and it is a process failure rather than a Windows quirk: the
tool had the evidence in hand and reported success anyway. `docs`-wide the rule already existed —
never report success from an empty answer — and it has to hold for a tool's own self-report too.

### 6.10 What the tool's own test runs settled: a BROADCAST gets no case frame at all

Eight events now exist on `DQMHdemo`, five of them built by the tool. Three of the runs were made to
probe edges rather than to be useful, and two of them corrected written rules.

**The verification rule "`Main.vi` changed - that is the MHL frame" is a REQUEST rule.** It was
written from five Requests and does not hold for a Broadcast. Counted 2026-09-01 in `Main.vi`'s AIXML
export, one row per event, by the elements that name it:

| event type | elements in `Main.vi` | what they are |
|---|---|---|
| **Request** (7 of them) | **6** | an EHL `CaseFrame` labelled `Another Module called the "<Event>" API Method.`; an MHL `CaseFrame` labelled with the **event description**; a `FreeLabel`; three argument-cluster `Constant`s |
| **Broadcast** (`MessungFertig`) | **1** | one `Call` to `DQMHdemo.lvlib:MessungFertig.vi`, `uid_parent="root"`, **every input unwired** |

The Broadcast's single node carries its own explanation:

```
comment="#CodeNeeded\0A1. Drop this VI wherever you need to broadcast the
         &quot;MessungFertig&quot; message.\0A2. Delete or edit this label when done."
```

So **a Broadcast is not wired in by scripting, and cannot be**: nothing handles it, because a
broadcast is fired *by* the module and only its author knows when. DQMH drops the call loose on the
root diagram with a `#CodeNeeded` marker and leaves the placement to a person. `Main.vi` does change
- so the check still passes - but what it gained is a stub, not a frame. Verify a Broadcast by
finding that `Call`, and **say in the report that the module does not fire it yet**; a reader who
takes "`Main.vi` changed" as "the event works" will look for a broadcast that never happens.

`#CodeNeeded` is worth knowing as a convention in its own right: it is how DQMH marks code it
scripted but could not finish. Grep an export for it before declaring a scripted module complete.

**Two argument-count edges, both fine.** Neither had been exercised before, and the empty one is the
kind of path that is usually special-cased wrongly:

| event | arguments | result |
|---|---|---|
| `Abschlusstest` | `[]` | 1 input, 1 output - just `error in (no error)` and `error out`. **The `Argument--cluster.ctl` is still created**, empty, and the `.lvlib` still gains two members |
| `Testchen` | one `string` | `hallo` [string] `required`; `.lvlib` 77 -> 79 |

So the `.ctl` is unconditional: two files and two members per event, whatever the argument list. A
missing `.ctl` is a failure even for an event with no data.

### 6.11 The other two event types need MORE than the dialog was being told

`Request` and `Broadcast` were driven end to end (§6.5–§6.10). The other two were assumed to be the
same chain with a different index, and they are not. **`Script New Event.vi`'s connector pane is the
contract**, and read on 2026-09-01 it has three type-dependent inputs where the tool supplied one:

| terminal | type | who needs it |
|---|---|---|
| `Arguments VI` | `ref{LV.VI}` | all four — the request/payload arguments |
| **`Reply Payload VI`** | `ref{LV.VI}` | a **second** arguments VI, for the reply data |
| **`Round Trip (Broadcast)`** | `string` | Round Trip — the name of the broadcast half |

All three are `required`. So a Round Trip driven without the third gets an **unnamed broadcast half**,
and either reply-carrying type driven without the second gets an **empty reply cluster** — and both
script with no error from Delacor. Nothing reports it. That is why `lvai_dqmh_new_event` now *refuses*
the combinations rather than warning: `replyArgumentsJson` on a Request or Broadcast, a
`roundTripBroadcastName` on anything but a Round Trip, and a Round Trip without one.

`Event Type` here is a **real enum** — `uint16{Request,Broadcast,Request and Wait for Reply,Round
Trip}` — unlike `Module Type`, which is a bare `uint16` whose meaning comes from a runtime catalogue
(§5). So for events the index order IS in the pane and matches the tool's list exactly. `Module Type`
in the same pane shows only `{Singleton,Cloneable}` against the catalogue's four, which is the second
reason never to carry a module-type index.

**There are TWO argument windows, and the second one is HIDDEN.** The dialog calls
`Show Arguments Window.vi` **once** and it returns both:

```
outputs="Arguments Window:498.Arguments Window,
         Reply Payload Window:498.Reply Payload Window,
         error out:498.error out"
```

Enumerated with a Request-and-Wait event set up and waiting:

```
visible  [Create New DQMH Event]
visible  [DQMH Arguments Window [lvtemporary_419382.vi] Front Panel on firstDQMH.lvproj/My Computer]
HIDDEN   [DQMH Reply Payload Window [lvtemporary_594745.vi] Front Panel on ...]
```

The reply window is hidden **because of how we drive the dialog, not because of the event type**:
`lvdqmh_dlg_fill3` writes `Event Type` with `Ctrl Val.Set`, which fires no event, so the dialog's own
event case — the thing that would reveal the window — never runs. Hidden makes no difference to VI
Server; it only means the window has to be found by an enumeration that does **not** filter on
`IsWindowVisible`, which is what `Win32.AllTitles` is for.

And **do not signal the text fields to fix that**. `Value (Signaling)` on `Event Type` would run the
dialog's event case and rebuild both argument windows, discarding anything already pasted. The ring
is the one control that must be signalled, and it is signalled first, before any paste.

The two titles cannot be confused — `DQMH Reply Payload Window` does not contain `Arguments Window` —
but that was checked rather than assumed, because the request matcher would otherwise have pasted the
request fields into the reply cluster and reported success.

For completeness, the dialog's front panel as measured, which is the list to reach for when another
type needs something new:

```
Round Trip (Request)   Round Trip (Broadcast)   Event Type   Event Name   Event Description
Module   Existing Request   Broadcast Argument Source {New Argument,Existing Argument}
Enqueue Message VI {Standard,Custom}   Custom Enqueue VI   Add Tester Button   OK   Cancel   Help
```

**Both reply-carrying types were then created end to end.** Two claims written into this file
earlier the same day were wrong and are retracted below, because the way they were wrong is the
useful part.

**`Event Type` sits at `Controls[]` index 1, and signalling it reveals the reply window.** Harvested
with `lvdqmh_dlg_probe`, which also confirmed the two indices the tool already carried:

```
 0 Module (Ring)          1 Event Type (Ring)      2 Add Tester Button      3 Enqueue Message VI
 4 Existing Request       5 Custom Enqueue VI      6 Broadcast Arg Source   7 Event Name
 8 Round Trip (Broadcast) 9 Event Description     10 OK                    11 Cancel
12 Help                  13 Round Trip (Request)  14 Step 6                15 Context Help
```

`Value (Signaling)` on index 1 turns the Reply Payload Window from `HIDDEN` to `visible` in one
call. `Ctrl Val.Set` on the same control does not, and neither does re-signalling the module ring.
The tool now does this for the two reply-carrying types only, before any paste, and checks the
control's own `Label.Text` so a shifted `Controls[]` order is caught at the write rather than three
steps later.

**ROUND TRIP: four files, and the reply lands on the BROADCAST half.**

| check | result |
|---|---|
| files | **four**: `RoundTripTest.vi`, `RoundTripTestDone.vi`, `… Argument--cluster.ctl`, `… (Reply Payload)--cluster.ctl` |
| `.lvlib` members | 88 to **92**, so **+4** for this type |
| the broadcast half | named exactly as `roundTripBroadcastName` was passed |
| `RoundTripTest.vi` | `Auftrag` in, `wait for reply (T)` in, `error out` and `timed out?` out |
| `RoundTripTestDone.vi` | **`Reply Payload [cluster{double.Ergebnis, cluster{…}.RoundTripTest_error}]`** as an INPUT |

So the reply field is there. A Round Trip answers *through* the broadcast, so its payload is an input
to the broadcast VI, not an output of the request VI — which is why looking only at the request VI
made it seem lost.

**RETRACTED: "a paste into the hidden reply window is accepted and then ignored".** It is not
ignored. `ReplyTest3` was created with the window revealed and its request VI still shows no
`Reply Payload` output, so revealing it changed nothing observable — but the cluster is correct.
`pylv_extract` on `ReplyTest3 (Reply Payload)--cluster.ctl` gives:

```
<TypeDesc Type="NumFloat64" Prop1="0" Format="inline" Label="Istwert" />
```

with `Stabil` beside it. The reply fields reached the cluster in every run.

**RETRACTED: the file-size argument.** "14 208 bytes for a one-field cluster, so my 14 164 must be
empty" was reasoning from a quantity that does not track content:
`RoundTripTest (Reply Payload)--cluster.ctl` is **13 939 bytes** — the smallest of all of them — and
demonstrably carries `Ergebnis`. **A `.ctl`'s size says nothing about its fields**, any more than a
raw byte search does: `Kanal` and `Sollwert` do not appear as ASCII in an argument cluster whose
event plainly has both terminals. Read a `.ctl` with `pylv_extract` and look at `VCTP`, or read the
VI that uses it with `lvai_vi_terminals`. Nothing cheaper is sound.

> **Contradicted 2026-10-06 on the headless route (§9c)**: `GetSpeed.vi` carries a `Reply Payload`
> output. The dialog-route events below were not re-checked.

**What is still open for Request and Wait for Reply**: its request VI carries no `Reply Payload`
output, while DQMH's own `Do Something Else and Wait for Reply.vi` has one
(`cluster{double.Value, error}`, conIdx 2). The cluster file is right, so this is about the connector
pane, not the data. Whether a *scripted* R&W event is simply shaped that way — Delacor's example
comes from the module template, not from the event scripter — is **not settled**. A run driven by
hand through the same dialog produced the same shape, which points at DQMH rather than at this
route, but the hand-driven run's reply fields were not recorded, so it is not proof.

**The OK press needed a SECOND attempt in both runs**, and this is what makes the retry loop worth
having rather than a nicety:

```
focusOk    attempt 1  label OK  focusSettled true
pressSpace attempt 1  skipped: the dialog did not come to the foreground
focusOk    attempt 2  label OK  focusSettled true
pressSpace attempt 2  windowWasFrontmost true       <- scripted
```

Key focus settles on the first try; the *foreground* does not. Refusing to send the keystroke
without a confirmed foreground, and trying again, is the whole difference between a run that works
and one that types a space into whatever the user has in front of them.

### 6.11a The control run: one event of each type, and what it caught

Four events, one per type, created in one session as a deliberate control. Two defects fell out of
it that seven earlier successful runs had not shown, and both were of the worst kind — the tool
answered `ok: true`.

**A SYNTHESISED SPACE CAN BE DELIVERED AND THE BUTTON NOT FIRE.** The Request ran clean:
`focusSettled: true`, `windowWasFrontmost: true`, `pressSpace` sent, `ok: true`. **No event was
created.** The dialog simply stayed open. Every self-check the tool had passed, because all of them
measured the *keystroke* and none the *outcome*.

**And the miss then corrupted the NEXT event.** The Broadcast issued afterwards found that dialog
still open, adopted it — and its arguments window still held the Request's `Sollwert`. So
`KontrollBroadcast.vi` was scripted with `Sollwert` [double] **and** `Status` [string] on its pane: a
wrong public contract, from a run whose every reported step was fine. One silent miss, two wrong
outcomes, and the leaked argument looked like the primary bug until the missing Request explained it.

Two checks were added, and each catches one half:

| check | what it does |
|---|---|
| **the dialog must CLOSE** after the press | Delacor's dialog closes when OK is accepted, so its disappearance is the cheapest proof the button fired. `dialogClosed: false` now means retry, not success |
| **surplus labels are refused** | `CompareLabels` compares the window's controls to the expected set **both ways**. Missing was always checked; surplus is what shipped the wrong event |

The re-run proves the first one works: `pressSpace attempt 1  dialogClosed: false`, then
`attempt 2  dialogClosed: true`. Same conditions, same reported foreground — so **the press failing
is routine, not exceptional**, and every earlier run that "worked first time" was luck.

**The lesson is the general one this file keeps relearning**: a self-check that measures the
mechanism is not a check on the result. `focusSettled`, `windowWasFrontmost` and `target labels` all
describe what the tool *did*; only the dialog closing describes what LabVIEW *accepted*.

With both checks in place the full matrix came out exactly as predicted — 11 files and **+11**
`.lvlib` members for the four events, 2 + 2 + 3 + 4:

| event | type | files | members | pane |
|---|---|---|---|---|
| `KontrollRequest` | Request | 2 | +2 | `Sollwert` [double] required |
| `KontrollBroadcast` | Broadcast | 2 | +2 | *(carries the leaked `Sollwert` — created before the fix)* |
| `KontrollReply` | Request and Wait for Reply | 3 | +3 | `Kanal` in, `wait for reply (T)` in, `timed out?` out |
| `KontrollRoundTrip` + `…Done` | Round Trip | 4 | +4 | broadcast half: `Reply Payload [cluster{double.Ergebnis, …KontrollRoundTrip_error}]` |

### 6.12 `GetForegroundWindow() == 0` means the desktop is locked

The `ReplyTest` run filled the dialog correctly, confirmed the module by name, pasted both arguments —
and then reported `Key Focus never settled` after five attempts. §6.8 already knew focus was flaky and
prescribed a retry loop, so the message looked like that same flakiness and sent the next step at
LabVIEW. It was not:

| probe | result |
|---|---|
| `SetForegroundWindow` on the dialog, with `AttachThreadInput` | **false** |
| `GetForegroundWindow()` | **0** |

**A null foreground window means no window can hold the foreground** — a locked workstation, a running
screensaver, a disconnected session. The keystroke route cannot work there at all, and no number of
retries changes that. `lvai_dqmh_new_event` now checks this **before starting the dialog** and answers
`errorKind: desktopNotInteractive` in one sentence, rather than driving six steps and stopping one
short with a message about LabVIEW.

This is the sharpest form of the limitation the tool has always reported: not "needs the dialog
frontmost" but "needs a desktop that has a foreground at all".

### 6.13 When `lvai_open_file` answers Error 7 for everything

Getting a project active for the run above failed in a way worth writing down, because the error names
the wrong cause:

```
Error 7 ... OpenFile.vi
LabVIEW: (Hex 0x7) File not found. The file might be in a different location or deleted.
```

The file was there. Three things were established before believing anything:

- It is **not the project**: a freshly written six-line minimal `.lvproj` in a scratch folder got the
  same Error 7.
- It is **not LabVIEW being unresponsive**: `lvai_describe_project` read the *same* project in the
  same second with `errorCode 0` and `missingFiles: []`.
- It is **not the line endings**. `sed -i` on the `.lvproj` while stripping adopted helpers had turned
  every CRLF into LF — real, and worth repairing since every other `.lvproj` on the station is CRLF —
  but restoring them changed nothing. Recorded because the theory was stated before it was tested.

**What worked was the gesture a person would use: open the `.lvproj` through its file association**
(`Start-Process 'C:\temp\...\x.lvproj'`). Windows hands the file to the already-running LabVIEW, which
opens it and makes it active — after which the dialog started, the ring listed all three modules and
every step ran. So a wedged `OpenFile.vi` is not a dead end.

The cause of the Error 7 is **not established**. What is: it is universal while it lasts, it does not
implicate the file, and there is a way around it.

**And strip helpers from a `.lvproj` with a tool that preserves CRLF.** `sed -i` does not. Nothing
broke that has been traced to it, but a project file whose every line differs from its last committed
version hides the one line that was meant to change.

## 7. What is not reachable this way

> **SUPERSEDED 2026-10-06 by §9.** Every menu function has a scriptable VI underneath, and its
> connector pane is now read. The paragraph below is what was believed before.

`Validate DQMH Module.vi`, `Rename DQMH Module.vi`, `Rename`/`Remove`/`Convert DQMH Event.vi` are
all **menu VIs with no connector pane** (§1), so there is nothing to drive. Whether an underlying
scriptable VI exists for each has not been checked — `_DQMH Rename Module\`, `_DQMH Remove Event\`
and `_DQMH Validate Module\` exist as directories and are the place to look. Do that with
`lvai_vi_terminals` before assuming either way.

## 8. Summary

| Capability | Route | Status |
|---|---|---|
| List module types | `Get Module Type Info.vi` over VI Server | **measured**, 121 ms |
| Create a module | `+ Script New Module.vi` | **measured end to end**, 30–43 s |
| Find modules in a project | `Parse Project for DQMH Modules.vi` | **measured**, 506 ms |
| Create **any of the four event types** with NO dialog | generated wrapper around the loaded `Script New Event.vi` — §9c | **measured end to end 2026-10-06**, 13–24 s with every check, the tester wired and the scripted members saved; `lvai_dqmh_new_event`'s default |
| Create a **Request** or **Broadcast** event through the dialog | `Create New DQMH Event.vi` over VI Server + one SPACE keystroke — §6.9 | **measured end to end**, 2.6–3.0 s via `lvai_dqmh_new_event`; needs a desktop with a foreground |
| Create a **Request and Wait for Reply** event | same, plus the Reply Payload Window — §6.11 | **measured end to end**: three files, +3 members, `wait for reply (T)` in, and the reply cluster carries the pasted fields. Its request VI exposed no `Reply Payload` output on this route; the headless route's does (§9c) |
| Create a **Round Trip** event | same, plus `roundTripBroadcastName` — §6.11 | **measured end to end**: four files, +4 members, the broadcast half named as passed, its `Reply Payload` input carrying the reply field |
| Create a **unit test** for a request event | generated wrapper calling the loaded scripters — §9a | **measured end to end 2026-10-06**, 1.3 s, no dialog; `lvai_dqmh_new_unit_test` |
| Validate / rename / remove / convert / RT tester / template | the `_DQMH *\` scripter under each menu VI — §9 | **panes read 2026-10-06, not run** |

## 9. Every menu function is "parse, pick, script, close" — and Delacor already ships one headless

Measured 2026-10-06: the ten menu VIs and the scripter under each exported with their diagrams
(DQMH 7.x, LabVIEW 2026 32-bit, no project open). **All ten follow one shape:**

```
Parse Project for DQMH Modules.vi   -> DQMH Modules (array of Module Info), My Computer
  user picks a Module from a ring   -> index into DQMH Modules
Get All Events in Module.vi         -> Event Info (array), Ring Strings
  user picks an Event from a ring   -> index into Event Info
<scripter>(Module Info, Event Info, index, …)
Close Scripting References.vi       (Module Info)
```

The dialog contributes only the two ring choices, a few text fields and a latched `OK`. Everything
else is subVI calls with plain inputs — **so each menu function is reachable without its dialog,
PROVIDED the parse and the scripter run as subVIs of ONE caller.** That is the §6.2a refnum rule:
`Module Info` carries thirteen refnums that die when a top-level parse ends.

**Delacor built exactly that caller once:** `_DQMH Validate Module\Validate DQMH Module (Headless).vi`
takes a project PATH and returns a `Validation Results` string. Its diagram is `Project.Open` →
`Parse Project for DQMH Modules.vi` → `Validation Engine.vi` → `Close Scripting References.vi`. It
is the template for every other headless wrapper.

| Menu function | Scripter (`<lib>:<VI>`) | Inputs beyond `Module Info` / `error in` | Needs `Module Info`? |
|---|---|---|---|
| Add New Module | `DQMH New Module.lvlib:Script New Module.vi` | Project, Module Name, Save Path, Module Type, Include Do Something, External Modules | no — **headless today** (§5) |
| Create New Event | `DQMH New Event.lvlib:Script New Event.vi` | Event Type, Event Name, Description, Arguments VI, Reply Payload VI, Round Trip (Broadcast), Existing Argument Path, Add Tester Button, Custom Enqueue VI | yes |
| Remove Event | `DQMH Remove Event.lvlib:Remove Event.vi` | Event Info, Removed Event Index, Removed Event Name (`""` = use index), Main VI | yes |
| Rename Event | `DQMH Rename Event.lvlib:Rename Event.vi` | Event Info, Renamed Event Index, New Event Name, Project | yes |
| Convert Event | `DQMH Convert Event.lvlib:Convert Event.vi` | Event Info, Converted Event Index, Project | yes |
| New Unit Test | `DQMH New Unit Test.lvlib:Script Unit Test.vi` | Event Info, Event to Unit Test, project owning folder | yes |
| Rename Module | `DQMH Rename Module.lvlib:Scripter - Rename Module.vi` | New Module Name, My Computer | yes |
| Create RT Tester | `DQMH Create RT Tester.lvlib:Scripter - Create RT Tester.vi` | — | yes |
| Remove Do Something | `DQMH Remove Do Something.lvlib:Remove Do Something.vi` | Project, Module Library, Removal Target, Exact Tester to Match | no |
| Create Module Template | `DQMH Create Module Template.lvlib:Create Template Core.vi` | Source Library Path, Description, Relative Location, LabVIEW Data | no — plain values |
| Validate Module | `Validate DQMH Module (Headless).vi` | Project (path) → Validation Results (string) | no — **headless by Delacor** |

`Create New DQMH Event.vi` additionally runs `Preflight Main VI.vi`, `Verify Event Names.vi`,
`Check if OK to Proceed.vi` and `Determine Existing Argument Typedef Path.vi` before scripting; a
wrapper should call them too rather than skip the checks.

**Settled for the unit-test row, §9a:** an AIXML `Call` resolves these project-library members once
they are opened, so a generated wrapper can call them.

**Licence:** the DQMH licence (`vi.lib\Delacor\Delacor QMH Toolkit\DQMHLicenseAgreementApril2020.txt`,
§1.2) permits distributing derivative works only in executable form and excludes a "software library
or thin wrapper" exposing the product's source. A wrapper that CALLS the user's installed scripters
ships no Delacor code; copying their diagrams into this repository would. Not legal advice.

### 9a. Measured: New DQMH Unit Test with no dialog

2026-10-06, fixture `C:\temp\DQMH_UT_Spike` with one Singleton module `UTPump` (Do Something
kept). The wrapper `scripts/lvdqmh_new_unit_test.xml` calls `Parse Project for DQMH Modules.vi` ->
`Get All Events in Module.vi` (Request events, as Delacor's dialog sets it) -> `Script Unit Test.vi`
-> `Close Scripting References.vi` on every parsed module, picking module and event by NAME.

| arm | result |
|---|---|
| A - wrapper generated with nothing opened | `Error 53` at convert, naming all four targets; nothing written |
| B - the four targets opened loose first (`lvai_open_file viPaths`) | **validate `errorCode 0`**, convert clean, 17 864 bytes, `execState 1`, links relative into `project\Delacor\DQMH\_DQMH New Event\` and `\_DQMH New Unit Test\` |
| run, `NoSuchModule` | 233 ms, `Module Index -1`, no file touched |
| run, `UTPump.lvlib` / `Do Something` | 394 ms, `Event Index -1` - the names carry their extension |
| run, `UTPump.lvlib` / `Do Something.vi` | 1 267 ms, `error out` 0, unit test written |

The wrapper ran in the AI addon's application instance through `lvai_run_vi_and_read_values`; the
IDE-instance launcher kept in reserve was not needed. **Delacor's spellings are file names**:
`Module Names = [UTPump.lvlib]`, `Event Names = [Do Something.vi, Do Something Else.vi, Do Something
Else and Wait for Reply.vi]` - so the Request filter includes Request-and-Wait events.

What `Script Unit Test.vi` wrote: `Unit Tests\UTPump\Test - UTPump - Do Something 1.vi`,
`UTPump setup.vi`, `UTPump teardown.vi`, and it saved the `.lvproj` itself with a `Unit Tests` >
`UTPump` folder listing them. The `.lvlib` was byte-identical, `Main.vi` and the tester untouched,
`missingItems`/`missingFiles` empty.

**The test VI is `execState 0` by Delacor's design**: four Event Structure frames with no event
configured, each carrying `#CodeNeeded` ("Configure this frame for the Module Did Stop broadcast
event..."). Delacor's own `templates\Unit Test Request.vit` is `execState 0` as well - the control
that settles it. Setup and teardown read 1.

**Filled and run since 2026-11-18** (`argumentsJson`, `expectedJson`, `runTest`). On a DQMH 7.x
Request and Wait for Reply event the template's `No Error` frame calls the request VI with every
argument unwired, an `Unbundle By Name` with no field and an `Equal?` with no inputs feed `Pass`.
The tool exports that VI, puts the argument values in as constants, compares each expected reply
field and `timed out?` (FALSE) with `Equal?`, ANDs them into `Pass`, and generates the VI over its
own path on pane 4815, keeping Delacor's frames, call and error chain (`DqmhUnitTestFill`).
Measured on the Bausteine project: Set Stock Washer = 12 passed, Get Stock Washer = 12 passed, a
deliberately wrong 99 answered `pass: false`; setup and teardown ran around each.

Two things the first try got wrong, both fixed: the state was read with the VI outside the
project's instance and answered 0 for a test that ran and passed (it calls `Inventory.lvlib:...`);
the project is now closed before the VI is written and the VI opened THROUGH the project before
its state is read. And a field name refused only after scripting left a broken `Get Stock 6`
behind; the names are now checked against the request VI before anything is scripted.

**This contradicts `docs/aixml-call-loaded-vi.md` §3**: there `ValidateAIXML` refused a loaded
project-local target in every arm; here it ACCEPTED loaded project-library members. Recorded there
as section 9.

Not measured yet: the wrapper from disk in a fresh LabVIEW with the targets not loaded, a second
module, a Cloneable module.

### 9b. Productised as `lvai_dqmh_new_unit_test` - and what acceptance added

Accepted 2026-10-06 over raw MCP stdio against the built exe, on the same fixture:

| call | answer |
|---|---|
| `NoSuchModule` / `Do Something` | `moduleNotFound`, `moduleNames: [UTPump.lvlib]` |
| `UTPump` / `Did Something` (a broadcast) | `eventNotFound`, `requestEvents` lists the three requests, 1.3 s |
| `utpump` / `do something else` | `ok`, three runs (module respelt, then event), 1.4 s, `Test - UTPump - Do Something Else 1.vi` created, `execState 0` |
| `UTPump` / `Do Something Else and Wait for Reply`, wrapper regenerated | `ok`, 2.4 s including generation |

Afterwards every URL in the `.lvproj` resolved and `project\Delacor\` held no file of that date.
A second test for the same module writes only the test VI; setup and teardown already exist.

**WITH A PROJECT ACTIVE, THE TARGETS MUST BE OPENED THROUGH THAT PROJECT.** The spike generated the
wrapper with the project CLOSED. The first tool run had the project active, opened the four targets
loose, and the conversion answered `Error 53` three times. Opening the same four with the project
pair (`lvai_open_file projectPath + projectName + viPaths`) and changing nothing else, the same
document converted clean. That is the application-instance rule of `docs/aixml-call-loaded-vi.md`
§3: a VI generated with a project active lives in the project's instance, so its subVIs must be
loaded there. The tool now opens them through the active project.

**DELACOR'S OWN SAVE ADOPTS OUR HELPERS.** `Script Unit Test.vi` saves the project, and LabVIEW
listed `lvai_run_and_read.vi` and `lvdqmh_new_unit_test.vi` from `%TEMP%\LabVIEWMCP\helpers` in the
`.lvproj` on the first run, and the wrapper alone on the regeneration run. The tool reports them as
`adoptedHelpers`; `lvai_close_active_project` with `projectPath` swept them both times. The `.lvproj`
cannot be cleaned by the tool itself, because LabVIEW holds it open.

### 9c. Events with no dialog - all four types, measured and productised

2026-10-06, same fixture. `lvai_dqmh_new_event` now takes this route by default; the dialog route
of §6 stays reachable as `useDialog: true`.

**The wrapper** is `scripts/lvdqmh_script_new_event.xml`: `Parse Project for DQMH Modules.vi` ->
the module picked by NAME -> `DQMH Remove Event.lvlib:Get All Events in Module.vi` (the variant the
dialog uses) -> `Script New Event.vi` -> `Close Scripting References.vi` on the other modules. A
`Script?` input makes a DRY run that parses and reports the module's folder and events and scripts
nothing. The arguments come from CARRIER VIs passed as `Arguments VI` / `Reply Payload VI` - one
control per argument and nothing else, an empty one for no reply - and Delacor DELETES both
carrier files after every scripted run, the empty ones included.

**What the wrapper leaves out on purpose, and the tool does instead.** Four of the dialog's helpers
answer a failed check with a MODAL dialog, and a modal stops every scripted call:

| Delacor VI | modal on | replaced by |
|---|---|---|
| `Check if OK to Proceed.vi` | blank or invalid names, reserved argument labels (`module id`, `error in (no error)`, `error out`, `timed out?`), duplicate labels, tabs, groups, unsaved typedefs | the same checks in C#, before LabVIEW is touched |
| `Verify Event Names.vi` | `<event>.vi` already in the module folder; a Round Trip's two names equal | file check on the folder the dry run reports |
| `Preflight Main VI.vi` | event name equal (ignoring case) to a frame of Main.vi's message-handling case structure | Main.vi exported, EVERY case name compared - stricter, never looser |
| `Show Arguments Window.vi` | - (opens the two argument windows) | the carriers |

`Script New Event.vi` itself still calls `Simple Error Handler.vi` with the OK-dialog type, so a
REAL scripting error raises a modal. The wrapper never hands it an incoming error, and the tool
answers a run that does not return with `scriptingTimedOut` and the visible window titles.

**Measured - first by the wrapper alone, then through the tool:**

| type | new files | `.lvlib` | tool, end to end |
|---|---|---|---|
| Request `SetPressure` (`Pressure`, `Unit`) | 2 | +2 | 14.8 s |
| Broadcast `PressureAlarm` (`Pressure`) | 2 | +2 | 12.9 s |
| Request and Wait for Reply `GetPressure` (`Channel` -> `Pressure`) | 3 | +3 | 19.1 s |
| Round Trip `Calibrate` + `CalibrationDone` (`Points` -> `Offset`) | 4 | +4 | 24.3 s |

Every new event VI read `execState 1`. The reply fields reached the reply cluster for both
reply-carrying types, and **the Request and Wait VI DOES carry a `Reply Payload` output**
(`cluster{double.Speed, GetSpeed_error}`) - §6.11's "its request VI exposes no `Reply Payload`
output" is contradicted on this route; whether the dialog-route events differ was not re-checked.
The refusals ran too: a reserved argument name in 0 s, an existing event and `Initialize` (one of
Main.vi's 50 case names) in 2.5 s each, nothing written.

**DIRTY IS NOT A GATE FOR EVENTS.** Delacor's event dialog leaves `Any Dirty Modules?` UNWIRED (its
unit-test dialog does gate on it). Scripting an event leaves 1-5 module members modified in memory
- `Init Module.vi`, `Start Module.vi`, `Obtain Request Events.vi`, `Request Events--cluster.ctl`,
`Obtain Broadcast Events for Registration.vi` - so a dirty gate refused every second event of a
session, measured. The tool gates on `Any Locked Modules?` only, and afterwards SAVES exactly what
the scripting left dirty when nothing was dirty before the call (`scripts/lvdqmh_dirty_members.xml`,
Delacor's own `Is Project Item Dirty.vi` test: the front-panel and block-diagram modification
bitsets). If something was dirty before, it saves nothing and lists it. A unit test straight after
four events then worked.

**THE TESTER BREAKS, AND THE TOOL REPAIRS IT** - the user's rule of 2026-10-06. Delacor drops the
new request VI into the tester's frame with its REQUIRED inputs unwired: `Test UTPump API.vi` went
`execState 1 -> 0` at the first Request with arguments. `scripts/lvdqmh_wire_tester_event.xml`
finds every call of the event VI in the tester (nested frames included) and puts a CONTROL on each
unwired input - the DQMH tester convention, read in the button's frame - through the generic
`scripts/lvbd_fill_unwired_inputs.xml`. After each event the tester read 1, and a second run over
the same event changed nothing (same md5). Three things that cost a run each:

- `{LV.SubVI}` `VI Name` reads a library member QUALIFIED (`UTPump.lvlib:SetSpeed.vi`), a loose VI
  bare, a polymorphic VI its instance name;
- a SubVI node's `Terminals[]` returns EVERY slot of the callee's pattern - 12 on 4815 - and the
  unassigned ones have an EMPTY name; `Create Control` on one answers `Error 1074`, and that error
  then stops the save;
- `wait for reply (T)` is an unwired input too, and gets its own control with the callee's default.

**MAIN.VI BREAKS ON A BROADCAST WITH ARGUMENTS, AND THE TOOL DOES NOT REPAIR IT.** The loose
`#CodeNeeded` call of §6.10 has its REQUIRED inputs unwired, so `Main.vi` went `1 -> 0` at the
first Broadcast with an argument. A Round Trip's broadcast half does not do it - it is wired inside
the request's message frame. Wiring constants would compile and FIRE the broadcast once at module
start, because the call sits free on the diagram; where it belongs is the module author's call.
The tool reports `completionNeeded`, and says when Main.vi was already broken before the call.

**THE RUN HELPER WAS STRING-ONLY FOR DQMH.** `DqmhTools.RunAsync` drove helpers through
`lvai_run_and_read.vi`, whose `Ctrl Val.Set` takes a string variant on a STRING control only. The
dialog helpers take strings, so nothing showed it; the event wrapper's enum, booleans and paths
came back with EVERY value missing, which read as `noDqmhModules`. It uses
`lvai_run_and_read_typed.vi` now, and surfaces that helper's own error.

**THE CARRIERS ARE ADOPTED AS MISSING FILES.** Generated with the project active, the carriers live
in the project's application instance; Delacor deletes their files but not the VIs in memory, and
the next project save - here the unit test's - listed `Arguments.vi` and `Reply Payload.vi` with
`file not there`, beside our helpers. `lvai_close_active_project` with `projectPath` removed all
five. Every answer carries a `projectHygiene` note saying so.

**Not measured:** a Cloneable module, a module with an `Existing Argument` broadcast (the tool
always scripts new arguments), a custom enqueue VI, and the route in a LabVIEW where the four
Delacor targets were never opened before the first call.

### 9d. Remove, rename, convert and validate with no dialog - measured 2026-10-06

Same fixture, backed up first. The three edits are wrappers again - `scripts/lvdqmh_remove_event.xml`,
`lvdqmh_rename_event.xml`, `lvdqmh_convert_event.xml` - and each calls two shared helpers folded out
for the size budget: `lvdqmh_pick_event.xml` (parse, pick the module and the event by name, close
the other modules) and `lvdqmh_close_modules.xml`. A flat remove wrapper measured 20 dependency
stages. **The generation order is a chain**: Delacor's VIs opened through the active project, then
each helper generated AND opened through the project, then the wrapper. Validation refused every
wrapper with `Unsupported SubVI` even with everything opened - see `docs/aixml-call-loaded-vi.md`
section 9 - so they are converted without it. After a scripted convert and rename the targets
stopped resolving once and had to be opened again; the tools open them before every generation.

Delacor's remove, rename and convert dialogs all REFUSE a project with unsaved modules (its
create-event dialog does not), so these wrappers gate on `Any Dirty Modules?` as well as
`Any Locked Modules?`. A live test held: with three dirty members and `Script?` TRUE the wrapper
answered `Scripted?` FALSE and changed nothing.

| step | wall | `.lvlib` | what changed |
|---|---|---|---|
| dry runs (all three) | 1.3-1.5 s | = | nothing, byte-identical |
| convert `SetPressure` | 44.5 s | 76 -> 77 | `+ SetPressure (Reply Payload)--cluster.ctl`; the event gained `wait for reply (T)`, `Reply Payload`, `timed out?` |
| rename `GetSpeed` -> `ReadSpeed` | 3.6 s | 77, **stale on disk** | 3 files renamed; EHL re-registered |
| remove `PressureAlarm` (Broadcast) | 1.4 s | 77 -> 75 | 2 files gone |
| remove `SpeedChanged` (Broadcast) | 2.1 s | 75 -> 73 | 2 files gone |
| remove `Calibrate` (Round Trip) | 2.2 s | 73 -> 69 | 4 files gone - `Dependent Broadcast?` TRUE, `CalibrationDone` |

**What Delacor leaves for a person - none of it is ours:**

- **Rename does not save the `.lvlib`.** On disk it still listed the three deleted GetSpeed files,
  and NEITHER Parse's `Any Dirty Modules?` NOR the members' modification bits report it.
  `scripts/lvdqmh_save_library.xml` (`{LV.Application}` `Library.Open` -> `{LV.Library}` `Save`,
  115 ms) saves it, and `lvai_dqmh_rename_event` runs it. The message frame's selector, its
  label, the message string and the tester's button keep the OLD name.
- **Convert keeps the old message frame**, labelled `#Code_Review_Todo ... converted ... delete
  this frame`, beside a new one with the SAME selector `"SetPressure"`. Whether that duplicate
  alone breaks Main.vi was not separated - Main.vi was already broken.
- **Removing a Broadcast does NOT repair Main.vi** - the opposite of what the first draft of the
  tool's description claimed. The loose `#CodeNeeded` call stays, pointing at the deleted VI, and
  the tester's broadcast frame becomes `<#11>: Unknown Event (0x0)`; the tester went `1 -> 0` at the
  first removal. Removing a Round Trip leaves its message frame with a `#Code_Review_Todo ... has
  been removed` label calling the missing `CalibrationDone.vi`, and the tester answers
  `Missing subVI UTPump.lvlib:Calibrate.vi`. Delacor's dialog opens the Error List for exactly
  this; the tools answer `completionNeeded`.
- `Check for Dependent Broadcast.vi` returned `CalibrationDone` as the NAME even for `PressureAlarm`,
  with the flag FALSE, so the wrapper gates the name on the flag.

**Validate** is Delacor's `Validate DQMH Module (Headless).vi`, no wrapper: `Project` (path) in,
`Validation Results` (string) out, no `error out`, every Simple Error Handler wired to "no dialog".
14.2 s with the project closed, 6.1 s with it open and active; afterwards the project was left
active in the second arm and none in the first. The text is `PASS: <n> Modules Validated`, or
`FAIL: <n> Modules Analyzed` plus one `Test Failure;<library>;<category>;<issue>` or
`Test Error;<library>;<message>` line per finding, or `ERROR: <message>`.
**It answered `PASS` after every step above, while Main.vi and the tester were not executable** -
it checks DQMH structure, not whether the code runs. `lvai_dqmh_validate_module` says so.

Not measured: whether a person's clean-up of those frames is scriptable; a Cloneable module.

### 9e. Module functions, the template, and the save dialog - measured 2026-10-06

**Rename module, RT tester, Remove Do Something** are wrappers like §9d -
`scripts/lvdqmh_rename_module.xml`, `lvdqmh_create_rt_tester.xml`, `lvdqmh_remove_do_something.xml`
- and the two tester-based ones call a third shared helper, `lvdqmh_find_testers.xml` (Delacor's
`Find Tester on Disk.vi` and `Find RT Tester on Disk.vi`, each path emptied unless its flag is TRUE:
ungated, `RT Tester Found?` FALSE came back with an unrelated VI's path). `lvdqmh_pick_event.xml`
gained `Library Names`, Parse's `All Libraries in Project` (`array{string.Name}`, every library the
project holds, vi.lib ones included).

| function | measured | what to know |
|---|---|---|
| rename `UTRen` -> `UTRenamed` | 22.5 s | Delacor ends in `Save All This Project`: 52 files in OTHER modules re-saved. Folder and tester renamed; the `.lvproj` virtual folder keeps `UTRen Module` |
| RT tester on `UTClone` | 3.2 s | `Test UTClone API-RT.vi` beside the tester, listed at target level; **execState 0 by design** (`#CodeNeeded ... including wiring required inputs`). Delacor's menu VI asks Parse for **Both** module types - not Cloneable only, as expected |
| Remove Do Something on `UTDos` | 4.6 s | 4 events and 4 typedefs gone, Main.vi and tester stay executable. A second run answers **Error 1055** (`To More Specific Class` in `Script Tester.vi`) - refused from the dry run now |

**The module template is NOT a wrapper.** `Create Template Core.vi` ends in a One Button Dialog on
SUCCESS and Simple Error Handler's OK dialog on error - an unconditional modal. What it does was
read off its export: with `LabVIEW Data` TRUE it deletes and re-copies the module's folder into
`<Template Folders Source>\<Relative Location>\<Name>`, and either way it writes
`<MetaData Folder>\<Name>.xml` from its `Meta Data XML Template` constant (six `%s`: Title,
Description, LocationPath, LibraryPath, TesterPath, AbsolutePaths; CustomVIPath is a literal empty).
`Get External Module Info.vi` reads those files by REGEX, not as XML, and `Get Module Type Info.vi`
appends each one after `[Singleton, Cloneable]`. `lvai_dqmh_create_module_template` repeats those two
steps in C#: the folders from running Delacor's `Template Folders--constant.vi`, the text from the
constant in the user's own installed `Create Template Core.vi` - nothing of Delacor's is stored in
this repository - and a template that is not the six-slot one measured here is refused. Accepted:
`UTDos` appeared as module type **4** in Delacor's catalogue in 0.9 s; a second call was refused as
`templateExists` (Delacor's tool would have wiped it). The acceptance template was removed again.

**CONVERT BREAKS Main.vi, now separated.** On a module whose Main.vi was executable (`UTFinal`),
converting `Pong` took it `1 -> 0`: the old message frame Delacor keeps, `#Code_Review_Todo`, has
the same selector as the new one. Until that frame is deleted the module does not run.

**LabVIEW'S "Save changes before closing?" DIALOG STOPPED TWO RUNS.** Measured with a window observer
while it was on screen: title `Save changes before closing?`, class `LVDChild`, **no UI Automation
elements at all**, buttons `Save - All` (focused) and `Don't Save - All`, `Cancel` disabled
("Programmatic close cannot be cancelled"). It listed `Request Events--cluster.ctl` and
`Obtain Request Events.vi` during a CONVERT that followed a rename; the convert waited 289 s and
299 s for a person. The cause was ours: the API tester is NOT a library member, the post-scripting
save only looked at `<Module>.lvlib:*`, and Delacor's scripters SAVE THE PROJECT as they go. Three
changes, all in every scripted DQMH tool:

- **Precondition**: nothing in the project folder may be unsaved before scripting - library members
  and loose files (tester, RT tester, unit tests) alike - or the call answers
  `unsavedChangesInProject` naming them.
- **After scripting**: everything newly unsaved in the project folder is saved, one exact name at a
  time; our helpers, vi.lib and Delacor's own VIs are never in that set.
- **A dialog watch** (`DqmhDialogWatch`) runs beside every scripted run and answers that dialog with
  `Save - All` - the user's instruction of 2026-10-06 was to watch for it and decide. Thanks to the
  precondition the dialog can list nothing but the call's own changes, and not saving them leaves
  the module half-edited on disk (the renamed event's typedef kept its old name). Because there is
  no automation interface it fronts the dialog and presses SPACE on the focused button, once; one
  that stays open is reported, not pressed again.

With the first two in place the sequence that produced the dialog - create, rename, convert, unit
test - ran in 1.5-7.5 s per step with NO dialog, observed. So the watch has not had to fire since;
its keystroke route is the one the dialog-driven event tool measured on 2026-09-01.

### 9f. Module creation as a tool - `lvai_dqmh_new_module`, measured 2026-10-06

The VI Server helper of §4-§5 was rewritten as a static wrapper like every other DQMH function -
`scripts/lvdqmh_new_module.xml` calls `Get Module Type Info.vi`, `Default Module Icon.vi` and
`Script New Module.vi`, all opened through the active project first. Its pane: `Module Name`,
`Module Save Path`, `Module Type Index` (uint16), `Include Do Something` (TRUE by default),
`Script?`, `error in`; out `Type Strings`, `Descriptions`, `Scripted?`, `error out`. With `Script?`
FALSE it only reads the catalogue, which is the tool's dry run - so the type is chosen by NAME
before anything is written, and the old two-helper split is gone. 8 stages, 1220 x 445 px, where
the VI Server helper had 19 stages and 2239 px. `lvdqmh_module_types.xml` stays for the template
tool and was renumbered onto uids from 4200.

| run | type | Do Something | time | result |
|---|---|---|---|---|
| `UTNew` | Singleton | kept | 16.9 s | Main.vi and tester executable, nothing unsaved, no dialog |
| `UTNew2` | Cloneable | declined | 31.3 s | the same, and no `Do Something*.vi` written |
| `UTNew3`, through the tool over raw stdio | `cloneable` | kept | 28.2 s | `ok: true`, 91 files, both VIs executable, nothing to save, no dialog; the close's sweep removed the adopted `lvdqmh_new_module.vi` |

The two refusals of that acceptance run cost 0.6 s (`moduleExists` for `UTNew`, naming
`Broadcast Events--cluster.ctl` in its folder) and 6.4 s (`moduleTypeNotFound` for `Single`, with
the four catalogue names and Delacor's descriptions under `detail`) - the second pays for the
wrapper and the dry run, which is the price of naming the right spellings.

**Delacor's own pre-checks, read off its dialog's export, are made by the tool** because the dialog
answers each with a modal: the name is non-empty after trimming, the save path is absolute, the
save folder holds **no LabVIEW file at its top level** (`.vi .vit .ctl .ctt .lvclass .lvlib .lvproj
.rtm .llb .lvlibp .xctl .xnode .vim` - other files and sub-folders are allowed, Delacor's DQMH-502),
and no library of that name is in the project, compared without case. A first version refused any
non-empty folder, which is stricter than Delacor and would refuse a folder holding only a
`.gitkeep`. **`Script New Module.vi` creates the folder itself** and has no existence check of its
own, so the tool does not create it - a refusal later would otherwise leave an empty folder behind.

The type match is exact and ignores case only: `Singleton` is not `Singleton Panel` (the MGI
add-on's type), and an index is never accepted in place of a name. The answer carries `catalogue`
on every path, refusals included, so a wrong type costs one call and names the right spellings.

### 9g. The all-features build, and what it changed - 2026-10-06

One agent built `DQMH_AllFeatures` with every headless tool and nothing else (its transcript was
audited: no `useDialog`, no `lvdqmh_dlg_*` helper, no keystroke) in **596 s** end to end. Two of
its findings changed the module tool.

**`lvai_dqmh_new_module` OUTLIVED THE CLIENT.** Both module calls answered `Request timed out` on
the client - its ceiling is exactly 60 s and not raisable from here (`docs/lvclass-creation.md`) -
while the server finished both: on a LabVIEW started seconds earlier, opening Delacor's VIs,
generating the wrapper and scripting took about two minutes and one. The modules were on disk; the
answers, with the verification in them, were lost. The tool now runs the creation DETACHED from the
request (`Infra/ResumableCall.cs`) and answers within `answerWithinSeconds` (default 45): past it
the answer is `errorKind: stillRunning`, nothing has failed, and **the same call again waits on the
SAME run** and returns its answer with `answeredFromEarlierCall: true`. A call for a DIFFERENT module
while one runs is `anotherCallStillRunning`, because both would script one LabVIEW. Accepted over
raw stdio: `answerWithinSeconds: 5` answered `stillRunning` at 5.0 s, a second module was refused,
and the repeat collected `ok: true` (`Freezer`, 19.6 s of work, both VIs executable). A server
restart loses a running job's answer, not its module - `moduleExists` then carries a hint saying so.

**`lvai_dqmh_new_event` runs the same way since 2026-10-30.** The first event on a freshly started
LabVIEW, on grpc, outlived the 60 s: `Request timed out`, the event written and executable, its
`completionNeeded` lost, and the same call again refused as `eventNameInUse`. It is keyed on every
argument, answers `stillRunning` past `answerWithinSeconds` (45), and the same call collects the
answer. A finished job is dropped instead of handed out when LabVIEW restarted after it began, or
when it finished more than ten minutes ago - a killed LabVIEW's "no port" failure was once handed
to the same call on the next instance.

**`answerWithinSeconds` is capped at 47 since 2026-11-23.** The server-wide `LateCalls` answers every
call at 50 s (below). A larger value never took effect: `LateCalls` answered its generic
`stillRunning` first, without the tool's `progress` or its own retry hint. `ResumableCall.Budget`
now caps the value 3 s below `LateCalls.AnswerWithin`. A wait longer than ~47 s inside one call
is not possible anyway: the client gives up at 60 s.

**The restart that loses the answer is caused by ANOTHER tool's timeout - measured 2026-11-22.**
Both ATM DQMH builds of that day (`C:\Temp\ATM_linted`, `C:\Temp\ATM_linted2`) lost the module
answer the same way, read from the client's own log
(`%LOCALAPPDATA%\claude-cli-nodejs\Cache\<project>\mcp-logs-labview\`):

| | build 1 | build 2 (cold) |
|---|---|---|
| module call, `stillRunning` at 45 s | 09:24:08 | 09:56:08 |
| a PARALLEL agent's `lvai_generate_vi` hits the 60 s ceiling: `Request timed out` | 09:25:26.9 | 09:57:41.0 |
| every call still in flight on that connection: `Connection closed` | 09:25:34.1 (the module retry itself) | 09:57:46.0 (a `generate_vis`) |
| the next module call, same arguments | `moduleExists` | `moduleExists` after 3 s |

The client answers a request timeout by dropping the stdio connection and starting a NEW server
process; the old one is orphaned, not ended (three `LabVIEWMCP.exe` alive afterwards, one started
at the second drop's second, 10:59:11 local). `ResumableCall`'s jobs live in the OLD process's
memory, which finishes the module on disk - so the new process has no job under the key and the
retry runs the creation again, into a folder that already holds it. The module tool did nothing
wrong; its retry protocol cannot survive a process change. The `generate_vi` that triggered it
waited behind Delacor's scripting for one LabVIEW: any tool can pass 60 s while a long DQMH run
holds the instance.

**Fixed the same day, in three parts:**
- **No call reaches 60 s any more** (`Infra/LateCalls.cs`, in `DiagnosingTool`): every tool that has
  not finished after 50 s answers `stillRunning` and goes on in the server; the SAME call (same
  tool, same arguments) collects it. A call in time is untouched - result, exceptions,
  cancellation. Unlike `ResumableCall` there is no one-job-per-tool rule, so two agents'
  `generate_vi` still run side by side, and a late call keeps its place in `ParallelCalls` until
  its work ends.
- **A job outlives its process** (`Infra/JobStore.cs`): `ResumableCall` jobs from their start, late
  calls once late, are written to `%TEMP%\LabVIEWMCP\jobs` with the owner's pid and start time.
  A new process attaches to a job its live predecessor still runs (`runningInEarlierServerProcess`)
  and hands out its answer (`answeredFromEarlierServerProcess`); a dead owner without an answer
  means the work runs again.
- **The server waits for its jobs at shutdown** (`Program.cs`, `JobStore.DrainAsync`, at most
  10 min). Measured over raw stdio: with stdin closed, the server ended in under a second and took
  a running job with it - the handover would only have worked for a client that never closes
  stdin.

Verified over raw stdio (`LABVIEWMCP_ANSWER_WITHIN_SECONDS=2`, `lvai_exec_state` over the 71 VIs of
`ATM_linted2`, about 17 s): server A answered `stillRunning` at 2.1 s, its stdin was closed, A stayed
alive; server B answered `stillRunning` with `runningInEarlierServerProcess` six times and then the
full answer with `answeredFromEarlierServerProcess`; the work ran once, A exited, no job file was
left. The same replay found a race the unit tests had not: the answer's write could land after its
collection removed the file, and the next same call on a fresh process was handed that old answer.
The write and the removal now share one lock (`A_collected_answer_never_stays_on_disk`).

Verified through the real Claude client after a restart (same day): `lvai_exec_state` over 260
`vi.lib\Utility` VIs answered `stillRunning` at 50.1 s - the client's log reads `completed
successfully in 50s`, no `Request timed out`, no `Connection closed` - and the same call 100 s
later collected all 260 (`executableVis` 260, `answeredFromEarlierCall: true`) in 14 ms. No new
server process appeared and no job file was left.

**A late call says how far it has got, and is collected by its id (2026-11-28, issue #163).** A
driver build's `lvai_add_to_library` answered `stillRunning` six times and its `lvai_run_lunit_tests`
eight times, each with nothing but its age, and each repeat sent the call's whole arguments again
(a 6 KB `itemsJson`). A slow call and a stuck one looked the same - and the add_to_library was in
fact opening a vendor driver's 2 000 VIs to save them. Now:
- a `stillRunning` answer carries `jobId` (the job file's name, a hash of tool and arguments),
  `tool`, and `progress` - what the tool reported last through `CallProgress`: `step`, `done` of
  `total`, `current`, `stage`, `updatedSecondsAgo`; `{"reported": false}` for a tool that reports
  nothing;
- `lvai_job_status jobId=...` collects it with nothing else sent: the answer once there is one
  (waited for up to `AnswerWithin` - 5 s, so the status call itself never goes late), else
  `stillRunning` with the progress; `unknownJob` for an id collected already. The same call again
  still works;
- the job file follows the progress at most once a second while the call is late, so a server
  process that replaced this one shows it too (`runningInEarlierServerProcess`).
Tools that report: `lvai_generate_vis` (per entry), `lvai_add_to_library` (finding callers, per
item, saving callers), every tool opening VIs through a project (`HousekeepingHelpers`), the icon
batch of `lvai_set_vi_icon` (per VI), `lvai_set_owner_icon` (members, read-back in runs),
`lvai_lunit_add_test_method` (per method) and `lvai_run_lunit_tests` (one stage: LUnit's run is one
LabVIEW call with no count inside). Pinned by `CallProgressTests`; `scripts/mcp_drive.py` collects
an entry through `lvai_job_status` with `"collectBy": "jobStatus"` and prints each late answer's
progress.

Live, with `LABVIEWMCP_ANSWER_WITHIN_SECONDS=3` against LabVIEW 2026: `lvai_generate_vis` over four
VIs answered `progress` 1/4, 2/4, 3/4 (`current` the VI in work) through eight `lvai_job_status`
calls and then its answer (`answeredFromEarlierCall`); `lvai_add_to_library` over six VIs 1/6 to
5/6; the same-call route still collected a third batch; an unknown id answered `unknownJob`.
**The measurement found a bug the unit tests had not:** the collecting call was COUNTED as a
parallel call beside its own still-running job, and the project close right after was refused for
60 s (`projectChangeWhileParallel` naming `lvai_add_to_library, lvai_job_status`). The same held for
the same call sent again, since 2026-11-22. `lvai_job_status` is now `NotCounted`, and a repeat whose
key is still running (`LateCalls.IsPending`) enters as `ParallelCalls.NotEntered`; measured again, a
close right after a late batch collected by `lvai_job_status` went through. *(Since 2026-12-22 there is no window: a repeat that collects takes no place at all, because the
place is taken by the work itself - `docs/build-contract.md` §8a.)*

**A MODULE FROM A TEMPLATE FAILED WITH 56003 - beside the module the template was made from.**
`Script New Module.vi` opens the template's library by path (`{LV.Application}` `Library.Open`),
and with a library of the same NAME already in memory that open answers 56003. Measured as an A/B:
in the source module's own project (`Heater.lvlib` loaded) `Chiller` from the `Heater` template
failed twice; in a fresh empty project the same call created it in 22.5 s. So the tool reads the
template's `LibraryPath` from Delacor's metadata file and refuses a project that already holds that
library (`templateLibraryInProject`, 0.7 s, nothing written), and names the clash if 56003 comes
back anyway. **A template is made in one project and used in another** - that is Delacor's design,
not a limit of ours.

**And a template copies the module AS IT IS.** The `Chiller` made in the empty project read
`execState 0` on Main.vi and tester, because the `Heater` it came from was broken (a loose
`#CodeNeeded` broadcast call, a duplicate frame from a convert). `lvai_dqmh_create_module_template`
now reads the source's Main.vi and tester first and answers `warning` when either is not
executable, plus a `usageNote` on the 56003 rule.

**Measured and not yet fixed, from the same build:** removing a plain REQUEST took Logger's Main.vi
and tester `1 -> 0` (the documentation had named only Broadcast and Round Trip removals);
`lvai_dqmh_create_rt_tester` answered `rtTesterPath: ""` for a file it created; after a module
rename `moduleNames` still listed the old name while the read-back found the new one; and the
template title is always the module name - Delacor's metadata has no separate one.

**THE DIALOG ROUTE IS GONE (same day).** With every DQMH menu function reachable headless, the
event tool's `useDialog` option, its ~650 lines of dialog driving and the nine helpers it ran
(`lvdqmh_dlg_start`, `_fill3`, `_keyfocus`, `_probe`, `_getstring`, `_setstring`, `_signal`,
`lvdqmh_ring2`, `lvdqmh_args_paste2`) were deleted - the user's instruction, no duplicate routes.
What stays of the window layer is what `DqmhDialogWatch` needs to answer LabVIEW's own
`Save changes before closing?` modal, which is not Delacor's dialog and has no other route.

### 9h. Filling a message frame - `lvai_dqmh_place_handler`, measured 2026-10-06

Every scripted event leaves its MHL frame with a `#CodeNeeded` label, and no tool put code there,
so the ATM build on a DQMH back end could not be finished. The frame's shape is Delacor's and the
same for every event (read off two modules): `Variant To Data` unpacks the message data, an
`Unbundle By Name` exposes each argument BY FIELD NAME, and for a Request and Wait for Reply a
`Bundle By Name` takes each reply field by name plus `<Event>_error`, then `Send Notification`
answers the caller. So the code goes in as ONE handler subVI whose terminals are named after
those fields, and every wire is a name match.

`scripts/lvdqmh_place_frame_handler.xml` finds the frame among every Case Structure on the
diagram (`{LV.CaseStructure}` `Frame Names` + `Frames[]`; LabVIEW lists a string selector WITH
spaces around its quotes, ` "Verify Account" `), picks the first node of each class in the frame -
`NamedUnbundler`, `Function` (Variant To Data), `NamedBundler` - creates the handler with NI's
own `New VI Object` (`vi object class` = `ref{LV.SubVI}`, `style` an empty variant, `path` the
handler, as NI's Message Maker does) and wires through the generic
`scripts/lvbd_connect_by_names.xml` (terminals by `Name`, `Connect Wire` on the sink). It deletes
the free text matching `^#CodeNeeded` - a frame has TWO `Text` decorations, the other is the
frame's description - and saves Main.vi. A dry run reads the frame without changing it.

Accepted on the ATM's Bank module over raw stdio, all four frames: Verify Account (7 wires),
Deposit (5), Withdraw (6), Get Balance (4), 2.4-2.7 s each, `missing: []`; a Deposit handler
aimed at Get Balance was refused `namesDoNotMatch` naming `Amount` and `Balance`; a second
placement into a filled frame was refused `frameAlreadyHasCode`.

**THE CAUSE WAS IN THE FRAME, and the USER found it in the IDE: Delacor's reply frame carries a
`Merge Errors` whose SECOND `error in` is unwired** - in LabVIEW 2026 that input is required, so
one Request and Wait for Reply event breaks Main.vi (reproduced on a fresh module: `1` after
creation, `0` after one such event, also read fresh from disk). Nothing on the VI Server side named
it: the AIXML diff showed both frames wired like a plain Request's, a traversal of all 272 wires
found none `Is Broken?`, every other VI of the module was executable, and NI's own
`vi.lib\AppBuilder\AB_Get_Detailed_BrokenVI_Message.vi` (helper `scripts/lvbd_broken_reason.xml`)
answered 1003 with an EMPTY list. VI Server calls that node class `Bundler`. `scripts/lvbd_broken_wires.xml` stays as the cheap first check for the faults it CAN see - a
broken wire.

The tool therefore wires the handler's `error out` into that free input as well, and the connect
helper never picks a sink that already carries a wire - both inputs are named `error in`, and a
name search alone found the wired one first. A sink so skipped is listed with a ` <wired>` mark,
which the C# plan strips before it compares field names (the first acceptance after the change
refused all four frames as `namesDoNotMatch` on `output cluster <wired>`). Re-run from a backup of
the module: four frames filled, 2.4-2.7 s each, `missing: []`, and **Main.vi went `0 -> 1` with
the fourth** - the first three each still left another frame's input open. The ATM then started:
`Start Module` answered no error where it had answered 1003, and a signalled card insertion
enabled `User Input` and `Enter`. `lvai_dqmh_new_event` names this cause in `completionNeeded`
now instead of blaming a Broadcast that a reply-only module does not have.

**A HANDLER OUT OF SIGHT AND AN ERROR OUT INTO NOTHING - the user's finding of 2026-10-31,
fixed the same day.** In the `DQMH_EscapingTest` example (DQMH 7.1.2) the `Start Logging`
handler was not visible in its frame: its wires ran off the frame's bottom edge, and its
`error out` was unwired. Both were the tool's doing, and both passed every check - Main.vi was
executable, `connected` complete, `ok: true`.

- **Out of sight.** The helper gave `New VI Object` the argument source's `Position` as
  `position/next to`. `Position` reads in the PANE's coordinates; `New VI Object` and `Move` take
  a position relative to the OWNER diagram - the same fact `lvbd_layout_apply` already records
  ("why every object is moved twice"). So the handler landed offset by the frame's own origin,
  and a DQMH frame does not grow: LabVIEW clips the node, Main.vi still runs. A pylabview read of
  the saved Main.vi found four subVI nodes outside their structure. The helper now aims the
  handler right of the argument source, clamps it into the frame's case structure (10 px margin,
  30 px for the selector), and moves it with `Move` TWICE - the first move reveals the offset, the
  second applies `target + target - landed`. It then reads the handler's `Position` and `Bounds`
  back and answers `Placement` = `inside;l,t,r,b;frame l,t,r,b` or `OUTSIDE;...`; the tool's `ok`
  is false unless it reads `inside`.
- **Error out into nothing.** A plain Request has no reply and no `Merge Errors`, so the plan only
  warned *"it stays unwired"* - an error from the handler was lost in silence. A handler with both
  error terminals now goes IN SERIES into the error source's wire through the new generic
  `scripts/lvbd_splice_by_names.xml`: the wire leaving `Variant To Data`'s `error out` is deleted,
  the source is wired to the handler's `error in`, and the handler's `error out` to every sink
  the old wire fed. The answer's `errorChain` reads `spliced;<sinks>;`, and `ok` requires it.
  A reply frame keeps its `Merge Errors` route unchanged.

Accepted over raw stdio on a fresh Singleton module (`C:\temp\DQMH_PlaceFix`, one Request
`Set Value`, one Request and Wait for Reply `Get Value`): `placement` `inside` for both,
`errorChain` `spliced;1;` for the Request, Main.vi `execState 1`, and the rendered diagram shows
both handlers inside their frames with the error wire running through the Request's handler.

**Still open: the `#DQMH_CodeNeeded` label of a DQMH 7.1 frame is NOT deleted.** The dry run
lists no such text among the frame's decorations, so the cause is not only the pattern - it
was `^#CodeNeeded` and is `^#[A-Z_]*CodeNeeded` now, because `Match Pattern` has no groups and
`^#(DQMH_)?CodeNeeded` would match neither spelling. Where 7.1 keeps that label is not measured.
An agent's build of 2026-12-16 (`C:\Temp\DQMHAgentCheck`, one Request) reported the frame's label
DELETED by the tool, so this does not hold for every frame; what decides it is not known.

### 9h-2. Module data in a message frame, and new data fields - measured 2026-11-12

A user's feedback: logic inside a DQMH module must keep its state in the module's data cluster,
never in a functional global (`docs/dqmh-patterns.md` section 12). `lvai_dqmh_place_handler` had
no way to reach the cluster - it wired arguments and reply fields only - so a handler that had to
remember anything had nowhere to put it but an FGV. Measured on a copy of the ATM's Account
Manager (DQMH 7.1.2, LabVIEW 2026, pylabview backend):

- **New VI Object cannot create a Bundle or Unbundle By Name.** Class `NamedUnbundler` /
  `NamedBundler` with a `uint32` style answered Error 1054. `Move` with `duplicate` TRUE CAN copy
  one from another VI into a diagram - but its `reference out` is the ORIGINAL in the donor, not
  the copy (wiring through it answered 1062). The copy is found in the target diagram instead: the
  node of its class whose `input cluster` (Unbundle) or `output cluster` (Bundle) is still
  unwired. Writing `Element Names[]` on a one-output copy with two names left ONE output, and
  `Resize` did not compose, so the donor is GENERATED per call with nodes that already carry
  exactly the field names (`DqmhFrameTools.ModuleDataDonorAixml`).
- **The data wire** in an MHL frame is the frame's input tunnel whose outside wire's source
  terminal is owned by a `LeftShiftRegister` (VI Server `Owner` + `Class Name`); the other inputs
  come from `DynamicDispatchSubVI` (Dequeue) and `SelectorTunnel`. Its one sink inside an
  untouched frame is a `SelectorTunnel` - the class name ends in `Tunnel`, it is not equal to it.
  The helper `scripts/lvdqmh_wire_module_data.xml` (with the generic `lvbd_terminal_by_name.xml`
  and `lvbd_move_to.xml`) deletes the pass-through wire for writes, wires the copied Unbundle to
  the handler's `<field> in`, the handler's `<field> out` into the copied Bundle and the Bundle to
  the output tunnel. Read back from the saved Main.vi: `Configure Handler.vi`'s `Accounts File
  out` into a `Bundle By Name` `Accounts File` on the data wire, its output into the frame's
  tunnel.
- **Adding a field.** `lvai_create_typedef overwrite` on `Module Data--cluster.ctl` wrote a valid
  typedef - and Main.vi went eBad with `Missing typedef Account Manager.lvlib:Module
  Data--cluster.ctl`: the rewritten file is no longer a member of the library. Editing in place
  works: open the `.ctl` in the project's application instance, `Move` (duplicate TRUE) each donor
  control onto the typedef's `{LV.Cluster}` as owner, save it. The fields came back `Status,
  Accounts File, Last Balance`, Main.vi stayed executable, and saving Main.vi afterwards put the
  new type into its `Data Cluster` constant on disk (`scripts/lvdqmh_add_module_data_fields.xml`,
  tool `lvai_dqmh_add_module_data`; a second run added `Last Account` and `Request Count` below
  the last element).
- **Reply errors.** The Hampel conventions put a Request and Wait for Reply's error into the reply
  only. The place helper now feeds Delacor's `Merge Errors` from the frame's error source (Variant
  To Data) instead of the handler, so the input is still wired (an unwired one keeps Main.vi
  broken, section 9h) and the handler's error reaches the requester alone.

- **Through the tool, live (after the rebuild).** `lvai_dqmh_place_handler` with
  `Get Configuration Handler.vi` (input `Accounts File in`, output `Accounts File`) on the empty
  Request and Wait for Reply frame `Get Configuration`: the dry run answered the five data fields,
  the read `Accounts File->Accounts File in` and `moduleDataWire: pass-through`; the placement
  answered `ok: true`, `moduleData.connected: [Accounts File->Accounts File in]`, and Main.vi went
  `0 -> 1`. Read back: an Unbundle By Name `Accounts File` on the data tunnel feeds the handler,
  the handler's `error out` feeds only the reply's `error`, Merge Errors takes Variant To Data's
  error on both inputs. RUN: a test VI (Start Module, Synchronize Module Events, `Configure` with
  a path, `Get Configuration`, Stop Module) answered the path it had stored, twice with two
  different paths, `timed out?` false, no error - module state kept on the shift register, no FGV.

- **Retest from scratch through the agents (2026-11-12, `C:\temp\DQMH_Retest`).** A new
  project; `labview-dqmh-module` built a Singleton `Counter` (no Do Something), the events
  `Configure` (Request, `Step`), `Increment` (Request, no argument) and `Get Count` (Request and
  Wait for Reply, reply `Count`), and added `Step` and `Count` with `lvai_dqmh_add_module_data`
  (fields `Status, Step, Count`). In parallel `labview-vi-generator` built three stateless
  handlers named `Step`/`Step out`, `Step in`+`Count in`/`Count out` and `Count in`/`Count`. All
  three placements answered `ok: true`; Main.vi went `0 -> 1` with the Get Count handler. Read
  back: every frame has its Unbundle/Bundle By Name on the data wire, Get Count's handler error
  feeds the reply only, Merge Errors takes Variant To Data's error. RUN: Configure Step 5,
  Increment x3, Get Count answered 15; Step 7, x4 answered 28; no error, no timeout. A second
  `Count` was refused `fieldExists`. Found on the way, and fixed the same day: an event with no
  arguments carries Delacor's placeholder field `Boolean`, which the plan reports as "Argument
  'Boolean' is not taken by the handler"; `connected` lists `error out->error in` twice in a reply
  frame without naming the nodes; and `lvai_dqmh_new_event`'s `createdFiles`/`modifiedFiles` scan
  the whole project folder, so files a parallel agent wrote elsewhere showed up as the event's. Now: a lone `Boolean` argument is not warned about; the answer's `wires` names both nodes of every wire (`Variant To Data 'error out' -> Merge Errors 'error in'`) and marks one the helper did not report `NOT CONNECTED`; `lvai_dqmh_new_event` and `lvai_dqmh_duplicate_event` list only files in the module folder and the `.lvproj`, and count the rest under `filesChangedOutsideModule`.

### 9i. Every DQMH tool on the pylabview backend - no NI service, measured 2026-10-13

The user asked for a DQMH demo with NO gRPC, and every `lvai_dqmh_*` tool but the reference took a
`backend` from then on. Since 2026-12-21 the pylabview route is the ONLY one: NI's gRPC service was
removed, and where the sections above name NI's converter or `RunVIAsTopLevel`, read this. The same
wrappers are COMPOSED by our composer instead of converted by NI's, and run over LabVIEW's ActiveX
server in its MAIN application instance instead of through `RunVIAsTopLevel`:

- **Nothing is opened first.** The "open the targets through the project" step of section 9 exists
  because NI's converter resolves a `Call` to a project-library member only while it is LOADED. The
  composer resolves by FILE and searches LabVIEW's `project\` folder, so Delacor's scripters are
  found where they are installed, and the refnums of `Module Info` still live as long as the one
  wrapper that calls the parse and the scripter - the shape is the same, only the builder changed.
- **Delacor's own VIs that the tools run DIRECTLY** (`Template Folders--constant.vi`, `Validate
  DQMH Module (Headless).vi`) need their panel listed, which ActiveX cannot do; pylabview's reader
  lists it from the file although DQMH's source is locked. The template tool's metadata constant
  is read the same way.
- **The answers are the same shape**: a composed helper's indicators are turned into the flattened
  XML the gRPC run helper wrote, so every check this document describes - dirty members, the
  catalogue by name, `Scripted?`, the error cluster - reads the same.

Acceptance, raw stdio, `LABVIEW_GRPC_PORT=1` so that a call still reaching NI fails: a Singleton
module without Do Something and one event of each of the four types, validator `PASS`, 112.7 s
end to end (`docs/aixml-backends.md`, "Not covered, and not measured"). The `Save changes before
closing?` watch is the same Win32 watch it was on the grpc route; whether it ANSWERED a dialog over ActiveX
was not recorded in that run.

## 10. DQMH 7.x - a second scripting layout, both supported (measured 2026-10-30)

Everything above was measured on DQMH 5.x. **DQMH 7.x changed the scripting VIs**, and with 7.x
installed every tool here answered `dqmhMissing` ("Script New Event.vi was not found") although
DQMH worked - reported as issue #109, with a draft patch by the reporter that pointed the way.
Measured here on DQMH 7.1.2.1547 (the Event Scripter version Delacor stamps into what it writes)
in LabVIEW 2026 32-bit.

**Both generations are kept, and nothing about the classic route changed.** The classic wrappers
are byte-identical; DQMH 7.x runs their `lvdqmh_<name>_dqmh7.xml` twins. `DqmhLayout` reads the
generation off each installation's FILES - 7.x when `Parse Project for DQMH Modules.vi` sits under
`vi.lib\Delacor\Delacor QMH\Libraries\_Scripting Support\`, classic when it sits under
`project\Delacor\DQMH\_DQMH New Event\` - never off a version string. Every answer names it under
`dqmhGeneration` and the wrapper that ran under `wrapper`. The suffix keeps the `lvdqmh_` prefix,
so the helper filters and the project sweep treat a twin like any other helper.

**The generation is read in ONE installation: the LabVIEW in use** (`LabViewContext.Resolve` - the
settings file's `labviewExe`, the running LabVIEW, the one last seen running, the newest
installed; since 2026-12-07, issue #178). Until then every resolver took the FIRST installation in
`LabViewLocator.Discover()`'s order that held all its targets - the order of the program-files
roots, not of the release - and skipped one lacking a target in silence. Reported on a station
with LabVIEW 2015 x86 (classic DQMH) beside a running LabVIEW 2026 x64 (DQMH Event Scripter
7.2.0.1633): `lvai_dqmh_new_module` chose the 2015 scripter and refused its 7.x inputs as
`badArguments`; a rebuilt palette or example index changed nothing, because the indexes were
never the cause. Another installation is no fallback now: when the LabVIEW in use lacks a target,
the answer is `dqmhMissing`, names the installation searched and its DQMH generation, and lists
any OTHER installation carrying DQMH - start that LabVIEW to work there. The reporter's patch
(fork `matthiasbaudot/labview-mcp`, branch `fix/dqmh-active-labview-root`) fixed
`lvai_dqmh_new_module` alone; this covers every DQMH tool and the server's other installation
lookups (`LabViewRoots`, `AixmlBackend.LabViewInUse`, the placeholder's `user.lib`, a class's
`/<vilib>/` links), held by `InstallationChoiceTests`.

### 10a. What moved, what changed

| Delacor VI | 7.x |
|---|---|
| Parse Project for DQMH Modules, Close Scripting References, Get All Events in Module, Open Main and Tester References, Find Tester on Disk, Find RT Tester on Disk | moved to `dqmh_lib_DQMH Scripting Support.lvlib` (vi.lib), input `error in` instead of `error in (no error)` |
| the unit-test wrapper's own Get All Events in Module | renamed `DQMH New Unit Test.lvlib:Get All Events in Module (Unit Test).vi` |
| Script New Event | ONE `Event Info` cluster in place of single inputs (10b) |
| Script New Module | three more REQUIRED inputs: `Module Description`, `Virtual Folder for Module Tester`, `Virtual Folder for Module Library` |
| Rename Event | `Module Info in`/`out`, and a REQUIRED `Desc` - the event's description |
| Convert Event | `Module Info in`/`out`, REQUIRED `New Event Type` (Request and Wait for Reply, Round Trip) and `Broadcast Event Name` |
| Check for Dependent Broadcast | takes `Selected Event`, answers ARRAYS `Broadcast Names` / `Broadcast Indices` |
| Remove Event, Rename Module, Create RT Tester | input `error in` |
| Remove Do Something, Script Unit Test, Default Module Icon, Get Module Type Info | unchanged |
| the `Event Info` array's `Type` enum | seven items (`Request (Private)`, `Request (Local Instance)` among them) instead of four |

The terminal names were read off the 7.x panes, and every `Call` of every twin was checked against
them by script before anything was generated. `Module Info` itself is unchanged.

The new `DQMH_Scripting API.lvlib` (`Get DQMH Modules`, `Validate Single DQMH Module Library`, ...)
is READ-ONLY - it finds and validates modules and creates nothing - so the creating scripters under
`project\` are still the route.

### 10b. Delacor's own dialogs, read for the defaults

- **Event Info.** `Create New DQMH Event.vi` bundles Event Name, Round Trip Name (Broadcast), Event
  Description, Event Type, Arguments VI, Reply Payload VI, Reply Timeout Value, timeout (ms), Add
  Tester Button, Custom Enqueue VI, Request Scoping, Existing Argument Path and **Request Consuming
  Loop**. The twin bundles ours into a constant holding the dialog's defaults: Module Timeout,
  Public Request, and `Event Handling Loop`. That last value is not cosmetic: `Check EHL Scripting
  Type.vi` compares it with `Scripting Identifiers--global.vi : Event Handling Loop` (value read:
  `Event Handling Loop`), and any other text sends Script Main VI.vi down its helper-loop branch -
  Error 1055, as the reporter of #109 measured with `Message Handling Loop`.
- **Rename's `Desc`.** The dialog pre-fills it with the event VI's description (`Get VI.Description`)
  and lets the user edit it. The twin does the same: empty keeps the description (measured - the
  renamed VI kept `Sets the heater setpoint.`), `lvai_dqmh_rename_event description=` replaces it.
- **New module's three inputs** are optional text fields in the dialog, empty by default. **Empty is
  NOT "target level"**: with all three empty, 7.x listed the library under a `Modules` folder and the
  tester under `Testers` (measured). `lvai_dqmh_new_module` takes `moduleDescription`,
  `libraryVirtualFolder` and `testerVirtualFolder`; on a classic station they are refused by name.
- **Remove.** The dialog removes each dependent broadcast in a loop over `Broadcast Indices`, each
  with the module's ORIGINAL Module Info and no Main VI, then the event with Main VI. The twin is
  wired the same way and reports `dependentBroadcastNames`.

### 10c. Acceptance, every function on one module

On the pylabview backend, each twin composed (`execState 1`), then run against a throw-away
project `C:\Temp\Dqmh7Probe`, `error out` 0 at every step:

| step | result |
|---|---|
| new module `Heater`, Singleton, Do Something kept | 19 s; Main.vi and tester executable |
| Request `Set Setpoint` (Setpoint double, Mode string) | event VI + argument cluster; Main.vi executable; the tester wiring step wired `Mode`, `Setpoint` |
| Broadcast `Temperature Changed` | event VI + argument cluster |
| Request and Wait for Reply `Read Status` (reply Status, Text) | event VI, argument and reply cluster |
| Round Trip `Request Calibration` / `Calibration Done` | request, broadcast, both clusters |
| rename `Set Setpoint` -> `Set Target` | files and `.lvlib` renamed, description kept |
| convert `Set Target` -> Round Trip, broadcast `Target Reached` | reply cluster + broadcast VI - a conversion DQMH 5 did not offer |
| remove `Request Calibration` | dependent `Calibration Done` listed in the dry run; both removed from disk and `.lvlib` |
| unit test for `Read Status` | `Unit Tests\Heater\Test - Heater - Read Status 1.vi`, setup, teardown, listed in the project |
| RT tester | `Test Heater API-RT.vi` |
| remove Do Something | all four example events gone, no Error 1055 (#109 saw one; not reproduced) |
| rename module -> `Oven` | folder, library and both testers renamed in the project |

What stays for a person is Delacor's design, as on 5.x: a Broadcast's loose `#CodeNeeded` call and
a reply frame's `Merge Errors` in Main.vi (sections 9c, 9h), and the clean-up after a removal.
**One thing is NEW in 7.x**: every Broadcast gives the API tester a frame whose `Format Into String`
carries the `#DQMH_CodeNeeded` format string `Response Received - %s` with nothing wired to `%s`, so
the TESTER is not executable after a Broadcast until broadcast data is wired there.

**The event tools fill that frame since 2026-12-16** (`lvai_dqmh_new_event`, `lvai_dqmh_duplicate_event`;
answer field `testerBroadcastFrame`). Until then they named it in `completionNeeded`, and two agent
builds in a row wrote the same throwaway helper for it. `scripts/lvdqmh_fill_tester_broadcast.xml`:

- It finds the frame by its selector (` <Module Broadcast Events.Event>: User Event `), in the active
  project's instance, so several unfinished broadcasts do not get mixed up. The first live run sent the
  selector itself: a value that begins with `<` is taken for XML on its way into a helper, and nothing
  ran. The helper adds the brackets.
- The status text becomes `<Event> - <Argument>: %g` (`%d`, `%s`) with the first numeric or string
  argument wired to `input 1`. A broadcast with none, and a duplicated one, gets the frame's own `Time`:
  `<Event> - received at %d ms`. A `%` in a name is doubled.
- The frame's two `#DQMH_CodeNeeded` notes are deleted: what they ask for is done.
- **Only that frame's wires are tidied** (`CleanUpWire` on the frame's `Wires[]`), the second exception
  to "scripted wires are always followed by a layout". The whole tester was laid out first and came out
  worse than Delacor's template: its free note lay across the Event Structure, and the left tunnels'
  wires ran behind the Event Data Nodes of the frames (a node in the UPPER half of the structure is
  not avoided, `docs/diagram-layout.md` 7k).
- Measured on 7.1.2 on fresh modules: Broadcast with two arguments, Broadcast without any, Round Trip,
  all in one `eventsJson` call - tester execState 1 after each. Driven with `lvai_running_vi`, the
  tester's Status read `Pressure Logged - Minimum: 5.500000`.

**The module's VIs that link the event cluster are saved too, since 2026-12-16** (`typedefCallers`; also
by rename and remove). A new broadcast changes `Broadcast Events--cluster.ctl`; `Start Module.vi`,
`Obtain Broadcast Events for Registration.vi` and `Null Broadcast Events--constant.vi` adapt to it in
memory, and LabVIEW sets no modification bit for that, so the save of the dirty members left them out.
On disk they kept the old cluster, and a listener composed against them was refused: "no registration
carries the user event". Now the files that link a `.ctl` this call changed, and were not written by it,
are saved by path. A listener VI composed right after the event call was executable and read both
broadcasts.

Still for a person: after a REMOVED broadcast the tester keeps the old frame and is not executable, and
no tool deletes the `#DQMH_CodeNeeded` label a loose call leaves in Main.vi after `lvai_delete_node`.

**Measured in the DQMH7 demo build of 2026-10-30** (a Singleton and a Cloneable, every event type, a
helper loop each), two more 7.x placeholders, and a reporting gap they exposed:

- A **private request** leaves a loose call to its VI in Main.vi too, with `#DQMH_CodeNeeded Drop
  this VI wherever you need to fire the "Private.<name>" event` and its arguments unwired (`Module
  ID` as well on a Cloneable). A public request leaves none.
- A **Round Trip**'s request frame carries the reply frame's unwired `Merge Errors`, and on 7.x a
  `Bundle By Name` beside it; its broadcast half gets the tester `Format Into String` frame (filled
  by the tool since 2026-12-16).
- `completionNeeded` named only "Main.vi was already NOT executable" whenever an earlier event had
  broken it, and so never named the private request's loose call or the Round Trip's frame. Each
  event now names its own share and adds the "already broken" note beside it
  (`DqmhHeadless.EventCompletion`); the answer carries `testerExecStateBefore` too.

### 10d. The other issues of the same report (#110 - #112)

- **#110** `lvai_dqmh_place_handler` refused every handler of a frame with no reply: the dry run
  asked the connect helper for the argument terminals with the REPLY node as the second node, and
  that helper answers nothing when either node is invalid. Each node is asked about itself now.
  Generation-independent.
- **#111** A 7.x reply cluster's error member is `error`, not `<Event>_error`; both take the
  handler's `error out`. A handler output literally named `error` still wins.
- **A Cloneable module's reply carries `Module ID`, and Delacor already feeds it** (measured
  2026-10-30, DQMH7 final build): the frame's Bundle By Name takes it from a Property Node reading
  the module's own `Accessors:Module ID`. `lvai_dqmh_place_handler` asked the handler for it all
  the same - the connect helper marks a wired terminal ` <wired>`, and the plan stripped the mark
  before matching - so every Request and Wait for Reply frame of a Cloneable module was refused
  (`namesDoNotMatch`), and the only "fix" was a handler with an input and an output both labelled
  `Module ID`. A field already wired is left alone now and named under `replyFieldsAlreadyFed` -
  and `Module ID` is always taken as Delacor's, because the first live run of the fix read it
  WITHOUT the mark although the export shows the wire; why the helper missed that one wire is
  not established.
- **#112a** `addTesterButton: false` still makes Delacor add a tester case, unwired - documented in
  the parameter and named in `completionNeeded`.
- **#112b** `createdFiles: []` / `ok: false` for events whose files were there: the file comparison
  had no folder when the active-project check named no project path. It falls back to the module
  folder from the dry run. Not reproduced here (the project path was known in every run above), so
  this is a fix by reading, not by a failing measurement.

### 10e. Every menu entry, and what 7.x added (measured 2026-10-30, second pass)

Every entry of Delacor's Tools > DQMH menu now has a tool; three are new and exist for **7.x only**,
because their scripters were read and run on 7.1.2 and never on 5.x. On a classic station they
answer `needsDqmh7` rather than guess (`DqmhLayout.ResolveV7Only`).

| menu entry | tool | 7.x |
|---|---|---|
| Event > Create New DQMH Event | `lvai_dqmh_new_event` | all four types; `requestScoping` (Public / Private / Local Instance) and `consumingLoop` new, 7.x only |
| Event > Convert DQMH Event | `lvai_dqmh_convert_event` | also into a Round Trip (`toEventType`) |
| Event > Duplicate DQMH Event | `lvai_dqmh_duplicate_event` | NEW |
| Event > Remove / Rename DQMH Event | `lvai_dqmh_remove_event`, `_rename_event` | yes |
| Module > Create DQMH Module Template | `lvai_dqmh_create_module_template` | nine-slot metadata, below |
| Module > Add Helper Loop to DQMH Module | `lvai_dqmh_add_helper_loop` | NEW |
| Module > Add New / Rename DQMH Module | `lvai_dqmh_new_module`, `_rename_module` | yes |
| Module > Duplicate DQMH Module | `lvai_dqmh_duplicate_module` | NEW |
| Module > Validate DQMH Module | `lvai_dqmh_validate_module` | yes |
| Real-Time Tools > Create RT Tester (the only entry) | `lvai_dqmh_create_rt_tester` | yes |
| Testing Tools > New DQMH Unit Test | `lvai_dqmh_new_unit_test` | yes |

- **Duplicate Event.** `Duplicate Event.vi` takes Source and Destination Module, an INDEX, the new
  names, `Desc` and `Consuming Event Loop`. The index points into the list as `Correct Round Trip
  Events in List.vi` leaves it - Delacor's ring strings with their type prefix, a Round Trip's two
  halves as one entry (`Round Trip: Set Target.vi`). The wrapper lists that corrected list in a dry
  run and the tool matches the index by name. An empty description copies the source's - cut at
  Delacor's `_____` footer, because `Get VI.Description` returns it and Script New Event.vi appends
  it again: copied whole, the footer came out twice (measured). Measured: a Request and Wait for
  Reply copied with arguments and reply; source and destination may be different modules.
- **Duplicate Module.** `Scripter - Duplicate Module.vi` writes into `<Save Folder>\<New Name>` -
  Save Folder is the PARENT, measured (given `...\Kiln` it wrote `...\Kiln\Kiln`). Every file is
  copied and renamed except the RT tester. **A source whose Main.vi still calls a VI that no longer
  exists** - the leftover of a removed Round Trip, which Delacor leaves for a person - **makes
  LabVIEW open "Find the VI Named ..." file dialogs mid-copy**, three of them in the measured run,
  answered by hand; the copy then completed. The tool's description says to clean such leftovers
  first.
- **Add Helper Loop.** `Script New Helper Loop.vi` takes only Module Info and the name. The dry run
  lists the existing loops through `Get Private Event Consuming Loops.vi` (`Event Handling Loop`
  before, `Event Handling Loop, Acquisition Loop` after - measured), which is also the list a
  private request's consuming loop is chosen from.
- **Request Scoping.** A `Private Request` named `Set Rate`, consumed by `Acquisition Loop`, was
  scripted into the library's `Private Requests` folder (measured). Public stays the default.
- **Template.** 7.x's `Create Template Core.vi` fills NINE `%s` slots: the six of 5.x plus
  `DefaultTesterVirtualFolder`, `DefaultModuleVirtualFolder`, `DefaultRelativeSavePath`. Empty
  means `Testers`, `Modules`, `Libraries`; a save path that is empty or not relative means
  `Libraries`; a relative one is written with `/` - read off its diagram. The tool refused 7.x with
  `metadataTemplateChanged` until then, which is what it is for. Measured: the template appeared in
  Delacor's catalogue as module type 3; the probe template was removed again afterwards.
- **Validate.** 7.x names `Main VI broken` and `Tester VI broken` (measured on a broken module),
  where 5.x answered PASS.

**End to end through the tools themselves** (not only the wrappers), on the server built from this
change: `lvai_dqmh_new_module` (Pump, 52 files, both VIs executable, 28 s), `lvai_dqmh_new_event`
(a Request with two arguments - `newModuleFiles: 2` of 2, the #112b count right, tester wired,
everything executable), `lvai_dqmh_rename_event`, `lvai_dqmh_validate_module` and
`lvai_dqmh_create_module_template`. **Not yet through the tools**: the three new tools and the new
parameters, because a client fetches the tool list once at session start - their wrappers were run
directly, as listed above. `lvai_dqmh_place_handler` against a 7.x frame is not measured.
