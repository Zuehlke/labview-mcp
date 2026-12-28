using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Changing ONE labelled block diagram constant of an existing VI, in place.
///
/// WHY THIS IS A TOOL. A negative control - break one expectation, confirm exactly one failure,
/// restore it - cost TWO full regenerations of the test, about 56 s each, because nothing could
/// change a single constant: measured 2026-09-25 on the third TypedefAfterGDevCon build. The
/// generators label every constant they write (`written 1`, `expected 2`), so the constant is
/// addressable, and `{LV.Constant}` `Value` is writable through VI Server. Measured the same day on
/// one probe VI carrying an int32, a double, a boolean, a string and an enum: every value written
/// was in the saved file on the next export and in the VI's output on the next run - a double
/// written into the int32 and the enum constants is converted by LabVIEW.
///
/// Numeric, boolean, string and enum constants - and since 2026-09-25 ARRAYS and CLUSTERS of those,
/// written as the same AIXML literal the generators author (<c>[[1,Ada],[2,Alan]]</c>). The third
/// ATM build found why that mattered: lvai_generate_test now labels its expectations for exactly
/// this tool, and the first subject it was accepted on returns a 2D string array, which this tool
/// refused. LvXmlLiteral builds LabVIEW's own XML from the literal and the constant's EXPORTED type,
/// and the helper sets it through Unflatten From XML into a variant. A path is still refused: its
/// literal carries AIXML escapes, and nobody has measured what comes back.
/// </summary>
[McpServerToolType]
internal sealed class ConstantTools
{
    internal const string HelperAixmlFileName = "lvbd_set_constant.xml";

