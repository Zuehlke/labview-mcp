using System.Security;
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Compound literals on the pylabview composer. An ATM cold build (2026-11-05, plugin 2.4.5)
/// reported two LUnit expectations that came out of the composer as different values with no
/// error. Reproduced: a 1D bool array written <c>[[true,false,true]]</c> became <c>[FALSE]</c>, an
/// unknown boolean token (<c>T</c>) became false, and a list in braces became an empty array. Also
/// the composer split a QUOTED item at its commas, where the run tool (ComValues.SplitItems) has
/// taken it verbatim since 2026-10-27. Now a quoted item is verbatim in both, and a literal that
/// does not fit its type is refused by name. Each case composes a constant, and the reader decodes
/// its ConstValue back. These tests run the bundled interpreter and SKIP without it, as the other
/// composer tests do.
/// </summary>
public sealed class PylabviewLiteralTests
{
    private static bool ComposerHere() => AixmlComposer.Locate(out _) is not null;

    private static string Probe(string type, string value) => $"""
        <VI _name="Literal.vi" description="Literal probe.">
          <FreeLabel comment="Constant straight to an indicator" uid="4200" uid_parent="root"/>
          <Constant _name="lit" type="{SecurityElement.Escape(type)}" value="{SecurityElement.Escape(value)}" outputs="value:4201.value" uid="4201" uid_parent="root"/>
          <Indicator _name="out" type="{SecurityElement.Escape(type)}" value="" inputs="value:4201.value" uid="4202" uid_parent="root"/>
        </VI>
        """;

    private static async Task<(int Code, string Message, string? ReadBack)> ComposeAsync(string type, string value)
    {
        using var tree = new TempTree("pylv-literal");
        var xml = tree.PathOf("lit.xml");
        var vi = tree.PathOf("lit.vi");
        await File.WriteAllTextAsync(xml, Probe(type, value));
        var composed = await new AixmlTools().ConvertAixmlToViAsync(
            xml, vi, checkExecutable: false);
        var code = Res.Int(composed, "errorCode");
        if (code != 0) return (code, Res.Str(composed, "errorMessage"), null);

        var setup = AixmlComposer.Locate(out _);
        Assert.NotNull(setup);
        var output = tree.PathOf("read.xml");
        var read = await AixmlComposer.ReadAsync(setup, vi, output, 120, default);
        Assert.True(read.Written, read.Message);
        var constant = XElement.Load(output).Descendants("Constant")
            .Single(c => (string?)c.Attribute("_name") == "lit");
        return (0, "", (string?)constant.Attribute("value"));
    }

    [Theory]
    [InlineData("array{bool}", "[true,false,true]", "[true,false,true]")]
    [InlineData("array{bool}", "[TRUE, False, 1]", "[true,false,true]")]
    [InlineData("array{string}", "[,,]", "[,,]")]
    [InlineData("array{string}", "[\",,\",\"\",\"\"]", "[\\2C\\2C,,]")]
    [InlineData("array{string}", "[\"a,b\",c]", "[a\\2Cb,c]")]
    [InlineData("cluster{string.a,string.b,string.c}", "[,,]", "[,,]")]
    [InlineData("cluster{bool.s,int32.c,string.t}", "[true,7,]", "[true,7,]")]
    [InlineData("array.2{int32}", "[[1,2],[3,4]]", "[[1,2],[3,4]]")]
    public async Task A_literal_that_fits_composes_to_exactly_that_value(string type, string value, string expected)
    {
        if (!ComposerHere()) return;
        var (code, message, readBack) = await ComposeAsync(type, value);
        Assert.True(code == 0, message);
        Assert.Equal(expected, readBack);
    }

    private static async Task<string?> ControlDefaultAsync(TempTree tree, string name, string type, string value)
    {
        var xml = tree.PathOf(name + ".xml");
        var vi = tree.PathOf(name + ".vi");
        await File.WriteAllTextAsync(xml, $$"""
            <VI _name="{{name}}.vi" description="Saved panel default">
              <Control _name="Tags" type="{{SecurityElement.Escape(type)}}" value="{{SecurityElement.Escape(value)}}" outputs="value:4200.value" uid="4200" uid_parent="root"/>
              <Indicator _name="Tags Out" type="{{SecurityElement.Escape(type)}}" value="{{SecurityElement.Escape(value)}}" inputs="value:4200.value" uid="4201" uid_parent="root"/>
            </VI>
            """);
        var composed = await new AixmlTools().ConvertAixmlToViAsync(xml, vi, checkExecutable: false);
        Assert.True(Res.Int(composed, "errorCode") == 0, Res.Str(composed, "errorMessage"));
        var setup = AixmlComposer.Locate(out _);
        Assert.NotNull(setup);
        var output = tree.PathOf(name + ".read.xml");
        var read = await AixmlComposer.ReadAsync(setup, vi, output, 120, default);
        Assert.True(read.Written, read.Message);
        return (string?)XElement.Load(output).Descendants("Control")
            .Single(c => (string?)c.Attribute("_name") == "Tags").Attribute("value");
    }

