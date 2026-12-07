using System.Xml.Linq;
using LabVIEWMcp.Infra;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Contract STUBS (lvai_generate_contract_stubs): the AIXML a stub is composed from, which VIs get
/// one, and the pane pattern it lands on. The route itself - a caller composed against a stub keeps
/// its link when the real VI replaces the stub - was measured on 2026-12-07
/// (docs/build-contract.md §9); these tests hold the pieces that measurement relied on.
/// </summary>
public class BuildContractStubTests
{
    private const string Err = BuildContract.ErrorClusterType;

    private static string T(string name, string type, int conIdx, string connection) =>
        $"{{\"name\": \"{name}\", \"type\": \"{type}\", \"conIdx\": {conIdx}, \"connection\": \"{connection}\"}}";


    private static string Scale(string extra = "") =>
        "{\"path\": \"Sub\\\\SP Scale.vi\", \"builder\": \"scale\"" + extra + ", \"inputs\": [" +
        T("x", "double", 0, "required") + "," + T("factor", "double", 1, "required") + "," +
        T("error in", Err, 11, "required") + "], \"outputs\": [" +
        T("y", "double", 4, "recommended") + "," + T("error out", Err, 15, "recommended") + "]}";

    private static BuildContract.Document Doc(string vis) =>
        BuildContract.Parse($"{{ \"root\": \"C:\\\\Build\", \"vis\": [{vis}] }}", @"C:\Build\build-contract.json");

    [Fact]
    public void TheStubCarriesEveryPaneTerminalAndPassesTheErrorThrough()
    {
        var vi = Doc(Scale()).Vis[0];
        var root = XElement.Parse(BuildContract.StubAixml(vi));

        Assert.Equal("SP Scale.vi", (string?)root.Attribute("_name"));
        var controls = root.Elements("Control").ToDictionary(e => (string)e.Attribute("_name")!);
        var indicators = root.Elements("Indicator").ToDictionary(e => (string)e.Attribute("_name")!);
        Assert.Equal(["x", "factor", "error in"], controls.Keys);
        Assert.Equal(["y", "error out"], indicators.Keys);

        Assert.Equal("1", (string?)controls["factor"].Attribute("conIdx"));
        Assert.Equal("required", (string?)controls["factor"].Attribute("connection"));
        Assert.Equal("15", (string?)indicators["error out"].Attribute("conIdx"));
        Assert.Equal(Err, (string?)indicators["error out"].Attribute("type"));

        var errorInUid = (string)controls["error in"].Attribute("uid")!;
        Assert.Equal($"value:{errorInUid}.value", (string?)controls["error in"].Attribute("outputs"));
        Assert.Equal($"value:{errorInUid}.value", (string?)indicators["error out"].Attribute("inputs"));
        Assert.Equal("value:", (string?)indicators["y"].Attribute("inputs"));
        Assert.Equal("value:", (string?)controls["x"].Attribute("outputs"));
        Assert.Contains(root.Elements("FreeLabel"), l => (string?)l.Attribute("comment") == BuildContract.StubComment);
    }

