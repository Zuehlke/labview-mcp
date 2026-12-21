using LabVIEWMcp.Infra;
using LabVIEWMcp.Grpc;
using LabVIEWMcp.Tests.Fakes;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// The start-up check moved to pylv_status (2026-11-06): it must answer the fields that need no NI
/// service (lvai_status, which also carried them, was removed 2026-12-21).
/// </summary>
public class StatusWithoutServiceTests
{

    [Fact]
    public async Task Pylv_status_carries_the_start_up_fields_on_either_branch()
    {
        await using var server = await LvaiTestServer.StartAsync();

        var result = await new PyLabviewTools(server.Connection).StatusAsync();

        Assert.True(Res.Has(result, "scriptsDirectory"));
        Assert.False(string.IsNullOrEmpty(Res.Str(result, "serverVersion")));
        if (!Res.Bool(result, "ok")) return;   // no bundle provisioned in this checkout

        Assert.True(Res.Has(result, "labviewHealth"));
        Assert.True(Res.Obj(result)["labview"]!["activeXCanAttach"] is not null);
    }

    /// <summary>
    /// Issue #157: pylv_status - the first call of every task - sent a gRPC probe to every TCP
    /// listener of LabVIEW.exe, among them NI GOOP Development Suite's UML Modeller listener. On
    /// pylabview it asks NI's service nothing, even with a live one waiting.
    /// </summary>
    [Fact]
    public async Task Pylv_status_does_not_ask_nis_service_even_when_one_is_live()
    {
        await using var server = await LvaiTestServer.StartAsync();

        var result = await new PyLabviewTools(server.Connection).StatusAsync();

        Assert.False(server.Connection.IsConnected);
        if (!Res.Bool(result, "ok")) return;   // no bundle provisioned in this checkout
        var service = Res.Obj(result)["grpcService"]!;
        Assert.False(service["probed"]!.GetValue<bool>());
        Assert.Null(service["reachable"]);
    }
}