    /// <summary>
    /// Issue #270: a string array's saved panel default must survive export and recompose. One
    /// empty string was exported as `[]` and recomposed as NO element; a quote or an opening
    /// delimiter in an element was taken as structure. The export is composed AGAIN and must read
    /// back the same, so the saved default is unchanged through the round trip.
    /// </summary>
    [Theory]
    [InlineData("array{string}", "[]", "[]")]
    [InlineData("array{string}", "[\"\"]", "[\"\"]")]
    [InlineData("array{string}", "[\"\",\"\"]", "[,]")]
    [InlineData("array{string}", @"[\5Bnorth,south]", @"[\5Bnorth,south]")]
    [InlineData("array{string}", @"[\7Bnorth,south]", @"[\7Bnorth,south]")]
    [InlineData("array{string}", @"[\22north\22]", @"[\22north\22]")]
    [InlineData("cluster{string.only}", "[\"\"]", "[\"\"]")]
    // the further cases of 2026-12-21: quotes inside and at either end, closing delimiters, a
    // comma inside an element, a backslash (exported as NI does, `\\`), empty elements between
    // others, and strings inside clusters and arrays of clusters
    [InlineData("array{string}", @"[a\22b]", @"[a\22b]")]
    [InlineData("array{string}", @"[ab\22]", @"[ab\22]")]
    [InlineData("array{string}", @"[\22a\2Cb\22]", @"[\22a\2Cb\22]")]
    [InlineData("array{string}", @"[a\5D]", @"[a\5D]")]
    [InlineData("array{string}", @"[\7D]", @"[\7D]")]
    [InlineData("array{string}", @"[\5C]", @"[\\]")]
    [InlineData("array{string}", "[\"\",x,\"\"]", "[,x,]")]
    [InlineData("array{string}", "[x,\"\"]", "[x,]")]
    [InlineData("cluster{string.a,string.b}", @"[\22,\5B]", @"[\22,\5B]")]
    [InlineData("array{cluster{string.n,int32.v}}", "[[\\22q\\22,1],[\"\",2]]", @"[[\22q\22,1],[,2]]")]
    public async Task A_string_panel_default_survives_export_and_recompose(string type, string value, string expected)
    {
        if (!ComposerHere()) return;
        using var tree = new TempTree("pylv-strdefault");
        var first = await ControlDefaultAsync(tree, "first", type, value);
        Assert.Equal(expected, first);
        var second = await ControlDefaultAsync(tree, "second", type, first!);
        Assert.Equal(first, second);
    }

    /// <summary>
    /// Issue #269: an enum typedef whose items were REORDERED or RENAMED with their count kept
    /// compared equal to the stale copy a caller embeds, so the reader kept that copy and read a
    /// caller's `Replay` as `Record`. The typedef shape now includes the items in order.
    /// </summary>
    [Fact]
    public async Task An_enum_typedef_shape_sees_reordered_and_renamed_items()
    {
        if (AixmlComposer.Locate(out _) is not { } setup) return;
        using var tree = new TempTree("pylv-enumshape");
        var probe = tree.PathOf("probe.py");
        await File.WriteAllTextAsync(probe, $$"""
            import sys
            from xml.etree import ElementTree as ET
            sys.path.insert(0, r"{{setup.ComposerDirectory}}")
            from vi2aixml import _type_shape

            def enum(*names, label=None):
                node = ET.Element("TypeDesc", Type="UnitUInt16")
                if label:
                    node.set("Label", label)
                for name in names:
                    ET.SubElement(node, "EnumLabel").text = name
                return node

            def cluster(*names):
                c = ET.Element("TypeDesc", Type="Cluster")
                c.append(enum(*names, label="Mode"))
                return c

            def scalar(text):
                node = ET.Element("TypeDesc", Type="NumInt32")
                ET.SubElement(node, "DisplayHint").text = text
                return node

            same = lambda a, b: "same" if _type_shape(a) == _type_shape(b) else "differs"
            print(same(enum("Disabled", "Record", "Replay"), enum("Disabled", "Replay", "Record")))
            print(same(enum("Disabled", "Record"), enum("Disabled", "Replay")))
            print(same(cluster("Disabled", "Record", "Replay"), cluster("Disabled", "Replay", "Record")))
            print(same(enum("Disabled", "Record", "Replay"), enum("Disabled", "Record", "Replay")))
            print(same(scalar("donor"), scalar("copied")))
            """);
        var run = await PyLabview.RunProcessAsync(setup.Bundle, probe, [], 120, default);
        Assert.True(run.ExitCode == 0, run.StdErr);
        Assert.Equal(["differs", "differs", "differs", "same", "same"],
            run.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    [Theory]
    [InlineData("array{bool}", "[[true,false,true]]", "nested deeper")]
    [InlineData("array{bool}", "[T,F,T]", "a boolean is true or false")]
    [InlineData("array{bool}", "{true,false}", "an array is written")]
    [InlineData("array.2{int32}", "[[1,2],[3]]", "ragged")]
    [InlineData("array.2{int32}", "[1,2]", "where a list of 1 dimension")]
    [InlineData("cluster{bool.s,int32.c,string.t}", "[true,7,x,y]", "4 items for 3 fields")]
    [InlineData("cluster{bool.s,int32.c}", "[[true],7]", "a list where a scalar belongs")]
    public async Task A_literal_that_does_not_fit_is_refused_by_name(string type, string value, string why)
    {
        if (!ComposerHere()) return;
        var (code, message, _) = await ComposeAsync(type, value);
        Assert.NotEqual(0, code);
        Assert.Contains(why, message);
    }
}
