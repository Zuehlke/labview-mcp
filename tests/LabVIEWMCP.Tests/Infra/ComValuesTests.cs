using LabVIEWMcp.Infra;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

/// <summary>
/// Values across LabVIEW's ActiveX boundary, in the AIXML spelling. The types are the reader's own
/// (experiments/aixml-without-grpc/tests uses every one of them); the conversions were run live over
/// ActiveX on 2026-10-10 - eleven of eleven cases of the composer's suite matched its expectations,
/// enum by name and by index, a cluster and an array among them. These tests pin the conversion
/// rules themselves, so they hold without LabVIEW.
/// </summary>
public sealed class ComValuesTests
{
    private static object? Convert(string text, string type)
    {
        var value = ComValues.FromText(text, type, out var problem);
        Assert.True(problem is null, problem);
        return value;
    }

    private static string Refusal(string text, string type)
    {
        Assert.Null(ComValues.FromText(text, type, out var problem));
        Assert.NotNull(problem);
        return problem!;
    }

    /// <summary>
    /// A numeric with a physical unit crosses as its number - refused until 2026-12-10, found by
    /// the branch acceptance project's t259 (`double{m}`, `double{kg m^-3}`, `double{K}`). An
    /// integer with braces stays an ENUM, even with one item.
    /// </summary>
    [Theory]
    [InlineData("2", "double{m}", 2.0)]
    [InlineData("1000", "double{kg m^-3}", 1000.0)]
    [InlineData("-1.5", "single{s}", -1.5)]
    public void A_numeric_with_a_unit_takes_its_number(string text, string type, object expected)
    {
        Assert.Equal(expected, Convert(text, type));
    }

    [Fact]
    public void A_one_item_enum_is_not_read_as_a_unit()
    {
        Assert.Equal(0, Convert("Only", "uint16{Only}"));
        Assert.Contains("neither an item", Refusal("2", "uint16{Only}"));
    }

    /// <summary>
    /// A cluster input as LabVIEW XML holding ESC - raw, or as `&amp;#x1B;`, the way the run tool's
    /// own `xml` output writes it - was refused "not well-formed XML" until 2026-11-30, so a value
    /// read back could not be sent in again (integration test, F2).
    /// </summary>
    [Theory]
    [InlineData("e\u001bsc")]
    [InlineData("e&#x1B;sc")]
    public void A_cluster_in_LabVIEW_XML_may_carry_a_control_character(string a)
    {
        var xml = "<Cluster><Name>Pair</Name><NumElts>2</NumElts>" +
                  $"<String><Name>A</Name><Val>{a}</Val></String>" +
                  "<String><Name>B</Name><Val> two </Val></String></Cluster>";

        var value = ComValues.FromLabviewXml(xml, "cluster{string.A,string.B}", out var problem);

        Assert.True(problem is null, problem);
        var fields = Assert.IsType<object[]>(value);
        Assert.Equal("e\u001bsc", fields[0]);
        Assert.Equal(" two ", fields[1]);
    }

    /// <summary>"An infinite DBL input must be written `Infinity`" (request of 2026-11-28, point 15):
    /// the usual spellings pass now, in any case; ESC and ETB in a string pass untouched.
    /// Measured live 2026-11-29 on both run routes (untimed and runForMs).</summary>
    [Theory]
    [InlineData("inf", double.PositiveInfinity)]
    [InlineData("+Inf", double.PositiveInfinity)]
    [InlineData("Infinity", double.PositiveInfinity)]
    [InlineData("-inf", double.NegativeInfinity)]
    [InlineData("-INFINITY", double.NegativeInfinity)]
    [InlineData("NaN", double.NaN)]
    [InlineData("nan", double.NaN)]
    public void Non_finite_numbers_take_every_usual_spelling(string text, double expected)
    {
        Assert.Equal(expected, (double)Convert(text, "double")!);
        Assert.Equal("p\u001bq\u0017r", Convert("p\u001bq\u0017r", "string"));
        Assert.Contains("inf", Refusal("infinite", "double"));
    }

