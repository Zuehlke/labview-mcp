# Vendored third-party code and how the bundle is put together

## What is committed here

`vendor\pylabview\` — the upstream Python sources, unmodified.

| | |
|---|---|
| Project | [mefistotelis/pylabview](https://github.com/mefistotelis/pylabview) |
| Commit | `69768647c18d2d792a259b69884b2433761c3a4f` |
| Date | 2026-07-30 |
| Licence | MIT — `vendor\LICENSE-pylabview.txt` |
| Size | 20 files, 1.4 MB |
| Local changes | **none** |

Vendored rather than a submodule, deliberately: the version is pinned, a fresh clone works
offline, and there is no submodule step for anyone building this. The price is that upstream fixes
have to be pulled in by hand — 879 commits since 2013 and 38 in 2026, so that is a real cadence.
Re-vendor by copying the `pylabview/` package over `vendor\pylabview\` and updating the commit
above.

**Keep `local changes: none` true.** Every name pylabview lacks is added from the outside instead —
`experiments\pylabview\annotate_names.py` writes them in as XML comments, which needs no upstream
change at all. A fork here would cost the ability to take upstream fixes, which is the whole reason
the annotation route was measured in the first place (FINDINGS §3.9).

## Patches - applied to the bundle, never to `vendor\`

Where upstream has an outright defect, the fix goes in `patches\patches.json` and `provision.ps1`
applies it to the **assembled copy**. `vendor\` stays byte-identical to upstream, so a new release
can still be taken by copying the package over it.

70 entries; the paragraphs below group them by the defect each fixes.

`shared-variable-links`, and what `stdint-empty-field-xml` and `-write` got beside (`LVlinkinfo.py`, `LVheap.py`, 2026-12-30, issue #319): a Shared Variable node's
link record is longer than upstream reads it (since 2026-12-31 for every feature pack and typedef, issue #340), and a heap field may hold a 64-bit number (the State Diagram Toolkit's), which
upstream cut to 32.

`dotnet-core-*` (`LVdatatyperef.py`, `LVlinkinfo.py`, 5 entries, 2026-12-30, issue #319): the refnum type of a .NET Core class and
its two link records, which upstream does not know.

`salt-counts-collections` (`LVdatatype.py`, 2026-12-10): the password salt counts the pane's
number, string and path terminals, and upstream does not descend into a Set or Map, whose element
types it keeps raw. LabVIEW does; a 2025 file with a set on its pane was then refused as tampered
with (`docs/aixml-backends.md`, the 2025 load path).

`ref-unread-tail-*` (`LVdatatype.py`, 5 entries, 2026-12-24, issue #287): the bytes of a refnum's type
descriptor after what its class parses - a flattened variant in a user-defined refnum, NI's whole FPGA
interface among them - are kept in the XML as `Unread` and written back. Upstream drops them, and
LabVIEW then calls the VI damaged.

`nested-raw-type-verbatim` (`LVdatatype.py`, 2026-12-24, issue #293): a typedef that is a map or a set
holds a type upstream has no class for, and the nested writer re-labelled its raw bytes. They are
written as they were read.

`probe-table-guard`: `LVblock.py` calls `getNumRepeats()` on the probe table
without checking it is a `RepeatedBlock`, and a VI whose probe table resolves to a `Cluster`,
`Number` or `NumberPtr` then dies with `AttributeError` and extracts nothing. Measured on a
production codebase at **32 of 900 VIs**, all from this one cause, all of them DQMH module VIs -
which is why NI's own example corpus never hit it. `patches.json` carries the reasoning and the
measurement; the crash is in cosmetic code, so no content was ever beyond reach.

`class-link-tail-*` and `class-link-tcpi-*` (`LVlinkinfo.py`, 2026-10-12, replacing the
`class-link-cache-extra-*` entries of 2026-10-11): from file version 16 LabVIEW writes a tail after
every class link record's API link cache content - the class's ancestors, one byte, and from
version 20 a list of classes with their parents - and LIbd holds `TCPI` records (a type cast's link
to a class) that upstream does not know. Upstream then leaves the WHOLE link block binary. The old
entries read a fixed 8 bytes, which was right only for a class with no parent. With the fix 497 of
NI's 509 class-linked examples (all but three LabVIEW 8.2 files) extract every LI block as XML and
rebuild it byte-identical; it is also what lets the composer write class calls at all
(`docs/aixml-backends.md`, "Calling a class DIRECTLY"). Both version bounds are bracketed by
loading composed files in LabVIEW 2026 with and without each part.

`variant-consolidation-*` (`LVdatafill.py`, `LVclasses.py`, 2026-10-21, issue #96): a variant
inside a TYPE descriptor stores its types inline, and pylabview reads it so - but a variant in that
variant's DEFAULT DATA was always read as if its types were VCTP indices, which upstream's own
comment there calls a TODO. A Network Stream endpoint refnum is exactly that shape (its tag's
`NI_VAR_DATATYPE` attribute holds the stream's data type, and a cluster with a variant element puts
a nested variant in it), so every VI with an endpoint failed to extract - NI's own *Simple Network
Streams* example included - with `TypeError: object of type 'NoneType' has no len()` on
`TDObjectTag.ident`, the third error of a chain. `typedef-datafill-error-name` fixes the second: a
`NameError` on an undefined `client` in the TypeDef data-fill's error handler, which hid the real
exception. Swept over 1 824 VIs (every example plus the stream VIs in `vi.lib`), old against new
runtime: 2 fixed, 0 broken, every other extract byte-identical. `docs/network-streams.md`.

`ref-*`, `lvsr-keep-bytes-beyond-version`, `file-version-from-vers-when-lvsr-raw` (`LVdatatype.py`,
`LVblock.py`, `LVrsrcontainer.py`, 2026-11-06): found by round-tripping EVERY example of LabVIEW
2026 in place (extract, rebuild over itself) and loading the copies - 42 VIs whose original runs
did not, and a decoded block-by-block comparison of all 1 941 files named the bytes. Four defects:
(1) the type factory gave every type of main type 7 a `TDObjectRef`, so the Collections' Map and
Set types (0x74, 0x73) were parsed as refnums - a Map lost its key/value type indices, a Set its
label; (2) a refnum whose RefType upstream has no class (0x27, .NET Core) was exported inline with
only its RefType and rebuilt from it, losing the assembly-qualified class name - although
`newTDObjectRef` documents that such a refnum is stored as a BIN file; (3) `LVSR` dropped the bytes
`readinto()` read beyond a version-14 file's size, which also failed its password check
(`Another user tampered with the VI password`); (4) with `LVSR` unparsed, `getFileVersion()` read
0.0 and the rebuilt `BDPW` lost `hash_2` (LabVIEW 8.2 files). LabVIEW refused the damaged VIs as
`Memory is full` (error 2) or broke their owning class. After the fix 0 of those files differ in any
decoded block but compiled code. `docs/aixml-backends.md`, "The heap route over the same examples".
`datatype-import-os` goes with them: the raw (`.bin`) export of a type descriptor these patches
route there calls `os.path.basename`, which `LVdatatype.py` never imports - so without it the WHOLE
`VCTP` block fell back to raw, the round trip stayed exact, and the reader lost every type of such a
VI (found through `pylv_extract`'s `rawFallbackWarnings` on Map Collection - Word Counting.vi).

`name-text-*` (six modules, 2026-12-24): a NAME - owner, VI, qualified link name, typedef, class refnum - is
Windows-1252 and a `PTH2` path component UTF-8, where upstream decodes every string as MacRoman, so
`Größe.lvclass` read as `Grˆﬂe.lvclass` and was written wrongly. `docs/lvclass-creation.md` §11.

`td-size-4byte-main`, `-nested`, `-bin` (`LVdatatype.py`, 2026-12-03): a type descriptor whose whole length
passes 0x7FFF bytes is written by LabVIEW with the 4-byte form of its size field (top bit set);
upstream wrote 2 bytes, the reader took the high bit for the 4-byte flag and lost every later
descriptor of VCTP, and LabVIEW refused the file with load error code 1. NI TestStand's 39 kB
"TestStand API Numeric Constants" enum is such a type: a pure extract + rebuild of a VI holding it
broke it. LabVIEW's value is the whole length for a main-list descriptor, 4 more than the 2-byte
value for a nested one; patched, the rebuilt VCTP is byte-identical (`PylabviewLargeTypeDescriptorTests`,
`docs/diagram-layout.md` 7ag).

`vctp-toplevel-u2p2` (`LVblock.py`, 2026-12-13, issue #213): the same family. VCTP's TopLevel list
(the consolidated type ids every other block names) is read in the variable-size form - 2 bytes,
4 with the top bit set above 0x7FFF - and upstream wrote its count and each entry in 2 bytes. Two
2 MB LabVIEW 2025 application VIs with 46 161 and 45 091 entries came back from a pure extract +
rebuild with a count the reader took as 877 723 648 and looped over; an entry above 0x7FFF would
swallow the next one, one above 0xFFFF raised `OverflowError`. The patch writes both with
`LVmisc.prepareVariableSizeFieldU2p2`, upstream's own helper; the reporter's rebuilt VCTP was then
byte-identical to LabVIEW's. `PylabviewVctpTopLevelTests` grows a fixture's list past 32 767
entries and reads it back (unpatched: 14 018 489 entries, stopped after 60 s).

`xml-fast-path-*` (`LVxml.py`, 2026-12-04): a speed-up, not a defect. Writing and reading the XML,
upstream ran every text chunk through thirty `str.replace` calls, one per control character - 4.4
of the 7.5 profiled seconds of a rebuild of a DQMH `Main.vi`. A text with no control character
(writing) or no `&#x` (reading) is now returned as it is, and the two `any(chr(c) in text ...)`
tests are one regular expression each. Rebuild 2.0 -> 0.7 s, extract 1.0 -> 0.5 s; the extracted
XML and the rebuilt files are byte-identical with and without the patch over the 82 VIs of the ATM
test project (`docs/diagram-layout.md` 8e).

