using System.Security.Cryptography;
using LabVIEWMcp.Tools;

namespace LabVIEWMcp.Infra;

/// <summary>
/// The server's helper VIs (scripts\*.xml) as the pylabview backend runs them: COMPOSED, not built
/// by NI's converter, and run over ActiveX rather than RunVIAsTopLevel.
///
/// Measured 2026-10-10 (experiments/aixml-without-grpc/FINDINGS.md §7a): over the 81 documents the
/// composer builds 9 with the parts as committed and 31 with parts harvested from the NI-built
/// helpers, and six read-only ones gave the same outputs as NI's. A helper the composer refuses is
/// refused here BY NAME, so a tool on this backend stops at the step that needs it instead of
/// running something else.
///
/// THEIR OWN FOLDER, NOT NI's. NI's helpers live in %TEMP%\LabVIEWMCP\helpers and run in the AI
/// add-on's application instance; these run over ActiveX in LabVIEW's main instance, so the same
/// VI names do not meet in memory. A helper is rebuilt when its AIXML is newer, or when the parts
/// it was composed from are not the parts in use now - the sidecar `.parts` remembers which.
/// </summary>
internal static class ComposedHelpers
{
    /// <summary>Where every installation's subfolder lives.</summary>
    // a test's stand-in composer writes no real helper, so it never writes where real ones live
    public static string Root => Path.Combine(Path.GetTempPath(), "LabVIEWMCP",
        AixmlComposer.StandIn.Value is null ? "helpers-pylabview" : "helpers-stand-in");

    /// <summary>
    /// The helpers of the LabVIEW in use: one subfolder per installation
    /// (<see cref="LabViewContext.CacheKey"/>), since 2026-12-07. Until then every LabVIEW shared
    /// one folder, and a helper's stamp named the parts and - below 2026 only - the release, never
    /// the installation: a DQMH wrapper composed against one LabVIEW's Delacor VIs was kept for
    /// another one of the same release (32 and 64 bit, or another DQMH), and a switch between two
    /// releases rebuilt every helper each time.
    ///
    /// AND ONE PER VERSION OF THE HELPERS, since 2026-12-22: A HELPER LabVIEW MAY HAVE LOADED IS NEVER WRITTEN OVER.
    /// Another build of the server, or an update under a running LabVIEW, composed them again in place, and
    /// LabVIEW stood with "has changed on disk since last saved or loaded", modal, until someone clicked.
    /// docs/labview-state.md 8.
    /// </summary>
    public static string Folder => Path.Combine(Root, LabViewContext.Current().CacheKey + "-" + Version());

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Versions = new();

    private static string Version() =>
        StatusTools.ScriptsDirectory() is { } scripts ? Versions.GetOrAdd(scripts, VersionOf) : "none";