    [Fact]
    public void Scalars_take_their_own_dotnet_type()
    {
        Assert.Equal(3.25, Convert("3.25", "double"));
        Assert.Equal(42, Convert("42", "int32"));
        Assert.Equal(7, Convert("7", "uint16"));
        Assert.Equal(true, Convert("TRUE", "bool"));
        Assert.Equal("  hi there  ", Convert("  hi there  ", "string"));
        Assert.Equal(@"C:\data\in.csv", Convert(@"C:\data\in.csv", "path"));
        // An I/O name crosses as text - measured on the composer's t99 test, a DAQmx channel.
        Assert.Equal("Dev1/ai0", Convert("Dev1/ai0", "tag{13}"));
    }

    [Fact]
    public void A_number_that_does_not_fit_its_integer_is_refused_not_wrapped()
    {
        Assert.Contains("whole number", Refusal("2.5", "int32"));
        Assert.Contains("does not fit", Refusal("300", "uint8"));
        Assert.Contains("does not fit", Refusal("-1", "uint16"));
        Assert.Contains("decimal point", Refusal("3,5", "double"));
    }

    /// <summary>A name-else-index fallback turns a typo into item 0; refused instead.</summary>
    [Fact]
    public void An_enum_takes_an_item_name_or_an_index_and_nothing_else()
    {
        Assert.Equal(2, Convert("Auto", "uint16{Off,On,Auto}"));
        Assert.Equal(1, Convert("1", "uint16{Off,On,Auto}"));
        Assert.Contains("neither an item", Refusal("auto", "uint16{Off,On,Auto}"));
        Assert.Contains("neither an item", Refusal("3", "uint16{Off,On,Auto}"));
    }

    [Fact]
    public void An_array_crosses_typed_and_a_cluster_as_a_variant_array()
    {
        Assert.Equal(new[] { 1.5, 2, 3 }, Convert("[1.5,2,3]", "array{double}"));
        Assert.Equal(new[] { 4, 5 }, Convert("[4,5]", "array{int32}"));
        Assert.Equal(Array.Empty<double>(), Convert("[]", "array{double}"));

        // A double[] for a cluster is accepted by LabVIEW and silently ignored - measured in the
        // experiment - so a cluster must be object[], element by element in its own type.
        var cluster = Assert.IsType<object?[]>(Convert("[1.5,2,text]", "cluster{double.x,int32.n,string.t}"));
        Assert.Equal(new object?[] { 1.5, 2, "text" }, cluster);
        Assert.Contains("2 elements", Refusal("[1]", "cluster{double.x,double.y}"));
    }

    /// <summary>
    /// A QUOTED string keeps its commas: `["1,2\r\n3,4","5,6"]` was split into four items and
    /// Parse CSV Pieces.vi ran on the wrong pieces with no problem named (the fourth CSV reader
    /// cold build, 2026-10-27). AIXML's `\2C` still works beside it.
    /// </summary>
    [Fact]
    public void A_quoted_string_element_keeps_its_commas()
    {
        Assert.Equal(new[] { "1,2\r\n3,4", "5,6" }, Convert("[\"1,2\r\n3,4\",\"5,6\"]", "array{string}"));
        // spaces around a quoted item are not part of it; an unquoted item keeps its own, as ever
        Assert.Equal(new[] { "a]b", " c" }, Convert("[ \"a]b\" , c]", "array{string}"));
        Assert.Equal(new[] { "1,2", "x" }, Convert(@"[1\2C2,x]", "array{string}"));
    }

    /// <summary>
    /// The control: a quote that does not START and END an item is an ordinary character, so a
    /// string with an inch mark in it is not swallowed.
    /// </summary>
    [Fact]
    public void A_quote_inside_an_item_is_an_ordinary_character()
    {
        Assert.Equal(new[] { "5\" pipe", "6\" pipe" }, Convert("[5\" pipe,6\" pipe]", "array{string}"));
        Assert.Equal(new[] { "\"open", "b" }, Convert("[\"open,b]", "array{string}"));
    }