    [McpServerTool(Name = "lvai_set_constant", Destructive = true, OpenWorld = true,
                   Title = "Set one labelled block diagram constant of a VI")]
    [Description("""
        Edit: sets ONE block diagram constant, found by its exact LABEL (or constantUid), and saves the VI in place -
        no regeneration. The cheap NEGATIVE CONTROL for a generated test (its constants are labelled
        `written 1`, `expected 2`): set an expectation wrong, run, confirm one failure, set it back.
        The value is text converted to the constant's type: a number (integer, float, enum - an enum
        also takes an item name), TRUE/FALSE or 1/0, a string; an ARRAY or CLUSTER takes the AIXML
        literal (`[[9,X,Y,1]]`, `[true,5000,src]`) as lvai_generate_test lists under
        `expectedConstants`, members string, bool or numeric. A path, or an enum inside a compound,
        is refused. `verified` comes from a fresh export (`before` and `after` too). A label absent
        or present twice is refused with the labels that exist. The default route writes the FILE
        with no LabVIEW (a pinned save version is kept) and refuses a VI LabVIEW holds in memory
        (`viInMemory`); route "labview" writes through VI Server.
        """)]
    public async Task<string> SetConstantAsync(
        [Description(@"Absolute path to the .vi - it is saved in place")] string viPath,
        [Description("The constant's block diagram label, exactly - e.g. 'expected 2'. Empty with constantUid")]
        string constantLabel,
        [Description("The new value as text - '2', '0.5', 'TRUE', 'CH9', or an enum item name. A string may contain line breaks")]
        string value,
        [Description("Local budget in seconds, per step")] int timeoutSeconds = 180,
        CancellationToken ct = default,
        [Description("""
            "file" (default): written into the VI file with no LabVIEW, the pinned save version kept.
            "labview": VI Server's Value write, which saves the VI in the running version.
            """)]
        string? route = null,
        [Description("A constant WITHOUT a label: its `uid` in the VI's current AIXML export, instead of constantLabel (file route)")]
        string? constantUid = null) =>
        await Rpc.GuardAsync(() => BackendRoute.WithBackendAsync(async () =>
        {
            if (route is { Length: > 0 } && route != FileRoute && route != LabViewRoute)
                return Json.Error("badArguments", $"route '{route}' is not known: \"{FileRoute}\" (default) or \"{LabViewRoute}\".");
            var vi = Path.GetFullPath(viPath);
            if (!File.Exists(vi))
                return Json.Error("fileNotFound", $"No VI at '{vi}'.", new { viPath });
            if (string.IsNullOrEmpty(constantLabel) == string.IsNullOrEmpty(constantUid))
                return Json.Error("badArguments", "Name the constant by constantLabel, or by constantUid (its `uid` in the VI's AIXML export) - one of the two.");
            var byUid = !string.IsNullOrEmpty(constantUid);
            if (byUid && route == LabViewRoute)
                return Json.Error("badArguments", "constantUid is for the file route; VI Server finds a constant by its label only.");
            // A LINE BREAK IS FINE SINCE 2026-09-25: lvai_run_vi_and_read_values encodes it for the
            // wire and its typed helper decodes it, so the multi-line message expectations the
            // fourth ATM cold build could not break for a negative control are reachable now.

            // ---- 1. which constant, and of what type - from the VI's own export
            var before = await ExportAsync(vi, timeoutSeconds, ct);
            if (before is null)
                return Json.Error("exportFailed", $"'{Path.GetFileName(vi)}' could not be exported.");
            var (target, refusal) = byUid ? FindByUid(before, constantUid!) : Find(before, constantLabel);
            if (refusal is not null) return refusal;
            var type = (string?)target!.Attribute("type") ?? "";
            var (kind, text, why) = Convert(type, value);
            if (kind is null)
                return Json.Error("constantTypeNotSettable", why!,
                    new { constantLabel, type });

            // ---- 2. the write
            if (StatusTools.ScriptsDirectory() is not { } scripts)
                return Json.Error("noScriptsDirectory", "The scripts folder next to the exe is missing.");
            var fileRoute = route is null or FileRoute;
            int? code;
            JsonObject? values = null;
            string? rounded = null;
            if (fileRoute)
            {
                var literal = FileLiteral(type, kind, value, text, out rounded);
                if (await WriteIntoFileAsync(vi, byUid ? "uid:" + constantUid!.Trim() : "label:" + constantLabel, type, literal, scripts, timeoutSeconds, ct)
                    is { } failure) return failure;
                code = 0;
                if (rounded is not null) text = rounded;
            }
            else
            {
                var helper = await HelperAsync(Path.Combine(scripts, HelperAixmlFileName), timeoutSeconds, ct);
                if (helper.Failure is not null) return helper.Failure;
                var ran = JsonNode.Parse(await new RunTools().RunViAndReadValuesAsync(
                    helper.Vi!, new JsonObject
                    {
                        ["vi path"] = vi,
                        ["constant label"] = constantLabel,
                        ["value"] = text,
                        ["kind"] = kind,
                    }.ToJsonString(), timeoutSeconds: timeoutSeconds, ct: ct)) as JsonObject;
                values = ran?["values"] as JsonObject;
                code = int.TryParse(Str("helperCode"), out var c) ? c : null;
            }
            string? Str(string name) => (values?[name == "helperCode" ? "code" : name] as JsonObject)?["value"]?.GetValue<string>();

            // ---- 3. the verdict, from the file
            var after = await ExportAsync(vi, timeoutSeconds, ct);
            var afterValue = after is null ? null
                : (string?)Constants(after).FirstOrDefault(e => byUid ? (string?)e.Attribute("uid") == constantUid!.Trim() : Label(e) == constantLabel)?.Attribute("value");
            var verified = afterValue is not null && kind switch
            {
                "Compound" => LvXmlLiteral.Same(type, value, Unescape(afterValue)),
                // a string's export carries AIXML escapes (\0A, \5C) where the caller wrote the
                // characters themselves - compared raw, a backslash or a line break never matched
                "String" => string.Equals(Unescape(afterValue, keepSeparators: false), value,
                                          StringComparison.Ordinal),
                _ => Same(kind, afterValue, text),
            };

            return Json.Document(new JsonObject
            {
                ["ok"] = verified && code is 0,
                ["viPath"] = vi,
                ["constantLabel"] = constantLabel,
                ["constantUid"] = byUid ? constantUid!.Trim() : null,
                ["type"] = type,
                ["kind"] = kind,
                ["before"] = (string?)target.Attribute("value"),
                ["asked"] = value,
                ["after"] = afterValue,
                ["verified"] = verified,
                ["route"] = fileRoute ? FileRoute : LabViewRoute,
                ["roundedTo"] = rounded,
                ["helperErrorCode"] = fileRoute ? null : code,
                ["helperErrorSource"] = fileRoute ? null : Str("source"),
                ["note"] = verified
                    ? fileRoute
                        ? "The constant holds the new value in the file, written with no LabVIEW and read back " +
                          "from its export; the file kept its save version."
                        : "The constant holds the new value in the saved VI, read back from its export."
                    : fileRoute
                        ? "The written VI does NOT hold the value asked for."
                        : "The saved VI does NOT hold the value asked for - read helperErrorCode, and " +
                          "check that no project holding this VI is open in the IDE.",
            });
        }));

