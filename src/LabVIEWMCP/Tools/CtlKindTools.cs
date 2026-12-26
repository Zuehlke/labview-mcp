using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Changing a <c>.ctl</c> between Control, Type Def and Strict Type Def IN THE FILE, with no
/// LabVIEW - <c>scripts/pylv-ctl-kind.py</c> on a pylabview bundle, rebuilt in place.
///
/// MEASURED 2026-12-14 (docs/typedef-disconnect.md §15) against LabVIEW 2026's own kind change
/// (VI Server `Control VI Type` written, then Save.Instrument in place) on a DBL, a U16 enum, a
/// cluster and a library member, in every direction: LabVIEW changes the two kind flags, type 1 of
/// the type table (the control's type, or the TypeDef wrapper nesting it), the wrapper's Flag1 (0,
/// or the time of the change for a Strict one) and renumbers the flat table - and nothing else a
/// save does not rewrite anyway. The script's output equals LabVIEW's in all 21 comparisons, and a
/// VI using the three typedefs (controls, constant, indicators) loaded and ran after each change.
/// The lead came from an outside hand-over; the measurement is our own.
/// </summary>
[McpServerToolType]
internal sealed class CtlKindTools
{
    internal const string ScriptFileName = "pylv-ctl-kind.py";

    /// <summary>The script's kind words, in the FILE's order (lvai_describe_ctl's controlVIType).</summary>
    internal static readonly string[] Kinds = ["control", "typedef", "strict"];

