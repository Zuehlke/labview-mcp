# Checking a VI's wiring and its run results against what they should be

Two checks added on 2026-12-21 for issues #280, #281 and #282 (MatthiasHSE). Each proposal came
as a standalone Python script under `scripts/`. Both checks went into the server instead. An
agent that has to save a tool answer to a file and then run a script spends two extra turns
(`docs/workflow-economics.md`), and no agent definition would have named the scripts.

## 1. `lvai_check_wiring`: which output drives each input (#280, #281)

**The symptom.** A VI can load, run and pass its build contract with the wrong dataflow. Two DBL
sources exchanged on a Subtract keep the connector pane intact and only reverse the sign.
Validation, `execState` and `lvai_check_build_contract mode=verify` see nothing. The issue's
benchmark had three miswired callers that ran clean: exchanged operands, an array bypassing a
calibration step, and a repeated call whose state chain was wired around it.

**What it compares.** It takes the plan (the AIXML the VI was meant to carry) and a candidate: a
saved VI, read afresh by our reader with no LabVIEW, or another AIXML file. For every wired input
terminal of every element, it checks which output of which element drives it. Differences come
back in the plan's terms:

| code | meaning |
|---|---|
| `missing` | an element of the plan has no counterpart in the candidate |
| `unexpected` | an element of the candidate is not in the plan |
| `moved` | an element sits in another structure or frame |
| `driver` | an input is driven by another output, or one side leaves it unwired |
| `panel` | a paired Control or Indicator has another type, connector pane slot (`conIdx`), connection or typedef (`ctl`). A connection left out beside a slot counts as `required`, as the composer and the reader read it |

An inline expression on a `cond` (`529..not. x?`) names no net and is listed under `notChecked`.
A REPEATING terminal is one slot per entry, in order: Build Array's second `element` is
`element#2`. In the first version of the check (commit 7804bc0b) the later entry overwrote the
earlier one, so only the LAST element was compared: a wrong FIRST element matched its plan, and a
repair wrote into the first matching entry whatever slot was meant. Found while building the
acceptance project (section 4). A wrong LAST element was found before the fix too. The
reader keeps the order of such entries, measured on `Chain.vi`.

**What a save changes, measured.** Four skeletons were composed and read back by our reader on
2026-12-21: `error-case`, `find-by-key`, `record-update` and `accumulate-across-a-loop`. The
pairs are the test fixtures in `tests/LabVIEWMCP.Tests/Fixtures/aixml/wiring`. On the way, these
changed:

- uids and net names, and the order of every `inputs` list;
- a case structure's OUTPUT tunnel `_id`s. Out1 and Out2 came back exchanged, with every wire
  following, so the dataflow was unchanged;
- an error case's selector: `Error` was read back as `Error ..`;
- an adapting Call's `target`: `Append Waveforms.vi` with `instance="WDT Append Waveforms DBL.vi"`
  was exported as `target="WDT Append Waveforms DBL.vi"`.

So elements are never paired by uid or `_id`. Each element gets a base identity: kind plus name,
Call target (the instance for an adapting one), normalised case selector, or constant value.
Repeated elements are told apart by their wired neighbourhood. This is the colour refinement of
the proposal, run jointly over both documents. It refines only classes that are still ambiguous,
so one miswire does not spread through the whole graph. Whatever refinement leaves unpaired is
paired by the order with the fewest differences, and the answer names those differences.

**One departure from the proposal.** The proposal refused two repeated calls that nothing tells
apart (same target, same inputs, outputs read by nothing). Here they MATCH: their wiring is the
same whichever is which, so a difference would have no wire to name. A rewired repeated call is
still found (`A_rewired_repeated_call_is_found`).

**Scope.** The proposal handled flat Control/Indicator/Call diagrams only. This check covers
structures, frames, tunnels (linked by `_id` to the frame tunnel they continue), shift registers
and every primitive. It compares wiring and the identity of the panel terminals: type, pane
slot, connection and typedef (`panel`). The proposal checked these too, and its repair refused a
changed connector index. The first version here left them out (fixed 2026-12-21). Values and
behaviour are not compared: run the VI for those (section 2).

**When to use it.** After regenerating an EDITED VI, with the earlier export as the plan: only
the differences Phase 1 of the editor named may appear (`labview-vi-editor`, Phase 7). Also to
confirm a VI against an approved plan from someone else.

