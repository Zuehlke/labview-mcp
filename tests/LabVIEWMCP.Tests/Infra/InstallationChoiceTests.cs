using System.Text.RegularExpressions;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// ONE choice of LabVIEW installation for the whole server: <c>LabViewContext.Resolve</c> - the
/// settings file's pin, the running LabVIEW, the one last seen running, the newest installed.
///
/// Issue #178 (2026-12-04): the DQMH tools, the Caraya assert lookup, the placeholder's user.lib
/// and several others each walked <c>LabViewLocator.Discover()</c> themselves and took the first
/// installation that had their file. On a station with LabVIEW 2015 (classic DQMH) beside a
/// running LabVIEW 2026 (DQMH 7.2) the classic scripter was chosen. This test keeps the locator to
/// the places that LIST installations or start one by its own rule.
/// </summary>
public class InstallationChoiceTests
{
    /// <summary>Files allowed to enumerate installations, each with why.</summary>
    private static readonly Dictionary<string, string> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        [@"Infra\LabViewLocator.cs"] = "the locator itself",
        [@"Infra\LabViewContext.cs"] = "the one choice; its last step is the newest installed",
        [@"Tools\LifecycleTools.cs"] = "lvai_list_labview_installations lists them all",
        [@"Cli\EnsureLabView.cs"] = "--ensure-labview lists them all, then starts LabViewContext.ToStart()",
        [@"Tools\LinkCheckTools.cs"] = "lvai_check_links checks against a release the CALLER names",
        [@"Infra\AixmlExportStore.cs"] = "every installation's vi.lib is cacheable, whichever is in use",
        [@"Tools\DqmhLayout.cs"] = "names other installations with DQMH in a refusal, never uses them",
    };

    private static readonly Regex Enumerates = new(@"LabViewLocator\s*\.\s*(Discover|Select)\s*\(");

    [Fact]
    public void Only_listed_files_enumerate_LabVIEW_installations()
    {
        var source = RepoTree.Path("src", "LabVIEWMCP");
        var offenders = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\bin\") && !f.Contains(@"\obj\"))
            .Select(f => (File: Path.GetRelativePath(source, f), Text: File.ReadAllText(f)))
            .Where(f => !Allowed.ContainsKey(f.File) && Enumerates.IsMatch(f.Text))
            .Select(f => f.File)
            .ToList();

        Assert.True(offenders.Count == 0,
            "These files choose a LabVIEW installation themselves - use LabViewContext.Resolve() " +
            "(issue #178), or add them to Allowed with the reason: " + string.Join(", ", offenders));
    }

    [Fact]
    public void Every_allowed_file_still_exists()
    {
        var source = RepoTree.Path("src", "LabVIEWMCP");
        Assert.All(Allowed.Keys, f => Assert.True(File.Exists(Path.Combine(source, f)), f));
    }
}
