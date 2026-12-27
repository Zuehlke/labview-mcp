using LabVIEWMcp.Infra;

namespace LabVIEWMcp.Tests.Support;

/// <summary>NI's shipping examples, as a subject a test only READS.</summary>
internal static class ShippingExamples
{
    /// <summary>One of them, of either bitness; null where none is installed or LabVIEW is hidden.</summary>
    internal static string? Find(string relative) =>
        LabViewPresence.Hidden ? null
            : new[] { InstalledLabView.Ni, @"C:\Program Files\National Instruments" }.Where(Directory.Exists)
                .SelectMany(d => Directory.EnumerateDirectories(d, "LabVIEW 20*"))
                .Select(d => Path.Combine(d, "examples", relative)).LastOrDefault(File.Exists);
}
