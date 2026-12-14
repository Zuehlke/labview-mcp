using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Fakes;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Property and Invoke Node names, checked before anything reaches LabVIEW - added 2026-10-10.
///
/// THE FIXTURE IS THE DOCUMENT THAT KILLED LABVIEW, verbatim (experiments/aixml-without-grpc/probes/
/// ppn.xml as first written). Handed to ConvertAIXMLToVI on LabVIEW 2026 32-bit it took LabVIEW down
/// 4 of 4 times - `Insanity detected in heap BDHP ... {id } (0x4)`, `DAbort ... Fatal insanities
/// (0x00000004) exist in ReportInsanities`. The ONE change that made it convert (errorCode 0,
/// execState 1) was `Version Number` -> `Application\3AVersion Number`; every other name in it -
/// VI Path, VI Name, Front Panel Window:Title, the GetControlIndexByName method that LabVIEW's
/// catalogue does not even list - was already right. So the document is also its own negative
/// control for false positives.
/// </summary>
public sealed class ViServerNameCheckTests
{
    public ViServerNameCheckTests() => FakeGrpcBackend.Use();

    private const string Crashing = """
        <?xml version="1.0" encoding="utf-8"?>
        <VI _name="ppn.vi" description="Probe: property nodes reading and writing, on This VI and on an opened application reference, and an invoke node.">
          <Node _name="Open Application Reference" outputs="application reference:4200.application reference,error out:4200.error out" uid="4200" uid_parent="root"/>
          <Node _name="Property Node" fields="read+Version Number" inputs="reference:4200.application reference,error in (no error):4200.error out" outputs="Version Number:4210.Version Number,reference out:4210.reference out,error out:4210.error out" type="{LV.Application}" uid="4210" uid_parent="root"/>
          <Indicator _name="version" inputs="value:4210.Version Number" type="string" uid="4215" uid_parent="root" value=""/>
          <Node _name="Close Reference" inputs="reference:4210.reference out,error in (no error):4210.error out" outputs="error out:4220.error out" uid="4220" uid_parent="root"/>
          <Node _name="Property Node" fields="read+VI Path,read+VI Name" inputs="reference:,error in (no error):4220.error out" outputs="VI Path:4230.VI Path,VI Name:4230.VI Name,reference out:4230.reference out,error out:4230.error out" type="{LV.VI}" uid="4230" uid_parent="root"/>
          <Indicator _name="name" inputs="value:4230.VI Name" type="string" uid="4235" uid_parent="root" value=""/>
          <Indicator _name="path" inputs="value:4230.VI Path" type="path" uid="4236" uid_parent="root" value=""/>
          <Constant _name="title" outputs="value:4240.value" type="string" uid="4240" uid_parent="root" value="probe"/>
          <Node _name="Property Node" fields="write+Front Panel Window\3ATitle" inputs="reference:4230.reference out,error in (no error):4230.error out,Front Panel Window\3ATitle:4240.value" outputs="reference out:4250.reference out,error out:4250.error out" type="{LV.VI}" uid="4250" uid_parent="root"/>
          <Constant _name="which" outputs="value:4260.value" type="string" uid="4260" uid_parent="root" value="name"/>
          <Node _name="Invoke Node" inputs="reference:4250.reference out,error in (no error):4250.error out,name:4260.value" outputs="reference out:,error out:4270.error out,GetControlIndexByName:4270.GetControlIndexByName" target="GetControlIndexByName" type="{LV.VI}" uid="4270" uid_parent="root"/>
          <Indicator _name="index" inputs="value:4270.GetControlIndexByName" type="int32" uid="4275" uid_parent="root" value="0"/>
          <Indicator _name="error out" inputs="value:4270.error out" type="cluster{bool.status,int32.code,string.source}" uid="4280" uid_parent="root" value="[false,0,]"/>
        </VI>
        """;

