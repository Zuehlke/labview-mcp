// =============================================================================
// GuardedFile.cs - System.IO's File and Directory behind NetworkPaths, and the
// one way to load an XML file. Only the members this project uses.
// =============================================================================
using System.Text;
using System.Xml;
using System.Xml.Linq;
using IoDirectory = System.IO.Directory;
using IoFile = System.IO.File;
using static LabVIEWMcp.Infra.NetworkPaths;

namespace LabVIEWMcp.Infra;

/// <summary>
/// What `File` means in this project (GlobalUsings.cs). A network path nobody allowed does not
/// exist here; reading or writing it throws <see cref="NetworkPathException"/>, an IOException.
/// </summary>
internal static class GuardedFile
{
    /// <summary>
    /// A project, class or library another call reads or writes this very moment is had a few
    /// milliseconds later (2026-12-24: one of eight lvai_create_class at once failed on the .lvproj
    /// "being used by another process"). Any other file, and one held longer, fails as before.
    /// </summary>
    private static T Shared<T>(string path, Func<T> use)
    {
        const int SharingViolation = unchecked((int)0x80070020);
        for (var tries = 0; ; tries++)
        {
            try { return use(); }
            catch (IOException e) when (e.HResult == SharingViolation && tries < 25 && IsOwner(path)) { Thread.Sleep(20); }
        }
    }

    private static bool IsOwner(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".lvproj" or ".lvclass" or ".lvlib";

    public static bool Exists(string? path) => Check(path) && IoFile.Exists(path);
    public static FileInfo Info(string path) => new(Guard(path));
    public static FileAttributes GetAttributes(string path) => IoFile.GetAttributes(Guard(path));
    public static void SetAttributes(string path, FileAttributes attributes) => IoFile.SetAttributes(Guard(path), attributes);
    public static DateTime GetCreationTimeUtc(string path) => IoFile.GetCreationTimeUtc(Guard(path));
    public static DateTime GetLastWriteTimeUtc(string path) => IoFile.GetLastWriteTimeUtc(Guard(path));
    public static void SetLastWriteTimeUtc(string path, DateTime time) => IoFile.SetLastWriteTimeUtc(Guard(path), time);

    public static FileStream OpenRead(string path) => Shared(path, () => IoFile.OpenRead(Guard(path)));
    public static byte[] ReadAllBytes(string path) => Shared(path, () => IoFile.ReadAllBytes(Guard(path)));
    public static Task<byte[]> ReadAllBytesAsync(string path, CancellationToken ct = default) => IoFile.ReadAllBytesAsync(Guard(path), ct);
    public static string ReadAllText(string path) => Shared(path, () => IoFile.ReadAllText(Guard(path)));
    public static string ReadAllText(string path, Encoding encoding) => IoFile.ReadAllText(Guard(path), encoding);
    public static Task<string> ReadAllTextAsync(string path, CancellationToken ct = default) => IoFile.ReadAllTextAsync(Guard(path), ct);
    public static Task<string> ReadAllTextAsync(string path, Encoding encoding, CancellationToken ct = default) => IoFile.ReadAllTextAsync(Guard(path), encoding, ct);
    public static string[] ReadAllLines(string path) => IoFile.ReadAllLines(Guard(path));
    public static Task<string[]> ReadAllLinesAsync(string path, CancellationToken ct = default) => IoFile.ReadAllLinesAsync(Guard(path), ct);
    public static IEnumerable<string> ReadLines(string path) => IoFile.ReadLines(Guard(path));

    public static void AppendAllText(string path, string? text) => IoFile.AppendAllText(Guard(path), text);
    public static Task AppendAllTextAsync(string path, string? text, CancellationToken ct = default) => IoFile.AppendAllTextAsync(Guard(path), text, ct);
    public static void WriteAllBytes(string path, byte[] bytes)
    {
        // a VI is replaced whole, never rewritten under another call's reader (ViSwap)
        if (ViSwap.Applies(path)) ViSwap.Replace(Guard(path), part => IoFile.WriteAllBytes(part, bytes));
        else Shared(path, () => { IoFile.WriteAllBytes(Guard(path), bytes); return true; });
    }
    public static Task WriteAllBytesAsync(string path, byte[] bytes, CancellationToken ct = default)
    {
        if (!IsOwner(path) && !ViSwap.Applies(path)) return IoFile.WriteAllBytesAsync(Guard(path), bytes, ct);
        WriteAllBytes(path, bytes);
        return Task.CompletedTask;
    }
    public static void WriteAllLines(string path, IEnumerable<string> lines) => IoFile.WriteAllLines(Guard(path), lines);
    public static void WriteAllText(string path, string? text) => IoFile.WriteAllText(Guard(path), text);
    public static void WriteAllText(string path, string? text, Encoding encoding) => IoFile.WriteAllText(Guard(path), text, encoding);
    public static Task WriteAllTextAsync(string path, string? text, CancellationToken ct = default) => IoFile.WriteAllTextAsync(Guard(path), text, ct);
    public static Task WriteAllTextAsync(string path, string? text, Encoding encoding, CancellationToken ct = default) => IoFile.WriteAllTextAsync(Guard(path), text, encoding, ct);

    public static void Copy(string from, string to) => IoFile.Copy(Guard(from), Guard(to));
    public static void Copy(string from, string to, bool overwrite)
    {
        if (overwrite && ViSwap.Applies(to))
        {
            var source = Guard(from);
            ViSwap.Replace(Guard(to), part => IoFile.Copy(source, part, overwrite: true));
        }
        else IoFile.Copy(Guard(from), Guard(to), overwrite);
    }
    public static void Move(string from, string to) => IoFile.Move(Guard(from), Guard(to));
    public static void Move(string from, string to, bool overwrite) => IoFile.Move(Guard(from), Guard(to), overwrite);
    public static void Delete(string path) => IoFile.Delete(Guard(path));
}

/// <summary>What `Directory` means in this project - see <see cref="GuardedFile"/>.</summary>
internal static class GuardedDirectory
{
    public static bool Exists(string? path) => Check(path) && IoDirectory.Exists(path);
    public static DirectoryInfo Info(string path) => new(Guard(path));
    public static DirectoryInfo CreateDirectory(string path) => IoDirectory.CreateDirectory(Guard(path));
    public static DirectoryInfo CreateTempSubdirectory(string? prefix = null) => IoDirectory.CreateTempSubdirectory(prefix);
    public static void Delete(string path) => IoDirectory.Delete(Guard(path));
    public static void Delete(string path, bool recursive) => IoDirectory.Delete(Guard(path), recursive);
    public static DateTime GetLastWriteTimeUtc(string path) => IoDirectory.GetLastWriteTimeUtc(Guard(path));

