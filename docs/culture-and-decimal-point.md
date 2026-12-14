# Culture and the decimal point

Where a user's region setting (a decimal COMMA: de-DE, fr-FR, ...) could reach a number the
server writes or reads, and what was measured on each route. Started by issue #236 (2026-12-14):
`AutoSaveRecoveryTests` failed under en-DE because the auto-save summary said `6,1 kB`.

## 1. The server runs culture-invariant

`InvariantGlobalization` is set in `src/LabVIEWMCP/LabVIEWMCP.csproj` since the first commit, and
the published exe carries `System.Globalization.Invariant: true` (single-file publish embeds the
runtimeconfig). Every `ToString`, interpolation and `Parse` in the RUNNING server is invariant,
whatever Windows says. The server parses LabVIEW's answers with `CultureInfo.InvariantCulture`
explicitly as well (`ComValues`, `LvClass`, `ClassGeneology`).

## 2. The test host is NOT invariant

`tests/LabVIEWMCP.Tests` runs the server's code in the MACHINE's culture - that is how #236
appeared on an en-DE station and never on de-CH (decimal point). PR #239 fixed the one place
(`AutoSaveRecovery.Size`, invariant now). To run the WHOLE suite in another culture:

```powershell
$env:LABVIEWMCP_TEST_CULTURE = "de-DE"
powershell -ExecutionPolicy Bypass -File .githooks/run-tests.ps1
```

(`tests/LabVIEWMCP.Tests/Support/TestCulture.cs`; `TestCultureTests` proves the switch took.)
Measured 2026-12-14: 5342 of 5342 passed under de-DE - no second culture-dependent place.

## 3. PowerShell and Python

The server starts no PowerShell at runtime (`lv_windows.ps1`, `wait_lv_idle.ps1` and `lv-com.ps1`
are ported to C#, only named in comments). No Python script it starts imports `locale`; Python
formats and parses floats with a point regardless of the region.

## 4. LabVIEW: its OWN option decides, not Windows

Four shipped helpers turn text into numbers with `Fract/Exp String To Number`:
`lvai_run_for_ms` (`lvai_run_vi_and_read_values` with `runForMs` + `signalsJson`),
`lvai_signal_running` (`lvai_running_vi` signal/set), `lvbd_set_constant` (`lvai_set_constant`
route `labview`) and `lvai_run_and_read_typed`. All twelve such nodes left
`use system decimal point (T)` unwired, i.e. TRUE.

Measured 2026-12-14 with Windows switched to de-DE (`Set-Culture de-DE`, decimal comma; LabVIEW
restarted under it; `Set-Culture de-CH` afterwards):

| route | value sent | old helpers | new helpers |
|---|---|---|---|
| `lvai_run_vi_and_read_values` (C#, ActiveX) | 3.5 | 3.5 | 3.5 |
| `runForMs` + `signalsJson` (`lvai_run_for_ms`) | 6.25 | - | 6.25 |
| `lvai_running_vi` signal (`lvai_signal_running`) | 2.75 | 2.75 | 2.75 |
| `lvai_running_vi` set | -0.125 | - | -0.125 |
| `lvai_set_constant` route `labview` (`lvbd_set_constant`) | 1.5 / 0.375 | 1.5 | 0.375 |

Correct on both - because this station's `LabVIEW.ini` has `useLocaleDecimalPt=False`: LabVIEW
drew a constant `0.25` with a point under the de-DE Windows. LabVIEW's "system decimal point" is
its own option (Tools > Options > Front Panel > Use localized decimal point), not the Windows
setting directly.

NOT measured: a LabVIEW with that option ON (`useLocaleDecimalPt=True`, common on German-language
stations) - `LabVIEW.ini` is not written by us, and the user chose not to switch it for the test.
There an unwired `use system decimal point` would most likely read `3.5` as 3. Every one of the
twelve nodes now wires it FALSE (a decimal point, always), so the helpers no longer depend on
the option; `HelperDecimalPointTests` keeps every future helper that way. The skeletons are left
out of that rule: they are user code, which may read files written in the station's own format.
