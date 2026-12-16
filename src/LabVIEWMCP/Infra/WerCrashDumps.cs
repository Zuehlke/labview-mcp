using System.Text;
using System.Text.Json.Nodes;

namespace LabVIEWMcp.Infra;

/// <summary>
/// LabVIEW's crashes as WINDOWS recorded them: the newest Windows Error Reporting dump
/// <c>%LOCALAPPDATA%\CrashDumps\LabVIEW.exe.&lt;pid&gt;.dmp</c>, read without a debugger - its
/// exception code, the faulting module with the offset, and the exception parameters.
///
/// WHY: NI's own log does not hold these crashes. In the ATM build of 2026-12-11
/// (docs/cold-build-atm-pc-oo-1.md) LabVIEW died inside a graft's project open; the log's last
/// entry was a harmless "Wiring insanity" DWarn four minutes older, which an agent and the
/// orchestrator both took for the crash. The dump named the real cause at once:
/// <c>0xC0000409</c> in <c>Windows.FileExplorer.Common.dll+0x12B45</c>, the shell fail-fast of
/// docs/labview-crash-signatures.md (2026-12-07). It was the third time that dump was read by
/// hand, with a throwaway script - so it is read here, on every <c>labviewHealth</c>.
///
/// Only the minidump's stream directory, exception stream (6), module list (4) and misc info (15)
/// are read - a few KB of a file of about 60 MB.
/// </summary>
internal static class WerCrashDumps
{
    internal sealed record Crash(
        string Path, DateTime WrittenUtc, uint ExceptionCode, string? Module, ulong Offset,
        ulong Address, IReadOnlyList<ulong> Parameters, int? ProcessId);

    internal static string DefaultDirectory() =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                               "CrashDumps");

    /// <summary>The newest LabVIEW.exe dump in <paramref name="directory"/>, or null.</summary>
    internal static string? Newest(string directory)
    {
        try
        {
            return Directory.Exists(directory)
                ? Directory.EnumerateFiles(directory, "LabVIEW.exe.*.dmp")
                    .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Reads a minidump's exception record; null when it has none or is no minidump.</summary>
    internal static Crash? Read(string path)
    {
        using var f = new FileStream(NetworkPaths.Guard(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new BinaryReader(f);
        if (f.Length < 32 || r.ReadUInt32() != 0x504D444D) return null;   // "MDMP"
        r.ReadUInt32();
        var count = r.ReadUInt32();
        var dirRva = r.ReadUInt32();
        var streams = new Dictionary<uint, uint>();
        for (var i = 0u; i < count && i < 4096; i++)
        {
            f.Position = dirRva + 12L * i;
            var type = r.ReadUInt32();
            r.ReadUInt32();
            var rva = r.ReadUInt32();
            streams.TryAdd(type, rva);
        }
        if (!streams.TryGetValue(6, out var exRva)) return null;

        f.Position = exRva + 8;                     // ThreadId, alignment
        var code = r.ReadUInt32();
        r.ReadUInt32();                             // flags
        r.ReadUInt64();                             // nested record
        var address = r.ReadUInt64();
        var nParams = Math.Min(r.ReadUInt32(), 15u);
        r.ReadUInt32();
        var parameters = new List<ulong>();
        for (var i = 0; i < nParams; i++) parameters.Add(r.ReadUInt64());

        string? module = null;
        ulong offset = address;
        if (streams.TryGetValue(4, out var modRva))
        {
            f.Position = modRva;
            var n = r.ReadUInt32();
            for (var i = 0u; i < n && i < 4096; i++)
            {
                f.Position = modRva + 4 + 108L * i;
                var baseAddress = r.ReadUInt64();
                var size = r.ReadUInt32();
                r.ReadUInt32();
                r.ReadUInt32();
                var nameRva = r.ReadUInt32();
                if (address < baseAddress || address >= baseAddress + size) continue;
                f.Position = nameRva;
                var bytes = r.ReadBytes((int)Math.Min(r.ReadUInt32(), 1024u));
                module = System.IO.Path.GetFileName(Encoding.Unicode.GetString(bytes));
                offset = address - baseAddress;
                break;
            }
        }

        int? pid = null;
        if (streams.TryGetValue(15, out var miscRva))
        {
            f.Position = miscRva + 4;
            var flags = r.ReadUInt32();
            var id = r.ReadUInt32();
            if ((flags & 1) != 0) pid = (int)id;    // MINIDUMP_MISC1_PROCESS_ID
        }
        return new Crash(path, File.GetLastWriteTimeUtc(path), code, module, offset, address, parameters, pid);
    }

    /// <summary>
    /// The newest dump as a `lastCrash` answer, or null when there is none. Never throws: a dump
    /// that cannot be read is answered with its path and the reason.
    /// </summary>
    internal static JsonObject? LastCrash(string? directory = null, DateTime? nowUtc = null)
    {
        var path = Newest(directory ?? DefaultDirectory());
        if (path is null) return null;
        Crash? crash;
        try { crash = Read(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or EndOfStreamException)
        {
            return new JsonObject { ["dumpPath"] = path, ["note"] = "The dump could not be read: " + e.Message };
        }
        if (crash is null)
            return new JsonObject { ["dumpPath"] = path, ["note"] = "The file holds no exception record." };

        var age = (nowUtc ?? DateTime.UtcNow) - crash.WrittenUtc;
        var known = KnownSignature(crash);
        var answer = new JsonObject
        {
            ["dumpPath"] = crash.Path,
            ["writtenUtc"] = crash.WrittenUtc.ToString("O"),
            ["minutesAgo"] = Math.Round(age.TotalMinutes, 1),
            ["processId"] = crash.ProcessId,
            ["exceptionCode"] = $"0x{crash.ExceptionCode:X8}",
            ["faultingModule"] = crash.Module,
            ["faultOffset"] = $"0x{crash.Offset:X}",
            ["parameters"] = new JsonArray([.. crash.Parameters.Select(p => (JsonNode)$"0x{p:X}")]),
            ["knownSignature"] = known?.Name,
        };
        answer["note"] = known?.Note ??
            "The newest crash Windows recorded for LabVIEW.exe, read from its dump. NI's own log " +
            "usually holds nothing of such a crash; compare its time with the failure before blaming " +
            "the log's last DWarn. Unknown signature: record it in docs/labview-crash-signatures.md.";
        return answer;
    }

    private static (string Name, string Note)? KnownSignature(Crash crash)
    {
        if (crash.ExceptionCode == 0xC0000409
            && string.Equals(crash.Module, "Windows.FileExplorer.Common.dll", StringComparison.OrdinalIgnoreCase))
            return ("shellFailFastOnProjectOpen",
                "Windows' shell failed fast (__fastfail, E_HANDLE) inside LabVIEW while LabVIEW started NI " +
                "MAX's nimxsoffline.exe through it - which it does on EVERY project open. Not caused by the " +
                "files or the call's arguments: restart LabVIEW (lvai_ensure_labview) and repeat the step. " +
                "Fewer project opens mean fewer chances. docs/labview-crash-signatures.md, 2026-12-07.");
        return null;
    }
}
