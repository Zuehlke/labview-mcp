using LabVIEWMcp.Cli;
using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

// LabVIEW MCP - exposes LabVIEW's private lvai.LVAI gRPC interface as MCP tools.
//
// The modes and flags are listed in CommandLine.Usage, which --help prints, so this file
// and the help text cannot drift apart.

// Answers are written with relaxed JSON escaping since 2026-10-30 (Json.Answer), so an umlaut
// reaches the console as a character rather than `ü` - and a console on a legacy code page
// would garble it. UTF-8 out, whichever mode runs; stdio MCP carries UTF-8 anyway.
try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch (IOException) { }

// a share named on the command line is named by the user (NetworkPaths)
NetworkPaths.TrustProcess(args);

if (CommandLine.HasFlag(args, "--help") ||
    CommandLine.HasFlag(args, "-h") ||
    CommandLine.HasFlag(args, "-?"))
{
    Console.WriteLine(CommandLine.Usage);
    return 0;
}

// Before every other mode, and needing nothing to be running: "which build is this?" is asked
// precisely when an install is suspected of being broken or stale. See ServerVersion.
if (CommandLine.HasFlag(args, "--version"))
{
    Console.WriteLine(ServerVersion.CliText());
    return 0;
}

// Reject a mistyped flag instead of falling through to the stdio server below. That server
// waits on stdin forever, so "-selftest" with one hyphen looked exactly like a hang and was
// reported as one (issue #7). Usage goes to stderr: stdout belongs to the MCP protocol.
if (CommandLine.UnknownFlags(args) is { Count: > 0 } unknownFlags)
{
    foreach (var token in unknownFlags)
    {
        var suggestion = CommandLine.Suggest(token);
        Console.Error.WriteLine(suggestion is null
            ? $"Unknown option: {token}"
            : $"Unknown option: {token} - did you mean {suggestion}?");
    }

    Console.Error.WriteLine();
    Console.Error.WriteLine(CommandLine.Usage);
    return 2;
}

var portOverride = CommandLine.IntArg(args, "--port");

// BEFORE anything that might write a LabVIEW file. Accepts the year or the stamp - see
// LabViewVersionStamp.ParseOverride - and a value that is neither is refused here rather than
// ignored, because a typo that silently falls back to auto-detection is how you get a file
// stamped for the wrong release without ever being told.
if (CommandLine.StringArg(args, "--lvversion") is { Length: > 0 } wantedVersion)
{
    if (LabViewVersionStamp.ParseOverride(wantedVersion) is not { } release)
    {
        Console.Error.WriteLine(
            $"--lvversion '{wantedVersion}' is not a LabVIEW release. Give the year (2025) or the " +
            "stamp (25008000).");
        return 2;
    }
    LabViewVersionStamp.SetOverride(release);
}

// Refused here rather than at the first tool call, for the same reason as --lvversion above: a
// misspelt backend that quietly fell back to grpc would answer a question nobody asked.
if (CommandLine.StringArg(args, AixmlBackend.Flag) is { Length: > 0 } wantedBackend)
{
    if (AixmlBackend.NormaliseSetting(wantedBackend) is not { } backendName)
    {
        Console.Error.WriteLine(
            $"{AixmlBackend.Flag} '{wantedBackend}' is not one of: {string.Join(", ", AixmlBackend.SettingNames)}.");
        return 2;
    }
    AixmlBackend.SetFromCommandLine(backendName);
}

// Said once at start, not only at the first refused call: a server configured for NI's service
// that the settings file does not permit refuses every call that would reach it (GrpcGate).
if (!GrpcGate.Enabled &&
    (AixmlBackend.ServerDefault().Name == AixmlBackend.Grpc || CommandLine.IntArg(args, "--port") is not null))
    Console.Error.WriteLine($"warning: {GrpcGate.Message}");

// The settings file no longer chooses the backend (2026-11-17): drop the retired keys from an old
// file, keeping labviewExe/labviewPref, and delete a file left empty. The old one stays as .bak.
switch (ServerSettings.RemoveRetiredKeys())
{
    case ServerSettings.Cleanup.Rewritten:
        Console.Error.WriteLine($"info: {ServerSettings.FilePath}: removed the retired aixmlBackend/setDefaultDone " +
                                "entries; the previous file is settings.json.bak.");
        break;
    case ServerSettings.Cleanup.Deleted:
        Console.Error.WriteLine($"info: {ServerSettings.FilePath}: held only the retired aixmlBackend/setDefaultDone " +
                                "entries and was deleted; the previous file is settings.json.bak.");
        break;
}

if (CommandLine.HasFlag(args, "--call"))
    return await CallTool.RunAsync(portOverride, CommandLine.StringArg(args, "--call"),
        CommandLine.StringArg(args, "--args"));

