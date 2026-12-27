using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The plugin ships its own copy of every agent definition, and that copy is NOT free-standing: it
/// differs from the repository's only in the MCP tool prefix. The same server is `labview` when a
/// user registers it directly and `plugin_labview-mcp_labview` when it arrives as a plugin, and an
/// agent's frontmatter `tools:` list names its tools literally - so the wrong flavour registers
/// happily and can then call nothing.
///
/// WHY THIS EXISTS. Measured 2026-08-30: plugin/agents held THREE of the seven definitions, and
/// all three were stale forks. The four agents added on 2026-08-28 and -29 - the class generator
/// and the three unit-test agents - shipped to nobody at all, and the three that did ship were
/// missing rules their .claude/agents counterparts had gained. Nothing compared the two folders,
/// so nothing said so: the release workflow copies plugin/agents verbatim.
///
/// scripts/Sync-PluginAgents.ps1 is now the only writer of plugin/agents. This is the check that
/// it has been run since the last edit to an agent. The release workflow asserts the staged
/// LAYOUT; this asserts the SOURCE relationship, the same division ScriptDataFileTests uses.
/// </summary>
public class PluginAgentTests
{
    private const string LocalPrefix = "mcp__labview__";
    private const string PluginPrefix = "mcp__plugin_labview-mcp_labview__";

    /// <summary>Both agent folders, located from the repository root marker.</summary>
    private static (string Source, string Plugin) Folders()
    {
        var marker = Res.FindRepoFile(".claude-plugin/marketplace.json");
        Assert.True(marker is not null, "cannot find the repository root");
        var repo = Path.GetDirectoryName(Path.GetDirectoryName(marker!))!;
        return (Path.Combine(repo, ".claude", "agents"), Path.Combine(repo, "plugin", "agents"));
    }

    private static string[] Names(string folder) =>
        [.. Directory.EnumerateFiles(folder, "*.md").Select(Path.GetFileName).OfType<string>().Order()];

    /// <summary>Line endings must not decide this - git may hand a checkout either kind.</summary>
    private static string Comparable(string text) => text.Replace("\r\n", "\n");

    [Fact]
    public void EveryRepositoryAgentIsShippedInThePluginAndNoneIsOrphaned()
    {
        var (source, plugin) = Folders();
        Assert.NotEmpty(Names(source));
        Assert.Equal(Names(source), Names(plugin));
    }

    [Fact]
    public void ThePluginAgentIsTheRepositoryAgentWithTheToolPrefixRewritten()
    {
        var (source, plugin) = Folders();
        foreach (var name in Names(source))
        {
            var want = File.ReadAllText(Path.Combine(source, name)).Replace(LocalPrefix, PluginPrefix);
            var have = File.ReadAllText(Path.Combine(plugin, name));
            Assert.True(Comparable(want) == Comparable(have),
                $"plugin/agents/{name} is not .claude/agents/{name} with the plugin tool prefix. "
                + "Run scripts/Sync-PluginAgents.ps1 and commit the result.");
        }
    }

