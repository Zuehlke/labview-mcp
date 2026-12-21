namespace LabVIEWMcp.Infra;

/// <summary>
/// The AIXML backend: our own pylabview composer and reader (<see cref="AixmlComposer"/>) with
/// LabVIEW over ActiveX. NI's gRPC service was the second backend until the user removed it on
/// 2026-12-21 (docs/grpc-removal-plan.md); what chose between the two - the `backend` argument,
/// `--aixml-backend`, LABVIEWMCP_AIXML_BACKEND, the gRPC_enabled gate - is gone with it. The
/// flag and the variable are still ACCEPTED so an old configuration starts; a value naming grpc is
/// reported once at start and changes nothing (<see cref="RetiredSettingNote"/>).
///
/// The answers keep their `backend` / `backendSource` fields (<see cref="Named"/>), now always
/// "pylabview" / "default", so a client reading them is not broken by the removal.
/// </summary>
internal static class AixmlBackend
{
    /// <summary>
    /// The KEY of NI's converter exports in the export cache - entries written while NI's service
    /// existed are still served to the reader (<see cref="CachedReader"/>). Not a backend any more.
    /// </summary>
    public const string Grpc = "grpc";
    public const string PyLabview = "pylabview";
    public const string Variable = "LABVIEWMCP_AIXML_BACKEND";
    public const string Flag = "--aixml-backend";

    /// <summary>
    /// The LabVIEW release in use: the one <see cref="LabViewContext"/> chooses - the settings
    /// file's pin, the running LabVIEW, the one last seen running, the newest installed - the one
    /// lvai_ensure_labview would start. Null when none can be read (no LabVIEW on the machine);
    /// the older-LabVIEW rule then does not apply. It was the newest RUNNING, else the newest
    /// INSTALLED until 2026-12-07 (issue #178), which ignored a pin.
    /// </summary>
    internal static int? LabViewInUse()
    {
        try
        {
            return LabViewContext.Resolve().Release;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    internal sealed record Choice(string Name, string Source);

    /// <summary>The one backend, as the answers name it.</summary>
    public static readonly Choice Current = new(PyLabview, "default");

    /// <summary>The tool a client called, for the answers that differ between a client call and an inner one.</summary>
    public static readonly AsyncLocal<string?> ClientTool = new();

    /// <summary>Always pylabview; kept so the callers that asked need no change of their own.</summary>
    public static string InEffect => PyLabview;

    public static string HelperFolder() => ComposedHelpers.Folder;

    public static string ExportName() => "the reader's export of the saved file (vi2aixml.py, not NI's converter)";

    public static Choice ServerDefault() => Current;

    /// <summary>
    /// A start-up note for a flag or variable that still names a backend: null when it names
    /// pylabview, "auto" or nothing, which mean what the server does anyway.
    /// </summary>
    public static string? RetiredSettingNote(string? flagValue, string? environmentValue)
    {
        foreach (var (value, where) in new[] { (flagValue, Flag), (environmentValue, Variable) })
        {
            var v = value?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(v) || v is PyLabview or "auto") continue;
            return $"{where} '{value}' is ignored: NI's gRPC service was removed from this server on " +
                   "2026-12-21 and every call runs on pylabview. Remove the setting.";
        }
        return null;
    }

    /// <summary>
    /// The backend named in an answer of EITHER shape. Most tools answer JSON, and there it is two
    /// fields, `backend` and `backendSource`, as everywhere else. A few answer TEXT for a reader -
    /// lvai_vi_terminals, lvai_connector_pane - and there it is one closing line spelling the same
    /// two keys, so a reader and a grep find it alike. A JSON error out of a text tool (a refusal,
    /// an RPC fault) gets the fields, not the line.
    /// </summary>
    public static string Named(string answer, Choice choice)
    {
        if (answer.TrimStart().StartsWith('{'))
        {
            try
            {
                if (System.Text.Json.Nodes.JsonNode.Parse(answer) is System.Text.Json.Nodes.JsonObject o)
                {
                    o["backend"] = choice.Name;
                    o["backendSource"] = choice.Source;
                    return Json.Document(o);
                }
            }
            catch (System.Text.Json.JsonException) { }
        }
        return answer.TrimEnd() + Environment.NewLine + Environment.NewLine +
               $"backend: {choice.Name} - backendSource: {choice.Source}";
    }

}
