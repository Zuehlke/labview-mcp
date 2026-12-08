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
                                IReadOnlyList<IReadOnlyList<BuildContract.Vi>> waves)
    {
        var mine = doc.Vis.Where(v => string.Equals(v.Builder, builder, StringComparison.OrdinalIgnoreCase)).ToList();
        if (mine.Count == 0) return null;

        var top = JsonNode.Parse(contractText, documentOptions: new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        }) as JsonObject;
        var rawVis = top?["vis"] as JsonArray;
        var rawTypes = top?["types"] as JsonObject;

        var entries = new JsonArray();
        var typeNames = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var vi in mine)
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
                        // into its AIXML's ctl= (the contract names it relative to the root)
                        if (terminal is JsonObject to && to["ctl"] is not null
                            && vi.Terminals.FirstOrDefault(x => x.Name == (string?)to["name"])?.Ctl is { } ctl)
                            to["ctl"] = ctl;
                    }
            entries.Add(entry);
        }

        var types = new JsonObject();
        foreach (var name in typeNames)
            if (rawTypes?[name] is { } literal) types[name] = literal.DeepClone();

        var byQualified = doc.Vis.GroupBy(v => v.QualifiedName, StringComparer.OrdinalIgnoreCase)
                                 .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var skeletons = new JsonObject();
        foreach (var call in mine.SelectMany(v => v.Calls).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var hit = BuildContract.Resolve(doc, byQualified, call);
            skeletons[call] = hit is { Count: 1 }
                ? ViTerminals.CallSkeleton(BuildContractTools.ToResult(hit[0]))
                : hit is null ? "not a VI of this contract" : "ambiguous - name it by its qualified name";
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
        foreach (var vi in mine) { names.Add(vi.Path); names.Add(vi.QualifiedName); names.Add(vi.FileName); }

        // the messages my VIs send or handle - and those a VI I call handles, which is what a test of
        // that handler drives - each as the contract wrote it, with my role. Sender and handler read
        // the SAME entry (docs/build-contract.md §10).
        var myIndexes = mine.Select(v => v.Index).ToHashSet();
        var calledIndexes = mine.SelectMany(v => v.Calls)
                                .Select(c => BuildContract.Resolve(doc, byQualified, c))
                                .Where(h => h is { Count: 1 }).Select(h => h![0].Index).ToHashSet();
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
            ["project"] = doc.Project,
            ["panePattern"] = doc.PanePattern,
            ["vis"] = entries,
            ["types"] = types,
            ["callSkeletons"] = skeletons,
            ["waves"] = myWaves,
        };
        if (messages.Count > 0) json["messages"] = messages;
        return new Result(json, names);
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
