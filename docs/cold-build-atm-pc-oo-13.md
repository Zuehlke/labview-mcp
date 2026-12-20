# Cold build: ATM Producer/Consumer with classes and a user event, run 13 (2026-12-20)

Run 12 again (`docs/cold-build-atm-pc-oo-12.md`), in `C:\Temp\ATM_20_12_2026_PC_OO`, on branch
`feat/aixml-expansion` (commit 82d1bb8a: the server writes back `uid_parent` and self-named
`outputs` left out of authored AIXML, and the vi-generator, vi-editor and caraya agents are told
to leave them out). The client was restarted, so server and agent files were this commit's.
Everything else was run 12's, byte for byte apart from the folder name: `spec.txt`, `panel.xml`,
`spec-notes.txt`, `BUILDER-RULES.md`, the contract (same content), the seven agent prompts, the
GRAFT NOW message, the two drive scenarios and the final steps. Agents spawned one per message, a
few seconds apart, as in run 12. One difference: LabVIEW was not running and was started cold
(41 s, inside the measured time). ONE run each - the numbers below are within run-to-run noise.

## 1. Result

| item | run 12 | run 13 |
|---|---|---|
| stubs | 17/17 | 17/17 |
| exec state | 26/26 | 26/26 |
| verify | 17 match | 17 match |
| Caraya | 16 + 14 tests, 0 failures | 16 + 12 tests, 0 failures, after the library |
| drive | 24/24 and 4/4 | 24/24 and 4/4, same scenarios |
| audit | 0 errors, 0 warnings | 0 errors, 0 warnings |
| orchestrator fix to any VI | none | none |
| failed tool calls | 1 | 0 |

## 2. Time

| phase | run 12 (min) | run 13 (min) |
|---|---|---|
| request to six agents spawned (incl. LabVIEW cold start in run 13: 0.7) | 2.4 | 3.1 |
| builders and test agents, parallel (first spawn to last report before the graft) | 5.9 | 6.4 |
| graft, bind, description | 1.7 (one refusal) | 1.3 (no refusal) |
| drive | 1.3 | 0.9 |
| project list, library, folders, final checks | 1.2 | 1.6 |
| **request to delivered** | **12.8** | **12.7** (12.0 without the LabVIEW start) |

Per agent, active minutes from the transcripts (run 12 -> run 13): classes 1.1 -> 1.1,
main phase 1 ~4 -> ~4, store 3.3 -> 3.7, session 5.7 -> 5.9, ui 2.3 -> 2.8, tests-store
3.6 -> 4.0, tests-session 4.0 -> 3.9, graft 1.8 -> 1.4. The critical path is still session.

## 3. Tokens and the AIXML the agents wrote

| all seven agents | run 12 | run 13 |
|---|---|---|
| requests | 150 | 157 |
| output tokens | 172 k | 169 k (-2 %) |
| cache read | 20.3 M | 22.1 M |
| cache write | 0.77 M | 0.81 M |
| tool calls (failed) | 177 (1) | 198 (0) |
| AIXML written per element (Write content / elements) | 156 chars | 143 chars (-8 %) |
| `uid_parent` attributes written | 1 762 | **0** |
| `outputs` attributes written | 1 244 | 1 620, of them 1 422 self-named |

(Attribute counts are from the transcripts, which log each Write twice; the ratios hold.)

## 4. Findings

1. **`uid_parent` was dropped completely, self-named `outputs` were not.** Every agent left out
   every `uid_parent` - a plain "leave it out" works. But 88 % of the `outputs` attributes they
   wrote were still self-named (`outputs="value:obj.value"`, `outputs="Found:fnd.Found"`), which
   the server would have derived. In the files of run 13 those attributes are 15.4 % of all AIXML
   characters (24.3 k of 158 k): the half of the saving that did not happen.
2. **Why the outputs stayed:** everything an agent copies from still writes them - the call
   skeletons in the contract slice (`<Call ... outputs="...">`), `lvai_vi_terminals`, the
   skeletons in `scripts/aixml-skeletons/`, every example in `docs/aixml-reference.md`, and the
   vi-generator's own symbol example (`outputs="value:read.data"`). The caraya agent file even
   says the opposite: "`outputs` is REQUIRED on a `Control` and a `Constant`" - true for NI's
   converter, no longer for what our tools read. A rule that is conditional ("only where the net
   is not `uid.Terminal`") loses against a dozen examples that show the attribute.
3. **No refusal and no regression**: no `outputsNotDerivable`, no `Error 42`, no `Error -2628` in
   any tool answer; every VI generated first time as in run 12. The expansion is safe in a real
   build, which run 12 could not show.
4. **No measurable gain in time or tokens.** Output tokens -2 % and AIXML per element -8 % are
   real but small against the variation between runs (run 11 -> 12 moved output tokens by 10 %
   with nothing changed). The whole saving of the expansion depends on the outputs half (§1).
5. **The graft was not refused this time**: GRAFT NOW went out about 70 s after the last test
   agent ended, outside the 60 s `ParallelCalls` window (run 12: inside it, one 25 s refusal).

## 5. What follows

- Make the examples short, not the rule longer: call skeletons from `lvai_check_build_contract`
  and `lvai_vi_terminals` without self-named `outputs`, the skeleton files and the reference's
  examples in the short form, the vi-generator's symbol example without `outputs`, and the
  caraya agent's "outputs is REQUIRED" line corrected. Then measure again (one more run 13
  repeat); expected: about another 15 % of the AIXML characters.
- The time budget is not in the AIXML: per agent the model turns dominate as before
  (`docs/ideen-atm12-sprinkler2.md` §3.5, splitting the session builder, remains the larger lever).
