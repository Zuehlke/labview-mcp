using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

public class RpcSplitListTests
{
    [Fact]
    public void Null_and_blank_yield_no_entries()
    {
        Assert.Empty(Rpc.SplitList(null));
        Assert.Empty(Rpc.SplitList(""));
        Assert.Empty(Rpc.SplitList("   "));
    }

    [Fact]
    public void Splits_on_comma_semicolon_and_newlines_and_trims()
    {
        var parts = Rpc.SplitList(" a , b;c\nd\r\ne ");
        Assert.Equal(["a", "b", "c", "d", "e"], parts);
    }

    [Fact]
    public void Drops_empty_segments_from_repeated_separators()
    {
        Assert.Equal(["a", "b"], Rpc.SplitList("a,,,;\n,b"));
    }

    [Fact]
    public void Single_value_without_separator_is_kept()
    {
        Assert.Equal([@"C:\path\My.vi"], Rpc.SplitList(@"C:\path\My.vi"));
    }
}

public class RpcParseStringMapTests
{
    [Fact]
    public void Blank_input_yields_no_pairs()
    {
        Assert.Empty(Rpc.ParseStringMap(null));
        Assert.Empty(Rpc.ParseStringMap("  "));
    }

    [Fact]
    public void String_values_pass_through()
    {
        var map = Rpc.ParseStringMap("""{"X":"3","Y":"hello"}""").ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal("3", map["X"]);
        Assert.Equal("hello", map["Y"]);
    }

    [Fact]
    public void Numbers_and_booleans_are_stringified_so_both_notations_behave_alike()
    {
        var map = Rpc.ParseStringMap("""{"N":42,"F":3.5,"B":true}""")
            .ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal("42", map["N"]);
        Assert.Equal("3.5", map["F"]);
        Assert.Equal("true", map["B"]);
    }

    [Fact]
    public void Null_value_becomes_an_empty_string_rather_than_throwing()
    {
        var map = Rpc.ParseStringMap("""{"X":null}""").ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal("", map["X"]);
    }

    [Fact]
    public void A_json_array_is_rejected_because_the_map_needs_names()
    {
        var error = Assert.Throws<ArgumentException>(() => Rpc.ParseStringMap("""["a","b"]""").ToList());
        Assert.Contains("JSON object", error.Message);
    }

    [Fact]
    public void Malformed_json_is_rejected_and_names_the_parameter()
    {
        var error = Assert.Throws<ArgumentException>(
            () => Rpc.ParseStringMap("{oops", "inputsJson").ToList());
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
