using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;

namespace LabVIEWMcp.Tools;

/// <summary>Which Delacor scripting layout an installation carries.</summary>
internal enum DqmhGeneration
{
    /// <summary>DQMH up to 6.x: every scripting VI under `project\Delacor\DQMH`, measured on 5.x.</summary>
    Classic,

    /// <summary>
    /// DQMH 7.x (7.1.2.1547 measured, 2026-10-30): the shared scripting VIs moved into
    /// `dqmh_lib_DQMH Scripting Support.lvlib` under `vi.lib\Delacor\Delacor QMH\Libraries`, call
    /// their input `error in`, and Script New Event, Script New Module, Rename, Convert and the
    /// dependent-broadcast check have new panes (docs/dqmh-scripting.md section 10).
    /// </summary>
    V7,
}

/// <summary>
/// The wrapper route for one DQMH tool on THIS station: which generation, which Delacor VIs to
/// open, and which of our wrapper documents to run.
/// </summary>
/// <param name="Helper">The wrapper - `lvdqmh_x` for classic, `lvdqmh_x_dqmh7` for 7.x when
/// that document exists (a wrapper with no Delacor call has one version only).</param>
internal sealed record DqmhRoute(
    DqmhGeneration Generation, string[] Targets, string Helper, string[] SubHelpers)
{
    internal string GenerationName => Generation == DqmhGeneration.V7 ? "7.x" : "classic (up to 6.x)";
}

/// <summary>
/// Choosing between the two DQMH scripting layouts. Both are kept: a station with DQMH 5 or 6
/// runs the wrappers it always ran, byte for byte, and one with DQMH 7 runs their `_dqmh7`
/// twins. The generation is read off the FILES of each LabVIEW installation, never off a version
/// string - Delacor's own scripting decides by what is there, and so do we.
/// </summary>
internal static class DqmhLayout
{
    internal const string Suffix = "_dqmh7";

    /// <summary>Where 7.x keeps the shared scripting VIs, relative to the installation.</summary>
    internal const string Support = @"vi.lib\Delacor\Delacor QMH\Libraries\_Scripting Support\";

    /// <summary>The marker of a 7.x installation: the project parse in its new home.</summary>
    internal const string V7Marker = Support + "Parse Project for DQMH Modules.vi";