    /// <summary>The control arm: the same document with the one change that made it convert.</summary>
    private static readonly string Converting = Crashing
        .Replace("read+Version Number", "read+Application\\3AVersion Number", StringComparison.Ordinal)
        .Replace("outputs=\"Version Number:", "outputs=\"Application\\3AVersion Number:", StringComparison.Ordinal);

    private static readonly string[] NameCodes =
        ["propertyNameUnknown", "propertyNameNotKnown", "methodNameNotKnown", "viServerClassUnknown"];

    private static List<AixmlCheck.Finding> NameFindings(string xml) =>
        AixmlCheck.Check(xml).Where(f => NameCodes.Contains(f.Code)).ToList();

    [Fact]
    public void TheDocumentThatKilledLabviewIsAnERROR_naming_the_full_property()
    {
        var finding = Assert.Single(NameFindings(Crashing));

        Assert.Equal(AixmlCheck.Severity.Error, finding.Severity);
        Assert.Equal(AixmlCheck.CrashingPropertyName, finding.Code);
        Assert.Equal("4210", finding.Uid);
        Assert.Contains("\"Application:Version Number\"", finding.Message);
        Assert.Contains("Application\\3AVersion Number", finding.Message);
        // The catalogue has a SECOND property with that tail, and it is a different value.
        Assert.Contains("\"Operating System:Version Number\"", finding.Message);
    }

    /// <summary>
    /// The half that decides whether the check is worth having. The corrected document converted
    /// and ran, and it carries a method LabVIEW's catalogue does not list - the shape that made a
    /// catalogue-only check accuse half of our own helpers on 2026-09-09.
    /// </summary>
    [Fact]
    public void TheDocumentThatConvertedIsClean_including_an_uncatalogued_method()
    {
        Assert.Empty(NameFindings(Converting));
    }

    /// <summary>
    /// The repair is certain only when ONE full name fits. `All VIs In Memory` on {LV.Application}
    /// has exactly one (`Application:All VIs In Memory`); the property's terminal carries the same
    /// name and is renamed with it, while the net after the colon is left as it was.
    /// </summary>
    [Fact]
    public void Fix_writes_the_single_full_name_into_fields_and_the_terminal_and_keeps_the_net()
    {
        var xml = Crashing
            .Replace("read+Version Number", "read+All VIs In Memory", StringComparison.Ordinal)
            .Replace("outputs=\"Version Number:4210.Version Number,", "outputs=\"All VIs In Memory:4210.Version Number,", StringComparison.Ordinal);
        Assert.Single(NameFindings(xml), f => f.Code == AixmlCheck.CrashingPropertyName);

        var fixedDoc = AixmlCheck.Fix(xml);

        var repair = Assert.Single(fixedDoc.Repairs, r => r.Code == AixmlCheck.CrashingPropertyName);
        Assert.Equal("4210", repair.Uid);
        Assert.Contains("fields=\"read+Application\\3AAll VIs In Memory\"", fixedDoc.Xml);
        Assert.Contains("outputs=\"Application\\3AAll VIs In Memory:4210.Version Number,", fixedDoc.Xml);
        Assert.DoesNotContain(fixedDoc.Remaining, f => f.Code == AixmlCheck.CrashingPropertyName);
    }

    /// <summary>
    /// `Version Number` fits TWO properties - LabVIEW's version and the OS's - so choosing one would
    /// be a guess with a wrong answer half the time. The error stays, and the document is untouched.
    /// </summary>
    [Fact]
    public void Fix_leaves_an_ambiguous_short_name_as_an_error_and_the_document_untouched()
    {
        var fixedDoc = AixmlCheck.Fix(Crashing);

        Assert.DoesNotContain(fixedDoc.Repairs, r => r.Code == AixmlCheck.CrashingPropertyName);
        Assert.Contains(fixedDoc.Remaining, f => f.Code == AixmlCheck.CrashingPropertyName);
        Assert.Contains("fields=\"read+Version Number\"", fixedDoc.Xml);
    }

