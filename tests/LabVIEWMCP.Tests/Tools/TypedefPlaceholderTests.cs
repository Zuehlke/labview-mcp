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