`member-name-backslash-block`, `member-name-backslash-llb`, `member-ext-backslash-llb`
(`LVblock.py`, 2026-12-16): the character class that makes a section name a file name is written
`'[\\/*?...]'`, which the regex engine reads as an escaped slash - the backslash passes. With
`--keep-names`, which `resolve.py` runs on every `.llb` a project brings, a member named
`..\..\x.bat` was therefore written two folders above the output folder: reading a foreign
container could create a file anywhere the user can write. Reproduced with a crafted container
(`PylabviewMemberNameTests`; unpatched, the member and the block's `.bin` both land outside).
Patched, NI's `task.llb` extracts to the same 114 files, byte-identical.

`quad-frexp-large`, `quad-frexp-small` (`LVmisc.py`, 2026-12-23): a speed-up, not a defect.
`frexpQuadFloat` asked `int(d) > 0` in each of up to 16 384 steps, for the largest extended value on a
number of 4932 digits: about 10 s for every extract or rebuild of a VI with an extended value. Comparing
`d` itself gives identical bytes over 1618 values (`PylabviewQuadFloatTests`, `docs/test-suite-time.md`).

**The failure mode the mechanism is built against is silence.** A Find/Replace against a line of
upstream source stops matching when upstream edits that line - and then the bundle assembles
perfectly with the bug back in. Three things prevent that:

* `provision.ps1` **throws** unless the Find string occurs *exactly once*, and says why in words.
* After the smoke test it re-reads the assembled file and confirms the replacement is really there,
  so "applied" is never taken on trust.
* `PyLabviewPatchTests` checks the same patches against the same vendored tree, so a re-vendor that
  breaks a patch fails the suite rather than a developer's next provisioning run. It also asserts no
  replacement is *already* in `vendor\`, which is what catches someone editing the vendored tree.

Patches are single-line replacements on purpose. An earlier attempt used a backslash line
continuation and produced `unexpected character after line continuation character`, because the
backslash landed in front of a CR: the vendored files are CRLF and the writer preserves them byte
for byte.

Remove an entry once the fix lands upstream - the `upstream` field says where each one stands.

## The runtime IS committed

`provision.ps1` assembles the Python runtime into `runtime\`, about **32 MB**, and it is committed
(636 files): a fresh clone's build then carries `pylabview\` beside the exe with no provisioning
step - the user's decision of 2026-11-08. It was in `.gitignore` from #24 on, yet tracked since #37
past that rule; an untracking on 2026-11-08 was reverted the same day for exactly this reason.

Only its bytecode cache stays out (`/tools/pylabview/runtime/**/__pycache__/`): Python rewrites it
and provisioning deletes it. A re-provisioning still shows up as a diff - the patched
`app\pylabview\*.py` and `bundle.json`: commit them with the patch that changed them.

The release does not use this copy: `release.yml` provisions its own bundle from a pinned
Python 3.12 and smoke-tests it.

## Why a real CPython has to travel with us

`LVblock.py` line 21 is `from PIL import Image` — an unguarded top-level import. Pillow is
therefore a hard requirement for the entire tool, not an icons-only extra. That rules out
IronPython, Python.NET and every other pure-.NET route, because Pillow ships a C extension.

It also rules out "just require Python": the point of the bundle is that the machine running the
server needs nothing installed.

## How the isolation works

A file named `pythonNNN._pth` beside `python.exe` — the same mechanism python.org's embeddable
distribution uses. When CPython finds it, it ignores `PYTHONPATH`, `PYTHONHOME`, the registry and
every `site-packages` directory, and takes its module search path from that file alone. Ours reads:

```
Lib
DLLs
app
```

So the bundle is a folder, not an installation: nothing on `PATH`, no registry keys, no user
site-packages, and no interference from any Python the user may install later. `provision.ps1`
proves this rather than assuming it — its smoke test fails if any `site-packages` path leaks in.

## Licences travelling in the bundle

| Component | Licence | Where |
|---|---|---|
| pylabview | MIT | `app\LICENSE-pylabview.txt` |
| CPython (interpreter + stdlib) | PSF License Agreement | `Lib\LICENSE.txt` from the source install |
| Pillow | MIT-CMU | `Lib\PIL` package metadata |

All three permit redistribution. If this ever ships to a customer, the three licence texts must
travel with it — that is what the table is for.

## Rebuilding it

```powershell
powershell -ExecutionPolicy Bypass -File tools\pylabview\provision.ps1
```

Discovery order for the source runtime: `-Source`, then `py -0p`, then `PATH`. Needs Python 3.8+ —
older XML parsers do not preserve attribute order, and pylabview's byte-exact rebuild depends on
it. If Pillow is not present in the source runtime the script stops and says so; it does not
install anything, because that is a download and the decision belongs to whoever runs it.

On a machine with no Python at all, unpack python.org's embeddable zip and pass `-Source` at it —
then Pillow still has to come from somewhere, so `-PillowFrom` a venv that has it.
