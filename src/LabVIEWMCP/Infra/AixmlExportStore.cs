using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LabVIEWMcp.Infra;

/// <summary>
/// Keeps AIXML exports of INSTALLATION VIs on disk, so reading the same example or palette VI a
/// second time costs a file copy instead of a LabVIEW round trip.
///
/// MEASURED over the whole examples tree of LabVIEW 2026 - 1677 VIs exported and validated, one
/// RPC pair each (`--corpus`, results in roundtrip.tsv):
///
/// | | export + validate | export size |
/// |---|---|---|
/// | median | 331 ms | 4.1 kB |
/// | p90 | 3.3 s | 14.6 kB |
/// | p99 | 24 s | 161 kB |
/// | max | 93 s | 5.8 MB |
/// | total | 52 min | 28.8 MB |
///
/// THE COST IS NOT THE SERIALISATION, IT IS LOADING THE VI. Correlation between export size and
/// export duration over those 1677 rows is r = 0.002 - none. The 5.8 MB export finished in 1.9 s;
/// the slowest VI took 93 s and produced 20 kB. What the slow ones have in common is dependencies
/// LabVIEW has to pull in first: DQMH libraries, malleable VIs, 3D graph controls. That is why the
/// cache is on DISK rather than in the process: it removes the VI load, which no amount of memory
/// in this process can, and it removes it across server restarts, which is when it hurts.
///
/// WHY NOT PRE-WARM THE WHOLE CORPUS. 52 minutes of LabVIEW time, and the sweep that measured it
/// had to recycle LabVIEW along the way - about 130 handles leaked per VI, 116 000 handles and
/// 1.3 GB after 900 of them, and one VI killed the process outright. An agent reads a handful of
/// examples per session. So NI's entries are written as they are asked for, never in advance. The
/// READER's are another matter - it needs no LabVIEW - and <see cref="ReaderPrewarm"/> reads the
/// examples into the cache in the background on the pylabview backend.
///
/// ONLY INSTALLATION VIs ARE CACHED, and that boundary is the whole safety argument. An export
/// depends not just on the VI but on its subVIs, and the key below cannot see them: a subVI edited
/// in place would leave a stale entry behind a VI whose own timestamp never moved. Under a LabVIEW
/// installation or LVAddons that does not happen - those trees change when something is installed
/// or upgraded, which rewrites the files and moves the timestamps, and an upgrade lands in a new
/// versioned directory anyway. User code is the opposite: it changes constantly, one subVI at a
/// time. It is therefore never cached, and the tool says so in its answer rather than leaving the
/// caller to wonder.
///
/// A HIT NEEDS NO RUNNING LabVIEW. The lookup is two file reads, so an example's diagram stays
/// readable on a machine where LabVIEW is closed or still starting.
///
/// BOTH BACKENDS' EXPORTS LIVE HERE, KEPT APART BY THE KEY - the user's decision of 2026-10-14
/// ("alles im Cache") and of 2026-10-15 (one folder, the backend in the key). An entry of NI's
/// converter keeps the key it always had, so the entries written before are still served; an
/// entry of our reader (vi2aixml.py) is keyed under <c>pylabview@&lt;reader hash&gt;</c> and
/// <c>lv@&lt;LabVIEW in use&gt;</c> (<see cref="LabViewContext.CacheKey"/>, since 2026-12-07) as well,
/// so a change to the reader's code turns every older reader entry into a miss rather than serving
/// what the fixed reader would no longer write. Why apart and not shared: the reader matches NI's
/// export in every fact for 392 of 747 VIs (attributes 95.5 %), so a grpc call served a reader
/// entry would be handed an answer it did not ask for and told it was NI's. The other direction
/// is allowed and preferred - see <see cref="CachedReader"/>.
/// </summary>
internal static class AixmlExportStore
{
    /// <summary>
    /// Bump when the sidecar changes shape or the key is computed differently. Older entries then
    /// read as a miss and are re-exported, rather than being trusted on a rule that has moved.
    /// </summary>
    private const int FormatVersion = 1;

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };

    /// <param name="Version">Format of this record; see <see cref="FormatVersion"/>.</param>
    /// <param name="Key">The full key, stored so a hash collision is harmless rather than wrong.</param>
    /// <param name="ViPath">The source VI, for anyone reading the cache directory by hand.</param>
    /// <param name="CachedUtc">When the export was taken.</param>
    /// <param name="XmlBytes">Size of the payload, re-checked on load so a truncated file misses.</param>
    /// <param name="Backend">Whose export this is; absent on entries written before 2026-10-15,
    /// which are all NI's.</param>
    private sealed record Sidecar(
        int Version, string Key, string ViPath, string CachedUtc, long XmlBytes,
        string? Backend = null);

    /// <summary>
    /// Where entries live: a subfolder of the shared cache directory, so exports and the example
    /// index stay apart - one is a handful of files, the other grows with every VI ever read. See
    /// <see cref="CacheDirectory"/> for the root and how to move it.
    /// </summary>
    public static string Directory => Path.Combine(CacheDirectory.Root, "aixml");

    /// <summary>The payload for a key. The sidecar sits beside it under <c>.json</c>.</summary>
    public static string PathFor(string key) =>
        Path.Combine(Directory, $"{Fingerprint(key)}.xml");

    private static string SidecarFor(string key) => Path.ChangeExtension(PathFor(key), ".json");

    /// <summary>
    /// What identifies one export: the VI's normalised path, its last-write time and its size.
    /// Null when the VI cannot be read at all - there is then nothing to key on, and every
    /// operation below turns into a miss.
    ///
    /// The path is normalised through <see cref="Path.GetFullPath"/> first. LabVIEW itself rejects
    /// forward slashes (`Error 7`), but .NET accepts them and a shell hands them over without
    /// comment, so the same VI can arrive spelled two ways; without normalising, each spelling
    /// would get its own entry and neither would ever hit the other's.
    /// </summary>
    internal static string? KeyFor(string viPath, string backend = AixmlBackend.Grpc)
    {
        try
        {
            var full = Path.GetFullPath(viPath);
            var info = File.Info(full);
            // A member of an .llb CONTAINER FILE has no stat of its own: the container's stands in,
            // so any change to the .llb invalidates every member's entry. Until 2026-10-15 such a
            // path had no key and every export of a DAQmx VI answered "the entry could not be
            // written".
            if (!info.Exists && LlbPath.Split(full) is { } member)
                info = File.Info(member.Container);
            if (!info.Exists) return null;

            var key = string.Join('|',
                full.ToLowerInvariant(),
                info.LastWriteTimeUtc.Ticks,
                info.Length);
            // NI's entries keep the key they always had; the reader's carry its code's hash too,
            // and the LabVIEW in use: the reader resolves a VI's <vilib> links in THAT installation
            // (--labview-root), so one file read for two LabVIEWs - an add-on folder both load, a
            // VI of another installation - is two exports (since 2026-12-07, after issue #178)
            if (backend == AixmlBackend.Grpc) return key;
            if (backend != AixmlBackend.PyLabview) return null;
            return ReaderStamp() is { } stamp
                ? $"pylabview@{stamp}|lv@{LabViewContext.Current().CacheKey}|{key}"
                : null;
        }
        catch { return null; }
    }

    private static string? _readerStamp;

    /// <summary>
    /// A hash over the reader's code - vi2aixml.py and the modules it reads with - AND the bundled
    /// pylabview package it reads through, as it runs, patches applied, plus the bundle's pylabview
    /// commit. Until 2026-10-16 it covered our four scripts only, so a pylabview update alone kept
    /// every reader entry and panel list valid. Null when the composer is not here, which makes
    /// every reader entry a miss and every save a no-op.
    /// </summary>
    internal static string? ReaderStamp()
    {
        // a test's stand-in reader has its own stamp, and it never reaches the process-wide cache
        if (AixmlComposer.StandIn.Value is { } stand) return stand.ReaderStamp;
        if (_readerStamp is not null) return _readerStamp;
        try
        {
            if (AixmlComposer.Locate(out _) is not { } setup) return null;
            return _readerStamp = StampOf(ReaderFiles(setup.ComposerDirectory, setup.Bundle.Directory),
                                          setup.Bundle.PylabviewCommit);
        }
        catch { return null; }
    }

    /// <summary>The files a read depends on: our four scripts, the name tables the reader names
    /// primitives and their terminals by, then every module of the bundled pylabview package, in
    /// a fixed order. The tables were left out until 2026-12-10: issue #192 corrected UDP Open's
    /// and UDP Read's terminal names in <c>terminal-names-learned.tsv</c>, and a cached export of
    /// NI's UDP examples would have kept the wrong names.</summary>
    internal static IEnumerable<string> ReaderFiles(string composerDirectory, string bundleDirectory)
    {
        foreach (var file in new[] { "vi2aixml.py", "aixml2vi.py", "lvheap.py", "resolve.py" })
            yield return Path.Combine(composerDirectory, file);
        // aixml2vi.load_names: our supplements beside the scripts, NI's two base tables in the
        // bundle's app folder (a checkout reads byte-identical copies in experiments\pylabview)
        foreach (var file in new[] { "primitive-names-extra.tsv", "terminal-names-learned.tsv", "terminal-names-extra.tsv",
                                  "primitive-names-labview.tsv", "terminal-names-labview.tsv" })
            yield return Path.Combine(composerDirectory, file);
        // the bare refnum kinds: a kind added there turns a reader's `?Refnum.<x>` into ref{<x>}
        yield return Path.Combine(composerDirectory, "parts", "refnum-kinds.json");
        foreach (var file in new[] { "primitive-names.tsv", "terminal-names.tsv" })
            yield return Path.Combine(bundleDirectory, "app", file);
        var package = Path.Combine(bundleDirectory, "app", "pylabview");
        if (GuardedDirectory.Exists(package))
            foreach (var module in GuardedDirectory.GetFiles(package, "*.py").OrderBy(p => p, StringComparer.Ordinal))
                yield return module;
    }

    /// <summary>Twelve hex digits over the files' names and contents and the pylabview commit. A
    /// missing file counts as empty, so its appearing later changes the stamp too.</summary>
    internal static string StampOf(IEnumerable<string> files, string? pylabviewCommit)
    {
        using var sha = SHA256.Create();
        void Add(byte[] bytes) => sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
        foreach (var path in files)
        {
            Add(Encoding.UTF8.GetBytes(Path.GetFileName(path) + "\n"));
            Add(File.Exists(path) ? File.ReadAllBytes(path) : []);
        }
        Add(Encoding.UTF8.GetBytes(pylabviewCommit ?? ""));
        sha.TransformFinalBlock([], 0, 0);
        return Convert.ToHexString(sha.Hash!)[..12];
    }

    /// <summary>
    /// May this VI's export be cached? True only under a LabVIEW installation or under LVAddons -
    /// see the class remarks for why that boundary is the safety argument rather than a detail.
    /// </summary>
    /// <param name="roots">
    /// The trees to treat as installation territory. Left null the real machine's installations are
    /// discovered; a test passes its own so it is not measuring whatever LabVIEW happens to be here.
    /// </param>
    public static bool IsCacheable(string viPath, IReadOnlyList<string>? roots = null)
    {
        try
        {
            var full = Path.GetFullPath(viPath);
            return (roots ?? InstallationRoots()).Any(root => IsUnder(full, root));
        }
        catch { return false; }
    }

    /// <summary>
    /// Copy a cached export to <paramref name="destination"/>. False means no usable entry, and
    /// the caller must go and ask LabVIEW.
    ///
    /// The destination file is written because callers depend on it existing: the path is passed
    /// on to ValidateAIXML, to other tools and to the caller's own reader. A hit that only returned
    /// the text would break every one of them.
    /// </summary>
    public static bool TryCopyTo(string viPath, string destination,
                                 IReadOnlyList<string>? roots = null,
                                 string backend = AixmlBackend.Grpc)
    {
        try
        {
            if (!IsCacheable(viPath, roots)) return false;
            if (KeyFor(viPath, backend) is not { } key) return false;
            if (ReadSidecar(key) is not { } sidecar) return false;

            var payload = PathFor(key);
            if (!File.Exists(payload)) return false;

            // A payload that is not the size the sidecar recorded was written by something other
            // than a completed Save - a crash mid-copy, a full disk. Re-export rather than serve it.
            if (File.Info(payload).Length != sidecar.XmlBytes) return false;

            var full = Path.GetFullPath(destination);
            var folder = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(folder)) GuardedDirectory.CreateDirectory(folder);

            File.Copy(payload, full, overwrite: true);
            return true;
        }
        catch
        {
            // An unreadable cache must never take the tool down with it: asking LabVIEW is always
            // available as the answer.
            return false;
        }
    }

    /// <summary>
    /// Store the export at <paramref name="xmlPath"/> as this VI's entry. Returns false when the VI
    /// is not cacheable or the write failed - never throws, because failing to cache is not a
    /// reason to fail the export that already succeeded.
    /// </summary>
    public static bool Save(string viPath, string xmlPath, IReadOnlyList<string>? roots = null,
                            string backend = AixmlBackend.Grpc)
    {
        // A move onto an entry somebody reads at that moment is refused, and the intermediate file stayed: 145 of them
        // after one start whose background reading met another server's (2026-12-31)
        string? payloadTemp = null, recordTemp = null;
        try
        {
            if (!IsCacheable(viPath, roots)) return false;
            if (KeyFor(viPath, backend) is not { } key) return false;
            if (!File.Exists(xmlPath)) return false;

            GuardedDirectory.CreateDirectory(Directory);

            // Payload first, sidecar last: the sidecar is the commit record, so a crash between the
            // two leaves an orphan payload that reads as a miss rather than an entry that lies.
            // Each half is written beside its target and moved into place, so no reader ever sees
            // half a file.
            //
            // The intermediate name carries a GUID because the .tmp is NOT private to one writer
            // otherwise. Three MCP server processes run at once here - one per client connection -
            // and two of them exporting the same VI would have raced on a fixed `<hash>.xml.tmp`:
            // one moves it away, the other's Move throws onto a file that is no longer there.
            // Observed as exactly that kind of debris in a real cache directory - a stray
            // `<hash>.json.tmp` and a sidecar whose payload was missing, both stamped the same
            // second. Per-write names make the collision impossible rather than unlikely.
            var stamp = Guid.NewGuid().ToString("N")[..8];
            var payload = PathFor(key);
            payloadTemp = $"{payload}.{stamp}.tmp";
            File.Copy(xmlPath, payloadTemp, overwrite: true);
            File.Move(payloadTemp, payload, overwrite: true);

            var sidecar = new Sidecar(FormatVersion, key, Path.GetFullPath(viPath),
                DateTime.UtcNow.ToString("O"), File.Info(payload).Length, backend);

            var record = SidecarFor(key);
            recordTemp = $"{record}.{stamp}.tmp";
            File.WriteAllText(recordTemp, JsonSerializer.Serialize(sidecar, Options));
            File.Move(recordTemp, record, overwrite: true);
            return true;
        }
        catch { return false; }
        finally
        {
            // both are gone after their moves
            foreach (var left in new[] { payloadTemp, recordTemp })
                try { if (left is not null) File.Delete(left); }
                catch { /* Reap takes it at the next start */ }
        }
    }

    /// <summary>
    /// The reader's link memory as it was kept until 2026-12-31, `reader-link-skips.json`, and the copies of it that a
    /// refused replace left behind (89 files, 208 MB on one station). The reader appends to `reader-link-skips.jsonl`
    /// now (linkcache.py). One written within the last hour may belong to an older server still running.
    /// </summary>
    public static int ReapOldLinkMemory(string? root = null)
    {
        try
        {
            var target = root ?? CacheDirectory.Root;
            if (!GuardedDirectory.Exists(target)) return 0;
            var removed = 0;
            foreach (var file in GuardedDirectory.EnumerateFiles(target).ToList())
            {
                var name = Path.GetFileName(file);
                if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"^reader-link-skips\.json(\.\d+\.tmp)?$")
                    || DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < TimeSpan.FromHours(1)) continue;
                try { File.Delete(file); removed++; }
                catch { /* the next start tries again */ }
            }
            return removed;
        }
        catch { return 0; }
    }

    /// <summary>When this VI's entry was taken, or null when there is none worth trusting.</summary>
    public static DateTime? CachedUtc(string viPath, string backend = AixmlBackend.Grpc)
    {
        if (KeyFor(viPath, backend) is not { } key) return null;
        if (ReadSidecar(key) is not { } sidecar) return null;

        return DateTime.TryParse(sidecar.CachedUtc, null,
            System.Globalization.DateTimeStyles.RoundtripKind, out var when)
            ? when.ToUniversalTime()
            : null;
    }

    /// <summary>
    /// Remove debris: intermediate <c>.tmp</c> files a killed or racing writer left behind, and
    /// halves of an entry whose other half is missing. Returns how many files went.
    ///
    /// Nothing here is required for correctness - <see cref="TryCopyTo"/> already treats a sidecar
    /// without a payload as a miss, which is why the debris was harmless rather than wrong. It is
    /// required for the directory not to grow rubbish forever, and that is worth a sweep at
    /// start-up: an operator who looks in the cache should see entries, not litter, or the next
    /// person to look will suspect the cache of failing when it is working.
    /// </summary>
    /// <param name="directory">
    /// The directory to sweep; null means <see cref="Directory"/>. A test passes its own, and that
    /// is not a convenience: this is the only operation here that DELETES, and the cache location is
    /// one process-wide setting shared by every test class. Sweeping the shared directory made a
    /// reap in one class delete a half-written entry another class was still assembling - a failure
    /// in roughly one run in ten, never the same test twice.
    /// </param>
    public static int Reap(string? directory = null)
    {
        try
        {
            var target = directory ?? Directory;
            if (!GuardedDirectory.Exists(target)) return 0;

            var removed = 0;
            foreach (var file in GuardedDirectory.EnumerateFiles(target).ToList())
            {
                var remove = file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);

                // A pair is <hash>.xml plus <hash>.json. Either alone is dead weight: an orphan
                // payload will never be found (the sidecar is the commit record) and an orphan
                // sidecar always reads as a miss.
                if (!remove && file.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                    remove = !File.Exists(Path.ChangeExtension(file, ".json"));
                if (!remove && file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    remove = !File.Exists(Path.ChangeExtension(file, ".xml"));

                if (!remove) continue;
                try { File.Delete(file); removed++; }
                catch { /* one stuck file must not abort the sweep */ }
            }
            return removed;
        }
        catch { return 0; }
    }

    /// <summary>
    /// Remove the READER's entries made by other reader code than <paramref name="currentStamp"/>.
    /// Such an entry can never be a hit again - its key carries the old code's hash - so before
    /// this it stayed on disk for good: the cache of 2026-11-07 held 95 reader entries under 11
    /// different hashes, of which at most one could still be served. NI's entries are not touched.
    /// Returns how many entries (pairs) went.
    /// </summary>
    /// <param name="directory">As for <see cref="Reap"/>: a test passes its own.</param>
    public static int ReapStaleReader(string currentStamp, string? directory = null)
    {
        try
        {
            var target = directory ?? Directory;
            if (!GuardedDirectory.Exists(target)) return 0;

            var current = $"pylabview@{currentStamp}|";
            var removed = 0;
            foreach (var record in GuardedDirectory.EnumerateFiles(target, "*.json").ToList())
            {
                Sidecar? sidecar;
                try { sidecar = JsonSerializer.Deserialize<Sidecar>(File.ReadAllText(record), Options); }
                catch { continue; }
                if (sidecar?.Key is not { } key
                    || !key.StartsWith("pylabview@", StringComparison.OrdinalIgnoreCase)
                    || key.StartsWith(current, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    // the payload first: a sidecar left alone reads as a miss, a payload alone is
                    // what Reap clears
                    File.Delete(Path.ChangeExtension(record, ".xml"));
                    File.Delete(record);
                    removed++;
                }
                catch { /* one stuck file must not abort the sweep */ }
            }
            return removed;
        }
        catch { return 0; }
    }

    /// <summary>Entries currently held, and what they occupy. For reporting, never for a decision.</summary>
    public static (int Entries, long Bytes) Contents()
    {
        try
        {
            var files = GuardedDirectory.EnumerateFiles(Directory, "*.xml").ToList();
            return (files.Count, files.Sum(f => File.Info(f).Length));
        }
        catch { return (0, 0); }
    }

    /// <summary>
    /// The sidecar for this key, or null when there is none that can mean what it says. The file
    /// name is only a hash, so the key is stored in full and compared - which makes a collision
    /// harmless rather than merely unlikely.
    /// </summary>
    private static Sidecar? ReadSidecar(string key)
    {
        try
        {
            var record = SidecarFor(key);
            if (!File.Exists(record)) return null;

            var sidecar = JsonSerializer.Deserialize<Sidecar>(File.ReadAllText(record), Options);
            if (sidecar is null || sidecar.Version != FormatVersion) return null;

            return string.Equals(sidecar.Key, key, StringComparison.OrdinalIgnoreCase)
                ? sidecar
                : null;
        }
        catch { return null; }
    }

    private static IReadOnlyList<string>? _roots;

    /// <summary>
    /// Every LabVIEW installation directory on this machine, plus the LVAddons root. Computed once:
    /// it enumerates the filesystem, and installations do not appear while the server runs.
    /// </summary>
    internal static IReadOnlyList<string> InstallationRoots()
    {
        if (_roots is not null) return _roots;

        var roots = new List<string>();
        try
        {
            foreach (var install in LabViewLocator.Discover())
                if (Path.GetDirectoryName(install.ExePath) is { } folder)
                    roots.Add(folder);
        }
        catch { /* no installation readable - nothing is cacheable, which is safe */ }

        if (AddonTree.DefaultRoot() is { } addons) roots.Add(addons);
        return _roots = roots;
    }

    /// <summary>
    /// Is <paramref name="path"/> inside <paramref name="root"/>? The separator check is what keeps
    /// `C:\LabVIEW 2026-backup` from counting as inside `C:\LabVIEW 2026`.
    /// </summary>
    internal static bool IsUnder(string path, string root)
    {
        var full = Path.GetFullPath(path);
        var trimmed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

        return full.Length > trimmed.Length
            && full.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase)
            && (full[trimmed.Length] == Path.DirectorySeparatorChar ||
                full[trimmed.Length] == Path.AltDirectorySeparatorChar);
    }

    private static string Fingerprint(string key) =>
        Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(key.ToLowerInvariant())))[..16];
}
