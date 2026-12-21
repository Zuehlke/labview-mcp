using System.ComponentModel;
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Generating a VI whose Event Structure is actually REGISTERED, in one call: the pylabview
/// composer writes the registrations, the dynamic event wire and a user event's payload itself.
/// <see cref="DataFieldNote"/> and <see cref="RunScriptAsync"/> stay from the route that
/// restored the registrations after NI's converter (docs/labview-vit-templates.md has its
/// measurements); the second is shared with the scripts other tools run.
/// </summary>
[McpServerToolType]
internal sealed class EventStructureTools
{
    [McpServerTool(Name = "lvai_generate_vi_with_events", Destructive = true, OpenWorld = true,
                   Title = "Generate a VI and register its front-panel events")]
    [Description("""
        Generate: create a VI from AIXML and REGISTER its Event Structure's events, which
        lvai_generate_vi cannot do. Use it for any Event Structure with a frame other than Timeout.
        Run lvai_check_aixml first. The document carries the mapping: a selector spells control and
        trigger (` "Setpoint"\3A Value Change `). It is ONE step: registrations, the dynamic event
        wire and a user event's payload (name the field in the Event Data Node,
        `fields="Source,Samples,Time"`) are all composed, so no lvai_wire_dynamic_events or
        lvai_set_event_data_fields follows. The panel is left as authored. Never read a user
        event's payload through a Local Variable.
        A long diagram comment is clipped silently - only lvai_render_diagrams shows it.
        `ok: false` is no rollback: the .vi holds whatever got written; `steps` has each sub-answer.
        """)]
    public async Task<string> GenerateViWithEventsAsync(
        [Description("Absolute path to the source AIXML .xml file")] string aiXmlFilePath,
        [Description("Absolute path of the .vi to create - WILL BE OVERWRITTEN")] string viPath,
        [Description("Read execState back afterwards, which is the only check that sees a frame left unregistered")]
        bool verify = true,
        [Description("""
            Where to put the extracted bundle; omit for a temp directory deleted on success.
            """)]
        string? bundleDirectory = null,
        [Description("Local budget in seconds, per step")] int timeoutSeconds = 180,
        CancellationToken ct = default)
    {
        // the panel is LEFT ALONE: an event-driven VI is nearly always the application's main VI,
        // whose panel is the user interface (NewFeatureCheck, 2026-10-16 - lvai_generate_vi's
        // default would have rearranged it)
        var generated = await new BulkTools().GenerateViAsync(
            aiXmlFilePath, viPath, timeoutSeconds: timeoutSeconds,
            cleanUpPanel: false, ct: ct);
        if (JsonNode.Parse(generated) is not JsonObject answer) return generated;
        answer["route"] = "composed in one step by lvai_generate_vi on pylabview: the composer " +
                          "registers the events itself";
        return AixmlTools.WithBackend(Json.Document(answer), AixmlBackend.Current);
    }

    // ---------------------------------------------------------------- plumbing

