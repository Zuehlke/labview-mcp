using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LabVIEWMcp.Tools;

namespace LabVIEWMcp.Infra;

/// <summary>
/// lvai_replace_controls' `look` entries: a front-panel control replaced with ANOTHER PALETTE OBJECT
/// OF ITS OWN CLASS - a Push Button made a Vertical Slide Switch, a Round LED a Square LED, a Text
/// Ring a Menu Ring (the looks of <see cref="ControlLooks.Names"/>). The data type cannot change,
/// so the wiring, the pane slot and the default stay.
///
/// THE FILE ROUTE (default, Booleans): `pylv-replace-control.py` rebuilds the control's ddo from the
/// style's parts as LabVIEW 2026's own Replace writes it - measured 2026-12-14 on twelve Replaces by
/// scripting, LabVIEW's saved ddo equal to ours but for the label's width, which LabVIEW re-measures
/// (docs/custom-controls.md "Palette looks in the file"). No LabVIEW, the save version kept, the
/// block diagram and the type table byte-identical - checked on the rebuilt file before it replaces
/// the VI. THE LABVIEW ROUTE: {LV.Control} Replace with the style id (lvai_replace_style.xml), for a
/// ring, a VI LabVIEW holds, or route "labview"; `fileRouteSkipped` says why per control.
/// </summary>
internal static class PaletteLookReplace
{
    internal const string HelperFileName = "lvai_replace_style.xml";
    internal const string Script = "pylv-replace-control.py";

    internal sealed record Look(string Label, string Name, string Class, int StyleId);

    internal const string RouteParameterDescription = """
        Omit it: the FILE route - a .ctl entry built from the .ctl's own object, a Boolean `look`
        written as LabVIEW's Replace saves it; no LabVIEW, save version kept - and LabVIEW for what
        it does not take (a ring look, a typedef, a VI LabVIEW holds; `fileRouteSkipped` says why).
        "file": that route only, refused where it does not fit. "labview": {LV.Control} Replace
        (the .ctl or the style id), then saved by LabVIEW
        """;

    /// <summary>The looks this tool replaces: Booleans' and rings'. <see cref="ControlLooks"/> has slides and knobs too.</summary>
    internal static string Known => string.Join(", ", ControlLooks.Names
        .Where(n => n.Value.Class is "stdBool" or "stdRing").Select(n => n.Key).Order(StringComparer.Ordinal));

    /// <summary>A `look` value as (canonical name, class, style id), or null.</summary>
    internal static Look? Resolve(string label, string? value)
    {
        if (ControlLooks.Resolve(value) is not { } name) return null;
        var (cls, id) = ControlLooks.Names[name];
        if (cls is not ("stdBool" or "stdRing")) return null;       // a slide's or knob's was not measured
        return new Look(label, name, cls, id);
    }

    /// <summary>The `looks` step: every look entry replaced, by file or by LabVIEW, and verified from the file.</summary>
    internal static async Task<JsonObject> RunAsync(string vi, IReadOnlyList<Look> looks,
                                                    string? route, int timeoutSeconds, CancellationToken ct)
    {
        var step = new JsonObject { ["step"] = "looks" };
        var results = new JsonArray();
        var skipped = new JsonArray();
        if (PyLabview.Locate() is not { } bundle) return Fail(step, PyLabview.NotProvisionedMessage());
        if (StatusTools.ScriptsDirectory() is not { } scripts) return Fail(step, "the scripts folder is missing");

        // ---- which entries the file route takes
        var byFile = new List<Look>();
        var since = StaleInMemoryGuard.Reading.Unknown;
        var byLabview = new List<Look>();
        if (route == "labview") byLabview.AddRange(looks);
        else
        {
            var memory = since = await new StaleInMemoryGuard().ReadingAsync(Math.Min(timeoutSeconds, 60), ct);
            var held = memory.Held.TryGetValue(vi, out var where)
                ? $"LabVIEW holds the VI in memory ({where.Context} instance{(where.Modified ? ", with UNSAVED changes" : "")})"
                : null;
            foreach (var l in looks)
            {
                var why = held is not null ? ("viInMemory", held)
                    : l.Class != "stdBool" ? ("ring", "the file route replaces Booleans; a ring's size follows its items, which was not measured")
                    : ((string, string)?)null;
                if (why is null) { byFile.Add(l); continue; }
                if (route == "file")
                {
                    results.Add(new JsonObject { ["control"] = l.Label, ["look"] = l.Name, ["replaced"] = false,
                                                 ["route"] = "file", ["refused"] = why.Value.Item1, ["detail"] = why.Value.Item2 });
                    continue;
                }
                skipped.Add(new JsonObject { ["control"] = l.Label, ["kind"] = why.Value.Item1, ["detail"] = why.Value.Item2 });
                byLabview.Add(l);
            }
        }

        if (byFile.Count > 0)
        {
            var file = await ByFileAsync(bundle, scripts, vi, byFile, since, timeoutSeconds, ct);
            foreach (var r in file.Results) results.Add(r);
            if (file.Backup is not null) step["backupPath"] = file.Backup;
            foreach (var l in file.ToLabview)
            {
                if (route == "file")
                {
                    results.Add(new JsonObject { ["control"] = l.Look.Label, ["look"] = l.Look.Name, ["replaced"] = false,
                                                 ["route"] = "file", ["refused"] = l.Kind, ["detail"] = l.Detail });
                    continue;
                }
                skipped.Add(new JsonObject { ["control"] = l.Look.Label, ["kind"] = l.Kind, ["detail"] = l.Detail });
                byLabview.Add(l.Look);
            }
        }
        if (byLabview.Count > 0)
            foreach (var r in await ByLabviewAsync(bundle, scripts, vi, byLabview, timeoutSeconds, ct))
                results.Add(r);

        var failed = results.OfType<JsonObject>().Count(r => r["replaced"]?.GetValue<bool>() != true
                                                             && r["unchanged"]?.GetValue<bool>() != true);
        step["ok"] = failed == 0;
        step["looks"] = results;
        if (skipped.Count > 0) step["fileRouteSkipped"] = skipped;
        var routes = results.OfType<JsonObject>().Select(r => r["route"]?.GetValue<string>()).Distinct().ToList();
        step["route"] = routes.Count == 1 ? routes[0] : "mixed";
        return step;
    }

