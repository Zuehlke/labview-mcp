using LabVIEWMcp.Infra;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// The build contract's offline checks. The fixture is the ATM DQMH cold build of 2026-10-31,
/// reduced: a loose `Deposit.vi` beside the DQMH module's `Account Manager.lvlib:Deposit.vi` is
/// the clash that cost that build a failing Caraya run (Error 403681).
/// </summary>
public class BuildContractTests
{
    private const string Err = BuildContract.ErrorClusterType;

    private static string Pane(string inputs, string outputs) =>
        $"\"inputs\": [{inputs}], \"outputs\": [{outputs}]";

    private static string T(string name, string type, int conIdx, string connection) =>
        $"{{\"name\": \"{name}\", \"type\": \"{type}\", \"conIdx\": {conIdx}, \"connection\": \"{connection}\"}}";

    /// <summary>A compliant leaf on 4833: path in 0, error in 11, accounts out 4, error out 15.</summary>
    private static string Leaf(string path, string calls = "") =>
        $"{{\"path\": \"{path}\", \"builder\": \"leaf\", " +
        Pane(T("Path", "path", 0, "recommended") + "," + T("error in", Err, 11, "required"),
             T("Accounts", "array{string}", 4, "recommended") + "," + T("error out", Err, 15, "recommended")) +
        (calls.Length > 0 ? $", \"calls\": [{calls}]" : "") + "}";

    private static BuildContract.Document Doc(string vis, string extra = "") =>
        BuildContract.Parse($"{{ {extra} \"root\": \"C:\\\\Build\", \"vis\": [{vis}] }}", @"C:\Build\build-contract.json");

    private static BuildContract.PlanResult Plan(string vis, string extra = "") =>
        BuildContract.Plan(Doc(vis, extra), 4833);

    [Fact]
    public void ACompliantContractHasNoErrorsAndOrdersItsWaves()
    {
        var result = Plan(Leaf(@"SubVIs\\Read.vi") + "," + Leaf(@"SubVIs\\Find.vi", "\"Read.vi\"") + "," +
                          Leaf(@"Main\\Main.vi", "\"Find.vi\", \"Read.vi\""));

        Assert.Empty(result.Errors);
        Assert.Equal(3, result.Waves.Count);
        Assert.Equal("Read.vi", result.Waves[0].Single().FileName);
        Assert.Equal("Main.vi", result.Waves[2].Single().FileName);
    }

    [Fact]
    public void AnUnknownKeyIsRefusedByName()
    {
        var e = Assert.Throws<ArgumentException>(() =>
            Doc("{\"path\": \"A.vi\", \"inptus\": []}"));
        Assert.Contains("inptus", e.Message);
        Assert.Contains("Accepted", e.Message);
    }

    [Fact]
    public void ANamedTypeIsExpandedAndAnUndefinedOneRefused()
    {
        var doc = Doc("{\"path\": \"A.vi\", \"kind\": \"existing\", \"inputs\": [{\"name\": \"S\", \"type\": \"@State\", \"conIdx\": 0}]}",
                      "\"types\": {\"State\": \"cluster{bool.Card Inserted}\"},");
        Assert.Equal("cluster{bool.Card Inserted}", doc.Vis[0].Inputs[0].Type);

        Assert.Throws<ArgumentException>(() =>
            Doc("{\"path\": \"A.vi\", \"inputs\": [{\"name\": \"S\", \"type\": \"@Nope\", \"conIdx\": 0}]}"));
    }

