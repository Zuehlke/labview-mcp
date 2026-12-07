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
    [InlineData(", \"owner\": \"ATM.lvlib\"", "owned")]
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