    /// <summary>A terminal the contract binds to a typedef (`ctl`, relative to the root) is written
    /// BOUND into the stub when the .ctl exists - the measurement of 2026-12-07 found a caller saved
    /// against a plain stub holding no coercion dot the bound VI later draws - and plain when not.</summary>
    [Fact]
    public void ATypedefTheContractNamesIsWrittenBoundWhenItsCtlExists()
    {
        var dir = Directory.CreateTempSubdirectory("stubctl").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "Gain.ctl"), "");
            var entry = "{\"path\": \"Sub/SP Scale.vi\", \"inputs\": [" +
                "{\"name\": \"factor\", \"type\": \"double\", \"conIdx\": 1, \"connection\": \"required\", \"ctl\": \"Gain.ctl\"}," +
                "{\"name\": \"offset\", \"type\": \"double\", \"conIdx\": 2, \"connection\": \"required\", \"ctl\": \"Types/Missing.ctl\"}]}";
            var doc = BuildContract.Parse($"{{ \"vis\": [{entry}] }}", Path.Combine(dir, "build-contract.json"));
            var vi = doc.Vis[0];
            Assert.Equal(Path.Combine(dir, "Gain.ctl"), vi.Inputs[0].Ctl);
            Assert.Equal(Path.Combine(dir, "Types", "Missing.ctl"), vi.Inputs[1].Ctl);

            var controls = XElement.Parse(BuildContract.StubAixml(vi)).Elements("Control")
                                   .ToDictionary(e => (string)e.Attribute("_name")!);
            Assert.Equal(Path.Combine(dir, "Gain.ctl").Replace(@"\", @"\5C"), (string?)controls["factor"].Attribute("ctl"));
            Assert.Null(controls["offset"].Attribute("ctl"));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void ACtlThatNamesNoCtlFileIsRefused()
    {
        var e = Assert.Throws<ArgumentException>(() => Doc(
            "{\"path\": \"A.vi\", \"inputs\": [{\"name\": \"n\", \"type\": \"int32\", \"conIdx\": 0, \"ctl\": \"Gain.vi\"}]}"));
        Assert.Contains(".ctl", e.Message);
    }

    /// <summary>Verify holds a built pane to the typedef the contract promised: unbound, or bound to
    /// another .ctl, differs; an export naming the same file (escaped as the reader writes it) matches.</summary>
    [Fact]
    public void VerifyComparesTheTypedefBinding()
    {
        var vi = Doc("{\"path\": \"A.vi\", \"inputs\": [{\"name\": \"factor\", \"type\": \"double\", \"conIdx\": 1, " +
                     "\"connection\": \"required\", \"ctl\": \"Types/Gain.ctl\"}]}").Vis[0];
        List<string> Against(string? ctl) =>
            BuildContract.Compare(vi, [new ViTerminals.Terminal("factor", "double", 1, "required", ctl)], []);

        Assert.Empty(Against(@"C\3A\5CBuild\5CTypes\5CGain.ctl"));
        Assert.Contains("not bound", Assert.Single(Against(null)));
        Assert.Contains("Other.ctl", Assert.Single(Against(@"C:\Build\Types\Other.ctl")));
    }

    /// <summary>
    /// A `.lvlib` owner that does not exist yet is the library the orchestrator creates after the
    /// last wave: during the build the VI is loose - stubbed, and called by its bare name - and
    /// plan says so (`ownerCreatedLater`). Until 2026-12-07 every such VI was refused a stub, and
    /// the waves ran one after another again in exactly the build the library rule makes normal.
    /// </summary>
    [Fact]
    public void AVIWhoseLibraryComesAfterTheBuildIsStubbedAndCalledByItsBareName()
    {
        var doc = Doc(Scale(", \"owner\": \"Scale Tools.lvlib\""));
        var vi = doc.Vis[0];
        Assert.True(vi.OwnerCreatedLater);
        Assert.Null(BuildContract.StubRefusal(vi));
        Assert.Equal("SP Scale.vi", vi.BuildName);
        Assert.Equal("Scale Tools.lvlib:SP Scale.vi", vi.QualifiedName);
        Assert.Equal("SP Scale.vi", LabVIEWMcp.Tools.BuildContractTools.ToResult(vi).ViName);

        var plan = BuildContract.Plan(doc, 4833);
        Assert.Contains(plan.Warnings, w => w.Rule == "ownerCreatedLater" && w.Vi == vi.Path);
        Assert.Empty(plan.Errors);
    }

    /// <summary>A library that exists on disk - in the VI's folder or above it - owns the VI as
    /// before: no stub, qualified name. So does any owner of a VI the build does not create.</summary>
    [Fact]
    public void AVIOfALibraryThatExistsStaysOwned()
    {
        var dir = Directory.CreateTempSubdirectory("stublib").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "Sub"));
            File.WriteAllText(Path.Combine(dir, "Scale Tools.lvlib"), "");
            var entry = Scale(", \"owner\": \"Scale Tools.lvlib\"").Replace(@"Sub\\SP", "Sub/SP");
            var vi = BuildContract.Parse($"{{ \"vis\": [{entry}] }}", Path.Combine(dir, "build-contract.json")).Vis[0];
            Assert.False(vi.OwnerCreatedLater);
            Assert.Contains("owned", BuildContract.StubRefusal(vi));
            Assert.Equal("Scale Tools.lvlib:SP Scale.vi", vi.BuildName);
        }
        finally { Directory.Delete(dir, recursive: true); }

        var existing = Doc(Scale(", \"owner\": \"Scale Tools.lvlib\", \"kind\": \"existing\"")).Vis[0];
        Assert.False(existing.OwnerCreatedLater);
    }

    /// <summary>Two VIs of one file name, one of them waiting for its library, are two LOOSE VIs
    /// of one name during the build - Error 1051 - and plan says so.</summary>
    [Fact]
    public void ANamesakeOfAVIWhoseLibraryComesLaterClashesDuringTheBuild()
    {
        var plan = BuildContract.Plan(Doc(Scale(", \"owner\": \"Scale Tools.lvlib\"") + "," +
            Scale().Replace(@"Sub\\SP Scale.vi", @"Other\\SP Scale.vi").Replace("\"scale\"", "\"other\"")), 4833);
        Assert.Contains(plan.Errors, e => e.Rule == "sameFileNameTwice");
    }

    [Fact]
    public void TheStubPassesTheOfflineCheckWithoutAnError()
    {
        var findings = AixmlCheck.Check(BuildContract.StubAixml(Doc(Scale()).Vis[0]));
        Assert.DoesNotContain(findings, f => f.Severity == AixmlCheck.Severity.Error);
    }

    [Fact]
    public void AnOmittedConnectionStaysOmittedAsTheBuildersVIWouldHaveIt()
    {
        var vi = Doc("{\"path\": \"A.vi\", \"inputs\": [{\"name\": \"n\", \"type\": \"int32\", \"conIdx\": 0}]}").Vis[0];
        var control = XElement.Parse(BuildContract.StubAixml(vi)).Element("Control")!;
        Assert.Null(control.Attribute("connection"));
        Assert.Equal("0", (string?)control.Attribute("conIdx"));
    }

    [Theory]
    [InlineData(", \"kind\": \"existing\"", "kind")]
    [InlineData(", \"owner\": \"ATM.lvclass\"", "owned")]
    public void OnlyANewLooseVIIsStubbed(string extra, string reasonWord)
    {
        var vi = Doc(Scale(extra)).Vis[0];
        Assert.Contains(reasonWord, BuildContract.StubRefusal(vi));
        Assert.Null(BuildContract.StubRefusal(Doc(Scale()).Vis[0]));
    }

    [Fact]
    public void AClassTerminalIsNotStubbed()
    {
        var vi = Doc("{\"path\": \"A.vi\", \"inputs\": [" + T("obj", "ref{UDClassInst}", 0, "required") + "]}").Vis[0];
        Assert.Contains("class object", BuildContract.StubRefusal(vi));
    }

    /// <summary>
    /// A stub file is recognised by its description, which LabVIEW keeps as plain text in the VI
    /// (checked on the probe's composed stub, 2026-12-07), and lvai_generate_vi then applies the
    /// NEW-VI pane rules to the builder's VI instead of keeping the stub's flags.
    /// </summary>
    [Fact]
    public void AStubFileCountsAsANewVIForThePaneRules()
    {
        var dir = Directory.CreateTempSubdirectory("stubtest").FullName;
        try
        {
            var stub = Path.Combine(dir, "Stub.vi");
            File.WriteAllBytes(stub, [0x52, 0x53, 0x52, 0x43, .. System.Text.Encoding.ASCII.GetBytes(
                "\0\0" + BuildContract.StubDescriptionPrefix + "Stub.vi: the pane"), 0, 0]);
            var real = Path.Combine(dir, "Real.vi");
            File.WriteAllBytes(real, [0x52, 0x53, 0x52, 0x43, .. System.Text.Encoding.ASCII.GetBytes("\0\0Multiplies x")]);

            Assert.True(BuildContract.IsStubFile(stub));
            Assert.False(BuildContract.IsStubFile(real));
            Assert.False(BuildContract.IsStubFile(Path.Combine(dir, "None.vi")));

            Assert.Equal(AixmlCheck.PanePolicy.NewVi, LabVIEWMcp.Tools.BulkTools.PanePolicyFor(stub, deliverable: true));
            Assert.Equal(AixmlCheck.PanePolicy.KeepAsIs, LabVIEWMcp.Tools.BulkTools.PanePolicyFor(real, deliverable: true));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    /// <summary>The stub must land on the pattern the builder's VI will: a conIdx past 15 on the
    /// station's 4833 widens to 4834, as the generator does by itself.</summary>
    [Fact]
    public void TheStubsPatternIsTheWidenedOneWhenTheStationsLacksASlot()
    {
        var wide = Doc("{\"path\": \"A.vi\", \"inputs\": [" + T("a", "double", 18, "required") + "]}");
        Assert.Equal(BuildContract.WidenedPattern, BuildContract.EffectivePattern(wide.Vis[0], wide, 4833, out var from));
        Assert.Equal(4833, from);

        var plain = Doc(Scale());
        Assert.Equal(4833, BuildContract.EffectivePattern(plain.Vis[0], plain, 4833, out from));
        Assert.Null(from);

        var own = Doc(Scale(", \"panePattern\": 4835"));
        Assert.Equal(4835, BuildContract.EffectivePattern(own.Vis[0], own, 4833, out _));
    }
}
