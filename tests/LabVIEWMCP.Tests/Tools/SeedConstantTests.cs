using System.Xml.Linq;
using LabVIEWMcp.Tools;
using Xunit;

namespace LabVIEWMcp.Tests.Tools;

/// <summary>
/// The seed constant of a class or method test names its class on the class-constant route
/// (integration test of 2026-11-30): `seedClassPath` naming a CHILD was dropped in silence before,
/// because the composer took the class of the Call the constant feeds - the method's own class -
/// and a test of an override ran the parent's method (3 failures, no warning).
/// </summary>
public sealed class SeedConstantTests
{
    [Fact]
    public void A_class_seed_names_its_class_by_path()
    {
        var line = TestTools.SeedConstant(4300, classSeeds: true, @"C:\T\Fast Worker\Fast Worker.lvclass", "Seed1");
        var el = XElement.Parse(line.Trim());

        Assert.Equal("ref{UDClassInst}", (string?)el.Attribute("type"));
        Assert.Equal(@"C:\5CT\5CFast Worker\5CFast Worker.lvclass", (string?)el.Attribute("class"));
        Assert.Equal("Seed1", (string?)el.Attribute("_name"));
    }

    /// <summary>
    /// F7 of the same test: lvai_generate_test's three `Mode` constants fed a typedef terminal as
    /// the bare enum, all labelled alike, and a bind by label reached only the first. A constant
    /// for a typedef terminal now names its .ctl, which the generator binds.
    /// </summary>
    [Fact]
    public void A_case_constant_for_a_typedef_terminal_names_the_ctl()
    {
        var ctl = Path.Combine(Path.GetTempPath(), "Mode-" + Guid.NewGuid().ToString("n")[..8] + ".ctl");
        File.WriteAllText(ctl, "");
        try
        {
            var bound = XElement.Parse(TestTools.InputConstant(4300,
                new TestTools.Terminal("Mode", "uint16{Idle,Run,Done}", true, "required", ctl), "1").Trim());
            var plain = XElement.Parse(TestTools.InputConstant(4301,
                new TestTools.Terminal("Count", "int32", true, "required"), "3").Trim());

            Assert.Equal(ctl.Replace("\\", "\\5C"), (string?)bound.Attribute("ctl"));
            Assert.Equal("Mode", (string?)bound.Attribute("_name"));
            Assert.Null(plain.Attribute("ctl"));
        }
        finally { File.Delete(ctl); }
    }

    /// <summary>
    /// The live re-check of F7: three `Mode` constants with ctl= - the bind helper finds a constant
    /// by label and replaced one, two kept their dots. Two ctl= constants sharing a label are
    /// refused now, and the test generator labels them `Mode`, `Mode 2`, `Mode 3`.
    /// </summary>
    [Fact]
    public void Two_ctl_constants_sharing_a_label_are_refused()
    {
        var ctl = Path.Combine(Path.GetTempPath(), "Mode-" + Guid.NewGuid().ToString("n")[..8] + ".ctl");
        File.WriteAllText(ctl, "");
        try
        {
            var path = ctl.Replace("\\", "\\5C");
            var doc = $"""
                <VI _name="t.vi" description="x">
                  <Constant _name="Mode" ctl="{path}" type="uint16{"{"}A,B{"}"}" value="0" uid="4200" uid_parent="root" outputs="value:4200.value"/>
                  <Constant _name="Mode" ctl="{path}" type="uint16{"{"}A,B{"}"}" value="1" uid="4201" uid_parent="root" outputs="value:4201.value"/>
                </VI>
                """;
            var plan = LabVIEWMcp.Infra.ControlLook.Rewrite(doc, null, null);
            Assert.NotNull(plan.Refusal);
            Assert.Contains("share the label 'Mode'", plan.Refusal);

            var unique = LabVIEWMcp.Infra.ControlLook.Rewrite(doc.Replace("_name=\"Mode\" ctl=\"" + path + "\" type=\"uint16{A,B}\" value=\"1\"",
                                                                       "_name=\"Mode 2\" ctl=\"" + path + "\" type=\"uint16{A,B}\" value=\"1\""), null, null);
            Assert.Null(unique.Refusal);
            Assert.Equal(2, unique.Replacements.Count);
        }
        finally { File.Delete(ctl); }
    }

    [Fact]
    public void A_path_seed_carries_no_class()
    {
        var el = XElement.Parse(TestTools.SeedConstant(4300, classSeeds: false, @"C:\T\X.lvclass", "Seed1").Trim());

        Assert.Equal("path", (string?)el.Attribute("type"));
        Assert.Null(el.Attribute("class"));
    }
}