    /// <summary>A nested property written with a DOT is the working form when its head is a property.</summary>
    [Fact]
    public void A_dotted_nested_property_with_a_known_head_is_accepted()
    {
        const string xml = """
            <VI _name="t.vi" description="d">
              <Node _name="Property Node" fields="read+Label.Text" inputs="reference:,error in (no error):" outputs="Label.Text:4300.t,reference out:,error out:" type="{LV.Control}" uid="4300" uid_parent="root"/>
            </VI>
            """;
        Assert.Empty(NameFindings(xml));
    }

    /// <summary>
    /// An unknown name with no category match is only a WARNING: both lists are incomplete, so it
    /// may be real. The nearest known name is offered when one is close - here a transposition.
    /// </summary>
    [Fact]
    public void An_unknown_name_without_a_category_match_is_a_WARNING_with_the_nearest_name()
    {
        var xml = Converting.Replace("read+VI Path,read+VI Name", "read+VI Path,read+VI Nmae", StringComparison.Ordinal);

        var finding = Assert.Single(NameFindings(xml));
        Assert.Equal(AixmlCheck.Severity.Warning, finding.Severity);
        Assert.Equal("propertyNameNotKnown", finding.Code);
        Assert.Contains("\"VI Name\"", finding.Message);
        Assert.DoesNotContain(AixmlCheck.Fix(xml).Repairs, r => r.Code == AixmlCheck.CrashingPropertyName);
    }

    /// <summary>
    /// The plot-names probe of 2026-11-20, its write node verbatim - the shape that loaded and read
    /// back ["Delta","Echo","Foxtrot"] - with the field written as a model writes it before it
    /// knows the join: `Plot Name` on the graph instead of `Plot.Plot Name`.
    /// </summary>
    private const string PlotNameWrittenBare = """
        <VI _name="Plot Names Probe.vi" description="d">
          <Indicator _name="Graph" inputs="value:" style="graph21703" type="array.2{double}" uid="4205" uid_parent="root" value="[]"/>
          <Node _name="VI Server Reference" element="Graph" outputs="Graph:4206.Graph" uid="4206" uid_parent="root"/>
          <Constant outputs="value:4310.value" type="int32" uid="4310" uid_parent="root" value="0"/>
          <Constant outputs="value:4311.value" type="string" uid="4311" uid_parent="root" value="Alpha"/>
          <Node _name="Property Node" fields="write+Active Plot,write+Plot Name" inputs="reference:4206.Graph,error in (no error):,Active Plot:4310.value,Plot Name:4311.value" outputs="reference out:,error out:4316.error out" type="{LV.WaveformGraph}" uid="4316" uid_parent="root"/>
        </VI>
        """;

    [Fact]
    public void A_sub_objects_property_written_bare_names_the_dotted_field_and_Fix_writes_it()
    {
        var finding = Assert.Single(AixmlCheck.Check(PlotNameWrittenBare),
                                    f => f.Code == AixmlCheck.SubObjectPropertyName);
        Assert.Equal("4316", finding.Uid);
        Assert.Contains("\"Plot.Plot Name\"", finding.Message);
        Assert.Contains("Active Plot", finding.Message);
        Assert.Empty(NameFindings(PlotNameWrittenBare));   // not reported twice as unknown

        var fixedDoc = AixmlCheck.Fix(PlotNameWrittenBare);
        Assert.Single(fixedDoc.Repairs, r => r.Code == AixmlCheck.SubObjectPropertyName);
        Assert.Contains("fields=\"write+Active Plot,write+Plot.Plot Name\"", fixedDoc.Xml);
        Assert.Contains(",Plot.Plot Name:4311.value\"", fixedDoc.Xml);
        Assert.DoesNotContain(fixedDoc.Remaining, f => f.Code == AixmlCheck.SubObjectPropertyName);
    }

