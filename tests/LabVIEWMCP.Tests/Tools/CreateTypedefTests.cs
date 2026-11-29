using System.Text.Json.Nodes;
using System.Xml.Linq;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// lvai_create_typedef and the typedef-constant step of the test generators, offline. The LabVIEW
/// half - that VI Server's `Control VI Type` 2 saves a typedef and 1 does not - is measured, not
/// testable here; what is tested is everything decided before LabVIEW is asked.
/// </summary>
public sealed class CreateTypedefTests
{
    private const string Config =
        "cluster{string.Name,uint16{Off,Voltage,Current}.Channel Mode,cluster{double.Min,double.Max}.Range,int32.Samples}";

    [Fact]
    public void ClusterMembersKeepCompoundTypesWhole()
    {
        var members = TestTools.ClusterMembers(Config)!;

        Assert.Equal(["Name", "Channel Mode", "Range", "Samples"], members.Select(m => m.Name));
        Assert.Equal("uint16{Off,Voltage,Current}", members[1].Type);
        Assert.Equal("cluster{double.Min,double.Max}", members[2].Type);
        Assert.Null(TestTools.ClusterMembers("uint16{Off,On}"));     // control: not a cluster
    }

    [Fact]
    public void AFieldNameMayItselfCarryADot()
    {
        var members = TestTools.ClusterMembers("cluster{double.Max. Voltage,array.2{double}.Grid}")!;
        Assert.Equal(["Max. Voltage", "Grid"], members.Select(m => m.Name));
        Assert.Equal("array.2{double}", members[1].Type);
    }

