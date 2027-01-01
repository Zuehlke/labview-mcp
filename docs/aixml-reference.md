# AIXML — LabVIEW's textual block-diagram format

Working reference for reading and **generating** LabVIEW code as AIXML. Every AIXML call of this
server runs on our pylabview composer and reader (`scripts/aixml-pylabview`); what needs a running
LabVIEW goes over ActiveX. NI's `lvai.LVAI` gRPC service and its converter were removed from the
server on 2026-12-21 (`docs/grpc-removal-plan.md`): where this document still names NI's converter,
`ValidateAIXML`/`ConvertAIXMLToVI` or "grpc", it records HISTORY - how a rule was found, or why the
format looks as it does - and the rule that follows it is the one in force. Everything here was
first derived empirically from a corpus of 13 exports of shipping LabVIEW example VIs (LabVIEW
2026), plus round-trip validation of each. NI publishes no schema — there is no XSD anywhere in
the addon — so treat this as observed behaviour, not documented contract, and re-derive it after
a LabVIEW upgrade.

Names of concrete projects, libraries and products are deliberately excluded; all examples
below use neutral placeholders.

## 1. What the format can and cannot express

| | |
|---|---|
| Topology (nodes, wires, nesting) | yes — this is the whole point |
| Terminal-level wiring | yes, by `uid.terminal` reference |
| Control/indicator types, defaults, connector pane | yes |
| Comments | yes, `FreeLabel` |
| **Positions, sizes, layout** | **no — no coordinate attribute exists at all** |
| Colours, fonts, decorations | no |
| Terminal display mode (*View As Icon*) | no — see the measurement below |

### Terminal display mode is not in the format — and it is not a comment-style guess

Generated VIs show front-panel terminals as **large icons**. That is a LabVIEW option
(*Tools → Options → Block Diagram → "Place front panel terminals as icons"*), on by default,
applied when the generator creates the terminals — not something AIXML carries.

Measured, both directions:

1. A generated VI's terminals were switched to the small representation **by hand** in LabVIEW.
   The diagram visibly changed — large framed icons became `DBL` / `abc` / `[DBL]` stubs.
2. Re-exporting that VI produced an AIXML file **attribute-identical** to the authored input.
   No new attribute, no `style` addition, nothing.

So the property is real in the VI and absent from the format. Two consequences: you cannot
request the small representation in AIXML, and **a manual fix is lost the moment the VI is
regenerated**. Turn the LabVIEW option off if you want it to stick.

This is the same shape as the empty-export trap in §11 — the export not changing does not mean
the VI did not change. Render the diagram (`--diagram`) when the question is what a VI *looks*
like.

### Practical consequence for comments

Since there are no coordinates, LabVIEW places `FreeLabel`s itself. It does **not** stack
them — it spreads them out — but it also does not avoid collisions: long labels end up
lying across wires and hiding constants. The only levers you have are **how many** and
**how long**.

Measured on one generated VI: six labels of 40–70 characters produced a diagram where a
string constant was fully covered and the stop terminal was obscured. Rewriting the same
VI with three labels of 12–20 characters, and moving the prose into the `VI description`
(where it becomes Context Help), halved the diagram area and left every object visible.

So: keep diagram comments to a few words, and put explanations in `description`.
Verify by exporting the rendered diagram — see `--diagram` in the README.

**A comment about a LOOP or a FRAME has a place that needs no coordinates: its subdiagram label**,
`label=` on the `<Structure>`, `<CaseFrame>` or `<Diagram>` - §7, "Subdiagram labels".

**An XML comment is not a place to put anything — it breaks validation.** `<!-- … -->` anywhere
inside the document makes `ValidateAIXML` answer

```
Error 42 occurred at LV AI Core.lvlibp:VI generator.vi
LabVIEW: (Hex 0x2A) Generic error.
```

and that is the whole message: no line, no column, no element, nothing pointing at a comment.
Measured 2026-08-13 by removing the comment and nothing else — the same file then validated at
`errorCode 0`. This is the harshest failure in the format so far, because the well-formedness
errors it *does* diagnose are precise to the column (`Line 5, Column 308, missing required
attribute 'outputs'`), so a bare generic error reads as a deep structural fault and sends you
rewriting the diagram. It cost one such detour in the run that found it.

The three places a note can legitimately go: a `FreeLabel` on the diagram, the `comment`
attribute, or the `description` of the `VI` or a terminal. Nowhere else. §11 carries the same
finding under the error message, since that is where somebody holding an `Error 42` will look.

The attribute vocabulary, measured over every shipping example rather than over the original
13 (`LabVIEWMCP --corpus`, then `attributes.tsv` from the report):

```
_id  _name  adapt  aggregate  async  comment  concat  cond  conIdx  connection  convertEol
count  description  dimensions  element  elements  fields  ignoreAttributes  includeHigh
includeLow  inputs  instance  inversions  items  label  link  maxin  maxout  mode
operation  outputs  readLines  selectin  selectout  selector  strict  style  target
text  type  uid  uid_parent  utf8  value  values
```

### `async` and `utf8` arrived with the v26.3 add-on update — the only format change measured

The two newest entries above were **not** in this list before 2026-08-22, and they are the whole
of what an add-on upgrade changed about the format. Measured that day, after NI's AI add-on was
reinstalled (the `26.3` tree's binaries redated to 2026-08-13, which moved the fingerprint
`LvaiVersion` keys the export cache to and dropped 2 382 cached exports):

| | |
|---|---|
| `async="true"` | on `<Node>`, on `VISA Write` / `VISA Read`. VISA's synchronous-vs-asynchronous I/O setting, previously not carried at all |
| `utf8="true"` | on `<VI>` and on `<Node>` (Invoke and Property nodes). Marks UTF-8 string content |

Why this is an addition rather than a wider net: the inventory above is generated by sweeping
**every** shipping example — 1 677 VIs — and `aixml_corpus_report.py` tallies attributes from every
successful *export*, not only from VIs that survive a round trip. So `GPIB with VISA functions.vi`
and `Multilingual Temperature Monitor.vi` were both in the pre-update sweep and neither attribute
was found. Re-exporting those same VIs after the update produces both. Nothing else moved: the
element vocabulary is unchanged, and five `vi.lib` VIs exported before and after the update came
back **byte-identical**.

The lesson for the next upgrade is that `LvaiVersion`'s cache drop is necessary but not
sufficient — it protects stale exports, it does not tell you the vocabulary grew. Re-run
`LabVIEWMCP --corpus` and diff `attributes.tsv` against this list, because two attributes appearing
in NI's own exports are two attributes a generated VI is silently not carrying.

**Eighteen of those were missing** from the list this document carried before the sweep, among
them `elements` (how `Array To Cluster` fixes its output size), `dimensions`, `operation`,
`aggregate`, `link`, `strict` and `text`. Several — `adapt`, `instance`, `concat`, `convertEol`,
`readLines`, `items`, `values` — are described elsewhere in this file yet were absent here, so the
list was never a reliable place to check whether an attribute exists. It is now generated rather
than remembered; regenerate it after a LabVIEW upgrade. Conversely `scope` appears in the old list
and in no export, so treat it as unconfirmed.

No `x`, `y`, `left`, `top`, `bounds`. A comment can be *added* but never *placed*, and a
diagram cannot be tidied through this format. Beware a false positive when grepping for
layout: `conIdx=` contains the characters `x=`.

## 2. Document skeleton

```xml
<VI _name="Example.vi" description="One line, then details.">
  <FreeLabel comment="Free-standing comment" uid="9001"/>
  <Control _name="a" conIdx="0" connection="required" type="double" uid="43" value="0"/>
  <Node _name="Add" inputs="x:43.value,y:57.value" uid="71"/>
  <Indicator _name="sum" conIdx="4" connection="recommended"
             inputs="value:71.x+y" type="double" uid="88" value="0"/>
</VI>
```

- Root element is `VI`. No XML declaration, no namespace.
- **Write `description` on `VI` always**, even when it is the only attribute besides `_name`: it
  becomes the VI's documentation. NI's converter (removed 2026-12-21) refused a document without
  it - `errorCode 1`, `Error -2628 … missing required attribute 'description'`. It may be any
  non-empty string. So
  the smallest legal document — and the way to generate an **empty** VI — is a single
  self-closing element with no children:
  ```xml
  <VI _name="Empty.vi" description="Empty VI."/>
  ```
  That was validated and generated a real, openable 4.9 kB VI. Note the asymmetry with export:
  a *read* that returns only a bare `<VI …/>` means the diagram could not be parsed (§11), but a
  bare `<VI …/>` as *input* legitimately means "no diagram".
- LabVIEW writes CRLF line endings and two-space indentation. Neither appears to be
  required, but matching them keeps diffs against fresh exports readable.
- **Document order carries no meaning and is not preserved.** On export LabVIEW groups by
  kind — `FreeLabel`s first (in reverse of the authored order), then controls, constants
  and indicators, then nodes. Since there are no coordinates either, position on the
  diagram is decided entirely by LabVIEW.
- **But NESTING does carry meaning, and it beats `uid_parent`.** Measured 2026-09-25 as a clean
  A/B: a seed constant written INSIDE a While Loop's `<Structure>` with `uid_parent="root"`
  landed inside the loop - ValidateAIXML answered `While Loop: Is a member of a cycle` - while the
  same constant written at top level converted clean. It cost the fourth ATM cold build an eBad
  main VI. Keep the two in agreement; `lvai_check_aixml` answers `uidParentContradictsNesting` and
  `scripts/aixml_lint.py` `parent-mismatch`, and both block before LabVIEW sees the file. (The
  other direction - top level, `uid_parent` naming a structure - reached the structure for a
  Node, Control, Indicator or Constant and NOT for a FreeLabel; `docs/diagram-comments.md`.)
- `connection` without a `conIdx` is dropped on export: a terminal only counts as
  connector-pane-assigned when it has an index.
- **`conIdx` IS a position, and the map is knowable — see "The connector pane" below.** An
  earlier revision of this line claimed there was "no fixed map to memorise" and told the reader
  to copy a set of numbers from some other VI. That was wrong, and it produced badly styled VIs:
  numbering depends on the *pattern*, but within a pattern each index is a fixed rectangle, and
  the geometry is readable through VI Server.
- `_name` on `VI` should match the target file name. LabVIEW overwrites it with the real
  file name on export, so a mismatch is at best ignored.
- **`value` is required on every `Control` and `Indicator`**, including an error cluster, where
  the literal is **`[false,0,]`** — the trailing empty string is written as nothing at all, not
  as `""`. Counted: 5 occurrences in the corpus and 2 in a freshly generated VI's re-export, and
  no instance of `[false,0,""]` anywhere. (An earlier revision of this line claimed the `""`
  form; it was written from memory rather than from an export, and `""` would give a `source`
  containing two literal quote characters — §6 takes a string element in a `value` literally.)
  Omitting `value` is an error of `lvai_check_aixml` (`indicatorWithoutValue`, repaired by
  `lvai_generate_vi`), which is cheap; the expensive part is the *case* of what you put in it.
  Write a boolean literal lowercase, `true`/`false`. The composer takes `TRUE` as true, a quoted
  array item verbatim without its quotes, and refuses BY NAME a literal that does not fit its
  type - wrong nesting, an unknown boolean, too many cluster items - rather than composing a
  default: `docs/aixml-backends.md`, "Compound literals", 2026-11-05. A string item keeps its
  spaces, as in a run's input: `[ Close? ,1]` is `" Close? "` - write `[a,b]`, not `[a, b]`, for
  strings. Until 2026-11-29 the composer trimmed them, a field report's `" Close? "` became
  `"Close?"`. A SCALAR string takes NO quotes: `value="&quot; - Amount&quot;"` is a text with the
  quotes in it, and `value=" - Amount"` keeps its spaces. `lvai_check_aixml` warns
  (`stringValueQuoted`, 2027-01-01: a test suite's labels carried the quotes, and three VIs were
  generated again). (History: NI's converter, removed 2026-12-21, generated `TRUE` without complaint and
  ran it as **false**, §11, and refused a missing `value` as `Error -2628`.)
- **`inputs` is required on an `Indicator` too**, even an unwired one, where it reads
  `inputs="value:"` — the empty-net form used for any unwired terminal (§8).

### The connector pane: which `conIdx` is where, and where things belong

A generated VI can be functionally perfect and still be wrong, because `conIdx` decides *where on
the connector pane* a terminal sits — and a reviewer sees that before anything else. This section
exists because several generated VIs put their inputs on the right-hand edge and their error
terminals at the top, which is exactly what
[NI's style guide](https://www.ni.com/docs/en-US/bundle/labview/page/building-the-connector-pane.html)
tells you not to do.

**The rules, from NI:** inputs on the **left**, outputs on the **right**, `error in` at the
**bottom left** and `error out` at the **bottom right**, and terminals arranged so that wires do
not have to cross to reach them.

**The pattern is a STATION SETTING. It is not yours to choose per VI, and it is not the generator's
choice either — LabVIEW gives every new VI the default pane from `LabVIEW.ini`:**

```
[LabVIEW]
DefaultConPane="4833"
```

That key, read from the `LabVIEW.ini` next to `LabVIEW.exe`, **overrides everything** — never assume
a pattern when that file can be read, and it is why everything generated on this station comes out
16-terminal. **If the key is absent, LabVIEW's factory default applies: 4815, the 12-terminal
`4x2x2x4`.** So the pattern of a *new* VI **is** knowable before you generate — just not from
anything inside AIXML or the VI Server API. `lvai_connector_pane` with no argument reads it for you.
The file is read-only to us: read it, quote it, never write a key to it.

**One exception, measured 2026-09-25: a `conIdx` the default pattern does not HAVE makes the
generator pick a larger pattern by itself.** `Find Account.vi` needed five outputs plus `error out`,
and 4833's right edge has four output slots plus the error corner, so its AIXML named conIdx up to
19 - and the VI came out on **4834** (20 terminals, 6x2x2x2x2x6) with no pylabview step, no
`panePattern` and no project close, first on a probe and then on the real VI. The numbers then mean
4834's slots, so ask `lvai_connector_pane pattern=4834` for them before authoring, and measure the
result with `viPath`. What the generator picks for other overshoots is not measured.

**Take the whole style-guide block that call prints — not four numbers.** This paragraph said "prints
the four `conIdx` values to write", and that phrasing is itself the cause of a bug that shipped three
times: the tool prints **six** entries — `first input`, **`more inputs`**, `error in`, `first output`,
**`more outputs`**, `error out` — and the two `more` rows are the ones a reader drops. (The call
with NO argument printed only the four until 2026-10-05, while this sentence said six; it adds an
`and for more terminals:` line now, after an acceptance build needed a second call for them.) A VI with two
data inputs then gets its first on `conIdx 0`, correctly, and its second on **`conIdx 1`, because 1
follows 0**. On 4833 the left edge is `0, 5, 7, 9`; `1` is the top of the second column, a middle
slot. `lvai_connector_pane` with `viPath` catches it and forces a regeneration, so the cost is about
30 s per occurrence rather than a defect — but **never derive the next index by adding one.** On 4815
the left edge counts *down*: `11, 10, 9`.

**Three revisions of this section were wrong before that was known, and the shape of the error is
worth keeping.** The first said a generated VI "essentially always gets 4815" and called that map "a
constant"; the second said the pattern was "chosen by the highest `conIdx` you use"; the third said
it could not be predicted at all and had to be measured every time. All three were attempts to find
a rule inside LabVIEW for something that was sitting in a text file:

| VI | highest `conIdx` | terminals assigned | pattern |
|---|---|---|---|
| three early probes | 3 / 7 / 11 | up to 12 | 4815 — the factory default, before the key was set |
| a fourth probe | 15 | 12 | 4833 |
| `DaqReadAndTDMS.vi`, 2026-08-13 | 11 | **5** | **4833** |
| the same VI, re-indexed | 15 | 5 | **4833** |

The index set never mattered. What it cost: `DaqReadAndTDMS.vi` was generated with the set the first
revision prescribed — first input `11`, `error in` `8`, first output `3`, `error out` `0` — and landed
on 4833, where those four indices mean *right edge*, *right edge*, *middle column* and *top-left
corner*. Two of its inputs sat on the output edge and `error out` sat top left. Validation was clean,
the VI ran, and the person who asked for it rejected it on sight.

**Read the setting for a new VI; measure the pane for an existing one.** The two questions are not
the same. A VI you are about to create gets the station default. A VI that already exists carries
whatever pane it was given — on another machine, under another setting, possibly rotated or flipped —
so there `viPath` is the only honest answer.

Measured through `{LV.VI}` → `read+Connector Pane\3AReference` → `{LV.ConnectorPane}` →
`read+Terminal Bounds[]`, one rectangle per index on a 32×32 pane:

| pattern 4815 — 12 terminals, `4x2x2x4` | `conIdx`, top → bottom |
|---|---|
| **left edge** | **11, 10, 9, 8** |
| second column | 7 (upper), 6 (lower) |
| third column | 5 (upper), 4 (lower) |
| **right edge** | **3, 2, 1, 0** |

| pattern 4833 — 16 terminals, `5x2x2x2x5` | `conIdx`, top → bottom |
|---|---|
| **left edge** | **0, 5, 7, 9, 11** |
| middle columns | 1, 2, 3 (upper row), 12, 13, 14 (lower row) |
| **right edge** | **4, 6, 8, 10, 15** |

So the same number means opposite things in the two patterns: `0` is bottom-**right** in 4815 and
top-**left** in 4833; `8` is bottom-left in 4815 and third down the **right** edge in 4833. 4815
numbers right-to-left and bottom-to-top, which is the rule the LabVIEW Wiki gives for the default
pane. 4833 does not follow it: it takes the four corners first — `0` top left, `4` top right, `11`
bottom left, `15` bottom right — and then zig-zags down the edges, left, right, left, right.

**There are two families, and they are interleaved across the id range** — which is the measurement
that kills the idea of deriving a third pattern from a rule. Of the 31 measured, 19 number
right-to-left/bottom-to-top like 4815 (its first input is the *highest* index), 10 take the corners
first like 4833 (first input `0`), and 2 have no edges at all. The families do not split by id or by
size: 4820–4824 are corner-first while 4825–4829 are not, and 4809 with six terminals is
corner-first while 4812 with eight is not. Neither the id nor the terminal count predicts which
scheme a pattern uses.

Per pattern, then, NI's style guide comes out as:

| | 4815 | 4833 |
|---|---|---|
| first input | `11` | `0` |
| second input | `10` | `5` |
| `error in` (bottom left) | `8` | `11` |
| first output | `3` | `4` |
| `error out` (bottom right) | `0` | `15` |

**So do not carry these numbers in your head, and do not read them out of this document either —
ask `lvai_connector_pane`.** That is what it exists for, and it is the reason the two tables above
are examples rather than instructions:

- with **no argument** it reads this station's `DefaultConPane` and prints the four `conIdx` values a
  newly generated VI needs. This is the call to make *before* authoring any `conIdx`.
- with `viPath` it measures that VI's pane, joins it with the VI's own export,
  and answers with the slot map, every breach of the style guide, and **the `conIdx` each terminal
  should have** — ready to paste. Read-only, about 1 s.
- with `pattern` it serves one pattern's measured map without touching LabVIEW.
- with neither it lists all 36 patterns and which of them have been measured.

The procedure for a new VI is therefore: **call the tool with no argument, write the `conIdx` values
it gives you, generate — then call it with `viPath` to confirm.** The confirmation is not ceremony:
the station setting tells you the pattern, not that you transcribed it correctly, and it says nothing
about a VI that already existed.

**Where the tool's table comes from, and why it has holes.** 32 of the 36 patterns have measured
geometry, harvested by sweeping 1 449 VIs of this installation with `scripts/lvpane_sweep.xml` and
building the table with `LabVIEWMCP --panes`. It cannot be completed by brute force, because
`{LV.ConnectorPane}` → `Pattern` is **read-only** — there is no setter anywhere in the 3 078-entry
VI Server catalogue — so a pattern is only observable on a VI that already uses one. 4816, 4818, 4819
and 4830 had no such VI in the sweep; the tool says so rather than guessing, and sweeping more VIs is
what closes the gap — 1 683 VIs across vi.lib, LVAddons, examples, user.lib, instr.lib, project,
resource and this machine's own code did not, so those four are simply unused here.

**Do not reach for `DefaultConPane` to close the gap.** Changing it would make new VIs use a chosen
pattern, so it looks like the missing measurement — and `LabVIEW.ini` is **read-only** for this
server and everything built on it, by the station owner's rule. Read the key, quote it, never write
it. A pattern nothing in 1 683 VIs uses does not need a map badly enough to touch a machine's
configuration.

**A pattern id does not pin the orientation, and that is measured too.** A pane can be rotated or
flipped (`Rot90`, `FlipHoriz`, `FlipVert` on `{LV.ConnectorPane}`), and then the same id numbers its
slots along other edges. Over 1 449 VIs, **8 of the 32 measured patterns turned up in two
orientations** — 4815 appears 1 022 times upright and 4 times on its side, in VIs such as
`XML Script - CompoundArithmetic.vi`. The table therefore stores the *majority* orientation and
carries the variant count, and the tool says "CAUTION: n distinct ORIENTATIONS" on those rows.

This is also why the harvest counts instead of keeping the first VI it sees, which is what it used to
do: harvesting the same six sweeps in a different file order flipped 4829 to its minority orientation
and quietly changed four published `conIdx` values. A measurement of the VI in hand — `viPath` —
never has this problem, because it reads that VI's own bounds, rotation and all.

Two smaller measurements worth keeping, both from that sweep. **A slot can span two columns** —
4817 and 4820 each have one — and it still belongs to the edge it touches, which is why the
classification tests `Left == 0` and `Right == width` rather than counting columns. And the
LabVIEW Wiki's shape strings are **not** column profiles: measured, 4817 is `2x3x2` where the wiki
writes `3x2x2`, and 4820 is `3x2x3x2` against `3x2x2x3`. Same sums, different order, so its
notation counts something else; 4833's row does not even sum to its own terminal count. The tool
reports the measured profile and keeps the wiki's string beside it as a name only.

One further caveat, and it is the same trap from the other side: **hand-written NI VIs use other
patterns still** (4800–4835 exist), so a set of indices copied from one of them means
something else in yours: `Close File+.vi` is pattern **4812** (8 terminals, left edge `4, 0`, right
edge `7, 3`), where its `error in` = 0 and `error out` = 3 are the same bottom-left/bottom-right
convention, not a different one. That is why NI's numbers look inconsistent across VIs and are not.

**`Terminal Bounds[]` is indexed by exactly the AIXML `conIdx`** — proven rather than assumed. A
probe VI with indicators on `conIdx` 0–5 and controls on 6–11 was read back through
`{LV.ConnectorPane}` → `read+Controls[]` and `{LV.Control}` → `read+Indicator`, one per index, and
returned `TTTTTTFFFFFF`. Reading an unassigned slot gives `Error 1055` (invalid reference), so a
reader has to tolerate holes.

To check a finished VI, print it: `Print.VI To HTML` (see `scripts/lvdoc_print.xml`) renders the
pane with each terminal labelled `name [conIdx]`. **Beware the one thing that render does not
show:** it always draws inputs on the left and outputs on the right regardless of where they
actually sit, so a badly placed terminal looks fine there — the wire routing into the icon is the
only visible tell. The bounds are the reliable check.

**LabVIEW's own Context Help window has the same blind spot**, which is worth knowing because it is
where a user looks first. On `DaqReadAndTDMS.vi` it drew `TDMS File Path [10]` and `error in [8]`
down the left with `error out [0]` on the right — the roles, not the slots, all five of which were
somewhere else entirely. What it *does* print is the pattern id, in parentheses after the VI path
(`C:\Temp\DaqReadAndTDMS.vi (4833)`), and that number is the fastest way to spot that a generated
pane is not the 12-terminal one you assumed.

## 3. The core model: uid and wiring

Every element carries a **`uid`** (unique within the document) and a **`uid_parent`**
naming its container — `root` for the top-level diagram, otherwise the `uid` of the
enclosing `Structure` or `CaseFrame`. **You may leave `uid_parent` out**: see "What the
server writes back" below.

Wires are not separate elements. Instead:

```
inputs  = "myTerminal:netName, myOtherTerminal:netName, ..."
outputs = "myTerminal:netName, ..."
```

**A `uid.terminal` string is the name of a *net* (a wire), not a pointer to an element.**
Each element lists, for every one of its terminals, which net that terminal hangs on —
input terminals in `inputs`, output terminals in `outputs`. Two terminals are wired
together precisely when they name the same net.

This is the single most important rule, and the obvious guess ("`inputs` points at the
source element") is wrong. Worked example — a shift register feeding two consumers:

```xml
<Left  inputs="value:"        outputs="value:154.x"                uid="100" uid_parent="104"/>
<Node _name="Increment"   inputs="x:154.x"        outputs="x+1:154.x+1"  uid="154" uid_parent="85"/>
<Node _name="Index Array" inputs="array:91.value,index:154.x" outputs="element:142.element" uid="142" uid_parent="85"/>
```

Net `154.x` has three terminals on it: the shift register's left output, `Increment.x`,
and `Index Array.index`. Note that `Increment` names net `154.x` in its **own** `inputs`
even though 154 is its own uid — the net simply happens to be named after that terminal.
**Fan-out is expressed by repeating the net string**, never by duplicating elements.

Consequences for authoring:

1. Net names are only labels. LabVIEW picks a representative endpoint when exporting, and
   it is not always the driver — so do not try to derive the name from the source. What
   must hold is **consistency**: every terminal on a net spells it identically.
2. **An empty right-hand side means unwired** — `outputs="floor(x/y):"` says the terminal
   exists but carries no wire. Omitting the terminal entirely is not the same thing - but an
   element that writes no `outputs` at all gets the ones others read (below).
3. Exactly one output terminal should drive a net; several inputs may read it.

Terminal names are the literal LabVIEW terminal labels, symbols included. Real examples
from the corpus: `x+y`, `x-y*floor(x/y)`, `size(s)`, `error out`, `dup Message Queue`.
Get one wrong and validation reports `Object terminal not found for input: ...`.

### What the server writes back: `uid_parent` and self-named `outputs` may be left out

Since 2026-12-20 every tool that reads authored AIXML (`lvai_check_aixml`, `lvai_generate_vi(s)`,
`lvai_generate_vi_with_events`, convert, validate) first writes back two things the document
already says elsewhere (`AixmlShorthand`):

- **`uid_parent`** from the nesting: an element directly under `<VI>` gets `root`, any other the
  `uid` of the element it is written in. The nesting decided already; the attribute only repeated it.
- **`outputs`** of an element that writes NONE, from what the others read: a net `find.Found` in
  anyone's `inputs` (or `selectin`, `cond`, `count`, `maxin`, `timeoutin`) is output `Found` of
  `uid="find"`. A Control or Constant nobody reads gets `outputs="value:"`.

```xml
<Control _name="User Input" type="string" uid="ui" value="" conIdx="10" connection="required"/>
<Call target="Account Store.lvclass\3AFind Account.vi" uid="find"
      inputs="Account Store in:sin.value,Account Number:ui.value,error in:ein.value"/>
<Indicator _name="Found" type="bool" uid="fo" inputs="value:find.Found" conIdx="2" connection="recommended"/>
```

is the same document as the one with every `uid_parent` and both `outputs` written out. Rules:

1. **What you write wins.** An element with an `outputs` attribute keeps exactly that list;
   nothing is added to it. Write `outputs` in full whenever a net is NOT named `uid.Terminal`.
2. **A repeating terminal is not guessed**: `u.element` read from an Unbundle, or from an Index
   Array with more than one `index`, with no `outputs` is `outputsNotDerivable` (an error in
   `lvai_check_aixml`) - which `element` was meant is not in the document. Write that element's
   `outputs`. An Index Array with ONE index and a `Dequeue Element` have one `element` and are
   derived.
3. **Tunnels** get theirs on the side the data leaves: an `In` tunnel inside a `CaseFrame`, an
   `Out` tunnel at its Case or Event Structure; a loop tunnel carries both on one element.
4. An output nobody reads is not created. On a Property Node that means an unread property is
   not on the node - write `outputs` if the node needs it for its own sake.
5. The nets the reader's trailer names count too: `<?lvmcp dynreg ... net=?>` reads one,
   `dynout` drives one; `<?lvmcp dynframe uid= in= out=?>` (a frame's own pair of dynamic event
   terminals, where a frame registers again) drives `in` and reads `out`.
6. Measured 2026-12-20: 52 AIXML files - written by agents in ATM run 12 and Sprinkler run 2, a
   reader export and the 17 skeletons - shortened this way and composed: the same VI, export for
   export, as the files as written; 25 % fewer characters (`docs/ideen-atm12-sprinkler2.md` §3.1).
7. **The examples in this document and the skeletons are written in the short form** (2026-12-20)
   - copy them that way. Left in full: what is quoted as an export (LabVIEW's or our reader's,
   which always writes both attributes), and the two examples that explain nets themselves (the
   shift register above, the Case Structure tunnel halves in §7). In ATM run 13 the agents left out every
   `uid_parent` but still wrote 88 % of their `outputs` self-named, copied from examples that
   showed them (`docs/cold-build-atm-pc-oo-13.md`).

uids you author are **symbolic** — treat them as local labels. In one generation they were
renumbered (10, 11, 12, 13 came back as 43, 57, 71, 88); in another, widely spaced values
(10, 20, 100, 110, …) survived unchanged. Do not depend on either behaviour; only internal
consistency matters. Widely spaced values leave room to insert elements later.

## 4. Elements

| Element | Purpose | Attributes |
|---|---|---|
| `VI` | root | `_name`, `description` |
| `Control` | front-panel input | `_name`, `type`, `value`, `conIdx`, `connection`, `style`, `description`, `items`, `values`, `outputs`; our extensions `visible`, `disabled`, `caption`, `captionVisible`, `tipStrip`, `format`, `look` (§9) and `ctl` |
| `Control` | front-panel input | `_name`, `type`, `value`, `conIdx`, `connection`, `style`, `description`, `items`, `values`, `outputs`; our extensions `unit`, `visible`, `disabled`, `caption`, `captionVisible`, `format`, `look` (§9) and `ctl` |
| `Indicator` | front-panel output | same, but `inputs` instead of `outputs` |
| `Constant` | diagram constant | `_name`, `type`, `value`, `outputs` |
| `FixedConst` | a built-in constant (`PI`, `TAB`, `EOL`), output `value` | `_name`, `outputs` |
| `Node` | primitive / palette function | `_name`, `inputs`, `outputs`, `fields`, `element`, `type` |
| `Call` | subVI call | `target`, `instance`, `adapt`, `inputs`, `outputs` |
| `Structure` | loop / case / event container | `_name`, `count`, `label`, `selectin`, `maxin`, `maxout` |
| `CaseFrame` | one frame of a case or event structure | `selector`, `selectout`, `label` |
| `Diagram` | one frame of a disable structure | `selector`, `label` |
| `Tunnel` | wire crossing a structure border | `_id`, `inputs`, `outputs`, `mode`, `cond` |
| `Condition` | loop stop/continue terminal | `inputs`, `value` |
| `ShiftReg` | shift register, wraps `Left` + `Right` | — |
| `Left` / `Right` | shift-register terminals | `inputs`, `outputs` |
| `FreeLabel` | comment | `comment` |

Enumerated values observed:

- `connection`: `required` · `recommended` · `optional` · `dynamic` — the fourth one is dynamic dispatch
  and appears only on a class terminal; see below
- `Node._id` is something else: a UID. The right border node of an In Place Element pair names its
  LEFT partner's `uid` with it, so whoever renumbers one renumbers the other (`lvai_check_aixml`'s
  repair of low uids left it behind until 2026-12-24, issue #291).
- `Tunnel._id`: `In1`…`InN`, `Out1`…`OutN` — numbering is per structure and matters only
  for pairing input to output side
- `Tunnel.mode`: `index` (auto-indexing on a loop border); absent means plain tunnel
- `Tunnel.cond`: `true` seen on an event-structure border tunnel
- `Control.style`: `latched` (mechanical action of a boolean, NI's spelling of Latch When Pressed);
  all six actions by name - see "Mechanical action and window behavior" in §9
- `Control.visible` / `Indicator.visible`: `false` hides it (absent or `true`: visible);
  `disabled`: `true` Disabled, `grayed` Disabled and Grayed Out (absent or `false`: enabled) -
  see "Visible and disabled" in §9
- `Control.caption` / `Indicator.caption`: a SHOWN caption with this text, the label hidden;
  with `captionVisible="false"` a hidden caption with its own text, the label as it is - text
  escaped like `description`, never empty; see "Caption" in §9
- `Control.tipStrip` / `Indicator.tipStrip`: the tip strip, the text shown when the mouse rests on
  the control - escaped like `description`; see "Tip strip" in §9
- `Control.format` / `Indicator.format`: a numeric's display format string (`%.2f`, `%x`,
  `%.2p`, `%.1f VA`) - text escaped like `description`, a `<` as `&lt;`; see
  "Display format" in §9
- `Condition.value`: `stop` for **Stop if True**; ABSENT for **Continue if True**. Measured
  2026-10-15: NI's exports carry 428 `value="stop"` and a handful with no `value`, and every
  value-less one checked (`SB_WriteINIVal.vi`, `picktime.vi`, `Add Abstract Message to Actor.vi`)
  is a Continue-if-True loop - in the heap the loop's `lTst` DCO with `objFlags 1` where Stop if
  True reads `65537` (bit `0x10000`). The pylabview reader wrote `stop` for every loop until that
  day, and the composer built every loop as Stop if True; both follow the attribute now.
- Case selector text (`CaseFrame.selector`): a string or enum item is QUOTED, and inside the
  quotes a `,` is `\2C` (NI's `"N-waveforms\2C N-filters"`), a control character `\XX` - the
  LabVIEW Icon Editor's Backspace case is `"\08"` - and a backslash doubled. A raw control
  character is not legal XML 1.0, so a reader that writes one loses the whole export.
- `Structure._name`: `While Loop` · `For Loop` · `Case Structure` · `Event Structure` ·
  `Flat Sequence Frame` (each frame is its own `Structure`, there is no parent element)

### Disable structures are `Node`s, not `Structure`s

An easy trap when walking the tree: the two disable structures do **not** use
`Structure`/`CaseFrame`. They appear as a `Node` whose children are `Diagram` elements.

```xml
<Node _name="Diagram Disable Structure" uid="19338">
  <Diagram selector=" Disabled " uid="19361"> ... </Diagram>
  <Diagram selector=" Enabled "  uid="19372"> ... </Diagram>
</Node>
<Node _name="Conditional Disable Structure" uid="1184">
  <Diagram label="functionality not available in exe"
           selector=" RUN_TIME_ENGINE==False " uid="2425"> ... </Diagram>
  <Diagram label="" selector=" Default " uid="12071"> ... </Diagram>
</Node>
```

`Diagram` carries `selector` (with the same leading/trailing spaces as a `CaseFrame`
selector), an optional `label`, `uid` and `uid_parent`. Code that only recognises
`CaseFrame` will silently skip everything inside a disable structure.

A condition compares symbols with `==` and `!=` and joins comparisons with `||` and `&&`, parentheses allowed:
` TARGET_TYPE==Windows||TARGET_TYPE==Mac `, ` RUN_TIME_ENGINE==True&amp;&amp;TARGET_TYPE!=RT ` (since 2026-12-28; until
then only one comparison was read and written). Anything else is refused by name.

Each symbol a condition tests gets its link records (V2CC, H2CC) with the value it has on the target
at save, as LabVIEW writes them. Without them LabVIEW never evaluates the condition again on another
target (issue #288, `docs/aixml-backends.md`).

## 5. Type grammar

Types are a compact expression language in the `type` attribute:

```
bool | string | double | int32 | uint32 | uint8 | variant
array{ELEM}
cluster{TYPE.FieldName,TYPE.FieldName,...}
uint8{Label A,Label B,Label C}                 enum: base type + labels
ref{Queue}{ELEM}                               refnum, kind + payload
ref{Notifier}{ELEM}
ref{UserEvent}{ELEM}
ref{LV.Boolean} | ref{LV.Control} | ref{LV.String}      control refnums
ref{LV.WaveformChart}{double}                  STRICTLY TYPED control refnum: class + data type
ref{LV.TreeControl}{array{string}}             (NI writes it for a reference made from a control)
ref{LV.VI}                                     VI refnum
ref{UDClassInst}                               reference to a user-defined class instance
ref{TCPNetConn} | ref{UDPNetConn}              TCP / UDP connection (pylabview; NI's spelling unmeasured)
ref{TLSNetworkConfig}                          TLS configuration (pylabview; every bare kind: parts/refnum-kinds.json)
ref{TDMSFile} | ref{ByteStream} | ref{Occurrence} TDMS file, file refnum, occurrence (pylabview)
ref{DataSocket} | ref{PythonSession} | ref{MATLABSession}  (pylabview)
ref{IrdaNetConn} | ref{BlueTooth}  (pylabview)
fixed{+/-,16,8} | fixed{+,10,4}   FIXED POINT: sign (+/- or +), word length, integer word length - LabVIEW's <+/-, 16, 8>;  the integer word length may be negative (fixed{+/-,16,-2}, since 2026-12-31); value in decimal; NI's export writes `fixed` bare and drops the lengths, which no backend composes (pylabview)
fixed{+/-,16,8,ov}   the same WITH overflow status (pylabview)
double{m} | double{m^-3 kg} | double{Cdeg}   a number with a PHYSICAL UNIT: SI base units (rad, sr, s, m, kg, A, mol, cd; Cdeg = the temperature base), exponent after ^, space between; value in base units (pylabview)
tag{14}                                        IO name control (a DAQmx physical channel)
map{string.Name,variant.Value}                 MAP: key type, value type
set{string}                                    SET: element type
{LV.VI} | {LV.Control} | {LV.String}           VI/control class references
```

**Maps compose since 2026-11-19 (issue #140)**: a map control,
indicator or EMPTY constant (`value=""`), a map inside a cluster, map wires, `Insert Into Map` /
`Look In Map`, and a subVI whose pane carries a map. A map literal WITH entries is refused - fill
it on the diagram. Sets compose the same way since the same day: a set control, indicator or EMPTY
constant, a set in a cluster, set wires, `Insert Into Set` / `Element of Set?`, a subVI whose pane
carries a set (before, every one of them was refused). VCTP holds both raw (0x74, 0x73); the
composer writes the descriptor itself - docs/aixml-backends.md, "Maps and sets". Measured:
t215-t222. **The collection input must be wired** (`map in`, `map`, `set in`, `set`, `collection`):
it alone gives the node its type, and LabVIEW 2020 crashed opening a VI without it, so the composer
refuses it by name (issue #289). A typedef that IS a map or a set, or a cluster holding one, takes
`ctl=` and is bound in the file (issue #293).

`ref{UDClassInst}` carries no payload in the type string — the class identity is not encoded,
so two unrelated class references are indistinguishable by type alone. Frameworks that thread
an object through a VI hierarchy (DQMH's module admin, for instance) show up as this.

Composition nests freely. The standard error cluster is:

```
cluster{bool.status,int32.code,string.source}
```

**A multi-dimensional array is `array.N{ELEM}`, not a nested `array{array{ELEM}}`.** The
dimension count is an infix on `array`, and the value literal nests with brackets:

```xml
<Indicator _name="Case 2 - Replace One Element in 2D Array"
           type="array.2{double.Numeric}" value="[[0,1,2,3],[4,5,6,7]]" .../>
```

Attested throughout NI's own exports — `array.2{double.Numeric}`, `array.2{int32.Numeric}`,
`array.2{string}` — while `array{array{` appears **nowhere** in 57 corpus files. Write the nested
form and it is refused in both `Constant` and `Indicator` position with

```
Error 53 ... Unrecognized or unsupported attribute set in Constant with UID 62
```

— a message that names the element but not the attribute, so it reads like a typo in `value`
rather than a wrong type spelling.

**An earlier revision of this section, written the same day, drew the wrong conclusion from that
error.** It reported the rejection correctly and then declared that a 2D array "cannot be
declared at all", advising two parallel 1D arrays as the workaround. That advice was unnecessary:
only the *nested spelling* is refused. `scripts\lvai_run_and_read.xml` (deleted 2026-12-21; the
run goes over ActiveX now, with no helper) took its input names and values as two 1D
lists — built under the wrong belief, harmless, and left alone because it worked.

A trailing `.Name` after a closing brace names the *instance*, not the type — a cluster
field holding a queue reference reads
`ref{Queue}{cluster{string.Message,variant.Payload}.Inner Name}.Field Name`.

### There is no typedef in this grammar, and that is a silent loss on every round trip

**Measured 2026-08-28.** Nothing above can say that a control is an instance of a `.ctl`. NI's
unsupported list says as much for *authoring* — "custom controls or typedefs (`.ctl`)" — but the
consequence on the way **out** is the expensive one: an export renders a typedef as the type it
wraps and drops the identity entirely.

`vi.lib\Utility\AggHandler\Bounds.vi` carries two typedefs on its connector pane. Its export
carries neither:

| what the VI really has | what the AIXML says |
|---|---|
| `Bounds` — `XNodeBounds.ctl`, owned by `NI_XNodeSupport.lvlib` | `cluster{int32.Width,int32.Height}` |
| that cluster's `Width` and `Height` — each an `XNodeInt.ctl` | `int32.Width`, `int32.Height` |
| `State In` — the `SavedState` typedef of `Cls_AggHandler.xnode` | the whole nested cluster, written out |

Not one `.ctl` name and not one library name survives, at any depth. So **regenerating a VI from
its own export replaces every typedef with a de-linked copy of its type** — and since editing an
existing VI through this route *is* a full regeneration, that is true of every AIXML edit, not of
some exotic corner.

**Nothing reports it.** The structure is identical, so the VI compiles, the connector pane is
unchanged, and every caller's wires still bind. The damage surfaces much later, when someone edits
the `.ctl` and the change does not reach a VI that used to follow it.

**`pylv_route` does not catch it either — measured on the same VI:**

```
route: aixml
routeReason: AIXML round-tripped its own export of this VI cleanly and the diagram
             contains no silently-unsupported node family.
silentlyUnsupported: []      validateErrorCode: 0
```

Both of its checks are blind to this by construction. Check A validates the export — and the export
is valid, *precisely because* the typedef is already gone from it. Check B scans for unsupported
**node families**, and a typedef is a property of a type, not a node. So the router gives its
cleanest possible answer to one of the cases it exists to prevent. **Until that is fixed, ask
separately whether the VI uses a typedef before accepting `route: aixml` for an edit.**

`pylv_extract` answers that without LabVIEW. A bound typedef is recorded in two places at once:

- in `VCTP`, a `<TypeDesc Type="TypeDef" Flag1="0x…">` whose `<Label>` children name the owning
  library and the `.ctl` — `<Label Text="NI_XNodeSupport.lvlib"/>`, `<Label Text="XNodeInt.ctl"/>`.
  A loose typedef with no owning library carries the second label only.
- in the front-panel heap, an object whose **class is `typeDef`** — `<ddo class="typeDef" …>` — with
  its own `partsList`, `bounds`, a `<stamp>` matching that `Flag1`, and the real control nested
  inside it.

**Can pylabview put a binding back? Only where one already exists.** The `VCTP` half is a text edit:
wrap the `TypeDesc` in place, the way §1 of `docs/lvclass-creation.md` wraps the private data
cluster, so the wrapper takes over the `FlatTypeID` and no type id moves. The heap half is not,
because the object has to *be* of class `typeDef` — and synthesising one is composing a heap object
of a class pylabview never writes from scratch, the same wall that document records for
`udClassDDO`.

| the control is | re-pointing it at a different `.ctl` |
|---|---|
| already a `typeDef` object naming the wrong file | NOT a plain `<Label>` substitution: measured 2026-08-28, the typedef file name sits 12 times in `VCTP` **and 3 times in `VITS`**, a block pylabview cannot parse and copies through unchanged. Untested, and no longer cheap. |
| a plain control with no binding at all | composition — out of reach |

So a stripped binding is repaired in the IDE, or by not stripping it in the first place.

## 6. Escaping

Two layers stack, and both are needed:

1. **XML entities** — `&quot;` `&amp;` `&lt;` `&gt;` as usual. A primitive whose name
   contains `&` appears as e.g. `Quotient &amp; Remainder`.
2. **AIXML backslash-hex escapes** — `\` plus two hex digits, because `:` and `,` are
   structural separators inside `inputs`/`outputs`:

| Escape | Character | Where it shows up |
|---|---|---|
| `\3A` | `:` | qualified subVI names, property paths, event selectors, terminal names |
| `\2C` | `,` | any comment or description containing a comma |
| `\5C` | `\` | **mandatory in any `value`** — see below |
| `\0A` | LF | multi-line `description` |
| `\0D` | CR | multi-line `description` |

**A BACKSLASH IN A `value` IS NOT OPTIONAL AND NOT COSMETIC — a raw one is refused outright.**
Measured 2026-09-07 on two one-constant probes:

| `value=` | verdict |
|---|---|
| `"Bicycle\5CTest Bicycle.vi"` | `errorCode 0`, 72 ms |
| `"Bicycle\Test Bicycle.vi"` | **`Error 42`** — *"The following string or path control, indicator, or constant values in the input are not escaped correctly"*, naming the string |

The message is the useful part: it names the offending value and nothing else, so it is unambiguous
once seen — and it is a **whole-file** refusal, so one unescaped separator loses every VI in that
AIXML. This shipped as a defect in `lvai_generate_caraya_test_runner`, which wrote a test VI's
relative path raw; a flat output folder never reveals it, because the relative path is then a bare
file name with no separator in it.

Note the validator's own wording says "escaped with another backslash". Both spellings may work;
`\5C` is the one measured here and the one the rest of this document uses, so prefer it.

**The colon is different: a raw `:` in a `value` has never been measured failing.** `\3A` there is
accepted and decodes back to `:`, so escaping it is harmless, but it is not required the way the
backslash is. An absolute Windows path is conventionally written `C\3A\5Ctemp\5Cout.txt`.

Both `:` and `,` are separators inside `inputs`/`outputs`, which is why an EXPORT escapes them
everywhere — including in free text. **When you AUTHOR free text - `description`, a `FreeLabel`'s
`comment`, a structure's `label` - write the comma and the colon RAW.** Measured 2026-11-18 on
both backends with one probe carrying `Name,Quantity` in all three: generated, executable, and
read back with the same text (spelt `\2C` / `\3A` by the export). The old advice here - "emit
`\2C` yourself so authored and exported files match" - cost a VI agent three failed `sed` edits
on the Bausteine build for no gain: a shell treats `\2` as a back-reference. Match an export only
when you diff against one.

**What is accepted is wider than what is emitted.** `\3B` for a semicolon was accepted on
input and came back as a plain `;`. So the decoder handles the general `\XX` form, while the
encoder escapes only the characters it must. Do not infer the escape set from an export
alone — but for round-trip stability, emit only what an export emits.

### `value` is the exception: there, a comma is usually structure

The rule above is about commas that are **content**. Inside a `value` attribute a comma is
normally **structure** — the separator inside an array or cluster literal — and structure is
never escaped. Counted across the 57-file corpus:

| attribute | raw `,` | `\2C` |
|---|---|---|
| `description=` | **0** | 17 |
| `value=` | **51** | 1 |

Every one of the 51 is a literal separator — `value="[false,0,]"`,
`value="[[0,1,2,3],[4,5,6,7]]"`. The single escaped case is the tell: it sits inside a `picture`
constant's binary payload, where the byte `0x2C` is *data*. So the rule is one rule after all:

> **Escape a comma that is content. Leave a comma that is structure.**

For a plain string constant both spellings happen to work — a scalar has no structure to
confuse, and `value=","` and `value="\2C"` were each measured producing a working comma
delimiter. Prefer `\2C` there anyway: it is what an export emits for content, and it stays
correct if the constant later becomes part of something with structure. Getting this wrong on a
delimiter is **silent** — the file parses into one column of zeros with no error.

So a library-qualified call target is written `MyLib.lvlib\3AHelper.vi`, and a nested
property is `Front Panel Window\3ACloseable`.

Inside a string element of an array or cluster, `[`, `{` and `}` are text: the pylabview composer splits a literal by its TYPE, so only a list the type has opens with a bracket (until 2026-12-24 `[{,}]` composed as one string `{,}`, and an element starting with `[` was refused). Write `]` as `\5D` there.

### Write AIXML with a file tool, never through a shell

A backslash escape is exactly what every shell and most string literals also want to consume.
Passing AIXML through a heredoc into a script ate both escapes of a Windows path:
`value="C\3A\5Ctemp\5Cout.txt"` arrived as `value="CACtempCout.txt"` — the backslash and the
first hex digit gone, the second digit left behind as a letter.

The failure then arrives disguised. `ValidateAIXML` answered

```
Error -2628 ... Load XML String.vi ... An error occurred while parsing the document.
```

which reads like malformed XML and is really a quoting bug two layers up. **Author AIXML by
writing the file directly.** If a script must generate it, build the escapes with an explicit
character map and re-read the file to confirm the escapes survived — never assume the string
that left your source is the string that reached disk.

**Python's octal escapes are a live instance of that, and the damage is invisible in a diff.**
Building an AIXML string in Python, `'\3A'` is not backslash-three-A: it is `chr(3)` followed by
`A`. Measured 2026-08-29 — a description written that way put literal `ETX` and `STX` bytes into
the file, which rendered as `TRAP^CA` under `cat -v` and as an ordinary-looking `TRAPA` everywhere
else. Use raw strings, or write the file with an editor tool rather than through a language whose
escapes overlap AIXML's.

**AIXML rejects XML comments.** `<!-- … -->` between elements gives `Error 42, Generic error`, with
nothing naming the comment. Notes belong in the `description` attribute.

## 7. Structures

### Subdiagram labels - `label=`, a comment that lands exactly where it belongs

A structure's **subdiagram label** (right-click > Visible Items > Subdiagram Label) is the
`label` attribute of the element that HOLDS the subdiagram - measured 2026-10-12 against NI's
exporter, NI's converter and LabVIEW's own Visible Items, and present 805 times in the cached NI
exports:

| subdiagram | element that carries `label=` |
|---|---|
| a loop (While, For, Timed) or an In Place Element Structure | its `<Structure>` |
| a one-frame Flat Sequence | its `<Structure _name="Flat Sequence Frame">` |
| each frame of a Flat Sequence, Diagram Disable or Conditional Disable | its `<Diagram>` |
| each frame of a Case or Event Structure | its `<CaseFrame>` |

```xml
<Structure _name="While Loop" count="" label="Poll the instrument until Stop" uid="85" uid_parent="root">
<CaseFrame label="No error\2C so log the reading" selector="False" selectout="" uid="90" uid_parent="88">
```

It is escaped like `description` (`\2C`, `\3A`, `\0A` for a line break); `label=""` is a visible
EMPTY label, and no attribute means no label. On a `<Structure>` of a Case or Event Structure it
means nothing - the composer refuses it there and names the `<CaseFrame>` instead.

**This is the comment that needs no placement.** A `<FreeLabel>` lands wherever LabVIEW puts it
(§1, "Practical consequence for comments"); a subdiagram label is drawn across the top of ITS
loop or frame, every time, on both backends. So a comment ABOUT a loop or a case frame - what one
iteration does, why this frame exists - belongs here, and a `FreeLabel` keeps the statements
about the diagram as a whole.

LabVIEW draws the label as wide as the structure's content and wraps the text inside it without
growing the box, so the composer widens the structure to the longest line (up to 600 px) and
makes the box as tall as the wrapped text. (History: NI's converter, removed 2026-12-21, kept the
structure at its own size and CLIPPED a longer label - `forLoop frame 0 note` came out as
`forLoop frame 0`.)

LabVIEW draws a While Loop's label grey with white bold text and every other one pale yellow;
on a frame under a selector (Case, Disable, Event) the text sits below the selector.

### While Loop

```xml
<Structure _name="While Loop" count="" uid="85">
  <Tunnel _id="In1" inputs="value:52.value" uid="91"/>
  <Condition inputs="value:136.value" uid="131" value="stop"/>
  <ShiftReg uid="104">
    <Left  inputs="value:"                outputs="value:154.x" uid="100"/>
    <Right inputs="value:162.x-y*floor(x/y)"   uid="106"/>
  </ShiftReg>
  <Tunnel _id="Out1" inputs="value:142.element" uid="95"/>
</Structure>
```

**`count` on a While Loop is the ITERATION terminal `i`, not a count input** — and the example
above showing `count=""` is only correct for a loop that never reads `i`. To use the iteration
number, name the wire on the loop itself and consume it from there:

```xml
<Structure _name="While Loop" count="100.value" uid="100" uid_parent="root">
  <Node _name="Greater Or Equal?" inputs="x:100.value,y:200.value"
        outputs="x &gt;= y?:210.x &gt;= y?" uid="210" uid_parent="100"/>
```

The same holds for a `Timed Loop`, where NI's own export reads `count="216.value"` with a
`Current Iteration` indicator consuming `value:216.value`.

**The failure mode is what makes this worth writing down: the error names the wrong element.**
With `count=""` and a node consuming `100.value`, validation reports

```
Greater Or Equal?: Contains unwired or bad terminal
```

— an accusation against the *consumer*, whose `inputs` are in fact written correctly. Nothing
points at the loop, and re-checking the consumer's terminal names finds nothing wrong because
nothing is. Measured 2026-08-22: adding `count="100.value"` and changing nothing else took the
same document from `errorCode 1` to `errorCode 0`, and the generated VI then ran and returned
`["hello world", "", "hello world", ""]`.

- `Condition value="stop"` is the loop-condition terminal (stop-if-true).
- **`Left` carries `outputs`, `Right` carries `inputs`** — the left terminal *feeds* the
  diagram with the previous iteration's value, the right terminal *consumes* the next one.
  This looks inverted and is the most common authoring mistake.
- A `Tunnel` appears once with both `inputs` (outside) and `outputs` (inside).

### For Loop

Same shape, with `maxin` / `maxout` alongside `count`.

**In short, each rule measured below:** `maxin` = `N`; `count` = `<loop uid>.value`, the loop's
`i` - or `count=""` when nothing reads `i`. `<Tunnel _id="Out1" inputs="value:<net inside>" mode="index" outputs="value:<net outside>" uid="<uid>" uid_parent="<loop uid>"/>`
builds an array; WITHOUT `mode` the tunnel carries the LAST value (the IDE does the opposite), and
the type's default when the loop runs zero times. A shift register's `Right` output net is read
outside the loop directly - no `Out` tunnel; its spelling is under "Shift registers" below.

**`maxin` wires `N`. `count` does not — it names the loop's own `i` output net.** This section said
for two revisions that *nothing* wires `N` and that auto-indexing was the only way; that was wrong,
and it pushed at least two generations into building a literal array or a While-Loop counter to get
a fixed iteration count. The measurements below are all still true — they simply tested the wrong
attribute. `maxin` was in the attribute vocabulary in §2 the whole time, listed and never tried.

NI's own export of `Flush Written TDMS Data.vi` settles it:

```xml
<Structure _name="For Loop" count="427.value" maxin="1426.value" maxout="" uid="427" uid_parent="root">
<Constant outputs="value:1426.value" type="int32" uid="1426" uid_parent="root" value="100"/>
```

`maxin` takes the net of an int32 constant — that is the `N` terminal — while `count` holds
`427.value`, the structure's *own* uid, which is the `i` terminal's net. Confirmed in the other
direction by generating `maxin="210.value"` from an int32 constant `5`: it validated, generated, and
the round-trip export preserved it, with no indexing tunnel anywhere on the loop.

A PARALLEL loop (`<?lvmcp parallel uid="<loop uid>" workers="8"?>` after `</VI>`) takes `workersin="<net>"`, the P
terminal: how many instances run. `workersout="<loop uid>.P"` is the number that does, read inside the loop.

**Re-measured 2026-10-05 for issue #74, which read the export above as "`count` carries `N`".**
`count="<net of an int32 control>"` with `maxin=""` answered the second row of the table below word
for word; `count="<the loop's own uid>.value"` with `maxin="<the control's net>"` and an indexing
`Out` tunnel validated, converted `execState 1`, and ran `n = 3` to `[0, 1, 2]`. The document had
the rule all along - the reader never saw it, because `node='For Loop'` returned this code block
without the sentence before or after it, and the table without its `same, …` row. A lookup brings
that context with it since the same day.

What `count` is not, measured before `maxin` was tried:

| what was written | answer |
|---|---|
| `count="5"`, nothing indexed | `For Loop: N is not wired, and there are no indexing inputs.` |
| `count="137.value"`, a net from an int32 constant | same, plus two misleading follow-ons: `Wire: Wire connected to an undirected tunnel` twice, and `You have connected two terminals of different types … source 1D array of long, sink long` |
| `<Tunnel _id="N" …>`, reaching for the terminal itself | **schema violation**: `value 'N' does not match regular expression facet '(In\|Out)[1-9][0-9]*'` |
| `count=""` plus one `mode="index"` input tunnel | `errorCode 0` |

The two extra errors in the second row are worth recognising: they name wires and types, they appear
*because* `count` holds a net feeding the wrong terminal, and they vanish when it does not. Anyone
chasing them is looking in the wrong place.

**For a fixed iteration count with no array to index, use `maxin`.** The two workarounds this
document used to prescribe — indexing over a literal `<Constant type="array{int32}"
value="[0,0,0,0,0]"/>`, or a `While Loop` with an int32 shift register, `Increment` and `Greater?`
against `n-1` — both work and both still validate, but neither is necessary and each costs three to
five extra elements on the diagram.

**Auto-indexing is `mode="index"` on the tunnel** — the attribute the rest of this section was
missing. A tunnel *without* `mode` passes its whole value through unchanged; with it, the loop
indexes one element per iteration and supplies `N`.

**That holds for an `Out` tunnel as well, and it is the OPPOSITE of what the IDE does.** Wire a
value out of a For Loop by hand and LabVIEW makes the tunnel indexing; write
`<Tunnel _id="Out1" …>` with no `mode` and the converter makes it carry the LAST value. Measured
2026-10-05 as an A/B on one document: without `mode`, an `array{int32}` indicator fed from `i`
was refused with `source long … sink 1D array of long`; with `mode="index"` and nothing else
changed it validated. So write `mode="index"` on every `Out` tunnel that is meant to build an
array - an export always carries it, which is why copying one never shows the difference.

**On a loop that runs ZERO times, such a last-value tunnel gives the type's DEFAULT.** Measured
2026-10-05 on an acceptance VI whose `last i` is taken out of `i` without `mode`:
`n = 4` read `3`, `n = 1` read `0` - and `n = 0` read `0` as well, so from outside an empty loop
and a single iteration are indistinguishable. Where that matters, read the indexed array's size
or `N` beside it; the export of the saved VI carried no `mode` on that tunnel either.

**It works on an `Out` tunnel too, which this section only ever showed on `In` tunnels** — that is
how a loop *builds* an array, one element per iteration, without `Build Array` and a shift register.
`<Tunnel _id="Out1" inputs="value:530.waveform out" mode="index" outputs="value:540.value" uid="540" uid_parent="<loop uid>"/>`
validated, generated and round-tripped, and NI's own example exports carry the same shape. The pair
of them is the whole accumulate-per-channel idiom: index two `In` tunnels, index the `Out` tunnel
back out.

**There is a THIRD tunnel mode this section did not name: `mode="concat"`.** It appends each
iteration's value to the one before instead of collecting them into a new dimension — the difference
between an `Out` tunnel that turns N strings into an array of N strings (`index`) and one that turns
them into a single joined string (`concat`). For arrays it joins rather than nesting.

Measured 2026-09-03 against the export cache rather than authored: **11 occurrences across 8 of NI's
own exports**, against 706 for `mode="index"` — so it is rare but genuine, and those two are the only
tunnel `mode` values in 1 326 cached exports. Verbatim:

```xml
<Tunnel _id="Out1" inputs="value:170.appended array" mode="concat" outputs="value:2937.value"
        uid="2937" uid_parent="235"/>
```

The VIs to read for it are `Loop Tunnel Modes.vi` — NI's own demonstration of exactly this question —
plus `TDMS Advanced Prefetched Asynchronous Read.vi` and `Sum of 3 Gaussians with offset fit.vi`.

This document already carried `concat` in its generated attribute list and described it **only** as
`Build Array`'s concatenating-mode flag (`concat="true"`), so grepping for the word found the wrong
construct and the tunnel mode read as absent. The gap surfaced when a user brought an outside summary
of the format and it named a mode we did not: the summary was worth checking rather than dismissing,
and checking it took one grep of the cache.

Measured from OpenG's
`Filter 1D Array (String)__ogtk.vi`, which is also a compact model of the accumulate-in-a-loop
idiom:

```xml
<Structure _name="For Loop" count="" maxin="" maxout="" uid="124">
  <Tunnel _id="In1" inputs="value:341.Output Array" mode="index" uid="131"/>
  <Tunnel _id="In2" inputs="value:4.value" uid="205"/>
  <Node _name="Build Array" concat="true" inputs="array:195.array,array:256.Indices" uid="195"/>
  <ShiftReg uid="144">
    <Left  inputs="value:160.value"          outputs="value:195.array" uid="148"/>
    <Right inputs="value:195.appended array" uid="146"/>
  </ShiftReg>
</Structure>
```

**The `Right` terminal's output net leaves the loop on its own — do not add an `Out` tunnel for
it.** The snippet above is silent on how `146.value` reaches a consumer outside, and the obvious
completion is wrong. Measured on an accumulate-and-join loop: naming the `Right` output net
`460.value` and reading it directly from a root-level `Write to Text File` validates; inserting
`<Tunnel _id="Out1" inputs="value:460.value" outputs="value:470.value" uid="470" uid_parent="<loop uid>"/>` between them fails with

```
For Loop: Is a member of a cycle
Wire: Is a member of a cycle
```

So the shift register's border crossing is implicit in AIXML, and an explicit tunnel on top of it
makes the loop appear to feed itself. The same holds on the way in: `Left inputs="value:140.value"`
takes its initialiser straight from a root-level constant with no `In` tunnel. Explicit `Tunnel`
elements are for wires that cross the border on their own, not for shift-register terminals.

**Do NOT accumulate across NESTED loops with shift registers — measured 2026-08-29, the outer one
keeps only the LAST iteration.** An inner loop accumulating a string per subVI and an outer loop
concatenating those blocks validated, generated, ran with `errorCode 0` and returned exactly one
subVI's worth of records out of two. Nothing reports it: the answer is well-formed, plausible, and
silently missing everything but the final outer iteration. It was only visible because switching the
outer source from `SubVIs[]` to `All Objects[]` changed *which* single block came back — with the
last object being a constant, the report went empty instead of wrong.

The shape that works is **two SEQUENTIAL loops with indexed output tunnels**, never a nested pair:
one loop to find and enumerate, a second over what it found. `scripts/lvbd_coercion_dots.xml` is a
worked example — a `Select` plus shift register to carry the match out of the first loop, then
`mode="index"` `Out` tunnels on the second.

To filter rather than transform, put a `Case Structure` inside the loop, selected by the test, and
let one frame append while the other passes the accumulator through. **Every frame must declare
every tunnel** — a frame that does not use one still lists it with an empty net,
`<Tunnel _id="In2" outputs="value:" …/>`. A conditional output tunnel was not needed for this and
its AIXML shape is still unverified.

### Shift registers - `<ShiftReg>`, and the error chain that needs one

A shift register is a child of the loop, with exactly two children of its own. Measured 2026-09-12:
this was AUTHORED in AIXML, validated, generated, and the VI ran (`Current Count = 50`, `error out`
clean, 10.03 s) - so it is not merely how an export happens to spell it.

```xml
<Structure _name="While Loop" count="4300.value" uid="4300" uid_parent="root">
  ...
  <ShiftReg uid="4361" uid_parent="4300">
    <Left  inputs="value:4203.error out"  outputs="value:4362.value" uid="4362" uid_parent="4361"/>
    <Right inputs="value:4326.value"      outputs="value:"           uid="4363" uid_parent="4361"/>
  </ShiftReg>
</Structure>
```

| | |
|---|---|
| `<ShiftReg>` | `uid_parent` is the LOOP's uid. It carries no `inputs`/`outputs` of its own, and **no net ever names its uid** - the wires attach to the two children |
| `<Left>` | the READ side, inside the loop. `inputs` is the SEED from outside; `outputs` is the net feeding the first consumer in the body |
| `<Right>` | the WRITE side. `inputs` is the net from the last producer in the body; `outputs` is the net carrying the FINAL value out of the loop, read directly by a consumer outside with no `Out` tunnel - empty only when nothing after the loop reads it, as in this example |

Both children take `uid_parent` = the `<ShiftReg>`'s uid, not the loop's.

The `<Right>` row said "`outputs` is **empty** - nothing reads it" until 2026-10-05, which is true
of the example above and read as a rule, while section "For Loop" says the same net leaves the loop
on its own. Both hold: measured on an acceptance VI, a class object and an error chain each
on a For Loop shift register, `Read Sum.vi` reading the `Right` output net from root level -
validated, `execState 1`, `n = 4` gave `Sum = 6`.

**Why this is worth knowing before you need it: the error-cluster rule makes it mandatory.**
`CLAUDE.md` requires every error path to reach one `error out`, and inside a loop that means carrying
the chain across iterations. **In the IDE a plain output tunnel on a `For Loop` INDEXES by
default**, so an `error out` wired out by hand arrives at `Merge Errors` as an ARRAY of clusters
rather than a cluster - a type error, not a subtlety. **In AIXML the default is the other way
round**: an `Out` tunnel written without `mode` carries the LAST iteration's value (measured
2026-10-05, section 7 "For Loop"), so the type is right and the damage is quieter - only the
last iteration's error leaves the loop. The shift register is the construct that avoids both.
This paragraph said "INDEXES by default" without the qualifier from 2026-09-13 until then.

**A `While Loop`'s output tunnel does NOT index** - it carries the last value, so it is a legitimate
way out for a chain that only has to leave the loop. What the shift register adds is carrying a
value ACROSS iterations, which an error chain accumulating over a run needs in either loop kind.
This section was precise about the For Loop and silent about the While for a day - and a
producer/consumer has two While loops and no For Loop at all, so the reader most likely to need the
answer was the one it did not give, and had to settle it from outside knowledge. One
generated VI shipped on 2026-09-12 with a For Loop's `error out` deliberately left unwired because
its author could not find this spelling; the rule had been written down without the means to obey it.

**Do not expect your net names back.** The same file exported after generation read
`<Left … outputs="value:4365.error in">` where it was authored as `value:4362.value` - LabVIEW
renumbered the token to the consumer's `<uid>.<terminal>`. That is the "a wire name is an arbitrary
token" rule seen from the other side, and it means a diff of authored against exported AIXML shows
spurious differences on every shift register.

### Case Structure

```xml
<Structure _name="Case Structure" selectin="439.value" uid="350">
  <CaseFrame selector="No Error" selectout="410.value" uid="410">
    ...
  </CaseFrame>
  <CaseFrame selector="Error" selectout="364.value" uid="364">
    <Structure _name="Case Structure" selectin="1745.code" uid="3080">
      <CaseFrame selector="0"       selectout="" uid="3104"/>
      <CaseFrame selector="Default" selectout="" uid="3144"/>
    </Structure>
  </CaseFrame>
</Structure>
```

- `selectin` on the `Structure` is the wire feeding the selector.
- `selector` on each `CaseFrame` is the case label as typed in LabVIEW: `"No Error"`,
  `"Error"`, `"0"`, `"Default"`, an enum label, a string. **A BOOLEAN selector's frames are
  `selector="True"` and `selector="False"`** - capital first letter, as the shipped skeletons and
  `scripts/lvai_add_class_method.xml` write them. A lookup for `Case Structure` did not return this
  until 2026-10-02, and the third Web Browser acceptance build had to grep the skeletons for it.
- NUMBERS on an ENUM wire are item indexes, and `1..` ends at the last item. **`Disabled` of a
  Property Node is such a wire** although it reads as a uint8 (Enabled, Disabled, Disabled and Grayed
  Out): a frame for `3` there is refused. Until 2026-12-24 it was written, and LabVIEW ABORTED on load
  ("Fatal insanities", fpsane.cpp 560).
- NUMERIC frames are checked against the selector's type since 2026-12-24: a value outside it (300 on a
  uint8), a value two frames claim and a second Default are refused by name. `6..4` is stored as 4..6 and
  overlaps inside ONE frame are joined, as LabVIEW does. uint32 and the 64-bit types take their whole
  range (a 64-bit selector stores it in `SelectRangeArray64`); before, a large value was written raw into
  the 32-bit list. A case without Default that does not cover every value is composed and not reported.
- `selectout` optionally exposes the selector value inside the frame; `""` when unused. The net is
  named after the frame's **own** `uid` — `selectout="400.value"` on `uid="400"`, and a node inside
  reads `400.value`. That is how the offending value reaches an error message in a `Default` frame.
- Nesting works by pointing the inner `uid_parent` at the frame's `uid`.

**A case tunnel is split across two levels, and it is not shaped like a loop tunnel.** The While
Loop snippet above writes one `Tunnel` element carrying **both** `inputs` and `outputs`; copying
that shape into a case structure is the obvious move and it is wrong. A case tunnel appears once at
structure level for the wire outside, and again inside **every** frame for the wire inside — same
`_id`, different `uid`, and each half carries only one direction:

```xml
<Structure _name="Case Structure" selectin="60.lowercase file extension" uid="100" uid_parent="root">
  <Tunnel _id="In1"  inputs="value:60.dup file"       uid="110" uid_parent="100"/>   <!-- outside -->
  <CaseFrame selector="&quot;png&quot;" selectout="" uid="200" uid_parent="100">
    <Tunnel _id="In1"  outputs="value:210.value"      uid="210" uid_parent="200"/>   <!-- inside  -->
    <Tunnel _id="Out1" inputs="value:220.image data"  uid="230" uid_parent="200"/>   <!-- inside  -->
  </CaseFrame>
  <CaseFrame selector="Default" selectout="400.value" uid="400" uid_parent="100">
    <Tunnel _id="In1"  outputs="value:"               uid="410" uid_parent="400"/>   <!-- unused  -->
    <Tunnel _id="Out1" inputs="value:460.value"       uid="470" uid_parent="400"/>
  </CaseFrame>
  <Tunnel _id="Out1" outputs="value:120.value"        uid="120" uid_parent="100"/>   <!-- outside -->
</Structure>
```

So: `In` carries `inputs` at structure level and `outputs` in each frame; `Out` is the mirror image.
Consumers outside the structure read an output tunnel's net as `<that tunnel's uid>.value`. A frame
that does not use a tunnel still declares it with an empty net — the same per-frame rule the For
Loop section states, and it applies to `Out` as well as `In`.

Measured 2026-08-07 while building a PNG/BMP loader from `Get File Extension.vi`, `Read PNG
File.vi`, `Read BMP File.vi` and `Draw Flattened Pixmap.vi`: a three-frame case in this shape
validated on the first attempt and re-exported byte-identically to what was authored — frames,
selectors and tunnels all intact. The shape came from exporting `Read BMP File.vi`, which is a
compact model of the idiom and the reliable way to check it again.

Two smaller confirmations from the same build. A **cluster `Constant`** works, nested cluster and
all — `type="cluster{int32.image type,…,cluster{int16.left,int16.top,int16.right,int16.bottom}.Rectangle}"`
with `value="[0,0,[],[],[],[0,0,0,0]]"` generated an empty Image Data constant for the `Default`
frame. And a terminal whose **name embeds its default value** must be spelled out in full inside
`inputs`: `Error Cluster From Error Code.vi` takes `error code (0)` and
`error message (&quot;&quot;)`, quotes included.

A range's `..` and the word `Default` count only OUTSIDE the quotes: `"x..y"` is an item, `"A".."C"`
a range, `"Default"` an enum item of that name and `Default` the default frame. Until 2026-12-24 the
composer refused `"x..y"` and made the frame of an item named Default the default frame in silence.

#### Case selector label

The label on a Case Structure's top border (`selString` in the heap) is CACHED in the file: its
text is the selector of the frame on display (`dIdx`), and LabVIEW does **not** lay it out again on
load - it draws the real frame name into the stored bounds. It lays the label out only when the
visible frame changes and the label's width with it, or when the structure is resized.

Until 2026-12-14 the pylabview composer kept the harvested template's label - text and bounds
(issue #238): every composed Case Structure showed its frame name cut off at the left edge
(`"Etherne` for `"Ethernet"`) until the user changed the frame. It now writes the label as LabVIEW
does:

- text: the displayed frame's selector - an enum's items quoted (`"Alpha", Default`), a boolean's
  `True`/`False`, the error frame `Error ..`, the rest as authored (`0, Default`, `"abc"`);
- height 15 px; left edge `ceil((W - w) / 2) - 6`, at least 8, `W` the structure's width;
- width `w`: the text's width in the diagram font (`text_width`) plus 10 px, at least 36; an
  error case's is 54 on both frames.

Measured: the issue's repro saved by LabVIEW 2025 after a frame change (enum `(0, 70, 15, 118)`,
int `(0, 64, 15, 124)`, boolean `(0, 76, 15, 112)` on 200 px structures - the composer now writes
exactly these), the reporter's ~3 500 structures for the left edge, and our sweep of 141 Case
Structures in 120 `vi.lib` VIs (LabVIEW 2026): the left edge held for 136, the width model for
127; the rest were wider, labels LabVIEW had not laid out again. Most `vi.lib` labels are 17 px
high (older saves); 15 is LabVIEW 2025's.

The same left edge holds for an **Event Structure**'s label (10 of 11 in 150 NI examples) and a
**Diagram/Conditional Disable Structure**'s (6 of 6), and the composer places those by it too
(their height stays the template's 17; an Event label's width is estimated as text + 15 - saved
ones rarely match their text, since frames change). Until 2026-12-14 an Event label stayed where
the template had it, left 171 of a 543 px structure: right of the composed 200 px one, and after
our layout outside its border (a user's screenshot, `[0] Timeout`). The file layout route
(`lvbd_layout_write.py`) places all three by the rule on a resize, and the layout engine keeps
such a structure at least its label + 28 wide (`docs/diagram-layout.md` 8u). Tests:
`ComposerCaseSelectorLabelTests`, `LayoutSelectorLabelTests`.

### Event Structure

**An Event Structure IS authored and composed**: control events, user events, ` Panel Close? `,
` Timeout ` with a wired `timeoutin`. For a BARE one - wait once for one event or a timeout, no
loop - copy `scripts/aixml-skeletons/event-timeout.xml`; it was generated and run (2026-12-14).
Wire `timeoutin` whenever there is a ` Timeout ` frame: unwired the timeout is -1, the frame
never fires and the VI waits for ever. The note below is HISTORY, NI's converter's (removed
2026-12-21); until 2026-12-14 it opened this section unqualified, and a prompt for "a bare event
structure, nothing extra" sent agents on long detours (a user's report).

> **History - NI's converter only: reading only, and it failed *silently*.** NI lists `Event Structure` (and `Timed Loop`)
> among the node families the generator does not support (§9). Exports are complete and the
> syntax below is accurate, but authoring one does not produce an error. Measured:
>
> - `ValidateAIXML` on an event structure with one `CaseFrame` → `errorCode 0`
> - `ConvertAIXMLToVI` → `errorCode 0`, a real 8 KB VI
> - re-export of that VI → the `Structure _name="Event Structure"` is there, but **every
>   `CaseFrame` is gone**, and the `Event Data Node` came back as `fields="Source,Type,Time"`
>   instead of the requested `NewVal`
> - the rendered diagram shows a single frame labelled **`[0] Timeout`**
>
> So the shell is created and the event registration is dropped. You get a plausible-looking
> event structure that handles nothing. See the silent-degradation entry in §11.

```xml
<Structure _name="Event Structure" uid="615" uid_parent="1390">
  <Tunnel _id="In1" cond="true" inputs="value:1480.value" uid="269"/>
  <CaseFrame selector=" &quot;Start&quot;\3A Value Change " uid="3202">
    <FreeLabel comment="Start button was pressed." uid="2988"/>
    <Control _name="Start" style="latched" type="bool"
             uid="2645" value="false"/>
    <Node _name="Event Data Node" fields="NewVal"
          uid="3228"/>
  </CaseFrame>
</Structure>
```

Event frames are `CaseFrame`s whose `selector` encodes the event, always with **leading and
trailing spaces as part of the string**. Three distinct forms occur:

| Selector form | Event kind |
|---|---|
| `&quot;<Control>&quot;\3A Value Change` | static front-panel control event |
| `&lt;<RegRef>.<Field>&gt;\3A User Event` | **dynamic** user event from a registration refnum |
| `Panel Close?` | filter event — no control, no payload reference; with an `Event Filter Node` (`Discard?`). Composed by our composer; NI's converter (removed 2026-12-21) refused the frame (`One or more event cases have no events defined`, 2026-11-20). Skeleton: `scripts/aixml-skeletons/panel-close-event.xml` |

**SEVERAL EVENTS IN ONE FRAME are separated by `; ` inside the one pair of outer spaces**:
` &quot;Left&quot;\3A Value Change; &quot;Right&quot;\3A Value Change `. Put the terminal of EVERY control the
selector names into that frame: a latched button that is not read there stays pressed. Skeleton:
`scripts/aixml-skeletons/two-controls-one-frame.xml`.

**An event registration refnum on a subVI's pane** is typed by what was registered:
`ref{EventReg}{ref{UserEvent}{<data type>.<event name>}.user event}` - the user event's own type, then `.user event`.
Skeleton: `scripts/aixml-skeletons/user-event-cleanup.xml`.

The dynamic form is the one that is easy to miss: the angle brackets are XML-escaped, the
name inside is `<registration terminal>.<cluster field>`, and the trailing text is literally
`User Event`. Such frames only exist where a `Register For Events` node feeds the structure.

`Event Data Node` exposes event fields (`NewVal`, `Source`, `code`, …) via `fields`; expect
one per frame. Filter events additionally use an `Event Filter Node`.

**The TIMEOUT terminal: `timeoutin="<net>"` - our extension** (2026-11-19). NI's format
has no attribute for the structure's timeout terminal (154 of 154 Event Structures in NI's
exports carry none, and NI's exporter drops the wire). Our composer takes `timeoutin`, spelled
like a Case Structure's `selectin`: one bare net name, read on the structure's OWN diagram - from
inside a loop, through a loop tunnel. The pylabview reader writes it back on export. Measured by
running it: a 50 ms timeout handled three times in 186 ms, 100 ms ten times in 1087 ms; unwired,
the timeout stays -1 and a Timeout frame never fires. (History: NI's converter, removed
2026-12-21, refused the whole document for the attribute - `Error -2628`, closed schema.)

```xml
<Structure _name="Event Structure" timeoutin="4211.value" uid="4220" uid_parent="4210">
  <CaseFrame selector=" Timeout " uid="4222">
    <Node _name="Event Data Node" fields="Source,Type,Time" uid="4224"/>
  </CaseFrame>
</Structure>
```

Until 2026-11-19 this section said nothing and the rest of these documents said the terminal
"does not exist in the format"; that stays true of NI's own format.

## 8. Multi-terminal nodes

`fields` is a comma-separated terminal list whose meaning depends on the node:

| Node | `fields` example | Meaning |
|---|---|---|
| `Unbundle By Name` | `Field A,Field B,Field C` | which cluster fields to expose |
| `Bundle By Name` | `Field A,Field B` | which fields to replace |
| `Event Data Node` | `NewVal` | event data items |
| `Property Node` | `write+Disabled` | property, `write+` prefix = write access |
| `Property Node` | `read+Value` | property, `read+` prefix = read access |
| `Property Node` | `write+Front Panel Window\3ACloseable` | property with a CATEGORY (`:` written `\3A`) |
| `Property Node` | `write+Active Plot,write+Plot.Plot Name` | a SUB-OBJECT's property: owner property, dot, the sub-object's property |

**Write `read+` or `write+` on EVERY field.** This said "a `Property Node` without the `write+`
prefix reads" until 2026-11-20; NI's exports always carry the prefix, and the composer refuses a bare
field: `Property Node 4336: field 'Plot.Plot Name' is not
read+/write+`. `Index Array` with two `index:`
entries in `inputs` returns two `element` outputs — repeated terminal names are how
expandable nodes are described.

### Sub-object properties: a graph's plots, scales and cursors

A graph's plot, axis or cursor - and any control's label or caption - is a SUB-OBJECT with its own
class, and the catalogue lists its properties under that class: `{LV.Plot} Plot Name`,
`{LV.GraphScale} Range:Maximum`, `{LV.Text} Text`. On the graph's node the field is the owner's
property, a DOT, and the sub-object's property; the terminal carries the same name:

```xml
<Node _name="Property Node" fields="write+Active Plot,write+Plot.Plot Name,write+Y Scale.Range\3AMaximum"
      inputs="reference:4206.Graph,error in (no error):,Active Plot:4310.value,Plot.Plot Name:4311.value,Y Scale.Range\3AMaximum:4312.value" type="{LV.WaveformGraph}" uid="4316" uid_parent="4300"/>
```

- `lvai_vi_server_reference query='Plot Name' cls='LV.WaveformGraph'` answers the dotted field
  under NESTED PROPERTIES; `lvai_check_aixml` names it for a bare `Plot Name`
  (`propertyOnSubObject`), and `fix` / `lvai_generate_vi` write it when only one sub-object fits
  (`Range:Maximum` fits both scales and stays a warning naming both). The join comes from
  `docs/vi-server-subobjects.tsv` (`scripts/harvest_nested_vi_server_properties.py`).
- **A plot's or cursor's field acts on the ACTIVE one**: write `Active Plot` (`Active Cursor`)
  first, in the same node - fields run top to bottom. Renaming every plot is one loop over the names,
  the iteration counter into `Active Plot` and the name into `Plot.Plot Name`
  (`scripts/aixml-skeletons/graph-plot-names.xml`).
- Two levels nest the same way: `Y Scale.Name Label.Text` (the axis caption).

**Measured 2026-11-20** (`experiments/graph-property-sweep/`): every nested field of the waveform
graph, waveform chart, XY graph and intensity graph - Plot, Cursor, X/Y/Z Scale, Label, Caption, 21
to 52 fields each, 952 in 23 VIs - composed on pylabview into one node per sub-object and loaded
executable; NI's exporter (the gRPC service, removed 2026-12-21) read all 952 back, field for field. The catalogue is what was
harvested, so a sub-object's list is not complete (21 `{LV.Cursor}` properties). Written and read back at run time: plot
name, line width, colour, visibility and point style, a scale's range and its name label, on all
four. What LabVIEW itself refuses at RUN time, each seen once:

| field | error | why |
|---|---|---|
| `Active Plot` past the last plot | 1077 | a graph with no data has plot 0 only |
| `Label.Text` | 1073 | writable in EDIT mode only; use `Caption.Text` at run time |
| `Caption.Text` | 1320 | the object has no caption - make it visible first (`Caption Visible`) |

A chart has no cursors, so `Cursor.*` is not offered on `{LV.WaveformChart}`. The XY, digital and
mixed-signal graphs were missing from the catalogue; they carry their parent's rows since
2026-11-20 (`source` says so), and their OWN properties beyond the parent's are not listed.

**BUT NOT EVERY EXPANDABLE NODE EXPANDS FROM AIXML, and `Format Into String` is the one that
matters.** Read as a general rule this sentence cost a session about 330 s of wall clock, so the
exception belongs beside it:

| node | grows from repeated terminal names? |
|---|---|
| `Index Array` | **yes** — two `index:` entries give two `element` outputs |
| `Concatenate Strings` | **yes** — measured 2026-09-07, nine repeated `string:` inputs validated first try |
| `Format Into String` | **NO** — arity is fixed at one `input 1` |

`Format Into String` was tried as `input 2`/`input 3`/`input 4` and as repeated `input 1:`, and both
give the same three complaints at once: `Too many format specifiers`, `Contains unwired or bad
terminal`, and a double-into-string coercion. So a multi-value format string is not authorable here —
**build the string with `Concatenate Strings` and one converter per value** (`Number To Decimal
String`, `Number To Fractional String`, a `Select` between two string constants for a boolean).

The trap is that the failure names the format string rather than the arity, which reads as "my
format specifiers are wrong" and sends you off editing them.

### Invoke Nodes

An `Invoke Node` is a `Node` with **`target`** (the method) and **`type`** (the refnum
class) instead of `fields`. Verified by exporting a VI that calls `FP.Open`:

```xml
<Node _name="Invoke Node" target="FP.Open" type="{LV.VI}"
      inputs="reference:97.value,error in (no error):170.value,Activate:88.value,State:"
      outputs="reference out:,error out:43.error out" uid="43" uid_parent="root"/>
```

`inputs` starts with `reference` and `error in (no error)`, then carries the method's
own parameters by their literal LabVIEW names; `outputs` gives `reference out` and
`error out`. So VI Server scripting **is** expressible in AIXML — an earlier reading of
this document concluded the opposite from the fact that only `Property Node` was
documented here.

**But `target` cannot be looked up from outside LabVIEW.** Method names are *not* stored
as literals in a `.vi` (they are binary IDs — grepping VI files for `FP.Open` finds
nothing), they are not in `LabVIEW.exe`'s string table beyond a few like `FP.Open`
itself, and `SearchInfoCache` covers palette items, not VI Server methods. The only
reliable way to obtain the `target` for a method you have not seen before is to place
that node in a scratch VI in the IDE and export it with `ConvertVIToAIXML`. Budget for
that step rather than guessing — a wrong `target` is exactly the kind of thing that
fails late.

### A wrong PROPERTY name can kill LabVIEW — and the check that catches it first

**Measured 2026-10-10 on LabVIEW 2026 32-bit:** `fields="read+Version Number"` on
`{LV.Application}` KILLED LabVIEW inside `ConvertAIXMLToVI`, **4 of 4 runs** — reference wired and
unwired, uids spaced or not, net names with and without spaces. No error came back: LabVIEW's log
reads `Insanity detected in heap BDHP ... {id } (0x4)`, then `DAbort ... Fatal insanities
(0x00000004) exist in ReportInsanities` (`fpsane.cpp`), with `ConvertAIXMLToVI.vi` on the call
stack. The name is `Application:Version Number` — written `Application\3AVersion Number` — and
with that ONE change the same document converted, `errorCode 0`, `execState 1`.

**What was NOT measured:** any other class than `{LV.Application}`; any other wrong-name shape
than a dropped `Category:` prefix; what `ValidateAIXML` does with the document (the crash came
through a direct convert); and what either RPC does with an invented METHOD name beyond the
documented `Invalid method` from validation.

**`lvai_check_aixml` checks every Property field and Invoke target now**, against two sources:
LabVIEW's catalogue (`vi-server-properties.tsv`, `vi-server-methods.tsv`) and the names working
AIXML uses — `vi-server-aixml-names.tsv`, generated by `scripts/harvest_aixml_vi_server_names.py`
from NI's 792 cached exports and our shipped helpers. The second source is not optional: the
catalogue holds display names and misses half of our own working helpers' names (measured
2026-09-09), 207 property fields and 71 method targets of NI's exports, and the whole
`{LV.Project}` surface.

| finding | when | consequence |
|---|---|---|
| `propertyNameUnknown` (ERROR) | unknown, and a known name of the class is `Category:` + it | `lvai_convert_aixml_to_vi` and `lvai_validate_aixml` REFUSE the document before any RPC (`errorKind: propertyNameWouldCrashLabview`, override `allowUnknownPropertyNames`); `fix` and `lvai_generate_vi` write the full name into `fields` and the terminal when only ONE fits. `Version Number` fits two — `Operating System:Version Number` is the other, a different value — so it stays an error naming both |
| `propertyNameNotKnown`, `methodNameNotKnown` (WARNING) | unknown, no such match | the nearest known name is offered; both lists are incomplete, so verify by exporting a VI that uses the name |
| `viServerClassUnknown` (WARNING) | an `{LV.*}` type outside LabVIEW's 296 classes | — |
| `propertyOnSubObject` (WARNING) | a sub-object's property written bare on its owner, `Plot Name` on a graph | names `Plot.Plot Name`; `fix` and `lvai_generate_vi` write it when only one sub-object fits (§8, "Sub-object properties") |

A nested property written with a dot (`Label.Text`) passes when its head (`Label`) is a known
property — that is the working form, measured 2026-09-09. `scripts/aixml_lint.py` runs the same
check on the same four tables (`property-name-unknown` and kin). After a LabVIEW upgrade, or when
a new helper uses a name nobody has used before, regenerate the names table.

### References to front-panel objects: bound, implicit, `This VI` — and the Web Browser control

All measured 2026-10-02 (`docs/keep-supplied-front-panel.md` §6g). Until then this document said
nothing about a control reference at all, and a field report read that silence as "not supported".

**A BOUND control reference IS authorable** — the node LabVIEW makes for right-click a control,
Create, Reference. It is a `Node` named `VI Server Reference` whose `element` is the control's
label, and its one output terminal is named after that label too:

```xml
<Control _name="Msg" outputs="value:" type="string" uid="4200" uid_parent="root" value="hello"/>
<Node _name="VI Server Reference" element="Msg" outputs="Msg:4201.Msg" uid="4201" uid_parent="root"/>
<Node _name="Property Node" fields="read+Label.Text" type="{LV.String}"
      inputs="reference:4201.Msg,error in (no error):" outputs="Label.Text:4202.text,reference out:,error out:" .../>
```

Validated, converted, and read `Msg` back through the reference. A reference created by VI Server
scripting (`{LV.Control}` `Create Control Ref`) exports in exactly this shape.

**An IMPLICITLY LINKED node** — a Property or Invoke Node bound to its control, with no reference
wire — is written `link="<label>"` on the node, as NI's exports do. The validator resolves the
label: its errors name the control.

**`This VI` is an UNWIRED `reference`** on a `{LV.VI}` Property or Invoke Node: `read+VI Name`
answered the VI's own name, and `FP.Open` opened the VI's own panel. `element="This VI"` is refused
(`Could not find control with name "This VI" to apply fixup`).

**THE WEB BROWSER CONTROL CANNOT BE AUTHORED, and neither can a reference bound to one.** The
grammar has no type for it: NI's own export of a Web Browser example writes the control as
`<Indicator type="string">`, so a document naming one makes a STRING. Both bound spellings then bind
a `{LV.WebBrowser}` node to a string - `link="Web Browser Control"` and a `VI Server Reference` into
the node's `reference` alike - and `ValidateAIXML` answers `Invoke Node: Invalid method`;
`ConvertAIXMLToVI` writes the file anyway, eBad, with the node retyped to `{LV.String}`. NI's
unmodified export does the same, so it does not round-trip either. `lvai_check_aixml` warns
`webBrowserReferenceNotAuthorable`, and `lvai_convert_aixml_to_vi` now answers `executable: false`.

What DOES work, measured: **`ref{LV.WebBrowser}` is a valid type literal**, and an UNLINKED
`{LV.WebBrowser}` Invoke Node fed by a refnum control or wire validates, converts and runs. So:

- a subVI takes the browser as a `ref{LV.WebBrowser}` terminal - the shape of NI's examples;
- a main VI is authored against a refnum STAND-IN control (`WB Ref`, type `ref{LV.WebBrowser}`),
  grafted into a supplied panel that holds the real control (`lvai_graft_diagram`
  `allowNewControls`), and the stand-in is then turned into a bound reference with
  `lvai_bind_control_references`.

`{LV.WebBrowser}` is not in `lvai_vi_server_reference`'s catalogue. `ExecuteJavaScript`, from NI's
export: inputs `reference`, `error in (no error)`, `JavaScript`, `arg`, `Wait for Return Value?`,
`Return Non-primitive Types?`; outputs `reference out`, `error out`, `Return Value`, `Exception`.
The script is a FUNCTION BODY and needs `return`. At run time it needs the control's panel OPEN in
the instance that runs the VI, and the first call right after `FP.Open` can still answer `Error 53`
while the browser initialises - measured twice on cold starts, a second call clean - so poll or
retry rather than calling once. An Event Structure Timeout frame with a wired `timeoutin` (under
"Event Structure") works; `scripts/aixml-skeletons/web-browser-title-poll.xml` is the measured
shape that needs none - written when NI's converter, removed 2026-12-21, could not wire that
terminal - a second loop paced by `Wait on Notification` with a 250 ms timeout and stopped by the
notifier. A run leaves the
panel the program opened OPEN, which keeps the VI in memory (`Error 1357` on the next convert);
`lvai_run_vi_and_read_values` closes it afterwards (`panelClosedAfterRun`).

### Terminal names must be looked up, never guessed

They are the literal LabVIEW terminal labels, spaces, punctuation and all — and several
are surprising. Verified from exports:

| Node | inputs | outputs |
|---|---|---|
| `Increment` | `x` | `x+1` |
| `Decrement` | `x` | `x-1` |
| `Greater?` | `x`, `y` | `x > y?` |
| `Less?` | `x`, `y` | `x < y?` |
| `Equal?` | `x`, `y` | `x = y?` |
| `Or` | `x`, `y` | `x .or. y?` |
| `Select` | `t`, `s`, `f` | `s? t\3Af` |
| `Add` | `x`, `y` | `x+y` |
| `Subtract` | `x`, `y` | `x-y` |
| `Multiply` | `x`, `y` | `x*y` |
| `Divide` | `x`, `y` | `x/y` |
| `Reciprocal` | `x` | `1/x` |
| `Concatenate Strings` | `string`, repeatable | `concatenated string` |
| `Quotient & Remainder` | `x`, `y` | `x-y*floor(x/y)`, `floor(x/y)` |
| `Array Size` | `array` | `size(s)` |
| `Index Array` | `array`, `index` | `element` |
| `Wait (ms)` | `milliseconds to wait` | `millisecond timer value` |
| `Get Waveform Components` | `waveform` | per `fields`, e.g. `Y` |
| `Build Waveform` | `waveform`, then one per `fields`, e.g. `dt`, `Y` | `output waveform` |
| `Sort 1D Array` | `array` | `sorted array` |
| `Array To Spreadsheet String` | `format string`, `array`, **`delimiter (Tab)`** | `spreadsheet string` |
| `Build Array` | `array` / `element`, repeatable | `appended array` |
| `Unbundle By Name` | `input cluster` | one per `fields`, e.g. `status`, `code`, `source` |
| `Bundle By Name` | one per `fields`, **then** `input cluster` — the order matters | `output cluster` |
| `Bundle` | `element`, repeatable, **then** `cluster` | `output cluster` |
| `Unbundle` | `cluster` | `element`, repeatable |
| `Unbundle / Bundle Elements` | `input cluster` | `output cluster` — the In Place Element border node |
| `Data Value Reference Read / Write Element` | left: `value` (the DVR); right (`_id` = left): `value` (the new element) | BY POSITION, all `value`: left `value` (element), `value` (error, inside); right `value` (DVR), `value` (error) — the In Place border pair on a data value reference, pylabview since 2026-12-02 (`aixml-backends.md`, "The DVR In Place pair") |
| `String To Path` | `string` | `path` |
| `Path To String` | `path` | `string` |
| `Number To Decimal String` | `number` | **`decimal integer string`** — not `string` |
| `Variant To Data` | `variant`, `type`, **`error in`** — not `error in (no error)` | `data`, `error out` |
| `Read from Text File` | `file (use dialog)`, `count`, `error in`, `prompt (Open existing file)` | `refnum out`, `text`, `cancelled`, `error out` |
| `Write to Text File` | `file (use dialog)`, `text`, `error in`, `prompt (Choose or enter file path)` | `refnum out`, `cancelled`, `error out` |
| `Close File` | `refnum`, `error in` | `path`, `error out` |
| `Open VI Reference` | `application reference (local)`, `vi path`, `options`, `error in (no error)`, `type specifier VI Refnum (for type only)`, `password ("")` | `vi reference`, `error out` |
| `Close Reference` | `reference`, `error in (no error)` | `error out` |
| `Get Notifier Status` | `notifier`, `error in (no error)` | `notifier name`, `notifier out`, **`current notification`** - not `notification` as on `Wait on Notification` - `# waiting`, `error out`. Measured 2026-10-03 from the export of a converted probe; no shipping example uses the node, so the generated table below cannot carry it |

`Build Array` takes `concat="true"` for concatenating mode, and then names each input by what is
wired to it — `array` for an array, `element` for a scalar — which is why the same node can carry
`inputs="array:…,element:…"`. `Read from Text File` and `Write to Text File` need no refnum at all
when handed a path: they open and close the file themselves.

**`In Range and Coerce` takes `includeLow="true"` and `includeHigh="true"`, and WITHOUT them BOTH
limits are EXCLUDED** - `In Range?` is FALSE for `x` exactly on either limit. The attributes are
the node's two right-click options, `Include Lower Limit` and `Include Upper Limit`; NI's exporter
writes each one only when it is set, so a node that shows neither is the both-excluded mode, not
an unspecified one. Measured 2026-10-28 on both backends (issue #106), limits 0 and 10:

| attributes | `x` = 0 (lower limit) | `x` = 10 (upper limit) |
|---|---|---|
| neither | FALSE | FALSE |
| `includeLow="true"` | TRUE | FALSE |
| `includeHigh="true"` | FALSE | TRUE |
| `includeLow="true" includeHigh="true"` | TRUE | TRUE |

Validated, converted and run over `grpc` and `pylabview` alike, and NI's export of the composed VI
reads the same attributes back. The trap is a boundary check that validates, runs and is wrong only
AT the limit - a 20 mA reading reported out of a 4-20 mA range. **Write both attributes for a closed
range**, which is also what NI's own examples mostly do (21 of 27 In Range nodes carry both).
`coerced(x)` was read only in the both-included mode, where `x` on a limit came back unchanged.

```xml
<Node _name="In Range and Coerce" includeLow="true" includeHigh="true"
      inputs="upper limit:4202.value,x:4200.value,lower limit:4201.value"
      outputs="coerced(x):4330.coerced(x),In Range?:4330.In Range?" uid="4330" uid_parent="root"/>
```

**`Array To Spreadsheet String` appends a platform line ending after the *last* element.**
Measured on a five-element string array with `delimiter (Tab)` wired to `\0A`: the result ended
`…\nbanana\r\n`, so the delimiter separates the elements and a `\r\n` is added on top. If you want
the elements separated and nothing trailing, strip it — which is exactly what OpenG's
`1D Array to String__ogtk.vi` does internally, with `Match Pattern` anchored on the platform line
ending followed by `$`.

Everything above was measured, most of it by exporting a VI that already used the node — a shipped
example under `examples\File IO\`, and OpenG's own `Filter 1D Array (String)__ogtk.vi` for the
accumulating loop. That remains the reliable way to add a row here.

**A terminal's default value is part of its name, in parentheses.** Four rows above show it —
`prompt (Open existing file)`, `password ("")`, `type of dialog (OK msg\3A1)`,
`delimiter (Tab)` — and it is the first thing to try when a name that looks obviously right is
rejected. Measured: `delimiter` on `Array To Spreadsheet String` gives
`Object terminal not found for input: delimiter:130.value`, while `delimiter (Tab)` validates.
The same node's `format string` and `array` carry no suffix, so the rule is per terminal, not per
node: only terminals that actually *have* a documented default get one.

Note `Greater?` uses spaces around the operator while `Add` does not, and `Select`'s
output contains a colon that must be escaped (`s? t\3Af`) — the escaping rules of
section 6 apply inside terminal names too. In XML the `<` in `x < y?` additionally needs
`&lt;`, and `&` in `Quotient & Remainder` needs `&amp;`.

The reliable way to get a name right: export a VI that already uses the node and copy the
string verbatim.

**Ask for every node at once, not one per call.** `lvai_aixml_reference` takes `node=` as a
comma-separated list — `node='Select,Index Array,Build Waveform,Greater?'` — and that is the
intended way to use it, because a term is matched by *substring* and single lookups therefore
hand back the same text repeatedly. Three concrete overlaps, all from one VI generation: the
2D-indexing code block below answers `Index Array`, `disabled index` **and** `Array Subset`; the
Build Waveform subsection answers `Build Waveform`, `waveform` **and** `Time Stamp`; and the
`| Node | inputs | outputs |` header trio is re-emitted with every single term.

Measured on exactly the 18 terms that generation looked up one at a time:

| | characters | round trips |
|---|---|---|
| one term per call | 21 973 | 18 |
| one batched call | 13 427 | 1 |

**38.9 % less text, and 17 round trips gone**, with every terminal name still present — there is
a test pinning that (`ALargeBatchStillCarriesEveryTerminalNameItWasAskedFor`). A batch prints each
passage once and says so when a term's hits all appeared under an earlier term, which is the
difference that matters: silence would read as "not documented", and that is what sends a reader
off to re-derive a fact the document already carried.

A batch also divides the passage budget across its terms — three each at the default `limit` —
because "the terminals of these eighteen nodes" is a different question from "everything about
this one term". Ask a term on its own when you want the depth.

Note what this is *not*: a cache. Caching keyed on the argument would have saved nothing here,
because no two of those 18 calls had the same argument. The duplication was in the output.

The documents *are* cached as well — each one and its line index is built once per process rather
than once per call — but that is a separate and much smaller win, and the numbers say so plainly:

| | before | after |
|---|---|---|
| one lookup | 0.841 ms | 0.039 ms |
| the 18-term workload, server side | 23.3 ms | 0.8 ms |

23 ms was never what made a generation session slow. **A round trip is a model turn**, and that is
the term that dominates: measured over three `lvai_*` calls, 30.4 s of wall clock against 74 ms of
LabVIEW time for the run and under a second for validate plus convert — roughly 7 s per turn, all
latency. The 17 turns a batch removes are therefore worth about two minutes, against milliseconds
for the cache. Optimise the number of calls, not the cost of one.

For scale on the LabVIEW side: `LabVIEWMCP --selftest` over a VI and its project costs 3.30 s cold
and 0.76 s warm, whole process included.

### Every other node NI uses — generated, not written

The table above is curated: each row was measured by hand and several carry a warning that only a
person can give. It is also small. The corpus sweep found **377 distinct node kinds** across the
shipping examples, so the table below is all of them — every node seen in **more than one**
example VI, with the ordered terminal lists LabVIEW itself writes.

The two overlap on purpose. The curated table is where the caveats live; this one is where
completeness lives, and it deliberately does not skip a node just because the prose mentions it.
An earlier version did, which meant writing a sentence about a node deleted its terminals from
this reference.

It is **generated**. Do not edit it; regenerate it, and put anything worth saying about a node in
the prose above where a regeneration cannot overwrite it:

```bash
python scripts/aixml_corpus_report.py --update-docs
```

Three things to read correctly:

- **The order is the measurement.** Terminal order inside `inputs` is load-bearing on at least
  `Bundle` and `Bundle By Name` (below), so a row is the whole string to copy, not a set of names.
- **`varies per instance`** means the node has no fixed terminal names at all — a `Local Variable`'s
  terminal is the variable it points at, a `Property Node`'s is the property. Printing one VI's
  spelling as *the* signature would be a fabrication, so the count of distinct shapes is given
  instead. For those, export the VI you are working from. A `Local Variable` names its control in
  `element` and has that control's label as its one terminal: written with
  `<Node _name="Local Variable" uid="4300" element="Status" inputs="Status:4210.value"/>`, read
  with `outputs="Status:4300.Status"` instead of the `inputs`.
- **`(n/m)`** after a row means that shape was the commonest but not the only one: `n` sightings of
  `m`. Expandable nodes and nodes whose terminal names follow the wired data do this.

A node absent from both tables is not necessarily absent from LabVIEW — it may simply appear in
only one example. The complete list, single sightings included, is
[`docs/aixml-node-gaps.tsv`](aixml-node-gaps.tsv). `lvai_aixml_reference node=` answers from it, and
from LabVIEW's own terminal names after that, for a node with no row here (2026-12-31; until then
this paragraph said the file was not embedded, and such a node was "not mentioned").

<!-- BEGIN generated: node terminals -->
| Node | inputs (in order) | outputs (in order) |
|---|---|---|
| `Property Node` | varies per instance (165 shapes) | varies per instance (101 shapes) |
| `Event Data Node` | — | varies per instance (80 shapes) |
| `Multiply` | `x`, `y` | `x*y` |
| `Bundle` | varies per instance (217 shapes) | `output cluster` |
| `Build Array` | varies per instance (22 shapes) | `appended array` |
| `Unbundle By Name` | `input cluster` | varies per instance (281 shapes) |
| `Merge Errors` | `error in`, `error in` (252/324) | `error out` |

**Two inputs share the name `error in`, and the way to write that is to REPEAT THE KEY, in order:**
`inputs="error in:4329.value,error in:4413.value"`. The `(252/324)` in that row is the pair of
terminal ids, not part of any name. THREE separate builds grepped the export cache to settle this
before it was written here, and the error-cluster rule of 2026-09-12 makes `Merge Errors` mandatory
on every forked diagram - so it is a common path now, not a corner. A duplicate key in an `inputs`
string is the kind of thing an author assumes is illegal and works around.
| `Wait (ms)` | `milliseconds to wait` | `millisecond timer value` |
| `Index Array` | varies per instance (18 shapes) | varies per instance (11 shapes) |
| `Add` | `x`, `y` | `x+y` |
| `Bundle By Name` | varies per instance (189 shapes) | `output cluster` |
| `Subtract` | `x`, `y` | `x-y` |
| `Local Variable` | varies per instance (116 shapes) | varies per instance (65 shapes) |
| `Divide` | `x`, `y` | `x/y` |
| `Invoke Node` | varies per instance (73 shapes) | `reference out`, `error out` (126/233) |
| `Or` | `x`, `y` | `x .or. y?` |
| `Select` | `t`, `s`, `f` | `s? t\3Af` |
| `Close Reference` | `reference`, `error in (no error)` | `error out` |
| `Build Path` | `base path`, `name or relative path` | `appended path` |
| `Random Number (0-1)` | — | `number\3A 0 to 1` |
| `Format Into String` | `initial string`, `error in`, **exactly one** `input 1`, `format string` (93/150) — `input 2`, `input 3`, ... are composed (`%s (P%d)` with two inputs, run 2026-12-15; NI's converter, removed 2026-12-21, did not expand the arity); the reader exported the ONE-input form with Format Into File's terminal names until 2026-12-15, and the composer refused that export | `resulting string`, `error out` |
| `Increment` | `x` | `x+1` |
| `Unbundle / Bundle Elements` | `input cluster` (72/144) | `output cluster` (72/144) |
| `Unbundle` | `cluster` | varies per instance (58 shapes) |
| `Array Size` | `array` | `size(s)` |
| `Equal?` | `x`, `y` | `x = y?` |
| `VI Server Reference` | — | varies per instance (68 shapes) |
| `Concatenate Strings` | `string`, `string` (74/108) | `concatenated string` |
| `Compound Arithmetic` | `value`, `value`, `value` (78/107) | `result` |
| `Generate User Event` | `user event`, `event data cluster`, `error in`, `priority (normal)` | `user event out`, `error out` |
| `Feedback Node` | `initializer` (in a loop: from AROUND it with no tunnel = read at every start of the loop; from inside = on the VI's first call), `next value`; `delay="5"` returns the value of five iterations ago, and `initializer` may then be an array of five, oldest first | `previous value` |
| `Feedback Node` | `initializer`, `next value`, `enable` (Boolean, shows the Enable Terminal: `False` keeps the node's value) | `previous value` |
| `Decrement` | `x` | `x-1` |
| `Create User Event` | `user event datatype`, `error in` | `user event`, `error out` |
| `To More Specific Class` | `reference`, `error in`, `target class` | `specific class reference`, `error out` |
| `Square` | `x` | `x^2` |
| `Quotient & Remainder` | `x`, `y` | `x-y*floor(x/y)`, `floor(x/y)` |
| `Static VI Reference` | — | `value` |
| `Event Filter Node` | `Discard?` (61/70) | — |
| `Destroy User Event` | `user event`, `error in` | `error out` |
| `Variant To Data` | `Variant`, `error in`, `type` | `data`, `error out` |
| `Initialize Array` | `element`, `dimension size` (62/68) | `initialized array` |
| `Negate` | `x` | `-x` |
| `Greater?` | `x`, `y` | `x > y?` |
| `Call Library Function Node` | `error in (no error)`, `input`, `output` (46/59) | `error out`, `input`, `output` (46/59) |
| `Not` | `x` | `.not. x?` |
| `Sine` | `x` | `sin(x)` |
| `Current VI's Path` | — | `path` |
| `Transpose 2D Array` | `2D array` | `transposed array` |
| `Expression Node` | `input` | `output` |
| `In Range and Coerce` | `upper limit`, `x`, `lower limit` | `coerced(x)`, `In Range?` |
| `Reciprocal` | `x` | `1/x` |
| `Absolute Value` | `x` | `abs(x)` |
| `Unregister For Events` | `event registration refnum`, `error in` | `error out` |
| `And` | `x`, `y` | `x .and. y?` |
| `Replace Array Subset` | `array`, `index`, `new element/subarray` (26/39) | `output array` |
| `Call Parent Class Method` | varies per instance (15 shapes) | `Actor out`, `error out` (26/37) |
| `Array Index / Replace Elements` | varies per instance (7 shapes) | varies per instance (7 shapes) |
| `Not A Number/Path/Refnum?` | `number/path/refnum` | `NaN/Path/Refnum?` |
| `Equal To 0?` | `x` | `x = 0?` |
| `Tick Count (ms)` | — | `millisecond timer value` |
| `Open VI Reference` | `application reference (local)`, `vi path`, `options`, `error in (no error)`, `type specifier VI Refnum (for type only)`, `password ("")` | `vi reference`, `error out` |
| `One Button Dialog` | `message`, `button name ("OK")` | `true` |
| `Build Waveform` | varies per instance (9 shapes) | `output waveform` |
| `Not Equal?` | `x`, `y` | `x != y?` |
| `Register For Events` | `event registration refnum`, `error in (no error)`, `event source` (25/33) | `event registration refnum`, `error out` |
| `TDMS Read` | `tdms file`, `group name in`, `channel name(s) in`, `error in (no error)`, `offset (0)`, `count (-1\3A all)`, `data type`, `return channels in file order? (F)` | `end of file?`, `tdms file out`, `group name out`, `channel name(s) out`, `data`, `error out` |
| `Less?` | `x`, `y` | `x < y?` |
| `Array Subset` | `array`, `index`, `length` (23/31) | `subarray` |
| `String Length` | `string` | `length` |
| `Number To Fractional String` | `number`, `width (-)`, `precision (6)`, `use system decimal point (T)` | `F-format string` |
| `Conditional Disable Structure` | — | — |
| `Wait Until Next ms Multiple` | `millisecond multiple` | `millisecond timer value` |
| `Square Root` | `x` | `sqrt(x)` |
| `Enqueue Element` | `queue`, `element`, `timeout in ms (-1)`, `error in (no error)` | `queue out`, `timed out?`, `error out` |
| `Max & Min` | `x`, `y` | `max(x\2Cy)`, `min(x\2Cy)` |
| `Obtain Queue` | `name (unnamed)`, `element data type`, `create if not found? (T)`, `error in (no error)`, `max queue size (-1\2C unlimited)` | `queue out`, `created new?`, `error out` |
| `To Double Precision Float` | `number` | `double precision float` |
| `Type Cast` | `x`, `type` | `*(type *) &x` |
| `Delete From Array` | `array`, `length`, `index` (21/24) | `array w/ subset deleted`, `deleted portion` |
| `Dequeue Element` | `queue`, `timeout in ms (-1)`, `error in (no error)` | `queue out`, `element`, `timed out?`, `error out` |
| `Release Queue` | `queue`, `force destroy? (F)`, `error in (no error)` | `queue name`, `remaining elements`, `error out` |
| `Reshape Array` | `array`, `dimension size` (17/24) | `output array` |
| `Less Than 0?` | `x` | `x < 0?` |
| `Greater Or Equal?` | `x`, `y` | `x >= y?` |
| `Match Pattern` | `string`, `regular expression`, `offset (0)` | `before substring`, `match substring`, `after substring`, `offset past match` |
| `Add Array Elements` | `numeric array` | `sum` |
| `To Variant` | `anything` | `Variant` |
| `Array Max & Min` | `array` | `max value`, `max index (indices)`, `min value`, `min index (indices)` |
| `Exponential` | `x` | `exp(x)` |
| `And Array Elements` | `Boolean array` | `logical AND` |
| `Number To Decimal String` | `number`, `width (-)` | `decimal integer string` |
| `Get Date/Time In Seconds` | — | `seconds since 1Jan1904` |
| `First Call?` | — | `First Call?\3A T/F` |
| `To Unsigned Long Integer` | `number` | `unsigned 32bit integer` |
| `Insert Into Array` | `array`, `index`, `new element/subarray` (18/19) | `output array` |
| `New VI Object` | `owner refnum`, `style`, `position/next to`, `error in (no error)`, `vi object class`, `auto wire? (F)`, `path`, `bounds` | `object refnum`, `error out` |
| `Diagram Disable Structure` | — | — |
| `Empty Array?` | `array` | `empty?` |
| `Sine & Cosine` | `x` | `sin(x)`, `cos(x)` |
| `Greater Than 0?` | `x` | `x > 0?` |
| `Global Variable` | varies per instance (4 shapes) | varies per instance (10 shapes) |
| `Formula Node` | varies per instance (11 shapes) | varies per instance (12 shapes) |
| `TDMS Set Channel Information` | `tdms file`, `group name (Untitled)`, `channel name(s)`, `error in (no error)`, `data layout (0\3Anon-interleaved)`, `data type`, `samples per channel` | `tdms file out`, `error out` |
| `TCP Close Connection` | `connection ID`, `abort (F)`, `error in (no error)` | `connection ID out`, `error out` |
| `Delete` | `path (use dialog)`, `entire hierarchy (F)`, `confirm (F)`, `error in`, `prompt (Delete)` | `deleted path`, `cancelled`, `error out` |
| `TDMS Open` | `file path`, `operation (0\3Aopen)`, `byte order (2\3Alittle-endian)`, `error in (no error)`, `file format version (2.0)`, `create index file? (T)`, `disable buffering (T)` | `tdms file out`, `error out` |
| `TDMS Close` | `tdms file`, `error in (no error)` | `file path out`, `error out` |
| `Wait For Front Panel Activity` | `do not wait! (False)`, `front panel (this VI's panel)`, `timeout ms (-1 never timeout)` | `millisecond timer value` |
| `VISA Close` | `VISA resource name`, `error in (no error)` | `error out` |
| `Strip Path` | `path` | `stripped path`, `name` |
| `Get Waveform Components` | `waveform` | varies per instance (6 shapes) |
| `Rotate 1D Array` | `n`, `array` | `array (last n elements first)` |
| `Index & Bundle Cluster Array` | `component array`, `component array` (14/16) | `array of clusters` |
| `Search 1D Array` | `1D array`, `element`, `start index (0)` | `index of element` |
| `Fract/Exp String To Number` | `string`, `offset`, `default (0 dbl)`, `use system decimal point (T)` | `offset past number`, `number` |
| `Sort 1D Array` | `array` | `sorted array` |
| `TDMS Advanced Open` | `file path`, `operation (0\3Aopen)`, `error in (no error)`, `disable buffering? (T)`, `enable asynchronous? (T)` | `tdms file out`, `sector size`, `error out` |
| `TDMS Write` | `tdms file`, `group name in (Untitled)`, `channel name(s) in (Untitled)`, `data`, `error in (no error)`, `data layout (0\3Adecimated)` | `tdms file out`, `group name out`, `channel name(s) out`, `error out` |
| `TDMS Advanced Close` | `tdms file`, `truncate file? (F)`, `error in (no error)`, `timeout (10 s)` | `file path out`, `error out` |
| `Start Asynchronous Call` | varies per instance (7 shapes) | `reference out`, `error out` |
| `TCP Read` | `connection ID`, `bytes to read`, `timeout ms (25000)`, `error in (no error)`, `mode (standard)` | `connection ID out`, `data out`, `error out` |
| `Byte Array To String` | `unsigned byte array` | `string` |
| `Not Equal To 0?` | `x` | `x != 0?` |
| `Close File` | `refnum`, `error in` | `path`, `error out` |
| `Enqueue Element At Opposite End` | `queue`, `element`, `timeout in ms (-1)`, `error in (no error)` | `queue out`, `timed out?`, `error out` |
| `Cosine` | `x` | `cos(x)` |
| `TDMS Get Properties` | `tdms file`, `group name`, `channel name`, `error in (no error)`, `property name`, `data type` | `found`, `property value`, `tdms file out`, `group name out`, `channel name out`, `error out` (13/14) |
| `TDMS Advanced Synchronous Write` | `tdms file`, `data`, `error in (no error)` | `tdms file out`, `error out` |
| `TDMS Advanced Synchronous Read` | `tdms file`, `error in (no error)`, `count (-1)`, `data type` | `read process finished?`, `tdms file out`, `data`, `error out` |
| `Open/Create/Replace File` | `file path (use dialog)`, `operation (0\3Aopen)`, `access (0\3Aread/write)`, `error in`, `prompt`, `disable buffering (F)` | `refnum out`, `cancelled`, `error out` |
| `To Lower Case` | `string` | `all lower case string` |
| `Two Button Dialog` | `message`, `T button name ("OK")`, `F button name ("Cancel")` | `T button?` |
| `Empty String/Path?` | `string/path` | `empty?` |
| `Round Toward -Infinity` | `x` | `floor(x)\3A largest int <= x` |
| `Join Numbers` | `hi`, `lo` | `(hi.lo)` |
| `Read from Text File` | `file (use dialog)`, `count`, `error in`, `prompt (Open existing file)` | `refnum out`, `text`, `cancelled`, `error out` |
| `Reverse 1D Array` | `array` | `reversed array` |
| `Greater Or Equal To 0?` | `x` | `x >= 0?` |
| `Less Or Equal?` | `x`, `y` | `x <= y?` |
| `Release Notifier` | `notifier`, `force destroy? (F)`, `error in (no error)` | `notifier name`, `last notification`, `error out` |
| `Open VI Object Reference` | `owner refnum`, `name/order`, `error in (no error)`, `vi object class` | `object refnum`, `error out` |
| `Python Node` | `session in`, `module path`, `function name`, `error in (no error)`, `return type`, `input parameter`, `input parameter` (9/11) | `session out`, `error out`, `return value`, `value`, `value` (9/11) |
| `Close Python Session` | `session in`, `error in` | `error out` |
| `String Subset` | `string`, `offset (0)`, `length (rest)` | `substring` |
| `Obtain Notifier` | `name (unnamed)`, `notification data type`, `create if not found? (T)`, `error in (no error)` | `notifier out`, `created new?`, `error out` |
| `Send Notification` | `notifier`, `notification`, `error in (no error)` | `notifier out`, `error out` |
| `Wait on Notification` | `notifier`, `ignore previous (F)`, `timeout in ms (-1)`, `error in (no error)` | `notifier out`, `notification`, `timed out?`, `error out` |
| `Merge Signals` | `input signal`, `input signal` (10/11) | `combined signal` |
| `Add with Error Terminals` | `x`, `y`, `error in (no error)` | `x+y`, `error out` |
| `Subtract with Error Terminals` | `x`, `y`, `error in (no error)` | `x-y`, `error out` |
| `Multiply with Error Terminals` | `x`, `y`, `error in (no error)` | `x*y`, `error out` |
| `Collection Size` (of a set or map) | `collection` | `size` |
| from dynamic data: `<Call target="DDT to Waveform.vi">` | `Dynamic Data Type`, `Channel` | `Waveform` |
| from dynamic data: `<Call target="DDT to 1D Dbl Automatic.vi">` | `Dynamic Data Type` | `Array` |
| to dynamic data: `<Call target="Scalar Dbl to DDT Now.vi">` | `Double` | `Dynamic Data Type` |
| `TCP Write` | `connection ID`, `data in`, `timeout ms (25000)`, `error in (no error)` | `connection ID out`, `bytes written`, `error out` |
| `To Long Integer` | `number` | `32bit integer` |
| `Seconds To Date/Time` | `time stamp (now)`, `to UTC (F)` | `date time rec` |
| `Write to Text File` | `file (use dialog)`, `text`, `error in`, `prompt (Choose or enter file path)` | `refnum out`, `cancelled`, `error out` |
| `Boolean To (0\2C1)` | `Boolean` | `0\2C 1` |
| `Get Queue Status` | `queue`, `return elements? (F)`, `error in (no error)` | `max queue size`, `queue name`, `elements`, `# elements in queue`, `queue out`, `# pending remove`, `# pending insert`, `error out` |
| `VISA Write` | `VISA resource name`, `write buffer`, `error in (no error)` | `VISA resource name out`, `return count`, `error out` |
| `To Time Stamp` | `number` | `Time Stamp` |
| `Call By Reference` | varies per instance (7 shapes) | varies per instance (7 shapes) |
| `To Unsigned Byte Integer` | `number` | `unsigned 8bit integer` |
| `String To Byte Array` | `string` | `unsigned byte array` |
| `Unflatten From JSON` | `JSON string`, `type and defaults`, `error in (no error)`, `path`, `enable LabVIEW extensions? (T)`, `default null elements? (F)`, `strict validation? (F)` | `value`, `error out` |
| `Insert Menu Items` | `menu reference`, `item names`, `item tags`, `error in (no error)`, `menu tag`, `after item` | `menu reference out`, `item tags out`, `error out` |
| `To Word Integer` | `number` | `16bit integer` |
| `Complex To Re/Im` | `x + iy` | `x`, `y` |
| `VISA Open` | `VISA resource name`, `duplicate session (F)`, `access mode`, `error in (no error)`, `timeout (0)` | `VISA resource name`, `error out` |
| `VISA Read` | `VISA resource name`, `byte count`, `error in (no error)` | `VISA resource name out`, `read buffer`, `return count`, `error out` |
| `Interpolate 1D Array` | `array of numbers or points`, `fractional index or x` | `y value` |
| `Build Matrix` | varies per instance (4 shapes) | `appended array` |
| `String To IP` | `name` | `net address` |
| `Path To String` | `path` | `string` |
| `Shared Variable` | `error in (no error)` (5/8) | varies per instance (6 shapes) |
| `TDMS List Contents` | `tdms file`, `group name`, `error in (no error)` | `tdms file out`, `group names`, `group/channel names`, `error out` (6/8) |
| `Re/Im To Complex` | `x`, `y` | `x + iy` |
| `Preserve Run-Time Class` | `object in`, `error in`, `target object` | `object out`, `error out` |
| `New VI` | `application refnum`, `template`, `vi type (standard vi)`, `error in (no error)`, `not connected`, `type specifier VI Refnum (for type only)`, `password` | `vi refnum`, `error out` |
| `TCP Open Connection` | `address`, `remote port or service name`, `timeout ms (60000)`, `error in (no error)`, `local port` | `connection ID`, `error out` |
| `Matrix Size` | `number of rows` | `number of columns`, `matrix` |
| `Split Number` | `x` | `hi(x)`, `lo(x)` |
| `Open Python Session` | `python version`, `python path`, `error in (no error)` | `session out`, `error out` |
| `Decimal String To Number` | `string`, `offset`, `default (0L)` | `offset past number`, `number` |
| `String To Path` | `string` | `path` |
| `Quit LabVIEW` | `quit? (T)` | — |
| `Constructor Node` | `error in (no error)` (4/6) | `new reference`, `error out` (4/6) |
| `Get Variant Attribute` | `Variant`, `name`, `default value (empty Variant)`, `error in` | `duplicate Variant`, `names`, `values`, `error out` (3/6) |
| `Flatten To XML` | `anything` | `xml string` |
| `Get Date/Time String` | `date format (0)`, `seconds (now)`, `want seconds? (F)` | `date string`, `time string` |
| `UDP Close` | `connection ID`, `error in (no error)` | `connection ID out`, `error out` |
| `Array Split / Replace Subarrays` | varies per instance (4 shapes) | varies per instance (4 shapes) |
| `Natural Logarithm` | `x` | `ln(x)` |
| `Complex To Polar` | `r * e^(i*theta)` | `r`, `theta` |
| `Call MATLAB Function` | varies per instance (4 shapes) | varies per instance (4 shapes) |
| `Array To Cluster` | `array` | `cluster` |
| `Swap Values` | `y`, `?(T)`, `x` | `y'`, `x'` |
| `Cluster To Array` | `cluster` | `array` |
| `Split 1D Array` | `array`, `index` | `first subarray`, `second subarray` |
| `Scan From String` | `input string`, `initial scan location`, `error in`, `default value 1`, `format string` (4/5) | `remaining string`, `offset past scan`, `error out`, `output 1` (4/5); further arguments are `default value N` / `output N` pairs, any number (refused on pylabview until 2026-12-24) |
| `Flatten To JSON` (no enum, not inside a cluster either: the VI is broken, "type is invalid") | `anything`, `error in (no error)`, `enable LabVIEW extensions? (T)` | `JSON string`, `error out` |
| `DataSocket Open` | `URL`, `mode`, `ms timeout (10000)`, `error in (no error)` | `connection id`, `error out` |
| `DataSocket Read` | `connection in`, `type (Variant)`, `ms timeout (10000)`, `error in (no error)`, `wait for updated value (T)` | `status`, `quality`, `timestamp`, `connection out`, `data`, `timed out`, `error out` |
| `DataSocket Close` | `connection id`, `ms timeout (0)`, `error in (no error)` | `timed out`, `error out` |
| `Delete Menu Items` | `menu reference`, `menu tag`, `items`, `error in (no error)` | `menu reference out`, `error out` |
| `Get File Size` | `file`, `error in` | `refnum out`, `size (in bytes)`, `error out` |
| `Read from Binary File` | `file (use dialog)`, `count`, `byte order (0\3Abig-endian\2C network order)`, `error in`, `prompt (Open existing file)`, `data type` | `refnum out`, `data`, `cancelled`, `error out` |
| `TDMS Configure Asynchronous Writes` | `tdms file`, `max asynchronous writes (4)`, `error in (no error)`, `pre-allocate? (F)`, `max write size`, `data type`, `timeout (5 s)` | `tdms file out`, `error out` |
| `TDMS Advanced Asynchronous Write` | `tdms file`, `data`, `error in (no error)` | `tdms file out`, `error out` |
| `Unflatten From XML` | `xml string`, `type`, `error in (no error)` | `value`, `error out` |
| `Power Of X` | `y`, `x` | `x^y` |
| `Power Of 2` | `x` | `2^x` |
| `IP To String` | `net address`, `dot notation? (F)` | `name` |
| `Array To Spreadsheet String` | `format string`, `array`, `delimiter (Tab)` | `spreadsheet string` |
| `Scan String For Tokens` | `input string`, `offset`, `operators (none)`, `delimiters (\\s\2C\\t\2C\\r\2C\\n)`, `allow empty tokens? (F)`, `use cached delim/oper data? (F)` | `string out`, `offset past token`, `token string`, `token index` |
| `Flush Queue` | `queue`, `error in (no error)` | `queue out`, `remaining elements`, `error out` |
| `Set Variant Attribute` | `Variant`, `name`, `value`, `error in` | `Variant out`, `replaced`, `error out` |
| `TCP Wait On Listener` | `listener ID in`, `resolve remote address (T)`, `timeout ms (wait forever\3A -1)`, `error in (no error)` | `connection ID`, `listener ID out`, `remote address`, `remote port`, `error out` |
| `TCP Create Listener` | `service name`, `port`, `timeout ms (25000)`, `error in (no error)`, `net address` | `listener ID`, `port`, `error out` |
| `Less Or Equal To 0?` | `x` | `x <= 0?` |
| `Write Single Element to Stream` | `endpoint in`, `data in`, `timeout ms (-1)`, `error in (no error)` | `endpoint out`, `timed out?`, `error out` |
| `Destroy Stream Endpoint` | `endpoint in`, `error in (no error)` | `error out` |
| `Flush Stream` | `endpoint in`, `wait condition`, `timeout in ms (-1)`, `error in (no error)` | `endpoint out`, `timed out?`, `error out` |
| `UDP Open` | `port`, `service name`, `timeout ms (25000)`, `error in (no error)`, `net address` | `connection ID`, `port`, `error out` |
| `UDP Read` | `connection ID`, `max size (548)`, `timeout ms (25000)`, `error in (no error)` | `address`, `port`, `connection ID out`, `data out`, `error out` |
| `UDP Write` | `connection ID`, `data in`, `timeout ms (25000)`, `error in (no error)`, `address`, `port or service name` | `connection ID out`, `error out` |
| `Round Toward +Infinity` | `x` | `ceil(x)\3A smallest int >= x` |
| `TDMS Reserve File Size` | `tdms file`, `reserve size`, `error in (no error)`, `append? (T)`, `data type` | `tdms file out`, `error out` |
| `TDMS Configure Asynchronous Reads` | `tdms file`, `number of buffers (4)`, `buffer size`, `error in (no error)`, `data type`, `timeout (5 s)` | `tdms file out`, `error out` |
| `TDMS Start Asynchronous Reads` | `tdms file`, `total count (-1)`, `error in (no error)`, `data type` | `tdms file out`, `error out` |
| `TDMS Advanced Asynchronous Read` | `tdms file`, `error in (no error)`, `data type` | `read process finished?`, `tdms file out`, `data`, `error out` |
| `TDMS In Memory Open` | `byte array or file path`, `error in (no error)` | `tdms file out`, `error out` |
| `TDMS In Memory Close` | `tdms file`, `error in (no error)`, `file path`, `overwrite (F)` | `error out` |
| `Polar To Complex` | `r`, `theta` | `r * e^(i*theta)` |
| `Open MATLAB Session` | `release name`, `error in (no error)` | `session out`, `error out` |
| `Set Waveform Attribute` | `waveform`, `name`, `value`, `error in` | `waveform out`, `replaced`, `error out` |
| `Variant Attribute Get / Replace` | `variant`, `attribute name` (2/4) | `attribute`, `found?` (2/4) |
| `Variant To / From Element` | `Variant`, `type` (2/4) | `data`, `error out` (2/4) |
| `Waveform Unbundle / Bundle Elements` | `waveform` (2/4) | `output waveform` (2/4) |
| `VI Library` | — | `path` |
| `Wait On Asynchronous Call` | `reference`, `error in (no error)` | `reference out`, `error out`, `X + Y` (2/3) |
| `Temporary Directory` | — | `path` |
| `Create Folder` | `path (use dialog)`, `error in`, `prompt (Create Folder)` | `created path`, `cancelled`, `error out` |
| `Look In Map` | `map`, `key`, `default value` | `key not found?`, `value` |
| `Insert Into Set` | `set in`, `element` | `set out`, `already included?` |
| `Register Event Callback` | `event callback refnum`, `error in (no error)`, `event source`, `VI Ref`, `Meter` (2/3) | `event callback refnum`, `error out` |
| `Automation Open` | `Automation Refnum`, `machine name`, `open new instance`, `error in (no error)` | `Automation Refnum`, `error out` |
| `Spreadsheet String To Array` | `format string`, `spreadsheet string`, `array type (2D Dbl)`, `delimiter (Tab)` | `array` |
| `Search/Split String` | `string`, `search string/char (-)`, `offset (0)` | `substring before match`, `match + rest of string`, `offset of match` |
| `Inverse Tangent (2 Input)` | `y`, `x` | `atan2(y\2Cx)` |
| `Bluetooth Read` | `connection ID`, `bytes to read`, `timeout ms (25000)`, `error in (no error)`, `mode (standard)` | `connection ID out`, `data out`, `error out` |
| `Bluetooth Write` | `connection ID`, `data in`, `timeout ms (25000)`, `error in (no error)` | `connection ID out`, `bytes written`, `error out` |
| `Write to Binary File` | `file (use dialog)`, `data`, `byte order (0\3Abig-endian\2C network order)`, `error in`, `prompt (Choose or enter file path)`, `prepend array or string size? (T)` | `refnum out`, `cancelled`, `error out` |
| `IrDA Read` | `connection ID`, `bytes to read`, `timeout ms (25000)`, `error in (no error)`, `mode (standard)` | `connection ID out`, `data out`, `error out` |
| `IrDA Write` | `connection ID`, `data in`, `timeout ms (25000)`, `error in (no error)` | `connection ID out`, `bytes written`, `error out` |
| `New TLS Configuration` | `load OS trusted CAs?`, `error in (no error)` | `TLS configuration out`, `error out` |
| `Make TLS Configuration Immutable` | `TLS configuration`, `error in (no error)` | `immutable TLS configuration`, `error out` |
| `Close TLS Configuration` | `TLS configuration`, `error in (no error)` | `error out` |
| `Sign` | `number` | `-1\2C 0\2C 1` |
| `TDMS Set Properties` | `tdms file`, `group name`, `channel name`, `error in (no error)`, `property names`, `property values` | `tdms file out`, `group name out`, `channel name out`, `error out` |
| `TDMS Set Next Read Position` | `tdms file`, `offset (0)`, `from (0\3A start)`, `error in (no error)`, `group name in`, `channel name in` | `tdms file out`, `error out` |
| `Build Cluster Array` | `component element`, `component element` (2/3) | `array of clusters` |
| `VISA Enable Event` | `VISA resource name`, `event type`, `mechanism (1\3A  VI_QUEUE)`, `error in (no error)` | `VISA resource name out`, `error out` |
| `Threshold 1D Array` | `array of numbers or points`, `threshold y`, `start index (0)` | `fractional index or x` |
| `Interleave 1D Arrays` | `array`, `array` | `interleaved array` |
| `Get Drag Drop Data` | `data name`, `type`, `error in (no error)` | `data`, `error out` |
| `To More Generic Class` | `reference`, `target class` | `generic class reference` |
| `Logarithm Base 10` | `x` | `log(x)` |
| `Insert Into Map` | `map in`, `key`, `value` | `map out`, `key already included?`, `value unchanged?` |
| `Remove From Map` | `map in`, `key` | `map out`, `key not found?`, `value` |
| `To Unsigned Word Integer` | `number` | `unsigned 16bit integer` |
| `Or Array Elements` | `Boolean array` | `logical OR` |
| `Not And` | `x`, `y` | `.not. (x .and. y)?` |
| `Create Network Stream Reader Endpoint` | `reader name`, `writer url`, `data type`, `error in (no error)`, `reader buffer size`, `timeout in ms (-1)`, `element allocation mode` | `reader endpoint`, `error out` |
| `Create Network Stream Writer Endpoint` | `writer name`, `reader url`, `data type`, `error in (no error)`, `writer buffer size`, `timeout in ms (-1)`, `element allocation mode` | `writer endpoint`, `error out` |
| `Read Single Element from Stream` | `endpoint in`, `timeout ms (-1)`, `error in (no error)` | `endpoint out`, `data out`, `timed out?`, `error out` |
| `Bluetooth Close Connection` | `connection ID`, `abort (F)`, `error in (no error)` | `connection ID out`, `error out` |
| `IrDA Close Connection` | `connection ID`, `abort (F)`, `error in (no error)` | `connection ID out`, `error out` |
| `Start TLS` | `TCP connection`, `immutable TLS configuration`, `server hostname`, `error in (no error)`, `timeout ms`, `server certificate validation` | `TLS connection`, `server certificate chain`, `error out` |
| `Search and Replace String` | `input string`, `search string`, `replace string`, `offset`, `error in`, `replace all?`, `case sensitive?` | `result string`, `number of replacements`, `offset past replacement`, `error out` |
| `Round To Nearest` | `number` | `nearest integer value` |
| `Current VI's Menubar` | — | `menu reference` |
| `Open/Create/Replace Datalog` | `datalog path (use dialog)`, `operation (0\3Aopen)`, `access (0\3Aread/write)`, `error in`, `prompt`, `record type` | `refnum out`, `cancelled`, `error out` |
| `TDMS Get Asynchronous Read Status` | `tdms file`, `error in (no error)` | `tdms file out`, `number of buffers available`, `all buffers full?`, `error out` |
| `TDMS Set Next Write Position` | `tdms file`, `offset (0)`, `from (0\3Astart)`, `error in (no error)`, `group name in`, `channel name in` | `tdms file out`, `error out` |
| `TDMS In Memory Read Bytes` | `tdms file`, `error in (no error)`, `offset (0)`, `byte count (-1\3A all)` | `tdms file out`, `data`, `error out` |
| `Sinc` | `x` | `sin(x)/x` |
| `VISA Disable Event` | `VISA resource name`, `event type (all enabled)`, `mechanism (1\3A  VI_QUEUE)`, `error in (no error)` | `VISA resource name out`, `error out` |
| `VISA Wait on Event` | `VISA resource name`, `event type (all enabled)`, `event  resource name (for class)`, `error in (no error)`, `timeout (0)` | `VISA resource name out`, `event type`, `event  resource name`, `error out` |
| `File Dialog` | `start path`, `default name`, `error in`, `prompt`, `button label`, `pattern (all files)`, `pattern label` | `selected path`, `exists`, `cancelled`, `error out` |
| `Decimate 1D Array` | `array` | `decimated array`, `decimated array` (1/2) |
| `Multiply Array Elements` | `numeric array` | `product` |
| `Script Node` | `error in` (1/2) | `2-D Array of Real`, `error out` (1/2) |
<!-- END generated: node terminals -->

On `Search and Replace String`, `TRUE` on `case sensitive?` IGNORES case and unwired or `FALSE` is case sensitive (run on LabVIEW 2026, 2026-12-24); the name is the one the export uses. Write it as `ignore case?`, which the composer takes for the same terminal.

### `New VI Object` needs `style` or `path` wired (issue #203)

LabVIEW breaks a `New VI Object` with NEITHER `style` nor `path` wired: "New VI Object: Contains
unwired or bad terminal". `style` (a uint32 style id) names the object to create, `path` a subVI
file to drop; one of the two is enough. The report read it as "`path` is required", because the
probe wired neither and a wired `path` fixed it. Measured 2026-12-11 on LabVIEW 2026 with the
report's own probe: broken as written; executable with a U32 constant on `style` and `path`
unwired; executable with an empty path on `path` and `style` unwired. Neither clearing the
donor's wired flags (term objFlags 0x8000) on the unwired inputs nor typing the unwired `style`
U32 instead of the donor's Variant made it executable, so the composer was left as it was. NI
does the same: each of the 19 `New VI Object` calls in `examples\Application Control\VI Scripting`
wires exactly one of the two, 17 `style`, 2 `path`. `lvai_check_aixml` refuses the document as
`newViObjectWithoutStyleOrPath` before it is composed.

### Terminal ORDER inside `inputs` is significant — `Bundle By Name` proves it

**Today the composer matches `Bundle By Name` inputs BY NAME, so the order no longer breaks a VI.
Write the fields first and `input cluster` last all the same - it is how LabVIEW's export writes
them, and a shipped script is held to it (below). The rest of this section is NI's converter's
(removed 2026-12-21), kept as the history of the rule.**

**Corrected 2026-08-09. This section previously claimed "`Bundle By Name` does not work" and
concluded that "a generated diagram cannot build a cluster". Both are wrong.** The node works.
What fails is one particular spelling of it, and the difference is the *order* the terminals are
listed in.

`input cluster` must come **after** the field terminals:

```xml
<!-- validates, generates, and re-exports unchanged -->
<Node _name="Bundle By Name" fields="code" inputs="code:11.value,input cluster:10.value" uid="20"/>

<!-- same nets, same names, cluster listed first: rejected -->
<Node _name="Bundle By Name" fields="code" inputs="input cluster:10.value,code:11.value" uid="20"/>
```

The rejection is the misleading part, because it complains about a **type** and never mentions
order:

```
Bundle By Name: Cluster is invalid or empty
Bundle By Name: Contains unwired or bad terminal
Cluster , a cluster of 0 elements, conflicts with cluster error out, a cluster of 3 elements.
The type of the sink is cluster of 0 elements.
```

Read literally that says the cluster arrived untyped, which is why the earlier reading concluded
the node was unusable. It is not a type problem: the *same* document with the two `inputs`
entries swapped answers `errorCode 0`.

Measured 2026-08-09 on LabVIEW 2026, four documents differing only in that order:

| Cluster source | `inputs` order | Result |
|---|---|---|
| `Control`, `cluster{bool.status,int32.code,string.source}` | `code`, then `input cluster` | **validates** |
| `Control`, same type | `input cluster`, then `code` | `Cluster is invalid or empty` |
| `Constant`, `cluster{int32.Module ID,bool.Power State,bool.Self Test Result}` | fields, then `input cluster` | **validates** |
| `Constant`, same type | `input cluster`, then fields | `Cluster is invalid or empty` |

**The pylabview composer matches these inputs BY NAME, so a document that breaks this rule
composes and runs; it was broken only on NI's converter.** Measured 2026-10-30: the DQMH 7.x event
wrapper listed `input cluster` first and its eleven fields in another order, built and scripted
events on pylabview, and through NI's converter came out `eBad` with exactly the messages above - every input
one field off, a 13-field typedef reported as "a cluster of 0 elements". **`ValidateAIXML`
accepted it**, and a probe holding the same 13-field constant alone converted clean, so neither
pointed at the cause; only an export of the broken VI did, its `inputs` shifted against `fields`.
`DqmhLayoutTests.Every_shipped_bundler_lists_its_inputs_in_field_order` checks every shipped
script now.

So the cluster `Constant` is fine too — the old text blamed it for the same reason it blamed the
node. The working document was then generated with `ConvertAIXMLToVI` and re-exported: LabVIEW
writes back `inputs="code:99.value,input cluster:43.value"`, fields first, byte-identical in shape
to what was authored.

**It does NOT apply to a `Call`.** Measured on the same day: a `Call` to
`Read Delimited Spreadsheet.vi` with all eight inputs and all six outputs deliberately scrambled
— `delimiter` first, `file path` last, outputs reversed — validates with `errorCode 0`. A Call's
terminals are resolved by name, so only the spelling matters. That is worth knowing because the
export's own order is neither the connector-pane order nor anything derivable: for that VI the
Call lists conIdx 0, 5, 7, 9, 11, 1, 12, 13. Do not try to reconstruct it — and do not fear
getting it wrong. `lvai_vi_terminals` prints a ready-to-paste Call for any VI - an installed one by its
NAME alone, as `lvai_palette_index` prints it (`FFT.vi`, `NI_AALPro.lvlib:FFT.vi`, `IMAQ Create`): the
answer says its file and its qualified target, found as a `Call` of that name is.

The order rule below is for **positional** nodes, `Bundle By Name` above all.

**The canonical order is whatever LabVIEW's own export writes**, and NI's shipping code shows it
directly. From `Device Under Test_Cloneable_DQMH.lvlib:DUT Status Updated.vi`, three fields and
the cluster last:

```xml
<Node _name="Bundle By Name" fields="Module ID,Power State,Self Test Result"
      inputs="Module ID:308.value,Power State:384.value,Self Test Result:356.value,input cluster:250.value"
      outputs="output cluster:494.output cluster" uid="494" uid_parent="root"/>
```

**Do not generalise §3's "document order carries no meaning" to this.** That rule is about the
order of *elements* in the file, which LabVIEW regroups on export. The order of terminals *inside*
an `inputs` attribute is a different thing and it is load-bearing for at least this node. Since
the failure disguises itself as a type error, the cheap habit is the same one §8 already
recommends for names: take the whole `inputs` string from an export of a VI that uses the node,
order included, rather than assembling it from a terminal list.

**The rule is not special to `Bundle By Name` — plain `Bundle` obeys it too**, and the corpus says
so without a single counter-example. Across 507 example exports, every `Bundle` lists its element
terminals first and `cluster` last, and every `Bundle By Name` lists its fields first and
`input cluster` last:

```
Bundle          inputs   element, element, cluster              28x   (the commonest shape)
Bundle          inputs   Plant Output, SP\3A, cluster            5x
Bundle By Name  inputs   Message, Message Data, input cluster    3x
Unbundle        inputs   cluster                                29x  (nothing to order)
Unbundle        outputs  element, element                       15x
```

Two details the table above also settles. `Bundle`'s cluster terminal is called **`cluster`**, not
`input cluster` — that is `Bundle By Name`'s spelling — and its output is `output cluster` in both.
And a plain `Bundle`'s element terminal is named `element` only when what is wired to it has no
label; where the wire carries a labelled signal the terminal takes that label (`Plant Output`,
`SP\3A`). So the shape is per instance, and it is one more reason to copy the whole `inputs`
string from an export rather than assemble it.

`Unbundle By Name` was never affected — it has one input, so there is no order to get wrong.
Neither is `Unbundle`, for the same reason; its *outputs* repeat `element` once per field.

**Consequence for design: a generated diagram CAN build a cluster.** The old advice to route
around clusters — prefer scalar-terminal siblings, e.g. `NI_AALBase.lvlib:Sine Wave.vi` over
`NI_MABase.lvlib:Sine Waveform.vi` with its `sampling info` cluster — is still a reasonable
simplification when a scalar sibling exists, but it is no longer a *necessity*, and a palette VI
must not be rejected merely for taking a cluster.

### Constants

`_name` is optional on `Constant` — anonymous constants are normal. Array literals are
written JSON-style in `value`, e.g. `type="array{double}" value="[1.5,2.5,3.5]"`.

**`_name` becomes the constant's block diagram LABEL, and that is the only handle anything has on
it afterwards** — measured 2026-08-29. Nothing else distinguishes two boolean constants on one
diagram: `{LV.Diagram} All Objects[]` order is not stable across VIs, so an index does not survive a
regeneration. So when a constant feeds a **subVI call**, name it after the terminal it feeds:

```xml
<Constant _name="Borkenkaefer" type="bool" value="false" uid="60"/>
```

That is what lets `lvai_bind_typedef_constants` find it later and re-point it at the typedef the
terminal expects — the repair for the coercion dots a placeholder-plus-retarget always leaves behind
on a typedef-carrying pane. `docs/typedef-constants.md`.

**"JSON-style" does not extend to quoting string elements — and getting this wrong frames an
innocent node.** A string array literal is split on commas and each element taken **literally**,
quote characters included:

| `type="array{string}" value=` | Elements produced |
|---|---|
| `[&quot;Zebra&quot;,&quot;apple&quot;]` | `"Zebra"`, `"apple"` — **five characters plus two quotes each** |
| `[Zebra,apple]` | `Zebra`, `apple` |

Measured, and it cost a redesign. A VI joining a sorted string array into lines produced
`"Apple"\n"Mango"\n…`, which was read as `Array To Spreadsheet String` quoting its fields
CSV-style — an entirely plausible story, since that node really does exist to build spreadsheet
text. The node was replaced with a `For Loop` + `Concatenate Strings` accumulator, and the output
came back **still quoted**. Only then was the test data itself the suspect. `Array To Spreadsheet
String` had been innocent throughout.

The lesson is about attribution, not about arrays: when a node's output is wrong, verify the
*input constant* before rewriting the node. There is no delimiter and no separator character
inside `value`'s element text — so an element containing a comma cannot be written this way at
all, and needs a `Build Array` of scalar constants instead.

**`\0A` in a `value` gives a real LF.** The escape table of §6 is documented against
`comment`/`description`/`inputs`, but it decodes in `value` too:
`<Constant type="string" value="\0A"/>` produced a genuine line feed — verified by running the VI
and reading the written file as bytes (31 bytes for five elements plus five LFs, no CR anywhere).
That is the portable way to get a line-ending constant onto a generated diagram.

### Class constant - the seed of a class wire

**A class constant is authored directly**, as NI's export spells it:

```xml
<Constant _name="Interface target" type="ref{UDClassInst}" value="" outputs="value:4210.value" uid="4210" uid_parent="root"/>
```

The type string does not name the class, so the composer takes it from where the wire goes:

1. the class terminal of a `Call` the constant feeds;
2. the class a class Property Node it feeds names (next section);
3. **the class terminal of the Call BEHIND A CAST** - the constant is the `target class` of a
   `To More Specific Class` (or the `target object` of a `Preserve Run-Time Class`) whose output
   feeds a Call. Loop tunnels, shift registers and a Case Structure's tunnels on the way are
   followed;
4. **`class=` on the constant**, when nothing downstream names it - a cast whose output is left
   unwired, an element of a `Bundle`. Either the qualified name (found near the VI or in the
   installation) or the `.lvclass` path, which wins over 1-3. **Prefer the path for a class of
   your own**: the name is looked for near the VI being written, and a class in a SIBLING folder
   is not found (measured 2026-11-27: `class="Nested Actor.lvclass"` on a constant in a member
   of `Parent Actor\` was refused, "no such .lvclass in the installation or near the VI"; the
   escaped absolute path composed). A VI one folder ABOVE the class found it by name:

```xml
<Constant _name="Interface target" type="ref{UDClassInst}" class="Probe Caller Interface.lvclass" value="" .../>
<Constant _name="Actor source" type="ref{UDClassInst}" class="Actor Framework.lvlib\3AActor.lvclass" value="" .../>
<Constant _name="Seed" type="ref{UDClassInst}" class="C:\5CProj\5CMotor\5CMotor.lvclass" value="" .../>
```

A constant nothing names is refused (`composerRefused`), and the refusal names both ways to name it.
3 and 4 exist since 2026-11-27: a problem report had a class constant as the target of a
`To More Specific Class` refused - "must feed a class terminal of a Call" - and fell back on the
`path` route below. Measured that day on LabVIEW 2026: the report's document (constant -> cast ->
interface method call) and a cast with an unwired output and `class=` on both constants compose
and read `execState 1`, the second through `lvai_generate_vi` in one call. `class=` is our
extension; NI's schema was closed, so NI's converter (removed 2026-12-21) was expected to refuse
the attribute (`Error -2628`; not measured). The reader writes the same fact
after `</VI>` as `<?lvmcp classes uid="…" names="…"?>`, which the composer honours too (measured
on the report's document the same day), so an export recomposes without `class=`.

**History - the `path` route of NI's converter (removed 2026-12-21)**, which could not author a
class constant: it was written as a `path` constant and swapped afterwards. The swap itself,
`lvai_swap_subvis constantsJson`, remains the way to turn a labelled `path` constant in an
EXISTING VI into a class constant. A
dynamic-dispatch input is required in practice (unwired, the caller is `Error 1003`), so a chain of
class calls - a method inside a loop, an accessor chain in a test - needs an object to start from.
Author it as a labelled `path` constant on the class input:

```xml
<Constant _name="Accumulator seed" type="path" uid="4290" value=""/>
```

then, after generating, `lvai_swap_subvis` with
`constantsJson=[{"label":"Accumulator seed","class":"C:\\...\\Accumulator.lvclass"}]` turns it into
the class constant (`{LV.Constant}` `Replace`). Until that swap `lvai_generate_vi` answers
`failedAtStep: execState` - expected, the path still feeds a class input - and the export reads
`type="ref{UDClassInst}"` afterwards. Put the seed on the LOOP's shift register (`Left inputs=`)
when the object travels across iterations, not inside the loop. Measured 2026-10-05 on three
cold builds of an acceptance VI calling a class method in a For Loop; a reader of this document
alone found nothing under "class constant" before then - the route lived only in `CLAUDE.md` and
the tool descriptions.

### Class property nodes - LVOOP properties

A class whose accessors were created with `makeAvailableThroughPropertyNodes` has `Property
Definition`s, and a Property Node on its wire reads and writes them (issue #153, measured
2026-11-24 by write-then-read):

```xml
<Constant _name="motor" type="ref{UDClassInst}" value="" uid="4203"/>
<Node _name="Property Node" type="{Motor.lvclass}" fields="write+Speed,write+Name" uid="4204"
      inputs="reference:4203.value,error in (no error):4202.value,Speed:4200.value,Name:4201.value"
      outputs="reference out:4204.ref,error out:4204.error out"/>
<Node _name="Property Node" type="{Motor.lvclass}" fields="read+Speed" uid="4205"
      inputs="reference:4204.ref,error in (no error):4204.error out"/>
```

- `type` names the class (`{Lib.lvlib:Motor.lvclass}` inside a library); NI's export writes
  `{UDClassInst}` and the class then comes from the wire into `reference`. A class constant needs
  no swap here: it takes its class from the node it feeds.
- A field is the property's name, with or without its folder (`Flow`, `Properties\3AFlow`); an
  unknown one is refused with the class's list of properties. A parent class's property works on
  a child's wire; a class in a library may be written with or without the library.
- Every value type an accessor carries works: all numerics, string, path, bool, timestamp, and
  enum, cluster and array typedefs (measured by writing and reading back each).
- The composer composes it; NI's converter (removed 2026-12-21) refused it (`Property Node with
  type=UDClassInst is not supported`, §9's error table). aixml-backends.md, "Class property nodes".

### Calling a plain palette VI: the terminals are its front-panel labels

For a primitive `Node` you look the terminal names up in the table above. For a `Call` there is no
table and there never can be one — the terminals are the **target VI's own control and indicator
names**, so every palette VI has its own set. Export the target and read them off:

```
ConvertVIToAIXML  "…\user.lib\_OpenG.lib\string\string.llb\1D Array to String__ogtk.vi"
```

comes back as `<VI _name="openg_string.lvlib:1D Array to String__ogtk.vi" …>` with
`Control _name="Array of Strings"`, `Control _name="delimiter (Tab)"` and
`Indicator _name="delimited string"`. Those three strings are the whole wiring contract, and the
root element's `_name` is the `target` — colon escaped:

```xml
<Call target="openg_string.lvlib\3A1D Array to String__ogtk.vi"
      inputs="Array of Strings:210.sorted array,delimiter (Tab):130.value"
      outputs="delimited string:220.delimited string" uid="220" uid_parent="root"/>
```

Validated, generated and ran on LabVIEW 2026. No `instance` — this VI is not polymorphic — and no
`adapt`, since its types are fixed.

Two things the export gives you for free. The `_name` is already the library-qualified form, so
there is nothing to assemble by hand. And the VI's `description` plus each terminal's
`description` come with it, which is the Context Help — for a palette *VI* that is the
documentation (§10), where a primitive gives you nothing but the terminal name.

Finding the file at all is the fiddly part: OpenG installs under `user.lib\_OpenG.lib\`, not
`vi.lib`, and the `.llb` in its path is a real directory here rather than a container. Search for
the VI by name across both roots rather than assuming either.

### Which inputs get a constant: the `required` ones, and only those

**Create a constant for an input the callee marks `required`. Leave `recommended` and `optional`
inputs unwired unless you have a real value for them** — an unwired input keeps the callee's own
default. `lvai_vi_terminals` prints the flag beside every terminal and names the required set
outright.

**The reason this needs saying is that validation cannot teach it.** AIXML enforces `required` and
says nothing at all about the rest, so *wire whatever the validator demands* behaves like a rule
and is not one: it is right only while every input you care about happens to be required. Measured
2026-08-29 — a second call to the same subVI was authored by mirroring the first call's wiring
without re-reading the flags; it was correct purely because the terminal was still `required`.
Changing that terminal to `recommended` produced no error and no warning anywhere, and the
mirrored constant became surplus.

A surplus constant is not harmless. On a typedef-carrying pane it also has to be typedef-bound
(§ `docs/typedef-constants.md`) and kept in step with the `.ctl` — so it is maintenance bought for
nothing.

**Re-read the flags rather than trusting a cached view of them.** They live on the callee's pane
and change when someone edits it. Note in particular that `lvai_placeholder_subvi` caches its stub
by a signature that includes `connection`, so a flag change does invalidate it — but a stub cached
by an older build of this server does not carry that in its key, and the symptom of a stale one is
an error blaming YOUR document: `required input 'X' is not wired`. `refresh` settles it.

### An omitted `connection` means REQUIRED — and on an OUTPUT that breaks every caller

**A `Control` or `Indicator` that has a `conIdx` and no `connection` attribute comes out
`required`.** Not "unspecified", not "whatever LabVIEW likes" — required, for an input and an
output alike. Measured 2026-09-04 on one three-terminal probe:

```xml
<Control   _name="with attr"   conIdx="0" connection="recommended" type="double" .../>
<Control   _name="no attr"     conIdx="1"                          type="double" .../>
<Indicator _name="out no attr" conIdx="2"                          type="double" .../>
```

`lvai_vi_terminals` on the generated VI reads them back as `recommended`, `required`, `required`.

**A required OUTPUT is never what anyone means, and the damage lands somewhere else.** LabVIEW
enforces the flag at the **call site**: a caller that leaves the terminal unwired is not executable,
`Error 1003`. The VI itself is perfect — it opens, it compiles, it runs, and its own export reads
correctly. Nothing between authoring and the caller sees it: `lvai_validate_aixml` answered
`errorCode 0`, `ConvertAIXMLToVI` wrote the file, `lvai_swap_subvis` verified `socketsLeft: 0` with
the right call targets, and `lvai_connector_pane` called the pane style-compliant.

It shipped that way in a generated class method whose `data` output was required, and the first
thing that noticed was a Caraya suite refusing to run at all — `7101, At least one test is not in a
executable state` — which reads as a broken test rather than a broken subject.

Since 2026-09-04 the toolchain covers it:

| where | what it does |
|---|---|
| `lvai_check_aixml` | `outputTerminalDefaultsToRequired`, a **warning** on an output; `inputTerminalDefaultsToRequired`, **info** on an input |
| `lvai_check_aixml fix:true`, and `lvai_generate_vi`'s repair step | writes `connection="recommended"` onto the output and reports the repair |
| an existing `.vi` | `{LV.ConnectorPane}` `SetWireRule(TermIdx, Rule)` — `TermIdx` is the `conIdx`, rule `2` is recommended, `4` is dynamic dispatch. See `docs/vi-server-reference.md` |

The input side is reported and **not** repaired: a required input is a legitimate choice and only
the author knows whether it was meant. Say which you mean rather than leaving the attribute off.

### `connection="dynamic"` is the fourth value, and it marks DYNAMIC DISPATCH

A class member's dispatch terminal carries `connection="dynamic"` where an ordinary terminal
carries one of the three wire rules. Counted 2026-09-04 by parsing the cached exports: **21
occurrences across 16 distinct VIs**, and the shape never varies —

| element | `type` | `conIdx` | count |
|---|---|---|---|
| `Control` | `ref{UDClassInst}` | 11 | 16 |
| `Indicator` | `ref{UDClassInst}` | 3 | 5 |

so it appears **only** on a class-typed terminal, never on an ordinary one. `{LV.ConnectorPane}`
`SetWireRule` writes the same thing as rule **4** (`docs/vi-server-reference.md`), which is what
`lvai_add_class_method` sets after retyping a pane.

**This is the reliable way to tell a dynamic member from a static one, and the obvious way is not.**
The intuitive route is `NI.ClassItem.IsStaticMethod` in the `.lvclass` — but that attribute is
**absent from every member NI's accessor wizard creates**, which is every accessor
`lvai_create_accessors` makes (`docs/lvclass-creation.md`, "dynamicDispatch reads null for all of
them"). A reader that trusts it concludes "not dynamic" for a class where everything is. The AIXML
export answers it for certain, one terminal at a time.

Two consequences for authoring:

- **Do not write `connection="dynamic"` by hand.** AIXML refuses a class-typed terminal outright
  (`Control with type=UDClassInst is not supported`), so the attribute can only be *read* back after
  the terminal has been retyped through `{LV.Control}` `Replace`. It is an export fact, not an
  authoring one.
- `lvai_check_aixml` leaves it alone. Its terminal check only fires where `connection` is **absent**,
  so a `dynamic` terminal is neither warned about nor repaired.

### An enum `value` must be an INDEX — a label is discarded, an overshoot is clamped

Both faults pass `ValidateAIXML` with `errorCode 0`, and neither is visible in the generated VI.
Measured 2026-09-04 by generating one probe with three constants on the same five-item enum and
exporting the VI straight back:

| authored | exported | what LabVIEW did |
|---|---|---|
| `value="1"` | `1` | correct — an index is an index |
| `value="open or create"` | **`0`** | the label was **discarded**; item 0 is what the diagram gets |
| `value="9"` (items 0..4) | **`4`** | **clamped** to the last item |

**What it costs in the field is a symptom pointing at the wrong thing.** A `TDMS Open` authored as
`value="open or create"` ran as `open`, so writing to a file that did not exist yet failed with
`Error 7, file not found` — which reads as a path problem. Nine nodes on the diagram, 2.5 minutes
to find.

`lvai_check_aixml` reports both (`enumValueIsALabel`, `enumValueOutOfRange`) and **repairs the
label case** to its index, so `lvai_generate_vi` fixes it in passing. The out-of-range case is
reported and left alone: an index the author typed is a number they meant, and clamping it here
would only hide what LabVIEW already does silently.

Two limits worth knowing. **A number is always read as an index**, even where a label happens to
look like one — `uint16{0,1,2}` is legal, and treating `value="1"` as the label `"1"` would break
the ordinary case to rescue an exotic one. And **the label list splits on commas**, so a label
containing one cannot be matched; that degrades safely to the un-repairable warning rather than to
a wrong repair.

A `Ring` is a different shape — labels in `items`/`values` beside a plain `type` — and is covered
by `ringValueNotInValues` instead. Neither check fires on the other's element.

### Polymorphic subVI calls

A `Call` to a **polymorphic** VI names the concrete instance in a separate attribute:

```xml
<Call adapt="true"
      instance="DAQmx Create Channel (AI-Voltage-Basic).vi"
      target="DAQmx Create Virtual Channel.vi"
      inputs="task in:,physical channels:100.value,minimum value:110.value,…"
      uid="200"/>
```

- `target` is the polymorphic VI, `instance` the selected member. Without `instance` the
  generator has no way to know which terminal set you mean.
- `adapt="true"` appears on calls whose type adapts to the wired data.
- The terminals in `inputs`/`outputs` are the **instance's**, not the polymorphic wrapper's.

Instance names follow LabVIEW's own convention and are worth copying from an export rather
than inventing — `DAQmx Read (Analog 1D DBL NChan 1Samp).vi`,
`DAQmx Read (Analog 1D Wfm NChan NSamp).vi`. A wrong instance name is reported by
`ValidateAIXML`, so it is cheap to check.

### Mode attributes change a node's output TYPE, and a mode alone is not enough

Some nodes carry boolean attributes for their right-click modes — `Read from Text File` has
`convertEol` and `readLines`. Setting one is not the whole story: **`readLines="true"` with
`count` unwired still returns a scalar `string`**, one line. The output only becomes
`array{string.String}` once `count` is wired, e.g. a `-1` constant for "the whole file":

```xml
<Constant _name="count" type="int32" uid="15" value="-1"/>
<Node _name="Read from Text File" convertEol="true" readLines="true"
      inputs="file (use dialog):10.value,count:15.value,error in:,prompt (Open existing file):" uid="20"/>
```

Wire the scalar form to an array indicator and `ValidateAIXML` says
`You have connected a scalar type to an array of that type ... The type of the source is string.`
— a precise message, but only if you are looking for a type problem rather than a mode problem.

`convertEol="true"` is the 0x2000000 bit of the node's `objFlags` (640 -> 33555072 on NI's
converter's build of a probe pair, 2026-11-01); the pylabview composer writes and reads it since then.

**Wiring alone can change an output's type.** `TDMS List Contents` with `group name` UNWIRED
answers `group names` as `array{string}` and `group/channel names` as the names of every group;
with `group name` WIRED (a string), `group names` becomes a single `string` - the group passed
through - and `group/channel names` holds that group's channel names. Wiring `group names` into
an `array{string}` indicator then breaks the VI ("source string, sink 1D array of string") on
NI's converter and the composer alike - measured on both backends, 2026-11-01. It was reported as
a composer defect by the PC AI DI TDMS cold build and is not one.

The lesson generalises: when a node has modes, copy a **variant that is in the state you want**
from an export. A single specimen of the node does not reveal the type consequences of its modes.
`Read from Text File` in read-lines mode also needs no refnum handling at all — hand it a path
and it opens and closes the file itself.

### The Formula Node

```xml
<Node _name="Formula Node" uid="4230" inputs="a:4200.value,b:4202.value"
      text="float64 r;\0Ar = int((a + b) * 100) / 100;"/>
```

The variables ARE the terminals: an input is a wired name, an output is read as `4230.r`. Declare every output, or it
is a double. LabVIEW knows these functions and no others (compiled 2026-12-25, LabVIEW 2026): `abs acos acosh asin
asinh atan atan2 atanh ceil cos cosh cot csc exp expm1 floor getexp getman int intrz ln lnp1 log log2 max min mod pow
rand rem sec sign sin sinc sinh sqrt tan tanh`. `int(x)` rounds to the nearest, a half to the even number (2.5 gives 2);
`intrz(x)` cuts towards zero. `rint`, `round` and `fabs` do not exist: the VI is written and `Undefined variable`.
Whole VI: skeleton `clean-key-and-round.xml`. A line drawn over 240 px is broken at a space when the VI is written, so an
export may show more lines than were written; a line with a comment or a quote stays whole (2027-01-01).

### Indexing a 2D array: the terminal you DISABLE is what selects a row or a column

`Index Array` and `Replace Array Subset` take `dimensions="2"`, and their terminal names change
with which dimension you leave unwired: the unwired one is prefixed **`disabled `**. This is the
whole mechanism — disabling a dimension is not a formality, it is what turns "one element" into
"one whole row" or "one whole column".

NI's `Replace Array Elements.vi` puts all three side by side and labels each with an indicator,
which makes it the specimen to copy:

```xml
<!-- one element: both indices wired -->
<Node _name="Replace Array Subset" dimensions="2"
      inputs="array:705.value,index (row):1367.value,index (col):1413.value,new element/subarray:1259.value" .../>
<!-- one ROW: the column is disabled -->
<Node _name="Replace Array Subset" dimensions="2"
      inputs="array:705.value,index (row):1367.value,disabled index (col):,new element/subarray:543.value" .../>
<!-- one COLUMN: the row is disabled -->
<Node _name="Replace Array Subset" dimensions="2"
      inputs="array:705.value,disabled index (row):,index (col):1413.value,new element/subarray:543.value" .../>
```

`Index Array` follows the same shape and returns `subarray` rather than `element` once a
dimension is disabled. **Terminal order still matters** (§8): row before column, always.

The reason this is worth a section rather than a table row: §8 lists `Index Array` as "varies per
instance (18 shapes)" and `aixml-node-gaps.tsv` has no row for it at all, so the names are not
discoverable from either. Nothing warns you — a wrong name is the ordinary
`Object terminal not found` error, but *guessing* `index (col)` when you meant to disable it
silently indexes an element instead of a column.

### Build Waveform: the field names, measured rather than assumed

§8's node table lists `Build Waveform` as "varies per instance (9 shapes)", which is honest and
useless — and a VI generator was measured guessing `t0` from LabVIEW convention because nothing
here said it. It happens to be right, so here it is as a measurement instead. Generated, then
re-exported by LabVIEW unchanged:

```xml
<Node _name="Build Waveform" fields="t0,dt,Y"
      inputs="waveform:,t0:54.Time Stamp,dt:53.s? t\3Af,Y:47.subarray"
      outputs="output waveform:55.output waveform" uid="55" uid_parent="root"/>
```

Three things the shape does not show:

- `fields` selects which terminals exist, and `inputs` then lists `waveform` **first** followed
  by one entry per field in the same order. Leave `waveform:` empty to build a new one.
- **`t0` is a Time Stamp, not a DBL, and there is no coercion.** Wire a double and validation
  says `the source is double, sink is Time Stamp`. Convert with `To Time Stamp` (`number` →
  `Time Stamp`).
- Reading the result back, a Time Stamp's four I32 words are ordered fraction-low, fraction-high,
  seconds-low, seconds-high — see `vi-server-reference.md`, or every `t0` looks like zero.

### Accumulating an array of waveforms across a loop: two traps

Continuous acquisition hands you one block of N channels per iteration, and the block has to be
accumulated or all but the last is lost. The obvious shape does not work, and the failure is silent
rather than an error.

**`Append Waveforms.vi` has no array instance.** `lvai_palette_index` returns exactly one candidate
(`Categories\Programming\_WaveForm\AnalogWDT.mnu`), and `lvai_vi_terminals` on
`vi.lib\Waveform\WDTOps.llb\Append Waveforms.vi` shows it is polymorphic with **7 instances, every
one of them scalar**: `waveform A`, `waveform B`, `error in (no error)` → `waveform out`,
`error out`. So an accumulator of type `array{doublewaveform}` cannot be appended in one `Call`.
The correct shape is an **inner For loop that auto-indexes the accumulator and the new block
together**, one channel per iteration, calling `instance="WDT Append Waveforms DBL.vi"`, with
`waveform out` auto-indexed back into an array. Rebuilding Y-array concatenation from primitives is
not needed and is the wrong instinct.

**The empty accumulator makes that loop run zero times.** Initialise the shift register with
`<Constant type="array{doublewaveform.Waveform}" value="[]"/>` — that type is accepted in `Constant`
position, measured — and iteration 0 indexes an empty array against an N-element block, so the inner
For loop runs `min(0, N) = 0` times and the accumulator stays empty **forever**. Nothing reports
this: it validates, it runs, and the output is an empty array that looks exactly like a device error.
Guard it with a seed case (`Empty Array?` → `Select`, or a Case on the accumulator's size) that takes
the first block as-is.

Worth a third frame while you are there. If a *late* read fails and hands the append an empty
block, the same zero-iteration arithmetic wipes everything already accumulated. A three-way
selector — seed / append / keep — returns the partial data instead, which is what a caller reading
`error out` alongside the waveforms will expect.

The symptom that led here: a generated DAQ-to-TDMS VI wired `DAQmx Read`'s `data` straight to the
output terminal, so four of five blocks were discarded. The user spotted it in the block diagram —
neither validation nor a run can see it, and on a station without a device the empty output is
indistinguishable from the expected `-200220`.

### Reading a CSV: three things about `Read Delimited Spreadsheet` worth not re-deriving

The polymorphic file reader is the standard answer to "load a CSV", and three of its behaviours
are the kind that get tested by hand every time because nobody wrote them down. All measured on
LabVIEW 2026 through the DBL instance:

- **The default `format` does not truncate on scan.** `format (%.3f)` left unwired reads six
  decimals back intact — `1.234567`, `-2.718281`, `3.141592` and `-0.000123` all survived
  exactly. The `%.3f` governs *writing*, not the precision of a read, so leave it unwired.
- **A trailing newline does not produce a ghost row.** An eight-data-line file yields
  `Dimsize 8`, a four-line file `Dimsize 4`. No trailing empty element to trim.
- **There is no header-skip option.** The header line scans to `0.0` like any unparseable text,
  so drop it by index — one `Array Subset` from index 1 per column.
- **Prefer DISABLING the row index over transposing.** This paragraph used to advise
  `transpose? = TRUE`, after which "row 0 is the whole first column and row 1 the whole second".
  That works, but only if the boolean constant feeding it is spelled `value="true"` —
  **lowercase** — and getting it wrong is silent. See §11, "The VI runs, reports no error, and
  computes the WRONG ANSWER": `value="TRUE"` reads as `false`, the file is then read untransposed,
  and "row 0" is the two-element header row rather than a column.

  Indexing the column directly avoids the boolean entirely, and is therefore the shape to copy:

  ```xml
  <Node _name="Index Array" dimensions="2"
        inputs="array:40.all rows,disabled index (row):,index (col):23.value"
        outputs="element:41.element" uid="41" uid_parent="root"/>
  ```

  Verified end to end on a nine-row two-column CSV with `transpose? (F)` left unwired: column 0
  gave the time series, column 1 the amplitudes, and after `Array Subset` from index 1 the
  waveform carried all eight samples with `dt = 0.1`.

  **This trap has now been sprung twice**, which is why the advice is inverted rather than merely
  annotated. The second run, 2026-08-13, saw `Y` with one element and `dt = 0`, concluded
  "transpose has no effect", and switched approach without recognising the boolean-literal cause
  that §11 already had in writing — a documented fact re-derived at the cost of a debugging round.
  The cross-reference above is the fix for that: the symptom is named here, where a CSV reader
  gets built, instead of only under the failure mode.

The dangerous one is not here but in §11: its `file path (dialog if empty)` input opens a modal
dialog on an empty path and blocks LabVIEW - every scripted call - until a human dismisses it.

### `lvai_check_aixml`: the pre-flight check, and where it is wired in

Built 2026-09-04 out of the negative-test matrix above. It covers ONLY the three faults
`ValidateAIXML` was measured to accept, needs no LabVIEW, and is pure text analysis:

| finding | severity | why |
|---|---|---|
| `danglingParent` — a `uid_parent` naming no element | **error** | LabVIEW silently reparents the element to the TOP-LEVEL diagram. A node meant to sit inside a For Loop ends up outside it, changing what the diagram does, with nothing reported at validate, convert or run |
| `duplicateUid` | warning | LabVIEW renumbers one of them silently, so the export stops matching the file. `uid="0"` is exempt - it asks for no number and was measured reusable |
| `ringValueNotInValues` | warning | accepted with `errorCode 0` |
| `enumValueIsALabel` — `value="open or create"` where the type lists that label | warning, **repaired** to the index | LabVIEW DISCARDS the label and writes `0`, `errorCode 0`. Repairable because a label names exactly one item |
| `enumValueOutOfRange` — an index past the last item | warning, not repaired | LabVIEW CLAMPS it — measured, 9 became 4 on a five-item enum. Which item was meant is not knowable |
| `outputTerminalDefaultsToRequired` | warning, **repaired** to `recommended` | an omitted `connection` means required, and a required output makes every caller `Error 1003` |
| `inputTerminalDefaultsToRequired` | **info only** | same cause, but a required input is a legitimate choice |
| `uidInReservedRange` | **info only** | the rule is measured AND incomplete: a three-object probe with `uid` 10 logs twelve entries, two shipped helpers with controls at 10 and 11 log none. A prompt to measure, never a defect claim |
| `notWellFormedXml`, `rootIsNotVI` | error | LabVIEW's parse failure arrives as `Error -2628 ... error parsing the document`, which reads as an AIXML fault rather than an unclosed tag - and is what a shell heredoc produces when it eats an escape |

**What it deliberately does NOT check:** terminal names, types, wiring, cycles, case completeness.
LabVIEW checks all of those and checks them well; a second implementation would become a source of
truth that drifts. The tool says so in its own clean answer, so "nothing found" cannot be read as
"this file is valid".

### Where it runs, and where it deliberately does not

| path | behaviour |
|---|---|
| `lvai_check_aixml` | the tool itself |
| `lvai_generate_vi` / `lvai_generate_vis` | **blocks** on an error, as `step: check`, before LabVIEW is asked. Consistent with that tool's existing contract of stopping at the first failure and naming it |
| `lvai_validate_aixml` | reports as `preCheck`, never blocks - `errorCode 0` there reads as "the file is fine", and for a dangling parent it is not |
| `lvai_convert_aixml_to_vi` | reports as `preCheck`. **The most valuable of the three**, because this is the documented convert-WITHOUT-validating route for a class method, so nothing else looks at the file at all |
| `lvai_placeholder_subvi`, `lvai_add_class_method`, `lvai_lunit_add_test_method` | inherit it - they go through the two methods above rather than composing directly |
| the seven `GenerateHelperAsync` callers (`RunTools`, `IconTools`, `PaneTools`, `ClassTools`, `CloseTools`, `DqmhTools`, `TypedefTools`) | **not wired, on purpose.** They generate this repository's OWN helpers from `scripts/*.xml` - files shipped with the build, never authored at run time, and measured silent. Checking them on every helper call is cost with no finding |

The answer is omitted entirely when a file is clean, so a passing call is not made noisier by a check
that found nothing.

### The repair, and the line it will not cross

`lvai_check_aixml` takes `fix:true`, and `lvai_generate_vi` repairs BEFORE asking LabVIEW and fails
only on what cannot be repaired. The line between the two is *do we know what the author meant*:

| fault | repaired? | why |
|---|---|---|
| a `uid` in the reserved range | **yes** - raised, and every `uid_parent` and `<?lvmcp ...?>` line naming it carried along (the lines since 2026-12-28: a class terminal with uid 11 lost its class) | the number is ours to choose and no wire refers to it |
| a duplicate `uid` **nothing is nested inside** | **yes** - one gets a free number | with no `uid_parent` pointing at it there is nothing to disambiguate |
| a duplicate `uid` something IS nested inside | no | two candidates carry the same number, so which one the child belongs to is unknowable; renumbering either would silently move it |
| a **dangling `uid_parent`** | **never** | we do not know which structure was meant, and putting the element on `root` is EXACTLY what LabVIEW already does silently. Repairing it that way would convert a reported fault into a hidden one |
| a Ring default outside its `values` | never | which value was intended is the author's intent; clamping to the first is a guess dressed as a fix |
| malformed XML, wrong root | never | nothing to repair against |

**A repair never touches a wire name.** Measured: a wire name is an arbitrary token, so `10.value`
keeps working after uid 10 becomes 4200. Rewriting nets as well would be extra risk for no gain.

**And it never edits your file.** `lvai_generate_vi` repairs into a copy under
`%TEMP%\LabVIEWMCP
epaired\` and generates from that, reporting each change as `step: repair` -
the same discipline `SymbolicUids` uses, because a surprise edit between an author and code
generation is worse than a reported fault. `lvai_check_aixml fix:true` is the explicit way to apply
them to the source, and it writes NOTHING when nothing was repairable, so a clean file is never
reformatted by a repair that turned out unnecessary.

### A FOURTH check, added 2026-09-04: the terminal wire rule

Not a uid problem and not one of the nine below — it came from a defect in the field rather than
from a probe sweep. A pane terminal with no `connection` attribute is `required`; on an output that
makes every caller non-executable. Full measurement above, under "An omitted `connection` means
REQUIRED". The output case is **repaired** (there is no intent to guess at: NI's style guide has no
required output), the input case is reported and left alone.

### The nine negative tests, run: SIX are caught, TWO pass silently, ONE lies about the cause

An outside reference proposed nine checks "a validator" should make, and separately a 21-step ordered
checklist. Both were answered by running one small VI per row against `ValidateAIXML`, 2026-09-03,
rather than by reasoning about them.

| the claim | what actually happens |
|---|---|
| duplicate `uid` -> error | **PASSES.** Never mentioned at any layer; the generator renumbers one silently |
| `uid_parent` resolves to nothing -> error | **PASSES.** `errorCode 0`, and see below |
| two outputs on one wire -> error | caught: `This wire connects more than one data source` |
| an input wire with no source -> error | caught: `Contains unwired or bad terminal` |
| wrong terminal name -> error | caught: `Object terminal not found for input: a:1.value on Add`, naming node and terminal |
| a Case `Out1` unsupplied in one frame -> error | caught: `Tunnel: Missing assignment to tunnel`, with the Use Default If Unwired hint |
| feedback without a shift register -> error | caught: `Is a member of a cycle` |
| a Ring `value` outside its `values` -> error | **PASSES.** `value="7"` against `values="[0,1]"`, `errorCode 0` |
| `value` incompatible with `type` -> error | caught, but as `Error 53: Unrecognized or unsupported ATTRIBUTE set in Control with UID 9010` for `type="double" value="hello"` — the cause is the literal, and the message says attribute |

**THE `uid_parent` ONE IS A SILENT MISPLACEMENT, not merely an unchecked field.** A node authored
with `uid_parent="7777"`, a uid present nowhere in the file, validated, generated, and **came back
from LabVIEW's own export as `uid_parent="root"`**. It landed on the top-level diagram. In the probe
that is harmless because the VI has no structure; for a node meant to sit INSIDE a For Loop it moves
the computation out of the loop, changes what the diagram does, and reports nothing at any stage. A
mistyped parent uid is therefore in the same family as this repository's other silent losses - it
survives validate, convert, a run, and only a re-export shows it.

**The two that pass are both IDENTITY checks**, which is the unlucky pattern: uid uniqueness and
parent resolvability are exactly what an author assumes a validator enforces, because they are
cheap and mechanical. They are the two it does not do.

**So the practical rule for authoring AIXML by hand or by tool:** validate catches wiring, terminal
names, structure completeness and cycles. It does NOT check that your uids are unique or that your
`uid_parent` exists. Check those yourself before generating - both are a few lines over the file and
need no LabVIEW - and re-export afterwards when a node was meant to be inside a structure.

### What `ValidateAIXML` ACTUALLY catches — a negative example, run rather than reasoned

An outside reference offered a deliberately broken VI with nine numbered defects and a table of what
"a validator" should reject. Running it against the real one, 2026-09-03, peeling one layer at a
time, is worth more than the table: it shows the ORDER of the gates and, more usefully, the ONE
defect that passes.

**The gates fire in this order**, each hiding the next:

| gate | what it said |
|---|---|
| 1. XML schema | `missing required attribute 'description'` — see §above; the outside model lists `description` as OPTIONAL on `<VI>` and it is REQUIRED |
| 2. terminal names | `Object terminal not found for input: a:1.value on Add` — three at once, naming node and terminal |
| 3. diagram semantics | six errors together: `This wire connects more than one data source`, `Contains unwired or bad terminal` (x2), `Wire connected to an undirected tunnel`, `N is not wired, and there are no indexing inputs`, `connected an input of For Loop to an Indicator` |

**THE ONE THAT IS NEVER MENTIONED IS THE DUPLICATE `uid`.** The file carries `uid="1"` on two
different controls and no gate says so, at any layer — consistent with the direct measurement in
`docs/labview-crash-signatures.md`: the generator silently renumbers one of them. So "duplicate uid"
is the outside table's first expected error and it is not an error at all. An author who trusts the
validator to enforce uniqueness gets a VI whose exported uids differ from the ones written, with
nothing reported.

**And the claim that a root wire may not enter a loop without a tunnel is too general.** §7 of this
document measured the opposite for the case that matters: a shift register's border crossing is
IMPLICIT, its initialiser comes straight from a root-level constant with no `In` tunnel, and adding
the explicit tunnel produces `Structure: Is a member of a cycle`. Both worked examples in that
outside reference put the initialising constant INSIDE the loop and both fail with exactly that
cycle error.

**The reusable lesson is about how to read a reference at all.** Two complete, confident examples
were offered; the positive one failed with nine errors (`Array Size` authored as a `Call` when it is
a primitive, a shift register initialised from an inner wire, a Case with no `Default`, four type
mismatches), and the negative one failed first on a rule its own schema had marked optional. Neither
was wrong out of carelessness — they are prose about a format rather than artefacts run through it.
**Check an outside reference by executing it. It costs one validate call per claim, and validate is
the cheap failure path this repository already relies on.**

### A WIRE NAME IS AN ARBITRARY TOKEN — `uid.terminal` is convention, not requirement

Measured 2026-09-03. A VI whose wire names are `banana.value` and `kaffee.x+1`, matching no `uid` in
the file, **validated and generated with `errorCode 0`** and added no DWarn:

```xml
<Control   _name="value"     outputs="value:banana.value" uid="9010" .../>
<Node      _name="Increment" inputs="x:banana.value" outputs="x+1:kaffee.x+1" uid="9020" .../>
<Indicator _name="result"    inputs="value:kaffee.x+1" uid="0" .../>
```

The only requirement is **referential consistency**: the token a producer writes is the token its
consumers read, and each token has exactly one producer. NI's own exports and every helper in
`scripts/` use `<uid>.<terminal>` — **2 598 of 2 598 wire references, 100 %** — which makes the two
look coupled when nothing couples them. The same thing shows in an outside reference's own worked
example, where an `Add` node with `uid="41"` produces the wire `39.x+y` and nothing objects.

**Why this matters for the uid renumbering:** it does not have to touch wire names at all. Changing
`uid="10"` to `uid="9010"` while the nets still say `10.value` is legal, because `10.value` is just a
string. The renumbering is therefore a change to ONE attribute per element, not a coordinated rewrite
of every net that mentions it — which is what made it look like a risky sweep across 39 files.
Keeping the two in step is still worth doing for readability; it is no longer a correctness
requirement, so it cannot silently break a helper.

### `FixedConst` is a BUILT-IN CONSTANT, not a fixed terminal — correcting this file

The element table above described `FixedConst` as a *"fixed terminal (e.g. loop iteration)"*. That is
wrong, and it was the file's only mention. Measured 2026-09-03 over 663 cached exports — every
`_name` that actually occurs:

| `_name` | count | what it is |
|---|---:|---|
| `0STR` | 55 | the empty string |
| `2PI` | 12 | 2 pi |
| `0PTH` | 8 | the empty path |
| `NREF` | 4 | not-a-refnum |
| `CRTN` | 4 | carriage return |
| `PI`, `EOL` | 3 each | pi; the platform end-of-line |
| `TAB`, `+INF` | 2 each | tab; positive infinity |
| `MEPS` | 1 | machine epsilon |

So it is the palette's **built-in constant** — the things on `Numeric > Math Constants` and
`String > String Constants` — carrying no `type` and no `value`, only a `_name` and one `value`
output:

```xml
<FixedConst _name="0STR" outputs="value:1133.value" uid="1133" uid_parent="137"/>
```

The practical consequence for authoring: an empty string or an empty path does NOT need a
`<Constant type="string" value=""/>`; `0STR` and `0PTH` exist and are what NI's own diagrams use. The
loop iteration terminal, which the old text confused this with, is the `count` attribute on the
`Structure` instead.

### Conditional tunnels: `cond=`, on 450 tunnels, and this file showed one without explaining it

`cond` appears on **450 tunnels across the corpus** — 291 on `Out`, 159 on `In` — against a single
unexplained example in this document. Two forms occur:

| form | count | |
|---|---:|---|
| `cond="true"` | 443 | the overwhelming majority |
| a wire or inline expression — `cond="973.value"`, `cond="529..not. x?"`, `cond="51.x > 0?"` | 7 | a condition computed on the diagram |

```xml
<Tunnel _id="Out1" cond="421..not. x?" inputs="value:365.value" mode="index" uid="383" uid_parent="358"/>
```

A conditional output tunnel adds an element only on the iterations where the condition holds, which
is how a loop filters while it collects — the idiom otherwise written with a Case structure inside
the loop.

**On the OUTPUT tunnel of a Case or Event Structure, `cond="true"` is "Use Default If Unwired" -
measured 2026-10-10.** This paragraph said "NOT established" until then, and both readings it
offered were wrong for that case. Three facts settle it: LabVIEW exports a case output tunnel whose
`selTun` carries objFlags `0x300801` with `cond="true"`, and one written by `ConvertAIXMLToVI` from
AIXML without `cond` as `0x801` with none; an integer case whose output tunnel is wired in ONE frame
only ran with `cond="true"` (`sel=1` gave the wired `3.5`, `sel=7` the default `0`); and the same
document without `cond` was broken - `Going from good to bad after compiling`. So a case output
tunnel left unwired in some frame needs `cond="true"`, and one wired in every frame may carry it or
not. On a LOOP tunnel the attribute is the conditional-tunnel filter above, which was not measured.
`experiments/aixml-without-grpc/tests/t89_case_default.xml` is the probe.

**How both of these were found.** A user brought an outside summary of the format and it named
constructs this file did not. Checking it cost one grep of the export cache per claim, and it found
one description that was wrong and one attribute used 450 times with no explanation. It also
disagreed with measurement on two points — it calls `uid` uniqueness a hard rule when the generator
silently repairs a duplicate, and it says `uid` is not used for wiring when the wire NAME embeds it.
An outside reference is worth checking against the corpus, in both directions.

### Ring and enum controls

A `Ring` carries its items and their numeric values as two parallel attributes:

```xml
<Control _name="Terminal Configuration" style="Ring" type="int32"
         items="default,RSE,NRSE,Differential,Pseudodifferential"
         values="[-1,10083,10078,10106,12529]"
         value="-1" uid="2154"/>
```

Note the difference from an enum, which encodes its labels inside the *type*
(`uint8{Label A,Label B}`, §5): a Ring keeps `type` plain and lists the labels separately,
because its values need not be consecutive.

A Case Structure frame for a value outside an enum's items ends LabVIEW on load (`Insane Case
Structure`), so the composer refuses it by name. Measured 2026-12-24.
An enum is a plain number to every maths, logic and conversion primitive (`Add` of two uint16 enums
is a uint16, may leave the items, and `%s` on it breaks the VI); only `Increment` and `Decrement`
stay the enum and WRAP at its ends. Measured 2026-12-24.

A comma INSIDE an item is `\2C` (`items="0504 0001h \2C comma"`) - never replace it with another
character. The composer keeps the item text and `values` as written, any character of the
station's code page included (since 2026-11-19; `docs/aixml-backends.md`, "Text in the
station's code page"). A ring value must fit 32 bits; a uint32 one may use all of them.

### A combo box: `style="Combo Box"`

NI's AIXML has no combo box: NI's export writes one as a plain `type="string"` control, and NI's
converter (removed 2026-12-21) built a plain string control from the spelling below, dropping the
items WITHOUT an error (measured 2026-11-19). The composer builds a real combo box from it, and
the reader writes it back the same way:

```xml
<Control _name="Abort Code" style="Combo Box" type="string"
         items="0503 0000h – Toggle bit not alternated.,0607 0010h – Data type does not match\2C length too high."
         value="0503 0000h – Toggle bit not alternated." outputs="value:4200.value" uid="4200" uid_parent="root"/>
```

- The type is `string`; `items` as in a ring, a comma inside an item `\2C`. The value is the
  TEXT, and free text is accepted as in any combo box.
- An Indicator takes the style too.
- `values` (Values Match Items off) is refused by name - the items are the values.
- A reference to it (`link=`, `VI Server Reference`) is `{LV.ComboBox}`, so `Strings []` can be
  read or written at run time - NI's Pulse Generation (178x Smart Camera).vi fills its combo
  boxes that way.

### An IMAQ Image that SHOWS the image: `style="Image Display"`

An IMAQ Image control or indicator, `type="ref{GenClassTagFlatten.IMAQImage.IMAQImage}"`, is by
default the plain refnum control - it shows the image's NAME, not its pixels. For NI Vision's
Image Display (zoom, ROI tools, overlays drawn by IMAQ Overlay ...) add the style:

```xml
<Indicator _name="Image" inputs="value:4203.Image Out" style="Image Display"
           type="ref{GenClassTagFlatten.IMAQImage.IMAQImage}" uid="4205" value=""/>
```

`Image Display (Classic)` and `Image Display (Silver)` are NI's other two looks. The composer
writes the plain refnum and `lvai_generate_vi` replaces it with NI's `.ctl` from
`vi.lib\vision\Image Display Controls.llb` (step `imageDisplay`), so it needs a running LabVIEW and
NI Vision Common. NI's export carries no style for the display; our reader writes this one. Draw
boxes and text into the image with the IMAQ Overlay VIs rather than a 2D Picture. Measured
2026-11-17, `t214_imaq_image_display`; docs/imaq-support.md.

### Labels on wires: the `wirelabel` trailer (pylabview)

`<?lvmcp wirelabel net="4202.r" text="rest of stack"?>` after `</VI>`: the label the wire of that net shows. The reader writes
one per shown label; keep the line when you edit, and change `net` when the edit renames the net (`docs/diagram-comments.md`).

### Uninitialized shift registers and feedback nodes: the `srtype` trailer (pylabview)

The functional-global pattern - a register or Feedback Node with nothing wired to its
initializer, whose next value is computed FROM its previous value - cannot be typed from its
wires: the type goes round in a cycle. Name it after `</VI>`:

```xml
<?lvmcp srtype uid="4211" type="int32"?>
```

`uid` is the `<ShiftReg>`'s or the Feedback Node's. A single register whose Right side is wired
from a typed net needs no hint. An Actor Framework build (request of 2026-11-28, point 8) read
"the composer cannot build uninitialised shift registers or feedback nodes" off an old docstring
and built initialised ones with an extra `Reset?` input instead. **Measured** 2026-11-29: an
uninitialized feedback node in a loop of three iterations (its previous value plus one) in a subVI
called twice in a row, the second call fed by the first: 3, then 6 - it keeps its value between
calls. Without the hint the composer refuses by name and says to write it.

Since 2026-12-24 a hinted Feedback Node waits for nothing: until then one whose previous value
entered a Case Structure that computed its next value - the usual functional global - was refused
as `case tunnel In1: no typed wire reaches it`, depending on the order of the elements. The reader
writes the hint for a Feedback Node too (it did for shift registers only).

### Timestamp literals (pylabview, 2026-11-29)

A `timestamp` Control, Constant, Indicator default or cluster element takes a VALUE - OUR
extension; NI's converter (removed 2026-12-21) discarded any value (measured 2026-09-15) and
wrote the empty timestamp. An Actor Framework build (request of 2026-11-28, point 7) carried time
as DBL seconds in every new typedef for want of it, and a round-trip test of a timestamp compared
empty with empty and passed.

| literal | means |
|---|---|
| `2026-11-29T12:34:56.5Z` | ISO 8601, UTC |
| `2026-11-29T13:34:56.5+01:00` | ISO 8601 with an offset |
| `2026-11-29T12:34:56.5` | no offset: read as UTC, never as local time |
| `3847000000.25` | LabVIEW seconds since 1904-01-01 00:00:00 UTC |
| (empty) | zero, LabVIEW's empty timestamp |

`value="[a,2026-11-29T12:34:56.5Z]"` works inside a cluster; a raw colon is fine in `value`.
Stored as LabVIEW flattens it: int64 whole seconds, uint64 fraction (2^-64), big-endian.
**Measured** on LabVIEW 2026: five composed timestamps - ISO, seconds, `+01:00`, a Control
default, a cluster element - read back converted to seconds as exactly
3878800496.5, 3847000000.25, 3878800496.5, 3029529600 and 86400. The reader writes a non-zero
timestamp back as ISO where whole microseconds reproduce its bytes, else as seconds (a clock
value), so a regenerated export keeps it. `lvai_check_aixml` answers `timestampValueDiscarded`
(warning) for a literal it cannot read, which the composer refuses by name.

`lvai_run_vi_and_read_values` takes the same literals as INPUTS and answers a timestamp as ISO
UTC (over ActiveX it crosses as a local DATE; measured: `+02:00` in summer time landed as 08:00
UTC, 3865737600 s). It read `01/01/2000 01:00:00` - local, culture-shaped - and refused every
timestamp input until that day.

### Waveform literals (pylabview, 2026-12-25)

An analog waveform (`doublewaveform`, `int16waveform`, ...) takes `value="[t0,dt,[Y,...]]"`, `t0` as
above: `[2025-06-01T12:00:00Z,0.001,[0,0.5,1.5]]`; empty is dt 1 and no samples. It works in a Control,
a Constant and an array of waveforms. OUR extension: NI's export writes every waveform empty, and so did
our reader, without a word - `Resampling a Waveform (single-shot).vi` lost the 25 samples it resamples -
while the composer refused a waveform constant. A waveform with attributes or an error has no literal.
**Measured** on LabVIEW 2026: t0, dt and Y of a constant, a control default, an empty constant and an
array element read back with Get Waveform Components.

### Error clusters on the panel: NI's palette controls (pylabview, 2026-12-07)

A `Control` or `Indicator` of type `cluster{bool.status,int32.code,string.source}`, with no `ctl=`
and no `style`, is composed as NI's own palette object: `vi.lib\errclust.llb\Error In 3D.ctl` for
a control and `Error Out 3D.ctl` for an indicator. Those are the palette's `error in (no error)`
and `error out`: `status` as the check-mark button, `code` showing its radix, `source` with a
scroll bar. The label stays what the AIXML names (`error in`). This is the user's rule of
2026-12-07. Nothing has to be written for it.

Until that day the composer built the cluster field by field from generic parts. The result was
the same type, with `status` as a slide switch on a control and an LED on an indicator, and the
three fields stacked in one column. Both controls are harvested whole
(`parts/fpdco__errClust__{ctl,ind}__Cluster.xml`, `harvest_parts.py` on the two `.ctl` files) and
keep NI's geometry. The composer reports them as `Control 'error in' <-
vi.lib/errclust.llb/Error In 3D.ctl`.

Measured on LabVIEW 2026:
- the VI is executable;
- an error passed through arrives as status true, code 42, source `here`;
- the rendered panel matches the palette's objects;
- in a project pinned to 21.0 the VI is saved as 21.0 and loads the same.

An error cluster INSIDE another cluster or an array keeps the generic parts.

### Call Library Function Node: declared (pylabview, 2026-12-07)

NI's AIXML has no attribute for a CLFN's library, function or parameters. A NEW node
is DECLARED with the facts the Import Shared Library wizard asks for, and the composer expands
them into LabVIEW's own object (issue #183):

```xml
<Node _name="Call Library Function Node" uid="4203" uid_parent="root"
      library="..\5Cvendor.dll" function="GetComputerNameA" callingConvention="stdcall" thread="any"
      inputs="error in (no error):4202.value,lpBuffer:4208.initialized array,nSize:4209.value"
      outputs="error out:4203.error out,success:4203.success,lpBuffer:4203.lpBuffer,nSize:4203.nSize">
  <Return name="success" type="int32"/>
  <Param name="lpBuffer" pass="arrayData" type="uint8"/>
  <Param name="nSize" pass="pointer" type="uint32"/>
</Node>
```

- `library`: a bare name (`kernel32.dll`) is found on the OS search path; a path is absolute or
  relative to the VI's FOLDER (`.\5Cx.dll` beside it, `..\5Cx.dll` one up). Write `\5C` for a backslash.
- `callingConvention`: `stdcall` (default; WINAPI) or `C`. `thread`: `ui` (default) or `any`.
- `<Return>`: `type="void"` (default) or a number; `name` defaults to `return type`. A void return
  has no terminal to wire.
- `<Param name= pass= type= const=>`, in C order. The terminals are named after `name`, input and
  output alike; `const="true"` is the wizard's Constant.

| `pass` | C side | LabVIEW terminal | `type` |
|---|---|---|---|
| `value` (default) | the number | the number | a numeric type |
| `pointer` | pointer to the number | the number | a numeric type |
| `cString` | `char *` | string | - |
| `stringHandle` | LabVIEW string handle | string | - |
| `arrayData` | array data pointer | array | the element (`uint8`) or the array (`array.2{double}`) |
| `arrayHandle` | LabVIEW array handle | array | the same |
| `adapt` | Adapt to Type | the type given | any AIXML type (cluster, Boolean, complex, ext) |

An output buffer is the caller's: preallocate it (`Initialize Array`, or the input string itself
for a string of the same length) and wire it into the parameter's input, as NI's examples do.
Anything else - a `<Param>` without a name, another `pass`, a non-numeric value or pointer - is
refused by name before anything is written.

Measured on LabVIEW 2026:
- for 54 of the 56 nodes in NI's `DLL Calling VIs` examples (every `pass` above, C, any thread),
  a declaration rebuilt from the node expands to the reader's payload: signature, terminal types,
  Constant flags, convention, thread and the library link. The other two differ only because NI
  gave the C parameter another name than its terminal;
- six declared VIs RAN with the right results: `ANSIdouble` (value + pointer), `ARRAYfloor1D`
  (array data pointers, a constant input), `CLUSTERSimple` (adapt to a cluster), `LVCStr` (C
  strings), `ARRAY2DHandle` (a 2D array handle) against `CLF_Example.dll` beside the VI, and
  `GetComputerNameA` (stdcall, UI thread, int32 return) in kernel32 on the search path. Probe:
  `C:\Temp\LVMCP_Issue183_20261207`.

Not measured: a `char *` return value (refused), string or array returns, 64-bit integers behind a
pointer in a 64-bit LabVIEW, the wizard's minimum-size and error-checking options. NI's converter
(removed 2026-12-21) refused the node. An EXISTING node keeps travelling as the reader's `<?lvmcp clfn?>`
after `</VI>` (`aixml-backends.md`).

### Express VI: keep the reader's line after `</VI>` (2026-12-27)

An Express VI's configuration is a VI inside its caller, so an export names it:
`<?lvmcp express uid="352" id="<hash>" from="<file that holds it>"?>`. **Leave that line in an edited
export.** Without it the Call is a new Express VI with the template's defaults, executable and with other
results; with the file gone the composer refuses by name.

### Python Node: marshalling options (pylabview, 2026-12-16)

The options of a Python Node's shortcut menu are attributes of the Node, each a list of arguments -
an `input parameter` by its number, counted from 1 in the order of `inputs`, or `return`:

```xml
<Node _name="Python Node" marshalNumPy="1,2" inputs="...,return type:5.v,input parameter:1.v,input parameter:2.v" .../>
<Node _name="Python Node" marshalNamedTuple="return,1" inputs="..." .../>
```

| Attribute | LabVIEW's option |
|---|---|
| `marshalNumPy` | Marshal to NumPy Array: a wired array arrives as an ndarray, not a `list`. NumPy must be installed in that Python, else error 1671 |
| `marshalNamedTuple` | on a parameter Marshal to Named Tuple: a wired cluster arrives with its fields as attributes (`v.i`), not as a `tuple`; on `return` Marshal from Named Tuple |

The reader writes them; until that day an export dropped them in silence (issue #245). A number
past the last parameter is refused. NI's format has neither attribute. `docs/aixml-backends.md`.

### Any custom control, and control palettes (Fuse, Silver, any folder): `ctl="..."` and `controlStyle`

A Control or Indicator may name a CUSTOM CONTROL file - also one that is NOT a typedef, such as
the Fuse Design System's `vi.lib\NXG_controls` (issue #139):

```xml
<Control _name="error in" ctl="vi.lib\5CNXG_controls\5CArrayMatrixCluster\5CError In NI_NXG.ctl"
         type="cluster{bool.status,int32.code,string.source}" value="[false,0,]" .../>
```

The path is absolute or relative to the LabVIEW folder (backslashes as `\5C`). **The
composer BUILDS a plain custom control from the `.ctl`'s own front-panel object** (since 2026-12-18,
issue #259; report `customControl`, step `customControlsComposed`): its colours, sizes, text
alignment and a cluster's field layout are the palette's, nothing of a classic control is left.
Label, type (a numeric of another representation, an enum's items), value, pane slot and wiring are
the AIXML's; a cluster or array only from a `.ctl` of exactly its type. What it cannot build so is
reported `customControlNotComposed` (step `leftToReplace`), composed
plain and REPLACED from the `.ctl` in LabVIEW (step `controlLook`) - the route of 2026-11-19, which
kept the classic control's colours and layout. `controlStyle` on `lvai_generate_vi` /
`lvai_generate_vis` maps every terminal by type and direction to a control of a PALETTE: `"fuse"`
(`nxg`, vi.lib\NXG_controls), `"silver"` (vi.lib\silver_ctls), or the PATH OF ANY FOLDER of `.ctl`
files (absolute, or relative to the LabVIEW folder, vi.lib or user.lib - a vendor palette or one's
own: its files are read for type, object class and direction, `ctl_catalogue.py`, cached);
`"modern"`/`"default"` is LabVIEW's own; `"system"` and `"classic"` are refused (built-in objects,
no `.ctl`). `lvai_replace_controls` takes the same styles for a VI that exists - built in the file from each `.ctl`
since 2026-12-18, Replace only for what that route refuses (docs/custom-controls.md). Measured 2026-11-19 on
LabVIEW 2026: `{LV.Control} Replace` keeps label, data type (an int32 stays I32 against the NXG
numeric, a DBL), direction, pane slot, enum items, latch and default value, and the NXG colours
arrive in the saved panel - EXCEPT for arrays, whose element comes from the `.ctl`
(`array{int32}` became `array{double}`). So arrays and clusters of "fuse" and "silver" are BUILT by the
composer since 2026-12-24 (issue #295): the palette's empty shell, filled with the palette's own
controls, nested too; the attribute `paletteParts` the server writes beside `ctl=` names them and is
nothing to author. A 2D array and a field the palette has no control for keep LabVIEW's look and are
listed under `skipped`. The Replace step checks
every replaced control's type before and after and refuses a change (`typeKept: false`).
docs/custom-controls.md.

**A TYPEDEF `.ctl` makes it a typedef INSTANCE, bound** - and a `<Constant>` takes `ctl=` too
(since 2026-11-29; replaced on the diagram by its label with `scripts/lvbd_replace_constant.xml`,
`{LV.Constant} Replace`; at any depth since 2026-12-16 - one inside a loop or a frame answered 1055
and stayed without its typedef until then). This is the AIXML way to place a typedef control, indicator or constant -
an Actor Framework build (request of 2026-11-28) had concluded "AIXML cannot place a typedef
instance" and carried 43 panes inline. Measured on LabVIEW 2026, read back with `pylv_extract`:

```xml
<Control _name="Mode" ctl="C:\5CTemp\5Ctd\5CShared\5CMode.ctl" type="uint16{Off,Slow,Fast}" value="1" .../>
<Constant _name="config element" ctl="C:\5CTemp\5Ctd\5CTypes\5CConfig.ctl"
          type="cluster{double.Gain,string.Name}" value="[3,c]" .../>
<Node _name="Obtain Queue" inputs="element data type:4202.value,..." .../>
```

- each instance has its `TDCC` link in the file, a library's typedef under its qualified name
  (`Shared.lvlib`, `Mode.ctl`);
- the constant KEEPS its value (`[3,c]` came out of the queue) and its wire;
- a queue obtained from that constant carries the typedef as its element type.

Author the plain type of the typedef in `type` and the default in `value` as for any terminal; give
every `ctl=` constant a label of its own (it is found by label). A refnum TERMINAL whose element is a
typedef (a subVI taking such a queue) needs a `.ctl` of that refnum type, which no tool makes yet.

**THE COMPOSER BINDS IT IN THE FILE** (since 2026-12-05; until then every `ctl=` was
stripped and replaced through LabVIEW, a LabVIEW save that a project pinned to an older LabVIEW
skipped, so the VI came out unbound there). `lvai_generate_vi` keeps a scalar's `ctl=` as the
resolved absolute path. The composer writes what LabVIEW's own binding writes, read off a VI that
LabVIEW bound itself (Use Config.vi, Replace'd from Config.ctl and saved):

- the control's fPDCO (a constant's bDConstDCO) is typed with the TypeDef: `TypeDef{<inner type,
  labelled as the instance, Nested>}` + `Label "Config.ctl"`;
- its record becomes a HOLDER, `ddo class="typeDef"`, typed the same way. Its parts are the old
  label (masterPart 8010), on the diagram a glyph cosm (partID 120), the BODY, and the old annex
  (rsrcID 3403 on the panel, 3411 on the diagram). A string's or path's `annexDDOFlag` stays on the
  body's annex only: until 2026-12-24 the holder's kept a copy, and LabVIEW logged `Insane Annex
  {flags} (0x1000): owner=Type Definition` for each at every load (none of NI's own has it there);
- the BODY is the old record. It gets partID 8010, the inner type WITHOUT its label, a blank label
  of its own, and `savedSize` = minus the holder's top-left. On the panel its parts sit below the
  holder's label. Since 2026-12-06 `savedSize` is written only where the body had one or is a
  cluster: LabVIEW writes none on a scalar body, on the diagram (Gain.ctl) or on the panel. The
  holder takes the old record's place among its siblings, after typeDesc and dsw, as LabVIEW
  keeps it. Both were measured for the file bind of an existing VI (`docs/typedef-constants.md`
  §3c), which uses this code;
- `TDCC` in LIfp and LIbd names the `.ctl` and the holders' uids (LinkOffsetList), and `VICC` in
  LIvi names the `.ctl` with its TypeDef.

The report says `typedefBound control|<label>|<path>` (or `constant|...`). `lvai_generate_vi`
drops those from `controlLook` and answers a `typedefsBound` step. No LabVIEW save is needed, so a
pinned save version keeps its binding: generated into a 20.0 project, the VI came out a LabVIEW 2020
file with both TDCC links and no `saveVersionCheck`. The composed probe loaded executable in LabVIEW
2026 and ran (`[3.5,hello]` through `Config in` to `Config out`). LabVIEW also saved it (layout,
LabVIEW route) and kept all three holders and every link.

Composed plain and left to LabVIEW's Replace, named as `typedefNotBound control|<label>|<why>`:
- a `.ctl` that is no typedef (an NXG custom control);
- a typedef holding a typedef the composer cannot bind with it: one inside a refnum that has no data object,
  one whose file is missing. (An ARRAY typedef inside is bound since 2026-12-25. A typedef owned by a library,
  one holding a library's typedef, and one whose copy of an inner typedef is older than that file were
  left to Replace until issue #301; they are bound now, linked by the qualified name.)
- a `.ctl` that is itself an ARRAY typedef, named by `ctl=` (`arrayctl=` names it, below);
- a control with a style or class of its own;
- a type that is not the terminal's.

Until 2026-12-25 every nested typedef and every array was on that list; both are bound in the file now
(`docs/typedef-constants.md` §3e).

Not measured: a STRICT typedef. Its body is the composer's look, not the `.ctl`'s.

**A typedef INSIDE a plain cluster, array or refnum is `ctlInside="<place>=<.ctl path>"`** (2026-12-28, issue #322) on a
Control, Indicator or Constant, several separated by `|`. The place is the field's path: `Mode`, `Inner.Mode`, `[]` for an
array's element (`[].Inner.Mode`), `{}` for what a queue, notifier or user event holds (`{}.Mode`). The reader writes it,
the composer binds it in the file; a place the type does not have is refused by name. On a Call By Reference it binds
inside the pane `type=` spells.

**A typedef of the WHOLE ARRAY is `arrayctl="<.ctl path>"`** (2026-12-25) on a Control, Indicator or Constant, instead
of `ctl=`; the composer binds it in the file or refuses.

**On an ARRAY Control or Indicator, `ctl=` names the ELEMENT's typedef** (since 2026-11-30): the
array's element is replaced (`{LV.Array}` `Array Element` -> `{LV.Control}` `Replace`,
`scripts/lvai_replace_array_element.xml`), so `array{cluster{...}}` with `ctl=".../Sample.ctl"`
becomes an array of the bound `Sample.ctl`. Until that day the WHOLE array control was replaced from
the element typedef: the week test's `Process Samples.vi` came out with the scalar cluster on its
pane, `execState 0` ("You have connected two terminals of different types"), and
`lvai_generate_vi` answered `ok: true` because `executable` was read before the replace. Now any
replace that changes a terminal's type (`typeKept: false`) fails the call at `failedAtStep:
controlLook` with the state read again (`execStateAfterControlLook`). An ARRAY CONSTANT with `ctl=`
is bound by the composer too (2026-12-25; until then it was refused before anything was written). One
the composer cannot bind has no other route: it stays a plain copy, named under
`arrayConstantsNotBound` of the `controlLook` step.

A control replaced this way comes back from the reader with LabVIEW's own heap uid (`uid="99"`
for `Reading` in the fix test of 2026-11-30), not the AIXML's. Measured harmless: that export
regenerated with `uid="99"` left LabVIEW's log untouched (no `non-reserved UID` DWarn), and the
VI was executable. 99 lies above the check's measured reserved floor (42), so nothing renumbers it.

### A waveform indicator is not a graph, and a wrong `style` is dropped in silence

`type="doublewaveform"` alone produces the **cluster** display — t0, dt and the Y array as
three fields. To get a Waveform Graph the indicator needs `style="graph21703"`:

```xml
<Indicator _name="waveform" style="graph21703" type="doublewaveform"
           inputs="value:61.output waveform" uid="80" value="[0,0,[]]"/>
```

**An empty waveform-array CONSTANT is legal, and it is how you type an accumulator.**
`<Constant type="array{doublewaveform.Waveform}" value="[]"/>` validates and generates, so a shift
register collecting waveforms can be initialised from it rather than left uninitialised — measured
while regenerating `DaqReadAndTDMS.vi`, where the accumulator carries the read blocks out of the
loop. Note the element name inside the braces: `doublewaveform.Waveform`, not bare
`doublewaveform`.

**The token is an internal identifier, not a name, and nothing tells you when you get it
wrong.** `WaveformGraph`, `Waveform Graph` and `Graph` are all plausible, all wrong, and all
fail without a word: `ValidateAIXML` returns `errorCode 0` for every one of them, generation
succeeds, and the VI comes back with a cluster on the panel. Measured in one round trip — five
indicators of the same type, four spellings plus a control:

| written | survives the round trip? |
|---|---|
| `style="WaveformGraph"` | no — attribute absent on export |
| `style="Waveform Graph"` | no — attribute absent on export |
| `style="Graph"` | no — attribute absent on export |
| `style="graph21703"` | **yes** |
| no `style` at all | (baseline: cluster display) |

The symptom to recognise: you asked for a graph, validation was clean, the VI generated, and
the panel shows a cluster. There is no error to search for — the only evidence is the missing
attribute in a re-export, so **export the VI you just generated and grep for `style=`**.

`graph21703` is not invented here: it is what LabVIEW itself writes when exporting a VI that
has a Waveform Graph on it — NI's own `Feedback Node with Graph` example exports it twice. That
is also how to re-derive it after a LabVIEW upgrade, and how to find the token for any other
front-panel style: **drop the control by hand, export the VI, read the attribute.** Whether the
`21703` suffix is stable across LabVIEW versions has not been measured; it was taken on
LabVIEW 2026.

Charts and XY graphs are untested — do not assume the token generalises. The style vocabulary
confirmed so far is small: `latched` (boolean), `Ring` (§ above), `graph21703` - plus, on
pylabview, the five other mechanical actions of a boolean (§9, "Mechanical action").

## 9. What the generator accepts

### Measured over the shipping examples, not over a hand-picked few

`LabVIEWMCP --corpus` exports every VI in a tree and hands each export straight back to
`ValidateAIXML`; `scripts/aixml_corpus_report.py` mines the exports afterwards. That is the
standing way to re-derive this section after a LabVIEW or addon update, and it replaces the
13-VI corpus the rest of this document was built on. Run it before trusting anything below.

The full run over LabVIEW 2026: **1687 VIs, 1679 exported, 627 round-tripped — 37 %.**

Two numbers frame everything else:

- **8 VIs could not be exported; 1052 exported and then failed to validate.** Reading a VI out is
  close to always possible; reading it *back in* is where the gaps are. So a construct being
  visible in an export is no evidence at all that it can be generated.
- **377 distinct node kinds, 313 of them not named anywhere in this document.** The terminal table
  in §8 is a small fraction of the vocabulary NI actually uses. `undocumented.tsv` from the report
  is the working gap list, most frequent first — `Static VI Reference`, `Build Path`,
  `New VI Object`, `To More Specific Class`, `Open VI Object Reference`, `Format Into String`,
  `Feedback Node`, `In Range and Coerce` were the first eight. That list is checked in as
  [`docs/aixml-node-gaps.tsv`](aixml-node-gaps.tsv), with each node's commonest ordered `inputs`
  and `outputs` beside it, so a node absent from §8 still has a spelling to copy. Regenerate it
  rather than editing it.

Every failure, classified once each:

| Cause | Count | Reading |
|---|---|---|
| **`Error 53`** — a `Call` to a project- or library-local subVI | **737** | the documented boundary below. Expected, and it dominates everything else: two thirds of NI's examples call their own subVIs |
| `Error 1 … An input parameter is invalid`, no further detail | 146 | the generator refuses the document and does not say why. Unexplained |
| `Event Data Node` / `no events defined` | 54 | the event registration is lost — see below |
| other validation errors (type mismatches, unwired terminals on `Array Index / Replace Elements`, `Feedback Node`, `Global Variable`, …) | 51 | one-offs, each worth reading on its own |
| `Static VI Reference 'X': SubVI is missing` | 31 | a static VI reference does not survive the trip |
| `Property Node` / `Invoke Node` / `Constructor Node`: invalid property or method | 23 | the VI Server name is not rebound |
| excluded: the project targets `RT Generic` | 8 | not attempted; out of scope for a plain LabVIEW |
| LabVIEW unavailable or too slow | 6 | see §"What the sweep has to survive" in the README |
| `Error -2628` — missing required attribute | 4 | a malformed document |

**The headline is that `Error 53` is not a defect and everything else is small.** Excluding it,
1687 VIs produce 315 real round-trip failures — so the format handles NI's own code far better
than the 37 % headline suggests, and the single biggest constraint on generating LabVIEW code
remains the one already known: a generated VI cannot call your own subVIs.

The event-structure row is worth spelling out, because §7 lists event structures as working and
that is only half true. Of 160 exports containing an `Event Structure`, 87 fail for reasons that
have nothing to do with events (`Error 53`, mostly), and of the 73 that do return a verdict on the
event structure itself:

| Frame kind | passes | fails |
|---|---|---|
| **static** — a control's event, `selector=" &quot;Exported VI&quot;\3A Value Change "` | 12 | **48** |
| **dynamic** — a user event through a registration terminal | 9 | 4 |

**The static frames are the fragile ones**, which is the reverse of the obvious guess. The selector
comes back intact, spaces and all, and the generator still reports `Event Structure: One or more
event cases have no events defined` with an `Event Data Node: Cluster is invalid or empty` behind
it. The plausible reading is that a static frame names its control as *text* and the generator
never rebinds it, while a dynamic frame's event arrives structurally through the wire from
`Register For Events` — but that is inference, and only the counts above are measured.

Practical consequence: before planning any edit to a VI with a front-panel event structure,
validate the **untouched** export. Four in five of NI's own do not come back.

Structure kinds over the whole corpus: `Case Structure`, `While Loop`, `For Loop`,
`Event Structure`, `In Place Element Structure`, `Flat Sequence Frame`, `Stacked Sequence
Structure`. The In Place Element Structure is the one to know about beyond §7 — it is how NI
modifies a cluster or array element without a copy, and its border node is
`Unbundle / Bundle Elements` (§8). On a data value reference the border pair is
`Data Value Reference Read / Write Element`, every terminal `value`, by position:

```xml
<Structure _name="In Place Element Structure" uid="4300" uid_parent="root">
  <Node _name="Data Value Reference Read / Write Element" inputs="value:4210.data value reference" outputs="value:4310.value,value:" uid="4310" uid_parent="4300"/>
  <Node _name="Add" inputs="x:4310.value,y:4305.value" outputs="x+y:4320.x+y" uid="4320" uid_parent="4300"/>
  <Node _id="4310" _name="Data Value Reference Read / Write Element" inputs="value:4320.x+y" outputs="value:4330.value,value:4330.error" uid="4330" uid_parent="4300"/>
  ...
</Structure>
```

The left half's second output is its error, INSIDE the structure; the right half's outputs are
the reference and its error, outside. Composed and run on pylabview (2026-12-02).

### The original 13-VI corpus

Round-trip validation (`ValidateAIXML`) of the 13-VI corpus: **11 passed, 2 failed.** All
failures share one cause.

**Works:** every primitive `Node` seen (arithmetic, comparison, array, cluster, queue,
notifier, user-event, property node, local variable, `Merge Errors`, `Wait (ms)`,
`Variant To Data`), all four structure kinds, shift registers, nested cases, event
structures, all type constructs above, `FreeLabel`.

**Fails:** a `Call` whose `target` is a **project- or library-local subVI**:

```
Error 53 ... Manager call not supported.
Errors:
Unsupported SubVI: MyLib.lvlib:Helper.vi
Object terminal not found for input: parameter 0:4971.value on Call
```

The second line is a knock-on effect: an unresolvable target has no terminals, so its
wires fail too. Express VIs (`Ex_Inst_*.vi`) fail the same way.

**The boundary is palette-reachability, not library membership — now isolated.** The trick is
that the error message itself discriminates: `Unsupported SubVI` means the target was never
resolved, while `Object terminal not found` means it *was* resolved and only the terminal name
was wrong. Feeding a deliberately bogus terminal name therefore probes resolution alone:

| `Call target=` | Result | Reading |
|---|---|---|
| `General Error Handler.vi` (vi.lib, on the palette) | `Object terminal not found for input: bogusTerminalName` | **resolved** |
| `ScratchEdit.vi` (a plain `.vi` on disk, in no library) | `Unsupported SubVI: ScratchEdit.vi` | **not resolved** |
| an absolute path, `C\3A\5CTemp\5C…\5CX.vi` | `Unsupported SubVI: C:\Temp\…\X.vi` | **not resolved** |
| `<Module>.lvlib:X.vi`, a **project** library loaded in the IDE | `Unsupported SubVI: <Module>.lvlib:X.vi` | **not resolved** |
| `openg_array.lvlib:Filter 1D Array__ogtk.vi`, a **palette** library | validated, generated and ran | **resolved** |
| `Draw Image from File__ogtk.vi`, the **bare name** of that same kind of VI | `Unsupported SubVI: Draw Image from File__ogtk.vi` | **not resolved** |

On NI's converter (history): there was therefore **no target syntax that reached your own code** —
not a bare name, not a full path, and not a library-qualified name even while that library was open
in LabVIEW. The composer resolves project-local code BY FILE (see the list below).

### Palette reachability is NOT the boundary. Findability by name is.

Measured 2026-08-27, eight probes, all by the bogus-terminal trick above. The rule this section
had — "palette reachability" — is a *consequence* of the real one and is wrong in both directions:
it excludes targets that do resolve, and it does not explain the ones that do not.

| `Call target=` | where the VI lives | Result |
|---|---|---|
| `Caraya.lvlib\3AVI Name.vi` | `vi.lib`, library member, **in no palette** | **resolved** |
| `openg_variant.lvlib\3AconvertClusterToObject__ogtk.vi` | `user.lib`, library member, **in no palette** | **resolved** |
| `Test Addition.vi` | `vi.lib`, **plain folder**, no library, **no palette** | **resolved** |
| `LVMCP Socket 1x1 q7k2.vi` | `user.lib`, plain folder, freshly generated, no library, no palette | **resolved** |
| `Agilent 34401.lvlib\3AInitialize.vi` | **`instr.lib`**, library member, in the library's `Public\` folder | **resolved** |
| `Agilent 34401.lvlib\3APublic\5CInitialize.vi` | the same VI, qualifier carrying the **in-library folder** | not resolved |
| `Initialize.vi` | the same VI by **bare name** | not resolved |
| `Inverse Error Function_Estimation.vi` | `vi.lib`, inside `SpecialFunctions.llb` — and a **member of `NI_AAL_MathFunc.lvlib`**, which this row missed | not resolved |
| `ProbeLib.lvlib\3ACelsius To Fahrenheit.vi` | a **project** library, hand-written `.lvlib` | not resolved |
| `LV_MCP\5CPlaceholder 1 in 1 out.vi` | the resolving VI above, addressed by **relative path** | not resolved |
| `\3Cuserlib\3E\5CLV_MCP\5CPlaceholder 1 in 1 out.vi` | the same, by **symbolic-root path** | not resolved |

So the target is resolved **by name, against what the installation can find**:

- **a loose VI in a plain folder** under a LabVIEW symbolic root — bare file name. A palette entry
  is irrelevant. This is what makes a *generated* placeholder dropped into `user.lib` callable with
  no `.lvlib`, no `.mnu` and no LabVIEW restart.
- **a library member** — the library-qualified name, nested for classes
  (`Caraya.lvlib\3AAssert.lvclass\3AAssert Equal Value_Variant.vi`). Again no palette entry needed.
  **THE QUALIFIER IS FLAT: the library's own FOLDERS are not part of it.** Measured 2026-09-07 on
  `Agilent 34401.lvlib`, whose `Initialize.vi` sits in a `Public\` folder both on disk and in the
  library tree: `Agilent 34401.lvlib\3AInitialize.vi` resolves, and
  `Agilent 34401.lvlib\3APublic\5CInitialize.vi` is `Unsupported SubVI`. A library is a flat
  namespace of qualified names; its folder structure is presentation.
- **`instr.lib` IS on the search path**, and this list said `vi.lib`, `user.lib` and `LVAddons` for
  a fortnight without it. Measured the same day on the only real instrument driver on this station:
  the qualified form resolves and answers with a WIRING complaint - `required input 'VISA resource
  name' is not wired` - which is the signature of a target LabVIEW loaded and read the pane of.
  That matters because `instr.lib` is where every Plug and Play instrument driver installs, so the
  omission read as "a generated VI cannot drive an instrument", which is false.
- **inside an `.llb`** — **the `.llb` is NOT the variable; library membership is.** This bullet said
  "the bare name does NOT reach it" until 2026-10-15, from the `Inverse Error Function_Estimation.vi`
  row above - and that VI is a member of `NI_AAL_MathFunc.lvlib`, so it was refused as a library
  member called by its bare name, not for its `.llb`. Re-measured with the bogus-terminal trick
  plus a convert and `execState` (table below): a plain VI in an `.llb` resolves by bare name, in
  an `.llb` FOLDER and in an `.llb` FILE alike, DAQmx included; a library member in an `.llb`
  resolves by its `lvlib:` qualifier like any other, even when the `.lvlib` itself sits INSIDE the
  `.llb` file (VI Tester), and the composer also takes its bare name (NI's converter, removed
  2026-12-21, needed the qualifier). See "`.llb` targets on the two backends" below.
- **an `.llb` qualifier** — `VI Tester API.llb\3ARun VI Test.vi` is not a spelling of anything. An
  `.llb` is a path component, never a namespace; the qualifier is the owning `.lvlib`.
- **a path** — never, in any spelling. Relative, absolute and symbolic-root forms were all refused.
- **project-local code** — resolved BY FILE by the composer: a VI near the caller, or in any folder
  `projectPath`/`searchDirs` names on the generating call; nothing is opened (issue #163,
  `docs/aixml-call-loaded-vi.md`). NI's converter (removed 2026-12-21) refused it unless it was loaded.

#### `.llb` targets on the two backends (measured 2026-10-15)

**In LabVIEW 2026 an `.llb` is usually a FOLDER, not a file.** On this station 344 `.llb`s under
`vi.lib`, `user.lib` and `instr.lib` are directories and 22 are real container files (VI Tester,
JKI EasyXML, JKI State Machine, TestStand, OpenG `buttons.llb`, `Platform\codeGenEngine.llb` …);
under `LVAddons` 342 against 25, and **DAQmx's are FILES** (`DAQmx\read.llb`,
`create\channels.llb`, `configure\task.llb`). Which kind a target sits in decided the pylabview
answer until `resolve.py` learned to open a container (the right-hand column, same day). Each row: one `Call`, put through `ValidateAIXML` with a bogus
terminal (an `Object terminal not found` answer means RESOLVED), then converted and `execState`
read; pylabview through `lvai_convert_aixml_to_vi` (pylabview) and `lvai_exec_state`. The
`gRPC` column is NI's converter, removed 2026-12-21, kept as history; the composer is the
right-hand column.

| `Call target=` | where it lives | gRPC | pylabview, first | pylabview, after the fix |
|---|---|---|---|---|
| `Simple Error Handler.vi` | `error.llb` FOLDER, no library | **resolved**, executable | **resolved**, executable | same |
| `Inverse Error Function_Estimation.vi` | `SpecialFunctions.llb` FOLDER, member of `NI_AAL_MathFunc.lvlib` | `Unsupported SubVI` | **resolved**, executable - linked under the qualified name | same |
| `NI_AAL_MathFunc.lvlib\3AInverse Error Function_Estimation.vi` | the same | **resolved** | **resolved**, executable | same |
| `XML Build Entity__JKI EasyXML.vi` | `JKI_EasyXML.llb` FILE, no library | **resolved**, executable | refused: `neither near the caller nor in the installation` | **resolved**, executable |
| `3D Arrow Pad__ogtk.vi` | OpenG `buttons.llb` FILE | **resolved** (terminal complaint) | refused, same message | **resolved**, executable |
| `DAQmx Clear Task.vi` | `LVAddons\nidaqmx\…\configure\task.llb` FILE | **resolved** (`required input 'task in'`) | refused, same message | **resolved** (`required input 'task in'`) |
| `Run Tests (Path).vi` | `VI Tester API.llb` FILE, member of `VI Tester API.lvlib` stored inside it | `Unsupported SubVI` | refused | **resolved**, linked as `VI Tester API.lvlib:Run Tests (Path).vi` (`required input 'Test Path'`) |
| `VI Tester API.lvlib\3ARun Tests (Path).vi` | the same | **resolved** (`required input 'Test Path'`) | refused: `no VI Tester API.lvlib in the installation` | **resolved** (`required input 'Test Path'`) |

So:

- **gRPC (NI's converter, history): the `.llb` did not matter.** A plain VI resolves by bare name, a library member by its
  `lvlib:` qualifier, wherever the `.llb` is a folder or a file. `Clear Errors.vi` resolving on
  2026-10-06 was this rule, not an exception to another one.
- **pylabview: the same, and a library member even by its bare name.** The composer resolves
  against files on disk (`scripts\aixml-pylabview\resolve.py`), so an `.llb` folder was always an
  ordinary folder - and a container `.llb` was invisible, DAQmx included, until the resolver
  learned to open one the same day. On a miss it extracts each container whose bytes carry the
  name (`pylabview --keep-names`, 0.3 s for `task.llb`, cached under
  `%USERPROFILE%\.labviewmcp\cache\llb` by the container's path, size and time) and links the
  member with the path running THROUGH the `.llb` - `<vilib>\DAQmx\configure\task.llb\DAQmx
  Clear Task.vi`, read off NI's own `Analog Input - Filtering.vi`. A library stored inside a
  container (`VI Tester API.lvlib`) resolves its members by the same virtual path. Measured
  compose times: 4 s for the first DAQmx miss in a process (the whole tree is indexed and the
  carrying containers extracted), 1.7 s for a later compose from the disk cache.
- **A `.ctl` is never a target**: AIXML has no spelling that names a `.ctl` at all
  (`docs/aixml-call-loaded-vi.md`), in an `.llb` or not.

Two consequences worth stating separately, because each was a wrong belief that cost work:

**A miss in `lvai_palette_index` is not proof that a `Call` is illegal.** The index scans `menus\`
and `LVAddons\`; it does not see Caraya at all (its `.mnu` files live under
`vi.lib\addons\_JKI Toolkits\dynamic_palette\`), yet every Caraya target in `labview-unit-testing.md`
validates and runs. Query the index to *find* a VI; settle a target spelling with a throwaway probe.

**A hand-written `.lvlib` does not make a generated VI a library member.** Dropping a `.lvlib` next
to a generated VI in `user.lib` and listing it produced `Unsupported SubVI`, and still did with the
library loaded in an open project. A real member carries `LIvi`/`LIbd` ownership blocks that only
LabVIEW writes when it saves the library; a generated VI has none. Do not build on library
membership for anything the generator produces — put the VI loose in a plain folder instead, which
resolves anyway.

**A library-owned palette VI needs the `lvlib:` prefix, and `lvai_palette_index` does not print
it.** The index lists bare file names, so following it literally — "query the index, then `Call` the
hit" — produces `Unsupported SubVI` for every VI a palette library owns, which reads exactly like
"this VI is not callable" and sends you back to rebuilding from primitives. It is the last two rows
of the table read together: the *same* VI fails bare and resolves qualified. Measured 2026-08-07 on
LabVIEW 2026 — `target="Draw Image from File__ogtk.vi"` was refused,
`target="openg_picture.lvlib\3ADraw Image from File__ogtk.vi"` validated, generated and ran.

**A polymorphic VI needs `adapt` and `instance` as well as `target`.** Its own export is nothing
but one `Call` per instance, so the terminal names to use are the *instance's*, not the
polymorphic wrapper's. Measured 2026-08-07 generating `SinusFFT.vi` against
`Extract Single Tone Information.vi`, which is `NI_MAPro.lvlib`-owned and has four instances:

```xml
<Call adapt="true"
      target="NI_MAPro.lvlib\3AExtract Single Tone Information.vi"
      instance="NI_MAPro.lvlib\3AExtract Single Tone Information 1 Chan.vi"
      inputs="time signal in:40.output waveform,export mode:,error in (no error):12.value,advanced search:"
      uid="50"/>
```

Two details that are easy to get wrong:

- **List every terminal of the instance**, wired or not, and give the unused ones an empty net
  (`export mode:`, `advanced search:`, `detected amplitude:`). Omitting them is what produces
  `Contains unwired or bad terminal`.
- Get the instance name by exporting the polymorphic VI itself: the export *is* the instance
  list, one `Call` per line, with each instance's inputs and outputs spelled out. Two calls —
  `lvai_convert_vi_to_aixml` on the wrapper, then copy — replace all guessing.

**`lvai_palette_index` prints the qualified target since 2026-11-13** (`NI_AALPro.lvlib:FFT.vi`,
`openg_picture.lvlib:Draw Image from File__ogtk.vi`). THIS PARAGRAPH SAID the qualifier "is not
derivable from the index": the palette prints `functions_oglib_picture.mnu` and the VI lives in
`picture.llb`, neither naming `openg_picture.lvlib`. True of the item names, false of the file:
every `.mnu` also carries PTH0 records naming its CONTAINERS, and a container is often the library
itself (Signal Processing's `antransform.mnu` names `<vilib>\Analysis\NI_AALPro.lvlib`). Where the
container is a folder or an `.llb`, the index looks the file up in the installation's `.lvlib`s.
The cost of the old answer was concrete: a colleague's generator, handed the bare `FFT.vi`, was
refused and rebuilt FFT from primitives. A hit that is still bare and still refused is a member of
a library neither names - then export a VI that calls it, or put both spellings in one throwaway
probe document and validate once (an unresolvable target is reported by name, a resolved one only
complains about unwired terminals). FFT is also POLYMORPHIC, so its `Call` needs `instance` and
`adapt` as above; `lvai_vi_terminals` on the wrapper prints all four instances.

A CLASS member is qualified through its class and, where a library lists the class, that library
too - outermost first: `NI_report.lvclass:Append Report Text.vi` (Report Generation; no library
lists the class) and `Caraya.lvlib:Assert.lvclass:Assert Almost Equal_Float.vi`. A palette's
container can also be RELATIVE - a `dir.mnu` names its own folder by a PTH0 of one empty component
(Bit Manipulation: `NI_Bit Manipulation.lvlib:Assert 16-bit.vim`). Measured 2026-11-13 with one
throwaway `lvai_validate_aixml` on gRPC: all six of `NI_AALPro.lvlib:FFT.vi` (instance `Real
FFT.vi`), `NI_Vision_Acquisition_Software.lvlib:IMAQdx Snap2.vi`, `IMAQ Create`,
`NI_report.lvclass:Append Report Text.vi`, `NI_Bit Manipulation.lvlib:Assert 16-bit.vim` and the
Caraya chain resolved (only unwired required inputs reported), while bare `FFT.vi`,
`Assert.lvclass:...` without its library, and `NI_ReportGenerationCore.lvlib:NI_report.lvclass:...`
(a library that does not list the class) were `Unsupported SubVI`.

NI Vision's `.llb` members have NO extension (`IMAQ Create`, `IMAQ Dispose` in `Basics.llb`), and
NI's export calls them so: `target="IMAQ Create"`. Their palettes list the names without `.vi`,
which is why the index missed the whole Vision palette until 2026-11-13.

> **The boundary is palette reachability, not library membership.** An earlier version of this
> section read the fourth row as "library-qualified targets do not resolve" and concluded that only
> library-free `vi.lib` VIs are callable. That is wrong, and it costs real work: it argues away the
> 336 OpenG, 208 MGI and 63 JKI palette entries on a station that has those packages. Measured
> 2026-08-06 on LabVIEW 2026 — a `Call` with
> `target="openg_array.lvlib\3AFilter 1D Array__ogtk.vi"` and
> `instance="openg_array.lvlib\3AFilter 1D Array with Scalar (String)__ogtk.vi"` validated,
> generated, ran, and produced output byte-identical to the same filter hand-built from a For loop,
> a Case structure, a shift register and `Build Array`. Three nodes instead of seven elements.
>
> The failing row is a **project** library — a library belonging to the code you are editing. Both
> rows are true; the difference is not the `.lvlib`.
>
> **And it is not the palette either** — that was this section's second wrong answer, corrected
> 2026-08-27 in "Palette reachability is NOT the boundary" above. The difference is whether the
> installation can find the VI by name at all. A project library cannot be found that way; an
> installation library can, palette entry or none.
>
> **So reuse first.** Query `lvai_palette_index` for the operation before designing a diagram, and
> rebuild from primitives only when the target genuinely does not resolve. When reuse costs a
> third-party dependency, name it and let the caller decide — the generated VI will not open on a
> machine without that package.

**This is not a DQMH quirk — it stops NI's own example applications too.** `Temperature
Monitoring.vi` from `examples\Industry Applications\` exports cleanly (39.6 kB, `errorCode 0`) and
then fails regeneration with ~30 `Unsupported SubVI` errors, hitting both forms at once: its two
project libraries (`… Message Queue.lvlib:Enqueue Message.vi`) *and* its five loose support VIs
referenced by bare name (`Simulate Temperature Acquisition.vi`). Any application organised the way
real LabVIEW applications are organised — support VIs in a folder, a couple of `.lvlib`s — is
outside regeneration. Treat "export succeeded" as saying nothing whatsoever about whether the same
XML can be generated back: the two directions are independent, and reading is the one that works
broadly.

> **Escape the backslashes in a path target, or debug a phantom.** `target` is an ordinary AIXML
> attribute value, so `\` starts an escape (§6) — a literal backslash is `\5C`, a colon `\3A`.
> Writing `C:\Scratch\Demo\Libraries\…` raw silently mangles the string, and the error then reports
> the *corrupted* path — `Unsupported SubVI: C:cratchemoibraries` — which looks like a resolution
> bug and is really a quoting bug. Escaped correctly the path arrives intact; it simply still does
> not resolve.

On NI's converter (history): a generated VI could freely call the palette — every `vi.lib` utility
by bare file name, and every palette VI owned by a library by its qualified name. What it could not
call was *your* code: project-local, library-local to the project you are editing, and even a loose
`.vi` sitting in a directory — **as long as that code was not loaded.** The composer resolves such
code BY FILE (near the caller, or through `projectPath`/`searchDirs`; issue #163).

> **PROJECT-LOCAL CODE THAT IS OPEN IN LabVIEW RESOLVES — for conversion, not for validation.**
> Measured 2026-09-25 on NI's hint; this section said "may not call your code" without the
> qualifier until then. A loose `.vi` outside every installation tree, opened through its project
> OR opened with no project at all, was accepted by bare name by `ConvertAIXMLToVI`
> (`errorCode 0`); the caller ran correctly and was still executable from disk in a fresh LabVIEW.
> Not loaded, or only a member of an active project, it is `Error 53` as the table above says.
> `ValidateAIXML` refused the SAME document in every arm, bare name and both path spellings — which
> is why the table was never contradicted: every row was taken by validating. A CLASS member
> resolves the same way once one member of its class is open (`X.lvclass\3AMethod.vi`, class wires
> chained between calls, executable in a fresh LabVIEW); a `.ctl` does not, neither as a `Call`
> target nor as a `type=`. Project-library members are not measured yet.
> `docs/aixml-call-loaded-vi.md`.

**`lvai_palette_index` answers which names those are.** It reads the installed LabVIEW's own
`menus\*.mnu` palette files, so the set is the one this station actually has — installed toolkits
hook themselves into the palettes, so it is not a fixed list. Measured on a stock LabVIEW 2026:
460 palette files, **2 202 reachable VIs**, against 19 322 `.vi` files in `vi.lib` — so roughly
one file in nine is a legal `Call` target, and guessing from the filesystem is nine times more
likely to be wrong than right. Built-in functions are deliberately absent from that index: they
are `Node` elements, not `Call`s, and a palette entry for one carries only its display label,
which is not the AIXML node name (`To XML` on the palette, `Flatten To XML` in AIXML).

Two consequences worth stating plainly:

- **Generated VIs cannot call each other.** A VI this server just produced is not
  palette-reachable, so it is not a legal `Call` target for the next one. There is no way to
  build a hierarchy of generated code.
- **"No subVIs" is the wrong mental model.** Do not strip subVI calls out of a design; keep the
  palette-reachable ones, which covers a great deal — error handling, file and string utilities,
  timing, the instrument and DAQ palettes.

**Practical consequence: generated VIs must be self-contained *with respect to your own code*.**
Build them from primitives plus the palette. A VI that must call your own subVIs cannot be
produced this way.

### NI's published unsupported list

NI publishes a "not-yet-supported" list for the **LabVIEW Coding Agent** — the same generator
these RPCs drive. It constrains **generation only**: everything below still *reads* fine
through `ConvertVIToAIXML`, which is how this document was written in the first place.

**Program types and domains**

- external-language interop wrappers (Python, C#)
- VIs with complex UI or front-panel design requirements
- FPGA-targeted and Real-Time-targeted VIs
- SCPI and serial VIs needing robust parsing, framing or session patterns
- **QMH with Event Structure**, **DQMH**, **Actor Framework**
- plugin generation other than FlexLogger (VeriStand, measurement plugins, VI Analyzer
  tests, CLI commands)
- **VIs that depend on user VIs outside the supported LabVIEW node catalog**
- new polymorphic VIs, new malleable VIs
- custom controls or typedefs (`.ctl`), Global Variable VIs
- **LabVIEW libraries (`.lvlib`)**, **classes or interfaces (`.lvclass`)**, XNodes, XControls,
  **project files (`.lvproj`)**
- non-default VI properties beyond basic `description`
- VI icon graphics
- **connector pane layout or wiring**

**Node families:** `Timed Loop`, `Event Structure`.

How this squares with the measurements above:

| Measured here | NI's wording |
|---|---|
| `Unsupported SubVI` for project-local and Express VIs, while a vi.lib VI resolved | "user VIs outside the supported **node catalog**" — catalogue membership, not library membership or palette presence. Use the probe in the table above to test a specific target. |
| **`conIdx` survives generation.** A VI authored with `conIdx` 0/1/2 in and 5/6 out came back from a fresh export with those indices intact — so terminals really are assigned to the connector pane. `connection` is dropped only when no `conIdx` accompanies it. | "connector pane layout or wiring" is not supported. Read that as the pane *pattern* and its wiring, not the index assignment, which demonstrably works. |
| `description` survives; nothing else was attempted | "non-default VI properties beyond basic description" |
| **An icon can be applied after generation.** A generated helper VI calling `Set VI Icon from File` + `Save\3AInstrument`, driven by `RunVIAsTopLevel`, replaced a generated VI's icon with a 32×32 PNG; the read-back was pixel-identical. Recipe in [`vi-server-reference.md`](vi-server-reference.md). | "VI icon graphics" — true of the *generator*. The icon is not out of reach, only out of AIXML. |
| Event structures **export** correctly and their syntax is documented in §7 | they are not *generatable*. §7 is a reading aid for them, not an authoring recipe. |
| A DQMH module needs `.lvlib` + `.ctl` + `.lvclass` + cross-calling VIs | each of those four is independently on the list |

Two practical consequences. Generated VIs stay **self-contained and flat**: primitives, loops,
case structures, shift registers, typed front-panel terminals — no custom types, no calls into
your own code, no event handling. And a failure is not always a bug in your XML: check this
list before debugging.

**How the two kinds of refusal differ** — this matters more than the list itself:

| | Unresolvable `Call` | Unsupported node family |
|---|---|---|
| `ValidateAIXML` | `errorCode 1`, `Unsupported SubVI: X` | `errorCode 0` |
| `ConvertAIXMLToVI` | refuses, no VI written | `errorCode 0`, VI written |
| Result | nothing | container built, configuration silently discarded |

So the list's entries are not equally visible. A `Call` tells you. A node family does not.

### A trick that does not work: wrapping in a Disable Structure

Putting an unresolvable `Call` inside the `Disabled` diagram of a `Diagram Disable Structure`
changes nothing. Measured with a control — the identical call at root level and inside a
disabled diagram produce the **same** message, `Unsupported SubVI: <name>`.

The reason is not arbitrary: *disabled* means excluded from execution, not absent. The code
still exists on the diagram, so the generator must still instantiate the node, and resolution
happens before any question of compilation. Deleting the call and substituting constants for
its wired outputs does avoid the error — but see the silent-degradation row in §11 before
concluding that the result is what you wanted.

### Match Regular Expression, Lossy Enqueue Element, reentrancy (measured 2026-11-11)

Three gaps reported from the field in one message - "it refused Match Regular Expression, so the
text helper uses Match Pattern", "it has no Lossy Enqueue part", "the reentrancy setting is out of
its reach". Each measured on LabVIEW 2026, both backends:

**`Match Regular Expression` is an XNode, not a primitive.** The String palette lists it as
`Match Regular Expression.xnode` (`vi.lib\regexp`). `<Node _name="Match Regular Expression"/>` is
`Error 53 "Manager call not supported"` from NI's converter - naming nothing - and "not a primitive"
from the composer. What works on both backends is a `Call` of the VI that does its work:

```xml
<Call target="Match Regular Expression_Execute.vi"
      inputs="input string:…,regular expression:…,offset (0):,ignore case? (F):,multiline? (F):,error in (no error):…"
      outputs="whole match:…,matched substrings:…,before match:,after match:,whole match offset:,error out:…" …/>
```

`input string` and `regular expression` are required; `matched substrings` is the array of the
capture groups (`Temp=([0-9.]+)C Hum=([0-9]+)` on `Temp=23.5C Hum=41%` answered `["23.5","41"]`,
whole match `Temp=23.5C Hum=41`). It validated on grpc and composed and ran on pylabview.
`lvai_check_aixml` refuses the Node form as `xnodeWrittenAsNode` and names this Call
(`AixmlCheck.XNodeCallRoutes`, the composer's `XNODE_CALL_ROUTES` - keep them equal when adding
the next XNode).

**The real XNode, as the palette drops it, is generated too** - write it the way NI's export and
our reader write an XNode, as a `Call` of the `.xnode`:

```xml
<Call target="Match Regular Expression.xnode"
      inputs="input string:…,regular expression:…,offset (0):,ignore case? (F):,multiline? (F):,error in:…"
      outputs="before match:…,whole match:…,after match:…,offset past match:…,error out:…" …/>
```

The composer does not convert that Call (nor did NI's converter), so `lvai_generate_vi` (and everything built on it) generates
the VI against `Match Regular Expression_Execute.vi` as a STAND-IN and then lets LabVIEW put the
XNode in its place with `{LV.SubVI}` `Replace` and the `.xnode`'s path, then reads the execution
state - step `xnodes` in the answer, `xnodesPlaced`. LabVIEW builds the XNode itself (state, icon,
generated code), which the composer could not (docs/aixml-backends.md). Measured 2026-11-11: no
project needs to be open; NI's export of the result is exactly the Call above; the run honoured
`ignore case?` and answered `offset past match` 18 for `TEMP=23.5C` in `Sensor: TEMP=23.5C ok`.

`Replace` moves wires by connector-pane SLOT, not by name, so the stand-in's terminals are mapped
(`XNodeCalls.cs`): `error in` -> `error in (no error)`, `offset past match` -> `whole match offset`
(the same slot), and the stand-in's `matched substrings` stays UNWIRED - wired, it took the slot of
`offset past match` once and of `error out` the next time, losing the wire it displaced. **No capture
groups through the XNode:** they are outputs of a GROWN XNode, and nothing visible in VI Server grows
one (`Bounds` is read-only; the XNode scripting API is hidden behind `SuperSecretPrivateSpecialStuff`
in LabVIEW.ini, which we do not write). A capture-group terminal on the XNode Call is refused before
anything is written (`xnodeCallRefused`); for capture groups, call the Execute VI and read
`matched substrings`.

**`Lossy Enqueue Element` composes.** It had a name (primResID 9130) and no harvested part; the
part comes from NI's own conversion of a wired probe (`experiments\prim-harvest-2026-11-11\`). A
size-1 queue fed A, then B: `overflow?` true, `overflow element` A, B remaining - the same on NI's
VI and on the composed one, for string and int32 elements. Terminals: `queue`, `element`,
`error in (no error)`; `queue out`, `overflow element`, `overflow?`, `error out`. (`Obtain Queue`'s
`max queue size (-1, unlimited)` carries a comma: in `inputs` it is `max queue size (-1\2C unlimited)`.)

**Four primitives had two terminal names SWAPPED in the composer's tables** - found when a
demo build of the same day wired `Get Queue Status` `elements` into a double array and LabVIEW
answered "the type of the source is string": the composer had put the wire on `queue name`. NI's
converter took the same document and ran it. All four rows came from
`scripts/aixml-pylabview/terminal-names-learned.tsv` (names learned by comparing wire ends with
NI's exports), and the harvested parts' own type labels gave each away:

| primResID | node | slot: was -> is |
|---|---|---|
| 9110 | `Get Queue Status` | 5: `queue name` -> `elements` (Array); 6: `elements` -> `queue name` (String) |
| 8068 | `Move` | 1: `new path` -> `cancelled` (Boolean); 3: `cancelled` -> `new path` (Path) |
| 8014 | `New VI` | 5: `password` -> `type specifier VI Refnum (for type only)` (Refnum); 6: the reverse (String) |
| 2456 | `Insert Into Map` | 1: `map out` -> `value unchanged?` (Boolean); 3: the reverse (map) |

NI validated a document wiring each pair; on the composer `Move` and `New VI` were broken with the
old table and executable with the fixed one (`Insert Into Map` could not be composed then: the
composer had no map type until issue #140, 2026-11-19; t215 now runs it). The reader names terminals from the same tables, so its exports of VIs using
these four were consistently wrong too - a round trip could not show it. `TerminalNameTableTests`
now fails on any slot whose part type is labelled with another slot's name and a different kind of
type.

**Execution settings - reentrancy - are written in a trailer AFTER `</VI>`:**

```xml
</VI>
<?lvmcp exec IsReentrant="1" PooledReentrancy="1"?>
```

| `IsReentrant` | `PooledReentrancy` | LabVIEW reads (COM `IsReentrant`, `ReentrancyType`) |
|---|---|---|
| 0 | 0 | not reentrant (the default) |
| 1 | 0 | reentrant, **preallocated** clones (`ReentrancyType` 1) |
| 1 | 1 | reentrant, **shared** clones (`ReentrancyType` 0 - what AF's `Actor Core.vi` reads) |

LabVIEW 2026 kept both bits when it saved the composed VI. **A VI LabVIEW saved itself may say
reentrant in another bit** (measured 2026-12-20): a Save for Previous to 2015, 2019, 2020 and 2023,
and most of vi.lib (`Actor Core.vi` included), carry `IsReentrant="0"` with `SaveParallel="1"`, and
LabVIEW reads them over COM as reentrant - `PooledReentrancy` still tells shared from preallocated.
The reader therefore writes `IsReentrant="1"` in the trailer whenever `SaveParallel` is 1, so an
export reads as LabVIEW reads the VI; recomposed, either bit is enough. Until then the trailer
copied the raw bits, and an agent told a user their preallocated VI was not reentrant. The other keys the composer writes are
`IsSubroutine`, `Priority`, `PrefExecSyst`, `SaveParallel`, `InStBit4` - the reader emits all of
them on every export, so a regenerated export keeps its VI's settings. Values are INTEGERS: the
composer skips anything else without a word, so `lvai_check_aixml` refuses a non-integer value
(`execTrailerValueNotNumeric`) and an unknown key (`execTrailerUnknownKey`). (History: NI's converter,
removed 2026-12-21, ignored everything after `</VI>`, so the VI came out non-reentrant.) VI Server
offers no way to set it from a client: `Execution:Is
Reentrant` and `Execution:Reentrancy Type` are read-only in LabVIEW's COM type library.
**Check it with `lvai_exec_state`**: it answers `reentrant` and `reentrancyType` ("shared clones",
"preallocated") as LabVIEW reads them. Two agents of the practice build (2026-11-11) could only read
the trailer back from the file - their own PowerShell COM bound to nothing.

### Mechanical action and window behavior (measured 2026-11-29)

An Actor Framework build (request of 2026-11-28, point 14) set "Modal and switch-when-released
afterwards through VI Server, because AIXML cannot carry them". Both are authored now.

**A Boolean control's mechanical action is its `style`**, bits 16-18 of its ddo `objFlags`:

| `style` | objFlags bits | VI Server `Mechanical Action` |
|---|---|---|
| (none) or `switchWhenPressed` | `0x00000` | 0 Switch When Pressed |
| `switchWhenReleased` | `0x40000` | 1 Switch When Released |
| `switchUntilReleased` | `0x10000` | 2 Switch Until Released |
| `latched` or `latchWhenPressed` | `0x20000` | 3 Latch When Pressed |
| `latchWhenReleased` | `0x60000` | 4 Latch When Released (NI's palette Stop button) |
| `latchUntilReleased` | `0x30000` | 5 Latch Until Released |

How it was settled: six booleans set through VI Server `Mechanical Action` 0..5 and saved by
LabVIEW, the flags read from the file PER LABEL; then each style composed and LabVIEW's
`Mechanical Action` read back 0..5. `0x20000` is set in every latch variant and in no switch -
the bit `lvai_running_vi` and `booleanActions` test. `latched` stays NI's spelling: NI's
converter writes `0x20000` for it. The reader names every action except Switch When Pressed, so
an export keeps a Stop button `latchWhenReleased` - until 2026-11-29 it wrote `latched` for all
three latch variants and a regenerated Stop button came back Latch When Pressed. On a control
that is not a boolean, or on an indicator, a mechanical-action style is refused.

**Re-measured 2026-11-30 against a contradicting recipe.** A note on LabVIEW 2025 files (format
25.0) gave another table - Switch When Released `0x10000`, Switch Until Released `0x20000`, Latch
When Pressed `0x30000`, Latch When Released `0x40000`, Latch Until Released `0x60000` - and said it
matched VI Server on 190 Booleans. It uses the same six bit patterns as the table above but gives
them other names, and LabVIEW 2026 contradicts it twice:
- NI's example `examples\Controls and Indicators\Boolean\Mechanical Action.vi` has six buttons
  LABELLED with their action. Their objFlags as saved: `switch when released button` `0x40000`,
  `switch until released button` `0x10000`, `latch when pressed button` `0x20000`,
  `latch when released button` `0x60000`, `latch until released button` `0x30000` - the table above.
- 132 Booleans over 56 shipping examples (Booleans, Controls and Indicators, Dialog and User
  Interface, Structures, Design Patterns) were read twice: objFlags from the file through pylabview,
  and VI Server `Mechanical Action` through a helper VI that opens each VI. Every top-level Boolean
  agreed with the table above: `0x0` -> 0, `0x40000` -> 1 (`Hide Page 2?`, `Plot Images Property.vi`
  Front/Middle/Back), `0x60000` -> 4 (all 40 Stop buttons). Under the recipe, `0x40000` would be a
  latch and every Stop button Latch Until Released.
The helper and the scan script are in `experiments/mech-action-measure/`. The recipe's 25.0 files
were not available to check. A second outside report (2026-12-02) settles it the other way: at
format 25.0 the bits are the SAME as the table above, matched against LabVIEW 2025's
`MechanicalAction` on 190 of 190 Booleans, all six actions (`0x40000` "when released", `0x20000`
latch, `0x10000` "until released"). So the first recipe was simply wrong, not a version
difference. Not re-measured here - only 2026 is installed (a `LabVIEW 2025` folder holds only
`resource`).

**The front panel window behavior is a trailer after `</VI>`:**

```xml
</VI>
<?lvmcp window behavior="modal"?>
```

`behavior` is `default`, `floating`, `floating/auto-hide` or `modal` (any spelling of the
letters). It sets LVSR `Flags12`: `WndBit0` modal, `WndFloatUnk1` floating/auto-hide,
`WndFloatUnk1` + `WndBit10` floating - each bit set alone in a copy of one VI, LabVIEW's
`Front Panel Window:Behavior` read 4, 3, 2 (1 is Default); NI's `Error Code Dialog.vi` carries
`WndBit0`. The reader writes the trailer for a VI that is not Default. **A VI Server write of
`Front Panel Window:Behavior` answered no error and changed nothing** on a VI in edit mode
(values 2, 3, 4 and 9 all read back 1), so the file is the route; an EXISTING VI gets it from
`lvai_set_vi_execution windowBehavior`. (NI's converter, removed 2026-12-21, ignored the
trailer.)

### Panel window: place, size and scroll bars (measured 2026-12-01)

The same trailer carries the front panel WINDOW, every key optional and
independent of `behavior`:

```xml
</VI>
<?lvmcp window left="300" top="200" width="503" height="323" scrollBars="false" behavior="modal"?>
```

`left`/`top`/`width`/`height` are VI Server's `Front Panel Window:Panel Bounds` - the content
area a user sees, on screen coordinates; `Window Bounds` adds a frame LabVIEW draws (10/79/27/27
px for a normal window here, other values for a dialog) and stores nowhere, so it is not
authorable. `scrollBars` is `true` (default) or `false` (`Show Scroll Bars`). A key left out keeps
the composer's default: left 466, top 209, 817 x 520, scroll bars shown. `scrollBars="false"`
alone keeps that visible size. The scroll position (`FP Origin`) is always (0, 0), where the
composer lays out the controls. `lvai_check_aixml` and `scripts/aixml_lint.py` refuse an unknown key
(`windowTrailerUnknownKey`) and a value the composer cannot write (`windowTrailerValueInvalid`:
not an integer, width/height outside 1..16384, |left|/|top| over 16384, scrollBars not
true/false, an unknown behavior); the composer refuses the same.

**Where it lives in the file** (front-panel heap FPHb, as pylabview writes it):
- the heap root's `origin` is the content's top-left on screen, written `(LEFT, TOP)` - NI's
  Simple Error Handler.vi `(890, 210)`, Panel Bounds left 890 top 210 (a recipe wrote it
  (top, left));
- the root's `pBounds` is the panel area INCLUDING the scroll bars that show; only its SIZE counts
  (NI files carry (0,0,..), (46,0,..), even (-322,0,-146,332)). **Panel Bounds = origin + pBounds
  size, less 17 px per dimension while the scroll bars show** - exact on 10 NI VIs, 6 with scroll
  bars shown and 4 hidden (Simple Dual Mode Thermometer Facade.vi, Three Button Dialog CORE.vi,
  Details Display Dialog.vi, ...);
- the top-level pane `root/paneHierarchy`: `bounds` (usually = pBounds; 15 of 129 NI VIs differ,
  error.llb's (31,-12,431,502) against pBounds (0,0,400,514) - LabVIEW goes by pBounds), `origin` =
  the NEGATED scroll position (pane origin (50, 0) -> FP Origin Horizontal -50), `paneFlags` (0xC
  set: both scroll bars hidden - 396 of 400 NI VIs scanned have neither bit, 4 both, none one), and
  the parts 28 (content), 39 (vertical bar), 38 (horizontal bar), 44 (corner). With W' x H' = the
  panel less 17 where the bars show, the whole panel where they do not: 28 (0,0,H',W'),
  39 (0,W',H',W'+17), 38 (H',0,H'+17,W'), 44 (H',W',H'+17,W'+17); a hidden bar carries objFlags 0x8;
- LVSR `FrontPanel ShowScrollBar` 3 (shown) / 0 (hidden) - LabVIEW's save writes it.

**Why every field is written.** Patching origin, pBounds and the pane's bounds ONLY was exact while
the scroll bars showed (Window Patched.vi: 300,200,803,523 for 520 x 340), but with them hidden
LabVIEW took the size from the STALE part 28 (the fixture's old 663 x 746) and its save wrote
pBounds back to it. With the four parts laid out as above it was exact and survived LabVIEW's save
(Window NoScroll2 Saved.vi: 120,150,520,410, Show Scroll Bars false). No line in LabVIEW's log.

**Composed and read back** (`experiments/fp-state-measure/window-composed*.xml`, `Read Panel
Window.vi` over VI Server, Save? false and then true on a copy):

| composed | Panel Bounds | Show Scroll Bars | after LabVIEW's save |
|---|---|---|---|
| `left="300" top="200" width="503" height="323"` | 300, 200, 803, 523 | true | the same |
| `left="120" top="150" width="400" height="260" scrollBars="false" behavior="modal"` | 120, 150, 520, 410 | false | the same |

Both executable, no `insan` line in LabVIEW's log. **The reader** writes the trailer for any VI
whose window or behavior is not the composer's default (`aixml2vi.window_trailer`): left, top,
width, height, `scrollBars="false"` only when hidden, then `behavior`. A composed VI that asked for
neither exports none, so its export stays as it was; an NI VI almost always has one now. A panel
with ONE scroll bar hidden (no NI VI scanned) exports its place only. An AIXML edit therefore keeps
the window.

**What `lvai_generate_vi` does after composing** (each step run on a copy of both VIs above, Panel
Bounds read before and after): the constant tidy, `lvai_layout_diagram`, a `{LV.Control}` Replace
(controlLook, `lvai_replace_controls` fuse) and the icon kept Panel Bounds and Show Scroll Bars
EXACTLY. **LabVIEW's Clean Up Panel (Arrange FP) moves and resizes the window to fit the
controls**: 300,200 503 x 323 became 25,94 663 x 86; 120,150 400 x 260 became 23,92 701 x 124 (scroll
bars kept). So `lvai_generate_vi` SKIPS the panel clean-up when the trailer names `left`, `top`,
`width` or `height` (step `cleanUpPanel`, `skipped: true`, `reason: windowAuthored`); scroll bars or
behavior alone do not skip it. A `place` trailer skips it too (`reason: placesAuthored`, 2026-12-28), unless the call
says `cleanUpPanel: true`.

### Visible and disabled (measured 2026-12-01)

A control's or indicator's state is authored as attributes:

```xml
<Control _name="Advanced" type="double" visible="false" ... />
<Control _name="Apply" type="bool" disabled="grayed" style="latchWhenReleased" ... />
```

| attribute | values | ddo `objFlags` | VI Server |
|---|---|---|---|
| `visible` | absent / `true`, `false` | `0x8` set = not visible | `Visible` |
| `disabled` | absent / `false`, `true`, `grayed` | none, `0x200`, `0x280` | `Disabled` 0, 1, 2 |

**Where the bits live.** In the CONTROL RECORD's own `objFlags`: the fPDCO wrapper's child `ddo`
(class `stdNum`, `stdBool`, `stdString`, ...). Never the fPDCO's own `objFlags` - those hold the
connector-pane bits `0x10000`/`0x200`/`0x80`, the same numbers with another meaning. Every other
bit of the field is kept; a record without `objFlags` gets one as its first child.

**A typedef instance** (ddo class `typeDef`, the HOLDER) carries `0x8` on the holder and
`0x200`/`0x80` on its BODY - the element of the holder's own `partsList` that is neither `label`
nor `annex` (a DBL typedef's `stdNum`, partID 8010). Written on the holder, LabVIEW READS the
disable bits right, but its next save MOVES them to the body - so the composer writes them on the
body, and the reader accepts both. A `ctl=` typedef control is composed plain and REPLACED from the
`.ctl` afterwards (step `controlLook`): measured on `State Num.ctl`, `{LV.Control} Replace` kept
hidden, Disabled and Disabled and Grayed Out and saved them in LabVIEW's own layout (holder `0x8`,
body `0x200`/`0x280`), so nothing is set again after the replace.

**Evidence.** (a) 316 shipping example VIs scanned; the 7 that carry any of the bits match VI
Server: `Resizable Panel with Splitter Bars.vi` three hidden strings `0x8`; AF Worker
`Actor Core.vi` Worker Type `0x200` -> Disabled 1; Registration Map `Cleaning Service.vi` Hotel
`0x200` -> 1; AF Customer `Actor Core.vi` Make Order `0x280` -> 2. (b) A composed fixture patched
with numerics, Booleans, strings at `0x8`/`0x200`/`0x280`/`0x288` and typedefs (holder `0x8`, body
`0x200`, holder `0x280`) loaded executable, VI Server read every value as written, and after
LabVIEW's Save Instrument every bit stayed - except the holder's `0x280`, which moved to the body.
(c) The same states composed from AIXML (`State Composed.vi`) read back identically through VI
Server, executable. Fixtures and the reading helper: `tests\LabVIEWMCP.Tests\Fixtures\reader\fp-state`,
`experiments\fp-state-measure`, `experiments\mech-action-measure\Read Control States.vi`.

An unknown value (`disabled="yes"`) is refused by the composer and named first by
`lvai_check_aixml` (`frontPanelStateUnknown`); on a `Constant` either attribute is ignored
(`frontPanelStateOnConstant`, a warning). NI's schema has neither attribute (its converter,
removed 2026-12-21, refused the whole document for an undeclared one, Error -2628). Only
top-level controls: an element INSIDE a cluster
has its own record, which AIXML cannot address.

### Hidden label: `labelVisible="false"` (2026-12-25)

`labelVisible="false"` on a Control or Indicator hides its label (bit `0x8` of the label part's
`objFlags`); `"true"` or no attribute is the default, any other value is refused by the composer and
named by `lvai_check_aixml` (`labelVisibleUnknown`). On a `Constant` the default is the other way
round ("The constant tidy is the COMPOSER's"). The reader writes it for every control whose label is
hidden, except under a shown `caption=`, which says so already. Until this day such a label came back
in sight after an edit without a word unless a `place` trailer named the control: of 114 hidden labels in 225 of
NI's examples composed again 19 did (14 VIs), now none. Where a `place`
trailer names the control too, either of the two (`,h` or the attribute) hides the label; to show it,
take both away. Only top-level controls: the labels of the fields inside a cluster are not carried.

### Caption (measured 2026-12-01)

A control's or indicator's caption is authored as attributes:

```xml
<Control _name="speed" type="double" caption="Speed [m/s]" ... />
<Control _name="prompt" type="string" caption="Enter a name" captionVisible="false" ... />
```

| AIXML | caption part | label part | VI Server |
|---|---|---|---|
| no `caption` | none | as it is | `Caption.Text` = the label, `Caption.Visible` false |
| `caption="T"` | text T, shown | hidden (`0x8`) | `Caption.Visible` true, `Label.Visible` false |
| `caption="T" captionVisible="false"` | text T, hidden (`0x8`) | as it is | `Caption.Text` T, `Caption.Visible` false |

**Why this form.** A shown caption replaces the label on the panel; every SHOWN caption in the
vi.lib scan has its label hidden (3 of 3: `Create Directory Recursive.vi` "maximum path length"
captioned "unused", `Append Numeric Table to Report.vi` "measurement system", ...), so one
attribute says both. A hidden caption with its own text exists too (4 in the scan, File Dialog -
LabVIEW Files.vi "prompt"), hence `captionVisible="false"`. A shown caption beside a shown label is
not authorable - the reader writes such a control as `caption=` and a regeneration hides its label.
`caption` is independent of `visible="false"` (the whole control) and of `disabled`. An empty
`caption=""` is refused (`captionEmpty`), and so is `captionVisible` without `caption`
(`captionVisibleWithoutCaption`); on a `Constant` it is ignored (`frontPanelStateOnConstant`).

**Where it lives.** A caption is a PART of the control record's `partsList` (the fPDCO's `ddo`;
for a typedef instance the HOLDER's own `partsList`): class `label`, partID 82, a copy of the label
part (partID 16: masterPart, howGrow, image, colours, `textRec` with its flags and mode) with its
own text and bounds, placed IMMEDIATELY BEFORE the label part - 7 of 7 LabVIEW-saved captions in
500 vi.lib and example VIs (caption index 0, label index 1); `partsList elements=` counts it.
Visibility is `0x8` in each part's own `objFlags`. The box sits at the label's top-left with the
LABEL's height and the width of a panel label of that text (advances + 4). An ordinary control
keeps its own bounds: LabVIEW's save left a 100 px string under its 185 px caption unchanged.

**A typedef holder must contain its caption.** A caption box reaching beyond the holder's bounds
loads, VI Server reads it, and LabVIEW logs `Nonfatal insanity ... Insane Type Definition(102) ...
{graphics} (0x80)` (`Caption TD.vi`); the same VI with the HOLDER's bounds grown to the caption's
right edge loads and reads clean (`Caption TD3.vi`), and `{LV.Control} Replace` of a captioned
control with `State Num.ctl` makes exactly that: it KEPT the caption (shown, label hidden) and
left the holder as wide as the caption's right edge (`Caption Replaced.vi`). So the composer grows
a holder the same way, and a `ctl=` control's caption needs nothing after the replace.

**A new part's uid comes from the composer's own allocation, over BOTH heaps.** A first
hand-written caption took max(front-panel uids)+1, collided with a diagram signal and a zPlane
object, and LabVIEW died on load ("Insane Diagram(3) in BDHP ... {sub}", DAbort, minidump).

**Noise the reader leaves out.** Reading `Caption.Text` through VI Server CREATES a hidden caption
part equal to the label on every control it reads, and the next save writes it (`Caption Saved.vi`
has one on every control). The reader writes `caption` for a SHOWN caption, and a hidden one only
when its text differs from the label.

**Contradicted: "`error in (no error)` carries a caption in every vi.lib VI".** A front-panel
recipe said so; on LabVIEW 2026 the scan found 264 `error in (no error)` controls and 0 with a
caption part - probably files once read through VI Server, as above.

**Evidence.** (a) The vi.lib/example scan (`experiments\fp-state-measure\scan_captions.py`) and VI
Server agree on every caption read. (b) Captions patched into a composed VI (`Caption Patched.vi`)
loaded clean, read back as written, and LabVIEW's save kept text, flags, bounds and part order
(`Caption Saved.vi`). (c) `Caption Composed.vi`, composed from AIXML - three shown captions, a
hidden one, one beside `disabled="true"`, an indicator - is executable, VI Server reads every
caption and visibility as written, LabVIEW's log has no insanity line for it, and the reader
writes the attributes back. Fixtures: `tests\LabVIEWMCP.Tests\Fixtures\reader\caption`; reading
helper `experiments\mech-action-measure\Read Captions.vi`. NI's schema has neither attribute.

### Tip strip (measured 2026-12-24)

```xml
<Control _name="Enter" type="bool" tipStrip="Confirm your entry (E)" description="Sends the text." ... />
```

The tip strip is the SECOND string of the object that holds the control's description. As
LabVIEW 2026 saved it after VI Server wrote `Tip Strip` and `Description`:

| on the control | `<description class="cLStrObj">` |
|---|---|
| neither | one string, `[NULL]` |
| description only | one string (a tip strip once written and emptied: two, the second `[NULL]`) |
| tip strip only | two strings, the first `[NULL]` |
| both | description, then tip strip |

It sits before the record's `typeDesc`; for a TYPEDEF instance on the body inside the holder, for a
cluster on the cluster's own record, and each field of a cluster has its own. `lvheap.set_help` and
`read_help` are the one place that knows this; the composer, the reader and
`scripts/pylv-set-control-help.py` use them. Text is Windows-1252; on a `Constant` the attribute is
ignored (`frontPanelStateOnConstant`). A field of a cluster has no AIXML element, so neither its
tip strip nor its description can be authored here.

**A quote goes into the heap text RAW.** Until 2026-12-24 the composer wrote a quote in a control's
description, in a listbox item and in two labels as `&#x22;`. pylabview decodes control characters
only, so LabVIEW showed the seven characters - and our reader turned them back, so every round trip
of our own looked right. Read through VI Server after the fix: `Ring "tip" 5 €`, a line break,
`&` and `<x>` as written. The reader still takes an old file's `&#x22;` for a quote.

An EXISTING VI takes both texts with `lvai_set_vi_descriptions` `controls`, fields included, in the
file (`docs/lvclass-creation.md` §10c). Until 2026-12-24 the reader dropped a tip strip, so an
export, edit and regeneration lost it. Fixture, saved by LabVIEW:
`tests\LabVIEWMCP.Tests\Fixtures\reader\tip-strip`.

### Display format (measured 2026-12-01)

A numeric control's or indicator's display format is authored as one attribute:

```xml
<Control _name="Register" type="uint16" format="%x" ... />
<Indicator _name="Power" type="double" format="%.1f VA" ... />
<Control _name="Gain" type="double" format="%.2f, max: 10" ... />
```

**Why this form.** The whole Display Format of a numeric - Format, Precision, Digits, SI/hex,
the text around the number - is ONE string in the file, and LabVIEW derives the rest from it:
VI Server's `Numeric Text.Format String` equals the file's string on every top-level numeric
compared (16 VIs, helper `experiments\mech-action-measure\Read Numeric Formats.vi`), and
`Format`/`Precision` follow (`%.2f` -> 0/2, `%.2p` -> 8/2 SI, `%#.3g` -> 9/3, `%x` -> 5,
`%b` -> 3, `%o` -> 4, `%.3e` -> 1/3; `%.1f VA` -> 9/0 - the unit text maps onto neither, the
string is what counts). So the attribute is the string, spelled as LabVIEW's own Format String.
NI's AIXML has no such attribute (none on 7 911 controls of the cached exports).
The value is TEXT like `description`: a raw comma and colon (the reader writes `\2C`, `\3A`), and
a `<` - LabVIEW's time format `%<...>` - as `&lt;` like any XML attribute.

**Where it lives.** The `<format>` of the control record's number-label part (class `numLabel`,
partID 10) in its `partsList`; for a typedef instance the BODY's number label (the holder's
`partsList` element that is neither `label` nor `annex`). pylabview writes it quoted (`"%.2f"`);
a 4-character and a longer string round-tripped alike. Without `format` the composer writes what
it always wrote - `%.0f` on an integer, `%#_g` on floating point (`adapt_numeric`, the donor
parts) - and the reader writes `format` only when the string differs from that default, so a
plain export stays clean. The default is per type: `%.0f` on a double is written back as `format="%.0f"`.

**What takes it.** A plain numeric (record class `stdNum`) of `int8` ... `uint64`, `single`,
`double`, `extended`, and a floating-point number with a unit (`double{m}`). An enum, a complex or
fixed-point number, a slide, knob or ring carries a number label of its own that was NOT
measured: `format` there is refused (`formatNotNumeric` in `lvai_check_aixml`, by name in the
composer), and so is an empty string or one with no conversion (`formatInvalid`). The check is
deliberately minimal: a `%` followed by flags, width, precision and one of `f e g d x o b u p`,
or `%<`, somewhere in the string - LabVIEW keeps free text around it. On a `Constant` it is
ignored (`frontPanelStateOnConstant`). A string the composer would refuse is never exported.
Units are not touched: NI's `Numeric with Units.vi` keeps them out of the format string (`%.1f`),
and `%.1f VA` is text, not a unit.

**Integers.** `%x`, `%b`, `%o`, `%d` on int32/uint8/int16 composed, loaded executable, and VI
Server read them as written (Format 5, 3, 4, and 9 for `%d`). The corpus carries `%d` 133 times,
`%.0x`, `%.0b`, `%.0u`.

**Typedefs.** A `ctl=` control is composed plain with its format and REPLACED from the `.ctl`
afterwards (step `controlLook`):

| `.ctl` | format after `{LV.Control} Replace` |
|---|---|
| plain typedef (`State Num.ctl`, `%#_g`) | the control's OWN (`%.3f`, `%.2p` kept) |
| STRICT typedef (`State Num Strict.ctl`, `%.4f`) | the `.ctl`'s (`%.1f` and `%.2f` became `%.4f`) |

So on a strict `ctl=` instance `format` is lost; `controlLook` names it (`formatKept: false`,
`formatBefore`, `formatAfter`, `formatNote`) and sets nothing back - set the format in the strict
`.ctl`. **Contradicted: "a strict typedef instance takes its `.ctl`'s format and LabVIEW replaces
any other on load".** A strict instance patched to `%.2f` beside its `.ctl`'s `%.4f`
(`Format Strict Saved.vi`) loaded executable, VI Server read `%.2f`, LabVIEW's save kept `%.2f`,
no line in its log - LabVIEW 2026 does not re-sync a strict instance's format on load; only the
Replace brings the `.ctl`'s. A plain typedef instance with its own format (`%.3f`, `%_4g` on
`State Num.ctl` instances) loads and saves as written too. The reader writes a strict instance's
format as it finds it.

**Evidence.** (a) 602 numerics in 232 vi.lib/example VIs carry 21 distinct strings (`%.0f` 208,
`%#_g` 135, `%d` 133, `%#.6g` 45, `%0.0f` 16, ...; `experiments\fp-state-measure\scan_formats.py`).
(b) Formats patched into a composed VI (`Format Patched.vi`: `%.2f`, `%.2p`, `%.1f VA`, `%#.3g`,
typedef instances `%.3f`, `%_4g`; `patch_format.py`) loaded as written and LabVIEW's Save
Instrument kept every one (`Format Saved.vi`). (c) `Format Composed.vi`, composed from AIXML - int32
`%x`, uint8 `%b`, int16 `%o`, int32 `%d`, double `%.2p`, `%.1f VA`, `%.2f A, max: 9`, an indicator
`%#.4g`, single `%.3e`, extended `%.5f`, and two numerics with no format - is executable, VI Server
read every string as written (the two without: `%#_g`, `%.0f`), and the reader writes back exactly
the twelve formats. (d) `Format Composed TD.vi`: the same after the Replace in the table above.
LabVIEW's log has no line at all for any of these loads, saves and replaces. Fixtures:
`tests\LabVIEWMCP.Tests\Fixtures\reader\format`.

### Unit (2026-12-25)

`unit="ft"` on a Control, Indicator or Constant whose type has a unit (`double{m}`) is the unit its number is SHOWN and typed
in; `value` stays in the type's base units. Without it a control shows the base units (`m`; `K` for `Cdeg`) and a constant shows
none. The reader writes it where the shown unit is another. The composer refuses an empty one and one on a type with no unit; it
does NOT check that LabVIEW knows the unit or that it fits the type. A unit on a field inside a cluster is not carried.

### A control's palette look: `look=` (measured 2026-12-08, issue #186)

A Boolean's, a ring's and, since 2026-12-29, a number's palette object is authored as one attribute:

```xml
<Control _name="stop" type="bool" style="latchWhenReleased" look="Stop Button" ... />
<Indicator _name="Lamp" type="bool" look="Round LED" ... />
<Control _name="Speed" type="uint16" items="Off,Slow,Fast" style="Ring" look="Menu Ring" ... />
<Control _name="Level" type="double" look="Tank" scale="0,2500,500,100" ... />
```

**`palette="Silver Stop Button"`** (2026-12-28, issue #325) names an object of NI's Silver or Fuse palette
instead, built from NI's own `.ctl` in this installation - its look only, no link. The reader writes it for a control whose
drawing is one of them. A name this installation does not have is composed in LabVIEW's own look, with a `NOTE` line.
`look` beside it is the stand-in. Since 2026-12-29 it also holds for extended and complex numerics, arrays of any number of
dimensions, graphs and charts with any data their kind takes, listboxes with several selected rows, and beside an array's
`ctl=`; until then these came in LabVIEW's own look.

**The symptom.** Issue #186: an export and regeneration turned a Modern Menu Ring into a Text Ring
and a Modern Stop Button into a plain button without "STOP" - and said nothing. The export had no
way to say which palette object a control was.

**Where it lives.** LabVIEW keeps every Boolean as ONE object class (`stdBool`) and every ring as
one (`stdRing`); which palette object it is, is the `rsrcID` of the control record's `annex`
part. That id is the palette object's STYLE ID - the value LabVIEW's own `New VI Object` style
ring gives the name (read off that ring in an export of NI's `Creating New VI From Scratch.vi`).

| look (case ignored, ` (modern)` may be left out) | class | style id |
|---|---|---|
| Push Button - the default control | stdBool | 21001 |
| Rocker, Vert Rocker | stdBool | 21002, 21740 |
| Round LED (modern) - the default indicator, Square LED (modern) | stdBool | 21012, 21013 |
| Horizontal / Vertical Toggle Switch (modern) | stdBool | 21700, 21005 |
| Slide Switch, Vertical Slide Switch (modern) | stdBool | 21011, 21741 |
| OK Button (modern), Cancel Button (modern), Stop Button | stdBool | 21738, 21739, 21230 |
| Text Ring (modern) - the default ring | stdRing | 21601 |
| Menu Ring (modern) | stdRing | 21600 |
| the Classic and System Booleans and rings, e.g. OK Button (system), Checkbox (system), Round LED (classic), Text Ring (classic) | stdBool, stdRing | 31xx, 219xx, 30xx |
| Vertical / Horizontal Fill Slide, Pointer Slide, Slide, Progress Bar, Graduated Bar, Tank, Thermometer - (modern), (classic), (system) | stdSlide | 210xx, 211xx, 219xx, 30xx |
| Knob, Dial, Gauge, Meter - (modern), (classic) | stdKnob | 21000, 21732, 21009, 21008, 30xx |
| Horizontal Scrollbar, Vertical Scrollbar | scrollbar | 21110, 21111 |

The table names the kinds; the 97 names themselves are in the message of `lookUnknown`. The looks beyond the first
fourteen came on 2026-12-29 (issue #325): a slide lying down came back standing (some 45 in NI's examples), a knob as a
plain number, an OK Button (system) as a Push Button (91).

`aixml2vi.CONTROL_LOOKS` is the authority; `aixml_lint.CONTROL_LOOKS` and `ControlLooks.Names`
are held equal to it by `ControlLookTests`. Left out on purpose: Enum (21605; `type="enum"`),
Pict Ring and Text & Pict Ring (21602, 21603: a picture per item), Radio Buttons (22001: a
cluster), and Menu-Popup Ring (3017): LabVIEW 2026 ended with 0xC0000005 while loading a VI composed with it.

**The parts.** The composer builds a look from a part cut off a real panel object:
`fpdco__<class>@<id>__<ctl|ind>__<type>.xml`. The Modern objects exist in no `.ctl`, and NI's
examples hold few of them (a scan of 600 found no Stop Button), so LabVIEW drew them:
`scripts\aixml-pylabview\make_look_donor.py` writes a helper that makes a new VI, places one
object per style id with `New VI Object` (owner = the VI) and saves it; `harvest_parts.py --clean
parts "<donor>.vi"` then files every object whose id is catalogued. One direction is enough: the
composer flips a part (a Round LED CONTROL comes from the indicator part, a Stop Button INDICATOR
from the control part, both loaded and executable).

**The mechanical action stays in `style=`.** A Stop Button's part latches; with `look=` and no
mechanical-action `style` the composer clears the action bits (Switch When Pressed, as without
`look`), so `look` never changes behaviour in silence.

**Refused** by name in the composer and in `lvai_check_aixml`: an unknown look (`lookUnknown`,
the message lists the known ones), a Boolean look on a non-Boolean and a ring look on anything
but `style="Ring"` with `items`, a slide's or knob's on no number (`lookWrongType`), `look=""`. On a `Constant` it is ignored
(`lookOnConstant`, warning). NI's schema has no such attribute.

**The reader** writes `look=` for every catalogued look except the class default, so a plain
export stays clean. A Boolean, ring, slide or knob whose look is NOT catalogued (a
Pict Ring, until 2026-12-29 every System and Classic object) gets a note in the export, `<!-- vi2aixml: look not carried:
Control 'a' is Pict Ring (modern) (style id 21602), ... -->`, and the conversion's answer names it under
`lookNotCarried` with `lookNote`: composed again it is the default Boolean or Text Ring. Such a
panel is kept with `lvai_graft_diagram`, not regenerated.

**Evidence.** (a) `Palette Looks.vi`, made by LabVIEW through the helper - the fourteen looks plus
OK Button (system) 3130 and Menu Ring (classic) 3018: the reader writes every catalogued look,
none on the defaults, and until 2026-12-29 two notes for the last two. (b) Each of the twelve Boolean looks and the Menu Ring,
composed alone (control, and indicator by flip), loaded executable. (c) `Looks Composed.vi`, a VI
composed with a Menu Ring control and indicator, a Stop Button indicator and a Round LED control:
executable, it RAN, the reader writes the looks back exactly, and a panel image (`FP.Get Image`)
of it beside the original showed the same objects - a drop-down Menu Ring, a STOP button, a round
LED. Fixtures: `tests\LabVIEWMCP.Tests\Fixtures\reader\looks`.

**Seen on the way, not fixed:** a ring with `items=""` composes to a BROKEN VI, with or without
`look=` (bisected on the round trip of the issue's VI); with items it is executable.

**Fixed on the way (2026-12-08):** a ring or enum could not be DRIVEN. Both signal helpers
(`lvai_run_for_ms.xml`, `lvai_signal_running.xml`) chose the conversion by Class Name and knew
Boolean, String, Path and Digital only, so a Ring and an Enum went to Unflatten From XML - a
signal `"2"` or `"Fast"` answered Error 1103 on `signalsJson` and on `lvai_running_vi`'s signal
step. Each now has a Ring and an Enum frame: the text is looked up in the control's `Strings []`,
else read as a number. And an INPUT named by a ring item was refused before the run ("not a whole
number"): a ring's items are not in its type, so the run route folds them in for INPUT only
(`PanelItem.InputType`, `uint16{Off,Slow}`) where the ring's `values` are its indices - a ring with
other values still takes its number. Measured on the demo VI `C:\temp\LookDemo\Look Demo.vi`:
`Speed` signalled `2`, `Fast`, `Slow` and input `Fast`, `Mode` signalled `Auto` and `1`; an enum
signalled `Fast` and `1` read 2 and 1. `RingSignalTests`.

### The text on a button and the name a node shows: `buttonText=`, `nodeLabel=` (measured 2026-12-28, issue #325)

```xml
<Control _name="stop" type="bool" look="OK Button" buttonText="Stop Server" ... />
<Control _name="push" type="bool" buttonText="OFF,ON" ... />
<Node _name="Bundle By Name" nodeLabel="DQMH_BBN" ... />
```

**The symptom.** An export and regeneration turned "Stop Server" into "OK", and took the names off the diagram that
somebody had made visible - both without a word.

**`buttonText`** is the text ON a Boolean Control or Indicator, whatever its label says: one text for every state, two for
off and on, or four (off, on, and both while pressed). A comma inside a text is `\2C`; `""` shows none. The export writes it
only where it is not the palette object's own ("OK", "Cancel", "STOP"). In the heap it is a `multiLabel` part (partID 22)
beside the look, all state texts in its `buf`; LabVIEW centres it on the button's face, on an OK Button drawn with an icon at
5/8 of its width (603 Booleans in 130 of NI's examples). The composer widens the button where the text needs it.

**`nodeLabel`** is the name a `Call`, a `Node` or a `Structure` SHOWS above itself - not the subdiagram label inside a
structure, which is `label=`. 85 are shown in the same 130 examples. It is more than decoration in a DQMH module: Delacor's
scripting finds nodes by such names (`DQMH_BBN`, `DQMH_FSS`, `DQMH_NANCASE`). Every node has the label, hidden; without one
the composer writes it as LabVIEW saves it.

`lvai_edit_vi` changes both in the original file. `lvai_check_aixml`: `buttonTextInvalid`, `nodeLabelInvalid`.
`nodeLabel=""` is for a Property or Invoke Node with `link=` alone (2026-12-30): its own name is hidden, as LabVIEW leaves
most linked nodes.

### What a control shows, its limits and its scale: `show=`, `hide=`, `limits=`, `scale=` (2026-12-29, issue #325)

```xml
<Indicator _name="Data" type="array{double}" style="graph21703" hide="Plot Legend" ... />
<Control _name="Gain" type="double" look="Horizontal Pointer Slide" limits="0,100,5" scale="0,100,20,5" show="Digital Display" ... />
<Indicator _name="Level" type="double" look="Vertical Fill Slide" scale="1,1000,10,1,log" ... />
<Indicator _name="Samples" type="array{double}" show="Vertical Scrollbar" hide="Index Display" ... />
```

**The symptom.** Of 97 graphs in 45 of NI's examples 75 came back with an empty box above the plot, a slide without its
number, an array without its scroll bar, and every slide and knob from 0 to 10 whatever its scale had been: 315 of 387.
None of it was said.

**`show`, `hide`** list what LabVIEW's menu *Visible Items* calls so and what differs from the usual:

| control | items | shown when nothing is said |
|---|---|---|
| graph, chart | Plot Legend, Digital Display (a chart's), Graph Palette, X Scrollbar, X Scale, Y Scale | Plot Legend, X Scale, Y Scale |
| slide, knob | Digital Display, Scale | Scale (a progress or graduated bar: none) |
| array | Index Display, Vertical Scrollbar, Horizontal Scrollbar | Index Display (Silver and Fuse numeric and string arrays: Vertical Scrollbar) |
| listbox, table, tree | Vertical Scrollbar, Horizontal Scrollbar | as in the palette |
| number / string | Radix / Display Style | none |

`Digital Display 3` is one for each of a chart's three plots. In the heap an item is the hidden bit (`0x8`) of one part or
of several (`panel_objects.VISIBLE_ITEMS`). A hidden scroll bar lies inside the cells' last 17 px, a shown one beside them,
and the frame reaches round it: 190 of 190 arrays, lists and tables. An item a control does not have is left out with a
`WARNING` line where it is to be shown. Where a digital display or a legend was dragged to is in the `place` trailer:
`d<top>,<left>s<height>x<width>` and `g<top>,<left>`, from the body's top left. NOT carried: the names in a plot legend.

**`limits`** are the data entry limits: least, greatest and, if wanted, increment; an empty place is the type's own (`"0,"`).
What LabVIEW does with a value outside them (coerce or ignore) was not found in the file and is not carried.

**`scale`** is least, greatest, the distance of the marks and of the small ones, and `log` for a logarithmic one; the last two
may be left out. The export always writes it whole. In the heap: `scaleDMin`, `scaleDMax`, `scaleDIncr`, `scaleDMinInc`,
`scaleFunIdx`. A knob's scale turns about `scaleCenter`, an ABSOLUTE place on the panel: the middle of the body on 60 knobs,
dials and gauges, far below it on a meter. Until 2026-12-29 a composed gauge had neither scale nor needle, and a meter's
stood above its housing. NOT carried: a turn of the scale other than the look's own (8 knobs in NI's examples).

`lvai_check_aixml`: `visibleItemUnknown`, `limitsInvalid`, `scaleInvalid`.

### What the user forum saw on generated diagrams, and what answers it (2026-11-11)

Measured on one probe document (`experiments\forum-2026-11-11\display-probe.xml`) generated on
both backends - both drew the same:

| reported | measured | now |
|---|---|---|
| constants carry labels nobody needs | every constant's label shown, its `_name` as text | `lvai_generate_vi` step `tidyConstants` hides each label (the composer since 2026-12-04; before that the helper `lvbd_tidy_constants.xml`; before the layout); the TEXT stays, so `lvai_swap_subvis` and the typedef binders still find a constant by it |
| a white-space string constant looks empty | a space and a tab drawn as blank boxes | the same step switches a string that is only white space to `'\' Codes Display` (`\s`, `\t` visible) |
| an array constant shows one element, no count | one element plus the index display | the same step shows every element, 1 to 20 (`Number of Columns` - the 1D constant is horizontal) |
| a cluster constant takes room nobody needs (the user, 2026-12-08: "Konstanten im Block Diagram nur als Icon darstellen - den genauen Inhalt muss ich nicht sehen") | every cluster constant composed expanded, its fields on the diagram | the composer views EVERY cluster constant as an icon, 16 x 22, in its own frame colour - see "Cluster constants as icons" below. Arrays stay sized |
| the error constant is PINK, even as an icon | NI's own converter writes it pink too; NI's examples draw it as a brown icon | the composer writes an error-cluster constant as NI does: `objFlags` 0x10000000 (View Cluster as Icon), frame part (partID 9) `fgColor` 007F7F00, 16 x 22. The flags ALONE gave a pink icon. |
| a numeric-only cluster constant has a PINK frame (2026-12-07: "Use the correct cluster type for numeric only data (the brown border)") | the frame colour is the frame part's (partID 9) `fgColor`, saved in the file, not derived from the type on load; the composer kept the donor's pink 00FF00FF for every cluster. NI's examples save 00993300 on `{double,double}`, `{uint16,int16}`, `{uint32,uint32}`, pink on any cluster with a bool or string | the composer writes 00993300 on a cluster constant whose fields are ALL numeric scalars, nested clusters included as their own constants. A cluster that HOLDS a cluster stays pink: LabVIEW draws its wire and terminal pink (rendered on LabVIEW 2026), while a flat numeric one gets a brown wire and terminal. An array constant's cluster element is not recoloured (not measured). |
| a GREEN stop terminal | a `stop` Condition draws red on both backends; green is `value="continue"` (continue while true) | nothing to fix; write `stop` and drop the `Not` in front of it |
| `Less?` against a constant 0 labelled "Zero" | composed as written | `lvai_check_aixml` warns `primitiveForConstant` and names `Less Than 0?` (and kin, and `Increment`/`Decrement` for +1/-1) |
| status unbundled, then `Not` | composed as written | `lvai_check_aixml` warns `errorStatusUnbundled`. MEASURED: an error cluster wired straight into `Not`, `Or` and a While Loop's `stop` terminal composes and runs, reading `status` (with an error: Not false, Or true; the loop stops at once). A Case Structure with `Error` / `No Error` frames did NOT compose ("Selector values are not unique"), so the rule leaves the Case selector out |

Two traps the tidy helper hit, both in its own description: closing a cast object reference
inside the loop is harmless, but **Save.Instrument and the VI's Close Reference must wait for the
loop** - without that data dependency they ran beside it and every later cast was Error 1055,
on some runs from the first constant on.

### The constant tidy is the COMPOSER's (2026-12-04)

The `tidyConstants` step no longer runs `lvbd_tidy_constants.xml`: the
composer tidies every diagram constant while it writes the VI, and the step reports its line
`constants tidied: H of N labels hidden, S strings as codes, A arrays sized, ...` (`composed: true`).
No LabVIEW save, so a VI kept for an older LabVIEW is tidied too (it was in `savingStepsSkipped`
until that day). `AIXML2VI_NO_TIDY=1` switches the composer's tidy off.

**A constant does not decide how wide the diagram is** (2026-12-30): a string is wrapped at 400 px, and an array shows as many
elements as fit into 480 px. The value is untouched; LabVIEW shows the rest when the constant is pulled open. A cluster ELEMENT
higher than 300 px has its fields in several columns (2026-12-31, `docs/diagram-size.md` §7).

**`labelVisible="true"` on a `<Constant>` keeps THAT constant's label shown** (2026-12-15): the
tidy leaves its label as composed - inline, left of the value, LabVIEW's default place for a
constant's label - and hides every other one; the report line counts it last (`L labels shown (labelVisible)`).
`"false"` or no attribute is the default. Any other value is refused by the composer and named by
`lvai_check_aixml` (`labelVisibleUnknown`); `label=` on a Constant is no attribute and only warned
(`labelOnConstant`) - the gap report of 2026-12-14 wrote `label="visible"`, which the composer
dropped in silence, and until this attribute the only switch was the server-wide
`AIXML2VI_NO_TIDY`. The reader
writes it back for every constant whose label is shown (later the same day; until then an AIXML
edit of such a VI hid the label again, found on PCTests2's queue-name constant).
What LabVIEW's helper changes, measured file for file on 12 constant kinds and 7 arrays, and
what the composer now writes:

- **label hidden**: `objFlags |= 8`; every part, the label included, moves LEFT by dx, the ddo's
  left edge moves RIGHT by dx (its right edge stays), and its bottom becomes top + the largest
  bottom of the parts that are not the label. dx is the smallest left of the parts other than the
  label (partID 16) and a string's display marker (partID 15, unless it is the only one). A
  cluster constant's `paneHierarchy` bounds and `docBounds` move by -dx too; an array's element
  moves by -dx.
- **a string of only white space** (space, tab, CR, LF): the text part (partID 11) gets
  `objFlags |= 0x1000000` and `textRec/mode` low three bits 1 - `'' Codes Display`. The composer
  writes it as ONE line of codes (`
`, `	`, `\s`), where LabVIEW's helper kept the line breaks.
- **1D array**: n = element count clamped to 1..20 elements shown. Parts 28 and 38 widen, 39 and
  44 move, the frame (part 9) and the ddo's right grow, each by (n - 1) element widths. What LabVIEW
  DRAWS is `nRC - oRC + 1` elements, not the bounds: with `nRC = oRC` the widened array still shows
  ONE element. The composer sets `nRC = oRC + (n - 1)` (horizontal) - the renders show 2, 6, 20 and
  20 for arrays of 2, 6, 20 and 25 elements.

Not done by the composer: a 2D array keeps one element shown; an array element's hidden label
part, which LabVIEW adds, is left out (no visible difference); a Boolean's `MinButSize` is not
recomputed. A two-digit `uint8` element or a long string in an array element is clipped by the
element width - LabVIEW's helper did the same. Tests: `ComposerTidyAndIconTests`.

### What lies on the front panel beside the controls (2026-12-25)

AIXML has no element for a free text, a line, a box, a tab control's pages or a control's place. Until
2026-12-25 an edit (export, change, compose) lost all of it without a word. Over the 1607 VIs of NI's LabVIEW
2026 examples: 1347 free texts in 794 VIs, 368 lines, boxes and pictures in 122, 88 groups in 43, 62 tab
controls with 215 pages in 58 (none inside another, none a typedef), splitter bars in 4.

The reader writes them after `</VI>` and the pylabview composer builds them again:

```xml
</VI>
<?lvmcp place at="4201:100,40 4202:100,240,h"?>
<?lvmcp paneltext z="0" bounds="10,20,60,400" segments="[[&quot;Overview&quot;, &quot;bold&quot;], [&quot;: what it does&quot;, &quot;&quot;]]"?>
<?lvmcp paneltext z="2" bounds="95,180,130,200" text="+" style="size:36"?>
<?lvmcp panelshape z="4" bounds="80,10,140,420" image="-303" flags="1" colours=",00B3B3B3"?>
```

- **`place`**: `<uid>:<top>,<left>` per control, front to back (`s0:` is the first `subpanel` trailer), then what differs
  from the composer's own: `,s<height>x<width>` the size, `,l<top>,<left>` the label's place from the body, `,h` a hidden
  label. The point is the top left of the control's BODY, not of its label. Since 2026-12-28 every export has it
  (0.7 % more text over NI's examples); until then only a panel with a text, shape or tab control, and without sizes.
  Without it the controls stand in the composer's columns. A control the edit adds has no entry: it goes below the rest.
- **A cluster's fields and an array's element** have entries of their own, `<uid>.<field number>` and `<uid>.e`, nested
  as deep as the type (`4201.0.2`, `4201.e.1`), placed within the cluster. Renumbering a uid takes them along.
- **`paneltext`**: `text` with one `style`, or `segments`, a JSON list of [text, style]. A style is any of
  `bold`, `size:<n>`, `font:<name>`, `color:<8 hex digits>`; `kind:` and `weight:` are font numbers carried as they
  are. A line break is `\0A` in `text`, `\\n` in `segments`. `bounds` is top, left, bottom, right: the box does not
  grow with a longer text. `record` and `colours` appear only where they are not the usual ones.
- **`panelshape`**: a line or box, `image` LabVIEW's own drawing by its negative number. A LINE (-233, -235, -501
  to -504) also has `line="<header>:<y>,<x>,<y>,<x>"`, its ends from the box's top left; LabVIEW keeps them in a
  `PICC` section of 12 bytes. Without it the VI is broken, so the composer refuses such a shape.
- `z` is the place from the front among all of these. A key without `="..."`, a style word or a place that cannot
  be read refuses the document.
- Coordinates are the panel's as SHOWN. NI's panes start at (46, 0) in most examples; a text or line counts from that
  corner (hence texts at -35), a control does not, and both move with the scroll position. Until the control's part
  of this was seen on a composed panel, every control of such a VI stood 46 px too low beside its texts.

**Pictures, groups, splitter bars, clusters** (2026-12-30; until then named as not carried). Copy these lines as an export
wrote them; an edit that takes a control away takes it out of them too:

- `panelshape picture="DSIM:<16 hex digits>"` - an embedded picture, by its content. The bytes stay in the VI that
  `<?lvmcp picturesource from="C:\...\Main.vi"?>` names, so that file has to be there when the document is composed.
- `<?lvmcp group members="87 z1 s0 g0"?>` - uids, drawn objects by `z`, sub panels, earlier groups.
- `<?lvmcp panes objects="87 z0;91 s0" fits="1:s0" tree="..."?>` - the panes a splitter bar makes, first to last, and what lies in
  each; `fits=` names the object that fills its pane.
- `paneltext` and `panelshape` with `inside="<control uid>:<n>"` lie in a cluster (its n-th frame, the outer one 0). A LINE there is
  only noted.
- `<?lvmcp innerunit uid="4201" number="0" unit="degC"?>` - the unit shown on the n-th number inside a cluster, array, map or set.
- `<?lvmcp inneraction ...?>` - the switch or latch action of the Booleans inside a cluster, in the order of its elements.

**What is not carried is named**, one line each, `<!-- vi2aixml: panel not carried: ... -->`, and in
`panelNotCarried` with `panelNote` in the answers of `lvai_convert_vi_to_aixml` and `lvai_convert_vis_to_aixml`:
a line inside a cluster, a drawing inside a radio button group (which comes back as a plain enum).
`linkNotCarried` with `linkNote` names link blocks of the file that could not be read, and the nodes (a Shared Variable) that
would come back not linked: edit such a VI with `lvai_edit_vi` and `regenerate: false`.

**Tab controls are composed with their pages** (since 2026-12-29). The export has `<?lvmcp tab uid= size= look= ...?>`
and `page="<tab uid>:<page>"` on the other trailers. The environment variable `AIXML2VI_TABS=0` composes the bare enum, as
was the rule until then: LabVIEW 2026 had ENDED while loading a copy, twice on 2026-12-25, with no dump and no line in its
log, and this text said that no copy had been loaded since. Three faults, each found by loading in a LabVIEW process of
its own:

- the objects moved onto the pages were still counted on the panel (`zPlaneList` said 44 elements and held 2). With that
  put right the first of the two, Programmatically Manipulate a Tab Control.vi, loads;
- the row of tabs names the chosen page (`index` of part 99, absent for the first), and the parts of the looks 3330 and
  3331 and of the indicator brought their donor's 7, 3 and 5. Past the last page LabVIEW never finished loading (Channel
  Basics Lesson 3.vi, two pages: 90 s of processor time, no window). It is left out now, so the first page is shown;
- the part of look 3331 stands on two rows of tabs, and the page began 21 px too high.

All 58 of NI's examples with a tab control that compose were then loaded, each in a LabVIEW process of its own: every one
opened its panel, among them Numeric Functions.vi, the second of 2026-12-25.

**Two ways to a broken VI, both found by loading** (LabVIEW 2026, copies beside their originals): a line without its
`PICC` section (Weather Simulator.vi), and a text whose first run is in the plain style written as an empty leaf -
LabVIEW writes `ScopeInfo="0"` on every one of the 105 in NI's examples (Intensity Graph and Chart Data Types.vi).
Since the fix 40 copies of NI's examples with free texts, lines or boxes load executable, as their originals do.

**How a control is resized** (2026-12-28, read off NI's files and seen in LabVIEW): each part follows its `howGrow` bits -
stretched, held at the far edge, or centred. An array shows WHOLE elements only, or LabVIEW logs
`Insane Type Definition {graphics}`. A graph's axis stays at its side of the plot, and its tick marks (parts 40 and 45, a
`PICC` in ABSOLUTE coordinates) move along: left behind, LabVIEW drew the plot too small.

**Not carried and not named:** a graph's plot names and the rows of its legend, bold scale names, extra scales. This list
named the control's SIZE and its label's place until 2026-12-28, a slide's digital display until 2026-12-29 (`show=`).

**A part's font is named, not numbered** (2026-12-29). A text in the heap has a `fontid`, a number into the VI's own `FTAB`, and
a shipped part came with its donor's. In the composed VI number 2 is the BOLD application font: every composed graph said
"Amplitud" and "Tim", and the longer names of the Classic Booleans were cut. NI's own graphs have plain axis names. A part now says
what its numbers meant (`fonts="1=font:2;2=font:1"`, 1 the system font, 2 the dialog font), `harvest_parts.font_styles`
writes that, also for an object cut from a `.ctl`, and `instantiate` looks the font up in the VI's table or adds it. For some 25 graph
parts whose donor no longer exists the font was inferred from the width of their label, which is that of plain text.
A text in font 0 has no `fontid`, and a run left with nothing in it must say so (`ScopeInfo="0"`): written as an empty leaf it cost the
panel ("Could not load front panel", Register For Hotel.vi and Multi Channel PID.vi, two of the first 14 loaded; of 40 more drawn at
random after the fix all loaded).

**Clean Up Panel** moves texts and shapes with the controls that are off the pane, as one block, below the
others (`docs/panel-layout.md`); it is skipped where the `window` trailer names the window, as nearly every NI
export does.

### A global VI: `<?lvmcp global?>` (2026-12-28, issue #320)

After `</VI>`, the document is a global: controls and indicators only, no diagram, no pane. The variables keep the
document's order. Code in it is refused.

### A reference to a sub panel (2026-12-28, issue #320)

`<Node _name="VI Server Reference" type="{LV.SubPanel}" outputs="View:4201.View"/>` with `<?lvmcp subpanel name="View"
bounds="10, 10, 200, 300"?>` after `</VI>`: AIXML has no element for the sub panel itself. The output (or `element=`)
names it.

### Cluster constants as icons (2026-12-08)

The user switched three cluster constants of a generated ATM main VI to View Cluster as Icon by
hand (a cluster of nine control references, a `Timeout` cluster, a cluster of Booleans with an
index) and wanted every generated diagram so: the content need not show, the room is worth more.
LabVIEW 2026 saved those three, beside seven left expanded in the same file, as:

- the ddo's `objFlags` gain `0x10000020` (NI's error constant carries `0x01000000` as well - kept
  there only);
- the object is 16 x 22; frame part 9 `(0, 0, 16, 22)`, inner part 28 `(3, 3, 13, 19)`; the label
  part stays where it was (hidden);
- the pane: `bounds` equal to part 28, its `objFlags` lose `0x4`, its scroll-bar parts 39, 38, 44
  and its own part 28 at `(0, 16, 10, 33)`, `(10, 0, 27, 16)`, `(10, 16, 27, 33)`, `(0, 0, 10, 16)`;
- `savedSize` holds the EXPANDED object's box (an expanded cluster carries a placeholder there);
- the frame colour is unchanged: pink, brown for a numeric-only cluster;
- the fields' own objects are not touched.

The composer writes exactly that for every cluster constant (`_cluster_icon_look`; the error
constant goes through it too, in its brown). Measured: the flag ALONE already draws the icon,
but leaves the expanded box around it - the size is what frees the room. Rendered on LabVIEW 2026:
an error constant into `Merge Errors.vi` (brown), a cluster holding a cluster and a cluster as
`Bundle By Name`'s type (pink), a `{double,int32}` (brown); every probe executable, one diagram
200 -> 154 px high. The tidy line reports `C clusters as icons` (`clustersAsIcons` in the step).
`AIXML2VI_NO_CLUSTER_ICON=1` composes them expanded, for a measurement - the composer's worker is
persistent, so the variable must be set where the SERVER starts.

**Arrays are NOT viewed as icons**: the same flag on an array constant's ddo changed nothing in
LabVIEW's render, and no array constant switched by LabVIEW was at hand to measure. They keep the
sized display above. **A cluster constant BOUND to a typedef is an icon too, 38 x 38** (2026-12-17):
LabVIEW draws it with the `.ctl`'s own 32 x 32 icon. The box, read off NI's own VIs: body and part 9
`(0, 0, 38, 38)`, part 28 and the pane `(3, 3, 35, 35)`, the pane's parts 39, 38, 44 and 28 at
`(0, 32, 32, 48)`, `(32, 0, 48, 32)`, `(32, 32, 48, 48)`, `(0, 0, 32, 32)`; the pane KEEPS its
`objFlags` 0x4, where a plain cluster loses it. From 2026-12-13 until that day this paragraph said it
"stays EXPANDED": the plain 16 x 22 box had clipped the icon into a pink frame (user forum, a
`Custom.ctl` constant into `Create User Event`) and LabVIEW's box was not measured. It was measured
on 2026-12-16 for the layout (`diagram-layout.md` §8w) and the exception was forgotten, so the
Sprinkler main VI stood with two full clusters. The forum's case renders clean now. A constant that a
`ctl=` binds through LabVIEW's Replace keeps the icon view. Existing VIs: the
file route of `lvai_layout_diagram` switches both kinds (§8s there). Tests:
`ErrorConstantLookTests`, `test_node_widths.py`. Probes: `C:\Temp\LVMCP_ConstIcon` (not shipped).

## 10. Workflow

```
lvai_convert_vi_to_aixml   read an existing VI as text          (the reader; does not modify the VI)
lvai_check_aixml           check without LabVIEW and repair     ← lvai_generate_vi runs it
lvai_validate_aixml        compose into a scratch folder         (validatedBy: composer)
lvai_generate_vi           create a new .vi                      check, compose, measure, lay out
```

An edit of an existing VI goes through `lvai_edit_vi`, which writes the difference into the original file and
regenerates only what it refuses (`docs/in-place-edits.md` §17, 2026-12-27; §14 is the
history of NI's `ApplyAIXMLToVI`, removed with NI's service on 2026-12-21). The reliable loop when
authoring something new: export a VI that already contains the construct, copy its exact shape,
edit, check, generate. The composer refuses BY NAME (`composerRefused` with its `UNSUPPORTED`
line), specific enough to work from. It TOLERATES an attribute the schema does not declare - a
misspelt one (`lable=`) is dropped in silence - so read `lvai_check_aixml`'s findings.

The measurements in the next subsections of this section that name `ValidateAIXML`,
`ConvertVIToAIXML`, `ConvertAIXMLToVI` or RPCs were taken on NI's service (removed 2026-12-21) and are kept as history;
the rules drawn from them that still hold are stated with each.

### Reading the same VI twice — the export cache

**An export is not cheap, and the cost is not where it looks.** Measured over the whole examples
tree of LabVIEW 2026 — 1677 VIs, one export-and-validate pair each (`--corpus`, results in
`roundtrip.tsv`):

| | export + validate | export size |
|---|---|---|
| median | **331 ms** | 4.1 kB |
| p75 | 1.0 s | 7.4 kB |
| p90 | 3.3 s | 14.6 kB |
| p95 | 6.6 s | 25 kB |
| p99 | **24 s** | 161 kB |
| max | **93 s** | 5.8 MB |
| total | 52 min | 28.8 MB |

**Size and duration are uncorrelated: r = 0.002 over those 1677 rows.** The 5.8 MB export
(`MATLAB Node\Cell Phone Towers\SubVIs\Set Up Objects.vi`) finished in 1.9 s; the slowest VI took
93 s and produced 20 kB. So the time is not spent writing XML — it is spent **loading the VI and
its dependencies**, which is why the slow ones are the DQMH libraries, the malleable VIs and the
3D graph controls. Two consequences, and both are counter-intuitive enough to be worth stating:
a big export is not a slow one, and no amount of memory inside the MCP server can avoid the cost,
because the work happens in LabVIEW.

`lvai_convert_vi_to_aixml` therefore **caches exports on disk**:

```
%USERPROFILE%\.labviewmcp\cache\aixml\<hash>.xml     the export
%USERPROFILE%\.labviewmcp\cache\aixml\<hash>.json    its sidecar: full key, source VI, time, size
```

**Not under `%LOCALAPPDATA%`, and this document said otherwise for a while.** The cache moved out of
AppData because a server started by the Claude desktop app inherits that packaged app's filesystem
redirection: every level created under `%LOCALAPPDATA%` becomes a reparse point into the package's
private store, so the same machine ended up with two caches depending on who launched the server.
`CacheDirectory.Root` carries the measurement; `LABVIEWMCP_CACHE_DIR` overrides it. The stale path
cost real work on 2026-08-13 — a session looked there, found nothing, reported "no AIXML cache on
this machine" and stopped using it, while 2 382 exports sat in the real location.

The key is the VI's normalised path, its last-write time and its size; `<hash>` is an MD5 of that.
The sidecar is written **last** and is the commit record, so a crash between the two writes leaves
an orphan payload that reads as a miss rather than as an entry that lies. A hit is two file reads
and a copy, and **needs no running LabVIEW** — an example stays readable while the IDE is closed
or still starting.

**Only VIs belonging to the LabVIEW installation are cached** — the examples tree, `vi.lib`,
`user.lib` and every LVAddon, which is exactly the example and palette VIs you read to learn from.
**Your own code never is.** The reason is the one thing the key cannot see: an export depends on
the VI's subVIs as well, and user code changes one subVI at a time behind a caller whose own
timestamp never moves — a stale entry there would be silent and wrong. Installation trees do not
have that problem: they change when something is installed or upgraded, which rewrites the files,
and an upgrade lands in a new versioned directory anyway.

Every answer carries `fromCache` and a one-line `cacheNote`, so which of the two happened is
visible rather than guessed. Pass `refresh` to re-export a cached VI. A failed export is never
stored — it can leave a partial file behind, and caching that would serve the failure back for as
long as the VI sits untouched.

**Pre-exporting the whole corpus is deliberately not done.** It is 52 minutes of LabVIEW time, and
the sweep that measured it had to recycle LabVIEW along the way: about 130 handles leaked per VI,
116 000 handles and 1.3 GB after 900 of them, and one VI killed the process outright. Entries are
written as they are asked for.

### The service is single-file: concurrent RPCs buy nothing

**History - NI's service, removed 2026-12-21.** What holds today: whatever goes through the running
LabVIEW (ActiveX) is still serialised by LabVIEW, so fanning out such `lvai_*` calls gains nothing;
GENERATING does not need LabVIEW - `lvai_generate_vis` composes independent entries at once (12
test VIs in 29 s against 144 s, 2026-12-17; `docs/bulk-operations.md`). The measurement: Six `ConvertAIXMLToVI` calls for the
same small VI, issued together against one channel, versus the same six one after another — two
rounds each, alternating:

| | 6 VIs | per VI |
|---|---|---|
| sequential | 543 ms | 90 ms |
| **concurrent** | **559 ms** | 93 ms |
| sequential | 507 ms | 84 ms |
| **concurrent** | **539 ms** | 90 ms |

Concurrent is a hair *slower*. With any real overlap six calls would finish in roughly the time of
one or two; instead they finish in the time of six. **LabVIEW serialises the work**, and this is
not our client getting in the way: the semaphore in `LvaiConnection` guards only the connection
setup, and once the channel is up the calls go out unimpeded. It matches the other measurement
from the corpus sweep, where a single slow export left every later RPC queued behind it.

Consequences: never fan out `lvai_*` calls hoping for throughput — you get the same total, plus the
risk that one slow VI blocks the rest. Real RPC parallelism would need several LabVIEW instances,
each with its own port, which is expensive (the handle leak above, ~1 GB apiece) and fragile (each
instance's service has to come up on its own; this said "it starts with Nigel, not with the IDE"
until a cold start on 2026-10-17 brought it up in about 45 s with no Nigel chat opened).

What *does* parallelise is anything that never reaches LabVIEW — reading files. That is exactly
what the export cache turns candidate triage into.

### Reading several candidates at once

`lvai_convert_vis_to_aixml` takes a list of VIs, one path per line, and writes them all into one
directory. It exists for the question "which of these examples is the right starting point", where
the alternative is one tool call per candidate.

It splits the work along the line the measurements above draw:

- **cached exports are served concurrently** — a hit is a file copy in the MCP server's own
  process, no LabVIEW involved, and concurrent reads are worth about 21x cold;
- **everything else is exported sequentially**, because LabVIEW would serialise it anyway.

So the first pass over a candidate set costs what it costs, and every later pass is nearly free.
Content is **not** returned inline by default — a batch of full exports is large, and the point is
to get the files onto disk cheaply so you can read the few worth reading; each row carries its
`xmlPath`.

Two details that are easy to get wrong and are handled here: output files are named
`<VI name>.<hash>.xml`, because `Read Data.vi` exists in several example folders and the leaf name
alone would have one silently overwrite another; and the path list is split on **newlines only**,
not on commas, because a comma is legal in a Windows path (`C:\Data\Rev 2, final\`) while a line
break is not.

### Where a generation session's wall clock actually goes

`CLAUDE.md` has long said that the cost of a generation is round trips rather than LabVIEW, on the
strength of one session where three `lvai_*` calls took 30.4 s while LabVIEW's own share was 74 ms.
That was right but thin. Here is the whole profile, taken from subagent transcript timestamps —
which costs nothing and, unlike having the agent time itself, does not add the very round trips
being measured. Scripts: `tprof.py` / `tphase.py` in the session scratchpad; attribution is
`tool exec = tool_result.ts − assistant.ts` and `model turn = assistant.ts − previous.ts`.

One **fresh, complete generation** of a DAQmx-to-TDMS VI by `labview-vi-generator`, 41 tool calls,
455 s active (idle gaps > 60 s excluded):

| | time | share |
|---|---|---|
| text-only turns — reasoning, plans, the final report | **240.3 s** | **52.8 %** |
| model time in turns that end in a tool call | 146.3 s | 32.2 % |
| **tool execution — LabVIEW and the MCP server together** | **72.2 s** | **15.9 %** |

A second profile over 54 calls (a generation plus a correction round) agrees: 89.7 s of tool
execution against 634 s of model turns, **12.5 % vs 88.1 %**.

So the unit worth counting is a tool call, and it is worth about **11 s of wall clock** (455 s / 41)
regardless of what the call does. That reframes the batching rule in `CLAUDE.md` as arithmetic
rather than advice:

- `lvai_aixml_reference`, 6 calls in that run, **0.1 s of server time in total** — the document cache
  did its job — but 6 turns, so roughly 66 s of wall clock. Five of them were avoidable.
- `lvai_palette_index`, 3 calls, again **0.1 s total**, ~33 s of wall clock.

Batching saves nothing measurable on the server and everything on the clock. A cache on these calls
would be pointless twice over: they are already sub-millisecond, and no two arguments repeat.

No single `lvai_*` call exceeded 5 s. The expensive ones are exactly the ones that make LabVIEW
work — `ConvertAIXMLToVI` 3.9 s, `lvai_connector_pane` with `viPath` 4.2 s,
`lvai_run_vi_and_read_values` 4.0 s, `lvai_set_vi_icon` 3.6 s — and the read-only indexes are free.
**LabVIEW is not the slow part; it is a sixth of the total.**

By phase, over the 218.5 s that attributes to a tool call:

| phase | calls | model s | tool s | total |
|---|---|---|---|---|
| authoring the AIXML — write, edit, validate, convert | 10 | 84.2 | 24.5 | 108.7 s |
| research — palette, examples, references | 23 | 40.9 | 16.1 | 57.0 s |
| verification — run, pane, project | 6 | 10.5 | 21.2 | 31.7 s |
| icon | 2 | 10.7 | 10.4 | 21.1 s |

**Bucket by what a call did, not by which tool ran it.** A first cut of this table charged every
`Bash` and `PowerShell` call to the icon and reported it at 48.1 s — a fifth of the run — and that
number was quoted onward before it was checked. Reading the actual commands back out of the
transcript showed three of those `Bash` calls were `sed`/`python` edits to the AIXML. The icon is
**21.1 s, under a tenth**; authoring is half the run. Dump the command strings, do not trust the
tool name.

**Research is 23 of 41 calls**, most individually free, which is where batching has room.

Inside the icon's 21.1 s the split is worth knowing before anyone tries to optimise the VI Server
side of it: **12.5 s goes on drawing the PNG** (a `PowerShell` call through `System.Drawing`, 6.8 s
of it, plus 5.7 s of model time composing that call) and only **8.6 s on `lvai_set_vi_icon`** — which
opens the VI reference, invokes `Set VI Icon from File`, `Save:Instrument` and `Save VI Icon to File`,
and closes the reference, all in one helper run of 3.6 s. The write-and-read-back chain is already
minimal; the cost is producing the image, and that never touches LabVIEW.

The other lever is not a call count at all: the largest single turn in the run was **40.3 s of
reasoning** and the final report cost **30.1 s for 6 001 characters**. Over half the wall clock is
the model thinking and writing prose. Prescribing what the agent would otherwise derive — the
station's `conIdx` set, the polymorphic instance name, the accumulator shape — buys more than any
change on the LabVIEW side can.

A worked example of that, from the same run: the agent authored `TDMS file path` on `conIdx` 1, a
middle-column slot, and `lvai_connector_pane` flagged it — costing an extra `ConvertAIXMLToVI` and
an extra pane measurement plus their turns, some 30 s, to arrive at the value the station's
`DefaultConPane=4833` already fixed before the run began.

### Where a node's documentation comes from

The shipped `.chm` files are **stubs** — `help\glang.chm`, the LabVIEW Function and VI
Reference, is 14 kB and `hh.exe -decompile` extracts nothing from it. The real help is online.
Locally there is a better source anyway: **an AIXML export carries the Context Help.** A palette
*VI* exports its own `description` plus a `description` on every `Control`/`Indicator`, with
default values baked into the terminal names. `General Error Handler.vi` came back with all 15
terminals documented, e.g.

```
type of dialog (OK msg\3A1)   "type of dialog determines what type of dialog box to display, if any."
error out                     "...<a href="nihelplauncher\3A//docs/csh?context=lvcore..."
```

— the `nihelplauncher://docs/csh?context=…` id even names the online topic. So one export gives
terminal names *and* their meaning.

This does **not** extend to primitives. `Sort 1D Array`, `Read from Text File` and friends are
nodes, not VIs: an export gives their terminal names and nothing else. For those, the only
documentation is the terminal name itself and LabVIEW's online help.

### Driving a generated VI with `RunVIAsTopLevel`

**Today: run a VI with `lvai_run_vi_and_read_values`** (`lvai_run_vi_as_top_level` answers through
the same route, `ranAs`): over ActiveX, inputs go in as text and land as the control's type -
numeric, boolean, path, string, timestamp, enum, array, cluster - and every control and indicator
comes back (`docs/vi-server-reference.md`, "Reading a VI's results"). So a VI's pane is designed
for its callers, not for a marshaller. The rest of this subsection is HISTORY: NI's
`RunVIAsTopLevel` RPC, removed with NI's service on 2026-12-21, and the authoring constraints it
imposed, which no longer apply.

The RPC moved control values as **strings through a variant**, which constrains the connector
pane of any VI you intend to drive this way. Measured, all three on LabVIEW 2026:

| Terminal | Result |
|---|---|
| `string` in, `string` out | works |
| `path` **in** | `Error 91 ... Control Value\3ASet` — the variant will not coerce string to path, and it fails *before* the VI runs (`inputsSent` counts the attempt) |
| `array` or `cluster` **out** | `Error 91 ... Variant To Data` — **the VI has already run correctly**; only the read-back fails, and the outputs come back as empty strings |
| `bool`, `int32` or `cluster` **out** | `Error 91 ... Variant To Data`, and **that one indicator** comes back empty. Marshalling is **per indicator, not all-or-nothing**: one response carried a `string` indicator's full value while `status` (bool), `code` (int32) and `error out` (cluster) were all blank. So `errorCode 91` means "at least one output could not be read" — never "the VI failed". |
| `double` **in** | `Error 91 ... Control Value\3ASet` — the same wall as `path`, and it also fails *before* the VI runs. Measured twice on the same control, as the JSON string `"100"` and as the JSON number `100`: neither coerces to a DBL. **This contradicts `lvai_run_vi_as_top_level`'s own description**, which says to pass numbers as their text form; that does not work. Numeric controls cannot be driven at all — take the number in as `string` and convert on the diagram. |

**There is now a way out of the read-back half of this, and it is a shipped tool.**
`lvai_run_vi_and_read_values` sets the inputs, runs the target and reads **every** control and
indicator back through VI Server, flattening them to XML so the whole result crosses as one
`string`. A boolean, cluster, array or waveform output is fully readable through it; measured on
a VI whose three outputs — waveform, bool, error cluster — were all blank under plain
`RunVIAsTopLevel`, and came back complete (`dt = 0.1`, eight Y samples, `loaded? = 1`) with
`errorCode 0`. The advice below still governs what you can **send in**, and still applies to any
helper you drive directly; it no longer forces you to design outputs around the marshaller.

**Which operations burn a path for regeneration — measured in one isolated A/B run.** Same
trivial VI, same path, one LabVIEW session, regenerating after each step in turn:

| done before regenerating | `ConvertAIXMLToVI` |
|---|---|
| nothing (control) | `0` |
| `ConvertAIXMLToVI` itself | `0` |
| `ConvertVIToAIXML` — exporting it | `0` |
| `RunVIAsTopLevel` — actually running it | **`0`** |
| `lvai_run_vi_and_read_values` | `0` |
| **`OpenFile`** | **`1357`** |

**This corrects the row in §11, which claimed `RunVIAsTopLevel` leaves a VI loaded too.** It does
not — running a VI as top level costs you nothing, and the fresh-name-per-iteration rule is
therefore more conservative than it needs to be. What holds a VI in memory is an open **window**,
not the fact that it executed; that also explains why the escape is a person closing the window.
Caveat worth stating: measured on a two-element VI with no subVIs, so a VI that pulls a hierarchy
in may behave differently — but the *cheap* operations are now known to be safe, and
`lvai_run_vi_and_read_values` reaches its target through a reference it closes again, which is
why it too leaves the path free.

**Set, run and read must be ONE call.** Measured, and it is the trap that makes the obvious
composition wrong: a `RunVIAsTopLevel` followed by a *separate* read of the same VI returns that
VI's **defaults** — `Y` empty, `dt = 1.0`, `loaded? = FALSE` — not the values of the run that
just happened. The two calls do not share the VI's data space, and nothing about the answer
looks stale. Hence one helper holding one VI reference across all three steps
(`scripts\lvai_run_and_read.xml` then, deleted 2026-12-21; the ActiveX run
now), not two tidy calls.

Consequences for authoring:

- Take paths **and numbers** in as `string` and convert on the diagram — `String To Path`
  (`inputs="string:…"` → `outputs="path:…"`). This is why the icon/connector-pane helper VI in
  `scripts\lvdoc_print.xml` has string controls and three conversion nodes.
- **Return strings.** Only `string` indicators survive the round trip. `bool`, `int32` and clusters
  come back blank and raise `errorCode 91` — but *only for themselves*: mixing is fine, the strings
  still arrive. So convert on the diagram and read text, e.g. `Select` between two string constants
  to turn a bool into a readable answer, and unbundle an error cluster's `source` rather than wiring
  the cluster out whole.
- **An empty string means "no error" at least as often as it means "not marshalled" — this document
  got that wrong.** An earlier revision claimed a `status`/`code`/`source` trio came back entirely
  empty because the non-string types poisoned the response. It did not: `source` was blank because
  the helper had genuinely succeeded, and only `status` and `code` failed to marshal. The reading
  cost real work, because the icon helper's result was declared unverifiable and checked against the
  filesystem instead. Give a helper one string output that is **never** empty on success — a state
  word, a path, anything — and the ambiguity disappears.
- **`errorCode 91` is not proof of failure.** Distinguish the two: an empty `source` string means
  the VI ran clean, and a non-empty one carries the real error. When the output type cannot be
  read at all, verify out of band — write the result to a file and inspect that, rather than
  trusting an empty answer either way.

### Naming elements instead of numbering them

`uid` may be a **symbol** rather than a number — `uid="read"`, `outputs="value:read.data"` — and the
MCP server assigns the numbers immediately before the file goes to LabVIEW, which never sees a
symbol. `lvai_check_aixml`, `lvai_validate_aixml`, `lvai_convert_aixml_to_vi` and
`lvai_generate_vi` accept it.

The reason is measured, not aesthetic: profiling one whole generation put a single turn of **47 s**
on "planning out the unique uids", pure notation overhead with no bearing on what the diagram does.
The format needs numbers; the author does not need to keep a numbering scheme in their head while
deciding what to wire to what.

A symbol starts with a letter or underscore and contains letters, digits, underscore or hyphen.
Dots and colons are reserved — they separate a uid from a terminal name. `root` keeps its meaning
and is never treated as a symbol. Numbers and symbols may be mixed in one file.

What the response tells you when symbols were used: `symbolicUids` maps each symbol to the number
it was given, and `aiXmlSentToLabview` is the numbered file LabVIEW actually read. Messages naming
a `uid` are translated back; a bare number is deliberately **not**, because turning `-200220` or
`Error 1357` into a symbol name would be a worse failure than leaving one number untranslated.

Three properties this was built to keep, because a mistake here yields a VI that validates, runs and
is wired wrongly rather than an error:

- **A file with no symbol is not rewritten at all** — the original path goes to LabVIEW. The same
  applies to anything unreadable: a missing file, a locked one, malformed XML. That inertness is
  not a nicety; adding the feature without it broke 13 existing tests at once, which pass paths that
  were never created and relied on LabVIEW to say so.
- **The mapping is injective**, one number per distinct symbol.
- **Numbering starts above the highest number already in the file**, so a symbol can never take a
  number the author used — **and never below 4200** (`AixmlCheck.SafeUidBase`). Until 2026-09-25
  it started at the highest number plus one, so a file written only in symbols was numbered 1, 2,
  3 … inside LabVIEW's reserved range, which costs one DWarn per element per generation: the fourth
  ATM cold build numbered 36 symbols 1..36 and the next `lvai_status` (today `pylv_status`) read
  82 events.

### Starting from a skeleton

`scripts/aixml-skeletons/` holds complete, validated AIXML whose purpose is to be read and copied
from. It answers a different question from `lvai_example_index`: that one says *has NI already built
this diagram*, this one says *how is this shape spelled in AIXML*. Skeletons use symbolic uids, so
elements can be lifted out of one and dropped into your own file without renumbering.

`accumulate-across-a-loop.xml` carries the shape that has been got wrong most often here: a For Loop
given its `N` by `maxin`, an accumulator on a shift register seeded from an empty-array constant,
and the seed / append / keep case pair without which the inner indexing loop runs zero times on
iteration 0 and the accumulator stays empty for the whole run.

**A skeleton is a frozen measurement, and this repository has already shipped one that stopped being
true.** "A generated VI always gets pattern 4815, so this map is a constant" was correct when
measured and produced a wrongly-populated connector pane on a station configured differently. So:

- skeletons carry **no `conIdx`** — that is a station setting, and `lvai_connector_pane` with no
  argument is the only honest source;
- a polymorphic `instance=` in a skeleton is what was measured on the station named in its header,
  and still wants confirming with `lvai_vi_terminals`;
- each file states the date, the LabVIEW version and the station it was validated on, so a reader
  can see how old the claim is.

Copying a skeleton must not replace the lookups that produced it. It replaces the *typing*.

## 11. Known failure modes

Most rows were measured through NI's converter (`ValidateAIXML`, `ConvertAIXMLToVI`,
`ConvertVIToAIXML`), removed with NI's service on 2026-12-21; they are kept as history and for
what they say about LabVIEW itself. The composer refuses by name instead of degrading in silence
(`composerRefused`). What still holds as written: the output folder must exist, `Error 1357` /
`Error 1051` for a VI or name LabVIEW holds, and every row about a MODAL DIALOG - which blocks
LabVIEW and every scripted call through it, ActiveX included.

| Symptom | Cause |
|---|---|
| `Error 7 ... File not found` on the *output* path | The target directory does not exist. LabVIEW's file write does not create directories — create them first. |
| `Error 53 ... Unsupported SubVI: X` | `Call` target not resolvable; see section 9. |
| `Error 1357 ... A LabVIEW file **from that path** already exists in memory` on `Save\3AInstrument` | The VI at that exact path is loaded, so the second iteration of author-generate-run cannot overwrite it. **`OpenFile` is the only operation measured to cause it** — see the table below, which narrows this considerably. |
| `Error 1051 ... A LabVIEW file **of that name** already exists in memory` | A *different* file with the same **filename** is loaded. Rename the target. The two errors are distinct and the wording is the tell: 1357 says "from that path", 1051 says "of that name". **The commonest source is your own last validation.** A `ValidateAIXML` that *fails* appears to leave a VI named after the document's `_name` behind, and the next `ConvertAIXMLToVI` for that name is then refused. Observed 5 for 5 across one session: every 1051 followed a failed validation of the same `_name`, and every file that validated cleanly on the first attempt generated without complaint. The fix is free — bump `_name` (and the output file name) after any validation error, which you want anyway per the fresh-name rule. An earlier note here blamed a sibling probe VI that carried the same `_name`; that explanation fitted one case and this one fits all of them. **But it is the output FILE NAME that has to change, not `_name`** — measured 2026-08-29: after two failed validations of `_name="MainVI.vi"`, generating with `_name="MainVI_g1.vi"` to the *same* path gave the identical 1051, and generating with the same `_name` to `MainVI_g1.vi` went through. This row and the tool's own hint both used to say "generate under a fresh name" without distinguishing the two, which sends you to change the harmless one. Recovery without restarting LabVIEW: generate to a scratch file name **in the same folder** so relative subVI links still resolve, then copy the file over the target — LabVIEW derives a VI's name from its file name, and no name is stored in the file (`strings` finds none). Verified by re-exporting the copy: `_name` came back as the target's name, diagram intact. |
| `<Structure>: Is a member of a cycle` plus `Wire: Is a member of a cycle` | A redundant border crossing, most often an `Out` tunnel added for a shift register's `Right` terminal — see §7. The net already crosses the border implicitly, so the extra tunnel routes the loop's output back to its own input. Delete the tunnel and let consumers outside read the `Right` output net directly. |
| `Error 1051` on the **first** generation of a path that does not exist yet | A *different* file carrying that VI's internal name is loaded — and the usual cause is self-inflicted: a scratch iteration generated from the deliverable's own XML keeps `_name="Final.vi"` while being saved as `Probe.vi`, so "Final.vi" is in memory under the wrong path. Change `_name` in every scratch variant, not just the file name. Measured: `viExisted: false`, `viExistsNow: false` — nothing was written, and a LabVIEW restart cleared it. |
| `Object terminal not found for input: width\3A on Number To Decimal String` | A guessed terminal name. Every wrong guess is reported exactly like this, naming the node and the terminal, so the cheap move is to drop the terminal and re-validate rather than guess again. `Number To Decimal String` has no `width` input. |
| `Control with type=UDClassInst is not supported` / `Property Node with type=UDClassInst is not supported` | **NI's converter only (history): the composer composes class controls, constants and class property nodes** (§9, "Class constant", "Class property nodes"). On NI's converter **LabVIEW classes could not be expressed at all.** A class instance is rejected both as a front-panel control and inside a property node, so any VI whose connector pane carries an object — all LabVIEW OOP, and DQMH 5's `Module Admin` — is outside the type grammar. This is a *deeper* wall than `Unsupported SubVI`: inlining the subVIs would not help, because the VI's own terminal cannot be typed. Usually accompanied by `Could not find control with name "X" to apply fixup`. |
| `Object terminal not found for input: ...` | Misspelled terminal name, or fallout from an unresolved `Call`. |
| An export of 100–200 bytes containing only `<VI _name=… description=…/>` | **Silent failure, not an empty VI.** The diagram was not readable — inaccessible, password-protected or otherwise withheld — and `ConvertVIToAIXML` still returns `errorCode 0 / "No Error"`. Cross-check with the rendered diagram: if `GetDescribeVIPromptInfo` also carries no `viImage`, the diagram is unavailable. Never conclude "this VI is empty" from a childless `<VI>` element. |
| **Everything reports success and the VI is hollow** | The generator has two ways of refusing. A `Call` it cannot resolve is a *hard* error (`Unsupported SubVI`). An unsupported **node family** is silent: the container is created, its configuration is discarded, `errorCode` stays 0. Measured on `Event Structure` — frames dropped, one `[0] Timeout` frame left (§7). Never take `errorCode 0` as proof that what you asked for was built: re-export the result and compare, or render it with `lvai_render_diagrams`. |
| **You asked for a graph and got a cluster** | Third member of the silent family, and the same rule applies one level down: an unknown **`style` token on a control or indicator** is discarded without a word. `ValidateAIXML` returns `errorCode 0` for `WaveformGraph`, `Waveform Graph` and `Graph` alike; only `style="graph21703"` produces a Waveform Graph (§8). Attribute values are not validated at all, so the check is the same one as for a hollow VI — re-export and compare. |
| **The VI runs, reports no error, and computes the WRONG ANSWER** | **`value="TRUE"` on a boolean is silently read as `false`.** The worst member of the family, because the other two leave something visibly missing and this one leaves a working VI that is simply wrong. Measured, four spellings in one probe VI, all validating with `errorCode 0` and all generating cleanly: <br>`value="true"` → **TRUE** — the only one that works<br>`value="TRUE"` → false `value="True"` → false `value="1"` → false<br>It cost a generated CSV loader a whole debugging round: its `transpose?` constant read `TRUE`, so the file was read untransposed, and the VI returned 1 sample with `dt = 1.0` instead of 8 with `dt = 0.1` — no error anywhere. It was caught only by comparing the numbers against the source file. **Emit exactly lowercase `true`/`false`, which is what an export writes**, and check a boolean constant's effect against real data rather than against `errorCode`. |
| **A VI in memory CAN be evicted — via the active project** | **Read this row's ending first: there is a working recipe**, in `vi-server-reference.md` under "Unloading a VI so its path can be regenerated". Reach the IDE's application through `{LV.Application}` → `Project\3AActive Project` → `{LV.Project}` → `Application`, open the VI reference *there*, and write `Front Panel Window\3AState` = `Closed`. Measured A/B: `1357` before, `errorCode 0` after. The rest of this row is the long road that found it, kept because every step of it is a thing that does **not** work. The fallback rule remains sound when no project is active: **generate each iteration under a fresh name, and do not `lvai_open_file` a VI you still intend to regenerate.** Measured, in one helper run that itself reported no error: writing `Front Panel Window\3AOpen` **and** `Block Diagram Window\3AOpen` to `False`, then `FP.Set Close If Lonely`, then `Close Reference` — and the regeneration still failed with 1357. The catalogue carries no unload or remove-from-memory method at all across its 3 078 entries. Earlier advice here said "or make LabVIEW release the VI"; that is not achievable through this interface. Closing the VI in the IDE by hand, or restarting LabVIEW, is the reset. **Re-measured on a freshly restarted machine, with the one remaining explanation tested and killed:** the idea that closing the window *modifies* the VI and that a modified VI cannot be unloaded. Reading `Modifications\3AUser Changes` before the close, after it, and after a `Save\3AInstrument` gave **clean, clean, clean** — unsaved changes were never what held it. Same run, no error anywhere in it, regeneration still 1357. What every one of these attempts shared, and what took an evening to see: they all ran in the **addon's** application instance, where the VI's windows do not exist. That is why closing them changed nothing — see the recipe named at the top of this row. **The escape hatch is real, and measured:** a person closing the VI in the IDE by hand frees the path immediately — the very next `ConvertAIXMLToVI` on it returned `errorCode 0`. So when you are stuck on a path, the fix is a human closing that window, not another property write. **Opening the VI inside a project changes nothing** — tested, because "we never opened it in a project, which would be the normal case" is the obvious objection. A hand-written `.lvproj` (§2 of the lvproj reference), the VI generated beside it and opened with both the VI *and* project pairs, `describe_project` confirming it loaded as a real member with `missingFiles: []`: regeneration still `1357`. Project membership is not what holds the file. |
| `Error 42 ... Generic error` from `ApplyAIXMLToVI` (removed 2026-12-21) | **Not a payload problem — see §14.** The RPC itself worked; it was gated on a per-VI attachment a third-party client cannot obtain. |
| **A document that converts at `errorCode 0` into an EMPTY VI** — about 3 170 bytes, and a block-diagram heap holding `diag` and nothing else | **An XML COMMENT BEFORE `<VI>`.** Measured 2026-09-11 as a clean A/B over one document: with the leading `<?xml … ?>` declaration ONLY it came out **10 141 bytes** with the full diagram and every event frame registered; with a leading COMMENT only, **3 168 bytes** and an empty diagram — `errorCode 0` both times, no message anywhere. The declaration is harmless; the comment is not. A comment between CHILDREN of `<VI>` is the loud case in the row below. **So the rule is not "comments are risky" but "an AIXML document carries no comments at all"**: outside `<VI>` one costs you the whole diagram in silence, inside it costs you a message that names nothing. Skeletons under `scripts/aixml-skeletons/` therefore document themselves in a sibling `.md`. The cheap tell is the size — a VI of about 3 170 bytes is empty whatever it was meant to contain. **A PROCESSING INSTRUCTION before `<VI>` does exactly the same** — measured 2026-10-14: validate `0`, convert `0`, `executable: true`, 3 165 bytes, and the export `<VI … description=""/>` with not even the description left. So NI's generator reads NOTHING before `<VI>` but the declaration. AFTER `</VI>` a comment or PI is ignored, the VI identical to one without it; INSIDE `<VI>` a PI is `Error 42`. `docs/aixml-frontpanel-extension.md`. |
| `Error 42 ... Generic error` from **`ValidateAIXML`** | **Suspect an XML comment first — but know that comments are not always fatal, which is what makes this row long.** Measured 2026-08-27 on a generated test VI: the file failed with `Error 42`, and the SAME file with its three `<!-- case n -->` lines stripped and nothing else changed validated `errorCode 0` and generated. A single `<!-- plain -->` put back between two child elements of `<VI>` failed again, so the comment's text is irrelevant. That reproduces the original 2026-08-13 finding. **THAT PARADOX IS RESOLVED, 2026-09-11, and the resolution is worse than the paradox.** This row used to offer `scripts/aixml-skeletons/accumulate-across-a-loop.xml` as proof that comments are survivable, because it "still validates `errorCode 0` today carrying two comments". It validated — and `ConvertAIXMLToVI` on that same file wrote an **EMPTY VI**, 3 172 bytes, a block-diagram heap holding `diag` and nothing else, at `errorCode 0`. The discriminator was never found because the wrong operation was being watched: validation is not conversion and says nothing here. Stripping both comments took that file to a real 13 916-byte VI — see the row above. Three candidates were also tested and killed on the failing file: adding an `<?xml … ?>` declaration (still fails), adding a UTF-8 BOM (still fails), and the comment's content (a bare word fails too). **The practical rule: do not emit comments into AIXML you generate.** They buy readability in a file nobody reads twice and they cost a failure whose message names nothing. When you do meet this error, bisect — this message carries no line, no column and no element, while the well-formedness errors the RPC *does* report are precise to the column (`Line 5, Column 308, missing required attribute 'outputs'`), so a bare generic error reads as a deep structural fault and invites rewriting a diagram that is fine. |
| **Every `lvai_*` call stops answering after you ran a generated VI** | The VI you generated is showing a MODAL DIALOG, and LabVIEW answers nothing until a human dismisses it. The known cause is the missing-subVI prompt, but there is a second, entirely independent one that fires on ordinary input: **a palette VI whose path input is named `… (dialog if empty)` opens a file dialog when handed an empty path.** `Read Delimited Spreadsheet.vi` has exactly that — `file path (dialog if empty)` — so a generated VI that passes an unvalidated file name through it wedges the session on the emptiest possible input. The terminal *name* is the only warning. Guard it on the diagram: compare the string against `""` and `Select` a placeholder path, which turns the hang into an ordinary file error. Measured: with the guard, an empty name returns in under 40 ms and no dialog appears. **Which error code you get depends on the placeholder you chose** — an absolute one that does not exist gives `7` (file not found), a bare relative name gives `1430` (path is empty or relative). Both are fine; just do not copy a code out of this table into a VI description without measuring your own. **Those two codes were measured on a READ, and they do not transfer to a CREATE — see the row below.** |
| **A relative placeholder path silently writes into the LabVIEW installation directory** | The guard above, applied to a node that *creates*. `TDMS Open` with `operation` = `create or replace` does **not** reject a bare relative name: it resolves it against LabVIEW's working directory and creates the file there — measured in a generation run on 2026-08-14, which left `DaqReadAndTDMS_no_path_given.tdms` and its `_index` inside `C:\Program Files (x86)\National Instruments\LabVIEW 2026\` while the VI's own description claimed a file error had been returned. The `1430` in the row above came from `Read Delimited Spreadsheet.vi`, a **read**, where a relative path is invalid; for a create it is perfectly valid and gets created. **A file-path error code measured on one direction says nothing about the other.** Two consequences. If you use a placeholder at all, make it **absolute**. And check first whether the node needs a guard: the terminal name is the tell — `TDMS Open` takes `file path`, not `file path (use dialog)` or `(dialog if empty)`, so it cannot open a dialog, and an empty path returns error `118` in 48 ms on its own. The guard was protecting against something that node does not do. **Confirmed independently the same day with a purpose-built two-node probe** (`TDMS Open` → `TDMS Close`, create-or-replace, path taken as a string and converted on the diagram, error cluster unbundled): the bare relative name `lvai_probe_relative.tdms` returned **`status false`, `code 0`** — success, not an error — and the file plus its `_index` were then found at `C:\Program Files (x86)\National Instruments\LabVIEW 2026\`; the same probe with an **empty** path returned **`code 118` in 25 ms**, with `file path out` reading `<Not A Path>` and no dialog. Two runs of one VI settle both halves. |
| **A generated VI wedges LabVIEW on the SECOND run, having worked the first time** | A **valid** path is enough. `Export Waveforms to Spreadsheet File.vi` and its `Write Delimited Spreadsheet.vi` siblings open a modal **`Replace existing "<path>"?`** dialog whenever the target file already exists and `append to file? (new file\3AF)` is FALSE — no empty path, no missing subVI, nothing the terminal names warn about. Measured 2026-08-24 on `DaqReadAndTDMS.vi`: the VI both logged TDMS to a path *and* handed that same path to the exporter, so the file existed **within the same run** and the very first execution hung; every `lvai_*` call answered `DeadlineExceeded` while `LabVIEW.exe` still answered the OS and the main frame reported `IsWindowEnabled = false`. The dialog carries an **empty window title**, so a window enumeration filtering on title finds nothing and the wedge looks like a deadlock — enumerate on `IsWindowEnabled` instead: an enabled `LVDChild` under a disabled `LVFrame` is a modal dialog, and `WM_CLOSE` to it is Cancel. **The fix is on the diagram, not in the call:** open the target with `Open/Create/Replace File` (`operation` = `4`, replace or create — or `3`, open or create, when appending) and `Close File` it before the exporter runs, then pass `append to file? = TRUE`. The file is then guaranteed to exist in the state you want and no confirmation is ever asked. Verified in `WriteWaveformsToCSV.vi`: repeated runs over an existing CSV return `status false`, `code 0`, no dialog. |

## 12. This document has been tested

(Measured through NI's service, removed 2026-12-21; the composer and reader are held to the same
round trip by their own tests and by the skeletons, each generated and run.) A VI was authored from nothing but the rules above — while loop, uninitialised shift
register, a three-terminal fan-out net, `Increment`, `Greater?`, a stop condition, two
border tunnels, a connector-pane control and indicator, and a comment. Result:

1. `ValidateAIXML` → `errorCode 0`
2. `ConvertAIXMLToVI` → a real 7.3 KB `.vi`
3. `ConvertVIToAIXML` on that new VI → **output identical to the authored input**, element
   for element, attribute for attribute

So the format description round-trips. If an authoring attempt fails, suspect a terminal
name (section 8) or a `Call` target (section 9) before suspecting the structure rules.

## 13. Open questions

- Closed by the removal of NI's service (2026-12-21): whether `MonitorCodeCompletion` accepted
  AIXML in `CodeSuggestion.changes`. It was moot already: the monitors delivered to a single
  subscriber and NI's own service always won that race (§14).
- Whether `Tunnel.cond` has meanings beyond the observed `true`.
- The full set of `Structure._name` values **for reading**. Five kinds are confirmed (While
  Loop, For Loop, Case Structure, Event Structure, Flat Sequence Frame) and both disable
  structures are confirmed as `Node`+`Diagram`. Still unseen: Stacked Sequence, In Place
  Element Structure. (Timed Loop is on NI's unsupported list for *generation*; whether it
  exports is untested.)
- What exactly the "supported node catalog" contains. NI names the concept (§9) but does not
  enumerate it, so the resolution probe remains the way to test a specific target. One data
  point: the **DAQmx** API resolves and generates fine — including its polymorphic
  `Create Virtual Channel` and `Read` — although it ships as an LVAddon rather than in core
  `vi.lib`. So the catalog is not limited to what LabVIEW installs by itself.

## 14. `ApplyAIXMLToVI` works — but not for you

> **HISTORY. `lvai_apply_aixml_to_vi` was removed with NI's service on 2026-12-21; there is no
> in-place AIXML edit, and an edit is a full regeneration. The section is kept as the evidence.**
>
> **STANDING RULE until then, the user's instruction of 2026-09-16: DO NOT CALL IT. Not as a first try, not
> as a cheap probe, not "to check whether the gate has opened" — only when the user asks for it
> explicitly, by name, in that session.** It is settled: every configuration anyone here controls
> has been measured, and the whole of this section is the evidence. Re-measuring a settled
> negative costs turns and teaches nobody anything. **And since 2026-09-16 it no longer even
> announces itself** — the refusal is a silent `errorCode 0` with the diagram unchanged, so the
> old "expect `Error 42` and fall through" advice now reads as success. See the last subsection.
>
> The consequence for editing: **an AIXML edit is a full regeneration**, and where an existing
> VI's front panel must survive that, say so and let the user choose the route. Do not go looking
> for a way in through this RPC.

This RPC patches an existing VI *surgically*, and that is worth knowing before writing it off.
Measured on a VI patched through NI's own assistant:

```diff
1a2
>   <FreeLabel comment="Hello World" uid="60" uid_parent="root"/>
```

One added line. All 56 other elements byte-identical, every `uid` unchanged, order preserved.
So "apply" is literal — not a regenerate-and-overwrite behind a friendly name.

**From a third-party client it always returns `Error 42 (generic)`.** Sixteen variables were
ruled out as the cause. Every run carried two controls in the same call —
`ValidateAIXML` and `ConvertVIToAIXML` against the same payload and the same target — and both
returned `errorCode 0` every single time. So the server, the payload and the target VI were
demonstrably fine in each attempt.

| Ruled out | How |
|---|---|
| XML shape | full state, delta, `<Changes>` root, minimal single `FreeLabel` |
| Target VI | the *same* VI that NI's assistant patches seconds earlier still fails |
| Editor state | VI open, VI active, project open, project closed |
| `uid` value or range | 5000, 5001, 90000, and low unused values 61–71 |
| Client stack | C# (`Grpc.Net.Client`) **and** Python (`grpcio`) with hand-generated stubs — so it is not an artefact of one implementation |
| LabVIEW process | before a crash, after it, and on a freshly started instance |
| Assistant service | running, killed, and disabled via the registry |
| Assistant login | logged in **and** logged out |
| **VI activated for the assistant** | `labview:set_active_file` confirmed successful in the log, `Apply` fired 31 s later — still 42. See below; this is the decisive one. |
| Paths | a missing XML file or VI gives a clean `Error 7` instead |
| Parsing | malformed XML gives `Error -2628` ("error occurred while parsing"), so well-formed input *is* parsed and 42 comes later |

**It fails cleanly.** Exporting the target afterwards shows none of the attempted `uid`s and a
`.vi` of unchanged size — there is no partial write. Attempting it costs nothing but the round
trip, which is worth knowing before experimenting on real code.

### Retested after the v26.3 add-on update — still `Error 42`

Re-measured 2026-08-22, on the suspicion that the upgrade had opened this up. It has not. Six
configurations, every one `Error 42 occurred at LV AI Core.lvlibp:Apply code changes.vi`:

| Configuration | Result |
|---|---|
| Patched payload (one added `FreeLabel`, unused `uid`), VI loose | 42 |
| **Unmodified export** as payload — no delta at all | 42 |
| VI opened in the IDE via `lvai_open_file` | 42 |
| VI a confirmed member of a project (`describe_project`, `missingFiles: []`) | 42 |
| VI generated *into* its project, never opened loose, first open through the project | 42 |
| Same, with that project confirmed **active** | 42 |

Two of those rows are new evidence rather than repetition. **The unmodified export fails
identically**, so the failure happens before any diffing logic — it is a gate, not a payload or
delta problem, which retires "XML shape" as a suspect for good. And the **active-project** row
closes the objection that the earlier sweep never opened the VI the way a person would: the project
was proven active because `lvai_close_active_project` later closed *that* project by name.

Verification that nothing happened: the target's export before and after is **byte-identical**
(1 193 bytes), with zero occurrences of the inserted `uid`. Note that the `.vi` file's md5 *did*
move while its length did not — that was LabVIEW saving the VI when the project closed, not the
apply. A changed hash at unchanged length is not evidence of a partial write; re-export and compare
the AIXML instead.

`§14`'s conclusion therefore stands unchanged: the RPC works, it is gated on a per-VI attachment
established by the IDE's "Discuss with Nigel…" command, and that attachment is not reachable from a
third-party client. The one variable still untested from here is a human performing that command on
the exact VI and an `Apply` firing immediately after — worth trying if the opportunity arises, but
the table above already rules out everything a client controls on its own.

What it is instead: a **per-VI attachment**. The assistant's own trace shows the sequence

```
GetUserAttachedVIPathsAsync()   ->  which VIs is the user working on?
ConvertLabVIEWVIToAIXMLAsync()  ->  read it
ApplyLabVIEWAIXMLToVIAsync()    ->  patch it
```

and its chat agent is equipped with a tool named **`labview-set_active_file`**. That tool is
not among the 23 RPCs of `lvai.LVAI`; the corresponding operations (`SetActiveVI`,
`ObserveForActiveVIChange`) live in a *second* service, `lv_ai_assistant_service`, which is
not reachable over gRPC.

The attachment is established by the IDE's **"Discuss with Nigel…"** command, which fires
`MonitorDiscussVI`. And that event cannot be intercepted:

- with NI's service running, it consumes the event; a second subscriber gets nothing
- with the service **stopped**, the click *starts it* (measured: service up at 10:55:43,
  `[Discuss VI] Started monitoring` at 10:55:44), and the event still goes to it — even
  though a third-party watch had subscribed first, while the hook was free

**So the monitors are single-subscriber streams, and NI's service always wins.** That single
fact explains every unanswered monitor wait in this project. It also rules out intercepting the
attachment — though as the settled experiment below shows, holding the attachment would not have
helped anyway.

### The startup race, measured

The last hope was to subscribe *before* NI's service exists: stop the service, close LabVIEW,
attach a watcher that polls for the port, then start LabVIEW. The watcher attached 6 seconds
after the port opened and still lost:

```
11:11:40   NI's service:  [Discuss VI] Started monitoring for requests
11:11:46   third-party watcher: attached on port 59533
           -> 0 events received; stream ended DEADLINE_EXCEEDED
```

LabVIEW brings its own consumer up with the service, and the service is launched on demand —
by LabVIEW starting, or by the very click one is trying to observe. There is no window.

### Two side effects worth knowing

**Disabling the assistant in the registry disables this interface too.** With the assistant
switched off, LabVIEW started but never opened an lvai port at all: 220 s of polling, no
reflection endpoint anywhere on the machine, `VI Server` on 3363 the only thing listening.
`lvai.LVAI` is part of the AI feature, not a separate service — so "LabVIEW with the AI
feature active" in the README is a hard requirement, not a preference. Expect a slower first
start afterwards too: 115 s against the usual 30–70 s.

**The assistant's own tool calls can look like failures in its log.** Lines such as

```
Usage count for Code Generation feature left at 1 because operation failed or was canceled.
```

appear next to calls that demonstrably *succeeded* — the patch above was applied by the very
call carrying that line. The message describes the usage counter, not the outcome. Verify by
exporting the VI, never by reading that log line.

### Settled: the attachment is caller-bound, not process-wide

The assistant's chat accepts a direct command that activates a VI without any right-click. Run
it, then immediately call `ApplyAIXMLToVI` from your own client: if the attachment were
process-wide it would now succeed. Measured:

```
14:15:05  [PROMPT] labview:set_active_file C:\Temp\...\Start Module - Stub.vi
14:15:09  [INVOKING TOOL] labview-set_active_file(filePath)
14:15:10  [TOOL INVOCATION COMPLETE]        <- succeeded, no FAILED line
14:15:41  third-party ApplyAIXMLToVI        -> Error 42
```

Activation succeeded and changed nothing. **The gate is on the caller, not on the VI.** A
third-party client cannot borrow the attachment by arranging for the VI to be attached — NI's
assistant is permitted because it brings its own session over `lv_ai_assistant_service`.

That closes the question. `ConvertAIXMLToVI` (regenerate to a new file) is the only write path
available to a third-party client; §12 covers what it costs.

Two details from running this, in case anyone repeats it:

- **`labview:set_active_file` needs the full path.** Passing just the file name logs
  `[TOOL INVOCATION FAILED]`; the parameter is called `filePath` and means it literally.
- **Check the log before trusting the precondition.** The first attempt here looked like a
  clean negative result but the activation had silently failed — the `Apply` measurement was
  meaningless. Confirm `[TOOL INVOCATION COMPLETE]` without a preceding `FAILED` line, then
  measure.

### But TRIGGERING Discuss from a third-party client works — measured 2026-09-10

Everything above asks whether the `MonitorDiscussVI` event can be **intercepted**, and the answer
stays no. **Emitting** it is a different door, and it is open. This section read as though Discuss
were unreachable altogether, which is why the distinction is spelled out here: NI's service is the
only *subscriber*, and that is an argument against receiving the event, not against sending it.

**NI's menu callbacks are LOOSE VIs with intact diagrams**, under
`LVAddons\lvai\<ver>\resource\plugins\`, owned by `LV AI Plugins.lvlib`. So they export, and they
can be read rather than guessed at:

```
lv_discuss_with_nigel.vi        vi path (path), vi name (string), fileType constant = 1
  -> lv_discuss_file_with_nigel.vi      path (path), name (string), fileType (uint32 enum)
       [frame 1]  LV AI Core.lvlibp:Launch Nigel Chat.vi
       [frame 2]  LV AI gRPC Service.lvlibp:gRPC Implementations.lvlib:InvokeDiscussVI.vi
```

**And `LV AI Plugins.lvlib\3Alv_discuss_file_with_nigel.vi` RESOLVES as an AIXML `Call` target** —
`errorCode 0` from `ValidateAIXML`, which extends §9's resolution list: a library-owned loose VI
under `LVAddons` resolves by its qualifier even from `resource\plugins`, a folder the list did not
mention. The two VIs it calls in turn are **packed-library members and do not resolve**, so the
callback is the only reachable rung of that ladder.

**This paragraph used to read "call the callback, not `InvokeDiscussVI.vi`", and the shipped tool
now does the opposite.** The argument for the callback was its `Flat Sequence`: it launches the chat
before pushing, and `InvokeDiscussVI.vi` exposes no error terminal, so no wire could order the two.
That is a real constraint and it is not the only way to order anything — a data dependency does it
just as well, and the callback costs more than it saves, because it **returns nothing at all**.

**So drive NI's two VIs yourself, over VI Server, and keep the verdict.** Both open by qualified
name; four things had to be established first, all measured 2026-09-10:

| question | answer |
|---|---|
| do the packed-library VIs open by qualified name? | yes, both, `Execution:State` **1** — idle, so runnable |
| does `Ctrl Val.Set` accept InvokeDiscussVI's three controls? | yes — the string, the **`path`**, and the **`uint32` enum**, all `code 0` |
| where does a correctly typed enum variant come from? | an **AIXML-authored enum constant**. `Ctrl Val.Set` type-checks the variant against the control, and this is the piece that made the route possible |
| does `Run VI` on `Launch Nigel Chat.vi` block? | **no** — 181 ms for the whole helper against 667 ms through the callback, with the chat appearing from a closed state |

Ordering comes from a `Select` whose two branches are the **same** string, gated on the launch's
`status`: the value is unchanged, the data dependency forces the launch to finish first, and a
launch failure is *reported* rather than allowed to suppress the push — which is what NI does, since
it leaves that error out unwired.

The prize is `error code` and `error message`, read back with `Ctrl Val.Get All` after the run.
`lvai_discuss_file` (removed with NI's service on 2026-12-21) reported them as
`discussErrorCode`/`discussErrorMessage` and gated `ok` on them.

**Exercised through the tool across all three paths**, same day: a `.vi` and a `.lvproj` both
`ok: true` with `discussErrorCode 0`, and a non-VI refused before any RPC. `fileType` given as
lowercase `project` folded correctly to the enum. **175 ms warm against 1 793 ms on the first call
of a session** — the first one pays port discovery and LabVIEW loading the helper, so do not read
the cold figure as the cost of the operation.

Measured end to end: the chat application appeared (`LVNigelChat`, process 91 s old at the check,
`server_url.txt` written two seconds after the process start) and the chat showed the VI with its
diagram, description and terminal table. `lvai_discuss_file` was this, shipped until its removal
on 2026-12-21; `scripts/lvai_discuss.xml` was the helper.

**Both file types are confirmed through the tool**, measured the same day once it shipped. A `.vi`
with the chat closed: `errorCode 0`, `chatStartedByThisCall: true`, **667 ms** including generating
the helper. A `.lvproj` with `fileType PROJECT`: **11.3 s**, and the chat displayed and explained
the project — so `DISCUSS_FILE_TYPE_PROJECT` is not merely accepted, it is served. The extra ten
seconds are NI's, spent reading the project.

And the extension check is genuinely LabVIEW-free, which fell out as a bonus measurement: it
refused an `.xml` target correctly **while the gRPC service was down**. Had that check sat behind
the RPC, the answer would have been a connection failure instead.

**It does NOT unlock `ApplyAIXMLToVI`, and that settles the open variable above.** This section
ends by naming the one thing untested from here — "a human performing that command on the exact VI
and an `Apply` firing immediately after". Done programmatically: Discuss fired on a VI from our own
client, `Apply` on that same VI 30 s later, **still `Error 42`**. The gate is on the caller, and
triggering Discuss does not move it.

**Re-measured over BOTH emit routes, which is what makes that conclusion safe.** The first test
went through NI's menu callback; repeating it after the direct `InvokeDiscussVI.vi` route — with
`discussErrorCode 0`, so the push demonstrably succeeded — gave `Error 42` again. That closes the
objection that the callback might have been what Apply objected to. Three independent activations
now fail the same way: NI's assistant activating the file itself, our push through the callback, and
our push through InvokeDiscussVI. **Emitting Discuss and being allowed to write are unrelated
permissions.**

Three traps, each measured on this route:

- **NI's callback returns NOTHING** — it discards `InvokeDiscussVI`'s `error code` and `error
  message` by its own design, so through it a silent success and a silent failure are
  indistinguishable. That is the whole reason the shipped route goes one level deeper; it is listed
  here as the property of NI's VI that it is, not as a limit anyone still has to live with.
- **The chat validates the file ITSELF, and it is the ONLY thing that does.** Handed an `.xml` path
  with `fileType` VI, the chat window showed a red banner — *The file you selected is not a VI.* —
  while every call in the chain answered `errorCode 0`. Re-measured against `InvokeDiscussVI.vi`
  **directly**, now that its verdict is readable: `error code 0` there too. So NI validates at no
  level a caller can see, and an extension check in the caller is not the cheaper guard, it is the
  only one.
- **An enum indicator is unreadable under `RunVIAsTopLevel`.** A `uint32{…}` echo came back **empty
  with `errorCode 91`** *after* the VI had run correctly — §10's marshalling limit, seen from the
  output side. Echo the enum's item name as a **string** instead.

One more fact worth having, measured while establishing the above:
**`Ctrl Val.Get All` returns INDICATORS ONLY**, despite the name. `InvokeDiscussVI.vi` answered with
its two indicators and none of its three controls, and a VI with no indicators answered `Dimsize 0`.
Reading a *control* back needs `Ctrl Val.Get` by name.

### Retested with the front panel OPEN AND ACTIVATED, NI's own way — still `Error 42`

Measured 2026-09-11, on the observation that NI's project provider **opens the VI before it pushes
Discuss**. `resource\Framework\Providers\AI\AI_Item_OnCommand.vi` exports cleanly, and its
`"NIGEL-DISCUSS"` frame reads:

```
mxLvGetItemRef.vi                                   the U64 Object -> an Item Refnum
{LV.ProjectItem}  read VI Reference, Path, Name, Type String
  VI Reference is a refnum (the item IS a VI)
    {LV.VI}       read Front Panel Window:State
    case "Invalid", "Closed"  -> State := Standard        default -> keep the current state
    {LV.VI}       FP.Open     Activate := TRUE, State
    Close Reference
    fileType := DISCUSS_FILE_TYPE_VI
  VI Reference is NOT a refnum
    case Type String "Project" -> fileType := DISCUSS_FILE_TYPE_PROJECT, else UNSPECIFIED
case No Error -> Call LV AI Plugins.lvlib:lv_discuss_file_with_nigel.vi (path, name, fileType)
```

So the open is real, it **activates** the window, and it is part of the *Discuss* path rather than
of any apply. The table above ruled out "VI open" through `lvai_open_file`, which is not the same
gesture, so it was worth measuring properly. Reproduced with a probe helper that copies the
sequence — reach the project's application instance, `Open VI Reference` there, `FP.Open` with
`Activate` true and `State` Standard — and confirmed against the VI's own properties
(`Front Panel Window:Open` **true**, `Front Panel Window:Is Frontmost` **true**, error 0):

| Configuration | Result |
|---|---|
| Panel open, activated, frontmost; project active; VI a member; **no Discuss** | 42 |
| Same, immediately after `lvai_discuss_file` reported `discussErrorCode 0` | 42 |
| Same, 30 s later, chat window up and showing the VI | 42 |
| Panel re-opened and re-activated, Apply fired with nothing in between | 42 |

Five refusals, all `Error 42 occurred at LV AI Core.lvlibp:Apply code changes.vi`, and the target's
export was unchanged each time. **Opening and activating the front panel is not the missing
precondition**, and §14's conclusion stands: the gate is on the caller.

One near-miss worth recording, because it looked like a finding for two calls. After an Apply the
panel *appeared* to have closed, which would have meant Apply reaches the VI before refusing —
and the negative control killed it: with **no** Apply in between, the same two probes disagreed
about the same panel at the same moment. It was the route, not the state; see the application-context
measurement in `docs/vi-server-reference.md`. **Two probes that disagree are measuring two things,
and the cheap control says which.**

### The rest of the provider tree, read while establishing that

Nothing here unlocks Apply, but these are the VIs to read next and they cost one batch export:

- **`Support\Is discuss enabled.vi`** → `LV AI Plugins.lvlib:lv_are_nigel_features_enabled.vi` →
  `LV AI Core.lvlibp:Are Nigel features enabled.vi`, which answers a **Boolean array indexed by
  `LV AI Core.lvlib:Nigel feature.ctl`**, collapsed to a `uint32` for LabVIEW's C++ side. Discuss
  requires `mask AND 3 == 3`, so chat and discuss are the low two bits. A per-feature gate is the
  right shape for an Apply permission, and this is the only readable end of it.
- **`AI_Item_OnPopup.vi`** offers "Discuss with Nigel..." (`Menu Tag` `NIGEL-DISCUSS`, weight 8001)
  only for `Get File Type` = `"Instrument"` or `"Project"`, which is where the VI/PROJECT pair of
  `fileType` values comes from.
- **`Support\Cache VIs by project ref.vi`** walks `{LV.Project}` `Get All Descendents` and stores
  the paths through `Invoke cache.vi`. That is the neighbourhood of the assistant's
  `GetUserAttachedVIPathsAsync`, and the closest thing to the attachment list that is readable from
  here — unchased.
- **`resource\plugins\Show code suggestions.vi`** is the code-completion UI, and it does **not**
  call `Apply code changes.vi` at all: it calls `Get code suggestions.vi` and hands the result to
  `LV Nigel Suggestions Window.lvlib:Main window.vi`. Its one `{LV.Application}`
  `FeatureToggleEnabled` call asks for `Wiring.CodeCompletionTarget.DebugRequest`, which only
  reveals a debug window. So the apply decision is inside the packed `Apply code changes.vi`, whose
  diagram NI ships stripped (§15).

### The refusal went SILENT on 2026-09-16 — `errorCode 0`, and nothing written

Everything above says the RPC "fails cleanly" with `Error 42`, and one sentence of it is now
dangerous rather than merely stale: **`lvai_apply_aixml_to_vi` answers `errorCode 0` with an empty
`errorMessage` and changes nothing.** Measured on LabVIEW 2026 Q3 (`26.3.1f1`), add-on fingerprint
`208881B49233C81461F3E0B4`, server `0.0.0-dev (4a7aa8df)`, two arms on one copy of one VI:

| arm | answer | the VI's own AIXML export afterwards |
|---|---|---|
| VI **closed**, never opened in the IDE | `errorCode 0`, `errorMessage ""`, `viBytesBefore` = `viBytesAfter` | identical to before — no `Constant`, no net |
| same VI **open in the IDE** via `lvai_open_file`, applied again | `errorCode 0`, `errorMessage ""` | identical again |

The payload was a two-element document — one labelled string `Constant` wired into an `Indicator`
that already existed, referenced by the uid its own export had just given it. Neither element
appeared afterwards.

**Why this matters more than the error code it replaced.** `Error 42` was self-announcing: a caller
saw a refusal and fell through to regeneration. `errorCode 0` is what *success* looks like
everywhere else in this interface, so a caller that trusts it will report a VI as surgically
patched — layout, decorations and icon preserved — when the file was never touched. The editor
agent used to instruct exactly that ("if it returns `errorCode 0`, the VI was patched in place"),
and that instruction has been removed rather than qualified.

**Two things NOT established, and they are left as observations rather than dressed up.** The file
shrank from 7 050 to 5 586 bytes somewhere between the two arms — something saved the VI, and the
open is the obvious suspect, but the export was byte-equal on both sides of it, so whatever moved
was compiled code and not the diagram. And nothing here says *why* the code changed from 42 to 0:
the add-on version, the payload shape and the client are all different from the runs above, and
separating them would mean more calls on a question the standing rule closes. **What is settled is
the outcome — the diagram does not change — and that is the only part a caller needs.**

**The check that decides it, whatever the code says: export the VI afterwards and compare.** Not
the byte size (it moved without the diagram moving), not `errorCode` (0 now means nothing), not
`errorMessage` (empty). This is the same rule as "ask the file, not the session", one layer down.

## 15. Reach

(Measured with NI's exporter, `ConvertVIToAIXML`, removed 2026-12-21; how the pylabview reader
handles a `.lvlibp` was not measured for this section.) `ConvertVIToAIXML` worked on VIs inside **packed libraries** (`.lvlibp`) as well — a compiled
module can still yield its complete block diagram (~200 KB of AIXML for a large one). Paths
inside a `.lvlibp` are not real directories, so directory listing fails where the RPC
succeeds: address the VI by its path through the `.lvlibp` file.

**"Can" and not "does": it depends on how that `.lvlibp` was built, and NI's own are built
without diagrams.** Measured on the AI addon's two packed libraries: every VI answers `Error 47`,
`Unknown heap`, from the exporter. That message names nothing useful; `GetDescribeVIPromptInfo` on
the same path gives the real reason —

```
Error 1012 ... Cannot load block diagram.
Property Name: Block Diagram
The block diagram for ...\LV AI Core.lvlibp\...\XML generator.vi could not be loaded
but is required by this property or method. (Traverse Failed)
```

So treat `Error 47` from the exporter as "diagrams were stripped at build time", and reach for
`lvai_describe_vi` when you need to know why. **`describe_vi` is also the fallback that still
works**: its `viXml` and `viImage` come back empty, but `controlsIndicators` is populated, so a
diagram-less VI still yields its terminals. For the connector pane of many VIs at once there is a
cheaper route that needs no diagram at all — `Connector Pane\3AReference` → `Controls[]` →
`Label` → `Text`, which is what `scripts/lvai_inventory.xml` does; see
[`vi-server-reference.md`](vi-server-reference.md).

That makes read-only analysis possible on projects that link only compiled components, with
no source checkout. Writing back is a different matter — see §9 and §11.

### Finding VIs on disk: two containers that hide them

Both bit here, and both produce a *false negative* that looks like "the driver is not
installed":

- **An `.llb` MAY be a single file.** `find … -iname "DAQmx Read.vi"` can never match a VI
  inside one, no matter which root you search. A driver's whole API can live in a handful of
  `.llb`s — e.g. `read.llb`, `write.llb`, `create/channels.llb`, all FILES. Most `.llb`s in
  LabVIEW 2026 are FOLDERS (344 of 366 in the installation tree, measured 2026-10-15), and a
  `find` does reach those - so a hit in one tree and a miss in another is not a contradiction.
- **LVAddons live outside the LabVIEW tree.** Drivers ship as add-ons under
  `C:\Program Files\NI\LVAddons\<name>\<version>\`, with their own `vi.lib`, `examples` and
  `menus`. Searching every `…\National Instruments\LabVIEW <year>\` directory finds nothing.

So: search for the `.llb` files themselves, and check `LVAddons` before concluding anything
is missing. The reliable existence test is not the filesystem at all — it is a `Call` in a
small AIXML file put through `lvai_validate_aixml` (§9).

A related trap in shell probes: suppressing `2>/dev/null` turns a path typo into an empty
result that reads exactly like "no matches". Keep stderr visible when a negative result would
change a conclusion.

## 16. A `.ctl` exports to AIXML as an EMPTY `<VI>` — with `errorCode 0`

Measured 2026-08-28 on NI's exporter (removed 2026-12-21); the rule at the end - read a `.ctl`
with `pylv_extract` - stands. `ConvertVIToAIXML` on a control file succeeds and returns **47 bytes**:

```xml
<VI _name="Pflanze_export.ctl" description=""/>
```

The control it was asked about had a six-field cluster with two bound typedefs. None of it appears —
not the cluster, not one field, not a name. NI lists `.ctl` as unsupported for *authoring*; this
records that **reading** one is equally empty, and that it reports success while doing it.

The consequence is worth spelling out, because the round trip it kills is an obvious thing to try:
*export a class's private data to a `.ctl`, convert to AIXML, edit the structure, convert back,
import*. Step two returns nothing to edit, so step four would write an **empty** control, and
importing that would erase the class's private data. `errorCode 0` at every step.

Read a `.ctl` with `pylv_extract` instead — it needs no LabVIEW and carries the whole heap.