**Repair (#281).** With `candidateAixmlPath` and `repairedAixmlPath`, every differing INPUT wire
of the candidate is set as the plan has it. The fix is mapped onto the candidate's own uids and
nets, and the result is written to a NEW file. The plan and the candidate are never overwritten.
Any `missing`, `unexpected`, `moved` or `panel` difference refuses the repair: that is a structural change,
and the plan itself is the thing to compose then. The repaired text is checked again before
`matchedAfterRepair` is answered.

The repair EDITS THE CANDIDATE'S TEXT. It rewrites only the net of each repaired entry and keeps
the entry order, the other entries, every other attribute, line breaks inside an element, the
declaration and the trailer after `</VI>`. The first version re-serialised the document through
XDocument. Measured on the `error-case` skeleton on 2026-12-21, that joined multi-line attributes,
wrote `" />"` and added a blank line before `<VI>`, against #281's "formatting outside the
repaired input values" being kept. Now the same repair changes one line. A VI is never repaired in place: compose the plan again.

## 2. `expectJson` on `lvai_run_vi_and_read_values` (#282)

**The symptom.** A batch that answers `ok` says the runs COMPLETED. In the issue's benchmark,
three miswired callers ran clean and returned -4.75 for 4.75, a nested count of 4 for 7, and 12
for 14. Comparing by eye costs a turn and misses a sign.

**What it does.** The expected values ride along with the inputs: an object for one run, or an
array with one object (or null) per input set. The server compares them in the same call. Each
run answers `expectations`, the batch answers `setsPassed`/`setsFailed`/`setsNotRun`, `ok` turns
false on any failure, and `firstFailure` names the first one by its path
(`set 0: Gap expected 4.75, read -4.75`; `Stats.Counts[0]`).

| expected | matches when |
|---|---|
| a JSON number | the value is a number, equal within 1e-9 relative |
| `true` / `false` | the value is that boolean; `1` is not `true` |
| a string | as a `lvai_running_vi` expectation: equality (numbers as numbers, other text case-insensitive), or a `>=` `<=` `>` `<` `!=` `~` prefix |
| an array | the same length, element by element. Against a CLUSTER: its elements in their order, the form an input takes (`[["12345","John"]]`), with `null` for one not judged; such a list failed as not equal until 2026-12-26 |
| an object | a cluster: every element it names matches; elements it does not name are not judged |
| `null` | not judged |

A top-level name may be `Cluster.Element`. A wrong-length array, or a value that is not an object
or null, is refused before anything runs (`nothingRan`).

**Departures from the proposal.** The proposal compared numbers EXACTLY, which fails `0.1 + 0.2`
against `0.3`. Here a number matches within 1e-9 relative, the tolerance a running_vi expectation
already had. The proposal also required the reply to echo the inputs and carry no unknown
fields. Here the server checks the run it has just made, so neither check is needed.

## 3. Measured end to end (2026-12-21, LabVIEW 2026, this branch's build)

`error-case.xml` was composed twice, once as written and once with `t` and `f` of its `Select`
exchanged. The miswired VI is executable and its runs answer `ok` with no error.

| check | correct VI | miswired VI |
|---|---|---|
| `lvai_check_wiring`, plan = the skeleton, `viPath` | `matched: true`, 18 wired inputs, 27 elements paired | `matched: false`, two `driver` differences, `Select` terminals `t` and `f`, each naming the other's source |
| `lvai_run_vi_and_read_values`, `Value` 3 and -1, `expectJson` `[{"Result":6,"error out.status":false},{"error out.code":5000}]` | `ok: true`, 2 of 2 sets passed | `ok: false`, `firstFailure` `set 0: error out.status expected false, read true` |

Without `expectJson`, both batches answered `ok: true`.

## 4. The acceptance project (2026-12-21)

`C:\temp\WiringCheckTest` (outside the repository) holds three plans and four VIs miswired on
purpose: `Gap Swapped`, `Chain Rewired`, `Chain First Wrong` and `error-case Swapped`. It also has
the repository skeletons `error-case` and `accumulate-across-a-loop`, and repair candidates.
`run_tests.py` drives a LabVIEWMCP.exe over stdio and checks this repository's files too.

- On this branch's build, 43 of 43 cases passed: 10 repository checks, 13 for the check, 8 for the
  repair (one keeps the formatting of an authored file down to one changed line, one refuses a
  moved `conIdx`) and 12 for `expectJson`.
- **Negative control**: the 41 cases of that time against a build of commit 7804bc0b, before the
  repeated-terminal fix, gave 37 of 41. Exactly the four repeated-terminal cases failed.
  `Chain First Wrong.vi` matched its plan, and the repair of `Chain.rewired.xml` wrote into the
  first slot.