if (CommandLine.HasFlag(args, "--tools"))
    return CallTool.List(CommandLine.StringArg(args, "--tools"));

if (CommandLine.HasFlag(args, "--describe-tool"))
    return CallTool.Describe(CommandLine.StringArg(args, "--describe-tool"));

if (CommandLine.HasFlag(args, "--brief"))
    return CallTool.Brief();

if (CommandLine.HasFlag(args, "--selftest"))
    return await SelfTest.RunAsync(
        portOverride, CommandLine.StringArg(args, "--vi"), CommandLine.StringArg(args, "--project"));

if (CommandLine.HasFlag(args, "--dump-schema"))
    return await DumpSchemaAsync(portOverride, CommandLine.StringArg(args, "--dump-schema"));

if (CommandLine.HasFlag(args, "--validate"))
    return await Validate.RunAsync(portOverride, CommandLine.StringArg(args, "--validate"),
        CommandLine.IntArg(args, "--timeout") ?? 120);

if (CommandLine.HasFlag(args, "--watch"))
    return await Watch.RunAsync(portOverride, CommandLine.StringArg(args, "--watch"),
        CommandLine.IntArg(args, "--timeout") ?? 300);

if (CommandLine.HasFlag(args, "--diagram"))
    return await Diagram.RunAsync(portOverride, CommandLine.StringArg(args, "--diagram"),
        CommandLine.StringArg(args, "--out"));

if (CommandLine.HasFlag(args, "--examples"))
    return Examples.Run(CommandLine.StringArg(args, "--examples"),
        CommandLine.IntArg(args, "--limit"),
        CommandLine.HasFlag(args, "--include-specialised"),
        CommandLine.HasFlag(args, "--refresh"));

if (CommandLine.HasFlag(args, "--palette"))
    return Palette.Run(CommandLine.StringArg(args, "--palette"),
        CommandLine.IntArg(args, "--limit"),
        CommandLine.HasFlag(args, "--refresh"));

if (CommandLine.HasFlag(args, "--pane"))
    return await Panes.RunOneAsync(portOverride, CommandLine.StringArg(args, "--pane"));

if (CommandLine.HasFlag(args, "--panes"))
    return Panes.Run(CommandLine.StringArg(args, "--panes"), CommandLine.StringArg(args, "--out"));

if (CommandLine.HasFlag(args, "--corpus"))
    return await Corpus.RunAsync(portOverride, CommandLine.StringArg(args, "--corpus"),
        CommandLine.StringArg(args, "--out"), CommandLine.IntArg(args, "--limit"),
        CommandLine.IntArg(args, "--timeout") ?? 90, CommandLine.StringArg(args, "--skip"),
        CommandLine.IntArg(args, "--restart-every") ?? 40);

if (CommandLine.StringArg(args, "--finish-project") is { Length: > 0 } finishProject)
    return await Classes.FinishProjectAsync(portOverride, finishProject,
        CommandLine.IntArg(args, "--timeout") ?? 420);

if (CommandLine.HasFlag(args, "--ensure-labview"))
    return await EnsureLabView.RunAsync(portOverride, CommandLine.IntArg(args, "--timeout") ?? 300,
        CommandLine.HasFlag(args, "--keep-autosave"));

if (CommandLine.HasFlag(args, "--pylv-status"))
    return PyLabviewCli.Status();

if (CommandLine.HasFlag(args, "--pylv-extract"))
    return await PyLabviewCli.ExtractAsync(CommandLine.StringArg(args, "--pylv-extract"),
        CommandLine.StringArg(args, "--out"), !CommandLine.HasFlag(args, "--no-annotate"));

if (CommandLine.HasFlag(args, "--create-class"))
    return await Classes.CreateAsync(portOverride, CommandLine.StringArg(args, "--create-class"),
        CommandLine.StringArg(args, "--out"), CommandLine.StringArg(args, "--fields"),
        CommandLine.StringArg(args, "--parent"), CommandLine.StringArg(args, "--project"),
        CommandLine.IntArg(args, "--timeout") ?? 180);

if (CommandLine.HasFlag(args, "--create-accessors"))
    return await Classes.CreateAccessorsAsync(portOverride,
        CommandLine.StringArg(args, "--create-accessors"),
        CommandLine.HasFlag(args, "--static"), CommandLine.StringArg(args, "--access"),
        CommandLine.HasFlag(args, "--no-tidy"), CommandLine.StringArg(args, "--project"),
        CommandLine.IntArg(args, "--timeout") ?? 600);

if (CommandLine.HasFlag(args, "--describe-class"))
    return await Classes.DescribeAsync(CommandLine.StringArg(args, "--describe-class"));

// ---- default: MCP server over stdio ----
var builder = Host.CreateApplicationBuilder(args);

