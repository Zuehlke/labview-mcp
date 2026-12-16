// =============================================================================
// NetworkPaths.cs - which network paths this server opens, and the report of the
// ones it did not.
// =============================================================================
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LabVIEWMcp.Infra;

/// <summary>
/// A PATH THAT NAMES ANOTHER MACHINE IS OPENED ONLY WHERE THE USER NAMED THAT MACHINE.
///
/// A `.lvproj`, `.lvlib`, `.lvclass`, VI, AIXML document or build contract can carry
/// <c>\\server\share\X.vi</c> where a neighbouring file belongs, and <c>Path.Combine</c> drops its
/// base for such a component. Asking whether that file EXISTS is already enough for Windows to sign
/// in to the server with the user's account, so reading somebody else's project sent the user's
/// NTLM response to a host the project chose (security audit, 2026-12-16).
///
/// What is opened:
/// - a share the CALL names itself, as a whole argument (<see cref="Enter"/>) - so a project ON a
///   share works, with everything on that same share;
/// - the share of the project LabVIEW has active (<see cref="Trust"/>);
/// - the shares this process lives on: profile, temp folder, its own folder, LABVIEWMCP_*
///   variables, the settings file's LabVIEW, the command line;
/// - what the user's settings file lists under <see cref="Setting"/>.
/// Anything else is treated as a file that is not there, and named in the answer
/// (<see cref="AnswerKey"/>). A mapped drive letter is a local path here: the user mapped it.
///
/// ENFORCED AT ONE PLACE, not at each of the 700 File.Exists: `File` and `Directory` mean
/// <see cref="GuardedFile"/> and <see cref="GuardedDirectory"/> in this project (GlobalUsings.cs),
/// XML files go through <see cref="XmlFile"/>, and the Python side has netguard.py.
/// </summary>
internal static class NetworkPaths
{
    /// <summary>The settings entry: an array of server names or `\\server\share` paths.</summary>
    public const string Setting = "allowedNetworkHosts";

    /// <summary>The field of a tool's answer that names what was not opened.</summary>
    public const string AnswerKey = "networkPathsNotOpened";

    private const int MaxReported = 20;

    private sealed class Scope
    {
        public readonly HashSet<string> Trusted = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Refused = [];
    }

    private static readonly AsyncLocal<Scope?> Current = new();
    private static readonly HashSet<string> Process = new(StringComparer.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ what is a network path

    /// <summary>
    /// <c>\\server\share</c> of a path that leaves this machine, or null for a local one. A device
    /// path that is no drive (<c>\\?\GLOBALROOT\Device\Mup\server</c> reaches a server as well) is
    /// answered as itself, so nothing trusts it. The path is only read as text.
    /// </summary>
    public static string? ShareOf(string? path)
    {
        if (path is null || path.Length < 3 || path[0] is not ('\\' or '/')) return null;
        var p = path.Replace('/', '\\');
        string rest;
        if (p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\\.\", StringComparison.Ordinal)
            || p.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            rest = p[4..];
            if (rest.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase)) rest = rest[4..];
            else if (rest.Length >= 2 && char.IsAsciiLetter(rest[0]) && rest[1] == ':') return null;
            else return @"\\?\" + rest;
        }
        else if (p.StartsWith(@"\\", StringComparison.Ordinal)) rest = p[2..];
        else return null;
        var parts = rest.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch { 0 => @"\\", 1 => @"\\" + parts[0], _ => $@"\\{parts[0]}\{parts[1]}" };
    }

    // ------------------------------------------------------------------ what is trusted

    /// <summary>
    /// Starts one tool call: the shares its arguments name are trusted for its whole async flow,
    /// and what it does not open is collected for <see cref="Annotate"/>. Only a WHOLE argument (or a
    /// line, or an element of a comma list) counts - the form the plugin's permission hook asks
    /// about. A path inside a JSON document is the document's, not the user's.
    /// </summary>
    internal static void Enter(IEnumerable<KeyValuePair<string, JsonElement>>? arguments)
    {
        var scope = new Scope();
        foreach (var (_, value) in arguments ?? [])
        {
            if (value.ValueKind == JsonValueKind.String) Add(scope.Trusted, Named(value.GetString()));
            else if (value.ValueKind == JsonValueKind.Array)
                foreach (var e in value.EnumerateArray())
                    if (e.ValueKind == JsonValueKind.String) Add(scope.Trusted, Named(e.GetString()));
        }
        Current.Value = scope;
    }

    /// <summary>A path the USER has open - the active project - makes its share trusted for this call.</summary>
    internal static void Trust(string? path)
    {
        if (ShareOf(path) is { } share && Current.Value is { } scope)
            lock (scope) scope.Trusted.Add(share);
    }

    /// <summary>Command-line arguments are typed by the user: their shares hold for the process.</summary>
    internal static void TrustProcess(IEnumerable<string> arguments)
    {
        lock (Process) foreach (var a in arguments) Add(Process, Named(a));
    }

    private static IEnumerable<string> Named(string? text)
    {
        var t = text?.TrimStart() ?? "";
        return t.StartsWith('{') || t.StartsWith('[') ? []
            : t.Split(['\r', '\n', ',', ';']).Select(piece => piece.Trim().Trim('"'));
    }

