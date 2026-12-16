using LabVIEWMcp.Infra;

namespace LabVIEWMcp.Tests.Support;

/// <summary>
/// Where a test looks for LabVIEW's own files before it decides to skip. While LabVIEW is hidden
/// (run-tests.ps1 -AsOnGitHub) every folder here is one that does not exist, so the test skips as it
/// does on the runner. Looking under Program Files directly goes round that: six tests did, and
/// failed in the first run as on GitHub (2026-12-16).
/// </summary>
internal static class InstalledLabView
{
    private const string Nowhere = @"C:\LabVIEW is hidden for this run";

    /// <summary>The 32-bit "National Instruments" folder.</summary>
    public static string Ni => LabViewPresence.Hidden ? Nowhere : @"C:\Program Files (x86)\National Instruments";

    /// <summary>NI's add-ons folder.</summary>
    public static string Addons => LabViewPresence.Hidden ? Nowhere : @"C:\Program Files\NI\LVAddons";

    /// <summary>A Program Files folder.</summary>
    public static string ProgramFiles(Environment.SpecialFolder folder) =>
        LabViewPresence.Hidden ? Nowhere : Environment.GetFolderPath(folder);
}
