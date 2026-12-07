namespace LabVIEWMcp.Infra;

/// <summary>
/// The installation folder of the LabVIEW in use - the one <see cref="LabViewContext"/> chooses
/// (the settings file's pin, the running LabVIEW, the one last seen running, the newest
/// installed). What a file under vi.lib is looked up in when it has to be the one that LabVIEW
/// loads (Caraya's assert, an XNode, Actor Framework's Message class).
///
/// Until 2026-12-07 (issue #178) this yielded EVERY running instance and then the newest
/// installed one, and callers took the first root holding their file - so a file missing in the
/// LabVIEW in use was found in another installation, in silence. It yields one root now.
/// </summary>
internal static class LabViewRoots
{
    internal static IEnumerable<string> InUse()
    {
        string? root;
        try { root = LabViewContext.Resolve().Root; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            yield break;
        }
        if (root is not null) yield return root;
    }
}
