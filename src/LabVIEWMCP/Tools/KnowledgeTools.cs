using System.Collections.Concurrent;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using LabVIEWMcp.Infra;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Tools;

/// <summary>
/// Serves the AIXML format reference that lives in docs/aixml-reference.md.
///
/// Why this is a tool and not just a file in the repo: a reference nobody reads prevents no
/// mistakes. AIXML has no published schema, and its two nastiest traps fail SILENTLY at
/// authoring time - a `uid.terminal` string names a net rather than pointing at an element,
/// and terminal names are unguessable ("x &gt; y?" has spaces, "x+y" does not). Any client
/// generating AIXML without those rules will produce plausible, wrong XML.
///
/// The document is embedded from docs/, so there is exactly one copy. Editing the markdown
/// and rebuilding updates what the server serves; there is nothing to keep in sync.
/// </summary>
[McpServerToolType]
[McpServerResourceType]
internal sealed class KnowledgeTools
{
    private const string ResourceName = "aixml-reference.md";
    private const string DqmhResourceName = "dqmh-patterns.md";
    private const string LvprojResourceName = "lvproj-structure.md";
    private const string LvlibResourceName = "lvlib-lvclass-structure.md";
    private const string ViServerResourceName = "vi-server-reference.md";
    private const string MethodsResourceName = "vi-server-methods.tsv";
    private const string PropertiesResourceName = "vi-server-properties.tsv";
    private const string SubObjectsResourceName = "vi-server-subobjects.tsv";

    /// <summary>
    /// Rows returned when a query matches more than this. A deliberate cap: the two
    /// catalogues are 400 kB together, and the whole point of a query tool is that the
    /// caller never receives the file. Truncation is always reported, never silent.
    /// </summary>
    private const int DefaultLimit = 40;
    private const int MaxLimit = 400;

    /// <summary>The handful of rules that stop a first attempt from being silently wrong.</summary>
    private const string Essentials = """
        AIXML essentials (full detail: call this tool with a section, or 'all')

        1. NETS, NOT POINTERS. A `uid.terminal` string names a *net* (a wire). Every element
           lists which net each of its terminals sits on - inputs for input terminals,
           outputs for outputs. Two terminals are wired iff they name the same net. Fan-out
           = repeat the net string. `inputs` does NOT point at the source element, and an
           element may legitimately name a net after its own uid.
        2. LOOK UP TERMINAL NAMES. They are literal LabVIEW labels: `Increment` -> `x+1`,
           `Greater?` -> `x > y?` (with spaces), `Select` -> `s? t\3Af`, `Or` -> `x .or. y?`.
           Export a VI that already uses the node and copy the string.
        3. ESCAPES. `\3A` = colon, `\2C` = comma, `\0A`/`\0D` = newline - because `:` and `,`
           separate entries in inputs/outputs. XML entities apply on top.
        4. NO LAYOUT. There is no coordinate attribute anywhere. Position, size and diagram
           cleanup cannot be expressed. Keep FreeLabel comments to a few words or they cover
           wires; put prose in the VI `description`.
        5. A `Call` RESOLVES BY NAME, never by path: a VI of the installation by its file name, a
           library or class member by its qualified name, the project's own VI by file name with
           `projectPath` on the generating call - nothing has to be open.
        6. GENERATE WITH lvai_generate_vi (several: lvai_generate_vis). It checks the document
           first, and its messages are specific.
        """;

    /// <summary>
    /// Past this, a section is big enough that a client spills it to a file - and a file holding
    /// one JSON string is not greppable, so the caller cannot find the paragraph they came for.
    /// Measured: section 8 is 54 kB, and a VI-generator run failed to find a subsection that had
    /// been added to it that same day, then re-derived the fact by exporting a VI.
    /// </summary>
    /// <summary>
    /// The most one answer may carry. Past this a client spills the whole thing to a file, and a
    /// file holding one JSON string is not greppable - so the content becomes unreachable rather
    /// than merely long. Measured 2026-09-07: section 8 of the AIXML reference is 89 521
    /// characters and could not be read at all.
    ///
    /// This replaced an 8 000-character threshold that only APPENDED ADVICE - "call again with
    /// node= instead" - to an answer that had already overrun the limit, so the advice arrived
    /// inside the thing it was warning about. Only three sections of one document are over it
    /// (8, 9 and 10 of the AIXML reference, all with subsections to index); no other served
    /// document has a section anywhere near it.
    /// </summary>
    private const int MaxServeChars = 20_000;

    /// <summary>Past this many hits a lookup is answered with headings, not with passages.</summary>
    private const int FloodThreshold = 25;
    private const int FloodSample = 8;

    /// <summary>
    /// How many terms one call may look up. A cap rather than unbounded fan-in: past this the
    /// answer is no longer a focused lookup, and the caller wants a section.
    /// </summary>
    private const int MaxTerms = 40;

    /// <summary>
    /// How each document names itself in a lookup answer. A miss has to say WHICH document did
    /// not mention the term, or "Nothing mentions X" reads as "this is undocumented anywhere".
    /// </summary>
    private const string AixmlLabel = "the AIXML reference";

    private static string LabelFor(string resourceName) => resourceName switch
    {
        ResourceName => AixmlLabel,
        DqmhResourceName => "the DQMH reference",
        LvprojResourceName => "the .lvproj reference",
        LvlibResourceName => "the .lvlib/.lvclass reference",
        ViServerResourceName => "the VI Server guide",
        _ => $"'{resourceName}'",
    };

    /// <summary>
    /// Every document this class serves is an EMBEDDED RESOURCE, so it cannot change while the
    /// process lives - a rebuild replaces the exe and restarts the server. That makes caching
    /// for the process lifetime correct with no invalidation to get wrong, unlike the example
    /// index, which reads from disk and therefore needs an explicit refresh.
    ///
    /// This matters more than it looks. Before the cache, EVERY reference call re-read its
    /// resource out of the assembly and re-split it: 144 kB for the AIXML document, and 412 kB
    /// for the two VI Server catalogues, which ClassOverview walked line by line on each
    /// unfiltered call.
    /// </summary>
    private static readonly ConcurrentDictionary<string, string> DocumentCache = new(StringComparer.Ordinal);

    private static readonly ConcurrentDictionary<string, List<(string Heading, string Body)>> SectionCache
        = new(StringComparer.Ordinal);

    /// <summary>
    /// The per-document line index a lookup needs. Keyed by document REFERENCE, which works
    /// because <see cref="Load"/> hands back the same cached instance every time - so the real
    /// callers share one index while a test passing an ad-hoc string simply builds its own.
    /// </summary>
    private static readonly ConditionalWeakTable<string, DocumentIndex> IndexCache = new();

    private static string? _classOverview;

    /// <summary>
    /// Fence extents, owning heading, table-header row, paragraph extents and table ends for
    /// every line of a document. Building this is the expensive half of a lookup, and it is
    /// identical for every term - which is the whole reason a batched lookup beats N single ones
    /// on more than round trips. -1 means "not that kind of line".
    /// </summary>
    private sealed record DocumentIndex(
        string[] Lines, int[] FenceStart, int[] FenceEnd, string[] Heading, int[] Header,
        int[] ParaStart, int[] ParaEnd, int[] TableEnd);

    /// <summary>
    /// One passage of a lookup answer, with the document lines it shows. The LINES are the
    /// identity: two passages are the same when they show the same text, and a passage whose
    /// lines were all printed already - by a bigger passage of the same term, or by an earlier
    /// term of a batch - is redundant even though its text differs by a context paragraph.
    /// </summary>
    private sealed record Passage(string Text, HashSet<int> Lines, string Heading);

    /// <summary>
    /// The most lines of one prose paragraph a passage carries. The document is hard-wrapped at
    /// about 100 columns, so a hit used to return ONE wrapped line - half a sentence, measured on
    /// `node='For Loop'`: "the chain across iterations. **A plain output tunnel on a `For Loop`
    /// INDEXES by default**, so an". A longer paragraph is windowed around the hit and marked
    /// with an ellipsis rather than returned whole, because some paragraphs here run to twenty
    /// lines and a broad term hits dozens of them - measured 2026-10-05, eight lines made
    /// `node='waveform'` 14 226 characters against 2 143 before, for 25 mentions.
    /// </summary>
    private const int MaxProseLines = 5;

    /// <summary>
    /// How much of the paragraph after a code block comes with it. Longer than a prose window,
    /// because that paragraph is where this document says what the example MEANS - the sentence
    /// issue #74 needed sat in the first two lines after NI's For Loop export.
    /// </summary>
    private const int MaxFollowOnLines = 6;

    /// <summary>
    /// How much of a section's opening prose a hit on its heading brings along. 12 rather than 10
    /// since `### For Loop` opens with a five-line summary of its rules ahead of the `maxin` rule
    /// itself, and 10 cut that rule mid-paragraph.
    /// </summary>
    private const int MaxLeadLines = 12;

