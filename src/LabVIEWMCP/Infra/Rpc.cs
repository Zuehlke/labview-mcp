using System.Text.Json;
using System.Text.Json.Nodes;
using Google.Protobuf;
using Grpc.Core;

namespace LabVIEWMcp.Infra;

/// <summary>Shared plumbing so each tool stays a thin, readable wrapper over one RPC.</summary>
internal static class Rpc
{
    /// <summary>
    /// Turn any failure into a JSON result. A tool that throws gives the model an opaque
    /// transport error; a tool that returns {"ok":false,...} gives it something to act on.
    /// </summary>
    public static async Task<string> GuardAsync(Func<Task<string>> body)
    {
        try
        {
            return await body();
        }
        catch (RpcException e)
        {
            return Json.Error("rpc", $"{e.StatusCode}: {e.Status.Detail}", new
            {
                statusCode = e.StatusCode.ToString(),
                detail = e.Status.Detail,
                hint = e.StatusCode switch
                {
                    StatusCode.Unavailable =>
                        "LabVIEW's gRPC server is not reachable. Is LabVIEW running?",
                    StatusCode.DeadlineExceeded =>
                        "The RPC exceeded its deadline. Raise timeoutSeconds; note that a cold " +
                        "VI/module load inside LabVIEW can be slow on first touch.",
                    StatusCode.Unimplemented =>
                        "This LabVIEW version does not implement that RPC. Run lvai_dump_schema " +
                        "to see what the running server actually exposes.",
                    _ => null,
                },
            });
        }
        catch (OperationCanceledException)
        {
            return Json.Error("cancelled", "The call was cancelled or timed out locally.");
        }
        catch (GrpcDisabledException)
        {
            return GrpcGate.Refusal();
        }
        catch (Exception e)
        {
            return Json.Error(e.GetType().Name, e.Message);
        }
    }

    public static DateTime Deadline(int timeoutSeconds) =>
        DateTime.UtcNow.AddSeconds(Math.Clamp(timeoutSeconds, 1, 3600));

    /// <summary>
    /// Longest a tool may block before the MCP CLIENT gives up on it.
    /// Measured, not guessed: a 120 s monitor wait died with "MCP error -32001: Request
    /// timed out" while a 45 s wait returned its own result cleanly. A tool that outlives
    /// the client's patience reports nothing at all, which is strictly worse than reporting
    /// a timeout - so monitor tools clamp to this and the CLI --watch mode exists for
    /// genuinely long waits.
    ///
    /// The ceiling those two measurements bracketed is now known exactly: 60 s. The client's own
    /// MCP log records 28 aborts in this project and every one reads "failed after 60s", across
    /// nine tools - so 45 here has a 15 s margin rather than an unknown one. It is NOT raisable
    /// from .claude/settings.json: MCP_TOOL_TIMEOUT reaches the process environment and the aborts
    /// still land at 60 s. docs/lvclass-creation.md has the evidence.
    /// </summary>
    public const int MaxToolWaitSeconds = 45;

    /// <summary>Clamp a caller-supplied wait to what the MCP client will actually await.</summary>
    public static int ClampToolWait(int timeoutSeconds) =>
        Math.Clamp(timeoutSeconds, 1, MaxToolWaitSeconds);

