// ============================================================================================
// ViDescriptionTools.cs - lvai_set_vi_descriptions: set the VI Description of many VIs in one
// call, through VI Server and Save.Instrument rather than a regeneration, verified per VI from
// the saved file's STRG resource, with the icon checked unchanged.
// ============================================================================================
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// A VI's DESCRIPTION without regenerating the VI. CLAUDE.md records what a regeneration costs for
/// one sentence: <c>Error 1357</c>, the whole swap cycle and an icon reset. The <c>{LV.VI}</c>
/// <c>VI Description</c> property plus <c>Save.Instrument</c> changes the description and nothing
/// else - no diagram, panel or icon is re-decided.
///
/// MEASURED BY A FIELD RUN, 2026-10-12, with the project CLOSED: the VI opened by path in the
/// DEFAULT application instance (the one a helper runs in), description written whole, read back,
/// saved, reference closed - 62 descriptions rewritten over a production tree and every one equal
/// to the text asked for when the files were compared afterwards. This tool keeps that
/// precondition and REFUSES while a project is active: a VI the project holds lives in the
/// PROJECT's instance, and saving a second copy of it from the default instance is not a route
/// anyone has measured.
///
/// ONE HELPER RUN PER VI, inside one call, so a line break inside a description travels as an
/// ordinary encoded value (the typed run helper's 0x1E/0x1D encoding) and no separator has to be
/// invented that a description could contain.
/// </summary>
[McpServerToolType]
internal sealed class ViDescriptionTools(LvaiConnection connection)
{
    internal const string Helper = "lvai_set_vi_description";

    private static readonly string[] EntryKeys = ["viPath", "description"];

