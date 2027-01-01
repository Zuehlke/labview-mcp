using System.Text.Json;
using System.Text.Json.Nodes;

namespace LabVIEWMcp.Infra;

/// <summary>
/// The BUILD CONTRACT: one JSON file the orchestrator writes BEFORE the first agent is spawned,
/// naming every VI of an application with its path, owner, builder and connector pane - terminal
/// names, types, conIdx and connection - and what it calls.
///
/// WHY IT EXISTS - the ATM DQMH cold build of 2026-10-31 (`docs/build-contract.md`). Five agents
/// each settled the interfaces they needed for themselves: sixteen `lvai_vi_terminals` calls to
/// learn names another agent had just chosen, a Caraya suite whose bare `Deposit.vi` call linked
/// to the DQMH module's `Deposit.vi` instead of the loose one (Error 403681, found only when the
/// suite ran), and a main-VI agent that could not start until every callee existed. A contract
/// settles all of that once, up front, where a clash costs a sentence instead of a test run - and
/// it lets the caller's scaffold be authored while its callees are still being built.
///
/// This class is pure: it parses and checks the document and computes the build waves. Reading
/// the BUILT VIs back and comparing them is the tool's job (`lvai_check_build_contract`, mode
/// `verify`), because that needs an export.
/// </summary>
internal static class BuildContract
{
    public const string ErrorClusterType = "cluster{bool.status,int32.code,string.source}";

    /// <summary>Kinds whose pane the house rules govern - a VI this build CREATES.</summary>
    public const string KindNew = "new";

    /// <summary>A supplied panel (exam template) the program is grafted into: no pane rules.</summary>
    public const string KindSupplied = "supplied";

    /// <summary>Made by a scripting tool (DQMH, class providers) or already there: terminals informational.</summary>
    public const string KindExisting = "existing";

    /// <summary>A unit test VI: built by a test generator, no pane rules.</summary>
    public const string KindTest = "test";

    /// <summary>The pattern the generator picks by itself for conIdx up to 19 (6x2x2x2x2x6).</summary>
    public const int WidenedPattern = 4834;

    private static readonly string[] Kinds =[KindNew, KindSupplied, KindExisting, KindTest];
    // `dynamic`: a class member's dynamic-dispatch class terminal (2026-12-08). A stub carries it,
    // so a caller is composed against the dispatch kind the builder's method will have
    private static readonly string[] Connections = ["required", "recommended", "optional", "dynamic"];

    private static readonly string[] TopKeys = ["application", "root", "project", "panePattern", "types", "vis", "messages", "testAgents",
                                               "typedefs", "builders", "notes", "classes"];
    private static readonly string[] ClassKeys = ["path", "fields", "description", "parent"];
    private static readonly string[] BuilderKeys = ["agent", "notes", "folder"];
    private static readonly string[] TestAgentKeys = ["builder", "tests", "writes"];
    private static readonly string[] MessageKeys = ["name", "data", "sentBy", "when", "handledBy", "effect"];
    private static readonly string[] ViKeys =
        ["path", "owner", "kind", "builder", "purpose", "panePattern", "inputs", "outputs", "calls"];
    private static readonly string[] TerminalKeys = ["name", "type", "conIdx", "connection", "description", "ctl", "class"];

    /// <param name="Ctl">The typedef the terminal is an instance of, as a full path (contract key
    /// `ctl`, relative to the root; 2026-12-07): the stub is written BOUND to it, as the builder's VI
    /// will be, so a caller generated against the stub saves the coercion dots it will keep.</param>
    /// <param name="Class">The `.lvclass` a `ref{UDClassInst}` terminal carries, as a full path
    /// (contract key `class`, relative to the root; 2026-12-08). A class member's own class terminals
    /// need none: they are its owner's class.</param>
    internal sealed record Terminal(string Name, string Type, int? ConIdx, string? Connection, bool IsOutput,
                                    string? Ctl = null, string? Class = null)
    {
        public bool IsClassObject => Type.Contains("UDClassInst", StringComparison.OrdinalIgnoreCase);
    }

    internal sealed record Vi(
        int Index,
        string Path,
        string FullPath,
        string? Owner,
        string Kind,
        string? Builder,
        int? PanePattern,
        IReadOnlyList<Terminal> Inputs,
        IReadOnlyList<Terminal> Outputs,
        IReadOnlyList<string> Calls)
    {
        public string FileName => System.IO.Path.GetFileName(Path);

        /// <summary>`Account Manager.lvlib:Deposit.vi` for an owned VI, else the bare file name.</summary>
        public string QualifiedName => Owner is { Length: > 0 } ? $"{Owner}:{FileName}" : FileName;

        public bool IsClassMember => Owner?.EndsWith(".lvclass", StringComparison.OrdinalIgnoreCase) == true;

        /// <summary>A member of a library that EXISTS during the build (one still to come is loose).</summary>
        public bool IsLibraryMember => Owner?.EndsWith(".lvlib", StringComparison.OrdinalIgnoreCase) == true
                                       && !OwnerCreatedLater;

        /// <summary>
        /// The owner is a `.lvlib` that does not exist yet: the library the orchestrator creates
        /// AFTER the last wave (CLAUDE.md, "TWO OR MORE RELATED NEW VIs GO INTO ONE NEW LIBRARY").
        /// During the build the VI is LOOSE - stubbed, built and called by its bare name - and it
        /// takes its qualified name only when the library takes it in. Until 2026-12-07 such an
        /// entry was refused a stub ("owned"), and its callers named a library nobody had made.
        /// </summary>
        public bool OwnerCreatedLater { get; init; }

        /// <summary>The name a caller writes DURING the build: bare while the owner is still to come.</summary>
        public string BuildName => OwnerCreatedLater ? FileName : QualifiedName;

        public IEnumerable<Terminal> Terminals => Inputs.Concat(Outputs);
    }

    internal sealed record Document(
        string? Application,
        string Root,
        string? Project,
        int? PanePattern,
        IReadOnlyList<Vi> Vis)
    {
        public IReadOnlyList<Message> Messages { get; init; } = [];
        public IReadOnlyList<TestAgent> TestAgents { get; init; } = [];

        /// <summary>The named types, as the contract wrote them.</summary>
        public IReadOnlyDictionary<string, string> Types { get; init; } = new Dictionary<string, string>();

        /// <summary>The `.ctl` of each named type that is a TYPEDEF, by its full path (contract key
        /// `typedefs`, 2026-12-30). lvai_generate_contract_stubs creates the missing ones, inner ones first.</summary>
        public IReadOnlyDictionary<string, string> Typedefs { get; init; } = new Dictionary<string, string>();

        /// <summary>The classes this build creates (contract key `classes`, 2026-12-31).
        /// lvai_generate_contract_stubs creates the missing ones after the typedefs and before the stubs.</summary>
        public IReadOnlyList<ClassEntry> Classes { get; init; } = [];

        /// <summary>What the contract says to one builder or test agent (contract key `builders`).</summary>
        public IReadOnlyDictionary<string, BuilderEntry> Builders { get; init; } = new Dictionary<string, BuilderEntry>();

        /// <summary>What the contract says to every agent (contract key `notes`).</summary>
        public string? Notes { get; init; }

        /// <summary>Every name `forBuilder` answers: the VIs' builders, then the test agents.</summary>
        public string[] BuilderNames => [.. Vis.Select(v => v.Builder).OfType<string>()
            .Concat(TestAgents.Select(t => t.Builder)).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// A class of the contract (contract key `classes`): its file, its private fields as a cluster's are
    /// written (`@State.State,path.Log File`), its description and its parent - another class of the
    /// contract by name, or a `.lvclass` file. Interfaces, accessors and overrides stay with their tools.
    /// WHY: a class member can only be stubbed once its class exists, and a class field that is a typedef
    /// only once the typedef does. So a build with classes took the stub tool twice, with the class calls
    /// between them (Boiler and Sprinkler, docs/cold-build-three-apps-1.md).
    /// </summary>
    internal sealed record ClassEntry(string Name, string File, string? Fields, string? Description, string? Parent);

    /// <summary>One entry of `builders`: the agent type to spawn, what it is told beyond the general
    /// brief, and - for a test agent - the folder its test VIs go into.</summary>
    internal sealed record BuilderEntry(string? Agent, string? Notes, string? Folder);

    /// <summary>
    /// An agent that writes TESTS for VIs of the contract and builds none of them (contract key
    /// `testAgents`, 2026-12-25). A test agent is spawned with the builders and told to ask for its
    /// slice; with no VI of its own it was answered `noSuchBuilder` (ATM run 41, both test agents)
    /// and read the whole contract instead.
    /// </summary>
    /// <param name="Writes">The test VIs it writes, by file name (contract key `writes`, optional).</param>
    internal sealed record TestAgent(string Builder, IReadOnlyList<string> Tests, IReadOnlyList<string> Writes);

    /// <summary>
    /// One message - a command, event or request - that one VI of the contract SENDS and another
    /// HANDLES (contract key `messages`, 2026-12-08). Both sides read the same entry: WHEN the sender
    /// sends it and what its DATA carries, the two things a VI's `purpose` names for one side only.
    /// WHY: in the second ATM cold build with stubs (docs/cold-build-atm-pc-cold-2.md §3.3) the main
    /// VI sent `Card Inserted` on every change of the Card Simulator with Data TRUE/FALSE, and the
    /// controller, which ignores Data, inserted a card on either. Both matched the contract; with every
    /// builder starting at once only the reports showed it.
    /// </summary>
    internal sealed record Message(int Index, string Name, string Data, string When,
                                   IReadOnlyList<string> SentBy, IReadOnlyList<string> HandledBy, string? Effect);

    /// <summary>One thing wrong (or worth knowing) about the contract.</summary>
    internal sealed record Finding(string Severity, string Rule, string? Vi, string? Terminal, string Message,
                                   string? Fix = null)
    {
        public JsonObject ToJson()
        {
            var o = new JsonObject { ["rule"] = Rule };
            if (Vi is not null) o["vi"] = Vi;
            if (Terminal is not null) o["terminal"] = Terminal;
            o["message"] = Message;
            if (Fix is not null) o["fix"] = Fix;
            return o;
        }
    }

    // ------------------------------------------------------------------ parsing

    /// <summary>
    /// The document, or an <see cref="ArgumentException"/> naming exactly what is wrong. Unknown
    /// keys are refused by name at every level - the repository's rule since a dropped
    /// `expectFieldValue` made a test pin the opposite of what was asked (CLAUDE.md, "casesJson").
    /// </summary>
    public static Document Parse(string json, string contractPath)
    {
        JsonNode? node;
        try { node = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        }); }
        catch (JsonException e) { throw new ArgumentException($"The contract is not valid JSON: {e.Message}"); }

        if (node is not JsonObject top) throw new ArgumentException("The contract must be a JSON object.");
        RejectUnknown(top, TopKeys, "the contract");

        var contractDir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(contractPath)) ?? "";
        var root = Str(top, "root", "the contract") is { Length: > 0 } r
            ? System.IO.Path.GetFullPath(System.IO.Path.IsPathRooted(r) ? r : System.IO.Path.Combine(contractDir, r))
            : contractDir;

