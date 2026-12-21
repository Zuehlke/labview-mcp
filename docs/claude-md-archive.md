# CLAUDE.md before the 2026-11-01 rewrite

The full `CLAUDE.md` as it stood on 2026-11-01, kept verbatim. The file was then cut to its rules
(about 75 k tokens were part of every request of every agent, `docs/ideen-schneller-und-weniger-tokens.md`).
Every rule is still in `CLAUDE.md`; this archive keeps the measurements, the history and the
wrong turns behind them. Read it when a rule's REASON matters.

---

# Working in this repository

Rules that came out of building this server, written down so they survive a new machine and a
fresh session. They are not style preferences — each one is here because ignoring it cost real
work.

## Agents first

**LabVIEW work is DELEGATED to the matching `labview-*` agent, not done in the main session.**
The user's standing rule of 2026-09-27. Work directly only when the user asks for it in that
session.

| Request | Agent |
|---|---|
| a new VI | `labview-vi-generator` |
| implement a SUPPLIED VI whose front panel must be kept (exam template) | `labview-vi-generator` - pass the supplied VI; it grafts (Phase 6g) |
| change an existing VI | `labview-vi-editor` |
| a class, class hierarchy or interface | `labview-class-generator` |
| a library (`.lvlib`), its members, description and icon | `labview-class-generator` |
| unit tests (default framework) | `labview-caraya-unit-test` |
| LUnit / VI Tester tests, only when named | `labview-lunit-unit-test` / `labview-vitester-unit-test` |
| documentation | `labview-doc-generator` |
| a DQMH module or event | `labview-dqmh-module` |

The reason is what the agent definitions carry: a session working directly never reads them, and
a rule that lives only there is invisible to it — twelve German comments and sixteen German
descriptions shipped exactly that way (see "Everything you write INTO a VI is English"). Relay an
agent's `NEEDS CLARIFICATION` block to the user verbatim and continue THAT agent via
`SendMessage`; never answer it on the user's behalf. Parallel agents share one LabVIEW, so the
project-open/close and swap rules under "ONE AGENT, ONE OUTPUT DIRECTORY" apply to every
multi-agent task.

**A MULTI-VI APPLICATION STARTS WITH A BUILD CONTRACT, written by the orchestrator BEFORE the first
agent** - the user's decision of 2026-11-01, after the ATM DQMH cold build. `build-contract.json` in
the build folder names every VI with its path, owner, builder, connector pane and callees;
`lvai_check_build_contract mode=plan` checks it without LabVIEW and answers the build WAVES. Every
builder gets the contract path and implements against it, the main-VI agent authors its scaffold
in parallel with wave 0, and `mode=verify` gates each wave before the next is built. In the ATM
build the interfaces were settled by each agent for itself: sixteen `lvai_vi_terminals` calls, a
bare `Deposit.vi` call that linked to the DQMH module's request VI (Error 403681, found by the
test run), and a 19-minute main VI on the critical path. `docs/build-contract.md`.

## Generating LabVIEW code

**First decide what kind of thing you are looking for.** This routing question comes before any
lookup, and getting it wrong sends you to the wrong index and makes you conclude "there is no
function for this":

| What you want | Construct | Where to look |
|---|---|---|
| a **whole working diagram** — a state machine, a producer/consumer, "how do I stream to TDMS" | a shipping example to read and adapt | `lvai_example_index` |
| a computation on **data** — read a file, sort, parse, compare | primitive `Node`, or a subVI `Call` | `lvai_palette_index`; terminal names from an export |
| a **property or action of a LabVIEW object** — a VI, control, panel, project, the application | `Property Node` / `Invoke Node` | `lvai_vi_server_reference` |
| a **whole application skeleton** — producer/consumer, a dialog, a subVI stub | an NI `.vit` template, copied to a `.vi` | `templates\Frameworks\DesignPatterns\`; `docs/labview-vit-templates.md` |
| a **VI's icon** | neither — AIXML cannot carry one | `lvai_set_vi_icon`, which drives VI Server for you |

The second row is the one that gets forgotten. "Get this VI's icon", "list a project's items",
"is this VI broken", "read a control by name", "what does this VI call" are none of them functions
and will never appear in a palette — they are properties and methods, and the catalogue is the only
index for them.

**Check whether NI already built it, before designing anything.** `lvai_example_index` lists the
shipping examples of this installation with NI's own description and keywords, and needs no
running LabVIEW. It answers a different question from the palette index — that one says *which VI
may I call*, this one says *is this whole diagram already written*. Feed a hit's path to
`lvai_convert_vi_to_aixml` and read how NI wired it.

Two numbers worth knowing before you call it. **609 of the 951 examples are listed by default**:
the rest need LabVIEW FPGA, LabVIEW Real-Time or a licensed toolkit, and a hit you cannot open is
worse than no hit. The count held back is always reported; `includeSpecialised` shows them.
And the index is **cached on disk and warmed at start-up**, so calls cost about 176 ms — but the
first ever build on a machine reads 2510 files and takes **about 50 seconds**. This file used to
claim 400 ms flatly; that was the warm figure, and before the cache existed every server restart
brought the full minute back.

The cache never expires on its own. After installing or upgrading LabVIEW or an add-on, rebuild it
once — `refresh=true`, or `LabVIEWMCP --examples --refresh` — because nothing else will notice.
Every answer carries the cache's build date, so a stale index is visible rather than mysterious.

Do this first for anything pattern-shaped: state machines, producer/consumer, queued message
handlers, continuous acquisition, file streaming. `State Machine Fundamentals.vi` is thirty seconds
of reading and it is the canonical shape.

**Reading an example is cheap the second time; reading your own VI never is.** An export costs a
median of 331 ms, a p99 of 24 s and a worst case of 93 s, measured over 1677 VIs — and the time
goes on LabVIEW loading the VI, not on writing XML, so a big export is not a slow one (size and
duration correlate at r = 0.002). `lvai_convert_vi_to_aixml` caches exports of **installation**
VIs on disk under **`%USERPROFILE%\.labviewmcp\cache\aixml`** — the examples tree, `vi.lib`,
`user.lib` and every LVAddon. Your own code is deliberately never cached: an export depends on the
VI's subVIs too, and those change behind a caller whose own timestamp never moves. Every answer
says which happened in `fromCache` and `cacheNote`; `refresh` re-exports. §10 of
`lvai_aixml_reference` has the rest. **The pylabview reader's exports are cached there too since
2026-10-15, in the same folder under their OWN key** (backend plus a hash over the reader's code
and, since 2026-10-16, the bundled pylabview): a grpc call is never served a reader entry - the
reader matches NI's export in every fact for only 392 of 747 VIs - while a pylabview read takes
NI's cached export first, then its own.
`docs/aixml-backends.md`, "The reader's exports in the cache".

**The cache is NOT under `%LOCALAPPDATA%`** — this line said so until 2026-08-13 and it sent that
session to an empty folder, from which it concluded "no AIXML cache on this machine" and stopped
using it while 2 382 exports sat in the real location. It moved because a server launched by the
Claude desktop app inherits that app's filesystem redirection, which turns anything under
`%LOCALAPPDATA%` into the package's private store; `%USERPROFILE%` is not redirected, so every host
now sees one cache. `LABVIEWMCP_CACHE_DIR` relocates it, and `CacheDirectory.Root` is the authority —
ask the code, not a document, if the two ever disagree again. The practical consequence for a session: browsing several
examples to find the right shape is not expensive, so browse.

**Triaging several candidates is one call, not one per candidate.** `lvai_convert_vis_to_aixml`
takes a list of VIs, one path per line, and writes them into one directory: cached exports come
back concurrently, uncached ones go through LabVIEW one at a time. That split is not a compromise,
it is the measurement — **six generate calls issued together took 559 ms against 543 ms one after
another**, so LabVIEW serialises the work and fanning out `lvai_*` calls for throughput gains
nothing while risking one slow VI blocking the rest. Anything that never reaches LabVIEW does
parallelise: file reading is about 21x concurrent on a cold tree, which is why both indexes and
the batch export are built that way.

**A hit may be a `.lvproj`, not a VI** — 29 of them, whole example applications such as
`Active Noise Control (cRIO).lvproj`. For those the follow-up is `lvai_describe_project`;
`lvai_convert_vi_to_aixml` is the wrong call and no `.lvproj` carries in-VI metadata, so they reach
the index only through the external registration path.

One limit remains, and the tool reports it rather than leaving it to be discovered: a VI absent
from the index may still have a description, because `lvai_filter_example_search_candidates` reads
any VI's description property, including `vi.lib`. Formats and measurements in
`docs/example-corpus.md`.

**Reuse a palette VI before you rebuild anything.** Query `lvai_palette_index` for the operation
*before* designing a diagram; it is the searchable catalogue of what this station has. **A hit in
that index is the design — use it.** The palette path printed beside each hit
(`Categories\OpenG\functions_oglib_string.mnu`) is the proof that this station has that VI.
Rebuilding logic from primitives is the fallback, used only when the index has no hit *and* the
target genuinely fails to resolve — and say which of the two it was.

The mistake this prevents: an empty-string filter was hand-built from a For loop, a Case
structure, a shift register and `Build Array` — seven elements — because a `Call` to a
library-owned VI was believed to be rejected. It is not.
`openg_array.lvlib:Filter 1D Array__ogtk.vi` validated, generated, ran, and produced
byte-identical output in three nodes.

**A MISS IN THE INDEX IS NOT PROOF THAT A CALL IS ILLEGAL.** This clause used to end "the boundary
is palette reachability, not library membership", and that is the *second* wrong answer this rule
has had. Measured 2026-08-27 over eight probes: generation resolves a target **by name against what
the installation can find**, and the palette has nothing to do with it. A library member resolves
by its qualifier with no palette entry (`Caraya.lvlib\3AVI Name.vi`); a loose VI in a plain folder
under `vi.lib` or `user.lib` resolves by its bare name with no palette entry and no library. What
does *not* resolve: a library member by its bare name, a path in any spelling, and project-local
code, loose or in a project library — **unless that code is LOADED, and then only for conversion.**

**A VI INSIDE AN `.llb` IS NOT A REASON TO GIVE UP ON A CALL - so search for the NI VI and TRY the
call before ruling it out.** This paragraph said "a VI inside an `.llb` does not resolve by bare
name" until 2026-10-15, and two agents duly refused `Simple Error Handler.vi` on that ground. The
row behind it was a library member: `Inverse Error Function_Estimation.vi` belongs to
`NI_AAL_MathFunc.lvlib`, so it was refused for its LIBRARY, not its `.llb`. Re-measured on both
backends - `docs/aixml-reference.md` §9, "`.llb` targets on the two backends":

- **gRPC: the `.llb` does not matter at all.** Bare name for a plain VI, `lvlib:` qualifier for a
  library member - in an `.llb` FOLDER and in an `.llb` FILE alike: `Simple Error Handler.vi`,
  `XML Build Entity__JKI EasyXML.vi`, `DAQmx Clear Task.vi`,
  `VI Tester API.lvlib\3ARun Tests (Path).vi` all resolved. An `.llb` is never a qualifier.
- **pylabview: the same, since the same day.** Most `.llb`s in LabVIEW 2026 are folders (344 of
  366 in the installation tree), and there the composer resolves a VI like any other file - a
  library member even by its bare name. The rest are CONTAINER FILES, every DAQmx `.llb` among
  them, and the composer could not see into one until `resolve.py` learned to: on a miss it
  extracts the container through pylabview (0.3 s for DAQmx `task.llb`, cached under
  `%USERPROFILE%\.labviewmcp\cache\llb`) and links the member with the path running THROUGH the
  `.llb`, exactly as LabVIEW writes it (`<vilib>\DAQmx\configure\task.llb\DAQmx Clear Task.vi`,
  read off NI's own DAQmx example). Every probe above then gave the gRPC answer over ActiveX -
  `execState 1`, or only the unwired required input named. The first miss in a process costs a
  few seconds (the containers whose bytes carry the name are extracted); later ones come from
  the cache.
- **And the TERMINAL NAMES of such a VI are readable since the same day.** `lvai_vi_terminals` and
  `lvai_convert_vi_to_aixml` take the path through the `.llb` FILE as LabVIEW writes it, on both
  backends. Their `FileNotFoundException` was our own `File.Exists` check: NI's converter accepts
  the path unchanged (measured, `errorCode 0`), and the pylabview reader extracts the member
  through `resolve.py`. An NI example is no longer the only source of a DAQmx VI's terminal names.
  `docs/aixml-backends.md`, "Reading a VI inside an `.llb` FILE".

**PROJECT-LOCAL CODE RESOLVES BY BARE NAME ONCE IT IS OPEN IN LabVIEW — measured 2026-09-25 on
NI's hint, and the sentence above said "does not resolve" flatly until then.** Opened through its
project or opened loose with no project, a subject outside every installation tree was accepted
by `ConvertAIXMLToVI` (`errorCode 0`), the caller ran with the right answer, and it was still
`execState 1` from disk in a FRESH LabVIEW — so the link is written into the file. Not loaded, or
merely a member of an active project, it is `Error 53` as before, three times over. **The reason
nobody saw it: `ValidateAIXML` refuses the same document in every arm** - for loose VIs and class
members; loaded `.lvlib` members under `project\Delacor\` validated clean in two runs on
2026-10-06 and were REFUSED in three more the same day, so validation is no verdict there either -
`docs/aixml-call-loaded-vi.md` §9. Two traps come with it:
a FAILED convert burns the caller's `_name` (`1051` on the next convert, the same as a failed
validate), and a convert that fails at `Save:Instrument` with a project active leaves a path-less
VI there that makes the project unclosable (`1019`) until it is saved to a path.

**AND A SAME-NAMED VI FROM AN EARLIER BUILD, STILL IN MEMORY, CAPTURES THE CALL IN SILENCE -
measured 2026-09-25.** On an instance that had run the previous ATM build, a bare-name `Call` to
`Read Accounts File.vi` with NOTHING opened validated `errorCode 0`, converted, ran, and linked to the
PREVIOUS build's file; the tell was `Error 1051` at `Save:Instrument` on a path that had never
existed. A LabVIEW restart released it. So restart LabVIEW between two builds of the same
application, and `grep -a` a generated caller's link paths. `docs/aixml-call-loaded-vi.md` §3.

**AND EVERY VALIDATION LEAVES A SCRATCH VI IN MEMORY THAT NOTHING CAN CLOSE - so there is ONE
validation name now, not one per call.** The user's exit dialog of 2026-09-26 listed 54 unsaved
`LVMCP Validate <hash>.vi`. By name they are in NONE of the instances VI Server reaches (helpers',
IDE main over TCP, active project), with positive controls, and the converter's `1051` does not see
them either - so they cannot be closed afterwards. **Qualified 2026-10-17: over ActiveX they ARE
visible** - `lvai_vis_in_memory context=main` lists `LVMCP Validate.vi`, `LVMCP Validate2vi` …
in LabVIEW's main instance, opens each by that listed name and reads nonzero modification bits;
closing them that way is not measured. `docs/scratch-vis-in-memory.md` §1a. `ValidationScratch` hands every validation
`LVMCP Validate.vi`; a validation under a reused name answers exactly as a fresh one, measured, and
conversion keeps a unique name because a failed convert burns its own. **It does NOT shrink to one
entry - measured 2026-10-06**: LabVIEW NUMBERS a name already in memory, and after one long day the
IDE's Error list showed 17 errors from `LVMCP Validate.vi` and `LVMCP Validate2` … `12`, none of
them the user's code. Their windows, the Error list and an `Externally Changed Files List` dialog
all reported `IsWindowVisible` FALSE while on screen, so the user could not reach them; a `WM_CLOSE`
to the dialogs' handles closed them. "Don't Save - All" at exit is always safe.
`docs/scratch-vis-in-memory.md`.

**`lvai_generate_vi` TAKES THIS ROUTE BY ITSELF since 2026-09-25**, and so does everything built on
it (`lvai_generate_vis`, the test generators, the class tools). A validate refusal naming ONLY
`Unsupported SubVI` lines is converted anyway — under a throwaway `_name`, so a refusal burns
nothing and the saved VI is still named after its file — with the target folder created first, and
the result is then gated on `lvai_exec_state` in place of the validation that could not look; the
answer carries `loadedSubVIs`. Accepted against LabVIEW over raw stdio: not loaded → `53` naming
the target, then the SAME document and path after opening it → `ok`, `executable: true`, run
correct; a class chain the same. **A misspelt terminal on such a call is `Error 1` from the
generator, not a broken VI** — the converter refuses it and writes nothing — and the answer says
which of the three failure shapes it was, because only the Save-time one leaves the `1019` orphan.

**`lvai_generate_test` CALLS ITS SUBJECT DIRECTLY by default since the same day** — it finds the
`.lvproj` that LISTS the subject, opens it there, names the subject in the `Call`, generates and
closes the project; the placeholder route is the fallback, and `route` in the answer says which
ran and why. Accepted through a real Caraya run with a failing control. **It is NOT faster inside
the call** (15.7 s against 13.6–15.9 s) — the gain is fewer moving parts, and it passes a case the
placeholder route FAILS: a test VI in a different folder from its subject, where the pylabview
retarget leaves `Missing subVI` and `execState 0`. `docs/labview-unit-testing.md` §3. It lists the
test under `testFolderName` (default `Tests`) since the same day, where it used to leave it wherever
LabVIEW's save dropped it.

**A WHOLE CLD EXAM HAS NOW BEEN BUILT WITH NO STUB AND NO pyLabVIEW** - the ATM, 2026-09-25,
five agents, thirteen VIs, Caraya 50/0, audited from the transcripts and the stub folder rather than
from the agents' reports. The one design cost is the Event Structure, whose registration is still
pyLabVIEW work, so that build polled instead. The shape that makes it work with parallel agents is
by DEPENDENCY: leaf VIs in parallel with no project opened, then ONE agent opens the callees and
generates the callers. **And a line break in a generated `value` is `&#10;`** - a raw one is
normalised to a space by the XML parser, which silently broke every multi-line test expectation
until `EscapeValue` wrote the reference. `docs/cold-build-atm-no-stubs.md`.

**`lvai_generate_class_test` CALLS THE ACCESSORS DIRECTLY too** — one accessor opened through the
class's project makes every member callable, each pair's terminal names are read off its export
(a typedef-bound field's data terminal is named after the TYPEDEF, not the field), and the test
calls the real accessors. **The seed `path` constant and its `{LV.Constant}` `Replace` stay**: the
converter writes the path into the class input as a broken wire, and the Replace turns it into the
class — measured `eBad` before, `execState 1` after. Sockets and node swaps go. Accepted through
Caraya on an `int32` and a typedef field; **for ONE field it is not faster** (18.0 s against
11.9 s + a 7.4 s project open), and the per-field saving is not measured. `docs/labview-unit-testing.md` §3d.

**`lvai_generate_method_test` CALLS THE METHODS AND ACCESSORS DIRECTLY as well**, same shape: the
method's class and error terminals are read by TYPE off the export the tool already makes for the
required inputs, the seed `Replace` stays, and a case the method cannot serve (a wire-survival case
on a method that returns no object) is REFUSED before anything is written instead of generating a
suite that cannot run. Accepted through Caraya with a failing control arm, and **here it IS faster —
15.8 s against 26.2 s** for four cases, because the sockets' swap also needs the project opened
first. The test is generated with the project open, so LabVIEW's save adopts it at target level
on every run — and the listing step now MOVES that entry into `testFolderName`, because it was not
in the project before the call. **The discriminator is time, not place**: a VI listed anywhere
BEFORE the call, target level included, is someone's choice and stays (`listedElsewhere`); only
the entry this call's own save made is moved (`movedIntoFolder`). `docs/class-method-tooling.md`
§3d and D2.

**CLASS MEMBERS RESOLVE THE SAME WAY, and a `.ctl` does NOT — measured the same day.** Opening ONE
member of a class through its project made `X.lvclass\3AMethod.vi` resolvable for every member;
a caller chaining a static `New` method into a dynamic-dispatch `Write` and `Read` converted, ran
(`42` in, `42` out) and was still executable in a fresh LabVIEW. Class wires between the calls need
nothing — no `path` stand-in, no swap. A `.ctl` open through its project is refused as a `Call`
target and has no `type=` spelling at all (`Unrecognized or unsupported attribute set`), and a
control merely labelled like it is not bound to it. So a constant feeding a typedef input still
arrives bare with a coercion dot, and `lvai_bind_typedef_constants` still repairs it — measured on
this route with the value kept. **The test generators run that repair themselves since 2026-09-25**
(a `typedefConstants` step), and thirteen AIXML spellings for a typedef constant were refused with the
`.ctl` loaded - `docs/cold-build-typedef-gdevcon.md` §4. Project-library members are the one target kind not measured yet.
`docs/aixml-call-loaded-vi.md`.

**The index used to compound this by being incomplete, and that is FIXED as of 2026-09-07.** It
scanned `menus\` and `LVAddons\` only, so a `.mnu` anywhere else was invisible — a query for
`Caraya` answered "no match" for VIs that validate and run. Sweeping the whole installation found
**157 `.mnu` files outside every `menus` folder**, and reading them took the index from 582 palette
files to **743**, and from 2 835 VIs to **3 335 — 500 more, 15 % of the catalogue**:

| tree | new VIs | what was missing |
|---|---|---|
| `vi.lib` | 404 | Caraya, VI Tester, JSONtext, Wovalab, and NI's own 3D Picture Control, SFTP, SSH |
| `instr.lib` | 71 | **every instrument driver** — this station has one real one plus nine `_Template` skeletons, so a real test rig yields far more |
| `user.lib` | 25 | OpenG, and whatever the user installed |
| `Targets` | 0 | its FPGA palettes carry `.ctl` controls, which the index filters out |

`Caraya` now answers 94 hits, `Assert Almost Equal_Float.vi` among them — the VI an earlier session
wanted and could not discover. `menus\` is still read FIRST, so a VI in both trees keeps its
menus-relative label; the rest are labelled `vi.lib: <path>`, `instr.lib: <path>`.

**Scanned BROADLY — each tree whole — rather than at the `addons` folders the pattern suggests**,
because NI's 3D Picture, SFTP and SSH palettes are under neither, and "palette files live under a
folder called X" is a convention this scanner has now been caught by twice. The cost is a directory
walk, not a read: only the 157 `.mnu` files are opened, and the scan went from ~148 ms to ~218 ms
against ~110 ms from the cache.

**One `.mnu` is deliberately left out**: `resource\plugins\PopupMenus\…\Class Methods Shortcut
Palette.mnu` is a right-click menu, not a palette of callable VIs, and feeding IDE menu actions
into a catalogue of `Call` targets is the plausible-but-wrong string this index exists to avoid.

Search the index to *find* something; settle a target spelling with a throwaway `ValidateAIXML`.
Full table in §9 of `lvai_aixml_reference`.

**The practical prize is a placeholder you generate yourself, and `lvai_placeholder_subvi` does
it.** Because a loose VI under `user.lib` is callable by bare name, AIXML can be given a call node
it is allowed to create — and pylabview can then point it at your own code, which AIXML can never
target. That is how a generated unit test comes to call its subject as an ordinary subVI.

**A UNIT TEST CALLS ITS SUBJECT AS A STATIC SUBVI. ALWAYS. Never drive it through VI Server.** This
holds for CLASS code too, where it looks impossible: AIXML refuses a class-typed terminal, so a
generated test cannot name an accessor — but LabVIEW's own `{LV.SubVI}` `Replace` puts one into a
node AIXML *was* allowed to create, and unlike a pylabview link retarget it **re-types the wires**,
so the two panes need not match. Author the test against a socket whose class terminals are `path`
stand-ins, then swap. Measured 2026-08-29 over twelve properties of a three-class hierarchy:
`failures="0"`, with a negative control that fails on demand.

The VI Server variant — open a reference, `Ctrl Val.Set`, `Run VI`, `Ctrl Val.Get` — also works and
is written up as §3c, and it is **the fallback, not the default**. It was built first in that session
and the user's correction was explicit: *"Du musst die statischen VIs einsetzen bei den tests!"* Three
reasons it loses: the diagram is not what a LabVIEW developer reads, the assertion compares a
formatted string instead of the field's real type, and a renamed field breaks the test at run time
instead of at edit time. Reach for it only when the subject genuinely cannot be linked statically,
and say why.

**The trap that decides whether the static route runs at all: a DYNAMIC DISPATCH INPUT IS A REQUIRED
TERMINAL.** Leave the first accessor's class input unwired and the test is `Error 1003, not
executable` — after the file generated, the swap succeeded and the export looked right. So each chain
needs a class constant, authored as a path constant and converted with `{LV.Constant}` `Replace`
**after** the nodes, never before. Recipe and the other four traps in `docs/labview-unit-testing.md`
§3d.

**A PLACEHOLDER LOSES EVERY TYPEDEF ON THE PANE, and the whole chain stays silent about it.** AIXML
cannot express that a control is an instance of a `.ctl`, so the clone carries the bare underlying
type — and after the retarget every input you wired a constant to sits behind a **coercion dot**.
Validation, the retarget, its verify step, a run and `Bad SubVI Linkage` all pass; measured
2026-08-29 on two strict typedefs (`Control VI Type` = 2). `pylv_route` cannot catch it either: its
Check A validates the export, which validates *precisely because* the typedef is already gone.

So the placeholder route has a third step. `lvai_placeholder_subvi` now reports `typedefTerminals`
up front, `pylv_apply`'s verify reports `coercionDots` after the retarget, `lvai_coercion_dots`
answers the question on demand, and `lvai_bind_typedef_constants` repairs it — deriving each `.ctl`
from the terminal itself, so you pass no paths. **Name every constant you wire into a generated call
after the terminal it feeds** (`<Constant _name="Borkenkaefer" …/>`): AIXML's `_name` becomes the
block diagram label, and the label is how the repair finds the constant. Two boolean constants are
otherwise indistinguishable, and `All Objects[]` order is not stable across VIs.

**And wire a constant ONLY where the callee marks the input `required`.** `recommended` and
`optional` inputs stay unwired unless you have a real value; an unwired input keeps the callee's
default. `lvai_vi_terminals` prints the flag per terminal and names the required set. The trap is
that **validation cannot teach you this rule**: AIXML enforces `required` and is silent about the
rest, so "wire what the validator demands" looks like a rule and is only ever accidentally right.
Measured 2026-08-29 — a second call was authored by mirroring the first call's wiring without
re-reading the flags, and was correct only because the terminal was still `required`; changing it
to `recommended` produced no error anywhere and the mirrored constant became surplus. Surplus is
not free on a typedef pane: it has to be bound and kept in step with the `.ctl` as well.

**AND WRITE `connection=` ON EVERY TERMINAL YOU GIVE A `conIdx` — an omitted one means REQUIRED.**
Not "unspecified": measured 2026-09-04 on one three-terminal probe, a Control and an Indicator that
carried no `connection` both came back `required`, beside one that said `recommended` and got it. A
required **output** is never right, and the damage lands in the CALLER: LabVIEW enforces the flag at
the call site, so anyone who leaves the terminal unwired is `Error 1003` while the VI itself opens,
compiles, runs and exports perfectly. It shipped in a generated class method and the first thing that
noticed was a Caraya suite refusing to start — `7101, not in a executable state` — after validation,
conversion, the subVI swap and `lvai_connector_pane` had all passed it. `lvai_check_aixml` now warns
(`outputTerminalDefaultsToRequired`) and repairs the output case to `recommended`, so
`lvai_generate_vi` fixes it in passing; the input case is reported and left alone, because a required
input is a legitimate choice. **On a VI that already exists the fix is `{LV.ConnectorPane}`
`SetWireRule(conIdx, 2)`, not a regeneration** — it moves no terminal, so no caller changes, and it
is the only route for a class member that has since been retyped. Do it in the IDE's application
instance and save the VI *and* its class, or it is a silent no-op. `docs/aixml-reference.md`,
`docs/vi-server-reference.md`.

The one thing the repair does NOT reach is an **output** terminal: nothing is wired into it, so
there is no dot and no constant — the bare type travels into whatever consumes the wire.
`docs/typedef-constants.md` has the measurements, including why `Create Constant` alone is not the
fix and the two traps around `Replace`.

**A CLASS INSIDE A CLUSTER IS A STAND-IN AT THE ELEMENT, and the caller's own cluster still has to
be bound afterwards.** Since 2026-10-11 `lvai_placeholder_subvi` writes
`cluster{ref{UDClassInst}.hardware,uint32.intervalMs}` as `cluster{path.hardware,uint32.intervalMs}`
- it collapsed the whole terminal to a scalar `path` before, so a caller could not wire its cluster
at all - and names each such element under `classElementsInClusters`. The swap then lands, but the
CALLER's cluster source still carries a `path` element where the real subVI wants the class. For a
pane CONTROL the follow-up is `lvai_bind_pane_typedef`. For a cluster CONSTANT it is
`lvai_swap_subvis` with the typedef's **`.ctl` path as that constant's `class`** in `constantsJson`:
`{LV.Constant}` `Replace` with a `.ctl` turns a bare cluster constant into a typedef constant. That
route was OBSERVED in a field run and is NOT YET MEASURED here - check the result with
`lvai_coercion_dots` and `lvai_exec_state`. `docs/typedef-constants.md` §5a.

The tool clones the subject's pane, caches the stub in `user.lib\LV_MCP\` under a hash of the
TARGET and its signature, and hands back the `Call` element and the matching `retarget` operation. **Do not hunt
the palette for a stand-in and do not hand-write one**: a borrowed placeholder needs a lucky hit per
signature and forces the SUBJECT's pane to be reshaped, which then breaks on every regeneration —
`7101, At least one test is not in a executable state`, with nothing in the message about panes.

And the clone must be EXACT. Measured on a controlled pair differing only in terminal type: a
Variant stub retargeted onto a `double` subject gives `Error 7, Bad Linkage`; the `double` one runs.
The pane's type descriptor is part of the link binding, so there is no generic placeholder.
`docs/labview-unit-testing.md` §3a.

**But the index prints the bare name, and for a library-owned VI that name is not the target.**
`Draw Image from File__ogtk.vi` is refused; `openg_picture.lvlib\3ADraw Image from
File__ogtk.vi` validates and runs — the same VI. The qualifier is not derivable from what the
index shows: the palette file is `functions_oglib_picture.mnu` and the VI lives in `picture.llb`,
neither of which names `openg_picture.lvlib`. Get it by exporting a VI that already calls the
target, or settle both spellings in one throwaway `ValidateAIXML`. Following the index literally
is the third way this same trap has been sprung — it looks exactly like "this VI is not callable"
and sends you back to primitives.

**A third-party dependency is not a reason to rebuild.** OpenG, MGI and JKI are installed here and
their entries are in the index like any other. Name the dependency in your report — the generated
VI will not open where the package is missing — but name it as information, not as a question, and
call the VI. Avoid a package only where the caller asked for that up front.

This clause used to read "say so and let the caller choose", and that is exactly how it failed:
generating `FileSorter.vi` on 2026-08-07 the index returned `1D Array to String__ogtk.vi`, and the
join was rebuilt from a For loop, a shift register and `Concatenate Strings` anyway, on the grounds
that the caller might not want OpenG. Nobody had asked for that. Second occurrence of the same
mistake — hence the sharper wording.

**Look terminal names up, never guess them.** They are literal LabVIEW labels and several are
surprising (`Increment` → `x+1`, but `Greater?` → `x > y?` with spaces). The reliable move is to
export a VI that already uses the node and copy its exact shape. `lvai_vi_server_reference` covers
Invoke and Property nodes; for primitives, export an example.

**And look them up in one call, not one per node.** `lvai_aixml_reference` takes `node=` as a
comma-separated list; so does `query=` on `lvai_vi_server_reference`. This is not a micro-optimisation
— terms match by substring, so single lookups return the same passage over and over. Generating
`SignalLoader_13.vi` cost 18 separate lookups where 12 of the terms were known the moment the
diagram was sketched, and the 2D-indexing block came back four times. Batched: **21 973 characters
over 18 calls became 13 427 over one, 38.9 % less, with every terminal name still present.** Sketch
the diagram, list its nodes, one call — then a second small batch for what only the validator
reveals, such as `To Time Stamp` for `Build Waveform`'s `t0`.

A cache was the wrong instinct here and is worth remembering as such: no two of those 18 calls had
the same argument, so nothing keyed on the input would have saved a single one. The waste was
duplicated *output*.

**And a batch only helps if each term's answer is aimed, which needed two more fixes on 2026-09-07.**
Both were measured as friction in one class build, and both are about the lookup, not the round trip:

- **A LOOKUP FOR A COMMON WORD RANKS THE WRONG PASSAGES FIRST.** `node='Select'` answered "34
  passages, that term is everywhere - showing 8", and the terminal row was among the eight but
  buried, because every other backticked mention scored the same. **A table row whose FIRST CELL is
  the term now outranks a mention of it** — that row is *about* the term where prose merely uses it,
  and it generalises to every keyed table in every served document.
- **`lvai_aixml_reference section=8` COULD NOT BE READ AT ALL.** 89 521 characters overruns the
  client's output limit, so the whole answer spilled to a file — and a file holding one JSON string
  is not greppable, which cost two extra `grep` calls to find one paragraph. It is also the section
  the document's own multi-terminal rule sends you to. The old code returned it whole with a note
  saying "call again with `node=` instead", so **the advice arrived inside the thing it was warning
  about**. An over-long section now comes back as its **subsection index** plus its preamble, each
  title fetchable with `section='<title>'`, and `page=1..N` still reaches the raw chunks. Only
  sections 8, 9 and 10 of the AIXML reference are over the limit; no other served document is close.

**AND A HIT MUST CARRY WHAT EXPLAINS IT - issue #74, 2026-10-05.** `node='For Loop'` returned NI's
export `count="427.value" maxin="1426.value"` with neither the sentence before nor the one after,
which say that `maxin` is `N` and `count` is the loop's own `i`; the table came back without its
`same, ...` row. A reader wired `N` into `count` and filed the DOCUMENT as wrong - while it had the
rule all along, in prose that never repeats the term. A code block now brings its introducing
sentence and the paragraph after it, a table its lead-in, a heading its section's opening prose,
a prose hit its paragraph instead of one wrapped line, and a "same" cell inherits the cell above.
The acceptance build the same day found the rest: a paragraph or table row in the term's OWN
section that never writes the term lost to mentions elsewhere and was cut from a batch, so that
section now outranks them and returns its tables whole. A cold rebuild then found the section
named only by its title's START (`Shift registers - <ShiftReg>, …`) and its code blocks, which never
repeat the term; both count as the term's own now.
Batches got SMALLER (an answer budget, divided over the terms) and single lookups about 1.7x
larger. **A lookup that drops context is the same defect as an unserved document**: the fact is
there and the route to it is not.

**The two fixes save different things, and it is worth not confusing them.** A cache was added as
well — the embedded documents and each document's line index are now built once per process instead
of once per call — and that is where the *server-side* time went: the 18-term workload dropped from
**23.3 ms to 0.8 ms**, a single lookup from 0.841 ms to 0.039 ms. But 23 ms was never the problem.
Batching's saving is **round trips**, and a round trip is a model turn: measured in one session,
three `lvai_*` calls took 30.4 s of wall clock while LabVIEW's own share was 74 ms for the run and
under a second for validate plus convert — about **7 s per turn**, all of it latency. So the 17
turns a batch removes are worth roughly two minutes, where the server-side gain is worth
milliseconds. Optimise the number of calls, not the cost of one.

**That 7 s now has a sample instead of an anecdote, and it held.** Measured 2026-08-29 across the six
session transcripts in `~/.claude/projects/`: **2 641 tool calls over 2 549 turns, 12.90 h of model
latency against 3.63 h inside tools — a ratio of 3.6 to 1, median 7.1 s per turn.** The worst session
ran at 7.8 : 1. So the rule above is not a rule of thumb derived from three calls any more; it is the
dominant cost of every session in this repository, and the tools it points at are named with counts
in `docs/workflow-economics.md`. The largest single item there: a class unit-test run spends about
**40 calls** hand-driving a route `lvai_generate_test` already automates for plain VIs.

**The way to find the next tool is to measure a whole run and look for the step whose WALL CLOCK is
large and whose TOOL time is not.** Measured 2026-08-30 over a cold three-class build — project,
three classes, 24 accessors, five Caraya suites, 920 s end to end, 86 calls, 327 s of it inside
tools. The two halves separate cleanly and point in opposite directions:

- **The class build is LabVIEW-bound**: 151 s for the accessors, 115 s of that inside LabVIEW.
  Nothing to win there — `Save All This Library` re-checks the whole library per field, so a slice
  costs more the bigger the class gets.
- **The test build is latency-bound**: 648 s, only 196 s in tools. And the single largest item in
  the whole run was **authoring the suite runner: 186 s of wall clock against 6.1 s inside
  LabVIEW** — the model re-deriving AIXML whose shape never varies.

That is what `lvai_generate_caraya_test_runner` now does in one call, and the general lesson is the one
this file has learned twice: **a step that is cheap for LabVIEW and expensive in turns is a tool
waiting to be written.** Optimise the number of calls, not the cost of one.

**A BACKSLASH IN A `value=` ATTRIBUTE IS AN ESCAPE INTRODUCER, NOT DATA, and it must be `\5C`.**
Measured 2026-09-07 on two one-constant probes: `value="Bicycle\5CTest Bicycle.vi"` validates in
72 ms, and the same string with a raw backslash is `Error 42 … "values in the input are not escaped
correctly"`, naming the string. It is a **whole-file** refusal, so one unescaped separator loses
every VI in that AIXML. This shipped in `lvai_generate_caraya_test_runner`, which wrote a test VI's
relative path raw — invisible while tests sat in a flat folder, because the relative path is then a
bare file name, and reachable on almost every real run once the one-agent-one-output-directory rule
forced per-class subfolders. **Its unit test asserted the raw separator**, so the fixture agreed
with the defect: the third instance of "a tool tested against a plausible fixture is not tested".
A raw `:` has never been measured failing there; only the backslash is mandatory.

For scale on the LabVIEW side: `LabVIEWMCP --selftest` over a VI and its project costs 3.30 s cold
and **0.76 s warm**, whole process included. LabVIEW is not the slow part of a generation session.

**A mode attribute can change a node's output type, and setting the mode is not enough.**
`Read from Text File` with `readLines="true"` still returns a scalar string until `count` is
wired. Copy a variant that is already in the state you want.

**Always generate a VI into a project.** If it does not already belong to one, write a minimal
`.lvproj` first (§2 of `lvai_lvproj_reference`), list the VI in it, and open it with **both**
the VI pair and the project pair. This is not tidiness — it is the precondition for being able
to change the VI again afterwards.

The reason: `ConvertAIXMLToVI` cannot overwrite a path LabVIEW has loaded — `Error 1357`, "a
LabVIEW file from that path already exists in memory" — and `lvai_open_file` alone is enough to
cause it. The only thing that releases it is reaching the **IDE's** application instance,
`{LV.Application}` → `Project\3AActive Project` → `{LV.Project}` → `Application`, opening the VI
reference *there*, and writing `Front Panel Window\3AState` = `Closed`. Recipe in
`docs/vi-server-reference.md`.

**`lvai_close_vi` does that for you** — do not hand-build the helper again. This clause used to
end at the recipe, and the helper was then rebuilt from scratch in at least two sessions; one of
them left `lvai_unload_vi.vi` behind in the helpers directory, which is how the duplication was
noticed. The tool reports both preconditions below as hints when they are what failed.

That route needs the project **twice over**, and both halves were measured separately: a project
must be *active* in the IDE, or `Project\3AActive Project` returns `Error 1055`; and the VI must
be a *member* of it, opened through it. A VI opened loose while some other project is active
fails at the `State` write and stays stuck at `1357`. Hence the rule at the top: put it in a
project at generation time, not afterwards.

Do not bother with `FP.Close`, `FP.Set Close If Lonely` or `Front Panel Window\3AOpen` = `False`
from a generated helper. Those run in the **addon's** application instance, where the VI's
windows do not exist, so they report success and do nothing. `Error 1051` is the sibling of 1357
and means something else: same *filename*, different path.

**Ask which application instance you are in before believing any window measurement.** A
generated helper runs inside the AI addon's instance. It cannot see the IDE's open panels, so
`Front Panel Window\3AOpen` reads `false` for a window that is plainly on screen, and `errorCode
0` from a window operation is not evidence that a window moved.

**Validate, then verify by running.** `ValidateAIXML` is cheap and its messages name the node and
terminal. But validation passing says nothing about behaviour, and `lvai_run_vi_as_top_level`
reports `errorCode 91` whenever an output cannot be read back — *after the VI has run correctly*.
Never report success from an empty answer.

**AND VALIDATION IS NOT A SUBSET OF CONVERSION — for a class wire it is STRICTER.** Measured
2026-09-01 on one file in one minute: `lvai_validate_aixml` refused it with `Error 53` and
`the type of the source is Test Case.lvclass … the type of the sink is file path`, while
`lvai_convert_aixml_to_vi` on the same file answered **`errorCode 0`** and wrote 9 058 bytes.
`ValidateAIXML` type-checks subVI wiring; `ConvertAIXMLToVI` writes a broken diagram and lets you
repair it. That is the only known way to author an LUnit test method, whose pane must be class-typed:
author `path` stand-ins, **convert without validating**, then retype the terminals through
`{LV.Control}` `Replace`. The practical consequence is that `lvai_generate_vi` — which validates
first and stops there — cannot generate one, and reaching for it looks like the VI being impossible
rather than the gate being in the way. `docs/labview-lunit-testing.md` §3.

**Generate with `lvai_generate_vi`, not with validate-then-convert by hand.** It runs validate,
convert and the pane measurement in one call, stops at the first failure and names it, and returns
each sub-answer whole under `steps` — so nothing is hidden and a failure reads exactly as it would
from the three separate tools. The reason it exists is the pane, not the two saved turns: generation
cannot see a badly placed connector pane and neither can a run, which is how that defect shipped
twice, so `ok` is false when the pane breaches the style guide and the corrected `conIdx` values
come back ready to paste. `ok: false` with `failedAtStep: connectorPane` still means **the .vi was
written** — it is the pane that needs another pass, not the diagram. Measured 2026-08-25: 1.1 s for
the whole sequence against three round trips. `docs/bulk-operations.md`.

**AND IT LAYS OUT THE DIAGRAM OF EVERY DELIVERABLE, on both backends - the user's recommendation
of 2026-10-12.** **Since 2026-10-16 that is OUR layout engine, the pipeline of
`lvai_layout_diagram`, no longer LabVIEW's `BD.CleanUp`** - the user's decision after the ATM and
DQMH renders (`docs/diagram-layout.md`). The step keeps its name, `cleanUpDiagram`, and names the
engine in `engine`. It runs before `diagramSize`, so the size is the diagram the caller gets. A
layout that does not finish puts the VI back as generated. `cleanUpDiagram` follows `measureDiagram` when omitted, so helpers
and carriers skip it; `lvai_generate_vi_with_events` and `lvai_wire_dynamic_events` clean up at
their successful end. A save that brings compiled code into a source-only VI is stripped again. A
failed clean-up is reported in the `cleanUpDiagram` step and does not fail the call. **Since
2026-10-13 the routes that convert past `lvai_generate_vi` clean up too** - `lvai_add_class_method`
and `lvai_lunit_add_test_method` after the verified membership, `lvai_swap_subvis` after a good
swap (a `Replace` keeps positions while sizes change), `lvai_make_malleable` on its intermediate;
each takes `cleanUpDiagram` (default true). **THE DQMH TOOLS NEVER CLEAN UP, and a DQMH module's
`Main.vi` is skipped by `DiagramCleanup` itself on every route** - the user's rule of the same day.

**AND THE FRONT PANEL OF EVERY VI THAT IS NOT THE MAIN VI GOES THROUGH CLEAN UP PANEL - the user's
rule of the same day.** `cleanUpPanel` in `lvai_generate_vi`, default as `cleanUpDiagram`; pass
`false` for the application's main VI, whose panel is the user interface. The IDE's own plugin
(`resource\plugins\Call Clean Up Panel.vi`) chooses between Nigel and an algorithm IN A DIALOG, so
`scripts\lvai_cleanup_panel.xml` calls the algorithm directly - `Arrange VIWin - Arrange FP.vi` under
`resource\dialog\QuickDrop`, by path - and first counts tab controls and splitters, on which that
algorithm opens a MODAL One Button Dialog; such a panel is left alone and reported `skipped`.
Measured on both backends: arranged and source-only, and NI's tab-control example left
byte-identical with no dialog.

**When any output is not a string, run it with `lvai_run_vi_and_read_values` instead.** That is
almost every real VI: a boolean, a cluster, an array or a waveform all come back blank from the
plain call. The tool sets the inputs, runs the target and reads every control and indicator back
through VI Server, so the values arrive intact — measured on a VI whose waveform, boolean and
error cluster were all empty under the plain call and complete under this one.

**AND SINCE 2026-09-16 THE INPUT SIDE IS NO LONGER STRING-ONLY — this clause said the opposite for
weeks and the cost was not an error but a WORKAROUND.** The helper used to wire the incoming string
straight into `Ctrl Val.Set`, whose `Value` terminal is a Variant, so a string variant matched only
a STRING control; in one measured build **five separate agents each generated throwaway copies of
the VI under test with the values baked into the control defaults**, because that was the only way
to drive a VI taking a path or a number. The default helper now reads the target's panel, asks each
named control what it is (`Class Name`), and converts first. Values still go IN as text — `"42"`,
`"12.5"`, `"true"`, `"C:\data\in.csv"` — and land as the control's own type.

**The measurement that keeps it to four cases: a DBL and an I32 control BOTH answer `Digital`, and
`Ctrl Val.Set` COERCES** — an I32 control fed a DBL variant read back `42`. So there is one numeric
case, not one per representation. A control name matching nothing on the panel is `Error 1055`
from the helper's own property node, before the run — **and `errorCode` on the answer is
`RunVIAsTopLevel`'s, which reads 0 for it**, so read `helperFailed` / `helperErrorCode` instead.

**ENUM, RING, ARRAY AND CLUSTER CONTROLS ARE SETTABLE SINCE 2026-09-25 — this clause said "ARRAY AND
CLUSTER CONTROLS ARE STILL UNREACHABLE" and agents built harness VIs around it.** An enum takes an
item name or an index; a compound takes LabVIEW's own XML — the `xml` this tool returns with `includeXml: true` (since 2026-10-30 it answers native JSON values by default) — because
`Unflatten From XML` with a Variant as its `type` yields a variant carrying its own type. Two traps,
both measured: a name-else-number fallback turns a TYPO into item 0 (so unmatched text now goes in as
a string and `Ctrl Val.Set` refuses it, `Error 91`), and `Unflatten From XML` decodes NO character
reference, so a line break inside a string member is refused rather than sent as `&#10;`.
`lvai_set_constant` takes an array or cluster the same way, as the AIXML literal.
`docs/vi-server-reference.md`, `docs/cold-build-atm-agents-3.md`. `lvai_run_for_ms.vi`, the `runForMs` helper, has NOT had
the typed setter and is still string-only; the answer says so when inputs are passed with `runForMs`.

This clause used to say "write the result to a file and inspect that". That worked, and it cost
about eight minutes of hand-built VI Server harness per VI — measured, twice, before the harness
was productised. Use the tool; write to a file only for something it cannot reach.

**A VALUE PASSED IN MUST NOT CONTAIN A LINE BREAK.** The tool pairs control names with values *by
line*, so it refuses one outright — `errorKind: inputContainsNewline`, naming the control. That rules
out newline-separated lists as a way to hand a helper several paths, and the failure appears **only
when the helper actually runs**: the AIXML validates, the C# compiles, and the design looks right up
to the first real call. Measured 2026-08-31, after `lvai_create_class`'s new `parentInterfaces` was
built that way. Use a separator the data cannot contain — a `|` is in
`Path.GetInvalidFileNameChars()` on Windows, so no path carries one.

**EVERY VI WE CREATE CARRIES `error in` AND `error out`, AND THEY SIT ON THE BOTTOM ROW
OF THE CONNECTOR PANE.** The user's standing rule of 2026-09-12 - an instruction about all future
code, not a preference about one VI. Three parts, each a separate defect when dropped:

- **THE INPUT IS LABELLED `error in`, NOT `error in (no error)`.** The user's correction of
  2026-09-12, and it is a deliberate house deviation from NI's own default label - do not "fix" it
  back to the NI spelling. It governs the terminal WE name and nothing else: **a callee's terminal
  name in an `inputs=` string is that callee's property**, so a `Call` to a Caraya, LUnit or NI VI
  that really declares `error in (no error)` keeps writing it that way, or the wire is refused with
  `Object terminal not found for input`. Renaming those is the damaging half of an otherwise
  harmless sweep.
- **THE RULE GOVERNS A VI WE CREATE, AND DOES NOT RETROFIT AN EXISTING ONE.** The user's
  clarification of 2026-09-12, narrowing what is written above: *"diese Regel ist nur gueltig fuer
  neu erstellte VIs"*. So an EDIT does not go looking for missing error terminals and bolt them on -
  adding a terminal changes the pane, which is the caller's business, and the user did not ask for a
  sweep through code that already works. Name the gap in the report if you see it; do not close it
  unasked. The `labview-vi-editor` rule said the opposite for a few hours and was wrong.
- **THE TYPE LITERAL IS `cluster{bool.status,int32.code,string.source}`, on the CONTROL as well as
  the indicator.** Measured 2026-09-12: that exact string as a `<Control>`, wired straight into
  `Create User Event.error in`, validated, generated and ran clean. Worth stating because the rule
  was mandatory for a day with the one attribute needed to obey it written down nowhere, so a build
  had to gamble on it - the more so against this file's warning that a generated diagram cannot
  BUILD a cluster and that an error cluster has reached `Bundle By Name` as "a cluster of 0
  elements".
- **The terminals EXIST.** Not "where the contract suggests one" - always. A VI with no error
  terminals cannot be put in a caller's error chain, so the first thing anyone does with it is
  regenerate it. This retires "does it carry `error out`?" as a question to settle per VI: it is
  settled.
- **`error out` IS ONE OUTPUT CARRYING EVERY ERROR PATH IN THE DIAGRAM.** Where the diagram forks -
  two parallel loops, a case whose branches each touch a subVI, a cleanup chain beside the main one
  - join the branches with `Merge Errors` (`error in`, `error in` (252/324) -> `error out`, section 8
  of `lvai_aixml_reference`) before the terminal. The fault this prevents is a SECOND error
  indicator: `lvai_run_vi_and_read_values` then reports two clusters, the caller can only wire one,
  and an error on the unwired branch is lost in silence. **Inside a loop the chain needs a SHIFT
  REGISTER**, not an output tunnel - a `For Loop`'s tunnel indexes by default, so the chain arrives
  at `Merge Errors` as an ARRAY of clusters. `<ShiftReg>` with its `<Left>`/`<Right>` children is
  authorable and measured; the spelling is in `lvai_aixml_reference`, "Shift registers". This rule
  was mandatory for a day before that spelling was written down anywhere, and a generated VI duly
  shipped with a For Loop's `error out` unwired because its author could not find it - **a rule
  without the means to obey it produces a deliberate violation, not compliance.**
- **They are on the BOTTOM row** - `error in` bottom-left, `error out` bottom-right. That is already
  NI's style guide and what `lvai_connector_pane` checks; this rule makes it mandatory rather than
  conventional. Ask that tool for the numbers, never the table: on this station's 4833 they are
  `11` and `15`, on 4815 `8` and `0`.
- **A VI GENERATED COMPLETELY NEW HAS `error in` AS `connection="required"`; WITHOUT `error in`,
  ITS MOST IMPORTANT INPUT IS REQUIRED - the user's rule of 2026-10-31, and it REPLACES the rule this
  bullet stated from 2026-09-16 ("both are `recommended`").** The reason is the user's: a VI nobody
  has to wire can be dropped on a diagram and forgotten; a required input forces it into the data
  flow, or a constant in front of it where that is the logical implementation. `error out` and every
  other output stay `recommended`. Which input is the most important is the AUTHOR's choice, never
  the tool's. **AN EXTENDED OR REVISED VI KEEPS EVERY FLAG EXACTLY AS IT WAS** - otherwise code that
  already calls it stops running - and so does everything a tool authors for itself (helpers,
  carriers) and a class method, whose class input is already the required one. The checkers know
  the difference: `lvai_check_aixml` takes `newVi` (default true; false for the AIXML of a VI that
  exists) and answers `errorInNotRequired` (repaired) and `noRequiredInput` (an ERROR, never
  repaired); `scripts/aixml_lint.py` does the same with `--new-vi`; `lvai_generate_vi` decides it
  itself - the target file does not exist yet AND the diagram is measured (a deliverable) - and
  for an existing file touches no flag at all, output repairs included. The old rule's history,
  which still holds as a lesson: agents diverged on the flag for a day with nothing reporting it,
  because a rule only in prose is a rule nobody enforces - **an agent's system prompt is its own
  definition and CLAUDE.md is not in it**, which is why the rule lives in the checkers.

**A TOP-LEVEL VI WITH NO CALLERS IS NOT AN EXCEPTION**, and that is the reasoning the rule exists to
override. `C:\temp\UserEventsFinal\User Event Producer Consumer.vi` was generated 2026-09-12 with an
`Error Out` **indicator** on the front panel, **no `error in` at all**, and **not one `conIdx` in the
whole document** - deliberately, on the grounds that a demonstration VI has nobody to call it. The
pane costs one attribute per terminal, and a VI nobody can call is a VI nobody can reuse.

**Ask `lvai_connector_pane` where the terminals go. Never assume, and do not carry a map in your
head.** `conIdx` is a *position*, and which position depends on the pane pattern. Generated VIs have
come out both 4815 (12 terminals, bottom-left is `8`) and 4833 (16 terminals, bottom-left is `11`),
and the same number means opposite edges in the two.

**Which pattern a NEW VI gets is a station setting** — `DefaultConPane` in the `LabVIEW.ini` beside
`LabVIEW.exe`, `"4833"` here against LabVIEW's factory `4815`. **That file is read-only to us: read
it, quote it, never write it**, and if something in it would have to change, say so and let the user
do it. So it is knowable in advance, and the
call with **no argument** reads it and prints the four `conIdx` values to write. Do that first, author
the AIXML with those numbers, generate — then call with `viPath` to confirm what you actually got.
For an **existing** VI only `viPath` is honest: it carries whatever pane it was given, on whatever
machine, possibly rotated.

**UNLESS THE AIXML NAMES A `conIdx` THE DEFAULT PATTERN DOES NOT HAVE - then the generator picks a
larger one by itself.** Measured 2026-09-25: five outputs need conIdx up to 19, and the VI came out
on **4834** (6x2x2x2x2x6) with no pylabview step and no project close. Author such a pane against
`lvai_connector_pane pattern=4834`. `docs/aixml-reference.md` §2.

It answers three ways: no argument for the station default plus all 36 patterns, `viPath` to measure
and review one VI, `pattern` for one pattern's map without LabVIEW. **32 of the 36 have measured
geometry** — the pattern property is read-only in VI Server, so the rest need a VI that already uses
them; the answer says which are missing instead of guessing. Re-harvest with
`scripts/lvpane_sweep.xml` plus `LabVIEWMCP --panes <sweep files>` after a LabVIEW upgrade.

Four revisions of this rule have now been wrong — "always 4815", "the highest index decides", "it
cannot be predicted", each written from a real measurement that did not generalise. The setting was
in a text file the whole time. When a behaviour looks unpredictable, check whether it is configured
before concluding that it is arbitrary.

**AND A CLASS MEMBER IS AUTHORED AGAINST 4815, NOT THE STATION DEFAULT.** `lvai_add_class_method`
and `lvai_lunit_add_test_method` both re-pane every VI they touch onto **4815**, NI's 4-2-2-4
accessor layout - so a method authored with the numbers `lvai_connector_pane` prints with NO
ARGUMENT (this station's 4833) is authored into a pane that is about to shrink. Measured 2026-09-14
on two interface methods: `error out` at conIdx 15 failed at the `conpane` step with
`pattern 4815 has no slot [15]`, after validate and convert had both passed. **The numbers for a
class member are: class wire in 11, more inputs 10/9, `error in` 8, class wire out 3, more outputs
2/1, `error out` 0.** This is a trap rather than a detail precisely because the rule above - ask the
tool, never assume - sends you to the answer that is right for a plain VI and wrong for a class one.
Ask for `pattern 4815` explicitly whenever the VI is destined for either tool - and
`lvai_add_class_method` now REFUSES a conIdx that is not a slot of the target pattern before it
converts anything, as a `panePreCheck` step naming the right numbers.
`docs/cold-build-datalogger.md` §3.

**Prefer `viPath` over `pattern`.** A pane can be rotated or flipped, so a pattern id does not pin
the orientation: 8 of the 32 turned up in two orientations across 1 449 VIs. The `pattern` answer is
the majority one and marks the ambiguity; only a measurement of the VI in hand is certain.

The failure this prevents is not subtle and it has now shipped twice: `DaqReadAndTDMS.vi` was
generated on 2026-08-13 with the set both `docs/aixml-reference.md` and the generator agent
prescribed as a constant — and landed two of its three inputs on the *output* edge with `error out`
in the *top-left* corner. Neither validation nor a run can see this; the user saw it immediately.
Beware both renders: `Print.VI To HTML` and LabVIEW's Context Help draw inputs left and outputs
right whatever the pane really says. Context Help does print the pattern id after the path, which is
the quickest tell that a pane is not the one you assumed.

**A pane is TWO numbers, and a wrong verdict usually accuses the wrong one.** The *assignment* is
which terminal sits at which `conIdx`; the *pattern* is what those numbers mean. `lvai_connector_pane`
reported five violations on `WriteWaveformsToCSV.vi` whose assignment had been cloned terminal for
terminal from a style-compliant NI VI — because the generator stamps every new VI with the station's
`DefaultConPane` (4833 here) while the assignment copied was a 4815 one, and on 4833 those same
numbers mean the opposite edges. Changing 4833 → 4815 and **moving no terminal at all** turned it
into "Nothing to change", measured 2026-08-24. So when a pane reads as wrong, ask which half is
wrong before re-indexing anything: fixing the pattern touches no `conIdx`, and therefore no caller.

**And the PATTERN half can now be repaired without LabVIEW, not only checked.**
`scripts/pylv-conpane.py` reads a pane out of a pylabview bundle, gives the same verdict and the
same corrected assignment as `lvai_connector_pane` (proven identical on two panes), and `--pattern`
writes a corrected `conId` back — moving no terminal, so no caller has to change.

**Moving terminals through the heap KILLS LabVIEW, measured twice, and the capability was removed
rather than shipped.** `--reindex` and `--follow` existed, produced files that re-extracted cleanly
and read back exactly as intended, and both times LabVIEW.exe was gone from the process table on the
first probe that loaded the result — once on a standalone VI with no caller at all, once on a subVI
whose caller had been followed. Dozens of `--pattern` changes, retargets, comment placements and
runs in between went through untouched. The cause is not established and finding it means more
crashes on a working station, so the script now *refuses* a non-identity mapping. **A genuinely
wrong assignment is fixed by regenerating from AIXML** with the `conIdx` values
`lvai_connector_pane` prints. `docs/connector-pane-repair.md` has both measurements.

**EVERY generated VI carries at least one AIXML comment; PLACING comments accurately is OPTIONAL.**
The user's rule of 2026-09-08, and it falls exactly along the cost line. A `<FreeLabel>` is free —
it rides along in the `lvai_generate_vi` call. Placing it on the node it describes costs **26–35 s
per comment**, measured by attributing every call of three builds of the same three VIs: comment
work was **35–38 % of the whole run** every time, split into 92–154 s of placing and 118–237 s of
rendering to check.

**So the mandatory comment MUST be position-independent, and that is what makes leaving it unplaced
safe.** Write it as a statement about the diagram, true wherever LabVIEW drops it — `One iteration
per element of Values` — never as a label for one node, like `Scale by 9/5`, which becomes wrong the
moment it drifts onto the `Add`. Node-specific text is precisely what needs placement, so it belongs
in the optional half; and a node-specific comment left unplaced is the one combination that
manufactures confident, wrong documentation. **Fewer and shorter wins twice**: the run that cut back
to one comment per diagram was both the fastest (570 s against 776 s) and the one that placed most
cleanly, because a small box has more positions clear of its neighbours.

**A COMMENT ABOUT A LOOP OR A FRAME GOES INTO ITS SUBDIAGRAM LABEL, which needs no placement -
the user's request of 2026-10-12.** `label="…"` on the `<Structure>` (While, For, In Place), the
`<CaseFrame>` (Case, Event) or the `<Diagram>` (Flat Sequence, Disable) is the structure's
Subdiagram Label, drawn across the top of exactly that loop or frame - NI's exporter writes it,
NI's converter and the composer both read it, 805 of them in the cached NI exports. NI's
converter keeps the structure at its own size and CLIPS a label wider than it; the composer
widens the structure and wraps. So a node-free statement about the diagram stays a `<FreeLabel>`,
and what one iteration or one case does goes into `label=`. `docs/aixml-reference.md` §7.

**A diagram comment authored in AIXML lands somewhere the generator chooses, not on the node you
meant.** AIXML has no coordinate attribute at all, so `<FreeLabel>` can only be *created* there.
Measured 2026-08-24 on `DaqReadAndTDMS2.vi`: six comments came out at six plausible node positions
with the text-to-node mapping shifted — `TDMS-Logging einschalten` over the CSV subVI,
`Timing 100 Hz` in the top-left corner over a wire. One of the six was right, by luck. Neither
validation nor a run can see this, and a comment on the wrong node is worse than none because it
reads as documentation. Place them afterwards with `scripts/pylv-place-labels.py`; the AIXML uids
survive into the heap, so the same `--place` line can be re-run after every regeneration.
`docs/diagram-comments.md` has the traps — bounds are relative to the enclosing diagram, a control's
own caption is a `label` too, and node classes must not be enumerated.

**And the side matters: a comment ABOUT A SUBVI CALL goes BELOW the node**, because the subVI's own
label already occupies the space above it. A comment describing a stretch of diagram — anchored to a
structure or a primitive — stays above. `--side auto` is the default and decides from the target, so
anchoring a comment to what it is actually about gets the side right for free.

**AND A COMMENT FOR A LOOP OR CASE FRAME MUST BE WRITTEN INSIDE THAT ELEMENT — `uid_parent` alone
does not put it there.** Measured 2026-09-08 with a three-comment probe: `uid_parent="<loop uid>"`
on a `<FreeLabel>` nested inside the `<Structure>` lands in the loop's diagram; the *same*
attribute on a `FreeLabel` written at document top level lands on **root**, silently, through
validate, convert and a run. `placeLabels` then refuses the pair as cross-diagram and names two
uids without saying why — or, if you anchored it to a root node instead, places it happily on the
wrong part of the VI. This qualifies §2's "document order carries no meaning": true for `Node`,
`Control`, `Indicator` and `Constant`, which reached the loop correctly from top level in the same
probe, and false for `FreeLabel`. `lvai_check_aixml` does NOT catch it — the uid exists, so
nothing dangles.

**AND THE CONVERSE HOLDS FOR EVERY ELEMENT: WRITTEN INSIDE A STRUCTURE, IT LANDS INSIDE, whatever
`uid_parent` says.** Measured 2026-09-25 as a clean A/B after the fourth ATM cold build shipped an
eBad main VI this way: a seed constant nested in a While Loop with `uid_parent="root"` made the
loop a cycle, and the same constant at top level converted clean. So the nesting decides in both
directions. `lvai_check_aixml` answers `uidParentContradictsNesting` as an ERROR now, and
`lvai_generate_vi_with_events` - which never validates - runs that check before it converts;
`scripts/aixml_lint.py` had caught it as `parent-mismatch` all along, while its message claimed
LabVIEW followed `uid_parent`. `docs/cold-build-atm-agents-4.md` §2.

**But `auto` is a PREFERENCE, not a verdict, since the placer started maximising clearance.** The
preferred side is worth about 6 px of clearance in the score, so the other one wins wherever the
preferred is cramped — measured 2026-09-08, a comment anchored to two accessor calls came out
*above* them with 50 px of room. Read the side the script prints; do not predict it. The placer also
keeps every comment clear of nodes, constants, terminals and terminal captions, and off a
structure's borders. **Wires and tunnels it cannot avoid** — no tunnel uid has `<bounds>` anywhere
in the heap and wires carry no geometry — so crossing a wire is accepted.

**ON THE DEFAULT PATH, DO NOT TOUCH PYLABVIEW AT ALL — not even its read-only inspect.** Author the
`<FreeLabel>`, generate, move on; the comment sits where LabVIEW put it, which is what a
position-independent caption is written to survive. No render, no image read, no `pylv_apply`.

**An inspect you do not need is not free, because of what you then do with it.** Measured
2026-09-08: a clip check was added to that listing on the argument that it was cheap and would
"rarely fire". The next run saw `CLIPPED?` on 3 of 3 comments, placed two of them, and came in at
**588 s against the 428 s of the run before it** — 15 comment calls where that build had 9. All
three flags were then measured FALSE against the rendered diagram: LabVIEW derives a one-line box's
width from the caption at 5.1–5.3 px/char while the check assumed a pessimistic 6.0. The check is
calibrated now (it only judges MULTI-line boxes) and it is still not worth asking for on this path.
**A guard that is cheap to run is not cheap if it prompts expensive work.**

**And this whole detour is a STOPGAP.** Positioning needs pylabview only because AIXML has no
coordinate attribute; **NI is expected to extend the format so a comment carries its own position**,
and that retires the detour entirely. Do not build habits around it. **When you DO render, one call
for every VI** — `lvai_render_diagrams` takes a path per line and one build made three calls where
one would do.

**AND A COMMENT CAN STILL BE CLIPPED, WHICH NOTHING BUT THE RENDERED DIAGRAM SHOWS.** A label box
does not auto-grow, so a caption too long for it is cut off mid-sentence in silence. The placer
resizes a box that cannot hold its text — and its estimate of "cannot" was wrong in the damaging
direction until 2026-09-08: `Below the lower edge of the band the heater must switch on` shipped as
`… the heater must` in a 54 × 88 box, past validation, rebuild, export, link check and a run.
Two one-sided causes, both now pessimistic: a per-character width average cannot describe a
PROPORTIONAL font (in one 88 px box LabVIEW fitted 16 characters of `the state of the` and refused
15 of `Below the lower`), and `round` on the line budget granted a fraction of a line that does not
exist. **So finish by rendering the diagram and reading it** — `Print.VI To HTML` through
`scripts/lvdoc_print.xml`, one PNG per diagram, and **create the image directory first** or LabVIEW
answers `Error 118` without creating it. Every programmatic check in the chain passed the clipped
comment; only the picture disagreed.

**SO KEEP A DIAGRAM COMMENT UNDER ABOUT 45 CHARACTERS — that is the defence, and it is free.** The
clip came back on 2026-09-16 on a comment nobody placed: 79 characters landed in a five-line box and
shipped as `… it reports which control the user`, one word short, past `lvai_check_aixml`,
`lvai_validate_aixml`, the convert, nine subVI swaps and `execState 1`. The box is sized from the
space LabVIEW finds, not from the text, so no authoring-side arithmetic predicts it. **And there is
no cheap in-place repair** — a `<FreeLabel>`'s text cannot be edited through pylabview the way a
string constant can, so the fix is a full regeneration plus the whole swap cycle plus the icon,
which is the one thing the regeneration rule below says not to spend on a comment. The same three
comments cut to 30, 43 and 44 characters all rendered complete. This is the "fewer and shorter wins
twice" rule with a number on it.

**A BLOCK DIAGRAM STAYS AROUND 1920 x 1080, AND A REPEATED OPERATION BECOMES ONE GENERIC SUBVI.**
The user's standing rule of 2026-09-16, given three times over one build and sharpened each time.
Diagrams have been coming out too large; factor cohesive groups out rather than spreading them
across the caller.

**AND SINCE 2026-09-25 IT IS A MEASURED BUDGET, NOT A GUIDELINE - the user's correction after the
rule held only in prose.** Rendered that day, the ATM main VI of three consecutive agent builds came
out **3306, 3456 and 4152 px wide**, its state machine 2116, 2963 and 2012, and not one answer in
any of those builds said so. So the size is measured where it is made: `lvai_generate_vi` and
`lvai_generate_vi_with_events` render the result (90-460 ms) and answer `diagramSize` with the
top-level diagram in px and `withinBudget` against 1920 x 1080; `lvai_check_aixml` answers
`diagramChain` BEFORE anything is generated - the longest dependency chain in stages, budget 10,
with the elements along it. **An over-budget VI is not done**: the call still answers `ok` because
the VI is written and valid, and the agent definitions treat `withinBudget: false` as a reason to
fold and regenerate. Calibration and procedure in `docs/diagram-size.md`.

**A PRODUCER/CONSUMER THAT PASSES EVERY CHECK CAN STILL NOT WORK - found by the user 2026-09-26
on the seventh ATM build, and nothing in the toolchain saw it.** The consumer read `User Input`
as a control terminal beside its `Dequeue Element`. A terminal has no inputs, so LabVIEW reads it
when the iteration STARTS, before the dequeue returns: `Enter` verified the text from BEFORE the
user typed, and the menus never filled. Validation, `execState 1`, 58 Caraya tests - which hand
the handler its input directly - and a `runForMs` start-up snapshot were all green. Three rules
came out of it:

- **A value the consumer needs travels WITH the command**, read in the producer's event frame
  (`Enter=23456`, or a cluster element). `lvai_check_aixml` answers `controlReadBeforeWait` and
  `scripts/aixml_lint.py` `control-read-before-wait` for the shape - a WARNING, because over 739 NI
  exports it fires on 5, all a setting polled once per iteration on purpose (`Stop`, a delay).
- **An event-driven VI is verified by DRIVING an event**: `lvai_run_vi_and_read_values` with
  `runForMs` and `signalsJson`, which fires each control's Value Change through
  `Value (Signaling)` before the snapshot. A start-up snapshot proves start-up. A LATCHED boolean
  cannot be signalled (`Error 1193`), so what it triggers stays with the handler's unit test.
- **Typing counts as activity** where a spec has an inactivity timeout: register the string
  control's own `Value Change` and write `Update While Typing?` = TRUE at start-up - the catalogue
  lists it as read-only and it is writable at run time, measured through an implicit property node.

**Drive a UI VI through `signalsJson`, not through a probe of your own.** Four hand-built probes
lost their reference to the running target within 300 ms (`Error 1026`, then `1055` on its control
references), the target reading `Execution:State` 2 just before - run through the default helper and through
`lvai_run_vi_as_top_level` alike - and a copy of `lvai_run_for_ms.xml` with the signal step added
did not. The discriminator is not established. `docs/cold-build-atm-agents-7.md`.

**A GENERATED TEST VI HAS THE SAME BUDGET - measured 2026-09-26, when the sixth ATM build's
thirteen-case method test came out 4345 x 4084 px with every answer green.** The test generators had
been exempted as "internal"; they measure their test VI now and answer `diagramSize`. About 310 px
of height per case, so plan about THREE cases per test VI and list them all in one runner. And
`lvai_generate_vi` measures on `failedAtStep: execState` too, which is the ROUTINE outcome for a class
method or a caller whose class seed is still a path - it returned before the size step there, so the
VIs the budget matters most for came back unmeasured.

**The worked example is the one to copy.** Six `Property Node`s writing `Disabled`, one per
front-panel object, chained across the middle of a loop, became one call taking a group of controls
and one boolean. The user's correction when the first version filtered the whole panel by label
INSIDE that VI is the part that matters: **a helper that repeats one operation takes an ARRAY and
knows nothing about the application it serves**, or it gets rewritten instead of reused. `Set
Controls Disabled.vi` is the shape - references plus names plus one boolean, no ATM in it anywhere.

**THE CALLER READS ITS OWN PANEL WITH TWO PROPERTY NODES AND AN UNWIRED `reference`.**
`{LV.VI}` `read+Front Panel` -> `{LV.Panel}` `read+Controls[]`, and the `reference` input of the
first is left EMPTY, which means *the VI it sits on*. NI's own exports carry the shape - use it to
read the WHOLE panel. `array{ref{LV.Control}}` and `ref{LV.Control}` are valid AIXML type literals.

**A BOUND CONTROL REFERENCE IS AUTHORABLE, so a GROUP is an array of REFERENCES, not of names - the
user's original design, measured 2026-10-20.** This paragraph said "CANNOT BE AUTHORED, so the group
travels as an array of NAMES" from 2026-09-16, and every agent definition repeated it: it probed
`link=` on a `<Constant>` and an implicit node's missing `reference out`, and never the node that
does it, `<Node _name="VI Server Reference" element="<label>"/>` - recorded as working on grpc on
2026-10-02 in another section, with this one left standing. `Build Array` over such references into
a generic subVI taking `array{ref{LV.Control}}` hid exactly the two controls in the group and left a
third alone (composer suite `t169`/`t170`); a subVI terminal can also be STRICTLY typed,
`ref{LV.WaveformChart}{double}`, on both backends (`t165`/`t166`), and an Invoke Node runs on one
(`t168`). The names route (`Get Controls By Label.vi`) is obsolete: a rename silently dropped a
control out of its group. `docs/control-reference-binding.md`.

**WIDTH FOLLOWS THE LONGEST DEPENDENCY CHAIN; HEIGHT FOLLOWS WHAT SITS IN PARALLEL.** Measured over
three rounds on one main VI: pulling ten parallel nodes into subVIs took the height from 1094 to
880 px and moved the width by 23 px. Then replacing ONE call with two sequential ones put 131 px of
width straight back. So **factoring parallel work buys height**, and width only comes down by making
the chain SHORTER. **That is done by folding a SEQUENTIAL stretch of the chain into ONE new subVI** -
one call where four stages were. This paragraph used to call that "merging sequential subVIs back
together - the opposite of the rule", and it is not the opposite: it is the same rule one level up,
a hierarchy instead of a flat caller. The chain is also calibrated now: one stage renders about
145-185 px on the big diagrams (25 stages 4152 px, 12 stages 2012), so 1920 px is 11-12 stages.
AIXML carries no coordinates, so a long pipeline cannot be wrapped onto a second row - only
shortened. `docs/cold-build-atm-cld.md` section 11, `docs/diagram-size.md`.

**AND A REGENERATION COSTS THE WHOLE SWAP CYCLE, so do not regenerate for a comment.** Rewriting a
generated subVI from AIXML puts its placeholder sockets back and destroys its icon - measured on a
description-only change, which cost `Error 1357`, two `lvai_swap_subvis` calls and an icon reset for
one sentence. Batch documentation changes into a regeneration you are making anyway.

**Everything you write INTO a VI is English by default — descriptions, terminal descriptions and
diagram comments alike. A German request does not imply German text.** Only an explicit wish
("auf Deutsch", "in French") changes it, and then everything in that VI follows it.

This rule already existed and was still broken, which is the part worth keeping: every
`.claude/agents/labview-*.md` states it, and working *directly* — as this session did, because the
Agent tool was not to be used — never reads them. A rule that lives only in an agent definition is
invisible to the route that does not spawn an agent, the same failure mode as a document that is
embedded but never served. Twelve German comments and sixteen German descriptions shipped before the
user asked for English. Control NAMES are a different question: they are the VI's public interface,
so they stay as the caller specified them.

**VALIDATION ACCEPTS THREE FAULTS, and one of them silently changes the diagram.** Measured
2026-09-03 by running one small VI per case: of nine checks an author would assume `ValidateAIXML`
makes, six it makes and three it does not. A **`uid_parent` naming no element** is the damaging
one - LabVIEW places that element on the TOP-LEVEL diagram and reports nothing, so a node meant to
sit inside a For Loop ends up outside it, through validate, convert and a run alike; only a
re-export shows it. A **duplicate `uid`** is silently renumbered, so the export stops matching your
file. A **Ring `value` outside its `values`** passes with `errorCode 0`.

**Two more joined the list on 2026-09-04, both about an enum, both measured on one probe VI.** An
enum `value` that is a **LABEL** (`value="open or create"`) is DISCARDED and written as `0`; an
index **past the last item** is CLAMPED (9 became 4 on a five-item enum). Both answered
`errorCode 0`. The field cost was a `TDMS Open` running as `open` instead of `open or create`,
whose symptom was `Error 7, file not found` - pointing at the path, not the enum. `lvai_check_aixml`
repairs the label case to its index and reports the overshoot without touching it.

**AND A SIXTH, measured 2026-09-14: a non-empty `timestamp` `value` is DISCARDED.** One probe, `type="timestamp" value="3800000000"` on a control and an indicator: the
lint answered `[clean]`, `ConvertAIXMLToVI` answered `errorCode 0` and wrote 4 119 bytes, and the
export read back `value=""` on both. **The damage is not a broken VI - it is a GREEN TEST THAT PINS
NOTHING.** A generated round-trip test authors the written value and the Expected constant in the
same document, so BOTH are discarded, and the assertion then compares empty with empty and passes.
Measured on a real LUnit suite with a control in the same run: the `string` field kept `PT-101` on
both sides, the `timestamp` field came back empty on both. So **a `timestamp` field cannot be
round-trip tested through AIXML-authored constants at all** - test it through a route that sets the
value at run time, or leave it out of the generated suite and say so.

**BOTH CHEAP CHECKERS SEE IT SINCE 2026-09-15** - `lvai_check_aixml` answers `timestampValueDiscarded`
and `scripts/aixml_lint.py` answers `timestamp-value-discarded`, both WARNINGS because LabVIEW accepts
the document. **Deliberately NOT repaired**, unlike every other finding in that checker: there is no
non-empty timestamp literal to correct it to, and emptying the value silently would manufacture the
vacuous test the warning exists to prevent. **And the scope was MEASURED before it was written** - one
probe carrying six constants, converted and exported back: `string`, `path`, `double`, `int32` and
`bool` all KEPT their literal, `timestamp` alone came back empty. The previous day's
`indicatorWithoutValue` had already been scoped too narrowly once by reasoning from a family rather
than from a probe, so "widen it to the types that look similar" was the move not made.
**`lvai_lunit_scaffold_class_tests` also stops writing the test**: a `timestamp` field gets no round
trip and is named under `roundTripsSkipped`. It skips one FILE rather than refusing the call, and the
reason is what each test CLAIMS. A round trip claims `the Write stored it and the Read returned it` -
which a Write that stores nothing satisfies at the default, so there is nothing left. The defaults
test claims the field reads its DEFAULT, which is exactly what a discarded literal leaves behind. The
independence test claims **no OTHER `Write` disturbed this field**, and that is still caught - so it
keeps the field, authors the DEFAULT on both sides instead of the caller's value, and says so in the
assertion's own description. **The first version of this fix left that file alone and called it
honest, and the new lint check promptly flagged two constants in it** - the generated file is the
place a checker earns its keep. `docs/cold-build-alarmgate.md` §3.

`lvai_check_aixml` catches all of these without LabVIEW, `lvai_generate_vi` blocks on the dangling
parent and repairs the rest, and the two raw RPCs report them as `preCheck`. It does NOT check terminal names, types, wiring or cycles - LabVIEW does those well
and a second implementation would drift.

**And `uid="0"` is a SENTINEL, not a number.** The schema's minimum is 0 (a negative uid is refused,
`minInclusive facet value '0'`), it may be REUSED within one file, and LabVIEW assigns the element
its own id. Use it for anything no net and no `uid_parent` references. A uid LabVIEW keeps verbatim
is one above its reserved ceiling; a low one is replaced and logged. What a `uid` is NOT is a wire:
**a wire name is an arbitrary token** - `banana.value` validated and ran - and `<uid>.<terminal>` is
convention only, which is why renumbering a uid need not touch a single net.

**A `<Control>`, AN `<Indicator>` AND A `<Constant>` ALL REQUIRE `value` - and a missing one costs
the WHOLE DOCUMENT, silently as far as every cheap check is concerned.** Measured 2026-09-14 on two documents:
without `value` the converter answers `Error -2628, An error occurred while parsing the document`
and writes NOTHING; adding `value=""` / `value="0"` / `value="[false,0,]"` and changing nothing else
converts clean. The file is well-formed XML - a parser accepts it - so `-2628` means **a schema-
required attribute is missing**, not that the XML is malformed. And inside `lvai_add_class_method`
the step BEFORE it points elsewhere: the validate refusal is classified `classWireStrictness` and
converted through on purpose, so the real fault surfaces one step later wearing a parser's message.

**BOTH CHEAP CHECKERS SEE IT NOW** - `lvai_check_aixml` answers `indicatorWithoutValue` as an ERROR
and `fix: true` writes the type's own literal, `scripts/aixml_lint.py` answers `indicator-no-value`.
They were both silent when this was measured, which is what made it cost a diagnosis.

**THE CHECK WAS SCOPED TO `Indicator` FOR A DAY, AND THE SCOPE WAS WRONG.** It said so honestly -
in the failing documents every Control happened to carry a `value`, so this file recorded the
Control case as untested and told the next reader to *"widen it when someone probes it, not
before"*. Probed 2026-09-15, with a control arm because a probe that detects nothing proves
nothing, on three one-element documents differing in nothing but the attribute:

| document | result |
|---|---|
| `<Control>` with no `value` | **`Error -2628`, 0 bytes** |
| `<Constant>` with no `value` | **`Error -2628`, 0 bytes** |
| the same `<Control>` with `value="0"` | `errorCode 0`, 3 968 bytes |

So all three element kinds that carry `value` require it, and the narrow rule was letting two
thirds of the fault through. **The lesson is not that the restriction was dishonest - it was
exactly right about what had been measured.** What was missing is that nobody spent the three
minutes the probe actually costs. **When a rule documents its own untested edge, that edge is a
cheap experiment, not a permanent caveat.**

**The REPAIR stayed narrower than the check, deliberately.** `fix: true` writes the literal for a
`Control` and an `Indicator`, whose value IS a default state the type decides - and leaves a
`Constant` alone, naming it, because there the literal is the DATA. An author who omitted it may
have meant `42`, and writing `0` turns a document that refuses to convert into one that converts
and computes the wrong answer, which is strictly worse than the refusal it replaces. Same rule as
`timestampValueDiscarded`: report where the right value is unknowable, repair only where the type
already decides it. `docs/cold-build-datalogger.md` §2.

**AND THE RULE IS NOT THREE ATTRIBUTES - THE SCHEMA IS CLOSED, AND `ValidateAIXML` NAMES EVERY
BREACH WHILE `ConvertAIXMLToVI` NAMES NONE.** `docs/cold-build-shakerrig.md` §2 added `outputs` on a
`<Control>` and `inputs` on an `<Indicator>` as required even when the terminal is UNWIRED - the
spelling for that case is `outputs="value:"`, the attribute present and the net empty. Widened
2026-09-15 over eight one-element probes: `<Constant>` needs `outputs` too, and **an attribute the
schema does not DECLARE costs the whole document wherever it appears** - `foo="bar"` on an otherwise
legal `<Control>`, or `<FreeLabel text=…>` in place of `comment=`, are each `-2628` with 0 bytes
written. So a missing attribute and a misspelt one are one fault, not two.

**The practical half: every `-2628` names its own cause on the VALIDATE path.** Measured on the same
files, 5-8 ms each - `lvai_validate_aixml` returns an `Errors:` block giving the attribute, the line
and the column (`missing required attribute 'outputs'`, `attribute 'text' is not declared for
element 'FreeLabel'`), and `lvai_convert_aixml_to_vi` returns the identical error code with that
block ABSENT. A `-2628` is therefore a mystery only to whoever converted without validating - which
is a real route, because `lvai_add_class_method` converts without validating on purpose.

**BOTH CHEAP CHECKERS SEE THE MISSING ATTRIBUTE NOW, AND NEITHER LOOKS FOR AN UNDECLARED ONE.**
`lvai_check_aixml` answers `terminalWithoutNetAttribute` as an ERROR and `fix: true` writes the
spelling - the empty net where nothing reads the terminal, the real net where exactly one thing
does, and NOTHING where several do, because there the document does not decide it.
`scripts/aixml_lint.py` answers `terminal-no-net-attribute`. The undeclared half is deliberately
left to `ValidateAIXML`: catching it cheaply would need a copy of NI's attribute list per element,
and a list one entry short REFUSES A WORKING DOCUMENT - worse than the silence it replaces, and not
something to guess at when the real schema answers in 6 ms. `lvai_convert_aixml_to_vi` now says so
itself, in a `schemaHint` that appears only on `-2628`. That gap was queued after ShakerRig and the
NEXT build re-derived the rule from scratch the same afternoon, which is the argument for not
queueing this kind of thing. `docs/cold-build-conveyorrig.md` §2.

**Author AIXML by writing the file directly.** Passing it through a shell or a string literal eats
the `\3A` and `\5C` escapes, and the failure arrives disguised as an XML parse error.

**AND PUT NO XML COMMENT IN IT — A COMMENT BEFORE `<VI>` COSTS YOU THE WHOLE DIAGRAM, SILENTLY.**
Measured 2026-09-11 as a clean A/B over one document: with the leading `<?xml … ?>` declaration only
it came out **10 141 bytes**, full diagram, every event frame registered; with a leading **comment**
only, **3 168 bytes and an empty block diagram** — `errorCode 0` both times, nothing in any answer.
The declaration is harmless. A comment between children of `<VI>` is the *loud* case, `Error 42,
Generic error`, which `docs/aixml-reference.md` has wrestled with since 2026-08-13.

**That row could not find the discriminator because it was watching the wrong operation.** Its
counter-example was `scripts/aixml-skeletons/accumulate-across-a-loop.xml`, which "still validates
`errorCode 0` carrying two comments" — and converting it produced an empty 3 172-byte VI, with its
own header recording that size as proof of success. **Validation is not conversion**, and a byte
count copied from a passing run is not a test. Stripping both comments took it to a real 13 916-byte
VI. Both skeletons now keep their prose in a sibling `.md`; the cheap tell in the field is the
size, because a VI of about 3 170 bytes is empty whatever it was meant to hold.

**A PROCESSING INSTRUCTION BEFORE `<VI>` EMPTIES THE VI THE SAME WAY, and nothing INSIDE `<VI>`
may be unknown - measured 2026-10-14 while probing a front-panel extension of AIXML.** NI's
validator is Xerces with a CLOSED content model: an unknown element or attribute is `-2628`
naming it, and a foreign XML namespace does not open the schema. A PI inside `<VI>` is
`Error 42`. Only what sits AFTER `</VI>` - a PI or a comment - is ignored, the VI identical to
one without it. So an AIXML extension reaches NI's service only if our server STRIPS it first;
the composer refuses an unknown element by name. `docs/aixml-frontpanel-extension.md`.

## Which interface to reach for

**The `lvai_*` RPCs are the normal way in. The VI Server route is the exception.** A generated
helper VI driving property and invoke nodes can reach things no RPC exposes — that is how the icon
tool works, and `docs/lvai-internal-vis.tsv` maps what else is down there. Use it only when a
capability you actually need has no RPC, and say in your report which route you took and why the
official one was not enough.

The reason is shelf life, not purity. The RPCs are a contract; the back door is a measurement.
In one session it broke twice on names that turned out to be display text rather than scripting
identifiers (`Set Control Value [Variant]` is really `Ctrl Val.Set`), and an addon update can
invalidate the whole map. Before building a helper, check the table in "Where the knowledge lives"
and the tool list — several capabilities that look missing are already shipped.

**There is a THIRD interface, and for editing existing code it is the majority one.** The `pylv_*`
tools read and rewrite a VI's binary form through a bundled pylabview, with no LabVIEW running and
no Python installed. They do not replace AIXML and the dependency runs one way — every primitive
name and terminal role they annotate with was harvested by joining against AIXML exports, and
pylabview cannot author a VI from nothing. **AIXML creates and names; pylabview edits and reads.**

**Which one, decided by measurement rather than habit:**

| what you are doing | route |
|---|---|
| create a NEW VI | **AIXML only.** pylabview has no empty starting point |
| edit an EXISTING VI | **call `pylv_route` first.** It answers `route` + `routeReason` with the evidence |
| read a VI when the gRPC service is up | AIXML — 37× smaller, so it costs less context |
| read a VI with no LabVIEW, no licence, in CI | pylabview — the only route |
| a `.ctl`, an icon, layout, decorations | pylabview. NI's list puts `.ctl` outside the generator entirely |
| a class, its private data, an accessor | **neither — call NI's OWN provider VIs**, see below |
| a DQMH module, or anything a vendor toolkit under `project\` scripts | **neither — VI Server BY PATH**, see below |

**THE AIXML TOOLS HAVE TWO BACKENDS SINCE 2026-10-10 - NI's gRPC service and our own pylabview
composer - and the user's choice was to keep BOTH and switch, not replace.** `lvai_validate_aixml`,
`lvai_convert_aixml_to_vi`, `lvai_convert_vi_to_aixml`, `lvai_generate_vi` and `lvai_generate_vis`
take `backend`; without it the server default applies (`--aixml-backend`, then
`LABVIEWMCP_AIXML_BACKEND`, then **`"aixmlBackend"` in `%USERPROFILE%\.labviewmcp\settings.json`** -
the user's place to choose since 2026-10-13, created on the first start with every value explained
in it, `grpc`, `pylabview` or `auto` - then `grpc`), and **only to a tool the client itself called** - the
forty-odd internal callers (class tools, test generators, graft) depend on what only NI's
converter does, so they stay on `grpc`. Every answer names `backend` and `backendSource`. On
`pylabview` a validation is a scratch COMPOSE, not NI's wiring check. **What needs a RUNNING
LabVIEW goes over its ActiveX server instead of Nigel** (`Infra/LabViewCom.cs`, since the same
day): executability, `lvai_run_vi_and_read_values`, the diagram render - and `lvai_exec_state` and
that run tool take `backend` too. ActiveX ATTACHES ONLY, never starts LabVIEW (one started by COM
quits when the call ends and leaves an invisible dialog), never runs a broken VI, and runs with a
deadline and an Abort; it has no Value (Signaling) - `signalsJson` runs the timed helper COMPOSED and run over
ActiveX since 2026-10-15 - and no linker-error property - `lvai_exec_state`
names them anyway, through its own helper composed and run over ActiveX (2026-10-12). Measured against NI's
helpers: the same states, 11 of 11 runs right, 0.02 s per state read. The pane is read from the
FILE by `pylv-conpane.py`, matching NI's probe. **The server's own HELPER VIs are NOT yet on this
route**: measured over the `scripts` documents, the composer builds 9 with the parts as committed and
31 with parts harvested from the NI-built helpers - one property, `Application` on `{LV.Project}`,
blocked 28 - 39 of 82 after the repairs, 70 after the typedef and control-reference work, and
**78 of 82 - all executable, 12 of 12 output-identical to NI's, every helper a tool runs and the
user-event skeleton - after the remaining blockers**, recorded in FINDINGS §7a, with the composer's
own suite at 147 of 148 cases (`VI Activation` fires only when the panel window becomes the desktop's ACTIVE window - `t136` passes since 2026-10-21, its case posting `activate` through `lv-com.ps1`, which brings the panel to the front) - control references as event sources, frames handling several events,
static mouse events, the events only a graph has and filter events with their Event Filter Node
included (a filter frame WITHOUT that node is broken, so the composer adds one; several filter events
share a frame only where LabVIEW's own load accepts it - the same event, or identical data and
reference class - and the rest is refused by name), the VI's own
Panel Close? and Key Down? FIRED FOR REAL by a window message to the panel; a control's Key Down?
composes and fires, but nothing that needs a control's KEY FOCUS is reproducible from a message -
it follows the desktop's active window. The application's events and the notify key events came
from a pylabview scan of LabVIEW's OWN VIs (`resource\`), where NI's cached exports had none -
**when the examples have no instance of a construct, scan the installation before guessing a
number**: the guessed Key Up number came back from NI's exporter as Panel Close. **An XControl
FACADE composes** when its `_name` is `<X>.xctl:<Facade>.vi`, the XControl events with it - but
AIXML has no terminal for an Event Structure's TIMEOUT, so a facade returns only if every XControl
event's frame ends its loop: NI's facade composed as exported waited for ever and the XControl's
method answered 0 where NI's answers 212, which only a run with the HOST's panel open showed. And a
loaded XControl is served from memory for ANY path with its qualified name - `lv-com.ps1` says
`SERVED FROM` now. **Menu references compose too**, between primitives and out of a Shortcut Menu
Activation? frame's event data, the latter run with a real right-click - LabVIEW's popup menu is
its own window class `LVMenuWnd`. **A library member called by its bare name is linked under its
FULL qualified name** (the callee's `LIBN`): bare, LabVIEW relinked the call on load and the repair
of OTHER wires failed (`Bad edge`, `Cannot find terminal hotpoint`). `LinkSaveFlag 2` hid that on
one fixture and KILLED LabVIEW on an ordinary call - a fix tried on one fixture is not a fix until
the suite ran. And a DWarn check on a file LabVIEW already loaded once sees nothing: the second load
comes from its compiled-object cache. **The composer writes REAL wire geometry**: a terminal
attaches at the centre of its rectangle (27 232 wires of LabVIEW's own examples, per-primitive
offsets learned), and its layout no longer puts a node behind its source, so LabVIEW's load-time
wire repairs fell from 362 to 96 over 20 VIs - the noise that used to fill its log and blind the
insanity check. **Fan-outs too, down to 28, and to 12 with LabVIEW's own `termHotPoint` per DCO**: a wire of three or more ends is a depth-first TREE in
the heap, written as a comb only where every end's hotpoint is EXACT - learned from LabVIEW's own
fan-outs, NI's examples plus the suite composed with generic tables and saved by LabVIEW, the only
corpus with a loop's `i` or a dynamic event terminal in one; constants follow a calibration, since
LabVIEW sizes its own to their text. **THE WHOLE CLD ATM EXAM WENT THROUGH THE COMPOSER on
2026-10-11** - 21 application VIs, 18 Caraya test VIs and two runners, all composed and run over
ActiveX, 83 assertions green, in about an hour with agents, `C:\Temp\ATM_Pylab`. The gaps it
found were closed that night - comments, descriptions, a bare name resolving NI's namesake first,
`Label.Text` on a control, queue and file refnum wires, a property tabled under its short name,
wide fan-outs, constants stacked into one tall column, five unnamed terminals - and a queue
refnum as a subVI terminal the next night (`ref{Queue}{string}`, a container like an array),
typed control refnums (`ref{LV.String}`: the TYPE is the plain class refnum, only the panel
object nests one of the control's class - and since 2026-10-20 the STRICTLY typed
`ref{LV.WaveformChart}{double}` too, whose TYPE does nest the data type; NI's Control
References example composes whole, subVI included), notifier wires and `Update While Typing?` - whose row
came from LabVIEW's own VIs through a pylabview scan of `resource\` (`scan_props.py`), because a
row from NI's build of our own AIXML is not committed; FINDINGS §7a.
**No `.ctl` link
is needed for a typedef - NI's converter writes none either**; what broke the typedef helpers was the typedef's
inner type ids, copied from the donor VI unresolved, and the FATAL aborts once blamed on typedefs
were a subVI input and output with one label sharing a terminal and two terminals on one `conIdx`. **A CLASS,
AN INTERFACE AND THEIR CARAYA TESTS BUILD END TO END WITHOUT NI's SERVICE since 2026-10-11** -
`lvai_create_interface`, `_create_class`, `_add_class_method`, `_create_accessors`,
`_generate_class_test`, `_generate_method_test`, the runner and the run, with `LABVIEW_GRPC_PORT`
dead so any hidden NI call would have failed: 5 of 5 green, every VI executable, a negative control
failing on demand, **120 s against 111 s for the same build over grpc**. A route tool given
`backend` hands it to every inner call (`AixmlBackend.Inherited`). **And the test generators call
the class DIRECTLY there too, with NOTHING OPENED** - the composer finds a class member by FILE and
writes the dynamic-dispatch call (`dynIUse`, `VIPI`/`DyOM`) and the class constant (`FPPI`/`DDPI`)
itself, which pylabview could only read after a patch for LabVIEW 2026's 8 extra link-cache bytes
(`tools/pylabview/patches/patches.json`). Before that they took the socket route and the same build
took 172 s. A class constant's flattened name is padded to 4 - `Rectangle.lvclass` hid it, the
`Box` fixture showed it. Those harvested parts needed `LABVIEWMCP_AIXML_PARTS` until they shipped in
`scripts\aixml-pylabview\parts` (below); the variable now only OVERRIDES the parts the server
hands the composer (`--parts`), while the composer's own tables - hotpoints, event codes, names -
always come from the `parts\` beside its code (`lvheap.own_parts`). Run answers over ActiveX carry LabVIEW's flattened XML now, so a parser
written for the gRPC shape reads both. **EVERYTHING THE BACKEND NEEDS SHIPS SINCE 2026-10-12 -
the user's decision that a ZIP user needs nothing from `experiments\`.** Code, name tables and all
4 432 parts live in `scripts\aixml-pylabview` (1 253 until 2026-10-13, when the cache, the Project
Providers, `wizard\ZE_Links` and NI donors were harvested in - FINDINGS §7b; a part cut from an
IMPLICIT invoke node killed LabVIEW on load, so none is cut or composed any more), the helper parts NI's converter built from our own
AIXML included (80 of 83 helper documents compose and all 80 load executable; the other three are
LUnit templates the tool fills first). A part's provenance names `<labview>\…` or a bare file name,
never a workstation path - `lvheap.portable_source`, also at every harvest, and a test fails on an
absolute path. `experiments\` keeps the measurement scripts, the suite and FINDINGS, which import
the code from its new place. **A LabVIEW OLDER THAN 2026 in use makes `pylabview` the default** (the
user's rule of 2026-10-12, below an explicit call, flag or variable) - even 2025, which has NI's
service - **and the composer WRITES THE FILE AS THAT RELEASE, set at compose time, the parts
untouched.** Measured on the user's LabVIEW 2025 station the same day: every composed VI was
`Error 1125, File version is later than the current LabVIEW version`, because each inherits the
skeleton's 2026 stamps. `aixml2vi.py --lv-version N` (the server passes it for LabVIEW 2020 and
later) rewrites `LVSR`, `vers` and the variants' version word in the composed bundle, and
pylabview then writes that release's records - checked against a VI LabVIEW 2025 saved. Two
defects only that stamp showed: the password salt named the skeleton's type 2 instead of the
pane's (`VI password tampered`), and the 8 class-link bytes the pylabview patch wrote from 26 on
exist since LabVIEW 2020 (`data structure corrupt`). LabVIEW 2026 loads the suite composed as
2020-2025 files; a load in LabVIEW 2025 itself is the user's test. `docs/aixml-backends.md`.

**THERE IS A FIFTH DOOR AND IT IS NAILED SHUT: `lvai_apply_aixml_to_vi` IS NOT CALLED. EVER —
unless the user asks for it by name, in that session.** The user's standing instruction of
2026-09-16, and it is a rule about *not spending turns*, not a claim anybody still needs to
establish: §14 of `lvai_aixml_reference` is four pages of ruled-out variables, and every one of
them cost a session. The RPC is real and surgical for NI's own assistant and gated on a per-VI
attachment bound to the CALLER, which no third-party client can obtain.

**And the refusal went SILENT, which is why this is a rule in CLAUDE.md rather than a footnote.**
Measured 2026-09-16 on one copy of one VI, two arms — closed, then open in the IDE — it answers
**`errorCode 0` with an empty `errorMessage` and changes nothing**; the AIXML export is identical
on both sides. Through 2026-09-11 it answered `Error 42`, which announced itself. So every piece
of advice of the shape "try it first, it costs one round trip" now resolves to *report a VI as
surgically patched when the file was never touched* — `.claude/agents/labview-vi-editor.md` Phase 6
said exactly that, and it has been removed rather than qualified, along with the tool from that
agent's list and from `labview-vi-generator`'s.

**The consequence for the work, which is the part that bites: AN EDIT IS A FULL REGENERATION, so a
VI whose EXISTING FRONT PANEL must survive cannot be edited at all.** Layout, decorations, custom
control styling and the icon are re-decided by LabVIEW every time. Where that panel is the point —
a customer's supplied panel, an exam template, anything with artwork — **say so and let the user
choose the route**; do not go hunting for a way in, and do not quietly regenerate and list the loss
afterwards. The only other doors are VI Server diagram scripting and a rebuild of the panel, and
both are the user's call, not yours.

**THE SCRIPTING DOOR IS MEASURED NOW, AND IT OPENS - 2026-09-30, on the Car Wash exam template.**
This paragraph said "(unmeasured here)" until then. A generated SCAFFOLD's diagram goes into a copy
of the supplied VI through `{LV.TopLevelDiagram}` `Select All` / `Copy Selection` / `Paste`; each
pasted duplicate control (`Start 2`, ...) is then swapped for the supplied one - its terminal
`Move`d into place, the duplicate deleted, the recorded `{LV.Wire}` `Terminals[]` ends reconnected
with `Connect Wire` - and `{LV.VI}` `BD.Remove Bad Wires` clears the loose ends the deletes leave,
without which the VI is eBad. Result: `execState 1`, every panel terminal feeding the sink it fed in
the scaffold, typedef bindings kept, the first state running correctly, and a front panel render
**byte-identical** to the untouched template, for about 0.6 s of LabVIEW. **`lvai_graft_diagram`
does it in one call since the same day** - accepted over raw stdio at 6.4 s end to end, `ok: true`,
with a live refusal as control - and `labview-vi-generator` / `labview-vi-editor` use it (their
Phase 6g) for a supplied VI whose diagram is EMPTY. A diagram that already holds code is refused
unless `replaceDiagram` is true - then the output copy's diagram is emptied first (every terminal
moved to the top level, then every node, wire and decoration deleted), measured 2026-10-02 on NI's
Display a URL example with every control kept; the old code is DISCARDED in the output, so a
panel whose existing code must survive still has no route. It uses the SYSTEM CLIPBOARD: the
orchestrator grafts, one at a time, never parallel agents. `docs/keep-supplied-front-panel.md`.

**A BOUND CONTROL REFERENCE IS AUTHORABLE - `<Node _name="VI Server Reference" element="<label>"
outputs="<label>:<net>"/>`, measured 2026-10-02 - BUT NOT TO A WEB BROWSER CONTROL, because AIXML
has no Web Browser control: it writes one as a `string`.** A field report took the silence of
`lvai_aixml_reference` on references for "not supported"; it now has a section. A `{LV.WebBrowser}`
node bound through `link=` or a `VI Server Reference` is `Invalid method` at validate and eBad
after convert. Author against a `ref{LV.WebBrowser}` STAND-IN control (a valid type literal; an
unlinked `{LV.WebBrowser}` node on it runs), graft into the panel holding the real control, then
**`lvai_bind_control_references`** makes the bound reference with `{LV.Control}` `Create Control
Ref`. That method answers **`Error 53` on a Web Browser control whose panel is CLOSED**, and on a
freshly started LabVIEW also for a moment after `FP.Open` - the tool opens the panel and retries.
The same holds at run time for `Execute JavaScript`: panel open in the running instance, and poll
rather than call once. An unwired `reference` on a `{LV.VI}` node is `This VI`; `element="This VI"`
is refused. `docs/keep-supplied-front-panel.md` §6g.

**ACCEPTED IN A FRESH SESSION THROUGH `labview-vi-generator`, and its four gaps are closed.** The
poll is NOT an Event Structure Timeout frame (no terminal in AIXML) but a second loop paced by
`Wait on Notification` - `scripts/aixml-skeletons/web-browser-title-poll.xml`. A program that opens
its own panel leaves it open after a run and the VI stays in memory (`Error 1357` on the next
convert), so **`lvai_run_vi_and_read_values` closes such a panel afterwards** (`closePanelAfterRun`,
default true), measured as an A/B. **Render a GRAFTED VI and read its comment** - one that rendered
whole in the scaffold came out clipped after the graft. And on a supplied panel: no `error in`, an
`error out` indicator only when new controls are allowed, otherwise ask - an unwired error output
raises the automatic error dialog, a modal that stops the gRPC service.

**A SECOND ACCEPTANCE on NI's `Navigation History Methods.vi` held too** - one stand-in fed five
`{LV.WebBrowser}` method nodes, one bind reconnected both loops, Back/Forward titles correct - and
named five guidance gaps, now in both agents' Phase 6g. The one that changes a deliverable: **an
event button stays LATCHED in the delivered VI** (read in its own frame it answers TRUE once and
resets, so a TRUE-guarded Case is one click per action); a test that must signal it drives a
SECOND, test-only graft with `switchActionControls`. Switching the deliverable means a human clicks
twice per action behind that guard - Switch When Pressed semantics, not clicked by hand. Also: export a RENAMED copy of the supplied VI (same file name, `Error 1051`), and
re-open a scaffold's project-local subVIs before regenerating it after a graft or a run
(`Error 53`). `docs/keep-supplied-front-panel.md` §6g.

**A THIRD ACCEPTANCE followed that guidance unprompted and found a tool defect, now fixed: a timed
run whose target ENDS ON ITS OWN made the helper's `Abort VI` answer `Error 1000`, reported as
`helperFailed` beside the real final values.** It is `targetEndedBeforeAbort: true` now, and only
such a run's `error out` is a result - an aborted snapshot shows the indicator's default. A start-up
action on a supplied control reads it through a bound reference (`ref{LV.String}` stand-in, same
bind call), never a Local Variable the graft would leave bound to the deleted duplicate. **A FOURTH
ACCEPTANCE, NI's `Display a URL.vi` with its start-up load, failed no tool**: the value reaches the
browser by writing it back with `write+Value (Signaling)`, which fires the control's own frame, and
that build's scaffold is now the skeleton - including `(no title)` for a loaded untitled page.
**A FIFTH, on `Navigation History Methods.vi`, showed that immediate start-up signal losing its
navigation 2 of 2**: it fires from the poll loop once the browser first answers now, and the title read
is its own subVI (`web-browser-read-page-title.xml`). The round-3 "Stop not seen" reproduced as a
DELAY after Back/Forward (late at 3-4 s, on time at 6-10 s, cause open); `diagramChain` answers
`atBudget` at exactly 10 stages, which rendered 1977 px; and the graft reopens the project it closed.

**`lvai_convert_aixml_to_vi` ANSWERS `executable` NOW** (`checkExecutable`, on by default): it still
writes what the validator refuses - the route for class methods and loaded subVIs - but a broken
result comes back `ok: false` with a `warning` instead of a clean `errorCode 0`. Internal callers
pass `checkExecutable: false` and keep their own gates.

**GRAFT ONLY THE MAIN GUI - the user's rule of 2026-09-30.** The graft call itself costs seconds,
but the route around it - a scaffold with the panel's own labels, a project, event re-registration,
switch actions - costs minutes, and a subVI's panel carries nothing worth them. So a subVI is
regenerated like any other, unless the user asks to keep that subVI's panel. Since the same day the
graft refuses an UNWIRED scaffold terminal (`scaffoldTerminalUnwired` - it used to surface as a
`1055` misread as "no active project"), puts the plain supplied copy back on ANY failure instead of
leaving a half-graft, and sets latched buttons to Switch When Pressed itself
(`switchActionControls`, verified from the export as `switchActions`).

**There is a FOURTH interface, and it is the right one whenever the artefact is COMPILER OUTPUT.**
The IDE's own project providers live under `resource\Framework\Providers\` and are ordinary VIs, so
a generated helper can call them. Two capabilities already work this way and neither could be built
any other way: `lvai_create_accessors` drives `CLSUIP_CreateNewAccessor.vi`, and `lvai_create_class`
drives `Add Class.lvlib\3AAdd Class to Project (path).vi` plus
`Message Maker.lvlib\3AAdd Member Data to Private Data Control.vi`.

**The rule to take from it: ask whether LabVIEW COMPILES the thing before trying to write it.** A
class private data control looks like a `.ctl` with a cluster in it and is really a type space plus
a data-space layout — `VCTP`, `TM80`, a `TopLevel` map, a DCO record with byte offsets. Building it
from a converted VI produced, for weeks, classes LabVIEW *reported* and its compiler *refused*, and
no answer from the gRPC interface showed it: `lvai_describe_project` says `errorCode 0` for a class
whose private data does not compile. Only the IDE's Error list, and `Execution.State`/`BadDDO` in
the saved file, disagreed. `docs/lvclass-creation.md` §2a has the whole diagnosis.

Two practical notes, both measured: these providers need a project **open and active** — they reach
LabVIEW through `Project\3AActive Project` and answer `Error 1055` otherwise — and LabVIEW **adopts
every VI it has open** when it saves that project, so a run leaves its own helper and carrier listed
in the user's project unless they are stripped afterwards.

**AND THERE IS A FIFTH INTERFACE, for the VIs a VENDOR TOOLKIT ships under `project\`.** DQMH is the
worked example and the lesson generalises to anything installed there. Its scripting VIs —
`Script New Module.vi`, `Script New Event.vi`, `Parse Project for DQMH Modules.vi` — are ordinary
VIs with ordinary connector panes, and they build a forty-file module correctly. But **an AIXML
`Call` cannot reach them: `Error 53, Unsupported SubVI`, in every spelling.** That is not the
library-qualifier trap; a correct qualifier is not the missing piece. Generation resolves a target
by name against what the installation can **find** — `vi.lib`, `user.lib`, `instr.lib`, `LVAddons`
— and `project\Delacor\` is none of those, so no spelling exists that works.

**CORRECTED 2026-10-06: "in every spelling" holds only while the target is NOT LOADED.** Opened
loose first with `lvai_open_file viPaths`, `DQMH New Unit Test.lvlib\3AScript Unit Test.vi` and
three siblings validated, converted, ran, and kept their links on disk - the loaded-VI rule above,
now measured on project-LIBRARY members. **With a project active, open them THROUGH that project** -
loose they answered 53 again, as an A/B (`docs/aixml-call-loaded-vi.md` §9). That makes a generated WRAPPER possible, which calls the
parse and the scripter as subVIs of ONE caller and so keeps `Module Info`'s refnums alive: no
dialog, no latched button, no keystroke. `lvai_dqmh_new_unit_test` is the first such tool, and
`lvai_dqmh_new_event` scripts all four event types that way since the same day (§9c), and eight
more tools cover the rest of Delacor's menu (§9d, §9e). **Delacor's scripters SAVE THE PROJECT as
they go, and LabVIEW answers an unsaved VI there with `Save changes before closing?` - a modal that
stopped two runs for 290 s.** Every scripted DQMH tool therefore refuses to start while anything in
the project folder is unsaved, saves everything it left unsaved afterwards, and runs a dialog watch
that answers that one dialog with `Save - All` (the user's instruction of 2026-10-06).
`docs/dqmh-scripting.md` §9 maps every other DQMH menu function onto the same shape.

**`instr.lib` was missing from that list until 2026-09-07, and its absence read as a much bigger
limit than it is.** Measured on `Agilent 34401.lvlib`, the one real instrument driver on this
station: `Agilent 34401.lvlib\3AInitialize.vi` resolves and answers with a **wiring** complaint
(`required input 'VISA resource name' is not wired`), which is the signature of a target LabVIEW
loaded and read the connector pane of. The bare name does not resolve, because the VI is
library-owned. So a generated VI CAN drive an instrument, and the list saying otherwise was the
only thing suggesting it could not.

**And the qualifier is FLAT — a library's own folders are not part of it.** `Initialize.vi` sits in
that library's `Public\` folder on disk and in its tree, and
`Agilent 34401.lvlib\3APublic\5CInitialize.vi` is `Unsupported SubVI` while the folderless form
works. Worth knowing before hunting for a spelling that does not exist. §9 of
`lvai_aixml_reference` has all three rows.

**`Open VI Reference` takes a PATH and has no such restriction.** So the route is VI Server: open by
path into the **IDE's** application instance (`Project\3AActive Project` → `Application`, the same
hop the class providers need), `Ctrl Val.Set` each input, `Run VI`, `Ctrl Val.Get` each output.
Measured 2026-08-31 end to end: two DQMH modules created, 30 s and 43 s, Delacor's own `error out`
`0` both times. **Values move as VARIANTS and never have to be named** — DQMH's `External Modules`
is an array of six-field clusters, and carrying it from one `Ctrl Val.Get` straight into one
`Ctrl Val.Set` means the helper never spells that type out. That trick is what makes the approach
tractable, and it applies to any refnum- or cluster-heavy vendor API.

Three things worth knowing before trying it on another toolkit. **A menu VI has no connector pane**
— DQMH's `Module\Add New DQMH Module.vi` exports 135 bytes with no terminals at all, because the
Tools-menu entry points are dialog launchers; the scriptable code sits beside them in `_DQMH *\`,
and `lvai_vi_terminals` separates the two in one call. **The source may be locked**, as all of
DQMH's is, so connector panes are the entire contract and the usual "export a VI that already calls
it and copy the shape" does not work. And **an enum-looking input may be a bare index**: DQMH's
`Module Type` is a `uint16` with no enum strings, whose meaning comes from a *runtime* catalogue
that differs per station because module types are pluggable — so read the catalogue and match by
name, never carry an index. `docs/dqmh-scripting.md` has the measurements;
`lvai_dqmh_new_module` creates a module in one call since 2026-10-06 - a static wrapper over the
LOADED scripters like the other DQMH tools, matching the type by name (§9f). **It can outlive the
client's 60 s ceiling, so it answers `stillRunning` past 45 s and the SAME call again collects the
answer** (`Infra/ResumableCall.cs`, §9g) - the pattern for any tool whose LabVIEW work can run long.

**AN INTERFACE IS A `.lvclass`, and the same provider pattern creates one.** NI's manual defines it
as "a class without a private data control", there is no `.lvinterface`, and
`Add Interface.lvlib\3AAdd Interface to Project (path).vi` is an exact mirror of the class provider
with two differences: **no `Parent Class` terminal at all** — an interface inherits only from
interfaces — and the refnum it returns is called `Interface`. `lvai_create_interface` drives it;
`lvai_create_class`'s `parentInterfaces` wires the terminal that was hardcoded to an empty array
until 2026-08-31, which is why multiple inheritance was unreachable through the tool while LabVIEW
had always accepted it.

Three things about interfaces that cost a session each, all in `docs/lvclass-interfaces.md`:

- **The link is only settable AT CREATION TIME.** NI's after-the-fact provider is a modal dialog, and
  a modal stops the whole gRPC service. A class that should implement an interface must be *created*
  with it — the remedy for getting it wrong is delete and rebuild, before the accessors.
- **An interface link and a parent-class link are the SAME item type.** Both are
  `<Item Type="Parent">` in `Parent Libraries`, so `Ancestors` mixes them and its **order** used to
  decide what `inheritsFrom` reported. Check parents by MEMBERSHIP, never by "is it first".
  **THE ITEM CARRIES A `URL`, AND THAT SETTLES THE KIND — measured 2026-09-15, 432 of 432 on this
  station.** Open it and read its own `IsInterface`: this file said "the only way to tell them apart
  is to open each" for fifteen days and nobody did, while **46 of the 437 classes here reported a
  NON-CLASS as their parent** — NI's own `Caller A.lvclass` naming `Abstraction` where its base is
  `Actor`, `Flathead.lvclass` naming the `Lever` interface where its base is `Rotating Tool`. The
  trap that made it look closed is that **the URL is relative to the `.lvclass` ITSELF, treated as a
  directory** — a sibling is `../../Name/Name.lvclass`, and NI writes one
  `../../Serial/Serial.lvclass/Serial.lvclass` with the extension twice, because a member is
  addressed as `Serial.lvclass/Member.vi`. Against the FOLDER every relative link is not-found,
  which reads exactly like "the URL is not usable"; the first probe run concluded that. Swept after
  the fix: 449 links, 449 resolved, 400 class and 49 interface. `lvai_describe_class` now answers
  `parentLinks` with a kind each and an `inheritsFrom` that is **never an interface**;
  `lvai_create_class` adds `interfacesImplemented` read from the FILE beside `interfacesLinked`
  counted from the request. An unopenable link is still NAMED, because `LabVIEW Object` over a
  parent the file lists would hide a real one, and `parentKindsAreComplete` marks it — **that flag
  is the whole difference from the field it replaces, which was also a guess and did not say so.**
  `docs/cold-build-valverig.md` §3.
- **A class must override EVERY method its interface declares** — measured with the flag set *and*
  cleared, both `Error 1003`. So `1073741824` on an interface member is behaviour-neutral and this
  test cannot show what it means; isolating it needs an ordinary class as parent. Do not repeat the
  claim that it is the require-override flag.

**INTERFACE METHODS ARE SCRIPTABLE, and `lvai_add_class_method` is the tool** — this clause said the
opposite until 2026-09-07 and cost an agent a hand-built duplicate of a tool that already worked.
The tool does not inspect `NI.LVClass.IsInterface` and has no reason to: an interface is a
`.lvclass`, so `LVClass.Open`, `AddItemFromMemory`, `{LV.Control}` `Replace` and `SetWireRule` all
behave the same on one. Measured over five VIs on `IVehicle.lvclass` — two interface members, three
overrides, `error out = 0` at every stage, no restart.

**Copy NI's shape, which is TWO kinds of member, not one.** Measured on `Basic Interfaces`:
`Lever.lvclass:Multiply Force.vi` has `Lever in` **`dynamic`** — the contract every implementing
class must override — while `Lever.lvclass:Pry.vi` has it **`required`** and carries a `Pryable in`,
an object of a *different* interface, on the same pane. So an interface ships concrete methods too,
and a terminal on one may be typed on another class: write it as
`{"terminal":"Engine in","class":"…\Engine.lvclass"}` rather than a bare name. Both of those were
gaps in the tool until 2026-09-07 — a static member was refused outright, with a unit test passing
the whole time because it stopped at the argument parse.

**And do NOT read `NI.ClassItem.Flags` to tell dispatch from static.** Four sessions have tried.
Measured on this pair: the dynamic member reads `0`, the static one reads `1073741832`, neither
carries the static bit `0x1000000`, and LabVIEW wrote both itself. `connection=` from
`lvai_vi_terminals` is the answer — or out of a batch `lvai_convert_vis_to_aixml`, which settles a
whole class in one call for the price of the one `grep` this replaces.

**The fourth attempt was OURS, and it shipped in three documents, an agent and a code comment.**
Measured 2026-09-15: a generated interface override reads **`33554432`** (`0x2000000`) against `0`
on all sixteen accessors of the same two classes — a THIRD value, where
`.claude/agents/labview-class-generator.md` Phase 4 printed a table of two (`0` dynamic,
`16777216` static) and told the reader to grep for it. So the agent's own verification step
classified a correct dynamic override as neither, while Phase 2 of the same file said not to read
the flag at all — **a definition that contradicts itself is worse than either half.** The observed
value space is `0`, `8`, `11`, `16777216`, `33554432`, `1073741824`, `1073741832`, every one written
by LabVIEW; it is not a dispatch field at any of them. `docs/lvclass-interfaces.md` had recorded
`33554432` as "unexplained, no observed consequence" **fifteen days earlier and nothing changed** —
same shape as `dwarnCount` being halved by hand in prose while the counter kept lying. **When a
measurement contradicts a table, fix the table**, and check whether the claim also sits in code: it
did, as `DispatchFlagsOnDisk`'s comment. That one needed no behaviour change — the function returns
raw counts and asserts nothing, which is exactly right for a value nobody has decoded, and only the
comment above it drew the conclusion. `docs/cold-build-weighbridge.md` §3.

**AN INTERFACE IS FINISHED — `.lvclass` AND EVERY METHOD — BEFORE THE FIRST CLASS THAT IMPLEMENTS
IT.** Being scriptable is not the same as being schedulable anywhere, and the ordering is the
user's correction of 2026-09-07: a four-class build created the interface early and added its two
members only after the classes *and* their accessors existed. Two reasons it has to be one step.
`lvai_create_class` takes the interface list as a **creation-time** input with no scriptable way to
add a link afterwards — NI's after-the-fact provider is a modal dialog, which stops the whole gRPC
service. And **a declared method breaks every implementing class until that class's override
exists**, measured with the require-override flag both set and cleared. So the method list is part
of the contract a class is created against: finish it, then create the implementers, then write
their overrides. `.claude/agents/labview-class-generator.md` Phase 1b.
**AND THE LIBRARY MUST EXIST BEFORE THE MESSAGES - measured 2026-09-18 with a clean A/B.** Adding
an actor class to a `.lvlib` AFTER its message classes were built leaves **EVERY `Do.vi` `eBad`**:
library membership rewrites the class's qualified name to `ComputerMaus.lvlib:ComputerMaus.lvclass`,
and `Do.vi` is the VI that CALLS the actor method. **The discriminator is which half survives** -
`Do.vi` reads `execState 0` while `Send <Method>.vi`, which only enqueues, stays at `1`. Nothing else
reported it: `lvai_add_to_library` answered `ok` with `verify.items` complete, the `.lvlib` re-read
clean, and `lvai_describe_vi` showed the message's own qualified name ALREADY updated - so the relink
did reach the message class and still left the call broken. **`lvai_exec_state` was the only thing
that saw it**, exactly as that tool's own closing note warns.

**So the order is: class -> methods -> LIBRARY -> messages.** Retrofitting a library onto an actor
that already has messages means DELETING the message classes and rebuilding them - the A/B is clean,
`execState 0` before and `1` after with nothing else changed, verified twice - and loading the
hierarchy does not repair it. **Remove the library's `<Item>` entry BEFORE deleting the files**: a
`.lvlib` naming a file that is not there opens LabVIEW's modal search dialog on load, and a modal
stops the whole gRPC service. LabVIEW does swap the `.lvproj` entry from the loose class to the
library by itself, on its own save; it does NOT list a message class at all.
`docs/labview-actor-framework.md` section 16.

**AND `<VI>` REQUIRES A `description` ATTRIBUTE, which neither cheap checker knows.** Measured the
same day: `scripts/aixml_lint.py` answered `[clean]` for a document `ValidateAIXML` then refused with
`Error -2628 ... Line 2, Column 41, Message: missing required attribute 'description'`. Both checkers
cover the missing-required case for `Control`, `Indicator` and `Constant` and neither covers `VI`
itself. The validate path named it exactly, so this costs one round trip rather than a diagnosis -
which is the argument for authoring with a description rather than for widening the lint in a hurry.


**`lvai_add_class_method` VALIDATES the AIXML now, and classifies the verdict rather than skipping
it.** It converted blind because the validator is genuinely stricter for a class wire — and that
also skipped every ORDINARY wiring fault. Measured 2026-09-07: three overrides came back
`ok: true`, `terminalsRetyped: 2`, `verifiedOnDisk: true`, then answered **`Error 1003`** when run,
with the describe, the export and the `udClassDDO` count all green; the skipped validate named the
fault in 75 ms. A refusal mentioning `.lvclass`, `UDClassInst` or `LabVIEW Object` is the documented
strictness and converts anyway; anything else stops. `validateFirst: false` restores the old
behaviour, and needing it is worth reporting.

**Re-running over an existing member is safe now** (`memberAlreadyExisted`) — and getting there
needed TWO codes, not one. `AddItemFromMemory` used to send its refusal down the chain and skip
`SetWireRule` and both saves, discarding the retype while the freshly converted diagram was already
on disk: the member ended up *worse* than before the call. The first fix filtered `56002` and did
**nothing for the common case**, because a plain re-run answers **`1004`** — measured 2026-09-07,
`member already existed: 0` and all three saves still inheriting the error. So both are tolerated,
**gated on the `.lvclass` itself already listing the VI**, because `1004` is also what a full path
in the `Name` input produces and those two are opposite verdicts. The class file is plain XML, so
that check costs no LabVIEW. `docs/class-method-tooling.md` §4p.

**The process lesson is the sharper one: A FIX IS NOT VERIFIED BY THE TEST WRITTEN ALONGSIDE IT.**
The 56002-only filter passed its unit test, validated against LabVIEW, and was inert. What found it
was re-running the tool against a member that really existed — reproducing the original failure,
which is the only thing that ever settles it.

**AND "SAFE" WAS TOO STRONG — A RE-RUN DESTROYED THE CLASS, measured and then FIXED 2026-09-14.**
A green class, re-run over ONE existing member: the call answered `ok: true`, `terminalsRetyped`,
`verifiedOnDisk: true`, `memberAlreadyExisted: true`, and afterwards EVERY member was `eBad` **on
disk** — accessors the call never named included — with `privateDataBytes` grown. It survived a
full LabVIEW restart, and the method's own AIXML export was perfect throughout; the suite reported
`Broken`, not `Failed`, which is the tell that nothing ran.

**Reproduced on a minimal fixture and the obvious suspect was WRONG.** One field, two wizard
accessors, one method with no subVI calls: `5454` → one re-run → `5466` and the untouched accessor
`eBad`. A fresh class re-run with **`panePattern: 0`**, which skips the pylabview `conpane` rebuild
entirely, broke identically — so that rebuild is not the cause, and the class does not need to have
been RUN either. What is left is `AddItemFromMemory` answering `1004` for an item the class already
lists. **A flawed arm is worth remembering**: the first `panePattern: 0` run was made against an
already-broken class and showed only that `privateDataBytes` did not grow *further* — the growth
metric is not the corruption metric, and reading it as one gave the opposite conclusion for a turn.

**The tool now DROPS the class's entry first**, in the project-closed window, so a re-run takes the
first-run path — the same `dropExistingMembers` step `lvai_lunit_add_test_method` already had. It
therefore needs `projectPath`: without one the edit would be undone by LabVIEW's own save, so the
re-run is REFUSED (`memberAlreadyListedWithoutProject`), and a class file the remover declines stops
the call (`memberEntryCouldNotBeDropped`) instead of proceeding hopefully. A member a LOADED VI
calls (an override hook) still fails the re-add with 56003 after the drop, so a re-run first asks
the project's instance for its callers and refuses with `memberHasLoadedCallers` (unmeasured;
`docs/af-override-tools.md` §5). Read `privateDataBytes`
before and after anyway — it costs no LabVIEW and nothing else in the chain reports anything.
Repair of an already-damaged class is a rebuild: `lvai_create_accessors` with an explicit
`fromField` DUPLICATES rather than repairs (NI's wizard appends a number; the tool catches that
itself and says so). `docs/cold-build-thermostat.md` §4.

The manual route stays written up in §3 of that document — `Replace` on `.lvclass`,
`AddItemFromMemory`, `SetWireRule` — with its four traps, of which the sharpest is that
**`Controls[]` returns the error clusters FIRST**, so terminals must be found by name and never by
index. **The general lesson: check the tool list before believing a `docs/` sentence about what is
missing.**

**An interface member CANNOT call the parent through `Call Parent Class Method` in AIXML.** The node
name is recognised — the validator does not say "unsupported node type" — but it exposes **no
terminals** for a VI that is not yet a class member, so every wire is refused
(`Object terminal not found for input: Car in`). Membership happens after conversion, so this is
chicken-and-egg with no way round it. An override reads what it needs through the parent's public
accessors instead. Note a *static* call to the parent's method would be wrong anyway: a dynamic
dispatch subVI dispatches on the object, so a child's wire recurses into the child's own override.
**That workaround does NOT apply to Actor Framework lifecycle overrides** (Pre Launch Init, Actor
Core, Stop Core, Handle Error, Handle Last Ack Core): they must call the parent - Actor Core's Call
Parent is the message loop, Stop Core's stops the nested actors - so never build one with
`lvai_add_class_method`. Create them with `lvai_create_override`, which has NI's provider place Call
Parent, and script their bodies with `lvai_af_add_hook` (ported from a colleague's fork on
2026-10-17). `docs/af-override-tools.md`.

**A PRIVATE CLASS MEMBER MUST BE STATIC - measured 2026-10-17.** A private dynamic-dispatch VI is
`eBad` (*"Dynamic dispatch VIs cannot be in private scope"*, linker text `error of type 2000000`)
and so is every caller; a private static member in the same class stayed executable. It is the one
exception to "dynamic dispatch is the default". And setting the scope by editing
`NI.ClassItem.MethodScope` in the `.lvclass` does NOTHING - LabVIEW ignored it through a cold
restart, and a caller outside the class still ran. Through VI Server (`{LV.Project}` `Proj Item
From Ref` -> `{LV.LVClassLibrary}` `Set Source Scope` -> `Save`) LabVIEW writes `NI.LibItem.Scope`
beside it and changes `NI.ClassItem.State`, and only then is the member private.

**CLOSE EVERY REFNUM A PROVIDER HANDS BACK, and treat a leak as a correctness bug rather than an
untidiness.** `Add Class to Project (path).vi` returns a `Class` reference; leaving it open kept the
new class in LabVIEW's **memory past the project close**, so the next run opened a `.lvproj` listing
that class, could not bind the item to the copy already in memory, and created a child class with
**no parent and no error**. One `Close Reference` fixed it: `parent index` went from −1 to 0, and a
two-class, twelve-accessor run that had needed **three LabVIEW restarts needed none**.

The process lesson is bigger than the bug. *"Only a restart fixes it"* was accepted as a diagnosis
for a day and written into a tool, a document and an agent — and it is not a diagnosis, it is a
description of a symptom, because a restart clears every kind of leaked state at once and therefore
identifies none of them. It also produced a model — a "stale project cache" — that a five-minute
controlled test appeared to refute, because with the project closed an edit to the `.lvproj` was
picked up on the next open. **A later cold run showed the stale copy is real after all**: a child
class came back `parent index = -1` while LabVIEW held a project containing only carrier VIs, one
of them from the previous run, so that copy had outlived a `closeProject` that reported success.
Both observations stand; what decides between them is not known. Read `parent index` rather than
trusting either. What is real, and was the grain of truth underneath, is that
`lvai_close_active_project` runs `Save` before `Close` — so an edit made while LabVIEW holds the
project open is destroyed by the close. Edit a project file only while it is closed.

**AND THE RULE IS WIDER THAN THE `.lvproj`, WITH ONE DISCRIMINATOR THAT DECIDES IT: WHO IS
WRITING.** The user's rule of 2026-09-17, and it is the general form of four separate symptoms this
file already records one at a time:

- **WE write the file directly** — `sed`, `Write`, a Python rewrite — and that covers `.lvproj`,
  `.lvclass` and `.lvlib` alike: **the project must be CLOSED.**
- **NI's own API writes it** — `{LV.Library}` `AddItem`, `Save All This Library.vi`,
  `LVClass.Open` + `Save`, the class and Message Maker providers — and the project being OPEN is
  fine. Several of those *require* it, because they reach LabVIEW through `Project\3AActive
  Project` and answer `Error 1055` without one.

So "AddItem wants the project open and a surviving `.lvproj` edit wants it shut" is not a quirk of
one tool; it is these two halves meeting. A tool that does both has to sequence them, which is what
`lvai_add_class_method`'s close-then-open prologue is for.

**Both consequences of breaking the first half are measured, and they are not the same severity.**
Three times the edit is LOST in silence — a `.lvclass` entry undone by LabVIEW's own save
(`lvai_add_class_method`), a `.lvproj` entry deleted (`lvai_generate_mock_class`'s `addToProject`),
an edit destroyed by the close above. **Once it was a CRASH**: `tidyProject` rewriting the
`.lvproj` under a live LabVIEW, *"LabVIEW does not survive having the project file changed under
it"*. So the loss case is the common one and the crash case is real, which is why this is a rule
rather than a tidiness preference.

**What is NOT established is whether LabVIEW writing its own `.lvproj` mid-call carries the same
hazard.** Measured 2026-09-17: `Save All This Library.vi`, adding `Append To Log.vi` to
`Lampe.lvlib`, wrote the `.lvproj` itself — moving that VI out of the loose item list and adopting
six strays — and LabVIEW disappeared in that call, with the log's only VI call stack naming it. No
edit of ours was involved. Treat the crash as unexplained; the point for this rule is that the
project file does get written under a live LabVIEW by LabVIEW, so "nobody writes it while it is
open" was never true.

`pylv_route` runs two checks because one is not sound: it validates the *untouched* export, and it
scans that export for node families NI publishes as unsupported. The quiet families are listed in
`docs/aixml-node-gaps.tsv` — those pass validation with `errorCode 0` and then come back **gutted**,
the container built and its configuration silently discarded, which a router trusting validation
alone would send to AIXML and destroy.

**AND NEITHER CHECK SEES A TYPEDEF, so `route: aixml` is not a clean bill of health for one.**
Measured 2026-08-28: AIXML has no way to express that a control is an instance of a `.ctl` — NI
lists them as unsupported for authoring, and the *export* drops the identity too, rendering a
typedef as the bare type it wraps. `Bounds.vi` in `vi.lib\Utility\AggHandler` carries two on its
connector pane; its export names neither the `.ctl`s nor their library, at any depth. So an AIXML
edit — which is always a full regeneration — replaces every typedef with a de-linked copy, and
`pylv_route` answers `route: aixml`, `silentlyUnsupported: []`, `validateErrorCode: 0` for exactly
that VI. Check A cannot see it because the export validates *precisely because* the typedef is
already gone; Check B cannot because a typedef is a property of a type, not a node family.

**Nothing anywhere reports this.** Same structure, same pane, callers' wires still bind, VI still
compiles. It surfaces weeks later when someone edits the `.ctl` and the change does not propagate.
So before editing a VI through AIXML, ask separately whether it uses a typedef: `pylv_extract`
answers without LabVIEW — a bound one is a `<TypeDesc Type="TypeDef">` in `VCTP` whose `<Label>`
children name the owning library and the `.ctl`, plus a front-panel heap object of class `typeDef`.
**Putting a binding back IS scriptable — but not where the control sits.** This clause read "it is an
IDE gesture" for most of 2026-08-28, on the grounds that VI Server has only `Discon Typedef` and
`Update Typedef`; that was a search for typedef-named methods, and the operation is simply called
`Replace`. Measured end to end the same day: `{LV.Control}` `Replace` with the typedef's `Path` is
**refused on a class private data control** (`Error 1073`) and **allowed on an ordinary `.ctl`**, and
`{LV.VI}` `Save.Instrument` with an **unwired path** saves a control in place — which for a private
data control means back inside the `.lvclass`. So the move is: export the cluster to a `.ctl`,
`Replace` the field there, import it back. Full wiring in `docs/vi-server-reference.md`.

**Wire the IDE's application instance into `LVClass.Open` for the import** — `Project\3AActive
Project` → `Application` → `reference` — and then **leave the project open**. That reaches the class
the project holds instead of a second copy beside it; four bindings were made with the project open
throughout. Unwired is right for the export, which only reads and needs no project at all. Both
failure modes are this one fact from opposite sides: the wired helper answers `Error 1055` with the
project closed, and a close/reopen cycle around a class rewritten through an **unwired** open killed
LabVIEW, `bad mlabel length` in `MultiLabel.cpp`. This paragraph said "run it with the project closed"
for an hour, which was the wrong lesson from that crash.

The one thing the route does NOT do: it leaves the class's **accessors carrying the bare type**. The
IDE gesture rewrites them; this does not, and a project open/close does not either. Regenerate them
when the accessor must show the typedef.

**`lvai_bind_class_fields` drives that whole chain in one call, and `lvai_describe_ctl` tells you
first whether there is anything to bind to.** Do not hand-drive the three `lvpdc_*.xml` helpers:
measured 2026-09-02, export -> bind x2 -> verify -> import cost **116 s of wall clock for 0.8 s
inside LabVIEW**, the worst ratio of that run.

**AND ASK WHETHER THE SOURCE IS A TYPEDEF AT ALL, because a bind against one that is not SUCCEEDS
AND BINDS NOTHING.** This is the trap the tools were built around. Measured on two of NI's own
controls - `vi.lib\silver_ctls\IO\DAQmx Task Name NI_Silver.ctl` and
`vi.lib\errclust.llb\Error Cluster.ctl` - both `Replace` calls answered `error out = 0`, both
installed the correct type, and neither produced a typedef link, because both files are
`TypeDefVI="0"`: NI ships them as ordinary controls. A successful bind and a bind against a
non-typedef are **indistinguishable from the calling side**. The check is three attributes in the
saved file, needs no LabVIEW, and took ~90 s of hand archaeology before there was a tool for it.

The fallback is not a defeat: the field then carries the real wrapped type - a genuine
`Refnum RefType="UsrDefndTag" Ident="Task" TypeName="NIDAQ"`, not a de-linked copy. Report it as
information.

**A CLASS FIELD CAN CARRY A DEFAULT: `double.Gain=1`** (since 2026-09-25, measured reading back
`1.0`). Before that every field defaulted to its type's empty value with no way to say otherwise,
and a sensor class shipped with `Gain = 0`. Not for a timestamp, whose literal the converter
discards. And a method test that needs SEVERAL fields set uses `seed` - `writeField` sets one and
asserts it survived. `docs/cold-build-sensor-monitor-events.md`.

**A CLASS FIELD MAY BE A `path` — and the tool refusing one was an ALLOWLIST GAP, not a format
limit.** `lvai_create_class` needs a `value` literal per type, and a type missing from that table is
refused by name; twice now that has read as "AIXML cannot express this". `timestamp` was the first,
`path` the second, fixed 2026-09-04 after a HAL class shipped with its file path as a **`string`**
and a `String To Path` in every method. A path's literal is the empty one, like a string's. **When a
tool refuses a field type, probe whether AIXML refuses it too before designing around it** — a
three-line carrier VI answers it in 165 ms. `docs/lvclass-creation.md` §0.

**A TYPEDEF `.ctl` IS CREATED WITH `lvai_create_typedef` - THROUGH VI SERVER, NO pylabview, NO
FLAG PATCH.** Measured 2026-09-25: `New VI` (Control VI), `Move` a carrier's control onto it, write
`{LV.VI}` `Control VI Type`, `Save.Instrument`. It retires the fixture route described in the next
two paragraphs, and with it `lvai_resave_ctl` and the project-closed ordering. **VI Server's enum is
ONE HIGHER than the file flag** - writing 1 saves a PLAIN control, 2 a typedef, 3 a strict one - and
every call answers `error 0` whichever you write, so the tool verifies from the saved file. **Nested
typedefs** are one `{LV.Control}` `Replace` per cluster element, in the IDE's application instance -
and **all of them in ONE open and ONE save**: two separate runs left a stray copy of the inner
typedef at the head of the `.ctl`'s type list, which only a check on `VCTP/TopLevel` saw.
`docs/cold-build-typedef-gdevcon.md`.

**AND A FLAG-PATCHED `.ctl` IS NOT FINISHED UNTIL LabVIEW HAS SAVED IT — measured 2026-09-18, and
it is a HARD STOP, not a fidelity loss.** The fixture route this repository uses for every typedef
(`lvai_generate_vi` to a `.ctl` path, then patch `<Instrument Type>` and `TypeDefVI` in the
pylabview bundle) leaves the CONNECTOR PANE of the VI it was generated from in the file. Everything
that only needs the TYPE reads straight through that — `lvai_describe_ctl` says `isTypedef: true,
bindable: true`, `Replace` installs it, `lvai_bind_class_fields` binds it, `lvai_placeholder_subvi`
flattens it — and **NI's accessor wizard answers `Error 1061`** at
`BaseAccessorScripter.lvclass:CreateControlFromReference.vi`, for that field only, on the Read side
and the Write side alike. **The tell is already in `lvai_describe_ctl`'s answer and nothing reads
it**: `wrappedType` is `Function` with 16 fields (15 of them `Void` pane slots) where a finished
control reads `TypeDef` with 1. One `{LV.VI}` `Save.Instrument` with the path UNWIRED, in the IDE's
application instance, converts it — **`lvai_resave_ctl`**, which does that and reads the file back.
**The control arm is inside the existing fixture tree**: `Outer Config.ctl` reads `TypeDef` because a
`Replace` once re-saved it, while `Inner Mode.ctl` still reads `Function` and has only ever been used
NESTED — which is why the trap survived every earlier typedef measurement. Strictness is not the
variable. **`lvai_describe_ctl` answers `needsLabviewSave` now**, which is a file read costing no
LabVIEW, and it is the check that would have saved the whole detour.
`docs/typedef-disconnect.md` §13.

**AND THAT RESAVE ONLY CONVERTS IF THE `.ctl` WAS GENERATED WITH THE PROJECT CLOSED — measured
2026-09-18 as a clean A/B, one variable.** Same AIXML, same path: **project OPEN gives 6 148 bytes
and a 17-file `pylv_extract` bundle carrying `VICD` compiled-code blocks, and `lvai_resave_ctl` then
answers `Function` → `Function` FOR EVER**; **project CLOSED gives 4 156 bytes, 11 files, no `VICD`,
and the same call converts to `TypeDef`.** LabVIEW compiled the control while the project held it,
pylabview copies `VICD` through unparsed — the very property that makes the round trip lossless — so
the flag patch lands in a file whose compiled half still says “standard VI”. **The cheap tell before
you spend anything is the FILE COUNT in the extract answer: 11 is clean, 17 means the patch will not
take.**

**AND RESTARTING LabVIEW IS A CLEAN NEGATIVE HERE.** The first hypothesis was the documented stale
in-memory copy; it is wrong. Killed, restarted, project reopened, resave re-run: `Function` before
and after, byte-identical, and a second resave byte-identical again. **The remedy is the order this
file already prescribes — close the project, then extract, edit, rebuild — and nothing heavier.**
The user's correction was explicit: *“Ein Neustart von Labview sollte nicht nötig sein. Ein
Schliessen des Projektes sollte genügen.”* Reaching for a restart first is how a five-minute A/B
becomes three calls and a LabVIEW start.

**`Error 1025, Application Reference is invalid` MEANS THE `.lvproj` IS NOT THERE.** Measured
2026-09-18 as an A/B inside one directory: `OpenProbe.lvproj` (exists) answers `errorCode 0` with
`projectBecameActive: true`, and `GibtsGarNicht.lvproj` beside it answers **1025**. A missing `.vi`
gets the honest `Error 7, File not found`; only the PROJECT path lies, and it lies by naming a
subsystem the caller never touched. `lvai_open_file` refuses a path that is not there now
(`errorKind: fileNotFound`) and names 1025 in the refusal.

**AND FORWARD SLASHES IN AN EXISTING PATH GET THE SAME `1025` - measured 2026-09-30 as an A/B on one
project.** `C:/Temp/.../Car Wash.lvproj` answered 1025, the same path with backslashes opened it.
.NET accepts both spellings, so the existence check passed and nothing before the RPC noticed; a
LabVIEW restart was spent on it before the A/B. `lvai_open_file` normalises every rooted path with
`Path.GetFullPath` now.

**IT COST TWO WRITTEN-UP DIAGNOSES BEFORE ANYONE RAN `ls`, and that is the rule worth keeping.**
The symptom was three `1025` answers for `C:\temp\ActorFW_first\Presse\Presse.lvproj`. First
diagnosis: *"the IDE's application reference has gone invalid, no cheaper remedy than restarting
LabVIEW is established"* - the observation was real (calls in the ADDON's instance worked while
anything needing the IDE's failed) and the remedy was pure inference. Second: *"LabVIEW restarted
under the session, so every reference is stale"* - and **its evidence was real too**, the Nigel
service log showing all six features dropping at 14:45:15 and LabVIEW's process `StartTime` reading
14:45:23. Both facts true, neither the cause; refuted by a fresh LabVIEW, a fresh server and a
fresh client answering `1025` again two minutes later. **There is no `Presse.lvproj`** - that actor
lives in `ActorFW_first.lvproj` one directory up, and the path had been invented, then reused
across two restarts and two documents. **Every probe was aimed at LabVIEW's state and none at the
argument.**

**So: check that the file EXISTS before concluding anything about the machine**, and when an error
names a SUBSYSTEM rather than the input, treat that as a reason to doubt the message rather than as
a lead. A restart, a service log and a process id are all *available* evidence, and reaching for
available evidence ahead of cheap evidence is how a five-second `ls` came last.

**`lvai_status` reports `labviewUpSeconds` as of the same day, and that survives the retraction on
its own merits.** The zero-DWarn note has always warned that the log is reset at start and never
said WHEN, so a zero eight seconds old printed identically to one earned over four hours - a real
gap, now closed. What is retracted is the claim that it explains `1025`. Retracted with it: that a
`1154` from `{LV.Control} Replace` is "the same fault" - that tied two symptoms together on nothing,
and the ordinary explanation (the flatten ran with NO project active, and `Replace` needs the IDE's
own application instance) was never tested against.

**AND SCOPING THAT CAVEAT TO A ZERO WAS TOO NARROW - ACCEPTANCE SHOWED IT, NOT ARGUMENT.** Measured
2026-09-18 on three freshly restarted instances, 98 s, 94 s and 91 s old: the first two answered
**`dwarnCount: 1`, not 0** - one `DestroyPlatformEvent failed with MgErr 42`, which this file
already records as benign teardown - and the third answered 0. So a fresh instance lands on EITHER
branch, and the branch beside the zero one - *"Low enough to be ordinary"* - carried the identical
defect on an instance ninety seconds old.

**The first write-up of this said the zero branch was "very nearly unreachable", from those two
samples, and the third sample refutes it** - the caveat now fires there too, verified live. The FIX
was right either way, because it covers both branches; only its justification was drawn from n=2.
Two samples that agree are not a distribution, which is the same objection this file already records
against reading 0, 1 and 2 as a trend. `StatusTools.LowDwarnNote` shares the age
caveat across both now. **The lesson is the one this file keeps relearning: a fix aimed at the case
that PROMPTED it is not aimed at the case that OCCURS** - and the thing that showed the difference
was running the tool against a real instance twice, not reasoning about the branch.


**And `lvai_open_file`'s `hint` asserted two things it had not checked, in one sentence.** It printed
*"The open itself reported no error"* beside an `errorCode` of 1025, and *"this call already tried
fronting it and opening again"* while `foregroundRetry` was `null` - the branch was keyed on
`projectBecameActive == false` alone. Both are arguments now, with a control arm so a genuinely
clean open still gets the foreground diagnosis. `activeProjectPathDiffers` learned something too:
its note said *"this has never been seen happening"*, and a FAILED open does it every time, because
the previous project is still active.

**AND A GENERATED CLASS METHOD LOSES THE TYPEDEF ON ITS OWN PANE, where the repair tool
`lvai_coercion_dots` names cannot reach.** The stub flattens correctly and the swap lands, and the
caller still reads one coercion dot — because AIXML wrote the method's own `Profil` control as a
bare cluster and `lvai_add_class_method` retypes only the CLASS terminals. `lvai_bind_typedef_constants`
finds each coerced source by its CONSTANT label; here the source is a front-panel CONTROL, so the
closing note is right for the case it was written for and silently wrong for this one. The repair is
`{LV.Control}` `Replace` aimed at the method's own pane, with the owning class saved in the SAME run
— **`lvai_bind_pane_typedef`**, after which `lvai_coercion_dots` answers `clean: true`. That note
does not assert one repair any more: it returns `repairs`, both of them, with the question that picks
between them. **Branching it automatically was NOT built, and the reason is a hazard rather than
effort** — telling the two apart means reading the coerced terminal's `Connected Wire` and then the
wire's source. This paragraph said "there is no `{LV.Wire}` in the VI Server catalogue at all", and
**that is false** - `lvai_vi_server_reference cls=LV.Wire` answers 23 methods and 27 properties,
`Terminals[]` among them, and `scripts/lvai_wire_dyn_events.xml` has read it since 2026-09-11
(corrected 2026-09-30, `docs/keep-supplied-front-panel.md`). So the stated hazard does not apply
and the branching is buildable; it simply has not been built.

**AND `Save.Instrument` ALONE DOES NOT COMMIT A `Replace` ON A PLAIN VI EITHER — this file has said
it of a class MEMBER since 2026-09-02 and the limit is wider.** Measured 2026-09-18 on a throwaway VI
in no project and no class: `Replace` plus `Save.Instrument` answered `error 0` at every stage,
LabVIEW demonstrably rewrote the file (a `VICD` block appeared where the generated one had none), and
the saved file carried **zero** typedef objects — against the class member in the same session, which
carried one plus `Ofenprofil.ctl` named twice in its `VCTP`. The class `Save` is what commits it; what
commits it for a non-member is NOT established, so `lvai_bind_pane_typedef` requires the `.lvclass`
rather than pretending to offer the other case. **The only thing that saw this was reading the FILE**
— every error cluster in the chain was zero — which is why that tool gates `ok` on the `.ctl` name
appearing in the saved VI's own type descriptors and never on the helper's own count.

**AND THE FILE CHECK ALONE WAS A FALSE PASS, found on ACCEPTANCE the next session.** Asked to bind a
terminal named `Gibtsnicht` onto a VI whose `Profil` was ALREADY bound to that `.ctl`, the tool
answered **`ok: true`, `verified: true`, `terminalsBound: 0`, `terminalOnPanel: false`** — green for
a terminal that does not exist, with both disqualifying facts in the answer and neither gating it.
The file check asks *is this `.ctl` in the VI*, which a bind from yesterday satisfies exactly as well
as one that just happened, so it could never have caught this alone. `verified` is **three**
conditions now — the `.ctl` in the saved file, every requested terminal ON THE PANEL, and the helper
matching as many as were asked for. **The shape is one this file already records twice**:
`nodesSwapped` reporting the REQUEST rather than the outcome, and `wiringLost` trusted as a verdict.
**A field that cannot distinguish the two cases must not be the whole verdict** — and the unit tests
were green throughout, because the false pass needs a REAL already-bound file, which is a shape no
fixture had. `docs/typedef-disconnect.md` §13b-a.

**AND THE FIRST OPEN OF A VI LabVIEW HAS NEVER LOADED READS EVERY CONTROL NAME AS EMPTY.** Measured
twice on one fixture in one minute: the first run saw four nameless controls, matched none, bound
nothing and answered `error 0`; the second saw all four names and bound. Any helper that finds a
terminal BY NAME inherits this — and finding them by name is mandatory, because `Controls[]` order is
not portable. So compare what was bound against what was asked for; a zero is a reason to retry once,
not a verdict. `lvai_bind_pane_typedef` does that retry and reports it as `retriedAfterEmptyNames`.

**A CLASS METHOD IS SCRIPTABLE, and `lvai_add_class_method` does it.** This file has said in several
places that a class-typed terminal is the end of the road; that is true of AIXML and false as a
conclusion. Author the method with `path` stand-ins, **convert WITHOUT validating**, then in ONE
helper run: `Replace` the terminals by name -> `AddItemFromMemory` -> `SetWireRule(rule 4)` ->
`Save.Instrument` -> `{LV.LVClassLibrary}` `Save`. Measured 2026-09-02: four DAQmx methods built and
run that way, where doing it as separate helpers cost **~105 s of wall clock for 3.3 s inside
LabVIEW** plus 70 s more on a misdiagnosis.

Two halves of that order are each a defect if dropped. **`Save.Instrument` alone does not persist a
`Replace` on a class member** - the owning class must be saved in the same run, and a run that saved
only the VI reported success and left the file unretyped. And **`{LV.Control}` `Replace` is a silent
no-op outside the IDE's own application instance**, reporting `terminals retyped: 2` with every
error cluster zero while changing nothing.

**`Execution:State = 1` IS NOT EVIDENCE THAT A REPAIR REACHED DISK.** Four methods were reported
working on the strength of it, plus a describe answering `errorCode 0` and an AIXML export that
looked right - and all three were reading a correctly retyped **in-memory copy that had never been
written**. The only check that saw it was `pylv_extract` on the saved file: `class="udClassDDO"` once
per class-typed terminal and `class="stdPath"` at zero. That check costs **no LabVIEW time at all**,
and it is the third time this repository has been caught by a session-level reading that passes
while the file disagrees. Ask the file, not the session. `docs/class-method-tooling.md` section 1d.

**`lvai_generate_class_test` refused every non-scalar field until 2026-09-02, and the cause was one
line.** Its socket default ended `_ => "0"`, so a cluster, array or refnum field was authored as
`value="0"` against a compound type and `ValidateAIXML` answered `Error 53`. The catch-all was right
for the numeric types it was written against and silently wrong for the rest, so the call that
replaces about forty refused any class with an error cluster in it - and two suites were rebuilt by
hand at ~240 s of wall clock for 24 s of LabVIEW. The default is now recursive: a cluster's literal
is its fields' literals (`[false,0,]`), an array is `[]` at every rank, a refnum is empty, and an
enum is its numeric base. **Commas inside a `value` are structure and are never escaped.**

**ONE AGENT, ONE OUTPUT DIRECTORY.** Two agents were handed the same `Tests\` folder and overwrote
each other's suite inside two minutes; one then ran it and reported `4/4 failed` for what was only
the other's half-written file. A failure report that names the wrong culprit is worse than no report.
Give each test agent `<project>\Tests\<ClassName>\` and say in the prompt that it is theirs;
`labview-class-generator` Phase 6 and `labview-caraya-unit-test` both carry the rule now.

**AND PARALLEL AGENTS SHARE ONE LabVIEW, SO NO AGENT MAY OPEN OR CLOSE A PROJECT OR SWAP.** The
other half of the same lesson, measured 2026-09-16 over a four-agent cold build. A project is
global to the instance, and `lvai_close_active_project` SAVES LabVIEW's in-memory copy over the
`.lvproj` — the mechanism that has already deleted two class entries in one build — so one agent
closing a project silently rewrites what every other agent is writing into. `lvai_swap_subvis` is
the same hazard from the other side: it needs an ACTIVE project, because `{LV.SubVI}` `Replace` is
a silent no-op outside the IDE's own application instance.

**The protocol that works: agents GENERATE, the orchestrator SWAPS.** Say in each task prompt that
`lvai_open_file` and `lvai_close_active_project` are forbidden and that other agents are running;
have each agent author its `Call` against a placeholder, stop, and report the socket name; then do
every swap centrally in one project session afterwards. Measured on that build: four agents
produced ten subVIs in about **11 minutes of wall clock against about 32 minutes of summed agent
time**, with no project contention at all — and the swaps then cost two calls, because a socket
that appears on N nodes needs N calls whatever N is.

**AND AN EMPTY FOLDER IN A `.lvproj` IS WRITTEN SELF-CLOSING - the listing step missed that form
until 2026-09-26 and added a SECOND same-named folder, and two same-named sibling folders are
`Error 74` on open, measured as an A/B.** Twice in the eighth ATM build (`SubVIs`, then `Tests`
through a test generator). Fixed: the empty form is reused, and `lvai_open_file` refuses duplicate
sibling folders by name (`duplicateProjectFolders`). Write a minimal project with no empty folders;
the tools create one when they need it. `docs/cold-build-atm-agents-8.md`.

**AND THE ORCHESTRATOR LISTS VIs WITH `lvai_add_vis_to_project`, NEVER BY HAND.** Measured
2026-09-25 on the agent-driven ATM build: an agent's close saved the project while three helper VIs
were loaded, LabVIEW listed them at target level, and a hand-written edit then listed the same three
under `SubVIs` - so the next open answered **`Error 74`** and loaded nothing, a message about
unflattening data rather than about the project. The tool lists as a file edit with the project
closed, moves a target-level entry into the folder instead of adding a second one, and repairs any
file already listed twice; every close sweep repairs one too, and `lvai_open_file` refuses such a
project by name (`duplicateProjectEntries`). `docs/cold-build-atm-agents-pc.md` §2.

**Two roster gaps surfaced doing it, both now closed.** `labview-vi-generator` and
`labview-vi-editor` had neither `lvai_placeholder_subvi` nor `lvai_swap_subvis`, while this file
calls that pair the only route by which a generated VI calls project-local code — so an agent told
to author such a call answered `No such tool available` and **hand-built a socket VI from AIXML
instead**. It was exact and it worked, and an inexact clone is `Error 7, Bad Linkage` with nothing
in the message about panes.

**A THIRD ROSTER GAP, 2026-09-18, and this one STOPS the agent rather than costing it a detour.**
`labview-class-generator`'s description says it *"binds `.ctl` typedef fields"*, and its roster held
`pylv_extract` but not `pylv_rebuild` — so it could read a `.ctl` and not write one — nor
`lvai_resave_ctl`, `lvai_coercion_dots` or `lvai_bind_pane_typedef`. A typedef class build therefore
had to be split three ways, and an agent that tried it alone would reach `Error 1061` from the
accessor wizard in the middle of the accessor phase with nothing naming the cause. All four are in
the roster now **and Phase 2b says when to reach for them**, because a tool added to a roster with no
phase explaining it is only half the fix — the same half-measure as a document that is embedded and
never served. `docs/labview-actor-framework.md` §17a. **A capability the definition describes and the roster withholds reads
as a capability that does not exist**, which is the same shape as an embedded document nothing
serves.

**`No Error` FROM `lvai_open_file` DOES NOT MEAN A PROJECT BECAME ACTIVE.** Measured 2026-09-03:
three opens in a row answered `No Error` for a `.lvproj` that plainly exists and left no active
project, so `lvai_close_active_project` answered `Error 1055, nothing to close` after each and
`lvai_create_accessors` answered 1055 with `classPathsSeen: []`. **The cause was the foreground
window** — Chrome had focus, and the very next open took once LabVIEW was fronted. Diagnosing it
cost **270 s of wall clock for 2.9 s inside LabVIEW**, the worst row of that run, because nothing in
the chain reported the state and the tool's hint pointed at path spelling. `lvai_open_file` now reads
`Project:Active Project` back and reports `projectBecameActive`; a false there is
`errorKind: projectDidNotBecomeActive` with the cause named.

**AND LabVIEW's SAVE-ON-CLOSE CAN WRITE A STALE IN-MEMORY PROJECT OVER THE FILE.** Same run: once a
project was active, `classPathsSeen` did not list a class created ten minutes earlier, because
LabVIEW had held the `.lvproj` since before the edit — and the close then saved that copy, deleting
the class's entry from disk. This is the `classEntriesRestored` guard in `lvai_create_class` seen
from the other side. **Read the `.lvproj` after every close.**

**AND ONE TOOL LEAVING THE PROJECT OPEN IS ENOUGH TO MAKE THE NEXT ONE LOSE ITS ENTRY — no human
edit needed.** Measured 2026-09-14 on a cold build: `lvai_add_class_method` finishes with
`projectLeftOpen: true`, two `lvai_create_class` calls then wrote their entries into that same
`.lvproj` **as a file** (correctly, LabVIEW uninvolved), and the next close saved LabVIEW's older
copy over it — **both class entries gone**, and `lvai_create_accessors` answered `Error 1055` with
`classPathsSeen` listing only the one class LabVIEW still knew about. **So CLOSE THE PROJECT BEFORE
ANY `lvai_create_class` OR `lvai_create_interface`**: those two edit the `.lvproj` directly, so
nothing may be holding it. `docs/cold-build-thermostat.md` §2.

**AND THE SWEEP THAT TIDIES THE PROJECT WAS DELETING REAL DEPENDENCY ENTRIES — found and fixed
2026-09-15 while trying to add it to a THIRD call site.** `StripHelperItems` removes any
self-closing `<Item …/>` whose URL does not resolve to a file, and it resolves with
`Path.Combine(projectPath, url)`. **That arithmetic is right** — a `.lvproj` URL is relative to the
project FILE treated as a directory, verified on a real project where a class one folder down reads
`URL="../LoadCell/LoadCell.lvclass"`, the same convention as a `.lvclass` parent link. What is not a
path at all is a **LabVIEW SYMBOLIC URL**: `/&lt;vilib&gt;/Astemes/LUnit/Test Case.lvclass` is how a
project lists LUnit, and `/&lt;vilib&gt;/Utility/error.llb/…` is how it lists half of `vi.lib`.
**.NET 8 does not throw on the angle brackets** — it resolves them, `File.Exists` says false, and the
entry goes. A three-item probe built from real lines lost **3 of 3**. Live in `lvai_create_class`'s
`projectEntry` and the Caraya runner's ever since — and `FilterBench`, `ValveRig` and `KilnRig` each
carry that LUnit entry **right now**, surviving only because no sweep happened to run after it was
added. An **unreachable UNC path** is the same shape: `false` after 1.16 s, no exception,
indistinguishable from a deleted file. Both are skipped on the **angle bracket itself** rather than a
list of `vilib`/`userlib`/`instrlib` token names, because a vendor's vocabulary is not enumerable
from here and `<` is an invalid filename character anyway.

**AND THAT FIX WAS NOWHERE NEAR ENOUGH — verifying it against REAL projects is what showed it.** Run
read-only over six `.lvproj` files on this station, two of them production-sized, the pre-fix pass
would have deleted **783** and **2447** entries; with the symbolic guard alone, still **454** and
**1261**. Two more forms, neither visible in a small project:

- **A URL running through a CONTAINER FILE.** LabVIEW addresses a member inside a packed library as
  if it were a directory — `ZE_BuildHelper.lvlibp/1abvi3w/vi.lib/Utility/error.llb/Clear Errors.vi`
  — and a `.lvlibp` is a **file**, as is an `.llb`, as is a `.lvclass` holding `Member.vi`. That was
  the bulk of both counts. Walk up from the resolved path: an ancestor existing as a **file** means
  the rest is inside a container and cannot be seen into; one existing as a **directory** means the
  chain is ordinary and the file really is gone, which is the case the pass exists for.
- **The ITEM KIND.** The four still going after that were a `.dll` not installed here, a second
  `.dll`, an `.exe` and a `.bat` — every one `Type="Document"`, every one a real declared
  dependency. Judge only `VI` and `LVClass`, the kinds we create, and take the kind from **LabVIEW's
  own attribute** rather than from a file extension. Both production projects then went to **0**.

**This is the fixture lesson with a number on it.** Every guard passed its synthetic test before the
real projects were tried, and all six cold-build projects were too small to disagree — the largest
had **one** entry the pass could get wrong, against 2447. **The control is the half that matters**:
a guard buys safety cheaply by making the pass inert, so the suite asserts an ordinary dangling `VI`
still goes in the same document that preserves a symbolic URL, a container path and a `Document`.

**AND THE SWEEP BELONGS ON THE CLOSE, NOT ON THE TOOL WHERE THE STRAY IS NOTICED.**
`lvai_swap_subvis` was blamed for leaving `user.lib\LV_MCP` stubs in a `.lvproj` and it never touches
the file — it has no `projectPath` at all. LabVIEW adopts every open VI when it **SAVES**, and the
save is `lvai_close_active_project`'s first step, so that is where the entries appear and the only
place a sweep can see them. It now takes an optional `projectPath` and reports `projectSweep` with
the names it removed — and `swept: false` plus the reason when it was given no path, because a step
that is silent when skipped is one the reader assumes ran. **What it cannot reach it says outright**:
a VI adopted from a directory OUTSIDE every one of our trees stays, since nothing distinguishes it
from one the user shares from a sibling folder on purpose, and a rule wide enough to catch it would
delete those. **The one exception is the user's `%TEMP%`, since 2026-09-26**: a VI there is swept
even while its file exists, unless the project itself lives under `%TEMP%` - the sixth ATM build's
close-save listed four probe VIs from the session scratchpad, which is under `%TEMP%` and none of
our named trees, and no real project keeps code in a temp directory. Same distinction as the `[Executing: …]` tag on a DWarn — **the step where damage is
noticed is not the step that caused it.** `docs/cold-build-weighbridge.md` §3a, §4, §8.

**"THE CLOSE IS THE ONLY PLACE A SWEEP CAN SEE THEM" IS TOO NARROW - `Save All This Library.vi`
WRITES THE `.lvproj` TOO, measured 2026-09-17.** One `lvai_add_to_library` call put
`Append To Log.vi` into `Lampe.lvlib`; LabVIEW then **died in that call** and no close ever ran -
and the `.lvproj` on disk had nevertheless been rewritten, with the VI's loose `<Item>` line gone
(correctly - it belongs through the library now) and **six strays adopted in**: our own
`lvai_add_one_to_library.vi` out of the helpers directory, and five `/<userlib>/LV_MCP` sockets from
the swap two sessions earlier. So the save that adopts is not only the close's; any NI call that
saves a library can do it, and strays can be on disk with no close in the session at all. The sweep
is still right to live on the close - that is where it can run safely - but a caller who reasons
"no close, so the project file is untouched" is wrong, and that reasoning is what sent the first
reading of this crash looking for a hand edit that had never happened.

**AND `lvai_generate_mock_class`'s `addToProject` IS THE SAME HAZARD FROM A THIRD SIDE - measured
2026-09-15.** A mock generated with `addToProject: true` against an open, ACTIVE project writes all
four of its files and then appears in the `.lvproj` **not at all**: the next close SAVES LabVIEW's
in-memory copy over the file, and the mock is not in that copy. The tell that settles it is that the
same save ALSO deleted an entry for an earlier mock that had been written into the file BY HAND - so
nothing removed an entry, the whole file was replaced. `ok: true` and four `filesOnDisk` throughout,
and a `strayVisRemoved: 5` from the NEXT tool sent the first diagnosis after the wrong step
entirely. **Pass `projectPath` instead**: the entry is then written as a file edit with LabVIEW
uninvolved, after closing the project - the same route `lvai_create_class` uses, and the two are
mutually exclusive because LMock's terminal needs the project OPEN and a surviving edit needs it
CLOSED. Verified as an A/B: written while LabVIEW holds the project it is deleted, written with the
project closed it survives the next open and save, and it has now survived three such cycles.
**The tool SAYS SO in the answer too** - `addToProject: true` without a `projectPath` comes back as
`projectEntry: {action: "notWritten", warning: ...}`, because a warning that lives only in a
description is read after the entry has already gone. **And `strayVisRemoved` names what it removed
now**: that bare count is what sent this diagnosis after the wrong step, and a number cannot be
checked against a hypothesis where a list can. `docs/cold-build-samplebench.md` §3.

**`projectDidNotBecomeActive` IS AUTOMATABLE, and `lvai_open_file` NOW DOES IT.** The cause is
LabVIEW not having the foreground, and this file called the remedy a human action ("bring its
window to the front") until 2026-09-14 — which stops an unattended run dead. It is two Win32 calls:
`ShowWindow(SW_RESTORE)` then `SetForegroundWindow` on LabVIEW's `MainWindowHandle`. The tool tries
it as a RETRY once the cheap read has already said the open did not take, and reports
`foregroundRetry` saying whether it ran and whether it helped; `Infra/LabViewWindow.cs` has it, and
`docs/cold-build-thermostat.md` §3 has the PowerShell equivalent for a shell of your own. Fronting
a window is visible to whoever is at the machine, which is why it is a retry and not a
precondition.

**A GENERATED METHOD CANNOT READ ITS OWN FIELDS THROUGH AN AIXML `Call`** — `Error 53, Unsupported
SubVI: AnalogInput.lvclass:Read Physical Channel.vi`, measured — **with the class NOT loaded.**
Measured 2026-09-25: once one member of the class is open, `ConvertAIXMLToVI` resolves
`X.lvclass\3AAccessor.vi` for a caller OUTSIDE the class. A method of the SAME class authored that
way is not measured, and `lvai_add_class_method` converts with the project CLOSED — the state in
which the call does not resolve — while its validate classifier (`IsClassTypeComplaint`, any
message containing `.lvclass`) would wave the `Unsupported SubVI: X.lvclass:…` refusal through as
class-wire strictness. `docs/aixml-call-loaded-vi.md` §4. So a generated method either takes
its parameters on the connector pane, or reaches its accessors through `lvai_placeholder_subvi` plus
`lvai_swap_subvis`, **and that route works for accessors — this clause said it collapsed and that was
wrong.** Written 2026-09-03 from an agent's reasoning rather than a measurement, it claimed
placeholders cached "by signature" would give `Minimum Value`, `Maximum Value`, `Timeout` and an
inherited `Sample Rate` — all class + double — one indistinguishable socket. Measured the same day:
`PlaceholderTools.Signature` puts the terminal NAME in the hash
(`o:Minimum Value:double:2:recommended`), so those four produced four distinct stubs, and nine
accessors produced nine. **For ACCESSORS that holds: field names are unique within a class, so
their panes differ by name.** It is not general, and this paragraph read as if it were: **methods
with identical panes DID collide until 2026-10-11** - two Actor Framework methods carrying `ROOT in`,
`error in`, `ROOT out`, `error out`, or methods of two different classes, since an export writes
every class as bare `ref{UDClassInst}`, got ONE stub, and `lvai_swap_subvis`, which matches by VI
name, could not tell their nodes apart. The signature now carries the TARGET's identity - its
qualified name, else its full path - so every subject gets its own stub, and a second call for the
same subject with an unchanged pane still reuses its own. Stubs cached under the old key stay in
`user.lib\LV_MCP\` and are simply no longer chosen.

So a generated method CAN read its own fields, and a real HAL is reachable: measured over four DAQmx
methods that take only the class wire and the error cluster, `socketsLeft: 0` on all four. Choose the
signature deliberately and say which — but never report that a method stores a value in the object
when it returns it on a terminal instead.

**AND ONE DIAGRAM MAY CALL THE SAME METHOD SEVERAL TIMES — it costs one swap call per node.** The
uniqueness rule is on **`swapsJson`**, not on the diagram: two ENTRIES naming one socket cannot say
which node gets which target, so they are refused (`badArguments`, naming the socket and the count).
Two NODES are not. Measured 2026-09-15 on a two-call probe: one swap call answers `ok: false` with
**`socketsLeft: 1`** and `nodesSwapped: 1`, the SAME call again answers `ok: true`, `socketsLeft: 0`
and names the target, and the result runs — `execState 1` with a class constant feeding the chain.
**IT COSTS ONE CALL PER NODE WHATEVER N IS** - measured to three on 2026-09-15 - but
`socketsLeft` is NOT that counter - it counts how many `swapsJson` ENTRIES still occur in
the export, so with one repeated socket it reads 1 until the last node goes and then 0.
Measured at N=3 on 2026-09-15: after swaps 1, 2 and 3 it answered 1, 1, 0 while two, one
and zero nodes were left. The two-call probe could not see that - at N=2 a count and a flag
are the same numbers. **`diagramSubVis` is the per-node view**, because it lists the
diagram's subVI names WITH REPETITION. `docs/cold-build-kilnrig.md` §2.

Worth stating because **both texts said the opposite**. `lvai_swap_subvis`' own description read
"EVERY SOCKET NAME MUST BE UNIQUE on the diagram", and `docs/cold-build-valverig.md` §4 copied that
into "A GENERATED VI CANNOT CALL THE SAME CLASS METHOD TWICE" — an impossibility claim written in
the same voice as the measurements around it, which is the shape `docs/tool-argument-errors.md`
records as costing eighteen days. Both are corrected, and both now say what they used to claim.
**When a description explains a MECHANISM, probe the mechanism** — this one cost four minutes.

**A CALL INSIDE A LOOP OR A CASE FRAME WAS INVISIBLE TO THE SWAP, and that is FIXED as of
2026-09-16.** The helper collected its candidates from `{LV.Diagram}` `SubVIs[]`, which lists the
nodes of the diagram it is ASKED ABOUT and does not descend into structures — so a nested call came
back under `socketsNotOnDiagram`, a field whose own text says the name is not on the diagram while
the node was plainly there — and `diagramSubVis`, which that field's hint sends you to, has the same
blind spot, so the listing agrees that the name is absent. Measured on a VI with five calls, three
on the top-level diagram and two inside a Case frame: the three were listed, the two were not.
Verified after the fix on a generated main VI whose six calls all sit inside its event loop, two of
them additionally inside Case frames — all six listed, five of five entries swapped in ONE call.
`Traverse for GObjects.vi`
(`VI Scripting - Traverse.lvlib\3ATraverse for GObjects.vi`, `Class Name` = `SubVI`,
`Traverse Target` = 1 for the block diagram) walks the whole diagram; it hands back GObject
references, so each needs `To More Specific Class` onto `ref{LV.SubVI}` before `VI Name` is read or
`Replace` is invoked.

**THE CONSTANTS HAD THE SAME BLIND SPOT FOR ANOTHER MONTH, and `constantsJson` reaches any depth as
of 2026-10-11 - measured 2026-10-17 on both backends.** The class constants were still collected from
the top-level diagram's `All Objects[]`, so a `path` seed nested in a Case frame inside a loop was
never found. A second `Traverse for GObjects.vi` call collects them now; its `Class Name` is ONE
labelled constant, `Constant Class Name` = `Constant`, because a string constant reports
`StringConstant` and a class constant `LabVIEWClassConstant`, so whether the traversal answers
`Constant` for every kind depends on whether it matches descendant classes - and it does: a probe
of five constants (path, bool) answered `constantsSeen: 5`, and a seed nested in a Case frame in a
loop came out a class constant. **A label that MORE
THAN ONE constant carries is REFUSED** (the user's decision of 2026-10-11): it is not replaced,
`constantsAmbiguous` names it with its count, `ok` is false with `errorKind:
constantLabelAmbiguous`, and every label that matched exactly once is still replaced and saved. So
name every seed constant `_name`-uniquely. `docs/class-method-tooling.md` "Constants at any depth".

**A VI AT STATE 0 WITH A BROKEN-WIRE TEXT GETS REMOVE BAD WIRES BEFORE ANY REBUILD** - the user's
rule of 2026-10-11. A `Replace` (subVI, constant, pane control) re-types the wires it can and leaves
the rest BROKEN, and one broken wire is enough for `execState 0`; regenerating for that throws away
the swaps, the binds and the icon to fix what `{LV.VI}` `BD.Remove Bad Wires` clears in one call.
So `lvai_swap_subvis`, `lvai_bind_typedef_constants` and `lvai_add_class_method` end with it as a
shared step, `removeBadWires` (default true), through `scripts/lvbd_remove_bad_wires.xml` in the
IDE's instance with the project active. **It says exactly what went**: `badWireCleanup` lists every
removed wire as `terminal @ owner -> terminal @ owner`, and every sink of a broken wire that HAD a
source is read back - one with no wire afterwards is a lost connection (two sources on one input,
a wrong-type source), named in `inputsLeftUnwired`, and the calling tool's `ok` turns false
(`errorKind: badWireCleanupLostConnection`). A wire with no source is a loose fragment: cleared,
reported, gates nothing. A VI with no broken wire is not touched or saved. Measured 2026-10-17 on
BOTH backends through `lvai_swap_subvis` (the helper composed and run over ActiveX on `pylabview`):
a `path` seed wired to a `path` indicator, swapped to a class constant, came back with the one
broken wire removed, `inputsLeftUnwired` naming the indicator, `ok: false` with
`badWireCleanupLostConnection`, the untouched wire beside it kept and `execStateAfter: 1`; a swap
with no broken wire answered `brokenWires: 0`, not saved, `ok: true`. Through `lvai_add_class_method`
and on a class member, where `Save.Instrument` alone may not persist the removal, it is NOT
measured - read the method cold. `docs/class-method-tooling.md` "Clearing broken wires".

**THE PYLABVIEW FALLBACK IS NOT AN ANSWER FOR THIS, and it fails LOUDLY only on the second look.**
`pylv_apply {"op":"retarget"}` reaches a nested node — it edits link records and never walks a
diagram — and on the same VI it produced `callTargets` naming all five real subVIs, a clean AIXML
export, and a VI LabVIEW then refused to load: `execState 0`, `Missing subVI <name> in VI <caller>`.
Measured twice, once on a caller sitting in the SAME folder as its targets, so the usual
"LabVIEW searches beside the caller" does not rescue it. **Generation is `lvai_swap_subvis`; the
retarget op is for a pane-compatible swap of something already linked.**

**AND A TOP-LEVEL UI VI MUST NEVER BE RUN THROUGH THE UNTIMED HELPER — it blocks the whole gRPC
service, not just the call.** `lvai_run_and_read.vi` wires `Wait until done` = TRUE, so a VI that
never ends is waited on for ever, and because the service is what runs the helper every later
`lvai_*` call answers `DeadlineExceeded` until LabVIEW is killed. `runForMs` exists precisely for
that VI and selects `lvai_run_for_ms.vi` instead — but the selection was
`helperAixmlPath ?? default`, so **a client that sends every declared parameter defeated it on
every call** and the feature was unreachable from one. Fixed 2026-09-16: a `helperAixmlPath` with
no `run for ms` control is corrected rather than obeyed, and the answer says so in
`helperOverridden`. Diagnosing it cost two LabVIEW restarts. The general shape is the one
`docs/tool-argument-errors.md` already records — **a parameter that one mode ignores must not be
able to defeat that mode.**

**A SWAP CAN LOSE A WIRE WITHOUT LOSING A LINK, and `lvai_swap_subvis` used to call that a clean
restore.** Measured 2026-09-03: retargeting one accessor onto another whose pane differs in TYPE
left the value wire attached to the CLASS terminal - both are refnums, so LabVIEW's `Replace`
re-attached it there - and `Sample Rate:` came out unwired. The diagram linked, compiled, ran and
asserted against the wrong terminal, so the suite went GREEN. `verify` saw nothing because it
compared call TARGETS only. It now compares wiring too: `wiringChecked` says the check ran,
`wiringLost` names any node that came out with fewer wired nets, and `ok` is false when that list
is not empty. One extra export, 140 ms, an RPC rather than a model turn.

**AND THAT CHECK MAY NOT DECIDE ANYTHING - retracted 2026-09-04 after three false negatives.**
`wiringLost` gated `ok` for one day and was wrong every time it fired in production. Two reasons,
each fatal on its own: a **uid is not stable across `Replace`** when several nodes move (five Write
nodes measured jumping to 1070/273/269/230/124, so a before/after pairing by uid compares unrelated
nodes - one finding named `LVMCP ClsW5.vi` before and `Read Error Cluster.vi` after), and **a drop
in wired terminals is the intended shape**, because a real accessor's error terminals are fed a
fresh `no error` constant where the socket's were chained. No counting scheme separates the defect
from the tool's own output. `ok: false` also suppressed the caller's `projectEntry` step, costing
two agents ~135 s each on a correct diagram. It is REPORTING ONLY now; `callTargets` and
`socketsLeft` are the verdict. `docs/class-method-tooling.md` section 4m and its retraction.

**AND A SWAP'S `nodesSwapped` WAS THE REQUEST, NOT THE OUTCOME — three occurrences of one defect,
fixed 2026-09-15.** It was `swaps.Count`, so it could never disagree with the caller, and the
answer then contradicted itself exactly where a caller needs it: `nodesSwapped: 8` beside a
`socketsNotOnDiagram` listing five of those eight, with the helper errored and the file correctly
not saved. **`docs/class-method-tooling.md` D1 measured that at ~100 s of wall clock for ~3 s of
LabVIEW and WROTE THE REMEDY DOWN** — *"`socketsNotOnDiagram` should not be populated when
`nodesSwapped > 0`"* — and nothing changed for twelve days, so the identical contradiction turned
up in a cold build as `nodesSwapped: 1` for a swap that matched nothing, and was written up there
as a NEW finding. **A remedy recorded as a recommendation is not a fix; it is a note for someone
who will not read it.** Same shape as `dwarnCount` being halved by hand in prose while the counter
kept lying — *fix the thing that produces the number*.

The rule now: **an errored helper landed NOTHING**, because a `Replace` that fails leaves its error
on the wire and that stops `Save.Instrument`, so the file on disk is untouched whatever happened in
memory; otherwise the count is the sockets the helper actually FOUND. `nodesAsked` keeps the
request visible beside it.

**TWO MORE THINGS THE SAME ANSWER NOW CARRIES, both of which had been re-derived by hand.** A node
**already pointed at a class member carries its QUALIFIED name** — a second swap over one diagram
must say `Centrifugal Pump.lvclass:Read Last Event.vi`, and the bare name matches nothing, measured
twice before anyone wrote it into the tool. And **`diagramSubVis` lists what the diagram actually
has**: the helper has reported those names all along as `node names found`, reachable only inside
the swap step's sub-answer — which the default `verbose: false` STRIPS — while the note told the
reader to take names from it. **The advice arrived inside the thing it was warning about**, the same
shape `lvai_aixml_reference` section 8 was caught by. Finally, **`Error 1055` is
`errorKind: noActiveProject`** rather than a bare number beside an Invoke Node's name, because
`{LV.SubVI}` `Replace` is a silent no-op outside the IDE's own application instance — and
**`lvai_run_lunit_tests` leaves NO active project**, so a swap issued straight after a test run
lands there every time. `docs/cold-build-pumpstand.md` §4.

**AN INTERFACE'S OVERRIDES BELONG IN THE SAME STRETCH OF WORK AS THE CLASS'S OTHER METHODS, and
only ONE check sees it when they do not.** Measured 2026-09-15 on a cold build: a class implementing
an interface whose override had not been written yet had `Add Sample.vi` answer **`execState 0`,
eBad, "VI has an error of type 8"** - while `lvai_add_class_method` said `ok: true`,
`terminalsRetyped: 2`, `verifiedOnDisk: true`, `lvai_swap_subvis` said `socketsLeft: 0` with all
four `callTargets` correct, and the lint was clean. **A missing override breaks EVERY member of the
class**, not the method you are looking at, so the broken VI does not name the cause. The A/B is
clean - the same VI went 0 to 1 the moment the override landed and nothing else changed. The file-
level checks are all right about what they check; **`lvai_exec_state` is the only cheap thing that
answers the question they do not ask.** `docs/cold-build-filterbench.md` §2.

**AND A CARAYA FAILURE NAMES THE CASE AND NOTHING ELSE - a real difference from LUnit, measured
2026-09-15.** Caraya's JUnit report writes the literal string `"FAIL"` as the failure body, where
LUnit's `Pass If Equal.vim` writes `Expected:… / Actual:…` into the same place - which is why
`lvai_run_lunit_tests` can promise "there is nothing to look up" and nothing equivalent can be
promised for Caraya. Not a defect in either tool; a property of the frameworks' own reports, and
worth weighing when the framework is still open, because **a Caraya failure costs a diagnosis that
the same failure under LUnit does not.** The runner's `error out` answers **7002** for a failed
suite and `0` for a green one, which is the documented pass/fail signal rather than a fault.

**A TOOL TESTED AGAINST A PLAUSIBLE FIXTURE IS NOT TESTED.** Both tools that failed on their first
real use, 2026-09-03, failed this way and nothing else. `lvai_bind_class_fields` read
`VCTP/TopLevel` index 1 as the field cluster, which is right for an EXPORTED `.ctl` and one level too
high for the class private data control it exists for — index 1 there is a `TypeDef` wrapper holding
the cluster labelled `Cluster of class private data`. Its unit tests passed because they were written
against the exported shape. `lvai_generate_method_test` left the method's `required` inputs unwired
and answered `ok: true` for a suite Caraya refused with `7101, not in an executable state`, because
AIXML enforces `required` against what the CALLEE declares and the socket declared no such terminal.
**Build the fixture by unwrapping the real artefact** — `docs/class-method-tooling.md` §4b has both,
including why the descent must be through `TypeDef` and not through "a single cluster child".

Pylabview cannot compose a typedef heap object where none exists; and re-pointing one that ALREADY
exists is **not** the cheap label substitution it looks like — measured 2026-08-28, the typedef's file
name sits 12 times in `VCTP` and 3 more in `VITS`, a block pylabview cannot parse and copies through
unchanged. Untested either way; do not promise it — and with `Replace` available there is now little
reason to try.
`docs/aixml-reference.md` §5 and `docs/lvclass-creation.md` §3 have the measurements.

**This clause used to name `Event Structure` and `Timed Loop` as those quiet cases, and both are
loud.** `Timed Loop` returns `errorCode 1`, `Unsupported node type: Timed Loop`, by name.
`Event Structure` returns `errorCode 1` too — re-measured 2026-08-22 on `State Machine
Fundamentals.vi`, `Event Data Node: Cluster is invalid or empty` plus `Event Structure: One or more
event cases have no events defined.` For `Event Structure` the export is faithful, `CaseFrame`s and
event specifiers included; it is the generator that cannot read one back. **But "cannot read one
back" is too strong, corrected 2026-09-10.** `ConvertAIXMLToVI` KEEPS every frame and
everything inside it - `diagramList`, `dataNodeList` and `filterNodeList` all hold their
count - and collapses only `EventNodeEvents` to a single Timeout spec. So an event structure
survives an AIXML edit and only its REGISTRATION has to be written back, one
`pylv-set-event-spec.py` call per frame. That makes a VI with a front-panel event structure
fully editable through AIXML, which this file has said twice that it is not. **A NEW
frame is authorable as well** - the frame count follows the number of `CaseFrame` elements
in the document, measured by taking a three-frame export to four - so an event structure can
be EXTENDED, not merely preserved. **And it works FROM SCRATCH too** - three
frames authored in a document that was never a VI came out as three, `execState 1`, so the
generator cares only about the `CaseFrame` count and not about where the AIXML came from.
From scratch the `ddoUID`s are even the uids you wrote, which removes the heap lookup; what
you give up is the template's panel STYLING and positions, which AIXML cannot express. The measurement
that said otherwise was taken on a ONE-frame structure, where "frames lost" and "specs lost"
are indistinguishable. `docs/labview-vit-templates.md`. So Check A catches both by
name and their Check B entries are belt and braces. The `[0] Timeout` detail belonged to `Timed Loop`
alone and had drifted onto both. Corrected in `experiments/pylabview/ROUTING.md` §2, which
contradicted `FINDINGS.md` §3.11 on this for two commits.

**A USER EVENT CARRIES DATA AND THE HANDLER READS IT — that is the DEFAULT, not the ambitious
version.** The user's rule of 2026-09-11, given twice. First by hand-correcting a generated
producer/consumer whose user-event frame pulled its payload out of front-panel **Local Variables** —
*"Es ist aber die Idee eines User Events, dass die Daten über das Event mitgegeben werden"* — and
again after a demo was built that deliberately avoided the payload because generation could not
express it. **Designing around the gap produced an example that misses the point of the construct.**
A user event used only as a trigger is a real pattern and needs a reason; it is not the default.

So: design the frame to read the payload, then make the toolchain reach it.
`ConvertAIXMLToVI` drops the field selection, so the route is a labelled placeholder constant wired
into a **prim** input plus `lvai_set_event_data_fields` as a third build step — and a front-panel
Local Variable is never the substitute, because it holds what the panel has at that instant rather
than what the event carried. `scripts/aixml-skeletons/user-event-two-loops.md` is the worked example.
**On the `pylabview` backend none of that detour is needed** (2026-10-10): our composer writes the
user-event spec, the wire onto the dynamic event terminal and the payload field in one compose - the
skeleton runs `Ticks Received = 5`, a variant only the payload can stop stopped on it, and a cluster
payload is read element by element, and several user events may share one registration. **The gRPC
route finishes several user-event frames too, since 2026-10-11** - it refused them until then:
`dynIndex` is the event's position among the registration's items, the generation step writes it
per frame, and `lvai_wire_dynamic_events` reads it off the VI BEFORE its wiring save destroys it.
Measured with the frames in the opposite order to the registration: the run counted right, and a
copy with the two frames swapped counted 0. A CONTROL REFERENCE as the source composes too, the event read off
the frame that names it and the code off a surveyed (class, event) table - and **registering for a
front-panel object's events needs the VI's panel OPEN**: closed, `Register For Events` answers
`Error 1001` and the Event Structure waits for ever, LabVIEW's own save of such a VI included.
`docs/aixml-backends.md`.

**FOR A FRONT-PANEL EVENT THERE IS A CHEAPER ROUTE, AND IT DOES NOT GENERALISE TO A USER EVENT.**
A control terminal placed inside its own event frame already carries the value the event just
produced, so a front-panel frame needs **no `Event Data Node` at all** — measured 2026-09-16, a
`Not` on the control and a subVI call taking the cluster both worked with every data node deleted,
and that removes `lvai_set_event_data_fields` from the build entirely. It is worth reaching for
because wiring `NewVal` into a subVI `Call` is not reachable at all: the same measurement answered
`dataFieldsDroppedAndWired: ["NewVal","OldVal"]` with validation saying
`required input 'new value' is not wired`, since the field selection is dropped and the documented
repair wants a **prim** input.

**But it is the user's correction of 2026-09-16 that makes this safe to write down: the shortcut
holds ONLY where a control exists, and A USER EVENT HAS NONE.** Its payload lives in the
`Event Data Node` and nowhere else, so for a user event the placeholder-constant plus
`lvai_set_event_data_fields` route above is not one option of two — it is the only one. The two
cases look alike on a diagram, which is exactly why the shortcut has to be stated with its
boundary rather than as a general rule about event structures.

**SO WHEN YOU AUTHOR AN EVENT STRUCTURE, ALWAYS ROUTE THE EVENT REGISTRATION REFNUM INTO IT AS AN
ORDINARY `<Tunnel>` — even when nothing inside the frames reads it.** This is the user's rule of
2026-09-11 and it is the difference between a one-call repair and an impossible one. A `<Tunnel>` on
a `<Structure>` is something AIXML keeps; the wire onto the **dynamic event terminal** is the one
thing it cannot express, and without the tunnel that wire has to be composed across the diagram —
which pylabview cannot do either. With the tunnel, the missing piece is a BRANCH of a net that
already touches the structure, and `lvai_wire_dynamic_events` makes it in one call. An unread
tunnel costs nothing on the diagram, and it keeps the shape identical after every regeneration,
because it lives in your AIXML rather than in LabVIEW's layout.

**The tool works without it, and that is not a reason to skip it.** With no such tunnel it falls
back to the `Register For Events` node on the block diagram and wires straight across the loop
border — LabVIEW accepts that and creates the tunnel itself, measured — but then the tunnel is
LabVIEW's and your source AIXML still does not describe the net reaching the structure. `sourceFrom`
in the answer says which route ran; `tunnel` is the one to design for.

Two consequences worth knowing before you write the frames. **A wire count is not the check**:
branching the tunnel's net gives a wire of three ends, the fallback a fresh one of two, so the tool
judges on the destination terminal having a wire at all. And **only a RENDER shows the result** —
`Auto Route?` defaults to FALSE, and with the default the connection is real in every readable form
while LabVIEW draws nothing. `docs/labview-vit-templates.md` §5a has both measurements.

**"The export is faithful" is an `Event Structure` fact and does NOT generalise. For a `Timed Loop`
the export is lossy.** Measured 2026-08-22 on a controlled pair: the loop comes back as
`<Structure _name="Timed Loop" count="…" label="…"/>` with **no configuration node on either side** —
so AIXML never carries the timing at all, and two VIs whose binaries differ by 3 703 bytes produced
exports that were byte-identical apart from the VI name. Do not reason about a Timed Loop's timing
from an AIXML export; there is nothing in it to reason about.

**A Timed Loop's timing is reachable through pylabview — but only where the IDE has exposed the
attribute on the configuration node.** This is the rule to apply before promising anything about
`Period`, `Deadline`, `Timeout`, `Offset`, `Priority`, `Mode`, `Source Name` or `Assigned CPU`:

- **collapsed node** (the default, and what every VI in the experiment happened to have): the heap
  names only `Timing`, `Wakeup Reason`, `Error`, `Structure Name`. The individual fields are inside
  the `Timing` cluster and are **not** reachable. `FINDINGS.md` §3.15 measured exactly this.
- **exposed node**: each attribute becomes a real terminal with its own `TypeID` **and its own
  `DefaultData` carrying the value** — measured `Priority` = 100, `Mode` = 2, `Timeout` = -1,
  `Source Name` = `"Default"`. §3.15's "field values are absent from the parsed XML entirely" is
  false for this case; §3.16 supersedes it.

**Writing a timing value works — but only through the WIRED CONSTANT, never through the terminal.**
This is the single most important thing on this page about Timed Loops, and it took five measurements
and two wrong conclusions to reach:

| where the value comes from | element | writable? |
|---|---|---|
| a **constant wired** to the input terminal | `<ConstValue>` on the `bDConstDCO`, hex text | **yes** — verified through a LabVIEW load *and* re-save, and confirmed by LabVIEW's own AIXML export reading `value="2500"` |
| an **unwired** terminal's fallback | `<DefaultData>` on the terminal | no — LabVIEW overwrites it on its next save |
| a field inside the collapsed `Timing` cluster | `DefaultData`, flattened | no — the rebuilt VI will not load at all |

So the recipe is: **the inputs must be wired in the IDE once** — that is a diagram edit, and adding a
constant plus a wire is composition, which pylabview cannot do (no composing from nothing) and AIXML
cannot express here (its export drops the configuration node). Given the wire, changing the number is
a one-line substitution: find the `ConstValue`, write the new hex, rebuild. `ConstValue` is plain hex
with no MacRoman, no CDATA and no entity escaping, and the file size does not change — none of the
`DefaultData` traps apply. `docs`-side detail in §3.19; §3.17 and §3.18 record the two blind alleys.

**Wiring the inputs also makes the values visible to AIXML**, which §3.16 got too broadly: AIXML is
blind to the configuration *node* and its terminals, but a wired constant is an ordinary diagram
object, so it exports with its name and value — `Mode` even with its five enum item strings.

The two routes that do NOT work, kept because each fails in an instructive way:

| what was patched | result |
|---|---|
| the **collapsed** node's flattened `Timing` cluster | LabVIEW **refuses the file**: `load error code 6: Could not load block diagram` |
| the **exposed terminal**'s own 4-byte `DefaultData` | loads with `errorCode 0`, then **LabVIEW overwrites it on its next save** |

**Because these attributes are WIRED inputs, not stored settings.** A Timed Loop's `Timeout` is an
input terminal; a value reaches it from a constant or control wired to it on the diagram.
`DefaultData` is only the fallback for an unwired terminal, and LabVIEW treats it as its own to
regenerate. Editing it changes nothing and does not survive. Setting a timeout for real means the
value must arrive **on a wire** — so the IDE is needed for the wiring, once, and nothing more:
after that the number lives in `ConstValue` and is ours. §3.18 has the reasoning, §3.17 the two
blind alleys, §3.19 the working edit.

**LOGIC inside a construct AIXML refuses is reachable too — through a subVI `Call` used as a
slot.** This is the general escape from "AIXML cannot author it, pylabview cannot compose it", and
it is worth reaching for before declaring anything impossible:

- AIXML refuses a `Timed Loop` even hand-authored (`Error 53`, `Unsupported node type`), and
  pylabview adds no nodes and no wires. So logic *inside* the loop looks unreachable.
- It is not, once a person has put **one subVI `Call` inside the construct** in the IDE. That Call
  is a socket. AIXML authors the plug — a subVI, with no restriction on its contents — and
  `scripts/pylv-retarget-subvi.py` swaps which plug sits in it.
- **Verified 2026-08-22**: a Timed Loop's Call retargeted from `alternate.vi` to `alternate2.vi` by
  three text substitutions plus `pylv_rebuild`; LabVIEW's own export then read
  `target="alternate2.vi"` with the loop, its `Timeout`/`Period`, the stop button and the indicator
  untouched.
- The constraint is the **connector pane contract**: same terminal names and types, because the
  heap's wires bind to the pane. Check both VIs with `lvai_connector_pane`, and AIXML-export the
  result — `pylv_rebuild` reporting `ok` says nothing about whether the swap was sound.

So the IDE is needed **once per socket**, never again for what goes into it. Nothing about this is
specific to Timed Loops; it applies to any construct the generator refuses, `Event Structure`
included. `scripts/templates/README.md` has the substitution sites and the measurement.

**Two process rules came out of getting this wrong**, and they generalise well past Timed Loops:

- **Ask how a value ARRIVES before hunting where it is stored.** A wired input, a terminal default
  and a dialog field look alike in a heap dump and behave nothing alike. Three measurements went into
  "where is the byte" when the question was "who writes it".
- **`pylv_rebuild` succeeding is not verification.** Read the value back **after LabVIEW has loaded
  and saved the VI** — that is the first moment LabVIEW gets a vote, and it is where `2500` turned
  into something else. `lvai_set_vi_icon` forces that save cheaply (`viResaved: true`).

If you do ever edit a heap payload, two encoding rules apply: **keep the LF line endings** (Python's
text mode turns them into CRLF and all 20 000 lines then differ, hiding the one that changed), and
**let the CDATA wrapper follow the content** — `&#x00;` is literal text inside CDATA but an invalid
character reference outside it.

**Reading those values needs two encoding facts, each of which produced confident nonsense first.**
pylabview renders `DefaultData` as **MacRoman** — byte `0xFF` returns as U+02C7, so a `Timeout` of
`-1` decodes to garbage under latin-1 or UTF-8. And bytes with no printable form are written as the
**literal six-character text** `&#x00;`, not as an XML character reference, so an XML parser hands
them over unresolved. `scripts/pylv-decode-terminals.py` handles both — use it rather than
re-deriving them.

**Do not expect the AIXML route to be the common one when editing.** Measured over 900 VIs of a
production codebase: **70 % call the project's own subVIs**, which AIXML refuses with `Error 53`, and
87 % of all subVI calls go into own code. The same 70 % turns up independently in NI's example corpus
(737 of 1052 regeneration failures). Only **15 %** carry no unsupported construct at all, and that is
an upper bound rather than a promise. `docs/aixml-gap-census.md` has the whole table, including what
is *rarer* than expected — `Timed Loop` was one VI in 900.

**`pylv_route` decides; it does not switch.** A pylabview edit is a surgical change to an object
heap — in one measured case six specific text edits, and they were only knowable because AIXML had
generated a reference VI to diff against. That cannot be synthesised from "add error handling", so
authoring the edit stays yours. `experiments/pylabview/ROUTING.md` §5 lists the six process gates;
the one that has cost the most time is releasing the path from LabVIEW's memory before rebuilding,
because pylabview writes the file happily while LabVIEW keeps serving its stale in-memory copy — so
a verification run confirms the VI you REPLACED.

**Run the whole pylabview cycle through `pylv_apply`, which enforces that order for you.** One call
does close-project → extract → your operations → rebuild → AIXML-export to verify, and the bundle
becomes an implementation detail: deleted on success, kept and named on failure. Call it with **no
operations first** — that mode is read-only, does not close the project, and returns all three
listings (pane `--show`, subVI link table, diagram-comment anchors) in one answer, which is what an
operations array is written from. A malformed operation is refused *before* the extract, by name, so
a typo costs a message rather than a half-applied bundle. It does not relieve you of the connector
pane contract on a retarget, and it says so. Measured 2026-08-25: inspect 1.4 s, a pattern repair
end to end 1.9 s, a retarget plus two comment placements 3.4 s. `docs/bulk-operations.md`.

The rule the tool encodes is still worth knowing, because you will meet it whenever you drive the
scripts directly:

**CLOSE THE PROJECT, not the VI.** `lvai_close_active_project` is the move; this clause used to name
`lvai_close_vi`, and following it literally is what wedged a session on 2026-08-24. `lvai_close_vi`
requires the project to be *active* to work at all, so it leaves the project loaded — and the usual
way to make a project active is `lvai_open_file`, which makes LabVIEW **compile** the VI. From then
on the file carries `VICD` compiled-code blocks (with `BNID`, `CNST`, `GCDI`, `NUID`, `SUID`), and
**pylabview copies those through unparsed** — the same property that makes the round trip lossless
now preserves compiled code describing the state *before* your edit.

Measured on the same VI pair twice over: the round whose bundle had **0** `VICD` blocks generated,
pane-fixed, retargeted, ran and wrote its TDMS and CSV; the round with **3** returned `1039, VI was
aborted` on the first run and wedged LabVIEW on the second — every service port answering
`DeadlineExceeded` while the process still answered the OS, which needed a restart. Nothing about the
heap edits differed. So the order is: **close the project → extract → edit → rebuild → only then let
LabVIEW load it.** A regeneration hitting `Error 1357` is a reason to close the project, never a
reason to open it.

**AND CLOSING THE PROJECT IS NOT ENOUGH WHEN THE VI WAS CONVERTED WITH ITS CALLEES LOADED — the
file already carries `VICD` the moment it is written, so `pylv_apply` STRIPS THE COMPILED CODE on
every edit since 2026-09-29.** Found from a user's crash report blaming a Flat Sequence; reproduced
as a 2x2 A/B here, and the Flat Sequence was not the variable: a `panePattern` rebuild alone gave
`result 0` where the unedited VI gives `8`, with `error out` clean, `execState 1` and every answer
`ok`, while LabVIEW's log read `was trying to execute when it had not been compiled correctly`. On
the user's 64-bit LabVIEW the same route CRASHED. The strip makes the VI source-only, and the saved
file is checked for a leftover `VICD` afterwards, because no session-level reading saw this.
`docs/pylabview-stale-compiled-code.md`.

**Not every working measurement becomes a tool.** A repeatable operation on the user's own LabVIEW
code gets productised — helper file under `scripts/`, an `lvai_*` tool, tests, docs, on its own
branch. A one-shot investigation of NI's internals gets written down instead: `lvai_inventory.xml`
produced its 419-row table in 16 seconds and still stayed a script plus a `docs/` table, because
it only needs re-running after an addon update. When it is genuinely borderline, build the script,
say plainly that it could become a tool, and let the caller decide.

## When a tool call fails

**`An error occurred invoking 'lvai_…'` is OUR message, not the client's.** It is the MCP SDK masking
an exception thrown while binding the arguments, and the detail — exception, stack, the parameter at
fault — goes to the server's **stderr**, where no client looks. Issue #19 concluded the opposite, that
a client rejected the call before it ever reached the server; the first reading of that issue in this
repository agreed with it. Both were wrong, measured 2026-08-14 by driving the built exe over raw
stdio with no client in between: same call, same sentence.

Since then the server answers argument problems with data. A near-miss spelling is folded onto the
declared one (`vi_path` → `viPath`, `max_content_chars` → `maxContentChars`), and a genuinely missing
argument comes back as `{"ok": false, "errorKind": "badArguments", …}` naming what is missing, what
arrived, and every accepted name with its type. So **seeing the masked sentence again means the
wrapper is not in place** — check that `WithArgumentDiagnostics()` still runs last in `Program.cs`,
and read stderr. Detail and the re-measuring recipe in `docs/tool-argument-errors.md`.

**AN ARGUMENT NAME THAT IS NOT DECLARED IS NOW REFUSED BY NAME — it used to be dropped in silence,
and on an all-optional tool nothing downstream noticed.** The fold handles a NEAR miss (`vi_path` →
`viPath`, by normalising `_`, `-` and case); a name that resembles nothing — `path`, `filePath` —
matched no rule and simply vanished, so the tool ran with everything empty and LabVIEW answered
about the wrong thing. Measured twice on `lvai_open_file`: 2026-08-27 with `filePath`, and
2026-09-14 with `path`, the second costing **five `Error 7, File not found` answers over three paths
that plainly exist, a refuted A/B on the foreground window, and a LabVIEW kill and restart.**
`lvai_open_file` also refuses a call naming NO file, which is the one shape no argument layer can
catch because there is nothing there to misspell.

**AND THE SECOND HALF IS THE ONE THAT ACTUALLY FIRES HERE — measured on acceptance the same day.**
**The Claude desktop client validates arguments against the served schema and DROPS an undeclared key
before sending**, so the server never sees it: from the client the same `{"path": …}` call answers
`received: {viPath: null, …}` from the TOOL's guard, while over raw stdio it answers
`unrecognised: ["path"]` from the argument layer. So from a client a made-up name and an empty call
are **indistinguishable**, and the argument-layer refusal is unreachable. It is still worth having —
nothing in the MCP contract makes a client strip unknown keys — but **a tool whose parameters are
ALL optional needs its own guard for "these arguments ask for nothing"**, because that is the shape
no argument layer can reach. `docs/tool-argument-errors.md` has both routes side by side.

**AND THE SAME SILENCE LIVES ONE LAYER IN, INSIDE ANY `casesJson`.** The argument wrapper guards a
tool's **MCP arguments**; a case list arrives as a JSON STRING it never inspects, so an unknown key
there was exactly as silent as an undeclared argument used to be. Measured 2026-09-15: two test
agents independently reached for a plausible `expectFieldValue` on `lvai_generate_method_test`, had
it discarded, and got **`ok: true`** for a suite whose assertion asserted the OPPOSITE of the one
asked for — `writeField`+`value` pins that the field SURVIVED the call, and the method under test was
a `Zero` whose whole job is to overwrite it, so the suite pinned `12.5 == 0`. Both fell back to
hand-authored AIXML for the one test in each suite that mattered most.

Unknown keys are refused by name there now, with the accepted set listed, and **deliberately not
folded onto a near miss** — folding is a second behaviour that can itself be wrong, and the measured
defect is the silence. A **recognised** key with the wrong value kind was the same fault from
another side: `expectErrorCode` was read only as a JSON number, so a quoted `"-200099"` vanished,
and every other value in a case IS a string. **Refusing a key that names a real capability would
only move the cost**, so `expectFieldValue` became a fourth case shape at the same time — fifteen
lines, because the generator already authored the expected literal and merely reused the written
constant on purpose, which is right for a round trip and wrong for a method that changes the field.
The default LABEL had to move with it (`Reading survives Zero` would document the opposite), and a
Caraya failure body is the literal `"FAIL"`, so the label is very nearly all a reader gets.
**ALL THREE `casesJson` TOOLS REFUSE AN UNKNOWN KEY NOW** — `lvai_generate_test` accepts
`label`/`inputs`/`expect`, `lvai_generate_class_test` accepts `field`/`value`/`label`/`type`, and
the check is **one** implementation, `TestTools.RejectUnknownCaseKeys`, with the method-test tool
moved onto it. Three copies of one rule drift, and this repository has paid for that already:
`AixmlCheck.SafeUidBase` and the lint's ceiling disagreed for days while telling readers their
compliant files were wrong. Two things made the extension safe rather than a new defect. **The
accepted set was read out of each parser IN FULL, never grepped** — a set one key short refuses a
legitimate call, which is worse than the silence it replaces, and two grep patterns had already
given two different answers. And **each refusal carries a hint naming the tool that CAN do the
thing** (the class-test one points at `expectFieldValue`), because refusing without saying where to
go only moves the cost. Nothing has been measured going wrong on those two; the rule is applied
where the same hole exists so the three answer alike. `docs/cold-build-torquebench.md` §4.

**AND A `default` IN THE SERVED SCHEMA MADE THE CLIENT DEMAND THE ARGUMENT - measured 2026-09-16,
fixed the same day.** `MCP error -32602 ... "expected": "nonoptional"` on a parameter that has a C#
default and was omitted, six times in one build across five tools. **The schema was RIGHT**: dumped
over raw stdio, `required` held only the genuinely required names and **not one defaulted parameter
appeared in any `required` array across all 75 tools** - so `required` was never what the client was
reading. The discriminator is the `default` KEY, and the session carried its own control: the
`lvai_*` tools were the only ones emitting `default` and the only ones refusing an omitted optional,
while `Bash` (`timeout`) and `Agent` (`model`) declare theirs with no `default` and take an omitted
one happily. `ClientSchema.WithoutDefaults` now strips it from what is served and folds the value
into the DESCRIPTION instead - `default` is an annotation in JSON Schema, so this constrains nothing
and `required` is untouched, and the wrapper keeps diagnosing against the ORIGINAL schema so a
refusal still prints `integer, default 180`. **A client-side refusal never reaches the server**,
which is why no argument layer or tool guard could ever have answered this one.
`docs/tool-argument-errors.md`.

**AND A NEW PARAMETER CANNOT BE ACCEPTANCE-TESTED IN THE SESSION THAT ADDED IT.** Measured
2026-09-15 on `lvai_close_active_project`'s new `projectPath`: seven closes, every one answering
`reason: "noProjectPathGiven"`, **not one sweep run** — while the DLL carried the new strings and
the server process had started two minutes AFTER that build. The server was never the problem. A
client fetches the tool list **once, at session start**, and validates against that copy, so a key
declared later is stripped before sending and the server sees a call that never had it. Restarting
the server changes nothing; only a new session re-fetches the schema. Two consequences worth
carrying: a `reason` naming a missing argument must also say that **a session older than the
argument cannot send one**, because it is read exactly when someone is already confused; and the
first diagnosis — "the server process predates the rebuild" — was **refuted by the timestamps while
recommending the right remedy anyway**, which is the `"only a restart fixes it"` shape all over
again. Plan the acceptance test for after the restart, and until then say the wiring is untested
rather than implying it works.

**ACCEPTED in the next session, and the control is the half that made it mean anything.** With the
client restarted the parameter appeared in the served schema, and three arms settled it: with
`projectPath` the sweep answered `swept: true` and removed the `<userlib>/LV_MCP` socket by name
while the `/&lt;vilib&gt;/Astemes/LUnit/Test Case.lvclass` entry survived a real LabVIEW
`Save` -> `Close` -> sweep; **without** it a re-added stray SURVIVED, proving the sweep is gated on
the argument rather than accidentally always-on; and with nothing active it answered
`nothingWasClosed` and left the file alone. That first arm is also **the first time the `<vilib>`
data-loss fix has been exercised against a live LabVIEW save** — every earlier check was read-only.
**Build the fixture out of files that EXIST**: a project entry whose file is missing opens a modal
search dialog on load, and a modal stops the whole gRPC service, so the dangling case stays in the
unit tests and never goes in front of a live LabVIEW. The `noProjectPathGiven` note now says
outright that a session older than the parameter cannot send one — which had been written down as a
recommendation and changed nothing until it was put in the code.
`docs/cold-build-torquebench.md` §2.

**The process lesson is bigger than the fix, and it is about how this file is written.**
`docs/tool-argument-errors.md` had described the 2026-08-27 failure exactly — and ended it *"this
layer cannot do better on its own"*. **That impossibility claim was an inference, written in the same
voice as the measurements around it, and it is what stopped anyone looking again for 18 days.** The
wrapper holds the schema and the supplied keys in the same method; naming an unmatched key is four
lines. **Write down what was measured and leave the "cannot" out** — a limit stated as a fact is
read as one, and this file's whole method is that a documented measurement saves the next session.
The tool's own description compounded it by explaining a mechanism that does not exist (`filePath`
"is folded onto `viPath`" — it is not, it is dropped), which sends the reader hunting for a path that
was never passed: **when a description explains a MECHANISM, check the mechanism**, because it is
read at the moment someone is already confused.

## When LabVIEW disappears

**Starting LabVIEW through our tools EMPTIES the auto-save store first.** Both
`lvai_ensure_labview` and `LabVIEWMCP --ensure-labview` clear
`<Documents>\LabVIEW Data\LVAutoSave` recursively - files and subdirectories, everything but the
store's own folder - and only when they start LabVIEW themselves; a process already running owns its
own recovery data. `--keep-autosave` / `keepAutoSave: true` opts out.

**The reason is the modal dialog, not the crash.** Leftover auto-save data makes LabVIEW offer
recovery on start, and a modal dialog stops the whole gRPC service until a human dismisses it - which
in an unattended start is nobody. The path is resolved through the Documents *known folder* rather
than built from `%USERPROFILE%`, because Documents is commonly redirected and a hardcoded path would
clear a directory nothing reads.

**It is NOT a fix for the disappearances, and the measurement says so.** With `LVAutoSave` verified
empty, validating an AIXML file naming an uncatalogued VI Server class still killed LabVIEW in eight
seconds, same two `OMAutoClasses` entries, zero new archives. The archives are written when LabVIEW
*starts* and finds leftovers from an abnormal end, so a pile of them counts past crashes rather than
causing the next one - eight in one day looked exactly like a cause and was not.

**A PROPERTY NAME WITH ITS CATEGORY DROPPED KILLS LabVIEW IN `ConvertAIXMLToVI` - measured
2026-10-10, 4 of 4.** `fields="read+Version Number"` on `{LV.Application}`, where the name is
`Application\3AVersion Number`: no error comes back, LabVIEW is gone, and its log reads `Insanity
detected in heap BDHP ... {id } (0x4)` then `DAbort ... Fatal insanities(0x00000004) exist in
ReportInsanities` (`fpsane.cpp`). The one-word correction converted, `errorCode 0`, `execState 1`.
**Only that class and that shape were measured** - not another class, not an invented name with
no category match, not `ValidateAIXML` on the same document. So `lvai_check_aixml` answers
`propertyNameUnknown` as an ERROR exactly for that shape (unknown in the catalogue AND in
`docs/vi-server-aixml-names.tsv`, the names NI's exports and our helpers really use, while a known
name of the class is `Category:` + it), and `fix` writes the full name when only one fits - the
crashing name fits TWO, `Operating System:Version Number` being the other; any other unknown Property
or Invoke name is a WARNING with the nearest known one, because both lists are incomplete.
**`lvai_convert_aixml_to_vi` and `lvai_validate_aixml` refuse such a document BEFORE the RPC**
(`propertyNameWouldCrashLabview`; `allowUnknownPropertyNames` overrides) - a check that only
reports after the call is a post-mortem. `scripts/aixml_lint.py` reads the same four tables.
`docs/aixml-reference.md`, "A wrong PROPERTY name can kill LabVIEW".

**THE UID BASE IS 4200, AND TWO IMPLEMENTATIONS OF THAT RULE DISAGREED FOR DAYS.**
`AixmlCheck.SafeUidBase` is 4200 and `scripts/aixml_lint.py`'s `LOW_UID_CEILING` was 5000, so the
lint flagged `uid-low` on every file the generators themselves emit — and its own comment argued
the ceiling MOVES (42 to 163 observed over 132 blocks), which is true and does not support 5000.
Settled 2026-09-14 by measurement on a LabVIEW up ~50 minutes, **with a control, because a probe
that detects nothing proves nothing**: four elements at uids 4200-4230 moved `dwarnCount` 7 → 7,
the same four at uids 10-13 moved it 7 → 11, one event per element, and the control's own message
named the live ceiling — `max: 69 sat: 67`. So 4200 clears the highest observed ceiling by 26×; the
lint is now 4200 too. **Keep the two equal**: a second implementation that disagrees is worse than
either alone, and this one spent days telling readers their compliant files were wrong.

**MOST OF A COLD BUILD'S DWARNS ARE OURS, and they come from uids inside LabVIEW's RESERVED RANGE.**
Measured 2026-09-07 as a controlled pair — one socket-shaped VI through `ConvertAIXMLToVI` twice,
identical but for four numbers: uids `10,11,12,13` cost **4** warnings, `4200,4210,4220,4230` cost
**0**. One warning per element per generation, deterministic. A cold four-class build logged 24 of
them, 60 % of that run's 40 warnings. So `TestTools.UidBase = 4200` now numbers everything the
TOOLS emit — the class-test and method-test sockets, and the suite runner, whose `here`/`strip`/
`array` were being repaired on every build. **The `scripts\` helpers are deliberately NOT
renumbered**: they were measured silent and are generated once, and `docs/labview-crash-signatures.md`
warns against renumbering 39 files on a rule rather than a measurement. It is worth doing not
because the warnings cause anything — unestablished — but because `dwarnCount` saturates and
`looksDegraded` flips with it, so a signature we emit ourselves crowds out the ones that might mean
something.

**AND `dwarnCount` COUNTED LOG LINES, NOT EVENTS, UNTIL 2026-09-08 — so every DWarn figure written
down here before that date is doubled.** NI writes each event twice: a bare line, then the same
message prefixed `source\…cpp(N) : `. Measured with a controlled probe, because one sample cannot
tell a format from a coincidence — four diagram objects at reserved uids log one event each, and
the substring count went 2 → 10 while `) : DWarn` lines and `<DEBUG_OUTPUT>` blocks both went
1 → 5. Exactly 2×. The counter now reports **events**, names the rule in `dwarnCountedBy`, and both
thresholds are halved to keep their calibration: the observed cap of 200 lines is **100 events**,
and `looksDegraded` fires at 25. Ratios and deltas in every earlier analysis stand; only absolute
magnitudes were inflated — the `4` in the paragraph above is an event count, re-measured, and the
`24 of 40` pair is of unrecoverable unit.

**The lesson is the propagation, not the arithmetic: this was ALREADY WRITTEN DOWN and changed
nothing.** `docs/labview-crash-signatures.md` says outright, in the middle of one analysis, that
"`dwarnCount` counts LINES while each event writes two" — halves by hand, correctly, and then no
other passage in that document, none in this file, and not one line of code was brought into step.
Same shape as an embedded document nothing serves. **When a measurement contradicts a number, fix
the thing that PRODUCES the number, not just the paragraph you happen to be writing.**

**A DWARN CLUSTER TAGGED WITH ONE VI IS NOT CAUSED BY THAT VI, and settling it needs an A/B rather
than a fix.** Measured 2026-09-07: a 33-minute class build left 38 new DWarns, *every* one tagged
`[Executing: lvai_close_active_project.vi]` — 15 `DestroyPlatformEvent failed with MgErr 42`, 3
`bad parent in MoveItem`. That helper did leak the project refnum, so the two looked connected. They
are not: building the pre-fix helper (the same AIXML with the one `Close Reference` removed) and
alternating the two over four closes in the same state gave **0, 2, 1, 0** warnings, pre-fix and
fixed alike. And `bad parent in MoveItem` did not reproduce once in those four, so it depends on
what LabVIEW holds in MEMORY — the `Save` adopting every open VI — not on the close's wiring.

Two process lessons, both cheap: **the `Executing:` tag names where the warning was emitted, not
what caused it**, and **two measurements do not separate two distributions whose values are 0, 1 and
2** — after round 2 the reading was "the fix causes them", the exact opposite of the hypothesis, and
just as wrong. `docs/labview-crash-signatures.md`.

**AND THE `Save` BEFORE THE `Close` IS NOT THE CAUSE EITHER — tested, 2026-09-07, seven closes.**
It was the last standing hypothesis, because a project save is documented here as making LabVIEW
adopt every open VI and `bad parent in MoveItem` is a project-tree complaint. Built the helper with
the `Save` node removed and alternated: **with the Save 0, 2, 0, 0; without it 0, 3, 0** — and the
same condition gave 2 and 0 on two runs, so the condition does not determine the count either.
**Keep the `Save`**: it costs nothing measurable, and dropping it re-opens the modal-save-prompt
hazard that stops the whole gRPC service. A `saveFirst: false` option was considered and NOT added.
Two things fell out of it: `MoveItem` did not reproduce ONCE in seven closes, so it needs a
condition none of them created — VIs **generated** while the project is open, rather than merely
loaded or opened, is the only surviving candidate; and **a non-member VI open in the IDE was NOT
adopted by the save**, so "LabVIEW adopts every VI it has open" is at best incomplete as written.

**Read NI's own log, not the Windows event log.** LabVIEW installs its own crash handler: it catches
the fault, writes `%TEMP%\LabVIEW_32_<ver>_interactive_<user>_cur.txt` plus a minidump, and exits.
Windows Error Reporting never sees it, so an empty Application log is **not an alibi**. Measured
2026-08-26 after three disappearances in one session were nearly attributed to the wrong cause on
exactly that reasoning - the event-log query was sound, returning 150 other events, and still said
nothing.

`_cur.txt` is overwritten on the next start, so **copy it before restarting**. Grep it for `DWarn`,
`minidump id` and `Executing:`.

**AND THERE IS A SECOND LOG — the gRPC service is not in LabVIEW, so LabVIEW's log is not its log.**
`%ProgramData%\National Instruments\AIAssistants\Logs`, the user's pointer of 2026-09-17. The
service belongs to the **Nigel Local Service**, a separate process, and it records its own
lifecycle: `Initializing Nigel Local Service`, two `Now listening on:` lines with the ports, one
`Started monitoring for requests.` per feature, and — when it loses LabVIEW —
`Stopped monitoring due to exception. Status(StatusCode="Unavailable", …)` per feature. **That is
the direct answer to `lvai_status`'s `Unavailable` triage without a single gRPC call.** It rotates
at 2 MiB, so take the newest mtime rather than the base name.

**The ports it logs are a hint and not a rule**: measured twice on 2026-09-16 the lvai port was one
above the logged https port (52948→52949, 50773→50774), but an earlier start in the same file logged
its own http and https five apart. Read the real port from `lvai_status`.

**Its SILENCE is evidence too, and it corrected a diagnosis the same day.** When LabVIEW vanished
mid-session, LabVIEW's log stopped four minutes before the last successful call and no minidump
followed, which was read as "no crash evidence, so a clean exit". The Nigel log shows **nothing at
all** for that moment — while it logged six `Stopped monitoring` lines for a shutdown forty-five
minutes earlier. Two shutdowns, two different traces: the right conclusion is *unlike the one this
service did record, and unexplained*, most consistent with the Local Service going too. **An absence
of evidence is only informative once you know the thing writes evidence when it works** — the same
mistake as trusting an empty Windows event log, one layer in.

**And validation is not risk-free, which contradicts how this file describes it elsewhere.** The
signature found twice was NI's own code:

```
source\ole\OMAutoClasses.cpp(74) : DWarn 0x762E6013:
    Out of bounds TypedObjList access (index: -1, nObj: 0)
[Executing: "LV AI Core.lvlibp:VI generator.vi"]   <- called from ValidateAIXML.vi
```

`OMAutoClasses` is the VI Server automation class registry; `index: -1, nObj: 0` is a name looked up
in an empty list and then used as an index. It fires while LabVIEW PARSES AIXML, and every instance
was validating a file naming classes the catalogue does not list - `{LV.LVClassLibrary}`,
`{LV.Project}`, `{LV.Panel}`, `{LV.Cluster}`. Correlation, not proven cause; the crash site is what is
established.

So keep using `lvai_validate_aixml` - it is still the cheap failure path - but know that a helper is
validated **once and then cached** under `%TEMP%\LabVIEWMCP\helpers\`, and do not delete that cache
to force a rebuild unless the AIXML actually changed. A development loop that regenerates every
iteration pays the risk every iteration, which is how three deaths happened in one afternoon.
`docs/labview-crash-signatures.md` has the other crash points, including `Open project application
ref.vi` - the `Project\3AActive Project` route itself.

## Writing things down

**Empirically derived `lvai` behaviour belongs in `docs/`, not only in the conversation.** This
interface is private and undocumented; every measured fact is expensive to obtain and cheap to
lose. Record the measurement *and* the symptom that led to it, so the next reader recognises the
failure rather than re-deriving it.

Correct a document when a measurement contradicts it, and say what the old text claimed. The
call-target table in `docs/aixml-reference.md` once ruled out library-qualified targets; read
literally it argued away 600 usable palette VIs.

## Where the knowledge lives

| Question | Document | Tool |
|---|---|---|
| How do I read or write AIXML? | `docs/aixml-reference.md` | `lvai_aixml_reference` |
| What does `ValidateAIXML` NOT catch? | `docs/aixml-reference.md` | `lvai_check_aixml` |
| Can AIXML carry data NI's format does not know - front-panel layout, say - without breaking gRPC? | `docs/aixml-frontpanel-extension.md` | — only after `</VI>`, or stripped by our server before the RPC |
| How do I check AIXML with NO LabVIEW, before spending a round trip? | `docs/aixml-lint.md` | `scripts/aixml_lint.py` |
| How do I convert, check or RUN a VI WITHOUT NI's gRPC service, or choose which route runs? | `docs/aixml-backends.md` | `backend` on the five AIXML tools, `lvai_exec_state` and `lvai_run_vi_and_read_values` (ActiveX for a running LabVIEW), and since 2026-10-13 on every tool that reaches LabVIEW but NI's own assistant features; `LABVIEWMCP_AIXML_BACKEND` / `--aixml-backend` for the server default; `pylv_status` shows it |
| WHICH LabVIEW does the server work for, with which `-pref` INI and which LVAddons locations (lvpm venvs, issue #99)? What does a start launch? | `docs/aixml-backends.md`, "Which LabVIEW, with which INI" | `lvai_list_labview_installations` (`labviewContext`, `selectionSource`); `"labviewExe"`/`"labviewPref"` in `settings.json` pin it. The `LVAddons.*` keys are OPTIONAL - a missing one is LabVIEW's default, never "no add-ons" |
| What is a DQMH module made of? | `docs/dqmh-patterns.md` | `lvai_dqmh_reference` |
| Do the DQMH tools work with DQMH 7.x, and what changed there? | `docs/dqmh-scripting.md` §10 | every `lvai_dqmh_*` tool - the layout is read off the installation (`DqmhLayout`), classic wrappers stay as they were, 7.x runs their `lvdqmh_*_dqmh7.xml` twins; `dqmhGeneration` in each answer |
| How do I CREATE a DQMH module? | `docs/dqmh-scripting.md` §9f | `lvai_dqmh_new_module` - the type by NAME from the station's catalogue (every answer lists it), files into `<project>\Libraries\<Name>`, verified from the files |
| How do I create a DQMH EVENT with no dialog, and what does it leave unfinished? | `docs/dqmh-scripting.md` §9c | `lvai_dqmh_new_event` - wires the tester's new inputs and saves what the scripting touched; a Broadcast with arguments leaves Main.vi broken until its `#CodeNeeded` call is placed |
| How do I REMOVE / RENAME / CONVERT a DQMH event, rename a module, add an RT tester, drop Do Something, make a module TEMPLATE, or VALIDATE - with no dialog? | `docs/dqmh-scripting.md` §9d, §9e | `lvai_dqmh_remove_event`, `_rename_event`, `_convert_event`, `_rename_module`, `_create_rt_tester`, `_remove_do_something`, `_create_module_template`, `_validate_module` - each reports in `completionNeeded` what Delacor leaves for a person |
| How do I put CODE into a DQMH message frame (the `#CodeNeeded` one)? | `docs/dqmh-scripting.md` §9h | `lvai_dqmh_place_handler` - a handler subVI whose terminals are NAMED after the event's argument and reply fields, wired by name; a Request and Wait for Reply frame leaves Main.vi not executable through its unwired Merge Errors input (VI Server names no cause - the user found it in the IDE), which the handler's error out fills |
| How do I create a DQMH UNIT TEST, and which DQMH functions run without their dialog? | `docs/dqmh-scripting.md` §9, §9a | `lvai_dqmh_new_unit_test` - a generated wrapper calls Delacor's LOADED scripters; the test VI is `execState 0` by Delacor's design (`#CodeNeeded` frames) |
| What is the ACTOR FRAMEWORK made of? | `docs/labview-actor-framework.md` | the actor half is `lvai_create_class` (parent `Actor.lvclass`) + `lvai_create_accessors` + `lvai_add_class_method` for its own methods; its lifecycle OVERRIDES come from `lvai_create_override`, never from `lvai_add_class_method` |
| How do I override Pre Launch Init / Actor Core / Stop Core / Handle Error, and hook a body into it? | `docs/af-override-tools.md` | `lvai_create_override` (NI's provider places Call Parent, which AIXML cannot author), then `lvai_af_add_hook` (`branch`, `series`, `seriesAfter`, `branchFromNode`; refuses an unfed required input and a Handle Error hook before Call Parent), `lvai_af_remove_hook` to take one out - a series hook is BYPASSED (source reconnected to every sink) before the node goes, because a plain delete cuts the class wire and leaves the override eBad. Overrides come after the library and the messages |
| How does an actor BEHAVE at run time - lifecycle, error 43 at Handle Error, helper-loop stop, error propagation? | `docs/labview-actor-framework.md` §19 | — each fact marked NI source / measured here / documented / reported |
| How do I CREATE a library (`.lvlib`), and list a VI at TARGET level in a project? | `docs/library-creation.md` | `lvai_create_library` - NI's `Library.Create` + `Save`, the project entry, description and members in one call, both backends; `lvai_add_vis_to_project targetLevel=true` for a VI directly under My Computer (without it every VI goes into a folder) |
| How do I put a class or VI INTO a `.lvlib`? | `docs/labview-actor-framework.md` §8 | `lvai_add_to_library` — NEVER write `NI.Lib.ContainingLib` by hand: it changes the class's QUALIFIED NAME without relinking the members that call each other by it, and every file-level check stays green while every VI goes `eBad`. NI's `{LV.Library}` `AddItem` + `Save All This Library.vi` writes both halves and relinks |
| How do I create an Actor Framework MESSAGE? | `docs/labview-actor-framework.md` | `lvai_create_message_class` — NEVER author `Do.vi`: a GENERATED override of `Message.lvclass:Do.vi` is `eBad` whatever its diagram, measured down to a pass-through with zero nodes. The tool drives NI's own Message Maker instead |
| How is a `.lvproj` structured? | `docs/lvproj-structure.md` | `lvai_lvproj_reference` |
| Where is access scope recorded? | `docs/lvlib-lvclass-structure.md` | `lvai_lvlib_reference` |
| What can I call on VI Server? | `docs/vi-server-reference.md`, `docs/vi-server-methods.tsv`, `docs/vi-server-properties.tsv` | `lvai_vi_server_reference` |
| Which VIs may a `Call` target? | — (read at run time from the installation) | `lvai_palette_index` |
| Has NI already built this diagram? | `docs/example-corpus.md` (formats; the list is read at run time) | `lvai_example_index` |
| How do I start from an NI `.vit` template? | `docs/labview-vit-templates.md` | — |
| How do I create a MALLEABLE VI (`.vim`)? | `docs/malleable-vis.md` | `lvai_make_malleable` — AIXML alone writes a BROKEN `.vim` and every cheap check stays green, measured with NI's own VIM as control; `lvai_generate_vi` refuses a `.vim` path now |
| What does a working USER EVENT VI look like, end to end? | `scripts/aixml-skeletons/user-event-two-loops.md` | the `.xml` beside it — generated, run and verified, `Ticks Received = 5` |
| How do I add a front-panel CONTROL and register its EVENT? | `docs/labview-vit-templates.md` §5 | `scripts/pylv-add-event-control.py` |
| How do I add a STANDALONE event case to an Event Structure? | `docs/labview-vit-templates.md` §5 | `scripts/pylv-add-event-frame.py` |
| How do I change a string CONSTANT on a diagram? | `docs/labview-vit-templates.md` §5 | `scripts/pylv-set-string-constant.py` |
| How do I generate a VI whose front-panel EVENTS are registered? | `docs/labview-vit-templates.md` §5a | `lvai_generate_vi_with_events` |
| How do I register one event by hand, or strip a generated VI's compiled code? | `docs/labview-vit-templates.md` §5a | `scripts/pylv-set-event-spec.py`, `scripts/pylv-strip-compiled.py` |
| How do I show an Event Structure's dynamic event terminals? | `docs/labview-vit-templates.md` §5a | `scripts/pylv-show-dynamic-events.py` |
| How do I wire a USER EVENT's refnum onto the DYNAMIC EVENT terminal? | `docs/labview-vit-templates.md` §5a, `docs/vi-server-reference.md` | `lvai_wire_dynamic_events` — author the refnum into the structure as an ordinary TUNNEL first, so AIXML keeps the net |
| How does the handler READ the user event's PAYLOAD? | `scripts/aixml-skeletons/user-event-two-loops.md`, `experiments/pylabview/event-data-fields/` (source tree only) | `lvai_set_event_data_fields` — third call of the route; author a labelled placeholder constant into a PRIM input first, and field index 4 is the first payload item |
| How do I give a VI an icon? | `docs/vi-server-reference.md` | `lvai_set_vi_icon` |
| Why do the class housekeeping tools refuse UNSAVED changes, and when is that switched off? | `docs/lvclass-creation.md` §10e | `checkUnsaved` on `lvai_set_class_description`, `lvai_move_to_folder`, `lvai_add_to_class`, `lvai_set_vi_descriptions` - default true, for an EXISTING project where someone may have VIs open; the user's rule of 2026-10-17: in a project this session builds itself, pass false |
| How do I set a CLASS's or LIBRARY's DESCRIPTION? | `docs/lvclass-creation.md` §10a | `lvai_set_class_description` - project OPEN and ACTIVE; text outside CP1252 is refused before LabVIEW (it would be stored as `?` in silence), verified from the saved `NI.Lib.Description` |
| How do I put class or library members into a VIRTUAL FOLDER, or create one? | `docs/lvclass-creation.md` §10b | `lvai_move_to_folder` - project OPEN and ACTIVE; only the owner file changes (no file move, no relink); non-members, accessors inside a property definition and nested paths are refused from the file; verified from the saved owner |
| How do I change VI DESCRIPTIONS without regenerating the VIs (icons kept)? | `docs/lvclass-creation.md` §10c | `lvai_set_vi_descriptions` - many VIs in one call, project CLOSED, `VI Description` + `Save.Instrument`; CP1252 refused up front, verified per VI from the saved STRG resource and an unchanged icon |
| How do I put an existing `.ctl` or VI INTO a class, and keep its callers linked? | `docs/lvclass-creation.md` §10d | `lvai_add_to_class` - a typedef is RENAMED by the add and only LOADED callers relink, so pass the callers outside the class in `callerPaths`; an offline link scan refuses a missed one; only listed callers are saved; verified from the class file and each item's LIBN |
| How do I give a CLASS or LIBRARY an icon, push it onto the members, or check icons by read-back? | `docs/class-icons.md` | both backends; a class's or library's icon is read through LabVIEW ONCE and cached, keyed on its file's `NI.Lib.Icon` line (§7) - `lvai_set_owner_icon` (project closed; saves each member, codes per member), `lvai_read_icons` (pixel compare; LabVIEW writes no PNG into a missing folder or past MAX_PATH and answers 0), `lvai_set_vi_icon keepOwnLayer` (template only, no flattening; unmeasured) |
| How do I keep a SUPPLIED front panel (exam template, customer panel) and still generate the code? | `docs/keep-supplied-front-panel.md` | `lvai_graft_diagram` — generate the program as a SCAFFOLD with the panel's own labels and types, then graft; a supplied diagram with code is refused unless `replaceDiagram` (the old code is discarded). NEW controls: `allowNewControls`, placed by LabVIEW, layout by hand |
| How do I get a BOUND reference to a control AIXML cannot create - a Web Browser control? | `docs/keep-supplied-front-panel.md` §6g, `docs/aixml-reference.md` §8 | `lvai_bind_control_references` — author against a `ref{LV.WebBrowser}` stand-in, graft into the panel with the real control, then bind. For a control AIXML CAN create, write `<Node _name="VI Server Reference" element="<label>"/>` directly |
| How do I put Nigel into DISCUSS mode on a VI or project? | `docs/aixml-reference.md` §14 | `lvai_discuss_file` |
| How do I read a VI's non-string outputs? | `docs/vi-server-reference.md` | `lvai_run_vi_and_read_values` |
| What are a `Call` target's terminals called? | `docs/aixml-reference.md` §8 | `lvai_vi_terminals` |
| Where do a VI's own terminals sit on the pane? | `docs/aixml-reference.md` §2, `docs/connector-pane-patterns.tsv` | `lvai_connector_pane` |
| How do several agents build ONE application without settling its interfaces each for itself? | `docs/build-contract.md` | `lvai_check_build_contract` — `plan` before the first agent (house rules, name clashes, ambiguous calls, build waves, Call skeletons), `verify` after each wave |
| How do I build a new VI, end to end? | `.claude/agents/labview-vi-generator.md` | — |
| How do I change an existing VI? | `.claude/agents/labview-vi-editor.md` | — |
| How do I document LabVIEW code? | `.claude/agents/labview-doc-generator.md` | — |
| How do I create a class and its accessors, end to end? | `.claude/agents/labview-class-generator.md` | — |
| How do I unit-test LabVIEW code, end to end? | `.claude/agents/labview-caraya-unit-test.md` | `lvai_generate_test` |
| How do I run a whole Caraya suite and get one report? | `docs/labview-unit-testing.md` §4a | `lvai_generate_caraya_test_runner` to write it, `lvai_run_caraya_tests` to run it — answers from the JUnit report; the runner's `error out` source names the wrong VI, measured |
| How do I unit-test a CLASS's accessors? | `docs/labview-unit-testing.md` §3d | `lvai_generate_class_test` |
| How do I unit-test a class's METHODS? | `docs/class-method-tooling.md` §3d | `lvai_generate_method_test` — four case shapes: `expectOutput`+`expectValue` for a value the method RETURNS, `expectErrorCode`, `writeField`+`value`, and `expectFieldValue` beside them for a method that CHANGES the field. `inputs` sets ANY input, required or not - a name the method does not have is refused. Calls the real methods directly when the class's project is found |
| What does a cold build of the WHOLE chain look like, and what does it catch? | `docs/cold-build-thermostat.md` | — |
| What does a SECOND cold build catch, and which generators are still wrong? | `docs/cold-build-datalogger.md` | — |
| Do those fixes hold in a real build, and what is still silently wrong? | `docs/cold-build-alarmgate.md` | — |
| What does a build aimed at the PREVIOUS fix's blind spot find? | `docs/cold-build-samplebench.md` | — |
| Do MULTIPLE interfaces and a STATIC interface member really work? | `docs/cold-build-valverig.md` | — |
| Does a fix made TODAY survive a build tomorrow, and what did the build find? | `docs/cold-build-pumpstand.md` | — |
| Does a measurement taken at N=2 generalise to N=3? | `docs/cold-build-kilnrig.md` | — |
| What does testing a class METHOD cost, and how does Caraya's report differ from LUnit's? | `docs/cold-build-filterbench.md` | — |
| Do TWO sibling classes behind ONE interface behave, and where do strays come from? | `docs/cold-build-weighbridge.md` | — |
| Why could a fix made this morning not be tested this afternoon? | `docs/cold-build-torquebench.md` | — |
| What does a whole AGENT-driven build cost, and what DWarns does it leave? | `docs/cold-build-coolantloop.md` | — |
| What does the TYPEDEF flatten cost, and which route should be the default? | `docs/cold-build-mixedrig.md` | — |
| Which attribute is required even on an UNWIRED terminal? | `docs/cold-build-shakerrig.md` | — |
| Why is a `-2628` never a mystery, and what does a queued checker fix cost? | `docs/cold-build-conveyorrig.md` | — |
| How do I write a MULTI-LINE string, an implicit PROPERTY NODE, or an inactivity timeout with no class in sight? | `docs/cold-build-atm-cld.md` | — |
| Can a whole application be built with NO stub files and NO pyLabVIEW, and how are the agents split? | `docs/cold-build-atm-no-stubs.md` | — |
| How do user events, an Event Structure and a class behind an interface build together, and can a class method call its own accessors without a stub? | `docs/cold-build-sensor-monitor-events.md` | — |
| What does an agent-driven PRODUCER/CONSUMER build with a class cost, and what did it find? | `docs/cold-build-atm-agents-pc.md` | — |
| What does a cold CLD build into a SUPPLIED panel cost, and where did the time go? | `docs/cold-build-carwash-graft.md` | `lvai_graft_diagram` |
| Does the graft carry an EVENT STRUCTURE and a NEW control, and what did a producer/consumer build cost? | `docs/cold-build-carwash-pc.md` | `lvai_graft_diagram` (`events`, `allowNewControls`) |
| Can a NESTED typedef cluster in a class be built with no pyLabVIEW, and does AIXML have a typedef constant? | `docs/cold-build-typedef-gdevcon.md` | — |
| Can a generated test call other VIs FIRST - a write before a read? How do I break an ARRAY expectation for a negative control? | `docs/cold-build-atm-agents-3.md` | `lvai_generate_test` `setup` (direct route; every expectation is labelled `expected <n>` and listed in `expectedConstants`), then `lvai_set_constant` with the AIXML literal |
| How do I load SEVERAL callees before a direct Call, and which ones does an `Error 53` want? | `docs/cold-build-atm-agents-3.md` | `lvai_open_file` `viPaths`; `lvai_generate_vi_with_events` names them under `unsupportedSubVIs` |
| How do I list VIs under a folder of a `.lvproj` without breaking it? | `docs/cold-build-atm-agents-pc.md` §2 | `lvai_add_vis_to_project` — never by hand: a file listed twice makes the project answer `Error 74` on open, and `lvai_open_file` refuses one now (`duplicateProjectEntries`) |
| How do I use CONTROL REFERENCES - a bound reference, a typed refnum subVI terminal, a GROUP of references, a Property or Invoke Node on one? | `docs/control-reference-binding.md` (its banner), FINDINGS §7a "Control references - NI's example" | `<Node _name="VI Server Reference" element="<label>"/>`; worked examples t153, t165-t170 in the composer suite |
| How do I MOCK a dependency, for LUnit or Caraya? | `docs/labview-lmock-mocking.md` | `lvai_generate_mock_class` — the source MUST be an interface, and it is checked from the file first because every LMock refusal is a MODAL dialog that stops the gRPC service |
| How do I write an LUnit test, and why can't AIXML do it alone? | `docs/labview-lunit-testing.md` | `lvai_lunit_add_test_method`, `lvai_run_lunit_tests` |
| How do I generate a whole LUnit suite over a class? | `docs/labview-lunit-testing.md` §14, `scripts/templates/lunit/README.md` | `lvai_lunit_scaffold_class_tests` |
| How do I repoint many subVI nodes or class constants? | `docs/labview-unit-testing.md` §3d | `lvai_swap_subvis` |
| How do I change ONE constant of an existing VI - a negative control, say - without regenerating it? | `docs/cold-build-typedef-gdevcon.md` §7, `docs/cold-build-atm-agents-4.md` §5 | `lvai_set_constant` — by label, numeric/boolean/string/enum, an array or cluster as the AIXML literal, a string with line breaks; verified from a fresh export |
| Why do the cases of one generated test fail by turns, and how does a METHOD test reset a fixture first? | `docs/cold-build-atm-agents-4.md` §3, §4 | the cases of one test VI RUN IN PARALLEL - `lvai_generate_test` and `lvai_generate_method_test` refuse a fixture path a setup writes in one case and another case uses; both take `setup` |
| How do I generate several VIs from AIXML at once? | `docs/bulk-operations.md` | `lvai_generate_vis` |
| Why did a tool call fail with no detail? | `docs/tool-argument-errors.md` | — |
| WHICH RELEASE is this install, and do the plugin and the zip differ? | `docs/release-versioning.md` | `LabVIEWMCP --version`, `lvai_status`/`pylv_status` (`serverVersion`), `scripts/Compare-Installs.ps1` |
| What must a release TAG look like? | `docs/release-versioning.md` §4 | `scripts/Assert-ReleaseTag.ps1` |
| Is what is PUBLISHED actually the workflow's artefact? | `docs/release-versioning.md` §2a, §2b | `scripts/Assert-PublishedRelease.ps1` |
| How do I generate a VI in one call? | `docs/bulk-operations.md` | `lvai_generate_vi` |
| How do I run a whole pylabview edit in one call? | `docs/bulk-operations.md` | `pylv_apply` |
| A pylabview-edited VI returns a WRONG result with no error, or crashes 64-bit LabVIEW | `docs/pylabview-stale-compiled-code.md` | `pylv_apply` strips the compiled code since 2026-09-29. Check a file by its OWN resource map (`RsrcMap.Lists`), NOT a byte grep for `VICD`: a VI that embeds a malleable VI carries the instance's VICD inside its VINS block - an AF message's `Do.vi` does, and a grep called two source-only `Do.vi` compiled on 2026-10-17 |
| A VI with NETWORK STREAMS fails on the pylabview backend, or will not generate on gRPC | `docs/network-streams.md` | fixed in `patches.json` (`variant-consolidation-*`); NI's converter refuses Write/Read Single Element, the composer builds them, and property nodes on tag refnums (endpoint, DAQmx, nisyscfg) since the same day; `buffer size` is a required input |
| `no part for a <X> refnum (the harvested one is <Y>)` on the pylabview backend | `docs/aixml-backends.md`, "A user-defined TAG refnum is CLASS-specific" | a `ref{GenClassTag.<Ident>.<TypeName>}` control, indicator or CONSTANT needs a part of its OWN class - the pane and the constant have different donors, so the two refuse differently. DAQmx (`NIDAQ`) was added 2026-10-27; a further class is a `harvest_parts.py` run over NI's gRPC build of a probe like `experiments/aixml-without-grpc/probes/ptypes-nidaq.xml`. A tag refnum's PROPERTY NODES were never the gap |
| An IVI driver's instrument handle (`ref{IVI.niRFSA}`) on the pylabview backend | `docs/aixml-backends.md`, "An IVI instrument session" | composes since 2026-10-30 - control, indicator, constant (with its resource name) and the wire between driver calls; one part serves every driver (only `typeClass` names it), only niRFSA measured. PROPERTY NODES on it too: rows from `experiments/aixml-without-grpc/learn_ivi_props.py`, keyed by every name NI uses for a code. With the complex waveform (`complexdoublewaveform`), the NI-TClk session wire, a For Loop's conditional stop and an uninitialized shift register also closed, 28 of the 35 niRFSA examples compose and load clean - the other 7 need NI-RFSG. A simulated niRFSA session killed LabVIEW in NI's own build - not a test route |
| A composed VI is `execState 0`, or `Error 1013, Cannot load front panel`, with no missing link | `docs/aixml-backends.md`, "a WAVEFORM CHART with no clean part" | a PANEL part cut from a whole NI example can carry state an AIXML control does not (`denylist.json`). Bisect by composing one probe per object that carries a `style=`; the same type with no `style=` picks another donor and is the control arm. The remedy is a CLEAN part - declare the missing slot in `experiments/aixml-without-grpc/probes/pgraph.xml`, build it on gRPC, `harvest_parts.py --clean`. `lvai_exec_state` opens a VI without its panel, so only `lvai_open_file` shows the 1013 |
| When is pylabview the route, not AIXML? | `experiments/pylabview/ROUTING.md` (source tree only) | `pylv_route` |
| How much of a codebase is outside AIXML? | `docs/aixml-gap-census.md` | — |
| Where does a session's time actually go, and what should we build next? | `docs/workflow-economics.md` | — |
| How is a `.ctl` built or changed? | `docs/pylabview-controls.md` | `pylv_extract`, `pylv_rebuild` |
| How do I unit-test generated code? | `docs/labview-unit-testing.md` | `lvai_generate_test` |
| How does a GENERATED VI call my own code? | `docs/labview-unit-testing.md` §3a | `lvai_placeholder_subvi` |
| Can a `Call` reach my own code DIRECTLY, if it is open in LabVIEW? | `docs/aixml-call-loaded-vi.md` | `lvai_generate_vi` — open the target (or one member of its class) with `lvai_open_file` first; it converts past the `Unsupported SubVI` refusal and gates on executability. `lvai_validate_aixml` alone always refuses it. Plain VIs and class members measured; a `.ctl` is not accepted |
| How do I create a `.lvclass` and its private data? | `docs/lvclass-creation.md` | `lvai_create_class` — a TYPEDEF field in the same call with `typedefFieldsJson`, placed with `typedef.<name>` in `fields`; `lvai_describe_class` reads each field's DEFAULT, each member's dispatch and the typedefs on each member's pane back |
| How do I create an INTERFACE and script its methods? | `docs/lvclass-interfaces.md` | `lvai_create_interface`, `lvai_create_class`'s `parentInterfaces`, `lvai_add_class_method` |
| What does a class inherit from, and who may call what? | `docs/lvclass-creation.md`, `docs/lvlib-lvclass-structure.md` | `lvai_describe_class` |
| How do I add a FIELD to a class that ALREADY has members? | `docs/lvclass-creation.md` §9 | `lvai_add_class_field` — `lvai_create_class` only CREATES and its `overwrite` drops every member, so this looked unreachable and cost a method written to take a value and NOT store it. It is the SAME provider on the same route, and it APPENDS — measured on a fixture with accessors before it was run for real |
| How do I create a class's accessor VIs? | `docs/lvclass-creation.md` §5.1 | `lvai_create_accessors` |
| How do I turn a generated VI into a class METHOD? | `docs/class-method-tooling.md` §3c | `lvai_add_class_method` |
| Is this `.ctl` a typedef, and what does it wrap? | `docs/class-method-tooling.md` §1a | `lvai_describe_ctl` |
| How do I bind typedefs onto a class's private data fields? | `docs/class-method-tooling.md` §3b | `lvai_bind_class_fields` |
| How do I bind a TYPEDEF onto a class's private data field? | `scripts/lvpdc_README.md`, `docs/vi-server-reference.md` | `scripts/lvpdc_*.xml` |
| Why does my generated call have COERCION DOTS? | `docs/typedef-constants.md` | `lvai_coercion_dots`, `lvai_bind_typedef_constants` — a dot on a VARIANT input is `intoVariant` and not a finding |
| A coercion dot whose source is a CONTROL, not a constant | `docs/typedef-disconnect.md` §13a | `lvai_bind_pane_typedef` — `lvai_bind_typedef_constants` finds its target by CONSTANT label and cannot reach a pane control. Needs the owning `.lvclass`, and gates `ok` on the SAVED FILE |
| How do I CREATE a typedef `.ctl`, with typedefs inside a cluster? | `docs/cold-build-typedef-gdevcon.md` | `lvai_create_typedef` — VI Server alone, verified from the saved file. Create inner typedefs first; `elementTypedefsJson` binds the cluster's elements in one run |
| NI's accessor wizard answers `Error 1061` on a typedef field | `docs/typedef-disconnect.md` §13 | `lvai_resave_ctl` — a flag-patched `.ctl` still carries the generator's connector pane; `lvai_describe_ctl` flags it as `needsLabviewSave` with `wrappedType: Function` |
| How do I FIX a connector pane without regenerating? | `docs/connector-pane-repair.md`, `docs/connector-pane-typecodes.tsv` | `scripts/pylv-conpane.py` |
| How do I put a diagram comment WHERE I MEAN? | `docs/diagram-comments.md` | `scripts/pylv-place-labels.py` |
| How do I LOOK at a diagram I just changed? | `docs/diagram-comments.md` | `lvai_render_diagrams` |
| How do I check that an event-driven VI REACTS, not just that it starts? | `docs/cold-build-atm-agents-7.md` | `lvai_run_vi_and_read_values` `runForMs` + `signalsJson` |
| What does LabVIEW look like from OUTSIDE - processes, dialogs, unsaved windows - and which VIs in memory carry UNSAVED changes, in which application instance? | `docs/labview-state.md` | `lvai_labview_state` (no LabVIEW call, a screenshot per possible dialog), `lvai_vis_in_memory` (`context` main / project / addon / all - a VI lives in ONE instance, and the fork read only NI's add-on's) |
| WHY is a VI broken - what does LabVIEW's Error List say? | `docs/error-list.md` | `errors` in every executability answer (`lvai_exec_state`, `lvai_generate_vi`'s `execState` step, the test generators, `lvai_convert_aixml_to_vi`) - the Error List's own lines for that VI, read from disk; `lvai_error_list` for every broken VI IN MEMORY, main instance and the active project's, run over ActiveX because through NI's service it sees the addon's instance and answers an EMPTY list |
| Why does a consumer loop act on stale panel values? | `docs/cold-build-atm-agents-7.md` | `lvai_check_aixml` `controlReadBeforeWait` |
| Why does LabVIEW's exit ask to save dozens of `LVMCP Validate` VIs, or the Error list show them, and can they be closed? | `docs/scratch-vis-in-memory.md` §2a | — safe to discard; the fixed name still piles up as `LVMCP Validate2` … `12`, and their windows and dialogs can report themselves invisible |
| Is this block diagram too BIG, and which stretch goes into a subVI? | `docs/diagram-size.md` | `lvai_check_aixml` `diagramChain` before generating; `diagramSize` in the answer of `lvai_generate_vi` / `lvai_generate_vi_with_events` after |
| How do I lay out an existing block diagram ORDERLY - after NI's Clean Up Diagram wrecked it, or a large VI by hand? | `docs/diagram-layout.md` | `lvai_layout_diagram` - our engine, not `BD.CleanUp`: data-flow columns, ONE straight error rail along the bottom, parallel loops stacked, comments moved with their anchor, structures sized by `Frame Size`; saves in place with a backup. The automatic `cleanUpDiagram` step of every generated VI since 2026-10-16. As an agent task it is `labview-vi-editor`, Phase 0b |
| Can a customised PICTURE button or PICTURE ring be built from a base control? | `docs/frontpanel-picture-controls.md` | — probe only (`experiments/picture-controls/`): `lvai_create_typedef` base + a pylabview heap edit; loads, prints, clicks and survives a LabVIEW save like the original. For a Silver-push-button family only images are swapped into existing parts (`swapparts.py`), LabVIEW makes the text part itself; with the font table and the decal moved into part 88 two buttons print byte-identical. Mechanical action = `objFlags` bits 0x20000 latch, 0x40000 when released, measured in a running VI |
| Can I read a Timed Loop's `Timeout`, `Period`, …? | `experiments/pylabview/FINDINGS.md` §3.16 (source tree only) | `scripts/pylv-decode-terminals.py` |
| How do I SET a Timed Loop's timing? | `scripts/templates/README.md` | `scripts/pylv-set-timedloop.py` |
| How do I put LOGIC inside a Timed Loop or Event Structure? | `scripts/templates/README.md`, "the slot pattern" | `scripts/pylv-retarget-subvi.py` |
| What did the pylabview experiment measure? | `experiments/pylabview/FINDINGS.md` (source tree only) | `pylv_status` |

The seven documents served by an `lvai_*_reference` tool are **embedded in the assembly** and
byte-verified on every build, so a binary-only install answers the same questions. See "Installing
on another machine" in the README — which now ships too, rather than being named and left behind.
`docs/example-corpus.md` is deliberately not *embedded*: it records how the example data is stored
on disk, which the index reads for itself, so no tool has to hand it out at run time. It is still
**copied** with the rest of `docs\`, so it is readable on any install; not embedding it and not
shipping it were run together in this paragraph until 2026-08-23.

**Editing an embedded document needs no copying anywhere — only a rebuild.** The `.csproj` includes
the file itself (`<EmbeddedResource Include="..\..\docs\aixml-reference.md" …/>`), so there is no
second copy to keep in step, and `EmbeddedDocumentIsByteIdenticalToTheFileInDocs` fails if one ever
appears. `CLAUDE.md` is both embedded and copied to `claude\CLAUDE.md`; everything under `scripts\`
is copied with `PreserveNewest`. So a new helper script ships as soon as it is written.

**EMBEDDED AND SHIPPED ARE DIFFERENT THINGS, and conflating them cost nine dangling pointers.** An
embedded resource lives inside the DLL and is reachable only through whatever tool serves it, so a
document that is embedded but unserved is invisible on a binary-only install — and a document that
is neither is not there at all. Audited 2026-08-23: the table above pointed at
`aixml-gap-census.md`, `aixml-node-gaps.tsv`, `example-corpus.md`, `lvai-internal-vis.tsv`,
`pylabview-controls.md`, `tool-argument-errors.md` and `README.md`, none of which shipped, and two
of those are cited by *embedded* documents rather than only by this one.

Since then the build **copies all of `docs\` and `README.md`** next to the exe, about 900 kB, so
every row resolves. The eight served documents stay embedded as well: a tool answer must not depend
on a file beside the exe surviving. Nothing about `docs\` needs a `.csproj` edit any more — the glob
takes new files automatically, and `NoCustomerOrProductIdentifiersAnywhereInTheDocsFolder` walks the
folder so a new document is covered by the confidentiality guard the moment it exists.

**"THE BUILD" IN THAT SENTENCE MEANT THE `.csproj`, AND THE RELEASE ARCHIVE IS A SEPARATE LIST.**
Audited 2026-09-11: the csproj stages `README.md` next to the exe and `release.yml`'s staging step
did not, so a plugin install was the one route with no `README.md` at all — while the paragraph
above asserted flatly that the build copies it. Fixed in the workflow (`bin/README.md`), and the
lesson is the one this section already teaches one layer in: **there are now TWO lists of what
ships** — the `.csproj` globs for a local build, and the staging step for the archive — and a file
added to one is not in the other. `docs\` and `scripts\` are globbed in both; everything named
individually (`README.md`, `CLAUDE.md`, `.claude\settings.json`) has to be added twice.

**`experiments/` still ships nothing** — absent from the `.csproj`, embedded and copied alike, and
`pylv_route`/`pylv_status` only *mention* `ROUTING.md` and `FINDINGS.md` in code comments rather than
serving them. Those two rows are marked "source tree only". The consequence for writing: a rule that
has to survive into a shipped build belongs in `CLAUDE.md` or one of the served documents, with
`experiments/` holding the evidence behind it. Putting the rule only in `FINDINGS.md` means it is
not installed — which is exactly how the Timed Loop slot pattern came to be re-derived from scratch.

## The agent definitions

**The unit-test agent is per FRAMEWORK, and `labview-class-generator` always calls one.** Caraya is
the default (`labview-caraya-unit-test`), and LUnit and VI Tester have their own agents —
`labview-lunit-unit-test` and `labview-vitester-unit-test`, both added 2026-08-29 as scaffolds.
**LUnit is no longer a scaffold: it was installed 2026-09-01 and the whole route is measured end to
end** — a test case class off `Test Case.lvclass`, two test methods, one `Passed` and a deliberately
wrong one `Failed`, JUnit report written. `docs/labview-lunit-testing.md` is the evidence, and
**`lvai_lunit_add_test_method` plus `lvai_run_lunit_tests` are the two tools** — added after a
six-method suite over a four-field class cost **85 calls** by hand, because every step below the
AIXML authoring is mechanical and never varies. The first collapses convert-without-validating,
the 4815 pane repair, the retype and the class-membership step into one call for many methods; the
second runs a suite and returns the report parsed. `lvai_placeholder_subvi` was fixed in the same
pass: it used to answer `stubRefused` for any class pane, and now writes those terminals as `path`
stand-ins and says which. This
paragraph said "LUnit is absent from `vi.lib\addons`, `user.lib` and `LVAddons` entirely" and that
was measured against the **64-bit** tree while LUnit installs into
`C:\Program Files (x86)\...\LabVIEW 2026` — the 32-bit build, which is the one hosting the gRPC
service. **Resolve the install root from the running process, never from a guess** —
`Get-Process LabVIEW | Select-Object -ExpandProperty Path`. There is **no 64-bit LabVIEW on this
machine**: `C:\Program Files\National Instruments\LabVIEW 2023`, `2024`, `2025` and `2026` all exist
and each holds **exactly one entry, `resource`**, with no `LabVIEW.exe`, no `vi.lib` and no
`user.lib`. They are leftover stubs, and sweeping them for a toolkit reads exactly like "not
installed".

This paragraph blamed that empty listing on **the Bash tool's sandbox filtering `C:\Program Files`**
for a few hours on 2026-09-01, and that was wrong — retracted here because a false rule about a tool
is worse than no rule. PowerShell returns the identical one-entry listing, and Bash reads the whole
**32-bit** tree (22 entries at the root) and `user.lib\LV_MCP\` with correct sizes and timestamps.
Bash does not lie under `Program Files`; those folders are simply empty. The lesson is the older one
this file keeps relearning: **before concluding a tool is filtering your view, check whether the thing
you are looking for is there at all** — two tools agreeing is what settles it, and PowerShell had
already agreed in the same session.

**VI Tester remains a scaffold** — it only *ships* files under `vi.lib\addons\_JKI Toolkits` with
nothing about it ever measured here. It carries the framework-independent rules — which are
toolchain properties and do transfer — and a Phase 0 that establishes a callable target and returns
`CANNOT PROCEED` when it cannot. **Neither may substitute Caraya**, because the framework is the
user's choice and only the default is ours. A scaffold contains almost no target spellings on
purpose: inventing a name is what preceded three LabVIEW crashes, and the way to get one is to export
a VI that already calls the framework. The
class agent's Phase 6 is the handoff and is not conditional on tests having been asked for. Carved out
of the class agent on 2026-08-29 at the user's request, because testing and class creation share
almost nothing.

The eight `labview-*` agents in `.claude/agents/` are read at **session start**, so a change to one
of them — or a new one, as `labview-class-generator` was on 2026-08-28 — needs a client restart
before it can be spawned.

**The plugin ships its OWN copy of each of them, and that copy is GENERATED — never edit
`plugin/agents/` by hand.** The two differ in one thing only: the same server is `labview` when a
user registers it directly and `plugin_labview-mcp_labview` when it arrives as a plugin, so every
name in the frontmatter `tools:` list changes, and an agent carrying the wrong flavour registers
happily and can then call no LabVIEW tool at all. `scripts/Sync-PluginAgents.ps1` rewrites the
prefix (`-Check` reports drift without writing) and `PluginAgentTests` fails the test run when the
folders disagree.

Hand-maintaining the two did not work, measured 2026-08-30: `plugin/agents/` held **three** of the
seven that existed then, and all three were stale forks — the class generator and the three unit-test agents shipped
to nobody, and the three that did ship had missed several rules added since. Nothing reported it
because nothing compared them, which is the same shape as the embedded-but-unshipped documents
above: a file being in the repository says nothing about it being in the artefact people install.

**A definition whose YAML frontmatter does not parse is skipped in silence, and the error names the
wrong cause.** What you get is `Agent type 'labview-vi-generator' not found`, which reads as "the
file is missing" and sends you looking at paths — while all three files sat in the right directory
with valid content. The fault was one character sequence in the `description:` value: an unquoted
YAML plain scalar **cannot contain `: `**, colon followed by space, and all three descriptions had
one (`IMPORTANT for the orchestrator: pass in …`). Nothing warns, and the agent simply does not
appear in the roster.

So **keep `description:` a folded block scalar** — `description: >-`, with the text indented two
spaces on the next line. Inside a block scalar, colons, quotes and `#` are all literal, which
matters here because these descriptions carry both `"` and apostrophes and would need escaping in
either quoting style. Measured 2026-08-13: with the block scalar all three agents registered on the
next restart; before it none of them did.

The fallback while they were invisible was `general-purpose` with the definition handed over as a
task prompt. That works, and it is worth knowing it works — but it is not free: the same VI took
5 min 07 s and 5 min 43 s that way against **4 min 06 s** as a registered agent, because a
registered definition is the subagent's system prompt instead of a 31 kB file it has to read for
itself first.

## Build and test

```bash
powershell -ExecutionPolicy Bypass -File build.ps1
powershell -ExecutionPolicy Bypass -File .githooks/run-tests.ps1
```

Use the second one rather than a bare `dotnet test`: a running MCP server holds an OS lock on the
exe, and the script stops it first. After either command the `lvai_*` tools are gone from the
current session until the client is restarted — nothing is lost, but plan the restart. **That
holds only for a server running from THIS tree's `src\LabVIEWMCP\bin`**: both scripts stop no
other, so an installed plugin, or a server built in another worktree, keeps running. Until
2026-10-10 both stopped every `LabVIEWMCP` on the machine, which killed a plugin serving another
session.

**THE PRE-PUSH GATE USED TO TEST THE WRONG TREE FROM A WORKTREE, and reported PASS for it.**
Measured 2026-09-11. `run-tests.ps1` derived the tree under test from its own location, and
`core.hooksPath` is git *config* — shared between a repository and every linked worktree, and stored
here as an ABSOLUTE path in `.git/worktrees/<name>/config.worktree`. So a push from
`.claude/worktrees/<name>` ran the MAIN checkout's script and tested whatever was at `main`: the hook
printed `Passed: 1625` where the worktree's own run printed `1667`, the 42 difference being exactly
the branch's two new test files. **A green gate for an unrelated tree is worse than no gate**, and the
only tell was a count nobody compares. It now resolves with `git rev-parse --show-toplevel` — git runs
a hook with the pushed worktree as its working directory, measured with a probe hook — prints the tree
and the test project it resolved, and `-ResolveOnly` shows the aim without building.

**The same question was asked wrong in two more places, both fixed, and the signal was always a GREEN
result about someone else's code.** `AixmlCheckTests.RepoRoot` walked for a *directory* called `.git`
— a linked worktree's `.git` is a **FILE**, so the walk went past it and linted `main`'s `scripts\`;
`Directory.Build.targets` guarded on `Exists('.git')`, which MSBuild satisfies with that same file, so
its one-time hook setup re-ran on every worktree build and emitted three `MSB3371` warnings per build
for a marker it could never write. **Never identify this repository by `.git`** — its *kind* of
filesystem object depends on how the tree was created. `tests/.../Support/RepoTree.cs` is the one
resolver now, matching `CLAUDE.md` beside `scripts\`.

**AND A HOOK'S CHILDREN INHERIT `GIT_*`, WHICH IS HOW THE GATE'S OWN TESTS SET `core.bare = true` ON
THE REAL REPO.** Git exports `GIT_DIR` to every hook, plus `GIT_INDEX_FILE`, `GIT_PREFIX` and
`GIT_QUARANTINE_PATH` during a push, and a child `git` obeys them over its own working directory —
so `PrePushGateTests`' fixture-building `git init` ran against the repository being pushed, and with
`GIT_DIR` set and no work tree `git init` marks it **bare**. Every later work-tree operation then
answered `fatal: this operation must be run in a work tree`. Repaired with `git config core.bare
false`, `git fsck` clean. **Any test that shells out to `git` must strip `GIT_*` first.** The gate
also stops rather than guessing now: while that config was broken, the *fixed* script fell back to
its own location, tested `main` and printed PASS — the original defect returning through its own
escape hatch.

**AND THE SAME LEAK REWROTE THE REPO'S IDENTITY, which is the symptom that actually reached a
commit.** `core.bare` was the loud half; the quiet half is that the fixture also ran
`git config user.email` / `user.name` / `commit.gpgsign`, so the real `.git/config` gained a
`[user]` section reading `fixture <fixture@example.invalid>` and a `[commit] gpgsign = false` —
**neither section existed before** — and the next two commits on the branch were authored by
`fixture`. Nothing warns: `git commit` uses whatever identity resolves, and the repo-local value
wins over the global one. **The repair is to UNSET the local keys, not to set a value**: the
identity had always come from `~/.gitconfig`, so writing a guessed name would have pinned the repo
to it for ever. `git config --unset user.name`, `--unset user.email`, `--unset commit.gpgsign`,
then `git rebase <base> --exec "git commit --amend --no-edit --reset-author"` over the affected
range. Check with `git config --show-origin --get user.name` — the *origin* is the answer, not the
value.

So one inherited `GIT_DIR` produced three distinct kinds of damage — a bare repo, a wrong author,
and silently disabled commit signing — and only the first announced itself. **When a stray process
has written to a repo's config, diff the whole file against what it should contain rather than
fixing the symptom you noticed.**

**A PLAIN `dotnet test` WAS GREEN THROUGH ALL OF THAT.** 1640 passing locally, 6 failing inside the
hook, and the two config-corruption rounds invisible either way. Only a real `git push` from a
worktree found any of it — the same rule this file states for LabVIEW tools, applied to our own
tooling: **a fix verified only by the test written alongside it is not verified.**

**AND `dotnet` ON THIS STATION NEEDS ITS PATH CHECKED BEFORE BLAMING ANYTHING ELSE.**
`C:\Program Files\dotnet` holds a RUNTIME with no `sdk` directory and comes FIRST on `PATH`, while the
SDK (8.0.424) is per-user in `%USERPROFILE%\.dotnet`. A bare `dotnet build` / `dotnet test` therefore
dies with `No .NET SDKs were found` and a download link — for what is purely PATH order, and it
aborted a push that way. The gate now finds a `dotnet` with an `sdk\` directory beside it, uses that
one and says which; for a shell of your own, `$env:PATH = "$env:USERPROFILE\.dotnet;$env:PATH"`.
`.githooks/README.md` has every measurement above.

**NEVER RUN `dotnet msbuild -t:Compile` HERE, and do not build to a redirected output path either.**
Both look like harmless ways to type-check around that exe lock, and both silently produce a DLL
**with no embedded resources** — then mark it up to date, so the next full `build.ps1` inherits it.
Measured twice on 2026-09-07: 1 627 648 bytes against 2 592 768, and `build.ps1` answering
`12 document(s) wrong - the build is not what you think it is.` Every served document and three
embedded agent definitions were missing, which is 40-odd failing tests pointing everywhere except
at the cause. `-t:Compile` skips the resource-preparation targets; a redirected
`BaseIntermediateOutputPath` collides with the generated protobuf and `AssemblyInfo`.

**A RELEASE TAG IS `vX.Y.Z`, lower-case, three decimal components — and `scripts/Assert-ReleaseTag.ps1`
is the first step of the release workflow so a bad one publishes nothing.** Check a tag *before*
pushing it: `-Tag v1.4.0` costs a second and the refusal names the mistake, the intended tag and the
retag commands. The rule exists because the tags did not agree: measured 2026-09-11, five of nine
were upper-case `V` — which git treats as a *different ref* and the `v*` trigger therefore ignores
outright — and `v10.4` had two components, which additionally sorts ABOVE every three-part tag in
`git tag --sort=-v:refname`, so for ten days the newest-looking tag in the list was neither the
newest release nor a valid version.

**AND THE TAG IS THE ONLY THING THAT NAMES A BUILD, so do not hand-cut a release.** `<Version>` in
the csproj is `0.0.0` — the marker for "not from the workflow" — and only `dotnet publish
-p:Version=` stamps a real one. Until 2026-09-11 nothing set it at all, so every release ever
published carried the SDK default `1.0.0` and was indistinguishable from a local debug build:
identifying an install meant hashing 800 files. The commit SHA had been embedded the whole time
(the SDK appends `SourceRevisionId` to `InformationalVersion`), which is the lesson worth keeping —
**a value that exists but is not reported is not an answer**, the same shape as an embedded document
nothing serves. It is now reported by `--version`, by `lvai_status` and by `pylv_status`, that last
one because it is the only one that answers with no LabVIEW running.

**BUT `serverCommit` IS THE HEAD AT BUILD TIME, so on a DEV build it names the PARENT of the change
you are testing.** The ordinary loop is edit, build, test, *then* commit - so the binary contains the
fix while the id names the commit before it. Measured 2026-09-18 on acceptance: `lvai_status` said
`0.0.0-dev (15feae1e)` for a DLL that demonstrably carried the fix committed as `7c2d2f0`. **On a dev
build, ask the DLL** - one `grep -a` for a string only the new code has - and compare the DLL's
`LastWriteTime` against the server process's `StartTime` to see whether the running process loaded
it. **A tool DESCRIPTION is no better**: the same session served the OLD description text out of the
deferred-tool catalogue while the DLL held the new one and every server process post-dated it. Both
are one step removed from the code; the behaviour and the binary are not.
`docs/release-versioning.md` §5a.

**NEVER PUBLISH `build.ps1`'s OUTPUT — and that is not a style rule, it happened five times.**
Measured 2026-09-11 off the GitHub API: `V1.1.5`, `V1.2.0`, `V1.2.2`, `V1.2.5` and `V1.2.8` carry a
`labview-mcp.zip` uploaded by a PERSON, 19-21 MB against CI's 62 MB, and V1.2.8's asset opened is a
zip of `src\LabVIEWMCP\bin\Debug\net8.0` — exe and 46 loose DLLs at the archive ROOT, no
`.claude-plugin\plugin.json`, no `.mcp.json`, no `agents\`, a framework-dependent apphost that does
not start without the .NET 8 runtime, and a pylabview bundle off a workstation's **Python 3.14**,
the version `release.yml` pins away from because it emits SyntaxWarnings from `LVheap.py` on every
import. For four days `/releases/latest/download/labview-mcp.zip` served one of those to every
plugin install, which is what the README's "problem with the installer" banner was describing.
`scripts/Assert-PublishedRelease.ps1` rejects one now, run as `release.yml`'s **last step** against
the release it just cut, and **daily** by `.github/workflows/verify-release.yml` — daily because an
asset can be swapped long after any workflow ran, and because the five hand-cut releases had no
`release.yml` run at all, so no final step could have caught them.

**DO NOT ADD A `release:` TRIGGER TO THAT WORKFLOW — it was there, and it failed 5 of 5.** Measured
2026-09-11 over v1.5.0 and v1.5.1: a release here is created in the GitHub UI, which creates the tag,
which starts `release.yml` by push — so the release exists **with zero assets** about two seconds
before the publishing run begins and 3-5 minutes before it attaches anything, and `3 x 60 s` of
retrying cannot cover that. It was also redundant, because `release.yml`'s own final step was green
on both releases while the event-triggered runs failed beside it; and one publish fires `created`,
`published` *and* `released`, so five event types produced three concurrent racing runs per release.
**A guard placed on an event that fires before the thing it checks exists measures the clock, not
the artefact.**

**The process lesson generalises past releases: A PIPELINE GUARANTEE IS NOT A PROPERTY OF THE
ARTEFACT.** "There is one build and one packaging path" was true of the workflow and said nothing
about what sat on the Releases page. Reading `uploader.login` off the API settled in one call what
reasoning about the pipeline had hidden for four days. **Ask the artefact, not the process that is
supposed to have made it** — the same rule as "ask the file, not the session".

**AND THERE ARE TWO LISTS OF WHAT SHIPS.** The `.csproj` globs decide a local build's output; the
staging step in `release.yml` decides the archive. `docs\` and `scripts\` are globbed in both, so a
new file reaches both by itself — everything named individually (`README.md`, `CLAUDE.md`,
`.claude\settings.json`) must be added TWICE. `README.md` was in only one, so a plugin install was
the one route without it while this file asserted the opposite.

**THE PLUGIN AND THE RELEASE ZIP ARE THE SAME BYTES — stop looking for a packaging difference.**
`.claude-plugin/marketplace.json` declares the plugin as an `archive` source pointing at
`releases/latest/download/labview-mcp.zip`, so a store install IS that asset unpacked: one build,
one packaging path. Measured over one tag, 732 files, every SHA-256 equal, the pylabview bundle
byte-for-byte identical. A reported behaviour difference is **version skew**, and the usual cause is
that a marketplace catalogue does not refresh itself — one 13 days stale was serving a copy three
releases behind. `claude plugin marketplace update` then `claude plugin update`. The one real
asymmetry is extraction: Explorer's "Extract All" propagates Mark-of-the-Web onto the bundled
`python.exe`, so extract with `tar -xf`.

**QUALIFIED THE SAME DAY IT WAS WRITTEN: that holds for an asset the WORKFLOW produced, and five
were not** — see the hand-cut releases above. Both installs behind the 732-file measurement came
from bot-uploaded tags (v1.3.0 and v1.0.7), which was luck rather than method. So the order is:
check the **uploader and the tag** first, and only then reach for a byte comparison.

**The recovery is `rm -rf src/LabVIEWMCP/obj src/LabVIEWMCP/bin tests/LabVIEWMCP.Tests/obj
tests/LabVIEWMCP.Tests/bin` and a normal build.** If you want a type-check while the server holds
the lock, accept the two copy errors at the end of a normal build — the compile has already
happened by then, and `0 Error(s)` above them is the answer. **And read `build.ps1`'s whole tail,
not a grep for `error`**: its byte-identity check is the only thing that catches this, and it
reports as `MISMATCH`, not as an error.


---

# CLAUDE.md before the 2026-12-19 history cut

The full `CLAUDE.md` as it stood on 2026-12-19, kept verbatim. The "until <date> this rule said ..."
clauses were then cut from it (they reached every agent in every request); this copy keeps them.

---

# Working in this repository

Rules that came out of building this server. Each one exists because ignoring it cost real work.
This file holds the RULES; the measurements, the history and the wrong turns behind them are in
`docs/` (the pointer after each rule) and, verbatim as of 2026-11-01, in
`docs/claude-md-archive.md`. Read those when a rule's reason matters. Rules are stated as
measured: if a measurement contradicts one, fix the rule here and say what it claimed before.

## Agents first

**LabVIEW work is DELEGATED to the matching `labview-*` agent, not done in the main session.**
The user's standing rule of 2026-09-27. Work directly only when the user asks for it.

| Request | Agent |
|---|---|
| a new VI | `labview-vi-generator` |
| implement a SUPPLIED VI whose front panel must be kept (exam template) | `labview-vi-generator` - pass the supplied VI; it grafts (Phase 6g) |
| change an existing VI | `labview-vi-editor` |
| a class, class hierarchy or interface | `labview-class-generator` |
| a library (`.lvlib`), its members, description and icon | `labview-class-generator` |
| unit tests (default framework) | `labview-caraya-unit-test` |
| LUnit / VI Tester tests, only when named | `labview-lunit-unit-test` / `labview-vitester-unit-test` |
| documentation | `labview-doc-generator` |
| a DQMH module or event | `labview-dqmh-module` |

The agent definitions carry rules a session working directly never reads. Relay an agent's
`NEEDS CLARIFICATION` block to the user verbatim and continue THAT agent via `SendMessage`; never
answer it on the user's behalf.

**A plugin user's main session never sees this file**: it reads `docs/orchestrator-brief.md`, the
server's MCP `instructions`. Keep that brief in step with every change to this section - and
under 3 900 characters: Claude Code keeps only the first 4096 (measured 2026-12-08).
`docs/server-instructions.md`.

**A MULTI-VI APPLICATION STARTS WITH A BUILD CONTRACT, written by the orchestrator BEFORE the first
agent** (the user's decision of 2026-11-01). `build-contract.json` in the build folder names every
VI with its path, owner, builder, connector pane and callees; `lvai_check_build_contract mode=plan`
checks it without LabVIEW and answers the build WAVES. Every builder gets the contract path and
its `builder` name, asks for its own part with `forBuilder` (never reads the whole file) and
implements against it, and `mode=verify` gates each VI before its callers rely on it. Since
2026-12-07 `lvai_generate_contract_stubs` writes a stub with the contract's pane for every
called VI first, so EVERY builder starts at once: a caller composed against a stub keeps its
link when the real VI replaces it (measured; until then the waves ran one after another and the
main-VI agent only authored its scaffold in parallel). A caller's run waits for real callees.
A terminal's `ctl` makes its stub BOUND: create the typedefs before the stubs (§9a). A CLASS
MEMBER is stubbed as the member and listed in its class since 2026-12-08: create the classes
before the stubs too, with no project open (§9f). So is a member of an EXISTING library, or of a
class inside one, the same day (§9g); a nested library is still skipped.
Test agents are spawned WITH the builders: a test VI generated against a stub keeps its link
(measured), expectations come from the spec, and the suite runs once its subject is real (§9c).
`docs/build-contract.md` §9.

**TWO OR MORE RELATED NEW VIs GO INTO ONE NEW LIBRARY** (the user's rule of 2026-11-11). A single
standalone VI stays loose; existing code is never moved into or out of a library unasked. The
orchestrator does it after the last wave (a contract `owner` naming that library before it exists
builds the VI LOOSE - stubbed, called by bare name, `ownerCreatedLater`; refused a stub until
2026-12-07): `lvai_create_library` with the API VIs,
`lvai_add_to_library scope=private` for subVIs only the library calls, `lvai_move_to_folder` per
function folder (never flat), then `lvai_exec_state` over the members. EVERY VI that must keep
working - tests included - is listed in the project BEFORE the library: LabVIEW's route (any class
item) relinks only listed callers, and an unlisted caller of a class member stays broken
(`callersLeftBroken`, measured 2026-12-11: 8 Caraya test VIs, `docs/cold-build-atm-pc-oo-1.md`) and `lvai_bind_pane_typedef`
only for a typedef pane a builder reported unbound. A builder binds its own VI's pane in the file,
with no project, since 2026-12-06; until then this rule said "a builder cannot: it needs the
project", and the orchestrator bound every such pane. One whose bind answered `route: "labview"`
needed the project, so in a parallel build the builder reports it instead. The VI agents search the
PROJECT's own VIs before the palette. `docs/orchestrator-brief.md`.

**THE HOUSE RULES OF SAVED FILES ARE CHECKED WHERE A FILE IS WRITTEN, NOT AT THE END OF A BUILD**
(the user's decision of 2026-11-23). Every WRITING tool's answer gets an `audit` field when a file
it wrote breaks an ERROR rule - compiled code, automatic error handling, orphaned file (2026-11-22):
REPORT-ONLY - `ok` is never changed, a clean answer is unchanged, and a deliberately unfinished VI
is no finding (runnability is `lvai_exec_state`'s). It must help more than it disturbs; if it
disturbs, narrow it (`InlineAudit`). `lvai_audit_files` (no LabVIEW, ported from wirelint, upstream
pinned in `docs/offline-audit-evaluation.md`) is ON DEMAND - existing or foreign code, a review -
and no longer a build's closing step: what it found (3 grafted main VIs with automatic error
handling, 54 DQMH files with compiled code) is fixed at the source, and its warnings changed no
result. A build whose tools answered `deferredSourceOnly` ends with `lvai_close_active_project`
with `projectPath`, which does those strips.

**LOGIC INSIDE A DQMH MODULE KEEPS ITS STATE IN THE MODULE'S DATA CLUSTER, NEVER IN AN FGV**
(user feedback of 2026-11-12, the Hampel Soft DQMH conventions). Fields are added with
`lvai_dqmh_add_module_data` (in place - an overwritten `.ctl` leaves the library and breaks
Main.vi); a handler reads `<field> in` and writes `<field> out`, and `lvai_dqmh_place_handler`
wires both on the shift-register wire. A reply's error goes to the requester only.
`docs/dqmh-patterns.md` §12.

**THE SPEC AND A SUPPLIED PANEL ARE PREPARED ONCE, BY THE ORCHESTRATOR**: `spec.txt` and `panel.xml`
(the panel's AIXML export) in the build folder, and agents get those paths. Agents read a PDF 40
times in 94 runs (2026-11-18), about 139 k characters each time. `docs/build-contract.md` §5.

**ONE AGENT, ONE OUTPUT DIRECTORY.** Two agents in one folder overwrite each other's files. Give
each its own folder (`<project>\Tests\<ClassName>\`) and say so in its prompt.

**PARALLEL AGENTS SHARE ONE LabVIEW, SO NO AGENT MAY OPEN OR CLOSE A PROJECT OR SWAP.** A project
is global to the instance, and a close SAVES LabVIEW's copy over the `.lvproj`. Agents GENERATE; the
orchestrator opens projects, SWAPS and lists VIs (`lvai_add_vis_to_project`, never by hand).
Build by DEPENDENCY with NO project open, between waves too: on pylabview a caller resolves its
callees BY FILE (`projectPath`/`searchDirs` on the generating call, nothing opened; issue #163),
so a builder starts as soon as ITS callees exist and are verified - until 2026-12-07 this said
"then one agent for the callers", and the brief had the orchestrator open the project after each
wave, which the gRPC converter needed (a callee LOADED) and the composer does not.
The server ENFORCES it: `lvai_open_file` with a project and `lvai_close_active_project` are
refused (`projectChangeWhileParallel`) while top-level tool calls overlap or overlapped in the last
60 s (`ParallelCalls`; an agent's project open crashed LabVIEW on 2026-11-11). A tool's INTERNAL close
obeys it too (`ProjectChangeRefusalFromInside`): `lvai_graft_diagram` is refused, and
`lvai_dqmh_place_handler` and the AF hook tools defer their source-only strip to the next
`lvai_close_active_project` with `projectPath` (`deferredSourceOnly`) - place_handler's close under
four other agents raised a modal dialog that stalled them all on 2026-11-18. A tool's INTERNAL
open through `projectPath` (the housekeeping tools, `lvai_set_representation`) obeys it unless
that project is ACTIVE already; an overlap made only of READ calls (`ParallelCalls.ReadOnly`:
exec_state, coercion_dots, describe_*) does not arm the window (both since 2026-11-27).
The ORCHESTRATOR's own calls count too: its Caraya run beside a builder's graft got the graft
refused three times (2026-12-11) - run a suite before a graft phase or after it.
Restart LabVIEW between two builds of the same application: a same-named VI of the earlier build,
still in memory, captures a bare-name `Call` in silence, and the earlier build's project left open
in the IDE - not active, so `lvai_vis_in_memory` and `lvai_close_active_project` do not see it,
only `lvai_labview_state` - made the class add of the new same-named library answer 56003
(2026-12-11, `docs/cold-build-atm-pc-oo-2.md`). A clean `lvai_vis_in_memory` is no reason to skip it.
The restart is `lvai_ensure_labview restart: "ifNeeded"` (since 2026-12-11; nothing could do it
before - ActiveX Quit is ignored): it quits only when LabVIEW holds something of an earlier build,
by WM_CLOSE to its frame, never a kill, refuses unsaved changes and dialogs, and starts the same
LabVIEW again. `docs/labview-state.md` §5.

## Generating LabVIEW code

**First decide what kind of thing you are looking for:**

| What you want | Construct | Where to look |
|---|---|---|
| a **whole working diagram** - state machine, producer/consumer, TDMS streaming | a shipping example to read and adapt | `lvai_example_index` |
| a computation on **data** - read a file, sort, parse, compare | primitive `Node`, or a subVI `Call` | `lvai_palette_index`; terminal names from an export |
| a **property or action of a LabVIEW object** - a VI, control, panel, project, the application | `Property Node` / `Invoke Node` | `lvai_vi_server_reference` |
| a **whole application skeleton** | an NI `.vit` template, copied to a `.vi` | `templates\Frameworks\DesignPatterns\`; `docs/labview-vit-templates.md` |
| a **VI's icon** | neither - AIXML cannot carry one | `lvai_set_vi_icon` |

"Get this VI's icon", "list a project's items", "is this VI broken" are properties and methods,
never palette functions.

**Check whether NI already built it** with `lvai_example_index`, and read the hit with
`lvai_convert_vi_to_aixml`. Do this first for anything pattern-shaped. Toolkit-only examples
(FPGA, RT) are held back unless `includeSpecialised`; the index is cached per installation and
rebuilds itself once when a folder under its trees moves - an install or update, since 2026-12-07
(until then it needed `refresh=true` after every install); a file replaced in place still needs
`refresh=true`. A hit may be a `.lvproj` - use
`lvai_describe_project` then. `docs/example-corpus.md`.

**Exports of installation VIs are cached** under `%USERPROFILE%\.labviewmcp\cache\aixml` (not
`%LOCALAPPDATA%`; `CacheDirectory.Root` is the authority). Your own code is never cached, because
an export depends on its subVIs too. So browsing examples is cheap - browse. On the pylabview
backend the server reads the examples into the cache in the background after a start and deletes
reader entries of older reader code (`ReaderPrewarm`; progress in `pylv_status readerPrewarm`,
coverage - warm, partial, cold - in `exportCache`). Triage several
candidates in ONE `lvai_convert_vis_to_aixml`; LabVIEW serialises the work, so fanning out
`lvai_*` calls gains nothing - except GENERATING on pylabview: `lvai_generate_vis` runs independent
entries at once (12 test VIs 144 s before, 29 s now, 2026-12-17), callee listed before caller, a
class member alone. `docs/bulk-operations.md`.

**Reuse a palette VI before rebuilding anything.** Query `lvai_palette_index` first; a hit is the
design. Rebuild from primitives only when there is no hit AND the target fails to resolve, and
say which. A third-party package (OpenG, JKI, MGI) is not a reason to rebuild: name it in the
report as information and call it.

**How a `Call` target resolves - by NAME against what the installation can find:**
- A plain VI in `vi.lib`, `user.lib`, `instr.lib` or an LVAddon resolves by its bare name, with
  or without a palette entry.
- A library member needs its qualifier, `openg_picture.lvlib\3ADraw Image from File__ogtk.vi`.
  The qualifier is FLAT (no library folders). `lvai_palette_index` prints it where the `.mnu`'s
  containers or a library name the owner (`NI_AALPro.lvlib:FFT.vi`, since 2026-11-13); a BARE hit
  refused as `Unsupported SubVI` is still a library member - get the qualifier from an export of a
  VI that calls it, or settle both spellings in one throwaway validate. Never rebuild it.
- NI Vision's `.llb` members carry NO extension: `target="IMAQ Create"`. An IMAQ Image
  (`ref{GenClassTagFlatten.IMAQImage.IMAQImage}`) composes only on the pylabview backend - NI's
  converter builds it as `Generic Tag Thing` and breaks the VI. `style="Image Display"` on it
  gives NI Vision's Image Display, placed by `lvai_generate_vi` (`{LV.Control} Replace` with NI's
  `.ctl` - composing the plug-in object directly does not load). `docs/imaq-support.md`.
- **A VI inside an `.llb` is not a reason to give up** - search for it and try the call.
- **A path never resolves**, in any spelling.
- **Project-local code resolves BY FILE on pylabview**: near the caller, or anywhere the project
  lists with `projectPath` on the generating call - nothing is opened (`docs/aixml-backends.md`,
  issue #163). On grpc it resolves by bare name once it is LOADED (`lvai_open_file`, through its
  project when one is active). `ValidateAIXML` still refuses it, so use `lvai_generate_vi`, which
  converts past an `Unsupported SubVI` refusal and gates on executability. A `.ctl` is never a
  `Call` target. `docs/aixml-call-loaded-vi.md`.
- **A miss in the index is not proof that a call is illegal.**

Every validation leaves a scratch `LVMCP Validate.vi` (numbered `…2`, `…3`) in memory that cannot
be closed; "Don't Save - All" at exit is always safe. `docs/scratch-vis-in-memory.md`.

**A SKELETON BEFORE A LOOKUP**: `scripts/aixml-skeletons/README.md` indexes whole VIs that were
generated on both backends and run - clusters in a loop, a text file read and written, a search by
key, a record changed in place, a control group, a queue with a string case, a log appended through
a refnum, an error case, a path beside the VI. A VI agent that read the index made no lookup at all
(2026-11-18). One read replaces the lookups for every node in
it. A new one is added only after it was generated on BOTH backends and RUN (a `Release Queue`
wired from `Obtain Queue` passed validation and execState and released the queue first).

**Look terminal names up, never guess them** (`lvai_vi_terminals`, or the contract's
`callSkeletonsFor`). They are literal and surprising (`x > y?`). Batch every lookup into ONE call:
`lvai_aixml_reference node=` and `lvai_vi_server_reference query=` take comma-separated lists.
**Optimise the number of calls, not the cost of one** - a round trip is a model turn of about 7 s,
and model latency is several times the time spent in tools. `docs/workflow-economics.md`,
`docs/token-economy.md`. A step that is cheap for LabVIEW and expensive in turns is a tool waiting
to be written.

**DRAW WHAT A LABVIEW DEVELOPER WOULD** (user-forum feedback, 2026-11-11): a compare against 0 is
`Less Than 0?` and kin, +1/-1 is `Increment`/`Decrement` (`primitiveForConstant`); an error cluster
goes straight into `Not`/`And`/`Or` and a `stop` terminal, never via `Unbundle By Name status`
(`errorStatusUnbundled`). `lvai_generate_vi` hides every constant's LABEL (`tidyConstants`; the
text stays, so binding by label works; `labelVisible="true"` keeps one shown on pylabview since
2026-12-15, `label=` on a Constant is no attribute and was dropped in silence), shows white-space strings as codes and array constants at
full size, and since 2026-12-08 EVERY CLUSTER CONSTANT AS AN ICON (the user's wish; written as
LabVIEW 2026 saves View Cluster as Icon, frame colour kept; a typedef-bound one too, 38 x 38 with the `.ctl`'s icon, since 2026-12-17 - it
stayed expanded from 2026-12-13; arrays not - the flag did nothing on them) - on pylabview the COMPOSER does it, and writes the icon too (`--icon`, pixel-identical
to LabVIEW's Set VI Icon), so neither saves through LabVIEW (2026-12-04; both were LabVIEW saves
until then). The composer writes an error constant as NI's brown icon. `docs/aixml-reference.md` §9.

**Wire a constant only where the callee marks the input `required`.** Validation enforces
`required` and says nothing about the rest. **Write `connection=` on every terminal that has a
`conIdx`: an omitted one means REQUIRED**, and a required OUTPUT breaks every caller that leaves it
unwired. `lvai_check_aixml` repairs the output case.

**AIXML values:** a backslash in `value=` is `\5C` (a raw one refuses the whole file, `Error 42`);
a line break is `&#10;`; commas inside a `value` are structure. TEXT attributes - `description`,
a `FreeLabel`'s `comment`, a structure's `label` - take a RAW comma and colon on both backends
(measured 2026-11-18); `\2C` there is only how an export spells them, not something to write. A mode attribute can change a
node's output type only together with its wiring (`Read from Text File` `readLines` needs `count`)
- copy a variant already in the state you want.

**Author AIXML by writing the file directly** - a shell eats `\3A` and `\5C`. Put NO XML comment
and no processing instruction before or inside `<VI>`: before it, the VI comes out EMPTY with
`errorCode 0` (a VI of ~3 170 bytes is empty); inside it, `Error 42`. Only after `</VI>` is ignored.
`docs/aixml-frontpanel-extension.md`.

**What validation does NOT catch - `lvai_check_aixml` does, without LabVIEW, and `lvai_generate_vi`
runs it:** a `uid_parent` naming no element (silently placed on the top-level diagram); a duplicate
`uid` (silently renumbered); a Ring or enum value outside its items, or an enum value written as a
LABEL (discarded to `0`); a `timestamp` value that is no literal - ISO 8601 or LabVIEW seconds
since 1904, which the pylabview composer writes and NI's converter discards (2026-11-29,
`docs/aixml-reference.md` "Timestamp literals"); `uid_parent` contradicting the nesting (the NESTING
decides, in both directions); a `FreeLabel` that must be written INSIDE its loop or frame; a
class output beside a dynamic class input that is not `connection="dynamic"` itself
(`classOutputNotDynamic`: an override loads as "does not match other VIs in the method").
`uid="0"` is a sentinel LabVIEW renumbers. **Number uids from 4200**: low uids fall in LabVIEW's
reserved range and each costs a DWarn. `AixmlCheck.SafeUidBase` and `scripts/aixml_lint.py` must
agree. `docs/aixml-reference.md`, `docs/aixml-lint.md`.

**The schema is CLOSED.** `<Control>`, `<Indicator>` and `<Constant>` require `value`; a Control
needs `outputs`, an Indicator `inputs`, even unwired (`outputs="value:"`); `<VI>` requires
`description`. A missing or undeclared attribute costs the whole document as `Error -2628` with
nothing written - and only `lvai_validate_aixml` names the cause (line and column); convert does
not. `docs/cold-build-conveyorrig.md`.

**A property name with its category dropped KILLS LabVIEW in `ConvertAIXMLToVI`**
(`read+Version Number` for `Application\3AVersion Number`). Convert and validate refuse such a
document before the RPC (`propertyNameWouldCrashLabview`). `docs/aixml-reference.md`.

**Always generate a VI into a project.** If none exists, write a minimal `.lvproj` (§2 of
`lvai_lvproj_reference`) and list the VI in it. `ConvertAIXMLToVI` cannot overwrite a VI LabVIEW
has loaded (`Error 1357`), and only `lvai_close_vi` releases it - which needs the project ACTIVE
and the VI opened THROUGH it. A generated helper runs in the AI addon's application instance: it
cannot see the IDE's windows, so a window measurement from it proves nothing.
`docs/vi-server-reference.md`.

**Generate with `lvai_generate_vi` (or `lvai_generate_vis`), not validate-then-convert by hand.**
It validates, converts, measures the pane and the diagram size, lays out the diagram with our own
engine (`cleanUpDiagram`; never on a DQMH Main.vi) and cleans up the panel of every VI that is not
the main GUI (`cleanUpPanel` false for the main VI) - NI's Arrange FP PORTED and written into the
file since 2026-12-06 (columns and rows from the connector pane, `error in`/`error out` on the
bottom row; LabVIEW's route for a VI it holds, `fileRouteSkipped`; `docs/panel-layout.md`). `ok: false` with `failedAtStep: connectorPane`
still wrote the VI. **Every answer that wrote a VI says `laidOut` at the TOP** (2026-12-08): `false`
carries `notLaidOut.reason` - `layoutFailed`, `notAsked`, `skipped`, `openVI`, `dqmhMain`, and
`convertOnly` on a client's own `lvai_convert_aixml_to_vi` - while `ok` stays as it was. A user's
diagram with the composer's tidy and none of our layout showed why: a failed layout and a skipped
one were visible only inside a step. `docs/diagram-layout.md` §8n. `docs/bulk-operations.md`, `docs/diagram-layout.md`.

**Validate, then verify by RUNNING.** Validation says nothing about behaviour, and for a class wire
it is STRICTER than conversion (convert writes, validate refuses). Run with
`lvai_run_vi_and_read_values`: inputs go in as text and land as the control's type (numeric,
boolean, path, string, a timestamp as ISO 8601 or LabVIEW seconds - answered as ISO UTC; an enum
by name or index; an array as a JSON array, a cluster as one in element order, or either as
LabVIEW's XML - until 2026-12-17 a JSON array of text arrived as garbage with `ok: true`, issue
#250; a JSON object is refused); a value must not contain a line break. Several input sets go into ONE call (`inputSetsJson`), never one
call per set. A VI that does not end runs only with `runForMs` - the untimed
helper blocks the whole gRPC service. An event-driven VI is verified by DRIVING its events
(`signalsJson`), not by a start-up snapshot. Never report success from an empty answer.

**AN APPLICATION THAT KEEPS RUNNING IS DRIVEN WITH `lvai_running_vi`, ONE SCENARIO PER CALL**
(taken from the JorgenSteen fork, measured here 2026-11-27): `action: steps` runs start, set,
press, signal, wait, read with `expect`, and stop in one call and checks the expectations itself
(`expectations`, `firstFailure`); a failed action ends the scenario and a later `stop` still runs.
A `press` on a TOP-LEVEL LATCHED boolean is a key press - key focus, then a space bar posted to
the panel window (`pressedByKey`) - so the VI is never changed and no test copy is built; a
disabled button does not react, and a latch inside a cluster is driven by signalling the whole
cluster. Until 2026-11-27 the tool switched the latches to switch actions in memory
(`latchedAsSwitch`, from the fork): run with the VI's project open, LabVIEW went on serving the
switched actions for that path, in silence. A read name may be
`Cluster.Element` or `Control@Disabled` / `@Blinking` / `@Visible` / `@Key Focus`. It works over
ActiveX in LabVIEW's main instance. `lvai_describe_vi` `booleanActions` names which booleans
latch. `docs/running-vi.md`.

**EVERY VI WE CREATE CARRIES `error in` AND `error out`, on the BOTTOM ROW of the pane** (the user's
rule of 2026-09-12):
- the input is labelled `error in`, not NI's `error in (no error)` - but a CALLEE's terminal name
  stays as that callee declares it;
- the type is `cluster{bool.status,int32.code,string.source}` on both;
- on the panel both are NI's palette objects, `vi.lib\errclust.llb\Error In 3D.ctl` and
  `Error Out 3D.ctl` (the user's rule of 2026-12-07): the pylabview composer builds every
  error-cluster Control and Indicator from them with no `ctl=` or `style` (`errClust` parts; a
  slide switch and LED until then), `docs/aixml-reference.md` "Error clusters on the panel";
- `error out` is ONE output carrying every error path - join forks with `Merge Errors`, carry the
  chain through a loop in a SHIFT REGISTER (a For Loop tunnel indexes);
- a VI generated NEW has `error in` `required` (without `error in`: its most important input);
  `error out` and every other output `recommended` (the user's rule of 2026-10-31);
- an EXTENDED or revised VI keeps every flag as it was, and the rule does not retrofit existing
  VIs unasked;
- a top-level VI with no callers is not an exception.

**Ask `lvai_connector_pane` where terminals go; never carry a map in your head.** `conIdx` is a
POSITION and its meaning depends on the pattern. A new VI gets the station's `DefaultConPane` from
`LabVIEW.ini` (4833 here) - **that file is read-only to us**. A VI naming a conIdx the default
lacks is put on a larger pattern by the generator (4834 for up to 19). **An OVERWRITTEN VI keeps its own pattern** when no `panePattern` is given
(`panePatternKept`, pylabview, 2026-12-17; the station default until then, which broke every caller
with no conIdx moved, issue #251); a change all the same is `panePatternChanged` with
`possibleCallers`. Never re-index an existing VI's terminals for the style guide: callers bind by
slot. **A class member is
authored against 4815** (class in 11, more inputs 10/9, `error in` 8, class out 3, more outputs
2/1, `error out` 0), because the class tools re-pane it. A wrong-looking pane is often the PATTERN,
not the assignment - fixing the pattern moves no terminal, but every caller is "Bad linkage to
subVI" until it is regenerated (measured 2026-12-02). A wrong assignment is fixed by
regenerating, or IN PLACE on an explicit request with `pylv_apply` `{"op":"move"}` - wrapper
`conNum`, `cons` and both pane copies, as LabVIEW's own save writes them (measured 2026-12-02;
"moving terminals through the heap kills LabVIEW" until then: the old move never rewrote
`conNum`). Every caller wiring a moved terminal is BROKEN until rewired - it binds by slot. A pane code is
`((conId - 4800) << 3) | orientation`, the orientation mirrored by conPane `permutation` (since
2026-12-02; "the low field is not the orientation" until then). `docs/connector-pane-repair.md`.

**Every generated VI carries at least one diagram comment, POSITION-INDEPENDENT and under ~45
characters** ("One iteration per element of Values", never "Scale by 9/5"). A box does not grow,
and a longer comment is clipped in silence. What one loop iteration or one frame does goes into
the structure's `label=` (its subdiagram label). Placing comments on nodes is OPTIONAL and costs
about 30 s each (`scripts/pylv-place-labels.py`; a comment about a subVI call goes BELOW it). On
the default path, do not touch pylabview. `docs/diagram-comments.md`.

**A BLOCK DIAGRAM STAYS AROUND 1920 x 1080, AND A REPEATED OPERATION BECOMES ONE GENERIC SUBVI**
(the user's rule). It is measured: `lvai_check_aixml` answers `diagramChain` (budget 10 stages)
before generating, `lvai_generate_vi` answers `diagramSize`/`withinBudget` after. An over-budget VI
is not done. Width follows the longest dependency chain - fold a SEQUENTIAL stretch into one subVI;
height follows what sits in parallel. A helper that repeats one operation takes an ARRAY and knows
nothing about the application (`Set Controls Disabled.vi`: references plus one boolean). A generated
test VI has the same budget: about three cases per test VI. `docs/diagram-size.md`.

**Control references:** a bound reference is authorable -
`<Node _name="VI Server Reference" element="<label>"/>` - so a GROUP is an array of REFERENCES,
never of names. A VI reads its own panel with `{LV.VI}` `Front Panel` -> `{LV.Panel}` `Controls[]`
and an unwired `reference`. `docs/control-reference-binding.md`.

**A producer/consumer that passes every check can still not work:** a value the consumer needs
travels WITH the command, read in the producer's event frame - never a control terminal read
beside a `Dequeue` (`controlReadBeforeWait`). Typing counts as activity where a spec has an
inactivity timeout (`Value Change` + `Update While Typing?`). `docs/cold-build-atm-agents-7.md`.

**SCRIPTED WIRES ARE ALWAYS FOLLOWED BY A LAYOUT** (the user's rule of 2026-11-12): a tool that
connects wires by VI Server scripting ends with `lvai_layout_diagram` over the VI it wired
(`cleanUpDiagram` in its answer) - `lvai_dqmh_place_handler` lays out the WHOLE Main.vi, the one
exception to the automatic clean-up leaving a DQMH Main.vi alone; a broadcast's API tester frame gets
only its own wires tidied (2026-12-16: a layout of Delacor's tester template made it worse,
`docs/dqmh-scripting.md` §10); the AF hook tools, graft,
bind-references, swap, dynamic events and class methods likewise. `docs/diagram-layout.md` §6s.
`place_handler` and the AF hook tools then make the VI SOURCE ONLY (`sourceOnly`: Delacor's and
NI's providers write compiled code; the project is closed for the pylabview strip and reopened).

**A regeneration costs the whole swap cycle** (sockets back, icon gone), so batch documentation
changes into a regeneration you make anyway.

**Everything written INTO a VI is English by default** - descriptions, terminal descriptions,
comments. A German request does not imply German text. Control NAMES stay as the caller specified.

## Calls into your own code and unit tests

**A UNIT TEST CALLS ITS SUBJECT AS A STATIC SUBVI. ALWAYS. Never through VI Server** (the user's
correction). `lvai_generate_test`, `lvai_generate_class_test` and `lvai_generate_method_test` call
the subject DIRECTLY by default - they open its project, name it in the `Call`, and fall back to
the placeholder route (`route` says which). The VI Server variant (§3c of
`docs/labview-unit-testing.md`) is a named fallback only. Cases of ONE test VI run in PARALLEL, so
a fixture a case writes cannot be shared.

**When a direct call cannot be used, `lvai_placeholder_subvi` generates the socket** - never hunt
the palette for a stand-in and never hand-write one. The clone must be EXACT (a type difference is
`Error 7, Bad Linkage`). A placeholder loses every typedef on the pane, silently: check
`typedefTerminals`/`coercionDots` and repair with `lvai_bind_typedef_constants` - so **name every
constant you wire into a generated call after the terminal it feeds**. A class inside a cluster
becomes a `path` element; bind the caller's cluster afterwards (`lvai_bind_pane_typedef`, or
`lvai_swap_subvis` with the `.ctl` as the constant's class). `docs/typedef-constants.md`.

**A DYNAMIC DISPATCH INPUT IS A REQUIRED TERMINAL**: leave it unwired and the test is `Error 1003`.
Feed it a class constant: on pylabview `<Constant type="ref{UDClassInst}">`, its class taken from
the Call it feeds (also behind a `To More Specific Class`) or named with `class=`; otherwise
authored as a `path` constant and converted with `{LV.Constant}` `Replace` AFTER the nodes
(`lvai_swap_subvis constantsJson`). `docs/labview-unit-testing.md` §3d.

**`lvai_swap_subvis`:**
- It needs an ACTIVE project - `{LV.SubVI}` `Replace` is a silent no-op outside the IDE's instance.
  `lvai_run_lunit_tests` leaves NO active project.
- It reaches calls and constants at ANY depth.
- A socket appearing on N nodes costs N calls. `socketsLeft` counts swap ENTRIES still present;
  `diagramSubVis` lists nodes with repetition.
- A node already swapped carries its QUALIFIED name.
- A constant label that occurs more than once is refused - name seeds `_name`-uniquely.
- `wiringLost` is REPORTING ONLY.
- It ends with `BD.Remove Bad Wires`, and `inputsLeftUnwired` names any connection that was lost.
- `pylv_apply` retarget is not a generation route (it leaves `Missing subVI`).

`docs/class-method-tooling.md`.

**A VI AT STATE 0 WITH A BROKEN-WIRE TEXT GETS REMOVE BAD WIRES BEFORE ANY REBUILD** (the user's rule).

**A tool tested against a plausible fixture is not tested** - build fixtures by unwrapping the
real artefact, and verify a fix by reproducing the original failure, not by the test written with
it.

**A Caraya failure names the case and nothing else** (`"FAIL"`); LUnit reports Expected/Actual.
The runner's `error out` 7002 means a failed suite. Write and run suites with
`lvai_generate_caraya_test_runner` and `lvai_run_caraya_tests`.

## Classes, libraries, typedefs

**Ask whether LabVIEW COMPILES the thing before writing it.** A class, its private data control,
its accessors, an interface, a library, an Actor Framework message, a typedef: each is created
through NI's own providers or VI Server, never by writing the file - `lvai_create_class`,
`lvai_create_interface`, `lvai_set_class_interfaces`, `lvai_create_accessors`,
`lvai_add_class_field`, `lvai_add_class_method`,
`lvai_create_library`, `lvai_add_to_library`, `lvai_create_message_class`, `lvai_create_typedef`.
The exceptions are measured ones: the tools' own file routes write exactly what LabVIEW's save was seen
to write (a plain typedef, a .vi/.ctl joining a class or library), and nothing is hand-written.
`docs/lvclass-creation.md`.

**Who writes the file decides whether the project may be open.** WE write `.lvproj`, `.lvclass` or
`.lvlib` directly -> the project must be CLOSED (otherwise LabVIEW's save undoes it, or crashes).
NI's API writes it -> open is fine, and the providers REQUIRE it open and active (`Error 1055`
otherwise). Close the project before any `lvai_create_class` or `lvai_create_interface`; read the
`.lvproj` after every close - a close SAVES LabVIEW's in-memory copy over the file, and LabVIEW
adopts every open VI when it saves (the close's `projectPath` sweep removes ours). Every close
answers `projectRewrite`: what the save changed in the `.lvproj` (a newer LabVIEW rewrites an
older project with nothing edited) and where the file as it was is kept; `restoreProjectFile`
puts it back byte for byte, for a session that changed nothing in the project on purpose.
`docs/save-version.md` §3.

**Order:** an interface and EVERY method it declares, before the first class that implements it
(a declared method breaks every implementer until its override exists - a missing override makes
EVERY member of the class eBad, which only `lvai_exec_state` sees). An EXISTING class takes or
loses an interface with `lvai_set_class_interfaces` (VI Server `Write Parent Interfaces`; this rule
said "the link is creation-time only" until 2026-11-27) - never delete and recreate it for that.
An override of ANY inherited method - a parent's, an interface's, `Message.lvclass:Do.vi` - comes
from `lvai_create_override` by name. A message for an INTERFACE method comes from
`lvai_create_message_class` with the interface as `actorClassPath`.
Class -> methods -> LIBRARY -> messages: adding a class to a library after its messages
leaves every `Do.vi` eBad. Remove a library's `<Item>` BEFORE deleting its files. A VI leaves a
library with `lvai_remove_from_library`; one that another file of the project CALLS is refused
(`hasCallers`), also with the caller leaving in the same call (it left broken), and so is one that
calls a private member staying behind (`callsPrivateMembers`) - disconnecting it raised a modal save
dialog that stopped every call for 601 s (2026-11-27, `docs/library-creation.md` §7). Never write
`NI.Lib.ContainingLib` by hand. `docs/labview-actor-framework.md`.

**`lvai_add_class_method`** converts with `path` stand-ins, retypes the class terminals, adds the
member, sets wire rules and saves VI and class. It VALIDATES first and converts through only the
documented class-wire strictness. A re-run drops the class entry first and needs `projectPath`.
**ON pylabview A CLASS METHOD IS COMPOSED IN ONE PASS** (measured 2026-11-29; this paragraph said
`Call Parent Class Method` was not authorable until then): `_name="X.lvclass\3AM.vi"`,
`ref{UDClassInst}` terminals with `class="X.lvclass"` (or the `.lvclass` path) and
`connection="dynamic"`, Unbundle/Bundle By Name on the class wire, `Call`s of sibling methods, and
`<Node _name="Call Parent Class Method">` in an override - one `lvai_generate_vi` with `panePattern`
4815, into the class's folder. It writes the member's `<Item>` into the `.lvclass` itself
(`classMembership`), so no project may hold the class open. AF lifecycle overrides still come from
`lvai_create_override` + `lvai_af_add_hook`. `docs/class-method-tooling.md` §3f,
`docs/af-override-tools.md`.

**A private class member must be STATIC**, and scope is set through VI Server, never by editing
`NI.ClassItem.MethodScope`. Do not read `NI.ClassItem.Flags` to tell dispatch from static - read
`connection=` from `lvai_vi_terminals`. `lvai_describe_class` tells interface from class parents
by opening each link's URL.

**`Execution:State = 1` IS NOT EVIDENCE THAT A REPAIR REACHED DISK - ask the FILE, not the
session** (`pylv_extract`, the saved `.lvclass`). A `Replace` on a class member persists only with
the owning class saved in the same run, and is a silent no-op outside the IDE's instance.

**Close every refnum a provider hands back** - a leaked class refnum keeps the class in memory past
the project close, and the next child is created with NO parent and no error. Read `parent index`.
"Only a restart fixes it" is a symptom, not a diagnosis.

**Typedefs:** a NEW VI names its typedef instances in the AIXML: `ctl="<.ctl path>"` on a
`Control`, `Indicator` or `Constant` (`\5C` for backslashes), and `lvai_generate_vi` replaces each
from the `.ctl` after composing (step `controlLook`) - a BOUND instance, `TDCC` link in the file,
value and wiring kept; a typedef another library owns as well (measured 2026-11-29: a
`Shared.lvlib:Mode.ctl` control and indicator, a `Config.ctl` constant as a queue's element type,
the value through the queue). Until that day this rule said "AIXML cannot express a typedef
binding" and constants had no route. ON pylabview THE COMPOSER BINDS a scalar typedef outside any
library IN THE FILE (2026-12-05: holder, TDCC and VICC as LabVIEW writes them; step
`typedefsBound`), with no LabVIEW save, so a PINNED project keeps it. A library's typedef, an array,
a nested typedef or a non-typedef `.ctl` still goes to LabVIEW's Replace (`typedefNotBound`).
`docs/aixml-reference.md`, "On pylabview the composer binds it in the file". An AIXML EDIT - export, edit, `lvai_generate_vi` - keeps
them since 2026-11-29: the reader writes `ctl=` for every bound instance (from the file's TDCC
links), the replace keeps each control's description, and the VI's icon is carried over
(`keptFromPreviousVi`; `docs/in-place-edits.md` §10). An AIXML written by hand without `ctl=`
still de-links in silence - check with `pylv_extract` first. On an ARRAY control or indicator
`ctl=` names the ELEMENT's typedef (since 2026-11-30; it replaced the whole array with the scalar
typedef and answered ok on a broken VI until then); a replace that changes a terminal's type now
fails the call (`failedAtStep: controlLook`). For EXISTING code,
bind with `{LV.Control}` `Replace`:
- class fields: `lvai_bind_class_fields`, after `lvai_describe_ctl` says the source IS a typedef -
  a bind against an ordinary control succeeds and binds nothing; written INTO THE `.lvclass` with
  no LabVIEW and no project by default (2026-12-06; the private data control's data space is
  dropped, and LabVIEW derives it on load; the last Geneology entry is rewritten and `Flag1`
  moved as LabVIEW's bind does, the history kept where it cannot be read; the project open and
  active until then, and still where LabVIEW holds the class, `fileRouteSkipped`,
  `docs/lvclass-creation.md` §10h);
- constants: `lvai_bind_typedef_constants` for one feeding a subVI call - written INTO THE FILE
  with no LabVIEW and no project by default (2026-12-06; LabVIEW's helper with an active project
  until then, and still where the file route refuses, `fileRouteSkipped`; a BDEx count left
  stale broke the load as "error of type 200", `docs/typedef-constants.md` §3c); any other (into
  `Bundle By Name`, a queue's element type) `lvai_swap_subvis constantsJson` with the `.ctl`;
- a VI's own pane: `lvai_bind_pane_typedef` - with the `.lvclass` for a class member - bound
  INTO THE FILE with no LabVIEW and no project by default, a class member included and its
  `.lvclass` untouched (2026-12-06; LabVIEW's route with `projectPath` until then, and for class
  members until later that day; still where the file route refuses; LabVIEW's Replace drops the
  controls' descriptions, the file route keeps them, `docs/typedef-constants.md` §3d). A
  control whose wire feeds a primitive is refused by the file route (`typePropagates`); a VI
  that is no class member then needs `projectPath`, and without one the answer is
  `projectPathNeeded` with the refusal (2026-12-07; a bare "needs projectPath" until then). A BOUND pane follows its typedef: one edit of the `.ctl` then
  reaches every caller, where an unbound copy keeps the old type in silence.

A `.ctl`'s KIND - Control, Type Def, Strict Type Def - changes IN THE FILE with `lvai_set_ctl_kind`
(2026-12-14, as LabVIEW 2026's own kind change writes it; users update on their next load;
`docs/typedef-disconnect.md` §15). Create a typedef with `lvai_create_typedef` (a plain one COMPOSED IN THE FILE with no LabVIEW, in
the project's pinned version, since 2026-12-06, `docs/typedef-disconnect.md` §14; VI Server for a
strict one and the rest, `fileRouteSkipped`; nested typedefs in ONE run; a queue,
notifier, user-event or DVR REFNUM whose element is a typedef, `docs/typedef-disconnect.md` §7a0; a class
object inside it names its `.lvclass` in `classesJson` - measured 2026-11-29 with control refnums
beside it, placed by `ctl=` and nested with no 1154, `docs/typedef-disconnect.md` §7a1). A class field
can carry a default (`double.Gain=1`) and may be a `path`, or an OBJECT - a class or an array
of it - with `lvai_add_class_field` `classFieldsJson` (2026-11-29; it was "not authorable" until then). `docs/typedef-disconnect.md`.
`lvai_add_class_field` writes SCALAR fields on a class of scalar fields INTO THE `.lvclass` with no
LabVIEW and no project (2026-12-06): control, `NI.Lib.Version` and a `Geneology` entry as LabVIEW's add
writes them, and the TypeDef's `Flag1` - the type's MODIFICATION TIME, kept unchanged LabVIEW took the
grown type for the old one and built a new string field's accessor on the first field. Object fields
and the rest go to the provider (`fileRouteSkipped`). `docs/lvclass-creation.md` §10i.
A field LEAVES with `lvai_remove_class_field` (2026-12-15: the file route writes LabVIEW's delete -
version up, a history entry mapping kept fields to their old indices - and takes the field's
accessors and Property Definition with it; a member still using the field is `fieldInUse`) and is
RENAMED with `lvai_rename_class_field` - LabVIEW's route only: LabVIEW renames the members'
Bundle/Unbundle By Name IN MEMORY, so the tool loads and SAVES them, or they load broken. A CLASS
leaves a library with `lvai_remove_from_library` (`.lvclass` items alone, through LabVIEW, members
and listed callers saved). Callers of a changed typedef keep the old type on disk (`drift`) until
`lvai_resave_callers`. `docs/lvclass-creation.md` §10j/§10k, `docs/library-creation.md` §12.

## Which interface to reach for

| what you are doing | route |
|---|---|
| create a NEW VI | AIXML (`lvai_generate_vi`) |
| edit an EXISTING VI | `pylv_route` first; an AIXML edit is a FULL REGENERATION |
| widen or change a numeric's type, or swap a primitive of the same shape, in EXISTING code | `lvai_set_representation`, `lvai_replace_primitive` - in place, nothing regenerated; a representation is written into the FILE by default (2026-12-06; LabVIEW's route until then) where its wire reaches only indicators and subVI inputs - byte for byte LabVIEW's save, the pin kept - and goes to LabVIEW otherwise (`fileRouteSkipped`, `docs/in-place-edits.md` §12); a primitive likewise for a same-family pair replacing every match (Add/Subtract, Greater?/Less?, And/Exclusive Or, ...; §13) |
| a Boolean's palette look in EXISTING code (Push Button -> Vertical Slide Switch, Round LED -> Square LED) | `lvai_replace_controls` `{"control","look"}` - written into the FILE by default (2026-12-14), as LabVIEW 2026's Replace saves it: diagram and type table byte-identical, the body's top-left kept (NOT centred, as a 2025 hand-over said), same-part colours carried; a ring or a held VI goes to LabVIEW (`fileRouteSkipped`), `docs/custom-controls.md` "Palette looks in the file" |
| a custom `.ctl`'s or a palette's look (Fuse, Silver, a folder) for EXISTING controls | `lvai_replace_controls` `ctl`/`controlStyle` - each control BUILT IN THE FILE from its `.ctl`'s object by default (2026-12-18, issue #259), as a palette drop builds it; LabVIEW's Replace kept classic colours, widths and text modes and renamed labels, so it is the fallback only (a typedef, a constant, a held VI: `fileRouteSkipped`), `docs/custom-controls.md` "Existing VIs" |
| a terminal's required/recommended/optional in EXISTING code - ONLY when the user asks for exactly that | `pylv_apply` `{"op":"connection"}` - in place; LabVIEW reads the wrapper flag; callers named (`docs/connector-pane-repair.md`) |
| a terminal's SLOT in EXISTING code - ONLY when the user asks for exactly that | `pylv_apply` `{"op":"move"}` - in place; callers that wire a moved terminal break and are named (`docs/connector-pane-repair.md`) |
| delete ONE node of EXISTING code (a loose call, a DQMH `#CodeNeeded` leftover), or put ONE subVI or primitive into an existing wire (an error chain) | `lvai_delete_node` (`bypass` keeps the chain closed) / `lvai_insert_node` - in the FILE, every other uid, place and wire kept, the pin kept, verified from the rebuilt file and by `execState` (2026-12-15; until then only a whole-diagram graft did either, `docs/in-place-edits.md` §14, §15) |
| lay out an EXISTING VI or a whole project with LabVIEW taking no part (pinned save version kept, no LabVIEW needed, 82 VIs in 9 s) | `lvai_layout_diagram(s)` - the FILE route is the default since 2026-12-05 (it was LabVIEW's until then); a VI LabVIEW holds goes to LabVIEW's route (`fileRouteSkipped`), `route: "file"` refuses it instead (`viInMemory`); `verify` is the load check in a RUNNING LabVIEW (`loadCheck`). A tool that scripted into the loaded VI lays it out on `route: "labview"` (`docs/diagram-layout.md` 8l) |
| handle one MORE event in an existing Event Structure - a front-panel one (`"Send": Value Change`, `<This VI>: Panel Close?`, 2026-12-16) or a user event already registered | `lvai_add_event_frame` - in place through VI Server, nothing regenerated, `docs/labview-vit-templates.md` §5 |
| coercion dots on subVI calls | `lvai_coercion_dots` reads the dots LabVIEW SAVED from the FILE by default (the composer writes them as LabVIEW does, since 2026-12-05) and names each one's repair; LabVIEW's sweep where a callee changed since the save or the VI has unsaved changes (`fileRouteSkipped`), `docs/typedef-constants.md` §4a |
| a class, its private data, an accessor | NI's provider VIs through the class tools |
| a DQMH module, or a vendor toolkit under `project\` | the `lvai_dqmh_*` tools (VI Server by path, generated wrappers over LOADED scripters) |
| a property or method no RPC exposes | a generated VI Server helper - the exception; say which route and why |
| `.ctl`, icon, layout, decorations, read with no LabVIEW | pylabview (`pylv_*`) |

**PYLABVIEW FIRST; gRPC IS BEING PHASED OUT** (the user's decision of 2026-11-24). Work looks at
the pylabview backend; NI's gRPC service is not to be supported in the medium term. No compromise
for gRPC's sake: when an architecture or performance decision has to choose, pylabview wins, and a
feature is not held back because gRPC cannot do it (LVOOP class property nodes, issue #153, exist
only there). gRPC code is not removed unasked - it is no longer invested in.
**NI's SERVICE IS USED ONLY WHEN THE USER ASKS FOR IT** (the user's decision of 2026-11-27): no
tool, agent or message switches to `backend: "grpc"` on its own or advises it. A `composerRefused`
is reported with its `UNSUPPORTED` line and the step stops; until that day every agent repeated
such a call once on grpc and several tool messages advised it. `docs/aixml-backends.md`.
**AND IT IS DISABLED UNLESS THE USER'S SETTINGS FILE SAYS `"gRPC_enabled": true`** (the user's
decision of 2026-12-04; absent means false). The entry permits grpc and selects nothing: disabled,
`backend: "grpc"`, the flag and the variable are all refused (`grpcDisabled`), and so is every
tool that is NI's service (`GrpcGate`). Until that day a prompt could switch a call to grpc. Never
write the entry for the user.

**The AIXML tools have two backends**, NI's gRPC service and our pylabview composer, chosen by
the call's `backend`, `--aixml-backend` or `LABVIEWMCP_AIXML_BACKEND`; with none of them,
**pylabview** (the user's decision of 2026-11-05; it was grpc, pylabview only below LabVIEW 2026) -
ALWAYS, for a tool's internal calls too (the user's rule of 2026-11-22; they fell back to grpc
before). A test against the fake gRPC service says so with `FakeGrpcBackend.Use()`.
`"aixmlBackend"` in `%USERPROFILE%\.labviewmcp\settings.json` chooses NOTHING any more (removed
2026-11-17; the server strips both retired keys from an old file at start, `.bak` kept); that
file is optional and holds only `labviewExe`/`labviewPref`, `gRPC_enabled` and `allowedNetworkHosts`. The composer writes the file version of the LabVIEW in use. What needs a running LabVIEW goes over ActiveX there, which
only ATTACHES, never starts LabVIEW. Pass `backend` only when you mean it.
`docs/aixml-backends.md`.

**`lvai_apply_aixml_to_vi` IS NOT CALLED. EVER - unless the user asks for it by name.** It answers
`errorCode 0` and changes nothing. So an edit is a full regeneration, and **a VI whose existing
front panel must survive cannot be edited**: say so and let the user choose - EXCEPT two edits
made in place through VI Server, which keep panel, layout, icon and typedef links (this rule
named no exception until 2026-11-27): a numeric's representation (`lvai_set_representation`, on a
VI or a typedef `.ctl`, whose callers are backed up and saved with `projectPath`) and a primitive
of the SAME SHAPE (`lvai_replace_primitive`). Both refuse a VI that is broken before the edit; a
primitive of another shape is saved BROKEN and reported, with a backup - never repaired by
removing bad wires. `docs/in-place-edits.md`. For a SUPPLIED panel
with an empty diagram, `lvai_graft_diagram` grafts a generated scaffold into it (system clipboard:
one graft at a time; `replaceDiagram` discards existing code). **Graft only the main GUI**; subVIs
are regenerated. A latched button stays latched in the delivered VI. A control AIXML cannot create
(Web Browser) is reached through a `ref{LV.…}` stand-in plus `lvai_bind_control_references`.
`docs/keep-supplied-front-panel.md`.

**`lvai_convert_aixml_to_vi` answers `executable`**; an `eBad` VI is a blocker, never a caveat.

**pylabview:**
- Run the whole edit through `pylv_apply` (call it with no operations first to inspect).
- **CLOSE THE PROJECT, not the VI**, before an edit: `lvai_close_vi` leaves the project loaded and
  LabVIEW compiles it.
- `pylv_apply` strips compiled code, because stale `VICD` returns wrong results or crashes 64-bit
  LabVIEW.
- LabVIEW takes a rewritten VI of the SAME SIZE, written within about 15 s of the version it loaded,
  for that version - not in memory, no error, the OLD code runs (2026-12-15). The server moves the
  file's time on (`StaleLoads`); a script of your own must do it too. `docs/labview-state.md` §6.
- `pylv_rebuild` succeeding is not verification: read the value back after LabVIEW loaded AND
  saved the VI.
- Heap text keeps LF line endings; `DefaultData` is MacRoman.

`docs/pylabview-stale-compiled-code.md`.

**A BOOLEAN'S MECHANICAL ACTION AND A VI'S WINDOW BEHAVIOR ARE AUTHORED** (measured 2026-11-29;
"AIXML cannot carry them" until then): `style` names all six actions on pylabview
(`switchWhenReleased`, `latchWhenReleased`, ...; `latched` is NI's Latch When Pressed), and
`<?lvmcp window behavior="modal"?>` after `</VI>` makes a dialog. An existing VI:
`lvai_set_vi_execution windowBehavior` - VI Server's write of the behavior changes nothing.
A control's state is authored too (2026-12-01): `visible="false"`, `disabled="true"|"grayed"` on
Control/Indicator, the ddo's own objFlags (a typedef: 0x8 on the holder, disable bits on its body);
so is a CAPTION: `caption="text"` shows it and hides the label, `captionVisible="false"` keeps it
hidden - a caption part (partID 82) before the label part, a typedef holder grown to contain it;
so is a numeric's DISPLAY FORMAT: `format="%.2f"` (`%x`, `%.2p`, `%.1f VA`) is the number label's
format string, from which LabVIEW derives Format and Precision - a STRICT `ctl=` typedef takes its
`.ctl`'s on Replace (`formatKept: false`), a plain one keeps it;
so is a Boolean's or ring's PALETTE LOOK (2026-12-08, issue #186): `look="Stop Button"`,
`"Menu Ring"`, `"Round LED"`, ... - the annex part's style id, from parts LabVIEW drew; a look
outside the catalogue is named by the reader (`lookNotCarried`), never dropped in silence;
stripped and reported on grpc (`frontPanelStateIgnored`). The panel WINDOW too (2026-12-01):
`<?lvmcp window left= top= width= height= scrollBars="false"?>` beside `behavior=`, VI Server's
Panel Bounds (the content area) - the composer writes origin, pBounds, the pane's bounds, flags and
four parts (with hidden scroll bars LabVIEW sizes from part 28); `lvai_generate_vi` skips the panel
clean-up for it (Arrange FP moves and resizes the window); ignored and reported on grpc
(`windowTrailerIgnored`). `docs/aixml-reference.md` §9.

**Event structures:**
- **A user event carries data and the handler reads it** - that is the DEFAULT (the user's rule);
  never a Local Variable as a substitute.
- On grpc: a labelled placeholder constant into a prim input, then `lvai_set_event_data_fields`.
  On pylabview the composer writes it in one go.
- **Route the registration refnum into the structure as a `<Tunnel>`**: on pylabview the composer
  then wires the dynamic terminal itself, SHOWS both dynamic terminals, drops a tunnel no frame
  reads, and feeds what reads the registration after the structure from the RIGHT terminal, as
  LabVIEW code passes it on (`dynout` after `</VI>` in an export); `lvai_wire_dynamic_events` does it
  for a VI it did not write (until 2026-12-13 this rule named only the tool).
- A front-panel event can read the control terminal inside its own frame instead of an Event Data
  Node; a user event cannot.
- `lvai_generate_vi_with_events` registers front-panel events.
- A Timed Loop's timing is not in its export; it is set through a WIRED constant
  (`scripts/pylv-set-timedloop.py`).
- Logic inside a construct AIXML refuses goes through a subVI `Call` used as a slot.

`docs/labview-vit-templates.md`, `scripts/templates/README.md`.

**Not every working measurement becomes a tool.** A repeatable operation on the user's code is
productised (script, tool, tests, docs); a one-shot investigation of NI internals is written down.

## Projects and LabVIEW state

**`lvai_open_file`:**
- `Error 1025` means the `.lvproj` path does not exist (or uses forward slashes).
- **Check that the file exists before concluding anything about the machine.**
- `No Error` does not mean the project became active - read `projectBecameActive`. The cause is
  LabVIEW lacking the foreground; the tool retries with it fronted.
- A project with two same-named sibling folders, or a file listed twice, is `Error 74` on open.
  Write a minimal project with no empty folders.

**Delacor's scripters save the project as they go;** an unsaved VI in the project folder raises a
modal `Save changes before closing?` that stops the gRPC service. The DQMH tools refuse while
anything there is unsaved and answer that dialog themselves. During test runs, dismiss popping
LabVIEW dialogs yourself with the least-change button and report it.

**A modal dialog stops the whole gRPC service.** Anything that can raise one - a missing file in a
`.lvlib`, LMock's refusals, the auto-save recovery - is checked from the files first.

**A PROJECT KEPT FOR AN OLDER LabVIEW PINS ITS SAVE VERSION** (`NI.LV.All.SaveVersion`;
`lvai_describe_project` answers `saveVersion`). The composer writes the pinned version (LabVIEW
2015 at the oldest, 2019 until 2026-12-07; below 2019 checked against LabVIEW's own save, not loaded) - for a VI no project lists yet the pin of the `projectPath` the call names,
else of the NEAREST folder holding a project (since 2026-11-30; a VI generated before the
orchestrator listed it came out in the running version until then) and `lvai_generate_vi` then skips the steps that would save through the
running LabVIEW (`savingStepsSkipped`: the clean-ups; on grpc also tidy and icon, which the
composer writes itself since 2026-12-04). Every tool answer gets
`saveVersionCheck` when the call saved a file NEWER than it was or than its pin - report-only,
read from the files. `lvai_save_for_previous` saves such files back in place (project CLOSED;
it does not cover `.lvlib`, `.lvclass` and `.lvproj`), and `lvai_check_links` names the
`vi.lib` links an installed target release lacks. ASSUME EVERY SAVE THROUGH LabVIEW WRITES THE
RUNNING VERSION and end such work with `lvai_save_for_previous`: `lvai_set_vi_icon` and
`lvai_layout_diagram` wrote 26.0 into a 20.0 project with the project active (2026-11-27), and
so did `lvai_set_vi_descriptions`, `lvai_swap_subvis` and `lvai_create_typedef` (the default
routes of `lvai_set_vi_icon`, `lvai_set_vi_descriptions` and `lvai_set_constant` write the file
since 2026-12-05 and keep the pin, `lvai_set_representation`'s, `lvai_replace_primitive`'s and `lvai_create_typedef`'s file routes since 2026-12-06, and so do `lvai_set_class_description` and `lvai_move_to_folder`
when LabVIEW does not hold the owner, `lvai_set_owner_icon` without `applyToMembers`, `lvai_add_to_class`, `lvai_add_class_field`, `lvai_add_to_library` and `lvai_remove_from_library` likewise
(2026-12-06; LabVIEW's route upgraded a 20.0 library to 26.0, `docs/class-icons.md` §9c), and `lvai_layout_diagram(s)` and `lvai_generate_vi`'s
`cleanUpDiagram` when LabVIEW does not hold the VI); kept the pin:
`lvai_set_representation` with `projectPath`, `lvai_bind_pane_typedef`, `lvai_create_library`,
`lvai_add_to_library`, `lvai_remove_from_library`, and `lvai_create_class` and `lvai_create_interface`
since 2026-12-07 (their scratch project carries the pin; a class created into a 25.0 project came
out 26.0 until then, and LabVIEW 2025 refused it with 0x465). The route does not tell - `saveVersionCheck`
does, and NO `saveVersionCheck` means every file the call named or wrote is at or below its pin.
This rule said until that day that a save in the project's instance keeps it, which an agent
read as "project open is enough". Not measured: such files
loaded by the older LabVIEW itself - only 2026 is installed here. `docs/save-version.md`.

## When a tool call fails

`An error occurred invoking 'lvai_…'` is OUR argument-binding message; the detail is on the
server's stderr. Argument problems come back as `badArguments` data; a near-miss name is folded,
an undeclared one refused - but the Claude client DROPS undeclared keys before sending, so a tool
whose parameters are all optional guards "these arguments ask for nothing" itself. Unknown keys
inside any `casesJson`/`*Json` are refused by name. A schema `default` key makes the client demand
the argument, so defaults are folded into descriptions. **A new parameter cannot be accepted in the
session that added it**: the client fetched the tool list at session start.
`docs/tool-argument-errors.md`.

**NO CALL MAY REACH THE CLIENT'S 60 s**: past it the client drops the connection, every call in
flight fails with `Connection closed`, and a NEW server process takes over (measured 2026-11-22).
So every tool answers `stillRunning` after 50 s (`LateCalls`) with a `jobId`, and
`lvai_job_status jobId` collects it (the same call again does too - a field build of 2026-11
re-sent whole argument sets because it knew only that way); jobs
go to disk (`JobStore`) so the next process can hand them out, and a server waits for its jobs
before it exits. `docs/dqmh-scripting.md` §9g.

**Write down what was measured and leave the "cannot" out** - an impossibility stated as fact stops
anyone looking again. When a description explains a mechanism, check the mechanism.

**A NETWORK PATH OUT OF A FILE IS NOT OPENED** (2026-12-16): asking whether `\\server\share\X.vi` exists
signs the user in to that server, and a project or class can name any. Open are the shares the call's
own arguments name, the active project's, and `allowedNetworkHosts` in the user's settings file - never
write that entry for them. The rest counts as missing and is listed in `networkPathsNotOpened`: show it
to the user. New code uses `File`, `Directory` and `XmlFile.Load` as they are (they are guarded), never
`System.IO.File`, `new FileInfo` or `XDocument.Load(path)`. `docs/network-paths.md`.

## When LabVIEW disappears

- Starting LabVIEW through our tools empties `LVAutoSave` first, because a recovery dialog would
  stop the service (`keepAutoSave` opts out).
- Read `labviewHealth.lastCrash` (`pylv_status`) FIRST: the newest Windows crash dump,
  `%LOCALAPPDATA%\CrashDumps\LabVIEW.exe.<pid>.dmp`, with exception, faulting module and a known
  signature. NI's log holds no crash in Windows code, and its last DWarn then passes for the cause
  (2026-12-11: a harmless "Wiring insanity" four minutes before a shell fail-fast).
- Then NI's own log, `%TEMP%\LabVIEW_32_<ver>_interactive_<user>_cur.txt` - copy it before
  restarting. Windows' Application log records such a crash only as module and offset.
- The gRPC service logs separately, under `%ProgramData%\National Instruments\AIAssistants\Logs`
  (newest file).
- `dwarnCount` counts events. The `[Executing: …]` tag names where a warning was emitted, not what
  caused it.
- Validation is not risk-free: helpers are validated once and cached under
  `%TEMP%\LabVIEWMCP\helpers\` - do not clear that cache without cause.

`docs/labview-crash-signatures.md`.

## Writing things down

**Empirically derived `lvai` behaviour belongs in `docs/`, not only in the conversation.** Record
the measurement AND the symptom that led to it. Correct a document when a measurement contradicts
it, and say what the old text claimed. When a measurement contradicts a number, fix the thing that
PRODUCES the number. A rule that has to survive into a shipped build belongs here or in a served
document; `experiments/` does not ship.

## Where the knowledge lives

| Question | Document | Tool |
|---|---|---|
| Read or write AIXML | `docs/aixml-reference.md` | `lvai_aixml_reference` |
| Whole VIs to copy shapes from | `scripts/aixml-skeletons/README.md` | — |
| What validation does NOT catch; lint with no LabVIEW | `docs/aixml-reference.md`, `docs/aixml-lint.md` | `lvai_check_aixml`, `scripts/aixml_lint.py` |
| What the pylabview composer cannot build yet, ranked by use | `docs/pylabview-palette-coverage.md` | `experiments/palette-sweep/` |
| AIXML without NI's service; which LabVIEW and INI the server uses | `docs/aixml-backends.md` | `backend`, `lvai_list_labview_installations` |
| A multi-VI build by several agents | `docs/build-contract.md` | `lvai_check_build_contract` |
| Where tokens and time go | `docs/token-economy.md`, `docs/workflow-economics.md`, `docs/ideen-schneller-und-weniger-tokens.md` | — |
| Tool descriptions before shortening; this file before the rewrite | `docs/tool-descriptions-archive.md`, `docs/claude-md-archive.md` | — |
| VI Server properties and methods | `docs/vi-server-reference.md` | `lvai_vi_server_reference` |
| A graph's plots, scales, cursors (`Plot.Plot Name`, sub-object fields) | `docs/aixml-reference.md` §8, `scripts/aixml-skeletons/graph-plot-names.xml` | `lvai_vi_server_reference query=`, `lvai_check_aixml` |
| Call targets; NI examples | `docs/example-corpus.md` | `lvai_palette_index`, `lvai_example_index` |
| Terminal names; pane positions | `docs/aixml-reference.md` §2/§8 | `lvai_vi_terminals`, `lvai_connector_pane` |
| Calling loaded project code | `docs/aixml-call-loaded-vi.md` | `lvai_generate_vi` |
| Generate one or many VIs | `docs/bulk-operations.md` | `lvai_generate_vi`, `lvai_generate_vis` |
| Run a VI and read every value; drive events | `docs/vi-server-reference.md` | `lvai_run_vi_and_read_values` |
| Start a VI, drive it while it runs (press, set, read), stop it | `docs/running-vi.md` | `lvai_running_vi` |
| Is a VI broken, and why | `docs/error-list.md` | `lvai_exec_state`, `lvai_error_list` |
| House rules of SAVED files, no LabVIEW; wirelint upstream version | `docs/offline-audit-evaluation.md` | `lvai_audit_files` |
| LabVIEW's outside state; VIs in memory | `docs/labview-state.md` | `lvai_labview_state`, `lvai_vis_in_memory` |
| Diagram size; layout | `docs/diagram-size.md`, `docs/diagram-layout.md` | `lvai_layout_diagram` |
| Front-panel arrangement (Clean Up Panel) in the file | `docs/panel-layout.md` | `lvai_generate_vi` `cleanUpPanel` |
| Diagram comments; rendering | `docs/diagram-comments.md` | `lvai_render_diagrams` |
| Keep a supplied front panel | `docs/keep-supplied-front-panel.md` | `lvai_graft_diagram`, `lvai_bind_control_references` |
| Custom controls; control palettes (Fuse/NXG, Silver, any folder of `.ctl`) | `docs/custom-controls.md` | `controlStyle`, AIXML `ctl=`, `lvai_replace_controls` |
| Control references | `docs/control-reference-binding.md` | — |
| Event structures, user events, `.vit` templates | `docs/labview-vit-templates.md`, `scripts/aixml-skeletons/user-event-two-loops.md` | `lvai_generate_vi_with_events`, `lvai_wire_dynamic_events`, `lvai_set_event_data_fields` |
| Malleable VIs | `docs/malleable-vis.md` | `lvai_make_malleable` |
| VI execution settings: reentrancy, inline, priority, ... | `docs/vi-execution-settings.md` | `lvai_set_vi_execution` |
| Icons of VIs, classes, libraries | `docs/class-icons.md` | `lvai_set_vi_icon`, `lvai_set_owner_icon`, `lvai_read_icons` |
| Classes and their private data | `docs/lvclass-creation.md` | `lvai_create_class`, `lvai_add_class_field`, `lvai_create_accessors`, `lvai_describe_class` |
| Class housekeeping: description, folders, members, VI descriptions | `docs/lvclass-creation.md` §10, §10f/§10g (file routes) | `lvai_set_class_description`, `lvai_move_to_folder`, `lvai_add_to_class`, `lvai_set_vi_descriptions` |
| Interfaces | `docs/lvclass-interfaces.md` | `lvai_create_interface`, `lvai_set_class_interfaces` |
| Class methods | `docs/class-method-tooling.md` | `lvai_add_class_method` |
| Libraries | `docs/library-creation.md` (§8, §9, §11 file routes) | `lvai_create_library`, `lvai_add_to_library`, `lvai_remove_from_library` |
| Actor Framework; overrides | `docs/labview-actor-framework.md`, `docs/af-override-tools.md` | `lvai_create_message_class`, `lvai_create_override`, `lvai_af_add_hook` |
| Typedefs; a `.ctl`'s kind (Control, Type Def, Strict) | `docs/typedef-constants.md`, `docs/typedef-disconnect.md` (§15) | `lvai_create_typedef`, `lvai_set_ctl_kind`, `lvai_describe_ctl`, `lvai_bind_*`, `lvai_coercion_dots` |
| DQMH | `docs/dqmh-patterns.md`, `docs/dqmh-scripting.md` | `lvai_dqmh_reference`, `lvai_dqmh_*` |
| `.lvproj`, `.lvlib`, `.lvclass` structure | `docs/lvproj-structure.md`, `docs/lvlib-lvclass-structure.md` | `lvai_lvproj_reference`, `lvai_lvlib_reference` |
| Unit tests (Caraya) | `docs/labview-unit-testing.md` | `lvai_generate_test`, `lvai_generate_class_test`, `lvai_generate_method_test`, `lvai_run_caraya_tests` |
| LUnit; mocks | `docs/labview-lunit-testing.md`, `docs/labview-lmock-mocking.md` | `lvai_lunit_*`, `lvai_generate_mock_class` |
| Placeholders and swaps | `docs/labview-unit-testing.md` §3a | `lvai_placeholder_subvi`, `lvai_swap_subvis` |
| Change one constant | `docs/in-place-edits.md` §11, `docs/cold-build-typedef-gdevcon.md` §7 | `lvai_set_constant` |
| Change a numeric's representation, replace a primitive, delete a node or insert one into a wire, in place | `docs/in-place-edits.md` | `lvai_set_representation`, `lvai_replace_primitive`, `lvai_delete_node`, `lvai_insert_node` |
| pylabview route and edits | `docs/pylabview-controls.md`, `docs/connector-pane-repair.md` | `pylv_route`, `pylv_apply` |
| Stale compiled code | `docs/pylabview-stale-compiled-code.md` | `pylv_apply` |
| Network streams; tag refnums; IVI on pylabview | `docs/network-streams.md`, `docs/aixml-backends.md` | — |
| NI-IMAQdx and NI Vision (IMAQ) | `docs/imaq-support.md` | — |
| What cold builds found | `docs/cold-build-*.md` | — |
| Why a tool call failed with no detail | `docs/tool-argument-errors.md` | — |
| Network paths: what is opened, `allowedNetworkHosts`, `networkPathsNotOpened` | `docs/network-paths.md` | — |
| Station check; crashes | `docs/aixml-backends.md`, `docs/labview-crash-signatures.md` | `pylv_status` (`labviewHealth`), `lvai_status` (`backend: "grpc"` for NI's service) |
| The tools from a shell, one process per call (`--call`); what a later call needs goes through `SharedState`, never a static alone | `docs/cli-mode.md` | `LabVIEWMCP --call`, `--tools`, `--describe-tool`, `--brief` |
| Releases and versions | `docs/release-versioning.md` | `LabVIEWMCP --version` |
| A decimal-comma region: server, tests, helpers; the whole suite in another culture | `docs/culture-and-decimal-point.md` | `LABVIEWMCP_TEST_CULTURE` |
| Files for an older LabVIEW: a project's pinned save version; `vi.lib` links the target lacks | `docs/save-version.md` | `saveVersionCheck` on every answer, `lvai_save_for_previous`, `lvai_describe_project`, `lvai_check_links` |
| Test a branch build against LabVIEW before a client restart | `scripts/mcp_drive.py` (its header) | `python -I scripts/mcp_drive.py <exe> <calls.json>` |

The served documents are embedded in the assembly and byte-verified on every build; all of `docs\`
is copied beside the exe as well.

## The agent definitions

The `labview-*` agents in `.claude/agents/` are read at SESSION START: a change needs a client
restart. `plugin/agents/` is GENERATED - run `scripts/Sync-PluginAgents.ps1`, never edit it by
hand (`PluginAgentTests` fails on drift). Keep `description:` a folded block scalar
(`description: >-`): an unquoted `: ` in it makes the agent vanish with "Agent type not found". A
tool a phase needs must be in the agent's roster, AND a phase must say when to use it. LUnit is
installed in the 32-bit tree; resolve the install root from the running process.

## Build and test

```bash
powershell -ExecutionPolicy Bypass -File build.ps1
powershell -ExecutionPolicy Bypass -File .githooks/run-tests.ps1
```

Use the second rather than a bare `dotnet test`: it stops a server running from THIS tree (which
locks the exe), and after either command the `lvai_*` tools are gone until the client restarts.

- The gate leaves out `[Trait("Category", "Interactive")]` tests - they press keys and need the
  focus, so the user's own work fails them. `-IncludeInteractive` runs them, hands off the keyboard.
- THE PRE-PUSH HOOK TESTS AS GITHUB DOES (`run-tests.ps1 -AsOnGitHub`, the user's decision of
  2026-12-16): a fresh clone of HEAD, LabVIEW hidden - only `release.yml` tests on GitHub, no pull
  request does, and v3.8.6 failed there. Tests needing LabVIEW skip in it: run the command above too.
  It ends with five calls of the built exe (`.githooks/smoke-cli.ps1`), which GitHub does not run.
- `dotnet` needs the per-user SDK (`%USERPROFILE%\.dotnet`) first on `PATH`; the gate finds it.
- **Never run `dotnet msbuild -t:Compile`** and never build to a redirected output path: both
  produce a DLL without embedded resources. Recovery: delete `obj`/`bin` of both projects and
  build normally, then read `build.ps1`'s whole tail.
- Never identify this repository by `.git` (a worktree's is a file); a test that shells out to
  `git` strips `GIT_*` first.
- On a dev build, `serverCommit` is the HEAD at build time: ask the DLL (`grep -a`), not the id.
- **A release tag is `vX.Y.Z`**, checked with `scripts/Assert-ReleaseTag.ps1`. **Never publish
  `build.ps1`'s output** - only the release workflow's archive. The plugin IS that archive
  unpacked. Two lists decide what ships, the `.csproj` and `release.yml`'s staging step: a file
  named individually must be added to both. `docs/release-versioning.md`.

---

# CLAUDE.md passages before the removal of NI's gRPC service (2026-12-21)

NI's gRPC service was removed from the server on 2026-12-21 (`docs/grpc-removal-plan.md`). These are
the passages of `CLAUDE.md` that change made untrue, VERBATIM as they stood that day, in file
order; each was replaced by a single-route rule or dropped. The NI-converter findings behind them
are in `docs/aixml-backends.md`, section "History: NI's gRPC service".

`docs/` (the pointer after each rule) and, verbatim as of 2026-11-01 and 2026-12-19, in
`docs/claude-md-archive.md`.

---

an export depends on its subVIs too. So browsing examples is cheap - browse. On the pylabview
backend the server reads the examples into the cache in the background after a start and deletes

---

  (`ref{GenClassTagFlatten.IMAQImage.IMAQImage}`) composes only on the pylabview backend - NI's
  converter builds it as `Generic Tag Thing` and breaks the VI. `style="Image Display"` on it

---

- **Project-local code resolves BY FILE on pylabview**: near the caller, or anywhere the project
  lists with `projectPath` on the generating call - nothing is opened (`docs/aixml-backends.md`,
  issue #163). On grpc it resolves by bare name once it is LOADED (`lvai_open_file`, through its
  project when one is active). `ValidateAIXML` still refuses it, so use `lvai_generate_vi`, which
  converts past an `Unsupported SubVI` refusal and gates on executability. A `.ctl` is never a
  `Call` target. `docs/aixml-call-loaded-vi.md`.

---

Every validation leaves a scratch `LVMCP Validate.vi` (numbered `…2`, `…3`) in memory that cannot
be closed; "Don't Save - All" at exit is always safe. `docs/scratch-vis-in-memory.md`.

---

**A SKELETON BEFORE A LOOKUP**: `scripts/aixml-skeletons/README.md` indexes whole VIs that were
generated on both backends and run - clusters

---

it. A new one is added only after it was generated on BOTH backends and RUN (a `Release Queue`

---

TEXT attributes - `description`,
a `FreeLabel`'s `comment`, a structure's `label` - take a RAW comma and colon on both backends
(measured 2026-11-18)

---

the ones others read (`AixmlShorthand`, before the check, the composer and NI's service). A written

---

call per set. A VI that does not end runs only with `runForMs` - the untimed
helper blocks the whole gRPC service. An event-driven VI

---

**PYLABVIEW FIRST; gRPC IS BEING PHASED OUT** (the user's decision of 2026-11-24). Work looks at
the pylabview backend; NI's gRPC service is not to be supported in the medium term. No compromise
for gRPC's sake: when an architecture or performance decision has to choose, pylabview wins, and a
feature is not held back because gRPC cannot do it (LVOOP class property nodes, issue #153, exist
only there). gRPC code is not removed unasked - it is no longer invested in.
**NI's SERVICE IS USED ONLY WHEN THE USER ASKS FOR IT** (the user's decision of 2026-11-27): no
tool, agent or message switches to `backend: "grpc"` on its own or advises it. A `composerRefused`
is reported with its `UNSUPPORTED` line and the step stops. `docs/aixml-backends.md`.
**AND IT IS DISABLED UNLESS THE USER'S SETTINGS FILE SAYS `"gRPC_enabled": true`** (the user's
decision of 2026-12-04; absent means false). The entry permits grpc and selects nothing: disabled,
`backend: "grpc"`, the flag and the variable are all refused (`grpcDisabled`), and so is every
tool that is NI's service (`GrpcGate`). Never
write the entry for the user.

**The AIXML tools have two backends**, NI's gRPC service and our pylabview composer, chosen by
the call's `backend`, `--aixml-backend` or `LABVIEWMCP_AIXML_BACKEND`; with none of them,
**pylabview** (the user's decision of 2026-11-05) -
ALWAYS, for a tool's internal calls too (the user's rule of 2026-11-22). A test against the fake gRPC service says so with `FakeGrpcBackend.Use()`.
`"aixmlBackend"` in `%USERPROFILE%\.labviewmcp\settings.json` chooses NOTHING (the server strips both retired keys from an old file at start, `.bak` kept); that
file is optional and holds only `labviewExe`/`labviewPref`, `gRPC_enabled` and `allowedNetworkHosts`. The composer writes the file version of the LabVIEW in use. What needs a running LabVIEW goes over ActiveX there, which
only ATTACHES, never starts LabVIEW. Pass `backend` only when you mean it.
`docs/aixml-backends.md`.

---

outside the catalogue is named by the reader (`lookNotCarried`), never dropped in silence;
stripped and reported on grpc (`frontPanelStateIgnored`). The panel WINDOW too:

---

clean-up for it (Arrange FP moves and resizes the window); ignored and reported on grpc
(`windowTrailerIgnored`). `docs/aixml-reference.md` §9.

---

- On grpc: a labelled placeholder constant into a prim input, then `lvai_set_event_data_fields`.
  On pylabview the composer writes it in one go.

---

modal `Save changes before closing?` that stops the gRPC service. The DQMH tools refuse while

---

**A modal dialog stops the whole gRPC service.** Anything that can raise one

---

running LabVIEW (`savingStepsSkipped`: the clean-ups; on grpc also tidy and icon, which the
composer writes itself). Every tool answer gets

---

- The gRPC service logs separately, under `%ProgramData%\National Instruments\AIAssistants\Logs`
  (newest file).

---

| AIXML without NI's service; which LabVIEW and INI the server uses | `docs/aixml-backends.md` | `backend`, `lvai_list_labview_installations` |

---

since 1904, which the pylabview composer writes and NI's converter discards (2026-11-29,

---

`description`. A missing or undeclared attribute costs the whole document as `Error -2628` with
nothing written - and only `lvai_validate_aixml` names the cause (line and column); convert does
not. `docs/cold-build-conveyorrig.md`.

---

**A property name with its category dropped KILLS LabVIEW in `ConvertAIXMLToVI`**
(`read+Version Number` for `Application\3AVersion Number`). Convert and validate refuse such a
document before the RPC (`propertyNameWouldCrashLabview`). `docs/aixml-reference.md`.

---

**Validate, then verify by RUNNING.** Validation says nothing about behaviour, and for a class wire
it is STRICTER than conversion (convert writes, validate refuses). Run with

---

| a property or method no RPC exposes | a generated VI Server helper - the exception; say which route and why |

---

- Validation is not risk-free: helpers are validated once and cached under
  `%TEMP%\LabVIEWMCP\helpers\` - do not clear that cache without cause.
