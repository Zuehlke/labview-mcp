# Looking at a running LabVIEW: `lvai_labview_state` and `lvai_vis_in_memory`

Two read-only tools, ported 2026-10-17 from a colleague's fork, where they are the eyes of a
restart route (`lvai_restart_labview`, `lvai_answer_dialog`). The fork's restart and dialog
answering are **not** ported. Since 2026-12-11 `lvai_ensure_labview restart` restarts LabVIEW on
these readings, with one writing call in the machine interface: WM_CLOSE to LabVIEW's frame (§5).
Nothing here kills a process or posts a key or a click.

## 1. `lvai_labview_state` - from outside, no LabVIEW call

Reads Windows, not LabVIEW, so it answers while LabVIEW is blocked. Processes (LabVIEW, and NI's
AI addon's `NI.NigelLocalService` and `LVNigelChat` where installed), the LVAutoSave
folder, one CPU sample, and every top-level window of LabVIEW sorted into kinds:

| kind | what it is |
|---|---|
| `unsaved` | a title with `*`; our own scratch VIs are marked `labviewMcpScratch` |
| `possible-dialog` | a VISIBLE titled window that is no VI, project or frame window - or an untitled one the frame owns, or one beside a disabled frame or Project Explorer |
| `hidden-unrecognised` | a HIDDEN titled window nothing measured explains - LabVIEW dialogs have reported themselves invisible while on screen (`scratch-vis-in-memory.md` §2a) |
| `vi`, `project`, `labview-frame`, `getting-started`, `service`, `loading`, `hidden-system`, `untitled` | the rest |

A possible dialog comes with a `screenshot` (PrintWindow, nothing fronted) because LabVIEW draws
its dialogs itself and Windows exposes neither their text nor their buttons. The classifier is
the fork's, with its tests; its window classes and titles come from the fork's measured listings.

**`startedByThisServer`** is true only for a LabVIEW `lvai_ensure_labview` started in this server
process, matched by pid AND start time (a pid is reused). The record is in memory, so a server
restart forgets it.

**Measured here, 2026-10-17** (LabVIEW 2026 Q3, up 6.5 h): one LabVIEW, 33 windows - 21 hidden
system, 8 `unsaved` (four `LVMCP Validate…` VIs, panel and diagram each, all hidden and all marked
`labviewMcpScratch`), one hidden `VI Hierarchy` window as `hidden-unrecognised`, the service's
`RunService.vi`, the frame. No possible dialog. LVAutoSave empty.

## 2. `lvai_vis_in_memory` - the unsaved bits, per application instance

LabVIEW keeps one APPLICATION INSTANCE per context, and a VI lives in exactly one: a VI opened
loose in the main instance, a project's VIs in that project's instance, and NI's add-on in its
own. A helper lists `Application:All VIs In Memory` of ONE instance and reads each VI's
`Modifications:Front Panel Mods Bitset` / `Block Diagram Mods Bitset` and `VI Path`. So the first
question is which instance - the fork's tool read only the one its helper ran in, which on grpc
(removed 2026-12-21) was NI's add-on: 419 service VIs and nothing of the user's. **`context` chooses it** (the user's
requirement of 2026-10-17):

| context | instance | how it is reached |
|---|---|---|
| `main` | LabVIEW's main instance - VIs opened loose | the composed helper, over ActiveX |
| `project` | the ACTIVE project's - its VIs | the same helper (`Project:Active Project` -> `Application`), composed, over ActiveX |
| `addon` | NI's AI add-on's own | refused (`contextNotReachable`): ActiveX reaches the main instance only. Through NI's service, removed 2026-12-21, the helper ran there |
| `all` (default) | main + the active project, if any | |

`projectPath` pins the project: another active project answers `otherProjectActive`, none
`noActiveProject`, and nothing is opened or activated - the tool is read-only.

Each VI is sorted by origin: `service` (`LV AI …lvlibp`), `labview` (`GSW.lvlibp`), `helper` (our
helpers and scratch VIs, by name or by a path in our caches or `user.lib\LV_MCP`),
`installation` (a path under the running LabVIEW's folder) and `other` - the user's code. The
path is what makes `other` usable: in a project instance the user's VIs are a handful among
hundreds of Caraya, OpenG and vi.lib VIs.

**Measured here, 2026-10-17, the same calls on both backends of the time** (the addon column
through NI's service, removed 2026-12-21):

| state | main | project | addon (grpc) |
|---|---|---|---|
| no project open | 5: four `LVMCP Validate…` scratch VIs, all MODIFIED, plus the helper itself | `noActiveProject` | 419 (404 service, 15 start window) |
| `IconDemo.lvproj` open, one VI opened through it | the same 5 | **876: 747 installation, 7 user VIs** (the six `TemperatureSensor` accessors and the opened `Celsius To Fahrenheit.vi`, with paths), **122 unreadable** | 404 |

pylabview and grpc answered identical lists in every instance.

**The 122 unreadable lines** all answered `1035` to `Open VI Reference` by name: class private
data controls, typedef `.ctl`s and polymorphic VIs of Caraya, OpenG and vi.lib. They carry no path,
so they cannot be sorted by it and land in `other`; the answer lists the readable user code FIRST
for that reason. NI's own packed-library lines answer 1035 too and do not count against
`onlyServiceAndHelpers`; everything else unreadable does.

**Corrected 2026-12-10 (issue 194): the 1035 never came from `Open VI Reference`.** In a project
with one typedef `Mode.ctl` used by one VI, the helper answered `Mode.ctl` as unreadable with 1035,
as the issue reported for a DQMH project (73 typedef lines, `onlyServiceAndHelpers` false for
ever, `modified` blind to them). Each step on its own error chain showed the open by NAME and by
PATH both answer 0, and so do `Front Panel Mods Bitset`, `VI Path` and `Control VI Type`; only
`Block Diagram Mods Bitset` answers 1035 ("Operation is invalid for this type of VI") - a control
VI has no diagram. The helpers read all three properties in ONE node, so that one error cost the
line its panel bits and its path. Both helpers now read the diagram bits in a node of their own
whose error is dropped (bd is 0 for a `.ctl`, a polymorphic VI likewise), and the line's code is
the open's and the panel read's: `Mode.ctl` came back `0 0 0 <path>`. The text above said the
lines failed to OPEN by name; that was wrong.

What was NOT shown: that a typedef's `Front Panel Mods Bitset` turns nonzero on an unsaved edit.
Edits made through VI Server - a control's Position and Description, the VI Description, Make
Current Values Default - left the bits at 0 on the typedef AND on an ordinary VI, so a scripted
edit is no test of them; an edit by hand in the IDE is.

## 3. A defect the port found in its own helper: the close race

The first project-instance run answered `1025` for EVERY VI. The helper closed the project's
application reference with an error chain that did not pass through the loop, so LabVIEW ran the
`Close Reference` in parallel with it. The reference now runs THROUGH the loop on a shift
register and its close takes it from the right terminal - 0 errors on the readable lines
afterwards. The same shape as `lvai_save_modified_vis.xml`'s fix of 2026-10-17
(`lvclass-creation.md` §10e); a unit test pins it.

## 4. The hand-edit acceptance, 2026-10-17

The user made two unsaved edits by hand, with `IconDemo.lvproj` active: moved a control on the
panel of `Celsius To Fahrenheit.vi` (opened through the project), and made a new VI with
File > New VI and dropped a control on it. Both backends then answered the same:

| VI | context it was reported in | front panel bits | diagram bits | path |
|---|---|---|---|---|
| `TemperatureUtils.lvlib:Celsius To Fahrenheit.vi` | `project` | `2147487744` | `0` | the file |
| `Untitled 195` | `project` | `2147483649` | `0` | none (`<Not A Path>`, an unsaved VI) |
| `LVMCP Validate.vi` … `Validate4vi` | `main` | `2751463428` | `3355443488` | none |

**The new VI was in the PROJECT instance, not the main one**, and that is right: it was made from
the project's context - `lvai_labview_state` lists its window as `Untitled 195 Front Panel on
IconDemo.lvproj/My Computer *`. A VI is in the instance it was created or opened in, which is the
whole reason the context has to be chosen. Nothing was reported in an instance it is not in. The
`main` read of a user's own edit is covered by the scratch VIs' bits rather than by a hand edit.

`lvai_labview_state` showed the same four unsaved windows from outside, plus the Project
Explorer's `*` - a project change, which no VI bit carries.

## 5. The restart: `lvai_ensure_labview restart` (2026-12-11)

WHY. CLAUDE.md asks for a restart between two builds of one application, and nothing could do it.
The second ATM P/C OO build ran beside the first build's open project and its library add answered
56003 (`docs/cold-build-atm-pc-oo-2.md` §3.1).

**Measured, LabVIEW 2026 Q3 32-bit, the only LabVIEW on this station:**
- `Application.Quit` over ActiveX (late-bound, `CallByName`) was IGNORED twice: once with an
  unsaved project open, once on a clean LabVIEW. No dialog appeared; the process stayed.
- WM_CLOSE posted to the `LVFrame` window (owner none) ended a clean LabVIEW in 8.2 s: no crash
  dump, LVAutoSave empty. With run 2's project open (not modified) it ended in 3.6 s, and the
  restart, start included, took 30.6 s.
- A SHOWN `Context Help` window was classified `possible-dialog` and refused the restart as
  `dialogOpen`. It is a tool window now (`tool-window`, `LabViewState.ToolWindowTitles`), also in
  `lvai_labview_state`.

**What it does** (`Infra/LabViewRestart.cs`):
- `restart: "ifNeeded"` quits only when LabVIEW holds something of an earlier build: a project or VI
  window open, or a VI of the `other` origin in memory (`lvai_vis_in_memory`). Otherwise
  `restart.restarted: false` with the reason, and nothing happens.
- `restart: "always"` quits regardless.
- Refused with nothing closed: unsaved changes (a `*` window that is no scratch VI, a modified VI
  in memory that is no helper), a possible dialog, or more than one LabVIEW.
- The quit waits up to 30 s for the process to end. One still running is reported as
  `quitDidNotFinish` with the dialogs it shows; nothing is killed.
- The SAME LabVIEW starts again: `LabViewContext.Resolve()` records the running exe and its `-pref`
  as "last seen" just before the quit, and the start takes it unless the settings file names one
  (`labviewQuit` in the answer; measured: `chosen: remembered`).

- **LabVIEW 2020 keeps an `LV Debug Deployment` window** (class `LVFrame`, visible flag set, 0 x 0, no
  owner, itself the owner of the start window), which was taken for a dialog and refused every restart
  (issue #292, reported on 2020 SP1). Since 2026-12-24 an unexplained window with NO AREA is
  `hidden-system`: nobody can see or answer it. A minimised window has an area. The quit goes to the
  `LVFrame` titled `LabVIEW` where there are several. Tested on that window list, not on LabVIEW 2020.

**Not measured:** a 64-bit LabVIEW (none installed here). The quit reads the process by name and
the frame by window class, neither of which depends on bitness, but that a 64-bit LabVIEW's frame
is also `LVFrame` is assumed, not measured.

## 6. LabVIEW serves the copy it loaded before: same size, nearly the same time (2026-12-15)

`lvai_set_constant` set a constant to 2, then 3, then 5, each `ok: true` and each in the file; the run
after every one returned 1. A generated VI was measured and drawn as it was before its layout. In both
the VI was NOT in memory (`lvai_vis_in_memory` listed none). Measured on LabVIEW 2026 with two versions
of one VI, both 12410 bytes: the first rendered, the second written over it, rendered again, twice with
different base times and with the same result:

| write time against the version loaded | LabVIEW loads |
|---|---|
| 0, +1, +3, +6, +10, +14, -3 s | the OLD version |
| +17, +20, +30, +60, -20, -3600 s | the new one |

A version of another size was loaded at every distance, 0 s included. So the rule as measured: same
size and within about 15 s is the same file. The exact limit, between 14 and 17 s, was not narrowed.

`StaleLoads` notes each state LabVIEW may have loaded through this server - files a call names, VIs
opened over ActiveX, paths handed to a helper VI, the version a write replaces - and gives a rewritten file of a
noted size a WRITE TIME 21 s past the noted one, on the part file BEFORE it is renamed into place
(`StaleLoads.SettlePart`, called by `ViSwap.Into`). A file in place keeps its time. Until 2026-12-30 this text said
the time was moved at the end of the call and again before LabVIEW opened anything; that moved it under
VIs LabVIEW had loaded by then (section 9). The content is not touched. A burst of edits therefore dates a file some minutes ahead.
With it: 1, 2, 3, 5, the same through a caller whose subVI was edited, and the layout at its planned
size. Not covered: a file edited outside this server, by a script or another server process.

**A caller is kept the same way when only its callee's OWNER changed** (2026-12-24): a method's access scope
is in the `.lvclass`, and a caller checked under the old scope kept its state until the CALLER's write
time moved (`StaleLoads.Refresh`, `docs/lvclass-creation.md` §10l).

## 7. A LabVIEW just started is slow for minutes: it loads its palettes (2026-12-21)

**Symptom.** Run 25 of the ATM build lost about 73 s: six `lvai_generate_vis` calls that take 8 - 18 s came
back together after 77 - 118 s (`docs/cold-build-atm-pc-oo-25.md` §3). No dialog was up, LabVIEW's log was silent.

**Measured** by replaying the class creation, the stubs and those six calls, with run 25's offsets, in
scratch folders:

| replay | LabVIEW | the six calls |
|---|---|---|
| 1 | up 16 min | 6 - 26 s |
| 2 | just restarted | 165 - 209 s |
| 3 | just restarted | 12 - 63 s |
| 4 (one VI per call, in series) | just restarted | 3 - 29 s per VI |
| 5 | replay 4's process, up 7.5 min, palettes loaded | **7 - 14 s** |

(One call of replay 3 was refused as `staleInMemory`; some session VIs failed in every replay, because their
source AIXML was no longer complete. Both leave the comparison of the other calls as it is.)

- **LabVIEW walks the whole palette after its start**: a `.mnu`, then the VIs in it, one after the other,
  across `menus`, `vi.lib`, `user.lib` and `LVAddons`. The files' last access times show it: in replay 4 it
  began with the process (23:13:52), went on after the replay's server had ended, and stopped after about
  350 s. LabVIEW answers over ActiveX - `lvai_ensure_labview` says `ready` - long before that.
- **Microsoft Defender sets the pace.** The first open of a `vi.lib` file it does not know took 10.4 ms, the
  second 0.03 ms (1 000 files); 9.2 s of those 10.4 s were CPU time of `MsMpEng.exe`. A `.vi` just written or
  changed costs the same 10 ms once. The walk moved at about 12 ms a file.
- Meanwhile LabVIEW used 0.1 - 0.3 of a core, and every ActiveX call waited. Our server runs one ActiveX
  operation at a time, so all parallel agents stand still together.

**What follows.** Leave LabVIEW running between builds: `restart: "ifNeeded"`, never `"always"` without a
reason. For a timing comparison, use a LabVIEW that has been up for six minutes, or note its age.

**Not measured:** LabVIEW's own option for when palettes are loaded (Tools > Options); a Defender exclusion
for the LabVIEW folders, which is for the station's administrator to decide; why replay 3 was three times
faster than replay 2, and why run 24 met no stall although its LabVIEW was 3 to 5 minutes old.

## 8. Two copies of the server composed each other's helpers again (2026-12-22)

**Symptom (the user's picture).** LabVIEW stood with "The VI lvai_vis_modified_project.vi has changed on disk since last
saved or loaded by LabVIEW", Revert / Cancel, and a load window behind it.

Two builds of the server ran in turn on one station. The helpers under `%TEMP%\LabVIEWMCP\helpers-pylabview\` are
shared, and the `.parts` stamp beside each held the FOLDER of the parts and the time of the property table. So each build
found the other's helpers stale and composed them again, under a LabVIEW that had them loaded. The plugin beside a
development build does the same.

The first repair, a stamp by content, raised the same dialog once more: the new stamp fitted no helper on the station, so all
were composed again IN PLACE. That is what every update of the server under a running LabVIEW does. So:

- **A helper is not written over.** `ComposedHelpers.Folder` is one folder per LabVIEW AND per version of the helpers (a
  hash of the helper AIXML and the parts, line ends aside). Another version is composed beside the old one.
- Two copies of one build share a folder and write nothing twice; the AIXML's time no longer counts, its content does.

Tests: `CacheStampTests`. Left: a DQMH wrapper is still composed again in place when Delacor's VIs change, and so is a
helper whose AIXML is edited while the server runs. Old folders are not swept. Servers from before this change still
write into the old folder, and among themselves they still disagree.

## 9. A VI loaded between the memory check and the write (2026-12-26)

**Symptom (the user's picture).** During an ATM build LabVIEW stood with "The VI Update Panel.vi has changed on disk
since last saved or loaded by LabVIEW", Revert / Cancel, and every call waited. One agent regenerated the subVI while
another drove the main VI that calls it. No `staleInMemory` had been answered.

**Cause.** `lvai_generate_vi(s)` read LabVIEW's memory ONCE, before composing. Composing takes 1.5 to 4 s, and a call
beside it could load the VI in them. The file was then replaced under the loaded copy, and the next LabVIEW step (the
panel clean-up of a VI LabVIEW holds) raised the dialog; its helper ended with error 1013. The file routes had the same gap
between their check and their write.

**Reproduced** on a copy of the project, one subVI and no callers in the batch, the main VI started a given time after
the generate call:

| main VI started | server before | server now |
|---|---|---|
| while it was composed, stopped after 4 s | dialog, error 1013 | waits, writes after the stop, laid out, no dialog |
| while it was composed, running for 17 s | - | refused after the wait, file byte-identical, no dialog |
| before the check | `staleInMemory` | `staleInMemory` |

**Repair: the check and the write are one step.** The VI is composed beside its place (`aixml2vi.py --write-to`).
`StaleInMemoryGuard.WriteUnlessHeldAsync` then reads the memory again and renames the file into place inside
`LabViewCom.AloneAsync`, where no other call of the server reaches LabVIEW. It reads again only when LabVIEW did
something for us since the first reading (`LabViewCom.Activity`), so an undisturbed generate pays nothing.

- A VI that is held then is waited for up to 10 s (`ReleaseWait`): a call reading a caller's state holds it for a moment.
  Held longer, the answer is `staleInMemory` with nothing written.
- The panel, the layout and the in-place edit routes ask in the same way at their write and answer `viInMemory`; panel and
  layout inside a generate go on over LabVIEW's route, as for a VI that was held from the start.

**What did not raise the dialog:** moving only the file's time under the held VI (what `StaleLoads` of section 6 did then;
it does raise error 1013, see below), and replacing the file and then running the panel helper by hand. So the exact condition LabVIEW asks under is not known, only
that the race above meets it.

**After Revert the VI stayed in memory** with its panel closed and its caller stopped, so later generates of it were
refused. What still held it was not found; the test suite ran in the same LabVIEW next, and after it the VI was gone.

**Not covered:** a VI the USER opens by hand, a running application that loads one itself, or another server process, in
the seconds between the two; the edits of `.lvclass` and `.lvlib` files, which have checks of their own (`OwnerMemoryGuard`); the
server's own tools that regenerate a VI inside their own close and reopen.

**It came once more (2026-12-30, ATM run 8), with this repair in place** (`docs/cold-build-atm-pc-cold-8.md` section 3).
The check covered the write, but not a second change to the file after it: `StaleLoads` moved the WRITE TIME of rewritten files at the
end of every tool call, of ANY call, and never asked whether LabVIEW held the file by then. `Parse Amount.vi` carried the time
16:43:18.53, exactly 21 s after the composer's 16:42:57.53, and its folder had not changed since 16:43:05: a moved time, no write.

Measured on a copy of that project with the main VI running and holding `Parse Amount.vi`:

| changed under the held VI | panel helper, `lvai_layout_diagram route: "labview"` |
|---|---|
| nothing | reads it |
| only the file's time, + 21 s | error 1013, "The front panel ... could not be loaded" |
| the content | error 1013, the same |

The time is now final before the file is in place (section 6), so it is one step with the write and with the check. Generating
the VI against the running main VI, started 1.3 to 2.2 s after the generate call:

| server | times moved on a file in place | dialog |
|---|---|---|
| before | 1 and 6 in two runs | none |
| now | 0 in four runs (written in three, refused as `staleInMemory` in one) | none |

**Not shown:** the DIALOG itself was not reproduced by either server; what was reproduced is the moved time and the error 1013
it causes. Setting one constant to 2, 3 and 5 with a run after each still answers 2, 3 and 5. A write still goes through when the
memory cannot be read or LabVIEW is not free in time, and the answer does not name it.

Tests: `StaleInMemoryGuardTests` ("loaded between the check and the write"), `LabViewComTests`, `StaleLoadsTests`.

## 10. Not measured yet

- `possible-dialog` and its screenshot on this station: no dialog was up.
- Which instance a VI opened with `lvai_open_file` WITHOUT a project lands in.
