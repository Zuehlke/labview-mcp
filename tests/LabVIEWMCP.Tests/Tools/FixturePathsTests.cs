using System.Xml.Linq;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// A fixture path in the test VI's folder is built relative to the test VI (FixturePaths): the second
/// ATM cold build with stubs wrote them as absolute constants, and a copied build folder broke three
/// test VIs - `Test Read Accounts` (a path input) and `Test Handle ATM Command` (the accounts file
/// inside the state cluster its cases feed AND expect). The shapes are those test VIs', reduced.
/// </summary>
public class FixturePathsTests
{
    private const string TestVi = @"C:\Build\Tests\Test Read Accounts.vi";
    private const string Err = "cluster{bool.status,int32.code,string.source}";
    private const string State = "cluster{path.Accounts File,string.Mode,bool.Card Inserted}";

    private static readonly TestTools.Terminal[] ReadTerminals =
    [
        new("Accounts File", "path", true, "required"),
        new("error in", Err, true, "required"),
        new("Count", "int32", false, "recommended"),
        new("error out", Err, false, "recommended"),
    ];

    private static readonly TestTools.Terminal[] StateTerminals =
    [
        new("State in", State, true, "required"),
        new("error in", Err, true, "required"),
        new("State out", State, false, "recommended"),
        new("error out", Err, false, "recommended"),
    ];

    private static XElement Author(TestTools.Terminal[] terminals, params TestTools.Case[] cases) =>
        XElement.Parse(TestTools.TestAixml(TestVi, "Subject", "Subject.vi", cases, terminals));

    private static IEnumerable<string> Values(XElement root) =>
        root.Descendants("Constant").Select(c => (string?)c.Attribute("value") ?? "");

    [Fact]
    public void APathInputBesideTheTestVIIsBuiltFromTheVIsOwnLocation()
    {
        var root = Author(ReadTerminals, new TestTools.Case("three accounts",
            new() { ["Accounts File"] = @"C:\Build\Tests\Fixtures\Read Accounts\Accounts.txt" },
            new() { ["Count"] = "3" }));

        Assert.Single(root.Elements("Node"), n => (string?)n.Attribute("_name") == "Current VI's Path");
        var build = root.Elements("Node").Single(n => (string?)n.Attribute("_name") == "Build Path");
        var subject = root.Elements("Call").Single(c => (string?)c.Attribute("target") == "Subject.vi");
        Assert.Contains($"Accounts File:{build.Attribute("uid")!.Value}.appended path", (string)subject.Attribute("inputs")!);
        // the relative part only, with the AIXML backslash escape; no absolute path is left
        Assert.Contains(@"Fixtures\5CRead Accounts\5CAccounts.txt", Values(root));
        Assert.DoesNotContain(Values(root), v => v.Contains("Build", StringComparison.Ordinal));
    }

    [Fact]
    public void APathFieldOfAClusterIsBundledIn_InTheInputAndTheExpectation()
    {
        const string file = @"C:\Build\Tests\Fixtures\Handle\Accounts.txt";
        var root = Author(StateTerminals, new TestTools.Case("card inserted",
            new() { ["State in"] = $"[{file},Idle,false]" },
            new() { ["State out"] = $"[{file},Account,true]" }));

        var bundles = root.Elements("Node").Where(n => (string?)n.Attribute("_name") == "Bundle By Name").ToList();
        Assert.Equal(2, bundles.Count);
        Assert.All(bundles, b => Assert.Equal("Accounts File", (string?)b.Attribute("fields")));
        // ONE Current VI's Path for the whole VI, a Build Path per field
        Assert.Single(root.Elements("Node"), n => (string?)n.Attribute("_name") == "Current VI's Path");
        Assert.Equal(2, root.Elements("Node").Count(n => (string?)n.Attribute("_name") == "Build Path"));
        // the cluster constants keep every other field and leave the path empty
        Assert.Contains("[,Idle,false]", Values(root));
        Assert.Contains("[,Account,true]", Values(root));
        Assert.DoesNotContain(Values(root), v => v.Contains("C:", StringComparison.Ordinal));
        // the expectation is still labelled for lvai_set_constant
        Assert.Contains(root.Elements("Constant"), c => (string?)c.Attribute("_name") == "expected 1"
                                                        && (string?)c.Attribute("value") == "[,Account,true]");
    }

    [Fact]
    public void APathOutsideTheTestVIsFolderStaysAbsolute()
    {
        var root = Author(ReadTerminals, new TestTools.Case("elsewhere",
            new() { ["Accounts File"] = @"D:\Data\Accounts.txt" }, new() { ["Count"] = "3" }));

        Assert.DoesNotContain(root.Elements("Node"), n => (string?)n.Attribute("_name") == "Build Path");
        Assert.Contains(@"D:\5CData\5CAccounts.txt", Values(root));
    }
}
