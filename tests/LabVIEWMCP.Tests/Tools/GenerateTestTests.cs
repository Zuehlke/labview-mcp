using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// The test-VI generator, offline: case parsing and the AIXML it authors. No LabVIEW involved.
///
/// The one that earns its keep is <see cref="EveryAssertionHangsOffDefineTest_NotOffThePreviousOne"/>.
/// Chaining the assertions is the tidier-looking diagram and it silently loses cases - measured, a
/// broken subject reported one failure where two were due, because the later cases never ran. That
/// is invisible in a green run and nearly invisible in a red one, so it is pinned here.
/// </summary>
public sealed class GenerateTestTests
{
    private static readonly List<TestTools.Terminal> Terminals =
    [
        new("celsius", "double", IsInput: true),
        new("fahrenheit", "double", IsInput: false),
    ];

    private static string Author(params TestTools.Case[] cases) =>
        TestTools.TestAixml(@"C:\t\Test Celsius To Fahrenheit.vi", "Celsius To Fahrenheit",
                            "LVMCP Stub abc.vi", cases, Terminals);

    private static TestTools.Case OneCase(string label, string input, string expected) =>
        new(label, new() { ["celsius"] = input }, new() { ["fahrenheit"] = expected });

    // ------------------------------------------------------------------ line breaks, 2026-09-25

    [Theory]
    [InlineData("Your Balance Is:\n$ 550.00")]
    [InlineData("a\r\nb")]
    [InlineData("a\tb")]
    [InlineData("Welcome to Acme Bank\nJennifer Rodriguez\n\nPlease select transaction by using the buttons.")]
    public void AnExpectedValueKeepsItsLineBreaksAndTabs(string expected)
    {
        // Found on the ATM build: a RAW newline in an XML attribute is normalised to a space by the
        // parser, so exactly the multi-line expectations failed. What LabVIEW reads is what an XML
        // parser returns for the attribute - so that is what is asserted here, byte for byte.
        var strings = new List<TestTools.Terminal>
        {
            new("kind", "string", IsInput: true),
            new("message", "string", IsInput: false),
        };
        var root = System.Xml.Linq.XElement.Parse(TestTools.TestAixml(
            @"C:\t\Test Build Message.vi", "Build Message", "LVMCP Stub abc.vi",
            [new("multi-line", new() { ["kind"] = "x" }, new() { ["message"] = expected })],
            strings));

        Assert.Contains(root.Elements("Constant"), c => (string?)c.Attribute("value") == expected);
    }

    [Fact]
    public void TheBackslashRuleStillHoldsBesideTheLineBreaks()
    {
        // The two rules must not interfere: the character references carry no backslash, and a
        // backslash is still the AIXML escape introducer that has to be written \5C.
        var constant = TestTools.Constant(4200, "string", "C:\\data\nnext");

        Assert.Contains("value=\"C:\\5Cdata&#10;next\"", constant);
    }

    // ------------------------------------------------------------------ the direct route, 2026-09-25

    [Fact]
    public void EveryInputConstantIsNamedAfterTheTerminalItFeeds()
    {
        // The label is how lvai_bind_typedef_constants finds a constant, and on the direct route
        // the terminal is the subject's own - typedef included - so an unnamed constant would be
        // a coercion dot nothing can repair.
        var root = System.Xml.Linq.XElement.Parse(Author(OneCase("boiling", "100", "212")));
        var call = root.Elements("Call").First(c => (string?)c.Attribute("target") == "LVMCP Stub abc.vi");
        var fed = ((string)call.Attribute("inputs")!).Split(':')[1].Split('.')[0];

        var constant = root.Elements("Constant").Single(c => (string?)c.Attribute("uid") == fed);
        Assert.Equal("celsius", (string?)constant.Attribute("_name"));
    }

