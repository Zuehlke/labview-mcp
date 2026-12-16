using System.Text.Json;
using System.Text.Json.Nodes;
using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Cli;

/// <summary>
/// Any served tool, run once from the command line with no MCP server: <c>--call</c>, with
/// <c>--tools</c>, <c>--describe-tool</c> and <c>--brief</c> beside it (issue #246, docs/cli-mode.md).
///
/// THE SAME WRAPPER AS THE SERVER, not a copy of it: the tools are registered exactly as Program.cs
/// registers them and <see cref="DiagnosingTool"/> is invoked directly, so argument folding, the
/// backend choice, the project guard, saveVersionCheck and audit cannot drift apart. No transport is
/// started and no protocol is spoken - the McpServer object below is only what the SDK's request
/// type asks for.
///
/// What one process per call changes is set in <see cref="OneCallPerProcess"/>.
/// </summary>
internal static class CallTool
{
    internal const int Answered = 0, Failed = 1, NotMade = 2;

    /// <summary>
    /// 0: the tool answered, and the answer says whether the work succeeded. 1: the tool threw.
    /// 2: the call was not made - unknown tool, bad arguments, project change refused.
    /// </summary>
    public static async Task<int> RunAsync(int? port, string? name, string? argsSource)
    {
        OneCallPerProcess();
        await using var provider = Serve(port);
        if (Find(provider, name) is not { } tool) return Unknown(provider, name);

        Dictionary<string, JsonElement> arguments;
        try
        {
            arguments = ReadArguments(argsSource);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Console.WriteLine(Json.Error("badArguments",
                $"--args could not be read as a JSON object: {e.Message}",
                new { hint = "Give a file holding one JSON object, or - for stdin. Inline JSON loses its quotes in some shells." }));
            return NotMade;
        }

        try
        {
            var result = await InvokeAsync(provider, tool, arguments);
            var answer = TextOf(result);
            Console.WriteLine(answer);
            return ExitCode(result, answer);
        }
        finally { PythonWorkers.StopAll(); }
    }

    /// <summary>
    /// The differences of one process per call: no client drops the call at 60 s, so it is waited for
    /// to its end; and what a later call needs to know is on disk, or asked of the other processes.
    /// </summary>
    private static void OneCallPerProcess()
    {
        LateCalls.AnswerWithin = LateCalls.Never;
        LabViewOwnership.OnDisk = true;
        AcrossProcesses.Enabled = true;
        // as the server does at its start: a cache in the old place, exports of an older NI add-on
        CacheDirectory.MigrateLegacy();
        LvaiVersion.Check();
    }

