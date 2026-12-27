using System.Text.Json.Nodes;
using LabVIEWMcp.Tools;

namespace LabVIEWMcp.Infra;

/// <summary>
/// lvai_replace_controls' FILE ROUTE for `.ctl` replacements (issue #259, 2026-12-18): each
/// control's data object is built anew from the .ctl's own front-panel object by the composer's
/// own route (`pylv-restyle-control.py`, aixml2vi.custom_control_parts + build_ddo) - its colours,
/// sizes, text modes and a cluster's field layout as a palette drop builds them - with NO LabVIEW:
/// no {LV.Control} Replace, no save through LabVIEW, the save version kept. LabVIEW's Replace kept
/// the replaced control's classic fills, widths and text modes and lost labels on LabVIEW 2020;
/// measured on the issue's probe, the file route's panel matched a palette drop control for control
/// (Fuse and Silver, error clusters included).
///
/// The rebuilt file is checked before it replaces the VI: block diagram and type table unchanged,
/// and every replaced control drawn only in its .ctl's colours (`foreignColours` empty). What the
/// script refuses - a typedef instance, a typedef .ctl, an object that cannot hold the type, graph
/// pictures - and every control of a VI LabVIEW holds goes to LabVIEW's Replace, listed under
/// `fileRouteSkipped` with the reason.
/// </summary>
internal static class CtlFileReplace
{
    internal const string Script = "pylv-restyle-control.py";

    internal sealed record Outcome(List<JsonObject> Results, List<(ControlLook.Replacement Replacement, string Kind, string Detail)> ToLabview,
                                   string? Backup);

