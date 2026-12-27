// =============================================================================
// LabViewRestart.cs - whether a LabVIEW restart is needed and safe, and the quit
// itself: WM_CLOSE to LabVIEW's frame, then waiting for the process to end.
// =============================================================================
using System.Text.Json.Nodes;

namespace LabVIEWMcp.Infra;

/// <summary>
/// WHY: CLAUDE.md asks for a LabVIEW restart between two builds of one application, and nothing
/// could do it. Measured 2026-12-11 (docs/cold-build-atm-pc-oo-2.md §3.1): the first build's
/// project, still open in the IDE and not active, made the second build's library add answer
/// 56003; Application.Quit over ActiveX was ignored, by that LabVIEW and by a clean one; WM_CLOSE to
/// the `LVFrame` window ended a clean LabVIEW in 8.2 s, no crash dump, LVAutoSave empty.
///
/// SAFE BY REFUSAL. A quit with unsaved changes makes LabVIEW ask, and a modal dialog nobody
/// answers stops every later call - so unsaved work (a `*` window, a modified VI in memory) and a
/// dialog already open are refused before anything is posted, and nothing is ever killed. The
/// restart runs only when asked: `ifNeeded` quits only when LabVIEW holds something of an earlier
/// build (an open project, a VI window, a VI of the user's in memory), `always` regardless.
/// </summary>
internal static class LabViewRestart
{
    internal const string IfNeeded = "ifNeeded";
    internal const string Always = "always";

    /// <summary>The frame window LabVIEW closes itself on: class LVFrame, owned by nobody.</summary>
    internal const string FrameClass = "LVFrame";

    /// <summary>What was read before deciding. <paramref name="MemoryRead"/> false when the VIs in memory could not be listed.</summary>
    internal sealed record MemoryReading(bool MemoryRead, IReadOnlyList<string> UserVis, IReadOnlyList<string> ModifiedVis);

    /// <summary>The decision: restart or not, a refusal code with its message, and why.</summary>
    internal sealed record Decision(bool Restart, string? Refusal, string? Message, IReadOnlyList<string> Reasons);

    internal static bool IsMode(string? mode) => mode is IfNeeded or Always;

    /// <summary>Decides from the outside reading and the VIs in memory; changes nothing.</summary>
    internal static Decision Decide(string mode, LabViewSnapshot snapshot, MemoryReading memory)
    {
        if (snapshot.LabView.Count == 0)
            return new Decision(false, null, null, ["no LabVIEW is running - it is started fresh"]);
        if (snapshot.LabView.Count > 1)
            return new Decision(false, "severalLabViews",
                $"{snapshot.LabView.Count} LabVIEW processes are running; which one to quit is not decidable here. " +
                "Close the ones not needed by hand.", []);
        if (snapshot.Dialogs.Count > 0)
            return new Decision(false, "dialogOpen",
                "LabVIEW shows a possible dialog (" + string.Join(", ", snapshot.Dialogs.Select(d => $"'{d.Window.Title}'")) +
                "). A quit behind it would wait on it; a person answers it first (lvai_labview_state shows it).", []);

        var unsaved = snapshot.Unsaved.Where(w => !w.IsLabViewMcpScratch).Select(w => w.Window.Title)
            .Concat(memory.ModifiedVis).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (unsaved.Count > 0)
            return new Decision(false, "unsavedChanges",
                "LabVIEW holds unsaved changes: " + string.Join(", ", unsaved.Take(10)) +
                (unsaved.Count > 10 ? $" and {unsaved.Count - 10} more" : "") +
                ". A quit would ask whether to save them, so nothing was closed. Save or discard them in " +
                "LabVIEW, then call again.", unsaved);

        var reasons = new List<string>();
        foreach (var w in snapshot.Of(WindowKinds.Project)) reasons.Add("project open: " + w.Window.Title);
        foreach (var w in snapshot.Of(WindowKinds.Vi)) reasons.Add("VI window open: " + w.Window.Title);
        // a project open loads dozens (measured: 38 after run 2's project) - name ten, count the rest
        foreach (var vi in memory.UserVis.Take(10)) reasons.Add("VI in memory: " + vi);
        if (memory.UserVis.Count > 10) reasons.Add($"and {memory.UserVis.Count - 10} more VIs in memory");
        if (mode == Always) return new Decision(true, null, null, reasons.Count > 0 ? reasons : ["restart: always"]);
        if (reasons.Count > 0) return new Decision(true, null, null, reasons);
        return new Decision(false, null, null,
            [memory.MemoryRead
                ? "nothing of an earlier build: no project or VI window open, no VI of the user's in memory"
                : "no project or VI window open; the VIs in memory could not be listed, so only the windows were read"]);
    }