    [Fact]
    public void AClassQualifiedSubjectNameReachesTheCallEscapedAndIntact()
    {
        var xml = TestTools.TestAixml(@"C:\t\Test Read Count.vi", "Read Count",
            @"IMC Counter.lvclass\3ARead Count.vi", [OneCase("x", "1", "2")], Terminals);
        var root = System.Xml.Linq.XElement.Parse(xml);

        Assert.Single(root.Elements("Call"),
            c => (string?)c.Attribute("target") == @"IMC Counter.lvclass\3ARead Count.vi");
    }

    [Fact]
    public void OnlyANotLoadedTargetSendsTheDirectRouteBackToThePlaceholder()
    {
        // the composer's refusal of a Call target it cannot find (resolve.py), as the convert step carries it
        const string notFound = "'Celsius To Fahrenheit.vi' is neither near the caller nor in the installation";
        static System.Text.Json.Nodes.JsonObject Answer(string? failedAt, string convertMessage) =>
            new()
            {
                ["failedAtStep"] = failedAt,
                ["steps"] = new System.Text.Json.Nodes.JsonArray(
                    new System.Text.Json.Nodes.JsonObject
                    {
                        ["step"] = "convert", ["errorKind"] = "composerRefused", ["errorMessage"] = convertMessage,
                    }),
            };

        const string subject = "Celsius To Fahrenheit.vi";
        Assert.True(TestTools.NotResolved(Answer("convert", notFound), subject));
        Assert.True(TestTools.NotResolved(Answer("convert", notFound),
                                          TestTools.SubjectLeaf("Units.lvlib:Celsius To Fahrenheit.vi")));
        // another refusal, a refused target that is NOT the subject (an assert, a setup VI), or a
        // failure at another step, is NOT a fallback: the placeholder route would hide an authoring
        // fault, and the answer has to say so
        Assert.False(TestTools.NotResolved(Answer("convert", "Node 'Frobnicate' has no part"), subject));
        Assert.False(TestTools.NotResolved(Answer("convert",
            "Call 4300: 'Assert Equall.vi' is neither near the caller nor in the installation"), subject));
        Assert.False(TestTools.NotResolved(Answer("connectorPane", notFound), subject));
        Assert.False(TestTools.NotResolved(Answer(null, notFound), subject));
        Assert.False(TestTools.NotResolved(null, subject));
        // a class's member, by its class
        Assert.True(TestTools.NotResolved(Answer("convert",
            "Call 4210: 'Counter.lvclass:Read Count.vi' is neither near the caller nor in the installation"),
            "Counter.lvclass"));
    }

    // ------------------------------------------------------------------ the diagram

    [Fact]
    public void EveryAssertionHangsOffDefineTest_NotOffThePreviousOne()
    {
        var xml = Author(OneCase("boiling", "100", "212"),
                         OneCase("freezing", "0", "32"),
                         OneCase("crossover", "-40", "-40"));
        var root = System.Xml.Linq.XElement.Parse(xml);

        var define = root.Elements("Call")
            .First(c => ((string?)c.Attribute("target"))!.Contains("Define Test"))
            .Attribute("uid")!.Value;

        var assertions = root.Elements("Call")
            .Where(c => ((string?)c.Attribute("target"))!.Contains("Assert Equal"))
            .ToList();

        Assert.Equal(3, assertions.Count);
        Assert.All(assertions, a =>
            Assert.Contains($"error in (no error):{define}.error out",
                            (string?)a.Attribute("inputs")));
    }

    [Fact]
    public void TheDocumentCarriesNoXmlComment_BecauseTheGeneratorRefusesOne()
    {
        // Measured 2026-08-27: a `<!-- case 1 -->` between the groups makes the WHOLE document
        // unparseable - `Error 42 ... Generic error`, which names nothing and points nowhere. The
        // same file with the comment lines stripped validates and generates. Easy to reintroduce
        // while making the output readable, and the error gives no clue, so it is pinned here.
        Assert.DoesNotContain("<!--", Author(OneCase("boiling", "100", "212")));
    }