        var types = new Dictionary<string, string>(StringComparer.Ordinal);
        if (top["types"] is { } typesNode)
        {
            if (typesNode is not JsonObject typesObject)
                throw new ArgumentException("\"types\" must be an object mapping a name to an AIXML type literal.");
            foreach (var (name, value) in typesObject)
                types[name] = value is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0
                    ? s
                    : throw new ArgumentException($"types.\"{name}\" must be a non-empty type literal string.");
        }

        var typedefs = ParseTypedefs(top, root);

        if (top["vis"] is not JsonArray visArray || visArray.Count == 0)
            throw new ArgumentException("\"vis\" must be a non-empty array - one entry per VI of the application.");

        var vis = new List<Vi>();
        for (var i = 0; i < visArray.Count; i++)
        {
            var where = $"vis[{i}]";
            if (visArray[i] is not JsonObject v) throw new ArgumentException($"{where} must be an object.");
            RejectUnknown(v, ViKeys, where);

            var path = Str(v, "path", where);
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException($"{where} has no \"path\".");
            where = $"vis[{i}] ({path})";

            var kind = Str(v, "kind", where) ?? KindNew;
            if (!Kinds.Contains(kind))
                throw new ArgumentException($"{where}: kind \"{kind}\" is not one of {string.Join(", ", Kinds)}.");

            var full = System.IO.Path.GetFullPath(System.IO.Path.IsPathRooted(path) ? path : System.IO.Path.Combine(root, path));

            var owner = Str(v, "owner", where);
            vis.Add(new Vi(i, path, full, owner, kind, Str(v, "builder", where),
                Int(v, "panePattern", where),
                Terminals(v, "inputs", where, types, root, isOutput: false, kind == KindNew ? typedefs : null),
                Terminals(v, "outputs", where, types, root, isOutput: true, kind == KindNew ? typedefs : null),
                Calls(v, where))
            {
                // only a VI this build creates can wait for its library: an existing one (DQMH,
                // class providers) lives in one that exists, even where a test names no real path
                OwnerCreatedLater = kind == KindNew && owner is { Length: > 0 } && !OwnerOnDisk(owner, full, root),
            });
        }

