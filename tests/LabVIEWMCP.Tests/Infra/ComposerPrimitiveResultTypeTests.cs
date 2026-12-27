using System.Text.RegularExpressions;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// aixml2vi.py carried the type of a primitive's part DONOR to its output wire wherever the
/// inputs did not share the donor's grouping: 1 wire in 18 over 394 random programs (2026-12-24,
/// experiments/semantic-oracle). LabVIEW re-derives such a wire on load, so the VI ran - but what
/// the composer built NEXT was typed from it: a concatenating tunnel, Index Array, Decimate and an
/// integer case refused documents LabVIEW runs. Each probe below reproduced its refusal before the
/// fix. SKIPS without the bundled interpreter, as the other composer tests do.
/// </summary>
public sealed class ComposerPrimitiveResultTypeTests
{
    private static async Task<(int Code, string? Message)> ComposeAsync(string body)
    {
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("probe.xml");
        await File.WriteAllTextAsync(xml, $"""
            <VI _name="Probe.vi" description="Primitive result type probe.">
              <Constant _name="N" type="int32" value="3" outputs="value:4200.v" uid="4200" uid_parent="root"/>
              <Constant _name="U" type="uint32" value="5" outputs="value:4201.v" uid="4201" uid_parent="root"/>
              <Constant _name="Flag" type="bool" value="true" outputs="value:4202.v" uid="4202" uid_parent="root"/>
              <Constant _name="Numbers" type="array{"{int32}"}" value="[1,2,3]" outputs="value:4203.v" uid="4203" uid_parent="root"/>
              <Constant _name="Flags" type="array{"{bool}"}" value="[true,false]" outputs="value:4204.v" uid="4204" uid_parent="root"/>
              <Constant _name="Texts" type="array{"{string}"}" value="[a,b]" outputs="value:4205.v" uid="4205" uid_parent="root"/>
            {body}
            </VI>
            """);
        var composed = await new AixmlTools().ConvertAixmlToViAsync(xml, tree.PathOf("probe.vi"), checkExecutable: false);
        return (Res.Int(composed, "errorCode"), Res.Str(composed, "errorMessage"));
    }

