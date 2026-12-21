# Where LabVIEW keeps its examples

Measured 2026-08-07 against LabVIEW 2026 (26.3f0, 32-bit) with the `lvai` add-on at version 26.3.
Everything here came from reading files on disk and from calling the RPCs; NI documents none of it.
Re-derive after a LabVIEW or add-on upgrade.

The short answer: **there is no example list to read.** The Example Finder builds its list by
scanning, and the per-example data lives inside the example VIs themselves. That is why
`lvai_example_index` is a file scan and needs no running LabVIEW.

## 1. The five places, and what each one holds

| What | Where | Format |
|---|---|---|
| which examples exist | `<LabVIEW>\examples` and `%ProgramFiles%\NI\LVAddons\<addon>\<api>\examples` | directory tree |
| title, description, keywords, category id, requirements | **inside each example .vi** | plain-text XML |
| the category tree those ids point into | `…\Shared\Example Finder\1.0\BIN\*dtree*.dat` | length-prefixed binary |
| examples of some drivers | `…\examples\exbins\*.bin4`, older `*.bin3` | parallel arrays, §3 |
| the user's "most recent" list | `%LOCALAPPDATA%\National Instruments\Example Finder\1.0\mostrecent.bin4` | parallel arrays, §3 |

Counts on this station: 2510 `.vi` files across both roots and 14 add-on trees, yielding **951
listed examples** — 808 from the in-VI block (§2) and a further 143 from the external indexes (§3).
By type: 922 `.vi` and 29 `.lvproj`. Of the 951, **609 are listed by default** — the rest need
LabVIEW FPGA, LabVIEW Real-Time or a licensed toolkit; see `ExampleScope`.

### The scan costs a minute, so it is paid once per machine

**A cold scan takes about 55 seconds, not 400 ms.** Measured three times in a row from a fresh
process: 55 s, then 0.8 s, then 0.8 s. The index used to live only for the lifetime of the server
that built it, so the difference was first-touch file I/O — 2510 files opened and read, and on a
Windows machine with on-access scanning the first pass is slow. An earlier revision of this
document and of `CLAUDE.md` claimed "about 400 ms" flatly, which is the warm figure and set exactly
the wrong expectation: the first call after a restart looked like a hang for the better part of a
minute, which is when somebody starts debugging a connection that is fine.

**The index is now cached on disk** (`ExampleIndexStore`), under
`%USERPROFILE%\.labviewmcp\cache\example-index-<hash>.json`, about 700 kB. Measured end to end
across separate processes:

| | |
|---|---|
| first ever build on a machine | **50 681 ms** |
| any later process, cache present | **176 ms** |
| identical results? | yes — 39 of 609 for `TDMS`, 16 of 609 for `FFT`, before and after |

The server also warms the index at start-up, so the first tool call does not pay even the 176 ms.

**The scan reads its files concurrently**, which is where most of that minute went. Measured cold
on two untouched trees, with the order of the halves reversed between runs so neither warmed the
other: **9.2 ms per file sequential against 0.4 ms concurrent**, about 21x, the same figure twice.
The degree matters less than having one at all — 15.80 ms/file at 1, 2.44 at 4, 1.01 at 8, 0.87 at
16 — so the knee is at 8 and `ParallelScan` never goes below it.

On a *warm* rescan the win is much smaller and the honest number is that one: a controlled A/B of a
full rebuild, same binary with the degree forced to 1, is **585 ms sequential against 428 ms**.
A warm scan spends its time in `XDocument` parsing and directory walking, neither of which is
concurrent. The prize is the cold build, which is ~98% first-touch wait.

The results are unchanged by it: 609 listed of 2510 VI files, 143 from the external indexes, 39
hits for `TDMS` — identical before and after. That is not luck. Reading and parsing run
concurrently, but the merge stays sequential and in sorted file order, because both indexes
deduplicate first-one-wins and a merge in completion order would let thread timing decide which
entry survives.

**The cache never expires on its own, by design.** A scan that re-runs on its own schedule brings
the minute back at an unpredictable moment, which is the whole problem. It is rebuilt when asked
and not otherwise:

```bash
LabVIEWMCP --examples --refresh
```