        return new Document(Str(top, "application", "the contract"), root, Str(top, "project", "the contract"),
                            Int(top, "panePattern", "the contract"), vis)
        {
            Messages = ParseMessages(top),
            TestAgents = ParseTestAgents(top),
            Types = types,
            Typedefs = typedefs,
            Builders = ParseBuilders(top),
            Classes = ParseClasses(top, root),
            Notes = Str(top, "notes", "the contract"),
        };
    }

    private static Dictionary<string, string> ParseTypedefs(JsonObject top, string root)
    {
        var typedefs = new Dictionary<string, string>(StringComparer.Ordinal);
        if (top["typedefs"] is null) return typedefs;
        if (top["typedefs"] is not JsonObject map)
            throw new ArgumentException("\"typedefs\" must be an object mapping a name of \"types\" to its .ctl path.");
        foreach (var (name, _) in map)
        {
            var ctl = Str(map, name, "typedefs");
            if (ctl is null || !ctl.EndsWith(".ctl", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"typedefs.\"{name}\" must name a .ctl file.");
            typedefs[name] = System.IO.Path.GetFullPath(System.IO.Path.IsPathRooted(ctl) ? ctl : System.IO.Path.Combine(root, ctl));
        }
        return typedefs;
    }

    private static List<ClassEntry> ParseClasses(JsonObject top, string root)
    {
        var classes = new List<ClassEntry>();
        if (top["classes"] is null) return classes;
        if (top["classes"] is not JsonObject map)
            throw new ArgumentException("\"classes\" must be an object mapping a class name to {path, fields, description, parent}.");
        foreach (var (name, value) in map)
        {
            var where = $"classes.\"{name}\"";
            if (value is not JsonObject c) throw new ArgumentException($"{where} must be an object.");
            RejectUnknown(c, ClassKeys, where);
            var path = Str(c, "path", where);
            if (path is null || !string.Equals(System.IO.Path.GetFileName(path), name + ".lvclass", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"{where}: \"path\" must name the class file, ending in \"{name}.lvclass\".");
            var parent = Str(c, "parent", where);
            if (parent is not null && parent.EndsWith(".lvclass", StringComparison.OrdinalIgnoreCase))
                parent = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, parent));
            classes.Add(new ClassEntry(name, System.IO.Path.GetFullPath(System.IO.Path.Combine(root, path)),
                                       Str(c, "fields", where), Str(c, "description", where), parent));
        }
        return classes;
    }

    /// <summary>One class to create: `fields` and the typedef fields as lvai_create_class takes them.</summary>
    internal sealed record ClassJob(ClassEntry Class, string Fields, IReadOnlyDictionary<string, string> TypedefFields, string? ParentFile);

    /// <summary>The contract's classes, a parent before its children. Call it on a contract with no errors.</summary>
    internal static List<ClassJob> ClassJobs(Document doc)
    {
        var jobs = new List<ClassJob>();
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(ClassEntry c)
        {
            if (!done.Add(c.Name)) return;
            var parent = ParentIn(doc, c);
            if (parent is not null) Add(parent);
            var typedefFields = new Dictionary<string, string>(StringComparer.Ordinal);
            var fields = ClassFields(doc, c).Select(f =>
            {
                if (f.Typedef is null) return f.Text;
                typedefFields[f.Label] = f.Typedef;
                return $"typedef.{f.Label}";
            }).ToList();
            jobs.Add(new ClassJob(c, string.Join(",", fields), typedefFields, parent?.File ?? c.Parent));
        }
        foreach (var c in doc.Classes) Add(c);
        return jobs;
    }

    private static ClassEntry? ParentIn(Document doc, ClassEntry c) => c.Parent is null ? null
        : doc.Classes.FirstOrDefault(p => string.Equals(p.Name, c.Parent, StringComparison.OrdinalIgnoreCase)
                                          || string.Equals(p.File, c.Parent, StringComparison.OrdinalIgnoreCase));

    /// <summary>A class's fields: the text for lvai_create_class, and for `@X.Label` with a typedef X its `.ctl`.
    /// `Unknown` is an `@` that names no type of the contract.</summary>
    private static IEnumerable<(string Text, string Label, string? Typedef, bool Unknown)> ClassFields(Document doc, ClassEntry c)
    {
        foreach (var raw in (c.Fields ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (!raw.StartsWith('@')) { yield return (raw, raw, null, false); continue; }
            var name = doc.Types.Keys.Where(k => raw.StartsWith($"@{k}.", StringComparison.Ordinal))
                          .OrderByDescending(k => k.Length).FirstOrDefault();
            if (name is null) { yield return (raw, raw, null, true); continue; }
            var label = raw[(name.Length + 2)..];
            yield return doc.Typedefs.TryGetValue(name, out var ctl)
                ? (raw, label, ctl, false)
                : ($"{ExpandNamed(doc.Types[name], doc.Types, $"types \"{name}\"")}.{label}", label, null, false);
        }
    }

    private static void CheckClasses(Document doc, List<Finding> errors, List<Finding> warnings)
    {
        foreach (var c in doc.Classes)
        {
            foreach (var bad in ClassFields(doc, c).Where(f => f.Unknown))
                errors.Add(new Finding("error", "classField", null, c.Name,
                    $"Field '{bad.Text}' of class {c.Name} names no type of \"types\".", "write \"@<type>.<field name>\""));
            // lvai_create_class separates its fields by commas, so an enum or a cluster comes in as a typedef
            foreach (var bad in ClassFields(doc, c).Where(f => !f.Unknown && f.Typedef is null && f.Text.IndexOfAny([',', '{']) >= 0))
                errors.Add(new Finding("error", "classField", null, c.Name,
                    $"Field '{bad.Label}' of class {c.Name} is an enum, a cluster or the like, and only a typedef can bring that into a class.",
                    "give its type a .ctl in \"typedefs\""));
            if (c.Parent is not null && ParentIn(doc, c) is null && !File.Exists(c.Parent))
                errors.Add(new Finding("error", "classParent", null, c.Name,
                    $"The parent '{c.Parent}' of class {c.Name} is neither a class of this contract nor a file on disk.",
                    "name a class of \"classes\", or the parent's .lvclass"));
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { c.Name };
            for (var up = ParentIn(doc, c); up is not null; up = ParentIn(doc, up))
                if (!seen.Add(up.Name))
                {
                    errors.Add(new Finding("error", "classParent", null, c.Name, $"Class {c.Name} is its own ancestor."));
                    break;
                }
        }
        // a member whose class nobody makes is not stubbed, and its callers wait: said here, not by the stub tool
        foreach (var owner in doc.Vis.Where(v => v.Kind == KindNew && v.IsClassMember && OwnerClassFile(v) is null
                                                 && !doc.Classes.Any(c => v.Owner!.EndsWith(c.Name + ".lvclass", StringComparison.OrdinalIgnoreCase)))
                                 .GroupBy(v => v.Owner!, StringComparer.OrdinalIgnoreCase))
            warnings.Add(new Finding("warning", "classNotThere", null, owner.Key,
                $"{owner.Key} is not on disk and not in \"classes\", so its {owner.Count()} member(s) get no stub and their callers wait.",
                "add it to \"classes\" (path, fields, description, parent); lvai_generate_contract_stubs creates it"));
    }

    private static Dictionary<string, BuilderEntry> ParseBuilders(JsonObject top)
    {
        var builders = new Dictionary<string, BuilderEntry>(StringComparer.OrdinalIgnoreCase);
        if (top["builders"] is null) return builders;
        if (top["builders"] is not JsonObject map)
            throw new ArgumentException("\"builders\" must be an object mapping a builder's name to {agent, notes, folder}.");
        foreach (var (name, value) in map)
        {
            var where = $"builders.\"{name}\"";
            if (value is not JsonObject b) throw new ArgumentException($"{where} must be an object.");
            RejectUnknown(b, BuilderKeys, where);
            builders[name] = new BuilderEntry(Str(b, "agent", where), Str(b, "notes", where), Str(b, "folder", where));
        }
        return builders;
    }

    /// <summary>The typedef a terminal's type names: `@X`, or `array{@X}` - on an array `ctl` is the
    /// ELEMENT's typedef, as in the AIXML. Null for any other literal.</summary>
    private static string? TypedefNamed(string type, IReadOnlyDictionary<string, string> typedefs)
    {
        var t = type.Trim();
        if (t.StartsWith("array{", StringComparison.Ordinal) && t.EndsWith('}')) t = t[6..^1];
        return t.StartsWith('@') && typedefs.TryGetValue(t[1..], out var ctl) ? ctl : null;
    }

    /// <summary>One typedef to create: its type with every name expanded, and the elements of its
    /// cluster (or of its refnum) that are instances of other typedefs of the contract.</summary>
    internal sealed record TypedefJob(string Name, string Ctl, string Type, IReadOnlyDictionary<string, string> Elements);

    /// <summary>
    /// The contract's typedefs in LEVELS: every typedef of a level uses only those of earlier levels,
    /// so a level's can be written side by side. An element `@X.label` at the top of a cluster, or of a
    /// refnum's braces, becomes an instance of X's .ctl; one deeper is expanded.
    /// </summary>
    internal static List<List<TypedefJob>> TypedefLevels(Document doc)
    {
        var level = new Dictionary<string, int>(StringComparer.Ordinal);
        int LevelOf(string name) => level.TryGetValue(name, out var known) ? known
            : level[name] = NamesIn(doc.Types[name], doc.Types).Where(doc.Typedefs.ContainsKey)
                .Select(n => LevelOf(n) + 1).DefaultIfEmpty(0).Max();

        return [.. doc.Typedefs.Keys.Where(doc.Types.ContainsKey).GroupBy(LevelOf).OrderBy(g => g.Key).Select(g => g.Select(name =>
        {
            var raw = doc.Types[name].Trim();
            var elements = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var member in TopLevelMembers(raw))
                if (member.StartsWith('@') && member.LastIndexOf('.') is > 0 and var dot
                    && doc.Typedefs.TryGetValue(member[1..dot], out var ctl))
                    elements[member[(dot + 1)..]] = ctl;
            return new TypedefJob(name, doc.Typedefs[name], ExpandNamed(raw, doc.Types, $"types \"{name}\""), elements);
        }).ToList())];
    }

    /// <summary>The members between the LAST outer braces: a cluster's fields, a `ref{Queue}{...}`'s element.</summary>
    private static IEnumerable<string> TopLevelMembers(string type)
    {
        int open = -1, depth = 0;
        for (var i = 0; i < type.Length; i++)
        {
            if (type[i] == '{' && depth++ == 0) open = i;
            else if (type[i] == '}') depth--;
        }
        if (open < 0 || !type.EndsWith('}') || type.StartsWith("array{", StringComparison.Ordinal)) yield break;
        var start = open + 1;
        for (var i = start; i < type.Length; i++)
        {
            if (type[i] == '{') depth++;
            else if (type[i] == '}' && depth > 0) depth--;
            else if (depth == 0 && (type[i] == ',' || i == type.Length - 1))
            {
                yield return type[start..i].Trim();
                start = i + 1;
            }
        }
    }

    /// <summary>Every named type a literal uses, those its named types use included.</summary>
    private static HashSet<string> NamesIn(string type, IReadOnlyDictionary<string, string> types)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        void Walk(string literal)
        {
            for (var at = literal.IndexOf('@'); at >= 0; at = literal.IndexOf('@', at + 1))
            {
                var rest = literal[(at + 1)..];
                var hit = types.Keys.Where(k => rest.StartsWith(k, StringComparison.Ordinal)
                                                && (rest.Length == k.Length || !IsNameChar(rest[k.Length])))
                               .MaxBy(k => k.Length);
                if (hit is not null && found.Add(hit)) Walk(types[hit]);
            }
        }
        Walk(type);
        return found;
    }

    private static List<TestAgent> ParseTestAgents(JsonObject top)
    {
        if (top["testAgents"] is null) return [];
        if (top["testAgents"] is not JsonArray array)
            throw new ArgumentException("\"testAgents\" must be an array - one entry per agent that tests VIs of this contract.");
        var list = new List<TestAgent>();
        for (var i = 0; i < array.Count; i++)
        {
            var where = $"testAgents[{i}]";
            if (array[i] is not JsonObject t) throw new ArgumentException($"{where} must be an object.");
            RejectUnknown(t, TestAgentKeys, where);
            var builder = Str(t, "builder", where);
            if (string.IsNullOrWhiteSpace(builder)) throw new ArgumentException($"{where} has no \"builder\": the test agent's name.");
            var writes = t["writes"] is null ? [] : VisNamed(t, "writes", where);
            list.Add(new TestAgent(builder.Trim(), VisNamed(t, "tests", where), [.. writes.Select(TestViFile)]));
        }
        return list;
    }

    internal static string TestViFile(string name)
    {
        var file = name.Replace('/', '\\').Split('\\')[^1];
        return file.EndsWith(".vi", StringComparison.OrdinalIgnoreCase) ? file : file + ".vi";
    }

    /// <summary>The contract VIs the test agent of this name tests; empty for any other name.</summary>
    internal static List<Vi> SubjectsOf(Document doc, string builder)
    {
        var byQualified = QualifiedIndex(doc);
        return [.. doc.TestAgents.Where(t => string.Equals(t.Builder, builder, StringComparison.OrdinalIgnoreCase))
            .SelectMany(t => t.Tests).Select(n => Resolve(doc, byQualified, n))
            .Where(h => h is { Count: 1 }).Select(h => h![0]).DistinctBy(v => v.Index).OrderBy(v => v.Index)];
    }

    private static List<Message> ParseMessages(JsonObject top)
    {
        if (top["messages"] is null) return [];
        if (top["messages"] is not JsonArray array)
            throw new ArgumentException("\"messages\" must be an array - one entry per message one VI sends and another handles.");

        var list = new List<Message>();
        for (var i = 0; i < array.Count; i++)
        {
            var where = $"messages[{i}]";
            if (array[i] is not JsonObject m) throw new ArgumentException($"{where} must be an object.");
            RejectUnknown(m, MessageKeys, where);
            var name = Str(m, "name", where);
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException($"{where} has no \"name\".");
            where = $"messages[{i}] ({name})";

            // `data` and `when` are REQUIRED: they are what the entry is for. "none" is an answer.
            var data = Str(m, "data", where);
            if (string.IsNullOrWhiteSpace(data))
                throw new ArgumentException($"{where} has no \"data\": say what the message's data carries " +
                                            "(\"none\" when it carries nothing, so the handler ignores it).");
            var when = Str(m, "when", where);
            if (string.IsNullOrWhiteSpace(when))
                throw new ArgumentException($"{where} has no \"when\": say on what the sender sends it " +
                                            "(\"Card Simulator changes to TRUE\", not \"on Card Simulator\").");

            list.Add(new Message(i, name.Trim(), data.Trim(), when.Trim(),
                VisNamed(m, "sentBy", where), VisNamed(m, "handledBy", where), Str(m, "effect", where)));
        }
        return list;
    }

    /// <summary>One VI name, or an array of them - as a `calls` entry names a VI.</summary>
    private static List<string> VisNamed(JsonObject m, string key, string where) =>
        m[key] switch
        {
            null => throw new ArgumentException($"{where} has no \"{key}\": name the VI as a call names it."),
            JsonValue v when v.TryGetValue<string>(out var s) && s.Trim().Length > 0 => [s.Trim()],
            JsonArray a when a.Count > 0 => [.. a.Select((x, j) => x is JsonValue xv && xv.TryGetValue<string>(out var s) && s.Trim().Length > 0
                ? s.Trim()
                : throw new ArgumentException($"{where}.{key}[{j}] must be a non-empty VI name."))],
            _ => throw new ArgumentException($"{where}: \"{key}\" must be a VI name or a non-empty array of them."),
        };

    /// <summary>
    /// Whether the owner exists: a `.lvlib` named by its file name, found in the VI's folder or one
    /// above it, or anywhere under the root. A class, or an owner written as a qualified chain
    /// (`A.lvlib:B.lvclass`), is taken as existing - only a plain library is created after a build.
    /// </summary>
    internal static bool OwnerOnDisk(string owner, string viFullPath, string root)
    {
        if (!owner.EndsWith(".lvlib", StringComparison.OrdinalIgnoreCase) || owner.Contains(':')
            || owner.IndexOfAny(['\\', '/']) >= 0)
            return true;
        try
        {
            for (var dir = System.IO.Path.GetDirectoryName(viFullPath); dir is not null;
                 dir = System.IO.Path.GetDirectoryName(dir))
                if (File.Exists(System.IO.Path.Combine(dir, owner))) return true;
            return Directory.Exists(root) && Directory.EnumerateFiles(root, owner, new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                MaxRecursionDepth = 8,
            }).Any();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    private static List<Terminal> Terminals(JsonObject v, string key, string where,
                                            IReadOnlyDictionary<string, string> types, string root, bool isOutput,
                                            IReadOnlyDictionary<string, string>? typedefs)
    {
        if (v[key] is null) return [];
        if (v[key] is not JsonArray array) throw new ArgumentException($"{where}: \"{key}\" must be an array.");

        var list = new List<Terminal>();
        for (var i = 0; i < array.Count; i++)
        {
            var at = $"{where}.{key}[{i}]";
            if (array[i] is not JsonObject t) throw new ArgumentException($"{at} must be an object.");
            RejectUnknown(t, TerminalKeys, at);

            var name = Str(t, "name", at);
            if (string.IsNullOrEmpty(name)) throw new ArgumentException($"{at} has no \"name\".");

            var type = ExpandNamed(Str(t, "type", at) ?? "", types, $"{at} ('{name}')");

            var ctl = Str(t, "ctl", at) is { Length: > 0 } c
                ? System.IO.Path.GetFullPath(System.IO.Path.IsPathRooted(c) ? c : System.IO.Path.Combine(root, c))
                : typedefs is null ? null : TypedefNamed(Str(t, "type", at) ?? "", typedefs);
            if (ctl is not null && !ctl.EndsWith(".ctl", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"{at} ('{name}'): \"ctl\" must name a .ctl file.");

            var cls = Str(t, "class", at) is { Length: > 0 } k
                ? System.IO.Path.GetFullPath(System.IO.Path.IsPathRooted(k) ? k : System.IO.Path.Combine(root, k))
                : null;
            if (cls is not null && !cls.EndsWith(".lvclass", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"{at} ('{name}'): \"class\" must name a .lvclass file.");
            if (cls is not null && !type.Contains("UDClassInst", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"{at} ('{name}'): \"class\" belongs on a ref{{UDClassInst}} terminal, not on {type}.");

            list.Add(new Terminal(name, type, Int(t, "conIdx", at), Str(t, "connection", at), isOutput, ctl, cls));
        }
        return list;
    }

    /// <summary>
    /// Every `@Name` in a type literal replaced by its entry in "types" - ANYWHERE in it, and in
    /// the entries themselves: `array{@Sample}`, `cluster{@Range.range,int32.n}`. Until
    /// 2026-11-29 only a type that WAS `@Name` was resolved, and verify compared a nested one as
    /// text (field report 2026-11-28). The longest defined name wins, so `@Range` and
    /// `@Range Limits` can both exist.
    /// </summary>
    internal static string ExpandNamed(string type, IReadOnlyDictionary<string, string> types,
                                       string where, int depth = 0)
    {
        if (!type.Contains('@')) return type;
        if (depth > 16)
            throw new ArgumentException($"{where}: the named types refer to each other in a cycle.");
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < type.Length; i++)
        {
            if (type[i] != '@') { sb.Append(type[i]); continue; }
            var rest = type.AsSpan(i + 1);
            string? hit = null;
            foreach (var key in types.Keys)
                if (rest.StartsWith(key, StringComparison.Ordinal) && (hit is null || key.Length > hit.Length)
                    && (rest.Length == key.Length || !IsNameChar(rest[key.Length])))
                    hit = key;
            if (hit is null)
            {
                var end = 0;
                while (end < rest.Length && IsNameChar(rest[end])) end++;
                throw new ArgumentException(
                    $"{where} names type \"@{rest[..end].ToString()}\", which \"types\" does not define.");
            }
            sb.Append(ExpandNamed(types[hit], types, where, depth + 1));
            i += hit.Length;
        }
        return sb.ToString();
    }

    // a name ends at the type grammar's punctuation: `.label`, `,`, `{`, `}`
    private static bool IsNameChar(char c) => c is not ('.' or ',' or '{' or '}' or '[' or ']');

    private static List<string> Calls(JsonObject v, string where)
    {
        if (v["calls"] is null) return [];
        if (v["calls"] is not JsonArray array) throw new ArgumentException($"{where}: \"calls\" must be an array of VI names.");
        return [.. array.Select((c, i) => c is JsonValue value && value.TryGetValue<string>(out var s) && s.Length > 0
            ? s
            : throw new ArgumentException($"{where}.calls[{i}] must be a non-empty string."))];
    }

    private static void RejectUnknown(JsonObject o, string[] accepted, string where)
    {
        foreach (var (key, _) in o)
            if (!accepted.Contains(key))
                throw new ArgumentException(
                    $"{where} carries \"{key}\", which is not a contract key. Accepted: {string.Join(", ", accepted)}.");
    }

    private static string? Str(JsonObject o, string key, string where) =>
        o[key] switch
        {
            null => null,
            JsonValue v when v.TryGetValue<string>(out var s) => s,
            _ => throw new ArgumentException($"{where}: \"{key}\" must be a string."),
        };

    private static int? Int(JsonObject o, string key, string where) =>
        o[key] switch
        {
            null => null,
            JsonValue v when v.TryGetValue<int>(out var n) => n,
            _ => throw new ArgumentException($"{where}: \"{key}\" must be an integer."),
        };

    // ------------------------------------------------------------------ checking

    /// <summary>The checks that need no LabVIEW, and the build order.</summary>
    internal sealed record PlanResult(
        IReadOnlyList<Finding> Errors,
        IReadOnlyList<Finding> Warnings,
        IReadOnlyList<IReadOnlyList<Vi>> Waves,
        IReadOnlyDictionary<int, int> PatternOf);

    /// <param name="stationPattern">The station's DefaultConPane, or null when unknown.</param>
    /// <param name="installationVi">Where a file name exists in vi.lib/user.lib/instr.lib, or null.</param>
    public static PlanResult Plan(Document doc, int? stationPattern, Func<string, string?>? installationVi = null)
    {
        var errors = new List<Finding>();
        var warnings = new List<Finding>();
        var patternOf = new Dictionary<int, int>();

        // ---- one file, one entry; one file name, one meaning for a bare call
        foreach (var twice in doc.Vis.GroupBy(v => v.FullPath, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            errors.Add(new Finding("error", "duplicatePath", twice.First().Path, null,
                $"{twice.Count()} entries name the same file."));

        foreach (var same in doc.Vis.GroupBy(v => v.FileName, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            // a VI whose library comes after the build is loose while it is built
            var loose = same.Where(v => v.Owner is null || v.OwnerCreatedLater).ToList();
            if (loose.Count > 1)
                errors.Add(new Finding("error", "sameFileNameTwice", same.Key, null,
                    $"{loose.Count} loose VIs are called '{same.Key}' ({string.Join(", ", loose.Select(v => v.Path))}). " +
                    "LabVIEW holds one VI per name in memory - the second answers Error 1051.",
                    "rename one of them"));
            else
                warnings.Add(new Finding("warning", "sameFileName", same.Key, null,
                    $"'{same.Key}' is {string.Join(" and ", same.Select(v => v.QualifiedName + " (" + v.Path + ")"))}. " +
                    "A Call by the BARE name can link to the wrong one - measured on the ATM build: a test's " +
                    "`Deposit.vi` linked to the DQMH module's request VI and failed with Error 403681.",
                    RenameLoose(same)));
        }

        // ---- one qualified name, one file (issue #218): two files under one owner-qualified name -
        // `Device.lvlib:Read.vi` and `device.lvlib:Read.vi`, LabVIEW's names are case-insensitive -
        // made every lookup take the FIRST entry, so the contract's ORDER chose which file verify read
        foreach (var same in doc.Vis.Where(v => v.Owner is { Length: > 0 })
                                    .GroupBy(v => v.QualifiedName, StringComparer.OrdinalIgnoreCase)
                                    .Where(g => g.Select(v => v.FullPath).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1))
            errors.Add(new Finding("error", "duplicateQualifiedName", same.Key, null,
                $"{same.Count()} entries are called '{same.Key}': {string.Join(" and ", same.Select(v => v.Path))}. " +
                "LabVIEW holds one VI per qualified name, and a call or a verify by this name cannot tell them apart.",
                "rename one of them, or give it another owner"));

        // ---- calls: every one resolves to exactly one entry, or is named as external
        var byQualified = QualifiedIndex(doc);
        var edges = doc.Vis.ToDictionary(v => v.Index, _ => new HashSet<int>());
        foreach (var vi in doc.Vis)
        {
            foreach (var call in vi.Calls)
            {
                if (Resolve(doc, byQualified, call) is { } hit)
                {
                    if (hit.Count == 1)
                    {
                        if (hit[0].Index == vi.Index)
                            errors.Add(new Finding("error", "callsItself", vi.Path, null, $"'{call}' is this VI."));
                        else edges[vi.Index].Add(hit[0].Index);
                    }
                    else
                        errors.Add(new Finding("error", "ambiguousCall", vi.Path, null,
                            $"'{call}' matches {string.Join(" and ", hit.Select(h => $"{h.QualifiedName} ({h.Path})"))}.",
                            hit.Any(h => h.Owner is null)
                                ? RenameLoose(hit)
                                : "name the callee by its qualified name: " + string.Join(" or ", hit.Select(h => h.QualifiedName))));
                }
                else
                    warnings.Add(new Finding("warning", "externalCall", vi.Path, null,
                        $"'{call}' is not a VI of this contract - taken as an installation or vendor VI and not checked."));
            }
        }

        // ---- messages: one name, one entry; every sender and handler a VI of the contract
        foreach (var twice in doc.Messages.GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            errors.Add(new Finding("error", "duplicateMessage", null, twice.Key,
                $"{twice.Count()} entries of \"messages\" are called '{twice.Key}'. Sender and handler would read different ones.",
                "one entry per message, with every sender in its sentBy"));
        foreach (var message in doc.Messages)
            foreach (var (role, names) in new[] { ("sentBy", message.SentBy), ("handledBy", message.HandledBy) })
                foreach (var name in names)
                {
                    var hit = Resolve(doc, byQualified, name);
                    if (hit is null)
                        errors.Add(new Finding("error", "messageVi", null, message.Name,
                            $"{role} '{name}' is not a VI of this contract. The entry reaches a builder only through a VI it builds.",
                            "name the VI as a call names it"));
                    else if (hit.Count > 1)
                        errors.Add(new Finding("error", "messageVi", null, message.Name,
                            $"{role} '{name}' matches {string.Join(" and ", hit.Select(h => $"{h.QualifiedName} ({h.Path})"))}.",
                            "name it by its qualified name or its path"));
                }

        // ---- test agents: every VI they test one of the contract
        foreach (var agent in doc.TestAgents)
            foreach (var name in agent.Tests)
                if (Resolve(doc, byQualified, name) is not { Count: 1 } hit)
                    errors.Add(new Finding("error", "testedVi", null, agent.Builder,
                        $"testAgents '{agent.Builder}' tests '{name}', which " +
                        (Resolve(doc, byQualified, name) is null ? "is not a VI of this contract." : "matches several of its VIs."),
                        "name the VI as a call names it"));

        // ---- test VIs of one file name in two suites: LabVIEW holds one VI per name, so the second is
        // refused while the first is loaded (ATM run 45: three agents wrote `Test Deposit.vi` and kin)
        foreach (var twice in doc.TestAgents.SelectMany(t => t.Writes.Distinct(StringComparer.OrdinalIgnoreCase)
                                     .Select(w => (Name: w, By: $"test agent '{t.Builder}'")))
                     .Concat(doc.Vis.Where(v => v.Owner is null || v.OwnerCreatedLater)
                                    .Select(v => (Name: v.FileName, By: $"the contract's {v.Path}")))
                     .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                     .Where(g => g.Count() > 1 && g.Any(x => x.By.StartsWith("test agent", StringComparison.Ordinal))))
            errors.Add(new Finding("error", "testViNameTwice", null, twice.Key,
                $"'{twice.Key}' is written by {string.Join(" and by ", twice.Select(x => x.By))}. LabVIEW holds one VI of a name.",
                "put the suite into the name: \"Test Session Deposit.vi\""));
        if (doc.TestAgents.Count > 1 && doc.TestAgents.Where(t => t.Writes.Count == 0).Select(t => t.Builder).ToList() is { Count: > 0 } unnamed)
            warnings.Add(new Finding("warning", "testVisNotNamed", null, string.Join(", ", unnamed),
                $"{doc.TestAgents.Count} test agents write side by side, and {string.Join(", ", unnamed)} does not say which test " +
                "VIs it writes, so two of one name are not seen here.",
                "list them as \"writes\", or have each agent put its suite's name into every test VI's name"));

        CheckTypes(doc, errors);
        CheckClasses(doc, errors, warnings);

        // ---- the pane of every VI this build creates
        foreach (var vi in doc.Vis)
        {
            var pattern = EffectivePattern(vi, doc, stationPattern, out var widenedFrom);
            if (widenedFrom is { } station)
            {
                var used = vi.Terminals.Where(t => t.ConIdx is not null).Select(t => t.ConIdx!.Value).ToList();
                warnings.Add(new Finding("warning", "patternWidened", vi.Path, null,
                    $"conIdx {string.Join(", ", ConnectorPane.ConIdxNotOnPattern(used, station))} are not slots " +
                    $"of {station}, so the generator puts this VI on {WidenedPattern}; checked against that.",
                    $"write \"panePattern\": {WidenedPattern} on the entry to say so"));
            }
            if (pattern is { } p) patternOf[vi.Index] = p;

            CheckNames(vi, errors);
            if (vi.Kind == KindNew) CheckNewVi(vi, pattern, errors, warnings);

            if ((vi.Owner is null || vi.OwnerCreatedLater) && installationVi?.Invoke(vi.FileName) is { } namesake)
                warnings.Add(new Finding("warning", "installationNamesake", vi.Path, null,
                    $"The installation has a VI of the same name: {namesake}. A bare-name Call may resolve to it.",
                    "rename the VI"));
        }

        // ---- a library made after the build: said ONCE per library. One warning per VI was 10 of the 12 k
        // characters of a plan (Boiler, 2026-12-31), and nothing in it differed but the name.
        foreach (var later in doc.Vis.Where(v => v.OwnerCreatedLater).GroupBy(v => v.Owner!, StringComparer.OrdinalIgnoreCase))
            warnings.Add(new Finding("warning", "ownerCreatedLater", null, later.Key,
                $"{later.Key} does not exist yet, so its {later.Count()} VI(s) are LOOSE during the build: stubbed, built and " +
                $"called by their bare names ('{later.First().FileName}'). Each becomes {later.Key}:<name> when the library is " +
                "created after the last agent (lvai_finish_build).",
                "nothing to do if that library is created after the build; otherwise create it first"));

        // ---- one builder, one output directory (CLAUDE.md, "ONE AGENT, ONE OUTPUT DIRECTORY")
        foreach (var dir in doc.Vis.Where(v => v.Builder is not null && v.Kind is KindNew or KindTest)
                                   .GroupBy(v => System.IO.Path.GetDirectoryName(v.FullPath) ?? "", StringComparer.OrdinalIgnoreCase))
        {
            var builders = dir.Select(v => v.Builder!).Distinct(StringComparer.Ordinal).ToList();
            if (builders.Count > 1)
                warnings.Add(new Finding("warning", "sharedOutputDirectory", null, null,
                    $"Builders {string.Join(", ", builders)} all write into '{dir.Key}'. Two agents in one folder have " +
                    "overwritten each other's files before.",
                    "give each builder its own folder"));
        }

        var waves = Waves(doc, edges, errors);
        return new PlanResult(errors, warnings, waves, patternOf);
    }

    /// <summary>
    /// The connector pane PATTERN the VI ends up on: its own, a class member's 4815, the
    /// contract's, else the station's - widened to <see cref="WidenedPattern"/> when a conIdx is
    /// not a slot of the station's, as the generator widens it by itself (measured 2026-09-25,
    /// conIdx up to 19 came out on 4834; CLAUDE.md). The ATM build's Find Account.vi and ATM
    /// Step.vi are both on 4834 that way. <paramref name="widenedFrom"/> is the station pattern
    /// when it was widened. A contract STUB must land on this same pattern: a caller linked to a
    /// stub on another pattern is "Bad linkage" once the real VI replaces it (CLAUDE.md, "a
    /// wrong-looking pane is often the PATTERN").
    /// </summary>
    internal static int? EffectivePattern(Vi vi, Document doc, int? stationPattern, out int? widenedFrom)
    {
        widenedFrom = null;
        var pattern = vi.PanePattern ?? (vi.IsClassMember ? 4815 : doc.PanePattern ?? stationPattern);
        if (vi.PanePattern is null && !vi.IsClassMember && pattern is { } station &&
            vi.Kind == KindNew && vi.Terminals.Any(t => t.ConIdx is not null))
        {
            var used = vi.Terminals.Where(t => t.ConIdx is not null).Select(t => t.ConIdx!.Value).ToList();
            if (ConnectorPane.ConIdxNotOnPattern(used, station).Count > 0 &&
                ConnectorPane.ConIdxNotOnPattern(used, WidenedPattern).Count == 0)
            {
                widenedFrom = station;
                return WidenedPattern;
            }
        }
        return pattern;
    }

    // ------------------------------------------------------------------ stubs

    /// <summary>
    /// Why no contract STUB is written for this VI, or null when one may be. A stub is a VI with
    /// the contract's pane and no logic, written before the builders start, so a CALLER can be
    /// composed against it at once and every builder of the application runs in parallel - the
    /// real VI later replaces the stub at the same path, and the caller's link holds (measured
    /// 2026-12-07, docs/build-contract.md §9). Only what that measurement covered is stubbed.
    /// </summary>
    internal static string? StubRefusal(Vi vi)
    {
        if (vi.Kind != KindNew)
            return $"kind \"{vi.Kind}\": only a VI this build creates from scratch is stubbed";
        if (vi.IsLibraryMember)
        {
            if (vi.Owner!.Contains(':'))
                return $"owned by {vi.Owner}: a member of a nested library as a stub is not measured";
            if (OwnerLibraryFile(vi) is null)
                return $"{vi.Owner} is not in the VI's folder or above it";
        }
        if (vi.IsClassMember)
        {
            if (vi.Owner!.Split(':').Length > 2)
                return $"owned by {vi.Owner}: a class nested deeper than one library as a stub is not measured";
            if (OwnerClassFile(vi) is null)
                return $"{vi.Owner} is not in the VI's folder or the {ClassLevelsUp} above it: create the class " +
                       "before the stubs (the stub is composed as its member and listed in it)";
        }
        foreach (var t in vi.Terminals.Where(t => t.IsClassObject))
        {
            var cls = ClassFileOf(vi, t);
            if (cls is null)
                return $"terminal '{t.Name}' is a class object of no named class: write \"class\" on it";
            if (!File.Exists(cls))
                return $"terminal '{t.Name}': {cls} does not exist yet - create the class before the stubs";
        }
        if (vi.Terminals.FirstOrDefault(t => t.Type.Length == 0) is { } untyped)
            return $"terminal '{untyped.Name}' has no type";
        return null;
    }

    /// <summary>How many folders above a member the composer and the listing look for its class.</summary>
    private const int ClassLevelsUp = 3;

    /// <summary>
    /// A class member's own class file: its owner (a plain `X.lvclass`) in the VI's folder or up to
    /// <see cref="ClassLevelsUp"/> above it - where the composer and <c>ClassMemberListing</c> look.
    /// </summary>
    internal static string? OwnerClassFile(Vi vi)
    {
        if (!vi.IsClassMember) return null;
        var parts = vi.Owner!.Split(':');
        if (parts.Length > 2) return null;
        return Near(vi.FullPath, parts[^1], ClassLevelsUp);
    }

    /// <summary>
    /// An EXISTING library member's library: its owner (a plain `X.lvlib`) in the VI's folder or one
    /// above it. A library that does not exist is `OwnerCreatedLater` and never reaches here.
    /// </summary>
    internal static string? OwnerLibraryFile(Vi vi) =>
        vi.IsLibraryMember && !vi.Owner!.Contains(':') ? Near(vi.FullPath, vi.Owner, int.MaxValue) : null;

    private static string? Near(string viPath, string file, int levelsUp)
    {
        var dir = System.IO.Path.GetDirectoryName(viPath);
        for (var level = 0; dir is not null && level <= levelsUp; level++, dir = System.IO.Path.GetDirectoryName(dir))
        {
            var candidate = System.IO.Path.Combine(dir, file);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>
    /// The class a class-object terminal carries: its `class`, else - on a class member - the
    /// owner's class. Null when neither names one.
    /// </summary>
    internal static string? ClassFileOf(Vi vi, Terminal t) =>
        t.Class ?? (vi.IsClassMember ? OwnerClassFile(vi) : null);

    /// <summary>Line of the stub's diagram comment (under 45 chars).</summary>
    public const string StubComment = "Contract stub - its builder replaces it";

    /// <summary>
    /// How a stub's VI description begins - and how a stub FILE is recognised: LabVIEW keeps the VI
    /// description as plain text in the file (unlike the compressed diagram), so a byte search
    /// needs neither LabVIEW nor pylabview.
    /// </summary>
    public const string StubDescriptionPrefix = "Contract stub of ";

    /// <summary>
    /// Whether the file at <paramref name="viPath"/> is a contract stub. lvai_generate_vi treats
    /// one as a NEW VI: a stub is a placeholder for the builder's first version, so the new-VI pane
    /// rules apply to that version and nothing of the stub is kept.
    /// </summary>
    internal static bool IsStubFile(string viPath)
    {
        try
        {
            var info = File.Info(viPath);
            if (!info.Exists || info.Length > 256 * 1024) return false;   // a stub is a few KB
            var bytes = File.ReadAllBytes(viPath);
            var marker = System.Text.Encoding.ASCII.GetBytes(StubDescriptionPrefix);
            return bytes.AsSpan().IndexOf(marker) >= 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// The stub as AIXML: every pane terminal of the contract entry with its name, type, conIdx and
    /// connection, at the type's default value, and nothing else - except `error in` wired to
    /// `error out`, so a caller run against the stub passes its error chain on. Outputs are left
    /// unwired: their default is what the stub answers.
    /// </summary>
    internal static string StubAixml(Vi vi)
    {
        const int uidBase = 4200;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        // a CLASS MEMBER is composed as its member (`X.lvclass\3AM.vi`, LIBN written by the composer)
        // and then listed in the class by the tool; measured 2026-12-08, docs/build-contract.md §9f
        // A LIBRARY member's stub is composed LOOSE and then joins its library through the file route
        // of lvai_add_to_library, which writes what LabVIEW's add writes; the builder's VI over it
        // keeps the membership (LibraryMembership). Measured the same day, §9g.
        var name = vi.IsClassMember ? vi.Owner!.Replace(":", @"\3A") + @"\3A" + vi.FileName : vi.FileName;
        sb.Append("<VI _name=\"").Append(Xml(name)).Append("\" description=\"")
          .Append(StubDescriptionPrefix).Append(Xml(vi.FileName))
          .Append(": the pane of build-contract.json and no logic. Its builder replaces it.")
          .AppendLine("\">");

        var errorIn = vi.Inputs.FirstOrDefault(t => t.Name == "error in" && Normalise(t.Type) == Normalise(ErrorClusterType));
        var errorOut = vi.Outputs.FirstOrDefault(t => t.Name == "error out" && Normalise(t.Type) == Normalise(ErrorClusterType));
        var chain = errorIn is not null && errorOut is not null;
        // the CLASS wire runs through as the error chain does: the first class input into the first
        // class output of the same class, so a caller's object passes the stub unchanged
        var classIn = vi.Inputs.FirstOrDefault(t => t.IsClassObject);
        var classOut = classIn is null ? null
            : vi.Outputs.FirstOrDefault(t => t.IsClassObject && SameClassFile(ClassFileOf(vi, t), ClassFileOf(vi, classIn)));

        var uid = uidBase;
        var errorInUid = 0;
        var classInUid = 0;
        foreach (var t in vi.Inputs)
        {
            var id = uid++;
            var wired = (chain && ReferenceEquals(t, errorIn)) || (classOut is not null && ReferenceEquals(t, classIn));
            if (chain && ReferenceEquals(t, errorIn)) errorInUid = id;
            if (classOut is not null && ReferenceEquals(t, classIn)) classInUid = id;
            sb.Append("  <Control _name=\"").Append(Xml(t.Name)).Append('"').Append(Pane(t)).Append(Ctl(t)).Append(Cls(vi, t))
              .Append(" description=\"\" outputs=\"value:").Append(wired ? $"{id}.value" : "")
              .Append("\" type=\"").Append(Xml(t.Type)).Append("\" uid=\"").Append(id)
              .AppendLine("\" uid_parent=\"root\" value=\"\"/>");
        }
        sb.Append("  <FreeLabel comment=\"").Append(StubComment).Append("\" uid=\"").Append(uid++)
          .AppendLine("\" uid_parent=\"root\"/>");
        foreach (var t in vi.Outputs)
        {
            var id = uid++;
            var source = chain && ReferenceEquals(t, errorOut) ? errorInUid
                       : classOut is not null && ReferenceEquals(t, classOut) ? classInUid : 0;
            sb.Append("  <Indicator _name=\"").Append(Xml(t.Name)).Append('"').Append(Pane(t)).Append(Ctl(t)).Append(Cls(vi, t))
              .Append(" description=\"\" inputs=\"value:").Append(source != 0 ? $"{source}.value" : "")
              .Append("\" type=\"").Append(Xml(t.Type)).Append("\" uid=\"").Append(id)
              .AppendLine("\" uid_parent=\"root\" value=\"\"/>");
        }
        sb.AppendLine("</VI>");
        return sb.ToString();

        // an omitted connection is written omitted: LabVIEW then makes it required, exactly as
        // the builder's VI from the same entry will be (plan refuses that for an output)
        static string Pane(Terminal t) =>
            (t.ConIdx is { } c ? $" conIdx=\"{c}\"" : "") +
            (t.Connection is { Length: > 0 } k ? $" connection=\"{k}\"" : "");

        // a typedef the contract names is written BOUND when its .ctl exists (the composer binds it
        // in the file, a library's too; an array typedef it reports typedefNotBound, and the
        // stub stays a plain copy - which the coercion-dot file route then recognises as drift)
        static string Ctl(Terminal t) =>
            t.Ctl is { } c && File.Exists(c) ? $" ctl=\"{Xml(c).Replace(@"\", @"\5C")}\"" : "";

        // a class object names its class by full path (the composer resolves a path anywhere)
        static string Cls(Vi vi, Terminal t) =>
            t.IsClassObject && ClassFileOf(vi, t) is { } c ? $" class=\"{Xml(c).Replace(@"\", @"\5C")}\"" : "";

        static bool SameClassFile(string? a, string? b) =>
            a is not null && b is not null && string.Equals(System.IO.Path.GetFileName(a), System.IO.Path.GetFileName(b),
                                                            StringComparison.OrdinalIgnoreCase);

        static string Xml(string text) =>
            text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
    }

    /// <summary>
    /// The entries a call names: by qualified name first, then by bare file name. Null when it
    /// names none of them. A bare name matching an owned VI AND a loose one is ambiguous.
    /// </summary>
    internal static IReadOnlyList<Vi>? Resolve(Document doc, ILookup<string, Vi> byQualified, string call)
    {
        // A LITERAL path first: `Meter.lvlib\3ARead.vi` is a Windows path whose separator and the
        // file name's first two characters spell AIXML's escaped colon, so decoding it first
        // silently picked another entry, `Meter.lvlib:Read.vi` (issue #229). When the literal path
        // names an entry and the decoded name names a DIFFERENT one, both are answered: the caller
        // reports the selector as ambiguous instead of switching entries.
        var raw = call.Trim();
        if (raw.Contains(@"\3A", StringComparison.Ordinal) && ByPath(doc, raw) is { Count: > 0 } literal)
        {
            var decoded = ResolveDecoded(doc, byQualified, raw);
            if (decoded is null || decoded.All(literal.Contains)) return literal;
            return [.. literal, .. decoded.Where(v => !literal.Contains(v))];
        }
        return ResolveDecoded(doc, byQualified, raw);
    }

    /// <summary>
    /// Every contract VI that <paramref name="builder"/>'s VIs reach through `calls`, through other
    /// VIs too, without the builder's own. A call that names no entry (a palette VI) or several is
    /// left out: `plan` reports it.
    ///
    /// DYNAMIC DISPATCH (2026-12-25): a call names ONE method, and what runs is an override of it, or the method
    /// an override passes on to with Call Parent Class Method. `calls` names neither, so `ready` came while they
    /// were still stubs. With <paramref name="classOf"/> - a member's class file and the classes above it, from
    /// the files - both are reached too, and <paramref name="reachedAs"/> says why. A same-named member whose
    /// class does not exist yet counts: nothing shows that it is no override.
    /// </summary>
    internal static List<Vi> CalleesOf(Document doc, string builder, Func<Vi, (string? File, IReadOnlyList<string> Above)>? classOf = null,
                                       IDictionary<int, string>? reachedAs = null)
    {
        var byQualified = QualifiedIndex(doc);
        bool Own(Vi v) => string.Equals(v.Builder, builder, StringComparison.OrdinalIgnoreCase);
        var found = new Dictionary<int, Vi>();
        var open = new Queue<Vi>(doc.Vis.Where(Own));
        // a test agent waits for what it tests, and for all that reaches
        foreach (var subject in SubjectsOf(doc, builder)) Called(subject);
        while (open.TryDequeue(out var caller))
        {
            foreach (var call in caller.Calls)
                if (Resolve(doc, byQualified, call) is { Count: 1 } hit) Called(hit[0]);
            foreach (var parent in Namesakes(caller))
                if (Is(classOf!(parent).File, classOf(caller).Above) && found.TryAdd(parent.Index, parent))
                {
                    reachedAs?.TryAdd(parent.Index, $"the method {caller.QualifiedName} overrides");
                    open.Enqueue(parent);
                }
        }
        return [.. found.Values.Where(v => !Own(v)).OrderBy(v => v.Index)];

        void Called(Vi vi)
        {
            if (found.TryAdd(vi.Index, vi)) open.Enqueue(vi);
            foreach (var child in Namesakes(vi))
            {
                var its = classOf!(child);
                if (its.File is not null && !Is(classOf(vi).File, its.Above)) continue;
                if (!found.TryAdd(child.Index, child)) continue;
                reachedAs?.TryAdd(child.Index, its.File is null
                    ? $"may override {vi.QualifiedName}: its class file does not exist yet"
                    : $"an override of {vi.QualifiedName}");
                open.Enqueue(child);
            }
        }
        IEnumerable<Vi> Namesakes(Vi vi) => classOf is null || !vi.IsClassMember ? [] : doc.Vis.Where(v =>
            v.Index != vi.Index && v.IsClassMember && string.Equals(v.FileName, vi.FileName, StringComparison.OrdinalIgnoreCase));
        static bool Is(string? file, IReadOnlyList<string> above) =>
            file is not null && above.Contains(file, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The entries whose path is <paramref name="path"/>, relative to the contract or absolute.</summary>
    private static List<Vi> ByPath(Document doc, string path)
    {
        string full;
        try
        {
            full = System.IO.Path.GetFullPath(System.IO.Path.IsPathRooted(path) ? path : System.IO.Path.Combine(doc.Root, path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or System.IO.PathTooLongException)
        {
            return [];
        }
        return doc.Vis.Where(v => string.Equals(v.FullPath, full, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private static IReadOnlyList<Vi>? ResolveDecoded(Document doc, ILookup<string, Vi> byQualified, string call)
    {
        var name = call.Replace(@"\3A", ":", StringComparison.Ordinal).Trim();
        if (name.Contains('\\') || name.Contains('/'))
            return ByPath(doc, name) is { Count: > 0 } byPath ? byPath : null;
        // EVERY entry of that name: two files under one qualified name are ambiguous, never the
        // first of them (issue #218; the plan refuses such a contract as duplicateQualifiedName)
        if (name.Contains(':')) return byQualified[name].ToList() is { Count: > 0 } q ? q : null;

        var bare = doc.Vis.Where(v => string.Equals(v.FileName, name, StringComparison.OrdinalIgnoreCase)).ToList();
        return bare.Count > 0 ? bare : null;
    }

    /// <summary>Every entry by its qualified name, case-insensitive - all of them, for <see cref="Resolve"/>.</summary>
    internal static ILookup<string, Vi> QualifiedIndex(Document doc) =>
        doc.Vis.ToLookup(v => v.QualifiedName, StringComparer.OrdinalIgnoreCase);

    /// <summary>What a selector that matches several entries is told to write instead.</summary>
    internal static string AmbiguityHint(string name) =>
        name.Contains(@"\3A", StringComparison.Ordinal)
            ? @"ambiguous - read literally it is one entry's path, and with \3A read as ':' it names another " +
              "entry (or several entries share that qualified name); write a path with '/' or a qualified name with ':'"
            : name.Replace(@"\3A", ":", StringComparison.Ordinal).Contains(':')
            ? "ambiguous - several entries carry this qualified name; name it by its path"
            : "ambiguous - name it by its qualified name or its path";

    /// <summary>
    /// The fix for a loose VI sharing its file name with an owned one: RENAME the loose one. An
    /// AIXML Call names a loose VI by its bare name only - no path spelling resolves (CLAUDE.md,
    /// "A MISS IN THE INDEX IS NOT PROOF") - so it cannot be told from its namesake at all; the
    /// ATM test agent got there only by relinking with pylabview afterwards.
    /// </summary>
    private static string RenameLoose(IEnumerable<Vi> same)
    {
        var list = same.ToList();
        var loose = list.Where(v => v.Owner is null).Select(v => v.Path).ToList();
        var owned = list.Where(v => v.Owner is not null).Select(v => v.QualifiedName).ToList();
        return $"rename {string.Join(", ", loose)} - a Call names a loose VI by its bare name only, so it " +
               "cannot be told from its namesake" +
               (owned.Count > 0 ? $"; call {string.Join(", ", owned)} by that qualified name" : "");
    }

    private static void CheckNames(Vi vi, List<Finding> errors)
    {
        // The message names the case at hand: until 2026-12-13 it always spoke of "an input and an
        // output", also for two INPUTS of one label (the replay of issue #220)
        foreach (var twice in vi.Terminals.GroupBy(t => t.Name, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            var slots = string.Join(", ", twice.Select(t => t.ConIdx?.ToString() ?? "none"));
            int inputs = twice.Count(t => !t.IsOutput), outputs = twice.Count(t => t.IsOutput);
            var what = inputs > 0 && outputs > 0
                ? $"is {Many(inputs, "input")} and {Many(outputs, "output")} (conIdx {slots}). LabVIEW refuses a " +
                  "pane where an input and an output carry the same name, and a Call cannot address either."
                : $"is {Many(twice.Count(), inputs > 0 ? "input" : "output")} (conIdx {slots}). A Call addresses a " +
                  "terminal by its label, so it cannot tell them apart, and mode=verify cannot compare the pane.";
            errors.Add(new Finding("error", "duplicateTerminalName", vi.Path, twice.Key,
                $"'{twice.Key}' {what}", "give each terminal its own label"));
        }

        static string Many(int n, string noun) => n == 1 ? $"an {noun}" : $"{n} {noun}s";

        foreach (var t in vi.Terminals.Where(t => t.Type.Length == 0))
            errors.Add(new Finding("error", "noType", vi.Path, t.Name, "The terminal has no type literal."));

        foreach (var t in vi.Terminals.Where(t => t.Connection is { } c && !Connections.Contains(c)))
            errors.Add(new Finding("error", "badConnection", vi.Path, t.Name,
                $"connection \"{t.Connection}\" is not one of {string.Join(", ", Connections)}."));
    }

    /// <summary>
    /// A type literal the composer cannot read: in the named types, then in the terminals. One finding per
    /// mistake - a bad named type comes back expanded in every terminal that uses it. An existing VI's pane is
    /// asked for its shape only: the reader may name a type this check does not know.
    /// </summary>
    private static void CheckTypes(Document doc, List<Finding> errors)
    {
        foreach (var name in doc.Typedefs.Keys.Where(n => !doc.Types.ContainsKey(n)))
            errors.Add(new Finding("error", "typedefWithoutType", null, name,
                $"\"typedefs\" gives '{name}' a .ctl, and \"types\" does not define it.", "add its literal to \"types\""));
        foreach (var same in doc.Typedefs.GroupBy(t => System.IO.Path.GetFileName(t.Value), StringComparer.OrdinalIgnoreCase)
                                         .Where(g => g.Count() > 1))
            errors.Add(new Finding("error", "typedefFileTwice", null, same.Key,
                $"{string.Join(" and ", same.Select(t => t.Key))} are both saved as '{same.Key}'. LabVIEW holds one control of a name.",
                "one .ctl per named type"));
        foreach (var name in doc.Builders.Keys.Where(n => !doc.BuilderNames.Contains(n, StringComparer.OrdinalIgnoreCase)))
            errors.Add(new Finding("error", "unknownBuilder", null, name,
                $"\"builders\" has an entry for '{name}', which builds and tests nothing in this contract.",
                "name a `builder` of \"vis\" or \"testAgents\""));

        var said = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, type) in doc.Types)
            if (TypeLiteral.Check(type) is { } bad && said.Add(bad.Message))
                errors.Add(new Finding("error", "unreadableType", null, null, $"types \"{name}\": {bad.Message}.",
                    bad.Fix is null ? null : $"write {bad.Fix}"));
        foreach (var vi in doc.Vis)
            foreach (var t in vi.Terminals.Where(t => t.Type.Length > 0))
                if (TypeLiteral.Check(t.Type, knownWords: vi.Kind == KindNew) is { } bad && said.Add(bad.Message))
                    errors.Add(new Finding("error", "unreadableType", vi.Path, t.Name, $"{bad.Message}.",
                        bad.Fix is null ? null : $"write {bad.Fix}"));
    }

    private static void CheckNewVi(Vi vi, int? pattern, List<Finding> errors, List<Finding> warnings)
    {
        // ---- error in / error out (CLAUDE.md, "EVERY VI WE CREATE CARRIES `error in` AND `error out`")
        var errorIn = vi.Inputs.FirstOrDefault(t => t.Name == "error in");
        var errorOut = vi.Outputs.FirstOrDefault(t => t.Name == "error out");

        if (vi.Inputs.FirstOrDefault(t => t.Name.Equals("error in (no error)", StringComparison.OrdinalIgnoreCase)) is { } nI)
            errors.Add(new Finding("error", "errorInLabel", vi.Path, nI.Name,
                "A VI this build creates labels its input `error in`, not NI's `error in (no error)`.",
                "rename it to `error in`"));
        else if (errorIn is null)
            errors.Add(new Finding("error", "noErrorIn", vi.Path, null, "A VI this build creates carries `error in`."));

        if (errorOut is null)
            errors.Add(new Finding("error", "noErrorOut", vi.Path, null, "A VI this build creates carries `error out`."));

        foreach (var e in new[] { errorIn, errorOut })
            if (e is not null && Normalise(e.Type) != Normalise(ErrorClusterType))
                errors.Add(new Finding("error", "errorClusterType", vi.Path, e.Name,
                    $"type \"{e.Type}\" is not the error cluster.", $"write {ErrorClusterType}"));

        // a STATED flag stands, as on lvai_generate_vi (issue #294): said, not refused
        if (errorIn is not null && errorIn.Connection != "required")
            (errorIn.Connection is { Length: > 0 } ? warnings : errors).Add(new Finding(
                errorIn.Connection is { Length: > 0 } ? "warning" : "error", "errorInNotRequired", vi.Path, errorIn.Name,
                "The house default for a VI generated new is `error in` as required (2026-10-31).",
                "connection: required"));

        // ---- a class object names its class: a member's own class terminals carry the owner's, any
        // other needs `class`. Without it lvai_generate_contract_stubs skips the VI ("a class object
        // of no named class"), which the ATM AF cold build 2 of 2026-12-08 met only AFTER plan was
        // ok, on four `Message Enqueuer` terminals (docs/cold-build-atm-af-cold-2.md §3.2).
        if (!vi.IsClassMember)
            foreach (var t in vi.Terminals.Where(t => t.IsClassObject && t.Class is null))
                errors.Add(new Finding("error", "classUnnamed", vi.Path, t.Name,
                    "A class-object terminal of a VI that is no class member names no class, so no stub can be " +
                    "written for the VI and its builder does not know the class.",
                    "write \"class\": the .lvclass path, relative to root or absolute (an installation class " +
                    "such as vi.lib's Message Enqueuer.lvclass)"));

        // ---- outputs: never required, and an omitted connection MEANS required
        foreach (var o in vi.Outputs)
            if (o.Connection is null or "required")
                errors.Add(new Finding("error", "outputRequired", vi.Path, o.Name,
                    o.Connection is null
                        ? "No connection given - LabVIEW makes such a terminal REQUIRED, and a required output breaks every caller that leaves it unwired."
                        : "A required output breaks every caller that leaves it unwired.",
                    "connection: recommended"));

        foreach (var i in vi.Inputs.Where(i => i.Connection is null))
            warnings.Add(new Finding("warning", "inputConnectionOmitted", vi.Path, i.Name,
                "No connection given - LabVIEW makes the input REQUIRED. Say so explicitly if that is meant."));

        // ---- the pane: every terminal on a slot, inputs left, outputs right, error corners
        var missing = vi.Terminals.Where(t => t.ConIdx is null).ToList();
        foreach (var t in missing)
            errors.Add(new Finding("error", "noConIdx", vi.Path, t.Name,
                "The terminal has no conIdx - a front-panel object off the pane cannot be wired by a Call. " +
                "Leave panel-only controls out of the contract."));

        if (pattern is null)
        {
            warnings.Add(new Finding("warning", "patternUnknown", vi.Path, null,
                "No pane pattern is known (no panePattern, no station default), so the slots were not checked."));
            return;
        }

        var geometry = ConnectorPanePatterns.Find(pattern.Value)?.Geometry;
        if (geometry is null)
        {
            warnings.Add(new Finding("warning", "patternUnmeasured", vi.Path, null,
                $"Pattern {pattern} has no measured geometry here, so the slots were not checked."));
            return;
        }

        var terminals = vi.Terminals.Where(t => t.ConIdx is not null)
            .Select(t => new ConnectorPane.Terminal(t.Name, t.IsOutput, t.ConIdx!.Value)).ToList();
        foreach (var f in ConnectorPane.Review(geometry, terminals))
            (f.Severity == "violation" ? errors : warnings).Add(new Finding(
                f.Severity == "violation" ? "error" : "warning", "pane", vi.Path, f.Terminal,
                $"pattern {pattern}: {f.Problem}", f.Fix));
    }

    /// <summary>
    /// The build order: wave 0 calls nothing of this contract, wave n calls only earlier waves.
    /// Everything in one wave can be built in parallel. A cycle is an error and its members are
    /// left out of the waves.
    /// </summary>
    private static List<IReadOnlyList<Vi>> Waves(Document doc, Dictionary<int, HashSet<int>> edges, List<Finding> errors)
    {
        var level = new Dictionary<int, int>();
        var remaining = doc.Vis.Select(v => v.Index).ToHashSet();
        var waves = new List<IReadOnlyList<Vi>>();

        while (remaining.Count > 0)
        {
            var ready = remaining.Where(i => edges[i].All(level.ContainsKey)).ToList();
            if (ready.Count == 0)
            {
                errors.Add(new Finding("error", "callCycle", null, null,
                    "These VIs call each other in a cycle: " +
                    string.Join(", ", remaining.Select(i => doc.Vis[i].Path)) + "."));
                break;
            }
            foreach (var i in ready) level[i] = waves.Count;
            waves.Add([.. ready.Select(i => doc.Vis[i])]);
            remaining.ExceptWith(ready);
        }
        return waves;
    }

    /// <summary>A type literal without whitespace, for recognising the error cluster and the like.</summary>
    public static string Normalise(string type) =>
        string.Concat(type.Where(c => !char.IsWhiteSpace(c)));

    /// <summary>
    /// A type literal as a PANE COMPARISON reads it: white space around the delimiters
    /// <c>{ } [ ] ,</c> and at the ends goes, white space INSIDE a cluster field's label stays.
    /// Issue #222: <see cref="Normalise"/> strips all of it, so a contract's `controlleraddress`
    /// matched a saved field `controller address` - and an Unbundle By Name of the contract's
    /// field is refused by the composer (`no field 'controller address'`).
    /// </summary>
    public static string NormaliseForCompare(string type) =>
        System.Text.RegularExpressions.Regex.Replace(type.Trim(), @"\s*([{}\[\],])\s*", "$1");

    // ------------------------------------------------------------------ verifying a built VI

    /// <summary>
    /// The differences between what the contract promises and the pane a built VI carries. Empty
    /// means the VI keeps the contract. <paramref name="builtInputs"/>/<paramref name="builtOutputs"/>
    /// are the PANE terminals of the export (those with a conIdx).
    /// </summary>
    public static List<string> Compare(Vi vi, IReadOnlyList<ViTerminals.Terminal> builtInputs,
                                       IReadOnlyList<ViTerminals.Terminal> builtOutputs)
    {
        var differences = new List<string>();

        // ONE LABEL, ONE TERMINAL, on both sides, before anything is compared by label (issue #220:
        // a repeated label threw out of ToDictionary and the whole verify batch answered badArguments,
        // with no result for the VIs that had none). An ambiguous pane is this VI's difference only.
        var builtAll = builtInputs.Select(t => (t, output: false)).Concat(builtOutputs.Select(t => (t, output: true))).ToList();
        foreach (var twice in vi.Terminals.GroupBy(t => t.Name, StringComparer.Ordinal).Where(g => g.Count() > 1))
            differences.Add($"'{twice.Key}' is {twice.Count()} terminals in the contract " +
                            $"(conIdx {string.Join(", ", twice.Select(t => t.ConIdx?.ToString() ?? "none"))}) - " +
                            "the pane cannot be compared by label until the contract names each once");
        foreach (var twice in builtAll.GroupBy(x => x.t.Name, StringComparer.Ordinal).Where(g => g.Count() > 1))
            differences.Add($"'{twice.Key}' is {twice.Count()} terminals on the built pane " +
                            $"(conIdx {string.Join(", ", twice.Select(x => x.t.ConIdx?.ToString() ?? "none"))}) - " +
                            "the pane cannot be compared by label until the VI labels each once");
        if (differences.Count > 0) return differences;

        var built = builtAll.ToDictionary(x => x.t.Name, x => x, StringComparer.Ordinal);
        var promised = vi.Terminals.ToDictionary(t => t.Name, StringComparer.Ordinal);

        foreach (var p in vi.Terminals)
        {
            if (!built.TryGetValue(p.Name, out var b))
            {
                differences.Add($"'{p.Name}' is not on the built pane");
                continue;
            }
            if (b.output != p.IsOutput)
                differences.Add($"'{p.Name}' is built as an {(b.output ? "output" : "input")}, promised as an {(p.IsOutput ? "output" : "input")}");
            if (p.Type.Length > 0 && NormaliseForCompare(p.Type) != NormaliseForCompare(b.t.Type))
                differences.Add($"'{p.Name}' type {b.t.Type}, promised {p.Type}");
            else if (ClassDiffers(p, b.t) is { } classDifference)
                differences.Add(classDifference);
            if (p.ConIdx is { } c && b.t.ConIdx != c)
                differences.Add($"'{p.Name}' sits on conIdx {b.t.ConIdx}, promised {c}");
            if (p.Ctl is { } pctl && !SameCtl(pctl, b.t.Ctl))
                differences.Add(b.t.Ctl is null
                    ? $"'{p.Name}' is not bound to a typedef, promised {System.IO.Path.GetFileName(pctl)}"
                    : $"'{p.Name}' is bound to {b.t.Ctl}, promised {pctl}");
            var builtConnection = b.t.Connection ?? "required";
            if (p.Connection is { } pc && builtConnection != pc)
                differences.Add($"'{p.Name}' is {builtConnection}, promised {pc}");
        }

        foreach (var extra in built.Keys.Where(k => !promised.ContainsKey(k)))
            differences.Add($"'{extra}' is on the built pane but not in the contract");

        return differences;
    }

    /// <summary>
    /// A class-object terminal carrying ANOTHER class than the contract's `class` (issue #221):
    /// `ref{UDClassInst}` names no class, so a Pump.lvclass terminal matched a contract promising
    /// Motor.lvclass. The export names the class per uid (the reader's
    /// <c>&lt;?lvmcp classes?&gt;</c>). Reported only where the evidence is unambiguous - an
    /// explicit `class` on a SCALAR class terminal and ONE class name exported for it - and only by
    /// FILE NAME: a missing or ambiguous name leaves the other checks to speak, and an equal name
    /// cannot prove the same file across two folders.
    /// </summary>
    private static string? ClassDiffers(Terminal p, ViTerminals.Terminal built)
    {
        if (p.Class is not { Length: > 0 } promisedClass
            || NormaliseForCompare(p.Type) != "ref{UDClassInst}"
            || built.Classes is not { } names) return null;
        var exported = names.Select(ClassFileName).Where(n => n.Length > 0)
                            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (exported.Count != 1) return null;
        var promisedName = System.IO.Path.GetFileName(promisedClass);
        return string.Equals(exported[0], promisedName, StringComparison.OrdinalIgnoreCase)
            ? null
            : $"'{p.Name}' carries {exported[0]}, promised {promisedName}";
    }

    /// <summary>`Motor.lvclass` from `Lib.lvlib:Motor.lvclass`, a path, or the bare name.</summary>
    private static string ClassFileName(string name)
    {
        var last = name.Replace(@"\3A", ":", StringComparison.Ordinal).Replace(@"\5C", @"\", StringComparison.Ordinal)
                       .Split(':', '\\', '/').LastOrDefault() ?? "";
        return last.Trim();
    }

    /// <summary>The same .ctl: by full path, or by file name where the export named it relatively.</summary>
    private static bool SameCtl(string promised, string? built)
    {
        if (built is null) return false;
        built = built.Replace(@"\5C", @"\").Replace(@"\3A", ":").Replace('/', '\\');
        return System.IO.Path.IsPathRooted(built)
            ? string.Equals(System.IO.Path.GetFullPath(built), promised, StringComparison.OrdinalIgnoreCase)
            : string.Equals(System.IO.Path.GetFileName(built), System.IO.Path.GetFileName(promised), StringComparison.OrdinalIgnoreCase);
    }
}
