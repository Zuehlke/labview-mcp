using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// The contract's `typedefs`, `builders` and `notes`, and what mode=plan makes of them: the agents to
/// spawn with their whole prompt, and each agent's `brief` (2026-12-30). In ATM run cold-7 the first agent
/// started 95 s after the contract was valid: eleven typedef calls and seven prompt files came first.
/// </summary>
public class ContractTypedefTests
{
    private const string Err = BuildContract.ErrorClusterType;
    private const string Path0 = @"C:\Build\build-contract.json";

    private static string Contract(string typedefs = """
        "typedefs": {"Command": "Controls\\Command.ctl", "Message": "Controls\\Message.ctl", "Message Queue": "Controls\\Message Queue.ctl"},
        """, string builders = "") => $$"""
        {
          "root": "C:\\Build", "project": "App.lvproj", "panePattern": 4833, {{typedefs}} {{builders}}
          "types": {
            "Message Queue": "ref{Queue}{@Message.Message}",
            "Message": "cluster{@Command.Command,string.Data,cluster{@Command.Inner}.More}",
            "Command": "uint16{Go,Stop}"
          },
          "vis": [
            { "path": "SubVIs\\Send.vi", "builder": "queue",
              "inputs": [ {"name":"Queue in","type":"@Message Queue","conIdx":0,"connection":"required"},
                          {"name":"Commands","type":"array{@Command}","conIdx":5,"connection":"recommended"},
                          {"name":"error in","type":"{{Err}}","conIdx":11,"connection":"required"} ],
              "outputs": [ {"name":"error out","type":"{{Err}}","conIdx":15,"connection":"recommended"} ] },
            { "path": "Main.vi", "kind": "supplied", "builder": "main", "calls": ["Send.vi"] }
          ],
          "testAgents": [ {"builder": "tests-queue", "tests": ["Send.vi"], "writes": ["Test Send.vi"]} ]
        }
        """;

    private static JsonObject Plan(string contract, string? builder = null) =>
        JsonNode.Parse(BuildContractTools.Plan(BuildContract.Parse(contract, Path0), Path0, null, builder, contract))!.AsObject();

    [Fact]
    public void ATerminalOfATypedefTypeIsBoundWithoutNamingTheCtlAgain()
    {
        var doc = BuildContract.Parse(Contract(), Path0);
        Assert.Equal([@"C:\Build\Controls\Message Queue.ctl", @"C:\Build\Controls\Command.ctl", null],
                     doc.Vis[0].Inputs.Select(t => t.Ctl));
        // and the slice prints the path its builder writes, though the contract's entry has no `ctl`
        var slice = Plan(Contract(), "queue")["slice"]!;
        Assert.Equal(@"C:\5CBuild\5CControls\5CCommand.ctl", (string?)slice["vis"]![0]!["inputs"]![1]!["ctl"]);
        Assert.Null(BuildContract.Parse(Contract(typedefs: ""), Path0).Vis[0].Inputs[0].Ctl);
    }

    /// <summary>ATM run cold-15: `types: {}` for the supplied main VI, whose builder read the contract with a script.</summary>
    [Fact]
    public void ASliceCarriesTheTypesTypedefsAndPurposesOfWhatItsVisCall()
    {
        var contract = Contract().Replace("\"builder\": \"queue\",", "\"builder\": \"queue\", \"purpose\": \"Enqueues one Message.\",");
        var slice = Plan(contract, "main")["slice"]!;
        // the callee's `Message Queue`, and the types it is made of
        Assert.Equal(["Command", "Message", "Message Queue"], slice["types"]!.AsObject().Select(t => t.Key));
        Assert.Equal(@"C:\5CBuild\5CControls\5CMessage Queue.ctl", (string?)slice["typedefs"]!["Message Queue"]);
        var use = Assert.Single(slice["calledUse"]!.AsArray())!;
        Assert.Equal(("Send.vi", "Enqueues one Message."), ((string?)use["vi"], (string?)use["purpose"]));
        // its own builder reads the purpose in its own entry, once
        Assert.Null(Plan(contract, "queue")["slice"]!["calledUse"]);
        Assert.Null(Plan(Contract(typedefs: ""), "main")["slice"]!["typedefs"]);
    }

    [Fact]
    public void InnerTypedefsComeFirstAndAreElementsOfTheOuter()
    {
        var levels = BuildContract.TypedefLevels(BuildContract.Parse(Contract(), Path0));
        Assert.Equal(["Command", "Message", "Message Queue"], levels.Select(l => Assert.Single(l).Name));
        Assert.Empty(levels[0][0].Elements);
        // the top-level field only: one nested deeper is expanded, not bound
        Assert.Equal(@"C:\Build\Controls\Command.ctl", Assert.Single(levels[1][0].Elements, e => e.Key == "Command").Value);
        Assert.Single(levels[1][0].Elements);
        Assert.Equal("cluster{uint16{Go,Stop}.Command,string.Data,cluster{uint16{Go,Stop}.Inner}.More}", levels[1][0].Type);
        // a refnum's element
        Assert.Equal(@"C:\Build\Controls\Message.ctl", levels[2][0].Elements["Message"]);
    }

    [Fact]
    public void PlanAnswersTheAgentsToSpawnOneOfEachTypeFirst()
    {
        var spawn = Plan(Contract())["spawn"]!.AsArray();
        Assert.Equal(["main", "tests-queue", "queue"], spawn.Select(s => (string?)s!["builder"]));
        Assert.Equal(["labview-vi-generator", "labview-caraya-unit-test", "labview-vi-generator"], spawn.Select(s => (string?)s!["agent"]));
        Assert.All(spawn, s => Assert.Contains($"forBuilder={(string?)s!["builder"]}", (string?)s!["prompt"]));
    }

    [Fact]
    public void TheBriefCarriesTheNotesOfTheContractAndOfTheBuilder()
    {
        var contract = Contract(builders: """
            "notes": "- Never write Accounts.txt.",
            "builders": {"main": {"notes": "- Drive it once."}, "tests-queue": {"folder": "Tests\\Queue"}},
            """);
        var main = (string?)Plan(contract, "main")["slice"]!["brief"];
        Assert.Contains("SUPPLIED VI", main);
        Assert.Contains("Never write Accounts.txt", main);
        Assert.Contains("Drive it once", main);
        var tests = (string?)Plan(contract, "tests-queue")["slice"]!["brief"];
        Assert.Contains(@"C:\Build\Tests\Queue", tests);
        Assert.Contains("Never write Accounts.txt", tests);
        Assert.DoesNotContain("Drive it once", tests);
        Assert.DoesNotContain("SUPPLIED VI", tests);
    }

    [Fact]
    public void ATypedefWithoutATypeAndAnUnknownBuilderAreErrors()
    {
        var rules = Plan(Contract(typedefs: "\"typedefs\": {\"Nothing\": \"N.ctl\", \"Command\": \"a\\\\C.ctl\", \"Message\": \"b\\\\C.ctl\"},",
                                  builders: "\"builders\": {\"nobody\": {}},"))["errors"]!.AsArray().Select(e => (string?)e!["rule"]).ToList();
        Assert.Contains("typedefWithoutType", rules);
        Assert.Contains("typedefFileTwice", rules);
        Assert.Contains("unknownBuilder", rules);
        Assert.Throws<ArgumentException>(() => BuildContract.Parse(Contract(builders: "\"builders\": {\"main\": {\"note\": \"x\"}},"), Path0));
    }
}
