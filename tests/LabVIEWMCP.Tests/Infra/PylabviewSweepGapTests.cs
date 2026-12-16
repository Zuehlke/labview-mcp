using System.Security;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Fakes;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Gaps a reader+composer sweep over vi.lib and the LVAddons found (2026-11-08,
/// docs/aixml-backends.md "The reader and composer over vi.lib and the LVAddons"). Each case
/// composes a tiny VI on the pylabview backend and reads it back with the reader - the round trip
/// those VIs need. Before the fixes: a NaN complex literal or uint64's maximum stopped the
/// composer, a character MacRoman lacks or an int16 ring stopped pylabview's rebuild, and a DVR,
/// a datalog refnum, a user-defined refnum or an int8 waveform was either unreadable (`?Refnum.*`,
/// `?TypeDef`, `?MeasureData.*`) or not composable. They run the bundled interpreter and SKIP
/// without it, as the other composer tests do.
/// </summary>
public sealed class PylabviewSweepGapTests
{
    private static bool ComposerHere() => AixmlComposer.Locate(out _) is not null;

    private static async Task<(int Code, string Message, XElement? ReadBack)> RoundTripAsync(string aixml)
    {
        await using var server = await LvaiTestServer.StartAsync();
        var xml = server.TempPath("gap.xml");
        var vi = server.TempPath("gap.vi");
        await File.WriteAllTextAsync(xml, aixml);
        var composed = await new AixmlTools(server.Connection).ConvertAixmlToViAsync(
            xml, vi, checkExecutable: false, backend: "pylabview");
        var code = Res.Int(composed, "errorCode");
        if (code != 0) return (code, Res.Str(composed, "errorMessage"), null);

        var setup = AixmlComposer.Locate(out _);
        Assert.NotNull(setup);
        var output = server.TempPath("read.xml");
        var read = await AixmlComposer.ReadAsync(setup, vi, output, 120, default);
        Assert.True(read.Written, read.Message);
        return (0, "", XElement.Load(output));
    }

    private static string ConstantProbe(string type, string value) => $"""
        <VI _name="Gap.vi" description="Literal probe.">
          <FreeLabel comment="Constant straight to an indicator" uid="4200" uid_parent="root"/>
          <Constant _name="lit" type="{SecurityElement.Escape(type)}" value="{SecurityElement.Escape(value)}" outputs="value:4201.value" uid="4201" uid_parent="root"/>
          <Indicator _name="out" type="{SecurityElement.Escape(type)}" value="" inputs="value:4201.value" uid="4202" uid_parent="root"/>
        </VI>
        """;

    private static string WireProbe(string type, string extra = "") => $"""
        <VI _name="Gap.vi" description="Type probe.">
          <FreeLabel comment="Control straight to an indicator" uid="4200" uid_parent="root"/>
          <Control _name="in" type="{SecurityElement.Escape(type)}" value="" outputs="value:4201.value" uid="4201" uid_parent="root"{extra}/>
          <Indicator _name="out" type="{SecurityElement.Escape(type)}" value="" inputs="value:4201.value" uid="4202" uid_parent="root"/>
        </VI>
        """;

    [Theory]
    // int(float(...)) rounded uint64's maximum past its range: `'Q' format requires ...`
    [InlineData("uint64", "18446744073709551615", "18446744073709551615")]
    [InlineData("int64", "-9223372036854775808", "-9223372036854775808")]
    // the reader wrote a NaN imaginary part without its sign (`nannani`), which nothing could read
    [InlineData("complexdouble", "nan+nani", "nan+nani")]
    // an exponent's sign was taken for the split between real and imaginary part
    [InlineData("complexdouble", "1.5e-05+2i", "1.5e-05+2i")]
    // a NaN extended could not be packed (frexp of a NaN) and read back as inf
    [InlineData("extended", "nan", "nan")]
    // an empty variant on its own was noted `not decoded`, unlike one inside a cluster
    [InlineData("variant", "", "")]
    public async Task A_value_the_sweep_lost_round_trips(string type, string value, string expected)
    {
        if (!ComposerHere()) return;
        var (code, message, read) = await RoundTripAsync(ConstantProbe(type, value));
        Assert.True(code == 0, message);
        var constant = read!.Descendants("Constant").Single(c => (string?)c.Attribute("_name") == "lit");
        Assert.Equal(expected, (string?)constant.Attribute("value"));
        Assert.DoesNotContain("not decoded", read.ToString());
    }

    [Theory]
    [InlineData("ref{DataValue}{double}")]
    [InlineData("ref{DataLog}{double}")]
    [InlineData("ref{GenClass.XML_Element.DOMUserDefRef}")]
    [InlineData("ref{GenClass.Data Storage.Storage}")]
    [InlineData("int8waveform")]
    [InlineData("extendedwaveform")]
    public async Task A_type_the_sweep_could_not_express_round_trips(string type)
    {
        if (!ComposerHere()) return;
        var (code, message, read) = await RoundTripAsync(WireProbe(type));
        Assert.True(code == 0, message);
        var control = read!.Descendants("Control").Single(c => (string?)c.Attribute("_name") == "in");
        Assert.Equal(type, (string?)control.Attribute("type"));
    }

    [Fact]
    public async Task A_user_defined_refnum_of_an_unmeasured_family_stays_refused_on_a_wire()
    {
        if (!ComposerHere()) return;
        var (code, message, _) = await RoundTripAsync(WireProbe("ref{GenClass.ACL.Security}"));
        Assert.NotEqual(0, code);
        Assert.Contains("carries a Refnum.UsrDefined", message);
    }

    [Fact]
    public async Task An_array_of_VISA_sessions_is_refused_rather_than_built()
    {
        // composed, it killed LabVIEW on load on every pane pattern (Open Sessions.vi, 2026-11-08);
        // a scalar VISA session still composes
        if (!ComposerHere()) return;
        var (code, message, _) = await RoundTripAsync(WireProbe("array{ref{Visa.Instr}}"));
        Assert.NotEqual(0, code);
        Assert.Contains("array of VISA sessions", message);
        var (scalarCode, scalarMessage, _) = await RoundTripAsync(WireProbe("ref{Visa.Instr}"));
        Assert.True(scalarCode == 0, scalarMessage);
    }

    [Fact]
    public async Task A_ring_of_int16_composes_with_limits_of_its_own_type()
    {
        // the ring part's int32 limits (-2147483648) are not int16 data: `int too big to convert`
        if (!ComposerHere()) return;
        var (code, message, read) = await RoundTripAsync(WireProbe("int16", " items=\"a,b,c\" style=\"Ring\""));
        Assert.True(code == 0, message);
        var control = read!.Descendants("Control").Single(c => (string?)c.Attribute("_name") == "in");
        Assert.Equal("a,b,c", (string?)control.Attribute("items"));
    }

    private static string VilibVi(params string[] parts)
    {
        var root = Path.Combine(InstalledLabView.ProgramFiles(Environment.SpecialFolder.ProgramFilesX86),
            "National Instruments", "LabVIEW 2026", "vi.lib");
        return Path.Combine(new[] { root }.Concat(parts).ToArray());
    }

    private static async Task<string?> ReadVilibAsync(LvaiTestServer server, string vi)
    {
        var setup = AixmlComposer.Locate(out _);
        if (setup is null || !File.Exists(vi.Contains(".llb", StringComparison.OrdinalIgnoreCase)
                ? vi[..(vi.IndexOf(".llb", StringComparison.OrdinalIgnoreCase) + 4)] : vi))
            return null;
        var output = server.TempPath(Path.GetFileNameWithoutExtension(vi) + ".xml");
        var read = await AixmlComposer.ReadAsync(setup, vi, output, 180, default);
        Assert.True(read.Written, read.Message);
        return output;
    }

    [Fact]
    public async Task A_call_library_function_node_carries_its_configuration_and_composes()
    {
        // AIXML has no attribute for a CLFN's library, function and parameters: the reader noted it
        // LOST STRUCTURE and the composer refused 926 vi.lib VIs. It now writes them after </VI>
        // (<?lvmcp clfn?>) and the composer builds the node and its NEXF link from them
        await using var server = await LvaiTestServer.StartAsync();
        var xml = await ReadVilibAsync(server, VilibVi("Utility", "VariantDataType", "ContainsTypedef.vi"));
        if (xml is null) return;
        var text = await File.ReadAllTextAsync(xml);
        Assert.Contains("<?lvmcp clfn uid=", text);
        Assert.Contains("GVariantTDR_ContainsTypeDef", text);
        Assert.DoesNotContain("its library and function are not carried", text);

        var vi = server.TempPath("clfn.vi");
        var composed = await new AixmlTools(server.Connection).ConvertAixmlToViAsync(
            xml, vi, checkExecutable: false, backend: "pylabview");
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));

        var setup = AixmlComposer.Locate(out _)!;
        var back = server.TempPath("back.xml");
        var read = await AixmlComposer.ReadAsync(setup, vi, back, 120, default);
        Assert.True(read.Written, read.Message);
        var again = await File.ReadAllTextAsync(back);
        Assert.Contains("GVariantTDR_ContainsTypeDef", again);
        Assert.Contains("_name=\"Call Library Function Node\"", again);
    }

    [Fact]
    public async Task A_CLFN_signature_past_type_127_is_written_in_two_bytes()
    {
        // funcTD is a SIGNED heap integer: LabVIEW writes 0xF9 as 00F9. One byte 9D was a negative
        // type id, and LabVIEW died loading 46 of 655 composed CLFN VIs ({id} insanity in BDHP).
        // Read back, the signature cluster - labelled after the function - must still be there
        await using var server = await LvaiTestServer.StartAsync();
        var xml = await ReadVilibAsync(server, VilibVi("Analysis", "7linalg.llb", "Complex SVD Decomposition.vi"));
        if (xml is null) return;
        var vi = server.TempPath("svd.vi");
        var composed = await new AixmlTools(server.Connection).ConvertAixmlToViAsync(
            xml, vi, checkExecutable: false, backend: "pylabview");
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
        var back = server.TempPath("svd-back.xml");
        var read = await AixmlComposer.ReadAsync(AixmlComposer.Locate(out _)!, vi, back, 180, default);
        Assert.True(read.Written, read.Message);
        var original = await File.ReadAllTextAsync(xml);
        var again = await File.ReadAllTextAsync(back);
        var names = System.Text.RegularExpressions.Regex.Matches(
            original, "&lt;nodeName&gt;&quot;([^&]+)&quot;&lt;/nodeName&gt;");
        Assert.NotEmpty(names);
        foreach (System.Text.RegularExpressions.Match m in names)
            Assert.Contains("Label=&quot;" + m.Groups[1].Value + "&quot;", again);
    }

    [Fact]
    public async Task A_stacked_sequence_is_read_frame_by_frame_and_composes()
    {
        // NI's export writes a Stacked Sequence as ONE frame, and 196 vi.lib VIs were refused for
        // it. The reader now writes one <Diagram> per frame, tunnel halves per frame and the
        // sequence locals (_id Local<n>); Search Ordered Table.vi has three frames and four locals
        await using var server = await LvaiTestServer.StartAsync();
        var xml = await ReadVilibAsync(server, VilibVi("gmath", "interp.llb", "Search Ordered Table.vi"));
        if (xml is null) return;
        var doc = XElement.Parse((await File.ReadAllTextAsync(xml)).Split("</VI>")[0] + "</VI>");
        var seq = doc.Descendants("Structure").First(s => (string?)s.Attribute("_name") == "Stacked Sequence Structure");
        Assert.Equal(3, seq.Elements("Diagram").Count());
        Assert.Equal(4, seq.Elements("Diagram").Elements("Tunnel")
            .Select(t => (string?)t.Attribute("_id")).Where(i => i!.StartsWith("Local", StringComparison.Ordinal))
            .Distinct().Count());
        Assert.DoesNotContain("frames are written as one", await File.ReadAllTextAsync(xml));

        var vi = server.TempPath("stacked.vi");
        var composed = await new AixmlTools(server.Connection).ConvertAixmlToViAsync(
            xml, vi, checkExecutable: false, backend: "pylabview");
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
    }

    [Fact]
    public async Task Two_CLFN_parameters_of_one_label_are_listed_twice_as_NI_writes_them()
    {
        // FIR Filter (CDB).vi passes two arrays both labelled `type for the shift register`; the
        // reader listed one, and the second one's wire was lost
        await using var server = await LvaiTestServer.StartAsync();
        var xml = await ReadVilibAsync(server, VilibVi("Analysis", "3filter.llb", "FIR Filter (CDB).vi"));
        if (xml is null) return;
        var node = XElement.Parse((await File.ReadAllTextAsync(xml)).Split("</VI>")[0] + "</VI>")
            .Descendants("Node").Single(n => (string?)n.Attribute("_name") == "Call Library Function Node");
        var inputs = ((string?)node.Attribute("inputs") ?? "").Split(',');
        Assert.Equal(2, inputs.Count(i => i.StartsWith("type for the shift register:", StringComparison.Ordinal)));
    }

    // A NEW CLFN DECLARED in the AIXML (issue #183): library, function, convention, thread and one
    // <Param> per argument, expanded by the composer into the extFunc object the reader writes for an
    // existing node. Measured 2026-12-07: the expansion equals the reader's payload for 54 of NI's 56
    // DLL Calling VIs nodes, and six declared VIs RAN against CLF_Example.dll and kernel32
    // (docs/aixml-reference.md, "Call Library Function Node").
    private const string DeclaredClfn = """
        <VI _name="Gap.vi" description="Declared CLFN probe.">
          <FreeLabel comment="One call into kernel32" uid="4200" uid_parent="root"/>
          <Control _name="error in" type="cluster{bool.status,int32.code,string.source}" value="[false,0,]" outputs="value:4202.value" uid="4202" uid_parent="root"/>
          <Constant _name="nSize" type="uint32" value="256" outputs="value:4209.value" uid="4209" uid_parent="root"/>
          <Constant _name="buffer" type="array{uint8}" value="[0,0,0,0]" outputs="value:4208.value" uid="4208" uid_parent="root"/>
          <Node _name="Call Library Function Node" uid="4203" uid_parent="root" library="kernel32.dll" function="GetComputerNameA" callingConvention="C" thread="any" inputs="error in (no error):4202.value,lpBuffer:4208.value,nSize:4209.value" outputs="error out:4203.error out,success:4203.success,lpBuffer:4203.lpBuffer,nSize:4203.nSize">
            <Return name="success" type="int32"/>
            <Param name="lpBuffer" pass="arrayData" type="uint8" const="true"/>
            <Param name="nSize" pass="pointer" type="uint32"/>
          </Node>
          <Indicator _name="success" type="int32" value="0" inputs="value:4203.success" uid="4210" uid_parent="root"/>
          <Indicator _name="nSize" type="uint32" value="0" inputs="value:4203.nSize" uid="4212" uid_parent="root"/>
          <Indicator _name="error out" type="cluster{bool.status,int32.code,string.source}" value="[false,0,]" inputs="value:4203.error out" uid="4205" uid_parent="root"/>
        </VI>
        """;

    [Fact]
    public async Task A_declared_call_library_function_node_composes_and_reads_back_configured()
    {
        if (!ComposerHere()) return;
        await using var server = await LvaiTestServer.StartAsync();
        var xml = server.TempPath("decl.xml");
        var vi = server.TempPath("decl.vi");
        await File.WriteAllTextAsync(xml, DeclaredClfn);
        var composed = await new AixmlTools(server.Connection).ConvertAixmlToViAsync(
            xml, vi, checkExecutable: false, backend: "pylabview");
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));

        var back = server.TempPath("decl-back.xml");
        var read = await AixmlComposer.ReadAsync(AixmlComposer.Locate(out _)!, vi, back, 120, default);
        Assert.True(read.Written, read.Message);
        var text = await File.ReadAllTextAsync(back);
        var payload = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Match(
            text, "<\\?lvmcp\\s+clfn\\s+uid=\"[^\"]*\"\\s+node=\"([^\"]*)\"").Groups[1].Value);
        var node = XElement.Parse(payload);
        Assert.Equal("\"GetComputerNameA\"", node.Element("nodeName")!.Value);
        Assert.Equal("01", node.Element("callType")!.Value);           // C
        Assert.Equal("01", node.Element("threadInfo")!.Value);         // any thread
        var signature = node.Element("funcTD")!.Element("TypeDesc")!.Elements("TypeDesc")
            .Select(t => (string?)t.Attribute("Type")).ToList();
        Assert.Equal(["NumInt32", "ArrayDataPtr", "PtrTo"], signature);
        Assert.Equal(["00", "01", "00"], node.Element("paramInfo")!.Elements().Select(p => p.Element("Tag0000")!.Value));
        Assert.Equal("kernel32.dll", node.Element("lvmcpLink")!.Element("Qual")!.Value);
        var wired = XElement.Parse(text.Split("</VI>")[0] + "</VI>").Descendants("Node")
            .Single(n => (string?)n.Attribute("_name") == "Call Library Function Node");
        Assert.Contains("success:", (string?)wired.Attribute("outputs"));
    }

    [Fact]
    public async Task A_declared_parameter_passed_in_an_unknown_way_is_refused_by_name()
    {
        if (!ComposerHere()) return;
        var (code, message, _) = await RoundTripAsync(DeclaredClfn.Replace("pass=\"pointer\"", "pass=\"byRef\""));
        Assert.NotEqual(0, code);
        Assert.Contains("nSize", message);
        Assert.Contains("byRef", message);
    }

    [Fact]
    public async Task A_character_the_code_page_lacks_is_replaced_not_fatal()
    {
        // a soft hyphen in a comment and a multiplication sign: pylabview refused the whole VI.
        // Both are CP1252 characters, so since 2026-11-19 (text written in the station's code
        // page, lvheap.lv_text) they are KEPT - this test expected `x` for the sign until then;
        // a minus sign (U+2212), which CP1252 lacks, is the one still replaced
        if (!ComposerHere()) return;
        const string aixml = """
            <VI _name="Gap.vi" description="Text probe.">
              <FreeLabel comment="3 &#xD7; 4 &#x2212; 0 is twelve&#xAD;" uid="4200" uid_parent="root"/>
              <Constant _name="lit" type="int32" value="12" outputs="value:4201.value" uid="4201" uid_parent="root"/>
              <Indicator _name="out" type="int32" value="" inputs="value:4201.value" uid="4202" uid_parent="root"/>
            </VI>
            """;
        var (code, message, read) = await RoundTripAsync(aixml);
        Assert.True(code == 0, message);
        Assert.Contains("3 × 4 - 0 is twelve", read!.ToString());
    }
}
