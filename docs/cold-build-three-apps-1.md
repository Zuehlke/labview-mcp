# ATM, Boiler and Sprinkler in a row (2026-12-31)

Three producer/consumer applications built one after the other on LabVIEW 2026 with the server of v4.3.1
(`main`), then the build tools improved from what the three transcripts showed.

**How cold these runs are.** LabVIEW was restarted, the folders were new, every VI was generated. The build
CONTRACTS and design notes were taken over from earlier runs of the same applications, so the times hold no
reading of the specification and no design. They compare with each other, not with a first build.

## 1. Times

| | ATM (run 19) | Boiler | Sprinkler |
|---|---|---|---|
| first message to finished | **8:08** | **6:28** | **6:51** |
| before | 8:54, 8:12, 9:10, 8:10, 9:05 (runs 14-18) | 16:40 (2026-12-08) | 7:35, 10:17 (runs 4, 3) |
| agents | 7 | 6 | 4 |
| VIs executable, panes matching | 22/22, 21 | 15/15, 14 | 12/12, 11 |
| tests, failures | 453 assertions, 0 | 424 assertions, 0 | 64 tests, 0 |
| closing step (`lvai_finish_build`) | 41.3 s | 59.8 s | 42.7 s |
| requests, output tokens | 106, 190 k | 83, 132 k | 75, 109 k |
| cache read, cache write | 17.2 M, 1.06 M | 13.6 M, 0.55 M | 14.2 M, 0.62 M |

The Sprinkler's time holds a first drive of mine that read an indicator under a wrong name and was repeated, and
an agent spawned late. ATM lies inside the spread of its earlier runs: nothing measured says it became faster.
Every application was driven through its panel after the build; each drive passed.

## 2. What was changed

Each point is generic: none names an application.

| Seen in the builds | Change | Measured |
|---|---|---|
| the closing step's library and its new test runner waited for each other in LabVIEW | the runner is written in files only (`GenerationSchedule.LabviewDeferred`, `StaleInMemoryGuard.NeverOpened`); its state is read with the others | below |
| plain VIs went through LabVIEW as soon as one class was added with them | `lvai_add_to_library` adds `.vi` and `.ctl` in the file first, only the classes through LabVIEW (`addedInFile`) | library step 31.6 -> 26.6 s |
| files of a library were composed one after another | they are composed at once | 20 files 6.3-7.2 s -> 2.8-3.5 s, three runs each |
| classes were created by hand before the stubs | contract key `classes`; `lvai_generate_contract_stubs` creates them | both Sprinkler classes 7.4 s inside one call |
| two agents of one build regenerated a VI over a comment of 46 and 51 characters | the limit is 120: the composer sizes the box (`docs/diagram-comments.md`) | rendered whole at 47, 75, 89, 101, 120 |
| `refnum out` of `Write to Text File` fed by a PATH, wired to `Close File`, loaded broken | the composer types it as a file refnum | the VI runs and writes the file |
| terminal names of nodes without a table in the reference were searched by hand | `lvai_aixml_reference node=` answers them from the shipped lists | - |
| `Reinitialize All To Default` was not found (`Default Vals.Reinit All`), and in a list of names the miss was not said | `lvai_vi_server_reference` answers abbreviations, and names each term that found nothing | - |
| the generated runner's composer report was most of a 10.5 k character answer | left out when the runner was generated | - |
| broken by-products in `Scratch` were listed as `callersLeftBroken` | counted as `scratchLeftBroken` | - |

**The closing step**, on copies of the Sprinkler rebuilt from its AIXML, 64 tests and 0 failures each time:

| | library | runner | whole call |
|---|---|---|---|
| before | 31.6 s | 21.4 s | 44.6 s |
| plain items in the file | 26.6 s | 18.3 s | 38.7 s |
| and composed at once | 27.2 s | 23.6 s | 40.0 s |
| and the runner's state deferred | 22.2 s | 19.5 s | 36.4 s |
| and LabVIEW not asked about the new runner | 17.1 s | 3.9 s | **31.8 s** |