    /// <summary>
    /// The 7.x location of a classic target. The shared VIs moved into `_Scripting Support`; the
    /// unit-test wrapper's own copy of Get All Events was renamed; everything else stayed.
    /// </summary>
    internal static string Relocate(string classic)
    {
        var name = Path.GetFileName(classic);
        if (classic.Contains(@"\_DQMH New Unit Test\", StringComparison.OrdinalIgnoreCase)
            && name.Equals("Get All Events in Module.vi", StringComparison.OrdinalIgnoreCase))
            return @"project\Delacor\DQMH\_DQMH New Unit Test\Get All Events in Module (Unit Test).vi";
        return MovedToSupport.Contains(name, StringComparer.OrdinalIgnoreCase) ? Support + name : classic;
    }

    /// <summary>The scripting VIs 7.x moved into `dqmh_lib_DQMH Scripting Support.lvlib`.</summary>
    internal static readonly string[] MovedToSupport =
    [
        "Parse Project for DQMH Modules.vi", "Close Scripting References.vi",
        "Get All Events in Module.vi", "Open Main and Tester References.vi",
        "Find Tester on Disk.vi", "Find RT Tester on Disk.vi",
    ];

    /// <summary>The generation of one installation, or null when it carries no DQMH scripting.</summary>
    internal static DqmhGeneration? GenerationOf(string installRoot)
    {
        if (File.Exists(Path.Combine(installRoot, V7Marker))) return DqmhGeneration.V7;
        return File.Exists(Path.Combine(installRoot,
            @"project\Delacor\DQMH\_DQMH New Event\Parse Project for DQMH Modules.vi"))
            ? DqmhGeneration.Classic : null;
    }

    /// <summary>
    /// The installation every DQMH tool works in: the one <see cref="LabViewContext"/> chooses -
    /// the settings file's pin, the running LabVIEW, the one last seen running, the newest
    /// installed - so the DQMH tools and the composer cannot disagree about it. Null when there is
    /// no LabVIEW at all.
    ///
    /// Issue #178 (2026-12-04): until 2026-12-07 every resolver here took the FIRST installation
    /// in <see cref="LabViewLocator.Discover"/>'s order that carried the targets. That order is the
    /// program-files roots, not the release, and an installation lacking one target was skipped in
    /// silence - on a station with LabVIEW 2015 x86 (classic DQMH) beside a running LabVIEW 2026 x64
    /// (DQMH 7.2) the classic scripter was chosen, and `lvai_dqmh_new_module` refused its 7.x inputs
    /// as `badArguments`. Another installation is never a fallback now.
    /// </summary>
    internal static string? InstallRoot() => Override.Value ?? LabViewContext.Resolve().Root;

    private static readonly AsyncLocal<string?> Override = new();

    /// <summary>A test's installation root for the calls on this async flow, until disposed.</summary>
    internal static IDisposable UseInstallRoot(string root)
    {
        var before = Override.Value;
        Override.Value = root;
        return new Restore(() => Override.Value = before);
    }

    private sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    /// <summary>
    /// The route for a wrapper whose CLASSIC targets are given, in <see cref="InstallRoot"/>. Null
    /// when that installation carries no DQMH, or its version lacks one of the VIs.
    /// </summary>
    internal static DqmhRoute? Resolve(
        string scripts, string helper, IReadOnlyList<string> classicTargets, string[]? subHelpers = null) =>
        InstallRoot() is { } root ? ResolveIn(root, scripts, helper, classicTargets, subHelpers) : null;

    /// <summary>The route in one installation, with no fallback to another one.</summary>
    internal static DqmhRoute? ResolveIn(
        string installRoot, string scripts, string helper, IReadOnlyList<string> classicTargets,
        string[]? subHelpers = null)
    {
        if (GenerationOf(installRoot) is not { } generation) return null;
        var relative = generation == DqmhGeneration.V7
            ? classicTargets.Select(Relocate)
            : classicTargets;
        var paths = relative.Select(t => Path.Combine(installRoot, t)).ToArray();
        if (!paths.All(File.Exists)) return null;
        return new DqmhRoute(generation, paths, HelperFor(scripts, helper, generation),
            [.. (subHelpers ?? []).Select(h => HelperFor(scripts, h, generation))]);
    }

    /// <summary>
    /// The route for a wrapper that exists for DQMH 7.x ONLY - Duplicate Event, Duplicate Module,
    /// Add Helper Loop, whose Delacor VIs were read and run on 7.1.2 and never on 5.x. Its targets
    /// are given in their 7.x locations. Null when <see cref="InstallRoot"/> does not carry 7.x
    /// with all of them; <paramref name="classicInstalled"/> then says whether it carries a
    /// classic DQMH instead.
    /// </summary>
    internal static DqmhRoute? ResolveV7Only(string scripts, string helper, IReadOnlyList<string> v7Targets,
        string[]? subHelpers, out bool classicInstalled)
    {
        classicInstalled = false;
        if (InstallRoot() is not { } root) return null;
        var generation = GenerationOf(root);
        classicInstalled = generation == DqmhGeneration.Classic;
        if (generation != DqmhGeneration.V7) return null;
        var paths = v7Targets.Select(t => Path.Combine(root, t)).ToArray();
        if (!paths.All(File.Exists)) return null;
        return new DqmhRoute(DqmhGeneration.V7, paths, HelperFor(scripts, helper, DqmhGeneration.V7),
            [.. (subHelpers ?? []).Select(h => HelperFor(scripts, h, DqmhGeneration.V7))]);
    }

    /// <summary>
    /// Absolute paths of Delacor targets given relative to an installation, in
    /// <see cref="InstallRoot"/>; null when one of them is not there.
    /// </summary>
    internal static string[]? TargetPaths(IReadOnlyList<string> relative)
    {
        if (InstallRoot() is not { } root) return null;
        var paths = relative.Select(t => Path.Combine(root, t)).ToArray();
        return paths.All(File.Exists) ? paths : null;
    }

    /// <summary>A wrapper's name for a generation - its `_dqmh7` twin where one ships.</summary>
    internal static string HelperFor(string scripts, string helper, DqmhGeneration generation) =>
        generation == DqmhGeneration.V7 && File.Exists(Path.Combine(scripts, helper + Suffix + ".xml"))
            ? helper + Suffix
            : helper;

    /// <summary>The generation the tools would use, for answers and messages.</summary>
    internal static DqmhGeneration? Installed() =>
        InstallRoot() is { } root ? GenerationOf(root) : null;

    /// <summary>
    /// Why no route was found: which installation was searched, and which OTHER installations
    /// carry DQMH - they are named, never used, so the user can switch LabVIEW deliberately.
    /// </summary>
    internal static string MissingMessage(string what)
    {
        var root = InstallRoot();
        var searched = root is null
            ? "No LabVIEW installation was found."
            : $"Searched the LabVIEW in use, {root}, which carries " +
              (GenerationOf(root) switch
              {
                  DqmhGeneration.V7 => "DQMH 7.x",
                  DqmhGeneration.Classic => "the classic DQMH layout (up to 6.x)",
                  _ => "no DQMH scripting",
              }) + ".";
        var others = OtherInstallationsWithDqmh(root);
        return $"Delacor DQMH is not installed in the LabVIEW in use, or its version lacks {what}. " +
               searched + " Looked for both layouts: classic (project\\Delacor\\DQMH, up to 6.x) and " +
               "7.x (shared scripting VIs under vi.lib\\Delacor\\Delacor QMH\\Libraries\\_Scripting Support)." +
               (others.Count == 0 ? "" :
                   " Other installations carry DQMH and are NOT used - start that LabVIEW to work there: " +
                   string.Join("; ", others) + ".");
    }

    /// <summary>Installations other than <paramref name="except"/> that carry a DQMH layout.</summary>
    internal static List<string> OtherInstallationsWithDqmh(string? except)
    {
        var found = new List<string>();
        try
        {
            foreach (var install in LabViewLocator.Discover())
                if (Path.GetDirectoryName(install.ExePath) is { } other &&
                    (except is null || !LabViewContext.SamePath(other, except)) &&
                    GenerationOf(other) is { } generation)
                    found.Add($"{other} ({(generation == DqmhGeneration.V7 ? "7.x" : "classic")})");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return found;
    }
}