    private static ServiceProvider Serve(int? port)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(sp => new LvaiConnection(sp.GetRequiredService<ILogger<LvaiConnection>>(), port));
        services.AddMcpServer(ServerInstructions.Configure)
            .WithToolsFromAssembly(typeof(InspectTools).Assembly)
            .WithArgumentDiagnostics();
        return services.BuildServiceProvider();
    }

    internal static async Task<CallToolResult> InvokeAsync(IServiceProvider provider, McpServerTool tool,
                                                           IDictionary<string, JsonElement> arguments)
    {
        await using var server = McpServer.Create(
            new StreamServerTransport(Stream.Null, Stream.Null), new McpServerOptions(), serviceProvider: provider);
        var call = new CallToolRequestParams { Name = tool.ProtocolTool.Name, Arguments = arguments };
        var request = new RequestContext<CallToolRequestParams>(
            server, new JsonRpcRequest { Method = RequestMethods.ToolsCall, Id = new RequestId(1) }, call)
        { Services = provider };

        var work = tool.InvokeAsync(request).AsTask();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // a sign of life for whoever watches: a call has no 60 s limit here, but a shell has one
        while (await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(30))) != work)
            Console.Error.WriteLine($"[{call.Name}] still running ({clock.Elapsed.TotalSeconds:F0} s)");
        return await work;
    }

    internal static string TextOf(CallToolResult result) =>
        string.Join(Environment.NewLine, result.Content.Select(c =>
            c is TextContentBlock text ? text.Text : JsonSerializer.Serialize(c, McpJsonUtilities.DefaultOptions)));

    internal static int ExitCode(CallToolResult result, string answer)
    {
        if (result.IsError != true) return Answered;
        try
        {
            var error = JsonNode.Parse(answer);
            return error?["errorKind"]?.GetValue<string>() switch
            {
                "projectChangeWhileParallel" => NotMade,
                // the wrapper answers badArguments for whatever was thrown, and names the exception:
                // none, or one of the binder's, means that the tool never ran
                "badArguments" => error["detail"]?["exception"]?.GetValue<string>()
                    is null or nameof(ArgumentException) or nameof(JsonException) ? NotMade : Failed,
                _ => Failed,
            };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return Failed; }
    }

    /// <summary>A file, inline JSON, or - for stdin; nothing at all is no arguments.</summary>
    internal static Dictionary<string, JsonElement> ReadArguments(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return [];
        var text = source == "-" ? Console.In.ReadToEnd()
            : source.TrimStart().StartsWith('{') ? source
            : File.ReadAllText(source);
        // Windows PowerShell 5.1 pipes and writes a BOM, which is not JSON
        return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(text.TrimStart('\uFEFF'))
               ?? throw new JsonException("null is not an object.");
    }

    /// <summary><c>--tools [query]</c>: one line per tool whose name or text holds every word.</summary>
    public static int List(string? query)
    {
        using var provider = Serve(null);
        var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var all = Tools(provider);
        var hits = all.Where(t => words.All(w =>
            $"{t.Name} {t.Title} {t.Description}".Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        foreach (var t in hits)
            Console.WriteLine($"{t.Name}{(t.Annotations?.ReadOnlyHint == true ? "  [read-only]" : "")}  -  " +
                              (t.Title ?? t.Description?.Trim().Split('\n')[0].Trim()));
        Console.Error.WriteLine($"{hits.Count} of {all.Count} tools. --describe-tool <name> prints one in full.");
        return Answered;
    }

    /// <summary><c>--describe-tool name</c>: what an MCP client is shown of it, as JSON.</summary>
    public static int Describe(string? name)
    {
        using var provider = Serve(null);
        if (Find(provider, name) is not { } tool) return Unknown(provider, name);
        var t = tool.ProtocolTool;
        Console.WriteLine(Json.Document(new JsonObject
        {
            ["name"] = t.Name,
            ["title"] = t.Title,
            ["readOnly"] = t.Annotations?.ReadOnlyHint == true,
            ["description"] = t.Description,
            ["arguments"] = JsonNode.Parse(t.InputSchema.GetRawText()),
        }));
        return Answered;
    }

    /// <summary><c>--brief</c>: the orchestrator brief a server hands its client at the start.</summary>
    public static int Brief()
    {
        Console.WriteLine(ServerInstructions.Text);
        return Answered;
    }

    private static List<Tool> Tools(IServiceProvider provider) =>
        provider.GetServices<McpServerTool>().Select(t => t.ProtocolTool).OrderBy(t => t.Name, StringComparer.Ordinal).ToList();

    private static McpServerTool? Find(IServiceProvider provider, string? name) =>
        provider.GetServices<McpServerTool>()
            .FirstOrDefault(t => string.Equals(t.ProtocolTool.Name, name, StringComparison.OrdinalIgnoreCase));

    private static int Unknown(IServiceProvider provider, string? name)
    {
        var similar = string.IsNullOrWhiteSpace(name) ? []
            : Tools(provider).Select(t => t.Name).Where(n => n.Contains(name, StringComparison.OrdinalIgnoreCase)).Take(10).ToArray();
        Console.WriteLine(Json.Error("unknownTool",
            string.IsNullOrWhiteSpace(name) ? "Name a tool; --tools lists them." : $"No tool is named '{name}'; --tools lists them.",
            new { similar }));
        return NotMade;
    }
}