    /// <summary>
    /// What the conversion threw away from the Event Data Nodes, named per frame.
    ///
    /// THIS USED TO BE ONE BLANKET SENTENCE ENDING "so a frame needing `NewVal` must read the
    /// control's terminal instead", and that advice HAS NO REFERENT FOR A USER EVENT - the payload
    /// has no front-panel terminal to read. Measured 2026-09-11: following it produced a generated
    /// producer/consumer whose user-event frame took its data out of front-panel Local Variables,
    /// which is not the same value - a local reads whatever the panel holds at that instant, not
    /// what the event carried - and the user corrected it by hand. So the note is split by kind
    /// now, and it names the frames instead of leaving the reader to find them.
    ///
    /// AND IT IS ON EVERY OUTCOME, NOT ONLY THE SUCCESS ONE. It was on the success note alone for
    /// about an hour on 2026-09-11, which served it on the path a user-event document never takes:
    /// such a document ends at the verify step by design, pointing at
    /// <c>lvai_wire_dynamic_events</c>. Measured on the user's own producer/consumer - the
    /// per-frame fields were right there in the answer and the sentence explaining them was not.
    /// Same shape as an embedded document nothing serves.
    ///
    /// <param name="afterWiringWillStillBeBad">Set on the user-event outcome, whose note ends by
    /// sending the reader to <c>lvai_wire_dynamic_events</c>. When a wired field was dropped that
    /// call will NOT make the VI executable, and saying so here is the difference between one
    /// more call and a hunt through a diagram. Measured end to end 2026-09-11: wire + finish left
    /// `execState 0`, because the Bundle By Name those wires fed requires every element input.</param>
    /// Empty when the document asked only for the common three, which is the usual case.
    /// </summary>
    internal static string DataFieldNote(EventFrames.Reading reading, bool afterWiringWillStillBeBad)
    {
        if (reading.DataFieldLosses.Count == 0)
            return "";

        var lines = reading.DataFieldLosses.Select(loss =>
        {
            var frame = reading.Frames.FirstOrDefault(f => f.Index == loss.FrameIndex);
            var what = frame?.UserEvent is { } ue ? $"user event <{ue}>"
                     : frame?.Control is { } control ? $"'{control}'"
                     : $"frame {loss.FrameIndex}";
            var wired = loss.Wired.Length == 0
                ? ""
                : $", and the wire(s) from {string.Join(", ", loss.Wired)} went with them";
            return $"frame {loss.FrameIndex} ({what}): {string.Join(", ", loss.Dropped)}{wired}";
        });

        var anyUserEvent = reading.DataFieldLosses.Any(loss =>
            reading.Frames.FirstOrDefault(f => f.Index == loss.FrameIndex)?.UserEvent is not null);

        var anyWireLost = reading.DataFieldLosses.Any(loss => loss.Wired.Length > 0);

        return "THE EVENT DATA NODE'S FIELD SELECTION WAS DISCARDED, and this is the only place " +
               "that says so - " + string.Join("; ", lines) + ". " +
               (afterWiringWillStillBeBad && anyWireLost
                   ? "SO THE NEXT CALL WILL NOT MAKE THIS VI EXECUTABLE: the wire is only half of " +
                     "what is missing. Measured end to end - wire plus finish left execState 0, " +
                     "because the node those wires fed requires every input it shows. Expect " +
                     "eBad again and fix the fields, rather than reading it as the wiring having " +
                     "failed. "
                   : "") +
               "AIXML expresses the selection (LabVIEW's own export writes exactly that " +
               "attribute); ConvertAIXMLToVI drops it, because at conversion time the frame " +
               "carries no registration yet and only Source, Type and Time exist. A wire " +
               "authored from a dropped terminal is dropped WITH it, silently, so the consumer's " +
               "input is now unwired. " +
               (anyUserEvent
                   ? "For the user-event frame(s) there is no substitute to reach for: the " +
                     "payload arrives only through this node, so growing it and drawing those " +
                     "wires stays an IDE gesture. Do NOT read a front-panel Local Variable " +
                     "instead - it holds whatever the panel has at that instant rather than what " +
                     "the event carried, which is a different value that looks right. "
                   : "") +
               "For a front-panel event, read the control's own TERMINAL inside its frame, which " +
               "is what NI's templates do. docs/labview-vit-templates.md has the measurements, " +
               "including why the heap route was tried and withdrawn. ";
    }

    /// <summary>Run one helper script over a bundle. Internal because
    /// <see cref="WireEventTools"/> drives the same scripts for the step that can only
    /// happen after the dynamic-event wire exists; a third copy of this is how they
    /// would drift.</summary>
    internal static async Task<JsonObject> RunScriptAsync(
        PyLabview.Bundle bundle, string scriptsDirectory, string script, string[] args,
        string label, int timeoutSeconds, CancellationToken ct)
    {
        var path = Path.Combine(scriptsDirectory, script);
        if (!File.Exists(path))
            return new JsonObject
            {
                ["step"] = label,
                ["exitCode"] = -1,
                ["stderr"] = $"No helper script at '{path}'. It ships under scripts\\ next to the " +
                             "exe; a source checkout has it under scripts\\ in the repository.",
            };

        var run = await PyLabview.RunAsync(bundle, path, args, Rpc.ClampToolWait(timeoutSeconds), ct);
        return new JsonObject
        {
            ["step"] = label,
            ["script"] = script,
            ["exitCode"] = run.ExitCode,
            ["stdout"] = run.StdOut.TrimEnd(),
            ["stderr"] = run.StdErr.Length == 0 ? null : run.StdErr.TrimEnd(),
            ["elapsedMs"] = run.ElapsedMs,
        };
    }
}