    private sealed record FileOutcome(List<JsonObject> Results, List<(Look Look, string Kind, string Detail)> ToLabview, string? Backup);

    /// <summary>
    /// The file route: list the controls, refuse what is no plain Boolean (to LabVIEW's route),
    /// replace the rest in ONE rebuild, check the rebuilt file - styles as asked, block diagram and
    /// type table unchanged - and only then copy it over the VI (a backup first).
    /// </summary>
    private static async Task<FileOutcome> ByFileAsync(PyLabview.Bundle bundle, string scripts,
                                                       string vi, List<Look> looks, StaleInMemoryGuard.Reading since,
                                                       int timeoutSeconds, CancellationToken ct)
    {
        var results = new List<JsonObject>();
        var toLabview = new List<(Look, string, string)>();
        var work = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "replace-look", Guid.NewGuid().ToString("N")[..12]);
        JsonObject Failed(Look l, string kind, string detail) => new()
        {
            ["control"] = l.Label, ["look"] = l.Name, ["replaced"] = false, ["route"] = "file", ["refused"] = kind, ["detail"] = detail,
        };
        try
        {
            var py = new PyLabviewTools();
            var extract = JsonNode.Parse(await py.ExtractAsync(vi, Path.Combine(work, "in"), annotate: false, timeoutSeconds, ct));
            var mainXml = extract?["mainXml"]?.GetValue<string>();
            if (mainXml is null || !File.Exists(mainXml))
                return new([.. looks.Select(l => Failed(l, "extractFailed", "pylabview could not read the VI"))], toLabview, null);

            var before = await ListAsync(bundle, scripts, mainXml, timeoutSeconds, ct);
            var take = new List<Look>();
            foreach (var l in looks)
            {
                var hits = before?.Where(c => c.Label == l.Label).ToList() ?? [];
                if (hits.Count == 0) results.Add(Failed(l, "noSuchControl", $"no top-level front-panel control is labelled '{l.Label}'"));
                else if (hits.Count > 1) results.Add(Failed(l, "ambiguousLabel", $"{hits.Count} front-panel controls are labelled '{l.Label}'"));
                else if (hits[0].Class != "stdBool")
                    toLabview.Add((l, "notBoolean", $"'{l.Label}' is a {hits[0].Class}, not a plain Boolean"));
                else if (hits[0].StyleId == l.StyleId)
                    results.Add(Unchanged(l));          // a Replace with its own look rewrote the ddo for nothing
                else take.Add(l);
            }
            if (take.Count == 0) return new(results, toLabview, null);

            var spec = Path.Combine(work, "spec.json");
            await File.WriteAllTextAsync(spec, new JsonObject
            {
                ["replacements"] = new JsonArray([.. take.Select(l => (JsonNode)new JsonObject { ["control"] = l.Label, ["styleId"] = l.StyleId })]),
            }.ToJsonString(), ct);
            var bdBefore = ReadOrNull(Heap(mainXml, "BDHb"));
            var typesBefore = TypeTable(mainXml);
            var run = await BulkTools.RunScriptAsync(bundle, scripts, Script, [mainXml, spec], "replaceLook", timeoutSeconds, ct);
            if (run["exitCode"]?.GetValue<int>() is not 0)
            {
                var (kind, detail) = Refusal(run["stderr"]?.GetValue<string>());
                return new([.. results, .. take.Select(l => Failed(l, kind, detail))], toLabview, null);
            }
            var done = JsonNode.Parse(run["stdout"]?.GetValue<string>() ?? "{}")?["replaced"] as JsonArray ?? [];
            var strip = await BulkTools.RunScriptAsync(bundle, scripts, "pylv-strip-compiled.py",
                [Path.GetDirectoryName(mainXml)!, Path.GetFileNameWithoutExtension(mainXml)], "stripCompiled", timeoutSeconds, ct);
            var rebuilt = Path.Combine(work, "rebuilt" + Path.GetExtension(vi));
            var rebuild = strip["exitCode"]?.GetValue<int>() is 0
                ? JsonNode.Parse(await py.RebuildAsync(mainXml, rebuilt, timeoutSeconds, ct)) : null;
            if (rebuild?["ok"]?.GetValue<bool>() != true || !File.Exists(rebuilt))
                return new([.. results, .. take.Select(l => Failed(l, "writeFailed", "stripping or the rebuild failed; the file is untouched"))], toLabview, null);

            // ---- the verdict, from the REBUILT file, before it replaces the VI
            var check = JsonNode.Parse(await py.ExtractAsync(rebuilt, Path.Combine(work, "out"), annotate: false, timeoutSeconds, ct));
            var checkXml = check?["mainXml"]?.GetValue<string>();
            var after = checkXml is null ? null : await ListAsync(bundle, scripts, checkXml, timeoutSeconds, ct);
            var diagramUnchanged = checkXml is not null && bdBefore is not null && bdBefore == ReadOrNull(Heap(checkXml, "BDHb"));
            var typesUnchanged = checkXml is not null && typesBefore is not null && typesBefore == TypeTable(checkXml);
            var wrong = take.Where(l => after?.SingleOrDefault(c => c.Label == l.Label)?.StyleId != l.StyleId).ToList();
            if (!diagramUnchanged || !typesUnchanged || wrong.Count > 0)
            {
                var why = $"the rebuilt VI did not check out (diagram unchanged: {diagramUnchanged}, types unchanged: " +
                          $"{typesUnchanged}, style wrong on: {string.Join(", ", wrong.Select(w => w.Label))}); NOT written";
                return new([.. results, .. take.Select(l => Failed(l, "notVerified", why))], toLabview, null);
            }

            var backup = InPlaceEditTools.Backup(vi);
            if (await StaleInMemoryGuard.WriteUnlessHeldAsync(vi, since, () => File.Copy(rebuilt, vi, overwrite: true),
                                                              timeoutSeconds, ct) is { } loaded)
                return new([.. results, .. take.Select(l => Failed(l, "viInMemory", StaleInMemoryGuard.LoadedMeanwhile(loaded)))], toLabview, null);
            foreach (var l in take)
            {
                var d = done.OfType<JsonObject>().FirstOrDefault(x => x["control"]?.GetValue<string>() == l.Label);
                results.Add(new JsonObject
                {
                    ["control"] = l.Label, ["look"] = l.Name, ["styleId"] = l.StyleId, ["replaced"] = true, ["route"] = "file",
                    ["lookBefore"] = d?["lookFrom"]?.DeepClone(), ["styleBefore"] = d?["styleFrom"]?.DeepClone(),
                    ["typeKept"] = true, ["diagramUnchanged"] = true,
                });
            }
            return new(results, toLabview, backup);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return new([.. results, .. looks.Where(l => results.All(r => r["control"]?.GetValue<string>() != l.Label))
                .Select(l => Failed(l, "writeFailed", e.Message))], toLabview, null);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The LabVIEW route: one {LV.Control} Replace (Style) per control, LabVIEW saving; the style read back from the file.</summary>
    private static async Task<List<JsonObject>> ByLabviewAsync(PyLabview.Bundle bundle, string scripts,
                                                               string vi, List<Look> looks,
                                                               int timeoutSeconds, CancellationToken ct)
    {
        var results = new List<JsonObject>();
        var compiledBefore = BulkTools.ContainsCompiledCode(vi);
        var (helperVi, problem) = await ComposedHelpers.EnsureAsync(HelperFileName, timeoutSeconds, ct);
        foreach (var l in looks)
        {
            var entry = new JsonObject { ["control"] = l.Label, ["look"] = l.Name, ["styleId"] = l.StyleId, ["route"] = "labview" };
            if (helperVi is null)
            {
                entry["replaced"] = false;
                entry["refused"] = "helperNotComposed";
                entry["detail"] = problem;
                results.Add(entry);
                continue;
            }
            var run = JsonNode.Parse(await new RunTools().RunViAndReadValuesAsync(helperVi,
                new JsonObject { ["vi path"] = vi, ["control name"] = l.Label, ["style"] = l.StyleId.ToString(System.Globalization.CultureInfo.InvariantCulture) }
                    .ToJsonString(), timeoutSeconds: timeoutSeconds, ct: ct)) as JsonObject;
            var error = CarayaRunTools.ErrorOut(run?["values"] as JsonObject);
            var code = error?["code"]?.GetValue<int?>();
            entry["replaced"] = code is 0;
            if (code is not 0)
            {
                entry["code"] = error?["code"]?.DeepClone();
                entry["source"] = error?["source"]?.DeepClone();
                if (error is null) entry["helperAnswer"] = run?["note"]?.DeepClone() ?? "no answer";
            }
            results.Add(entry);
        }
        // compiled code a LabVIEW save brought in is stripped, as every writing tool does
        if (!compiledBefore && results.Any(r => r["replaced"]?.GetValue<bool>() == true) && BulkTools.ContainsCompiledCode(vi))
            await new DiagramCleanup().StripCompiledAsync(vi, timeoutSeconds, ct);
        // the style each control carries NOW, from the saved file
        var work = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "replace-look", Guid.NewGuid().ToString("N")[..12]);
        try
        {
            var extract = JsonNode.Parse(await new PyLabviewTools().ExtractAsync(vi, work, annotate: false, timeoutSeconds, ct));
            var mainXml = extract?["mainXml"]?.GetValue<string>();
            var after = mainXml is null ? null : await ListAsync(bundle, scripts, mainXml, timeoutSeconds, ct);
            foreach (var r in results.Where(r => r["replaced"]?.GetValue<bool>() == true))
            {
                var found = after?.SingleOrDefault(c => c.Label == r["control"]!.GetValue<string>());
                var verified = found is not null && found.StyleId == r["styleId"]!.GetValue<int>();
                r["verified"] = verified;
                if (!verified) { r["replaced"] = false; r["refused"] = "notVerified"; r["styleNow"] = found?.StyleId; }
            }
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return results;
    }

    /// <summary>A control that has the asked look already: nothing to write (measured 2026-12-15: the
    /// file route rewrote such a ddo anyway, adding howGrow, and answered `replaced`).</summary>
    internal static JsonObject Unchanged(Look l) => new()
    {
        ["control"] = l.Label, ["look"] = l.Name, ["styleId"] = l.StyleId, ["replaced"] = false, ["unchanged"] = true,
        ["route"] = "file", ["detail"] = "the control has this look already; nothing was written",
    };

    internal sealed record Listed(string Label, string? Class, int? StyleId);

    private static async Task<List<Listed>?> ListAsync(PyLabview.Bundle bundle, string scripts, string mainXml,
                                                       int timeoutSeconds, CancellationToken ct)
    {
        var run = await BulkTools.RunScriptAsync(bundle, scripts, Script, ["--list", mainXml], "listControls", timeoutSeconds, ct);
        if (run["exitCode"]?.GetValue<int>() is not 0) return null;
        try
        {
            return (JsonNode.Parse(run["stdout"]!.GetValue<string>())?["controls"] as JsonArray ?? [])
                .OfType<JsonObject>()
                .Select(c => new Listed(c["control"]?.GetValue<string>() ?? "", c["class"]?.GetValue<string>(),
                                        c["styleId"]?.GetValue<int?>()))
                .ToList();
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>`CANNOT REPLACE (kind): detail` from the script's stderr.</summary>
    internal static (string Kind, string Detail) Refusal(string? stderr)
    {
        var line = (stderr ?? "").Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("CANNOT REPLACE", StringComparison.Ordinal));
        var m = line is null ? null : Regex.Match(line, @"^CANNOT REPLACE \((\w+)\): (.*)$");
        return m is { Success: true }
            ? (m.Groups[1].Value, m.Groups[2].Value)
            : ("scriptFailed", (stderr ?? "").Length > 400 ? stderr![^400..] : stderr ?? "");
    }

    internal static string Heap(string mainXml, string tag) =>
        Path.Combine(Path.GetDirectoryName(mainXml)!, Path.GetFileNameWithoutExtension(mainXml) + "_" + tag + ".xml");

    internal static string? ReadOrNull(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    /// <summary>The main XML's type table (VCTP block), the text that names every data type.</summary>
    internal static string? TypeTable(string mainXml)
    {
        if (ReadOrNull(mainXml) is not { } text) return null;
        var m = Regex.Match(text, @"<VCTP>.*?</VCTP>", RegexOptions.Singleline);
        return m.Success ? m.Value : null;
    }

    private static JsonObject Fail(JsonObject step, string note)
    {
        step["ok"] = false;
        step["note"] = note;
        return step;
    }
}