    /// <summary>A NESTED `@Name` - inside an array or cluster, and inside another named type - is
    /// expanded too; until 2026-11-29 only a whole-type `@Name` was (field report 2026-11-28).</summary>
    [Fact]
    public void ANestedNamedTypeIsExpanded()
    {
        var types = "\"types\": {\"Range\": \"cluster{double.Min,double.Max}\", " +
                    "\"Range Set\": \"array{@Range}\", \"Config\": \"cluster{@Range.range,int32.n}\"},";
        var doc = Doc("{\"path\": \"A.vi\", \"kind\": \"existing\", \"inputs\": [" +
                      "{\"name\": \"C\", \"type\": \"@Config\", \"conIdx\": 0}," +
                      "{\"name\": \"R\", \"type\": \"@Range Set\", \"conIdx\": 1}," +
                      "{\"name\": \"L\", \"type\": \"array{@Range}\", \"conIdx\": 2}]}", types);

        Assert.Equal("cluster{cluster{double.Min,double.Max}.range,int32.n}", doc.Vis[0].Inputs[0].Type);
        Assert.Equal("array{cluster{double.Min,double.Max}}", doc.Vis[0].Inputs[1].Type);
        Assert.Equal("array{cluster{double.Min,double.Max}}", doc.Vis[0].Inputs[2].Type);

        var e = Assert.Throws<ArgumentException>(() =>
            Doc("{\"path\": \"A.vi\", \"inputs\": [{\"name\": \"S\", \"type\": \"array{@Nope}\", \"conIdx\": 0}]}"));
        Assert.Contains("@Nope", e.Message);
    }

    [Fact]
    public void ALooseVIBesideAModuleVIOfTheSameNameIsNamedAndABareCallIsAmbiguous()
    {
        var module = "{\"path\": \"Libraries\\\\Account Manager\\\\Deposit.vi\", \"owner\": \"Account Manager.lvlib\", \"kind\": \"existing\"}";
        var result = Plan(module + "," + Leaf(@"SubVIs\\Deposit.vi") + "," +
                          Leaf(@"Tests\\Test Deposit.vi", "\"Deposit.vi\""));

        Assert.Contains(result.Warnings, w => w.Rule == "sameFileName");
        var ambiguous = Assert.Single(result.Errors, e => e.Rule == "ambiguousCall");
        Assert.StartsWith(@"rename SubVIs\Deposit.vi", ambiguous.Fix);
        Assert.Contains("Account Manager.lvlib:Deposit.vi", ambiguous.Fix);
    }

    [Fact]
    public void AQualifiedCallResolvesWithoutAmbiguity()
    {
        var module = "{\"path\": \"Libraries\\\\Account Manager\\\\Deposit.vi\", \"owner\": \"Account Manager.lvlib\", \"kind\": \"existing\"}";
        var result = Plan(module + "," + Leaf(@"SubVIs\\Deposit.vi") + "," +
                          Leaf(@"Main.vi", "\"Account Manager.lvlib:Deposit.vi\", \"SubVIs\\\\Deposit.vi\""));

        Assert.DoesNotContain(result.Errors, e => e.Rule == "ambiguousCall");
        Assert.Equal(2, result.Waves.Count);
    }

    [Fact]
    public void TwoLooseVIsOfOneNameAreAnError()
    {
        var result = Plan(Leaf(@"A\\X.vi") + "," + Leaf(@"B\\X.vi"));
        Assert.Contains(result.Errors, e => e.Rule == "sameFileNameTwice");
    }

    /// <summary>
    /// The ATM AF cold build of 2026-12-08: four `Message Enqueuer` terminals with no `class` passed
    /// plan and were then skipped by the stub tool. Plan names them now; an absolute `class` (an
    /// installation class) and a class member's own class terminal pass.
    /// </summary>
    [Fact]
    public void AClassObjectWithNoNamedClassIsAPlanError()
    {
        string Vi(string path, string enqueuer, string owner = "") =>
            $"{{\"path\": \"{path}\", \"builder\": \"main\", {owner}" +
            Pane(enqueuer + "," + T("error in", Err, 11, "required"), T("error out", Err, 15, "recommended")) + "}";
        const string bare = "{\"name\": \"Enqueuer\", \"type\": \"ref{UDClassInst}\", \"conIdx\": 0, \"connection\": \"required\"}";
        const string named = "{\"name\": \"Enqueuer\", \"type\": \"ref{UDClassInst}\", \"conIdx\": 0, \"connection\": \"required\", " +
                             "\"class\": \"C:\\\\vi.lib\\\\Message Enqueuer.lvclass\"}";

        var missing = Plan(Vi(@"Main\\Send.vi", bare)).Errors.Single(e => e.Rule == "classUnnamed");
        Assert.Equal("Enqueuer", missing.Terminal);
        Assert.Contains("\"class\"", missing.Fix);

        Assert.DoesNotContain(Plan(Vi(@"Main\\Send.vi", named)).Errors, e => e.Rule == "classUnnamed");
        Assert.DoesNotContain(Plan(Vi(@"Pump\\Get.vi", bare, "\"owner\": \"Pump.lvclass\", ")).Errors,
                              e => e.Rule == "classUnnamed");
    }