    /// <summary>How much of the sentence introducing a code block or a table comes with it.</summary>
    private const int MaxLeadInLines = 4;

    /// <summary>A run of matching table rows past this is split, so one passage stays readable.</summary>
    private const int MaxRowsPerPassage = 8;

    /// <summary>
    /// The most one lookup answer prints before it says "... N more". Kept under
    /// <see cref="MaxServeChars"/> with room for the header and the trailer, because a passage
    /// now carries its context and an answer that overruns the client's limit is spilled to a
    /// file nobody can grep - the failure section 8 had before it was indexed.
    /// </summary>
    private const int MaxAnswerChars = 16_000;

    /// <summary>The smallest share of <see cref="MaxAnswerChars"/> one term of a batch gets.</summary>
    private const int MinTermChars = 600;

    [McpServerTool(Name = "lvai_aixml_reference", ReadOnly = true,
                   Title = "AIXML format reference")]
    [Description("""
        Knowledge: the AIXML format reference (docs/aixml-reference.md) - wiring model, type
        literals, escaping, structures, primitive terminal names, call-target rules. Read it before
        authoring or editing any AIXML; the format has no published schema.
        No arguments: the essential rules plus a section list (start here). node: only the passages
        about that node or term, e.g. node='Build Waveform' - PASS EVERY NODE OF YOUR DIAGRAM IN ONE
        CALL, comma-separated (node='Select,Index Array,Greater?'), so each passage prints once.
        section: one section ('types', 'structures', 'escaping', 'wiring', a number or a title
        fragment); an over-long section returns its subsection index first. section='all': the
        whole document.
        """)]
    public static string AixmlReference(
        [Description("Section number, keyword or title fragment; 'all' for everything; omit for the essentials")]
        string? section = null,
        [Description("Node or term to look up; several comma-separated ('Select,Index Array,Not'). " +
                     "Takes precedence over section")]
        string? node = null,
        [Description("Max passages to return (default 40, max 400)")] int limit = DefaultLimit,
        [Description("Which chunk of an over-long section to return, 1-based. Omit for the " +
                     "subsection index, which is what you want first")]
        int page = 0)
    {
        string document;
        try
        {
            document = Load();
        }
        catch (Exception e)
        {
            return Json.Error(e.GetType().Name,
                $"The embedded AIXML reference could not be read: {e.Message}");
        }

        var sections = Sections(ResourceName);

        if (!string.IsNullOrWhiteSpace(node))
            return LookupMany(document, ParseTerms(node),
                              Math.Clamp(limit <= 0 ? DefaultLimit : limit, 1, MaxLimit), AixmlLabel);

        if (string.IsNullOrWhiteSpace(section))
            return Essentials + Environment.NewLine + Environment.NewLine + Skeletons() + Toc(sections);

        if (section.Trim().Equals("all", StringComparison.OrdinalIgnoreCase))
            return document;

        var match = Find(sections, section.Trim()) ?? FindSubsection(document, section.Trim());
        if (match is null)
            // Falling through to the node lookup rather than just listing the sections: the old
            // "No section matched" plus a list of 15 numbers reads as "that content is not here",
            // which was measured sending a caller off to re-derive a documented fact. If the term
            // appears anywhere, show it.
            return LookupMany(document, ParseTerms(section), DefaultLimit, AixmlLabel);

        return Serve(match, page, AixmlLabel);
    }

    [McpServerResource(Name = "aixml-reference", UriTemplate = "labview://aixml-reference",
                      MimeType = "text/markdown",
                      Title = "AIXML format reference")]
    [Description("How LabVIEW's AIXML block-diagram format is structured, and how to author it.")]
    public static string AixmlReferenceResource() => Load();

    [McpServerTool(Name = "lvai_dqmh_reference", ReadOnly = true,
                   Title = "DQMH module structure reference")]
    [Description("""
        Knowledge: how a DQMH module is built, as seen in AIXML (docs/dqmh-patterns.md) - the fixed
        module VIs, the two-loop Main.vi (inside a case frame, not at the diagram root), the typed
        request/broadcast event clusters, naming conventions, and what cannot be generated. Read it
        before analysing a DQMH project. To CREATE modules and events use the lvai_dqmh_* tools.
        No arguments: a section list. section: that section, or 'all'; a value that is not a
        heading is looked up as a term (comma-separated list allowed).
        """)]
    public static string DqmhReference(
        [Description("Section number or title fragment, 'all', or terms (comma-separated); " +
                     "omit for the section list")]
        string? section = null) => Serve(DqmhResourceName, section);

    [McpServerResource(Name = "dqmh-patterns", UriTemplate = "labview://dqmh-patterns",
                      MimeType = "text/markdown",
                      Title = "DQMH module structure reference")]
    [Description("The structure of a DQMH module as seen through AIXML.")]
    public static string DqmhReferenceResource() => Load(DqmhResourceName);

    [McpServerTool(Name = "lvai_lvproj_reference", ReadOnly = true,
                   Title = "LabVIEW project file (.lvproj) reference")]
    [Description("""
        Knowledge: the grammar of a LabVIEW `.lvproj` (docs/lvproj-structure.md) - item types,
        virtual vs auto-populating folders, `URL` forms, property scopes, build specifications,
        formatting, and a minimal project to write (section 2). Read it before parsing or writing a
        `.lvproj`. Traps it documents: library members are NOT listed in the project (the `.lvlib`
        owns them); to list VIs in a project use lvai_add_vis_to_project.
        No arguments: a section list. section: that section, or 'all'; a value that is not a
        heading is looked up as a term (comma-separated list allowed).
        """)]
    public static string LvprojReference(
        [Description("Section number or title fragment, 'all', or terms (comma-separated); " +
                     "omit for the section list")]
        string? section = null) => Serve(LvprojResourceName, section);

    [McpServerResource(Name = "lvproj-structure", UriTemplate = "labview://lvproj-structure",
                      MimeType = "text/markdown",
                      Title = "LabVIEW project file reference")]
    [Description("How a LabVIEW .lvproj file is structured, and how to generate one.")]
    public static string LvprojReferenceResource() => Load(LvprojResourceName);

    [McpServerTool(Name = "lvai_lvlib_reference", ReadOnly = true,
                   Title = "LabVIEW library and class file (.lvlib/.lvclass) reference")]
    [Description("""
        Knowledge: the grammar of `.lvlib` and `.lvclass` files (docs/lvlib-lvclass-structure.md) -
        item types, where ACCESS SCOPE is recorded and inherited, and how a class names its parent
        (including the encoded parent record). Read it before deciding what is public. A `.lvlib` sets scope on the FOLDER (members inherit it); a
        `.lvclass` records it per member.
        No arguments: a section list. section: that section, or 'all'; a value that is not a
        heading is looked up as a term (comma-separated list allowed).
        """)]
    public static string LvlibReference(
        [Description("Section number or title fragment, 'all', or terms (comma-separated); " +
                     "omit for the section list")]
        string? section = null) => Serve(LvlibResourceName, section);

    [McpServerResource(Name = "lvlib-lvclass-structure",
                      UriTemplate = "labview://lvlib-lvclass-structure",
                      MimeType = "text/markdown",
                      Title = "LabVIEW library and class file reference")]
    [Description("How .lvlib and .lvclass files record membership, access scope and inheritance.")]
    public static string LvlibReferenceResource() => Load(LvlibResourceName);

