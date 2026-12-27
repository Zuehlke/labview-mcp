// ClassGeneologyTests.cs - the history entry lvai_add_class_field's file route appends, against
// LabVIEW 2026's own adds (2026-12-06, Fixtures/add-class-field): Pump.lvclass at 1.0.0.1
// (Gain, Mode, Rate), LabVIEW's add of string.Hersteller and int32.Baujahr (1.0.0.2), then of
// double.Faktor=1.5, string.Name=abc, bool.On=true and path.Datei (1.0.0.3). Given the blob before
// and LabVIEW's new private data control, the blob after must come out byte for byte.
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using Xunit;

namespace LabVIEWMcp.Tests.Infra;

public sealed class ClassGeneologyTests
{
    private static string Text(string version) => File.ReadAllText(Path.Combine(
        RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "add-class-field", $"Pump-{version}.lvclass"));

    private static byte[] History(string text) => LvClass.DecodeProperty(ClassGeneology.Property.Match(text).Groups[2].Value);
    private static byte[] Control(string text) => LvClass.Unwrap(ClassGeneology.PrivateData.Match(text).Groups[2].Value);

    public static TheoryData<string, string, string[]> Adds => new()
    {
        { "1.0.0.1", "1.0.0.2", ["string|", "int32|"] },
        { "1.0.0.2", "1.0.0.3", ["double|1.5", "string|abc", "bool|true", "path|"] },
    };

    [Theory]
    [MemberData(nameof(Adds))]
    public void The_appended_entry_is_LabVIEWs_byte_for_byte(string before, string after, string[] defaults)
    {
        var old = Text(before);
        var neu = Text(after);
        var flattened = defaults.SelectMany(d => ClassGeneology.FlattenDefault(d.Split('|')[0], d.Split('|')[1])).ToArray();

        var written = ClassGeneology.Append(History(old), Control(old), Control(neu), "Pump.lvclass",
                                            before, ClassGeneology.NextVersion(before), flattened);

        Assert.Equal(after, ClassGeneology.NextVersion(before));
        Assert.Equal(History(neu), written);
    }

    private static string BindText(string state) => File.ReadAllText(Path.Combine(
        RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "bind-class-fields", state, "Pump", "Pump.lvclass"));

    /// <summary>LabVIEW's bind of Gain.ctl and Mode.ctl onto Gain and Mode (Fixtures/bind-class-fields):
    /// version and entry count kept, the LAST entry's types rewritten - each bound field a TypeDef of
    /// its .ctl, the class TypeDef with the control's new Flag1.</summary>
    [Fact]
    public void The_bind_rewrites_the_last_entry_as_LabVIEW_did()
    {
        var before = BindText("before");
        var labview = BindText("labview");

        var written = ClassGeneology.ReplaceLast(History(before), Control(before), Control(labview), "Pump.lvclass", "1.0.0.1");

        Assert.Equal(History(labview), written);
        Assert.Equal(["Gain", "Mode", "Rate"], ClassGeneology.EntryTypes(Control(labview), "Pump.lvclass", typedefFields: true).Labels);
        Assert.Throws<ClassGeneology.Refused>(() => ClassGeneology.EntryTypes(Control(labview), "Pump.lvclass"));
    }

    [Fact]
    public void A_bound_class_is_rebound_from_its_rewritten_entry()
    {
        var labview = BindText("labview");
        var again = ClassGeneology.ReplaceLast(History(labview), Control(labview), Control(labview), "Pump.lvclass", "1.0.0.1");
        Assert.Equal(History(labview), again);
    }

    [Fact]
    public void The_entry_types_are_the_fields_then_the_class_typedef()
    {
        var (types, labels) = ClassGeneology.EntryTypes(Control(Text("1.0.0.3")), "Pump.lvclass");
        Assert.Equal(["Gain", "Mode", "Rate", "Hersteller", "Baujahr", "Faktor", "Name", "On", "Datei"], labels);
        Assert.Equal(10, types.Count);
        Assert.Equal(0xF1, types[^1][3]);
    }

    [Fact]
    public void A_history_without_an_entry_for_the_current_fields_is_refused()
    {
        var old = Text("1.0.0.1");
        var e = Assert.Throws<ClassGeneology.Refused>(() => ClassGeneology.Append(
            History(old), Control(Text("1.0.0.2")), Control(Text("1.0.0.3")), "Pump.lvclass", "1.0.0.1", "1.0.0.2", []));
        Assert.Equal("geneologyUnread", e.Kind);
    }

    [Theory]
    [InlineData("timestamp", "2026-12-24T10:00:00Z")]
    [InlineData("path", "C:\\x")]
    [InlineData("string", "Grüße")]
    [InlineData("int8", "300")]
    public void Defaults_the_file_route_does_not_write_are_refused(string type, string literal) =>
        Assert.Equal("fieldDefault", Assert.Throws<ClassGeneology.Refused>(() => ClassGeneology.FlattenDefault(type, literal)).Kind);

    [Fact]
    public void An_unset_timestamp_is_sixteen_zero_bytes() =>
        Assert.Equal(new byte[16], ClassGeneology.FlattenDefault("timestamp", ""));

    [Fact]
    public void A_class_in_a_library_has_its_private_data_read()
    {
        // PCTests, 2026-12-15: Message.lvclass in PC Framework.lvlib - the TypeDef names the
        // library too, and the file route refused it as notPrivateData
        var text = File.ReadAllText(Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures",
            "remove-class-field-inlib", "Message", "Message.lvclass"));
        var (_, labels) = ClassGeneology.EntryTypes(Control(text), "Message.lvclass");
        Assert.Equal(["Command", "Amount", "Priority", "Tag"], labels);
    }

    [Fact]
    public void A_history_tail_listing_earlier_names_is_the_history_end()
    {
        // count 3 of earlier qualified names after the parent's path (PCTests, 2026-12-15); the
        // tail check took anything over 32 bytes for another entry
        byte[] Tail(params string[] names)
        {
            var b = new List<byte>(new byte[15]);
            b.AddRange(BitConverter.GetBytes(names.Length).Reverse());
            foreach (var n in names)
            {
                b.AddRange(BitConverter.GetBytes(n.Length).Reverse());
                b.AddRange(System.Text.Encoding.ASCII.GetBytes(n));
            }
            return [.. b];
        }
        Assert.True(ClassGeneology.IsHistoryTail(Tail(), 0));
        Assert.True(ClassGeneology.IsHistoryTail(
            Tail("Message.lvclass", "PC Framework.lvlib:Message.lvclass", "Message.lvclass"), 0));
        Assert.False(ClassGeneology.IsHistoryTail([.. Tail("A.lvclass"), 0, 0, 0, 1], 0));   // more follows
        Assert.False(ClassGeneology.IsHistoryTail(Tail("A.lvclass")[..^2], 0));             // cut short
    }
}
