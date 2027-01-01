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

**The ATM was repeated with these changes, §4; Boiler and Sprinkler were not.**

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
