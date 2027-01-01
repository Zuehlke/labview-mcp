# Block diagram layout - our replacement for Clean Up Diagram

`lvai_layout_diagram` rearranges a whole block diagram and saves it in place. It exists because
LabVIEW's own Clean Up Diagram (`{LV.VI}` `BD.CleanUp`, which `DiagramCleanup` runs after every
generation) works acceptably on a small generated VI and destroys a designed one. Measured
2026-10-16 on a DQMH `Main.vi` (module Sensor, a copy of `C:\Temp\DQMH_Client`): NI's clean-up
spread the top-level diagram from 1344 x 805 px to 3805 x 1692. It made case frames up to four
times wider, detached the comments from their nodes and put bends into the straight error line.
NI's algorithm lays everything out left to right in global data-flow columns and knows nothing
about the shape a person gave a diagram.

The acceptance test is the user's: take a DQMH `Main.vi`, run NI's clean-up on it, then run ours
and get back something close to Delacor's original. The verdict is the rendered picture, not a
number.

## 1. Route

1. **Read.** `scripts/lvbd_layout_dump.xml` walks every diagram (breadth first over All Objects[],
   into every frame of every structure) and answers one text line per diagram, object and wire. An
   object line carries its class, position, Bounds, terminals with their direction, tunnels, shift
   registers, Frame Size and Total Bounds Rect. It takes about 2.5 s on the DQMH Main: 43 diagrams,
   221 objects, 221 wires.
2. **Plan.** `src/LabVIEWMCP/Layout/DiagramLayout.cs` computes the layout in C# with no LabVIEW.
   Its tests run on two REAL dumps of the same VI under `tests/.../Fixtures/layout/`, the original
   and the NI-cleaned one.
3. **Write.** `scripts/lvbd_layout_apply.xml` runs eight passes, then `Save.Instrument`:
   1. moves
   2. structure sizes
   3. tunnels
   4. shift registers
   5. case selectors
   6. event structures' left dynamic event terminals
   7. their right dynamic event terminals
   8. `CleanUpWire` on every wire

   The helper is generated from `scripts/lvbd_layout_apply_gen.py`. Edit the generator, not the
   XML.
4. **Strip** compiled code (`DiagramCleanup.StripCompiledAsync`), **verify** by dumping again and
   comparing with the plan, and optionally **render**.

The VI is addressed by path in LabVIEW's main application instance. No project is needed, and the
pylabview backend runs both helpers over ActiveX.

**An object is addressed by its diagram and its index in that diagram's All Objects[].** The index
is stable: both fixtures name the same 221 objects with the same classes, before and after NI's
clean-up (a test asserts it). The apply helper walks a path of `object frame object frame ...`, or
`T` for the top level.

## 2. Measurements behind the apply helper

| question | answer, measured 2026-10-16 |
|---|---|
| Where does `Move` put an object inside a structure? | Pane coordinates, with an owner-dependent offset. **Move twice**: to the target, then to `target + target - landed`. 176 of 178 objects then landed exactly. |
| Can Bounds be written to resize a structure? | No, `Error 1029` (read-only). |
| Do `Auto Size` or `ShrinkWrapStructs` shrink a structure? | No. They only ever grow it. |
| What resizes a structure exactly? | `Frame Size` (cluster of Width/Height, u32) is writable and exact. Bounds then reads Frame Size plus the border, plus the label when it shows: +15 on the DQMH structures. |
| How is a tunnel moved? | A single `Move` lands it wrong. Use the double move, with the owner unwired. |
| Which register do `Shift Registers[]` give? | The RIGHT register of each pair, on the right border. The left one follows it. |
| Is a Case Structure's selector (`?`) a tunnel? | No: `Tunnels[]` does not list it, and the dump finds it as the left-border term that matches no tunnel. `{LV.CaseStructure}` `Selector` reads it; cast to `{LV.GObject}`, the double move with the owner unwired puts it exactly where asked (9 of 9). An error cluster wired to it enters every frame through it. |
| Are an Event Structure's dynamic event terminals tunnels? | No. `Tunnels[]` does not list them either; the dump finds them as the border terms that match no tunnel and are not the timeout terminal in the top-left corner. `{LV.EventStructure}` `Dynamic Terminal (Left)` and `(Right)` read them, and the double move with the owner unwired puts them exactly where asked (2 of 2). |
| Does an Event Data Node move? | No. LabVIEW keeps it on the event frame's left border: eleven were asked for interior positions and all came back. Not vertically either: one asked for 186 px higher stayed where it was, and after a resize it sits wherever LabVIEW leaves it, near the bottom in the DQMH Main. A filter event's Event Filter Node (`Discard?`, VI Server class `NamedBundler`) stays on the right border the same way. Both are left alone. They are told by KIND, not by place: the cluster terminal LabVIEW hides on the border is zero wide. By place - within 12 px of a border - the test missed every data node the composer writes, which LabVIEW keeps 30 px in, and caught an indicator whose LABEL reached the right border (LayoutCheck, 2026-10-16). |
| Does a While Loop's stop terminal go where asked? | **Yes, if it is moved AFTER the loop's `Frame Size` is written.** Moved before, LabVIEW repositions the stop and the iteration terminal itself when the loop shrinks: in three arms on `LayoutCheck Main`, the stop alone, the `i` alone and both together each landed off target, and both together under the loop's bottom border, hidden. The `late moves` pass of `lvbd_layout_apply` places them after the sizes. **And by writing `Position`, not by `Move`:** `Move` takes a position relative to the loop's diagram, and a loop CLAMPS its own terminals into its bottom right corner (R-22, B-22). Asked for 700,150 and for 800,150, the `i` landed at 835,194 both times; the double move's correction started from the clamp and landed there again, so on a second layout pass both terminals of each While Loop sat on one spot. `Position` written 700,150 read back 700,150, for a loop terminal and a subVI alike. From a raw VI the double move had happened to land inside the loop, which is why the first measurement looked right. This row said "near the bottom only: asked 880, it landed 986 once and 856 another time. It is constrained by LabVIEW." - it was the order, not a constraint. |
| Do decorations (arrows) move? | Not by `Move`. An arrow grouped with its label follows the label. |
| What does Bounds mean for an object whose label shows? | **The size of object AND label, at the object's own Position.** All 13 such objects in the fixture have a Bounds size equal to their Total Bounds Rect, shifted. A numeric constant with its label on the left reads 151 px wide, and 132 px of that is label to the LEFT of its Position. The parser corrects this (`DiagramModel.Parse`). |
| Can a subdiagram label grow? | No. When its structure narrows, it keeps its height and CLIPS its text: a 304 px label in a case made 142 wide showed two of its three lines. |

**The oracle.** Writing the ORIGINAL's positions and sizes onto the NI-cleaned copy through the same
helper reproduced the original almost exactly. So the apply route can put any layout back. What
remains is the engine's choice of layout.

## 3. The layout rules

Each diagram is laid out from the inside out: a structure's frames first, so its size is known
before its own diagram is arranged.

**The spacing.** The user's review of 2026-10-16 found the compacted layout good but squeezed:
"in X and in Y a little more room". The values went up as follows:

| constant | first | 2026-10-16 | now (2026-10-18) |
|---|---|---|---|
| between columns (`ColumnGap`) | 28 px | 40 px | 24 px |
| between rows (`RowGap`) | 14 px | 24 px | 18 px |
| from a constant to its node (`ConstantGap`) | 12 px | 18 px | 10 px |
| between stacked constants and between ports (`StackGap`) | 2 px | 6 px | 6 px |
| per wire crossing a gap beyond the second (`WireLane`) | 6 px | 6 px | 2 px |
| beside a structure inside, at the border (`Lane`) | 14 px | 14 px | 8 px |

On 2026-10-16 every structure's inset grew by 8 px, 6 px at the top. Constants and ports share
`StackGap`, so a constant stays level with the port it feeds. Over the 45 ATM VIs, measured on the
renders, the median width went from 0.93 to 1.00 of the original's and the height from 0.73 to 0.83,
with none wider than 1920 px.

**The user's two reviews of 2026-10-18 found the result too large**, the second naming a goal: about
1600 x 950 px for DQMH's `Main.vi`. The spacing above is now the tightest the tests allow, and each
structure's SIDE inset is 4 px tighter (top and bottom unchanged). Planned from the fixtures:

| VI | original | 2026-10-16 values | now |
|---|---|---|---|
| DQMH `Main.vi` (`dqmh-bank-main-original.txt`) | 1331 x 801 | 2224 x 1176 | 1752 x 1044 |
| DQMH `Main.vi` after NI's clean-up (`dqmh-main-ni-cleanup.txt`) | 3805 x 1692 | - | 1879 x 960 |
| DQMH `Stop Module.vi` | 1600 x 528 | 2780 x 591 | 2192 x 516 |
| ATM main | 1866 x 793 | 1837 x 537 | 1592 x 511 |
| `Test Find Account.vi` | 1183 x 839 | 1224 x 1136 | 1044 x 1070 |

Three things came out of getting there, each found by a test failing at a tighter value:

- **A multi-line subdiagram label's band follows its wrapped text** (`DiagramLayout.LabelBand`).
  The band above a structure's code was the label's OLD height, while LabVIEW re-wraps the label
  to the structure's width (section 6b saw the empty field it left). Delacor's six-line note over
  the Error frame's inner case took 103 px for what fits three lines there. This alone took
  Main.vi from 1089 to 1029 px high, with every spacing unchanged.
- **A node's label may reach into the gap beside it, never past it.** A label above or below a
  node takes no column width (section 6d), and at `ColumnGap` 28 or less "Fract/Exp String To
  Number" reached over the gap onto Find Account's indicator. The width box now takes the part of
  the label beyond `ColumnGap - LabelGap`.
- **`RowGap` below 18 is refused by two tests**: at 16 the Samples constant of LayoutCheck's Main
  sat in the run of the TDMS File Path wire, and a frame note was no longer at its frame's top.
  At 14 px it bought 14 px of Main.vi's height, so it stays at 18.

**Not taken: the top and bottom insets 3-4 px tighter.** That planned Main.vi 1752 x 1003, but in the
NI-cleanup fixture a refnum wire then left the case at the height of its top, the #DQMH_HowTo block
found every spot beside the case crossed by it and went ABOVE the case: 1879 x 1070 against 960.
`A_top_level_note_goes_beside_the_structure_it_belongs_to` refuses it. The wire test uses a
wire's bounding box, which over-states an L-shaped wire; settling that is open.

**The goal is not reached, and spacing is not what is left.** With every gap at its minimum (10, 6,
6, no lanes) Main.vi still plans 1530 x 1026: the height is the event loop over the message loop,
each sized to its tallest frame, and the width the data-flow columns where Delacor packs a chain
in two dimensions (section 6b). The remaining 150 x 95 px need that packing.

Applied live to `C:\Temp\CleanupDemo`'s `Main.vi`, restored to Delacor's original first: see
section 6h.

- **Columns follow data flow.** The column is the longest path from a source, the old Sugiyama
  layering.
- **A structure off the error chain goes as late as what it feeds allows.** As early as its inputs
  allowed, `Write Samples to TDMS`'s For Loop took the column before `TDMS Open`, which it does
  not feed. The path wire into `TDMS Open` then went round the loop. Now the loop stacks above
  `TDMS Open`, and the path wire runs straight along the bottom.
- **Parallel loops share a column, one above the other.** Two While Loops with no wire path between
  them, either way, run side by side, like a producer and a consumer. They go into the later of
  their two columns, and what follows them moves right. By longest path alone the ATM's consumer
  came three columns after its producer, behind the panel set-up only it waits for, and the two
  loops ran next to each other across 2295 px. The user's review of 2026-10-16: the original,
  stacked layout was better than ours.
- **A gap is as wide as the wires crossing it.** `ColumnGap` plus 2 px (`WireLane`, 6 until 2026-10-18) per
  wire beyond the second, counting wires from node to node and, in a frame, wires from the left
  border and to the right border. The frame's insets grow the same way. At a plain 28 px, five
  wires from the ATM consumer loop's shift registers crossed the gaps around its three subVIs, and
  `CleanUpWire` knotted them above the nodes.
- **A node never stacks on a structure.** It gets a column of its own in front of it, because a
  structure's height is what a diagram can least afford twice. This is how the "Error" frame came
  down from 417 to 311 px.
- **One straight error rail along the bottom.** Each node on it is set so that its error terminal's
  middle lies on one line, and everything else is stacked above it.
  - The rail carries ONE error chain: the one that enters or leaves by the border, else the
    longest. On a tie it goes to the chain that ran lowest.
  - A second chain (three property nodes chained among themselves) is not put on the rail, where
    the main chain's wire would run through it. Its own wires align it.
  - In DQMH's Main, the tie rule keeps the message loop under the event loop.
- **Nodes align to their neighbours.** A right-to-left pass, then a left-to-right pass, makes
  two-node wires level.
  - **Nodes pushed together stack so their wires do not cross.** `CleanUpWire` turns a wire just
    after its source. So of the wires climbing to a stack, the one from furthest left goes on top,
    and of the wires dropping to it, at the bottom. In the order of their sources' terminal
    heights, the three indicators of `Evaluate TDMS File` came out upside down, every wire across
    the other two.
- **Tunnels, shift registers and case selectors are levelled with the terminal their inside wire
  meets.** The user's review of 2026-10-16 named three wires; each rule below answers one.
  - Error ports sit on the rail, and an error port is the lowest port on its border.
  - **The selector is a port too.** DQMH's error enters its case structure through the selector.
    Left where NI's clean-up had it, the error rail bent down to it and back up.
  - **Several error ports on one border:** the one whose wire comes from the rail keeps it, the
    others stack above it in the order their wires come from. Two error wires then reach a Merge
    Errors outside without crossing.
  - **A wire that fans out inside enters level with its lowest end.** DQMH's class wire runs to
    both loops: it now enters near the rail, where Init sits, and branches up inside instead of
    climbing outside and coming back down.
  - **Ports fed by one node outside keep that node's terminal order.** Levelled by their inside
    wires, the Dequeue Message's queue, message and message data crossed, and `CleanUpWire` took
    the data wire right round the case structure.
  - **A border holds its ports one above the other.** Where a side needs more height than the
    structure has, the structure grows, and the room goes above the code, between the label and
    the content, where the ports stack over the error port. A shift register is a PAIR at one
    height, so it counts on both borders. `Shift Registers[]` hands back only the right register,
    and while the ports were spread per side a left tunnel of the ATM consumer loop landed on the
    left register of a pair.
  - **A lane next to the border.** Where a structure inside reaches the border, the inset grows by
    14 px (`Lane`). With 7 px, `CleanUpWire` routed the event loop's error wire backwards round its
    corner.
  - **An Event Structure's dynamic event terminals go to the top**, on both sides, above every
    other port: the user's review of 2026-10-16, after NI's clean-up had left them at the bottom
    and the registration refnum ran down the loop's edge to them. The loop's shift register then
    levels with them, so the refnum runs straight in. Delacor's original has them 66 px down its
    237 px structure, under the frame's header note; ours sit 57 px down.
  - A port with nothing inside to level with (a refnum passed straight through every frame) goes
    to the top, where DQMH carries such refnums.
  - Before these two rules, the event loop's shift register sat under its error tunnel at the
    height NI's clean-up had left it. `CleanUpWire` then routed the error wire round the whole loop
    rather than cross it.
- **A constant hangs on its consumer:** left of the terminal it feeds, and its label comes along.
  - A constant or value whose wire leaves by the RIGHT border (the stop terminal, an output
    tunnel) goes to the last column.
  - A constant for a filter node's `Discard?` goes to the top right, by the node.
  - **Constants on one node stack one above the other**, in their terminals' order and centred on
    them. Side by side they made a staircase as wide as all of them: an ATM test assertion with its
    long label constant and its expected value took 490 px, and since a column shares one left
    edge, every assertion in it moved right by that much. The user's review of 2026-10-16: "too
    flat vertically, still full width".
  - **A port fed by a constant gets the constant's height on the border**, so the constants in
    front of a structure stack with straight wires.
- **Compaction: a node moves left into the room its column leaves.** Columns are only the start.
  Each node then moves left as far as two things allow. Nothing beside it may overlap it in
  height, keeping `ColumnGap` and the lanes. And it stays right of everything that feeds it, so
  wires still run left to right.
  - Structures of one column move together, so stacked loops keep their shared left edge.
  - So do nodes of one kind in a column (same class, terminal count and size), such as a test's
    eight assertions. One by one they zigzagged, each as far as its own constants allowed.
  - The indicators then end the diagram again.
  - Columns alone kept the ATM's `Init ATM Panel` 300 px to the right, across empty diagram,
    behind the long constant of the `Build Path` that shared its column. That was the free space on
    the left in the user's review.
- **Constants on a chain rise over the node before.** Where only a node's own constants hold it
  back, they rise until they are clear, and the node moves left. This gives the staircase a person
  draws: each constant above the node before it, wired down.
  - Seven subVIs on one error wire in `Update ATM Panel`, each with a long label constant at the
    height of the chain, took 2023 px. Rising, they took 1352, against the original's 1293.
  - Structures never lift their constants: those must stay level with the ports they feed.
  - A constant rises at most 120 px above its terminal (`MaxLift`). With no limit, an ATM test's
    expected value rose 150 px and was wired down past four assertions. Over the 45 VIs of that
    project, the limit cost 3 % of the mean width.
- **A wire's run stays clear.** A wire that passes nodes on its way runs at the height of one of
  its ends, and `CleanUpWire` draws it through whatever stands there. In `LayoutCheck Main` the
  `TDMS File Path` wire ran through the `Samples` array constant hanging on `Create User Event`.
  Where both heights are blocked, what blocks one of them moves clear of it by 5 px (`Corridor`),
  the shorter way. Only a hanging constant on its own, or a free node with what hangs on it, moves.
  A wire crossing another reads; a wire through a constant does not.
- **A comment moves with the object it describes**, the nearest one within 40 px.
  - A comment on a subVI goes below it, any other above it.
  - In a frame, a comment on a node of the rail goes above even so. Below the rail it would make
    every frame of the structure taller by its height.
  - **On the top level a control or an indicator is no anchor.** Its wire leaves sideways
    through where the comment would hang. `Send Block and Wait`'s comment hung on its `User Event`
    control, across the wires to both subVIs. It is a note now, above the diagram.
  - **A comment keeps off wires as well as objects.** A wire runs somewhere inside the box its two
    ends span; `CleanUpWire` picks the turn, so nothing finer is known before it ran. Of the places
    above or below the comment, and at either end of its node's top or bottom, the nearest one
    that covers no object and no wire box wins. Failing that, the one that covers fewest wires.
- **A frame's note goes into room the frame has.**
  - A note is a comment of three lines or more (40 px, `FrameNoteHeight`) or wider than 300 px:
    a DQMH `#CodeNeeded` block. NI's clean-up puts these beside any node, so nearness says
    nothing about them.
  - The notes are placed only once every frame of the structure has its size, top-left first,
    then beside the code. A frame with little code has room to spare, because all frames share the
    size of the largest.
  - Where the notes fit nowhere, the structure may grow wider instead, if that costs less area than
    growing taller. Otherwise they stack at the frame's top-left, and the structure grows only by
    what that stack lacks above the code.
  - Stacking every note directly above its code (the rule before) put the code of every short frame
    at the bottom under an empty field.
- **A note on the top level goes beside the structure it was nearest to.** The candidates are
  its top on the side the note was on, sliding up that side as far as the diagram goes, then the
  other side, then above it. A place over a wire box loses first, then the one where the diagram
  grows more. DQMH's HowTo block lands to the right of the case structure's top.
  `LayoutCheck Main`'s note found the left of the consumer loop full of the wires climbing to the
  producer, went to the far right of the diagram, and left the top left empty. Sliding up its own
  side, it sits at the top left, beside the producer.
- **On the top level, controls start the diagram and indicators end it.** Every other node gets
  column 1 or later as a FLOOR in the column calculation, so what follows moves along. Raised
  after the fact instead, the ATM's `Current VI's Path` shared a column with the `Strip Path` it
  feeds, and its wire dropped and climbed between them.
- **A loop's stop terminal goes bottom right inside, its iteration terminal bottom left**, 11 px in
  as LabVIEW puts it in a new loop, both 12 px above the bottom border - a While Loop's and a For
  Loop's alike. The `i` used to be left where it was: once the layout made the loop shorter it sat
  under the border, hidden, its wire running down into the border (the user's review of
  `LayoutCheck Main`). Both are placed after the sizes (section 2). This line said LabVIEW kept a
  For Loop's `i` in place itself; the cold rebuild showed `Generate Samples`' outer loop with its `i`
  29 px under the border. A For Loop's `N` is no Terminal object and stays on the border.
- **Every wire is cleaned up three times.** In one pass, `CleanUpWire` routes a wire round the
  stale segments of wires it cleans after it: `LayoutCheck Main`'s five outputs to five stacked
  indicators came out with two crossing, and a second pass ran them apart. `Evaluate TDMS File`'s
  four outputs, each forked to `Format Report` and an indicator, still crossed after two; cleaning
  only those four again, in either order, changed nothing, and a third pass over EVERY wire ran them
  apart - the others have to settle first.
- **The diagram stays where it was, labels included.** The plan used to anchor the laid-out
  contents, labels included, at the old corner of the boxes, labels excluded, so every pass moved
  `LayoutCheck Main` right by the width of the labels left of its controls - 95 px a pass.
- **Frames of one structure share their rail,** so the error line runs straight through every
  case.
- **Width is kept for short subdiagram labels.** A structure is never narrower than its
  subdiagram label, up to 320 px (`SubdiagramLabelKeep`), because the dump does not carry the text
  and a narrower label clips.
- **Opaque structures move whole.** Flat and stacked sequences, timed loops and in-place structures
  are not arranged inside; they move as a whole and the answer names them.

## 4. Result on the acceptance subject

| | top level | message case | event structure |
|---|---|---|---|
| Delacor original | 1344 x 805 | ~545 x 400 | ~580 x 225 |
| NI Clean Up | 3805 x 1692 | 2525 x 790 | 2368 x 335 |
| ours, run 8 | 1937 x 1155 | 714 x 477 | 820 x 312 |
| ours, run 12, frames compacted | 1961 x 904 | 756 x 422 | 857 x 267 |
| ours, run 14, wires routed | 2031 x 904 | 756 x 422 | 871 x 267 |
| ours, run 15, event terminals at the top | 2031 x 904 | 756 x 422 | 871 x 267 |

Runs 8, 12, 14 and 15 left LabVIEW's Error List unchanged: the same five errors as Delacor's original,
all of them the module's `#CodeNeeded` places. No wire was broken and no object was lost.

**Still apart from the original:**

- **Frames are still larger than Delacor's.** All frames of a structure share one size and one
  rail.
  - A frame with little code still shows room between its note and its code.
  - A node that reaches below its own rail, deep inside a nested case, leaves a band under the
    rail in every frame.
  - Notes now buy height with width where that is cheaper, so the case structures are wider than
    the original.
- **Event Data Nodes stay where LabVIEW puts them**, near the bottom of the frame after a resize.
- **A shift register's own label does not follow its register** (`Data` in the message loop).
- **Wires around comments.** `CleanUpWire` routes around a comment box it would cross, so a long
  wire can loop.
- **Two terminal properties are not done yet:** panel terminals shown as icons (no VI Server
  property; a heap flag), and ordering the top-level controls by connector-pane row.

## 4a. A whole project: the ATM exam build

All 45 VIs of `C:\Temp\ATM_pylabview\Automatic Teller Machine` (application, Caraya tests and
runners), measured 2026-10-16. Each VI was laid out with one `lvai_layout_diagram` call (`verify`
off, no render), over a second server instance driven by raw stdio with a stopwatch around each
call:

| | VIs | first measurement | after the two fixes below |
|---|---|---|---|
| application VIs | 22 | 2.2-3.1 s, mean 2.4 s, total 53 s | 0.19-2.1 s, mean 0.39 s, total 8.6 s |
| Caraya test VIs and runners | 23 | 5.9-9.3 s, mean 7.6 s, total 176 s | 2.1-2.5 s, mean 2.3 s, total 53 s |
| whole project | 45 | 228 s | 62 s |

Two costs had nothing to do with the layout, and both are fixed:

- **The run route read each helper's panel before every run.** ActiveX can set and get a control
  by name but cannot list them, so the server asked the pylabview reader for the helper's controls
  every time: 0.73 s for the dump helper and 1.30 s for the apply helper, against 0.09 and 0.10 s
  inside LabVIEW on a small VI. That was about 2 s of the 2.3.
  - `PanelCache` keeps the list per file content: a hash of the VI's bytes and the reader's stamp,
    which covers the bundled pylabview too. It is held in memory and on disk under
    `%USERPROFILE%\.labviewmcp\cache\panels`, one entry per VI.
  - A changed VI, a changed reader or a pylabview update is a miss (`docs/aixml-backends.md`).
- **Each VI was loaded twice.** Opening a test VI's reference cold takes 1.6-2.5 s over ActiveX,
  because it brings Caraya's hierarchy along; an application VI takes 0.02 s. The dump helper and
  the apply helper each opened it by path, and LabVIEW dropped it in between.
  - `LabViewCom.HoldAsync` now keeps a reference on a thread of its own from the dump to the
    apply. It was held in 45 of 45 calls; the answer says so in `heldInMemory`.
  - The hold is released before compiled code is stripped from the file, because a pylabview edit
    must not run under a VI LabVIEW holds.
- **The first call after a helper changed** composes it again. Before the fixes a warm-up call on an
  11-object VI took 8.9 s against 2.2 s warm; after them, on unchanged helpers, it took 2.3 s.
  - The helpers themselves were always composed once and kept, under
    `%TEMP%\LabVIEWMCP\helpers-pylabview`.
- The plan itself takes milliseconds.
- **Before and after**, both Caraya suites passed (103 and 37 tests) and 45 of 45 VIs were
  executable, with no compiled code in any file. Only the 45 VIs changed: the `.lvproj` and the
  data file were untouched.

The first run put `ATM Main`'s producer and consumer loops side by side: 2295 x 301 px, against the
original's 1866 x 793. The user judged the original, with the loops stacked, better. The three
rules this added are in section 3:

- parallel loops share a column
- a border holds its ports
- a gap is as wide as the wires crossing it

They brought `ATM Main` to 1918 x 431, with the loops stacked.

The second review found the results too flat and still too wide: `ATM Main` had free space on
its left, a bent path wire, and `Test Handle Session Start` came out at 2118 x 462 px against the
original's 1396 x 739. Four more rules answered it, all in section 3:

- constants on one node stack
- compaction
- constants on a chain rise over the node before (at most 120 px)
- nodes of one kind keep one column

The control-terminal floor fixed the bent wire.

| | original | first run | now |
|---|---|---|---|
| `ATM Main` | 1866 x 793 | 2295 x 301 | 1627 x 444 |
| `Test Handle Session Start` | 1396 x 739 | 2118 x 462 | 1079 x 538 |
| `Update ATM Panel` | 1293 x 512 | 2029 x 184 | 1352 x 206 |
| all 45 VIs, median width / height / area | 1 | | 0.93 / 0.73 / 0.67 |

None is wider than 1920 px, and 42 of 45 got smaller. All 45 VIs stay executable, and both Caraya
suites pass.

Still open on this subject:

- **Chains stay flat.** `Update ATM Panel` is 206 px high against the original's 512. Its
  constants rise as a staircase, but no higher than `MaxLift`.
- **Inside the consumer loop** the shift-register wires still run as a bundle above the three
  subVIs, as they did in the original.

## 4c. The gRPC comparison build

The same project built through NI's converter (`C:\temp\LayoutCheck_grpc`, 2026-10-16) showed
two defects the composer never has, both texts LabVIEW clips in silence:

- **A comment sized too small.** NI's converter sized `Release Event and Notifier`'s comment to
  70 x 41 for 41 characters, and it showed "Releases run even after an". The dump reads each
  Text's TEXT now, and every short comment - no line over 60 characters (`FitLineChars`), not a
  subdiagram label - gets `Size to Text?` = TRUE in a pass of its own before anything moves:
  206 x 15, measured, the whole sentence. Not only a clipped one: deciding "clipped" from a width
  estimate flagged `One report line per channel.` in a box that fitted, and on a comment that
  fits the property changes nothing. A long block - DQMH's HowTo, a `#CodeNeeded` note - keeps
  its shape. The engine plans with the fitted box.
- **A subdiagram label clipped by its structure.** NI's converter sizes a structure to its
  contents and the label with it - "Append one line per" of "Append one line per channel",
  "Statistics of one" of "Statistics of one channel row". LabVIEW widens the label with the
  structure (measured: Frame Size 156 -> 260 px, and the label read the whole sentence), so the
  structure is now as wide as the label's text plus 24 px (`LabelTextPad`), up to 600 px. The
  box alone carried only the clipped width; `SubdiagramLabelKeep` still guards a dump without the
  text.

Text widths come from the composer's own table, `scripts/aixml-pylabview/parts/font-widths.json`
(`TextMetrics`).

## 4b. The LayoutCheck project

A project built for this check (`C:	emp\LayoutCheck`, 2026-10-16) has a producer and a consumer on a
user event, a TDMS evaluation and eight subVIs. The user's review of its first render named five
defects. Each rule in section 3 marked LayoutCheck answers one, and a test on the real dump of the
VI holds it (`DiagramLayoutCheckTests`):

