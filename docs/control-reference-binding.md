# A bound control reference: what it is, and what it would take to create one

> **Superseded 2026-10-20: a bound control reference IS authorable**, and the array-of-references
> design this page calls unreachable runs. The probes below asked the wrong elements (`link=` on a
> `<Constant>`, an implicit node's `reference out`); the node that makes one is
> `<Node _name="VI Server Reference" element="<control label>" outputs="<label>:<net>"/>`, on
> grpc (measured 2026-10-02) and on the pylabview composer. `Build Array` over two of them into a
> generic subVI taking `array{ref{LV.Control}}` hid exactly those two controls and left a third
> visible - composer suite `t169`/`t170`; typed subVI terminals (`ref{LV.WaveformChart}{double}`)
> and an Invoke Node on a reference are `t165`-`t168`. FINDINGS §7a, "Control references - NI's
> example". The measurements below stand as what they probed; their conclusion does not.

Measured 2026-09-16, after a user asked for a subVI that takes an **array of control references**
rather than a whole front panel filtered by label. That is the right design; it is not reachable
from AIXML today. This page records everything established about the artefact, so the next attempt
starts from the mechanism instead of from the question.

## 1. AIXML CANNOT AUTHOR ONE — two refusals, both explicit

| probe | answer |
|---|---|
| `<Constant _name="…" link="User Input" type="ref{LV.String}" …/>` | `-2628`, **`attribute 'link' is not declared for element 'Constant'`** |
| implicit `Property Node`, `link="User Input"`, reading `reference out` | `Error 1`, **`Object terminal not found for output: reference out`** |

The second is the more informative: an implicitly linked property node has **no reference terminals
at all** — the link stands *instead of* them, which is what makes it implicit. The first settles the
question, because the AIXML schema is closed: `link` is declared for `Node` and for nothing else.
The export cache agrees from the other side — `link=` occurs on **273 `<Node>` elements and on no
`<Constant>`** across 1 402 exports.

**A `<Constant type="ref{LV.Numeric}" value=""/>` is NOT a control reference.** It is a refnum
**type specifier**, and that is what NI's scripting examples wire into `New VI Object`'s
`vi object class`. Reading one of those as "a control reference NI authored" is the wrong turn this
section exists to prevent.

## 2. WHAT IT ACTUALLY IS: `ctlRefConst` + `ctlRefDCO`, bound by `<ddo uid="N"/>`

pylabview already knows the classes — `SL__ctlRefConst = 182`, `SL__ctlRefDCO = 183` in `LVheap.py`,
distinct from the `SL__bDConstDCO = 19` / `SL__stdRefNum = 85` pair that an unbound refnum constant
produces. Taken out of NI's own
`examples\Application Control\VI Server\Control References\Control References.vi`:

```xml
<SL__arrayElement class="ctlRefConst" uid="233">
  <termList elements="1">
    <SL__arrayElement class="term" uid="196">
      <dco class="ctlRefDCO" uid="234">
        <typeDesc>TypeID(83)</typeDesc>      <!-- a REFNUM named Boolean, strict to Boolean (see below) -->
        …
      </dco></SL__arrayElement></termList>
  <label …><text>"Boolean"</text></label>    <!-- the control's label -->
  <ddo uid="513" />                          <!-- THE BINDING: the FP control's DDO uid -->
  <oMId>0006</oMId>
</SL__arrayElement>
```

**The binding is one field**, and it resolves into the front-panel heap. Verified three for three in
that one VI:

| `ctlRefConst` uid | → FP `ddo` uid | FP heap class | label |
|---|---|---|---|
| 233 | 513 | `stdBool` | Boolean |
| 231 | 921 | `stdString` | String |
| 280 | 5749 | `stdGraph` | Waveform Chart |

**`typeDesc` is a REFNUM, named with the control's label; a strict one holds the control's type
inside it.** Until 2026-12-14 this paragraph said the opposite - "`typeDesc` is the control's OWN
type, `TypeID(83)` is `<TypeDesc Type="Boolean"/>`, not a refnum descriptor". That read heap id 83
as an index into the type table. A heap id goes through `DTHP`'s shift and `VCTP`'s top-level list
first (`scripts/aixml-pylabview/lvheap.py`, `flat_of_heap`). Resolved that way, in LabVIEW 2026's
copy of the same example: uid 234 `TypeID(83)` -> `Refnum` `LVObjCtl`, `CtlFlags` `0x0008`
(Boolean), label `Boolean`, holding `Boolean`; uid 249 `TypeID(84)` -> `Refnum` `LVObjCtl`
`0x001B` (String), label `String`, holding nothing (not strict); uid 283 `TypeID(104)` -> `Refnum`
`LVObjCtl` `0x0017`, label `Waveform Chart`, holding `NumFloat64`. In 300 randomly drawn example
VIs, 9 more such constants: all refnums. An outside census of LabVIEW 2025's `vi.lib` found the
same on 2 549 of 2 549. What stays true: the constant is a different object class (`ctlRefConst`,
`ctlRefDCO`) from an unbound refnum constant, with the binding in `ddo` - and since 2026-10-20 it is
authored through the `VI Server Reference` node anyway (header).

**For a TYPEDEF instance the `ddo` is the control INSIDE the holder** (the part with partID 8010),
not the `typeDef` holder - as for an event registration. The reader knew only the holder and wrote
`element="?"`, so `lvai_bind_control_references` answered `ok: false` ("no VI Server Reference to
'Wash Options' in the saved VI") for a binding that was sound; fixed 2026-12-22. The composer writes
the HOLDER's uid and that ran too: `Label.Text` read through it was right.

## 3. SO DO NOT PATCH THE HEAP FOR IT

pylabview is documented as unable to compose objects from nothing ("adds no nodes and no wires"), and
`docs/connector-pane-repair.md` records the cost of ignoring that: moving terminals through the heap
**killed LabVIEW twice**, on files that re-extracted cleanly and read back exactly as intended, and
the capability was removed rather than shipped. Building a `ctlRefConst` by hand is a larger
structural change than the one that crashed.

## 4. THE SAFE ROUTE IS NI'S OWN SCRIPTING PRIMITIVE, AND IT IS AUTHORABLE

`New VI Object` is a fully exported node — **19 occurrences** in the cache, clean terminal names, and
absent from `docs/aixml-node-gaps.tsv`:

```xml
<Node _name="New VI Object"
      inputs="owner refnum:…,style:…,position/next to:…,error in (no error):…,
              vi object class:…,auto wire? (F):,path:,bounds:…"
      outputs="object refnum:…,error out:…" …/>
```

So the tool would be a generated helper driving NI's own machinery — the pattern
`lvai_create_accessors` and `lvai_set_vi_icon` already use — rather than heap surgery:
open the target VI in the IDE's application instance, `Front Panel` → `Controls[]`, match the label,
take the block diagram as `owner refnum`, wire the control's reference into `style`, and save.

## 5. THE ONE THING STILL MISSING, AND WHY IT WAS NOT GUESSED

`vi object class` takes a **refnum type-specifier constant** — `ref{LV.Numeric}`, `ref{LV.Cluster}`,
`ref{LV.WhileLoop}` and so on are what NI wires there. The class for a *Control Reference Constant*
is **not in this station's VI Server catalogue** (153 classes; LabVIEW's scripting hierarchy is far
larger), and no cached export creates one.

Probing candidate spellings through `ValidateAIXML` is the documented way to settle a target name —
it is how `{LV.Project}`'s `Save` and `Close` were found. **It is also the exact activity
`docs/labview-crash-signatures.md` ties to three LabVIEW deaths**: every `OMAutoClasses` crash was
`ValidateAIXML` parsing a file that named a VI Server class the catalogue does not list. With this
station already at `dwarnCount 80` and `looksDegraded: true`, that is a decision to take
deliberately rather than in passing.

**The cheap alternative, no guessing:** find an NI VI that scripts a control reference constant and
read the class off its export — the same "export a VI that already calls it" rule that settles every
other target spelling here. `examples\Application Control\VI Scripting\Creating Objects\` is where
to look first.

## 6. Until then

`Get Controls By Label.vi` + `Set Controls Disabled.vi` (see `docs/cold-build-atm-cld.md` §11a) are
the working shape: the caller reads its own panel with `Front Panel` → `Controls[]` (both property
nodes with `reference` left **unwired**, which means *this VI*), and an array of **names** stands in
for the array of references. The user approved that as a workaround. It costs a label lookup at run
time and it keeps the worker VI generic, which was the point.
