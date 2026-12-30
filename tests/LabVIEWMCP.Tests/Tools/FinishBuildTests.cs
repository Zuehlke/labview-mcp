using System.Text.Json.Nodes;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// lvai_finish_build: what the closing step reads out of a build contract (docs/build-contract.md §11). The steps
/// themselves are other tools' and tested there; the whole call was measured in LabVIEW on ATM run cold-9's VIs.
/// </summary>
public sealed class FinishBuildTests : IDisposable
{
    private readonly TempTree _dir = new("lvai-finish");
    private readonly PyLabviewStandIn _lv = PyLabviewStandIn.Use();

    public void Dispose() => _dir.Dispose();

    private const string Contract = """
        { "application": "ATM", "root": ".", "project": "ATM.lvproj",
          "types": { "Account": "cluster{string.Name}" }, "typedefs": { "Account": "Controls\\Account.ctl" },
          "builders": { "tests": { "folder": "Tests\\Accounts" } },
          "vis": [
            { "path": "Main.vi", "builder": "main", "calls": ["Read.vi", "Ask.vi"] },
            { "path": "SubVIs\\Accounts\\Read.vi", "owner": "ATM.lvlib", "builder": "a" },
            { "path": "SubVIs\\Panel\\Ask.vi", "owner": "ATM.lvlib", "builder": "a" },
            { "path": "Shared\\Old.vi", "kind": "existing" } ],
          "testAgents": [ { "builder": "tests", "tests": ["Read.vi"], "writes": ["Test Read.vi", "Test Ask"] } ] }
        """;

    private string Tree(params string[] without)
    {
        var contract = _dir.Write("build-contract.json", Contract);
        _dir.Write("ATM.lvproj", "<?xml version='1.0' encoding='UTF-8'?><Project Type=\"Project\"><Item Name=\"My Computer\" Type=\"My Computer\"/></Project>");
        foreach (var file in new[] { "Main.vi", @"SubVIs\Accounts\Read.vi", @"SubVIs\Panel\Ask.vi", @"Shared\Old.vi", @"Controls\Account.ctl",
                                     @"Tests\Accounts\Test Read.vi", @"Tests\Accounts\Test Ask.vi", @"Tests\Accounts\Helper.vi",
                                     @"Tests\Accounts\Test Extra.vi", @"Tests\Accounts\Work\Test Copy.vi" })
            if (!without.Contains(file)) _dir.Write(file, "a file");
        return contract;
    }

    private static FinishBuildTools.Closing Plan(string contract, params string[] extra)
    {
        var plan = FinishBuildTools.PlanOf(BuildContract.Parse(File.ReadAllText(contract), contract), extra, out var refusal);
        Assert.Null(refusal);
        return plan!;
    }

    private static string[] Names(IEnumerable<string> paths) => [.. paths.Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal)];

    [Fact]
    public void The_contract_names_everything_the_closing_step_needs()
    {
        var plan = Plan(Tree());
        Assert.Empty(plan.Missing);
        Assert.Equal(["Main.vi"], Names(plan.TopLevel));                       // existing code is not listed again
        // the one its agent added by splitting a test VI runs too, and is named
        Assert.Equal(["Test Ask.vi", "Test Extra.vi", "Test Read.vi"], Names(plan.Suite));
        Assert.Equal(@"Tests\Accounts\Run All Tests.vi", Path.GetRelativePath(_dir.Root, plan.Runner!));
        // the helper is listed, a work copy one folder down is not
        Assert.Equal(["Helper.vi", "Run All Tests.vi", "Test Ask.vi", "Test Extra.vi", "Test Read.vi"], Names(plan.TestFolderVis));
        Assert.Equal([@"Tests\Accounts\Test Extra.vi"], plan.AddedToSuite);

        var library = Assert.Single(plan.Libraries);
        Assert.Equal((Path.Combine(_dir.Root, "ATM.lvlib"), false), (library.Path, library.Exists));
        Assert.Equal(["Accounts", "Panel", "Typedefs"], library.Folders.Keys);
        Assert.Equal(["Account.ctl", "Ask.vi", "Read.vi"], Names(library.Members));
        Assert.Equal(["Ask.vi", "Main.vi", "Read.vi"], Names(plan.Check));
    }

    [Fact]
    public void A_second_call_adds_only_what_the_library_lacks()
    {
        var contract = Tree();
        _dir.Write("ATM.lvlib", "<?xml version='1.0' encoding='UTF-8'?><Library LVVersion=\"26008000\"><Item Name=\"Accounts\" Type=\"Folder\">" +
                                "<Item Name=\"Read.vi\" Type=\"VI\" URL=\"../SubVIs/Accounts/Read.vi\"/></Item>" +
                                "<Item Name=\"Account.ctl\" Type=\"VI\" URL=\"../Controls/Account.ctl\"/></Library>");
        var library = Assert.Single(Plan(contract).Libraries);
        Assert.True(library.Exists);
        Assert.Equal(["Ask.vi"], Names(library.Members));
    }

    [Fact]
    public void A_class_goes_into_the_folder_above_its_own()
    {
        var contract = Tree();
        var cls = _dir.Write(@"Classes\Pump\Pump.lvclass", "a class");
        Assert.Equal([cls], Assert.Single(Plan(contract, cls).Libraries).Folders["Classes"]);
    }

    [Fact]
    public async Task An_unfinished_build_is_refused_with_nothing_written()
    {
        var contract = Tree(@"SubVIs\Panel\Ask.vi", @"Tests\Accounts\Test Ask.vi");
        var answer = Res.Obj(await new FinishBuildTools().FinishBuildAsync(contract));
        Assert.Equal("notReady", answer["errorKind"]!.GetValue<string>());
        Assert.Contains("Ask.vi", answer["error"]!.GetValue<string>());
        Assert.Contains("Test Ask.vi (tests)", answer["error"]!.GetValue<string>());
        Assert.False(File.Exists(Path.Combine(_dir.Root, "ATM.lvlib")));
        Assert.Equal(0, _lv.Composes);
    }

    [Fact]
    public void A_suite_that_is_not_green_keeps_the_runners_own_error()
    {
        var run = System.Text.Json.Nodes.JsonNode.Parse("""
            {"ok":false,"note":"The run wrote no JUnit report.","runnerErrorOut":{"code":1},"repeated":{"firstRunMs":5}}
            """)!.AsObject();

        var red = FinishBuildTools.SuiteAnswer(run, "Run All Tests.vi", 18);
        run["ok"] = true;
        var green = FinishBuildTools.SuiteAnswer(run, "Run All Tests.vi", 18);

        Assert.Equal(1, red["runnerErrorOut"]!["code"]!.GetValue<int>());
        Assert.NotNull(red["note"]);
        Assert.Null(green["runnerErrorOut"]);
        Assert.NotNull(green["repeated"]);
    }

    [Fact]
    public void A_broken_vi_and_an_unread_one_are_both_named()
    {
        var (read, bad) = FinishBuildTools.States((JsonObject)JsonNode.Parse("""
            {"results":[{"viPath":"a.vi","execState":1},{"viPath":"b.vi","execState":0},{"viPath":"c.vi","execState":-1},{"viPath":"d.vi","execState":3}]}
            """)!);
        Assert.Equal(3, read);
        Assert.Equal(["b.vi", "c.vi"], bad.Select(b => b!["viPath"]!.GetValue<string>()));
    }
}
