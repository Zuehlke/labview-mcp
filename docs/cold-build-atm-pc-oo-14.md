# Cold build: ATM Producer/Consumer with classes and a user event, run 14 (2026-12-20)

Run 13 again (`docs/cold-build-atm-pc-oo-13.md`), in `C:\Temp\ATM_20_12_2026_PC_OO_2`, on branch
`feat/aixml-expansion` at commit 84efe03f, which writes what agents copy in the SHORT form:
- `<Call>` skeletons (contract slice, `lvai_vi_terminals`) carry no `outputs`; the output names
  come apart as `outputTerminals`;
- the skeleton files and the reference's authoring examples are short;
- the agents' symbol example is short, and the caraya and lunit agents no longer say `outputs` is
  REQUIRED.

The client was restarted, so the server and agent files were that commit's. A plan call answered
`{call, outputTerminals}`.

Everything else was run 13's, byte for byte apart from the folder name:
- inputs, contract, the seven agent prompts, GRAFT NOW, the two drive scenarios and the final
  steps;
- agents spawned one per message, a few seconds apart.

LabVIEW was already running with nothing of an earlier build (`restart: "ifNeeded"` did nothing).
In run 13 it was started cold (0.7 min). ONE run each.

## 1. Result

| item | run 13 | run 14 |
|---|---|---|
| stubs | 17/17 | 17/17 |
| exec state | 26/26 | 27/27 (one more test helper) |
| verify | 17 match | 17 match |
| Caraya | 16 + 12 tests, 0 failures | 7 + 14 tests, 0 failures, after the library |
| drive | 24/24 and 4/4 | 24/24 and 4/4, same scenarios |
| audit | 0 errors, 0 warnings | 0 errors, 0 warnings |
| orchestrator fix to any VI | none | none |
| `outputsNotDerivable` or any refusal of a short document | none | none |

The store tests cover the same cases as before. This time each case is ONE assert of a whole
cluster, so 7 tests stand where there were 16.

## 2. Time

| phase | run 13 (min) | run 14 (min) |
|---|---|---|
| request to six agents spawned | 3.1 (incl. LabVIEW cold start 0.7) | 1.5 |
| builders and test agents, parallel (first spawn to last report before the graft) | 6.4 | 6.2 |
| graft, bind, description | 1.3 | 1.4 |
| drive | 0.9 | 0.8 |
| project list, library, folders, final checks | 1.6 | 1.3 |
| **request to delivered** | **12.7** (12.0 without the LabVIEW start) | **11.0** |

Per agent, start to report (run 12 -> 13 -> 14):

| agent | run 12 | run 13 | run 14 |
|---|---|---|---|
| ui | 2.1 | 2.6 | 1.8 |
| store | 3.0 | 3.5 | 2.4 |
| tests-store | 3.9 | 4.2 | 3.0 |
| main phase 1 | 5.1 | 4.8 | 4.6 |
| session (the critical path) | 6.4 | 6.7 | 5.9 |
| tests-session | 6.6 | 7.0 | 5.7 |

Every agent was faster than in both earlier runs.

## 3. Tokens and the AIXML the agents wrote

| all seven agents | run 12 | run 13 | run 14 |
|---|---|---|---|
| requests | 150 | 157 | 143 |
| output tokens | 172 k | 169 k | 168 k |
| cache read | 20.3 M | 22.1 M | 19.8 M |
| cache write | 0.77 M | 0.81 M | 0.77 M |
| tool calls (failed) | 177 (1) | 198 (0) | 185 (1, a shell `find`) |
| characters sent through Write | 149 k | 173 k | 130 k |
| AIXML per element (Write content / elements) | 156 chars | 143 chars | **117 chars** |
| `uid_parent` attributes written | 1 762 | 0 | 0 |
| `outputs` attributes written | 1 244 (1 012 self-named) | 1 620 (1 422 self-named) | **20 (6 self-named)** |

(Attribute counts are from the transcripts, which log each Write twice; the ratios hold.)

## 4. Findings

1. **The short examples did what the rule alone did not.** In run 13 the agents still wrote 1 422
   self-named `outputs`. In run 14 they wrote 6. Every one of the 20 that are left is an
   `outputs` the server cannot or does not derive:
   - `Unbundle By Name` (refused without it);
   - a multi-index `Index Array`;
   - an `Event Data Node`;
   - nets the author renamed (`pa.proj`);
   - in the main agent's own VI Server helper, 6 self-named error nets.

   AIXML per element fell from 156 to 117 characters (-25 % against run 12). That is the size
   the skeleton files lost in the rewrite (-25.5 %).
2. **No refusal and no regression.** No `outputsNotDerivable`, `Error 42` or `Error -2628` in any
   answer. Every VI generated first time. Every test, drive and verify passed as in runs 12 and 13.
3. **Faster, but output tokens did not move.** The run took 11.0 min against 12.0 for run 13
   without its LabVIEW start (-8 %), and every agent finished earlier. There were 14 fewer
   requests and 10 % less cache read. Output tokens stayed at 168 k: the 43 k fewer characters
   written are about 11 k tokens, which thinking and report text absorb within run-to-run noise
   (run 11 -> 12 moved them 10 % with nothing changed). ONE run: the time gain is a finding, not
   yet a measurement. The Write turns did not get cheaper per call (247 s against 274 s in
   total); the gain is fewer turns.
4. **Graft not refused**: GRAFT NOW went out 13 s after the session builder's report. The test
   agent ending at 12:04:43 was inside the 60 s window, but no call of its own ran, so the graft
   started without a refusal (1.1 min).

## 5. What follows

- The expansion is done as far as the agents are concerned: both attributes are gone from what
  they write. Merge `feat/aixml-expansion`.
- The remaining time is model turns. The session builder (5.9 min, seven methods in one agent) is
  the critical path. Splitting it (`docs/ideen-atm12-sprinkler2.md` §3.5) is the next lever,
  not the AIXML.