    /// <summary>Index Array refuses a net it holds for a scalar: the result has to be an ARRAY.</summary>
    [Theory]
    [InlineData("And", "x:4202.v,y:4204.v", "x .and. y?", "bool", "false")]
    [InlineData("Exclusive Or", "x:4202.v,y:4204.v", "x .xor. y?", "bool", "false")]
    [InlineData("Greater?", "x:4203.v,y:4200.v", "x &gt; y?", "bool", "false")]
    [InlineData("Not Equal?", "x:4200.v,y:4203.v", "x != y?", "bool", "false")]
    [InlineData("Or", "x:4203.v,y:4200.v", "x .or. y?", "int32", "0")]
    public async Task An_array_beside_a_scalar_answers_an_array(
        string node, string inputs, string output, string element, string value)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var (code, message) = await ComposeAsync($"""
              <Node _name="{node}" inputs="{inputs}" outputs="{output}:4210.v" uid="4210" uid_parent="root"/>
              <Node _name="Index Array" inputs="array:4210.v,index:4200.v" outputs="element:4211.v" uid="4211" uid_parent="root"/>
              <Indicator _name="Result" type="{element}" value="{value}" inputs="value:4211.v" uid="4212" uid_parent="root"/>
            """);
        Assert.True(code == 0, message);
    }

    /// <summary>A string case on the element: the interleaved array has to hold STRINGS, not the donor's doubles.</summary>
    [Fact]
    public async Task Interleave_1D_Arrays_keeps_the_element_type()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var (code, message) = await ComposeAsync($"""
              <Node _name="Interleave 1D Arrays" inputs="array:4205.v,array:4205.v" outputs="interleaved array:4210.v" uid="4210" uid_parent="root"/>
              <Node _name="Index Array" inputs="array:4210.v,index:4200.v" outputs="element:4211.v" uid="4211" uid_parent="root"/>
            {Case("&quot;a&quot;")}
            """);
        Assert.True(code == 0, message);
    }

    /// <summary>
    /// `Array Max &amp; Min` left its donor's double on the max of an int32 array and the element's type
    /// on the index. A string case takes the value of a string array and refuses its index.
    /// </summary>
    [Theory]
    [InlineData("max value", "&quot;a&quot;", true)]
    [InlineData("max index (indices)", "1", true)]
    [InlineData("max index (indices)", "&quot;a&quot;", false)]
    public async Task Array_Max_and_Min_types_value_and_index_apart(string output, string selector, bool composes)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var (code, message) = await ComposeAsync($"""
              <Node _name="Array Max &amp; Min" inputs="array:4205.v" outputs="{output}:4211.v" uid="4210" uid_parent="root"/>
            {Case(selector)}
            """);
        Assert.True(composes == (code == 0), message);
    }

    /// <summary>
    /// The TERMINAL of a floating-point selector is int32. Typed with the double, a frame with a
    /// range aborts LabVIEW on load: "Fatal insanities", DAbort 0x1A7102DF, fpsane.cpp 560.
    /// </summary>
    [Fact]
    public async Task A_double_selector_leaves_an_int32_terminal_in_the_file()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        using var tree = new TempTree("lvmcp-composer-");
        var xml = tree.PathOf("sel.xml");
        await File.WriteAllTextAsync(xml, $"""
            <VI _name="Sel.vi" description="Double selector probe.">
              <Constant _name="X" type="double" value="1.5" outputs="value:4211.v" uid="4211" uid_parent="root"/>
            {Case("1..3")}
            </VI>
            """);
        var composed = await new AixmlTools().ConvertAixmlToViAsync(xml, tree.PathOf("sel.vi"), checkExecutable: false);
        Assert.Equal(0, Res.Int(composed, "errorCode"));

        var bundle = PyLabview.Locate()!;
        var main = Path.Combine(Directory.CreateDirectory(tree.PathOf("x")).FullName, "sel.xml");
        var extract = await PyLabview.RunAsync(bundle, bundle.ReadRsrcPy, ["-x", "-i", tree.PathOf("sel.vi"), "-m", main], 120, default);
        Assert.True(extract.ExitCode == 0, extract.StdErr);
        var heap = XElement.Load(Directory.GetFiles(Path.GetDirectoryName(main)!, "*_BDHb.xml").Single());
        var selector = heap.Descendants("dco").Single(d => (string?)d.Attribute("class") == "caseSel");
        var id = Regex.Match(selector.Element("typeDesc")!.Value, @"\d+").Value;
        Assert.Matches($@"Heap TypeID {id} = Consolidated TypeID \d+: NumInt32", await File.ReadAllTextAsync(main));
    }

    /// <summary>
    /// LabVIEW rounds a floating-point selector to the nearest even integer: 3 / 2 takes frame 2,
    /// 1 / 2 the Default. The composer refused one as "an integer case on a NumFloat64 wire" - a
    /// Divide passed only because its result was mistaken for an int32.
    /// </summary>
    [Theory]
    [InlineData("Add Array Elements", "numeric array:4203.v", "sum")]
    [InlineData("Divide", "x:4200.v,y:4200.v", "x/y")]
    [InlineData("To Double Precision Float", "number:4200.v", "double precision float")]
    public async Task A_number_of_any_kind_selects_an_integer_case(string node, string inputs, string output)
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var (code, message) = await ComposeAsync($"""
              <Node _name="{node}" inputs="{inputs}" outputs="{output}:4211.v" uid="4210" uid_parent="root"/>
            {Case("1")}
            """);
        Assert.True(code == 0, message);
    }

    private static string Case(string selector) => $"""
              <Structure _name="Case Structure" selectin="4211.v" uid="4220" uid_parent="root">
                <CaseFrame label="hit" selector="{selector}" selectout="" uid="4221" uid_parent="4220">
                  <Constant _name="one" outputs="value:4222.v" type="int32" uid="4222" uid_parent="4221" value="1"/>
                  <Tunnel _id="Out1" inputs="value:4222.v" uid="4223" uid_parent="4221"/>
                </CaseFrame>
                <CaseFrame label="other" selector="Default" selectout="" uid="4224" uid_parent="4220">
                  <Constant _name="zero" outputs="value:4225.v" type="int32" uid="4225" uid_parent="4224" value="0"/>
                  <Tunnel _id="Out1" inputs="value:4225.v" uid="4226" uid_parent="4224"/>
                </CaseFrame>
                <Tunnel _id="Out1" outputs="value:4230.v" uid="4230" uid_parent="4220"/>
              </Structure>
              <Indicator _name="Code" type="int32" value="0" inputs="value:4230.v" uid="4240" uid_parent="root"/>
        """;
}
