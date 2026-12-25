using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace LabVIEWMcp.Infra;

/// <summary>
/// A CLASS METHOD COMPOSED IN ONE PASS is listed in its class.
///
/// An AIXML document named <c>Root Actor.lvclass\3AAdd One.vi</c> with <c>ref{UDClassInst}</c>
/// terminals (classes named after <c>&lt;/VI&gt;</c>), <c>connection="dynamic"</c>, an Unbundle and
/// Bundle of the private data, a call of a sibling method and a <c>Call Parent Class Method</c> is
/// composed by pylabview as the member it names - LIBN and all. What it cannot do is make the
/// CLASS list it: the VI read `execState 0`, "This VI claims to be part of a library, but that
/// library does not claim to own this VI", and nothing else. One <c>&lt;Item&gt;</c> in the
/// <c>.lvclass</c> was the whole difference, measured 2026-11-29: the method and an override of it
/// in a child class read 1, a caller of the parent's method on a child object returned Count 1 and
/// Extra 1 (dispatch to the override, which called the parent), and LabVIEW's next save of the class
/// kept the hand-written item and filled in its properties. An Actor Framework build (request of
/// 2026-11-28) needed five agent passes per actor through the stand-in-and-retype route.
///
/// WE WRITE THE CLASS FILE, so the class must not be held by a project LabVIEW will save - the
/// answer says so; a project still holding the class shows as the same "does not claim" error.
/// </summary>
internal static class ClassMemberListing
{
    internal sealed record Result(string Action, string? ClassPath, string? Note, string? Scope = null)
    {
        internal JsonObject Fact() => new()
        {
            ["action"] = Action,
            ["classPath"] = ClassPath,
            ["note"] = Note,
            // an override listed with the scope of the method it overrides
            ["scope"] = Scope,
        };
    }

    /// <summary>How many folders above the VI the class file is looked for.</summary>
    private const int LevelsUp = 3;

    /// <summary>
    /// Lists <paramref name="viPath"/> in the class its own LIBN names, when that class is a file
    /// near it and does not list it yet. Null when the VI belongs to no class.
    /// With <paramref name="write"/> false nothing is written: a VI its class does not list
    /// answers `notListed` (the stub retry of lvai_generate_contract_stubs, issue #214).
    /// A class file that cannot be written - read-only, locked - answers `classNotWritable`
    /// instead of throwing (issue #214: the exception reached the client as badArguments).
    /// </summary>
    internal static Result? Ensure(string viPath, bool write = true)
    {
        // ONE WRITER AT A TIME: members of one class compose at once in an lvai_generate_vis batch
        // (GenerationSchedule), and two read-then-write passes over the same .lvclass would each
        // keep only their own new <Item>
        lock (Gate) return EnsureUnlocked(viPath, write);
    }

    private static readonly object Gate = new();

    private static Result? EnsureUnlocked(string viPath, bool write)
    {
        IReadOnlyList<string> owners;
        try { owners = ViFile.Owners(viPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
                                       or ArgumentException or IndexOutOfRangeException) { return null; }
        if (owners.Count == 0 || !owners[^1].EndsWith(".lvclass", StringComparison.OrdinalIgnoreCase))
            return null;

        var vi = Path.GetFullPath(viPath);
        if (FindClass(vi, owners[^1]) is not { } classPath)
            return new Result("classNotFound", null,
                $"The VI names '{string.Join(":", owners)}' as its owner, and no {owners[^1]} sits in " +
                $"its folder or the {LevelsUp} above it - so nothing lists it and it stays broken. " +
                "Compose it into the class's folder (or below it).");

        XDocument doc;
        try { doc = XmlFile.Load(classPath, LoadOptions.PreserveWhitespace); }
        catch (Exception e) when (e is IOException or System.Xml.XmlException or UnauthorizedAccessException)
        {
            return new Result("classUnreadable", classPath, e.Message);
        }
        if (doc.Root is not { } root || root.Name.LocalName != "LVClass")
            return new Result("classUnreadable", classPath, "The file is not a <LVClass> document.");

        var listed = root.Descendants("Item")
            .Where(i => (string?)i.Attribute("Type") == "VI")
            .Select(i => LvClass.MemberPath(classPath, (string?)i.Attribute("URL") ?? ""))
            .Any(p => p is not null && string.Equals(Path.GetFullPath(p), vi, StringComparison.OrdinalIgnoreCase));
        if (listed) return new Result("alreadyListed", classPath, null);
        if (!write)
            return new Result("notListed", classPath,
                $"{Path.GetFileName(classPath)} does not list {Path.GetFileName(vi)}, so the VI reads " +
                "'library does not claim to own this VI'.");

        // AN OVERRIDE CARRIES ITS PARENT'S SCOPE. Listed with none it is public, and LabVIEW loads it broken
        // beside a protected or community parent method (2026-12-25, docs/cold-build-oo-station.md)
        var name = Path.GetFileName(vi);
        var inherited = ClassLineage.InheritedScope(classPath, name) is { } s and (3 or 4) ? s : (int?)null;

        // LabVIEW's own byte style kept - BOM and line endings (LvTextFile)
        try
        {
            // a call that edits this class may run beside the composing one (OwnerTurn); what was
            // read above is looked at again under the turn only for the text, which it appends to
            using var turn = OwnerTurn.Hold(classPath);
            var (text, style) = LvTextFile.Read(classPath);
            var close = text.LastIndexOf("</LVClass>", StringComparison.Ordinal);
            if (close < 0) return new Result("classUnreadable", classPath, "No </LVClass> closing tag.");
            var item = $"\t<Item Name=\"{Escape(Path.GetFileName(vi))}\" Type=\"VI\" URL=\"{Escape(Url(classPath, vi))}\"/>{style.Newline}";
            var listing = text[..close] + item + text[close..];
            if (inherited is { } scope) listing = OwnerXmlEdit.SetScope(listing, [name], scope, classMembers: true);
            LvTextFile.Write(classPath, listing, style);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
        {
            return new Result("classNotWritable", classPath,
                $"The class file could not be written, so it does not list the VI: {e.Message}");
        }
        return new Result("listed", classPath,
            "The composed method was listed in its class (one <Item> written into the .lvclass). " +
            "Write it with no project holding the class open: LabVIEW's next save of a class it " +
            "holds would drop the entry, and the VI then reads 'library does not claim to own this VI'.",
            inherited switch { 3 => "protected", 4 => "community", _ => null });
    }

    /// <summary>The member URL LabVIEW writes: relative to the .lvclass taken as a FOLDER.</summary>
    internal static string Url(string classPath, string viPath)
    {
        var relative = Path.GetRelativePath(Path.GetDirectoryName(Path.GetFullPath(classPath))!,
                                            Path.GetFullPath(viPath));
        return "../" + relative.Replace('\\', '/');
    }

    internal static string? FindClass(string vi, string classFile)
    {
        var dir = Path.GetDirectoryName(vi);
        for (var level = 0; dir is not null && level <= LevelsUp; level++, dir = Path.GetDirectoryName(dir))
        {
            var candidate = Path.Combine(dir, classFile);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static string Escape(string s) => s
        .Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal)
        .Replace(">", "&gt;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal);
}
