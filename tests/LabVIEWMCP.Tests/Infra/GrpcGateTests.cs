using LabVIEWMcp.Grpc;
using LabVIEWMcp.Infra;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// NI's gRPC service is usable only with <c>"gRPC_enabled": true</c> in the settings file - the
/// user's decision of 2026-12-04. The suite opens the gate for the process (CacheRedirect); each
/// test here shuts or opens it for its own flow, or reads a settings file of its own.
/// </summary>
public sealed class GrpcGateTests
{
    private static string SettingsFile(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), "lvmcp-grpc-gate", Guid.NewGuid().ToString("N"), "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void Without_a_settings_file_the_flag_is_false()
    {
        var missing = Path.Combine(Path.GetTempPath(), "lvmcp-grpc-gate", Guid.NewGuid().ToString("N"), "settings.json");
        Assert.False(ServerSettings.ReadFlag(GrpcGate.Setting, missing));
    }

    [Theory]
    [InlineData("""{ "gRPC_enabled": true }""", true)]
    [InlineData("""{ "gRPC_enabled": "True" }""", true)]
    [InlineData("""{ "grpc_enabled": true }""", true)]
    [InlineData("""{ "labviewPref": "64", "gRPC_enabled": true, }""", true)]
    [InlineData("""{ "gRPC_enabled": false }""", false)]
    [InlineData("""{ "gRPC_enabled": "False" }""", false)]
    [InlineData("""{ "gRPC_enabled": 1 }""", false)]
    [InlineData("""{ "gRPC_enabled": "yes" }""", false)]
    [InlineData("""{ "labviewPref": "64" }""", false)]
    [InlineData("""{ "aixmlBackend": "grpc" }""", false)]
    [InlineData("""gRPC_enabled = True""", false)]
    [InlineData("""[true]""", false)]
    public void Only_an_explicit_true_enables(string content, bool expected) =>
        Assert.Equal(expected, ServerSettings.ReadFlag(GrpcGate.Setting, SettingsFile(content)));

    [Fact]
    public void The_suites_settings_file_does_not_exist_so_the_default_is_disabled()
    {
        // CacheRedirect points the settings path at a file that is never written.
        Assert.False(File.Exists(ServerSettings.FilePath));
        Assert.False(ServerSettings.ReadFlag(GrpcGate.Setting));
    }

    [Fact]
    public void A_call_naming_grpc_is_refused_while_disabled()
    {
        GrpcGate.FlowOverride.Value = false;
        AixmlBackend.Inherited.Value = null;

        Assert.False(AixmlBackend.TryResolve("grpc", "lvai_generate_vi", out _, out var error));
        Assert.Equal(GrpcGate.Message, error);
        Assert.Contains("\"errorKind\": \"grpcDisabled\"", AixmlBackend.Refusal(error));
        // a refused choice is not handed down to the tool's inner calls
        Assert.Null(AixmlBackend.Inherited.Value);
    }

    [Fact]
    public void An_inherited_grpc_route_is_refused_while_disabled()
    {
        GrpcGate.FlowOverride.Value = false;
        AixmlBackend.Inherited.Value = new AixmlBackend.Choice(AixmlBackend.Grpc, "inherited from a test");

        Assert.False(AixmlBackend.TryResolve(null, "lvai_exec_state", out _, out var error));
        Assert.Equal(GrpcGate.Message, error);
    }

    [Fact]
    public void Pylabview_and_an_omitted_backend_are_untouched_while_disabled()
    {
        GrpcGate.FlowOverride.Value = false;
        AixmlBackend.Inherited.Value = null;
        Assert.True(AixmlBackend.TryResolve("pylabview", "lvai_generate_vi", out var named, out _));
        Assert.Equal(AixmlBackend.PyLabview, named.Name);

        AixmlBackend.Inherited.Value = null;
        Assert.True(AixmlBackend.TryResolve(null, "lvai_generate_vi", out var byDefault, out _));
        Assert.Equal(AixmlBackend.PyLabview, byDefault.Name);
    }

    [Fact]
    public void Enabled_permits_grpc_and_selects_nothing()
    {
        GrpcGate.FlowOverride.Value = true;
        AixmlBackend.Inherited.Value = null;
        Assert.True(AixmlBackend.TryResolve(null, "lvai_generate_vi", out var byDefault, out _));
        Assert.Equal(AixmlBackend.PyLabview, byDefault.Name);

        AixmlBackend.Inherited.Value = null;
        Assert.True(AixmlBackend.TryResolve("grpc", "lvai_generate_vi", out var named, out _));
        Assert.Equal(AixmlBackend.Grpc, named.Name);
    }

    [Fact]
    public async Task No_channel_is_opened_while_disabled()
    {
        GrpcGate.FlowOverride.Value = false;
        // a port nothing listens on: reaching it would fail differently, and later
        await using var connection = new LvaiConnection(NullLogger<LvaiConnection>.Instance, explicitPort: 1);

        await Assert.ThrowsAsync<GrpcDisabledException>(() => connection.GetClientAsync());

        var answer = await Rpc.GuardAsync(async () =>
        {
            await connection.InvokeAsync((_, _) => Task.FromResult(0));
            return "reached";
        });
        Assert.Contains("\"errorKind\": \"grpcDisabled\"", answer);
        Assert.Contains(GrpcGate.Setting, answer);
        Assert.False(connection.IsConnected);
    }

    [Fact]
    public void The_status_answer_says_whether_grpc_is_enabled()
    {
        GrpcGate.FlowOverride.Value = false;
        Assert.False(LabVIEWMcp.Tools.StatusTools.ServiceIndependent()["grpcEnabled"]!.GetValue<bool>());
        GrpcGate.FlowOverride.Value = true;
        Assert.True(LabVIEWMcp.Tools.StatusTools.ServiceIndependent()["grpcEnabled"]!.GetValue<bool>());
    }
}
