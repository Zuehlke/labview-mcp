# Cold build: ATM Producer/Consumer with classes and a user event, run 11 (2026-12-19)

The same build as run 10 (`docs/cold-build-atm-pc-oo-10.md`), in `C:\Temp\ATM_19_12_2026_PC_OO`,
to measure what the shorter agent context of 2026-12-19 changed: shorter tool texts, rewritten
shared agent sections and `omitClaudeMd: true` (no `CLAUDE.md`, no `MEMORY.md` in any agent).
To isolate the agents, everything they read was the SAME as in run 10, byte for byte: `spec.txt`
(fresh `pdftotext`), `panel.xml` (fresh export, identical), `spec-notes.txt`, `BUILDER-RULES.md`,
the contract (run 10's generator, paths changed; identical apart from them) and the seven agent
prompts. So the orchestrator's preparation was fast and is NOT comparable. ONE run each.

## 1. Result

| item | run 10 | run 11 |
|---|---|---|
| stubs | 17/17 | 17/17 |
| exec state | 26/26 | 27/27 (one more test VI) |
| verify | 17 match | 17 match |
| Caraya | 10 + 36 tests, 0 failures | 8 + 24 tests, 0 failures, before and after the library |
| drive | 24/24 and 4/4 | 24/24 and 4/4, same scenarios |
| audit | 0 errors, 1 warning | 0 errors, 0 warnings (SourceOnly now in the hand-written project) |
| orchestrator fix to the main scaffold | 1 (registration race, ~2 min) | **none**: `Enqueue Initialize` takes `Register For Events`' error out, unasked |
| data files | unchanged | unchanged by hash |

## 2. Time

| phase | run 10 (min) | run 11 (min) |
|---|---|---|
| request to agents spawned (LabVIEW start, inputs, contract, classes, stubs) | 4.8 | 2.6 (inputs copied; not comparable) |
| builders and test agents, parallel | 6.9 | 6.4 |
| graft and bind | 0.6 | 0.6 |
| description, drive | 1.3 | 1.6 (a broken drive copy of the orchestrator's, see 5) |
| project list, library, folders, final checks | 1.75 | 1.5 |
| **request to delivered** | **15.5** | **13.1** |
| **agents spawned to delivered** (the comparable part) | **10.7** | **10.5** |

Per agent, wall minutes: classes 1.5 -> 0.9, main 8.2 -> 7.5 (run 10 includes the race fix),
store 3.2 -> 2.9, session 6.8 -> 6.6, ui 2.5 -> 2.6, tests-store 4.3 -> 4.5, tests-session 6.9 -> 6.3.
The model writes and LabVIEW waits, as in run 10; a smaller context changes that little.

## 3. Tokens and context

| per agent at its first request | run 10 | run 11 | |
|---|---|---|---|
| vi-generator (main, store, session, ui) | 139 k | 101 k | -38 k |
| caraya (both test agents) | 113 k | 75 k | -38 k |
| class-generator | 165 k | 126 k | -39 k |

| all seven agents | run 10 | run 11 |
|---|---|---|
| requests | 137 | 140 |
| output tokens | 177 k | 192 k |
| cache read | 23.3 M | 18.6 M (-20 %) |
| cache write | 1.03 M | 1.22 M (+19 %) |
| tool calls (failed) | 184 (3) | 189 (3) |

**The cache write went UP for a reason that is not the context**: run 10 spawned the six agents
one after another, about 5 s apart, and every agent after the first READ the shared ~103 k prefix
from the cache (its first request wrote 35 k). Run 11 spawned all six in ONE message: they started
in the same second, none found the other's prefix, and each wrote its whole ~100 k. Spawning
same-type agents a few seconds apart is worth ~65 k cache write per agent.
Output tokens vary by +-15 % per agent between runs (main +7 k, tests-store +6 k, store -1 k); with
one run each that is noise, not a trend.

## 4. What is less clear without `CLAUDE.md`

Every lookup of all seven agents was read from the transcripts and compared with run 10.

1. **`class=` on a class constant is not in the Caraya agent.** `CLAUDE.md` carried it ("A
   DYNAMIC DISPATCH INPUT IS A REQUIRED TERMINAL ... named with `class=`"); the Caraya agent file
   names `UDClassInst` but not `class=`. Both test agents looked it up with `lvai_aixml_reference`
   (one call each, found at once). Cheap, but a real gap.
2. **How to compose a class method on pylabview is not in the vi-generator or vi-editor agent.**
   `CLAUDE.md`'s "ON pylabview A CLASS METHOD IS COMPOSED IN ONE PASS" (`_name="X.lvclass\3AM.vi"`,
   `ref{UDClassInst}` with `class=`, `connection="dynamic"`, `Call Parent Class Method`, the
   `.lvclass` listing) has no counterpart there. This build did not show it because
   `BUILDER-RULES.md` names the shape; a vi-generator asked for a class method WITHOUT a contract
   would have to find it.
3. **A Caraya agent read the server's source**: `tests-session` grepped `src\` and read
   `TestTools.cs` to see how a generated test wires `Define Test` and its assertion labels. Not
   caused by `CLAUDE.md` (it never held that), and run 10 read `docs/labview-unit-testing.md` for
   the same question instead - but a plugin user's agent has no `src\`. The table-driven Caraya
   skeleton proposed in runs 9 and 10 would answer it.

Nothing else: no rule of `CLAUDE.md` was broken, no refusal or failure traces to it, and the lookups
otherwise match run 10 (skeletons, `lvai_aixml_reference` batches, `lvai_vi_terminals`).

## 5. Other findings

- **The registration race of run 10 did not recur**, without the fix message. One run; the
  vi-generator's rules on it did not change, so this is not attributed to the shorter context.
- **A drive copy in a subfolder is broken**: the orchestrator copied the main VI to
  `Scratch\drive\`; its callees are linked relative to it and were missing (execState 0, seven
  missing subVIs). The original VI was driven instead, with `Accounts.txt` saved before and put
  back after (hash checked). Run 10's copy at the same place ran, because the classes and subVIs
  were already in memory then.
- `tests-store` split its Apply test VI in two to stay inside the 10-stage diagram budget.
- The graft again dropped the main VI's description; the orchestrator set it.
