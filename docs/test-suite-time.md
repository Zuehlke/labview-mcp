# Where the time of the test suite goes (2026-12-23)

Occasion: the suite had become slow. Measured on branch `perf/layout-polish-speed` (b4c3fc91), 5587 tests, 16 logical
cores, tried out in a separate clone and then taken over, with the gate split into four processes.

## 1. Result

| | before | with the changes |
|---|---|---|
| one process, as `run-tests.ps1` does it, LabVIEW hidden | about 690 s | 362 s |
| four processes at once, LabVIEW hidden | 261 s | 142 s |
| four processes at once, LabVIEW visible | 302 s | not measured |
| the gate itself with the split, build included, LabVIEW hidden (several runs) | - | 183 to 222 s |
| the same with LabVIEW visible (2 runs) | - | 280 and 285 s |
| sum of the test times in the four processes | 725 s | 429 s |

All 5587 tests passed in each of these runs, and none was removed. GitHub was not measured.

## 2. What cost the time

| what | before | after | change |
|---|---|---|---|
| two `CallToolTests` wait for the lock between processes | 92 s | 4 s | the wait was shortened in the TEST process only; the child still waited its 45 s. `LABVIEWMCP_PROJECT_WAIT_SECONDS` hands it over |
| pylabview on an `extended` value (two `PylabviewSweepGapTests` cases) | 51 to 62 s | 0.6 s | see section 3 |
| one test reading all of `scripts\` | 48 to 58 s, a different test in every run | at most 1.5 s | read on 16 threads (`ManyFiles`) |
| `The_heap_edits_wire_what_LabVIEW_wires` | 33 to 40 s | 14 to 15 s | its nine Python classes run in four processes at a time |

**Opening the 4 900 small files is sometimes slow, again and again**: 50 s, 0.5 s directly after, and slow again within the
hour. In one tree half of the files took 29.2 s one by one and the other half 1.4 s on 16 threads. A virus scanner that
drops its verdicts would explain it; that is not proven. Reading everything ONCE at the start of the run was tried first
and did not help: a minute later the same files took 48 s in another test.

A trap in the Python test: it did not look at class names in its arguments, so each of the nine processes ran all 37 tests
and the test took 111 s instead of 33. The count of tests a part ran has to be read, not only its exit code.

## 3. pylabview needs about 10 s for a VI with an extended value

This is no matter of the tests: a compose took 21 s and a read 11 s for one `extendedwaveform` control. `frexpQuadFloat`
in `LVmisc.py` halves the value until it is below 1, and asked `int(d) > 0` each time - for the largest extended value a
number of 4932 digits, 16384 times. `d >= 1` asks the same. Over 1618 values (the edges of the range, denormals, random
bits) the bytes are identical, infinity and NaN raise the same errors, and the time fell from 68.9 s to 0.3 s.
It is `quad-frexp-large` and `quad-frexp-small` in `tools\pylabview\patches\patches.json`, so provisioning keeps it.

## 4. The gate runs four processes

`run-tests.ps1` builds once and then runs Layout, Tools, Infra and the rest at the same time. `xunit.runner.json` switches
parallel collections off, and many tests set static switches, so separate processes are the safe form, not threads. The
rest is the COMPLEMENT of the other three, so a new namespace cannot fall out, and a part that ran no test fails the gate:
`dotnet test` answers 0 when a filter matches nothing. Checked against it: a failing test, a part that matches nothing and
a broken build each made it exit 1. `-OneProcess` is the old way. The release workflow uses the same script; a GitHub
runner has fewer cores, so the gain there will be smaller and is not measured.

## 5. Found by the split: a container that read as empty

The first run of the new gate with LabVIEW visible failed one test: `no VI Tester API.lvlib in the installation`, for a
library that is there. `resolve.py` extracts an `.llb` into a temporary folder and renames it into place; Windows refused
the rename with `PermissionError` in 1 of 12 repetitions, and the refusal was swallowed. Presumably something still held a
fresh file. It is older than the split and can hit a user the same way. The rename is now tried again for about 3 s: 60 of
60 repetitions read all 11 members.

## 6. What is left

- Infra is the longest part (140 to 199 s, 274 s with LabVIEW visible) and the rest ends after about 40 s: moving some of Infra would even them out.
- The layout tests (about 140 s in their part) plan every fixture; no waste was found in them this time.

## 7. The interactive test and the command-line tests on their own (2026-12-23)

Run in the clone, LabVIEW visible. `Category=Interactive` is ONE test (`SignalLatchedTests`, three key presses on a panel):
passed, 9 s in the test, 14 s in all - so the hands-off time is seconds. It returns early and counts as PASSED where no
LabVIEW is ready, so its duration has to be read. The 91 tests of `LabVIEWMcp.Tests.Cli` passed in 33 s, and
`smoke-cli.ps1` beside them passed its five calls in 5 s.