// stdout belongs to the MCP protocol. Every log line must go to stderr or the
// transport gets corrupted by our own diagnostics.
builder.Logging.ClearProviders();
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Logging.SetMinimumLevel(LogLevel.Information);

builder.Services.AddSingleton(serviceProvider => new LvaiConnection(
    serviceProvider.GetRequiredService<ILogger<LvaiConnection>>(), portOverride));

builder.Services
    // Server info AND the orchestrator brief as MCP `instructions`: the only text that reaches a
    // plugin user's main session, which never sees CLAUDE.md. docs/server-instructions.md.
    .AddMcpServer(ServerInstructions.Configure)
    .WithStdioServerTransport()
    .WithToolsFromAssembly()
    .WithResourcesFromAssembly()
    // LAST, and it has to be: it wraps the tool registrations the line above just added. Without
    // it a misspelled or missing argument answers "An error occurred invoking 'lvai_describe_vi'."
    // and nothing else - our own masking, measured, not the client's. See Infra/ToolArguments.cs.
    .WithArgumentDiagnostics();

// Has NI's AI add-on been upgraded since last time? The AIXML export cache is keyed on the source
// VI, which cannot see that the GENERATOR changed - so an add-on upgrade would leave entries built
// by the previous one, and a stale export is wrong rather than slow. Checked from disk, before the
// index warms and before any tool can serve a hit, and it needs no running LabVIEW.
{
    var log = LoggerFactory.Create(b =>
    {
        b.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
        b.SetMinimumLevel(LogLevel.Information);
    }).CreateLogger("lvai-version");

    // Before anything reads the cache: bring one left in the old %LOCALAPPDATA% location across.
    // Starting cold instead would cost a silent 55-second example scan on the next first call.
    if (CacheDirectory.MigrateLegacy() is > 0 and var movedFiles)
        log.LogInformation("Moved {Count} cache file(s) from {From} to {To}.",
            movedFiles, CacheDirectory.LegacyRoot, CacheDirectory.Root);

    var verdict = LvaiVersion.Check();

    if (verdict.Changed) log.LogWarning("{Message}", verdict.Describe());
    else log.LogInformation("{Message}", verdict.Describe());

    // Sweep debris a killed or racing writer left in the export cache. Not needed for correctness -
    // half an entry already reads as a miss - but a cache directory full of .tmp files makes a
    // working cache look broken to whoever opens it.
    if (AixmlExportStore.Reap() is > 0 and var reaped)
        log.LogInformation("Reaped {Count} stray file(s) from the AIXML export cache.", reaped);
}

// Build the example index before anyone asks for it. MEASURED: a cold scan costs 55 seconds and
// the in-memory index does not outlive the process, so without this the first lvai_example_index
// call after every restart is a 55-second silence - long enough to read as a hang. The result is
// also written to disk, so this only actually scans on a machine that has never done it, or after
// an explicit refresh. Fire-and-forget on purpose: a machine with no LabVIEW must still serve
// every other tool.
_ = ExampleIndex.WarmAsync();

// Same treatment for the palette index. It reads a comparably large tree - 743 palette files on
// this station - and until it got a disk cache it was rescanned on every single start-up, which
// nothing ever argued for; the example index had a measurement behind it and this one did not.
_ = PaletteIndex.WarmAsync();

// And one resident Python worker with the composer and pylabview imported, so the first
// pylabview call after a start does not pay for the imports (PythonWorkers says what it saves).
_ = PythonWorkers.WarmAsync();

// On the pylabview backend: the reader's exports of the shipping examples, read in the background
// so an example an agent opens is a file copy - and the reader entries of older reader code, which
// can never be hit again, deleted first. ReaderPrewarm says why this is cheap where NI's was not.
_ = ReaderPrewarm.RunAsync(LoggerFactory.Create(b =>
{
    b.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
    b.SetMinimumLevel(LogLevel.Information);
}).CreateLogger("reader-prewarm"));

// Not RunAsync: it disposes the services the moment the client closes stdin. A job that outlived
// its request must first finish and write its answer for the process that replaces this one
// (JobStore; measured 2026-11-22: a closed stdin ended the server in under a second, job and all).
using (var host = builder.Build())
{
    await host.StartAsync();
    await host.WaitForShutdownAsync();
    await JobStore.DrainAsync(TimeSpan.FromMinutes(10));
}
return 0;

static async Task<int> DumpSchemaAsync(int? port, string? outputPath)
{
    var connection = new LvaiConnection(NullLogger<LvaiConnection>.Instance, port);
    await using var _ = connection;

    var result = await new StatusTools(connection).DumpSchemaCoreAsync("summary", outputPath, FileMode.Create);
    Console.WriteLine(result);
    return result.Contains("\"ok\": false") ? 1 : 0;
}
