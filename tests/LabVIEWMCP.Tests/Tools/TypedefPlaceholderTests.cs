// TypedefPlaceholderTests.cs - lvai_create_class gives a typedef field a placeholder of the .ctl's
// OWN type and default, so its bind is written into the class file (2026-12-24: every enum and
// cluster field was `typeMismatch` there, its placeholder being a string).
using System.Xml.Linq;
using LabVIEWMcp.Infra;
using LabVIEWMcp.Tests.Support;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

public sealed class TypedefPlaceholderTests
{
    private static readonly List<ClassTools.TypedefField> Typedefs =
        [new("Mode", @"C:\t\Mode.ctl"), new("Queue", @"C:\t\Queue.ctl"), new("Lost", @"C:\t\Lost.ctl")];

    [Fact]
    public void The_placeholder_takes_the_ctls_type_and_default_where_the_carrier_can_hold_it()
    {
        var placed = ClassTools.WithTypedefPlaceholders(
            LvClass.ParseFields("double.Gain,typedef.Mode", allowTypedefMarkers: true), Typedefs,
            new Dictionary<string, (string, string)>
            {
                [@"C:\t\Mode.ctl"] = ("uint16{Off,R&D,<High>}", "2"),
                [@"C:\t\Queue.ctl"] = ("cluster{ref{Queue}{string}.q}", "[]"),
            });
        Assert.Equal(["double", "uint16{Off,R&D,<High>}", "string", "string"], placed.Select(f => f.Type));
        var controls = XElement.Parse(LvClass.CarrierAixml("C", placed)).Elements("Control").ToList();
        Assert.Equal("uint16{Off,R&D,<High>}", (string?)controls[1].Attribute("type"));
        Assert.Equal(["0", "2", "", ""], controls.Select(c => (string?)c.Attribute("value")));
    }

    /// <summary>
    /// ATM run 46: an element called `Card In?` read as an unknown type, so its field was a string
    /// placeholder and the bind went to LabVIEW. A type is unfit where a TYPE stands, never by a label.
    /// </summary>
    [Theory]
    [InlineData("cluster{bool.Card In?}", true)]
    [InlineData("cluster{string.variant,double.ref{x,cluster{int32.a}.tag}", true)]
    [InlineData("cluster{double.x,variant.v}", false)]
    [InlineData("variant", false)]
    [InlineData("cluster{double.x,?0x70.y}", false)]
    [InlineData("cluster{array1D{ref{Queue}{string}}.q}", false)]
    [InlineData("array1D{double}", false)]
    public void A_label_does_not_make_a_type_unfit(string type, bool fits)
    {
        var placed = ClassTools.WithTypedefPlaceholders(
            LvClass.ParseFields("typedef.Mode", allowTypedefMarkers: true), [new("Mode", @"C:\t\Mode.ctl")],
            new Dictionary<string, (string, string)> { [@"C:\t\Mode.ctl"] = (type, "") });
        Assert.Equal(fits ? type : "string", Assert.Single(placed).Type);
    }

    [Fact]
    public async Task The_types_are_read_from_the_ctl_files()
    {
        if (AixmlComposer.Locate(out _) is null) return;
        var dir = Path.Combine(RepoTree.Root, "tests", "LabVIEWMCP.Tests", "Fixtures", "bind-class-fields", "before");
        var types = await ControlLook.CtlTypesAsync([Path.Combine(dir, "Gain.ctl"), Path.Combine(dir, "Mode.ctl"),
                                                     Path.Combine(dir, "Missing.ctl")], 60, default);
        Assert.Equal(("double", "0"), types[Path.Combine(dir, "Gain.ctl")]);
        Assert.Equal(("uint16", "0"), types[Path.Combine(dir, "Mode.ctl")]);
        Assert.Equal(2, types.Count);
    }
}