    /// <summary>
    /// A half-finished substitution is the failure this catches: one tool left with the local
    /// name is one tool the plugin's agent cannot call, and nothing else would notice.
    /// </summary>
    [Fact]
    public void NoPluginAgentStillNamesALocalToolName()
    {
        var (_, plugin) = Folders();
        foreach (var name in Names(plugin))
        {
            var text = File.ReadAllText(Path.Combine(plugin, name));
            Assert.True(!text.Contains(LocalPrefix, StringComparison.Ordinal),
                $"plugin/agents/{name} still names {LocalPrefix}* tools, which do not exist in a "
                + "plugin install");
            Assert.Contains(PluginPrefix, text, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A PLUGIN HAS THE EXE, scripts AND docs - no source tree. Until 2026-12-25 seven agents named examples under
    /// `experiments`, and a builder of ATM run 43 searched that folder by shell for four minutes while four
    /// agents waited. The one agent meant to find shapes elsewhere is told where, and that it ships.
    /// </summary>
    [Fact]
    public void NoAgentNamesAFolderThatDoesNotShip()
    {
        var (source, _) = Folders();
        foreach (var name in Names(source))
        {
            var text = File.ReadAllText(Path.Combine(source, name));
            var bad = System.Text.RegularExpressions.Regex.Matches(text,
                @"(?<![\w\\/.])(experiments|src|tests|tools)[\\/](?!call\b)[\w.-]+");
            Assert.True(bad.Count == 0, $".claude/agents/{name} names {string.Join(", ", bad.Select(m => m.Value))} - " +
                "a plugin install has only the exe with its scripts and docs folders");
        }
    }

    [Fact]
    public void EveryAgentIsToldWhereToLookAndMayLookThere()
    {
        var (source, _) = Folders();
        var skeletons = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(source)!)!, "scripts", "aixml-skeletons");
        foreach (var name in Names(source))
        {
            var text = File.ReadAllText(Path.Combine(source, name));
            Assert.Contains("## Where to look things up - only what ships", text);
            Assert.Contains("NEVER search for an example by shell", text);
            var tools = text.Split('\n').First(l => l.StartsWith("tools:", StringComparison.Ordinal))
                .Split([',', ' ', '\r'], StringSplitOptions.RemoveEmptyEntries);
            foreach (var tool in new[] { "lvai_aixml_reference", "lvai_palette_index", "lvai_vi_terminals", "lvai_example_index", "lvai_generate_vi" })
                Assert.True(tools.Contains(LocalPrefix + tool), $".claude/agents/{name} sends the agent to {tool} without granting it");
            // a skeleton it names is one that ships
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
                         text, @"aixml-skeletons/([\w-]+\.(?:xml|md))"))
                Assert.True(File.Exists(Path.Combine(skeletons, m.Groups[1].Value)), $"{name} names {m.Value}, which is not there");
        }
    }

    /// <summary>
    /// And the release has to stage BOTH flavours: agents/ at the zip root for the plugin loader,
    /// bin/claude/agents/ for scripts/Install-ClaudeAssets.ps1, which is what README section 7
    /// tells a non-plugin install to run. Until 2026-08-30 the zip carried only the first, so that
    /// script found no 'claude' folder beside the exe and threw.
    /// </summary>
    [Fact]
    public void TheReleaseWorkflowStagesBothAgentFlavours()
    {
        var workflow = Res.FindRepoFile(".github/workflows/release.yml");
        Assert.True(workflow is not null, "cannot find the release workflow");
        var text = File.ReadAllText(workflow!);

        Assert.Contains("'plugin/agents'", text, StringComparison.Ordinal);
        Assert.Contains("bin/claude", text, StringComparison.Ordinal);
        Assert.Contains("'.claude/agents'", text, StringComparison.Ordinal);
        Assert.Contains("staging/bin/claude/agents", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// EVERY agent knows the AIXML backend switch (the user's request of 2026-10-12), and can read
    /// which one is in force. The section is copied into all eight by hand like the other standing
    /// rules, so one file losing it would go unnoticed - and the section sends the agent to
    /// pylv_status, which is useless unless the ROSTER grants it: a capability the definition
    /// describes and the roster withholds reads as one that does not exist.
    /// </summary>
    [Fact]
    public void EveryAgentCarriesTheBackendRuleAndMayReadTheBackend()
    {
        var (source, _) = Folders();
        foreach (var name in Names(source))
        {
            var text = File.ReadAllText(Path.Combine(source, name));
            Assert.True(text.Contains("## The AIXML backend - pylabview by default", StringComparison.Ordinal),
                $".claude/agents/{name} has no AIXML backend section");
            var tools = text.Split('\n').First(l => l.StartsWith("tools:", StringComparison.Ordinal));
            Assert.True(tools.Contains(LocalPrefix + "pylv_status", StringComparison.Ordinal),
                $".claude/agents/{name} sends the agent to pylv_status without granting it");
        }
    }
}
