using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// `expectJson` on lvai_run_vi_and_read_values (issue #282): a run that completes is not a run
/// that computed the right thing. The issue's own case - a Gap of -4.75 where 4.75 was expected -
/// must fail by name, and 4.75 must pass.
/// </summary>
public sealed class RunExpectationsTests : IDisposable
{
    private readonly PyLabviewStandIn _lv = PyLabviewStandIn.Use();
    private readonly TempTree _dir = new("lvai-expect-tests");

    public RunExpectationsTests()
    {
        _lv.Panel =
        [
            new AixmlComposer.PanelItem("X", "double", false),
            new AixmlComposer.PanelItem("Y", "double", false),
            new AixmlComposer.PanelItem("Gap", "double", true),
        ];
    }

    public void Dispose() => _dir.Dispose();

    /// <summary>Gap = X - Y, or its sign reversed - the miswired caller of the issue.</summary>
    private void Computes(bool reversed) =>
        _lv.OnRun = (_, inputs, names) =>
        {
            double V(string n) => double.Parse(inputs.First(i => i.Name == n).Text, System.Globalization.CultureInfo.InvariantCulture);
            var gap = (V("X") - V("Y")) * (reversed ? -1 : 1);
            return new LabViewCom.RunResult(1, true, true, false, 1, [],
                names.Select(n => new LabViewCom.Reading(n, gap.ToString(System.Globalization.CultureInfo.InvariantCulture), null, gap)).ToList());
        };

    private string Vi() => _dir.Write("Example.vi", "a VI");

    [Fact]
    public async Task The_issues_reversed_sign_fails_by_name_in_a_batch()
    {
        Computes(reversed: true);

        var answer = Res.Obj(await new RunTools().RunViAndReadValuesToolAsync(Vi(),
            inputSetsJson: """[{"X":"3.5","Y":"-1.25"},{"X":"1","Y":"1"}]""",
            expectJson: """[{"Gap":4.75},{"Gap":0}]"""));

        Assert.False(answer["ok"]!.GetValue<bool>());
        Assert.Equal("set 0: Gap expected 4.75, read -4.75", answer["firstFailure"]!.GetValue<string>());
        Assert.Equal(1, answer["expectations"]!["setsFailed"]!.GetValue<int>());
        Assert.Equal(1, answer["expectations"]!["setsPassed"]!.GetValue<int>());
    }

    [Fact]
    public async Task The_correct_result_passes()
    {
        Computes(reversed: false);

        var answer = Res.Obj(await new RunTools().RunViAndReadValuesToolAsync(Vi(),
            inputSetsJson: """[{"X":"3.5","Y":"-1.25"}]""", expectJson: """[{"Gap":4.75}]"""));

        Assert.True(answer["ok"]!.GetValue<bool>());
        Assert.Null(answer["firstFailure"]);
    }

    [Fact]
    public async Task A_single_run_takes_an_object()
    {
        Computes(reversed: true);

        var answer = Res.Obj(await new RunTools().RunViAndReadValuesToolAsync(Vi(),
            inputsJson: """{"X":"3.5","Y":"-1.25"}""", expectJson: """{"Gap":">0"}"""));

        Assert.False(answer["ok"]!.GetValue<bool>());
        Assert.StartsWith("run: Gap expected >0", answer["firstFailure"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_batch_expectation_of_the_wrong_length_runs_nothing()
    {
        var answer = await new RunTools().RunViAndReadValuesToolAsync(Vi(),
            inputSetsJson: """[{"X":"1"},{"X":"2"}]""", expectJson: """[{"Gap":1}]""");

        Assert.Equal("badArguments", Res.Str(answer, "errorKind"));
        Assert.Equal(0, _lv.Runs);
    }

    [Theory]
    [InlineData("""{"n":4}""", """{"n":4.0}""", true)]
    [InlineData("""{"n":0.30000000000000004}""", """{"n":0.3}""", true)]
    [InlineData("""{"b":1}""", """{"b":true}""", false)]
    [InlineData("""{"b":true}""", """{"b":true}""", true)]
    [InlineData("""{"s":"ready"}""", """{"s":"READY"}""", true)]
    [InlineData("""{"a":[1,2,3]}""", """{"a":[1,2,3]}""", true)]
    [InlineData("""{"a":[1,2,4]}""", """{"a":[1,2,3]}""", false)]
    [InlineData("""{"a":[1,2]}""", """{"a":[1,2,3]}""", false)]
    [InlineData("""{"c":{"Count":7}}""", """{"c":{"Count":7,"Name":"x"}}""", true)]
    [InlineData("""{"c.Count":4}""", """{"c":{"Count":7}}""", false)]
    [InlineData("""{"missing":1}""", """{"n":1}""", false)]
    public void Matching(string expect, string values, bool passes)
    {
        var failures = RunExpectations.Check((JsonObject)JsonNode.Parse(expect)!, (JsonObject)JsonNode.Parse(values)!);
        Assert.Equal(passes, failures.Count == 0);
    }

    [Fact]
    public void A_nested_mismatch_is_named_by_its_path()
    {
        var failures = RunExpectations.Check((JsonObject)JsonNode.Parse("""{"Stats":{"Counts":[7,14]}}""")!,
                                             (JsonObject)JsonNode.Parse("""{"Stats":{"Counts":[4,14]}}""")!);

        Assert.Equal("Stats.Counts[0]", Assert.Single(failures).Path);
    }

    /// <summary>A cluster may be written as an input takes it, its elements in order; that failed as "not equal" until 2026-12-26.</summary>
    [Theory]
    [InlineData("""[["12345","John"],["2","Jane"]]""", null)]
    [InlineData("""[["12345","John"],["2","Joan"]]""", "Accounts[1].Name")]
    [InlineData("""[["12345",null],["2",null]]""", null)]
    [InlineData("""[["12345"],["2"]]""", "Accounts[0]")]
    public void A_cluster_is_compared_with_a_list_in_element_order(string expected, string? failsAt)
    {
        var failures = RunExpectations.Check(
            new JsonObject { ["Accounts"] = JsonNode.Parse(expected) },
            (JsonObject)JsonNode.Parse("""{"Accounts":[{"Number":"12345","Name":"John"},{"Number":"2","Name":"Jane"}]}""")!);
        Assert.Equal(failsAt, failures.FirstOrDefault()?.Path);
    }

    /// <summary>An expectation on a CONTROL answered "(not on the panel)" for one that is there (issue #330).</summary>
    [Fact]
    public void A_control_an_expectation_names_is_read_too()
    {
        Assert.True(RunTools.Expected("X", ["Gap", "X"]));
        Assert.True(RunTools.Expected("Settings", ["Settings.Gain"]));
        Assert.False(RunTools.Expected("Y", ["Gap", "X"]));
        Assert.False(RunTools.Expected("Y", null));
    }

    [Fact]
    public async Task A_control_is_compared_and_an_unnamed_one_stays_out_of_the_answer()
    {
        IReadOnlyList<string> read = [];
        _lv.OnRun = (_, _, names) =>
        {
            read = names;
            return new LabViewCom.RunResult(1, true, true, false, 1, [], names.Select(n => new LabViewCom.Reading(n, "2", null, 2.0)).ToList());
        };
        var vi = _dir.Write("Gap.vi", "x");
        var answer = Res.Obj(await new RunTools().RunViAndReadValuesToolAsync(vi, """{"X":2,"Y":1}""", expectJson: """{"X":2,"Gap":2}"""));
        Assert.Equal(["X", "Gap"], read);
        Assert.Equal(2, answer["expectations"]!["passed"]!.GetValue<int>());
    }
}