    [Fact]
    public void TheHouseRulesForANewVIAreEachNamed()
    {
        var vi = "{\"path\": \"A.vi\", " + Pane(
            T("Path", "path", 0, "recommended") + "," + T("error in (no error)", Err, 11, "recommended"),
            "{\"name\": \"Out\", \"type\": \"string\", \"conIdx\": 4}") + "}";
        var rules = Plan(vi).Errors.Select(e => e.Rule).ToList();

        Assert.Contains("errorInLabel", rules);
        Assert.Contains("noErrorOut", rules);
        Assert.Contains("outputRequired", rules); // connection omitted means required
    }

    [Fact]
    public void ErrorInNotRequiredIsAWarning_andItsTypeMustBeTheErrorCluster()
    {
        var vi = "{\"path\": \"A.vi\", " + Pane(
            T("error in", "cluster{bool.status}", 11, "recommended"),
            T("error out", Err, 15, "recommended")) + "}";
        var rules = Plan(vi).Errors.Select(e => e.Rule).ToList();

        Assert.DoesNotContain("errorInNotRequired", rules);   // stated flags stand (issue #294)
        Assert.Contains("errorInNotRequired", Plan(vi).Warnings.Select(w => w.Rule));
        Assert.Contains("errorClusterType", rules);
    }

    [Fact]
    public void AnInputOnTheOutputEdgeAndASlotOffThePatternAreViolations()
    {
        // 4833: conIdx 4 is top RIGHT, and 25 is a slot of neither 4833 nor the widened 4834
        var vi = "{\"path\": \"A.vi\", " + Pane(
            T("Path", "path", 4, "recommended") + "," + T("error in", Err, 11, "required"),
            T("X", "string", 25, "recommended") + "," + T("error out", Err, 15, "recommended")) + "}";
        var pane = Plan(vi).Errors.Where(e => e.Rule == "pane").ToList();

        Assert.Contains(pane, e => e.Terminal == "Path");
        Assert.Contains(pane, e => e.Terminal == "X");
    }

    /// <summary>The ATM build's Find Account.vi: outputs up to conIdx 19 came out on 4834.</summary>
    [Fact]
    public void ConIdxBeyondTheStationPatternIsCheckedAgainstTheWidenedOne()
    {
        // 4834 (6x2x2x2x2x6) as the generator produced it: error in 5, error out 19
        var vi = "{\"path\": \"Find Account.vi\", " + Pane(
            T("Accounts", "array{string}", 0, "recommended") + "," + T("error in", Err, 5, "required"),
            T("Found", "bool", 14, "recommended") + "," + T("error out", Err, 19, "recommended")) + "}";
        var result = Plan(vi);

        Assert.Equal(BuildContract.WidenedPattern, result.PatternOf[0]);
        Assert.Contains(result.Warnings, w => w.Rule == "patternWidened");
        Assert.DoesNotContain(result.Errors, e => e.Message.Contains("is not a slot"));
    }

    [Fact]
    public void AClassMemberIsCheckedAgainst4815NotTheStationDefault()
    {
        // 4815: error in 8, error out 0 - the station's 11/15 would be wrong here
        var member = "{\"path\": \"C\\\\M.vi\", \"owner\": \"C.lvclass\", " + Pane(
            T("error in", Err, 8, "required"), T("error out", Err, 0, "recommended")) + "}";
        var result = Plan(member);

        Assert.DoesNotContain(result.Errors, e => e.Rule == "pane");
        Assert.Equal(4815, result.PatternOf[0]);
    }

