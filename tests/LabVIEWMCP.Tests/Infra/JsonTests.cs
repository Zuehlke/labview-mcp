using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

public class JsonErrorTests
{
    [Fact]
    public void Marks_not_ok_and_names_the_kind()
    {
        var result = Json.Error("rpc", "something broke");

        Assert.False(Res.Bool(result, "ok"));
        Assert.Equal("rpc", Res.Str(result, "errorKind"));
        Assert.Equal("something broke", Res.Str(result, "error"));
        Assert.True(Res.IsNull(result, "detail"));
    }

    [Fact]
    public void Detail_is_serialised_when_supplied()
    {
        var result = Json.Error("rpc", "broke", new { statusCode = "Internal", attempts = 2 });

        var detail = Res.Obj(result)["detail"]!;
        Assert.Equal("Internal", detail["statusCode"]!.GetValue<string>());
        Assert.Equal(2, detail["attempts"]!.GetValue<int>());
    }
}

public class JsonObjectTests
{
    [Fact]
    public void Serialises_a_plain_object_indented()
    {
        var result = Json.Object(new { port = 49379, via = "listener" });

        Assert.Equal(49379, Res.Int(result, "port"));
        Assert.Equal("listener", Res.Str(result, "via"));
        Assert.Contains("\n", result);
    }
}