| defect in the render | cause | now |
|---|---|---|
| `Keep Running` laid over `Blocks Written` | the indicator's label reached the frame border, so it was taken for a border node and not laid out | border nodes told by kind |
| the Stop terminal under the event data node | the composed data node sits 30 px in, so it was laid out and LabVIEW kept it where it was | the same |
| `TDMS File Path` wire through the `Samples` constant | nothing kept a wire's run clear | corridors |
| comments on wires (`Send Block and Wait`, the main VI's note) | a control as an anchor; wires not counted | no control anchors, wire boxes |
| `Evaluate TDMS File`'s indicators wired across each other | a stack ordered by its sources' heights | the turn order |
| `Write Samples to TDMS`'s path wire round the loop | the loop placed as early as possible | structures off the chain go late |
| the empty top left of the main VI | the note went to the far right | notes slide up their own side |
| the While Loops' `i` missing (second review) | left where it was, then under the shrunk loop's border | placed bottom left, after the sizes |
| `Source` floating in its frame, showing one field of three | the composer: data node 30 px in, every field on one row | the composer, see below |
| a Build Array whose four wires end on one small box | the composer: every input on the first row | the composer, see below |

What stays, because the wiring decides it: the main VI's `Release` and `Evaluate TDMS File` sit after
both loops, so the refnum and path wires to them run under the consumer loop. `Read TDMS Channels`
carries its file refnum round the read loop to `TDMS Close` in the same way. A person would wire them
through the loop; the layout does not change wiring.

A composer defect showed in the same renders. An enum or Boolean constant whose label sits LEFT of
its value had the label widened to its text and nothing moved after it. `create or replace` ran across
its own enum, and the enum's item field kept the donor's 12 px, so LabVIEW drew no item at all.
`aixml2vi.py` now moves every value part right of the label and widens the item field to the longest
item (`PylabviewInlineLabelTests`).

The second review found the same kind of defect in nodes that grow with their terminals. Each
harvested part carries ONE row, and every further terminal was cloned onto it. Build Array, Bundle,
Unbundle, Get and Build Waveform and the Event Data Node now get NI's geometry, read off NI's
converter's build of the same document (`PylabviewGrowableNodeTests`). And the Event Data Node
stands where LabVIEW keeps it, 8 px in from its frame's left edge at the top, where the composer had
it 30 px in, floating; LabVIEW kept it there through every move.

## 5. Switched on, 2026-10-16

`DiagramCleanup` runs this engine after generation, in place of NI's `BD.CleanUp` - the user's
decision after the ATM renders. Every route that cleaned up still does:

- `lvai_generate_vi` and `lvai_generate_vis`;
- the end of `lvai_generate_vi_with_events` and `lvai_wire_dynamic_events`;
- `lvai_add_class_method` and `lvai_lunit_add_test_method`;
- `lvai_swap_subvis` and `lvai_make_malleable`;
- the test generators.

What the step does:

- It keeps its name, `cleanUpDiagram`, and names the engine in `engine` (`lvai_layout_diagram`).
- It runs the pipeline without its verify pass, on the backend of the tool that called it.
- It holds the VI in memory from the dump to the apply.
- A layout that does not finish copies the generated VI back from the backup the pipeline took
  (`restored`), and the call stays `ok`, as before.

The DQMH-Main skip stays in the automatic pipeline until the user lifts it. A direct
`lvai_layout_diagram` call does lay out a DQMH `Main.vi`.

The front panel is LabVIEW's own algorithm (`cleanUpPanel`), since 2026-12-06 ported and written
into the file - `docs/panel-layout.md` (this line said "still LabVIEW's own algorithm", run by LabVIEW, until then).

## 6. Independent chains as bands, 2026-10-17

The symptom was a generated Caraya test, `Test Heater.vi` of an AF demo build. Its four cases
share nothing but the error wire, yet the column layout put every case's nodes into common
columns sorted by height, so every case's data wires crossed the others'.

**The rule.** On the TOP-LEVEL diagram, the data graph without error edges is split into
connected components. Where at least two of them have two or more nodes, the diagram is ALSO laid
out in bands, and both plans are scored:

- One band per component, stacked above the error rail. The component that met the rail furthest
  left in the original is the top band.
- Inside a band, each column's first node shares one top line, so a chain reads left to right.
- A node of a band stays in its band rather than going onto the rail. Only the pure error chain
  (`Merge Errors`, the test's `Define Test`) stays on the rail.

**The choice.** The plan with fewer data-wire crossings wins, and a tie keeps the columns. The
crossings are counted with orthogonal routing: out horizontally, a vertical 10 px after the
source, then horizontally into the sink. Error wires and wires that share an end are not counted.
Straight lines tied where the picture was plainly better.

Both arms are needed. Applied unconditionally, bands made DQMH Main 50 px taller and took a small
LayoutCheck VI from 1 crossing to 4. Inside a structure they broke the frame-note rule, so bands
are top-level only.

The user's review of the first render added three rules, all measured on the same fixtures:

- **What collects the bands' errors comes after the last band column** (`CollectAfterBands`).
  By longest path, the first `Merge Errors` took the column of the round-trip assertions, and
  LabVIEW routed two error wires backwards round it.
- **A constant never shares the column of what it feeds.** On the top level, the floor that gives
  the controls their own column lifted `written 1` into its Write's column. There it was stacked
  under the Write and its wire ran back up. What it feeds now moves one column on.
- **In a band, a constant that feeds several nodes goes UNDER the chain.** Level with the chain,
  its wire to the Assert ran at the chain's height, and `ClearCorridors` stepped the Read and the
  Assert down out of its way, one staircase per band.

| fixture | columns | bands |
|---|---|---|
| `test-heater3-generated.txt` (Test Heater.vi) | 5 crossings, 1104 px wide | **0**, 918 px |
| `test-heater1-generated.txt` (accessor test) | 5 crossings, 1148 px | **0**, 853 px |
| `test-sensor-generated.txt` (round trips) | 4 crossings, 1135 px | **0**, 903 px |
| every other layout fixture (ATM, DQMH Main, LayoutCheck) | | plan unchanged, move for move |

`LayoutBandTests` asserts both halves, plus no backward wire (`BackwardWires`, data and error) in a
banded test. The column numbers moved from the first version of this section (8, 7, 5) because the
constant rule changes the columns variant too.

**Live, on the pylabview backend.** `lvai_layout_diagram` on the real `Test Heater.vi`:

- 30 of 30 objects landed where planned;
- `execState` stayed 1;
- `Test Heater Methods.vi` was left unchanged;
- the Caraya suite stayed 5 of 5 green.

The render shows four straight bands: each class constant is left of its accessor, each `written`
constant is below and left of its Write, and every error wire runs forward into the Merge Errors
behind the last band.

**The grpc twin's method test tied, and the tie kept the columns** (2026-10-17). Its two cases
crossed nothing in the model either way, so the columns stayed, with both Reads stacked in one
column. LabVIEW then drew the class wires across each other. On equal crossings the variant with the
shorter vertical wire run now wins. That tie-break applies only where at least two bands are real
chains fed by constants: three nodes or more besides constants, and no panel terminal.

Without that restriction, two LayoutCheck helpers switched as well. One grew from 161 to 193 px
high. On the other, send-block, the bands lifted two error-chain functions off the rail. Both
helpers' chains start at panel terminals. The two grpc tests are fixtures now
(`test-heater-methods-grpc.txt`, `test-heater-accessors-grpc.txt`), as LabVIEW left them after
the generators.

**Still open:**

- LabVIEW routes `written 1` into the Assert's `Expected` from the right, round the `Label`
  constant beside it.
- The error wires still climb from the rail to each band's Assert.


### 6a. A case that asserts an error code, 2026-10-18

**Symptom.** The user's review of `IfaceUE_TDMS3\Tests\TDMS Logger\Test TDMS Logger Methods.vi`:
some class constants sat far from the Assert they belong to. In the case `Open creates file without
error (error code)`, the class constant and `Open` were at the bottom of the diagram and the
`Unbundle By Name` and the Assert were at the top, 520 px apart. NI's Clean Up did better on that VI.

**Cause.** A band is one connected component of the DATA wires (`Bands`). Such a case reads `Open`'s
`error out` through `Unbundle By Name` -> `code` into the Assert's `Actual`. That wire has an
error-named end, so it counted as part of the error chain, and the case fell apart into two bands.
`Group Name survives Close (error code)` split the same way at `Close`.

**Rule.** For the bands, an edge counts as data when an error cluster runs into a NAMED input that
is not an error input, such as `input cluster` (`ReadsErrorAsData`). The rail is untouched: the rule
applies only to band connectivity.

**Measured.**

- The plan for the dump `test-tdms-logger-methods-ours.txt` (the VI as our layout had left it) puts
  each class constant within 120 px of the Assert it feeds. Before the fix it was 471 px for case 1.
  It has 0 data crossings and no backward wire.
- Every other layout fixture keeps its plan, move for move. 72 of 72 layout tests pass.
- Live on a copy of the VI (pylabview backend, the branch build driven through
  `scripts/mcp_drive.py`): 38 of 38 objects landed where planned, the diagram went from 1134 x 717
  to 1134 x 624 px, and `execState` stayed 1.
- `Test TDMS Logger.vi`, which has no error-code case, came out unchanged.

**Still open:**

- The error fan-out from `Define Test` into every Assert climbs from the rail in vertical trunks
  that cross the bands. LabVIEW's wire clean-up places them, and NI's Clean Up shows the same.
- A `written` constant that feeds both the Write and the Assert sits under its band at the far
  left, so its wire to the Assert's `Expected` runs across the whole band.

### 6b. Delacor's own VIs in a DQMH module, 2026-10-18

**Symptom.** Laid out together with the whole of `C:\Temp\ATM_DQMH_Cold`, the Bank module's VIs
grew. `Main.vi` went from 1344 x 805 to 2530 x 1143 px, `Stop Module.vi` from 1604 to 3081 px wide,
`Test Bank API.vi` from 1295 to 1896 px. The frames showed large empty fields. All 76 VIs stayed
executable and every object landed where planned, so nothing but the picture showed it.

**Cause 1: a multi-line subdiagram label was measured as one line.** Delacor documents frames
with subdiagram labels of up to six lines. One example is "User specified a timeout of -1, so don't
wait ..." at 132 x 97 in a case 176 px wide. The rule that widens a structure to its label's text
(written for a one-line label NI's converter had clipped) took the 96 characters as one line. The
case was planned 502 px wide around 161 px of code. Its old six-line height was also kept as the
label band, so LabVIEW re-wrapped the label into fewer lines and left an empty field above the code.
Now a label holds `height / 15` lines, and the structure widens only until the word-wrapped text
fits those lines (`DiagramLayout.LabelWidth`, `TextMetrics.WrappedLines`). A one-line label behaves
as before. That case went from 502 to 209 px.

**Cause 2: one left inset for every event frame.** The code of an event frame starts right of its
Event Data Node. The inset was taken over ALL frames, so the widest data node (149 px, the Stop
Module event) pushed the code of all twelve frames 191 px in. Each frame now starts right of its
own data node (`StructShape.FrameDx`). Frame 7's code went from 212 to 88 px in.

**Measured.** Re-applied live to the five enlarged VIs: Main 2530 -> 2289 px, Stop Module
3081 -> 2756 px, Test Bank API 1896 -> 1813 px, Init Module 235 -> 165 px high. All five stayed
executable, and every object landed where planned. Fixtures `dqmh-bank-main-original.txt` and
`dqmh-bank-stop-module-original.txt`, tests in `LayoutDqmhFrameworkTests`.

**Cause 3: a comment became the leftmost object of its diagram** (the user's review the same
day). An arrangement starts at its leftmost object. Delacor's "#CodeNeeded - Initialize your state
data here." kept its old offset left of its node, so the code of the message loop's Initialize
frame started 172 px right of the border, behind empty diagram.

Three guesses were wrong before a measurement settled it, which is worth recording:

- Clamping the comment to its node's block helped only while the comment sat BESIDE its node. It
  stood below, so it changed nothing there, and it made `Synchronize Caller Events.vi` 1144 px wide
  against 791 by pulling a long note right that held nothing back.
- The lanes reserved for wires from the frame's left border were the next suspect. They were
  counted per fed node instead of per wire, which is wrong and is fixed (`Graph.LeftWires`), but
  it was not the cause here.
- Logging the arrangement before normalisation showed it: the comment at x = -142, the code at 0,
  and no free spot for it within 80 px in the dense code column.

Now a comment hanging left of all code slides to where the code starts, at the nearest free
height, and above all code when there is none. A comment beside its node is still pulled above
it, or below a subVI. The Initialize frame's code starts 30 px in. Main.vi is planned
2228 x 1176 px (2289 x 1143 before).

**Backward wires in `Find Account.vi` were a COMPOSER defect, not a layout one.** Its Index Array
reads three columns, and the composer had put all three index inputs on one pin. Fixed in
`aixml2vi.py` (`docs/aixml-backends.md`). A VI composed before the fix keeps the collapsed node
until it is recomposed or patched.

**Still open, and these are the larger part:**

- **Data-flow columns against Delacor's two-dimensional packing.** In the message loop's
  `Initialize` frame, Delacor stacks independent property and invoke nodes into 497 px. The engine
  gives each data-flow stage a column and needs 761 px. Stop Module's chain through four nested
  cases is the same at every level.
- **A comment with an ARROW to a node - closed 2026-10-30.** Delacor's "If the module isn't
  running anymore ..." points at the node it explains. The comment moved, the arrow stayed attached
  to the node, and the result was a long diagonal across the diagram, because the dump does not
  read where an arrow points. The HEAP does: a `label` carries `<attachment uid>`, that
  `attachment` element carries `<attachedObject uid>`, and the object with that uid is the target
  (heap bounds are `(top, left, bottom, right)`). `CommentArrows` reads them through `pylv_extract`
  (no LabVIEW, about 0.7 s) and matches each to the dump by its text and the offset to the target -
  the two coordinate systems agree up to a translation. An arrowed comment then hangs on its
  target however far off it sat; the answer counts them under `commentArrows`. The case that
  forced it: DQMH 7.1.2 drops a loose call for every Broadcast and private request with a
  `#DQMH_CodeNeeded` comment 80 px above it, past the 40 px nearness rule, so the comment became a
  note at the top right and its arrow crossed every loop of Main.vi.
- **The label band keeps the label's old height** after the structure grew wider. LabVIEW's
  behaviour for that height on a widened structure is not measured.

### 6c. Backward wires, measured, 2026-10-18

`scripts/lvbd_backward_wires.py` reads every saved wire through pylabview, with no LabVIEW. It
decodes the `compressedWireTable` (two-ended and fan-out formats, FINDINGS section 4) and counts
each horizontal segment that runs west for 8 px or more. **Wires inside an XNode are left out.**
Its generated diagram is never shown, and the Error Ring of every DQMH `--error.vi` carried two
backward wires nobody can see. The first count included them: 57 instead of 42.

Over `C:\Temp\ATM_DQMH_Cold`, all 76 VIs re-laid out with the rules above:

| | backward wires | of wires |
|---|---|---|
| after the first project layout | 42 | 2177 |
| after this section's fixes | 42 | 2177 |

The total did not move, but the distribution did:

- `Find Account.vi`'s backward wires came from the composer's collapsed Index Array, now 0.
- 31 of the 42 are in the generated Caraya test VIs. In `Test Find Account.vi` all twelve are one
  pattern: an Assert's `error out` going 25 px WEST into the Merge Errors tree behind the bands.
- 7 are in Delacor's Main.vi and 4 in its `Obtain ... Events.vi`.

So LabVIEW's router is not what produces most of them: the Merge Errors tree is placed so that
each Assert's error wire has to come back to reach it. That is a placement rule to fix next. A
router of our own would go through `Connect Wire` with Wiring Specs (`Joints[]` is read-only) and
is not needed for that pattern.

### 6d. The Merge Errors tree, labelled primitives and Find Account, 2026-10-18

The user's review of the re-laid-out project named three more faults.

**The Merge Errors tree behind a Caraya test sat at the bottom.** Its first-level merges were
stacked from the rail up, so in `Test Find Account.vi` they sat at y 618-828 under asserts spread
from y 52 to 809. That test lays out in COLUMNS, not bands (no crossing to save), so the band-only
`CollectAfterBands` never touched it. `TreeRows` now runs in both variants. It moves a column only
when everything above its rail is a pure error collector (two inputs or more, all error wires),
centres each such node on its inputs, and keeps the rail's node in place. The merges now form a
tree beside their asserts (`LayoutDqmhFrameworkTests.A_merge_errors_tree_sits_beside_what_it_collects`).

**Backward wires did not fall with it.** `scripts/lvbd_backward_wires.py`, over all 76 VIs:

| | backward wires |
|---|---|
| before this section | 42 |
| after | 46 |

`Test Find Account.vi` still has 12, one per assert. The pattern is now the fan-out from
`Define Test` into each assert's `error in` (bottom left of the assert). That is the row where the
assert's `Label` constant hangs, so LabVIEW's router comes in from above and turns 25 px back.
This is a placement question about the constants, not about the merges. It is open.

**A composed primitive showed its donor's label.** 12 of the harvested prim parts carry a VISIBLE
label (objFlags `0x170142`, bit `0x8` clear). Find Account's "Fract/Exp String To Number" stood
over its icon, 150 px wide. The composer now hides a primitive's own label (`|0x8`, as
`_hide_label` already wrote for cluster fields), as LabVIEW places a primitive
(`PylabviewPrimLabelTests`). Three composed VIs of the project had one and were patched.

**A node was as wide as its label.** Bounds is icon and label together, and the parser widened the
object to the label's end. For a node with terminals, the outline of its terminals is now the
node; the rest is overhang (`DiagramModel.Parse`). A label above or below a node takes no column
width in `MakeBlock`, but it stays an obstacle.

**Find Account's Index Array wires left the node underneath.** The heap patch that gave its Index
Arrays NI's geometry moved the terminals and not the saved wires. LabVIEW repaired the old wires
on load, and `Clean Up Wire` did not straighten them. Re-patched with every wire touching an Index
Array reset to the composer's neutral table for its end count (`parts/wiretables.json`). LabVIEW
then laid them out afresh. A native NI Index Array of five indices
(`General Least Squares Fitting.vi`) has exactly the composer's geometry, so the node itself was
right.

### 6e. Constants keep a node's wired inputs clear, 2026-10-18

**Cause of the twelve.** An assert's `Expected` (row 0) and `Label` (8 px in, rows 0-16) constants
were stacked one under the other and centred on their terminals. That put the `Label` constant
directly left of the node on rows 6-21, over the row of `Actual` (8-16, fed by the subVI under
test) and 3 px above `error in` (24-32). The error fan-out from `Define Test` found no way in
from the left, came down from above and turned 25 px back into every assert.

**Rule.** A stack of constants hanging left of a node keeps the rows of the node's OTHER inputs,
the ones a wire feeds, clear by `WireClear` (6 px). When it cannot, it is lifted above them.
Structures are exempt: their left border is ports, placed by `Ports`. Without that exemption the
ATM command loop's shift-register constants were lifted over the loop and two wires turned back
in the main VI and its four copies.

**Measured** with `scripts/lvbd_backward_wires.py` over all 76 VIs of ATM_DQMH_Cold:

| | backward wires |
|---|---|
| before | 46 |
| after | **13** |

Every Caraya test VI is free of them; `Test Find Account.vi` went from 12 to 0. 11 of the 13 left
are in Delacor's own VIs (Main.vi 7, the two `Obtain ... Events.vi` 2 each), and one each in
`Apply ATM UI State.vi` and `Find Account.vi`. All 76 VIs stayed executable.

**The cost is height.** A test VI's band is about 25 px taller per assert, because Expected and
Label now stand above the assert: `Test Find Account.vi` 839 -> 1136 px. Left of the assert the
only free row is 8 px high (`Register with caller test`), too low for a constant.

Two wire tables are not decoded yet (`Get Sync Refnums.vi`, `Apply ATM UI State.vi`). The script
counts them as `undecoded` instead of guessing.

Test: `LayoutDqmhFrameworkTests.Constants_left_of_an_assert_keep_its_wired_inputs_clear`, which
fails without the rule (a Label constant on an assert's `error in` row).

### 6f. Index constants beside their indices, 2026-10-18

The user's next review: Find Account's second Index Array still looked wrong. Its three column
constants stood over the node and their wires knotted in the gap. Two rules had put them there.

- **6e lifted the stack over every wired row.** The wired row here is the array input (0-18),
  directly above the indices (18-42). Now the stack goes above OR below the wired rows, whichever
  is the shorter way, and for an Index Array that is below the array input, beside its indices.
- **The compaction's staircase lifted all three.** It lifts a node's constants so that the node
  can move left, written for a chain of subVIs with ONE long constant each. Now it lifts only a
  node holding exactly one constant.

Planned: the constants at 82/105/128 against an array row that ends at 76, in index order
(`LayoutDqmhFrameworkTests.Index_constants_go_under_the_wired_array_input`, which fails without the
change). Live, the wires run straight into the indices, except that `column 2`'s crosses
`column 3`'s. The constants are 23 px apart and the indices 8 px, so each wire needs a vertical
of its own. LabVIEW's router lays each wire out alone and put `column 3`'s vertical left of
`column 2`'s. A layout cannot force that order; only wire geometry of our own could.

Over all 76 VIs: **11 backward wires** (13 before), every one in Delacor's VIs (Main.vi 7, the
two `Obtain ... Events.vi` 2 each). All stayed executable. `Run Verify Account.vi` grew from 552 to
700 px wide, where a stack of constants no longer rises.

### 6g. Wire geometry of our own for a constant fan, measured, 2026-10-18

**Not through `Connect Wire`.** Its `Wiring Specs` input is a two-dimensional STRING array, read off
the composer's harvested part (`invoke__LV_Terminal__Connect Wire.xml`). The strings' format is
documented nowhere, and none of the five cached exports that call `Connect Wire`, NI's scripting
examples among them, wires it. Probing it would mean guessing at a VI Server input, which is how
LabVIEW has been killed here before.

**Through the heap, with the composer's encoders.** `scripts/lvbd_fan_route.py` reads a
block-diagram heap through `wire_route.Geometry` and `Hotpoints` (the composer's terminal
rectangles and calibrated hotpoints). It finds every node fed by two or more two-ended wires from
constants and writes each wire's `compressedWireTable` as east, vertical, east, with the verticals
staggered across the gap. Where the fan rises, the lower constant turns farther right; where it
falls, the upper one does. The first vertical stands 6 px right of the constants' hotpoints.

**Measured on a copy of Find Account** after the layout had saved it. One fan of three wires was
rewritten (`040801000C0A`, `040801001219`, `040801001828`: 12, 18 and 24 px east, up 10, 25 and
40 px). LabVIEW kept that geometry on load. The render shows three straight steps where
`Clean Up Wire` had crossed `column 2` and `column 3`, and the VI stayed executable.

**It runs after the layout's save, as step 4b of `lvai_layout_diagram`** (`routeFans`, default
true, `DiagramCleanup.FanRouteAsync`). The layout's own `Clean Up Wire` would replace every table,
so the step comes after the save and after any compiled-code strip, with the VI released from
LabVIEW, and rebuilds only when a table changed. A VI that carries compiled code is skipped and
says so (`fanRouting.skipped`), as every pylabview edit here leaves one alone. The answer reports
`fanRouting.fans` and `wiresRewritten`. Tests: `FanRouteTests` (a composed fan of three
constants gets staggered verticals in the non-crossing order; the summary is parsed).

Applied to all 76 VIs of ATM_DQMH_Cold: 190 wires in 21 VIs rewritten, no step failed, every VI
still executable, and 12 backward wires (11 in Delacor's VIs). Find Account's column constants
and every assert's Expected and Label now run in straight steps.

### 6h. Applied live to CleanupDemo's Main.vi, 2026-10-18

`C:\Temp\CleanupDemo` is a fresh Singleton DQMH module. Its `Main.vi` was restored to Delacor's
original before each run, then laid out by a server built from the changed tree, over raw stdio:

| engine | planned and landed | objects where planned | executable |
|---|---|---|---|
| 2026-10-16 spacing | 2224 x 1176 | 140 of 140 | yes |
| first review (gaps half way back) | 1990 x 1089 | 140 of 140 | yes |
| second review (section 3, "The spacing") | 1752 x 1044 | 140 of 140 | yes |

The render of the last one: the error rail straight along the bottom, both loops stacked, nothing
overlapping. One cosmetic point: the `External Launch?` label of the right-hand case sits on that
case's top border. The goal of about 1600 x 950 px is not reached; section 3 says what is left.


**The whole of `C:\Temp\ATM_DQMH_Cold`, the same day** (already laid out once by the earlier
engine): 76 of 76 VIs laid out, every object where planned, no helper error, all 76 executable
afterwards. 40 of Delacor's Bank VIs carry compiled code before and after alike; the layout leaves
a VI that already had it as it was. Sizes now against the previous layout: Bank `Main.vi`
2224 x 1095 -> 1815 x 958, `Stop Module.vi` 2744 -> 2164 px wide, the four request API VIs
(`Verify Account.vi`, `Withdraw.vi`, `Get Balance.vi`, `Deposit.vi`) about 2700 -> 2320 px - still
over 1920, one long Delacor chain each - and `Test Find Account.vi` 1183 -> 1003 px wide. In the
message loop's short frames the code still sits low under an empty field: all frames share the
tallest frame's size and one error rail.

### 6i. The user's third review, and where the time goes, 2026-10-18

The user pointed at Bank `Main.vi`'s Error frame: less "exactly one behind the other", the
`error out` local higher, comments placed so the code has room, and speed.

**Time per step, measured.** `lvai_layout_diagram` answers `timingsMs` per step now (hold, dump,
plan, apply, verify, stripCompiled, fanRouting, render). Over ATM_DQMH_Cold's 76 VIs through ONE
server process, as an agent calls it: hold 29.6 s (loading each VI, a Caraya test 1.6-2.5 s), dump
11.1 s, plan 0.2 s, apply 15.2 s, **verify 36.8 s**, fan routing 9.0 s - 102 s in all. The verify
dump ran after the fan routing, which releases the VI for its pylabview edit, so it loaded every VI
cold a second time. Fan routing and compiled-code stripping change wire geometry and compiled code,
never where an object is, so the verify now runs while the VI is still held: verify 10.9 s, the run
81.7 s on a fresh copy of the same state (-20 %). A process per VI instead of one cost only about
4 % - the time is LabVIEW's, not the server's start. Fan routing on a VI with no fan cost 1.0 s over
15 VIs, so it keeps its extract.

**An error branch sink leaves the rail** (`IsErrorBranchSink`). A node that reads the error and
passes nothing on, while its source carries the error on to another node or out by the right
border, goes above the rail. The error edge is told by the SOURCE's terminal too - a local
variable's own terminal is named after the local, so the edge into DQMH's `error out` local was not
an error edge by its sink. Test `An_error_local_the_chain_only_branches_into_sits_above_the_rail`.

**Comments.** A node comment that reaches past the code costs its growth in `PlaceComment` (width
3x, height 2x per px). A frame note goes beside the code only where widening costs less than HALF
the area of growing - width counts double, since a diagram runs out of width first. With area
counted alike, the Error frame's notes went beside the code once another frame came out lower and
the message loop grew 340 px wider for 137 px less height.

**Tried and taken out: balancing the columns.** Longest path puts every node with nothing before it
into the first column, and the tallest column of a frame was given nodes to later columns, each
kept before what it feeds and no wider than its new column. The Initialize frame of
`dqmh-main-original.txt` went from 568 x 279 to 539 x 216 - but the frames of one case share one
rail and one size, and the whole case did not come down: Bank Main 1044 -> 1014 px high, while
`dqmh-main-original.txt` grew 32 px wider at the same height and the NI-cleanup fixture 9 px
higher, and a frame note lost its place at the frame's top. A frame's height is the maximum over
its case's frames of code above the shared rail plus code below it; lowering one frame pays only
when it is that maximum.

**Also tried and not shipped: putting a frame's notes side by side**, re-wrapped narrower. The
apply helper can be taught to write a comment's `Bounds:Area Width` and `Area Height` (whether
LabVIEW accepts the write is NOT measured), and LabVIEW's free labels wrap at about their width
minus 20 px (fixtures, `Bold` underestimated). It was dropped because the Error frame, whose two
`#CodeRecommended` notes it would put side by side, is not the frame that sets the message loop's
height.

**Result on ATM_DQMH_Cold**: 76 of 76 laid out, every object where planned, 76 of 76 executable;
Bank `Main.vi` 1815 x 958 -> 1815 x 943, the `error out` local above the rail in the Error frame.

### 6j. Parallel layout in one process: `lvai_layout_diagrams`, 2026-10-18

**Two server processes sharing one set of helper VIs read each other's answers.** Both ran
`lvbd_layout_dump.vi` and `lvbd_layout_apply.vi` - one VI each in LabVIEW's memory - and wrote and
read their controls at the same time: 49 of 76 VIs came back `dumpFailed` or with `landedExactly: 0`
(the verify dump had read another VI). With helper VIs named per process the same two processes
laid out 76 of 76 where planned, and four processes took 46 s against 73 s for one.

**In ONE process every ActiveX operation was serialised** by `LabViewCom`'s gate, added 2026-10-14
after two operations on the same VI raced (`Error 1026`). So the gate has LANES now: an operation in
a lane runs beside the other lanes and never beside a default one; everything that is not a worker
of `lvai_layout_diagrams` is in the default lane and runs alone exactly as before. Each worker gets
`lane<N>` and `ComposedHelpers` names its helper VIs after it (`lvbd_layout_dump lane0.vi`); a
worker never shares a VI with another.

**Measured over ATM_DQMH_Cold's 76 VIs, one call, one process, fresh copies of the same state:**

| workers | wall | result |
|---|---|---|
| 1 | 78.2 s (117.5 s on a first run) | 76 of 76 where planned |
| 2 | 46.2 s | 76 of 76 |
| 4 | 35.1 s (35.2 s twice) | 76 of 76, all 76 executable afterwards |
| 8 | 31.8 s | 76 of 76 |

The first call with a new number of workers composes that many helper sets (63 s for four instead
of 35). Four is the default. (On grpc, removed 2026-12-21, the tool ran one VI after the other: NI's
service running two helper VIs at once was never measured.)

### 6k. Layout at compose time on pylabview: measured, not built, 2026-10-19

**The question** (the user's): a VI we generate is AIXML first, so why load it into LabVIEW and
read it back for the layout? AIXML carries no coordinate, no size and no terminal position, so the
engine cannot plan from it. What could plan from it is our COMPOSER, which knows node sizes from its
parts, terminal hotpoints and wire geometry when it writes the heap - so the layout could be
written at compose time and the `cleanUpDiagram` step skipped.

**What that step costs on a freshly composed VI**, measured through `lvai_layout_diagrams`
(`parallel: 1`, `verify: false`, as the step runs it) on four VIs composed from
`accumulate-across-a-loop.xml`, `user-event-two-loops.xml`, `lvbd_coercion_dots.xml` and
`lvai_exec_state.xml`:

| VI | hold | dump | plan | apply | fan routing | total |
|---|---|---|---|---|---|---|
| accumulate-across-a-loop | 86 | 257 | 68 | 387 | 386 | 1189 ms |
| coercion | 92 | 194 | 14 | 337 | 99 | 739 ms |
| exec state | 67 | 112 | 4 | 216 | 59 | 461 ms |
| user-event-two-loops | 60 | 252 | 18 | 348 | 77 | 758 ms |

Composing the same VIs took 0.5-1.9 s each. A layout written at compose time would save the hold,
the dump and the apply - **0.4 to 0.7 s per new VI**. An agent build of thirteen VIs would gain about
7 s, about one model turn (`docs/workflow-economics.md`: 7.1 s median per turn).

**What it would cost**: a model of the diagram built from the composer's guesses rather than from
LabVIEW, where LabVIEW decides several sizes itself on load - constants sized to their text, a
structure's Frame Size, tunnel positions, subdiagram labels re-wrapped - and the apply's
`CleanUpWire` over every wire, which the composer's own wire geometry does not reproduce. A layout
planned on geometry that LabVIEW then changes lands off, and only a render shows it.

**Decision: no-go**, on these numbers. The time in a layout run goes to LabVIEW loading VIs that are
NOT new - an existing project's test hierarchies took 14.8 s for one VI (section 6j) - and to model
turns, not to the 0.4-0.7 s a new VI's layout costs inside the same tool call. Revisit if a build
generates hundreds of VIs in one call, or if the composer's geometry is ever measured to match
LabVIEW's dump object for object.

### 6l. The user's review of Bank `Main.vi`, 2026-10-19

Four points on `C:\Temp\ATM_DQMH_Cold\Libraries\Bank\Main.vi`, each with the rule that answers
it. The dump of the VI as the previous engine had left it is the fixture
`dqmh-bank-main-ours.txt`; tests in `LayoutDqmhFrameworkTests`.

**"The cluster constant belongs above the Bundle."** A Bundle's or Bundle By Name's cluster input
is the full-height strip left of the output, and a wire comes down onto its top. The engine hung
the constant left of the strip's middle like any constant, and its wire climbed round the node's
elements. Delacor's own Main has it over the node (Stop Module: bottom 29 px above the node, right
edge left of the strip). Now a constant feeding that terminal (`DiagramLayout.IsTopEntered`) goes
above the node, its right edge 8 px short of the strip's middle, `StackGap` above the node and its
label.

That made two other rules necessary:

- **Column stacking by parts, not rectangles** (`Clearance`). The taller block pushed the Status
  local in the same column 41 px up, though nothing stood above IT but air beside the constant. Two
  blocks in one column now keep `RowGap` only between parts that share an x. A part BESIDE its node
  (a constant hanging left, a comment right) counts as reaching over its node, because its wire
  crosses that row: slid beside another block's node, a Caraya test's label constant sat on that
  node's `error in` row (`Constants_left_of_an_assert_keep_its_wired_inputs_clear` caught it).
- **A frame note may make the frame a little taller instead of wider** (`FitNotes`). The Stop
  Module frame's note no longer fitted under its code by 7 px and went beside it at 174 px more
  width. The frame may now grow up to `3 x RowGap` in height where that costs less area than the
  width (counted double, as before) or the stack at the top.

**"Rather a wire crossing than wires running backwards."** In the Verify Account and Get Balance
event frames the Account Number wire went right past the Enqueue and came back. The cause was
placement: the cluster constant and the message-name string constant stood in the column the wire
had to come down, the string lifted there by the compaction staircase.

**"If you have the room, use it."** Every frame of a structure takes the size of the largest, so
those two frames held 250 px of code in 770. `UseTheRoom` arranges such a frame again with wider
gaps (48, 36, 24 or 12 px more, widest first) and keeps the first variant that stays inside what the
structure has anyway: no wider than the widest frame, no higher above the shared rail or below it
than the highest. In that variant:

- the extra gap also holds before the first column (the Event Data Node's wires come down there)
  and between a constant and the column before it;
- no constant is lifted over the node before it (the staircase saves width, and width is free
  there), and the columns stay strictly left to right;
- a constant keeps clear of the rows its node gets from the frame's LEFT border as well, such as
  the Enqueue's Message Queue. Applied everywhere, this lifted every Enqueue's constant and made
  Main 80 px higher, so only here.

A frame with a note of its own is not spread: the code of the NI-cleaned Main's Start Measurement
frame rose, and its `#CodeNeeded` block left the frame's top left. A structure's shape no longer
depends on where it is arranged, so it is computed once and reused by every variant
(`ctx.Shapes`).

**A wire from the left border keeps its run clear** (`ClearCorridors`). The Verify Account frame's
Message Queue port is levelled with the Enqueue's queue input, and the Bundle stood at that height:
LabVIEW took the queue wire under the rail and back up. A free node in that run now moves out of it,
like one in the run of a wire between two nodes.

**"The Boolean wire runs flush with the case structure's border."** In the Deposit and Withdraw
message frames, `wait for reply` selects the notifier case. Its selector has no wire inside to be
level with; at its height the reply payload constant stood in the way, at the source's height the
subVI on the rail, and LabVIEW routed the wire under the rail along the frame's bottom border.
`FreeSelectors` moves the selector to the nearest height on its border from which a plain step
reaches it - out, one vertical, in - past no object, and where none exists moves the case itself
(off the rail only, onto nothing, up to `MaxLift`). A crossing with another wire is accepted. The
chosen height is kept in the arrangement (`PortY`), not on the shared shape, so a variant that is
not chosen moves nothing.

**Measured live** on Main.vi (pylabview backend, the branch build over `scripts/mcp_drive.py`):

| | before | after |
|---|---|---|
| top level | 1815 x 943 | 1767 x 949 |
| objects where planned | | 193 of 193 |
| `execState` | 1 | 1 |
| backward wire segments (`lvbd_backward_wires.py`) | 18 | 10 |

The render shows all four points answered: each Bundle's cluster constant over it, no wire
running back in the event frames, the `wait for reply` wire reaching the selector in the open, and
Verify Account and Get Balance using their frame's width.

**Over the other 75 VIs of the project, planned dry** (nothing written): 38 would change, and the
committed engine plans those 38 to the same sizes, so the project on disk is simply not a fixed
point of the current engine; it was laid out by an earlier one. Only `Main.vi` and `Status
Updated.vi` (647 x 325 -> 647 x 259) differ from the committed engine's plan.

`LABVIEWMCP_LAYOUT_DUMP` names a folder that receives every dump `lvai_layout_diagram` reads, as
`<VI name>.txt` - a fixture taken from the VI the user is looking at, with `dryRun` changing nothing.
`scripts/lvbd_backward_wires.py` needs the bundled pylabview's own interpreter
(`pylabview\python.exe` beside the exe); a system Python answers `no diagram heap` for every VI.

**"A small gap from the cluster constant to the wires"** (the user's next review, 2026-10-20). In
Get Balance and Verify Account the Event Data Node's Account Number wire ran level with the top
of the cluster constant over the Bundle and turned down its left side, touching its corner. A
constant over its node now keeps `WireClear` from the wires coming into that node wherever they
would run along its top or bottom edge; a wire well inside its height ends left of it and is
left alone (`AlongEdge`). The constant moves on its own - between the wire and its node, or up
into the band the shared rail leaves above that frame's code - and never into the run of a wire
from the left border. For wires between laid-out nodes that is `OverNodeOffWires`; for the Event
Data Node, which is not laid out, `DataNodeOffConstants` runs once the frame's place in its
structure is known. Two attempts were taken back, both on the live render:

- moving the Bundle with its constants instead: in Stop Module the Bundle By Name went down under
  the Event Data Node's rows;
- an unbounded step for a node in the run of a left-border wire: the same Bundle By Name went
  32 px down out of the Message Queue's run. That step is now at most `RowGap`.

**Still open:** the message loop's short frames still have their code at the bottom under an empty
field - the frames share the tallest frame's height and one rail, and "use the room" works on
width only. The Deposit frame's Wait Notifier wire climbs over the Merge Errors to the case it moved.

### 6m. The wires that still ran back, 2026-10-20

The user's next review of Bank `Main.vi`: almost right, but single wires still ran backwards.
`scripts/lvbd_backward_wires.py --list` now names each one's ends (kind and rectangle in its
diagram, through `wire_route.Geometry`), and `--detours N` lists every two-ended wire drawn N px
or more longer than the plain step between its ends - a wire taken round something without going
west, such as one run along a frame's bottom border. From 11 backward segments:

- **A constant in the column of what it feeds, inside a frame.** In the Initialize frame
  `Initial Message` feeds the Status indicator and the Status bundle; by longest path both it and
  the indicator took the first column, and its wire ran back up. The rule held on the top level
  only. In a frame now only what the constant feeds moves a column on, and after it what must stay
  right of that: moving every node from that column on, as the top level does, gave the
  Initialize frame - most of whose nodes start in the first column - a column more and Main.vi
  200 px of width.
- **A tunnel on the TOP border** (`TopTunnels`). The reply payload enters the notifier case of the
  four request-and-reply frames through its top border, and the scripting put it at the right; its
  wire ran 33 px west to Send Notification in all four. A top tunnel now stands left of the
  terminal it feeds, and the structure gets the room for that on its left (`TopTunnelRoom`). Four
  segments, and two detours from a Merge Errors to a selector with them.

Measured live: **11 -> 4 backward segments**, every object where planned, `execState 1`.

**What remains is LabVIEW's router, not the placement.** The plan has a free plain step for most of
the remaining detours - the four `wait for reply` wires going down to the frame's bottom border
first, the refnums passed through a frame jumping over a node, the Stop Module frame's Message
Queue - and `Clean Up Wire` still goes round. So the fan routing step (section 6g) gets a second
pass in `lvbd_fan_route.py`: a two-ended wire with a segment west, or `DETOUR` (40) px longer than
the plain step, is written as out, one vertical, in, past no object of its diagram (`MARGIN` 3 px),
crossing other wires if it must - the user's rule of 2026-10-19. Where no single vertical is free
it tries two, and keeps that only where it is shorter than LabVIEW's own route: over a column of
nodes LabVIEW's way round IS the short way (`Apply ATM UI State`, five such wires, all left
alone). The answer reports `fanRouting.detours`. Two heap differences mattered: the composer
keeps a diagram's objects in `nodeList` and LabVIEW in `zPlaneList`, and the composer's top-level
diagram is no `SL__arrayElement`; and a wire's own end objects are found as the objects holding
its end terminals, a front-panel terminal being its own object. Test:
`FanRouteTests.A_wire_drawn_backwards_gets_the_plain_step`.

On Main.vi it would rewrite 6 detours - but **the fan routing step skips a VI that carries compiled
code**, and Delacor's scripting saves every Bank VI with it. So for Main.vi the second pass needs
the compiled code stripped first, which makes it source-only; that is not done without the user's
word.

**The user agreed, 2026-10-20**, for Main.vi: stripped with `pylv-strip-compiled.py` (33 -> 18
bundle files, `SourceOnly="1"`), then laid out again. Fan routing ran: 7 detours given the plain
step, **4 -> 1 backward segment**, 193 of 193 objects where planned, `execState 1` with an empty
Error List, the file source-only after the layout's save. The render shows `wait for reply`
reaching the selector directly. What stays is what has no free plain step: the refnums passed
through three message frames jump over a node on their line, and the Stop Module frame's Message
Queue goes under the Bundle By Name.

### 6n. One sequence on one error wire is not several chains, 2026-10-27

**Symptom.** The user's screenshot of `Read CSV (baseline).vi` (`C:\Temp\NeilProblem`) after our
layout: the error wire left `error in`, climbed to a timer at the top-left of the diagram, came down
through the file chain, dropped to `Clear Errors` near the bottom, climbed into the per-channel loop,
climbed again to a second timer at the top-right and dropped to `error out`. Read off the dump, the
error terminals along the chain sat at **454, 119, 191, 366, 234, 458, 275, 139, 454** - only the
three pure-error objects (`error in`, `Clear Errors`, `error out`) were on the rail.

**Cause: the bands rule (section 6) applied to a VI it was not written for.** The VI times its whole
run: `Relative Seconds` -> Open -> the read loop -> Close -> `Clear Errors` -> the per-channel loop ->
`Relative Seconds`, all on one error wire. Without its error edges the data graph falls into three
components of two or more nodes - the two timers with their subtraction, the file chain, and
`Clear Errors` with its constant - so bands were tried, and they WON: the timers' long wire runs
uncrossed along the top in bands, and the score counts no error wire, so the zigzag cost nothing.
`Bands()`'s own comment states the premise it never checked: *several independent chains that share
nothing but the error wire*. Here the error wire leaves the timers' band, runs through the file
chain, and COMES BACK - the bands are steps of one sequence, not independent cases.

**Rule.** Bands apply only where the error wire visits each band in ONE stretch
(`DiagramLayout.Interleaved`). Walking forward along error edges, reaching a node's own band again
after passing through another band means interleaved, and the columns layout is kept. Only bands of
two nodes or more count; a node alone - Merge Errors, Define Test, a panel terminal - is the rail. A
generated test still passes: Define Test's fan-out enters every case's band from the rail, never
from another band.

**Measured.**

- The fixture `read-csv-baseline-ours.txt` is the dump of the VI as our layout had left it, and
  today's engine reproduces the screenshot from it exactly: the banded plan put every object where
  the user saw it. With the rule the plan equals the columns plan, and the seven chain nodes'
  error terminals (both timers, Open, Close, `Clear Errors`, `error in`, `error out`) plan at
  322-322.5 px - one line. Test `A_single_sequence_on_one_error_wire_keeps_its_rail`.
- Every other layout test passes, 97 of 97 - every band test among them, so the generated Caraya
  tests are still banded.
- Live on a copy, through the branch build driven by `scripts/mcp_drive.py`: 38 of 38 objects where
  planned, `execState 1`, **1558 x 376 -> 1736 x 283 px**. The render shows the error wire as one
  straight line from `error in` to `error out`, the read loop's and the per-channel loop's error
  tunnels on it.

**Still open.** The first timer's output feeds the subtraction at the far right, so its wire spans
the whole diagram. With both timers on the rail, LabVIEW's `Clean Up Wire` takes it along the
bottom, under the rail, and up again at the subtraction - crossing the rail at both ends. In bands it
ran along the top uncrossed, which is why bands won on the count. That is a long wire's routing,
not a placement the plan can improve without lifting a chain node off the rail.

### 6o. The window opens on the code, 2026-10-31

The user's screenshot: `Process Reading.vi`, generated and laid out, opened on an EMPTY block
diagram. Its code sat at x -22..250, y 40..228, and the window's view - the heap's own `pBounds`,
the region the window shows when the VI opens, in DIAGRAM coordinates - was still the composer
skeleton's `(243, 336, 763, 1153)`. NI's examples put it round their code: Build Array, code from
281/301, `pBounds (270, 271, ...)`; Running Average, code from -37/-73, `(-42, -85, ...)`.
`dBounds` (which `fit_diagram_view` fixed earlier, `docs/aixml-backends.md`) is a different field,
and `origin` (`(420, 177)` in the skeleton, unchanged by every LabVIEW save) decides nothing here.

The rule, `lvheap.fit_window_view`: the view starts at 0/0, the user's wish, while the code starts
within the first quarter of the window (margin 20 px); otherwise where the code starts, so no code
is cut off and none lies out of sight. The size is kept. Two places apply it:

- the composer, at compose time, from the skeleton;
- `lvai_layout_diagram`, after its save, with `scripts/lvbd_fit_view.py` (extract, one line of
  the heap, rebuild). The layout MOVES the code and LabVIEW's save keeps the old view. Measured
  on a generated `Clamp Reading.vi`: the composer's `(0, 0, 520, 817)` survived the layout's save
  while the layout put its comment at x -22, so the left edge was cut off. The step answers
  `windowView` (`fitted`, `view`), and a VI that carries compiled code is skipped, like the fan
  routing.

Accepted over stdio on the pylabview backend:

- A new VI came out at `(0, -42, 520, 775)`.
- The existing `Process Reading.vi`, laid out again, also came out at `(0, -42, ...)`.
- Both are `execState 1`.

A VI open in LabVIEW keeps the view it was loaded with until it is closed and opened again.

### 6p. A dense flat diagram: MP3 Synthesize.vi, measured, 2026-11-04

The user's review of `C:\Temp\MP3_ugly\MP3 Synthesize.vi` was that it looked exactly the way it
must not look. The VI has 70 primitives and 79 wires on one level, no subVI of its own and no
error chain, and is 2568 x 584 px. Laid out again on a copy, our engine gave the same picture,
2458 x 553 px with wires knotted across the whole width. So the picture IS our layout, not
something the user did by hand. Fixture: `mp3-synthesize-original.txt`, the dump of the VI as
handed over. Test: `LayoutDenseTests`.

**Where the crossings come from.** Planned, the diagram crosses 522 data wires. Without the
wires of five numeric constants, each fanned out to 4 to 12 terminals across the whole diagram,
it crosses 94. More than four in five crossings come from those five fans.

**What did not help:** ordering each column's nodes by their neighbours, with alternating
barycentre sweeps as in a Sugiyama layout. One to eight sweeps were planned and each plan was
measured, and not one crossing came off. A crossing estimate made on straight wires between the
column ranks went from 651 to 516. The real plan went from 478 to 517 instead, because
`AlignToNeighbours`, the hanging constants and the corridors decide the geometry afterwards. The
code was taken back.

A constant fed to several nodes already sits one column before its EARLIEST consumer
(`Layers`). That column is near the left edge whenever one of its consumers is.

**What a layout that only moves objects cannot do** is shorten a wire from column 1 to column
20. Two ways remain open, and neither is built:

- a copy of the constant for each consumer column. That is a change to the code, not to the
  layout, although it is equivalent for a scalar constant.
- a dense flat VI that is built as subVIs in the first place. That is the rule the generator
  already has (`diagramChain`, budget 10 stages).

**Fallback to LabVIEW's Clean Up Diagram** (the user's request, the same day). The user found
that NI's clean-up handles such a VI better than ours. The rule:

1. `DiagramLayout.TooDense` marks our plan as too dense when it crosses at least one data wire
   per top-level data wire, and at least 20 in all. Measured over the 25 layout fixtures:

   | Fixture | Crossings planned | Data wires |
   |---|---|---|
   | MP3 Synthesize | 522 | 127 |
   | ATM `Update Panel` | 48 | 25 |
   | LayoutCheck `Main`, the highest of the rest | 13 | 17 |

   Most of the other fixtures plan 0. The DQMH `Main.vi`s plan 0 to 2, so NI is never asked for
   them.
2. For such a VI, `lvai_layout_diagram` runs `scripts/lvai_cleanup_diagram.xml` first, on the
   held VI: `BD.CleanUp`, then `Save.Instrument`. It dumps the result and counts it the same way,
   with `DataCrossings` on the positions as they are.
3. NI's layout is KEPT only when it crosses FEWER data wires than our plan (`KeepNi`). A tie, a
   clean-up that did not run, or one that could not be read back keeps ours. Ours is then applied
   over NI's: every move, size and tunnel position in the plan is absolute, and `verify` reports
   anything that did not land.
4. The answer says which layout was saved: `layoutEngine` (`lvai_layout_diagram` or
   `LabVIEW Clean Up Diagram`), `plannedCrossings`, `dataWires`, `tooDense`, and `niCleanup`
   (`crossings`, `size`, `kept`). A `dryRun` reports `tooDense` and runs nothing. The automatic
   `cleanUpDiagram` step after generation goes through the same code and names the engine it
   used.

**Measured live on the 16 MP3 VIs.** Five plans were too dense, and NI crossed fewer wires in all
five, so NI's layout was kept:

| VI | Ours planned | NI |
|---|---|---|
| Synthesize | 522 | 298 |
| Requantize | 92 | 16 |
| Decode Granule | 119 | 71 |
| Stereo | 110 | 92 |
| Player | 48 | 41 |

A sixth, Granule Info, was too dense too, but NI lost on crossings (720 against 452) and ours was
applied over NI's layout; all 71 objects landed exactly. The user still preferred NI there, which
is what 6q answers.

**On a whole DQMH project** (ATM_DQMH_Cold_4, 80 VIs, 2026-11-05) one plan was too dense
(`Withdraw From File`, NI kept: 49 bends -> 34) and no result came out tangled. All VIs together
went from 2949 bends to 3768, and 18 of the 19 VIs with clearly more bends are Delacor's DQMH
template VIs of the module library (`Test Account Manager API` 87 -> 254, `Main` 261 -> 427).
Our own VIs stayed level or improved; the top-level VI went from 202 to 179 bends and from 4
backward wires to 1. The user decided to keep laying out the module library's VIs as well.

**Compacting NI's layout, measured live** (the user's request, 2026-11-04). The user found NI's
clean-up of MP3 Granule Info tidier than ours, "but with a lot of room given away in X and Y".
A compaction was tried that kept NI's arrangement and narrowed only the gaps no object spans, to
`ColumnGap` plus a lane per wire crossing the gap. It was applied by hand through
`lvbd_layout_apply` and measured with `scripts/lvbd_wire_metrics.py`, which reads bends, wire
length and backward segments from the saved file. **The user rejected the compacted result as
not nice to look at, and the code was removed: the fallback keeps NI's layout as NI leaves it.**

| Granule Info | Width px | Bends | Wire length px | Backward |
|---|---|---|---|---|
| NI's Clean Up, unchanged | 2894 | 203 | 63 016 | 0 |
| NI, wires re-routed by Clean Up Wire, nothing moved | 2894 | 248 | 73 375 | 0 |
| NI compacted, 4 px lane per crossing wire | 2589 | 234 | 66 950 | 0 |
| NI compacted, 2 px lane | 2346 | 254 | 58 003 | 1 |
| NI compacted, wires NOT re-routed | 2346 | 254 | 47 564 | 12 |
| Ours (the fallback answer of that day) | 2470 | 300 | 66 078 | 3 |

What it shows:

- **Re-routing costs the bends, not the compaction.** `CleanUpWire` over NI's own, unmoved layout
  adds 45 bends and 16 % wire. `BD.CleanUp` routes better than `CleanUpWire` wire by wire.
- **Not re-routing is worse.** Twelve wires then run backwards.
- **Bends match the user's verdict.** NI's layout has the fewest, ours the most, and the user
  preferred NI's. Crossings counted on straight runs had said the opposite (720 against 452).
- **The y squeeze does nothing here** (605 -> 603 px). No stripe is empty across the whole width,
  so height needs a per-object compaction, not bands.

### 6q. A tangled result goes to NI as well, measured on the saved file, 2026-11-04

**Crossings counted on the plan were the wrong indicator.** For Parse Frames they said ours was
fine (6 crossings planned, so NI was never asked). For Granule Info they said ours was better
than NI (452 against 720). The user preferred NI's Clean Up for both. Bends alone do not work
either: NI has fewer bends than ours on all 16 MP3 VIs, and mostly needs more area, up to 1.8
times.

**The user's verdicts.** All 16 VIs were laid out both ways and measured from the saved files
with `scripts/lvbd_wire_metrics.py`:

| VI | Wires | Ours: bends (per wire) | Ours: backward | NI: bends | Verdict |
|---|---|---|---|---|---|
| Parse Frames | 139 | 484 (3.5) | 8 | 254 | NI |
| Granule Info | 92 | 300 (3.3) | 3 | 203 | NI |
| Huffman Decode | 95 | 263 (2.8) | 2 | 167 | ours |
| Read Scalefactors | 51 | 116 (2.3) | 0 | 67 | both good |
| Huffman Symbol | 39 | 86 (2.2) | 1 | 43 | both good |
| the other six | | 2.5 or less | 1 or less | | ours |

**The rule** (`DiagramLayoutTools.Tangled`, `KeepNiMeasured`):

1. After our layout is saved, the file is measured (`wireMetrics` in the answer).
2. The result counts as tangled at 3.0 bends per wire or more, or 3 backward wires or more.
3. A tangled result is also given to LabVIEW's Clean Up Diagram, and that file is measured
   too.
4. NI's layout is kept when it has fewer bends and no more backward wires. Otherwise ours is put
   back from a copy.
5. The answer carries `tangledFallback` (`ours`, `ni`, `kept`) and `layoutEngine`.

The crossing rule of 6p stays in front of it unchanged: a plan too dense is still tried with NI
before ours is applied. Granule Info passes both: NI loses on crossings, ours is applied, comes out
tangled, and NI wins on bends. The rule needs nothing from NI when ours is not tangled, so the 14
VIs of the MP3 set below the line cost one file read each, about 0.3 s.
`LayoutDenseTests.A_tangled_result_of_ours_goes_to_NI_as_the_user_judged` holds the eleven verdicts.

**In parallel workers NI's clean-up can fail, measured 2026-11-05.** `lvai_layout_diagrams` with
4 workers over the 16 MP3 VIs kept our tangled layout of `MP3 Granule Info` (3.26 bends a wire,
3 backward), where a single `lvai_layout_diagram` gave it to NI. The new `niStep` in
`tangledFallback` showed why: BD.CleanUp answered **Error 2** (`Invoke Node ... Block Diagram:Clean
Up`) while another worker was laying out `MP3 Decode Channel`, which calls Granule Info. Alone, and
with Decode Channel open in the IDE, the same VI cleaned up. NI's clean-up now runs one at a time
across all workers (`DiagramCleanup.RunNiDiagramAsync`), and Error 2 is tried again up to three
times (`attempts` in the answer). The dense path of 6p goes through the same call. Each row of
`lvai_layout_diagrams` now carries `tangledFallback`, which was not visible there before.

### 6r. A batch outlives the client: `lvai_layout_diagrams` answers `stillRunning`, 2026-11-12

**Measured on DQMH_Retest (47 VIs, Main.vi included):** one folder-wide call ran past the
client's 60 s ceiling. The server went on and saved 40 VIs, but the answer, with the row of every
VI in it (`layoutEngine`, `landedOff`, `tangledFallback`, `backupPath`), was lost; the rest was
found by comparing file times and backups, and a second call laid out the remaining 7.

**Now:** the call runs through `ResumableCall`, as `lvai_dqmh_new_module` does. It answers within
`answerWithinSeconds` (default 45); past that it answers `stillRunning` with `progress`
(`vis`, `done`, `failedSoFar`, `inWork`), and the SAME call again - same VIs, `parallel`, `verify`,
`routeFans`, backend - waits for that run and returns its whole answer (`answeredFromEarlierCall`).
A different layout batch while one runs is refused (`anotherCallStillRunning`). The run is detached
from the client's cancellation: a VI cut off between apply and save would be left half laid out.
Paths are still checked before anything starts, so a typo answers at once.

### 6s. Scripted wires are always followed by a layout, 2026-11-12

**The user's rule:** whenever we connect wires by VI Server scripting, the VI is laid out
afterwards - a scripted `Connect Wire` draws the wire wherever LabVIEW routes it, and the nodes
land where the helper dropped them. Each such tool ends with `DiagramCleanup.RunAsync` (our
engine, the VI put back from its backup when the layout does not finish) and reports
`cleanUpDiagram`:

| tool | laid out | since |
|---|---|---|
| `lvai_dqmh_place_handler` | the WHOLE Main.vi, after the handler and module data are wired (`cleanUpDiagram` parameter, default true) | 2026-11-12 |
| `lvai_af_add_hook`, `lvai_af_remove_hook` | the override, only when it was saved cleanly | 2026-11-12 |
| `lvai_graft_diagram` | the grafted VI's diagram, before the verdict; the panel is not touched | 2026-11-12 |
| `lvai_bind_control_references` | the rewired VI, before the verdict | 2026-11-12 |
| `lvai_swap_subvis`, `lvai_wire_dynamic_events`, `lvai_add_class_method` | as before | earlier |

