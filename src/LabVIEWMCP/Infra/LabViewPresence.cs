using System.Diagnostics;

namespace LabVIEWMcp.Infra;

/// <summary>
/// The one switch that makes this machine look like one with NO LabVIEW: no installation found, no
/// running process seen. For the test gate's <c>-AsOnGitHub</c> (.githooks/run-tests.ps1): the
/// release workflow runs the suite on a runner without LabVIEW, and four tests that needed vi.lib
/// passed on every developer's machine and stopped the release v3.8.6 there (2026-12-16). Never set
/// in production. resolve.py reads the same variable.
/// </summary>
internal static class LabViewPresence
{
    public const string HideVariable = "LABVIEWMCP_HIDE_LABVIEW";

    public static bool Hidden => Environment.GetEnvironmentVariable(HideVariable) == "1";

    /// <summary>The running LabVIEW processes; none while hidden.</summary>
    public static Process[] Processes() => Hidden ? [] : Process.GetProcessesByName("LabVIEW");
}