or `refresh=true` on `lvai_example_index`. Since 2026-12-07 an install mostly NOTICES ITSELF:
the key carries a stamp of the write times of every folder under the trees the index reads
(`examples`, or `menus` for the palette index, and the add-ons' own), and VIPM and NI Package
Manager delete and recreate files, which moves their folders - so installing, updating or removing
a toolkit (a DQMH update in the same LabVIEW above all) rebuilds the index on the next call, once.
The stamp costs 137 ms over 823 example folders and 41 ms over 85 menu folders (LabVIEW 2026,
warm file system). A file REPLACED in place moves no folder: there `refresh=true` is still the
answer. Until that day the text here said "nothing else will notice", and nothing did. Every answer
carries the cache's build time in its header so a stale index is visible rather than mysterious.

**One file per installation.** The file name hashes the key up to the tree stamp, so the rebuild
replaces the installation's file instead of adding a second one; two LabVIEW versions keep two
files, keyed by root, version and bitness (`AddonTree.PlanIndex`).

Two things make a cache that cannot mean what it says get ignored rather than trusted: the file is
keyed by the roots it was built from, with the key stored in full and compared (the file name is
only a hash, so collisions are possible), and it carries a format version bumped whenever the
records change shape. A cache failing either test is rebuilt — a wrong index is worse than a slow
one.

**The format version is also bumped when the SCAN starts finding what an older one missed.** It
went to 2 on 2026-11-30, when example projects were read from their own `.lvproj` (§1). A user's
cache of version 1 is then a miss, so the server's start-up warm rebuilds it once, by itself, on
the first start of the new release - no `refresh` needed.

Since that day the cache also records **which server built it** (`BuiltBy`, as `--version`
prints it), and the answer's header names it: "Index cached 2026-11-30 10:40 UTC by server 1.4.0
(e08bf939)". This is informative only. Keying the rebuild to the server version would cost every
user the minute-long scan on every release, whether the scan changed or not.

### Reading an example costs more than finding it

Finding an example is the cheap half. **Exporting one to AIXML is a median of 331 ms, a p99 of
24 s and a worst case of 93 s** — measured over 1677 VIs by the same `--corpus` sweep whose
`roundtrip.tsv` this section's counts come from. Size and duration are uncorrelated (r = 0.002):
the cost is LabVIEW loading the VI and its dependencies, not writing the XML. Exports of
installation VIs are therefore cached on disk under
`%USERPROFILE%\.labviewmcp\cache\aixml`, separately from the index cache above. The full
account — key, invalidation, why user code is excluded — is in §10 of `docs/aixml-reference.md`.

**An example can be a whole project.** 37 of the external registrations point at a `.lvproj` rather
than a VI — `Active Noise Control (cRIO).lvproj` is an FPGA/RT application, not a diagram. Those
need `lvai_describe_project`; `lvai_convert_vi_to_aixml` is the wrong follow-up for them.

**A project also carries the block itself** (2026-11-30). It is the `NI.LV.ExampleFinder`
property of the `.lvproj`, XML-escaped. **71 of the 200 `.lvproj` under `<LabVIEW>\examples`**
carry it - Channels, Network Streams, TCP/UDP, DataSocket, Shared Variable, Actor Framework
Fundamentals, Malleable VIs, ... - and their VIs usually carry none.

This text said until that day "No `.lvproj` carries an in-VI block, so this is the only way they
appear at all", and the index read only `.vi` files and the exbins. So a search for the Shared
Variable API answered "no NI example", while `Data Communication\Shared Variable\Shared
Variable.lvproj` sat on disk: its six VIs have no block. `ExampleIndex.ProjectBlock` reads the
property, unescapes it, and cuts the block out with the same tolerant extractor. NI's own
`<nidna:ExampleProgram` start tag there is left unclosed, so the block opens at `<Title>`. The
cache format went to version 2, so an older index is rebuilt by itself.

## 2. The in-VI metadata block

A listed example carries this as **plain text inside the .vi binary**, so it is readable without
LabVIEW:

```xml
<ExampleProgram>
<Title><Text Locale="US">Scale TDMS Data.vi</Text></Title>
<Description><Text Locale="US">This example demonstrates how to create scaling information …</Text></Description>
<Keywords><Item>files</Item><Item>TDMS</Item><Item>scale</Item></Keywords>
<Navigation><Item>2997</Item></Navigation>
<FileType>VI</FileType>
<Metadata><Item Name="RTSupport">LabVIEW RT</Item></Metadata>
<ProgrammingLanguages><Item>LabVIEW</Item></ProgrammingLanguages>
<RequiredSoftware><NiSoftware MinVersion="13.0">LabVIEW</NiSoftware></RequiredSoftware>
</ExampleProgram>
```

**The `<ExampleProgram>` wrapper is optional, and assuming otherwise loses most of the corpus.**
Under `<LabVIEW>\examples`, 498 VIs carry `<Title>` and `<Description>` but only **180** wrap them;
the other 318 begin straight at `<Title>`. The first version of `ExampleIndex` anchored on the
wrapper and reported 373 examples where the correct answer is 808 — a miss of two thirds that
looked entirely plausible from the outside. `State Machine Fundamentals.vi` is one of the ones it
lost. Anchor on the earliest of `<ExampleProgram>`, `<Title>` or `<Description>`, close at the last
known closing tag.

Other observations worth keeping:

- As PLAIN TEXT, only a `.vi` carries the block - never `.lvclass`, `.lvlib`, `.vim` or `.ctl`. A
  `.lvproj` carries it ESCAPED, in its `NI.LV.ExampleFinder` property (71 of 200; §1). This line
  said "never `.lvproj`" until 2026-11-30: a search for the raw tag cannot see an escaped one.
- Fields are individually optional: 498 files have `<Description>`, 497 have `<Keywords>`, 397 have
  `<FileType>`.
- Keywords repeat verbatim — NI's own blocks list `files` twice — so de-duplicate.
- Descriptions contain markup (`<B>File Fragmented?</B>`), newlines and tabs. Strip and collapse.
- **The block is also the filter.** The 1702 VIs without one are subVIs and support code living
  inside an example's folder. Listing them buries the examples that are meant to be opened.

## 3. The external indexes — `.bin3` and `.bin4`

Some products register their examples in an external binary index and put **no block in the VI at
all**. **NI-DAQmx is the important one**: 56 examples under `NI\LVAddons\nidaqmx\1\examples\DAQmx`,
not one of them findable by scanning VIs, so a query for "DAQmx" came back empty while they sat on
disk.

There are 23 such files on this station. Nineteen are distinct — `aspt32`/`aspt64` and
`utf32`/`utf64` ship identical copies. Four are `.bin3` under `<LabVIEW>\examples\exbins` for
VIPM-installed packages (DQMH, MGI, Asciidoc), and **one sits outside any `exbins` folder** —
`examples\JKI\EasyXML\EasyXML.bin3` — so scan the examples tree recursively, not just `exbins`.
`.bin3` and `.bin4` are the same format.

### Format

A series of **parallel arrays**, each introduced by a big-endian `uint32` count followed by that
many records. Index *i* of every array describes the same example:

| # | Kind | Holds |
|---|---|---|
| 0 | text | bare file name, `Analog Input - Filtering.vi` |
| 1 | `PTH0` | path **relative to the `examples` folder**, `DAQmx\Analog Input\Analog Input - Filtering.vi` |
| 2 | text | empty in every file measured |
| 3 | numbers | navigation node ids into the `dtree` tree of §4 |
| 4 | text | the description |
| 5 | text | this file's keyword vocabulary — optional |
| 6 | numbers | per keyword, the indices of the examples carrying it — optional |

A text record is a `uint32` length then that many bytes. A `PTH0` record is the tag, a `uint32`
size, a `uint16` type, a `uint16` component count, then components each with a **one-byte** length
prefix.

> **Corrected.** This section previously said these files "use the same length-prefixed-string
> convention as `.mnu` — `!Analog Input - Synchronization.vi` is a `0x21` length byte before 33
> characters". That reading is wrong: `0x21` is the **low byte of a 4-byte big-endian length**, and
> the printable character before each name is an artefact of that. The one-byte convention does
> appear, but only inside `PTH0` components — two prefix widths in one file.

### Why the pairing is safe

Index alignment is a measurement, not an assumption. Across all 23 files: every name equals the
last component of its path, all 565 registrations resolve to a file that exists on disk, and the
descriptions match their example's subject. `ExternalExampleIndex` re-checks the name-against-path
rule at run time and **returns nothing at all** for a file that fails it — a mis-paired description
is worse than a missing one. Such a file is then named in the tool's output.

Of the 565 registrations only 143 are new: the rest duplicate examples that already carry an in-VI
block. Where both describe one example the block wins — it is authoritative and the only source
carrying `RequiredSoftware`.

Descriptions here carry markup too (`in the <b>RT CompactRIO Target</b> folder`), so they are
tag-stripped exactly like the in-VI ones.

## 4. The category tree

`<Navigation><Item>2997</Item></Navigation>` is a node id into `dtree*.dat` under
`…\Shared\Example Finder\1.0\BIN`. Those files are the Example Finder's **browse taxonomy and
keyword vocabulary — not an example list**; they contain no file names at all.

Layout, verified against `dtree875daq.dat` (142 518 bytes):

| Bytes | Content |
|---|---|
| `0x000000` | uint32 BE `0x00000e5c` = 3676, the node count |
| `0x000004`–`0x0000c7` | 49 words of `0xffffffff` |
| `0x0000c8`–`0x0072ee` | ~29 kB of uint32 tables — the tree edges, **not decoded** |
| `0x0072ef`–end | the string pool, length-prefixed as in a `.mnu` |

3813 strings, 1356 distinct; `General` appears 111 times, `CompactRIO` 103, `R Series` 100 — they
are tags on many nodes. The tree is cross-product: LabWindows/CVI and Multisim categories sit in
the same file. Localised variants (`de_`, `fr_`, `ja_`, `ko_`, `zhcn_`) are the same tree with
translated labels — identical header, identical string-pool offset.

The index does not read these files: category comes free from the folder path, which is what a
caller actually wants to see.

## 5. What the RPCs do and do not give you

The three tools below were REMOVED on 2026-12-21 with NI's gRPC tools (`docs/grpc-removal-plan.md`);
the measurements stay as the reason discovery is our own index.

`lvai_filter_example_search_candidates` — **not a search.** It takes paths you already have and
returns a description per path. Measured:

- empty input returns `{"examples": []}`, not the full corpus
- a path that does not exist is **dropped from the response without an error** — three paths in,
  two rows out. Count the rows or a typo looks like "no description"
- it works on **any** VI, not just examples: a `vi.lib` VI returned its description fine, because
  it reads the VI's own description property

That last point makes it complementary to this index rather than redundant. A VI with no
`<ExampleProgram>` block is not undocumented: `Queued Message Handler Fundamentals.vi` has no block
yet the RPC returns a full description for it.

`lvai_search_info_cache` — the only real search RPC, and on this station it **did not return** for
the term `TDMS`. First call hit the MCP timeout; a second found the service answering
`DeadlineExceeded` with 30 fresh `LabVIEW.exe` listeners all `Unavailable`. The service recovered
afterwards, so it blocks rather than breaks. The tool description warns only that the cache may be
*empty*; not returning at all is a different failure and the reason discovery has to be ours.

`lvai_monitor_example_searches` — a callback subscription, not a query. LabVIEW pushes
`searchString` + `guid`, we answer with chosen examples. It has no filter parameter and never
returns example paths.

## 6. Where the add-on's own code sits

For anyone wanting to go further: `FilterExampleSearchCandidates.vi` lives in
`gRPC Implementations.lvlib` inside

```
C:\Program Files\NI\LVAddons\lvai\26.3\Targets\win32\resource\AI\LV AI gRPC Service\LV AI gRPC Service.lvlibp
```

and is only dispatch. The work is next door in `LV AI Core.lvlibp`, which also exports
`Generate example search content.vi` (`jsonl string`, `include ads?`) — NI's own generator for the
whole example corpus, and `VI Info Cache.lvlib:SearchInfoCache.vi`, the implementation that hangs
above. See `docs/lvai-internal-vis.tsv`; the version folder must match the running LabVIEW
(`26.3` needs `MinimumSupportedLVVersion 26.3`, satisfied by 26.3f0 here) and the bitness must
match too.

Reaching into those is the back door described in `CLAUDE.md`. It is not needed for the index: the
source data is on disk.