    [McpServerTool(Name = "lvai_vi_server_reference", ReadOnly = true,
                   Title = "VI Server methods and properties catalogue")]
    [Description("""
        Knowledge: the VI Server catalogue (docs/vi-server-reference.md) - exact Invoke Node and
        Property Node names and terminal names, ~3100 methods and ~6450 properties over 157 classes.
        Use it for every AIXML Invoke or Property Node, and for "a property or action of a LabVIEW
        object" (a VI, control, panel, project). Names cannot be derived elsewhere; a guessed one
        validates and does nothing, and a property name missing its category can kill LabVIEW.
        No arguments: usage plus the class list. query and/or cls: matching rows only - several
        names in one call, comma-separated (query='Callees,Icon,Print'). A row with a `source`
        field was not harvested; a `lvserver.rsc` row is a candidate name, not a validated one.
        A query also answers NESTED fields: a graph's plot, cursor or scale property is written
        on the graph's node as `Plot.Plot Name`, `Y Scale.Range:Maximum` - ask for 'Plot Name'.
        """)]
    public static string ViServerReference(
        [Description("Substring of the method or property name, e.g. 'To HTML'; several " +
                     "comma-separated ('Callees,Icon'), merged and de-duplicated")]
        string? query = null,
        [Description("Class filter, with or without braces: 'LV.VI', '{LV.Application}'")]
        string? cls = null,
        [Description("'methods', 'properties' or 'both' (default)")] string? kind = null,
        [Description("Max rows to return (default 40, max 400)")] int limit = DefaultLimit,
        [Description("Section of the guide document, or 'all'; ignored when query/cls are given")]
        string? section = null)
    {
        var wantMethods = !string.Equals(kind, "properties", StringComparison.OrdinalIgnoreCase);
        var wantProperties = !string.Equals(kind, "methods", StringComparison.OrdinalIgnoreCase);

        // No filter at all: hand back guidance, not 400 kB of data.
        if (string.IsNullOrWhiteSpace(query) && string.IsNullOrWhiteSpace(cls))
            return Serve(ViServerResourceName, section) + Environment.NewLine + Environment.NewLine +
                   ClassOverview();

        string methods, properties;
        try
        {
            methods = Load(MethodsResourceName);
            properties = Load(PropertiesResourceName);
        }
        catch (Exception e)
        {
            return Json.Error(e.GetType().Name,
                $"The embedded VI Server catalogue could not be read: {e.Message}");
        }

        limit = Math.Clamp(limit <= 0 ? DefaultLimit : limit, 1, MaxLimit);
        var sb = new StringBuilder();
        var total = 0;

        if (wantMethods)
        {
            var (rows, count) = Match(methods, query, cls, limit);
            total += count;
            sb.AppendLine($"METHODS  (class → target → parameters → returns; "
                          + "'reference' and 'error in (no error)' are always available)");
            sb.AppendLine(rows.Count == 0 ? "  (no match)" : string.Join(Environment.NewLine, rows));
            if (count > rows.Count)
                sb.AppendLine($"  ... {count - rows.Count} more method rows match; narrow the query or raise limit");
            sb.AppendLine();
        }

        if (wantProperties)
        {
            var (rows, count) = Match(properties, query, cls, limit);
            total += count;
            sb.AppendLine("PROPERTIES  (class → property → access as configured in the source VI, "
                          + "NOT a statement about writability)");
            sb.AppendLine(rows.Count == 0 ? "  (no match)" : string.Join(Environment.NewLine, rows));
            if (count > rows.Count)
                sb.AppendLine($"  ... {count - rows.Count} more property rows match; narrow the query or raise limit");

            // A sub-object's property is listed under the sub-object's class ({LV.Plot} Plot Name)
            // and written on the OWNER's node with the owner's property in front (Plot.Plot Name
            // on {LV.WaveformGraph}) - the join no row says, and the one a model asked for "the
            // plot name" got wrong (2026-11-20). Printed only when a query is given: a class alone
            // would list every label field of every control.
            if (!string.IsNullOrWhiteSpace(query))
            {
                var (nested, nestedCount) = Match(NestedProperties(), query, cls, limit);
                total += nestedCount;
                if (nested.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("NESTED PROPERTIES  (a SUB-OBJECT's property, written on the owner's "
                                  + "node with the dotted name as the field AND the terminal, e.g. "
                                  + "fields=\"write+Active Plot,write+Plot.Plot Name\"; a plot's or "
                                  + "cursor's field acts on the active one, so write Active Plot / "
                                  + "Active Cursor first in the same node. ':' is \\3A in AIXML)");
                    sb.AppendLine(string.Join(Environment.NewLine, nested));
                    if (nestedCount > nested.Count)
                        sb.AppendLine($"  ... {nestedCount - nested.Count} more nested rows match; pass cls or raise limit");
                }
            }
        }

        // A name of several that found nothing was dropped in silence, and one written as LabVIEW's menus
        // write it found nothing at all: 'Reinitialize All To Default' is `Default Vals.Reinit All`, a
        // minute of an agent's greping (Sprinkler build, 2026-12-31)
        var missed = string.IsNullOrWhiteSpace(query) ? []
            : ParseTerms(query).Take(MaxTerms).Where(t =>
                Match(methods, t, cls, 1).Total + Match(properties, t, cls, 1).Total
                + Match(NestedProperties(), t, cls, 1).Total == 0).ToList();
        foreach (var term in missed)
        {
            var close = (wantMethods ? Abbreviated(methods, term, cls) : [])
                .Concat(wantProperties ? Abbreviated(properties, term, cls) : []).ToList();
            if (close.Count == 0 && total == 0) continue;
            total += close.Count;
            sb.AppendLine().AppendLine(close.Count == 0
                ? $"NOTHING MATCHED '{term}'"
                : $"NOTHING IS NAMED '{term}'; the catalogue abbreviates, and these are close:");
            foreach (var row in close.Take(limit)) sb.AppendLine(row);
        }

        if (total == 0)
            return $"Nothing matched query=\"{query}\" cls=\"{cls}\"." + Environment.NewLine +
                   "Method names carry a category prefix in two interchangeable spellings " +
                   "('Print VI To HTML' and 'Print.VI To Printer' both occur and both import), " +
                   "so try a shorter fragment." + Environment.NewLine + Environment.NewLine +
                   ClassOverview();

        return sb.ToString().TrimEnd();
    }

    [McpServerResource(Name = "vi-server-reference", UriTemplate = "labview://vi-server-reference",
                      MimeType = "text/markdown",
                      Title = "VI Server catalogue guide")]
    [Description("How to reach VI Server from a generated VI, and what the two catalogues contain.")]
    public static string ViServerReferenceResource() => Load(ViServerResourceName);

    // ---------- internals ----------

    /// <summary>
    /// Filter a catalogue TSV. Returns the capped rows plus how many matched in total, so the
    /// caller can say what it dropped instead of pretending the list was complete.
    /// </summary>
    private static (List<string> Rows, int Total) Match(string tsv, string? query, string? cls,
                                                       int limit)
    {
        var wantClass = NormalizeClass(cls);
        var queries = string.IsNullOrWhiteSpace(query)
            ? [null]
            : ParseTerms(query).Take(MaxTerms).Cast<string?>().ToList();
        if (queries.Count == 0) queries = [null];

        var rows = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var total = 0;

        // One pass per name, but the row set is shared: 'Icon' and 'Icon.Get Image' overlap
        // heavily, and printing the overlap once is the point of taking a list.
        foreach (var one in queries)
        {
            var result = Collect(tsv, one, wantClass, exact: true, int.MaxValue);

            // A bare 'LV.VI' must mean the VI class, not every class whose name merely contains
            // that text. The catalogue is sorted by class and '}' sorts after every letter, so
            // {LV.VIRefnum} precedes {LV.VI}: a loose match plus the row cap would fill up with
            // near-misses and bury the exact class that was asked for. Substring is the fallback.
            if (result.Total == 0 && wantClass is not null)
                result = Collect(tsv, one, wantClass, exact: false, int.MaxValue);

            foreach (var row in result.Rows)
            {
                if (!seen.Add(row)) continue;
                total++;
                if (rows.Count < limit) rows.Add(row);
            }
        }

        return (rows, total);
    }

    /// <summary>Rows whose name holds an ABBREVIATION of every word of <paramref name="term"/> but the small
    /// ones: `Reinit` of Reinitialize, `Dflt` of Default, `Vals` of Values.</summary>
    internal static List<string> Abbreviated(string tsv, string term, string? cls)
    {
        static string[] Words(string s) => s.Split([' ', '.', ':', '_', '/'], StringSplitOptions.RemoveEmptyEntries);
        static bool Stands(string shorter, string word)
        {
            if (shorter.Length < 3 || char.ToLowerInvariant(shorter[0]) != char.ToLowerInvariant(word[0])) return false;
            var at = 0;
            foreach (var c in word)
                if (at < shorter.Length && char.ToLowerInvariant(shorter[at]) == char.ToLowerInvariant(c)) at++;
            return at == shorter.Length;
        }
        var wanted = Words(term).Where(w => w.Length > 2).ToList();
        if (wanted.Count == 0) return [];
        return Collect(tsv, null, NormalizeClass(cls), exact: true, int.MaxValue).Rows
            .Where(row => row.Split('\t') is { Length: > 1 } cells && Words(cells[1]) is var words
                          && wanted.All(w => words.Any(x => Stands(x, w))))
            .ToList();
    }

