using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// The contract's `messages` section (2026-12-08, docs/build-contract.md §10): one entry per message
/// naming sender, handler, WHEN it is sent and what its DATA carries, handed by `forBuilder` to both
/// sides. The fixture is the gap of the second ATM cold build with stubs
/// (docs/cold-build-atm-pc-cold-2.md §3.3): `Card Inserted` sent on every change of the Card
/// Simulator with Data TRUE/FALSE, handled as "insert a card" whatever the Data said.
/// </summary>
public class ContractMessagesTests
{
    private const string Err = BuildContract.ErrorClusterType;
    private const string ContractPath = @"C:\Build\build-contract.json";

    private static string Vi(string path, string builder, string extra = "") => $$"""
        { "path": "{{path}}", "builder": "{{builder}}"{{extra}},
          "inputs": [ {"name":"error in","type":"{{Err}}","conIdx":11,"connection":"required"} ],
          "outputs": [ {"name":"error out","type":"{{Err}}","conIdx":15,"connection":"recommended"} ] }
        """;

    private const string CardInserted = """
        { "name": "Card Inserted", "sentBy": "Main.vi", "handledBy": "Handle ATM Command.vi",
          "when": "Card Simulator changes to TRUE - not when it goes back to FALSE",
          "data": "none - the handler ignores Data", "effect": "only in Mode Idle: Mode Account" }
        """;

    private static string Contract(string messages) => $$"""
        {
          "root": "C:\\Build",
          "panePattern": 4833,
          "vis": [
            {{Vi(@"SubVIs\\Read.vi", "leaf")}},
            {{Vi(@"Controller\\Handle ATM Command.vi", "controller", ", \"calls\": [\"Read.vi\"]")}},
            {{Vi(@"Main\\Main.vi", "main", ", \"calls\": [\"Handle ATM Command.vi\"]")}},
            { "path": "Tests\\Test Handle ATM Command.vi", "kind": "test", "builder": "tests",
              "calls": ["Handle ATM Command.vi"] }
          ],
          "messages": [ {{messages}} ]
        }
        """;

    private static JsonObject Plan(string contract, string? builder = null) =>
        JsonNode.Parse(BuildContractTools.Plan(BuildContract.Parse(contract, ContractPath), ContractPath,
                                               null, builder, contract))!.AsObject();

    [Fact]
    public void SenderHandlerAndTheHandlersTestReadTheSameEntry()
    {
        var contract = Contract(CardInserted);

        Assert.True(Plan(contract)["ok"]!.GetValue<bool>(), Plan(contract).ToJsonString());
        foreach (var (builder, you) in new[] { ("main", "send"), ("controller", "handle"), ("tests", "call the handler") })
        {
            var message = Plan(contract, builder)["slice"]!["messages"]!.AsArray().Single()!;
            Assert.Equal(you, message["you"]!.GetValue<string>());
            Assert.Equal("Card Inserted", message["name"]!.GetValue<string>());
            Assert.StartsWith("Card Simulator changes to TRUE", message["when"]!.GetValue<string>());
            Assert.StartsWith("none", message["data"]!.GetValue<string>());
        }
        // a builder the message does not concern gets no `messages` at all
        Assert.Null(Plan(contract, "leaf")["slice"]!["messages"]);
    }

    [Fact]
    public void AVIThatSendsAndHandlesItIsTold()
    {
        var contract = Contract("""
            { "name": "Timeout", "sentBy": ["Main.vi", "Handle ATM Command.vi"], "handledBy": "Handle ATM Command.vi",
              "when": "no activity for 30 s", "data": "none" }
            """);

        var message = Plan(contract, "controller")["slice"]!["messages"]!.AsArray().Single()!;
        Assert.Equal("send and handle", message["you"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("when")]
    [InlineData("data")]
    [InlineData("sentBy")]
    [InlineData("handledBy")]
    public void AnEntryWithoutWhenDataSenderOrHandlerIsRefusedByName(string key)
    {
        var entry = JsonNode.Parse(CardInserted)!.AsObject();
        entry.Remove(key);

        var e = Assert.Throws<ArgumentException>(() => BuildContract.Parse(Contract(entry.ToJsonString()), ContractPath));
        Assert.Contains($"\"{key}\"", e.Message);
        Assert.Contains("Card Inserted", e.Message);
    }

    [Fact]
    public void AnUnknownKeyInAMessageIsRefusedByName()
    {
        var entry = JsonNode.Parse(CardInserted)!.AsObject();
        entry["sender"] = "Main.vi";

        var e = Assert.Throws<ArgumentException>(() => BuildContract.Parse(Contract(entry.ToJsonString()), ContractPath));
        Assert.Contains("sender", e.Message);
        Assert.Contains("Accepted", e.Message);
    }

    [Fact]
    public void ASenderThatIsNoContractVIAndATwiceNamedMessageAreErrors()
    {
        var unknown = JsonNode.Parse(CardInserted)!.AsObject();
        unknown["sentBy"] = "Producer.vi";
        var doc = BuildContract.Parse(Contract(unknown.ToJsonString() + "," + CardInserted), ContractPath);

        var errors = BuildContract.Plan(doc, 4833).Errors;

        Assert.Contains(errors, f => f.Rule == "messageVi" && f.Message.Contains("Producer.vi"));
        Assert.Contains(errors, f => f.Rule == "duplicateMessage" && f.Terminal == "Card Inserted");
    }
}
