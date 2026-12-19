# Cold build: ATM Producer/Consumer with classes and a user event, run 10 (2026-12-18)

The CLD ATM exam (100928D-01), built COLD in `C:\Temp\ATM_18_12_2026_PC_OO`: template and PDF
from `C:\Temp\cld-sample-exams\ATM (100928D-01)`, `spec.txt` extracted fresh (`pdftotext`),
`panel.xml` exported fresh, `spec-notes.txt`, `build-contract.json` and `BUILDER-RULES.md`
written new - unlike run 9, which copied run 8's contract. The orchestrator knew the earlier runs'
design (it read run 9's report first), so the design decisions themselves cost little. ONE run.

## 1. Result

| item | result |
|---|---|
| contract | 18 VIs, 8 messages, 6 named types; `mode=plan` ok on the first try, written by a 150-line Python generator (`Scratch\make_contract.py`) |
| stubs | 17/17, class members listed |
| exec state | 26/26 after the library |
| verify | 17 match, 0 differ |
| Caraya | 6 test VIs, 46 tests, 0 failures before and after the library; each suite 4 s |
| drive of a copy | 24/24 (whole session) and 4/4 (typing resets the 10 s timeout, then it ends); the VI ends by itself |
| library | `ATM.lvlib`: 2 classes, 4 public VIs, 1 private, folders Classes/Queue/UI |
| audit | 0 errors; 1 warning (the hand-written `.lvproj` lacked `NI.LV.All.SourceOnly`, added) |
| data files | `ATM accounts.txt` and `Accounts.txt` unchanged by hash |

## 2. Time

| phase | clock | minutes |
|---|---|---|
| request, LabVIEW start (30 s), folder, spec, panel | 16:30:47 - 16:31:31 | 0.7 |
| spec notes, project, contract (class agent in parallel from 16:33:11, 80 s) | - 16:34:37 | 3.1 |
| stubs, prompts, six agents spawned | - 16:35:35 | 1.0 |
| builders and test agents, parallel | - 16:42:30 | 6.9 |
| graft and bind | - 16:43:12 | 0.6 |
| description, two drive scenarios of a copy | - 16:44:30 | 1.3 |
| project list, library, folders | - 16:45:29 | 1.0 |
| final checks (exec state, two suites, verify, audit) | - 16:46:14 | 0.75 |
| **request to delivered** | | **15.5** (run 9: 14.6 with a copied contract, run 8: 19.3) |

Agents (wall / output tokens): session 6.8 min / 51 k, tests-session 6.9 / 23 k, main 8.2 / 38 k
(two phases, idle in between), tests-store 4.3 / 24 k, store 3.2 / 21 k, ui 2.5 / 17 k, classes
1.5 / 3 k. All agents: 210 requests, 221 k output tokens, 1.26 M cache write, 38.9 M cache read
(orchestrator included).

## 3. Where the time goes

- **The model writes; LabVIEW waits.** Tools took 4.8 of 33.4 agent minutes (14 %; run 9: 30 %).
  `lvai_generate_vis` 5-26 s per group, `lvai_run_caraya_tests` 4 s (run 9: 20-33 s).
- **The critical path is ONE builder**: `session` wrote seven class methods in 51 k output tokens
  (6.2 model minutes); `tests-session` and the graft waited for it. `ui` was done after 2.3 min,
  `store` after 2.9.
- **The graft waits for every agent**: the main scaffold was ready at 16:39:51 and grafted at
  16:42:35, because a graft must not overlap another agent's LabVIEW call.
- **Preparation (4.8 min)** is mostly the orchestrator writing notes, contract and six prompts.
  A contract GENERATOR (helper functions for the error terminals and the 4815 slots) instead of
  hand JSON kept it to 3 minutes and passed `plan` at once.

## 4. Findings

1. **A registration race the tools did not see.** The main scaffold generated the first Display
   (after `Initialize`) with no data dependency on `Register For Events`; the first Display could
   be lost and the panel would start without the Welcome text and disabled controls. Validation,
   `lvai_check_aixml` and `execState` passed; the orchestrator read the report and sent a fix
   (2 min of the main agent, off the critical path). A lint rule - a `Generate User Event` that
   does not depend on every `Register For Events` of the same event - would catch it.
2. **The orchestrator's `lvai_connector_pane pattern=` lookups armed `ParallelCalls`**: the class
   agent's project close was refused once (`projectChangeWhileParallel`). A pattern lookup uses no
   LabVIEW and should count as a read (`ParallelCalls.ReadOnly`).
3. **`lvai_create_class` takes no object field**: the class agent created ATM Session empty and
   added the object field and the 12 scalars in two more calls.
4. **The graft drops the main VI's description** (known since run 8): `lvai_set_vi_descriptions`
   is still not in the vi-generator's roster; the orchestrator set it.
5. **`lvai_lvproj_reference` §2's minimal project has no `NI.LV.All.SourceOnly`**, so the audit
   warns on every hand-written project.
6. Two `lvai_add_vis_to_project` calls on ONE `.lvproj` sent in one message both landed (14
   entries). Whether the tool serialises them was not checked; sequential is the safe order.
7. `tests-session`'s first `lvai_generate_vis` was refused by the composer ("net crosses a diagram
   boundary without a tunnel"): about 1 min. The test agents again opened with lookups of Caraya
   shapes (one shell call of 33 s) - the table-driven Caraya skeleton proposed in run 9 is not
   written yet.

## 5. Ideas, by expected effect

Estimates, not measured.

| idea | saves | risk |
|---|---|---|
| split the largest builder (here `session`, 7 methods) in two by call graph | 2-3 min of the critical path | two agents on one class: separate VIs, one class file listed by the stubs already |
| table-driven Caraya skeleton in `scripts/aixml-skeletons` | 0.5-1 min per test agent | none known |
| `lvai_create_class` with object fields in `classFieldsJson` | 2 calls, ~20 s | - |
| `lvai_set_vi_descriptions` in the vi-generator roster | one orchestrator call | - |
| lint rule for a user event generated before its registration | a defect found before the run | false positives where the order comes from elsewhere |
| `lvai_connector_pane` without `viPath` counted as a read | one refused close | - |
| SourceOnly in the §2 skeleton | one audit warning, one hand edit | - |
| graft as soon as the main scaffold's callees are real, with test runs paused | up to 2 min | a dialog or crash stops every agent |

## 6. An agent's starting context, and what the low-risk cuts did (2026-12-19)

A vi-generator agent started at 139 k tokens. Estimated at about 3 characters per token, which fits
all three agent types measured here within 2 k: the tool definitions of its 50 lvai tools
(155 k characters, ~40-50 k tokens), the agent file (108 k, ~33 k), `CLAUDE.md` and `MEMORY.md`
(81 k, ~25 k), and Claude Code's own prompt and built-in tools (the rest). That subagents receive
`CLAUDE.md` is inferred from these numbers, not observed.

The low-risk cuts, done the same day:

| cut | characters before | after | per vi-generator agent |
|---|---|---|---|
| shared `backend` parameter text, one sentence (34 tools of the roster) | 14.5 k | 8.5 k | -6 k |
| `helperAixmlPath`/`helperViPath`/`regenerateHelper` texts, "Internal ... Omit it." (67 parameters) | 4.8 k (all tools) | ~3.2 k | -1 k |
| "until <date> this rule said ..." clauses out of `CLAUDE.md` (57 edits; verbatim copy in `docs/claude-md-archive.md`) | 72.9 k | 69.8 k | -3.1 k |
| **together** | | | **about -10 k characters, ~3 k tokens (~2 %)** |

The estimate before the cut was 8-10 k tokens; it counted whole lines that mention a date, but
most of those lines carry the rule itself, and only the history clause could go. Second round, the same day: the four sections every agent carries (AIXML backend, diagram size,
comments and one shared LabVIEW, the grpc-only call route) rewritten to their rules - all eight
agents 531 k -> 481 k characters, vi-generator 108.2 k -> 100.7 k; eight `backend` appendices that
only named helper arguments or "LabVIEW must be running" removed; the last "as before <date>"
remnants gone. Tool texts of the vi-generator roster 154.9 k -> 147.5 k. Together with the first
round about -18 k characters, ~6 k tokens (~4 %) per vi-generator agent. The tool descriptions
themselves hold only 5.8 k characters of history across all 139 tools; the rest is operative.

**Subagents DO receive `CLAUDE.md` and `MEMORY.md`** (measured the same day): a
`labview-vitester-unit-test` probe told to call no tool - its transcript has none - quoted
`CLAUDE.md`'s first heading, its `allowedNetworkHosts` rule, the restart call, and the title of a
`MEMORY.md` entry. It started at 78 k tokens, of which `CLAUDE.md` is about 20 k.

**`omitClaudeMd: true` in every agent's frontmatter removes BOTH** (measured after a client
restart, same probe, same questions, again no tool call): `CLAUDE.md` and `MEMORY.md` were
"NOT IN CONTEXT", the agent's own sections still there, and the probe started at 41.7 k tokens
instead of 78 k - 36 k less, more than the ~22 k the two files were estimated at. The rest is not
attributed: the restarted server also served round two's shorter tool texts. What remains
large is what was left alone on purpose: the tool descriptions themselves and the conditional phases of the agent
files.