    [Fact]
    public void TheAssertionsAreMergedIntoOneErrorOut()
    {
        var xml = Author(OneCase("a", "100", "212"), OneCase("b", "0", "32"));
        var root = System.Xml.Linq.XElement.Parse(xml);

        // Two assertions need one merge; three need two. The chain is what collapses them.
        Assert.Single(root.Elements("Node"),
            n => (string?)n.Attribute("_name") == "Merge Errors");
        Assert.Single(root.Elements("Indicator"),
            i => (string?)i.Attribute("_name") == "error out");
    }

    [Fact]
    public void OneCallToTheSubjectPerCase_NotOnePerAssertion()
    {
        var twoOutputs = new List<TestTools.Terminal>
        {
            new("celsius", "double", IsInput: true),
            new("fahrenheit", "double", IsInput: false),
            new("kelvin", "double", IsInput: false),
        };
        var oneCaseTwoChecks = new TestTools.Case(
            "both scales", new() { ["celsius"] = "100" },
            new() { ["fahrenheit"] = "212", ["kelvin"] = "373.15" });

        var xml = TestTools.TestAixml(@"C:\t\Test X.vi", "X", "LVMCP Stub abc.vi",
                                      [oneCaseTwoChecks], twoOutputs);
        var root = System.Xml.Linq.XElement.Parse(xml);

        Assert.Single(root.Elements("Call"),
            c => (string?)c.Attribute("target") == "LVMCP Stub abc.vi");
        Assert.Equal(2, root.Elements("Call")
            .Count(c => ((string?)c.Attribute("target"))!.Contains("Assert Equal")));
    }

    [Fact]
    public void AConstantTakesTheTerminalsOwnType_NotAGuessedOne()
    {
        var strings = new List<TestTools.Terminal>
        {
            new("text in", "string", IsInput: true),
            new("text out", "string", IsInput: false),
        };
        var xml = TestTools.TestAixml(@"C:\t\Test X.vi", "X", "LVMCP Stub abc.vi",
            [new("round trip", new() { ["text in"] = "abc" }, new() { ["text out"] = "abc" })],
            strings);

        Assert.DoesNotContain("type=\"double\"", xml);
        Assert.Contains("type=\"string\" ", xml);
    }

    [Fact]
    public void AnInputWithNoValueIsLeftUnwired_SoTheSubjectsOwnDefaultStands()
    {
        var xml = TestTools.TestAixml(@"C:\t\Test X.vi", "X", "LVMCP Stub abc.vi",
            [new("defaults", [], new() { ["fahrenheit"] = "32" })], Terminals);
        var root = System.Xml.Linq.XElement.Parse(xml);

        var call = root.Elements("Call").First(c => (string?)c.Attribute("target") == "LVMCP Stub abc.vi");
        Assert.Equal("celsius:", (string?)call.Attribute("inputs"));
    }

    [Fact]
    public void TheLabelIsQualifiedPerOutput_OnlyWhenACaseChecksMoreThanOne()
    {
        var single = Author(OneCase("boiling point", "100", "212"));
        Assert.Contains("value=\"boiling point\"", single);
        Assert.DoesNotContain("boiling point - fahrenheit", single);

        var twoOutputs = new List<TestTools.Terminal>
        {
            new("celsius", "double", IsInput: true),
            new("fahrenheit", "double", IsInput: false),
            new("kelvin", "double", IsInput: false),
        };
        var multi = TestTools.TestAixml(@"C:\t\Test X.vi", "X", "LVMCP Stub abc.vi",
            [new("both", new() { ["celsius"] = "100" },
                 new() { ["fahrenheit"] = "212", ["kelvin"] = "373.15" })],
            twoOutputs);

        // A JUnit report with two testcases called "both" is unreadable when one of them fails.
        Assert.Contains("value=\"both - fahrenheit\"", multi);
        Assert.Contains("value=\"both - kelvin\"", multi);
    }

    // ------------------------------------------------------------------ the cases

