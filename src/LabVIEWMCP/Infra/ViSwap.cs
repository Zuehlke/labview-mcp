using IoFile = System.IO.File;

namespace LabVIEWMcp.Infra;

/// <summary>
/// A VI OR CONTROL IS REPLACED WHOLE: written beside its target and renamed over it, so another call
/// that reads it - an agent composing a caller, LabVIEW loading one - gets the old file or the new
/// one, never a half of either. The composer has written so since 2026-12-07; the steps after it
/// (icon, layout, panel, constants) wrote in place, and on 2026-12-25 a class agent's compose was
/// refused with `callee Get Menu.vi cannot be read: ... Could not read RSRC 0 Header` while the
/// helpers' agent generated that VI (docs/build-contract.md 9e).
/// </summary>
internal static class ViSwap
{
    /// <summary>How long a rename waits for a reader before the target is written in place after all.</summary>
    internal static TimeSpan RenameWait = TimeSpan.FromSeconds(2);

    public static bool Applies(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".vi" or ".vit" or ".vim" or ".ctl" or ".ctt";

    /// <summary>A name beside <paramref name="target"/>, on its volume, that no other call uses.</summary>
    public static string PartOf(string target) => target + "." + Guid.NewGuid().ToString("n")[..8] + ".part~";

    /// <summary>
    /// <paramref name="writePart"/> writes the part file, which then takes the target's place. A target
    /// that is read-only or a link is written in place, as is one somebody holds open for longer than
    /// <see cref="RenameWait"/>: that fails, or not, as it did before.
    /// </summary>
    public static void Replace(string target, Action<string> writePart)
    {
        var part = PartOf(target);
        try
        {
            writePart(part);
            Into(part, target);
        }
        finally { TryDelete(part); }
    }

    /// <summary>The finished <paramref name="part"/> takes the place of <paramref name="target"/>.</summary>
    public static void Into(string part, string target)
    {
        // its final write time first: moved later, it would change under a VI LabVIEW has loaded by then
        StaleLoads.SettlePart(target, part);
        var info = new System.IO.FileInfo(target);
        if (!info.Exists || (info.Attributes & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint)) == 0)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                try { IoFile.Move(part, target, overwrite: true); return; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && IoFile.Exists(part))
                {
                    if (clock.Elapsed >= RenameWait) break;
                    Thread.Sleep(25);
                }
            }
        }
        IoFile.Copy(part, target, overwrite: true);
    }

    public static void TryDelete(string part)
    {
        try { IoFile.Delete(part); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
