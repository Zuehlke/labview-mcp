using System.Text.Json;
using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;

namespace LabVIEWMcp.Tools;

/// <summary>
/// One builder's part of a build contract (lvai_check_build_contract `forBuilder`).
///
/// WHY: measured 2026-11-18 over 94 agent transcripts, the contract file was read 59 times at 25 k
/// characters on average - every builder read every other builder's VIs, and what it read stayed
/// in its context for the rest of its run. The slice is the builder's own entries as the contract
/// wrote them (purpose and terminal descriptions included), only the named types they use, a ready
/// Call for each callee, and the waves its VIs fall into.
/// </summary>
internal static class BuildContractSlice
{
    internal sealed record Result(JsonObject Json, HashSet<string> Names);

    internal static Result? For(BuildContract.Document doc, string contractText, string builder,
                                IReadOnlyList<IReadOnlyList<BuildContract.Vi>> waves,
                                IReadOnlyDictionary<int, ViTerminals.Result>? panes = null)
    {
        var mine = doc.Vis.Where(v => string.Equals(v.Builder, builder, StringComparison.OrdinalIgnoreCase)).ToList();
        // a test agent builds no VI of the contract: its part is the VIs it tests (2026-12-25)
        var subjects = BuildContract.SubjectsOf(doc, builder);
        if (mine.Count == 0 && subjects.Count == 0) return null;

        var top = JsonNode.Parse(contractText, documentOptions: new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        }) as JsonObject;
        var rawVis = top?["vis"] as JsonArray;
        var rawTypes = top?["types"] as JsonObject;
        var rawTypedefs = top?["typedefs"] as JsonObject;