    /// <summary>The VIs of interest in a lvai_vis_in_memory answer: `other` lines, and modified ones that are no helper.</summary>
    internal static MemoryReading FromVisInMemory(JsonNode? answer)
    {
        if (answer is not JsonObject root || root["instances"] is not JsonArray instances)
            return new MemoryReading(false, [], []);
        var user = new List<string>();
        var modified = new List<string>();
        var anyRead = false;
        foreach (var instance in instances.OfType<JsonObject>())
        {
            if ((string?)instance["state"] != "read") continue;
            anyRead = true;
            foreach (var line in instance["other"]?.AsArray() ?? [])
                user.Add(line is JsonObject o ? (string?)o["path"] ?? (string?)o["name"] ?? "?" : line?.GetValue<string>() ?? "?");
            foreach (var line in instance["modified"]?.AsArray().OfType<JsonObject>() ?? [])
                if ((string?)line["origin"] is not ("helper" or "service"))
                    modified.Add((string?)line["path"] ?? (string?)line["name"] ?? "?");
        }
        return new MemoryReading(anyRead, user, modified);
    }

    /// <summary>
    /// Posts WM_CLOSE to the frame and waits up to <paramref name="timeout"/> for the process to end.
    /// Never kills: a LabVIEW still running then is reported with what it shows.
    /// </summary>
    internal static async Task<JsonObject> QuitAsync(ILabViewMachine machine, MachineProcess process,
                                                     TimeSpan timeout, CancellationToken ct)
    {
        var started = machine.Now;
        // the frame titled LabVIEW before any other LVFrame: LabVIEW 2020 has an `LV Debug Deployment` one
        var frame = machine.TopWindows(process.Id)
            .Where(w => w.ClassName == FrameClass && w.Owner == 0)
            .OrderBy(w => w.Title == "LabVIEW" ? 0 : 1).FirstOrDefault();
        if (frame is null || !machine.RequestClose(frame.Handle))
            return new JsonObject
            {
                ["quit"] = false,
                ["pid"] = process.Id,
                ["reason"] = frame is null ? "noFrameWindow" : "closeNotPosted",
                ["note"] = "LabVIEW's frame window (LVFrame) " + (frame is null ? "was not found" : "did not take WM_CLOSE") +
                           ", so nothing was closed. Close LabVIEW by hand.",
            };

        while (machine.Now - started < timeout)
        {
            await machine.Delay(TimeSpan.FromMilliseconds(500), ct);
            if (machine.Processes(LabViewState.LabViewProcess).All(p => p.Id != process.Id))
                return new JsonObject
                {
                    ["quit"] = true,
                    ["pid"] = process.Id,
                    ["seconds"] = Math.Round((machine.Now - started).TotalSeconds, 1),
                    ["via"] = "WM_CLOSE to LabVIEW's frame window",
                };
        }

        var after = LabViewState.Take(machine);
        return new JsonObject
        {
            ["quit"] = false,
            ["pid"] = process.Id,
            ["reason"] = "stillRunning",
            ["waitedSeconds"] = Math.Round((machine.Now - started).TotalSeconds, 1),
            ["possibleDialogs"] = new JsonArray([.. after.Dialogs.Select(d => (JsonNode)d.Window.Title)]),
            ["note"] = "LabVIEW took the close but is still running - most likely it asks something " +
                       "(lvai_labview_state shows the dialog with a picture). Nothing was killed; a person answers it.",
        };
    }
}
