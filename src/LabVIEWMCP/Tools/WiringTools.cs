using System.ComponentModel;
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// lvai_check_wiring: does a saved VI (or another AIXML file) carry the wiring of its plan, and,
/// for an AIXML candidate, the plan's input wires written back (issues #280, #281). The comparison
/// is <see cref="WiringCheck"/>; this class reads the VI with our reader and writes the repair.
/// </summary>
[McpServerToolType]
internal sealed class WiringTools
{
    [McpServerTool(Name = "lvai_check_wiring", Title = "Check a VI's wiring against its plan")]
    [Description("""
        Inspect: does a VI carry the WIRING of its plan? For every wired input terminal it compares
        which output of which element drives it - in the plan (the AIXML the VI was meant to be)
        and in the candidate: a saved VI (read with our reader, no LabVIEW) or another AIXML file.
        Catches what validation, execState and the build contract cannot: two sources exchanged on
        a Subtract, an array bypassing a step, a chain wired around a repeated call. Uids, net names,
        `inputs` order, tunnel `_id`s and an error case's `Error ..` spelling may differ: elements
        are paired by kind, name or target and their wired neighbourhood. Structures, frames,
        tunnels and shift registers are compared too, and each Control's and Indicator's type, pane
        slot, connection and ctl. `differences` names each one in the plan's terms (missing,
        unexpected, moved, driver, panel); `matched` is true only with none. An inline
        expression on a `cond` is listed under `notChecked`. Use it after regenerating an EDITED VI
        (plan: its earlier export; only the intended changes may differ) or to confirm a generated
        VI against its authored AIXML.
        With repairedAixmlPath and an AIXML candidate it writes the candidate with the plan's INPUT
        wires restored - only those nets are edited in its text, the rest stays byte for byte, and
        the original is untouched; a missing, extra or moved element or a panel difference refuses
        the repair.
        """)]
    public async Task<string> CheckWiringAsync(
        [Description("Absolute path of the plan: the AIXML the VI is meant to carry")] string planAixmlPath,
        [Description("Absolute path of the saved .vi to check (read by our reader); or give candidateAixmlPath")]
        string? viPath = null,
        [Description("Absolute path of an AIXML candidate instead of a VI, e.g. an export or an edited copy of the plan")]
        string? candidateAixmlPath = null,
        [Description("""
            With candidateAixmlPath only: write the candidate here with every differing INPUT wire
            set as the plan has it. Never the plan's or the candidate's own path.
            """)]
        string? repairedAixmlPath = null,
        [Description("Local budget in seconds for reading the VI")]
        int timeoutSeconds = 120,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(viPath) == string.IsNullOrWhiteSpace(candidateAixmlPath))
            return Json.Error("badArguments", "Give exactly one candidate: viPath (a saved VI) or candidateAixmlPath.");
        if (!File.Exists(planAixmlPath))
            return Json.Error("planNotFound", $"No plan at {planAixmlPath}.", new { planAixmlPath });
        if (repairedAixmlPath is { Length: > 0 })
        {
            if (candidateAixmlPath is not { Length: > 0 })
                return Json.Error("badArguments", "repairedAixmlPath repairs an AIXML candidate: give candidateAixmlPath, not viPath. " +
                                                  "A VI is repaired by composing the plan again.");
            if (SamePath(repairedAixmlPath, candidateAixmlPath) || SamePath(repairedAixmlPath, planAixmlPath))
                return Json.Error("badArguments", "repairedAixmlPath must be a new file - neither the plan nor the candidate is overwritten.");
        }

        var plan = await File.ReadAllTextAsync(planAixmlPath, ct);
        string candidate;
        string candidateFrom;
        if (viPath is { Length: > 0 })
        {
            if (!File.Exists(viPath)) return Json.Error("viNotFound", $"No VI at {viPath}.", new { viPath });
            if (AixmlComposer.Locate(out var missing) is not { } setup)
                return Json.Error("readerNotAvailable", missing, new { viPath });
            var scratch = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", "wiring", $"{Guid.NewGuid():N}.xml");
            try
            {
                // refresh: the VI may have been rewritten a moment ago, and only its own file counts
                var read = (await CachedReader.ReadAsync(setup, viPath, scratch, timeoutSeconds, ct, refresh: true)).Result;
                if (!read.Written)
                    return Json.Error("readFailed", $"The reader could not read {viPath}: {read.Message}", new { viPath });
                candidate = await File.ReadAllTextAsync(scratch, ct);
            }
            finally
            {
                try { if (File.Exists(scratch)) File.Delete(scratch); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            candidateFrom = "a fresh export of the VI by vi2aixml.py";
        }
        else
        {
            if (!File.Exists(candidateAixmlPath)) return Json.Error("candidateNotFound", $"No candidate at {candidateAixmlPath}.");
            candidate = await File.ReadAllTextAsync(candidateAixmlPath!, ct);
            candidateFrom = "the AIXML file";
        }

        WiringCheck.Outcome outcome;
        try { outcome = WiringCheck.Compare(plan, candidate); }
        catch (FormatException bad) { return Json.Error("notComparable", bad.Message, new { planAixmlPath, viPath, candidateAixmlPath }); }

        var answer = new JsonObject
        {
            ["ok"] = true,
            ["matched"] = outcome.Matched,
            ["wiredInputs"] = outcome.WiredInputs,
            ["elementsPaired"] = outcome.Pairs.Count,
            ["differenceCount"] = outcome.Differences.Count,
            ["differences"] = WiringCheck.ToJson(outcome.Differences.Take(50)),
            ["planAixmlPath"] = planAixmlPath,
            ["candidate"] = viPath ?? candidateAixmlPath,
            ["candidateFrom"] = candidateFrom,
        };
        if (outcome.Differences.Count > 50) answer["differencesOmitted"] = outcome.Differences.Count - 50;
        if (outcome.NotChecked.Count > 0) answer["notChecked"] = new JsonArray(outcome.NotChecked.Select(n => (JsonNode)n!).ToArray());

        if (repairedAixmlPath is { Length: > 0 })
        {
            var repaired = WiringCheck.Repair(candidate, outcome);
            if (repaired.Refusal is { } refusal)
            {
                answer["repaired"] = false;
                answer["repairRefused"] = refusal;
            }
            else
            {
                var again = WiringCheck.Compare(plan, repaired.Xml!);
                await File.WriteAllTextAsync(repairedAixmlPath, repaired.Xml, ct);
                answer["repaired"] = true;
                answer["repairedAixmlPath"] = repairedAixmlPath;
                answer["wiresChanged"] = repaired.WiresChanged;
                answer["matchedAfterRepair"] = again.Matched;
                if (!again.Matched) answer["differencesAfterRepair"] = WiringCheck.ToJson(again.Differences.Take(20));
            }
        }

        answer["note"] = outcome.Matched
            ? "Every wired input is driven as the plan says. This checks wiring only: values, types, " +
              "the pane and behaviour are not compared - run the VI for those."
            : "Each difference is in the plan's terms (its uids). A driver difference names the output the " +
              "plan wires and the one the candidate wires.";
        return Json.Document(answer);
    }

    private static bool SamePath(string a, string? b) =>
        b is not null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
}
