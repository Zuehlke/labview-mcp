using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LabVIEWMcp.Infra;

/// <summary>
/// A VI's controls and indicators as the pylabview reader listed them, kept per FILE CONTENT.
///
/// The ActiveX run route asks the reader for a VI's panel before every run, because ActiveX can set
/// and get a control by name but cannot list them. For a helper that never changes that was the
/// whole cost of a call: measured 2026-10-16 on lvai_layout_diagram, the reader took 0.73 s for the
/// dump helper and 1.30 s for the apply helper on every VI, against 0.09 and 0.10 s inside LabVIEW -
/// about 2 s of a small VI's 2.3.
///
/// THE KEY IS WHAT THE READER READS: the file's bytes and the reader's own stamp
/// (<see cref="AixmlExportStore.ReaderStamp"/>, which covers the bundled pylabview too). The first
/// version keyed on size and write time, which a copy that keeps an older timestamp can defeat;
/// hashing the bytes costs well under a millisecond for a helper and a few for a large VI. What is
/// cached is only what the reader reads from those bytes, so a hit is as current as reading again.
///
/// A BOUND TYPEDEF is read from its .ctl, not from the VI: an enum item added to the .ctl reaches the
/// reader's answer while the VI's bytes stay the same. Each item that names a `Ctl` keeps that file's
/// hash, and a hit whose .ctl changed since is a miss (measured 2026-12-15: a run refused an enum item
/// the typedef had gained, from an entry made before, as `inputNotConvertible`).
///
/// Kept in memory for the process and on disk under the cache root, so a server restart keeps it.
/// On disk an entry is named after the VI's PATH and its content, and writing one removes the
/// entries the same path had before: a VI saved a hundred times leaves one file, not a hundred.
/// </summary>
internal static class PanelCache
{
    private static readonly ConcurrentDictionary<string, Cached> Memory = new();

    public static string Folder => Path.Combine(CacheDirectory.Root, "panels");

    /// <summary>For a test that reads an entry back from disk, as a new process would.</summary>
    internal static void ForgetMemory() => Memory.Clear();

    private sealed record Entry(string Name, string Type, bool Indicator, string? InputType = null,
                                string? Ctl = null, string? CtlHash = null, string? EmbeddedType = null);

    private sealed record Cached(List<AixmlComposer.PanelItem> Items, Dictionary<string, string> CtlHashes);

    /// <summary>A .ctl's content hash, or "missing" - a typedef that went away changes the read too.</summary>
    internal static string CtlHash(string ctl)
    {
        try { return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(ctl)))[..32]; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return "missing";
        }
    }

    private static bool CtlsUnchanged(Dictionary<string, string> hashes) =>
        hashes.All(h => CtlHash(h.Key) == h.Value);

    private static Dictionary<string, string> HashCtls(IEnumerable<AixmlComposer.PanelItem> items) =>
        items.Select(i => i.Ctl).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
             .ToDictionary(c => c, CtlHash, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The entry's name: the path's hash, a dash, the content's hash. Null when there is nothing
    /// to key - no reader stamp, or no file to read.
    /// </summary>
    internal static (string PathPart, string Name)? Key(string viPath, string? readerStamp)
    {
        if (readerStamp is null) return null;
        var full = Path.GetFullPath(viPath);
        byte[] content;
        try { content = File.ReadAllBytes(full); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        var pathPart = Hex(Encoding.UTF8.GetBytes(full.ToUpperInvariant()))[..16];
        var statePart = Hex([.. SHA256.HashData(content), .. Encoding.UTF8.GetBytes("|" + readerStamp)])[..32];
        return (pathPart, pathPart + "-" + statePart);
    }

    private static string Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    public static List<AixmlComposer.PanelItem>? TryGet(string viPath, string? readerStamp, string? folder = null)
    {
        if (Key(viPath, readerStamp) is not { } key) return null;
        if (Memory.TryGetValue(key.Name, out var hit))
            return CtlsUnchanged(hit.CtlHashes) ? hit.Items : null;
        try
        {
            var file = Path.Combine(folder ?? Folder, key.Name + ".json");
            if (!File.Exists(file)) return null;
            var entries = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(file));
            if (entries is null) return null;
            var items = entries.Select(e => new AixmlComposer.PanelItem(e.Name, e.Type, e.Indicator, e.InputType, e.Ctl, e.EmbeddedType)).ToList();
            var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in entries.Where(e => e.Ctl is not null)) hashes[e.Ctl!] = e.CtlHash ?? "";
            if (!CtlsUnchanged(hashes)) return null;
            Memory[key.Name] = new Cached(items, hashes);
            return items;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;   // a damaged entry is a miss; the reader answers instead
        }
    }

    public static void Put(string viPath, string? readerStamp, List<AixmlComposer.PanelItem> items, string? folder = null)
    {
        if (Key(viPath, readerStamp) is not { } key) return;
        var hashes = HashCtls(items);
        Memory[key.Name] = new Cached(items, hashes);
        try
        {
            var dir = folder ?? Folder;
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, key.Name + ".json");
            var tmp = Path.Combine(dir, key.Name + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp");
            File.WriteAllText(tmp, JsonSerializer.Serialize(items.Select(i => new Entry(i.Name, i.Type, i.Indicator, i.InputType,
                i.Ctl, i.Ctl is null ? null : hashes[i.Ctl], i.EmbeddedType))));
            File.Move(tmp, target, overwrite: true);
            // what this path held before is no longer its content
            foreach (var old in Directory.GetFiles(dir, key.PathPart + "-*.json"))
                if (!string.Equals(old, target, StringComparison.OrdinalIgnoreCase))
                    File.Delete(old);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // the memory entry stands; a disk that refuses only costs the next process a read
        }
    }
}