    [Fact]
    public void ASuppliedPanelAndAToolMadeVIAreNotHeldToTheHouseRules()
    {
        var result = Plan("{\"path\": \"Main.vi\", \"kind\": \"supplied\"}," +
                          "{\"path\": \"M.vi\", \"kind\": \"existing\", \"owner\": \"M.lvlib\"}");
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void ACycleIsAnError()
    {
        var result = Plan(Leaf("A.vi", "\"B.vi\"") + "," + Leaf("B.vi", "\"A.vi\""));
        Assert.Contains(result.Errors, e => e.Rule == "callCycle");
    }

    [Fact]
    public void TwoBuildersInOneFolderAreWarnedAbout()
    {
        var other = Leaf(@"SubVIs\\B.vi").Replace("\"leaf\"", "\"ui\"");
        var result = Plan(Leaf(@"SubVIs\\A.vi") + "," + other);
        Assert.Contains(result.Warnings, w => w.Rule == "sharedOutputDirectory");
    }

    [Fact]
    public void AnUnknownCallIsExternalNotAnError()
    {
        var result = Plan(Leaf("A.vi", "\"Simple Error Handler.vi\""));
        Assert.Empty(result.Errors);
        Assert.Contains(result.Warnings, w => w.Rule == "externalCall");
    }

    [Fact]
    public void AnInstallationNamesakeIsNamed()
    {
        var result = BuildContract.Plan(Doc(Leaf("Trim Whitespace.vi")), 4833,
            name => name == "Trim Whitespace.vi" ? @"vi.lib\string.mnu" : null);
        Assert.Contains(result.Warnings, w => w.Rule == "installationNamesake");
    }

    // ---------------------------------------------------------------- verify

    private static BuildContract.Vi OneLeaf() => Doc(Leaf("A.vi")).Vis[0];

    [Fact]
    public void ABuiltPaneEqualToTheContractHasNoDifferences()
    {
        var differences = BuildContract.Compare(OneLeaf(),
            [new("Path", "path", 0, "recommended"), new("error in", "cluster{bool.status, int32.code, string.source}", 11, "required")],
            [new("Accounts", "array{string}", 4, "recommended"), new("error out", Err, 15, "recommended")]);
        Assert.Empty(differences);
    }

    [Fact]
    public void EveryKindOfDeviationIsNamed()
    {
        var differences = BuildContract.Compare(OneLeaf(),
            [new("Path", "string", 1, "recommended"), new("error in", Err, 11, null), new("Extra", "bool", 2, "optional")],
            [new("error out", Err, 15, "recommended")]);

        Assert.Contains(differences, d => d.Contains("'Path' type string"));
        Assert.Contains(differences, d => d.Contains("'Path' sits on conIdx 1"));
        Assert.Contains(differences, d => d.Contains("'Accounts' is not on the built pane"));
        Assert.Contains(differences, d => d.Contains("'Extra' is on the built pane but not in the contract"));
        Assert.DoesNotContain(differences, d => d.StartsWith("'error in' is required"));
    }

    // ---------------------------------------------------------------- issue #218: one qualified name, two files

    private const string TwoReads =
        "{\"path\": \"A/Read.vi\", \"owner\": \"Device.lvlib\", \"kind\": \"existing\"}," +
        "{\"path\": \"B/Read.vi\", \"owner\": \"device.lvlib\", \"kind\": \"existing\"}";

    private const string TwoReadsSwapped =
        "{\"path\": \"B/Read.vi\", \"owner\": \"device.lvlib\", \"kind\": \"existing\"}," +
        "{\"path\": \"A/Read.vi\", \"owner\": \"Device.lvlib\", \"kind\": \"existing\"}";

    [Theory]
    [InlineData(TwoReads)]
    [InlineData(TwoReadsSwapped)]
    public void TwoFilesUnderOneQualifiedNameAreAnErrorInEitherOrder(string vis)
    {
        var result = Plan(vis);
        var finding = Assert.Single(result.Errors, f => f.Rule == "duplicateQualifiedName");
        Assert.Contains("A/Read.vi", finding.Message);
        Assert.Contains("B/Read.vi", finding.Message);
    }

    [Theory]
    [InlineData(TwoReads)]
    [InlineData(TwoReadsSwapped)]
    public void AQualifiedSelectorMatchesBothFilesAndAPathOnlyItsOwn(string vis)
    {
        var doc = Doc(vis);
        var index = BuildContract.QualifiedIndex(doc);
        Assert.Equal(2, BuildContract.Resolve(doc, index, "Device.lvlib:Read.vi")!.Count);
        Assert.Equal(2, BuildContract.Resolve(doc, index, @"Device.lvlib\3ARead.vi")!.Count);
        Assert.Equal("A/Read.vi", BuildContract.Resolve(doc, index, "A/Read.vi")!.Single().Path);
        Assert.Contains("by its path", BuildContract.AmbiguityHint("Device.lvlib:Read.vi"));
    }

    // ---------------------------------------------------------------- issue #229: a literal path that spells \3A

    private const string LiteralAndQualified =
        "{\"path\": \"A/Read.vi\", \"owner\": \"Meter.lvlib\", \"kind\": \"existing\"}," +
        "{\"path\": \"Meter.lvlib\\\\3ARead.vi\", \"kind\": \"existing\"}";

    private const string LiteralAndQualifiedSwapped =
        "{\"path\": \"Meter.lvlib\\\\3ARead.vi\", \"kind\": \"existing\"}," +
        "{\"path\": \"A/Read.vi\", \"owner\": \"Meter.lvlib\", \"kind\": \"existing\"}";

    /// <summary>`Meter.lvlib\3ARead.vi` is a Windows path AND, decoded, the qualified name of
    /// another entry: it was resolved as the qualified name and verification silently checked
    /// A/Read.vi. Both are answered now - ambiguous - and the unambiguous spellings each name one.</summary>
    [Theory]
    [InlineData(LiteralAndQualified)]
    [InlineData(LiteralAndQualifiedSwapped)]
    public void ALiteralPathSpellingAnEscapedColonIsNeverSilentlyAnotherEntry(string vis)
    {
        var doc = Doc(vis);
        var index = BuildContract.QualifiedIndex(doc);
        var both = BuildContract.Resolve(doc, index, @"Meter.lvlib\3ARead.vi")!;
        Assert.Equal(2, both.Count);
        Assert.Contains("'/'", BuildContract.AmbiguityHint(@"Meter.lvlib\3ARead.vi"));
        Assert.Equal(@"Meter.lvlib\3ARead.vi", BuildContract.Resolve(doc, index, "Meter.lvlib/3ARead.vi")!.Single().Path);
        Assert.Equal("A/Read.vi", BuildContract.Resolve(doc, index, "Meter.lvlib:Read.vi")!.Single().Path);
    }

    /// <summary>With no qualified namesake the literal spelling names its own entry (it was refused).</summary>
    [Fact]
    public void ALiteralPathSpellingAnEscapedColonNamesItsEntryWhenNothingElseMatches()
    {
        var doc = Doc("{\"path\": \"Meter.lvlib\\\\3ARead.vi\", \"kind\": \"existing\"}");
        Assert.Equal(@"Meter.lvlib\3ARead.vi",
            BuildContract.Resolve(doc, BuildContract.QualifiedIndex(doc), @"Meter.lvlib\3ARead.vi")!.Single().Path);
    }

    [Fact]
    public void OneOwnedEntryPerQualifiedNameIsNoError() =>
        Assert.DoesNotContain(Plan("{\"path\": \"A/Read.vi\", \"owner\": \"Device.lvlib\", \"kind\": \"existing\"}," +
                                   "{\"path\": \"B/Read.vi\", \"owner\": \"Other.lvlib\", \"kind\": \"existing\"}").Errors,
                              f => f.Rule == "duplicateQualifiedName");

    // ---------------------------------------------------------------- issue #220: a repeated label

    [Fact]
    public void ALabelRepeatedInTheContractIsThisVisDifferenceNotAnException()
    {
        var vi = Doc("{\"path\": \"Scale.vi\", \"builder\": \"s\", " +
                     Pane(T("x", "double", 0, "required") + "," + T("x", "double", 1, "recommended") + "," +
                          T("error in", Err, 11, "required"),
                          T("error out", Err, 15, "recommended")) + "}").Vis[0];

        var differences = BuildContract.Compare(vi,
            [new("x", "double", 0, "required"), new("error in", Err, 11, "required")],
            [new("error out", Err, 15, "recommended")]);

        var only = Assert.Single(differences);
        Assert.Contains("'x' is 2 terminals in the contract", only);
        Assert.Contains("conIdx 0, 1", only);
    }

    [Fact]
    public void ALabelRepeatedOnTheBuiltPaneIsThisVisDifferenceNotAnException()
    {
        var differences = BuildContract.Compare(OneLeaf(),
            [new("Path", "path", 0, "recommended"), new("Path", "path", 1, "optional"), new("error in", Err, 11, "required")],
            [new("Accounts", "array{string}", 4, "recommended"), new("error out", Err, 15, "recommended")]);

        Assert.Contains("'Path' is 2 terminals on the built pane", Assert.Single(differences));
    }

    [Fact]
    public void ADuplicateLabelIsExplainedByTheCaseAtHand()
    {
        var twoInputs = Plan("{\"path\": \"Scale.vi\", \"kind\": \"existing\", \"inputs\": [" +
                             "{\"name\": \"x\", \"type\": \"double\", \"conIdx\": 0}, {\"name\": \"x\", \"type\": \"double\", \"conIdx\": 1}]}");
        var f = Assert.Single(twoInputs.Errors, e => e.Rule == "duplicateTerminalName");
        Assert.Equal("'x' is 2 inputs (conIdx 0, 1). A Call addresses a terminal by its label, so it cannot tell them " +
                     "apart, and mode=verify cannot compare the pane.", f.Message);
        Assert.DoesNotContain("an output", f.Message);

        var inAndOut = Plan("{\"path\": \"Scale.vi\", \"kind\": \"existing\", " +
                            "\"inputs\": [{\"name\": \"x\", \"type\": \"double\", \"conIdx\": 0}], " +
                            "\"outputs\": [{\"name\": \"x\", \"type\": \"double\", \"conIdx\": 4}]}");
        Assert.StartsWith("'x' is an input and an output (conIdx 0, 4). LabVIEW refuses",
            Assert.Single(inAndOut.Errors, e => e.Rule == "duplicateTerminalName").Message);
    }

    // ---------------------------------------------------------------- issue #221: the class a terminal carries

    private static BuildContract.Vi MotorReader(string promisedClass) =>
        Doc("{\"path\": \"Read Speed.vi\", \"kind\": \"existing\", \"inputs\": [" +
            $"{{\"name\": \"Motor in\", \"type\": \"ref{{UDClassInst}}\", \"conIdx\": 0, \"class\": \"{promisedClass}\"}}]}}").Vis[0];

    [Theory]
    [InlineData("Motor/Motor.lvclass", null)]
    [InlineData("Pump/Pump.lvclass", "'Motor in' carries Motor.lvclass, promised Pump.lvclass")]
    public void AnExplicitClassIsComparedByFileName(string promised, string? expected)
    {
        var differences = BuildContract.Compare(MotorReader(promised),
            [new("Motor in", "ref{UDClassInst}", 0, null, null, ["Motor.lvclass"])], []);
        if (expected is null) Assert.Empty(differences);
        else Assert.Equal(expected, Assert.Single(differences));
    }

    [Fact]
    public void AQualifiedExportedClassNameIsComparedByItsFileName() =>
        Assert.Empty(BuildContract.Compare(MotorReader("Motor/Motor.lvclass"),
            [new("Motor in", "ref{UDClassInst}", 0, null, null, [@"Drives.lvlib\3AMotor.lvclass"])], []));

    [Fact]
    public void MissingOrAmbiguousClassEvidenceLeavesTheOtherChecksToSpeak()
    {
        Assert.Empty(BuildContract.Compare(MotorReader("Pump/Pump.lvclass"),
            [new("Motor in", "ref{UDClassInst}", 0, null)], []));
        Assert.Empty(BuildContract.Compare(MotorReader("Pump/Pump.lvclass"),
            [new("Motor in", "ref{UDClassInst}", 0, null, null, ["Motor.lvclass", "Gear.lvclass"])], []));
    }

    [Fact]
    public void AWrongStructuralTypeStillDiffersBeforeAnyClassCheck() =>
        Assert.Contains("type double", Assert.Single(BuildContract.Compare(MotorReader("Pump/Pump.lvclass"),
            [new("Motor in", "double", 0, null, null, ["Motor.lvclass"])], [])));

    [Fact]
    public void TheExportNamesTheClassOfEachTerminalByUid()
    {
        var parsed = ViTerminals.Parse("""
            <VI _name="Read Speed.vi" description="">
              <Control _name="Motor in" type="ref{UDClassInst}" conIdx="0" outputs="value:" uid="4200" uid_parent="root"/>
              <Indicator _name="Speed" type="double" conIdx="4" inputs="value:" uid="4201" uid_parent="root"/>
            </VI>
            <?lvmcp classes uid="4200" names="Motor.lvclass"?>
            """)!;
        Assert.Equal(["Motor.lvclass"], parsed.Inputs.Single().Classes!);
        Assert.Null(parsed.Outputs.Single().Classes);
    }

    // ---------------------------------------------------------------- issue #222: white space inside a field label

    private static BuildContract.Vi Controller(string field) =>
        Doc("{\"path\": \"Connect.vi\", \"kind\": \"existing\", \"inputs\": [" +
            $"{{\"name\": \"Config\", \"type\": \"{field}\", \"conIdx\": 0}}]}}").Vis[0];

    [Theory]
    [InlineData("cluster{string.controller address,int32.port}", true)]
    [InlineData("cluster{ string.controller address , int32.port }", true)]
    [InlineData("cluster{string.controlleraddress,int32.port}", false)]
    [InlineData("cluster{string.controller host,int32.port}", false)]
    [InlineData("cluster{string.controller  address,int32.port}", false)]
    public void WhiteSpaceInsideAFieldLabelCountsAndAroundDelimitersDoesNot(string promised, bool matches)
    {
        var differences = BuildContract.Compare(Controller(promised),
            [new("Config", "cluster{string.controller address, int32.port}", 0, null)], []);
        Assert.Equal(matches, differences.Count == 0);
    }

    [Fact]
    public void TheErrorClusterIsStillRecognisedWithAnySpacing() =>
        Assert.Equal(BuildContract.Normalise(Err), BuildContract.Normalise("cluster{ bool.status , int32.code, string.source }"));

    /// <summary>`string[]` passed until 2026-12-26 and failed at the typedefs (ATM run 47); one finding for each mistake.</summary>
    [Fact]
    public void ATypeTheComposerCannotReadIsRefusedOnce()
    {
        var leaf = Leaf("Read.vi").Replace("array{string}", "@Menu") + "," + Leaf("Find.vi").Replace("array{string}", "@Menu");
        var result = Plan(leaf, "\"types\": {\"Menu\": \"cluster{string[].Left Menu}\"},");
        var finding = Assert.Single(result.Errors, e => e.Rule == "unreadableType");
        Assert.Contains("array{string}", finding.Fix);
        Assert.Contains("Menu", finding.Message);

        Assert.Contains(Plan(Leaf("Read.vi").Replace("array{string}", "dbl")).Errors, e => e.Rule == "unreadableType" && e.Terminal == "Accounts");
        Assert.DoesNotContain(Plan(Leaf("Read.vi")).Errors, e => e.Rule == "unreadableType");
    }
}