    private static (List<string> Rows, int Total) Collect(string tsv, string? query,
                                                         string? wantClass, bool exact, int limit)
    {
        var rows = new List<string>();
        var total = 0;
        var first = true;

        foreach (var line in tsv.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.Length == 0) continue;
            if (first) { first = false; continue; }          // header

            var tab = line.IndexOf('\t');
            if (tab < 0) continue;
            var rowClass = line[..tab];

            if (wantClass is not null &&
                !(exact
                    ? rowClass.Equals(wantClass, StringComparison.OrdinalIgnoreCase)
                    : rowClass.Contains(wantClass.Trim('{', '}'), StringComparison.OrdinalIgnoreCase)))
                continue;

            // The name is the second column; matching the whole line would hit parameter
            // names and return rows whose method has nothing to do with the query.
            var rest = line[(tab + 1)..];
            var tab2 = rest.IndexOf('\t');
            var name = tab2 < 0 ? rest : rest[..tab2];

            if (!string.IsNullOrWhiteSpace(query) &&
                !name.Contains(query, StringComparison.OrdinalIgnoreCase))
                continue;

            total++;
            if (rows.Count < limit) rows.Add("  " + line);
        }
        return (rows, total);
    }

    private static string? _nestedProperties;

    /// <summary>
    /// The catalogue rows of every sub-object, re-keyed to their owners: `{LV.Plot} Plot Name`
    /// becomes `{LV.WaveformGraph} Plot.Plot Name (via {LV.Plot})` for each owner that reaches a
    /// plot (vi-server-subobjects.tsv). Shaped like the catalogue (class, name, ...) so
    /// <see cref="Match"/> filters it the same way. Built once.
    /// </summary>
    internal static string NestedProperties()
    {
        if (_nestedProperties is not null) return _nestedProperties;
        var byClass = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var line in Load(PropertiesResourceName).Replace("\r\n", "\n").Split('\n').Skip(1))
        {
            var f = line.Split('\t');
            if (f.Length < 2) continue;
            if (!byClass.TryGetValue(f[0], out var names)) byClass[f[0]] = names = [];
            if (!names.Contains(f[1])) names.Add(f[1]);
        }
        var subs = new Dictionary<string, List<(string Property, string Object)>>(StringComparer.Ordinal);
        foreach (var line in Load(SubObjectsResourceName).Replace("\r\n", "\n").Split('\n').Skip(1))
        {
            var f = line.Split('\t');
            if (f.Length < 3) continue;
            if (!subs.TryGetValue(f[0], out var list)) subs[f[0]] = list = [];
            list.Add((f[1], f[2]));
        }
        var sb = new StringBuilder("class\tfield\tvia\n");
        void Emit(string owner, string prefix, string obj, int depth)
        {
            if (byClass.TryGetValue(obj, out var props))
                foreach (var p in props)
                    sb.Append(owner).Append('\t').Append(prefix).Append('.').Append(p)
                      .Append("\tvia ").Append(obj).Append('\n');
            // a sub-object's own sub-objects: a scale's name label, `Y Scale.Name Label.Text`
            // (measured running 2026-11-20); two levels are what NI's exports and the runs show
            if (depth < 2 && subs.TryGetValue(obj, out var deeper))
                foreach (var (q, o2) in deeper)
                    Emit(owner, prefix + "." + q, o2, depth + 1);
        }
        foreach (var (owner, list) in subs)
            foreach (var (p, o) in list)
                Emit(owner, p, o, 1);
        return _nestedProperties = sb.ToString();
    }

    /// <summary>Accept 'LV.VI', '{LV.VI}' and 'lv.vi' alike; null when no filter was given.</summary>
    private static string? NormalizeClass(string? cls)
    {
        if (string.IsNullOrWhiteSpace(cls)) return null;
        var t = cls.Trim();
        if (!t.StartsWith('{')) t = "{" + t;
        if (!t.EndsWith('}')) t += "}";
        return t;
    }

    /// <summary>
    /// The classes that carry the most entries — enough to aim a second query. Computed once:
    /// it walks both catalogues line by line, 412 kB, and the answer cannot change at run time.
    /// </summary>
    private static string ClassOverview()
    {
        if (_classOverview is not null) return _classOverview;
        try
        {
            // Only a success is remembered. A failure here means an embedded resource is missing,
            // which is permanent - but caching the apology would hide it from a later reader.
            return _classOverview = BuildClassOverview();
        }
        catch (Exception e)
        {
            return $"(class overview unavailable: {e.Message})";
        }
    }

    private static string BuildClassOverview()
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var resource in new[] { MethodsResourceName, PropertiesResourceName })
            foreach (var line in Load(resource).Replace("\r\n", "\n").Split('\n'))
            {
                var tab = line.IndexOf('\t');
                if (tab <= 0 || line.StartsWith("class\t", StringComparison.Ordinal)) continue;
                var key = line[..tab];
                counts[key] = counts.GetValueOrDefault(key) + 1;
            }

        var sb = new StringBuilder($"Classes: {counts.Count}. The largest, by entry count:");
        sb.AppendLine();
        foreach (var (name, n) in counts.OrderByDescending(p => p.Value).Take(15))
            sb.AppendLine($"  {name}  ({n})");
        sb.Append("Pass any of these as cls, e.g. cls='LV.VI'.");
        return sb.ToString();
    }

    /// <summary>Shared section-serving used by every document tool.</summary>
    private static string Serve(string resourceName, string? section)
    {
        string document;
        try
        {
            document = Load(resourceName);
        }
        catch (Exception e)
        {
            return Json.Error(e.GetType().Name,
                $"The embedded document '{resourceName}' could not be read: {e.Message}");
        }

        var sections = Sections(resourceName);

        if (string.IsNullOrWhiteSpace(section)) return Toc(sections);
        if (section.Trim().Equals("all", StringComparison.OrdinalIgnoreCase)) return document;

        // Same fallback the AIXML tool has had: "No section matched" plus a list of headings
        // reads as "that content is not here", and it was measured sending a caller off to
        // re-derive a fact the document carried. If the term appears anywhere, show the passages
        // - and accept a comma-separated list, so several terms cost one call.
        var match = Find(sections, section.Trim()) ?? FindSubsection(document, section.Trim());
        return match is null
            ? LookupMany(document, ParseTerms(section), DefaultLimit, LabelFor(resourceName))
            : Serve(match, page: 0, LabelFor(resourceName));
    }

    /// <summary>
    /// One matched section, chunked when it is too big to survive the round trip.
    ///
    /// SECTION 8 OF THE AIXML REFERENCE COULD NOT BE READ AT ALL. Measured 2026-09-07: it is
    /// 89 521 characters, which overruns the client's tool-output limit, so the whole answer was
    /// spilled to a file - and a file holding one JSON string is not greppable, which cost the
    /// caller two extra <c>grep</c> calls to find one paragraph. It is also the section the
    /// document's own multi-terminal rule points at, so the failure lands on a reader who was
    /// told to go there.
    ///
    /// The old behaviour was to return it whole with a note suggesting <c>node=</c> instead. That
    /// note was right and useless: by the time it is read, the answer has already blown the limit.
    ///
    /// So an over-long section is answered with its SUBSECTION INDEX plus its own preamble - the
    /// <c>###</c> headings with their sizes, each of which <see cref="FindSubsection"/> can
    /// already serve by title. That turns one unreadable answer into a two-call lookup with no
    /// content unreachable. A section with no subsections to index falls back to
    /// <c>page=</c> chunks, and an explicit <c>page</c> always gets the raw chunk.
    /// </summary>
    private static string Serve(string match, int page, string documentLabel)
    {
        if (match.Length <= MaxServeChars && page <= 0) return match;

        var lines = match.Replace("\r\n", "\n").Split('\n');
        var subs = new List<(string Title, int Start, int End)>();
        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].StartsWith("### ", StringComparison.Ordinal)) continue;
            if (subs.Count > 0) subs[^1] = (subs[^1].Title, subs[^1].Start, i);
            subs.Add((lines[i][4..].Trim(), i, lines.Length));
        }

        var pages = (match.Length + MaxServeChars - 1) / MaxServeChars;

        // An index is only an answer if it can actually aim the next call. Two subsections in a
        // 90 kB section would leave both over the limit, so that falls through to chunks.
        if (page <= 0 && subs.Count >= 3)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"[{match.Length / 1024} kB - too large to return whole, so this is its " +
                          "index. Ask for one subsection by title with section='<title>', or for " +
                          $"a raw chunk with page=1..{pages}. If you came for one node, " +
                          "node='<name>' is better than either - and name every node you need in " +
                          "that one call, comma-separated: it returns just the passages that " +
                          "mention them, which is searchable where this is not.]");
            sb.AppendLine();
            sb.AppendLine(string.Join(Environment.NewLine, lines[..subs[0].Start]).TrimEnd());
            sb.AppendLine();
            sb.AppendLine("Subsections (pass one as `section`):");
            foreach (var (title, start, end) in subs)
            {
                var size = lines[start..end].Sum(l => l.Length + 1);
                sb.AppendLine($"  {title}   ({size / 1024} kB)");
            }
            return sb.ToString().TrimEnd();
        }

        var wanted = Math.Clamp(page <= 0 ? 1 : page, 1, pages);
        var from = (wanted - 1) * MaxServeChars;

        // Cut on a line boundary: a chunk that ends mid-row of a terminal-name table is worse
        // than a slightly uneven one, because the row is the unit a caller came for.
        var take = Math.Min(MaxServeChars, match.Length - from);
        var end2 = from + take;
        if (end2 < match.Length)
        {
            var nl = match.LastIndexOf('\n', end2 - 1, take);
            if (nl > from) end2 = nl + 1;
        }

        return $"[{documentLabel}, chunk {wanted} of {pages} ({match.Length / 1024} kB total). " +
               $"Next: page={Math.Min(wanted + 1, pages)}.]" + Environment.NewLine +
               Environment.NewLine + match[from..end2].TrimEnd();
    }

    /// <summary>
    /// The embedded document, read once per process. A failing read is NOT cached - GetOrAdd
    /// lets the exception through - so a missing resource keeps reporting itself rather than
    /// being remembered as an empty document.
    /// </summary>
    internal static string Load(string resourceName = ResourceName)
        => DocumentCache.GetOrAdd(resourceName, ReadResource);

    /// <summary>The level-2 sections of an embedded document, split once per process.</summary>
    internal static List<(string Heading, string Body)> Sections(string resourceName)
        => SectionCache.GetOrAdd(resourceName, static name => Split(Load(name)));

    private static string ReadResource(string resourceName)
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException(
                $"Embedded resource '{resourceName}' is missing. Available: " +
                string.Join(", ", assembly.GetManifestResourceNames()));
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>Split on level-2 headings, keeping each heading with its body.</summary>
    internal static List<(string Heading, string Body)> Split(string document)
    {
        var result = new List<(string, string)>();
        var lines = document.Replace("\r\n", "\n").Split('\n');
        var heading = "(preamble)";
        var body = new StringBuilder();

        foreach (var line in lines)
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                if (body.Length > 0) result.Add((heading, body.ToString().TrimEnd()));
                heading = line[3..].Trim();
                body.Clear();
                body.AppendLine(line);
            }
            else
            {
                body.AppendLine(line);
            }
        }
        if (body.Length > 0) result.Add((heading, body.ToString().TrimEnd()));
        return result;
    }

    /// <summary>
    /// Resolve a section by number, title fragment, or one of a few convenience keywords
    /// that describe what someone is actually looking for rather than the heading wording.
    /// </summary>
    internal static string? Find(List<(string Heading, string Body)> sections, string query)
    {
        foreach (var (heading, body) in sections)
            if (heading.StartsWith(query + ".", StringComparison.OrdinalIgnoreCase) ||
                heading.Equals(query, StringComparison.OrdinalIgnoreCase))
                return body;

        var keywords = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["wiring"] = "core model",
            ["nets"] = "core model",
            ["net"] = "core model",
            ["types"] = "type grammar",
            ["type"] = "type grammar",
            ["escaping"] = "escaping",
            ["escapes"] = "escaping",
            ["structures"] = "structures",
            ["loop"] = "structures",
            ["case"] = "structures",
            ["event"] = "structures",
            ["terminals"] = "multi-terminal",
            ["nodes"] = "multi-terminal",
            ["elements"] = "elements",
            ["skeleton"] = "document skeleton",
            ["limits"] = "can and cannot",
            ["errors"] = "known failure",
            ["failures"] = "known failure",
            ["workflow"] = "workflow",
        };
        var needle = keywords.TryGetValue(query, out var mapped) ? mapped : query;

        foreach (var (heading, body) in sections)
            if (heading.Contains(needle, StringComparison.OrdinalIgnoreCase))
                return body;

        return null;
    }

    /// <summary>
    /// A heading with its markdown stripped, for matching only. Headings in this document carry
    /// backticks around node names, and a lookup prints the heading as a `[label]` - so a caller
    /// naturally feeds that label straight back as `section=`, and it did not match. The label
    /// the tool shows must be a label the tool accepts.
    /// </summary>
    private static string Plain(string heading) =>
        heading.Replace("`", "").Replace("*", "").Trim();

    /// <summary>
    /// How well a passage answers a lookup for <paramref name="needle"/>. The reference writes
    /// every node name in backticks, so that is the signal worth ranking on; a whole-word hit
    /// comes next; a bare substring last, because that is what makes "Select" match "selector".
    /// </summary>
    internal static int Rank(string passage, string needle)
    {
        // A TABLE ROW WHOSE FIRST CELL *IS* THE TERM IS THE ANSWER, not one passage among many.
        // Measured 2026-09-07: node='Select' returned 34 passages and printed 8, and the one row
        // the caller came for - `| \`Select\` | \`t\`, \`s\`, \`f\` | \`s? t\3Af\` |` - was among
        // them but buried, because every other mention of `Select` in backticks scored the same 3.
        // A leading cell is a much stronger signal than a mention: that row is ABOUT the term,
        // where the prose merely uses it. This is not specific to the terminal tables - it holds
        // for every keyed table in every document these tools serve.
        if (IsLeadingCell(passage, needle)) return 5;
        // A HEADING THAT IS THE TERM opens the section about it, and its lead paragraph is where
        // this document puts the rule - `### For Loop` is followed by "`maxin` wires `N`. `count`
        // does not". Issue #74 read the code example under it as the rule because that passage
        // ranked first and the rule did not come back at all. Below a leading cell, which names
        // the exact terminal row, and above any mere mention.
        if (IsHeadingFor(passage, needle)) return 4;
        // A ROW KEYED ON A NAME THAT BEGINS WITH THE TERM is that node's row too: `Empty String`
        // is the `| \`Empty String/Path?\` |` row, and once passages carried their context a
        // batch's per-term budget cut that row off behind a prose mention, measured 2026-10-05.
        // Below an exact key, so `Select (Array)` never outranks `Select`.
        if (IsLeadingCell(passage, needle, prefix: true)) return 4;
        if (passage.Contains($"`{needle}`", StringComparison.OrdinalIgnoreCase)) return 3;
        if (passage.Contains($"`{needle} ", StringComparison.OrdinalIgnoreCase) ||
            passage.Contains($"\"{needle}\"", StringComparison.OrdinalIgnoreCase)) return 2;

        var at = passage.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
        while (at >= 0)
        {
            var before = at == 0 || !char.IsLetterOrDigit(passage[at - 1]);
            var afterAt = at + needle.Length;
            var after = afterAt >= passage.Length || !char.IsLetterOrDigit(passage[afterAt]);
            if (before && after) return 1;
            at = passage.IndexOf(needle, at + 1, StringComparison.OrdinalIgnoreCase);
        }
        return 0;
    }

    /// <summary>
    /// <see cref="Rank"/>, with one more tier: a passage in the section whose heading IS the term
    /// ranks above a mention anywhere else. That section is about the term even where a paragraph
    /// names it in plain prose - `### For Loop` says "an `Out` tunnel with no `mode` carries the LAST
    /// value" in a paragraph that writes `For Loop` without backticks, so it scored 1 and a 5-term
    /// batch cut it behind backticked mentions in other sections, measured 2026-10-05 on the
    /// acceptance build for issue #74. Below a leading cell and the heading itself.
    /// </summary>
    private static int Score(Passage p, string needle)
    {
        var score = Rank(p.Text, needle) * 2;
        if (score < 8 && IsOwnSection(p.Heading, needle)) score = Math.Max(score, 6) + 1;
        return score;
    }

    /// <summary>
    /// Is <paramref name="heading"/> the section about <paramref name="needle"/>? The title IS the
    /// term, or BEGINS with it at a word boundary: `### Shift registers - <ShiftReg>, and the error
    /// chain that needs one` is the section a lookup for `Shift registers` wants, and an exact match
    /// missed it - the second acceptance build for issue #74 then needed a `section=` call to reach
    /// the element spelling, 2026-10-05.
    /// </summary>
    private static bool IsOwnSection(string heading, string needle)
    {
        if (heading.Length == 0) return false;
        var title = Plain(heading);
        if (title.Equals(needle, StringComparison.OrdinalIgnoreCase)) return true;
        if (!title.StartsWith(needle, StringComparison.OrdinalIgnoreCase)) return false;
        // AND A PLURAL TITLE: `Shift register` is the singular a reader types, and the section is
        // `Shift registers - ...`, so the `s` after the term failed the word-boundary test and a
        // cold build needed a section= call for the spelling again, 2026-10-05. One `s` or `es`
        // is allowed before the boundary - nothing wider, or `Case` would claim `Cases...`-like
        // titles about something else entirely.
        var rest = title[needle.Length..];
        foreach (var suffix in new[] { "", "s", "es" })
            if (rest.StartsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
                (rest.Length == suffix.Length || !char.IsLetterOrDigit(rest[suffix.Length])))
                return true;
        return false;
    }

    /// <summary>
    /// Does any line of this passage put <paramref name="needle"/> in its FIRST table cell?
    ///
    /// A passage built for a table hit carries three lines - the header, the `|---|` rule and the
    /// matched row - so every line is checked rather than just the last. Backticks are stripped
    /// because this document writes every node name in them, and the match is exact: `Select`
    /// must not be answered by the `Select (Array)` row of some other table.
    /// </summary>
    private static bool IsLeadingCell(string passage, string needle, bool prefix = false)
    {
        foreach (var line in passage.Split('\n'))
        {
            var trimmed = line.TrimStart();
            if (!trimmed.StartsWith('|')) continue;

            var cut = trimmed.IndexOf('|', 1);
            if (cut < 0) continue;

            var key = trimmed[1..cut].Trim().Trim('`', '*', ' ');
            if (key.Equals(needle, StringComparison.OrdinalIgnoreCase))
                return true;
            // With prefix: the key starts with the term and the next character ends a word.
            if (prefix && key.Length > needle.Length &&
                key.StartsWith(needle, StringComparison.OrdinalIgnoreCase) &&
                !char.IsLetterOrDigit(key[needle.Length]))
                return true;
        }
        return false;
    }

    /// <summary>Does this passage carry a `##`/`###` heading whose title IS the term?</summary>
    private static bool IsHeadingFor(string passage, string needle)
    {
        foreach (var line in passage.Split('\n'))
        {
            var title = line.StartsWith("### ", StringComparison.Ordinal) ? line[4..]
                      : line.StartsWith("## ", StringComparison.Ordinal) ? line[3..]
                      : null;
            if (title is not null && Plain(title).Equals(needle, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// A `###` subsection by title. <see cref="Split"/> only cuts on `##`, so a subsection was
    /// invisible to `section=` even though the tool description promises "part of a title" -
    /// measured: `section='Polymorphic subVI calls'` answered "No section matched" for a
    /// subsection of exactly that name.
    /// </summary>
    internal static string? FindSubsection(string document, string query)
    {
        var lines = document.Replace("\r\n", "\n").Split('\n');
        var wanted = Plain(query);
        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].StartsWith("### ", StringComparison.Ordinal)) continue;
            if (!Plain(lines[i][4..]).Contains(wanted, StringComparison.OrdinalIgnoreCase)) continue;

            var end = i + 1;
            while (end < lines.Length &&
                   !lines[end].StartsWith("## ", StringComparison.Ordinal) &&
                   !lines[end].StartsWith("### ", StringComparison.Ordinal)) end++;
            return string.Join(Environment.NewLine, lines[i..end]).TrimEnd();
        }
        return null;
    }

    /// <summary>
    /// Every passage mentioning <paramref name="needle"/>, each carrying enough around it to be
    /// usable on its own. What "enough" means differs by what was hit, and getting this wrong
    /// makes the result worthless rather than merely terse:
    ///
    /// - a TABLE ROW comes back with its header row, because `| `Build Waveform` | `waveform`,
    ///   `t0` | ... |` says nothing about which column is which;
    /// - a line inside a FENCED BLOCK returns the whole block, since half an XML snippet cannot
    ///   be copied;
    /// - a PROSE line returns its paragraph, windowed when long;
    /// - a HEADING returns the section's opening prose, and says how to fetch the rest.
    ///
    /// AND A BLOCK OR A TABLE COMES WITH WHAT EXPLAINS IT, since issue #74 (2026-10-05). The
    /// reference states its rules in the prose AROUND an example, and that prose rarely repeats
    /// the term - so `node='For Loop'` returned NI's export `count="427.value"
    /// maxin="1426.value"` with neither the sentence before it nor the one after, which say that
    /// `maxin` is `N` and `count` is the loop's own `i`. A reader took `count` for the iteration
    /// count, wrote a net into it, and filed the document as wrong. So a fenced block brings the
    /// sentence introducing it (when that ends with `:`) and the paragraph after it; a table
    /// brings its introducing sentence; and a row whose cell begins with "same" inherits the
    /// cell above it, because `| count="137.value" | same, plus two misleading follow-ons |` is
    /// about the For Loop error and never names it.
    ///
    /// Each passage is labelled with the heading it sits under, so the caller can follow up with
    /// section= if they want the surroundings.
    /// </summary>
    internal static string Lookup(string document, string needle, int limit)
        => LookupMany(document, [needle], limit);

    /// <summary>
    /// The same lookup over SEVERAL terms in one answer, with every passage printed at most
    /// once across the whole batch.
    ///
    /// Why this exists, measured on the run that produced SignalLoader_13.vi: generating one VI
    /// took 18 single-term lookups, and because a term is matched by substring the same text came
    /// back repeatedly - the 2D-indexing code block four times (`Index Array`, `disabled index`,
    /// `Array Subset`, `Read Delimited Spreadsheet`), the Build Waveform block three times
    /// (`Build Waveform`, `waveform`, `Time Stamp`), and the `| Node | inputs | outputs |` header
    /// trio once per term - eighteen times. Twelve of those terms were known as soon as the
    /// diagram was sketched, so they belonged in one call.
    ///
    /// A cache would not have helped: no two of those 18 calls had the same argument. The
    /// duplication is in the OUTPUT, which is what dedup here removes.
    ///
    /// Terms keep their own block so "what are Select's terminals" stays answerable, but a
    /// passage already shown under an earlier term is not repeated - and a term whose passages
    /// all appeared earlier says so rather than looking like a miss.
    /// </summary>
    internal static string LookupMany(string document, IReadOnlyList<string> needles, int limit,
                                      string documentLabel = "the AIXML reference")
    {
        var terms = needles.Where(n => !string.IsNullOrWhiteSpace(n))
                           .Select(n => n.Trim())
                           .Distinct(StringComparer.OrdinalIgnoreCase)
                           .Take(MaxTerms)
                           .ToList();

        if (terms.Count == 0)
            return $"No term to look up." + Environment.NewLine + Environment.NewLine +
                   Toc(Split(document));

        if (terms.Count == 1)
            return LookupOne(document, terms[0], limit, MaxAnswerChars, documentLabel,
                             alreadyShown: null, out _);

        // A batch is asked for a DIFFERENT question than a single lookup: "the terminal names of
        // these 18 nodes", not "everything about this one term". Keeping the full per-term budget
        // makes a broad term like `Select` or `waveform` - which alone floods - eat the answer,
        // and the caller receives one enormous blob whether or not it needed the depth. So the
        // budget is divided, with a floor of three passages so a term still gets its table row,
        // its code block and one sentence. A caller who wants the depth raises limit.
        var perTerm = Math.Max(3, limit / terms.Count);

        // The character budget is divided too, since passages carry their context: the whole
        // batch has to stay inside what a client shows inline. Each term gets its share of what
        // is LEFT, so a term that needs little hands the rest on. Its first - highest-ranked -
        // passage is printed regardless, so a small share never answers with nothing.

        var shownLines = new HashSet<int>();
        var sb = new StringBuilder();
        sb.AppendLine($"{terms.Count} terms looked up in {documentLabel}. Each passage is shown " +
                      "once across the whole batch; a term whose passages all appeared earlier " +
                      "says so instead of repeating them. Up to " + perTerm + " passages per term " +
                      "- raise limit for more, or ask for one term on its own.");

        for (var t = 0; t < terms.Count; t++)
        {
            var term = terms[t];
            var share = Math.Max(MinTermChars, (MaxAnswerChars - sb.Length) / (terms.Count - t));
            var block = LookupOne(document, term, perTerm, share, documentLabel, shownLines,
                                  out var suppressed);
            sb.AppendLine();
            sb.AppendLine($"── {term} ──");
            if (suppressed > 0)
                sb.AppendLine($"({suppressed} passage(s) already shown above)");
            sb.AppendLine(block);
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// One term's passages. <paramref name="alreadyShown"/> is the batch's dedup set, of
    /// document LINES: a passage whose lines were all printed under an earlier term is counted
    /// into <paramref name="suppressed"/> and left out, and the lines emitted here are added to
    /// it. Pass null for a single-term lookup, whose output format is unchanged by batching.
    /// </summary>
    private static string LookupOne(string document, string needle, int limit, int maxChars,
                                    string documentLabel, HashSet<int>? alreadyShown,
                                    out int suppressed)
    {
        suppressed = 0;
        var ix = IndexOf(document);
        var found = Collect(ix, needle);

        // A paragraph that a heading's lead, or a block's follow-on, already carries is not a
        // second passage - it is the same text again. Drop every candidate whose lines another
        // candidate shows too; on a tie the earlier one stays.
        var candidates = new List<Passage>();
        for (var a = 0; a < found.Count; a++)
        {
            var covered = false;
            for (var b = 0; b < found.Count && !covered; b++)
                covered = b != a && found[a].Lines.IsSubsetOf(found[b].Lines) &&
                          (found[a].Lines.Count < found[b].Lines.Count || b < a);
            if (!covered) candidates.Add(found[a]);
        }

        var passages = new List<Passage>();
        var headings = new List<string>();
        var total = 0;
        foreach (var p in candidates)
        {
            // Counted into total either way: "3 passages mention X, 2 already shown" is the
            // honest statement. Dropping them from the count would understate what the document
            // says about the term.
            total++;
            if (alreadyShown is not null && p.Lines.IsSubsetOf(alreadyShown)) { suppressed++; continue; }
            passages.Add(p);
            if (p.Heading.Length > 0 && !headings.Contains(p.Heading)) headings.Add(p.Heading);
        }

        // Rank before capping, or a common word buries the node it names. Measured:
        // node='Select' returned 29 passages about `selector`, `selectin` and "selects" while the
        // Select node's own terminal `s? t\3Af` did not appear at all. This document writes every
        // node name in backticks, so `Select` is a precise signal that a plain substring is not.
        passages = [.. passages.OrderByDescending(p => Score(p, needle))];

        // a node the document has no table row for is answered from the tables beside it
        var terminals = documentLabel == AixmlLabel
                        && !document.Contains($"| `{needle.Trim().Trim('`')}`", StringComparison.OrdinalIgnoreCase)
            ? NodeTerminals.Of(needle) : null;
        if (total == 0 && terminals is not null) return terminals;

        if (total == 0)
            return $"Nothing in {documentLabel} mentions \"{needle}\"." + Environment.NewLine +
                   (documentLabel == AixmlLabel
                       ? "Terminal names are literal LabVIEW labels, so try a shorter fragment - " +
                         "'Waveform' rather than 'Build Waveform (t0)'. If the node genuinely is not " +
                         "documented, export a VI that already uses it (section 8 says which are not " +
                         "covered) and copy the terminal strings from there." + Environment.NewLine
                       : "Try a shorter fragment." + Environment.NewLine) +
                   Environment.NewLine + Toc(SectionsOf(document));

        // Everything this term matched was already printed under an earlier term of the batch.
        // Saying so beats both repeating the text and staying silent - silence reads as a miss,
        // which is what sends a caller off to re-derive a documented fact.
        if (passages.Count == 0)
            return $"{total} passage(s) mention \"{needle}\" - all shown above.";

        // A term that is everywhere - 'error in (no error)' hit 100 passages - is not answered by
        // dumping the first 40 of them. Measured: that filled a caller's context and it still had
        // to fetch a section afterwards. Show a few, and name the headings so the next call can
        // be aimed.
        var flooded = total > FloodThreshold;
        var shown = Math.Min(passages.Count, flooded ? FloodSample : limit);

        var sb = new StringBuilder();
        if (terminals is not null) sb.AppendLine(terminals);
        sb.AppendLine($"{total} passage(s) in {documentLabel} mention \"{needle}\":");
        if (flooded)
        {
            sb.AppendLine();
            sb.AppendLine($"That term is everywhere - showing {shown}. It appears under these " +
                          "headings; ask for one of them with section= instead:");
            foreach (var h in headings.Take(12)) sb.AppendLine($"  {h}");
            if (headings.Count > 12) sb.AppendLine($"  ... and {headings.Count - 12} more");
        }

        var emitted = 0;
        foreach (var passage in passages.Take(shown))
        {
            // Stop before the answer overruns what a client will show inline. The first passage
            // always goes out, or a single oversized block would answer with nothing at all.
            if (emitted > 0 && sb.Length + passage.Text.Length > maxChars) break;
            alreadyShown?.UnionWith(passage.Lines);
            sb.AppendLine();
            sb.AppendLine(passage.Text);
            emitted++;
        }
        if (total > emitted + suppressed)
            sb.AppendLine($"{Environment.NewLine}  ... {total - emitted - suppressed} more; " +
                          "narrow the term, name a section, or raise limit");
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Every passage in the document that mentions <paramref name="needle"/>, in document order,
    /// each built with the context its kind of line needs (see <see cref="Lookup"/>).
    /// </summary>
    private static List<Passage> Collect(DocumentIndex ix, string needle)
    {
        var lines = ix.Lines;
        var result = new List<Passage>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Add(IReadOnlyList<(int Start, int End, bool CutBefore, bool CutAfter)> parts, int at)
        {
            var shown = new HashSet<int>();
            var body = new StringBuilder();
            var previous = -1;
            foreach (var (start, end, cutBefore, cutAfter) in parts)
            {
                // Separate paragraphs as the document does; a table's header and its rows stay
                // together, or the rows would no longer be a table.
                if (previous >= 0 && !(lines[previous].StartsWith('|') && lines[start].StartsWith('|')))
                    body.Append(Environment.NewLine);
                previous = end;
                for (var k = start; k <= end; k++)
                {
                    shown.Add(k);
                    if (body.Length > 0) body.Append(Environment.NewLine);
                    if (k == start && cutBefore) body.Append("… ");
                    body.Append(lines[k]);
                    if (k == end && cutAfter) body.Append(" …");
                }
            }
            var text = (ix.Heading[at].Length > 0 ? $"[{ix.Heading[at]}]" + Environment.NewLine : "") + body;
            if (seen.Add(text)) result.Add(new Passage(text, shown, ix.Heading[at]));
        }

        bool Mentions(int k) => lines[k].Contains(needle, StringComparison.OrdinalIgnoreCase);

        for (var i = 0; i < lines.Length; i++)
        {
            // A FENCED BLOCK: the sentence that introduces it, the block whole, the paragraph
            // that explains it. A hit on several of its lines is still one passage.
            //
            // In the term's OWN section every block counts, like every table row: it is the element
            // spelling the section exists to give, and it rarely repeats the section's name -
            // `<ShiftReg>` never writes "Shift registers".
            if (ix.FenceStart[i] >= 0)
            {
                var start = ix.FenceStart[i];
                var end = ix.FenceEnd[i];
                if (!IsOwnSection(ix.Heading[start], needle) &&
                    !Enumerable.Range(start, end - start + 1).Any(Mentions)) { i = end; continue; }

                var parts = new List<(int, int, bool, bool)>();
                if (LeadIn(ix, start) is { } lead) parts.Add(lead);
                parts.Add((start, end, false, false));
                if (FollowOn(ix, end) is { } follow) parts.Add(follow);
                Add(parts, start);
                i = end;
                continue;
            }

            // A TABLE ROW, together with every adjacent row that also matches - so a "same, ..."
            // row arrives beside the row it refers to - under its header and its lead-in.
            //
            // A table in the term's OWN section comes back whole: every row of it is about the
            // term. `### For Loop`'s "what `count` is not" table has four rows and two of them -
            // `count=""` with an indexing tunnel, and `<Tunnel _id="N">` - never write the words
            // `For Loop`, so a lookup printed half the table, measured on issue #74's acceptance.
            var header = ix.Header[i];
            if (lines[i].StartsWith('|') && header >= 0 && i > header + 1)
            {
                var firstRow = header + 2;
                var ownSection = IsOwnSection(ix.Heading[i], needle);
                if (!ownSection && !RowMentions(lines, i, firstRow, needle)) continue;

                var from = ownSection ? firstRow : i;
                while (from > firstRow && HasSameCell(lines[from])) from--;
                var to = i;
                while (to < ix.TableEnd[i] && to - from + 1 < MaxRowsPerPassage &&
                       (ownSection || RowMentions(lines, to + 1, firstRow, needle))) to++;

                var parts = new List<(int, int, bool, bool)>();
                if (LeadIn(ix, header) is { } lead) parts.Add(lead);
                parts.Add((header, header + 1, false, false));
                parts.Add((from, to, false, false));
                Add(parts, i);
                i = to;
                continue;
            }

            // A HEADING: the section's opening prose, up to the first block or table.
            if (lines[i].StartsWith("## ", StringComparison.Ordinal) ||
                lines[i].StartsWith("### ", StringComparison.Ordinal))
            {
                if (!Mentions(i)) continue;
                var parts = new List<(int, int, bool, bool)> { (i, i, false, false) };
                var budget = MaxLeadLines;
                var k = NextNonBlank(ix, i + 1);
                while (budget > 0 && k >= 0 && ix.ParaStart[k] == k)
                {
                    var end = Math.Min(ix.ParaEnd[k], k + budget - 1);
                    parts.Add((k, end, false, end < ix.ParaEnd[k]));
                    budget -= end - k + 1;
                    k = NextNonBlank(ix, ix.ParaEnd[k] + 1);
                }
                Add(parts, i);
                continue;
            }

            // A PROSE PARAGRAPH: whole when short, otherwise one window per cluster of hits.
            if (ix.ParaStart[i] == i)
            {
                var pEnd = ix.ParaEnd[i];
                if (pEnd - i + 1 <= MaxProseLines)
                {
                    if (Enumerable.Range(i, pEnd - i + 1).Any(Mentions))
                        Add([(i, pEnd, false, false)], i);
                }
                else
                {
                    var windowEnd = i - 1;
                    for (var k = i; k <= pEnd; k++)
                    {
                        if (k <= windowEnd || !Mentions(k)) continue;
                        // A later window starts where the previous one stopped, so two hits in
                        // one paragraph never print the same lines twice.
                        var ws = Math.Max(Math.Clamp(k - 2, i, pEnd - MaxProseLines + 1), windowEnd + 1);
                        windowEnd = Math.Min(ws + MaxProseLines - 1, pEnd);
                        Add([(ws, windowEnd, ws > i, windowEnd < pEnd)], k);
                    }
                }
                i = pEnd;
                continue;
            }

            // Anything else - a header row, a table with no header, a stray line - as before.
            if (Mentions(i)) Add([(i, i, false, false)], i);
        }
        return result;
    }

    /// <summary>
    /// The sentence that introduces the block or table starting at <paramref name="blockStart"/>:
    /// the paragraph just before it, but only when it ends with a colon. A paragraph that does not
    /// is the previous thought, not an introduction, and carrying it would be noise.
    /// </summary>
    private static (int, int, bool, bool)? LeadIn(DocumentIndex ix, int blockStart)
    {
        var p = blockStart - 1;
        while (p >= 0 && ix.FenceStart[p] < 0 && ix.Lines[p].Trim().Length == 0) p--;
        if (p < 0 || ix.ParaStart[p] < 0) return null;
        if (!ix.Lines[p].TrimEnd().EndsWith(':')) return null;

        var start = Math.Max(ix.ParaStart[p], p - MaxLeadInLines + 1);
        return (start, p, start > ix.ParaStart[p], false);
    }

    /// <summary>The paragraph straight after a fenced block - in this document, what it means.</summary>
    private static (int, int, bool, bool)? FollowOn(DocumentIndex ix, int blockEnd)
    {
        var q = NextNonBlank(ix, blockEnd + 1);
        if (q < 0 || ix.ParaStart[q] != q) return null;
        var end = Math.Min(ix.ParaEnd[q], q + MaxFollowOnLines - 1);
        return (q, end, false, end < ix.ParaEnd[q]);
    }

    private static int NextNonBlank(DocumentIndex ix, int from)
    {
        for (var k = from; k < ix.Lines.Length; k++)
            if (ix.FenceStart[k] >= 0 || ix.Lines[k].Trim().Length > 0) return k;
        return -1;
    }

    /// <summary>
    /// Does this table row mention the term - either itself, or through a cell that begins with
    /// "same" and so stands for the cell above it? The For Loop table writes the second of two
    /// failures as `same, plus two misleading follow-ons`, and that row is about the For Loop
    /// error without ever naming it.
    /// </summary>
    private static bool RowMentions(string[] lines, int row, int firstRow, string needle)
    {
        if (lines[row].Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;
        var cells = Cells(lines[row]);
        for (var c = 0; c < cells.Count; c++)
        {
            if (!StartsWithSame(cells[c])) continue;
            for (var r = row - 1; r >= firstRow; r--)
            {
                var above = Cells(lines[r]);
                if (c >= above.Count) break;
                if (above[c].Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;
                if (!StartsWithSame(above[c])) break;
            }
        }
        return false;
    }

    private static bool HasSameCell(string row) => Cells(row).Any(StartsWithSame);

    private static bool StartsWithSame(string cell)
    {
        var t = cell.TrimStart('*', '_', ' ');
        return t.StartsWith("same", StringComparison.OrdinalIgnoreCase) &&
               (t.Length == 4 || !char.IsLetter(t[4]));
    }

    /// <summary>A table row's cells, honouring `\|` as a literal bar inside a cell.</summary>
    private static List<string> Cells(string row)
    {
        var cells = new List<string>();
        var cell = new StringBuilder();
        var t = row.Trim();
        for (var k = 0; k < t.Length; k++)
        {
            if (t[k] == '\\' && k + 1 < t.Length && t[k + 1] == '|') { cell.Append('|'); k++; continue; }
            if (t[k] != '|') { cell.Append(t[k]); continue; }
            cells.Add(cell.ToString().Trim());
            cell.Clear();
        }
        cells.Add(cell.ToString().Trim());
        // The row's own leading and trailing bars produce an empty cell at each end.
        if (cells.Count > 0 && cells[0].Length == 0) cells.RemoveAt(0);
        if (cells.Count > 0 && cells[^1].Length == 0) cells.RemoveAt(cells.Count - 1);
        return cells;
    }

    /// <summary>The line index for a document, built once and shared by every later lookup.</summary>
    private static DocumentIndex IndexOf(string document)
        => IndexCache.GetValue(document, static doc => BuildIndex(doc));

    private static DocumentIndex BuildIndex(string document)
    {
        var lines = document.Replace("\r\n", "\n").Split('\n');

        // Pass 1: fence extents, so a hit inside one can return the block whole.
        var fenceStart = new int[lines.Length];
        var fenceEnd = new int[lines.Length];
        Array.Fill(fenceStart, -1);
        var open = -1;
        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal)) continue;
            if (open < 0) { open = i; continue; }
            for (var k = open; k <= i; k++) { fenceStart[k] = open; fenceEnd[k] = i; }
            open = -1;
        }

        // Pass 2: the heading each line sits under, and the header row of the table it is in.
        var heading = new string[lines.Length];
        var header = new int[lines.Length];
        Array.Fill(header, -1);
        var section = "";
        var current = -1;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (fenceStart[i] < 0)
            {
                if (line.StartsWith("## ", StringComparison.Ordinal)) { section = line[3..].Trim(); current = -1; }
                else if (line.StartsWith("### ", StringComparison.Ordinal)) { section = line[4..].Trim(); current = -1; }
                // A header row is a table line whose successor is the |---|---| rule.
                else if (line.StartsWith('|') && i + 1 < lines.Length &&
                         lines[i + 1].StartsWith('|') && lines[i + 1].Contains("---")) current = i;
                else if (!line.StartsWith('|')) current = -1;
            }
            heading[i] = section;
            header[i] = current;
        }

        // Pass 3: paragraph extents for prose lines, and where each table ends. A paragraph is a
        // run of non-blank lines that are neither fenced, a table row nor a heading; a list item
        // starts a paragraph of its own, so a hit in one bullet does not bring the whole list.
        var paraStart = new int[lines.Length];
        var paraEnd = new int[lines.Length];
        var tableEnd = new int[lines.Length];
        Array.Fill(paraStart, -1);
        Array.Fill(paraEnd, -1);
        Array.Fill(tableEnd, -1);
        bool IsProse(int k) => fenceStart[k] < 0 && lines[k].Trim().Length > 0 &&
                               !lines[k].StartsWith('|') && !lines[k].StartsWith('#');
        for (var i = 0; i < lines.Length; i++)
        {
            if (IsProse(i))
            {
                var end = i;
                while (end + 1 < lines.Length && IsProse(end + 1) && !StartsListItem(lines[end + 1])) end++;
                for (var k = i; k <= end; k++) { paraStart[k] = i; paraEnd[k] = end; }
                i = end;
            }
            else if (fenceStart[i] < 0 && lines[i].StartsWith('|'))
            {
                var end = i;
                while (end + 1 < lines.Length && fenceStart[end + 1] < 0 && lines[end + 1].StartsWith('|')) end++;
                for (var k = i; k <= end; k++) tableEnd[k] = end;
                i = end;
            }
        }

        return new DocumentIndex(lines, fenceStart, fenceEnd, heading, header, paraStart, paraEnd, tableEnd);
    }

    private static bool StartsListItem(string line)
    {
        var t = line.TrimStart();
        if (t.StartsWith("- ", StringComparison.Ordinal) || t.StartsWith("* ", StringComparison.Ordinal))
            return true;
        var digits = 0;
        while (digits < t.Length && char.IsDigit(t[digits])) digits++;
        return digits > 0 && digits + 1 < t.Length && t[digits] == '.' && t[digits + 1] == ' ';
    }

    /// <summary>Sections of a document reached by text rather than by resource name.</summary>
    private static List<(string Heading, string Body)> SectionsOf(string document)
        => SectionsByText.GetValue(document, static doc => Split(doc));

    private static readonly ConditionalWeakTable<string, List<(string Heading, string Body)>> SectionsByText = new();

    /// <summary>
    /// Split a comma- or newline-separated term list. Node and terminal names in these documents
    /// carry no commas - the escape `\2C` exists precisely because a raw comma is a separator in
    /// AIXML too - so a comma here is unambiguously a list separator.
    /// </summary>
    internal static List<string> ParseTerms(string raw)
        => [.. raw.Split([',', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries |
                                            StringSplitOptions.TrimEntries)];

    /// <summary>
    /// Where the whole VIs to copy lie, as a path an agent can Read: beside the exe, so it holds for a plugin
    /// too. Until 2026-12-25 only the two VI agents were told of them, and a class agent searched the
    /// repository by shell for four minutes instead (ATM run 43).
    /// </summary>
    private static string Skeletons() =>
        StatusTools.ScriptsDirectory() is { } scripts
        && Path.Combine(scripts, "aixml-skeletons", "README.md") is var index && File.Exists(index)
            ? $"WHOLE VIs TO COPY, generated and run: Read {index} (one small index), then the one file that fits - " +
              "before any node lookup." + Environment.NewLine + Environment.NewLine
            : "";

    private static string Toc(List<(string Heading, string Body)> sections)
    {
        var sb = new StringBuilder("Sections (pass one as `section`):");
        sb.AppendLine();
        foreach (var (heading, _) in sections)
            if (heading != "(preamble)")
                sb.AppendLine($"  {heading}");
        return sb.ToString().TrimEnd();
    }
}
