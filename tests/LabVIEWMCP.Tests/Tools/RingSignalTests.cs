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
        foreach (var cls in new[] { "Ring", "Enum" })
        {
            var frame = root.Descendants("CaseFrame").SingleOrDefault(f => (string?)f.Attribute("selector") == $"\"{cls}\"");
            Assert.True(frame is not null, $"{helper}: no \"{cls}\" frame");
            var nodes = frame!.Descendants("Node").Select(n => (string?)n.Attribute("_name")).ToList();
            Assert.Contains("Search 1D Array", nodes);
            Assert.Contains("Fract/Exp String To Number", nodes);
            Assert.Contains(frame.Descendants("Node"), n => (string?)n.Attribute("fields") == "read+Strings []"
                                                          && (string?)n.Attribute("type") == $"{{LV.{cls}}}");
            Assert.Null(frame.Descendants("Node").FirstOrDefault(n => (string?)n.Attribute("_name") == "Unflatten From XML"));
        }
    }

    private static XElement Ring(string items, string? values) =>
        XElement.Parse($"""<Control _name="Speed" type="uint16" style="Ring" items="{items}" {(values is null ? "" : $"values=\"{values}\"")} value="0" outputs="value:"/>""");

    [Fact]
    public void A_ring_whose_values_are_its_indices_takes_its_item_names_as_input()
    {
        var type = AixmlComposer.RingInputType(Ring("Off,Slow,Medium,Fast", "[0,1,2,3]"));
        Assert.Equal("uint16{Off,Slow,Medium,Fast}", type);
        Assert.Equal(3, Convert.ToInt32(ComValues.FromText("Fast", type!, out _)));
        Assert.Equal(2, Convert.ToInt32(ComValues.FromText("2", type!, out _)));
        Assert.Null(ComValues.FromText("Turbo", type!, out var problem));
        Assert.Contains("neither an item", problem);
        Assert.Equal("uint16{On,Off}", AixmlComposer.RingInputType(Ring("On,Off", null)));
    }

    /// <summary>The control arm: where an index is not the value, a name would set the wrong value.</summary>
    [Fact]
    public void A_ring_with_other_values_and_anything_else_keeps_its_type()
    {
        Assert.Null(AixmlComposer.RingInputType(Ring("Low,High", "[10,20]")));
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
