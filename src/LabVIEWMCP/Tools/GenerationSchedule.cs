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
///   - one of the two is a CLASS MEMBER and the other is not, or either member needs LabVIEW
///     before the batch ends (<see cref="LabviewLast"/>): a member adds itself to its `.lvclass`,
///     and LabVIEW loading that class for another entry meanwhile loads it without the new member,
///     or loads a sibling half written.
/// Two members whose own steps are all FILE work run at once (2026-12-21): what each needs of
/// LabVIEW - the execution state, the diagram's rendered size - waits for the end of the batch,
/// when every member file is final (<see cref="LabviewLast"/>, BulkTools). Five methods of one
/// class took 12-15 s one after another (docs/cold-build-atm-pc-oo-19.md §6).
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

    /// <summary>
    /// Set for an entry whose LabVIEW steps are left to the end of the batch: the convert step then
    /// answers `execStateDeferred` instead of reading the execution state, and the diagram's size
    /// is not rendered. BulkTools reads both once every entry has ended.
    /// </summary>
    internal static readonly AsyncLocal<bool> LabviewDeferred = new();

    /// <summary>For each entry the indexes of the earlier entries it waits for.</summary>
    internal static IReadOnlyList<IReadOnlyList<int>> Of(IReadOnlyList<(string Vi, string Text)> entries,
                                                         bool controlStyle = false)
    {
        var texts = entries.Select(e => Decoded(e.Text)).ToList();
        var member = entries.Select((e, i) => IsClassMember(e.Vi, texts[i])).ToList();
        var last = LabviewLast(entries, controlStyle);
        var waits = new List<IReadOnlyList<int>>();
        for (var i = 0; i < entries.Count; i++)
        {
            var mine = new List<int>();
            for (var j = 0; j < i; j++)
                if ((member[i] || member[j]) && !(last[i] && last[j])
                    || entries[i].Vi.Equals(entries[j].Vi, StringComparison.OrdinalIgnoreCase)
                    || Names(texts[i], entries[j].Vi) || Names(texts[j], entries[i].Vi))
                    mine.Add(j);
            waits.Add(mine);
        }
        return waits;
    }

    /// <summary>
    /// The class members whose LabVIEW work can wait for the end of the batch: every other step of
    /// theirs is FILE work - composing, the pane pattern, the panel and diagram layout, the pane
    /// measurement, the composer's icon. Not a member that asks for something only LabVIEW places:
    /// a ctl= Replace, a control style, NI Vision's Image Display, an XNode.
    /// </summary>
    internal static IReadOnlyList<bool> LabviewLast(IReadOnlyList<(string Vi, string Text)> entries,
                                                    bool controlStyle = false)
    {
        var texts = entries.Select(e => Decoded(e.Text)).ToList();
        return [.. entries.Select((e, i) => !controlStyle && IsClassMember(e.Vi, texts[i])
                                             && !NeedsLabviewEarly().IsMatch(texts[i]))];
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
    [GeneratedRegex(@"\sctl\s*=|Image Display|\.xnode\b", RegexOptions.IgnoreCase)]
    private static partial Regex NeedsLabviewEarly();
    [GeneratedRegex("<VI\\b[^>]*?\\b_name=\"([^\"]*)\"")] private static partial Regex ViName();
}
