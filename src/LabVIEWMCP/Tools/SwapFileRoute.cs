// ============================================================================================
// SwapFileRoute.cs - lvai_swap_subvis written into the FILE: subVI nodes repointed and constants
// replaced with no LabVIEW and no project, on lvai_delete_node's edit route (extract, edit, strip,
// rebuild, read back, back up, replace). scripts/aixml-pylabview/heap_swap.py does the edit; what it
// refuses goes to LabVIEW's Replace. Measured against that Replace, 2026-12-24:
// docs/class-method-tooling.md §6.
// ============================================================================================
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;

namespace LabVIEWMcp.Tools;

internal static class SwapFileRoute
{
    internal const string Script = "pylv-swap-subvis.py";

    /// <summary>For tests: answers in place of the script run.</summary>
    internal static Func<string, JsonObject, Task<string>>? StandIn { get; set; }

    /// <summary>An answer in lvai_swap_subvis's fields, or the reason nothing was written here.</summary>
    internal sealed record Outcome(JsonObject? Answer, string? Kind, string? Detail);

    internal static JsonObject Spec(IEnumerable<SwapTools.NodeSwap> swaps, IEnumerable<SwapTools.ConstantSwap> constants) => new()
    {
        ["swaps"] = new JsonArray([.. swaps.Select(s =>
        {
            var row = new JsonObject { ["socket"] = s.Socket, ["target"] = s.Target };
            if (s.Uid is not null) row["uid"] = s.Uid;
            return (JsonNode)row;
        })]),
        ["constants"] = new JsonArray([.. constants.Select(c =>
            (JsonNode)new JsonObject { ["label"] = c.Label, ["path"] = c.ClassPath })]),
    };

    internal static async Task<Outcome> SwapAsync(string viPath, IReadOnlyList<SwapTools.NodeSwap> swaps,
                                                  IReadOnlyList<SwapTools.ConstantSwap> constants, bool verify,
                                                  int timeoutSeconds, CancellationToken ct)
    {
        foreach (var path in swaps.Select(s => s.Target).Concat(constants.Select(c => c.ClassPath)))
            if (!File.Exists(path))
                return new(null, "targetNotFound", $"There is no file at {path}.");
        if (constants.FirstOrDefault(c => Path.GetExtension(c.ClassPath).ToLowerInvariant() is not (".lvclass" or ".ctl")) is { } other)
            return new(null, "constantKindNotSupported", $"{other.ClassPath} is neither a .lvclass nor a .ctl.");
        var vi = Path.GetFullPath(viPath);
        var started = System.Diagnostics.Stopwatch.StartNew();
        var spec = Spec(swaps, constants);
        string answer;
        if (StandIn is { } stand) answer = await stand(vi, spec);
        else if (AixmlComposer.Locate(out var missing) is not { } setup) return new(null, "notProvisioned", missing);
        else
            answer = await new DiagramEditTools().EditAsync(vi, Script, spec, AixmlComposer.DonorArgs(setup, vi, []),
                                                            dryRun: false, verify, timeoutSeconds, ct);
        var done = JsonNode.Parse(answer)!.AsObject();
        return Read(vi, done, swaps, constants, started.ElapsedMilliseconds);
    }