    /// <summary>
    /// Point 5c of the 2026-11-28 request: "the element type of a queue refnum cannot be bound
    /// that way at all". A refnum's ONE element, keyed by its label, is bound through a typedef
    /// constant into the node that makes the refnum (measured 2026-11-29 for Queue, Notifier and
    /// UserEvent: a TypeDef element with its TDCC link, the refnum typedef then placed by ctl= on a
    /// pane). No project needed; a DVR is refused by name.
    /// </summary>
    [Fact]
    public void ARefnumsElementIsBoundThroughItsMaker()
    {
        Assert.Equal(("Queue", "cluster{double.Gain,int32.Count}", "Job"),
                     TypedefCreateTools.ContainerRefnum("ref{Queue}{cluster{double.Gain,int32.Count}.Job}"));
        Assert.Equal(("Notifier", "double", "Level"), TypedefCreateTools.ContainerRefnum("ref{Notifier}{double.Level}"));
        Assert.Equal(("UserEvent", "string", ""), TypedefCreateTools.ContainerRefnum("ref{UserEvent}{string}"));
        Assert.Null(TypedefCreateTools.ContainerRefnum("cluster{double.Gain}"));

        var dir = Directory.CreateTempSubdirectory("td").FullName;
        try
        {
            var job = Touch(dir, "Job.ctl");
            var target = Path.Combine(dir, "Job Queue.ctl");
            const string type = "ref{Queue}{cluster{double.Gain,int32.Count}.Job}";
            var (request, refusal) = TypedefCreateTools.Request.Parse(target, type, null, false,
                new JsonObject { ["Job"] = job }.ToJsonString(), null, false);
            Assert.Null(refusal);
            Assert.Equal("Obtain Queue", request!.Refnum!.Node);
            Assert.Equal(("Job", 0), (request.Elements[0].Label, request.Elements[0].Index));

            var carrier = TypedefCreateTools.RefnumCarrierAixml("c.vi", request.Refnum, "cluster{double.Gain,int32.Count}", "Job", job);
            Assert.Contains("<Constant _name=\"Job\" ctl=\"", carrier);
            Assert.Contains("element data type:4201.value", carrier);
            Assert.Contains("outputs=\"queue out:\"", carrier);
            Assert.DoesNotContain("<Control", carrier);

            Assert.Contains("elementNotInType", TypedefCreateTools.Request.Parse(target, type, null, false,
                new JsonObject { ["Other"] = job }.ToJsonString(), null, false).Item2);
            Assert.Equal("New Data Value Reference", TypedefCreateTools.Request.Parse(target, "ref{DataValue}{double.X}",
                null, false, new JsonObject { ["X"] = job }.ToJsonString(), null, false).Item1!.Refnum!.Node);
            Assert.Contains("refnumElementNotBuilt", TypedefCreateTools.Request.Parse(target, "ref{DataLog}{double.X}",
                null, false, new JsonObject { ["X"] = job }.ToJsonString(), null, false).Item2);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void ElementTypedefsResolveToTheirClusterIndex()
    {
        var dir = Directory.CreateTempSubdirectory("td").FullName;
        try
        {
            var mode = Touch(dir, "Channel Mode.ctl");
            var range = Touch(dir, "Range.ctl");
            var project = Touch(dir, "P.lvproj");

            var (request, refusal) = TypedefCreateTools.Request.Parse(
                Path.Combine(dir, "Channel Config.ctl"), Config, null, false,
                new JsonObject { ["Channel Mode"] = mode, ["Range"] = range }.ToJsonString(),
                project, overwrite: false);

            Assert.Null(refusal);
            Assert.Equal("Channel Config", request!.Label);        // defaults to the file name
            Assert.Equal([("Channel Mode", 1), ("Range", 2)],
                         request.Elements.Select(e => (e.Label, e.Index)));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Theory]
    [InlineData("notACtl", "ending in .ctl")]
    [InlineData("exists", "already exists")]
    [InlineData("unknownElement", "not a top-level element")]
    [InlineData("scalarType", "not a cluster")]
    [InlineData("noProject", "needs projectPath")]
    [InlineData("missingTypedef", "Create the inner typedefs first")]
    [InlineData("notJson", "JSON OBJECT")]
    public void WhatCanBeRefusedWithoutLabviewIsRefusedByName(string arm, string expected)
    {
        var dir = Directory.CreateTempSubdirectory("td").FullName;
        try
        {
            var mode = Touch(dir, "Channel Mode.ctl");
            var project = Touch(dir, "P.lvproj");
            var target = Path.Combine(dir, "Channel Config.ctl");
            if (arm == "exists") Touch(dir, "Channel Config.ctl");
            var elements = new JsonObject { ["Channel Mode"] = mode }.ToJsonString();

            var (_, refusal) = arm switch
            {
                "notACtl" => TypedefCreateTools.Request.Parse(
                    Path.Combine(dir, "X.vi"), Config, null, false, null, null, false),
                "exists" => TypedefCreateTools.Request.Parse(target, Config, null, false, null, null, false),
                "unknownElement" => TypedefCreateTools.Request.Parse(target, Config, null, false,
                    new JsonObject { ["Mode"] = mode }.ToJsonString(), project, false),
                "scalarType" => TypedefCreateTools.Request.Parse(target, "uint16{Off,On}", null, false,
                    elements, project, false),
                "noProject" => TypedefCreateTools.Request.Parse(target, Config, null, false,
                    elements, null, false),
                "missingTypedef" => TypedefCreateTools.Request.Parse(target, Config, null, false,
                    new JsonObject { ["Range"] = Path.Combine(dir, "Range.ctl") }.ToJsonString(),
                    project, false),
                _ => TypedefCreateTools.Request.Parse(target, Config, null, false, "[1,2]", project, false),
            };

            Assert.NotNull(refusal);
            Assert.Contains(expected, (string?)JsonNode.Parse(refusal!)!["error"]);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void TheCarrierHoldsOneControlOfTheTypeWithItsDefault()
    {
        var control = XElement.Parse(TypedefCreateTools.CarrierAixml("C.vi", "Channel Config", Config))
            .Elements("Control").Single();

        Assert.Equal("Channel Config", (string)control.Attribute("_name")!);
        Assert.Equal(Config, (string)control.Attribute("type")!);
        Assert.Equal("[,0,[0,0],0]", (string)control.Attribute("value")!);
        Assert.Equal("value:", (string)control.Attribute("outputs")!);   // required even unwired
    }

    [Fact]
    public void ACallTargetBecomesTheNodesViName()
    {
        Assert.Equal("Channel.lvclass:Write Config.vi",
                     TestTools.ViNameOf(@"Channel.lvclass\3AWrite Config.vi"));
        Assert.Equal("L.lvlib:C.lvclass:M.vi", TestTools.ViNameOf(@"L.lvlib\3AC.lvclass\3AM.vi"));
    }

    [Fact]
    public void TheFileCheckCountsATypedefNameInTheSavedBytes()
    {
        var bytes = "xxRange.ctlyyRange.ctl"u8.ToArray();
        Assert.Equal(2, TypedefCreateTools.Count(bytes, "Range.ctl"));
        Assert.Equal(0, TypedefCreateTools.Count(bytes, "Channel Mode.ctl"));
    }

    // The shape of Cfg.ctl as two separate bind runs left it (measured 2026-09-25, reduced to its
    // VCTP): TopLevel index 1 points at a stray copy of the INNER enum typedef, index 2 at the
    // control's own. The single-run file points index 1 at its own typedef.
    private static XElement Rsrc(int firstFlat) => XElement.Parse($"""
        <RSRC><VCTP><Section Index="0">
          <TypeDesc Type="TypeDef"><TypeDesc Type="UnitUInt16" Label="Mode"/><Label Text="Mode.ctl"/></TypeDesc>
          <TypeDesc Type="String" Label="Name"/>
          <TypeDesc Type="TypeDef"><TypeDesc Type="UnitUInt16" Label="Channel Mode"/><Label Text="Mode.ctl"/></TypeDesc>
          <TypeDesc Type="TypeDef"><TypeDesc Type="Cluster" Label="Channel Config"><TypeDesc TypeID="1"/><TypeDesc TypeID="2"/></TypeDesc><Label Text="Cfg.ctl"/></TypeDesc>
          <TopLevel><TypeDesc Index="1" FlatTypeID="{firstFlat}"/><TypeDesc Index="2" FlatTypeID="3"/></TopLevel>
        </Section></VCTP></RSRC>
        """);

    [Fact]
    public void AStrayInnerTypedefAtTheHeadOfTheTypeListIsSeen()
    {
        Assert.Equal("Mode.ctl", TypedefCreateTools.TopLevelTypedefName(Rsrc(firstFlat: 0)));
        Assert.Equal("Cfg.ctl", TypedefCreateTools.TopLevelTypedefName(Rsrc(firstFlat: 3)));   // control
        Assert.Null(TypedefCreateTools.TopLevelTypedefName(Rsrc(firstFlat: 1)));              // not a typedef
    }

    // ------------------------------------------------------------------ second cold build

    // Write Config.vi as NI's wizard makes it for a field bound to Channel Config.ctl, reduced to
    // its panel (measured 2026-09-25): the data terminal is named after the TYPEDEF.
    private static XElement WriteConfigExport() => XElement.Parse($"""
        <VI _name="Channel.lvclass:Write Config.vi" description="">
          <Control _name="error in (no error)" type="cluster{"{"}bool.status,int32.code,string.source{"}"}" value="[false,0,]" outputs="value:"/>
          <Control _name="Channel in" type="ref{"{"}UDClassInst{"}"}" value="" outputs="value:"/>
          <Control _name="Channel Config" type="{Config}" value="[,0,[0,0],0]" outputs="value:"/>
          <Indicator _name="error out" type="cluster{"{"}bool.status,int32.code,string.source{"}"}" value="[false,0,]" inputs="value:"/>
          <Indicator _name="Channel out" type="ref{"{"}UDClassInst{"}"}" value="" inputs="value:"/>
        </VI>
        """);

    [Fact]
    public void ATypedefFieldsTypeIsReadOffTheDataInputNamedAfterTheTypedef()
    {
        var (type, note) = TestTools.FieldTypeFromExport(WriteConfigExport(), "Config");

        Assert.Equal(Config, type);
        Assert.Contains("Channel Config", note);
        // control: a field whose terminal carries its own name is read as before
        Assert.Equal(Config, TestTools.FieldTypeFromExport(WriteConfigExport(), "Channel Config").Type);
    }

    [Fact]
    public void TwoDataInputsAreRefusedRatherThanGuessedBetween()
    {
        var export = WriteConfigExport();
        export.Add(new XElement("Control", new XAttribute("_name", "Other"),
                                new XAttribute("type", "double"), new XAttribute("value", "0")));

        var (type, note) = TestTools.FieldTypeFromExport(export, "Config");
        Assert.Null(type);
        Assert.Contains("2 data inputs", note);
    }

    [Fact]
    public void OnlyElementTypedefsInsideTheProjectTreeAreListed()
    {
        var dir = Directory.CreateTempSubdirectory("td").FullName;
        try
        {
            var project = Touch(dir, "P.lvproj");
            Directory.CreateDirectory(Path.Combine(dir, "Typedefs"));
            var mode = Touch(dir, Path.Combine("Typedefs", "Channel Mode.ctl"));
            var foreign = Path.Combine(Path.GetTempPath(), "vi.lib-like", "Range.ctl");
            var request = new TypedefCreateTools.Request(
                Path.Combine(dir, "Typedefs", "Channel Config.ctl"), Config, "Channel Config", false,
                [new("Channel Mode", 1, mode), new("Range", 2, foreign)], project);

            Assert.Equal([mode], TypedefCreateTools.ElementsToList(request));
            // control: no project, nothing listed
            Assert.Empty(TypedefCreateTools.ElementsToList(request with { ProjectPath = null }));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static string Touch(string dir, string name)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, "");
        return path;
    }

    /// <summary>A typedef holding a CLASS OBJECT (point 4 of the 2026-11-28 request: a legacy state
    /// cluster with class fields and control refnums): each ref{UDClassInst} names its class in
    /// classesJson, in order, and the carrier carries them in the classes trailer. Measured
    /// 2026-11-29: created, placed by ctl= as control, indicator and constant, nested - no 1154.</summary>
    [Fact]
    public void AClassObjectInATypedefIsNamedFromClassesJson()
    {
        var cls = System.IO.Path.Combine(LabVIEWMcp.Tests.Support.RepoTree.Root, "tests", "LabVIEWMCP.Tests",
                                         "Fixtures", "object-fields", "Root Actor.lvclass");
        const string type = "cluster{ref{UDClassInst}.Engine,ref{LV.Numeric}.Gain Ref,int32.Step}";
        var json = new JsonArray(cls).ToJsonString();

        var (names, folders) = TypedefCreateTools.ParseClasses(json, type);
        Assert.Equal(["Root Actor.lvclass"], names);
        Assert.Single(folders);

        var aixml = TypedefCreateTools.CarrierAixml("C.vi", "Legacy State", type, names);
        Assert.Contains("<?lvmcp classes uid=\"4201\" names=\"Root Actor.lvclass\"?>", aixml);
        Assert.True(aixml.IndexOf("<?lvmcp", StringComparison.Ordinal) > aixml.IndexOf("</VI>", StringComparison.Ordinal));

        // an object with no class named, or a count that does not match, is refused by name
        Assert.Contains("classesJson", Assert.Throws<ArgumentException>(() => TypedefCreateTools.ParseClasses(null, type)).Message);
        Assert.Throws<ArgumentException>(() => TypedefCreateTools.ParseClasses(new JsonArray(cls, cls).ToJsonString(), type));
        Assert.Empty(TypedefCreateTools.ParseClasses(null, "cluster{int32.a}").Names);
    }
}
