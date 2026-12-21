using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;
using Microsoft.Extensions.Logging.Abstractions;

namespace LabVIEWMcp.Tests.Support;

/// <summary>
/// The tests' LabVIEW stand-in on the pylabview route: the reader, the composer, the panel reader and
/// an ActiveX run, answered here instead of by Python and LabVIEW. It took over from the fake gRPC
/// service (LvaiTestServer) when NI's service was removed (2026-12-21, docs/grpc-removal-plan.md).
///
/// <see cref="Use"/> sets <see cref="AixmlComposer.StandIn"/> and <see cref="LabViewCom.StandIn"/>
/// for the CALLING async flow only, like FakeGrpcBackend.Use did - call it in the test method (or the
/// constructor) before the tool; a test running beside it keeps the real ones. Every call is counted,
/// so a test can say "LabVIEW was not asked" the way it counted RPCs before.
/// </summary>
internal sealed class PyLabviewStandIn
{
    /// <summary>What a read writes to its AIXML path; null makes the read FAIL (written false).</summary>
    public string? ReadXml { get; set; } = """<VI _name="StandIn.vi" description="stand-in"/>""";

    /// <summary>When set, answers the read instead of <see cref="ReadXml"/>: (viPath, aixmlPath).</summary>
    public Func<string, string, AixmlComposer.Result>? OnRead { get; set; }

    /// <summary>When set, answers a composition: (aixmlPath, viPath). Default: writes a small file at viPath.</summary>
    public Func<string, string, AixmlComposer.Result>? OnCompose { get; set; }

    /// <summary>The composer's report lines a default composition answers.</summary>
    public string[] ComposeReport { get; set; } = [];

    /// <summary>The panel a VI is read to have; null makes the panel read fail.</summary>
    public List<AixmlComposer.PanelItem>? Panel { get; set; } = [];

    /// <summary>When set, answers an ActiveX run: (viPath, inputs, names).</summary>
    public Func<string, IReadOnlyList<LabViewCom.Input>, IReadOnlyList<string>, LabViewCom.RunResult>? OnRun { get; set; }

    /// <summary>LabVIEW's Execution State of a VI: 1 (runnable) unless the test says otherwise.</summary>
    public Func<string, int> ExecState { get; set; } = _ => 1;

    public int Reads;
    public int Composes;
    public int Runs;
    public readonly List<string> ReadVis = [];
    public readonly List<string> ReadTargets = [];
    public readonly List<string> ComposedVis = [];
    public readonly List<(string Vi, IReadOnlyList<LabViewCom.Input> Inputs, IReadOnlyList<string> Names)> RunCalls = [];

    /// <summary>
    /// A connection to NO service, for the tools' constructors until they take none: port 1, where
    /// nothing listens, so a call that still reached NI's route would fail rather than pass.
    /// </summary>
    public static LvaiConnection NoService() => new(NullLogger<LvaiConnection>.Instance, 1);

    public static PyLabviewStandIn Use()
    {
        var stand = new PyLabviewStandIn();
        AixmlComposer.StandIn.Value = new AixmlComposer.Stand
        {
            Read = (vi, target, _) => Task.FromResult(stand.Read(vi, target)),
            Compose = (aixml, vi, _) => Task.FromResult(stand.Compose(aixml, vi)),
            ReadPanel = vi => stand.Panel is { } items ? (items, null) : (null, "stand-in: the panel read failed"),
        };
        LabViewCom.StandIn.Value = new LabViewCom.Stand { Run = stand.Run, ExecState = vi => stand.ExecState(vi) };
        return stand;
    }

    public static AixmlComposer.Result Written(params string[] report) => new(true, false, "No Error", report, 1, 0);

    public static AixmlComposer.Result Failed(string message = "stand-in: the read failed") =>
        new(false, false, message, [], 1, 1);

    public static AixmlComposer.Result Refused(string message) => new(false, true, message, [], 1, 2);

    private AixmlComposer.Result Read(string vi, string target)
    {
        Interlocked.Increment(ref Reads);
        lock (ReadVis) { ReadVis.Add(vi); ReadTargets.Add(target); }
        if (OnRead is { } answer) return answer(vi, target);
        if (ReadXml is null) return Failed();
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, ReadXml);
        return Written();
    }

    private AixmlComposer.Result Compose(string aixml, string vi)
    {
        Interlocked.Increment(ref Composes);
        lock (ComposedVis) ComposedVis.Add(vi);
        if (OnCompose is { } answer) return answer(aixml, vi);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(vi))!);
        File.WriteAllText(vi, "STAND-IN-VI");
        return Written(ComposeReport);
    }

    private LabViewCom.RunResult Run(string vi, IReadOnlyList<LabViewCom.Input> inputs, IReadOnlyList<string> names)
    {
        Interlocked.Increment(ref Runs);
        lock (RunCalls) RunCalls.Add((vi, inputs, names));
        return OnRun is { } answer
            ? answer(vi, inputs, names)
            : new LabViewCom.RunResult(1, true, true, false, 1, [], names.Select(n => new LabViewCom.Reading(n, "", null)).ToList());
    }
}
