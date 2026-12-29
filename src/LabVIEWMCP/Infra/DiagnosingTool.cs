using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace LabVIEWMcp.Infra;

/// <summary>
/// Every served tool, wrapped so that a bad ARGUMENT is answerable. <see cref="ToolArguments"/> has
/// the measurement and the reasoning; this is the shell that applies it.
///
/// A wrapper rather than a change to 26 required parameters across 20 tools: the schema keeps its
/// `required` array - which is real information for the caller - and no tool signature moves.
/// `DelegatingMcpServerTool` is the SDK's own extension point for this ("recommended as a base type
/// when building tools that can be chained around an underlying McpServerTool"), and the binding
/// failure this class catches was measured to be thrown INSIDE the inner tool's InvokeAsync, which
/// is what makes it reachable from here at all.
/// </summary>
internal sealed class DiagnosingTool(McpServerTool inner) : DelegatingMcpServerTool(inner)
{
    private Tool? _served;

    /// <summary>
    /// What the CLIENT is shown: the inner tool with every parameter default folded into its
    /// description. <see cref="ClientSchema"/> has the measurement - a client that reads `default`
    /// as "this field is mandatory" refuses the call before the server sees it, so this is the only
    /// layer that can answer it. Built once; the inner tool's descriptor does not change at run
    /// time, and the SDK asks for this on every tools/list.
    /// </summary>
    public override Tool ProtocolTool => _served ??= Served(base.ProtocolTool);

    private static Tool Served(Tool inner)
    {
        if (inner.InputSchema.ValueKind != JsonValueKind.Object) return inner;

        var rewritten = ClientSchema.WithoutDefaults(inner.InputSchema);

        // Same instance back when nothing changed: a tool with no defaulted parameter should not
        // get a second, equal copy of its descriptor.
        if (rewritten.GetRawText() == inner.InputSchema.GetRawText()) return inner;

        return new Tool
        {
            Name = inner.Name,
            Title = inner.Title,
            Description = inner.Description,
            InputSchema = rewritten,
            OutputSchema = inner.OutputSchema,
            Annotations = inner.Annotations,
            Icons = inner.Icons,
            Meta = inner.Meta,
        };
    }

