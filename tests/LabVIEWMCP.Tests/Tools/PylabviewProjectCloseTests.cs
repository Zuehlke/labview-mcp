using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// Which project a test generator's direct route may close. On pylabview it opens NOTHING - the
/// composer finds its targets by file - so a close of "the active project", run over ActiveX, closed
/// whatever LabVIEW had active: another agent's or the user's. Found 2026-10-12 while preparing a
/// pylabview acceptance run on a shared LabVIEW.
/// </summary>
public sealed class PylabviewProjectCloseTests
{
    private const string Project = @"C:\work\Demo\Demo.lvproj";

    [Fact]
    public void OnPylabviewAnotherAgentsActiveProjectIsLeftOpen()
    {
        var keep = TestTools.KeepActiveProjectReason(true,
                                     @"C:\other\Other.lvproj", Project);

        Assert.NotNull(keep);
        Assert.Contains(@"C:\other\Other.lvproj", keep);
    }

    [Fact]
    public void OnPylabviewTheSubjectsOwnProjectIsStillClosed_SoTheFileEditSurvives() =>
        // control arm: the rule is not "never close on pylabview"
        Assert.Null(TestTools.KeepActiveProjectReason(true,
                                     @"c:\WORK\Demo\Demo.lvproj", Project));

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public void OnPylabviewNoneOrAnUnreadableAnswerClosesNothing(bool? active) =>
        Assert.NotNull(TestTools.KeepActiveProjectReason(active, null, Project));

    [Fact]
    public void AnActiveProjectWhosePathWasNotReportedIsLeftAlone() =>
        Assert.NotNull(TestTools.KeepActiveProjectReason(true, "", Project));
}
