namespace LabVIEWMcp.Infra;

/// <summary>
/// Which files an EXPORT may write over. `lvai_convert_vi_to_aixml` (and `lvai_dump_schema`, removed
/// with NI's gRPC service on 2026-12-21) are declared read-only and the plugin's hook and `.claude/settings.json` let them run without a
/// prompt - yet both take an output path, and until 2026-12-16 the first DELETED whatever file that
/// path named and the second overwrote it. Text inside a VI or a project is read by the model that
/// fills in the path, so a path is not proof that the user chose it.
/// </summary>
internal static class ExportTarget
{
    /// <summary>
    /// Null when an AIXML export may be written to <paramref name="path"/>: a local `.xml` path that
    /// is free or holds an earlier AIXML document. Otherwise the refusal, and nothing was touched.
    /// </summary>
    internal static string? AixmlRefusal(string path)
    {
        if (Full(path, "aiXmlFilePath", out var full) is { } bad) return bad;
        if (!string.Equals(Path.GetExtension(full), ".xml", StringComparison.OrdinalIgnoreCase))
            return Json.Error("exportTargetNotXml",
                $"An AIXML export is written to an .xml file, and '{path}' is none. Nothing was written.",
                new { aiXmlFilePath = path });
        try
        {
            if (!File.Exists(full) || HoldsAixml(full)) return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Json.Error("exportTargetLocked",
                $"The file already at '{path}' could not be read ({e.Message}), so it is not known to " +
                "be an earlier export and was left alone. Pass another aiXmlFilePath.",
                new { aiXmlFilePath = path });
        }
        return Json.Error("exportTargetNotAnExport",
            $"'{path}' exists and is not an AIXML document (its root is no <VI>), so it was left alone: " +
            "an export replaces only an earlier export. Pass another aiXmlFilePath, or delete the file " +
            "yourself if it is not needed.",
            new { aiXmlFilePath = path });
    }

    /// <summary>Null when <paramref name="path"/> is a local path where no file is yet.</summary>
    internal static string? NewFileRefusal(string path, string argument)
    {
        if (Full(path, argument, out var full) is { } bad) return bad;
        return File.Exists(full) || Directory.Exists(full)
            ? Json.Error("outputExists",
                $"'{path}' already exists and was left alone. Pass the path of a new file.",
                new { outputPath = path })
            : null;
    }

    /// <summary>
    /// A path on another machine (`\\server\share`) or in the device namespace is refused before it
    /// is touched: opening it sends the user's Windows credentials to that host, and writing sends
    /// the export itself.
    /// </summary>
    private static string? Full(string path, string argument, out string full)
    {
        full = "";
        try { full = Path.GetFullPath(path); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Json.Error("badExportTarget", $"{argument} '{path}' is no file path ({e.Message}).", new { path });
        }
        return full.StartsWith(@"\\", StringComparison.Ordinal)
            ? Json.Error("exportTargetNotLocal",
                $"{argument} '{path}' is a network or device path; an export is written to a local " +
                "drive only. Export to a local file and copy it there.", new { path })
            : null;
    }

    /// <summary>
    /// Whether the file opens as an AIXML document. Judged from its first characters, not by parsing:
    /// a truncated or hand-edited export is still one. An EMPTY file is free - an export that died
    /// leaves one.
    /// </summary>
    private static bool HoldsAixml(string full)
    {
        using var reader = new StreamReader(NetworkPaths.Guard(full), detectEncodingFromByteOrderMarks: true);
        var buffer = new char[4096];
        var head = new string(buffer, 0, reader.ReadBlock(buffer, 0, buffer.Length)).TrimStart();
        if (head.Length == 0) return true;
        while (head.StartsWith("<?", StringComparison.Ordinal) || head.StartsWith("<!--", StringComparison.Ordinal))
        {
            var close = head[1] == '?' ? "?>" : "-->";
            var end = head.IndexOf(close, StringComparison.Ordinal);
            if (end < 0) return false;
            head = head[(end + close.Length)..].TrimStart();
        }
        return head.StartsWith("<VI", StringComparison.Ordinal) &&
               head.Length > 3 && (char.IsWhiteSpace(head[3]) || head[3] is '>' or '/');
    }
}
