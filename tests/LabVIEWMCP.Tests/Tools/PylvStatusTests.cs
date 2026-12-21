using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// pylv_status is the first call of every LabVIEW task ("START HERE"). Its start-up fields were
/// pinned by a test of the gRPC era that went with NI's service (2026-12-21); this one keeps them,
/// and that no field of the removed service comes back.
/// </summary>
public class PylvStatusTests
{
    [Fact]
    public async Task Carries_the_start_up_fields_and_nothing_of_nis_service()
    {
        var result = await new PyLabviewTools().StatusAsync();

        Assert.True(Res.Has(result, "scriptsDirectory"));
        Assert.False(string.IsNullOrEmpty(Res.Str(result, "serverVersion")));
        Assert.False(Res.Has(result, "grpcService"));
        if (!Res.Bool(result, "ok")) return;   // no bundle provisioned in this checkout

        Assert.True(Res.Has(result, "labviewHealth"));
        Assert.True(Res.Obj(result)["labview"]!["activeXCanAttach"] is not null);
    }
}
