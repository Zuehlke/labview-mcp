using Grpc.Core;
using LabVIEWMcp.Tests.Fakes;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

public class StatusToolsApplicationConfigurationTests
{
    [Fact]
    public async Task Returns_the_language_reported_by_the_server()
    {
        await using var server = await LvaiTestServer.StartAsync();
        server.Service.Language = "Japanese";

        var result = await new StatusTools(server.Connection).GetApplicationConfigurationAsync();

        Assert.Equal("Japanese", Res.Str(result, "language"));
    }

    [Fact]
    public async Task An_empty_language_is_still_rendered_as_a_field()
    {
        await using var server = await LvaiTestServer.StartAsync();
        server.Service.Language = "";

        var result = await new StatusTools(server.Connection).GetApplicationConfigurationAsync();

        Assert.True(Res.Has(result, "language"));
        Assert.Equal("", Res.Str(result, "language"));
    }

    [Fact]
    public async Task An_rpc_failure_becomes_a_structured_error_with_a_hint()
    {
        await using var server = await LvaiTestServer.StartAsync();
        await server.Connection.GetClientAsync();          // probe first, then break the RPC
        server.Service.FailWith = StatusCode.Unimplemented;
        server.Service.FailOnMethod = "GetApplicationConfiguration";

        var result = await new StatusTools(server.Connection).GetApplicationConfigurationAsync();

        Assert.False(Res.Bool(result, "ok"));
        Assert.Equal("rpc", Res.Str(result, "errorKind"));
        Assert.Contains("does not implement that RPC", Res.Obj(result)["detail"]!["hint"]!.GetValue<string>());
    }
}