    [Fact]
    public void ACaseNamingATerminalTheSubjectDoesNotHaveIsCaughtBeforeGeneration()
    {
        var typo = new TestTools.Case("typo", new() { ["celcius"] = "100" },
                                      new() { ["fahrenheit"] = "212" });

        // Caught here because AIXML's own complaint would name the generated constant, not the
        // case that produced it - and 'celcius' for 'celsius' is exactly the mistake that gets made.
        var refused = TestTools.CaseNames([typo], "Celsius To Fahrenheit.vi", Terminals, []);
        Assert.False(refused.Ok);
        Assert.Equal(["celcius"], refused.Unknown);
        Assert.Contains("'celcius'", refused.Message("casesJson"));
        Assert.True(TestTools.CaseNames([OneCase("fine", "100", "212")], "Celsius To Fahrenheit.vi",
                                        Terminals, []).Ok);
    }

    [Theory]
    [InlineData("", "at least one case")]
    [InlineData("not json", "not JSON")]
    [InlineData("[]", "non-empty JSON array")]
    [InlineData("""[{"inputs":{"celsius":"100"},"expect":{"fahrenheit":"212"}}]""", "\"label\"")]
    [InlineData("""[{"label":"x","inputs":{"celsius":"100"}}]""", "asserts nothing")]
    [InlineData("""[{"label":"x","expect":"212"}]""", "not an object")]
    public void AMalformedCaseListIsRefusedByName(string json, string expected) =>
        Assert.Contains(expected,
            Assert.Throws<ArgumentException>(() => TestTools.Case.ParseAll(json)).Message);

    [Fact]
    public void AWellFormedCaseListParses()
    {
        var cases = TestTools.Case.ParseAll(
            """[{"label":"boiling point","inputs":{"celsius":"100"},"expect":{"fahrenheit":"212"}}]""");

        var one = Assert.Single(cases);
        Assert.Equal("boiling point", one.Label);
        Assert.Equal("100", one.Inputs["celsius"]);
        Assert.Equal("212", one.Expect["fahrenheit"]);
    }

    /// <summary>
    /// AN UNKNOWN CASE KEY IS REFUSED BY NAME HERE TOO. Extended from lvai_generate_method_test,
    /// where the silence was actually measured: two test agents reached for a key that did not
    /// exist, had it discarded, and got <c>ok: true</c> for a suite that asserted the opposite of
    /// what they asked. Nothing has been measured going wrong on THIS tool - the guard is here so
    /// the three casesJson tools answer the same way, not because this one has failed.
    /// </summary>
    [Theory]
    [InlineData("""[{"label":"x","inputs":{"a":"1"},"expect":{"b":"2"},"expects":{"c":"3"}}]""")]
    [InlineData("""[{"label":"x","expect":{"b":"2"},"field":"Reading"}]""")]
    [InlineData("""[{"label":"x","expect":{"b":"2"},"expectValue":"2"}]""")]
    public void AnUnknownCaseKeyIsRefused(string json)
    {
        var refusal = Assert.Throws<ArgumentException>(() => TestTools.Case.ParseAll(json));

        Assert.Contains("Accepted:", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("label", refusal.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// THE CONTROL. A guard buys safety cheaply by refusing everything, so the documented case
    /// shape - the one in the agent definition and in docs/labview-unit-testing.md - must still
    /// come through with all three keys.
    /// </summary>
    [Fact]
    public void TheDocumentedCaseShapeIsUnchanged()
    {
        var parsed = TestTools.Case.ParseAll(
            """[{"label":"boiling point","inputs":{"celsius":"100"},"expect":{"fahrenheit":"212"}}]""");

        Assert.Single(parsed);
        Assert.Equal("boiling point", parsed[0].Label);
        Assert.Equal("100", parsed[0].Inputs["celsius"]);
        Assert.Equal("212", parsed[0].Expect["fahrenheit"]);
    }

    /// <summary>A case with no "inputs" at all is legal - a subject that takes none.</summary>
    [Fact]
    public void ACaseWithoutInputsStillParses()
    {
        var parsed = TestTools.Case.ParseAll("""[{"label":"x","expect":{"out":"1"}}]""");

        Assert.Empty(parsed[0].Inputs);
        Assert.Equal("1", parsed[0].Expect["out"]);
    }
}