    /// <summary>
    /// `Range:Maximum` is a property of BOTH scales - choosing one would be a guess, so the
    /// finding names both and Fix leaves the field alone. And the XY graph, which the harvest never
    /// saw, has the same sub-objects through its parent (rows inherited 2026-11-20).
    /// </summary>
    [Fact]
    public void Two_fitting_sub_objects_are_both_named_and_not_repaired_also_on_an_XY_graph()
    {
        var xml = PlotNameWrittenBare
            .Replace("write+Plot Name", "write+Range\\3AMaximum", StringComparison.Ordinal)
            .Replace("Plot Name:4311.value", "Range\\3AMaximum:4311.value", StringComparison.Ordinal)
            .Replace("{LV.WaveformGraph}", "{LV.XYGraph}", StringComparison.Ordinal);

        var finding = Assert.Single(AixmlCheck.Check(xml), f => f.Code == AixmlCheck.SubObjectPropertyName);
        Assert.Contains("\"X Scale.Range:Maximum\"", finding.Message);
        Assert.Contains("\"Y Scale.Range:Maximum\"", finding.Message);
        Assert.DoesNotContain(AixmlCheck.Fix(xml).Repairs, r => r.Code == AixmlCheck.SubObjectPropertyName);
    }

    /// <summary>LabVIEW accepts a method's dotted and spaced spelling alike; so does the check.</summary>
    [Fact]
    public void Both_spellings_of_a_method_are_known_and_an_invented_one_is_a_WARNING()
    {
        static string Invoke(string target) => $"""
            <VI _name="t.vi" description="d">
              <Node _name="Invoke Node" inputs="reference:,error in (no error):" outputs="reference out:,error out:" target="{target}" type="{"{LV.VI}"}" uid="4300" uid_parent="root"/>
            </VI>
            """;

        Assert.Empty(NameFindings(Invoke("FP.Open")));
        Assert.Empty(NameFindings(Invoke("FP Open")));
        var finding = Assert.Single(NameFindings(Invoke("FP.Opne")));
        Assert.Equal("methodNameNotKnown", finding.Code);
        Assert.Equal(AixmlCheck.Severity.Warning, finding.Severity);
    }

    /// <summary>
    /// The CLASS check covers {LV.*} only - the 296-class list is LabVIEW's VI Server list and
    /// nothing else. A family with no known names is not judged at all; one with names in NI's
    /// exports (VISA has them) has its PROPERTY names judged like any other class.
    /// </summary>
    [Fact]
    public void An_invented_LV_class_is_a_WARNING_and_the_class_check_covers_LV_types_only()
    {
        var invented = Converting.Replace("type=\"{LV.Application}\"", "type=\"{LV.Applicaton}\"", StringComparison.Ordinal);
        var finding = Assert.Single(NameFindings(invented));
        Assert.Equal("viServerClassUnknown", finding.Code);

        var unknownFamily = Converting.Replace("type=\"{LV.Application}\"", "type=\"{Acme.Widget}\"", StringComparison.Ordinal);
        Assert.Empty(NameFindings(unknownFamily));

        var visa = Converting.Replace("type=\"{LV.Application}\"", "type=\"{Visa.Instr}\"", StringComparison.Ordinal);
        Assert.DoesNotContain(NameFindings(visa), f => f.Code == "viServerClassUnknown");
    }

    /// <summary>
    /// The lint and this check must read the SAME tables, or they drift - CLAUDE.md records the two
    /// disagreeing about the uid base for days. Checked by text, as CommentLengthCheckTests does.
    /// </summary>
    [Fact]
    public void The_lint_reads_the_same_four_tables()
    {
        var lint = File.ReadAllText(Path.Combine(RepoTree.Root, "scripts", "aixml_lint.py"));
        foreach (var table in new[] { "vi-server-properties.tsv", "vi-server-methods.tsv",
                                      "vi-server-classes.tsv", "vi-server-aixml-names.tsv",
                                      "vi-server-subobjects.tsv" })
            Assert.Contains(table, lint);
        Assert.Contains("property-name-unknown", lint);
        Assert.Contains("property-on-sub-object", lint);
    }