    /// <summary>A quoted element of a 2D literal is skipped whole at the outer level too.</summary>
    [Fact]
    public void A_quoted_element_of_a_nested_list_keeps_its_commas() =>
        Assert.Equal(new[] { "[\"a,b\",c]", "[d,e]" },
                     ComValues.Literal("[[\"a,b\",c],[d,e]]"));

    [Fact]
    public void What_is_not_covered_is_refused_by_name()
    {
        Assert.Contains("cannot be set over COM", Refusal("", "doublewaveform"));
        Assert.Contains("cannot be set over COM", Refusal("", "ref{LV.VI}"));
    }

    /// <summary>
    /// An IVI or VISA session or a DAQmx task is marked for the set helper, not refused - and not
    /// handed to SetControlValue as a string, which LabVIEW took with no error and ignored. Any
    /// other refnum is still refused.
    /// </summary>
    [Theory]
    [InlineData("ref{IVI.niRFSA}", "PXI1Slot2")]
    [InlineData("ref{Visa.Instr}", "GPIB0::22::INSTR")]
    [InlineData("ref{GenClassTag.Task.NIDAQ}", "MyTask")]
    public void A_named_session_is_marked_for_the_set_helper(string type, string name)
    {
        var named = Assert.IsType<ComValues.NamedSession>(Convert(name, type));
        Assert.Equal(name, named.Name);
        Assert.True(ComValues.IsNamedSession(type));
        Assert.False(ComValues.IsNamedSession("ref{LV.VI}"));
    }

    [Fact]
    public void Values_read_back_are_written_as_AIXML_literals()
    {
        Assert.Equal("7.25", ComValues.Format(7.25));
        Assert.Equal("42", ComValues.Format(42));
        Assert.Equal("true", ComValues.Format(true));
        Assert.Equal("[1.5,2,3]", ComValues.Format(new[] { 1.5, 2, 3 }));
        Assert.Equal("[false,0,]", ComValues.Format(new object[] { false, 0, "" }));
        Assert.Equal("[[1,2],[3,4]]", ComValues.Format(new double[,] { { 1, 2 }, { 3, 4 } }));
    }

    /// <summary>
    /// LabVIEW's own Flatten To XML for the same VIs and inputs, read through the gRPC helper on
    /// 2026-10-10 - the ground truth the COM route reproduces so the two answer alike. A DBL's
    /// digits are LabVIEW's (it printed 5050 as 5049.99999999999999), so DBL values compare as
    /// numbers; everything else compares as text.
    /// </summary>
    [Theory]
    [InlineData("sum", "double", "7.25", "<DBL><Name>sum</Name><Val>7.25000000000000</Val></DBL>")]
    [InlineData("out", "double", "-2", "<DBL><Name>out</Name><Val>-2.00000000000000</Val></DBL>")]
    [InlineData("m", "int32", "42", "<I32><Name>m</Name><Val>42</Val></I32>")]
    [InlineData("t", "string", "hi there", "<String><Name>t</Name><Val>hi there</Val></String>")]
    [InlineData("consts", "array{int32}", "[1,2,3]",
        "<Array><Name>consts</Name><Dimsize>3</Dimsize><I32><Name></Name><Val>1</Val></I32><I32><Name></Name><Val>2</Val></I32><I32><Name></Name><Val>3</Val></I32></Array>")]
    [InlineData("values out", "array{double}", "[]",
        "<Array><Name>values out</Name><Dimsize>0</Dimsize><DBL><Name></Name><Val></Val></DBL></Array>")]
    [InlineData("pt out", "cluster{double.x,double.y}", "[1.5,2.5]",
        "<Cluster><Name>pt out</Name><NumElts>2</NumElts><DBL><Name>x</Name><Val>1.50000000000000</Val></DBL><DBL><Name>y</Name><Val>2.50000000000000</Val></DBL></Cluster>")]
    [InlineData("error out", "cluster{bool.status,int32.code,string.source}", "[false,0,]",
        "<Cluster><Name>error out</Name><NumElts>3</NumElts><Boolean><Name>status</Name><Val>0</Val></Boolean><I32><Name>code</Name><Val>0</Val></I32><String><Name>source</Name><Val></Val></String></Cluster>")]
    public void A_COM_value_is_written_as_LabVIEW_flattens_it(string name, string type, string literal,
                                                               string labview)
    {
        var generated = ComValues.ToLabviewXml(name, type, Convert(literal, type));

        Assert.NotNull(generated);
        Assert.Equal(Normalised(System.Xml.Linq.XElement.Parse(labview)), Normalised(generated!));
    }

