namespace LabVIEWMcp.Infra;

/// <summary>
/// Whether NI's gRPC service may be used AT ALL - the user's decision of 2026-12-04.
///
/// It may only when the settings file (<see cref="ServerSettings"/>) carries an explicit
/// <c>"gRPC_enabled": true</c>. Without the file, without the entry, or with any other value the
/// service is DISABLED, and nothing else enables it: not a call's <c>backend: "grpc"</c>, not
/// <c>--aixml-backend</c>, not LABVIEWMCP_AIXML_BACKEND. Until that day a prompt could switch a call
/// to NI's service by naming the backend.
///
/// THE ENTRY PERMITS, IT DOES NOT SELECT. With it the backend is still pylabview unless a call,
/// the flag or the variable names grpc (<see cref="AixmlBackend"/>).
///
/// TWO PLACES ENFORCE IT. <see cref="AixmlBackend.TryResolve(string?, string, out AixmlBackend.Choice, out string)"/>
/// refuses a grpc choice before a route starts, and <see cref="LabVIEWMcp.Grpc.LvaiConnection"/>
/// refuses to open a channel - so a tool that IS NI's service and takes no <c>backend</c> (palette
/// find and drop, Discuss, the monitors, lvai_status) is refused too, and no port is searched.
///
/// The file is read on every check, like <see cref="ServerSettings.FilePath"/>: only a call that
/// would reach NI's service asks, and an edit of the file needs no server restart.
/// </summary>
internal static class GrpcGate
{
    /// <summary>The settings entry, matched without regard to case.</summary>
    public const string Setting = "gRPC_enabled";

    public const string ErrorKind = "grpcDisabled";

    /// <summary>
    /// A process-wide answer in place of the settings file - the test suite's, whose fake gRPC
    /// service is not NI's. Null in the server.
    /// </summary>
    internal static bool? ProcessOverride;

    /// <summary>The same for one async flow, so a test of the gate itself does not disturb its neighbours.</summary>
    internal static readonly AsyncLocal<bool?> FlowOverride = new();

    public static bool Enabled =>
        FlowOverride.Value ?? ProcessOverride ?? ServerSettings.ReadFlag(Setting);

    /// <summary>What a refused call is told: why, and that only the user's settings file changes it.</summary>
    public static string Message =>
        "NI's gRPC service is disabled on this server. Only the entry \"" + Setting + "\": true in " +
        ServerSettings.FilePath + " enables it (absent means false), and that file is the user's to " +
        "edit: no backend argument, command-line flag or environment variable enables it. Omit " +
        "`backend` to work on pylabview; do not write the entry yourself.";

    public static string Refusal() =>
        Json.Error(ErrorKind, Message, new { setting = Setting, settingsFile = ServerSettings.FilePath });
}

/// <summary>A gRPC channel was asked for while <see cref="GrpcGate"/> is shut.</summary>
internal sealed class GrpcDisabledException() : InvalidOperationException(GrpcGate.Message);
