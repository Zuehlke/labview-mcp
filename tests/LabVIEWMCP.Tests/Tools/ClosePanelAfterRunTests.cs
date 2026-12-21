using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// lvai_run_vi_and_read_values closes a front panel the run left open, because a program that opens
/// its own panel (FP.Open, as a Web Browser control needs) otherwise keeps the VI in memory and the
/// next ConvertAIXMLToVI onto its path answers Error 1357 - measured 2026-10-02 as an A/B. The
/// polling skeleton the agents are sent to is pinned here. The test of NI's route's close helper
/// (lvai_close_own_panel.xml) went with that route (2026-12-21, docs/grpc-removal-plan.md).
/// </summary>
public sealed class ClosePanelAfterRunTests
{
    private static string Script(params string[] parts) =>
        File.ReadAllText(Path.Combine([RepoTree.Root, "scripts", .. parts]));

    [Fact]
    public void The_skeleton_lints_clean_and_polls_on_a_notifier_not_an_event_timeout()
    {
        var skeleton = Script("aixml-skeletons", "web-browser-title-poll.xml");

        Assert.Contains("_name=\"Wait on Notification\"", skeleton);
        Assert.Contains("target=\"ExecuteJavaScript\"", Script("aixml-skeletons", "web-browser-read-page-title.xml"));
        Assert.Contains("type=\"ref{LV.WebBrowser}\"", skeleton);
        Assert.DoesNotContain("Timeout", skeleton.Replace("timeout in ms", ""), StringComparison.Ordinal);
        Assert.DoesNotContain(LabVIEWMcp.Infra.AixmlCheck.Check(skeleton),
            f => f.Severity == LabVIEWMcp.Infra.AixmlCheck.Severity.Error);
    }
}