    /// <summary>Every DBL Val as a number, so LabVIEW's last-digit artefacts do not count.</summary>
    private static string Normalised(System.Xml.Linq.XElement element)
    {
        var copy = new System.Xml.Linq.XElement(element);
        foreach (var dbl in copy.DescendantsAndSelf("DBL"))
            if (dbl.Element("Val") is { Value.Length: > 0 } val)
                val.Value = double.Parse(val.Value, System.Globalization.CultureInfo.InvariantCulture)
                    .ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        return copy.ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
    }

    [Fact]
    public void A_double_takes_LabVIEWs_shape_fixed_or_exponent()
    {
        Assert.Equal("0.25000000000000", ComValues.ToLabviewXml("x", "double", 0.25)!.Element("Val")!.Value);
        Assert.Equal("1.23400000000000E-3", ComValues.ToLabviewXml("x", "double", 0.001234)!.Element("Val")!.Value);
        Assert.Equal("1.00000000000000E-7", ComValues.ToLabviewXml("x", "double", 1e-7)!.Element("Val")!.Value);
        Assert.Equal("0.00000000000000", ComValues.ToLabviewXml("x", "double", 0.0)!.Element("Val")!.Value);
    }

    [Fact]
    public void A_float_with_a_unit_is_a_plain_number_in_base_units()
    {
        // branch test 2026-12-15: `charge` (double{s A}) came back as the string "14"
        var charge = ComValues.ToLabviewXml("charge", "double{s A}", 14.0)!;
        Assert.Equal("DBL", charge.Name.LocalName);
        Assert.True(LvNativeValue.TryDecode(charge, out var native));
        Assert.Equal(14.0, native!.GetValue<double>());
        Assert.Equal("SGL", ComValues.ToLabviewXml("r", "single{s^-1 mol}", 0.5f)!.Name.LocalName);
        Assert.Equal("EW", ComValues.ToLabviewXml("m", "uint16{Low,High}", (ushort)1)!.Name.LocalName);
    }

    [Fact]
    public void An_array_whose_element_carries_a_label_keeps_its_values()
    {
        // the reader types a composed helper's `node names found` as array{string.String}; the
        // label once made the element type unknown and the whole array came back null
        var xml = ComValues.ToLabviewXml("node names found", "array{string.String}",
                                         new object[] { "LVMCP ClsW1.vi", "Define Test.vi" });
        Assert.NotNull(xml);
        Assert.Equal(["LVMCP ClsW1.vi", "Define Test.vi"],
                     xml!.Elements("String").Select(e => e.Element("Val")!.Value));
        Assert.All(xml.Elements("String"), e => Assert.Equal("String", e.Element("Name")!.Value));
    }

    [Fact]
    public void Type_spellings_split_at_the_top_level_only()
    {
        Assert.Equal("cluster{double.x,double.y}", ComValues.FieldType("cluster{double.x,double.y}.p"));
        Assert.Equal(["string.name", "cluster{double.x,double.y}.p"],
                     ComValues.SplitTop("string.name,cluster{double.x,double.y}.p"));
        Assert.Equal(["false", "0", ""], ComValues.Literal("[false,0,]"));
        Assert.Null(ComValues.Literal("1,2"));
    }