    [McpServerTool(Name = "lvai_set_ctl_kind", Destructive = true,
                   Title = "Change a .ctl between Control, Type Def and Strict Type Def, in the file")]
    [Description("""
        Typedef: change a `.ctl` between Control, Type Def and Strict Type Def IN THE FILE, with no
        LabVIEW and no project - the file LabVIEW's own kind change writes (measured on LabVIEW
        2026, every direction, a library member included; save version kept). `kind`: control,
        typedef or strict. A Strict Type Def is stamped with the time of the change, as LabVIEW does.
        Every VI that uses the .ctl is updated by LabVIEW when it next LOADS it (measured: controls,
        indicators, constants of a DBL, an enum, a cluster); the users' files change only when
        LabVIEW saves them. Typedef to control disconnects every instance on that load, and for a
        user that RUNS before it is saved that is ONE-WAY: made a type def again, the .ctl no longer
        reaches it, after a restart too (`usersRunWhileControl`; rebind with lvai_bind_pane_typedef
        route "labview").
        Refused, nothing written: a .ctl LabVIEW holds in memory (`ctlInMemory` - close it first),
        a class's private data control, a flag-patched .ctl LabVIEW never saved
        (`needsLabviewSave`: lvai_resave_ctl), and shapes not measured (`kindRefused` names them).
        The verdict is `verifiedFromFile`, read back from the saved file.
        """)]
    public async Task<string> SetCtlKindAsync(
        [Description(@"Absolute path to the .ctl to change in place")] string ctlPath,
        [Description("The kind to write: control, typedef or strict")] string kind,
        [Description("Local budget in seconds, per step (default: 120)")] int timeoutSeconds = 120,
        CancellationToken ct = default) =>
        await Rpc.GuardAsync(async () =>
        {
            var total = Stopwatch.StartNew();
            var target = (kind ?? "").Trim().ToLowerInvariant() switch
            {
                "control" or "plain" => "control",
                "typedef" or "type def" or "type definition" => "typedef",
                "strict" or "strict typedef" or "strict type def" => "strict",
                _ => null,
            };
            if (target is null)
                return Json.Error("badArguments", $"kind must be control, typedef or strict, not '{kind}'.");
            if (string.IsNullOrWhiteSpace(ctlPath) || !Path.IsPathFullyQualified(ctlPath))
                return Json.Error("badArguments", "ctlPath must be an absolute path to a .ctl.");
            var path = Path.GetFullPath(ctlPath);
            if (!string.Equals(Path.GetExtension(path), ".ctl", StringComparison.OrdinalIgnoreCase))
                return Json.Error("badArguments", $"Only a .ctl has a kind - '{Path.GetFileName(path)}' is not one.");
            if (!File.Exists(path))
                return Json.Error("badArguments", $"No file at ctlPath '{path}'.");
            if (PyLabview.Locate() is not { } bundle)
                return Json.Error("notProvisioned", PyLabview.NotProvisionedMessage());
            if (StatusTools.ScriptsDirectory() is not { } scripts)
                return Json.Error("noScriptsDirectory", "The scripts folder next to the exe is missing.");

            // A .ctl LabVIEW holds would be saved over this file from memory, or go on serving the old kind.
            var memory = await new StaleInMemoryGuard().ReadingAsync(Math.Min(timeoutSeconds, 60), ct);
            if (memory.Held.ContainsKey(path))
                return Json.Error("ctlInMemory",
                    "LabVIEW holds this .ctl in memory, so a change in the file would not reach it and its next " +
                    "save would undo the change. Close it (and every VI using it), or close the project, first. " +
                    "Nothing was written.", new { ctlPath = path });

            var work = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "ctl-kind", Guid.NewGuid().ToString("N")[..12]);
            Directory.CreateDirectory(work);
            var steps = new JsonArray();
            try
            {
                var py = new PyLabviewTools();
                var extract = JsonNode.Parse(await py.ExtractAsync(path, Path.Combine(work, "x"), annotate: false, timeoutSeconds, ct));
                var mainXml = extract?["mainXml"]?.GetValue<string>();
                if (mainXml is null || !File.Exists(mainXml))
                    return Json.Error("extractFailed", "pylabview could not read the .ctl; nothing was written.",
                                      new { ctlPath = path, extract = extract?.DeepClone() });

                var before = CtlTools.Describe(XmlFile.Load(mainXml).Root!, path);
                var fromIndex = before["controlVIType"]!.GetValue<int>();
                if (fromIndex == 3)
                    return Json.Error("kindRefused",
                        "This is a class's PRIVATE DATA control; its kind belongs to the class. Nothing was written.",
                        new { ctlPath = path, reason = "classPrivateData" });
                var from = Kinds[fromIndex];
                if (from == target)
                    return Json.Document(Answer(true, path, from, target, null, false, steps, total,
                        $"'{Path.GetFileName(path)}' is {Name(target)} already; nothing was written."));

                var ran = await BulkTools.RunScriptAsync(bundle, scripts, ScriptFileName,
                    [mainXml, target, Path.GetFileName(path)], "setKind", timeoutSeconds, ct);
                if (ran["exitCode"]?.GetValue<int>() is not 0)
                {
                    var (_, why, detail) = InPlaceEditTools.ScriptRefusal(ran["stderr"]?.GetValue<string>());
                    return Json.Error(why == "needsLabviewSave" ? "needsLabviewSave" : "kindRefused",
                        $"The file route does not take this .ctl ({why}): {detail}. Nothing was written.",
                        new { ctlPath = path, reason = why });
                }
                var scriptAnswer = JsonNode.Parse(ran["stdout"]!.GetValue<string>().Trim())!.AsObject();
                steps.Add(new JsonObject { ["step"] = "setKind", ["answer"] = scriptAnswer.DeepClone() });

                var rebuilt = Path.Combine(work, Path.GetFileName(path));
                var rebuild = JsonNode.Parse(await py.RebuildAsync(mainXml, rebuilt, timeoutSeconds, ct));
                if (rebuild?["ok"]?.GetValue<bool>() != true || !File.Exists(rebuilt))
                    return Json.Error("writeFailed", "The rebuild failed; nothing was written.",
                                      new { ctlPath = path, rebuild = rebuild?.DeepClone() });

                var previous = await File.ReadAllBytesAsync(path, ct);
                if (await StaleInMemoryGuard.WriteUnlessHeldAsync(path, memory, () => File.Copy(rebuilt, path, overwrite: true),
                                                                  timeoutSeconds, ct) is { } loaded)
                    return Json.Error("ctlInMemory", StaleInMemoryGuard.LoadedMeanwhile(loaded) + ". Close it, and every VI using it, then call again.",
                                      new { ctlPath = path });
                var (verified, step) = await VerifyAsync(path, target, work, timeoutSeconds, ct);
                steps.Add(step);
                if (!verified)
                {
                    await File.WriteAllBytesAsync(path, previous, ct);
                    return Json.Document(Answer(false, path, from, target, null, false, steps, total,
                        "The written .ctl did not read back as the kind asked for, so the original was put back. " +
                        "Read the verify step."));
                }
                return Json.Document(Answer(true, path, from, target,
                    scriptAnswer["flag1"]?.GetValue<string>(), true, steps, total,
                    $"'{Path.GetFileName(path)}' changed from {Name(from)} to {Name(target)} in the file, as " +
                    "LabVIEW's own kind change writes it; verified from the saved file. Users update when LabVIEW " +
                    "next loads them."));
            }
            finally
            {
                try { Directory.Delete(work, recursive: true); } catch { /* best effort */ }
            }
        });

    private static string Name(string kind) => kind switch
    {
        "control" => "a plain control",
        "typedef" => "a type def",
        _ => "a strict type def",
    };

    /// <summary>The saved file read back: the kind written, and a typedef still bindable.</summary>
    private static async Task<(bool Ok, JsonObject Step)> VerifyAsync(
        string path, string target, string work, int timeoutSeconds, CancellationToken ct)
    {
        var (mainXml, failure) = await CtlTools.ExtractAsync(path, Path.Combine(work, "verify"), timeoutSeconds, ct);
        if (failure is not null)
            return (false, new JsonObject { ["step"] = "verify", ["error"] = JsonNode.Parse(failure) });
        var described = CtlTools.Describe(XmlFile.Load(mainXml!).Root!, path);
        var kindIndex = described["controlVIType"]!.GetValue<int>();
        var wrapped = described["wrappedType"]?.GetValue<string>();
        var ok = kindIndex == Array.IndexOf(Kinds, target)
                 && (target == "control" ? wrapped != "TypeDef" : described["bindable"]!.GetValue<bool>() && wrapped == "TypeDef");
        return (ok, new JsonObject
        {
            ["step"] = "verify",
            ["controlVIType"] = kindIndex,
            ["controlVITypeName"] = described["controlVITypeName"]?.DeepClone(),
            ["wrappedType"] = wrapped,
            ["bindable"] = described["bindable"]?.DeepClone(),
        });
    }

    private static JsonObject Answer(bool ok, string path, string from, string to, string? flag1, bool written,
                                     JsonArray steps, Stopwatch total, string note) => new()
    {
        ["ok"] = ok,
        ["route"] = "file",
        ["ctlPath"] = path,
        ["from"] = from,
        ["to"] = to,
        ["written"] = written,
        ["verifiedFromFile"] = ok && written,
        // LabVIEW's stamp: seconds since 1904-01-01 UTC, the time the kind became strict
        ["strictStamp"] = to == "strict" ? flag1 : null,
        ["savedAs"] = written ? SaveVersions.Of(path) : null,
        ["users"] = written
            ? "Every VI using this .ctl is updated by LabVIEW when it next loads it, and keeps working (measured " +
              "on controls, indicators and constants). " + (to == "control"
                ? "Each instance is DISCONNECTED from the .ctl on that load; saving the user makes it final. "
                : "") +
              "An outside report says a user copy with Auto-Update from Type Def. turned off breaks under type def " +
              "to control - not measured here."
            : null,
        // Measured 2026-12-15: a user RUN while its .ctl was a plain control keeps the disconnected type
        // in LabVIEW, although its file still links the .ctl - a later type def no longer reaches it.
        ["usersRunWhileControl"] = written && (to == "control" || from == "control")
            ? (to == "control"
                ? "One-way for a user that RUNS before it is saved: made a type def again later, this .ctl no " +
                  "longer reaches it - LabVIEW does not even load the .ctl for it, after a restart too, while " +
                  "the user's file still links it. Save the users now (the disconnect is meant), or change the " +
                  "kind back before any of them runs."
                : "A user that RAN while this .ctl was a plain control does not follow it again: LabVIEW keeps " +
                  "the disconnected type for it although its file links the .ctl. Rebind such a user with " +
                  "lvai_bind_pane_typedef route \"labview\" and projectPath (measured: it then follows the .ctl), " +
                  "or regenerate it.")
            : null,
        ["steps"] = steps,
        ["elapsedMs"] = total.ElapsedMilliseconds,
        ["note"] = note,
    };
}
