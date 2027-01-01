using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// The contract's `classes` (2026-12-31): created by lvai_generate_contract_stubs between the typedefs a
/// field may be and the stubs a class lists. Without the key a build with classes took the stub tool
/// twice with the class calls between them.
/// </summary>
public class ContractClassesTests
{
    private const string Err = BuildContract.ErrorClusterType;
    private const string Path0 = @"C:\Build\build-contract.json";

    private static string Contract(string classes) => $$"""
        {
          "root": "C:\\Build", "project": "App.lvproj", "panePattern": 4833, {{classes}}
          "types": { "State": "uint16{Off,On}", "Gain": "double", "Limits": "cluster{double.Low,double.High}" },
          "typedefs": { "State": "Controls\\State.ctl" },
          "vis": [
            { "path": "Classes\\Pump\\Start.vi", "owner": "Pump.lvclass", "builder": "classes", "panePattern": 4815,
              "inputs": [ {"name":"Pump in","type":"ref{UDClassInst}","conIdx":11,"connection":"dynamic"},
                          {"name":"error in","type":"{{Err}}","conIdx":8,"connection":"required"} ],
              "outputs": [ {"name":"Pump out","type":"ref{UDClassInst}","conIdx":3,"connection":"dynamic"},
                           {"name":"error out","type":"{{Err}}","conIdx":0,"connection":"recommended"} ] },
            { "path": "Main.vi", "kind": "supplied", "builder": "main", "calls": ["Pump.lvclass:Start.vi"] }
          ]
        }
        """;

    private const string Two = """
        "classes": {
          "Pump":   {"path": "Classes\\Pump\\Pump.lvclass", "fields": "@State.State,@Gain.Range,double.Gain=1", "parent": "Device"},
          "Device": {"path": "Classes\\Device\\Device.lvclass", "description": "Any device."}
        },
        """;

    private static JsonObject Plan(string contract) =>
        JsonNode.Parse(BuildContractTools.Plan(BuildContract.Parse(contract, Path0), Path0, null, null, contract))!.AsObject();

    private static List<string?> Rules(JsonObject plan, string list) => [.. plan[list]!.AsArray().Select(f => (string?)f!["rule"])];

    [Fact]
    public void AParentComesFirstAndAFieldOfATypedefTypeIsBound()
    {
        var jobs = BuildContract.ClassJobs(BuildContract.Parse(Contract(Two), Path0));
        Assert.Equal(["Device", "Pump"], jobs.Select(j => j.Class.Name));
        Assert.Equal((null, "Any device."), (jobs[0].ParentFile, jobs[0].Class.Description));
        Assert.Equal(@"C:\Build\Classes\Device\Device.lvclass", jobs[1].ParentFile);
        // a typedef by reference, a named type that is none expanded, a plain field as it stands
        Assert.Equal("typedef.State,double.Range,double.Gain=1", jobs[1].Fields);
        Assert.Equal(@"C:\Build\Controls\State.ctl", Assert.Single(jobs[1].TypedefFields, f => f.Key == "State").Value);
        var plan = Plan(Contract(Two));
        Assert.True((bool)plan["ok"]!, plan.ToJsonString());
        Assert.DoesNotContain("classNotThere", Rules(plan, "warnings"));
    }

    [Fact]
    public void AMemberWhoseClassNobodyMakesIsSaidByThePlan() =>
        Assert.Contains("classNotThere", Rules(Plan(Contract("")), "warnings"));

    [Theory]
    [InlineData("\"fields\": \"@Nothing.X\"", "classField")]
    [InlineData("\"fields\": \"@Limits.X\"", "classField")]
    [InlineData("\"parent\": \"Nobody\"", "classParent")]
    [InlineData("\"parent\": \"Pump\"", "classParent")]
    public void AFieldOrParentThatIsNotThereIsAnError(string entry, string rule) =>
        Assert.Contains(rule, Rules(Plan(Contract($$$"""
            "classes": {"Pump": {"path": "Classes\\Pump\\Pump.lvclass", {{{entry}}}}},
            """)), "errors"));

    [Theory]
    [InlineData("\"path\": \"Classes\\\\Pump\\\\Other.lvclass\"")]
    [InlineData("\"path\": \"Classes\\\\Pump\\\\Pump.lvclass\", \"field\": \"x\"")]
    public void AnotherFileNameOrAnUnknownKeyIsRefused(string entry) =>
        Assert.Throws<ArgumentException>(() => BuildContract.Parse(Contract($$$"""
            "classes": {"Pump": { {{{entry}}} }},
            """), Path0));
}