    // ------------------------------------------------- the RPC tools refuse BEFORE the RPC

    [Fact]
    public async Task Convert_refuses_the_crashing_document_without_calling_LabVIEW()
    {
        await using var server = await LvaiTestServer.StartAsync();
        var xml = server.TempPath("crash.xml");
        await File.WriteAllTextAsync(xml, Crashing);

        var result = await new AixmlTools(server.Connection).ConvertAixmlToViAsync(xml, server.TempPath("crash.vi"));

        Assert.Equal("propertyNameWouldCrashLabview", Res.Str(result, "errorKind"));
        Assert.Equal(0, server.Service.CountOf("ConvertAIXMLToVI"));
    }

    [Fact]
    public async Task Validate_refuses_it_too_and_the_override_sends_it()
    {
        await using var server = await LvaiTestServer.StartAsync();
        var xml = server.TempPath("crash.xml");
        await File.WriteAllTextAsync(xml, Crashing);
        var tools = new AixmlTools(server.Connection);

        var refused = await tools.ValidateAixmlAsync(xml);
        Assert.Equal("propertyNameWouldCrashLabview", Res.Str(refused, "errorKind"));
        Assert.Equal(0, server.Service.CountOf("ValidateAIXML"));

        await tools.ValidateAixmlAsync(xml, allowUnknownPropertyNames: true);
        Assert.Equal(1, server.Service.CountOf("ValidateAIXML"));
    }

    [Fact]
    public async Task Convert_sends_the_converting_document()
    {
        await using var server = await LvaiTestServer.StartAsync();
        var xml = server.TempPath("ok.xml");
        await File.WriteAllTextAsync(xml, Converting);

        await new AixmlTools(server.Connection).ConvertAixmlToViAsync(xml, server.TempPath("ok.vi"), checkExecutable: false);

        Assert.Equal(1, server.Service.CountOf("ConvertAIXMLToVI"));
    }

    /// <summary>
    /// Issue #163, finding 4, measured 2026-11-28 in a test project: this document composed on
    /// pylabview, loaded at ExecState 1 - and the pre-check still warned propertyNameNotKnown for
    /// Termination Character Enable, because it read LabVIEW's catalogue and working AIXML only.
    /// The composer's harvested table is now a name source for classes outside {LV.*}.
    /// </summary>
    private const string VisaTermChar = """
        <VI _name="Configure Termination.vi" description="Sets Termination Character Enable on a VISA session.">
          <Control _name="VISA resource name" type="ref{Visa.Instr}" uid="4200" uid_parent="root" value="" outputs="value:4200.value" connection="Required" conIdx="0" />
          <Control _name="Termination Character Enable" type="bool" uid="4201" uid_parent="root" value="true" outputs="value:4201.value" connection="Recommended" conIdx="5" />
          <Control _name="error in" type="cluster{bool.status,int32.code,string.source}" uid="4202" uid_parent="root" value="" outputs="value:4202.value" connection="Required" conIdx="11" />
          <Node _name="Property Node" uid="4203" uid_parent="root" fields="write+Message Based Settings\3ATermination Character Enable,write+Message Based Settings\3ASend End Enable" type="{Visa.Instr}" inputs="reference:4200.value,error in (no error):4202.value,Message Based Settings\3ATermination Character Enable:4201.value,Message Based Settings\3ASend End Enable:4201.value" outputs="reference out:4203.reference out,error out:4203.error out" />
          <Indicator _name="VISA resource name out" type="ref{Visa.Instr}" uid="4204" uid_parent="root" value="" inputs="value:4203.reference out" connection="Recommended" conIdx="4" />
          <Indicator _name="error out" type="cluster{bool.status,int32.code,string.source}" uid="4205" uid_parent="root" value="[false,0,]" inputs="value:4203.error out" connection="Recommended" conIdx="15" />
        </VI>
        """;

    [Fact]
    public void A_VISA_property_the_composer_builds_is_known()
    {
        Assert.Empty(NameFindings(VisaTermChar));
    }