    // ---------------------------------------------------------------- LabVIEW's own XML as input

    /// <summary>
    /// The gRPC run helper takes an array or cluster as LabVIEW's flattened XML, and tools hand it
    /// that way (lvai_graft_diagram's rewire lists). The ActiveX route refused it as "not an array
    /// literal" until 2026-10-13; the same text now converts on both routes.
    /// </summary>
    [Fact]
    public void A_string_array_in_LabVIEW_XML_becomes_a_typed_array()
    {
        var value = Convert("<Array><Name>Originals</Name><Dimsize>2</Dimsize>"
                            + "<String><Name></Name><Val>x</Val></String>"
                            + "<String><Name></Name><Val>error in</Val></String></Array>", "array{string}");
        Assert.Equal(["x", "error in"], Assert.IsType<string[]>(value));
    }

    [Fact]
    public void A_numeric_array_and_a_cluster_in_LabVIEW_XML_convert_element_by_element()
    {
        Assert.Equal([1, 2], Assert.IsType<int[]>(Convert(
            "<Array><Name>n</Name><Dimsize>2</Dimsize><I32><Name></Name><Val>1</Val></I32>"
            + "<I32><Name></Name><Val>2</Val></I32></Array>", "array{int32}")));
        var cluster = Assert.IsType<object?[]>(Convert(
            "<LvVariant><Name>v</Name><Cluster><Name>e</Name><NumElts>3</NumElts>"
            + "<Boolean><Name>status</Name><Val>1</Val></Boolean><I32><Name>code</Name><Val>7</Val></I32>"
            + "<String><Name>source</Name><Val>here</Val></String></Cluster></LvVariant>",
            "cluster{bool.status,int32.code,string.source}"));
        Assert.Equal([true, 7, "here"], cluster);
    }

    /// <summary>Dimsize decides the length - an empty array still flattens one template element.</summary>
    [Fact]
    public void An_empty_array_in_LabVIEW_XML_is_empty_despite_its_template_element()
    {
        Assert.Empty(Assert.IsType<string[]>(Convert(
            "<Array><Name>a</Name><Dimsize>0</Dimsize><String><Name></Name><Val></Val></String></Array>",
            "array{string}")));
    }

    /// <summary>
    /// A 2D array crosses as ONE rectangular array (the class comment's rule, measured in the
    /// experiment). `array.2{string}` is the reader's spelling of Find Account.vi's accounts table
    /// in the DQMH ATM build of 2026-10-15, which was refused here and ran only on grpc.
    /// </summary>
    [Fact]
    public void A_2D_array_crosses_as_one_rectangular_array()
    {
        var table = Assert.IsType<string[,]>(Convert(
            "[[12345,John,Doe,550],[23456,Jennifer,Rodriguez,1000]]", "array.2{string}"));
        Assert.Equal(2, table.GetLength(0));
        Assert.Equal(4, table.GetLength(1));
        Assert.Equal("Rodriguez", table[1, 2]);

        Assert.Equal(new double[,] { { 1, 2 }, { 3, 4.5 } }, Convert("[[1,2],[3,4.5]]", "array.2{double}"));
        Assert.Equal(new double[,] { { 1, 2 }, { 3, 4 } }, Convert("[[1,2],[3,4]]", "array{array{double}}"));
        Assert.Empty(Assert.IsType<int[,]>(Convert("[]", "array.2{int32}")));
        Assert.Equal(new int[,,] { { { 1, 2 } }, { { 3, 4 } } }, Convert("[[[1,2]],[[3,4]]]", "array.3{int32}"));

        Assert.Contains("not rectangular", Refusal("[[1,2],[3]]", "array.2{double}"));
        Assert.Contains("element 'x'", Refusal("[[1,x]]", "array.2{double}"));
        Assert.Contains("cannot be set over COM", Refusal("[[[1]]]", "array.2{cluster{double.a}}"));
    }

