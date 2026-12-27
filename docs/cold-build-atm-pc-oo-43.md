# Cold build: ATM Producer/Consumer with classes and a user event, run 43 (2026-12-25)

Built in `C:\Temp\ATM_25_12_2026_Kalt_4` with 7ff46b52, Opus 5.6 and LabVIEW 2026 32-bit. Contract, notes, prompts and all
code were written anew, but by the SAME SESSION that had built runs 40 to 42 and had read the report of run 42. The bash calls of the
six agents name no folder of an earlier build. ONE run.

## 1. Result

Exec state 46/46, `mode=verify` 16 match and 0 differ, Caraya 30 cases / 61 assertions (store) and 35 / 103 (session) with 0
failures after the library, audit without errors (warnings: 8 typedefs without a description), no coercion dot on the main
VI's calls. Drive through the project 18 of 18 in two scenarios, after 50 of 50 by the main builder. No agent opened a
project; the orchestrator's two typedefs with a typedef inside did, before the agents started.

After the clock stopped: a missing `Accounts.txt` gives one error dialog (error 7, call chain, path), then goodbye text,
card released, VI ended.

- **Not checked**: real mouse clicks on the menu buttons (the clusters are signalled whole), typing key by key, a negative
  control. `ATM Messages` reads size 20 bold on the supplied panel, where the sheet says 14 point; not converted, not changed.
- The queue is released when the producer ends, not after both loops as the notes ask. The consumer has ended by then
  unless the producer itself fails.

## 2. Time

Folder created 17:35:10, delivered 17:50:53.

| phase | run 40 | run 41 | run 42 | run 43 |
|---|---|---|---|---|
| inputs, contract, classes, stubs, prompts, six agents spawned | 4:08 | 3:02 | 4:08 | 3:21 |
| builders, test agents, graft and drive | 9:48 | 8:09 | 8:45 | 10:23 |
| project list, library, folders | 0:42 | 0:24 | 0:14 | 0:32 |
| final checks | 1:38 | 0:55 | 1:34 | 1:27 |
| **total** | **16:16** | **12:30** | **14:41** | **15:43** |

**The store builder set the length.** It started at 17:38:25 and generated its first VI at 17:44:59. Three rounds of
shell searches took 90, 54 and 107 s of that: recursive `grep` over `experiments` and `scripts`, once with a `find` over the
National Instruments folder. It looked for `Spreadsheet String To Array`, Formula Node functions, `Error Cluster From Error
Code.vi` and case frames. Everybody else waited: the main builder 281 s in `mode=callees`, session 194 s, the test agents 175
and 108 s. A lookup that costs one agent 107 s costs the build 107 s when that agent is the one the others wait for.

Run 42 had found the same search in the main and session builders (107 and 33 s), and this run's prompt forbade it to
the main builder alone. It made no recursive search.

## 3. Tokens

| | run 40 | run 41 | run 42 | run 43 |
|---|---|---|---|---|
| agents: requests | 93 | 94 | 93 | 108 |
| agents: cache write / read | 1.02 / 14.8 M | 0.94 / 14.6 M | 0.98 / 14.6 M | 1.07 / 17.8 M |
| agents: output | 155 k | 136 k | 149 k | 143 k |
| agents: weighted (input 1, read 0.1, write 1.25, output 5) | 3.53 M | 3.32 M | 3.43 M | 3.82 M |
| orchestrator, weighted | 1.00 M | 1.09 M | 1.07 M | 1.13 M |
| **both** | **4.54 M** | **4.41 M** | **4.50 M** | **4.95 M** |

20 of the requests are `mode=callees`; each one that answers "not yet" is a model turn over the whole context.

## 4. New findings, all fixed the same day

1. **`mode=callees` answers `ready` for a VI that is BROKEN.** `Change Balance.vi` was written at 17:45:21 with an undefined
   Formula Node function (`rint`), and `lvai_generate_vi` answered `ok: false`, `executable: false`. The file was no stub and had
   the contract's pane, so in the same second all waiting agents got `ready`. The repair came at 17:46:03. In between the
   session suite ran 10 failures, the store suite 3 ("VI not in an executable state"), and the session's driver was refused
   (`execState 0`). Each agent examined it and repeated the run. The check reads files only, and a file does not say that it is
   broken; the generating tool knows it. FIXED: the tools that read an execution state note it for the file as it stands
   (`ViVerdicts`), and `mode=callees` answers `broken`, or `generating` until the call that writes the VI ends
   (`docs/build-contract.md` §8b).
2. **Agents search the source tree for examples** (section 2). EIGHT agent definitions named a folder under
   `experiments`, which does not ship (this list said three first). The cause lies elsewhere, though: only the VI generator
   and the VI editor were told of `scripts/aixml-skeletons`, which hold nearly every shape the class agent searched for.
   Only a Formula Node and `Trim Whitespace` were missing. FIXED: the references are gone, every agent has a section
   "Where to look things up - only what ships", `lvai_aixml_reference` with no arguments prints the index's path, the
   skeleton `clean-key-and-round.xml` holds the two missing shapes, and `PluginAgentTests` fails when an agent names a
   folder that does not ship.
3. `lvai_set_class_description` answered `noActiveProject` when LabVIEW held the class and no project was active; `route: "file"`
   then worked. An agent in a parallel build may not open a project, so the default route ends in an error there. The hold was
   a PASSING one, another agent's test run: refused at 16:46:32, written at 16:46:39. FIXED for this tool,
   `lvai_move_to_folder` and `lvai_set_member_scope`: such a hold is waited out for up to 10 s, and where no project is
   active the file is written once it is free, else the answer is `ownerInMemory`.
4. `lvai_set_vi_descriptions` answered `ok: false` for a VI it had written and verified, because ANOTHER agent's test files
   changed under the VI's folder during the call (`otherFilesChanged`). FIXED: they are reported, and `ok` is about the VIs
   the call was asked to write.
