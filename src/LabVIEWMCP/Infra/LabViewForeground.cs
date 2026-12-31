using System.Text.Json.Nodes;

namespace LabVIEWMcp.Infra;

/// <summary>
/// LabVIEW in front of the other Windows programs for the length of ONE run, and the window that was
/// there before put back after it.
///
/// WHY. `Key Focus` of a control reads FALSE while another program has the foreground, although the VI
/// under test is right and `Is Frontmost` says TRUE: a panel suite failed five times of five behind
/// Outlook (docs/labview-unit-testing.md, "A test of the key focus"), and in ATM run 14 an agent spent two
/// minutes on such a failure. `FP.Open` with `Activate` does not take the foreground from another program.
///
/// Taken only when another program IS in front, by the run itself while it has LabVIEW to itself
/// (<see cref="LabViewCom.Foreground"/>), so no scenario of another agent sees its panel move. Given back only when
/// LabVIEW still is in front: whoever clicked elsewhere meanwhile keeps the window they chose. One instance per run.
/// </summary>
internal sealed class LabViewForeground(LabViewForeground.Desktop? desktop = null)
{
    /// <summary>The Windows calls, for a test to stand in for.</summary>
    internal sealed record Desktop(Func<(nint Window, string? Process)> InFront, Func<nint> LabViewWindow, Action<nint> BringToFront);

    private readonly Desktop _desktop = desktop ?? ForTest.Value ?? new Desktop(PanelKeys.WindowInFront, MainWindow, w => PanelKeys.BringToFront([w]));
    private nint _before;

    /// <summary>A test's desktop, for the instances a tool makes itself.</summary>
    internal static readonly AsyncLocal<Desktop?> ForTest = new();

    /// <summary>The program that was in front and had to give way.</summary>
    internal string? TakenFrom { get; private set; }
    /// <summary>The program that stayed in front, so the run had no foreground.</summary>
    internal string? RefusedBy { get; private set; }
    /// <summary>The program in front at the end of a run that began with LabVIEW in front.</summary>
    internal string? LostTo { get; private set; }

    /// <summary>Whether a control's `Key Focus` could read FALSE in this run although the VI is right.</summary>
    internal bool Missing => RefusedBy is not null || LostTo is not null;

    internal void Take()
    {
        var (window, process) = _desktop.InFront();
        if (IsLabView(process)) return;
        if (_desktop.LabViewWindow() is var labview and not 0)
        {
            _desktop.BringToFront(labview);
            if (IsLabView(_desktop.InFront().Process))
            {
                (_before, TakenFrom) = (window, process ?? NoProgram);
                return;
            }
        }
        RefusedBy = process ?? NoProgram;
    }

    internal void GiveBack()
    {
        if (RefusedBy is not null) return;
        var (_, process) = _desktop.InFront();
        if (!IsLabView(process)) LostTo = process ?? NoProgram;
        else if (_before != 0) _desktop.BringToFront(_before);
    }

    /// <summary>For the answer; null when LabVIEW was in front all the time.</summary>
    internal JsonObject? Describe()
    {
        var said = new JsonObject();
        if (TakenFrom is not null) said["takenFrom"] = TakenFrom;
        if (RefusedBy is not null) said["stayedInFront"] = RefusedBy;
        if (LostTo is not null) said["inFrontAtTheEnd"] = LostTo;
        return said.Count > 0 ? said : null;
    }

    private const string NoProgram = "(none - a locked screen?)";

    private static bool IsLabView(string? process) => string.Equals(process, "LabVIEW", StringComparison.OrdinalIgnoreCase);

    private static nint MainWindow()
    {
        nint found = 0;
        foreach (var process in LabViewPresence.Processes())
            using (process)
            {
                try { if (found == 0) found = process.MainWindowHandle; }
                catch (Exception e) when (e is InvalidOperationException or NotSupportedException) { }
            }
        return found;
    }
}
