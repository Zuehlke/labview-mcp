using System.Text.Json;
using System.Text.Json.Nodes;

namespace LabVIEWMcp.Tools;

/// <summary>
/// `expectJson` of lvai_run_vi_and_read_values: the values a run must produce, checked by the
/// server in the same call (issue #282).
///
/// WHY: a batch that answers `ok` says the runs COMPLETED, not that the VI computes the right
/// thing; three miswired callers in the issue's benchmark ran clean and returned -4.75 for 4.75, a
/// count of 4 for 7 and 12 for 14. Comparing by eye costs a turn per batch and misses a sign. The
/// proposal was an offline script over a saved reply; here the expectation rides along with the
/// inputs, as `expect` does on a lvai_running_vi read step, and the answer names the first
/// mismatch by its path (`Gap`, `Readings[2]`, `Status.Count`).
///
/// MATCHING, per expected value:
///   - a JSON number: the value must be a number, equal within 1e-9 relative (the tolerance of a
///     running_vi expectation; the proposal compared exactly, which fails 0.1 + 0.2);
///   - true / false: the value must be that boolean - 1 is not true;
///   - a string: <see cref="RunningViSteps.Meets"/> on the value's text - equality (numbers as
///     numbers, other text case-insensitive), or `&gt;=` `&lt;=` `&gt;` `&lt;` `!=` `~`;
///   - an array: the same length, element by element; against a cluster, its elements in their order - the
///     form an input takes ([["12345","John"]]), refused as "not equal" until 2026-12-26;
///   - an object: a cluster; every named element must match, unnamed ones are not judged;
///   - null: not judged.
/// A top-level name that is not a label may be `Cluster.Element`.
/// </summary>
internal static class RunExpectations
{
    internal sealed record Failure(string Path, string Expected, string Actual);

    /// <summary>
    /// expectJson for <paramref name="sets"/> input sets (null: a single run): an object for one
    /// run, an array with one object or null per set for a batch.
    /// </summary>
    internal static List<JsonObject?> Parse(string json, int? sets)
    {
        JsonNode? node;
        try { node = JsonNode.Parse(json); }
        catch (JsonException e) { throw new ArgumentException($"expectJson is not valid JSON: {e.Message}"); }
        if (sets is null)
            return node is JsonObject single
                ? [single]
                : throw new ArgumentException("expectJson for one run is a JSON object of label -> expected value, e.g. {\"Gap\":4.75}.");
        if (node is not JsonArray array || array.Count != sets)
            throw new ArgumentException(
                $"expectJson for a batch is a JSON array with one object (or null) per input set - {sets} here, in the same order.");
        var list = new List<JsonObject?>();
        for (var i = 0; i < array.Count; i++)
            list.Add(array[i] switch
            {
                null => null,
                JsonObject o => o,
                _ => throw new ArgumentException($"expectJson[{i}] is neither an object of label -> expected value nor null."),
            });
        return list;
    }

    /// <summary>The failures of one run's <paramref name="values"/> (label -> native value) against <paramref name="expect"/>.</summary>
    internal static List<Failure> Check(JsonObject expect, JsonObject values)
    {
        var failures = new List<Failure>();
        foreach (var (name, wanted) in expect)
        {
            if (wanted is null) continue;
            if (!Lookup(values, name, out var actual))
            {
                failures.Add(new Failure(name, Text(wanted), "(no control or indicator of that name was read)"));
                continue;
            }
            Compare(wanted, actual, name, failures);
        }
        return failures;
    }

    private static bool Lookup(JsonObject values, string name, out JsonNode? actual)
    {
        if (values.TryGetPropertyValue(name, out actual)) return true;
        // Cluster.Element, as a running_vi read names one
        for (var dot = name.IndexOf('.'); dot > 0; dot = name.IndexOf('.', dot + 1))
            if (values.TryGetPropertyValue(name[..dot], out var cluster) && cluster is JsonObject o
                && Lookup(o, name[(dot + 1)..], out actual))
                return true;
        actual = null;
        return false;
    }