    public static string[] GetDirectories(string path) => IoDirectory.GetDirectories(Guard(path));
    public static string[] GetFiles(string path) => IoDirectory.GetFiles(Guard(path));
    public static string[] GetFiles(string path, string pattern) => IoDirectory.GetFiles(Guard(path), pattern);
    public static string[] GetFiles(string path, string pattern, SearchOption option) => IoDirectory.GetFiles(Guard(path), pattern, option);
    public static IEnumerable<string> EnumerateDirectories(string path) => IoDirectory.EnumerateDirectories(Guard(path));
    public static IEnumerable<string> EnumerateDirectories(string path, string pattern) => IoDirectory.EnumerateDirectories(Guard(path), pattern);
    public static IEnumerable<string> EnumerateDirectories(string path, string pattern, SearchOption option) => IoDirectory.EnumerateDirectories(Guard(path), pattern, option);
    public static IEnumerable<string> EnumerateFiles(string path) => IoDirectory.EnumerateFiles(Guard(path));
    public static IEnumerable<string> EnumerateFiles(string path, string pattern) => IoDirectory.EnumerateFiles(Guard(path), pattern);
    public static IEnumerable<string> EnumerateFiles(string path, string pattern, SearchOption option) => IoDirectory.EnumerateFiles(Guard(path), pattern, option);
    public static IEnumerable<string> EnumerateFiles(string path, string pattern, EnumerationOptions options) => IoDirectory.EnumerateFiles(Guard(path), pattern, options);
    public static IEnumerable<string> EnumerateFileSystemEntries(string path) => IoDirectory.EnumerateFileSystemEntries(Guard(path));
}

/// <summary>
/// The one way to load an XML FILE. <c>XDocument.Load(string)</c> takes a URI: an AIXML path
/// argument of `http://host/x` was fetched from that host by a read-only tool (2026-12-16). Here the
/// text is a file path and nothing else, and an external entity or DTD is never fetched.
/// </summary>
internal static class XmlFile
{
    public static XDocument Load(string path, LoadOptions options = LoadOptions.None)
    {
        using var stream = GuardedFile.OpenRead(path);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            // as XDocument.Load sets them, but for the resolver
            IgnoreWhitespace = (options & LoadOptions.PreserveWhitespace) == 0,
            DtdProcessing = DtdProcessing.Parse,
            MaxCharactersFromEntities = 10_000_000,
            XmlResolver = null,
        });
        return XDocument.Load(reader, options);
    }

    public static XElement Root(string path) =>
        Load(path).Root ?? throw new XmlException($"'{path}' has no root element.");
}