    public override async ValueTask<CallToolResult> InvokeAsync(
        RequestContext<CallToolRequestParams> request,
        CancellationToken cancellationToken = default)
    {
        var name = ProtocolTool.Name;
        // The ORIGINAL schema, not the one served: the defaults were removed for the client's
        // benefit, and ToolArguments.Accepted reads them to print `type, default 180` in a refusal.
        // Diagnosing an argument against a schema stripped for someone else is how a report starts
        // telling the reader less than the tool knows.
        var schema = base.ProtocolTool.InputSchema;
        var (properties, required) = ToolArguments.Shape(schema);

        var supplied = request.Params?.Arguments;
        // Captured before any renaming, because what the CALLER wrote is the useful half of the
        // report: "you sent vi_path" is what lets the next call be right.
        var received = supplied is null ? [] : supplied.Keys.ToList();

        var renames = supplied is { Count: > 0 }
            ? ToolArguments.Renames(properties, received)
            : [];

        if (request.Params is { } parameters && supplied is { Count: > 0 })
        {
            if (renames.Count > 0)
            {
                // A fresh dictionary rather than an in-place edit: `Arguments` is an IDictionary,
                // but nothing promises the instance the transport built is writable.
                var folded = new Dictionary<string, JsonElement>(supplied, StringComparer.Ordinal);
                foreach (var (from, to) in renames)
                {
                    folded[to] = folded[from];
                    folded.Remove(from);
                }

                parameters.Arguments = folded;
                supplied = folded;
            }
            if (ToolArguments.LineLists(schema, supplied) is { } lines) parameters.Arguments = supplied = lines;
        }

        // BEFORE the missing-required check, because it names the concrete mistake rather than its
        // consequence: a stray `path` is usually WHY a required `viPath` looks absent, and on a tool
        // whose parameters are all optional the required check has nothing to say at all. That was
        // the measured hole - see ToolArguments.Unrecognised.
        var unrecognised = ToolArguments.Unrecognised(properties, received, renames);
        if (unrecognised.Count > 0)
            return Failure(ToolArguments.UnrecognisedArguments(name, schema, unrecognised, received));

        var missing = ToolArguments.Missing(required, supplied?.Keys.ToList());
        if (missing.Count > 0)
            return Failure(ToolArguments.MissingArguments(name, schema, missing, received));

        // Which tool the CLIENT asked for, for the rest of this async flow. The server's AIXML
        // backend default reaches only that tool - not the lvai_generate_vi a class tool calls from
        // C# on its way. AixmlBackend has the reason.
        AixmlBackend.ClientTool.Value = name;

        // Before anything looks at a path: which shares this call names itself. A network path out of
        // a FILE is not opened unless it is on one of them (NetworkPaths).
        NetworkPaths.Enter(supplied);

        // Every top-level call takes a place, and a project change runs ALONE: it waits for the calls
        // running, and the ones that arrive meanwhile wait for it (ParallelCalls). Taken inside the
        // work below, so a long wait is answered like any long call. The place is handed to LateCalls,
        // which releases it when the WORK ends: a call that answered `stillRunning` still drives LabVIEW.
        // A REPEAT THAT COLLECTS a late call of the same key is no new work and takes none.
        var lateKey = LateCalls.Key(name, supplied);
        var place = new Place();
        var changesProject = ParallelCalls.ChangesProject(name, supplied);

        // The versions of the LabVIEW files the call names, read BEFORE it runs, so the answer can
        // say when a file came out saved newer than it was (SaveVersions has the measurements).
        // (the files as LabVIEW may hold them are noted first: StaleLoads)
        // Both after the wait: what the call waited for may have written the same files.
        async Task<CallToolResult> RunInPlaceAsync(CancellationToken token)
        {
            // the class or library this call edits, alone (OwnerTurn) - before its place, so that a
            // call waiting here is not one a project change waits for
            var owner = OwnerTurn.OwnerOf(name, supplied);
            using var turn = owner is null ? null : await OwnerTurn.TakeAsync(owner, token);
            if (owner is not null && turn is null) return Failure(OwnerTurn.BusyJson(name, owner));
            if (owner is not null) OwnerTurn.Adopt(owner);

            var (taken, refusal) = await ParallelCalls.Shared.EnterAsync(name, changesProject, ParallelCalls.MaxWait, token);
            if (refusal is not null) return Failure(ParallelCalls.RefusalJson(name, refusal));
            place.Take(taken);
            ParallelCalls.Adopt(taken);
            foreach (var path in SaveVersions.PathsIn(request.Params?.Arguments?.Select(a => a.Value) ?? []))
                StaleLoads.Note(path);
            var versionsBefore = SaveVersions.Capture(request.Params?.Arguments);
            var faultsBefore = Audited(name) ? InlineAudit.Before(SaveVersions.PathsIn(request.Params?.Arguments?.Select(a => a.Value) ?? [])) : null;
            var startUtc = DateTime.UtcNow;
            try
            {
                return WithNetworkPaths(WithAudit(name,
                    WithSaveVersionCheck(await base.InvokeAsync(request, token),
                                         versionsBefore, request.Params?.Arguments),
                    startUtc, faultsBefore));
            }
            // in the call that wrote the file, not in the next one that reads it
            finally { StaleLoads.SettleAll(); }
        }

        try
        {
            // Answers before the client's 60 s ceiling, whatever the tool (LateCalls has why).
            return await LateCalls.RunAsync(name, lateKey, RunInPlaceAsync, place, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // A wanted-a-string failure is worth ONE retry with the values as their own JSON text.
            // Several parameters take a JSON document or a number in a string - `inputsJson` is a
            // JSON object by its own description, `section` is a heading number - and a client that
            // sends what it was shown gets rejected by the binder. Retrying is the fold that makes
            // those reachable; it happens only after a failure, so a value a tool accepted is never
            // reshaped. See ToolArguments.WantsString for the measurement.
            // Only the parameters the schema declares as `string` are reshaped. Stringifying
            // everything broke any call that paired a JSON-document argument with a bool or a
            // number - see ToolArguments.Stringified for the measurement.
            if (ToolArguments.WantsString(e) &&
                request.Params is { } retryParams &&
                ToolArguments.Stringified(supplied, ToolArguments.StringTyped(schema)) is { } stringified)
            {
                retryParams.Arguments = stringified;
                try
                {
                    // in a place of its own: the first try's went with its work
                    using (place = new Place())
                        return await RunInPlaceAsync(cancellationToken);
                }
                catch (Exception second) when (second is not OperationCanceledException)
                {
                    // Report the ORIGINAL failure: it names the type the binder wanted, which is
                    // the useful half. The retry only ever adds quotes, so its own message is a
                    // consequence of the first problem rather than a second one.
                    return WithNetworkPaths(Failure(ToolArguments.InvocationProblem(name, schema, received, e)));
                }
            }

            return WithNetworkPaths(Failure(ToolArguments.InvocationProblem(name, schema, received, e)));
        }
    }

    /// <summary>The call's place in ParallelCalls, taken once the wait is over and given back once.</summary>
    private sealed class Place : IDisposable
    {
        private IDisposable? _taken;
        private bool _over;

        internal void Take(IDisposable? taken)
        {
            lock (this)
            {
                if (!_over) { _taken = taken; return; }
            }
            taken?.Dispose();
        }

        public void Dispose()
        {
            IDisposable? taken;
            lock (this) { taken = _taken; _taken = null; _over = true; }
            taken?.Dispose();
        }
    }

    /// <summary>
    /// The answer with `saveVersionCheck` added when the call saved a LabVIEW file newer than it was
    /// or than its project pins; any other answer comes back as the same object. Never throws: a
    /// check that fails leaves the tool's own answer alone.
    /// </summary>
    internal static CallToolResult WithSaveVersionCheck(CallToolResult result, SaveVersions.Before before,
                                                        IEnumerable<KeyValuePair<string, JsonElement>>? arguments)
    {
        try
        {
            if (result.Content is not [TextContentBlock { Text: { } text } block]) return result;
            var annotated = SaveVersions.Annotate(text, before, arguments);
            if (ReferenceEquals(annotated, text)) return result;
            block.Text = annotated;
            return result;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return result;
        }
    }

    /// <summary>
    /// The network paths a file named and this call did not open (<see cref="NetworkPaths"/>) - on a
    /// failed call too, where one is often the reason. An answer that is no JSON object gets them as
    /// a second text block.
    /// </summary>
    private static CallToolResult WithNetworkPaths(CallToolResult result)
    {
        if (NetworkPaths.Refused().Count == 0) return result;
        if (result.Content is [TextContentBlock { Text: { } text } block])
        {
            var annotated = NetworkPaths.Annotate(text);
            if (!ReferenceEquals(annotated, text))
            {
                block.Text = annotated;
                return result;
            }
        }
        result.Content.Add(new TextContentBlock { Text = NetworkPaths.Annotate("{}") });
        return result;
    }

    private bool Audited(string name) => ProtocolTool.Annotations?.ReadOnlyHint != true && name != "lvai_audit_files";

    /// <summary>
    /// The offline audit of what this call wrote, added to its answer when it found an error
    /// (<see cref="InlineAudit"/>: report-only, errors only, `ok` untouched). Not on a read-only
    /// tool, not on lvai_audit_files itself, not on a failed call. The audit must never break a
    /// tool, so anything it throws leaves the answer as it was.
    /// </summary>
    private CallToolResult WithAudit(string name, CallToolResult result, DateTime startUtc, IReadOnlySet<(string, string)>? faultsBefore)
    {
        if (result.IsError == true || !Audited(name)) return result;
        try
        {
            for (var i = 0; i < result.Content.Count; i++)
                if (result.Content[i] is TextContentBlock text && InlineAudit.Annotate(text.Text, startUtc, faultsBefore) is { } annotated)
                    result.Content[i] = new TextContentBlock { Text = annotated };
        }
        catch (Exception) { }
        return result;
    }

    /// <summary>
    /// Reported as a tool error carrying the JSON, not as a thrown exception: measured, the content
    /// of an `isError` result reaches the client verbatim, whereas an exception is what gets masked.
    /// </summary>
    private static CallToolResult Failure(string json) => new()
    {
        IsError = true,
        Content = [new TextContentBlock { Text = json }],
    };
}

internal static class DiagnosingToolExtensions
{
    /// <summary>
    /// Wrap every tool registered so far. MUST be called AFTER the registration that adds them
    /// (<c>WithToolsFromAssembly</c>), because it rewrites the descriptors that are already there;
    /// a tool registered afterwards would not be wrapped. The test suite asserts that every served
    /// tool comes back wrapped, so a future SDK that registers tools differently fails there rather
    /// than degrading in silence back to "An error occurred invoking '...'".
    /// </summary>
    public static IMcpServerBuilder WithArgumentDiagnostics(this IMcpServerBuilder builder)
    {
        var services = builder.Services;
        for (var i = 0; i < services.Count; i++)
        {
            var existing = services[i];
            if (existing.ServiceType != typeof(McpServerTool) || existing.IsKeyedService) continue;

            services[i] = ServiceDescriptor.Describe(
                typeof(McpServerTool),
                provider => new DiagnosingTool(Inner(existing, provider)),
                existing.Lifetime);
        }

        return builder;
    }

    /// <summary>The tool the original registration would have produced, whichever shape it used.</summary>
    private static McpServerTool Inner(ServiceDescriptor descriptor, IServiceProvider provider) =>
        (McpServerTool)(descriptor.ImplementationInstance
            ?? descriptor.ImplementationFactory?.Invoke(provider)
            ?? ActivatorUtilities.CreateInstance(provider, descriptor.ImplementationType!));
}