    /// <summary>The helpers' AIXML and the parts beside it, by content: two copies of one build share a folder.</summary>
    internal static string VersionOf(string scripts)
    {
        var text = new System.Text.StringBuilder(PartsStamp(Path.Combine(scripts, "aixml-pylabview", "parts")));
        foreach (var file in Directory.EnumerateFiles(scripts, "*.xml").OrderBy(f => Path.GetFileName(f).ToLowerInvariant(), StringComparer.Ordinal))
            text.Append('\n').Append(Path.GetFileName(file).ToLowerInvariant()).Append('\n').Append(File.ReadAllText(file).Replace("\r", ""));
        return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text.ToString())))[..8];
    }

    /// <summary>The composed helper for <paramref name="aixmlFileName"/>, or null with the reason.</summary>
    /// <param name="dependsOn">Files outside our own tree the helper calls - a DQMH wrapper's
    /// Delacor VIs. Their size and write time join the stamp, so an update of the toolkit in the
    /// same LabVIEW rebuilds the helper against the new connector panes.</param>
    public static async Task<(string? Vi, string? Problem)> EnsureAsync(
        string aixmlFileName, int timeoutSeconds, CancellationToken ct,
        IReadOnlyList<string>? dependsOn = null)
    {
        if (StatusTools.ScriptsDirectory() is not { } scripts
            || !File.Exists(Path.Combine(scripts, aixmlFileName)))
            return (null, $"{aixmlFileName} was not found in the scripts folder beside the server.");
        return await EnsurePathAsync(Path.Combine(scripts, aixmlFileName), null, timeoutSeconds, ct, dependsOn);
    }

    /// <summary>
    /// The same for an AIXML file ANYWHERE - a tool's `helperAixmlPath` override, or a document a
    /// tool wrote itself. The VI goes to <paramref name="viName"/> (default: the document's name)
    /// in <see cref="Folder"/>, and is rebuilt on the same rules.
    /// </summary>
    public static async Task<(string? Vi, string? Problem)> EnsurePathAsync(
        string aixmlPath, string? viName, int timeoutSeconds, CancellationToken ct,
        IReadOnlyList<string>? dependsOn = null)
    {
        var aixml = Path.GetFullPath(aixmlPath);
        if (!File.Exists(aixml)) return (null, $"No helper AIXML at '{aixml}'.");
        if (AixmlComposer.Locate(out var missing) is not { } setup)
            return (null, missing);
        var scripts = StatusTools.ScriptsDirectory() ?? Path.GetDirectoryName(aixml)!;

        // in an ActiveX lane (lvai_layout_diagrams' workers) the helper is the lane's own copy: one
        // helper VI in memory, its controls written by two workers at once, read the other's answers
        var lane = LabViewCom.Lane.Value;
        var vi = Path.Combine(Folder, viName ?? (lane is null
            ? Path.ChangeExtension(Path.GetFileName(aixml), ".vi")
            : $"{Path.GetFileNameWithoutExtension(aixml)} {lane}.vi"));
        var stamp = vi + ".parts";
        // a helper composed for one LabVIEW release is not one for another (Error 1125 in 2025)
        var partsInUse = ExpectedStamp(PartsStamp(setup.PartsDirectory) + "|" +
                                       AixmlComposer.TargetRelease(AixmlBackend.LabViewInUse(),
                                                                   AixmlComposer.PartsRelease(setup.PartsDirectory))
                                       + DependencyStamp(dependsOn),
                                       aixml);
        if (!IsStale(aixml, vi, stamp, partsInUse)) return (vi, null);

        Directory.CreateDirectory(Folder);
        // another process of the command line may compose the same helper right now
        using var turn = await AcrossProcesses.HelperTurnAsync(TimeSpan.FromSeconds(timeoutSeconds), ct);
        if (AcrossProcesses.Enabled && !IsStale(aixml, vi, stamp, partsInUse)) return (vi, null);
        var composed = await AixmlComposer.ComposeAsync(setup, aixml, vi, [Folder, scripts],
                                                        timeoutSeconds, ct);
        if (!composed.Written)
            return (null, $"the pylabview composer {(composed.Refused ? "refuses" : "failed on")} " +
                          $"{Path.GetFileName(aixml)}: {composed.Message}");
        await File.WriteAllTextAsync(stamp, partsInUse, ct);
        return (vi, null);
    }

    /// <summary>
    /// The stamp a current helper carries: the parts and release it was composed for, and a hash of
    /// its AIXML's CONTENT. By timestamp alone an older AIXML restored with its own older timestamp
    /// - a copy that keeps it - left the helper composed from the newer one in place. Composing
    /// carries none of the risk that keeps the gRPC route's rule narrow (HelperCache): no
    /// ValidateAIXML runs, so a content change rebuilds whatever its timestamp says.
    /// </summary>
    internal static string ExpectedStamp(string partsAndRelease, string aixmlPath) =>
        partsAndRelease + "|" + Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(File.ReadAllText(aixmlPath).Replace("\r", ""))))[..16];

    /// <summary>Rebuild when the VI is missing or too small, or the stamp it was composed under is not
    /// <paramref name="expected"/>. Not because the AIXML is newer: the stamp holds its content, and a second
    /// copy of the server is a newer file with the same one.</summary>
    internal static bool IsStale(string aixmlPath, string viPath, string stampPath, string expected) =>
        !File.Exists(viPath) || File.Info(viPath).Length < HelperCache.SmallestVi
        || !File.Exists(stampPath) || File.ReadAllText(stampPath) != expected;

    /// <summary>
    /// Size and write time of every file in <paramref name="dependsOn"/>, in order; empty for none.
    /// A missing file stamps as such, so its arrival rebuilds too.
    /// </summary>
    internal static string DependencyStamp(IReadOnlyList<string>? dependsOn)
    {
        if (dependsOn is not { Count: > 0 }) return "";
        var sb = new System.Text.StringBuilder("|deps");
        foreach (var file in dependsOn)
        {
            sb.Append('|').Append(Path.GetFullPath(file).ToLowerInvariant()).Append('@');
            try
            {
                var info = File.Info(file);
                sb.Append(info.Exists ? $"{info.Length}:{info.LastWriteTimeUtc.Ticks}" : "missing");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { sb.Append('?'); }
        }
        return "|deps@" + Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sb.ToString())))[..16];
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> PartsHashes = new();

    /// <summary>
    /// Which parts, by CONTENT: the names in the folder and the property table. It was the folder's path and the
    /// table's time, and every copy of the server on a station - the plugin, a development build - held
    /// the other's helpers for stale and composed them again under a LabVIEW that had them loaded:
    /// "has changed on disk since last saved or loaded", modal, every call waiting (2026-12-22).
    /// </summary>
    internal static string PartsStamp(string partsDirectory)
    {
        var table = Path.Combine(partsDirectory, "vi-server-props.json");
        var written = File.Exists(table) ? File.GetLastWriteTimeUtc(table).Ticks : 0;
        return PartsHashes.GetOrAdd(Path.GetFullPath(partsDirectory) + "|" + written, _ =>
        {
            var names = Directory.Exists(partsDirectory)
                ? Directory.EnumerateFiles(partsDirectory, "*", SearchOption.AllDirectories)
                    .Select(f => Path.GetRelativePath(partsDirectory, f).Replace('\\', '/').ToLowerInvariant()).Order(StringComparer.Ordinal)
                : Enumerable.Empty<string>();
            // a checkout and a release differ in line ends, and in nothing else
            var text = string.Join("\n", names) + "\n" + (written == 0 ? "" : File.ReadAllText(table).Replace("\r", ""));
            return "parts@" + Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..16];
        });
    }
}
