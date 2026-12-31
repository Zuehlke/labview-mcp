using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace LabVIEWMcp.Infra;

/// <summary>
/// Presses the space bar on a running VI's front-panel window - how a signal reaches a LATCHED
/// Boolean. LabVIEW refuses Value (Signaling) on one (Error 1193) and refuses to change its
/// Mechanical Action while the VI runs (Error 1073, measured 2026-11-21), so the timed helper
/// gives the button the key focus instead and the caller presses it, as a person tabbing to it
/// would: the latch, the Value Change event and the handler's read of the terminal all behave as
/// they do for a click. Measured on a composed event loop (t231): three posted presses counted
/// three, with space and with Enter, on a panel freshly opened and on one already in front.
///
/// The key is POSTED to the panel window, never typed: a real keystroke goes to whatever window
/// has the focus, which may be the user's. The window is brought to the front before the first key
/// focus is set (<see cref="BringToFront"/>), by joining the input of the window in front
/// (AttachThreadInput) - NO keystroke. The usual Alt press for that put LabVIEW into its menu-bar
/// loop when the release arrived after the panel was in front: the helper's Key Focus property node
/// then waited on the UI thread until the run was aborted, and LabVIEW sat in "Resetting VI" (two of
/// four test runs, measured 2026-11-21).
/// </summary>
internal static class PanelKeys
{
    private const uint WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101;
    private const uint WM_SYSCOMMAND = 0x0112;
    private const nint SC_CLOSE = 0xF060;
    private const byte VK_SPACE = 0x20;
    private const int SW_RESTORE = 9;

    /// <summary>
    /// Press and release the space bar on each of a VI's front-panel windows. Answers how many got
    /// it, 0 when not on Windows. See <see cref="Targets"/> for why a caller keeps its windows.
    /// </summary>
    internal static int Press(IReadOnlyList<nint> windows)
    {
        if (!OperatingSystem.IsWindows()) return 0;
        foreach (var window in windows)
        {
            Front(window);
            var scan = (nint)((long)MapVirtualKey(VK_SPACE, 0) << 16);
            PostMessage(window, WM_KEYDOWN, VK_SPACE, 1 + scan);
            PostMessage(window, WM_KEYUP, VK_SPACE, unchecked((nint)0xC0000001L) + scan);
        }
        return windows.Count;
    }

    /// <summary>
    /// Click the CLOSE BOX of a panel window: what the X sends is WM_SYSCOMMAND with SC_CLOSE, which
    /// raises the VI's `Panel Close?` event. WM_CLOSE closes the panel PAST that event, whatever
    /// `Discard?` says - three ATM drives were judged wrong by it (docs/running-vi.md "The close box").
    /// </summary>
    internal static bool ClickCloseBox(nint window) =>
        OperatingSystem.IsWindows() && PostMessage(window, WM_SYSCOMMAND, SC_CLOSE, 0);

    /// <summary>Whether a window is there, and whether a modal dialog has taken its input.</summary>
    internal static (bool Open, bool Enabled) WindowState(nint window) =>
        !OperatingSystem.IsWindows() ? (false, false) : (IsWindowVisible(window), IsWindowEnabled(window));

    /// <summary>
    /// Bring the VI's panel window to the front BEFORE anything is given the key focus - call it
    /// once the panel is open and before the helper runs. Activating a panel resets its key focus,
    /// so a panel fronted only at the first press lost that press: with another window in front
    /// (the client app, when the tool is called) the first of three presses went missing every
    /// time, and fronting the panel first made it three of three (measured 2026-11-21).
    /// </summary>
    internal static bool BringToFront(string viPath, bool mainInstanceOnly = false)
    {
        if (!OperatingSystem.IsWindows()) return false;
        return BringToFront(PanelWindows(Path.GetFileName(viPath), mainInstanceOnly));
    }

    /// <summary>The same on windows already known.</summary>
    internal static bool BringToFront(IReadOnlyList<nint> windows)
    {
        if (!OperatingSystem.IsWindows()) return false;
        foreach (var window in windows) Front(window);
        return windows.Count > 0 && windows.Contains(GetForegroundWindow());
    }

    /// <summary>
    /// A window handle VI Server read (Front Panel Window:OS Window), as the window to press: null
    /// unless it is a visible window of a running LabVIEW.
    /// </summary>
    internal static nint? Known(string? handle)
    {
        if (!OperatingSystem.IsWindows()
            || !long.TryParse(handle, System.Globalization.CultureInfo.InvariantCulture, out var value) || value == 0) return null;
        var window = (nint)value;
        if (!IsWindowVisible(window)) return null;
        GetWindowThreadProcessId(window, out var pid);
        foreach (var process in LabVIEWMcp.Infra.LabViewPresence.Processes())
            using (process) if ((uint)process.Id == pid) return window;
        return null;
    }

    internal static bool IsInFront(nint window) =>
        InFrontForTest.Value is { } stand ? stand(window) : OperatingSystem.IsWindows() && GetForegroundWindow() == window;

    /// <summary>A test's stand-in for "is this window in front" - a locked session cannot be set up in a test.</summary>
    internal static readonly AsyncLocal<Func<nint, bool>?> InFrontForTest = new();

