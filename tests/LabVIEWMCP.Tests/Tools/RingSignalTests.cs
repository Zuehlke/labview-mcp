using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// A RING or ENUM driven while its VI runs (found 2026-12-08 on the issue #186 demo VI, a Menu Ring
/// `Speed` and a Text Ring `Mode`). Both signal helpers chose their conversion by Class Name and
/// had frames for Boolean, String, Path and Digital only, so a Ring and an Enum fell to Unflatten
/// From XML: `"2"` and `"Fast"` alike answered Error 1103, on lvai_run_vi_and_read_values'
/// signalsJson and on lvai_running_vi's signal step. And an INPUT named by a ring item was refused
/// before the run ("not a whole number"), because a ring's items are not in its type. Measured
/// after the fix on LabVIEW 2026: Speed signalled "2", "Fast" and "Slow", Mode "Auto" and "1"
/// arrived as 2, 3, 1, 1, 1; an enum signalled "Fast" and "1" read 2 and 1.
/// </summary>
public sealed class RingSignalTests
{
    [Theory]
    [InlineData(RunTools.TimedHelperAixmlFileName)]
    [InlineData(RunningViTools.SignalHelperFileName)]
    public void Both_signal_helpers_convert_a_ring_and_an_enum_by_item_name_or_number(string helper)
    {
        var root = XElement.Load(Path.Combine(RepoTree.Root, "scripts", helper));
        foreach (var (cls, property) in new[] { ("Ring", "read+Strings And Values []"), ("Enum", "read+Strings []") })
        {
            var frame = SignalFrame(root, cls);
            Assert.True(frame is not null, $"{helper}: no \"{cls}\" frame");
            var nodes = frame!.Descendants("Node").Select(n => (string?)n.Attribute("_name")).ToList();
            Assert.Contains("Search 1D Array", nodes);
            Assert.Contains(frame.Descendants("Node"), n => (string?)n.Attribute("fields") == property
                                                          && (string?)n.Attribute("type") == $"{{LV.{cls}}}");
            Assert.Null(frame.Descendants("Node").FirstOrDefault(n => (string?)n.Attribute("_name") == "Unflatten From XML"));
        }
    }

    private static XElement? SignalFrame(XElement root, string cls) =>
        root.Descendants("CaseFrame").SingleOrDefault(f => (string?)f.Attribute("selector") == $"\"{cls}\""
                                                           && (string?)f.Attribute("uid_parent") == "6120");

    /// <summary>
    /// Issue #263: a ring's item name was written as the item's INDEX, and text that is no item
    /// as Fract/Exp String To Number of it - 0 for a word, with no error. Measured on LabVIEW 2026
    /// before the fix, ring Int16 = 1, Int32 = 2, Float = 3: "Float" wrote 2, "Int16" 0, "Flaot" 0.
    /// Now the Ring frame indexes the VALUES of Strings And Values [], and every frame that takes an
    /// item name refuses text that is neither an item nor a whole number with error 1.
    /// </summary>
    [Theory]
    [InlineData(RunTools.TimedHelperAixmlFileName)]
    [InlineData(RunningViTools.SignalHelperFileName)]
    public void A_ring_item_writes_its_value_and_unknown_text_is_refused(string helper)
    {
        var root = XElement.Load(Path.Combine(RepoTree.Root, "scripts", helper));
        var ring = SignalFrame(root, "Ring")!;
        var index = Assert.Single(ring.Elements("Node"), n => (string?)n.Attribute("_name") == "Index Array");
        Assert.Contains(".values,", (string?)index.Attribute("inputs"));
        foreach (var cls in new[] { "Ring", "Enum", "TabControl" })
        {
            var frame = SignalFrame(root, cls)!;
            var nodes = frame.Descendants("Node").Select(n => (string?)n.Attribute("_name")).ToList();
            Assert.DoesNotContain("Fract/Exp String To Number", nodes);
            Assert.Contains("Decimal String To Number", nodes);
            Assert.Contains("Match Pattern", nodes);     // a whole number, the whole text
            Assert.Contains("Bundle By Name", nodes);    // error 1, built on the incoming error
            // no vi.lib Call: the composer on a station without LabVIEW resolves none, and the
            // GitHub gate composes this helper there (Trim Whitespace failed it, 2026-12-19)
            Assert.Empty(frame.Descendants("Call"));
        }
    }

    /// <summary>The refusal as the helper answered it on LabVIEW 2026 (issue #263), named in the answer.</summary>
    [Fact]
    public void A_refused_ring_signal_names_the_text()
    {
        const string xml = "<Cluster>\r\n<Name>error out</Name>\r\n<NumElts>3</NumElts>\r\n<Boolean>\r\n<Name>status</Name>\r\n" +
                           "<Val>1</Val>\r\n</Boolean>\r\n<I32>\r\n<Name>code</Name>\r\n<Val>1</Val>\r\n</I32>\r\n<String>\r\n" +
                           "<Name>source</Name>\r\n<Val>lvai_run_for_ms.vi&lt;ERR&gt;\n'Flaot' is neither an item of this control " +
                           "nor a whole number</Val>\r\n</String>\r\n</Cluster>\r\n";
        Assert.Equal("'Flaot' is neither an item of this control nor a whole number", RunTools.HelperErrorReason(xml));
        Assert.Contains("REFUSED: 'Flaot'", (string?)RunTools.SignalsAnswer([new("Data Type", "Flaot")], 0, xml)["note"]);
        Assert.Null(RunTools.HelperErrorReason(null));
    }