        var typeNames = new SortedSet<string>(StringComparer.Ordinal);
        JsonObject Entry(BuildContract.Vi vi)
        {
            var entry = rawVis is not null && vi.Index < rawVis.Count && rawVis[vi.Index] is JsonObject raw
                ? (JsonObject)raw.DeepClone()
                : new JsonObject { ["path"] = vi.Path };
            entry["callAs"] = vi.BuildName;
            if (vi.OwnerCreatedLater)
                entry["ownerCreatedLater"] = $"{vi.Owner} is created after the build: built loose, " +
                                             $"{vi.QualifiedName} once the library takes it in";
            entry["fullPath"] = vi.FullPath;
            foreach (var side in new[] { "inputs", "outputs" })
                if (entry[side] is JsonArray terminals)
                    foreach (var terminal in terminals)
                    {
                        if (terminal?["type"] is JsonValue t && t.TryGetValue<string>(out var type))
                            Collect(type, rawTypes, typeNames, 0);
                        // a typedef the terminal is bound to, as the FULL path the builder writes
                        // into its AIXML's ctl= (the contract names it relative to the root), a
                        // backslash as \5C: two of eight agents copied the plain path and were refused
                        // (`controlLookRefused`, ATM run 46)
                        if (terminal is JsonObject to
                            && vi.Terminals.FirstOrDefault(x => x.Name == (string?)to["name"])?.Ctl is { } ctl)
                            to["ctl"] = ctl.Replace(@"\", @"\5C");
                    }
            return entry;
        }
        var entries = new JsonArray([.. mine.Select(v => (JsonNode)Entry(v))]);
        var tested = new JsonArray([.. subjects.Select(v => (JsonNode)Entry(v))]);

        var byQualified = BuildContract.QualifiedIndex(doc);

        // WHAT MY CALLS TAKE AND GIVE IS WHAT MY DIAGRAM HOLDS. A supplied VI has no pane in the contract, so
        // its slice said `types: {}` and its builder read the types and its callees' purposes out of the
        // whole file with a script (ATM run cold-15, 2026-12-31).
        var others = new JsonArray();
        foreach (var callee in mine.SelectMany(v => v.Calls)
                                   .Select(c => BuildContract.Resolve(doc, byQualified, c))
                                   .Where(h => h is { Count: 1 }).Select(h => h![0]).DistinctBy(v => v.Index))
        {
            if (rawVis is null || callee.Index >= rawVis.Count || rawVis[callee.Index] is not JsonObject raw) continue;
            foreach (var side in new[] { "inputs", "outputs" })
                if (raw[side] is JsonArray terminals)
                    foreach (var terminal in terminals)
                        if (terminal?["type"] is JsonValue t && t.TryGetValue<string>(out var type))
                            Collect(type, rawTypes, typeNames, 0);
            if (mine.All(m => m.Index != callee.Index) && raw["purpose"] is JsonValue purpose)
                others.Add(new JsonObject { ["vi"] = callee.QualifiedName, ["purpose"] = purpose.DeepClone() });
        }

        var types = new JsonObject();
        foreach (var name in typeNames)
            if (rawTypes?[name] is { } literal) types[name] = literal.DeepClone();
        var skeletons = new JsonObject();
        foreach (var call in mine.SelectMany(v => v.Calls).Concat(subjects.Select(v => v.BuildName))
                                 .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var hit = BuildContract.Resolve(doc, byQualified, call);
            skeletons[call] = hit is { Count: 1 }
                ? BuildContractTools.Skeleton(hit[0], panes)
                : hit is null ? "not a VI of this contract" : BuildContract.AmbiguityHint(call);
        }

        var myWaves = new JsonArray();
        for (var i = 0; i < waves.Count; i++)
        {
            var inWave = waves[i].Where(v => mine.Any(m => m.Index == v.Index)).Select(v => v.Path).ToList();
            if (inWave.Count > 0)
                myWaves.Add(new JsonObject
                {
                    ["wave"] = i,
                    ["vis"] = new JsonArray([.. inWave.Select(pathOf => (JsonNode)JsonValue.Create(pathOf)!)]),
                });
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var vi in mine.Concat(subjects)) { names.Add(vi.Path); names.Add(vi.QualifiedName); names.Add(vi.FileName); }

        // the messages my VIs send or handle - and those a VI I call handles, which is what a test of
        // that handler drives - each as the contract wrote it, with my role. Sender and handler read
        // the SAME entry (docs/build-contract.md §10).
        var myIndexes = mine.Select(v => v.Index).ToHashSet();
        var calledIndexes = mine.SelectMany(v => v.Calls)
                                .Select(c => BuildContract.Resolve(doc, byQualified, c))
                                .Where(h => h is { Count: 1 }).Select(h => h![0].Index)
                                .Concat(subjects.Select(v => v.Index)).ToHashSet();
        var rawMessages = top?["messages"] as JsonArray;
        var messages = new JsonArray();
        foreach (var message in doc.Messages)
        {
            bool Any(IEnumerable<string> vis, ISet<int> indexes) =>
                vis.Any(n => BuildContract.Resolve(doc, byQualified, n) is { Count: 1 } h && indexes.Contains(h[0].Index));
            var roles = new List<string>();
            if (Any(message.SentBy, myIndexes)) roles.Add("send");
            if (Any(message.HandledBy, myIndexes)) roles.Add("handle");
            if (roles.Count == 0 && Any(message.HandledBy, calledIndexes)) roles.Add("call the handler");
            if (roles.Count == 0) continue;
            var entry = rawMessages is not null && message.Index < rawMessages.Count && rawMessages[message.Index] is JsonObject raw
                ? (JsonObject)raw.DeepClone()
                : new JsonObject { ["name"] = message.Name };
            entry["you"] = string.Join(" and ", roles);
            messages.Add(entry);
        }

        var json = new JsonObject
        {
            ["builder"] = builder,
            ["brief"] = Brief(doc, builder, mine, subjects.Count > 0),
            ["project"] = doc.Project,
            ["panePattern"] = doc.PanePattern,
            ["vis"] = entries,
            ["types"] = types,
            ["callSkeletons"] = skeletons,
            ["waves"] = myWaves,
        };
        // the `.ctl` of each, spelled as the AIXML's ctl= takes it: a constant or a grafted control names it too
        if (rawTypedefs is not null)
        {
            var files = new JsonObject();
            foreach (var name in typeNames)
                if (rawTypedefs[name] is JsonValue f && f.TryGetValue<string>(out var file))
                    files[name] = Path.GetFullPath(Path.Combine(doc.Root, file)).Replace(@"\", @"\5C");
            if (files.Count > 0) json["typedefs"] = files;
        }
        if (others.Count > 0) json["calledUse"] = others;
        if (subjects.Count > 0)
        {
            json["tests"] = tested;
            var agents = doc.TestAgents.ToLookup(t => string.Equals(t.Builder, builder, StringComparison.OrdinalIgnoreCase));
            var writes = agents[true].SelectMany(t => t.Writes).ToList();
            if (writes.Count > 0) json["writes"] = new JsonArray([.. writes.Select(w => (JsonNode)w!)]);
            if (agents[false].Any())
                json["testViNames"] = writes.Count > 0
                    ? "Write the test VIs under exactly the names in `writes`: other test agents work beside you, " +
                      "and LabVIEW holds one VI of a name."
                    : $"Other test agents ({string.Join(", ", agents[false].Select(t => t.Builder).Distinct())}) work beside " +
                      "you, and LabVIEW holds one VI of a name: put your suite's name into every test VI's name " +
                      "(\"Test Session Deposit.vi\", not \"Test Deposit.vi\").";
            // WHAT THE TESTED VIs CALL, purpose only: a protected or private method cannot be called by a test,
            // but its rule decides the expected value (2026-12-25: the test agent asked for it)
            var use = new JsonArray();
            foreach (var vi in BuildContract.CalleesOf(doc, builder, BuildContractTools.ClassesOf())
                                            .Where(v => subjects.All(s => s.Index != v.Index)))
                if (rawVis is not null && vi.Index < rawVis.Count && rawVis[vi.Index]?["purpose"] is JsonValue purpose)
                    use.Add(new JsonObject { ["vi"] = vi.QualifiedName, ["purpose"] = purpose.DeepClone() });
            if (use.Count > 0) json["testedUse"] = use;
        }
        if (messages.Count > 0) json["messages"] = messages;
        return new Result(json, names);
    }

    /// <summary>
    /// What the agent is told, in place of a prompt file (2026-12-30). In ATM run cold-7 the first agent
    /// started 95 s after the contract was valid, and writing seven prompts was most of that; what they
    /// said was the same for every application, except for what is now the contract's `notes`.
    /// </summary>
    internal static string Brief(BuildContract.Document doc, string builder, IReadOnlyList<BuildContract.Vi> mine, bool tests)
    {
        var entry = doc.Builders.GetValueOrDefault(builder);
        string At(string name) => Path.Combine(doc.Root, name);
        var lines = new List<string>
        {
            "- Open, close and edit NO project: the orchestrator does that." +
            (doc.Project is { Length: > 0 } project ? $" projectPath is {At(project)}." : ""),
            "- The stubs of your callees and the typedefs are written while you read this: generate against them " +
            "without asking first. Only a refusal that names a missing file is a reason to wait 10 s and try again.",
            $"- Scratch files only in {At(Path.Combine("Scratch", builder))}. Look at no other build of this application.",
            "- Number text uses a decimal POINT in every region.",
        };
        var given = new[] { "spec.txt", "panel.xml" }.Select(At).Where(File.Exists).ToList();
        if (given.Count > 0)
            lines.Add($"- Given: {string.Join(", ", given)}. An entry's `purpose` decides where the two differ.");
        if (mine.Any(v => v.Kind == BuildContract.KindSupplied))
            lines.Add("- A SUPPLIED VI is yours and its panel survives: compose the scaffold in your scratch folder at once, " +
                      "then mode=callees until `ready`, then graft with route \"file\".");
        if (mine.Any(v => v.Kind == BuildContract.KindNew))
            lines.Add("- Generate your new VIs with ONE lvai_generate_vis, run each with inputSetsJson and expectJson from " +
                      "its `purpose`, then mode=verify. One that reaches another builder's VIs is run once mode=callees says `ready`.");
        if (tests)
        {
            var folder = At(entry?.Folder ?? Path.Combine("Tests", builder));
            lines.Add($"- You TEST `tests` and change none of them. Test VIs and their runner go into {folder}; expected values " +
                      "come from `purpose` and the spec, never from the code. Generate everything against the stubs, " +
                      "leaveProjectOpen: true, then mode=callees until `ready`, then run your suite. A failure that is the " +
                      "subject's: report subject, input, expected, actual. Cases run in parallel, so each file case works on its own copy.");
        }
        if (doc.Notes is { Length: > 0 }) lines.Add(doc.Notes.Trim());
        if (entry?.Notes is { Length: > 0 }) lines.Add(entry.Notes.Trim());
        lines.Add("- Report in at most 15 lines: the result, what was not checked, what cost you time.");
        return string.Join("\n", lines);
    }

    /// <summary>
    /// The agents to spawn, each with the prompt to pass, in spawning order: one of each agent type
    /// first, so a later one of a type reads its prompt prefix from the cache; within a type the one
    /// with the most work (a supplied VI, then the number of VIs) first.
    /// </summary>
    internal static JsonArray Spawns(BuildContract.Document doc, string contractPath)
    {
        var agents = doc.BuilderNames.Select(name =>
        {
            var mine = doc.Vis.Where(v => string.Equals(v.Builder, name, StringComparison.OrdinalIgnoreCase)).ToList();
            var tests = doc.TestAgents.Any(t => string.Equals(t.Builder, name, StringComparison.OrdinalIgnoreCase));
            return (Name: name,
                    Agent: doc.Builders.GetValueOrDefault(name)?.Agent
                           ?? (tests && mine.Count == 0 ? "labview-caraya-unit-test" : "labview-vi-generator"),
                    Work: mine.Count + (mine.Any(v => v.Kind == BuildContract.KindSupplied) ? 1000 : 0));
        }).ToList();
        return [.. agents.GroupBy(a => a.Agent)
            .SelectMany(g => g.OrderByDescending(a => a.Work).Select((a, i) => (a, i)))
            .OrderBy(x => x.i > 0).ThenByDescending(x => x.a.Work)
            .Select(x => (JsonNode)new JsonObject
            {
                ["builder"] = x.a.Name,
                ["agent"] = x.a.Agent,
                ["prompt"] = $"Build contract: {contractPath}. Your builder name: {x.a.Name}. Call lvai_check_build_contract " +
                             $"mode=plan forBuilder={x.a.Name} first; `slice.brief` is your task.",
            })];
    }

    /// <summary>
    /// Every named type a type literal uses - anywhere in it (`array{@Job}`), and the types THOSE
    /// use, as BuildContract.ExpandNamed reads them: the longest defined name wins. Only a type
    /// that WAS the whole terminal type was collected until 2026-11-30, so a slice held
    /// `Job Batch` = `cluster{...,array{@Job}.Jobs}` without `Job` and its builder could not
    /// resolve it (integration test, F5).
    /// </summary>
    private static void Collect(string type, JsonObject? rawTypes, SortedSet<string> into, int depth)
    {
        if (rawTypes is null || depth > 16 || !type.Contains('@')) return;
        for (var i = type.IndexOf('@'); i >= 0; i = type.IndexOf('@', i + 1))
        {
            var rest = type.AsSpan(i + 1);
            string? hit = null;
            foreach (var (key, _) in rawTypes)
                if (rest.StartsWith(key, StringComparison.Ordinal) && (hit is null || key.Length > hit.Length))
                    hit = key;
            if (hit is null || !into.Add(hit)) continue;
            if (rawTypes[hit] is JsonValue v && v.TryGetValue<string>(out var literal))
                Collect(literal, rawTypes, into, depth + 1);
        }
    }
}