    private static void Compare(JsonNode wanted, JsonNode? actual, string path, List<Failure> failures)
    {
        switch (wanted)
        {
            case JsonArray items when actual is JsonObject whole:
                if (whole.Count != items.Count)
                {
                    failures.Add(new Failure(path, Text(wanted), $"{Text(actual)} ({whole.Count} elements, not {items.Count})"));
                    return;
                }
                foreach (var ((field, element), item) in whole.Zip(items))
                    if (item is not null) Compare(item, element, $"{path}.{field}", failures);
                return;
            case JsonArray items:
                if (actual is not JsonArray got || got.Count != items.Count)
                {
                    failures.Add(new Failure(path, Text(wanted),
                        actual is JsonArray a ? $"{Text(actual)} ({a.Count} elements, not {items.Count})" : Text(actual)));
                    return;
                }
                for (var i = 0; i < items.Count; i++)
                    if (items[i] is { } item) Compare(item, got[i], $"{path}[{i}]", failures);
                return;
            case JsonObject fields:
                if (actual is not JsonObject cluster)
                {
                    failures.Add(new Failure(path, Text(wanted), Text(actual)));
                    return;
                }
                foreach (var (field, value) in fields)
                {
                    if (value is null) continue;
                    if (!cluster.TryGetPropertyValue(field, out var element))
                        failures.Add(new Failure($"{path}.{field}", Text(value), "(no such element)"));
                    else Compare(value, element, $"{path}.{field}", failures);
                }
                return;
            case JsonValue v when v.GetValueKind() is JsonValueKind.True or JsonValueKind.False:
                if (actual is not JsonValue b || b.GetValueKind() != v.GetValueKind())
                    failures.Add(new Failure(path, Text(wanted), Text(actual)));
                return;
            case JsonValue v when v.GetValueKind() == JsonValueKind.Number:
                if (actual is not JsonValue n || n.GetValueKind() != JsonValueKind.Number
                    || !RunningViSteps.Meets(Text(actual), Text(wanted)))
                    failures.Add(new Failure(path, Text(wanted), Text(actual)));
                return;
            case JsonValue v when v.GetValueKind() == JsonValueKind.String:
                if (actual is JsonArray or JsonObject || !RunningViSteps.Meets(Text(actual), v.GetValue<string>()))
                    failures.Add(new Failure(path, v.GetValue<string>(), Text(actual)));
                return;
        }
    }

    /// <summary>A value as text: a string as itself, anything else as JSON.</summary>
    private static string Text(JsonNode? node) => node switch
    {
        null => "(no value)",
        JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
        JsonValue v when v.GetValueKind() == JsonValueKind.Number => v.ToJsonString(),
        _ => node.ToJsonString(),
    };

    /// <summary>One run's verdict, written onto <paramref name="target"/>; null when it passed.</summary>
    internal static string? Apply(JsonObject target, JsonObject expect, JsonObject? values, bool ran, string where)
    {
        if (!ran || values is null)
        {
            target["expectations"] = new JsonObject { ["passed"] = 0, ["failed"] = expect.Count(kv => kv.Value is not null), ["notJudged"] = "the run failed" };
            return $"{where}: the run failed, so no value was judged";
        }
        var failures = Check(expect, values);
        var judged = expect.Where(kv => kv.Value is not null).Select(kv => kv.Key).ToList();
        bool Under(Failure f, string name) =>
            f.Path == name || f.Path.StartsWith(name + "[", StringComparison.Ordinal) || f.Path.StartsWith(name + ".", StringComparison.Ordinal);
        var result = new JsonObject
        {
            ["passed"] = judged.Count(name => !failures.Any(f => Under(f, name))),
            ["failed"] = judged.Count(name => failures.Any(f => Under(f, name))),
        };
        if (failures.Count > 0)
            result["failures"] = new JsonArray(failures.Take(20).Select(f => (JsonNode)new JsonObject
            {
                ["path"] = f.Path, ["expected"] = f.Expected, ["actual"] = f.Actual,
            }).ToArray());
        target["expectations"] = result;
        return failures.Count == 0 ? null
            : $"{where}: {failures[0].Path} expected {failures[0].Expected}, read {failures[0].Actual}";
    }

    /// <summary>label -> native value out of a single run's answer (`values.X.value`).</summary>
    internal static JsonObject NativeValues(JsonObject answer)
    {
        var values = new JsonObject();
        if (answer["values"] is JsonObject source)
            foreach (var (name, entry) in source)
                values[name] = entry is JsonObject e ? e["value"]?.DeepClone() : entry?.DeepClone();
        return values;
    }

    /// <summary>label -> native value of a compact batch run: `values`, plus what went to `valueDetails`.</summary>
    internal static JsonObject BatchValues(JsonObject run)
    {
        var values = run["values"] is JsonObject v ? (JsonObject)v.DeepClone() : new JsonObject();
        if (run["valueDetails"] is JsonObject details)
            foreach (var (name, entry) in details)
                if (!values.ContainsKey(name)) values[name] = (entry as JsonObject)?["value"]?.DeepClone();
        return values;
    }

    internal const string Note =
        "expectJson was checked by the server: a number within 1e-9 relative, a boolean exactly, a string as a " +
        "running_vi expectation (>=, <=, >, <, != and ~ prefixes), arrays element by element, a cluster " +
        "by the elements an object names, or all of them in order as a list. ok is false when any expectation fails; firstFailure names it.";
}