    internal const string FileRoute = "file";
    internal const string LabViewRoute = "labview";

    /// <summary>
    /// The AIXML literal the composer encodes for this constant. VI Server converts a fraction
    /// into an integer constant by rounding to the nearest even integer, as LabVIEW coerces; the
    /// composer truncates - so the rounding happens here, and is reported.
    /// </summary>
    internal static string FileLiteral(string type, string kind, string value, string text, out string? rounded)
    {
        rounded = null;
        if (kind == "Compound") return value;           // the caller's literal; `text` is XML here
        if (kind == "Boolean") return Truthy(value) ? "true" : "false";
        if (kind != "Digital") return text;
        var bare = type.Trim() is var t && t.IndexOf('{') is var brace and >= 0 ? t[..brace] : type.Trim();
        var integer = bare is "int8" or "int16" or "int32" or "int64" or "uint8" or "uint16" or "uint32" or "uint64";
        if (integer && !long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
            && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
        {
            rounded = Math.Round(d, MidpointRounding.ToEven).ToString("R", CultureInfo.InvariantCulture);
            return rounded;
        }
        return text;
    }

    /// <summary>
    /// THE FILE ROUTE (2026-12-05): a constant is its `ConstValue` in the diagram heap plus display
    /// caches, so `pylv-set-constant.py` writes the composer's bytes for the literal and refits
    /// the box; compiled code is stripped, the VI rebuilt beside itself and copied over. Measured
    /// on seven kinds: the bytes equal VI Server's write, and LabVIEW runs and draws the result.
    /// A VI LabVIEW holds in memory is refused - its next save would write the old value back.
    /// </summary>
    private async Task<string?> WriteIntoFileAsync(string vi, string which, string type, string literal,
                                                   string scripts, int timeoutSeconds, CancellationToken ct)
    {
        if (PyLabview.Locate() is not { } bundle)
            return Json.Error("notProvisioned", PyLabview.NotProvisionedMessage());
        var memory = await new StaleInMemoryGuard().ReadingAsync(Math.Min(timeoutSeconds, 60), ct);
        if (memory.Held.TryGetValue(vi, out var where))
            return Json.Error("viInMemory",
                $"LabVIEW holds this VI in memory ({where.Context} instance" +
                (where.Modified ? ", with UNSAVED changes" : "") + "), and its next save would write the old " +
                "value back. Nothing was written. Close it or its project, then call again - or pass " +
                "route \"labview\".", new { viPath = vi });
        var work = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "set-constant", Guid.NewGuid().ToString("N")[..12]);
        try
        {
            var py = new PyLabviewTools();
            var extract = JsonNode.Parse(await py.ExtractAsync(vi, work, annotate: false, timeoutSeconds, ct));
            var mainXml = extract?["mainXml"]?.GetValue<string>();
            if (mainXml is null || !File.Exists(mainXml))
                return Json.Error("extractFailed", "pylabview could not read the VI; nothing was written.",
                                  new { viPath = vi, extract = extract?.DeepClone() });
            var valueFile = Path.Combine(work, "value.txt");
            await File.WriteAllTextAsync(valueFile, literal, new System.Text.UTF8Encoding(false), ct);
            var set = await BulkTools.RunScriptAsync(bundle, scripts, "pylv-set-constant.py",
                [mainXml, which, type, valueFile], "setConstant", timeoutSeconds, ct);
            if (set["exitCode"]?.GetValue<int>() != 0)
                return Json.Error("writeFailed", "The constant could not be set in the bundle; nothing was written.",
                                  new { viPath = vi, step = set.DeepClone() });
            var strip = await BulkTools.RunScriptAsync(bundle, scripts, "pylv-strip-compiled.py",
                [work, Path.GetFileNameWithoutExtension(mainXml)], "stripCompiled", timeoutSeconds, ct);
            if (strip["exitCode"]?.GetValue<int>() != 0)
                return Json.Error("writeFailed", "Stripping compiled code failed; nothing was written.",
                                  new { viPath = vi, step = strip.DeepClone() });
            var rebuilt = Path.Combine(work, "rebuilt.vi");
            var rebuild = JsonNode.Parse(await py.RebuildAsync(mainXml, rebuilt, timeoutSeconds, ct));
            if (rebuild?["ok"]?.GetValue<bool>() != true || !File.Exists(rebuilt))
                return Json.Error("writeFailed", "The rebuild failed; the VI is untouched.",
                                  new { viPath = vi, rebuild = rebuild?.DeepClone() });
            if (await StaleInMemoryGuard.WriteUnlessHeldAsync(vi, memory, () => File.Copy(rebuilt, vi, overwrite: true),
                                                              timeoutSeconds, ct) is { } loaded)
                return Json.Error("viInMemory", StaleInMemoryGuard.LoadedMeanwhile(loaded) + ". Close it or its project, then call again.",
                                  new { viPath = vi });
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return Json.Error("writeFailed", e.Message, new { viPath = vi });
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    // ------------------------------------------------------------------ pure parts

    /// <summary>Every constant in an export, at any depth - loops and case frames included.</summary>
    internal static IEnumerable<XElement> Constants(XElement vi) =>
        vi.Descendants("Constant");

    private static string? Label(XElement constant) => (string?)constant.Attribute("_name");

    /// <summary>The constant with this uid, or the refusal naming the unlabelled ones there are.</summary>
    internal static (XElement? Constant, string? Refusal) FindByUid(XElement vi, string uid) =>
        Constants(vi).FirstOrDefault(e => (string?)e.Attribute("uid") == uid.Trim()) is { } hit
            ? (hit, null)
            : (null, Json.Error("constantNotFound", $"No block diagram constant has uid '{uid}' in the VI's export.", new
            {
                constantUid = uid,
                constants = Constants(vi).Take(60).Select(e => new { uid = (string?)e.Attribute("uid"), label = Label(e), type = (string?)e.Attribute("type"), value = (string?)e.Attribute("value") }),
            }));

    /// <summary>The one constant carrying the label, or the refusal naming the labels there are.</summary>
    internal static (XElement? Constant, string? Refusal) Find(XElement vi, string label)
    {
        var matches = Constants(vi).Where(e => Label(e) == label).ToList();
        if (matches.Count == 1) return (matches[0], null);
        var labels = Constants(vi).Select(Label).Where(l => l is { Length: > 0 })
                                  .Distinct().ToArray();
        return (null, matches.Count == 0
            ? Json.Error("constantNotFound",
                $"No block diagram constant is labelled '{label}'. Labels are exact.",
                new { constantLabel = label, labels })
            : Json.Error("constantAmbiguous",
                $"{matches.Count} constants are labelled '{label}'; the helper could not tell " +
                "which one is meant. Relabel one of them.",
                new { constantLabel = label, labels }));
    }

    /// <summary>
    /// The helper's `kind` and the text it converts, from the constant's AIXML type - or null and
    /// the reason. An enum item NAME becomes its index, because the helper converts numbers.
    /// </summary>
    internal static (string? Kind, string Text, string? Why) Convert(string type, string value)
    {
        var t = type.Trim();
        if (t == "bool") return ("Boolean", value, null);
        if (t == "string") return ("String", value, null);
        if (LvXmlLiteral.IsCompound(t))
        {
            var (xml, why) = LvXmlLiteral.Build(t, value);
            return xml is null
                ? (null, value, $"'{value}' cannot be set on a `{t}` constant: {why}")
                : ("Compound", xml, null);
        }

        var brace = t.IndexOf('{');
        var bare = brace < 0 ? t : t[..brace];
        var numeric = bare is "int8" or "int16" or "int32" or "int64" or "uint8" or "uint16"
            or "uint32" or "uint64" or "single" or "double" or "float" or "extended";
        if (!numeric)
            return (null, value, $"A `{t}` constant is not settable from text - only numeric, " +
                                 "boolean, string and enum constants are.");
        if (brace < 0)
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _)
                ? ("Digital", value, null)
                : (null, value, $"'{value}' is not a number, and the constant is `{t}`.");

        // an ENUM: `uint16{Off,Voltage,Current}` - an index, or an item name
        var items = t[(brace + 1)..t.LastIndexOf('}')].Split(',');
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
            return index >= 0 && index < items.Length
                ? ("Digital", value, null)
                : (null, value, $"{index} is not an item of `{t}` - it has {items.Length}.");
        var named = Array.IndexOf(items, value);
        return named >= 0
            ? ("Digital", named.ToString(CultureInfo.InvariantCulture), null)
            : (null, value, $"'{value}' is neither an index nor an item of `{t}`.");
    }

    /// <summary>Whether the exported value is the one written, compared as the kind reads it.</summary>
    internal static bool Same(string kind, string exported, string written) => kind switch
    {
        "Digital" => double.TryParse(exported, NumberStyles.Float, CultureInfo.InvariantCulture, out var a)
                     && double.TryParse(written, NumberStyles.Float, CultureInfo.InvariantCulture, out var b)
                     && a.Equals(b),
        "Boolean" => string.Equals(exported, Truthy(written) ? "true" : "false",
                                   StringComparison.OrdinalIgnoreCase),
        _ => string.Equals(exported, written, StringComparison.Ordinal),
    };

    /// <summary>
    /// An exported literal with its AIXML escapes resolved (<c>\5C</c> to a backslash). Only the
    /// EXPORTED side needs it: the caller's literal is plain text, the way lvai_generate_test
    /// reports it. The separators inside a compound are never escaped, so resolving first cannot
    /// merge two members.
    /// </summary>
    internal static string Unescape(string exported, bool keepSeparators = true) =>
        // A BACKSLASH is DOUBLED in an exported value (NI's spelling, and the reader's since
        // 2026-10-12): `C:\\5C` is `C:\5C`. Read left to right, so `\\` is never half of a `\XX`;
        // until 2026-12-05 only `\XX` was undone and a string with a backslash never verified.
        System.Text.RegularExpressions.Regex.Replace(exported, @"\\(\\|[0-9A-Fa-f]{2})",
            m => m.Groups[1].Value == "\\" ? "\\"
                : ((char)System.Convert.ToInt32(m.Groups[1].Value, 16)) is var ch
                  && keepSeparators && ch is ',' or '[' or ']'
                ? m.Value : ch.ToString());

    private static bool Truthy(string text) =>
        text.Trim().Equals("TRUE", StringComparison.OrdinalIgnoreCase) || text.Trim() == "1";

    // ------------------------------------------------------------------ plumbing

    private async Task<XElement?> ExportAsync(string vi, int timeoutSeconds, CancellationToken ct)
    {
        var target = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "setconst",
                                  $"{Path.GetFileNameWithoutExtension(vi)}-{Guid.NewGuid():N}.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var answer = await new AixmlTools().ConvertViToAixmlAsync(
            vi, target, returnContent: true, maxContentChars: 0, timeoutSeconds, refresh: true, ct: ct);
        try { File.Delete(target); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        try
        {
            var xml = (JsonNode.Parse(answer) as JsonObject)?["xml"]?.GetValue<string>();
            return xml is null ? null : XElement.Parse(xml);
        }
        catch (Exception e) when (e is JsonException or System.Xml.XmlException) { return null; }
    }

    private async Task<(string? Vi, string? Failure)> HelperAsync(string aixml, int timeoutSeconds,
                                                                  CancellationToken ct)
    {
        if (!File.Exists(aixml))
            return (null, Json.Error("helperMissing", $"No helper AIXML at '{aixml}'."));
        // The helper is COMPOSED into helpers-pylabview and run over ActiveX
        return (await BackendRoute.ComposedHelperAsync(aixml, timeoutSeconds, ct), null);
    }
}
