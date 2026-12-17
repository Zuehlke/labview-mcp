using System.Net;
using System.Text.RegularExpressions;
using LabVIEWMcp.Infra;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Which entries of an lvai_generate_vis batch may run at once, and the run itself. An entry waits
/// for an EARLIER one when
///   - one of the two AIXMLs names the other's VI (a Call resolves its callee by FILE, so a caller
///     composed beside its callee would link a half-written or an old one),
///   - both write the same VI or read the same AIXML, or
///   - one of the two is a CLASS MEMBER: it adds itself to its `.lvclass`, and LabVIEW reading that
///     class for another entry meanwhile loads it without the new member - so a member runs alone.
/// A name counts wherever it stands in the document, a comment included: too much waiting costs
/// seconds, too little a broken link.
/// </summary>
internal static partial class GenerationSchedule
{
    /// <summary>As many as there are Python workers to compose them (PythonWorkers).</summary>
    internal const int MaxAtOnce = 8;

    /// <summary>The AIXML's text, or "" where it cannot be read - the entry then fails by itself.</summary>
    internal static string TextOf(string aixmlPath)
    {
        try { return File.ReadAllText(aixmlPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>For each entry the indexes of the earlier entries it waits for.</summary>
    internal static IReadOnlyList<IReadOnlyList<int>> Of(IReadOnlyList<(string Vi, string Text)> entries)
    {
        var texts = entries.Select(e => Decoded(e.Text)).ToList();
        var member = entries.Select((e, i) => IsClassMember(e.Vi, texts[i])).ToList();
        var waits = new List<IReadOnlyList<int>>();
        for (var i = 0; i < entries.Count; i++)
        {
            var mine = new List<int>();
            for (var j = 0; j < i; j++)
                if (member[i] || member[j]
                    || entries[i].Vi.Equals(entries[j].Vi, StringComparison.OrdinalIgnoreCase)
                    || Names(texts[i], entries[j].Vi) || Names(texts[j], entries[i].Vi))
                    mine.Add(j);
            waits.Add(mine);
        }
        return waits;
    }

    private static bool Names(string text, string viPath) =>
        text.Contains(Path.GetFileName(viPath), StringComparison.OrdinalIgnoreCase);

    /// <summary>The text as names are spelled in a path: XML entities and AIXML's `\2C` escapes undone.</summary>
    private static string Decoded(string text) =>
        Escape().Replace(WebUtility.HtmlDecode(text), m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());

    private static bool IsClassMember(string viPath, string text)
    {
        if (ViName().Match(text) is { Success: true } name
            && name.Groups[1].Value.Contains(".lvclass", StringComparison.OrdinalIgnoreCase)) return true;
        // a bare _name over an existing member keeps its owner (LibraryMembership)
        try { return File.Exists(viPath) && ViFile.Owners(viPath) is { Count: > 0 } o
                     && o[^1].EndsWith(".lvclass", StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
                                      or ArgumentException or IndexOutOfRangeException) { return false; }
    }

    /// <summary>
    /// Run every entry once those it waits for have ended - however they ended: an entry that failed
    /// does not stop the batch. Returns when all have ended, with the first exception if one threw.
    /// </summary>
    internal static async Task RunAsync(IReadOnlyList<IReadOnlyList<int>> waits, Func<int, Task> run, CancellationToken ct)
    {
        using var slots = new SemaphoreSlim(MaxAtOnce);
        var tasks = new Task[waits.Count];
        for (var i = 0; i < waits.Count; i++)
        {
            var (index, before) = (i, waits[i].Select(j => tasks[j]).ToArray());
            tasks[i] = Task.Run(async () =>
            {
                await Task.WhenAll(before).ContinueWith(_ => { }, TaskScheduler.Default);
                await slots.WaitAsync(ct);
                try { await run(index); }
                finally { slots.Release(); }
            }, CancellationToken.None);
        }
        await Task.WhenAll(tasks);
    }

    [GeneratedRegex(@"\\([0-9A-Fa-f]{2})")] private static partial Regex Escape();
    [GeneratedRegex("<VI\\b[^>]*?\\b_name=\"([^\"]*)\"")] private static partial Regex ViName();
}
