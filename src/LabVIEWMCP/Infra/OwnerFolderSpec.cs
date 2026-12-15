// ============================================================================================
// OwnerFolderSpec.cs - how a `folder` argument names a virtual folder of a .lvclass / .lvlib:
// a bare NAME, unique in the owner, or a PATH from the owner's root ("Public API/Requests").
// ============================================================================================
namespace LabVIEWMcp.Infra;

/// <summary>
/// One rule for every tool that takes a virtual folder of a class or library.
///
/// A BARE NAME is found anywhere in the owner and must be UNIQUE. A DQMH library has `Requests`
/// at its root AND under `Public API`, and until the gap report of 2026-12-14 lvai_add_to_library
/// put the item into one of them in silence (NI's helper finds a folder by name, and the check
/// read back only the folder's name), while lvai_move_to_folder refused the same name as
/// ambiguous. Both refuse it now, and a PATH says which one is meant.
///
/// A PATH is walked from the owner's root, segment by segment, `/` between them (a backslash is
/// read as `/`; one leading `/` names the root, so "/Requests" is the root's own), compared ignoring case as LabVIEW's own folder lookup does. On the file route a
/// missing level is created where the tool creates folders; NI's helper finds a folder only by
/// NAME, so the LabVIEW route takes a path only when it names an existing folder whose name is
/// unique in the owner (<see cref="HelperName"/>).
/// </summary>
internal static class OwnerFolderSpec
{
    internal static bool IsPath(string folder) => folder.Contains('/') || folder.Contains('\\');

    /// <summary>The segments of <paramref name="folder"/>; null when one is empty or carries blanks
    /// at its ends or a line break.</summary>
    internal static IReadOnlyList<string>? Segments(string folder)
    {
        // one leading `/` names the root: "/Requests" is the root's own folder of a name a nested
        // folder shares, which a bare "Requests" cannot single out
        var f = folder.Replace('\\', '/');
        if (f.StartsWith('/')) f = f[1..];
        var parts = f.Split('/');
        foreach (var p in parts)
            if (p.Length == 0 || p != p.Trim() || p.Contains('\n') || p.Contains('\r')) return null;
        return parts;
    }

    /// <summary>The folder as one path with `/` between the segments.</summary>
    internal static string Normalize(string folder) => string.Join("/", Segments(folder) ?? [folder]);

    /// <summary>
    /// A path as the tools carry it on: segments joined by `/`, and a folder in the ROOT written
    /// "/Name" - so it stays a path and is never read back as a bare name another folder shares.
    /// </summary>
    internal static string Canonical(string path)
    {
        var normal = Normalize(path);
        return normal.Contains('/') ? normal : "/" + normal;
    }

    /// <summary>The canonical path of an existing folder.</summary>
    internal static string Canonical(OwnerFolder folder) => Canonical(folder.Path);

    /// <summary>The last segment: the folder's own name.</summary>
    internal static string Leaf(string folder) => (Segments(folder) ?? [folder])[^1];

    /// <summary>The owner's folders <paramref name="folder"/> names: by full path, or by name.</summary>
    internal static IReadOnlyList<OwnerFolder> Matches(OwnerFile owner, string folder) =>
        IsPath(folder)
            ? [.. owner.Folders.Where(f => string.Equals(f.Path, Normalize(folder), StringComparison.OrdinalIgnoreCase))]
            : [.. owner.Folders.Where(f => string.Equals(f.Name, folder, StringComparison.OrdinalIgnoreCase))];

    /// <summary>Whether <paramref name="item"/> sits directly in the folder <paramref name="folder"/> names.</summary>
    internal static bool Holds(OwnerItem item, string folder)
    {
        if (item.ParentType != "Folder" || item.Folders.Count == 0) return false;
        return IsPath(folder)
            ? string.Equals(string.Join("/", item.Folders), Normalize(folder), StringComparison.OrdinalIgnoreCase)
            : string.Equals(item.Folders[^1], folder, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The name NI's helper can find the folder by: its leaf, when the folder exists and no other
    /// folder of the owner shares that name. Null when the LabVIEW route cannot honour it.
    /// </summary>
    internal static string? HelperName(OwnerFile owner, string folder)
    {
        if (Matches(owner, folder).Count != 1) return null;
        var leaf = Leaf(folder);
        return owner.Folders.Count(f => string.Equals(f.Name, leaf, StringComparison.OrdinalIgnoreCase)) == 1
            ? leaf : null;
    }

    /// <summary>The owner's folder paths, for an answer that lists them.</summary>
    internal static IReadOnlyList<string> Paths(OwnerFile owner) => [.. owner.Folders.Select(f => f.Path)];
}