    /// <summary>
    /// Drain a server stream up to <paramref name="limit"/> messages or until the local
    /// budget expires, whichever comes first. Partial results are a legitimate outcome —
    /// several of these streams are open-ended by design.
    /// </summary>
    public static async Task<(List<T> Items, string StopReason)> CollectAsync<T>(
        IAsyncStreamReader<T> reader, int limit, int timeoutSeconds, CancellationToken ct)
        where T : IMessage
    {
        var items = new List<T>();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 3600)));

        try
        {
            while (items.Count < limit && await reader.MoveNext(budget.Token))
                items.Add(reader.Current);

            return (items, items.Count >= limit ? "limit reached" : "stream completed");
        }
        catch (OperationCanceledException)
        {
            return (items, "timeout");
        }
        catch (RpcException e) when (e.StatusCode is StatusCode.Cancelled or StatusCode.DeadlineExceeded)
        {
            return (items, "timeout");
        }
    }

    /// <summary>Parse an optional protobuf-JSON blob into a request message.</summary>
    public static T ParseJson<T>(string? json) where T : IMessage<T>, new()
    {
        if (string.IsNullOrWhiteSpace(json)) return new T();
        try
        {
            return JsonParser.Default.Parse<T>(json);
        }
        // Two distinct families: InvalidJsonException for a tokenizer failure (malformed JSON),
        // InvalidProtocolBufferException for a schema failure (unknown or mistyped field).
        // Catching only the latter let malformed input escape as an opaque protobuf exception.
        catch (Exception e) when (e is InvalidProtocolBufferException or InvalidJsonException)
        {
            throw new ArgumentException(
                $"Not valid protobuf-JSON for {typeof(T).Name}: {e.Message}", nameof(json));
        }
    }

    /// <summary>Split a comma/newline separated list, trimming blanks.</summary>
    public static string[] SplitList(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split([',', '\n', '\r', ';'], StringSplitOptions.RemoveEmptyEntries |
                                                  StringSplitOptions.TrimEntries);

    /// <summary>
    /// Parse a JSON object into a flat string map, the shape RunVIAsTopLevel wants for
    /// control values. Numbers and booleans are accepted and stringified, so {"X":3} and
    /// {"X":"3"} behave the same — they are the same request on the wire. Note that this is
    /// where the equivalence ends: LabVIEW does NOT coerce the string onto a numeric control,
    /// it fails at Control Value:Set. Only the caller can fix that, by taking the value in as
    /// a string control and converting on the diagram.
    /// </summary>
    public static IEnumerable<KeyValuePair<string, string>> ParseStringMap(
        string? json, string parameterName = "json") =>
        InputMap(json, parameterName).Select(i => i.FromArray
            ? throw new ArgumentException(
                $"{parameterName}: the value of '{i.Name}' is a JSON array, and this route takes TEXT - " +
                "write an array or a cluster as LabVIEW XML (<Array>, <Cluster>).", parameterName)
            : new KeyValuePair<string, string>(i.Name, i.Text));

    /// <summary>One input value: its text, and whether it was written as a native JSON array.</summary>
    internal readonly record struct InputValue(string Name, string Text, bool FromArray);

    /// <summary>
    /// <see cref="ParseStringMap"/> for a route that knows each control's type: a native JSON array
    /// becomes the AIXML literal <see cref="ComValues.FromText"/> reads, and a JSON object is refused
    /// by name. Until 2026-12-17 both went through JsonNode.ToString(), which INDENTS: the line
    /// breaks hid the quotes from the literal's splitter, and <c>["alpha","beta"]</c> reached the VI
    /// as <c>\r\n  "alpha"</c> with the call answering ok (issue #250).
    /// </summary>
    internal static List<InputValue> InputMap(string? json, string parameterName = "json")
    {
        if (string.IsNullOrWhiteSpace(json)) return [];

        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(json);
        }
        catch (Exception e)
        {
            throw new ArgumentException($"{parameterName} is not valid JSON: {e.Message}", parameterName);
        }

        if (parsed is not JsonObject obj)
            throw new ArgumentException(
                $"{parameterName} must be a JSON object of name -> value.", parameterName);

        return [.. obj.Select(pair => pair.Value is JsonArray array
            ? new InputValue(pair.Key, ArrayLiteral(array, $"{parameterName}: '{pair.Key}'"), true)
            : new InputValue(pair.Key, pair.Value is JsonObject
                ? throw new ArgumentException(ObjectRefusal($"{parameterName}: '{pair.Key}'"), parameterName)
                : pair.Value?.ToString() ?? "", false))];
    }

    private static string ObjectRefusal(string where) =>
        $"{where} was given a JSON object, which has no element order. Write a cluster as an array of its " +
        "elements in cluster order ([false,0,\"text\"]) or as LabVIEW XML (<Cluster>).";

    /// <summary>
    /// A native JSON array as an AIXML literal. Text is escaped (<c>\2C</c> and kin) rather than
    /// quoted, because a quote inside an element could end a quoted one; only an EMPTY text is
    /// quoted, since <c>[]</c> is an array of none and <c>[""]</c> an array of one.
    /// </summary>
    internal static string ArrayLiteral(JsonArray array, string where) =>
        "[" + string.Join(",", array.Select(item => item switch
        {
            JsonArray nested => ArrayLiteral(nested, where),
            JsonObject => throw new ArgumentException(ObjectRefusal(where + " (an element)")),
            null => throw new ArgumentException($"{where}: an element is null. Write \"\" for an empty string."),
            _ when item.GetValueKind() == JsonValueKind.String => item.GetValue<string>() is { Length: > 0 } text
                ? System.Text.RegularExpressions.Regex.Replace(text, @"[\\,\[\]{}""]", m => $"\\{(int)m.Value[0]:X2}")
                : "\"\"",
            _ => item.ToJsonString(),
        })) + "]";
}
