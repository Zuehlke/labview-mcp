using System.Text.Json;

namespace LabVIEWMcp.Infra;

/// <summary>
/// The server's OPTIONAL settings file, <c>%USERPROFILE%\.labviewmcp\settings.json</c>. It holds
/// <c>labviewExe</c> and <c>labviewPref</c> (<see cref="LabViewContext"/>) and <c>allowedNetworkHosts</c>
/// (<see cref="NetworkPaths"/>), all optional; the server creates it never and rewrites it only to
/// drop retired keys (<see cref="RemoveRetiredKeys"/>).
///
/// It chose the AIXML backend from 2026-10-13 (<c>aixmlBackend</c>, created at start-up with a
/// one-time switch marker <c>setDefaultDone</c>) until the user removed that switch on 2026-11-17:
/// the backend was pylabview unless a call, <c>--aixml-backend</c> or LABVIEWMCP_AIXML_BACKEND named
/// another. <c>gRPC_enabled</c> permitted NI's gRPC service from 2026-12-04 until the service was
/// removed on 2026-12-21. All three keys are removed from an old file at start-up.
///
/// Beside the cache (<see cref="CacheDirectory.DefaultRoot"/>) and for the same reason: a server
/// started by the Claude desktop app inherits that app's filesystem redirection under
/// %LOCALAPPDATA%, while %USERPROFILE% is the same folder for every host.
/// </summary>
internal static class ServerSettings
{
    /// <summary>Environment variable that points at another settings file - tests, mostly.</summary>
    public const string PathVariable = "LABVIEWMCP_SETTINGS";

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".labviewmcp", "settings.json");

    /// <summary>The settings file in force, read on every call like <see cref="CacheDirectory.Root"/>.</summary>
    public static string FilePath
    {
        get
        {
            var over = Environment.GetEnvironmentVariable(PathVariable);
            return string.IsNullOrWhiteSpace(over) ? DefaultPath : over;
        }
    }

    // System.IO in full: NetworkPaths asks this file which servers are allowed, so the guarded File
    // would ask itself.
    private static readonly JsonDocumentOptions Options = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>
    /// A string entry of the settings file, or null when the file, the key or a string value is
    /// missing or the file does not parse - for the optional entries (<c>labviewExe</c>,
    /// <c>labviewPref</c>), whose absence is the ordinary case and never an error.
    /// </summary>
    public static string? ReadString(string key, string? path = null)
    {
        path ??= FilePath;
        try
        {
            if (!System.IO.File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(path), Options);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty(key, out var value) &&
                   value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The strings of an array entry, its name matched without regard to case - or the one string
    /// written without an array. Empty for anything else, like <see cref="ReadString"/>.
    /// </summary>
    public static IReadOnlyList<string> ReadStrings(string key, string? path = null)
    {
        path ??= FilePath;
        try
        {
            if (!System.IO.File.Exists(path)) return [];
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(path), Options);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return [];
            foreach (var entry in doc.RootElement.EnumerateObject())
            {
                if (!string.Equals(entry.Name, key, StringComparison.OrdinalIgnoreCase)) continue;
                if (entry.Value.ValueKind == JsonValueKind.String) return [entry.Value.GetString()!];
                return entry.Value.ValueKind != JsonValueKind.Array ? []
                    : [.. entry.Value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String)
                                                      .Select(v => v.GetString()!)];
            }
            return [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// A switch of the settings file that is OFF unless the file says otherwise: true only for an
    /// entry whose name matches <paramref name="key"/> without regard to case and whose value is
    /// JSON <c>true</c> or the text "true" (any case - <c>True</c> is how an INI file spells it).
    /// A missing file, a missing entry, any other value and a file that does not parse are false.
    /// </summary>
    public static bool ReadFlag(string key, string? path = null)
    {
        path ??= FilePath;
        try
        {
            if (!System.IO.File.Exists(path)) return false;
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(path), Options);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            foreach (var entry in doc.RootElement.EnumerateObject())
            {
                if (!string.Equals(entry.Name, key, StringComparison.OrdinalIgnoreCase)) continue;
                return entry.Value.ValueKind == JsonValueKind.True ||
                       (entry.Value.ValueKind == JsonValueKind.String &&
                        string.Equals(entry.Value.GetString()?.Trim(), "true", StringComparison.OrdinalIgnoreCase));
            }
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    /// <summary>The two keys of the removed backend switch (2026-10-13 to 2026-11-17).</summary>
    internal static readonly string[] RetiredKeys = ["aixmlBackend", "setDefaultDone", "gRPC_enabled"];

    /// <summary>What <see cref="RemoveRetiredKeys"/> did, for the start-up log and the tests.</summary>
    internal enum Cleanup { NoFile, NothingToDo, Rewritten, Deleted, Unreadable, Failed }

    /// <summary>
    /// The start-up clean-up of the removed backend switch (the user's decision of 2026-11-17): a
    /// settings file that still carries <c>aixmlBackend</c> or <c>setDefaultDone</c> loses both.
    /// What else it holds (<c>labviewExe</c>, <c>labviewPref</c>, any other entry) is written back
    /// as plain JSON - the old comments described the removed switch; a file left with no entry is
    /// DELETED. Either way the old file is kept as <c>settings.json.bak</c> first. A file that does
    /// not parse is left alone, and a profile that cannot be written does not stop the server.
    /// Runs on every start and does nothing once the keys are gone.
    /// </summary>
    public static Cleanup RemoveRetiredKeys(string? path = null)
    {
        path ??= FilePath;
        try
        {
            if (!System.IO.File.Exists(path)) return Cleanup.NoFile;
            var text = System.IO.File.ReadAllText(path);
            if (System.Text.Json.Nodes.JsonNode.Parse(text, documentOptions: Options)
                    is not System.Text.Json.Nodes.JsonObject root)
                return Cleanup.Unreadable;
            if (!RetiredKeys.Any(root.ContainsKey)) return Cleanup.NothingToDo;

            foreach (var key in RetiredKeys) root.Remove(key);
            System.IO.File.Copy(path, path + ".bak", overwrite: true);
            if (root.Count == 0)
            {
                System.IO.File.Delete(path);
                return Cleanup.Deleted;
            }
            var json = Json.Document(root);
            System.IO.File.WriteAllText(path, json.Replace("\r\n", "\n").Replace("\n", Environment.NewLine) +
                                    Environment.NewLine, new System.Text.UTF8Encoding(false));
            return Cleanup.Rewritten;
        }
        catch (JsonException)
        {
            return Cleanup.Unreadable;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Cleanup.Failed;
        }
    }
}