**A DQMH Main.vi:** the automatic clean-up still skips it everywhere else (the rule of
2026-10-13: Delacor's layout, which the DQMH tools rely on). `place_handler` passes
`includeDqmhMain`, the user's decision of 2026-11-12, after the DQMH_Retest showed a fully laid
out Main.vi stay executable with the Counter round trip unchanged (5 x 3 = 15, 7 x 4 = 28).

**Measured live, 2026-11-12, C:\temp\Branch_Retest (57 VIs: a DQMH Singleton module with four
events, its handlers, a Flat Sequence VI, a graft, an AF actor with an override):**
- `lvai_dqmh_place_handler` laid out Main.vi after each of four placements (`cleanUpDiagram.ok`,
  0 move/size/tunnel errors; Main.vi 1713 x 801 -> 2001 x 963). `lvai_dqmh_new_event` on the
  laid-out Main.vi then created `Reset` with Main.vi and the tester at execState 1, and
  `lvai_dqmh_validate_module` answered PASS. The round trip ran 5 x 3 = 15 and 7 x 4 = 28, 0 after
  Reset, before and after two batch layouts of the whole folder.
- `lvai_graft_diagram`: `cleanUpDiagram.ok`, `panelIdentical` true, `wiringMatchesScaffold` true.
- `lvai_af_add_hook` / `lvai_af_remove_hook`: `cleanUpDiagram.ok` on both; the override read
  execState 1 cold.
- `lvai_layout_diagrams` over the folder: 57 of 57 in 23 s, under the ceiling. With
  `answerWithinSeconds: 5` it answered `stillRunning`, `progress` 15 of 57 done and four in work;
  a different batch meanwhile was refused `anotherCallStillRunning`; the repeat with
  `answerWithinSeconds: 45` collected all 57 rows (`answeredFromEarlierCall`).
- Found on the way: the `anotherCallStillRunning` text names the running call by its whole KEY
  (57 upper-cased paths, twice); a SECOND layout of the same DQMH VIs moved some again (Close
  Module 1030 x 204 -> 802 x 257, Init Module 1232 x 289 -> 872 x 229, Show Diagram 1096 x 156 ->
  842 x 188) - the engine is not idempotent on Delacor's VIs; and Main.vi's `tangledFallback.niStep`
  says the automatic clean-up never touches it although it was just laid out (only NI's fallback
  was skipped).
  Fixed the same day: the refusal names the running batch by a label (`runningCall`: the lines
  given and the VI count, cut at 200 characters), and the skipped NI fallback says our layout
  ran and is kept. The idempotence is left for the engine.

**Three more fixes from the same retest, 2026-11-12:**
- **Compiled code.** The saved Main.vi and the AF override carried `VICD` (Delacor's and NI's
  providers write it; our saves kept it). `lvai_dqmh_place_handler`, `lvai_af_add_hook` and
  `lvai_af_remove_hook` now end with `sourceOnly` (`DiagramCleanup.SourceOnlyInProjectAsync`):
  the project is closed (a save), the VI stripped by `pylv-strip-compiled.py` and marked
  `SourceOnly="1"`, and the project opened and made active again; a VI that is source only
  already is `skipped`. A strip or reopen that fails makes `ok` false. MEASURED live the same day:
  Main.vi 110 612 -> 81 824 bytes, 7 VICD blocks -> 0, `SourceOnly="1"`, project active again, the
  whole place_handler 18 s. But Delacor's next `lvai_dqmh_new_event` saved Main.vi with VICD and
  `SourceOnly="0"` again, so EVERY placement pays the close and reopen (about 1 s), not once per
  module as first assumed.
  The AF hook tools measured the same: NI's member save writes VICD and `SourceOnly="0"` again
  (2 VICD blocks before `lvai_af_add_hook`, 0 after, and back for `lvai_af_remove_hook` to strip
  again). The layout step's note no longer says the VI "still" carries compiled code once
  `sourceOnly` has removed it (`DiagramCleanup.NoteStripped`).
- **The parallel guard** counted an agent's own status calls run side by side as two agents and
  refused its project close for 60 s. Calls that change nothing in LabVIEW - status reads and the
  knowledge tools (`ParallelCalls.NotCounted`) - are no longer counted.
- **`codeNeededTextsBefore: 0`** was suspected of missing Delacor 7.x's texts. Measured: an event's
  frame carries none; the module's three `#DQMH_CodeNeeded` texts sit in the template's Initialize,
  front-panel and exit frames. The count was right; nothing changed but the comment.

## 7. Where the layout stands, and what pylabview can take over, 2026-12-01

**The user's complaints, 2026-12-01:** wires branch where they need not; the error wire does not
run straight through the diagram (it should, and below the code unless vertically stacked loops
make that impossible); and a diagram is sometimes packed so tightly that it looks overloaded. The
user wants the layout optimised for the pylabview backend; the rule that sends some VIs to NI's
Clean Up (sections 6p, 6q) is to be revisited AFTER our own engine is better.

### 7a. Who decides what today

| what | decided by |
|---|---|
| where an object goes, a structure's size, a tunnel's height | our plan (`DiagramLayout.cs`), written by VI Server moves (`lvbd_layout_apply`) |
| the shape of EVERY wire | LabVIEW's `CleanUpWire`, three passes over every wire (section 3) |
| afterwards, rewritten in the heap by pylabview | only constant fans of TWO-ended wires and two-ended detours (`lvbd_fan_route.py`, sections 6g, 6m) |
| a fan-out wire (three ends or more) - its junctions and branches | LabVIEW alone; nothing of ours touches it |

So every branch the user sees is `CleanUpWire`'s, and so is every bend in an error wire whose
terminals the plan put 1-3 px apart.

### 7b. Measured

Renders of `C:\Temp\OvenMonitor\Oven Main.vi`, `DosingLine\Dosing Main.vi`,
`MixerControl\Mixer Main.vi` (all generated and laid out on pylabview) and
`LVMCP_Wochentest_2026-11-30\Signal\Process Samples.vi`:

- **Branches.** In Oven and Mixer Main the `Limits` cluster wire branches into the subVIs and
  each branch runs on DOWN past the error rail to the frame's bottom - a dead stub of 42-49 px.
  In Dosing Main the same wire loops round the subVIs.
- **Error wire.** On the top level of the three Main VIs it is straight. In Process Samples it
  enters the For Loop on the rail and then climbs to the second subVI and back down: inside that
  loop the second error node is not on the rail. Cause not yet traced in the plan.
- **Density.** Dosing Main: the `Start` label sits on a wire, `Disabled and greyed 2` and
  `Enabled 0` crowd the Select; Oven Main: `Heat` touches its wire. The gaps are the tightest
  the tests allow (section 3, set so on 2026-10-18 at the user's request for SMALLER diagrams),
  and they are global constants, not a function of how many wires and labels a gap carries.

`scripts/lvbd_fanout_audit.py` (new) measures fan-out wires from the saved file: a branch more
than 6 px past the box its ends span, or a drawn length over 1.4 times a Manhattan spanning tree
of its ends, counts as suspicious.

| corpus | fan-outs | suspicious | stub >= 10 px |
|---|---|---|---|
| our generated builds (DosingLine, MixerControl, OvenMonitor, TankFill, Wochentest 2026-11-30: 54 VIs) | 59 | 27 (46 %) | 11 (19 %) |
| `ATM_DQMH_Cold_10` (DQMH, laid out by us) | 165 | 39 (24 %) | 17 (10 %) |
| 60 NI shipping examples, drawn by hand | 132 | 10 (8 %) | 4 (3 %) |

### 7c. What pylabview makes possible

1. **Our own wire router for every wire, written into `compressedWireTable`** instead of
   `CleanUpWire`. Both table formats are decoded (two-ended, and the fan-out tree with branch
   codes and passed-through marks - `wire_tree.py`, measured 2026-11-21 on 6 500 fan-outs), the
   composer already writes routed combs, and `lvbd_fan_route.py` already rewrites two-ended
   tables after the layout's save. Extended to trees it gives:
   - a fan-out as a trunk with taps, the junction where the branches part, no stubs;
   - the error wire as ONE straight segment wherever the plan levels its terminals, with no
     repair of a 1-3 px offset by a bend;
   - the same result on every run - the engine is not idempotent on Delacor's VIs today
     (section 6s), and `CleanUpWire` is part of that;
   - time: the three `CleanUpWire` passes are part of the apply step (15 s over 76 VIs,
     section 6i).
   The risk is a hotpoint a pixel off, which LabVIEW repairs on load (the composer: 96 repairs
   down to 12 with exact hotpoints). On a SAVED VI that risk is lower than at compose time: every
   table LabVIEW saved gives the exact offsets between its ends, so the hotpoints of that very VI
   can be calibrated from its own file before rewriting.
2. **Placement that knows the routes.** With our own router the plan can reserve a channel per
   wire between columns and rows, so the space a gap gets follows the wires and labels in it -
   the answer to "too dense" without growing every diagram again.
3. **Things VI Server could not do, through the heap:** a shift register's label following its
   register, terminals shown as icons or not, an Event Data Node's height (section 2: VI Server
   moves are refused) - each still to be measured.
4. **Reading without LabVIEW.** The dump could come from the heap (pylabview extract) instead of
   `lvbd_layout_dump`. Section 6k rejected planning at COMPOSE time because LabVIEW resizes
   things on load; a VI LabVIEW has saved once does not have that problem. Not measured.

**Order proposed:** 1 first (router for fan-outs and the error wire, after the layout's save,
calibrated from the file, `lvbd_fanout_audit.py` and `lvbd_wire_metrics.py` as the gate against
the NI-example baseline), then the error rail inside loops, then 2. The NI Clean Up fallback is
judged again once 1 has changed the bend counts it is decided on (section 6q).

### 7d. Fan-out wires get a tree of our own, 2026-12-01

**Built** (the user's go-ahead for 7c point 1): `scripts/lvbd_tree_route.py`, run as the third
pass of `lvbd_fan_route.py` - so inside `lvai_layout_diagram`'s fan routing step, after the
layout's save, on every VI without compiled code. The answer's `fanRouting.trees` counts the
wires it rewrote; `LVBD_NO_TREES=1` switches the pass off.

**Where the ends are comes from the file, not from a model.** The table LabVIEW saved, walked,
gives every end's offset from the source to the pixel - LabVIEW wrote it for the positions the
objects have now. The tree is planned in those offsets; the hotpoint model only places it in the
diagram (to keep it off objects) and matches ends to terminals. Every table written is walked
back and must reach the same ends exactly, or it is dropped.

**What it draws:** each sink entered from the west, the source left eastwards; the cheapest
(length + 12 px per bend) of
- a COMB - east to a spine, the spine through every sink row, east into each sink;
- a BUS - a trunk at one height, a tap 8-24 px west of each sink, the trunk ending in the farthest
  (one cluster into subVIs along the rail);

that keeps 3 px off every object but its own ends'. LabVIEW's tree stays unless ours is at least
10 px cheaper. Crossing another wire is allowed (the rule of 2026-10-19). A second run changes
nothing.

**Measured on copies of the 54 VIs of section 7b**, extract - route - rebuild:

| | before | after |
|---|---|---|
| suspicious fan-outs (`lvbd_fanout_audit.py`) | 27 of 59 | 6 of 59 |
| stubs of 10 px or more | 11 | 4 |
| wire length, all 744 wires (`lvbd_wire_metrics.py`) | 58 571 px | 50 995 px |
| bends | 973 | 947 |
| backward segments | 4 | 0 |

Of the six left, four reach 11-22 px past their ends' band (a bus trunk run outside it to clear
a node, as far as the renders show - not checked one by one) and two are four-ended trees where
ours was not 10 px cheaper than LabVIEW's. 21 VIs with rewritten trees,
Dosing/Mixer/Oven/Tank Main among them, loaded executable (`lvai_exec_state`), and the renders
show the `Limits` wire as a bus into the subVIs with no branch past the rail.

**Does LabVIEW repair our trees? No - measured the third time, on fresh paths** (2026-12-01; two
readings of the same day said otherwise and are withdrawn below). On copies of
`C:\Temp\ATM_20261118_kalt2` (72 VIs), the tree pass alone (`LVBD_ONLY_TREES=1`):

| measurement | result |
|---|---|
| the 23 VIs with rewritten trees loaded (`lvai_exec_state`), a copy no LabVIEW had loaded before | 0 `Wiring insanity` in NI's log |
| the 43 changed VIs loaded and SAVED by LabVIEW (`lvai_set_vi_descriptions`), saved tables compared with ours | 64 of 64 kept byte for byte, 20 of them with their ends in another walk order than LabVIEW's own |
| the same save: a table we did NOT touch that LabVIEW changed | 1 (`Scratch\main\ATM Test.vi`, a two-ended wire) |
| the untouched original, loaded the same way | 0 |

So a rewritten tree only has to reach the same ENDS; their order is free. LabVIEW's own fan-outs
do not follow `termList` order either (10 of 17 two-sink trees in ATM and 150 examples walk the
sinks against it), and a signal stores nothing else that could tie an end to a joint - the
terminals are matched by geometry.

**Withdrawn:** "LabVIEW repaired none of our trees", read off a log whose `Loading:` lines name only
some VIs; and "a tree must keep LabVIEW's walk order", from counts of 11 repairs (order free) and 1
(order kept). Those copies were laid out three times in a row under the SAME folder
(`atm\after`), so LabVIEW's log mixed loads of earlier versions; the order rule they suggested,
shipped for an hour, removed 20 of 66 trees and the Oven Main fix. **Measure a LabVIEW load on a
path LabVIEW has not seen in this session, and prefer LabVIEW's SAVE over its log**: a repaired
table comes back changed in the file, and the file names the VI and the signal.

What else that day established:

- **The older passes must run once.** Run a SECOND time over files they had already rewritten, the
  constant-fan and detour passes caused 21 log repairs. In `lvai_layout_diagram` they run once,
  after LabVIEW's save; `LVBD_ONLY_TREES=1` measures the tree pass alone on such files.
- **Constants are obstacles too** (`diag_objects`): in a file LabVIEW saved, a constant is no
  object of `zPlaneList` but a term of the diagram's `sRN` node; both passes missed every
  constant until then.
- Main.vi's Error frame: explained in 7e.
- On ATM, the tree pass alone (66 trees rewritten): suspicious fan-outs 26 -> 14 of 151, stubs of
  10 px or more 13 -> 8, bends 2 500 -> 2 477, wire length 260 520 -> 255 991 px, backward
  segments 12 -> 12. All changed VIs stayed executable.

Tests: `TreeRouteTests` runs `Python/test_tree_route.py` - the encoder against `wire_tree.encode`,
refusals (a sink on the trunk, a cycle), and on the real Oven and Mixer Main (fixtures
`Fixtures/layout/tree-route`, as laid out on 2026-11-27): every rewritten tree reaches the same
ends, the 42-49 px stub is gone, a second run changes nothing.

**Not done yet:** the error wire inside loops (7b); placement that reserves
wire channels (7c point 2).

### 7e. Why ANY pylabview edit changes how LabVIEW draws some wires, 2026-12-01

**Symptom.** On a copy of `ATM_20261118_kalt2`'s `Main.vi` routed by the tree pass, the Error
frame's `MODULE NAME` wire was drawn straight through the frame's message constant, though no
table of that frame had changed.

**Measured, one variable at a time** (each variant in a full project copy on a fresh path,
rendered with `lvai_render_diagrams`, compared pixel by pixel with the untouched original):

| variant of Main.vi | frames drawn differently |
|---|---|
| one of our seven trees applied (signal 2753, in another frame) | 11 |
| NO wire touched: one space appended to a free label | the same 11, pixel for pixel |
| the tree, plus BDPW recomputed (`readRSRC -p ""`) | the same 11 |
| the label variant after LabVIEW loaded and SAVED it (its saved tables = the original's) | the same 11 |
| a plain pylabview round trip, nothing changed | 0 (the file is byte-identical) |

The heaps of original and tree variant differ only in that one table and the heap length (and
pylabview keeps the ORIGINAL BDPW hash - recomputing it changes nothing here). **The original was
the odd one out, not the variants** (the user's hint: "maybe the VI has to be recompiled"):

| render | frames drawn differently from the no-op variant |
|---|---|
| the original, byte for byte, copied to a FRESH folder | 0 |
| the same file at its own path `C:\Temp\ATM_20261118_kalt2\...` | 11 |

`Main.vi` is source only (no VICD in the file), so LabVIEW keeps its compiled state in its object
cache, per VI path. At the original path LabVIEW drew 11 wires from that stale state - routes the
file's tables no longer hold, left from before an earlier pylabview pass rewrote them; at any new
path, or once the heap changes, it compiles afresh and draws the tables. On its save LabVIEW
also flips terminal `objFlags` bits (0x4000 -> 0x8000) and sets `state` 1 -> 33 or 17 on 60 of
294 signals; what those mean is not measured.

**Consequence for every before/after in this section:** a render of a file at the path LabVIEW
has compiled before can show the cache, not the file. The "before" pictures of 7d's ATM
comparison were taken at `C:\Temp` and may show such stale routes; the numbers of 7b/7d
(`lvbd_fanout_audit.py`, `lvbd_wire_metrics.py`) read the tables and are not affected. **Render
"before" from a byte-identical copy in a fresh folder.**

**And the stored table through the constant was ours:** the DETOUR pass (6m) had written that
plain step at an earlier layout, when it did not see constants (fixed in 7d, `diag_objects`).
It rewrote only wires drawn the LONG way, so a short route through an object stayed. Now a
two-ended route whose stored geometry runs THROUGH an object of its diagram (`crosses`, the
object shrunk by 1 px so a wire along an edge is no hit) is rerouted too, and a straight wire
through an object may take the two-vertical shape. On the original `Main.vi` that rewrote 4
wires: the Error frame's `MODULE NAME` wire now passes the constant and enters `%s` from the left
(no crossing, no backward run); two other spots look as good as before; at the fourth a purple
wire now runs ON the frame's error wire - a route along another wire is not yet checked.

Rule for measuring: render the untouched original from a FRESH folder too (or compare against a
no-op pylabview edit) - at its own path LabVIEW can draw it from a stale compiled state. Test: `ThroughAnObject` in `Python/test_tree_route.py`.

### 7f. No wire laid on another, and what counts as "through", 2026-12-01

**The user's request after 7e:** check wire-on-wire. In `Main.vi` a rerouted refnum ran ON the
frame's error wire, and two error wires ran side by side down one column.

**Built** (`lvbd_fan_route.py`):

- `wire_lines` reads where every wire of a diagram is drawn from its table (a two-ended one from
  its first end's hotpoint, a fan-out placed by `lvbd_tree_route.match`).
- `along`: a segment parallel to a segment of ANOTHER wire, its centre line within `ALONG` = 5 px
  (an error cluster wire is about 5 px wide; at 2 px the refnum still came out touching the error
  wire), sharing more than 4 px. Crossings stay allowed.
- **A new route may not run along another wire** - in the detour pass (`blocked`) and in the tree
  pass (`lvbd_tree_route.free`, `extra`). A route the pass writes enters `lines` at once, so the
  next wire keeps off it.
- **An existing route is rerouted** when it runs the long way (as before), through a SOLID object
  (constants, primitives, subVIs, property and invoke nodes, bundlers - `SOLID`), or ON another
  wire (centre lines within 1 px over 20 px or more). Rerouted only for that reason, the new
  route may be at most `EXTRA_MAX` = 30 px longer than the plain step.

**Measured on ATM_20261118_kalt2, all passes once, copies on fresh paths:**

| variant | suspicious fan-outs | bends | wire length | backward |
|---|---|---|---|---|
| original | 26 | 2 500 | 260 520 | 12 |
| first wire-on-wire version: every object, 2 px, no length cap | 18 | 2 566 | 265 556 | 11 |
| same, existing routes only "on a wire" within 2 px | 18 | 2 543 | 263 842 | 11 |
| + cap of 30 px | 18 | 2 542 | 263 017 | 11 |
| **narrowed triggers (SOLID, 1 px over 20 px), shipped** | **18** | **2 521** | **259 383** | **11** |

The first versions rerouted 58 wires, 54 for the new reasons. Where they went through, by the
blocking object: 22 Event Data Nodes (LabVIEW takes border wires over them), 10 flat sequences,
4 labels - reroutes that only added bends; and "on a wire" within 2 px hit 65 times, mostly the
hotpoint estimate's own 1-3 px. Seen on the renders: around the message constants of
`Handle Menu Button.vi` the wires became boxy loops, and in the ATM's consumer loop a wire was
taken along the loop's bottom border. Narrowed: 24 reroutes (12 through a solid object, 8 on a
wire, 4 the long way) and 50 trees; 0 load-time repairs.

What the renders show now (fresh original vs routed): the Error frame's wire beside the constant
instead of through it; `Main.vi`'s doubled error wire one line with a junction (a tree); `Fast
Cash 50`'s wire over its constant instead of behind it. **Left for the placement, not the
router:** in `Handle Menu Button.vi`'s Deposit frame a wire still runs behind the second message
constant, and in `Main.vi` a refnum behind a cluster constant - each way round would be more than
30 px longer; the constants stand on the run of a wire from the frame's left border, which
`ClearCorridors` (section 6l) is meant to prevent.

Tests: `OnAnotherWire` and `ThroughAnObject` in `Python/test_tree_route.py`.

### 7g. Constants keep the rows of left-border wires clear, 2026-12-01

**Symptom (7f's leftover).** In `Handle Menu Button.vi`'s Deposit and Withdraw frames the Session
and Controls wires from the frame's left border ran BEHIND the two message constants hung in front
of the subVI; no route round them was within the router's 30 px.

**Cause.** `MakeBlock` lifts a node's hanging constants off the rows of its inputs a WIRE feeds,
but counted a wire from the frame's LEFT border only in `UseTheRoom`'s spread variant: everywhere,
it had made DQMH's Main 80 px higher (section 6l). The ports of a case structure are shared by all
its frames and cannot sit at every frame's terminal height, so the constants stood across the
wire's way from its port to its terminal.

**Changed, the user's choice of height over compactness** (asked the same day: "accept the
height"): the inputs fed from the left border always count. `LayoutDqmhFrameworkTests`' guard for
Delacor's Main.vi goes from 1060 to 1130 px (it plans 1124; 1044 before).

**And a frame note stays at the top.** With the code of `dqmh-main-ni-cleanup.txt`'s Start
Measurement frame raised by its lifted constants, `FitNotes` weighed the note beside the code at
the top (32 px wider, width counted double) against under it (28 px taller) and took the second.
Height that takes a note off the frame's top now counts double too, and a widened frame offers
only spots at the code's top (`Fit` `maxTop`). The 2026-10-19 Stop Module case (8 px taller
against 174 px wider) still goes under the code.

**Tests.** `LayoutLeftBorderTests` on the real dump `atm-handle-menu-button-ours.txt`: in the
Deposit, Withdraw and Fast Cash 50 frames every left-border wire has a plain step - out of its
planned port, one vertical, into its terminal - that no constant stands in. With the old rule all
three fail (negative control run), with the new one they pass; ports now plan at 180/195, the
constants at 149-166 and 172-189. All 160 layout tests pass.

**Found on the way, from 7d's commit (its C# was never compiled then):**
- `TreeRouteTests` answered "Ran 0 tests": the server's resident Python worker runs a script
  through `exec`, so `unittest.main()` finds the worker's module; `test_tree_route.py` now loads
  its classes by name, as `test_window.py` does.
- `FanRouteTests`' probe now rewrites 4 wires, not 3: the composer stacks the verticals of two
  output wires on one line over 32 px, and the detour pass takes the one laid on the other off it.

**Measured live** (a fresh copy of `ATM_20261118_kalt2`, `lvai_layout_diagrams` from the built
tree, renders compared with the original rendered from a fresh folder too): `Handle Menu
Button.vi` 799 x 183 -> 799 x 190 px, its message constants now stand over the subVI and the
Session and Controls wires run free below them in all three frames; `Main.vi` 2001 x 1043 -> 2001
x 990, the Error frame's wire into `%s` crossing nothing; the ATM main VI unchanged in size. All
objects where planned, all three VIs executable; the whole test gate 4809 of 4809.

### 7h. A node that passes its error out by the border is on the rail, 2026-12-01

**Symptom (7b).** In `Process Samples.vi`'s For Loop the error wire entered on the shift
register, ran through Scale Sample and then climbed 22 px to Classify Value and dropped back to the
right register.

**Cause.** `IsErrorBranchSink` - meant for a node that only READS the error, such as DQMH's
`error out` local (section 6i) - asked whether the node had wires out to other NODES, not whether
it had wires out by the right border, as its own comment says ("no wire out, no border").
Classify Value sends its error to the right shift register and its Mode to an output tunnel,
both border wires, so it looked like a sink and was stacked over the rail. Now a node in
`FeedsRight` is no sink.

**Measured in the planner** on the real dump `process-samples-ours.txt` (test
`LayoutLoopRailTests`): Scale Sample's and Classify Value's `error in` planned at 150 and 128 px
before, at 150 and 150 now. All 161 layout tests pass, the `error out` local rule
(`An_error_local_the_chain_only_branches_into_sits_above_the_rail`) among them.

### 7i. No object closer to another than stacked constants keep, 2026-12-01

**Symptom (the user's review: "packed too tightly, looks overloaded").** In DosingLine's
`Dosing Main.vi` the Timeout frame put three subVIs, a Select, a property node, four indicators
and four labelled constants into about 300 px. The label of the `Start` reference constant hung
2 px under the Select of the column before it, and a wire ran over the label.

**Measure.** "Tight pairs" (`LayoutDensityTests.TightPairs`): two objects of one diagram, each with
its label (the dump's total box, moved with the planned box), that sit side by side in height
with a horizontal gap below N px, or one over the other in width with a vertical gap below N.
Most pairs sit at exactly `StackGap` (6 px). That is stacked constants, by design. The outliers
sat at 2 to 5 px.

**Cause.** The compaction's `Clear()` kept a constant only 2 px off whatever sat beside it in
height in ANOTHER column, while stacked constants keep `StackGap` off each other. Now the margin
is `StackGap` (nodes keep `RowGap / 2`, as before).

**Measured.**
- Test `No_two_objects_sit_closer_than_stacked_constants` runs over every layout fixture and
  finds no pair below `StackGap`.
- Negative control: with the old 2 px it fails with 7 pairs in 5 fixtures (Dosing Main 2 px,
  LayoutCheck Main 3, MP3 Synthesize 4, Read CSV 4 and 5, Test Pump Event Log 2 and 3).
- Size: Dosing Main 1010 to 1033 px wide, LayoutCheck Main 1325 x 465 to 1370 x 439.
- Live renders of Dosing Main and Oven Main, laid out on fresh copies: the labels `Start`,
  `Trim Offset`, `Heat Count` and `Heat` are free of wires. Oven Main is 37 px wider.
- All 162 layout tests pass.

The global gaps (`StackGap` 6, `ColumnGap` 24, `RowGap` 18) are unchanged. More air everywhere
is a separate decision.

### 7j. An input stands level with the tunnel it feeds, 2026-12-01

**Symptom (the user's review of the rendered ATM project).** In `Handle ATM Command.vi` the five
inputs stood 34 px apart in pane order, the case structure's tunnels 15 px apart; every wire but
the error one bent on its way in. `Handle Enter.vi` and the For Loop of `Process Samples.vi` the
same.

**Cause.** `AlignToNeighbours` already asks for each control terminal at the height of the tunnel
it feeds. But two terminals stacked `RowGap` apart (34 px from top to top) cannot follow tunnels
`StackGap` apart: the stack was pushed up off the error terminal and every wanted height was missed.

**Change.**
- Two control terminals stack `TerminalGap` (8 px) apart, 24 px from top to top. Their labels sit
  beside them, so nothing else needs the room.
- A port fed by a control terminal outside (`OuterEnd` now finds control terminals, which list no
  terminal of their own) takes the terminals' pitch as its room. The error port under it is
  stacked by its room too, not by its bare height: otherwise the port above it stood 5 px nearer
  than its terminal stood to `error in`.
- In the right column, a wire counts as LEVEL only where no node stands across it. With the
  tighter pitch, Evaluate TDMS File's `Channel Names` came level with its source. It went under
  the other indicators, its wire through the two subVIs between.

**Measured in the planner** (`LayoutInputAlignmentTests`, real dumps of the ATM VIs as our layout
left them):
- Over every layout fixture, 45 of 71 input wires bent before and 24 after.
- Handle ATM Command, Handle Enter and Process Samples: none.
- Negative control: without the port rule all four tests fail.
- What is left feeds subVIs, whose terminals stand 6 px apart (Deposit To File, Prompt For
  Amount). Prompt For Amount's `error in` climbs to `Build ATM Message`, which is off the rail
  (section 7k, to come).

**Live** on fresh copies, laid out and rendered: all five inputs of Handle ATM Command run straight.
Diagrams grow by about 30 px in height, because the inputs stand where their tunnels are instead
of packed against the top. One wire got worse in a way the planner does not decide.
`Controls` of Handle Enter feeds `Clear Focus` behind the case structure. LabVIEW's router took it
over the top before and takes it under the case now, across the error wire twice, because the
terminal now stands low. That is the same with or without our fan routing.

`LayoutDensityTests` moves an object the plan does not move with the structure it sits in. It
leaves out LabVIEW's border nodes (Event Data Node, filter node). Without that, the Event Data
Node of LayoutCheck Main stood still while its event structure moved 18 px down, and the test
reported an overlap that LabVIEW never draws.

### 7k. A lane for a climbing wire, and no port behind an Event Data Node, 2026-12-01

Two more remarks from the user's review of the rendered ATM project.

**F. A wire ran backwards in `Read Accounts File.vi`.** `Read from Text File` stood at the bottom
and `Spreadsheet String To Array` 120 px higher, 24 px to its right. The compaction let the three
constants of `Spreadsheet String To Array` (the array type, the format, the delimiter) hang left
into that gap: exactly where the text wire had to climb. LabVIEW found no way up there and took
the wire back left round the constants.
Now `ClimbLane`: for every wire into a node from an earlier column that climbs or drops more than
`Lane`, the constants hanging left of the node stay right of the source plus `Lane`, where they
overlap the wire's vertical span. Test `LayoutClimbLaneTests` on the real dump. Before: the
constants started at 202, 231 and 240 against a lane ending at 248. Negative control: without the
rule the test fails with exactly those numbers. Live: the wire climbs straight beside its source.

**B. Wires ran behind an Event Data Node.** In the ATM's Right Buttons frame the error wire and
the queue wire came in level with the data node's rows (`Source`, `Type`, `Time`) and passed
behind it.
- Measured over every fixture: LabVIEW leaves a data node where it was. After a resize it only
  rises with a bottom that shrinks past it. In the ATM's event structure all five sat exactly on
  their frames' bottom after our layout, 40 px higher than before. In DosingLine they sit near the
  top.
- So the rail cannot go above the node; the planner cannot move it down.
- Now `DataNodeTop` predicts where the highest one will stand: where it was, or lifted by the
  planned bottom. When that is in the lower half of the border, the left ports stay above it: the
  error port as well, whose wire then drops to the rail right of the node. That is the route the
  user drew.
- Test `LayoutEventDataNodeTests` on the real dump of the ATM's main VI. Negative control: without
  the rule, two left ports reach 16 and 39 px into the data node.
- Live: both tunnels stand above the node in every frame.

**Not yet fixed: the ATM's main VI now falls back to NI's Clean Up.** The tangled check
(`TangledBackward` = 3) counts the wire segments that run west in the saved file.
- Our layout of the main VI had 2 such wires at 51c4ab0b and has 3 since section 7j: one more in
  the cluster top left, from `Build Array` to `Initialize ATM Session` and into the loop.
- NI's Clean Up has 147 bends against our 223 to 230, and 0 west segments. So NI's result is kept.
- That cluster is the user's remark A (the error chain on the top level), next.

### 7l. A structure's error tunnel is told by its outside wire, 2026-12-01

**Symptom (the user's remark A, on the rendered ATM project).** In the ATM's main VI the error
rail ran along the very bottom, under both loops:
- `Initialize ATM Session` stood at the top left;
- `Release Queue` and the `Value (Signaling)` property node stood at the top right;
- `Stop Module` and `Merge Errors` stood at the bottom right;
- the error wire climbed to each and dropped back across the diagram.

The user chose "the rail at the lower loop".

**Cause.** The producer loop had no rail height at all. The dump names a tunnel only after a
control terminal that feeds it, and our rules knew an error port only by an `error …` name. In
DosingLine the tunnels are fed by `error in` and so are named. In the ATM they are fed by `Obtain
Queue`'s `error out` and are unnamed. Without a rail height the loop could not stand on the rail,
and the five error chains that meet only in `Merge Errors` were laid out in bands.

**Change.** `OuterIsError`: a tunnel or shift register is an error port too when its OUTSIDE wire
ends on an error terminal of a node, or on an `error …` control terminal. A shift register counts
with its left partner, because `Shift Registers[]` lists only the right one and the producer loop
takes its error in by the left. A structure with such a port and no rail inside gets the low rail
it would get for a named one.

**Measured.**
- Test `LayoutTopRailTests` on the real dump: `Obtain Queue`, the producer loop's shift
  register, `Release Queue` and `Merge Errors` all at 477; the consumer loop stays over the
  producer (since 2026-12-19 the producer stands on top and the rail runs through the consumer,
  8y). Negative control: without `OuterIsError` they spread from 149 to 865.
- Live on a fresh copy: 1535 x 521 instead of 1503 x 889, our layout kept (252 bends, 1 backward;
  NI's Clean Up 151 and 0).
- Over all six projects (126 VIs) the only one falling back to NI is the scratch VI
  `lvai_set_vi_description.vi`, as before today's changes.

**Tried and dropped.**
- A RAIL PATH (only the error path through the lowest structure may take the rail) and a LINE per
  side chain over the rail. Both reached the same rail. The lines put `Initialize ATM Session` down
  by the rail, as the user's arrow asked, but tangled the left: 266 bends and 4 backward wires, so
  NI's Clean Up won. With the rail path alone it came to 237 bends and 2 backward.
- The tunnel rule alone reads better: `Obtain Queue` and `Enqueue Initialize` sit side by side on
  the rail at the bottom left. `Initialize ATM Session` stays by the consumer loop it feeds, and
  `Start Module` → `Sync` climb to it in two steps.

**And a correction to 7j, found by the same run.** `Verify Session Account.vi` fell back to NI
since 7j: 4 backward wires against 1. Its `Session in` and `Account Number` each feed two nodes
above them, and at `TerminalGap` LabVIEW took both wires back round the terminals. Two
neighbouring control terminals that BOTH fan out to free nodes (none a structure) now keep
`RowGap`. Into a structure (Handle Enter's `Controls` and `Session in`) the tunnels take the pitch
with them, so `TerminalGap` stays. Test `Two_fanning_inputs_keep_a_row_gap`: 18 px, 8 px without
the rule.

### 7m. A fan constant stands off and centred; an input stack fits in sum, 2026-12-01

Two remarks from the user's second review round (the rebuilt review page).

**K. A constant feeding several terminals sat too close.**
- Symptom: in `Terminate Session.vi` the empty string feeding five elements of a Bundle By Name
  stood `ConstantGap` (10 px) from the node, its five wires hardly visible.
- Cause: placed at its first terminal, it was stacked over the `False` of `Card Inserted`.
  Another rule then lifted it over the whole node: a constant keeps clear of the rows of the
  node's wired inputs, and the Bundle's cluster input, as tall as the node, blocked every row.
  Its fan came down as one trunk that the Session wire crossed.
- Now (`FanTerms`): such a constant stands `ColumnGap` off the node, at the middle of the
  terminals it feeds. A top-entered input (`IsTopEntered`) blocks no row; its wire comes down
  onto the node's top.
- Measured: test `LayoutFanConstantTests` on the real dump, 24 px (10 without the rule); a
  constant into one terminal keeps `ConstantGap`.
- Live: the constant sits centred before its five terminals and `False` sits by `Card Inserted`.
  The VI is 172 instead of 215 px high, with 8 bends instead of 13.

**I. A needless bend into a case selector.**
- Symptom: in `Build ATM Message.vi` the `Message Name` wire bent 5 px before the case selector
  it alone feeds.
- Cause: the inputs over it, `First Name` and `Last Name`, go into Concatenate's terminals 8 px
  apart. The column was filled top down, so each wish the stack could not meet pushed everything
  below it.
- Now: a column of control terminals takes the heights nearest their wishes IN SUM. That is the L1
  isotonic fit (`Pooled`: pool adjacent violators, a pool at its median) of the wishes less the
  gaps before each.
- Kept to columns of terminals: over nodes it lifted DQMH Main's Start Measurement code into the
  band its frame note takes (`A_frame_note_sits_at_the_top_left_of_its_frame`).
- Measured: test `An_input_into_a_selector_runs_straight_under_a_tight_pair`, 164 -> 164 (169 ->
  164 without). Over every fixture, 25 of 81 input wires bent. Stop Module of the DQMH bank now
  bends `Timeout` instead of `Origin`.

Over all six projects (126 VIs), laid out fresh: only the scratch VI `lvai_set_vi_description.vi`
falls back to NI's Clean Up, as before.

### 7n. Stacked constants of one kind share a left edge, 2026-12-01

**Symptom (the user's review, remark G).** The ATM main VI's four control references (`User
Input`, `Enter`, `Left Buttons`, `Right Buttons`) feed one Build Array. Their left edges stood
ragged.

**Cause.** Constants hung before a node were placed by the right edge of body AND label. These
labels sit ABOVE the references and are of four widths (overhang right 0 to 19 px). The bodies
therefore ended at 155, 164, 167 and 174 and started at 99, 108, 112 and 117.

**Change.** Constants stacked before one node share the left edge of their bodies when they are
of one kind and the node is not a structure:
- a `False` beside a fan constant (Terminate Session, 7m) would run a long wire;
- constants before a structure's border keep one right edge on their ports
  (`Constants_in_front_of_a_border_stack_with_one_right_edge`).

**Measured.** Test `LayoutStackedConstantTests` on the real dump: left edges 99, 99, 99, 99, and
99, 108, 112, 117 without the rule. Live on a fresh copy the four references stand flush. Over all
six projects (126 VIs) only the scratch VI falls back to NI's Clean Up, as before.

### 7o. Constants split around a wired input, 2026-12-01

**Symptom (the user's review, remark J).** In Build ATM Message's Main Menu frame, "Welcome to
Acme Bank" feeds Concatenate's top input and "Please select transaction..." its bottom one; the
middle input is wired from the border. The wire from Welcome grazed the constant's corner.

**Cause.** A constant keeps clear of the rows of the node's wired inputs. The whole stack of
constants moved, as one, under the wired middle row. Welcome stood 22 px below the top input it
feeds, and its wire climbed 34 px within `ConstantGap` (10 px).

**Change.**
- Where the constants' terminals lie on BOTH sides of the wired rows, the stack splits there.
  Each part is centred on its own terminals, then moved just off the rows.
- A split part stands `ColumnGap` off the node, so its wire has room to climb.
- `Pooled` (7m) now weighs a terminal into or out of a structure twice. An exact median tie goes
  to the heavier side. Without that, the taller Main Menu frame moved the case selector, and the
  tie between Message Name (into the selector) and First Name (into Concatenate) went to First
  Name.

**Measured.**
- Test `LayoutSplitStackTests` on the real dump: Welcome ends above the wired input, Please select
  starts under it, 24 px from the node. Without the rule Welcome stands under the wired row.
- `An_input_into_a_selector_runs_straight_under_a_tight_pair` still holds (129 -> 129).
- Over every fixture, 26 of 81 input wires bent: Last Name of Build ATM Message, into Concatenate,
  gave way to Message Name.
- Live: Main Menu and Deposit Complete read as drawn by hand. Over all six projects (126 VIs)
  only the scratch VI falls back to NI's Clean Up, as before.

### 7p. The top-level rail is the error path through the lower loop; Merge Errors meets it on the fed input, 2026-12-01

**Symptom (the user's review, remark H).** In the ATM main VI, the right side had kinks:
- the rail came from Release Queue into the SECOND input of Merge Errors and stepped down 18 px;
- Stop Module stood on the rail line in the column between, with the rail wire running under it;
- the consumer loop's error, into Merge's first input, ran along Release Queue's top.

**Cause.** The rail was not one wire. Each column put on it whichever of its error nodes had the
most error wires, chosen alone:
- in one column the font property node, whose error goes straight to Merge Errors;
- in another Stop Module, fed by the property node above;
- and Merge Errors was placed by its FIRST error input, whatever fed it.

**Tried and dropped first.**
- "Only what the rail's error reaches goes on it" broke the rail wherever the error passes an
  unnamed tunnel (DQMH's Close Module) or a node beside it. The user saw the results: Prompt For
  Amount's `error in` dropped 32 px off its `error out`, and Close Module's Module Did Stop went
  to the top.
- "Keep the rail free where its wire passes" followed the wrong node (the font property node)
  and broke the ATM's rail.
- The rail path for every top level with a structure, with bands allowed, made the ATM main
  2129 x 841: NI's Clean Up was kept.

**Change.**
- Where TWO structures or more are on the top-level chain, the rail is the error path through the
  lowest one (`RailPath`): what leads into it and what follows it to `error out`. It applies from
  that structure's column on. Left of it, the column choice stands: it put Obtain Queue and
  Enqueue Initialize side by side on the rail, and held to the path, Enqueue (whose error goes to
  the consumer) went up and its error wire ran backwards. No bands then.
- With one structure (Close Module, Error Reported) nothing changes.
- A NODE on the rail with several error inputs meets the rail on the input the rail before it
  feeds, level with that node's error output (`railPlace`, at placement only; `railOf` still
  makes the rail height). Release Queue's error out sits 7 px under its error in.
- Not for a structure: its ports are planned by `Ports`. Error Reported's case structure, with an
  `Error` and an `error in` tunnel, went 50 px under its rail until it was excluded.

**Measured.**
- Tests `LayoutMergeRailTests`: Release Queue's error out and its Merge Errors input both at 484,
  Stop Module above the rail; and Close Module keeps Module Did Stop level with `error in`.
  Negative control: without the rail path, 476 against 484.
- `LayoutTopRailTests` now reads the Merge input Release Queue feeds.
- `LayoutBandTests`: the sensor test's column plan crosses nothing any more (5 before), so its
  "the fixture shows the defect" precondition is waived for it.
- Live: the ATM main keeps our layout. Before it had 252 bends and 1 backward wire; now 234 bends,
  2 backward wires, wires 1 100 px shorter. On the right the rail runs straight from the producer
  loop through Release Queue into Merge Errors.
- Over all six projects (126 VIs) only the scratch VI falls back to NI's Clean Up. 23 VIs
  changed by a few pixels, mostly DQMH VIs whose Merge Errors now meets the fed input; Error
  Reported got 12 px lower.

### 7q. In a frame the rail is the wire from the left port, 2026-12-01

**Symptom (the user's review).** In DQMH's Error Reported (ATM), the error wire in the Error frame
was not straight:
- from the left error port it ran under Broadcast Error Reported and the node after it, both
  standing on the rail line;
- it climbed 16 px into Merge Errors at the end;
- Merge's output dropped 17 px to the right port.

**Cause.** As on the top level (7p), each column of a frame put an error node on the rail by
itself. Broadcast Error Reported and the node after it have their `error in` unwired. They are
sources of their own, not stations of the wire from the port. And a Merge Errors was on the rail
by its first input, while its output, which carries the error on, sits at the node's middle.

**Change.**
- `FrameRail`: in a frame, only what the error wire from the left port reaches - the nodes it
  feeds and what follows them along error wires - goes on the rail. Where it reaches none, the
  column choice stands.
- Structures stay candidates. Their unnamed tunnels do not tell the graph where their error goes,
  and DQMH Main's event structure fell off its rail and grew 26 px (guard
  `A_dqmh_main_vi_is_not_planned_larger_than_after_the_2026_10_18_reviews`).
- A Merge Errors whose error leaves by the right border is on the rail by its OUTPUT. By its first
  input, Wait on Event Sync's right port and the wire to `error out` stood 8 px off the rail.

**Measured.**
- Test `LayoutFrameRailTests` on the real dump: left port 273, Merge's output 273, the input the
  port feeds 265. One step of 8 px remains, because the output sits at the node's middle; there
  were steps of 16 and 17 px. Negative control: without `FrameRail`, 273 -> 257 -> 265.
- DQMH Main is planned 1124 px high again and 23 px narrower.
- Live over all six projects (126 VIs): only the scratch VI falls back to NI's Clean Up.
- Nine DQMH VIs changed size. The four request wrappers (Deposit, Get Balance, Verify Account,
  Withdraw) and Stop Module are about 24 px higher. Wait on Event Sync is 22 px higher, its rail
  straight with NOSYNC above it.
- Error Reported: `error in`, the frame and `error out` on one line.

### 7r. Wires that pass along the rail keep 12 px apart, 2026-12-01

**Symptom (the user's review).** In DQMH's Error Reported (ATM), Broadcast Error Reported's
`error out` ran 6 px over the error rail across the whole Error frame. The two wires read as one
doubled wire. The user decided that wires side by side keep at least 12 px apart.

**Cause.** Two causes together:
- **No room.** In the frame the inner case, Broadcast Error Reported and the Bundle By Name all
  stood RowGap (18 px) over the rail. Five wires ran in the 35-40 px under the case, 4 and 6 px
  apart. With 12 px each they need about 50 px.
- **LabVIEW's route.** Clean Up Wire dropped Broadcast's error to Merge Errors' second input right
  after the node and then ran it beside the rail. The rail went down beside it.

**Change, planner.** In a FRAME, the lowest node of each column over the rail moves up until it
stands `PassLane` (12 px) times (wires passing the column + 1) over the rail, never less than
RowGap. What stands over it rises with it.
- **Wires passing a column:** from a column before it, or from the left border, to a column after
  it, other than the rail's own.
- **Blocked:** it does not rise when something beside it, or on the rail, is in the way. It also
  does not rise when a non-structure node would leave a straight data wire to something that stays.
  A structure rises anyway, because its tunnels are placed afterwards.

**Change, router.** The spread step of `lvbd_fan_route.py` reroutes two-ended wires that run
closer than 12 px side by side over more than 20 px.
- **Pairs:** only pairs that also CROSS. Two wires that keep their order are a bus or a
  staircase. Spread apart, the nine error wires of Destroy Request Events into Merge Errors came
  apart into a knot.
- **Search:** each pair is rerouted in both orders, the first wire with the second out of the way,
  then the second round it. It takes the order with the least close run, then the one that no
  longer crosses.
- **Limits:** it must remove 40 px of close run, add at most two bends to the pair, and let no
  wire grow by more than 60 px.
- **Obstacles:** a rerouted wire keeps off objects, other wires and VISIBLE labels, including the
  labels of terminals, which are terms of the diagram's own sRN node. Before that, the ATM
  consumer loop's Right Menu wire ran through its label. `LVBD_NO_SPREAD=1` switches the step off.

**What did not work.**
- **Router alone:** without the planner's room, the step only moved the doubling. Broadcast's error
  then ran 6 px over the frame's lowest wire.
- **Lifting only the inner case:** LabVIEW still ran the wires close over the rail, because their
  ends (Bundle By Name, Merge Errors) stand there.
- **On the top level:** Deposit To File's data nodes rose up to 100 px, and its plan crossed 24
  data wires instead of 5 (NI's Clean Up took over).
- **Without the straight-wire guard:** the Status bundle in Main's Initialize frame rose, and
  LabVIEW took the module data's wire over the top.

**Measured.**
- Test `LayoutRailLaneTests` on the real dump: the inner case, Broadcast and Bundle By Name stand
  at least 36 px over the rail. Negative control: without the rule, 18 px.
- `test_spread.py` (`SpreadTests`) on Error Reported as the layout leaves it with the step off:
  the worst crossing pair runs 730 px side by side, and 24 px with the step (where both enter Merge
  Errors at inputs 8 px apart). Destroy Request Events' staircase is not touched.
- `FanRouteTests`: the probe's outputs to B and C ran 6 px apart and crossed. Now they are 12 px
  apart, with the lower output turning first.
- Live over all six projects (126 VIs), compared with the state before both changes:

| | before | after |
|---|---|---|
| close pairs (under 12 px, over 20 px) | 603 | 523 |
| backward wires | 14 | 12 |
| bends | 4694 | 4721 |
| summed height | | +0.3 % |
| wires through a visible label | 39 | 39 |

  Only the scratch VI falls back to NI's Clean Up.

### 7s. A terminal into a Bundle's cluster stands where its wire runs; terminals are obstacles, 2026-12-01

**Symptom (the user's review).** In `Start Session.vi` (ATM), Session in stood level with the
Bundle By Name it feeds. A Bundle's cluster input is entered from ABOVE (`IsTopEntered`), so the
wire went up round the True constant hung over the node and came back down. With the terminal
moved up, a second problem showed: the `error in` wire climbed straight through Session in.

**Change, planner.** A control terminal whose only wire goes into a Bundle's cluster input moves
up to the height that wire runs at:
- the run is a Lane over the node and over what starts above its top between the terminal and the
  strip (the True constant);
- if something stands in the run, the run goes over it, up to `MaxRunLift` (40 px). In Start
  Session the Index Array's 0 stood there;
- only where the terminal lands on nothing and its run passes nothing; it never moves down.
It is a step of its own at the end of the arrangement. Aiming the terminal in AlignToNeighbours
was tried first: the arrangement without bands placed Session in elsewhere and won the score.

**Change, router.** `diag_objects` now has the control terminals. In LabVIEW's file a terminal
is a term (`fPTerm`) of the diagram's own sRN node, as a constant is. Before, the detour pass
never saw a wire through a terminal. They are `SOLID`, with their body: whether a wire runs
through one, and where a new route may go. Only the spread step keeps `TERM_CLEAR` (6) px off
them. Widened in the detour pass too, the wire from one terminal counted as running through the
next one, which shares its right edge, and Test Account Manager API's four terminal wires into a
column of subVIs found no lanes; LabVIEW repaired one rewritten route into a backward wire.

**Measured.**
- Test `LayoutTopEnteredTests` on the real dump: Session in runs at 189, the bundle starts at 233,
  nothing in the run. Negative control: without the step, 241, level with the bundle.
- `LayoutInputAlignmentTests` no longer counts a Bundle's cluster input as a bent input: it has
  no height to be level with. 28 of 86 bent; the 28th is Start Session's `error in`, bent before.
- Live, Start Session: Session in runs straight and comes down onto the strip. The error wire,
  rerouted as running through an object, climbs 7 px beside the terminals.
- Live over all six projects (126 VIs), against 7r: close pairs 523 -> 505, backward wires 12 ->
  11, wires through a visible label 39 -> 34, bends 4721 -> 4642. The tree pass keeps leaving the
  terminals out: with them Oven Main's Limits tree found no shape (`test_tree_route.py`). Test Account Manager API now
  falls back to NI's Clean Up (ours: 3 backward wires; NI measured better), the scratch VI as before.

### 7t. The detour pass tries once more with the wires that found no lane first, 2026-12-02

**Symptom.** With terminals as obstacles (7s), `Test Account Manager API.vi` (ATM, DQMH) fell back
to NI's Clean Up: our result had 3 backward wires. In its request frames (Verify Account, Get
Balance, Deposit) three wires run from a column of terminals into a column of subVIs, through a
gap of 30 px.

**Cause.** The detour pass routes a diagram's wires in list order, each vertical as near the
middle of its gap as it may stand. The wires routed first took the middle lanes. The last one
found no lane clear of the terminals and of the other wires, and kept LabVIEW's route back.
Before 7s it took a vertical through the terminals below it.

**Change.** When a wire running back finds no route, the diagram is routed once more, those
wires first. The attempt that leaves fewer of them unrouted is kept. `LVBD_NO_RETRY=1` switches
the second attempt off.

**Measured.**
- `test_detour_retry.py` (`DetourRetryTests`) on the real VI as the layout leaves it with the
  router off: terminal wires running back 2 without the retry, 1 with it. The one left has a west
  step in LabVIEW's own table that stays right of its source, so the backward-wire count does not
  see it.
- Live: Test Account Manager API keeps our layout again, with 1 backward wire as before 7s. Over
  all six projects (126 VIs): close pairs 522, backward wires 12, bends 4726, wires through a
  visible label 41. These are about the numbers of 7r; the counts of 7s were lower only because
  this VI was NI's. Only the scratch VI falls back to NI's Clean Up.

### 7u. Wires keep off a structure's bottom border, 2026-12-02

**Symptom (the user's review).** In the ATM main, the producer's queue and error wires dropped
beside the Event Data Node and ran 450 px along the event structure's bottom into Enqueue
Element. The user's rule: wires do not come down to the bottom border of a case, for or while
loop.

**Cause.** Two causes:
- **Too little room.** A case or event frame's bottom inset was 16 px, about 6 of them border.
  The nodes on a frame's rail ended 10 px over the border, and the rail ran 14 px over it.
- **LabVIEW's route.** Clean Up Wire drops a wire to a low terminal right after its source, and
  then runs it along the bottom.

**Change, planner.** `Insets`: cases, disable and event structures and the rest have a bottom
inset of 24 px (it was 16 and 20). Loops keep their 36.

**Change, router.** `frame_bottom` reads a frame's content bottom from the file: `contRect`'s
bottom less the structure's top, in the frame's own coordinates. Measured on the producer's event
frame (179; its Event Data Node ends at 172) and on Error Reported's case (270; a wire at 269).
Where an object reaches below it, the frame is skipped.
- A two-ended wire running closer than `BORDER` (18) px to that bottom over more than
  `BORDER_RUN` (40) px is rerouted along `routes()`. Its middle runs keep `BORDER` over the bottom,
  and the route that runs there least is chosen, so the drop to a terminal down there comes as
  late as it can.
- The reroute must take 40 px off the border. It may grow by 60 px, or by a quarter of what it
  takes off (the producer's second frame: over its nodes, 104 px longer for 427 px off the border).
- `LVBD_NO_BORDER=1` switches it off.

**Measured.**
- `test_border.py` (`BorderTests`) on the ATM main as commit 06607a3a laid it out: a left port's
  wire ran 458 px along a frame bottom; 22 px with the rule. Wires between two nodes on a frame's
  rail run straight along it whatever the router does, so the test takes the left ports' wires.
- `LayoutBottomInsetTests`: the producer's event structure has 24 px under its lowest node, 16
  without the change.
- DQMH Main is planned 1172 px high (1124 before). The guard
  `A_dqmh_main_vi_is_not_planned_larger_than_after_the_2026_10_18_reviews` now allows 1180.
- Live over all six projects (126 VIs): wires along a frame bottom 100 (23 682 px) -> 11 (6 639
  px). Summed height 27 957 -> 28 454 (+1.8 %). Close pairs 522 -> 519, backward wires 12 -> 11,
  wires through a visible label 41 -> 40, bends 4726 -> 4727. Only the scratch VI falls back to
  NI's Clean Up.
- **Not solved:** the 11 left are wires under a nested structure to the frame's right port (Stop
  Module, Deposit, DQMH Main). Under the inner structure only the outer frame's bottom is free,
  so the room has to come from the planner.

### 7v. Two small neighbours in a column change places where that untangles them, 2026-12-02

**Symptom (the user's review).** In the ATM consumer loop, the Or stood over the Unbundle By Name.
The Or is fed from the HNDL ATM CMMND on the rail and feeds the stop terminal at the bottom, so
its wires crossed the Unbundle's. The user: move it down, and there are far fewer crossings.

**Cause.** A column stacks its nodes in the order they had in the VI (`ColumnPlan`), and the band
arrangement, which won here, keeps that order.

**Change.** After the arrangement, two neighbours in a column swap their places. The upper takes
the lower one's bottom, the lower the upper one's top, and the gap between them stays. The swap
is kept when:
- it crosses fewer data wires (`OrthogonalCrossings`), or as many while all their wires, error
  wires too, climb at least `SwapGain` (16) px less. The crossing count sees data wires only, and
  the Or's are its error input and the stop terminal;
- the two land on nothing.

Only small loose nodes swap: no control terminal, at most `SwapMaxH` (40) px tall, nothing hanging
on them. With larger ones, Close Module's Module Did Stop went 265 px up with its note, and Start
Session's Controls branch went under the bundle. The step runs before 7s raises a terminal into a
bundle cluster; after it, it undid that.

**Measured.**
- Test `LayoutColumnSwapTests` on the real dump: the Or 177..193, under the Unbundle at 126..159.
  Before, it was at 126..142, over it.
- Live, ATM main: bends 253 -> 248, wire length 17 680 -> 16 113 px.
- Over all six projects (126 VIs): close pairs 519 -> 508, bends 4727 -> 4728. Backward wires (11),
  wires through a visible label (40) and heights are unchanged. Only the scratch VI falls back
  to NI's Clean Up.

### 7w. A fan-out tree with one spine and a bus for the sinks on one row, 2026-12-02

**Symptom (the user's review).** In `Build ATM Message.vi` (ATM), Amount feeds Round To Nearest,
Equal? and two Format Into Strings. Its tree ran under the error rail, and Round and Equal? each
rose from it on a riser of its own across the rail. The user: these wires could be merged, for
fewer junctions. And Equal? could take its inputs the other way round, since Amount's branch
crossed Round's output into it.

**Cause.** The tree router (`lvbd_tree_route.candidates`) knows two shapes:
- a comb, one spine with a row to each sink, which refuses two sinks on one row - the two Format
  Into Strings;
- a bus, one trunk with a tap to each sink, which found room only under the rail.

**Change.** A third shape, `comb_bus`: east to a spine. A sink alone on its row is reached
straight along that row. Sinks sharing a row get a bus `drop` (8 or 12) px under or over it, with
a tap `tin` px west of each sink. It runs among the candidates and is chosen only where it costs
least (length plus `BEND_COST` a bend) and runs free of objects and other wires, as every tree
is. `LVBD_NO_COMB_BUS=1` switches it off.

**Measured.**
- `test_comb_bus.py` (`CombBusTests`) on the real VI as the layout leaves it with the router off:
  Amount's tree rose on 2 risers before and rises on 1 now, with its bus at most 12 px under the
  formats' row.
- Live: the spine stands beside Amount and crosses the error rail once, and Round's branch leaves
  it under Equal?'s. Amount's branch comes in over the top, Round's output from below, and they
  no longer cross. So swapping Equal?'s inputs - a change to the code, which the layout tool
  otherwise never makes - was not needed here.
- Over all six projects (126 VIs): close pairs 508 -> 506. Bends (4728), backward wires (11),
  wires through a visible label (40) and heights are unchanged. Only the scratch VI falls back to
  NI's Clean Up.

### 7y. NI's Clean Up switched off; input-less nodes before what they feed; comments inside the diagram, 2026-12-02

**The user's decision.** LabVIEW's Clean Up Diagram is no longer tried. That covers a plan too
dense for our engine (6p) and a saved result that came out tangled (6q). The code stays:
- `DiagramLayoutTools.NiFallbackEnabled` is false unless the server runs with
  `LABVIEWMCP_NI_FALLBACK=1`;
- the answer still reports `tooDense`, and a tangled result is reported as `tangled: true`.

ATM_DQMH_Cold_10's main had gone to NI's Clean Up: our plan crossed 34 data wires on 30, NI's 9.

**Symptom (the user's review of Cold_10's main).**
- The Current VI's Path stood at the diagram's left edge, 390 px before the Strip Path it feeds.
- "Producer sends commands; consumer runs them" stood at the bottom left, far from what it
  describes.
- The user: move the constant and the comment, and the layout gets smaller.

**Change, input-less nodes.** A node that nothing feeds goes just before what it feeds,
`ColumnGap` before it and level with the input it feeds, where the spot is free (searched within
±32 px). This applies only to small nodes (at most 32 px), with one consumer, and no wire from the
frame's border. What hangs on the node and the comments anchored to it go along.
- Cause: the compaction moves every node left as far as nothing stops it, and nothing stops a node
  without inputs.
- Fed only through a tunnel, a Dequeue also has no inputs in the graph; moved, it went beside
  Handle ATM Command and squeezed the lanes between them (`A_gap_crossed_by_many_wires_is_wider`).

**Change, comments.** On the top level, a comment hung on a node that alone makes the diagram
larger moves to the nearest free place within the box everything else takes. It keeps `LabelGap`
off every object and out of every wire's box.
- Notes placed as notes keep their place. Send Block and Wait's note came down among its controls'
  wires (`A_comment_does_not_hang_on_a_control_into_its_wires`).
- Tried first and dropped: a comment more than four times as wide as its node became a free note.
  The note placement then put such comments beside structures, and Read Accounts File and the
  Logger's Do.vi got about 90 px wider.

**Not done.** Resizing a comment, as the user asked: wrapping it to another width so it fits a
gap. The apply step can only switch Size to Text on (`lvbd_layout_apply_gen.py`). It needs a pass
that writes a comment's width and height, or its text with line breaks.

**Measured.**
- `LayoutSourceNodeTests` on real dumps: Cold_10's Current VI's Path stands 24 px before Strip
  Path (390 before). Status Updated's comment lies inside the rest (72 px below it before). Both
  fail without the change. NI's Clean Up is off by default.
- Over all six projects (126 VIs), against 7w: summed area -1.4 %, 18 VIs smaller, 5 larger. The
  three DQMH error VIs and Wait on Event Sync grew 11-22 px: their input-less Module Name or
  Timeout now stands under the input it feeds. Init Module grew 8 px. Backward wires stay at 11,
  wires through a visible label at 41. With the switch off, no VI goes to NI.

### 7z. Comments wrapped to another size, written into the file, 2026-12-02

**The user's request.** Comments can change their width and height to fit the layout better.

**Measured.** LabVIEW wraps a comment's text to its box when it loads the VI, if the box is not
sized to its text. Status Updated's comment, 164 x 72 in four lines, was set to 340 x 32 in the
file (`bounds` of its `label` element in the block-diagram heap) and came up in two lines,
rendered. VI Server's `{LV.Text}` lists `Size` but nothing confirms it writable; the file route
needs no new apply pass.

**Change, planner.**
- `CommentSizes(t)`: a comment's own size first, then its text wrapped at other widths, from half
  its width to twice it or its widest line. Each box holds the wrapped lines (`TextMetrics`,
  15 px a line), plus the comment's own margin, at least 6 px.
- A ONE-LINE comment keeps its line. Wrapped into three lines, DQMH's banner "Note: Do not modify
  or remove the DQMH labels" went beside the request VIs' code, and LabVIEW took four of their
  wires back. Release Module Semaphore's and Init Module's one-line notes went beside their case,
  the VIs wider for less height.
- Where a comment is placed, the other sizes are candidates too: in the note placement, 400 per
  rank of size on top of the growth cost; in 7y's move into the diagram, only when the own size
  finds no free place.
- `plan.CommentSizes` carries the top level's resized comments (text, width, height).

**Change, router.** `lvbd_fan_route.py --comments <json>` sets the bounds of each free label whose
text matches, its top-left corner kept (`comment_text`: quotes off, escapes and white space as
one blank). `FanRouteAsync` writes the plan's sizes and rebuilds the VI when only comments
changed; the answer says `commentsResized`.

**Known.** The size `lvai_layout_diagram` reports `after` is measured before the router. For a
resized comment it is the comment's old size, at its new place.

**Measured.**
- `test_comment_size.py` (`CommentSizeTests`) on the real Status Updated: the comment's bounds go
  (79, 180, 151, 344) -> (79, 180, 111, 520). A text that matches no comment changes nothing.
- `CommentWrapPlanTests` on the Logger's Do.vi: its 232 x 105 block can take nine other sizes,
  each holding its lines. A one-line comment has only its own.
- Over all six projects (126 VIs), against 7y: three VIs change. Obtain Broadcast Events for
  Registration's comment is wrapped into four lines above the code, and the VI is 50 px lower.
  Hide Panel and Show Panel have their one-line comment moved. Backward wires: one more, in the
  scratch VI `lvai_set_vi_description.vi`.
- The mechanism is there, the planner uses it sparingly: none of the layout fixtures has a
  comment the planner resizes.

**Addendum, the same day (the user's review of Cold_10).** One-line comments may be wrapped too,
and moved where they do not make the diagram larger:
- **Where:** in the step that moves a comment into the diagram (7y), now for every comment on the
  top level, free notes included.
- **Which room:** a comment hung on a node stays within `AnchorReach` of that node, because it
  says something about that code. A free note may go anywhere inside the diagram.
- **Off limits:** objects and wires' boxes. The note placement beside a structure still keeps a
  one-line comment on one line.
- **Router fix:** the router compares a comment's text with its XML entities decoded. DQMH's
  banner reads "Tools &gt; DQMH Consortium" in the file; matched raw, its planned size was never
  written, and LabVIEW drew it one line long over the outer case (`test_comment_size.py`).
- **Test rewritten:** `A_comment_does_not_hang_on_a_control_into_its_wires` checks that the note
  lies across none of the control wires, instead of above all controls.

Measured on ATM_DQMH_Cold_10 (82 VIs, the user's test project from now on): summed area of the
main diagrams 29.65 Mpx before any layout, 26.03 Mpx with 7z's first version, 24.95 Mpx now
(-15.8 %). 67 VIs smaller and 15 larger than before any layout. DQMH Main's banner stands wrapped
in four lines in the free top left corner.

**Open (found that day), closed in 7ab.** In Cold_10's DQMH Main, frame "Simulate MHL Error", a
string constant stood 1 px above the selector band of the polymorphic subVI it feeds.

### 7aa. The steps after LabVIEW's save in one process, and a faster router, 2026-12-02

**The user's request.** Optimise the layout, speed first.

**Measured, where the time went.** After LabVIEW's save, three steps each extracted the VI with
pylabview: the router (`lvbd_fan_route.py`), the window's view (`lvbd_fit_view.py`) and the wire
metrics (`lvbd_wire_metrics.py`). The router and the view each rebuilt the VI. In the router,
`routes()` tried every column for the vertical of a step (and every pair of columns for two
verticals), and every candidate tested every other wire's segments.

**Change, router.**
- `seg_index` sorts the other wires' horizontal segments by height and vertical segments by
  column, once per signal. `along_ix` looks up only the segments at the candidate's height or
  column, where `along` went through all of them.
- `routes()` finds the last column the first horizontal can reach and the first column the last
  horizontal can come from, with `_last_true` (a binary search: a blocked run stays blocked
  further along). Only columns between them are tried, and only for the vertical itself.
- The tables it writes are unchanged, measured on a bench over the 82 heaps of Cold_10, laid out
  with `routeFans: false`. Every table is identical. 95.9 s -> 32.1 s.

**Change, one process.** `lvbd_post_layout.py` runs the router (unless `--no-route`), then the
view fit, then the metrics on the same heap, and prints all three answers. `PostLayoutAsync`
extracts once, runs it, and rebuilds once, when any of them changed the file. Its answer fills
`fanRouting`, `windowView` and `wireMetrics` as before. With compiled code or no pylabview it
answers nothing and the separate steps run as before.

**Measured on ATM_DQMH_Cold_10 (82 VIs, batch tool):** wall 71.3 s -> 64.9 s; per VI mean
3.0 s -> 2.5 s, slowest 20.4 s -> 15.2 s (DQMH Main). 214 of 217 rendered diagrams identical
with the version before.

**Not a difference of the code.** The three diagrams that differed showed Release Module
Semaphore's and Init Module's resized comment on one line. Their files had the same heap as a
single run that rendered them wrapped; only LabVIEW's save signature and hashes differed. The
same bytes copied to a new folder rendered wrapped. That LabVIEW session had loaded
Account Manager.lvlib from three folders. A fourth copy made each VI take 22 s instead of 2 s, and
LabVIEW quit with `DAbort 0xC8211D41` ("FPDCO data is not initialized") loading
`Account Manager.lvlib:Error Reported.vi`. The comparison now lays out into a new folder, with
LabVIEW restarted before it (CLAUDE.md: restart between two builds of the same application).

### 7ab. A constant hangs clear of a polymorphic subVI's selector band, 2026-12-02

**Found.** In Cold_10's DQMH Main, frame "Simulate MHL Error", the string constant into Send
Message stood 1 px above the subVI's selector band and 24 px over it. 7z's note took the band for
a label the compaction lets into the gap. It is not. The constant hangs on the node, ConstantGap
left of the ICON, and the stack lifts it off the wired rows down to the band's top.

**Measured.** A polymorphic subVI with its selector shown dumps Bounds 100 x 52 starting at the
icon (32 x 32, its terminals) and Total Bounds starting 34 px further left: the band, 20 px high,
under the icon and centred on it. Planned, the constant ended at (613..720, 297..314), the band at
(696..796, 315..335).

**Change.** `SelectorBand(n)`: for a `PolymorphicSubVI` with a left overhang, the strip below its
lowest terminal across the Total Bounds' width. A constant hung on the node that comes within
LabelGap of it, after stacking and lifting, moves left until it ends ConstantGap before the band.
Its row stays, so its wire stays straight.

**Measured.** The Cold_10 Main fixture (`cold10-dqmh-main-original.txt`, back in the tree) joins
`Nothing_overlaps_after_compaction`: it failed on that pair before the change and passes after.
It brings one bent input of its own, Module Admin 2 px off, with or without the change.

### 7ac. Notes go up into free room; a frame note fits beside its own Event Data Node, 2026-12-02

**The user's review of Cold_10.** "Producer sends commands; consumer runs them" stood under the
code at the bottom left of the ATM's main VI, with the top left empty: such comments can move. In
DQMH Main's Event Handling Loop, the Withdraw frame had a wide empty right half: the structure
could be smaller, unless another event case needs the room.

**Measured.**
- The producer note is 253 px wide, under `NoteWidth`, so it hung on its nearest node: the Right
  Buttons reference constant. Inside the code's box, 7y's step left it where it was, at y 495 of
  581.
- The event structure was 711 px wide. Its widest code ends at 1131 (Show Diagram's frame). The
  Stop Module frame's note reached 1225. `FitNotes` fitted it into the structure's width. That
  frame's code starts 94 px further right, behind the widest Event Data Node (149 px), and the
  offset is added after the notes are placed.

**Change.**
- The step that moves comments into the diagram (7y) now also moves a comment that is already
  inside the code's box: one hung on nothing, on a structure or on a constant. It goes to the
  topmost free place, off objects and the wires' boxes. It moves only when that place is at least
  `NoteRise` (100 px) higher. A comment hung on a function or subVI stays in its region.
- `FitNotes` fits a frame's notes into the width less that frame's Event Data Node offset.
- `Fit` tries a note's wrapped sizes, widest first, when its own size finds no place inside the
  preferred width. This is only for a text no other comment of the VI has, since the router finds
  the comment by its text. `plan.CommentSizes` now carries such frame comments too.

**Measured, after.**
- ATM main: the note stands at the top left (0, -15), and the diagram is no taller.
- DQMH Main: the event structure is 617 px wide (-94), the Event Handling Loop 713 (-94). The
  Stop Module note is wrapped to 355 x 66 under its code.
- `LayoutNoteRoomTests` covers both. Without the change both tests fail.
- **Open:** the "External Launch?" case at the right of DQMH Main stays tall. Its Conditional
  Disable structure shares one size between a frame with FP.Open and a frame holding only a
  three-line note.

### 7ad. A constant that feeds two sinks stands by the nearer one, 2026-12-02

**Symptom.** In Cold_10's ATM main, the User Input control reference stood alone low on the
left. Its wire up to the Build Array next to it ran back left round the other references.

**Measured.** The reference feeds two sinks: Build Array (y 218) and Initialize Session (y 488),
much further right. `AlignToNeighbours.Desired` takes the median of the wanted heights. With two
wishes that is the lower one, so the reference stood level with Initialize Session (y 447). The
short wire to Build Array then had to climb against the flow.

**Change.** For a CONSTANT with an even number of downstream wishes, `Desired` takes whichever of
the two middle wishes belongs to the nearer sink (smaller x). The long wire then makes the bend,
far from the crowded column. Control terminals and other nodes keep the median: with the rule on
them, Handle Enter's inputs lost their tunnels' level and nodes over the rail took the passing
wires' lanes (three layout tests fail).

**Measured, after.** User Input's middle stands at y 292, 74 px from Build Array's input instead
of 230. `A_constant_feeding_two_sinks_stands_by_the_nearer_one` covers it and fails without the
change. All 241 layout tests pass.

### 7ae. An error wire through chains in series stays on one level; a label over an empty frame takes no band, 2026-12-02

**Symptom (the user's review of Cold_10).**
- Start Module: `error in` and `error out` stood at the bottom, the error chain 330 px higher.
  The error wire climbed to Module Main VI Info at the top and dropped back to `error out`.
- Stop Module: empty room inside and beside the nested structures; the diagram was 667 px high.

**Measured.**
- Start Module was laid out in BANDS (independent chains, meant for a generated test's cases).
  `Bands` found three data components: Module Main VI Info with the case structure,
  Broadcast Events, and Module Name. A band keeps its nodes off the rail, so only `error in`
  and `error out` stayed on it. But the error wire runs straight from the first band into the
  second: one sequence, not cases side by side. `Interleaved` only caught a wire that leaves a
  band and comes back.
- Stop Module's Elapsed Time case (inside the "Wait for Module Main VI to go idle" loop) has an
  EMPTY False frame with a six-line subdiagram label. The label band is taken over all frames,
  at the case's width of 177 px about 100 px, above the code of the True frame too. The case was
  235 px high for 115 px of code. The loop, and the four structures round it, grew as much.
- The "No Error" case's timeout note (98 x 107) found no spot beside its code and was stacked
  over it at its own narrow size.

**Change.**
- `Bands` returns null also when an error edge runs directly from one band of two nodes or more
  into another (`InSeries`). A generated test's cases meet the error wire from the rail (Define
  Test's fan-out), never from each other, so tests keep their bands.
- A subdiagram label of a frame WITHOUT code takes a band only by what it is taller than the
  content of the other frames.
- Where `FitNotes` stacks a frame's notes over its code, each note with a unique text takes its
  flattest wrapped size up to twice its own width (or the frame's width), when that saves at
  least two lines.

**Measured, after (planner).**
- Start Module: `error in`, both subVIs' error terminals and `error out` on one level (y 436),
  the diagram about 180 px lower.
- Stop Module: Elapsed Time case 235 -> 164 px, the loop 381 -> 310, the outer case
  581 -> 510. The "No Error" case 252 -> 207.
- `LayoutErrorLevelTests` covers the first two; both fail without the change. All 251 layout
  tests pass.
- Live, Cold_10 with a fresh LabVIEW: Start Module 1320 x 587 -> 1313 x 401, the error wire
  straight from `error in` to `error out`; Stop Module 2128 x 667 -> 2128 x 596. All 82 main
  diagrams together 29.65 -> 24.52 Mpx (-17.3 %, before this step -16.2 %).

### 7af. Terminals stand by their nodes; ColumnGap 28, measured against hand-made layouts, 2026-12-03

**The user's request.** Tune the engine towards layouts the user rates good to very good: the
GUI and login-popup libraries of a customer project (167 VIs, DQMH modules, a TestStand
UI, drawn by hand or by Delacor's scripting). The wires, and where controls and indicators stand,
matter as much as the size.

**Method.** Every VI was dumped (`lvbd_layout_dump`, `LABVIEWMCP_LAYOUT_DUMP`, dry runs) and the
reference positions compared with our plan offline, per VI and summed: area of the top level,
data-wire crossings (`DataCrossings`), the horizontal gap between a node and the next it feeds,
tight pairs (`LayoutDensityTests.TightPairs`, 8 px) and how far a control stands before its first
reader (an indicator after its writer). The spacing constants were swept in a scratch copy where
they were writable. The customer dumps are not committed.

| | reference | before | after |
|---|---|---|---|
| summed area (Mpx) | 67.8 | 64.7 | 66.6 |
| data-wire crossings | 109 | 363 | 183 |
| median gap node -> next node (px) | 39.5 | 28 | 30 |
| median gap control -> reader (px) | 69 | 110 | 40 |
| median gap writer -> indicator (px) | 32 | 24 | 28 |

**What the spacing could not do.** RowGap 18-24, ColumnGap 24-40, TerminalGap 8-12 and
ConstantGap 10-14 moved the crossings between 350 and 374: none of them is where they come from.
The crossings came from the controls: on the top level every control had column 0 and every
indicator the last column, so in `SequenceViewDebugPanel.vi` sixteen controls, each read by one
Invoke Node of a chain 4000 px long, sent their wires across the whole chain (134 crossings; the
reference: 1, each control under its Invoke Node). `CheckButtonEvent.vi`: six indicators at the
right edge, their wires across two large structures; the reference puts each beside its writer.

**Change, terminals** (since 2026-12-10 only in a COMPLEX diagram - a structure, or code 1000 px
wide; a simple one keeps controls left and indicators right, 7an). `TerminalsNearTheirNodes`, after the column swaps: a control stands just
before its first reader, an indicator just after its writer, when it stood more than
`ControlReach` (64 px) away. Tried in this order: level with the terminal it is wired to
(`ColumnGap` off, ±32 px), then under, then over the node with its edge `2 x StackGap` past the
node's - the reference's control under an Invoke Node. A spot is taken only when it lands on no
object or comment (`StackGap`), on no straight run of another wire (`Corridor`), its own wire runs
past no object, and the data wires cross no more than before. `error in` and `error out` stay
where the rail starts and ends. Notes anchored to the terminal go with it.
- First tried with comments left out of the obstacles: a control landed in DQMH's note over a
  frame (`A_label_above_its_node_takes_no_column_width`). With its own wire unchecked: LayoutCheck
  Main's TDMS File Path ran through the Samples constant.

**Change, ColumnGap 24 -> 28.** At 32 the area matched the reference (68.0 Mpx), but Bank's DQMH
Main.vi planned 1817 px wide, past the 1780 px of the 2026-10-18 reviews. 28 keeps that budget
and every other test.

**Measured.**
- Over the 46 layout fixtures of the tests (at ColumnGap 24): 39 terminals move, crossings fall in 7 fixtures
  (ATM Update Panel 45 -> 21, LayoutCheck Main 13 -> 7, MP3 Synthesize 529 -> 492) and rise in
  one (read-csv-baseline 2 -> 3). Update Panel is no longer `tooDense`.
- `LayoutTerminalPlacementTests` (new): TDMS File Path before the consumer loop (407 px before it
  until now), New Balance after the Select (455 px after until now); both fail without the change.
  `A_constant_keeps_out_of_the_run_of_a_wire_passing_it` now takes the wire's x-range into account
  (the control no longer runs past the constant at all).
- Whole test suite: 4864 passed.

### 7ag. A layout never leaves a VI LabVIEW cannot load: two defects and a load check, 2026-12-03

Symptom: laying out the GUI and login-popup libraries of a customer project (165 VIs, the reference
set of 7af), five VIs no longer opened. `lvai_exec_state` answered -1 with "LabVIEW load error
code 6" for both `Main.vi`s and a process VI (`Process.vi` below), and "load error code 1" for two TestStand VIs
(`Get Engine Reference.vi`, `Launch_Sequence.vi`). The old engine did the same; the originals open.
Code 6 went away with `routeFans: false`, code 1 did not.

**Load error code 6 - the constant-fan pass rewrote a wire LabVIEW saved in the TAP form.** Bisected
offline (extract, run `lvbd_fan_route.py` on the heap, keep a subset of its tables, rebuild, open):
the tree pass was not involved (`LVBD_NO_TREES=1` still failed), and ONE table of 35 broke
`Process.vi` - a constant's wire LabVIEW had saved as `04 01 02 08 00 00 35 1B` (four joints,
k = 1, a tap at joint 2, n-2 lengths: wire_tree.parse) and the fan pass rewrote as the two-ended
`04 08 00 00 18 1B`. Writing the table by hand settled it is the FORMAT, not the geometry:

| signal 3456 | table | load |
|---|---|---|
| LabVIEW's | `040102080000351B` | 1 |
| our geometry, tap form | `040102080000181B` | 1 |
| LabVIEW's geometry, two-ended | `04080000351B` | code 6 |
| a third, two-ended | `04080000301B` | code 6 |

LabVIEW saves many constant wires so (9 in Process.vi, 81 in the GUI's Main.vi, 43 in the login popup's, as
saved after our layout), with `02 01 00 08` for a straight one. Why it chooses the form: **the
tap form is how LabVIEW saves a BROKEN two-ended wire** (answered 2026-12-14; until then this line
said "not known"). Measured on 400 randomly drawn `vi.lib` VIs of LabVIEW 2026 (pylabview
extract, `lvbd_fan_route._segments` as the chain test): 11 549 two-ended wires were chains, none of
them flagged broken; the 2 in the tap form were both flagged broken - `lastSignalKind` low byte
`ff`, or `state` bit `0x02`/`0x08`. A chain on a broken wire is what does not load, so the rule
below - rewrite a two-ended wire only when its table reads as a chain - is also the rule "never
touch a broken wire": every pass of `lvbd_layout_write.py` (two-ended routing, `channels`,
`unstack`) and the fan pass take only tables `_segments` reads. The fan pass is the only pass that rewrote a table without decoding it - the detour pass and
the spread step take only tables `_segments` reads, which a tap table never is (its lengths do not
add up). The fix gives the fan pass the same rule: a constant's wire is rewritten only when its
saved table is two-ended and drawn from the constant (termList[0]). With it the three VIs open
after full routing (fans 10 -> 7 in Process.vi).

**Load error code 1 - pylabview wrote a type descriptor past 0x7FFF bytes with a 2-byte size.** A
pure extract + rebuild of the untouched original, no step of ours in between, already failed: the
layout's fit-view rebuild only exposed it. A block dump named the bytes: NI TestStand's "TestStand
API Numeric Constants" enum (1291 labels, 39 kB) is written by LabVIEW with the 4-byte form of the
size field (`80 00 9A 17`), upstream wrote `9A 13`, the reader took the high bit for the 4-byte
flag, and every later descriptor of VCTP came back empty ("TypeDesc 31 type 0x00 data size 0").
LabVIEW's rule, read off its own save: a main-list descriptor's 4-byte value is its whole length (2
more than the 2-byte value), a NESTED one's 4 more. `patches.json` `td-size-4byte-main`,
`-nested` and `-bin` write it so; the rebuilt VCTP is then byte-identical to LabVIEW's, the password
block matches again, and the VI opens. The composer hit the same defect: `lvai_create_typedef` of a
1200-label enum failed on its carrier VI with load error code 1 until the patch.

**The load check.** Whatever the next defect is, a layout must not be the step that leaves a file
LabVIEW refuses. LabVIEW's save of the layout is copied aside before the pylabview steps (strip,
router, window view); when they changed the file, it is opened (`ExecStateTools.ReadAsync`).
Refused with a load error: LabVIEW's save goes back (`postLayoutUndone`, the layout kept without
those steps) and is opened in turn; refused again: the backup goes back, `ok: false`,
`errorKind: loadFailed`. A VI that opens BROKEN is not this check's business.

Tests: `PylabviewLargeTypeDescriptorTests` round-trips `Fixtures/large-typedesc/Large Enum.ctl` (a
1200-label typedef LabVIEW 2026 saved itself; its VCTP holds a main-list typedef, the enum nested in
it and a main-list enum, all past 0x7FFF) and demands a byte-identical VCTP; unpatched it differs.
The customer VIs that showed both defects are not in the repository.

### 7ah. Columns even out, the rail sits inside the tallest frame, terminal columns move as one, 2026-12-03

Measured against the hand-made layouts of 7af: the GUI library's Main.vi came out at 2949 x 1608
against NI's clean-up at 1705 x 934. Per frame, two causes stood out:

- **Tall columns.** By longest path every node an event frame only writes the panel with - a Local
  Variable, a Property Node - took the same column: seven of them stacked 285 px high in one frame,
  where the reference keeps such frames 40 to 173 px high. `Balance` moves a FREE node (a sink fed
  by the code, a source feeding it, or one wired to nothing but constants; never on the error chain,
  never a terminal or what feeds the right border) out of the tallest column into the lowest one
  within `BalanceReach` (1), a new last column included, while that lowers the tallest column. In
  frames only, and each frame is arranged both ways and keeps the lower (`LowerOf`): evened out
  in every frame, DQMH's event structure (NI clean-up fixture) came out 394 px high against 370,
  a node moved to a new column the rail then had to pass. Main.vi 4559k -> 4376k px2; all 167
  VIs 65474k -> 64088k, 166 -> 164 data-wire crossings (both with the rest of 7ah-7ak in place).
- **The rail across all frames.** Every frame's rail at one height made a structure as high as the
  highest code over a rail plus the deepest under one: 262 + 121 px in the event structure, 497 px
  against 242. The structure is now as high as its tallest frame, and the rail goes where the most
  frames meet it inside that; the others come as close as they can and their error wire bends once.
  Main.vi 4376k -> 4193k; on the DQMH fixture it changes nothing.
- **Terminal columns.** A column of terminals all wired to one node (12 references into an In Place
  Element's border nodes) moved one by one by 7af; the ones the node's input pitch had no room for
  went into a second column. They now move as one block, or stay - only where the node's inputs
  stand closer than the terminals can stack: everywhere, a login dialog's state machine crossed 6
  wires more.

### 7ai. The staircase, 2026-12-03

The user's decision of that day, after seeing the comparison: our layout may take the reference's
denser style, backward wires included. NI's clean-up keeps every frame of the message case about
500 px wide and puts what follows a wide structure UNDER it, a little right; our columns made the
same case 1026 px wide. `FoldWide` tries target widths from the widest frame down in `FoldStep`
(20) steps; each frame wider than the target is folded - its right part, at a cut no node straddles,
moved left onto an indent (`FoldIndent` 28) of the part before and down only as far as it must
(`FoldGap` 30) - up to three times; the target with the smallest structure area is kept where it
saves `FoldPenalty` percent (20). At 0 and 10 DQMH's Initialize frame ran a wire back and a case
selector lost its free run (`LayoutDqmhFrameworkTests`). DQMH Main (NI clean-up fixture): message
case 686 -> 558 px wide, top case 942 x 1119 -> 814 x 1083 (`LayoutStaircaseTests`). The GUI's
Main.vi 4193k -> 3919k px2. All 167 VIs: backward wires 115 -> 173 (the reference has 332).
Alone, without 7ah, the staircase changes nothing on that Main.vi.

### 7aj. A frame note never goes under its code, 2026-12-03

A frame note goes above the code or beside it at the frame's top, and rather makes the frame
taller (the user's decision of 2026-12-03). Until then `FitNotes` took the first free spot scanning
down and, short of room, grew a frame a few px where the note fitted UNDER its code (Stop
Module 2026-10-19): once the staircase narrowed DQMH Main's message case, Start Measurement's note
went beside its code 150 px down. Now every `Fit` is capped at the code's top, the "under the code"
fallback is gone, and when a frame's code moves down for another frame's notes, notes stay at the
frame's top. Main.vi with all of 7ah-7ak: 2650 x 1479 = 3919k px2 (NI's clean-up 1705 x 934,
1592k).

### 7ak. Sources and side parts on the top level, 2026-12-03

The GUI's Main.vi set side by side with NI's clean-up, top level only:

- **Sources.** Two static VI references feeding only the big case stood in the first column, and
  the compaction, finding no wire into them, slid them 740 px left of the case. A top-level node
  with no input wire at all that feeds the code (`IsTopSource`; not a constant, not a terminal)
  now takes the column before its earliest consumer, as an off-chain structure already did, and
  the compaction keeps it right of the column before its own. Main.vi: data-wire crossings 16 -> 9,
  area 3897k -> 3919k. A node fed only by HANGING constants is no source: counted as one, a Bundle By
  Name in four DQMH API VIs went down before their case and made each 57 px taller.
- **Side parts.** A part of the top level wired to nothing else - at most four nodes, no terminal,
  nothing on the error chain - moves as a whole to the columns where it adds the least width and
  still fits under the tallest column (`ShiftSideParts`). Main.vi's unwired 215 px disable
  structure went from the first columns to beside the last case, where NI's clean-up has it too,
  and a disable structure with the property node it feeds next to the registration call: 2712 ->
  2636 px wide.

On all 167 VIs only the two Main.vi change. What is left on the top level is the case itself:
1126 x 1418 against 880 x 904, its frames' insides (the event structure 466 px high against 242).

### 7al. Frames chosen together, parts closed up, wires given room, 2026-12-03

The user's review of a customer GUI's DQMH `Main.vi` against its hand-made original (1705 x 934;
7ak left it at 2636 px wide). Everything here is a rule of the engine, none names a VI.

- **Shapes are chosen for the whole diagram.** Every structure keeps a Pareto front of its shapes
  (frame variant x width x shared rail x height); a coordinate descent over those fronts takes the
  one that makes the TOP level cheapest, where cost is area x (1 + (10 x crossings + 30 x backward
  wires) / 1000). The diagram the search found is kept with the shapes it was made of: arranged
  once more, shapes left from rejected trials gave a larger one.
- **Beside a dominant structure the parts close up** (`CompactSides`), and so does every frame
  variant (`CompactX`). A gap keeps 8 px per extra wire it carries and is never wider than it was.
- **What is wired to nothing goes out of the way**: a group on the top level to the top beside the
  structure, a node in a frame to the column that stays lowest with it.
- **A feeder stands level with the tunnel it feeds**, its own exclusive feeders with it; a
  Register For Events node may leave the rail for that. Feeder and consumer of one wire share a row.
- **Merge Errors sits on the rail by its output**, and a handler the chain only ends in goes below.
- **Loops**: parallel loops in one column are equally wide, left edges aligned, and keep the order
  their author gave them (a DQMH Main has its event handling loop on top). A loop is not folded.
  i and the stop terminal stand in free bottom corners; the node that feeds only the stop terminal
  stands in the terminals' row.
- **A comment follows the node it stood at.**
- **A wire belongs to the constant whose corner it starts at**: of two constants stacked without a
  gap the lower one's wire starts on the upper one's bottom edge and was given to the upper one.
- **The fan router keeps 10 px off the node a vertical runs into**, where the gap has the room.

Measured, plan only, on the 167 hand-made VIs of that project: area 59 325k against their 67 757k,
156 crossings against 109, 219 backward wires against 332, no error. The Main.vi in LabVIEW:
2062 x 1240, 7 crossings and 3 backward wires on the top level against 9 and 2.

Not gained: height. The message case's height is its six tallest frames (454 px with their labels
against 371), the event structure's a plateau of frames around 240, and the process loop's its six
left tunnels. Pair moves in the descent (`DescendPairs`) and moving the code right for i
(`LoopPush`) gained nothing there and are off.

**16 of the 233 layout tests fail with this engine and are not yet looked at** - some expect what
a rule above changed on purpose (Merge Errors by its input), the others are open.
(Looked at on 2026-12-04, section 8d: eight defects fixed, three expectations updated, none open.)

Measured the same day: a node moved in the block-diagram heap alone (its `bounds`, no wire table
touched), rebuilt with pylabview, loads in LabVIEW 2026 with every wire still attached - LabVIEW
bends the stale wires to the new place. Extract 1.0 s, rebuild 1.9 s, against 4.4 s (median) and
12.6 s (mean) a VI for the scripted layout, of which planning is 3 %.

A case structure moved 40 px and made 30 px taller the same way (`bounds` and `contRect`) loads
too: what is inside moves with it - inner coordinates are relative to the structure - its tunnels
stay on its border, and every wire outside stays attached. Nothing is routed anew: a wire the
structure grew over runs through it. So positions and sizes can be written into the file; the
wires then need one routing pass, LabVIEW's Clean Up Wire or tables of our own.

### 7am. A fan-out wire keeps off the border of a structure it enters, 2026-12-04

The user's review of a freshly generated `Producer Consumer.vi`: the queue wire from Obtain Queue
into both While Loops ran up the loops' left borders with no gap. Read from the file: the tree was
LabVIEW's own (Clean Up Wire), a comb whose spine stood 3 px left of both loops with arms of 7 px
into the tunnels. `lvbd_tree_route` had left it alone, for two reasons: it replaces LabVIEW's tree
only where its own is cheaper by `GAIN`, and its clearance test (`free`, `MARGIN` 3 px) excepts
every box that holds one of the tree's ends - right for a subVI terminal, wrong for a tunnel,
which sits ON the border, so the whole structure counted as "the wire's own".

The rule (`STRUCT_CLEAR` 10 px, `beside`): a segment that runs ALONGSIDE a structure - a vertical
beside its left or right border, a horizontal over or under it - keeps 10 px off, the structure
holding an end included; only the arm that ends in the tunnel comes nearer. A structure is an
object with diagrams of its own. Where the tree the wire would otherwise get (ours, or LabVIEW's
kept) runs along a border, the cheapest free tree that does not replaces it - if it costs at most
`STRUCT_EXTRA` 60 px more. `LVBD_NO_STRUCT_CLEAR=1` switches the rule off.

The cap is from the first measurement. Without it 14 trees of the ATM project changed, and
`Find Account.vi` got worse: its Accounts wire, 3 px under the For Loop, had no free tree off the
border except one under the error rail, 108 px longer, crossing the rail twice. With the cap that
tree stays as it was.

Measured on `C:\Temp\ATM_DQMH_Cold_10` (82 VIs, file route, then loaded and saved by LabVIEW):

| | without the rule | with it |
|---|---|---|
| wire tables that differ | - | 10 of 2261, all fan-outs, in 9 VIs |
| `lvai_exec_state` | 82 executable | 82 executable |
| tables LabVIEW changed on load and save | 3 (the property node of 8h) | the same 3 |
| `Wiring insanity` events in LabVIEW's log | 0 | 0 |
| layout, 82 VIs | 9.3 s | 10.1 s |

`Producer Consumer.vi` generated again: the spine stands 49 px left of the loops (18 px east of
Obtain Queue), because the room between is taken by the error wire's own vertical and the `500`
constant; its arms cross the error wire. Executable, and a second run of the router leaves it.

Not done: the same rule for TWO-ended wires (`detours` in `lvbd_fan_route.py` has only the rule for
a frame's bottom border, 7u), and room made by the LAYOUT - the plan puts a structure's feeding
node so close that a spine has 60 px to choose from.

### 7an. Terminals by their node only in a complex diagram, 2026-12-10

**Symptom.** `UDP Session Loopback.vi` (generated for issue #197: one error chain of nine nodes,
no structure, code 880 px wide) came out with `message` top-middle, `session out` and `received`
in the middle of the diagram, their wires over the UDP Open nodes. The user: "Controls are
typically left and indicators typically right. When the diagram gets complex and a control or
indicator is used only locally by a few nodes, a place by them can make sense and reduce the VI's
complexity - not black and white." 7af moved a terminal whenever its data wires crossed NO MORE
than before, so in a simple chain every terminal more than `ControlReach` away walked to its node.

**Change.** `TerminalsNearTheirNodes` decides once per diagram whether it is COMPLEX: it holds a
structure, or its code is at least `TerminalLongReach` (1000 px) wide. There 7af stays as it was.
In a simple diagram a terminal leaves its edge only when the move saves at least
`TerminalSimpleGain` (2) crossings. First tried, and dropped:
- a move only for FEWER crossings everywhere: the UDP VI still moved two terminals (each saved one);
- complexity per terminal (a structure or 600 px between its edge and its node): ATM Update Panel
  went from 21 to 40 crossings, and the DQMH request VIs (Deposit, Withdraw, Verify Account, Get
  Balance, 2 000 px wide) moved half a group of terminals and crossed 2 wires where 7af crossed 0.

**Measured** offline, the engine's sources linked into a scratch console (no server, no LabVIEW),
both rules over the same raw dumps:

| | crossings 7af -> 7an | terminals inside the code's x-range |
|---|---|---|
| the 60 layout fixtures of the tests | 656 -> 658 | 56 -> 44 |
| the 82 VIs of `C:\Temp\ATM_DQMH_Cold_10` | 104 -> 103 | 60 -> 46 |

Every complex diagram is unchanged (LayoutCheck Main, ATM Deposit to File, the DQMH VIs, MP3
Synthesize). The UDP VI keeps every terminal at an edge and crosses 3 wires instead of 1 - the
price of the user's rule, taken on purpose. Tests:
`LayoutTerminalPlacementTests.A_simple_diagram_keeps_controls_left_and_indicators_right` (fixture
`udp-session-loopback-raw.txt`, the composer's output before any layout; fails under 7af) and
`LayoutTerminalGainMeasureTests` (fewer terminals inside, crossings up at most 1 %;
`LABVIEWMCP_LAYOUT_MEASURE` points it at another folder of `lvbd_file_dump.py` dumps).

## 8. The layout through the file, 2026-12-04

What 7al's last two paragraphs measured - a box moved in the heap loads - made a route of its
own: the diagram is READ from the VI file and the plan is WRITTEN into it, positions, sizes and
wire tables. LabVIEW takes no part in the layout, and no VI Server call is made.

| step | scripted route (the default) | file route |
|---|---|---|
| read | `lvbd_layout_dump` through VI Server | pylabview extract, `scripts/lvbd_file_dump.py` |
| plan | `DiagramLayout.Plan` | the same |
| apply | a generated helper VI moves every object | `scripts/lvbd_layout_write.py` patches the heap |
| wires | LabVIEW's Clean Up Wire, then our fan router | tables of our own, written with the positions |
| check | load in LabVIEW, verify step | the same load check, or none |

**It is opt-in by environment, and not a tool parameter yet.** Symptom that keeps it there: the
route writes wire tables LabVIEW never saw, and what was checked is that the 82 VIs of the ATM
test project load and render in LabVIEW 2026 after it - not that each is still executable
(`lvai_exec_state` over all of them is not run). Until that is measured the scripted route stays
the default. (Measured the same day, 8g: all 82 are executable, and LabVIEW repairs 72 wire
tables on load; 8h brought those to 3, and since 8i the route is a PARAMETER, `route: "file"`,
with the scripted route still the default.)

| variable | effect |
|---|---|
| `LABVIEWMCP_LAYOUT_READ=file` | the whole file route: read, write and wires from the file |
| `LABVIEWMCP_LAYOUT_CHECK=none` | no load check in LabVIEW after the write |
| `LABVIEWMCP_LAYOUT_APPLY=file` | the hybrid before it: read through VI Server, positions written into the file, checked by the verify step; a wire lost or an object far off puts the VI back and applies by script |
| `LABVIEWMCP_LAYOUT_SHARE=0` | one extract per step again (see 8e) |
| `LABVIEWMCP_LAYOUT_DUMPFILE=<file>` | the dump read from the file, kept |
| `LVBD_WRITE_KEEP=<folder>` | heap and plan of every VI written, kept (the test fixtures in `Fixtures/layout/file-route` came from it) |
| `LVBD_WIRE_DEBUG=1` | the writer says on stderr how each wire was drawn |
| `LVBD_CHANNELS=0`, `LVBD_UNSTACK=0` | the writer's two passes over all wires, off |
| `LO_SET="Name=value;..."` | any public switch of `DiagramLayout`, for a measurement |
| `LO_DBG=<file>` | the planner's trace appended to a file |

Everything was measured on the ATM test project (82 VIs, `Cold_10`), copied afresh before every
run. Last run of the day: 82 of 82 laid out, none failed, 9.5 s for the project with eight VIs in
parallel; planned area 79.7 % of the diagrams as they were; over 2261 wires 15 run backwards, 38
pairs lie on each other for 14 px or more, 14 run through a node and 13 through a structure
(`wire_audit`, the same script before and after).

### 8a. Reading the diagram from the file

`lvbd_file_dump.py <name>_BDHb.xml` answers the `D|`, `O|` and `W|` lines `DiagramModel.Parse`
reads, from the block-diagram heap; its header lists what the heap says and how it is read. Two
things are not in that heap and are taken from beside it:

- a terminal's NAME and DIRECTION come from the front-panel heap (`<name>_FPHb.xml`) and the type
  table (`<name>.xml`). Measured: with the block-diagram heap alone the four indicators of
  `Verify Account In File.vi` were read as sources, and the plan put controls and indicators into
  one column at the left edge.
- a primitive's own terminal names (x, y, reference) cannot be derived and stay empty; an error
  cluster is named by its direction, a bundler's cluster input by its role, because the engine
  asks for those.

Test: `LayoutFileRouteRulesTests.The_file_dump_answers_the_lines_the_engine_reads`, against the
extract in `Fixtures/layout/file-route/verify-account-in-file-extract`.

### 8b. Writing the plan into the heap

`lvbd_layout_write.py <BDHb.xml> <plan.json> [--check]` walks plan and heap side by side - a
diagram's `zPlaneList` is All Objects[] in the same order - and pairs every object by position
before it writes anything; one object without a partner, and nothing is written. The heap is
patched as TEXT, line by line, so only rectangles and wire tables change: written back through
ElementTree a CDATA string came out escaped.

- **A cluster constant's pane moves with the constant.** Symptom (the user's review): every
  cluster constant came out EMPTY. The pane keeps the constant's absolute place, negated:
  `docBounds` is (-top, -left, -top, -left) of the constant's bounds, `origin` and `minPaneSize`
  stand at a fixed offset from (-left, -top), every element's bounds at a fixed offset from
  `docBounds`. The constant had moved and the pane had not, so LabVIEW drew the elements where
  the constant had been.
- **Wires get tables of their own** where their ends moved against each other: the plain shapes
  of the fan router (straight, one vertical, two), `scripts/lvbd_maze.py` (A* over the lines 4 px
  off every object) round what stands between, and for a wire that runs backwards a lane under
  both nodes. A wire none of them can draw keeps its table, and LabVIEW bends it on load.
- **The vertical of a wire that passes a node stands in the middle of the gap** between the two
  nodes, not 6 px beside the one it passes (the user's review). Where the centred vertical would
  lie on another wire it is taken back to the earliest turn.
- **A wire keeps 6 px more off a structure's border than off a node**: 3 px beside a loop it read
  as part of the border.
- **Channels**: the wires that turn in one gap are spread over its columns, 10 px apart where
  the gap has the room; a gap that gives less than 5 px a column is left to the single-wire
  router. The planner keeps that room (`ChannelPitch`, 8c).
- **No wire is left lying on another** (`unstack`): two parallel runs closer than 2 px over 6 px
  or more are drawn again, 6 px apart, else 3.

Tests: `LayoutWriteTests` runs `tests/LabVIEWMCP.Tests/Python/test_layout_write.py` against the
real heaps and plans of the ATM main VI and of `Verify Account In File.vi`.

### 8c. The planner rules of the day

Each from the user's review of the ATM project laid out through the file; all of them act on the
scripted route too.

- **A wide frame stays in one row** (`FoldFrames` 0; 7ai had it fold into a staircase): off
  after the review of the project. `Fold` and the staircase tests stay, behind the switch.
- **A wire back costs 100 per mille of the area** (`BackEach`, 30 before): over 168 diagrams 27
  fewer wires run backwards for 1.7 % more area.
- **A lane for the wire that passes a structure** (`BypassLane`, 16 px): a wire from a node left
  of a structure to one right of it, with the structure between their rows, had no way under it
  inside a frame and went over the top through its label. The Stop Module case of 7ae is 526 px
  high with it, 510 without.
- **Room for the channels** (`ChannelPitch`, 8 px a wire): a gap keeps room for the wires that
  turn in it beyond the second.
- **A node that only ends a row goes below it** (`SinkBelow`), **a free note to the top**
  (`FreeNotesTop`), **a flat sequence has a rail** (`BorderRail`: the dump lists no tunnels for
  it, it stood over the rail and `error in` and `error out` alone on it).
- **What is wired to a wall of structures keeps the room its wires turn in** (`StructureGap`):
  8 px for every wire beyond the first, never more than the gap it had. Init Session stood 10 px
  before the two loops of the ATM's main VI and seven wires went round it in that strip; 42 px now.
- **The control references of the top diagram stand in one column at its left edge**
  (`RefsLeft`), each at its height or the nearest free one.
- **A constant far from the one node it feeds goes just before it, level with its input**
  (`LevelConstants`): the Queue Element constant stood 110 px left of and 120 px under its Obtain
  Queue.
- **A node with no inputs that feeds one node stands level with the input it feeds, asked again
  at the end** (`LevelSources`): Start Module stood 16 px under Init Session's row and its error
  wire kept a step.
- **Two input terminals in a column change places where the lower one's wire is shut in**
  (`TerminalOrder`): Account Number stood level with Read File, which takes Accounts File; its
  wire went under the node and across the error wire twice. The crossing count does not see a
  node in the way.

Tests: `LayoutFileRouteRulesTests`, `LayoutStaircaseTests.By_default_a_wide_frame_stays_in_one_row`.

### 8d. The 16 red tests of 7al

7al said "16 of the 233 layout tests fail with this engine and are not yet looked at". Looked at
on 2026-12-04, switch by switch (`LO_SET`). All layout tests pass now; what each was:

Defects of the engine, fixed:

- A comment moved with its node landed ON another node: it now tries the shift of the next
  nearest nodes, then stays (`CompactX`).
- A gap closed up kept no room for the wires that cross it (`CompactX`, `CompactSides`): lanes
  for the crossing wires, and constants hung left of a consumer limit the push.
- Merge Errors on the rail left the indicator it feeds a step away: the terminal goes to the
  output's height (`StraightErrors`).
- A node fed by nothing stood far from its consumer after the pair rule moved that: a second
  pass sets it one column gap before it (`StraightFeeders`).
- **Compaction beside the dominant structure is taken only where it compacts.** With the code in
  one row beside a small structure it pulled the row apart: Update Panel 1347 px wide for 1217,
  25 crossings on 25 wires.
- **A note that stood nearest a constant is a free note** for the follow rule too, as it is for
  the note rules of 7ac: the producer note of Cold_10's main VI was taken from the top back to a
  control reference.
- **A width only a note asks for has to earn it**: the joint choice of 7al keeps it as a
  candidate where no code's width will do, or where it makes the structure 16 px lower than the
  code's widths do. DQMH Main's event structure was 93 px wider than every frame's code to be
  6 px lower (7ac had fixed that once); the six-line label of 7ae saves 33 px in one line and
  stays.
- **The Event Data Node counts as low when it stands in the lower half of the STRUCTURE**, not
  of the ports' range: a border that needed room for its ports starts that range 58 px down, the
  ATM's data node at 123 was one pixel into the upper half, and two ports went behind it (7k).

Expectations that a rule changed on purpose, updated with the date in the test:

- the top level ends in a COLUMN with `error out`, not in the terminal alone (rows beside the
  dominant structure, 7al);
- a frame no wider than its code has its string constant under the Bundle, not beside it - the
  review of 2026-10-19 asked that it is not OVER the Bundle, which holds;
- the staircase tests switch `FoldFrames` on themselves.

### 8e. Where the time goes

The project in 28.6 s at first, 9.5 s at the end, all without LabVIEW:

- **One extract a VI.** Read, write and wire steps each extracted the VI; they share one extract
  now and the rebuild is done once, at the end (13.4 to 14.9 s).
- **pylabview's XML fast paths** (`tools/pylabview/patches/patches.json`, `xml-fast-path-*`):
  upstream ran every text of a heap through one `str.replace` per control character. A text with
  nothing to escape is returned as it is, tested with one regular expression. Rebuild 2.0 to
  0.7 s a VI, extract 1.0 to 0.5 s. Test: `LvxmlFastPathTests`, every text through the patched
  function and through upstream's loop.
- **Eight interpreters** (`PythonWorkers.MaxWorkers`, 4 before): with `parallel: 8` a ninth
  caller waits, where the fifth did - 13.4 s against 9.9 s.

### 8f. Open

- Executability after the file route: measured, 8g. The wire tables LabVIEW repairs on load:
  narrowed to five kinds of terminal and fixed in 8h (33 -> 3); a property node LabVIEW resizes
  on load is what is left.
- The shared extract with its deferred rebuild, and the retry of a wire that came out backwards,
  have no unit test: both need a real VI rebuilt through pylabview.
- 4 wires of the project could not be placed by the audit, 27 still run through an object.

### 8g. Executable after the file route - and LabVIEW repairs wire tables on load, 2026-12-04

The measurement 8 and 8f asked for. `C:\Temp\ATM_DQMH_Cold_10` (82 VIs) copied afresh for every
arm, to a path LabVIEW had not seen (7d's rule); the server driven by `scripts/mcp_drive.py` with
the variables set, `lvai_layout_diagrams` over the folder with `parallel: 8`, then
`lvai_exec_state` over all 82 (LabVIEW 2026 Q3 32-bit, pylabview backend).

| arm | layout | `lvai_exec_state` afterwards |
|---|---|---|
| a: untouched copy | none | 82 of 82 executable |
| b: `LABVIEWMCP_LAYOUT_READ=file`, verify and load check on | 82 laid out, 0 failed, 149.5 s | 82 of 82 executable |
| c: the same plus `LABVIEWMCP_LAYOUT_CHECK=none` | 82 laid out, 0 failed, 8.8 s | 82 of 82 executable |
| d: as c, with NO LabVIEW process running during the layout; LabVIEW started afterwards | 82 laid out, 0 failed, 9.7 s | 82 of 82 executable |

All 82 files of c differ from the originals, so the VIs judged are the ones the route wrote. In b
the batch answered `ok: false` with `landedOff: 289` and no failed VI: the verify step compares
the plan with a dump LabVIEW makes after loading, and counts what differs.

**So no VI of the test project is broken by the file route.** That was the reason 8 gave for
keeping it behind the environment variable.

**But LabVIEW repairs wire tables the route wrote, and says nothing in any answer.** Arm d ran in
a LabVIEW session of its own, so NI's log (`%TEMP%\LabVIEW_32_..._cur.txt`) holds that arm alone:

| `Wiring insanity found and fixed in WireTable::SanityCheck()` | events |
|---|---|
| `Wiretable nxt field disagreed with the joint coordinates` | 38 |
| `No interm joint matches terminal, someone probably forgot to stretch` | 17 |
| `No terminal matches interm joint, probably mis-stretched` | 17 |
| all | 72, on 28 distinct UIDs |

Arm a logged none (the first such event of that session came 3 s after arm b's layout began).
Arm b's count is a floor: the log holds 100 DWarn events, and it was full 45 s into the 150 s run
(96 of the 100 were these, on 18 distinct UIDs). Which VIs: the log's `Loading:` line before 53 of
arm d's 72 names the main VI, `Automatic Teller Machine (ATM).vi`, and 7d found those lines
unreliable for exactly that question - not settled. Not measured either: what the repaired wires
look like, and whether a repaired VI differs once LabVIEW saves it (7d's better test - load, save,
compare the tables).

7d measured 0 such events for the TREE pass alone on files LabVIEW had saved. The file route
writes every table for positions LabVIEW never computed, which is the difference; which of its
writers (plain shapes, `lvbd_maze.py`, channels, unstack) produces the three kinds above was the
next thing to find - 8h: none of them, the ends are.

**Where that leaves the route:** executability no longer stands between it and a parameter of
`lvai_layout_diagram(s)`; the repairs do, because a wire LabVIEW redraws is not the wire the
plan chose, and the DWarn events fill the log that `labviewHealth` reads.

### 8h. Which wires LabVIEW repairs, and why - the ends, not the writers, 2026-12-04

8g's question answered with 7d's better test. Arm d's copy (laid out by the file route, no check)
was loaded and SAVED by LabVIEW - one `lvai_set_vi_descriptions` over all 82 VIs, 33 s - and every
signal's `compressedWireTable` compared three ways: the original, as the route wrote it, as
LabVIEW saved it. The log does not serve for this: its `UID` is not the signal's uid in the file
(matching them found nothing), and its `Loading:` line names the wrong VI.

| tables | LabVIEW kept byte for byte | LabVIEW changed |
|---|---|---|
| 1551 the route wrote (1391 two-ended, 160 trees) | 1529 | 22 (13 two-ended, 9 trees) |
| 710 the route left as they were | 699 | 11 (7 two-ended, 4 trees) |

33 wires in 23 of the 82 VIs. **No writer is the culprit**: each kept heap and plan
(`LVBD_WRITE_KEEP`) was run through `lvbd_layout_write.py` again with `LVBD_WIRE_DEBUG=1`, and
the 22 spread over every one of them - 5 `tree: maze`, 2 plain trees, 2 unstack, 5 two-ended from
the post pass (`lvbd_fan_route.py`), 3 writer-then-post-pass, 5 plain two-ended. The
`LVBD_CHANNELS=0`/`LVBD_UNSTACK=0` bisection 8g proposed would have found nothing.

**What the 33 share is an END in the wrong place.** Each table is well formed and LabVIEW's own
differs in where an end sits (trees: `wire_tree.walk`; two-ended: the offset across the last
segment). By the terminal that was off:

| wires | terminal | what the model says | what LabVIEW saved |
|---|---|---|---|
| 11 | Bundle By Name's cluster input, the `nmxDCO` 8 px WIDE (the named elements are 16) | the rectangle's centre, flagged EXACT | 8 px LEFT of it (5 maze trees, all `(0, -8)`); from a constant above it LabVIEW ends the wire vertically (6 two-ended, 3 segments instead of 4) |
| 11 | a flat sequence's tunnel (`sequenceFrame/seqTun`), and one generic `0204` | `Geometry` puts it hundreds of px off (-837 to +837), so the route LEAVES the table - while the layout moved its ends | redrawn; all 11 are the "left as they were" row, 10 of them in the four DQMH request VIs and the two `Destroy ... Events` |
| 3 | array constant 80 px tall (`indArr`) | 11 px below its top (`CONST_FROM_TOP`, measured on 23 and 33 px) | 29 px lower: its vertical centre |
| 3 | numeric, boolean and string constants taller than one line (45, 30, 32 px - a visible label or several lines) | the rectangle's vertical centre | 14 and 8 px lower; the third redrawn to end vertically |
| 3 | property node items in `Test Set Controls Disabled.vi` | the items where the heap has them | LabVIEW RESIZED the node on load: items 24 and 33 px left, a control-reference constant 8 px narrower - the one case where the object moved, not the estimate |
| 2 | `prim 1426` output into `prim 1420` (main VI and its test copy) | not exact | 7 px higher |

A typedef constant feeding that cluster input has no source model either (`const:typeDef`, the
centre): read back from the six saved tables its output is 19 px from the LEFT of a 64 px wide
(enum) constant and 19 px from the RIGHT of a 67 or 74 px wide one.

**The same model against all 2469 wire ends LabVIEW saved** (every signal of the 82 saved heaps):
2414 agree, 55 differ, and the 55 are these kinds and no other - seqTun 24, the 8 px `nmxDCO` 19,
`prim 1426/0 -> 1420/0` 4, tall constants 7, one `prim 1999/0 -> aIndx` 3 px. The list is closed
for this project.

**Fixed the same day, in `wire_route.py`** - every writer asks it, so no writer changed:

- `Geometry.rect` adds the flat sequence's top-left to its frame's tunnels;
- the terminal that SHARES Bundle By Name's 8 px DCO (the cluster input) is 8 px left of it;
- a constant's output is on the row of its VALUE part where the heap names one (`_value_box`:
  part 9 of a numeric, string or array, part 21 of a boolean - whose x is that part's centre too,
  1 px left of the old `r - 8` under a label), and a typedef constant's is the middle of the
  control inside it (part 8000 and up);
- `hotpoints.json` gets `1426/0` (4 wires). It was written as `[7, 0]`, x not measured; it is `[7, 7]`
  (2026-12-22, 8z "No wire on another").

Against the same 82 saved heaps the model then misses 1 end of 2475, the `prim 1999/0 -> aIndx`
wire: one sample, 3 px, and it does not say which end - left alone.

Measured again on a fresh copy, LabVIEW not running during the layout (arm d's conditions):

| | before | after |
|---|---|---|
| layout, 82 VIs | 9.7 s | 9.2 s |
| `lvai_exec_state` | 82 of 82 executable | 82 of 82 executable |
| tables the route wrote / left | 1551 / 710 | 1562 / 699 - the sequence tunnels are routed now |
| tables LabVIEW changed on load and save | 33 in 23 VIs | 3 in 1 VI |
| `Wiring insanity` events in NI's log | 72 | 0 |

The 3 are the property node of `Test Set Controls Disabled.vi`, which LabVIEW resizes on load;
it logs nothing for them. `test_hotpoints_saved.py` holds the model to six of the saved VIs
(Fixtures/layout/hotpoints) and fails on all six without the fix.

Not done: the property node's size as LabVIEW computes it. The same measurement on a second
project: 8i.

### 8i. `route: "file"` - the file route as a parameter, and a second project, 2026-12-04

`lvai_layout_diagram` and `lvai_layout_diagrams` take `route`: `"labview"` (when omitted) is the
scripted route, `"file"` the file route of this section; anything else is refused as
`badArguments`. The answer names the route taken (`route`). `LABVIEWMCP_LAYOUT_READ=file` still
switches a whole server to it. The DEFAULT is unchanged: the `cleanUpDiagram` step of every
generating tool still goes through LabVIEW.

**`verify` on the file route is the LOAD CHECK alone.** The dump LabVIEW makes after loading,
compared with the plan, is not run there: it cost 150 s over 82 VIs against 9 and counted 289
objects "off" that LabVIEW itself had moved on load (8g, arm b - which this changes: with the
variable and verify on, that dump ran until today). The load check opens the written file in a
RUNNING LabVIEW and puts the VI back as it was when LabVIEW refuses it (`errorKind: loadFailed`;
the file route has no save of LabVIEW's to fall back on, so 7ag's middle step is left out).
LabVIEW is never STARTED for it, and `loadCheck` says what happened:

| `loadCheck` | |
|---|---|
| `loaded` | LabVIEW opened the file |
| `notRun: LabVIEW is not running` | `verify` was on, no LabVIEW to ask - the file is unchecked |
| `notAsked` | `verify: false` (or `LABVIEWMCP_LAYOUT_CHECK=none`) |
| `refused` | LabVIEW could not load it; the VI was restored |

Measured through the parameter, `parallel: 8`, each on a fresh copy:

| project | `verify` | LabVIEW | wall | `loadCheck` |
|---|---|---|---|---|
| ATM, 82 VIs | true | running | 52.5 s | 82 `loaded` |
| Actor Framework build (`C:\Temp\ActorFW_first`), 182 VIs | true | not running | 7.1 s | 182 `notRun` |
| the same | false | not running | 7.4 s | 182 `notAsked` |

**The second project 8h asked for** - classes, actors, messages, no DQMH. Laid out with no
LabVIEW running, then loaded in a LabVIEW session of its own:

| | first run | after the path constant below |
|---|---|---|
| `lvai_exec_state` (untouched copy: 182 of 182) | 182 of 182 executable | 182 of 182 executable |
| tables the route wrote, kept by LabVIEW on load and save | 1368 of 1368 | 1373 of 1373 |
| tables the route left, changed by LabVIEW | 4 of 796 | 0 of 791 |
| `Wiring insanity` events in NI's log | not separated from the untouched copy's | 0 |

The 4 were one kind 8h's project did not have: a PATH constant with its label to the LEFT of the
value (`Log Path`, 257 px wide). The model put its output 10 px from the right edge
(`CONST_FROM_RIGHT`, calibrated on a constant the composer wrote), LabVIEW has it in the middle of
the value box - 95 and 89 px apart - so the route found no route and left the tables, while the
layout moved the ends. `stdPath` now takes the value box's centre like a numeric or string
(`wire_route.Hotpoints.of`); `test_hotpoints_saved.py` holds it with `Increment.vi` of that build.

Seen and left: LabVIEW's own tables enter Bundle's cluster input from a class constant
(`udClassDDO -> mux/mxDCO`) 8 px left of the model in 14 of 16 wires, the same offset as Bundle
By Name's in 8h. The route's tables into those terminals were all kept, so nothing is repaired
there today; it is a wire LabVIEW would draw differently, not one it corrects.

Not done: the file route as the DEFAULT, and with it the `cleanUpDiagram` step of the generating
tools. What stands between: measured in 8j.

### 8j. What stands between the file route and the default: four measurements, 2026-12-04

Asked before switching the default: the generating tools' own layout step, a VI with compiled
code, a project with a pinned save version, and a VI LabVIEW holds in memory. Each in a LabVIEW
session of its own, the server driven by `scripts/mcp_drive.py`.

**1. The `cleanUpDiagram` step of `lvai_generate_vi` - clean, and three times as fast.** The 14
skeletons of `scripts/aixml-skeletons` (the two Web Browser ones left out) generated twice, the
second time with `LABVIEWMCP_LAYOUT_READ=file`, which is what puts that step on the file route:

| | scripted step | file step |
|---|---|---|
| `ok`, every step | 14 of 14 | 14 of 14 |
| `lvai_exec_state` at the end | 14 executable | 14 executable |
| generate, 14 VIs | 167.8 s (115.9 s without the first, which warms the helpers) | 46.2 s (38.4 s) |
| `Wiring insanity` events | not counted | 0 |

The step sits between LabVIEW's saves - `tidyConstants` and `cleanUpPanel` before it, the icon
after it - and that order holds: the outline of the FINAL file, read from the file, is the same in
both arms for 8 VIs, differs by 2 to 8 px of height in 5, and in one by 41 px of width and 34 of
height (`string-command-queue`, 1070 x 233 against 1029 x 267). So the icon's save did not write an older diagram
back: those steps release the VI before the file is rewritten.

**2. A VI with compiled code - executable, the compiled code kept.** NI's example
`examples\Astemes\LUnit Test Inheritance`, 18 VIs, every one with a `VICD` block: 18 laid out in
1.2 s, 18 `loaded`, 18 of 18 executable before and after, and all 18 still carry `VICD`. Not
run: the VIs themselves. A layout changes no data flow, so the compiled code is not stale in the
sense of `docs/pylabview-stale-compiled-code.md` - but that is an argument, not a measurement, and
the scripted route skips its own pylabview rewrite on such a VI (`routeFans`).

**3. A pinned save version - kept.** `C:\Temp\DosingLine`, pinned to 20.0, 5 VIs saved as 20.0:

| route | files afterwards | `saveVersionCheck` | wall |
|---|---|---|---|
| `"file"` | 20.0, all 5 | none | 8.0 s |
| `"labview"` | 26.3, all 5 | warns, all 5 | 35.8 s |

Both 5 of 5 executable. (The warning's text says the files "were that new before the call
already"; they were 20.0 - read with pylabview before and after. The wording is wrong there.)

**4. A VI LabVIEW HOLDS IN MEMORY LOSES THE LAYOUT, IN SILENCE.** `Deposit To File.vi`, opened with
`lvai_open_file`, then laid out with `route: "file"`:

| step | the file's outline | |
|---|---|---|
| before | 774 x 182 | |
| after the file layout | 765 x 218 | `ok: true`, `loadCheck: "loaded"` |
| after LabVIEW saved the VI (`lvai_set_vi_descriptions`) | 774 x 182 | `ok: true` |

LabVIEW never read the rewritten file: it went on with the copy it held, answered the load check
from that copy, and its next save wrote the old diagram over the layout. No answer says so.
The scripted route does not have this - it moves the objects of the loaded VI.

**So:** 1 to 3 speak for the default, 4 against it as it stands. A file layout of a VI that is in
LabVIEW's memory must be refused or sent down the scripted route, and `loadCheck` must not say
`loaded` for a VI LabVIEW already had. The same holds for every tool that lays out after
scripting into a VI of an open project (`lvai_dqmh_place_handler`, the AF hooks, graft, swap):
there the VI is in memory by construction, and those stay on the scripted route.

### 8k. The file route asks LabVIEW what it holds, 2026-12-04

The defect of 8j.4, closed. Before a file is written, the route reads which VIs LabVIEW holds -
the listing `lvai_vis_in_memory` uses, main instance and the active project's, by path
(`StaleInMemoryGuard.ReadingAsync`). A batch reads once, before its first file.

| who chose the file route | the VI is held | LabVIEW did not answer in 20 s |
|---|---|---|
| the caller, `route: "file"` | refused, `viInMemory`, nothing written | laid out, `memoryCheck: "notRead"` in the answer |
| the environment (`LABVIEWMCP_LAYOUT_READ=file`: the generating tools' own step) | laid out on the scripted route, `fileRouteSkipped: "viInMemory"` | scripted route, `fileRouteSkipped: "memoryNotRead"` |

No LabVIEW running is a reading: nothing is held, nothing is asked. A caller who names the route
gets no silent switch, because the scripted route saves through LabVIEW and would write the running
version into a pinned project (8j.3). The generate step never refuses and never waits longer than
those 20 s: it steps aside.

Measured, the build driven by `scripts/mcp_drive.py`:

| case | answer | wall |
|---|---|---|
| `Deposit To File.vi` open on its own, `route: "file"` | `viInMemory`, `context: main`; the file as it was (774 x 182) | 0.2 s |
| ATM project open, `Withdraw From File.vi` opened through it, `route: "file"` | `viInMemory`, `context: project` | 0.8 s |
| the whole folder with that project open, 82 VIs | 78 laid out and `loaded`; 4 `viInMemory` - the VI and the three it calls | 20.8 s |
| the same after `lvai_close_active_project` | 82 of 82 | 32.4 s |
| the open VI, file route by environment | `route: "labview"`, `fileRouteSkipped: "viInMemory"`, laid out (765 x 218 in the file) | 1.6 s |
| 14 skeletons generated, file step by environment | 14 of 14 `ok` and executable, no step skipped the file route | 25.9 s |

The reading itself is the 0.2 s of the first row. Not covered: a VI LabVIEW loads BETWEEN the
reading and the write, and a reading that fails on an asked route - the answer then says
`memoryCheck: "notRead"` and `loadCheck` cannot vouch for the file.

### 8l. The file route is the default, 2026-12-05

8j left one measurement standing against the default, a held VI losing its layout in silence; 8k
closed it. So an omitted `route` (or `"auto"`) is now the file route that steps aside: a VI LabVIEW
holds, or a reading that did not answer in 20 s, goes to LabVIEW's route, and `fileRouteSkipped`
says why. Until that day an omitted route was LabVIEW's. `route: "file"` still refuses a held VI
(`viInMemory`), and `route: "labview"` is LabVIEW's. `LABVIEWMCP_LAYOUT_READ=labview` on the server
puts the old default back.

The callers:

| caller | route |
|---|---|
| `lvai_layout_diagram(s)`, route omitted | auto |
| `lvai_generate_vi`'s `cleanUpDiagram` | auto |
| the same for a VI kept for an OLDER LabVIEW, on pylabview | `"file"` - it was SKIPPED until that day (`savingStepsSkipped`), now laid out in the pinned version |
| a tool that scripted into the loaded VI (place_handler, AF hooks, graft, swap, bind references, dynamic events, class methods, LUnit) | `"labview"`: the VI is in memory by construction (8j) |

Measured with the build driven by `scripts/mcp_drive.py`, LabVIEW 2026 running, on copies of the
typedef probe:

| case | answer |
|---|---|
| `lvai_layout_diagram`, route omitted, VI not loaded | `route: "file"`, `loadCheck: "loaded"`, 0.4 s |
| the same VI opened with `lvai_open_file` first | `route: "labview"`, `fileRouteSkipped: "viInMemory"`, laid out |
| `lvai_generate_vi` | `cleanUpDiagram` `route: "file"`, executable |
| `lvai_generate_vi` into a project pinned to 20.0 | `cleanUpDiagram` `route: "file"`, only `cleanUpPanel` skipped, the VI a 20.0 file with its TDCC links, no `saveVersionCheck`, executable |

Not covered: a VI LabVIEW loads between the reading and the write (8k).

### 8m. A fan-out with a placeholder table is planned from the estimates, 2026-12-07

Symptom, in issue #177's demo caller (`C:\Temp\LVMCP_177Demo`): a Child class constant feeds a
second Compute and a Describe. After `lvai_generate_vi` its wire ran straight THROUGH the first
Compute, which is called on a Base and does not take the Child, so the diagram read as
Base -> Compute -> Compute -> Describe. The VI was executable and computed right.

Cause: the composer gives a fan-out its own tree only when it knows every end's hotpoint EXACTLY
(`wire_route.route_heap`). A class constant (`const:udClassDDO`) is an estimate, so the composer kept
the harvested placeholder for three ends, `0200087F`, which `wire_tree.walk` cannot read. The writer
needed a readable table to match the ends, kept the placeholder ("tree: table not read"), and LabVIEW
drew its own route on load.

Now `rewire` plans such a wire from the estimated hotpoints, as it already did for two-ended wires,
when the table cannot be walked and exactly one end drives the wire (`source_end`: bit 0 of the
DCO's objFlags, or a constant). A readable table whose ends do not match is handled as before. The
estimate was checked against LabVIEW: after LabVIEW's own layout, its table for the same wire walks
to the same two sinks, (77, 58) and (77, 122), from the constant's estimated hotpoint (64, 182).
Test: `test_a_fan_out_with_a_placeholder_table_gets_a_tree_of_its_own`, on the real heap and plan
(`Fixtures/layout/file-route/class-constant-fan-out`); it fails with the writer as it was.

Since 2026-12-17 the composer's placeholder for three ends is a comb, not `0200087F`
(`wire_tree.generic`, `docs/in-place-edits.md` section 14d). A comb CAN be walked, so the writer
would have matched its ends against the terminals, failed, and kept it - this section's symptom
again. It is recognised by its bytes (`wire_tree.is_generic`) and planned from the estimates; so are
the fan-outs of 10, 11, 12 and 14 or more ends, which had the same comb before and were kept until
then. Test: `test_the_composers_comb_is_a_placeholder_too`, which failed without the recognition.

### 8n. `laidOut` at the top of every answer that wrote a VI, 2026-12-08

A user sent a generated diagram that had none of our layout: every constant in one column at the
left edge, far from what it feeds, a vertical bundle of wires beside it, an error wire running
back to the left, wires stacked on one another, comparison nodes sitting on through-wires, a For
Loop much larger than its contents. The constants' labels were hidden and the arrays sized, so
the composer had written it (the constant tidy is the composer's since 2026-12-04) - and nothing
after it had laid the diagram out. The VI itself was not at hand; how it was made is not known.

What lets that happen without a word, read from the code:

- `lvai_convert_aixml_to_vi` called by the client composes and writes, and lays out nothing - the
  composer's own placement is the column of constants;
- `cleanUpDiagram: false` or `measureDiagram: false` (meant for helpers and carriers) skip the step;
- a FAILED layout puts the VI back as generated and keeps `ok` true; the failure is the
  `cleanUpDiagram` step's `note`, and a compacted answer keeps only failed steps' bodies;
- `openVI` skips the clean-ups.

A model with little context reads `ok` and stops. So every answer that wrote a VI now carries
`laidOut` at the top level, and `false` comes with `notLaidOut` `{reason, note}`:

| reason | when |
|---|---|
| `layoutFailed` | the `cleanUpDiagram` step ran and did not finish (the VI is as generated) - since 2026-12-16 also when it THREW: a pylabview script past its 45 s ended the whole call as `TimeoutException`, `written: false`, over a written VI (issue #243) |
| `notAsked` | `cleanUpDiagram`/`measureDiagram` false - right for a helper, wrong for a deliverable |
| `skipped` | asked for, but no step ran (read `savingStepsSkipped`) |
| `openVI` | `openVI` skips the clean-ups |
| `dqmhMain` | a DQMH Main.vi, left as Delacor drew it on purpose |
| `endedEarlier` | the call failed at a step before the layout, which the note names: fix that and generate again (before 2026-12-25 this said `skipped`) |
| `convertOnly` | the client's own `lvai_convert_aixml_to_vi`; the server's tools that convert inside a pipeline are not marked |

Report-only: `ok` is never changed. Both VI agents read it and lay out a deliverable that is not
laid out. Tests: `LayoutVerdictTests`.

### 8o. Feeders in the order of the inputs they feed, 2026-12-08

The user's review of the ATM main VI of `C:\Temp\ATM_PC_Cold_3`, as our layout left it: nine
`To More Generic Class` casts feed a nine-input `Bundle By Name`, and they stood in the order they
had been made. The User Input reference at the BOTTOM fed the two TOP inputs, and its wires ran up
across all the others.

`InPinOrder` runs after the layering and before `ReferencesLeft`. It looks at every node with three
or more inputs on its LEFT edge, each fed by its own node that stands left of it. A bundle's
`input cluster`, on the right, and a top-entered terminal are not counted.

1. The feeders trade their places in the order of the pins they feed. Each keeps its X, and the
   gaps stay as they were.
2. The sources of those feeders trade heights too. A source is something with nothing wired into
   it that feeds only feeders: references, constants. They sort by the mean height of the inputs
   they feed. If trading lays one onto another, they stack from the first top instead. A constant
   that enters SEVERAL feeders from the top stays where it is: the Control class constant, into
   seven casts.

The result is kept only when nothing lies on anything and fewer data wires cross, counted as
straight segments. The ATM's count:

| what moved | crossings |
|---|---|
| nothing | 15 |
| only the feeders | 45 |
| the feeders and their sources | 8 |

Moving the feeders alone made it worse. The references kept the old order, and the User Input
reference feeds TWO casts. Until a source feeding several feeders was allowed to move, it stayed
at the bottom.

A cast fed from the top by the shared class constant still crosses that constant's wires; that is
left. Switch: `DiagramLayout.PinOrder`. Tests: `PinOrderTests` on the dumps
`atm3-main-casts-original.txt` and `-ours.txt`.

### 8p. No wire keeps a step it does not need, 2026-12-08

The user's review of the same ATM project, after 8o: the wires still had "unnecessary steps", in
the main VI and in the subVIs. The casts stood level neither with the references feeding them nor
with the bundle pins they feed, so both wires stepped.

`Straighten` is the last pass, on the top diagram and in every frame. Each node is offered the
heights that would make one of its wires straight. It takes the one that straightens the most of
its wires, if that is more wires than it bends. Ties go to the shorter move. A move is kept only
when all of these hold:

- the node SLIDES there through free diagram, the stacking gap kept. It passes nothing, so a
  column keeps its order: the casts keep the pin order of 8o;
- it stays inside the diagram's present height;
- the diagram's data wires cross no more often than before (orthogonal routes, terminal centres,
  as `DataCrossings` counts them). Without this check, the main VI went from 18 to 40 crossings:
  the casts levelled with references whose wires then ran across the others.

Each move straightens more wires than it bends, so the passes end. Three kinds of node stay where
they are:

- a structure;
- a node wired to its frame's border, because its tunnel was placed to it;
- a node on the error rail.

The last two guards came from failing tests: rail, row-gap, density and constant rules broke
without them.

`WireSteps(model, plan)` counts the wires whose two terminals are not at one height. It leaves out
wires into a structure's border and terminals entered from the top. The ATM project, 22 VIs,
re-planned from the files our layout had left:

| | steps | crossings |
|---|---|---|
| without the pass | 281 | 97 |
| with it | 248 | 97 |

The main VI's references now feed their casts straight. The casts still meet the bundle with one
bend each: the bundle's pins are 20 px apart, the casts with their references and labels about
50 px. Switch: `DiagramLayout.StraightenWires`. Tests: `StraightenTests`.

### 8q. Room under the error wire inside a structure, 2026-12-08

The user's review of the ATM main VI: in the producer's Left Button and Right Button cases the
error wire ran along the frame's bottom border with no room under it. In the file, both error
tunnels lay at y 601 and the structure ended at 607, so they sat ON the border.

How it came about, read from a trace of `Shape`:

1. The frame had moved up under its own label (dy -26), but its rail had not moved with it. The
   rail stood at 79 px, the code ended at 57 px, and the bottom inset of 24 px came under that.
   So the rail lay inside the inset.
2. The border then needed room for its five ports (`BorderNeed`: 67 px against 6). Growing the
   structure moved the rail down with it, to 140 of 142 px.

A structure whose rail lies lower than `H - inset - 8` now grows until it does not. That is the
place a frame with no rail of its own already gets for its error tunnel. Both cases now hold
their error tunnels at 110 of 142 px, 32 px over the bottom edge.

Switch: `DiagramLayout.RoomUnderRail`. Tests: `RoomUnderRailTests` on `atm3-main-laid-out.txt`.
With the rule off, the test finds both cases. With it on, no tunnel in the main VI lies within
16 px of its structure's bottom.

Not changed: the moved-up frame's own node still meets the rail with a step (inner wire at 84,
tunnel at 110). That step was there before (114 against 140).

### 8r. Indicators wired to nothing stand in one column, 2026-12-08

The user's review of the ATM AF main VI (`C:\Temp\ATM_AF_Cold_2`). Three indicators stood right of
the event loop: ATM Messages, Left Menu and Right Menu. They are written only through references,
so no wire holds them. They stood at uneven heights, and Right Menu stood 120 px further right
than the other two. Asked whether to make a row or a column, the user chose one column with even
gaps.

`IndicatorsInColumn` runs on the top diagram and in every frame. It takes the indicators with no
wire in or out. The ones whose middle lies right of the diagram's middle form one column, the
rest another; only a group of two or more is moved.

- The column stands on the line of the panel terminals at its edge: on the right, the left edge of
  the terminal furthest right, wired ones included (`error out` here); on the left, that of the
  terminal furthest left. It is the box's edge, not the label's. The first version took the left
  edge of the indicator furthest left (x 976, in the middle of the free room). The user's review
  wanted the column under `error out`, at the diagram's right edge.
- It starts at the highest top, labels included.
- It keeps the order, with `RowGap` between one extent and the next.
- Where something blocks the column below, the column rises above it as far as the diagram's top
  allows. In the ATM AF, Stop Actor stood on the rail where the third indicator would come; that
  is why Right Menu had stood further right.
- If it still lies on something, it stays as it was.

The ATM AF main VI after the rule: all three at x 1096, the left edge of `error out`, with their
labels at y 164, 213 and 262, 18 px apart. `error out` is at y 301, below them. It is wired, so it
is not one of them.

Switch: `DiagramLayout.LooseIndicatorsColumn`. Tests: `IndicatorsInColumnTests` on
`atm-af-main-laid-out.txt`.

### 8s. The layout views old cluster constants as icons, 2026-12-08

The user's review of the ATM AF main VI (`C:\Temp\ATM_AF_Cold_2`) after the layout of §8r: the
`Display` cluster constant in the `Display Event` frame still showed every field. Since 2026-12-08
the composer writes every cluster constant as an icon (§9 of `aixml-reference.md`). It does that
only when it generates a VI, and this VI had been generated before. In the file it was a plain
`stdClust` (no typedef), objFlags `0x600004`, 227 x 54 px. The layout moved it and left its look
as it was.

The file route now runs `scripts/lvbd_cluster_icons.py` on the shared extraction, right after the
extraction and before the dump, so the plan already lays out the 16 x 22 icon. The step:

- takes every `bDConstDCO` whose `ddo` is a `stdClust` without `0x10000000`;
- leaves alone a cluster nested in another constant and one already an icon (a typedef instance
  too until 2026-12-17, see §8w);
- applies the composer's own `_cluster_icon_look` (imported, not copied), so both write the same
  flags, boxes, pane parts and `savedSize`;
- gives an error cluster (fields `status`, `code`, `source`) NI's brown icon, via
  `_error_constant_look`;
- patches the heap as text, line by line, like `lvbd_layout_write.py`. Only `objFlags`,
  `bounds`, `savedSize` and `fgColor` lines change.

The answer counts what it changed in `clustersAsIcons`; `null` means the step did not run.
`dryRun` changes nothing. LabVIEW's route, used for a VI LabVIEW holds, does not do it.

The ATM AF project after the step: `Display` became an icon. A check over all 31 VIs found no
expanded cluster constant left, and all of them are executable.

Switch: `DiagramCleanup.ClusterConstantsAsIcons`, or `LABVIEWMCP_LAYOUT_CLUSTER_ICONS=0`. Tests:
`ClusterIconsTests` on `Fixtures/layout/file-route/atm-main` (two expanded constants).

### 8t. A lane for i and stop beside a structure; a free comment off the wires, 2026-12-13

The user's review of the user-event demo (a While Loop round an Event Structure, i into the
structure's left tunnel, the stop terminal from its right one): "Hier soll der Wire nicht hinter
der Event Structure sein. Das ist unübersichtlich!" Both terminals stood UNDER the structure's
edges - the loop's corner rule (`LoopCorners`) found the code in both corners and put them below
it - and their wires ran from there exactly ON the structure's border, i's at x = the left border
(540), the stop wire at the right one (876 -> 877), hidden by the frame.

`TerminalLanes` (on): a loop terminal wired through a tunnel on the NEAR border of a structure in
the loop - i to a left tunnel, the stop terminal from a right one (`LaneTarget`) - keeps
`TerminalLane` = 16 px between it and that structure: the code moves right for i, the loop grows
right for stop. The corner rule then finds both corners free, the terminals stand BESIDE the
structure, and the loop is 22 px lower. Rendered on LabVIEW 2026: each wire in its own lane, the VI
runs 5 of 5 ticks. `LoopPush` (off since 7ad) moved the code only 4 px clear of i - no room for a
wire - and only where the corners were free.

The diagram then came out with its free comment ("Two loops, joined only by the Tick event.") ON
Register For Events' wires: the note rules (8, 7z) placed it clear of the wires as they ran then,
and the side compaction (`CompactSides`) moved the code under it. `CommentsOffWires` (on): after
the compaction a free comment that lies on a wire box goes into free room in the TOP HALF of the
code, else above all of it in its own column (7ac's direction). The lower half is left out on
purpose: the wires the writer routes later run there where the plan's wire boxes say nothing - a
spot right of Register For Events came out on two of them. Tests: `TerminalLaneTests`, on the raw
dump `Fixtures/layout/user-event-demo-raw.txt`. Both switches take `LO_SET` like the others.

### 8u. Selector labels: a structure stays wider than its label, and the label is centred, 2026-12-14

**Symptom** (issue #238 and the branch test `C:\Temp\Branch238_Test`): the engine sized a Case
Structure to its contents alone - 60 px under a 62 px `"Ethernet"` label - and the file route
shifted a selector label by half the structure's growth. An Event Structure's label, composed at
the template's place (left 171 in a 543 px structure), so ended RIGHT of the narrowed structure
(the user's screenshot of `Bare Event Structure.vi`: `[0] Timeout` outside the border).

**Measured** on 264 structures with a selector label in 120 `vi.lib` VIs and 150 NI examples
(LabVIEW 2026): LabVIEW centres the label at `ceil((W - w) / 2) - 6`, at least 8 - Case 239 of
247, Event 10 of 11, Disable 6 of 6 - and no structure was narrower than its label + 27.

**Now:**
- `lvbd_file_dump.py` writes the saved label width as a 17th field, `selw`, on every Case, Event
  and Disable Structure; `DiagramModel` reads it as `SelectorLabelW` (0 from a dump without it -
  the VI Server route's - which changes nothing).
- the engine keeps such a structure at least `selw + SelectorLabelSpare` (28) wide.
- `lvbd_layout_write.py` places the label by LabVIEW's rule on every resize, for all three kinds
  (it shifted the label by `dw // 2` until then).
- the composer writes every selector label by the same rule (`docs/aixml-reference.md` "Case
  selector label").

Tests: `LayoutSelectorLabelTests` (fixtures `case-selector-labels-composed.txt`,
`bare-event-structure-composed.txt`), `ComposerCaseSelectorLabelTests`.

### 8v. A laid-out VI measured and drawn as it was before the layout, 2026-12-15

`lvai_generate_vi` answered `planned` 873 x 579 and `diagramSize` 1030 x 799 for one test VI of
PCTests3. The file was laid out; LabVIEW went on serving the copy it had loaded for the executability
check, because the laid-out file had the same size (12410 bytes) and a write time seconds later. The
rule, the measurements and the fix (`StaleLoads`) are in `docs/labview-state.md` §6.

### 8w. Boxes as wide as the name in them; an In Place structure's inside, 2026-12-16

**Symptom** (PCTests3, `Monitor Main.vi` and `Update State.vi`): a local variable read `Statu`, the
label over a linked Property Node `Lo.`, and inside an In Place Element Structure the `Array Max &
Min` stood under the Unbundle half.

**Measured** on VIs LabVIEW saved: a local variable is its control's name + 24 px (45 of 45 in NI's
examples), a global + 27 (10 of 10 in `vi.lib`); a linked Property Node's label is its text + 3 to
+ 11, + 6 most often; an In Place Unbundle / Bundle half is its longest field + 24, the Bundle By
Name rule - LabVIEW widened the composed 37 px to 69 for `Message` on the first load, over the
nodes placed beside it.

**Now** the composer writes those widths (`fit_variable`, `label_width`, `_fit_pair_fields`) and
keeps half a column gap between a pair and the contents. A VI composed before keeps its boxes until
it is regenerated. The layout engine still moves an In Place, sequence or timed structure WHOLE;
`lvai_generate_vi` names them at the top of its answer (`contentsNotLaidOut`), where `laidOut:
true` was all it said. Test: `NodeWidthTests`.

**A typedef cluster constant viewed as an icon is 38 x 38 px** - the `.ctl`'s 32 px icon and its
frame (11 of 11 in 485 of LabVIEW's own VIs). `{LV.Constant}` `Replace`, which binds a `ctl=`
constant, keeps the icon view and leaves the OPEN cluster's frame, 74 x 46 px for `Start State`, the
icon in its corner. `lvbd_cluster_icons.py` now writes LabVIEW's box, so the plan lays out the icon;
it counts in `clustersAsIcons`. An EXPANDED typedef instance with a hidden label becomes an icon too
since 2026-12-17 (it was left as it was until then; `aixml-reference.md` §9 "Cluster constants as
icons").

### 8x. The left part of a main VI: the starter beside what it feeds, the references in one column, 2026-12-17

**Symptom** (the user's review of `Automatic Teller Machine (ATM).vi`, run 9, with a hand-made
arrangement as the wish): `START ATM Messaging` stood at the bottom on the error rail, while the
Register For Events it feeds stood at the top; the seven control references stood in two staggered
columns, and their wires crossed on the way into the Bundle By Name.

**Cause.** The starter's error also reaches the lower loop, so the rail's column choice put it
there. The references were placed by the layering, then compacted one by one.

**Now** `ArrangeLeftPart` (last of the passes that move code; `LeftPart = 0` switches it off) looks
left of every structure for a collector (a node taking three or more references on its left edge)
and a starter (fed by constants, references and nodes without inputs alone, feeding one node more
than its own height above it). Both share a left edge; the starter is level with its consumer, its
constants under the row the reference comes in on; the references stand in one column, evenly
spaced, in the order of the inputs, the one that feeds the starter level with that input. A wide
constant into a structure (the class constant) goes back under the left part, off the wires that run
down. Nothing is changed where something would lie on something or the data wires would cross more,
and without a starter a column that stands already stays.

Two changes in the router (`lvbd_fan_route.py`):
- `reference_fans`: a lane per reference wire, the upper one farther right where the fan falls, the
  lower one where it rises; the reference that branches into the starter is a comb on its own lane.
- `spread` kept a vertical only off the OTHER objects. A terminal's hotpoint is its middle, 50 px
  inside a Bundle By Name, so two reference wires were turned inside the bundle and seemed to enter
  it from the top. A vertical in the node a wire runs into is refused now.

**Measured**, our earlier layout of that VI laid out again, before -> after: planned data crossings
19 -> 16, backward wires 5 -> 1, bends 185 -> 170, wire length 13 074 -> 12 152 px, width + 45 px;
LabVIEW loads both. Laying out the user's hand-made version gives the same left part. Of the
fixtures only the two of this VI change. Not adopted: the user moved Register For Events down by
40 px and spaced the references 58 px apart; ours stand 52 px apart.

Tests: `LeftPartTests`, `ReferenceFanTests`.

### 8y. The producer on top; the references in one column again, 2026-12-19

**Symptom** (the user's review of run 12 of the ATM build): in `Automatic Teller Machine (ATM).vi`
the producer loop with its Event Structure stood under the consumer, because the author had drawn
it there. The user's rule: the producer belongs on top, as in a DQMH Main.

**Before**, parallel loops kept the author's order (`KeepLoops`), and 7l and 7p were measured on
that order: "the consumer loop stays over the producer", and the rail ran through the producer,
`Release Queue` and `Merge Errors`' second input.

**Now** `StackOrder` hands the loops of one stack their slots again, the loop holding an Event
Structure first. It only says which loop counts as higher (`Context.Top`/`Bottom`): every rule that
reads which loop is higher reads that instead of the drawn box. That includes the rail through the
lowest structure (7p), which now runs through the consumer: `Obtain Queue` -> consumer ->
`Merge Errors`' first input, all at one height. `Release Queue` hangs on the producer's error and
stands above the rail. `LayoutTopRailTests` and `LayoutMergeRailTests` assert that now; they pinned
the producer as the rail before.

**Two consequences fixed:**
- With the producer on top, the run-12 `User Input` reference came up between the cluster references.
  `ReferencesLeft` then found no free row at the edge for three of them, and `ArrangeLeftPart`
  refused because of an overlap, so `Left Menu`, `Right Menu` and `Left Buttons` stood 67 px right of
  the edge. `ReferencesColumn` runs after `ArrangeLeftPart` and stacks the references within one
  reference width of the edge into one column. It tries three orders: by the highest input each
  feeds, by the lowest, and as they stand. It keeps the one whose data wires cross least, and never
  more than before. A reference further in, standing by what it feeds, stays where it is
  (`Card Simulator`). Run 12: 23 -> 21 crossings, in the order Enter, Left Menu, Right Menu,
  Left Buttons, Right Buttons, User Input. Live on run 12: executable, the column as planned.
- `FoldSides` stacked what stands above the rail row on the right side from that side's left edge,
  and checked it only against what it had stacked itself. With the wider producer on top,
  `Card Simulator`'s property node, which stands beside the consumer and under the producer, reached
  that edge, and `Stop Module`'s Boolean constant stood 1 px after it (`LayoutDensityTests`). The
  stack now keeps clear of what stays where it was.

**What the convention costs, measured** as `DataCrossings` counts on the fixtures (the old order ->
the producer on top):
- `cold10-atm-main-original`: 17 -> 35;
- `layoutcheck-main-raw`: 7 -> 12;
- `atm3-main-casts`: 25 -> 26.

The engine's own straight-segment count goes 23 -> 14 for Cold_10, so the two measures disagree
there. The tunnels move with their loop in `DataCrossings` but are placed anew by the plan.
In LayoutCheck the Event Structure sits in the TDMS logger, the loop that RECEIVES the user events;
the acquisition loop that generates them has none, so the rule puts the logger on top. The user
decided on 2026-12-19 that the rule stays as it is: the loop holding the Event Structure stands on
top, whether it sends or receives (a narrower rule, "the loop that writes the queue or generates the
event", was offered and declined).

Two attempts were measured and not adopted:
- moving what feeds only one loop with that loop: in Cold_10 almost everything feeds both loops, and
  nothing changed;
- mirroring everything round two swapped loops: Cold_10 25, but LayoutCheck 15, and
  `atm3-update-balance` and a note-room test got worse.

**Cold_10 rendered in LabVIEW**, the original laid out on two copies (HEAD -> producer on top):
planned crossings 18 -> 18, bends 215 -> 195, width 1834 -> 1923. The two crossing counts above
disagreed, and the picture explained it. The loops were the right way round, but the left part was
untidier:
- Enter stood 67 px in from the column;
- the Build Array of four references had slid to x 494, beside the loops;
- four reference wires ran across the left part.

The fixture `cold10-atm-main-original.txt` comes from an older dump and does not show this. The
tool turns the old cluster constants into icons before it plans (8s), and with them the plan is the
render, so the new fixture `cold10-atm-main-2026-12-19.txt` is the real dump of that day with its
two cluster constants at icon size.

Three changes followed:
- **References that also feed a structure count.** `ArrangeLeftPart` took a reference only when
  every wire of it stayed in the left part. Cold_10's Left and Right Buttons feed the Build Array and
  the producer, so the collector had two references and the pass gave up. A reference may now also
  run into a structure. There the pass still refuses: 14 -> 18 crossings, and Left Buttons on ATM
  Messages.
- **The column gate counts twice.** `ReferencesColumn` accepts a column where the straight-segment
  count OR the count with one bend in the middle (`OrthCrossings`, as `DataCrossings` draws them)
  does not rise. Both only estimate LabVIEW's routing, and they disagree:
  - run 12: 23 -> 21 straight, 17 -> 26 bent;
  - Cold_10's Enter: 14 -> 15 straight, 19 -> 19 bent.
- **`CollectorBesideColumn`.** A node fed by three references or more of the column, and by nothing
  else but constants, comes back beside the column at its height, one `ChannelPitch` lane per
  reference before it. It moves where nothing lies on anything and one of the two counts does not
  rise. When the left part was compacted towards the loops, nothing stood in the Build Array's row
  any more.

Measured on the plan:

| VI | collector moves | straight | bent |
|---|---|---|---|
| Cold_10 | 494 -> 130 | 15 -> 7 | 19 -> 9 |
| Run 12, its Build Array | 327 -> 127 | 21 -> 14 | 26 -> 22 |

Live in LabVIEW (`plannedCrossings`, executable):
- Cold_10: 18 -> 12, all five references in one column, the Build Array beside it; still 1923 px
  wide;
- run 12: 27 -> 23, 1455 x 499.

The `ATM PC OO.lvproj` close before the run-12 layout (`lvai_close_active_project` with
`projectPath`) removed `Automatic Teller Machine (ATM).vi` from the project (`projectRewrite.changed`).
It was put back from the close's own backup. This is a finding about that close, not about the
layout.

**LayoutCheck, with the event loop on top as the user wants it** (the user's decision of 2026-12-19,
after seeing the render). Register For Events stood at the bottom on the rail, 280 px under the
event loop it registers for. The ALIGN step in `CompactSides` would have taken it up level with the
loop's input, 7 -> 3 crossings, but the free comment "Producer sends blocks" stood there and counted
as a hit. A free comment no longer holds code back. It steps aside afterwards, because the pass that
takes a comment off wires now also takes one off code.

In LabVIEW, `plannedCrossings` for LayoutCheck went 8 (old order) -> 11 (event loop on top) -> 3.
In the older dump `layoutcheck-main-raw`, a version with four indicators fewer, TDMS File Path
wants the same height by the loop as Register For Events, and 12 stay. Aligning both was tried and
did not fit.

**The tests that pinned the old order**, and what became of them:
- `A_control_stands_before_the_node_that_reads_it` now runs on the real dump of that day,
  `layoutcheck-main-2026-12-19`, and allows at most 3 crossings (it allowed 7 before).
- `A_constant_far_from_its_node_goes_just_before_it` now runs on the real Cold_10 dump with icons:
  the Queue Element stands before Obtain Queue.
- `Pin_order_crosses_fewer_data_wires_than_the_layout_before_it` allows the layout before pin
  order plus one (26 against 25). Rendered in LabVIEW, both layouts of `ATM_PC_Cold_3` plan 29
  crossings, and the new one is 1415 instead of 1592 px wide with 1 backward wire instead of 4.

Planned tunnel positions in `DataCrossings` were measured twice and not adopted. They changed
little, and in both directions: atm3 26 -> 27, Cold_10 12 -> 10, atm-main 19 -> 23.

Tests: `LayoutLoopOrderTests` covers:
- the producer on top, on three real dumps;
- the run-12 references in one column, red without `ReferencesColumn`;
- Cold_10's collector beside the column, red without `CollectorBesideColumn` (432 px off).

Also `LayoutTopRailTests`, `LayoutMergeRailTests` and `LayoutDensityTests`.

**Two cold builds on this layout, 2026-12-19**, run with the same agent prompts as before:
- ATM run 13, `C:\Temp\ATM_19_12_2026_PC_OO_3`: 26/26 VIs executable after the library step,
  Caraya 25 + 24 green, driven 24/24, 4/4, and 4/4 again after the library step.
- Sprinkler run 3, `C:\Temp\Sprinkler_19_12_2026`: 18/18 executable, Caraya 30/30, driven
  12/12, 5/5, and 4/4 after the library step.

Both grafted main VIs have the event loop on top. The Sprinkler graft still plans 5 crossings:
- some start-up wires cross;
- the consumer loop's comment lies over its queue and event wires;
- the Zone Setup Array reference wire runs long.

Not done yet.

### 8z. The wires of a finished plan: ports one by one, wires drawn again together, 2026-12-22

The user's review of the Car Wash main VI (OO, producer/consumer, `C:\Temp\CLD_Cold_22_12_2026`): wires that run
back, crossings nobody needs, bends that could go. Three causes, three changes.

**A wire was drawn by itself.** The maze router priced a bend and nothing else: a crossing was free, and no wire
moved for another. `scripts/lvbd_refine.py`, the last wire step of `lvbd_post_layout.py`, takes each wire out and
draws it again where that makes the diagram cheaper: length + 24 a bend + 20 a crossing + 300 a run to the left
+ 10 a px on another wire. A route is taken only when its cost falls; ends and objects stay. At 60 for a run to
the left the ATM project had 31 backward wires for the 20 before. Switch: `LVBD_REFINE=0`.

**A tunnel followed one side of its border.** `LayoutPolish` searches the heights of tunnels and shift registers,
and of terminals and constants wired to nothing else: level with an end, another order, neighbours pushed on.
Same rule: only when the estimate falls, and the whole search is dropped when the plan's own count of data
crossings (`DataCrossings`, `plannedPorts`) rises. Columns and structures stay. Switch: `LO_SET="Polish=0"`.

*What the search costs (2026-12-23).* As first written it weighed every wire it touched against every other wire of
the diagram, twice per look, at up to 60 000 looks a search and two searches a plan. "The plan itself takes
milliseconds" was no longer so: the 73 fixtures took 134 s to plan (Debug build, 12 at once), the slowest 13 s. The
symptom was the test step of the release workflow: 22.4 min for v4.1.4, 5 to 10 min before. Only heights change in the
search, so what depends on x alone is now looked up once (`Prepare`: neighbours, the pairs of wires that can meet), and
the cost as it stands is remembered until a change is taken (`Net.Rev`, `Scene.Rev`): 23 s for the same 73, the slowest
under 2 s. Every plan came out identical, compared in full in four settings (as shipped, `StopFeederLane=0`,
`AssertColumn=0`, `TerminalMovesWithoutGain`). One comparison had no tolerance (`g > Gain` in the two-step search):
a gain of exactly 6 was taken or not by a rounding error of 1e-13, and one plan (`atm-main-run30`) hung on it. It is
`Gain + 0.01` now, as in `Improve`. `RefineTests.What_the_height_search_remembers_is_still_so` holds the remembered costs
against a full count. Tests that go through all fixtures share one plan of each (`LayoutFixtures`).

*What drawing the wires costs (2026-12-23).* With the search fast, the wires were the dearest step: of the 82 VIs of the
ATM project `postLayout` took 48 s summed, `plan` 4 s. Three things, none of them a decision about a wire:
- `lvbd_maze._route` asked wall by wall and wire by wire for every step between two grid points. What each step along a
  row or a column costs is now worked out for the whole line when the search first comes to it (`line`), and a state
  is one number instead of a triple. The number sorts as the triple did, so of two ways that cost the same the same
  one is found.
- the detour and spread passes of `lvbd_fan_route` tested 5.6 million segments against every box. `line_test` gathers
  what lies on a row or column once; `close_run_of` goes over the other wires' segments flattened once.
- every step read and wrote the heap itself, 15 files opened a VI. `lvbd_post_layout.py` reads once and writes once
  (`route_text`, `fit_text`), and the hotpoints are read once a process.

`postLayout` 48 -> 26 s, `fileApply` (the same router) 12.5 -> 7.9 s; the whole project 19.9 -> 13.1 s with `parallel` 4,
8.6 s with 8. The ATM main VI 6.7 -> 3.2 s. Every file came out byte for byte as before, and some 57 000 routes over
random diagrams were the same, old router against new. No VI came near the time limit (`LVBD_REFINE_SECONDS`), before or
after; a diagram that does reach it now gets further. Of what is left about 0.14 s a VI is Python starting.
`test_spread.py` holds the fast forms against a look at everything.

*Tried and withdrawn:* the same search over nodes as well. It gave fewer bends (ATM 2575), and broke some 24 rules of
earlier reviews: bands, the merge on its rail, constants beside their node, the references in one column. So
nodes stay where the rules put them. Two rules are held inside the search: an input straight into its tunnel, and a
fan-out level with its lowest end.

**A wire end was given to the wrong port.** Tunnels were matched to wire ends as "the corner lies in the box, 1 px
slack". A shift register 8 px under a 9 px tunnel lost its wire to the tunnel, so the class constant was planned
level with the wrong port. `Box.Meets` asks for the port's own corner.

**The second look, the same day.** The user marked three places in the result, each with its own cause:

- *A constant planned from the middle of nothing.* A typedef cluster constant viewed as an icon with its label SHOWN
  kept the open cluster's box: 107 x 112 px for a 38 px icon, the label 97 px down. `lvbd_cluster_icons.py`
  puts the label left of the icon and makes the holder as big as the two; the icon keeps its place.
- *Two references against the order of the inputs they feed.* The column was ordered only where it stood staggered
  (`ReferencesColumn`). The search lets two that feed ONE node the wrong way round change places, also to the
  height that makes one level with its input. No other order is touched: free moves broke three tests of the
  column.
- *A wire doubled beside itself.* The class constant reached 1 px into the queue's row, so the queue went under it, and
  its branch came back beside it. The search had no move for that: it now offers a constant the place just clear of a
  wire's row, ports 2 px apart (`PortsTight`; the plan's gap is wider) in a second search that goes on from the first, a port
  that changes sides on the other border when a shift register comes (`MadeRoom`), 400 for `Ahead`, a third
  place for a wire's vertical (halfway), and 12 instead of 48 for a step of 1 px, which two nodes' pins
  often differ by.

*Also tried:* a branch leaving its run at any grid line (ATM +33 bends for nothing), ports 2 px apart from the
start (Car Wash 121 bends for 116, its producer worse), a tolerance of 2 px (ATM +12 small steps).

When the cheapest end of the search raises the plan's data crossings, the next one is taken; before, everything was
dropped.

Measured from the saved files, before -> after (`old` is both switches off):

| | wires | crossings | bends | small steps | running back | px on another wire | through an object |
|---|---|---|---|---|---|---|---|
| ATM project, 82 VIs | 2261 | 1149 -> 912 | 3437 -> 3115 | 332 -> 298 | 20 -> 18 | 802 -> 529 | 13 -> 7 |
| Boiler, 2 x Car Wash, Sprinkler | 172 | 190 -> 135 | 351 -> 283 | 31 -> 21 | 7 -> 5 | 74 -> 63 | 3 -> 3 |

The Car Wash main VI alone: 154 -> 116 bends, 95 -> 62 crossings; its plan takes 5 s, the ATM project's 82 VIs about 20 s
for 11.

Tests: `RefineTests` (C# and `test_refine.py`): columns and structures kept, no more data crossings, ends and
everything but the wire tables kept, the cost falls, the port's own corner. `StraightenTests` measures its pass with
the search off; `PinOrderTests` and `LayoutTerminalPlacementTests` count with the planned ports.

**The tunnels of a flat sequence** (the user's "Ja, einbauen", the same day). The plan takes a flat sequence for
one closed object, so its tunnels stayed while everything round them moved, and the Car Wash's error wire
stepped 24 px down inside `Read the clock after the wait` and up again behind it. `lvbd_sequence_tunnels.py`, the first step of
`lvbd_refine.py`, ranks the orders and heights that make a tunnel level with something it is wired to, DRAWS the
best five inside and outside, and takes the cheapest where it costs less. The sequence and its contents keep size
and place; a tunnel from frame to frame (`flatSeqTun`) and one whose wires cannot be read stay. Car Wash main VI:
116 -> 108 bends, crossings 62 as before. The ATM project's ten sequences are read, and nearly all stood level already
(3115 -> 3113 bends); its 82 VIs load in LabVIEW afterwards. Test: `test_refine.py`, on that VI's heap.

**Room at the border** (the user's review of that VI, the same day: a Boolean touched an Event Structure's
border). A structure's border is drawn wider than its bounds say, and the router kept 8 px off the bounds: 3 px off
what is seen. `lvbd_maze.EDGE` keeps a run 6 px further in, the row of a tunnel excepted, and falls back to
the old distance where there is no other way; in `lvbd_refine` a run closer than that costs 60. Two wires had no room to
go to: the output of an Or at the right border, back round to the stop terminal, and an error wire that comes back under an
Or. `LayoutPolish.BorderRoom` moves such a node left, or makes its structure taller, until 20 px are free, where nothing
is in the way. Crossings of the four CLD VIs 135 -> 141: a wire that ran down OVER the shift registers of a border now crosses
the wires beside them. ATM 912 -> 910 crossings, 3113 -> 3117 bends.

**No wire on another** (the user's rule, the same day: "wire on wire is not acceptable"). Over the 70 VIs of four CLD
projects 65 pairs of wires ran less than 4 px apart, 1619 px in all; now none does. What made them:

- *The estimate was wrong.* The VI path constant's output was taken 7 px too high (`1426/0`). LabVIEW draws a primitive
  whose terminals are smaller than its 32 x 32 cell in the middle of it; 17 such offsets are in `hotpoints.json` now. The
  router and every count of ours took the wire for free where it was drawn on its neighbour.
- *It only cost something.* `lvbd_refine.TOUCH` (400) makes a run on another wire dearer than any way round, and
  `lvbd_layout_write.GAPS` is 6 and 4 px: at the old 3 px two array wires, 3 px thick, touch. Two wires that lie on
  each other are taken out and drawn again TOGETHER (`_together`): alone, neither had a way.
- *Two inputs of one node in one row* - the cluster of a Bundle By Name behind a field, a pin on a subVI's upper edge
  behind the one on its left. `lvbd_refine._inner` enters such a terminal from above or below, only where the way from
  the left touches. A wire right across its own node costs `TOUCH` too: it looks like the node's output.
- *A terminal in another wire's row.* No way of drawing helps there. `LayoutPolish.OutOfTheRow` moves a control terminal or a
  constant to the nearest free height, and makes the loop up to 32 px taller where there is none.
- *Two ports on one spot.* `Box.Meets` took a wire's end for a tunnel's within 3 px, so a tunnel 2 px beside a Case
  selector took the selector's wire: 1 px now. And of two error ports as near the rail the shift register keeps it.

Crossings of the four CLD VIs 141 -> 132, bends 277 -> 272. ATM (82 VIs) 908 -> 905 crossings, 3113 -> 3117 bends.
A pair 4 px apart, two thin wires side by side at pins 8 px apart, is allowed.

**A terminal's name beside it** (the user's wish, the same day). The four main VIs were grafted into supplied panels, and
LabVIEW put the names of 27 of their 341 terminals OVER the terminal, in the rows of the wires that pass there; the composer writes a
name left of a control and right of an indicator. `lvbd_terminal_labels.py` moves those names there before the dump reads the
heap (in the pass of `lvbd_cluster_icons.py`; `terminalNamesBeside` in the answer; off with
`LABVIEWMCP_LAYOUT_TERMINAL_NAMES=0`), so the plan gives them their room. The direction is the panel's own flag; where the panel
does not tell it, the name stays. What came with it:

- *Ports on one spot.* The consumer of the Car Wash main VI got lower, its error row came up, and six ports over that row were
  pushed together at the top: `BorderNeed` was compared with the whole border, not with what lies over the row.
- *A wire goes round a name* (`lvbd_refine.NAME`, 90): a second look takes the names it runs through for walls.
- *A column of indicators goes left* (`LayoutPolish.NamesOffTheWires`) until its names end before the wires that go down to the
  node behind, where that frees the name.

Wires through a name, 70 VIs: 16 -> 6, and what is left crosses it straight down, to a pin under it.

**Four faults of a cold build** (run 30 of the ATM, the same day, `docs/cold-build-atm-pc-oo-30.md` 4):

- *Wires through a control reference's name.* `lvbd_refine.read` took only the names of terminals for obstacles; those of
  `ctlRefConst` count now too. "Card Simulator" is wider than its reference, and the lanes before the loop lay on its end:
  `LayoutPolish.ReferenceNames` moves a reference that stands alone in its column left, until its name ends before them.
- *A wire through a label on a wire.* 6 % of a label may be covered, and ONE wire straight down through a long label covers
  less: it struck a letter of "ATM Session" out. A wire through the text (3 px inside the box) is never free now.
- *An error wire back round the Or before the stop terminal.* The Or stood 18 px and its own width from the border, under the
  Merge Errors it reads. `LayoutPolish.FeederBesideStop` makes the loop wider until the Or stands 14 px right of what feeds it
  (`StopFeederLane`); what stands right of the loop makes room. Only for a loop on the top diagram. It is done AFTER the
  search: 80 px more where the loop is sized sent the search of the Car Wash main VI to another arrangement, with 17 bends more
  and two pairs of wires on one another.
- *A wire behind the Or before the stop terminal* (cold build 31 of the ATM). The Or stood in the row of the queue's
  tunnel on the loop's right border. The queue ran straight on, behind the Event Structure AND the Or, and
  the router had no other way to offer: the Or's own wire leaves in that row and shuts the last 20 px before the
  border. `LayoutPolish.FeederOffTheRows` moves the node to the next height where every port row of that border
  passes 4 px clear. Down before up (`FeederUp`, 24 px): on the delivered heap 12 to 14 px down gave no two wires
  within 5 px; every height tried over the queue's row (11 to 28 px) left two 3-4 px apart. `StopFeeder` leaves
  out a loop of two objects - an Event Structure and its Or, this very case - so the rule asks with `any`.
  Of 134 VIs laid out before and after, one changed (the main VI of run 30, 3 bends more).
  Tests: `The_node_before_the_stop_terminal_stands_in_no_row_of_a_port`, fixture `atm-main-run31-2026-12-22.txt`
  (the bind step of the build replayed; it shows the Or and the rows where the delivered VI had them).
- *A class wire along the edge of a constant.* The cluster input of a Bundle By Name lies between two of the constants
  stacked for its fields, with 6 px between them. `LayoutPolish.LaneBetweenConstants` moves the ones under it down until
  10 px are free, and the router's margin falls to 0 only on the side of an object where the wire starts, not on all four.
  The error wire of that frame had run BEHIND the constant and the Bundle. The lowest wire that only passes through a frame now
  goes under the code (`lvbd_refine.OVER`), where it used to go over it if it went round at all.

**Three faults of cold build 32** (`docs/cold-build-atm-pc-oo-32.md` 4):

- *A wire behind a whole For Loop* (`Write Accounts`). The stub out of a node is 4 px long; where it ended in the margin of the
  next object, `lvbd_maze` left that object out of the walls altogether. The stub now ends before the object, on the way in as
  on the way out, and for a structure another branch of the wire ends on (`Update ATM Panel`: `User Input` ran behind
  the first Case to the second). A branch may leave where the stub ends.
- *A wire up beside a node, across its inputs* (`Send ATM Command`). They looked unconnected. A crossing within `maze.PIN` (14 px) of
  a terminal of the wire it crosses costs `COVER` (140) more, in the router and in `lvbd_refine.Wire.meet`; the queue now goes up 18 px left
  of the node, clear of its inputs. At 60 it still climbed beside the node when only the wires were redrawn. Two ways out had to be shut: UP THROUGH the node to the pin (a node is
  entered along the pin's own row alone), and behind the node (`BEHIND`, 1000, before `TOUCH`, 400).
- *A wire behind a constant* (`Test Read Write Accounts`). The constant stood 10 px behind an Unbundle, in the row of its last output: no
  room to turn. `LayoutPolish.OutOfTheRow` now moves it for an output of a NODE closer than `WireRoom` too, before only for a port.

165 VIs of four projects (three ATM, CLD) laid out before and after: wires behind an object 23 -> 2 (both in `Decide Next State`,
where an object stands 7 px before the node the wire goes to), crossings that hide a terminal 764 -> 189, crossings 2602 -> 2427,
bends 6186 -> 6260, running back 36 -> 33, pairs on one another 4 -> 4. A branched wire with no way 6 px off the others tries 4 px,
as an unbranched one did.

The router was too slow for the biggest test VI: 6 s ran out with nothing redrawn. A search that met no edge of its reach is not
repeated wider, a branch may cost what the ones before it left, and the bends still to come count in the estimate; a wire behind an
object is redrawn first of all. That VI still needs some 20 s to the end, so the time still cuts it off.

Before cold build 32, 134 VIs of three projects (70 CLD, two ATM), before -> after: bends 5210 -> 5201, running back 38 -> 34, wires through a name
15 -> 9, pairs on one another 4 -> 4 (stubs 2 and 3 px apart in one ATM main VI, there before). 13 VIs change; two of them get
2 and 3 bends more, both `Handle ATM Command`, for the error wire that can be seen now.

**THE ASSERTIONS OF A TEST STAND ONE UNDER ANOTHER** (the user's review of 2026-12-22, `AssertColumn`). By longest path the five of
`Test Read Write Accounts` stood in four columns, each as early as what it checks, their error wires round one another.

- An assertion is a subVI with an input named `Expected...` and one named `Actual...` that gives on nothing but its error
  (`Assertions`). Two or more of a diagram take the column of the latest; none where one waits for another (a chain is read left to right).
- `CompactX` moves the column as one: one by one each slid left as far as its own wires allowed.
- What makes an assertion's label (a Concatenate Strings and its text) stands just before it (`LabelsBesideAssertions`), and what serves
  assertions alone off the error chain takes the column before them.
- A constant before such an assertion keeps a column gap (28 px, else 10): the error wire comes down between them. At 10 px it went
  round the assertions' right side and came back under each (`Test Sprinkler Zone Logic`).

41 test VIs of four projects, before -> after: crossings 1228 -> 893, crossings that hide a terminal 316 -> 77, bends 2259 -> 1963, wire
length 184 -> 171 thousand px, wires behind an object 15 -> 0, running back 3 -> 7. The 124 other VIs come out byte for byte as before.

**Three findings of cold build 33** (2026-12-22, `docs/cold-build-atm-pc-oo-33.md`):

- **A LAYOUT THAT NEVER REACHED THE FILE, REPORTED AS DONE.** `Find Account.vi` had two wires behind its For Loop. The layout had not drawn
  them: the file held the composer's arrangement (0 of 16 moved objects where the plan put them; the other 29 VIs checked had theirs),
  and `lvai_generate_vis` had answered `laidOut: true`. The file route writes the file once, at the end; a rebuild that failed there was
  told by `fanRouting.ok` alone. Reproduced by holding the file open for reading in another program: pylabview ends with
  `[Errno 13] Permission denied`, the answer was `ok: true`. Which program held it in the build is not known (its answer was not kept);
  LabVIEW loading a caller is the likely one. Now `pylv_rebuild` tries a busy file again for up to `BusyWait` (10 s), then answers
  `fileBusy`, and the layout answers `ok: false`, `layoutNotWritten`, with the VI as it was - so `laidOut` is false. Held 4 s: written.
  Held 18 s: refused after 12.5 s, the file untouched.
- **The assertions beside a loop** (`Test Read Accounts`) stood 60 px apart: `CompactSides` moved each up to the loop by itself. They move
  together there too, as in `CompactX`.
- **An assertion's label whose place is taken** (`Test Session Login`, by an Unbundle By Name) stayed at the far left. It now goes up or
  down its column, up to `LabelReach` (120 px) - but only a label more than `LabelFar` (80 px) off, or whose text is. Moving every label that had no room
  within 24 px led more wires across terminals (28 -> 51 crossings that hide one, over 17 test VIs).

196 VIs of five projects, before -> after: 8 changed by these rules, all test VIs; over them crossings that hide a terminal 16 -> 13, bends
485 -> 506, wire length 44.5 -> 43.1 thousand px, wires behind an object 0 -> 0. Two more came out differently because the router's time ends before it is through (`Boiler Step`,
`Test Read Write Accounts`): how far it gets depends on what else the computer does.

Tests: `RefineTests`, `LayoutNotWrittenTests`, `test_refine.py`, `test_wire_labels.py`.

Not done: the names of constants are no obstacle yet, and a wire that is not the lowest still goes round a node in its row
over it or under it, as it costs less.

### 8za. A tunnel on a register's row, and a tree of a wire that lost ends, 2026-12-24

Two findings of the 52 grafts, both on supplied panels of ATM builds:

- an error tunnel and a shift register were put on one spot of a loop's border, and LabVIEW dropped the wire
  (`Fixtures/layout/atm-graft-error-tunnel-and-register.txt`, `LayoutTunnelOnRegisterTests`);
- a fan-out whose stored tree names ends the wire no longer has was kept over moved objects. LabVIEW repaired it in a
  26.0 file and DROPPED it in a 17.0 one: eBad, 13 loose ends. It is planned again from the estimates now.

### 8zb. Chains that meet in one array, and a comment's real width, 2026-12-25

Two findings of the object-oriented station (`docs/cold-build-oo-station.md`).

**Bands for chains that join.** `Build Demo Station.vi` makes four devices, each its own chain of class constant,
Initialize, cast and settings, and collects them in one Build Array for a loop. That array made one data component of
them, so section 6 saw no bands: columns, 14 data crossings. Where the plain rule finds no bands, a Build Array fed by two
nodes or more is now cut out with all it feeds (`AfterJoins`), and the chains before it are bands. They win only on FEWER
crossings, never on a tie; a constant with the one VI it feeds is no chain. 14 -> 4 crossings; 1033 x 482 -> 998 x 908 px,
within the budget. Over 168 VIs of this project and Cold_10 no other plan changed.

**A comment counted narrower than it is.** The planner takes a short comment as fitted to its text (220 px), which
LabVIEW's route does with Size to Text. The FILE route wrote only the place and left the composer's 256 px box, which
reached 13 px over the class constant beside it in `Test Measure Dispatch.vi`. The plan's row says `fit` now and
`lvbd_layout_write.py` writes the size too.

Tests: `LayoutOoStationTests`, `test_layout_write.py`.

### 8zc. A stacked shift register keeps its left terminals apart, 2026-12-27

`Last Two Sum.vi` (a register with two left terminals) showed one of them: `lvbd_layout_write.py` gave EVERY left
terminal the height of its right one, so a stack fell on one spot, in user code as in composed VIs. LabVIEW puts
each 12 px under the one before, the first level with the right one (`Feedback Node - Setting a Delay Value.vi`: right
27, left 27, 39, 51, 63, 75; `DC Centered Spectrum.vi`: 30, 42).

- The writer places them in the order of the register's `lsrDCOList`; the composer does the same (it had them 24 px apart).
- The dump's last field, `stackbelow` (written only for a loop with a stack), says per register how many px its further terminals take. The planner and the
  polish step keep that room free of other ports, and level a wire with the terminal it really ends on.
- `StackFloor` keeps a stack above the iteration terminal: the first fix left the lower terminal 4 px into the `i`.

Measured in LabVIEW: `Last Two Sum.vi` 80, 92 with `i` at 112, executable, `[0,0,1,3]`; a copy of the NI example laid out on
the file route 50, 62, 74, 86, 98, executable. Test: `ComposerStackedRegisterTests`, red with the old writer
(27, 27, 27, 27). Not covered: a stacked register that carries the ERROR on the rail.

### 8zd. Independent structures of a too wide diagram stand one above the other, 2026-12-30

`Test Commands.vi` and `Test Accounts Errors.vi` of ATM run cold-9 came out 2725 x 593 and 2535 x 451 px: each held two
For Loops with NO wire between them, side by side. The rule that parallel loops share a column covered While Loops only.
Their agents split them in a second pass.

`DiagramLayout.Plan` plans a diagram that is wider than the budget (1920 px) a second time with EVERY pair of parallel
top-level structures in one column, and takes that plan when it is narrower and no higher than 1080 px (or than the first
plan). A diagram that fits is planned once, as before, so nothing that was within the budget is arranged differently.

| VI | before | now |
|---|---|---|
| `Test Commands.vi` | 2725 x 593 | 1928 x 1001 |
| `Test Accounts Errors.vi` | 2535 x 451 | 1936 x 481 |

Both are test VIs, so within their 10 %. Of the 31 VIs of that run composed again, one is still over: `Read Accounts.vi`,
2005 px, whose Formula Node is 640 px wide. Test: `LayoutStackedStructuresTests`, on the real dump.

### 8ze. The table of cases of a too wide diagram stands over the code before its loop, 2027-01-01

Five VIs of the builds of 2026-12-31 were generated a second time for their width. In three of them, all test VIs, the
array constant with the cases stood in a column of its own between the code before the loop and the loop: 450 px, with
free room over it.

`DiagramLayout.TablesAside` takes a constant of 150 px or more that feeds ONE structure out of its column, sets it
over the code before that structure and moves the structure and all after it left. Under the code it goes only where
the diagram would come out higher than 1080 px: there its wire has to cross the error wire. A comment that stood by the table
goes along. It is a further try of `Plan` like 8zd, so a diagram within the budget is arranged as before.

| VI, composed again from the text its agent wrote first | before | now |
|---|---|---|
| ATM `Test Update Panel.vi` (run cold-11) | 2251 x 751 | 1893 x 811 |
| ATM `Test Update Panel.vi` (run cold-19) | 2148 x 490 | 1790 x 799 |
| Sprinkler `Test Load Zones.vi` | 2187 x 325 | 1751 x 392 |

All executable, pictures looked at. Test: `LayoutTablesAsideTests`, on two of the real dumps.
