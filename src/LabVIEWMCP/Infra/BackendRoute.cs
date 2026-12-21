using LabVIEWMcp.Tools;

namespace LabVIEWMcp.Infra;

/// <summary>
/// What a tool that drives a whole ROUTE through helper VIs needs: a helper is COMPOSED and run
/// over ActiveX, an export is read by our own reader, and a step that cannot be taken is refused by
/// name (<see cref="RouteException"/>). Until 2026-12-21 every member chose between this and NI's
/// gRPC service; the service was removed then (docs/grpc-removal-plan.md).
/// </summary>
internal static class BackendRoute
{
    /// <summary>Always true since NI's service was removed; kept for the callers that asked.</summary>
    public static bool OnPyLabview => true;

    /// <summary>The backend name, for an answer that names it.</summary>
    public static string Current => AixmlBackend.PyLabview;

    /// <summary>
    /// A tool's body with `backend` and `backendSource` added to the answer, and a
    /// <see cref="RouteException"/> answered by its own kind.
    /// </summary>
    public static async Task<string> WithBackendAsync(string tool, Func<Task<string>> body) =>
        AixmlTools.WithBackend(await Routed(body), AixmlBackend.Current);

    /// <summary>
    /// <paramref name="body"/>, with a <see cref="RouteException"/> answered by its own kind.
    /// Needed INSIDE Rpc.GuardAsync too, whose catch-all would otherwise name the exception class.
    /// </summary>
    public static async Task<string> Routed(Func<Task<string>> body)
    {
        try { return await body(); }
        catch (RouteException e)
        {
            return Json.Error(e.Kind, e.Message, new { route = "pylabview (composer + ActiveX)" });
        }
    }

    /// <summary>A step of the pylabview route that cannot be taken, with its errorKind.</summary>
    internal sealed class RouteException(string kind, string message) : Exception(message)
    {
        public string Kind { get; } = kind;
    }

    /// <summary>
    /// The errorKind of a run answer that is a REFUSAL rather than a run - on the ActiveX route a
    /// broken helper, a control the panel lacks or a LabVIEW that is not running all answer
    /// without any `values`, and a caller that only reads `error out` out of `values` would read
    /// that as a clean run. Null for an answer that carries values.
    /// </summary>
    public static string? RunRefusal(string answer)
    {
        try
        {
            return System.Text.Json.Nodes.JsonNode.Parse(answer) is System.Text.Json.Nodes.JsonObject o
                   && o["values"] is null && o["errorKind"]?.GetValue<string>() is { } kind
                ? kind : null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>
    /// The helper VI to run, COMPOSED from <paramref name="aixml"/> and named after
    /// <paramref name="viName"/>; refused by name (<see cref="RouteException"/>) if it cannot be.
    /// </summary>
    public static async Task<string> HelperAsync(string aixml, string viName, int timeoutSeconds,
                                                 CancellationToken ct) =>
        await ComposedHelperAsync(aixml, timeoutSeconds, ct, Path.GetFileName(viName));

    /// <summary>The reader and composer as located, or a refusal naming what is missing.</summary>
    public static AixmlComposer.Setup Setup() =>
        AixmlComposer.Locate(out var missing) ?? throw new RouteException("backendNotAvailable", missing);

    /// <summary>
    /// The helper VI to run for <paramref name="aixmlPath"/> on the pylabview route - composed into
    /// %TEMP%\LabVIEWMCP\helpers-pylabview - or a refusal naming why it cannot be.
    /// </summary>
    public static async Task<string> ComposedHelperAsync(
        string aixmlPath, int timeoutSeconds, CancellationToken ct, string? viName = null)
    {
        var (vi, problem) = await ComposedHelpers.EnsurePathAsync(aixmlPath, viName, timeoutSeconds, ct);
        return vi ?? throw new RouteException("helperNotComposable", problem!);
    }

    /// <summary>
    /// A VI's AIXML read by our reader through the export cache, or null with the reader's code
    /// and message. The scratch file is removed either way.
    /// </summary>
    public static async Task<(string? Aixml, int ErrorCode, string Message)> ExportAsync(
        string vi, string tag, int timeoutSeconds, CancellationToken ct)
    {
        var export = Path.Combine(Path.GetTempPath(), "LabVIEWMCP", $"{tag}.{Guid.NewGuid():N}.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(export)!);
        try
        {
            var read = (await CachedReader.ReadAsync(Setup(), vi, export, timeoutSeconds, ct)).Result;
            return read.Written && File.Exists(export)
                ? (File.ReadAllText(export), 0, "No Error")
                : (null, read.ErrorCode, read.Message);
        }
        finally
        {
            if (File.Exists(export)) File.Delete(export);
        }
    }

    /// <summary>
    /// <paramref name="aixml"/> composed into <paramref name="vi"/>, Call targets resolved in
    /// <paramref name="searchFolders"/>, the composed helpers and the scripts folder. Null on
    /// success, else why not.
    /// </summary>
    public static async Task<string?> ConvertAsync(
        string aixml, string vi, int timeoutSeconds, CancellationToken ct,
        IReadOnlyList<string>? searchFolders = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(vi))!);
        string[] where = [.. searchFolders ?? [], ComposedHelpers.Folder,
                          .. StatusTools.ScriptsDirectory() is { } scripts ? new[] { scripts } : []];
        var composed = await AixmlComposer.ComposeAsync(Setup(), aixml, vi, where, timeoutSeconds, ct);
        return composed.Written && File.Exists(vi) ? null
            : $"the pylabview composer {(composed.Refused ? "refuses" : "failed on")} " +
              $"{Path.GetFileName(aixml)}: {composed.Message}";
    }
}