One run each, so a difference of a second or two means nothing. Alone, the library step took 17.3 s: 2.5 s for
nine plain items and 14.8 s for two classes through LabVIEW. Those 14.8 s are what is left to win.

**All three were repeated with these changes: the ATM in §4 and §5, Boiler and Sprinkler in §6.**

## 3. Seen and not changed

- FIXED 2027-01-01: a test VI or a panel VI wider than the budget is generated again, up to 60 s in one agent (2149 to
  2279 px). The layout and the composer take the width out themselves now (`docs/diagram-size.md` §7, "TOO WIDE"): of five such
  VIs composed again from the text their agents wrote first, four fit.
- An ARRAY typedef as a class field goes through LabVIEW, about 6 s.
- `lvai_check_build_contract` answers 128-148 k characters over one build, `lvai_create_class` 11.6 k.
- `lvai_generate_vis` refuses an entry whose callee stands AFTER it in the list; it could order them itself.
- `lvai_running_vi steps` finds a wrong control name only when the step runs, at the price of the scenario.

## 4. The ATM again with the changes (run 20, 2027-01-01)

Same contract, LabVIEW restarted, the server of `9aa3452a`, the export cache warm before the clock started.

| | run 19 | run 20 |
|---|---|---|
| last agent finished | 7:03 | 7:19 |
| `lvai_finish_build` answered | 7:48 | 8:06 |
| application driven, files audited | **8:08** | **8:51**, 32 s of it a suite run again (below) |
| requests, output tokens | 106, 190 k | 93, 160 k |
| cache read, cache write | 17.2 M, 1.06 M | 14.4 M, 0.84 M |
| VIs executable, panes matching | 22/22, 21 | 22/22, 21 |
| tests | 453, 0 failures | 456, 0 failures at the third run |

**It did not become faster**, and it used 16 % fewer output tokens. One run each. The user worked in Chrome during
run 20, which makes the two runs unequal: the first two suite runs had Chrome in front and failed the two `Key Focus` rows of
`Test Update Panel`; with LabVIEW in front the same rows passed twice.

The closing step, ms:

| | library | runner | tests | execState | contract | whole |
|---|---|---|---|---|---|---|
| run 19 | 15760 | 8401 | 17331 | 6386 | 5965 | 41277 |
| run 20 | 4873 | 4158 | 28866 | 10387 | 8644 | 46723 |

The library and the runner gained 15 s, as on the copies; the steps that need LabVIEW lost 18 s. What is left:

- **The suite runs for about 1 s of its 25 s.** In all three runs of `Run All Tests.vi` the first test's time stamp
  comes 24 to 27 s after the start and the last one 1.1 s later, also with LabVIEW in front and nothing else going on. What
  LabVIEW does before was measured the same day: Caraya looks for the tests once per path,
  each time through the test's whole hierarchy on disk. The runner hands over VI references
  now: 23.6 s -> 3.2 s for the same 456 tests (`docs/labview-unit-testing.md` §4a).
- **A too wide test VI was still generated three times**: `Test Update Panel` 2669x925, 2356x1068, then 1908 with two
  helpers taken out, about 50 s in its agent. Its chain has 18 stages, 14 of them in the loop (1548 px), so the table of cases
  (465 px) over the code would not have been enough for the first. The second was 1068 px high, so a table over it
  would break the height budget; that this is why it stayed is read from the numbers, not tested.
- The agent of the main VI waited 140 s for the session VIs, and its tail after the graft was the end of the build.

## 5. The ATM with the faster suite start (run 21, 2027-01-01)

Same contract as run 20 (byte for byte apart from the folder name), LabVIEW restarted, export cache warm, the server of
`e6e06a70`.

| | run 19 | run 20 | run 21 |
|---|---|---|---|
| last agent finished | 7:03 | 7:19 | **6:51** |
| `lvai_finish_build` answered | 7:48 | 8:06 | **7:13** |
| application driven, files audited | 8:08 | 8:51 | **7:27** |
| requests, output tokens | 106, 190 k | 93, 160 k | 99, 194 k |
| cache read, cache write | 17.2 M, 1.06 M | 14.4 M, 0.84 M | 16.8 M, 0.87 M |
| VIs executable, panes matching | 22/22, 21 | 22/22, 21 | 22/22, 21 |
| tests | 453, 0 failures | 456, 0 failures at the third run | 423, 0 failures at the first run |