    internal static async Task<Outcome> RunAsync(string vi, IReadOnlyList<ControlLook.Replacement> replacements,
                                                 int timeoutSeconds, CancellationToken ct)
    {
        var results = new List<JsonObject>();
        var toLabview = new List<(ControlLook.Replacement, string, string)>();
        var take = new List<ControlLook.Replacement>();
        foreach (var r in replacements)
        {
            if (r.IsConstant) toLabview.Add((r, "constant", "a diagram constant is replaced through LabVIEW"));
            else if (r.ArrayElement) toLabview.Add((r, "arrayElement", "an array's element is replaced through LabVIEW"));
            else take.Add(r);
        }
        if (take.Count == 0) return new(results, toLabview, null);
        if (PyLabview.Locate() is not { } bundle || StatusTools.ScriptsDirectory() is not { } scripts
            || AixmlComposer.Locate(out _) is not { } setup)
            return new(results, [.. toLabview, .. take.Select(r => (r, "noPylabview", "the pylabview bundle is not provisioned"))], null);

        var memory = await new StaleInMemoryGuard().ReadingAsync(Math.Min(timeoutSeconds, 60), ct);
        if (memory.Held.TryGetValue(vi, out var where))
        {
            var held = $"LabVIEW holds the VI in memory ({where.Context} instance{(where.Modified ? ", with UNSAVED changes" : "")})";
            return new(results, [.. toLabview, .. take.Select(r => (r, "viInMemory", held))], null);
        }

        var work = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "restyle", Guid.NewGuid().ToString("N")[..12]);
        try
        {
            var py = new PyLabviewTools();
            var extract = JsonNode.Parse(await py.ExtractAsync(vi, Path.Combine(work, "in"), annotate: false, timeoutSeconds, ct));
            var mainXml = extract?["mainXml"]?.GetValue<string>();
            if (mainXml is null || !File.Exists(mainXml))
                return new(results, [.. toLabview, .. take.Select(r => (r, "extractFailed", "pylabview could not read the VI"))], null);

            var spec = Path.Combine(work, "spec.json");
            await File.WriteAllTextAsync(spec, new JsonObject
            {
                ["replacements"] = new JsonArray([.. take.Select(r => (JsonNode)new JsonObject { ["control"] = r.Label, ["ctl"] = r.Ctl })]),
            }.ToJsonString(), ct);
            var bdBefore = PaletteLookReplace.ReadOrNull(PaletteLookReplace.Heap(mainXml, "BDHb"));
            var typesBefore = PaletteLookReplace.TypeTable(mainXml);
            var run = await BulkTools.RunScriptAsync(bundle, scripts, Script, [mainXml, spec], "restyleControls", timeoutSeconds, ct);
            var answer = run["exitCode"]?.GetValue<int>() is 0
                ? JsonNode.Parse(run["stdout"]?.GetValue<string>() ?? "{}") as JsonObject : null;
            if (answer is null)
            {
                var detail = run["stderr"]?.GetValue<string>() ?? "no answer";
                return new(results, [.. toLabview, .. take.Select(r => (r, "scriptFailed", detail.Length > 400 ? detail[^400..] : detail))], null);
            }
            foreach (var x in (answer["refused"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var label = x["control"]?.GetValue<string>();
                var r = take.First(t => t.Label == label);
                var kind = x["kind"]?.GetValue<string>() ?? "refused";
                if (kind is "noSuchControl" or "ambiguousLabel")
                    results.Add(new JsonObject
                    {
                        ["control"] = r.Label, ["ctl"] = r.Ctl, ["origin"] = r.Origin, ["replaced"] = false, ["route"] = "file",
                        ["refused"] = kind, ["detail"] = x["detail"]?.DeepClone(),
                    });
                else toLabview.Add((r, kind, x["detail"]?.GetValue<string>() ?? ""));
            }
            var done = (answer["replaced"] as JsonArray ?? []).OfType<JsonObject>()
                .Select(d => take.First(t => t.Label == d["control"]?.GetValue<string>())).ToList();
            if (done.Count == 0) return new(results, toLabview, null);

            var strip = await BulkTools.RunScriptAsync(bundle, scripts, "pylv-strip-compiled.py",
                [Path.GetDirectoryName(mainXml)!, Path.GetFileNameWithoutExtension(mainXml)], "stripCompiled", timeoutSeconds, ct);
            var rebuilt = Path.Combine(work, "rebuilt" + Path.GetExtension(vi));
            var rebuild = strip["exitCode"]?.GetValue<int>() is 0
                ? JsonNode.Parse(await py.RebuildAsync(mainXml, rebuilt, timeoutSeconds, ct)) : null;
            if (rebuild?["ok"]?.GetValue<bool>() != true || !File.Exists(rebuilt))
                return new(results, [.. toLabview, .. done.Select(r => (r, "writeFailed", "stripping or the rebuild failed; the file is untouched"))], null);

            // ---- the verdict, from the REBUILT file, before it replaces the VI
            var check = JsonNode.Parse(await py.ExtractAsync(rebuilt, Path.Combine(work, "out"), annotate: false, timeoutSeconds, ct));
            var checkXml = check?["mainXml"]?.GetValue<string>();
            var diagramUnchanged = checkXml is not null && bdBefore is not null
                                   && bdBefore == PaletteLookReplace.ReadOrNull(PaletteLookReplace.Heap(checkXml, "BDHb"));
            var typesUnchanged = checkXml is not null && typesBefore is not null && typesBefore == PaletteLookReplace.TypeTable(checkXml);
            var foreign = await ForeignColoursAsync(setup, rebuilt, done.Select(r => (r.Label, r.Ctl)).ToList(), timeoutSeconds, ct);
            var off = done.Where(r => foreign?.GetValueOrDefault(r.Label) is not { Count: 0 }).ToList();
            if (!diagramUnchanged || !typesUnchanged || off.Count > 0)
            {
                var why = $"the rebuilt VI did not check out (diagram unchanged: {diagramUnchanged}, types unchanged: " +
                          $"{typesUnchanged}, colours not from the .ctl on: {string.Join(", ", off.Select(o => o.Label))}); NOT written";
                return new(results, [.. toLabview, .. done.Select(r => (r, "notVerified", why))], null);
            }

            var backup = InPlaceEditTools.Backup(vi);
            if (await StaleInMemoryGuard.WriteUnlessHeldAsync(vi, memory, () => File.Copy(rebuilt, vi, overwrite: true),
                                                              timeoutSeconds, ct) is { } loaded)
                return new(results, [.. toLabview, .. done.Select(r => (r, "viInMemory", StaleInMemoryGuard.LoadedMeanwhile(loaded)))], null);
            foreach (var r in done)
                results.Add(new JsonObject
                {
                    ["control"] = r.Label, ["ctl"] = r.Ctl, ["origin"] = r.Origin, ["replaced"] = true, ["route"] = "file",
                    ["typeKept"] = true, ["diagramUnchanged"] = true, ["foreignColours"] = new JsonArray(),
                });
            return new(results, toLabview, backup);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            var named = results.Select(r => r["control"]?.GetValue<string>()).ToHashSet();
            return new(results, [.. toLabview, .. take.Where(r => !named.Contains(r.Label)
                                                                  && toLabview.All(t => t.Item1.Label != r.Label))
                                                      .Select(r => (r, "writeFailed", e.Message))], null);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// The field colour a palette's CONTROL takes when it becomes an indicator, recognised by the
    /// colours its .ctl does carry: LabVIEW draws it although the .ctl never names it (measured
    /// 2026-12-25), and the composer's _palette_indicator writes it. Null for any other palette.
    /// </summary>
    internal static string? IndicatorColour(IEnumerable<string> ctlColours)
    {
        var own = ctlColours.ToHashSet();
        return own.Contains("00FAFAFA") ? "00D2D2D2"                                    // Silver
             : own.Contains("00A8ABAE") && own.Contains("00FFFFFF") ? "00E8EBED"        // Fuse
             : null;
    }

    /// <summary>
    /// label -> the colours a replaced control is drawn in that its .ctl does not carry: what the
    /// control kept of its own look. Empty for a control built from its .ctl; LabVIEW's Replace left
    /// an NXG indicator classic grey (D2D2D2, FAFAFA - issue #259). Null when the files cannot be read.
    /// </summary>
    internal static async Task<Dictionary<string, List<string>>?> ForeignColoursAsync(
        AixmlComposer.Setup setup, string vi, IReadOnlyList<(string Label, string Ctl)> controls, int timeoutSeconds, CancellationToken ct)
    {
        try
        {
            var run = await PyLabview.RunAsync(setup.Bundle, Path.Combine(setup.ComposerDirectory, "panel_colours.py"),
                                               ["--controls", vi], timeoutSeconds, ct);
            var json = run.StdOut.Split('\n').LastOrDefault(l => l.TrimStart().StartsWith('{'));
            if (run.ExitCode != 0 || json is null || JsonNode.Parse(json)?[vi] is not JsonObject drawn) return null;
            var ctlColours = await ControlLook.ColoursAsync(setup, [.. controls.Select(c => c.Ctl).Distinct(StringComparer.OrdinalIgnoreCase)],
                                                            timeoutSeconds, ct);
            var answer = new Dictionary<string, List<string>>();
            foreach (var (label, ctl) in controls)
            {
                if (drawn[label] is not JsonArray mine || ctlColours.GetValueOrDefault(ctl) is not { } own) continue;
                answer[label] = [.. mine.Select(c => c!.GetValue<string>()).Where(c => !own.Contains(c) && c != IndicatorColour(own))];
            }
            return answer;
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