    /// <summary>
    /// Press the space bar only when one of the VI's windows IS in front, and answer whether it was.
    /// A key posted to a panel behind another window may do nothing: on a locked session every press was
    /// lost while the answer said pressed (measured 2026-12-25 and 2026-12-27, docs/running-vi.md). So
    /// nothing is posted then, and a repeated press cannot count twice.
    /// </summary>
    internal static bool PressInFront(IReadOnlyList<nint> windows, Action<nint>? press = null)
    {
        foreach (var window in windows)
        {
            if (!IsInFront(window)) continue;
            if (press is null) Press([window]); else press(window);
            return true;
        }
        return false;
    }

    /// <summary>The process owning the window in front, null when there is none or it cannot be read. Never its title.</summary>
    internal static string? FrontProcessName() => WindowInFront().Process;

    /// <summary>The window in front and the process owning it; (0, null) for none.</summary>
    internal static (nint Window, string? Process) WindowInFront()
    {
        if (!OperatingSystem.IsWindows() || GetForegroundWindow() is var front && front == 0) return (0, null);
        GetWindowThreadProcessId(front, out var pid);
        try { using var process = Process.GetProcessById((int)pid); return (front, process.ProcessName); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return (front, null); }
    }

    /// <summary>Front one window, and wait (up to a second) until Windows says it is in front.</summary>
    private static void Front(nint window)
    {
        var front = GetForegroundWindow();
        if (front == window) return;
        // Windows lets a thread take the foreground when it shares the input of the one in front
        var me = GetCurrentThreadId();
        var theirs = front == 0 ? 0u : GetWindowThreadProcessId(front, out _);
        var attached = theirs != 0 && theirs != me && AttachThreadInput(me, theirs, true);
        try
        {
            if (IsIconic(window)) ShowWindow(window, SW_RESTORE);
            BringWindowToTop(window);
            SetForegroundWindow(window);
        }
        finally
        {
            if (attached) AttachThreadInput(me, theirs, false);
        }
        var clock = Stopwatch.StartNew();
        while (GetForegroundWindow() != window && clock.ElapsedMilliseconds < 1000) Thread.Sleep(20);
    }

    /// <summary>
    /// LabVIEW's visible windows whose title carries the VI's file name and is not its block
    /// diagram. A library member's panel is titled `Owner.lvlib:Name.vi`, so the name is matched
    /// anywhere in the title, not only at its start.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static List<nint> PanelWindows(string fileName, bool mainInstanceOnly = false)
    {
        var pids = new HashSet<uint>();
        foreach (var process in LabVIEWMcp.Infra.LabViewPresence.Processes())
            using (process) pids.Add((uint)process.Id);
        var hits = new List<(nint Window, string Title)>();
        if (pids.Count == 0) return [];
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var pid);
            if (!pids.Contains(pid) || !IsWindowVisible(window)) return true;
            var title = new StringBuilder(512);
            GetWindowText(window, title, title.Capacity);
            if (IsPanelTitle(title.ToString(), fileName)) hits.Add((window, title.ToString()));
            return true;
        }, 0);
        return Targets(hits, fileName, mainInstanceOnly);
    }

    /// <summary>
    /// Which of a VI's panel windows get the key. A VI open in its project AND running in LabVIEW's
    /// main instance has TWO panels with the same file name - `X.vi Front Panel on P.lvproj/My
    /// Computer` beside `X.vi Front Panel` - and they are two VIs: fronting one takes the key focus
    /// from the other, so pressing both lost every press while the answer said pressed (measured
    /// 2026-12-17, docs/running-vi.md). THE TITLES TELL THEM APART ONLY WHILE THE VI IS IDLE: both
    /// read `X.vi` once it runs, so take the windows before the run and keep them, or ask VI Server
    /// for the handle (<see cref="Known"/>). The main instance's panel wins. With only project panels
    /// open they are answered, unless the caller KNOWS its VI runs in the main instance
    /// (lvai_running_vi, over ActiveX): then a project's panel is not the running one, and none is
    /// answered so the press is reported as lost instead of made into the wrong window.
    /// </summary>
    internal static List<nint> Targets(IReadOnlyList<(nint Window, string Title)> panels, string fileName,
                                       bool mainInstanceOnly)
    {
        var main = panels.Where(p => !IsProjectPanel(p.Title, fileName)).Select(p => p.Window).ToList();
        return main.Count > 0 || mainInstanceOnly ? main : [.. panels.Select(p => p.Window)];
    }

    /// <summary>Whether a panel title says the VI is open in a project's instance (` on P.lvproj/...`).</summary>
    internal static bool IsProjectPanel(string title, string fileName)
    {
        var at = title.IndexOf(fileName, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return false;
        var rest = title[(at + fileName.Length)..];
        var on = rest.IndexOf(" on ", StringComparison.OrdinalIgnoreCase);
        return on >= 0 && rest.IndexOf(".lvproj", on, StringComparison.OrdinalIgnoreCase) > on;
    }

    /// <summary>Whether a window title is the front panel of the VI named <paramref name="fileName"/>.</summary>
    internal static bool IsPanelTitle(string title, string fileName)
    {
        if (title.Contains("Block Diagram", StringComparison.OrdinalIgnoreCase)) return false;
        var at = title.IndexOf(fileName, StringComparison.OrdinalIgnoreCase);
        // the file name stands on its own: at the start or after a library's ':' qualifier
        return at == 0 || (at > 0 && title[at - 1] == ':');
    }

    private delegate bool EnumWindowsProc(nint window, nint parameter);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, nint parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint mapType);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint attach, uint attachTo, bool on);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
