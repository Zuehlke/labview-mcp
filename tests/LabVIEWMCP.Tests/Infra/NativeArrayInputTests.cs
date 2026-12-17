using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Fakes;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Issue #250: a native JSON array as an input value was turned into INDENTED JSON text, and
/// <c>["alpha","beta"]</c> reached the VI as <c>\r\n  "alpha"</c> with the call answering ok.
/// </summary>
public class NativeArrayInputTests
{
    private static object? Set(string json, string type)
    {
        var input = Assert.Single(Rpc.InputMap(json));
        Assert.True(input.FromArray);
        var value = ComValues.FromText(input.Text, type, out var problem);
        Assert.Null(problem);
        return value;
    }

    [Theory]
    [InlineData("""["alpha","beta"]""")]
    [InlineData("""["alpha",""]""")]
    [InlineData("""[""]""")]
    [InlineData("""["",""]""")]
    [InlineData("""[]""")]
    [InlineData("""["1,2\r\n3,4","[a]","{b}","say \"hi\", ok","\"q\"","C:\\5Cdata\\x.csv"," lead ","é → ∞"]""")]
    public void A_string_array_arrives_element_for_element(string array) =>
        Assert.Equal(JsonNode.Parse(array)!.AsArray().Select(e => e!.GetValue<string>()),
                     (string[])Set($$"""{"items":{{array}}}""", "array{string}")!);

    [Fact]
    public void Numbers_booleans_grids_and_clusters_arrive_too()
    {
        Assert.Equal([1.5, -2e3], (double[])Set("""{"a":[1.5,-2e3]}""", "array{double}")!);
        Assert.Equal([true, false], (bool[])Set("""{"a":[true,false]}""", "array{bool}")!);
        Assert.Equal(new[,] { { "a,b", "" }, { "c", "]" } },
                     (string[,])Set("""{"a":[["a,b",""],["c","]"]]}""", "array.2{string}")!);
        Assert.Equal([false, 7, "why, then"], (object[])Set("""{"e":[false,7,"why, then"]}""",
                     "cluster{bool.status,int32.code,string.source}")!);
    }

    [Theory]
    [InlineData("""{"e":{"status":false}}""", "'e' was given a JSON object")]
    [InlineData("""{"e":[{"a":1}]}""", "JSON object")]
    [InlineData("""{"e":[null]}""", "element is null")]
    public void What_has_no_literal_is_refused_by_name(string json, string expected) =>
        Assert.Contains(expected, Assert.Throws<ArgumentException>(() => Rpc.InputMap(json, "inputsJson")).Message);

    [Fact]
    public void A_route_that_takes_text_only_refuses_the_array() =>
        Assert.Contains("'a' is a JSON array",
            Assert.Throws<ArgumentException>(() => Rpc.ParseStringMap("""{"a":["x"]}""").ToList()).Message);

    [Theory]
    [InlineData("string", false)]
    [InlineData("double", false)]
    [InlineData("array{string}", true)]
    [InlineData("array.2{double}", true)]
    [InlineData("cluster{bool.a}", true)]
    public void An_array_goes_to_arrays_and_clusters_only(string type, bool taken)
    {
        Assert.Equal(taken, RunTools.ArrayForScalar(fromArray: true, type) is null);
        Assert.Null(RunTools.ArrayForScalar(fromArray: false, type));
    }

    [Fact]
    public void A_batch_names_the_bad_set_before_anything_runs() =>
        Assert.Contains("inputSetsJson[1]: 'e'", Assert.Throws<ArgumentException>(
            () => RunBatch.ParseInputSets("""[{"e":["ok"]},{"e":{"a":1}}]""")).Message);

    [Fact]
    public async Task The_run_tool_answers_badArguments()
    {
        await using var server = await LvaiTestServer.StartAsync();
        var answer = await new RunTools(server.Connection).RunViAndReadValuesAsync(
            server.TempPath("Any.vi"), """{"e":{"a":1}}""", backend: "pylabview");
        Assert.Equal("badArguments", Res.Str(answer, "errorKind"));
    }

    /// <summary>Signals take numbers and booleans as before; a text element would keep its JSON quotes.</summary>
    [Fact]
    public void A_signal_refuses_an_array_holding_text()
    {
        Assert.Equal("[false,[1,2]]", RunTools.ParseSignals("""[{"control":"C","value":[false,[1,2]]}]""")[0].Value);
        foreach (var value in new[] { """["a"]""", """[1,["a"]]""", """{"a":1}""" })
            Assert.Contains("LabVIEW XML", Assert.Throws<ArgumentException>(
                () => RunTools.ParseSignals($$"""[{"control":"C","value":{{value}}}]""")).Message);
    }

    [Fact]
    public void A_step_sets_an_array_with_its_backslashes_single()
    {
        var step = RunningViSteps.Parse("""[{"set":{"Paths":["C:\\a","b"]}}]""")[0];
        Assert.Equal([@"C:\a", "b"],
            (string[])ComValues.FromText(step.Values!["Paths"], "array{string}", out _)!);
    }
}
