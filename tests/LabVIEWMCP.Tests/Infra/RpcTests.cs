using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>The JSON object of control values every run route reads (<see cref="Rpc.InputMap"/>).</summary>
public class RpcInputMapTests
{
    [Fact]
    public void Blank_input_yields_no_pairs()
    {
        Assert.Empty(Rpc.InputMap(null));
        Assert.Empty(Rpc.InputMap("  "));
    }

    [Fact]
    public void String_values_pass_through()
    {
        var map = Rpc.InputMap("""{"X":"3","Y":"hello"}""").ToDictionary(p => p.Name, p => p.Text);
        Assert.Equal("3", map["X"]);
        Assert.Equal("hello", map["Y"]);
    }

    [Fact]
    public void Numbers_and_booleans_are_stringified_so_both_notations_behave_alike()
    {
        var map = Rpc.InputMap("""{"N":42,"F":3.5,"B":true}""")
            .ToDictionary(p => p.Name, p => p.Text);
        Assert.Equal("42", map["N"]);
        Assert.Equal("3.5", map["F"]);
        Assert.Equal("true", map["B"]);
    }

    [Fact]
    public void Null_value_becomes_an_empty_string_rather_than_throwing()
    {
        var map = Rpc.InputMap("""{"X":null}""").ToDictionary(p => p.Name, p => p.Text);
        Assert.Equal("", map["X"]);
    }

    [Fact]
    public void A_json_array_is_rejected_because_the_map_needs_names()
    {
        var error = Assert.Throws<ArgumentException>(() => Rpc.InputMap("""["a","b"]""").ToList());
        Assert.Contains("JSON object", error.Message);
    }

    [Fact]
    public void Malformed_json_is_rejected_and_names_the_parameter()
    {
        var error = Assert.Throws<ArgumentException>(
            () => Rpc.InputMap("{oops", "inputsJson").ToList());
        Assert.Contains("inputsJson", error.Message);
    }
}

public class RpcGuardTests
{
    [Fact]
    public async Task Passes_through_a_successful_result_untouched()
    {
        Assert.Equal("payload", await Rpc.GuardAsync(() => Task.FromResult("payload")));
    }

    [Fact]
    public async Task Cancellation_is_reported_as_a_cancelled_kind()
    {
        var result = await Rpc.GuardAsync(() => throw new OperationCanceledException());
        Assert.Equal("cancelled", Res.Str(result, "errorKind"));
        Assert.False(Res.Bool(result, "ok"));
    }

    [Fact]
    public async Task Ordinary_exceptions_are_reported_under_their_type_name()
    {
        var result = await Rpc.GuardAsync(() => throw new ArgumentException("bad arg"));
        Assert.Equal("ArgumentException", Res.Str(result, "errorKind"));
        Assert.Contains("bad arg", Res.Str(result, "error"));
    }
}