    /// <summary>
    /// An ARRAY OF CLUSTERS as a literal crosses as object[] of object[], the shape the XML route
    /// already built. Measured 2026-11-01: the XML form set the tank monitor's `Events` input of
    /// Write Alarm Log.vi and both clusters reached its CSV; the literal form was refused here.
    /// </summary>
    [Fact]
    public void An_array_of_clusters_crosses_as_an_array_of_variant_arrays()
    {
        const string type = "array{cluster{string.Event Source,string.Event Text}}";
        var events = Assert.IsType<object?[]>(Convert(@"[[Tank 0,High],[Valve 1,Opened\2C late]]", type));
        Assert.Equal(2, events.Length);
        Assert.Equal(new object?[] { "Tank 0", "High" }, Assert.IsType<object?[]>(events[0]));
        Assert.Equal(new object?[] { "Valve 1", "Opened, late" }, Assert.IsType<object?[]>(events[1]));

        Assert.Empty(Assert.IsType<object?[]>(Convert("[]", type)));
        Assert.Contains("element '[Tank 0]'", Refusal("[[Tank 0]]", type));

        // and the literal it reads back as is the one it was given
        Assert.Equal(@"[[Tank 0,High],[Valve 1,Opened\2C late]]", ComValues.Format(events));

        // the same escape one level down in a 2D string array
        Assert.Equal(new[,] { { "a,b", "c" } }, Convert(@"[[a\2Cb,c]]", "array.2{string}"));
    }

    /// <summary>LabVIEW's XML for a 2D array: a Dimsize per dimension, then the elements row-major.</summary>
    [Fact]
    public void A_2D_array_reads_from_LabVIEWs_XML_and_writes_back_to_it()
    {
        const string xml = "<Array><Name>Accounts</Name><Dimsize>2</Dimsize><Dimsize>2</Dimsize>" +
                           "<String><Name></Name><Val>a</Val></String><String><Name></Name><Val>b</Val></String>" +
                           "<String><Name></Name><Val>c</Val></String><String><Name></Name><Val>d</Val></String></Array>";
        var grid = Assert.IsType<string[,]>(Convert(xml, "array.2{string}"));
        Assert.Equal(new[,] { { "a", "b" }, { "c", "d" } }, grid);

        var back = ComValues.ToLabviewXml("Accounts", "array.2{string}", grid);
        Assert.NotNull(back);
        Assert.Equal(["2", "2"], back.Elements("Dimsize").Select(d => d.Value));
        Assert.Equal(["a", "b", "c", "d"], back.Elements("String").Select(s => (string?)s.Element("Val")));

        Assert.Contains("2 <Dimsize>", Refusal(xml.Replace("<Dimsize>2</Dimsize><Dimsize>2</Dimsize>", "<Dimsize>4</Dimsize>"),
                                               "array.2{string}"));
    }