    [Fact]
    public void A_misspelt_VISA_property_is_still_warned()
    {
        var finding = Assert.Single(NameFindings(VisaTermChar.Replace(
            "Termination Character Enable", "Termination Charakter Enable", StringComparison.Ordinal)));
        Assert.Equal("propertyNameNotKnown", finding.Code);
    }

    [Fact]
    public void The_composer_table_gives_no_LV_class_names()
    {
        // its {LV.*} rows are HEAP names (App.Version) that NI's export never writes
        var names = ViServerVocabulary.ComposerNames(
            RepoTree.Path("scripts", "aixml-pylabview", "parts")).ToList();
        Assert.Contains(("property", "{Visa.Instr}", "Message Based Settings:Termination Character Enable"), names);
        Assert.DoesNotContain(names, n => n.Class.StartsWith("{LV.", StringComparison.Ordinal));
    }

    /// <summary>
    /// Issue #237's document, verbatim: a write of <c>Use Default if Unwired</c> on a Tunnel. The
    /// catalogue listed it as read/write - a row added by hand from a string in lvserver.rsc - and
    /// no Property Node offers it (LabVIEW 2026, scripting shown, 2026-12-14). It is refused up
    /// front, as an ERROR naming the routes that work, instead of passing the check and failing
    /// in the composer as "not in the harvested table".
    /// </summary>
    private const string UseDefaultIfUnwired = """
        <VI _name="probe_usedefault.vi" description="probe">
          <Constant _name="tunnel" outputs="value:5201.value" type="ref{LV.Tunnel}" uid="5201" uid_parent="root" value=""/>
          <Constant _name="v" outputs="value:5202.value" type="bool" uid="5202" uid_parent="root" value="true"/>
          <Node _name="Property Node" fields="write+Use Default if Unwired" inputs="reference:5201.value,error in (no error):,Use Default if Unwired:5202.value" outputs="reference out:,error out:5203.err" type="{LV.Tunnel}" uid="5203" uid_parent="root"/>
          <Indicator _name="error out" conIdx="15" connection="recommended" inputs="value:5203.err" type="cluster{bool.status,int32.code,string.source}" uid="5204" uid_parent="root" value="[false,0,]"/>
        </VI>
        """;

    [Theory]
    [InlineData("write+Use Default if Unwired")]
    [InlineData("read+Use Default if Unwired")]
    public void Use_Default_if_Unwired_is_refused_as_no_VI_Server_property(string field)
    {
        var xml = UseDefaultIfUnwired.Replace("write+Use Default if Unwired", field, StringComparison.Ordinal);

        var finding = Assert.Single(AixmlCheck.Check(xml), f => f.Code == AixmlCheck.NotAViServerProperty);

        Assert.Equal(AixmlCheck.Severity.Error, finding.Severity);
        Assert.Equal("5203", finding.Uid);
        Assert.Contains("pylv-set-use-default.py", finding.Message);
        Assert.Contains("Create Constant", finding.Message);
        Assert.Null(ViServerVocabulary.PropertiesOf("{LV.Tunnel}")?.FirstOrDefault(p => p == "Use Default if Unwired"));
    }

    [Fact]
    public async Task The_composer_refuses_Use_Default_if_Unwired_with_the_working_route()
    {
        var setup = AixmlComposer.Locate(out _);
        if (setup is null) return;
        var dir = Path.Combine(Path.GetTempPath(), "usedefault-" + Guid.NewGuid().ToString("n")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var xml = Path.Combine(dir, "probe.xml");
            await File.WriteAllTextAsync(xml, UseDefaultIfUnwired);
            var composed = await AixmlComposer.ComposeAsync(setup, xml, Path.Combine(dir, "probe.vi"), [], 120, default);
            Assert.True(composed.Refused, composed.Message);
            Assert.Contains("is not a VI Server property", composed.Message);
            Assert.DoesNotContain("harvested table", composed.Message);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