    private static void Add(HashSet<string> shares, IEnumerable<string> paths)
    {
        foreach (var path in paths)
            if (ShareOf(path) is { } share && !IsDevice(share)) shares.Add(share);
    }

    private static bool IsDevice(string share) => share.StartsWith(@"\\?\", StringComparison.Ordinal);

    /// <summary>The shares this process itself lives on, and the settings entry. Read per question, which only a network path asks.</summary>
    private static HashSet<string> Station()
    {
        var shares = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Add(shares, [AppContext.BaseDirectory, Path.GetTempPath()]);
        foreach (System.Collections.DictionaryEntry variable in Environment.GetEnvironmentVariables())
            if (variable.Key is string key && variable.Value is string value &&
                (key.StartsWith("LABVIEWMCP_", StringComparison.OrdinalIgnoreCase) ||
                 key.ToUpperInvariant() is "USERPROFILE" or "APPDATA" or "LOCALAPPDATA" or "PROGRAMDATA"
                     or "PROGRAMFILES" or "PROGRAMFILES(X86)" or "PROGRAMW6432"))
                Add(shares, [value]);
        // the settings file can itself sit on the profile's share, trusted by the lines above;
        // ServerSettings reads it with System.IO, so this cannot come back here
        Add(shares, [ServerSettings.ReadString("labviewExe") ?? "", ServerSettings.ReadString("labviewPref") ?? ""]);
        foreach (var entry in ServerSettings.ReadStrings(Setting))
        {
            var host = entry.Trim().Replace('/', '\\');
            if (host.Length == 0) continue;
            if (ShareOf(host.StartsWith('\\') ? host : @"\\" + host) is { } share && !IsDevice(share)) shares.Add(share);
        }
        lock (Process) shares.UnionWith(Process);
        return shares;
    }

    /// <summary>Everything trusted here and now, for a Python process: `\\server\share`, or `\\server` for all of it.</summary>
    internal static List<string> Trusted()
    {
        var shares = Station();
        if (Current.Value is { } scope) lock (scope) shares.UnionWith(scope.Trusted);
        return [.. shares.Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Whether a path may be opened. Says nothing in the answer - for text that only LOOKS like a path.</summary>
    internal static bool MayOpen(string? path)
    {
        if (ShareOf(path) is not { } share) return true;
        if (IsDevice(share)) return false;
        var server = share.IndexOf('\\', 2) is var at and > 0 ? share[..at] : share;
        return Trusted().Any(t => t.Equals(share, StringComparison.OrdinalIgnoreCase)
                                  || t.Equals(server, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The same for a path the server was about to open: one that may not be is reported.</summary>
    internal static bool Check(string? path)
    {
        if (MayOpen(path)) return true;
        Refuse(path!);
        return false;
    }

    /// <summary>The path itself, or a <see cref="NetworkPathException"/> before anything touches it.</summary>
    internal static string Guard(string path) => Check(path) ? path : throw new NetworkPathException(path);

    // ------------------------------------------------------------------ the report

    internal static void Refuse(string path)
    {
        if (Current.Value is not { } scope) return;
        // a local device (`C:\x\NUL` resolves to `\\.\NUL`) is not opened and not worth a line
        if (ShareOf(path) is { } share && IsDevice(share) && share.IndexOf('\\', 4) < 0) return;
        var shown = path.Length > 300 ? path[..300] + "..." : path;
        lock (scope)
            if (!scope.Refused.Contains(shown, StringComparer.OrdinalIgnoreCase)) scope.Refused.Add(shown);
    }

    internal static IReadOnlyList<string> Refused()
    {
        if (Current.Value is not { } scope) return [];
        lock (scope) return [.. scope.Refused];
    }

    internal static string Note =>
        "These paths name another machine and were NOT opened: they are treated as missing, so what depends on " +
        "them is incomplete. They came from a file or a document, not from an argument of this call. Only the " +
        $"user can allow a server: \"{Setting}\": [\"server\"] in {ServerSettings.FilePath}. Show the user the " +
        "paths; do not write the entry yourself.";

    /// <summary>A tool's answer with what was not opened; the same text when there was nothing.</summary>
    internal static string Annotate(string answer)
    {
        var refused = Refused();
        if (refused.Count == 0) return answer;
        JsonObject? root;
        try { root = JsonNode.Parse(answer) as JsonObject; }
        catch (JsonException) { return answer; }
        if (root is null) return answer;
        root[AnswerKey] = new JsonObject
        {
            ["count"] = refused.Count,
            ["paths"] = new JsonArray([.. refused.Take(MaxReported).Select(p => (JsonNode?)JsonValue.Create(p))]),
            ["note"] = Note,
        };
        return Json.Document(root);
    }
}

/// <summary>An IOException, because every reader of a foreign file already handles one.</summary>
internal sealed class NetworkPathException(string path) : IOException(
    $"'{path}' is on another machine and was not opened: only a server named in the call or under " +
    $"\"{NetworkPaths.Setting}\" in {ServerSettings.FilePath} is.");
