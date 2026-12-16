using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>run-tests.ps1 -AsOnGitHub hides LabVIEW through one variable; a process lookup that
/// goes round it would find the developer's LabVIEW again.</summary>
public sealed class LabViewPresenceTests
{
    [Fact]
    public void Every_lookup_of_a_running_LabVIEW_goes_through_the_switch()
    {
        var direct = Directory.EnumerateFiles(RepoTree.Path("src", "LabVIEWMCP"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\") && Path.GetFileName(f) != "LabViewPresence.cs")
            .Where(f => File.ReadAllText(f).Contains("GetProcessesByName(\"LabVIEW\")"))
            .Select(Path.GetFileName);
        Assert.Empty(direct);
    }

    /// <summary>Found by running the server hidden (2026-12-16): the LabVIEW last seen running was
    /// still chosen, as "remembered", and its vi.lib with it.</summary>
    [Fact]
    public void The_LabVIEW_last_seen_running_is_hidden_too()
    {
        var context = File.ReadAllText(RepoTree.Path("src", "LabVIEWMCP", "Infra", "LabViewContext.cs"));
        Assert.Contains("!LabViewPresence.Hidden && Remembered()", context);
    }

    [Fact]
    public void Server_and_resolver_read_the_same_variable()
    {
        Assert.Contains($"os.environ.get(\"{LabViewPresence.HideVariable}\") == \"1\"",
            File.ReadAllText(RepoTree.Path("scripts", "aixml-pylabview", "resolve.py")));
        Assert.Contains(LabViewPresence.HideVariable, File.ReadAllText(RepoTree.Path(".githooks", "run-tests.ps1")));
    }

    [Fact]
    public void A_test_looks_for_LabVIEWs_files_through_InstalledLabView()
    {
        var direct = new System.Text.RegularExpressions.Regex(
            @"(Exists|EnumerateDirectories|EnumerateFiles|Combine)\(@""C:\\Program Files|GetFolderPath\((f|Environment\.SpecialFolder\.ProgramFiles\w*)\)");
        var offenders = Directory.EnumerateFiles(RepoTree.Path("tests", "LabVIEWMCP.Tests"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\") && Path.GetFileName(f) != "InstalledLabView.cs")
            .Where(f => direct.IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileName);
        Assert.Empty(offenders);
    }
}