    /// <summary>The edit's answer in the fields lvai_swap_subvis has always had.</summary>
    internal static Outcome Read(string vi, JsonObject done, IReadOnlyList<SwapTools.NodeSwap> swaps,
                                 IReadOnlyList<SwapTools.ConstantSwap> constants, long elapsedMs)
    {
        if (done["swapped"] is not JsonArray swapped)       // refused before the diagram was edited
            return new(null, done["errorKind"]?.GetValue<string>() ?? "fileRouteFailed",
                       (done["error"] ?? done["errorMessage"])?.GetValue<string>().Replace(" Nothing was written.", "").Trim()
                       ?? "The edit script gave no answer.");
        if (done["restored"]?.GetValue<bool>() == true)
            return new(null, "viDoesNotLoad", "LabVIEW could not open the edited VI, and the file as it was is back: " +
                                              done["openError"]);
        var written = done["saved"]?.GetValue<bool>() == true;
        var missing = done["socketsNotOnDiagram"] as JsonArray ?? [];
        var matches = done["constantMatches"] as JsonObject ?? [];
        var perLabel = constants.Select(c => (c.Label, Matches: matches[c.Label]?.GetValue<int>() ?? 0)).ToList();
        var outcome = new SwapTools.ConstantOutcome(written ? constants.Count : 0, perLabel,
            [.. perLabel.Where(p => p.Matches > 1)], [.. perLabel.Where(p => p.Matches == 0).Select(p => p.Label)],
            done["constantsSeen"]?.GetValue<int>());
        var before = done["diagramSubVisBefore"]?.DeepClone();
        var broken = done["executable"]?.GetValue<bool>() == false;
        var ok = written && done["ok"]?.GetValue<bool>() == true;
        var answer = new JsonObject
        {
            ["ok"] = ok,
            ["viPath"] = vi,
            ["route"] = OwnerDescriptionTools.FileRoute,
            ["nodesSwapped"] = written ? swapped.Count : 0,
            ["nodesAsked"] = swaps.Count,
            ["constantsSwapped"] = outcome.Swapped,
            ["constantsAsked"] = constants.Count,
            ["constantMatches"] = outcome.MatchesJson(),
            ["constantsAmbiguous"] = outcome.AmbiguousJson(),
            ["constantsNotOnDiagram"] = outcome.Missing.Count == 0
                ? null : new JsonArray([.. outcome.Missing.Select(m => (JsonNode)m!)]),
            ["constantsSeen"] = outcome.Seen,
            ["socketsLeft"] = written ? 0 : null,
            ["socketsNotOnDiagram"] = missing.Count == 0 ? null : missing.DeepClone(),
            ["diagramSubVis"] = written ? done["diagramSubVis"]?.DeepClone() : before?.DeepClone(),
            ["diagramSubVisBefore"] = written ? before : null,
            ["callTargets"] = written ? done["callTargets"]?.DeepClone() : null,
            ["swapped"] = written ? swapped.DeepClone() : null,
            ["verified"] = done["verified"]?.DeepClone(),
            ["execState"] = done["execState"]?.DeepClone(),
            ["executable"] = done["executable"]?.DeepClone(),
            ["errorKind"] = done["errorKind"]?.DeepClone()
                ?? (missing.Count > 0 ? "socketNotOnDiagram"
                    : outcome.Ambiguous.Count > 0 ? "constantLabelAmbiguous"
                    : outcome.Missing.Count > 0 ? "constantLabelNotOnDiagram"
                    : broken ? "notExecutableAfterSwap" : null),
            ["backupPath"] = done["backupPath"]?.DeepClone(),
            ["savedAs"] = done["savedAs"]?.DeepClone(),
            ["totalElapsedMs"] = elapsedMs,
        };
        foreach (var key in new[] { "errors", "linkerErrors", "execStateNote", "passThroughRetyped", "labviewPidsGone" })
            if (done[key] is { } value) answer[key] = value.DeepClone();
        answer["note"] = Note(written, broken, missing, outcome);
        return new(answer, null, null);
    }

    private static string Note(bool written, bool broken, JsonArray missing, SwapTools.ConstantOutcome constants)
    {
        if (!written && missing.Count > 0)
            return "NOTHING WAS WRITTEN: " + string.Join(", ", missing.Select(m => $"'{m}'")) + " is not on the diagram. " +
                   "`diagramSubVis` lists the names that are; a node that calls a class or library member carries its " +
                   "QUALIFIED name (`Pump.lvclass:Read.vi`).";
        if (!written && (constants.Ambiguous.Count > 0 || constants.Missing.Count > 0))
            return "NOTHING WAS WRITTEN. " + string.Join(" ",
                constants.Ambiguous.Select(a => $"'{a.Label}' is the label of {a.Matches} constants: give each its own " +
                                                "`_name` and generate the VI again.")
                .Concat(constants.Missing.Select(m => $"No constant is labelled '{m}'.")));
        return broken
            ? "The swap is in the file, and LabVIEW reads the VI as NOT executable - `errors` says why. If it was executable " +
              "before, put `backupPath` back and call with route \"labview\"."
            : "Written into the file with no LabVIEW and no project: every node a socket names calls its target, every other " +
              "object kept its uid, place and wires, and the save version is kept.";
    }
}
