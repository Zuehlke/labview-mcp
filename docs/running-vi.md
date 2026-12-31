# A VI that keeps running: `lvai_running_vi`

`lvai_run_vi_and_read_values` runs a VI and ends it within one call (with `runForMs` it takes a
snapshot and aborts). An application, a DQMH tester or a Run VI is different: it is started once and
then operated - a button pressed, a value changed, an indicator read - and stopped at the end. Both
field projects built their own helper family for that (one: launch, signal and snapshot
helpers driven over ActiveX; the other: a helper VI per run to press, set and read a tester), and
both met the same wall: a helper run through NI's service runs in the add-on's application instance,
where a VI running in LabVIEW's main instance is not found (error 1004, measured in one of them).

`lvai_running_vi` does it over ActiveX, in LabVIEW's main instance, with no NI service. One action
per call:

| action | what it does |
|---|---|
| `start` | sets `valuesJson`'s controls, opens the front panel, runs WITHOUT waiting, returns. The open panel keeps the VI in memory after the call lets go of it. A broken VI is not run; one already running is left as it is. One that ran and ENDED within the 300 ms before the first look answers `endedAlready` and is a success, so a scenario can read it; until 2026-12-26 that was a failed step and the reads were skipped (ATM run 47). It fails only where a later step has to drive the VI (`press`, `signal`, `set`, `closeBox`), which the note names |
| `read` | the execution state and the values; `controls` names them one per line, else every control and indicator of the panel (read from the file by pylabview's reader - ActiveX cannot list them) |
| `set` | `valuesJson` with `SetControlValue`: NO Value Change event fires |
| `press` | each boolean in `controls` written TRUE with Value (Signaling): its Value Change event fires. A LATCHED boolean is pressed by key instead (`pressedByKey`, below) |
| `signal` | `signalsJson`, `[{"control":..,"value":..}]`, each written with Value (Signaling) in order, `signalGapMs` between |
| `closeBox` | clicks the X of the running VI's panel; `panelStayedOpen` says what the VI made of it (last section) |
| `stop` | presses `stopControl` if given, waits up to `waitMs` for the VI to end, then ABORTS it if it still runs (`abort: false` leaves it), and closes its panel |
| `steps` | a whole scenario in ONE call - see the next section |

## `steps`: a scenario in one call (2026-11-17)

`stepsJson` is a JSON array run in order, each element one action:

```json
[{"start":{}},
 {"set":{"Run Interlock":true,"Fuel Control Valve":40}},
 {"press":"Boiler Reset"},
 {"wait":500},
 {"read":["Status"],"expect":{"Status":"Ready","Time Count":">=0"}},
 {"signal":[{"control":"Flame","value":"35"}]},
 {"expect":{"Pilot LED":"true"}},
 {"stop":"stop"}]
```

- `start` and `set` take `{"control":"value"}` (a JSON number or boolean is written as text);
  `press` a name or an array of names; `signal` the same array as `signalsJson`; `wait`
  milliseconds (up to 120 000); `stop` null, a stop control's name, or
  `{"stopControl":..,"waitMs":..,"abort":..}`. A stop with no stop control waits 500 ms before
  the abort (the single action's 5 s default was paid on every bare stop in the first live check).
- `read` + `expect` reads the named values plus every name in `expect`; `expect` alone reads what it
  checks. An expectation is equality - numbers compared as numbers, other text case-insensitive (a
  boolean reads `true`) - or a prefix: `>=`, `<=`, `>`, `<` (numbers), `!=`, `~` (contains).
- A name may be `Cluster.Element`: a field of a cluster control or indicator, found by its label
  in the panel's type and picked out of the cluster's value. ActiveX reads top-level controls only;
  LabVIEW's answer for any other name is "parameter %p not found in the VI's connector pane" with
  `%p` unfilled, which the tool translates.
- A steps `set` may name `Cluster.Element` too (2026-11-18): the cluster is read as it is, the
  field replaced in its literal (`[0,true,false]`), and the whole cluster set - fields of one
  cluster in one write. A live check found `set` refusing `Boiler Simulation Controls.Run Interlock`.
- A name may be `Control@Property` (2026-11-18): `@Disabled` reads `Enabled`, `Disabled` or
  `Disabled and Grayed Out`; `@Blinking`, `@Visible` and `@Key Focus` read `TRUE`/`FALSE`. The
  control is one on the panel - top-level or on a tab control's page, since 2026-12-11 - or a
  `Cluster.Element` one level down (`Boiler Controls.Pilot@Blinking`).
  ActiveX reads a VALUE only, so these come from the composed helper `scripts/lvai_control_props.xml`,
  run while the VI is held: one run lists every control's four properties, whatever the step asks.
  An unknown property or a label it did not list is a named `problem`. Why: the second CLD round
  left an ATM's enabled/disabled buttons and a Boiler's blinking Pilot "not verifiable".
- Every step answers its own `ms`, so a lagging application is told apart from a slow step.
- **When a value was read** (2026-12-30): `atMs` is the moment the step was done IN LabVIEW, counted from the start of the
  scenario; `queuedMs` stands beside it when the step waited 500 ms or more for other calls. In ATM run cold-9 a read after an
  inactivity timeout took 6.4 s because another agent's call held LabVIEW; the timeout had fired meanwhile, and the agent
  looked for a fault in its VI. A failed expectation of such a read now says READ LATE in `firstFailure`: repeat the
  scenario when LabVIEW is free before changing the VI.
- Each step runs through the same code as the single action and answers a cut-down result. A
  failed EXPECTATION is recorded and the scenario goes on; a failed ACTION ends it, the remaining
  steps are listed `skipped`, and the last `stop` step still runs when the VI is running
  (`cleanup: true`), so a scenario never leaves the VI running.
- The answer: `ok` (every step ran, every expectation held), `expectations` `{passed, failed}`,
  `firstFailure`, `steps`.
- It is a resumable job: a scenario longer than the answer window answers `stillRunning`; call
  again with the SAME arguments to collect it.

Why: in the first CLD benchmark round (2026-11-17, four exams, one build each) every application
was driven one action per call - 49 `lvai_running_vi` calls in one build, 20-34 drive calls in the
others. Each was about half a second in LabVIEW and about five seconds of model turn: 2-4 minutes
of each build, the largest repeated cost after reading the spec.

### A scenario keeps LabVIEW to itself (2026-12-30)

Until then every step queued for LabVIEW by itself, and between two steps another agent's call could take its turn. In ATM run
cold-12 a press of `Enter` waited 13.2 s and, in the repeated drive, 21.9 s; the ATM ends a session after 10 s without input, so
14 and 3 expectations of a right VI failed. `queuedMs` showed the cause and could not prevent it.

Now a scenario takes LabVIEW once, before its first step, and gives it back after its last. The panel is read and the helper VIs are composed
before that, so nobody waits for file work. One turn lasts 30 s at most (`MaxTurnMs`): then the calls waiting go first and the
scenario queues for a new turn. A `wait` that would not end within the turn is waited out without LabVIEW. 30 s
covers every scenario of the ATM runs cold-9 to cold-12 (4 to 30 s by itself) and stays below the 45 s that is the smallest default time budget
of a tool. A scenario that gets no turn within its own budget did nothing: `comCallNotStarted` on its first step.

Measured on `ATM_30_12_2026_PC_6`: the 48-step drive of that run beside two Caraya suites and an `lvai_exec_state` over 21 VIs, one server process,
the older build against this one.

| | drive | expectations | longest wait of a step | all four calls done |
|---|---|---|---|---|
| the others start with the drive, before (3 times) | 37.0 to 37.6 s | 28 of 28 | 22.1 s, at a step no timeout runs in | 37.0 to 37.6 s |
| the same, now (3 times) | 14.5 to 14.6 s | 28 of 28 | none | 41.6 to 41.8 s |
| the others start 5 s into the drive, before (2 times) | 37.0 and 37.1 s | **19 and 16 of 28** | 12.5 and 21.7 s | 37.0 and 37.1 s |
| the same, now (2 times) | 14.3 and 14.4 s | 28 of 28 | none | 41.7 and 42.4 s |

THE PRICE: the calls beside it come about 13 s later (the length of the drive), and all four together take 4 to 5 s longer, because LabVIEW stands
still in the scenario's own waits (6.3 s here). One drive that need not be repeated pays for several of these.

It holds back calls of the SAME server process only (and those of `--call`), not a second client session or a person at the screen.

### What goes into a scenario's wait (2026-12-31)

In ATM run cold-17 two drives held LabVIEW for 52 s, 17 s of one of them the scenario's own waits, and calls that take a fraction of a second waited
41 to 61 s. Now a `wait` step of 1 s or more lets BRIEF calls in, one after the other (`LabViewGuests`); the step says how many (`letIn`).
What goes in is decided from what was measured, and nothing in it knows an application:

- only a kind of call that changes nothing in LabVIEW and is ours: a VI's state, a print (render), a look at the memory, a file written
  unless LabVIEW holds it. NEVER a run of the user's VI;
- only a kind this server has timed three times or more, and only when the LONGEST of the last 16, half as much again, fits;
- never into the last quarter of the wait (500 ms at least), so the next step finds LabVIEW free;
- an answer the running VI had a part in (a subVI reads as reserved, a file is held) is thrown away and asked again after the scenario;
- one that takes longer than any before it delays the next step, and that step's `queuedMs` says by how much.

Measured on `Stair Light.vi`, written for this and no exam: `Press` turns a light on for 8 s by the application's own timeout. The drive waits 5, 5 and 4 s
and expects it on, off and on again; the other calls start 2.5 s into it. One server process, the older build against this one, twice each:

| | before | now |
|---|---|---|
| the drive; expectations | 17.8 and 17.7 s; 5 of 5 | 17.7 and 17.8 s; 5 of 5 |
| three VIs generated, after being asked | 20.9 and 20.8 s | **5.4 and 5.2 s** |
| a diagram rendered | 15.5 and 15.4 s | **0.2 s** |
| states of three VIs in ONE call | 17.6 s | 15.9 and 16.3 s |
| state of the running VI itself | 16.0 and 15.9 s | 15.6 and 15.7 s |

Still waiting for the scenario's end: an `lvai_exec_state` over SEVERAL VIs (it holds each open, and loading one can take as long as its toolkit does),
`lvai_coercion_dots`, runs, layouts through LabVIEW - and, while somebody asks for the state of a VI the scenario holds, the
other state reads behind it, which share one helper VI.

## A native JSON array as a value (2026-12-17, issue #250)

`inputsJson`, `inputSetsJson`, `valuesJson` and a step's `start`/`set` take an array as a JSON array
(`["a","b"]`, `[[1,2],[3,4]]`) and a cluster as one in element order (`[false,0,"text"]`). Reported
on v3.9.0 and caused by `JsonNode.ToString()`, which INDENTS: the literal's splitter knows quoted
items, but not behind a line break, so `["alpha","beta"]` reached the VI as `\r\n  "alpha"` and
`\r\n  "beta"\r\n`, with `ok: true`; numbers survived, because they are trimmed. `Rpc.ArrayLiteral`
now writes the AIXML literal with `\2C` and kin. Measured on LabVIEW 2026 with the report's
`Echo Strings.vi`: `["alpha","beta"]`, `["alpha",""]`, `[]`, `[""]` and an array holding a comma with
a line break, brackets and a backslash all came back unchanged.

Refused by name (`badArguments`), every set of a batch before the first run: a JSON object (no
element order), a null element. An array for a control that is neither array nor cluster is
`inputNotConvertible`. `signalsJson` takes arrays of numbers and booleans as before and refuses one
holding text - its converter (`LvXmlLiteral`) has no quoting; write LabVIEW XML there.

## A cluster or array is written whole (2026-11-19)

`set` and `signal` take a cluster or array as LabVIEW's XML, the whole value - that is how
LabVIEW itself writes one, and pressing ONE button of a cluster of buttons is a signal of the
whole cluster with that element TRUE (measured in a benchmark build: it works for LATCHED
buttons inside the cluster too, which a write to the element alone would refuse). No short form
for one element was added: the user's call, the whole cluster is normal behaviour.

**A bracket literal works too, since 2026-11-26** (`[false,true,false]`, `[1.5,2]`), in `signal`,
in a `steps` signal and in `lvai_run_vi_and_read_values` `signalsJson` on pylabview - the form
`set` and `inputsJson` already took. The server reads the control's type from the file and
converts the literal with the same converter as `lvai_set_constant` (`LvXmlLiteral`); a value
that is not a literal, or a control that is not a cluster or array, passes as written. Before,
the literal went to the helper as text and it answered error 1103 - three benchmark rounds tried
it once each, having learnt it from `set`. A literal that does not fit the type is refused by
name (`signalNotConvertible`) before anything is signalled; an enum, path or refnum inside the
cluster is refused so, as `lvai_set_constant` refuses it. Gives up: one panel read from the file
(pylabview, no LabVIEW) when a value is a bracket literal. NI's gRPC route of
`lvai_run_vi_and_read_values` passed the text; it was removed on 2026-12-21.

## Rings and enums: driven by item name, an enum read by item name (2026-12-08)

Found on the issue #186 demo VIs (`C:	emp\LookDemo`, `C:	emp\LookDemo2`): a `signal` to a ring
or an enum answered Error 1103 by name and by number alike - the signal helper chose its conversion
by Class Name and had no Ring or Enum frame, so both fell to Unflatten From XML. Both signal helpers
now look the text up in the control's `Strings []` and otherwise read it as a number. A `start` or
`set` value for a ring whose values are its indices takes an item name too (`PanelItem.InputType`).

**A ring item is written as its VALUE, and unknown text is refused (2026-12-19, issue #263).** The
lookup above wrote the item's POSITION in `Strings []`, and text that is no item as Fract/Exp String
To Number of it - 0 for a word. A text ring with values of its own (Edit Items, "Sequential values"
off) got the wrong number with `ok: true`; the issue's GUI sent 0 and 2 to an instrument instead of
1 and 3. Measured before the fix on LabVIEW 2026 with ring `Data Type` (Int16 = 1, Int32 = 2,
Float = 3): `"Float"` wrote 2, `"Int16"` 0, `"Flaot"` 0 and fired the Value Change event. Both
signal helpers now read `Strings And Values []` in the Ring frame and write the found item's
VALUE; the Ring, Enum and TabControl frames take other text only as a WHOLE number (`Match
Pattern` `^[ \t]*[-+]?[0-9]+[ \t]*$`, then `Decimal String To Number`) and otherwise raise error 1, "'<text>' is neither
an item of this control nor a whole number", so nothing is written, later signals are skipped and
the answer is `ok: false`. An enum's and a tab control's index IS its value, so only their typo
case changed. A `start` or `set` value for ANY ring with saved items now takes an item name as that
item's value or any number of the ring's base type (`ring uint16{Int16=1,Int32=2,Float=3}`): it
refused every number past the last saved item, and a ring whose list is filled at run time (a port
list) is saved with one. The frames call NO vi.lib VI: a first version used `Trim Whitespace` and
`Error Cluster From Error Code`, and the pre-push gate, which composes `lvai_run_for_ms` on a
station without LabVIEW, refused it (`'Trim Whitespace (string).vi' is neither near the caller nor
in the installation`). The error is a `Bundle By Name` of status, code and source instead.

A `read` - and so an `expect` - answered an ENUM by its index, which ActiveX hands over
(`Direction shown` read `1`); `lvai_run_vi_and_read_values` answers the item name. The read now
names the item too, from the panel's types read from the file (`ComValues.EnumItemName`), so an
expectation names the item: `{"Direction shown":"Reverse"}`. A RING still reads as its number, as
in `lvai_run_vi_and_read_values`. `RingSignalTests`.

## Controls on a tab control's page (2026-12-11, issue #208)

A `signal`, a `press`, a `Control@Property` read and `lvai_run_vi_and_read_values`' `signalsJson`
and `disabled` answered nothing for a control on a TAB CONTROL's page: Error 1055 ("not a control
on the panel"), or "no control labelled". Each helper that finds a control by its label collected
`Front Panel` -> `Controls[]`, which holds the TOP-LEVEL controls only; Search 1D Array answered
-1 and the Class Name node of the invalid refnum raised 1055. Reads and `set` were not affected:
ActiveX finds a control by name anywhere on the panel.

The four helpers (`lvai_signal_running`, `lvai_focus_control`, `lvai_control_props`,
`lvai_run_for_ms` twice) now walk the panel's controls breadth-first: every `TabControl` appends
the `Controls on Page[]` of each of its `Pages` to the list, so a tab control on a page is walked
too, and the top-level controls come first - a top-level label wins over a page control of the
same name. NI's own `exnSharedSub get all control refnums.vi` (vi.lib, express) walks the same two
properties. A cluster on a page is listed with its elements as on the panel.

The same repro found a second gap: a KNOB is a numeric of class `Knob`, not `Digital`, and the
signal helpers converted by Class Name - so `"7"` fell to Unflatten From XML and answered Error
1103. The numeric frame now takes `Digital`, `Knob` (knob, dial, gauge, meter) and `Slide` (slide,
tank, thermometer).

A TAB CONTROL's own value - its page - had no frame either: `"Page 2"` answered Error 1103 on an
inner and on a top-level tab control alike. Both signal helpers now look the text up among the
pages' `Page Label`s and otherwise read it as a number, as for a ring or an enum.

Measured with a copy of NI's `Programmatically Manipulate a Tab Control.vi` (LabVIEW 2026):
`Knob` on "First Page" signalled 7 and read 7, `Knob@Disabled` Enabled, `Knob@Visible` TRUE; with
`runForMs` the signal went through and `disabled` listed 15 controls (12 before: `Knob`, `Tank`
and `Waveform Chart` were missing).

Then on a test project (`C:\Temp\Tab208_Test`, 2026-12-11): a copy of the same example with, on
its second page, a latched Stop Button `Page Stop`, a disabled slide `Page Slide`, a cluster
`Page Cluster` holding a push button `Flag`, and a tab control `Inner Tab` whose first page holds a
grayed numeric `Deep Numeric` - all placed by a throwaway helper with `New VI Object`, a page as
owner (a `New VI Object` with `position/next to` unwired is broken). In one `steps` call 14 of 14
expectations held: `Knob`, `Tank` (a slide indicator), `Page Slide` (disabled), `Deep Numeric`
(nested), `Inner Tab` = "Page 2" and `Page Cluster` = `[true]` were signalled and read back;
`@Disabled` read `Disabled`, `Disabled and Grayed Out` and `Enabled` as set; `Tab Control` =
"Second Page" switched the page; `press` on `Page Stop` was a key press (`pressedByKey`) and
the latch read TRUE with its key focus. A press with the page NOT shown went through as well.
`runForMs` signalled six page controls, pressed the latch (`latchedPressed: 1`) and listed 20
controls under `disabled`, the page controls after the top-level ones. A name that is nowhere
answers the new texts (1055 on signal and `signalsJson`, "no control labelled" on `@`).
`TabPageControlsTests`.

## Latched booleans are pressed by key (2026-11-27)

A `press` - or a `signal` with TRUE - on a latched boolean first meets Error 1193, as every write
of a latch through VI Server does. The tool then presses it the way a person does, the route
`lvai_run_vi_and_read_values` `signalsJson` has used since 2026-11-21 (`docs/aixml-backends.md`):

1. the panel window is brought to the front, BEFORE anything gets the focus (activating a panel
   resets its key focus);
2. the composed helper `scripts/lvai_focus_control.xml` gives the control the key focus (`Key
   Focus` is writable while the VI runs; the helper finds a TOP-LEVEL control by its label);
3. a space bar is posted to the panel window (`PanelKeys.PressInFront`), if it is in front, and `signalGapMs` is
   waited.

The answer lists such controls under `pressedByKey`, with `panelInFront`. NOTHING of the VI is
changed, so there is nothing to revert at `stop` and no state to go stale.

Measured 2026-11-27 on LabVIEW 2026 (26.3.1, 32-bit), `Oven Main.vi` (an Event Structure with the
latched `Heat` and `Stop`, a 20.0 file in a pinned project):

| case | result |
|---|---|
| scenario of 17 steps, four presses of `Heat`, `Stop` at the end | 9 of 9 expectations; each press counted ONCE (`Heat Count` 1, 2, 3); the VI ended through its own `Stop`; 6.6 s |
| `Heat` pressed while it is disabled and greyed | `pressedByKey: [Heat]`, and `Heat Count` stayed 2 - the button does not react, as for a person |
| the scenario with the VI's PROJECT OPEN, then the project closed, then again | `pressedByKey` each time; afterwards a `signal` of FALSE to `Heat` still answers 1193, so it is still a latch |
| the file | the same SHA-256 before and after all of it |

**The VI's panel open in its project as well** (2026-12-17): the running copy is the main instance's,
`X.vi Front Panel`; the project's is a second VI, `X.vi Front Panel on P.lvproj/My Computer`. Until
that day both got the key, each fronted in turn, and fronting resets the key focus: every press was
lost while the answer said `pressedByKey`, `panelInFront: true` (the row above had the PROJECT open,
not the panel). THE TITLE DOES NOT TELL THEM APART WHILE THE VI RUNS: both windows then read `X.vi`
(measured; a first fix by title changed nothing). So the focus helper answers its VI's
`Front Panel Window:OS Window` and the key goes to that window alone.

What it gives up, against the switch it replaces:

- **Nobody may type meanwhile.** On 2026-12-22 a drive of the ATM failed 13 of 24 expectations while the user
  typed in another window: the text control held one blank instead of the value set before the press. The
  same VI, unchanged, went through afterwards (`docs/cold-build-atm-pc-oo-27.md`). Which key landed where was
  not recorded. After an odd failure around a press, ask and run again before changing the VI.
- **It needs the panel window, in front.** `start` opens the panel; a scenario takes the
  foreground for each press. A person typing during a scenario can take the key.
- **Not on a locked screen.** Windows' lock screen is then the window in front and stays there, so presses are lost.
  Until 2026-12-27 the answer of `lvai_running_vi` still said `ok: true`, with `panelInFront: false` beside it
  (`docs/cold-build-atm-pc-cold-6.md`). Now a press whose panel is not in front sends NO key and FAILS: `ok: false`,
  the control under `failed`, and the note names the program in front. `lvai_run_vi_and_read_values` `signalsJson`
  still presses and only reports `signals.panelInFront`. `SignalLatchedTests` failed four times out of four on 2026-12-25: three times
  1 of 3 presses was made, once 3 were posted and the VI counted fewer. The lock screen was recorded in front for the
  last three. A failed interactive test says nothing until the screen is unlocked.
- **The press is not confirmed.** The tool knows the key was posted, not that the VI handled it:
  the `aixml-backends.md` measurement lost one press in its first five runs and none in the next
  fifteen. Follow a press with an expectation of what it should cause.
- **One helper run more per latched press** (the refused write first, then the focus): a press
  took about 0.5-1.5 s here.
- **Only a control of the panel or of a tab control's page** (pages since 2026-12-11, measured on
  a latched Stop Button on a page, shown or not; see "Controls on a tab control's page").
  A latched button inside a cluster is still driven by signalling the whole cluster. Only TRUE can be pressed; FALSE to a latch stays Error 1193.

## What it was until 2026-11-27: `latchedAsSwitch` (2026-11-17), kept as the record

The parameter, the helper `scripts/lvai_latch_switch.xml` and the answer fields named below
(`latchedSwitched`, `releasedAsLatch`, `revertedLatches`) are GONE; the last section of this
document has why.

**Which booleans latch is in `lvai_describe_vi`'s `booleanActions`, since 2026-11-19** (pylabview
backend, read from the file): `latched` and `switch`, each a list of control names, a boolean
inside a cluster as `Cluster.Element`. Symptom: in two benchmark rounds a builder spent four
shell calls in the extracted front-panel heap to learn whether a cluster's buttons latch.
Measured on two exam templates: one lists `Enter` and six cluster buttons as latched and its
card switch as `switch`; the other `stop` as latched and six cluster switches. It is the heap's
objFlags bit 0x20000 - which of the three latch (or switch) variants is not decoded, and
`latchedAsSwitch` itself still switches TOP-LEVEL booleans only: a latched button inside a
cluster is driven by signalling the whole cluster.

Value and Value (Signaling) refuse a LATCHED boolean (Error 1193) - an exam's `Start`, `Enter` and
`stop` are latched as a rule. In all four builds of the first CLD round the builder grafted a
second, switch-action test copy of the main VI to drive them, re-bound its references, and still
could not drive the delivered VI's own buttons.

`latchedAsSwitch: true` on `start` (or on a `steps` call, for its `start` step) does it in memory:

1. While the server HOLDS the target (so a helper's Close Reference cannot unload it), the composed
   helper `scripts/lvai_latch_switch.xml` gives every top-level Boolean whose Mechanical Action is
   a latch (3 Latch When Pressed, 4 When Released, 5 Until Released) the matching switch action
   (0, 1, 2). The answer lists them as `latchedSwitched` (`latchErrorCode` is the helper's error).
   This text and the helper said 4, 5, 6 until 2026-11-27. Measured that day on LabVIEW 2026 with
   a composed `style="latched"` button (`Go`): with the threshold at 4 `latchedSwitched` came back
   empty and the press answered Error 1193; at 3 the button was switched, pressed and released, and
   the file's SHA-256 was the same before and after the run.
2. A `press` on a switched boolean writes TRUE with Value (Signaling) - the event fires - waits
   `signalGapMs`, then writes FALSE with SetControlValue, which fires nothing: a latch's reset as
   the diagram would have done it on read (`releasedAsLatch`). A POLLING loop faster than the gap
   may read the TRUE more than once; raise or lower `signalGapMs` to the loop's period.
3. `stop` runs `Revert VI` on the ended VI before its panel closes (`revertedLatches`,
   `revertErrorCode`): the VI is reloaded from disk, and the file never carried the change.

Stop such a VI through `lvai_running_vi stop` (or a `stop` step) - a VI that ended on its own is
still reverted by the next stop. Save nothing of it in between: a save would write the switch
actions into the file.

Value (Signaling) is not in ActiveX, so `press` and `signal` run a composed helper,
`scripts/lvai_signal_running.xml`. It is the signal section of `lvai_run_for_ms.xml` - the part
`lvai_run_vi_and_read_values signalsJson` uses - copied node for node, with Open VI Reference by path
in place of the run: over ActiveX the helper runs in the main instance, so the path reaches the VI
already running there.

## Measured 2026-11-13

LabVIEW 2026 Q3, pylabview backend, a branch build over raw stdio, a composed `Pump.vi` (a While
Loop every 50 ms: `out` = `gain` x 2, `loops` = the iteration, a switch `stop` ending the loop, a
latched `Go`):

| call | answer |
|---|---|
| `start`, `gain` 1.5 | running, panel open |
| `read` (no names) | all six: `out` 3, `loops` 19 |
| `set` `gain` 5, then `read` | `out` 10 |
| `press` `Go` (latched) | error 1193, named as a latch |
| `signal` `gain` 7, then `read` | `out` 14 |
| `stop` with `stopControl` `stop` | the VI ended through its own loop, no abort |
| `start` again, `stop` with `waitMs` 500 | aborted after 844 ms |

**A latched boolean cannot be pressed.** VI Server writes neither Value nor Value (Signaling) of a
boolean whose mechanical action is a latch (error 1193); the answer names it. One field harness pressed
switch-action booleans only, for the same reason.

**`signalled` lists only the writes that took.** `press` and `signal` run the helper once per
write and stop at the first refusal: `failed` names that write and `notSent` the ones after it.
Until 2026-11-13 one helper run took them all and `signalled` echoed the request - an e2e press on a
field project's latched `OK` answered 1193 with `signalled: ["OK = TRUE"]`.

**A stop that closes the panel lets the VI leave memory**, so a later `read` opens it from disk and
shows the values saved in the file, not the ones it ended with (measured: `out` 0 after the run above).

## `latchedAsSwitch` with the VI's PROJECT OPEN leaves LabVIEW serving switch actions (measured 2026-11-27)

Symptom: after a build's last edit, a scenario on the delivered `Oven Main.vi` answered
`latchedSwitched: []` and its presses of the latched `Heat` and `Stop` succeeded with no switch -
also with `latchedAsSwitch` false, where a latch answers Error 1193. `lvai_describe_vi`
`booleanActions` still listed both as latched, and the front-panel heap of the file was identical
to the backups (objFlags 131072 on both buttons).

Reproduced on a copy, LabVIEW 2026 (26.3.1, 32-bit), pylabview backend:

| step | result |
|---|---|
| `lvai_set_representation` with `projectPath` (it leaves the project OPEN), close the project, scenario with `latchedAsSwitch` | `latchedSwitched: [Heat, Stop]`, `revertedLatches: true` - as it should be |
| the same edit, then the scenario with `latchedAsSwitch` WHILE THE PROJECT IS OPEN, then `lvai_close_active_project` | the scenario itself answers as above; the NEXT scenario on that path answers `latchedSwitched: []` and presses the buttons as switches |
| a byte copy of that file in another folder | latched: `latchedSwitched: [Heat, Stop]` |
| the file itself after only its write time was changed (`touch`, same SHA-256) | latched again |

So the FILE never changed - Revert VI and the close wrote no switch action - but LabVIEW goes on
serving the switched state for that path and write time, with nothing listed in memory
(`lvai_vis_in_memory`: no VI, no project). Which of LabVIEW's caches holds it was not established,
and whether it survives a LabVIEW restart was not measured. What it costs: every later run in that
session drives switch-action buttons without saying so, and a later save of the VI through LabVIEW
may write them into the file (not measured). A path already in that state is brought back by
changing the file's write time.

Settled the same day by taking the switch out: a latched boolean is pressed by key (above), which
changes nothing in memory. `docs/aixml-backends.md` had already said so on 2026-11-21 - "Changing
it before the run would edit the user's VI in memory and leave it modified" - and the fork's
`latchedAsSwitch` was adopted against that note.

## Expected values on a run that ends (2026-12-21, issue #282)

`lvai_run_vi_and_read_values` takes `expectJson`: the values the run must produce, checked in the
same call by the same rules as a `read` step's `expect` here, plus arrays element by element and
clusters as objects. `ok` turns false and `firstFailure` names the path. `docs/wiring-check.md` §2.

## The close box: `closeBox`, never a `WM_CLOSE` of your own (measured 2026-12-25)

`action: closeBox`, or the step `{"closeBox":{}}`, sends the running VI's panel what a click on the X sends:
`WM_SYSCOMMAND` (0x112) with `SC_CLOSE` (0xF060), then waits `signalGapMs`. The window's handle comes from VI Server, so a
second panel of the same VI, open through its project, is not hit. Measured the same day: `panel-close-event` answered
`panelStayedOpen: true` and had ended by itself; `two-controls-one-frame`, which has no `Panel Close?` frame, answered
`false` and was no longer running. An idle VI is refused, since no event structure would see it. A modal dialog over the
panel is `modalDialog: true` and no further call is made into LabVIEW (not met in a run, so that branch is untested).

Until that day the tool had no such action and this section only said which message to post, and runs 40, 42 and 44 of the
ATM build still sent the wrong one first. `WM_CLOSE` (0x10) closes the panel whatever the VI's
`Discard?` says: the window was gone 14 to 27 ms after it in four VIs whose filter node discards the event, while the same
VI (`Discard?` TRUE, loop goes on) kept its window with `SC_CLOSE`. It showed up as an ATM that seemed to lose its goodbye
text (`docs/cold-build-atm-pc-oo-42.md`); the diagram was right.
