using System.Diagnostics;
using LabVIEWMcp.Infra;

namespace LabVIEWMcp.Cli;

/// <summary>
/// Start LabVIEW if needed and wait — properly — until ActiveX can attach to it.
///
/// The MCP tool of the same purpose is capped at 45 s because the client kills longer calls.
/// A cold LabVIEW start regularly exceeds that, so the unattended path lives here, where
/// nobody is waiting on a protocol timeout.
///
/// Usage:
///   LabVIEWMCP --ensure-labview [--timeout 300]
/// </summary>
internal static class EnsureLabView
{
    public static async Task<int> RunAsync(int timeoutSeconds, bool keepAutoSave = false)
    {
        Console.WriteLine("LabVIEW readiness");
        Console.WriteLine("=================");

        var running = LabViewLocator.RunningInstances();
        if (running.Count > 0)
        {
            Console.WriteLine($"  {running.Count} LabVIEW process(es) already running - using those.");
            Console.WriteLine("  auto-save store left alone - only cleared before a start we make.");
        }
        else
        {
            // BEFORE the launch, never after: leftover auto-save data makes LabVIEW raise a
            // recovery dialog on start, and a modal dialog stops every call until a
            // human dismisses it. Clearing it afterwards would be too late to prevent that.
            if (keepAutoSave)
            {
                Console.WriteLine("  --keep-autosave: recovery store left as it is.");
            }
            else
            {
                var cleared = AutoSaveRecovery.Clear();
                Console.WriteLine($"  {cleared.Describe()}");
                foreach (var failure in cleared.Failures)
                    Console.WriteLine($"     could not delete {failure}");
            }

            var installs = LabViewLocator.Discover();
            Console.WriteLine($"  {installs.Count} installation(s) found:");
            foreach (var i in installs.OrderByDescending(i => i.Release).ThenByDescending(i => i.Is32Bit))
                Console.WriteLine($"     {i.Describe(),-28} {i.ExePath}");

            // the settings file's LabVIEW, else the one last seen running WITH its -pref, else the
            // newest installed - the same choice as lvai_ensure_labview (issue #99)
            var (pick, pref, context) = LabViewContext.ToStart();
            if (pick is null)
            {
                Console.Error.WriteLine("  No LabVIEW installation found (NXG does not count).");
                return 1;
            }

            Console.WriteLine($"  starting {pick.Describe()}{(pref is null ? "" : $" -pref {pref}")} (chosen: {context.Source}) ...");

            // Same launcher as the MCP tool: strategies tried in order, each judged by whether a
            // LabVIEW process is still alive afterwards rather than by the launch call's return.
            var launch = await LabViewLauncher.StartAndConfirmAsync(pick, default, pref);
            foreach (var attempt in launch.Attempts)
                Console.WriteLine(
                    $"     {attempt.Method,-10} started={attempt.Started,-5} " +
                    $"appeared={attempt.Appeared,-5} survived={attempt.Survived,-5} {attempt.Detail}");

            if (!launch.Ok)
            {
                Console.Error.WriteLine("  no LabVIEW process stayed alive - see the attempts above.");
                Console.Error.WriteLine("  a process that vanishes within a second is being terminated");
                Console.Error.WriteLine("  from outside; start LabVIEW by hand and re-run.");
                return 1;
            }

            Console.WriteLine($"  launched via '{launch.Method}' (pid {launch.Pid}, parent {launch.Parent}).");
        }

        // READY MEANS ActiveX CAN ATTACH - what every tool reaches LabVIEW through since NI's gRPC
        // service was removed (2026-12-21). It waited for that service until then.
        var budget = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 5, 3600));
        var stopwatch = Stopwatch.StartNew();
        Console.WriteLine($"  waiting up to {budget.TotalSeconds:0}s until ActiveX can attach ...");

        string? why = null;
        while (stopwatch.Elapsed < budget)
        {
            // a main window can be the splash screen: READY only once LabVIEW answers a real
            // ActiveX call, as lvai_ensure_labview checks it
            if ((why = LabViewCom.NotReady()) is null)
            {
                try
                {
                    var version = await LabViewCom.WithLabViewAsync(app =>
                        app.GetType().InvokeMember("Version", System.Reflection.BindingFlags.GetProperty,
                            null, app, null, System.Globalization.CultureInfo.InvariantCulture)?.ToString(),
                        10, CancellationToken.None);
                    Console.WriteLine();
                    Console.WriteLine($"  READY after {stopwatch.Elapsed.TotalSeconds:0.0}s (LabVIEW {version})");
                    return 0;
                }
                catch (Exception e) { why = e.Message; }
            }
            Console.Write(".");
            await Task.Delay(2000);
        }

        Console.WriteLine();
        Console.Error.WriteLine($"  still not ready after {budget.TotalSeconds:0}s: {why}");
        Console.Error.WriteLine("  LabVIEW may be showing a dialog.");
        return 1;
    }
}