    [McpServerTool(Name = "lvai_set_vi_descriptions", Destructive = true, OpenWorld = true,
        Title = "Set the descriptions of many VIs without regenerating them")]
    [Description("""
        Edit: sets the VI Description of many VIs - NO REGENERATION, so diagram, panel and ICON
        stay as they are. For a class or library description use lvai_set_class_description.
        Written INTO THE FILE with no LabVIEW (route "file", the default): the file keeps its save
        version (a project pinned to an older LabVIEW stays so) and comes out source-only. A VI
        LabVIEW holds in memory is left alone (`viInMemory`: close it or its project). route
        "labview" saves through LabVIEW instead - the project must then be CLOSED (`projectActive`),
        and the file is written in the RUNNING LabVIEW's version.
        Text outside Windows-1252, or a control character other than TAB/CR/LF, refuses the whole
        batch before LabVIEW (`textNotCp1252`, naming each character). An empty description is
        refused; only .vi files. A VI with unsaved changes is left alone (`viHasUnsavedChanges`).
        Verified per VI from the saved file (text read back, `iconUnchanged`); `otherFilesChanged`
        lists any other file that changed. Entries are independent; `results` has one per VI.
        """)]
    public async Task<string> SetViDescriptionsAsync(
        [Description("""
            JSON array, e.g. [{"viPath":"C:\\p\\Read.vi","description":"Reads the value."}]; both
            keys required, no other key, each VI once. The text replaces the old.
            """)]
        string entriesJson,
        [Description(HousekeepingHelpers.CheckUnsavedDescription)] bool checkUnsaved = true,
        [Description("Local budget in seconds, per VI")] int timeoutSeconds = 120,
        [Description(AixmlBackend.RouteParameterDescription)] string? backend = null,
        [Description("""
            "file" (default): written into each file, no LabVIEW. "labview": opened, set and saved
            through LabVIEW (project closed; the running LabVIEW's version).
            """)] string? route = null,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(backend, "lvai_set_vi_descriptions", async () =>
        {
            var (entries, refusal) = Parse(entriesJson);
            if (refusal is not null) return refusal;
            var routeName = (route ?? FileRoute).Trim().ToLowerInvariant();
            if (routeName is not (FileRoute or LabViewRoute))
                return Json.Error("badArguments", $"route '{route}' is neither \"file\" nor \"labview\".");
            if (routeName == FileRoute) return await FileRouteAsync(entries, timeoutSeconds, ct);

            var (active, activeNote, activePath) =
                await new ActionTools(connection).ProjectIsActiveAsync(timeoutSeconds, ct);
            if (active is true)
                return Json.Error("projectActive",
                    "A project is active" + (activePath is { Length: > 0 } ? $" ({activePath})" : "") +
                    ". This route opens each VI in the DEFAULT application instance and was measured " +
                    "with the project CLOSED; a VI the project holds lives in the project's instance, " +
                    "and saving a second copy from the default one is not measured. Close it with " +
                    "lvai_close_active_project, then call again.",
                    new { activeProjectPath = activePath });

            var helpers = new HousekeepingHelpers(connection);
            var (helperVi, generated, failure) = await helpers.EnsureAsync(Helper, timeoutSeconds, ct);
            if (failure is not null) return failure;

            var directories = entries.Select(e => Path.GetDirectoryName(e.ViPath)!)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var before = FileStamps.Take(directories);

            var results = new JsonArray();
            foreach (var entry in entries)
            {
                var iconBefore = SafeIconHash(entry.ViPath);
                var (values, helperError) = await helpers.RunAsync(helperVi!, new()
                {
                    ["vi path"] = entry.ViPath,
                    ["description"] = entry.Description,
                    ["check unsaved"] = checkUnsaved ? "true" : "false",
                }, timeoutSeconds, ct);
                results.Add(Verdict(entry, values, helperError, iconBefore, SafeIconHash(entry.ViPath)));
            }

            var after = FileStamps.Take(directories);
            var targets = entries.Select(e => e.ViPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var others = after.ChangedSince(before).Where(p => !targets.Contains(p)).ToList();
            var allOk = results.All(r => r?["ok"]?.GetValue<bool>() is true);

            return Json.Document(new JsonObject
            {
                ["ok"] = allOk && others.Count == 0,
                ["count"] = entries.Count,
                ["verifiedCount"] = results.Count(r => r?["verified"]?.GetValue<bool>() is true),
                ["results"] = results,
                ["otherFilesChanged"] = new JsonArray([.. others.Select(p => (JsonNode)p)]),
                ["filesChangedComplete"] = before.Complete && after.Complete,
                ["projectCheck"] = activeNote,
                ["helperViPath"] = helperVi,
                ["helperGenerated"] = generated,
                ["note"] = allOk
                    ? others.Count == 0
                        ? "Every description is in its saved file and no icon changed."
                        : "Every description is on disk, but other files under the VIs' folders changed " +
                          "during the call - read otherFilesChanged."
                    : "At least one VI was not verified - read each result's errorKind and note.",
            });
        }));

    internal const string FileRoute = "file";
    internal const string LabViewRoute = "labview";

    /// <summary>
    /// THE FILE ROUTE (2026-12-05): the description is the VI's STRG resource (CP1252, CRLF) and
    /// nothing else, so it is written there - extract, `pylv-set-description.py`, strip compiled
    /// code, rebuild beside the VI, copy over it. LabVIEW takes no part, so the file keeps its
    /// version: the LabVIEW route wrote 26.0 into a project pinned to 20.0 (2026-11-27). A VI
    /// LabVIEW holds in memory is skipped - its next save would write the old description back
    /// over the file (docs/save-version.md).
    /// </summary>
    private async Task<string> FileRouteAsync(List<Entry> entries, int timeoutSeconds, CancellationToken ct)
    {
        if (PyLabview.Locate() is not { } bundle)
            return Json.Error("notProvisioned", PyLabview.NotProvisionedMessage());
        if (StatusTools.ScriptsDirectory() is not { } scripts)
            return Json.Error("noScriptsDirectory", "No scripts folder next to the exe - lvai_status " +
                                                    "reports it as scriptsDirectory.");
        var memory = await new StaleInMemoryGuard(connection).ReadingAsync(Math.Min(timeoutSeconds, 60), ct);

        var directories = entries.Select(e => Path.GetDirectoryName(e.ViPath)!)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var before = FileStamps.Take(directories);
        var results = new JsonArray();
        foreach (var entry in entries)
            results.Add(await WriteIntoFileAsync(entry, bundle, scripts, memory, timeoutSeconds, ct));
        var after = FileStamps.Take(directories);
        var targets = entries.Select(e => e.ViPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var others = after.ChangedSince(before).Where(p => !targets.Contains(p)).ToList();
        var allOk = results.All(r => r?["ok"]?.GetValue<bool>() is true);

        return Json.Document(new JsonObject
        {
            ["ok"] = allOk && others.Count == 0,
            ["route"] = FileRoute,
            ["count"] = entries.Count,
            ["verifiedCount"] = results.Count(r => r?["verified"]?.GetValue<bool>() is true),
            ["results"] = results,
            ["otherFilesChanged"] = new JsonArray([.. others.Select(p => (JsonNode)p)]),
            ["filesChangedComplete"] = before.Complete && after.Complete,
            ["memoryCheck"] = memory.Read ? "read" : "notRead",
            ["note"] = allOk
                ? others.Count == 0
                    ? "Every description is in its file, no icon changed, and each file kept its version."
                    : "Every description is on disk, but other files under the VIs' folders changed " +
                      "during the call - read otherFilesChanged."
                : "At least one VI was not written or not verified - read each result's errorKind and note.",
        });
    }

    private async Task<JsonObject> WriteIntoFileAsync(Entry entry, PyLabview.Bundle bundle, string scripts,
        StaleInMemoryGuard.Reading memory, int timeoutSeconds, CancellationToken ct)
    {
        var result = new JsonObject { ["index"] = entry.Index, ["viPath"] = entry.ViPath };
        if (memory.Held.TryGetValue(entry.ViPath, out var where))
        {
            result["ok"] = false;
            result["verified"] = false;
            result["errorKind"] = "viInMemory";
            result["note"] = $"LabVIEW holds this VI in memory ({where.Context} instance" +
                             (where.Modified ? ", with UNSAVED changes" : "") + "), and its next save would " +
                             "write the old description back. Nothing was written. Close it or its project " +
                             "(lvai_close_active_project, lvai_close_vi), then call again.";
            return result;
        }
        try { result["descriptionBefore"] = ViFile.Description(entry.ViPath); }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException
                                      or OverflowException) { }
        var iconBefore = SafeIconHash(entry.ViPath);
        var work = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "vi-descriptions", Guid.NewGuid().ToString("N")[..12]);
        try
        {
            var py = new PyLabviewTools(connection);
            var extract = JsonNode.Parse(await py.ExtractAsync(entry.ViPath, work, annotate: false, timeoutSeconds, ct));
            var mainXml = extract?["mainXml"]?.GetValue<string>();
            if (mainXml is null || !File.Exists(mainXml))
                return Failed(result, "extractFailed", "pylabview could not read the VI; nothing was written.", extract);

            var text = Path.Combine(work, "description.txt");
            await File.WriteAllTextAsync(text, entry.Description, new System.Text.UTF8Encoding(false), ct);
            var set = await BulkTools.RunScriptAsync(bundle, scripts, "pylv-set-description.py", [mainXml, text],
                                                     "setDescription", timeoutSeconds, ct);
            if (set["exitCode"]?.GetValue<int>() != 0)
                return Failed(result, "writeFailed", "The description could not be set in the bundle; nothing was written.", set);
            var strip = await BulkTools.RunScriptAsync(bundle, scripts, "pylv-strip-compiled.py",
                [work, Path.GetFileNameWithoutExtension(mainXml)], "stripCompiled", timeoutSeconds, ct);
            if (strip["exitCode"]?.GetValue<int>() != 0)
                return Failed(result, "writeFailed", "Stripping compiled code failed; nothing was written.", strip);

            // rebuilt in the work folder and copied over the VI only when whole
            var rebuilt = Path.Combine(work, "rebuilt.vi");
            var rebuild = JsonNode.Parse(await py.RebuildAsync(mainXml, rebuilt, timeoutSeconds, ct));
            if (rebuild?["ok"]?.GetValue<bool>() != true || !File.Exists(rebuilt))
                return Failed(result, "writeFailed", "The rebuild failed; the VI is untouched.", rebuild);
            File.Copy(rebuilt, entry.ViPath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return Failed(result, "writeFailed", e.Message, null);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        string? onDisk = null;
        try { onDisk = ViFile.Description(entry.ViPath); }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException
                                      or OverflowException)
        {
            result["note"] = $"The written VI could not be read back: {e.Message}";
        }
        var verified = onDisk is not null && AnsiText.Comparable(onDisk) == AnsiText.Comparable(entry.Description);
        var iconAfter = SafeIconHash(entry.ViPath);
        var iconUnchanged = iconBefore is not null && iconBefore == iconAfter;
        result["verified"] = verified;
        result["iconUnchanged"] = iconBefore is null || iconAfter is null ? null : JsonValue.Create(iconUnchanged);
        result["ok"] = verified && (iconBefore is null || iconUnchanged);
        if (!verified && result["note"] is null)
            result["note"] = "The written file does not carry the text asked for.";
        else if (verified && iconBefore is not null && !iconUnchanged)
            result["note"] = "The description is on disk, but the icon pixels changed - which this call must " +
                             "never do. Inspect the icon.";
        return result;
    }

    private static JsonObject Failed(JsonObject result, string kind, string note, JsonNode? detail)
    {
        result["ok"] = false;
        result["verified"] = false;
        result["errorKind"] = kind;
        result["note"] = note;
        if (detail is not null) result["detail"] = detail.DeepClone();
        return result;
    }

    internal sealed record Entry(int Index, string ViPath, string Description);

    /// <summary>
    /// The entries, or the refusal for the WHOLE batch. A batch is refused rather than half-run
    /// for anything decidable here, so a typo in entry 40 does not leave 39 VIs changed.
    /// </summary>
    internal static (List<Entry> Entries, string? Refusal) Parse(string entriesJson)
    {
        var entries = new List<Entry>();
        try
        {
            if (string.IsNullOrWhiteSpace(entriesJson))
                throw new ArgumentException("entriesJson is empty, so this call asks for nothing.");
            if (JsonNode.Parse(entriesJson) is not JsonArray array)
                throw new ArgumentException("entriesJson must be a JSON array of {viPath, description}.");
            if (array.Count == 0)
                throw new ArgumentException("entriesJson is an empty array, so this call asks for nothing.");

            for (var i = 0; i < array.Count; i++)
            {
                if (array[i] is not JsonObject o)
                    throw new ArgumentException($"entriesJson[{i}] is not a JSON object.");
                TestTools.RejectUnknownCaseKeys(o, i, EntryKeys, arrayName: "entriesJson");
                if (o["viPath"] is not JsonValue p || !p.TryGetValue<string>(out var path)
                    || string.IsNullOrWhiteSpace(path))
                    throw new ArgumentException($"entriesJson[{i}] has no \"viPath\" string.");
                if (o["description"] is not JsonValue d || !d.TryGetValue<string>(out var text))
                    throw new ArgumentException($"entriesJson[{i}] has no \"description\" string.");
                entries.Add(new Entry(i, Path.GetFullPath(path), text));
            }
        }
        catch (Exception e) when (e is ArgumentException or JsonException)
        {
            return ([], Json.Error("badArguments", e.Message));
        }

        foreach (var e in entries)
        {
            if (!e.ViPath.EndsWith(".vi", StringComparison.OrdinalIgnoreCase))
                return ([], Json.Error("notAVi",
                    $"entriesJson[{e.Index}] names '{e.ViPath}', which is not a .vi. Only .vi files are " +
                    "covered by the measured route; a class or library description is set with " +
                    "lvai_set_class_description.", new { index = e.Index, viPath = e.ViPath }));
            if (!File.Exists(e.ViPath))
                return ([], Json.Error("viMissing", $"entriesJson[{e.Index}]: no file at '{e.ViPath}'.",
                    new { index = e.Index, viPath = e.ViPath }));
        }

        if (entries.GroupBy(e => e.ViPath, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1)
            is { } twice)
            return ([], Json.Error("badArguments",
                $"'{twice.Key}' is listed {twice.Count()} times; which description should win is not " +
                "decidable here.", new { viPath = twice.Key }));

        foreach (var e in entries)
            if (OwnerDescriptionTools.TextRefusal(e.Description, $"entriesJson[{e.Index}].description",
                    new { index = e.Index, viPath = e.ViPath }) is { } bad)
                return ([], bad);

        return ([.. entries.Select(e => e with { Description = AnsiText.CrLf(e.Description) })], null);
    }

    /// <summary>One VI's verdict: the helper's stages, then the SAVED FILE's STRG and icon.</summary>
    internal static JsonObject Verdict(Entry entry, IReadOnlyList<LvValuesXml.Value>? values,
                                       string? helperError, string? iconBefore, string? iconAfter)
    {
        var result = new JsonObject { ["viPath"] = entry.ViPath, ["ok"] = false, ["verified"] = false };
        if (values is null || values.Count == 0)
        {
            result["errorKind"] = "helperDidNotAnswer";
            result["note"] = "The helper returned no values" + (helperError is null ? "." : $": {helperError}");
            return result;
        }

        result["descriptionBefore"] = HousekeepingHelpers.Scalar(values, "description before");
        if (HousekeepingHelpers.FirstFailure(values, "open error") is { } open)
        {
            result["errorKind"] = "viOpenFailed";
            result["errorCode"] = open.Code;
            result["errorSource"] = open.Source;
            return result;
        }
        // ANOTHER VI OF THE SAME NAME, ALREADY IN MEMORY, IS WHAT Open VI Reference HANDS BACK.
        // Measured 2026-10-17 on pylabview, where the helper runs in LabVIEW's main instance: with
        // a same-named Caller.vi and M1.vi from another folder loaded, the call wrote and saved
        // THOSE files and reported only that the asked-for files did not change. The helper now
        // writes nothing unless the opened VI's own path is the one asked for.
        if (values.Any(v => string.Equals(v.Name, "path matches", StringComparison.OrdinalIgnoreCase))
            && !HousekeepingHelpers.IsTrue(values, "path matches"))
        {
            var opened = HousekeepingHelpers.Scalar(values, "opened path");
            result["errorKind"] = "viPathMismatch";
            result["openedPath"] = opened;
            result["note"] = "LabVIEW already has a VI of this name in memory from another path" +
                             (string.IsNullOrEmpty(opened) ? "" : $" ('{opened}')") + ", and opening '" +
                             entry.ViPath + "' handed that one back - so nothing was written. Close the " +
                             "other VI (Don't Save if you do not want its changes), then call again.";
            return result;
        }
        if (HousekeepingHelpers.IsTrue(values, "unsaved"))
        {
            result["errorKind"] = "viHasUnsavedChanges";
            result["note"] = "The VI already carries unsaved changes in LabVIEW, and Save.Instrument would " +
                             "write those too - so nothing was written. Save or revert it first.";
            return result;
        }
        if (HousekeepingHelpers.FirstFailure(values, "save error", "error out") is { } stage)
        {
            result["errorKind"] = stage.Stage == "save error" ? "writeOrSaveFailed" : "helperFailed";
            result["errorCode"] = stage.Code;
            result["errorSource"] = stage.Source;
            return result;
        }

        string? onDisk = null;
        try { onDisk = ViFile.Description(entry.ViPath); }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException
                                      or OverflowException)
        {
            result["note"] = $"The saved VI could not be read back: {e.Message}";
        }

        var verified = onDisk is not null
                       && AnsiText.Comparable(onDisk) == AnsiText.Comparable(entry.Description);
        var iconUnchanged = iconBefore is not null && iconBefore == iconAfter;
        result["verified"] = verified;
        result["iconUnchanged"] = iconBefore is null || iconAfter is null
            ? null : JsonValue.Create(iconUnchanged);
        result["labviewReadBackMatches"] = AnsiText.Comparable(
            HousekeepingHelpers.Scalar(values, "description after")) == AnsiText.Comparable(entry.Description);
        result["ok"] = verified && iconUnchanged;
        if (!verified && result["note"] is null)
            result["note"] = result["labviewReadBackMatches"]!.GetValue<bool>()
                ? "LabVIEW reads the new text back, but the saved file does not carry it - in memory only."
                : "The saved file does not carry the text asked for.";
        else if (verified && !iconUnchanged)
            result["note"] = "The description is on disk, but the icon pixels changed - which this call " +
                             "must never do. Inspect the icon.";
        return result;
    }

    private static string? SafeIconHash(string viPath)
    {
        try { return ViFile.IconHash(viPath); }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException
                                      or OverflowException) { return null; }
    }
}
