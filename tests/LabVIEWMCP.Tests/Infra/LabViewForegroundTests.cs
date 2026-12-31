using LabVIEWMcp.Infra;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>LabVIEW in front of the other programs for one run, and the user's window back after it.</summary>
public sealed class LabViewForegroundTests
{
    private const nint LabView = 1, Outlook = 7, Editor = 9;

    /// <summary>A desktop of three windows; `Refuses` is a Windows that keeps the foreground where it is.</summary>
    private sealed class FakeDesktop(nint inFront)
    {
        public nint InFront = inFront;
        public bool Refuses;
        public nint LabViewWindow = LabView;
        public readonly List<string> Log = [];

        public LabViewForeground.Desktop Windows => new(
            () => (InFront, InFront switch { LabView => "LabVIEW", Outlook => "OUTLOOK", Editor => "notepad", _ => null }),
            () => LabViewWindow,
            w => { Log.Add("front " + w); if (!Refuses) InFront = w; });
    }

    [Fact]
    public void LabVIEW_comes_in_front_and_the_users_window_comes_back()
    {
        var desktop = new FakeDesktop(Outlook);
        var held = new LabViewForeground(desktop.Windows);

        held.Take();
        Assert.Equal(LabView, desktop.InFront);
        held.GiveBack();

        Assert.Equal(Outlook, desktop.InFront);
        Assert.False(held.Missing);
        Assert.Equal("""{"takenFrom":"OUTLOOK"}""", held.Describe()!.ToJsonString());
    }

    [Fact]
    public void LabVIEW_already_in_front_moves_no_window_and_says_nothing()
    {
        var desktop = new FakeDesktop(LabView);
        var held = new LabViewForeground(desktop.Windows);

        held.Take();
        held.GiveBack();

        Assert.Empty(desktop.Log);
        Assert.Null(held.Describe());
    }

    [Fact]
    public void A_window_the_user_chose_during_the_run_stays()
    {
        var desktop = new FakeDesktop(Outlook);
        var held = new LabViewForeground(desktop.Windows);

        held.Take();
        desktop.InFront = Editor;
        held.GiveBack();

        Assert.Equal(Editor, desktop.InFront);
        Assert.True(held.Missing);
        Assert.Equal("notepad", held.LostTo);
    }

    [Theory]
    [InlineData(true, 1)]    // Windows refuses
    [InlineData(false, 0)]          // LabVIEW has no window yet
    public void A_foreground_not_given_is_named(bool refuses, int labview)
    {
        var desktop = new FakeDesktop(Outlook) { Refuses = refuses, LabViewWindow = labview };
        var held = new LabViewForeground(desktop.Windows);

        held.Take();
        held.GiveBack();

        Assert.True(held.Missing);
        Assert.Equal("OUTLOOK", held.RefusedBy);
        Assert.Equal(Outlook, desktop.InFront);
    }

    public sealed class FakeLabView
    {
        internal static List<string> Log = [];
        private readonly FakeVi _vi = new();
        public object GetVIReference(string path) => _vi;
    }

    public sealed class FakeVi
    {
        private int _reads;
        // idle before the run, running for two reads, idle again
        public int ExecState { get { var n = ++_reads; if (n == 4) FakeLabView.Log.Add("ended"); return n is 2 or 3 ? 2 : 1; } }
        public void Run(bool async) => FakeLabView.Log.Add("run");
        public object GetControlValue(string name) => "";
    }

    /// <summary>In the run's own turn: directly before the VI starts, and directly after it has ended.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]     // control: a run that did not ask leaves the windows alone
    public async Task The_run_takes_and_gives_back_the_foreground_around_the_VI(bool asked)
    {
        var desktop = new FakeDesktop(Outlook);
        FakeLabView.Log = desktop.Log;
        LabViewCom.StandIn.Value = null;
        LabViewCom.FakeApplication.Value = new FakeLabView();
        LabViewCom.Foreground.Value = asked ? new LabViewForeground(desktop.Windows) : null;
        try
        {
            var run = await LabViewCom.RunAsync(@"C:\none\Run.vi", [], [], 0, 30, default);
            Assert.True(run.Finished);
        }
        finally
        {
            LabViewCom.Foreground.Value = null;
            LabViewCom.FakeApplication.Value = null;
        }

        Assert.Equal(asked ? ["front 1", "run", "ended", "front 7"] : ["run", "ended"], desktop.Log);
    }
}