    private static XElement Ring(string items, string? values) =>
        XElement.Parse($"""<Control _name="Speed" type="uint16" style="Ring" items="{items}" {(values is null ? "" : $"values=\"{values}\"")} value="0" outputs="value:"/>""");

    [Fact]
    public void A_ring_whose_values_are_its_indices_takes_its_item_names_as_input()
    {
        var type = AixmlComposer.RingInputType(Ring("Off,Slow,Medium,Fast", "[0,1,2,3]"));
        Assert.Equal("ring uint16{Off=0,Slow=1,Medium=2,Fast=3}", type);
        Assert.Equal(3, Convert.ToInt32(ComValues.FromText("Fast", type!, out _)));
        Assert.Equal(2, Convert.ToInt32(ComValues.FromText("2", type!, out _)));
        Assert.Null(ComValues.FromText("Turbo", type!, out var problem));
        Assert.Contains("neither an item", problem);
        Assert.Equal("ring uint16{On=0,Off=1}", AixmlComposer.RingInputType(Ring("On,Off", null)));
    }

    /// <summary>
    /// Issue #263: a ring with values of its own took no item name (an index is not its value), and
    /// a ring saved with one item - a list filled at run time - refused every number past it, where
    /// LabVIEW and the signal step take it.
    /// </summary>
    [Fact]
    public void A_ring_takes_an_item_name_as_its_value_and_any_number_of_its_type()
    {
        var type = AixmlComposer.RingInputType(Ring("Int16,Int32,Float", "[1,2,3]"));
        Assert.Equal("ring uint16{Int16=1,Int32=2,Float=3}", type);
        Assert.Equal(3, Convert.ToInt32(ComValues.FromText("Float", type!, out _)));
        Assert.Equal(1, Convert.ToInt32(ComValues.FromText("Int16", type!, out _)));
        Assert.Equal(7, Convert.ToInt32(ComValues.FromText("7", type!, out _)));
        Assert.Null(ComValues.FromText("Flaot", type!, out var typo));
        Assert.Contains("neither an item", typo);
        Assert.Null(ComValues.FromText("70000", type!, out _));   // past uint16

        var port = AixmlComposer.RingInputType(Ring("Off", "[0]"));
        Assert.Equal(3, Convert.ToInt32(ComValues.FromText("3", port!, out _)));
        Assert.Equal(0, Convert.ToInt32(ComValues.FromText("Off", port!, out _)));

        var levels = AixmlComposer.RingInputType(Ring("Low,High", "[10,20]"));
        Assert.Equal(20, Convert.ToInt32(ComValues.FromText("High", levels!, out _)));
    }

    /// <summary>The control arm: what is no ring keeps its type, and so does a ring whose values do not match its items.</summary>
    [Fact]
    public void Anything_else_keeps_its_type()
    {
        Assert.Null(AixmlComposer.RingInputType(Ring("Low,High", "[10]")));
        Assert.Null(AixmlComposer.RingInputType(XElement.Parse("""<Control _name="n" type="uint16" value="0" outputs="value:"/>""")));
        Assert.Null(AixmlComposer.RingInputType(XElement.Parse("""<Control _name="e" type="uint16{A,B}" value="0" outputs="value:"/>""")));
    }

    [Fact]
    public void What_is_read_from_a_ring_stays_its_number_type()
    {
        var item = new AixmlComposer.PanelItem("Speed", "uint16", false, "uint16{Off,Fast}");
        Assert.Equal("uint16", item.Type);
        Assert.Equal("uint16{Off,Fast}", item.SetType);
        Assert.Equal("uint16", new AixmlComposer.PanelItem("n", "uint16", false).SetType);
    }

    /// <summary>
    /// lvai_running_vi's read answered an enum by its INDEX, which ActiveX hands over - the second
    /// demo's `Direction shown` read "1" where lvai_run_vi_and_read_values answers "Reverse".
    /// </summary>
    [Theory]
    [InlineData("uint16{Forward,Reverse,Hold}", "1", "Reverse")]
    [InlineData("uint16{Forward,Reverse,Hold}", "2", "Hold")]
    [InlineData("uint8{A,B}", " 0 ", "A")]
    [InlineData("uint16{Forward,Reverse,Hold}", "3", null)]      // no such item: the number stays
    [InlineData("uint16{Forward,Reverse,Hold}", "Hold", null)]   // already a name
    [InlineData("uint16", "1", null)]                            // a ring keeps its number
    [InlineData("cluster{int32.a,int32.b}", "1", null)]
    public void An_enum_is_answered_by_item_name(string type, string text, string? name) =>
        Assert.Equal(name, ComValues.EnumItemName(type, text));

    [Fact]
    public void The_panel_cache_keeps_the_input_type()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ringcache-" + Guid.NewGuid().ToString("n")[..8]);
        var vi = Path.Combine(folder, "x.vi");
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllBytes(vi, [1, 2, 3]);
            PanelCache.Put(vi, "stamp", [new("Speed", "uint16", false, "uint16{Off,Fast}")], folder);
            PanelCache.ForgetMemory();
            var back = PanelCache.TryGet(vi, "stamp", folder);
            Assert.Equal("uint16{Off,Fast}", Assert.Single(back!).InputType);
        }
        finally { Directory.Delete(folder, true); }
    }
}