    /// <summary>
    /// 64-bit integers cross EXACTLY (2026-11-22). Above int32 the value went as VT_R8, exact only
    /// to 2^53: on the IPE test VI (C:	emp\IPE-Tests) 9223372036854775806 reached a U64 field
    /// as 2^63, and 18446744073709551614 dropped the whole cluster, the run answering ok. Measured
    /// over COM the same day: VT_I8 (long) and VT_UI8 (ulong) arrive exactly, u64 max included.
    /// </summary>
    [Theory]
    [InlineData("41", "uint64", typeof(int))]
    [InlineData("2147483648", "int64", typeof(long))]
    [InlineData("9223372036854775806", "uint64", typeof(long))]
    [InlineData("9223372036854775808", "uint64", typeof(ulong))]
    [InlineData("18446744073709551615", "uint64", typeof(ulong))]
    [InlineData("-9223372036854775808", "int64", typeof(long))]
    [InlineData("4294967295", "uint32", typeof(long))]
    public void A_64_bit_integer_crosses_as_an_exact_integer_variant(string text, string type, Type clr)
    {
        var value = Convert(text, type);
        Assert.IsType(clr, value);
        Assert.Equal(text, System.Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void A_64_bit_integer_in_a_cluster_or_array_keeps_every_digit()
    {
        var record = Assert.IsType<object?[]>(Convert("[18446744073709551614,Max-1]", "cluster{uint64.Fruits,string.Name}"));
        Assert.Equal(18446744073709551614UL, record[0]);
        Assert.Equal("Max-1", record[1]);

        Assert.Equal(new ulong[] { 1, 9223372036854775807UL, 18446744073709551615UL },
                     Convert("[1,9223372036854775807,18446744073709551615]", "array{uint64}"));
        Assert.Equal(new long[] { -9223372036854775808L, 5 }, Convert("[-9223372036854775808,5]", "array{int64}"));
        Assert.Equal(new int[] { 1, 2 }, Convert("[1,2]", "array{int32}"));

        Assert.Equal(new ulong[,] { { 1, 18446744073709551615UL } }, Convert("[[1,18446744073709551615]]", "array.2{uint64}"));
        Assert.Equal(new long[,] { { -1, 9223372036854775807L } }, Convert("[[-1,9223372036854775807]]", "array.2{int64}"));
        Assert.Equal(new long[,] { { 4294967295L } }, Convert("[[4294967295]]", "array.2{uint32}"));

        Assert.Contains("does not fit", Refusal("18446744073709551616", "uint64"));
        Assert.Contains("does not fit", Refusal("-1", "uint64"));
    }

    /// <summary>
    /// Issue #268: a flattened-XML 1D integer array crosses in the SAME carrier as the literal -
    /// Int64[] for I64 and U32, UInt64[] for U64 - with the exact values. The XML route converted
    /// every integer element with Convert.ToInt32 and threw OverflowException past int32.
    /// </summary>
    [Theory]
    [InlineData("I32", "int32", "-2147483648")]
    [InlineData("I64", "int64", "1")]
    [InlineData("I64", "int64", "-9223372036854775808")]
    [InlineData("I64", "int64", "9223372036854775807")]
    [InlineData("U32", "uint32", "4294967295")]
    [InlineData("U64", "uint64", "1")]
    [InlineData("U64", "uint64", "18446744073709551615")]
    public void Flattened_xml_integer_array_uses_the_literal_carrier(string tag, string element, string value)
    {
        var type = $"array{{{element}}}";
        var xml = $"<Array><Dimsize>1</Dimsize><{tag}><Val>{value}</Val></{tag}></Array>";
        var literal = Convert($"[{value}]", type);
        var flattened = ComValues.FromLabviewXml(xml, type, out var problem);
        Assert.True(problem is null, problem);
        Assert.Equal(literal!.GetType(), flattened!.GetType());
        Assert.Equal(value, System.Convert.ToString(((Array)flattened).GetValue(0), System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Issue #268: a value past the element's range is still refused on the XML route.</summary>
    [Theory]
    [InlineData("I64", "int64", "9223372036854775808")]
    [InlineData("U32", "uint32", "4294967296")]
    [InlineData("U64", "uint64", "18446744073709551616")]
    public void Flattened_xml_integer_array_out_of_range_is_refused(string tag, string element, string value)
    {
        var xml = $"<Array><Dimsize>1</Dimsize><{tag}><Val>{value}</Val></{tag}></Array>";
        Assert.Null(ComValues.FromLabviewXml(xml, $"array{{{element}}}", out var problem));
        Assert.Contains("does not fit", problem);
    }

    /// <summary>The element type keeps the label the export gives it: refused until 2026-12-28 (issue #330).</summary>
    [Fact]
    public void An_array_whose_element_has_a_label_takes_a_literal()
    {
        Assert.Equal(new[] { 2.0, 2.5, 1.0 }, Convert("[2,2.5,1]", "array{double.Numeric}"));
        Assert.Equal(new[] { "a", "b" }, Convert("[a,b]", "array{string.String}"));
    }
}