The closing step, ms:

| | library | runner | tests | execState | contract | whole |
|---|---|---|---|---|---|---|
| run 20 | 4873 | 4158 | 28866 | 10387 | 8644 | 46723 |
| run 21 | 4161 | 3692 | 5939 | 8325 | 7035 | 20077 |

**84 s faster than run 20, 41 s faster than run 19.** What is ours and what is not:

- 27 s come from the closing step, 23 s of them from the suite's start. The agents' own suites start faster too: accounts 4.1 s,
  session 2.6 s, panel 3.7 s.
- 32 s are the suite run again in run 20 because Chrome was in front. That was an accident of run 20, not a gain of run 21.
- The rest, about 25 s, is the spread between two runs of the same agents. One run each.

What is left, in the order of what it cost the END of the build:

- **About 54 s for quotation marks that should not be there.** The suite of the session tests was green at 10:53:50 UTC. Its
  agent had written scalar string constants as `value="&quot; - Amount&quot;"`, so the labels carried the quotes; it
  generated three VIs again and ran the suite again, until 10:54:44. In an ARRAY constant an item in quotes is right, in a
  scalar the quotes are text. Nothing in `lvai_generate_vis` said so.
- **`Test Update Panel` was too wide once more**: 2728 x 854 px, then 2006 x 649 with one helper taken out. Its two loops stand side
  by side (1296 and 572 px) with the table of cases (465 px) in front.
- The agent of the main VI waited 81 s for the session VIs (140 s in run 20). It was not the end of the build this time.
- FIXED for the next build: a scalar string whose whole value stands in double quotes is the warning `stringValueQuoted` of
  `lvai_check_aixml` and of every generating tool (`docs/aixml-reference.md`). Of 1683 string values in the export cache none is hit.

## 6. Boiler and Sprinkler again (2027-01-01)

The contracts of 2026-12-31 with one addition, the key `classes`: the classes were created by hand before and now come with the
stubs. LabVIEW restarted before each, the server of `e6e06a70`, which does not have the quotes warning yet. One run each.

| | Boiler before | Boiler now | Sprinkler before | Sprinkler now |
|---|---|---|---|---|
| last agent finished | - | 8:28 | - | 5:26 |
| `lvai_finish_build` answered | - | 9:13 | - | 5:58 |
| application driven, files audited | 6:28 | **9:19** | 6:51 | **6:04** |
| closing step | 59.8 s | 39.0 s | 42.7 s | 26.2 s |
| requests, output tokens | 83, 132 k | 82, 139 k | 75, 109 k | 61, 107 k |
| cache read, cache write | 13.6 M, 0.55 M | 13.3 M, 0.73 M | 14.2 M, 0.62 M | 11.0 M, 0.53 M |
| VIs executable, panes matching | 15/15, 14 | 16/16, 14 | 12/12, 11 | 13/13, 11 |
| tests, failures | 424, 0 | 454, 0 | 64, 0 | 100, 0 |

Both applications were driven through their panel (4 of 4 expectations each), both audits have 0 errors, and no dialog was raised.

The closing step, ms:

| | library | runner | tests | execState | contract | folders | whole |
|---|---|---|---|---|---|---|---|
| Boiler | 27437 | 2787 | 4101 | 5346 | 4711 | 1819 | 39041 |
| Sprinkler | 18665 | 2923 | 2229 | 3387 | 3311 | 1610 | 26208 |

**The closing step is 21 s and 17 s faster; the Sprinkler as a whole is 47 s faster, the Boiler 2:51 SLOWER.** The Sprinkler's old
time held a repeated drive and a late agent, so not all of its 47 s are ours. The Boiler's loss is ONE agent: the five others were
done 5:07 min after the start, the agent of the log tests came 3:21 min after them:

- **2:01 min in a shell search.** It ran `grep -rla` for a string VI over the whole `vi.lib` and waited for the 120 s limit. Its
  output was read only after the test files were written, without that VI. Its agent file forbids exactly this
  search ("NEVER search for an example by shell", since 2026-12-25), so the rule is there and was not kept.
  FIXED the same day at its cause: the agent had the VI's NAME from `lvai_palette_index`, and `lvai_vi_terminals` wanted
  a path. It takes the name now (`find_vi.py`, the composer's own resolver), 1 s instead of a search that had not ended after
  120, and its ready Call escapes the quotes of `regular expression ("")`, without which the pasted text was no XML.
- **One minute for a test VI that was too wide**: `Test Log File` 2460 x 570 px, generated again with 2072 x 831 (24 s and 43 s of
  generating). The widest pieces of the row are a loop of 1089 px and the table of files, 465 px.
- 10 s for an `Index Array` with two index inputs whose output had to be written by hand (`outputsNotDerivable`).

Without the search the Boiler would have ended at about 7:20, still later than before, and nothing
measured says why: one run each.

**In the Sprinkler the first run of the closing suite ended with error 1 in Caraya's `Send Test Event.vi` and no report**, and
`lvai_finish_build` ran it once more: 100 of 100, 1.3 s lost. It is the known case of `docs/labview-unit-testing.md` §4b.

What is left in the closing step is the library: 27.4 of 39.0 s and 18.7 of 26.2 s, the classes that go through LabVIEW.

## 7. The Boiler once more, with names instead of paths (2027-01-01)

The contract of §6 byte for byte apart from the folder name, LabVIEW restarted, the server of `d905ada2`. One run.

| | §1 | §6 | now |
|---|---|---|---|
| last agent finished | - | 8:28 | 6:30 |
| `lvai_finish_build` answered | - | 9:13 | 7:17 |
| application driven, files audited | 6:28 | 9:19 | **7:24** |
| closing step | 59.8 s | 39.0 s | 40.8 s |
| requests, output tokens | 83, 132 k | 82, 139 k | 83, 132 k |
| cache read, cache write | 13.6 M, 0.55 M | 13.3 M, 0.73 M | 12.7 M, 0.68 M |
| VIs executable, panes matching | 15/15, 14 | 16/16, 14 | 16/16, 14 |
| tests, failures | 424, 0 | 454, 0 | 307, 0 |

Driven 4 of 4, audit 0 errors. **No agent searched `vi.lib`.** `lvai_vi_terminals` was asked four times, each time with a name; three
answers came after 1 to 3 s, the fourth after 44 s, for the reason below. `Test Log File` was too wide once more (2458 px) and
cost three further generations, 42 s.

**All agents stood still for about 100 s, because LabVIEW was busy with itself after its restart.** The first generation of each
took 104 to 133 s (55 s for the one that came last) where §6 had 10 to 25 s; the files of the layout step stop at 14:56:07 and go on at 14:57:40.
LabVIEW had been started at 14:53:23. Replayed with a fresh server and the same AIXML, five calls at once:

| | LabVIEW | the calls |
|---|---|---|
| right after a restart | one core busy, about 20 000 file operations a second for 2:14 min, before the first VI was generated as well; the Python workers idle | not finished after 100 s |
| the same LabVIEW, quiet | - | all answered after 24.6 s |

Two of the five calls of the second replay answered `outcomeUnknown` (jobs of the first one, which was cut off) and generated nothing,
so the 24.6 s are those of two batches. What LabVIEW does there is not proven. Its log of that time is full of add-ons
loading: `jki-dragon-provider.lvlibp`, `JKI SDP.lvlibp`, NI's `LV AI` libraries. Nobody tried a start without them.

What it means:

- **`ready` of `lvai_ensure_labview` says that LabVIEW answers, not that it is quiet.** A build that starts right after it pays for the
  rest of the start. How much of the earlier runs' times was this is unknown; nothing measured it.
- For the END of this build the wait was worth roughly 40 s: the last agent's first generation took 55 s.
