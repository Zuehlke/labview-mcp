using System.ComponentModel;
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Generating a VI whose Event Structure is actually REGISTERED, in one call: the pylabview
/// composer writes the registrations, the dynamic event wire and a user event's payload itself.
/// <see cref="RunScriptAsync"/> stays from the route that restored the registrations after NI's
/// converter (docs/labview-vit-templates.md has its measurements), shared with the scripts other
/// tools run.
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
